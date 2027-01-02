// Unified multi-pass WGSL effect graph executor (progpu_native_effect_graph.h):
// compiles arbitrary WGSL fullscreen-triangle passes or built-in Acrylic/Mica/LiquidGlass/Transition
// presets, pools intermediate textures across RGBA8Unorm/BGRA8Unorm/RGBA16Float, updates per-pass
// uniforms dynamically without rebuilding pipelines, and executes all passes inside a SINGLE
// WGPUCommandEncoder submission.

#include "progpu_native.h"
#include "progpu_native_effect_graph.h"
#include "NativeEffectGraphAcrylicMicaWgsl.generated.hpp"
#include "NativeEffectGraphDualKawaseWgsl.generated.hpp"
#include "NativeEffectGraphLiquidGlassWgsl.generated.hpp"
#include "NativeEffectGraphTransitionWgsl.generated.hpp"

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

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <new>
#include <string>
#include <string_view>
#include <vector>

using progpu::native::pipeline_family;
namespace pipeline_fingerprint = progpu::native::pipeline_fingerprint;

namespace {

namespace webgpu = progpu::native::webgpu;

constexpr std::size_t sampler_mode_count = 5U;
constexpr std::uint32_t max_kawase_iterations = 5U;

static_assert(sizeof(progpu_native_effect_graph_input_binding) == 8U);
static_assert(sizeof(progpu_native_effect_graph_acrylic_desc) == 128U);
static_assert(sizeof(progpu_native_effect_graph_mica_desc) == 88U);
static_assert(sizeof(progpu_native_effect_graph_liquid_glass_desc) == 176U);
static_assert(sizeof(progpu_native_effect_graph_transition_desc) == 32U);

bool is_finite_scalar(float v) noexcept {
    return std::isfinite(v);
}

template <std::size_t N>
bool is_finite_array(const float (&values)[N]) noexcept {
    for (float v : values) {
        if (!std::isfinite(v)) {
            return false;
        }
    }
    return true;
}

bool is_valid_sampler_mode(std::uint32_t mode) noexcept {
    return mode <= PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_NEAREST_REPEAT;
}

bool is_valid_format(std::uint32_t fmt) noexcept {
    return fmt <= PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA16_FLOAT;
}

WGPUTextureFormat to_wgpu_format(std::uint32_t fmt) noexcept {
    switch (fmt) {
        case PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_BGRA8_UNORM:
            return WGPUTextureFormat_BGRA8Unorm;
        case PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA16_FLOAT:
            return WGPUTextureFormat_RGBA16Float;
        default:
            return WGPUTextureFormat_RGBA8Unorm;
    }
}

std::uint32_t shifted_extent(std::uint32_t value, std::uint32_t shift) noexcept {
    const std::uint32_t safe_shift = std::min(shift, static_cast<std::uint32_t>(PROGPU_NATIVE_EFFECT_GRAPH_MAX_DOWNSAMPLE_SHIFT));
    const std::uint32_t scaled = value >> safe_shift;
    return scaled > 0U ? scaled : 1U;
}

WGPUSampler create_sampler_for_mode(WGPUDevice device, std::uint32_t mode) {
    WGPUSamplerDescriptor desc{};
    desc.label = webgpu::string_view("ProGPU effect graph sampler");
    desc.lodMinClamp = 0.0F;
    desc.lodMaxClamp = 0.0F;
    desc.maxAnisotropy = 1U;
    desc.mipmapFilter = WGPUMipmapFilterMode_Nearest;

    switch (mode) {
        case PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_REPEAT:
            desc.addressModeU = WGPUAddressMode_Repeat;
            desc.addressModeV = WGPUAddressMode_Repeat;
            desc.addressModeW = WGPUAddressMode_Repeat;
            desc.magFilter = WGPUFilterMode_Linear;
            desc.minFilter = WGPUFilterMode_Linear;
            break;
        case PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_MIRROR:
            desc.addressModeU = WGPUAddressMode_MirrorRepeat;
            desc.addressModeV = WGPUAddressMode_MirrorRepeat;
            desc.addressModeW = WGPUAddressMode_MirrorRepeat;
            desc.magFilter = WGPUFilterMode_Linear;
            desc.minFilter = WGPUFilterMode_Linear;
            break;
        case PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_NEAREST_CLAMP:
            desc.addressModeU = WGPUAddressMode_ClampToEdge;
            desc.addressModeV = WGPUAddressMode_ClampToEdge;
            desc.addressModeW = WGPUAddressMode_ClampToEdge;
            desc.magFilter = WGPUFilterMode_Nearest;
            desc.minFilter = WGPUFilterMode_Nearest;
            break;
        case PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_NEAREST_REPEAT:
            desc.addressModeU = WGPUAddressMode_Repeat;
            desc.addressModeV = WGPUAddressMode_Repeat;
            desc.addressModeW = WGPUAddressMode_Repeat;
            desc.magFilter = WGPUFilterMode_Nearest;
            desc.minFilter = WGPUFilterMode_Nearest;
            break;
        default:
            desc.addressModeU = WGPUAddressMode_ClampToEdge;
            desc.addressModeV = WGPUAddressMode_ClampToEdge;
            desc.addressModeW = WGPUAddressMode_ClampToEdge;
            desc.magFilter = WGPUFilterMode_Linear;
            desc.minFilter = WGPUFilterMode_Linear;
            break;
    }

    return wgpuDeviceCreateSampler(device, &desc);
}

WGPUBindGroupLayoutEntry uniform_layout_entry(std::uint32_t binding, std::uint64_t size) noexcept {
    WGPUBindGroupLayoutEntry entry{};
    entry.binding = binding;
    entry.visibility = WGPUShaderStage_Fragment;
    entry.buffer.type = WGPUBufferBindingType_Uniform;
    entry.buffer.minBindingSize = size;
    return entry;
}

WGPUBindGroupLayoutEntry sampler_layout_entry(std::uint32_t binding) noexcept {
    WGPUBindGroupLayoutEntry entry{};
    entry.binding = binding;
    entry.visibility = WGPUShaderStage_Fragment;
    entry.sampler.type = WGPUSamplerBindingType_Filtering;
    return entry;
}

WGPUBindGroupLayoutEntry texture_layout_entry(std::uint32_t binding) noexcept {
    WGPUBindGroupLayoutEntry entry{};
    entry.binding = binding;
    entry.visibility = WGPUShaderStage_Fragment;
    entry.texture.sampleType = WGPUTextureSampleType_Float;
    entry.texture.viewDimension = WGPUTextureViewDimension_2D;
    return entry;
}

WGPUBuffer create_uniform_buffer(WGPUDevice device, std::uint64_t size) {
    WGPUBufferDescriptor desc{};
    desc.label = webgpu::string_view("ProGPU effect graph pass uniforms");
    desc.size = size;
    desc.usage = WGPUBufferUsage_Uniform | WGPUBufferUsage_CopyDst;
    return wgpuDeviceCreateBuffer(device, &desc);
}

WGPURenderPipeline create_pass_pipeline(
    progpu_native_engine& engine,
    std::uint64_t program_hash,
    WGPUPipelineLayout layout,
    WGPUShaderModule shader,
    const char* vertex_entry,
    const char* fragment_entry,
    WGPUTextureFormat format) {
    WGPUColorTargetState color{};
    color.format = format;
    color.writeMask = WGPUColorWriteMask_All;

    WGPUFragmentState fragment{};
    fragment.module = shader;
    fragment.entryPoint = webgpu::string_view(fragment_entry);
    fragment.targetCount = 1U;
    fragment.targets = &color;

    WGPURenderPipelineDescriptor desc{};
    desc.label = webgpu::string_view("ProGPU effect graph pass");
    desc.layout = layout;
    desc.vertex.module = shader;
    desc.vertex.entryPoint = webgpu::string_view(vertex_entry);
    desc.primitive.topology = WGPUPrimitiveTopology_TriangleList;
    desc.primitive.frontFace = WGPUFrontFace_CCW;
    desc.primitive.cullMode = WGPUCullMode_None;
    desc.multisample.count = 1U;
    desc.multisample.mask = 0xFFFFFFFFU;
    desc.fragment = &fragment;

    return engine.pipelines.render(
        engine.device,
        pipeline_family::layer_effect_program,
        desc,
        program_hash);
}

struct compiled_pass_state final {
    WGPUShaderModule shader = nullptr;
    WGPUBindGroupLayout bind_group_layout = nullptr;
    WGPUPipelineLayout pipeline_layout = nullptr;
    WGPURenderPipeline pipeline = nullptr;
    WGPUBuffer uniform_buffer = nullptr;
    std::vector<std::uint8_t> uniform_shadow;
    bool uniform_dirty = false;
    std::uint32_t sampler_mode = PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_CLAMP;
    std::uint32_t input_count = 1U;
    std::array<progpu_native_effect_graph_input_binding, PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASS_INPUTS> inputs{};
    std::uint32_t output_slot = PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL;
    std::uint32_t downsample_shift = 0U;
    WGPUTextureFormat target_format = WGPUTextureFormat_RGBA8Unorm;
    // Preset / custom metadata: viewport or texel size fields refreshed on execute.
    bool auto_update_viewport_vec4 = false;
    bool auto_update_kawase_texel = false;
    bool auto_update_transition_viewport = false;
    std::uint32_t kawase_input_shift = 0U;

