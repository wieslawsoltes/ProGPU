//! Original sampled-material coverage and source-input publication.
use super::*;
use super::{fixed_stroke::fixed_fill_segments, paint::Shape};
use crate::native_scene::mil::path_geometry::{MilPathGeometry, MilPathPen, MilPathStrokeContour};

const WHITE: wire::Color = wire::Color {
    r: 1.0,
    g: 1.0,
    b: 1.0,
    a: 1.0,
};

pub(super) struct FillCoverage<'a> {
    pub(super) segments: &'a [wire::PathSegment],
    pub(super) nodes: &'a [wire::PathBooleanNode],
    pub(super) fill_rule: u32,
}

/// Shared, already lowered source inventory. Geometry owns actual world
/// transforms and the same records serve both masking and source input.
#[derive(Clone, Copy, Default)]
pub(super) struct StrokeCoverage<'a> {
    pub(super) primitives: &'a [wire::GeometryPrimitive],
    pub(super) paths: &'a [wire::PathFill],
    pub(super) segments: &'a [wire::PathSegment],
}

#[derive(Default)]
pub(super) struct StrokeInventory {
    pub(super) primitives: Vec<wire::GeometryPrimitive>,
    paths: Vec<wire::PathFill>,
    segments: Vec<wire::PathSegment>,
}

impl StrokeInventory {
    pub(super) fn append_primitives(&mut self, values: &[wire::GeometryPrimitive]) -> Result<()> {
        self.primitives
            .try_reserve(values.len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        self.primitives.extend_from_slice(values);
        Ok(())
    }

    pub(super) fn append_path(
        &mut self,
        mut path: wire::PathFill,
        segments: &[wire::PathSegment],
    ) -> Result<()> {
        if path.segment_offset != 0
            || path.segment_count != segments.len() as u64
            || path.boolean_node_count != 0
        {
            return Err(MilStatus::InvalidGraph);
        }
        self.paths
            .try_reserve(1)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        self.segments
            .try_reserve(segments.len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        path.segment_offset = self.segments.len() as u64;
        self.segments.extend_from_slice(segments);
        self.paths.push(path);
        Ok(())
    }

    pub(super) fn coverage(&self) -> StrokeCoverage<'_> {
        StrokeCoverage {
            primitives: &self.primitives,
            paths: &self.paths,
            segments: &self.segments,
        }
    }
}

impl Compiler<'_> {
    pub(super) fn paint_sampled_fixed_fill(
        &mut self,
        brush: u32,
        shape: Shape,
        area: [f64; 4],
        effective: Affine,
        source: Scope,
    ) -> Result<()> {
        let curved = match shape {
            Shape::Ellipse(..) => true,
            Shape::Rectangle(_, [x, y]) => x > 0.0 && y > 0.0,
        };
        let mut paint = source;
        if curved {
            let segments = fixed_fill_segments(shape, false)?;
            self.append_sampled_path_clip(
                &mut paint,
                area,
                effective,
                &segments,
                &[],
                FILL_RULE_NON_ZERO,
            )?;
        }
        let source_rectangle = !curved
            && self.hit_owners
            && self
                .graph
                .resources
                .get(&brush)
                .is_some_and(|record| (80..=82).contains(&record.kind));
        if source_rectangle {
            let input = Scope {
                transform: effective,
                ..source
            };
            self.save_scope(
                input,
                NativeSceneSaveOptions {
                    local_hit_rectangle: Some(rect(area)?),
                    ..Default::default()
                },
            )?;
        }
        let result = self.paint_tile_source(brush, area, effective, paint, None);
        let restored = if source_rectangle {
            self.builder.restore().map_err(builder_error)
        } else {
            Ok(())
        };
        result?;
        restored
    }

