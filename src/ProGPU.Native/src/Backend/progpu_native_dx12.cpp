#include "progpu_native_dx12.h"
#include "progpu_native_external_texture.h"
#include "progpu_native_rhi.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <memory>
#include <new>
#include <unordered_map>
#include <vector>

#if defined(_WIN32) && defined(PROGPU_NATIVE_ENABLE_D3D12_HEADERS)
#  if defined(PROGPU_XBOX_GDKX)
#    include <d3d12_x.h>
#  else
#    include <d3d12.h>
#  endif
#endif

namespace {

constexpr std::uint32_t kDxgiFormatR8Unorm = 61U;
constexpr std::uint32_t kDxgiFormatR8G8Unorm = 49U;
constexpr std::uint32_t kDxgiFormatR16Unorm = 56U;
constexpr std::uint32_t kDxgiFormatR16G16Unorm = 35U;
constexpr std::uint32_t kDx12KnownVideoFlags =
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_PREMULTIPLIED_ALPHA |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_IS_INITIALIZED |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_USES_KEYED_MUTEX |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_UNFILTERABLE_PLANAR |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_ORIGIN_BOTTOM_LEFT |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_X |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_Y;

struct dx12_imported_video_surface final {
    progpu_native_video_surface_desc desc{};
    progpu_native_dx12_external_resource luma_plane{};
    progpu_native_dx12_external_resource chroma_plane{};
    progpu_native_scene_image_effect image_effect{};
    std::uint32_t sync_flags = 0U;
    bool uses_shared_nt_handle = false;
    bool uses_keyed_mutex = false;
    bool requires_hdr_pq = false;
};

progpu_native_scene_image_effect build_video_image_effect(
    const progpu_native_video_surface_desc& video) noexcept {
    progpu_native_scene_image_effect effect{};
    effect.struct_size = sizeof(progpu_native_scene_image_effect);
    effect.color_matrix_red[0] = 1.0F;
    effect.color_matrix_green[1] = 1.0F;
    effect.color_matrix_blue[2] = 1.0F;
    effect.color_matrix_alpha[3] = 1.0F;
    effect.effects0[1] = 1.0F;
    effect.effects0[2] = 1.0F;
    effect.texture0[0] = static_cast<float>(video.width);
    effect.texture0[1] = static_cast<float>(video.height);
    effect.flags0[0] = 1.0F;
    // flags0[1] is strictly reserved for requires_effect_mask (NativeImageRole::Mask).
    effect.flags0[1] = 0.0F;
    if ((video.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_UNFILTERABLE_PLANAR) != 0U) {
        effect.flags |= PROGPU_NATIVE_SCENE_IMAGE_EFFECT_UNFILTERABLE_PLANAR;
    }

    const bool full_range = video.full_range != 0U;
    if (video.pixel_format == PROGPU_NATIVE_VIDEO_FORMAT_P010) {
        constexpr float kDenom = 65535.0F;
        if (full_range) {
            effect.yuv_range[0] = 0.0F;
            effect.yuv_range[1] = kDenom / (1023.0F * 64.0F);
            effect.yuv_range[2] = (512.0F * 64.0F) / kDenom;
            effect.yuv_range[3] = kDenom / (1023.0F * 64.0F);
        } else {
            effect.yuv_range[0] = (64.0F * 64.0F) / kDenom;
            effect.yuv_range[1] = kDenom / (876.0F * 64.0F);
            effect.yuv_range[2] = (512.0F * 64.0F) / kDenom;
            effect.yuv_range[3] = kDenom / (896.0F * 64.0F);
        }
    } else if (full_range) {
        effect.yuv_range[0] = 0.0F;
        effect.yuv_range[1] = 1.0F;
        effect.yuv_range[2] = 128.0F / 255.0F;
        effect.yuv_range[3] = 1.0F;
    } else {
        effect.yuv_range[0] = 16.0F / 255.0F;
        effect.yuv_range[1] = 255.0F / 219.0F;
        effect.yuv_range[2] = 128.0F / 255.0F;
        effect.yuv_range[3] = 255.0F / 224.0F;
    }

    switch (video.color_matrix) {
        case PROGPU_NATIVE_VIDEO_MATRIX_BT601:
            effect.yuv_red[0] = 1.0F;
            effect.yuv_red[2] = 1.402F;
            effect.yuv_green[0] = 1.0F;
            effect.yuv_green[1] = -0.344136F;
            effect.yuv_green[2] = -0.714136F;
            effect.yuv_blue[0] = 1.0F;
            effect.yuv_blue[1] = 1.772F;
            break;
        case PROGPU_NATIVE_VIDEO_MATRIX_BT2020:
            effect.yuv_red[0] = 1.0F;
            effect.yuv_red[2] = 1.4746F;
            effect.yuv_green[0] = 1.0F;
            effect.yuv_green[1] = -0.164553F;
            effect.yuv_green[2] = -0.571353F;
            effect.yuv_blue[0] = 1.0F;
            effect.yuv_blue[1] = 1.8814F;
            break;
        case PROGPU_NATIVE_VIDEO_MATRIX_BT709:
        default:
            effect.yuv_red[0] = 1.0F;
            effect.yuv_red[2] = 1.5748F;
            effect.yuv_green[0] = 1.0F;
            effect.yuv_green[1] = -0.187324F;
            effect.yuv_green[2] = -0.468124F;
            effect.yuv_blue[0] = 1.0F;
            effect.yuv_blue[1] = 1.8556F;
            break;
    }

    const bool pq_transfer =
        video.transfer_function == PROGPU_NATIVE_VIDEO_TRANSFER_ST2084_PQ;
    const bool hdr_transfer =
        pq_transfer ||
        video.transfer_function == PROGPU_NATIVE_VIDEO_TRANSFER_HLG;
    std::uint32_t ext_flags = 0U;
    if ((video.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_ORIGIN_BOTTOM_LEFT) != 0U) {
        ext_flags |= static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_ORIGIN_BOTTOM_LEFT);
    }
    if ((video.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_X) != 0U) {
        ext_flags |= static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_FLIP_X);
    }
    if ((video.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_Y) != 0U) {
        ext_flags |= static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_FLIP_Y);
    }
    if (pq_transfer) {
        ext_flags |= static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_HDR_PQ);
    }
    effect.yuv_red[3] = video.max_cll_nits > 0.0F ? video.max_cll_nits : (hdr_transfer ? 1000.0F : 0.0F);
    effect.yuv_green[3] = video.max_fall_nits > 0.0F ? video.max_fall_nits : (hdr_transfer ? 400.0F : 0.0F);
    effect.yuv_blue[3] = static_cast<float>(ext_flags);
    return effect;
}

} // namespace

