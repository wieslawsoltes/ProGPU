#include "progpu_native.h"
#if defined(PROGPU_NATIVE_BROWSER)
#include "progpu_native_browser.h"
#endif
#if defined(PROGPU_NATIVE_BROWSER_BRIDGE)
#include "progpu_native_browser_bridge.h"
#elif defined(__EMSCRIPTEN__)
#include <emscripten.h>
#endif
#include "progpu_native_frame_execution.hpp"
#include "progpu_native_device_recovery.hpp"
#include "progpu_native_gpu_records.hpp"
#include "progpu_native_scene.hpp"

#if !defined(PROGPU_NATIVE_DAWN_ABI)
#include <webgpu.h>
#include <wgpu.h>
#else
#define WGPU_SKIP_DECLARATIONS
#include <webgpu.h>
#include "progpu_native_dawn.h"
#endif

#include "progpu_webgpu_compat.hpp"
#include "progpu_native_engine.hpp"
#include "progpu_native_engine_memory.hpp"
#include "progpu_native_pipeline.hpp"
#include "progpu_native_pipeline_record.hpp"
#include "progpu_native_prewarm.hpp"
#include "progpu_native_child_engine.hpp"

#include <algorithm>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <span>
#include <memory>
#include <new>
#include <thread>

namespace {

using progpu::native::initial_vertex_buffer_size;

constexpr bool valid_engine_flags(std::uint64_t flags) noexcept {
    constexpr std::uint64_t glyph_flags =
        PROGPU_NATIVE_ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK |
        PROGPU_NATIVE_ENGINE_GLYPH_RASTER_SHADER_FALLBACK |
        PROGPU_NATIVE_ENGINE_GLYPH_SCALAR_CPU_FALLBACK;
    constexpr std::uint64_t supported_flags = glyph_flags |
        PROGPU_NATIVE_ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING |
        PROGPU_NATIVE_ENGINE_IMAGE_REQUIRE_NATIVE_SAMPLING |
        PROGPU_NATIVE_ENGINE_ORDERED_HIT_QUERIES |
        PROGPU_NATIVE_ENGINE_GROUPS_BEFORE_ROOT_PASS |
        PROGPU_NATIVE_ENGINE_TRUSTED_SCENE_STREAM |
        PROGPU_NATIVE_ENGINE_MEMORY_PROFILE_BROWSER |
        PROGPU_NATIVE_ENGINE_NO_COMPUTE_RASTER_FALLBACK;
    return (flags & ~supported_flags) == 0U &&
        std::popcount(flags & glyph_flags) <= 1 &&
        std::popcount(flags & (PROGPU_NATIVE_ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING |
            PROGPU_NATIVE_ENGINE_IMAGE_REQUIRE_NATIVE_SAMPLING)) <= 1;
}

progpu_native_status create_engine(
    WGPUInstance instance,
    WGPUDevice device,
    WGPUQueue queue,
    WGPUTextureFormat target_format,
    std::uint64_t engine_flags,
    const progpu::native::webgpu::dispatch& webgpu_dispatch,
    progpu_native_engine** engine,
    const progpu_native_engine* shared_vector_pipeline = nullptr,
    progpu::native::device_pipeline_store* prewarm_store = nullptr) {
    try {
        auto result = std::make_unique<progpu_native_engine>();
        result->owner_thread = std::this_thread::get_id();
        result->webgpu_dispatch = webgpu_dispatch;
        // A nested picture engine counts into its parent: its work is part of
        // the parent's frame.
        result->webgpu_dispatch.counters = shared_vector_pipeline != nullptr
            ? shared_vector_pipeline->webgpu_dispatch.counters
            : &result->frame_counters;
        // The pipelines and shader modules of the device are shared by its
        // engines; the prewarm's own engine uses the store it was made for.
        if (prewarm_store != nullptr) {
            result->webgpu_dispatch.store = prewarm_store;
        } else {
            result->pipeline_store = progpu::native::device_pipeline_store::acquire(device, webgpu_dispatch);
            result->webgpu_dispatch.store = result->pipeline_store.get();
        }
        result->pipelines.set_store(result->webgpu_dispatch.store);
        result->instance = instance;
        result->device = device;
        result->queue = queue;
        result->target_format = target_format;
#if defined(PROGPU_NATIVE_BROWSER_BRIDGE)
        if (progpu_native_browser_bridge_supports_compute() == 0) {
            engine_flags |= PROGPU_NATIVE_ENGINE_NO_COMPUTE_RASTER_FALLBACK;
        }
#elif defined(__EMSCRIPTEN__)
        const int device_supports_compute = EM_ASM_INT({
            return (typeof Module !== 'undefined' &&
                    Module.preinitializedWebGPUDevice &&
                    Module.preinitializedWebGPUDevice.supportsCompute === false)
                ? 0 : 1;
        });
        if (device_supports_compute == 0) {
            engine_flags |= PROGPU_NATIVE_ENGINE_NO_COMPUTE_RASTER_FALLBACK;
        }
#endif
        result->engine_flags = engine_flags;
        if ((engine_flags & PROGPU_NATIVE_ENGINE_MEMORY_PROFILE_BROWSER) != 0U) {
            result->path_atlas_size = 512U;
            result->glyph_atlas_size = 512U;
            result->clip_atlas_size = 512U;
        }
        const progpu::native::webgpu::dispatch_scope dispatch_scope(
            &result->webgpu_dispatch);
        if (result->instance != nullptr) {
            progpu::native::webgpu::instance_add_ref(result->instance);
        }
        progpu::native::webgpu::device_add_ref(result->device);
        progpu::native::webgpu::queue_add_ref(result->queue);
        if (shared_vector_pipeline != nullptr) {
            if (shared_vector_pipeline->device != device ||
                shared_vector_pipeline->target_format != target_format ||
                shared_vector_pipeline->owner_thread != result->owner_thread ||
                shared_vector_pipeline->device_lost ||
                shared_vector_pipeline->uniform_layout == nullptr) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            // The picture child is owned by this live parent and is destroyed
            // before the parent releases its pipeline. Borrow only immutable
            // shader/pipeline/layout; the child owns a fresh frame buffer,
            // bind group and all scene-specific buffers/textures. No second
            // shader compilation.
            result->shader = shared_vector_pipeline->shader;
            result->borrows_shared_vector_shader = (shared_vector_pipeline->shader != nullptr);
            result->pipeline = shared_vector_pipeline->pipeline;
            result->uniform_layout = shared_vector_pipeline->uniform_layout;
            result->borrows_shared_vector_pipeline = true;
            // A nested picture names the outlines registered with its parent.
            result->glyph_outlines = shared_vector_pipeline->glyph_outlines;
            if (shared_vector_pipeline->analytic_pipeline != nullptr) {
                if (!shared_vector_pipeline->analytic_resources_ready ||
                    shared_vector_pipeline->analytic_uniform_layout == nullptr ||
                    shared_vector_pipeline->analytic_atlas_layout == nullptr) {
                    return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
                }
                // Capture only a fully prepared immutable parent pipeline.
                // Publishing analytic_pipeline here would falsely imply that
                // this child's independent buffers and bind groups are ready.
                result->borrowed_analytic_pipeline =
                    shared_vector_pipeline->analytic_pipeline;
                result->analytic_uniform_layout =
                    shared_vector_pipeline->analytic_uniform_layout;
                result->analytic_atlas_layout =
                    shared_vector_pipeline->analytic_atlas_layout;
            }
        }
        // What creation makes is eager; the census tells it from first use.
        result->frame_counters.creating_engine = shared_vector_pipeline == nullptr;
        const bool created = shared_vector_pipeline != nullptr
            ? create_frame_uniform_binding(*result)
            : create_pipeline(*result);
        result->frame_counters.creating_engine = false;
        if (!created ||
            !result->ensure_vertex_buffer(initial_vertex_buffer_size)) {
            result->last_error =
                "The shared vector shader or native WebGPU pipeline could not be created.";
            return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
        }
        // What creation made stays in the totals; the first frame counts
        // from here.
        if (shared_vector_pipeline == nullptr && prewarm_store == nullptr) {
            result->frame_counters.current = {};
            result->frame_counters.encoding = false;
        }
        *engine = result.release();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

progpu_native_status require_gpu_engine(
    progpu_native_engine* engine) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Native GPU operations are owner-thread affine.");
    }
    if (engine->device_lost) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_DEVICE_LOST,
            "The native WebGPU device was lost; recreate the engine on a replacement device.");
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status finish_recreation(
    const progpu_native_engine* source,
    progpu_native_engine** replacement) {
    const progpu_native_status clone_status =
        progpu::native::recovery::clone_retained_cpu_state(
            source,
            *replacement);
    if (clone_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        delete *replacement;
        *replacement = nullptr;
    }
    return clone_status;
}

progpu_native_status validate_recreation_source(
    const progpu_native_engine* source,
    progpu_native_engine** replacement) {
    if (source == nullptr || replacement == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *replacement = nullptr;
    if (!source->is_owner_thread()) {
        return PROGPU_NATIVE_STATUS_WRONG_THREAD;
    }
    return source->device_lost
        ? PROGPU_NATIVE_STATUS_SUCCESS
        : PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
}

} // namespace

namespace progpu::native::execution {

progpu_native_status create_child_engine(
    const progpu_native_engine& parent,
    WGPUTextureFormat target_format,
    progpu_native_engine** child) {
    return create_engine(
        parent.instance,
        parent.device,
        parent.queue,
        target_format,
        parent.engine_flags,
        parent.webgpu_dispatch,
        child,
        &parent);
}

} // namespace progpu::native::execution

namespace {

progpu_native_status check_record_owner(progpu_native_engine* engine) noexcept {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "The pipeline record must be used from the engine's owner thread.");
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu::native::pipeline_record::header record_identity(progpu_native_engine& engine) noexcept {
    const progpu::native::webgpu::dispatch_scope dispatch_scope(&engine.webgpu_dispatch);
    progpu::native::pipeline_record::header identity{};
    identity.build = progpu::native::pipeline_record::build_identity();
    identity.adapter = progpu::native::pipeline_record::adapter_identity(engine.device);
    identity.target_format = static_cast<std::uint32_t>(engine.target_format);
    return identity;
}

} // namespace

extern "C" {

uint32_t progpu_native_get_abi_version(void) {
    return PROGPU_NATIVE_ABI_VERSION;
}

uint8_t progpu_native_get_info(progpu_native_engine_info* info) {
    if (info == nullptr || info->struct_size < sizeof(progpu_native_engine_info)) {
        return 0U;
    }
    *info = {};
    info->struct_size = sizeof(progpu_native_engine_info);
    info->abi_version = PROGPU_NATIVE_ABI_VERSION;
#if defined(PROGPU_NATIVE_BROWSER)
    info->backend_abi =
        PROGPU_NATIVE_BACKEND_ABI_BROWSER_WEBGPU_2025_10;
#elif defined(PROGPU_NATIVE_DAWN_ABI)
    info->backend_abi = PROGPU_NATIVE_BACKEND_ABI_DAWN_WEBSCENE_2026_07;
#else
    info->backend_abi = PROGPU_NATIVE_BACKEND_ABI_WGPU_NATIVE_2024_05;
#endif
    info->capabilities =
        PROGPU_NATIVE_CAPABILITY_SOLID_RECT_BATCH |
        PROGPU_NATIVE_CAPABILITY_SHARED_VECTOR_SHADER |
        PROGPU_NATIVE_CAPABILITY_EXTERNAL_TARGET |
        PROGPU_NATIVE_CAPABILITY_INDEXED_ANALYTIC_BATCH |
        PROGPU_NATIVE_CAPABILITY_AFFINE_2D |
        PROGPU_NATIVE_CAPABILITY_INDEXED_GEOMETRY_BATCH |
        PROGPU_NATIVE_CAPABILITY_DEVICE_STROKES |
        PROGPU_NATIVE_CAPABILITY_BEZIER_STROKES |
        PROGPU_NATIVE_CAPABILITY_STROKE_CAPS |
        PROGPU_NATIVE_CAPABILITY_CONNECTED_STROKES |
        PROGPU_NATIVE_CAPABILITY_SPLINE_STROKES |
        PROGPU_NATIVE_CAPABILITY_DASHED_STROKES |
        PROGPU_NATIVE_CAPABILITY_RETAINED_GEOMETRY_REPLAY |
        PROGPU_NATIVE_CAPABILITY_PATH_FILL_ATLAS |
        PROGPU_NATIVE_CAPABILITY_POSITIONED_GLYPH_ATLAS |
        PROGPU_NATIVE_CAPABILITY_RESIZABLE_ATLASES |
        PROGPU_NATIVE_CAPABILITY_RETAINED_RGBA_IMAGE |
        PROGPU_NATIVE_CAPABILITY_EXTERNAL_RGBA_VIEW |
        PROGPU_NATIVE_CAPABILITY_EXTERNAL_IMAGE_MASK |
#if !defined(PROGPU_NATIVE_BROWSER)
        PROGPU_NATIVE_CAPABILITY_EXPLICIT_QUEUE_TIMELINE |
#endif
        PROGPU_NATIVE_CAPABILITY_RETAINED_GPU_HIT_TESTING |
        PROGPU_NATIVE_CAPABILITY_FRAME_DRAW_STATE |
        PROGPU_NATIVE_CAPABILITY_GROUP_OPACITY |
        PROGPU_NATIVE_CAPABILITY_COMMON_GROUP_MASK |
        PROGPU_NATIVE_CAPABILITY_ANALYTIC_ROUNDED_GROUP_MASK |
        PROGPU_NATIVE_CAPABILITY_RETAINED_VECTOR_CLIP_CHAIN |
        PROGPU_NATIVE_CAPABILITY_GROUP_GAUSSIAN_BLUR |
        PROGPU_NATIVE_CAPABILITY_GROUP_BOX_BLUR |
        PROGPU_NATIVE_CAPABILITY_GROUP_DROP_SHADOW |
        PROGPU_NATIVE_CAPABILITY_BOUNDED_GROUP_EFFECT_CHAIN |
        PROGPU_NATIVE_CAPABILITY_GROUP_BLEND_MODES |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_SCENE_SNAPSHOTS |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_SCENE_RENDERING |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_RETAINED_BRUSHES |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_RETAINED_TEXT_STYLES |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_COLOR_GLYPH_ATLAS |
        PROGPU_NATIVE_CAPABILITY_DEVICE_LOSS_RECREATION |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_GEOMETRY_BATCH |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_POINT_BATCH |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_VERTEX_MESH |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_STROKE_BATCH |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_LINE_3D_BATCH |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_MESH_3D_BATCH |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_MESH_3D_MATERIALS |
        PROGPU_NATIVE_CAPABILITY_BULK_TEXT_SHAPING |
        PROGPU_NATIVE_CAPABILITY_BULK_TEXT_LAYOUT |
        PROGPU_NATIVE_CAPABILITY_BULK_TEXT_LINE_BREAKING |
        PROGPU_NATIVE_CAPABILITY_BULK_TEXT_BIDI |
        PROGPU_NATIVE_CAPABILITY_BULK_TEXT_PARAGRAPH |
        PROGPU_NATIVE_CAPABILITY_BULK_TEXT_VERTICAL_LAYOUT |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_IMAGE_PATCH_BATCH |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_IMAGE_MIPMAP_SAMPLING |
        PROGPU_NATIVE_CAPABILITY_IMAGE_FRAME_MIPMAP_SAMPLING |
        PROGPU_NATIVE_CAPABILITY_SEMANTIC_VECTOR_CLIP_MASK |
        PROGPU_NATIVE_CAPABILITY_WPF_MIL_CHANNEL |
        PROGPU_NATIVE_CAPABILITY_D3D12_NATIVE |
        PROGPU_NATIVE_CAPABILITY_EXTERNAL_COMMAND_LIST |
        PROGPU_NATIVE_CAPABILITY_XBOX_GDKX_SHIM |
        PROGPU_NATIVE_CAPABILITY_MEMORY_BUDGET_GOVERNANCE |
        PROGPU_NATIVE_CAPABILITY_ZERO_ALLOC_FRAME_MODE |
        PROGPU_NATIVE_CAPABILITY_CUSTOM_RHI_SPI |
        PROGPU_NATIVE_CAPABILITY_HDR_COMPOSITING |
        PROGPU_NATIVE_CAPABILITY_FSR_UPSCALING_OVERLAY |
        PROGPU_NATIVE_CAPABILITY_NV12_P010_VIDEO_IMPORT;
#if defined(PROGPU_NATIVE_BROWSER)
    constexpr char name[] = "ProGPU C++ core renderer / browser WebGPU";
#elif defined(PROGPU_NATIVE_DAWN_ABI)
    constexpr char name[] = "ProGPU C++ core renderer / Dawn provider";
#else
    constexpr char name[] = "ProGPU C++ core renderer / wgpu-native";
#endif
    std::memcpy(info->name, name, sizeof(name));
    return 1U;
}

progpu_native_status progpu_native_scene_validate(
    const void* stream,
    size_t stream_size,
    progpu_native_scene_metrics* metrics) {
    const auto result = progpu::native::scene::validate(stream, stream_size);
    progpu::native::scene::write_metrics(result, metrics);
    return result.status;
}

progpu_native_status progpu_native_engine_create(
    const progpu_native_engine_options* options,
    progpu_native_engine** engine) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *engine = nullptr;
#if defined(PROGPU_NATIVE_DAWN_ABI)
    (void)options;
    return PROGPU_NATIVE_STATUS_UNSUPPORTED;
#else
    if (options == nullptr ||
        options->struct_size < sizeof(progpu_native_engine_options) ||
        options->abi_version != PROGPU_NATIVE_ABI_VERSION ||
        options->backend_abi !=
            PROGPU_NATIVE_BACKEND_ABI_WGPU_NATIVE_2024_05 ||
        options->device == 0U || options->queue == 0U ||
        !valid_engine_flags(options->flags) ||
        texture_format(options->target_format) == WGPUTextureFormat_Undefined) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const progpu::native::webgpu::dispatch webgpu_dispatch{};
    return create_engine(
        nullptr,
        reinterpret_cast<WGPUDevice>(options->device),
        reinterpret_cast<WGPUQueue>(options->queue),
        texture_format(options->target_format),
        options->flags,
        webgpu_dispatch,
        engine);
#endif
}

progpu_native_status progpu_native_engine_recreate(
    const progpu_native_engine* source,
    const progpu_native_engine_options* options,
    progpu_native_engine** replacement) {
    const progpu_native_status validation =
        validate_recreation_source(source, replacement);
    if (validation != PROGPU_NATIVE_STATUS_SUCCESS) {
        return validation;
    }
    const progpu_native_status status =
        progpu_native_engine_create(options, replacement);
    return status == PROGPU_NATIVE_STATUS_SUCCESS
        ? finish_recreation(source, replacement)
        : status;
}

#if defined(PROGPU_NATIVE_DAWN_ABI) && !defined(PROGPU_NATIVE_BROWSER)
static_assert(sizeof(progpu_native_dawn_engine_options) == 72U);

uint32_t progpu_native_dawn_get_adapter_abi_version(void) {
    return PROGPU_NATIVE_DAWN_ADAPTER_ABI_VERSION;
}

progpu_native_status progpu_native_dawn_engine_create(
    const progpu_native_dawn_engine_options* options,
    progpu_native_engine** engine) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *engine = nullptr;
    if (options == nullptr ||
        options->struct_size < sizeof(progpu_native_dawn_engine_options) ||
        options->native_abi_version != PROGPU_NATIVE_ABI_VERSION ||
        options->adapter_abi_version !=
            PROGPU_NATIVE_DAWN_ADAPTER_ABI_VERSION ||
        options->provider_abi_version !=
            PROGPU_NATIVE_DAWN_REQUIRED_PROVIDER_ABI_VERSION ||
        options->reserved != 0U ||
        !valid_engine_flags(options->flags) ||
        options->resolver_context == nullptr ||
        options->resolve_proc == nullptr ||
        options->instance == 0U || options->device == 0U ||
        options->queue == 0U ||
        texture_format(options->target_format) ==
            WGPUTextureFormat_Undefined) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    progpu::native::webgpu::dispatch webgpu_dispatch{};
    if (!webgpu_dispatch.load(
            options->resolver_context,
            options->resolve_proc)) {
        return PROGPU_NATIVE_STATUS_UNSUPPORTED;
    }
    return create_engine(
        reinterpret_cast<WGPUInstance>(options->instance),
        reinterpret_cast<WGPUDevice>(options->device),
        reinterpret_cast<WGPUQueue>(options->queue),
        texture_format(options->target_format),
        options->flags,
        webgpu_dispatch,
        engine);
}

