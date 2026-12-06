//! Original native hit-query submission boundaries and browser transport.
use super::*;

const RECORD_BYTES: u64 = size_of::<HitResult>() as u64;
#[cfg(target_arch = "wasm32")]
const RESULT_BYTES: u64 = (MAX_HIT_RESULTS as u64 + 1) * RECORD_BYTES;

#[derive(Clone)]
pub(super) struct NativeReadback {
    pub staging: wgpu::Buffer,
    #[cfg(target_arch = "wasm32")]
    browser: BrowserReadback,
}

impl NativeReadback {
    pub fn new(device: &wgpu::Device, output: &wgpu::Buffer) -> Result<Self> {
        #[cfg(not(target_arch = "wasm32"))]
        let bytes = output.size();
        #[cfg(target_arch = "wasm32")]
        let (bytes, browser) = (
            u64::from(BROWSER_ROW_BYTES),
            BrowserReadback::new(device, output)?,
        );
        if bytes > device.limits().max_buffer_size {
            return Err(Error::Capacity.into());
        }
        Ok(Self {
            staging: buffer(
                device,
                "ProGPU native retained hit readback",
                bytes,
                wgpu::BufferUsages::MAP_READ | wgpu::BufferUsages::COPY_DST,
            ),
            #[cfg(target_arch = "wasm32")]
            browser,
        })
    }

    #[cfg(not(target_arch = "wasm32"))]
    pub fn submit(
        &self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        encoder: wgpu::CommandEncoder,
        output: &wgpu::Buffer,
        records: usize,
    ) -> (Option<wgpu::SubmissionIndex>, u64, u64, u64) {
        let bytes = records as u64 * RECORD_BYTES;
        let mut copy = device.create_command_encoder(&wgpu::CommandEncoderDescriptor {
            label: Some("ProGPU native hit result copy"),
        });
        copy.copy_buffer_to_buffer(output, 0, &self.staging, 0, bytes);
        queue.submit([encoder.finish()]);
        // The original desktop compute-to-readback boundary is two calls.
        (queue.submit([copy.finish()]), 2, 0, bytes)
    }

    #[cfg(target_arch = "wasm32")]
    pub fn submit(
        &self,
        _device: &wgpu::Device,
        queue: &wgpu::Queue,
        mut encoder: wgpu::CommandEncoder,
        _output: &wgpu::Buffer,
        records: usize,
    ) -> (Option<wgpu::SubmissionIndex>, u64, u64, u64) {
        let groups = self.browser.encode(&mut encoder, &self.staging, records);
        (
            queue.submit([encoder.finish()]),
            1,
            groups,
            u64::from(BROWSER_ROW_BYTES),
        )
    }
}

impl crate::native_scene::engine_gpu::GpuMemoryOwner for NativeReadback {
    fn visit_gpu_memory(
        &self,
        inventory: &mut crate::native_scene::engine_gpu::NativeGpuMemoryInventory,
    ) -> std::result::Result<(), Error> {
        inventory.buffer(&self.staging)?;
        #[cfg(target_arch = "wasm32")]
        inventory.texture(&self.browser.texture)?;
        Ok(())
    }
}

#[cfg(target_arch = "wasm32")]
const BROWSER_ROW_BYTES: u32 =
    (RESULT_BYTES as u32).next_multiple_of(wgpu::COPY_BYTES_PER_ROW_ALIGNMENT);
#[cfg(target_arch = "wasm32")]
const RECORDS_PER_DISPATCH: usize = 65;
#[cfg(target_arch = "wasm32")]
const RECORD_STRIDE: usize = RECORDS_PER_DISPATCH - 1;
#[cfg(target_arch = "wasm32")]
const BROWSER_DISPATCHES: usize = MAX_HIT_RESULTS.div_ceil(RECORD_STRIDE);
#[cfg(target_arch = "wasm32")]
const BROWSER_STRIDE_BYTES: u64 = RECORD_STRIDE as u64 * RECORD_BYTES;

#[cfg(target_arch = "wasm32")]
#[derive(Clone)]
struct BrowserReadback {
    texture: wgpu::Texture,
    bindings: [wgpu::BindGroup; BROWSER_DISPATCHES],
    pipeline: wgpu::ComputePipeline,
}

