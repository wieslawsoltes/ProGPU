//! Shared analytic arcs, WPF endpoint cubics, and exact intrinsic ellipse mapping.
use super::*;
use crate::vector::{ArcCenter, ArcSegment, SweepDirection};
use std::f32::consts::{PI, TAU};

#[derive(Clone, Copy)]
pub(super) struct Endpoint {
    pub start: Point,
    pub end: Point,
    pub radii: [f32; 2],
    pub degrees: f32,
    pub large: bool,
    pub clockwise: bool,
}

impl Endpoint {
    pub fn resolve(self) -> Option<PathSegment> {
        let arc = ArcSegment {
            end: xy(self.end),
            size: self.radii,
            rotation: self.degrees,
            large: self.large,
            sweep: if self.clockwise {
                SweepDirection::Clockwise
            } else {
                SweepDirection::Counterclockwise
            },
        };
        let center = arc.center(xy(self.start))?;
        Some(PathSegment {
            p0: self.start,
            p1: self.end,
            p2: point(center.center),
            p3: point(center.radii),
            kind: PATH_SEGMENT_ARC,
            pad0: center.theta.to_bits(),
            pad1: center.delta.to_bits(),
            pad2: (self.degrees * PI / 180.0).to_bits(),
        })
    }

    /// The original WPF ArcToBezier route used before per-point snapping.
    pub fn wpf_cubics(self) -> Option<Cubics> {
        const FUZZ: f32 = 1.0e-6;
        const FUZZ_SQUARED: f32 = 1.0e-12;
        const DEGREES_TO_RADIANS: f32 = 0.017_453_292_519_943_295_f64 as f32;
        if !self.degrees.is_finite()
            || !self
                .radii
                .into_iter()
                .chain(xy(self.start))
                .chain(xy(self.end))
                .all(f32::is_finite)
        {
            return None;
        }
        let mut x = 0.5 * (self.end.x - self.start.x);
        let mut y = 0.5 * (self.end.y - self.start.y);
        let mut chord = x * x + y * y;
        if chord < FUZZ_SQUARED {
            return None;
        }
        let [mut rx, mut ry] = self.radii.map(f32::abs);
        if rx * rx <= chord * FUZZ_SQUARED || ry * ry <= chord * FUZZ_SQUARED {
            return None;
        }
        let (cosine, sine) = if self.degrees.abs() >= FUZZ {
            let inverse_rotation = -self.degrees * DEGREES_TO_RADIANS;
            let (cosine, sine) = (inverse_rotation.cos(), inverse_rotation.sin());
            let rotated_x = x * cosine - y * sine;
            y = x * sine + y * cosine;
            x = rotated_x;
            (cosine, sine)
        } else {
            (1.0, 0.0)
        };
        x /= rx;
        y /= ry;
        chord = x * x + y * y;
        let (cx, cy, zero_center) = if chord > 1.0 {
            let scale = chord.sqrt();
            rx *= scale;
            ry *= scale;
            x /= scale;
            y /= scale;
            (0.0, 0.0, true)
        } else {
            if chord <= 0.0 || chord.is_nan() {
                return None;
            }
            let scale = ((1.0 - chord) / chord).sqrt();
            if self.large != self.clockwise {
                (-scale * y, scale * x, false)
            } else {
                (scale * y, -scale * x, false)
            }
        };
        let mut first = [-x - cx, -y - cy];
        let last = [x - cx, y - cy];
        let m00 = cosine * rx;
        let m01 = -sine * rx;
        let m10 = sine * ry;
        let m11 = cosine * ry;
        let mut tx = 0.5 * (self.end.x + self.start.x);
        let mut ty = 0.5 * (self.end.y + self.start.y);
        if !zero_center {
            tx += m00 * cx + m10 * cy;
            ty += m01 * cx + m11 * cy;
        }
        let map = |[x, y]: [f32; 2]| Point {
            x: m00 * x + m10 * y + tx,
            y: m01 * x + m11 * y + ty,
        };
        let mut cosine_piece = first[0] * last[0] + first[1] * last[1];
        let mut sine_piece = first[0] * last[1] - first[1] * last[0];
        let count = match (cosine_piece >= 0.0, self.large) {
            (true, true) => 4,
            (true, false) => 1,
            (false, true) => 3,
            (false, false) => 2,
        };
        if count != 1 {
            let mut angle = sine_piece.atan2(cosine_piece);
            if self.clockwise && angle < 0.0 {
                angle += TAU;
            } else if !self.clockwise && angle > 0.0 {
                angle -= TAU;
            }
            angle /= count as f32;
            cosine_piece = angle.cos();
            sine_piece = angle.sin();
        }
        let a = 0.5 * (1.0 + f64::from(cosine_piece));
        let squared = 1.0 - a;
        let mut distance = 0.0f32;
        if a >= 0.0 && squared > 0.0 {
            let denominator = squared.sqrt();
            let numerator = 1.333_333_333_333_333_3 * (1.0 - a.sqrt());
            if numerator > denominator * f64::from(FUZZ) {
                distance = (numerator / denominator) as f32;
            }
        }
        if !self.clockwise {
            distance = -distance;
        }
        let mut tangent = [-distance * first[1], distance * first[0]];
        let mut start = self.start;
        let mut output = Cubics {
            segments: [PathSegment::default(); 4],
            count,
        };
        for (index, piece) in output.segments[..count].iter_mut().enumerate() {
            let final_piece = index + 1 == count;
            let next = if final_piece {
                last
            } else {
                [
                    first[0] * cosine_piece - first[1] * sine_piece,
                    first[0] * sine_piece + first[1] * cosine_piece,
                ]
            };
            let next_tangent = [-distance * next[1], distance * next[0]];
            let p1 = map([first[0] + tangent[0], first[1] + tangent[1]]);
            let p2 = map([next[0] - next_tangent[0], next[1] - next_tangent[1]]);
            let p3 = if final_piece { self.end } else { map(next) };
            if ![p1, p2, p3].into_iter().flat_map(xy).all(f32::is_finite) {
                return None;
            }
            *piece = PathSegment {
                p0: start,
                p1,
                p2,
                p3,
                kind: PATH_SEGMENT_CUBIC,
                ..Default::default()
            };
            start = p3;
            first = next;
            tangent = next_tangent;
        }
        Some(output)
    }
}

