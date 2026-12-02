//! Owned native scene execution on one actual WebGPU device and queue.
//! CPU admission, immutable GPU preparation and submitted output publication
//! remain separate stages. Nested pictures use this same renderer.
use super::bundle::SpanBundleCache;
use super::cache::NativeSceneCache;
use super::replay::{
    NativePreparedReplayResources, NativeReplayExecutionMetrics, NativeSubmittedReplay,
};
use super::*;
use crate::{
    native_scene::{
        NativeGlyphOutlineRegistry, NativeScene,
        engine_resources::{
            advanced_blend::*, effects::*, layers::*, masks::*, pictures::*, shader_effects::*, *,
        },
        execution::{self, budget::NativeResidencyBudget, *},
    },
    path::ExecutionPreference,
};
mod compile;
mod hit_test;
mod layer_metrics;
mod metrics;
mod pictures;
mod prepare;
#[path = "recovery.rs"]
mod recovery;
mod reuse;
use compile::NativeSceneCandidate;
use hit_test::RetainedHitQueries;
pub use hit_test::{NativeHitQueryError, NativeHitQueryResult, NativeHitTestIndexStatus};
use layer_metrics::LayerMetricHistory;
use recovery::NativeDeviceRecovery;
pub use recovery::{NativeRetainedCpuState, NativeSceneRecoveryError};
use reuse::NativeReplayReuse;

/// Explicit native policies. Ordinary rendering remains on the owned shaders;
/// the original CPU glyph flags select their separate explicit producers.
#[derive(Clone, Copy, Debug)]
pub struct NativeSceneRendererOptions {
    /// Original engine flags selecting capability gates and explicit execution modes.
    pub engine_flags: u32,
    /// Positive antialias coverage expansion in physical pixels.
    pub antialias_padding_pixels: f32,
}
impl Default for NativeSceneRendererOptions {
    fn default() -> Self {
        Self {
            engine_flags: 0,
            antialias_padding_pixels: 1.5,
        }
    }
}
impl NativeSceneRendererOptions {
    fn validate(self) -> Result<Self, Error> {
        execution::validate_engine_flags(u64::from(self.engine_flags))?;
        if !self.antialias_padding_pixels.is_finite() || self.antialias_padding_pixels <= 0.0 {
            return Err(Error::InvalidInput);
        }
        Ok(self)
    }
}

/// Physical work counters belong to this invocation, including nested source
/// captures. Source budgeting remains available on the compiled resource plan.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeSceneRenderMetrics {
    /// Original source-family frame counters and actual submission deltas.
    pub frame: wire::FrameMetrics,
    /// Per-family page preparation and upload work.
    pub pages: NativeScenePageMetrics,
    /// Prepared root frame and glyph paint binding work.
    pub frames: NativeSceneFrameMetrics,
    /// Layer target allocations and uniform work for this invocation.
    pub layers: NativeLayerResourceMetrics,
    /// Shared layer quad and index buffer preparation work.
    pub composite: NativeLayerCompositeMetrics,
    /// Built-in effect parameter and binding preparation work.
    pub effects: NativeEffectMetrics,
    /// Destination-sampling blend resource work.
    pub advanced: NativeAdvancedBlendMetrics,
    /// Mask coverage, texture, uniform and cache work.
    pub masks: NativeMaskMetrics,
    /// Actual bytes uploaded to translated ShaderEffect uniform buffers.
    pub shader_uniform_upload_bytes: u64,
    /// Physical work emitted by the ordered native replay.
    pub execution: NativeReplayExecutionMetrics,
    /// Texture bytes charged to current resource preparation and captures.
    pub texture_bytes: u64,
    /// Texture allocations charged to current resource preparation and captures.
    pub texture_allocations: u64,
    /// Number of render passes encoded for this invocation and its captures.
    pub render_passes: u32,
    /// Number of compute passes encoded for this invocation and its captures.
    pub compute_passes: u32,
    /// Path coverage rasters produced by the invocation.
    pub path_rasters: u32,
    /// Nested picture captures performed for the frame.
    pub nested_captures: u32,
    /// Retained replay, mask and effect cache hits.
    pub cache_hits: u32,
    /// Compute passes from live image blur programs.
    pub live_blur_passes: u64,
    /// Work reported by the actual nested picture owners.
    pub nested_work: NativePictureWorkMetrics,
}

