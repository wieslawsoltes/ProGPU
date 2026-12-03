#include "progpu_native.h"
#include "progpu_native_geometry_spline.hpp"
#include "progpu_native_gpu_records.hpp"
#include "NativeVectorSolidRectWgsl.generated.hpp"
#include "VectorWgsl.generated.hpp"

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
#include "progpu_native_pipeline.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <string>

using progpu::native::gpu_brush_size;
using progpu::native::gpu_uniforms;
using progpu::native::initial_brush_buffer_size;

WGPUTextureFormat texture_format(std::uint32_t value) noexcept {
    switch (value) {
        case PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM:
            return WGPUTextureFormat_RGBA8Unorm;
        case PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM:
            return WGPUTextureFormat_BGRA8Unorm;
        case PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM_SRGB:
            return WGPUTextureFormat_RGBA8UnormSrgb;
        case PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM_SRGB:
            return WGPUTextureFormat_BGRA8UnormSrgb;
        default:
            return WGPUTextureFormat_Undefined;
    }
}

void set_identity(float* matrix) noexcept {
    std::fill_n(matrix, 16U, 0.0F);
    matrix[0] = 1.0F;
    matrix[5] = 1.0F;
    matrix[10] = 1.0F;
    matrix[15] = 1.0F;
}

gpu_uniforms create_uniforms(
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale) noexcept {
    gpu_uniforms uniforms{};
    set_identity(uniforms.projection);
    set_identity(uniforms.model_view_projection);
    set_identity(uniforms.view);

    const float logical_width = static_cast<float>(width) / dpi_scale;
    const float logical_height = static_cast<float>(height) / dpi_scale;
    uniforms.projection[0] = 2.0F / logical_width;
    uniforms.projection[5] = -2.0F / logical_height;
    uniforms.projection[10] = -1.0F;
    uniforms.projection[12] = -1.0F;
    uniforms.projection[13] = 1.0F;
    uniforms.canvas_size[0] = logical_width;
    uniforms.canvas_size[1] = logical_height;
    uniforms.dpi_scale = dpi_scale;
    // Negative values are the actual encoded physical viewport for explicit
    // source coverage. Positive pad1 remains the shared static stroke cache.
    uniforms.pad1[0] = -static_cast<float>(width);
    uniforms.pad1[1] = -static_cast<float>(height);
    return uniforms;
}

bool ensure_vector_shader(progpu_native_engine& engine) {
    if (engine.shader != nullptr) {
        return true;
    }
    progpu::native::webgpu::wgsl_source wgsl(
        progpu::native::generated::vector_wgsl,
        progpu::native::generated::vector_wgsl_size);
    WGPUShaderModuleDescriptor shader_descriptor{};
    shader_descriptor.nextInChain = wgsl.chain();
    shader_descriptor.label = progpu::native::webgpu::string_view("ProGPU shared Vector.wgsl");
    engine.shader = wgpuDeviceCreateShaderModule(
        engine.device,
        &shader_descriptor);
    return engine.shader != nullptr;
}

// The engine's eager resources: the frame uniform layout and its binding.
// Both the vector shader and the solid rectangle pipeline are made lazily on
// first use or by the prewarm, so engine creation compiles zero shaders/pipelines.
bool create_pipeline(progpu_native_engine& engine) {
    WGPUBindGroupLayoutEntry uniform_entry{};
    uniform_entry.binding = 0U;
    uniform_entry.visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment;
    uniform_entry.buffer.type = WGPUBufferBindingType_Uniform;
    uniform_entry.buffer.minBindingSize = sizeof(gpu_uniforms);
    WGPUBindGroupLayoutDescriptor uniform_layout_descriptor{};
    uniform_layout_descriptor.label = progpu::native::webgpu::string_view("ProGPU native frame uniform layout");
    uniform_layout_descriptor.entryCount = 1U;
    uniform_layout_descriptor.entries = &uniform_entry;
    engine.uniform_layout = wgpuDeviceCreateBindGroupLayout(engine.device, &uniform_layout_descriptor);
    if (engine.uniform_layout == nullptr) {
        return false;
    }
    return create_frame_uniform_binding(engine);
}

