#pragma once

#include "progpu_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/*
 * Cross-platform External Command-Buffer Interop (Vulkan & Metal, E1.5) and
 * NDA-free Closed-Console Partner Custom RHI Service Provider Interface
 * (PlayStation 5 AGC / Nintendo Switch NVN, E9.3).
 */

enum {
    PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION = 1U,
    PROGPU_RHI_CUSTOM_SPI_VERSION = 1U,
    PROGPU_RHI_MAX_FRAMES_IN_FLIGHT = 3U
};

typedef enum progpu_native_vk_image_layout {
    PROGPU_NATIVE_VK_LAYOUT_UNDEFINED = 0U,
    PROGPU_NATIVE_VK_LAYOUT_GENERAL = 1U,
    PROGPU_NATIVE_VK_LAYOUT_COLOR_ATTACHMENT_OPTIMAL = 2U,
    PROGPU_NATIVE_VK_LAYOUT_SHADER_READ_ONLY_OPTIMAL = 3U,
    PROGPU_NATIVE_VK_LAYOUT_TRANSFER_SRC_OPTIMAL = 4U,
    PROGPU_NATIVE_VK_LAYOUT_TRANSFER_DST_OPTIMAL = 5U,
    PROGPU_NATIVE_VK_LAYOUT_PRESENT_SRC_KHR = 6U
} progpu_native_vk_image_layout;

typedef enum progpu_native_mtl_load_action {
    PROGPU_NATIVE_MTL_LOAD_DONT_CARE = 0U,
    PROGPU_NATIVE_MTL_LOAD_LOAD = 1U,
    PROGPU_NATIVE_MTL_LOAD_CLEAR = 2U
} progpu_native_mtl_load_action;

typedef struct progpu_native_vk_engine progpu_native_vk_engine;
typedef struct progpu_native_mtl_engine progpu_native_mtl_engine;
typedef struct progpu_native_custom_rhi_engine progpu_native_custom_rhi_engine;

typedef struct progpu_native_vk_external_options {
    uint32_t struct_size;
    uint32_t native_abi_version;
    uint32_t interop_abi_version;
    uint32_t target_format;
    uint32_t queue_family_index;
    uint32_t frames_in_flight;
    uintptr_t vk_instance;
    uintptr_t vk_physical_device;
    uintptr_t vk_device;
    uintptr_t vk_queue;
    uint64_t upload_ring_bytes_per_frame;
    uint64_t flags;
} progpu_native_vk_external_options;

typedef struct progpu_native_vk_command_buffer_params {
    uint32_t struct_size;
    uint32_t flags;
    uintptr_t vk_command_buffer;
    uintptr_t vk_image;
    uintptr_t vk_image_view;
    uint32_t initial_layout;
    uint32_t final_layout;
    uint32_t viewport_width;
    uint32_t viewport_height;
    float dpi_scale;
    uint32_t preserve_target;
    uint64_t frame_index;
    float clear_color[4];
} progpu_native_vk_command_buffer_params;

typedef struct progpu_native_vk_external_image {
    uint32_t struct_size;
    uint32_t role;
    uint64_t resource_id;
    uint64_t generation;
    uintptr_t vk_image;
    uintptr_t vk_image_view;
    uint32_t vk_format;
    uint32_t current_layout;
    uint32_t width;
    uint32_t height;
} progpu_native_vk_external_image;

typedef struct progpu_native_mtl_external_options {
    uint32_t struct_size;
    uint32_t native_abi_version;
    uint32_t interop_abi_version;
    uint32_t target_format;
    uint32_t frames_in_flight;
    uint32_t reserved;
    uintptr_t mtl_device;
    uintptr_t mtl_command_queue;
    uint64_t upload_ring_bytes_per_frame;
    uint64_t flags;
} progpu_native_mtl_external_options;

