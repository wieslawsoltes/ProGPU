#include "progpu_native_ray_tracing.h"

#include <cstring>

namespace {
constexpr const char* kUnsupportedReason =
    "Hardware ray tracing pipelines (wgpu 31 PR #10144) and ray queries are implemented in "
    "ProGPU.Rust on wgpu 31+; native C ABI providers (wgpu-native / Dawn) do not yet expose "
    "WebGPU ray tracing pipeline or acceleration structure C extensions.";
}

extern "C" {

PROGPU_NATIVE_API const char* progpu_native_ray_tracing_unsupported_reason(void) {
    return kUnsupportedReason;
}

PROGPU_NATIVE_API progpu_native_status progpu_native_query_ray_tracing_capabilities(
    progpu_native_ray_tracing_capabilities* out_capabilities) {
    if (out_capabilities == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (out_capabilities->struct_size != 0 &&
        out_capabilities->struct_size != sizeof(progpu_native_ray_tracing_capabilities)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    std::memset(out_capabilities, 0, sizeof(*out_capabilities));
    out_capabilities->struct_size =
        static_cast<uint32_t>(sizeof(progpu_native_ray_tracing_capabilities));
    out_capabilities->best_tier = PROGPU_NATIVE_RAY_TRACING_TIER_UNSUPPORTED;
    out_capabilities->unsupported_reason_utf8 = kUnsupportedReason;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

PROGPU_NATIVE_API progpu_native_status progpu_native_ray_tracing_create_pipeline(
    void* /*device_unused*/,
    void** out_pipeline) {
    if (out_pipeline != nullptr) {
        *out_pipeline = nullptr;
    }
    return PROGPU_NATIVE_STATUS_UNSUPPORTED;
}

}  // extern "C"
