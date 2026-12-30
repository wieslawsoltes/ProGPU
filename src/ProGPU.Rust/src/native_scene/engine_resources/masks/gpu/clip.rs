//! Canonical raw native clip raster transfer and ordered R8 intersection passes.
use super::*;
use crate::native_scene::engine_resources::path::gpu::{NativeRasterPlan, PreparedNativeRaster};
#[derive(Clone)]
pub(super) struct Pipelines {
    layout: wgpu::BindGroupLayout,
    path: wgpu::RenderPipeline,
    compose: wgpu::RenderPipeline,
}
pub(super) struct PreparedClip {
    pub texture: NativeImageTexture,
    pub metrics: NativeMaskMetrics,
    raster: Arc<PreparedNativeRaster<super::super::clip::ClipPlan>>,
    pipelines: Pipelines,
    node: wgpu::TextureView,
    targets: [wgpu::TextureView; 2],
    binding: wgpu::BindGroup,
    accumulation: [wgpu::BindGroup; 2],
    uniforms: wgpu::Buffer,
    pub binding_generation: u32,
    count: u32,
}
impl PreparedClip {
    pub fn target_views(&self) -> &[wgpu::TextureView; 2] {
        &self.targets
    }

    pub fn write_direct(&self, queue: &wgpu::Queue, compose: &[u8]) {
        queue.write_buffer(self.raster.vertices(), 0, self.raster.page().vertex_bytes());
        queue.write_buffer(self.raster.indices(), 0, self.raster.page().index_bytes());
        queue.write_buffer(&self.uniforms, 0, compose);
    }

    pub fn encode(&self, encoder: &mut wgpu::CommandEncoder) {
        for index in 0..self.count {
            {
                let mut pass = begin(encoder, &self.node);
                pass.set_pipeline(&self.pipelines.path);
                pass.set_bind_group(0, &self.binding, &[index * 256]);
                pass.set_vertex_buffer(0, self.raster.vertices().slice(..));
                pass.set_index_buffer(self.raster.indices().slice(..), wgpu::IndexFormat::Uint32);
                pass.draw_indexed(index * 6..index * 6 + 6, 0, 0..1);
            }
            let target = (index & 1) as usize;
            let mut pass = begin(encoder, &self.targets[target]);
            pass.set_pipeline(&self.pipelines.compose);
            pass.set_bind_group(0, &self.accumulation[target], &[index * 256]);
            pass.draw(0..3, 0..1);
        }
    }
    pub fn retain_submitted(self: &Arc<Self>, queue: &wgpu::Queue) {
        let owner = self.clone();
        crate::submission::retain_submitted(queue, owner);
    }
}

impl GpuMemoryOwner for PreparedClip {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.raster.visit_gpu_memory(inventory)?;
        inventory.buffer(&self.uniforms)?;
        inventory.texture(self.node.texture())?;
        for target in &self.targets {
            inventory.texture(target.texture())?;
        }
        Ok(())
    }
}