progpu_native_status progpu_native_dawn_engine_recreate(
    const progpu_native_engine* source,
    const progpu_native_dawn_engine_options* options,
    progpu_native_engine** replacement) {
    const progpu_native_status validation =
        validate_recreation_source(source, replacement);
    if (validation != PROGPU_NATIVE_STATUS_SUCCESS) {
        return validation;
    }
    const progpu_native_status status =
        progpu_native_dawn_engine_create(options, replacement);
    return status == PROGPU_NATIVE_STATUS_SUCCESS
        ? finish_recreation(source, replacement)
        : status;
}
#endif

#if defined(PROGPU_NATIVE_BROWSER)
uint32_t progpu_native_browser_get_adapter_abi_version(void) {
    return PROGPU_NATIVE_BROWSER_ADAPTER_ABI_VERSION;
}

progpu_native_status progpu_native_browser_engine_create(
    const progpu_native_browser_engine_options* options,
    progpu_native_engine** engine) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *engine = nullptr;
    if (options == nullptr ||
        options->struct_size < sizeof(progpu_native_browser_engine_options) ||
        options->native_abi_version != PROGPU_NATIVE_ABI_VERSION ||
        options->adapter_abi_version !=
            PROGPU_NATIVE_BROWSER_ADAPTER_ABI_VERSION ||
        options->reserved0 != 0U || options->reserved1 != 0U ||
        (options->flags & ~static_cast<std::uint64_t>(
            PROGPU_NATIVE_ENGINE_GLYPH_RASTER_SHADER_FALLBACK |
            PROGPU_NATIVE_ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING |
            PROGPU_NATIVE_ENGINE_IMAGE_REQUIRE_NATIVE_SAMPLING |
            PROGPU_NATIVE_ENGINE_ORDERED_HIT_QUERIES |
            PROGPU_NATIVE_ENGINE_GROUPS_BEFORE_ROOT_PASS |
            PROGPU_NATIVE_ENGINE_TRUSTED_SCENE_STREAM |
            PROGPU_NATIVE_ENGINE_MEMORY_PROFILE_BROWSER |
            PROGPU_NATIVE_ENGINE_NO_COMPUTE_RASTER_FALLBACK)) != 0U ||
        !valid_engine_flags(options->flags) ||
        options->device == 0U ||
        options->queue == 0U ||
        texture_format(options->target_format) ==
            WGPUTextureFormat_Undefined) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    progpu::native::webgpu::dispatch webgpu_dispatch{};
    if (!webgpu_dispatch.load(nullptr, nullptr)) {
        return PROGPU_NATIVE_STATUS_UNSUPPORTED;
    }
    return create_engine(
        nullptr,
        reinterpret_cast<WGPUDevice>(options->device),
        reinterpret_cast<WGPUQueue>(options->queue),
        texture_format(options->target_format),
        options->flags,
        webgpu_dispatch,
        engine);
}

progpu_native_status progpu_native_browser_engine_recreate(
    const progpu_native_engine* source,
    const progpu_native_browser_engine_options* options,
    progpu_native_engine** replacement) {
    const progpu_native_status validation =
        validate_recreation_source(source, replacement);
    if (validation != PROGPU_NATIVE_STATUS_SUCCESS) {
        return validation;
    }
    const progpu_native_status status =
        progpu_native_browser_engine_create(options, replacement);
    return status == PROGPU_NATIVE_STATUS_SUCCESS
        ? finish_recreation(source, replacement)
        : status;
}
#endif

void progpu_native_engine_destroy(progpu_native_engine* engine) {
    delete engine;
}