bool ensure_solid_pipeline(progpu_native_engine& engine) {
    if (engine.pipeline != nullptr) {
        return true;
    }
    if (engine.uniform_layout == nullptr) {
        return false;
    }
    if (engine.solid_rect_shader == nullptr) {
        progpu::native::webgpu::wgsl_source wgsl(
            progpu::native::generated::native_vector_solid_rect_wgsl,
            progpu::native::generated::native_vector_solid_rect_wgsl_size);
        WGPUShaderModuleDescriptor shader_descriptor{};
        shader_descriptor.nextInChain = wgsl.chain();
        shader_descriptor.label = progpu::native::webgpu::string_view("ProGPU NativeVectorSolidRect.wgsl");
        engine.solid_rect_shader = wgpuDeviceCreateShaderModule(
            engine.device,
            &shader_descriptor);
        if (engine.solid_rect_shader == nullptr) {
            return false;
        }
    }
    WGPUPipelineLayoutDescriptor layout_descriptor{};
    layout_descriptor.label = progpu::native::webgpu::string_view("ProGPU native solid rectangle layout");
    layout_descriptor.bindGroupLayoutCount = 1U;
    layout_descriptor.bindGroupLayouts = &engine.uniform_layout;
    WGPUPipelineLayout pipeline_layout = wgpuDeviceCreatePipelineLayout(engine.device, &layout_descriptor);
    if (pipeline_layout == nullptr) {
        return false;
    }
    const std::array<WGPUVertexAttribute, 8U> attributes{{
        progpu::native::webgpu::vertex_attribute(
            WGPUVertexFormat_Float32x2, 0U, 0U),
        progpu::native::webgpu::vertex_attribute(
            WGPUVertexFormat_Float32x4, 8U, 1U),
        progpu::native::webgpu::vertex_attribute(
            WGPUVertexFormat_Float32x2, 24U, 2U),
        progpu::native::webgpu::vertex_attribute(
            WGPUVertexFormat_Float32, 32U, 3U),
        progpu::native::webgpu::vertex_attribute(
            WGPUVertexFormat_Float32x2, 36U, 4U),
        progpu::native::webgpu::vertex_attribute(
            WGPUVertexFormat_Float32, 44U, 5U),
        progpu::native::webgpu::vertex_attribute(
            WGPUVertexFormat_Float32, 48U, 6U),
        progpu::native::webgpu::vertex_attribute(
            WGPUVertexFormat_Float32, 52U, 7U)
    }};
    WGPUVertexBufferLayout vertex_buffer_layout{};
    vertex_buffer_layout.arrayStride = sizeof(progpu::native::vector_vertex);
    vertex_buffer_layout.stepMode = WGPUVertexStepMode_Vertex;
    vertex_buffer_layout.attributeCount = attributes.size();
    vertex_buffer_layout.attributes = attributes.data();

    WGPUVertexState vertex_state{};
    vertex_state.module = engine.solid_rect_shader;
    vertex_state.entryPoint = progpu::native::webgpu::string_view("vs_solid_rect");
    vertex_state.bufferCount = 1U;
    vertex_state.buffers = &vertex_buffer_layout;

    WGPUBlendState blend{};
    blend.color.srcFactor = WGPUBlendFactor_SrcAlpha;
    blend.color.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.color.operation = WGPUBlendOperation_Add;
    blend.alpha.srcFactor = WGPUBlendFactor_One;
    blend.alpha.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.alpha.operation = WGPUBlendOperation_Add;

    WGPUColorTargetState color_target{};
    color_target.format = engine.target_format;
    color_target.blend = &blend;
    color_target.writeMask = WGPUColorWriteMask_All;

    WGPUFragmentState fragment_state{};
    fragment_state.module = engine.solid_rect_shader;
    fragment_state.entryPoint = progpu::native::webgpu::string_view("fs_solid_rect_main_unmasked");
    fragment_state.targetCount = 1U;
    fragment_state.targets = &color_target;

    WGPURenderPipelineDescriptor pipeline_descriptor{};
    pipeline_descriptor.label = progpu::native::webgpu::string_view("ProGPU native solid rectangle pipeline");
    pipeline_descriptor.vertex = vertex_state;
    pipeline_descriptor.primitive.topology = WGPUPrimitiveTopology_TriangleList;
    pipeline_descriptor.primitive.frontFace = WGPUFrontFace_CCW;
    pipeline_descriptor.primitive.cullMode = WGPUCullMode_None;
    pipeline_descriptor.multisample.count = 1U;
    pipeline_descriptor.multisample.mask = 0xFFFFFFFFU;
    pipeline_descriptor.fragment = &fragment_state;
    pipeline_descriptor.layout = pipeline_layout;
    engine.pipeline = engine.pipelines.render(engine.device, ::progpu::native::pipeline_family::solid_rectangle, pipeline_descriptor);
    wgpuPipelineLayoutRelease(pipeline_layout);
    // A nested picture engine that borrowed a parent without this pipeline
    // owns the one it made.
    engine.owns_solid_pipeline = engine.pipeline != nullptr;
    return engine.pipeline != nullptr;
}

