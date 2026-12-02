//! Original ordered native replay. Preparation owns every resource before the
//! first target pass; encoding does not invoke a source producer or publish cache keys.
//!
//! Ported from `progpu_native_semantic_render_execution.cpp` 6010–6638;
//! source SHA-256 `c0325d3d72f30d79f386cfc0619f84213090b67a3a203e9e69ac4e4add4a9dae`.
//! Implementation only: builds, pixel checks and performance qualification remain deferred.
//! Independent page keys and compact GPU command spans retain submitted owners
//! across generations. Root-format admission and internal R8 mask storage
//! follow the original, independent contracts.
use super::*;
use crate::native_scene::{
    engine_resources::{
        NativeRgbGlyphMetrics, NativeRgbGlyphPage, NativeRgbGlyphSubmission, PreparedNativeMask,
        PreparedNativeRgbGlyphPage,
        advanced_blend::{PreparedNativeAdvancedBlends, PreparedNativeRootCopy},
        effects::PreparedNativeEffects,
        layers::{
            NativeLayerOutputUpdates, NativeLayerTargetId, NativeLayerTargetPool,
            PreparedNativeLayerComposite,
        },
        shader_effects::PreparedNativeShaderEffect,
    },
    execution::{NativeReplayEffect, NativeReplayOperation, NativeReplayPlan},
};
mod encode;
mod inventory;
mod skip;
pub(crate) use skip::native_replay_skipped_operations;

/// Resources at exact operation indices. Empty entries are required for other
/// operation families; no index may silently select an unrelated source record.
/// RGB occurrences are supplied independently as fresh one-shot frame work.
pub(crate) struct NativePreparedReplayResources {
    pub source: Arc<NativeReplayPlan>,
    pub pages: Arc<PreparedNativeScenePages>,
    pub frames: Arc<NativeSceneFrames>,
    pub composite: Option<Arc<PreparedNativeLayerComposite>>,
    pub effects: Option<Arc<PreparedNativeEffects>>,
    pub advanced: Option<Arc<PreparedNativeAdvancedBlends>>,
    pub masks: Vec<Arc<PreparedNativeMask>>,
    /// Immutable mask programs run only before the generation's first submitted
    /// use. Warm reuse retains their actual completed texture owners.
    pub prepare_masks: bool,
    pub bundles: Vec<Option<Arc<PreparedNativeReplayBundle>>>,
    pub layer_draws: Vec<Option<Arc<PreparedNativeLayerDraw>>>,
    pub backdrops: Vec<Option<Arc<PreparedNativeBackdrop>>>,
    pub shaders: Vec<Option<Arc<PreparedNativeShaderEffect>>>,
    pub rgb_pages: Vec<Option<Arc<NativeRgbGlyphPage>>>,
    pub effect_indices: Vec<Option<usize>>,
    pub advanced_indices: Vec<Option<usize>>,
    pub root_copy: Option<Arc<PreparedNativeRootCopy>>,
}
/// Actual work emitted by this replay, independent of immutable preparation
/// uploads. Source draw accounting deliberately excludes legacy effect passes
/// and retains the original backdrop counter; encoded_draws reports all draws.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeReplayExecutionMetrics {
    /// Draw calls counted by the original native replay accounting.
    pub draw_calls: u64,
    /// All actual draws encoded, including effect and destination passes.
    pub encoded_draws: u64,
    /// Ordinary command spans replayed directly into an open render pass.
    pub direct_spans: u64,
    /// Promoted ordinary spans and immediate depth spans executed as bundles.
    pub bundle_spans: u64,
    /// Number of actual render passes opened by the replay.
    pub render_passes: u64,
    /// Actually encoded built-in effects and RGB compute coverage; excludes the
    /// caller's preceding ordinary coverage/live-image work and mask preparation.
    pub compute_passes: u64,
    /// Number of isolated layer content passes actually entered.
    pub layer_content_passes: u64,
    /// Number of executed or cache-satisfied original effect operations.
    pub effect_operations: u64,
    /// Number of effect render or compute passes actually encoded.
    pub effect_passes: u64,
    /// Number of retained effect or content cache hits.
    pub effect_cache_hits: u64,
    /// Number of destination-aware blend passes actually encoded.
    pub advanced_passes: u64,
    /// Number of final isolated-root replacement copies.
    pub root_copies: u64,
    /// Number of original target Clear operations emitted.
    pub target_clears: u64,
    /// Actual Clear uniform upload bytes.
    pub clear_uniform_upload_bytes: u64,
    /// Actual texture copy bytes emitted by ordered capture and resolve.
    pub texture_copy_bytes: u64,
    /// Physical RGB glyph copy, coverage and composition work.
    pub rgb: NativeRgbGlyphMetrics,
    /// Queue submissions from this ordered replay batch.
    pub submissions: u64,
}
/// Unsubmitted actual commands and working cache keys. Dropping this result
/// retires the candidate without publishing any output or submitting GPU work.
pub(crate) struct NativeEncodedReplay {
    resources: GpuOwner<NativePreparedReplayResources>,
    root: NativeRenderAttachment,
    preceding: Vec<wgpu::CommandBuffer>,
    command: wgpu::CommandBuffer,
    updates: NativeLayerOutputUpdates,
    rgb: Vec<NativeRgbGlyphSubmission>,
    metrics: NativeReplayExecutionMetrics,
}
pub(super) struct NativeSubmittedReplay {
    resources: GpuOwner<NativePreparedReplayResources>,
    root: NativeRenderAttachment,
    rgb: Vec<NativeRgbGlyphSubmission>,
}
impl GpuMemoryOwner for NativeSubmittedReplay {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.resources.visit_gpu_memory(inventory)?;
        self.root.visit_gpu_memory(inventory)?;
        self.rgb.visit_gpu_memory(inventory)
    }
}
impl NativeEncodedReplay {
    /// The original preceding coverage buffers submit individually in order.
    /// Output keys become visible only after the actual main submission. Even
    /// a stale-pool rejection retains every submitted source until completion.
    pub fn submit(
        self,
        queue: &wgpu::Queue,
        pool: &mut NativeLayerTargetPool,
        submissions: &mut SubmissionInventory<NativeSubmittedReplay>,
    ) -> Result<NativeReplayExecutionMetrics, Error> {
        let Self {
            resources,
            root,
            preceding,
            command,
            updates,
            rgb,
            mut metrics,
        } = self;
        let owner = GpuOwner::new(NativeSubmittedReplay {
            resources,
            root,
            rgb,
        });
        for command in preceding {
            queue.submit([command]);
            metrics.submissions += 1;
        }
        let receipt = queue.submit([command]);
        metrics.submissions += 1;
        submissions.record(queue, receipt, &owner, metrics.submissions);
        crate::submission::retain_submitted(queue, owner.clone());
        pool.commit_submitted(owner.resources.frames.targets(), updates, queue)?;
        Ok(metrics)
    }
}
impl GpuMemoryOwner for NativePreparedReplayResources {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.pages.visit_gpu_memory(inventory)?;
        self.frames.visit_gpu_memory(inventory)?;
        self.composite.visit_gpu_memory(inventory)?;
        self.effects.visit_gpu_memory(inventory)?;
        self.advanced.visit_gpu_memory(inventory)?;
        self.masks.visit_gpu_memory(inventory)?;
        self.bundles.visit_gpu_memory(inventory)?;
        self.layer_draws.visit_gpu_memory(inventory)?;
        self.backdrops.visit_gpu_memory(inventory)?;
        self.shaders.visit_gpu_memory(inventory)?;
        self.root_copy.visit_gpu_memory(inventory)
    }
}
