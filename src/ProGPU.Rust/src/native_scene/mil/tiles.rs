//! MIL tile brush sources, sampled cache ownership and physical cache frames.
use super::{resources::Record, visuals::VisualBounds, *};

#[derive(Clone, Copy)]
pub(super) struct TileBrush {
    pub kind: u32,
    pub opacity: f64,
    pub opacity_animation: u32,
    pub transform: u32,
    pub relative_transform: u32,
    pub viewport: [f64; 4],
    pub viewbox: [f64; 4],
    pub viewport_units: u32,
    pub viewbox_units: u32,
    pub viewport_animation: u32,
    pub viewbox_animation: u32,
    pub stretch: u32,
    pub tile_mode: u32,
    pub alignment: [u32; 2],
    pub source: u32,
}

impl TileBrush {
    fn read(view: MilCommandView<'_>, kind: u32) -> Result<Self> {
        Ok(Self {
            kind,
            opacity: view.double(8)?,
            viewport: view.doubles(16)?,
            viewbox: view.doubles(48)?,
            opacity_animation: view.word(96)?,
            transform: view.word(100)?,
            relative_transform: view.word(104)?,
            viewport_units: view.word(108)?,
            viewbox_units: view.word(112)?,
            viewport_animation: view.word(116)?,
            viewbox_animation: view.word(120)?,
            stretch: view.word(124)?,
            tile_mode: view.word(128)?,
            alignment: [view.word(132)?, view.word(136)?],
            source: view.word(144)?,
        })
    }
}

/// The source provider's primary scale, texture caps and coherent revision.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct MilBitmapCacheRasterPolicy {
    /// Actual source provider's primary X and Y scales in physical pixels per logical unit.
    pub primary_dpi_scale: [f32; 2],
    /// Actual source provider's permitted cache texture width and height.
    pub maximum_texture_size: [u32; 2],
    /// Nonzero source revision that identifies this policy generation.
    pub source_revision: u64,
}

impl MilBitmapCacheRasterPolicy {
    fn valid(self) -> bool {
        self.primary_dpi_scale
            .into_iter()
            .all(|dpi| dpi.is_finite() && dpi > 0.0)
            && self
                .maximum_texture_size
                .into_iter()
                .all(|pixels| pixels != 0)
            && self.source_revision != 0
    }
}

#[derive(Clone, Copy, Default)]
pub(super) struct CacheBrushSideband {
    pub empty_source: u32,
    pub raster_policy: Option<MilBitmapCacheRasterPolicy>,
}

#[derive(Clone, Copy)]
pub(super) struct CacheBrush {
    pub opacity: f64,
    pub opacity_animation: u32,
    pub transform: u32,
    pub relative_transform: u32,
    pub cache: u32,
    pub target: u32,
    pub sideband: CacheBrushSideband,
}

impl CacheBrush {
    fn read(view: MilCommandView<'_>, sideband: CacheBrushSideband) -> Result<Self> {
        Ok(Self {
            opacity: view.double(8)?,
            opacity_animation: view.word(16)?,
            transform: view.word(20)?,
            relative_transform: view.word(24)?,
            cache: view.word(28)?,
            target: view.word(32)?,
            sideband,
        })
    }

    pub(super) fn shader_source(self) -> u32 {
        if self.sideband.empty_source != 0 {
            self.sideband.empty_source
        } else {
            self.target
        }
    }
}

#[derive(Clone, Copy)]
pub(super) struct BitmapCache {
    pub scale: f64,
    pub scale_animation: u32,
    pub snap: bool,
    pub clear_type: bool,
}

impl BitmapCache {
    fn read(view: MilCommandView<'_>) -> Result<Self> {
        let scale = view.double(8)?;
        let snap = view.word(20)?;
        let clear_type = view.word(24)?;
        if !scale.is_finite() || snap > 1 || clear_type > 1 {
            return Err(MilStatus::MalformedBatch);
        }
        Ok(Self {
            scale,
            scale_animation: view.word(16)?,
            snap: snap != 0,
            clear_type: clear_type != 0,
        })
    }
}

