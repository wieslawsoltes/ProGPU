//! Native logical resource accounting over the actual owned handle graph.
use crate::Error;
// Private GPU generations retire on the browser executor or on the native queue callback.
#[cfg(target_arch = "wasm32")]
pub(crate) use std::rc::Rc as GpuOwner;
#[cfg(target_arch = "wasm32")]
use std::rc::Weak as WeakGpuOwner;
#[cfg(not(target_arch = "wasm32"))]
pub(crate) use std::sync::Arc as GpuOwner;
#[cfg(not(target_arch = "wasm32"))]
use std::sync::{Weak as WeakGpuOwner, atomic::AtomicBool};
use std::{
    mem::size_of,
    sync::{
        Arc,
        atomic::{AtomicU64, Ordering},
    },
};

static NEXT_ID: AtomicU64 = AtomicU64::new(1);

/// A point-in-time inventory of retained ProGPU graphics resources. Texture
/// storage counts actual logical texels and does not include driver overhead.
#[derive(Clone, Debug, Default)]
pub struct NativeGpuMemorySnapshot {
    /// Stable identity of the renderer producing this snapshot.
    pub engine_id: u64,
    /// Identity of the currently retained CPU scene, if installed.
    pub scene_id: u64,
    /// Generation of the currently retained CPU scene, if installed.
    pub scene_generation: u64,
    /// Opaque receipt of the actual last submission issued by this renderer.
    pub submission: Option<NativeSubmissionReceipt>,
    /// Number of distinct owned live GPU buffers visited.
    pub owned_buffer_count: u64,
    /// Allocated bytes across distinct owned live GPU buffers.
    pub owned_buffer_bytes: u64,
    /// Number of distinct owned live GPU textures visited.
    pub owned_texture_count: u64,
    /// Logical storage bytes across quantified owned live textures.
    pub owned_texture_bytes: u64,
    /// Number of retained textures without a supported byte estimate.
    pub unquantified_texture_count: u64,
    /// Number of distinct borrowed external views.
    pub borrowed_view_count: u64,
    /// Number of actual submission batches whose resources are still retained.
    pub retained_submission_batch_count: u64,
    /// Retained capacity of the reusable CPU diagnostic inventory in bytes.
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
        submission: Option<NativeSubmissionReceipt>,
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
        submission: Option<NativeSubmissionReceipt>,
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
#[cfg(target_arch = "wasm32")]
impl<T: GpuMemoryOwner + ?Sized> GpuMemoryOwner for GpuOwner<T> {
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

/// Opaque receipt of the actual queue submission and its renderer domain.
#[derive(Clone, Debug)]
pub struct NativeSubmissionReceipt {
    index: Option<wgpu::SubmissionIndex>,
    domain: Arc<()>,
    #[cfg(not(target_arch = "wasm32"))]
    signaled: Arc<AtomicBool>,
}
impl NativeSubmissionReceipt {
    /// Borrow the original opaque WebGPU queue submission index.
    pub fn index(&self) -> Option<&wgpu::SubmissionIndex> {
        self.index.as_ref()
    }

