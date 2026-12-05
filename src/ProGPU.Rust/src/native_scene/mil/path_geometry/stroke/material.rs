//! Exact material bounds from the original widening and emitted join triangles.
use super::*;
use crate::native_scene::engine_resources::vector::path_join_bounds;

impl MilPathGeometry {
    /// Measure body/cap support and union the actual selected WPF join fans.
    /// The intrinsic transform changes the spine before the pen; the world
    /// transform is applied to the widened stroke.
    pub(in crate::native_scene::mil) fn stroke_bounds(
        &self,
        intrinsic: [f64; 6],
        world: [f64; 6],
        pen: MilPathPen<'_>,
    ) -> Result<Option<ImageRect>> {
        if self.contours.is_empty() || pen.thickness == 0.0 {
            return Ok(None);
        }
        pen.validate()?;
        let native_world = native_transform(world).ok_or(UNSUPPORTED)?;
        let prepared = self.prepare_spine(intrinsic)?;
        let tolerance = tolerance(world, 1.0)?;
        let dashes = pen.neutral_dashes()?;
        if bounds::zero_area(world) {
            return Ok(None);
        }
        let mut extent = bounds::Edges::new();
        let mut compiler = NativeStrokeCompiler::default();
        let mut joins = Vec::new();
        for contour in prepared.contours() {
            if contour.segments.is_empty() {
                continue;
            }
            if (contour.closed || contour.segments.len() > 1)
                && has_stroke_tangent(&contour.segments)
            {
                include_joins(
                    &mut extent,
                    contour,
                    pen,
                    native_world,
                    &mut compiler,
                    &mut joins,
                )?;
            }
            let path = recorded(contour)?;
            let style = pen.neutral_style(contour, &dashes)?;
            let measure_outline = !dashes.is_empty()
                || contour
                    .segments
                    .iter()
                    .any(|segment| segment.kind != PATH_SEGMENT_LINE);
            let width = pen.thickness as f32;
            let (mut measured, emitted_outline) = if measure_outline {
                let emitted = path
                    .widened_outline_bounds(width, Some(&style), tolerance, Some(native_world))
                    .map_err(geometry_error)?;
                (emitted.unwrap_or([0.0; 4]), emitted.is_some())
            } else {
                let bounds = path
                    .get_widened_bounds(width, Some(&style), tolerance, Some(native_world))
                    .map_err(geometry_error)?;
                (geometry_rect_edges(bounds), false)
            };
            if !measured.into_iter().all(f32::is_finite) {
                return Err(UNSUPPORTED);
            }
            if measured[2] <= measured[0] || measured[3] <= measured[1] {
                let spine = geometry_rect_edges(path.get_bounds(None).map_err(geometry_error)?);
                if !spine.into_iter().all(f32::is_finite) {
                    return Err(UNSUPPORTED);
                }
                if spine[0] != spine[2] || spine[1] != spine[3] {
                    if !measure_outline {
                        return Err(UNSUPPORTED);
                    }
                    if emitted_outline {
                        continue;
                    }
                    if dashes.is_empty()
                        || path
                            .widened_outline_bounds(width, None, tolerance, None)
                            .map_err(geometry_error)?
                            .is_none()
                    {
                        return Err(UNSUPPORTED);
                    }
                    continue;
                }
                let caps = pen.caps(contour, true);
                if !pen.degenerate_visible(caps)? {
                    continue;
                }
                let point = [f64::from(spine[0]), f64::from(spine[1])];
                let cap = transformed_line_stroke_bounds(point, point, pen.thickness, caps, world)?;
                measured = [cap.x, cap.y, cap.x + cap.width, cap.y + cap.height];
            }
            if !extent.include_edges(measured.map(f64::from)) {
                return Err(UNSUPPORTED);
            }
        }
        if extent.values().is_none() {
            return Ok(None);
        }
        extent.rect(false).map(Some).ok_or(UNSUPPORTED)
    }
}