    pub(super) fn paint_sampled_path(
        &mut self,
        brush: u32,
        bounds: [f64; 4],
        effective: Affine,
        source: Scope,
        FillCoverage {
            segments,
            nodes,
            fill_rule,
        }: FillCoverage<'_>,
    ) -> Result<()> {
        if source.per_point_guidelines {
            if !nodes.is_empty() {
                return Err(MilStatus::UnsupportedCommand);
            }
            if segments.is_empty() || bounds[2] <= 0.0 || bounds[3] <= 0.0 {
                return Ok(());
            }
            return self
                .paint_point_guideline_path(brush, bounds, effective, source, segments, fill_rule);
        }

        let (mut paint, effective) = self.sampled_pen_frame(source, effective)?;
        if segments.is_empty() || bounds[2] <= 0.0 || bounds[3] <= 0.0 {
            return Ok(());
        }
        self.append_sampled_path_clip(&mut paint, bounds, effective, segments, nodes, fill_rule)?;
        let isolated = source.guidelines.is_some();
        if isolated {
            self.save_scope(paint, Default::default())?;
        }
        let drawn = self.paint_tile_source(brush, bounds, effective, paint, None);
        let restored = if isolated {
            self.builder.restore().map_err(builder_error)
        } else {
            Ok(())
        };
        drawn?;
        restored
    }

    fn paint_point_guideline_path(
        &mut self,
        brush: u32,
        area: [f64; 4],
        effective: Affine,
        source: Scope,
        segments: &[wire::PathSegment],
        fill_rule: u32,
    ) -> Result<()> {
        let inverse = effective.inverse().ok_or(MilStatus::UnsupportedCommand)?;
        let transform = effective
            .wire()
            .map_err(|_| MilStatus::UnsupportedCommand)?;
        let bounds = effective
            .bounds(area)
            .map_err(|_| MilStatus::UnsupportedCommand)?;
        let [dpi_x, dpi_y] = self.dpi;
        if !(dpi_x.is_finite() && dpi_y.is_finite() && dpi_x > 0.0 && dpi_y > 0.0) {
            return Err(MilStatus::InvalidGraph);
        }
        let [a, b, c, d, ..] = inverse.0;
        let [margin_x, margin_y] = [2.0 / dpi_x, 2.0 / dpi_y];
        let [local_x, local_y] = [
            a.abs() * margin_x + c.abs() * margin_y,
            b.abs() * margin_x + d.abs() * margin_y,
        ];
        let [x, y, width, height] = area;
        let [bx, by, bw, bh] = [bounds.x, bounds.y, bounds.width, bounds.height].map(f64::from);
        let storage = rect([
            bx - margin_x,
            by - margin_y,
            bw + 2.0 * margin_x,
            bh + 2.0 * margin_y,
        ])
        .map_err(|_| MilStatus::UnsupportedCommand)?;
        let support = rect([
            x - local_x,
            y - local_y,
            width + 2.0 * local_x,
            height + 2.0 * local_y,
        ])
        .map_err(|_| MilStatus::UnsupportedCommand)?;
        let support = [support.x, support.y, support.width, support.height].map(f64::from);
        let edges = [x, y, x + width, y + height];
        if !finite_f32(&support) || !finite_f32(&edges) {
            return Err(MilStatus::UnsupportedCommand);
        }
        let [min_x, min_y, max_x, max_y] = edges.map(|value| value as f32);
        let paths = [wire::PathFill {
            segment_count: segments.len() as u64,
            min_x,
            min_y,
            max_x,
            max_y,
            transform,
            fill_rule,
            color: WHITE,
            sample_grid: if source.aliased { 1 } else { 8 },
            ..Default::default()
        }];
        let mask = self.guideline_picture_mask(&paths, segments, bounds, storage, source)?;

        let input = Scope {
            transform: Affine::default(),
            ..source
        };
        self.save_scope(
            input,
            NativeSceneSaveOptions {
                input_only: true,
                ..Default::default()
            },
        )?;
        let retained = self
            .builder
            .draw_paths(&paths, segments, &[], bounds, SCENE_NO_INDEX, &[])
            .map_err(builder_error);
        let restored = self.builder.restore().map_err(builder_error);
        retained?;
        restored?;

        let paint = Scope {
            guidelines: None,
            per_point_guidelines: false,
            ..input
        };
        self.save_scope(
            paint,
            NativeSceneSaveOptions {
                render_only: true,
                ..Default::default()
            },
        )?;
        let result = self.paint_in_sampled_mask(
            brush,
            area,
            effective,
            paint,
            Some(support),
            layer(storage, mask),
        );
        let restored = self.builder.restore().map_err(builder_error);
        result?;
        restored
    }

