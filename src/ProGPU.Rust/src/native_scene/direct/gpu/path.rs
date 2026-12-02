//! Direct native path coverage and ordered indexed consumers, without a scene.
use super::*;
use crate::native_scene::{
    direct::{NativeDirectPathInput, NativeDirectPathPacket},
    engine_resources::path::gpu::{
        NativePathPageEngine, NativeRasterResourceMetrics, PreparedNativeRaster,
        sampler as path_sampler,
    },
};

/// Direct path coverage, retained atlas and actual rendering work.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeDirectPathRenderMetrics {
    /// Original direct rendering and group composition metrics.
    pub rendering: NativeDirectRenderMetrics,
    /// Number of original direct path coverage tiles rasterized.
    pub rasterized_path_count: u32,
    /// Actual physical path atlas width and height.
    pub atlas_size: [u32; 2],
    /// Actual path atlas allocation generation.
    pub atlas_generation: u32,
    /// Original path geometry upload bytes.
    pub path_upload_bytes: u64,
    /// Number of compute passes for direct path coverage.
    pub compute_passes: u64,
    /// Whether the original compiled path payload was reused.
    pub compiled_payload_hit: bool,
}

pub(super) struct PreparedDirectPath {
    packet: Arc<NativeDirectPathPacket>,
    raster: Option<Arc<PreparedNativeRaster<NativeDirectPathPacket>>>,
    atlas: NativeImageTexture,
    sampler: wgpu::Sampler,
    draw: Option<PathDraw>,
    generation: u32,
    resources: NativeRasterResourceMetrics,
    texture_allocations: u64,
    texture_bytes: u64,
}
struct PathDraw {
    atlas_binding: wgpu::BindGroup,
    material: Arc<DirectMaterial>,
    pipeline: wgpu::RenderPipeline,
    vertices: wgpu::Buffer,
    indices: wgpu::Buffer,
    frame: Arc<FrameBindings>,
}

struct RetainedPath<'a> {
    atlas: Option<&'a PreparedDirectPath>,
    material: Option<&'a Arc<DirectMaterial>>,
    generation: u32,
    draw_invalid: bool,
}

