//! Ray tracing facade over [`progpu_raytracing`] wired to ProGPU's canonical embedded WGSL shaders.

#[cfg(feature = "gpu")]
use std::ops::{Deref, DerefMut};

#[cfg(feature = "gpu")]
pub use progpu_raytracing::acceleration;
pub use progpu_raytracing::bvh;
pub use progpu_raytracing::capabilities;
#[cfg(feature = "gpu")]
pub use progpu_raytracing::pipeline;
#[cfg(feature = "gpu")]
pub use progpu_raytracing::renderer;
pub use progpu_raytracing::scene;

#[cfg(all(feature = "gpu", not(target_arch = "wasm32")))]
pub use progpu_raytracing::compact_blases_blocking;
#[cfg(feature = "gpu")]
pub use progpu_raytracing::{
    AabbBlasInput, ProGpuBlas, ProGpuRayTracingPass, ProGpuRayTracingPipeline,
    ProGpuRayTracingPipelineDescriptor, ProGpuTlas, RayTracingCommandEncoderExt,
    RayTracingDeviceExt, RayTracingFrameStats, RayTracingIntersectionGroup,
    RayTracingShaderSources, RayTracingStageDesc, TlasInstanceInput, TriangleBlasInput,
    build_acceleration_structures, build_tlas, create_aabb_blas, create_tlas, create_triangle_blas,
    recommended_device_features, recommended_device_limits, request_ray_tracing_device,
};
pub use progpu_raytracing::{
    CpuRayTracer, GpuBvhNode, GpuInstanceMeta, GpuMaterial, GpuPointLight, GpuRayTracingUniforms,
    GpuTriangle, RayTracingBackendPreference, RayTracingCamera, RayTracingCapabilities,
    RayTracingError, RayTracingInstance, RayTracingInvocationReorderMode, RayTracingMaterial,
    RayTracingMesh, RayTracingPointLight, RayTracingPresetScene, RayTracingRenderSettings,
    RayTracingScene, RayTracingSceneBuffers, RayTracingSky, RayTracingTier, RayTracingToneMapping,
    build_bvh, pack_gpu_lights, pack_gpu_materials,
};

/// Canonical ProGPU ray tracing WGSL sources supplied to [`progpu_raytracing::RayTracingRenderer`].
#[cfg(feature = "gpu")]
pub const CANONICAL_RAY_TRACING_SHADERS: RayTracingShaderSources<'static> =
    RayTracingShaderSources {
        compute_bvh: crate::shaders::RAY_TRACING_COMPUTE_BVH,
        query: crate::shaders::RAY_TRACING_QUERY,
        query_vertex_return: crate::shaders::RAY_TRACING_QUERY_VERTEX_RETURN,
        pipeline: crate::shaders::RAY_TRACING_PIPELINE,
        pipeline_reorder: crate::shaders::RAY_TRACING_PIPELINE_REORDER,
    };

/// Convenience wrapper around [`progpu_raytracing::RayTracingRenderer`] preconfigured with
/// ProGPU's canonical WGSL shader modules.
#[cfg(feature = "gpu")]
pub struct RayTracingRenderer(progpu_raytracing::RayTracingRenderer);

#[cfg(feature = "gpu")]
impl RayTracingRenderer {
    /// Initialize a ray tracing renderer on `device` / `queue` using ProGPU's canonical WGSL
    /// shaders, compiling pipelines for every tier supported by `device`.
    pub fn new(
        device: wgpu::Device,
        queue: wgpu::Queue,
        adapter_summary: impl Into<String>,
    ) -> Result<Self, RayTracingError> {
        progpu_raytracing::RayTracingRenderer::new_with_shaders(
            device,
            queue,
            adapter_summary,
            CANONICAL_RAY_TRACING_SHADERS,
        )
        .map(Self)
    }

    /// Initialize a ray tracing renderer using a pre-probed [`RayTracingCapabilities`] snapshot
    /// and ProGPU's canonical WGSL shaders.
    pub fn new_with_capabilities(
        device: wgpu::Device,
        queue: wgpu::Queue,
        capabilities: RayTracingCapabilities,
    ) -> Result<Self, RayTracingError> {
        progpu_raytracing::RayTracingRenderer::new_with_capabilities_and_shaders(
            device,
            queue,
            capabilities,
            CANONICAL_RAY_TRACING_SHADERS,
        )
        .map(Self)
    }

    /// Borrow the underlying [`progpu_raytracing::RayTracingRenderer`].
    pub fn as_inner(&self) -> &progpu_raytracing::RayTracingRenderer {
        &self.0
    }

    /// Unwrap the underlying [`progpu_raytracing::RayTracingRenderer`].
    pub fn into_inner(self) -> progpu_raytracing::RayTracingRenderer {
        self.0
    }
}

#[cfg(feature = "gpu")]
impl Deref for RayTracingRenderer {
    type Target = progpu_raytracing::RayTracingRenderer;

    fn deref(&self) -> &Self::Target {
        &self.0
    }
}

#[cfg(feature = "gpu")]
impl DerefMut for RayTracingRenderer {
    fn deref_mut(&mut self) -> &mut Self::Target {
        &mut self.0
    }
}

#[cfg(feature = "gpu")]
impl From<progpu_raytracing::RayTracingRenderer> for RayTracingRenderer {
    fn from(inner: progpu_raytracing::RayTracingRenderer) -> Self {
        Self(inner)
    }
}
