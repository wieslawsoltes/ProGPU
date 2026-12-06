//! Multi-tier ProGPU ray tracing renderer executing seamlessly across:
//! 1. Hardware Ray Tracing Pipelines (`wgpu 31`, `EXPERIMENTAL_RAY_TRACING_PIPELINES`),
//! 2. Hardware Inline Ray Queries (`EXPERIMENTAL_RAY_QUERY`, Metal / Vulkan / DX12),
//! 3. Portable GPU Compute SAH-BVH (`RayTracingComputeBvh.wgsl`, Desktop + Browser WebGPU),
//! 4. Deterministic CPU SAH-BVH Reference (`CpuRayTracer`).

use crate::ray_tracing::RayTracingError;
use crate::ray_tracing::acceleration::{
    ProGpuBlas, ProGpuTlas, TlasInstanceInput, TriangleBlasInput, create_tlas, create_triangle_blas,
};
use crate::ray_tracing::bvh::{
    CpuRayTracer, GpuBvhNode, GpuMaterial, GpuPointLight, GpuRayTracingUniforms, GpuTriangle,
    RayTracingSceneBuffers,
};
use crate::ray_tracing::capabilities::{RayTracingCapabilities, RayTracingTier};
use crate::ray_tracing::pipeline::{
    ProGpuRayTracingPipeline, ProGpuRayTracingPipelineDescriptor, RayTracingCommandEncoderExt,
    RayTracingDeviceExt, RayTracingIntersectionGroup, RayTracingStageDesc,
};
use crate::ray_tracing::scene::{RayTracingRenderSettings, RayTracingScene};
use crate::shaders;
use wgpu::util::DeviceExt;

/// Per-frame telemetry produced by [`RayTracingRenderer::render_frame`].
#[derive(Clone, Debug, PartialEq)]
pub struct RayTracingFrameStats {
    /// Execution tier that rendered this frame.
    pub active_tier: RayTracingTier,
    /// Output dimensions `(width, height)`.
    pub width: u32,
    /// Output height in pixels.
    pub height: u32,
    /// Progressive accumulation frame count (`1` on first frame after reset).
    pub accumulated_frames: u32,
    /// Total samples accumulated per pixel so far.
    pub total_samples_per_pixel: u32,
    /// Number of triangles in the active scene.
    pub triangle_count: u32,
    /// Number of linear SAH-BVH nodes.
    pub bvh_node_count: u32,
    /// Number of TLAS / scene instances.
    pub instance_count: u32,
    /// Number of primary rays dispatched in this frame.
    pub primary_rays: u64,
    /// Estimated total rays (primary + bounces + shadow rays) in this frame.
    pub estimated_total_rays: u64,
}

struct GpuSceneResources {
    bvh_buffer: wgpu::Buffer,
    bvh_tri_buffer: wgpu::Buffer,
    hw_tri_buffer: wgpu::Buffer,
    mat_buffer: wgpu::Buffer,
    light_buffer: wgpu::Buffer,
    hw_blases: Vec<ProGpuBlas>,
    hw_tlas: Option<ProGpuTlas>,
}

struct OutputTarget {
    width: u32,
    height: u32,
    texture: wgpu::Texture,
    view: wgpu::TextureView,
    accum_buffer: wgpu::Buffer,
}

/// Stateful multi-tier ProGPU ray tracing renderer.
pub struct RayTracingRenderer {
    device: wgpu::Device,
    queue: wgpu::Queue,
    capabilities: RayTracingCapabilities,
    uniform_buffer: wgpu::Buffer,

    compute_bvh_bgl: wgpu::BindGroupLayout,
    compute_bvh_pipeline: wgpu::ComputePipeline,

    hw_query_bgl: Option<wgpu::BindGroupLayout>,
    hw_query_pipeline: Option<wgpu::ComputePipeline>,

    hw_rt_bgl: Option<wgpu::BindGroupLayout>,
    hw_rt_pipeline: Option<ProGpuRayTracingPipeline>,

    scene: Option<RayTracingScene>,
    scene_buffers: Option<RayTracingSceneBuffers>,
    gpu_scene: Option<GpuSceneResources>,
    target: Option<OutputTarget>,

    cpu_tracer: CpuRayTracer,
    accumulated_frames: u32,
}

