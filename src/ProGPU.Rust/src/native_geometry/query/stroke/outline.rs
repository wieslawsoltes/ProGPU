//! Independent neutral widened contour output, retaining its cubic transcript.
use super::GeometryQueryPen;
use super::{
    Affine2d, Cap, E, Join, Line, NativeGeometryPath, Point, Polyline, Style, World, append, dash,
    finite, flatten, hit, polylines,
};
use crate::native_geometry::{
    GeometryQueryFigure, ImageRect, NativeFillMode, NativeSimplifiedGeometrySink, PathSegment,
    query::{
        bounds::Bounds,
        polygon::{self, Relation},
    },
};

mod pieces;
mod side;
mod topology;
use pieces::{Outline, offset, subtract, transform};
use side::{LineFrame, Side};

/// Owned canonical line and cubic contours of a neutral native stroke.
///
/// Contours retain source replay order and end with the actual closing edge
/// when needed. The fill rule is always nonzero for widening.
#[derive(Clone, Debug)]
pub struct NativeWidenedPath {
    segments: Vec<PathSegment>,
}
impl NativeWidenedPath {
    /// Borrow the immutable contour transcript.
    pub fn segments(&self) -> &[PathSegment] {
        &self.segments
    }

    /// Take ownership of the complete original contour transcript.
    pub fn into_segments(self) -> Vec<PathSegment> {
        self.segments
    }

    /// Original nonzero fill rule for the outline.
    pub const fn fill_rule(&self) -> u32 {
        crate::native_scene::wire::constants::FILL_RULE_NON_ZERO
    }
}

