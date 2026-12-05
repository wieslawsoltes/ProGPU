//! Device-local WPF bitmap caches and raw cache sampler replay.
use super::*;
use crate::native_scene::mil::{
    effects::ShaderSamplerOwnership,
    tiles::{CacheRasterFrame, MilBitmapCacheRasterPolicy},
};

const CACHE: u32 = 0x4341_4348;
const BRUSH: u32 = 0x5642_5253;
const BRUSH_SCOPE: u32 = 0x4342_5343;
const BRUSH_OWNER: u32 = 0x4342_5253;
const RAW: u32 = 0x5243_4143;

#[derive(Clone, Copy, Default)]
struct CacheCapture {
    brush: u32,
    raw: Option<(CacheRasterFrame, MilBitmapCacheRasterPolicy)>,
}

pub(super) struct CacheReplay {
    pub content: Scope,
    pub skip: bool,
    pub(super) pushed: bool,
    input_only: bool,
}

impl CacheReplay {
    pub(super) fn restore(self, builder: &mut NativeSceneBuilder) -> Result<()> {
        if self.pushed {
            builder.restore().map_err(builder_error)?;
            builder.pop_layer().map_err(builder_error)?;
        }
        if self.input_only {
            builder.restore().map_err(builder_error)?;
        }
        Ok(())
    }
}

