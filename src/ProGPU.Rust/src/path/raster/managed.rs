//! Managed PathAtlas dispatches reuse one output buffer between GPU copies.

use super::*;
use std::ops::Range;

const STAGING_CHUNK_BYTES: u64 = 256 * 1024;
const COPY_OFFSET_ALIGNMENT: u64 = 512;

#[derive(Clone, Copy)]
enum Kernel {
    Linear,
    Cubic,
    Single,
    Boolean,
    NativeProgram,
}

impl Kernel {
    fn select(paths: &[(&Path, RasterRequest)]) -> Self {
        if program::Plan::needed(paths) {
            return Self::NativeProgram;
        }
        if paths.iter().any(|(path, _)| path.is_boolean()) {
            return Self::Boolean;
        }
        let mut kernel = Self::Linear;
        for (path, _) in paths {
            for segment in path.segments() {
                match segment.kind {
                    0 => {}
                    2 => kernel = Self::Cubic,
                    _ => return Self::Single,
                }
            }
        }
        kernel
    }
}

#[derive(Default)]
pub(super) struct Pipelines {
    linear: Option<wgpu::ComputePipeline>,
    cubic: Option<wgpu::ComputePipeline>,
}
impl Pipelines {
    pub fn has_pipeline(&self) -> bool {
        self.linear.is_some() || self.cubic.is_some()
    }
}

impl PathRasterizer {
    pub(in crate::path) async fn prepare_managed_programs(
        &mut self,
        paths: &[(&Path, RasterRequest)],
    ) -> Result<(), Error> {
        let kernel = Kernel::select(paths);
        let (slot, entry) = match kernel {
            Kernel::Linear => (&mut self.managed_pipelines.linear, "cs_main_linear_path"),
            Kernel::Cubic => (&mut self.managed_pipelines.cubic, "cs_main_cubic_path"),
            _ => return self.prepare_programs(paths).await,
        };
        if slot.is_some() {
            return Ok(());
        }
        let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
        let pipeline = create_pipeline(
            &self.device,
            &self.module,
            "ProGPU managed specialized path compute",
            entry,
        );
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        *slot = Some(pipeline);
        Ok(())
    }

    pub(in crate::path) fn rasterize_managed_atlas(
        &self,
        paths: &[(&Path, RasterRequest)],
        origins: &[[u32; 2]],
        texture: &wgpu::Texture,
        migration: Option<AtlasMigration<'_>>,
    ) -> Result<u64, Error> {
        if paths.is_empty() {
            return self.rasterize_into_atlas(paths, origins, texture, migration);
        }
        let pipeline = match Kernel::select(paths) {
            Kernel::Linear => self.managed_pipelines.linear.as_ref(),
            Kernel::Cubic => self.managed_pipelines.cubic.as_ref(),
            Kernel::Single => self.pipeline.as_ref(),
            Kernel::Boolean => self.boolean_pipeline.as_ref(),
            Kernel::NativeProgram => {
                return self.rasterize_into_atlas(paths, origins, texture, migration);
            }
        }
        .ok_or(Error::UnsupportedExecution)?;
        Self::validate_atlas_targets(paths, origins, texture, migration.as_ref())?;
        let BatchInput {
            records,
            segments,
            mut uniforms,
            ..
        } = self.collect_inputs(paths, false)?;
        let limits = self.device.limits();
        let staging = StagingPlan::new(&mut uniforms, &limits)?;
        let storage = |label, contents| {
            self.device
                .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                    label: Some(label),
                    contents,
                    usage: wgpu::BufferUsages::STORAGE,
                })
        };
        let uniform_buffer = storage("ProGPU managed path uniform groups", &staging.uniform_bytes);
        let record_buffer = storage(
            "ProGPU managed path records",
            bytemuck::cast_slice(&records),
        );
        let segment_buffer = storage(
            "ProGPU managed path segments",
            bytemuck::cast_slice(&segments),
        );
        let output = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU managed reusable path coverage staging"),
            size: staging.capacity,
            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_SRC,
            mapped_at_creation: false,
        });
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU managed coverage and tile copies"),
            });
        let previous = migration.as_ref().map(|copy| copy.source().clone());
        if let Some(migration) = migration {
            migration.encode(&mut encoder, texture);
        }
        let layout = pipeline.get_bind_group_layout(0);
        for (dispatch, range) in &staging.dispatches {
            let binding = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU managed path extent group"),
                layout: &layout,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                            buffer: &uniform_buffer,
                            offset: dispatch.offset,
                            size: std::num::NonZeroU64::new(dispatch.bytes),
                        }),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: record_buffer.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: segment_buffer.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 3,
                        resource: output.as_entire_binding(),
                    },
                ],
            });
            {
                let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                    label: Some("ProGPU managed path coverage group"),
                    timestamp_writes: None,
                });
                pass.set_pipeline(pipeline);
                pass.set_bind_group(0, &binding, &[]);
                let [x, y, z] = dispatch.size;
                pass.dispatch_workgroups(x, y, z);
            }
            for &index in &staging.order[range.clone()] {
                copy_output(
                    &mut encoder,
                    &output,
                    uniforms[index],
                    texture,
                    origins[index],
                );
            }
        }
        self.queue.submit([encoder.finish()]);
        if let Some(previous) = previous {
            crate::submission::retain_submitted(&self.queue, previous);
        }
        Ok(staging.capacity)
    }
}

