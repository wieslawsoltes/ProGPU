//! Original direct group storage, draw order and submitted content identity.
use super::{mask::PreparedGroupMask, *};
use bytemuck::Zeroable;

const QUAD_BYTES: usize = 4 * size_of::<VectorVertex>();

#[derive(Clone, Copy, PartialEq)]
struct ContentKey {
    family: u32,
    revision: u32,
    dpi: f32,
    opacity: f32,
}

#[derive(Clone)]
pub(super) struct SampledTexture {
    pub image: NativeImageTexture,
    binding: wgpu::BindGroup,
}
impl SampledTexture {
    pub fn new(
        pipelines: &NativePipelineCache,
        sampler: &wgpu::Sampler,
        image: NativeImageTexture,
    ) -> Self {
        let binding = bind(
            pipelines.device(),
            &pipelines.layouts().image.texture,
            &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::Sampler(sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::TextureView(image.view()),
                },
            ],
        );
        Self { image, binding }
    }
}

#[derive(Clone)]
struct Quad {
    bytes: [u8; QUAD_BYTES],
    vertices: wgpu::Buffer,
    indices: wgpu::Buffer,
}

#[derive(Default)]
pub(super) struct GroupCache {
    source: Option<SampledTexture>,
    sampler: Option<wgpu::Sampler>,
    content: Option<ContentKey>,
    quad: Option<Quad>,
    generation: u32,
}

impl GroupCache {
    pub fn reset_metrics(&self) -> wire::LayerMetrics {
        let size = self.source.as_ref().map_or([0; 2], |p| p.image.size());
        wire::LayerMetrics {
            struct_size: wire::LayerMetrics::WIRE_SIZE as u32,
            texture_width: size[0],
            texture_height: size[1],
            texture_generation: self.generation,
            allocation_count: self.generation,
            texture_bytes: texture_bytes(size),
            ..Default::default()
        }
    }
}

pub(super) struct PreparedGroup {
    sampled: SampledTexture,
    sampler: wgpu::Sampler,
    effect: Option<effects::PreparedEffect>,
    mask: Option<PreparedGroupMask>,
    quad: Quad,
    quad_dirty: bool,
    frame: Arc<FrameBindings>,
    source_binding: wgpu::BindGroup,
    pipeline: Option<wgpu::RenderPipeline>,
    advanced: Option<advanced::PreparedAdvanced>,
    key: ContentKey,
    generation: u32,
}

pub(super) fn uses_group(state: &NativeResolvedDirectState<NativeImageTexture>) -> bool {
    state.group_opacity < 1.0
        || state.group_revision != 0
        || state.group_mask.is_some()
        || !state.effects.is_empty()
        || state.group_blend_mode != BLEND_SRC_OVER
}