impl Compiler<'_> {
    pub(super) fn paint_bitmap_cache_brush(
        &mut self,
        handle: u32,
        use_bounds: [f64; 4],
        effective: Affine,
        mut scope: Scope,
    ) -> Result<()> {
        let brush = self.graph.bitmap_cache_brush(handle)?;
        if brush.target == 0 {
            return Ok(());
        }
        if !self.has_request {
            return Err(MilStatus::UnsupportedCommand);
        }
        let visual = self.graph.visual(brush.target)?.clone();
        if visual.scroll_enabled || !matches!(visual.source_bounds, VisualBounds::Extent(_)) {
            return Err(MilStatus::UnsupportedCommand);
        }
        if use_bounds[2] <= 0.0 || use_bounds[3] <= 0.0 {
            return Ok(());
        }
        let opacity = admit_opacity(
            self.graph
                .animated_double(brush.opacity, brush.opacity_animation)?,
        )?;
        if opacity == 0.0 {
            return Ok(());
        }
        scope.transform = self
            .tile_brush_transform(use_bounds, brush.transform, brush.relative_transform)?
            .compose(effective);
        scope.opacity *= opacity;
        if scope.transform.collapsed() {
            return Ok(());
        }
        let cache = if brush.cache == 0 {
            visual.cache
        } else {
            brush.cache
        };
        let capture = CacheCapture {
            brush: if brush.cache == 0 { 0 } else { handle },
            raw: None,
        };
        self.replay_cache_brush(handle, brush.target, &visual, cache, capture, scope)
    }

    pub(super) fn capture_cache_sampler(&mut self, handle: u32) -> Result<u32> {
        self.graph
            .validate_bitmap_cache_shader_source(handle, true)?;
        let mut ownership = FNV_OFFSET;
        self.graph.append_cache_resource_revision(
            handle,
            ShaderSamplerOwnership::BitmapCache,
            true,
            &mut ownership,
        )?;
        let brush = self.graph.bitmap_cache_brush(handle)?;
        let policy = brush
            .sideband
            .raster_policy
            .ok_or(MilStatus::UnsupportedCommand)?;
        let source = brush.shader_source();
        let visual = if source == 0 {
            None
        } else {
            Some(self.graph.visual(source)?.clone())
        };
        let cache = if brush.cache != 0 {
            brush.cache
        } else {
            visual.as_ref().map_or(0, |visual| visual.cache)
        };
        let scale = self.graph.cache_scale(self.graph.bitmap_cache(cache)?)?;
        let raster = match visual.as_ref().map(|visual| visual.source_bounds) {
            Some(VisualBounds::Extent(bounds)) => CacheRasterFrame::new(bounds, scale, policy)?,
            Some(VisualBounds::Empty) | None => CacheRasterFrame::default(),
            Some(VisualBounds::Unspecified) => return Err(MilStatus::UnsupportedCommand),
        };
        let absent = raster.size.contains(&0);
        let size = if absent { [1; 2] } else { raster.size };
        let mut identity = self.builder.scene_id();
        hash_slice(&mut identity, &RAW.to_le_bytes());
        hash_slice(&mut identity, &handle.to_le_bytes());
        hash_slice(&mut identity, &policy.source_revision.to_le_bytes());
        let bytes = self.capture_scene(finish_hash(identity), [1.0; 2], true, |compiler| {
            if absent {
                return Ok(());
            }
            let visual = visual.as_ref().ok_or(MilStatus::InvalidGraph)?;
            let capture = CacheCapture {
                brush: if brush.cache == 0 { 0 } else { handle },
                raw: Some((raster, policy)),
            };
            compiler.replay_cache_brush(handle, source, visual, cache, capture, Scope::default())
        })?;
        self.add_capture_image(size, &bytes)
    }

    fn replay_cache_brush(
        &mut self,
        brush: u32,
        visual: u32,
        source: &Visual,
        cache: u32,
        capture: CacheCapture,
        scope: Scope,
    ) -> Result<()> {
        if self.active_drawings.len() + 2 > MAX_VISUAL_DEPTH
            || self.active_drawings.contains(&brush)
            || self.active_drawings.contains(&visual)
            || self.active_visuals.contains(&visual)
        {
            return Err(MilStatus::InvalidGraph);
        }
        self.active_drawings
            .try_reserve(2)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        self.active_drawings.insert(brush);
        self.active_drawings.insert(visual);
        let result = (|| {
            let replay =
                self.push_cache_layer(visual, source, cache, scope, Some(capture), None)?;
            let parent_scope = self.cache_brush_scope;
            let mut identity = FNV_OFFSET;
            hash_slice(&mut identity, &parent_scope.to_le_bytes());
            hash_slice(&mut identity, &capture.brush.to_le_bytes());
            hash_slice(&mut identity, &visual.to_le_bytes());
            self.cache_brush_scope = finish_hash(identity);
            let depth = self.active_drawings.len();
            let painted = self.with_visual_brush(|compiler| {
                if replay.skip {
                    return Ok(());
                }
                compiler.record_visual_visit(depth);
                compiler.with_independent_clips(|compiler| {
                    compiler.paint_visual_payload(visual, source, replay.content, depth)
                })
            });
            self.cache_brush_scope = parent_scope;
            painted?;
            replay.restore(&mut self.builder)
        })();
        self.active_drawings.remove(&visual);
        self.active_drawings.remove(&brush);
        result
    }

    pub(super) fn push_visual_cache(
        &mut self,
        handle: u32,
        visual: &Visual,
        scope: Scope,
        opacity_brush: Option<u32>,
    ) -> Result<CacheReplay> {
        self.push_cache_layer(handle, visual, visual.cache, scope, None, opacity_brush)
    }

    fn push_cache_layer(
        &mut self,
        handle: u32,
        visual: &Visual,
        cache_handle: u32,
        scope: Scope,
        capture: Option<CacheCapture>,
        opacity_brush: Option<u32>,
    ) -> Result<CacheReplay> {
        let mut replay = CacheReplay {
            content: scope,
            skip: false,
            pushed: false,
            input_only: false,
        };
        if cache_handle == 0 && capture.is_none() {
            return Ok(replay);
        }
        let cache = self.graph.bitmap_cache(cache_handle)?;
        let scale = self.graph.cache_scale(cache)?;
        let record_owner = self.hit_owners && capture.is_none();
        if record_owner && (scope.geometry_clip.is_some() || opacity_brush.is_some()) {
            return Err(MilStatus::UnsupportedCommand);
        }
        if scale == 0.0 {
            if record_owner {
                self.builder
                    .save(
                        SCENE_NO_INDEX,
                        NativeSceneSaveOptions {
                            input_only: true,
                            ..Default::default()
                        },
                    )
                    .map_err(builder_error)?;
                replay.input_only = true;
            } else {
                replay.skip = true;
            }
            return Ok(replay);
        }
        let VisualBounds::Extent(bounds) = visual.source_bounds else {
            return Err(MilStatus::UnsupportedCommand);
        };
        if !tiles::tile_sampling(scope.sampling) {
            return Err(MilStatus::UnsupportedCommand);
        }
        let raw = capture.and_then(|capture| capture.raw);
        let [x, y, width, height] = bounds;
        let raster_size = raw.map_or([width * scale, height * scale], |(raster, _)| {
            raster.size.map(f64::from)
        });
        if !finite_f32(&raster_size) || raster_size.into_iter().any(|extent| extent <= 0.0) {
            return Err(MilStatus::InvalidGraph);
        }

        let visual_brush = capture.is_some() || self.visual_brush_depth != 0;
        let content_revision = self.cache_content_revision(CacheRevision {
            visual: handle,
            cache: cache_handle,
            bounds,
            scale,
            raw,
            capture: capture.is_some(),
            clear_type: cache.clear_type,
            animation: cache.scale_animation,
            visual_brush,
        })?;
        let owner = self.cache_owner(handle, capture, visual_brush);
        let to_local = Affine([1.0 / scale, 0.0, 0.0, 1.0 / scale, x, y]);
        let mut composite = if raw.is_some() {
            Affine::default()
        } else {
            to_local.compose(scope.transform)
        };
        let mut mask_scope = scope;
        let hit_transform = record_owner.then(|| composite.wire()).transpose()?;
        if capture.is_none() && cache.snap {
            if self.dpi[0] != self.dpi[1] {
                return Err(MilStatus::UnsupportedCommand);
            }
            let dpi = self.dpi[0] as f32;
            let px = composite.0[4] as f32 * dpi;
            let py = composite.0[5] as f32 * dpi;
            if !px.is_finite() || !py.is_finite() || !dpi.is_finite() || dpi <= 0.0 {
                return Err(MilStatus::InvalidGraph);
            }
            let dx = -f64::from((px - px.floor()) / dpi);
            let dy = -f64::from((py - py.floor()) / dpi);
            let snapped = Affine::translate(dx, dy);
            composite = composite.compose(snapped);
            mask_scope.transform = mask_scope.transform.compose(snapped);
        }
        let mut output = scope;
        output.transform = composite;
        output.opacity = 1.0;
        output.geometry_clip = None;
        if capture.is_none() && visual.effect != 0 {
            output.clip = None;
        }
        let composite = self
            .builder
            .add_state(output.wire()?)
            .map_err(builder_error)?;
        let opacity_mask = if let Some(brush) = opacity_brush {
            if self.is_sampled_brush(brush)
                && scope.guidelines.is_some()
                && self.dpi[0] != self.dpi[1]
            {
                return Err(MilStatus::UnsupportedCommand);
            }
            Some(self.spatial_opacity_mask(
                brush,
                bounds,
                mask_scope,
                Some(scope.transform),
                scope.geometry_clip,
            )?)
        } else {
            None
        };
        let layer = wire::Layer {
            flags: SCENE_LAYER_CACHE_CONTENT
                | SCENE_LAYER_CACHE_LOCAL_SPACE
                | SCENE_LAYER_BOUNDS
                | if capture.is_some() || self.cache_brush_scope != 0 {
                    SCENE_LAYER_CACHE_SHARED
                } else {
                    0
                }
                | tiles::layer_sampling(scope.sampling),
            bounds: rect([0.0, 0.0, raster_size[0], raster_size[1]])?,
            opacity: scope.opacity as f32,
            blend_mode: BLEND_SRC_OVER,
            mask_resource_index: opacity_mask
                .or_else(|| scope.geometry_clip.map(|clip| clip.resource))
                .unwrap_or(SCENE_NO_INDEX),
            effect_resource_index: SCENE_NO_INDEX,
            content_revision,
            composite_revision: owner,
            reserved0: composite,
            ..Default::default()
        };
        self.builder
            .push_layer_with_source(
                layer,
                if record_owner {
                    NativeSceneLayerHitTestMode::SourceLocalCache
                } else {
                    NativeSceneLayerHitTestMode::Unspecified
                },
                hit_transform,
            )
            .map_err(builder_error)?;
        let raster_transform = if let Some((raster, _)) = raw {
            Affine([
                f64::from(raster.scale[0]),
                0.0,
                0.0,
                f64::from(raster.scale[1]),
                f64::from(raster.offset[0]),
                f64::from(raster.offset[1]),
            ])
        } else {
            Affine([scale, 0.0, 0.0, scale, -x * scale, -y * scale])
        };
        let mut content = Scope {
            transform: raster_transform,
            subpixel_text_disabled: !cache.clear_type,
            ..Default::default()
        };
        if capture.is_some() {
            content.apply_visual_options(visual.options);
            guidelines::apply_static(
                &mut self.builder,
                &mut content,
                [&visual.guidelines[0], &visual.guidelines[1]],
                false,
            )?;
        }
        self.save_scope(content, Default::default())?;
        replay.pushed = true;
        replay.content = content;
        Ok(replay)
    }

    fn cache_content_revision(&self, source: CacheRevision) -> Result<u64> {
        let mut revision = FNV_OFFSET;
        if source.visual_brush {
            hash_slice(&mut revision, &BRUSH.to_le_bytes());
        }
        hash_slice(&mut revision, &source.cache.to_le_bytes());
        hash_slice(&mut revision, &source.scale.to_bits().to_le_bytes());
        hash_slice(&mut revision, &[u8::from(source.clear_type)]);
        for value in source.bounds {
            hash_slice(&mut revision, &value.to_bits().to_le_bytes());
        }
        if let Some((raster, policy)) = source.raw {
            hash_slice(&mut revision, &RAW.to_le_bytes());
            for value in policy.primary_dpi_scale {
                hash_slice(&mut revision, &value.to_bits().to_le_bytes());
            }
            for value in policy.maximum_texture_size {
                hash_slice(&mut revision, &value.to_le_bytes());
            }
            hash_slice(&mut revision, &policy.source_revision.to_le_bytes());
            for value in raster.size {
                hash_slice(&mut revision, &value.to_le_bytes());
            }
            for value in raster.scale.into_iter().chain(raster.offset) {
                hash_slice(&mut revision, &value.to_bits().to_le_bytes());
            }
        }
        if source.animation != 0 {
            let animation = self.graph.require(source.animation, TYPE_DOUBLE)?;
            hash_slice(&mut revision, &animation.generation.to_le_bytes());
        }
        self.graph.append_visual_cache_content_revision(
            source.visual,
            false,
            source.capture,
            &mut revision,
        )?;
        Ok(finish_hash(revision))
    }

    fn cache_owner(&self, visual: u32, capture: Option<CacheCapture>, visual_brush: bool) -> u64 {
        let mut owner = FNV_OFFSET;
        hash_slice(&mut owner, &CACHE.to_le_bytes());
        hash_slice(&mut owner, &self.builder.scene_id().to_le_bytes());
        if visual_brush {
            hash_slice(&mut owner, &BRUSH.to_le_bytes());
        }
        hash_slice(&mut owner, &visual.to_le_bytes());
        if self.cache_brush_scope != 0 {
            hash_slice(&mut owner, &BRUSH_SCOPE.to_le_bytes());
            hash_slice(&mut owner, &self.cache_brush_scope.to_le_bytes());
        }
        if let Some(capture) = capture {
            hash_slice(&mut owner, &BRUSH_OWNER.to_le_bytes());
            hash_slice(&mut owner, &capture.brush.to_le_bytes());
            if capture.raw.is_some() {
                hash_slice(&mut owner, &RAW.to_le_bytes());
            }
        }
        finish_hash(owner)
    }
}

#[derive(Clone, Copy)]
struct CacheRevision {
    visual: u32,
    cache: u32,
    bounds: [f64; 4],
    scale: f64,
    raw: Option<(CacheRasterFrame, MilBitmapCacheRasterPolicy)>,
    capture: bool,
    clear_type: bool,
    animation: u32,
    visual_brush: bool,
}
