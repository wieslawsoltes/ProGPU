//! Multi-tier ProGPU ray tracing renderer executing seamlessly across:
//! 1. Hardware Ray Tracing Pipelines (`wgpu 31`, `EXPERIMENTAL_RAY_TRACING_PIPELINES`,
//!    automatically activating Shader Execution Reordering via `EXPERIMENTAL_RAY_TRACING_INVOCATION_REORDER`
//!    and indirect dispatch via `EXPERIMENTAL_RAY_TRACING_PIPELINES_INDIRECT`),
//! 2. Hardware Inline Ray Queries (`EXPERIMENTAL_RAY_QUERY`, Metal / Vulkan / DX12,
//!    automatically activating `EXPERIMENTAL_RAY_HIT_VERTEX_RETURN` when supported),
//! 3. Portable GPU Compute SAH-BVH (`RayTracingComputeBvh.wgsl`, Desktop + Browser WebGPU),
//! 4. Deterministic CPU SAH-BVH Reference (`CpuRayTracer`).
//!
//! Hardware acceleration structures use:
//! - Unique object-space BLASes with automatic `ALLOW_COMPACTION` + `prepare_compaction_async` + `queue.compact_blas`,
//! - Updatable TLASes (`ALLOW_UPDATE` + `PreferUpdate`) supporting zero-BLAS-rebuild in-place transform/mask refits,
//! - In-place `queue.write_buffer` material/light/sky updates,
//! - Cached `wgpu::BindGroup`s and a persistent `MAP_READ` staging buffer.

use crate::RayTracingError;
use crate::acceleration::{
    ProGpuBlas, ProGpuTlas, TlasInstanceInput, TriangleBlasInput, create_tlas, create_triangle_blas,
};
use crate::bvh::{
    CpuRayTracer, GpuBvhNode, GpuInstanceMeta, GpuMaterial, GpuPointLight, GpuRayTracingUniforms,
    GpuTriangle, RayTracingSceneBuffers, pack_gpu_lights, pack_gpu_materials,
};
use crate::capabilities::{RayTracingCapabilities, RayTracingTier};
use crate::pipeline::{
    ProGpuRayTracingPipeline, ProGpuRayTracingPipelineDescriptor, RayTracingCommandEncoderExt,
    RayTracingDeviceExt, RayTracingIntersectionGroup, RayTracingStageDesc,
};
use crate::scene::{
    RayTracingMaterial, RayTracingPointLight, RayTracingRenderSettings, RayTracingScene,
    RayTracingSky,
};
#[cfg(not(target_arch = "wasm32"))]
use std::sync::Mutex;
use wgpu::util::DeviceExt;

/// Canonical WGSL shader sources required to initialize [`RayTracingRenderer`].
#[derive(Clone, Copy, Debug)]
pub struct RayTracingShaderSources<'a> {
    /// Portable compute SAH-BVH path tracing shader (`RayTracingComputeBvh.wgsl`).
    pub compute_bvh: &'a str,
    /// Hardware inline ray query shader (`RayTracingQuery.wgsl`).
    pub query: &'a str,
    /// Hardware inline ray query shader with vertex-return extension (`RayTracingQueryVertexReturn.wgsl`).
    pub query_vertex_return: &'a str,
    /// Hardware ray tracing pipeline shader (`RayTracingPipeline.wgsl`).
    pub pipeline: &'a str,
    /// Hardware ray tracing pipeline shader with invocation reorder (`RayTracingPipelineReorder.wgsl`).
    pub pipeline_reorder: &'a str,
}

/// Per-frame telemetry produced by [`RayTracingRenderer::render_frame`].
#[derive(Clone, Debug, PartialEq)]
pub struct RayTracingFrameStats {
    /// Execution tier that rendered this frame.
    pub active_tier: RayTracingTier,
    /// Output width in pixels.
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
    /// Whether the active hardware BLASes have been compacted via `Queue::compact_blas`.
    pub blas_compacted: bool,
    /// Whether `EXPERIMENTAL_RAY_HIT_VERTEX_RETURN` is active on the hardware ray-query shader.
    pub using_vertex_return: bool,
    /// Whether `EXPERIMENTAL_RAY_TRACING_INVOCATION_REORDER` (SER) is active on the hardware RT pipeline.
    pub using_invocation_reorder: bool,
    /// Whether `RayTracingPass::trace_rays_indirect` was used for this frame.
    pub using_indirect_dispatch: bool,
    /// Cumulative number of full BLAS build passes performed by this renderer.
    pub blas_build_count: u64,
    /// Cumulative number of TLAS builds/in-place refits performed by this renderer.
    pub tlas_update_count: u64,
}

