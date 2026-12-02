//! Fixed MIL strokes and exact DrawingImage material support.
use super::{
    paint::{Pen, Shape},
    *,
};
use crate::native_scene::mil::path_geometry::{
    self, MilPathGeometry, MilPathPen, MilPathStrokeContour, point_stroke_draw,
    transformed_line_stroke_bounds,
};

mod bounds;
mod contours;
mod mask;

const CAPACITY: MilStatus = MilStatus::CapacityExceeded;
const INVALID: MilStatus = MilStatus::InvalidGraph;
const UNSUPPORTED: MilStatus = MilStatus::UnsupportedCommand;
const WHITE: wire::Color = wire::Color {
    r: 1.0,
    g: 1.0,
    b: 1.0,
    a: 1.0,
};

impl Compiler<'_> {
    pub(super) fn paint_fixed_stroke(
        &mut self,
        shape: Shape,
        intrinsic: Affine,
        handle: u32,
        scope: Scope,
        geometry_resource: bool,
    ) -> Result<()> {
        if let Some(pen) = self.pen(handle)? {
            if self.graph.is_sampled_brush(pen.brush) {
                self.paint_sampled_fixed_stroke(shape, intrinsic, scope, &pen, geometry_resource)?;
            } else if geometry_resource {
                self.paint_prepared_fixed_stroke(shape, intrinsic, scope, &pen, None)?;
            } else {
                self.paint_fixed_in_frame(
                    admit_shape(shape)?,
                    intrinsic,
                    scope,
                    pen.path_pen(),
                    pen.brush,
                    None,
                )?;
            }
        }
        Ok(())
    }

    /// The group lowering can reuse the previously resolved shared pen brush.
    pub(super) fn paint_prepared_fixed_stroke(
        &mut self,
        shape: Shape,
        intrinsic: Affine,
        scope: Scope,
        pen: &Pen,
        supplied_brush: Option<u32>,
    ) -> Result<()> {
        if scope.transform.collapsed() {
            return Ok(());
        }
        let shape = admit_shape(shape)?;
        let style = pen.path_pen();
        if degenerate(shape) {
            let (shape, frame) = prepare_degenerate(shape, intrinsic)?;
            let Some(material) = painting_area(degenerate_material_bounds(shape, frame, style)?)
            else {
                return Ok(());
            };
            let brush = self.resolve_fixed_brush(
                pen.brush,
                rect(material),
                scope.transform,
                supplied_brush,
            )?;
            return self.paint_fixed_in_frame(shape, frame, scope, style, pen.brush, Some(brush));
        }
        if matches!(shape, Shape::Ellipse(..))
            && intrinsic == Affine::default()
            && style.dash_intervals.is_empty()
        {
            return self.paint_fixed_in_frame(
                shape,
                intrinsic,
                scope,
                style,
                pen.brush,
                supplied_brush,
            );
        }
        let path = fixed_stroke_path(shape)?;
        let brush = if let Some(brush) = supplied_brush {
            brush
        } else {
            let kind = self.graph.typed_record(pen.brush, is_brush)?.kind;
            let source = if matches!(
                kind,
                MilCommand::LinearGradientBrush | MilCommand::RadialGradientBrush
            ) {
                let Some(bounds) =
                    painting_area(path.stroke_bounds(intrinsic.0, Affine::default().0, style)?)
                else {
                    return Ok(());
                };
                rect(bounds)
            } else {
                shape.rectangle()
            };
            self.material_brush(pen.brush, source, scope.transform)?
        };
        let draws = if scope.per_point_guidelines {
            path.stroke_draws_with_guidelines(
                intrinsic.0,
                scope.transform.0,
                style,
                scope.aliased,
                self.dpi,
            )?
        } else {
            path.stroke_draws(intrinsic.0, scope.transform.0, style, scope.aliased)?
        };
        for draw in draws {
            draw.append(&mut self.builder, brush)?;
        }
        Ok(())
    }

    /// Exact inferred DrawingImage bounds for the original fixed geometry pen.
    /// Geometry-local placement precedes pen width and world placement follows.
    pub(super) fn fixed_stroke_bounds(
        &self,
        shape: Shape,
        intrinsic: Affine,
        world: Affine,
        pen: &Pen,
    ) -> Result<Option<wire::ImageRect>> {
        let shape = admit_shape(shape)?;
        let style = pen.path_pen();
        if style.thickness == 0.0 || world.collapsed() {
            return Ok(None);
        }
        if degenerate(shape) {
            let (shape, frame) = prepare_degenerate(shape, intrinsic)?;
            return degenerate_material_bounds(shape, frame.compose(world), style);
        }
        if intrinsic.collapsed() || !style.dash_intervals.is_empty() {
            return fixed_stroke_path(shape)?
                .stroke_bounds(intrinsic.0, world.0, style)
                .map(painting_area);
        }
        bounds::solid(shape, intrinsic, world, style)
    }

    fn resolve_fixed_brush(
        &mut self,
        handle: u32,
        bounds: [f64; 4],
        frame: Affine,
        supplied_brush: Option<u32>,
    ) -> Result<u32> {
        match supplied_brush {
            Some(brush) => Ok(brush),
            None => self.material_brush(handle, bounds, frame),
        }
    }

    fn paint_fixed_in_frame(
        &mut self,
        shape: Shape,
        local: Affine,
        scope: Scope,
        mut pen: MilPathPen<'_>,
        brush_handle: u32,
        supplied_brush: Option<u32>,
    ) -> Result<()> {
        if scope.transform.collapsed() {
            return Ok(());
        }
        let effective = local.compose(scope.transform);
        let transform = local.wire()?;
        let [x, y, w, h] = shape.rectangle();
        let collapsed = w == 0.0 || h == 0.0;
        let dashed = !pen.dash_intervals.is_empty();
        let half = pen.thickness * 0.5;
        let source = [x - half, y - half, w + pen.thickness, h + pen.thickness];
        let bounds = effective.bounds(source)?;
        let guidelines = scope
            .per_point_guidelines
            .then_some((scope.transform.0, self.dpi));
        let flags = edge_flags(scope.aliased);
        let mut brush_bounds = source;
        let mut outline = None;
        if let Shape::Rectangle(_, radii) = shape
            && collapsed
            && !dashed
        {
            let edges = [x - half, y - half, x + w + half, y + h + half];
            let [l, t, r, b] = edges;
            brush_bounds = [l, t, r - l, b - t];
            let segments = contours::collapsed_rectangle_outline(edges, radii, pen)?;
            outline = Some((edges, segments));
        }
        let brush =
            self.resolve_fixed_brush(brush_handle, brush_bounds, effective, supplied_brush)?;
        if let Some((edges, segments)) = outline {
            let path = fill_record(
                edges,
                &segments,
                transform,
                scope.aliased,
                FILL_RULE_EVEN_ODD,
            );
            return self
                .builder
                .draw_paths(&[path], &segments, &[brush], bounds, SCENE_NO_INDEX, &[])
                .map_err(builder_error);
        }
        if w == 0.0 && h == 0.0 {
            if let Some(draw) = point_stroke_draw(
                contours::point([x, y]),
                transform,
                effective.0,
                pen,
                [STROKE_CAP_ROUND; 2],
                scope.aliased,
            )? {
                draw.append(&mut self.builder, brush)?;
            }
            return Ok(());
        }
        match shape {
            Shape::Ellipse(center, radii) if collapsed => {
                if dashed {
                    pen.line_join = STROKE_JOIN_ROUND;
                    let segments =
                        contours::lines(contours::degenerate_ellipse_vertices(center, radii))?;
                    return contours::contour(segments, false)?.append_in_frame(
                        &mut self.builder,
                        brush,
                        pen,
                        transform,
                        bounds,
                        scope.aliased,
                        guidelines,
                    );
                }
                let line =
                    collapsed_ellipse_primitive(center, radii, pen.thickness, transform, flags);
                self.builder
                    .draw_geometry(&[line], &[brush], bounds, SCENE_NO_INDEX)
                    .map_err(builder_error)
            }
            _ if scope.per_point_guidelines => {
                let smooth = matches!(shape, Shape::Ellipse(..))
                    || matches!(shape, Shape::Rectangle(_, r) if rounded(r));
                contours::contour(fixed_fill_segments(shape, true)?, smooth)?.append_in_frame(
                    &mut self.builder,
                    brush,
                    pen,
                    transform,
                    bounds,
                    scope.aliased,
                    guidelines,
                )
            }
            Shape::Ellipse(center, radii) if dashed => self.paint_fixed_curves(
                contours::path(
                    contours::items([contours::ellipse_arc(center, radii)])?,
                    true,
                )?,
                local,
                effective,
                pen,
                brush,
                scope,
            ),
            Shape::Ellipse([cx, cy], [rx, ry]) => {
                let arc = wire::GeometryPrimitive {
                    kind: GEOMETRY_ARC,
                    flags,
                    p0: contours::point([cx, cy]),
                    p1: contours::point([rx, 0.0]),
                    p2: contours::point([0.0, ry]),
                    p3: wire::Point {
                        x: 0.0,
                        y: std::f32::consts::TAU,
                    },
                    stroke_thickness: pen.thickness as f32,
                    color: WHITE,
                    transform,
                    ..Default::default()
                };
                self.builder
                    .draw_geometry(&[arc], &[brush], bounds, SCENE_NO_INDEX)
                    .map_err(builder_error)
            }
            Shape::Rectangle(rect, radii @ [rx, ry]) if rounded(radii) && (dashed || rx != ry) => {
                self.paint_fixed_curves(
                    contours::path(contours::arc_rectangle(rect, radii)?, true)?,
                    local,
                    effective,
                    pen,
                    brush,
                    scope,
                )
            }
            Shape::Rectangle(_, radii @ [radius, _]) if rounded(radii) => {
                let analytic = wire::AnalyticPrimitive {
                    kind: PRIMITIVE_ROUNDED_RECTANGLE,
                    flags,
                    x: x as f32,
                    y: y as f32,
                    width: w as f32,
                    height: h as f32,
                    corner_radius: radius as f32,
                    stroke_thickness: pen.thickness as f32,
                    color: WHITE,
                    transform,
                };
                self.builder
                    .draw_analytic(&[analytic], &[brush], bounds, SCENE_NO_INDEX)
                    .map_err(builder_error)
            }
            Shape::Rectangle(rect, _) => {
                let contour =
                    contours::contour(contours::lines(contours::rectangle_vertices(rect))?, false)?;
                contour.append_in_frame(
                    &mut self.builder,
                    brush,
                    pen,
                    transform,
                    bounds,
                    scope.aliased,
                    None,
                )
            }
        }
    }

    fn paint_fixed_curves(
        &mut self,
        path: MilPathGeometry,
        local: Affine,
        effective: Affine,
        pen: MilPathPen<'_>,
        brush: u32,
        scope: Scope,
    ) -> Result<()> {
        for draw in path.stroke_draws_placed(local.0, effective.0, pen, scope.aliased)? {
            draw.append(&mut self.builder, brush)?;
        }
        Ok(())
    }
}

