//! Native immutable glyph pages, retaining original resources and draw ordering.
use super::*;
use crate::native_scene::{
    engine_materials::{NativeBrushPage, NativeTextStylePage, native_glyph_payload},
    execution::{self, NativeCommandFrame},
    registered_glyphs::{ResolvedGlyphKeys, ResolvedOutline},
    semantic::{glyph_scan, text, values},
};
mod atlas;
mod compile;
mod cpu;
pub(crate) mod plan;
pub use atlas::NativeGlyphAtlasMetrics;
pub(crate) use atlas::{HashedInlineRaster, InlineRasterKey, NativeGlyphAtlasHistory};
pub use cpu::{
    NativeGlyphCoverage, NativeGlyphCpuCoverage, NativeGlyphCpuImplementation,
    NativeGlyphCpuMetrics, NativeGlyphCpuPolicy, NativeGlyphCpuUpload,
};
pub use plan::NativeGlyphRasterPlan;
#[cfg(feature = "gpu")]
mod gpu;
mod raster;
#[cfg(feature = "gpu")]
pub use gpu::{NativeGlyphPageEngine, PreparedNativeGlyph, PreparedNativeGlyphPage};
#[cfg(feature = "gpu")]
mod paint;
#[cfg(feature = "gpu")]
pub use paint::{NativeGlyphPaintBindings, NativeGlyphPaintTextureBinding};
pub use raster::{NativeColorGlyphRaster, NativeGlyphRaster, NativeGlyphRasterPage};

