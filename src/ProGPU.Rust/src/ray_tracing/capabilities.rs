//! Ray tracing capability probing, tier selection, and wgpu 31 device feature negotiation.

use crate::ray_tracing::RayTracingError;

/// Execution tier used to trace rays.
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Hash)]
#[repr(u32)]
pub enum RayTracingTier {
    /// Pure-Rust CPU SAH-BVH path tracer (always available, zero GPU dependencies).
    CpuReference = 1,
    /// Portable WGSL compute shader SAH-BVH path tracer (all WebGPU backends, desktop & browser).
    ComputeBvh = 2,
    /// Hardware-accelerated inline ray queries (`EXPERIMENTAL_RAY_QUERY`, Metal / Vulkan / DX12).
    HardwareRayQuery = 3,
    /// Hardware ray tracing pipelines (`EXPERIMENTAL_RAY_TRACING_PIPELINES`, wgpu 31 PR #10144, Vulkan).
    HardwarePipeline = 4,
}

impl RayTracingTier {
    /// Human-readable short display name for UI badges and telemetry.
    pub const fn display_name(self) -> &'static str {
        match self {
            Self::CpuReference => "CPU Reference BVH",
            Self::ComputeBvh => "GPU Compute BVH",
            Self::HardwareRayQuery => "Hardware Ray Query (BLAS/TLAS)",
            Self::HardwarePipeline => "Hardware RT Pipeline (wgpu 31)",
        }
    }

    /// Whether this tier uses hardware-accelerated BLAS/TLAS traversal.
    pub const fn is_hardware_accelerated(self) -> bool {
        matches!(self, Self::HardwareRayQuery | Self::HardwarePipeline)
    }
}

/// Caller preference for selecting an execution tier.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum RayTracingBackendPreference {
    /// Automatically pick the highest tier supported by the current device.
    #[default]
    Auto,
    /// Require hardware ray tracing pipelines (`EXPERIMENTAL_RAY_TRACING_PIPELINES`).
    HardwarePipeline,
    /// Require hardware inline ray queries (`EXPERIMENTAL_RAY_QUERY`).
    HardwareRayQuery,
    /// Use portable GPU compute SAH-BVH traversal.
    ComputeBvh,
    /// Use deterministic CPU BVH reference traversal.
    CpuReference,
}

/// Hardware shader invocation reordering (SER) support reported by wgpu 31.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum RayTracingInvocationReorderMode {
    /// Implementation reports that it is not likely to reorder invocations (or unsupported).
    #[default]
    None,
    /// Hardware reorders ray-generation invocations for improved coherence.
    Reorder,
}

/// Complete ray tracing capability report for a GPU adapter, device, or CPU-only host.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct RayTracingCapabilities {
    /// Highest ray tracing tier available on this host/device.
    pub best_tier: RayTracingTier,
    /// Whether `EXPERIMENTAL_RAY_TRACING_PIPELINES` (wgpu 31 PR #10144) is available.
    pub supports_ray_tracing_pipelines: bool,
    /// Whether `EXPERIMENTAL_RAY_TRACING_PIPELINES_INDIRECT` is available.
    pub supports_ray_tracing_pipelines_indirect: bool,
    /// Whether `EXPERIMENTAL_RAY_TRACING_INVOCATION_REORDER` (hit objects + SER) is available.
    pub supports_ray_tracing_invocation_reorder: bool,
    /// Hardware invocation reordering mode reported by the adapter.
    pub invocation_reorder_mode: RayTracingInvocationReorderMode,
    /// Whether `EXPERIMENTAL_RAY_QUERY` (hardware inline ray queries + BLAS/TLAS) is available.
    pub supports_ray_query: bool,
    /// Whether `EXPERIMENTAL_RAY_HIT_VERTEX_RETURN` is available.
    pub supports_ray_hit_vertex_return: bool,
    /// Whether `ACCELERATION_STRUCTURE_BINDING_ARRAY` is available.
    pub supports_acceleration_structure_binding_array: bool,
    /// Whether `EXTENDED_ACCELERATION_STRUCTURE_VERTEX_FORMATS` is available.
    pub supports_extended_vertex_formats: bool,
    /// Whether portable GPU compute BVH ray tracing is available.
    pub supports_compute_bvh: bool,
    /// Maximum primitives allowed in one BLAS.
    pub max_blas_primitive_count: u32,
    /// Maximum geometries allowed in one BLAS.
    pub max_blas_geometry_count: u32,
    /// Maximum instances allowed in one TLAS.
    pub max_tlas_instance_count: u32,
    /// Maximum acceleration structures bindable per shader stage.
    pub max_acceleration_structures_per_shader_stage: u32,
    /// Maximum ray recursion depth reported for ray tracing pipelines (`0` when unsupported).
    pub max_ray_recursion_depth: u32,
    /// Maximum ray dispatch count reported for ray tracing pipelines (`0` when unsupported).
    pub max_ray_dispatch_count: u32,
    /// Required byte alignment for acceleration structure scratch buffers.
    pub ray_tracing_scratch_buffer_alignment: u32,
    /// Human-readable explanation when hardware ray tracing pipelines or queries are unavailable.
    pub hardware_pipeline_note: String,
    /// Backend/adapter description string for diagnostics.
    pub adapter_summary: String,
}