impl NativeDirectRenderer {
    /// Original direct path entry point. Typed source bytes remain raw until the
    /// retained group lookup misses; coverage publication follows submission.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "Prepared paths share one type-erased draw and coverage lease until queue completion"
        )
    )]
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
        if !packet.vertices().is_empty() {
            self.prepare_content_frame(&mut prepared).await?;
        }
        let mut buffers = self.path_buffers.clone();
        let (paths, brushes) = PreparedDirectPath::prepare(
            &mut self.path_engine,
            self.pipelines.as_mut().ok_or(Error::ResourceDomain)?,
            &self.queue,
            packet.clone(),
            prepared.bindings.clone(),
            RetainedPath {
                atlas: self.path_gpu.as_deref(),
                material: self.vector_material.as_ref(),
                generation: self.path_atlas_generation,
                draw_invalid: self.path_draw_invalid,
            },
            &mut buffers,
        )
        .await?;
        let paths = Arc::new(paths);
        let work = paths.resources;
        prepared.metrics.vertex_count = packet.vertices().len() as u32;
        prepared.metrics.index_count = packet.indices().len() as u32;
        prepared.metrics.frame.vertex_upload_bytes = work.vertex_upload_bytes;
        prepared.metrics.frame.index_upload_bytes = work.index_upload_bytes;
        prepared.metrics.frame.brush_upload_bytes = brushes.len() as u64;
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
        if content.is_none() && coverage.is_some() {
            prepared.coverage_owner = Some(paths.clone());
        }
        let rendering = self.submit_frame_with_uploads(prepared, content, coverage, |queue| {
            paths.write(queue, &brushes);
        })?;
        self.path_buffers = buffers;
        self.path_atlas_size = packet.raster().atlas_size();
        self.path_atlas_generation = paths.generation;
        self.path_cache
            .commit_submitted(packet.clone(), paths.generation);
        self.path_draw_invalid = false;
        // The original direct families share the analytic material buffer, but
        // retain separate path and generic geometry vertex/index stores.
        if let Some(draw) = &paths.draw {
            self.vector_material = Some(draw.material.clone());
            if work.vertex_upload_bytes != 0 {
                self.vector_gpu = None;
            }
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
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "A rebound raster shares the prepared path atlas owner returned by the public raster engine"
        )
    )]
    async fn prepare(
        engine: &mut NativePathPageEngine,
        pipelines: &mut NativePipelineCache,
        queue: &wgpu::Queue,
        packet: Arc<NativeDirectPathPacket>,
        frame: Option<Arc<FrameBindings>>,
        RetainedPath {
            atlas: prior,
            material: previous_material,
            generation: current_generation,
            draw_invalid,
        }: RetainedPath<'_>,
        buffers: &mut storage::DrawBuffers,
    ) -> Result<(Self, Vec<u8>), Error> {
        let device = pipelines.device().clone();
        let atlas_size = packet.raster().atlas_size();
        if atlas_size > device.limits().max_texture_dimension_2d {
            return Err(Error::Capacity);
        }
        let atlas_owner = prior
            .filter(|old| old.atlas.size() == [atlas_size; 2] && old.atlas.device() == &device);
        let retained = atlas_owner.filter(|old| {
            packet.compiled_payload_hit()
                && packet.cached_atlas_generation() == Some(current_generation)
                && old.generation == current_generation
                && Arc::ptr_eq(old.packet.raster(), packet.raster())
        });
        let generation = current_generation.wrapping_add(u32::from(
            atlas_owner.is_none() || (retained.is_none() && !packet.request().paths.is_empty()),
        ));
        let mut resources = NativeRasterResourceMetrics::default();
        let mut allocations = u64::from(atlas_owner.is_none());
        let mut texture_bytes = allocations * u64::from(atlas_size).pow(2);
        if packet.vertices().is_empty() {
            let (atlas, sampler) = match atlas_owner {
                Some(old) => (old.atlas.clone(), old.sampler.clone()),
                None => (
                    texture(
                        &device,
                        [atlas_size; 2],
                        wgpu::TextureFormat::R8Unorm,
                        wgpu::TextureUsages::COPY_DST,
                    )?,
                    path_sampler(&device),
                ),
            };
            return Ok((
                Self {
                    packet,
                    raster: None,
                    atlas,
                    sampler,
                    draw: None,
                    generation,
                    resources,
                    texture_allocations: allocations,
                    texture_bytes,
                },
                Vec::new(),
            ));
        }
        engine.preflight_plan(packet.as_ref())?;
        let frame = frame.ok_or(Error::ResourceDomain)?;
        let pipeline = pipelines
            .prepare(NativeRenderPipeline::Vector(NativeMaskMode::None))
            .await?
            .0;
        let vertex_bytes = std::mem::size_of_val(packet.vertices()) as u64;
        let index_bytes = std::mem::size_of_val(packet.indices()) as u64;
        let brush_bytes = packet
            .brushes()
            .len()
            .checked_mul(wire::Brush::WIRE_SIZE)
            .ok_or(Error::Capacity)?;
        let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
        let (vertices, indices) = buffers.prepare(&device, vertex_bytes, Some(index_bytes))?;
        let indices = indices.ok_or(Error::ResourceDomain)?;
        let material = DirectMaterial::prepare(
            pipelines,
            queue,
            &frame,
            previous_material,
            brush_bytes as u64,
        )?;
        if previous_material.is_none() {
            allocations += 1;
            texture_bytes += 1;
        }
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        let (raster, atlas, sampler) = if let Some(old) = retained {
            (
                old.raster
                    .as_ref()
                    .map(|r| Arc::new(r.rebind_completed(packet.clone()))),
                old.atlas.clone(),
                old.sampler.clone(),
            )
        } else {
            let raster = engine
                .prepare_plan_with_draw_storage(
                    packet.clone(),
                    Some((vertices.clone(), indices.clone())),
                    atlas_owner.map(|old| (old.atlas.texture(), old.atlas.view(), &old.sampler)),
                )
                .await?;
            resources = raster.metrics();
            let atlas = NativeImageTexture::from_view(
                &device,
                raster.texture(),
                raster.view(),
                [atlas_size; 2],
                None,
            )?;
            let sampler = raster.sampler().clone();
            (Some(raster), atlas, sampler)
        };
        let write_draw = retained.is_none() || draw_invalid;
        if write_draw {
            resources.vertex_upload_bytes = vertex_bytes;
            resources.index_upload_bytes = index_bytes;
        }
        let write_brushes = write_draw
            || packet.opacity_changed()
            || retained
                .and_then(|p| p.draw.as_ref())
                .is_none_or(|old| !Arc::ptr_eq(&old.material, &material));
        let brushes = if write_brushes {
            let mut bytes = Vec::new();
            bytes
                .try_reserve_exact(brush_bytes)
                .map_err(|_| Error::Capacity)?;
            bytes.resize(brush_bytes, 0);
            for (brush, out) in packet
                .brushes()
                .iter()
                .zip(bytes.chunks_exact_mut(wire::Brush::WIRE_SIZE))
            {
                brush.write_into(out).map_err(|_| Error::InvalidInput)?;
            }
            bytes
        } else {
            Vec::new()
        };
        let atlas_binding = if let Some(draw) = atlas_owner.and_then(|p| p.draw.as_ref()) {
            draw.atlas_binding.clone()
        } else {
            let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
            let selected = bind(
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
            if let Some(error) = scope.pop().await {
                return Err(error.into());
            }
            selected
        };
        let draw = PathDraw {
            atlas_binding,
            material,
            pipeline,
            vertices,
            indices,
            frame,
        };
        Ok((
            Self {
                packet,
                raster,
                atlas,
                sampler,
                draw: Some(draw),
                generation,
                resources,
                texture_allocations: allocations,
                texture_bytes,
            },
            brushes,
        ))
    }
    fn content(self: &Arc<Self>) -> Option<PreparedDirectContent> {
        let draw = self.draw.as_ref()?;
        let count = self.packet.indices().len() as u32;
        Some(PreparedDirectContent {
            viewport: None,
            pipeline: draw.pipeline.clone(),
            bindings: vec![
                (0, draw.material.binding.clone()),
                (1, draw.atlas_binding.clone()),
            ],
            vertices: vec![(
                0,
                draw.vertices.clone(),
                std::mem::size_of_val(self.packet.vertices()) as u64,
            )],
            index: Some((draw.indices.clone(), u64::from(count) * 4)),
            draw: DirectDraw::Indexed {
                indices: 0..count,
                base_vertex: 0,
                instances: 0..1,
            },
            draw_count: u32::from(count != 0),
            owners: vec![self.clone()],
        })
    }
    fn write(&self, queue: &wgpu::Queue, brushes: &[u8]) {
        let Some(draw) = &self.draw else {
            return;
        };
        if self.resources.vertex_upload_bytes != 0 {
            queue.write_buffer(
                &draw.vertices,
                0,
                bytemuck::cast_slice(self.packet.vertices()),
            );
        }
        if self.resources.index_upload_bytes != 0 {
            queue.write_buffer(
                &draw.indices,
                0,
                bytemuck::cast_slice(self.packet.indices()),
            );
        }
        if !brushes.is_empty() {
            queue.write_buffer(&draw.material.brush, 0, brushes);
        }
    }
}

impl GpuMemoryOwner for PreparedDirectPath {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.texture(self.atlas.texture())?;
        self.raster.visit_gpu_memory(inventory)?;
        if let Some(draw) = &self.draw {
            draw.frame.visit_gpu_memory(inventory)?;
            draw.material.visit_gpu_memory(inventory)?;
            inventory.buffer(&draw.vertices)?;
            inventory.buffer(&draw.indices)?;
        }
        Ok(())
    }
}