/// Each renderer owns its mutable scene history. Prepared and submitted work
/// retains the original source generation independently of later replacements.
pub struct NativeSceneRenderer {
    core: NativeSceneGpuContext,
    pictures: NativePictureRuntime,
    memory: NativeGpuMemoryInventory,
    hit_tests: RetainedHitQueries,
}
impl NativeSceneRenderer {
    /// Create a scene renderer for this device, queue and original attachment format.
    pub fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        format: NativeTargetFormat,
        options: NativeSceneRendererOptions,
    ) -> Result<Self, Error> {
        Self::new_with_outline_registry(
            device,
            queue,
            format,
            options,
            NativeGlyphOutlineRegistry::new(),
        )
    }
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "Picture executors share the retained parent factory and pipeline ownership used by native owner adoption"
        )
    )]
    fn new_with_outline_registry(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        format: NativeTargetFormat,
        options: NativeSceneRendererOptions,
        glyph_outlines: NativeGlyphOutlineRegistry,
    ) -> Result<Self, Error> {
        let options = options.validate()?;
        let residency = Arc::new(NativeResidencyBudget::new(
            execution::budget::MAX_TOTAL_COMPILED_BYTES,
        ));
        let external = NativeExternalImages::new(device, Vec::new())?;
        let shared = Arc::new(std::sync::Mutex::new(None));
        let factory = Arc::new(pictures::NativeScenePictureFactory {
            queue: queue.clone(),
            residency: residency.clone(),
            shared: shared.clone(),
            glyph_outlines: glyph_outlines.share(),
        });
        let pictures = NativePictureRuntime::new(
            device,
            queue,
            format,
            NativePictureRuntimeOptions {
                engine_flags: options.engine_flags,
                antialias_padding_pixels: options.antialias_padding_pixels,
            },
            external,
            residency.clone(),
            factory,
        )?;
        Ok(Self {
            core: NativeSceneGpuContext::new(
                device,
                queue,
                format,
                options,
                residency,
                shared,
                false,
                glyph_outlines,
            )?,
            pictures,
            memory: NativeGpuMemoryInventory::default(),
            hit_tests: RetainedHitQueries::default(),
        })
    }
    /// Borrow the actual owning WebGPU device.
    pub fn device(&self) -> &wgpu::Device {
        &self.core.device
    }
    /// Return the attachment format admitted at renderer creation.
    pub fn target_format(&self) -> NativeTargetFormat {
        self.core.format
    }
    /// Return the original engine capability and antialias settings.
    pub fn options(&self) -> NativeSceneRendererOptions {
        self.core.options
    }
    /// Queried from the actual initialized device, without rendering.
    pub fn cache_raster_limits(&self) -> Result<wire::CacheRasterLimits, NativeSceneRecoveryError> {
        self.require_live_device()?;
        Ok(cache_raster_limits(&self.core.device)?)
    }

    /// Last submitted retained scene layer metrics on the original owner thread.
    /// The receipt remains available after device loss without GPU work.
    pub fn layer_metrics(&self) -> Result<wire::LayerMetrics, NativeSceneRecoveryError> {
        self.core.recovery.require_owner()?;
        Ok(self.core.layer_metrics.last())
    }

    /// Return the last observed queue submission receipt, if the renderer submitted work.
    pub fn last_submission(
        &self,
    ) -> Result<Option<NativeSubmissionReceipt>, NativeSceneRecoveryError> {
        self.require_live_device()?;
        Ok(self.core.submissions.last())
    }

    /// Poll the original renderer's receipt. Desktop callers can wait for
    /// progress. The browser synchronous route leaves completion pending.
    pub fn poll_submission(
        &mut self,
        receipt: &NativeSubmissionReceipt,
        wait: bool,
    ) -> Result<bool, NativeSceneRecoveryError> {
        self.require_live_device()?;
        Ok(self
            .core
            .submissions
            .poll(&self.core.device, receipt, wait)?)
    }
    /// Borrow the shared residency budget held by actual scene and nested captures.
    pub fn residency(&self) -> &Arc<NativeResidencyBudget> {
        &self.core.residency
    }
    /// Count retained image and mask picture entries on this renderer.
    pub fn cached_picture_count(&self) -> usize {
        self.pictures.cached_image_count() + self.pictures.cached_mask_count()
    }
    /// Source replacement never discards textures retained by submitted work.
    pub fn clear_picture_cache(&mut self) {
        self.pictures.clear_cache();
    }
    /// Inspect live renderer allocations without submitting, reading back, or
    /// polling GPU work. Borrowed image views are accounted independently.
    pub fn gpu_memory_snapshot(
        &mut self,
    ) -> Result<NativeGpuMemorySnapshot, NativeSceneRecoveryError> {
        self.require_live_device()?;
        let header = self
            .retained_cpu_state()
            .map(NativeRetainedCpuState::header);
        let (id, generation) = header.map_or((0, 0), |h| (h.scene_id, h.generation));
        let (core, pictures, hit_tests) = (&self.core, &self.pictures, &self.hit_tests);
        Ok(self
            .memory
            .snapshot(id, generation, core.submissions.last(), |inventory| {
                core.visit_retained_gpu_memory(inventory)?;
                pictures.visit_gpu_memory(inventory)?;
                hit_tests.visit_gpu_memory(inventory)?;
                core.submissions.visit(inventory)
            })?)
    }
    /// Render and submit a complete admitted native scene to the selected
    /// attachment. The caller presents its surface only after this succeeds.
    pub async fn render(
        &mut self,
        scene: Arc<NativeScene>,
        frame: NativeSceneFrame,
        resource_scope: u64,
        attachment: NativeRenderAttachment,
        external: NativeExternalImages,
    ) -> Result<NativeSceneRenderMetrics, Error> {
        self.core.recovery.require_gpu()?;
        self.core.admit_attachment(frame, &attachment, &external)?;
        let scene = self.core.retain_scene_for_render(scene, resource_scope)?;
        self.core.bind_cache(resource_scope, &external)?;
        let options = self.core.compile_options(resource_scope);
        let retained = self
            .core
            .cache
            .as_ref()
            .and_then(|c| c.resource_plan(&scene, frame, options, &external));
        let plan = if let Some(plan) = retained {
            plan
        } else {
            Arc::new(NativeSceneResourcePlan::compile_with_retained_materials(
                scene,
                frame,
                external.metadata(),
                options,
                self.core.recovery.brushes(),
                self.core.recovery.styles(),
                Some(&self.core.glyph_outlines),
            )?)
        };
        self.pictures.bind_external_images(external.clone())?;
        self.core
            .render_plan(plan, attachment, external, &mut self.pictures)
            .await
    }
    /// An existing plan must retain this actual device's limits, source flags
    /// and exact external metadata; it cannot relabel another target's proof.
    pub async fn render_plan(
        &mut self,
        plan: Arc<NativeSceneResourcePlan>,
        attachment: NativeRenderAttachment,
        external: NativeExternalImages,
    ) -> Result<NativeSceneRenderMetrics, Error> {
        self.core.recovery.require_gpu()?;
        self.core.admit_plan(&plan, &external)?;
        self.core
            .admit_attachment(plan.frame(), &attachment, &external)?;
        self.pictures.bind_external_images(external.clone())?;
        self.core
            .render_plan(plan, attachment, external, &mut self.pictures)
            .await
    }
}

