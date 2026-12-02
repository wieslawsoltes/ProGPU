//! Portable Direct2D rectangle formulas and original stroke sinks.
use super::{
    Affine2d, E, NativeFillMode, NativeGeometryRect, NativePathRecorder, NativeRecordedPath,
    NativeSimplifiedGeometrySink, NativeStrokeStyle, Point, World, finite, flatten, tolerance_sq,
};
use crate::native_geometry::query::{arc::narrow, bounds::Bounds, polygon};

pub(super) fn valid(rect: NativeGeometryRect) -> bool {
    [rect.left, rect.top, rect.right, rect.bottom]
        .into_iter()
        .all(f32::is_finite)
        && rect.right >= rect.left
        && rect.bottom >= rect.top
}

pub(super) fn positive(rect: NativeGeometryRect) -> bool {
    rect.right > rect.left && rect.bottom > rect.top
}

pub(super) fn raw_vertices(rect: NativeGeometryRect) -> [Point; 4] {
    [
        Point {
            x: rect.left,
            y: rect.top,
        },
        Point {
            x: rect.right,
            y: rect.top,
        },
        Point {
            x: rect.right,
            y: rect.bottom,
        },
        Point {
            x: rect.left,
            y: rect.bottom,
        },
    ]
}

pub(super) fn vertices(rect: NativeGeometryRect, world: Option<Affine2d>) -> Result<[Point; 4], E> {
    if !valid(rect) {
        return Err(E::InvalidArgument);
    }
    let world = World::new(world)?;
    let mut points = raw_vertices(rect);
    for point in &mut points {
        *point = world.point(*point)?;
    }
    Ok(points)
}

pub(super) fn bounds(
    rect: NativeGeometryRect,
    world: Option<Affine2d>,
) -> Result<NativeGeometryRect, E> {
    let mut bounds = Bounds::new();
    for point in vertices(rect, world)? {
        bounds.include(point);
    }
    Ok(bounds.edges().expect("rectangle bounds").into())
}

pub(super) fn fill_contains(
    rect: NativeGeometryRect,
    point: Point,
    tolerance: f32,
    world: Option<Affine2d>,
) -> Result<bool, E> {
    tolerance_sq(tolerance)?;
    if !finite(point) {
        return Err(E::InvalidArgument);
    }
    let points = vertices(rect, world)?;
    Ok(polygon::area(&points) != 0.0 && convex_contains(&points, point, true))
}

pub(super) fn area(
    rect: NativeGeometryRect,
    tolerance: f32,
    world: Option<Affine2d>,
) -> Result<f32, E> {
    tolerance_sq(tolerance)?;
    narrow_number(polygon::area(&vertices(rect, world)?).abs() * 0.5)
}

pub(super) fn length(
    rect: NativeGeometryRect,
    tolerance: f32,
    world: Option<Affine2d>,
) -> Result<f32, E> {
    tolerance_sq(tolerance)?;
    let points = vertices(rect, world)?;
    let mut length = 0.0;
    for (_, edge) in polygon::edges(&points) {
        let [x, y] = polygon::direction(edge);
        length += x.hypot(y);
    }
    narrow_number(length)
}

pub(super) fn point_at_length(
    rect: NativeGeometryRect,
    length: f32,
    tolerance: f32,
    world: Option<Affine2d>,
) -> Result<(Point, Point), E> {
    tolerance_sq(tolerance)?;
    if !length.is_finite() || length < 0.0 {
        return Err(E::InvalidArgument);
    }
    let points = vertices(rect, world)?;
    let mut edge_lengths = [0.0; 4];
    let mut perimeter = 0.0;
    for (index, edge) in polygon::edges(&points) {
        let [x, y] = polygon::direction(edge);
        let edge_length = x.hypot(y);
        edge_lengths[index] = edge_length;
        perimeter += edge_length;
    }
    if perimeter == 0.0 {
        return Ok((points[0], Point::default()));
    }
    let mut remaining = f64::from(length).min(perimeter);
    for (index, [start, end]) in polygon::edges(&points) {
        let edge_length = edge_lengths[index];
        if edge_length == 0.0 {
            continue;
        }
        if remaining <= edge_length || index + 1 == points.len() {
            let ratio = (remaining / edge_length).min(1.0);
            let dx = f64::from(end.x - start.x);
            let dy = f64::from(end.y - start.y);
            return Ok((
                Point {
                    x: (f64::from(start.x) + dx * ratio) as f32,
                    y: (f64::from(start.y) + dy * ratio) as f32,
                },
                Point {
                    x: (dx / edge_length) as f32,
                    y: (dy / edge_length) as f32,
                },
            ));
        }
        remaining -= edge_length;
    }
    Err(E::InvalidArgument)
}

