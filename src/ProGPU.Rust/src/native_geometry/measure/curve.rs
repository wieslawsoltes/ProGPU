//! Native measurement curves. Storage preserves the original 48-byte records.
use super::super::{
    ARC, CUBIC, LINE, Point, QUADRATIC, RATIONAL_CUBIC, RATIONAL_QUADRATIC, finite,
};
use crate::native_scene::wire::PathSegment;
use std::ops::{Add, Mul, Sub};

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub(super) struct Vec2 {
    pub(super) x: f64,
    pub(super) y: f64,
}
impl From<Point> for Vec2 {
    fn from(p: Point) -> Self {
        Self {
            x: f64::from(p.x),
            y: f64::from(p.y),
        }
    }
}
impl Vec2 {
    pub(super) fn point(self) -> Point {
        Point {
            x: self.x as f32,
            y: self.y as f32,
        }
    }

    pub(super) fn norm(self) -> f64 {
        self.x.hypot(self.y)
    }

    pub(super) fn lerp(self, to: Self, t: f64) -> Self {
        self + (to - self) * t
    }

    pub(super) fn midpoint(self, to: Self) -> Self {
        (self + to) * 0.5
    }
}
impl Add for Vec2 {
    type Output = Self;
    fn add(self, right: Self) -> Self::Output {
        Self {
            x: self.x + right.x,
            y: self.y + right.y,
        }
    }
}
impl Sub for Vec2 {
    type Output = Self;
    fn sub(self, right: Self) -> Self::Output {
        Self {
            x: self.x - right.x,
            y: self.y - right.y,
        }
    }
}
impl Mul<f64> for Vec2 {
    type Output = Self;
    fn mul(self, scale: f64) -> Self::Output {
        Self {
            x: self.x * scale,
            y: self.y * scale,
        }
    }
}

#[derive(Clone, Copy)]
struct Homogeneous {
    weighted: Vec2,
    weight: f64,
}
impl Homogeneous {
    fn lift(value: Vec2, weight: f64) -> Self {
        Self {
            weighted: value * weight,
            weight,
        }
    }
    fn lerp(self, to: Self, t: f64) -> Self {
        Self {
            weighted: self.weighted.lerp(to.weighted, t),
            weight: self.weight + (to.weight - self.weight) * t,
        }
    }
    fn project(self) -> Vec2 {
        Vec2 {
            x: self.weighted.x / self.weight,
            y: self.weighted.y / self.weight,
        }
    }
}

pub(super) fn valid(source: PathSegment) -> bool {
    if !finite(source.p0) || !finite(source.p1) {
        return false;
    }
    let weight = |bits| {
        let value = f32::from_bits(bits);
        value.is_finite() && value > 0.0
    };
    match source.kind {
        LINE => true,
        QUADRATIC => finite(source.p2),
        CUBIC => finite(source.p2) && finite(source.p3),
        ARC => {
            finite(source.p2)
                && finite(source.p3)
                && source.p3.x >= 0.0
                && source.p3.y >= 0.0
                && [source.pad0, source.pad1, source.pad2]
                    .into_iter()
                    .all(|n| f32::from_bits(n).is_finite())
        }
        RATIONAL_QUADRATIC => finite(source.p2) && weight(source.pad0),
        RATIONAL_CUBIC => {
            finite(source.p2) && finite(source.p3) && weight(source.pad0) && weight(source.pad1)
        }
        _ => false,
    }
}

pub(super) struct Curve {
    pub(super) kind: u32,
    pub(super) points: [Vec2; 4],
    first_weight: f64,
    second_weight: f64,
    theta: f64,
    sweep: f64,
    rotation: f64,
}
impl Curve {
    pub(super) fn new(source: PathSegment) -> Self {
        let [a, b, c] =
            [source.pad0, source.pad1, source.pad2].map(|n| f64::from(f32::from_bits(n)));
        let rational = matches!(source.kind, RATIONAL_QUADRATIC | RATIONAL_CUBIC);
        Self {
            kind: source.kind,
            points: [source.p0, source.p1, source.p2, source.p3].map(Vec2::from),
            first_weight: if rational { a } else { 1.0 },
            second_weight: if source.kind == RATIONAL_CUBIC {
                b
            } else {
                1.0
            },
            theta: if source.kind == ARC { a } else { 0.0 },
            sweep: if source.kind == ARC { b } else { 0.0 },
            rotation: if source.kind == ARC { c } else { 0.0 },
        }
    }

    pub(super) fn end(&self) -> Vec2 {
        self.points[match self.kind {
            QUADRATIC | RATIONAL_QUADRATIC => 2,
            CUBIC | RATIONAL_CUBIC => 3,
            _ => 1,
        }]
    }