/// Original source glyph inventory and prepared page byte counts.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeGlyphPageMetrics {
    /// Number of source glyph draw commands.
    pub draw_count: u64,
    /// Number of positioned glyph instances.
    pub glyph_count: u64,
    /// Number of original outline descriptors read from draw sources.
    pub source_outline_count: u64,
    /// Number of original path segments selected by glyph sources.
    pub source_segment_count: u64,
    /// Number of distinct outlines retained after source sharing.
    pub shared_outline_count: u64,
    /// Number of retained path segments referenced by distinct outlines.
    pub shared_segment_count: u64,
    /// Native glyph coverage staging bytes.
    pub coverage_bytes: u64,
    /// Packed positioned glyph instance bytes.
    pub instance_bytes: u64,
    /// Number of color bitmap glyph sources.
    pub color_bitmap_count: u64,
    /// Bytes of original color bitmap pixels.
    pub color_pixel_bytes: u64,
    /// Bytes of original retained per-draw glyph paints.
    pub paint_bytes: u64,
}
/// Exact glyph draw range selected by an original command.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NativeGlyphDrawRange {
    /// Zero-based stream index of the original glyph run.
    pub command_index: u32,
    /// First instance, instance count and original paint selection.
    pub draw: crate::native_scene::draw::NativeGlyphDraw,
}
/// Original external glyph paint resource identity.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NativeGlyphPaintResource {
    /// Stable source resource identity of the paint texture.
    pub resource_id: u64,
    /// Exact source generation of the paint texture.
    pub generation: u64,
}
/// Immutable original glyph outline, positioning, paint and color page.
#[derive(Clone, Debug)]
pub struct NativeGlyphPage {
    scene: Arc<NativeScene>,
    frames: Arc<[NativeCommandFrame]>,
    styles: NativeTextStylePage,
    materials: NativeBrushPage,
    outlines: Arc<[wire::GlyphOutline]>,
    glyph_keys: Option<Arc<ResolvedGlyphKeys>>,
    segments: Arc<[wire::PathSegment]>,
    glyphs: Arc<[wire::PositionedGlyph]>,
    style_indices: Arc<[u32]>,
    paint_indices: Arc<[u32]>,
    rendering_modes: Arc<[u32]>,
    paints: Arc<[wire::GlyphPaint]>,
    paint_resources: Arc<[NativeGlyphPaintResource]>,
    external_images: Arc<[NativeExternalImageInfo]>,
    color_bitmaps: Arc<[wire::ColorGlyphBitmap]>,
    color_pixels: Arc<[u8]>,
    color_bitmap_indices: Arc<[u32]>,
    draws: Arc<[NativeGlyphDrawRange]>,
    metrics: NativeGlyphPageMetrics,
    engine_flags: u32,
}
impl NativeGlyphPage {
    /// Borrow the native scene generation behind this glyph page.
    pub fn scene(&self) -> &Arc<NativeScene> {
        &self.scene
    }
    /// Borrow the original ordered glyph command frames.
    pub fn frames(&self) -> &[NativeCommandFrame] {
        &self.frames
    }
    /// Borrow the exact admitted outline descriptors.
    pub fn outlines(&self) -> &[wire::GlyphOutline] {
        &self.outlines
    }
    pub(crate) fn registered_outline(&self, index: usize) -> Option<&ResolvedOutline> {
        self.glyph_keys.as_ref()?.outlines.get(index)
    }
    pub(crate) fn has_registered_outlines(&self) -> bool {
        self.glyph_keys.is_some()
    }
    /// Borrow original interpreted glyph path segments.
    pub fn segments(&self) -> &[wire::PathSegment] {
        &self.segments
    }
    /// Borrow the original positioned glyph instance inputs.
    pub fn glyphs(&self) -> &[wire::PositionedGlyph] {
        &self.glyphs
    }
    /// Borrow the selected packed style index of each glyph occurrence.
    pub fn style_indices(&self) -> &[u32] {
        &self.style_indices
    }
    /// Borrow the original paint index selection of each glyph occurrence.
    pub fn paint_indices(&self) -> &[u32] {
        &self.paint_indices
    }
    /// Borrow the admitted original rendering mode of each glyph occurrence.
    pub fn rendering_modes(&self) -> &[u32] {
        &self.rendering_modes
    }
    /// Borrow the original per-draw glyph paint bindings.
    pub fn paints(&self) -> &[wire::GlyphPaint] {
        &self.paints
    }
    /// Borrow original resource identities selected by glyph paints.
    pub fn paint_resources(&self) -> &[NativeGlyphPaintResource] {
        &self.paint_resources
    }
    /// Borrow the external image declarations required by textured glyph paints.
    pub fn external_images(&self) -> &[NativeExternalImageInfo] {
        &self.external_images
    }
    /// Borrow original color glyph bitmap descriptors.
    pub fn color_bitmaps(&self) -> &[wire::ColorGlyphBitmap] {
        &self.color_bitmaps
    }
    /// Borrow exact source color bitmap bytes.
    pub fn color_pixels(&self) -> &[u8] {
        &self.color_pixels
    }
    /// Borrow the original color glyph bitmap index of each occurrence.
    pub fn color_bitmap_indices(&self) -> &[u32] {
        &self.color_bitmap_indices
    }
    /// Borrow the glyph draw ranges in original source order.
    pub fn draws(&self) -> &[NativeGlyphDrawRange] {
        &self.draws
    }
    /// Borrow the admitted text style inventory used by the glyphs.
    pub fn text_styles(&self) -> &NativeTextStylePage {
        &self.styles
    }
    /// Borrow the admitted brush and gradient inventory used by the glyphs.
    pub fn materials(&self) -> &NativeBrushPage {
        &self.materials
    }
    /// Return source inventory and preparation byte counts.
    pub fn metrics(&self) -> NativeGlyphPageMetrics {
        self.metrics
    }
    /// Return the original engine capability and execution flags.
    pub fn engine_flags(&self) -> u32 {
        self.engine_flags
    }
}
fn push<T>(v: &mut Vec<T>, value: T) -> Result<(), Error> {
    v.try_reserve(1).map_err(|_| Error::Capacity)?;
    v.push(value);
    Ok(())
}
fn extend<T: Copy>(v: &mut Vec<T>, values: &[T]) -> Result<(), Error> {
    v.try_reserve(values.len()).map_err(|_| Error::Capacity)?;
    v.extend_from_slice(values);
    Ok(())
}
fn read<T: WireRecord>(bytes: &[u8], index: usize) -> Result<T, Error> {
    index
        .checked_mul(T::WIRE_SIZE)
        .and_then(|i| bytes.get(i..))
        .and_then(T::read)
        .ok_or(Error::InvalidInput)
}
fn read_all<T: WireRecord>(bytes: &[u8]) -> Result<Vec<T>, Error> {
    if !bytes.len().is_multiple_of(T::WIRE_SIZE) {
        return Err(Error::InvalidInput);
    }
    let mut result = allocate(bytes.len() / T::WIRE_SIZE)?;
    for b in bytes.chunks_exact(T::WIRE_SIZE) {
        result.push(T::read(b).ok_or(Error::InvalidInput)?);
    }
    Ok(result)
}
fn count_u32(n: usize) -> Result<u32, Error> {
    u32::try_from(n).map_err(|_| Error::Capacity)
}
fn add(total: &mut u64, value: u64) -> Result<(), Error> {
    *total = total.checked_add(value).ok_or(Error::Capacity)?;
    Ok(())
}