struct StagingPlan {
    order: Vec<usize>,
    uniform_bytes: Vec<u8>,
    dispatches: Vec<(Dispatch, Range<usize>)>,
    capacity: u64,
}

impl StagingPlan {
    fn new(uniforms: &mut [Uniforms], limits: &wgpu::Limits) -> Result<Self, Error> {
        let binding_limit = limits
            .max_storage_buffer_binding_size
            .min(limits.max_buffer_size);
        let alignment = u64::from(limits.min_storage_buffer_offset_alignment).max(256);
        let max_count = limits.max_compute_workgroups_per_dimension.min(65_535) as usize;
        let uniform_size = size_of::<Uniforms>() as u64;
        if max_count == 0 || binding_limit < uniform_size {
            return Err(Error::UnsupportedExecution);
        }
        let extent = |uniform: &Uniforms| [uniform.width.div_ceil(64), uniform.height.div_ceil(16)];
        let mut order: Vec<_> = (0..uniforms.len()).collect();
        order.sort_unstable_by_key(|&index| (extent(&uniforms[index]), index));
        let mut uniform_bytes = Vec::new();
        let mut dispatches = Vec::new();
        let mut capacity = 0;
        let mut first = 0;
        while first < order.len() {
            let [x, y] = extent(&uniforms[order[first]]);
            let mut end = first;
            let mut covered = 0u64;
            while end < order.len() && end - first < max_count {
                let uniform = &mut uniforms[order[end]];
                if extent(uniform) != [x, y] {
                    break;
                }
                let offset = covered.div_ceil(COPY_OFFSET_ALIGNMENT) * COPY_OFFSET_ALIGNMENT;
                let next =
                    offset + u64::from(uniform.output_row_words) * 4 * u64::from(uniform.height);
                if end > first
                    && (next > STAGING_CHUNK_BYTES.min(binding_limit)
                        || (end - first + 1) as u64 * uniform_size > binding_limit)
                {
                    break;
                }
                if next > binding_limit {
                    return Err(Error::Capacity);
                }
                uniform.output_offset_words =
                    u32::try_from(offset / 4).map_err(|_| Error::Capacity)?;
                covered = next;
                end += 1;
            }
            let offset = (uniform_bytes.len() as u64).div_ceil(alignment) * alignment;
            let bytes = (end - first) as u64 * uniform_size;
            let total = offset.checked_add(bytes).ok_or(Error::Capacity)?;
            if total > limits.max_buffer_size {
                return Err(Error::Capacity);
            }
            uniform_bytes.resize(usize::try_from(offset).map_err(|_| Error::Capacity)?, 0);
            for &index in &order[first..end] {
                uniform_bytes.extend_from_slice(bytemuck::bytes_of(&uniforms[index]));
            }
            capacity = capacity.max(covered);
            dispatches.push((
                Dispatch {
                    offset,
                    bytes,
                    size: [x, y, (end - first) as u32],
                },
                first..end,
            ));
            first = end;
        }
        Ok(Self {
            order,
            uniform_bytes,
            dispatches,
            capacity,
        })
    }
}
