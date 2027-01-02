#include "progpu_native.h"
#include "progpu_native_geometry_spline.hpp"
#include "progpu_native_gpu_records.hpp"
#include "GlyphRasterizerWgsl.generated.hpp"
#include "BinaryGlyphRasterizerWgsl.generated.hpp"
#include "PathRasterizerWgsl.generated.hpp"
#include "NativePathRasterFallbackWgsl.generated.hpp"
#include "PathSignedWindingCoverageWgsl.generated.hpp"
#include "PathSignedWindingEvaluateWgsl.generated.hpp"
#include "PathSignedWindingLeafWgsl.generated.hpp"
#include "NativePathScatterWgsl.generated.hpp"
#include "TextWgsl.generated.hpp"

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

#include <array>
#include <string_view>
#include <cstdint>
#include <limits>

using progpu::native::gpu_glyph_record;
using progpu::native::gpu_glyph_uniforms;
using progpu::native::gpu_path_record;
using progpu::native::gpu_path_uniforms;
using progpu::native::gpu_uniforms;
using progpu::native::native_initial_atlas_size;

namespace {

progpu::native::webgpu::texture_usage_flags glyph_atlas_usage(
    bool raster_shader_fallback) noexcept {
    using usage_flags = progpu::native::webgpu::texture_usage_flags;
    usage_flags usage =
        static_cast<usage_flags>(WGPUTextureUsage_TextureBinding) |
        static_cast<usage_flags>(WGPUTextureUsage_CopyDst) |
        // A growing atlas copies the coverage it keeps into the larger one.
        static_cast<usage_flags>(WGPUTextureUsage_CopySrc);
    if (raster_shader_fallback) {
        usage |= static_cast<usage_flags>(
            WGPUTextureUsage_RenderAttachment);
    }
    return usage;
}

WGPUBindGroup create_text_uniform_bind_group(
    progpu_native_engine& engine,
    WGPUBuffer style_buffer,
    std::uint64_t style_buffer_size,
    const char* label) {
    const std::array<WGPUBindGroupEntry, 2U> entries{{
        {nullptr, 0U, engine.analytic_uniform_buffer, 0U,
            sizeof(gpu_uniforms), nullptr, nullptr},
        {nullptr, 1U, style_buffer, 0U,
            style_buffer_size, nullptr, nullptr}
    }};
    WGPUBindGroupDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(label);
    descriptor.layout = engine.text_uniform_layout;
    descriptor.entryCount = entries.size();
    descriptor.entries = entries.data();
    return wgpuDeviceCreateBindGroup(engine.device, &descriptor);
}

WGPUBindGroup create_text_atlas_bind_group(
    progpu_native_engine& engine,
    const char* label) {
    if (engine.glyph_atlas_sampler == nullptr ||
        engine.glyph_atlas_texture_view == nullptr ||
        engine.text_atlas_layout == nullptr) {
        return nullptr;
    }
    WGPUTextureView color_view = engine.color_glyph_atlas_texture_view !=
            nullptr
        ? engine.color_glyph_atlas_texture_view
        : engine.analytic_sentinel_texture_view;
    if (color_view == nullptr) {
        return nullptr;
    }
    const std::array<WGPUBindGroupEntry, 3U> entries{{
        {nullptr, 0U, nullptr, 0U, 0U,
            engine.glyph_atlas_sampler, nullptr},
        {nullptr, 1U, nullptr, 0U, 0U,
            nullptr, engine.glyph_atlas_texture_view},
        {nullptr, 2U, nullptr, 0U, 0U, nullptr, color_view}
    }};
    WGPUBindGroupDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(label);
    descriptor.layout = engine.text_atlas_layout;
    descriptor.entryCount = entries.size();
    descriptor.entries = entries.data();
    return wgpuDeviceCreateBindGroup(engine.device, &descriptor);
}

} // namespace

