//! Original direct path frames, independent of retained-scene/material owners.
use super::*;
use crate::native_scene::engine_resources::{
    NativePathCombineUniforms, NativePathRaster, NativePathUniforms,
};
use crate::native_scene::identity::{
    CONTENT_HASH_SEED, append_content_hash64, append_content_u32s,
};
use crate::{geometry::VectorVertex, vector::GpuPathRecord};
mod raster;
pub use raster::NativeDirectPathRaster;

/// Original append-only direct descriptor prefixes; trailing arenas are ignored
/// when the corresponding producer prefix was not present.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum NativeDirectPathPrefix {
    /// Legacy path geometry prefix without optional draw state.
    Initial,
    /// Additive original draw state is available.
    DrawState,
    /// Original Boolean path program fields are also available.
    #[default]
    BooleanPrograms,
}
/// Owned direct path geometry, source policy and actual frame metadata.
#[derive(Clone, Debug)]
pub struct NativeDirectPathInput {
    /// Actual receiving direct frame.
    pub frame: NativeDirectFrame,
    /// Original ordered source path fill descriptors.
    pub paths: Arc<[wire::PathFill]>,
    /// Original path geometry referenced by the fill records.
    pub segments: Arc<[wire::PathSegment]>,
    /// Original Boolean operation nodes selected by the complete prefix.
    pub boolean_nodes: Arc<[wire::PathBooleanNode]>,
    /// Original direct path execution flags.
    pub flags: u32,
    /// Original immutable source-content revision.
    pub content_revision: u32,
    /// Original descriptor prefix proving the available optional fields.
    pub prefix: NativeDirectPathPrefix,
}
impl NativeDirectPathInput {
    /// Descriptor/count admission precedes the original group-cache shortcut;
    /// individual payload records are examined only when compilation is needed.
    pub fn admit(&self) -> Result<(), Error> {
        self.frame.validate()?;
        if self.flags
            & !(GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH
                | GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD
                | PATH_FRAME_STAGED_SIGNED_WINDING)
            != 0
            || (self.flags & GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD != 0)
                != (self.content_revision != 0)
            || self.paths.len() > 1 << 20
            || self.segments.len() > 1 << 24
            || self.paths.len() > u32::MAX as usize / 6
            || self.boolean_nodes().len() > 1 << 22
        {
            return Err(Error::InvalidInput);
        }
        Ok(())
    }
    /// Borrow original path Boolean nodes covered by the descriptor prefix.
    pub fn boolean_nodes(&self) -> &[wire::PathBooleanNode] {
        if self.prefix == NativeDirectPathPrefix::BooleanPrograms {
            &self.boolean_nodes
        } else {
            &[]
        }
    }
    /// Report whether original additive draw-state metadata is available.
    pub fn has_draw_state(&self) -> bool {
        self.prefix != NativeDirectPathPrefix::Initial
    }
}

/// Prepared direct path source, coverage and retained payload identity.
#[derive(Clone, Debug)]
pub struct NativeDirectPathPacket {
    request: Arc<NativeDirectPathInput>,
    raster: Arc<NativeDirectPathRaster>,
    brushes: Arc<[wire::Brush]>,
    opacity: f32,
    payload_hash: u64,
    compiled_payload_hit: bool,
    opacity_changed: bool,
    cached_atlas_generation: Option<u32>,
}
impl NativeDirectPathPacket {
    /// Return the actual selected direct frame.
    pub fn frame(&self) -> NativeDirectFrame {
        self.request.frame
    }
    /// Borrow the immutable original direct path input.
    pub fn request(&self) -> &Arc<NativeDirectPathInput> {
        &self.request
    }
    /// Actual source bytes from which retained geometry was compiled. On a
    /// caller-revision hit this is intentionally not relabeled as new payload.
    pub fn geometry_source(&self) -> &Arc<NativeDirectPathInput> {
        self.raster.source()
    }
    /// Borrow the actual selected path coverage raster plan.
    pub fn raster(&self) -> &Arc<NativeDirectPathRaster> {
        &self.raster
    }
    /// Borrow the packed original path brush records.
    pub fn brushes(&self) -> &[wire::Brush] {
        &self.brushes
    }
    /// Borrow exact original path coverage quad vertices.
    pub fn vertices(&self) -> &[VectorVertex] {
        self.raster.vertices()
    }
    /// Borrow exact original path coverage quad indices.
    pub fn indices(&self) -> &[u32] {
        self.raster.indices()
    }
    /// Report whether the original compiled path payload was reused.
    pub fn compiled_payload_hit(&self) -> bool {
        self.compiled_payload_hit
    }
    /// Report whether retained geometry needs a new application of draw opacity.
    pub fn opacity_changed(&self) -> bool {
        self.opacity_changed
    }
    /// Return the actual reusable submitted atlas generation, when admitted.
    pub fn cached_atlas_generation(&self) -> Option<u32> {
        self.cached_atlas_generation
    }
    /// Original capture flag controls the reported hash, not cache validity.
    pub fn payload_hash(&self) -> u64 {
        if self.request.flags & GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH != 0 {
            self.payload_hash
        } else {
            0
        }
    }
    /// Return the original source payload identity before draw-state projection.
    pub fn raw_payload_hash(&self) -> u64 {
        self.payload_hash
    }
    /// Return the selected original draw opacity.
    pub fn opacity(&self) -> f32 {
        self.opacity
    }
}