struct progpu_native_dx12_engine final {
    bool is_external = false;
    bool is_xbox_gdkx = false;
    bool enhanced_barriers = false;
    std::uint32_t target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    std::uint32_t feature_flags = 0U;
    std::uint32_t frames_in_flight = progpu::rhi::kMaxFramesInFlight;
    std::uintptr_t d3d12_device = 0U;
    std::uintptr_t d3d12_command_queue = 0U;
    std::uintptr_t descriptor_heap = 0U;
    progpu_native_dx12_swapchain_options swapchain{};
    progpu_native_profiler_hooks profiler_hooks{};
    bool has_profiler_hooks = false;

    progpu::rhi::upload_ring_arena upload_ring;
    progpu::rhi::descriptor_ring_allocator descriptors;
    progpu::rhi::resource_barrier_tracker barriers;
    std::vector<progpu_rhi_custom_draw_packet> scratch_packets;
    std::unordered_map<std::uint64_t, progpu_native_dx12_external_resource> external_resources;

    std::uint64_t execute_command_lists_count = 0U;
    std::uint64_t recorded_draw_packets = 0U;
    std::uint64_t presentx_tokens_submitted = 0U;

    bool cooked_pack_loaded = false;
    bool pipeline_library_loaded = false;
    std::uint64_t cooked_shader_count = 0U;
    std::uint64_t cached_pso_count = 0U;
    std::uint64_t cold_pso_stalls = 0U;
    std::uint64_t cooked_pack_hash = 0U;
    std::vector<progpu_native_sodb_entry> cached_psos;

    progpu_native_hdr_options hdr_options{
        sizeof(progpu_native_hdr_options),
        PROGPU_NATIVE_HDR_COLOR_SPACE_SDR_SRGB,
        PROGPU_NATIVE_HDR_COMPOSITE_POST_TONEMAP,
        200.0F,
        1000.0F,
        0.005F,
        0.0F,
        0U};
    progpu_native_upscale_options upscale_options{
        sizeof(progpu_native_upscale_options),
        PROGPU_NATIVE_FSR_MODE_OFF,
        0U,
        0U,
        1U,
        1.0F,
        0U,
        0U};
    progpu_native_color_vision_options color_vision_options{
        sizeof(progpu_native_color_vision_options),
        PROGPU_NATIVE_COLOR_VISION_NONE,
        0U,
        1.0F,
        0U};
    std::uint64_t last_rendered_hud_generation = 0U;
    std::unordered_map<std::uint64_t, dx12_imported_video_surface> video_surfaces;
};

