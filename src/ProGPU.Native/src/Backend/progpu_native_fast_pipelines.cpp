#include "progpu_native_fast_pipelines.hpp"
#include "progpu_native_pipeline.hpp"

#include "NativeSolidBoxWgsl.generated.hpp"
#include "NativeStrokeWgsl.generated.hpp"
#include "NativeMonotoneAreaWgsl.generated.hpp"
#include "NativeTextureRetainedClipWgsl.generated.hpp"
#include "NativeTextClipWgsl.generated.hpp"
#include "TextUprightWgsl.generated.hpp"
#include "NativeUiBatchWgsl.generated.hpp"

#include <algorithm>
#include <array>

namespace progpu::native::execution {
namespace {

WGPUShaderModule create_wgsl_module(
    WGPUDevice device,
    const unsigned char* bytes,
    std::size_t size,
    const char* label) {
    progpu::native::webgpu::wgsl_source wgsl(bytes, size);
    WGPUShaderModuleDescriptor descriptor{};
    descriptor.nextInChain = wgsl.chain();
    descriptor.label = progpu::native::webgpu::string_view(label);
    return wgpuDeviceCreateShaderModule(device, &descriptor);
}

WGPUBindGroup create_native_fast_bind_group_for_buffer(
    progpu_native_engine& engine,
    WGPUBuffer uniform_buffer,
    WGPUBuffer clip_buffer,
    std::uint64_t clip_buffer_size,
    const char* label) {
    const std::array<WGPUBindGroupEntry, 2U> entries{{
        {nullptr, 0U, uniform_buffer, 0U, sizeof(gpu_uniforms), nullptr, nullptr},
        {nullptr, 1U, clip_buffer, 0U, clip_buffer_size, nullptr, nullptr},
    }};
    WGPUBindGroupDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(label);
    descriptor.layout = engine.native_fast_uniform_layout;
    descriptor.entryCount = entries.size();
    descriptor.entries = entries.data();
    return wgpuDeviceCreateBindGroup(engine.device, &descriptor);
}

WGPUBindGroup create_native_text_clip_bind_group_for_buffer(
    progpu_native_engine& engine,
    WGPUBuffer uniform_buffer,
    WGPUBuffer style_buffer,
    std::uint64_t style_buffer_size,
    WGPUBuffer clip_buffer,
    std::uint64_t clip_buffer_size,
    const char* label) {
    const std::array<WGPUBindGroupEntry, 3U> entries{{
        {nullptr, 0U, uniform_buffer, 0U, sizeof(gpu_uniforms), nullptr, nullptr},
        {nullptr, 1U, style_buffer, 0U, style_buffer_size, nullptr, nullptr},
        {nullptr, 2U, clip_buffer, 0U, clip_buffer_size, nullptr, nullptr},
    }};
    WGPUBindGroupDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(label);
    descriptor.layout = engine.native_text_clip_uniform_layout;
    descriptor.entryCount = entries.size();
    descriptor.entries = entries.data();
    return wgpuDeviceCreateBindGroup(engine.device, &descriptor);
}

} // namespace

bool ensure_native_fast_uniform_layout(progpu_native_engine& engine) {
    if (engine.native_fast_uniform_layout != nullptr) {
        return true;
    }
    std::array<WGPUBindGroupLayoutEntry, 2U> entries{};
    entries[0].binding = 0U;
    entries[0].visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment;
    entries[0].buffer.type = WGPUBufferBindingType_Uniform;
    entries[0].buffer.minBindingSize = sizeof(gpu_uniforms);
    entries[1].binding = 1U;
    entries[1].visibility = WGPUShaderStage_Fragment;
    entries[1].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
    entries[1].buffer.minBindingSize = sizeof(gpu_mask_sampling_uniforms);
    WGPUBindGroupLayoutDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(
        "ProGPU native fast instanced uniform layout");
    descriptor.entryCount = entries.size();
    descriptor.entries = entries.data();
    engine.native_fast_uniform_layout =
        wgpuDeviceCreateBindGroupLayout(engine.device, &descriptor);
    return engine.native_fast_uniform_layout != nullptr;
}

namespace {

bool ensure_native_solid_box_variant(progpu_native_engine& engine, bool opaque) {
    WGPURenderPipeline& slot = opaque
        ? engine.native_solid_box_opaque_pipeline
        : engine.native_solid_box_pipeline;
    if (slot != nullptr) {
        return true;
    }
    if (!ensure_native_fast_uniform_layout(engine)) {
        return false;
    }
    if (engine.native_solid_box_shader == nullptr) {
        engine.native_solid_box_shader = create_wgsl_module(
            engine.device,
            progpu::native::generated::native_solid_box_wgsl,
            progpu::native::generated::native_solid_box_wgsl_size,
            "ProGPU NativeSolidBox.wgsl");
        if (engine.native_solid_box_shader == nullptr) {
            return false;
        }
    }
    WGPUPipelineLayoutDescriptor layout_desc{};
    layout_desc.label = progpu::native::webgpu::string_view(
        "ProGPU native fast instanced pipeline layout");
    layout_desc.bindGroupLayoutCount = 1U;
    layout_desc.bindGroupLayouts = &engine.native_fast_uniform_layout;
    WGPUPipelineLayout pipeline_layout =
        wgpuDeviceCreatePipelineLayout(engine.device, &layout_desc);
    if (pipeline_layout == nullptr) {
        return false;
    }

    const std::array<WGPUVertexAttribute, 6U> box_attrs{{
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 0U, 0U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 16U, 1U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32x2, 32U, 2U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32x2, 40U, 3U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x3, 48U, 4U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 60U, 5U),
    }};
    WGPUVertexBufferLayout box_layout{};
    box_layout.arrayStride = sizeof(gpu_solid_box_instance);
    box_layout.stepMode = WGPUVertexStepMode_Instance;
    box_layout.attributeCount = box_attrs.size();
    box_layout.attributes = box_attrs.data();

