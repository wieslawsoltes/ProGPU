//! Original neutral transformed cubic extrema and owned extent reduction.
use super::{Affine2d, E, ImageRect, Point, arc::narrow, finite};

#[derive(Clone, Copy)]
pub(super) struct World(Affine2d);
impl World {
    pub(super) fn matrix(self) -> Affine2d {
        self.0
    }

    pub(super) fn new(matrix: Option<Affine2d>) -> Result<Self, E> {
        let matrix = matrix.unwrap_or(Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 0.0,
            m32: 0.0,
        });
        if [
            matrix.m11, matrix.m12, matrix.m21, matrix.m22, matrix.m31, matrix.m32,
        ]
        .into_iter()
        .any(|value| !value.is_finite())
        {
            return Err(E::InvalidArgument);
        }
        Ok(Self(matrix))
    }

    pub(super) fn point(self, point: Point) -> Result<Point, E> {
        let m = self.0;
        let x = f64::from(point.x);
        let y = f64::from(point.y);
        narrow([
            x * f64::from(m.m11) + y * f64::from(m.m21) + f64::from(m.m31),
            x * f64::from(m.m12) + y * f64::from(m.m22) + f64::from(m.m32),
        ])
    }

    pub(super) fn inverse(self, point: Point) -> Result<Point, E> {
        let m = self.0;
        let [a, b, c, d, x, y] = [m.m11, m.m12, m.m21, m.m22, m.m31, m.m32].map(f64::from);
        let determinant = a * d - b * c;
        if determinant == 0.0 || !determinant.is_finite() {
            return Err(E::Unsupported);
        }
        let x = f64::from(point.x) - x;
        let y = f64::from(point.y) - y;
        narrow([(x * d - y * c) / determinant, (y * a - x * b) / determinant])
            .map_err(|_| E::Unsupported)
    }

    pub(super) fn points(self, points: &mut [Point]) -> Result<(), E> {
        if NATIVE_POINT_LANES {
            let mut chunks = points.chunks_exact_mut(4);
            for chunk in &mut chunks {
                let source = <[Point; 4]>::try_from(&*chunk).expect("four outline points");
                let [out_x, out_y] = self.four_points(source);
                for (i, point) in chunk.iter_mut().enumerate() {
                    *point = Point {
                        x: out_x[i],
                        y: out_y[i],
                    };
                    if !finite(*point) {
                        return Err(E::InvalidArgument);
                    }
                }
            }
            for point in chunks.into_remainder() {
                *point = self.point(*point)?;
            }
        } else {
            for point in points {
                *point = self.point(*point)?;
            }
        }
        Ok(())
    }

    fn four_points(self, source: [Point; 4]) -> [[f32; 4]; 2] {
        use wide::f32x4 as V;
        let m = self.0;
        let x = V::new(source.map(|p| p.x));
        let y = V::new(source.map(|p| p.y));
        [
            (x * V::splat(m.m11) + y * V::splat(m.m21) + V::splat(m.m31)).to_array(),
            (x * V::splat(m.m12) + y * V::splat(m.m22) + V::splat(m.m32)).to_array(),
        ]
    }
}

const NATIVE_POINT_LANES: bool = cfg!(any(
    target_arch = "aarch64",
    all(target_arch = "arm", target_feature = "neon"),
    target_arch = "x86_64",
    all(target_arch = "x86", target_feature = "sse2")
));

pub(super) struct Bounds {
    low: [f32; 2],
    high: [f32; 2],
    has_bounds: bool,
}
impl Bounds {
    pub(super) fn edges(&self) -> Option<[f32; 4]> {
        self.has_bounds
            .then_some([self.low[0], self.low[1], self.high[0], self.high[1]])
    }

    pub(super) fn new() -> Self {
        Self {
            low: [f32::MAX; 2],
            high: [-f32::MAX; 2],
            has_bounds: false,
        }
    }

