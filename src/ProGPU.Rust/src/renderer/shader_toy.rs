//! Final-device ShaderToy draws use the canonical wrapper and original masks.

use super::*;
use crate::{scene::LayerBlend, shader_toy::ShaderToyProgram};
use std::{
    collections::{HashMap, VecDeque},
    ops::Range,
};

type PipelineKey = (ShaderToyProgram, LayerBlend, wgpu::TextureFormat, u32);

pub(crate) struct ShaderToyState {
    pipeline_layout: wgpu::PipelineLayout,
    frame: wgpu::BindGroupLayout,
    parameters: wgpu::BindGroupLayout,
    no_mask: wgpu::BindGroup,
    modules: HashMap<(ShaderToyProgram, bool), wgpu::ShaderModule>,
    pipelines: HashMap<PipelineKey, wgpu::RenderPipeline>,
    order: VecDeque<PipelineKey>,
}

struct ToyDraw {
    parameters: wgpu::BindGroup,
    coverage: wgpu::BindGroup,
    pipeline: wgpu::RenderPipeline,
    indices: Range<u32>,
}

pub(crate) struct PreparedShaderToys {
    frame: wgpu::BindGroup,
    draws: Vec<Option<ToyDraw>>,
}

impl PreparedShaderToys {
    pub(crate) fn draw(
        &self,
        pass: &mut wgpu::RenderPass<'_>,
        vertices: &wgpu::Buffer,
        indices: &wgpu::Buffer,
        index: usize,
    ) -> Result<bool, Error> {
        if let Some(draw) = self.draws.get(index).ok_or(Error::ResourceDomain)? {
            pass.set_pipeline(&draw.pipeline);
            pass.set_bind_group(0, &self.frame, &[]);
            pass.set_bind_group(1, &draw.parameters, &[]);
            pass.set_bind_group(2, &draw.coverage, &[]);
            pass.set_vertex_buffer(0, vertices.slice(..));
            pass.set_index_buffer(indices.slice(..), wgpu::IndexFormat::Uint32);
            pass.draw_indexed(draw.indices.clone(), 0, 0..1);
            return Ok(true);
        }
        Ok(false)
    }

    pub(super) fn draw_count(&self, index: usize) -> Result<u32, Error> {
        Ok(u32::from(
            self.draws
                .get(index)
                .ok_or(Error::ResourceDomain)?
                .is_some(),
        ))
    }
}

fn uniform_layout(
    device: &wgpu::Device,
    visibility: wgpu::ShaderStages,
    size: u64,
) -> wgpu::BindGroupLayout {
    device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
        label: Some("ProGPU ShaderToy uniforms layout"),
        entries: &[wgpu::BindGroupLayoutEntry {
            binding: 0,
            visibility,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Uniform,
                has_dynamic_offset: false,
                min_binding_size: std::num::NonZeroU64::new(size),
            },
            count: None,
        }],
    })
}

fn uniform_binding(
    device: &wgpu::Device,
    layout: &wgpu::BindGroupLayout,
    buffer: &wgpu::Buffer,
) -> wgpu::BindGroup {
    device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("ProGPU immutable ShaderToy uniforms"),
        layout,
        entries: &[wgpu::BindGroupEntry {
            binding: 0,
            resource: buffer.as_entire_binding(),
        }],
    })
}