/// Actual source geometry for masks and per-point fixed-shape replay.
pub(super) fn fixed_fill_segments(
    shape: Shape,
    per_point_guidelines: bool,
) -> Result<Vec<wire::PathSegment>> {
    let shape = admit_shape(shape)?;
    let rectangle = shape.rectangle();
    match shape {
        Shape::Ellipse(_, radii) if per_point_guidelines => {
            contours::wpf_rectangle(rectangle, radii)
        }
        Shape::Ellipse(center, radii) => contours::items([contours::ellipse_arc(center, radii)]),
        Shape::Rectangle(rect, radii) if per_point_guidelines => {
            contours::wpf_rectangle(rect, radii)
        }
        Shape::Rectangle(rect, radii) => contours::arc_rectangle(rect, radii),
    }
}

/// Source-order fill leaves for actual composed (group/clip) shapes.
pub(super) fn fixed_shallow_fill_segments(
    shape: Shape,
    placement: Affine,
) -> Result<Vec<wire::PathSegment>> {
    let shape = admit_shape(shape)?;
    if placement.collapsed() || degenerate(shape) {
        return Ok(Vec::new());
    }
    let segments = match shape {
        Shape::Ellipse(center, radii) => {
            contours::items(contours::ellipse_quarters(center, radii))?
        }
        Shape::Rectangle([x, y, w, h], radii) if rounded(radii) => {
            contours::arc_rectangle_edges([x, y, x + w, y + h], radii)?
        }
        Shape::Rectangle(rect, _) => {
            let points = contours::rectangle_vertices(rect).map(|p| placement.map(p));
            if !points.iter().all(|p| finite_f32(p)) {
                return Err(UNSUPPORTED);
            }
            return contours::lines(points);
        }
    };
    let mut mapped = Vec::new();
    mapped
        .try_reserve_exact(segments.len())
        .map_err(|_| CAPACITY)?;
    // Rounded fixed straight endpoints are the source's double coordinates.
    // The affine arc records themselves use their original f32 endpoints.
    let rounded_lines = match shape {
        Shape::Rectangle(rect, radii) if rounded(radii) => {
            Some(contours::rounded_cubics(rect, radii))
        }
        _ => None,
    };
    for (index, segment) in segments.into_iter().enumerate() {
        let mapped_segment = if segment.kind == PATH_SEGMENT_ARC {
            path_geometry::transform_fill_arc(segment, placement.0).ok_or(UNSUPPORTED)?
        } else {
            let [a, _, _, b] = rounded_lines
                .as_ref()
                .map(|lines| lines[index])
                .unwrap_or_else(|| {
                    let a = [f64::from(segment.p0.x), f64::from(segment.p0.y)];
                    let b = [f64::from(segment.p1.x), f64::from(segment.p1.y)];
                    [a, a, b, b]
                });
            let a = placement.map(a);
            let b = placement.map(b);
            if !finite_f32(&a) || !finite_f32(&b) {
                return Err(UNSUPPORTED);
            }
            contours::line(a, b)
        };
        mapped.push(mapped_segment);
    }
    Ok(mapped)
}

