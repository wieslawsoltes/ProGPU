//! Direct positioned glyph input: actual raw outlines/positions, without a
//! fabricated shaping run, font owner, semantic paint or retained Scene.
use super::*;
use crate::native_scene::engine_resources::NativeGlyphRaster;
use crate::native_scene::identity::{
    CONTENT_HASH_SEED, append_content_hash64, append_content_u32s,
};
use crate::text::{
    glyph::{GlyphUniforms, GpuGlyphRecord},
    paint::GlyphInstance,
};
mod raster;
pub use raster::NativeDirectGlyphRaster;
/// CPU glyph coverage prepared for the original direct draw inventory.
pub type NativeDirectGlyphCpuCoverage =
    crate::native_scene::engine_resources::glyph::NativeGlyphCoverage<NativeDirectGlyphPacket>;
/// GPU glyph coverage and draw bindings for the original direct raster page.
#[cfg(feature = "gpu")]
pub type PreparedNativeDirectGlyph =
    crate::native_scene::engine_resources::glyph::PreparedNativeGlyph<NativeDirectGlyphPacket>;

/// Original direct glyph descriptor prefix supplied by the caller.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum NativeDirectGlyphPrefix {
    /// Original glyphs and outlines without the additive draw state.
    Initial,
    /// Complete glyph descriptor with the optional original draw state.
    #[default]
    DrawState,
}
/// Owned direct glyph outlines, placement and actual frame metadata.
#[derive(Clone, Debug)]
pub struct NativeDirectGlyphInput {
    /// Actual receiving frame dimensions, DPI and clear color.
    pub frame: NativeDirectFrame,
    /// Original typed source outline records.
    pub outlines: Arc<[wire::GlyphOutline]>,
    /// Original path segments addressed by those outlines.
    pub segments: Arc<[wire::PathSegment]>,
    /// Original positioned glyph occurrences.
    pub glyphs: Arc<[wire::PositionedGlyph]>,
    /// Original direct glyph execution flags.
    pub flags: u32,
    /// Source revision of the selected glyph content.
    pub content_revision: u32,
    /// Original descriptor prefix proving the available fields.
    pub prefix: NativeDirectGlyphPrefix,
}
impl NativeDirectGlyphInput {
    /// Original descriptor/count-only stage, before an enclosing group-cache
    /// hit can skip payload compilation and direct content rendering.
    pub fn admit(&self) -> Result<(), Error> {
        self.frame.validate()?;
        if self.flags
            & !(GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH | GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD)
            != 0
            || (self.flags & GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD != 0)
                != (self.content_revision != 0)
            || self.outlines.len() > 1 << 20
            || self.segments.len() > 1 << 24
            || self.glyphs.len() > 1 << 24
        {
            return Err(Error::InvalidInput);
        }
        Ok(())
    }
    /// Report whether the supplied prefix includes the original draw state.
    pub fn has_draw_state(&self) -> bool {
        self.prefix == NativeDirectGlyphPrefix::DrawState
    }
}
/// Prepared direct glyph source, raster inventory and selected cache identity.
#[derive(Clone, Debug)]
pub struct NativeDirectGlyphPacket {
    request: Arc<NativeDirectGlyphInput>,
    raster: Arc<NativeDirectGlyphRaster>,
    instances: Arc<[GlyphInstance]>,
    source_alphas: Arc<[f32]>,
    opacity: f32,
    engine_flags: u32,
    payload_hash: u64,
    compiled_payload_hit: bool,
    raster_payload_hit: bool,
    opacity_changed: bool,
    cached_atlas_generation: Option<u32>,
}
impl NativeDirectGlyphPacket {
    /// Return the actual direct draw frame.
    pub fn frame(&self) -> NativeDirectFrame {
        self.request.frame
    }
    /// Borrow the original current direct source request.
    pub fn request(&self) -> &Arc<NativeDirectGlyphInput> {
        &self.request
    }
    /// Borrow the selected CPU glyph coverage preparation.
    pub fn raster(&self) -> &Arc<NativeDirectGlyphRaster> {
        &self.raster
    }
    /// Borrow the exact source generation owning retained glyph geometry.
    pub fn geometry_source(&self) -> &Arc<NativeDirectGlyphInput> {
        self.raster.source()
    }
    /// Borrow original prepared glyph instance records.
    pub fn instances(&self) -> &[GlyphInstance] {
        &self.instances
    }
    /// Borrow the original alpha of each positioned source glyph.
    pub fn source_alphas(&self) -> &[f32] {
        &self.source_alphas
    }
    /// Return the selected original draw opacity.
    pub fn opacity(&self) -> f32 {
        self.opacity
    }
    /// Return the original engine capability and execution flags.
    pub fn engine_flags(&self) -> u32 {
        self.engine_flags
    }
    /// Report exact reuse of the compiled direct glyph payload.
    pub fn compiled_payload_hit(&self) -> bool {
        self.compiled_payload_hit
    }
    /// Report exact reuse of the direct glyph raster payload.
    pub fn raster_payload_hit(&self) -> bool {
        self.raster_payload_hit
    }
    /// Report whether the actual next submission must regenerate glyph coverage.
    pub fn rebuild_rasters(&self) -> bool {
        !self.compiled_payload_hit && !self.raster_payload_hit
    }
    /// Report whether a reused payload needs a new application of draw opacity.
    pub fn opacity_changed(&self) -> bool {
        self.opacity_changed
    }
    /// Return the exact admitted submitted atlas generation, when reusable.
    pub fn cached_atlas_generation(&self) -> Option<u32> {
        self.cached_atlas_generation
    }
    /// Return the original payload hash before projected draw state.
    pub fn raw_payload_hash(&self) -> u64 {
        self.payload_hash
    }
    /// Return the admitted glyph payload identity selected by the actual frame.
    pub fn payload_hash(&self) -> u64 {
        if self.request.flags & GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH == 0 {
            0
        } else if self.request.flags & GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD != 0 {
            self.payload_hash
        } else {
            append_content_u32s(CONTENT_HASH_SEED, bytemuck::cast_slice(&self.instances))
        }
    }
}
/// Original direct glyph compiled and submitted raster cache.
#[derive(Default)]
pub struct NativeDirectGlyphCache {
    retained: Option<(Arc<NativeDirectGlyphPacket>, u32)>,
    compiled_valid: bool,
    raster_valid: bool,
}
impl NativeDirectGlyphCache {
    /// Retire cache eligibility for the current direct glyph payload.
    pub fn invalidate(&mut self) {
        self.retained = None;
        self.compiled_valid = false;
        self.raster_valid = false;
    }
    /// Prepare direct glyph geometry and select matching retained coverage.
    pub fn prepare(
        &mut self,
        input: Arc<NativeDirectGlyphInput>,
        opacity: f32,
        retained_atlas_size: u32,
        actual_atlas_generation: u32,
        engine_flags: u32,
    ) -> Result<Arc<NativeDirectGlyphPacket>, Error> {
        input.admit()?;
        crate::native_scene::execution::validate_engine_flags(u64::from(engine_flags))?;
        if !opacity.is_finite() || !(0.0..=1.0).contains(&opacity) {
            return Err(Error::InvalidInput);
        }
        let retained = self.retained.clone();
        let previous = retained.as_ref().filter(|(old, generation)| {
            input.flags & GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD != 0
                && self.raster_valid
                && *generation == actual_atlas_generation
                && old.engine_flags == engine_flags
        });
        let compiled_payload_hit = self.compiled_valid
            && previous.is_some_and(|(old, _)| {
                old.request.content_revision == input.content_revision
                    && old.request.frame.dpi_scale == input.frame.dpi_scale
            });
        let raster_payload_hit = if let Some((old, _)) = previous {
            let source = old.raster.source();
            source.frame.dpi_scale == input.frame.dpi_scale
                && source.outlines.len() == input.outlines.len()
                && source.segments.len() == input.segments.len()
                && old.raster.rasters().len() == input.outlines.len()
                && (compiled_payload_hit
                    || records_equal(&source.outlines, &input.outlines)?
                        && records_equal(&source.segments, &input.segments)?)
        } else {
            false
        };
        if !compiled_payload_hit {
            self.compiled_valid = false;
        }
        if !compiled_payload_hit && !raster_payload_hit {
            self.raster_valid = false;
        }
        let raster = if compiled_payload_hit || raster_payload_hit {
            previous.ok_or(Error::ResourceDomain)?.0.raster.clone()
        } else {
            Arc::new(NativeDirectGlyphRaster::compile(
                input.clone(),
                retained_atlas_size,
                engine_flags,
            )?)
        };
        let opacity_changed =
            compiled_payload_hit && previous.is_some_and(|(old, _)| old.opacity != opacity);
        let CompiledInstances {
            instances,
            source_alphas,
        } = if compiled_payload_hit {
            let old = &previous.ok_or(Error::ResourceDomain)?.0;
            if opacity_changed {
                let mut instances = allocate(old.instances.len())?;
                instances.extend_from_slice(&old.instances);
                for (instance, alpha) in instances.iter_mut().zip(old.source_alphas.iter()) {
                    instance.color[3] = *alpha * opacity;
                }
                CompiledInstances {
                    instances: instances.into(),
                    source_alphas: old.source_alphas.clone(),
                }
            } else {
                CompiledInstances {
                    instances: old.instances.clone(),
                    source_alphas: old.source_alphas.clone(),
                }
            }
        } else {
            compile_instances(&input, &raster, opacity)?
        };
        let payload_hash = if compiled_payload_hit && !opacity_changed {
            previous.ok_or(Error::ResourceDomain)?.0.payload_hash
        } else {
            let mut hash = append_content_u32s(CONTENT_HASH_SEED, bytemuck::cast_slice(&instances));
            hash = hash_records(hash, &input.outlines)?;
            hash_records(hash, &input.segments)?
        };
        Ok(Arc::new(NativeDirectGlyphPacket {
            request: input,
            raster,
            instances,
            source_alphas,
            opacity,
            engine_flags,
            payload_hash,
            compiled_payload_hit,
            raster_payload_hit,
            opacity_changed,
            cached_atlas_generation: previous.map(|(_, generation)| *generation),
        }))
    }
    /// Publish the actual submitted direct glyph atlas generation.
    pub fn commit_submitted(
        &mut self,
        packet: Arc<NativeDirectGlyphPacket>,
        actual_atlas_generation: u32,
    ) {
        let retain = packet.request.flags & GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD != 0;
        self.retained = retain.then_some((packet, actual_atlas_generation));
        self.compiled_valid = retain;
        self.raster_valid = retain;
    }
}
struct CompiledInstances {
    instances: Arc<[GlyphInstance]>,
    source_alphas: Arc<[f32]>,
}

