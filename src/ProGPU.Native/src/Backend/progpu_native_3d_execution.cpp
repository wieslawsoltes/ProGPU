#include "progpu_native_3d_execution.hpp"
#include "Native3DWgsl.generated.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <limits>
#include <vector>

namespace progpu::native::execution {
namespace {

template<typename T>
T read_record(const std::byte* bytes, std::size_t offset) noexcept {
    T value{};
    std::memcpy(&value, bytes + offset, sizeof(value));
    return value;
}

progpu_native_matrix_4x4 multiply(
    const progpu_native_matrix_4x4& left,
    const progpu_native_matrix_4x4& right) noexcept {
    progpu_native_matrix_4x4 result{};
    const auto* a = &left.m11;
    const auto* b = &right.m11;
    auto* r = &result.m11;
    for (std::size_t row = 0U; row < 4U; ++row) {
        for (std::size_t column = 0U; column < 4U; ++column) {
            float value = 0.0F;
            for (std::size_t inner = 0U; inner < 4U; ++inner) {
                value += a[row * 4U + inner] * b[inner * 4U + column];
            }
            r[row * 4U + column] = value;
        }
    }
    return result;
}

progpu_native_matrix_4x4 affine_matrix(
    const progpu_native_affine_2d& value) noexcept {
    return {
        value.m11, value.m12, 0.0F, 0.0F,
        value.m21, value.m22, 0.0F, 0.0F,
        0.0F, 0.0F, 1.0F, 0.0F,
        value.m31, value.m32, 0.0F, 1.0F};
}

void release_page_buffers(semantic_3d_page& page) noexcept {
    for (auto& binding : page.material_bind_groups) {
        if (binding != nullptr) {
            wgpuBindGroupRelease(binding);
        }
    }
    page.material_bind_groups.clear();
    if (page.bind_group != nullptr) {
        wgpuBindGroupRelease(page.bind_group);
        page.bind_group = nullptr;
    }
    const auto release = [](WGPUBuffer& buffer) noexcept {
        if (buffer != nullptr) {
            wgpuBufferRelease(buffer);
            buffer = nullptr;
        }
    };
    release(page.camera_buffer);
    release(page.line_buffer);
    release(page.mesh_buffer);
    release(page.vertex_buffer);
    release(page.index_buffer);
    release(page.edge_buffer);
    release(page.light_buffer);
    release(page.material_buffer);
    release(page.material_gradient_stop_buffer);
    page.cache_valid = false;
}

WGPUBindGroup create_material_bind_group(
    progpu_native_engine& engine,
    WGPUTextureView view) {
    const std::array<WGPUBindGroupEntry, 2U> entries{{
        {nullptr, 0U, nullptr, 0U, 0U,
            engine.semantic_3d_material_sampler, nullptr},
        {nullptr, 1U, nullptr, 0U, 0U, nullptr, view}}};
    WGPUBindGroupDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(
        "ProGPU native retained 3D material binding");
    descriptor.layout = engine.semantic_3d_material_layout;
    descriptor.entryCount = entries.size();
    descriptor.entries = entries.data();
    return wgpuDeviceCreateBindGroup(engine.device, &descriptor);
}

WGPUBuffer create_storage_buffer(
    progpu_native_engine& engine,
    const char* label,
    const void* data,
    std::size_t size,
    std::size_t minimum_size) {
    const std::size_t allocated = std::max(size, minimum_size);
    WGPUBufferDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(label);
    descriptor.usage = WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst;
    descriptor.size = allocated;
    WGPUBuffer result = wgpuDeviceCreateBuffer(engine.device, &descriptor);
    if (result != nullptr && size != 0U) {
        wgpuQueueWriteBuffer(engine.queue, result, 0U, data, size);
    }
    return result;
}

WGPURenderPipeline create_pipeline(
    progpu_native_engine& engine,
    const char* label,
    const char* vertex_entry,
    const char* fragment_entry,
    WGPUPrimitiveTopology topology,
    WGPUCullMode cull_mode = WGPUCullMode_None,
    bool depth_write = true,
    WGPUCompareFunction depth_compare =
        WGPUCompareFunction_LessEqual,
    WGPUPipelineLayout pipeline_layout = nullptr) {
    WGPUVertexState vertex{};
    vertex.module = engine.semantic_3d_shader;
    vertex.entryPoint = progpu::native::webgpu::string_view(vertex_entry);

    WGPUBlendState blend{};
    blend.color.srcFactor = WGPUBlendFactor_SrcAlpha;
    blend.color.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.color.operation = WGPUBlendOperation_Add;
    blend.alpha.srcFactor = WGPUBlendFactor_One;
    blend.alpha.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
    blend.alpha.operation = WGPUBlendOperation_Add;
    WGPUColorTargetState color{};
    color.format = engine.target_format;
    color.blend = &blend;
    color.writeMask = WGPUColorWriteMask_All;
    WGPUFragmentState fragment{};
    fragment.module = engine.semantic_3d_shader;
    fragment.entryPoint = progpu::native::webgpu::string_view(fragment_entry);
    fragment.targetCount = 1U;
    fragment.targets = &color;

    WGPUDepthStencilState depth{};
    depth.format = WGPUTextureFormat_Depth24Plus;
#if defined(PROGPU_NATIVE_DAWN_ABI)
    depth.depthWriteEnabled = depth_write
        ? WGPUOptionalBool_True
        : WGPUOptionalBool_False;
#else
    depth.depthWriteEnabled = depth_write;
#endif
    depth.depthCompare = depth_compare;
    depth.stencilFront.compare = WGPUCompareFunction_Always;
    depth.stencilFront.failOp = WGPUStencilOperation_Keep;
    depth.stencilFront.depthFailOp = WGPUStencilOperation_Keep;
    depth.stencilFront.passOp = WGPUStencilOperation_Keep;
    depth.stencilBack = depth.stencilFront;
    depth.stencilReadMask = 0xFFFFFFFFU;
    depth.stencilWriteMask = 0xFFFFFFFFU;

    WGPURenderPipelineDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(label);
    descriptor.layout = pipeline_layout != nullptr
        ? pipeline_layout : engine.semantic_3d_pipeline_layout;
    descriptor.vertex = vertex;
    descriptor.primitive.topology = topology;
    descriptor.primitive.frontFace = WGPUFrontFace_CCW;
    descriptor.primitive.cullMode = cull_mode;
    descriptor.depthStencil = &depth;
    descriptor.multisample.count = 1U;
    descriptor.multisample.mask = 0xFFFFFFFFU;
    descriptor.fragment = &fragment;
    return engine.pipelines.render(engine.device, ::progpu::native::pipeline_family::retained_3d, descriptor);
}

bool create_semantic_3d_resources(progpu_native_engine& engine) {
    if (engine.semantic_3d_shader != nullptr &&
        engine.semantic_3d_layout != nullptr &&
        engine.semantic_3d_pipeline_layout != nullptr &&
        engine.semantic_3d_material_layout != nullptr &&
        engine.semantic_3d_material_sampler != nullptr &&
        engine.semantic_3d_sentinel_texture != nullptr &&
        engine.semantic_3d_sentinel_view != nullptr) {
        return true;
    }
    if (engine.semantic_3d_shader == nullptr) {
        progpu::native::webgpu::wgsl_source wgsl(
            progpu::native::generated::native_3d_wgsl,
            progpu::native::generated::native_3d_wgsl_size);
        WGPUShaderModuleDescriptor descriptor{};
        descriptor.nextInChain = wgsl.chain();
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU shared Native3D.wgsl");
        engine.semantic_3d_shader = wgpuDeviceCreateShaderModule(
            engine.device, &descriptor);
        if (engine.semantic_3d_shader == nullptr) {
            return false;
        }
    }
    if (engine.semantic_3d_layout == nullptr) {
        std::array<WGPUBindGroupLayoutEntry, 9U> entries{};
        const std::array<std::uint64_t, 9U> sizes{{
            sizeof(progpu::native::three_d::camera_record),
            sizeof(progpu::native::three_d::line_record),
            sizeof(progpu::native::three_d::mesh_record),
            sizeof(progpu_native_scene_mesh_3d_vertex),
            sizeof(std::uint32_t),
            sizeof(progpu_native_scene_light_3d),
            sizeof(progpu_native_scene_brush),
            sizeof(progpu_native_scene_gradient_stop),
            sizeof(progpu::native::three_d::edge_record)}};
        for (std::uint32_t index = 0U; index < entries.size(); ++index) {
            entries[index].binding = index;
            // Keep the combined layout within WebGPU's per-stage storage limits.
            entries[index].visibility = (index == 0U || index == 2U)
                ? WGPUShaderStage_Vertex | WGPUShaderStage_Fragment
                : (index >= 5U && index <= 7U)
                    ? WGPUShaderStage_Fragment
                    : WGPUShaderStage_Vertex;
            entries[index].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
            entries[index].buffer.minBindingSize = sizes[index];
        }
        WGPUBindGroupLayoutDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native retained 3D storage layout");
        descriptor.entryCount = entries.size();
        descriptor.entries = entries.data();
        engine.semantic_3d_layout = wgpuDeviceCreateBindGroupLayout(
            engine.device, &descriptor);
        if (engine.semantic_3d_layout == nullptr) {
            return false;
        }
    }
    if (engine.semantic_3d_material_layout == nullptr) {
        std::array<WGPUBindGroupLayoutEntry, 2U> entries{};
        entries[0].binding = 0U;
        entries[0].visibility = WGPUShaderStage_Fragment;
        entries[0].sampler.type = WGPUSamplerBindingType_Filtering;
        entries[1].binding = 1U;
        entries[1].visibility = WGPUShaderStage_Fragment;
        entries[1].texture.sampleType = WGPUTextureSampleType_Float;
        entries[1].texture.viewDimension = WGPUTextureViewDimension_2D;
        entries[1].texture.multisampled = false;
        WGPUBindGroupLayoutDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native retained 3D material layout");
        descriptor.entryCount = entries.size();
        descriptor.entries = entries.data();
        engine.semantic_3d_material_layout =
            wgpuDeviceCreateBindGroupLayout(engine.device, &descriptor);
        if (engine.semantic_3d_material_layout == nullptr) {
            return false;
        }
    }
    if (engine.semantic_3d_material_sampler == nullptr) {
        WGPUSamplerDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native retained 3D material sampler");
        descriptor.addressModeU = WGPUAddressMode_ClampToEdge;
        descriptor.addressModeV = WGPUAddressMode_ClampToEdge;
        descriptor.addressModeW = WGPUAddressMode_ClampToEdge;
        descriptor.magFilter = WGPUFilterMode_Linear;
        descriptor.minFilter = WGPUFilterMode_Linear;
        descriptor.mipmapFilter = WGPUMipmapFilterMode_Nearest;
        descriptor.lodMinClamp = 0.0F;
        descriptor.lodMaxClamp = 0.0F;
        descriptor.maxAnisotropy = 1U;
        engine.semantic_3d_material_sampler =
            wgpuDeviceCreateSampler(engine.device, &descriptor);
        if (engine.semantic_3d_material_sampler == nullptr) {
            return false;
        }
    }
    if (engine.semantic_3d_sentinel_texture == nullptr) {
        WGPUTextureDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native retained 3D material sentinel");
        descriptor.usage = WGPUTextureUsage_TextureBinding;
        descriptor.dimension = WGPUTextureDimension_2D;
        descriptor.size = {1U, 1U, 1U};
        descriptor.format = WGPUTextureFormat_RGBA8Unorm;
        descriptor.mipLevelCount = 1U;
        descriptor.sampleCount = 1U;
        engine.semantic_3d_sentinel_texture =
            wgpuDeviceCreateTexture(engine.device, &descriptor);
        if (engine.semantic_3d_sentinel_texture == nullptr) {
            return false;
        }
    }
    if (engine.semantic_3d_sentinel_view == nullptr) {
        engine.semantic_3d_sentinel_view = wgpuTextureCreateView(
            engine.semantic_3d_sentinel_texture, nullptr);
        if (engine.semantic_3d_sentinel_view == nullptr) {
            return false;
        }
    }
    if (engine.semantic_3d_pipeline_layout == nullptr) {
        const std::array<WGPUBindGroupLayout, 2U> layouts{{
            engine.semantic_3d_layout,
            engine.semantic_3d_material_layout}};
        WGPUPipelineLayoutDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native retained 3D pipeline layout");
        descriptor.bindGroupLayoutCount = layouts.size();
        descriptor.bindGroupLayouts = layouts.data();
        engine.semantic_3d_pipeline_layout = wgpuDeviceCreatePipelineLayout(
            engine.device, &descriptor);
        if (engine.semantic_3d_pipeline_layout == nullptr) {
            return false;
        }
    }
    return true;
}

struct pipeline_requirements {
    bool line = false;
    bool mesh = false;
    bool front = false;
    bool back = false;
    bool strip = false;
    bool front_strip = false;
    bool back_strip = false;
    bool edge = false;
    bool occluded_edge = false;