impl RayTracingCapabilities {
    /// Capabilities for a CPU-only environment (no WebGPU device).
    pub fn cpu_only() -> Self {
        Self {
            best_tier: RayTracingTier::CpuReference,
            supports_ray_tracing_pipelines: false,
            supports_ray_tracing_pipelines_indirect: false,
            supports_ray_tracing_invocation_reorder: false,
            invocation_reorder_mode: RayTracingInvocationReorderMode::None,
            supports_ray_query: false,
            supports_ray_hit_vertex_return: false,
            supports_acceleration_structure_binding_array: false,
            supports_extended_vertex_formats: false,
            supports_compute_bvh: false,
            max_blas_primitive_count: 0,
            max_blas_geometry_count: 0,
            max_tlas_instance_count: 0,
            max_acceleration_structures_per_shader_stage: 0,
            max_ray_recursion_depth: 0,
            max_ray_dispatch_count: 0,
            ray_tracing_scratch_buffer_alignment: 0,
            hardware_pipeline_note:
                "No WebGPU device available; running deterministic CPU SAH-BVH reference tracer."
                    .to_string(),
            adapter_summary: "CPU Reference".to_string(),
        }
    }

    /// Resolve a caller preference against these capabilities.
    pub fn resolve_tier(
        &self,
        preference: RayTracingBackendPreference,
    ) -> Result<RayTracingTier, RayTracingError> {
        match preference {
            RayTracingBackendPreference::Auto => Ok(self.best_tier),
            RayTracingBackendPreference::HardwarePipeline => {
                if self.supports_ray_tracing_pipelines {
                    Ok(RayTracingTier::HardwarePipeline)
                } else {
                    Err(RayTracingError::UnsupportedFeature(
                        self.hardware_pipeline_note.clone(),
                    ))
                }
            }
            RayTracingBackendPreference::HardwareRayQuery => {
                if self.supports_ray_query {
                    Ok(RayTracingTier::HardwareRayQuery)
                } else {
                    Err(RayTracingError::UnsupportedFeature(
                        "EXPERIMENTAL_RAY_QUERY is not enabled on this WebGPU device".to_string(),
                    ))
                }
            }
            RayTracingBackendPreference::ComputeBvh => {
                if self.supports_compute_bvh {
                    Ok(RayTracingTier::ComputeBvh)
                } else {
                    Err(RayTracingError::UnsupportedFeature(
                        "GPU compute shaders are not available on this host".to_string(),
                    ))
                }
            }
            RayTracingBackendPreference::CpuReference => Ok(RayTracingTier::CpuReference),
        }
    }

    /// Probe full ray tracing capabilities from a live [`wgpu::Adapter`].
    #[cfg(feature = "gpu")]
    pub fn from_adapter(adapter: &wgpu::Adapter) -> Self {
        let features = adapter.features();
        let limits = adapter.limits();
        let info = adapter.get_info();
        let downlevel = adapter.get_downlevel_capabilities();
        let compute_ok = downlevel
            .flags
            .contains(wgpu::DownlevelFlags::COMPUTE_SHADERS);

        let reorder_mode = match adapter.ray_tracing_invocation_reorder_mode() {
            wgpu::RayTracingInvocationReorderMode::None => RayTracingInvocationReorderMode::None,
            wgpu::RayTracingInvocationReorderMode::Reorder => {
                RayTracingInvocationReorderMode::Reorder
            }
        };

        let summary = format!("{} ({:?})", info.name, info.backend);
        Self::from_features_and_limits(features, &limits, compute_ok, reorder_mode, summary)
    }

    /// Probe enabled ray tracing capabilities from an already-created [`wgpu::Device`].
    #[cfg(feature = "gpu")]
    pub fn from_device(device: &wgpu::Device, adapter_summary: impl Into<String>) -> Self {
        let features = device.features();
        let limits = device.limits();
        Self::from_features_and_limits(
            features,
            &limits,
            true,
            RayTracingInvocationReorderMode::None,
            adapter_summary.into(),
        )
    }

