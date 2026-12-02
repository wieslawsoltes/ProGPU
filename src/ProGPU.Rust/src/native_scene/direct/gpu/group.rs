//! Original direct retained group content and final clip ordering.
use super::*;
use bytemuck::Zeroable;
#[derive(Clone, Copy)]
struct ContentKey {
    family: u32,
    revision: u32,
    dpi: f32,
    opacity: f32,
}
#[derive(Clone)]
struct Quad {
    bytes: Arc<[u8]>,
    vertices: wgpu::Buffer,
    indices: wgpu::Buffer,
}
#[derive(Default)]
pub(super) struct GroupCache {
    source: Option<NativeImageTexture>,
    content: Option<ContentKey>,
    quad: Option<Quad>,
}
pub(super) struct PreparedGroup {
    pub source: NativeImageTexture,
    effect: Option<effects::PreparedEffect>,
    mask: Option<Arc<NativeMaskBinding>>,
    quad: Quad,
    frame: Arc<FrameBindings>,
    source_binding: wgpu::BindGroup,
    pipeline: Option<wgpu::RenderPipeline>,
    advanced: Option<advanced::PreparedAdvanced>,
    key: ContentKey,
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
    ) -> Result<Option<PreparedGroup>, Error> {
        if !uses_group(state) {
            return Ok(None);
        }
        let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
        let replaced = self
            .group
            .source
            .as_ref()
            .is_none_or(|t| t.size() != frame.size);
        let source = if replaced {
            let source = texture(
                &self.device,
                frame.size,
                self.format.texture_format(),
                wgpu::TextureUsages::RENDER_ATTACHMENT,
            )?;
            metrics.texture_allocations += 1;
            metrics.texture_bytes += u64::from(frame.size[0]) * u64::from(frame.size[1]) * 4;
            source
        } else {
            self.group
                .source
                .as_ref()
                .ok_or(Error::ResourceDomain)?
                .clone()
        };
        let key = ContentKey {
            family,
            revision: state.group_revision,
            dpi: frame.dpi_scale,
            opacity: state.opacity,
        };
        metrics.content_cache_hit = !replaced
            && key.revision != 0
            && self.group.content.is_some_and(|old| {
                old.family == key.family
                    && old.revision == key.revision
                    && old.dpi == key.dpi
                    && old.opacity == key.opacity
            });
        if !metrics.content_cache_hit {
            self.effects.completed = None;
            self.advanced.invalidate();
        }
        let logical = frame.size.map(|v| v as f32 / frame.dpi_scale);
        let vertices: [[u32; 2]; 4] = [[0, 0], [1, 0], [1, 1], [0, 1]];
        let vertices = vertices.map(|c| VectorVertex {
            position: [
                if c[0] == 0 { 0.0 } else { logical[0] },
                if c[1] == 0 { 0.0 } else { logical[1] },
            ],
            color: [state.group_opacity, 1.0, 0.0, state.group_opacity],
            texture_coordinate: c.map(|v| v as f32),
            stroke_thickness: 1.0,
            ..VectorVertex::zeroed()
        });
        let bytes: &[u8] = bytemuck::cast_slice(&vertices);
        let quad = if let Some(prior) = self
            .group
            .quad
            .as_ref()
            .filter(|q| q.bytes.as_ref() == bytes)
        {
            prior.clone()
        } else {
            let indices = self
                .group
                .quad
                .as_ref()
                .map(|q| q.indices.clone())
                .unwrap_or_else(|| {
                    upload(
                        &self.device,
                        "Native direct group quad indices",
                        bytemuck::cast_slice(&[0u32, 1, 2, 0, 2, 3]),
                        wgpu::BufferUsages::INDEX,
                    )
                });
            metrics.group_vertex_upload_bytes += bytes.len() as u64;
            Quad {
                bytes: Arc::from(bytes),
                vertices: upload(
                    &self.device,
                    "Native direct group quad",
                    bytes,
                    wgpu::BufferUsages::VERTEX,
                ),
                indices,
            }
        };
        if let Some(e) = scope.pop().await {
            return Err(e.into());
        }
        let effect = self
            .effects
            .prepare(
                &self.device,
                &source,
                state,
                frame.dpi_scale,
                metrics.content_cache_hit,
                metrics,
            )
            .await?;
        let mask = if let Some(mask) = &state.group_mask {
            Some(self.group_mask(mask, frame, metrics).await?)
        } else {
            None
        };
        let selected = effect.as_ref().map_or(&source, |e| &e.output);
        let pipelines = self.pipelines.as_mut().ok_or(Error::ResourceDomain)?;
        let advanced = is_advanced_group_blend(state.group_blend_mode)
            && state.group_opacity != 0.0
            && state.has_drawable_clip;
        let mode = if advanced {
            BLEND_SRC_OVER
        } else {
            state.group_blend_mode
        };
        let pipeline = if state.group_opacity != 0.0 && state.has_drawable_clip {
            Some(
                pipelines
                    .prepare(NativeRenderPipeline::Group(NativeGroupPipeline {
                        blend_mode: mode,
                        masked: mask.is_some(),
                        coverage_only: false,
                        channels: NativeWriteChannels::All,
                        linear_byte_opacity: false,
                    }))
                    .await?
                    .0,
            )
        } else {
            None
        };
        let source_binding = texture_binding(
            &self.device,
            &pipelines.layouts().image.texture,
            selected,
            false,
        );
        let advanced = if advanced {
            Some(
                self.advanced
                    .prepare(
                        &self.device,
                        self.format.texture_format(),
                        frame,
                        state,
                        metrics,
                    )
                    .await?,
            )
        } else {
            None
        };
        Ok(Some(PreparedGroup {
            source,
            effect,
            mask,
            quad,
            frame: bindings.clone(),
            source_binding,
            pipeline,
            advanced,
            key,
        }))
    }
    pub(super) fn commit_group(&mut self, group: &PreparedGroup, _frame: &PreparedDirectFrame) {
        self.group.source = Some(group.source.clone());
        self.group.quad = Some(group.quad.clone());
        self.group.content = (group.key.revision != 0).then_some(group.key);
        if let Some(effect) = &group.effect {
            self.effects.commit(effect);
        } else {
            self.effects.completed = None;
        }
        if let Some(advanced) = &group.advanced {
            self.advanced.commit(advanced);
        }
    }
}
impl PreparedGroup {
    pub(super) fn frame_bindings(&self) -> &Arc<FrameBindings> {
        &self.frame
    }
    fn draw<'a>(&'a self, pass: &mut wgpu::RenderPass<'a>) {
        let Some(pipeline) = &self.pipeline else {
            return;
        };
        pass.set_pipeline(pipeline);
        pass.set_bind_group(0, &self.frame.frame, &[]);
        pass.set_bind_group(1, &self.source_binding, &[]);
        if let Some(mask) = &self.mask {
            pass.set_bind_group(2, mask.bind_group(), &[]);
        }
        pass.set_vertex_buffer(0, self.quad.vertices.slice(..));
        pass.set_index_buffer(self.quad.indices.slice(..), wgpu::IndexFormat::Uint32);
        pass.draw_indexed(0..6, 0, 0..1);
    }
    pub fn encode(
        &self,
        _engine: &NativeDirectRenderer,
        encoder: &mut wgpu::CommandEncoder,
        frame: &PreparedDirectFrame,
        metrics: &mut NativeDirectRenderMetrics,
    ) -> Result<(), Error> {
        if let Some(effect) = &self.effect {
            effect.encode(encoder, metrics);
        }
        if let Some(advanced) = &self.advanced {
            if !advanced.hit {
                let mut pass = begin(encoder, advanced.source.view(), wgpu::Color::TRANSPARENT);
                self.draw(&mut pass);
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
                self.draw(&mut pass);
                metrics.composite_passes += 1;
            }
            metrics.render_passes += 1;
        }
        Ok(())
    }
    pub fn retain_submitted(&self, queue: &wgpu::Queue) {
        self.source.retain_submitted(queue);
        if let Some(effect) = &self.effect {
            effect.output.retain_submitted(queue);
        }
        if let Some(mask) = &self.mask {
            mask.source().retain_submitted(queue);
        }
        if let Some(advanced) = &self.advanced {
            advanced.source.retain_submitted(queue);
        }
    }
}
