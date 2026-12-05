//! Original per-point fixed fills and widened line outlines.
use super::{
    fixed_stroke::fixed_fill_segments,
    paint::{Pen, Shape},
    *,
};
use crate::native_scene::mil::path_geometry::MilPathStrokeContour;

const WHITE: wire::Color = wire::Color {
    r: 1.0,
    g: 1.0,
    b: 1.0,
    a: 1.0,
};
const CAPACITY: MilStatus = MilStatus::CapacityExceeded;

impl Compiler<'_> {
    /// Snap the actual WPF rectangle or cubic outline. The geometry transform
    /// stays on the path record while the material uses its original local box.
    pub(super) fn paint_guideline_fixed_fill(
        &mut self,
        shape: Shape,
        local: Affine,
        brush_handle: u32,
        scope: Scope,
    ) -> Result<()> {
        let area @ [x, y, width, height] = shape.rectangle();
        let effective = local.compose(scope.transform);
        let bounds = effective.bounds(area)?;
        let segments = fixed_fill_segments(shape, true)?;
        let brush = self.material_brush(brush_handle, area, Affine::default())?;
        let path = wire::PathFill {
            segment_count: segments.len() as u64,
            min_x: x as f32,
            min_y: y as f32,
            max_x: (x + width) as f32,
            max_y: (y + height) as f32,
            color: WHITE,
            transform: local.wire()?,
            fill_rule: FILL_RULE_NON_ZERO,
            sample_grid: if scope.aliased { 1 } else { 8 },
            ..Default::default()
        };
        self.builder
            .draw_paths(&[path], &segments, &[brush], bounds, SCENE_NO_INDEX, &[])
            .map_err(builder_error)
    }

    /// The original line cap envelope selects the brush and command bounds.
    /// Widening keeps both signed cap directions and the actual dash contour
    /// before the retained guideline executor visits its outline controls.
    pub(super) fn paint_guideline_line(
        &mut self,
        start: [f64; 2],
        end: [f64; 2],
        pen: &Pen,
        scope: Scope,
        local_bounds: [f64; 4],
    ) -> Result<()> {
        let brush = self.material_brush(pen.brush, local_bounds, scope.transform)?;
        let bounds = scope.transform.bounds(local_bounds)?;
        let mut segments = Vec::new();
        segments.try_reserve_exact(1).map_err(|_| CAPACITY)?;
        let point = |[x, y]: [f64; 2]| wire::Point {
            x: x as f32,
            y: y as f32,
        };
        segments.push(wire::PathSegment {
            p0: point(start),
            p1: point(end),
            kind: PATH_SEGMENT_LINE,
            ..Default::default()
        });
        let mut smooth = Vec::new();
        smooth.try_reserve_exact(1).map_err(|_| CAPACITY)?;
        smooth.push(0);
        let line = MilPathStrokeContour::new(segments, smooth, false, false, false)?;
        line.append_in_frame(
            &mut self.builder,
            brush,
            pen.path_pen(),
            NativeSceneBuilder::identity_transform(),
            bounds,
            scope.aliased,
            Some((scope.transform.0, self.dpi)),
        )
    }
}