struct GpuSceneResources {
    bvh_buffer: wgpu::Buffer,
    bvh_tri_buffer: wgpu::Buffer,
    mesh_tri_buffer: wgpu::Buffer,
    instance_meta_buffer: wgpu::Buffer,
    instance_capacity: usize,
    mat_buffer: wgpu::Buffer,
    mat_capacity: usize,
    light_buffer: wgpu::Buffer,
    light_capacity: usize,
    hw_blases: Vec<ProGpuBlas>,
    hw_tlas: Option<ProGpuTlas>,
    blas_compacted: bool,
    bvh_dirty: bool,
}

struct OutputTarget {
    width: u32,
    height: u32,
    texture: wgpu::Texture,
    view: wgpu::TextureView,
    accum_buffer: wgpu::Buffer,
}

#[derive(Default)]
struct CachedBindGroups {
    compute_bvh: Option<wgpu::BindGroup>,
    hw_query: Option<wgpu::BindGroup>,
    hw_rt: Option<wgpu::BindGroup>,
}

impl CachedBindGroups {
    fn clear(&mut self) {
        self.compute_bvh = None;
        self.hw_query = None;
        self.hw_rt = None;
    }
}

#[cfg(not(target_arch = "wasm32"))]
struct StagingReadback {
    width: u32,
    height: u32,
    padded_row: u32,
    buffer: wgpu::Buffer,
}

/// Stateful multi-tier ProGPU ray tracing renderer.
pub struct RayTracingRenderer {
    device: wgpu::Device,
    queue: wgpu::Queue,
    capabilities: RayTracingCapabilities,
    uniform_buffer: wgpu::Buffer,
    indirect_dispatch_buffer: Option<wgpu::Buffer>,

    compute_bvh_bgl: wgpu::BindGroupLayout,
    compute_bvh_pipeline: wgpu::ComputePipeline,

    hw_query_bgl: Option<wgpu::BindGroupLayout>,
    hw_query_pipeline: Option<wgpu::ComputePipeline>,
    using_vertex_return: bool,

    hw_rt_bgl: Option<wgpu::BindGroupLayout>,
    hw_rt_pipeline: Option<ProGpuRayTracingPipeline>,
    using_invocation_reorder: bool,

    prefer_blas_compaction: bool,
    prefer_indirect_dispatch: bool,

    scene: Option<RayTracingScene>,
    scene_buffers: Option<RayTracingSceneBuffers>,
    gpu_scene: Option<GpuSceneResources>,
    target: Option<OutputTarget>,
    bind_groups: CachedBindGroups,
    #[cfg(not(target_arch = "wasm32"))]
    staging_cache: Mutex<Option<StagingReadback>>,

    cpu_tracer: CpuRayTracer,
    accumulated_frames: u32,
    blas_build_count: u64,
    tlas_update_count: u64,
}

impl RayTracingRenderer {
    /// Initialize a ray tracing renderer on `device` / `queue`, automatically compiling pipelines
    /// for every tier supported by `device` (Compute BVH, Hardware Ray Query, Hardware RT Pipeline).
    pub fn new_with_shaders(
        device: wgpu::Device,
        queue: wgpu::Queue,
        adapter_summary: impl Into<String>,
        shaders: RayTracingShaderSources<'_>,
    ) -> Result<Self, RayTracingError> {
        let capabilities = RayTracingCapabilities::from_device(&device, adapter_summary);
        Self::new_with_capabilities_and_shaders(device, queue, capabilities, shaders)
    }