    pub(super) fn sampled_pen_frame(
        &self,
        mut source: Scope,
        mut effective: Affine,
    ) -> Result<(Scope, Affine)> {
        guidelines::uniform_tile(
            &self.builder,
            &mut source,
            &mut effective,
            self.has_request.then_some(self.dpi),
        )?;
        Ok((source, effective))
    }

    pub(super) fn paint_sampled_path_pen(
        &mut self,
        brush: u32,
        bounds: [f64; 4],
        (intrinsic, effective): (Affine, Affine),
        scope: Scope,
        source: &MilPathGeometry,
        pen: MilPathPen<'_>,
    ) -> Result<()> {
        let (_, snapped) = self.sampled_pen_frame(scope, effective)?;
        let primitives =
            source.stroke_mask_primitives(intrinsic.0, snapped.0, pen, scope.aliased)?;
        self.paint_sampled_pen(
            brush,
            bounds,
            effective,
            scope,
            StrokeCoverage {
                primitives: &primitives,
                ..Default::default()
            },
        )
    }

    pub(super) fn paint_sampled_line_pen(
        &mut self,
        brush: u32,
        bounds: [f64; 4],
        points: [[f64; 2]; 2],
        scope: Scope,
        pen: MilPathPen<'_>,
    ) -> Result<()> {
        self.paint_sampled_path_pen(
            brush,
            bounds,
            (Affine::default(), scope.transform),
            scope,
            &line_path(points)?,
            pen,
        )
    }

    pub(super) fn paint_sampled_pen(
        &mut self,
        brush: u32,
        area: [f64; 4],
        effective: Affine,
        source: Scope,
        coverage: StrokeCoverage<'_>,
    ) -> Result<()> {
        if coverage.primitives.is_empty() && coverage.paths.is_empty() {
            return Ok(());
        }
        let (paint, effective) = self.sampled_pen_frame(source, effective)?;
        let bounds = effective.bounds(area)?;
        let mask = if coverage.paths.is_empty() {
            let mut brush = wire::Brush {
                kind: SCENE_BRUSH_SOLID,
                opacity: 1.0,
                ..Default::default()
            };
            brush.colors[0] = WHITE;
            self.builder
                .add_geometry_mask(
                    wire::LayerGeometryMask {
                        bounds,
                        transform: NativeSceneBuilder::identity_transform(),
                        opacity: 1.0,
                        brush,
                        ..Default::default()
                    },
                    coverage.primitives,
                    &[],
                )
                .map_err(builder_error)?
        } else {
            let mut scene = self.coverage_builder()?;
            draw_stroke_coverage(&mut scene, bounds, coverage)?;
            let (bytes, _) = scene.build().map_err(builder_error)?;
            self.add_coverage_picture(bounds, &bytes)?
        };

        if self.hit_owners {
            let input = Scope {
                transform: Affine::default(),
                ..paint
            };
            self.save_scope(
                input,
                NativeSceneSaveOptions {
                    input_only: true,
                    ..Default::default()
                },
            )?;
            let retained = draw_stroke_coverage(&mut self.builder, bounds, coverage);
            let restored = self.builder.restore().map_err(builder_error);
            retained?;
            restored?;
            self.builder
                .save(
                    SCENE_NO_INDEX,
                    NativeSceneSaveOptions {
                        render_only: true,
                        ..Default::default()
                    },
                )
                .map_err(builder_error)?;
        }
        let isolated = source.guidelines.is_some();
        if isolated {
            self.save_scope(paint, Default::default())?;
        }
        let result =
            self.paint_in_sampled_mask(brush, area, effective, paint, None, layer(bounds, mask));
        let restored = if isolated {
            self.builder.restore().map_err(builder_error)
        } else {
            Ok(())
        };
        let input_restored = if self.hit_owners {
            self.builder.restore().map_err(builder_error)
        } else {
            Ok(())
        };
        result?;
        restored?;
        input_restored
    }

