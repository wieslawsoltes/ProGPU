//! Ray tracing API, acceleration structures, wgpu 31 ray tracing pipelines, inline ray queries,
//! portable compute SAH-BVH path tracing, and deterministic CPU BVH reference rendering.
//!
//! # Execution Tiers
//!
//! - [`RayTracingTier::HardwarePipeline`]: Dedicated hardware ray tracing pipelines
//!   (`wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES`, wgpu PR #10144) with `@ray_generation`,
//!   `@closest_hit`, `@any_hit`, and `@miss` shader stages.
//! - [`RayTracingTier::HardwareRayQuery`]: Hardware-accelerated inline ray queries
//!   (`wgpu::Features::EXPERIMENTAL_RAY_QUERY`) in compute shaders over BLAS/TLAS structures
//!   (Apple Silicon Metal, Vulkan, DirectX 12).
//! - [`RayTracingTier::ComputeBvh`]: Portable WGSL compute shader traversing a linear SAH-BVH
//!   (runs across all WebGPU backends including Desktop and Browser WebGPU).
//! - [`RayTracingTier::CpuReference`]: Pure-Rust CPU SAH-BVH path tracer available even without
//!   the `gpu` Cargo feature.

#[cfg(feature = "gpu")]
pub mod acceleration;
pub mod bvh;
pub mod capabilities;
#[cfg(feature = "gpu")]
pub mod pipeline;
#[cfg(feature = "gpu")]
pub mod renderer;
pub mod scene;

#[cfg(all(feature = "gpu", not(target_arch = "wasm32")))]
pub use acceleration::compact_blases_blocking;
#[cfg(feature = "gpu")]
pub use acceleration::{
    AabbBlasInput, ProGpuBlas, ProGpuTlas, TlasInstanceInput, TriangleBlasInput,
    build_acceleration_structures, build_tlas, create_aabb_blas, create_tlas, create_triangle_blas,
};
pub use bvh::{
    CpuRayTracer, GpuBvhNode, GpuInstanceMeta, GpuMaterial, GpuPointLight, GpuRayTracingUniforms,
    GpuTriangle, RayTracingSceneBuffers, build_bvh, pack_gpu_lights, pack_gpu_materials,
};
pub use capabilities::{
    RayTracingBackendPreference, RayTracingCapabilities, RayTracingInvocationReorderMode,
    RayTracingTier,
};
#[cfg(feature = "gpu")]
pub use capabilities::{
    recommended_device_features, recommended_device_limits, request_ray_tracing_device,
};
#[cfg(feature = "gpu")]
pub use pipeline::{
    ProGpuRayTracingPass, ProGpuRayTracingPipeline, ProGpuRayTracingPipelineDescriptor,
    RayTracingCommandEncoderExt, RayTracingDeviceExt, RayTracingIntersectionGroup,
    RayTracingStageDesc,
};
#[cfg(feature = "gpu")]
pub use renderer::{RayTracingFrameStats, RayTracingRenderer, RayTracingShaderSources};
pub use scene::{
    RayTracingCamera, RayTracingInstance, RayTracingMaterial, RayTracingMesh, RayTracingPointLight,
    RayTracingPresetScene, RayTracingRenderSettings, RayTracingScene, RayTracingSky,
    RayTracingToneMapping,
};

/// Errors returned by ProGPU ray tracing operations.
#[derive(Debug, thiserror::Error)]
pub enum RayTracingError {
    /// The requested hardware ray tracing feature is not enabled or supported on this adapter/device.
    #[error("ray tracing feature not supported: {0}")]
    UnsupportedFeature(String),
    /// Scene geometry, dimensions, or render parameters are invalid.
    #[error("invalid ray tracing input: {0}")]
    InvalidInput(String),
    /// A GPU readback or buffer mapping operation failed.
    #[error("ray tracing readback failed: {0}")]
    Readback(String),
    /// Underlying WebGPU validation or device error.
    #[cfg(feature = "gpu")]
    #[error("WebGPU ray tracing error: {0}")]
    Gpu(#[from] wgpu::Error),
}
