//! Reusable fixed-shape coverage for the sampled pen and original hit owners.
use super::{
    super::tile_masks::{FillCoverage, StrokeInventory},
    *,
};

impl Compiler<'_> {
    pub(in crate::native_scene::mil::compile) fn collect_sampled_fixed_stroke(
        &self,
        shape: Shape,
        intrinsic: Affine,
        scope: Scope,
        pen: &Pen,
        output: &mut StrokeInventory,
    ) -> Result<()> {
        if scope.transform.collapsed() || pen.thickness == 0.0 {
            return Ok(());
        }
        let shape = admit_shape(shape)?;
        let pen = pen.path_pen();
        if degenerate(shape) {
            let (shape, frame) = prepare_degenerate(shape, intrinsic)?;
            self.collect_collapsed_fixed_stroke(shape, frame, scope, pen, output)
        } else {
            let (_, world) = self.sampled_pen_frame(scope, scope.transform)?;
            let primitives = fixed_stroke_path(shape)?.stroke_mask_primitives(
                intrinsic.0,
                world.0,
                pen,
                scope.aliased,
            )?;
            output.append_primitives(&primitives)
        }
    }

    pub(super) fn paint_sampled_fixed_stroke(
        &mut self,
        shape: Shape,
        intrinsic: Affine,
        scope: Scope,
        pen: &Pen,
        geometry_resource: bool,
    ) -> Result<()> {
        if scope.transform.collapsed() || pen.thickness == 0.0 {
            return Ok(());
        }
        let shape = admit_shape(shape)?;
        let style = pen.path_pen();
        let mut inventory = StrokeInventory::default();

        if geometry_resource {
            let material = if degenerate(shape) {
                let (shape, frame) = prepare_degenerate(shape, intrinsic)?;
                let material = degenerate_material_bounds(shape, frame, style)?;
                if painting_area(material).is_none() {
                    return Ok(());
                }
                self.collect_collapsed_fixed_stroke(shape, frame, scope, style, &mut inventory)?;
                material
            } else {
                let path = fixed_stroke_path(shape)?;
                let material = path.stroke_bounds(intrinsic.0, Affine::default().0, style)?;
                if painting_area(material).is_none() {
                    return Ok(());
                }
                let (_, world) = self.sampled_pen_frame(scope, scope.transform)?;
                let primitives =
                    path.stroke_mask_primitives(intrinsic.0, world.0, style, scope.aliased)?;
                inventory.append_primitives(&primitives)?;
                material
            };
            let Some(material) = painting_area(material) else {
                return Ok(());
            };
            return self.paint_sampled_pen(
                pen.brush,
                rect(material),
                scope.transform,
                scope,
                inventory.coverage(),
            );
        }

        let effective = intrinsic.compose(scope.transform);
        let area = local_pen_area(shape, style);
        if degenerate(shape) {
            // The original immediate solid rectangle uses the already-owned
            // fill clip directly. A group uses the same path in its one mask.
            if let Shape::Rectangle(_, radii) = shape
                && style.dash_intervals.is_empty()
            {
                let segments =
                    contours::collapsed_rectangle_outline(rect_edges(area), radii, style)?;
                return self.paint_sampled_path(
                    pen.brush,
                    area,
                    effective,
                    scope,
                    FillCoverage {
                        segments: &segments,
                        nodes: &[],
                        fill_rule: FILL_RULE_EVEN_ODD,
                    },
                );
            }
            self.collect_collapsed_fixed_stroke(shape, intrinsic, scope, style, &mut inventory)?;
        } else {
            let (_, world) = self.sampled_pen_frame(scope, effective)?;
            let path = match shape {
                Shape::Rectangle(rect, radii) if rounded(radii) => {
                    contours::path(contours::arc_rectangle(rect, radii)?, true)?
                }
                _ => fixed_stroke_path(shape)?,
            };
            let primitives =
                path.stroke_mask_primitives(Affine::default().0, world.0, style, scope.aliased)?;
            inventory.append_primitives(&primitives)?;
        }
        self.paint_sampled_pen(pen.brush, area, effective, scope, inventory.coverage())
    }

    fn collect_collapsed_fixed_stroke(
        &self,
        shape: Shape,
        local: Affine,
        scope: Scope,
        mut pen: MilPathPen<'_>,
        output: &mut StrokeInventory,
    ) -> Result<()> {
        let effective = local.compose(scope.transform);
        let (_, world) = self.sampled_pen_frame(scope, effective)?;
        if world.collapsed() {
            return Ok(());
        }
        let dashed = !pen.dash_intervals.is_empty();
        let path = match shape {
            Shape::Ellipse([x, y], [rx, ry]) if !dashed => {
                pen.start_cap = STROKE_CAP_ROUND;
                pen.end_cap = STROKE_CAP_ROUND;
                let segments =
                    contours::items([contours::line([x - rx, y - ry], [x + rx, y + ry])])?;
                MilPathGeometry::from_stroke_contours(contours::items([
                    MilPathStrokeContour::new(
                        segments,
                        contours::items([0])?,
                        false,
                        false,
                        false,
                    )?,
                ])?)?
            }
            Shape::Ellipse(center, radii) => {
                pen.line_join = STROKE_JOIN_ROUND;
                contours::path(
                    contours::lines(contours::degenerate_ellipse_vertices(center, radii))?,
                    false,
                )?
            }
            Shape::Rectangle(_, radii) if !dashed => {
                let edges = rect_edges(local_pen_area(shape, pen));
                let segments = contours::collapsed_rectangle_outline(edges, radii, pen)?;
                let path = fill_record(
                    edges,
                    &segments,
                    world.wire()?,
                    scope.aliased,
                    FILL_RULE_EVEN_ODD,
                );
                return output.append_path(path, &segments);
            }
            Shape::Rectangle(rect, radii) if rounded(radii) => {
                pen.miter_limit = 1.0;
                contours::path(contours::wpf_rectangle(rect, radii)?, true)?
            }
            Shape::Rectangle(rect, _) => {
                contours::path(contours::lines(contours::rectangle_vertices(rect))?, false)?
            }
        };
        let primitives =
            path.stroke_mask_primitives(Affine::default().0, world.0, pen, scope.aliased)?;
        output.append_primitives(&primitives)
    }
}

fn local_pen_area(shape: Shape, pen: MilPathPen<'_>) -> [f64; 4] {
    let [x, y, w, h] = shape.rectangle();
    let half = pen.thickness * 0.5;
    [x - half, y - half, w + pen.thickness, h + pen.thickness]
}

fn rect_edges([x, y, w, h]: [f64; 4]) -> [f64; 4] {
    [x, y, x + w, y + h]
}