    WGPUVertexState vertex_state{};
    vertex_state.module = engine.native_solid_box_shader;
    vertex_state.entryPoint = progpu::native::webgpu::string_view("vs_main");
    vertex_state.bufferCount = 1U;
    vertex_state.buffers = &box_layout;

    WGPUBlendState blend{};
    blend.color.srcFactor = WGPUBlendFactor_SrcAlpha;
    blend.color.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.color.operation = WGPUBlendOperation_Add;
    blend.alpha.srcFactor = WGPUBlendFactor_One;
    blend.alpha.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.alpha.operation = WGPUBlendOperation_Add;

    WGPUColorTargetState target{};
    target.format = engine.target_format;
    target.blend = opaque ? nullptr : &blend;
    target.writeMask = WGPUColorWriteMask_All;

    WGPUFragmentState frag{};
    frag.module = engine.native_solid_box_shader;
    frag.entryPoint = progpu::native::webgpu::string_view(opaque ? "fs_opaque" : "fs_main");
    frag.targetCount = 1U;
    frag.targets = &target;

    WGPURenderPipelineDescriptor desc{};
    desc.label = progpu::native::webgpu::string_view(
        opaque
            ? "ProGPU native instanced opaque solid-box pipeline"
            : "ProGPU native instanced solid-box pipeline");
    desc.layout = pipeline_layout;
    desc.vertex = vertex_state;
    desc.primitive.topology = WGPUPrimitiveTopology_TriangleList;
    desc.primitive.frontFace = WGPUFrontFace_CCW;
    desc.primitive.cullMode = WGPUCullMode_None;
    desc.multisample.count = 1U;
    desc.multisample.mask = 0xFFFFFFFFU;
    desc.fragment = &frag;
    slot = engine.pipelines.render(
        engine.device, ::progpu::native::pipeline_family::native_fast_ui, desc, 0U);
    wgpuPipelineLayoutRelease(pipeline_layout);
    return slot != nullptr;
}

} // namespace

bool ensure_native_solid_box_pipeline(progpu_native_engine& engine) {
    return ensure_native_solid_box_variant(engine, false);
}

bool ensure_native_solid_box_opaque_pipeline(progpu_native_engine& engine) {
    return ensure_native_solid_box_variant(engine, true);
}

bool ensure_native_stroke_pipeline(progpu_native_engine& engine) {
    if (engine.native_stroke_pipeline != nullptr) {
        return true;
    }
    if (!ensure_native_fast_uniform_layout(engine)) {
        return false;
    }
    if (engine.native_stroke_shader == nullptr) {
        engine.native_stroke_shader = create_wgsl_module(
            engine.device,
            progpu::native::generated::native_stroke_wgsl,
            progpu::native::generated::native_stroke_wgsl_size,
            "ProGPU NativeStroke.wgsl");
        if (engine.native_stroke_shader == nullptr) {
            return false;
        }
    }
    WGPUPipelineLayoutDescriptor layout_desc{};
    layout_desc.label = progpu::native::webgpu::string_view(
        "ProGPU native fast instanced pipeline layout");
    layout_desc.bindGroupLayoutCount = 1U;
    layout_desc.bindGroupLayouts = &engine.native_fast_uniform_layout;
    WGPUPipelineLayout pipeline_layout =
        wgpuDeviceCreatePipelineLayout(engine.device, &layout_desc);
    if (pipeline_layout == nullptr) {
        return false;
    }

    WGPUBlendState blend{};
    blend.color.srcFactor = WGPUBlendFactor_SrcAlpha;
    blend.color.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.color.operation = WGPUBlendOperation_Add;
    blend.alpha.srcFactor = WGPUBlendFactor_One;
    blend.alpha.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.alpha.operation = WGPUBlendOperation_Add;

    const std::array<WGPUVertexAttribute, 5U> stroke_attrs{{
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 0U, 0U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 16U, 1U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32, 20U, 2U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 24U, 3U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 28U, 4U),
    }};
    WGPUVertexBufferLayout stroke_layout{};
    stroke_layout.arrayStride = sizeof(gpu_stroke_instance);
    stroke_layout.stepMode = WGPUVertexStepMode_Instance;
    stroke_layout.attributeCount = stroke_attrs.size();
    stroke_layout.attributes = stroke_attrs.data();

    WGPUVertexState vertex_state{};
    vertex_state.module = engine.native_stroke_shader;
    vertex_state.entryPoint = progpu::native::webgpu::string_view("vs_main");
    vertex_state.bufferCount = 1U;
    vertex_state.buffers = &stroke_layout;

    WGPUColorTargetState target{};
    target.format = engine.target_format;
    target.blend = &blend;
    target.writeMask = WGPUColorWriteMask_All;
    WGPUFragmentState frag{};
    frag.module = engine.native_stroke_shader;
    frag.entryPoint = progpu::native::webgpu::string_view("fs_main");
    frag.targetCount = 1U;
    frag.targets = &target;

    WGPURenderPipelineDescriptor desc{};
    desc.label = progpu::native::webgpu::string_view("ProGPU native instanced stroke pipeline");
    desc.layout = pipeline_layout;
    desc.vertex = vertex_state;
    desc.primitive.topology = WGPUPrimitiveTopology_TriangleList;
    desc.primitive.frontFace = WGPUFrontFace_CCW;
    desc.primitive.cullMode = WGPUCullMode_None;
    desc.multisample.count = 1U;
    desc.multisample.mask = 0xFFFFFFFFU;
    desc.fragment = &frag;
    engine.native_stroke_pipeline = engine.pipelines.render(
        engine.device, ::progpu::native::pipeline_family::native_fast_ui, desc, 0U);
    wgpuPipelineLayoutRelease(pipeline_layout);
    return engine.native_stroke_pipeline != nullptr;
}

