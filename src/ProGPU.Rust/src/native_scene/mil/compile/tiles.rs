//! Original MIL sampled-brush mapping and retained tile replay.
use super::*;
use crate::native_scene::mil::{images::ImageSource, tiles::TileBrush};

struct TileFrame {
    viewport: [f64; 4],
    viewbox: [f64; 4],
    content_to_viewport: Affine,
    brush_transform: Affine,
    tile_to_target: Affine,
    content_to_target: Affine,
}

#[derive(Clone, Copy)]
enum Source {
    Bitmap { size: [u32; 2], owned: bool },
    Drawing,
    DrawingImage,
    Visual,
}

struct TileInput {
    handle: u32,
    brush: TileBrush,
    source: Source,
    bounds: [f64; 4],
}

impl Compiler<'_> {
    pub(super) fn is_sampled_brush(&self, handle: u32) -> bool {
        self.graph.is_sampled_brush(handle)
    }

    pub(super) fn paint_tile_source(
        &mut self,
        handle: u32,
        use_bounds: [f64; 4],
        effective: Affine,
        scope: Scope,
        support: Option<[f64; 4]>,
    ) -> Result<()> {
        let support = support.unwrap_or(use_bounds);
        if self
            .graph
            .resources
            .get(&handle)
            .is_some_and(|entry| entry.kind == TYPE_BITMAP_CACHE_BRUSH)
        {
            let mut composite = scope;
            self.clip_source_rectangle(&mut composite, support, effective)?;
            return self.paint_bitmap_cache_brush(handle, use_bounds, effective, composite);
        }
        let brush = self.graph.tile_brush(handle)?;
        if brush.source == 0 {
            return Ok(());
        }
        let repeated = brush.tile_mode != 0;
        if repeated && (!self.has_request || !tile_sampling(scope.sampling)) {
            return Err(MilStatus::UnsupportedCommand);
        }
        let Some((source, content)) = self.tile_source_bounds(brush)? else {
            return Ok(());
        };
        let Some(frame) = self.tile_frame(brush, use_bounds, content, effective)? else {
            return Ok(());
        };
        let opacity = admit_opacity(
            self.graph
                .animated_double(brush.opacity, brush.opacity_animation)?,
        )?;
        let mut clipped = scope;
        self.clip_source_rectangle(&mut clipped, support, effective)?;
        if !repeated {
            self.clip_source_rectangle(&mut clipped, frame.viewport, frame.tile_to_target)?;
        }
        clipped.transform = frame.content_to_target;
        clipped.opacity *= opacity;
        if let Source::Bitmap { owned, size } = source {
            if !repeated {
                return self.save_and_paint_tile_bitmap(brush.source, content, clipped, None);
            }
            if let Some((destination, source)) =
                repeated_bitmap_mapping(brush, &frame, support, content, owned, size, scope)?
            {
                clipped.transform = frame.tile_to_target;
                let [u, v] = address_modes(brush.tile_mode);
                let flags = (u << SCENE_IMAGE_ADDRESS_U_SHIFT) | (v << SCENE_IMAGE_ADDRESS_V_SHIFT);
                return self.save_and_paint_tile_bitmap(
                    brush.source,
                    destination,
                    clipped,
                    Some((source, flags)),
                );
            }
        }
        if self.active_drawings.len() >= MAX_VISUAL_DEPTH || self.active_drawings.contains(&handle)
        {
            return Err(MilStatus::InvalidGraph);
        }
        self.active_drawings
            .try_reserve(1)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        self.active_drawings.insert(handle);
        let result = self.paint_isolated_tile(
            TileInput {
                handle,
                brush,
                source,
                bounds: content,
            },
            support,
            effective,
            frame,
            scope,
            clipped,
        );
        self.active_drawings.remove(&handle);
        result
    }

    fn tile_source_bounds(&self, brush: TileBrush) -> Result<Option<(Source, [f64; 4])>> {
        let graph = self.graph;
        let entry = graph
            .resources
            .get(&brush.source)
            .ok_or(MilStatus::InvalidHandle)?;
        let (source, bounds) = match brush.kind {
            TYPE_VISUAL_BRUSH => {
                if !self.has_request {
                    return Err(MilStatus::UnsupportedCommand);
                }
                let source = graph.visual(brush.source)?;
                match source.source_bounds {
                    VisualBounds::Empty => return Ok(None),
                    VisualBounds::Extent(bounds) => (Source::Visual, bounds),
                    VisualBounds::Unspecified => return Err(MilStatus::UnsupportedCommand),
                }
            }
            TYPE_DRAWING_BRUSH => {
                let Some(bounds) = self.drawing_bounds(brush.source, Affine::default(), None, 0)?
                else {
                    return Ok(None);
                };
                (Source::Drawing, images::rect_doubles(bounds))
            }
            TYPE_IMAGE_BRUSH => match &entry.body {
                Body::Image(ImageSource::Bitmap { metadata, pixels }) => {
                    let [width, height] = metadata.natural_size();
                    (
                        Source::Bitmap {
                            size: metadata.size,
                            owned: pixels.is_some(),
                        },
                        [0.0, 0.0, width, height],
                    )
                }
                Body::Image(ImageSource::D3d(frame)) => {
                    let (metadata, _) = frame.ok_or(MilStatus::InvalidHandle)?;
                    let [width, height] = metadata.size.map(f64::from);
                    (
                        Source::Bitmap {
                            size: metadata.size,
                            owned: false,
                        },
                        [0.0, 0.0, width, height],
                    )
                }
                Body::DrawingImage(source) => {
                    if source.drawing == 0 {
                        return Ok(None);
                    }
                    let bounds = if let Some(bounds) = source.bounds {
                        bounds
                    } else {
                        let Some(bounds) =
                            self.drawing_bounds(source.drawing, Affine::default(), None, 0)?
                        else {
                            return Ok(None);
                        };
                        images::rect_doubles(bounds)
                    };
                    (Source::DrawingImage, bounds)
                }
                _ => return Err(MilStatus::UnsupportedCommand),
            },
            _ => return Err(MilStatus::UnsupportedCommand),
        };
        Ok((bounds[2] > 0.0 && bounds[3] > 0.0).then_some((source, bounds)))
    }

    fn tile_frame(
        &self,
        brush: TileBrush,
        use_bounds: [f64; 4],
        content: [f64; 4],
        effective: Affine,
    ) -> Result<Option<TileFrame>> {
        let mut viewport = self
            .graph
            .animated_rect(brush.viewport, brush.viewport_animation)?;
        let mut viewbox = self
            .graph
            .animated_rect(brush.viewbox, brush.viewbox_animation)?;
        if [viewport[2], viewport[3], viewbox[2], viewbox[3]]
            .into_iter()
            .any(|v| v <= 0.0)
        {
            return Ok(None);
        }
        if brush.viewport_units == 1 {
            viewport = relative_rect(viewport, use_bounds);
        }
        if brush.viewbox_units == 1 {
            viewbox = relative_rect(viewbox, content);
        }
        let [vx, vy, vw, vh] = viewport;
        let [sx, sy, sw, sh] = viewbox;
        let mut scale = [vw / sw, vh / sh];
        match brush.stretch {
            0 => scale = [1.0; 2],
            2 => scale = [scale[0].min(scale[1]); 2],
            3 => scale = [scale[0].max(scale[1]); 2],
            _ => {}
        }
        let [a, d] = scale;
        let [x, y] = brush.alignment.map(f64::from);
        let content_to_viewport = Affine([
            a,
            0.0,
            0.0,
            d,
            vx + (vw - sw * a) * x * 0.5 - sx * a,
            vy + (vh - sh * d) * y * 0.5 - sy * d,
        ]);
        let brush_transform =
            self.tile_brush_transform(use_bounds, brush.transform, brush.relative_transform)?;
        let tile_to_target = brush_transform.compose(effective);
        let content_to_target = content_to_viewport.compose(tile_to_target);
        if !finite_f32(&content_to_target.0) || !finite_f32(&content[2..]) {
            return Err(MilStatus::UnsupportedCommand);
        }
        if content_to_target.collapsed() {
            return Ok(None);
        }
        Ok(Some(TileFrame {
            viewport,
            viewbox,
            content_to_viewport,
            brush_transform,
            tile_to_target,
            content_to_target,
        }))
    }

    pub(super) fn tile_brush_transform(
        &self,
        [x, y, width, height]: [f64; 4],
        absolute: u32,
        relative: u32,
    ) -> Result<Affine> {
        let mut transform = Affine::default();
        if relative != 0 {
            let to_relative =
                Affine([1.0 / width, 0.0, 0.0, 1.0 / height, -x / width, -y / height]);
            let from_relative = Affine([width, 0.0, 0.0, height, x, y]);
            transform = to_relative
                .compose(self.graph.transform(relative)?)
                .compose(from_relative);
        }
        if absolute != 0 {
            transform = transform.compose(self.graph.transform(absolute)?);
        }
        Ok(transform)
    }

    fn save_and_paint_tile_bitmap(
        &mut self,
        handle: u32,
        destination: [f64; 4],
        content: Scope,
        addressed: Option<(wire::ImageRect, u32)>,
    ) -> Result<()> {
        let mut paint = content;
        paint.transform = Affine::default();
        self.save_scope(paint, Default::default())?;
        self.paint_image(handle, destination, content, false, 0, addressed)?;
        self.builder.restore().map_err(builder_error)
    }

    fn paint_isolated_tile(
        &mut self,
        TileInput {
            handle,
            brush,
            source,
            bounds: content_bounds,
        }: TileInput,
        support: [f64; 4],
        effective: Affine,
        frame: TileFrame,
        original: Scope,
        clipped: Scope,
    ) -> Result<()> {
        let mut content = clipped.without_output_coverage();
        let mut layer = wire::Layer {
            flags: SCENE_LAYER_FORCE_ISOLATION,
            opacity: clipped.opacity as f32,
            blend_mode: BLEND_SRC_OVER,
            mask_resource_index: SCENE_NO_INDEX,
            effect_resource_index: SCENE_NO_INDEX,
            ..Default::default()
        };
        if brush.tile_mode == 0 {
            self.attach_output_clip(&mut layer, clipped)?;
        } else {
            if self.dpi[0] != self.dpi[1] {
                return Err(MilStatus::UnsupportedCommand);
            }
            let dpi = f64::from(self.dpi[0] as f32);
            let [x, y, w, h] = frame.viewport;
            let [a, b, c, d, ..] = frame.tile_to_target.0;
            let pixels = [(w * dpi * a.hypot(b)).ceil(), (h * dpi * c.hypot(d)).ceil()];
            let [page_width, page_height] = pixels.map(|n| n / dpi);
            let [width, height] = [
                page_extent(page_width, pixels[0], dpi)?,
                page_extent(page_height, pixels[1], dpi)?,
            ];
            let inverse = frame
                .tile_to_target
                .inverse()
                .ok_or(MilStatus::UnsupportedCommand)?;
            let normalize = Affine([1.0 / w, 0.0, 0.0, 1.0 / h, -x / w, -y / h]);
            let inverse_tile = inverse.compose(normalize).wire()?;
            let output = effective.bounds(support)?;
            let [address_u, address_v] = address_modes(brush.tile_mode);
            let composite = self.output_clip_state(clipped)?;
            let tile = self
                .builder
                .add_tile_composite(wire::TileComposite {
                    struct_size: wire::TileComposite::WIRE_SIZE as u32,
                    address_u,
                    address_v,
                    output_x: output.x,
                    output_y: output.y,
                    output_width: output.width,
                    output_height: output.height,
                    m11: inverse_tile.m11,
                    m12: inverse_tile.m12,
                    m21: inverse_tile.m21,
                    m22: inverse_tile.m22,
                    m31: inverse_tile.m31,
                    m32: inverse_tile.m32,
                    ..Default::default()
                })
                .map_err(builder_error)?;
            layer.flags = SCENE_LAYER_BOUNDS
                | SCENE_LAYER_CACHE_CONTENT
                | SCENE_LAYER_CACHE_LOCAL_SPACE
                | SCENE_LAYER_CACHE_TILE
                | SCENE_LAYER_CACHE_SHARED
                | layer_sampling(original.sampling);
            layer.bounds = wire::ImageRect {
                x: 0.0,
                y: 0.0,
                width,
                height,
            };
            layer.mask_resource_index = clipped
                .geometry_clip
                .map_or(SCENE_NO_INDEX, |clip| clip.resource);
            layer.reserved0 = composite;
            layer.reserved1 = tile;
            let viewport_to_page = Affine([
                page_width / w,
                0.0,
                0.0,
                page_height / h,
                -x * page_width / w,
                -y * page_height / h,
            ]);
            content.transform = frame.content_to_viewport.compose(viewport_to_page);
            let mut revision = FNV_OFFSET;
            hash_slice(&mut revision, &0x5449_4c45u32.to_le_bytes());
            hash_slice(&mut revision, &self.builder.scene_id().to_le_bytes());
            hash_slice(&mut revision, &handle.to_le_bytes());
            for value in [dpi, page_width, page_height]
                .into_iter()
                .chain(content.transform.0)
                .chain([content_bounds[2], content_bounds[3]])
            {
                hash_slice(&mut revision, &value.to_bits().to_le_bytes());
            }
            hash_slice(&mut revision, &original.sampling.to_le_bytes());
            hash_slice(
                &mut revision,
                &[
                    u8::from(original.aliased),
                    u8::from(original.clear_type),
                    u8::from(original.subpixel_text_disabled),
                ],
            );
            hash_slice(&mut revision, &original.text_rendering.to_le_bytes());
            hash_slice(&mut revision, &original.text_hinting.to_le_bytes());
            layer.composite_revision = finish_hash(revision);
            self.graph.append_cache_resource_revision(
                brush.source,
                effects::ShaderSamplerOwnership::Ordinary,
                false,
                &mut revision,
            )?;
            layer.content_revision = finish_hash(revision);
        }
        self.builder.push_layer(layer).map_err(builder_error)?;
        self.with_independent_clips(|compiler| match source {
            Source::Visual => {
                let depth = compiler.active_drawings.len() + 1;
                compiler.with_visual_brush(|compiler| {
                    compiler.append_visual(brush.source, content, depth)
                })
            }
            Source::Drawing => {
                compiler.save_scope(content, Default::default())?;
                compiler.drawing(brush.source, content, compiler.active_drawings.len())?;
                compiler.builder.restore().map_err(builder_error)
            }
            Source::DrawingImage => compiler.paint_image(
                brush.source,
                content_bounds,
                content,
                false,
                compiler.active_drawings.len(),
                None,
            ),
            Source::Bitmap { .. } => {
                compiler.save_and_paint_tile_bitmap(brush.source, content_bounds, content, None)
            }
        })?;
        self.builder.pop_layer().map_err(builder_error)
    }

    pub(super) fn output_clip_state(&mut self, scope: Scope) -> Result<u32> {
        let mut state = NativeSceneBuilder::identity_state();
        if let Some(clip) = scope.clip {
            state.flags = SCENE_STATE_CLIP_RECT;
            state.clip_rect = clip;
        }
        self.builder.add_state(state).map_err(builder_error)
    }

    pub(super) fn attach_output_clip(
        &mut self,
        layer: &mut wire::Layer,
        scope: Scope,
    ) -> Result<()> {
        layer.mask_resource_index = scope
            .geometry_clip
            .map_or(SCENE_NO_INDEX, |clip| clip.resource);
        if scope.clip.is_some() {
            layer.flags |= SCENE_LAYER_COMPOSITE_STATE;
            layer.reserved0 = self.output_clip_state(scope)?;
        }
        Ok(())
    }
}

