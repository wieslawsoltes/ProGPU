//! Direct frames reuse native geometry writers without semantic-frame shortcuts.
use super::*;
use crate::native_scene::direct::{
    NativeDirectDashStyle, NativeDirectGeometry, NativeDirectPolyline, NativeDirectSpline,
};

fn selected<T>(values: &[T], offset: usize, count: usize) -> Result<&[T], Error> {
    let end = offset.checked_add(count).ok_or(Error::InvalidInput)?;
    values.get(offset..end).ok_or(Error::InvalidInput)
}
fn descriptor(p: &NativeDirectPolyline) -> wire::Stroke {
    wire::Stroke {
        struct_size: wire::Stroke::WIRE_SIZE as u32,
        kind: SCENE_STROKE_POLYLINE,
        flags: p.flags & !(POLYLINE_START_CAP_MASK | POLYLINE_END_CAP_MASK | POLYLINE_JOIN_MASK),
        point_offset: p.point_offset as u64,
        point_count: p.point_count as u64,
        color: p.color,
        transform: p.transform,
        stroke_thickness: p.stroke_thickness,
        miter_limit: p.miter_limit,
        start_cap: (p.flags & POLYLINE_START_CAP_MASK) >> POLYLINE_START_CAP_SHIFT,
        end_cap: (p.flags & POLYLINE_END_CAP_MASK) >> POLYLINE_END_CAP_SHIFT,
        line_join: (p.flags & POLYLINE_JOIN_MASK) >> POLYLINE_JOIN_SHIFT,
        ..Default::default()
    }
}
fn with_dash(
    mut s: wire::Stroke,
    p: &NativeDirectPolyline,
    styles: &[NativeDirectDashStyle],
) -> Result<wire::Stroke, Error> {
    if p.dash_style != 0 {
        let d = styles
            .get((p.dash_style - 1) as usize)
            .ok_or(Error::InvalidInput)?;
        if d.interval_count > usize::MAX / 2 {
            return Err(Error::InvalidInput);
        }
        s.dash_interval_offset = d.interval_offset as u64;
        s.dash_interval_count = d.interval_count as u64;
        s.dash_offset = d.offset;
        s.dash_cap = d.cap;
    }
    Ok(s)
}
fn spline_descriptor(s: &NativeDirectSpline) -> wire::Stroke {
    wire::Stroke {
        kind: SCENE_STROKE_SPLINE,
        degree: s.degree,
        knot_offset: s.knot_offset as u64,
        knot_count: s.knot_count as u64,
        weight_offset: s.weight_offset as u64,
        weight_count: s.weight_count as u64,
        ..descriptor(&s.stroke)
    }
}
fn add_capacity(total: &mut (usize, usize), n: (usize, usize)) -> Result<(), Error> {
    total.0 = total
        .0
        .checked_add(n.0)
        .filter(|&v| v <= u32::MAX as usize)
        .ok_or(Error::InvalidInput)?;
    total.1 = total.1.checked_add(n.1).ok_or(Error::InvalidInput)?;
    Ok(())
}
fn payload_brush(p: &wire::GeometryPrimitive) -> bool {
    matches!(
        p.kind,
        GEOMETRY_QUADRATIC_BEZIER
            | GEOMETRY_CUBIC_BEZIER
            | GEOMETRY_ARC
            | GEOMETRY_PATH_CAP
            | GEOMETRY_PATH_JOIN
    ) || p.kind == GEOMETRY_LINE
        && (p.flags & (PRIMITIVE_START_CAP_MASK | PRIMITIVE_END_CAP_MASK) != 0
            || p.flags & (PRIMITIVE_FLAG_HAIRLINE | PRIMITIVE_FLAG_FIXED_DEVICE_STROKE) == 0
                && affine_stroke(p.transform))
}
fn spline_capacity(
    s: &NativeDirectSpline,
    points: &[wire::Point],
    knots: &[f64],
    weights: &[f64],
    g: &NativeDirectGeometry,
    sampled: &mut [wire::Point; 101],
    work: &mut Vec<[f32; 3]>,
) -> Result<(usize, (usize, usize)), Error> {
    if s.reserved != 0 || s.degree > 1 << 20 {
        return Err(Error::InvalidInput);
    }
    if points.len() < 2 || knots.is_empty() {
        return Ok((0, (0, 0)));
    }
    let raw = spline_descriptor(s);
    let domain = spline::domain(&raw, knots);
    let count = if domain.is_none() {
        points.len() - 1
    } else {
        spline::count(&raw, points)?
    };
    if count == 0 {
        return Ok((0, (0, 0)));
    }
    // Source first checks the solid upper bound, before looking up a dash style.
    let n = if domain.is_none() {
        points.len()
    } else {
        count + 1
    };
    let solid_points = if domain.is_none() {
        points
    } else {
        &sampled[..n]
    };
    let capacity = dash::capacity(&raw, solid_points, &g.doubles)?;
    if s.stroke.dash_style == 0 {
        return Ok((count, capacity));
    }
    let d = with_dash(raw, &s.stroke, &g.dash_styles)?;
    let capacity = if domain.is_none() {
        dash::capacity(&d, points, &g.doubles)?
    } else {
        spline::sample_with_work(&d, points, knots, weights, count, sampled, work)?;
        dash::capacity(&d, &sampled[..=count], &g.doubles)?
    };
    Ok((count, capacity))
}

