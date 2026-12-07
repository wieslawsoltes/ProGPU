//! Safe ProGPU wrappers for wgpu 31 Ray Tracing Pipelines (PR #10144) and Ray Tracing Passes.

use crate::ray_tracing::acceleration::{ProGpuBlas, ProGpuTlas};
use crate::ray_tracing::{RayTracingCapabilities, RayTracingError};

/// Single programmable stage in a [`ProGpuRayTracingPipeline`].
#[derive(Clone, Debug)]
pub struct RayTracingStageDesc<'a> {
    /// Compiled WGSL shader module containing the stage entry point.
    pub module: &'a wgpu::ShaderModule,
    /// Optional explicit entry point name (`None` selects the unique stage entry point).
    pub entry_point: Option<&'a str>,
    /// Pipeline compilation options (override constants, zero-init policy).
    pub compilation_options: wgpu::PipelineCompilationOptions<'a>,
}

impl<'a> RayTracingStageDesc<'a> {
    /// Construct a stage descriptor with default compilation options.
    pub fn new(module: &'a wgpu::ShaderModule, entry_point: Option<&'a str>) -> Self {
        Self {
            module,
            entry_point,
            compilation_options: wgpu::PipelineCompilationOptions::default(),
        }
    }

    fn to_wgpu(&self) -> wgpu::RayTracingStage<'a> {
        wgpu::RayTracingStage {
            module: self.module,
            entry_point: self.entry_point,
            compilation_options: self.compilation_options.clone(),
        }
    }
}

/// Hit-shader intersection group in a [`ProGpuRayTracingPipeline`].
#[derive(Clone, Debug)]
pub enum RayTracingIntersectionGroup<'a> {
    /// Triangle intersection group with a required `@closest_hit` and optional `@any_hit` stage.
    Triangle {
        /// Closest-hit shader stage.
        closest_hit: RayTracingStageDesc<'a>,
        /// Optional any-hit shader stage (for alpha testing or transparency filtering).
        any_hit: Option<RayTracingStageDesc<'a>>,
    },
}

/// Descriptor for creating a [`ProGpuRayTracingPipeline`].
#[derive(Clone, Debug)]
pub struct ProGpuRayTracingPipelineDescriptor<'a> {
    /// Debug label shown in GPU debuggers.
    pub label: Option<&'a str>,
    /// Optional explicit pipeline layout (`None` deduces layout from shaders).
    pub layout: Option<&'a wgpu::PipelineLayout>,
    /// Required `@ray_generation` stage.
    pub ray_generation: RayTracingStageDesc<'a>,
    /// Required `@miss` stage.
    pub miss: RayTracingStageDesc<'a>,
    /// Indexed hit-group descriptors referenced by `TlasInstance::intersection_index`.
    pub intersections: &'a [RayTracingIntersectionGroup<'a>],
    /// Maximum recursive `traceRay` depth (must be `>= 1`).
    pub max_recursion_depth: u32,
    /// Optional pipeline cache passed to [`wgpu::RayTracingPipelineDescriptor::cache`].
    pub cache: Option<&'a wgpu::PipelineCache>,
}

/// Safe handle to a hardware [`wgpu::RayTracingPipeline`] (wgpu 31 PR #10144).
#[derive(Clone, Debug)]
pub struct ProGpuRayTracingPipeline {
    inner: wgpu::RayTracingPipeline,
    max_recursion_depth: u32,
}

impl ProGpuRayTracingPipeline {
    /// Borrow the underlying [`wgpu::RayTracingPipeline`].
    pub fn raw(&self) -> &wgpu::RayTracingPipeline {
        &self.inner
    }

    /// Retrieve the bind group layout at `index`.
    pub fn get_bind_group_layout(&self, index: u32) -> wgpu::BindGroupLayout {
        self.inner.get_bind_group_layout(index)
    }

    /// Maximum recursion depth configured for this pipeline.
    pub fn max_recursion_depth(&self) -> u32 {
        self.max_recursion_depth
    }
}

/// Active ray tracing command pass wrapping [`wgpu::RayTracingPass`].
pub struct ProGpuRayTracingPass<'a> {
    inner: wgpu::RayTracingPass<'a>,
}

impl<'a> ProGpuRayTracingPass<'a> {
    /// Bind a [`ProGpuRayTracingPipeline`] for subsequent `trace_rays` dispatches.
    pub fn set_pipeline(&mut self, pipeline: &ProGpuRayTracingPipeline) {
        self.inner.set_pipeline(pipeline.raw());
    }

    /// Bind a [`wgpu::BindGroup`] at `index` with optional dynamic buffer offsets.
    pub fn set_bind_group(
        &mut self,
        index: u32,
        bind_group: Option<&wgpu::BindGroup>,
        offsets: &[wgpu::DynamicOffset],
    ) {
        self.inner.set_bind_group(index, bind_group, offsets);
    }

    /// Write immediate push-constant data (requires [`wgpu::Features::IMMEDIATES`]).
    pub fn set_immediates(&mut self, offset: u32, data: &[u8]) {
        self.inner.set_immediates(offset, data);
    }

    /// Insert a single GPU debugger marker.
    pub fn insert_debug_marker(&mut self, label: &str) {
        self.inner.insert_debug_marker(label);
    }