    pub(super) fn from_points(points: &[Point], world: World) -> Result<Self, E> {
        if points.is_empty() {
            return Ok(Self::new());
        }
        let mut result = Self {
            low: [f32::INFINITY; 2],
            high: [f32::NEG_INFINITY; 2],
            has_bounds: true,
        };
        let mut tail = points;
        if NATIVE_POINT_LANES {
            let mut chunks = points.chunks_exact(4);
            for chunk in &mut chunks {
                let axes = world.four_points(chunk.try_into().expect("four bound points"));
                for (axis, values) in axes.into_iter().enumerate() {
                    if cfg!(any(target_arch = "aarch64", target_arch = "arm")) {
                        // The source NEON horizontal reductions propagate NaN.
                        if !values.into_iter().any(f32::is_nan) {
                            let min = values.into_iter().fold(f32::INFINITY, |a, b| {
                                if b < a || b == 0.0 && b.is_sign_negative() && a == 0.0 {
                                    b
                                } else {
                                    a
                                }
                            });
                            let max = values.into_iter().fold(f32::NEG_INFINITY, |a, b| {
                                if b > a || b == 0.0 && b.is_sign_positive() && a == 0.0 {
                                    b
                                } else {
                                    a
                                }
                            });
                            if min < result.low[axis] {
                                result.low[axis] = min;
                            }
                            if result.high[axis] < max {
                                result.high[axis] = max;
                            }
                        }
                    } else {
                        for value in values {
                            result.include_axis(axis, value);
                        }
                    }
                }
            }
            tail = chunks.remainder();
        }
        for &point in tail {
            result.include(world.point(point)?);
        }
        if result
            .low
            .into_iter()
            .chain(result.high)
            .any(|v| !v.is_finite())
        {
            return Err(E::InvalidArgument);
        }
        Ok(result)
    }

    pub(super) fn unite(&mut self, other: Self) {
        if !self.has_bounds {
            *self = other;
        } else if other.has_bounds {
            for axis in 0..2 {
                if other.low[axis] < self.low[axis] {
                    self.low[axis] = other.low[axis];
                }
                if self.high[axis] < other.high[axis] {
                    self.high[axis] = other.high[axis];
                }
            }
        }
    }

    fn include_axis(&mut self, axis: usize, value: f32) {
        // Match std::min and std::max: preserve first operand on equality.
        if value < self.low[axis] {
            self.low[axis] = value;
        }
        if self.high[axis] < value {
            self.high[axis] = value;
        }
    }

    pub(super) fn include(&mut self, point: Point) {
        self.has_bounds = true;
        self.include_axis(0, point.x);
        self.include_axis(1, point.y);
    }

    pub(super) fn include_cubic(&mut self, start: Point, a: Point, b: Point, end: Point) {
        self.include(start);
        self.include(end);
        self.cubic_axis(0, [start.x, a.x, b.x, end.x].map(f64::from));
        self.cubic_axis(1, [start.y, a.y, b.y, end.y].map(f64::from));
    }

    fn cubic_axis(&mut self, axis: usize, [p0, p1, p2, p3]: [f64; 4]) {
        let quadratic = 3.0 * (-p0 + 3.0 * p1 - 3.0 * p2 + p3);
        let linear = 2.0 * (3.0 * p0 - 6.0 * p1 + 3.0 * p2);
        let constant = -3.0 * p0 + 3.0 * p1;
        let scale = 1.0f64
            .max(quadratic.abs())
            .max(linear.abs())
            .max(constant.abs());
        let epsilon = f64::EPSILON * scale * 16.0;
        let mut include = |t: f64| {
            if t > 0.0 && t < 1.0 {
                let u = 1.0 - t;
                let value =
                    u * u * u * p0 + 3.0 * u * u * t * p1 + 3.0 * u * t * t * p2 + t * t * t * p3;
                self.include_axis(axis, value as f32);
            }
        };
        if quadratic.abs() <= epsilon {
            if linear.abs() > epsilon {
                include(-constant / linear);
            }
        } else {
            let discriminant = linear * linear - 4.0 * quadratic * constant;
            if discriminant >= 0.0 {
                let root = discriminant.sqrt();
                include((-linear + root) / (2.0 * quadratic));
                include((-linear - root) / (2.0 * quadratic));
            }
        }
    }

    pub(super) fn rect(self) -> Result<Option<ImageRect>, E> {
        if !self.has_bounds {
            return Ok(None);
        }
        let [x, y] = self.low;
        let width = self.high[0] - x;
        let height = self.high[1] - y;
        if ![x, y, width, height].into_iter().all(f32::is_finite) {
            return Err(E::Unsupported);
        }
        Ok(Some(ImageRect {
            x,
            y,
            width,
            height,
        }))
    }
}
