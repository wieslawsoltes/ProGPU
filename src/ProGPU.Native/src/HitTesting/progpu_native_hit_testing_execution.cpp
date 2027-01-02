#include "progpu_native.h"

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
#include "progpu_native_hit_testing_execution.hpp"
#include "progpu_native_cpu_hit_testing.hpp"
#include "GpuHitTestingWgsl.generated.hpp"
#include "HitTestReadbackWgsl.generated.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>

namespace progpu::native::execution {
namespace {

bool ordered_queries(const progpu_native_engine& engine) noexcept {
    return (engine.engine_flags & PROGPU_NATIVE_ENGINE_ORDERED_HIT_QUERIES) != 0U;
}

std::uint64_t ordered_storage_limit(progpu_native_engine& engine, std::uint32_t references) noexcept {
#if defined(PROGPU_NATIVE_DAWN_ABI)
    WGPULimits limits = WGPU_LIMITS_INIT;
    if (wgpuDeviceGetLimits(engine.device, &limits) != WGPUStatus_Success) return 0U;
#else
    WGPUSupportedLimits supported{};
    if (!wgpuDeviceGetLimits(engine.device, &supported)) return 0U;
    const auto& limits = supported.limits;
#endif
    const std::uint64_t bytes = 32ULL + 8ULL * references;
    if (references == 0U || references == std::numeric_limits<std::uint32_t>::max() ||
        bytes > std::numeric_limits<std::uint32_t>::max() || bytes > limits.maxBufferSize ||
        bytes > limits.maxStorageBufferBindingSize || limits.maxStorageBuffersPerShaderStage < 7U ||
        limits.maxComputeInvocationsPerWorkgroup < 64U || limits.maxComputeWorkgroupSizeX < 64U ||
        (static_cast<std::uint64_t>(references) + 63U) / 64U > limits.maxComputeWorkgroupsPerDimension)
        return 0U;
    return std::min(limits.maxStorageBufferBindingSize, limits.maxBufferSize);
}

constexpr std::array<std::array<const char*, 10U>, 3U> ordered_entry_points{{
    {{"cs_point_clip", "cs_point_bounds", "cs_point_rect_fill", "cs_point_rect_stroke", "cs_point_ellipse_fill", "cs_point_ellipse_stroke", "cs_point_line_stroke", "cs_point_path_fill", "cs_point_path_stroke", "cs_point_other"}},
    {{"cs_bounds_clip", "cs_bounds_bounds", "cs_bounds_rect_fill", "cs_bounds_rect_stroke", "cs_bounds_ellipse_fill", "cs_bounds_ellipse_stroke", "cs_bounds_line_stroke", "cs_bounds_path_fill", "cs_bounds_path_stroke", "cs_bounds_other"}},
    {{"cs_ellipse_clip", "cs_ellipse_bounds", "cs_ellipse_rect_fill", "cs_ellipse_rect_stroke", "cs_ellipse_ellipse_fill", "cs_ellipse_ellipse_stroke", "cs_ellipse_line_stroke", "cs_ellipse_path_fill", "cs_ellipse_path_stroke", "cs_ellipse_other"}}
}};

bool ensure_ordered_pipelines(progpu_native_engine& engine, std::size_t kind) noexcept {
    const auto prepare = [&](std::size_t slot, const char* entry) {
        auto& pipeline = engine.semantic_hit_test_ordered_pipelines[slot];
        if (pipeline != nullptr) return true;
        WGPUComputePipelineDescriptor descriptor{};
        descriptor.layout = engine.semantic_hit_test_pipeline_layout;
        descriptor.compute.module = engine.semantic_hit_test_shader;
        descriptor.compute.entryPoint = webgpu::string_view(entry);
        pipeline = engine.pipelines.compute(engine.device, ::progpu::native::pipeline_family::hit_test, descriptor);
        return pipeline != nullptr;
    };
    if (!prepare(0U, "cs_collect") || !prepare(1U, "cs_merge")) return false;
    for (std::size_t family = 0U; family < 10U; ++family) {
        if ((family == 0U || (engine.semantic_hit_test_family_mask & (1U << (family - 1U))) != 0U) &&
            !prepare(2U + kind * 10U + family, ordered_entry_points[kind][family])) return false;
    }
    return true;
}

bool encode_ordered_query(progpu_native_engine& engine, WGPUCommandEncoder encoder, std::size_t kind) noexcept {
    const auto dispatch = [&](std::size_t slot, bool indirect) {
        WGPUComputePassDescriptor descriptor{};
        auto pass = wgpuCommandEncoderBeginComputePass(encoder, &descriptor);
        if (pass == nullptr) return false;
        wgpuComputePassEncoderSetPipeline(pass, engine.semantic_hit_test_ordered_pipelines[slot]);
        wgpuComputePassEncoderSetBindGroup(pass, 0U, engine.semantic_hit_test_bind_group, 0U, nullptr);
        if (indirect) engine.dispatch_compute_indirect(pass,
            engine.semantic_hit_test_ordered_pipelines[slot],
            engine.semantic_hit_test_dispatch_arguments, 0U);
        else engine.dispatch_compute(pass,
            engine.semantic_hit_test_ordered_pipelines[slot], 1U, 1U, 1U);
        wgpuComputePassEncoderEnd(pass);
        wgpuComputePassEncoderRelease(pass);
        return true;
    };
    if (!dispatch(0U, false)) return false;
    wgpuCommandEncoderCopyBufferToBuffer(encoder, engine.semantic_hit_test_candidates, 16U,
        engine.semantic_hit_test_dispatch_arguments, 0U, 12U);
    for (std::size_t family = 0U; family < 10U; ++family) {
        if ((family == 0U || (engine.semantic_hit_test_family_mask & (1U << (family - 1U))) != 0U) &&
            !dispatch(2U + kind * 10U + family, true)) return false;
    }
    return dispatch(1U, false);
}

constexpr std::uint64_t result_buffer_size =
    static_cast<std::uint64_t>(PROGPU_NATIVE_HIT_TEST_MAX_RESULT_COUNT + 1U) *
    sizeof(progpu_native_hit_test_result);
#if defined(PROGPU_NATIVE_BROWSER)
constexpr std::uint32_t browser_readback_texel_count =
    (PROGPU_NATIVE_HIT_TEST_MAX_RESULT_COUNT + 1U) * 2U;
constexpr std::uint32_t browser_readback_row_bytes =
    (browser_readback_texel_count * 16U + 255U) & ~255U;
constexpr std::uint64_t browser_readback_buffer_size =
    browser_readback_row_bytes;
#endif
constexpr std::uint32_t allowed_query_flags =
    static_cast<std::uint32_t>(PROGPU_NATIVE_HIT_TEST_RESULT_CAPACITY_MASK) |
    static_cast<std::uint32_t>(PROGPU_NATIVE_HIT_TEST_QUERY_FLAG_WINDOW_CONTAINMENT) |
    static_cast<std::uint32_t>(PROGPU_NATIVE_HIT_TEST_ELLIPSE_REGION) |
    static_cast<std::uint32_t>(PROGPU_NATIVE_HIT_TEST_BOUNDS_REGION);

#if defined(PROGPU_NATIVE_DAWN_ABI)
void hit_test_map_complete(
    WGPUMapAsyncStatus status,
    WGPUStringView,
    void* userdata,
    void*) noexcept {
#else
void hit_test_map_complete(
    WGPUBufferMapAsyncStatus status,
    void* userdata) noexcept {
#endif
#if defined(PROGPU_NATIVE_DAWN_ABI)
    auto* state = static_cast<webgpu::buffer_map_read_state*>(userdata);
    if (state != nullptr) {
        state->completion.store(
            status == WGPUMapAsyncStatus_Success
                ? webgpu::buffer_map_succeeded
                : webgpu::buffer_map_failed,
            std::memory_order_release);
        webgpu::release_buffer_map_read_state(state);
    }
#else
    auto* state = static_cast<webgpu::buffer_map_read_state*>(userdata);
    if (state != nullptr) {
        state->completion.store(
            status == WGPUBufferMapAsyncStatus_Success
                ? webgpu::buffer_map_succeeded
                : webgpu::buffer_map_failed,
            std::memory_order_release);
        webgpu::release_buffer_map_read_state(state);
    }
#endif
}

template<typename T>
T read_record(const std::byte* bytes, std::size_t offset) noexcept {
    T value{};
    std::memcpy(&value, bytes + offset, sizeof(value));
    return value;
}

void release_buffer(WGPUBuffer& buffer) noexcept {
    if (buffer != nullptr) {
        wgpuBufferDestroy(buffer);
        wgpuBufferRelease(buffer);
        buffer = nullptr;
    }
}

WGPUBuffer create_storage_buffer(
    progpu_native_engine& engine,
    const char* label,
    const void* data,
    std::size_t size,
    std::size_t minimum_size) noexcept {
#if defined(PROGPU_NATIVE_DAWN_ABI)
    WGPUBufferDescriptor descriptor = WGPU_BUFFER_DESCRIPTOR_INIT;
#else
    WGPUBufferDescriptor descriptor{};
#endif
    descriptor.label = webgpu::string_view(label);
    descriptor.usage = WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst;
    descriptor.size = std::max(size, minimum_size);
    WGPUBuffer buffer = wgpuDeviceCreateBuffer(engine.device, &descriptor);
    if (buffer != nullptr && size != 0U) {
        wgpuQueueWriteBuffer(engine.queue, buffer, 0U, data, size);
    }
    return buffer;
}

#if defined(PROGPU_NATIVE_BROWSER)
bool ensure_browser_hit_test_readback(
    progpu_native_engine& engine) noexcept {
    if (engine.semantic_hit_test_readback_shader != nullptr &&
        engine.semantic_hit_test_readback_pipeline != nullptr &&
        engine.semantic_hit_test_readback_layout != nullptr &&
        engine.semantic_hit_test_readback_pipeline_layout != nullptr &&
        engine.semantic_hit_test_readback_bind_group != nullptr &&
        engine.semantic_hit_test_readback_texture != nullptr &&
        engine.semantic_hit_test_readback_texture_view != nullptr) {
        return true;
    }

    webgpu::wgsl_source wgsl(
        generated::hit_test_readback_wgsl,
        generated::hit_test_readback_wgsl_size);
    WGPUShaderModuleDescriptor shader_descriptor{};
    shader_descriptor.nextInChain = wgsl.chain();
    shader_descriptor.label = webgpu::string_view(
        "ProGPU browser hit-test texture readback");
    engine.semantic_hit_test_readback_shader =
        wgpuDeviceCreateShaderModule(engine.device, &shader_descriptor);
    if (engine.semantic_hit_test_readback_shader == nullptr) {
        return false;
    }

    std::array<WGPUBindGroupLayoutEntry, 2U> layout_entries{};
    layout_entries[0U].binding = 0U;
    layout_entries[0U].visibility = WGPUShaderStage_Compute;
    layout_entries[0U].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
    layout_entries[0U].buffer.minBindingSize = result_buffer_size;
    layout_entries[1U].binding = 1U;
    layout_entries[1U].visibility = WGPUShaderStage_Compute;
    layout_entries[1U].storageTexture.access =
        WGPUStorageTextureAccess_WriteOnly;
    layout_entries[1U].storageTexture.format = WGPUTextureFormat_RGBA32Uint;
    layout_entries[1U].storageTexture.viewDimension =
        WGPUTextureViewDimension_2D;
    WGPUBindGroupLayoutDescriptor layout_descriptor{};
    layout_descriptor.label = webgpu::string_view(
        "ProGPU browser hit-test readback layout");
    layout_descriptor.entryCount = layout_entries.size();
    layout_descriptor.entries = layout_entries.data();
    engine.semantic_hit_test_readback_layout =
        wgpuDeviceCreateBindGroupLayout(engine.device, &layout_descriptor);
    if (engine.semantic_hit_test_readback_layout == nullptr) {
        return false;
    }

    WGPUPipelineLayoutDescriptor pipeline_layout_descriptor{};
    pipeline_layout_descriptor.label = webgpu::string_view(
        "ProGPU browser hit-test readback pipeline layout");
    pipeline_layout_descriptor.bindGroupLayoutCount = 1U;
    pipeline_layout_descriptor.bindGroupLayouts =
        &engine.semantic_hit_test_readback_layout;
    engine.semantic_hit_test_readback_pipeline_layout =
        wgpuDeviceCreatePipelineLayout(
            engine.device,
            &pipeline_layout_descriptor);
    if (engine.semantic_hit_test_readback_pipeline_layout == nullptr) {
        return false;
    }

    WGPUComputePipelineDescriptor pipeline_descriptor{};
    pipeline_descriptor.label = webgpu::string_view(
        "ProGPU browser hit-test readback pipeline");
    pipeline_descriptor.layout =
        engine.semantic_hit_test_readback_pipeline_layout;
    pipeline_descriptor.compute.module =
        engine.semantic_hit_test_readback_shader;
    pipeline_descriptor.compute.entryPoint = webgpu::string_view("cs_main");
    engine.semantic_hit_test_readback_pipeline =
        engine.pipelines.compute(engine.device, ::progpu::native::pipeline_family::hit_test, pipeline_descriptor);
    if (engine.semantic_hit_test_readback_pipeline == nullptr) {
        return false;
    }

    WGPUTextureDescriptor texture_descriptor = WGPU_TEXTURE_DESCRIPTOR_INIT;
    texture_descriptor.label = webgpu::string_view(
        "ProGPU browser hit-test readback texture");
    texture_descriptor.usage =
        WGPUTextureUsage_StorageBinding | WGPUTextureUsage_CopySrc;
    texture_descriptor.dimension = WGPUTextureDimension_2D;
    texture_descriptor.size = {browser_readback_texel_count, 1U, 1U};
    texture_descriptor.format = WGPUTextureFormat_RGBA32Uint;
    texture_descriptor.mipLevelCount = 1U;
    texture_descriptor.sampleCount = 1U;
    texture_descriptor.viewFormatCount = 0U;
    engine.semantic_hit_test_readback_texture =
        wgpuDeviceCreateTexture(engine.device, &texture_descriptor);
    if (engine.semantic_hit_test_readback_texture == nullptr) {
        return false;
    }
    engine.semantic_hit_test_readback_texture_view = wgpuTextureCreateView(
        engine.semantic_hit_test_readback_texture,
        nullptr);
    if (engine.semantic_hit_test_readback_texture_view == nullptr) {
        return false;
    }

    std::array<WGPUBindGroupEntry, 2U> bind_entries{};
    bind_entries[0U].binding = 0U;
    bind_entries[0U].buffer = engine.semantic_hit_test_result_buffer;
    bind_entries[0U].size = result_buffer_size;
    bind_entries[1U].binding = 1U;
    bind_entries[1U].textureView =
        engine.semantic_hit_test_readback_texture_view;
    WGPUBindGroupDescriptor bind_descriptor{};
    bind_descriptor.label = webgpu::string_view(
        "ProGPU browser hit-test readback bindings");
    bind_descriptor.layout = engine.semantic_hit_test_readback_layout;
    bind_descriptor.entryCount = bind_entries.size();
    bind_descriptor.entries = bind_entries.data();
    engine.semantic_hit_test_readback_bind_group =
        wgpuDeviceCreateBindGroup(engine.device, &bind_descriptor);
    return engine.semantic_hit_test_readback_bind_group != nullptr;
}
#endif

bool ensure_hit_test_resources(progpu_native_engine& engine) noexcept {
    bool ready = engine.semantic_hit_test_shader != nullptr &&
        engine.semantic_hit_test_pipeline_layout != nullptr &&
        engine.semantic_hit_test_layout != nullptr &&
        engine.semantic_hit_test_query_buffer != nullptr &&
        engine.semantic_hit_test_result_buffer != nullptr &&
        engine.semantic_hit_test_readback_buffer != nullptr &&
        engine.semantic_hit_test_map_state != nullptr;
#if defined(PROGPU_NATIVE_BROWSER)
    ready = ready &&
        engine.semantic_hit_test_readback_pipeline != nullptr &&
        engine.semantic_hit_test_readback_bind_group != nullptr &&
        engine.semantic_hit_test_readback_texture != nullptr;
#endif
    if (ready) {
        return true;
    }
    if (engine.semantic_hit_test_shader != nullptr ||
        engine.semantic_hit_test_layout != nullptr ||
        engine.semantic_hit_test_pipeline_layout != nullptr ||
        engine.semantic_hit_test_query_buffer != nullptr ||
        engine.semantic_hit_test_result_buffer != nullptr ||
        engine.semantic_hit_test_readback_buffer != nullptr ||
        engine.semantic_hit_test_map_state != nullptr
#if defined(PROGPU_NATIVE_BROWSER)
        || engine.semantic_hit_test_readback_shader != nullptr
        || engine.semantic_hit_test_readback_pipeline != nullptr
        || engine.semantic_hit_test_readback_layout != nullptr
        || engine.semantic_hit_test_readback_pipeline_layout != nullptr
        || engine.semantic_hit_test_readback_bind_group != nullptr
        || engine.semantic_hit_test_readback_texture != nullptr
        || engine.semantic_hit_test_readback_texture_view != nullptr
#endif
        ) {
        engine.release_semantic_hit_test_resources();
    }

    engine.semantic_hit_test_map_state =
        webgpu::create_buffer_map_read_state();
    if (engine.semantic_hit_test_map_state == nullptr) {
        return false;
    }

    webgpu::wgsl_source wgsl(
        generated::gpu_hit_testing_wgsl,
        generated::gpu_hit_testing_wgsl_size);
    WGPUShaderModuleDescriptor shader_descriptor{};
    shader_descriptor.nextInChain = wgsl.chain();
    shader_descriptor.label = webgpu::string_view(
        "ProGPU shared GpuHitTesting.wgsl");
    engine.semantic_hit_test_shader = wgpuDeviceCreateShaderModule(
        engine.device,
        &shader_descriptor);
    if (engine.semantic_hit_test_shader == nullptr) {
        return false;
    }

    if (ordered_queries(engine) && ordered_storage_limit(engine, 1U) == 0U) {
        engine.release_semantic_hit_test_resources();
        return false;
    }
    std::array<WGPUBindGroupLayoutEntry, 7U> entries{};
    const std::array<std::uint64_t, 7U> minimum_sizes{{
        sizeof(progpu_native_hit_test_query),
        sizeof(progpu_native_hit_test_node),
        sizeof(std::uint32_t),
        sizeof(progpu_native_hit_test_primitive),
        sizeof(progpu_native_hit_test_result),
        sizeof(progpu_native_path_segment), 40U}};
    for (std::uint32_t index = 0U; index < entries.size(); ++index) {
        entries[index].binding = index == 6U ? 7U : index;
        entries[index].visibility = WGPUShaderStage_Compute;
        entries[index].buffer.type = index == 4U || index == 6U
            ? WGPUBufferBindingType_Storage
            : WGPUBufferBindingType_ReadOnlyStorage;
        entries[index].buffer.minBindingSize = minimum_sizes[index];
    }
    WGPUBindGroupLayoutDescriptor layout_descriptor{};
    layout_descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test storage layout");
    layout_descriptor.entryCount = ordered_queries(engine) ? 7U : 6U;
    layout_descriptor.entries = entries.data();
    engine.semantic_hit_test_layout = wgpuDeviceCreateBindGroupLayout(
        engine.device,
        &layout_descriptor);
    if (engine.semantic_hit_test_layout == nullptr) {
        engine.release_semantic_hit_test_resources();
        return false;
    }

    WGPUPipelineLayoutDescriptor pipeline_layout_descriptor{};
    pipeline_layout_descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test pipeline layout");
    pipeline_layout_descriptor.bindGroupLayoutCount = 1U;
    pipeline_layout_descriptor.bindGroupLayouts =
        &engine.semantic_hit_test_layout;
    engine.semantic_hit_test_pipeline_layout = wgpuDeviceCreatePipelineLayout(
        engine.device,
        &pipeline_layout_descriptor);
    if (engine.semantic_hit_test_pipeline_layout == nullptr) {
        engine.release_semantic_hit_test_resources();
        return false;
    }

    WGPUBufferDescriptor descriptor{};
    descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test query");
    descriptor.usage = WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst;
    descriptor.size = sizeof(progpu_native_hit_test_query);
    engine.semantic_hit_test_query_buffer = wgpuDeviceCreateBuffer(
        engine.device,
        &descriptor);
    descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test results");
    descriptor.usage = WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst |
        WGPUBufferUsage_CopySrc;
    descriptor.size = result_buffer_size;
    engine.semantic_hit_test_result_buffer = wgpuDeviceCreateBuffer(
        engine.device,
        &descriptor);
    descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test asynchronous readback");
    descriptor.usage = WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead;
#if defined(PROGPU_NATIVE_BROWSER)
    descriptor.size = browser_readback_buffer_size;
#else
    descriptor.size = result_buffer_size;
#endif
    engine.semantic_hit_test_readback_buffer = wgpuDeviceCreateBuffer(
        engine.device,
        &descriptor);
    if (engine.semantic_hit_test_query_buffer == nullptr ||
        engine.semantic_hit_test_result_buffer == nullptr ||
        engine.semantic_hit_test_readback_buffer == nullptr) {
        engine.release_semantic_hit_test_resources();
        return false;
    }
#if defined(PROGPU_NATIVE_BROWSER)
    if (!ensure_browser_hit_test_readback(engine)) {
        engine.release_semantic_hit_test_resources();
        return false;
    }
#endif
    return true;
}

bool find_hit_test_resource(
    const progpu_native_engine& engine,
    progpu_native_scene_resource& resource,
    progpu_native_scene_hit_test_index& page) noexcept {
    const auto* bytes = engine.semantic_scene_snapshot.data();
    bool found = false;
    for (std::uint32_t index = 0U;
         index < engine.semantic_scene_header.resource_count;
         ++index) {
        const std::size_t offset = engine.semantic_scene_header.resource_offset +
            static_cast<std::size_t>(index) *
                engine.semantic_scene_header.resource_stride;
        const auto candidate =
            read_record<progpu_native_scene_resource>(bytes, offset);
        if (candidate.kind != PROGPU_NATIVE_SCENE_RESOURCE_HIT_TEST_INDEX) {
            continue;
        }
        if (found) {
            return false;
        }
        found = true;
        resource = candidate;
        page = read_record<progpu_native_scene_hit_test_index>(
            bytes,
            candidate.payload_offset);
    }
    return found;
}

bool ensure_hit_test_index(progpu_native_engine& engine) noexcept {
    if (engine.no_compute_raster_fallback()) {
        if (engine.semantic_hit_test_cpu_index_ready &&
            engine.semantic_hit_test_gpu_hash == engine.compiled->hashes.hit_test) {
            return true;
        }
        progpu_native_scene_resource resource{};
        progpu_native_scene_hit_test_index page{};
        if (!find_hit_test_resource(engine, resource, page)) {
            engine.release_semantic_hit_test_index();
            return false;
        }
        try {
            const auto* auxiliary = engine.semantic_scene_snapshot.data() +
                resource.auxiliary_offset;
            const auto* primitives = auxiliary + page.primitive_offset;
            const auto* nodes = auxiliary + page.node_offset;
            const auto* primitive_indices = auxiliary + page.primitive_index_offset;
            const auto* path_segments = auxiliary + page.path_segment_offset;
            engine.release_semantic_hit_test_index();
            engine.semantic_hit_test_cpu_nodes.resize(page.node_count);
            engine.semantic_hit_test_cpu_primitive_indices.resize(page.primitive_index_count);
            engine.semantic_hit_test_cpu_primitives.resize(page.primitive_count);
            engine.semantic_hit_test_cpu_path_segments.resize(page.path_segment_count);
            if (page.node_count != 0U) {
                std::memcpy(engine.semantic_hit_test_cpu_nodes.data(), nodes, page.node_count * sizeof(progpu_native_hit_test_node));
            }
            if (page.primitive_index_count != 0U) {
                std::memcpy(engine.semantic_hit_test_cpu_primitive_indices.data(), primitive_indices, page.primitive_index_count * sizeof(std::uint32_t));
            }
            if (page.primitive_count != 0U) {
                std::memcpy(engine.semantic_hit_test_cpu_primitives.data(), primitives, page.primitive_count * sizeof(progpu_native_hit_test_primitive));
            }
            if (page.path_segment_count != 0U) {
                std::memcpy(engine.semantic_hit_test_cpu_path_segments.data(), path_segments, page.path_segment_count * sizeof(progpu_native_path_segment));
            }
            engine.semantic_hit_test_cpu_index_ready = true;
            engine.semantic_hit_test_gpu_hash = engine.compiled->hashes.hit_test;
            engine.semantic_hit_test_primitive_count = page.primitive_count;
            engine.semantic_hit_test_node_count = page.node_count;
            engine.semantic_hit_test_primitive_index_count = page.primitive_index_count;
            engine.semantic_hit_test_path_segment_count = page.path_segment_count;
            return true;
        } catch (...) {
            engine.release_semantic_hit_test_index();
            return false;
        }
    }
    if (!ensure_hit_test_resources(engine)) {
        return false;
    }
    if (engine.semantic_hit_test_bind_group != nullptr &&
        engine.semantic_hit_test_gpu_hash == engine.compiled->hashes.hit_test) {
        return true;
    }

    progpu_native_scene_resource resource{};
    progpu_native_scene_hit_test_index page{};
    if (!find_hit_test_resource(engine, resource, page)) {
        engine.release_semantic_hit_test_index();
        return false;
    }
    const auto* auxiliary = engine.semantic_scene_snapshot.data() +
        resource.auxiliary_offset;
    const auto* primitives = auxiliary + page.primitive_offset;
    const auto* nodes = auxiliary + page.node_offset;
    const auto* primitive_indices = auxiliary + page.primitive_index_offset;
    const auto* path_segments = auxiliary + page.path_segment_offset;
    const std::size_t primitive_bytes =
        static_cast<std::size_t>(page.primitive_count) *
        sizeof(progpu_native_hit_test_primitive);
    const std::size_t node_bytes =
        static_cast<std::size_t>(page.node_count) *
        sizeof(progpu_native_hit_test_node);
    const std::size_t primitive_index_bytes =
        static_cast<std::size_t>(page.primitive_index_count) *
        sizeof(std::uint32_t);
    const std::size_t path_segment_bytes =
        static_cast<std::size_t>(page.path_segment_count) *
        sizeof(progpu_native_path_segment);

    const bool staged = ordered_queries(engine);
    const std::uint64_t candidate_bytes = 32ULL + 8ULL * page.primitive_index_count;
    std::uint32_t families = 0U;
    if (staged) {
        const auto maximum = ordered_storage_limit(engine, page.primitive_index_count);
        if (maximum == 0U || primitive_bytes > maximum || node_bytes > maximum ||
            primitive_index_bytes > maximum || path_segment_bytes > maximum || result_buffer_size > maximum)
            return false;
        for (std::uint32_t i = 0U; i < page.primitive_count; ++i) {
            progpu_native_hit_test_primitive primitive{};
            std::memcpy(&primitive, primitives + static_cast<std::size_t>(i) * sizeof(primitive), sizeof(primitive));
            families |= 1U << std::min(primitive.kind, 8U);
        }
    }

    WGPUBuffer next_nodes = create_storage_buffer(
        engine,
        "ProGPU retained GPU hit-test nodes",
        nodes,
        node_bytes,
        sizeof(progpu_native_hit_test_node));
    WGPUBuffer next_indices = create_storage_buffer(
        engine,
        "ProGPU retained GPU hit-test primitive indexes",
        primitive_indices,
        primitive_index_bytes,
        sizeof(std::uint32_t));
    WGPUBuffer next_primitives = create_storage_buffer(
        engine,
        "ProGPU retained GPU hit-test primitives",
        primitives,
        primitive_bytes,
        sizeof(progpu_native_hit_test_primitive));
    WGPUBuffer next_path_segments = create_storage_buffer(
        engine,
        "ProGPU retained GPU hit-test path segments",
        path_segments,
        path_segment_bytes,
        sizeof(progpu_native_path_segment));
    WGPUBuffer next_candidates = nullptr;
    WGPUBuffer next_arguments = nullptr;
    if (staged) {
        WGPUBufferDescriptor descriptor{};
        descriptor.size = candidate_bytes;
        descriptor.usage = WGPUBufferUsage_Storage | WGPUBufferUsage_CopySrc;
        next_candidates = wgpuDeviceCreateBuffer(engine.device, &descriptor);
        descriptor.size = 12U;
        descriptor.usage = WGPUBufferUsage_Indirect | WGPUBufferUsage_CopyDst;
        next_arguments = wgpuDeviceCreateBuffer(engine.device, &descriptor);
    }
    if (next_nodes == nullptr || next_indices == nullptr ||
        next_primitives == nullptr || next_path_segments == nullptr ||
        (staged && (next_candidates == nullptr || next_arguments == nullptr))) {
        release_buffer(next_nodes);
        release_buffer(next_indices);
        release_buffer(next_primitives);
        release_buffer(next_path_segments);
        release_buffer(next_candidates);
        release_buffer(next_arguments);
        return false;
    }

    const std::array<WGPUBindGroupEntry, 7U> bind_entries{{
        {nullptr, 0U, engine.semantic_hit_test_query_buffer, 0U,
            sizeof(progpu_native_hit_test_query), nullptr, nullptr},
        {nullptr, 1U, next_nodes, 0U,
            std::max(node_bytes, sizeof(progpu_native_hit_test_node)),
            nullptr, nullptr},
        {nullptr, 2U, next_indices, 0U,
            std::max(primitive_index_bytes, sizeof(std::uint32_t)),
            nullptr, nullptr},
        {nullptr, 3U, next_primitives, 0U,
            std::max(primitive_bytes,
                sizeof(progpu_native_hit_test_primitive)), nullptr, nullptr},
        {nullptr, 4U, engine.semantic_hit_test_result_buffer, 0U,
            result_buffer_size, nullptr, nullptr},
        {nullptr, 5U, next_path_segments, 0U,
            std::max(path_segment_bytes, sizeof(progpu_native_path_segment)),
            nullptr, nullptr},
        {nullptr, 7U, next_candidates, 0U, candidate_bytes, nullptr, nullptr}}};
    WGPUBindGroupDescriptor bind_descriptor{};
    bind_descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test index bindings");
    bind_descriptor.layout = engine.semantic_hit_test_layout;
    bind_descriptor.entryCount = staged ? 7U : 6U;
    bind_descriptor.entries = bind_entries.data();
    WGPUBindGroup next_bind_group = wgpuDeviceCreateBindGroup(
        engine.device,
        &bind_descriptor);
    if (next_bind_group == nullptr) {
        release_buffer(next_nodes);
        release_buffer(next_indices);
        release_buffer(next_primitives);
        release_buffer(next_path_segments);
        release_buffer(next_candidates);
        release_buffer(next_arguments);
        return false;
    }

    engine.release_semantic_hit_test_index();
    engine.semantic_hit_test_node_buffer = next_nodes;
    engine.semantic_hit_test_primitive_index_buffer = next_indices;
    engine.semantic_hit_test_primitive_buffer = next_primitives;
    engine.semantic_hit_test_path_segment_buffer = next_path_segments;
    engine.semantic_hit_test_candidates = next_candidates;
    engine.semantic_hit_test_dispatch_arguments = next_arguments;
    engine.semantic_hit_test_family_mask = families;
    engine.semantic_hit_test_bind_group = next_bind_group;
    engine.semantic_hit_test_gpu_hash = engine.compiled->hashes.hit_test;
    engine.semantic_hit_test_primitive_count = page.primitive_count;
    engine.semantic_hit_test_node_count = page.node_count;
    engine.semantic_hit_test_primitive_index_count =
        page.primitive_index_count;
    engine.semantic_hit_test_path_segment_count = page.path_segment_count;
    return true;
}

bool valid_query(const progpu_native_hit_test_query& query) noexcept {
    const std::uint32_t capacity =
        query.flags & PROGPU_NATIVE_HIT_TEST_RESULT_CAPACITY_MASK;
    return std::isfinite(query.point.x) && std::isfinite(query.point.y) &&
        std::isfinite(query.region_max.x) &&
        std::isfinite(query.region_max.y) &&
        (query.flags & ~allowed_query_flags) == 0U &&
        capacity <= PROGPU_NATIVE_HIT_TEST_MAX_RESULT_COUNT &&
        ((query.flags & PROGPU_NATIVE_HIT_TEST_ELLIPSE_REGION) == 0U ||
            (query.flags & PROGPU_NATIVE_HIT_TEST_BOUNDS_REGION) != 0U) &&
        ((query.flags & PROGPU_NATIVE_HIT_TEST_QUERY_FLAG_WINDOW_CONTAINMENT) == 0U ||
            (query.flags & PROGPU_NATIVE_HIT_TEST_BOUNDS_REGION) != 0U);
}

} // namespace

progpu_native_status get_hit_test_index(
    progpu_native_engine* engine,
    progpu_native_scene_hit_test_index* index,
    std::uint8_t* has_index,
    std::uint8_t* uploaded) {
    if (engine == nullptr || index == nullptr || has_index == nullptr || uploaded == nullptr)
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    if (!engine->is_owner_thread())
        return engine->fail(PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Native GPU hit-test metadata is owner-thread affine.");
    if (engine->device_lost || engine->device == nullptr)
        return engine->fail(PROGPU_NATIVE_STATUS_DEVICE_LOST,
            "A lost device cannot publish current GPU hit-test metadata.");
    *index = {};
    *has_index = 0U;
    *uploaded = 0U;
    progpu_native_scene_resource resource{};
    progpu_native_scene_hit_test_index page{};
    if (!engine->semantic_scene_snapshot.empty() &&
        find_hit_test_resource(*engine, resource, page)) {
        *index = page;
        *has_index = 1U;
        *uploaded = (engine->no_compute_raster_fallback()
                ? engine->semantic_hit_test_cpu_index_ready
                : engine->semantic_hit_test_bind_group != nullptr) &&
            engine->semantic_hit_test_gpu_hash == engine->compiled->hashes.hit_test ? 1U : 0U;
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status begin_hit_test(
    progpu_native_engine* engine,
    const progpu_native_hit_test_query* query,
    std::uint64_t* request_token) {
    if (engine == nullptr || query == nullptr || request_token == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Native GPU hit testing is owner-thread affine.");
    }
    if (engine->device_lost || engine->device == nullptr) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_DEVICE_LOST,
            "A lost native device cannot execute retained GPU hit tests.");
    }
    if (!valid_query(*query) ||
        engine->semantic_hit_test_pending_token != 0U) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The retained GPU hit-test request is invalid or another request is pending.");
    }
    if (engine->semantic_scene_snapshot.empty() ||
        !ensure_hit_test_index(*engine)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_UNSUPPORTED,
            "The retained scene has no executable GPU hit-test index.");
    }
    if (query->root_node_index >= engine->semantic_hit_test_node_count) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The retained GPU hit-test root node is out of range.");
    }