    /// Begin a scoped GPU debugger group.
    pub fn push_debug_group(&mut self, label: &str) {
        self.inner.push_debug_group(label);
    }

    /// End the current GPU debugger group.
    pub fn pop_debug_group(&mut self) {
        self.inner.pop_debug_group();
    }

    /// Dispatch a 3D grid of ray-generation shader invocations `(x, y, z)`.
    pub fn trace_rays(&mut self, x: u32, y: u32, z: u32) {
        self.inner.trace_rays(x, y, z);
    }

    /// Dispatch rays with dimensions read from an indirect buffer (`DispatchIndirectArgs`).
    ///
    /// Requires [`wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES_INDIRECT`].
    pub fn trace_rays_indirect(
        &mut self,
        indirect_buffer: &wgpu::Buffer,
        indirect_offset: wgpu::BufferAddress,
    ) {
        self.inner
            .trace_rays_indirect(indirect_buffer, indirect_offset);
    }
}

/// Extension methods on [`wgpu::Device`] for ProGPU ray tracing pipelines and capability probing.
pub trait RayTracingDeviceExt {
    /// Query enabled ray tracing capabilities on this device.
    fn progpu_ray_tracing_capabilities(&self, adapter_summary: &str) -> RayTracingCapabilities;

    /// Create a hardware [`ProGpuRayTracingPipeline`] (requires
    /// [`wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES`]).
    fn create_progpu_ray_tracing_pipeline(
        &self,
        desc: &ProGpuRayTracingPipelineDescriptor<'_>,
    ) -> Result<ProGpuRayTracingPipeline, RayTracingError>;
}

impl RayTracingDeviceExt for wgpu::Device {
    fn progpu_ray_tracing_capabilities(&self, adapter_summary: &str) -> RayTracingCapabilities {
        RayTracingCapabilities::from_device(self, adapter_summary)
    }

    fn create_progpu_ray_tracing_pipeline(
        &self,
        desc: &ProGpuRayTracingPipelineDescriptor<'_>,
    ) -> Result<ProGpuRayTracingPipeline, RayTracingError> {
        if !self
            .features()
            .contains(wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES)
        {
            return Err(RayTracingError::UnsupportedFeature(
                "Device does not have EXPERIMENTAL_RAY_TRACING_PIPELINES enabled (wgpu 31 requires Vulkan VK_KHR_ray_tracing_pipeline)".to_string(),
            ));
        }
        if desc.max_recursion_depth == 0 {
            return Err(RayTracingError::InvalidInput(
                "Ray tracing pipeline max_recursion_depth must be at least 1".to_string(),
            ));
        }

        let intersections: Vec<wgpu::RayTracingIntersectionDescriptor<'_>> = desc
            .intersections
            .iter()
            .map(|group| match group {
                RayTracingIntersectionGroup::Triangle {
                    closest_hit,
                    any_hit,
                } => wgpu::RayTracingIntersectionDescriptor::Triangle {
                    closest_hit: closest_hit.to_wgpu(),
                    any_hit: any_hit.as_ref().map(RayTracingStageDesc::to_wgpu),
                },
            })
            .collect();

        let inner = self.create_ray_tracing_pipeline(&wgpu::RayTracingPipelineDescriptor {
            label: desc.label,
            layout: desc.layout,
            ray_generation: desc.ray_generation.to_wgpu(),
            miss: desc.miss.to_wgpu(),
            intersections: &intersections,
            max_recursion_depth: desc.max_recursion_depth,
            cache: desc.cache,
        });

        Ok(ProGpuRayTracingPipeline {
            inner,
            max_recursion_depth: desc.max_recursion_depth,
        })
    }
}

/// Extension methods on [`wgpu::CommandEncoder`] for ProGPU ray tracing passes and BLAS/TLAS builds.
pub trait RayTracingCommandEncoderExt {
    /// Record acceleration structure builds for `blases` and `tlases`.
    fn build_progpu_acceleration_structures(
        &mut self,
        blases: &[&ProGpuBlas],
        tlases: &[&ProGpuTlas],
    );

    /// Record a TLAS-only build or incremental refit without rebuilding any BLAS.
    fn build_progpu_tlas(&mut self, tlas: &ProGpuTlas);

    /// Begin a hardware ray tracing pass (`CommandEncoder::begin_ray_tracing_pass`).
    fn begin_progpu_ray_tracing_pass<'a>(
        &'a mut self,
        label: Option<&'a str>,
    ) -> ProGpuRayTracingPass<'a>;
}

impl RayTracingCommandEncoderExt for wgpu::CommandEncoder {
    fn build_progpu_acceleration_structures(
        &mut self,
        blases: &[&ProGpuBlas],
        tlases: &[&ProGpuTlas],
    ) {
        crate::ray_tracing::acceleration::build_acceleration_structures(self, blases, tlases);
    }

    fn build_progpu_tlas(&mut self, tlas: &ProGpuTlas) {
        crate::ray_tracing::acceleration::build_tlas(self, tlas);
    }

    fn begin_progpu_ray_tracing_pass<'a>(
        &'a mut self,
        label: Option<&'a str>,
    ) -> ProGpuRayTracingPass<'a> {
        ProGpuRayTracingPass {
            inner: self.begin_ray_tracing_pass(&wgpu::RayTracingPassDescriptor { label }),
        }
    }
}