bool ensure_native_fast_pipelines(progpu_native_engine& engine) {
    return ensure_native_solid_box_pipeline(engine) &&
        ensure_native_solid_box_opaque_pipeline(engine) &&
        ensure_native_stroke_pipeline(engine);
}

bool ensure_native_monotone_area_pipeline(progpu_native_engine& engine) {
    if (engine.native_monotone_area_pipeline != nullptr) {
        return true;
    }
    if (!ensure_native_fast_uniform_layout(engine)) {
        return false;
    }
    if (engine.native_monotone_area_shader == nullptr) {
        engine.native_monotone_area_shader = create_wgsl_module(
            engine.device,
            progpu::native::generated::native_monotone_area_wgsl,
            progpu::native::generated::native_monotone_area_wgsl_size,
            "ProGPU NativeMonotoneArea.wgsl");
        if (engine.native_monotone_area_shader == nullptr) {
            return false;
        }
    }
    WGPUPipelineLayoutDescriptor layout_desc{};
    layout_desc.label = progpu::native::webgpu::string_view(
        "ProGPU native monotone-area pipeline layout");
    layout_desc.bindGroupLayoutCount = 1U;
    layout_desc.bindGroupLayouts = &engine.native_fast_uniform_layout;
    WGPUPipelineLayout pipeline_layout =
        wgpuDeviceCreatePipelineLayout(engine.device, &layout_desc);
    if (pipeline_layout == nullptr) {
        return false;
    }
    const std::array<WGPUVertexAttribute, 6U> attrs{{
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 0U, 0U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 16U, 1U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 32U, 2U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 36U, 3U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 40U, 4U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 44U, 5U),
    }};
    WGPUVertexBufferLayout vbuf_layout{};
    vbuf_layout.arrayStride = sizeof(progpu::native::gpu_monotone_area_instance);
    vbuf_layout.stepMode = WGPUVertexStepMode_Instance;
    vbuf_layout.attributeCount = attrs.size();
    vbuf_layout.attributes = attrs.data();

    WGPUVertexState vertex_state{};
    vertex_state.module = engine.native_monotone_area_shader;
    vertex_state.entryPoint = progpu::native::webgpu::string_view("vs_main");
    vertex_state.bufferCount = 1U;
    vertex_state.buffers = &vbuf_layout;

    WGPUBlendState blend{};
    blend.color.srcFactor = WGPUBlendFactor_SrcAlpha;
    blend.color.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.color.operation = WGPUBlendOperation_Add;
    blend.alpha.srcFactor = WGPUBlendFactor_One;
    blend.alpha.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.alpha.operation = WGPUBlendOperation_Add;

    WGPUColorTargetState target{};
    target.format = engine.target_format;
    target.blend = &blend;
    target.writeMask = WGPUColorWriteMask_All;

    WGPUFragmentState frag{};
    frag.module = engine.native_monotone_area_shader;
    frag.entryPoint = progpu::native::webgpu::string_view("fs_main");
    frag.targetCount = 1U;
    frag.targets = &target;

    WGPURenderPipelineDescriptor desc{};
    desc.label = progpu::native::webgpu::string_view("ProGPU native instanced monotone-area pipeline");
    desc.layout = pipeline_layout;
    desc.vertex = vertex_state;
    desc.primitive.topology = WGPUPrimitiveTopology_TriangleList;
    desc.primitive.frontFace = WGPUFrontFace_CCW;
    desc.primitive.cullMode = WGPUCullMode_None;
    desc.multisample.count = 1U;
    desc.multisample.mask = 0xFFFFFFFFU;
    desc.fragment = &frag;
    engine.native_monotone_area_pipeline = engine.pipelines.render(
        engine.device, ::progpu::native::pipeline_family::native_fast_ui, desc, 0U);
    wgpuPipelineLayoutRelease(pipeline_layout);
    return engine.native_monotone_area_pipeline != nullptr;
}

