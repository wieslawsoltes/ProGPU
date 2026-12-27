#pragma once

#include "progpu_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/*
 * Native DirectX 12 (PC Agility SDK + Xbox Series X|S d3d12_x) engine &
 * host command-list injection ABI (Issue #1731, Epic E1.2-E1.4).
 *
 * Supports both standalone device/swapchain execution (with VRR ALLOW_TEARING
 * and Xbox PresentX frame pipeline token pacing) and zero-overhead inline
 * recording into a host game engine's ID3D12GraphicsCommandList without extra
 * ExecuteCommandLists submissions or cross-device texture copies.
 */

enum {
    PROGPU_NATIVE_DX12_ADAPTER_ABI_VERSION = 1U,
    PROGPU_NATIVE_DX12_MAX_FRAMES_IN_FLIGHT = 3U,
    PROGPU_NATIVE_DX12_DEFAULT_UPLOAD_RING_BYTES = 4U * 1024U * 1024U
};

typedef enum progpu_native_dx12_feature_flag {
    PROGPU_NATIVE_DX12_FEATURE_AGILITY_SDK = 1U << 0U,
    PROGPU_NATIVE_DX12_FEATURE_ENHANCED_BARRIERS = 1U << 1U,
    PROGPU_NATIVE_DX12_FEATURE_ALLOW_TEARING_VRR = 1U << 2U,
    PROGPU_NATIVE_DX12_FEATURE_XBOX_GDKX_PRESENTX = 1U << 3U,
    PROGPU_NATIVE_DX12_FEATURE_UNIFIED_MEMORY = 1U << 4U,
    PROGPU_NATIVE_DX12_FEATURE_EXTERNAL_DESCRIPTOR_HEAP = 1U << 5U
} progpu_native_dx12_feature_flag;

typedef enum progpu_native_dx12_resource_state {
    PROGPU_NATIVE_DX12_STATE_COMMON = 0U,
    PROGPU_NATIVE_DX12_STATE_RENDER_TARGET = 1U,
    PROGPU_NATIVE_DX12_STATE_PIXEL_SHADER_RESOURCE = 2U,
    PROGPU_NATIVE_DX12_STATE_COPY_SOURCE = 3U,
    PROGPU_NATIVE_DX12_STATE_COPY_DEST = 4U,
    PROGPU_NATIVE_DX12_STATE_PRESENT = 5U,
    PROGPU_NATIVE_DX12_STATE_DEPTH_READ = 6U,
    PROGPU_NATIVE_DX12_STATE_DEPTH_WRITE = 7U
} progpu_native_dx12_resource_state;

typedef struct progpu_native_dx12_engine progpu_native_dx12_engine;

typedef struct progpu_native_dx12_swapchain_options {
    uint32_t struct_size;
    uint32_t width;
    uint32_t height;
    uint32_t buffer_count;
    uint32_t target_format;
    uint32_t allow_tearing;
    uint32_t refresh_rate_hz;
    uint32_t enable_presentx;
    uint64_t frame_pipeline_token;
    uintptr_t hwnd_or_swapchain;
} progpu_native_dx12_swapchain_options;

typedef struct progpu_native_dx12_engine_options {
    uint32_t struct_size;
    uint32_t native_abi_version;
    uint32_t adapter_abi_version;
    uint32_t target_format;
    uint32_t feature_flags;
    uint32_t frames_in_flight;
    uintptr_t d3d12_device;
    uintptr_t d3d12_command_queue;
    uintptr_t descriptor_heap;
    uint32_t descriptor_heap_offset;
    uint32_t descriptor_heap_count;
    uint64_t upload_ring_bytes_per_frame;
    uint64_t flags;
} progpu_native_dx12_engine_options;

typedef struct progpu_native_dx12_command_list_params {
    uint32_t struct_size;
    uint32_t flags;
    uintptr_t command_list;
    uint64_t rtv_cpu_descriptor;
    uint64_t dsv_cpu_descriptor;
    uintptr_t target_resource;
    uint32_t initial_resource_state;
    uint32_t final_resource_state;
    uint32_t viewport_width;
    uint32_t viewport_height;
    float dpi_scale;
    uint32_t preserve_target;
    uint64_t frame_index;
    float clear_color[4];
} progpu_native_dx12_command_list_params;

typedef struct progpu_native_dx12_external_resource {
    uint32_t struct_size;
    uint32_t role;
    uint64_t resource_id;
    uint64_t generation;
    uintptr_t d3d12_resource;
    uint64_t srv_cpu_descriptor;
    uint32_t width;
    uint32_t height;
    uint32_t dxgi_format;
    uint32_t current_state;
} progpu_native_dx12_external_resource;

typedef struct progpu_native_dx12_rhi_diagnostics {
    uint32_t struct_size;
    uint32_t is_external_device;
    uint32_t is_xbox_gdkx;
    uint32_t enhanced_barriers_active;
    uint32_t frames_in_flight;
    uint32_t active_ring_slot;
    uint64_t execute_command_lists_count;
    uint64_t recorded_barrier_count;
    uint64_t recorded_draw_packets;
    uint64_t upload_ring_capacity_bytes;
    uint64_t upload_ring_used_bytes;
    uint64_t descriptor_watermark;
    uint64_t bound_external_resources;
    uint64_t presentx_tokens_submitted;
} progpu_native_dx12_rhi_diagnostics;

PROGPU_NATIVE_API uint32_t progpu_native_dx12_get_adapter_abi_version(void);
PROGPU_NATIVE_API uint8_t progpu_native_dx12_is_xbox_gdkx_build(void);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_engine_create(
    const progpu_native_dx12_engine_options* options,
    const progpu_native_dx12_swapchain_options* swapchain,
    progpu_native_dx12_engine** engine);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_engine_create_external(
    const progpu_native_dx12_engine_options* options,
    progpu_native_dx12_engine** engine);

PROGPU_NATIVE_API void progpu_native_dx12_engine_destroy(
    progpu_native_dx12_engine* engine);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_bind_external_resource(
    progpu_native_dx12_engine* engine,
    const progpu_native_dx12_external_resource* resource);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_unbind_external_resource(
    progpu_native_dx12_engine* engine,
    uint64_t resource_id);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_render_into_command_list(
    progpu_native_dx12_engine* engine,
    const progpu_native_dx12_command_list_params* params,
    const void* scene_stream,
    size_t scene_stream_size,
    progpu_native_scene_frame_metrics* metrics);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_set_swapchain_options(
    progpu_native_dx12_engine* engine,
    const progpu_native_dx12_swapchain_options* swapchain);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_trim_for_suspend(
    progpu_native_dx12_engine* engine,
    uint64_t* freed_bytes);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_set_profiler_hooks(
    progpu_native_dx12_engine* engine,
    const progpu_native_profiler_hooks* hooks);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_get_rhi_diagnostics(
    const progpu_native_dx12_engine* engine,
    progpu_native_dx12_rhi_diagnostics* diagnostics);

#ifdef __cplusplus
}
#endif
