#include "progpu_native_rhi_interop.h"
#include "progpu_native_rhi.hpp"

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <memory>
#include <new>
#include <unordered_map>
#include <vector>

struct progpu_native_vk_engine final {
    std::uint32_t target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    std::uint32_t frames_in_flight = progpu::rhi::kMaxFramesInFlight;
    std::uintptr_t vk_device = 0U;
    std::uintptr_t vk_queue = 0U;
    progpu::rhi::upload_ring_arena upload_ring;
    progpu::rhi::resource_barrier_tracker barriers;
    std::vector<progpu_rhi_custom_draw_packet> scratch_packets;
    std::unordered_map<std::uint64_t, progpu_native_vk_external_image> external_images;
    std::unordered_map<std::uint64_t, progpu_native_video_surface_desc> video_surfaces;
    std::uint64_t recorded_frames = 0U;
    std::uint64_t recorded_draw_packets = 0U;
};

struct progpu_native_mtl_engine final {
    std::uint32_t target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    std::uint32_t frames_in_flight = progpu::rhi::kMaxFramesInFlight;
    std::uintptr_t mtl_device = 0U;
    std::uintptr_t mtl_command_queue = 0U;
    progpu::rhi::upload_ring_arena upload_ring;
    std::vector<progpu_rhi_custom_draw_packet> scratch_packets;
    std::unordered_map<std::uint64_t, progpu_native_mtl_external_texture> external_textures;
    std::unordered_map<std::uint64_t, progpu_native_video_surface_desc> video_surfaces;
    std::uint64_t recorded_frames = 0U;
    std::uint64_t recorded_draw_packets = 0U;
};

struct progpu_native_custom_rhi_engine final {
    progpu_rhi_custom_vtable vtable{};
    progpu_rhi_custom_backend_info info{};
    std::uint32_t target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM;
    std::uint32_t frames_in_flight = progpu::rhi::kMaxFramesInFlight;
    progpu::rhi::upload_ring_arena upload_ring;
    std::vector<progpu_rhi_custom_draw_packet> scratch_packets;
    std::uint64_t recorded_frames = 0U;
    std::uint64_t recorded_barriers = 0U;
    std::uint64_t recorded_draw_packets = 0U;
};

extern "C" {

uint32_t progpu_native_rhi_interop_get_abi_version(void) {
    return PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION;
}

progpu_native_status progpu_native_vk_engine_create_external(
    const progpu_native_vk_external_options* options,
    progpu_native_vk_engine** engine) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *engine = nullptr;
    if (options == nullptr ||
        options->struct_size < sizeof(progpu_native_vk_external_options) ||
        options->native_abi_version != PROGPU_NATIVE_ABI_VERSION ||
        options->interop_abi_version != PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION ||
        !progpu::rhi::is_valid_rhi_texture_format(options->target_format) ||
        options->vk_device == 0U ||
        options->vk_queue == 0U ||
        options->frames_in_flight > PROGPU_RHI_MAX_FRAMES_IN_FLIGHT) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        auto eng = std::make_unique<progpu_native_vk_engine>();
        eng->target_format = options->target_format;
        eng->frames_in_flight = options->frames_in_flight == 0U
            ? static_cast<std::uint32_t>(PROGPU_RHI_MAX_FRAMES_IN_FLIGHT)
            : options->frames_in_flight;
        eng->vk_device = options->vk_device;
        eng->vk_queue = options->vk_queue;
        const std::uint64_t ring_bytes = options->upload_ring_bytes_per_frame == 0U
            ? progpu::rhi::kDefaultRingBytesPerFrame
            : options->upload_ring_bytes_per_frame;
        if (!eng->upload_ring.configure(eng->frames_in_flight, ring_bytes)) {
            return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        }
        eng->barriers.reserve(16U);
        eng->scratch_packets.reserve(64U);
        *engine = eng.release();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
}

void progpu_native_vk_engine_destroy(progpu_native_vk_engine* engine) {
    delete engine;
}

