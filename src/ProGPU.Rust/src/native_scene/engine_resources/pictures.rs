//! Original nested native picture ownership, capture identity and child engines.
//! The actual ordered renderer is supplied through a typed executor; no raster
//! substitute or unrendered texture is returned by the capture runtime.
use super::*;
use crate::native_scene::execution::{NativeSceneFrame, NativeSceneResourcePlan};
#[cfg(feature = "gpu")]
mod adapters;
pub(crate) mod identity;
mod metrics;
pub use metrics::NativePictureOutputMetrics;
#[cfg(feature = "gpu")]
mod runtime;
#[cfg(feature = "gpu")]
pub use runtime::{
    NativePictureCapture, NativePictureExecutor, NativePictureExecutorFactory,
    NativePictureExecutorThread, NativePictureFactoryThread, NativePictureRuntime,
};

/// Original engine policy for actual nested source picture execution.
#[derive(Clone, Copy, Debug)]
pub struct NativePictureRuntimeOptions {
    /// Original engine capability and execution flags.
    pub engine_flags: u32,
    /// Positive antialias coverage expansion in physical pixels.
    pub antialias_padding_pixels: f32,
}
/// Actual child work excludes the capture attachment supplied by this runtime.
/// Descriptor budget bytes and physical output allocation are reported separately.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativePictureWorkMetrics {
    /// Original source-family counters from the actual child frame.
    pub frame: wire::FrameMetrics,
    /// Texture storage bytes charged to this child work.
    pub texture_bytes: u64,
    /// Number of actual child texture allocations.
    pub texture_allocations: u64,
    /// Number of render passes encoded by the child.
    pub render_passes: u32,
    /// Number of compute passes encoded by the child.
    pub compute_passes: u32,
    /// Number of live image blur passes encoded by the child.
    pub live_blur_passes: u64,
    /// Number of path coverage rasters produced by the child.
    pub path_rasters: u32,
    /// Number of further nested captures performed.
    pub nested_captures: u32,
    /// Number of retained source cache hits in the child.
    pub cache_hits: u32,
    /// Bytes copied from the exact previous picture generation to seed the output.
    pub seed_copy_bytes: u64,
}
/// Fully admitted immutable child candidate. `scene` can be the original
/// append-only command suffix; `source_scene` always retains the full capture.
pub struct NativePictureExecutionRequest {
    source_scene: Arc<NativeScene>,
    scene: Arc<NativeScene>,
    plan: Arc<NativeSceneResourcePlan>,
    frame: NativeSceneFrame,
    resource_scope: u64,
    first_command: u32,
    exact_snapshot: bool,
    external_changed: bool,
}
impl NativePictureExecutionRequest {
    /// Borrow the original source scene retained by this picture request.
    pub fn source_scene(&self) -> &Arc<NativeScene> {
        &self.source_scene
    }
    /// Borrow the scene slice selected for actual replay.
    pub fn scene(&self) -> &Arc<NativeScene> {
        &self.scene
    }
    /// Borrow the admitted resource and replay preparation plan.
    pub fn plan(&self) -> &Arc<NativeSceneResourcePlan> {
        &self.plan
    }
    /// Return the actual selected child physical frame.
    pub fn frame(&self) -> NativeSceneFrame {
        self.frame
    }
    /// Return the retained external resource scope for this child.
    pub fn resource_scope(&self) -> u64 {
        self.resource_scope
    }
    /// Return the first source command selected for this replay.
    pub fn first_command(&self) -> u32 {
        self.first_command
    }
    /// Report whether replay represents the exact requested source snapshot.
    pub fn exact_snapshot(&self) -> bool {
        self.exact_snapshot
    }
    /// Report whether the actual external view table differs from the previous capture.
    pub fn external_changed(&self) -> bool {
        self.external_changed
    }
}
