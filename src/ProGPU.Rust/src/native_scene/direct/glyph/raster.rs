//! Original standalone glyph raster inventory, raw scan admission and exact sharing.
use super::*;
use crate::native_scene::{
    engine_resources::glyph::{HashedInlineRaster, InlineRasterKey},
    semantic::{glyph_scan, values},
};
use std::collections::HashMap;
/// Exact original direct glyph coverage jobs and atlas placement.
#[derive(Clone, Debug)]
pub struct NativeDirectGlyphRaster {
    source: Arc<NativeDirectGlyphInput>,
    records: Arc<[GpuGlyphRecord]>,
    uniforms: Arc<[GlyphUniforms]>,
    rasters: Arc<[NativeGlyphRaster]>,
    work_indices: Arc<[u32]>,
    atlas_size: u32,
    coverage_staging_bytes: u64,
    has_binary: bool,
    has_vector: bool,
}
impl NativeDirectGlyphRaster {
    /// Compile the admitted original direct glyph source into coverage dispatches.
    pub fn compile(
        source: Arc<NativeDirectGlyphInput>,
        retained_atlas_size: u32,
        engine_flags: u32,
    ) -> Result<Self, Error> {
        source.admit()?;
        crate::native_scene::execution::validate_engine_flags(u64::from(engine_flags))?;
        if !matches!(retained_atlas_size, 1024 | 2048 | 4096) {
            return Err(Error::InvalidInput);
        }
        if !source.segments.iter().all(glyph_scan::segment) {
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
        let (mut atlas_size, mut x, mut y, mut row, mut output) =
            (retained_atlas_size, 2u32, 2u32, 0u32, 0u32);
        let (mut has_binary, mut has_vector) = (false, false);
        for (index, outline) in source.outlines.iter().enumerate() {
            values::glyph_outline(outline, source.segments.len() as u64)
                .ok_or(Error::InvalidInput)?;
            let start = usize::try_from(outline.segment_offset).map_err(|_| Error::Capacity)?;
            let end = start
                .checked_add(outline.segment_count as usize)
                .ok_or(Error::Capacity)?;
            let selected = source.segments.get(start..end).ok_or(Error::InvalidInput)?;
            if !glyph_scan::outline(outline, selected) {
                return Err(Error::InvalidInput);
            }
            let binary = selected[0].pad0 != 0;
            if binary
                && engine_flags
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
            let width = f64::from((outline.max_x * outline.raster_scale).ceil() + 4.0 - x_start);
            let height = f64::from((-outline.min_y * outline.raster_scale).ceil() + 4.0 - y_start);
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
                segments: &raw
                    [start * wire::PathSegment::WIRE_SIZE..end * wire::PathSegment::WIRE_SIZE],
            };
            let key = HashedInlineRaster {
                key,
                hash: key.content_hash(),
            };
            if let Some(&previous) = shared.get(&key) {
                rasters.push(rasters[previous]);
                uniforms.push(uniforms[previous]);
                continue;
            }
            shared.insert(key, index);
            work_indices.push(count_u32(index)?);
            while width + 4 > atlas_size && atlas_size < 4096 {
                atlas_size *= 2;
            }
            if x + width + 2 > atlas_size {
                x = 2;
                y = y.checked_add(row + 2).ok_or(Error::Capacity)?;
                row = 0;
            }
            while y + height + 2 > atlas_size && atlas_size < 4096 {
                atlas_size *= 2;
            }
            if y + height + 2 > atlas_size {
                return Err(Error::Capacity);
            }
            let pitch = (width + 255) & !255;
            output = output.checked_add(511).ok_or(Error::Capacity)? & !511;
            let next = u64::from(output) + u64::from(pitch) * u64::from(height);
            let next = u32::try_from(next).map_err(|_| Error::Capacity)?;
            rasters.push(NativeGlyphRaster {
                atlas_x: x,
                atlas_y: y,
                width,
                height,
                output_offset: output,
                output_bytes_per_row: pitch,
                x_start,
                y_start,
            });
            uniforms.push(GlyphUniforms {
                x_start,
                y_start,
                scale: outline.raster_scale,
                glyph_index: count_u32(index)?,
                output_offset_words: output / 4,
                output_row_words: pitch / 4,
                width,
                height,
                subpixel_x: outline.subpixel_x,
                atlas_x: x as f32,
                atlas_y: y as f32,
                padding: 0.0,
            });
            output = next;
            x += width + 2;
            row = row.max(height);
        }
        Ok(Self {
            source,
            records: records.into(),
            uniforms: uniforms.into(),
            rasters: rasters.into(),
            work_indices: work_indices.into(),
            atlas_size,
            coverage_staging_bytes: u64::from(output),
            has_binary,
            has_vector,
        })
    }
    /// Borrow the immutable original direct glyph request.
    pub fn source(&self) -> &Arc<NativeDirectGlyphInput> {
        &self.source
    }
    /// Borrow prepared GPU outline records.
    pub fn records(&self) -> &[GpuGlyphRecord] {
        &self.records
    }
    /// Borrow original per-raster coverage uniforms.
    pub fn uniforms(&self) -> &[GlyphUniforms] {
        &self.uniforms
    }
    /// Borrow physical atlas placement and staging for each glyph raster.
    pub fn rasters(&self) -> &[NativeGlyphRaster] {
        &self.rasters
    }
    /// Borrow original coverage positions that need new raster work.
    pub fn work_indices(&self) -> &[u32] {
        &self.work_indices
    }
    /// Return the actual glyph coverage atlas extent in pixels.
    pub fn atlas_size(&self) -> u32 {
        self.atlas_size
    }
    /// Return the original coverage staging byte count.
    pub fn coverage_staging_bytes(&self) -> u64 {
        self.coverage_staging_bytes
    }
    /// Report whether the raster page has original binary coverage jobs.
    pub fn has_binary_glyphs(&self) -> bool {
        self.has_binary
    }
    /// Report whether the raster page has original vector coverage jobs.
    pub fn has_vector_glyphs(&self) -> bool {
        self.has_vector
    }
}