    void release() noexcept {
        if (pipeline != nullptr) {
            wgpuRenderPipelineRelease(pipeline);
            pipeline = nullptr;
        }
        if (pipeline_layout != nullptr) {
            wgpuPipelineLayoutRelease(pipeline_layout);
            pipeline_layout = nullptr;
        }
        if (bind_group_layout != nullptr) {
            wgpuBindGroupLayoutRelease(bind_group_layout);
            bind_group_layout = nullptr;
        }
        if (shader != nullptr) {
            wgpuShaderModuleRelease(shader);
            shader = nullptr;
        }
        if (uniform_buffer != nullptr) {
            wgpuBufferRelease(uniform_buffer);
            uniform_buffer = nullptr;
        }
    }
};

struct pooled_slot_state final {
    WGPUTexture texture = nullptr;
    WGPUTextureView view = nullptr;
    std::uint32_t width = 0U;
    std::uint32_t height = 0U;
    WGPUTextureFormat format = WGPUTextureFormat_Undefined;

    void release() noexcept {
        if (view != nullptr) {
            wgpuTextureViewRelease(view);
            view = nullptr;
        }
        if (texture != nullptr) {
            wgpuTextureDestroy(texture);
            wgpuTextureRelease(texture);
            texture = nullptr;
        }
        width = 0U;
        height = 0U;
        format = WGPUTextureFormat_Undefined;
    }

    bool ensure(WGPUDevice device, std::uint32_t target_width, std::uint32_t target_height, WGPUTextureFormat target_format) {
        if (texture != nullptr && view != nullptr &&
            width == target_width && height == target_height && format == target_format) {
            return true;
        }
        release();
        WGPUTextureDescriptor desc{};
        desc.label = webgpu::string_view("ProGPU effect graph intermediate slot");
        desc.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_TextureBinding;
        desc.dimension = WGPUTextureDimension_2D;
        desc.size = {target_width, target_height, 1U};
        desc.format = target_format;
        desc.mipLevelCount = 1U;
        desc.sampleCount = 1U;
        texture = wgpuDeviceCreateTexture(device, &desc);
        if (texture == nullptr) {
            return false;
        }
        view = wgpuTextureCreateView(texture, nullptr);
        if (view == nullptr) {
            release();
            return false;
        }
        width = target_width;
        height = target_height;
        format = target_format;
        return true;
    }
};

// Build Dual-Kawase pyramid pass descriptors (N downsample + N upsample) into `passes`,
// assigning pooled intermediate slots with exact shift reuse and returning the final blur slot.
void append_dual_kawase_pyramid(
    std::vector<progpu_native_effect_graph_pass_desc>& passes,
    std::vector<std::array<float, 8U>>& pass_uniforms,
    std::vector<std::uint32_t>& pass_input_shifts,
    std::uint32_t blur_iterations,
    float blur_radius,
    std::uint32_t target_format,
    std::uint32_t& out_slot_count,
    std::uint32_t& out_final_blur_slot) {
    const std::uint32_t iters = std::clamp(blur_iterations, 1U, max_kawase_iterations);
    const float offset_scale = std::max(blur_radius * 0.14F, 0.5F);
    // Slots:
    //   slot 0 .. (iters - 1): downsample levels shift = 1 .. iters (reused by upsample!)
    //   slot iters: full-resolution shift = 0 output for the downstream material pass
    out_slot_count = iters + 1U;
    out_final_blur_slot = iters;

    const char* kawase_wgsl = reinterpret_cast<const char*>(progpu::native::generated::native_effect_graph_dual_kawase_wgsl);
    const std::size_t kawase_size = progpu::native::generated::native_effect_graph_dual_kawase_wgsl_size;

    // Downsample chain: shift 1..iters -> slots 0..(iters-1)
    for (std::uint32_t level = 1U; level <= iters; ++level) {
        std::array<float, 8U> u{0.0F, 0.0F, 0.0F, offset_scale, 0.0F, 0.0F, 0.0F, 0.0F};
        pass_uniforms.push_back(u);
        pass_input_shifts.push_back(level - 1U);

        progpu_native_effect_graph_pass_desc p{};
        p.struct_size = sizeof(p);
        p.uniform_size = static_cast<std::uint32_t>(sizeof(u));
        p.wgsl = kawase_wgsl;
        p.wgsl_size = kawase_size;
        p.vertex_entry = "vs_main";
        p.fragment_entry = "fs_main";
        p.sampler_mode = PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_CLAMP;
        p.input_count = 1U;
        if (level == 1U) {
            p.inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_BACKDROP, 0U};
        } else {
            p.inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, level - 2U};
        }
        p.output_slot = level - 1U;
        p.downsample_shift = level;
        p.target_format = target_format;
        passes.push_back(p);
    }

    // Upsample chain: shift (iters-1) .. 0 -> reuses slots (iters-2)..0, final writes slot iters (shift 0).
    for (std::uint32_t step = 0U; step < iters; ++step) {
        const std::uint32_t dst_shift = iters - 1U - step;
        const std::uint32_t src_shift = dst_shift + 1U;
        const std::uint32_t src_slot = src_shift - 1U;
        const std::uint32_t dst_slot = dst_shift == 0U ? out_final_blur_slot : (dst_shift - 1U);

        std::array<float, 8U> u{0.0F, 0.0F, 1.0F, offset_scale, 0.0F, 0.0F, 0.0F, 0.0F};
        pass_uniforms.push_back(u);
        pass_input_shifts.push_back(src_shift);

        progpu_native_effect_graph_pass_desc p{};
        p.struct_size = sizeof(p);
        p.uniform_size = static_cast<std::uint32_t>(sizeof(u));
        p.wgsl = kawase_wgsl;
        p.wgsl_size = kawase_size;
        p.vertex_entry = "vs_main";
        p.fragment_entry = "fs_main";
        p.sampler_mode = PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_CLAMP;
        p.input_count = 1U;
        p.inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, src_slot};
        p.output_slot = dst_slot;
        p.downsample_shift = dst_shift;
        p.target_format = target_format;
        passes.push_back(p);
    }
}

