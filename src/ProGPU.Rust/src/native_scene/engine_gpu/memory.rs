//! Native logical resource accounting over the actual owned handle graph.
use crate::Error;
use std::{
    mem::size_of,
    sync::{
        Arc, Weak,
        atomic::{AtomicU64, Ordering},
    },
};

static NEXT_ID: AtomicU64 = AtomicU64::new(1);

/// A point-in-time inventory of retained ProGPU graphics resources. Texture
/// storage counts actual logical texels and does not include driver overhead.
#[derive(Clone, Debug, Default)]
pub struct NativeGpuMemorySnapshot {
    pub engine_id: u64,
    pub scene_id: u64,
    pub scene_generation: u64,
    /// Opaque receipt of the actual last submission issued by this renderer.
    pub submission: Option<wgpu::SubmissionIndex>,
    pub owned_buffer_count: u64,
    pub owned_buffer_bytes: u64,
    pub owned_texture_count: u64,
    pub owned_texture_bytes: u64,
    pub unquantified_texture_count: u64,
    pub borrowed_view_count: u64,
    pub retained_submission_batch_count: u64,
    pub inventory_storage_bytes: u64,
}

/// Reusable diagnostic scratch. Source executors can visit their actual owned
/// handles and borrowed view identities. Snapshot completion releases the
/// temporary references and retains only the scratch capacity.
pub struct NativeGpuMemoryInventory {
    id: u64,
    buffers: Vec<wgpu::Buffer>,
    textures: Vec<wgpu::Texture>,
    borrowed: Vec<wgpu::TextureView>,
}
impl Default for NativeGpuMemoryInventory {
    fn default() -> Self {
        Self {
            id: NEXT_ID.fetch_add(1, Ordering::Relaxed),
            buffers: Vec::new(),
            textures: Vec::new(),
            borrowed: Vec::new(),
        }
    }
}
impl NativeGpuMemoryInventory {
    /// Visit a buffer owned by this renderer or its retained execution graph.
    pub fn buffer(&mut self, value: &wgpu::Buffer) -> Result<(), Error> {
        add(&mut self.buffers, value)
    }
    /// Visit texture storage owned by the renderer, distinct from its views.
    pub fn texture(&mut self, value: &wgpu::Texture) -> Result<(), Error> {
        add(&mut self.textures, value)
    }
    /// Visit a non-owning source view by its real identity. Texture storage of
    /// externally selected sources stays in the source owner's domain.
    pub fn borrowed_view(&mut self, value: &wgpu::TextureView) -> Result<(), Error> {
        add(&mut self.borrowed, value)
    }
    pub(crate) fn snapshot(
        &mut self,
        scene_id: u64,
        scene_generation: u64,
        submission: Option<wgpu::SubmissionIndex>,
        collect: impl FnOnce(&mut Self) -> Result<u64, Error>,
    ) -> Result<NativeGpuMemorySnapshot, Error> {
        let result = collect(self)
            .and_then(|batches| self.summarize(scene_id, scene_generation, submission, batches));
        self.buffers.clear();
        self.textures.clear();
        self.borrowed.clear();
        result
    }
    fn summarize(
        &mut self,
        scene_id: u64,
        scene_generation: u64,
        submission: Option<wgpu::SubmissionIndex>,
        batches: u64,
    ) -> Result<NativeGpuMemorySnapshot, Error> {
        dedup(&mut self.buffers);
        dedup(&mut self.textures);
        dedup(&mut self.borrowed);
        let mut result = NativeGpuMemorySnapshot {
            engine_id: self.id,
            scene_id,
            scene_generation,
            submission,
            owned_buffer_count: self.buffers.len() as u64,
            owned_texture_count: self.textures.len() as u64,
            borrowed_view_count: self.borrowed.len() as u64,
            retained_submission_batch_count: batches,
            inventory_storage_bytes: scratch(&self.buffers)
                + scratch(&self.textures)
                + scratch(&self.borrowed),
            ..Default::default()
        };
        for buffer in &self.buffers {
            result.owned_buffer_bytes = result
                .owned_buffer_bytes
                .checked_add(buffer.size())
                .ok_or(Error::Capacity)?;
        }
        for texture in &self.textures {
            if let Some(size) = texture_bytes(texture) {
                result.owned_texture_bytes = result
                    .owned_texture_bytes
                    .checked_add(size)
                    .ok_or(Error::Capacity)?;
            } else {
                result.unquantified_texture_count += 1;
            }
        }
        Ok(result)
    }
}