    if (engine->no_compute_raster_fallback()) {
        progpu_native_hit_test_query native_query = *query;
        native_query.primitive_count = engine->semantic_hit_test_primitive_count;
        native_query.node_count = engine->semantic_hit_test_node_count;
        native_query.primitive_index_count =
            engine->semantic_hit_test_primitive_index_count;
        native_query.path_segment_count =
            engine->semantic_hit_test_path_segment_count;
        const std::uint32_t requested =
            native_query.flags & PROGPU_NATIVE_HIT_TEST_RESULT_CAPACITY_MASK;
        const std::uint32_t element_count = requested == 0U ? 1U : requested + 1U;
        try {
            engine->semantic_hit_test_cpu_results.assign(element_count, {});
        } catch (const std::bad_alloc&) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The CPU fallback hit-test result buffer could not be allocated.");
        }
        for (std::uint32_t index = 0U; index < element_count; ++index) {
            engine->semantic_hit_test_cpu_results[index].id = -1;
            engine->semantic_hit_test_cpu_results[index].primitive_index =
                std::numeric_limits<std::uint32_t>::max();
            engine->semantic_hit_test_cpu_results[index].z_index =
                -std::numeric_limits<float>::max();
        }
        progpu::native::cpu_hit_testing::evaluator eval{
            native_query,
            engine->semantic_hit_test_cpu_nodes,
            engine->semantic_hit_test_cpu_primitive_indices,
            engine->semantic_hit_test_cpu_primitives,
            engine->semantic_hit_test_cpu_path_segments,
            engine->semantic_hit_test_cpu_results
        };
        eval.execute();
        engine->semantic_hit_test_cpu_results_ready = true;
        ++engine->semantic_hit_test_next_token;
        if (engine->semantic_hit_test_next_token == 0U) {
            ++engine->semantic_hit_test_next_token;
        }
        engine->semantic_hit_test_pending_token =
            engine->semantic_hit_test_next_token;
        engine->semantic_hit_test_pending_bytes = 0U;
        engine->semantic_hit_test_requested_result_count = requested;
        *request_token = engine->semantic_hit_test_pending_token;
        engine->last_error.clear();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }

    const std::size_t query_kind =
        (query->flags & PROGPU_NATIVE_HIT_TEST_BOUNDS_REGION) == 0U ? 0U :
        (query->flags & PROGPU_NATIVE_HIT_TEST_ELLIPSE_REGION) == 0U ? 1U : 2U;
    const bool window_bounds_only =
        query_kind == 1U &&
        (query->flags & PROGPU_NATIVE_HIT_TEST_QUERY_FLAG_WINDOW_CONTAINMENT) != 0U;
    WGPUComputePipeline active_query_pipeline = nullptr;
    struct scoped_pipeline_release final {
        WGPUComputePipeline handle = nullptr;
        ~scoped_pipeline_release() {
            if (handle != nullptr) {
                wgpuComputePipelineRelease(handle);
            }
        }
    } window_pipeline_guard{};
    const bool staged = ordered_queries(*engine);
    if (staged && !ensure_ordered_pipelines(*engine, query_kind)) {
        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The ordered GPU hit-test pipelines could not be created.");
    }
    if (!staged) {
        if (window_bounds_only) {
            WGPUComputePipelineDescriptor descriptor{};
            descriptor.label = webgpu::string_view(
                "ProGPU retained specialized GPU bounds-window hit-test pipeline");
            descriptor.layout = engine->semantic_hit_test_pipeline_layout;
            descriptor.compute.module = engine->semantic_hit_test_shader;
            descriptor.compute.entryPoint = webgpu::string_view("cs_bounds_window");
            window_pipeline_guard.handle = engine->pipelines.compute(
                engine->device,
                ::progpu::native::pipeline_family::hit_test,
                descriptor,
                0U,
                3U);
            if (window_pipeline_guard.handle == nullptr) {
                return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "The retained GPU bounds-window hit-test pipeline could not be created.");
            }
            active_query_pipeline = window_pipeline_guard.handle;
        } else {
            auto& query_pipeline = engine->semantic_hit_test_pipelines[query_kind];
            if (query_pipeline == nullptr) {
                constexpr std::array<const char*, 3U> entry_points{{
                    "cs_point", "cs_bounds", "cs_ellipse"}};
                WGPUComputePipelineDescriptor descriptor{};
                descriptor.label = webgpu::string_view(
                    "ProGPU retained specialized GPU hit-test pipeline");
                descriptor.layout = engine->semantic_hit_test_pipeline_layout;
                descriptor.compute.module = engine->semantic_hit_test_shader;
                descriptor.compute.entryPoint = webgpu::string_view(entry_points[query_kind]);
                query_pipeline = engine->pipelines.compute(
                    engine->device,
                    ::progpu::native::pipeline_family::hit_test,
                    descriptor,
                    0U,
                    static_cast<std::uint32_t>(query_kind));
                if (query_pipeline == nullptr) {
                    return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                        "The retained GPU hit-test pipeline could not be created.");
                }
            }
            active_query_pipeline = query_pipeline;
        }
    }

    progpu_native_hit_test_query native_query = *query;
    native_query.primitive_count = engine->semantic_hit_test_primitive_count;
    native_query.node_count = engine->semantic_hit_test_node_count;
    native_query.primitive_index_count =
        engine->semantic_hit_test_primitive_index_count;
    native_query.path_segment_count =
        engine->semantic_hit_test_path_segment_count;
    const std::uint32_t requested =
        native_query.flags & PROGPU_NATIVE_HIT_TEST_RESULT_CAPACITY_MASK;
    const std::uint32_t element_count = requested == 0U
        ? 1U
        : requested + 1U;
    const std::uint64_t copy_bytes =
        static_cast<std::uint64_t>(element_count) *
        sizeof(progpu_native_hit_test_result);
    std::array<progpu_native_hit_test_result,
        PROGPU_NATIVE_HIT_TEST_MAX_RESULT_COUNT + 1U> initial{};
    for (std::uint32_t index = 0U; index < element_count; ++index) {
        initial[index].id = -1;
        initial[index].primitive_index =
            std::numeric_limits<std::uint32_t>::max();
        initial[index].z_index = -std::numeric_limits<float>::max();
    }
    wgpuQueueWriteBuffer(
        engine->queue,
        engine->semantic_hit_test_query_buffer,
        0U,
        &native_query,
        sizeof(native_query));
    wgpuQueueWriteBuffer(
        engine->queue,
        engine->semantic_hit_test_result_buffer,
        0U,
        initial.data(),
        copy_bytes);

    WGPUCommandEncoderDescriptor encoder_descriptor{};
    encoder_descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test encoder");
    WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(
        engine->device,
        &encoder_descriptor);
    if (encoder == nullptr) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The retained GPU hit-test encoder could not be created.");
    }
    if (staged) {
        if (!encode_ordered_query(*engine, encoder, query_kind)) {
            wgpuCommandEncoderRelease(encoder);
            return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The ordered GPU hit-test passes could not be encoded.");
        }
    } else {
    WGPUComputePassDescriptor pass_descriptor{};
    pass_descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test pass");
    WGPUComputePassEncoder pass = wgpuCommandEncoderBeginComputePass(
        encoder,
        &pass_descriptor);
    if (pass == nullptr) {
        wgpuCommandEncoderRelease(encoder);
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The retained GPU hit-test pass could not be created.");
    }
    wgpuComputePassEncoderSetPipeline(
        pass,
        active_query_pipeline);
    wgpuComputePassEncoderSetBindGroup(
        pass,
        0U,
        engine->semantic_hit_test_bind_group,
        0U,
        nullptr);
    engine->dispatch_compute(pass, active_query_pipeline, 1U, 1U, 1U);
    wgpuComputePassEncoderEnd(pass);
    wgpuComputePassEncoderRelease(pass);
    }