    /// Probe enabled ray tracing capabilities from a live [`wgpu::Device`] while preserving
    /// adapter-only metadata such as [`wgpu::Adapter::ray_tracing_invocation_reorder_mode`].
    #[cfg(feature = "gpu")]
    pub fn from_device_and_adapter(device: &wgpu::Device, adapter: &wgpu::Adapter) -> Self {
        let features = device.features();
        let limits = device.limits();
        let info = adapter.get_info();
        let reorder_mode =
            if features.contains(wgpu::Features::EXPERIMENTAL_RAY_TRACING_INVOCATION_REORDER) {
                match adapter.ray_tracing_invocation_reorder_mode() {
                    wgpu::RayTracingInvocationReorderMode::None => {
                        RayTracingInvocationReorderMode::None
                    }
                    wgpu::RayTracingInvocationReorderMode::Reorder => {
                        RayTracingInvocationReorderMode::Reorder
                    }
                }
            } else {
                RayTracingInvocationReorderMode::None
            };
        let summary = format!("{} ({:?})", info.name, info.backend);
        Self::from_features_and_limits(features, &limits, true, reorder_mode, summary)
    }

    #[cfg(feature = "gpu")]
    fn from_features_and_limits(
        features: wgpu::Features,
        limits: &wgpu::Limits,
        supports_compute_bvh: bool,
        invocation_reorder_mode: RayTracingInvocationReorderMode,
        adapter_summary: String,
    ) -> Self {
        let supports_ray_tracing_pipelines =
            features.contains(wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES);
        let supports_ray_tracing_pipelines_indirect =
            features.contains(wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES_INDIRECT);
        let supports_ray_tracing_invocation_reorder =
            features.contains(wgpu::Features::EXPERIMENTAL_RAY_TRACING_INVOCATION_REORDER);
        let supports_ray_query = features.contains(wgpu::Features::EXPERIMENTAL_RAY_QUERY);
        let supports_ray_hit_vertex_return =
            features.contains(wgpu::Features::EXPERIMENTAL_RAY_HIT_VERTEX_RETURN);
        let supports_acceleration_structure_binding_array =
            features.contains(wgpu::Features::ACCELERATION_STRUCTURE_BINDING_ARRAY);
        let supports_extended_vertex_formats =
            features.contains(wgpu::Features::EXTENDED_ACCELERATION_STRUCTURE_VERTEX_FORMATS);

        let best_tier = if supports_ray_tracing_pipelines {
            RayTracingTier::HardwarePipeline
        } else if supports_ray_query {
            RayTracingTier::HardwareRayQuery
        } else if supports_compute_bvh {
            RayTracingTier::ComputeBvh
        } else {
            RayTracingTier::CpuReference
        };

        let hardware_pipeline_note = if supports_ray_tracing_pipelines {
            "Hardware ray tracing pipelines (EXPERIMENTAL_RAY_TRACING_PIPELINES) are active."
                .to_string()
        } else if supports_ray_query {
            "Hardware inline ray queries (EXPERIMENTAL_RAY_QUERY) are active; wgpu 31 ray tracing pipelines currently require Vulkan VK_KHR_ray_tracing_pipeline."
                .to_string()
        } else if supports_compute_bvh {
            "Hardware ray tracing extensions are unavailable on this adapter; using portable GPU Compute SAH-BVH."
                .to_string()
        } else {
            "WebGPU compute and ray tracing extensions are unavailable; using CPU SAH-BVH reference."
                .to_string()
        };

        Self {
            best_tier,
            supports_ray_tracing_pipelines,
            supports_ray_tracing_pipelines_indirect,
            supports_ray_tracing_invocation_reorder,
            invocation_reorder_mode,
            supports_ray_query,
            supports_ray_hit_vertex_return,
            supports_acceleration_structure_binding_array,
            supports_extended_vertex_formats,
            supports_compute_bvh,
            max_blas_primitive_count: limits.max_blas_primitive_count,
            max_blas_geometry_count: limits.max_blas_geometry_count,
            max_tlas_instance_count: limits.max_tlas_instance_count,
            max_acceleration_structures_per_shader_stage: limits
                .max_acceleration_structures_per_shader_stage,
            max_ray_recursion_depth: limits.max_ray_recursion_depth,
            max_ray_dispatch_count: limits.max_ray_dispatch_count,
            ray_tracing_scratch_buffer_alignment: limits.min_storage_buffer_offset_alignment,
            hardware_pipeline_note,
            adapter_summary,
        }
    }
}

