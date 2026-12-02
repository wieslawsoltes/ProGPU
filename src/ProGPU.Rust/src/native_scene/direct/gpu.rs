//! Actual direct-frame GPU execution, independent of retained scene identity.
use super::*;
use crate::{
    geometry::VectorVertex,
    native_scene::{
        engine_gpu::{
            GpuMemoryOwner, NativeGpuMemoryInventory, NativeGpuUniforms, NativeGroupPipeline,
            NativeMaskMode, NativePipelineCache, NativeRenderAttachment, NativeRenderPipeline,
            NativeSubmissionReceipt, NativeWriteChannels, SubmissionInventory, cache_raster_limits,
            is_advanced_group_blend,
        },
        engine_resources::{
            NativeImageTexture,
            masks::{NativeMaskEngine, NativeMaskMetrics},
            path::NativePathCoverageCommands,
        },
        execution::{NativeTargetFormat, validate_engine_flags},
    },
};
use std::{
    ops::Range,
    thread::{self, ThreadId},
};
use wgpu::util::DeviceExt;
mod advanced;
mod effects;
mod glyph;
mod group;
mod image;
mod mask;
mod memory;
mod path;
mod resources;
mod storage;
pub use glyph::NativeDirectGlyphRenderMetrics;
use group::{GroupCache, PreparedGroup};
pub use image::NativeDirectImageRenderMetrics;
use image::PreparedDirectImage;
use memory::SubmittedDirectFrame;
pub use path::NativeDirectPathRenderMetrics;
use resources::*;

/// Actual preparation, cache and replay work from an original direct render.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeDirectRenderMetrics {
    /// Original native frame metrics and actual submission accounting.
    pub frame: wire::FrameMetrics,
    /// Original layer counter layout, independent of aggregate GPU work.
    pub layer: wire::LayerMetrics,
    /// Number of packed content vertices selected by the draw.
    pub vertex_count: u32,
    /// Number of packed content indices selected by the draw.
    pub index_count: u32,
    /// Whether the original content result was reused.
    pub content_cache_hit: bool,
    /// Whether the exact original effect result was reused.
    pub effect_cache_hit: bool,
    /// Whether the exact original advanced blend source was reused.
    pub blend_source_cache_hit: bool,
    /// Number of original content render passes.
    pub content_passes: u32,
    /// Number of original effect passes.
    pub effect_passes: u32,
    /// Number of original group composite passes.
    pub composite_passes: u32,
    /// Number of actual advanced blend preparation passes.
    pub blend_source_passes: u32,
    /// Number of actual render passes encoded.
    pub render_passes: u32,
    /// Number of actual texture allocations engaged by the draw.
    pub texture_allocations: u64,
    /// Texture storage bytes charged to this frame's resource work.
    pub texture_bytes: u64,
    /// Bytes uploaded into the original group quad vertex buffer.
    pub group_vertex_upload_bytes: u64,
    /// Bytes uploaded to original group uniform buffers.
    pub group_uniform_upload_bytes: u64,
    /// Bytes uploaded to original effect parameter buffers.
    pub effect_uniform_upload_bytes: u64,
    /// Mask and clipping work performed for this original draw.
    pub mask: NativeMaskMetrics,
}

