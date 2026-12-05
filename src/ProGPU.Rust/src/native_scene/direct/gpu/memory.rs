//! Direct-frame resource snapshots and actual pending submission owners.
use super::*;
use crate::native_scene::engine_gpu::NativeGpuMemorySnapshot;

pub(super) struct SubmittedDirectFrame {
    pub target: NativeRenderAttachment,
    pub frame: Option<Arc<FrameBindings>>,
    pub group: Option<GpuOwner<PreparedGroup>>,
    pub coverage: Option<Arc<dyn DirectOwner>>,
    pub content: Option<PreparedDirectContent>,
}

impl GpuMemoryOwner for SubmittedDirectFrame {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.target.visit_gpu_memory(inventory)?;
        self.frame.visit_gpu_memory(inventory)?;
        self.group.visit_gpu_memory(inventory)?;
        self.coverage.visit_gpu_memory(inventory)?;
        self.content.visit_gpu_memory(inventory)
    }
}

impl NativeDirectRenderer {
    /// Visit the direct renderer's cached and pending allocations. The direct
    /// API has no scene or generation identifiers, so those fields are zero.
    pub fn gpu_memory_snapshot(&mut self) -> Result<NativeGpuMemorySnapshot, Error> {
        self.require_live()?;
        self.memory
            .snapshot(0, 0, self.submitted.last(), |inventory| {
                self.vector_gpu.visit_gpu_memory(inventory)?;
                self.vector_buffers.visit_gpu_memory(inventory)?;
                self.vector_material.visit_gpu_memory(inventory)?;
                self.content_frames.as_slice().visit_gpu_memory(inventory)?;
                self.group_frame.visit_gpu_memory(inventory)?;
                self.group.visit_gpu_memory(inventory)?;
                self.group_masks.visit_gpu_memory(inventory)?;
                self.masks.visit_gpu_memory(inventory)?;
                self.clip.visit_gpu_memory(inventory)?;
                self.effects.visit_gpu_memory(inventory)?;
                self.advanced.visit_gpu_memory(inventory)?;
                self.image.visit_gpu_memory(inventory)?;
                self.path_gpu.visit_gpu_memory(inventory)?;
                self.path_buffers.visit_gpu_memory(inventory)?;
                self.glyphs.visit_gpu_memory(inventory)?;
                self.submitted.visit(inventory)
            })
    }
}