bool create_frame_uniform_binding(progpu_native_engine& engine) {
    if (engine.uniform_layout == nullptr) return false;

    WGPUBufferDescriptor uniform_descriptor{};
    uniform_descriptor.label = progpu::native::webgpu::string_view("ProGPU native frame uniforms");
    uniform_descriptor.usage = WGPUBufferUsage_Uniform | WGPUBufferUsage_CopyDst;
    uniform_descriptor.size = sizeof(gpu_uniforms);
    engine.uniform_buffer = wgpuDeviceCreateBuffer(
        engine.device,
        &uniform_descriptor);
    if (engine.uniform_buffer == nullptr) {
        return false;
    }

    WGPUBindGroupEntry uniform_entry{};
    uniform_entry.binding = 0U;
    uniform_entry.buffer = engine.uniform_buffer;
    uniform_entry.size = sizeof(gpu_uniforms);
    WGPUBindGroupDescriptor bind_group_descriptor{};
    bind_group_descriptor.label = progpu::native::webgpu::string_view("ProGPU native frame uniform bind group");
    bind_group_descriptor.layout = engine.uniform_layout;
    bind_group_descriptor.entryCount = 1U;
    bind_group_descriptor.entries = &uniform_entry;
    engine.uniform_bind_group = wgpuDeviceCreateBindGroup(
        engine.device,
        &bind_group_descriptor);
    return engine.uniform_bind_group != nullptr;
}

WGPUBindGroup create_analytic_uniform_bind_group_for_buffer(
    progpu_native_engine& engine,
    WGPUBuffer uniform_buffer,
    WGPUBuffer brush_buffer,
    std::uint64_t brush_buffer_size,
    WGPUBuffer gradient_buffer,
    std::uint64_t gradient_buffer_size,
    const char* label) {
    const std::array<WGPUBindGroupEntry, 3U> entries{{
        {nullptr, 0U, uniform_buffer, 0U, sizeof(gpu_uniforms),
            nullptr, nullptr},
        {nullptr, 1U, brush_buffer, 0U, brush_buffer_size,
            nullptr, nullptr},
        {nullptr, 2U, gradient_buffer, 0U, gradient_buffer_size,
            nullptr, nullptr}
    }};
    WGPUBindGroupDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(label);
    descriptor.layout = engine.analytic_uniform_layout;
    descriptor.entryCount = entries.size();
    descriptor.entries = entries.data();
    return wgpuDeviceCreateBindGroup(engine.device, &descriptor);
}

WGPUBindGroup create_analytic_uniform_bind_group(
    progpu_native_engine& engine,
    WGPUBuffer brush_buffer,
    std::uint64_t brush_buffer_size) {
    return create_analytic_uniform_bind_group_for_buffer(
        engine,
        engine.analytic_uniform_buffer,
        brush_buffer,
        brush_buffer_size,
        engine.compiled->analytic_gradient_buffer,
        engine.compiled->analytic_gradient_buffer_size,
        "ProGPU native analytic bind group");
}