bool create_path_resources(progpu_native_engine& engine) {
    const bool no_compute = engine.no_compute_raster_fallback();
    if (no_compute) {
        if (engine.path_raster_fallback_shader != nullptr &&
            engine.path_raster_fallback_layout != nullptr &&
            engine.path_raster_fallback_pipeline_layout != nullptr &&
            engine.path_atlas_bind_group != nullptr) {
            return true;
        }
        if (engine.path_raster_fallback_shader != nullptr &&
            engine.path_raster_fallback_layout != nullptr &&
            engine.path_raster_fallback_pipeline_layout != nullptr &&
            engine.path_atlas_sampler != nullptr &&
            engine.path_atlas_texture == nullptr &&
            engine.path_atlas_texture_view == nullptr &&
            engine.path_atlas_bind_group == nullptr) {
            WGPUTextureDescriptor texture_descriptor{};
            texture_descriptor.label = progpu::native::webgpu::string_view("ProGPU native retained path atlas");
            texture_descriptor.usage = WGPUTextureUsage_TextureBinding |
                WGPUTextureUsage_CopyDst | WGPUTextureUsage_CopySrc |
                WGPUTextureUsage_RenderAttachment;
            texture_descriptor.dimension = WGPUTextureDimension_2D;
            texture_descriptor.size = {engine.path_atlas_size, engine.path_atlas_size, 1U};
            texture_descriptor.format = WGPUTextureFormat_R8Unorm;
            texture_descriptor.mipLevelCount = 1U;
            texture_descriptor.sampleCount = 1U;
            engine.path_atlas_texture = wgpuDeviceCreateTexture(engine.device, &texture_descriptor);
            if (engine.path_atlas_texture == nullptr) return false;
            engine.path_atlas_texture_view = wgpuTextureCreateView(engine.path_atlas_texture, nullptr);
            if (engine.path_atlas_texture_view == nullptr) return false;
            const std::array<WGPUBindGroupEntry, 2U> atlas_entries{{
                {nullptr, 0U, nullptr, 0U, 0U, engine.path_atlas_sampler, nullptr},
                {nullptr, 1U, nullptr, 0U, 0U, nullptr, engine.path_atlas_texture_view}
            }};
            WGPUBindGroupDescriptor atlas_descriptor{};
            atlas_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path atlas bind group");
            atlas_descriptor.layout = engine.analytic_atlas_layout;
            atlas_descriptor.entryCount = atlas_entries.size();
            atlas_descriptor.entries = atlas_entries.data();
            engine.path_atlas_bind_group = wgpuDeviceCreateBindGroup(engine.device, &atlas_descriptor);
            if (engine.path_atlas_bind_group == nullptr) return false;
            ++engine.path_atlas_generation;
            return true;
        }
        if (engine.path_raster_fallback_shader != nullptr ||
            engine.path_raster_fallback_layout != nullptr ||
            engine.path_raster_fallback_pipeline_layout != nullptr ||
            engine.path_atlas_sampler != nullptr ||
            engine.path_atlas_texture != nullptr ||
            engine.path_atlas_texture_view != nullptr ||
            engine.path_atlas_bind_group != nullptr) {
            return false;
        }
    } else {
        if (engine.path_raster_shader != nullptr &&
            engine.path_raster_layout != nullptr &&
            engine.path_raster_pipeline_layout != nullptr &&
            engine.path_atlas_bind_group != nullptr) {
            return true;
        }
        if (engine.path_raster_shader != nullptr &&
            engine.path_raster_layout != nullptr &&
            engine.path_raster_pipeline_layout != nullptr &&
            engine.path_atlas_sampler != nullptr &&
            engine.path_atlas_texture == nullptr &&
            engine.path_atlas_texture_view == nullptr &&
            engine.path_atlas_bind_group == nullptr) {
            WGPUTextureDescriptor texture_descriptor{};
            texture_descriptor.label = progpu::native::webgpu::string_view("ProGPU native retained path atlas");
            texture_descriptor.usage = WGPUTextureUsage_TextureBinding |
                WGPUTextureUsage_CopyDst | WGPUTextureUsage_CopySrc |
                WGPUTextureUsage_RenderAttachment;
            texture_descriptor.dimension = WGPUTextureDimension_2D;
            texture_descriptor.size = {engine.path_atlas_size, engine.path_atlas_size, 1U};
            texture_descriptor.format = WGPUTextureFormat_R8Unorm;
            texture_descriptor.mipLevelCount = 1U;
            texture_descriptor.sampleCount = 1U;
            engine.path_atlas_texture = wgpuDeviceCreateTexture(engine.device, &texture_descriptor);
            if (engine.path_atlas_texture == nullptr) return false;
            engine.path_atlas_texture_view = wgpuTextureCreateView(engine.path_atlas_texture, nullptr);
            if (engine.path_atlas_texture_view == nullptr) return false;
            const std::array<WGPUBindGroupEntry, 2U> atlas_entries{{
                {nullptr, 0U, nullptr, 0U, 0U, engine.path_atlas_sampler, nullptr},
                {nullptr, 1U, nullptr, 0U, 0U, nullptr, engine.path_atlas_texture_view}
            }};
            WGPUBindGroupDescriptor atlas_descriptor{};
            atlas_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path atlas bind group");
            atlas_descriptor.layout = engine.analytic_atlas_layout;
            atlas_descriptor.entryCount = atlas_entries.size();
            atlas_descriptor.entries = atlas_entries.data();
            engine.path_atlas_bind_group = wgpuDeviceCreateBindGroup(engine.device, &atlas_descriptor);
            if (engine.path_atlas_bind_group == nullptr) return false;
            ++engine.path_atlas_generation;
            return true;
        }
        if (engine.path_raster_shader != nullptr ||
            engine.path_signed_winding_leaf_shader != nullptr ||
            engine.path_signed_winding_evaluate_shader != nullptr ||
            engine.path_signed_winding_coverage_shader != nullptr ||
            engine.path_raster_pipeline != nullptr ||
            engine.path_raster_single_path_pipeline != nullptr ||
            engine.path_raster_linear_path_pipeline != nullptr ||
            engine.path_raster_cubic_path_pipeline != nullptr ||
            engine.path_raster_linear_winding_pipeline != nullptr ||
            engine.path_raster_ordinary_pipeline != nullptr ||
            engine.path_split_leaf_pipeline != nullptr ||
            engine.path_split_signed_leaf_pipeline != nullptr ||
            engine.path_split_signed_rows_pipeline != nullptr ||
            engine.path_split_signed_coverage_pipeline != nullptr ||
            engine.path_split_boolean_combine_pipeline != nullptr ||
            engine.path_raster_layout != nullptr ||
            engine.path_raster_pipeline_layout != nullptr ||
            engine.path_atlas_sampler != nullptr ||
            engine.path_atlas_texture != nullptr ||
            engine.path_atlas_texture_view != nullptr ||
            engine.path_atlas_bind_group != nullptr) {
            return false;
        }
    }
    if (!create_analytic_resources(engine)) {
        return false;
    }

    if (no_compute) {
        progpu::native::webgpu::wgsl_source wgsl(
            progpu::native::generated::native_path_raster_fallback_wgsl,
            progpu::native::generated::native_path_raster_fallback_wgsl_size);
        WGPUShaderModuleDescriptor shader_descriptor{};
        shader_descriptor.nextInChain = wgsl.chain();
        shader_descriptor.label = progpu::native::webgpu::string_view("ProGPU native NativePathRasterFallback.wgsl");
        engine.path_raster_fallback_shader = wgpuDeviceCreateShaderModule(
            engine.device,
            &shader_descriptor);
        if (engine.path_raster_fallback_shader == nullptr) {
            return false;
        }

        std::array<WGPUBindGroupLayoutEntry, 3U> layout_entries{};
        layout_entries[0].binding = 0U;
        layout_entries[0].visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment;
        layout_entries[0].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        layout_entries[0].buffer.minBindingSize = sizeof(gpu_path_uniforms);
        layout_entries[1].binding = 1U;
        layout_entries[1].visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment;
        layout_entries[1].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        layout_entries[1].buffer.minBindingSize = sizeof(gpu_path_record);
        layout_entries[2].binding = 2U;
        layout_entries[2].visibility = WGPUShaderStage_Fragment;
        layout_entries[2].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        layout_entries[2].buffer.minBindingSize = sizeof(progpu_native_path_segment);
        WGPUBindGroupLayoutDescriptor layout_descriptor{};
        layout_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path raster fallback bindings");
        layout_descriptor.entryCount = layout_entries.size();
        layout_descriptor.entries = layout_entries.data();
        engine.path_raster_fallback_layout = wgpuDeviceCreateBindGroupLayout(
            engine.device,
            &layout_descriptor);
        if (engine.path_raster_fallback_layout == nullptr) {
            return false;
        }

        WGPUPipelineLayoutDescriptor pipeline_layout_descriptor{};
        pipeline_layout_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path raster fallback layout");
        pipeline_layout_descriptor.bindGroupLayoutCount = 1U;
        pipeline_layout_descriptor.bindGroupLayouts = &engine.path_raster_fallback_layout;
        engine.path_raster_fallback_pipeline_layout = wgpuDeviceCreatePipelineLayout(
            engine.device,
            &pipeline_layout_descriptor);
        if (engine.path_raster_fallback_pipeline_layout == nullptr) {
            return false;
        }
    } else {
        progpu::native::webgpu::wgsl_source wgsl(
            progpu::native::generated::path_rasterizer_wgsl,
            progpu::native::generated::path_rasterizer_wgsl_size);
        WGPUShaderModuleDescriptor shader_descriptor{};
        shader_descriptor.nextInChain = wgsl.chain();
        shader_descriptor.label = progpu::native::webgpu::string_view("ProGPU shared PathRasterizer.wgsl");
        engine.path_raster_shader = wgpuDeviceCreateShaderModule(
            engine.device,
            &shader_descriptor);
        if (engine.path_raster_shader == nullptr) {
            return false;
        }

        std::array<WGPUBindGroupLayoutEntry, 5U> layout_entries{};
        for (std::uint32_t index = 0U; index < layout_entries.size(); ++index) {
            layout_entries[index].binding = index;
            layout_entries[index].visibility = WGPUShaderStage_Compute;
            layout_entries[index].buffer.hasDynamicOffset = false;
            layout_entries[index].buffer.type = index == 3U
                ? WGPUBufferBindingType_Storage
                : WGPUBufferBindingType_ReadOnlyStorage;
        }
        layout_entries[0].buffer.minBindingSize = sizeof(gpu_path_uniforms);
        layout_entries[1].buffer.minBindingSize = sizeof(gpu_path_record);
        layout_entries[2].buffer.minBindingSize = sizeof(progpu_native_path_segment);
        layout_entries[3].buffer.minBindingSize = sizeof(std::uint32_t);
        layout_entries[4].buffer.minBindingSize =
            sizeof(progpu::native::gpu_path_coverage_combine_uniforms);
        WGPUBindGroupLayoutDescriptor layout_descriptor{};
        layout_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path raster bindings");
        layout_descriptor.entryCount = layout_entries.size();
        layout_descriptor.entries = layout_entries.data();
        engine.path_raster_layout = wgpuDeviceCreateBindGroupLayout(
            engine.device,
            &layout_descriptor);
        if (engine.path_raster_layout == nullptr) {
            return false;
        }

        WGPUPipelineLayoutDescriptor pipeline_layout_descriptor{};
        pipeline_layout_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path raster layout");
        pipeline_layout_descriptor.bindGroupLayoutCount = 1U;
        pipeline_layout_descriptor.bindGroupLayouts = &engine.path_raster_layout;
        engine.path_raster_pipeline_layout = wgpuDeviceCreatePipelineLayout(
            engine.device,
            &pipeline_layout_descriptor);
        if (engine.path_raster_pipeline_layout == nullptr) {
            return false;
        }
    }


    WGPUTextureDescriptor texture_descriptor{};
    texture_descriptor.label = progpu::native::webgpu::string_view("ProGPU native retained path atlas");
    // Copied from when it grows, so that the tiles the cache keeps stay; written
    // by the scatter pass (ensure_path_scatter_pipeline).
    texture_descriptor.usage = WGPUTextureUsage_TextureBinding |
        WGPUTextureUsage_CopyDst | WGPUTextureUsage_CopySrc |
        WGPUTextureUsage_RenderAttachment;
    texture_descriptor.dimension = WGPUTextureDimension_2D;
    texture_descriptor.size = {
        engine.path_atlas_size,
        engine.path_atlas_size,
        1U
    };
    texture_descriptor.format = WGPUTextureFormat_R8Unorm;
    texture_descriptor.mipLevelCount = 1U;
    texture_descriptor.sampleCount = 1U;
    engine.path_atlas_texture = wgpuDeviceCreateTexture(
        engine.device,
        &texture_descriptor);
    if (engine.path_atlas_texture == nullptr) {
        return false;
    }
    engine.path_atlas_texture_view = wgpuTextureCreateView(
        engine.path_atlas_texture,
        nullptr);

    WGPUSamplerDescriptor sampler_descriptor{};
    sampler_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path atlas sampler");
    sampler_descriptor.addressModeU = WGPUAddressMode_ClampToEdge;
    sampler_descriptor.addressModeV = WGPUAddressMode_ClampToEdge;
    sampler_descriptor.addressModeW = WGPUAddressMode_ClampToEdge;
    sampler_descriptor.magFilter = WGPUFilterMode_Linear;
    sampler_descriptor.minFilter = WGPUFilterMode_Linear;
    sampler_descriptor.mipmapFilter = WGPUMipmapFilterMode_Nearest;
    sampler_descriptor.lodMinClamp = 0.0F;
    sampler_descriptor.lodMaxClamp = 0.0F;
    sampler_descriptor.maxAnisotropy = 1U;
    engine.path_atlas_sampler = wgpuDeviceCreateSampler(
        engine.device,
        &sampler_descriptor);
    if (engine.path_atlas_texture_view == nullptr ||
        engine.path_atlas_sampler == nullptr) {
        return false;
    }

    const std::array<WGPUBindGroupEntry, 2U> atlas_entries{{
        {nullptr, 0U, nullptr, 0U, 0U,
            engine.path_atlas_sampler, nullptr},
        {nullptr, 1U, nullptr, 0U, 0U,
            nullptr, engine.path_atlas_texture_view}
    }};
    WGPUBindGroupDescriptor atlas_descriptor{};
    atlas_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path atlas bind group");
    atlas_descriptor.layout = engine.analytic_atlas_layout;
    atlas_descriptor.entryCount = atlas_entries.size();
    atlas_descriptor.entries = atlas_entries.data();
    engine.path_atlas_bind_group = wgpuDeviceCreateBindGroup(
        engine.device,
        &atlas_descriptor);
    if (engine.path_atlas_bind_group == nullptr) {
        return false;
    }
    ++engine.path_atlas_generation;
    return true;
}

