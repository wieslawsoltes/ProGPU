//! Direct advanced blending uses the original quantized uniform clear backdrop.
//! It is distinct from retained-scene destination texture sampling.
use super::*;
#[derive(Clone)]
struct Key {
    bytes: Vec<u8>,
    view: Option<wgpu::TextureView>,
}
impl Key {
    fn same(&self, other: &Self) -> bool {
        self.bytes == other.bytes && self.view == other.view
    }
}
#[derive(Default)]
pub(super) struct AdvancedCache {
    pipeline: Option<wgpu::RenderPipeline>,
    layout: Option<wgpu::BindGroupLayout>,
    source: Option<NativeImageTexture>,
    completed: Option<Key>,
    uniform: Option<([u8; 32], wgpu::Buffer)>,
}
pub(super) struct PreparedAdvanced {
    pub source: NativeImageTexture,
    pub hit: bool,
    key: Key,
    cacheable: bool,
    pipeline: wgpu::RenderPipeline,
    binding: wgpu::BindGroup,
    uniform: [u8; 32],
    buffer: wgpu::Buffer,
}
impl AdvancedCache {
    pub fn invalidate(&mut self) {
        self.completed = None;
    }
    pub async fn prepare(
        &mut self,
        d: &wgpu::Device,
        format: wgpu::TextureFormat,
        frame: NativeDirectFrame,
        state: &NativeResolvedDirectState<NativeImageTexture>,
        metrics: &mut NativeDirectRenderMetrics,
    ) -> Result<PreparedAdvanced, Error> {
        let scope = d.push_error_scope(wgpu::ErrorFilter::Validation);
        let (layout, pipeline) =
            if let (Some(layout), Some(pipeline)) = (&self.layout, &self.pipeline) {
                (layout.clone(), pipeline.clone())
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
                (layout, pipeline)
            };
        let replaced = self.source.as_ref().is_none_or(|s| s.size() != frame.size);
        let source = if replaced {
            let source = texture(
                d,
                frame.size,
                format,
                wgpu::TextureUsages::RENDER_ATTACHMENT,
            )?;
            metrics.texture_allocations += 1;
            metrics.texture_bytes += u64::from(frame.size[0]) * u64::from(frame.size[1]) * 4;
            source
        } else {
            self.source.as_ref().ok_or(Error::ResourceDomain)?.clone()
        };
        let key = key(state)?;
        let cacheable = state.group_revision != 0;
        let hit =
            !replaced && cacheable && self.completed.as_ref().is_some_and(|old| old.same(&key));
        let c = frame.clear_color;
        let mut uniform = [0; 32];
        for (bytes, v) in uniform[..16].chunks_exact_mut(4).zip([c.r, c.g, c.b, c.a]) {
            bytes.copy_from_slice(&((v.clamp(0.0, 1.0) * 255.0).round() / 255.0).to_le_bytes());
        }
        uniform[16..20].copy_from_slice(&state.group_blend_mode.to_le_bytes());
        let old = self.uniform.as_ref().filter(|(u, _)| *u == uniform);
        let buffer = old.map(|(_, b)| b.clone()).unwrap_or_else(|| {
            upload(
                d,
                "Native direct quantized backdrop",
                &uniform,
                wgpu::BufferUsages::UNIFORM,
            )
        });
        if old.is_none() {
            metrics.group_uniform_upload_bytes += 32;
        }
        let binding = bind(
            d,
            &layout,
            &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(source.view()),
                },
                entry(1, &buffer),
            ],
        );
        if let Some(e) = scope.pop().await {
            return Err(e.into());
        }
        self.layout = Some(layout);
        self.pipeline = Some(pipeline.clone());
        Ok(PreparedAdvanced {
            source,
            hit,
            key,
            cacheable,
            pipeline,
            binding,
            uniform,
            buffer,
        })
    }
    pub fn commit(&mut self, p: &PreparedAdvanced) {
        self.source = Some(p.source.clone());
        self.completed = if p.cacheable {
            Some(p.key.clone())
        } else {
            None
        };
        self.uniform = Some((p.uniform, p.buffer.clone()));
    }
}
impl PreparedAdvanced {
    pub fn encode(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        target: &wgpu::TextureView,
        clear: wire::Color,
        state: &NativeResolvedDirectState<NativeImageTexture>,
    ) {
        let mut pass = begin(encoder, target, color(clear));
        scissor(&mut pass, state);
        pass.set_pipeline(&self.pipeline);
        pass.set_bind_group(0, &self.binding, &[]);
        pass.draw(0..3, 0..1);
    }
}
fn key(s: &NativeResolvedDirectState<NativeImageTexture>) -> Result<Key, Error> {
    let mut bytes = Vec::new();
    bytes.try_reserve(1024).map_err(|_| Error::Capacity)?;
    bytes.extend_from_slice(&s.group_revision.to_le_bytes());
    bytes.extend_from_slice(&s.group_opacity.to_le_bytes());
    bytes.push(u8::from(s.group_mask.is_some()));
    let mut view = None;
    if let Some(m) = &s.group_mask {
        view = m.texture.as_ref().map(|t| t.view().clone());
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
    Ok(Key { bytes, view })
}