impl NativeDirectRenderer {
    pub(super) async fn prepare_group(
        &mut self,
        frame: NativeDirectFrame,
        state: &NativeResolvedDirectState<NativeImageTexture>,
        family: u32,
        bindings: &Arc<FrameBindings>,
        metrics: &mut NativeDirectRenderMetrics,
    ) -> Result<GpuOwner<PreparedGroup>, Error> {
        let pipelines = self.pipelines.as_ref().ok_or(Error::ResourceDomain)?;
        let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
        let sampler = self.group.sampler.clone().unwrap_or_else(|| {
            self.device.create_sampler(&wgpu::SamplerDescriptor {
                label: Some("Native direct group linear sampler"),
                mag_filter: wgpu::FilterMode::Linear,
                min_filter: wgpu::FilterMode::Linear,
                lod_max_clamp: 0.0,
                ..Default::default()
            })
        });
        let previous = self
            .group
            .source
            .as_ref()
            .filter(|old| old.image.size() == frame.size);
        let replaced = previous.is_none();
        let sampled = if let Some(old) = previous {
            old.clone()
        } else {
            let image = texture(
                &self.device,
                frame.size,
                self.format.texture_format(),
                wgpu::TextureUsages::RENDER_ATTACHMENT
                    | wgpu::TextureUsages::COPY_SRC
                    | wgpu::TextureUsages::COPY_DST,
            )?;
            metrics.texture_allocations += 1;
            metrics.texture_bytes += texture_bytes(frame.size);
            SampledTexture::new(pipelines, &sampler, image)
        };
        let generation = self.group.generation.wrapping_add(u32::from(replaced));
        let key = ContentKey {
            family,
            revision: state.group_revision,
            dpi: frame.dpi_scale,
            opacity: state.opacity,
        };
        let content_hit = !replaced && key.revision != 0 && self.group.content == Some(key);
        metrics.content_cache_hit = content_hit;
        metrics.layer.texture_width = frame.size[0];
        metrics.layer.texture_height = frame.size[1];
        metrics.layer.texture_generation = generation;
        metrics.layer.allocation_count = generation;
        metrics.layer.texture_bytes = texture_bytes(frame.size);
        metrics.layer.cache_hit = u32::from(content_hit);
        metrics.layer.blend_mode = state.group_blend_mode;

        let bytes = quad_bytes(frame, state.group_opacity);
        let quad_dirty = replaced
            || self
                .group
                .quad
                .as_ref()
                .is_none_or(|old| old.bytes != bytes);
        let quad = if let Some(old) = &self.group.quad {
            Quad {
                bytes,
                vertices: old.vertices.clone(),
                indices: old.indices.clone(),
            }
        } else {
            let vertices = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("Native direct retained layer quad"),
                size: QUAD_BYTES as u64,
                usage: wgpu::BufferUsages::VERTEX | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            });
            let indices = upload(
                &self.device,
                "Native direct group quad indices",
                bytemuck::cast_slice(&[0u32, 1, 2, 0, 2, 3]),
                wgpu::BufferUsages::INDEX,
            );
            Quad {
                bytes,
                vertices,
                indices,
            }
        };
        metrics.group_vertex_upload_bytes = u64::from(quad_dirty) * QUAD_BYTES as u64;
        metrics.layer.vertex_upload_bytes = metrics.group_vertex_upload_bytes;
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }

        let effect = self
            .effects
            .prepare(
                pipelines,
                &sampler,
                &sampled.image,
                state,
                frame.dpi_scale,
                content_hit,
                metrics,
            )
            .await?;
        let mask = if let Some(mask) = &state.group_mask {
            Some(self.group_mask(mask, frame, metrics).await?)
        } else {
            None
        };
        let selected = match &effect {
            Some(effect) => effect.output()?,
            None => &sampled,
        };
        let source_binding = selected.binding.clone();
        let drawable = state.group_opacity != 0.0 && state.has_drawable_clip;
        let advanced = if drawable && is_advanced_group_blend(state.group_blend_mode) {
            Some(
                self.advanced
                    .prepare(
                        &self.device,
                        self.format.texture_format(),
                        frame,
                        state,
                        &selected.image,
                        mask.as_ref().map(|m| &m.binding),
                        content_hit && effect.as_ref().is_none_or(effects::PreparedEffect::hit),
                        metrics,
                    )
                    .await?,
            )
        } else {
            None
        };
        let pipeline = if drawable && advanced.as_ref().is_none_or(|advanced| !advanced.hit) {
            let mode = if advanced.is_some() {
                BLEND_SRC_OVER
            } else {
                state.group_blend_mode
            };
            let (pipeline, hit) = self
                .pipelines
                .as_mut()
                .ok_or(Error::ResourceDomain)?
                .prepare(NativeRenderPipeline::Group(NativeGroupPipeline {
                    blend_mode: mode,
                    masked: mask.is_some(),
                    coverage_only: false,
                    channels: NativeWriteChannels::All,
                    linear_byte_opacity: false,
                }))
                .await?;
            if advanced.is_none() {
                metrics.layer.blend_pipeline_cache_hit = u32::from(hit);
            }
            Some(pipeline)
        } else {
            None
        };
        metrics.layer.uniform_upload_bytes = metrics.group_uniform_upload_bytes;
        Ok(GpuOwner::new(PreparedGroup {
            sampled,
            sampler,
            effect,
            mask,
            quad,
            quad_dirty,
            frame: bindings.clone(),
            source_binding,
            pipeline,
            advanced,
            key,
            generation,
        }))
    }

    pub(super) fn commit_group(&mut self, group: &PreparedGroup, content_hit: bool) {
        self.group.source = Some(group.sampled.clone());
        self.group.sampler = Some(group.sampler.clone());
        self.group.quad = Some(group.quad.clone());
        self.group.generation = group.generation;
        self.group.content = (group.key.revision != 0).then_some(group.key);
        self.effects
            .commit(group.source().view(), group.effect.as_ref());
        if let Some(mask) = &group.mask {
            self.group_masks.commit(mask);
        }
        if let Some(advanced) = &group.advanced {
            self.advanced.commit(advanced);
        } else if !content_hit {
            self.advanced.invalidate();
        }
    }
}