#[cfg(target_arch = "wasm32")]
impl BrowserReadback {
    fn new(device: &wgpu::Device, output: &wgpu::Buffer) -> Result<Self> {
        use std::num::NonZeroU64;
        const TEXELS: u32 = (MAX_HIT_RESULTS as u32 + 1) * 2;
        const PACKED_BYTES: u64 = RECORDS_PER_DISPATCH as u64 * RECORD_BYTES;
        let limits = device.limits();
        if limits.max_texture_dimension_2d < TEXELS
            || limits.max_storage_textures_per_shader_stage == 0
            || limits.max_compute_invocations_per_workgroup < 64
            || limits.max_compute_workgroup_size_x < 64
            || limits.max_compute_workgroups_per_dimension < Self::workgroups()
            || !BROWSER_STRIDE_BYTES
                .is_multiple_of(u64::from(limits.min_storage_buffer_offset_alignment))
        {
            return Err(Error::UnsupportedExecution.into());
        }
        let layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU native browser hit readback"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: true },
                        has_dynamic_offset: false,
                        min_binding_size: NonZeroU64::new(PACKED_BYTES),
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::StorageTexture {
                        access: wgpu::StorageTextureAccess::WriteOnly,
                        format: wgpu::TextureFormat::Rgba32Uint,
                        view_dimension: wgpu::TextureViewDimension::D2,
                    },
                    count: None,
                },
            ],
        });
        let pipeline_layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("ProGPU native browser hit readback pipeline layout"),
            bind_group_layouts: &[Some(&layout)],
            immediate_size: 0,
        });
        let module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("ProGPU native browser hit packing shader"),
            source: wgpu::ShaderSource::Wgsl(crate::shaders::HIT_TEST_READBACK.into()),
        });
        let pipeline = device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
            label: Some("ProGPU native browser hit texture packing"),
            layout: Some(&pipeline_layout),
            module: &module,
            entry_point: Some("cs_main"),
            compilation_options: Default::default(),
            cache: None,
        });
        let texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("ProGPU native browser packed hit results"),
            size: wgpu::Extent3d {
                width: TEXELS,
                height: 1,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba32Uint,
            usage: wgpu::TextureUsages::STORAGE_BINDING | wgpu::TextureUsages::COPY_SRC,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let view = texture.create_view(&Default::default());
        let bindings = std::array::from_fn(|i| {
            device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU browser hit result range"),
                layout: &layout,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                            buffer: output,
                            offset: i as u64 * BROWSER_STRIDE_BYTES,
                            size: NonZeroU64::new(PACKED_BYTES),
                        }),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(&view),
                    },
                ],
            })
        });
        Ok(Self {
            texture,
            bindings,
            pipeline,
        })
    }

    const fn workgroups() -> u32 {
        (RECORDS_PER_DISPATCH as u32 * 2).div_ceil(64)
    }
    fn encode(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        staging: &wgpu::Buffer,
        records: usize,
    ) -> u64 {
        // The original packing shader handles 65 records. With a one-record
        // overlap, 64-record strides retain every ABI slot and produce aligned
        // binding offsets without changing the shader or reordering the words.
        let passes = (records - 1).div_ceil(RECORD_STRIDE).max(1);
        for (i, binding) in self.bindings[..passes].iter().enumerate() {
            {
                let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                    label: Some("ProGPU browser result packing"),
                    timestamp_writes: None,
                });
                pass.set_pipeline(&self.pipeline);
                pass.set_bind_group(0, binding, &[]);
                pass.dispatch_workgroups(Self::workgroups(), 1, 1);
            }
            encoder.copy_texture_to_buffer(
                wgpu::TexelCopyTextureInfo {
                    texture: &self.texture,
                    mip_level: 0,
                    origin: wgpu::Origin3d::ZERO,
                    aspect: wgpu::TextureAspect::All,
                },
                wgpu::TexelCopyBufferInfo {
                    buffer: staging,
                    layout: wgpu::TexelCopyBufferLayout {
                        offset: i as u64 * BROWSER_STRIDE_BYTES,
                        bytes_per_row: Some(BROWSER_ROW_BYTES),
                        rows_per_image: Some(1),
                    },
                },
                wgpu::Extent3d {
                    width: RECORDS_PER_DISPATCH as u32 * 2,
                    height: 1,
                    depth_or_array_layers: 1,
                },
            );
        }
        passes as u64
    }
}
