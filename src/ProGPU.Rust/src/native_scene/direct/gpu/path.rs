//! Direct native path coverage and ordered indexed consumers, without a scene.
use super::*;
use crate::native_scene::{
    direct::{NativeDirectPathInput, NativeDirectPathPacket},
    engine_resources::path::gpu::{
        NativePathPageEngine, NativeRasterResourceMetrics, PreparedNativeRaster,
        sampler as path_sampler,
    },
};

#[derive(Clone, Copy, Debug, Default)]
pub struct NativeDirectPathRenderMetrics {
    pub rendering: NativeDirectRenderMetrics,
    pub rasterized_path_count: u32,
    pub atlas_size: [u32; 2],
    pub atlas_generation: u32,
    pub path_upload_bytes: u64,
    pub compute_passes: u64,
    pub compiled_payload_hit: bool,
}

pub(super) struct PreparedDirectPath {
    packet: Arc<NativeDirectPathPacket>,
    raster: Option<Arc<PreparedNativeRaster<NativeDirectPathPacket>>>,
    atlas: NativeImageTexture,
    sampler: wgpu::Sampler,
    atlas_binding: wgpu::BindGroup,
    material: Arc<DirectMaterial>,
    vector_binding: wgpu::BindGroup,
    pipeline: wgpu::RenderPipeline,
    vertices: wgpu::Buffer,
    indices: wgpu::Buffer,
    frame: Arc<FrameBindings>,
    generation: u32,
    resources: NativeRasterResourceMetrics,
    brush_upload: u64,
    texture_allocations: u64,
    texture_bytes: u64,
}

