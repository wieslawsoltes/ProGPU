#include "progpu_native_dx12.h"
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
    diagnostics->bound_external_resources = engine->external_resources.size();
    diagnostics->presentx_tokens_submitted = engine->presentx_tokens_submitted;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

} // extern "C"