impl NativeGeometryPath {
    /// Return the widened, then world-transformed, canonical stroke contours.
    pub fn widen(
        &self,
        pen: GeometryQueryPen,
        dashes: &[f32],
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<NativeWidenedPath, E> {
        let outlines = widen(self, pen, dashes, tolerance, world)?;
        let identity = World::new(None)?;
        let mut segments = Vec::new();
        let capacity = outlines
            .iter()
            .try_fold(0usize, |count, outline| {
                count.checked_add(outline.edges.len())?.checked_add(1)
            })
            .ok_or(E::OutOfMemory)?;
        segments
            .try_reserve_exact(capacity)
            .map_err(|_| E::OutOfMemory)?;
        for outline in outlines {
            outline.export(&mut segments, identity)?;
        }
        if segments.len() > u32::MAX as usize {
            return Err(E::OutOfMemory);
        }
        Ok(NativeWidenedPath { segments })
    }

    /// Measure the actual emitted stroke coverage, including cubic extrema
    /// after the final world transform. An empty stroke has no bounds.
    pub fn stroke_bounds(
        &self,
        pen: GeometryQueryPen,
        dashes: &[f32],
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<Option<ImageRect>, E> {
        let outlines = widen(self, pen, dashes, tolerance, world)?;
        let mut bounds = Bounds::new();
        for outline in outlines {
            outline.include_bounds(&mut bounds)?;
        }
        bounds.rect()
    }

    pub(in crate::native_geometry::query) fn widen_into_compat(
        &self,
        pen: GeometryQueryPen,
        dashes: &[f32],
        tolerance: f32,
        world: Option<Affine2d>,
        default_style: bool,
        sink: &mut impl NativeSimplifiedGeometrySink,
    ) -> Result<(), E> {
        super::super::compat::tolerance_sq(tolerance)?;
        if !pen.thickness.is_finite() || pen.thickness < 0.0 {
            return Err(E::InvalidArgument);
        }
        let transform = World::new(world)?;
        if pen.thickness == 0.0 {
            sink.set_fill_mode(NativeFillMode::Winding);
            return Ok(());
        }
        if pen.miter_limit < 1.0 {
            return Err(E::Unsupported);
        }
        let style = Style::new(pen, dashes, tolerance)?;
        let outlines = prepare_widen(
            self,
            &style,
            tolerance,
            world.map(|_| transform),
            default_style,
        )?;
        sink.set_fill_mode(NativeFillMode::Winding);
        for outline in outlines {
            sink.begin_figure(outline.start, true);
            for edge in outline.edges {
                if let Some([a, b]) = edge.cubic {
                    sink.add_cubics(&[[a, b, edge.end]]);
                } else {
                    sink.add_lines(&[edge.end]);
                }
            }
            sink.end_figure(true);
        }
        Ok(())
    }
}

/// Synchronous owned native widening over a complete canonical query transport.
pub fn geometry_widen(
    figures: &[GeometryQueryFigure],
    segments: &[PathSegment],
    flags: &[u8],
    pen: GeometryQueryPen,
    dashes: &[f32],
    tolerance: f32,
    world: Option<Affine2d>,
) -> Result<NativeWidenedPath, E> {
    Style::validate_transport(pen, dashes, tolerance)?;
    NativeGeometryPath::new(figures, segments, flags)?.widen(pen, dashes, tolerance, world)
}

fn widen(
    path: &NativeGeometryPath,
    pen: GeometryQueryPen,
    dashes: &[f32],
    tolerance: f32,
    world: Option<Affine2d>,
) -> Result<Vec<Outline>, E> {
    let style = Style::new(pen, dashes, tolerance)?;
    let world = World::new(world)?;
    prepare_widen(path, &style, tolerance, Some(world), false)
}

fn prepare_widen(
    path: &NativeGeometryPath,
    style: &Style<'_>,
    tolerance: f32,
    world: Option<World>,
    default_style: bool,
) -> Result<Vec<Outline>, E> {
    let mut output = Vec::new();
    if style.width == 0.0 {
        return Ok(output);
    }
    let mut polylines = polylines(path, tolerance, style.half_width(), true)?;
    let count = polylines.len();
    for polyline in &mut polylines {
        let caps = style.caps(polyline);
        let first = output.len();
        if polyline.points.len() == 1 {
            if let Some(caps) = style.point_caps(polyline) {
                point_outline(
                    polyline.points[0],
                    style.half_width(),
                    caps,
                    world,
                    &mut output,
                )?;
            }
            continue;
        }
        let dashed = !style.dashes.is_empty();
        let compound = count > 1
            || ((!polyline.closed || dashed) && polyline.points.len() > 2)
            || (polyline.closed && topology::collapsed(&polyline.points, style.width))
            || (polyline.closed
                && (!topology::convex(&polyline.points) || !topology::orient_closed(polyline)));
        if compound {
            widen_polyline(polyline, style, caps, world, true, &mut output)?;
            continue;
        }
        let result = if default_style && polyline.closed && !polyline.round.iter().any(|&v| v) {
            default_closed_outline(&polyline.points, style.half_width(), world, &mut output)
        } else {
            widen_polyline(polyline, style, caps, world, false, &mut output)
        };
        if matches!(result, Err(E::Unsupported)) && (dashed || polyline.closed) {
            output.truncate(first);
            widen_polyline(polyline, style, caps, world, true, &mut output)?;
        } else {
            result?;
        }
    }
    Ok(output)
}

fn point_outline(
    point: Point,
    radius: f64,
    caps: [Cap; 2],
    world: Option<World>,
    output: &mut Vec<Outline>,
) -> Result<(), E> {
    let first = output.len();
    let placement = World::new(Some(Affine2d {
        m11: 1.0,
        m12: 0.0,
        m21: 0.0,
        m22: 1.0,
        m31: point.x,
        m32: point.y,
    }))?;
    for (index, cap) in caps.into_iter().enumerate() {
        if cap != Cap::Flat {
            Outline::terminal(
                Point::default(),
                Point { x: -1.0, y: 0.0 },
                radius,
                cap,
                index == 0,
            )?
            .positive(output)?;
        }
    }
    transform(&mut output[first..], Some(placement))?;
    transform(&mut output[first..], world)
}

pub(super) fn point_bounds(
    point: Point,
    radius: f64,
    caps: [Cap; 2],
    world: Option<World>,
) -> Result<Bounds, E> {
    let mut outlines = Vec::new();
    point_outline(point, radius, caps, world, &mut outlines)?;
    let mut bounds = Bounds::new();
    for outline in outlines {
        outline.include_bounds(&mut bounds)?;
    }
    Ok(bounds)
}

fn widen_polyline(
    polyline: &Polyline,
    style: &Style<'_>,
    caps: [Cap; 2],
    world: Option<World>,
    compound: bool,
    output: &mut Vec<Outline>,
) -> Result<(), E> {
    if !style.dashes.is_empty() {
        return dashed(polyline, style, caps, world, compound, output);
    }
    let mut lines = Vec::new();
    lines
        .try_reserve_exact(polyline.points.len())
        .map_err(|_| E::OutOfMemory)?;
    lines.extend(polyline.edges());
    let round = &polyline.round[1..lines.len()];
    if compound {
        let first = output.len();
        compound_outline(
            &lines,
            round,
            polyline.closed.then_some(polyline.round[0]),
            style,
            caps,
            output,
        )?;
        transform(&mut output[first..], world)
    } else if polyline.closed {
        closed_outline(polyline, &lines, style, world, output)
    } else {
        let first = output.len();
        append(output, side::joined_open(&lines, round, style, caps)?)?;
        transform(&mut output[first..], world)
    }
}

fn dashed(
    polyline: &Polyline,
    style: &Style<'_>,
    caps: [Cap; 2],
    world: Option<World>,
    compound: bool,
    output: &mut Vec<Outline>,
) -> Result<(), E> {
    let first = output.len();
    let runs = dash::Runs::new(polyline, style)?;
    for run in &runs.runs {
        let (lines, round) = runs.of(run);
        let caps = [
            if run.source_start {
                caps[0]
            } else {
                style.dash_cap
            },
            if run.source_end {
                caps[1]
            } else {
                style.dash_cap
            },
        ];
        if compound {
            compound_outline(
                lines,
                round,
                run.closed.then_some(run.closing_round),
                style,
                caps,
                output,
            )?;
        } else if run.closed {
            let mut source = Vec::new();
            source
                .try_reserve_exact(polyline.points.len())
                .map_err(|_| E::OutOfMemory)?;
            source.extend(polyline.edges());
            closed_outline(polyline, &source, style, world, output)?;
        } else {
            let index = output.len();
            append(output, side::joined_open(lines, round, style, caps)?)?;
            transform(&mut output[index..], world)?;
        }
    }
    if runs.terminal {
        let [adjacent, endpoint] = hit::last_pair(&polyline.points);
        for (index, cap) in [style.dash_cap, caps[1]].into_iter().enumerate() {
            if cap == Cap::Flat {
                continue;
            }
            let piece = Outline::terminal(endpoint, adjacent, style.half_width(), cap, index == 0)?;
            if compound {
                piece.positive(output)?;
            } else {
                let start = output.len();
                append(output, piece)?;
                transform(&mut output[start..], world)?;
            }
        }
    }
    if compound {
        transform(&mut output[first..], world)?;
    }
    Ok(())
}

fn compound_outline(
    lines: &[Line],
    round: &[bool],
    closing: Option<bool>,
    style: &Style<'_>,
    caps: [Cap; 2],
    output: &mut Vec<Outline>,
) -> Result<(), E> {
    if lines.is_empty() || round.len() + 1 != lines.len() {
        return Err(E::InvalidArgument);
    }
    let radius = style.half_width();
    let frames = side::frames(lines, radius)?;
    for (line, frame) in lines.iter().zip(&frames) {
        let normal = frame.normal;
        let mut body = Outline::new(offset(line.start, normal, 1.0));
        body.line(subtract(line.start, normal))?;
        body.line(subtract(line.end, normal))?;
        body.line(offset(line.end, normal, 1.0))?;
        body.positive(output)?;
    }
    for (index, &round) in round.iter().enumerate() {
        wedge(
            lines[index],
            lines[index + 1],
            [frames[index], frames[index + 1]],
            round,
            style,
            output,
        )?;
    }
    let first = lines[0];
    let last = lines[lines.len() - 1];
    if let Some(round) = closing {
        wedge(
            last,
            first,
            [frames[lines.len() - 1], frames[0]],
            round,
            style,
            output,
        )?;
    } else {
        add_cap(first.start, first.end, radius, caps[0], output)?;
        add_cap(last.end, last.start, radius, caps[1], output)?;
    }
    Ok(())
}

fn add_cap(
    endpoint: Point,
    adjacent: Point,
    radius: f64,
    cap: Cap,
    output: &mut Vec<Outline>,
) -> Result<(), E> {
    if cap != Cap::Flat {
        Outline::terminal(endpoint, adjacent, radius, cap, false)?.positive(output)?;
    }
    Ok(())
}

fn wedge(
    incoming: Line,
    outgoing: Line,
    [a, b]: [LineFrame; 2],
    round: bool,
    style: &Style<'_>,
    output: &mut Vec<Outline>,
) -> Result<(), E> {
    let [ix, iy] = a.unit;
    let [ox, oy] = b.unit;
    let cross = ix * oy - iy * ox;
    let vertex = incoming.end;
    let kind = style.join.resolved(round);
    let radius = style.half_width();
    if cross.abs() <= 1.0e-6 {
        if kind == Join::Round && ix * ox + iy * oy < 0.0 {
            add_cap(vertex, incoming.start, radius, Cap::Round, output)?;
        }
        return Ok(());
    }
    if vertex != outgoing.start {
        return Err(E::Unsupported);
    }
    let side = if cross > 0.0 { -1.0 } else { 1.0 };
    let mut outer = Side::default();
    outer.join(vertex, a, b, side, kind, radius, style.miter)?;
    let mut wedge = Outline::new(vertex);
    wedge.line(offset(vertex, a.normal, side))?;
    outer.trace_all(&mut wedge)?;
    wedge.line(offset(vertex, b.normal, side))?;
    wedge.positive(output)
}

fn closed_outline(
    polyline: &Polyline,
    lines: &[Line],
    style: &Style<'_>,
    world: Option<World>,
    output: &mut Vec<Outline>,
) -> Result<(), E> {
    if lines.len() < 3 || lines.last().map(|line| line.end) != Some(lines[0].start) {
        return Err(E::Unsupported);
    }
    let radius = style.half_width();
    let frames = side::frames(lines, radius)?;
    let inward = if polygon::area(&polyline.points) < 0.0 {
        -1.0
    } else {
        1.0
    };
    let build = |side: f64, inner: bool| {
        let mut result = Side::default();
        for index in 0..lines.len() {
            let prev = (index + lines.len() - 1) % lines.len();
            result.join(
                lines[index].start,
                frames[prev],
                frames[index],
                side,
                style.join.resolved(polyline.round[index]),
                radius,
                style.miter,
            )?;
        }
        if inner {
            let mut inset = Vec::new();
            inset
                .try_reserve_exact(result.vertices().len())
                .map_err(|_| E::OutOfMemory)?;
            inset.extend(result.vertices());
            if !topology::preserves_edges(&polyline.points, &inset) {
                return Err(E::Unsupported);
            }
        }
        let mut outline = result.closed_outline()?;
        let tolerance = 1.0e-4f64.max(radius * 1.0e-3);
        let flat = topology::flattened(&outline, tolerance * tolerance)?;
        transform(std::slice::from_mut(&mut outline), world)?;
        Ok((outline, flat))
    };
    let (mut inside, inner_points) = build(inward, true)?;
    let (outside, outer_points) = build(-inward, false)?;
    let scale = polygon::scale(&outer_points);
    if inner_points
        .into_iter()
        .any(|point| polygon::classify(&outer_points, point, scale) == Relation::Outside)
    {
        return Err(E::Unsupported);
    }
    inside.reverse();
    append(output, inside)?;
    append(output, outside)
}

fn default_closed_outline(
    points: &[Point],
    radius: f64,
    world: Option<World>,
    output: &mut Vec<Outline>,
) -> Result<(), E> {
    let count = points.len();
    let mut outer = default_offset(points, -radius)?;
    let mut inner = default_offset(points, radius)?;
    if !topology::preserves_edges(points, &inner) || !topology::normalize_simple(&mut outer) {
        return Err(E::Unsupported);
    }
    let extent = polygon::scale(&inner);
    let area_tolerance = f64::from(f32::EPSILON) * extent * extent * count.max(1) as f64 * 32.0;
    let omit_inner = topology::convex(points) && polygon::area(&inner) <= area_tolerance;
    if !omit_inner {
        if !topology::normalize_simple(&mut inner) {
            return Err(E::Unsupported);
        }
        let scale = polygon::scale(&outer);
        if inner
            .iter()
            .any(|&point| polygon::classify(&outer, point, scale) == Relation::Outside)
        {
            return Err(E::Unsupported);
        }
        inner.reverse();
    }
    let append_contour = |mut points: Vec<Point>, output: &mut Vec<Outline>| -> Result<(), E> {
        if let Some(world) = world {
            world.points(&mut points)?;
        }
        let mut outline = Outline::new(points[0]);
        for &point in &points[1..] {
            // The default branch records every offset vertex, even if a
            // subsequent degenerate world transform identifies two vertices.
            append(
                &mut outline.edges,
                pieces::Edge {
                    end: point,
                    cubic: None,
                },
            )?;
        }
        append(output, outline)
    };
    append_contour(outer, output)?;
    if !omit_inner {
        append_contour(inner, output)?;
    }
    Ok(())
}

fn default_offset(points: &[Point], distance: f64) -> Result<Vec<Point>, E> {
    let mut result = Vec::new();
    result
        .try_reserve_exact(points.len())
        .map_err(|_| E::OutOfMemory)?;
    let n = points.len();
    for index in 0..n {
        let previous = points[(index + n - 1) % n];
        let vertex = points[index];
        let next = points[(index + 1) % n];
        if polygon::triangle([previous, vertex], next) == 0.0 {
            return Err(E::Unsupported);
        }
        let incoming = pieces::unit(vertex, previous)?;
        let outgoing = pieces::unit(next, vertex)?;
        let denominator = polygon::cross(incoming, outgoing);
        if denominator == 0.0 {
            return Err(E::Unsupported);
        }
        let normal_offset = |[x, y]: [f64; 2]| Point {
            x: (f64::from(vertex.x) - y * distance) as f32,
            y: (f64::from(vertex.y) + x * distance) as f32,
        };
        let a = normal_offset(incoming);
        let b = normal_offset(outgoing);
        let parameter = polygon::cross(flatten::delta(b, a), outgoing) / denominator;
        let miter = offset(a, incoming, parameter);
        let [dx, dy] = flatten::delta(miter, vertex);
        if !finite(miter) || dx.hypot(dy) > 10.0 * distance.abs() {
            return Err(E::Unsupported);
        }
        result.push(miter);
    }
    Ok(result)
}
