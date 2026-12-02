//! Original neutral transformed cubic extrema and owned extent reduction.
use super::{Affine2d, E, ImageRect, Point, arc::narrow};

#[derive(Clone, Copy)]
pub(super) struct World(Affine2d);
impl World {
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
}

pub(super) struct Bounds {
    low: [f32; 2],
    high: [f32; 2],
    has_bounds: bool,
}
impl Bounds {
    pub(super) fn new() -> Self {
        Self {
            low: [f32::MAX; 2],
            high: [-f32::MAX; 2],
            has_bounds: false,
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