    void include_mesh(std::uint32_t topology, std::uint32_t flags) noexcept {
        if (topology == PROGPU_NATIVE_MESH_3D_EDGE_LIST) {
            edge = true;
            occluded_edge |=
                (flags & PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_OCCLUDED) != 0U;
        } else if (topology == PROGPU_NATIVE_MESH_3D_TRIANGLE_STRIP) {
            if ((flags & PROGPU_NATIVE_MESH_3D_FRONT_FACE) != 0U) {
                front_strip = true;
            } else if ((flags & PROGPU_NATIVE_MESH_3D_BACK_FACE) != 0U) {
                back_strip = true;
            } else {
                strip = true;
            }
        } else if ((flags & PROGPU_NATIVE_MESH_3D_FRONT_FACE) != 0U) {
            front = true;
        } else if ((flags & PROGPU_NATIVE_MESH_3D_BACK_FACE) != 0U) {
            back = true;
        } else {
            mesh = true;
        }
    }
};

bool ensure_semantic_3d_pipelines(
    progpu_native_engine& engine,
    const pipeline_requirements& required) {
    if (required.line && engine.semantic_line_3d_pipeline == nullptr) {
        if (engine.semantic_line_3d_pipeline_layout == nullptr) {
            // Lines consume only group zero. Requiring the mesh material group
            // makes a line-only bundle invalid even though its shader never
            // reads that group; a preceding mesh draw must not be a prerequisite.
            WGPUPipelineLayoutDescriptor descriptor{};
            descriptor.label = progpu::native::webgpu::string_view(
                "ProGPU native retained 3D line layout");
            descriptor.bindGroupLayoutCount = 1U;
            descriptor.bindGroupLayouts = &engine.semantic_3d_layout;
            engine.semantic_line_3d_pipeline_layout =
                wgpuDeviceCreatePipelineLayout(engine.device, &descriptor);
            if (engine.semantic_line_3d_pipeline_layout == nullptr) {
                return false;
            }
        }
        engine.semantic_line_3d_pipeline = create_pipeline(
            engine, "ProGPU native retained 3D line pipeline",
            "vs_line_3d", "fs_line_3d", WGPUPrimitiveTopology_TriangleList,
            WGPUCullMode_None, true, WGPUCompareFunction_LessEqual,
            engine.semantic_line_3d_pipeline_layout);
    }
    if (required.mesh && engine.semantic_mesh_3d_pipeline == nullptr) {
        engine.semantic_mesh_3d_pipeline = create_pipeline(
            engine, "ProGPU native retained 3D mesh pipeline",
            "vs_mesh_3d", "fs_mesh_3d", WGPUPrimitiveTopology_TriangleList,
            WGPUCullMode_None);
    }
    if (required.front && engine.semantic_mesh_front_3d_pipeline == nullptr) {
        engine.semantic_mesh_front_3d_pipeline = create_pipeline(
            engine, "ProGPU native retained 3D front-face mesh pipeline",
            "vs_mesh_3d", "fs_mesh_3d", WGPUPrimitiveTopology_TriangleList,
            WGPUCullMode_Back);
    }
    if (required.back && engine.semantic_mesh_back_3d_pipeline == nullptr) {
        engine.semantic_mesh_back_3d_pipeline = create_pipeline(
            engine, "ProGPU native retained 3D back-face mesh pipeline",
            "vs_mesh_3d", "fs_mesh_3d", WGPUPrimitiveTopology_TriangleList,
            WGPUCullMode_Front);
    }
    // All indexed topologies retain independent front/back material culling.
    if (required.strip && engine.semantic_mesh_strip_3d_pipeline == nullptr) {
        engine.semantic_mesh_strip_3d_pipeline = create_pipeline(
            engine, "ProGPU native retained 3D mesh strip pipeline",
            "vs_mesh_3d", "fs_mesh_3d", WGPUPrimitiveTopology_TriangleStrip,
            WGPUCullMode_None);
    }
    if (required.front_strip &&
        engine.semantic_mesh_front_strip_3d_pipeline == nullptr) {
        engine.semantic_mesh_front_strip_3d_pipeline = create_pipeline(
            engine, "ProGPU native retained 3D front-face mesh strip pipeline",
            "vs_mesh_3d", "fs_mesh_3d", WGPUPrimitiveTopology_TriangleStrip,
            WGPUCullMode_Back);
    }
    if (required.back_strip &&
        engine.semantic_mesh_back_strip_3d_pipeline == nullptr) {
        engine.semantic_mesh_back_strip_3d_pipeline = create_pipeline(
            engine, "ProGPU native retained 3D back-face mesh strip pipeline",
            "vs_mesh_3d", "fs_mesh_3d", WGPUPrimitiveTopology_TriangleStrip,
            WGPUCullMode_Front);
    }
    if (required.edge && engine.semantic_mesh_edge_3d_pipeline == nullptr) {
        engine.semantic_mesh_edge_3d_pipeline = create_pipeline(
            engine, "ProGPU native retained visible mesh edge pipeline",
            "vs_mesh_edge_3d", "fs_mesh_edge_visible_3d",
            WGPUPrimitiveTopology_TriangleList,
            WGPUCullMode_None,
            false,
            WGPUCompareFunction_LessEqual);
    }
    if (required.occluded_edge &&
        engine.semantic_mesh_occluded_edge_3d_pipeline == nullptr) {
        engine.semantic_mesh_occluded_edge_3d_pipeline = create_pipeline(
            engine, "ProGPU native retained occluded mesh edge pipeline",
            "vs_mesh_edge_3d", "fs_mesh_edge_occluded_3d",
            WGPUPrimitiveTopology_TriangleList,
            WGPUCullMode_None,
            false,
            WGPUCompareFunction_Greater);
    }
    return (!required.line || engine.semantic_line_3d_pipeline != nullptr) &&
        (!required.mesh || engine.semantic_mesh_3d_pipeline != nullptr) &&
        (!required.front_strip || engine.semantic_mesh_front_strip_3d_pipeline != nullptr) &&
        (!required.back_strip || engine.semantic_mesh_back_strip_3d_pipeline != nullptr) &&
        (!required.front || engine.semantic_mesh_front_3d_pipeline != nullptr) &&
        (!required.back || engine.semantic_mesh_back_3d_pipeline != nullptr) &&
        (!required.strip || engine.semantic_mesh_strip_3d_pipeline != nullptr) &&
        (!required.edge || engine.semantic_mesh_edge_3d_pipeline != nullptr) &&
        (!required.occluded_edge || engine.semantic_mesh_occluded_edge_3d_pipeline != nullptr);
}

} // namespace

progpu_native_status compile_semantic_3d_page(
    progpu_native_engine& engine,
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    const progpu_native_scene_frame& frame,
    std::uint32_t expected_draw_count,
    std::uint64_t& upload_bytes) {
    auto& page = engine.compiled->scene_3d_cache;
    if (expected_draw_count == 0U) {
        upload_bytes = 0U;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (page.cache_valid && page.scene_hash == engine.compiled->hashes.three_d &&
        page.dpi_scale == frame.dpi_scale &&
        page.target_width == frame.width && page.target_height == frame.height &&
        page.draws.size() == expected_draw_count) {
        upload_bytes = 0U;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (!create_semantic_3d_resources(engine)) {
        return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native retained 3D resources could not be created.");
    }

    pipeline_requirements required;
    std::vector<progpu::native::three_d::camera_record> cameras;
    std::vector<progpu::native::three_d::line_record> lines;
    std::vector<progpu::native::three_d::mesh_record> meshes;
    std::vector<progpu_native_scene_mesh_3d_vertex> vertices;
    std::vector<std::uint32_t> indices;
    std::vector<progpu::native::three_d::edge_record> edges;
    std::vector<progpu_native_scene_light_3d> lights;
    std::vector<progpu_native_scene_brush> materials;
    std::vector<progpu_native_scene_gradient_stop> material_gradient_stops;
    std::vector<semantic_3d_draw> draws;
    std::vector<std::uint32_t> topologies;
    std::vector<std::uint32_t> mesh_flags;
    std::vector<std::uint32_t> mesh_face_flags;
    std::vector<std::uint32_t> mesh_index_counts;
    std::vector<std::uint32_t> mesh_edge_offsets;
    std::vector<std::uint32_t> mesh_edge_counts;
    std::vector<std::uint32_t> mesh_edge_vertex_counts;
    std::vector<WGPUTextureView> material_views;
    try {
        draws.reserve(expected_draw_count);
        semantic_state_cursor state_cursor(
            bytes, header, frame.dpi_scale);
        semantic_layer_target_cursor target_cursor(
            bytes, frame.width, frame.height, frame.dpi_scale);
        for (std::uint32_t command_index = 0U;
             command_index < header.command_count; ++command_index) {
            const auto command = read_record<progpu_native_scene_command>(
                bytes, header.command_offset +
                    static_cast<std::size_t>(command_index) * header.command_stride);
            const auto target = target_cursor.advance(command);
            // A render-target crop is pixel placement, not a model-space
            // transform. Camera viewport mapping below owns that translation.
            const auto state = state_cursor.advance(command);
            if (command.kind !=
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH &&
                command.kind !=
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH) {
                continue;
            }
            const auto resource = read_record<progpu_native_scene_resource>(
                bytes, header.resource_offset +
                    static_cast<std::size_t>(command.resource_index) * header.resource_stride);
            const auto camera = read_record<progpu_native_scene_camera_3d>(
                bytes, command.payload_offset);
            progpu::native::three_d::camera_record gpu_camera{};
            gpu_camera.projection = camera.projection;
            gpu_camera.view = camera.view;
            gpu_camera.camera_position[0] = camera.camera_position.x;
            gpu_camera.camera_position[1] = camera.camera_position.y;
            gpu_camera.camera_position[2] = camera.camera_position.z;
            gpu_camera.camera_position[3] = 1.0F;
            gpu_camera.viewport[0] = static_cast<float>(std::max(1U, target.width));
            gpu_camera.viewport[1] = static_cast<float>(std::max(1U, target.height));
            gpu_camera.viewport[2] = frame.dpi_scale;
            gpu_camera.viewport[3] = 0.0F;
            // Preserve the full camera viewport even when only its intersection
            // with this target is visible. Clamping it rescales projected content.
            gpu_camera.viewport_rect[0] = command.bounds_x * frame.dpi_scale - static_cast<float>(target.x);
            gpu_camera.viewport_rect[1] = command.bounds_y * frame.dpi_scale - static_cast<float>(target.y);
            gpu_camera.viewport_rect[2] = command.bounds_width * frame.dpi_scale;
            gpu_camera.viewport_rect[3] = command.bounds_height * frame.dpi_scale;
            const auto camera_index = static_cast<std::uint32_t>(cameras.size());
            cameras.push_back(gpu_camera);
            const auto state_transform = affine_matrix(state.transform);

            if (command.kind ==
                PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH) {
                const auto count = resource.payload_size /
                    sizeof(progpu_native_scene_line_3d);
                const auto first = static_cast<std::uint32_t>(lines.size());
                for (std::uint32_t index = 0U; index < count; ++index) {
                    const auto source = read_record<progpu_native_scene_line_3d>(
                        bytes, resource.payload_offset +
                            static_cast<std::size_t>(index) *
                                sizeof(progpu_native_scene_line_3d));
                    progpu::native::three_d::line_record line{};
                    line.start[0] = source.start.x;
                    line.start[1] = source.start.y;
                    line.start[2] = source.start.z;
                    line.start[3] = 1.0F;
                    line.end[0] = source.end.x;
                    line.end[1] = source.end.y;
                    line.end[2] = source.end.z;
                    line.end[3] = 1.0F;
                    line.color = source.color;
                    line.thickness = source.thickness;
                    line.opacity = source.opacity * state.opacity;
                    line.camera_index = camera_index;
                    line.transform = multiply(source.transform, state_transform);
                    lines.push_back(line);
                }
                draws.push_back({command.kind, first,
                    static_cast<std::uint32_t>(count)});
                required.line = true;
                continue;
            }

            const auto mesh_count = resource.payload_size /
                sizeof(progpu_native_scene_mesh_3d);
            std::size_t source_vertex_count = 0U;
            std::size_t source_index_count = 0U;
            std::size_t source_light_count = 0U;
            for (std::uint32_t index = 0U; index < mesh_count; ++index) {
                const auto mesh = read_record<progpu_native_scene_mesh_3d>(
                    bytes, resource.payload_offset +
                        static_cast<std::size_t>(index) *
                            sizeof(progpu_native_scene_mesh_3d));
                source_vertex_count = std::max(source_vertex_count,
                    static_cast<std::size_t>(mesh.vertex_offset) + mesh.vertex_count);
                source_index_count = std::max(source_index_count,
                    static_cast<std::size_t>(mesh.index_offset) + mesh.index_count);
                source_light_count = std::max(source_light_count,
                    static_cast<std::size_t>(mesh.light_offset) + mesh.light_count);
            }
            const auto vertex_base = static_cast<std::uint32_t>(vertices.size());
            const auto* source_vertices = reinterpret_cast<
                const progpu_native_scene_mesh_3d_vertex*>(
                    bytes + resource.auxiliary_offset);
            const auto* source_indices = reinterpret_cast<const std::uint32_t*>(
                bytes + resource.auxiliary_offset +
                    source_vertex_count * sizeof(progpu_native_scene_mesh_3d_vertex));
            const auto* source_lights = reinterpret_cast<
                const progpu_native_scene_light_3d*>(
                    bytes + resource.auxiliary_offset +
                    source_vertex_count *
                        sizeof(progpu_native_scene_mesh_3d_vertex) +
                    source_index_count * sizeof(std::uint32_t));
            const bool has_materials = command.payload_size >
                sizeof(progpu_native_scene_camera_3d);
            progpu_native_scene_resource material_resource{};
            progpu_native_scene_mesh_3d_materials material_map{};
            std::uint32_t material_indices_offset = 0U;
            if (has_materials) {
                const std::uint32_t material_map_offset =
                    command.payload_offset +
                        sizeof(progpu_native_scene_camera_3d);
                material_map = read_record<
                    progpu_native_scene_mesh_3d_materials>(
                        bytes, material_map_offset);
                material_indices_offset = material_map_offset +
                    sizeof(material_map);
                material_resource = read_record<
                    progpu_native_scene_resource>(
                        bytes,
                        header.resource_offset +
                            static_cast<std::size_t>(
                                material_map.brush_resource_index) *
                                header.resource_stride);
            }
            vertices.insert(vertices.end(), source_vertices,
                source_vertices + source_vertex_count);
            const auto light_base = static_cast<std::uint32_t>(lights.size());
            lights.insert(
                lights.end(), source_lights, source_lights + source_light_count);
            const auto first = static_cast<std::uint32_t>(meshes.size());
            for (std::uint32_t index = 0U; index < mesh_count; ++index) {
                const auto source = read_record<progpu_native_scene_mesh_3d>(
                    bytes, resource.payload_offset +
                        static_cast<std::size_t>(index) *
                            sizeof(progpu_native_scene_mesh_3d));
                progpu::native::three_d::mesh_record mesh{};
                mesh.flags = source.flags;
                // Triangle strips are expanded once into canonical triangle
                // lists so derivative barycentric wire coverage is exact for
                // both public topology modes and the replay pipeline is stable.
                const bool is_edge_list =
                    source.topology == PROGPU_NATIVE_MESH_3D_EDGE_LIST;
                mesh.topology = is_edge_list
                    ? PROGPU_NATIVE_MESH_3D_EDGE_LIST
                    : PROGPU_NATIVE_MESH_3D_TRIANGLES;
                mesh.render_mode = source.render_mode;
                mesh.camera_index = camera_index;
                mesh.vertex_offset = vertex_base + source.vertex_offset;
                mesh.vertex_count = source.vertex_count;
                mesh.index_offset = static_cast<std::uint32_t>(indices.size());
                const auto edge_offset =
                    static_cast<std::uint32_t>(edges.size());
                if (is_edge_list) {
                    const auto mesh_record_index =
                        static_cast<std::uint32_t>(meshes.size());
                    for (std::uint32_t vertex = 0U;
                         vertex < source.vertex_count;
                         vertex += 2U) {
                        const auto& first_vertex = source_vertices[
                            source.vertex_offset + vertex];
                        const auto& second_vertex = source_vertices[
                            source.vertex_offset + vertex + 1U];
                        progpu::native::three_d::edge_record edge{};
                        edge.start = {first_vertex.position.x,
                            first_vertex.position.y,
                            first_vertex.position.z, 1.0F};
                        edge.end = {second_vertex.position.x,
                            second_vertex.position.y,
                            second_vertex.position.z, 1.0F};
                        edge.first_normal = {first_vertex.normal.x,
                            first_vertex.normal.y,
                            first_vertex.normal.z, 0.0F};
                        edge.second_normal = {second_vertex.normal.x,
                            second_vertex.normal.y,
                            second_vertex.normal.z, 0.0F};
                        edge.mesh_index = mesh_record_index;
                        edge.topology = static_cast<std::uint32_t>(
                            first_vertex.texture_coordinate.x);
                        edges.push_back(edge);
                    }
                } else if (source.topology ==
                        PROGPU_NATIVE_MESH_3D_TRIANGLES) {
                    indices.insert(
                        indices.end(),
                        source_indices + source.index_offset,
                        source_indices + source.index_offset +
                            source.index_count);
                } else {
                    for (std::uint32_t strip = 2U;
                         strip < source.index_count;
                         ++strip) {
                        const auto a = source_indices[
                            source.index_offset + strip - 2U];
                        const auto b = source_indices[
                            source.index_offset + strip - 1U];
                        const auto c = source_indices[
                            source.index_offset + strip];
                        if (a == b || b == c || a == c) {
                            continue;
                        }
                        if ((strip & 1U) == 0U) {
                            indices.insert(indices.end(), {a, b, c});
                        } else {
                            indices.insert(indices.end(), {b, a, c});
                        }
                    }
                }
                mesh.index_count = static_cast<std::uint32_t>(
                    indices.size() - mesh.index_offset);
                mesh.model_transform = multiply(source.model_transform, state_transform);
                mesh.normal_transform = source.normal_transform;
                mesh.color = source.color;
                mesh.light_direction = source.light_direction;
                mesh.ambient_color = source.ambient_color;
                mesh.specular_color = source.specular_color;
                mesh.material_ambient = source.material_ambient;
                mesh.opacity = source.opacity * state.opacity;
                mesh.shading_mode = source.shading_mode;
                mesh.material_image_resource_index =
                    source.material_image_resource_index;
                mesh.material_factors = source.material_factors;
                mesh.light_offset = light_base + source.light_offset;
                mesh.light_count = source.light_count;
                meshes.push_back(mesh);
                WGPUTextureView material_view =
                    engine.semantic_3d_sentinel_view;
                if ((source.flags &
                        PROGPU_NATIVE_MESH_3D_MATERIAL_IMAGE) != 0U) {
                    const auto image_resource =
                        read_record<progpu_native_scene_resource>(
                            bytes,
                            header.resource_offset +
                                source.material_image_resource_index *
                                    header.resource_stride);
                    const auto* binding =
                        engine.find_semantic_external_image_binding(
                            image_resource.resource_id,
                            image_resource.generation);
                    if (binding == nullptr) {
                        return engine.fail(
                            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                            "A retained 3D material image binding is missing or stale.");
                    }
                    material_view = binding->view;
                }
                material_views.push_back(material_view);
                topologies.push_back(mesh.topology);
                mesh_flags.push_back(mesh.flags);
                // Use the compiled topology: source strips have already become
                // triangle lists. Keep face and occluded-edge passes independent.
                required.include_mesh(mesh.topology, source.flags);
                progpu_native_scene_brush material{};
                material.type = PROGPU_NATIVE_SCENE_BRUSH_SOLID;
                material.opacity = 1.0F;
                material.colors[0] = {1.0F, 1.0F, 1.0F, 1.0F};
                material.coordinate_transform0[0] = 1.0F;
                material.coordinate_transform1[1] = 1.0F;
                if (has_materials) {
                    const auto brush_index = read_record<std::uint32_t>(
                        bytes,
                        material_indices_offset +
                            static_cast<std::size_t>(index) *
                                sizeof(std::uint32_t));
                    material = read_record<progpu_native_scene_brush>(
                        bytes,
                        material_resource.payload_offset +
                            static_cast<std::size_t>(brush_index) *
                                sizeof(progpu_native_scene_brush));
                    const std::uint32_t stop_count =
                        progpu::native::semantic::
                            semantic_brush_stored_stop_count(material);
                    const std::uint32_t source_stop_offset =
                        material.stop_offset;
                    material.stop_offset = static_cast<std::uint32_t>(
                        material_gradient_stops.size());
                    for (std::uint32_t stop_index = 0U;
                         stop_index < stop_count;
                         ++stop_index) {
                        material_gradient_stops.push_back(read_record<
                            progpu_native_scene_gradient_stop>(
                                bytes,
                                material_resource.auxiliary_offset +
                                    static_cast<std::size_t>(
                                        source_stop_offset + stop_index) *
                                        sizeof(
                                            progpu_native_scene_gradient_stop)));
                    }
                }
                materials.push_back(material);
                mesh_face_flags.push_back(source.flags);
                mesh_index_counts.push_back(mesh.index_count);
                mesh_edge_offsets.push_back(edge_offset);
                mesh_edge_counts.push_back(
                    static_cast<std::uint32_t>(
                        edges.size() - edge_offset));
                mesh_edge_vertex_counts.push_back(
                    is_edge_list && source.specular_color.y > 0.0F
                        ? 18U
                        : 6U);
            }
            draws.push_back({command.kind, first,
                static_cast<std::uint32_t>(mesh_count)});
        }
    } catch (const std::bad_alloc&) {
        return engine.fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The native retained 3D page could not be compiled.");
    }
    if (draws.size() != expected_draw_count) {
        return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native retained 3D draw count changed after preflight.");
    }
    if (!ensure_semantic_3d_pipelines(engine, required)) {
        return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native retained 3D pipelines could not be created.");
    }

    release_page_buffers(page);
    page.camera_buffer = create_storage_buffer(engine, "ProGPU 3D cameras",
        cameras.data(), cameras.size() * sizeof(cameras[0]), sizeof(cameras[0]));
    page.line_buffer = create_storage_buffer(engine, "ProGPU 3D lines",
        lines.data(), lines.size() * sizeof(lines[0]), sizeof(lines[0]));
    page.mesh_buffer = create_storage_buffer(engine, "ProGPU 3D meshes",
        meshes.data(), meshes.size() * sizeof(meshes[0]), sizeof(meshes[0]));
    page.vertex_buffer = create_storage_buffer(engine, "ProGPU 3D vertices",
        vertices.data(), vertices.size() * sizeof(vertices[0]), sizeof(vertices[0]));
    page.index_buffer = create_storage_buffer(engine, "ProGPU 3D indices",
        indices.data(), indices.size() * sizeof(indices[0]), sizeof(indices[0]));
    page.light_buffer = create_storage_buffer(engine, "ProGPU 3D lights",
        lights.data(), lights.size() * sizeof(lights[0]), sizeof(lights[0]));
    page.edge_buffer = create_storage_buffer(engine, "ProGPU 3D mesh edges",
        edges.data(), edges.size() * sizeof(edges[0]), sizeof(edges[0]));
    page.material_buffer = create_storage_buffer(
        engine, "ProGPU 3D materials",
        materials.data(), materials.size() * sizeof(materials[0]),
        sizeof(materials[0]));
    page.material_gradient_stop_buffer = create_storage_buffer(
        engine, "ProGPU 3D material gradient stops",
        material_gradient_stops.data(),
        material_gradient_stops.size() * sizeof(material_gradient_stops[0]),
        sizeof(material_gradient_stops[0]));
    if (page.camera_buffer == nullptr || page.line_buffer == nullptr ||
        page.mesh_buffer == nullptr || page.vertex_buffer == nullptr ||
        page.index_buffer == nullptr || page.edge_buffer == nullptr || page.light_buffer == nullptr ||
        page.material_buffer == nullptr ||
        page.material_gradient_stop_buffer == nullptr) {
        release_page_buffers(page);
        return engine.fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The native retained 3D GPU page could not be allocated.");
    }
    std::array<WGPUBindGroupEntry, 9U> entries{};
    const std::array<WGPUBuffer, 9U> buffers{{page.camera_buffer,
        page.line_buffer, page.mesh_buffer, page.vertex_buffer,
        page.index_buffer, page.light_buffer, page.material_buffer,
        page.material_gradient_stop_buffer, page.edge_buffer}};
    const std::array<std::uint64_t, 9U> sizes{{
        std::max<std::uint64_t>(sizeof(cameras[0]), cameras.size() * sizeof(cameras[0])),
        std::max<std::uint64_t>(sizeof(lines[0]), lines.size() * sizeof(lines[0])),
        std::max<std::uint64_t>(sizeof(meshes[0]), meshes.size() * sizeof(meshes[0])),
        std::max<std::uint64_t>(sizeof(vertices[0]), vertices.size() * sizeof(vertices[0])),
        std::max<std::uint64_t>(sizeof(indices[0]), indices.size() * sizeof(indices[0])),
        std::max<std::uint64_t>(sizeof(lights[0]), lights.size() * sizeof(lights[0])),
        std::max<std::uint64_t>(sizeof(materials[0]), materials.size() * sizeof(materials[0])),
        std::max<std::uint64_t>(sizeof(material_gradient_stops[0]),
            material_gradient_stops.size() * sizeof(material_gradient_stops[0])),
        std::max<std::uint64_t>(sizeof(edges[0]), edges.size() * sizeof(edges[0]))}};
    for (std::uint32_t index = 0U; index < entries.size(); ++index) {
        entries[index].binding = index;
        entries[index].buffer = buffers[index];
        entries[index].size = sizes[index];
    }
    WGPUBindGroupDescriptor bind_descriptor{};
    bind_descriptor.label = progpu::native::webgpu::string_view(
        "ProGPU native retained 3D storage binding");
    bind_descriptor.layout = engine.semantic_3d_layout;
    bind_descriptor.entryCount = entries.size();
    bind_descriptor.entries = entries.data();
    page.bind_group = wgpuDeviceCreateBindGroup(engine.device, &bind_descriptor);
    if (page.bind_group == nullptr) {
        release_page_buffers(page);
        return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native retained 3D storage binding could not be created.");
    }
    try {
        page.material_bind_groups.reserve(material_views.size());
        for (auto view : material_views) {
            auto binding = create_material_bind_group(engine, view);
            if (binding == nullptr) {
                release_page_buffers(page);
                return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "A native retained 3D material binding could not be created.");
            }
            page.material_bind_groups.push_back(binding);
        }
    } catch (const std::bad_alloc&) {
        release_page_buffers(page);
        return engine.fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The native retained 3D material binding table could not be allocated.");
    }
    page.draws = std::move(draws);
    page.mesh_topologies = std::move(topologies);
    page.mesh_flags = std::move(mesh_flags);
    page.mesh_face_flags = std::move(mesh_face_flags);
    page.mesh_index_counts = std::move(mesh_index_counts);
    page.mesh_edge_offsets = std::move(mesh_edge_offsets);
    page.mesh_edge_counts = std::move(mesh_edge_counts);
    page.mesh_edge_vertex_counts = std::move(mesh_edge_vertex_counts);
    page.scene_hash = engine.compiled->hashes.three_d;
    page.dpi_scale = frame.dpi_scale;
    page.target_width = frame.width;
    page.target_height = frame.height;
    page.cache_valid = true;
    upload_bytes = cameras.size() * sizeof(cameras[0]) +
        lines.size() * sizeof(lines[0]) + meshes.size() * sizeof(meshes[0]) +
        vertices.size() * sizeof(vertices[0]) + indices.size() * sizeof(indices[0]) +
        lights.size() * sizeof(lights[0]) +
        materials.size() * sizeof(materials[0]) +
        material_gradient_stops.size() * sizeof(material_gradient_stops[0]) +
        edges.size() * sizeof(edges[0]);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status encode_semantic_3d_bundle_draw(
    progpu_native_engine& engine,
    WGPURenderBundleEncoder encoder,
    const semantic_3d_draw& draw) {
    if (encoder == nullptr || engine.compiled->scene_3d_cache.bind_group == nullptr) {
        return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native retained 3D replay binding is unavailable.");
    }
    wgpuRenderBundleEncoderSetBindGroup(
        encoder, 0U, engine.compiled->scene_3d_cache.bind_group, 0U, nullptr);
    if (draw.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH) {
        wgpuRenderBundleEncoderSetPipeline(
            encoder, engine.semantic_line_3d_pipeline);
        wgpuRenderBundleEncoderDraw(
            encoder, 6U, draw.record_count, 0U, draw.first_record);
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    for (std::uint32_t index = 0U; index < draw.record_count; ++index) {
        const std::uint32_t record = draw.first_record + index;
        if (record >= engine.compiled->scene_3d_cache.mesh_face_flags.size() ||
            record >= engine.compiled->scene_3d_cache.mesh_topologies.size() ||
            record >= engine.compiled->scene_3d_cache.mesh_flags.size() ||
            record >= engine.compiled->scene_3d_cache.mesh_index_counts.size() ||
            record >= engine.compiled->scene_3d_cache.mesh_edge_offsets.size() ||
            record >= engine.compiled->scene_3d_cache.mesh_edge_counts.size() ||
            record >= engine.compiled->scene_3d_cache.mesh_edge_vertex_counts.size() ||
            record >= engine.compiled->scene_3d_cache.material_bind_groups.size()) {
            return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native retained 3D mesh face-mode index is invalid.");
        }
        const auto topology = engine.compiled->scene_3d_cache.mesh_topologies[record];
        wgpuRenderBundleEncoderSetBindGroup(
            encoder, 1U,
            engine.compiled->scene_3d_cache.material_bind_groups[record],
            0U, nullptr);
        if (topology == PROGPU_NATIVE_MESH_3D_EDGE_LIST) {
            const auto edge_count =
                engine.compiled->scene_3d_cache.mesh_edge_counts[record];
            const auto edge_offset =
                engine.compiled->scene_3d_cache.mesh_edge_offsets[record];
            const auto edge_vertex_count =
                engine.compiled->scene_3d_cache.mesh_edge_vertex_counts[record];
            wgpuRenderBundleEncoderSetPipeline(
                encoder,
                engine.semantic_mesh_edge_3d_pipeline);
            wgpuRenderBundleEncoderDraw(
                encoder,
                edge_vertex_count,
                edge_count,
                0U,
                edge_offset);
            if ((engine.compiled->scene_3d_cache.mesh_flags[record] &
                    PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_OCCLUDED) != 0U) {
                wgpuRenderBundleEncoderSetPipeline(
                    encoder,
                    engine.semantic_mesh_occluded_edge_3d_pipeline);
                wgpuRenderBundleEncoderDraw(
                    encoder,
                    edge_vertex_count,
                    edge_count,
                    0U,
                    edge_offset);
            }
            continue;
        }
        const auto face_flags = engine.compiled->scene_3d_cache.mesh_face_flags[record];
        const bool strip = topology == PROGPU_NATIVE_MESH_3D_TRIANGLE_STRIP;
        const auto pipeline =
            (face_flags & PROGPU_NATIVE_MESH_3D_FRONT_FACE) != 0U
                ? (strip ? engine.semantic_mesh_front_strip_3d_pipeline
                         : engine.semantic_mesh_front_3d_pipeline)
                : (face_flags & PROGPU_NATIVE_MESH_3D_BACK_FACE) != 0U
                    ? (strip ? engine.semantic_mesh_back_strip_3d_pipeline
                             : engine.semantic_mesh_back_3d_pipeline)
                    : (strip ? engine.semantic_mesh_strip_3d_pipeline
                             : engine.semantic_mesh_3d_pipeline);
        wgpuRenderBundleEncoderSetPipeline(encoder, pipeline);
        wgpuRenderBundleEncoderDraw(
            encoder,
            engine.compiled->scene_3d_cache.mesh_index_counts[record],
            1U,
            0U,
            record);
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}


// The prewarm of #466 makes every pipeline of retained 3D.
bool prewarm_retained_3d(progpu_native_engine& engine) {
    pipeline_requirements required{};
    required.line = required.mesh = required.front = required.back = true;
    required.strip = required.front_strip = required.back_strip = true;
    required.edge = required.occluded_edge = true;
    return create_semantic_3d_resources(engine) && ensure_semantic_3d_pipelines(engine, required);
}

} // namespace progpu::native::execution
