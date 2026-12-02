//! Native explicit RGB occurrence packets with independent box and FIR5 models.
use super::*;
use crate::{
    native_scene::{
        execution::{NativeCommandFrame, NativeScissor, NativeStateCursor},
        semantic::{rgb_glyph, values},
    },
    text::glyph::{GlyphUniforms, GpuGlyphRecord},
};
use bytemuck::{Pod, Zeroable};
#[cfg(feature = "gpu")]
mod gpu;
#[cfg(feature = "gpu")]
mod pipeline;
mod plan;
#[cfg(feature = "gpu")]
pub use gpu::{
    NativeRgbGlyphEngine, NativeRgbGlyphSubmission, NativeRgbMaskSource, NativeRgbTarget,
    PreparedNativeRgbGlyphPage,
};
/// Original CPU replay tile, retaining exact source geometry and physical samples.
#[derive(Clone, Copy, Debug)]
pub struct NativeRgbGlyphTile {
    /// Exact source outline record selected by this RGB tile.
    pub outline: GpuGlyphRecord,
    /// Original horizontal sampling start in outline coordinates.
    pub x_start: f32,
    /// Original vertical sampling start in outline coordinates.
    pub y_start: f32,
    /// Original physical outline scaling factor.
    pub scale: f32,
    /// Original horizontal subpixel sampling offset.
    pub subpixel_x: f32,
    /// Physical tile width in pixels.
    pub width: u32,
    /// Physical tile height in pixels.
    pub height: u32,
    /// Actual horizontal target origin in pixels.
    pub target_x: i32,
    /// Actual vertical target origin in pixels.
    pub target_y: i32,
    /// Original straight foreground color with source opacity.
    pub foreground: wire::Color,
}
/// Prepared GPU instance under the admitted original RGB coverage model.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub struct NativeRgbInstance {
    /// Actual target origin of the glyph tile in pixels.
    pub target_origin: [f32; 2],
    /// Physical extent of the glyph tile.
    pub extent: [f32; 2],
    /// Integer atlas origin of the prepared coverage tile.
    pub atlas_origin: [u32; 2],
    /// Reserved alignment words in the original GPU layout.
    pub reserved: [u32; 2],
    /// Original straight foreground components after source opacity.
    pub foreground: [f32; 4],
}
/// Ordered RGB composition cell with its exact overlapping glyph inventory.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub struct NativeRgbCell {
    /// Physical origin of the target-local composition cell.
    pub origin: [u32; 2],
    /// Physical dimensions of the target-local composition cell.
    pub extent: [u32; 2],
    /// First ordered glyph reference for this cell.
    pub first: u32,
    /// Number of ordered glyph references in this cell.
    pub count: u32,
    /// Reserved alignment words in the original GPU layout.
    pub reserved: [u32; 2],
}
/// Exact target and copied-backdrop frame for original RGB composition.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub struct NativeRgbCompositeFrame {
    /// Physical extent of the selected RGB target.
    pub extent: [f32; 2],
    /// Render origin of the selected target frame.
    pub render_origin: [f32; 2],
    /// Origin of the copied destination backdrop in physical pixels.
    pub backdrop_origin: [u32; 2],
    /// Original RGB coverage transfer selector and reserved word packed for the shader.
    pub coverage_transfer: [u32; 2],
}
/// Original RGB coverage preparation and actual composition work.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeRgbGlyphMetrics {
    /// Bytes uploaded for render geometry and ordered RGB instances.
    pub vertex_upload_bytes: u64,
    /// Bytes uploaded for original RGB raster and composition uniforms.
    pub uniform_upload_bytes: u64,
    /// Texture storage bytes charged to RGB coverage and its backdrop.
    pub texture_bytes: u64,
    /// Bytes of staged original RGB glyph coverage.
    pub coverage_staging_bytes: u64,
    /// Number of original RGB composition draws.
    pub draw_calls: u32,
    /// Number of RGB coverage compute passes.
    pub compute_passes: u32,
    /// Number of RGB coverage raster passes.
    pub raster_passes: u32,
    /// Bytes copied from the exact selected destination before RGB composition.
    pub destination_copy_bytes: u64,
}
/// Exact typed RGB draw and its admitted target, coverage and source glyph inventory.
#[derive(Clone, Debug)]
pub struct NativeRgbGlyphPage {
    frame: NativeCommandFrame,
    policy: wire::RgbGlyphDraw,
    scissor: NativeScissor,
    actual_target_size: [u32; 2],
    tiles: Arc<[NativeRgbGlyphTile]>,
    segments: Arc<[wire::PathSegment]>,
    records: Arc<[GpuGlyphRecord]>,
    uniforms: Arc<[GlyphUniforms]>,
    instances: Arc<[NativeRgbInstance]>,
    cells: Arc<[NativeRgbCell]>,
    references: Arc<[u32]>,
    composite: NativeRgbCompositeFrame,
    atlas_size: [u32; 2],
    backdrop_size: [u32; 2],
    cell_count: u32,
    coverage_bytes: u64,
    engine_flags: u32,
    source_vertex_bytes: u64,
}
impl NativeRgbGlyphPage {
    pub(crate) fn preflight_translation(
        frame: &NativeCommandFrame,
        draw: &wire::RgbGlyphDraw,
    ) -> Result<[i32; 2], Error> {
        translation(frame, draw)
    }
    /// Uses the ordered cursor's original materialized-target opacity proof.
    /// `scissor` is the exact resolved target-local source clip, optionally
    /// intersected with actual root damage by the owning native executor.
    pub fn compile(
        frame: NativeCommandFrame,
        scissor: NativeScissor,
        max_buffer_size: u64,
        engine_flags: u32,
    ) -> Result<Self, Error> {
        let actual_target_size = [frame.target.width, frame.target.height];
        Self::compile_for_target(
            frame,
            scissor,
            actual_target_size,
            max_buffer_size,
            engine_flags,
        )
    }
    /// Captures the actual pooled attachment size independently of the original
    /// logical source extent. Translation and clipping retain `frame` unchanged.
    pub fn compile_for_target(
        frame: NativeCommandFrame,
        scissor: NativeScissor,
        actual_target_size: [u32; 2],
        max_buffer_size: u64,
        engine_flags: u32,
    ) -> Result<Self, Error> {
        if actual_target_size[0] < frame.target.width || actual_target_size[1] < frame.target.height
        {
            return Err(Error::ResourceDomain);
        }
        let command = frame.command();
        if command.record.kind != SCENE_COMMAND_DRAW_RGB_GLYPH_RUN {
            return Err(Error::InvalidInput);
        }
        let policy = wire::RgbGlyphDraw::read(command.payload)
            .filter(rgb_glyph::descriptor)
            .ok_or(Error::InvalidInput)?;
        let cursor = NativeStateCursor::new(frame.scene.clone(), frame.source_state_dpi());
        if cursor.has_per_point_guidelines(&frame.state)?
            || actual_target_size.into_iter().any(|v| v > 4096)
            || engine_flags
                & (ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK | ENGINE_GLYPH_SCALAR_CPU_FALLBACK)
                != 0
        {
            return Err(Error::UnsupportedExecution);
        }
        let offset = translation(&frame, &policy)?;
        mask_kind(&frame)?;
        let resource = frame
            .scene
            .envelope()
            .resource(command.record.resource_index)
            .ok_or(Error::InvalidInput)?;
        if resource.record.kind != SCENE_RESOURCE_GLYPH_RUN
            || resource.record.flags & (SCENE_COLOR_GLYPH_BITMAPS | SCENE_GLYPH_OUTLINE_KEYS) != 0
            || resource.payload.is_empty()
            || resource.payload.len() % 40 != 0
            || resource.auxiliary.is_empty()
            || resource.auxiliary.len() % 48 != 0
            || resource.payload.len() / 40 > 65536
            || resource.auxiliary.len() / 48 > 1048576
            || command.payload.len() != 40 + policy.glyph_count as usize * 56
        {
            return Err(Error::InvalidInput);
        }
        let mut segments = allocate(resource.auxiliary.len() / 48)?;
        for bytes in resource.auxiliary.chunks_exact(48) {
            let segment = wire::PathSegment::read(bytes)
                .filter(|s| values::segment(s, false))
                .ok_or(Error::InvalidInput)?;
            segments.push(segment);
        }
        let mut covered = 0u64;
        for bytes in resource.payload.chunks_exact(40) {
            let outline = wire::GlyphOutline::read(bytes).ok_or(Error::InvalidInput)?;
            if outline.segment_offset > covered
                || values::glyph_outline(&outline, segments.len() as u64).is_none()
            {
                return Err(Error::InvalidInput);
            }
            covered = covered.max(outline.segment_offset + outline.segment_count);
        }
        if covered != segments.len() as u64 {
            return Err(Error::InvalidInput);
        }
        let mut tiles = allocate(policy.glyph_count as usize)?;
        let mut pixels = 0u64;
        for bytes in command.payload[40..].chunks_exact(56) {
            let tile = wire::RgbGlyphTile::read(bytes).ok_or(Error::InvalidInput)?;
            if !rgb_glyph::tile(&tile, (resource.payload.len() / 40) as u32) {
                return Err(Error::InvalidInput);
            }
            pixels += u64::from(tile.width) * u64::from(tile.height);
            if pixels > 4096 * 4096 {
                return Err(Error::InvalidInput);
            }
            let outline =
                wire::GlyphOutline::read(&resource.payload[tile.outline_index as usize * 40..])
                    .ok_or(Error::InvalidInput)?;
            let target = [
                i64::from(tile.target_x) + i64::from(offset[0]),
                i64::from(tile.target_y) + i64::from(offset[1]),
            ];
            if target.into_iter().any(|n| !(-4096..=4096).contains(&n)) {
                return Err(Error::UnsupportedExecution);
            }
            let mut color = tile.foreground;
            color.a *= frame.source_state.opacity;
            tiles.push(NativeRgbGlyphTile {
                outline: GpuGlyphRecord {
                    start_segment: outline.segment_offset as u32,
                    segment_count: outline.segment_count as u32,
                    bounds: [outline.min_x, outline.min_y, outline.max_x, outline.max_y],
                    padding: [0; 2],
                },
                x_start: tile.x_start,
                y_start: tile.y_start,
                scale: tile.scale,
                subpixel_x: tile.subpixel_x,
                width: tile.width,
                height: tile.height,
                target_x: target[0] as i32,
                target_y: target[1] as i32,
                foreground: color,
            });
        }
        let source_vertex_bytes =
            resource.auxiliary.len() as u64 + u64::from(policy.glyph_count) * (80 + 32 + 256 + 48);
        plan::compile(
            frame,
            policy,
            scissor,
            actual_target_size,
            plan::Source {
                tiles,
                segments,
                vertex_bytes: source_vertex_bytes,
            },
            max_buffer_size,
            engine_flags,
        )
    }
    /// Borrow the original ordered source command frame.
    pub fn frame(&self) -> &NativeCommandFrame {
        &self.frame
    }
    /// Return the explicitly selected original RGB draw policy.
    pub fn policy(&self) -> wire::RgbGlyphDraw {
        self.policy
    }
    /// Return the exact target-local scissor for RGB composition.
    pub fn scissor(&self) -> NativeScissor {
        self.scissor
    }
    /// Return actual materialized target dimensions in pixels.
    pub fn actual_target_size(&self) -> [u32; 2] {
        self.actual_target_size
    }
    /// Report whether this admitted packet touches the selected target.
    pub fn drawable(&self) -> bool {
        self.scissor.drawable && self.scissor.width != 0 && self.scissor.height != 0
    }
    /// Return the original per-draw mask resource index, when supplied.
    pub fn mask_resource_index(&self) -> Option<u32> {
        (self.frame.source_state.flags & SCENE_STATE_MASK != 0)
            .then_some(self.frame.source_state.mask_resource_index)
    }
    /// Borrow original source glyph coverage tiles.
    pub fn tiles(&self) -> &[NativeRgbGlyphTile] {
        &self.tiles
    }
    /// Borrow exact source outline segment records.
    pub fn segments(&self) -> &[wire::PathSegment] {
        &self.segments
    }
    /// Borrow the packed GPU glyph outline descriptors.
    pub fn records(&self) -> &[GpuGlyphRecord] {
        &self.records
    }
    /// Borrow the original GPU coverage sampling uniforms.
    pub fn uniforms(&self) -> &[GlyphUniforms] {
        &self.uniforms
    }
    /// Borrow prepared RGB glyph instances in source order.
    pub fn instances(&self) -> &[NativeRgbInstance] {
        &self.instances
    }
    /// Borrow ordered composition cells.
    pub fn cells(&self) -> &[NativeRgbCell] {
        &self.cells
    }
    /// Borrow original glyph occurrence indices addressed by the cells.
    pub fn references(&self) -> &[u32] {
        &self.references
    }
    /// Return the exact GPU parameter record for destination-dependent composition.
    pub fn composite_frame(&self) -> NativeRgbCompositeFrame {
        self.composite
    }
    /// Count prepared original RGB composition cells.
    pub fn cell_count(&self) -> u32 {
        self.cell_count
    }
    /// Return actual RGB coverage atlas dimensions in pixels.
    pub fn atlas_size(&self) -> [u32; 2] {
        self.atlas_size
    }
    /// Return the cropped destination backdrop dimensions in pixels.
    pub fn backdrop_size(&self) -> [u32; 2] {
        self.backdrop_size
    }
    /// Return bytes required by the original RGB coverage staging.
    pub fn coverage_bytes(&self) -> u64 {
        self.coverage_bytes
    }
    /// Return bytes in the original RGB source vertex and instance buffers.
    pub fn source_vertex_bytes(&self) -> u64 {
        self.source_vertex_bytes
    }
    /// Original scene compilation budget, independent of the later destination
    /// snapshot and whether the occurrence clips out at replay.
    pub fn source_texture_bytes(&self) -> u64 {
        u64::from(self.atlas_size[0]) * u64::from(self.atlas_size[1]) * 4
    }
    /// Return original engine capabilities used during RGB page admission.
    pub fn engine_flags(&self) -> u32 {
        self.engine_flags
    }
    /// Return RGB coverage preparation and composition counters.
    pub fn metrics(&self) -> NativeRgbGlyphMetrics {
        if !self.drawable() {
            return Default::default();
        }
        let fragment = self.engine_flags & ENGINE_GLYPH_RASTER_SHADER_FALLBACK != 0;
        NativeRgbGlyphMetrics {
            vertex_upload_bytes: self.records.len() as u64 * 32
                + self.segments.len() as u64 * 48
                + self.instances.len() as u64 * 48
                + self.cells.len() as u64 * 32
                + self.references.len() as u64 * 4,
            uniform_upload_bytes: self.uniforms.len() as u64 * 256 + 16 + 32,
            texture_bytes: u64::from(self.atlas_size[0]) * u64::from(self.atlas_size[1]) * 4
                + u64::from(self.backdrop_size[0]) * u64::from(self.backdrop_size[1]) * 4,
            coverage_staging_bytes: if fragment { 0 } else { self.coverage_bytes },
            draw_calls: 3 + if fragment { self.tiles.len() as u32 } else { 0 },
            compute_passes: u32::from(!fragment),
            raster_passes: 1 + u32::from(fragment),
            destination_copy_bytes: u64::from(self.backdrop_size[0])
                * u64::from(self.backdrop_size[1])
                * 4,
        }
    }
}
fn mask_kind(frame: &NativeCommandFrame) -> Result<Option<u32>, Error> {
    if frame.source_state.flags & SCENE_STATE_MASK == 0 {
        return Ok(None);
    }
    let resource = frame
        .scene
        .envelope()
        .resource(frame.source_state.mask_resource_index)
        .ok_or(Error::InvalidInput)?;
    let kind = resource
        .payload
        .get(4..8)
        .and_then(|bytes| <[u8; 4]>::try_from(bytes).ok())
        .map(u32::from_le_bytes)
        .ok_or(Error::InvalidInput)?;
    if !matches!(
        kind,
        SCENE_LAYER_MASK_ROUNDED_RECTANGLE
            | SCENE_LAYER_MASK_COVERAGE_BITMAP
            | SCENE_LAYER_MASK_ANALYTIC_CHAIN
            | SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN
            | SCENE_LAYER_MASK_BRUSH
            | SCENE_LAYER_MASK_GEOMETRY
            | SCENE_LAYER_MASK_PICTURE
            | SCENE_LAYER_MASK_COMPOSITE
    ) {
        return Err(Error::UnsupportedExecution);
    }
    Ok(Some(kind))
}
fn translation(frame: &NativeCommandFrame, draw: &wire::RgbGlyphDraw) -> Result<[i32; 2], Error> {
    let t = frame.source_state.transform;
    let p = frame.presentation;
    if !frame.ignores_alpha
        || t.m11 != 1.0
        || t.m12 != 0.0
        || t.m21 != 0.0
        || t.m22 != 1.0
        || draw.dpi_scale != p.dpi_scale_x
        || draw.dpi_scale != p.dpi_scale_y
    {
        return Err(Error::UnsupportedExecution);
    }
    let x = f64::from(t.m31 * draw.dpi_scale) + f64::from(p.viewport_x) - f64::from(frame.target.x);
    let y = f64::from(t.m32 * draw.dpi_scale) + f64::from(p.viewport_y) - f64::from(frame.target.y);
    if [x, y]
        .into_iter()
        .any(|v| !v.is_finite() || v != v.floor() || !(-8192.0..=8192.0).contains(&v))
    {
        return Err(Error::UnsupportedExecution);
    }
    Ok([x as i32, y as i32])
}