#if defined(PROGPU_NATIVE_BROWSER)
    WGPUComputePassDescriptor readback_pass_descriptor{};
    readback_pass_descriptor.label = webgpu::string_view(
        "ProGPU browser hit-test readback packing pass");
    WGPUComputePassEncoder readback_pass =
        wgpuCommandEncoderBeginComputePass(
            encoder,
            &readback_pass_descriptor);
    if (readback_pass == nullptr) {
        wgpuCommandEncoderRelease(encoder);
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The browser hit-test readback packing pass could not be created.");
    }
    wgpuComputePassEncoderSetPipeline(
        readback_pass,
        engine->semantic_hit_test_readback_pipeline);
    wgpuComputePassEncoderSetBindGroup(
        readback_pass,
        0U,
        engine->semantic_hit_test_readback_bind_group,
        0U,
        nullptr);
    constexpr std::uint32_t readback_workgroup_count =
        (browser_readback_texel_count + 63U) / 64U;
    engine->dispatch_compute(
        readback_pass,
        engine->semantic_hit_test_readback_pipeline,
        readback_workgroup_count,
        1U,
        1U);
    wgpuComputePassEncoderEnd(readback_pass);
    wgpuComputePassEncoderRelease(readback_pass);

    WGPUTexelCopyTextureInfo readback_source =
        WGPU_TEXEL_COPY_TEXTURE_INFO_INIT;
    readback_source.texture = engine->semantic_hit_test_readback_texture;
    readback_source.aspect = WGPUTextureAspect_All;
    WGPUTexelCopyBufferInfo readback_destination =
        WGPU_TEXEL_COPY_BUFFER_INFO_INIT;
    readback_destination.buffer =
        engine->semantic_hit_test_readback_buffer;
    readback_destination.layout.bytesPerRow = browser_readback_row_bytes;
    readback_destination.layout.rowsPerImage = 1U;
    constexpr WGPUExtent3D readback_extent{
        browser_readback_texel_count,
        1U,
        1U};
    wgpuCommandEncoderCopyTextureToBuffer(
        encoder,
        &readback_source,
        &readback_destination,
        &readback_extent);