impl Default for BitmapCache {
    fn default() -> Self {
        Self {
            scale: 1.0,
            scale_animation: 0,
            snap: false,
            clear_type: false,
        }
    }
}

impl ResourceGraph {
    pub(super) fn tile_brush(&self, handle: u32) -> Result<TileBrush> {
        let resource = self
            .resources
            .get(&handle)
            .filter(|resource| {
                matches!(
                    resource.kind,
                    TYPE_IMAGE_BRUSH | TYPE_DRAWING_BRUSH | TYPE_VISUAL_BRUSH
                )
            })
            .ok_or(MilStatus::InvalidHandle)?;
        let Body::Record(record) = &resource.body else {
            return Err(MilStatus::InvalidHandle);
        };
        TileBrush::read(record.view(), resource.kind)
    }

    pub(super) fn bitmap_cache_brush(&self, handle: u32) -> Result<CacheBrush> {
        let view = self.record(handle, TYPE_BITMAP_CACHE_BRUSH)?.view();
        CacheBrush::read(
            view,
            self.cache_brush_sidebands
                .get(&handle)
                .copied()
                .unwrap_or_default(),
        )
    }

    pub(super) fn bitmap_cache(&self, handle: u32) -> Result<BitmapCache> {
        if handle == 0 {
            return Ok(BitmapCache::default());
        }
        BitmapCache::read(self.record(handle, TYPE_BITMAP_CACHE)?.view())
    }

    pub(super) fn cache_scale(&self, cache: BitmapCache) -> Result<f64> {
        let scale = self.animated_double(cache.scale, cache.scale_animation)?;
        if scale.is_finite() {
            Ok(scale.max(0.0))
        } else {
            Err(MilStatus::InvalidGraph)
        }
    }

    pub(super) fn is_sampled_brush(&self, handle: u32) -> bool {
        self.resources.get(&handle).is_some_and(|resource| {
            (TYPE_IMAGE_BRUSH..=TYPE_BITMAP_CACHE_BRUSH).contains(&resource.kind)
                && matches!(resource.body, Body::Record(_))
        })
    }

    pub(super) fn validate_bitmap_cache_shader_source(
        &self,
        handle: u32,
        require_pixels: bool,
    ) -> Result<()> {
        let brush = self.bitmap_cache_brush(handle)?;
        if require_pixels && brush.sideband.raster_policy.is_none() {
            return Err(MilStatus::UnsupportedCommand);
        }
        let mut selected = brush.cache;
        let source = brush.shader_source();
        if source != 0 {
            self.require(source, TYPE_VISUAL)
                .map_err(|_| MilStatus::UnsupportedCommand)?;
            let visual = match self.visual(source) {
                Ok(visual) => visual,
                Err(MilStatus::InvalidHandle) if !require_pixels => return Ok(()),
                Err(error) => return Err(error),
            };
            if brush.sideband.empty_source != 0
                && (brush.target != 0 || !matches!(visual.source_bounds, VisualBounds::Empty))
                || require_pixels && matches!(visual.source_bounds, VisualBounds::Unspecified)
            {
                return Err(MilStatus::UnsupportedCommand);
            }
            if selected == 0 {
                selected = visual.cache;
            }
        }
        if selected != 0 {
            self.require(selected, TYPE_BITMAP_CACHE)?;
            if require_pixels {
                self.cache_scale(self.bitmap_cache(selected)?)?;
            }
        }
        Ok(())
    }

