//! Bitmap, media and DrawingImage lowering in original packet order.
use super::*;
use crate::native_scene::mil::images::ImageSource;
use crate::native_scene::{
    NativeSceneImageOptions,
    engine_resources::{NativeExternalImageInfo, NativeImageRole},
};

impl Compiler<'_> {
    pub(super) fn declare_external_images(&mut self) -> Result<Vec<MilExternalImageRequirement>> {
        let mut sources = Vec::new();
        for (&handle, resource) in &self.graph.resources {
            if let Body::Image(source) = &resource.body {
                if let Some((metadata, version)) = source.external() {
                    sources
                        .try_reserve(1)
                        .map_err(|_| MilStatus::CapacityExceeded)?;
                    sources.push((handle, metadata.size, version, resource.generation));
                }
            }
        }
        sources.sort_unstable_by_key(|entry| entry.0);
        let mut requirements = Vec::new();
        requirements
            .try_reserve_exact(sources.len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        self.images
            .try_reserve(sources.len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        for (handle, [width, height], content_version, source_generation) in sources {
            let index = self
                .builder
                .add_external_image(width, height)
                .map_err(builder_error)?;
            self.images.insert(handle, index);
            requirements.push(MilExternalImageRequirement {
                handle,
                source_generation,
                content_version,
                image: NativeExternalImageInfo {
                    size: [width, height],
                    resource_id: u64::from(index) + 1,
                    generation: self.builder.generation(),
                    role: NativeImageRole::Primary,
                },
            });
        }
        Ok(requirements)
    }

    pub(super) fn paint_image_packet(
        &mut self,
        view: MilCommandView<'_>,
        scope: Scope,
        depth: usize,
    ) -> Result<()> {
        use MilCommand::*;
        let view = view.exact()?;
        let drawing = matches!(view.kind, ImageDrawing | VideoDrawing);
        let media = matches!(view.kind, DrawVideo | DrawVideoAnimate | VideoDrawing);
        let start = if drawing { 8 } else { 4 };
        let initial = view.doubles::<4>(start)?;
        rect(initial)?;
        let source = view.word(start + 32)?;
        let trailing = view.word(start + 36)?;
        let animation = if drawing || matches!(view.kind, DrawVideoAnimate | DrawImageAnimate) {
            trailing
        } else {
            if trailing != 0 {
                return Err(MilStatus::MalformedBatch);
            }
            0
        };
        let placement = self.graph.animated_rect(initial, animation)?;
        if source == 0 {
            if media && !drawing {
                return Err(MilStatus::InvalidHandle);
            }
            return Ok(());
        }
        self.paint_image(source, placement, scope, media, depth, None)
    }

    /// Addressed source pixels are admitted only for owned bitmap producers.
    /// The original tile flags travel with the source rectangle.
    pub(super) fn paint_image(
        &mut self,
        handle: u32,
        placement: [f64; 4],
        scope: Scope,
        media: bool,
        depth: usize,
        addressed: Option<(wire::ImageRect, u32)>,
    ) -> Result<()> {
        if handle == 0 || placement[2] == 0.0 || placement[3] == 0.0 {
            return Ok(());
        }
        let resource = self
            .graph
            .resources
            .get(&handle)
            .ok_or(MilStatus::InvalidHandle)?;
        if media && resource.kind != TYPE_MEDIA_PLAYER {
            return Err(MilStatus::InvalidHandle);
        }
        if addressed.is_some()
            && !matches!(
                &resource.body,
                Body::Image(ImageSource::Bitmap {
                    pixels: Some(_),
                    ..
                })
            )
        {
            return Err(MilStatus::UnsupportedCommand);
        }
        if resource.kind == TYPE_DRAWING_IMAGE {
            let destination = rect(placement)?;
            if self.hit_owners {
                self.save_scope(
                    scope,
                    NativeSceneSaveOptions {
                        local_hit_rectangle: Some(destination),
                        ..Default::default()
                    },
                )?;
            }
            self.paint_drawing_image(handle, placement, scope, depth)?;
            if self.hit_owners {
                self.builder.restore().map_err(builder_error)?;
            }
            return Ok(());
        }
        let Body::Image(source) = &resource.body else {
            return Err(MilStatus::InvalidHandle);
        };
        if matches!(source, ImageSource::Media(_)) != media {
            return Err(MilStatus::InvalidHandle);
        }
        let metadata = source.metadata().ok_or(MilStatus::InvalidHandle)?;
        let [width, height] = metadata.size;
        let index = if let Some(&index) = self.images.get(&handle) {
            index
        } else {
            let ImageSource::Bitmap {
                pixels: Some(pixels),
                ..
            } = source
            else {
                return Err(MilStatus::InvalidHandle);
            };
            self.images
                .try_reserve(1)
                .map_err(|_| MilStatus::CapacityExceeded)?;
            let index = self
                .builder
                .add_rgba8_image(width, height, metadata.row_bytes, pixels)
                .map_err(builder_error)?;
            self.images.insert(handle, index);
            index
        };
        let full = wire::ImageRect {
            x: 0.0,
            y: 0.0,
            width: width as f32,
            height: height as f32,
        };
        let (source_rect, flags) = addressed.map_or((full, 0), |(source, flags)| {
            (source, SCENE_IMAGE_EXTENDED_SOURCE_RECT | flags)
        });
        let bounds = scope.transform.bounds(placement)?;
        let source = wire::ImageDraw {
            flags,
            image_width: width,
            image_height: height,
            row_bytes: metadata.row_bytes,
            sampling: scope.sampling,
            source_rect,
            destination_rect: rect(placement)?,
            transform: scope.transform.wire()?,
            opacity: 1.0,
            max_anisotropy: 1,
            ..Default::default()
        };
        self.paint_guideline_image(index, source, bounds, scope)
    }

    fn paint_drawing_image(
        &mut self,
        handle: u32,
        destination: [f64; 4],
        scope: Scope,
        depth: usize,
    ) -> Result<()> {
        let source = self.graph.drawing_image(handle)?;
        if source.drawing == 0 {
            return Ok(());
        }
        if depth >= MAX_VISUAL_DEPTH || self.active_drawings.contains(&handle) {
            return Err(MilStatus::InvalidGraph);
        }
        let source_bounds = if let Some(bounds) = source.bounds {
            bounds
        } else {
            let Some(bounds) = self.drawing_bounds(source.drawing, Affine::default(), None, 0)?
            else {
                return Ok(());
            };
            rect_doubles(bounds)
        };
        let [x, y, width, height] = destination;
        let [sx, sy, sw, sh] = source_bounds;
        let mut paint = scope;
        self.clip_source_rectangle(&mut paint, destination, scope.transform)?;
        paint.transform = Affine([
            width / sw,
            0.0,
            0.0,
            height / sh,
            x - sx * width / sw,
            y - sy * height / sh,
        ])
        .compose(scope.transform);
        self.active_drawings
            .try_reserve(1)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        self.active_drawings.insert(handle);
        self.save_scope(paint, Default::default())?;
        let result = self.drawing(source.drawing, paint, depth + 1);
        self.active_drawings.remove(&handle);
        result?;
        self.builder.restore().map_err(builder_error)
    }

    fn paint_guideline_image(
        &mut self,
        index: u32,
        image: wire::ImageDraw,
        bounds: wire::ImageRect,
        scope: Scope,
    ) -> Result<()> {
        let cubic = wire::ImageSamplingOptions {
            struct_size: 16,
            flags: 0,
            cubic_b: 1.0 / 3.0,
            cubic_c: 1.0 / 3.0,
        };
        let sampling = (image.sampling == IMAGE_SAMPLING_CUBIC).then_some(&cubic);
        let options = NativeSceneImageOptions {
            sampling,
            ..Default::default()
        };
        if !scope.per_point_guidelines {
            return self
                .builder
                .draw_image(index, image, bounds, SCENE_NO_INDEX, options)
                .map_err(builder_error);
        }
        let [dpi_x, dpi_y] = self.dpi;
        let inverse = scope
            .transform
            .inverse()
            .ok_or(MilStatus::UnsupportedCommand)?;
        let [a, b, c, d, ..] = inverse.0;
        let [margin_x, margin_y] = [2.0 / dpi_x, 2.0 / dpi_y];
        let local_x = a.abs() * margin_x + c.abs() * margin_y;
        let local_y = b.abs() * margin_x + d.abs() * margin_y;
        let [x, y, w, h] = rect_doubles(image.destination_rect);
        let [sx, sy, sw, sh] = rect_doubles(image.source_rect);
        let [ratio_x, ratio_y] = [sw / w, sh / h];
        let [bx, by, bw, bh] = rect_doubles(bounds);
        let storage = rect([
            bx - margin_x,
            by - margin_y,
            bw + 2.0 * margin_x,
            bh + 2.0 * margin_y,
        ])
        .map_err(|_| MilStatus::UnsupportedCommand)?;
        let sampled = wire::ImageDraw {
            flags: image.flags | SCENE_IMAGE_EXTENDED_SOURCE_RECT,
            destination_rect: rect([
                x - local_x,
                y - local_y,
                w + 2.0 * local_x,
                h + 2.0 * local_y,
            ])
            .map_err(|_| MilStatus::UnsupportedCommand)?,
            source_rect: rect([
                sx - local_x * ratio_x,
                sy - local_y * ratio_y,
                sw + 2.0 * local_x * ratio_x,
                sh + 2.0 * local_y * ratio_y,
            ])
            .map_err(|_| MilStatus::UnsupportedCommand)?,
            ..image
        };
        let mask = self.guideline_image_mask(image, bounds, storage, scope)?;
        let layer = wire::Layer {
            flags: SCENE_LAYER_FORCE_ISOLATION | SCENE_LAYER_BOUNDS,
            bounds: storage,
            opacity: 1.0,
            blend_mode: BLEND_SRC_OVER,
            mask_resource_index: mask,
            effect_resource_index: SCENE_NO_INDEX,
            ..Default::default()
        };
        self.save_scope(
            scope,
            NativeSceneSaveOptions {
                local_hit_rectangle: Some(image.destination_rect),
                ..Default::default()
            },
        )?;
        let mut paint = scope;
        paint.transform = Affine::default();
        paint.guidelines = None;
        paint.per_point_guidelines = false;
        self.save_scope(paint, Default::default())?;
        self.builder.push_layer(layer).map_err(builder_error)?;
        self.builder
            .draw_image(index, sampled, storage, SCENE_NO_INDEX, options)
            .map_err(builder_error)?;
        self.builder.pop_layer().map_err(builder_error)?;
        self.builder.restore().map_err(builder_error)?;
        self.builder.restore().map_err(builder_error)
    }

    fn guideline_image_mask(
        &mut self,
        image: wire::ImageDraw,
        bounds: wire::ImageRect,
        storage: wire::ImageRect,
        scope: Scope,
    ) -> Result<u32> {
        let mut coverage =
            NativeSceneBuilder::new(self.builder.scene_id(), self.builder.generation())
                .map_err(builder_error)?;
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
        let r = image.destination_rect;
        let right = r.x + r.width;
        let bottom = r.y + r.height;
        let corners = [[r.x, r.y], [right, r.y], [right, bottom], [r.x, bottom]]
            .map(|[x, y]| wire::Point { x, y });
        let segments = std::array::from_fn::<_, 4, _>(|i| wire::PathSegment {
            kind: PATH_SEGMENT_LINE,
            p0: corners[i],
            p1: corners[(i + 1) % 4],
            ..Default::default()
        });
        let paths = [wire::PathFill {
            segment_count: segments.len() as u64,
            min_x: r.x,
            min_y: r.y,
            max_x: right,
            max_y: bottom,
            color: wire::Color {
                r: 1.0,
                g: 1.0,
                b: 1.0,
                a: 1.0,
            },
            transform: image.transform,
            fill_rule: FILL_RULE_NON_ZERO,
            sample_grid: if scope.aliased { 1 } else { 8 },
            ..Default::default()
        }];
        coverage
            .save(state, Default::default())
            .map_err(builder_error)?;
        coverage
            .draw_paths(&paths, &segments, &[], bounds, SCENE_NO_INDEX, &[])
            .map_err(builder_error)?;
        coverage.restore().map_err(builder_error)?;
        let (bytes, _) = coverage.build().map_err(builder_error)?;
        let mask = wire::LayerPictureMask {
            bounds: storage,
            transform: NativeSceneBuilder::identity_transform(),
            opacity: 1.0,
            ..Default::default()
        };
        self.builder
            .add_picture_mask(mask, &bytes)
            .map_err(builder_error)
    }
}

pub(super) fn rect_doubles(rectangle: wire::ImageRect) -> [f64; 4] {
    [rectangle.x, rectangle.y, rectangle.width, rectangle.height].map(f64::from)
}
