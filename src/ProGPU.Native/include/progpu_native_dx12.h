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

/*
 * Static DXIL Cooked Shader Pack (SCPK), Deterministic Closed PSO Matrix,
 * Microsoft Advanced Shader Delivery (ASD SODB/PSDB) Export, and
 * ID3D12PipelineLibrary1 Disk Cache Serialization (Epic E2.1-E2.3).
 */
enum {
    PROGPU_NATIVE_COOKED_PACK_MAGIC = 0x4B504353U, /* 'SCPK' */
    PROGPU_NATIVE_ASD_SODB_MAGIC = 0x42444F53U,    /* 'SODB' */
    PROGPU_NATIVE_DX12_PIPELINE_LIB_MAGIC = 0x424C5044U, /* 'DPLB' */
    PROGPU_NATIVE_ASD_SCHEMA_VERSION = 1U,
    PROGPU_NATIVE_DX12_SHADER_MODEL_MAJOR = 6U,
    PROGPU_NATIVE_DX12_SHADER_MODEL_MINOR = 6U,
    PROGPU_NATIVE_CLOSED_PSO_FAMILY_COUNT = 32U
};

typedef enum progpu_native_cooked_shader_format {
    PROGPU_NATIVE_COOKED_FORMAT_DXIL_SM66 = 1U,
    PROGPU_NATIVE_COOKED_FORMAT_SPIRV = 2U,
    PROGPU_NATIVE_COOKED_FORMAT_METALLIB = 3U,
    PROGPU_NATIVE_COOKED_FORMAT_HLSL_SM66 = 4U
} progpu_native_cooked_shader_format;

typedef enum progpu_native_aco_optimization_flag {
    PROGPU_NATIVE_ACO_FP16_MATH = 1U << 0U,
    PROGPU_NATIVE_ACO_SCALARIZED_UNIFORMS = 1U << 1U,
    PROGPU_NATIVE_ACO_STATIC_ROOT_SIGNATURE = 1U << 2U,
    PROGPU_NATIVE_ACO_BRANCHLESS_SDF = 1U << 3U
} progpu_native_aco_optimization_flag;

typedef struct progpu_native_sodb_entry {
    uint32_t struct_size;
    uint16_t family;
    uint16_t blend_flags;
    uint32_t variant;
    uint32_t color_format;
    uint32_t recipe;
    uint32_t aco_flags;
    uint32_t aco_vgpr_estimate;
    uint32_t root_constant_dwords;
    uint64_t root_signature_hash;
    uint64_t vs_dxil_hash;
    uint64_t ps_dxil_hash;
    uint64_t cs_dxil_hash;
} progpu_native_sodb_entry;

typedef struct progpu_native_sodb_summary {
    uint32_t struct_size;
    uint32_t schema_version;
    uint32_t entry_count;
    uint32_t closed_set_complete;
    uint64_t total_bytes;
    uint64_t build_identity;
    uint64_t sodb_hash;
} progpu_native_sodb_summary;

typedef struct progpu_native_asd_stats {
    uint32_t struct_size;
    uint32_t cooked_pack_loaded;
    uint32_t pipeline_library_loaded;
    uint32_t zero_runtime_wgsl_translation;
    uint64_t cooked_shader_count;
    uint64_t cached_pso_count;
    uint64_t cold_pso_stalls;
} progpu_native_asd_stats;

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_load_cooked_shader_pack(
    progpu_native_dx12_engine* engine,
    const void* pack_bytes,
    size_t pack_size,
    uint32_t* loaded_shader_count);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_enumerate_closed_pso_set(
    const progpu_native_dx12_engine* engine,
    uint32_t target_format,
    progpu_native_sodb_entry* entries,
    size_t entry_capacity,
    size_t* total_count);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_export_sodb(
    const progpu_native_dx12_engine* engine,
    uint32_t target_format,
    void* buffer,
    size_t capacity,
    size_t* written,
    progpu_native_sodb_summary* summary);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_export_pipeline_library(
    const progpu_native_dx12_engine* engine,
    void* buffer,
    size_t capacity,
    size_t* written);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_import_pipeline_library(
    progpu_native_dx12_engine* engine,
    const void* bytes,
    size_t byte_size,
    uint32_t* imported_pso_count);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_get_asd_stats(
    const progpu_native_dx12_engine* engine,
    progpu_native_asd_stats* stats);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_set_hdr_options(
    progpu_native_dx12_engine* engine,
    const progpu_native_hdr_options* options);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_set_upscale_options(
    progpu_native_dx12_engine* engine,
    const progpu_native_upscale_options* options);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_set_color_vision_options(
    progpu_native_dx12_engine* engine,
    const progpu_native_color_vision_options* options);

PROGPU_NATIVE_API uint8_t progpu_native_dx12_should_skip_hudless_frame(
    const progpu_native_dx12_engine* engine,
    uint64_t hud_layer_generation);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_import_shared_video_surface(
    progpu_native_dx12_engine* engine,
    const progpu_native_video_surface_desc* video);

PROGPU_NATIVE_API progpu_native_status progpu_native_dx12_unbind_video_surface(
    progpu_native_dx12_engine* engine,
    uint64_t resource_id);

#ifdef __cplusplus
}
#endif