/// Owned engine for the original direct entry points. Calls prepare, encode and
/// submit serially; private pooled targets never escape as public image output.
pub struct NativeDirectRenderer {
    device: wgpu::Device,
    queue: wgpu::Queue,
    format: NativeTargetFormat,
    engine_flags: u32,
    owner_thread: ThreadId,
    lost: bool,
    submissions: u64,
    last_layer_metrics: wire::LayerMetrics,
    submitted: SubmissionInventory<SubmittedDirectFrame>,
    memory: NativeGpuMemoryInventory,
    pipelines: Option<NativePipelineCache>,
    vectors: NativeDirectVectorCompiler,
    vector_gpu: Option<Arc<PreparedVector>>,
    vector_buffers: storage::DrawBuffers,
    vector_material: Option<Arc<DirectMaterial>>,
    content_frames: [Option<Arc<FrameBindings>>; 4],
    group_frame: Option<Arc<FrameBindings>>,
    group: GroupCache,
    group_masks: mask::GroupMaskCache,
    masks: NativeMaskEngine,
    clip: Option<mask::ClipCache>,
    effects: effects::EffectCache,
    advanced: advanced::AdvancedCache,
    image: Option<Arc<PreparedDirectImage>>,
    path_cache: NativeDirectPathCache,
    path_engine: crate::native_scene::engine_resources::path::NativePathPageEngine,
    path_gpu: Option<Arc<path::PreparedDirectPath>>,
    path_buffers: storage::DrawBuffers,
    path_atlas_size: u32,
    path_atlas_generation: u32,
    path_draw_invalid: bool,
    glyphs: glyph::DirectGlyphState,
}
pub(crate) struct PreparedDirectFrame {
    frame: NativeDirectFrame,
    state: NativeResolvedDirectState<NativeImageTexture>,
    target: NativeRenderAttachment,
    family: u32,
    group: Option<Arc<PreparedGroup>>,
    bindings: Option<Arc<FrameBindings>>,
    coverage_owner: Option<Arc<dyn DirectOwner>>,
    metrics: NativeDirectRenderMetrics,
}
impl PreparedDirectFrame {
    pub(crate) fn content_cache_hit(&self) -> bool {
        self.metrics.content_cache_hit
    }
    pub(crate) fn state(&self) -> &NativeResolvedDirectState<NativeImageTexture> {
        &self.state
    }
    pub(crate) fn frame(&self) -> NativeDirectFrame {
        self.frame
    }
    pub(crate) fn bindings(&self) -> Result<&Arc<FrameBindings>, Error> {
        self.bindings.as_ref().ok_or(Error::ResourceDomain)
    }
}

