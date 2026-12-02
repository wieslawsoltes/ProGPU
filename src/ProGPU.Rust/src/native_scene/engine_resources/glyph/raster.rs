//! Original native glyph shelf placement and byte-exact coverage sharing.
use super::atlas::{NativeGlyphAtlasUpdate, Shelf};
use super::*;
use crate::native_scene::registered_glyphs::RegisteredRasterKey;
use crate::text::{
    glyph::{GlyphUniforms, GpuGlyphRecord},
    paint::GlyphInstance,
};
use std::collections::HashMap;

/// Original grayscale glyph coverage tile and its staging placement.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeGlyphRaster {
    /// Selected horizontal destination coordinate in the grayscale atlas.
    pub atlas_x: u32,
    /// Selected vertical destination coordinate in the grayscale atlas.
    pub atlas_y: u32,
    /// Width of the admitted glyph tile in pixels.
    pub width: u32,
    /// Height of the admitted glyph tile in pixels.
    pub height: u32,
    /// Byte offset of the tile's staged coverage output.
    pub output_offset: u32,
    /// Byte stride between packed coverage rows.
    pub output_bytes_per_row: u32,
    /// Original horizontal sampling start in outline coordinates.
    pub x_start: f32,
    /// Original vertical sampling start in outline coordinates.
    pub y_start: f32,
}
/// Original color bitmap placement in the retained color glyph atlas.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeColorGlyphRaster {
    /// Horizontal destination coordinate of the color glyph bitmap.
    pub atlas_x: u32,
    /// Vertical destination coordinate of the color glyph bitmap.
    pub atlas_y: u32,
}

