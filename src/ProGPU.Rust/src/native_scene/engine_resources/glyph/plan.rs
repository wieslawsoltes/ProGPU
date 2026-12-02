//! Original raw glyph raster inventory shared by actual retained and direct owners.
use super::*;
use crate::text::{
    glyph::{GlyphUniforms, GpuGlyphRecord},
    paint::GlyphInstance,
};

pub(crate) mod private {
    pub trait Sealed {}
}

/// Immutable, admitted source data. The producer owns its original records;
/// direct frames do not acquire an invented Scene, shaping run or paint table.
pub trait NativeGlyphRasterPlan: private::Sealed + std::fmt::Debug + Send + Sync {
    fn engine_flags(&self) -> u32;
    fn segments(&self) -> &[wire::PathSegment];
    fn records(&self) -> &[GpuGlyphRecord];
    fn uniforms(&self) -> &[GlyphUniforms];
    fn rasters(&self) -> &[NativeGlyphRaster];
    fn work_indices(&self) -> &[u32];
    fn instances(&self) -> &[GlyphInstance];
    fn paints(&self) -> &[wire::GlyphPaint];
    fn color_bitmaps(&self) -> &[wire::ColorGlyphBitmap];
    fn color_pixels(&self) -> &[u8];
    fn color_rasters(&self) -> &[NativeColorGlyphRaster];
    fn atlas_size(&self) -> u32;
    fn color_atlas_size(&self) -> u32;
    fn coverage_staging_bytes(&self) -> u64;
    fn has_binary_glyphs(&self) -> bool;
    fn has_vector_glyphs(&self) -> bool;
}

impl private::Sealed for NativeGlyphRasterPage {}
impl NativeGlyphRasterPlan for NativeGlyphRasterPage {
    fn engine_flags(&self) -> u32 {
        self.source().engine_flags()
    }
    fn segments(&self) -> &[wire::PathSegment] {
        self.source().segments()
    }
    fn records(&self) -> &[GpuGlyphRecord] {
        self.records()
    }
    fn uniforms(&self) -> &[GlyphUniforms] {
        self.uniforms()
    }
    fn rasters(&self) -> &[NativeGlyphRaster] {
        self.rasters()
    }
    fn work_indices(&self) -> &[u32] {
        self.work_indices()
    }
    fn instances(&self) -> &[GlyphInstance] {
        self.instances()
    }
    fn paints(&self) -> &[wire::GlyphPaint] {
        self.source().paints()
    }
    fn color_bitmaps(&self) -> &[wire::ColorGlyphBitmap] {
        self.source().color_bitmaps()
    }
    fn color_pixels(&self) -> &[u8] {
        self.source().color_pixels()
    }
    fn color_rasters(&self) -> &[NativeColorGlyphRaster] {
        self.color_rasters()
    }
    fn atlas_size(&self) -> u32 {
        self.atlas_size()
    }
    fn color_atlas_size(&self) -> u32 {
        self.color_atlas_size()
    }
    fn coverage_staging_bytes(&self) -> u64 {
        self.coverage_staging_bytes()
    }
    fn has_binary_glyphs(&self) -> bool {
        self.has_binary_glyphs()
    }
    fn has_vector_glyphs(&self) -> bool {
        self.has_vector_glyphs()
    }
}