bool ensure_analytic_material_buffers(
    progpu_native_engine& engine,
    std::uint64_t required_brush_size,
    std::uint64_t required_gradient_size) {
    required_brush_size = std::max<std::uint64_t>(
        required_brush_size,
        gpu_brush_size);
    required_gradient_size = std::max<std::uint64_t>(
        required_gradient_size,
        sizeof(progpu_native_scene_gradient_stop));
    if (required_brush_size <= engine.compiled->analytic_brush_buffer_size &&
        required_gradient_size <= engine.compiled->analytic_gradient_buffer_size &&
        engine.compiled->analytic_brush_buffer != nullptr &&
        engine.compiled->analytic_gradient_buffer != nullptr &&
        engine.compiled->analytic_uniform_bind_group != nullptr) {
        return true;
    }

    const auto grow_capacity = [](
        std::uint64_t current,
        std::uint64_t initial,
        std::uint64_t required,
        std::uint64_t& result) noexcept {
        result = std::max(initial, current);
        while (result < required) {
            if (result > std::numeric_limits<std::uint64_t>::max() / 2U) {
                return false;
            }
            result *= 2U;
        }
        return true;
    };
    std::uint64_t new_brush_size = 0U;
    std::uint64_t new_gradient_size = 0U;
    if (!grow_capacity(
            engine.compiled->analytic_brush_buffer_size,
            engine.first_buffer_size(initial_brush_buffer_size),
            required_brush_size,
            new_brush_size) ||
        !grow_capacity(
            engine.compiled->analytic_gradient_buffer_size,
            sizeof(progpu_native_scene_gradient_stop),
            required_gradient_size,
            new_gradient_size)) {
        return false;
    }

    const bool replace_brush = engine.compiled->analytic_brush_buffer == nullptr ||
        new_brush_size != engine.compiled->analytic_brush_buffer_size;
    const bool replace_gradient = engine.compiled->analytic_gradient_buffer == nullptr ||
        new_gradient_size != engine.compiled->analytic_gradient_buffer_size;
    WGPUBuffer replacement_brush = nullptr;
    WGPUBuffer replacement_gradient = nullptr;
    if (replace_brush) {
        WGPUBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native retained brush table");
        descriptor.usage = WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst;
        descriptor.size = new_brush_size;
        replacement_brush = wgpuDeviceCreateBuffer(engine.device, &descriptor);
        if (replacement_brush == nullptr) {
            return false;
        }
    }
    if (replace_gradient) {
        WGPUBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native retained gradient stops");
        descriptor.usage = WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst;
        descriptor.size = new_gradient_size;
        replacement_gradient = wgpuDeviceCreateBuffer(
            engine.device,
            &descriptor);
        if (replacement_gradient == nullptr) {
            if (replacement_brush != nullptr) {
                wgpuBufferDestroy(replacement_brush);
                wgpuBufferRelease(replacement_brush);
            }
            return false;
        }
    }
    WGPUBuffer selected_brush = replace_brush
        ? replacement_brush
        : engine.compiled->analytic_brush_buffer;
    WGPUBuffer selected_gradient = replace_gradient
        ? replacement_gradient
        : engine.compiled->analytic_gradient_buffer;
    // A retained group's compiled scene names its transform slot (#470).
    WGPUBindGroup replacement_group =
        create_analytic_uniform_bind_group_for_buffer(
            engine,
            engine.compiled->transform_uniform_buffer != nullptr
                ? engine.compiled->transform_uniform_buffer
                : engine.analytic_uniform_buffer,
            selected_brush,
            new_brush_size,
            selected_gradient,
            new_gradient_size,
            "ProGPU native analytic bind group");
    if (replacement_group == nullptr) {
        if (replacement_gradient != nullptr) {
            wgpuBufferDestroy(replacement_gradient);
            wgpuBufferRelease(replacement_gradient);
        }
        if (replacement_brush != nullptr) {
            wgpuBufferDestroy(replacement_brush);
            wgpuBufferRelease(replacement_brush);
        }
        return false;
    }

    engine.release_semantic_layer_analytic_bindings();
    engine.release_glyph_paint_uniform_bindings();
    if (engine.compiled->analytic_uniform_bind_group != nullptr) {
        wgpuBindGroupRelease(engine.compiled->analytic_uniform_bind_group);
    }
    if (replace_brush && engine.compiled->analytic_brush_buffer != nullptr) {
        wgpuBufferDestroy(engine.compiled->analytic_brush_buffer);
        wgpuBufferRelease(engine.compiled->analytic_brush_buffer);
    }
    if (replace_gradient && engine.compiled->analytic_gradient_buffer != nullptr) {
        wgpuBufferDestroy(engine.compiled->analytic_gradient_buffer);
        wgpuBufferRelease(engine.compiled->analytic_gradient_buffer);
    }
    engine.compiled->analytic_brush_buffer = selected_brush;
    engine.compiled->analytic_brush_buffer_size = new_brush_size;
    engine.compiled->analytic_gradient_buffer = selected_gradient;
    engine.compiled->analytic_gradient_buffer_size = new_gradient_size;
    engine.compiled->analytic_uniform_bind_group = replacement_group;
    engine.compiled->analytic_material_owner_hash = 0U;
    return true;
}

