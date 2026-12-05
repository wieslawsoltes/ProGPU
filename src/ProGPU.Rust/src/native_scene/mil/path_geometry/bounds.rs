//! Ordered double transform bounds and analytic line/curve path extrema.
use super::*;
use std::f32::consts::PI;

pub(super) fn zero_area([a, b, c, d, _, _]: [f64; 6]) -> bool {
    let determinant = a * d - b * c;
    determinant.is_finite() && determinant == 0.0
}

pub(super) fn map_point(point: Point, matrix: [f64; 6]) -> Option<Point> {
    map_narrowed(f64::from(point.x), f64::from(point.y), matrix)
}

pub(super) fn map_narrowed(x: f64, y: f64, matrix: [f64; 6]) -> Option<Point> {
    let [x, y] = map(x, y, matrix);
    if ![x, y].into_iter().all(finite_f32) {
        return None;
    }
    Some(Point {
        x: x as f32,
        y: y as f32,
    })
}

fn map(x: f64, y: f64, [a, b, c, d, tx, ty]: [f64; 6]) -> [f64; 2] {
    [x * a + y * c + tx, x * b + y * d + ty]
}

pub(super) fn transform(rect: ImageRect, matrix: [f64; 6]) -> Option<ImageRect> {
    transform64(
        [rect.x, rect.y, rect.width, rect.height].map(f64::from),
        matrix,
    )
}

pub(super) fn transform64([x, y, w, h]: [f64; 4], matrix: [f64; 6]) -> Option<ImageRect> {
    let mut edges = Edges::new();
    for [x, y] in [[x, y], [x + w, y], [x + w, y + h], [x, y + h]] {
        if !edges.include(map(x, y, matrix)) {
            return None;
        }
    }
    edges.rect(false)
}

pub(super) struct Edges([f64; 4]);

impl Edges {
    pub(super) fn new() -> Self {
        Self([
            f64::INFINITY,
            f64::INFINITY,
            f64::NEG_INFINITY,
            f64::NEG_INFINITY,
        ])
    }

    pub(super) fn include(&mut self, [x, y]: [f64; 2]) -> bool {
        if !x.is_finite() || !y.is_finite() {
            return false;
        }
        if x < self.0[0] {
            self.0[0] = x;
        }
        if y < self.0[1] {
            self.0[1] = y;
        }
        if x > self.0[2] {
            self.0[2] = x;
        }
        if y > self.0[3] {
            self.0[3] = y;
        }
        true
    }

    pub(super) fn include_edges(&mut self, [left, top, right, bottom]: [f64; 4]) -> bool {
        self.include([left, top]) && self.include([right, bottom])
    }

    pub(super) fn values(&self) -> Option<[f64; 4]> {
        self.0.into_iter().all(f64::is_finite).then_some(self.0)
    }

    pub(super) fn rect(self, fill: bool) -> Option<ImageRect> {
        let [x, y, right, bottom] = self.0;
        let width = right - x;
        let height = bottom - y;
        if ![x, y, width, height].into_iter().all(finite_f32)
            || width < 0.0
            || height < 0.0
            || fill && (width == 0.0 || height == 0.0)
        {
            return None;
        }
        Some(ImageRect {
            x: x as f32,
            y: y as f32,
            width: width as f32,
            height: height as f32,
        })
    }
}

pub(super) fn segments(segments: &[PathSegment], fill: bool) -> Option<ImageRect> {
    let mut edges = Edges::new();
    for &segment in segments {
        if !edges.include(xy(segment.p0)) || !edges.include(xy(segment_end(segment))) {
            return None;
        }
        match segment.kind {
            PATH_SEGMENT_LINE => (),
            PATH_SEGMENT_QUADRATIC => {
                let p0 = xy(segment.p0);
                let p1 = xy(segment.p1);
                let p2 = xy(segment.p2);
                for axis in 0..2 {
                    let denominator = p0[axis] - 2.0 * p1[axis] + p2[axis];
                    if denominator != 0.0 {
                        // The original numerator subtracts its two float
                        // operands before promotion by the double denominator.
                        let numerator = if axis == 0 {
                            segment.p0.x - segment.p1.x
                        } else {
                            segment.p0.y - segment.p1.y
                        };
                        let t = f64::from(numerator) / denominator;
                        if !(t <= 0.0 || t >= 1.0) {
                            let s = 1.0 - t;
                            let sample = std::array::from_fn(|i| {
                                s * s * p0[i] + 2.0 * s * t * p1[i] + t * t * p2[i]
                            });
                            if !edges.include(sample) {
                                return None;
                            }
                        }
                    }
                }
            }
            PATH_SEGMENT_CUBIC => {
                let p0 = xy(segment.p0);
                let p1 = xy(segment.p1);
                let p2 = xy(segment.p2);
                let p3 = xy(segment.p3);
                let mut sample = |t: f64| {
                    if t <= 0.0 || t >= 1.0 {
                        return true;
                    }
                    let s = 1.0 - t;
                    edges.include(std::array::from_fn(|i| {
                        s * s * s * p0[i]
                            + 3.0 * s * s * t * p1[i]
                            + 3.0 * s * t * t * p2[i]
                            + t * t * t * p3[i]
                    }))
                };
                for i in 0..2 {
                    let a = 3.0 * (-p0[i] + 3.0 * p1[i] - 3.0 * p2[i] + p3[i]);
                    let b = 6.0 * (p0[i] - 2.0 * p1[i] + p2[i]);
                    let c = 3.0 * (p1[i] - p0[i]);
                    if a == 0.0 {
                        if b != 0.0 && !sample(-c / b) {
                            return None;
                        }
                    } else {
                        let discriminant = b * b - 4.0 * a * c;
                        if discriminant >= 0.0 {
                            let root = discriminant.sqrt();
                            if !sample((-b - root) / (2.0 * a)) || !sample((-b + root) / (2.0 * a))
                            {
                                return None;
                            }
                        }
                    }
                }
            }
            PATH_SEGMENT_ARC => {
                let degrees = f32::from_bits(segment.pad2) * 180.0 / PI;
                for extremum in arc::extrema(segment, degrees).into_iter().flatten() {
                    if !edges.include(xy(extremum)) {
                        return None;
                    }
                }
            }
            _ => return None,
        }
    }
    edges.rect(fill)
}

pub(super) fn xy(Point { x, y }: Point) -> [f64; 2] {
    [f64::from(x), f64::from(y)]
}