/// Immutable raster work plus original source-indexed aliases. The source page
/// owns every outline, bitmap, positioned occurrence and target frame.
#[derive(Clone, Debug)]
pub struct NativeGlyphRasterPage {
    source: Arc<NativeGlyphPage>,
    segments: Option<Arc<[wire::PathSegment]>>,
    atlas_update: Option<Arc<NativeGlyphAtlasUpdate>>,
    records: Arc<[GpuGlyphRecord]>,
    uniforms: Arc<[GlyphUniforms]>,
    rasters: Arc<[NativeGlyphRaster]>,
    work_indices: Arc<[u32]>,
    color_rasters: Arc<[NativeColorGlyphRaster]>,
    instances: Arc<[GlyphInstance]>,
    source_alphas: Arc<[f32]>,
    atlas_size: u32,
    color_atlas_size: u32,
    coverage_staging_bytes: u64,
    has_binary: bool,
    has_vector: bool,
}
impl NativeGlyphRasterPage {
    /// `retained_atlas_size` is the actual engine generation's current size;
    /// a new native engine starts at 1024. No source font work occurs here.
    pub fn compile(
        source: Arc<NativeGlyphPage>,
        retained_atlas_size: u32,
        draw_opacity: f32,
    ) -> Result<Self, Error> {
        Self::compile_for_atlas(source, retained_atlas_size, draw_opacity, None)
    }
    pub(crate) fn compile_retained(
        source: Arc<NativeGlyphPage>,
        atlas: &NativeGlyphAtlasHistory,
        dpi: f32,
    ) -> Result<Self, Error> {
        Self::compile_for_atlas(source, atlas.size(), 1.0, Some((atlas, dpi)))
    }
    fn compile_for_atlas(
        source: Arc<NativeGlyphPage>,
        retained_atlas_size: u32,
        draw_opacity: f32,
        history: Option<(&NativeGlyphAtlasHistory, f32)>,
    ) -> Result<Self, Error> {
        if !matches!(retained_atlas_size, 1024 | 2048 | 4096)
            || !draw_opacity.is_finite()
            || !(0.0..=1.0).contains(&draw_opacity)
        {
            return Err(Error::InvalidInput);
        }
        let mut records = allocate(source.outlines.len())?;
        let mut uniforms: Vec<GlyphUniforms> = allocate(source.outlines.len())?;
        let mut rasters: Vec<NativeGlyphRaster> = allocate(source.outlines.len())?;
        let mut work_indices = allocate(source.outlines.len())?;
        let byte_count = source
            .segments
            .len()
            .checked_mul(wire::PathSegment::WIRE_SIZE)
            .ok_or(Error::Capacity)?;
        let mut raw = allocate(byte_count)?;
        raw.resize(byte_count, 0);
        for (segment, bytes) in source
            .segments
            .iter()
            .zip(raw.chunks_exact_mut(wire::PathSegment::WIRE_SIZE))
        {
            segment.write_into(bytes).map_err(|_| Error::InvalidInput)?;
        }
        let mut shared: HashMap<HashedInlineRaster<'_>, usize> = HashMap::new();
        shared
            .try_reserve(source.outlines.len())
            .map_err(|_| Error::Capacity)?;
        let mut restart = false;
        let (atlas_size, output, has_binary, has_vector, atlas_update) = 'pack: loop {
            records.clear();
            uniforms.clear();
            rasters.clear();
            work_indices.clear();
            shared.clear();
            let mut update = history.map(|(atlas, dpi)| atlas.candidate(dpi, restart));
            let kept_atlas = update
                .as_ref()
                .filter(|update| update.keeps_prior)
                .and_then(|_| history.map(|(atlas, _)| atlas));
            let mut atlas_size = retained_atlas_size;
            let mut shelf = update
                .as_ref()
                .map_or_else(Shelf::default, |value| value.shelf);
            let (mut has_binary, mut has_vector, mut output) = (false, false, 0u32);
            for (index, outline) in source.outlines.iter().enumerate() {
                let registered = source.registered_outline(index);
                let (start, end, selected) = if let Some(registered) = registered {
                    values::glyph_raster(outline).ok_or(Error::InvalidInput)?;
                    (0, 0, registered.owner.segments.as_slice())
                } else {
                    values::glyph_outline(outline, source.segments.len() as u64)
                        .ok_or(Error::InvalidInput)?;
                    let start =
                        usize::try_from(outline.segment_offset).map_err(|_| Error::Capacity)?;
                    let end = start
                        .checked_add(outline.segment_count as usize)
                        .ok_or(Error::Capacity)?;
                    let selected = source.segments.get(start..end).ok_or(Error::InvalidInput)?;
                    if !glyph_scan::outline(outline, selected) {
                        return Err(Error::InvalidInput);
                    }
                    (start, end, selected)
                };
                let binary = registered.is_none() && selected[0].pad0 != 0;
                if binary
                    && source.engine_flags
                        & (ENGINE_GLYPH_RASTER_SHADER_FALLBACK
                            | ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK
                            | ENGINE_GLYPH_SCALAR_CPU_FALLBACK)
                        != 0
                {
                    return Err(Error::UnsupportedExecution);
                }
                has_binary |= binary;
                has_vector |= !binary;
                let x_start = (outline.min_x * outline.raster_scale).floor() - 4.0;
                let y_start = (-outline.max_y * outline.raster_scale).floor() - 4.0;
                // The source expression is evaluated in float before assignment to double.
                let width =
                    f64::from((outline.max_x * outline.raster_scale).ceil() + 4.0 - x_start);
                let height =
                    f64::from((-outline.min_y * outline.raster_scale).ceil() + 4.0 - y_start);
                if !width.is_finite()
                    || !height.is_finite()
                    || width <= 0.0
                    || height <= 0.0
                    || width > 4092.0
                    || height > 4092.0
                {
                    return Err(Error::UnsupportedExecution);
                }
                let (width, height) = (width as u32, height as u32);
                records.push(GpuGlyphRecord {
                    start_segment: count_u32(start)?,
                    segment_count: count_u32(selected.len())?,
                    bounds: [outline.min_x, outline.min_y, outline.max_x, outline.max_y],
                    padding: [u32::from(binary), 0],
                });
                let mut inline_key = None;
                let mut registered_key = None;
                let kept = if let Some(registered) = registered {
                    let key = RegisteredRasterKey {
                        serial: registered.owner.serial,
                        scale_bits: outline.raster_scale.to_bits(),
                        phase_bits: outline.subpixel_x.to_bits(),
                    };
                    registered_key = Some(key);
                    kept_atlas.and_then(|atlas| atlas.registered_tile(key))
                } else {
                    let bits = [
                        outline.min_x,
                        outline.min_y,
                        outline.max_x,
                        outline.max_y,
                        outline.raster_scale,
                        outline.subpixel_x,
                    ]
                    .map(f32::to_bits);
                    let key = InlineRasterKey {
                        bits,
                        segments: &raw[start * wire::PathSegment::WIRE_SIZE
                            ..end * wire::PathSegment::WIRE_SIZE],
                    };
                    let hashed = HashedInlineRaster {
                        key,
                        hash: key.content_hash(),
                    };
                    if let Some(&previous) = shared.get(&hashed) {
                        rasters.push(rasters[previous]);
                        uniforms.push(uniforms[previous]);
                        continue;
                    }
                    shared.insert(hashed, index);
                    inline_key = Some(hashed);
                    kept_atlas.and_then(|atlas| atlas.inline_tile(key, hashed.hash))
                };
                let pitch = (width + 255) & !255;
                let raster = if let Some(mut raster) = kept {
                    if let Some(update) = &mut update {
                        update.metrics.kept_tiles += 1;
                    }
                    raster.output_bytes_per_row = pitch;
                    raster
                } else {
                    let Some([atlas_x, atlas_y]) = shelf.place(width, height, &mut atlas_size)
                    else {
                        if kept_atlas.is_some_and(|atlas| !atlas.is_empty()) {
                            restart = true;
                            continue 'pack;
                        }
                        return Err(Error::Capacity);
                    };
                    work_indices.push(count_u32(index)?);
                    let offset = output.checked_add(511).ok_or(Error::Capacity)? & !511;
                    let next = u64::from(offset) + u64::from(pitch) * u64::from(height);
                    output = u32::try_from(next).map_err(|_| Error::Capacity)?;
                    let raster = NativeGlyphRaster {
                        atlas_x,
                        atlas_y,
                        width,
                        height,
                        output_offset: offset,
                        output_bytes_per_row: pitch,
                        x_start,
                        y_start,
                    };
                    if let Some(update) = &mut update {
                        if let Some(key) = inline_key {
                            update.add_inline(key.key, key.hash, raster)?;
                        }
                        if let Some(key) = registered_key {
                            update.add_registered(key, raster)?;
                        }
                    }
                    raster
                };
                rasters.push(raster);
                uniforms.push(GlyphUniforms {
                    x_start: raster.x_start,
                    y_start: raster.y_start,
                    scale: outline.raster_scale,
                    glyph_index: count_u32(index)?,
                    output_offset_words: raster.output_offset / 4,
                    output_row_words: pitch / 4,
                    width: raster.width,
                    height: raster.height,
                    subpixel_x: outline.subpixel_x,
                    atlas_x: raster.atlas_x as f32,
                    atlas_y: raster.atlas_y as f32,
                    padding: 0.0,
                });
            }
            if let Some(update) = &mut update {
                update.size = atlas_size;
                update.shelf = shelf;
                update.metrics.growth_copy_bytes = update
                    .copy_extent()
                    .map_or(0, |size| u64::from(size).pow(2));
            }
            break (
                atlas_size,
                output,
                has_binary,
                has_vector,
                update.map(Arc::new),
            );
        };
        // A keyed page gathers only the original records needed for coverage,
        // including inline entries in the mixed page. Kept descriptors are
        // never used to address the GPU raster segment array.
        let raster_segments = if source.has_registered_outlines() {
            let count = work_indices.iter().try_fold(0u32, |count, &index| {
                count
                    .checked_add(records[index as usize].segment_count)
                    .ok_or(Error::Capacity)
            })?;
            let mut work = allocate(count as usize)?;
            for &index in &work_indices {
                let record = &mut records[index as usize];
                let selected = if let Some(registered) = source.registered_outline(index as usize) {
                    registered.owner.segments.as_slice()
                } else {
                    let start = record.start_segment as usize;
                    &source.segments[start..start + record.segment_count as usize]
                };
                record.start_segment = count_u32(work.len())?;
                work.extend_from_slice(selected);
            }
            Some(Arc::from(work))
        } else {
            None
        };
        let (color_rasters, color_atlas_size) = pack_color(&source.color_bitmaps)?;
        let mut instances = allocate(source.glyphs.len())?;
        let mut source_alphas = allocate(source.glyphs.len())?;
        for (index, glyph) in source.glyphs.iter().enumerate() {
            let color_index = source.color_bitmap_indices[index];
            let color = color_index != SCENE_NO_INDEX;
            let (bearing_size, texture_coordinates) = if color {
                let bitmap = source
                    .color_bitmaps
                    .get(color_index as usize)
                    .ok_or(Error::InvalidInput)?;
                let raster = color_rasters
                    .get(color_index as usize)
                    .ok_or(Error::InvalidInput)?;
                (
                    [
                        bitmap.bear_x,
                        bitmap.bear_y,
                        if bitmap.render_width > 0.0 {
                            bitmap.render_width
                        } else {
                            bitmap.width as f32
                        },
                        if bitmap.render_height > 0.0 {
                            bitmap.render_height
                        } else {
                            bitmap.height as f32
                        },
                    ],
                    [
                        raster.atlas_x as f32,
                        raster.atlas_y as f32,
                        (raster.atlas_x + bitmap.width) as f32,
                        (raster.atlas_y + bitmap.height) as f32,
                    ],
                )
            } else {
                let r = rasters
                    .get(glyph.outline_index as usize)
                    .ok_or(Error::InvalidInput)?;
                (
                    [r.x_start, r.y_start, r.width as f32, r.height as f32],
                    [
                        r.atlas_x as f32,
                        r.atlas_y as f32,
                        (r.atlas_x + r.width) as f32,
                        (r.atlas_y + r.height) as f32,
                    ],
                )
            };
            let mut instance = GlyphInstance {
                snapped_logical_position: [glyph.position.x, glyph.position.y],
                basis_x: [glyph.basis_x.x, glyph.basis_x.y],
                basis_y: [glyph.basis_y.x, glyph.basis_y.y],
                bearing_size,
                texture_coordinates,
                color: [
                    glyph.color.r,
                    glyph.color.g,
                    glyph.color.b,
                    glyph.color.a * draw_opacity,
                ],
                scale_bold_italic_flags: [
                    glyph.atlas_to_logical_scale,
                    glyph.bold_offset,
                    glyph.italic_skew,
                    if color { 8.0 } else { 0.0 },
                ],
                brush_index: -1.0,
                padding: 0.0,
            };
            let style = source.style_indices[index];
            if style != SCENE_NO_INDEX {
                let value = source
                    .styles
                    .styles()
                    .get(style as usize)
                    .ok_or(Error::InvalidInput)?;
                instance.brush_index = style as f32;
                instance.scale_bold_italic_flags[3] += 16.0 * value.coverage_transfer as f32;
            }
            let paint = source.paint_indices[index];
            if paint != SCENE_NO_INDEX {
                let value = source
                    .paints
                    .get(paint as usize)
                    .ok_or(Error::InvalidInput)?;
                let mode = source.rendering_modes[index];
                if mode > SCENE_TEXT_ALIASED {
                    return Err(Error::InvalidInput);
                }
                instance.padding = f32::from_bits(paint);
                instance.scale_bold_italic_flags[3] = if mode == SCENE_TEXT_ALIASED {
                    -1.0
                } else {
                    16.0 * value.coverage_transfer as f32
                };
            }
            instances.push(instance);
            source_alphas.push(glyph.color.a);
        }
        Ok(Self {
            source,
            segments: raster_segments,
            atlas_update,
            records: records.into(),
            uniforms: uniforms.into(),
            rasters: rasters.into(),
            work_indices: work_indices.into(),
            color_rasters: color_rasters.into(),
            instances: instances.into(),
            source_alphas: source_alphas.into(),
            atlas_size,
            color_atlas_size,
            coverage_staging_bytes: u64::from(output),
            has_binary,
            has_vector,
        })
    }
    /// Borrow the immutable original glyph page backing these raster requests.
    pub fn source(&self) -> &Arc<NativeGlyphPage> {
        &self.source
    }
    /// Borrow the packed source outline geometry selected for coverage.
    pub fn segments(&self) -> &[wire::PathSegment] {
        self.segments.as_deref().unwrap_or(&self.source.segments)
    }
    /// Borrow the original prepared GPU outline records.
    pub fn records(&self) -> &[GpuGlyphRecord] {
        &self.records
    }
    /// Borrow coverage uniforms for the actual selected glyph work.
    pub fn uniforms(&self) -> &[GlyphUniforms] {
        &self.uniforms
    }
    /// Borrow original grayscale coverage tile descriptors.
    pub fn rasters(&self) -> &[NativeGlyphRaster] {
        &self.rasters
    }
    /// Borrow the original raster indices selected for this frame's new work.
    pub fn work_indices(&self) -> &[u32] {
        &self.work_indices
    }
    /// Borrow original color bitmap atlas placements.
    pub fn color_rasters(&self) -> &[NativeColorGlyphRaster] {
        &self.color_rasters
    }
    /// Borrow exact glyph instances used by the render page.
    pub fn instances(&self) -> &[GlyphInstance] {
        &self.instances
    }
    /// Borrow retained source alpha for the selected glyph occurrences.
    pub fn source_alphas(&self) -> &[f32] {
        &self.source_alphas
    }
    /// Return the actual grayscale coverage atlas extent.
    pub fn atlas_size(&self) -> u32 {
        self.atlas_size
    }
    /// Return original retained coverage reuse and atlas growth counters.
    pub fn atlas_metrics(&self) -> NativeGlyphAtlasMetrics {
        self.atlas_update
            .as_ref()
            .map_or_else(Default::default, |update| update.metrics)
    }
    pub(crate) fn atlas_update(&self) -> Option<&NativeGlyphAtlasUpdate> {
        self.atlas_update.as_deref()
    }
    /// Return the actual color glyph atlas extent.
    pub fn color_atlas_size(&self) -> u32 {
        self.color_atlas_size
    }
    /// Return the prepared coverage staging byte requirement.
    pub fn coverage_staging_bytes(&self) -> u64 {
        self.coverage_staging_bytes
    }
    /// Test whether the page needs original binary coverage.
    pub fn has_binary_glyphs(&self) -> bool {
        self.has_binary
    }
    /// Test whether the page needs original vector glyph coverage.
    pub fn has_vector_glyphs(&self) -> bool {
        self.has_vector
    }
}
fn pack_color(
    bitmaps: &[wire::ColorGlyphBitmap],
) -> Result<(Vec<NativeColorGlyphRaster>, u32), Error> {
    let mut rasters = allocate(bitmaps.len())?;
    rasters.resize(bitmaps.len(), NativeColorGlyphRaster::default());
    if bitmaps.is_empty() {
        return Ok((rasters, 0));
    }
    let mut size = 256;
    loop {
        let (mut x, mut y, mut row) = (2u32, 2u32, 0u32);
        let mut fits = true;
        for (bitmap, raster) in bitmaps.iter().zip(&mut rasters) {
            if bitmap.width + 4 > size {
                fits = false;
                break;
            }
            if x + bitmap.width + 2 > size {
                x = 2;
                y = y.checked_add(row + 2).ok_or(Error::Capacity)?;
                row = 0;
            }
            if y + bitmap.height + 2 > size {
                fits = false;
                break;
            }
            *raster = NativeColorGlyphRaster {
                atlas_x: x,
                atlas_y: y,
            };
            x += bitmap.width + 2;
            row = row.max(bitmap.height);
        }
        if fits {
            return Ok((rasters, size));
        }
        if size >= 4096 {
            return Err(Error::Capacity);
        }
        size *= 2;
    }
}