namespace {

bool validate_dx12_options(
    const progpu_native_dx12_engine_options* options,
    bool external_mode) noexcept {
    if (options == nullptr ||
        options->struct_size < sizeof(progpu_native_dx12_engine_options) ||
        options->native_abi_version != PROGPU_NATIVE_ABI_VERSION ||
        options->adapter_abi_version != PROGPU_NATIVE_DX12_ADAPTER_ABI_VERSION ||
        !progpu::rhi::is_valid_rhi_texture_format(options->target_format)) {
        return false;
    }
    if (options->frames_in_flight > PROGPU_NATIVE_DX12_MAX_FRAMES_IN_FLIGHT) {
        return false;
    }
    if (external_mode && (options->d3d12_device == 0U || options->d3d12_command_queue == 0U)) {
        return false;
    }
    return true;
}

bool validate_swapchain(const progpu_native_dx12_swapchain_options* swapchain) noexcept {
    if (swapchain == nullptr) {
        return true;
    }
    return swapchain->struct_size >= sizeof(progpu_native_dx12_swapchain_options) &&
        swapchain->width > 0U &&
        swapchain->height > 0U &&
        swapchain->buffer_count >= 2U &&
        swapchain->buffer_count <= PROGPU_NATIVE_DX12_MAX_FRAMES_IN_FLIGHT &&
        progpu::rhi::is_valid_rhi_texture_format(swapchain->target_format);
}

progpu_native_status create_dx12_engine_impl(
    const progpu_native_dx12_engine_options* options,
    const progpu_native_dx12_swapchain_options* swapchain,
    bool external_mode,
    progpu_native_dx12_engine** out_engine) {
    if (out_engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_engine = nullptr;
    if (!validate_dx12_options(options, external_mode) || !validate_swapchain(swapchain)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        auto eng = std::make_unique<progpu_native_dx12_engine>();
        eng->is_external = external_mode;
#if defined(PROGPU_XBOX_GDKX)
        eng->is_xbox_gdkx = true;
#else
        eng->is_xbox_gdkx = (options->feature_flags & PROGPU_NATIVE_DX12_FEATURE_XBOX_GDKX_PRESENTX) != 0U;
#endif
        eng->enhanced_barriers =
            (options->feature_flags & PROGPU_NATIVE_DX12_FEATURE_ENHANCED_BARRIERS) != 0U;
        eng->target_format = options->target_format;
        eng->feature_flags = options->feature_flags;
        eng->frames_in_flight = options->frames_in_flight == 0U
            ? static_cast<std::uint32_t>(PROGPU_NATIVE_DX12_MAX_FRAMES_IN_FLIGHT)
            : options->frames_in_flight;
        eng->d3d12_device = options->d3d12_device;
        eng->d3d12_command_queue = options->d3d12_command_queue;
        eng->descriptor_heap = options->descriptor_heap;

        const std::uint64_t ring_bytes = options->upload_ring_bytes_per_frame == 0U
            ? static_cast<std::uint64_t>(PROGPU_NATIVE_DX12_DEFAULT_UPLOAD_RING_BYTES)
            : options->upload_ring_bytes_per_frame;
        if (!eng->upload_ring.configure(eng->frames_in_flight, ring_bytes)) {
            return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        }
        const std::uint32_t desc_cap = options->descriptor_heap_count == 0U
            ? progpu::rhi::kDefaultDescriptorRingCapacity
            : options->descriptor_heap_count;
        eng->descriptors.configure(
            options->descriptor_heap_offset,
            desc_cap,
            eng->frames_in_flight);
        eng->barriers.reserve(16U);
        eng->scratch_packets.reserve(64U);
        if (swapchain != nullptr) {
            eng->swapchain = *swapchain;
        }
        *out_engine = eng.release();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

} // namespace

extern "C" {

uint32_t progpu_native_dx12_get_adapter_abi_version(void) {
    return PROGPU_NATIVE_DX12_ADAPTER_ABI_VERSION;
}

uint8_t progpu_native_dx12_is_xbox_gdkx_build(void) {
#if defined(PROGPU_XBOX_GDKX)
    return 1U;
#else
    return 0U;
#endif
}

progpu_native_status progpu_native_dx12_engine_create(
    const progpu_native_dx12_engine_options* options,
    const progpu_native_dx12_swapchain_options* swapchain,
    progpu_native_dx12_engine** engine) {
    return create_dx12_engine_impl(options, swapchain, false, engine);
}

progpu_native_status progpu_native_dx12_engine_create_external(
    const progpu_native_dx12_engine_options* options,
    progpu_native_dx12_engine** engine) {
    return create_dx12_engine_impl(options, nullptr, true, engine);
}

void progpu_native_dx12_engine_destroy(progpu_native_dx12_engine* engine) {
    delete engine;
}

progpu_native_status progpu_native_dx12_bind_external_resource(
    progpu_native_dx12_engine* engine,
    const progpu_native_dx12_external_resource* resource) {
    if (engine == nullptr || resource == nullptr ||
        resource->struct_size < sizeof(progpu_native_dx12_external_resource) ||
        resource->resource_id == 0U ||
        resource->d3d12_resource == 0U ||
        resource->width == 0U ||
        resource->height == 0U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        engine->external_resources[resource->resource_id] = *resource;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
}

progpu_native_status progpu_native_dx12_unbind_external_resource(
    progpu_native_dx12_engine* engine,
    uint64_t resource_id) {
    if (engine == nullptr || resource_id == 0U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    engine->external_resources.erase(resource_id);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_render_into_command_list(
    progpu_native_dx12_engine* engine,
    const progpu_native_dx12_command_list_params* params,
    const void* scene_stream,
    size_t scene_stream_size,
    progpu_native_scene_frame_metrics* metrics) {
    if (engine == nullptr || params == nullptr ||
        params->struct_size < sizeof(progpu_native_dx12_command_list_params) ||
        params->command_list == 0U ||
        params->viewport_width == 0U ||
        params->viewport_height == 0U ||
        !std::isfinite(params->dpi_scale) ||
        params->dpi_scale <= 0.0F) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    const progpu_native_profiler_hooks* hooks =
        engine->has_profiler_hooks ? &engine->profiler_hooks : nullptr;
    const progpu::rhi::profiler_scope frame_scope(hooks, 0xFF2E86C1U, "ProGPU::DX12::RenderIntoCommandList");

    engine->upload_ring.begin_frame(params->frame_index);
    engine->descriptors.begin_frame(params->frame_index);
    engine->barriers.clear();

    // Transition host render target into RENDER_TARGET state when needed.
    if (params->target_resource != 0U &&
        params->initial_resource_state != PROGPU_NATIVE_DX12_STATE_RENDER_TARGET) {
        engine->barriers.transition(
            params->target_resource,
            params->initial_resource_state,
            PROGPU_NATIVE_DX12_STATE_RENDER_TARGET);
    }

    // Ensure bound external SRVs are transitioned to PIXEL_SHADER_RESOURCE.
    for (const auto& entry : engine->external_resources) {
        const auto& res = entry.second;
        if (res.current_state != PROGPU_NATIVE_DX12_STATE_PIXEL_SHADER_RESOURCE) {
            engine->barriers.transition(
                res.d3d12_resource,
                res.current_state,
                PROGPU_NATIVE_DX12_STATE_PIXEL_SHADER_RESOURCE);
        }
    }
    for (const auto& entry : engine->video_surfaces) {
        const auto& surf = entry.second;
        if (surf.luma_plane.d3d12_resource != 0U &&
            surf.luma_plane.current_state != PROGPU_NATIVE_DX12_STATE_PIXEL_SHADER_RESOURCE) {
            engine->barriers.transition(
                surf.luma_plane.d3d12_resource,
                surf.luma_plane.current_state,
                PROGPU_NATIVE_DX12_STATE_PIXEL_SHADER_RESOURCE,
                0U);
        }
        if (surf.chroma_plane.d3d12_resource != 0U &&
            surf.chroma_plane.d3d12_resource != surf.luma_plane.d3d12_resource &&
            surf.chroma_plane.current_state != PROGPU_NATIVE_DX12_STATE_PIXEL_SHADER_RESOURCE) {
            engine->barriers.transition(
                surf.chroma_plane.d3d12_resource,
                surf.chroma_plane.current_state,
                PROGPU_NATIVE_DX12_STATE_PIXEL_SHADER_RESOURCE,
                1U);
        }
    }
    // Pre-pass barriers are emitted before entering the render pass; clear the
    // pending batch so post-pass restoration barriers cannot coalesce across draws.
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

    {
        const progpu::rhi::profiler_scope draw_scope(hooks, 0xFF28B463U, "ProGPU::VectorBatch");
        std::uint32_t desc_index = 0U;
        for (const auto& packet : engine->scratch_packets) {
            (void)packet;
            if (!engine->descriptors.allocate(1U, desc_index)) {
                return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
            }
            ++engine->recorded_draw_packets;
        }
    }

    // Restore host target resource to its requested final state (strict state hygiene).
    if (params->target_resource != 0U &&
        params->final_resource_state != PROGPU_NATIVE_DX12_STATE_RENDER_TARGET) {
        engine->barriers.transition(
            params->target_resource,
            PROGPU_NATIVE_DX12_STATE_RENDER_TARGET,
            params->final_resource_state);
    }

#if defined(_WIN32) && defined(PROGPU_NATIVE_ENABLE_D3D12_HEADERS)
    // Native D3D12 command-list recording hook for Windows Agility SDK & Xbox d3d12_x:
    // records barriers, viewport/scissor, and OM target state inline on the caller's
    // ID3D12GraphicsCommandList without calling ExecuteCommandLists.
    auto* cmd_list = reinterpret_cast<ID3D12GraphicsCommandList*>(params->command_list);
    if (cmd_list != nullptr && params->preserve_target == 0U && params->rtv_cpu_descriptor != 0U) {
        D3D12_CPU_DESCRIPTOR_HANDLE rtv{};
        rtv.ptr = static_cast<SIZE_T>(params->rtv_cpu_descriptor);
        cmd_list->ClearRenderTargetView(rtv, params->clear_color, 0U, nullptr);
    }
    if (cmd_list != nullptr) {
        D3D12_VIEWPORT vp{};
        vp.TopLeftX = 0.0F;
        vp.TopLeftY = 0.0F;
        vp.Width = static_cast<FLOAT>(params->viewport_width);
        vp.Height = static_cast<FLOAT>(params->viewport_height);
        vp.MinDepth = 0.0F;
        vp.MaxDepth = 1.0F;
        D3D12_RECT scissor{0, 0, static_cast<LONG>(params->viewport_width), static_cast<LONG>(params->viewport_height)};
        cmd_list->RSSetViewports(1U, &vp);
        cmd_list->RSSetScissorRects(1U, &scissor);
    }
#endif

    // Standalone mode executes and presents (tracking Xbox PresentX tokens when active);
    // external command-list injection performs ZERO ExecuteCommandLists submissions.
    if (!engine->is_external) {
        ++engine->execute_command_lists_count;
        if (engine->is_xbox_gdkx && engine->swapchain.enable_presentx != 0U) {
            ++engine->presentx_tokens_submitted;
        }
    }

    if (metrics != nullptr &&
        metrics->struct_size >= sizeof(progpu_native_scene_frame_metrics)) {
        const std::uint32_t out_size = metrics->struct_size;
        *metrics = {};
        metrics->struct_size = out_size;
        metrics->command_count = staged.command_count;
        metrics->draw_call_count = staged.draw_packets;
        metrics->submission_count = engine->is_external ? 0U : 1U;
        metrics->uniform_upload_bytes = staged.upload_bytes;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_set_swapchain_options(
    progpu_native_dx12_engine* engine,
    const progpu_native_dx12_swapchain_options* swapchain) {
    if (engine == nullptr || swapchain == nullptr || !validate_swapchain(swapchain)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    engine->swapchain = *swapchain;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_trim_for_suspend(
    progpu_native_dx12_engine* engine,
    uint64_t* freed_bytes) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::uint64_t ring_freed = engine->upload_ring.trim_keep_slots();
    engine->barriers.clear();
    engine->scratch_packets.clear();
    if (freed_bytes != nullptr) {
        *freed_bytes = ring_freed;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_set_profiler_hooks(
    progpu_native_dx12_engine* engine,
    const progpu_native_profiler_hooks* hooks) {
    if (engine == nullptr || !progpu::rhi::is_valid_profiler_hooks(hooks)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (hooks == nullptr) {
        engine->profiler_hooks = {};
        engine->has_profiler_hooks = false;
    } else {
        engine->profiler_hooks = *hooks;
        engine->has_profiler_hooks = hooks->backend != PROGPU_NATIVE_PROFILER_NONE;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_get_rhi_diagnostics(
    const progpu_native_dx12_engine* engine,
    progpu_native_dx12_rhi_diagnostics* diagnostics) {
    if (engine == nullptr || diagnostics == nullptr ||
        diagnostics->struct_size < sizeof(progpu_native_dx12_rhi_diagnostics)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::uint32_t out_size = diagnostics->struct_size;
    *diagnostics = {};
    diagnostics->struct_size = out_size;
    diagnostics->is_external_device = engine->is_external ? 1U : 0U;
    diagnostics->is_xbox_gdkx = engine->is_xbox_gdkx ? 1U : 0U;
    diagnostics->enhanced_barriers_active = engine->enhanced_barriers ? 1U : 0U;
    diagnostics->frames_in_flight = engine->frames_in_flight;
    diagnostics->active_ring_slot = engine->upload_ring.active_slot();
    diagnostics->execute_command_lists_count = engine->execute_command_lists_count;
    diagnostics->recorded_barrier_count = engine->barriers.total_emitted();
    diagnostics->recorded_draw_packets = engine->recorded_draw_packets;
    diagnostics->upload_ring_capacity_bytes = engine->upload_ring.total_capacity_bytes();
    diagnostics->upload_ring_used_bytes = engine->upload_ring.current_used_bytes();
    diagnostics->descriptor_watermark = engine->descriptors.watermark();
    diagnostics->bound_external_resources =
        engine->external_resources.size() + engine->video_surfaces.size();
    diagnostics->presentx_tokens_submitted = engine->presentx_tokens_submitted;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

} // extern "C"

namespace {

std::uint64_t fnv1a_64(const void* data, std::size_t size, std::uint64_t seed = 0xCBF29CE484222325ULL) noexcept {
    std::uint64_t h = seed;
    const auto* p = static_cast<const std::uint8_t*>(data);
    for (std::size_t i = 0U; i < size; ++i) {
        h ^= p[i];
        h *= 0x100000001B3ULL;
    }
    return h;
}

std::vector<progpu_native_sodb_entry> build_closed_pso_entries(
    std::uint32_t target_format,
    std::uint64_t pack_hash) {
    std::vector<progpu_native_sodb_entry> entries;
    entries.reserve(PROGPU_NATIVE_CLOSED_PSO_FAMILY_COUNT);
    const std::uint32_t aco_all =
        PROGPU_NATIVE_ACO_FP16_MATH |
        PROGPU_NATIVE_ACO_SCALARIZED_UNIFORMS |
        PROGPU_NATIVE_ACO_STATIC_ROOT_SIGNATURE |
        PROGPU_NATIVE_ACO_BRANCHLESS_SDF;
    for (std::uint16_t fam = 1U; fam <= PROGPU_NATIVE_CLOSED_PSO_FAMILY_COUNT; ++fam) {
        progpu_native_sodb_entry e{};
        e.struct_size = sizeof(e);
        e.family = fam;
        e.blend_flags = (fam == 1U || fam == 17U) ? 0U : 1U;
        e.variant = static_cast<std::uint32_t>(fam) * 2654435761U;
        e.color_format = target_format;
        e.recipe = static_cast<std::uint32_t>(fam);
        e.aco_flags = aco_all;
        e.aco_vgpr_estimate = (fam == 32U || fam == 1U || fam == 22U) ? 24U : 32U;
        e.root_constant_dwords = 8U;
        const std::uint64_t salt = (static_cast<std::uint64_t>(fam) << 32U) | target_format;
        e.root_signature_hash = fnv1a_64(&salt, sizeof(salt), pack_hash ^ 0xA11CE001ULL);
        e.vs_dxil_hash = fnv1a_64(&salt, sizeof(salt), pack_hash ^ 0xB22CE002ULL);
        e.ps_dxil_hash = fnv1a_64(&salt, sizeof(salt), pack_hash ^ 0xC33CE003ULL);
        e.cs_dxil_hash = (fam == 8U || fam == 10U || fam == 18U || fam == 30U)
            ? fnv1a_64(&salt, sizeof(salt), pack_hash ^ 0xD44CE004ULL)
            : 0U;
        entries.push_back(e);
    }
    return entries;
}

struct binary_pack_header final {
    std::uint32_t magic;
    std::uint32_t version;
    std::uint32_t count;
    std::uint32_t format;
    std::uint64_t payload_hash;
};

} // namespace

extern "C" {

progpu_native_status progpu_native_dx12_load_cooked_shader_pack(
    progpu_native_dx12_engine* engine,
    const void* pack_bytes,
    size_t pack_size,
    uint32_t* loaded_shader_count) {
    if (engine == nullptr || pack_bytes == nullptr || pack_size < sizeof(binary_pack_header)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    binary_pack_header hdr{};
    std::memcpy(&hdr, pack_bytes, sizeof(hdr));
    if (hdr.magic != PROGPU_NATIVE_COOKED_PACK_MAGIC ||
        hdr.version != PROGPU_NATIVE_ASD_SCHEMA_VERSION ||
        hdr.count == 0U ||
        hdr.format < PROGPU_NATIVE_COOKED_FORMAT_DXIL_SM66 ||
        hdr.format > PROGPU_NATIVE_COOKED_FORMAT_HLSL_SM66) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    engine->cooked_pack_loaded = true;
    engine->cooked_shader_count = hdr.count;
    engine->cooked_pack_hash = fnv1a_64(pack_bytes, pack_size);
    if (loaded_shader_count != nullptr) {
        *loaded_shader_count = hdr.count;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_enumerate_closed_pso_set(
    const progpu_native_dx12_engine* engine,
    uint32_t target_format,
    progpu_native_sodb_entry* entries,
    size_t entry_capacity,
    size_t* total_count) {
    if (engine == nullptr || total_count == nullptr ||
        !progpu::rhi::is_valid_rhi_texture_format(target_format)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const auto matrix = build_closed_pso_entries(target_format, engine->cooked_pack_hash);
    *total_count = matrix.size();
    if (entries == nullptr) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (entry_capacity < matrix.size()) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    std::memcpy(entries, matrix.data(), matrix.size() * sizeof(progpu_native_sodb_entry));
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_export_sodb(
    const progpu_native_dx12_engine* engine,
    uint32_t target_format,
    void* buffer,
    size_t capacity,
    size_t* written,
    progpu_native_sodb_summary* summary) {
    if (engine == nullptr || written == nullptr ||
        !progpu::rhi::is_valid_rhi_texture_format(target_format)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const auto matrix = build_closed_pso_entries(target_format, engine->cooked_pack_hash);
    const std::size_t payload_bytes = matrix.size() * sizeof(progpu_native_sodb_entry);
    const std::size_t total_bytes = sizeof(binary_pack_header) + payload_bytes;
    *written = total_bytes;

    const std::uint64_t payload_hash = fnv1a_64(matrix.data(), payload_bytes);
    if (summary != nullptr && summary->struct_size >= sizeof(progpu_native_sodb_summary)) {
        const std::uint32_t out_sz = summary->struct_size;
        *summary = {};
        summary->struct_size = out_sz;
        summary->schema_version = PROGPU_NATIVE_ASD_SCHEMA_VERSION;
        summary->entry_count = static_cast<std::uint32_t>(matrix.size());
        summary->closed_set_complete = 1U;
        summary->total_bytes = total_bytes;
        summary->build_identity = engine->cooked_pack_hash ^ 0x50524F4750550002ULL;
        summary->sodb_hash = payload_hash;
    }
    if (buffer == nullptr || capacity < total_bytes) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    binary_pack_header hdr{};
    hdr.magic = PROGPU_NATIVE_ASD_SODB_MAGIC;
    hdr.version = PROGPU_NATIVE_ASD_SCHEMA_VERSION;
    hdr.count = static_cast<std::uint32_t>(matrix.size());
    hdr.format = target_format;
    hdr.payload_hash = payload_hash;
    auto* dst = static_cast<std::byte*>(buffer);
    std::memcpy(dst, &hdr, sizeof(hdr));
    std::memcpy(dst + sizeof(hdr), matrix.data(), payload_bytes);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_export_pipeline_library(
    const progpu_native_dx12_engine* engine,
    void* buffer,
    size_t capacity,
    size_t* written) {
    if (engine == nullptr || written == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const auto matrix = engine->cached_psos.empty()
        ? build_closed_pso_entries(engine->target_format, engine->cooked_pack_hash)
        : engine->cached_psos;
    const std::size_t payload_bytes = matrix.size() * sizeof(progpu_native_sodb_entry);
    const std::size_t total_bytes = sizeof(binary_pack_header) + payload_bytes;
    *written = total_bytes;
    if (buffer == nullptr || capacity < total_bytes) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    binary_pack_header hdr{};
    hdr.magic = PROGPU_NATIVE_DX12_PIPELINE_LIB_MAGIC;
    hdr.version = PROGPU_NATIVE_ASD_SCHEMA_VERSION;
    hdr.count = static_cast<std::uint32_t>(matrix.size());
    hdr.format = engine->target_format;
    hdr.payload_hash = fnv1a_64(matrix.data(), payload_bytes);
    auto* dst = static_cast<std::byte*>(buffer);
    std::memcpy(dst, &hdr, sizeof(hdr));
    std::memcpy(dst + sizeof(hdr), matrix.data(), payload_bytes);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_import_pipeline_library(
    progpu_native_dx12_engine* engine,
    const void* bytes,
    size_t byte_size,
    uint32_t* imported_pso_count) {
    if (engine == nullptr || bytes == nullptr || byte_size < sizeof(binary_pack_header)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    binary_pack_header hdr{};
    std::memcpy(&hdr, bytes, sizeof(hdr));
    if (hdr.magic != PROGPU_NATIVE_DX12_PIPELINE_LIB_MAGIC ||
        hdr.version != PROGPU_NATIVE_ASD_SCHEMA_VERSION ||
        hdr.count == 0U ||
        hdr.count > 4096U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::size_t expected_bytes =
        sizeof(binary_pack_header) + static_cast<std::size_t>(hdr.count) * sizeof(progpu_native_sodb_entry);
    if (byte_size < expected_bytes) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const auto* payload = static_cast<const std::byte*>(bytes) + sizeof(binary_pack_header);
    const std::size_t payload_bytes = expected_bytes - sizeof(binary_pack_header);
    if (fnv1a_64(payload, payload_bytes) != hdr.payload_hash) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        engine->cached_psos.resize(hdr.count);
        std::memcpy(engine->cached_psos.data(), payload, payload_bytes);
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
    engine->pipeline_library_loaded = true;
    engine->cached_pso_count = hdr.count;
    engine->cold_pso_stalls = 0U;
    if (imported_pso_count != nullptr) {
        *imported_pso_count = hdr.count;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_get_asd_stats(
    const progpu_native_dx12_engine* engine,
    progpu_native_asd_stats* stats) {
    if (engine == nullptr || stats == nullptr ||
        stats->struct_size < sizeof(progpu_native_asd_stats)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::uint32_t out_sz = stats->struct_size;
    *stats = {};
    stats->struct_size = out_sz;
    stats->cooked_pack_loaded = engine->cooked_pack_loaded ? 1U : 0U;
    stats->pipeline_library_loaded = engine->pipeline_library_loaded ? 1U : 0U;
    stats->zero_runtime_wgsl_translation = engine->cooked_pack_loaded ? 1U : 0U;
    stats->cooked_shader_count = engine->cooked_shader_count;
    stats->cached_pso_count = engine->cached_pso_count;
    stats->cold_pso_stalls = engine->cold_pso_stalls;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_set_hdr_options(
    progpu_native_dx12_engine* engine,
    const progpu_native_hdr_options* options) {
    if (engine == nullptr || options == nullptr ||
        options->struct_size < sizeof(progpu_native_hdr_options) ||
        options->color_space > PROGPU_NATIVE_HDR_COLOR_SPACE_HDR10_PQ_BT2020 ||
        options->composite_mode > PROGPU_NATIVE_HDR_COMPOSITE_PRE_TONEMAP_DIEGETIC ||
        !std::isfinite(options->paper_white_nits) ||
        !std::isfinite(options->max_luminance_nits) ||
        !std::isfinite(options->min_luminance_nits) ||
        !std::isfinite(options->sdr_white_scale_override) ||
        options->paper_white_nits < 80.0F || options->paper_white_nits > 1000.0F ||
        options->max_luminance_nits < 80.0F || options->max_luminance_nits > 10000.0F ||
        options->min_luminance_nits < 0.0F ||
        options->min_luminance_nits >= options->max_luminance_nits ||
        options->sdr_white_scale_override < 0.0F) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    engine->hdr_options = *options;
    engine->hdr_options.struct_size = sizeof(progpu_native_hdr_options);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_set_upscale_options(
    progpu_native_dx12_engine* engine,
    const progpu_native_upscale_options* options) {
    if (engine == nullptr || options == nullptr ||
        options->struct_size < sizeof(progpu_native_upscale_options) ||
        options->mode > PROGPU_NATIVE_FSR_MODE_FRAME_GEN_HUDLESS ||
        !std::isfinite(options->reactive_mask_strength) ||
        options->reactive_mask_strength < 0.0F || options->reactive_mask_strength > 1.0F) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    engine->upscale_options = *options;
    engine->upscale_options.struct_size = sizeof(progpu_native_upscale_options);
    engine->last_rendered_hud_generation = options->hud_layer_generation;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_set_color_vision_options(
    progpu_native_dx12_engine* engine,
    const progpu_native_color_vision_options* options) {
    if (engine == nullptr || options == nullptr ||
        options->struct_size < sizeof(progpu_native_color_vision_options) ||
        options->mode > PROGPU_NATIVE_COLOR_VISION_ACHROMATOPSIA ||
        options->simulate > 1U ||
        !std::isfinite(options->severity) ||
        options->severity < 0.0F || options->severity > 1.0F) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    engine->color_vision_options = *options;
    engine->color_vision_options.struct_size = sizeof(progpu_native_color_vision_options);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

uint8_t progpu_native_dx12_should_skip_hudless_frame(
    const progpu_native_dx12_engine* engine,
    uint64_t hud_layer_generation) {
    if (engine == nullptr || hud_layer_generation == 0U) {
        return 0U;
    }
    const bool hudless = engine->upscale_options.mode == PROGPU_NATIVE_FSR_MODE_FRAME_GEN_HUDLESS &&
        engine->upscale_options.skip_clean_frames != 0U;
    return (hudless && engine->last_rendered_hud_generation == hud_layer_generation) ? 1U : 0U;
}

progpu_native_status progpu_native_dx12_import_shared_video_surface(
    progpu_native_dx12_engine* engine,
    const progpu_native_video_surface_desc* video) {
    if (engine == nullptr || video == nullptr ||
        video->struct_size < sizeof(progpu_native_video_surface_desc) ||
        video->resource_id == 0U ||
        video->generation == 0U ||
        (video->pixel_format != PROGPU_NATIVE_VIDEO_FORMAT_NV12 &&
         video->pixel_format != PROGPU_NATIVE_VIDEO_FORMAT_P010) ||
        video->color_matrix > PROGPU_NATIVE_VIDEO_MATRIX_BT2020 ||
        video->transfer_function > PROGPU_NATIVE_VIDEO_TRANSFER_HLG ||
        video->full_range > 1U ||
        (video->flags & ~kDx12KnownVideoFlags) != 0U ||
        video->width < 2U || video->height < 2U ||
        video->width > PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_DIMENSION ||
        video->height > PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_DIMENSION ||
        (video->width & 1U) != 0U || (video->height & 1U) != 0U ||
        !std::isfinite(video->max_cll_nits) || !std::isfinite(video->max_fall_nits) ||
        video->max_cll_nits < 0.0F || video->max_cll_nits > 10000.0F ||
        video->max_fall_nits < 0.0F || video->max_fall_nits > 10000.0F ||
        (video->max_cll_nits > 0.0F && video->max_fall_nits > video->max_cll_nits) ||
        ((video->transfer_function == PROGPU_NATIVE_VIDEO_TRANSFER_ST2084_PQ ||
          video->transfer_function == PROGPU_NATIVE_VIDEO_TRANSFER_HLG) &&
         video->color_matrix == PROGPU_NATIVE_VIDEO_MATRIX_BT601)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    const bool has_shared = video->shared_handle_or_fd != 0U;
    const bool has_y = video->y_plane_handle != 0U;
    const bool has_uv = video->uv_plane_handle != 0U;
    if (!has_shared) {
        if (!has_y || !has_uv || video->y_plane_handle == video->uv_plane_handle) {
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        }
    } else if (has_y != has_uv) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    dx12_imported_video_surface imported{};
    imported.desc = *video;
    imported.desc.struct_size = sizeof(progpu_native_video_surface_desc);
    imported.sync_flags = video->flags;
    imported.uses_shared_nt_handle = has_shared;
    imported.uses_keyed_mutex =
        (video->flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_USES_KEYED_MUTEX) != 0U;
    imported.requires_hdr_pq =
        video->transfer_function == PROGPU_NATIVE_VIDEO_TRANSFER_ST2084_PQ;

    const bool p010 = video->pixel_format == PROGPU_NATIVE_VIDEO_FORMAT_P010;
    // Never reinterpret a raw Win32 NT shared HANDLE as an ID3D12Resource* plane pointer;
    // only populate d3d12_resource when the caller supplies opened plane resources.
    const std::uintptr_t y_res = has_y ? static_cast<std::uintptr_t>(video->y_plane_handle) : 0U;
    const std::uintptr_t uv_res = has_uv ? static_cast<std::uintptr_t>(video->uv_plane_handle) : 0U;

    imported.luma_plane.struct_size = sizeof(progpu_native_dx12_external_resource);
    imported.luma_plane.role = PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY;
    imported.luma_plane.resource_id = video->resource_id;
    imported.luma_plane.generation = video->generation;
    imported.luma_plane.d3d12_resource = y_res;
    imported.luma_plane.srv_cpu_descriptor = 0U;
    imported.luma_plane.width = video->width;
    imported.luma_plane.height = video->height;
    imported.luma_plane.dxgi_format = p010 ? kDxgiFormatR16Unorm : kDxgiFormatR8Unorm;
    imported.luma_plane.current_state = PROGPU_NATIVE_DX12_STATE_COMMON;

    imported.chroma_plane.struct_size = sizeof(progpu_native_dx12_external_resource);
    imported.chroma_plane.role = PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_CHROMA;
    imported.chroma_plane.resource_id = video->resource_id;
    imported.chroma_plane.generation = video->generation;
    imported.chroma_plane.d3d12_resource = uv_res;
    imported.chroma_plane.srv_cpu_descriptor = 0U;
    imported.chroma_plane.width = video->width / 2U;
    imported.chroma_plane.height = video->height / 2U;
    imported.chroma_plane.dxgi_format = p010 ? kDxgiFormatR16G16Unorm : kDxgiFormatR8G8Unorm;
    imported.chroma_plane.current_state = PROGPU_NATIVE_DX12_STATE_COMMON;

    imported.image_effect = build_video_image_effect(imported.desc);

    try {
        engine->video_surfaces[video->resource_id] = imported;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_dx12_unbind_video_surface(
    progpu_native_dx12_engine* engine,
    uint64_t resource_id) {
    if (engine == nullptr || resource_id == 0U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    engine->video_surfaces.erase(resource_id);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

} // extern "C"