bool ensure_native_image_clip_pipeline(progpu_native_engine& engine) {
    if (engine.native_image_clip_pipeline != nullptr) {
        return true;
    }
    if (engine.image_texture_layout == nullptr || !ensure_native_fast_uniform_layout(engine)) {
        return false;
    }
    if (engine.native_image_clip_shader == nullptr) {
        engine.native_image_clip_shader = create_wgsl_module(
            engine.device,
            progpu::native::generated::native_texture_retained_clip_wgsl,
            progpu::native::generated::native_texture_retained_clip_wgsl_size,
            "ProGPU NativeTextureRetainedClip.wgsl");
        if (engine.native_image_clip_shader == nullptr) {
            return false;
        }
    }
    const std::array<WGPUBindGroupLayout, 2U> layouts{{
        engine.native_fast_uniform_layout,
        engine.image_texture_layout,
    }};
    WGPUPipelineLayoutDescriptor layout_desc{};
    layout_desc.label = progpu::native::webgpu::string_view(
        "ProGPU native inline-clipped retained image layout");
    layout_desc.bindGroupLayoutCount = layouts.size();
    layout_desc.bindGroupLayouts = layouts.data();
    WGPUPipelineLayout pipeline_layout =
        wgpuDeviceCreatePipelineLayout(engine.device, &layout_desc);
    if (pipeline_layout == nullptr) {
        return false;
    }
    const std::array<WGPUVertexAttribute, 8U> attributes{{
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x2, 0U, 0U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 8U, 1U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x2, 24U, 2U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32, 32U, 3U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x2, 36U, 4U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32, 44U, 5U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32, 48U, 6U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 52U, 7U),
    }};
    WGPUVertexBufferLayout vertex_layout{};
    vertex_layout.arrayStride = sizeof(progpu::native::vector_vertex);
    vertex_layout.stepMode = WGPUVertexStepMode_Vertex;
    vertex_layout.attributeCount = attributes.size();
    vertex_layout.attributes = attributes.data();

    WGPUVertexState vertex_state{};
    vertex_state.module = engine.native_image_clip_shader;
    vertex_state.entryPoint = progpu::native::webgpu::string_view("vs_main");
    vertex_state.bufferCount = 1U;
    vertex_state.buffers = &vertex_layout;

    WGPUBlendState blend{};
    blend.color.srcFactor = WGPUBlendFactor_One;
    blend.color.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.color.operation = WGPUBlendOperation_Add;
    blend.alpha.srcFactor = WGPUBlendFactor_One;
    blend.alpha.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.alpha.operation = WGPUBlendOperation_Add;

    WGPUColorTargetState target{};
    target.format = engine.target_format;
    target.blend = &blend;
    target.writeMask = WGPUColorWriteMask_All;

    WGPUFragmentState frag{};
    frag.module = engine.native_image_clip_shader;
    frag.entryPoint = progpu::native::webgpu::string_view("fs_retained_image_inline_clipped");
    frag.targetCount = 1U;
    frag.targets = &target;

    WGPURenderPipelineDescriptor desc{};
    desc.label = progpu::native::webgpu::string_view("ProGPU native inline-clipped retained image pipeline");
    desc.layout = pipeline_layout;
    desc.vertex = vertex_state;
    desc.primitive.topology = WGPUPrimitiveTopology_TriangleList;
    desc.primitive.frontFace = WGPUFrontFace_CCW;
    desc.primitive.cullMode = WGPUCullMode_None;
    desc.multisample.count = 1U;
    desc.multisample.mask = 0xFFFFFFFFU;
    desc.fragment = &frag;
    engine.native_image_clip_pipeline = engine.pipelines.render(
        engine.device, ::progpu::native::pipeline_family::retained_image, desc, 1U);
    wgpuPipelineLayoutRelease(pipeline_layout);
    return engine.native_image_clip_pipeline != nullptr;
}

bool ensure_native_text_clip_uniform_layout(progpu_native_engine& engine) {
    if (engine.native_text_clip_uniform_layout != nullptr) {
        return true;
    }
    std::array<WGPUBindGroupLayoutEntry, 3U> entries{};
    entries[0].binding = 0U;
    entries[0].visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment;
    entries[0].buffer.type = WGPUBufferBindingType_Uniform;
    entries[0].buffer.minBindingSize = sizeof(gpu_uniforms);
    entries[1].binding = 1U;
    entries[1].visibility = WGPUShaderStage_Vertex;
    entries[1].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
    entries[1].buffer.minBindingSize = sizeof(progpu_native_scene_text_style);
    entries[2].binding = 2U;
    entries[2].visibility = WGPUShaderStage_Fragment;
    entries[2].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
    entries[2].buffer.minBindingSize = sizeof(gpu_mask_sampling_uniforms);
    WGPUBindGroupLayoutDescriptor desc{};
    desc.label = progpu::native::webgpu::string_view(
        "ProGPU native inline-clipped text uniform layout");
    desc.entryCount = entries.size();
    desc.entries = entries.data();
    engine.native_text_clip_uniform_layout =
        wgpuDeviceCreateBindGroupLayout(engine.device, &desc);
    return engine.native_text_clip_uniform_layout != nullptr;
}