    pub(super) fn apply_tile_packet(&mut self, view: MilCommandView<'_>) -> Result<bool> {
        use MilCommand::*;
        let kind = match view.kind {
            ImageBrush => TYPE_IMAGE_BRUSH,
            DrawingBrush => TYPE_DRAWING_BRUSH,
            VisualBrush => TYPE_VISUAL_BRUSH,
            BitmapCacheBrush => TYPE_BITMAP_CACHE_BRUSH,
            BitmapCache => TYPE_BITMAP_CACHE,
            _ => return Ok(false),
        };
        let view = view.exact()?;
        let handle = view.word(4)?;
        self.require(handle, kind)?;
        let mut dependencies = Vec::new();
        dependencies
            .try_reserve_exact(6)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        let mut depend = |value, accepts: fn(u32) -> bool| -> Result<()> {
            self.require_optional(value, accepts)?;
            if value != 0 {
                dependencies.push(value);
            }
            Ok(())
        };
        match view.kind {
            BitmapCache => {
                let cache = self::BitmapCache::read(view)?;
                depend(cache.scale_animation, |v| v == TYPE_DOUBLE)?;
            }
            BitmapCacheBrush => {
                let brush = CacheBrush::read(view, CacheBrushSideband::default())?;
                depend(brush.opacity_animation, |v| v == TYPE_DOUBLE)?;
                depend(brush.transform, is_transform)?;
                depend(brush.relative_transform, is_transform)?;
                depend(brush.cache, |v| v == TYPE_BITMAP_CACHE)?;
                depend(brush.target, is_visual)?;
                if !(0.0..=1.0).contains(&brush.opacity) {
                    return Err(MilStatus::MalformedBatch);
                }
            }
            _ => {
                let brush = TileBrush::read(view, kind)?;
                depend(brush.opacity_animation, |v| v == TYPE_DOUBLE)?;
                depend(brush.transform, is_transform)?;
                depend(brush.relative_transform, is_transform)?;
                depend(brush.viewport_animation, |v| v == TYPE_RECT)?;
                depend(brush.viewbox_animation, |v| v == TYPE_RECT)?;
                let domain: fn(u32) -> bool = match kind {
                    TYPE_IMAGE_BRUSH => {
                        |v| matches!(v, TYPE_DRAWING_IMAGE | TYPE_BITMAP_SOURCE..=TYPE_D3D_IMAGE)
                    }
                    TYPE_DRAWING_BRUSH => images::is_drawing,
                    _ => is_visual,
                };
                depend(brush.source, domain)?;
                if !(0.0..=1.0).contains(&brush.opacity)
                    || !tile_rect(brush.viewport)
                    || !tile_rect(brush.viewbox)
                    || brush.viewport_units > 1
                    || brush.viewbox_units > 1
                    || brush.stretch > 3
                    || brush.tile_mode > 4
                    || brush.alignment.into_iter().any(|a| a > 2)
                    || view.word(140)? > 1
                {
                    return Err(MilStatus::MalformedBatch);
                }
            }
        }
        self.update(
            handle,
            Body::Record(Record {
                kind: view.kind,
                bytes: owned(view.packet)?,
                dependencies: dependencies.into(),
            }),
        )?;
        if view.kind == BitmapCacheBrush {
            if let Some(sideband) = self.cache_brush_sidebands.get_mut(&handle) {
                sideband.empty_source = 0;
            }
        }
        Ok(true)
    }
}

impl MilChannel {
    /// Publish the original source provider's raster policy for this BitmapCacheBrush.
    pub fn set_bitmap_cache_brush_raster_policy(
        &mut self,
        handle: u32,
        policy: MilBitmapCacheRasterPolicy,
    ) -> Result<()> {
        let brush = self.graph.bitmap_cache_brush(handle)?;
        if !policy.valid() {
            return Err(MilStatus::InvalidArgument);
        }
        self.set_cache_brush_sideband(
            handle,
            CacheBrushSideband {
                raster_policy: Some(policy),
                ..brush.sideband
            },
        )
    }