fn relative_rect([x, y, w, h]: [f64; 4], [bx, by, bw, bh]: [f64; 4]) -> [f64; 4] {
    [bx + x * bw, by + y * bh, w * bw, h * bh]
}

fn repeated_bitmap_mapping(
    brush: TileBrush,
    frame: &TileFrame,
    support: [f64; 4],
    content: [f64; 4],
    owned: bool,
    size: [u32; 2],
    scope: Scope,
) -> Result<Option<([f64; 4], wire::ImageRect)>> {
    let m = frame.content_to_viewport.0;
    let [x, y, width, height] = frame.viewport;
    let [a, b, c, d, ..] = frame.brush_transform.0;
    let full = brush.stretch == 1
        || m[4] == x && m[5] == y && content[2] * m[0] == width && content[3] * m[3] == height;
    if scope.per_point_guidelines
        || scope.sampling != IMAGE_SAMPLING_LINEAR
        || !owned
        || frame.viewbox != content
        || !full
        || b != 0.0
        || c != 0.0
        || a <= 0.0
        || d <= 0.0
    {
        return Ok(None);
    }
    let inverse = frame
        .brush_transform
        .inverse()
        .ok_or(MilStatus::UnsupportedCommand)?;
    let destination = inverse
        .bounds(support)
        .map_err(|_| MilStatus::UnsupportedCommand)?;
    let destination = images::rect_doubles(destination);
    let [sx, sy] = size.map(f64::from);
    let source = rect([
        (destination[0] - x) / width * sx,
        (destination[1] - y) / height * sy,
        destination[2] / width * sx,
        destination[3] / height * sy,
    ])
    .map_err(|_| MilStatus::UnsupportedCommand)?;
    Ok(Some((destination, source)))
}