// The recipe of a path raster pipeline for the prewarm: the index of its
// requirement in path_raster_pipeline_requirements, by its label.
static std::uint32_t path_raster_recipe(std::string_view label) noexcept {
    constexpr std::array<std::string_view, 9U> requirements{
        "linear path", "cubic path", "single path", "ordinary path", " signed path",
        "linear winding", "split leaf", "split boolean", "signed-winding"};
    for (std::uint32_t index = 0U; index < requirements.size(); ++index) {
        if (label.find(requirements[index]) != std::string_view::npos) {
            return index;
        }
    }
    return 0U;
}

bool ensure_path_raster_pipelines(
    progpu_native_engine& engine,
    const path_raster_pipeline_requirements& required) {
    if (!create_path_resources(engine)) {
        return false;
    }
    if (engine.no_compute_raster_fallback()) {
        const auto ensure_render = [&](
            WGPURenderPipeline& selected_pipeline,
            const char* entry_point,
            const char* label,
            std::uint32_t recipe) {
            if (selected_pipeline != nullptr) {
                return true;
            }
            WGPUVertexState vertex{};
            vertex.module = engine.path_raster_fallback_shader;
            vertex.entryPoint = progpu::native::webgpu::string_view("vs_path_raster_fallback");
            WGPUColorTargetState target{};
            target.format = WGPUTextureFormat_R8Unorm;
            target.writeMask = WGPUColorWriteMask_All;
            WGPUFragmentState fragment{};
            fragment.module = engine.path_raster_fallback_shader;
            fragment.entryPoint = progpu::native::webgpu::string_view(entry_point);
            fragment.targetCount = 1U;
            fragment.targets = &target;
            WGPURenderPipelineDescriptor descriptor{};
            descriptor.label = progpu::native::webgpu::string_view(label);
            descriptor.layout = engine.path_raster_fallback_pipeline_layout;
            descriptor.vertex = vertex;
            descriptor.primitive.topology = WGPUPrimitiveTopology_TriangleList;
            descriptor.primitive.frontFace = WGPUFrontFace_CCW;
            descriptor.primitive.cullMode = WGPUCullMode_None;
            descriptor.multisample.count = 1U;
            descriptor.multisample.mask = 0xFFFFFFFFU;
            descriptor.fragment = &fragment;
            selected_pipeline = engine.pipelines.render(
                engine.device,
                ::progpu::native::pipeline_family::path_raster,
                descriptor,
                0U,
                recipe);
            return selected_pipeline != nullptr;
        };
        return
            (!required.linear_path || ensure_render(
                engine.path_raster_fallback_linear_pipeline,
                "fs_path_raster_linear",
                "ProGPU native fallback linear path raster pipeline", 0U)) &&
            (!required.cubic_path || ensure_render(
                engine.path_raster_fallback_cubic_pipeline,
                "fs_path_raster_cubic",
                "ProGPU native fallback cubic path raster pipeline", 1U)) &&
            (!required.single_path || ensure_render(
                engine.path_raster_fallback_single_pipeline,
                "fs_path_raster_single",
                "ProGPU native fallback single path raster pipeline", 2U)) &&
            (!required.ordinary || ensure_render(
                engine.path_raster_fallback_ordinary_pipeline,
                "fs_path_raster_ordinary",
                "ProGPU native fallback ordinary path raster pipeline", 3U)) &&
            (!required.inline_signed || ensure_render(
                engine.path_raster_fallback_signed_pipeline,
                "fs_path_raster_signed",
                "ProGPU native fallback signed path raster pipeline", 4U)) &&
            (!required.linear_winding || ensure_render(
                engine.path_raster_fallback_linear_winding_pipeline,
                "fs_path_raster_linear_winding",
                "ProGPU native fallback linear winding raster pipeline", 5U));
    }
    // Each requested pipeline retains its canonical module and shared layout.
    // Unused signed programs do not participate in ordinary-path cold startup.
    const auto ensure = [&](
        WGPUComputePipeline& selected_pipeline,
        WGPUShaderModule& selected_shader,
        const unsigned char* source,
        std::size_t source_size,
        const char* entry_point,
        const char* label) {
        if (selected_pipeline != nullptr) {
            return true;
        }
        if (selected_shader == nullptr) {
            progpu::native::webgpu::wgsl_source wgsl(source, source_size);
            WGPUShaderModuleDescriptor shader_descriptor{};
            shader_descriptor.nextInChain = wgsl.chain();
            shader_descriptor.label = progpu::native::webgpu::string_view(label);
            selected_shader = wgpuDeviceCreateShaderModule(
                engine.device, &shader_descriptor);
            if (selected_shader == nullptr) {
                return false;
            }
        }
        WGPUComputePipelineDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(label);
        descriptor.layout = engine.path_raster_pipeline_layout;
        descriptor.compute.module = selected_shader;
        descriptor.compute.entryPoint =
            progpu::native::webgpu::string_view(entry_point);
        selected_pipeline = engine.pipelines.compute(engine.device, ::progpu::native::pipeline_family::path_raster,
            descriptor, 0U, path_raster_recipe(label));
        return selected_pipeline != nullptr;
    };
    using namespace progpu::native::generated;
    return
        (!required.linear_path || ensure(
            engine.path_raster_linear_path_pipeline, engine.path_raster_shader,
            path_rasterizer_wgsl, path_rasterizer_wgsl_size,
            "cs_tiled_linear_path", "ProGPU native linear path raster pipeline")) &&
        (!required.cubic_path || ensure(
            engine.path_raster_cubic_path_pipeline, engine.path_raster_shader,
            path_rasterizer_wgsl, path_rasterizer_wgsl_size,
            "cs_tiled_cubic_path", "ProGPU native cubic path raster pipeline")) &&
        (!required.single_path || ensure(
            engine.path_raster_single_path_pipeline, engine.path_raster_shader,
            path_rasterizer_wgsl, path_rasterizer_wgsl_size,
            "cs_tiled_single_path", "ProGPU native single path raster pipeline")) &&
        (!required.ordinary || ensure(
            engine.path_raster_ordinary_pipeline, engine.path_raster_shader,
            path_rasterizer_wgsl, path_rasterizer_wgsl_size,
            "cs_main_ordinary", "ProGPU native ordinary path raster pipeline")) &&
        (!required.inline_signed || ensure(
            engine.path_raster_pipeline, engine.path_raster_shader,
            path_rasterizer_wgsl, path_rasterizer_wgsl_size,
            "cs_main", "ProGPU native signed path raster pipeline")) &&
        (!required.linear_winding || ensure(
            engine.path_raster_linear_winding_pipeline, engine.path_raster_shader,
            path_rasterizer_wgsl, path_rasterizer_wgsl_size,
            "cs_main_linear_winding", "ProGPU native linear winding raster pipeline")) &&
        (!required.split_leaf || ensure(
            engine.path_split_leaf_pipeline, engine.path_raster_shader,
            path_rasterizer_wgsl, path_rasterizer_wgsl_size,
            "cs_split_leaf", "ProGPU native path split leaf pipeline")) &&
        (!required.split_boolean || ensure(
            engine.path_split_boolean_combine_pipeline, engine.path_raster_shader,
            path_rasterizer_wgsl, path_rasterizer_wgsl_size,
            "cs_split_boolean_combine", "ProGPU native path split boolean combine pipeline")) &&
        (!required.split_signed || (
            ensure(engine.path_split_signed_leaf_pipeline,
                engine.path_signed_winding_leaf_shader,
                path_signed_winding_leaf_wgsl, path_signed_winding_leaf_wgsl_size,
                "cs_main", "ProGPU native path signed-winding leaf pipeline") &&
            ensure(engine.path_split_signed_rows_pipeline,
                engine.path_signed_winding_evaluate_shader,
                path_signed_winding_evaluate_wgsl, path_signed_winding_evaluate_wgsl_size,
                "cs_main", "ProGPU native path signed-winding sample pipeline") &&
            ensure(engine.path_split_signed_coverage_pipeline,
                engine.path_signed_winding_coverage_shader,
                path_signed_winding_coverage_wgsl, path_signed_winding_coverage_wgsl_size,
                "cs_main", "ProGPU native path signed-winding pack pipeline")));
}

