//! Immutable original layer-quad GPU page and native content reuse key.
use super::*;
use crate::native_scene::engine_gpu::{GpuMemoryOwner, NativeGpuMemoryInventory};
/// Actual upload and buffer allocation work for the native layer quad page.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeLayerCompositeMetrics {
    /// Number of layer quad vertex bytes uploaded.
    pub vertex_upload_bytes: u64,
    /// Number of shared quad index bytes uploaded.
    pub index_upload_bytes: u64,
    /// Capacity in bytes of the actual owned layer geometry buffers.
    pub allocated_bytes: u64,
    /// Number of actual layer geometry buffer allocations.
    pub buffer_allocations: u64,
}
/// Immutable layer quad geometry and its actual GPU buffers.
#[derive(Clone)]
pub struct PreparedNativeLayerComposite {
    device: wgpu::Device,
    vertices: Arc<[VectorVertex]>,
    buffer: wgpu::Buffer,
    indices: wgpu::Buffer,
    hash: u64,
    capacity: u64,
    metrics: NativeLayerCompositeMetrics,
}
/// Device-owned native layer composite geometry and reuse state.
pub struct NativeLayerCompositeEngine {
    device: wgpu::Device,
    queue: wgpu::Queue,
    cache: Option<PreparedNativeLayerComposite>,
    indices: Option<wgpu::Buffer>,
    capacity: u64,
}
impl NativeLayerCompositeEngine {
    /// Start layer quad preparation for the actual device and queue.
    pub fn new(device: &wgpu::Device, queue: &wgpu::Queue) -> Self {
        Self {
            device: device.clone(),
            queue: queue.clone(),
            cache: None,
            indices: None,
            capacity: 0,
        }
    }
    /// Retire the current quad page lookup owner.
    pub fn clear_cache(&mut self) {
        self.cache = None;
    }
    /// Bound the complete packed geometry inventory against the device limits.
    pub fn preflight(&self, vertices: &[VectorVertex]) -> Result<u64, Error> {
        if vertices.is_empty()
            || !vertices.len().is_multiple_of(4)
            || vertices.len() > u32::MAX as usize
        {
            return Err(Error::InvalidInput);
        }
        let bytes = (vertices.len() as u64)
            .checked_mul(56)
            .ok_or(Error::Capacity)?;
        capacity(
            self.capacity,
            bytes,
            256,
            self.device.limits().max_buffer_size,
        )
    }
    /// Prepare an immutable native layer quad page or reuse the matching generation.
    pub async fn prepare(
        &mut self,
        vertices: Arc<[VectorVertex]>,
    ) -> Result<PreparedNativeLayerComposite, Error> {
        let capacity = self.preflight(&vertices)?;
        let data = bytemuck::cast_slice(&vertices);
        let hash = crate::native_scene::identity::append_content_u32s(
            crate::native_scene::identity::CONTENT_HASH_SEED,
            bytemuck::cast_slice(&vertices),
        );
        if let Some(old) = &self.cache
            && old.hash == hash
            && old.vertices.len() == vertices.len()
        {
            let mut result = old.clone();
            result.vertices = vertices;
            result.metrics = Default::default();
            return Ok(result);
        }
        let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
        let buffer = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("Native immutable layer composite vertices"),
            size: capacity,
            usage: wgpu::BufferUsages::VERTEX | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        self.queue.write_buffer(&buffer, 0, data);
        let mut metrics = NativeLayerCompositeMetrics {
            vertex_upload_bytes: data.len() as u64,
            allocated_bytes: capacity,
            buffer_allocations: 1,
            ..Default::default()
        };
        let indices = if let Some(indices) = &self.indices {
            indices.clone()
        } else {
            let indices = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("Native layer shared quad indices"),
                size: 24,
                usage: wgpu::BufferUsages::INDEX | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            });
            self.queue
                .write_buffer(&indices, 0, bytemuck::cast_slice(&[0u32, 1, 2, 0, 2, 3]));
            metrics.index_upload_bytes = 24;
            metrics.allocated_bytes += 24;
            metrics.buffer_allocations += 1;
            indices
        };
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        let result = PreparedNativeLayerComposite {
            device: self.device.clone(),
            vertices,
            buffer,
            indices: indices.clone(),
            hash,
            capacity,
            metrics,
        };
        self.capacity = capacity;
        self.indices = Some(indices);
        self.cache = Some(result.clone());
        Ok(result)
    }
}
impl PreparedNativeLayerComposite {
    /// Borrow the actual device owning this prepared layer quad page.
    pub fn device(&self) -> &wgpu::Device {
        &self.device
    }
    /// Borrow original packed layer vertices in source order.
    pub fn vertices(&self) -> &[VectorVertex] {
        &self.vertices
    }
    /// Borrow the actual packed layer vertex buffer.
    pub fn buffer(&self) -> &wgpu::Buffer {
        &self.buffer
    }
    /// Borrow the actual shared six-index layer quad buffer.
    pub fn indices(&self) -> &wgpu::Buffer {
        &self.indices
    }
    /// Return the prepared vertex buffer capacity in bytes.
    pub fn capacity(&self) -> u64 {
        self.capacity
    }
    /// Return actual upload and allocation counters for this page.
    pub fn metrics(&self) -> NativeLayerCompositeMetrics {
        self.metrics
    }
    /// Encode one original quad by binding its exact vertex slice.
    pub fn encode_quad<'a>(
        &'a self,
        pass: &mut wgpu::RenderPass<'a>,
        first_vertex: u32,
    ) -> Result<(), Error> {
        if !first_vertex.is_multiple_of(4)
            || first_vertex as usize + 4 > self.vertices.len()
            || first_vertex > i32::MAX as u32
        {
            return Err(Error::InvalidInput);
        }
        pass.set_vertex_buffer(0, self.buffer.slice(..));
        pass.set_index_buffer(self.indices.slice(..), wgpu::IndexFormat::Uint32);
        pass.draw_indexed(0..6, first_vertex as i32, 0..1);
        Ok(())
    }
    /// Retain actual geometry buffers and source records until queue completion.
    pub fn retain_submitted(&self, queue: &wgpu::Queue) {
        let owner = self.clone();
        crate::submission::retain_submitted(queue, owner);
    }
}
fn capacity(current: u64, required: u64, initial: u64, maximum: u64) -> Result<u64, Error> {
    if maximum == 0 || required > maximum || current > maximum {
        return Err(Error::Capacity);
    }
    let mut capacity = initial.max(1).min(maximum).max(current);
    while capacity < required {
        capacity = if capacity > maximum / 2 {
            maximum
        } else {
            capacity * 2
        };
    }
    Ok(capacity)
}

impl GpuMemoryOwner for NativeLayerCompositeEngine {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.cache.visit_gpu_memory(inventory)?;
        self.indices.visit_gpu_memory(inventory)
    }
}
impl GpuMemoryOwner for PreparedNativeLayerComposite {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.buffer(&self.buffer)?;
        inventory.buffer(&self.indices)
    }
}