fn fixed_stroke_path(shape: Shape) -> Result<MilPathGeometry> {
    match shape {
        Shape::Ellipse(center, radii) => contours::path(
            contours::items([contours::ellipse_arc(center, radii)])?,
            true,
        ),
        Shape::Rectangle(rect, radii) => {
            contours::path(contours::wpf_rectangle(rect, radii)?, rounded(radii))
        }
    }
}

fn prepare_degenerate(shape: Shape, intrinsic: Affine) -> Result<(Shape, Affine)> {
    let (origin, axes, ellipse) = match shape {
        Shape::Ellipse(origin, axes) => (origin, axes, true),
        Shape::Rectangle([x, y, w, h], _) => ([x, y], [w, h], false),
    };
    let mapped_origin = intrinsic.map(origin);
    let [a, b, c, d, _, _] = intrinsic.0;
    let [u, v] = Affine([a, b, c, d, 0.0, 0.0]).map(axes);
    let length = u.hypot(v);
    if !finite_f32(&[mapped_origin[0], mapped_origin[1], u, v, length]) {
        return Err(INVALID);
    }
    let [w, h] = axes.map(|value| if value > 0.0 { length } else { 0.0 });
    let [a, b, c, d] = if length == 0.0 {
        [1.0, 0.0, 0.0, 1.0]
    } else {
        let [u, v] = [u / length, v / length];
        if axes[0] > 0.0 {
            [u, v, -v, u]
        } else {
            [v, -u, u, v]
        }
    };
    let frame = Affine([a, b, c, d, mapped_origin[0], mapped_origin[1]]);
    // An original zero rectangle axis clamps its corresponding radius to zero.
    let shape = if ellipse {
        Shape::Ellipse([0.0; 2], [w, h])
    } else {
        Shape::Rectangle([0.0, 0.0, w, h], [0.0; 2])
    };
    Ok((shape, frame))
}

