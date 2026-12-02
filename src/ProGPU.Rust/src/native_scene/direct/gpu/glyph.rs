//! Original standalone glyph content, atlas receipts and explicit coverage paths.
use super::*;
use crate::native_scene::{
    direct::{
        NativeDirectGlyphCache, NativeDirectGlyphInput, NativeDirectGlyphPacket,
        PreparedNativeDirectGlyph,
    },
    engine_resources::{NativeGlyphCpuImplementation, NativeGlyphPageEngine},
};

#[derive(Clone, Copy, Debug, Default)]
pub struct NativeDirectGlyphRenderMetrics {
    pub rendering: NativeDirectRenderMetrics,
    pub glyph_count: u32,
    pub rasterized_glyph_count: u32,
    pub atlas_size: u32,
    pub atlas_generation: u32,
    pub atlas_growth_count: u32,
    pub instance_upload_bytes: u64,
    pub outline_upload_bytes: u64,
    pub coverage_staging_bytes: u64,
    pub uniform_upload_bytes: u64,
    pub payload_hash: u64,
    pub compiled_payload_hit: bool,
    pub raster_payload_hit: bool,
    pub cpu_implementation: Option<NativeGlyphCpuImplementation>,
}
pub(super) struct DirectGlyphState {
    cache: NativeDirectGlyphCache,
    engine: NativeGlyphPageEngine,
    prepared: Option<Arc<PreparedNativeDirectGlyph>>,
    material: Option<Arc<GlyphMaterial>>,
    frame: Option<Arc<FrameBindings>>,
    atlas_size: u32,
    generation: u32,
    growth: u32,
}
struct GlyphMaterial {
    styles: wgpu::Buffer,
    uniform: wgpu::Buffer,
    text: wgpu::BindGroup,
    atlas: wgpu::BindGroup,
    gray: wgpu::TextureView,
    color: wgpu::TextureView,
}
impl DirectGlyphState {
    pub(super) fn new(device: &wgpu::Device, queue: &wgpu::Queue) -> Self {
        Self {
            cache: Default::default(),
            engine: NativeGlyphPageEngine::new(device, queue),
            prepared: None,
            material: None,
            frame: None,
            atlas_size: 1024,
            generation: 0,
            growth: 0,
        }
    }
}
impl NativeDirectRenderer {
    pub async fn render_glyphs(
        &mut self,
        input: Arc<NativeDirectGlyphInput>,
        state: &NativeGpuDirectDrawState,
        target: NativeRenderAttachment,
    ) -> Result<NativeDirectGlyphRenderMetrics, Error> {
        input.admit()?;
        let default_state = NativeGpuDirectDrawState::default();
        let state = if input.has_draw_state() {
            state
        } else {
            &default_state
        };
        let mut frame = self.prepare_frame(input.frame, state, target, 5).await?;
        if frame.content_cache_hit() {
            return Ok(NativeDirectGlyphRenderMetrics {
                rendering: self.submit_frame(frame, None, None)?,
                ..Default::default()
            });
        }
        let packet = self.glyphs.cache.prepare(
            input,
            frame.state.opacity,
            self.glyphs.atlas_size,
            self.glyphs.generation,
            self.engine_flags,
        )?;
        let old = self.glyphs.prepared.as_ref().filter(|p| {
            packet.cached_atlas_generation() == Some(self.glyphs.generation)
                && Arc::ptr_eq(packet.raster(), p.page().raster())
        });
        let raster_hit = packet.compiled_payload_hit() || packet.raster_payload_hit();
        // Only an actual submitted atlas and its matching raw source generation
        // admit omission of the original raster work.
        let glyphs = if raster_hit {
            let old = old.ok_or(Error::ResourceDomain)?;
            Arc::new(
                if packet.compiled_payload_hit() && !packet.opacity_changed() {
                    old.rebind_completed(packet.clone())
                } else {
                    old.rebind_instances_completed(packet.clone()).await?
                },
            )
        } else {
            self.glyphs
                .engine
                .prepare_plan_reusing(packet.clone(), self.glyphs.prepared.as_deref())
                .await?
        };
        let metrics = glyphs.metrics();
        let mut generation = self.glyphs.generation;
        let mut growth = self.glyphs.growth;
        let atlas_size = packet.raster().atlas_size();
        let mut prior_size = self.glyphs.atlas_size;
        while prior_size < atlas_size {
            prior_size *= 2;
            growth = growth.wrapping_add(1);
        }
        let atlas_replaced = self
            .glyphs
            .prepared
            .as_ref()
            .is_none_or(|old| old.gray_texture() != glyphs.gray_texture());
        let color_replaced = self
            .glyphs
            .prepared
            .as_ref()
            .is_none_or(|old| old.color_texture() != glyphs.color_texture());
        if atlas_replaced
            || packet.rebuild_rasters() && !packet.geometry_source().outlines.is_empty()
        {
            generation = generation.wrapping_add(1);
        }
        let (content, bindings, material) = self
            .prepare_glyph_content(&frame, packet.clone(), glyphs.clone())
            .await?;
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("Native direct original glyph coverage and content"),
            });
        glyphs.encode_coverage(&mut encoder);
        frame.metrics.frame.payload_hash = packet.payload_hash();
        frame.metrics.frame.vertex_upload_bytes = metrics.instance_upload_bytes;
        frame.metrics.frame.uniform_upload_bytes = bindings.upload;
        frame.metrics.texture_allocations += u64::from(atlas_replaced) + u64::from(color_replaced);
        frame.metrics.texture_bytes += metrics.texture_bytes;
        frame.metrics.render_passes +=
            u32::try_from(metrics.raster_passes).map_err(|_| Error::Capacity)?;
        let outline_upload_bytes = metrics.outline_upload_bytes + metrics.uniform_upload_bytes;
        let uniform_upload_bytes = if packet.instances().is_empty() {
            0
        } else {
            bindings.upload
        };
        let result = NativeDirectGlyphRenderMetrics {
            rendering: self.submit_frame(
                frame,
                Some(content),
                Some(NativePathCoverageCommands {
                    preceding: Vec::new(),
                    encoder,
                }),
            )?,
            glyph_count: u32::try_from(packet.instances().len()).map_err(|_| Error::Capacity)?,
            rasterized_glyph_count: u32::try_from(metrics.raster_count)
                .map_err(|_| Error::Capacity)?,
            atlas_size,
            atlas_generation: generation,
            atlas_growth_count: growth,
            instance_upload_bytes: metrics.instance_upload_bytes,
            outline_upload_bytes,
            coverage_staging_bytes: metrics.coverage_staging_bytes,
            uniform_upload_bytes,
            payload_hash: packet.payload_hash(),
            compiled_payload_hit: packet.compiled_payload_hit(),
            raster_payload_hit: packet.raster_payload_hit(),
            cpu_implementation: glyphs.cpu_implementation(),
        };
        self.glyphs.cache.commit_submitted(packet, generation);
        self.glyphs.generation = generation;
        self.glyphs.growth = growth;
        self.glyphs.atlas_size = atlas_size;
        self.glyphs.prepared = Some(glyphs);
        self.glyphs.material = Some(material);
        self.glyphs.frame = Some(bindings);
        Ok(result)
    }
    async fn prepare_glyph_content(
        &mut self,
        frame: &PreparedDirectFrame,
        packet: Arc<NativeDirectGlyphPacket>,
        glyphs: Arc<PreparedNativeDirectGlyph>,
    ) -> Result<
        (
            PreparedDirectContent,
            Arc<FrameBindings>,
            Arc<GlyphMaterial>,
        ),
        Error,
    > {
        let pipelines = self.pipelines.as_mut().ok_or(Error::ResourceDomain)?;
        let pipeline = pipelines
            .prepare(NativeRenderPipeline::Text(NativeMaskMode::None))
            .await?
            .0;
        // The parent selected the original root certificate or group frame before
        // allocating it. Reuse that exact owner for the text binding.
        let bindings = frame.bindings.clone();
        let device = pipelines.device();
        let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
        let material = if let Some(old) = self.glyphs.material.as_ref().filter(|old| {
            old.gray == *glyphs.gray_view()
                && old.color == *glyphs.color_view()
                && old.uniform == bindings.buffer
        }) {
            old.clone()
        } else {
            let styles = self
                .glyphs
                .material
                .as_ref()
                .map(|old| old.styles.clone())
                .unwrap_or_else(|| {
                    upload(
                        device,
                        "Native direct absent text-style sentinel",
                        &[0; 32],
                        wgpu::BufferUsages::STORAGE,
                    )
                });
            let atlas = if let Some(old) =
                self.glyphs.material.as_ref().filter(|old| {
                    old.gray == *glyphs.gray_view() && old.color == *glyphs.color_view()
                }) {
                old.atlas.clone()
            } else {
                bind(
                    device,
                    &pipelines.layouts().text_atlas,
                    &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::Sampler(glyphs.sampler()),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::TextureView(glyphs.gray_view()),
                        },
                        wgpu::BindGroupEntry {
                            binding: 2,
                            resource: wgpu::BindingResource::TextureView(glyphs.color_view()),
                        },
                    ],
                )
            };
            let text = bind(
                device,
                &pipelines.layouts().text,
                &[entry(0, &bindings.buffer), entry(1, &styles)],
            );
            Arc::new(GlyphMaterial {
                styles,
                uniform: bindings.buffer.clone(),
                text,
                atlas,
                gray: glyphs.gray_view().clone(),
                color: glyphs.color_view().clone(),
            })
        };
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        let count = u32::try_from(packet.instances().len()).map_err(|_| Error::Capacity)?;
        let content = PreparedDirectContent {
            pipeline,
            viewport: None,
            bindings: vec![(0, material.text.clone()), (1, material.atlas.clone())],
            vertices: vec![(0, glyphs.instances().clone())],
            index: None,
            draw: DirectDraw::Vertices {
                vertices: 0..6,
                instances: 0..count,
            },
            draw_count: u32::from(count != 0),
            owners: vec![packet, glyphs, bindings.clone(), material.clone()],
            sources: Vec::new(),
        };
        Ok((content, bindings, material))
    }
}