typedef struct progpu_native_mtl_command_buffer_params {
    uint32_t struct_size;
    uint32_t flags;
    uintptr_t mtl_command_buffer;
    uintptr_t mtl_texture;
    uintptr_t mtl_depth_texture;
    uint32_t load_action;
    uint32_t viewport_width;
    uint32_t viewport_height;
    float dpi_scale;
    uint64_t frame_index;
    float clear_color[4];
} progpu_native_mtl_command_buffer_params;

typedef struct progpu_native_mtl_external_texture {
    uint32_t struct_size;
    uint32_t role;
    uint64_t resource_id;
    uint64_t generation;
    uintptr_t mtl_texture;
    uint32_t mtl_pixel_format;
    uint32_t width;
    uint32_t height;
} progpu_native_mtl_external_texture;

typedef struct progpu_native_rhi_interop_stats {
    uint32_t struct_size;
    uint32_t backend_abi;
    uint32_t frames_in_flight;
    uint32_t active_ring_slot;
    uint64_t recorded_frames;
    uint64_t recorded_barriers;
    uint64_t recorded_draw_packets;
    uint64_t extra_queue_submissions;
    uint64_t bound_external_images;
    uint64_t upload_ring_capacity_bytes;
    uint64_t upload_ring_peak_bytes;
} progpu_native_rhi_interop_stats;

/*
 * NDA-free Closed-Console Partner Custom RHI SPI (E9.3):
 * Allows licensed console studios (PlayStation 5 AGC, Nintendo Switch / Switch 2 NVN)
 * to plug a native RHI backend into ProGPU without modifying core OSS crates.
 */
typedef struct progpu_rhi_custom_backend_info {
    uint32_t struct_size;
    uint32_t spi_version;
    uint32_t supports_hdr10;
    uint32_t supports_scrgb;
    uint32_t supports_inline_command_buffer;
    uint32_t max_frames_in_flight;
    char backend_name[64];
} progpu_rhi_custom_backend_info;

typedef struct progpu_rhi_custom_barrier {
    uintptr_t resource_handle;
    uint32_t before_state;
    uint32_t after_state;
    uint32_t subresource;
} progpu_rhi_custom_barrier;

typedef struct progpu_rhi_custom_pass_desc {
    uint32_t struct_size;
    uint32_t width;
    uint32_t height;
    uint32_t target_format;
    uint32_t preserve_target;
    float dpi_scale;
    float clear_color[4];
    uintptr_t command_buffer_handle;
    uintptr_t target_handle;
    uint64_t frame_index;
} progpu_rhi_custom_pass_desc;

typedef struct progpu_rhi_custom_draw_packet {
    uint32_t struct_size;
    uint32_t pipeline_family;
    uint32_t vertex_count;
    uint32_t instance_count;
    uint64_t upload_ring_offset;
    uint64_t upload_byte_size;
    float clip_rect[4];
} progpu_rhi_custom_draw_packet;

typedef struct progpu_rhi_custom_vtable {
    uint32_t struct_size;
    uint32_t spi_version;
    void* user_data;
    progpu_native_status (*query_info)(
        void* user_data,
        progpu_rhi_custom_backend_info* info);
    progpu_native_status (*transition_barriers)(
        void* user_data,
        uintptr_t command_buffer,
        const progpu_rhi_custom_barrier* barriers,
        size_t barrier_count);
    progpu_native_status (*begin_render_pass)(
        void* user_data,
        const progpu_rhi_custom_pass_desc* pass);
    progpu_native_status (*draw_packet)(
        void* user_data,
        uintptr_t command_buffer,
        const progpu_rhi_custom_draw_packet* packet);
    progpu_native_status (*end_render_pass)(
        void* user_data,
        uintptr_t command_buffer);
    void (*begin_marker)(void* user_data, uintptr_t command_buffer, const char* label);
    void (*end_marker)(void* user_data, uintptr_t command_buffer);
    progpu_native_status (*trim_for_suspend)(void* user_data, uint64_t* freed_bytes);
} progpu_rhi_custom_vtable;