async fn pipelines(engine: &mut NativeMaskEngine) -> Result<Pipelines, Error> {
    if let Some(p) = &engine.clip_pipelines {
        return Ok(p.clone());
    }
    let device = &engine.device;
    let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
    let layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
        label: Some("Native raw clip composition layout"),
        entries: &[
            wgpu::BindGroupLayoutEntry {
                binding: 0,
                visibility: wgpu::ShaderStages::FRAGMENT,
                ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
                count: None,
            },
            wgpu::BindGroupLayoutEntry {
                binding: 1,
                visibility: wgpu::ShaderStages::FRAGMENT,
                ty: wgpu::BindingType::Texture {
                    sample_type: wgpu::TextureSampleType::Float { filterable: true },
                    view_dimension: wgpu::TextureViewDimension::D2,
                    multisampled: false,
                },
                count: None,
            },
            wgpu::BindGroupLayoutEntry {
                binding: 2,
                visibility: wgpu::ShaderStages::FRAGMENT,
                ty: wgpu::BindingType::Texture {
                    sample_type: wgpu::TextureSampleType::Float { filterable: true },
                    view_dimension: wgpu::TextureViewDimension::D2,
                    multisampled: false,
                },
                count: None,
            },
            wgpu::BindGroupLayoutEntry {
                binding: 3,
                visibility: wgpu::ShaderStages::FRAGMENT,
                ty: wgpu::BindingType::Buffer {
                    ty: wgpu::BufferBindingType::Uniform,
                    has_dynamic_offset: true,
                    min_binding_size: std::num::NonZeroU64::new(32),
                },
                count: None,
            },
        ],
    });
    let pipeline_layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
        label: Some("Native raw clip original slots"),
        bind_group_layouts: &[Some(&layout)],
        immediate_size: 0,
    });
    let pipeline_cache = engine
        .shared_pipelines
        .as_ref()
        .and_then(|shared| shared.pipeline_cache());
    let attributes = wgpu::vertex_attr_array![0=>Float32x2,1=>Float32x2];
    let buffers = [Some(wgpu::VertexBufferLayout {
        array_stride: 16,
        step_mode: wgpu::VertexStepMode::Vertex,
        attributes: &attributes,
    })];
    let make = |path| {
        let (vs_entry, fs_entry) = if path {
            ("vs_path", "fs_path")
        } else {
            ("vs_compose", "fs_compose")
        };
        let (vs_module, fs_module) = match &engine.shared_pipelines {
            Some(shared) => shared.create_render_stage_modules(
                "Native canonical raw clip transfer",
                crate::shaders::CLIP_COMPOSE,
                EnginePipelineLayoutKind::ClipRaw,
                vs_entry,
                fs_entry,
            ),
            None => {
                let m = Arc::new(device.create_shader_module(wgpu::ShaderModuleDescriptor {
                    label: Some("Native canonical raw clip transfer"),
                    source: wgpu::ShaderSource::Wgsl(crate::shaders::CLIP_COMPOSE.into()),
                }));
                (m.clone(), m)
            }
        };
        device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("Native clip node and accumulation"),
            layout: Some(&pipeline_layout),
            vertex: wgpu::VertexState {
                module: &vs_module,
                entry_point: Some(vs_entry),
                compilation_options: Default::default(),
                buffers: if path { &buffers } else { &[] },
            },
            fragment: Some(wgpu::FragmentState {
                module: &fs_module,
                entry_point: Some(fs_entry),
                compilation_options: Default::default(),
                targets: &[Some(wgpu::ColorTargetState {
                    format: wgpu::TextureFormat::R8Unorm,
                    blend: None,
                    write_mask: wgpu::ColorWrites::ALL,
                })],
            }),
            primitive: Default::default(),
            depth_stencil: None,
            multisample: Default::default(),
            multiview_mask: None,
            cache: pipeline_cache.as_deref(),
        })
    };
    let result = Pipelines {
        layout,
        path: make(true),
        compose: make(false),
    };
    if let Some(error) = scope.pop().await {
        return Err(error.into());
    }
    engine.clip_pipelines = Some(result.clone());
    Ok(result)
}
pub(super) async fn prepare(
    engine: &mut NativeMaskEngine,
    plan: Arc<super::super::clip::ClipPlan>,
    size: [u32; 2],
) -> Result<PreparedClip, Error> {
    let mut candidate = prepare_candidate(engine, plan, size, Storage::Retained).await?;
    let work = candidate.encode_coverage(&engine.device)?;
    candidate.prepared.metrics.submission_count = submission_count(work.preceding.len())?;
    for command in work.preceding {
        engine.queue.submit([command]);
    }
    engine.queue.submit([work.encoder.finish()]);
    candidate.prepared.raster.retain_submitted(&engine.queue);
    Ok(candidate.prepared)
}

pub(super) enum Storage<'a> {
    Retained,
    Direct(Option<&'a PreparedClip>),
}

pub(super) struct Candidate {
    pub prepared: PreparedClip,
    pub compose: Vec<u8>,
}

impl Candidate {
    pub fn encode_coverage(
        &self,
        device: &wgpu::Device,
    ) -> Result<crate::native_scene::engine_resources::path::NativePathCoverageCommands, Error>
    {
        self.prepared
            .raster
            .encode_coverage(
                device.create_command_encoder(&wgpu::CommandEncoderDescriptor {
                    label: Some("Native clip compute preparation"),
                }),
            )
    }
}

pub(super) fn submission_count(preceding: usize) -> Result<u64, Error> {
    (preceding as u64).checked_add(1).ok_or(Error::Capacity)
}

