//! Original immediate and retained fixed-shape replay and material frames.
use super::{fixed_stroke::fixed_fill_segments, paint::Shape, *};

const EMPTY_RECT: [f64; 4] = [
    f64::INFINITY,
    f64::INFINITY,
    f64::NEG_INFINITY,
    f64::NEG_INFINITY,
];
const WHITE: wire::Color = wire::Color {
    r: 1.0,
    g: 1.0,
    b: 1.0,
    a: 1.0,
};

impl Compiler<'_> {
    pub(super) fn paint_fixed_packet(
        &mut self,
        view: MilCommandView<'_>,
        scope: Scope,
    ) -> Result<()> {
        use MilCommand::*;
        let view = view.exact()?;
        let rounded = matches!(
            view.kind,
            DrawRoundedRectangle | DrawRoundedRectangleAnimate
        );
        let ellipse = matches!(view.kind, DrawEllipse | DrawEllipseAnimate);
        let brush_offset = if rounded { 52 } else { 36 };
        let brush = view.word(brush_offset)?;
        let pen = view.word(brush_offset + 4)?;
        let mut values = view.doubles::<4>(4)?;
        if view.kind == DrawRectangle && values == EMPTY_RECT {
            return self.admit_shape_paint(brush, pen);
        }
        let mut radii = if rounded {
            view.doubles::<2>(36)?
        } else {
            [0.0; 2]
        };
        if !finite_f32(&values) || !finite(&radii) {
            return Err(MilStatus::MalformedBatch);
        }

        match view.kind {
            DrawRectangle | DrawRoundedRectangle | DrawEllipse => {}
            DrawRectangleAnimate => {
                padding(view, 48)?;
                values = self.graph.animated_rect(values, view.word(44)?)?;
            }
            DrawRoundedRectangleAnimate => {
                padding(view, 72)?;
                values = self.graph.animated_rect(values, view.word(60)?)?;
                radii = [
                    self.graph.animated_double(radii[0], view.word(64)?)?,
                    self.graph.animated_double(radii[1], view.word(68)?)?,
                ];
            }
            DrawEllipseAnimate => {
                padding(view, 56)?;
                let [x, y, rx, ry] = values;
                let [x, y] = self.graph.animated_point([x, y], view.word(44)?)?;
                values = [
                    x,
                    y,
                    self.graph.animated_double(rx, view.word(48)?)?,
                    self.graph.animated_double(ry, view.word(52)?)?,
                ];
            }
            _ => return Err(MilStatus::UnsupportedCommand),
        }
        if !finite_f32(&values) || values[2] < 0.0 || values[3] < 0.0 || !finite(&radii) {
            return Err(MilStatus::MalformedBatch);
        }
        let shape = if ellipse {
            let [x, y, rx, ry] = values;
            Shape::Ellipse([x, y], [rx, ry])
        } else {
            // The producer clamps finite double radii before the first
            // narrowing. Large and negative original radii remain admitted.
            radii[0] = radii[0].clamp(0.0, values[2] * 0.5);
            radii[1] = radii[1].clamp(0.0, values[3] * 0.5);
            Shape::Rectangle(values, radii)
        };
        self.paint_shape(shape, Affine::default(), brush, pen, scope, false)
    }

    pub(super) fn paint_shape(
        &mut self,
        shape: Shape,
        local: Affine,
        brush: u32,
        pen: u32,
        scope: Scope,
        geometry_resource: bool,
    ) -> Result<()> {
        let effective = local.compose(scope.transform);
        let fill_has_area = !effective.collapsed();
        if scope.transform.collapsed() || (!geometry_resource && !fill_has_area) {
            return self.admit_shape_paint(brush, pen);
        }
        let area = shape.rectangle();
        let rectangle = rect(area)?;
        if brush == 0 && pen == 0 {
            return Ok(());
        }
        self.admit_shape_paint(brush, pen)?;
        let local_transform = local.wire()?;
        if brush != 0 && fill_has_area && area[2] > 0.0 && area[3] > 0.0 {
            if self.is_sampled_brush(brush) {
                self.paint_sampled_fixed_fill(brush, shape, area, effective, scope)?;
            } else if scope.per_point_guidelines {
                self.paint_guideline_fixed_fill(shape, local, brush, scope)?;
            } else {
                let bounds = effective.bounds(area)?;
                self.paint_local_shape_fill(
                    shape,
                    local_transform,
                    brush,
                    scope,
                    rectangle,
                    bounds,
                    area,
                )?;
            }
        }
        if pen != 0 {
            self.paint_fixed_stroke(shape, local, pen, scope, geometry_resource)?;
        }
        match shape {
            Shape::Ellipse(..) => self.metrics.ellipse_count += 1,
            Shape::Rectangle(_, [rx, ry]) if rx > 0.0 && ry > 0.0 => {
                self.metrics.rounded_rectangle_count += 1
            }
            _ => self.metrics.rectangle_count += 1,
        }
        Ok(())
    }

    fn admit_shape_paint(&self, brush: u32, pen: u32) -> Result<()> {
        if brush != 0 {
            self.graph.typed_record(brush, is_brush)?;
        }
        if pen != 0 {
            self.graph.record(pen, TYPE_PEN)?;
        }
        Ok(())
    }

    fn paint_local_shape_fill(
        &mut self,
        shape: Shape,
        transform: wire::Affine2d,
        brush: u32,
        scope: Scope,
        rectangle: wire::ImageRect,
        bounds: wire::ImageRect,
        [x, y, width, height]: [f64; 4],
    ) -> Result<()> {
        // The coverage record owns placement. Analytic and retained-path
        // material coordinates begin in the original shape's local domain.
        let brush = self.material_brush(brush, [x, y, width, height], Affine::default())?;
        let (kind, radius, needs_path) = match shape {
            Shape::Ellipse(..) => (PRIMITIVE_ELLIPSE, 0.0, false),
            Shape::Rectangle(_, [rx, ry]) if rx > 0.0 && ry > 0.0 => {
                (PRIMITIVE_ROUNDED_RECTANGLE, rx as f32, rx != ry)
            }
            Shape::Rectangle(_, [rx, _]) => (PRIMITIVE_RECTANGLE, rx as f32, false),
        };
        if needs_path {
            let segments = fixed_fill_segments(shape, false)?;
            let path = wire::PathFill {
                segment_count: segments.len() as u64,
                min_x: rectangle.x,
                min_y: rectangle.y,
                max_x: (x + width) as f32,
                max_y: (y + height) as f32,
                transform,
                color: WHITE,
                fill_rule: FILL_RULE_NON_ZERO,
                sample_grid: if scope.aliased { 1 } else { 8 },
                ..Default::default()
            };
            return self
                .builder
                .draw_paths(&[path], &segments, &[brush], bounds, SCENE_NO_INDEX, &[])
                .map_err(|_| MilStatus::InvalidGraph);
        }
        let primitive = wire::AnalyticPrimitive {
            kind,
            flags: if scope.aliased {
                PRIMITIVE_FLAG_EDGE_ALIASED
            } else {
                0
            },
            x: rectangle.x,
            y: rectangle.y,
            width: rectangle.width,
            height: rectangle.height,
            corner_radius: radius,
            color: WHITE,
            transform,
            ..Default::default()
        };
        self.builder
            .draw_analytic(&[primitive], &[brush], bounds, SCENE_NO_INDEX)
            .map_err(|_| MilStatus::InvalidGraph)
    }
}

fn padding(view: MilCommandView<'_>, offset: usize) -> Result<()> {
    if view.word(offset)? == 0 {
        Ok(())
    } else {
        Err(MilStatus::MalformedBatch)
    }
}