std::uint64_t compute_graph_hash(const progpu_native_effect_graph_desc& desc) noexcept {
    if (desc.structural_hash != 0U) {
        return desc.structural_hash;
    }
    std::uint64_t hash = 0xCBF29CE484222325ULL;
    hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(desc.pass_count));
    hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(desc.intermediate_slot_count));
    for (std::uint32_t i = 0U; i < desc.pass_count; ++i) {
        const auto& p = desc.passes[i];
        hash = pipeline_fingerprint::mix(hash, std::string_view(p.wgsl, p.wgsl_size));
        hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(p.uniform_size));
        hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(p.sampler_mode));
        hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(p.input_count));
        hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(p.output_slot));
        hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(p.downsample_shift));
        hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(p.target_format));
        for (std::uint32_t k = 0U; k < p.input_count; ++k) {
            hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(p.inputs[k].source_kind));
            hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(p.inputs[k].slot_index));
        }
    }
    return hash;
}

} // namespace

struct progpu_native_effect_graph final {
    progpu_native_engine* engine = nullptr;
    std::uint64_t structural_hash = 0U;
    std::array<WGPUSampler, sampler_mode_count> samplers{};
    WGPUTexture empty_texture = nullptr;
    WGPUTextureView empty_view = nullptr;
    std::vector<compiled_pass_state> passes;
    std::vector<pooled_slot_state> slots;
    std::uint32_t last_width = 0U;
    std::uint32_t last_height = 0U;

    ~progpu_native_effect_graph() {
        if (engine == nullptr) {
            return;
        }
        const webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
        for (auto& pass : passes) {
            pass.release();
        }
        for (auto& slot : slots) {
            slot.release();
        }
        for (WGPUSampler sampler : samplers) {
            if (sampler != nullptr) {
                wgpuSamplerRelease(sampler);
            }
        }
        if (empty_view != nullptr) {
            wgpuTextureViewRelease(empty_view);
        }
        if (empty_texture != nullptr) {
            wgpuTextureDestroy(empty_texture);
            wgpuTextureRelease(empty_texture);
        }
    }

    bool initialize_common(std::uint32_t intermediate_slot_count) {
        for (std::size_t mode = 0U; mode < sampler_mode_count; ++mode) {
            samplers[mode] = create_sampler_for_mode(engine->device, static_cast<std::uint32_t>(mode));
            if (samplers[mode] == nullptr) {
                return false;
            }
        }

        WGPUTextureDescriptor empty_desc{};
        empty_desc.label = webgpu::string_view("ProGPU effect graph empty fallback texture");
        empty_desc.usage = WGPUTextureUsage_TextureBinding | WGPUTextureUsage_CopyDst;
        empty_desc.dimension = WGPUTextureDimension_2D;
        empty_desc.size = {1U, 1U, 1U};
        empty_desc.format = WGPUTextureFormat_RGBA8Unorm;
        empty_desc.mipLevelCount = 1U;
        empty_desc.sampleCount = 1U;
        empty_texture = wgpuDeviceCreateTexture(engine->device, &empty_desc);
        if (empty_texture == nullptr) {
            return false;
        }
        empty_view = wgpuTextureCreateView(empty_texture, nullptr);
        if (empty_view == nullptr) {
            return false;
        }

        try {
            slots.resize(intermediate_slot_count);
        } catch (const std::bad_alloc&) {
            return false;
        }
        return true;
    }

    WGPUTextureView resolve_input(
        const progpu_native_effect_graph_input_binding& binding,
        const progpu_native_effect_graph_execute_params& params,
        std::uintptr_t planar_luma_view,
        std::uintptr_t planar_chroma_view) const noexcept {
        switch (binding.source_kind) {
            case PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CONTENT:
                return params.content_view != 0U
                    ? reinterpret_cast<WGPUTextureView>(params.content_view)
                    : empty_view;
            case PROGPU_NATIVE_EFFECT_GRAPH_INPUT_BACKDROP:
                return params.backdrop_view != 0U
                    ? reinterpret_cast<WGPUTextureView>(params.backdrop_view)
                    : (params.content_view != 0U
                        ? reinterpret_cast<WGPUTextureView>(params.content_view)
                        : empty_view);
            case PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CHILD_IMAGE:
                if (params.child_views != nullptr &&
                    binding.slot_index < params.child_view_count &&
                    params.child_views[binding.slot_index] != 0U) {
                    return reinterpret_cast<WGPUTextureView>(params.child_views[binding.slot_index]);
                }
                return empty_view;
            case PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT:
                if (binding.slot_index < slots.size() && slots[binding.slot_index].view != nullptr) {
                    return slots[binding.slot_index].view;
                }
                return empty_view;
            case PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_LUMA:
                return planar_luma_view != 0U
                    ? reinterpret_cast<WGPUTextureView>(planar_luma_view)
                    : (params.content_view != 0U
                        ? reinterpret_cast<WGPUTextureView>(params.content_view)
                        : empty_view);
            case PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_CHROMA:
                return planar_chroma_view != 0U
                    ? reinterpret_cast<WGPUTextureView>(planar_chroma_view)
                    : empty_view;
            default:
                return empty_view;
        }
    }
};