bool create_binary_glyph_resources(progpu_native_engine& engine) {
    auto& owned = engine.binary_glyph_pipelines;
    if (owned.horizontal != nullptr && owned.vertical != nullptr) return true;
    // No partially created family is published as ready. Failure leaves no
    // orphan layout/module; a subsequent real demand may prepare a new family.
    owned.reset();
    const auto create = [&]() {
        progpu::native::webgpu::wgsl_source source(
            progpu::native::generated::binary_glyph_rasterizer_wgsl,
            progpu::native::generated::binary_glyph_rasterizer_wgsl_size);
        WGPUShaderModuleDescriptor module{};
        module.nextInChain = source.chain();
        module.label = progpu::native::webgpu::string_view("ProGPU binary glyph scan shader");
        owned.shader = wgpuDeviceCreateShaderModule(engine.device, &module);
        if (owned.shader == nullptr) return false;
        std::array<WGPUBindGroupLayoutEntry, 5U> entries{};
        for (std::uint32_t index = 0U; index < entries.size(); ++index) {
            auto& entry = entries[index];
            entry.binding = index;
            entry.visibility = WGPUShaderStage_Compute;
            entry.buffer.type = index == 0U ? WGPUBufferBindingType_Uniform :
                index < 3U ? WGPUBufferBindingType_ReadOnlyStorage : WGPUBufferBindingType_Storage;
            entry.buffer.hasDynamicOffset = index == 0U;
            entry.buffer.minBindingSize = index == 0U ? sizeof(gpu_glyph_uniforms) :
                index == 1U ? sizeof(gpu_glyph_record) : index == 2U ? sizeof(progpu_native_path_segment) : 4U;
        }
        WGPUBindGroupLayoutDescriptor bindings{};
        bindings.entryCount = entries.size();
        bindings.entries = entries.data();
        owned.binding_layout = wgpuDeviceCreateBindGroupLayout(engine.device, &bindings);
        if (owned.binding_layout == nullptr) return false;
        WGPUPipelineLayoutDescriptor layout{};
        layout.bindGroupLayoutCount = 1U;
        layout.bindGroupLayouts = &owned.binding_layout;
        owned.pipeline_layout = wgpuDeviceCreatePipelineLayout(engine.device, &layout);
        if (owned.pipeline_layout == nullptr) return false;
        WGPUComputePipelineDescriptor pipeline{};
        pipeline.layout = owned.pipeline_layout;
        pipeline.compute.module = owned.shader;
        pipeline.label = progpu::native::webgpu::string_view("ProGPU binary horizontal glyph scan");
        pipeline.compute.entryPoint = progpu::native::webgpu::string_view("cs_binary_horizontal");
        owned.horizontal = engine.pipelines.compute(engine.device, ::progpu::native::pipeline_family::binary_glyph_scan, pipeline);
        if (owned.horizontal == nullptr) return false;
        pipeline.label = progpu::native::webgpu::string_view("ProGPU binary vertical glyph scan");
        pipeline.compute.entryPoint = progpu::native::webgpu::string_view("cs_binary_vertical");
        owned.vertical = engine.pipelines.compute(engine.device, ::progpu::native::pipeline_family::binary_glyph_scan, pipeline);
        return owned.vertical != nullptr;
    };
    if (create()) return true;
    owned.reset();
    return false;
}