    /// Initialize a ray tracing renderer using a pre-probed [`RayTracingCapabilities`] snapshot
    /// (preserving adapter-only metadata such as `invocation_reorder_mode`).
    pub fn new_with_capabilities_and_shaders(
        device: wgpu::Device,
        queue: wgpu::Queue,
        capabilities: RayTracingCapabilities,
        shaders: RayTracingShaderSources<'_>,
    ) -> Result<Self, RayTracingError> {
        let uniform_buffer = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU RayTracing Uniforms"),
            size: std::mem::size_of::<GpuRayTracingUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });

        let indirect_dispatch_buffer = if capabilities.supports_ray_tracing_pipelines_indirect {
            Some(device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("ProGPU RayTracing Indirect Dispatch"),
                size: 12,
                usage: wgpu::BufferUsages::INDIRECT | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            }))
        } else {
            None
        };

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
            source: wgpu::ShaderSource::Wgsl(shaders.compute_bvh.into()),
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

        // 2. Hardware Inline Ray Query pipeline (Metal / Vulkan / DX12 when EXPERIMENTAL_RAY_QUERY enabled).
        // Automatically activates `wgpu_ray_query_vertex_return` when `EXPERIMENTAL_RAY_HIT_VERTEX_RETURN` is enabled.
        let using_vertex_return =
            capabilities.supports_ray_query && capabilities.supports_ray_hit_vertex_return;
        let (hw_query_bgl, hw_query_pipeline) = if capabilities.supports_ray_query {
            let bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("ProGPU RayTracing HardwareQuery BGL"),
                entries: &[
                    uniform_entry(0, wgpu::ShaderStages::COMPUTE),
                    accel_entry(1, wgpu::ShaderStages::COMPUTE, using_vertex_return),
                    storage_ro_entry(2, wgpu::ShaderStages::COMPUTE),
                    storage_ro_entry(3, wgpu::ShaderStages::COMPUTE),
                    storage_ro_entry(4, wgpu::ShaderStages::COMPUTE),
                    storage_rw_entry(5, wgpu::ShaderStages::COMPUTE),
                    storage_tex_entry(6, wgpu::ShaderStages::COMPUTE),
                    storage_ro_entry(7, wgpu::ShaderStages::COMPUTE),
                ],
            });
            let (shader_label, shader_src) = if using_vertex_return {
                (
                    "ProGPU RayTracingQueryVertexReturn.wgsl",
                    shaders.query_vertex_return,
                )
            } else {
                ("ProGPU RayTracingQuery.wgsl", shaders.query)
            };
            let module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some(shader_label),
                source: wgpu::ShaderSource::Wgsl(shader_src.into()),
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

        // 3. Hardware Ray Tracing Pipeline (wgpu 31 PR #10144, Vulkan when EXPERIMENTAL_RAY_TRACING_PIPELINES enabled).
        // Automatically activates Shader Execution Reordering (`wgpu_ray_tracing_invocation_reorder`)
        // when `EXPERIMENTAL_RAY_TRACING_INVOCATION_REORDER` is enabled on the device.
        let using_invocation_reorder = capabilities.supports_ray_tracing_pipelines
            && capabilities.supports_ray_tracing_invocation_reorder;
        let (hw_rt_bgl, hw_rt_pipeline) = if capabilities.supports_ray_tracing_pipelines {
            let rt_stages = wgpu::ShaderStages::RAY_GENERATION
                | wgpu::ShaderStages::CLOSEST_HIT
                | wgpu::ShaderStages::MISS;
            let bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("ProGPU RayTracing HardwarePipeline BGL"),
                entries: &[
                    uniform_entry(0, rt_stages),
                    accel_entry(1, wgpu::ShaderStages::RAY_GENERATION, false),
                    storage_ro_entry(2, rt_stages),
                    storage_ro_entry(3, rt_stages),
                    storage_ro_entry(4, rt_stages),
                    storage_rw_entry(5, wgpu::ShaderStages::RAY_GENERATION),
                    storage_tex_entry(6, wgpu::ShaderStages::RAY_GENERATION),
                    storage_ro_entry(7, rt_stages),
                ],
            });
            let (shader_label, shader_src) = if using_invocation_reorder {
                (
                    "ProGPU RayTracingPipelineReorder.wgsl",
                    shaders.pipeline_reorder,
                )
            } else {
                (
                    "ProGPU RayTracingPipeline.wgsl",
                    shaders.pipeline,
                )
            };
            let module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some(shader_label),
                source: wgpu::ShaderSource::Wgsl(shader_src.into()),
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
                    // Iterative bounce loop inside `@ray_generation` (never recursing from
                    // closest-hit/miss), so depth 1 satisfies all Vulkan adapters including
                    // software drivers with `max_ray_recursion_depth == 1`.
                    max_recursion_depth: 1,
                    cache: None,
                })?;
            (Some(bgl), Some(pipeline))
        } else {
            (None, None)
        };

        let prefer_indirect_dispatch = capabilities.supports_ray_tracing_pipelines_indirect;

        Ok(Self {
            device,
            queue,
            capabilities,
            uniform_buffer,
            indirect_dispatch_buffer,
            compute_bvh_bgl,
            compute_bvh_pipeline,
            hw_query_bgl,
            hw_query_pipeline,
            using_vertex_return,
            hw_rt_bgl,
            hw_rt_pipeline,
            using_invocation_reorder,
            prefer_blas_compaction: true,
            prefer_indirect_dispatch,
            scene: None,
            scene_buffers: None,
            gpu_scene: None,
            target: None,
            bind_groups: CachedBindGroups::default(),
            #[cfg(not(target_arch = "wasm32"))]
            staging_cache: Mutex::new(None),
            cpu_tracer: CpuRayTracer::new(),
            accumulated_frames: 0,
            blas_build_count: 0,
            tlas_update_count: 0,
        })
    }

    /// Capabilities reported by this renderer's [`wgpu::Device`].
    pub fn capabilities(&self) -> &RayTracingCapabilities {
        &self.capabilities
    }

    /// Whether `EXPERIMENTAL_RAY_HIT_VERTEX_RETURN` is active on the hardware ray-query pipeline.
    pub fn is_using_vertex_return(&self) -> bool {
        self.using_vertex_return
    }

    /// Whether `EXPERIMENTAL_RAY_TRACING_INVOCATION_REORDER` (SER) is active on the hardware RT pipeline.
    pub fn is_using_invocation_reorder(&self) -> bool {
        self.using_invocation_reorder
    }

    /// Configure whether static BLASes should be compacted automatically on [`Self::set_scene`]
    /// via `Blas::prepare_compaction_async` + `Queue::compact_blas` (default: `true`).
    pub fn set_prefer_blas_compaction(&mut self, enable: bool) {
        self.prefer_blas_compaction = enable;
    }

    /// Configure whether [`wgpu::RayTracingPass::trace_rays_indirect`] is used when
    /// `EXPERIMENTAL_RAY_TRACING_PIPELINES_INDIRECT` is enabled (default: `true` when supported).
    pub fn set_prefer_indirect_dispatch(&mut self, enable: bool) {
        self.prefer_indirect_dispatch =
            enable && self.capabilities.supports_ray_tracing_pipelines_indirect;
    }

    /// Whether the active scene's hardware BLASes are currently compacted.
    pub fn is_blas_compacted(&self) -> bool {
        self.gpu_scene
            .as_ref()
            .is_some_and(|gpu| gpu.blas_compacted)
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

    /// Mutably borrow the loaded scene's camera (resets progressive accumulation with zero AS rebuild).
    pub fn update_camera(&mut self, camera: crate::RayTracingCamera) {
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

    /// Upload `scene` to GPU buffers (SAH-BVH + compacted hardware BLASes + updatable TLAS).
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
        let mesh_tris: &[GpuTriangle] = if buffers.mesh_triangles.is_empty() {
            &empty_tri
        } else {
            &buffers.mesh_triangles
        };
        let empty_inst = [GpuInstanceMeta {
            mesh_tri_offset: 0,
            material_index: 0,
            flags: 0,
            pad: 0,
        }];
        let inst_meta: &[GpuInstanceMeta] = if buffers.instance_meta.is_empty() {
            &empty_inst
        } else {
            &buffers.instance_meta
        };
        let mats: &[GpuMaterial] = &buffers.materials;
        let lights: &[GpuPointLight] = &buffers.lights;

        let instance_capacity = inst_meta.len();
        let mat_capacity = mats.len();
        let light_capacity = lights.len();

        let bvh_buffer = self
            .device
            .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some("ProGPU RayTracing BVH"),
                contents: bytemuck::cast_slice(bvh_slice),
                usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            });
        let bvh_tri_buffer = self
            .device
            .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some("ProGPU RayTracing BVH Triangles"),
                contents: bytemuck::cast_slice(bvh_tris),
                usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            });
        let mesh_tri_buffer = self
            .device
            .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some("ProGPU RayTracing Unique Mesh Triangles"),
                contents: bytemuck::cast_slice(mesh_tris),
                usage: wgpu::BufferUsages::STORAGE,
            });
        let instance_meta_buffer =
            self.device
                .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                    label: Some("ProGPU RayTracing Instance Meta"),
                    contents: bytemuck::cast_slice(inst_meta),
                    usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
                });
        let mat_buffer = self
            .device
            .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some("ProGPU RayTracing Materials"),
                contents: bytemuck::cast_slice(mats),
                usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            });
        let light_buffer = self
            .device
            .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some("ProGPU RayTracing Lights"),
                contents: bytemuck::cast_slice(lights),
                usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            });

        // Build hardware BLASes + TLAS if hardware ray queries or RT pipelines are enabled.
        let mut hw_blases = Vec::new();
        let mut hw_tlas = None;
        #[cfg_attr(target_arch = "wasm32", allow(unused_mut))]
        let mut blas_compacted = false;
        if (self.capabilities.supports_ray_query
            || self.capabilities.supports_ray_tracing_pipelines)
            && !scene.meshes.is_empty()
            && !scene.instances.is_empty()
        {
            let mut blas_flags = wgpu::AccelerationStructureFlags::PREFER_FAST_TRACE;
            #[cfg(not(target_arch = "wasm32"))]
            if self.prefer_blas_compaction {
                blas_flags |= wgpu::AccelerationStructureFlags::ALLOW_COMPACTION;
            }
            if self.using_vertex_return {
                blas_flags |= wgpu::AccelerationStructureFlags::ALLOW_RAY_HIT_VERTEX_RETURN;
            }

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
                        transform: None,
                        geometry_flags: wgpu::AccelerationStructureGeometryFlags::OPAQUE,
                        flags: blas_flags,
                        update_mode: wgpu::AccelerationStructureUpdateMode::Build,
                    },
                )?;
                hw_blases.push(blas);
            }
            if !hw_blases.is_empty() {
                // Step 1: Build all BLASes.
                {
                    let mut encoder =
                        self.device
                            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                                label: Some("ProGPU RayTracing Build BLAS"),
                            });
                    let blas_refs: Vec<&ProGpuBlas> = hw_blases.iter().collect();
                    encoder.build_progpu_acceleration_structures(&blas_refs, &[]);
                    self.queue.submit([encoder.finish()]);
                    self.blas_build_count = self.blas_build_count.saturating_add(1);
                }

                // Step 2: Compact static BLASes via `prepare_compaction_async` + `queue.compact_blas`
                // before populating the TLAS, reducing GPU AS VRAM and improving BVH cache hit rate.
                #[cfg(not(target_arch = "wasm32"))]
                if self.prefer_blas_compaction {
                    let compacted = crate::acceleration::compact_blases_blocking(
                        &self.device,
                        &self.queue,
                        &mut hw_blases,
                    )?;
                    blas_compacted = compacted == hw_blases.len() && compacted > 0;
                }

                // Step 3: Build an updatable TLAS (`ALLOW_UPDATE` + `PreferUpdate`) referencing the
                // compacted BLASes so subsequent transforms/visibility edits only refit the TLAS.
                let mut tlas = create_tlas(
                    &self.device,
                    Some("ProGPU RayTracing TLAS"),
                    scene.instances.len() as u32,
                    wgpu::AccelerationStructureFlags::PREFER_FAST_TRACE
                        | wgpu::AccelerationStructureFlags::ALLOW_UPDATE,
                    wgpu::AccelerationStructureUpdateMode::PreferUpdate,
                )?;
                let mut tlas_inputs = Vec::with_capacity(scene.instances.len());
                for (inst_idx, inst) in scene.instances.iter().enumerate() {
                    if let Some(blas) = hw_blases.get(inst.mesh_index) {
                        let mesh_offset = buffers
                            .mesh_triangle_offsets
                            .get(inst.mesh_index)
                            .copied()
                            .unwrap_or(0);
                        tlas_inputs.push(TlasInstanceInput {
                            blas,
                            transform: inst.transform,
                            custom_data: mesh_offset,
                            mask: inst.mask,
                            intersection_index: 0,
                            flags: wgpu::AccelerationStructureInstanceFlags::empty(),
                        });
                    }
                    let _ = inst_idx;
                }
                tlas.set_instances(&tlas_inputs)?;

                let mut encoder =
                    self.device
                        .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                            label: Some("ProGPU RayTracing Build TLAS"),
                        });
                encoder.build_progpu_tlas(&tlas);
                self.queue.submit([encoder.finish()]);
                self.tlas_update_count = self.tlas_update_count.saturating_add(1);
                hw_tlas = Some(tlas);
            }
        }

        self.scene = Some(scene);
        self.scene_buffers = Some(buffers);
        self.gpu_scene = Some(GpuSceneResources {
            bvh_buffer,
            bvh_tri_buffer,
            mesh_tri_buffer,
            instance_meta_buffer,
            instance_capacity,
            mat_buffer,
            mat_capacity,
            light_buffer,
            light_capacity,
            hw_blases,
            hw_tlas,
            blas_compacted,
            bvh_dirty: false,
        });
        self.bind_groups.clear();
        self.reset_accumulation();
        Ok(())
    }

    /// Update materials, point/area lights, and sky in place via `queue.write_buffer` with
    /// **zero BLAS, TLAS, or BVH rebuilds**.
    pub fn update_materials_and_lights(
        &mut self,
        materials: &[RayTracingMaterial],
        lights: &[RayTracingPointLight],
        sky: RayTracingSky,
    ) -> Result<(), RayTracingError> {
        let Some(scene) = self.scene.as_mut() else {
            return Err(RayTracingError::InvalidInput("no scene loaded".to_string()));
        };
        scene.materials = materials.to_vec();
        scene.lights = lights.to_vec();
        scene.sky = sky;

        let packed_mats = pack_gpu_materials(&scene.materials);
        let packed_lights = pack_gpu_lights(&scene.lights);

        if let Some(buffers) = self.scene_buffers.as_mut() {
            buffers.materials = packed_mats.clone();
            buffers.lights = packed_lights.clone();
        }

        if let Some(gpu) = self.gpu_scene.as_mut() {
            if packed_mats.len() <= gpu.mat_capacity {
                self.queue
                    .write_buffer(&gpu.mat_buffer, 0, bytemuck::cast_slice(&packed_mats));
            } else {
                gpu.mat_buffer =
                    self.device
                        .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                            label: Some("ProGPU RayTracing Materials"),
                            contents: bytemuck::cast_slice(&packed_mats),
                            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
                        });
                gpu.mat_capacity = packed_mats.len();
                self.bind_groups.clear();
            }

            if packed_lights.len() <= gpu.light_capacity {
                self.queue
                    .write_buffer(&gpu.light_buffer, 0, bytemuck::cast_slice(&packed_lights));
            } else {
                gpu.light_buffer =
                    self.device
                        .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                            label: Some("ProGPU RayTracing Lights"),
                            contents: bytemuck::cast_slice(&packed_lights),
                            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
                        });
                gpu.light_capacity = packed_lights.len();
                self.bind_groups.clear();
            }
        }

        self.reset_accumulation();
        Ok(())
    }

    /// Update specific TLAS instance transforms and visibility masks in place (using
    /// `ProGpuTlas::set_instance` + `encoder.build_progpu_tlas`) with **zero BLAS rebuilds**
    /// and **zero triangle buffer uploads**.
    ///
    /// Returns `Ok(true)` if the hardware TLAS was updated in place, or `Ok(false)` when no
    /// hardware TLAS is active (in which case the CPU/Compute BVH is marked dirty for lazy rebuild).
    pub fn update_instance_transforms(
        &mut self,
        updates: &[(usize, [f32; 12], u8)],
    ) -> Result<bool, RayTracingError> {
        let Some(scene) = self.scene.as_mut() else {
            return Err(RayTracingError::InvalidInput("no scene loaded".to_string()));
        };
        if updates.is_empty() {
            return Ok(false);
        }

        for &(idx, transform, mask) in updates {
            let inst = scene.instances.get_mut(idx).ok_or_else(|| {
                RayTracingError::InvalidInput(format!("instance index {idx} out of range"))
            })?;
            inst.transform = transform;
            inst.mask = mask;
        }

        let mut updated_hw = false;
        if let (Some(gpu), Some(buffers)) = (self.gpu_scene.as_mut(), self.scene_buffers.as_ref()) {
            gpu.bvh_dirty = true;
            if let Some(tlas) = gpu.hw_tlas.as_mut() {
                for &(idx, transform, mask) in updates {
                    let inst = &scene.instances[idx];
                    if let Some(blas) = gpu.hw_blases.get(inst.mesh_index) {
                        let mesh_offset = buffers
                            .mesh_triangle_offsets
                            .get(inst.mesh_index)
                            .copied()
                            .unwrap_or(0);
                        tlas.set_instance(
                            idx,
                            Some(&TlasInstanceInput {
                                blas,
                                transform,
                                custom_data: mesh_offset,
                                mask,
                                intersection_index: 0,
                                flags: wgpu::AccelerationStructureInstanceFlags::empty(),
                            }),
                        )?;
                    }
                }
                let mut encoder =
                    self.device
                        .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                            label: Some("ProGPU RayTracing Refit TLAS"),
                        });
                encoder.build_progpu_tlas(tlas);
                self.queue.submit([encoder.finish()]);
                self.tlas_update_count = self.tlas_update_count.saturating_add(1);
                updated_hw = true;
            }
        }

        self.reset_accumulation();
        Ok(updated_hw)
    }

    /// Fast-path scene update for transform, visibility-mask, material, light, and sky edits:
    /// when mesh topology and instance counts are unchanged and a hardware TLAS is active,
    /// updates ONLY the TLAS + metadata/material/light buffers with **zero BLAS rebuilds**.
    /// Falls back automatically to [`Self::set_scene`] if meshes or instance topology changed.
    ///
    /// Returns `Ok(true)` when the zero-BLAS-rebuild fast path was taken, `Ok(false)` when a
    /// full [`Self::set_scene`] rebuild was required.
    pub fn update_scene_transforms(
        &mut self,
        new_scene: RayTracingScene,
    ) -> Result<bool, RayTracingError> {
        let same_topology = self.scene.as_ref().is_some_and(|cur| {
            cur.meshes.len() == new_scene.meshes.len()
                && cur.instances.len() == new_scene.instances.len()
                && cur
                    .instances
                    .iter()
                    .zip(new_scene.instances.iter())
                    .all(|(a, b)| a.mesh_index == b.mesh_index)
                && cur
                    .meshes
                    .iter()
                    .zip(new_scene.meshes.iter())
                    .all(|(a, b)| a == b)
        });

        let has_hw_tlas = self
            .gpu_scene
            .as_ref()
            .is_some_and(|gpu| gpu.hw_tlas.is_some());

        if !same_topology || !has_hw_tlas {
            self.set_scene(new_scene)?;
            return Ok(false);
        }

        // Fast path: update camera, sky, materials, lights, instance metadata, and TLAS in place!
        let packed_mats = pack_gpu_materials(&new_scene.materials);
        let packed_lights = pack_gpu_lights(&new_scene.lights);

        if let (Some(gpu), Some(buffers)) = (self.gpu_scene.as_mut(), self.scene_buffers.as_mut()) {
            buffers.materials = packed_mats.clone();
            buffers.lights = packed_lights.clone();

            for (slot, inst) in new_scene.instances.iter().enumerate() {
                if let Some(meta) = buffers.instance_meta.get_mut(slot) {
                    meta.material_index =
                        (inst.material_index.min(packed_mats.len().saturating_sub(1))) as u32;
                }
            }

            if buffers.instance_meta.len() <= gpu.instance_capacity
                && !buffers.instance_meta.is_empty()
            {
                self.queue.write_buffer(
                    &gpu.instance_meta_buffer,
                    0,
                    bytemuck::cast_slice(&buffers.instance_meta),
                );
            }
            if packed_mats.len() <= gpu.mat_capacity {
                self.queue
                    .write_buffer(&gpu.mat_buffer, 0, bytemuck::cast_slice(&packed_mats));
            } else {
                gpu.mat_buffer =
                    self.device
                        .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                            label: Some("ProGPU RayTracing Materials"),
                            contents: bytemuck::cast_slice(&packed_mats),
                            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
                        });
                gpu.mat_capacity = packed_mats.len();
                self.bind_groups.clear();
            }
            if packed_lights.len() <= gpu.light_capacity {
                self.queue
                    .write_buffer(&gpu.light_buffer, 0, bytemuck::cast_slice(&packed_lights));
            } else {
                gpu.light_buffer =
                    self.device
                        .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                            label: Some("ProGPU RayTracing Lights"),
                            contents: bytemuck::cast_slice(&packed_lights),
                            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
                        });
                gpu.light_capacity = packed_lights.len();
                self.bind_groups.clear();
            }

            if let Some(tlas) = gpu.hw_tlas.as_mut() {
                for (slot, inst) in new_scene.instances.iter().enumerate() {
                    if let Some(blas) = gpu.hw_blases.get(inst.mesh_index) {
                        let mesh_offset = buffers
                            .mesh_triangle_offsets
                            .get(inst.mesh_index)
                            .copied()
                            .unwrap_or(0);
                        tlas.set_instance(
                            slot,
                            Some(&TlasInstanceInput {
                                blas,
                                transform: inst.transform,
                                custom_data: mesh_offset,
                                mask: inst.mask,
                                intersection_index: 0,
                                flags: wgpu::AccelerationStructureInstanceFlags::empty(),
                            }),
                        )?;
                    }
                }
                let mut encoder =
                    self.device
                        .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                            label: Some("ProGPU RayTracing Refit TLAS"),
                        });
                encoder.build_progpu_tlas(tlas);
                self.queue.submit([encoder.finish()]);
                self.tlas_update_count = self.tlas_update_count.saturating_add(1);
            }
            gpu.bvh_dirty = true;
        }

        self.scene = Some(new_scene);
        self.reset_accumulation();
        Ok(true)
    }

    fn ensure_bvh_synced(&mut self) {
        let dirty = self.gpu_scene.as_ref().is_some_and(|gpu| gpu.bvh_dirty);
        if !dirty {
            return;
        }
        let Some(scene) = self.scene.as_ref() else {
            return;
        };
        let buffers = RayTracingSceneBuffers::from_scene(scene);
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

        if let Some(gpu) = self.gpu_scene.as_mut() {
            gpu.bvh_buffer = self
                .device
                .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                    label: Some("ProGPU RayTracing BVH"),
                    contents: bytemuck::cast_slice(bvh_slice),
                    usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
                });
            gpu.bvh_tri_buffer =
                self.device
                    .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                        label: Some("ProGPU RayTracing BVH Triangles"),
                        contents: bytemuck::cast_slice(bvh_tris),
                        usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
                    });
            gpu.bvh_dirty = false;
            self.bind_groups.compute_bvh = None;
        }
        self.scene_buffers = Some(buffers);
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
        self.bind_groups.clear();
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
        if matches!(
            tier,
            RayTracingTier::ComputeBvh | RayTracingTier::CpuReference
        ) {
            self.ensure_bvh_synced();
        }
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
        let mut used_indirect = false;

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
                    if self.bind_groups.hw_rt.is_none() {
                        self.bind_groups.hw_rt =
                            Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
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
                                        resource: gpu_scene.mesh_tri_buffer.as_entire_binding(),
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
                                    wgpu::BindGroupEntry {
                                        binding: 7,
                                        resource:
                                            gpu_scene.instance_meta_buffer.as_entire_binding(),
                                    },
                                ],
                            }));
                    }
                    let bg = self.bind_groups.hw_rt.as_ref().expect("hw_rt BG cached");
                    if self.prefer_indirect_dispatch
                        && let Some(indirect_buf) = self.indirect_dispatch_buffer.as_ref()
                    {
                        let args: [u32; 3] = [width, height, 1];
                        self.queue
                            .write_buffer(indirect_buf, 0, bytemuck::cast_slice(&args));
                        let mut pass =
                            encoder.begin_progpu_ray_tracing_pass(Some("ProGPU Hardware RT Pass"));
                        pass.set_pipeline(pipeline);
                        pass.set_bind_group(0, Some(bg), &[]);
                        pass.trace_rays_indirect(indirect_buf, 0);
                        used_indirect = true;
                    } else {
                        let mut pass =
                            encoder.begin_progpu_ray_tracing_pass(Some("ProGPU Hardware RT Pass"));
                        pass.set_pipeline(pipeline);
                        pass.set_bind_group(0, Some(bg), &[]);
                        pass.trace_rays(width, height, 1);
                    }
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
                    if self.bind_groups.hw_query.is_none() {
                        self.bind_groups.hw_query =
                            Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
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
                                        resource: gpu_scene.mesh_tri_buffer.as_entire_binding(),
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
                                    wgpu::BindGroupEntry {
                                        binding: 7,
                                        resource:
                                            gpu_scene.instance_meta_buffer.as_entire_binding(),
                                    },
                                ],
                            }));
                    }
                    let bg = self
                        .bind_groups
                        .hw_query
                        .as_ref()
                        .expect("hw_query BG cached");
                    let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                        label: Some("ProGPU Hardware RayQuery Pass"),
                        timestamp_writes: None,
                    });
                    pass.set_pipeline(pipeline);
                    pass.set_bind_group(0, bg, &[]);
                    pass.dispatch_workgroups(width.div_ceil(8), height.div_ceil(8), 1);
                }
                RayTracingTier::ComputeBvh => {
                    if self.bind_groups.compute_bvh.is_none() {
                        self.bind_groups.compute_bvh =
                            Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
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
                            }));
                    }
                    let bg = self
                        .bind_groups
                        .compute_bvh
                        .as_ref()
                        .expect("compute_bvh BG cached");
                    let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                        label: Some("ProGPU Compute BVH Pass"),
                        timestamp_writes: None,
                    });
                    pass.set_pipeline(&self.compute_bvh_pipeline);
                    pass.set_bind_group(0, bg, &[]);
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
        let blas_compacted = self
            .gpu_scene
            .as_ref()
            .is_some_and(|gpu| gpu.blas_compacted);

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
            blas_compacted,
            using_vertex_return: tier == RayTracingTier::HardwareRayQuery
                && self.using_vertex_return,
            using_invocation_reorder: tier == RayTracingTier::HardwarePipeline
                && self.using_invocation_reorder,
            using_indirect_dispatch: used_indirect,
            blas_build_count: self.blas_build_count,
            tlas_update_count: self.tlas_update_count,
        })
    }

    /// Blocking native RGBA8 readback of the most recently rendered frame (reusing a persistent
    /// `MAP_READ` staging buffer to eliminate per-frame buffer allocations).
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

        let mut guard = self
            .staging_cache
            .lock()
            .map_err(|e| RayTracingError::Readback(e.to_string()))?;
        let need_new = guard
            .as_ref()
            .is_none_or(|s| s.width != width || s.height != height || s.padded_row != padded_row);
        if need_new {
            let buffer = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("ProGPU RayTracing Readback"),
                size: buffer_size,
                usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
                mapped_at_creation: false,
            });
            *guard = Some(StagingReadback {
                width,
                height,
                padded_row,
                buffer,
            });
        }
        let staging = &guard.as_ref().expect("staging cached").buffer;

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
                buffer: staging,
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

fn accel_entry(
    binding: u32,
    visibility: wgpu::ShaderStages,
    vertex_return: bool,
) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility,
        ty: wgpu::BindingType::AccelerationStructure { vertex_return },
        count: None,
    }
}