    /// Retain a visual proved empty as the brush's ownership-only source.
    pub fn set_bitmap_cache_brush_empty_source(&mut self, handle: u32, visual: u32) -> Result<()> {
        let brush = self.graph.bitmap_cache_brush(handle)?;
        self.graph.require(visual, TYPE_VISUAL)?;
        let source = self.graph.visual(visual)?;
        if brush.target != 0 || !matches!(source.source_bounds, VisualBounds::Empty) {
            return Err(MilStatus::InvalidArgument);
        }
        self.set_cache_brush_sideband(
            handle,
            CacheBrushSideband {
                empty_source: visual,
                ..brush.sideband
            },
        )
    }

    fn set_cache_brush_sideband(
        &mut self,
        handle: u32,
        sideband: CacheBrushSideband,
    ) -> Result<()> {
        self.graph
            .cache_brush_sidebands
            .try_reserve(1)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        self.graph.cache_brush_sidebands.insert(handle, sideband);
        self.graph.invalidate_resource(handle)?;
        self.build_cache = None;
        Ok(())
    }
}

fn tile_rect([x, y, width, height]: [f64; 4]) -> bool {
    [x, y, width, height]
        == [
            f64::INFINITY,
            f64::INFINITY,
            f64::NEG_INFINITY,
            f64::NEG_INFINITY,
        ]
        || finite(&[x, y, width, height]) && width >= 0.0 && height >= 0.0
}

#[derive(Clone, Copy, Default)]
pub(super) struct CacheRasterFrame {
    pub size: [u32; 2],
    pub scale: [f32; 2],
    pub offset: [f32; 2],
}

impl CacheRasterFrame {
    pub(super) fn new(
        bounds: [f64; 4],
        selected: f64,
        policy: MilBitmapCacheRasterPolicy,
    ) -> Result<Self> {
        let [x, y, width, height] = bounds;
        if !finite(&bounds)
            || width < 0.0
            || height < 0.0
            || !selected.is_finite()
            || selected < 0.0
            || !policy.valid()
        {
            return Err(MilStatus::UnsupportedCommand);
        }
        let [left, top, right, bottom] = [x, y, x + width, y + height].map(|value| value as f32);
        if ![left, top, right, bottom].into_iter().all(f32::is_finite)
            || right < left
            || bottom < top
        {
            return Err(MilStatus::UnsupportedCommand);
        }
        if left == right || top == bottom || selected == 0.0 {
            return Ok(Self::default());
        }
        let mut frame = Self::default();
        for (i, (first, last)) in [(left, right), (top, bottom)].into_iter().enumerate() {
            let (size, scale, offset) = raster_axis(
                first,
                last,
                selected,
                policy.primary_dpi_scale[i],
                policy.maximum_texture_size[i],
            )?;
            frame.size[i] = size;
            frame.scale[i] = scale;
            frame.offset[i] = offset;
        }
        Ok(frame)
    }
}

fn raster_axis(
    first: f32,
    last: f32,
    selected: f64,
    primary: f32,
    limit: u32,
) -> Result<(u32, f32, f32)> {
    let extent = last - first;
    let scaled_extent = f64::from(extent) * selected;
    let requested = scaled_extent * f64::from(primary);
    if !(0.0..=f64::from(u32::MAX)).contains(&requested) {
        return Err(MilStatus::UnsupportedCommand);
    }
    let integer = requested as u32;
    let projected = requested as f32;
    let difference = integer as f32 - projected;
    let relative = difference / if projected == 0.0 { 1.0 } else { projected };
    let rounded = integer
        .checked_add(u32::from(relative.abs() >= 10.0 * f32::EPSILON))
        .ok_or(MilStatus::UnsupportedCommand)?;
    if rounded == 0 {
        return Ok((0, 0.0, 0.0));
    }
    let mut primary = f64::from(primary);
    if rounded > limit {
        primary *= f64::from(limit) / f64::from(rounded);
    }
    let scale = (selected * primary) as f32;
    let offset = -first * scale;
    if !scale.is_finite() || scale <= 0.0 || !offset.is_finite() {
        return Err(MilStatus::UnsupportedCommand);
    }
    Ok((rounded.min(limit), scale, offset))
}