static bool create_vector_glyph_raster_resources(progpu_native_engine& engine) {
    const bool raster_shader_fallback =
        engine.glyph_uses_raster_shader() || engine.no_compute_raster_fallback();
    if (raster_shader_fallback ? engine.glyph_raster_fallback_pipeline != nullptr :
            engine.glyph_raster_pipeline != nullptr) return true;
    if (engine.glyph_raster_shader != nullptr || engine.glyph_raster_pipeline != nullptr ||
        engine.glyph_raster_layout != nullptr || engine.glyph_raster_pipeline_layout != nullptr ||
        engine.glyph_raster_fallback_pipeline != nullptr || engine.glyph_raster_fallback_layout != nullptr ||
        engine.glyph_raster_fallback_pipeline_layout != nullptr) return false;
    progpu::native::webgpu::wgsl_source glyph_wgsl(
        progpu::native::generated::glyph_rasterizer_wgsl,
        progpu::native::generated::glyph_rasterizer_wgsl_size);
    WGPUShaderModuleDescriptor glyph_shader_descriptor{};
    glyph_shader_descriptor.nextInChain = glyph_wgsl.chain();
    glyph_shader_descriptor.label = progpu::native::webgpu::string_view("ProGPU shared GlyphRasterizer.wgsl");
    engine.glyph_raster_shader = wgpuDeviceCreateShaderModule(
        engine.device,
        &glyph_shader_descriptor);
    if (engine.glyph_raster_shader == nullptr) {
        return false;
    }

    if (raster_shader_fallback) {
        std::array<WGPUBindGroupLayoutEntry, 3U> raster_entries{};
        raster_entries[0].binding = 5U;
        raster_entries[0].visibility = WGPUShaderStage_Vertex;
        raster_entries[0].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        raster_entries[0].buffer.hasDynamicOffset = false;
        raster_entries[0].buffer.minBindingSize = sizeof(gpu_glyph_uniforms);
        raster_entries[1].binding = 1U;
        raster_entries[1].visibility = WGPUShaderStage_Vertex;
        raster_entries[1].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        raster_entries[1].buffer.minBindingSize = sizeof(gpu_glyph_record);
        raster_entries[2].binding = 2U;
        raster_entries[2].visibility = WGPUShaderStage_Fragment;
        raster_entries[2].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        raster_entries[2].buffer.minBindingSize = sizeof(progpu_native_path_segment);
        WGPUBindGroupLayoutDescriptor raster_layout_descriptor{};
        raster_layout_descriptor.label =
            progpu::native::webgpu::string_view(
                "ProGPU native glyph raster shader bindings");
        raster_layout_descriptor.entryCount = raster_entries.size();
        raster_layout_descriptor.entries = raster_entries.data();
        engine.glyph_raster_fallback_layout =
            wgpuDeviceCreateBindGroupLayout(
                engine.device,
                &raster_layout_descriptor);
        if (engine.glyph_raster_fallback_layout == nullptr) {
            return false;
        }
        WGPUPipelineLayoutDescriptor pipeline_layout_descriptor{};
        pipeline_layout_descriptor.label =
            progpu::native::webgpu::string_view(
                "ProGPU native glyph raster shader layout");
        pipeline_layout_descriptor.bindGroupLayoutCount = 1U;
        pipeline_layout_descriptor.bindGroupLayouts =
            &engine.glyph_raster_fallback_layout;
        engine.glyph_raster_fallback_pipeline_layout =
            wgpuDeviceCreatePipelineLayout(
                engine.device,
                &pipeline_layout_descriptor);
        if (engine.glyph_raster_fallback_pipeline_layout == nullptr) {
            return false;
        }
        WGPUVertexState vertex{};
        vertex.module = engine.glyph_raster_shader;
        vertex.entryPoint = progpu::native::webgpu::string_view(
            "vs_raster_fallback_instanced");
        WGPUColorTargetState target{};
        target.format = WGPUTextureFormat_R8Unorm;
        target.writeMask = WGPUColorWriteMask_All;
        WGPUFragmentState fragment{};
        fragment.module = engine.glyph_raster_shader;
        fragment.entryPoint = progpu::native::webgpu::string_view(
            "fs_raster_fallback_instanced");
        fragment.targetCount = 1U;
        fragment.targets = &target;
        WGPURenderPipelineDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native glyph raster shader fallback pipeline");
        descriptor.layout =
            engine.glyph_raster_fallback_pipeline_layout;
        descriptor.vertex = vertex;
        descriptor.primitive.topology =
            WGPUPrimitiveTopology_TriangleList;
        descriptor.primitive.frontFace = WGPUFrontFace_CCW;
        descriptor.primitive.cullMode = WGPUCullMode_None;
        descriptor.multisample.count = 1U;
        descriptor.multisample.mask = 0xFFFFFFFFU;
        descriptor.fragment = &fragment;
        engine.glyph_raster_fallback_pipeline =
            engine.pipelines.render(engine.device, ::progpu::native::pipeline_family::glyph_raster, descriptor);
        if (engine.glyph_raster_fallback_pipeline == nullptr) {
            return false;
        }
    } else {
        std::array<WGPUBindGroupLayoutEntry, 4U> compute_entries{};
        for (std::uint32_t index = 0U;
             index < compute_entries.size();
             ++index) {
            compute_entries[index].binding = index;
            compute_entries[index].visibility = WGPUShaderStage_Compute;
            compute_entries[index].buffer.type = index == 0U
                ? WGPUBufferBindingType_Uniform
                : index == 3U
                ? WGPUBufferBindingType_Storage
                : WGPUBufferBindingType_ReadOnlyStorage;
        }
        compute_entries[0].buffer.hasDynamicOffset = true;
        compute_entries[0].buffer.minBindingSize =
            sizeof(gpu_glyph_uniforms);
        compute_entries[1].buffer.minBindingSize =
            sizeof(gpu_glyph_record);
        compute_entries[2].buffer.minBindingSize =
            sizeof(progpu_native_path_segment);
        compute_entries[3].buffer.minBindingSize = sizeof(std::uint32_t);
        WGPUBindGroupLayoutDescriptor compute_layout_descriptor{};
        compute_layout_descriptor.label =
            progpu::native::webgpu::string_view(
                "ProGPU native glyph raster bindings");
        compute_layout_descriptor.entryCount = compute_entries.size();
        compute_layout_descriptor.entries = compute_entries.data();
        engine.glyph_raster_layout = wgpuDeviceCreateBindGroupLayout(
            engine.device,
            &compute_layout_descriptor);
        if (engine.glyph_raster_layout == nullptr) {
            return false;
        }
        WGPUPipelineLayoutDescriptor compute_pipeline_layout_descriptor{};
        compute_pipeline_layout_descriptor.label =
            progpu::native::webgpu::string_view(
                "ProGPU native glyph raster layout");
        compute_pipeline_layout_descriptor.bindGroupLayoutCount = 1U;
        compute_pipeline_layout_descriptor.bindGroupLayouts =
            &engine.glyph_raster_layout;
        engine.glyph_raster_pipeline_layout = wgpuDeviceCreatePipelineLayout(
            engine.device,
            &compute_pipeline_layout_descriptor);
        if (engine.glyph_raster_pipeline_layout == nullptr) {
            return false;
        }
        WGPUComputePipelineDescriptor compute_pipeline_descriptor{};
        compute_pipeline_descriptor.label =
            progpu::native::webgpu::string_view(
                "ProGPU native glyph raster pipeline");
        compute_pipeline_descriptor.layout =
            engine.glyph_raster_pipeline_layout;
        compute_pipeline_descriptor.compute.module =
            engine.glyph_raster_shader;
        compute_pipeline_descriptor.compute.entryPoint =
            progpu::native::webgpu::string_view("cs_main");
        engine.glyph_raster_pipeline = engine.pipelines.compute(engine.device, ::progpu::native::pipeline_family::glyph_raster, compute_pipeline_descriptor);
        if (engine.glyph_raster_pipeline == nullptr) {
            return false;
        }
    }

    return true;
}

namespace {

// The text style sentinel and the text uniform bind group of the compiled scene
// the engine compiles into. Each compiled scene has its own (a retained group's
// too), while the text pipeline and the atlas belong to the engine.
bool create_compiled_text_bindings(progpu_native_engine& engine) {
    if (engine.compiled->text_uniform_bind_group != nullptr) {
        return true;
    }
    if (engine.compiled->text_style_buffer != nullptr) {
        return false;
    }
    WGPUBufferDescriptor style_descriptor{};
    style_descriptor.label = progpu::native::webgpu::string_view("ProGPU native text style sentinel");
    style_descriptor.usage = WGPUBufferUsage_Storage |
        WGPUBufferUsage_CopyDst;
    style_descriptor.size = 32U;
    engine.compiled->text_style_buffer = wgpuDeviceCreateBuffer(
        engine.device,
        &style_descriptor);
    if (engine.compiled->text_style_buffer == nullptr) {
        return false;
    }
    engine.compiled->text_style_buffer_size = style_descriptor.size;
    std::array<std::byte, 32U> style_bytes{};
    wgpuQueueWriteBuffer(
        engine.queue,
        engine.compiled->text_style_buffer,
        0U,
        style_bytes.data(),
        style_bytes.size());
    engine.compiled->text_uniform_bind_group = create_text_uniform_bind_group(
        engine,
        engine.compiled->text_style_buffer,
        engine.compiled->text_style_buffer_size,
        "ProGPU native text uniform bind group");
    if (engine.compiled->text_uniform_bind_group == nullptr) {
        return false;
    }
    return true;
}

} // namespace