bool ensure_native_text_clip_only_pipeline(progpu_native_engine& engine) {
    if (engine.native_text_clip_pipeline != nullptr) {
        return true;
    }
    if (engine.text_atlas_layout == nullptr ||
        !ensure_native_text_clip_uniform_layout(engine)) {
        return false;
    }
    if (engine.native_text_clip_shader == nullptr) {
        engine.native_text_clip_shader = create_wgsl_module(
            engine.device,
            progpu::native::generated::native_text_clip_wgsl,
            progpu::native::generated::native_text_clip_wgsl_size,
            "ProGPU NativeTextClip.wgsl");
        if (engine.native_text_clip_shader == nullptr) {
            return false;
        }
    }
    const std::array<WGPUBindGroupLayout, 2U> layouts{{
        engine.native_text_clip_uniform_layout,
        engine.text_atlas_layout,
    }};
    WGPUPipelineLayoutDescriptor layout_desc{};
    layout_desc.label = progpu::native::webgpu::string_view(
        "ProGPU native inline-clipped text pipeline layout");
    layout_desc.bindGroupLayoutCount = layouts.size();
    layout_desc.bindGroupLayouts = layouts.data();
    WGPUPipelineLayout pipeline_layout =
        wgpuDeviceCreatePipelineLayout(engine.device, &layout_desc);
    if (pipeline_layout == nullptr) {
        return false;
    }

    const std::array<WGPUVertexAttribute, 9U> attributes{{
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x2, 0U, 0U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x2, 8U, 1U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x2, 16U, 2U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 24U, 3U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 40U, 4U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 56U, 5U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 72U, 6U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32, 88U, 7U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 92U, 8U),
    }};
    WGPUVertexBufferLayout vertex_layout{};
    vertex_layout.arrayStride = sizeof(gpu_glyph_instance);
    vertex_layout.stepMode = WGPUVertexStepMode_Instance;
    vertex_layout.attributeCount = attributes.size();
    vertex_layout.attributes = attributes.data();

    WGPUVertexState vertex_state{};
    vertex_state.module = engine.native_text_clip_shader;
    vertex_state.entryPoint = progpu::native::webgpu::string_view("vs_main");
    vertex_state.bufferCount = 1U;
    vertex_state.buffers = &vertex_layout;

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
    fragment_state.module = engine.native_text_clip_shader;
    fragment_state.entryPoint = progpu::native::webgpu::string_view("fs_main");
    fragment_state.targetCount = 1U;
    fragment_state.targets = &color_target;

    WGPURenderPipelineDescriptor desc{};
    desc.label = progpu::native::webgpu::string_view("ProGPU native inline-clipped text pipeline");
    desc.layout = pipeline_layout;
    desc.vertex = vertex_state;
    desc.primitive.topology = WGPUPrimitiveTopology_TriangleList;
    desc.primitive.frontFace = WGPUFrontFace_CCW;
    desc.primitive.cullMode = WGPUCullMode_None;
    desc.multisample.count = 1U;
    desc.multisample.mask = 0xFFFFFFFFU;
    desc.fragment = &fragment_state;
    engine.native_text_clip_pipeline = engine.pipelines.render(
        engine.device, ::progpu::native::pipeline_family::native_fast_ui, desc, 1U);
    wgpuPipelineLayoutRelease(pipeline_layout);
    return engine.native_text_clip_pipeline != nullptr;
}

bool ensure_native_text_upright_pipeline(progpu_native_engine& engine) {
    if (engine.native_text_upright_pipeline != nullptr) {
        return true;
    }
    if (engine.text_atlas_layout == nullptr ||
        !ensure_native_text_clip_uniform_layout(engine)) {
        return false;
    }
    if (engine.native_text_upright_shader == nullptr) {
        engine.native_text_upright_shader = create_wgsl_module(
            engine.device,
            progpu::native::generated::native_text_upright_wgsl,
            progpu::native::generated::native_text_upright_wgsl_size,
            "ProGPU TextUpright.wgsl");
        if (engine.native_text_upright_shader == nullptr) {
            return false;
        }
    }
    const std::array<WGPUBindGroupLayout, 2U> layouts{{
        engine.native_text_clip_uniform_layout,
        engine.text_atlas_layout,
    }};
    WGPUPipelineLayoutDescriptor layout_desc{};
    layout_desc.label = progpu::native::webgpu::string_view(
        "ProGPU native inline-clipped text pipeline layout");
    layout_desc.bindGroupLayoutCount = layouts.size();
    layout_desc.bindGroupLayouts = layouts.data();
    WGPUPipelineLayout pipeline_layout =
        wgpuDeviceCreatePipelineLayout(engine.device, &layout_desc);
    if (pipeline_layout == nullptr) {
        return false;
    }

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

    const std::array<WGPUVertexAttribute, 7U> upright_attrs{{
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x2, 0U, 0U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 8U, 1U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 12U, 2U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 16U, 3U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 20U, 4U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 24U, 5U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 28U, 6U),
    }};
    WGPUVertexBufferLayout upright_layout{};
    upright_layout.arrayStride = sizeof(progpu::native::gpu_upright_glyph_instance);
    upright_layout.stepMode = WGPUVertexStepMode_Instance;
    upright_layout.attributeCount = upright_attrs.size();
    upright_layout.attributes = upright_attrs.data();

    WGPUVertexState upright_vs{};
    upright_vs.module = engine.native_text_upright_shader;
    upright_vs.entryPoint = progpu::native::webgpu::string_view("vs_main");
    upright_vs.bufferCount = 1U;
    upright_vs.buffers = &upright_layout;

    WGPUFragmentState upright_fs{};
    upright_fs.module = engine.native_text_upright_shader;
    upright_fs.entryPoint = progpu::native::webgpu::string_view("fs_main");
    upright_fs.targetCount = 1U;
    upright_fs.targets = &color_target;

    WGPURenderPipelineDescriptor upright_desc{};
    upright_desc.label = progpu::native::webgpu::string_view("ProGPU compact 32-byte upright text pipeline");
    upright_desc.layout = pipeline_layout;
    upright_desc.vertex = upright_vs;
    upright_desc.primitive.topology = WGPUPrimitiveTopology_TriangleList;
    upright_desc.primitive.frontFace = WGPUFrontFace_CCW;
    upright_desc.primitive.cullMode = WGPUCullMode_None;
    upright_desc.multisample.count = 1U;
    upright_desc.multisample.mask = 0xFFFFFFFFU;
    upright_desc.fragment = &upright_fs;
    engine.native_text_upright_pipeline = engine.pipelines.render(
        engine.device, ::progpu::native::pipeline_family::native_fast_ui, upright_desc, 1U);
    wgpuPipelineLayoutRelease(pipeline_layout);
    return engine.native_text_upright_pipeline != nullptr;
}

