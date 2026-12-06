# ProGPU Ray Tracing (`wgpu 31.0.1` + Three-Way Parity)

ProGPU upgrades its native Rust renderer (`progpu`) to **`wgpu 31.0.1`** and **`naga 31.0.1`** and
exposes full multi-tier ray tracing under `progpu::ray_tracing`, including the new safe ray tracing
pipelines landed in `gfx-rs/wgpu` v31.0.0 ([PR #10144](https://github.com/gfx-rs/wgpu/pull/10144)).

## Execution Tiers & Backend Support Matrix

| Tier | API / Shader | Backends | Notes |
|---|---|---|---|
| **Hardware RT Pipeline** (`RayTracingTier::HardwarePipeline`) | `Device::create_ray_tracing_pipeline`, `CommandEncoder::begin_ray_tracing_pass`, `RayTracingPass::trace_rays` / `trace_rays_indirect`, `RayTracingPipeline.wgsl` (`enable wgpu_ray_tracing_pipeline;`) | Vulkan (`VK_KHR_ray_tracing_pipeline`, optional `VK_EXT_ray_tracing_invocation_reorder`) | Requires `wgpu::ExperimentalFeatures::enabled()` opt-in from host |
| **Hardware Ray Query** (`RayTracingTier::HardwareRayQuery`) | Hardware BLAS/TLAS (`create_blas`, `create_tlas`, `build_acceleration_structures`) + `RayTracingQuery.wgsl` (`enable wgpu_ray_query;`) | Apple Silicon Metal, Vulkan, DirectX 12 | Requires `wgpu::ExperimentalFeatures::enabled()` opt-in from host |
| **GPU Compute SAH-BVH** (`RayTracingTier::ComputeBvh`) | Linear binned SAH-BVH + `RayTracingComputeBvh.wgsl` (`@compute @workgroup_size(8, 8)`) | All WebGPU backends (Metal, Vulkan, DX12, Browser WebGPU) | Zero `unsafe` required; portable across Desktop & Browser |
| **CPU Reference BVH** (`RayTracingTier::CpuReference`) | Pure-Rust `CpuRayTracer` over identical SAH-BVH & PBR shading | All platforms (including `--no-default-features` and WASM) | Deterministic reference & headless fallback |

## Safety & `#![forbid(unsafe_code)]`

`progpu` retains `#![forbid(unsafe_code)]`. All wgpu 31 acceleration structure and ray tracing
pipeline operations (`create_blas`, `create_tlas`, `create_ray_tracing_pipeline`,
`begin_ray_tracing_pass`, `trace_rays`, `trace_rays_indirect`) are 100% safe.

Only wgpu 31's `wgpu::ExperimentalFeatures::enabled()` opt-in token is `unsafe`, so
`progpu::ray_tracing::request_ray_tracing_device` accepts `experimental_features` from the host:

- Pass `wgpu::ExperimentalFeatures::disabled()` for 100%-safe portable `ComputeBvh`.
- Pass `unsafe { wgpu::ExperimentalFeatures::enabled() }` from a host application crate to activate
  hardware `EXPERIMENTAL_RAY_QUERY` (Metal / Vulkan / DX12) and `EXPERIMENTAL_RAY_TRACING_PIPELINES`
  (Vulkan).

## Three-Way Parity Audit (Rust / C++ / .NET C#)

- **Rust (`src/ProGPU.Rust/src/ray_tracing/`)**: Full implementation across all four tiers
  (`HardwarePipeline`, `HardwareRayQuery`, `ComputeBvh`, `CpuReference`), canonical WGSL shaders,
  unit/Naga/GPU tests (`tests/ray_tracing.rs`), and sample (`examples/ray_tracing.rs`).
- **Canonical WGSL Shaders (`src/ProGPU.Backend/Shaders/`)**: Single canonical sources shared
  verbatim across stacks (`RayTracingComputeBvh.wgsl`, `RayTracingQuery.wgsl`,
  `RayTracingPipeline.wgsl`) with `Algorithm / Time complexity / Space complexity` headers and
  Naga validation.
- **C++ (`src/ProGPU.Native/include/progpu_native_ray_tracing.h`, `src/ProGPU.Native/src/Backend/progpu_native_ray_tracing.cpp`)**:
  Synchronized tier enum and capability query API (`progpu_native_query_ray_tracing_capabilities`,
  `progpu_native_ray_tracing_create_pipeline`). Because native WebGPU C ABI providers
  (`wgpu-native` / Dawn) do not yet expose `wgpu 31` ray tracing pipelines or acceleration structure
  C headers, C++ honestly reports `PROGPU_NATIVE_RAY_TRACING_TIER_UNSUPPORTED` /
  `PROGPU_NATIVE_STATUS_UNSUPPORTED` with an explicit diagnostic reason rather than a silent stub.
- **.NET / C# (`src/ProGPU.Backend/RayTracing.cs`, `src/ProGPU.Backend/Shaders.cs`, `src/ProGPU.Tests/RayTracingSupportTests.cs`)**:
  Synchronized `RayTracingTier`, `RayTracingCapabilities`, `RayTracingSupport.QueryCapabilities()`,
  `RayTracingNotSupportedException`, and lazy canonical shader accessors (`Shaders.RayTracing*`).