bool create_glyph_resources(progpu_native_engine& engine, bool require_vector_raster) {
    if (!create_analytic_resources(engine) ||
        (require_vector_raster && !create_vector_glyph_raster_resources(engine))) return false;
    if (engine.text_atlas_bind_group != nullptr) {
        return create_compiled_text_bindings(engine);
    }
    // After trim_memory(), recreate ONLY the trimmed glyph atlas texture & bind group while
    // keeping pipelines, layouts, and samplers warm.
    if (engine.glyph_atlas_sampler != nullptr &&
        engine.glyph_atlas_texture == nullptr &&
        engine.glyph_atlas_texture_view == nullptr &&
        engine.text_atlas_bind_group == nullptr) {
        if (!create_compiled_text_bindings(engine)) {
            return false;
        }
        WGPUTextureDescriptor atlas_descriptor{};
        atlas_descriptor.label = progpu::native::webgpu::string_view("ProGPU native retained glyph atlas");
        atlas_descriptor.usage = glyph_atlas_usage(engine.glyph_uses_raster_shader());
        atlas_descriptor.dimension = WGPUTextureDimension_2D;
        atlas_descriptor.size = {engine.glyph_atlas_size, engine.glyph_atlas_size, 1U};
        atlas_descriptor.format = WGPUTextureFormat_R8Unorm;
        atlas_descriptor.mipLevelCount = 1U;
        atlas_descriptor.sampleCount = 1U;
        engine.glyph_atlas_texture = wgpuDeviceCreateTexture(engine.device, &atlas_descriptor);
        if (engine.glyph_atlas_texture == nullptr) return false;
        engine.glyph_atlas_texture_view = wgpuTextureCreateView(engine.glyph_atlas_texture, nullptr);
        if (engine.glyph_atlas_texture_view == nullptr) return false;
        engine.text_atlas_bind_group = create_text_atlas_bind_group(
            engine, "ProGPU native text atlas bind group");
        if (engine.text_atlas_bind_group == nullptr) return false;
        ++engine.glyph_atlas_generation;
        return true;
    }
    if (engine.compiled->text_style_buffer != nullptr || engine.compiled->text_uniform_bind_group != nullptr ||
        engine.glyph_atlas_sampler != nullptr || engine.glyph_atlas_texture != nullptr ||
        engine.glyph_atlas_texture_view != nullptr || engine.text_atlas_bind_group != nullptr) return false;

    if (!create_text_bind_group_layouts(engine)) {
        return false;
    }

    if (!create_compiled_text_bindings(engine)) {
        return false;
    }

    WGPUTextureDescriptor atlas_descriptor{};
    atlas_descriptor.label = progpu::native::webgpu::string_view("ProGPU native retained glyph atlas");
    atlas_descriptor.usage = glyph_atlas_usage(engine.glyph_uses_raster_shader());
    atlas_descriptor.dimension = WGPUTextureDimension_2D;
    atlas_descriptor.size = {
        engine.glyph_atlas_size,
        engine.glyph_atlas_size,
        1U
    };
    atlas_descriptor.format = WGPUTextureFormat_R8Unorm;
    atlas_descriptor.mipLevelCount = 1U;
    atlas_descriptor.sampleCount = 1U;
    engine.glyph_atlas_texture = wgpuDeviceCreateTexture(
        engine.device,
        &atlas_descriptor);
    if (engine.glyph_atlas_texture == nullptr) {
        return false;
    }
    engine.glyph_atlas_texture_view = wgpuTextureCreateView(
        engine.glyph_atlas_texture,
        nullptr);
    WGPUSamplerDescriptor sampler_descriptor{};
    sampler_descriptor.label = progpu::native::webgpu::string_view("ProGPU native glyph atlas sampler");
    sampler_descriptor.addressModeU = WGPUAddressMode_ClampToEdge;
    sampler_descriptor.addressModeV = WGPUAddressMode_ClampToEdge;
    sampler_descriptor.addressModeW = WGPUAddressMode_ClampToEdge;
    sampler_descriptor.magFilter = WGPUFilterMode_Linear;
    sampler_descriptor.minFilter = WGPUFilterMode_Linear;
    sampler_descriptor.mipmapFilter = WGPUMipmapFilterMode_Nearest;
    sampler_descriptor.lodMinClamp = 0.0F;
    sampler_descriptor.lodMaxClamp = 0.0F;
    sampler_descriptor.maxAnisotropy = 1U;
    engine.glyph_atlas_sampler = wgpuDeviceCreateSampler(
        engine.device,
        &sampler_descriptor);
    if (engine.glyph_atlas_texture_view == nullptr ||
        engine.glyph_atlas_sampler == nullptr) {
        return false;
    }
    engine.text_atlas_bind_group = create_text_atlas_bind_group(
        engine,
        "ProGPU native text atlas bind group");
    if (engine.text_atlas_bind_group == nullptr) {
        return false;
    }
    ++engine.glyph_atlas_generation;
    return true;
}

bool ensure_text_style_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_size) {
    if (required_size == 0U || engine.text_uniform_layout == nullptr ||
        engine.analytic_uniform_buffer == nullptr) {
        return false;
    }
    if (engine.compiled->text_style_buffer != nullptr &&
        required_size <= engine.compiled->text_style_buffer_size) {
        return true;
    }
    std::uint64_t capacity = 0U;
    if (!progpu::native::try_calculate_buffer_capacity(
            engine.compiled->text_style_buffer_size,
            required_size,
            32U,
            engine.max_buffer_size,
            capacity)) {
        return false;
    }
    WGPUBufferDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(
        "ProGPU native retained text style page");
    descriptor.usage = WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst;
    descriptor.size = capacity;
    WGPUBuffer replacement = wgpuDeviceCreateBuffer(
        engine.device,
        &descriptor);
    if (replacement == nullptr) {
        return false;
    }
    WGPUBindGroup replacement_group = create_text_uniform_bind_group(
        engine,
        replacement,
        capacity,
        "ProGPU native retained text uniform bind group");
    if (replacement_group == nullptr) {
        wgpuBufferDestroy(replacement);
        wgpuBufferRelease(replacement);
        return false;
    }
    engine.release_semantic_layer_text_bindings();
    if (engine.compiled->text_uniform_bind_group != nullptr) {
        wgpuBindGroupRelease(engine.compiled->text_uniform_bind_group);
    }
    if (engine.compiled->text_style_buffer != nullptr) {
        wgpuBufferDestroy(engine.compiled->text_style_buffer);
        wgpuBufferRelease(engine.compiled->text_style_buffer);
    }
    engine.compiled->text_style_buffer = replacement;
    engine.compiled->text_style_buffer_size = capacity;
    engine.compiled->text_uniform_bind_group = replacement_group;
    engine.compiled->text_style_owner_hash = 0U;
    return true;
}