extern "C" {

progpu_native_status progpu_native_effect_graph_validate_desc(
    const progpu_native_effect_graph_desc* desc) {
    if (desc == nullptr || desc->struct_size < sizeof(*desc)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (desc->pass_count == 0U ||
        desc->pass_count > PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASSES ||
        desc->intermediate_slot_count > PROGPU_NATIVE_EFFECT_GRAPH_MAX_SLOTS ||
        desc->passes == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    std::array<bool, PROGPU_NATIVE_EFFECT_GRAPH_MAX_SLOTS> slot_written{};
    std::array<std::uint32_t, PROGPU_NATIVE_EFFECT_GRAPH_MAX_SLOTS> slot_shift{};
    std::array<std::uint32_t, PROGPU_NATIVE_EFFECT_GRAPH_MAX_SLOTS> slot_format{};
    bool has_final_pass = false;

    for (std::uint32_t i = 0U; i < desc->pass_count; ++i) {
        const auto& p = desc->passes[i];
        if (p.struct_size < sizeof(p) ||
            p.wgsl == nullptr ||
            p.wgsl_size == 0U ||
            p.uniform_size < 16U ||
            (p.uniform_size % 16U) != 0U ||
            p.uniform_size > PROGPU_NATIVE_EFFECT_GRAPH_MAX_UNIFORM_BYTES ||
            !is_valid_sampler_mode(p.sampler_mode) ||
            !is_valid_format(p.target_format) ||
            p.downsample_shift > PROGPU_NATIVE_EFFECT_GRAPH_MAX_DOWNSAMPLE_SHIFT ||
            p.input_count == 0U ||
            p.input_count > PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASS_INPUTS) {
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        }

        const bool writes_final = (p.output_slot == PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL);
        if (!writes_final && p.output_slot >= desc->intermediate_slot_count) {
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        }

        for (std::uint32_t k = 0U; k < p.input_count; ++k) {
            const auto& inp = p.inputs[k];
            if (inp.source_kind > PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_CHROMA) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            if (inp.source_kind == PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CHILD_IMAGE &&
                inp.slot_index >= PROGPU_NATIVE_EFFECT_GRAPH_MAX_EXTRA_INPUTS) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            if (inp.source_kind == PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT) {
                if (inp.slot_index >= desc->intermediate_slot_count || !slot_written[inp.slot_index]) {
                    return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
                }
                // WebGPU forbids reading and rendering to the same texture slot in a single pass.
                if (!writes_final && inp.slot_index == p.output_slot) {
                    return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
                }
            }
        }

        if (writes_final) {
            has_final_pass = true;
        } else {
            if (slot_written[p.output_slot]) {
                // Pooled intermediate slots must keep invariant (downsample_shift, target_format)
                // across all writers so execute() never reallocates/destroys a live slot mid-encoder.
                if (slot_shift[p.output_slot] != p.downsample_shift ||
                    slot_format[p.output_slot] != p.target_format) {
                    return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
                }
            } else {
                slot_written[p.output_slot] = true;
                slot_shift[p.output_slot] = p.downsample_shift;
                slot_format[p.output_slot] = p.target_format;
            }
        }
    }

    if (!has_final_pass ||
        desc->passes[desc->pass_count - 1U].output_slot != PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    return PROGPU_NATIVE_STATUS_SUCCESS;
}

std::uint32_t progpu_native_effect_graph_compute_kawase_slot_count(
    std::uint32_t blur_iterations,
    std::uint32_t has_post_material_pass) {
    const std::uint32_t iters = std::clamp(blur_iterations, 1U, max_kawase_iterations);
    return has_post_material_pass != 0U ? (iters + 1U) : iters;
}

progpu_native_status progpu_native_effect_graph_pack_acrylic_uniforms(
    const progpu_native_effect_graph_acrylic_desc* desc,
    std::uint32_t viewport_width,
    std::uint32_t viewport_height,
    float out_uniforms[36]) {
    if (desc == nullptr || desc->struct_size < sizeof(*desc) || out_uniforms == nullptr ||
        !is_valid_format(desc->target_format) ||
        desc->blur_iterations == 0U || desc->blur_iterations > max_kawase_iterations ||
        !is_finite_array(desc->tint_color) ||
        !is_finite_array(desc->luminosity_color) ||
        !is_finite_array(desc->fallback_color) ||
        !is_finite_array(desc->noise_color) ||
        !is_finite_array(desc->corner_radii) ||
        !is_finite_scalar(desc->blur_radius) || desc->blur_radius < 0.0F ||
        !is_finite_scalar(desc->tint_opacity) ||
        !is_finite_scalar(desc->luminosity_opacity) ||
        !is_finite_scalar(desc->material_opacity) ||
        !is_finite_scalar(desc->noise_opacity) ||
        !is_finite_scalar(desc->saturation) ||
        !is_finite_scalar(desc->noise_origin_x) ||
        !is_finite_scalar(desc->noise_origin_y)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    const float w = static_cast<float>(viewport_width);
    const float h = static_cast<float>(viewport_height);
    // vec4[0]: viewport
    out_uniforms[0] = w;
    out_uniforms[1] = h;
    out_uniforms[2] = w > 0.0F ? (1.0F / w) : 0.0F;
    out_uniforms[3] = h > 0.0F ? (1.0F / h) : 0.0F;
    // vec4[1..4]: tint, luminosity, fallback, noise
    std::memcpy(out_uniforms + 4, desc->tint_color, 4U * sizeof(float));
    std::memcpy(out_uniforms + 8, desc->luminosity_color, 4U * sizeof(float));
    std::memcpy(out_uniforms + 12, desc->fallback_color, 4U * sizeof(float));
    std::memcpy(out_uniforms + 16, desc->noise_color, 4U * sizeof(float));
    // vec4[5]: opacities
    out_uniforms[20] = desc->tint_opacity;
    out_uniforms[21] = desc->luminosity_opacity;
    out_uniforms[22] = desc->material_opacity;
    out_uniforms[23] = desc->noise_opacity;
    // vec4[6]: options (saturation, use_fallback, kind=0 Acrylic, source_premultiplied=1)
    out_uniforms[24] = desc->saturation;
    out_uniforms[25] = desc->use_fallback != 0U ? 1.0F : 0.0F;
    out_uniforms[26] = 0.0F;
    out_uniforms[27] = 1.0F;
    // vec4[7]: corner_radii
    std::memcpy(out_uniforms + 28, desc->corner_radii, 4U * sizeof(float));
    // vec4[8]: noise_origin
    out_uniforms[32] = desc->noise_origin_x;
    out_uniforms[33] = desc->noise_origin_y;
    out_uniforms[34] = 0.0F;
    out_uniforms[35] = 0.0F;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_effect_graph_pack_mica_uniforms(
    const progpu_native_effect_graph_mica_desc* desc,
    std::uint32_t viewport_width,
    std::uint32_t viewport_height,
    float out_uniforms[36]) {
    if (desc == nullptr || desc->struct_size < sizeof(*desc) || out_uniforms == nullptr ||
        !is_valid_format(desc->target_format) ||
        desc->blur_iterations == 0U || desc->blur_iterations > max_kawase_iterations ||
        !is_finite_array(desc->tint_color) ||
        !is_finite_array(desc->luminosity_color) ||
        !is_finite_array(desc->fallback_color) ||
        !is_finite_scalar(desc->blur_radius) || desc->blur_radius < 0.0F ||
        !is_finite_scalar(desc->tint_opacity) ||
        !is_finite_scalar(desc->luminosity_opacity) ||
        !is_finite_scalar(desc->saturation)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    const float w = static_cast<float>(viewport_width);
    const float h = static_cast<float>(viewport_height);
    out_uniforms[0] = w;
    out_uniforms[1] = h;
    out_uniforms[2] = w > 0.0F ? (1.0F / w) : 0.0F;
    out_uniforms[3] = h > 0.0F ? (1.0F / h) : 0.0F;
    std::memcpy(out_uniforms + 4, desc->tint_color, 4U * sizeof(float));
    std::memcpy(out_uniforms + 8, desc->luminosity_color, 4U * sizeof(float));
    std::memcpy(out_uniforms + 12, desc->fallback_color, 4U * sizeof(float));
    out_uniforms[16] = 1.0F;
    out_uniforms[17] = 1.0F;
    out_uniforms[18] = 1.0F;
    out_uniforms[19] = 1.0F;
    out_uniforms[20] = desc->tint_opacity;
    out_uniforms[21] = desc->luminosity_opacity;
    out_uniforms[22] = 1.0F;
    out_uniforms[23] = 0.0F;
    out_uniforms[24] = desc->saturation;
    out_uniforms[25] = desc->use_fallback != 0U ? 1.0F : 0.0F;
    out_uniforms[26] = desc->is_alt != 0U ? 2.0F : 1.0F;
    out_uniforms[27] = 1.0F;
    std::memset(out_uniforms + 28, 0, 8U * sizeof(float));
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_effect_graph_pack_liquid_glass_uniforms(
    const progpu_native_effect_graph_liquid_glass_desc* desc,
    std::uint32_t viewport_width,
    std::uint32_t viewport_height,
    float out_uniforms[44]) {
    if (desc == nullptr || desc->struct_size < sizeof(*desc) || out_uniforms == nullptr ||
        !is_valid_format(desc->target_format) ||
        desc->blur_iterations == 0U || desc->blur_iterations > max_kawase_iterations ||
        desc->shape_kind > PROGPU_NATIVE_EFFECT_GRAPH_GLASS_MERGED_SDF ||
        desc->secondary_rect_count > 3U ||
        !is_finite_array(desc->tint_color) ||
        !is_finite_array(desc->fallback_color) ||
        !is_finite_array(desc->corner_radii) ||
        !is_finite_array(desc->secondary_rects[0]) ||
        !is_finite_array(desc->secondary_rects[1]) ||
        !is_finite_array(desc->secondary_rects[2]) ||
        !is_finite_scalar(desc->blur_radius) || desc->blur_radius < 0.0F ||
        !is_finite_scalar(desc->refraction_strength) ||
        !is_finite_scalar(desc->chromatic_dispersion) ||
        !is_finite_scalar(desc->fresnel_intensity) ||
        !is_finite_scalar(desc->specular_intensity) ||
        !is_finite_scalar(desc->specular_angle_rad) ||
        !is_finite_scalar(desc->vibrancy) ||
        !is_finite_scalar(desc->merge_smoothness) ||
        !is_finite_scalar(desc->secondary_corner_radius) ||
        !is_finite_scalar(desc->opacity) ||
        !is_finite_scalar(desc->rim_thickness) ||
        !is_finite_scalar(desc->ior)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    const float w = static_cast<float>(viewport_width);
    const float h = static_cast<float>(viewport_height);
    // vec4[0]: viewport
    out_uniforms[0] = w;
    out_uniforms[1] = h;
    out_uniforms[2] = w > 0.0F ? (1.0F / w) : 0.0F;
    out_uniforms[3] = h > 0.0F ? (1.0F / h) : 0.0F;
    // vec4[1..3]: tint, fallback, corner_radii
    std::memcpy(out_uniforms + 4, desc->tint_color, 4U * sizeof(float));
    std::memcpy(out_uniforms + 8, desc->fallback_color, 4U * sizeof(float));
    std::memcpy(out_uniforms + 12, desc->corner_radii, 4U * sizeof(float));
    // vec4[4]: optics
    out_uniforms[16] = desc->refraction_strength;
    out_uniforms[17] = desc->chromatic_dispersion;
    out_uniforms[18] = desc->fresnel_intensity;
    out_uniforms[19] = desc->specular_intensity;
    // vec4[5]: surface
    out_uniforms[20] = desc->specular_angle_rad;
    out_uniforms[21] = desc->vibrancy;
    out_uniforms[22] = desc->merge_smoothness;
    out_uniforms[23] = static_cast<float>(desc->shape_kind);
    // vec4[6]: accessibility
    out_uniforms[24] = desc->reduce_transparency != 0U ? 1.0F : 0.0F;
    out_uniforms[25] = desc->increase_contrast != 0U ? 1.0F : 0.0F;
    out_uniforms[26] = desc->dark_mode != 0U ? 1.0F : 0.0F;
    out_uniforms[27] = static_cast<float>(desc->secondary_rect_count);
    // vec4[7..9]: secondary0..2
    std::memcpy(out_uniforms + 28, desc->secondary_rects[0], 4U * sizeof(float));
    std::memcpy(out_uniforms + 32, desc->secondary_rects[1], 4U * sizeof(float));
    std::memcpy(out_uniforms + 36, desc->secondary_rects[2], 4U * sizeof(float));
    // vec4[10]: extra
    out_uniforms[40] = desc->secondary_corner_radius;
    out_uniforms[41] = desc->opacity < 0.0F ? 1.0F : std::clamp(desc->opacity, 0.0F, 1.0F);
    out_uniforms[42] = desc->rim_thickness;
    out_uniforms[43] = desc->ior;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_effect_graph_pack_transition_uniforms(
    const progpu_native_effect_graph_transition_desc* desc,
    std::uint32_t viewport_width,
    std::uint32_t viewport_height,
    float out_uniforms[8]) {
    if (desc == nullptr || desc->struct_size < sizeof(*desc) || out_uniforms == nullptr ||
        !is_valid_format(desc->target_format) ||
        desc->kind > PROGPU_NATIVE_EFFECT_GRAPH_TRANSITION_BLUR_CROSSFADE ||
        !is_finite_scalar(desc->progress) ||
        !is_finite_scalar(desc->smoothness) ||
        !is_finite_scalar(desc->angle_rad) ||
        !is_finite_scalar(desc->blur_strength)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    out_uniforms[0] = static_cast<float>(desc->kind);
    out_uniforms[1] = desc->progress;
    out_uniforms[2] = desc->smoothness;
    out_uniforms[3] = desc->angle_rad;
    out_uniforms[4] = desc->blur_strength;
    out_uniforms[5] = desc->stochastic_dissolve != 0U ? 1.0F : 0.0F;
    out_uniforms[6] = static_cast<float>(viewport_width);
    out_uniforms[7] = static_cast<float>(viewport_height);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_effect_graph_create(
    progpu_native_engine* engine,
    const progpu_native_effect_graph_desc* desc,
    progpu_native_effect_graph** out_graph) {
    if (engine == nullptr || out_graph == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_graph = nullptr;
    if (!engine->is_owner_thread()) {
        return engine->fail(PROGPU_NATIVE_STATUS_WRONG_THREAD, "Effect graphs are owner-thread affine.");
    }
    if (engine->device_lost) {
        return engine->fail(PROGPU_NATIVE_STATUS_DEVICE_LOST, "The engine device for the effect graph was lost.");
    }
    const auto validation = progpu_native_effect_graph_validate_desc(desc);
    if (validation != PROGPU_NATIVE_STATUS_SUCCESS) {
        return engine->fail(validation, "Invalid effect graph descriptor.");
    }

    const webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
    auto* graph = new (std::nothrow) progpu_native_effect_graph();
    if (graph == nullptr) {
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "Effect graph could not be allocated.");
    }
    graph->engine = engine;
    graph->structural_hash = compute_graph_hash(*desc);

    if (!graph->initialize_common(desc->intermediate_slot_count)) {
        delete graph;
        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Effect graph common GPU resources could not be created.");
    }

    try {
        graph->passes.reserve(desc->pass_count);
    } catch (const std::bad_alloc&) {
        delete graph;
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "Effect graph pass table could not be allocated.");
    }

    for (std::uint32_t i = 0U; i < desc->pass_count; ++i) {
        const auto& pdesc = desc->passes[i];
        compiled_pass_state pass{};
        pass.sampler_mode = pdesc.sampler_mode;
        pass.input_count = pdesc.input_count;
        for (std::uint32_t k = 0U; k < pdesc.input_count; ++k) {
            pass.inputs[k] = pdesc.inputs[k];
        }
        pass.output_slot = pdesc.output_slot;
        pass.downsample_shift = pdesc.downsample_shift;
        pass.target_format = to_wgpu_format(pdesc.target_format);

        try {
            pass.uniform_shadow.assign(pdesc.uniform_size, 0U);
        } catch (const std::bad_alloc&) {
            delete graph;
            return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "Effect graph uniform shadow could not be allocated.");
        }
        if (pdesc.initial_uniforms != nullptr) {
            std::memcpy(pass.uniform_shadow.data(), pdesc.initial_uniforms, pdesc.uniform_size);
        }
        pass.uniform_dirty = true;

        webgpu::wgsl_source wgsl_src(reinterpret_cast<const std::uint8_t*>(pdesc.wgsl), pdesc.wgsl_size);
        WGPUShaderModuleDescriptor shader_desc{};
        shader_desc.nextInChain = wgsl_src.chain();
        shader_desc.label = webgpu::string_view("ProGPU effect graph pass shader");
        pass.shader = wgpuDeviceCreateShaderModule(engine->device, &shader_desc);
        if (pass.shader == nullptr) {
            pass.release();
            delete graph;
            return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Effect graph pass WGSL shader module failed to compile.");
        }

        std::array<WGPUBindGroupLayoutEntry, 2U + PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASS_INPUTS> layout_entries{};
        layout_entries[0] = uniform_layout_entry(0U, pdesc.uniform_size);
        layout_entries[1] = sampler_layout_entry(1U);
        for (std::uint32_t k = 0U; k < pdesc.input_count; ++k) {
            layout_entries[2U + k] = texture_layout_entry(2U + k);
        }

        WGPUBindGroupLayoutDescriptor bgl_desc{};
        bgl_desc.label = webgpu::string_view("ProGPU effect graph pass bind group layout");
        bgl_desc.entryCount = 2U + pdesc.input_count;
        bgl_desc.entries = layout_entries.data();
        pass.bind_group_layout = wgpuDeviceCreateBindGroupLayout(engine->device, &bgl_desc);
        if (pass.bind_group_layout == nullptr) {
            pass.release();
            delete graph;
            return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Effect graph bind group layout creation failed.");
        }

        WGPUPipelineLayoutDescriptor pl_desc{};
        pl_desc.label = webgpu::string_view("ProGPU effect graph pass pipeline layout");
        pl_desc.bindGroupLayoutCount = 1U;
        pl_desc.bindGroupLayouts = &pass.bind_group_layout;
        pass.pipeline_layout = wgpuDeviceCreatePipelineLayout(engine->device, &pl_desc);
        if (pass.pipeline_layout == nullptr) {
            pass.release();
            delete graph;
            return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Effect graph pipeline layout creation failed.");
        }

        const char* vs_entry = (pdesc.vertex_entry != nullptr && pdesc.vertex_entry[0] != '\0')
            ? pdesc.vertex_entry
            : "vs_main";
        const char* fs_entry = (pdesc.fragment_entry != nullptr && pdesc.fragment_entry[0] != '\0')
            ? pdesc.fragment_entry
            : "fs_main";

        std::uint64_t pass_hash = pipeline_fingerprint::mix(graph->structural_hash, static_cast<std::uint64_t>(i));
        pass_hash = pipeline_fingerprint::mix(pass_hash, std::string_view(pdesc.wgsl, pdesc.wgsl_size));
        pass_hash = pipeline_fingerprint::mix(pass_hash, static_cast<std::uint64_t>(pass.target_format));

        pass.pipeline = create_pass_pipeline(
            *engine,
            pass_hash,
            pass.pipeline_layout,
            pass.shader,
            vs_entry,
            fs_entry,
            pass.target_format);
        pass.uniform_buffer = create_uniform_buffer(engine->device, pdesc.uniform_size);

        if (pass.pipeline == nullptr || pass.uniform_buffer == nullptr) {
            pass.release();
            delete graph;
            return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Effect graph render pipeline or uniform buffer creation failed.");
        }

        wgpuQueueWriteBuffer(engine->queue, pass.uniform_buffer, 0U, pass.uniform_shadow.data(), pass.uniform_shadow.size());
        pass.uniform_dirty = false;
        graph->passes.push_back(std::move(pass));
    }

    *out_graph = graph;
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

void progpu_native_effect_graph_destroy(progpu_native_effect_graph* graph) {
    delete graph;
}

progpu_native_status progpu_native_effect_graph_update_pass_uniforms(
    progpu_native_effect_graph* graph,
    std::uint32_t pass_index,
    const void* uniform_data,
    std::size_t uniform_size) {
    if (graph == nullptr || uniform_data == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    progpu_native_engine& engine = *graph->engine;
    if (!engine.is_owner_thread()) {
        return engine.fail(PROGPU_NATIVE_STATUS_WRONG_THREAD, "Effect graphs are owner-thread affine.");
    }
    if (engine.device_lost) {
        return engine.fail(PROGPU_NATIVE_STATUS_DEVICE_LOST, "The engine device for the effect graph was lost.");
    }
    if (pass_index >= graph->passes.size()) {
        return engine.fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT, "Effect graph pass index out of range.");
    }
    auto& pass = graph->passes[pass_index];
    if (uniform_size != pass.uniform_shadow.size()) {
        return engine.fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT, "Uniform update size does not match pass uniform block size.");
    }

    std::memcpy(pass.uniform_shadow.data(), uniform_data, uniform_size);
    const webgpu::dispatch_scope dispatch_scope(&engine.webgpu_dispatch);
    wgpuQueueWriteBuffer(engine.queue, pass.uniform_buffer, 0U, pass.uniform_shadow.data(), uniform_size);
    pass.uniform_dirty = false;
    engine.last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_effect_graph_execute(
    progpu_native_effect_graph* graph,
    const progpu_native_effect_graph_execute_params* params) {
    constexpr std::uint32_t execute_params_v1_size =
        static_cast<std::uint32_t>(offsetof(progpu_native_effect_graph_execute_params, planar_luma_view));
    if (graph == nullptr || params == nullptr || params->struct_size < execute_params_v1_size) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    progpu_native_engine& engine = *graph->engine;
    if (!engine.is_owner_thread()) {
        return engine.fail(PROGPU_NATIVE_STATUS_WRONG_THREAD, "Effect graphs are owner-thread affine.");
    }
    if (engine.device_lost) {
        return engine.fail(PROGPU_NATIVE_STATUS_DEVICE_LOST, "The engine device for the effect graph was lost.");
    }
    if (params->width == 0U || params->height == 0U || params->output_view == 0U ||
        params->child_view_count > PROGPU_NATIVE_EFFECT_GRAPH_MAX_EXTRA_INPUTS ||
        (params->child_view_count > 0U && params->child_views == nullptr)) {
        return engine.fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT, "Effect graph execution requires positive dimensions and an output view.");
    }

    const bool has_planar_views = (params->struct_size >= sizeof(*params));
    const std::uintptr_t planar_luma_view = has_planar_views ? params->planar_luma_view : 0U;
    const std::uintptr_t planar_chroma_view = has_planar_views ? params->planar_chroma_view : 0U;

    const webgpu::dispatch_scope dispatch_scope(&engine.webgpu_dispatch);

    // 1. Ensure pooled intermediate textures and stamp physical viewport/texel uniforms on every execute.
    for (auto& pass : graph->passes) {
        const std::uint32_t dst_w = shifted_extent(params->width, pass.downsample_shift);
        const std::uint32_t dst_h = shifted_extent(params->height, pass.downsample_shift);
        const float dst_w_f = static_cast<float>(dst_w);
        const float dst_h_f = static_cast<float>(dst_h);

        if (pass.output_slot != PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL) {
            if (!graph->slots[pass.output_slot].ensure(engine.device, dst_w, dst_h, pass.target_format)) {
                return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Effect graph pooled intermediate texture allocation failed.");
            }
        }

        if (pass.auto_update_kawase_texel && pass.uniform_shadow.size() >= 32U) {
            const std::uint32_t src_w = shifted_extent(params->width, pass.kawase_input_shift);
            const std::uint32_t src_h = shifted_extent(params->height, pass.kawase_input_shift);
            const float inv_src_w = 1.0F / static_cast<float>(src_w);
            const float inv_src_h = 1.0F / static_cast<float>(src_h);
            float* u = reinterpret_cast<float*>(pass.uniform_shadow.data());
            if (u[0] != inv_src_w || u[1] != inv_src_h || u[4] != dst_w_f || u[5] != dst_h_f) {
                u[0] = inv_src_w;
                u[1] = inv_src_h;
                u[4] = dst_w_f;
                u[5] = dst_h_f;
                pass.uniform_dirty = true;
            }
        } else if (pass.auto_update_transition_viewport && pass.uniform_shadow.size() >= 32U) {
            float* u = reinterpret_cast<float*>(pass.uniform_shadow.data());
            if (u[6] != dst_w_f || u[7] != dst_h_f) {
                u[6] = dst_w_f;
                u[7] = dst_h_f;
                pass.uniform_dirty = true;
            }
        } else if (pass.uniform_shadow.size() >= 16U) {
            float* u = reinterpret_cast<float*>(pass.uniform_shadow.data());
            const bool viewport_unset = (u[0] == 0.0F && u[1] == 0.0F);
            if (viewport_unset) {
                pass.auto_update_viewport_vec4 = true;
            }
            if (pass.auto_update_viewport_vec4 || viewport_unset) {
                const float inv_w = 1.0F / dst_w_f;
                const float inv_h = 1.0F / dst_h_f;
                if (u[0] != dst_w_f || u[1] != dst_h_f || u[2] != inv_w || u[3] != inv_h) {
                    u[0] = dst_w_f;
                    u[1] = dst_h_f;
                    u[2] = inv_w;
                    u[3] = inv_h;
                    pass.uniform_dirty = true;
                }
            }
        }

        if (pass.uniform_dirty) {
            wgpuQueueWriteBuffer(engine.queue, pass.uniform_buffer, 0U, pass.uniform_shadow.data(), pass.uniform_shadow.size());
            pass.uniform_dirty = false;
        }
    }

    graph->last_width = params->width;
    graph->last_height = params->height;

    // 2. Encode ALL passes into a SINGLE WGPUCommandEncoder and submit ONCE!
    WGPUCommandEncoderDescriptor encoder_desc{};
    encoder_desc.label = webgpu::string_view("ProGPU unified effect graph encoder");
    WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(engine.device, &encoder_desc);
    if (encoder == nullptr) {
        return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Effect graph command encoder creation failed.");
    }

    for (std::size_t i = 0U; i < graph->passes.size(); ++i) {
        const auto& pass = graph->passes[i];
        std::array<WGPUBindGroupEntry, 2U + PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASS_INPUTS> entries{};
        entries[0].binding = 0U;
        entries[0].buffer = pass.uniform_buffer;
        entries[0].size = pass.uniform_shadow.size();

        entries[1].binding = 1U;
        entries[1].sampler = graph->samplers[pass.sampler_mode];

        for (std::uint32_t k = 0U; k < pass.input_count; ++k) {
            entries[2U + k].binding = 2U + k;
            entries[2U + k].textureView = graph->resolve_input(
                pass.inputs[k],
                *params,
                planar_luma_view,
                planar_chroma_view);
        }

        WGPUBindGroupDescriptor bg_desc{};
        bg_desc.label = webgpu::string_view("ProGPU effect graph pass bind group");
        bg_desc.layout = pass.bind_group_layout;
        bg_desc.entryCount = 2U + pass.input_count;
        bg_desc.entries = entries.data();
        WGPUBindGroup bind_group = wgpuDeviceCreateBindGroup(engine.device, &bg_desc);
        if (bind_group == nullptr) {
            wgpuCommandEncoderRelease(encoder);
            return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Effect graph pass bind group creation failed.");
        }

        WGPUTextureView target_view = (pass.output_slot == PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL)
            ? reinterpret_cast<WGPUTextureView>(params->output_view)
            : graph->slots[pass.output_slot].view;

        WGPURenderPassColorAttachment color_attachment{};
        webgpu::initialize_color_attachment(color_attachment);
        color_attachment.view = target_view;
        color_attachment.loadOp = WGPULoadOp_Clear;
        color_attachment.storeOp = WGPUStoreOp_Store;
        color_attachment.clearValue = WGPUColor{0.0, 0.0, 0.0, 0.0};

        WGPURenderPassDescriptor rp_desc{};
        rp_desc.label = webgpu::string_view("ProGPU effect graph render pass");
        rp_desc.colorAttachmentCount = 1U;
        rp_desc.colorAttachments = &color_attachment;

        WGPURenderPassEncoder rpe = wgpuCommandEncoderBeginRenderPass(encoder, &rp_desc);
        if (rpe == nullptr) {
            wgpuBindGroupRelease(bind_group);
            wgpuCommandEncoderRelease(encoder);
            return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Effect graph render pass encoding failed.");
        }

        wgpuRenderPassEncoderSetPipeline(rpe, pass.pipeline);
        wgpuRenderPassEncoderSetBindGroup(rpe, 0U, bind_group, 0U, nullptr);
        wgpuRenderPassEncoderDraw(rpe, 3U, 1U, 0U, 0U);
        wgpuRenderPassEncoderEnd(rpe);
        wgpuRenderPassEncoderRelease(rpe);
        wgpuBindGroupRelease(bind_group);
    }

    WGPUCommandBuffer commands = wgpuCommandEncoderFinish(encoder, nullptr);
    wgpuCommandEncoderRelease(encoder);
    if (commands == nullptr) {
        return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "Effect graph command buffer finish failed.");
    }

    engine.submit(commands);
    wgpuCommandBufferRelease(commands);
    engine.last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

std::uint32_t progpu_native_effect_graph_get_pass_count(const progpu_native_effect_graph* graph) {
    return graph != nullptr ? static_cast<std::uint32_t>(graph->passes.size()) : 0U;
}

std::uint64_t progpu_native_effect_graph_get_structural_hash(const progpu_native_effect_graph* graph) {
    return graph != nullptr ? graph->structural_hash : 0U;
}

progpu_native_status progpu_native_effect_graph_create_acrylic(
    progpu_native_engine* engine,
    const progpu_native_effect_graph_acrylic_desc* desc,
    progpu_native_effect_graph** out_graph) {
    if (engine == nullptr || out_graph == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_graph = nullptr;
    float material_uniforms[36]{};
    const auto pack_status = progpu_native_effect_graph_pack_acrylic_uniforms(desc, 0U, 0U, material_uniforms);
    if (pack_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return engine->fail(pack_status, "Invalid Acrylic preset descriptor.");
    }

    std::vector<progpu_native_effect_graph_pass_desc> passes;
    std::vector<std::array<float, 8U>> kawase_uniforms;
    std::vector<std::uint32_t> kawase_input_shifts;
    std::uint32_t slot_count = 0U;
    std::uint32_t blur_slot = 0U;
    append_dual_kawase_pyramid(
        passes,
        kawase_uniforms,
        kawase_input_shifts,
        desc->blur_iterations,
        desc->blur_radius,
        desc->target_format,
        slot_count,
        blur_slot);

    const std::size_t kawase_count = passes.size();
    for (std::size_t i = 0U; i < kawase_count; ++i) {
        passes[i].initial_uniforms = kawase_uniforms[i].data();
    }

    progpu_native_effect_graph_pass_desc material_pass{};
    material_pass.struct_size = sizeof(material_pass);
    material_pass.uniform_size = sizeof(material_uniforms);
    material_pass.wgsl = reinterpret_cast<const char*>(progpu::native::generated::native_effect_graph_acrylic_mica_wgsl);
    material_pass.wgsl_size = progpu::native::generated::native_effect_graph_acrylic_mica_wgsl_size;
    material_pass.vertex_entry = "vs_main";
    material_pass.fragment_entry = "fs_main";
    material_pass.initial_uniforms = material_uniforms;
    material_pass.sampler_mode = PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_CLAMP;
    material_pass.input_count = 1U;
    material_pass.inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, blur_slot};
    material_pass.output_slot = PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL;
    material_pass.downsample_shift = 0U;
    material_pass.target_format = desc->target_format;
    passes.push_back(material_pass);

    progpu_native_effect_graph_desc graph_desc{};
    graph_desc.struct_size = sizeof(graph_desc);
    graph_desc.pass_count = static_cast<std::uint32_t>(passes.size());
    graph_desc.intermediate_slot_count = slot_count;
    graph_desc.passes = passes.data();

    const auto status = progpu_native_effect_graph_create(engine, &graph_desc, out_graph);
    if (status == PROGPU_NATIVE_STATUS_SUCCESS && *out_graph != nullptr) {
        for (std::size_t i = 0U; i < kawase_count; ++i) {
            (*out_graph)->passes[i].auto_update_kawase_texel = true;
            (*out_graph)->passes[i].kawase_input_shift = kawase_input_shifts[i];
        }
        (*out_graph)->passes[kawase_count].auto_update_viewport_vec4 = true;
    }
    return status;
}

progpu_native_status progpu_native_effect_graph_create_mica(
    progpu_native_engine* engine,
    const progpu_native_effect_graph_mica_desc* desc,
    progpu_native_effect_graph** out_graph) {
    if (engine == nullptr || out_graph == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_graph = nullptr;
    float material_uniforms[36]{};
    const auto pack_status = progpu_native_effect_graph_pack_mica_uniforms(desc, 0U, 0U, material_uniforms);
    if (pack_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return engine->fail(pack_status, "Invalid Mica preset descriptor.");
    }

    std::vector<progpu_native_effect_graph_pass_desc> passes;
    std::vector<std::array<float, 8U>> kawase_uniforms;
    std::vector<std::uint32_t> kawase_input_shifts;
    std::uint32_t slot_count = 0U;
    std::uint32_t blur_slot = 0U;
    append_dual_kawase_pyramid(
        passes,
        kawase_uniforms,
        kawase_input_shifts,
        desc->blur_iterations,
        desc->blur_radius,
        desc->target_format,
        slot_count,
        blur_slot);

    const std::size_t kawase_count = passes.size();
    for (std::size_t i = 0U; i < kawase_count; ++i) {
        passes[i].initial_uniforms = kawase_uniforms[i].data();
    }

    progpu_native_effect_graph_pass_desc material_pass{};
    material_pass.struct_size = sizeof(material_pass);
    material_pass.uniform_size = sizeof(material_uniforms);
    material_pass.wgsl = reinterpret_cast<const char*>(progpu::native::generated::native_effect_graph_acrylic_mica_wgsl);
    material_pass.wgsl_size = progpu::native::generated::native_effect_graph_acrylic_mica_wgsl_size;
    material_pass.vertex_entry = "vs_main";
    material_pass.fragment_entry = "fs_main";
    material_pass.initial_uniforms = material_uniforms;
    material_pass.sampler_mode = PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_CLAMP;
    material_pass.input_count = 1U;
    material_pass.inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, blur_slot};
    material_pass.output_slot = PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL;
    material_pass.downsample_shift = 0U;
    material_pass.target_format = desc->target_format;
    passes.push_back(material_pass);

    progpu_native_effect_graph_desc graph_desc{};
    graph_desc.struct_size = sizeof(graph_desc);
    graph_desc.pass_count = static_cast<std::uint32_t>(passes.size());
    graph_desc.intermediate_slot_count = slot_count;
    graph_desc.passes = passes.data();

    const auto status = progpu_native_effect_graph_create(engine, &graph_desc, out_graph);
    if (status == PROGPU_NATIVE_STATUS_SUCCESS && *out_graph != nullptr) {
        for (std::size_t i = 0U; i < kawase_count; ++i) {
            (*out_graph)->passes[i].auto_update_kawase_texel = true;
            (*out_graph)->passes[i].kawase_input_shift = kawase_input_shifts[i];
        }
        (*out_graph)->passes[kawase_count].auto_update_viewport_vec4 = true;
    }
    return status;
}

progpu_native_status progpu_native_effect_graph_create_liquid_glass(
    progpu_native_engine* engine,
    const progpu_native_effect_graph_liquid_glass_desc* desc,
    progpu_native_effect_graph** out_graph) {
    if (engine == nullptr || out_graph == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_graph = nullptr;
    float glass_uniforms[44]{};
    const auto pack_status = progpu_native_effect_graph_pack_liquid_glass_uniforms(desc, 0U, 0U, glass_uniforms);
    if (pack_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return engine->fail(pack_status, "Invalid Liquid Glass preset descriptor.");
    }

    std::vector<progpu_native_effect_graph_pass_desc> passes;
    std::vector<std::array<float, 8U>> kawase_uniforms;
    std::vector<std::uint32_t> kawase_input_shifts;
    std::uint32_t slot_count = 0U;
    std::uint32_t blur_slot = 0U;
    append_dual_kawase_pyramid(
        passes,
        kawase_uniforms,
        kawase_input_shifts,
        desc->blur_iterations,
        desc->blur_radius,
        desc->target_format,
        slot_count,
        blur_slot);

    const std::size_t kawase_count = passes.size();
    for (std::size_t i = 0U; i < kawase_count; ++i) {
        passes[i].initial_uniforms = kawase_uniforms[i].data();
    }

    progpu_native_effect_graph_pass_desc glass_pass{};
    glass_pass.struct_size = sizeof(glass_pass);
    glass_pass.uniform_size = sizeof(glass_uniforms);
    glass_pass.wgsl = reinterpret_cast<const char*>(progpu::native::generated::native_effect_graph_liquid_glass_wgsl);
    glass_pass.wgsl_size = progpu::native::generated::native_effect_graph_liquid_glass_wgsl_size;
    glass_pass.vertex_entry = "vs_main";
    glass_pass.fragment_entry = "fs_main";
    glass_pass.initial_uniforms = glass_uniforms;
    glass_pass.sampler_mode = PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_CLAMP;
    glass_pass.input_count = 1U;
    glass_pass.inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, blur_slot};
    glass_pass.output_slot = PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL;
    glass_pass.downsample_shift = 0U;
    glass_pass.target_format = desc->target_format;
    passes.push_back(glass_pass);

    progpu_native_effect_graph_desc graph_desc{};
    graph_desc.struct_size = sizeof(graph_desc);
    graph_desc.pass_count = static_cast<std::uint32_t>(passes.size());
    graph_desc.intermediate_slot_count = slot_count;
    graph_desc.passes = passes.data();

    const auto status = progpu_native_effect_graph_create(engine, &graph_desc, out_graph);
    if (status == PROGPU_NATIVE_STATUS_SUCCESS && *out_graph != nullptr) {
        for (std::size_t i = 0U; i < kawase_count; ++i) {
            (*out_graph)->passes[i].auto_update_kawase_texel = true;
            (*out_graph)->passes[i].kawase_input_shift = kawase_input_shifts[i];
        }
        (*out_graph)->passes[kawase_count].auto_update_viewport_vec4 = true;
    }
    return status;
}

progpu_native_status progpu_native_effect_graph_create_transition(
    progpu_native_engine* engine,
    const progpu_native_effect_graph_transition_desc* desc,
    progpu_native_effect_graph** out_graph) {
    if (engine == nullptr || out_graph == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_graph = nullptr;
    float tr_uniforms[8]{};
    const auto pack_status = progpu_native_effect_graph_pack_transition_uniforms(desc, 0U, 0U, tr_uniforms);
    if (pack_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return engine->fail(pack_status, "Invalid Transition preset descriptor.");
    }

    progpu_native_effect_graph_pass_desc tr_pass{};
    tr_pass.struct_size = sizeof(tr_pass);
    tr_pass.uniform_size = sizeof(tr_uniforms);
    tr_pass.wgsl = reinterpret_cast<const char*>(progpu::native::generated::native_effect_graph_transition_wgsl);
    tr_pass.wgsl_size = progpu::native::generated::native_effect_graph_transition_wgsl_size;
    tr_pass.vertex_entry = "vs_main";
    tr_pass.fragment_entry = "fs_main";
    tr_pass.initial_uniforms = tr_uniforms;
    tr_pass.sampler_mode = PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_CLAMP;
    tr_pass.input_count = 3U;
    tr_pass.inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CONTENT, 0U};
    tr_pass.inputs[1] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CHILD_IMAGE, 0U};
    tr_pass.inputs[2] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CHILD_IMAGE, 1U};
    tr_pass.output_slot = PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL;
    tr_pass.downsample_shift = 0U;
    tr_pass.target_format = desc->target_format;

    progpu_native_effect_graph_desc graph_desc{};
    graph_desc.struct_size = sizeof(graph_desc);
    graph_desc.pass_count = 1U;
    graph_desc.intermediate_slot_count = 0U;
    graph_desc.passes = &tr_pass;

    const auto status = progpu_native_effect_graph_create(engine, &graph_desc, out_graph);
    if (status == PROGPU_NATIVE_STATUS_SUCCESS && *out_graph != nullptr) {
        (*out_graph)->passes[0].auto_update_transition_viewport = true;
    }
    return status;
}

} // extern "C"
