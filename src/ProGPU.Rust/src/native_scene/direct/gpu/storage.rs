//! Original reusable direct renderer buffer capacities and submitted owners.
use super::*;

const MAX_DRAW_BUFFER: u64 = 256 * 1024 * 1024;
const INITIAL_VERTEX: u64 = 64 * 1024;
const INITIAL_INDEX: u64 = 16 * 1024;
const INITIAL_BRUSH: u64 = 64 * 256;

#[derive(Clone, Default)]
pub(super) struct DrawBuffers {
    vertex: Option<wgpu::Buffer>,
    index: Option<wgpu::Buffer>,
}
impl DrawBuffers {
    pub fn prepare(
        &mut self,
        device: &wgpu::Device,
        vertex_bytes: u64,
        index_bytes: Option<u64>,
    ) -> Result<(wgpu::Buffer, Option<wgpu::Buffer>), Error> {
        let maximum = device.limits().max_buffer_size.min(MAX_DRAW_BUFFER);
        let vertex = ensure_draw_buffer(
            device,
            self.vertex.as_ref(),
            vertex_bytes,
            INITIAL_VERTEX,
            maximum,
            wgpu::BufferUsages::VERTEX,
            "Native direct retained vertex buffer",
        )?;
        let index = index_bytes
            .map(|bytes| {
                ensure_draw_buffer(
                    device,
                    self.index.as_ref(),
                    bytes,
                    INITIAL_INDEX,
                    maximum,
                    wgpu::BufferUsages::INDEX,
                    "Native direct retained index buffer",
                )
            })
            .transpose()?;
        self.vertex = Some(vertex.clone());
        if let Some(buffer) = &index {
            self.index = Some(buffer.clone());
        }
        Ok((vertex, index))
    }
}

pub(super) fn uniform_buffer(
    device: &wgpu::Device,
    label: &'static str,
    size: u64,
) -> wgpu::Buffer {
    create(device, label, size, wgpu::BufferUsages::UNIFORM)
}

pub(super) fn brush_buffer(
    device: &wgpu::Device,
    previous: Option<&wgpu::Buffer>,
    bytes: u64,
) -> Result<wgpu::Buffer, Error> {
    let limits = device.limits();
    let maximum = limits
        .max_buffer_size
        .min(limits.max_storage_buffer_binding_size);
    let bytes = bytes.max(256);
    if let Some(previous) = previous.filter(|buffer| buffer.size() >= bytes) {
        return Ok(previous.clone());
    }
    let mut capacity = previous.map_or(INITIAL_BRUSH, |b| INITIAL_BRUSH.max(b.size()));
    while capacity < bytes {
        capacity = capacity.checked_mul(2).ok_or(Error::Capacity)?;
    }
    if capacity > maximum {
        return Err(Error::Capacity);
    }
    Ok(create(
        device,
        "Native direct retained brushes",
        capacity,
        wgpu::BufferUsages::STORAGE,
    ))
}

fn ensure_draw_buffer(
    device: &wgpu::Device,
    old: Option<&wgpu::Buffer>,
    bytes: u64,
    initial: u64,
    maximum: u64,
    usage: wgpu::BufferUsages,
    label: &'static str,
) -> Result<wgpu::Buffer, Error> {
    if maximum == 0 || bytes > maximum {
        return Err(Error::Capacity);
    }
    if let Some(old) = old.filter(|buffer| buffer.size() >= bytes) {
        return Ok(old.clone());
    }
    let mut capacity = initial.min(maximum).max(old.map_or(0, wgpu::Buffer::size));
    while capacity < bytes {
        capacity = if capacity > maximum / 2 {
            maximum
        } else {
            capacity * 2
        };
    }
    Ok(create(device, label, capacity, usage))
}

fn create(
    device: &wgpu::Device,
    label: &'static str,
    size: u64,
    usage: wgpu::BufferUsages,
) -> wgpu::Buffer {
    device.create_buffer(&wgpu::BufferDescriptor {
        label: Some(label),
        size,
        usage: usage | wgpu::BufferUsages::COPY_DST,
        mapped_at_creation: false,
    })
}

impl GpuMemoryOwner for DrawBuffers {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.vertex.visit_gpu_memory(inventory)?;
        self.index.visit_gpu_memory(inventory)
    }
}
