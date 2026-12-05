//! Owned nested MIL picture capture and spatial opacity masks.
use super::*;
use crate::native_scene::NativeSceneCompositeMask;

impl Compiler<'_> {
    /// Reuse the live source walkers with one private builder and target frame.
    /// Parent slots and clip inventories are restored even when capture fails.
    pub(super) fn capture_scene(
        &mut self,
        identity: u64,
        dpi: [f64; 2],
        visual_brush: bool,
        paint: impl FnOnce(&mut Self) -> Result<()>,
    ) -> Result<Vec<u8>> {
        if self.capture_depth + 1 >= crate::native_scene::MAX_PICTURE_DEPTH as usize {
            return Err(MilStatus::InvalidGraph);
        }
        let capture =
            NativeSceneBuilder::new(identity, self.builder.generation()).map_err(builder_error)?;
        let builder = std::mem::replace(&mut self.builder, capture);
        let brushes = std::mem::take(&mut self.brushes);
        let images = std::mem::take(&mut self.images);
        let glyphs = std::mem::take(&mut self.glyphs);
        let clips = std::mem::take(&mut self.geometry_clips);
        let modes = std::mem::replace(&mut self.hit_owners, false);
        let original_dpi = std::mem::replace(&mut self.dpi, dpi);
        if let Some(frame) = &mut self.guideline_frame {
            frame.dpi = dpi;
        }
        self.capture_depth += 1;
        let result = if visual_brush {
            self.with_visual_brush(paint)
        } else {
            paint(self)
        }
        .and_then(|_| {
            self.builder
                .build()
                .map(|(bytes, _)| bytes)
                .map_err(builder_error)
        });
        self.capture_depth -= 1;
        self.builder = builder;
        self.brushes = brushes;
        self.images = images;
        self.glyphs = glyphs;
        self.geometry_clips = clips;
        self.hit_owners = modes;
        self.dpi = original_dpi;
        if let Some(frame) = &mut self.guideline_frame {
            frame.dpi = original_dpi;
        }
        result
    }

    pub(super) fn add_capture_image(
        &mut self,
        [width, height]: [u32; 2],
        bytes: &[u8],
    ) -> Result<u32> {
        self.builder
            .add_picture_image(
                wire::PictureImage {
                    struct_size: wire::PictureImage::WIRE_SIZE as u32,
                    width,
                    height,
                    dpi_scale: 1.0,
                    ..Default::default()
                },
                None,
                bytes,
            )
            .map_err(builder_error)
    }

    pub(super) fn is_spatial_brush(&self, handle: u32) -> bool {
        self.graph.resources.get(&handle).is_some_and(|resource| {
            matches!(&resource.body, Body::Record(record)
                if matches!(record.kind, MilCommand::LinearGradientBrush | MilCommand::RadialGradientBrush))
        }) || self.is_sampled_brush(handle)
    }

    pub(super) fn capture_brush_rectangle(
        &mut self,
        brush: u32,
        bounds: [f64; 4],
        mut scope: Scope,
        identity: u64,
        dpi: [f64; 2],
        visual_brush: bool,
    ) -> Result<Vec<u8>> {
        if bounds[2] <= 0.0 || bounds[3] <= 0.0 {
            return Err(MilStatus::UnsupportedCommand);
        }
        scope = scope.without_output_coverage();
        scope.subpixel_text_disabled = true;
        scope.aliased = true;
        self.capture_scene(identity, dpi, visual_brush, |compiler| {
            compiler.save_scope(scope, Default::default())?;
            compiler.paint_shape(
                paint::Shape::Rectangle(bounds, [0.0; 2]),
                Affine::default(),
                brush,
                0,
                scope,
                false,
            )?;
            compiler.builder.restore().map_err(builder_error)
        })
    }

    pub(super) fn spatial_opacity_mask(
        &mut self,
        brush: u32,
        bounds: [f64; 4],
        scope: Scope,
        brush_transform: Option<Affine>,
        clip: Option<geometry_tree::SourceClip>,
    ) -> Result<u32> {
        if self.is_sampled_brush(brush) {
            let bytes = self.capture_brush_rectangle(
                brush,
                bounds,
                scope,
                self.builder.scene_id(),
                self.dpi,
                false,
            )?;
            let mask = wire::LayerPictureMask {
                struct_size: wire::LayerPictureMask::WIRE_SIZE as u32,
                kind: SCENE_LAYER_MASK_PICTURE,
                stream_size: u32::try_from(bytes.len()).map_err(|_| MilStatus::CapacityExceeded)?,
                bounds: scope.transform.bounds(bounds)?,
                transform: NativeSceneBuilder::identity_transform(),
                opacity: 1.0,
                ..Default::default()
            };
            if let Some(clip) = clip {
                let (paths, segments, boolean_nodes) =
                    self.geometry_clips.source_clip_data(clip)?;
                return self
                    .builder
                    .add_composite_mask(NativeSceneCompositeMask {
                        brush_masks: &[],
                        geometry_masks: &[],
                        geometry_primitives: &[],
                        picture_masks: &[mask],
                        picture_streams: &bytes,
                        paths,
                        segments,
                        boolean_nodes,
                        gradient_stops: &[],
                        opacity: 1.0,
                    })
                    .map_err(builder_error);
            }
            self.builder
                .add_picture_mask(mask, &bytes)
                .map_err(builder_error)
        } else {
            let (brush, stops) = self.graph.gradient_brush(
                brush,
                bounds,
                brush_transform.unwrap_or(scope.transform).0,
            )?;
            let mask = wire::LayerBrushMask {
                struct_size: wire::LayerBrushMask::WIRE_SIZE as u32,
                kind: SCENE_LAYER_MASK_BRUSH,
                gradient_stop_count: stops.len() as u32,
                bounds: rect(bounds)?,
                transform: scope.transform.wire()?,
                opacity: 1.0,
                brush,
                ..Default::default()
            };
            if let Some(clip) = clip {
                let (paths, segments, boolean_nodes) =
                    self.geometry_clips.source_clip_data(clip)?;
                return self
                    .builder
                    .add_composite_mask(NativeSceneCompositeMask {
                        brush_masks: &[mask],
                        geometry_masks: &[],
                        geometry_primitives: &[],
                        picture_masks: &[],
                        picture_streams: &[],
                        paths,
                        segments,
                        boolean_nodes,
                        gradient_stops: &stops,
                        opacity: 1.0,
                    })
                    .map_err(builder_error);
            }
            self.builder
                .add_brush_mask(mask, &stops)
                .map_err(builder_error)
        }
    }
}