fn include_joins(
    extent: &mut bounds::Edges,
    contour: &StrokeContour,
    pen: MilPathPen<'_>,
    world: Affine2d,
    compiler: &mut NativeStrokeCompiler,
    primitives: &mut Vec<wire::GeometryPrimitive>,
) -> Result<()> {
    primitives.clear();
    compiler
        .append(
            &contour.segments,
            &contour.smooth_joins,
            contour.closed,
            pen.dash_intervals,
            pen.primitive_style(contour, world, false),
            primitives,
        )
        .map_err(geometry_error)?;
    for primitive in primitives {
        if primitive.kind == GEOMETRY_PATH_JOIN
            && let Some(edges) = path_join_bounds(primitive).map_err(|_| UNSUPPORTED)?
            && !extent.include_edges(edges.map(f64::from))
        {
            return Err(UNSUPPORTED);
        }
    }
    Ok(())
}

/// WPF immediate solid line and the stationary cap pair share this original
/// transformed support. Round caps retain their two cubic pieces.
pub(in crate::native_scene::mil) fn transformed_line_stroke_bounds(
    start: [f64; 2],
    end: [f64; 2],
    width: f64,
    caps: [u32; 2],
    world: [f64; 6],
) -> Result<ImageRect> {
    let [x, y] = [end[0] - start[0], end[1] - start[1]];
    let length = x.hypot(y);
    if !length.is_finite() || width <= 0.0 {
        return Err(UNSUPPORTED);
    }
    let half = width * 0.5;
    let [unit_x, unit_y] = if length == 0.0 {
        [1.0, 0.0]
    } else {
        [x / length, y / length]
    };
    let normal = [-unit_y * half, unit_x * half];
    let map = |[x, y]: [f64; 2]| bounds::map_narrowed(x, y, world).ok_or(UNSUPPORTED);
    let mut extent = bounds::Edges::new();
    for center in [start, end] {
        extent.include(bounds::xy(map(subtract(center, normal))?));
        extent.include(bounds::xy(map(add(center, normal))?));
    }
    for (center, sign, cap) in [(start, -1.0, caps[0]), (end, 1.0, caps[1])] {
        let along = [sign * unit_x * half, sign * unit_y * half];
        let outside = add(center, along);
        match cap {
            STROKE_CAP_FLAT => {}
            STROKE_CAP_SQUARE => {
                extent.include(bounds::xy(map(subtract(outside, normal))?));
                extent.include(bounds::xy(map(add(outside, normal))?));
            }
            STROKE_CAP_TRIANGLE => {
                extent.include(bounds::xy(map(outside)?));
            }
            STROKE_CAP_ROUND => {
                const ARC_AS_BEZIER: f64 = 0.552_284_749_830_793_4;
                let start = subtract(center, normal);
                let end = add(center, normal);
                let across = normal.map(|value| value * ARC_AS_BEZIER);
                let control = along.map(|value| value * ARC_AS_BEZIER);
                let mid = map(outside)?;
                let cap = [
                    cubic(
                        map(start)?,
                        map(add(start, control))?,
                        map(subtract(outside, across))?,
                        mid,
                    ),
                    cubic(
                        mid,
                        map(add(outside, across))?,
                        map(add(end, control))?,
                        map(end)?,
                    ),
                ];
                let bounds = bounds::segments(&cap, true).ok_or(UNSUPPORTED)?;
                // Round-cap outline collector already narrowed its extent.
                extent.include_edges(
                    [
                        bounds.x,
                        bounds.y,
                        bounds.x + bounds.width,
                        bounds.y + bounds.height,
                    ]
                    .map(f64::from),
                );
            }
            _ => return Err(UNSUPPORTED),
        }
    }
    extent.rect(true).ok_or(UNSUPPORTED)
}

fn add([a, b]: [f64; 2], [c, d]: [f64; 2]) -> [f64; 2] {
    [a + c, b + d]
}
fn subtract([a, b]: [f64; 2], [c, d]: [f64; 2]) -> [f64; 2] {
    [a - c, b - d]
}

fn cubic(p0: Point, p1: Point, p2: Point, p3: Point) -> PathSegment {
    PathSegment {
        p0,
        p1,
        p2,
        p3,
        kind: PATH_SEGMENT_CUBIC,
        ..Default::default()
    }
}
