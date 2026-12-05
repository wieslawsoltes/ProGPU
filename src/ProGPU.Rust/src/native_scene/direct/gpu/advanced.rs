//! Direct advanced blending uses the original quantized uniform clear backdrop.
//! It is distinct from retained-scene destination texture sampling.
use super::*;
struct Key {
    bytes: Vec<u8>,
    mask_view: Option<wgpu::TextureView>,
    effect_view: wgpu::TextureView,
    mask_binding: Option<wgpu::BindGroup>,
}
impl Key {
    fn same(&self, other: &Self) -> bool {
        self.bytes == other.bytes
            && self.mask_view == other.mask_view
            && self.effect_view == other.effect_view
            && self.mask_binding == other.mask_binding
    }
}
struct Pipeline {
    pipeline: wgpu::RenderPipeline,
    layout: wgpu::BindGroupLayout,
    uniform: wgpu::Buffer,
}
struct Source {
    image: NativeImageTexture,
    binding: wgpu::BindGroup,
    generation: u32,
}
#[derive(Default)]
pub(super) struct AdvancedCache {
    pipeline: Option<GpuOwner<Pipeline>>,
    source: Option<GpuOwner<Source>>,
    completed: Option<GpuOwner<Key>>,
    uniform: Option<[u8; 32]>,
}
pub(super) struct PreparedAdvanced {
    source: GpuOwner<Source>,
    pub hit: bool,
    key: GpuOwner<Key>,
    cacheable: bool,
    pipeline: GpuOwner<Pipeline>,
    uniform: [u8; 32],
    write_uniform: bool,
}
impl AdvancedCache {
    pub fn invalidate(&mut self) {
        self.completed = None;
    }
    #[allow(clippy::too_many_arguments)]
    pub async fn prepare(
        &self,
        d: &wgpu::Device,
        format: wgpu::TextureFormat,
        frame: NativeDirectFrame,
        state: &NativeResolvedDirectState<NativeImageTexture>,
        selected: &NativeImageTexture,
        mask: Option<&wgpu::BindGroup>,
        content_hit: bool,
        metrics: &mut NativeDirectRenderMetrics,
    ) -> Result<PreparedAdvanced, Error> {
        let scope = d.push_error_scope(wgpu::ErrorFilter::Validation);
        let pipeline = if let Some(pipeline) = &self.pipeline {
            pipeline.clone()
        } else {
            let layout = d.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("Native direct GroupBlend layout"),
                entries: &[
                    wgpu::BindGroupLayoutEntry {
                        binding: 0,
                        visibility: wgpu::ShaderStages::FRAGMENT,
                        ty: wgpu::BindingType::Texture {
                            sample_type: wgpu::TextureSampleType::Float { filterable: true },
                            view_dimension: wgpu::TextureViewDimension::D2,
                            multisampled: false,
                        },
                        count: None,
                    },
                    wgpu::BindGroupLayoutEntry {
                        binding: 1,
                        visibility: wgpu::ShaderStages::FRAGMENT,
                        ty: wgpu::BindingType::Buffer {
                            ty: wgpu::BufferBindingType::Uniform,
                            has_dynamic_offset: false,
                            min_binding_size: std::num::NonZeroU64::new(32),
                        },
                        count: None,
                    },
                ],
            });
            let pl = d.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some("Native direct GroupBlend slots"),
                bind_group_layouts: &[Some(&layout)],
                immediate_size: 0,
            });
            let shader = d.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some("Native canonical GroupBlend WGSL"),
                source: wgpu::ShaderSource::Wgsl(crate::shaders::GROUP_BLEND.into()),
            });
            let pipeline = d.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                label: Some("Native direct uniform-backdrop blend"),
                layout: Some(&pl),
                vertex: wgpu::VertexState {
                    module: &shader,
                    entry_point: Some("vs_main"),
                    compilation_options: Default::default(),
                    buffers: &[],
                },
                fragment: Some(wgpu::FragmentState {
                    module: &shader,
                    entry_point: Some("fs_main"),
                    compilation_options: Default::default(),
                    targets: &[Some(wgpu::ColorTargetState {
                        format,
                        blend: None,
                        write_mask: wgpu::ColorWrites::ALL,
                    })],
                }),
                primitive: Default::default(),
                depth_stencil: None,
                multisample: Default::default(),
                multiview_mask: None,
                cache: None,
            });
            GpuOwner::new(Pipeline {
                layout,
                pipeline,
                uniform: storage::uniform_buffer(d, "Native direct clear backdrop", 32),
            })
        };
        let replaced = self
            .source
            .as_ref()
            .is_none_or(|s| s.image.size() != frame.size);
        let source = if replaced {
            let image = texture(
                d,
                frame.size,
                format,
                wgpu::TextureUsages::RENDER_ATTACHMENT,
            )?;
            metrics.texture_allocations += 1;
            metrics.texture_bytes += texture_bytes(frame.size);
            let binding = bind(
                d,
                &pipeline.layout,
                &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::TextureView(image.view()),
                    },
                    entry(1, &pipeline.uniform),
                ],
            );
            GpuOwner::new(Source {
                image,
                binding,
                generation: self
                    .source
                    .as_ref()
                    .map_or(1, |old| old.generation.wrapping_add(1)),
            })
        } else {
            self.source.as_ref().ok_or(Error::ResourceDomain)?.clone()
        };
        let key = key(state, selected.view(), mask)?;
        let cacheable = state.group_revision != 0;
        let hit = !replaced
            && cacheable
            && content_hit
            && self.completed.as_ref().is_some_and(|old| old.same(&key));
        let c = frame.clear_color;
        let mut uniform = [0; 32];
        for (bytes, v) in uniform[..16].chunks_exact_mut(4).zip([c.r, c.g, c.b, c.a]) {
            bytes.copy_from_slice(&((v.clamp(0.0, 1.0) * 255.0).round() / 255.0).to_le_bytes());
        }
        uniform[16..20].copy_from_slice(&state.group_blend_mode.to_le_bytes());
        let write_uniform = self.uniform != Some(uniform);
        if write_uniform {
            metrics.group_uniform_upload_bytes += 32;
        }
        if let Some(e) = scope.pop().await {
            return Err(e.into());
        }
        metrics.layer.blend_pipeline_cache_hit = u32::from(self.pipeline.is_some() && !replaced);
        metrics.layer.blend_source_texture_generation = source.generation;
        metrics.layer.blend_source_allocation_count = source.generation;
        metrics.layer.blend_source_texture_bytes = texture_bytes(frame.size);
        Ok(PreparedAdvanced {
            source,
            hit,
            key: GpuOwner::new(key),
            cacheable,
            pipeline,
            uniform,
            write_uniform,
        })
    }
    pub fn commit(&mut self, p: &PreparedAdvanced) {
        self.source = Some(p.source.clone());
        self.pipeline = Some(p.pipeline.clone());
        self.completed = if p.cacheable {
            Some(p.key.clone())
        } else {
            None
        };
        self.uniform = Some(p.uniform);
    }
}
impl PreparedAdvanced {
    pub fn source(&self) -> &NativeImageTexture {
        &self.source.image
    }