/// CPU payload retention is separate from the consumer's actual GPU generation.
/// Only a successful submission supplies the atlas receipt used by later draws.
#[derive(Default)]
pub struct NativeDirectPathCache {
    retained: Option<(Arc<NativeDirectPathPacket>, u32)>,
}
impl NativeDirectPathCache {
    /// Retire cache eligibility of previous direct path work.
    pub fn invalidate(&mut self) {
        self.retained = None;
    }
    /// Admit original path resources and prepare a direct draw or exact reuse.
    pub fn prepare(
        &mut self,
        input: Arc<NativeDirectPathInput>,
        opacity: f32,
        retained_atlas_size: u32,
    ) -> Result<Arc<NativeDirectPathPacket>, Error> {
        input.admit()?;
        if !opacity.is_finite() || !(0.0..=1.0).contains(&opacity) {
            return Err(Error::InvalidInput);
        }
        let previous = self.retained.clone();
        let retained = previous.as_ref().filter(|(old, _)| {
            input.flags & GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD != 0
                && old.request.content_revision == input.content_revision
                && old.request.frame.dpi_scale == input.frame.dpi_scale
        });
        let compiled_payload_hit = retained.is_some();
        if !compiled_payload_hit {
            self.retained = None;
        }
        let opacity_changed = retained.is_some_and(|(old, _)| old.opacity != opacity);
        let raster = if let Some((old, _)) = retained {
            old.raster.clone()
        } else {
            Arc::new(NativeDirectPathRaster::compile(
                input.clone(),
                retained_atlas_size,
                input.flags & PATH_FRAME_STAGED_SIGNED_WINDING != 0,
            )?)
        };
        let brushes = if let Some((old, _)) = retained.filter(|_| !opacity_changed) {
            old.brushes.clone()
        } else {
            let source = raster.source();
            let mut brushes = allocate(source.paths.len() + 1)?;
            brushes.resize(
                source.paths.len() + 1,
                wire::Brush {
                    opacity,
                    ..Default::default()
                },
            );
            for (brush, path) in brushes[1..].iter_mut().zip(source.paths.iter()) {
                brush.colors[0] = path.color;
            }
            brushes.into()
        };
        let mut payload_hash =
            append_content_u32s(CONTENT_HASH_SEED, bytemuck::cast_slice(raster.vertices()));
        payload_hash = append_content_u32s(payload_hash, raster.indices());
        let mut raw = [0u8; 256];
        for brush in brushes.iter() {
            brush
                .write_into(&mut raw)
                .map_err(|_| Error::InvalidInput)?;
            // Brush records have no partial 64-bit word at their boundaries.
            payload_hash = append_content_hash64(payload_hash, &raw);
        }
        Ok(Arc::new(NativeDirectPathPacket {
            request: input,
            raster,
            brushes,
            opacity,
            payload_hash,
            compiled_payload_hit,
            opacity_changed,
            cached_atlas_generation: retained.map(|(_, generation)| *generation),
        }))
    }
    /// The GPU owner calls this only after submitting this packet's actual
    /// coverage and draw work. Generation is the actual owned atlas generation.
    pub fn commit_submitted(&mut self, packet: Arc<NativeDirectPathPacket>, atlas_generation: u32) {
        self.retained = (packet.request.flags & GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD != 0)
            .then_some((packet, atlas_generation));
    }
}
fn allocate<T>(count: usize) -> Result<Vec<T>, Error> {
    let mut result = Vec::new();
    result
        .try_reserve_exact(count)
        .map_err(|_| Error::Capacity)?;
    Ok(result)
}
fn push<T>(values: &mut Vec<T>, value: T) -> Result<(), Error> {
    values.try_reserve(1).map_err(|_| Error::Capacity)?;
    values.push(value);
    Ok(())
}
fn count_u32(value: usize) -> Result<u32, Error> {
    u32::try_from(value).map_err(|_| Error::Capacity)
}

#[cfg(feature = "gpu")]
impl crate::native_scene::engine_resources::path::gpu::NativeRasterPlan for NativeDirectPathPacket {
    fn segments(&self) -> &[wire::PathSegment] {
        &self.geometry_source().segments
    }
    fn records(&self) -> &[GpuPathRecord] {
        self.raster.records()
    }
    fn uniforms(&self) -> &[NativePathUniforms] {
        self.raster.uniforms()
    }
    fn split_leaf_uniforms(&self) -> &[Arc<[NativePathUniforms]>] {
        self.raster.split_leaf_uniforms()
    }
    fn signed_leaf_uniforms(&self) -> &[Arc<[NativePathUniforms]>] {
        self.raster.signed_leaf_uniforms()
    }
    fn combine_uniforms(&self) -> &[NativePathCombineUniforms] {
        self.raster.combine_uniforms()
    }
    fn signed_combine_uniforms(&self) -> &[NativePathCombineUniforms] {
        self.raster.signed_combine_uniforms()
    }
    fn rasters(&self) -> &[NativePathRaster] {
        self.raster.rasters()
    }
    fn atlas_size(&self) -> u32 {
        self.raster.atlas_size()
    }
    fn coverage_staging_bytes(&self) -> u64 {
        self.raster.coverage_staging_bytes()
    }
    fn has_inline_operations(&self) -> bool {
        self.raster.has_inline_operations()
    }
    fn has_inline_signed_winding(&self) -> bool {
        self.raster.has_inline_signed_winding()
    }
    fn has_only_lines(&self) -> bool {
        self.raster.has_only_lines()
    }
    fn has_only_lines_or_cubics(&self) -> bool {
        self.raster.has_only_lines_or_cubics()
    }
    fn vertex_bytes(&self) -> &[u8] {
        bytemuck::cast_slice(self.vertices())
    }
    fn index_bytes(&self) -> &[u8] {
        bytemuck::cast_slice(self.indices())
    }
}