fn degenerate_material_bounds(
    shape: Shape,
    frame: Affine,
    mut pen: MilPathPen<'_>,
) -> Result<Option<wire::ImageRect>> {
    if frame.collapsed() {
        return Ok(None);
    }
    let [x, y, w, h] = shape.rectangle();
    if pen.dash_intervals.is_empty() {
        if let Shape::Ellipse([x, y], [rx, ry]) = shape {
            return transformed_line_stroke_bounds(
                [x - rx, y - ry],
                [x + rx, y + ry],
                pen.thickness,
                [STROKE_CAP_ROUND; 2],
                frame.0,
            )
            .map(Some);
        }
        let Shape::Rectangle(_, radii) = shape else {
            unreachable!()
        };
        let half = pen.thickness * 0.5;
        let segments = contours::collapsed_rectangle_outline(
            [x - half, y - half, x + w + half, y + h + half],
            radii,
            pen,
        )?;
        return contours::path(segments, false)?
            .transformed_spine_bounds(frame.0)
            .map(painting_area);
    }
    let points = match shape {
        Shape::Ellipse(center, radii) => {
            pen.line_join = STROKE_JOIN_ROUND;
            contours::degenerate_ellipse_vertices(center, radii)
        }
        Shape::Rectangle(rect, _) => contours::rectangle_vertices(rect),
    };
    contours::path(contours::lines(points)?, false)?
        .stroke_bounds(Affine::default().0, frame.0, pen)
        .map(painting_area)
}

