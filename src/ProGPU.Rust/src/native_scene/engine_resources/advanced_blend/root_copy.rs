//! The original final isolated-root replacement, with an actual retained
//! destination attachment rather than an invented external texture view.
use super::gpu::{admit_quad, begin_pass, group_key};
use super::*;
use crate::native_scene::engine_gpu::{GpuMemoryOwner, NativeGpuMemoryInventory};
use crate::native_scene::{
    engine_gpu::{NativePipelineCache, NativeRenderAttachment},
    engine_resources::layers::{
        NativeLayerTargetId, PreparedNativeLayerComposite, PreparedNativeLayerTargets,
    },
};
/// Actual isolated-root replacement copy with its original source quad.
#[derive(Clone)]
pub struct PreparedNativeRootCopy {
    destination: NativeRenderAttachment,
    targets: PreparedNativeLayerTargets,
    composite: Arc<PreparedNativeLayerComposite>,
    first_vertex: u32,
    pipeline: wgpu::RenderPipeline,
    pipeline_created: bool,
}
impl PreparedNativeRootCopy {
    /// Prepare the final copy between exact source and presentation attachments.
    pub async fn prepare(
        pipelines: &mut NativePipelineCache,
        targets: &PreparedNativeLayerTargets,
        destination: NativeRenderAttachment,
        composite: Arc<PreparedNativeLayerComposite>,
        first_vertex: u32,
    ) -> Result<Self, Error> {
        let root = targets
            .target(NativeLayerTargetId::Root)
            .and_then(|t| t.color())
            .ok_or(Error::ResourceDomain)?;
        let frame = targets.composite_frame().ok_or(Error::ResourceDomain)?;
        if destination.device() != pipelines.device()
            || root.device() != pipelines.device()
            || composite.device() != pipelines.device()
            || destination.texture().format() != pipelines.target_format()
            || root.texture().format() != pipelines.target_format()
            || destination.size() != root.size()
            || destination.texture() == root.texture()
            || frame.material().device() != pipelines.device()
        {
            return Err(Error::ResourceDomain);
        }
        admit_quad(&composite, first_vertex)?;
        let (pipeline, hit) = pipelines.prepare(group_key(false, false, false)).await?;
        Ok(Self {
            destination,
            targets: targets.clone(),
            composite,
            first_vertex,
            pipeline,
            pipeline_created: !hit,
        })
    }
    /// Borrow the actual presentation attachment receiving the copy.
    pub fn destination(&self) -> &NativeRenderAttachment {
        &self.destination
    }
    /// Report whether preparation created a new copy pipeline.
    pub fn pipeline_created(&self) -> bool {
        self.pipeline_created
    }
    /// Encode the ordered isolated-root copy into the actual destination.
    pub fn encode(&self, encoder: &mut wgpu::CommandEncoder) -> Result<(), Error> {
        let root = self
            .targets
            .target(NativeLayerTargetId::Root)
            .and_then(|t| t.color())
            .ok_or(Error::ResourceDomain)?;
        let frame = self
            .targets
            .composite_frame()
            .ok_or(Error::ResourceDomain)?;
        let mut pass = begin_pass(
            encoder,
            self.destination.view(),
            wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
            "Native isolated root final replacement",
        );
        let [w, h] = root.size();
        pass.set_scissor_rect(0, 0, w, h);
        pass.set_pipeline(&self.pipeline);
        pass.set_bind_group(0, &frame.frame, &[]);
        pass.set_bind_group(1, root.linear_binding(), &[]);
        self.composite.encode_quad(&mut pass, self.first_vertex)
    }
    /// Retain both source and destination owners through actual queue completion.
    pub fn retain_submitted(&self, queue: &wgpu::Queue) {
        let owner = self.clone();
        crate::submission::retain_submitted(queue, owner);
    }
}

impl GpuMemoryOwner for PreparedNativeRootCopy {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.destination.visit_gpu_memory(inventory)?;
        self.targets.visit_gpu_memory(inventory)?;
        self.composite.visit_gpu_memory(inventory)
    }
}