pub(crate) struct CompiledDirectGeometry {
    pub(crate) vertices: Vec<VectorVertex>,
    pub(crate) indices: Vec<u32>,
    pub(crate) colors: Vec<wire::Color>,
}

/// Full original direct capacity phase followed by ordered private emission.
/// No admitted scene, target localization or semantic collapsed-transform early
/// return is introduced by this shared writer bridge.
pub(crate) fn compile(g: &NativeDirectGeometry) -> Result<CompiledDirectGeometry, Error> {
    for style in &*g.dash_styles {
        let values = selected(&g.doubles, style.interval_offset, style.interval_count)?;
        if values.is_empty()
            || !style.offset.is_finite()
            || style.cap > STROKE_CAP_TRIANGLE
            || style.reserved != 0
            || values.iter().any(|v| !v.is_finite() || *v < 0.0)
        {
            return Err(Error::InvalidInput);
        }
    }
    let mut capacity = (0, 0);
    for p in &*g.primitives {
        add_capacity(&mut capacity, geometry::capacity(p)?)?;
    }
    for p in &*g.polylines {
        let points = selected(&g.points, p.point_offset, p.point_count)?;
        let d = with_dash(descriptor(p), p, &g.dash_styles)?;
        add_capacity(&mut capacity, dash::capacity(&d, points, &g.doubles)?)?;
    }
    let mut maximum_degree = 0;
    for s in &*g.splines {
        if s.degree > 1 << 20 {
            return Err(Error::InvalidInput);
        }
        maximum_degree = maximum_degree.max(s.degree as usize);
    }
    let mut work = allocate(maximum_degree + 1)?;
    let mut sampled = [wire::Point::default(); 101];
    let mut counts = allocate(g.splines.len())?;
    for s in &*g.splines {
        let points = selected(&g.points, s.stroke.point_offset, s.stroke.point_count)?;
        let knots = selected(&g.doubles, s.knot_offset, s.knot_count)?;
        let weights = selected(&g.doubles, s.weight_offset, s.weight_count)?;
        let (count, n) = spline_capacity(s, points, knots, weights, g, &mut sampled, &mut work)?;
        add_capacity(&mut capacity, n)?;
        if knots.iter().chain(weights).any(|v| !v.is_finite()) {
            return Err(Error::InvalidInput);
        }
        counts.push(count);
    }
    let mut out = Output::default();
    out.reserve(capacity.0, capacity.1)?;
    let brush_capacity = g
        .primitives
        .len()
        .checked_add(g.polylines.len())
        .and_then(|n| n.checked_add(g.splines.len()))
        .and_then(|n| n.checked_add(1))
        .ok_or(Error::Capacity)?;
    let mut colors = allocate(brush_capacity)?;
    colors.push(wire::Color::default());
    for p in &*g.primitives {
        let brush = if payload_brush(p) {
            let index = colors.len();
            colors.push(p.color);
            index as f32
        } else {
            0.0
        };
        geometry::append(p, brush, &mut out)?;
    }
    for p in &*g.polylines {
        let brush = colors.len() as f32;
        colors.push(p.color);
        let points = selected(&g.points, p.point_offset, p.point_count)?;
        let d = with_dash(descriptor(p), p, &g.dash_styles)?;
        stroke::polyline_prevalidated(&d, points, &g.doubles, brush, &mut out)?;
    }
    for (s, count) in g.splines.iter().zip(counts) {
        let brush = if count == 0 {
            0.0
        } else {
            let index = colors.len();
            colors.push(s.stroke.color);
            index as f32
        };
        let points = selected(&g.points, s.stroke.point_offset, s.stroke.point_count)?;
        let knots = selected(&g.doubles, s.knot_offset, s.knot_count)?;
        let weights = selected(&g.doubles, s.weight_offset, s.weight_count)?;
        let raw = spline_descriptor(s);
        if spline::domain(&raw, knots).is_none() {
            // This fallback intentionally precedes the zero-count shortcut.
            let d = with_dash(raw, &s.stroke, &g.dash_styles)?;
            stroke::polyline(&d, points, &g.doubles, brush, &mut out)?;
        } else if count != 0 {
            if count >= sampled.len() {
                return Err(Error::InvalidInput);
            }
            spline::sample_with_work(&raw, points, knots, weights, count, &mut sampled, &mut work)?;
            let mut d = with_dash(raw, &s.stroke, &g.dash_styles)?;
            d.point_offset = 0;
            d.point_count = count as u64 + 1;
            stroke::polyline(&d, &sampled[..=count], &g.doubles, brush, &mut out)?;
        }
    }
    Ok(CompiledDirectGeometry {
        vertices: out.vertices,
        indices: out.indices,
        colors,
    })
}