pub(crate) trait GpuMemoryOwner {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error>;
}
impl GpuMemoryOwner for wgpu::Buffer {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.buffer(self)
    }
}
impl GpuMemoryOwner for wgpu::Texture {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.texture(self)
    }
}
impl<T: GpuMemoryOwner + ?Sized> GpuMemoryOwner for Arc<T> {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        (**self).visit_gpu_memory(inventory)
    }
}
impl<T: GpuMemoryOwner> GpuMemoryOwner for Option<T> {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        if let Some(owner) = self {
            owner.visit_gpu_memory(inventory)?;
        }
        Ok(())
    }
}
impl<T: GpuMemoryOwner> GpuMemoryOwner for [T] {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        for owner in self {
            owner.visit_gpu_memory(inventory)?;
        }
        Ok(())
    }
}

/// Diagnostics hold only weak references. The actual completion retirements
/// determine which batches are still live, independently of cache replacement.
pub(crate) struct SubmissionInventory<T> {
    live: Vec<Weak<T>>,
    last: Option<wgpu::SubmissionIndex>,
}
impl<T> Default for SubmissionInventory<T> {
    fn default() -> Self {
        Self {
            live: Vec::new(),
            last: None,
        }
    }
}
impl<T: GpuMemoryOwner> SubmissionInventory<T> {
    pub fn reserve(&mut self) -> Result<(), Error> {
        self.live.retain(|entry| entry.strong_count() != 0);
        self.live.try_reserve(1).map_err(|_| Error::Capacity)
    }
    pub fn record(&mut self, receipt: wgpu::SubmissionIndex, owner: &Arc<T>) {
        self.observe(receipt);
        self.live.push(Arc::downgrade(owner));
    }
    pub fn observe(&mut self, receipt: wgpu::SubmissionIndex) {
        self.last = Some(receipt);
    }
    pub fn last(&self) -> Option<wgpu::SubmissionIndex> {
        self.last.clone()
    }
    pub fn visit(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<u64, Error> {
        let mut count = 0;
        for entry in &self.live {
            if let Some(owner) = entry.upgrade() {
                owner.visit_gpu_memory(inventory)?;
                count += 1;
            }
        }
        Ok(count)
    }
}

fn add<T: Clone>(list: &mut Vec<T>, entry: &T) -> Result<(), Error> {
    list.try_reserve(1).map_err(|_| Error::Capacity)?;
    list.push(entry.clone());
    Ok(())
}
fn dedup<T: Ord>(list: &mut Vec<T>) {
    list.sort_unstable();
    list.dedup();
}
fn scratch<T>(list: &Vec<T>) -> u64 {
    list.capacity() as u64 * size_of::<T>() as u64
}
fn texture_bytes(texture: &wgpu::Texture) -> Option<u64> {
    use wgpu::TextureFormat::*;
    let bytes = match texture.format() {
        R8Unorm => 1,
        Rgba8Unorm | Rgba8UnormSrgb | Bgra8Unorm | Bgra8UnormSrgb => 4,
        Rgba32Uint => 16,
        _ => return None,
    };
    let size = texture.size();
    let (mut width, mut height, mut depth) = (size.width, size.height, size.depth_or_array_layers);
    let levels = texture.mip_level_count();
    let samples = texture.sample_count();
    if width == 0 || height == 0 || depth == 0 || samples == 0 || !(1..=32).contains(&levels) {
        return None;
    }
    let volume = texture.dimension() == wgpu::TextureDimension::D3;
    let mut total = 0u64;
    for _ in 0..levels {
        let level = u64::from(width)
            .checked_mul(u64::from(height))?
            .checked_mul(u64::from(depth))?
            .checked_mul(u64::from(samples))?
            .checked_mul(bytes)?;
        total = total.checked_add(level)?;
        width = (width / 2).max(1);
        height = (height / 2).max(1);
        if volume {
            depth = (depth / 2).max(1);
        }
    }
    Some(total)
}