    pub(super) fn evaluate(&self, t: f64) -> Vec2 {
        let t = t.clamp(0.0, 1.0);
        let u = 1.0 - t;
        let [p0, p1, p2, p3] = self.points;
        match self.kind {
            LINE => {
                if t >= 1.0 {
                    p1
                } else {
                    p0.lerp(p1, t)
                }
            }
            QUADRATIC => p0 * (u * u) + p1 * (2.0 * u * t) + p2 * (t * t),
            CUBIC => {
                p0 * (u * u * u)
                    + p1 * (3.0 * u * u * t)
                    + p2 * (3.0 * u * t * t)
                    + p3 * (t * t * t)
            }
            ARC if t <= 0.0 => p0,
            ARC if t >= 1.0 => p1,
            ARC => {
                let angle = self.theta + t * self.sweep;
                let ex = p3.x * angle.cos();
                let ey = p3.y * angle.sin();
                let cosine = self.rotation.cos();
                let sine = self.rotation.sin();
                Vec2 {
                    x: p2.x + ex * cosine - ey * sine,
                    y: p2.y + ex * sine + ey * cosine,
                }
            }
            RATIONAL_QUADRATIC => {
                let b0 = u * u;
                let b1 = 2.0 * self.first_weight * u * t;
                let b2 = t * t;
                (p0 * b0 + p1 * b1 + p2 * b2) * (1.0 / (b0 + b1 + b2))
            }
            RATIONAL_CUBIC => {
                let b0 = u * u * u;
                let b1 = 3.0 * self.first_weight * u * u * t;
                let b2 = 3.0 * self.second_weight * u * t * t;
                let b3 = t * t * t;
                (p0 * b0 + p1 * b1 + p2 * b2 + p3 * b3) * (1.0 / (b0 + b1 + b2 + b3))
            }
            _ => unreachable!("admitted native segment"),
        }
    }

    pub(super) fn direction(&self, t: f64) -> Vec2 {
        let t = t.clamp(0.0, 1.0);
        let u = 1.0 - t;
        let [p0, p1, p2, p3] = self.points;
        let coincident_quad = (t == 0.0 && p0 == p1) || (t == 1.0 && p1 == p2);
        match self.kind {
            LINE => p1 - p0,
            QUADRATIC | RATIONAL_QUADRATIC if coincident_quad => p2 - p0,
            QUADRATIC => ((p1 - p0) * u + (p2 - p1) * t) * 2.0,
            CUBIC => {
                if (t == 0.0 && p0 == p1) || (t == 1.0 && p2 == p3) {
                    let tangent = if t == 0.0 { p2 - p0 } else { p3 - p1 };
                    if tangent == Vec2::default() {
                        p3 - p0
                    } else {
                        tangent
                    }
                } else {
                    (p1 - p0) * (3.0 * u * u)
                        + (p2 - p1) * (6.0 * u * t)
                        + (p3 - p2) * (3.0 * t * t)
                }
            }
            ARC => {
                let angle = self.theta + t * self.sweep;
                let ex = -p3.x * angle.sin() * self.sweep;
                let ey = p3.y * angle.cos() * self.sweep;
                let cosine = self.rotation.cos();
                let sine = self.rotation.sin();
                Vec2 {
                    x: ex * cosine - ey * sine,
                    y: ex * sine + ey * cosine,
                }
            }
            RATIONAL_QUADRATIC => {
                let p20 = p2 - p0;
                let c = (p1 - p0) * self.first_weight;
                let a = p20 * self.first_weight - p20;
                let b = p20 - c - c;
                (a * t + b) * t + c
            }
            RATIONAL_CUBIC => {
                let weights = [1.0, self.first_weight, self.second_weight, 1.0];
                let basis = [u * u * u, 3.0 * u * u * t, 3.0 * u * t * t, t * t * t];
                let derivative = [
                    -3.0 * u * u,
                    3.0 * u * u - 6.0 * u * t,
                    6.0 * u * t - 3.0 * t * t,
                    3.0 * t * t,
                ];
                let mut n = Vec2::default();
                let mut dn = Vec2::default();
                let mut d = 0.0;
                let mut dd = 0.0;
                for i in 0..4 {
                    n = n + self.points[i] * (weights[i] * basis[i]);
                    dn = dn + self.points[i] * (weights[i] * derivative[i]);
                    d += weights[i] * basis[i];
                    dd += weights[i] * derivative[i];
                }
                let mut tangent = dn * d - n * dd;
                if tangent == Vec2::default() {
                    tangent = if t <= 0.5 { p2 - p0 } else { p3 - p1 };
                    if tangent == Vec2::default() {
                        tangent = p3 - p0;
                    }
                }
                tangent
            }
            _ => unreachable!("admitted native segment"),
        }
    }
}