impl PreparedGroup {
    pub fn source(&self) -> &NativeImageTexture {
        &self.sampled.image
    }

    pub(super) fn frame_bindings(&self) -> &Arc<FrameBindings> {
        &self.frame
    }

    pub(super) fn write(&self, queue: &wgpu::Queue) {
        if self.quad_dirty {
            queue.write_buffer(&self.quad.vertices, 0, &self.quad.bytes);
        }
        self.frame.write(queue);
        if let Some(mask) = &self.mask {
            mask.write(queue);
        }
        if let Some(effect) = &self.effect {
            effect.write(queue);
        }
        if let Some(advanced) = &self.advanced {
            advanced.write(queue);
        }
    }

    fn draw(&self, pass: &mut wgpu::RenderPass<'_>) -> Result<(), Error> {
        let pipeline = self.pipeline.as_ref().ok_or(Error::ResourceDomain)?;
        pass.set_pipeline(pipeline);
        pass.set_bind_group(0, &self.frame.frame, &[]);
        if let Some(mask) = &self.mask {
            pass.set_bind_group(2, &mask.binding, &[]);
        }
        pass.set_bind_group(1, &self.source_binding, &[]);
        pass.set_vertex_buffer(0, self.quad.vertices.slice(..QUAD_BYTES as u64));
        pass.set_index_buffer(self.quad.indices.slice(..24), wgpu::IndexFormat::Uint32);
        pass.draw_indexed(0..6, 0, 0..1);
        Ok(())
    }

    pub fn encode(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        frame: &PreparedDirectFrame,
        metrics: &mut NativeDirectRenderMetrics,
    ) -> Result<(), Error> {
        if let Some(effect) = &self.effect {
            effect.encode(encoder, metrics)?;
        }
        if let Some(advanced) = &self.advanced {
            if !advanced.hit {
                let mut pass = begin(encoder, advanced.source().view(), wgpu::Color::TRANSPARENT);
                self.draw(&mut pass)?;
                drop(pass);
                metrics.blend_source_passes += 1;
                metrics.render_passes += 1;
            } else {
                metrics.blend_source_cache_hit = true;
            }
            advanced.encode(
                encoder,
                frame.target.view(),
                frame.frame.clear_color,
                &frame.state,
            );
            metrics.render_passes += 1;
            metrics.composite_passes += 1;
        } else {
            let mut pass = begin(encoder, frame.target.view(), color(frame.frame.clear_color));
            if frame.state.group_opacity != 0.0 && frame.state.has_drawable_clip {
                scissor(&mut pass, &frame.state);
                self.draw(&mut pass)?;
                metrics.composite_passes += 1;
            }
            metrics.render_passes += 1;
        }
        metrics.layer.content_pass_count = metrics.content_passes;
        metrics.layer.composite_pass_count = metrics.composite_passes;
        metrics.layer.blend_source_pass_count = metrics.blend_source_passes;
        Ok(())
    }
}

impl GpuMemoryOwner for SampledTexture {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.texture(self.image.texture())
    }
}

impl GpuMemoryOwner for Quad {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.buffer(&self.vertices)?;
        inventory.buffer(&self.indices)
    }
}

impl GpuMemoryOwner for GroupCache {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.source.visit_gpu_memory(inventory)?;
        self.quad.visit_gpu_memory(inventory)
    }
}

impl GpuMemoryOwner for PreparedGroup {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.sampled.visit_gpu_memory(inventory)?;
        self.quad.visit_gpu_memory(inventory)?;
        inventory.buffer(&self.frame.buffer)?;
        self.effect.visit_gpu_memory(inventory)?;
        self.mask.visit_gpu_memory(inventory)?;
        self.advanced.visit_gpu_memory(inventory)
    }
}

fn quad_bytes(frame: NativeDirectFrame, opacity: f32) -> [u8; QUAD_BYTES] {
    let logical = frame.size.map(|v| v as f32 / frame.dpi_scale);
    let corners = [[0u32, 0], [1, 0], [1, 1], [0, 1]];
    let quad = corners.map(|c| VectorVertex {
        position: [
            if c[0] == 0 { 0.0 } else { logical[0] },
            if c[1] == 0 { 0.0 } else { logical[1] },
        ],
        color: [opacity, 1.0, 0.0, opacity],
        texture_coordinate: c.map(|v| v as f32),
        stroke_thickness: 1.0,
        ..VectorVertex::zeroed()
    });
    let mut bytes = [0; QUAD_BYTES];
    bytes.copy_from_slice(bytemuck::cast_slice(&quad));
    bytes
}