bool ensure_native_ui_batch_pipeline(progpu_native_engine& engine) {
    if (engine.native_ui_batch_pipeline != nullptr) {
        return true;
    }
    if (engine.text_atlas_layout == nullptr ||
        !ensure_native_text_clip_uniform_layout(engine)) {
        return false;
    }
    if (engine.native_ui_batch_shader == nullptr) {
        engine.native_ui_batch_shader = create_wgsl_module(
            engine.device,
            progpu::native::generated::native_ui_batch_wgsl,
            progpu::native::generated::native_ui_batch_wgsl_size,
            "ProGPU NativeUiBatch.wgsl");
        if (engine.native_ui_batch_shader == nullptr) {
            return false;
        }
    }
    const std::array<WGPUBindGroupLayout, 2U> layouts{{
        engine.native_text_clip_uniform_layout,
        engine.text_atlas_layout,
    }};
    WGPUPipelineLayoutDescriptor layout_desc{};
    layout_desc.label = progpu::native::webgpu::string_view(
        "ProGPU native unified 2D UI batch pipeline layout");
    layout_desc.bindGroupLayoutCount = layouts.size();
    layout_desc.bindGroupLayouts = layouts.data();
    WGPUPipelineLayout pipeline_layout =
        wgpuDeviceCreatePipelineLayout(engine.device, &layout_desc);
    if (pipeline_layout == nullptr) {
        return false;
    }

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

    const std::array<WGPUVertexAttribute, 5U> batch_attrs{{
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Float32x4, 0U, 0U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 16U, 1U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 20U, 2U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 24U, 3U),
        progpu::native::webgpu::vertex_attribute(WGPUVertexFormat_Uint32, 28U, 4U),
    }};
    WGPUVertexBufferLayout batch_layout{};
    batch_layout.arrayStride = sizeof(progpu::native::gpu_ui_batch_instance);
    batch_layout.stepMode = WGPUVertexStepMode_Instance;
    batch_layout.attributeCount = batch_attrs.size();
    batch_layout.attributes = batch_attrs.data();

    WGPUVertexState batch_vs{};
    batch_vs.module = engine.native_ui_batch_shader;
    batch_vs.entryPoint = progpu::native::webgpu::string_view("vs_main");
    batch_vs.bufferCount = 1U;
    batch_vs.buffers = &batch_layout;

    WGPUFragmentState batch_fs{};
    batch_fs.module = engine.native_ui_batch_shader;
    batch_fs.entryPoint = progpu::native::webgpu::string_view("fs_main");
    batch_fs.targetCount = 1U;
    batch_fs.targets = &color_target;

    WGPURenderPipelineDescriptor batch_desc{};
    batch_desc.label = progpu::native::webgpu::string_view("ProGPU unified 2D UI batch pipeline");
    batch_desc.layout = pipeline_layout;
    batch_desc.vertex = batch_vs;
    batch_desc.primitive.topology = WGPUPrimitiveTopology_TriangleList;
    batch_desc.primitive.frontFace = WGPUFrontFace_CCW;
    batch_desc.primitive.cullMode = WGPUCullMode_None;
    batch_desc.multisample.count = 1U;
    batch_desc.multisample.mask = 0xFFFFFFFFU;
    batch_desc.fragment = &batch_fs;
    engine.native_ui_batch_pipeline = engine.pipelines.render(
        engine.device, ::progpu::native::pipeline_family::native_fast_ui, batch_desc, 2U);
    wgpuPipelineLayoutRelease(pipeline_layout);
    return engine.native_ui_batch_pipeline != nullptr;
}

bool ensure_native_text_clip_pipeline(progpu_native_engine& engine) {
    return ensure_native_text_clip_only_pipeline(engine) &&
        ensure_native_text_upright_pipeline(engine);
}