PROGPU_NATIVE_API uint32_t progpu_native_rhi_interop_get_abi_version(void);

/* Vulkan external command-buffer injection (E1.5) */
PROGPU_NATIVE_API progpu_native_status progpu_native_vk_engine_create_external(
    const progpu_native_vk_external_options* options,
    progpu_native_vk_engine** engine);
PROGPU_NATIVE_API void progpu_native_vk_engine_destroy(
    progpu_native_vk_engine* engine);
PROGPU_NATIVE_API progpu_native_status progpu_native_vk_bind_external_image(
    progpu_native_vk_engine* engine,
    const progpu_native_vk_external_image* image);
PROGPU_NATIVE_API progpu_native_status progpu_native_vk_render_into_command_buffer(
    progpu_native_vk_engine* engine,
    const progpu_native_vk_command_buffer_params* params,
    const void* scene_stream,
    size_t scene_stream_size,
    progpu_native_scene_frame_metrics* metrics);
PROGPU_NATIVE_API progpu_native_status progpu_native_vk_get_stats(
    const progpu_native_vk_engine* engine,
    progpu_native_rhi_interop_stats* stats);

/* Metal external command-buffer injection (E1.5) */
PROGPU_NATIVE_API progpu_native_status progpu_native_mtl_engine_create_external(
    const progpu_native_mtl_external_options* options,
    progpu_native_mtl_engine** engine);
PROGPU_NATIVE_API void progpu_native_mtl_engine_destroy(
    progpu_native_mtl_engine* engine);
PROGPU_NATIVE_API progpu_native_status progpu_native_mtl_bind_external_texture(
    progpu_native_mtl_engine* engine,
    const progpu_native_mtl_external_texture* texture);
PROGPU_NATIVE_API progpu_native_status progpu_native_mtl_render_into_command_buffer(
    progpu_native_mtl_engine* engine,
    const progpu_native_mtl_command_buffer_params* params,
    const void* scene_stream,
    size_t scene_stream_size,
    progpu_native_scene_frame_metrics* metrics);
PROGPU_NATIVE_API progpu_native_status progpu_native_mtl_get_stats(
    const progpu_native_mtl_engine* engine,
    progpu_native_rhi_interop_stats* stats);

/* Closed-console Partner Custom RHI SPI (E9.3) */
PROGPU_NATIVE_API progpu_native_status progpu_native_custom_rhi_engine_create(
    const progpu_rhi_custom_vtable* vtable,
    uint32_t target_format,
    uint64_t upload_ring_bytes_per_frame,
    progpu_native_custom_rhi_engine** engine);
PROGPU_NATIVE_API void progpu_native_custom_rhi_engine_destroy(
    progpu_native_custom_rhi_engine* engine);
PROGPU_NATIVE_API progpu_native_status progpu_native_custom_rhi_render(
    progpu_native_custom_rhi_engine* engine,
    const progpu_rhi_custom_pass_desc* pass,
    const void* scene_stream,
    size_t scene_stream_size,
    progpu_native_scene_frame_metrics* metrics);
PROGPU_NATIVE_API progpu_native_status progpu_native_custom_rhi_trim_for_suspend(
    progpu_native_custom_rhi_engine* engine,
    uint64_t* freed_bytes);
PROGPU_NATIVE_API progpu_native_status progpu_native_custom_rhi_get_stats(
    const progpu_native_custom_rhi_engine* engine,
    progpu_native_rhi_interop_stats* stats);

/* Dual-plane zero-copy NV12/P010 video import for Vulkan & Metal (E6.3) */
PROGPU_NATIVE_API progpu_native_status progpu_native_vk_import_external_video_surface(
    progpu_native_vk_engine* engine,
    const progpu_native_video_surface_desc* video);
PROGPU_NATIVE_API progpu_native_status progpu_native_mtl_import_iosurface_video(
    progpu_native_mtl_engine* engine,
    const progpu_native_video_surface_desc* video);

#ifdef __cplusplus
}
#endif