#else
    // Keep the compute and readback copies as distinct submissions. This is
    // the same ordering used by the authoritative managed hit-test path and
    // avoids a wgpu-native Vulkan hazard where a storage write followed by a
    // copy in the same command buffer can expose the untouched readback page.
#endif
    WGPUCommandBufferDescriptor command_descriptor{};
    command_descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test submission");
    WGPUCommandBuffer command = wgpuCommandEncoderFinish(
        encoder,
        &command_descriptor);
    wgpuCommandEncoderRelease(encoder);
    if (command == nullptr) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The retained GPU hit-test command could not be finished.");
    }
    engine->submit(command);
    wgpuCommandBufferRelease(command);
#if !defined(PROGPU_NATIVE_BROWSER)
    WGPUCommandEncoderDescriptor readback_encoder_descriptor{};
    readback_encoder_descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test readback encoder");
    WGPUCommandEncoder readback_encoder = wgpuDeviceCreateCommandEncoder(
        engine->device,
        &readback_encoder_descriptor);
    if (readback_encoder == nullptr) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The retained GPU hit-test readback encoder could not be created.");
    }
    wgpuCommandEncoderCopyBufferToBuffer(
        readback_encoder,
        engine->semantic_hit_test_result_buffer,
        0U,
        engine->semantic_hit_test_readback_buffer,
        0U,
        copy_bytes);
    WGPUCommandBufferDescriptor readback_command_descriptor{};
    readback_command_descriptor.label = webgpu::string_view(
        "ProGPU retained GPU hit-test readback submission");
    WGPUCommandBuffer readback_command = wgpuCommandEncoderFinish(
        readback_encoder,
        &readback_command_descriptor);
    wgpuCommandEncoderRelease(readback_encoder);
    if (readback_command == nullptr) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The retained GPU hit-test readback command could not be finished.");
    }
    engine->submit(readback_command);
    wgpuCommandBufferRelease(readback_command);