struct NativeSceneGpuContext {
    recovery: NativeDeviceRecovery,
    device: wgpu::Device,
    queue: wgpu::Queue,
    format: NativeTargetFormat,
    options: NativeSceneRendererOptions,
    residency: Arc<NativeResidencyBudget>,
    pipelines: Option<NativePipelineCache>,
    shared: Arc<std::sync::Mutex<Option<NativePipelineCache>>>,
    borrows_shared_vector_pipeline: bool,
    pages: NativeScenePageEngine,
    layers: NativeLayerTargetPool,
    composite: NativeLayerCompositeEngine,
    masks: NativeMaskEngine,
    effects: NativeEffectEngine,
    advanced: NativeAdvancedBlendEngine,
    shaders: NativeShaderEffectEngine,
    clear: Option<NativeTargetClearEngine>,
    rgb: Option<NativeRgbGlyphEngine>,
    path_atlas_size: u32,
    glyph_outlines: NativeGlyphOutlineRegistry,
    previous_frames: Option<Arc<NativeSceneFrames>>,
    cache: Option<NativeSceneCache>,
    reuse: Option<NativeReplayReuse>,
    span_bundles: SpanBundleCache,
    submissions: SubmissionInventory<NativeSubmittedReplay>,
    layer_metrics: LayerMetricHistory,
}
impl NativeSceneGpuContext {
    #[allow(clippy::too_many_arguments)]
    fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        format: NativeTargetFormat,
        options: NativeSceneRendererOptions,
        residency: Arc<NativeResidencyBudget>,
        shared: Arc<std::sync::Mutex<Option<NativePipelineCache>>>,
        borrows_shared_vector_pipeline: bool,
        glyph_outlines: NativeGlyphOutlineRegistry,
    ) -> Result<Self, Error> {
        let options = options.validate()?;
        let target = format.texture_format();
        Ok(Self {
            recovery: NativeDeviceRecovery::new(),
            device: device.clone(),
            queue: queue.clone(),
            format,
            options,
            residency: residency.clone(),
            pipelines: None,
            shared,
            borrows_shared_vector_pipeline,
            pages: NativeScenePageEngine::new(device, queue, format),
            layers: NativeLayerTargetPool::new(device, target, residency.clone())?,
            composite: NativeLayerCompositeEngine::new(device, queue),
            masks: NativeMaskEngine::new(device, queue, target, u64::from(options.engine_flags))?,
            effects: NativeEffectEngine::new(device, queue),
            advanced: NativeAdvancedBlendEngine::new(device, queue, target, residency)?,
            shaders: NativeShaderEffectEngine::new(
                device,
                queue,
                target,
                ExecutionPreference::GpuShader,
            )?,
            clear: None,
            rgb: None,
            path_atlas_size: 1024,
            glyph_outlines,
            previous_frames: None,
            cache: None,
            reuse: None,
            span_bundles: SpanBundleCache::default(),
            submissions: SubmissionInventory::default(),
            layer_metrics: LayerMetricHistory::default(),
        })
    }
    fn visit_retained_gpu_memory(
        &self,
        inventory: &mut NativeGpuMemoryInventory,
    ) -> Result<(), Error> {
        self.pages.visit_gpu_memory(inventory)?;
        self.layers.visit_gpu_memory(inventory)?;
        self.composite.visit_gpu_memory(inventory)?;
        self.masks.visit_gpu_memory(inventory)?;
        self.advanced.visit_gpu_memory(inventory)?;
        self.previous_frames.visit_gpu_memory(inventory)?;
        self.cache.visit_gpu_memory(inventory)?;
        self.reuse.visit_gpu_memory(inventory)?;
        self.span_bundles.visit_gpu_memory(inventory)
    }
    fn compile_options(&self, resource_scope: u64) -> NativeSceneCompileOptions {
        let mut options =
            compile::compile_options(&self.device, self.format, self.options, resource_scope);
        options.borrows_shared_vector_pipeline = self.borrows_shared_vector_pipeline;
        options
    }
    fn bind_cache(&mut self, scope: u64, external: &NativeExternalImages) -> Result<(), Error> {
        self.recovery.require_gpu()?;
        if self
            .cache
            .as_ref()
            .is_none_or(|c| c.resource_scope() != scope)
        {
            self.cache = Some(NativeSceneCache::new(
                &self.device,
                scope,
                external.clone(),
            )?);
        } else if let Some(cache) = &mut self.cache {
            let update = cache.prepare_external(external.clone())?;
            cache.commit_external(update)?;
        }
        Ok(())
    }
    fn admit_plan(
        &self,
        plan: &NativeSceneResourcePlan,
        external: &NativeExternalImages,
    ) -> Result<(), Error> {
        self.recovery.require_gpu()?;
        if plan.options().borrows_shared_vector_pipeline != self.borrows_shared_vector_pipeline {
            return Err(Error::ResourceDomain);
        }
        plan.admit_glyph_registry(&self.glyph_outlines)?;
        compile::admit_plan(&self.device, self.format, self.options, plan, external)
    }
    fn admit_attachment(
        &self,
        frame: NativeSceneFrame,
        attachment: &NativeRenderAttachment,
        external: &NativeExternalImages,
    ) -> Result<(), Error> {
        self.recovery.require_gpu()?;
        if attachment.device() != &self.device
            || external.device() != &self.device
            || attachment.format() != self.format
            || attachment.size() != [frame.width, frame.height]
        {
            return Err(Error::ResourceDomain);
        }
        Ok(())
    }
}