pub(super) fn tessellate(
    rect: NativeGeometryRect,
    tolerance: f32,
    world: Option<Affine2d>,
) -> Result<[[Point; 3]; 2], E> {
    tolerance_sq(tolerance)?;
    let [a, b, c, d] = vertices(rect, world)?;
    Ok([[a, b, c], [a, c, d]])
}

pub(super) fn simplify_into(
    rect: NativeGeometryRect,
    tolerance: f32,
    world: Option<Affine2d>,
    sink: &mut impl NativeSimplifiedGeometrySink,
) -> Result<(), E> {
    tolerance_sq(tolerance)?;
    let points = vertices(rect, world)?;
    sink.set_fill_mode(NativeFillMode::Winding);
    sink.set_segment_flags(0);
    emit_rectangle(points, false, sink);
    Ok(())
}

pub(super) fn outline_into(
    rect: NativeGeometryRect,
    tolerance: f32,
    world: Option<Affine2d>,
    sink: &mut impl NativeSimplifiedGeometrySink,
) -> Result<(), E> {
    tolerance_sq(tolerance)?;
    let points = vertices(rect, world)?;
    sink.set_fill_mode(NativeFillMode::Alternate);
    emit_rectangle(points, true, sink);
    Ok(())
}

pub(super) fn stroke_path(points: [Point; 4]) -> Result<NativeRecordedPath, E> {
    let mut recorder = NativePathRecorder::new();
    NativeSimplifiedGeometrySink::set_fill_mode(&mut recorder, NativeFillMode::Winding);
    emit_rectangle(points, false, &mut recorder);
    recorder.finish().map_err(super::shape::geometry_error)
}

fn emit_rectangle(
    points: [Point; 4],
    explicit_close: bool,
    sink: &mut impl NativeSimplifiedGeometrySink,
) {
    sink.begin_figure(points[0], true);
    sink.add_lines(&points[1..]);
    if explicit_close {
        sink.add_lines(&points[..1]);
    }
    sink.end_figure(true);
}

pub(super) fn selects_path(width: f32, style: Option<&NativeStrokeStyle>) -> bool {
    width != 0.0
        && style.is_some_and(|style| {
            let properties = style.properties();
            properties.dash_style == 0 && properties.transform_type == 0
        })
}

pub(super) fn stroke_args(width: f32, tolerance: f32, world: Option<Affine2d>) -> Result<World, E> {
    if !width.is_finite() || width < 0.0 {
        return Err(E::InvalidArgument);
    }
    tolerance_sq(tolerance)?;
    World::new(world)
}

pub(super) fn widened_bounds(
    rect: NativeGeometryRect,
    width: f32,
    style: Option<&NativeStrokeStyle>,
    tolerance: f32,
    world: Option<Affine2d>,
) -> Result<NativeGeometryRect, E> {
    stroke_args(width, tolerance, world)?;
    if !positive(rect) || style.is_some_and(|s| s.properties().dash_style != 0) {
        return Err(E::Unsupported);
    }
    if selects_path(width, style) {
        return stroke_path(raw_vertices(rect))?.get_widened_bounds(width, style, tolerance, world);
    }
    bounds(expanded(rect, f64::from(width) * 0.5)?, world)
}

pub(super) fn stroke_contains(
    rect: NativeGeometryRect,
    point: Point,
    width: f32,
    style: Option<&NativeStrokeStyle>,
    tolerance: f32,
    world: Option<Affine2d>,
) -> Result<bool, E> {
    let transform = stroke_args(width, tolerance, world)?;
    if !finite(point) {
        return Err(E::InvalidArgument);
    }
    if !positive(rect) {
        return Err(E::Unsupported);
    }
    if selects_path(width, style) {
        return stroke_path(raw_vertices(rect))?
            .stroke_contains_point(point, width, style, tolerance, world);
    }
    if style.is_some() {
        return Err(E::Unsupported);
    }
    let m = transform.matrix();
    if f64::from(m.m11) * f64::from(m.m22) - f64::from(m.m12) * f64::from(m.m21) == 0.0 {
        return Err(E::Unsupported);
    }
    let half = f64::from(width) * 0.5;
    let outer = vertices(expanded(rect, half)?, world)?;
    if !convex_contains(&outer, point, true) {
        return Ok(false);
    }
    match inset(rect, half)? {
        Some(inner) => Ok(!convex_contains(&vertices(inner, world)?, point, false)),
        None => Ok(true),
    }
}

