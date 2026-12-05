use super::*;
use crate::{mask::MaskUniforms, native_scene::engine_resources::NativeImageTexture};
use wgpu::util::DeviceExt;
mod slots;
pub(crate) use slots::MaskUniformSlots;

/// The already resolved original sampled/analytic mask and optional three-record
/// chain. This binding preserves actual source views and uniform bytes; source
/// policy and physical-frame admission belong to the owning mask producer.
pub struct NativeMaskBinding {
    pub(super) device: wgpu::Device,
    pub(super) binding: wgpu::BindGroup,
    pub(super) chained: bool,
    source: NativeImageTexture,
    primary: wgpu::Buffer,
    chain: Option<wgpu::Buffer>,
    slot: Option<slots::SlotLease>,
}
impl NativeMaskBinding {
    /// Borrow the device owning this mask binding.
    pub fn device(&self) -> &wgpu::Device {
        &self.device
    }
    /// Borrow the actual WebGPU bind group consumed by the draw.
    pub fn bind_group(&self) -> &wgpu::BindGroup {
        &self.binding
    }
    /// Return the sampled or analytic-chain pipeline variant.
    pub fn mode(&self) -> NativeMaskMode {
        if self.chained {
            NativeMaskMode::Chain
        } else {
            NativeMaskMode::Sampled
        }
    }
    /// Borrow the actual mask texture and source lease.
    pub fn source(&self) -> &NativeImageTexture {
        &self.source
    }
    /// Borrow the primary uniform buffer and optional independent chain buffer.
    pub fn uniform_buffers(&self) -> (&wgpu::Buffer, Option<&wgpu::Buffer>) {
        (&self.primary, self.chain.as_ref())
    }
    /// Byte offset of the primary record in its backing uniform buffer.
    pub fn primary_uniform_offset(&self) -> u64 {
        self.slot.as_ref().map_or(0, slots::SlotLease::offset)
    }
    /// Number of source-accounted uniform bytes for these mask records.
    pub fn upload_bytes(&self) -> u64 {
        if self.chained { 384 } else { 96 }
    }
    /// Prepare a sampled or chain binding from exact admitted source records.
    pub async fn prepare(
        pipelines: &NativePipelineCache,
        source: NativeImageTexture,
        sampler: &wgpu::Sampler,
        primary: MaskUniforms,
        chain: Option<[MaskUniforms; 3]>,
    ) -> Result<Self, Error> {
        let device = pipelines.device();
        if device != source.device() {
            return Err(Error::ResourceDomain);
        }
        let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
        let make = |label, contents: &[u8]| {
            device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some(label),
                contents,
                usage: wgpu::BufferUsages::UNIFORM,
            })
        };
        let primary = make("Native immutable primary mask frame", &mask_bytes(primary));
        let chain = chain.map(|records| {
            let mut bytes = [0; 288];
            for (target, record) in bytes.chunks_exact_mut(96).zip(records) {
                target.copy_from_slice(&mask_bytes(record));
            }
            make("Native immutable analytic mask chain", &bytes)
        });
        let mut entries = vec![
            wgpu::BindGroupEntry {
                binding: 0,
                resource: wgpu::BindingResource::Sampler(sampler),
            },
            wgpu::BindGroupEntry {
                binding: 1,
                resource: wgpu::BindingResource::TextureView(source.view()),
            },
            layout::buffer_entry(2, &primary),
        ];
        if let Some(chain) = &chain {
            entries.push(layout::buffer_entry(3, chain));
        }
        let layouts = pipelines.layouts();
        let binding = layout::bind(
            device,
            if chain.is_some() {
                &layouts.mask_chain
            } else {
                &layouts.image.mask
            },
            &entries,
        );
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        Ok(Self {
            device: device.clone(),
            binding,
            chained: chain.is_some(),
            source,
            primary,
            chain,
            slot: None,
        })
    }

    pub(crate) async fn prepare_pooled_analytic(
        pipelines: &NativePipelineCache,
        source: NativeImageTexture,
        sampler: &wgpu::Sampler,
        primary: MaskUniforms,
        pool: &mut MaskUniformSlots,
    ) -> Result<(Self, bool, bool), Error> {
        let device = pipelines.device();
        if device != source.device() {
            return Err(Error::ResourceDomain);
        }
        let prepared = pool
            .prepare(
                device,
                &pipelines.layouts().image.mask,
                &source,
                sampler,
                &mask_bytes(primary),
            )
            .await?;
        Ok((
            Self {
                device: device.clone(),
                binding: prepared.binding,
                chained: false,
                source,
                primary: prepared.buffer,
                chain: None,
                slot: Some(prepared.lease),
            },
            prepared.new_page,
            prepared.new_binding,
        ))
    }
}
fn mask_bytes(record: MaskUniforms) -> [u8; 96] {
    let mut result = [0; 96];
    for (target, value) in result.chunks_exact_mut(4).zip(
        record
            .coordinate0
            .into_iter()
            .chain(record.coordinate1)
            .chain(record.bounds)
            .chain(record.radii_x)
            .chain(record.radii_y)
            .chain(record.options),
    ) {
        target.copy_from_slice(&value.to_le_bytes());
    }
    result
}

impl GpuMemoryOwner for NativeMaskBinding {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        // Native retained mask bindings point at engine-prepared coverage.
        // Direct externally supplied masks have a separate binding owner.
        inventory.texture(self.source.texture())?;
        inventory.buffer(&self.primary)?;
        self.chain.visit_gpu_memory(inventory)
    }
}