progpu_native_status progpu_native_vk_bind_external_image(
    progpu_native_vk_engine* engine,
    const progpu_native_vk_external_image* image) {
    if (engine == nullptr || image == nullptr ||
        image->struct_size < sizeof(progpu_native_vk_external_image) ||
        image->resource_id == 0U ||
        image->vk_image == 0U ||
        image->vk_image_view == 0U ||
        image->width == 0U ||
        image->height == 0U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        engine->external_images[image->resource_id] = *image;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
}

progpu_native_status progpu_native_vk_render_into_command_buffer(
    progpu_native_vk_engine* engine,
    const progpu_native_vk_command_buffer_params* params,
    const void* scene_stream,
    size_t scene_stream_size,
    progpu_native_scene_frame_metrics* metrics) {
    if (engine == nullptr || params == nullptr ||
        params->struct_size < sizeof(progpu_native_vk_command_buffer_params) ||
        params->vk_command_buffer == 0U ||
        params->vk_image_view == 0U ||
        params->viewport_width == 0U ||
        params->viewport_height == 0U ||
        !std::isfinite(params->dpi_scale) ||
        params->dpi_scale <= 0.0F) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    engine->upload_ring.begin_frame(params->frame_index);
    engine->barriers.clear();

    if (params->vk_image != 0U &&
        params->initial_layout != PROGPU_NATIVE_VK_LAYOUT_COLOR_ATTACHMENT_OPTIMAL) {
        engine->barriers.transition(
            params->vk_image,
            params->initial_layout,
            PROGPU_NATIVE_VK_LAYOUT_COLOR_ATTACHMENT_OPTIMAL);
    }
    // Emit pre-pass layout barrier before render pass; post-pass transition is separate.
    engine->barriers.clear();

    const auto staged = progpu::rhi::stage_scene_stream_for_rhi(
        scene_stream,
        scene_stream_size,
        engine->upload_ring,
        engine->scratch_packets,
        params->viewport_width,
        params->viewport_height);
    if (staged.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return staged.status;
    }

    if (params->vk_image != 0U &&
        params->final_layout != PROGPU_NATIVE_VK_LAYOUT_COLOR_ATTACHMENT_OPTIMAL) {
        engine->barriers.transition(
            params->vk_image,
            PROGPU_NATIVE_VK_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
            params->final_layout);
    }

    ++engine->recorded_frames;
    engine->recorded_draw_packets += staged.draw_packets;
    if (metrics != nullptr &&
        metrics->struct_size >= sizeof(progpu_native_scene_frame_metrics)) {
        const std::uint32_t out_size = metrics->struct_size;
        *metrics = {};
        metrics->struct_size = out_size;
        metrics->command_count = staged.command_count;
        metrics->draw_call_count = staged.draw_packets;
        metrics->submission_count = 0U; // Inline command-buffer injection: zero extra vkQueueSubmit.
        metrics->uniform_upload_bytes = staged.upload_bytes;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_vk_get_stats(
    const progpu_native_vk_engine* engine,
    progpu_native_rhi_interop_stats* stats) {
    if (engine == nullptr || stats == nullptr ||
        stats->struct_size < sizeof(progpu_native_rhi_interop_stats)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::uint32_t out_size = stats->struct_size;
    *stats = {};
    stats->struct_size = out_size;
    stats->backend_abi = PROGPU_NATIVE_BACKEND_ABI_VULKAN_2026_12;
    stats->frames_in_flight = engine->frames_in_flight;
    stats->active_ring_slot = engine->upload_ring.active_slot();
    stats->recorded_frames = engine->recorded_frames;
    stats->recorded_barriers = engine->barriers.total_emitted();
    stats->recorded_draw_packets = engine->recorded_draw_packets;
    stats->extra_queue_submissions = 0U;
    stats->bound_external_images = engine->external_images.size();
    stats->upload_ring_capacity_bytes = engine->upload_ring.total_capacity_bytes();
    stats->upload_ring_peak_bytes = engine->upload_ring.peak_used_bytes();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_mtl_engine_create_external(
    const progpu_native_mtl_external_options* options,
    progpu_native_mtl_engine** engine) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *engine = nullptr;
    if (options == nullptr ||
        options->struct_size < sizeof(progpu_native_mtl_external_options) ||
        options->native_abi_version != PROGPU_NATIVE_ABI_VERSION ||
        options->interop_abi_version != PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION ||
        !progpu::rhi::is_valid_rhi_texture_format(options->target_format) ||
        options->mtl_device == 0U ||
        options->mtl_command_queue == 0U ||
        options->frames_in_flight > PROGPU_RHI_MAX_FRAMES_IN_FLIGHT) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        auto eng = std::make_unique<progpu_native_mtl_engine>();
        eng->target_format = options->target_format;
        eng->frames_in_flight = options->frames_in_flight == 0U
            ? static_cast<std::uint32_t>(PROGPU_RHI_MAX_FRAMES_IN_FLIGHT)
            : options->frames_in_flight;
        eng->mtl_device = options->mtl_device;
        eng->mtl_command_queue = options->mtl_command_queue;
        const std::uint64_t ring_bytes = options->upload_ring_bytes_per_frame == 0U
            ? progpu::rhi::kDefaultRingBytesPerFrame
            : options->upload_ring_bytes_per_frame;
        if (!eng->upload_ring.configure(eng->frames_in_flight, ring_bytes)) {
            return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        }
        eng->scratch_packets.reserve(64U);
        *engine = eng.release();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
}

void progpu_native_mtl_engine_destroy(progpu_native_mtl_engine* engine) {
    delete engine;
}

progpu_native_status progpu_native_mtl_bind_external_texture(
    progpu_native_mtl_engine* engine,
    const progpu_native_mtl_external_texture* texture) {
    if (engine == nullptr || texture == nullptr ||
        texture->struct_size < sizeof(progpu_native_mtl_external_texture) ||
        texture->resource_id == 0U ||
        texture->mtl_texture == 0U ||
        texture->width == 0U ||
        texture->height == 0U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        engine->external_textures[texture->resource_id] = *texture;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
}

progpu_native_status progpu_native_mtl_render_into_command_buffer(
    progpu_native_mtl_engine* engine,
    const progpu_native_mtl_command_buffer_params* params,
    const void* scene_stream,
    size_t scene_stream_size,
    progpu_native_scene_frame_metrics* metrics) {
    if (engine == nullptr || params == nullptr ||
        params->struct_size < sizeof(progpu_native_mtl_command_buffer_params) ||
        params->mtl_command_buffer == 0U ||
        params->mtl_texture == 0U ||
        params->load_action > PROGPU_NATIVE_MTL_LOAD_CLEAR ||
        params->viewport_width == 0U ||
        params->viewport_height == 0U ||
        !std::isfinite(params->dpi_scale) ||
        params->dpi_scale <= 0.0F) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    engine->upload_ring.begin_frame(params->frame_index);
    const auto staged = progpu::rhi::stage_scene_stream_for_rhi(
        scene_stream,
        scene_stream_size,
        engine->upload_ring,
        engine->scratch_packets,
        params->viewport_width,
        params->viewport_height);
    if (staged.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return staged.status;
    }

    ++engine->recorded_frames;
    engine->recorded_draw_packets += staged.draw_packets;
    if (metrics != nullptr &&
        metrics->struct_size >= sizeof(progpu_native_scene_frame_metrics)) {
        const std::uint32_t out_size = metrics->struct_size;
        *metrics = {};
        metrics->struct_size = out_size;
        metrics->command_count = staged.command_count;
        metrics->draw_call_count = staged.draw_packets;
        metrics->submission_count = 0U; // Inline Metal command buffer: host calls commit.
        metrics->uniform_upload_bytes = staged.upload_bytes;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_mtl_get_stats(
    const progpu_native_mtl_engine* engine,
    progpu_native_rhi_interop_stats* stats) {
    if (engine == nullptr || stats == nullptr ||
        stats->struct_size < sizeof(progpu_native_rhi_interop_stats)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::uint32_t out_size = stats->struct_size;
    *stats = {};
    stats->struct_size = out_size;
    stats->backend_abi = PROGPU_NATIVE_BACKEND_ABI_METAL_2026_12;
    stats->frames_in_flight = engine->frames_in_flight;
    stats->active_ring_slot = engine->upload_ring.active_slot();
    stats->recorded_frames = engine->recorded_frames;
    stats->recorded_barriers = 0U;
    stats->recorded_draw_packets = engine->recorded_draw_packets;
    stats->extra_queue_submissions = 0U;
    stats->bound_external_images = engine->external_textures.size();
    stats->upload_ring_capacity_bytes = engine->upload_ring.total_capacity_bytes();
    stats->upload_ring_peak_bytes = engine->upload_ring.peak_used_bytes();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_custom_rhi_engine_create(
    const progpu_rhi_custom_vtable* vtable,
    uint32_t target_format,
    uint64_t upload_ring_bytes_per_frame,
    progpu_native_custom_rhi_engine** engine) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *engine = nullptr;
    if (vtable == nullptr ||
        vtable->struct_size < sizeof(progpu_rhi_custom_vtable) ||
        vtable->spi_version != PROGPU_RHI_CUSTOM_SPI_VERSION ||
        vtable->query_info == nullptr ||
        vtable->begin_render_pass == nullptr ||
        vtable->draw_packet == nullptr ||
        vtable->end_render_pass == nullptr ||
        !progpu::rhi::is_valid_rhi_texture_format(target_format)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    progpu_rhi_custom_backend_info info{};
    info.struct_size = sizeof(info);
    const progpu_native_status q_status = vtable->query_info(vtable->user_data, &info);
    if (q_status != PROGPU_NATIVE_STATUS_SUCCESS ||
        info.spi_version != PROGPU_RHI_CUSTOM_SPI_VERSION) {
        return q_status == PROGPU_NATIVE_STATUS_SUCCESS
            ? PROGPU_NATIVE_STATUS_UNSUPPORTED
            : q_status;
    }

    try {
        auto eng = std::make_unique<progpu_native_custom_rhi_engine>();
        eng->vtable = *vtable;
        eng->info = info;
        eng->target_format = target_format;
        eng->frames_in_flight = (info.max_frames_in_flight == 0U || info.max_frames_in_flight > PROGPU_RHI_MAX_FRAMES_IN_FLIGHT)
            ? static_cast<std::uint32_t>(PROGPU_RHI_MAX_FRAMES_IN_FLIGHT)
            : info.max_frames_in_flight;
        const std::uint64_t ring_bytes = upload_ring_bytes_per_frame == 0U
            ? progpu::rhi::kDefaultRingBytesPerFrame
            : upload_ring_bytes_per_frame;
        if (!eng->upload_ring.configure(eng->frames_in_flight, ring_bytes)) {
            return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        }
        eng->scratch_packets.reserve(64U);
        *engine = eng.release();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
}

void progpu_native_custom_rhi_engine_destroy(progpu_native_custom_rhi_engine* engine) {
    delete engine;
}

progpu_native_status progpu_native_custom_rhi_render(
    progpu_native_custom_rhi_engine* engine,
    const progpu_rhi_custom_pass_desc* pass,
    const void* scene_stream,
    size_t scene_stream_size,
    progpu_native_scene_frame_metrics* metrics) {
    if (engine == nullptr || pass == nullptr ||
        pass->struct_size < sizeof(progpu_rhi_custom_pass_desc) ||
        pass->command_buffer_handle == 0U ||
        pass->target_handle == 0U ||
        pass->width == 0U ||
        pass->height == 0U ||
        !std::isfinite(pass->dpi_scale) ||
        pass->dpi_scale <= 0.0F) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    engine->upload_ring.begin_frame(pass->frame_index);
    const auto staged = progpu::rhi::stage_scene_stream_for_rhi(
        scene_stream,
        scene_stream_size,
        engine->upload_ring,
        engine->scratch_packets,
        pass->width,
        pass->height);
    if (staged.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return staged.status;
    }

    if (engine->vtable.begin_marker != nullptr) {
        engine->vtable.begin_marker(engine->vtable.user_data, pass->command_buffer_handle, "ProGPU::CustomRHI::Frame");
    }

    if (engine->vtable.transition_barriers != nullptr) {
        progpu_rhi_custom_barrier pre_barrier{pass->target_handle, 0U, 1U, 0xFFFFFFFFU};
        const progpu_native_status b_status = engine->vtable.transition_barriers(
            engine->vtable.user_data, pass->command_buffer_handle, &pre_barrier, 1U);
        if (b_status != PROGPU_NATIVE_STATUS_SUCCESS) {
            if (engine->vtable.end_marker != nullptr) {
                engine->vtable.end_marker(engine->vtable.user_data, pass->command_buffer_handle);
            }
            return b_status;
        }
        ++engine->recorded_barriers;
    }

    progpu_native_status status = engine->vtable.begin_render_pass(engine->vtable.user_data, pass);
    if (status == PROGPU_NATIVE_STATUS_SUCCESS) {
        for (const auto& packet : engine->scratch_packets) {
            status = engine->vtable.draw_packet(engine->vtable.user_data, pass->command_buffer_handle, &packet);
            if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                break;
            }
            ++engine->recorded_draw_packets;
        }
        const progpu_native_status end_status =
            engine->vtable.end_render_pass(engine->vtable.user_data, pass->command_buffer_handle);
        if (status == PROGPU_NATIVE_STATUS_SUCCESS) {
            status = end_status;
        }
    }

    if (engine->vtable.end_marker != nullptr) {
        engine->vtable.end_marker(engine->vtable.user_data, pass->command_buffer_handle);
    }
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }

    ++engine->recorded_frames;
    if (metrics != nullptr &&
        metrics->struct_size >= sizeof(progpu_native_scene_frame_metrics)) {
        const std::uint32_t out_size = metrics->struct_size;
        *metrics = {};
        metrics->struct_size = out_size;
        metrics->command_count = staged.command_count;
        metrics->draw_call_count = staged.draw_packets;
        metrics->submission_count = 0U;
        metrics->uniform_upload_bytes = staged.upload_bytes;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_custom_rhi_trim_for_suspend(
    progpu_native_custom_rhi_engine* engine,
    uint64_t* freed_bytes) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    std::uint64_t total_freed = engine->upload_ring.trim_keep_slots();
    if (engine->vtable.trim_for_suspend != nullptr) {
        std::uint64_t partner_freed = 0U;
        const progpu_native_status status =
            engine->vtable.trim_for_suspend(engine->vtable.user_data, &partner_freed);
        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return status;
        }
        total_freed += partner_freed;
    }
    if (freed_bytes != nullptr) {
        *freed_bytes = total_freed;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_custom_rhi_get_stats(
    const progpu_native_custom_rhi_engine* engine,
    progpu_native_rhi_interop_stats* stats) {
    if (engine == nullptr || stats == nullptr ||
        stats->struct_size < sizeof(progpu_native_rhi_interop_stats)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::uint32_t out_size = stats->struct_size;
    *stats = {};
    stats->struct_size = out_size;
    stats->backend_abi = PROGPU_NATIVE_BACKEND_ABI_CUSTOM_SPI_2026_12;
    stats->frames_in_flight = engine->frames_in_flight;
    stats->active_ring_slot = engine->upload_ring.active_slot();
    stats->recorded_frames = engine->recorded_frames;
    stats->recorded_barriers = engine->recorded_barriers;
    stats->recorded_draw_packets = engine->recorded_draw_packets;
    stats->extra_queue_submissions = 0U;
    stats->bound_external_images = 0U;
    stats->upload_ring_capacity_bytes = engine->upload_ring.total_capacity_bytes();
    stats->upload_ring_peak_bytes = engine->upload_ring.peak_used_bytes();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

namespace {

bool validate_video_desc(const progpu_native_video_surface_desc* video) noexcept {
    if (video == nullptr ||
        video->struct_size < sizeof(progpu_native_video_surface_desc) ||
        video->resource_id == 0U ||
        (video->pixel_format != PROGPU_NATIVE_VIDEO_FORMAT_NV12 &&
         video->pixel_format != PROGPU_NATIVE_VIDEO_FORMAT_P010) ||
        video->color_matrix > PROGPU_NATIVE_VIDEO_MATRIX_BT2020 ||
        video->transfer_function > PROGPU_NATIVE_VIDEO_TRANSFER_HLG ||
        video->full_range > 1U ||
        video->width < 2U || video->height < 2U ||
        (video->width & 1U) != 0U || (video->height & 1U) != 0U ||
        !std::isfinite(video->max_cll_nits) || !std::isfinite(video->max_fall_nits) ||
        video->max_cll_nits < 0.0F || video->max_fall_nits < 0.0F ||
        (video->shared_handle_or_fd == 0U &&
         (video->y_plane_handle == 0U || video->uv_plane_handle == 0U))) {
        return false;
    }
    return true;
}

} // namespace

progpu_native_status progpu_native_vk_import_external_video_surface(
    progpu_native_vk_engine* engine,
    const progpu_native_video_surface_desc* video) {
    if (engine == nullptr || !validate_video_desc(video)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        engine->video_surfaces[video->resource_id] = *video;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_mtl_import_iosurface_video(
    progpu_native_mtl_engine* engine,
    const progpu_native_video_surface_desc* video) {
    if (engine == nullptr || !validate_video_desc(video)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        engine->video_surfaces[video->resource_id] = *video;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

} // extern "C"