bool ensure_analytic_brush_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_size) {
    return ensure_analytic_material_buffers(
        engine,
        required_size,
        std::max<std::uint64_t>(
            engine.compiled->analytic_gradient_buffer_size,
            sizeof(progpu_native_scene_gradient_stop)));
}

bool create_analytic_pipeline(progpu_native_engine& engine) {
    if (engine.analytic_pipeline != nullptr) {
        return create_analytic_resources(engine);
    }
    if (engine.borrowed_analytic_pipeline != nullptr) {
        if (!create_analytic_resources(engine)) {
            return false;
        }
        engine.analytic_pipeline = engine.borrowed_analytic_pipeline;
        return true;
    }
    if (!create_analytic_bind_group_layouts(engine)) {
        return false;
    }
    const std::array<WGPUBindGroupLayout, 2U> layouts{{
        engine.analytic_uniform_layout,
        engine.analytic_atlas_layout
    }};
    WGPUPipelineLayoutDescriptor layout_descriptor{};
    layout_descriptor.label = progpu::native::webgpu::string_view(
        "ProGPU native vector pipeline layout");
    layout_descriptor.bindGroupLayoutCount = layouts.size();
    layout_descriptor.bindGroupLayouts = layouts.data();
    WGPUPipelineLayout pipeline_layout = wgpuDeviceCreatePipelineLayout(
        engine.device,
        &layout_descriptor);
    if (pipeline_layout == nullptr) {
        return false;
    }
    auto& cache = progpu::native::shared_device_pipeline_cache::instance();
    WGPURenderPipeline pipeline = cache.get(
        engine.device, engine.target_format,
        progpu::native::shared_pipeline_kind::analytic);
    if (pipeline == nullptr) {
        if (!ensure_vector_shader(engine)) {
            wgpuPipelineLayoutRelease(pipeline_layout);
            return false;
        }
        const std::array<WGPUVertexAttribute, 8U> attributes{{
            progpu::native::webgpu::vertex_attribute(
                WGPUVertexFormat_Float32x2, 0U, 0U),
            progpu::native::webgpu::vertex_attribute(
                WGPUVertexFormat_Float32x4, 8U, 1U),
            progpu::native::webgpu::vertex_attribute(
                WGPUVertexFormat_Float32x2, 24U, 2U),
            progpu::native::webgpu::vertex_attribute(
                WGPUVertexFormat_Float32, 32U, 3U),
            progpu::native::webgpu::vertex_attribute(
                WGPUVertexFormat_Float32x2, 36U, 4U),
            progpu::native::webgpu::vertex_attribute(
                WGPUVertexFormat_Float32, 44U, 5U),
            progpu::native::webgpu::vertex_attribute(
                WGPUVertexFormat_Float32, 48U, 6U),
            progpu::native::webgpu::vertex_attribute(
                WGPUVertexFormat_Float32, 52U, 7U)
        }};
        WGPUVertexBufferLayout vertex_buffer_layout{};
        vertex_buffer_layout.arrayStride = sizeof(progpu::native::vector_vertex);
        vertex_buffer_layout.stepMode = WGPUVertexStepMode_Vertex;
        vertex_buffer_layout.attributeCount = attributes.size();
        vertex_buffer_layout.attributes = attributes.data();

        WGPUVertexState vertex_state{};
        vertex_state.module = engine.shader;
        vertex_state.entryPoint = progpu::native::webgpu::string_view("vs_main");
        vertex_state.bufferCount = 1U;
        vertex_state.buffers = &vertex_buffer_layout;

        WGPUBlendState blend{};
        blend.color.srcFactor = WGPUBlendFactor_SrcAlpha;
        blend.color.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
        blend.color.operation = WGPUBlendOperation_Add;
        blend.alpha.srcFactor = WGPUBlendFactor_One;
        blend.alpha.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
        blend.alpha.operation = WGPUBlendOperation_Add;

        WGPUColorTargetState color_target{};
        color_target.format = engine.target_format;
        color_target.blend = &blend;
        color_target.writeMask = WGPUColorWriteMask_All;

        WGPUFragmentState fragment_state{};
        fragment_state.module = engine.shader;
        fragment_state.entryPoint = progpu::native::webgpu::string_view("fs_main_unmasked");
        fragment_state.targetCount = 1U;
        fragment_state.targets = &color_target;

        WGPURenderPipelineDescriptor pipeline_descriptor{};
        pipeline_descriptor.label = progpu::native::webgpu::string_view("ProGPU native analytic primitive pipeline");
        pipeline_descriptor.layout = pipeline_layout;
        pipeline_descriptor.vertex = vertex_state;
        pipeline_descriptor.primitive.topology = WGPUPrimitiveTopology_TriangleList;
        pipeline_descriptor.primitive.frontFace = WGPUFrontFace_CCW;
        pipeline_descriptor.primitive.cullMode = WGPUCullMode_None;
        pipeline_descriptor.multisample.count = 1U;
        pipeline_descriptor.multisample.mask = 0xFFFFFFFFU;
        pipeline_descriptor.fragment = &fragment_state;
        pipeline = engine.pipelines.render(
            engine.device,
            ::progpu::native::pipeline_family::analytic_primitive,
            pipeline_descriptor);
        cache.put(
            engine.device, engine.target_format,
            progpu::native::shared_pipeline_kind::analytic,
            pipeline);
    }
    wgpuPipelineLayoutRelease(pipeline_layout);
    if (pipeline == nullptr) {
        return false;
    }

    if (!create_analytic_resources(engine)) {
        wgpuRenderPipelineRelease(pipeline);
        return false;
    }
    // A non-null pipeline is used as readiness by existing vector/path
    // callers. Publish it only after its original resource tail completes.
    engine.analytic_pipeline = pipeline;
    return true;
}

