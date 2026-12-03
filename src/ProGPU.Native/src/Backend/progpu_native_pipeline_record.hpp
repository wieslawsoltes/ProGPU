#pragma once

#if !defined(PROGPU_NATIVE_DAWN_ABI)
#include <webgpu.h>
#include <wgpu.h>
#else
#define WGPU_SKIP_DECLARATIONS
#include <webgpu.h>
#endif

#include "progpu_native_pipeline_cache.hpp"

#include <cstdint>

namespace progpu::native::pipeline_record {

// A hash of every shader source of the engine, PROGPU_NATIVE_ABI_VERSION and
// the key layout: a record of another build names other pipelines.
std::uint64_t build_identity() noexcept;

// A hash of the device's limits, which tell adapters and their drivers apart.
// The pinned wgpu-native cannot name the adapter of a device.
std::uint64_t adapter_identity(WGPUDevice device) noexcept;

} // namespace progpu::native::pipeline_record
