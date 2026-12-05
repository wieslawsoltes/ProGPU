//! Original page/slot layout for immutable prepared single analytic masks.
use super::*;
use std::{num::NonZeroU64, sync::Mutex};

const STRIDE: usize = 256;
const SLOTS_PER_PAGE: usize = 256;
const PAGE_BYTES: usize = STRIDE * SLOTS_PER_PAGE;
const UNIFORM_BYTES: usize = 96;

/// A slot is returned only after every prepared or submitted owner drops it.
/// Reserve space for all possible returns when making a page, so Drop allocates
/// nothing and never calls WebGPU or touches the engine's render state.
pub(super) struct SlotLease {
    index: u32,
    returned: Arc<Mutex<Vec<u32>>>,
}
impl SlotLease {
    fn page(&self) -> usize {
        self.index as usize / SLOTS_PER_PAGE
    }
    fn local(&self) -> usize {
        self.index as usize % SLOTS_PER_PAGE
    }
    pub fn offset(&self) -> u64 {
        (self.local() * STRIDE) as u64
    }
}
impl Drop for SlotLease {
    fn drop(&mut self) {
        self.returned
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .push(self.index);
    }
}

struct Page {
    staged: Vec<u8>,
    first: usize,
    end: usize,
    buffer: Option<wgpu::Buffer>,
    bindings: [Option<wgpu::BindGroup>; SLOTS_PER_PAGE],
}
impl Page {
    fn new() -> Result<Self, Error> {
        let mut staged = Vec::new();
        staged
            .try_reserve_exact(PAGE_BYTES)
            .map_err(|_| Error::Capacity)?;
        staged.resize(PAGE_BYTES, 0);
        Ok(Self {
            staged,
            first: SLOTS_PER_PAGE,
            end: 0,
            buffer: None,
            bindings: std::array::from_fn(|_| None),
        })
    }
    fn stage(&mut self, local: usize, bytes: &[u8; UNIFORM_BYTES]) {
        let start = local * STRIDE;
        self.staged[start..start + UNIFORM_BYTES].copy_from_slice(bytes);
        self.staged[start + UNIFORM_BYTES..start + STRIDE].fill(0);
        self.first = self.first.min(local);
        self.end = self.end.max(local + 1);
    }
}

#[derive(Default)]
pub(crate) struct MaskUniformSlots {
    pages: Vec<Page>,
    free: Vec<u32>,
    returned: Arc<Mutex<Vec<u32>>>,
}
pub(super) struct PreparedSlot {
    pub buffer: wgpu::Buffer,
    pub binding: wgpu::BindGroup,
    pub lease: SlotLease,
    pub new_page: bool,
    pub new_binding: bool,
}
impl MaskUniformSlots {
    /// The frame boundary is the earliest reuse point, independently of when a
    /// submitted owner becomes eligible for retirement.
    pub fn recycle(&mut self) {
        let mut returned = self.returned.lock().unwrap_or_else(|e| e.into_inner());
        if !returned.is_empty() {
            self.free.append(&mut returned);
            self.free.sort_unstable_by(|a, b| b.cmp(a));
        }
    }
    fn take(&mut self) -> Result<SlotLease, Error> {
        if self.free.is_empty() {
            let first = self
                .pages
                .len()
                .checked_mul(SLOTS_PER_PAGE)
                .ok_or(Error::Capacity)?;
            let end = first
                .checked_add(SLOTS_PER_PAGE)
                .filter(|n| *n <= u32::MAX as usize)
                .ok_or(Error::Capacity)?;
            self.pages.try_reserve(1).map_err(|_| Error::Capacity)?;
            self.free.try_reserve(end).map_err(|_| Error::Capacity)?;
            {
                let mut returned = self.returned.lock().unwrap_or_else(|e| e.into_inner());
                let extra = end - returned.len();
                returned.try_reserve(extra).map_err(|_| Error::Capacity)?;
            }
            self.pages.push(Page::new()?);
            self.free.extend((first as u32..end as u32).rev());
        }
        Ok(SlotLease {
            index: self.free.pop().ok_or(Error::ResourceDomain)?,
            returned: self.returned.clone(),
        })
    }
    pub(super) async fn prepare(
        &mut self,
        device: &wgpu::Device,
        layout: &wgpu::BindGroupLayout,
        source: &NativeImageTexture,
        sampler: &wgpu::Sampler,
        bytes: &[u8; UNIFORM_BYTES],
    ) -> Result<PreparedSlot, Error> {
        let limits = device.limits();
        if limits.max_buffer_size < PAGE_BYTES as u64
            || limits.min_uniform_buffer_offset_alignment > STRIDE as u32
        {
            return Err(Error::Capacity);
        }
        let lease = self.take()?;
        let local = lease.local();
        let page = &mut self.pages[lease.page()];
        if let (Some(buffer), Some(binding)) = (&page.buffer, &page.bindings[local]) {
            let buffer = buffer.clone();
            let binding = binding.clone();
            page.stage(local, bytes);
            return Ok(PreparedSlot {
                buffer,
                binding,
                lease,
                new_page: false,
                new_binding: false,
            });
        }
        let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
        let new_page = page.buffer.is_none();
        let buffer = page.buffer.clone().unwrap_or_else(|| {
            device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("Native analytic mask uniform page"),
                size: PAGE_BYTES as u64,
                usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            })
        });
        let binding = layout::bind(
            device,
            layout,
            &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::Sampler(sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::TextureView(source.view()),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                        buffer: &buffer,
                        offset: lease.offset(),
                        size: NonZeroU64::new(UNIFORM_BYTES as u64),
                    }),
                },
            ],
        );
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        page.buffer = Some(buffer.clone());
        page.bindings[local] = Some(binding.clone());
        page.stage(local, bytes);
        Ok(PreparedSlot {
            buffer,
            binding,
            lease,
            new_page,
            new_binding: true,
        })
    }
    /// One actual write per nonempty dirty range. This executes once the complete
    /// candidate is encoded, before any command that reads the staged slots.
    pub fn flush(&mut self, queue: &wgpu::Queue) -> (u64, u64) {
        let mut bytes = 0;
        let mut writes = 0;
        for page in &mut self.pages {
            if page.end <= page.first {
                continue;
            }
            let buffer = page
                .buffer
                .as_ref()
                .expect("only a realized page can stage a slot");
            let offset = page.first * STRIDE;
            let staged = &page.staged[offset..page.end * STRIDE];
            queue.write_buffer(buffer, offset as u64, staged);
            bytes += staged.len() as u64;
            writes += 1;
            page.first = SLOTS_PER_PAGE;
            page.end = 0;
        }
        (bytes, writes)
    }
}

impl GpuMemoryOwner for MaskUniformSlots {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        for page in &self.pages {
            page.buffer.visit_gpu_memory(inventory)?;
        }
        Ok(())
    }
}