#endif
    const std::uint64_t map_bytes =
#if defined(PROGPU_NATIVE_BROWSER)
        browser_readback_buffer_size;
#else
        copy_bytes;
#endif
    engine->semantic_hit_test_map_state->completion.store(
        webgpu::buffer_map_pending,
        std::memory_order_relaxed);
    webgpu::retain_buffer_map_read_state(
        engine->semantic_hit_test_map_state);
#if defined(PROGPU_NATIVE_DAWN_ABI)
    WGPUBufferMapCallbackInfo callback = WGPU_BUFFER_MAP_CALLBACK_INFO_INIT;
    callback.mode = WGPUCallbackMode_AllowSpontaneous;
    callback.callback = hit_test_map_complete;
    callback.userdata1 = engine->semantic_hit_test_map_state;
    engine->semantic_hit_test_map_future = webgpu::buffer_map_async(
        engine->semantic_hit_test_readback_buffer,
        WGPUMapMode_Read,
        0U,
        map_bytes,
        callback);
#else
    wgpuBufferMapAsync(
        engine->semantic_hit_test_readback_buffer,
        WGPUMapMode_Read,
        0U,
        map_bytes,
        hit_test_map_complete,
        engine->semantic_hit_test_map_state);
#endif

    ++engine->semantic_hit_test_next_token;
    if (engine->semantic_hit_test_next_token == 0U) {
        ++engine->semantic_hit_test_next_token;
    }
    engine->semantic_hit_test_pending_token =
        engine->semantic_hit_test_next_token;
    engine->semantic_hit_test_pending_bytes = map_bytes;
    engine->semantic_hit_test_requested_result_count = requested;
    *request_token = engine->semantic_hit_test_pending_token;
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status poll_hit_test(
    progpu_native_engine* engine,
    std::uint64_t request_token,
    progpu_native_hit_test_result* results,
    std::uint32_t result_capacity,
    std::uint32_t* result_count,
    progpu_native_hit_test_result* summary,
    std::uint8_t* complete,
    bool wait) {
    if (engine == nullptr || request_token == 0U || result_count == nullptr ||
        summary == nullptr || complete == nullptr ||
        ((results == nullptr) != (result_capacity == 0U))) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Native GPU hit-test polling is owner-thread affine.");
    }
    if (engine->device_lost || engine->device == nullptr) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_DEVICE_LOST,
            "A lost native device cannot complete retained GPU hit tests.");
    }
    if (request_token != engine->semantic_hit_test_pending_token ||
        (result_capacity != 0U && result_capacity <
            engine->semantic_hit_test_requested_result_count)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The retained GPU hit-test token or result capacity is invalid.");
    }
    *complete = 0U;
    if (engine->no_compute_raster_fallback()) {
#if defined(PROGPU_NATIVE_BROWSER)
        if (wait) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_UNSUPPORTED,
                "Browser GPU hit tests must complete on later event-loop turns.");
        }