progpu_native_status progpu_native_engine_adopt_owner_thread(
    progpu_native_engine* engine) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::thread::id owner = std::this_thread::get_id();
    for (progpu_native_engine* current = engine;
         current != nullptr;
         current = current->semantic_picture_child_engine.get()) {
        current->owner_thread = owner;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_mark_device_lost(
    progpu_native_engine* engine) {
    return progpu::native::recovery::mark_device_lost(engine);
}

progpu_native_status progpu_native_engine_update_scene(
    progpu_native_engine* engine,
    const void* stream,
    size_t stream_size,
    progpu_native_scene_metrics* metrics) {
    return progpu::native::execution::update_scene(
        engine, stream, stream_size, metrics);
}

progpu_native_status progpu_native_engine_update_scene_delta(
    progpu_native_engine* engine,
    const progpu_native_scene_delta* delta,
    progpu_native_scene_metrics* metrics) {
    return progpu::native::execution::update_scene_delta(engine, delta, metrics);
}

progpu_native_status progpu_native_engine_set_scene_budget(
    progpu_native_engine* engine,
    uint64_t bytes) {
    return progpu::native::execution::set_scene_budget(engine, bytes);
}

progpu_native_status progpu_native_engine_release_scene(
    progpu_native_engine* engine,
    uint64_t scene_id) {
    return progpu::native::execution::release_scene(engine, scene_id);
}

progpu_native_status progpu_native_engine_get_scene_store_metrics(
    const progpu_native_engine* engine,
    progpu_native_scene_store_metrics* metrics) {
    return progpu::native::execution::get_scene_store(engine, metrics);
}

progpu_native_status progpu_native_engine_take_upload_counters(
    progpu_native_engine* engine,
    progpu_native_upload_counters* counters) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Upload counters are owner-thread affine.");
    }
    if (counters == nullptr || counters->struct_size < sizeof(progpu_native_upload_counters)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "Upload counters need a complete structure.");
    }
    counters->reserved = 0U;
    counters->uploaded_bytes = engine->upload_counters.uploaded_bytes;
    counters->shifted_bytes = engine->upload_counters.shifted_bytes;
    counters->upload_nanoseconds = engine->upload_counters.upload_nanoseconds;
    counters->shifted_nanoseconds = engine->upload_counters.shifted_nanoseconds;
    counters->counting_nanoseconds = engine->upload_counters.counting_nanoseconds;
    counters->counting_in_encode_nanoseconds =
        engine->upload_counters.counting_in_encode_nanoseconds;
    engine->upload_counters = {};
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_register_glyph_outlines(
    progpu_native_engine* engine,
    const progpu_native_registered_glyph_outline* outlines,
    size_t outline_count,
    const progpu_native_path_segment* segments,
    size_t segment_count) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Glyph outline registration is owner-thread affine.");
    }
    if ((outlines == nullptr && outline_count != 0U) ||
        (segments == nullptr && segment_count != 0U) ||
        outline_count > (1U << 20U) || segment_count > (1U << 24U)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "A glyph outline registration has invalid arrays or exceeds the native safety bound.");
    }
    try {
        using registry = progpu::native::glyph_outline_registry;
        switch (engine->glyph_outlines->add(
            {outlines, outline_count}, {segments, segment_count})) {
            case registry::result::registered:
                break;
            case registry::result::invalid_outline:
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                    "A registered glyph outline has an invalid segment range, segment or bounds.");
            case registry::result::released_face:
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                    "A glyph outline was registered under a face number that was released.");
            case registry::result::other_content:
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                    "A glyph outline key is already registered with other content.");
        }
    } catch (const std::bad_alloc&) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The glyph outlines could not be registered.");
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_release_glyph_face(
    progpu_native_engine* engine,
    uint64_t face) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Glyph outline registration is owner-thread affine.");
    }
    try {
        engine->glyph_outlines->release_face(face);
    } catch (const std::bad_alloc&) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The released glyph face could not be recorded.");
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_bind_scene_external_images(
    progpu_native_engine* engine,
    const progpu_native_scene_external_image_binding* bindings,
    size_t binding_count) {
    return progpu::native::execution::bind_scene_external_images(
        engine, bindings, binding_count);
}

