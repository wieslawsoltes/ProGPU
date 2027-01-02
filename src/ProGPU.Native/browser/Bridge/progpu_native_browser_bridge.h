#pragma once

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/*
 * WinUI / ProGPU.Browser-style binary WebGPU bridge for wasm32-unknown-emscripten.
 *
 * Implements the WebGPU C ABI (`webgpu.h`) directly in WASM without `wgpu` or
 * `emdawnwebgpu`: every resource creation and GPU pass command is recorded into
 * a flat 8-byte-aligned `PGPU` binary command packet and flushed once per queue
 * submission across the WASM -> JS boundary to `navigator.gpu`, executing
 * ProGPU's native WGSL shaders directly on the browser WebGPU device.
 */

typedef int (*progpu_browser_submit_packet_fn)(
    uint32_t target_id,
    const uint8_t* data,
    size_t length);

/* Returns the singleton synthetic WGPUInstance / WGPUDevice / WGPUQueue handles
 * managed by the browser bridge (non-zero integer handles cast to pointer types). */
uintptr_t progpu_native_browser_bridge_instance(void);
uintptr_t progpu_native_browser_bridge_device(void);
uintptr_t progpu_native_browser_bridge_queue(void);

/* Updates the cached WebGPU device limits reported by `wgpuDeviceGetLimits`. */
void progpu_native_browser_bridge_set_limits(
    uint32_t max_texture_dimension_2d,
    uint64_t max_buffer_size,
    uint64_t max_storage_buffer_binding_size,
    uint32_t max_bind_groups);

/* Sets the active target id associated with subsequent packet submissions. */
void progpu_native_browser_bridge_set_target(uint32_t target_id);

/* Installs an optional custom packet submit callback (primarily for tests);
 * when NULL, submissions call the imported JS function `progpu_browser_submit_packet`. */
void progpu_native_browser_bridge_set_submit_sink(progpu_browser_submit_packet_fn sink);

/* Acquires the current swapchain texture and default view for `target_id` in
 * the `PGPU` command stream (opcodes 26 + 12) without a synchronous JS call. */
int progpu_native_browser_bridge_begin_frame(
    uint32_t target_id,
    uint32_t width,
    uint32_t height,
    uint32_t native_format,
    uintptr_t* out_texture,
    uintptr_t* out_view);

/* Releases the swapchain view and texture handles acquired by `begin_frame` and
 * flushes any trailing release commands to JS. */
void progpu_native_browser_bridge_end_frame(
    uint32_t target_id,
    uintptr_t texture,
    uintptr_t view);

/* Flushes any queued commands in the `PGPU` packet buffer to JS immediately. */
int progpu_native_browser_bridge_flush(uint32_t target_id);

/* When non-zero, marks flushed `PGPU` packets with the async-pipeline hint flag
 * (header flags bit 0) so the JS WebGPU bridge compiles new render/compute pipelines
 * with `createRenderPipelineAsync` / `createComputePipelineAsync` off the GPU
 * command stream (with synchronous fallback on first draw). Flushes any pending
 * commands in the previous mode before switching. */
void progpu_native_browser_bridge_set_async_pipelines(int enabled);

/* Resets bridge state (e.g., after WebGPU device loss / recovery). */
void progpu_native_browser_bridge_reset(void);

/* Returns the monotonic per-thread reset generation (incremented on bridge reset). */
uint64_t progpu_native_browser_bridge_generation(void);

/* Returns non-zero if the browser JS WebGPU bridge has initialized `navigator.gpu` device. */
int progpu_native_browser_bridge_is_ready(void);

/* Returns the preferred canvas texture format as `progpu_native_texture_format` (RGBA8 or BGRA8). */
uint32_t progpu_native_browser_bridge_preferred_format(void);

/* Synchronizes browser WebGPU device limits from JS into the cached bridge limits. */
void progpu_native_browser_bridge_sync_limits(void);

/* Sets or queries whether the active browser bridge backend supports WebGPU compute
 * passes (1 for WebGPU, 0 for WebGL2 render-only fallback). */
void progpu_native_browser_bridge_set_supports_compute(int supported);
int progpu_native_browser_bridge_supports_compute(void);

/* Copies a browser-side external VideoFrame identified by `frame_id` into an
 * already-created bridge texture (`dst_texture`) via `GPUQueue.copyExternalImageToTexture`
 * (PGPU opcode 74) and flushes the packet immediately. Returns non-zero on success. */
int progpu_native_browser_bridge_copy_external_video_frame(
    uint32_t target_id,
    uintptr_t dst_texture,
    uint32_t frame_id,
    uint32_t width,
    uint32_t height,
    uint32_t flip_y);

/* Color space & option flags for PGPU opcode 75 (`ImportExternalVideoFrame`). */
enum {
    PROGPU_BROWSER_EXTERNAL_VIDEO_COLOR_SRGB = 0U,
    PROGPU_BROWSER_EXTERNAL_VIDEO_COLOR_DISPLAY_P3 = 1U,
    PROGPU_BROWSER_EXTERNAL_VIDEO_FLAG_FLIP_Y = 1U << 8U,
    PROGPU_BROWSER_EXTERNAL_VIDEO_FLAG_ALLOW_COPY_FALLBACK = 1U << 9U,
    PROGPU_BROWSER_EXTERNAL_VIDEO_FLAG_REQUIRE_ZERO_COPY = 1U << 10U
};

/* Sets or queries whether the active browser JS backend supports zero-copy
 * WebGPU `GPUDevice.importExternalTexture` (1 on WebGPU, 0 on WebGL2 fallback). */
void progpu_native_browser_bridge_set_supports_external_texture(int supported);
int progpu_native_browser_bridge_supports_external_texture(void);

/* Imports a browser-side external `VideoFrame` / `HTMLVideoElement` identified by
 * `frame_id` as a zero-copy WebGPU `GPUExternalTexture` bound to `external_texture_id`
 * (PGPU opcode 75). When running on WebGL2 or if `device.importExternalTexture` is
 * unavailable/throws, the JS bridge falls back cleanly to `copyExternalImageToTexture`.
 * Inside an active frame (`begin_frame`..`end_frame`), the command stays in the current
 * PGPU packet so the `GPUExternalTexture` remains valid through bind-group creation and
 * `queue.submit` in the same JS task; outside a frame it flushes immediately.
 * Returns non-zero on success. */
int progpu_native_browser_bridge_import_external_video_frame(
    uintptr_t device,
    uint32_t frame_id,
    uint32_t external_texture_id,
    uint32_t color_space_flags);

#ifdef __cplusplus
}
#endif
