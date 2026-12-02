//! Native query recorder endpoint arcs and the neutral double cubic producer.
use super::{E, PathSegment, Point, finite};
use std::{f32::consts::PI as PI_F32, f64::consts::PI};

#[derive(Clone, Copy, Debug)]
pub(super) struct EndpointArc {
    pub(super) end: Point,
    radii: [f32; 2],
    degrees: f32,
    clockwise: bool,
    large: bool,
}
impl EndpointArc {
    pub(super) fn is_line(self) -> bool {
        self.radii.contains(&0.0)
    }

    pub(super) fn source(self) -> crate::native_geometry::NativeEndpointArc {
        crate::native_geometry::NativeEndpointArc {
            end: self.end,
            radii: self.radii,
            rotation_degrees: self.degrees,
            clockwise: self.clockwise,
            large: self.large,
        }
    }

    pub(super) fn from_endpoint(arc: crate::native_geometry::NativeEndpointArc) -> Result<Self, E> {
        if !finite(arc.end)
            || !arc.rotation_degrees.is_finite()
            || arc.radii.into_iter().any(|r| !r.is_finite() || r < 0.0)
        {
            return Err(E::InvalidArgument);
        }
        Ok(Self {
            end: arc.end,
            radii: arc.radii,
            degrees: arc.rotation_degrees,
            clockwise: arc.clockwise,
            large: arc.large,
        })
    }
    pub(super) fn record(segment: PathSegment) -> Result<(Self, Option<Self>), E> {
        let [theta, sweep, rotation] =
            [segment.pad0, segment.pad1, segment.pad2].map(f32::from_bits);
        if ![theta, sweep, rotation].into_iter().all(f32::is_finite)
            || !finite(segment.p1)
            || !finite(segment.p2)
            || !finite(segment.p3)
            || segment.p3.x <= 0.0
            || segment.p3.y <= 0.0
            || sweep.abs() > 2.0 * PI_F32 + 0.000001
        {
            return Err(E::InvalidArgument);
        }
        let degrees = rotation * (180.0 / PI_F32);
        if !degrees.is_finite() {
            return Err(E::InvalidArgument);
        }
        let final_arc = Self {
            end: segment.p1,
            radii: [segment.p3.x, segment.p3.y],
            degrees,
            clockwise: sweep >= 0.0,
            large: false,
        };
        if sweep.abs() <= PI_F32 {
            return Ok((final_arc, None));
        }
        let angle = theta + sweep * 0.5;
        let x = segment.p3.x * angle.cos();
        let y = segment.p3.y * angle.sin();
        let cosine = rotation.cos();
        let sine = rotation.sin();
        let end = Point {
            x: segment.p2.x + x * cosine - y * sine,
            y: segment.p2.y + x * sine + y * cosine,
        };
        if !finite(end) {
            return Err(E::InvalidArgument);
        }
        Ok((Self { end, ..final_arc }, Some(final_arc)))
    }