fn direct_buffer(
    device: &wgpu::Device,
    prior: Option<&wgpu::Buffer>,
    bytes: &[u8],
    label: &str,
    usage: wgpu::BufferUsages,
) -> Result<wgpu::Buffer, Error> {
    let required = bytes.len() as u64;
    if let Some(buffer) = prior.filter(|buffer| buffer.size() >= required) {
        return Ok(buffer.clone());
    }
    let size = required
        .max(256)
        .checked_next_power_of_two()
        .ok_or(Error::Capacity)?;
    if size > device.limits().max_buffer_size {
        return Err(Error::Capacity);
    }
    Ok(device.create_buffer(&wgpu::BufferDescriptor {
        label: Some(label),
        size,
        usage: usage | wgpu::BufferUsages::COPY_DST,
        mapped_at_creation: false,
    }))
}

pub(super) async fn prepare_candidate(
    engine: &mut NativeMaskEngine,
    plan: Arc<super::super::clip::ClipPlan>,
    size: [u32; 2],
    storage: Storage<'_>,
) -> Result<Candidate, Error> {
    let (direct, prior) = match storage {
        Storage::Retained => (false, None),
        Storage::Direct(prior) => (true, prior),
    };
    let p = pipelines(engine).await?;
    let previous_atlas = prior
        .map(|p| &p.raster)
        .filter(|r| r.page().atlas_size() == plan.atlas_size());
    let atlas = previous_atlas.map(|r| (r.texture(), r.view(), r.sampler()));
    let device = &engine.device;
    let count = u32::try_from(plan.uniforms().len()).map_err(|_| Error::Capacity)?;
    let last = count.checked_sub(1).ok_or(Error::InvalidInput)?;
    let required = plan
        .uniforms()
        .len()
        .checked_mul(256)
        .ok_or(Error::Capacity)?;
    let limits = device.limits();
    if limits.min_uniform_buffer_offset_alignment > 256
        || limits.max_uniform_buffer_binding_size < 32
        || required as u64 > limits.max_buffer_size
    {
        return Err(Error::Capacity);
    }
    let mut bytes = allocate(required)?;
    bytes.resize(required, 0);
    for (slot, record) in bytes.chunks_exact_mut(256).zip(plan.uniforms()) {
        slot[..32].copy_from_slice(bytemuck::bytes_of(record));
    }
    let draw = if direct {
        let vertices = direct_buffer(
            device,
            prior.map(|p| p.raster.vertices()),
            plan.vertex_bytes(),
            "Native direct clip vertices",
            wgpu::BufferUsages::VERTEX,
        )?;
        let indices = direct_buffer(
            device,
            prior.map(|p| p.raster.indices()),
            plan.index_bytes(),
            "Native direct clip indices",
            wgpu::BufferUsages::INDEX,
        )?;
        Some((vertices, indices))
    } else {
        None
    };
    let raster = engine
        .raster
        .prepare_plan_with_draw_storage(plan.clone(), draw, atlas)
        .await?;
    let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
    let uniforms = if direct {
        direct_buffer(
            device,
            prior.map(|p| &p.uniforms),
            &bytes,
            "Native direct clip compose records",
            wgpu::BufferUsages::UNIFORM,
        )?
    } else {
        buffer(
            device,
            "Native clip aligned compose records",
            &bytes,
            wgpu::BufferUsages::UNIFORM,
        )
    };
    let previous_targets = prior.filter(|p| p.texture.size() == size);
    let (node, targets) = if let Some(previous) = previous_targets {
        (previous.node.clone(), previous.targets.clone())
    } else {
        let mut usage = wgpu::TextureUsages::RENDER_ATTACHMENT;
        if direct {
            usage |= wgpu::TextureUsages::COPY_SRC;
        }
        let view = || texture(device, size, usage).create_view(&Default::default());
        (view(), [view(), view()])
    };
    let sampler = &engine.samplers.as_ref().ok_or(Error::ResourceDomain)?[1];
    let binding = |source: &wgpu::TextureView, previous: &wgpu::TextureView| {
        device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("Native original clip source binding"),
            layout: &p.layout,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::Sampler(sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::TextureView(source),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: wgpu::BindingResource::TextureView(previous),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                        buffer: &uniforms,
                        offset: 0,
                        size: std::num::NonZeroU64::new(32),
                    }),
                },
            ],
        })
    };
    let reusable = prior.filter(|p| {
        previous_atlas.is_some()
            && previous_targets.is_some()
            && p.raster.vertices() == raster.vertices()
            && p.raster.indices() == raster.indices()
            && p.uniforms == uniforms
    });
    let (source_binding, accumulation) = if let Some(old) = reusable {
        (old.binding.clone(), old.accumulation.clone())
    } else {
        (
            binding(raster.view(), raster.view()),
            std::array::from_fn(|index| binding(&node, &targets[1 - index])),
        )
    };
    let final_view = &targets[(last & 1) as usize];
    let texture =
        NativeImageTexture::from_view(device, final_view.texture(), final_view, size, None)?;
    if let Some(error) = scope.pop().await {
        return Err(error.into());
    }
    let m = raster.metrics();
    let target_bytes = u64::from(size[0]) * u64::from(size[1]) * 3;
    let atlas_bytes = u64::from(plan.atlas_size()).pow(2);
    let vertex_and_index_bytes = if direct {
        plan.vertex_bytes().len() as u64 + plan.index_bytes().len() as u64
    } else {
        m.vertex_upload_bytes + m.index_upload_bytes
    };
    let metrics = NativeMaskMetrics {
        texture_bytes: target_bytes + atlas_bytes,
        texture_allocation_bytes: u64::from(previous_targets.is_none()) * target_bytes
            + m.texture_bytes,
        texture_allocations: u64::from(previous_targets.is_none()) * 3
            + u64::from(previous_atlas.is_none()),
        uniform_upload_bytes: bytes.len() as u64 + m.uniform_upload_bytes,
        geometry_upload_bytes: vertex_and_index_bytes + m.outline_upload_bytes,
        render_passes: count * 2,
        path_rasters: u32::try_from(m.raster_count).map_err(|_| Error::Capacity)?,
        compute_passes: u32::try_from(m.compute_passes).map_err(|_| Error::Capacity)?,
        coverage_staging_bytes: m.coverage_staging_bytes,
        ..Default::default()
    };
    let binding_generation = prior
        .map_or(0, |p| p.binding_generation)
        .wrapping_add(u32::from(reusable.is_none()));
    Ok(Candidate {
        prepared: PreparedClip {
            texture,
            metrics,
            raster,
            pipelines: p,
            node,
            targets,
            binding: source_binding,
            accumulation,
            uniforms,
            binding_generation,
            count,
        },
        compose: bytes,
    })
}