fn address_modes(mode: u32) -> [u32; 2] {
    [
        if matches!(mode, 1 | 3) {
            IMAGE_ADDRESS_MIRROR_REPEAT
        } else {
            IMAGE_ADDRESS_REPEAT
        },
        if matches!(mode, 2 | 3) {
            IMAGE_ADDRESS_MIRROR_REPEAT
        } else {
            IMAGE_ADDRESS_REPEAT
        },
    ]
}

pub(super) fn tile_sampling(sampling: u32) -> bool {
    matches!(
        sampling,
        IMAGE_SAMPLING_LINEAR | IMAGE_SAMPLING_NEAREST | IMAGE_SAMPLING_FANT
    )
}

pub(super) fn layer_sampling(sampling: u32) -> u32 {
    match sampling {
        IMAGE_SAMPLING_NEAREST => SCENE_LAYER_CACHE_NEAREST,
        IMAGE_SAMPLING_FANT => SCENE_LAYER_CACHE_FANT,
        _ => 0,
    }
}

fn page_extent(extent: f64, pixels: f64, dpi: f64) -> Result<f32> {
    if !finite_f32(&[extent]) || extent <= 0.0 || pixels > 16_777_216.0 {
        return Err(MilStatus::UnsupportedCommand);
    }
    let mut bound = extent as f32;
    if (f64::from(bound) * dpi).ceil() > pixels {
        bound = f32::from_bits(bound.to_bits() - 1);
    }
    if (f64::from(bound) * dpi).ceil() != pixels {
        return Err(MilStatus::UnsupportedCommand);
    }
    Ok(bound)
}