fn compile_instances(
    source: &NativeDirectGlyphInput,
    raster: &NativeDirectGlyphRaster,
    opacity: f32,
) -> Result<CompiledInstances, Error> {
    let mut instances = allocate(source.glyphs.len())?;
    let mut alphas = allocate(source.glyphs.len())?;
    for glyph in source.glyphs.iter() {
        if glyph.outline_index as usize >= source.outlines.len()
            || glyph.reserved != 0
            || glyph.reserved2 != 0.0
            || ![
                glyph.position.x,
                glyph.position.y,
                glyph.basis_x.x,
                glyph.basis_x.y,
                glyph.basis_y.x,
                glyph.basis_y.y,
                glyph.color.r,
                glyph.color.g,
                glyph.color.b,
                glyph.color.a,
                glyph.atlas_to_logical_scale,
                glyph.bold_offset,
                glyph.italic_skew,
            ]
            .into_iter()
            .all(f32::is_finite)
            || glyph.atlas_to_logical_scale <= 0.0
        {
            return Err(Error::InvalidInput);
        }
        let r = raster
            .rasters()
            .get(glyph.outline_index as usize)
            .ok_or(Error::InvalidInput)?;
        instances.push(GlyphInstance {
            snapped_logical_position: [glyph.position.x, glyph.position.y],
            basis_x: [glyph.basis_x.x, glyph.basis_x.y],
            basis_y: [glyph.basis_y.x, glyph.basis_y.y],
            bearing_size: [r.x_start, r.y_start, r.width as f32, r.height as f32],
            texture_coordinates: [
                r.atlas_x as f32,
                r.atlas_y as f32,
                (r.atlas_x + r.width) as f32,
                (r.atlas_y + r.height) as f32,
            ],
            color: [
                glyph.color.r,
                glyph.color.g,
                glyph.color.b,
                glyph.color.a * opacity,
            ],
            scale_bold_italic_flags: [
                glyph.atlas_to_logical_scale,
                glyph.bold_offset,
                glyph.italic_skew,
                0.0,
            ],
            brush_index: -1.0,
            padding: 0.0,
        });
        alphas.push(glyph.color.a);
    }
    Ok(CompiledInstances {
        instances: instances.into(),
        source_alphas: alphas.into(),
    })
}
fn records_equal<T: WireRecord>(a: &[T], b: &[T]) -> Result<bool, Error> {
    if a.len() != b.len() {
        return Ok(false);
    }
    let mut left = [0u8; 48];
    let mut right = [0u8; 48];
    for (a, b) in a.iter().zip(b) {
        a.write_into(&mut left).map_err(|_| Error::InvalidInput)?;
        b.write_into(&mut right).map_err(|_| Error::InvalidInput)?;
        if !super::super::identity::scene_bytes_equal(&left[..T::WIRE_SIZE], &right[..T::WIRE_SIZE])
        {
            return Ok(false);
        }
    }
    Ok(true)
}
fn hash_records<T: WireRecord>(mut hash: u64, records: &[T]) -> Result<u64, Error> {
    // Both glyph outlines and segments occupy whole 64-bit words. Appending
    // each typed record yields the same hash as the original contiguous span.
    debug_assert_eq!(T::WIRE_SIZE % 8, 0);
    let mut bytes = [0u8; 48];
    for record in records {
        record
            .write_into(&mut bytes)
            .map_err(|_| Error::InvalidInput)?;
        hash = append_content_hash64(hash, &bytes[..T::WIRE_SIZE]);
    }
    Ok(hash)
}
fn allocate<T>(count: usize) -> Result<Vec<T>, Error> {
    let mut result = Vec::new();
    result
        .try_reserve_exact(count)
        .map_err(|_| Error::Capacity)?;
    Ok(result)
}
fn count_u32(count: usize) -> Result<u32, Error> {
    u32::try_from(count).map_err(|_| Error::Capacity)
}