bool ensure_inline_analytic_clip_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_bytes) {
    required_bytes = std::max<std::uint64_t>(
        required_bytes,
        sizeof(gpu_mask_sampling_uniforms));
    auto& scene = *engine.compiled;
    if (scene.inline_analytic_clip_buffer != nullptr &&
        required_bytes <= scene.inline_analytic_clip_buffer_size) {
        return true;
    }
    std::uint64_t new_size = 0U;
    if (!progpu::native::try_calculate_buffer_capacity(
            scene.inline_analytic_clip_buffer_size,
            required_bytes,
            std::max<std::uint64_t>(sizeof(gpu_mask_sampling_uniforms) * 64U, 256U),
            engine.max_buffer_size,
            new_size)) {
        return false;
    }
    WGPUBufferDescriptor desc{};
    desc.label = progpu::native::webgpu::string_view("ProGPU inline analytic clip table");
    desc.usage = WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst;
    desc.size = new_size;
    WGPUBuffer replacement = wgpuDeviceCreateBuffer(engine.device, &desc);
    if (replacement == nullptr) {
        return false;
    }
    if (scene.native_fast_uniform_bind_group != nullptr) {
        wgpuBindGroupRelease(scene.native_fast_uniform_bind_group);
        scene.native_fast_uniform_bind_group = nullptr;
    }
    if (scene.native_text_clip_uniform_bind_group != nullptr) {
        wgpuBindGroupRelease(scene.native_text_clip_uniform_bind_group);
        scene.native_text_clip_uniform_bind_group = nullptr;
    }
    scene.native_text_clip_bound_style_buffer = nullptr;
    engine.release_semantic_layer_inline_clip_bindings();
    if (scene.inline_analytic_clip_buffer != nullptr) {
        wgpuBufferDestroy(scene.inline_analytic_clip_buffer);
        wgpuBufferRelease(scene.inline_analytic_clip_buffer);
    }
    scene.inline_analytic_clip_buffer = replacement;
    scene.inline_analytic_clip_buffer_size = new_size;
    scene.inline_analytic_clip_mirror.invalidate();
    scene.inline_analytic_clip_mirror.invalidate();
    return true;
}

bool ensure_native_fast_uniform_bind_group(progpu_native_engine& engine) {
    if (!ensure_native_fast_uniform_layout(engine)) {
        return false;
    }
    if (!ensure_inline_analytic_clip_buffer(engine, sizeof(gpu_mask_sampling_uniforms))) {
        return false;
    }
    auto& scene = *engine.compiled;
    if (scene.native_fast_uniform_bind_group != nullptr) {
        return true;
    }
    WGPUBuffer uniform_buffer = scene.transform_uniform_buffer != nullptr
        ? scene.transform_uniform_buffer
        : engine.analytic_uniform_buffer;
    if (uniform_buffer == nullptr) {
        return false;
    }
    scene.native_fast_uniform_bind_group = create_native_fast_bind_group_for_buffer(
        engine,
        uniform_buffer,
        scene.inline_analytic_clip_buffer,
        scene.inline_analytic_clip_buffer_size,
        "ProGPU native fast uniform bind group");
    return scene.native_fast_uniform_bind_group != nullptr;
}

bool ensure_native_text_clip_uniform_bind_group(progpu_native_engine& engine) {
    if (!ensure_native_text_clip_uniform_layout(engine)) {
        return false;
    }
    if (!ensure_inline_analytic_clip_buffer(engine, sizeof(gpu_mask_sampling_uniforms))) {
        return false;
    }
    auto& scene = *engine.compiled;
    if (scene.text_style_buffer == nullptr || engine.analytic_uniform_buffer == nullptr) {
        return false;
    }
    if (scene.native_text_clip_uniform_bind_group != nullptr &&
        scene.native_text_clip_bound_style_buffer == scene.text_style_buffer) {
        return true;
    }
    if (scene.native_text_clip_uniform_bind_group != nullptr) {
        wgpuBindGroupRelease(scene.native_text_clip_uniform_bind_group);
        scene.native_text_clip_uniform_bind_group = nullptr;
    }
    scene.native_text_clip_uniform_bind_group =
        create_native_text_clip_bind_group_for_buffer(
            engine,
            engine.analytic_uniform_buffer,
            scene.text_style_buffer,
            scene.text_style_buffer_size,
            scene.inline_analytic_clip_buffer,
            scene.inline_analytic_clip_buffer_size,
            "ProGPU native inline-clipped text uniform bind group");
    scene.native_text_clip_bound_style_buffer =
        scene.native_text_clip_uniform_bind_group != nullptr
            ? scene.text_style_buffer
            : nullptr;
    return scene.native_text_clip_uniform_bind_group != nullptr;
}