#endif
        if (!engine->semantic_hit_test_cpu_results_ready ||
            engine->semantic_hit_test_cpu_results.empty()) {
            engine->semantic_hit_test_pending_token = 0U;
            engine->semantic_hit_test_requested_result_count = 0U;
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The CPU fallback hit-test results are unavailable.");
        }
        const auto& mapped = engine->semantic_hit_test_cpu_results;
        *summary = mapped[0];
        const std::uint32_t requested =
            engine->semantic_hit_test_requested_result_count;
        std::uint32_t copied = 0U;
        if (results != nullptr) {
            while (copied < requested && copied + 1U < mapped.size() &&
                   mapped[copied + 1U].hit != 0U) {
                results[copied] = mapped[copied + 1U];
                ++copied;
            }
        }
        *result_count = copied;
        *complete = 1U;
        engine->semantic_hit_test_cpu_results_ready = false;
        engine->semantic_hit_test_pending_token = 0U;
        engine->semantic_hit_test_map_future = 0U;
        engine->semantic_hit_test_pending_bytes = 0U;
        engine->semantic_hit_test_requested_result_count = 0U;
        engine->last_error.clear();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (wait) {
#if defined(PROGPU_NATIVE_BROWSER)
        return engine->fail(
            PROGPU_NATIVE_STATUS_UNSUPPORTED,
            "Browser GPU hit tests must complete on later event-loop turns.");
#elif defined(PROGPU_NATIVE_DAWN_ABI)
        // Wait on the map future, not queue completion: submitted work may
        // finish before its map callback. No event-loop or managed polling spin.
        if (!webgpu::poll_submission(
                engine->instance, engine->device, engine->queue,
                engine->semantic_hit_test_map_future, true)) {
            return engine->fail(
                engine->device_lost ? PROGPU_NATIVE_STATUS_DEVICE_LOST
                                    : PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native GPU hit-test map wait did not complete; the request remains pending.");
        }
#else
        // The pinned blocking poll can fire map callbacks after a GPU wait
        // timeout. Drive real fence progress without entering that path, and
        // observe the map callback, not merely queue or buffer-map state.
        (void)webgpu::poll_queue_completion(true,
            [&]() noexcept {
                return engine->device_lost || webgpu::poll_buffer_map(
                    engine->device, engine->semantic_hit_test_readback_buffer,
                    *engine->semantic_hit_test_map_state) != WGPUBufferMapState_Pending;
            },
            []() noexcept {
                std::this_thread::sleep_for(std::chrono::milliseconds(1));
            });
#endif
    }
    const WGPUBufferMapState state = webgpu::poll_buffer_map(
        engine->device,
        engine->semantic_hit_test_readback_buffer,
        *engine->semantic_hit_test_map_state);
    if (state == WGPUBufferMapState_Pending) {
        if (wait) {
            return engine->fail(
                engine->device_lost ? PROGPU_NATIVE_STATUS_DEVICE_LOST
                                    : PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native GPU hit-test map is still pending after waiting; retain its request token.");
        }
        engine->last_error.clear();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (state != WGPUBufferMapState_Mapped) {
        engine->semantic_hit_test_pending_token = 0U;
        engine->semantic_hit_test_map_future = 0U;
        engine->semantic_hit_test_pending_bytes = 0U;
        engine->semantic_hit_test_requested_result_count = 0U;
        return engine->fail(
            engine->device_lost ? PROGPU_NATIVE_STATUS_DEVICE_LOST
                                : PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The retained GPU hit-test readback map failed.");
    }
    const auto* mapped = static_cast<const progpu_native_hit_test_result*>(
        webgpu::buffer_get_const_mapped_range(
            engine->semantic_hit_test_readback_buffer,
            engine->semantic_hit_test_pending_bytes));
    if (mapped == nullptr) {
        webgpu::buffer_unmap(engine->semantic_hit_test_readback_buffer);
        engine->semantic_hit_test_pending_token = 0U;
        engine->semantic_hit_test_map_future = 0U;
        engine->semantic_hit_test_pending_bytes = 0U;
        engine->semantic_hit_test_requested_result_count = 0U;
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The retained GPU hit-test readback range is unavailable.");
    }

    if (ordered_queries(*engine) && mapped[0].hit == std::numeric_limits<std::uint32_t>::max()) {
        webgpu::buffer_unmap(engine->semantic_hit_test_readback_buffer);
        engine->semantic_hit_test_pending_token = 0U;
        engine->semantic_hit_test_map_future = 0U;
        engine->semantic_hit_test_pending_bytes = 0U;
        engine->semantic_hit_test_requested_result_count = 0U;
        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "Ordered GPU hit-test candidate overflow; no result was published.");
    }
    *summary = mapped[0];
    const std::uint32_t requested =
        engine->semantic_hit_test_requested_result_count;
    std::uint32_t copied = 0U;
    if (results != nullptr) {
        while (copied < requested && mapped[copied + 1U].hit != 0U) {
            results[copied] = mapped[copied + 1U];
            ++copied;
        }
    }
    *result_count = copied;
    *complete = 1U;
    webgpu::buffer_unmap(engine->semantic_hit_test_readback_buffer);
    engine->semantic_hit_test_map_state->completion.store(
        webgpu::buffer_map_pending,
        std::memory_order_relaxed);
    engine->semantic_hit_test_pending_token = 0U;
    engine->semantic_hit_test_map_future = 0U;
    engine->semantic_hit_test_pending_bytes = 0U;
    engine->semantic_hit_test_requested_result_count = 0U;
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

bool prewarm_hit_test(progpu_native_engine& engine, std::uint32_t recipe) noexcept {
    if (engine.no_compute_raster_fallback()) {
        (void)recipe;
        return true;
    }
    if (ordered_queries(engine) || recipe >= 4U || !ensure_hit_test_resources(engine)) {
        return false;
    }
    constexpr std::array<const char*, 4U> entry_points{{
        "cs_point", "cs_bounds", "cs_ellipse", "cs_bounds_window"}};
    WGPUComputePipelineDescriptor descriptor{};
    descriptor.label = webgpu::string_view(
        "ProGPU retained specialized GPU hit-test pipeline");
    descriptor.layout = engine.semantic_hit_test_pipeline_layout;
    descriptor.compute.module = engine.semantic_hit_test_shader;
    descriptor.compute.entryPoint = webgpu::string_view(entry_points[recipe]);
    auto pipeline = engine.pipelines.compute(
        engine.device,
        ::progpu::native::pipeline_family::hit_test,
        descriptor,
        0U,
        recipe);
    if (pipeline == nullptr) {
        return false;
    }
    wgpuComputePipelineRelease(pipeline);
    return true;
}

} // namespace progpu::native::execution

extern "C" {

progpu_native_status progpu_native_engine_begin_hit_test(
    progpu_native_engine* engine,
    const progpu_native_hit_test_query* query,
    std::uint64_t* request_token) {
    return progpu::native::execution::begin_hit_test(
        engine,
        query,
        request_token);
}

progpu_native_status progpu_native_engine_poll_hit_test(
    progpu_native_engine* engine,
    std::uint64_t request_token,
    progpu_native_hit_test_result* results,
    std::uint32_t result_capacity,
    std::uint32_t* result_count,
    progpu_native_hit_test_result* summary,
    std::uint8_t* complete) {
    return progpu::native::execution::poll_hit_test(
        engine,
        request_token,
        results,
        result_capacity,
        result_count,
        summary,
        complete);
}

progpu_native_status progpu_native_engine_wait_hit_test(
    progpu_native_engine* engine,
    std::uint64_t request_token,
    progpu_native_hit_test_result* results,
    std::uint32_t result_capacity,
    std::uint32_t* result_count,
    progpu_native_hit_test_result* summary) {
    std::uint8_t complete = 0U;
    return progpu::native::execution::poll_hit_test(
        engine, request_token, results, result_capacity, result_count,
        summary, &complete, true);
}

progpu_native_status progpu_native_engine_get_hit_test_index(
    progpu_native_engine* engine,
    progpu_native_scene_hit_test_index* index,
    std::uint8_t* has_index,
    std::uint8_t* uploaded) {
    return progpu::native::execution::get_hit_test_index(
        engine, index, has_index, uploaded);
}

} // extern "C"