impl crate::native_scene::engine_resources::glyph::plan::private::Sealed
    for NativeDirectGlyphPacket
{
}
impl crate::native_scene::engine_resources::glyph::NativeGlyphRasterPlan
    for NativeDirectGlyphPacket
{
    fn engine_flags(&self) -> u32 {
        self.engine_flags
    }
    fn segments(&self) -> &[wire::PathSegment] {
        // The standalone source scans the complete inventory during admission,
        // but enters the temporary raster upload only for a nonempty outline
        // inventory. Unused source bytes remain owned for exact cache/hash keys.
        if self.raster.records().is_empty() {
            &[]
        } else {
            &self.raster.source().segments
        }
    }
    fn records(&self) -> &[GpuGlyphRecord] {
        self.raster.records()
    }
    fn uniforms(&self) -> &[GlyphUniforms] {
        self.raster.uniforms()
    }
    fn rasters(&self) -> &[NativeGlyphRaster] {
        self.raster.rasters()
    }
    fn work_indices(&self) -> &[u32] {
        self.raster.work_indices()
    }
    fn instances(&self) -> &[GlyphInstance] {
        &self.instances
    }
    fn paints(&self) -> &[wire::GlyphPaint] {
        &[]
    }
    fn color_bitmaps(&self) -> &[wire::ColorGlyphBitmap] {
        &[]
    }
    fn color_pixels(&self) -> &[u8] {
        &[]
    }
    fn color_rasters(&self) -> &[crate::native_scene::engine_resources::NativeColorGlyphRaster] {
        &[]
    }
    fn atlas_size(&self) -> u32 {
        self.raster.atlas_size()
    }
    fn color_atlas_size(&self) -> u32 {
        1
    }
    fn coverage_staging_bytes(&self) -> u64 {
        self.raster.coverage_staging_bytes()
    }
    fn has_binary_glyphs(&self) -> bool {
        self.raster.has_binary_glyphs()
    }
    fn has_vector_glyphs(&self) -> bool {
        self.raster.has_vector_glyphs()
    }
}