pub(super) fn widen_into(
    rect: NativeGeometryRect,
    width: f32,
    style: Option<&NativeStrokeStyle>,
    tolerance: f32,
    world: Option<Affine2d>,
    sink: &mut impl NativeSimplifiedGeometrySink,
) -> Result<(), E> {
    stroke_args(width, tolerance, world)?;
    if !positive(rect) {
        return Err(E::Unsupported);
    }
    if selects_path(width, style) {
        return stroke_path(raw_vertices(rect))?.widen_into(width, style, tolerance, world, sink);
    }
    if style.is_some() {
        return Err(E::Unsupported);
    }
    let half = f64::from(width) * 0.5;
    let outer = vertices(expanded(rect, half)?, world)?;
    sink.set_fill_mode(NativeFillMode::Alternate);
    emit_rectangle(outer, false, sink);
    if let Some(inner) = inset(rect, half)? {
        emit_rectangle(vertices(inner, world)?, false, sink);
    }
    Ok(())
}

pub(super) fn widen_transformed_default(
    rect: NativeGeometryRect,
    width: f32,
    tolerance: f32,
    world: Option<Affine2d>,
    sink: &mut impl NativeSimplifiedGeometrySink,
) -> Result<(), E> {
    let matrix = stroke_args(width, tolerance, world)?;
    if !positive(rect) {
        return Err(E::Unsupported);
    }
    if width == 0.0 {
        sink.set_fill_mode(NativeFillMode::Winding);
        return Ok(());
    }
    let half = f64::from(width) * 0.5;
    let outer = expanded(rect, half)?;
    let inner = inset(rect, half)?.ok_or(E::Unsupported)?;
    let NativeGeometryRect {
        left: l,
        top: t,
        right: r,
        bottom: b,
    } = rect;
    let NativeGeometryRect {
        left: ol,
        top: ot,
        right: or,
        bottom: ob,
    } = outer;
    let NativeGeometryRect {
        left: il,
        top: it,
        right: ir,
        bottom: ib,
    } = inner;
    let mut points = [
        [l, it],
        [l, ot],
        [r, ot],
        [or, ot],
        [or, t],
        [or, b],
        [or, ob],
        [r, ob],
        [l, ob],
        [ol, ob],
        [ol, b],
        [ol, t],
        [ol, ot],
        [l, ot],
        [l, it],
        [l, t],
        [il, t],
        [il, b],
        [l, b],
        [l, ib],
        [r, ib],
        [r, b],
        [ir, b],
        [ir, t],
        [r, t],
        [r, it],
        [l, it],
    ]
    .map(|[x, y]| Point { x, y });
    if world.is_some() {
        for point in &mut points {
            *point = matrix.point(*point)?;
        }
    }
    sink.set_fill_mode(NativeFillMode::Winding);
    sink.begin_figure(points[0], true);
    sink.add_lines(&points[1..]);
    sink.end_figure(false);
    Ok(())
}

fn expanded(rect: NativeGeometryRect, half: f64) -> Result<NativeGeometryRect, E> {
    let low = narrow([f64::from(rect.left) - half, f64::from(rect.top) - half])?;
    let high = narrow([f64::from(rect.right) + half, f64::from(rect.bottom) + half])?;
    Ok([low.x, low.y, high.x, high.y].into())
}

fn inset(rect: NativeGeometryRect, half: f64) -> Result<Option<NativeGeometryRect>, E> {
    let left = f64::from(rect.left) + half;
    let top = f64::from(rect.top) + half;
    let right = f64::from(rect.right) - half;
    let bottom = f64::from(rect.bottom) - half;
    if right <= left || bottom <= top {
        return Ok(None);
    }
    let lo = narrow([left, top])?;
    let hi = narrow([right, bottom])?;
    Ok(Some([lo.x, lo.y, hi.x, hi.y].into()))
}

fn convex_contains(points: &[Point; 4], point: Point, boundary: bool) -> bool {
    let mut positive = false;
    let mut negative = false;
    let mut touches = false;
    for (_, edge) in polygon::edges(points) {
        let cross = polygon::triangle(edge, point);
        positive |= cross > 0.0;
        negative |= cross < 0.0;
        touches |= cross == 0.0;
    }
    !(positive && negative) && (boundary || !touches)
}

pub(super) fn narrow_number(value: f64) -> Result<f32, E> {
    if value.is_finite() && value.abs() <= f64::from(f32::MAX) {
        Ok(value as f32)
    } else {
        Err(E::InvalidArgument)
    }
}