    pub fn write(&self, queue: &wgpu::Queue) {
        if self.write_uniform {
            queue.write_buffer(&self.pipeline.uniform, 0, &self.uniform);
        }
    }

    pub fn encode(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        target: &wgpu::TextureView,
        clear: wire::Color,
        state: &NativeResolvedDirectState<NativeImageTexture>,
    ) {
        let mut pass = begin(encoder, target, color(clear));
        scissor(&mut pass, state);
        pass.set_pipeline(&self.pipeline.pipeline);
        pass.set_bind_group(0, &self.source.binding, &[]);
        pass.draw(0..3, 0..1);
    }
}

impl GpuMemoryOwner for Pipeline {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.buffer(&self.uniform)
    }
}

impl GpuMemoryOwner for Source {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.texture(self.image.texture())
    }
}

impl GpuMemoryOwner for Key {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        if let Some(view) = &self.mask_view {
            inventory.borrowed_view(view)?;
        }
        Ok(())
    }
}

impl GpuMemoryOwner for AdvancedCache {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.pipeline.visit_gpu_memory(inventory)?;
        self.source.visit_gpu_memory(inventory)?;
        self.completed.visit_gpu_memory(inventory)
    }
}

impl GpuMemoryOwner for PreparedAdvanced {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.pipeline.visit_gpu_memory(inventory)?;
        self.source.visit_gpu_memory(inventory)?;
        self.key.visit_gpu_memory(inventory)
    }
}

fn key(
    s: &NativeResolvedDirectState<NativeImageTexture>,
    effect_view: &wgpu::TextureView,
    mask_binding: Option<&wgpu::BindGroup>,
) -> Result<Key, Error> {
    let mut bytes = Vec::new();
    bytes.try_reserve(1024).map_err(|_| Error::Capacity)?;
    bytes.extend_from_slice(&s.group_revision.to_le_bytes());
    bytes.extend_from_slice(&s.group_opacity.to_le_bytes());
    bytes.push(u8::from(s.group_mask.is_some()));
    let mut mask_view = None;
    if let Some(m) = &s.group_mask {
        mask_view = m.texture.as_ref().map(|t| t.view().clone());
        for v in [
            m.kind,
            m.width,
            m.height,
            m.sampling,
            m.texture_format,
            m.revision,
        ] {
            bytes.extend_from_slice(&v.to_le_bytes());
        }
        let t = m.transform;
        let r = m.destination_rect;
        let b = m.bounds;
        for v in [
            r.x, r.y, r.width, r.height, b.x, b.y, b.width, b.height, t.m11, t.m12, t.m21, t.m22,
            t.m31, t.m32,
        ]
        .into_iter()
        .chain(m.corner_radii_x)
        .chain(m.corner_radii_y)
        .chain([m.opacity])
        {
            bytes.extend_from_slice(&v.to_le_bytes());
        }
    }
    bytes.extend_from_slice(&(s.effects.len() as u32).to_le_bytes());
    bytes.extend_from_slice(&s.effect_chain_revision.to_le_bytes());
    for effect in s.effects.iter() {
        let mut raw = [0; wire::GroupEffect::WIRE_SIZE];
        effect
            .write_into(&mut raw)
            .map_err(|_| Error::InvalidInput)?;
        bytes.extend_from_slice(&raw);
    }
    Ok(Key {
        bytes,
        mask_view,
        effect_view: effect_view.clone(),
        mask_binding: mask_binding.cloned(),
    })
}