/// Select the safe subset of wgpu 31 ray tracing features supported by `adapter`.
///
/// When `experimental_features.is_enabled()` is `false`, `EXPERIMENTAL_*` feature flags are
/// omitted so `adapter.request_device` succeeds without unsafe opt-in (falling back to portable
/// GPU Compute SAH-BVH). When the caller passes `wgpu::ExperimentalFeatures::enabled()`, all
/// adapter-supported hardware ray tracing pipeline and ray query features are requested.
#[cfg(feature = "gpu")]
pub fn recommended_device_features(
    adapter: &wgpu::Adapter,
    experimental_features: wgpu::ExperimentalFeatures,
) -> wgpu::Features {
    let available = adapter.features();
    let mut requested = wgpu::Features::empty();
    let stable_candidates = [
        wgpu::Features::ACCELERATION_STRUCTURE_BINDING_ARRAY,
        wgpu::Features::EXTENDED_ACCELERATION_STRUCTURE_VERTEX_FORMATS,
        wgpu::Features::PRIMITIVE_INDEX,
    ];
    for flag in stable_candidates {
        if available.contains(flag) {
            requested |= flag;
        }
    }
    if experimental_features.is_enabled() {
        let experimental_candidates = [
            wgpu::Features::EXPERIMENTAL_RAY_QUERY,
            wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES,
            wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES_INDIRECT,
            wgpu::Features::EXPERIMENTAL_RAY_TRACING_INVOCATION_REORDER,
            wgpu::Features::EXPERIMENTAL_RAY_HIT_VERTEX_RETURN,
        ];
        for flag in experimental_candidates {
            if available.contains(flag) {
                requested |= flag;
            }
        }
    }
    requested
}

/// Compute device limits that enable acceleration structures and ray tracing pipelines
/// whenever supported by `adapter` and opted into via `experimental_features`.
#[cfg(feature = "gpu")]
pub fn recommended_device_limits(
    adapter: &wgpu::Adapter,
    experimental_features: wgpu::ExperimentalFeatures,
) -> wgpu::Limits {
    let available = adapter.features();
    let adapter_limits = adapter.limits();
    let mut limits = wgpu::Limits::default().using_resolution(adapter_limits.clone());
    if experimental_features.is_enabled()
        && (available.contains(wgpu::Features::EXPERIMENTAL_RAY_QUERY)
            || available.contains(wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES))
    {
        limits = limits.using_minimum_supported_acceleration_structure_values();
        limits.max_blas_primitive_count = adapter_limits.max_blas_primitive_count;
        limits.max_blas_geometry_count = adapter_limits.max_blas_geometry_count;
        limits.max_tlas_instance_count = adapter_limits.max_tlas_instance_count;
        limits.max_acceleration_structures_per_shader_stage =
            adapter_limits.max_acceleration_structures_per_shader_stage;
        limits.max_buffers_and_acceleration_structures_per_shader_stage =
            adapter_limits.max_buffers_and_acceleration_structures_per_shader_stage;
    }
    if experimental_features.is_enabled()
        && available.contains(wgpu::Features::EXPERIMENTAL_RAY_TRACING_PIPELINES)
    {
        limits = limits.using_minimum_supported_ray_tracing_pipeline_values();
        limits.max_ray_recursion_depth = adapter_limits.max_ray_recursion_depth.max(1);
        limits.max_ray_dispatch_count = adapter_limits
            .max_ray_dispatch_count
            .max(limits.max_ray_dispatch_count);
    }
    limits
}

/// Request a [`wgpu::Device`] and [`wgpu::Queue`] with all supported ray tracing features
/// and acceleration-structure limits enabled (with optional `extra_features` and caller-owned
/// [`wgpu::ExperimentalFeatures`] opt-in token).
#[cfg(feature = "gpu")]
pub async fn request_ray_tracing_device(
    adapter: &wgpu::Adapter,
    label: Option<&str>,
    extra_features: wgpu::Features,
    experimental_features: wgpu::ExperimentalFeatures,
) -> Result<(wgpu::Device, wgpu::Queue, RayTracingCapabilities), wgpu::RequestDeviceError> {
    let features = recommended_device_features(adapter, experimental_features)
        | (extra_features & adapter.features());
    let limits = recommended_device_limits(adapter, experimental_features);
    let (device, queue) = adapter
        .request_device(&wgpu::DeviceDescriptor {
            label,
            required_features: features,
            required_limits: limits,
            memory_hints: wgpu::MemoryHints::Performance,
            trace: wgpu::Trace::Off,
            experimental_features,
            default_queue: wgpu::QueueDescriptor { label: None },
        })
        .await?;
    let caps = RayTracingCapabilities::from_device_and_adapter(&device, adapter);
    Ok((device, queue, caps))
}