impl RayTracingRenderer {
    /// Initialize a ray tracing renderer on `device` / `queue`, automatically compiling pipelines
    /// for every tier supported by `device` (Compute BVH, Hardware Ray Query, Hardware RT Pipeline).
    pub fn new(
        device: wgpu::Device,
        queue: wgpu::Queue,
        adapter_summary: impl Into<String>,
    ) -> Result<Self, RayTracingError> {
        let capabilities = RayTracingCapabilities::from_device(&device, adapter_summary);

        let uniform_buffer = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU RayTracing Uniforms"),
            size: std::mem::size_of::<GpuRayTracingUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });

        // 1. Portable GPU Compute SAH-BVH pipeline (always built on GPU devices)
        let compute_bvh_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU RayTracing ComputeBvh BGL"),
            entries: &[
                uniform_entry(0, wgpu::ShaderStages::COMPUTE),
                storage_ro_entry(1, wgpu::ShaderStages::COMPUTE),
                storage_ro_entry(2, wgpu::ShaderStages::COMPUTE),
                storage_ro_entry(3, wgpu::ShaderStages::COMPUTE),
                storage_ro_entry(4, wgpu::ShaderStages::COMPUTE),
                storage_rw_entry(5, wgpu::ShaderStages::COMPUTE),
                storage_tex_entry(6, wgpu::ShaderStages::COMPUTE),
            ],
        });
        let compute_bvh_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("ProGPU RayTracingComputeBvh.wgsl"),
            source: wgpu::ShaderSource::Wgsl(shaders::RAY_TRACING_COMPUTE_BVH.into()),
        });
        let compute_bvh_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("ProGPU RayTracing ComputeBvh Layout"),
            bind_group_layouts: &[Some(&compute_bvh_bgl)],
            immediate_size: 0,
        });
        let compute_bvh_pipeline =
            device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some("ProGPU RayTracing ComputeBvh Pipeline"),
                layout: Some(&compute_bvh_pl),
                module: &compute_bvh_shader,
                entry_point: Some("cs_ray_trace_bvh"),
                compilation_options: wgpu::PipelineCompilationOptions::default(),
                cache: None,
            });

        // 2. Hardware Inline Ray Query pipeline (Metal / Vulkan / DX12 when EXPERIMENTAL_RAY_QUERY enabled)
        let (hw_query_bgl, hw_query_pipeline) = if capabilities.supports_ray_query {
            let bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("ProGPU RayTracing HardwareQuery BGL"),
                entries: &[
                    uniform_entry(0, wgpu::ShaderStages::COMPUTE),
                    accel_entry(1, wgpu::ShaderStages::COMPUTE),
                    storage_ro_entry(2, wgpu::ShaderStages::COMPUTE),
                    storage_ro_entry(3, wgpu::ShaderStages::COMPUTE),
                    storage_ro_entry(4, wgpu::ShaderStages::COMPUTE),
                    storage_rw_entry(5, wgpu::ShaderStages::COMPUTE),
                    storage_tex_entry(6, wgpu::ShaderStages::COMPUTE),
                ],
            });
            let module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some("ProGPU RayTracingQuery.wgsl"),
                source: wgpu::ShaderSource::Wgsl(shaders::RAY_TRACING_QUERY.into()),
            });
            let pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some("ProGPU RayTracing HardwareQuery Layout"),
                bind_group_layouts: &[Some(&bgl)],
                immediate_size: 0,
            });
            let pipeline = device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some("ProGPU RayTracing HardwareQuery Pipeline"),
                layout: Some(&pl),
                module: &module,
                entry_point: Some("cs_ray_trace_query"),
                compilation_options: wgpu::PipelineCompilationOptions::default(),
                cache: None,
            });
            (Some(bgl), Some(pipeline))
        } else {
            (None, None)
        };

        // 3. Hardware Ray Tracing Pipeline (wgpu 31 PR #10144, Vulkan when EXPERIMENTAL_RAY_TRACING_PIPELINES enabled)
        let (hw_rt_bgl, hw_rt_pipeline) = if capabilities.supports_ray_tracing_pipelines {
            let rt_stages = wgpu::ShaderStages::RAY_GENERATION
                | wgpu::ShaderStages::CLOSEST_HIT
                | wgpu::ShaderStages::MISS;
            let bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("ProGPU RayTracing HardwarePipeline BGL"),
                entries: &[
                    uniform_entry(0, rt_stages),
                    accel_entry(1, wgpu::ShaderStages::RAY_GENERATION),
                    storage_ro_entry(2, rt_stages),
                    storage_ro_entry(3, rt_stages),
                    storage_ro_entry(4, rt_stages),
                    storage_rw_entry(5, wgpu::ShaderStages::RAY_GENERATION),
                    storage_tex_entry(6, wgpu::ShaderStages::RAY_GENERATION),
                ],
            });
            let module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some("ProGPU RayTracingPipeline.wgsl"),
                source: wgpu::ShaderSource::Wgsl(shaders::RAY_TRACING_PIPELINE.into()),
            });
            let pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some("ProGPU RayTracing HardwarePipeline Layout"),
                bind_group_layouts: &[Some(&bgl)],
                immediate_size: 0,
            });
            let pipeline =
                device.create_progpu_ray_tracing_pipeline(&ProGpuRayTracingPipelineDescriptor {
                    label: Some("ProGPU RayTracing HardwarePipeline"),
                    layout: Some(&pl),
                    ray_generation: RayTracingStageDesc::new(&module, Some("ray_gen")),
                    miss: RayTracingStageDesc::new(&module, Some("miss")),
                    intersections: &[RayTracingIntersectionGroup::Triangle {
                        closest_hit: RayTracingStageDesc::new(&module, Some("closest_hit")),
                        any_hit: None,
                    }],
                    // `RayTracingPipeline.wgsl` loops iteratively in `@ray_generation` (never tracing
                    // recursively from closest-hit/miss), so depth 1 satisfies Vulkan minimum limits
                    // including software adapters like Mesa Lavapipe (`max_ray_recursion_depth == 1`).
                    max_recursion_depth: 1,
                })?;
            (Some(bgl), Some(pipeline))
        } else {
            (None, None)
        };

        Ok(Self {
            device,
            queue,
            capabilities,
            uniform_buffer,
            compute_bvh_bgl,
            compute_bvh_pipeline,
            hw_query_bgl,
            hw_query_pipeline,
            hw_rt_bgl,
            hw_rt_pipeline,
            scene: None,
            scene_buffers: None,
            gpu_scene: None,
            target: None,
            cpu_tracer: CpuRayTracer::new(),
            accumulated_frames: 0,
        })
    }

    /// Capabilities reported by this renderer's [`wgpu::Device`].
    pub fn capabilities(&self) -> &RayTracingCapabilities {
        &self.capabilities
    }

    /// Borrow the underlying [`wgpu::Device`].
    pub fn device(&self) -> &wgpu::Device {
        &self.device
    }

    /// Borrow the underlying [`wgpu::Queue`].
    pub fn queue(&self) -> &wgpu::Queue {
        &self.queue
    }

    /// Borrow the currently loaded scene, if any.
    pub fn scene(&self) -> Option<&RayTracingScene> {
        self.scene.as_ref()
    }

    /// Mutably borrow the loaded scene's camera (resets progressive accumulation).
    pub fn update_camera(&mut self, camera: crate::ray_tracing::RayTracingCamera) {
        if let Some(scene) = self.scene.as_mut() {
            scene.camera = camera;
            self.reset_accumulation();
        }
    }

    /// Reset progressive accumulation history (call when camera or scene parameters change).
    pub fn reset_accumulation(&mut self) {
        self.accumulated_frames = 0;
        self.cpu_tracer.reset_accumulation();
    }

    /// Upload `scene` to GPU buffers (SAH-BVH + hardware BLAS/TLAS when supported).
    pub fn set_scene(&mut self, scene: RayTracingScene) -> Result<(), RayTracingError> {
        let buffers = RayTracingSceneBuffers::from_scene(&scene);
        let bvh_slice: &[GpuBvhNode] = if buffers.bvh_nodes.is_empty() {
            &[GpuBvhNode {
                min_bounds: [0.0; 3],
                left_or_first: 0,
                max_bounds: [0.0; 3],
                tri_count: 0,
            }]
        } else {
            &buffers.bvh_nodes
        };
        let empty_tri = [GpuTriangle {
            v0_mat: [0.0; 4],
            v1_pad: [0.0; 4],
            v2_pad: [0.0; 4],
            n0_pad: [0.0; 4],
            n1_pad: [0.0; 4],
            n2_pad: [0.0; 4],
        }];
        let bvh_tris: &[GpuTriangle] = if buffers.bvh_triangles.is_empty() {
            &empty_tri
        } else {
            &buffers.bvh_triangles
        };
        let hw_tris: &[GpuTriangle] = if buffers.hw_triangles.is_empty() {
            &empty_tri
        } else {
            &buffers.hw_triangles
        };
        let mats: &[GpuMaterial] = &buffers.materials;
        let lights: &[GpuPointLight] = &buffers.lights;

        let bvh_buffer = self
            .device
            .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some("ProGPU RayTracing BVH"),
                contents: bytemuck::cast_slice(bvh_slice),
                usage: wgpu::BufferUsages::STORAGE,
            });
        let bvh_tri_buffer = self
            .device
            .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some("ProGPU RayTracing BVH Triangles"),
                contents: bytemuck::cast_slice(bvh_tris),
                usage: wgpu::BufferUsages::STORAGE,
            });
        let hw_tri_buffer = self
            .device
            .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some("ProGPU RayTracing HW Triangles"),
                contents: bytemuck::cast_slice(hw_tris),
                usage: wgpu::BufferUsages::STORAGE,
            });
        let mat_buffer = self
            .device
            .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some("ProGPU RayTracing Materials"),
                contents: bytemuck::cast_slice(mats),
                usage: wgpu::BufferUsages::STORAGE,
            });
        let light_buffer = self
            .device
            .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some("ProGPU RayTracing Lights"),
                contents: bytemuck::cast_slice(lights),
                usage: wgpu::BufferUsages::STORAGE,
            });

        // Build hardware BLASes + TLAS if hardware ray queries or RT pipelines are enabled.
        let mut hw_blases = Vec::new();
        let mut hw_tlas = None;
        if (self.capabilities.supports_ray_query
            || self.capabilities.supports_ray_tracing_pipelines)
            && !scene.meshes.is_empty()
            && !scene.instances.is_empty()
        {
            for (idx, mesh) in scene.meshes.iter().enumerate() {
                if mesh.positions.is_empty() || mesh.indices.len() < 3 {
                    continue;
                }
                let label = format!("ProGPU RayTracing BLAS #{idx}");
                let blas = create_triangle_blas(
                    &self.device,
                    &TriangleBlasInput {
                        label: Some(&label),
                        positions: &mesh.positions,
                        indices: &mesh.indices,
                        geometry_flags: wgpu::AccelerationStructureGeometryFlags::OPAQUE,
                        flags: wgpu::AccelerationStructureFlags::PREFER_FAST_TRACE,
                        update_mode: wgpu::AccelerationStructureUpdateMode::Build,
                    },
                )?;
                hw_blases.push(blas);
            }
            if !hw_blases.is_empty() {
                let mut tlas = create_tlas(
                    &self.device,
                    Some("ProGPU RayTracing TLAS"),
                    scene.instances.len() as u32,
                    wgpu::AccelerationStructureFlags::PREFER_FAST_TRACE,
                    wgpu::AccelerationStructureUpdateMode::Build,
                )?;
                let mut tlas_inputs = Vec::with_capacity(scene.instances.len());
                for (inst_idx, inst) in scene.instances.iter().enumerate() {
                    if let Some(blas) = hw_blases.get(inst.mesh_index) {
                        let tri_offset = buffers
                            .instance_triangle_offsets
                            .get(inst_idx)
                            .copied()
                            .unwrap_or(0);
                        tlas_inputs.push(TlasInstanceInput {
                            blas,
                            transform: inst.transform,
                            custom_data: tri_offset,
                            mask: inst.mask,
                            intersection_index: 0,
                            flags: wgpu::AccelerationStructureInstanceFlags::empty(),
                        });
                    }
                }
                tlas.set_instances(&tlas_inputs)?;

                let mut encoder =
                    self.device
                        .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                            label: Some("ProGPU RayTracing Build AS"),
                        });
                let blas_refs: Vec<&ProGpuBlas> = hw_blases.iter().collect();
                encoder.build_progpu_acceleration_structures(&blas_refs, &[&tlas]);
                self.queue.submit([encoder.finish()]);
                hw_tlas = Some(tlas);
            }
        }

        self.scene = Some(scene);
        self.scene_buffers = Some(buffers);
        self.gpu_scene = Some(GpuSceneResources {
            bvh_buffer,
            bvh_tri_buffer,
            hw_tri_buffer,
            mat_buffer,
            light_buffer,
            hw_blases,
            hw_tlas,
        });
        self.reset_accumulation();
        Ok(())
    }

    fn ensure_target(&mut self, width: u32, height: u32) {
        let width = width.max(1);
        let height = height.max(1);
        let recreate = self
            .target
            .as_ref()
            .is_none_or(|t| t.width != width || t.height != height);
        if !recreate {
            return;
        }
        let texture = self.device.create_texture(&wgpu::TextureDescriptor {
            label: Some("ProGPU RayTracing Output"),
            size: wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::STORAGE_BINDING
                | wgpu::TextureUsages::TEXTURE_BINDING
                | wgpu::TextureUsages::COPY_SRC
                | wgpu::TextureUsages::COPY_DST,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let view = texture.create_view(&wgpu::TextureViewDescriptor::default());
        let accum_bytes = (width as u64) * (height as u64) * 16;
        let accum_buffer = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU RayTracing Accum"),
            size: accum_bytes.max(16),
            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        self.target = Some(OutputTarget {
            width,
            height,
            texture,
            view,
            accum_buffer,
        });
        self.accumulated_frames = 0;
    }

    /// Borrow the rendered RGBA8 [`wgpu::Texture`], if at least one frame has been rendered.
    pub fn output_texture(&self) -> Option<&wgpu::Texture> {
        self.target.as_ref().map(|t| &t.texture)
    }

    /// Borrow the rendered [`wgpu::TextureView`], if at least one frame has been rendered.
    pub fn output_view(&self) -> Option<&wgpu::TextureView> {
        self.target.as_ref().map(|t| &t.view)
    }

    /// Render one frame into the internal `Rgba8Unorm` output texture using the requested/best tier.
    pub fn render_frame(
        &mut self,
        settings: &RayTracingRenderSettings,
    ) -> Result<RayTracingFrameStats, RayTracingError> {
        let tier = self
            .capabilities
            .resolve_tier(settings.backend_preference)?;
        let width = settings.width.max(1);
        let height = settings.height.max(1);
        self.ensure_target(width, height);

        if !settings.enable_accumulation || settings.frame_index == 0 {
            self.accumulated_frames = 0;
        }
        let effective_frame = self.accumulated_frames;
        let mut effective_settings = *settings;
        effective_settings.width = width;
        effective_settings.height = height;
        effective_settings.frame_index = effective_frame;

        let scene = self
            .scene
            .as_ref()
            .ok_or_else(|| RayTracingError::InvalidInput("no scene loaded".to_string()))?;
        let buffers = self
            .scene_buffers
            .as_ref()
            .ok_or_else(|| RayTracingError::InvalidInput("no scene buffers".to_string()))?;

        let tri_count = buffers.hw_triangles.len() as u32;
        let bvh_count = buffers.bvh_nodes.len() as u32;
        let inst_count = scene.instances.len() as u32;

        if tier == RayTracingTier::CpuReference {
            let rgba = self
                .cpu_tracer
                .render_rgba8(scene, buffers, &effective_settings);
            let target = self.target.as_ref().expect("target ensured");
            self.queue.write_texture(
                wgpu::TexelCopyTextureInfo {
                    texture: &target.texture,
                    mip_level: 0,
                    origin: wgpu::Origin3d::ZERO,
                    aspect: wgpu::TextureAspect::All,
                },
                &rgba,
                wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(width * 4),
                    rows_per_image: Some(height),
                },
                wgpu::Extent3d {
                    width,
                    height,
                    depth_or_array_layers: 1,
                },
            );
        } else {
            let uniforms = buffers.build_uniforms(scene, &effective_settings, effective_frame + 1);
            self.queue
                .write_buffer(&self.uniform_buffer, 0, bytemuck::bytes_of(&uniforms));

            let gpu_scene = self
                .gpu_scene
                .as_ref()
                .ok_or_else(|| RayTracingError::InvalidInput("no GPU scene".to_string()))?;
            let target = self.target.as_ref().expect("target ensured");
            let mut encoder = self
                .device
                .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                    label: Some("ProGPU RayTracing Frame"),
                });

            match tier {
                RayTracingTier::HardwarePipeline => {
                    let bgl = self.hw_rt_bgl.as_ref().ok_or_else(|| {
                        RayTracingError::UnsupportedFeature(
                            "Hardware RT pipeline not initialized".to_string(),
                        )
                    })?;
                    let pipeline = self.hw_rt_pipeline.as_ref().ok_or_else(|| {
                        RayTracingError::UnsupportedFeature(
                            "Hardware RT pipeline not initialized".to_string(),
                        )
                    })?;
                    let tlas = gpu_scene.hw_tlas.as_ref().ok_or_else(|| {
                        RayTracingError::InvalidInput(
                            "Scene has no geometry for TLAS dispatch".to_string(),
                        )
                    })?;
                    let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("ProGPU RayTracing HardwarePipeline BG"),
                        layout: bgl,
                        entries: &[
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: self.uniform_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: tlas.as_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 2,
                                resource: gpu_scene.hw_tri_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 3,
                                resource: gpu_scene.mat_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 4,
                                resource: gpu_scene.light_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 5,
                                resource: target.accum_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 6,
                                resource: wgpu::BindingResource::TextureView(&target.view),
                            },
                        ],
                    });
                    let mut pass =
                        encoder.begin_progpu_ray_tracing_pass(Some("ProGPU Hardware RT Pass"));
                    pass.set_pipeline(pipeline);
                    pass.set_bind_group(0, Some(&bg), &[]);
                    pass.trace_rays(width, height, 1);
                }
                RayTracingTier::HardwareRayQuery => {
                    let bgl = self.hw_query_bgl.as_ref().ok_or_else(|| {
                        RayTracingError::UnsupportedFeature(
                            "Hardware ray query pipeline not initialized".to_string(),
                        )
                    })?;
                    let pipeline = self.hw_query_pipeline.as_ref().ok_or_else(|| {
                        RayTracingError::UnsupportedFeature(
                            "Hardware ray query pipeline not initialized".to_string(),
                        )
                    })?;
                    let tlas = gpu_scene.hw_tlas.as_ref().ok_or_else(|| {
                        RayTracingError::InvalidInput(
                            "Scene has no geometry for TLAS dispatch".to_string(),
                        )
                    })?;
                    let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("ProGPU RayTracing HardwareQuery BG"),
                        layout: bgl,
                        entries: &[
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: self.uniform_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: tlas.as_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 2,
                                resource: gpu_scene.hw_tri_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 3,
                                resource: gpu_scene.mat_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 4,
                                resource: gpu_scene.light_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 5,
                                resource: target.accum_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 6,
                                resource: wgpu::BindingResource::TextureView(&target.view),
                            },
                        ],
                    });
                    let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                        label: Some("ProGPU Hardware RayQuery Pass"),
                        timestamp_writes: None,
                    });
                    pass.set_pipeline(pipeline);
                    pass.set_bind_group(0, &bg, &[]);
                    pass.dispatch_workgroups(width.div_ceil(8), height.div_ceil(8), 1);
                }
                RayTracingTier::ComputeBvh => {
                    let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("ProGPU RayTracing ComputeBvh BG"),
                        layout: &self.compute_bvh_bgl,
                        entries: &[
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: self.uniform_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: gpu_scene.bvh_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 2,
                                resource: gpu_scene.bvh_tri_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 3,
                                resource: gpu_scene.mat_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 4,
                                resource: gpu_scene.light_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 5,
                                resource: target.accum_buffer.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 6,
                                resource: wgpu::BindingResource::TextureView(&target.view),
                            },
                        ],
                    });
                    let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                        label: Some("ProGPU Compute BVH Pass"),
                        timestamp_writes: None,
                    });
                    pass.set_pipeline(&self.compute_bvh_pipeline);
                    pass.set_bind_group(0, &bg, &[]);
                    pass.dispatch_workgroups(width.div_ceil(8), height.div_ceil(8), 1);
                }
                RayTracingTier::CpuReference => unreachable!(),
            }

            let _ = &gpu_scene.hw_blases;
            self.queue.submit([encoder.finish()]);
        }

        self.accumulated_frames = self.accumulated_frames.saturating_add(1);
        let spp = effective_settings.samples_per_frame.max(1);
        let primary_rays = (width as u64) * (height as u64) * (spp as u64);
        let shadow_factor = if effective_settings.enable_shadows {
            2
        } else {
            1
        };
        let bounce_factor = if effective_settings.enable_reflections {
            effective_settings.max_bounces.clamp(1, 16) as u64
        } else {
            1
        };

        Ok(RayTracingFrameStats {
            active_tier: tier,
            width,
            height,
            accumulated_frames: self.accumulated_frames,
            total_samples_per_pixel: self.accumulated_frames.saturating_mul(spp),
            triangle_count: tri_count,
            bvh_node_count: bvh_count,
            instance_count: inst_count,
            primary_rays,
            estimated_total_rays: primary_rays
                .saturating_mul(bounce_factor)
                .saturating_mul(shadow_factor),
        })
    }

    /// Blocking native RGBA8 readback of the most recently rendered frame.
    #[cfg(not(target_arch = "wasm32"))]
    pub fn read_rgba8_blocking(&self) -> Result<(u32, u32, Vec<u8>), RayTracingError> {
        let target = self
            .target
            .as_ref()
            .ok_or_else(|| RayTracingError::Readback("no frame rendered yet".to_string()))?;
        let width = target.width;
        let height = target.height;
        let unpadded_row = width * 4;
        let align = wgpu::COPY_BYTES_PER_ROW_ALIGNMENT;
        let padded_row = unpadded_row.div_ceil(align) * align;
        let buffer_size = (padded_row as u64) * (height as u64);

        let staging = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU RayTracing Readback"),
            size: buffer_size,
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });

        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU RayTracing Readback Copy"),
            });
        encoder.copy_texture_to_buffer(
            wgpu::TexelCopyTextureInfo {
                texture: &target.texture,
                mip_level: 0,
                origin: wgpu::Origin3d::ZERO,
                aspect: wgpu::TextureAspect::All,
            },
            wgpu::TexelCopyBufferInfo {
                buffer: &staging,
                layout: wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(padded_row),
                    rows_per_image: Some(height),
                },
            },
            wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
        );
        let submission = self.queue.submit([encoder.finish()]);

        let (tx, rx) = std::sync::mpsc::channel();
        staging
            .slice(..)
            .map_async(wgpu::MapMode::Read, move |res| {
                let _ = tx.send(res);
            });
        self.device
            .poll(wgpu::PollType::Wait {
                submission_index: submission,
                timeout: Some(std::time::Duration::from_secs(30)),
            })
            .map_err(|e| RayTracingError::Readback(e.to_string()))?;
        rx.recv()
            .map_err(|e| RayTracingError::Readback(e.to_string()))?
            .map_err(|e| RayTracingError::Readback(e.to_string()))?;

        let mut rgba = vec![0u8; (unpadded_row as usize) * (height as usize)];
        {
            let mapped = staging
                .slice(..)
                .get_mapped_range()
                .map_err(|e| RayTracingError::Readback(e.to_string()))?;
            for row in 0..height as usize {
                let src_start = row * (padded_row as usize);
                let dst_start = row * (unpadded_row as usize);
                rgba[dst_start..dst_start + unpadded_row as usize]
                    .copy_from_slice(&mapped[src_start..src_start + unpadded_row as usize]);
            }
        }
        staging.unmap();
        Ok((width, height, rgba))
    }
}

