#pragma once

#include <stddef.h>
#include <stdint.h>

#include "progpu_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Synchronized execution tiers shared across ProGPU Rust, C++, and C#. */
typedef enum progpu_native_ray_tracing_tier {
    PROGPU_NATIVE_RAY_TRACING_TIER_UNSUPPORTED = 0,
    PROGPU_NATIVE_RAY_TRACING_TIER_CPU_REFERENCE = 1,
    PROGPU_NATIVE_RAY_TRACING_TIER_COMPUTE_BVH = 2,
    PROGPU_NATIVE_RAY_TRACING_TIER_HARDWARE_RAY_QUERY = 3,
    PROGPU_NATIVE_RAY_TRACING_TIER_HARDWARE_PIPELINE = 4
} progpu_native_ray_tracing_tier;

/* Capability report returned by progpu_native_query_ray_tracing_capabilities.
 * Native C ABI providers (wgpu-native / Dawn) do not yet expose WebGPU ray
 * tracing pipelines or ray queries (wgpu 31 PR #10144). Callers receive an
 * explicit unsupported status and diagnostic message rather than a silent stub. */
typedef struct progpu_native_ray_tracing_capabilities {
    uint32_t struct_size;
    progpu_native_ray_tracing_tier best_tier;
    uint32_t supports_ray_tracing_pipelines;
    uint32_t supports_ray_tracing_pipelines_indirect;
    uint32_t supports_ray_tracing_invocation_reorder;
    uint32_t supports_ray_query;
    uint32_t supports_compute_bvh;
    uint32_t max_blas_primitive_count;
    uint32_t max_blas_geometry_count;
    uint32_t max_tlas_instance_count;
    const char* unsupported_reason_utf8;
} progpu_native_ray_tracing_capabilities;

/* Returns a static UTF-8 explanation of why hardware ray tracing pipelines and
 * ray queries are unavailable through the C ABI native provider. */
PROGPU_NATIVE_API const char* progpu_native_ray_tracing_unsupported_reason(void);

/* Populates out_capabilities with the honest native C ABI capability report.
 * Returns PROGPU_NATIVE_STATUS_INVALID_ARGUMENT when out_capabilities is null
 * or struct_size is invalid. */
PROGPU_NATIVE_API progpu_native_status progpu_native_query_ray_tracing_capabilities(
    progpu_native_ray_tracing_capabilities* out_capabilities);

/* Explicit entry point for creating a hardware ray tracing pipeline over the
 * native C ABI. Always returns PROGPU_NATIVE_STATUS_UNSUPPORTED while C ABI
 * providers lack wgpu 31 ray tracing extensions. */
PROGPU_NATIVE_API progpu_native_status progpu_native_ray_tracing_create_pipeline(
    void* device_unused,
    void** out_pipeline);

#ifdef __cplusplus
}
#endif