pub(super) struct Cubics {
    segments: [PathSegment; 4],
    count: usize,
}

impl Cubics {
    pub fn as_slice(&self) -> &[PathSegment] {
        &self.segments[..self.count]
    }
}

pub(super) fn extrema(segment: PathSegment, degrees: f32) -> [Option<Point>; 4] {
    let theta = f32::from_bits(segment.pad0);
    let sweep = f32::from_bits(segment.pad1);
    let rotation = f32::from_bits(segment.pad2);
    let center = ArcCenter {
        center: xy(segment.p2),
        radii: xy(segment.p3),
        theta,
        delta: sweep,
    };
    let (cosine, sine) = (rotation.cos(), rotation.sin());
    let x = (-segment.p3.y * sine).atan2(segment.p3.x * cosine);
    let y = (segment.p3.y * cosine).atan2(segment.p3.x * sine);
    [x, x + PI, y, y + PI].map(|angle| {
        within_sweep(angle, theta, sweep).then(|| point(center.evaluate(degrees, angle)))
    })
}

fn within_sweep(angle: f32, theta: f32, sweep: f32) -> bool {
    const EPSILON: f32 = 0.00001;
    if ![angle, theta, sweep].into_iter().all(f32::is_finite) || sweep.abs() <= EPSILON {
        return false;
    }
    if sweep.abs() >= TAU - EPSILON {
        return true;
    }
    let distance = if sweep > 0.0 {
        angle - theta
    } else {
        theta - angle
    };
    let wrapped = distance % TAU;
    let normalized = if wrapped < 0.0 {
        wrapped + TAU
    } else {
        wrapped
    };
    normalized <= sweep.abs() + EPSILON
}