impl ShaderToyState {
    fn new(device: &wgpu::Device, no_mask: wgpu::BindGroup) -> Self {
        let frame = uniform_layout(device, wgpu::ShaderStages::VERTEX, 192);
        let parameters = uniform_layout(device, wgpu::ShaderStages::FRAGMENT, 64);
        let mask = layout::mask(device);
        let pipeline_layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("ProGPU ShaderToy pipeline layout"),
            bind_group_layouts: &[Some(&frame), Some(&parameters), Some(&mask)],
            immediate_size: 0,
        });
        Self {
            pipeline_layout,
            frame,
            parameters,
            no_mask,
            modules: HashMap::new(),
            pipelines: HashMap::new(),
            order: VecDeque::new(),
        }
    }

    pub(crate) fn for_static(device: &wgpu::Device, queue: &wgpu::Queue) -> Result<Self, Error> {
        let no_mask = mask::MaskState::new(device).binding(
            device,
            queue,
            &Default::default(),
            &mut Default::default(),
            &mut Default::default(),
        )?;
        Ok(Self::new(device, no_mask))
    }

    async fn pipeline(
        &mut self,
        device: &wgpu::Device,
        format: wgpu::TextureFormat,
        samples: u32,
        program: &ShaderToyProgram,
        blend: LayerBlend,
    ) -> Result<wgpu::RenderPipeline, Error> {
        let key = (program.clone(), blend, format, samples);
        if let Some(pipeline) = self.pipelines.get(&key) {
            return Ok(pipeline.clone());
        }
        let premultiplied = pipeline_premultiplied(blend);
        let blend = blend.managed_draw_state(premultiplied)?;
        let module_key = (program.clone(), premultiplied);
        let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
        let module = self.modules.get(&module_key).cloned().unwrap_or_else(|| {
            device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some(program.key()),
                source: wgpu::ShaderSource::Wgsl(program.assemble(premultiplied).into()),
            })
        });
        let attributes = wgpu::vertex_attr_array![0 => Float32x2, 1 => Float32x4, 2 => Float32x2];
        let pipeline = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("ProGPU original ShaderToy"),
            layout: Some(&self.pipeline_layout),
            vertex: wgpu::VertexState {
                module: &module,
                entry_point: Some("vs_main"),
                compilation_options: Default::default(),
                buffers: &[Some(wgpu::VertexBufferLayout {
                    array_stride: size_of::<VectorVertex>() as u64,
                    step_mode: wgpu::VertexStepMode::Vertex,
                    attributes: &attributes,
                })],
            },
            fragment: Some(wgpu::FragmentState {
                module: &module,
                entry_point: Some("fs_main"),
                compilation_options: Default::default(),
                targets: &[Some(wgpu::ColorTargetState {
                    format,
                    blend: Some(blend),
                    write_mask: wgpu::ColorWrites::ALL,
                })],
            }),
            primitive: Default::default(),
            depth_stencil: None,
            multisample: wgpu::MultisampleState {
                count: samples,
                ..Default::default()
            },
            multiview_mask: None,
            cache: None,
        });
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        if self.order.len() == 128
            && let Some(old) = self.order.pop_front()
        {
            self.pipelines.remove(&old);
            let alpha = pipeline_premultiplied(old.1);
            if !self.order.iter().any(|(program, blend, _, _)| {
                *program == old.0 && pipeline_premultiplied(*blend) == alpha
            }) {
                self.modules.remove(&(old.0, alpha));
            }
        }
        self.modules.insert(module_key, module);
        self.order.push_back(key.clone());
        self.pipelines.insert(key, pipeline.clone());
        Ok(pipeline)
    }

    fn parameters(
        &self,
        device: &wgpu::Device,
        uniforms: &crate::shader_toy::ShaderToyUniforms,
    ) -> wgpu::BindGroup {
        let uniform = advanced::buffer(
            device,
            "ProGPU ShaderToy parameter record",
            bytemuck::bytes_of(uniforms),
            wgpu::BufferUsages::UNIFORM,
        );
        uniform_binding(device, &self.parameters, &uniform)
    }

    pub(crate) async fn prepare_static(
        &mut self,
        device: &wgpu::Device,
        format: wgpu::TextureFormat,
        samples: u32,
        uniform: &wgpu::Buffer,
        source: &[crate::scene::shader_toy::CompiledShaderToy],
    ) -> Result<PreparedShaderToys, Error> {
        let frame = uniform_binding(device, &self.frame, uniform);
        let mut draws = Vec::new();
        draws
            .try_reserve_exact(source.len())
            .map_err(|_| Error::Capacity)?;
        for toy in source {
            let program = &toy.draw.program;
            if program.key().is_empty() {
                draws.push(None);
                continue;
            }
            let pipeline = self
                .pipeline(device, format, samples, program, LayerBlend::SrcOver)
                .await?;
            draws.push(Some(ToyDraw {
                parameters: self.parameters(device, &toy.draw.uniforms),
                coverage: self.no_mask.clone(),
                pipeline,
                indices: toy.indices.clone(),
            }));
        }
        Ok(PreparedShaderToys { frame, draws })
    }
}

fn pipeline_premultiplied(blend: LayerBlend) -> bool {
    matches!(
        blend,
        LayerBlend::DstOver | LayerBlend::Multiply | LayerBlend::Screen
    )
}