/// Single original folded-revision cache. Each entry is a completed immutable
/// target, so eviction cannot overwrite previously prepared command bindings.
pub(super) struct Cache {
    revision: u32,
    target: NativeMaskTarget,
    _scene: Arc<NativeScene>,
    pub prepared: Arc<PreparedClip>,
}
impl Cache {
    pub fn new(revision: u32, request: &NativeMaskRequest, prepared: Arc<PreparedClip>) -> Self {
        Self {
            revision,
            target: request.target,
            _scene: request.scene.clone(),
            prepared,
        }
    }
    pub fn matches(&self, revision: u32, target: NativeMaskTarget) -> bool {
        self.revision == revision
            && self.target.dpi_scale == target.dpi_scale
            && self.target.size() == target.size()
    }
}
pub(super) fn revision(request: &NativeMaskRequest) -> Result<u32, Error> {
    let resource = request
        .scene
        .envelope()
        .resource(request.resource_index)
        .ok_or(Error::InvalidInput)?
        .record;
    let t = request.target;
    let mut mixed = resource.resource_id.wrapping_mul(0x9E3779B185EBCA87) ^ resource.generation;
    mixed ^= u64::from(t.extent.x).wrapping_mul(0xC2B2AE3D27D4EB4F);
    mixed ^= u64::from(t.extent.y).wrapping_mul(0x165667B19E3779F9);
    mixed = crate::native_scene::identity::presentation_content_hash(
        mixed,
        [
            t.presentation.viewport_width,
            t.presentation.viewport_height,
        ],
        t.dpi_scale,
        &t.presentation,
    );
    let revision = (mixed ^ (mixed >> 32)) as u32;
    Ok(if revision == 0 { 1 } else { revision })
}