pub(super) fn transformed(mut source: PathSegment, transform: [f64; 6]) -> Option<PathSegment> {
    let [theta, delta, rotation] =
        [source.pad0, source.pad1, source.pad2].map(|bits| f64::from(f32::from_bits(bits)));
    let [rx, ry] = xy(source.p3).map(f64::from);
    if ![theta, delta, rotation].into_iter().all(f64::is_finite) || rx <= 0.0 || ry <= 0.0 {
        return None;
    }
    source.p0 = bounds::map_point(source.p0, transform)?;
    source.p1 = bounds::map_point(source.p1, transform)?;
    source.p2 = bounds::map_point(source.p2, transform)?;
    let [a, b, c, d, _, _] = transform;
    if [a, b, c, d] == [1.0, 0.0, 0.0, 1.0] {
        return Some(source);
    }
    let (cosine, sine) = (rotation.cos(), rotation.sin());
    let [ux, uy] = [rx * cosine, rx * sine];
    let [vx, vy] = [-ry * sine, ry * cosine];
    let [ux, uy] = [ux * a + uy * c, ux * b + uy * d];
    let [vx, vy] = [vx * a + vy * c, vx * b + vy * d];
    let xx = ux * ux + vx * vx;
    let xy = ux * uy + vx * vy;
    let yy = uy * uy + vy * vy;
    let eigenvalue = (xx + yy) * 0.5 + ((xx - yy) * 0.5).hypot(xy);
    let det = ux * vy - uy * vx;
    if !eigenvalue.is_finite() || !det.is_finite() || eigenvalue <= 0.0 || det == 0.0 {
        return None;
    }
    let rx = eigenvalue.sqrt();
    let ry = det.abs() / rx;
    if ![rx, ry].into_iter().all(finite_f32) || rx as f32 <= 0.0 || ry as f32 <= 0.0 {
        return None;
    }
    let mut axis = [xy, eigenvalue - xx];
    let other = [eigenvalue - yy, xy];
    if other[0].hypot(other[1]) > axis[0].hypot(axis[1]) {
        axis = other;
    }
    let length = axis[0].hypot(axis[1]);
    if !length.is_finite() {
        return None;
    }
    let [axis_x, axis_y] = if length == 0.0 {
        [1.0, 0.0]
    } else {
        [axis[0] / length, axis[1] / length]
    };
    let sx = f64::from(source.p0.x - source.p2.x);
    let sy = f64::from(source.p0.y - source.p2.y);
    let x = (sx * axis_x + sy * axis_y) / rx;
    let y = (sx * -axis_y + sy * axis_x) / ry;
    let length = x.hypot(y);
    if !length.is_finite() || length == 0.0 {
        return None;
    }
    let angles = [
        (y / length).atan2(x / length),
        if det > 0.0 { delta } else { -delta },
        axis_y.atan2(axis_x),
    ];
    if !angles.into_iter().all(finite_f32) {
        return None;
    }
    let [pad0, pad1, pad2] = angles.map(|value| (value as f32).to_bits());
    source.p3 = Point {
        x: rx as f32,
        y: ry as f32,
    };
    source.pad0 = pad0;
    source.pad1 = pad1;
    source.pad2 = pad2;
    Some(source)
}

pub(super) fn collapsed_cubics(
    segment: PathSegment,
    mut emit: impl FnMut(PathSegment, bool) -> Result<()>,
) -> Result<()> {
    let sweep = f32::from_bits(segment.pad1);
    let full_ellipse = segment.p0 == segment.p1 && (sweep.abs() - TAU).abs() <= 0.000001;
    let radii = xy(segment.p3);
    let mut request = Endpoint {
        start: segment.p0,
        end: segment.p1,
        radii,
        degrees: f32::from_bits(segment.pad2) * 180.0 / PI,
        large: !full_ellipse && sweep.abs() > PI,
        clockwise: sweep > 0.0,
    };
    if full_ellipse {
        let [x, y] = [
            2.0 * f64::from(segment.p2.x) - f64::from(segment.p0.x),
            2.0 * f64::from(segment.p2.y) - f64::from(segment.p0.y),
        ];
        if !finite_f32(x) || !finite_f32(y) {
            return Err(MilStatus::InvalidGraph);
        }
        request.end = Point {
            x: x as f32,
            y: y as f32,
        };
        let cubics = request.wpf_cubics().ok_or(MilStatus::UnsupportedCommand)?;
        for &piece in cubics.as_slice() {
            emit(piece, false)?;
        }
        request.start = request.end;
        request.end = segment.p1;
    }
    let cubics = request.wpf_cubics().ok_or(MilStatus::UnsupportedCommand)?;
    for (index, &piece) in cubics.as_slice().iter().enumerate() {
        emit(piece, index + 1 == cubics.count)?;
    }
    Ok(())
}

fn xy(point: Point) -> [f32; 2] {
    [point.x, point.y]
}
fn point([x, y]: [f32; 2]) -> Point {
    Point { x, y }
}