fn split_quad<T: Copy>(
    [p0, p1, p2]: [T; 3],
    t: f64,
    lerp: impl Fn(T, T, f64) -> T,
) -> ([T; 3], [T; 3]) {
    let a = lerp(p0, p1, t);
    let b = lerp(p1, p2, t);
    let mid = lerp(a, b, t);
    ([p0, a, mid], [mid, b, p2])
}

fn split_cubic<T: Copy>(
    [p0, p1, p2, p3]: [T; 4],
    t: f64,
    lerp: impl Fn(T, T, f64) -> T,
) -> ([T; 4], [T; 4]) {
    let a = lerp(p0, p1, t);
    let b = lerp(p1, p2, t);
    let c = lerp(p2, p3, t);
    let e = lerp(a, b, t);
    let f = lerp(b, c, t);
    let mid = lerp(e, f, t);
    ([p0, a, e, mid], [mid, f, c, p3])
}

pub(super) fn line(p0: Point, p1: Point) -> PathSegment {
    PathSegment {
        p0,
        p1,
        kind: LINE,
        ..Default::default()
    }
}

pub(super) fn slice(source: PathSegment, from: f64, to: f64) -> PathSegment {
    let value = Curve::new(source);
    let [p0, p1, p2, p3] = value.points;
    let mut result = PathSegment {
        kind: source.kind,
        ..Default::default()
    };
    let relative = if to < 1.0 { from / to } else { from };
    match source.kind {
        LINE => {
            result.p0 = value.evaluate(from).point();
            result.p1 = value.evaluate(to).point();
        }
        QUADRATIC => {
            let piece = if to < 1.0 {
                let left = [p0, p0.lerp(p1, to), value.evaluate(to)];
                if from > 0.0 {
                    split_quad(left, relative, Vec2::lerp).1
                } else {
                    left
                }
            } else if from > 0.0 {
                split_quad([p0, p1, p2], from, Vec2::lerp).1
            } else {
                [p0, p1, p2]
            };
            [result.p0, result.p1, result.p2] = piece.map(Vec2::point);
        }
        CUBIC => {
            let left = if to < 1.0 {
                split_cubic(value.points, to, Vec2::lerp).0
            } else {
                value.points
            };
            let piece = if from > 0.0 {
                split_cubic(left, relative, Vec2::lerp).1
            } else {
                left
            };
            [result.p0, result.p1, result.p2, result.p3] = piece.map(Vec2::point);
        }
        ARC => {
            result.p0 = value.evaluate(from).point();
            result.p1 = value.evaluate(to).point();
            result.p2 = source.p2;
            result.p3 = source.p3;
            result.pad0 = ((value.theta + from * value.sweep) as f32).to_bits();
            result.pad1 = (((to - from) * value.sweep) as f32).to_bits();
            result.pad2 = source.pad2;
        }
        RATIONAL_QUADRATIC => {
            let whole = [
                Homogeneous::lift(p0, 1.0),
                Homogeneous::lift(p1, value.first_weight),
                Homogeneous::lift(p2, 1.0),
            ];
            let left = if to < 1.0 {
                split_quad(whole, to, Homogeneous::lerp).0
            } else {
                whole
            };
            let [a, b, c] = if from > 0.0 {
                split_quad(left, relative, Homogeneous::lerp).1
            } else {
                left
            };
            result.p0 = if from > 0.0 {
                a.project().point()
            } else {
                source.p0
            };
            result.p1 = b.project().point();
            result.p2 = if to < 1.0 {
                c.project().point()
            } else {
                source.p2
            };
            result.pad0 = ((b.weight / (a.weight * c.weight).sqrt()) as f32).to_bits();
        }
        RATIONAL_CUBIC => {
            let whole = [
                Homogeneous::lift(p0, 1.0),
                Homogeneous::lift(p1, value.first_weight),
                Homogeneous::lift(p2, value.second_weight),
                Homogeneous::lift(p3, 1.0),
            ];
            let left = if to < 1.0 {
                split_cubic(whole, to, Homogeneous::lerp).0
            } else {
                whole
            };
            let [a, b, c, d] = if from > 0.0 {
                split_cubic(left, relative, Homogeneous::lerp).1
            } else {
                left
            };
            let first = a.weight.cbrt();
            let last = d.weight.cbrt();
            result.p0 = if from > 0.0 {
                a.project().point()
            } else {
                source.p0
            };
            result.p1 = b.project().point();
            result.p2 = c.project().point();
            result.p3 = if to < 1.0 {
                d.project().point()
            } else {
                source.p3
            };
            result.pad0 = ((b.weight / (first * first * last)) as f32).to_bits();
            result.pad1 = ((c.weight / (first * last * last)) as f32).to_bits();
        }
        _ => unreachable!("admitted native segment"),
    }
    result
}