progpu_native_status progpu_native_engine_render(
    progpu_native_engine* engine,
    const progpu_native_frame* frame,
    progpu_native_frame_metrics* metrics) {
    const progpu_native_status status = require_gpu_engine(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    const progpu::native::frame_counter_frame counted(
        *engine->webgpu_dispatch.counters);
    return progpu::native::execution::render_solid(engine, frame, metrics);
}

progpu_native_status progpu_native_engine_render_analytic(
    progpu_native_engine* engine,
    const progpu_native_analytic_frame* frame,
    progpu_native_analytic_frame_metrics* metrics) {
    const progpu_native_status status = require_gpu_engine(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    const progpu::native::frame_counter_frame counted(
        *engine->webgpu_dispatch.counters);
    return progpu::native::execution::render_analytic(engine, frame, metrics);
}

progpu_native_status progpu_native_engine_render_geometry(
    progpu_native_engine* engine,
    const progpu_native_geometry_frame* frame,
    progpu_native_geometry_frame_metrics* metrics) {
    const progpu_native_status status = require_gpu_engine(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    const progpu::native::frame_counter_frame counted(
        *engine->webgpu_dispatch.counters);
    return progpu::native::execution::render_geometry(engine, frame, metrics);
}

progpu_native_status progpu_native_engine_render_paths(
    progpu_native_engine* engine,
    const progpu_native_path_frame* frame,
    progpu_native_path_frame_metrics* metrics) {
    const progpu_native_status status = require_gpu_engine(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    const progpu::native::frame_counter_frame counted(
        *engine->webgpu_dispatch.counters);
    return progpu::native::execution::render_paths(engine, frame, metrics);
}

progpu_native_status progpu_native_engine_render_glyphs(
    progpu_native_engine* engine,
    const progpu_native_glyph_frame* frame,
    progpu_native_glyph_frame_metrics* metrics) {
    const progpu_native_status status = require_gpu_engine(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    const progpu::native::frame_counter_frame counted(
        *engine->webgpu_dispatch.counters);
    return progpu::native::execution::render_glyphs(engine, frame, metrics);
}

progpu_native_status progpu_native_engine_render_image(
    progpu_native_engine* engine,
    const progpu_native_image_frame* frame,
    progpu_native_image_frame_metrics* metrics) {
    const progpu_native_status status = require_gpu_engine(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    const progpu::native::frame_counter_frame counted(
        *engine->webgpu_dispatch.counters);
    return progpu::native::execution::render_image(engine, frame, metrics);
}

progpu_native_status progpu_native_engine_set_present_copy(
    progpu_native_engine* engine,
    uintptr_t source_texture,
    uintptr_t destination_texture) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Present copy scheduling is owner-thread affine.");
    }
    engine->pending_present_copy_source =
        reinterpret_cast<WGPUTexture>(source_texture);
    engine->pending_present_copy_destination =
        reinterpret_cast<WGPUTexture>(destination_texture);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_render_scene(
    progpu_native_engine* engine,
    const progpu_native_scene_frame* frame,
    progpu_native_scene_frame_metrics* metrics) {
    const progpu_native_status status = require_gpu_engine(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    const progpu_native_profiler_hooks* hooks =
        engine->has_profiler_hooks ? &engine->profiler_hooks : nullptr;
    const progpu::rhi::profiler_scope frame_scope(hooks, 0xFF2E86C1U, "ProGPU::RenderScene");
    if (engine->zero_alloc_mode) {
        engine->zero_alloc_ring.begin_frame(engine->frame_counters.frames + 1U);
    }
    const progpu::native::frame_counter_frame counted(
        *engine->webgpu_dispatch.counters);
    engine->begin_semantic_image_frame();
    return progpu::native::execution::render_scene(engine, frame, metrics);
}

progpu_native_status progpu_native_engine_render_scene_borrowed(
    progpu_native_engine* engine,
    const progpu_native_scene_frame* frame,
    const void* stream,
    size_t stream_size,
    progpu_native_scene_metrics* scene_metrics,
    progpu_native_scene_frame_metrics* frame_metrics) {
    const progpu_native_status status = require_gpu_engine(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    const progpu::native::frame_counter_frame counted(
        *engine->webgpu_dispatch.counters);
    if (frame == nullptr || stream == nullptr ||
        stream_size < sizeof(progpu_native_scene_header) ||
        frame->struct_size < offsetof(progpu_native_scene_frame, generation) + sizeof(frame->generation)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The borrowed semantic scene frame or stream pointer is invalid.");
    }
    progpu_native_scene_header header{};
    std::memcpy(&header, stream, sizeof(header));
    if ((header.flags & PROGPU_NATIVE_SCENE_FLAG_GROUP_DELTA) != 0U) {
        return progpu_native_engine_submit_scene_stream(
            engine, frame, stream, stream_size, scene_metrics, frame_metrics);
    }
    const bool trusted_stream =
        (engine->engine_flags & PROGPU_NATIVE_ENGINE_TRUSTED_SCENE_STREAM) != 0U;
    progpu::native::scene::validation_result validation{};
    if (trusted_stream) {
        const bool header_ok =
            header.struct_size >= sizeof(progpu_native_scene_header) &&
            header.struct_size <= stream_size &&
            header.magic == PROGPU_NATIVE_SCENE_STREAM_MAGIC &&
            header.stream_version == PROGPU_NATIVE_SCENE_STREAM_VERSION &&
            header.endian_marker == PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER &&
            header.flags == 0U && header.scene_id != 0U && header.generation != 0U &&
            header.total_size == stream_size &&
            header.total_size <= PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES &&
            header.reserved0 == 0U && header.reserved1 == 0U &&
            header.command_count <= PROGPU_NATIVE_SCENE_MAX_COMMANDS &&
            header.resource_count <= PROGPU_NATIVE_SCENE_MAX_RESOURCES &&
            header.command_stride >= sizeof(progpu_native_scene_command) &&
            header.resource_stride >= sizeof(progpu_native_scene_resource) &&
            (header.command_stride & 7U) == 0U && (header.resource_stride & 7U) == 0U &&
            (header.command_offset & 7U) == 0U && (header.resource_offset & 7U) == 0U &&
            (header.arena_offset & 7U) == 0U &&
            header.command_offset >= header.struct_size &&
            header.resource_offset >= header.struct_size &&
            header.arena_offset >= header.struct_size &&
            static_cast<std::uint64_t>(header.command_offset) +
                static_cast<std::uint64_t>(header.command_count) * header.command_stride <= header.total_size &&
            static_cast<std::uint64_t>(header.resource_offset) +
                static_cast<std::uint64_t>(header.resource_count) * header.resource_stride <= header.total_size &&
            static_cast<std::uint64_t>(header.arena_offset) + header.arena_size <= header.total_size;
        if (!header_ok) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                "The borrowed trusted semantic scene header failed validation.");
        }
        validation.status = PROGPU_NATIVE_STATUS_SUCCESS;
        validation.error = PROGPU_NATIVE_SCENE_VALIDATION_NONE;
        validation.draw_count = header.command_count;
        validation.payload_bytes = header.arena_size;
        validation.header = header;
    } else {
        validation = progpu::native::scene::validate(stream, stream_size);
        progpu::native::scene::write_metrics(validation, scene_metrics);
        if (validation.status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return engine->fail(
                validation.status,
                "The borrowed semantic scene stream failed validation.");
        }
    }

    if (!engine->semantic_scene_snapshot.empty() ||
        engine->semantic_scene_snapshot.capacity() != 0U) {
        std::vector<std::byte>().swap(engine->semantic_scene_snapshot);
    }

    const bool same_generation =
        header.scene_id == engine->semantic_scene_id &&
        header.generation == engine->semantic_scene_generation &&
        engine->semantic_scene_header.total_size == header.total_size &&
        engine->semantic_scene_header.command_count == header.command_count;
    if (!same_generation) {
        const progpu::native::webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
        if (!engine->device_lost) {
            engine->release_semantic_render_bundle();
        }
        auto mix64 = [](std::uint64_t x) noexcept {
            x ^= x >> 33U;
            x *= 0xFF51AFD7ED558CCDULL;
            x ^= x >> 33U;
            x *= 0xC4CEB9FE1A85EC53ULL;
            x ^= x >> 33U;
            return x;
        };
        const std::uint64_t base = mix64(
            header.scene_id ^ mix64(header.generation) ^
            mix64(engine->semantic_resource_scope + 1U));
        if (trusted_stream) {
            progpu::native::semantic::semantic_content_hashes fast_hashes{};
            fast_hashes.brush = mix64(base ^ 0x1111111111111111ULL);
            fast_hashes.text_style = mix64(base ^ 0x2222222222222222ULL);
            fast_hashes.analytic = mix64(base ^ 0x3333333333333333ULL);
            fast_hashes.path = mix64(base ^ 0x4444444444444444ULL);
            fast_hashes.glyph = mix64(base ^ 0x5555555555555555ULL);
            fast_hashes.image = mix64(base ^ 0x6666666666666666ULL);
            fast_hashes.three_d = mix64(base ^ 0x7777777777777777ULL);
            fast_hashes.hit_test = mix64(base ^ 0x8888888888888888ULL);
            engine->semantic_scene_hash = base;
            engine->compiled->hashes = fast_hashes;
        } else {
            engine->semantic_scene_hash = base;
            engine->compiled->hashes = progpu::native::semantic::compute_content_hashes(
                static_cast<const std::byte*>(stream),
                header,
                engine->semantic_resource_scope);
        }
        engine->semantic_scene_id = header.scene_id;
        engine->semantic_scene_generation = header.generation;
        engine->compiled->group_plan_applied = 0U;
        engine->semantic_scene_header = header;
        engine->semantic_scene_metrics = {};
        engine->semantic_scene_metrics.struct_size = sizeof(progpu_native_scene_metrics);
        progpu::native::scene::write_metrics(validation, &engine->semantic_scene_metrics);
    }
    if (scene_metrics != nullptr &&
        scene_metrics->struct_size >= sizeof(progpu_native_scene_metrics)) {
        const std::uint32_t struct_size = scene_metrics->struct_size;
        *scene_metrics = engine->semantic_scene_metrics;
        scene_metrics->struct_size = struct_size;
        if (same_generation) {
            scene_metrics->flags |= PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED;
        }
    }

    struct borrowed_scene_guard final {
        progpu_native_engine* eng;
        ~borrowed_scene_guard() noexcept {
            eng->borrowed_scene_bytes = nullptr;
            eng->borrowed_scene_size = 0U;
        }
    } guard{engine};
    engine->borrowed_scene_bytes = static_cast<const std::byte*>(stream);
    engine->borrowed_scene_size = stream_size;

    progpu_native_scene_frame target{};
    std::memcpy(&target, frame, std::min<std::size_t>(frame->struct_size, sizeof(target)));
    target.scene_id = header.scene_id;
    target.generation = header.generation;
    engine->begin_semantic_image_frame();
    if (!engine->frame_capture_enabled) {
        return progpu::native::execution::render_scene(engine, &target, frame_metrics);
    }

    engine->frame_capture_active_passes.clear();
    struct frame_capture_sink_guard final {
        progpu::native::webgpu::counted::frame_capture_pass_sink* previous;
        explicit frame_capture_sink_guard(
            progpu::native::webgpu::counted::frame_capture_pass_sink* current) noexcept
            : previous(progpu::native::webgpu::counted::active_frame_capture_sink) {
            progpu::native::webgpu::counted::active_frame_capture_sink = current;
        }
        ~frame_capture_sink_guard() noexcept {
            progpu::native::webgpu::counted::active_frame_capture_sink = previous;
        }
    };
    progpu::native::webgpu::counted::frame_capture_pass_sink sink{};
    sink.user_data = engine;
    sink.query_set = engine->frame_capture_query_set;
    sink.on_begin_pass = [](void* ud, bool is_compute, std::string_view label,
                            std::uint32_t& begin_slot, std::uint32_t& end_slot) noexcept -> bool {
        auto* eng = static_cast<progpu_native_engine*>(ud);
        const std::uint32_t idx =
            static_cast<std::uint32_t>(eng->frame_capture_active_passes.size());
        const bool has_ts = eng->frame_capture_query_set != nullptr &&
            progpu::profiler::try_allocate_timestamp_pair(
                idx, eng->frame_capture_max_passes, begin_slot, end_slot);
        progpu::profiler::frame_pass_record rec{};
        rec.pass_index = idx;
        rec.kind = is_compute ? progpu::profiler::frame_pass_kind::compute
                              : progpu::profiler::frame_pass_kind::render;
        rec.parent_pass_index = progpu::profiler::kPgfcNoParentPass;
        rec.begin_timestamp_slot = has_ts ? begin_slot : progpu::profiler::kPgfcNoTimestampSlot;
        rec.end_timestamp_slot = has_ts ? end_slot : progpu::profiler::kPgfcNoTimestampSlot;
        try {
            rec.label = label.empty()
                ? (is_compute ? "ProGPU::ComputePass" : "ProGPU::RenderPass")
                : std::string(label);
            eng->frame_capture_active_passes.push_back(std::move(rec));
        } catch (...) {
            return false;
        }
        return has_ts;
    };
    sink.on_draw = [](void* ud, std::uint32_t primitives) noexcept {
        auto* eng = static_cast<progpu_native_engine*>(ud);
        if (!eng->frame_capture_active_passes.empty()) {
            auto& active = eng->frame_capture_active_passes.back();
            active.draw_calls += 1U;
            active.primitive_count += primitives;
        }
    };
    sink.on_dispatch = [](void* ud, std::uint32_t workgroups) noexcept {
        auto* eng = static_cast<progpu_native_engine*>(ud);
        if (!eng->frame_capture_active_passes.empty()) {
            auto& active = eng->frame_capture_active_passes.back();
            active.dispatch_calls += 1U;
            active.primitive_count += workgroups;
        }
    };

    progpu_native_status render_status = PROGPU_NATIVE_STATUS_SUCCESS;
    {
        const frame_capture_sink_guard sink_guard(&sink);
        render_status = progpu::native::execution::render_scene(engine, &target, frame_metrics);
    }
    if (render_status == PROGPU_NATIVE_STATUS_SUCCESS) {
        progpu_native_gpu_memory_snapshot snap{};
        snap.struct_size = sizeof(snap);
        (void)progpu_native_engine_get_gpu_memory_snapshot(engine, &snap);

        progpu::profiler::frame_memory_budget_policy policy{};
        policy.max_gpu_bytes = engine->frame_capture_options.max_gpu_bytes;
        policy.max_staging_bytes = engine->frame_capture_options.max_staging_bytes;
        policy.suspend_target_bytes = engine->frame_capture_options.suspend_target_bytes;
        policy.max_frame_gpu_duration_ns = engine->frame_capture_options.max_frame_gpu_duration_ns;
        policy.max_overdraw_depth = engine->frame_capture_options.max_overdraw_depth;
        policy.max_mean_overdraw_milli = engine->frame_capture_options.max_mean_overdraw_milli;

        std::vector<std::uint8_t> od_grid;
        std::uint32_t od_w = 0U;
        std::uint32_t od_h = 0U;
        const bool want_overdraw =
            (engine->frame_capture_options.flags & PROGPU_NATIVE_FRAME_CAPTURE_OPT_OVERDRAW) != 0U;
        if (want_overdraw && target.width > 0U && target.height > 0U) {
            std::vector<progpu::profiler::frame_overdraw_box> boxes;
            const auto* raw_bytes = static_cast<const std::uint8_t*>(stream);
            const float scale = (target.dpi_scale > 0.0f) ? target.dpi_scale : 1.0f;
            for (std::uint32_t ci = 0U; ci < header.command_count; ++ci) {
                const std::size_t off =
                    static_cast<std::size_t>(header.command_offset) +
                    static_cast<std::size_t>(ci) * static_cast<std::size_t>(header.command_stride);
                if (off + sizeof(progpu_native_scene_command) > stream_size) {
                    break;
                }
                progpu_native_scene_command cmd{};
                std::memcpy(&cmd, raw_bytes + off, sizeof(cmd));
                if (cmd.kind < 16U || cmd.bounds_width <= 0.0f || cmd.bounds_height <= 0.0f) {
                    continue;
                }
                const float x0 = std::clamp(cmd.bounds_x * scale, 0.0f, static_cast<float>(target.width));
                const float y0 = std::clamp(cmd.bounds_y * scale, 0.0f, static_cast<float>(target.height));
                const float x1 = std::clamp((cmd.bounds_x + cmd.bounds_width) * scale, 0.0f, static_cast<float>(target.width));
                const float y1 = std::clamp((cmd.bounds_y + cmd.bounds_height) * scale, 0.0f, static_cast<float>(target.height));
                const std::uint32_t min_x = static_cast<std::uint32_t>(std::floor(x0));
                const std::uint32_t min_y = static_cast<std::uint32_t>(std::floor(y0));
                const std::uint32_t max_x = static_cast<std::uint32_t>(std::ceil(x1));
                const std::uint32_t max_y = static_cast<std::uint32_t>(std::ceil(y1));
                if (max_x > min_x && max_y > min_y) {
                    boxes.push_back({min_x, min_y, max_x, max_y, 1U, 0U, 1U, 0U});
                }
            }
            if (!boxes.empty() &&
                progpu::profiler::rasterize_overdraw_grid(
                    target.width, target.height, boxes.data(), boxes.size(), od_grid)) {
                od_w = target.width;
                od_h = target.height;
            }
        }
        const auto od_stats = progpu::profiler::summarize_overdraw_grid(
            od_w, od_h, od_grid.data(), od_grid.size());
        const std::uint64_t total_owned = snap.owned_buffer_bytes + snap.owned_texture_bytes;
        engine->frame_capture_peak_gpu_bytes =
            std::max(engine->frame_capture_peak_gpu_bytes, total_owned);
        const std::uint64_t staging_bytes =
            engine->webgpu_dispatch.counters != nullptr
                ? (engine->webgpu_dispatch.counters->current.buffer_upload_bytes +
                   engine->webgpu_dispatch.counters->current.texture_upload_bytes)
                : 0ULL;
        progpu::profiler::frame_memory_budget_record mem{};
        (void)progpu::profiler::evaluate_memory_budget(
            policy,
            snap.owned_buffer_bytes,
            snap.owned_texture_bytes,
            staging_bytes,
            engine->frame_capture_peak_gpu_bytes,
            snap.owned_buffer_count,
            snap.owned_texture_count,
            0ULL,
            od_stats,
            1.0f,
            mem);

        progpu::profiler::frame_graph_capture draft{};
        draft.frame_index = engine->webgpu_dispatch.counters != nullptr
            ? (engine->webgpu_dispatch.counters->frames + 1ULL)
            : header.generation;
        draft.viewport_width = target.width;
        draft.viewport_height = target.height;
        draft.dpi_scale = target.dpi_scale;
        draft.target_format = static_cast<std::uint32_t>(engine->target_format);
        draft.flags = progpu::profiler::kCaptureFlagHasCommandStream;
        if (!od_grid.empty()) {
            draft.flags |= progpu::profiler::kCaptureFlagHasOverdraw;
        }
        if (engine->frame_capture_options.text_proof_digest != 0ULL &&
            engine->frame_capture_options.geometry_proof_digest != 0ULL) {
            draft.flags |= progpu::profiler::kCaptureFlagHasFormalAttestation;
        }
        draft.passes = engine->frame_capture_active_passes;
        draft.memory_budget = mem;
        const auto* raw_stream = static_cast<const std::uint8_t*>(stream);
        draft.command_stream.assign(raw_stream, raw_stream + stream_size);
        draft.overdraw_width = od_w;
        draft.overdraw_height = od_h;
        draft.overdraw_grid = std::move(od_grid);
        draft.trailer.text_proof_digest = engine->frame_capture_options.text_proof_digest;
        draft.trailer.geometry_proof_digest = engine->frame_capture_options.geometry_proof_digest;
        draft.trailer.gate_flags = 0U;
        if (mem.is_within_budget()) {
            draft.trailer.gate_flags |= progpu::profiler::kReplayGateFlagMemoryBudgetPassed;
        }
        if (draft.trailer.text_proof_digest != 0ULL) {
            draft.trailer.gate_flags |= progpu::profiler::kReplayGateFlagTextProofAttested;
        }
        if (draft.trailer.geometry_proof_digest != 0ULL) {
            draft.trailer.gate_flags |= progpu::profiler::kReplayGateFlagGeometryProofAttested;
        }
        if (progpu::profiler::encode_pgfc(draft, engine->frame_capture_last_bytes) &&
            progpu::profiler::decode_pgfc(
                engine->frame_capture_last_bytes.data(),
                engine->frame_capture_last_bytes.size(),
                engine->frame_capture_last)) {
            engine->frame_capture_has_result = true;
        }
    }
    return render_status;
}

progpu_native_status progpu_native_engine_render_scene_bands_borrowed(
    progpu_native_engine* engine,
    const progpu_native_scene_frame* frame,
    const progpu_native_scene_band* bands,
    size_t band_count,
    progpu_native_scene_metrics* scene_metrics,
    progpu_native_scene_frame_metrics* frame_metrics) {
    const progpu_native_status status = require_gpu_engine(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    if (frame == nullptr ||
        frame->struct_size < offsetof(progpu_native_scene_frame, generation) + sizeof(frame->generation) ||
        frame->width == 0U || frame->height == 0U ||
        !std::isfinite(frame->dpi_scale) || frame->dpi_scale <= 0.0F ||
        (band_count > 0U && bands == nullptr)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The multi-band scene frame or bands pointer is invalid.");
    }
    // Atomic preflight validation across all bands before executing any GPU work.
    for (size_t i = 0U; i < band_count; ++i) {
        const auto& band = bands[i];
        if (band.struct_size < sizeof(progpu_native_scene_band) ||
            band.flags != 0U ||
            band.y0 >= band.y1 ||
            band.y1 > frame->height ||
            band.stream == nullptr ||
            band.stream_size < sizeof(progpu_native_scene_header)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                "A multi-band scene descriptor is invalid or out of bounds.");
        }
    }
    progpu_native_scene_metrics total_scene{};
    total_scene.struct_size = sizeof(progpu_native_scene_metrics);
    progpu_native_scene_frame_metrics total_frame{};
    total_frame.struct_size = sizeof(progpu_native_scene_frame_metrics);

    const float inv_scale = 1.0F / frame->dpi_scale;
    const float logical_w = static_cast<float>(frame->width) * inv_scale;
    for (size_t i = 0U; i < band_count; ++i) {
        const auto& band = bands[i];
        progpu_native_scene_frame band_frame{};
        std::memcpy(&band_frame, frame, std::min<std::size_t>(frame->struct_size, sizeof(band_frame)));
        band_frame.struct_size = sizeof(band_frame);
        band_frame.flags |=
            PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET |
            PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT |
            PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED;
        band_frame.damage_x = 0.0F;
        band_frame.damage_y = static_cast<float>(band.y0) * inv_scale;
        band_frame.damage_width = logical_w;
        band_frame.damage_height = static_cast<float>(band.y1 - band.y0) * inv_scale;
        if (band.scene_id != 0U) {
            band_frame.scene_id = band.scene_id;
        }
        if (band.generation != 0U) {
            band_frame.generation = band.generation;
        }
        progpu_native_scene_metrics cur_scene{};
        cur_scene.struct_size = sizeof(cur_scene);
        progpu_native_scene_frame_metrics cur_frame{};
        cur_frame.struct_size = sizeof(cur_frame);
        const progpu_native_status band_status = progpu_native_engine_render_scene_borrowed(
            engine,
            &band_frame,
            band.stream,
            band.stream_size,
            &cur_scene,
            &cur_frame);
        if (band_status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return band_status;
        }
        total_scene.scene_id = cur_scene.scene_id;
        total_scene.generation = cur_scene.generation;
        total_scene.command_count += cur_scene.command_count;
        total_scene.resource_count += cur_scene.resource_count;
        total_scene.draw_count += cur_scene.draw_count;
        total_scene.payload_bytes += cur_scene.payload_bytes;
        total_scene.flags |= cur_scene.flags;
        total_frame.command_count += cur_frame.command_count;
        total_frame.draw_call_count += cur_frame.draw_call_count;
        total_frame.family_switch_count += cur_frame.family_switch_count;
        total_frame.submission_count += cur_frame.submission_count;
        total_frame.vertex_upload_bytes += cur_frame.vertex_upload_bytes;
        total_frame.index_upload_bytes += cur_frame.index_upload_bytes;
        total_frame.texture_upload_bytes += cur_frame.texture_upload_bytes;
        total_frame.uniform_upload_bytes += cur_frame.uniform_upload_bytes;
        total_frame.coverage_staging_bytes += cur_frame.coverage_staging_bytes;
        total_frame.payload_hash ^= cur_frame.payload_hash;
        total_frame.brush_upload_bytes += cur_frame.brush_upload_bytes;
        total_frame.gradient_stop_upload_bytes += cur_frame.gradient_stop_upload_bytes;
        total_frame.text_style_upload_bytes += cur_frame.text_style_upload_bytes;
        total_frame.color_glyph_upload_bytes += cur_frame.color_glyph_upload_bytes;
        total_frame.cpu_preflight_nanoseconds += cur_frame.cpu_preflight_nanoseconds;
        total_frame.cpu_resource_nanoseconds += cur_frame.cpu_resource_nanoseconds;
        total_frame.cpu_encode_nanoseconds += cur_frame.cpu_encode_nanoseconds;
        total_frame.cpu_flush_nanoseconds += cur_frame.cpu_flush_nanoseconds;
        total_frame.cpu_finalize_nanoseconds += cur_frame.cpu_finalize_nanoseconds;
        total_frame.cpu_total_nanoseconds += cur_frame.cpu_total_nanoseconds;
    }
    if (scene_metrics != nullptr &&
        scene_metrics->struct_size >= sizeof(progpu_native_scene_metrics)) {
        const std::uint32_t out_size = scene_metrics->struct_size;
        *scene_metrics = total_scene;
        scene_metrics->struct_size = out_size;
    }
    if (frame_metrics != nullptr &&
        frame_metrics->struct_size >= offsetof(progpu_native_scene_frame_metrics, payload_hash) + sizeof(std::uint64_t)) {
        const std::uint32_t out_size = frame_metrics->struct_size;
        std::memcpy(frame_metrics, &total_frame, std::min<std::size_t>(out_size, sizeof(total_frame)));
        frame_metrics->struct_size = out_size;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_trim_memory(
    progpu_native_engine* engine) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Engine memory trimming is owner-thread affine.");
    }
    if (engine->device_lost) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_DEVICE_LOST,
            "Memory trimming is not valid on a lost device.");
    }
    engine->trim_memory();
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_set_memory_budget(
    progpu_native_engine* engine,
    const progpu_native_memory_budget_options* options) {
    if (engine == nullptr || !progpu::rhi::is_valid_memory_budget(options)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Memory budget configuration is owner-thread affine.");
    }
    engine->memory_budget = *options;
    engine->memory_budget.struct_size = sizeof(progpu_native_memory_budget_options);
    if (options->max_gpu_bytes > 0U && !engine->device_lost) {
        progpu_native_gpu_memory_snapshot snap{};
        snap.struct_size = sizeof(snap);
        if (progpu_native_engine_get_gpu_memory_snapshot(engine, &snap) ==
                PROGPU_NATIVE_STATUS_SUCCESS &&
            snap.owned_buffer_bytes + snap.owned_texture_bytes > options->max_gpu_bytes) {
            engine->trim_memory();
        }
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_memory_budget(
    const progpu_native_engine* engine,
    progpu_native_memory_budget_options* options) {
    if (engine == nullptr || options == nullptr ||
        options->struct_size < sizeof(progpu_native_memory_budget_options)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return PROGPU_NATIVE_STATUS_WRONG_THREAD;
    }
    const std::uint32_t out_size = options->struct_size;
    *options = engine->memory_budget;
    options->struct_size = out_size;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_trim_for_suspend(
    progpu_native_engine* engine,
    uint64_t* freed_bytes) {
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Suspend trimming is owner-thread affine.");
    }
    if (engine->device_lost) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_DEVICE_LOST,
            "Suspend trimming is not valid on a lost device.");
    }
    const progpu_native_profiler_hooks* hooks =
        engine->has_profiler_hooks ? &engine->profiler_hooks : nullptr;
    const progpu::rhi::profiler_scope scope(hooks, 0xFFE67E22U, "ProGPU::TrimForSuspend");

    std::uint64_t before_bytes = 0U;
    progpu_native_gpu_memory_snapshot snap_before{};
    snap_before.struct_size = sizeof(snap_before);
    if (progpu_native_engine_get_gpu_memory_snapshot(engine, &snap_before) ==
        PROGPU_NATIVE_STATUS_SUCCESS) {
        before_bytes = snap_before.owned_buffer_bytes + snap_before.owned_texture_bytes;
    }

    engine->trim_memory();
    const std::uint64_t ring_freed = engine->zero_alloc_ring.trim_keep_slots();

    std::uint64_t after_bytes = 0U;
    progpu_native_gpu_memory_snapshot snap_after{};
    snap_after.struct_size = sizeof(snap_after);
    if (progpu_native_engine_get_gpu_memory_snapshot(engine, &snap_after) ==
        PROGPU_NATIVE_STATUS_SUCCESS) {
        after_bytes = snap_after.owned_buffer_bytes + snap_after.owned_texture_bytes;
    }
    const std::uint64_t gpu_freed = before_bytes > after_bytes ? (before_bytes - after_bytes) : 0U;
    if (freed_bytes != nullptr) {
        *freed_bytes = gpu_freed + ring_freed;
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_set_zero_alloc_mode(
    progpu_native_engine* engine,
    uint8_t enabled,
    uint64_t ring_capacity_bytes) {
    if (engine == nullptr || enabled > 1U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Zero-allocation frame mode is owner-thread affine.");
    }
    if (enabled == 0U) {
        engine->zero_alloc_mode = false;
        engine->zero_alloc_ring.trim_keep_slots();
        engine->last_error.clear();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    const std::uint64_t per_slot = ring_capacity_bytes == 0U
        ? progpu::rhi::kDefaultRingBytesPerFrame
        : std::max<std::uint64_t>(
              progpu::rhi::kMinUploadAlignment,
              ring_capacity_bytes / progpu::rhi::kMaxFramesInFlight);
    if (!engine->zero_alloc_ring.configure(progpu::rhi::kMaxFramesInFlight, per_slot)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "Failed to pre-allocate zero-allocation frame ring buffers.");
    }
    engine->zero_alloc_mode = true;
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_frame_alloc_stats(
    const progpu_native_engine* engine,
    progpu_native_frame_alloc_stats* stats) {
    if (engine == nullptr || stats == nullptr ||
        stats->struct_size < sizeof(progpu_native_frame_alloc_stats)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return PROGPU_NATIVE_STATUS_WRONG_THREAD;
    }
    const std::uint32_t out_size = stats->struct_size;
    *stats = {};
    stats->struct_size = out_size;
    stats->zero_alloc_enabled = engine->zero_alloc_mode ? 1U : 0U;
    stats->steady_state_frames = engine->zero_alloc_ring.steady_state_frames();
    stats->heap_allocs_last_frame = engine->zero_alloc_ring.heap_allocs_last_frame();
    stats->heap_allocs_total = engine->zero_alloc_ring.heap_allocs_total();
    stats->ring_buffer_capacity_bytes = engine->zero_alloc_ring.total_capacity_bytes();
    stats->ring_buffer_peak_bytes = engine->zero_alloc_ring.peak_used_bytes();
    stats->ring_slot_count = engine->zero_alloc_ring.slot_count();
    stats->active_ring_slot = engine->zero_alloc_ring.active_slot();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_set_profiler_hooks(
    progpu_native_engine* engine,
    const progpu_native_profiler_hooks* hooks) {
    if (engine == nullptr || !progpu::rhi::is_valid_profiler_hooks(hooks)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Profiler hook registration is owner-thread affine.");
    }
    if (hooks == nullptr) {
        engine->profiler_hooks = {};
        engine->has_profiler_hooks = false;
    } else {
        engine->profiler_hooks = *hooks;
        engine->has_profiler_hooks = hooks->backend != PROGPU_NATIVE_PROFILER_NONE;
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_set_hdr_options(
    progpu_native_engine* engine,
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
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "HDR configuration is owner-thread affine.");
    }
    engine->hdr_options = *options;
    engine->hdr_options.struct_size = sizeof(progpu_native_hdr_options);
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_hdr_options(
    const progpu_native_engine* engine,
    progpu_native_hdr_options* options) {
    if (engine == nullptr || options == nullptr ||
        options->struct_size < sizeof(progpu_native_hdr_options)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return PROGPU_NATIVE_STATUS_WRONG_THREAD;
    }
    const std::uint32_t out_size = options->struct_size;
    *options = engine->hdr_options;
    options->struct_size = out_size;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_set_upscale_options(
    progpu_native_engine* engine,
    const progpu_native_upscale_options* options) {
    if (engine == nullptr || options == nullptr ||
        options->struct_size < sizeof(progpu_native_upscale_options) ||
        options->mode > PROGPU_NATIVE_FSR_MODE_FRAME_GEN_HUDLESS ||
        !std::isfinite(options->reactive_mask_strength) ||
        options->reactive_mask_strength < 0.0F || options->reactive_mask_strength > 1.0F) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Upscale configuration is owner-thread affine.");
    }
    engine->upscale_options = *options;
    engine->upscale_options.struct_size = sizeof(progpu_native_upscale_options);
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_upscale_options(
    const progpu_native_engine* engine,
    progpu_native_upscale_options* options) {
    if (engine == nullptr || options == nullptr ||
        options->struct_size < sizeof(progpu_native_upscale_options)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return PROGPU_NATIVE_STATUS_WRONG_THREAD;
    }
    const std::uint32_t out_size = options->struct_size;
    *options = engine->upscale_options;
    options->struct_size = out_size;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_set_color_vision_options(
    progpu_native_engine* engine,
    const progpu_native_color_vision_options* options) {
    if (engine == nullptr || options == nullptr ||
        options->struct_size < sizeof(progpu_native_color_vision_options) ||
        options->mode > PROGPU_NATIVE_COLOR_VISION_ACHROMATOPSIA ||
        options->simulate > 1U ||
        !std::isfinite(options->severity) ||
        options->severity < 0.0F || options->severity > 1.0F) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Color-vision accessibility configuration is owner-thread affine.");
    }
    engine->color_vision_options = *options;
    engine->color_vision_options.struct_size = sizeof(progpu_native_color_vision_options);
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_color_vision_options(
    const progpu_native_engine* engine,
    progpu_native_color_vision_options* options) {
    if (engine == nullptr || options == nullptr ||
        options->struct_size < sizeof(progpu_native_color_vision_options)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return PROGPU_NATIVE_STATUS_WRONG_THREAD;
    }
    const std::uint32_t out_size = options->struct_size;
    *options = engine->color_vision_options;
    options->struct_size = out_size;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_apply_group_delta(
    progpu_native_engine* engine,
    const void* delta,
    size_t delta_size,
    progpu_native_group_delta_metrics* metrics) {
    if (engine == nullptr || (delta == nullptr && delta_size != 0U) ||
        (metrics != nullptr && metrics->struct_size < sizeof(progpu_native_group_delta_metrics))) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(PROGPU_NATIVE_STATUS_WRONG_THREAD, "Group deltas are owner-thread affine.");
    }
    const std::span bytes(static_cast<const std::byte*>(delta), delta_size);
    progpu_native_scene_header header{};
    if (delta_size >= sizeof(header)) {
        std::memcpy(&header, delta, sizeof(header));
    }
    try {
        auto& tree = engine->group_trees[header.scene_id];
        // The fragments of a delta with many contents are checked and hashed on the
        // engine's worker threads (step 18 of stage 2).
        auto* pool = engine->group_worker_pool();
        const auto result = pool == nullptr
            ? tree.apply(bytes)
            : tree.apply(
                  bytes,
                  [pool](std::size_t count, auto&& cost, auto&& job) { pool->run(count, cost, job); },
                  progpu_native_engine::group_parallel_bytes);
        if (metrics != nullptr) {
            const std::uint32_t struct_size = metrics->struct_size;
            *metrics = {};
            metrics->struct_size = struct_size;
            metrics->validation_error = result.validation_error;
            metrics->error_record = result.error_record;
            metrics->record_count = result.record_count;
            metrics->group_count = tree.size();
            metrics->content_bytes = tree.content_bytes();
            metrics->contents_replaced = result.contents_replaced;
            metrics->contents_unchanged = result.contents_unchanged;
        }
        if (tree.size() == 0U && result.status != PROGPU_NATIVE_STATUS_SUCCESS) {
            engine->group_trees.erase(header.scene_id);
            engine->release_group_compiled(header.scene_id);
        }
        if (result.status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return engine->fail(result.status, "The group delta was refused; the tree is as it was.");
        }
    } catch (const std::bad_alloc&) {
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The group delta could not be applied.");
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_group(
    progpu_native_engine* engine,
    uint64_t scene_id,
    uint64_t group_id,
    progpu_native_group_info* info) {
    if (engine == nullptr || info == nullptr || info->struct_size < sizeof(progpu_native_group_info)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(PROGPU_NATIVE_STATUS_WRONG_THREAD, "Groups are owner-thread affine.");
    }
    const auto tree = engine->group_trees.find(scene_id);
    const auto* value = tree == engine->group_trees.end() ? nullptr : tree->second.find(group_id);
    if (value == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::uint32_t struct_size = info->struct_size;
    *info = {};
    info->struct_size = struct_size;
    info->index = tree->second.index_of(group_id);
    info->parent_id = value->parent;
    info->child_count = value->children.size();
    info->content_size = value->content.size();
    info->content_hash = value->content_hash;
    info->properties = value->properties;
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_submit_scene_stream(
    progpu_native_engine* engine,
    const progpu_native_scene_frame* frame,
    const void* stream,
    size_t stream_size,
    progpu_native_scene_metrics* scene_metrics,
    progpu_native_scene_frame_metrics* frame_metrics) {
    const progpu_native_status status = require_gpu_engine(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    const progpu::native::frame_counter_frame counted(
        *engine->webgpu_dispatch.counters);
    if (frame == nullptr || frame->struct_size < offsetof(progpu_native_scene_frame, scene_id) ||
        stream == nullptr || stream_size < sizeof(progpu_native_scene_header)) {
        return engine->fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "A submitted scene needs a frame and a stream with its header.");
    }
    progpu_native_scene_header header{};
    std::memcpy(&header, stream, sizeof(header));
    engine->begin_semantic_image_frame();
    if (header.flags == PROGPU_NATIVE_SCENE_FLAG_GROUP_DELTA) {
        // A frame of groups: the delta changes the tree, and the tree is drawn
        // as the scene it flattens to. An unchanged tree keeps its stream, which
        // the update takes as a snapshot hit.
        progpu_native_group_delta_metrics delta_metrics{};
        delta_metrics.struct_size = sizeof(delta_metrics);
        const auto applied = progpu_native_engine_apply_group_delta(engine, stream, stream_size, &delta_metrics);
        if (applied != PROGPU_NATIVE_STATUS_SUCCESS) {
            return applied;
        }
        // A tree whose groups can each be compiled on their own is drawn from them
        // in one root pass (stage 2 of #470); any other is drawn flattened.
        progpu_native_scene_frame target{};
        std::memcpy(&target, frame, std::min<std::size_t>(frame->struct_size, sizeof(target)));
        bool drawn = false;
        // The groups are compiled and drawn here, not through an entry point: the
        // WebGPU procedures of the engine are those of its dispatch (a provider
        // resolves them at run time).
        const progpu::native::webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
        const progpu_native_status rendered = progpu::native::execution::render_group_tree(engine, target,
            header.scene_id, header.generation, delta_metrics.record_count != 0U, scene_metrics, frame_metrics,
            drawn);
        if (rendered != PROGPU_NATIVE_STATUS_SUCCESS || drawn) {
            // The flattened stream no longer follows the tree.
            engine->group_streams.erase(header.scene_id);
            return rendered;
        }
        try {
            auto& flattened = engine->group_streams[header.scene_id];
            if (flattened.empty() || delta_metrics.record_count > delta_metrics.contents_unchanged) {
                flattened = progpu::native::groups::flatten(engine->group_trees.at(header.scene_id),
                    header.scene_id, header.generation, engine->group_identities[header.scene_id]);
            }
            std::memcpy(&header, flattened.data(), sizeof(header));
            const progpu_native_status updated = progpu::native::execution::update_scene(
                engine, flattened.data(), flattened.size(), scene_metrics);
            if (updated != PROGPU_NATIVE_STATUS_SUCCESS) {
                return updated;
            }
        } catch (const std::bad_alloc&) {
            return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The groups could not be flattened.");
        }
    } else {
        const progpu_native_status updated =
            progpu::native::execution::update_scene(engine, stream, stream_size, scene_metrics);
        if (updated != PROGPU_NATIVE_STATUS_SUCCESS) {
            return updated;
        }
    }
    progpu_native_scene_frame target{};
    std::memcpy(&target, frame, std::min<std::size_t>(frame->struct_size, sizeof(target)));
    target.scene_id = header.scene_id;
    target.generation = header.generation;
    return progpu::native::execution::render_scene(engine, &target, frame_metrics);
}

progpu_native_status progpu_native_engine_get_last_submission(
    progpu_native_engine* engine,
    std::uint64_t* submission_index) {
    if (engine == nullptr || submission_index == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "The native renderer submission timeline must be queried from its owner thread.");
    }
    if (engine->device_lost) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_DEVICE_LOST,
            "Submission tokens from the lost native device are invalid.");
    }
    *submission_index = engine->last_submission_index;
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_cache_raster_limits(
    progpu_native_engine* engine, progpu_native_cache_raster_limits* output) {
    if (engine == nullptr || output == nullptr ||
        reinterpret_cast<std::uintptr_t>(output) % alignof(progpu_native_cache_raster_limits) != 0U ||
        output->struct_size != sizeof(*output) || output->version != 1U)
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    if (!engine->is_owner_thread())
        return engine->fail(PROGPU_NATIVE_STATUS_WRONG_THREAD, "Cache raster limits require the native owner thread.");
    if (engine->device_lost)
        return engine->fail(PROGPU_NATIVE_STATUS_DEVICE_LOST, "Cache raster limits belong to a lost device.");
    const progpu::native::webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
#if defined(PROGPU_NATIVE_DAWN_ABI)
    WGPULimits limits = WGPU_LIMITS_INIT;
    if (wgpuDeviceGetLimits(engine->device, &limits) != WGPUStatus_Success)
        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED, "The actual device did not publish texture limits.");
#else
    WGPUSupportedLimits supported{};
    if (!wgpuDeviceGetLimits(engine->device, &supported))
        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED, "The actual device did not publish texture limits.");
    const auto& limits = supported.limits;
#endif
    if (limits.maxTextureDimension2D == 0U || limits.maxTextureDimension2D == UINT32_MAX)
        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED, "The actual device texture limit is unavailable.");
    const progpu_native_cache_raster_limits result{
        sizeof(progpu_native_cache_raster_limits), 1U,
        limits.maxTextureDimension2D, limits.maxTextureDimension2D};
    *output = result;
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_gpu_memory_snapshot(
    progpu_native_engine* engine,
    progpu_native_gpu_memory_snapshot* snapshot) {
    if (engine == nullptr || snapshot == nullptr || snapshot->struct_size != sizeof(*snapshot))
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    if (!engine->is_owner_thread())
        return engine->fail(PROGPU_NATIVE_STATUS_WRONG_THREAD, "Native GPU memory must be queried on the owner thread.");
    if (engine->device_lost)
        return engine->fail(PROGPU_NATIVE_STATUS_DEVICE_LOST, "The native GPU memory inventory belongs to a lost device.");
    const progpu::native::webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
    try {
        const auto result = progpu::native::collect_memory(*engine);
        *snapshot = result;
        engine->last_error.clear();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "Native GPU memory inventory allocation failed.");
    } catch (...) {
        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Native GPU memory inventory failed.");
    }
}

progpu_native_status progpu_native_engine_get_memory_census(
    progpu_native_engine* engine,
    progpu_native_memory_census* census) {
    if (engine == nullptr || census == nullptr || census->struct_size != sizeof(*census))
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    if (!engine->is_owner_thread())
        return engine->fail(PROGPU_NATIVE_STATUS_WRONG_THREAD, "The native memory census must be taken on the owner thread.");
    if (engine->device_lost)
        return engine->fail(PROGPU_NATIVE_STATUS_DEVICE_LOST, "The native memory census belongs to a lost device.");
    const progpu::native::webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
    // Raster work whose submissions have completed is released first: the
    // census counts what the GPU may still read.
    engine->poll_raster_retirement();
    try {
        *census = progpu::native::collect_census(*engine);
        engine->last_error.clear();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The native memory census could not allocate.");
    } catch (...) {
        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "The native memory census failed.");
    }
}

progpu_native_status progpu_native_engine_get_layer_metrics(
    progpu_native_engine* engine,
    progpu_native_layer_metrics* metrics) {
    const progpu::native::webgpu::dispatch_scope dispatch_scope(
        engine == nullptr ? nullptr : &engine->webgpu_dispatch);
    constexpr std::uint32_t legacy_size =
        offsetof(progpu_native_layer_metrics, mask_kind);
    if (engine == nullptr || metrics == nullptr ||
        metrics->struct_size < legacy_size) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "The native renderer layer metrics must be queried from its owner thread.");
    }
    const std::uint32_t requested_size = metrics->struct_size;
    std::memcpy(
        metrics,
        &engine->last_layer_metrics,
        std::min<std::size_t>(
            requested_size,
            sizeof(progpu_native_layer_metrics)));
    metrics->struct_size = sizeof(progpu_native_layer_metrics);
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_read_frame_counters(
    progpu_native_engine* engine,
    progpu_native_frame_counters* counters) {
    constexpr std::uint32_t minimum_size =
        offsetof(progpu_native_frame_counters, groups_reencoded);
    if (engine == nullptr || counters == nullptr ||
        counters->struct_size < minimum_size) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "The native renderer frame counters must be read from its owner thread.");
    }
    const auto& source = engine->frame_counters;
    const auto& frame = source.last;
    progpu_native_frame_counters result{};
    result.struct_size = sizeof(progpu_native_frame_counters);
    result.frame_index = source.frames;
    result.render_pipelines_created = frame.render_pipelines_created;
    result.compute_pipelines_created = frame.compute_pipelines_created;
    result.pipeline_create_nanoseconds = frame.pipeline_create_nanoseconds;
    result.shader_modules_created = frame.shader_modules_created;
    result.shader_module_create_nanoseconds = frame.shader_module_create_nanoseconds;
    result.render_pipelines_total = source.render_pipelines_total;
    result.compute_pipelines_total = source.compute_pipelines_total;
    result.shader_modules_total = source.shader_modules_total;
    result.buffer_upload_bytes = frame.buffer_upload_bytes;
    result.buffer_write_count = frame.buffer_write_count;
    result.texture_upload_bytes = frame.texture_upload_bytes;
    result.texture_write_count = frame.texture_write_count;
    result.render_pass_count = frame.render_pass_count;
    result.compute_pass_count = frame.compute_pass_count;
    result.draw_call_count = frame.draw_call_count;
    result.dispatch_count = frame.dispatch_count;
    result.render_bundles_replayed = frame.render_bundles_replayed;
    result.render_bundles_encoded = frame.render_bundles_encoded;
    result.submit_count = frame.submit_count;
    result.encode_nanoseconds = frame.encode_nanoseconds;
    result.glyphs_rasterized = frame.glyphs_rasterized;
    result.glyph_atlas_pages =
        (engine->glyph_atlas_texture != nullptr ? 1U : 0U) +
        (engine->color_glyph_atlas_texture != nullptr ? 1U : 0U);
    result.glyph_atlas_evictions = frame.glyph_atlas_evictions;
    result.glyph_atlas_growths = frame.glyph_atlas_growths;
    result.prewarm_waits = frame.prewarm_waits;
    result.prewarm_wait_nanoseconds = frame.prewarm_wait_nanoseconds;
    const std::uint32_t written = std::min<std::uint32_t>(
        counters->struct_size,
        static_cast<std::uint32_t>(sizeof(progpu_native_frame_counters)));
    std::memcpy(counters, &result, written);
    counters->struct_size = written;
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_write_pipeline_record(
    progpu_native_engine* engine,
    void* buffer,
    size_t capacity,
    size_t* written) {
    if (written == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *written = 0U;
    const auto status = check_record_owner(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    const auto identity = record_identity(*engine);
    const auto keys = engine->pipelines.used();
    const std::size_t size = progpu::native::pipeline_record::write({}, identity, keys);
    *written = size;
    if (buffer == nullptr || capacity < size) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    (void)progpu::native::pipeline_record::write(
        std::span(static_cast<std::byte*>(buffer), capacity), identity, keys);
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_read_pipeline_record(
    progpu_native_engine* engine,
    const void* bytes,
    size_t length) {
    const auto status = check_record_owner(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    if (bytes == nullptr && length != 0U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        const auto keys = progpu::native::pipeline_record::read(
            std::span(static_cast<const std::byte*>(bytes), length), record_identity(*engine));
        if (!engine->pipelines.set_requested(keys)) {
            return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The pipeline record could not be stored.");
        }
    } catch (const std::bad_alloc&) {
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The pipeline record could not be read.");
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_pipeline_record_info(
    progpu_native_engine* engine,
    progpu_native_pipeline_record_info* info) {
    if (info == nullptr || info->struct_size < sizeof(progpu_native_pipeline_record_info)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const auto status = check_record_owner(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    info->struct_size = sizeof(progpu_native_pipeline_record_info);
    info->reserved = 0U;
    info->used_keys = engine->pipelines.used().size();
    info->stored_keys = engine->pipelines.requested().size();
    info->reused_pipelines = engine->pipelines.reused();
    info->key_mismatches = engine->pipelines.mismatches();
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_prewarm(progpu_native_engine* engine) {
    const auto status = check_record_owner(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    auto* store = engine->webgpu_dispatch.store;
    if (store == nullptr || engine->device_lost) {
        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED, "The engine has no pipeline store to prewarm.");
    }
    try {
        // The record's keys, or the common set; each family and recipe once.
        std::vector<progpu::native::pipeline_key> keys;
        const auto requested = engine->pipelines.requested();
        const auto source = requested.empty()
            ? progpu::native::execution::common_prewarm_keys()
            : std::vector<progpu::native::pipeline_key>(requested.begin(), requested.end());
        for (const auto& key : source) {
            if (std::none_of(keys.begin(), keys.end(), [&](const auto& kept) {
                    return kept.family == key.family && kept.recipe == key.recipe;
                })) {
                keys.push_back(key);
            }
        }
        auto dispatch = engine->webgpu_dispatch;
        dispatch.counters = nullptr;
        dispatch.store = nullptr;
        const auto instance = engine->instance;
        const auto device = engine->device;
        const auto queue = engine->queue;
        const auto format = engine->target_format;
        const auto flags = engine->engine_flags;
        const std::size_t queued = keys.size();
        const bool started = store->start_prewarm(queued, [=, keys = std::move(keys)](progpu::native::device_pipeline_store& owner) {
#if !defined(PROGPU_NATIVE_DAWN_ABI)
            progpu::native::webgpu::process_render_prewarm_thread = true;
#elif !defined(PROGPU_NATIVE_BROWSER)
            progpu::native::webgpu::dawn_prewarm_thread = true;
#endif
            progpu_native_engine* scratch = nullptr;
            if (create_engine(instance, device, queue, format, flags, dispatch, &scratch, nullptr, &owner) !=
                    PROGPU_NATIVE_STATUS_SUCCESS || scratch == nullptr) {
                return;
            }
            for (const auto& key : keys) {
                if (owner.stopping()) {
                    break;
                }
                if (key.variant != 0U && owner.contains(key)) {
                    owner.note_prewarm(false);
                    continue;
                }
                bool made = false;
                {
                    const progpu::native::webgpu::dispatch_scope scope(&scratch->webgpu_dispatch);
                    made = progpu::native::execution::prewarm_family(*scratch, key);
                }
                owner.note_prewarm(made);
            }
            progpu_native_engine_destroy(scratch);
        });
        if (!started && !store->prewarm().running) {
            return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                "The prewarm needs a worker thread, which this platform could not start.");
        }
    } catch (const std::bad_alloc&) {
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The prewarm could not be started.");
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_prewarm_step(
    progpu_native_engine* engine,
    std::uint32_t max_families,
    std::uint32_t* remaining_out) {
    const auto status = check_record_owner(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    auto* store = engine->webgpu_dispatch.store;
    if (store == nullptr || engine->device_lost) {
        if (remaining_out != nullptr) {
            *remaining_out = 0U;
        }
        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED, "The engine has no pipeline store to prewarm.");
    }
    try {
        if (!engine->incremental_prewarm_initialized) {
            engine->incremental_prewarm_keys.clear();
            engine->incremental_prewarm_index = 0U;
            const auto requested = engine->pipelines.requested();
            const auto source = requested.empty()
                ? progpu::native::execution::common_prewarm_keys()
                : std::vector<progpu::native::pipeline_key>(requested.begin(), requested.end());
            for (const auto& key : source) {
                if (std::none_of(engine->incremental_prewarm_keys.begin(), engine->incremental_prewarm_keys.end(),
                        [&](const auto& kept) {
                            return kept.family == key.family && kept.recipe == key.recipe;
                        })) {
                    engine->incremental_prewarm_keys.push_back(key);
                }
            }
            engine->incremental_prewarm_initialized = true;
        }
        const std::uint32_t budget = max_families == 0U ? 1U : max_families;
        auto prewarm_dispatch = engine->webgpu_dispatch;
        prewarm_dispatch.counters = nullptr;
        std::uint32_t built = 0U;
        while (built < budget && engine->incremental_prewarm_index < engine->incremental_prewarm_keys.size()) {
            const auto key = engine->incremental_prewarm_keys[engine->incremental_prewarm_index++];
            if (key.variant != 0U && store->contains(key)) {
                continue;
            }
            const progpu::native::webgpu::dispatch_scope scope(&prewarm_dispatch);
            (void)progpu::native::execution::prewarm_family(*engine, key);
            ++built;
        }
        if (remaining_out != nullptr) {
            const std::size_t left = engine->incremental_prewarm_index < engine->incremental_prewarm_keys.size()
                ? (engine->incremental_prewarm_keys.size() - engine->incremental_prewarm_index)
                : 0U;
            *remaining_out = static_cast<std::uint32_t>(left);
        }
    } catch (const std::bad_alloc&) {
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The incremental prewarm could not allocate keys.");
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_prewarm_status(
    progpu_native_engine* engine,
    progpu_native_prewarm_status* status) {
    if (status == nullptr || status->struct_size < sizeof(progpu_native_prewarm_status)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const auto owner = check_record_owner(engine);
    if (owner != PROGPU_NATIVE_STATUS_SUCCESS) {
        return owner;
    }
    progpu_native_prewarm_status result{};
    result.struct_size = sizeof(result);
    if (auto* store = engine->webgpu_dispatch.store; store != nullptr) {
        const auto prewarm = store->prewarm();
        result.running = prewarm.running ? 1U : 0U;
        result.queued = prewarm.queued;
        result.made = prewarm.made;
        result.skipped = prewarm.skipped;
        result.nanoseconds = prewarm.nanoseconds;
    }
    *status = result;
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_wait_prewarm(progpu_native_engine* engine) {
    const auto status = check_record_owner(engine);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    if (auto* store = engine->webgpu_dispatch.store; store != nullptr) {
        store->wait_prewarm();
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_poll_submission(
    progpu_native_engine* engine,
    std::uint64_t submission_index,
    std::uint8_t wait,
    std::uint8_t* complete) {
    const progpu::native::webgpu::dispatch_scope dispatch_scope(
        engine == nullptr ? nullptr : &engine->webgpu_dispatch);
    if (engine == nullptr || complete == nullptr || wait > 1U ||
        submission_index == 0U ||
        submission_index > engine->last_submission_index) {
        return engine == nullptr
            ? PROGPU_NATIVE_STATUS_INVALID_ARGUMENT
            : engine->fail(
                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                "The native renderer submission token is invalid.");
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "The native renderer submission timeline must be polled from its owner thread.");
    }
    if (engine->device_lost) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_DEVICE_LOST,
            "Submissions from the lost native device cannot be polled.");
    }
    const bool completed = progpu::native::webgpu::poll_submission(
        engine->instance,
        engine->device,
        engine->queue,
        submission_index,
        wait != 0U);
    *complete = completed ? 1U : 0U;
    if (completed && submission_index == engine->last_submission_index) {
        engine->submission_retirement.observe_latest_completion(
            engine->submission_count);
        engine->raster_submissions.clear();
        engine->retire_raster_resources(engine->submission_count);
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

size_t progpu_native_engine_get_last_error(
    const progpu_native_engine* engine,
    char* destination,
    size_t destination_size) {
    if (engine == nullptr) {
        return 0U;
    }
    const std::size_t required = engine->last_error.size() + 1U;
    if (destination != nullptr && destination_size != 0U) {
        const std::size_t copy_size = std::min(
            engine->last_error.size(),
            destination_size - 1U);
        std::memcpy(destination, engine->last_error.data(), copy_size);
        destination[copy_size] = '\0';
    }
    return required;
}

uint32_t progpu_native_adapter_identify_software_driver(
    uint32_t adapter_type,
    const char* adapter_name,
    const char* driver_description,
    uint32_t driver_id) {
    if (adapter_type != static_cast<uint32_t>(PROGPU_NATIVE_ADAPTER_CPU)) {
        return static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_KIND_NONE);
    }
    auto contains_ci = [](const char* haystack, const char* needle) noexcept -> bool {
        if (haystack == nullptr || needle == nullptr || *needle == '\0') {
            return false;
        }
        const std::size_t nlen = std::strlen(needle);
        for (const char* p = haystack; *p != '\0'; ++p) {
            std::size_t i = 0U;
            while (i < nlen && p[i] != '\0') {
                unsigned char a = static_cast<unsigned char>(p[i]);
                unsigned char b = static_cast<unsigned char>(needle[i]);
                if (a >= 'A' && a <= 'Z') a = static_cast<unsigned char>(a + ('a' - 'A'));
                if (b >= 'A' && b <= 'Z') b = static_cast<unsigned char>(b + ('a' - 'A'));
                if (a != b) break;
                ++i;
            }
            if (i == nlen) {
                return true;
            }
        }
        return false;
    };
    if (driver_id == 39U ||
        contains_ci(adapter_name, "vrooom") ||
        contains_ci(driver_description, "vrooom")) {
        return static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_KIND_GOOGLE_VROOOM);
    }
    if (contains_ci(adapter_name, "lavapipe") ||
        contains_ci(adapter_name, "llvmpipe") ||
        contains_ci(driver_description, "lavapipe") ||
        contains_ci(driver_description, "llvmpipe")) {
        return static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_KIND_MESA_LAVAPIPE);
    }
    if (contains_ci(adapter_name, "warp") ||
        contains_ci(adapter_name, "microsoft basic render") ||
        contains_ci(driver_description, "warp") ||
        contains_ci(driver_description, "microsoft basic render")) {
        return static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_KIND_MICROSOFT_WARP);
    }
    if (contains_ci(adapter_name, "swiftshader") ||
        contains_ci(driver_description, "swiftshader")) {
        return static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_KIND_SWIFTSHADER);
    }
    return static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_KIND_OTHER);
}

int32_t progpu_native_adapter_score_candidate(
    uint32_t adapter_type,
    const char* adapter_name,
    const char* driver_description,
    uint32_t driver_id,
    uint8_t force_fallback_adapter,
    uint32_t software_driver_preference) {
    const bool forced = force_fallback_adapter != 0U;
    const uint32_t driver = progpu_native_adapter_identify_software_driver(
        adapter_type,
        adapter_name,
        driver_description,
        driver_id);

    if (forced) {
        if (software_driver_preference ==
                static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_DRIVER_DISALLOW) ||
            adapter_type != static_cast<uint32_t>(PROGPU_NATIVE_ADAPTER_CPU)) {
            return -1;
        }
        if (software_driver_preference ==
            static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_DRIVER_PREFER_VROOOM)) {
            return driver == static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_KIND_GOOGLE_VROOOM)
                ? 100
                : -1;
        }
        if (software_driver_preference ==
            static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_DRIVER_PREFER_LAVAPIPE)) {
            return driver == static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_KIND_MESA_LAVAPIPE)
                ? 100
                : -1;
        }
        switch (driver) {
            case PROGPU_NATIVE_SOFTWARE_KIND_GOOGLE_VROOOM: return 60;
            case PROGPU_NATIVE_SOFTWARE_KIND_MESA_LAVAPIPE: return 50;
            case PROGPU_NATIVE_SOFTWARE_KIND_MICROSOFT_WARP: return 40;
            case PROGPU_NATIVE_SOFTWARE_KIND_SWIFTSHADER: return 30;
            default: return 20;
        }
    }

    if (adapter_type == static_cast<uint32_t>(PROGPU_NATIVE_ADAPTER_CPU)) {
        if (software_driver_preference ==
            static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_DRIVER_DISALLOW)) {
            return -1;
        }
        if (software_driver_preference ==
            static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_DRIVER_PREFER_VROOOM)) {
            return driver == static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_KIND_GOOGLE_VROOOM)
                ? 40
                : 10;
        }
        if (software_driver_preference ==
            static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_DRIVER_PREFER_LAVAPIPE)) {
            return driver == static_cast<uint32_t>(PROGPU_NATIVE_SOFTWARE_KIND_MESA_LAVAPIPE)
                ? 40
                : 10;
        }
        switch (driver) {
            case PROGPU_NATIVE_SOFTWARE_KIND_GOOGLE_VROOOM: return 30;
            case PROGPU_NATIVE_SOFTWARE_KIND_MESA_LAVAPIPE: return 25;
            case PROGPU_NATIVE_SOFTWARE_KIND_MICROSOFT_WARP: return 20;
            case PROGPU_NATIVE_SOFTWARE_KIND_SWIFTSHADER: return 15;
            default: return 10;
        }
    }

    switch (adapter_type) {
        case PROGPU_NATIVE_ADAPTER_DISCRETE_GPU: return 400;
        case PROGPU_NATIVE_ADAPTER_INTEGRATED_GPU: return 300;
        case PROGPU_NATIVE_ADAPTER_VIRTUAL_GPU: return 200;
        default: return 100;
    }
}

size_t progpu_native_adapter_format_software_telemetry(
    uint32_t adapter_type,
    const char* adapter_name,
    const char* driver_description,
    uint32_t driver_id,
    char* destination,
    size_t destination_size) {
    const char* tag = "";
    if (adapter_type == static_cast<uint32_t>(PROGPU_NATIVE_ADAPTER_CPU)) {
        switch (progpu_native_adapter_identify_software_driver(
            adapter_type,
            adapter_name,
            driver_description,
            driver_id)) {
            case PROGPU_NATIVE_SOFTWARE_KIND_GOOGLE_VROOOM:
                tag = "[Software: Google VROOOM CPU 0.0.0.0]";
                break;
            case PROGPU_NATIVE_SOFTWARE_KIND_MESA_LAVAPIPE:
                tag = "[Software: Mesa Lavapipe CPU]";
                break;
            case PROGPU_NATIVE_SOFTWARE_KIND_MICROSOFT_WARP:
                tag = "[Software: Microsoft WARP CPU]";
                break;
            case PROGPU_NATIVE_SOFTWARE_KIND_SWIFTSHADER:
                tag = "[Software: SwiftShader CPU]";
                break;
            default:
                tag = "[Software: CPU]";
                break;
        }
    }
    const std::size_t len = std::strlen(tag);
    if (destination != nullptr && destination_size != 0U) {
        const std::size_t copy_size = std::min(len, destination_size - 1U);
        std::memcpy(destination, tag, copy_size);
        destination[copy_size] = '\0';
    }
    return len + 1U;
}

uint8_t progpu_native_adapter_is_hardware_qualified(
    uint32_t adapter_type,
    const char* observed_presentation_path) {
    if (adapter_type == static_cast<uint32_t>(PROGPU_NATIVE_ADAPTER_CPU)) {
        return 0U;
    }
    if (observed_presentation_path != nullptr &&
        std::strstr(observed_presentation_path, "[Software:") != nullptr) {
        return 0U;
    }
    return 1U;
}

progpu_native_status progpu_native_engine_set_frame_capture_options(
    progpu_native_engine* engine,
    const progpu_native_frame_capture_options* options) {
    if (engine == nullptr || options == nullptr ||
        options->struct_size < sizeof(progpu_native_frame_capture_options)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Frame capture configuration is owner-thread affine.");
    }
    progpu::profiler::frame_memory_budget_policy policy{};
    policy.max_gpu_bytes = options->max_gpu_bytes;
    policy.max_staging_bytes = options->max_staging_bytes;
    policy.suspend_target_bytes = options->suspend_target_bytes;
    policy.max_frame_gpu_duration_ns = options->max_frame_gpu_duration_ns;
    policy.max_overdraw_depth = options->max_overdraw_depth;
    policy.max_mean_overdraw_milli = options->max_mean_overdraw_milli;
    if (!policy.is_valid()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "Frame capture memory budget policy has suspend_target_bytes > max_gpu_bytes.");
    }

    engine->frame_capture_options = *options;
    engine->frame_capture_options.struct_size = sizeof(progpu_native_frame_capture_options);
    engine->frame_capture_enabled =
        (options->flags & PROGPU_NATIVE_FRAME_CAPTURE_OPT_ENABLE) != 0U;
    const std::uint32_t requested_passes =
        options->max_profiled_passes == 0U ? 256U : options->max_profiled_passes;
    engine->frame_capture_max_passes =
        std::clamp(requested_passes, 1U, progpu::profiler::kPgfcMaxPasses);

    const bool want_timestamps = engine->frame_capture_enabled &&
        (options->flags & PROGPU_NATIVE_FRAME_CAPTURE_OPT_TIMESTAMPS) != 0U;
    if (!want_timestamps) {
        const progpu::native::webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
        engine->release_frame_capture_resources();
    } else if (!engine->device_lost && engine->device != nullptr &&
               engine->frame_capture_query_set == nullptr) {
        const progpu::native::webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
        WGPUQuerySetDescriptor qd{};
        qd.label = progpu::native::webgpu::string_view("ProGPU FrameProfiler TimestampQuerySet");
        qd.type = WGPUQueryType_Timestamp;
        qd.count = engine->frame_capture_max_passes * 2U;
        WGPUQuerySet qs = progpu::native::webgpu::counted::device_create_query_set_opt(
            engine->device, &qd);
        if (qs != nullptr) {
            const std::uint64_t byte_size = static_cast<std::uint64_t>(qd.count) * 8ULL;
            WGPUBufferDescriptor resolve_desc{};
            resolve_desc.label =
                progpu::native::webgpu::string_view("ProGPU FrameProfiler TimestampResolve");
            resolve_desc.size = byte_size;
            resolve_desc.usage = WGPUBufferUsage_QueryResolve | WGPUBufferUsage_CopySrc;
            resolve_desc.mappedAtCreation = 0U;
            WGPUBuffer resolve_buf = wgpuDeviceCreateBuffer(engine->device, &resolve_desc);

            WGPUBufferDescriptor readback_desc{};
            readback_desc.label =
                progpu::native::webgpu::string_view("ProGPU FrameProfiler TimestampReadback");
            readback_desc.size = byte_size;
            readback_desc.usage = WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead;
            readback_desc.mappedAtCreation = 0U;
            WGPUBuffer readback_buf = wgpuDeviceCreateBuffer(engine->device, &readback_desc);

            if (resolve_buf != nullptr && readback_buf != nullptr) {
                engine->frame_capture_query_set = qs;
                engine->frame_capture_timestamp_resolve_buffer = resolve_buf;
                engine->frame_capture_timestamp_readback_buffer = readback_buf;
            } else {
                progpu::native::webgpu::counted::query_set_destroy_opt(qs);
                progpu::native::webgpu::counted::query_set_release_opt(qs);
                if (resolve_buf != nullptr) {
                    wgpuBufferDestroy(resolve_buf);
                    wgpuBufferRelease(resolve_buf);
                }
                if (readback_buf != nullptr) {
                    wgpuBufferDestroy(readback_buf);
                    wgpuBufferRelease(readback_buf);
                }
            }
        }
    }

    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_get_frame_capture_summary(
    const progpu_native_engine* engine,
    progpu_native_frame_capture_summary* summary) {
    if (engine == nullptr || summary == nullptr ||
        summary->struct_size < sizeof(progpu_native_frame_capture_summary)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return PROGPU_NATIVE_STATUS_WRONG_THREAD;
    }
    const std::uint32_t out_size = summary->struct_size;
    *summary = progpu_native_frame_capture_summary{};
    summary->struct_size = out_size;
    if (!engine->frame_capture_has_result) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }

    const auto& cap = engine->frame_capture_last;
    const auto od = cap.overdraw_stats();
    summary->flags = cap.flags;
    summary->frame_index = cap.frame_index;
    summary->viewport_width = cap.viewport_width;
    summary->viewport_height = cap.viewport_height;
    summary->pass_count = static_cast<std::uint32_t>(cap.passes.size());
    summary->budget_flags = cap.memory_budget.budget_flags;
    summary->utilization_bps = cap.memory_budget.utilization_bps;
    summary->max_overdraw = od.max_overdraw;
    summary->mean_overdraw_milli = od.mean_overdraw_milli;
    summary->gate_flags = cap.trailer.gate_flags;
    summary->total_gpu_duration_ns = cap.total_gpu_duration_ns();
    summary->total_cpu_encode_ns = cap.total_cpu_encode_ns();
    summary->owned_gpu_bytes = cap.memory_budget.total_owned_gpu_bytes();
    summary->archive_byte_size = static_cast<std::uint64_t>(engine->frame_capture_last_bytes.size());
    summary->command_stream_hash = cap.trailer.command_stream_hash;
    summary->pass_graph_hash = cap.trailer.pass_graph_hash;
    summary->overdraw_hash = cap.trailer.overdraw_hash;
    summary->framebuffer_hash = cap.trailer.framebuffer_hash;
    summary->text_proof_digest = cap.trailer.text_proof_digest;
    summary->geometry_proof_digest = cap.trailer.geometry_proof_digest;
    summary->archive_checksum = cap.trailer.archive_checksum;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_export_frame_capture(
    const progpu_native_engine* engine,
    uint8_t* destination,
    size_t destination_capacity,
    size_t* written_bytes) {
    if (engine == nullptr || written_bytes == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return PROGPU_NATIVE_STATUS_WRONG_THREAD;
    }
    const std::size_t required = engine->frame_capture_has_result
        ? engine->frame_capture_last_bytes.size()
        : 0U;
    *written_bytes = required;
    if (destination == nullptr || required == 0U) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (destination_capacity < required) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    std::memcpy(destination, engine->frame_capture_last_bytes.data(), required);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_engine_verify_frame_capture_replay(
    const progpu_native_engine* engine,
    const uint8_t* baseline_pgfc,
    size_t baseline_pgfc_size,
    uint32_t require_formal_attestation,
    uint32_t* out_gate_flags,
    uint32_t* out_budget_violations) {
    if (engine == nullptr || baseline_pgfc == nullptr || baseline_pgfc_size == 0U ||
        !engine->frame_capture_has_result) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return PROGPU_NATIVE_STATUS_WRONG_THREAD;
    }
    progpu::profiler::frame_graph_capture baseline{};
    if (!progpu::profiler::decode_pgfc(baseline_pgfc, baseline_pgfc_size, baseline)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    progpu::profiler::frame_memory_budget_policy policy{};
    policy.max_gpu_bytes = engine->frame_capture_options.max_gpu_bytes;
    policy.max_staging_bytes = engine->frame_capture_options.max_staging_bytes;
    policy.suspend_target_bytes = engine->frame_capture_options.suspend_target_bytes;
    policy.max_frame_gpu_duration_ns = engine->frame_capture_options.max_frame_gpu_duration_ns;
    policy.max_overdraw_depth = engine->frame_capture_options.max_overdraw_depth;
    policy.max_mean_overdraw_milli = engine->frame_capture_options.max_mean_overdraw_milli;

    const auto report = progpu::profiler::verify_deterministic_replay(
        baseline,
        engine->frame_capture_last,
        policy,
        require_formal_attestation != 0U);
    if (out_gate_flags != nullptr) {
        *out_gate_flags = report.gate_flags;
    }
    if (out_budget_violations != nullptr) {
        *out_budget_violations = report.budget_violations;
    }
    return report.passed ? PROGPU_NATIVE_STATUS_SUCCESS : PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
}

} // extern "C"