    #[cfg(not(target_arch = "wasm32"))]
    fn completed(&self) -> bool {
        self.signaled.load(Ordering::Acquire)
    }
}

/// Diagnostics hold only weak references. The actual completion retirements
/// determine which batches are still live, independently of cache replacement.
pub(crate) struct SubmissionInventory<T> {
    live: Vec<WeakGpuOwner<T>>,
    domain: Arc<()>,
    last: Option<NativeSubmissionReceipt>,
    #[cfg(not(target_arch = "wasm32"))]
    submitted: u64,
    #[cfg(not(target_arch = "wasm32"))]
    retired: u64,
    #[cfg(not(target_arch = "wasm32"))]
    polled: u64,
}
impl<T> Default for SubmissionInventory<T> {
    fn default() -> Self {
        Self {
            live: Vec::new(),
            domain: Arc::new(()),
            last: None,
            #[cfg(not(target_arch = "wasm32"))]
            submitted: 0,
            #[cfg(not(target_arch = "wasm32"))]
            retired: 0,
            #[cfg(not(target_arch = "wasm32"))]
            polled: 0,
        }
    }
}
impl<T: GpuMemoryOwner> SubmissionInventory<T> {
    pub fn reserve(&mut self) -> Result<(), Error> {
        self.live.retain(|entry| entry.strong_count() != 0);
        self.live.try_reserve(1).map_err(|_| Error::Capacity)
    }
    pub fn record(
        &mut self,
        queue: &wgpu::Queue,
        receipt: Option<wgpu::SubmissionIndex>,
        owner: &GpuOwner<T>,
        count: u64,
    ) {
        self.observe(queue, receipt, count);
        self.live.push(GpuOwner::downgrade(owner));
    }
    pub fn observe(
        &mut self,
        _queue: &wgpu::Queue,
        index: Option<wgpu::SubmissionIndex>,
        _count: u64,
    ) {
        #[cfg(not(target_arch = "wasm32"))]
        let signaled = {
            self.submitted = self.submitted.wrapping_add(_count);
            let signaled = Arc::new(AtomicBool::new(false));
            let callback = signaled.clone();
            _queue.on_submitted_work_done(move || callback.store(true, Ordering::Release));
            signaled
        };
        self.last = Some(NativeSubmissionReceipt {
            index,
            domain: self.domain.clone(),
            #[cfg(not(target_arch = "wasm32"))]
            signaled,
        });
    }
    pub fn last(&self) -> Option<NativeSubmissionReceipt> {
        self.last.clone()
    }
    /// Drive the original periodic poll and deferred-work drain at submitted
    /// batch boundaries. Retirement observes a callback from actual progress.
    pub fn finish_batch(&mut self, _device: &wgpu::Device) {
        #[cfg(not(target_arch = "wasm32"))]
        {
            const POLL_INTERVAL: u64 = 8;
            const MAX_DEFERRED: u64 = 64;
            let wait = self.submitted.wrapping_sub(self.retired) >= MAX_DEFERRED;
            if wait || self.submitted.wrapping_sub(self.polled) >= POLL_INTERVAL {
                self.polled = self.submitted;
                if let Some(last) = self.last.as_ref()
                    && poll_receipt(_device, last, wait).unwrap_or(false)
                {
                    self.retired = self.submitted;
                }
            }
        }
    }
    pub fn poll(
        &mut self,
        _device: &wgpu::Device,
        receipt: &NativeSubmissionReceipt,
        _wait: bool,
    ) -> Result<bool, Error> {
        if !Arc::ptr_eq(&self.domain, &receipt.domain) {
            return Err(Error::InvalidInput);
        }
        #[cfg(target_arch = "wasm32")]
        return Ok(false);
        #[cfg(not(target_arch = "wasm32"))]
        {
            let done = poll_receipt(_device, receipt, _wait)?;
            if done && self.last.as_ref().is_some_and(|last| last.completed()) {
                self.retired = self.submitted;
                self.live.retain(|entry| entry.strong_count() != 0);
            }
            Ok(done)
        }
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

#[cfg(not(target_arch = "wasm32"))]
fn poll_receipt(
    device: &wgpu::Device,
    receipt: &NativeSubmissionReceipt,
    wait: bool,
) -> Result<bool, Error> {
    while !receipt.completed() {
        device
            .poll(wgpu::PollType::Poll)
            .map_err(|_| Error::ResourceDomain)?;
        if !wait || receipt.completed() {
            break;
        }
        std::thread::sleep(std::time::Duration::from_millis(1));
    }
    Ok(receipt.completed())
}

pub(crate) fn cache_raster_limits(
    device: &wgpu::Device,
) -> Result<super::wire::CacheRasterLimits, Error> {
    use super::wire::CacheRasterLimits;
    let maximum = device.limits().max_texture_dimension_2d;
    if maximum == 0 || maximum == u32::MAX {
        return Err(Error::UnsupportedExecution);
    }
    Ok(CacheRasterLimits {
        struct_size: CacheRasterLimits::WIRE_SIZE as u32,
        version: 1,
        maximum_texture_width: maximum,
        maximum_texture_height: maximum,
    })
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