bool create_analytic_resources(progpu_native_engine& engine) {
    if (engine.analytic_resources_ready) return true;
    if (!create_analytic_bind_group_layouts(engine) ||
        engine.analytic_uniform_buffer != nullptr || engine.compiled->analytic_gradient_buffer != nullptr ||
        engine.analytic_sentinel_texture != nullptr || engine.analytic_sentinel_texture_view != nullptr ||
        engine.analytic_sentinel_sampler != nullptr || engine.analytic_atlas_bind_group != nullptr)
        return false;

    WGPUBufferDescriptor uniform_descriptor{};
    uniform_descriptor.label = progpu::native::webgpu::string_view("ProGPU native analytic frame uniforms");
    uniform_descriptor.usage = WGPUBufferUsage_Uniform | WGPUBufferUsage_CopyDst;
    uniform_descriptor.size = sizeof(gpu_uniforms);
    engine.analytic_uniform_buffer = wgpuDeviceCreateBuffer(
        engine.device,
        &uniform_descriptor);

    WGPUBufferDescriptor gradient_descriptor{};
    gradient_descriptor.label = progpu::native::webgpu::string_view("ProGPU native analytic gradient sentinel");
    gradient_descriptor.usage = WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst;
    gradient_descriptor.size = 32U;
    engine.compiled->analytic_gradient_buffer = wgpuDeviceCreateBuffer(
        engine.device,
        &gradient_descriptor);

    if (engine.analytic_uniform_buffer == nullptr ||
        engine.compiled->analytic_gradient_buffer == nullptr) {
        return false;
    }
    engine.compiled->analytic_gradient_buffer_size = 32U;

    WGPUTextureDescriptor texture_descriptor{};
    texture_descriptor.label = progpu::native::webgpu::string_view("ProGPU native analytic sentinel texture");
    texture_descriptor.usage = WGPUTextureUsage_TextureBinding;
    texture_descriptor.dimension = WGPUTextureDimension_2D;
    texture_descriptor.size = {1U, 1U, 1U};
    texture_descriptor.format = WGPUTextureFormat_RGBA8Unorm;
    texture_descriptor.mipLevelCount = 1U;
    texture_descriptor.sampleCount = 1U;
    engine.analytic_sentinel_texture = wgpuDeviceCreateTexture(
        engine.device,
        &texture_descriptor);
    if (engine.analytic_sentinel_texture == nullptr) {
        return false;
    }
    engine.analytic_sentinel_texture_view = wgpuTextureCreateView(
        engine.analytic_sentinel_texture,
        nullptr);

    WGPUSamplerDescriptor sampler_descriptor{};
    sampler_descriptor.label = progpu::native::webgpu::string_view("ProGPU native analytic sentinel sampler");
    sampler_descriptor.addressModeU = WGPUAddressMode_ClampToEdge;
    sampler_descriptor.addressModeV = WGPUAddressMode_ClampToEdge;
    sampler_descriptor.addressModeW = WGPUAddressMode_ClampToEdge;
    sampler_descriptor.magFilter = WGPUFilterMode_Nearest;
    sampler_descriptor.minFilter = WGPUFilterMode_Nearest;
    sampler_descriptor.mipmapFilter = WGPUMipmapFilterMode_Nearest;
    sampler_descriptor.lodMinClamp = 0.0F;
    sampler_descriptor.lodMaxClamp = 0.0F;
    sampler_descriptor.maxAnisotropy = 1U;
    engine.analytic_sentinel_sampler = wgpuDeviceCreateSampler(
        engine.device,
        &sampler_descriptor);
    if (engine.analytic_sentinel_texture_view == nullptr ||
        engine.analytic_sentinel_sampler == nullptr) {
        return false;
    }

    if (!ensure_analytic_brush_buffer(engine, gpu_brush_size)) {
        return false;
    }

    std::array<std::byte, gpu_brush_size> solid_brush{};
    constexpr float opacity = 1.0F;
    std::memcpy(solid_brush.data() + 4U, &opacity, sizeof(opacity));
    wgpuQueueWriteBuffer(
        engine.queue,
        engine.compiled->analytic_brush_buffer,
        0U,
        solid_brush.data(),
        solid_brush.size());
    std::array<std::byte, 32U> gradient_sentinel{};
    wgpuQueueWriteBuffer(
        engine.queue,
        engine.compiled->analytic_gradient_buffer,
        0U,
        gradient_sentinel.data(),
        gradient_sentinel.size());
    engine.compiled->analytic_material_owner_hash = 0U;

    const std::array<WGPUBindGroupEntry, 2U> atlas_entries{{
        {nullptr, 0U, nullptr, 0U, 0U,
            engine.analytic_sentinel_sampler, nullptr},
        {nullptr, 1U, nullptr, 0U, 0U,
            nullptr, engine.analytic_sentinel_texture_view}
    }};
    WGPUBindGroupDescriptor atlas_bind_group_descriptor{};
    atlas_bind_group_descriptor.label =
        progpu::native::webgpu::string_view(
            "ProGPU native analytic atlas sentinel bind group");
    atlas_bind_group_descriptor.layout = engine.analytic_atlas_layout;
    atlas_bind_group_descriptor.entryCount = atlas_entries.size();
    atlas_bind_group_descriptor.entries = atlas_entries.data();
    engine.analytic_atlas_bind_group = wgpuDeviceCreateBindGroup(
        engine.device,
        &atlas_bind_group_descriptor);

    engine.analytic_resources_ready = engine.analytic_atlas_bind_group != nullptr;
    return engine.analytic_resources_ready;
}