impl NativeDirectRenderer {
    /// Create a direct native renderer for the actual device, queue and attachment format.
    pub fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        format: NativeTargetFormat,
        engine_flags: u32,
    ) -> Result<Self, Error> {
        validate_engine_flags(u64::from(engine_flags))?;
        if format == NativeTargetFormat::R8Unorm {
            return Err(Error::InvalidInput);
        }
        Ok(Self {
            device: device.clone(),
            queue: queue.clone(),
            format,
            engine_flags,
            owner_thread: thread::current().id(),
            lost: false,
            submissions: 0,
            last_layer_metrics: wire::LayerMetrics {
                struct_size: wire::LayerMetrics::WIRE_SIZE as u32,
                ..Default::default()
            },
            submitted: SubmissionInventory::default(),
            memory: NativeGpuMemoryInventory::default(),
            pipelines: None,
            vectors: NativeDirectVectorCompiler::new(),
            vector_gpu: None,
            vector_buffers: storage::DrawBuffers::default(),
            vector_material: None,
            content_frames: Default::default(),
            group_frame: None,
            group: GroupCache::default(),
            group_masks: mask::GroupMaskCache::default(),
            masks: NativeMaskEngine::new(
                device,
                queue,
                format.texture_format(),
                u64::from(engine_flags),
            )?,
            clip: None,
            effects: effects::EffectCache::default(),
            advanced: advanced::AdvancedCache::default(),
            image: None,
            path_cache: NativeDirectPathCache::default(),
            path_engine: crate::native_scene::engine_resources::path::NativePathPageEngine::new(
                device,
            ),
            path_gpu: None,
            path_buffers: storage::DrawBuffers::default(),
            path_atlas_size: 1024,
            path_atlas_generation: 0,
            path_draw_invalid: false,
            glyphs: glyph::DirectGlyphState::new(device, queue),
        })
    }
    /// Borrow the actual WebGPU device owning the renderer.
    pub fn device(&self) -> &wgpu::Device {
        &self.device
    }
    /// Return the original attachment format admitted at creation.
    pub fn target_format(&self) -> NativeTargetFormat {
        self.format
    }
    /// Read cache raster limits from the actual live device.
    pub fn cache_raster_limits(&self) -> Result<wire::CacheRasterLimits, Error> {
        self.require_live()?;
        cache_raster_limits(&self.device)
    }

    /// Read the renderer's last actual queue submission receipt, when present.
    pub fn last_submission(&self) -> Result<Option<NativeSubmissionReceipt>, Error> {
        self.require_live()?;
        Ok(self.submitted.last())
    }

    /// Check completion of the supplied renderer-owned submission receipt.
    pub fn poll_submission(
        &mut self,
        receipt: &NativeSubmissionReceipt,
        wait: bool,
    ) -> Result<bool, Error> {
        self.require_live()?;
        self.submitted.poll(&self.device, receipt, wait)
    }

    /// Last submitted direct layer metrics remain queryable on the owner thread.
    pub fn layer_metrics(&self) -> Result<wire::LayerMetrics, Error> {
        if self.owner_thread != thread::current().id() {
            return Err(Error::ResourceDomain);
        }
        Ok(self.last_layer_metrics)
    }
    /// Adopt the calling thread after moving the idle renderer. Exclusive
    /// access prevents concurrent recording or submission during the handoff.
    pub fn adopt_owner_thread(&mut self) {
        self.owner_thread = thread::current().id();
    }
    /// Mark the actual direct renderer device terminal on its current owner thread.
    pub fn mark_device_lost(&mut self) -> Result<(), Error> {
        if self.owner_thread != thread::current().id() {
            return Err(Error::ResourceDomain);
        }
        self.lost = true;
        Ok(())
    }
    fn require_live(&self) -> Result<(), Error> {
        if self.lost || self.owner_thread != thread::current().id() {
            Err(Error::ResourceDomain)
        } else {
            Ok(())
        }
    }
    async fn initialize(&mut self) -> Result<(), Error> {
        if self.pipelines.is_none() {
            self.pipelines =
                Some(NativePipelineCache::new(&self.device, self.format.texture_format()).await?);
        }
        Ok(())
    }
    pub(crate) async fn prepare_frame(
        &mut self,
        frame: NativeDirectFrame,
        state: &NativeGpuDirectDrawState,
        target: NativeRenderAttachment,
        family: u32,
    ) -> Result<PreparedDirectFrame, Error> {
        frame.validate()?;
        let state = state.resolve_for_attachment(&target, frame.dpi_scale)?;
        self.require_live()?;
        if family == 1 || family == 2 {
            self.vectors.begin(if family == 1 {
                NativeDirectVectorFamily::Solid
            } else {
                NativeDirectVectorFamily::Analytic
            });
            self.vector_gpu = None;
        }
        if family == 3 {
            self.path_draw_invalid = true;
        }
        if target.device() != &self.device
            || target.format() != self.format
            || target.size() != frame.size
            || !(1..=6).contains(&family)
        {
            return Err(Error::ResourceDomain);
        }
        if frame
            .size
            .into_iter()
            .any(|v| v > self.device.limits().max_texture_dimension_2d)
        {
            return Err(Error::Capacity);
        }
        self.initialize().await?;
        let mut metrics = NativeDirectRenderMetrics {
            layer: self.group.reset_metrics(),
            ..Default::default()
        };
        metrics.frame.struct_size = wire::FrameMetrics::WIRE_SIZE as u32;
        let group = if group::uses_group(&state) {
            let bindings = FrameBindings::prepare(
                self.pipelines.as_ref().ok_or(Error::ResourceDomain)?,
                frame.uniforms()?,
                self.group_frame.as_ref(),
            )
            .await?;
            metrics.group_uniform_upload_bytes = bindings.upload;
            Some(
                self.prepare_group(frame, &state, family, &bindings, &mut metrics)
                    .await?,
            )
        } else {
            None
        };
        Ok(PreparedDirectFrame {
            frame,
            state,
            target,
            family,
            group,
            bindings: None,
            coverage_owner: None,
            metrics,
        })
    }
    async fn prepare_content_frame(&self, prepared: &mut PreparedDirectFrame) -> Result<(), Error> {
        let mut uniforms = prepared.frame.uniforms()?;
        let size = prepared.frame.size;
        if prepared.family == 5 && prepared.group.is_none() {
            uniforms.certify_root_glyph_coverage(size, [0.0, 0.0, size[0] as f32, size[1] as f32]);
        }
        let bindings = FrameBindings::prepare(
            self.pipelines.as_ref().ok_or(Error::ResourceDomain)?,
            uniforms,
            self.content_frames[content_frame_slot(prepared.family)].as_ref(),
        )
        .await?;
        prepared.metrics.frame.uniform_upload_bytes = bindings.upload;
        prepared.bindings = Some(bindings);
        Ok(())
    }
    /// Prepare and submit original native vector rendering to the actual attachment.
    pub async fn render_vector(
        &mut self,
        source: NativeDirectVectorSource,
        frame: NativeDirectFrame,
        state: &NativeGpuDirectDrawState,
        target: NativeRenderAttachment,
    ) -> Result<NativeDirectRenderMetrics, Error> {
        frame.validate()?;
        source.preflight_counts()?;
        self.require_live()?;
        let family = source.family();
        let mut prepared = self
            .prepare_frame(frame, state, target, family as u32)
            .await?;
        if prepared.content_cache_hit() {
            return self.submit_frame(prepared, None, None);
        }
        let packet = Arc::new(
            self.vectors
                .compile(&source, frame, prepared.state.opacity)?,
        );
        if family != NativeDirectVectorFamily::Solid && packet.vertices().is_empty() {
            prepared.metrics.frame.payload_hash = packet.payload_hash();
            return self.submit_frame(prepared, None, None);
        }
        self.prepare_content_frame(&mut prepared).await?;
        let mut buffers = self.vector_buffers.clone();
        let resources = Arc::new(
            PreparedVector::prepare(
                self.pipelines.as_mut().ok_or(Error::ResourceDomain)?,
                &self.queue,
                packet.clone(),
                prepared.bindings()?.clone(),
                self.vector_gpu.as_deref(),
                self.vector_material.as_ref(),
                &mut buffers,
            )
            .await?,
        );
        prepared.metrics.vertex_count = packet.vertices().len() as u32;
        prepared.metrics.index_count = packet.indices().len() as u32;
        prepared.metrics.frame.vertex_upload_bytes = resources.vertex_upload;
        prepared.metrics.frame.index_upload_bytes = resources.index_upload;
        prepared.metrics.frame.brush_upload_bytes = resources.brush_upload;
        prepared.metrics.frame.payload_hash = packet.payload_hash();
        let content = resources.content.clone();
        let result = self.submit_frame_with_uploads(prepared, Some(content), None, |queue| {
            resources.write(queue);
        })?;
        self.vector_buffers = buffers;
        if let Some(material) = &resources.material {
            self.vector_material = Some(material.clone());
        }
        self.vector_gpu = Some(resources);
        Ok(result)
    }
    pub(crate) fn submit_frame(
        &mut self,
        prepared: PreparedDirectFrame,
        content: Option<PreparedDirectContent>,
        coverage: Option<NativePathCoverageCommands>,
    ) -> Result<NativeDirectRenderMetrics, Error> {
        self.submit_frame_with_uploads(prepared, content, coverage, |_| {})
    }
    fn submit_frame_with_uploads(
        &mut self,
        prepared: PreparedDirectFrame,
        content: Option<PreparedDirectContent>,
        coverage: Option<NativePathCoverageCommands>,
        uploads: impl FnOnce(&wgpu::Queue),
    ) -> Result<NativeDirectRenderMetrics, Error> {
        self.require_live()?;
        let mut metrics = prepared.metrics;
        let (mut encoder, preceding) = if let Some(work) = coverage {
            (work.encoder, work.preceding)
        } else {
            (
                self.device
                    .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                        label: Some("Native direct original frame"),
                    }),
                Vec::new(),
            )
        };
        if !prepared.content_cache_hit() {
            let view = prepared
                .group
                .as_ref()
                .map_or(prepared.target.view(), |g| g.source().view());
            let clear = if prepared.group.is_some() {
                wgpu::Color::TRANSPARENT
            } else {
                color(prepared.frame.clear_color)
            };
            let mut pass = begin(&mut encoder, view, clear);
            if prepared.family == 5 && prepared.group.is_none() {
                pass.set_viewport(
                    0.0,
                    0.0,
                    prepared.frame.size[0] as f32,
                    prepared.frame.size[1] as f32,
                    0.0,
                    1.0,
                );
            }
            if let Some(content) = &content {
                if prepared.state.opacity != 0.0
                    && (prepared.group.is_some() || prepared.state.has_drawable_clip)
                {
                    if prepared.group.is_none() {
                        scissor(&mut pass, &prepared.state);
                    }
                    content.encode(&mut pass);
                    metrics.frame.draw_call_count = content.draw_count;
                }
            }
            drop(pass);
            metrics.render_passes += 1;
            metrics.content_passes = u32::from(prepared.group.is_some());
        }
        if let Some(group) = &prepared.group {
            group.encode(&mut encoder, &prepared, &mut metrics)?;
        }
        let commands = encoder.finish();
        self.submitted.reserve()?;
        let owner = Arc::new(SubmittedDirectFrame {
            target: prepared.target.clone(),
            frame: prepared.bindings.clone(),
            group: prepared.group.clone(),
            coverage: prepared.coverage_owner,
            content,
        });
        if let Some(bindings) = &prepared.bindings {
            bindings.write(&self.queue);
        }
        uploads(&self.queue);
        let submitted = preceding.len() as u64 + 1;
        for commands in preceding {
            self.queue.submit([commands]);
            self.submissions = self.submissions.wrapping_add(1);
        }
        if let Some(group) = &prepared.group {
            group.write(&self.queue);
        }
        let receipt = self.queue.submit([commands]);
        self.submissions = self.submissions.wrapping_add(1);
        self.submitted
            .record(&self.queue, receipt, &owner, submitted);
        crate::submission::retain_submitted(&self.queue, owner);
        self.submitted.finish_batch(&self.device);
        metrics.frame.submission_count = self.submissions;
        if let Some(group) = &prepared.group {
            self.commit_group(group, prepared.metrics.content_cache_hit);
            self.group_frame = Some(group.frame_bindings().clone());
        }
        if let Some(bindings) = &prepared.bindings {
            self.content_frames[content_frame_slot(prepared.family)] = Some(bindings.clone());
        }
        self.last_layer_metrics = metrics.layer;
        Ok(metrics)
    }
}
fn texture_bytes([width, height]: [u32; 2]) -> u64 {
    u64::from(width) * u64::from(height) * 4
}
fn content_frame_slot(family: u32) -> usize {
    match family {
        1 => 0,
        2..=4 => 1,
        5 => 2,
        6 => 3,
        _ => unreachable!("direct family was admitted before allocating frame resources"),
    }
}
fn color(c: wire::Color) -> wgpu::Color {
    wgpu::Color {
        r: f64::from(c.r),
        g: f64::from(c.g),
        b: f64::from(c.b),
        a: f64::from(c.a),
    }
}
fn begin<'a>(
    encoder: &'a mut wgpu::CommandEncoder,
    view: &'a wgpu::TextureView,
    clear: wgpu::Color,
) -> wgpu::RenderPass<'a> {
    encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
        label: Some("Native direct ordered attachment"),
        color_attachments: &[Some(wgpu::RenderPassColorAttachment {
            view,
            depth_slice: None,
            resolve_target: None,
            ops: wgpu::Operations {
                load: wgpu::LoadOp::Clear(clear),
                store: wgpu::StoreOp::Store,
            },
        })],
        ..Default::default()
    })
}
fn scissor(pass: &mut wgpu::RenderPass<'_>, state: &NativeResolvedDirectState<NativeImageTexture>) {
    if let Some([x, y, w, h]) = state.clip {
        if state.has_drawable_clip {
            pass.set_scissor_rect(x, y, w, h);
        }
    }
}
