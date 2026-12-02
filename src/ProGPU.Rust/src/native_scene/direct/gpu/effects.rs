//! Direct native effect parameters keep scalar multiplication and source slots.
use super::*;
#[derive(Clone)]
struct Kernel {
    layout: wgpu::BindGroupLayout,
    pipeline: wgpu::ComputePipeline,
}
#[derive(Clone)]
struct Uniform {
    bytes: Vec<u8>,
    buffer: wgpu::Buffer,
}
struct Pass {
    pipeline: wgpu::ComputePipeline,
    binding: wgpu::BindGroup,
}
#[derive(Clone, Copy)]
pub(super) struct Key {
    content: u32,
    revision: u32,
    kind: u32,
    dpi: f32,
}
impl Key {
    fn matches(self, other: Self) -> bool {
        self.content != 0
            && self.content == other.content
            && self.revision == other.revision
            && self.kind == other.kind
            && self.dpi == other.dpi
    }
}
#[derive(Default)]
pub(super) struct EffectCache {
    kernels: [Option<Kernel>; 3],
    textures: Vec<NativeImageTexture>,
    uniforms: Vec<Uniform>,
    topology: Vec<u32>,
    pub completed: Option<Key>,
}
pub(super) struct PreparedEffect {
    passes: Vec<Pass>,
    pub output: NativeImageTexture,
    pub hit: bool,
    uniforms: Vec<Uniform>,
    pub key: Key,
    groups: [u32; 2],
}
impl PreparedEffect {
    pub fn encode(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        metrics: &mut NativeDirectRenderMetrics,
    ) {
        if self.hit {
            metrics.effect_cache_hit = true;
            return;
        }
        for p in &self.passes {
            let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("Native direct original effect pass"),
                timestamp_writes: None,
            });
            pass.set_pipeline(&p.pipeline);
            pass.set_bind_group(0, &p.binding, &[0]);
            pass.dispatch_workgroups(self.groups[0], self.groups[1], 1);
            metrics.effect_passes += 1;
        }
    }
}
impl EffectCache {
    pub async fn prepare(
        &mut self,
        d: &wgpu::Device,
        source: &NativeImageTexture,
        state: &NativeResolvedDirectState<NativeImageTexture>,
        dpi: f32,
        content_hit: bool,
        metrics: &mut NativeDirectRenderMetrics,
    ) -> Result<Option<PreparedEffect>, Error> {
        if state.effects.is_empty() {
            return Ok(None);
        }
        let size = source.size();
        let groups = size.map(|v| v.div_ceil(16));
        let limits = d.limits();
        if limits.max_compute_invocations_per_workgroup < 256
            || limits.max_compute_workgroup_size_x < 16
            || limits.max_compute_workgroup_size_y < 16
            || limits.max_storage_textures_per_shader_stage < 1
            || groups
                .into_iter()
                .any(|v| v > limits.max_compute_workgroups_per_dimension)
        {
            return Err(Error::Capacity);
        }
        let kinds: Vec<_> = state.effects.iter().map(|e| e.kind).collect();
        let needed = if kinds.len() > 1 || kinds[0] == GROUP_EFFECT_DROP_SHADOW {
            3
        } else {
            2
        };
        let scope = d.push_error_scope(wgpu::ErrorFilter::Validation);
        let mut kernels = self.kernels.clone();
        if kernels[0].is_none() {
            kernels[0] = Some(kernel(d, crate::shaders::BLUR_HORIZONTAL, false));
            kernels[1] = Some(kernel(d, crate::shaders::BLUR_VERTICAL, false));
        }
        if kinds.contains(&GROUP_EFFECT_DROP_SHADOW) && kernels[2].is_none() {
            kernels[2] = Some(kernel(d, crate::shaders::DROP_SHADOW, true));
        }
        let replace = self.textures.first().is_none_or(|t| t.size() != size);
        let mut textures = if replace {
            Vec::new()
        } else {
            self.textures.clone()
        };
        textures
            .try_reserve(needed.saturating_sub(textures.len()))
            .map_err(|_| Error::Capacity)?;
        while textures.len() < needed {
            textures.push(texture(
                d,
                size,
                wgpu::TextureFormat::Rgba8Unorm,
                wgpu::TextureUsages::STORAGE_BINDING,
            )?);
            metrics.texture_allocations += 1;
            metrics.texture_bytes += u64::from(size[0]) * u64::from(size[1]) * 4;
        }
        let key = Key {
            content: state.group_revision,
            revision: state.effect_chain_revision,
            kind: *kinds.last().ok_or(Error::InvalidInput)?,
            dpi,
        };
        let topology_changed = self.topology != kinds;
        let hit = !replace
            && !topology_changed
            && content_hit
            && self.completed.is_some_and(|old| old.matches(key));
        let mut current = None;
        let mut output = 0;
        let mut passes = Vec::new();
        let mut uniforms = Vec::new();
        passes
            .try_reserve(state.effects.len() * 3)
            .map_err(|_| Error::Capacity)?;
        uniforms
            .try_reserve(state.effects.len() * 3)
            .map_err(|_| Error::Capacity)?;
        for node in state.effects.iter() {
            let h = (0..3)
                .find(|i| Some(*i) != current)
                .ok_or(Error::InvalidInput)?;
            let shadow = node.kind == GROUP_EFFECT_DROP_SHADOW;
            let v = if shadow {
                (0..3)
                    .find(|i| *i != h && Some(*i) != current)
                    .ok_or(Error::InvalidInput)?
            } else {
                current.unwrap_or(usize::from(h == 0))
            };
            output = if shadow {
                if state.effects.len() == 1 { 2 } else { h }
            } else {
                v
            };
            if !hit {
                let input = current.map(|i| &textures[i]).unwrap_or(source);
                let mut parameters = Vec::new();
                for value in [node.sigma_x, node.sigma_y] {
                    let mut bytes = vec![0u8; 16];
                    let (sigma, radius, kind) = if node.kind == GROUP_EFFECT_BOX_BLUR {
                        (0.0, (value * dpi).floor().clamp(0.0, 128.0) as u32, 1u32)
                    } else {
                        let sigma = value * dpi;
                        (sigma, (sigma * 3.0).ceil().clamp(0.0, 128.0) as u32, 0u32)
                    };
                    bytes[..4].copy_from_slice(&sigma.to_le_bytes());
                    bytes[4..8].copy_from_slice(&radius.to_le_bytes());
                    bytes[8..12].copy_from_slice(&kind.to_le_bytes());
                    parameters.push(bytes);
                }
                if shadow {
                    let values = [
                        node.offset_x * dpi,
                        node.offset_y * dpi,
                        0.0,
                        0.0,
                        node.color_r,
                        node.color_g,
                        node.color_b,
                        node.color_a,
                    ];
                    let mut bytes = vec![0u8; 32];
                    for (b, v) in bytes.chunks_exact_mut(4).zip(values) {
                        b.copy_from_slice(&v.to_le_bytes());
                    }
                    parameters.push(bytes);
                }
                for (pass_index, bytes) in parameters.into_iter().enumerate() {
                    let old = self
                        .uniforms
                        .get(uniforms.len())
                        .filter(|u| u.bytes == bytes);
                    let buffer = old.map(|u| u.buffer.clone()).unwrap_or_else(|| {
                        upload(
                            d,
                            "Native direct effect parameters",
                            &bytes,
                            wgpu::BufferUsages::UNIFORM,
                        )
                    });
                    if old.is_none() {
                        metrics.effect_uniform_upload_bytes += bytes.len() as u64;
                    }
                    let (a, b, target) = match pass_index {
                        0 => (input, input, &textures[h]),
                        1 => (&textures[h], &textures[h], &textures[v]),
                        _ => (input, &textures[v], &textures[output]),
                    };
                    let k = kernels[pass_index].as_ref().ok_or(Error::ResourceDomain)?;
                    let mut entries = vec![
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(a.view()),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::TextureView(target.view()),
                        },
                        entry(2, &buffer),
                    ];
                    if pass_index == 2 {
                        entries = vec![
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: wgpu::BindingResource::TextureView(a.view()),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: wgpu::BindingResource::TextureView(b.view()),
                            },
                            wgpu::BindGroupEntry {
                                binding: 2,
                                resource: wgpu::BindingResource::TextureView(target.view()),
                            },
                            entry(3, &buffer),
                        ];
                    }
                    passes.push(Pass {
                        pipeline: k.pipeline.clone(),
                        binding: bind(d, &k.layout, &entries),
                    });
                    uniforms.push(Uniform { bytes, buffer });
                }
            }
            current = Some(output);
        }
        if let Some(e) = scope.pop().await {
            return Err(e.into());
        }
        self.kernels = kernels;
        self.textures = textures;
        if replace || topology_changed {
            self.completed = None;
        }
        self.topology = kinds;
        Ok(Some(PreparedEffect {
            passes,
            output: self.textures[output].clone(),
            hit,
            uniforms,
            key,
            groups,
        }))
    }
    pub fn commit(&mut self, p: &PreparedEffect) {
        if !p.hit {
            self.uniforms = p.uniforms.clone();
        }
        self.completed = if p.key.content == 0 {
            None
        } else {
            Some(p.key)
        };
    }
}
fn kernel(d: &wgpu::Device, source: &'static str, shadow: bool) -> Kernel {
    let uniform = if shadow { 3 } else { 2 };
    let mut entries = Vec::new();
    for binding in 0..uniform {
        entries.push(wgpu::BindGroupLayoutEntry {
            binding,
            visibility: wgpu::ShaderStages::COMPUTE,
            ty: if binding == uniform - 1 {
                wgpu::BindingType::StorageTexture {
                    access: wgpu::StorageTextureAccess::WriteOnly,
                    format: wgpu::TextureFormat::Rgba8Unorm,
                    view_dimension: wgpu::TextureViewDimension::D2,
                }
            } else {
                wgpu::BindingType::Texture {
                    sample_type: wgpu::TextureSampleType::Float { filterable: false },
                    view_dimension: wgpu::TextureViewDimension::D2,
                    multisampled: false,
                }
            },
            count: None,
        });
    }
    entries.push(wgpu::BindGroupLayoutEntry {
        binding: uniform,
        visibility: wgpu::ShaderStages::COMPUTE,
        ty: wgpu::BindingType::Buffer {
            ty: wgpu::BufferBindingType::Uniform,
            has_dynamic_offset: true,
            min_binding_size: std::num::NonZeroU64::new(if shadow { 32 } else { 16 }),
        },
        count: None,
    });
    let layout = d.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
        label: Some("Native direct canonical effect layout"),
        entries: &entries,
    });
    let pl = d.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
        label: Some("Native direct effect slots"),
        bind_group_layouts: &[Some(&layout)],
        immediate_size: 0,
    });
    let shader = d.create_shader_module(wgpu::ShaderModuleDescriptor {
        label: Some("Native original effect WGSL"),
        source: wgpu::ShaderSource::Wgsl(source.into()),
    });
    let pipeline = d.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
        label: Some("Native direct effect"),
        layout: Some(&pl),
        module: &shader,
        entry_point: Some("main"),
        compilation_options: Default::default(),
        cache: None,
    });
    Kernel { layout, pipeline }
}