bool ensure_path_scatter_pipeline(progpu_native_engine& engine) {
    if (engine.path_scatter_pipeline != nullptr) {
        return true;
    }
    if (engine.path_scatter_shader == nullptr) {
        progpu::native::webgpu::wgsl_source wgsl(
            progpu::native::generated::native_path_scatter_wgsl,
            progpu::native::generated::native_path_scatter_wgsl_size);
        WGPUShaderModuleDescriptor shader_descriptor{};
        shader_descriptor.nextInChain = wgsl.chain();
        shader_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path coverage scatter");
        engine.path_scatter_shader = wgpuDeviceCreateShaderModule(engine.device, &shader_descriptor);
        if (engine.path_scatter_shader == nullptr) {
            return false;
        }
    }
    if (engine.path_scatter_layout == nullptr) {
        std::array<WGPUBindGroupLayoutEntry, 2U> entries{};
        entries[0].binding = 0U;
        entries[0].visibility = WGPUShaderStage_Fragment;
        entries[0].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        entries[0].buffer.minBindingSize = sizeof(std::uint32_t);
        entries[1].binding = 1U;
        entries[1].visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment;
        entries[1].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        entries[1].buffer.minBindingSize = 8U * sizeof(std::uint32_t);
        WGPUBindGroupLayoutDescriptor layout_descriptor{};
        layout_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path coverage scatter bindings");
        layout_descriptor.entryCount = entries.size();
        layout_descriptor.entries = entries.data();
        engine.path_scatter_layout = wgpuDeviceCreateBindGroupLayout(engine.device, &layout_descriptor);
        if (engine.path_scatter_layout == nullptr) {
            return false;
        }
    }
    if (engine.path_scatter_pipeline_layout == nullptr) {
        WGPUPipelineLayoutDescriptor pipeline_layout_descriptor{};
        pipeline_layout_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path coverage scatter layout");
        pipeline_layout_descriptor.bindGroupLayoutCount = 1U;
        pipeline_layout_descriptor.bindGroupLayouts = &engine.path_scatter_layout;
        engine.path_scatter_pipeline_layout =
            wgpuDeviceCreatePipelineLayout(engine.device, &pipeline_layout_descriptor);
        if (engine.path_scatter_pipeline_layout == nullptr) {
            return false;
        }
    }
    WGPUVertexState vertex{};
    vertex.module = engine.path_scatter_shader;
    vertex.entryPoint = progpu::native::webgpu::string_view("vs_scatter");
    WGPUColorTargetState target{};
    target.format = WGPUTextureFormat_R8Unorm;
    target.writeMask = WGPUColorWriteMask_All;
    WGPUFragmentState fragment{};
    fragment.module = engine.path_scatter_shader;
    fragment.entryPoint = progpu::native::webgpu::string_view("fs_scatter");
    fragment.targetCount = 1U;
    fragment.targets = &target;
    WGPURenderPipelineDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view("ProGPU native path coverage scatter pipeline");
    descriptor.layout = engine.path_scatter_pipeline_layout;
    descriptor.vertex = vertex;
    descriptor.primitive.topology = WGPUPrimitiveTopology_TriangleList;
    descriptor.primitive.frontFace = WGPUFrontFace_CCW;
    descriptor.primitive.cullMode = WGPUCullMode_None;
    descriptor.multisample.count = 1U;
    descriptor.multisample.mask = 0xFFFFFFFFU;
    descriptor.fragment = &fragment;
    engine.path_scatter_pipeline = engine.pipelines.render(
        engine.device,
        ::progpu::native::pipeline_family::path_raster,
        descriptor,
        0U,
        9U);
    return engine.path_scatter_pipeline != nullptr;
}

bool resize_path_atlas(
    progpu_native_engine& engine,
    std::uint32_t requested_size,
    bool preserve_content) {
    const std::uint32_t target_size = std::max(requested_size, engine.path_atlas_size);
    if (preserve_content && target_size <= engine.path_atlas_size) {
        return true;
    }
    WGPUTextureDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view("ProGPU native retained path atlas");
    descriptor.usage = WGPUTextureUsage_TextureBinding |
        WGPUTextureUsage_CopyDst | WGPUTextureUsage_CopySrc |
        WGPUTextureUsage_RenderAttachment;
    descriptor.dimension = WGPUTextureDimension_2D;
    descriptor.size = {target_size, target_size, 1U};
    descriptor.format = WGPUTextureFormat_R8Unorm;
    descriptor.mipLevelCount = 1U;
    descriptor.sampleCount = 1U;
    WGPUTexture texture = wgpuDeviceCreateTexture(engine.device, &descriptor);
    if (texture == nullptr) {
        return false;
    }
    WGPUTextureView view = wgpuTextureCreateView(texture, nullptr);
    if (view == nullptr) {
        wgpuTextureDestroy(texture);
        wgpuTextureRelease(texture);
        return false;
    }
    const std::array<WGPUBindGroupEntry, 2U> entries{{
        {nullptr, 0U, nullptr, 0U, 0U,
            engine.path_atlas_sampler, nullptr},
        {nullptr, 1U, nullptr, 0U, 0U, nullptr, view}
    }};
    WGPUBindGroupDescriptor group_descriptor{};
    group_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path atlas bind group");
    group_descriptor.layout = engine.analytic_atlas_layout;
    group_descriptor.entryCount = entries.size();
    group_descriptor.entries = entries.data();
    WGPUBindGroup group = wgpuDeviceCreateBindGroup(
        engine.device,
        &group_descriptor);
    if (group == nullptr) {
        wgpuTextureViewRelease(view);
        wgpuTextureDestroy(texture);
        wgpuTextureRelease(texture);
        return false;
    }

    // The tiles the cache keeps are copied into the larger atlas. An open scene
    // encoder may hold raster work or draws bound to the old atlas that are not
    // submitted yet (earlier compiles or draws in this frame): keep the old
    // texture alive until the encoder finishes, and on a new epoch allocate a
    // clean zeroed atlas so gutters never bleed stale texels and earlier draws
    // in the same encoder are never overwritten.
    WGPUTexture old_texture = engine.path_atlas_texture;
    const bool has_open_scene_encoder = engine.semantic_encoder != nullptr;
    const bool in_scene_encoder = preserve_content && has_open_scene_encoder;
    bool preserved = false;
    const auto copy_into = [&](WGPUCommandEncoder encoder) noexcept {
        progpu::native::webgpu::image_copy_texture source{};
        source.texture = old_texture;
        source.aspect = WGPUTextureAspect_All;
        progpu::native::webgpu::image_copy_texture destination{};
        destination.texture = texture;
        destination.aspect = WGPUTextureAspect_All;
        const WGPUExtent3D extent{engine.path_atlas_size, engine.path_atlas_size, 1U};
        wgpuCommandEncoderCopyTextureToTexture(encoder, &source, &destination, &extent);
    };
    if (in_scene_encoder) {
        copy_into(engine.semantic_encoder);
        preserved = true;
    } else if (preserve_content) {
        // The copy is its own submission, ahead of whatever is encoded for the new
        // atlas afterwards.
        WGPUCommandEncoderDescriptor encoder_descriptor{};
        encoder_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path atlas growth encoder");
        WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(engine.device, &encoder_descriptor);
        if (encoder != nullptr) {
            copy_into(encoder);
            WGPUCommandBufferDescriptor command_descriptor{};
            command_descriptor.label = progpu::native::webgpu::string_view("ProGPU native path atlas growth commands");
            WGPUCommandBuffer command = wgpuCommandEncoderFinish(encoder, &command_descriptor);
            wgpuCommandEncoderRelease(encoder);
            if (command != nullptr) {
                engine.submit(command);
                wgpuCommandBufferRelease(command);
                preserved = true;
            }
        }
    }
    if (preserve_content && !preserved) {
        // The larger atlas starts empty: nothing the cache holds is in it.
        engine.path_atlas_cache.clear();
    }
    wgpuBindGroupRelease(engine.path_atlas_bind_group);
    wgpuTextureViewRelease(engine.path_atlas_texture_view);
    if (!has_open_scene_encoder) {
        wgpuTextureDestroy(old_texture);
    }
    wgpuTextureRelease(old_texture);
    engine.path_atlas_bind_group = group;
    engine.path_atlas_texture_view = view;
    engine.path_atlas_texture = texture;
    engine.path_atlas_size = target_size;
    ++engine.path_atlas_generation;
    // A caller that placed tiles next to the kept ones cannot go on without them.
    return preserved || !preserve_content;
}