    fn paint_in_sampled_mask(
        &mut self,
        brush: u32,
        area: [f64; 4],
        effective: Affine,
        paint: Scope,
        support: Option<[f64; 4]>,
        layer: wire::Layer,
    ) -> Result<()> {
        self.builder.push_layer(layer).map_err(builder_error)?;
        let drawn = self.paint_tile_source(brush, area, effective, paint, support);
        let popped = self.builder.pop_layer().map_err(builder_error);
        drawn?;
        popped
    }

    pub(super) fn guideline_picture_mask(
        &mut self,
        paths: &[wire::PathFill],
        segments: &[wire::PathSegment],
        bounds: wire::ImageRect,
        storage: wire::ImageRect,
        scope: Scope,
    ) -> Result<u32> {
        let mut coverage = self.coverage_builder()?;
        let guideline = coverage
            .copy_guideline_set_from(
                &self.builder,
                scope.guidelines.ok_or(MilStatus::InvalidGraph)?,
            )
            .map_err(builder_error)?;
        let state = coverage
            .add_state(wire::State {
                flags: SCENE_STATE_GUIDELINE_SET,
                guideline_resource_index: guideline,
                ..NativeSceneBuilder::identity_state()
            })
            .map_err(builder_error)?;
        coverage
            .save(state, Default::default())
            .map_err(builder_error)?;
        coverage
            .draw_paths(paths, segments, &[], bounds, SCENE_NO_INDEX, &[])
            .map_err(builder_error)?;
        coverage.restore().map_err(builder_error)?;
        let (bytes, _) = coverage.build().map_err(builder_error)?;
        self.add_coverage_picture(storage, &bytes)
    }

    fn coverage_builder(&self) -> Result<NativeSceneBuilder> {
        NativeSceneBuilder::new(self.builder.scene_id(), self.builder.generation())
            .map_err(builder_error)
    }

    fn add_coverage_picture(&mut self, storage: wire::ImageRect, bytes: &[u8]) -> Result<u32> {
        self.builder
            .add_picture_mask(
                wire::LayerPictureMask {
                    bounds: storage,
                    transform: NativeSceneBuilder::identity_transform(),
                    opacity: 1.0,
                    ..Default::default()
                },
                bytes,
            )
            .map_err(builder_error)
    }
}

fn layer(bounds: wire::ImageRect, mask: u32) -> wire::Layer {
    wire::Layer {
        flags: SCENE_LAYER_FORCE_ISOLATION | SCENE_LAYER_BOUNDS,
        bounds,
        opacity: 1.0,
        blend_mode: BLEND_SRC_OVER,
        mask_resource_index: mask,
        effect_resource_index: SCENE_NO_INDEX,
        ..Default::default()
    }
}

fn draw_stroke_coverage(
    builder: &mut NativeSceneBuilder,
    bounds: wire::ImageRect,
    coverage: StrokeCoverage<'_>,
) -> Result<()> {
    if !coverage.primitives.is_empty() {
        builder
            .draw_geometry(coverage.primitives, &[], bounds, SCENE_NO_INDEX)
            .map_err(builder_error)?;
    }
    if !coverage.paths.is_empty() {
        builder
            .draw_paths(
                coverage.paths,
                coverage.segments,
                &[],
                bounds,
                SCENE_NO_INDEX,
                &[],
            )
            .map_err(builder_error)?;
    }
    Ok(())
}

pub(super) fn line_path([start, end]: [[f64; 2]; 2]) -> Result<MilPathGeometry> {
    if !finite_f32(&start) || !finite_f32(&end) {
        return Err(MilStatus::InvalidGraph);
    }
    let point = |[x, y]: [f64; 2]| wire::Point {
        x: x as f32,
        y: y as f32,
    };
    let segment = wire::PathSegment {
        kind: PATH_SEGMENT_LINE,
        p0: point(start),
        p1: point(end),
        ..Default::default()
    };
    MilPathGeometry::from_stroke_contours(vec![MilPathStrokeContour::new(
        vec![segment],
        vec![0],
        false,
        false,
        false,
    )?])
}