impl NativeDirectRenderer {
    /// Original direct path entry point. Typed source bytes remain raw until the
    /// retained group lookup misses; coverage publication follows submission.
    pub async fn render_paths(
        &mut self,
        input: Arc<NativeDirectPathInput>,
        state: &NativeGpuDirectDrawState,
        target: NativeRenderAttachment,
    ) -> Result<NativeDirectPathRenderMetrics, Error> {
        input.admit()?;
        let default_state = NativeGpuDirectDrawState::default();
        let state = if input.has_draw_state() {
            state
        } else {
            &default_state
        };
        let mut prepared = self.prepare_frame(input.frame, state, target, 4).await?;
        if prepared.content_cache_hit() {
            return Ok(NativeDirectPathRenderMetrics {
                rendering: self.submit_frame(prepared, None, None)?,
                ..Default::default()
            });
        }
        let packet =
            self.path_cache
                .prepare(input, prepared.state.opacity, self.path_atlas_size)?;
        // Once a new CPU generation is selected, a failed cold GPU candidate
        // cannot revive the previous caller revision on the next request.
        if !packet.compiled_payload_hit() {
            self.path_cache.invalidate();
        }
        let paths = Arc::new(
            PreparedDirectPath::prepare(
                &mut self.path_engine,
                self.pipelines.as_mut().ok_or(Error::ResourceDomain)?,
                &self.queue,
                packet.clone(),
                self.path_gpu.as_deref(),
                prepared.bindings.clone(),
                self.vector_material.as_ref(),
                self.path_atlas_generation,
                self.path_draw_invalid,
            )
            .await?,
        );
        let work = paths.resources;
        prepared.metrics.vertex_count = packet.vertices().len() as u32;
        prepared.metrics.index_count = packet.indices().len() as u32;
        prepared.metrics.frame.vertex_upload_bytes = work.vertex_upload_bytes;
        prepared.metrics.frame.index_upload_bytes = work.index_upload_bytes;
        prepared.metrics.frame.brush_upload_bytes = paths.brush_upload;
        prepared.metrics.frame.coverage_staging_bytes = work.coverage_staging_bytes;
        prepared.metrics.frame.payload_hash = packet.payload_hash();
        prepared.metrics.texture_allocations += paths.texture_allocations;
        prepared.metrics.texture_bytes += paths.texture_bytes;
        let coverage = if let Some(raster) = &paths.raster {
            Some(raster.encode_coverage(self.device.create_command_encoder(
                &wgpu::CommandEncoderDescriptor {
                    label: Some("Native direct path coverage and content"),
                },
            ))?)
        } else {
            None
        };
        let content = paths.content();
        let rendering = self.submit_frame(prepared, Some(content), coverage)?;
        self.path_atlas_size = packet.raster().atlas_size();
        self.path_atlas_generation = paths.generation;
        self.path_cache
            .commit_submitted(packet.clone(), paths.generation);
        self.path_draw_invalid = false;
        // The original direct families share the analytic material buffer, but
        // retain separate path and generic geometry vertex/index stores.
        self.vector_material = Some(paths.material.clone());
        if !packet.vertices().is_empty() {
            self.vector_gpu = None;
        }
        let result = NativeDirectPathRenderMetrics {
            rendering,
            rasterized_path_count: work.raster_count as u32,
            atlas_size: [self.path_atlas_size; 2],
            atlas_generation: paths.generation,
            path_upload_bytes: work.outline_upload_bytes + work.uniform_upload_bytes,
            compute_passes: work.compute_passes,
            compiled_payload_hit: packet.compiled_payload_hit(),
        };
        self.path_gpu = Some(paths);
        Ok(result)
    }
}
impl PreparedDirectPath {
    async fn prepare(
        engine: &mut NativePathPageEngine,
        pipelines: &mut NativePipelineCache,
        queue: &wgpu::Queue,
        packet: Arc<NativeDirectPathPacket>,
        prior: Option<&Self>,
        frame: Arc<FrameBindings>,
        previous_material: Option<&Arc<DirectMaterial>>,
        current_generation: u32,
        draw_invalid: bool,
    ) -> Result<Self, Error> {
        let device = pipelines.device().clone();
        let empty = packet.vertices().is_empty();
        let atlas_size = packet.raster().atlas_size();
        if atlas_size > device.limits().max_texture_dimension_2d {
            return Err(Error::Capacity);
        }
        let brush_size = packet
            .brushes()
            .len()
            .checked_mul(256)
            .ok_or(Error::Capacity)?;
        if brush_size as u64 > device.limits().max_buffer_size
            || brush_size as u64 > device.limits().max_storage_buffer_binding_size
        {
            return Err(Error::Capacity);
        }
        let retained = prior.filter(|old| {
            packet.compiled_payload_hit()
                && packet.cached_atlas_generation() == Some(current_generation)
                && old.generation == current_generation
                && Arc::ptr_eq(old.packet.raster(), packet.raster())
                && old.atlas.device() == &device
        });
        if retained.is_none() && !empty {
            engine.preflight_plan(packet.as_ref())?;
        }
        let pipeline = pipelines
            .prepare(NativeRenderPipeline::Vector(NativeMaskMode::None))
            .await?
            .0;
        let mut resources = NativeRasterResourceMetrics::default();
        let mut texture_allocations = 0;
        let mut texture_bytes = 0;
        let (raster, atlas, sampler, generation) = if let Some(old) = retained {
            (
                old.raster
                    .as_ref()
                    .map(|r| Arc::new(r.rebind_completed(packet.clone()))),
                old.atlas.clone(),
                old.sampler.clone(),
                old.generation,
            )
        } else if empty {
            if let Some(old) = prior.filter(|old| old.atlas.size() == [atlas_size; 2]) {
                (None, old.atlas.clone(), old.sampler.clone(), old.generation)
            } else {
                texture_allocations += 1;
                texture_bytes += u64::from(atlas_size).pow(2);
                let atlas = texture(
                    &device,
                    [atlas_size; 2],
                    wgpu::TextureFormat::R8Unorm,
                    wgpu::TextureUsages::COPY_DST,
                )?;
                (
                    None,
                    atlas,
                    path_sampler(&device),
                    current_generation.wrapping_add(1),
                )
            }
        } else {
            let raster = engine.prepare_plan(packet.clone()).await?;
            resources = raster.metrics();
            texture_allocations += 1;
            texture_bytes += resources.texture_bytes;
            let atlas = NativeImageTexture::from_view(
                &device,
                raster.texture(),
                raster.view(),
                [atlas_size; 2],
                None,
            )?;
            let sampler = raster.sampler().clone();
            (
                Some(raster),
                atlas,
                sampler,
                current_generation.wrapping_add(1),
            )
        };
        let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
        let candidate = (|| -> Result<_, Error> {
            let vertices = if let Some(old) = retained.filter(|_| !draw_invalid) {
                old.vertices.clone()
            } else if retained.is_none() && raster.is_some() {
                raster
                    .as_ref()
                    .ok_or(Error::ResourceDomain)?
                    .vertices()
                    .clone()
            } else {
                let bytes = bytemuck::cast_slice(packet.vertices());
                resources.vertex_upload_bytes = bytes.len() as u64;
                upload(
                    &device,
                    "Native direct path vertices",
                    bytes,
                    wgpu::BufferUsages::VERTEX,
                )
            };
            let indices = if let Some(old) = retained.filter(|_| !draw_invalid) {
                old.indices.clone()
            } else if retained.is_none() && raster.is_some() {
                raster
                    .as_ref()
                    .ok_or(Error::ResourceDomain)?
                    .indices()
                    .clone()
            } else {
                let bytes = bytemuck::cast_slice(packet.indices());
                resources.index_upload_bytes = bytes.len() as u64;
                upload(
                    &device,
                    "Native direct path indices",
                    bytes,
                    wgpu::BufferUsages::INDEX,
                )
            };
            let reuse_material = retained
                .filter(|_| !draw_invalid && !packet.opacity_changed())
                .map(|p| &p.material)
                .filter(|p| previous_material.is_some_and(|m| Arc::ptr_eq(p, m)))
                .or_else(|| empty.then_some(previous_material).flatten());
            let mut brush_upload = 0;
            let material = if let Some(material) = reuse_material {
                material.clone()
            } else {
                let mut bytes = Vec::new();
                bytes
                    .try_reserve_exact(if empty { 256 } else { brush_size })
                    .map_err(|_| Error::Capacity)?;
                bytes.resize(if empty { 256 } else { brush_size }, 0);
                if empty {
                    bytes[4..8].copy_from_slice(&1.0f32.to_le_bytes());
                } else {
                    for (brush, out) in packet.brushes().iter().zip(bytes.chunks_exact_mut(256)) {
                        brush.write_into(out).map_err(|_| Error::InvalidInput)?;
                    }
                    brush_upload = bytes.len() as u64;
                }
                let brush = upload(
                    &device,
                    "Native direct exact path materials",
                    &bytes,
                    wgpu::BufferUsages::STORAGE,
                );
                let (stops, sentinel, white_binding) = if let Some(old) = previous_material {
                    (old.stops.clone(), old.sentinel.clone(), old.atlas.clone())
                } else {
                    let stops = upload(
                        &device,
                        "Native direct path gradient sentinel",
                        &[0; 32],
                        wgpu::BufferUsages::STORAGE,
                    );
                    let sentinel = white(&device, queue)?;
                    texture_allocations += 1;
                    texture_bytes += 1;
                    let binding = texture_binding(
                        &device,
                        &pipelines.layouts().image.texture,
                        &sentinel,
                        true,
                    );
                    (stops, sentinel, binding)
                };
                Arc::new(DirectMaterial {
                    brush,
                    stops,
                    sentinel,
                    atlas: white_binding,
                })
            };
            let vector_binding = bind(
                &device,
                &pipelines.layouts().vector,
                &[
                    entry(0, &frame.buffer),
                    entry(1, &material.brush),
                    entry(2, &material.stops),
                ],
            );
            let atlas_binding = bind(
                &device,
                &pipelines.layouts().image.texture,
                &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::Sampler(&sampler),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(atlas.view()),
                    },
                ],
            );
            Ok((
                vertices,
                indices,
                material,
                vector_binding,
                atlas_binding,
                brush_upload,
            ))
        })();
        let gpu_error = scope.pop().await;
        let (vertices, indices, material, vector_binding, atlas_binding, brush_upload) = candidate?;
        if let Some(error) = gpu_error {
            return Err(error.into());
        }
        Ok(Self {
            packet,
            raster,
            atlas,
            sampler,
            atlas_binding,
            material,
            vector_binding,
            pipeline,
            vertices,
            indices,
            frame,
            generation,
            resources,
            brush_upload,
            texture_allocations,
            texture_bytes,
        })
    }
    fn content(self: &Arc<Self>) -> PreparedDirectContent {
        let count = self.packet.indices().len() as u32;
        PreparedDirectContent {
            viewport: None,
            pipeline: self.pipeline.clone(),
            bindings: vec![
                (0, self.vector_binding.clone()),
                (1, self.atlas_binding.clone()),
            ],
            vertices: vec![(0, self.vertices.clone())],
            index: Some(self.indices.clone()),
            draw: DirectDraw::Indexed {
                indices: 0..count,
                base_vertex: 0,
                instances: 0..1,
            },
            draw_count: u32::from(count != 0),
            owners: vec![self.clone()],
            sources: vec![self.atlas.clone(), self.material.sentinel.clone()],
        }
    }
}