bool resize_glyph_atlas(
    progpu_native_engine& engine,
    std::uint32_t requested_size,
    bool preserve_content) {
    if (requested_size <= engine.glyph_atlas_size) {
        return true;
    }
    WGPUTextureDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view("ProGPU native retained glyph atlas");
    descriptor.usage = glyph_atlas_usage(engine.glyph_uses_raster_shader());
    descriptor.dimension = WGPUTextureDimension_2D;
    descriptor.size = {requested_size, requested_size, 1U};
    descriptor.format = WGPUTextureFormat_R8Unorm;
    descriptor.mipLevelCount = 1U;
    descriptor.sampleCount = 1U;
    WGPUTexture texture = wgpuDeviceCreateTexture(engine.device, &descriptor);
    if (texture == nullptr) {
        return false;
    }
    WGPUTextureView view = wgpuTextureCreateView(texture, nullptr);
    if (view == nullptr) {
        wgpuTextureDestroy(texture);
        wgpuTextureRelease(texture);
        return false;
    }
    WGPUTexture old_texture = engine.glyph_atlas_texture;
    WGPUTextureView old_view = engine.glyph_atlas_texture_view;
    engine.glyph_atlas_texture_view = view;
    engine.glyph_atlas_texture = texture;
    WGPUBindGroup group = create_text_atlas_bind_group(
        engine,
        "ProGPU native resized text atlas bind group");
    if (group == nullptr) {
        engine.glyph_atlas_texture = old_texture;
        engine.glyph_atlas_texture_view = old_view;
        wgpuTextureViewRelease(view);
        wgpuTextureDestroy(texture);
        wgpuTextureRelease(texture);
        return false;
    }
    wgpuBindGroupRelease(engine.text_atlas_bind_group);
    engine.text_atlas_bind_group = group;
    bool preserved = false;
    // An open scene encoder may hold raster work into the old atlas that is not
    // submitted yet (the retained groups compiled before this one in a frame):
    // the copy then goes into that encoder, after that work and before the work
    // for the new atlas, and the old texture lives until the encoder is done.
    const bool in_scene_encoder = preserve_content && old_texture != nullptr &&
        engine.semantic_encoder != nullptr;
    if (in_scene_encoder) {
        progpu::native::webgpu::image_copy_texture source{};
        source.texture = old_texture;
        source.aspect = WGPUTextureAspect_All;
        progpu::native::webgpu::image_copy_texture destination{};
        destination.texture = texture;
        destination.aspect = WGPUTextureAspect_All;
        const WGPUExtent3D extent{
            engine.glyph_atlas_size, engine.glyph_atlas_size, 1U};
        wgpuCommandEncoderCopyTextureToTexture(
            engine.semantic_encoder, &source, &destination, &extent);
        preserved = true;
    } else if (preserve_content && old_texture != nullptr) {
        // The copy is its own submission, ahead of whatever is encoded for the
        // new atlas afterwards.
        WGPUCommandEncoderDescriptor encoder_descriptor{};
        encoder_descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native glyph atlas growth encoder");
        WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(
            engine.device, &encoder_descriptor);
        if (encoder != nullptr) {
            progpu::native::webgpu::image_copy_texture source{};
            source.texture = old_texture;
            source.aspect = WGPUTextureAspect_All;
            progpu::native::webgpu::image_copy_texture destination{};
            destination.texture = texture;
            destination.aspect = WGPUTextureAspect_All;
            const WGPUExtent3D extent{
                engine.glyph_atlas_size, engine.glyph_atlas_size, 1U};
            wgpuCommandEncoderCopyTextureToTexture(
                encoder, &source, &destination, &extent);
            WGPUCommandBufferDescriptor command_descriptor{};
            command_descriptor.label = progpu::native::webgpu::string_view(
                "ProGPU native glyph atlas growth commands");
            WGPUCommandBuffer command = wgpuCommandEncoderFinish(
                encoder, &command_descriptor);
            wgpuCommandEncoderRelease(encoder);
            if (command != nullptr) {
                engine.submit(command);
                wgpuCommandBufferRelease(command);
                preserved = true;
            }
        }
    }
    if (!preserved) {
        // The larger atlas starts empty: nothing the cache holds is in it.
        engine.glyph_atlas_cache.clear();
    }
    wgpuTextureViewRelease(old_view);
    if (!in_scene_encoder) {
        wgpuTextureDestroy(old_texture);
    }
    wgpuTextureRelease(old_texture);
    engine.glyph_atlas_size = requested_size;
    ++engine.glyph_atlas_generation;
    ++engine.glyph_atlas_growth_count;
    // A caller that placed tiles next to the kept ones cannot go on without
    // them.
    return preserved || !preserve_content;
}

bool recreate_glyph_atlas(progpu_native_engine& engine) {
    if (engine.glyph_atlas_texture == nullptr ||
        engine.glyph_atlas_sampler == nullptr ||
        engine.glyph_atlas_size == 0U) {
        return false;
    }
    WGPUTextureDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view("ProGPU native retained glyph atlas");
    descriptor.usage = glyph_atlas_usage(engine.glyph_uses_raster_shader());
    descriptor.dimension = WGPUTextureDimension_2D;
    descriptor.size = {engine.glyph_atlas_size, engine.glyph_atlas_size, 1U};
    descriptor.format = WGPUTextureFormat_R8Unorm;
    descriptor.mipLevelCount = 1U;
    descriptor.sampleCount = 1U;
    WGPUTexture texture = wgpuDeviceCreateTexture(engine.device, &descriptor);
    if (texture == nullptr) {
        return false;
    }
    WGPUTextureView view = wgpuTextureCreateView(texture, nullptr);
    if (view == nullptr) {
        wgpuTextureDestroy(texture);
        wgpuTextureRelease(texture);
        return false;
    }
    WGPUTexture old_texture = engine.glyph_atlas_texture;
    WGPUTextureView old_view = engine.glyph_atlas_texture_view;
    engine.glyph_atlas_texture = texture;
    engine.glyph_atlas_texture_view = view;
    WGPUBindGroup group = create_text_atlas_bind_group(
        engine,
        "ProGPU native text atlas bind group");
    if (group == nullptr) {
        engine.glyph_atlas_texture = old_texture;
        engine.glyph_atlas_texture_view = old_view;
        wgpuTextureViewRelease(view);
        wgpuTextureDestroy(texture);
        wgpuTextureRelease(texture);
        return false;
    }
    if (engine.text_atlas_bind_group != nullptr) {
        wgpuBindGroupRelease(engine.text_atlas_bind_group);
    }
    engine.text_atlas_bind_group = group;
    if (old_view != nullptr) {
        wgpuTextureViewRelease(old_view);
    }
    wgpuTextureRelease(old_texture);
    return true;
}

WGPUBindGroup create_text_uniform_bind_group_for_buffer(
    progpu_native_engine& engine,
    WGPUBuffer style_buffer,
    std::uint64_t style_buffer_size,
    const char* label) {
    return create_text_uniform_bind_group(engine, style_buffer, style_buffer_size, label);
}

bool refresh_text_atlas_bind_group(progpu_native_engine& engine) {
    WGPUBindGroup replacement = create_text_atlas_bind_group(
        engine,
        "ProGPU native refreshed text atlas bind group");
    if (replacement == nullptr) {
        return false;
    }
    if (engine.text_atlas_bind_group != nullptr) {
        wgpuBindGroupRelease(engine.text_atlas_bind_group);
    }
    engine.text_atlas_bind_group = replacement;
    return true;
}