impl Renderer {
    pub(super) fn preflight_shader_toys(
        &self,
        scene: &Scene,
        frame: RenderFrame,
    ) -> Result<(), Error> {
        let mut draws = scene.shader_toys().peekable();
        if draws.peek().is_none() {
            return Ok(());
        }
        let (states, changes) = scene.compile_states(frame.dpi_scale)?;
        let mut current = 0;
        let mut cursor = 0;
        let mut count = 0;
        for (index, draw) in draws {
            for state in changes[cursor..=index].iter().flatten() {
                current = *state;
            }
            cursor = index + 1;
            let state = &states[current];
            if crate::scene::shader_toy::vertices(draw, state.logical_clip)?.is_some() {
                count += 1;
                self.validate_shader_toy_count(count)?;
                mask::preflight_extension_crop(state, frame)?;
            }
        }
        Ok(())
    }

    fn validate_shader_toy_count(&self, count: u64) -> Result<(), Error> {
        let limits = self.device.limits();
        if count > 16384 || limits.max_bind_groups < 3 {
            return Err(Error::Capacity);
        }
        Ok(())
    }

    pub(super) fn validate_shader_toys(
        &self,
        compiled: &CompiledScene,
        frame: RenderFrame,
    ) -> Result<(), Error> {
        let count = compiled.shader_toys.len() as u64;
        if count == 0 {
            return Ok(());
        }
        self.validate_shader_toy_count(count)?;
        for toy in &compiled.shader_toys {
            mask::preflight_extension_crop(&compiled.states[toy.state], frame)?;
        }
        Ok(())
    }

    pub(super) async fn prepare_shader_toys(
        &mut self,
        compiled: &CompiledScene,
        frame: RenderFrame,
        prepared: &mut PreparedScene,
    ) -> Result<(), Error> {
        if compiled.shader_toys.is_empty() {
            return Ok(());
        }
        if self.shader_toys.is_none() {
            let no_mask = self
                .masks
                .get_or_insert_with(|| mask::MaskState::new(&self.device))
                .binding(
                    &self.device,
                    &self.queue,
                    &Default::default(),
                    &mut prepared.metrics,
                    &mut Default::default(),
                )?;
            self.shader_toys = Some(ShaderToyState::new(&self.device, no_mask));
        }
        let engine = self.shader_toys.as_mut().ok_or(Error::ResourceDomain)?;
        let frame_binding = uniform_binding(&self.device, &engine.frame, &prepared.frame_buffer);
        let mut draws = Vec::new();
        draws
            .try_reserve_exact(compiled.shader_toys.len())
            .map_err(|_| Error::Capacity)?;
        let mut cropped_masks = HashMap::new();
        for toy in &compiled.shader_toys {
            let state = &compiled.states[toy.state];
            if toy.draw.program.key().is_empty() || !frame.clip_intersects(state.clip) {
                draws.push(None);
                continue;
            }
            let pipeline = engine
                .pipeline(&self.device, self.format, 1, &toy.draw.program, state.blend)
                .await?;
            let coverage = if state.count == 0 {
                engine.no_mask.clone()
            } else {
                let masks = prepared.masks.as_ref().ok_or(Error::ResourceDomain)?;
                if frame.origin == [0; 2] {
                    masks.states[toy.state]
                        .binding
                        .clone()
                        .ok_or(Error::ResourceDomain)?
                } else if let Some(binding) = cropped_masks.get(&toy.state) {
                    wgpu::BindGroup::clone(binding)
                } else {
                    let mut resolved = masks.resolved[toy.state].clone();
                    resolved.masks[0] = mask::extension_uniforms(&resolved, frame)?;
                    let binding = self.masks.as_mut().ok_or(Error::ResourceDomain)?.binding(
                        &self.device,
                        &self.queue,
                        &resolved,
                        &mut prepared.metrics,
                        &mut Default::default(),
                    )?;
                    cropped_masks.insert(toy.state, binding.clone());
                    binding
                }
            };
            let parameters = engine.parameters(&self.device, &toy.draw.uniforms);
            prepared.metrics.uniform_bytes +=
                size_of::<crate::shader_toy::ShaderToyUniforms>() as u64;
            draws.push(Some(ToyDraw {
                parameters,
                coverage,
                pipeline,
                indices: toy.indices.clone(),
            }));
        }
        prepared.shader_toys = Some(PreparedShaderToys {
            frame: frame_binding,
            draws,
        });
        Ok(())
    }
}