    pub(super) fn cubics(self, start: Point) -> Result<Cubics, E> {
        let mut output = Cubics::default();
        if start == self.end || self.radii.contains(&0.0) {
            return Ok(output);
        }

        let phi = nearest_turn(f64::from(self.degrees)) * PI / 180.0;
        let cosine = phi.cos();
        let sine = phi.sin();
        let half_dx = (f64::from(start.x) - f64::from(self.end.x)) * 0.5;
        let half_dy = (f64::from(start.y) - f64::from(self.end.y)) * 0.5;
        let local_x = cosine * half_dx + sine * half_dy;
        let local_y = -sine * half_dx + cosine * half_dy;
        let [mut rx, mut ry] = self.radii.map(|radius| f64::from(radius).abs());
        let mut rx2 = rx * rx;
        let mut ry2 = ry * ry;
        let scale = local_x * local_x / rx2 + local_y * local_y / ry2;
        if !scale.is_finite() {
            return Err(E::InvalidArgument);
        }
        if scale > 1.0 {
            let factor = scale.sqrt();
            rx *= factor;
            ry *= factor;
            rx2 = rx * rx;
            ry2 = ry * ry;
        }
        let numerator = (rx2 * ry2 - rx2 * local_y * local_y - ry2 * local_x * local_x).max(0.0);
        let denominator = rx2 * local_y * local_y + ry2 * local_x * local_x;
        let sign = if self.large == self.clockwise {
            -1.0
        } else {
            1.0
        };
        let coefficient = if denominator == 0.0 {
            0.0
        } else {
            sign * (numerator / denominator).sqrt()
        };
        let center_x = coefficient * rx * local_y / ry;
        let center_y = -coefficient * ry * local_x / rx;
        let center = [
            cosine * center_x - sine * center_y
                + (f64::from(start.x) + f64::from(self.end.x)) * 0.5,
            sine * center_x
                + cosine * center_y
                + (f64::from(start.y) + f64::from(self.end.y)) * 0.5,
        ];
        let ux = (local_x - center_x) / rx;
        let uy = (local_y - center_y) / ry;
        let vx = (-local_x - center_x) / rx;
        let vy = (-local_y - center_y) / ry;
        let first = uy.atan2(ux);
        let mut delta = (ux * vy - uy * vx).atan2(ux * vx + uy * vy);
        if !self.clockwise && delta > 0.0 {
            delta -= 2.0 * PI;
        } else if self.clockwise && delta < 0.0 {
            delta += 2.0 * PI;
        }
        output.count = (delta.abs() / (PI * 0.5)).ceil().clamp(1.0, 4.0) as usize;
        let step = delta / output.count as f64;
        let mut current = start;
        let point = |angle: f64| {
            let x = rx * angle.cos();
            let y = ry * angle.sin();
            [
                center[0] + cosine * x - sine * y,
                center[1] + sine * x + cosine * y,
            ]
        };
        let derivative = |angle: f64| {
            let x = -rx * angle.sin();
            let y = ry * angle.cos();
            [cosine * x - sine * y, sine * x + cosine * y]
        };
        for index in 0..output.count {
            let from = first + step * index as f64;
            let to = from + step;
            let alpha = 4.0 / 3.0 * (step * 0.25).tan();
            let p = if index + 1 == output.count {
                [f64::from(self.end.x), f64::from(self.end.y)]
            } else {
                point(to)
            };
            let tangent0 = derivative(from);
            let tangent1 = derivative(to);
            let a = [
                f64::from(current.x) + alpha * tangent0[0],
                f64::from(current.y) + alpha * tangent0[1],
            ];
            let b = [p[0] - alpha * tangent1[0], p[1] - alpha * tangent1[1]];
            output.pieces[index] = [narrow(a)?, narrow(b)?, narrow(p)?];
            current = output.pieces[index][2];
        }
        Ok(output)
    }
}

/// The source's IEEE remainder on a full turn, including ties-to-even and the
/// sign of a zero remainder. Taking the modulo first keeps huge angles bounded.
fn nearest_turn(degrees: f64) -> f64 {
    let remainder = degrees % 360.0;
    let absolute = remainder.abs();
    if absolute > 180.0 || absolute == 180.0 && (degrees % 720.0).abs() > 180.0 {
        remainder - 360.0f64.copysign(remainder)
    } else {
        remainder
    }
}

pub(super) fn narrow([x, y]: [f64; 2]) -> Result<Point, E> {
    if [x, y]
        .into_iter()
        .any(|v| !v.is_finite() || v.abs() > f64::from(f32::MAX))
    {
        return Err(E::InvalidArgument);
    }
    Ok(Point {
        x: x as f32,
        y: y as f32,
    })
}

#[derive(Default)]
pub(super) struct Cubics {
    pieces: [[Point; 3]; 4],
    count: usize,
}
impl Cubics {
    pub(super) fn is_empty(&self) -> bool {
        self.count == 0
    }
    pub(super) fn iter(&self) -> impl Iterator<Item = [Point; 3]> + '_ {
        self.pieces[..self.count].iter().copied()
    }
}