fn uniform_entry(binding: u32, visibility: wgpu::ShaderStages) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility,
        ty: wgpu::BindingType::Buffer {
            ty: wgpu::BufferBindingType::Uniform,
            has_dynamic_offset: false,
            min_binding_size: None,
        },
        count: None,
    }
}

fn storage_ro_entry(binding: u32, visibility: wgpu::ShaderStages) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility,
        ty: wgpu::BindingType::Buffer {
            ty: wgpu::BufferBindingType::Storage { read_only: true },
            has_dynamic_offset: false,
            min_binding_size: None,
        },
        count: None,
    }
}

fn storage_rw_entry(binding: u32, visibility: wgpu::ShaderStages) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility,
        ty: wgpu::BindingType::Buffer {
            ty: wgpu::BufferBindingType::Storage { read_only: false },
            has_dynamic_offset: false,
            min_binding_size: None,
        },
        count: None,
    }
}

fn storage_tex_entry(binding: u32, visibility: wgpu::ShaderStages) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility,
        ty: wgpu::BindingType::StorageTexture {
            access: wgpu::StorageTextureAccess::WriteOnly,
            format: wgpu::TextureFormat::Rgba8Unorm,
            view_dimension: wgpu::TextureViewDimension::D2,
        },
        count: None,
    }
}

fn accel_entry(binding: u32, visibility: wgpu::ShaderStages) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility,
        ty: wgpu::BindingType::AccelerationStructure {
            vertex_return: false,
        },
        count: None,
    }
}