fn collapsed_ellipse_primitive(
    [x, y]: [f64; 2],
    [rx, ry]: [f64; 2],
    width: f64,
    transform: wire::Affine2d,
    flags: u32,
) -> wire::GeometryPrimitive {
    wire::GeometryPrimitive {
        kind: GEOMETRY_LINE,
        flags: flags
            | (STROKE_CAP_ROUND << PRIMITIVE_START_CAP_SHIFT)
            | (STROKE_CAP_ROUND << PRIMITIVE_END_CAP_SHIFT),
        p0: contours::point([x - rx, y - ry]),
        p1: contours::point([x + rx, y + ry]),
        stroke_thickness: width as f32,
        transform,
        color: WHITE,
        ..Default::default()
    }
}

fn fill_record(
    [left, top, right, bottom]: [f64; 4],
    segments: &[wire::PathSegment],
    transform: wire::Affine2d,
    aliased: bool,
    fill_rule: u32,
) -> wire::PathFill {
    wire::PathFill {
        segment_count: segments.len() as u64,
        min_x: left as f32,
        min_y: top as f32,
        max_x: right as f32,
        max_y: bottom as f32,
        color: WHITE,
        transform,
        fill_rule,
        sample_grid: if aliased { 1 } else { 8 },
        ..Default::default()
    }
}

fn admit_shape(shape: Shape) -> Result<Shape> {
    let [x, y, w, h] = shape.rectangle();
    if !finite_f32(&[x, y, w, h]) || w < 0.0 || h < 0.0 {
        return Err(INVALID);
    }
    match shape {
        Shape::Rectangle(rect, radii) if finite(&radii) => {
            let radii = contours::clamp_radii([w, h], radii);
            Ok(Shape::Rectangle(
                rect,
                if rounded(radii) { radii } else { [0.0; 2] },
            ))
        }
        Shape::Ellipse(center, radii) if finite_f32(&center) && finite_f32(&radii) => Ok(shape),
        _ => Err(INVALID),
    }
}

fn rect(value: wire::ImageRect) -> [f64; 4] {
    [value.x, value.y, value.width, value.height].map(f64::from)
}

fn painting_area(value: Option<wire::ImageRect>) -> Option<wire::ImageRect> {
    value.filter(|bounds| bounds.width > 0.0 && bounds.height > 0.0)
}

fn rounded([rx, ry]: [f64; 2]) -> bool {
    rx > 0.0 && ry > 0.0
}
fn degenerate(shape: Shape) -> bool {
    let [_, _, w, h] = shape.rectangle();
    w == 0.0 || h == 0.0
}
fn edge_flags(aliased: bool) -> u32 {
    if aliased {
        PRIMITIVE_FLAG_EDGE_ALIASED
    } else {
        0
    }
}