bool ensure_semantic_layer_fast_bindings(
    progpu_native_engine& engine,
    semantic_layer_slot& slot) {
    auto& scene = *engine.compiled;
    if (scene.inline_analytic_clip_buffer == nullptr || slot.uniform_buffer == nullptr) {
        return true;
    }
    if (engine.native_fast_uniform_layout != nullptr &&
        (slot.native_fast_uniform_bind_group == nullptr ||
            slot.bound_inline_clip_buffer != scene.inline_analytic_clip_buffer)) {
        if (slot.native_fast_uniform_bind_group != nullptr) {
            wgpuBindGroupRelease(slot.native_fast_uniform_bind_group);
            slot.native_fast_uniform_bind_group = nullptr;
        }
        slot.native_fast_uniform_bind_group = create_native_fast_bind_group_for_buffer(
            engine,
            slot.uniform_buffer,
            scene.inline_analytic_clip_buffer,
            scene.inline_analytic_clip_buffer_size,
            "ProGPU semantic layer fast uniform bind group");
        if (slot.native_fast_uniform_bind_group == nullptr) {
            return false;
        }
    }
    if (engine.native_text_clip_uniform_layout != nullptr &&
        scene.text_style_buffer != nullptr &&
        (slot.native_text_clip_uniform_bind_group == nullptr ||
            slot.bound_inline_clip_buffer != scene.inline_analytic_clip_buffer ||
            slot.bound_native_text_style_buffer != scene.text_style_buffer)) {
        if (slot.native_text_clip_uniform_bind_group != nullptr) {
            wgpuBindGroupRelease(slot.native_text_clip_uniform_bind_group);
            slot.native_text_clip_uniform_bind_group = nullptr;
        }
        slot.native_text_clip_uniform_bind_group =
            create_native_text_clip_bind_group_for_buffer(
                engine,
                slot.uniform_buffer,
                scene.text_style_buffer,
                scene.text_style_buffer_size,
                scene.inline_analytic_clip_buffer,
                scene.inline_analytic_clip_buffer_size,
                "ProGPU semantic layer native text-clip bind group");
        if (slot.native_text_clip_uniform_bind_group == nullptr) {
            return false;
        }
        slot.bound_native_text_style_buffer = scene.text_style_buffer;
    }
    slot.bound_inline_clip_buffer = scene.inline_analytic_clip_buffer;
    return true;
}

bool ensure_solid_box_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_bytes) {
    auto& scene = *engine.compiled;
    required_bytes = std::max<std::uint64_t>(required_bytes, 256U);
    if (scene.solid_box_buffer != nullptr && required_bytes <= scene.solid_box_buffer_size) {
        return true;
    }
    std::uint64_t new_size = 0U;
    if (!progpu::native::try_calculate_buffer_capacity(
            scene.solid_box_buffer_size,
            required_bytes,
            engine.first_buffer_size(64U * 1024U),
            engine.max_buffer_size,
            new_size)) {
        return false;
    }
    WGPUBufferDescriptor desc{};
    desc.label = progpu::native::webgpu::string_view("ProGPU native solid-box instance buffer");
    desc.usage = WGPUBufferUsage_Vertex | WGPUBufferUsage_CopyDst;
    desc.size = new_size;
    WGPUBuffer replacement = wgpuDeviceCreateBuffer(engine.device, &desc);
    if (replacement == nullptr) {
        return false;
    }
    if (scene.solid_box_buffer != nullptr) {
        wgpuBufferDestroy(scene.solid_box_buffer);
        wgpuBufferRelease(scene.solid_box_buffer);
    }
    scene.solid_box_buffer = replacement;
    scene.solid_box_buffer_size = new_size;
    return true;
}

bool ensure_stroke_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_bytes) {
    auto& scene = *engine.compiled;
    required_bytes = std::max<std::uint64_t>(required_bytes, 256U);
    if (scene.stroke_buffer != nullptr && required_bytes <= scene.stroke_buffer_size) {
        return true;
    }
    std::uint64_t new_size = 0U;
    if (!progpu::native::try_calculate_buffer_capacity(
            scene.stroke_buffer_size,
            required_bytes,
            engine.first_buffer_size(64U * 1024U),
            engine.max_buffer_size,
            new_size)) {
        return false;
    }
    WGPUBufferDescriptor desc{};
    desc.label = progpu::native::webgpu::string_view("ProGPU native stroke instance buffer");
    desc.usage = WGPUBufferUsage_Vertex | WGPUBufferUsage_CopyDst;
    desc.size = new_size;
    WGPUBuffer replacement = wgpuDeviceCreateBuffer(engine.device, &desc);
    if (replacement == nullptr) {
        return false;
    }
    if (scene.stroke_buffer != nullptr) {
        wgpuBufferDestroy(scene.stroke_buffer);
        wgpuBufferRelease(scene.stroke_buffer);
    }
    scene.stroke_buffer = replacement;
    scene.stroke_buffer_size = new_size;
    return true;
}

bool ensure_monotone_area_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_bytes) {
    auto& scene = *engine.compiled;
    required_bytes = std::max<std::uint64_t>(required_bytes, 256U);
    if (scene.monotone_area_buffer != nullptr && required_bytes <= scene.monotone_area_buffer_size) {
        return true;
    }
    std::uint64_t new_size = 0U;
    if (!progpu::native::try_calculate_buffer_capacity(
            scene.monotone_area_buffer_size,
            required_bytes,
            engine.first_buffer_size(64U * 1024U),
            engine.max_buffer_size,
            new_size)) {
        return false;
    }
    WGPUBufferDescriptor desc{};
    desc.label = progpu::native::webgpu::string_view("ProGPU native monotone-area instance buffer");
    desc.usage = WGPUBufferUsage_Vertex | WGPUBufferUsage_CopyDst;
    desc.size = new_size;
    WGPUBuffer replacement = wgpuDeviceCreateBuffer(engine.device, &desc);
    if (replacement == nullptr) {
        return false;
    }
    if (scene.monotone_area_buffer != nullptr) {
        wgpuBufferDestroy(scene.monotone_area_buffer);
        wgpuBufferRelease(scene.monotone_area_buffer);
    }
    scene.monotone_area_buffer = replacement;
    scene.monotone_area_buffer_size = new_size;
    return true;
}

} // namespace progpu::native::execution
