//! Original scalar polynomial roots and endpoint admission, without FMA.
#[derive(Clone, Copy, Default)]
pub(super) struct Roots {
    pub values: [f32; 3],
    pub count: usize,
}
pub(super) fn quadratic(a: f32, b: f32, c: f32) -> Roots {
    let mut result = Roots::default();
    if a.abs() < 0.00001 {
        if b.abs() > 0.00001 {
            result.values[0] = -c / b;
            result.count = 1;
        }
        return result;
    }
    let discriminant = b * b - 4.0 * a * c;
    if discriminant == 0.0 {
        result.values[0] = -b / (2.0 * a);
        result.count = 1;
    } else if discriminant > 0.0 {
        let root = discriminant.sqrt();
        result.values[0] = (-b - root) / (2.0 * a);
        result.values[1] = (-b + root) / (2.0 * a);
        result.count = 2;
    }
    result
}
pub(super) const CURVE_ROOT_STEPS: usize = 8;
/// The cubic with these Bernstein values, at `t`.
///
/// A cubic crosses the sample row where the cubic with the Bernstein values of y - sample_y is
/// zero. Closed-form roots lose the crossings of nearly straight curves to rounding, which leaves
/// a row's winding open and draws a line across the glyph. The curve is split where it turns in y
/// instead: whether a part crosses the row follows from the side of its two ends alone,
/// neighbouring parts share an end, and the ends of the curve are compared as those of a line
/// are. The crossings of a closed contour therefore cancel whatever the rounding is.
pub(super) fn cubic_value(k: [f32; 4], t: f32) -> f32 {
    let s = 1.0 - t;
    ((k[0] * s + 3.0 * k[1] * t) * s + 3.0 * k[2] * t * t) * s + k[3] * t * t * t
}
/// The parameters where the cubic turns, in order. One that is absent is 0.
pub(super) fn cubic_turns(k: [f32; 4]) -> [f32; 2] {
    let d0 = k[1] - k[0];
    let d1 = k[2] - k[1];
    let d2 = k[3] - k[2];
    let discriminant = d1 * d1 - d0 * d2;
    if discriminant <= 0.0 {
        return [0.0, 0.0];
    }
    // Roots of d0 (1-t)^2 + 2 d1 t (1-t) + d2 t^2 as t / (1-t), without cancellation.
    let sign = if d1 >= 0.0 { 1.0 } else { -1.0 };
    let q = -(d1 + sign * discriminant.sqrt());
    let first = if q * d2 > 0.0 { q / (q + d2) } else { 0.0 };
    let second = if q * d0 > 0.0 { d0 / (d0 + q) } else { 0.0 };
    if second < first {
        [second, first]
    } else {
        [first, second]
    }
}
/// The crossing between two parameters whose values lie on different sides of zero.
pub(super) fn cubic_root_between(k: [f32; 4], start: f32, end: f32, rising: bool) -> f32 {
    let mut low = start;
    let mut high = end;
    let mut t = 0.5 * (start + end);
    for _ in 0..CURVE_ROOT_STEPS {
        let value = cubic_value(k, t);
        if (value <= 0.0) == rising {
            low = t;
        } else {
            high = t;
        }
        let s = 1.0 - t;
        let slope =
            3.0 * ((k[1] - k[0]) * s * s + 2.0 * (k[2] - k[1]) * s * t + (k[3] - k[2]) * t * t);
        let next = t - value / if slope == 0.0 { 1.0 } else { slope };
        t = if slope != 0.0 && (low..=high).contains(&next) {
            next
        } else {
            0.5 * (low + high)
        };
    }
    t
}
pub(super) fn valid(t: f32, derivative_y: f32, sample_y: f32, start_y: f32, end_y: f32) -> bool {
    if t < 0.005 {
        if derivative_y > 0.0 {
            sample_y >= start_y
        } else {
            derivative_y < 0.0 && sample_y < start_y
        }
    } else if t > 0.995 {
        if derivative_y > 0.0 {
            sample_y < end_y
        } else {
            derivative_y < 0.0 && sample_y >= end_y
        }
    } else {
        true
    }
}
