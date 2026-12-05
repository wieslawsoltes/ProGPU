//! Original source-ordered clip spans, with immutable GPU/source owners.
use super::frames::NativeSceneFrames;
use super::*;
use crate::native_scene::{
    engine_resources::PreparedNativeMask,
    execution::{NativeReplayBundle, NativeReplayDraw, NativeReplayOperation, NativeReplayPlan},
};
mod cache;
mod recording;
use cache::KeptSpanBundle;
pub(super) use cache::{SpanBundleBatch, SpanBundleCache};
use recording::GpuSpanCommands;
pub(super) use recording::{SpanRecorder, SpanReplayState, SpanResourceTable};

enum PreparedSpan {
    TwoD {
        commands: GpuOwner<GpuSpanCommands>,
        kept: Option<GpuOwner<KeptSpanBundle>>,
    },
    ThreeD {
        bundle: wgpu::RenderBundle,
        encoded_draws: u64,
    },
}

/// One original clip span and its actual current source generation. Ordinary
/// spans start as direct command lists. Depth spans use immediate bundles.
pub struct PreparedNativeReplayBundle {
    source: Arc<NativeReplayPlan>,
    operation_index: usize,
    pages: Arc<PreparedNativeScenePages>,
    frame: Arc<NativeFrameBindings>,
    glyph_frame: Option<Arc<NativeGlyphFrameBindings>>,
    mask: Option<Arc<PreparedNativeMask>>,
    prepared: PreparedSpan,
}
impl PreparedNativeReplayBundle {
    /// The actual target's frame binding is supplied by the ordered executor.
    /// Every merged range has already passed original CPU adjacency admission;
    /// the draw builders independently bound it against its immutable GPU page.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "The public replay bundle retains the exact prepared frame, pages and shared mask owners"
        )
    )]
    pub(crate) async fn prepare(
        pipelines: &mut NativePipelineCache,
        source: Arc<NativeReplayPlan>,
        operation_index: usize,
        pages: Arc<PreparedNativeScenePages>,
        frames: &NativeSceneFrames,
        mask: Option<Arc<PreparedNativeMask>>,
        batch: &mut SpanBundleBatch<'_>,
    ) -> Result<Arc<Self>, Error> {
        let NativeReplayOperation::Bundle(span) = source
            .operations()
            .get(operation_index)
            .ok_or(Error::InvalidInput)?
        else {
            return Err(Error::InvalidInput);
        };
        let frame = frames.frame(span.target)?.clone();
        if !Arc::ptr_eq(&source, frames.source())
            || !Arc::ptr_eq(source.source(), pages.source().source())
            || !Arc::ptr_eq(frame.material(), pages.material())
            || frame.material().device() != pipelines.device()
            || source.source().options().format.texture_format() != pipelines.target_format()
            || !span.scissor.drawable
            || span.scissor.width == 0
            || span.scissor.height == 0
        {
            return Err(Error::ResourceDomain);
        }
        match (&span.mask, &mask) {
            (None, None) => {}
            (Some(expected), Some(actual))
                if Arc::ptr_eq(expected, actual.request())
                    && actual.binding().device() == pipelines.device() => {}
            _ => return Err(Error::ResourceDomain),
        }
        let mask_binding = mask.as_ref().map(|m| m.binding().clone());
        let has_glyphs = span
            .draws
            .iter()
            .any(|d| matches!(d, NativeReplayDraw::Glyph { .. }));
        let glyph_frame = if has_glyphs {
            Some(frames.glyph_frame(span.target)?.clone())
        } else {
            None
        };
        if span.draws.is_empty() {
            return Err(Error::InvalidInput);
        }
        let prepared = if span.uses_depth {
            if mask.is_some() {
                return Err(Error::ResourceDomain);
            }
            prepare_three_d(pipelines, &pages, span).await?
        } else {
            let mut recorder = SpanRecorder::default();
            for draw in span.draws.iter() {
                let prepared = match *draw {
                    NativeReplayDraw::Vector {
                        command_index,
                        draw,
                    } => PreparedNativeDraw::vector_range(
                        pipelines,
                        pages.vector().ok_or(Error::ResourceDomain)?.clone(),
                        command_index,
                        draw,
                        frame.clone(),
                        mask_binding.clone(),
                    )
                    .await?
                    .ok_or(Error::InvalidInput)?,
                    NativeReplayDraw::Path {
                        command_index,
                        draw,
                    } => {
                        PreparedNativeDraw::path_range(
                            pipelines,
                            pages.paths().ok_or(Error::ResourceDomain)?.clone(),
                            command_index,
                            draw,
                            frame.clone(),
                            mask_binding.clone(),
                        )
                        .await?
                    }
                    NativeReplayDraw::Glyph {
                        command_index,
                        draw,
                    } => {
                        PreparedNativeDraw::glyph_range(
                            pipelines,
                            glyph_frame.as_ref().ok_or(Error::ResourceDomain)?.clone(),
                            command_index,
                            draw,
                            mask_binding.clone(),
                        )
                        .await?
                    }
                    NativeReplayDraw::Image(index) => {
                        PreparedNativeDraw::image(
                            pipelines,
                            pages.images().ok_or(Error::ResourceDomain)?.clone(),
                            index as usize,
                            frame.clone(),
                            mask_binding.clone(),
                        )
                        .await?
                    }
                    NativeReplayDraw::ThreeD(_) => return Err(Error::InvalidInput),
                };
                prepared.record_span(&mut recorder, &mut batch.resources)?;
            }
            let commands = recorder.finish(span.draws.len(), mask_binding)?;
            let kept = batch
                .select(pipelines.device(), pipelines.target_format(), &commands)
                .await?;
            PreparedSpan::TwoD { commands, kept }
        };
        Ok(Arc::new(Self {
            source,
            operation_index,
            pages,
            frame,
            glyph_frame,
            mask,
            prepared,
        }))
    }

    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "Promoting a bundle retains the same public replay owner and its bound resources"
        )
    )]
    pub(crate) async fn promote(
        self: &Arc<Self>,
        pipelines: &NativePipelineCache,
        batch: &mut SpanBundleBatch<'_>,
    ) -> Result<Arc<Self>, Error> {
        let PreparedSpan::TwoD {
            commands,
            kept: None,
        } = &self.prepared
        else {
            return Ok(self.clone());
        };
        if self.frame.material().device() != pipelines.device()
            || self.source.source().options().format.texture_format() != pipelines.target_format()
        {
            return Err(Error::ResourceDomain);
        }
        let Some(kept) = batch
            .select(pipelines.device(), pipelines.target_format(), commands)
            .await?
        else {
            return Ok(self.clone());
        };
        Ok(Arc::new(Self {
            source: self.source.clone(),
            operation_index: self.operation_index,
            pages: self.pages.clone(),
            frame: self.frame.clone(),
            glyph_frame: self.glyph_frame.clone(),
            mask: self.mask.clone(),
            prepared: PreparedSpan::TwoD {
                commands: commands.clone(),
                kept: Some(kept),
            },
        }))
    }

    /// Borrow the exact original clip span used to build these GPU commands.
    pub fn source(&self) -> &NativeReplayBundle {
        match &self.source.operations()[self.operation_index] {
            NativeReplayOperation::Bundle(span) => span,
            _ => unreachable!("prepared bundle operation"),
        }
    }
    /// Borrow the retained draw-family resource pages consumed by the span.
    pub fn pages(&self) -> &Arc<PreparedNativeScenePages> {
        &self.pages
    }
    /// Borrow the actual frame and materials binding used by the span.
    pub fn frame(&self) -> &Arc<NativeFrameBindings> {
        &self.frame
    }
    /// Borrow the glyph paint frame if selected by an ordinary glyph draw.
    pub fn glyph_frame(&self) -> Option<&Arc<NativeGlyphFrameBindings>> {
        self.glyph_frame.as_ref()
    }
    /// Borrow the exact mask owner, when the span is masked.
    pub fn mask(&self) -> Option<&Arc<PreparedNativeMask>> {
        self.mask.as_ref()
    }
    /// Count merged original draw ranges in the span.
    pub fn command_ranges(&self) -> usize {
        self.source().draws.len()
    }
    /// Actual GPU draws in this span. A native mesh command may
    /// contain several records and an additional occluded-edge draw per record.
    pub fn encoded_draw_count(&self) -> u64 {
        match &self.prepared {
            PreparedSpan::TwoD { commands, .. } => commands.draw_count() as u64,
            PreparedSpan::ThreeD { encoded_draws, .. } => *encoded_draws,
        }
    }
    /// Report whether this span executes a retained WebGPU render bundle.
    pub fn uses_render_bundle(&self) -> bool {
        !matches!(&self.prepared, PreparedSpan::TwoD { kept: None, .. })
    }
    /// Caller has selected the exact target/depth attachment and viewport. Source
    /// mask/coverage work must precede this consumer; no callback or upload occurs.
    pub fn encode(&self, pass: &mut wgpu::RenderPass<'_>) {
        self.encode_in_pass(pass, &mut SpanReplayState::default())
            .expect("admitted native span commands");
    }

    pub(crate) fn encode_in_pass(
        &self,
        pass: &mut wgpu::RenderPass<'_>,
        state: &mut SpanReplayState,
    ) -> Result<(), Error> {
        let clip = self.source().scissor;
        pass.set_scissor_rect(clip.x, clip.y, clip.width, clip.height);
        let bundle = match &self.prepared {
            PreparedSpan::TwoD {
                commands,
                kept: None,
            } => {
                return commands.encode_pass(pass, state);
            }
            PreparedSpan::TwoD {
                kept: Some(kept), ..
            } => &kept.bundle,
            PreparedSpan::ThreeD { bundle, .. } => bundle,
        };
        pass.execute_bundles(std::iter::once(bundle));
        *state = SpanReplayState::default();
        Ok(())
    }
    /// Retain the recorded commands and referenced resource pages through submission.
    pub fn retain_submitted(self: &Arc<Self>, queue: &wgpu::Queue) {
        let owner = self.clone();
        crate::submission::retain_submitted(queue, owner);
    }
}

