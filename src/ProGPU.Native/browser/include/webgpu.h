#pragma once
#if defined(__GNUC__) || defined(__clang__)
#pragma GCC system_header
#endif

// The browser adapter calls the WebGPU C ABI directly (either emdawnwebgpu or
// the JS-WebGPU binary bridge), so declarations must remain visible even when
// files define WGPU_SKIP_DECLARATIONS for the shared Dawn adapter path.
#if defined(PROGPU_NATIVE_BROWSER)
#undef WGPU_SKIP_DECLARATIONS
#endif
#if defined(PROGPU_NATIVE_BROWSER_BRIDGE)
#include_next <webgpu.h>
#else
#include <webgpu/webgpu.h>
#endif