async fn prepare_three_d(
    pipelines: &NativePipelineCache,
    pages: &PreparedNativeScenePages,
    span: &NativeReplayBundle,
) -> Result<PreparedSpan, Error> {
    let page = pages.three_d().ok_or(Error::ResourceDomain)?;
    if page.device() != pipelines.device() || page.target_format() != pipelines.target_format() {
        return Err(Error::ResourceDomain);
    }
    let scope = pipelines
        .device()
        .push_error_scope(wgpu::ErrorFilter::Validation);
    let mut encoder =
        pipelines
            .device()
            .create_render_bundle_encoder(&wgpu::RenderBundleEncoderDescriptor {
                label: Some("Native retained 3D clip span"),
                color_formats: &[Some(pipelines.target_format())],
                depth_stencil: Some(wgpu::RenderBundleDepthStencil {
                    format: wgpu::TextureFormat::Depth24Plus,
                    depth_read_only: false,
                    stencil_read_only: false,
                }),
                sample_count: 1,
                multiview: None,
            });
    let mut encoded_draws = 0;
    for draw in span.draws.iter() {
        let NativeReplayDraw::ThreeD(index) = *draw else {
            return Err(Error::InvalidInput);
        };
        let records = page.page();
        let draw = records
            .draws()
            .get(index as usize)
            .ok_or(Error::ResourceDomain)?;
        page.encode_bundle_draw(&mut encoder, index as usize)?;
        if draw.frame.command().record.kind == SCENE_COMMAND_DRAW_LINE_3D_BATCH {
            encoded_draws += 1;
        } else {
            for mesh in &records.mesh_draws()
                [draw.first_record as usize..(draw.first_record + draw.record_count) as usize]
            {
                encoded_draws += 1 + u64::from(
                    mesh.topology == MESH_3D_EDGE_LIST
                        && mesh.flags & MESH_3D_EDGE_DISPLAY_OCCLUDED != 0,
                );
            }
        }
    }
    let bundle = encoder.finish(&wgpu::RenderBundleDescriptor {
        label: Some("Native immediate retained 3D span bundle"),
    });
    if let Some(error) = scope.pop().await {
        return Err(error.into());
    }
    Ok(PreparedSpan::ThreeD {
        bundle,
        encoded_draws,
    })
}

impl GpuMemoryOwner for PreparedNativeReplayBundle {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        // The generation also retains the original pages, frames, and complete
        // mask programs. The span can separately hold an older command owner.
        if let PreparedSpan::TwoD { commands, kept } = &self.prepared {
            commands.visit_gpu_memory(inventory)?;
            kept.visit_gpu_memory(inventory)?;
        }
        Ok(())
    }
}
