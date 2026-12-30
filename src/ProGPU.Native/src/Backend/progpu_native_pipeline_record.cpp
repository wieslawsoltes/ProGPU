#include "progpu_native_pipeline_record.hpp"

#include "progpu_native.h"
#include "AdvancedBlendWgsl.generated.hpp"
#include "BinaryGlyphRasterizerWgsl.generated.hpp"
#include "ClipComposeWgsl.generated.hpp"
#include "GaussianBlurHorizontalWgsl.generated.hpp"
#include "GaussianBlurVerticalWgsl.generated.hpp"
#include "GlyphRasterizerWgsl.generated.hpp"
#include "GlyphRgbCompositeWgsl.generated.hpp"
#include "GlyphRgbRasterizerWgsl.generated.hpp"
#include "GpuHitTestingWgsl.generated.hpp"
#include "GroupBlendWgsl.generated.hpp"
#include "GroupDropShadowComposeWgsl.generated.hpp"
#include "HintedGlyphPaintWgsl.generated.hpp"
#include "HitTestReadbackWgsl.generated.hpp"
#include "ImageEffectWgsl.generated.hpp"
#include "LayerEffectsWgsl.generated.hpp"
#include "Native3DWgsl.generated.hpp"
#include "NativeColorVisionPostProcessWgsl.generated.hpp"
#include "NativeFsrReactiveMaskWgsl.generated.hpp"
#include "NativeHdrCompositeWgsl.generated.hpp"
#include "NativeLayerEffectColorMatrixWgsl.generated.hpp"
#include "NativeLayerEffectCompositeWgsl.generated.hpp"
#include "NativeLayerEffectConvolutionWgsl.generated.hpp"
#include "NativeLayerEffectFactorMultiplyWgsl.generated.hpp"
#include "NativeLayerEffectLightingWgsl.generated.hpp"
#include "NativeLayerEffectMaterialNoiseWgsl.generated.hpp"
#include "NativeMonotoneAreaWgsl.generated.hpp"
#include "NativePathScatterWgsl.generated.hpp"
#include "NativeSolidBoxWgsl.generated.hpp"
#include "NativeStrokeWgsl.generated.hpp"
#include "NativeTextClipWgsl.generated.hpp"
#include "NativeTextureRetainedClipWgsl.generated.hpp"
#include "NativeTextureRetainedUnmaskedWgsl.generated.hpp"
#include "NativeUiBatchWgsl.generated.hpp"
#include "NativeVectorGradientBoxWgsl.generated.hpp"
#include "NativeVectorSolidBoxFamilyWgsl.generated.hpp"
#include "NativeVectorSolidPathWgsl.generated.hpp"
#include "NativeVectorSolidRectWgsl.generated.hpp"
#include "NativeVideoYuvSurfaceWgsl.generated.hpp"
#include "PathRasterizerWgsl.generated.hpp"
#include "PathSignedWindingCoverageWgsl.generated.hpp"
#include "PathSignedWindingEvaluateWgsl.generated.hpp"
#include "PathSignedWindingLeafWgsl.generated.hpp"
#include "TargetClearWgsl.generated.hpp"
#include "TextUprightWgsl.generated.hpp"
#include "TextWgsl.generated.hpp"
#include "TextureGaussianBlurUnfilterableWgsl.generated.hpp"
#include "TextureGaussianBlurWgsl.generated.hpp"
#include "TextureWgsl.generated.hpp"
#include "VectorWgsl.generated.hpp"
#include "WpfBytecodeAffineEffectWgsl.generated.hpp"
#include "WpfBytecodeEffectWgsl.generated.hpp"
#include "WpfBytecodeSampleEffectWgsl.generated.hpp"

#include <array>
#include <atomic>
#include <functional>
#include <mutex>
#include <new>
#include <string>
#include <string_view>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace progpu::native::pipeline_record {

std::uint64_t build_identity() noexcept {
    static const std::uint64_t identity = [] {
        const std::array sources{
        std::string_view(reinterpret_cast<const char*>(generated::advanced_blend_wgsl), generated::advanced_blend_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::binary_glyph_rasterizer_wgsl), generated::binary_glyph_rasterizer_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::clip_compose_wgsl), generated::clip_compose_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::gaussian_blur_horizontal_wgsl), generated::gaussian_blur_horizontal_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::gaussian_blur_vertical_wgsl), generated::gaussian_blur_vertical_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::glyph_rasterizer_wgsl), generated::glyph_rasterizer_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::rgb_glyph_composite_wgsl), generated::rgb_glyph_composite_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::rgb_glyph_rasterizer_wgsl), generated::rgb_glyph_rasterizer_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::gpu_hit_testing_wgsl), generated::gpu_hit_testing_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::group_blend_wgsl), generated::group_blend_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::group_drop_shadow_compose_wgsl), generated::group_drop_shadow_compose_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::hinted_glyph_paint_wgsl), generated::hinted_glyph_paint_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::hit_test_readback_wgsl), generated::hit_test_readback_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::image_effect_wgsl), generated::image_effect_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::layer_effects_wgsl), generated::layer_effects_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_3d_wgsl), generated::native_3d_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_color_vision_post_process_wgsl), generated::native_color_vision_post_process_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_fsr_reactive_mask_wgsl), generated::native_fsr_reactive_mask_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_hdr_composite_wgsl), generated::native_hdr_composite_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_layer_effect_color_matrix_wgsl), generated::native_layer_effect_color_matrix_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_layer_effect_composite_wgsl), generated::native_layer_effect_composite_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_layer_effect_convolution_wgsl), generated::native_layer_effect_convolution_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_layer_effect_factor_multiply_wgsl), generated::native_layer_effect_factor_multiply_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_layer_effect_lighting_wgsl), generated::native_layer_effect_lighting_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_layer_effect_material_noise_wgsl), generated::native_layer_effect_material_noise_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_monotone_area_wgsl), generated::native_monotone_area_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_path_scatter_wgsl), generated::native_path_scatter_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_solid_box_wgsl), generated::native_solid_box_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_stroke_wgsl), generated::native_stroke_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_text_clip_wgsl), generated::native_text_clip_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_text_upright_wgsl), generated::native_text_upright_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_texture_retained_clip_wgsl), generated::native_texture_retained_clip_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_texture_retained_unmasked_wgsl), generated::native_texture_retained_unmasked_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_ui_batch_wgsl), generated::native_ui_batch_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_vector_gradient_box_wgsl), generated::native_vector_gradient_box_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_vector_solid_box_family_wgsl), generated::native_vector_solid_box_family_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_vector_solid_path_wgsl), generated::native_vector_solid_path_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_vector_solid_rect_wgsl), generated::native_vector_solid_rect_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::native_video_yuv_surface_wgsl), generated::native_video_yuv_surface_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::path_rasterizer_wgsl), generated::path_rasterizer_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::path_signed_winding_coverage_wgsl), generated::path_signed_winding_coverage_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::path_signed_winding_evaluate_wgsl), generated::path_signed_winding_evaluate_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::path_signed_winding_leaf_wgsl), generated::path_signed_winding_leaf_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::target_clear_wgsl), generated::target_clear_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::text_wgsl), generated::text_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::texture_gaussian_blur_unfilterable_wgsl), generated::texture_gaussian_blur_unfilterable_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::texture_gaussian_blur_wgsl), generated::texture_gaussian_blur_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::texture_wgsl), generated::texture_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::vector_wgsl), generated::vector_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::wpf_bytecode_affine_effect_wgsl), generated::wpf_bytecode_affine_effect_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::wpf_bytecode_effect_wgsl), generated::wpf_bytecode_effect_wgsl_size),
        std::string_view(reinterpret_cast<const char*>(generated::wpf_bytecode_sample_effect_wgsl), generated::wpf_bytecode_sample_effect_wgsl_size)};
        std::uint64_t hash = pipeline_fingerprint::mix(0xCBF29CE484222325ULL,
            static_cast<std::uint64_t>(PROGPU_NATIVE_ABI_VERSION));
        hash = pipeline_fingerprint::mix(hash, static_cast<std::uint64_t>(pipeline_key_layout_version));
        for (const auto source : sources) {
            hash = pipeline_fingerprint::mix(hash, source);
        }
        return hash;
    }();
    return identity;
}

std::uint64_t adapter_identity(WGPUDevice device) noexcept {
#if defined(PROGPU_NATIVE_DAWN_ABI)
    WGPULimits limits = WGPU_LIMITS_INIT;
    if (wgpuDeviceGetLimits(device, &limits) != WGPUStatus_Success) {
        return 0U;
    }
#else
    WGPUSupportedLimits supported{};
    if (!wgpuDeviceGetLimits(device, &supported)) {
        return 0U;
    }
    const auto& limits = supported.limits;
#endif
    std::uint64_t hash = 0xCBF29CE484222325ULL;
    for (const std::uint64_t value : {
             static_cast<std::uint64_t>(limits.maxTextureDimension2D),
             static_cast<std::uint64_t>(limits.maxBindGroups),
             static_cast<std::uint64_t>(limits.maxSampledTexturesPerShaderStage),
             static_cast<std::uint64_t>(limits.maxStorageBuffersPerShaderStage),
             static_cast<std::uint64_t>(limits.maxUniformBufferBindingSize),
             static_cast<std::uint64_t>(limits.maxStorageBufferBindingSize),
             static_cast<std::uint64_t>(limits.minUniformBufferOffsetAlignment),
             static_cast<std::uint64_t>(limits.maxBufferSize),
             static_cast<std::uint64_t>(limits.maxComputeWorkgroupStorageSize),
             static_cast<std::uint64_t>(limits.maxComputeInvocationsPerWorkgroup),
             static_cast<std::uint64_t>(limits.maxComputeWorkgroupsPerDimension)}) {
        hash = pipeline_fingerprint::mix(hash, value);
    }
    return hash;
}

} // namespace progpu::native::pipeline_record

namespace progpu::native {

WGPUShaderModule find_shared_shader_module(
    device_pipeline_store& store, std::uint64_t source, std::string_view) noexcept {
    return store.find_module(source);
}

void keep_shared_shader_module(
    device_pipeline_store& store, std::uint64_t source, std::string_view, WGPUShaderModule module) noexcept {
    store.keep_module(source, module);
}

#if !defined(PROGPU_NATIVE_BROWSER)
namespace webgpu::stage_hook {

namespace {

struct factory_binding final {
    progpu_native_stage_shader_factory_fn factory = nullptr;
    void* user_data = nullptr;
};

struct tracked_bind_group_layout final {
    std::uint32_t refs = 1U;
    void* device = nullptr;
    bool valid = false;
    std::vector<progpu_native_bind_group_entry_desc> entries;
};

struct tracked_pipeline_layout final {
    std::uint32_t refs = 1U;
    void* device = nullptr;
    bool valid = false;
    std::uint32_t bind_group_count = 0U;
    std::vector<progpu_native_bind_group_entry_desc> bindings;
};

struct lazy_shader_module final {
    std::atomic<std::uint32_t> refs{1U};
    void* device = nullptr;
    std::string label;
    std::string wgsl;
    std::mutex materialize_mutex;
    WGPUShaderModule materialized = nullptr;
};

struct registry_state final {
    std::mutex mutex;
    std::unordered_map<void*, factory_binding> factories;
    std::unordered_map<void*, tracked_bind_group_layout> bind_group_layouts;
    std::unordered_map<void*, tracked_pipeline_layout> pipeline_layouts;
    std::unordered_set<void*> lazy_modules;
    std::atomic<std::uint32_t> factory_count{0U};
    std::atomic<std::uint32_t> lazy_module_count{0U};
    std::atomic<std::uint32_t> tracked_layout_count{0U};
};

registry_state& state() noexcept {
    static auto* instance = new registry_state{};
    return *instance;
}

void fnv1a_dual_mix(std::uint64_t& h0, std::uint64_t& h1, const void* data, std::size_t size) noexcept {
    const auto* bytes = static_cast<const unsigned char*>(data);
    for (std::size_t i = 0U; i < size; ++i) {
        h0 ^= static_cast<std::uint64_t>(bytes[i]);
        h0 *= 0x00000100000001B3ULL;
        h1 *= 0x00000100000001B3ULL;
        h1 ^= static_cast<std::uint64_t>(bytes[i]) + 0x9EULL;
    }
    h0 ^= 0xFFULL;
    h0 *= 0x00000100000001B3ULL;
    h1 ^= 0x55ULL;
    h1 *= 0x00000100000001B3ULL;
}

std::pair<std::uint64_t, std::uint64_t> compute_stage_cache_key(
    progpu_native_shader_stage stage,
    std::uint32_t zero_init,
    std::uint32_t bind_group_count,
    const std::vector<progpu_native_bind_group_entry_desc>& bindings,
    std::string_view entry_point,
    std::string_view fragment_entry_point,
    std::string_view wgsl) noexcept {
    std::uint64_t h0 = 0xCBF29CE484222325ULL;
    std::uint64_t h1 = 0x84222325CBF29CE4ULL;
    const std::uint32_t header[3] = {
        static_cast<std::uint32_t>(stage),
        zero_init,
        bind_group_count,
    };
    fnv1a_dual_mix(h0, h1, header, sizeof(header));
    if (!bindings.empty()) {
        fnv1a_dual_mix(h0, h1, bindings.data(), bindings.size() * sizeof(progpu_native_bind_group_entry_desc));
    }
    fnv1a_dual_mix(h0, h1, entry_point.data(), entry_point.size());
    fnv1a_dual_mix(h0, h1, fragment_entry_point.data(), fragment_entry_point.size());
    fnv1a_dual_mix(h0, h1, wgsl.data(), wgsl.size());
    return {h0, h1};
}

} // namespace

bool any_factory_registered() noexcept {
    auto& reg = state();
    return reg.factory_count.load(std::memory_order_acquire) != 0U ||
        reg.lazy_module_count.load(std::memory_order_acquire) != 0U;
}

bool has_factory(void* device) noexcept {
    if (device == nullptr) {
        return false;
    }
    auto& reg = state();
    if (reg.factory_count.load(std::memory_order_acquire) == 0U) {
        return false;
    }
    const std::lock_guard lock(reg.mutex);
    return reg.factories.find(device) != reg.factories.end();
}

void register_bind_group_layout(
    void* device,
    void* layout,
    const progpu_native_bind_group_entry_desc* entries,
    std::size_t entry_count,
    bool valid) noexcept {
    if (device == nullptr || layout == nullptr) {
        return;
    }
    auto& reg = state();
    const std::lock_guard lock(reg.mutex);
    try {
        auto found = reg.bind_group_layouts.find(layout);
        if (found != reg.bind_group_layouts.end()) {
            ++found->second.refs;
            return;
        }
        tracked_bind_group_layout record{};
        record.refs = 1U;
        record.device = device;
        record.valid = valid;
        if (valid && entries != nullptr && entry_count != 0U) {
            record.entries.assign(entries, entries + entry_count);
        }
        reg.bind_group_layouts.emplace(layout, std::move(record));
        reg.tracked_layout_count.fetch_add(1U, std::memory_order_release);
    } catch (...) {
    }
}

void unregister_bind_group_layout(void* layout) noexcept {
    if (layout == nullptr) {
        return;
    }
    auto& reg = state();
    if (reg.tracked_layout_count.load(std::memory_order_acquire) == 0U) {
        return;
    }
    const std::lock_guard lock(reg.mutex);
    auto found = reg.bind_group_layouts.find(layout);
    if (found == reg.bind_group_layouts.end()) {
        return;
    }
    if (found->second.refs > 1U) {
        --found->second.refs;
        return;
    }
    reg.bind_group_layouts.erase(found);
    reg.tracked_layout_count.fetch_sub(1U, std::memory_order_release);
}

void register_pipeline_layout(
    void* device,
    void* pipeline_layout,
    void* const* group_layouts,
    std::size_t group_count) noexcept {
    if (device == nullptr || pipeline_layout == nullptr) {
        return;
    }
    auto& reg = state();
    const std::lock_guard lock(reg.mutex);
    try {
        auto found = reg.pipeline_layouts.find(pipeline_layout);
        if (found != reg.pipeline_layouts.end()) {
            ++found->second.refs;
            return;
        }
        tracked_pipeline_layout record{};
        record.refs = 1U;
        record.device = device;
        record.valid = true;
        record.bind_group_count = static_cast<std::uint32_t>(group_count);
        for (std::size_t g = 0U; g < group_count; ++g) {
            void* bgl = group_layouts != nullptr ? group_layouts[g] : nullptr;
            if (bgl == nullptr) {
                continue;
            }
            auto bgl_it = reg.bind_group_layouts.find(bgl);
            if (bgl_it == reg.bind_group_layouts.end() || !bgl_it->second.valid) {
                record.valid = false;
                record.bindings.clear();
                break;
            }
            for (const auto& entry : bgl_it->second.entries) {
                auto copied = entry;
                copied.group_index = static_cast<std::uint32_t>(g);
                record.bindings.push_back(copied);
            }
        }
        reg.pipeline_layouts.emplace(pipeline_layout, std::move(record));
        reg.tracked_layout_count.fetch_add(1U, std::memory_order_release);
    } catch (...) {
    }
}

void unregister_pipeline_layout(void* pipeline_layout) noexcept {
    if (pipeline_layout == nullptr) {
        return;
    }
    auto& reg = state();
    if (reg.tracked_layout_count.load(std::memory_order_acquire) == 0U) {
        return;
    }
    const std::lock_guard lock(reg.mutex);
    auto found = reg.pipeline_layouts.find(pipeline_layout);
    if (found == reg.pipeline_layouts.end()) {
        return;
    }
    if (found->second.refs > 1U) {
        --found->second.refs;
        return;
    }
    reg.pipeline_layouts.erase(found);
    reg.tracked_layout_count.fetch_sub(1U, std::memory_order_release);
}

void* create_lazy_shader_module(
    void* device,
    std::string_view label,
    std::string_view wgsl) noexcept {
    if (device == nullptr || wgsl.empty()) {
        return nullptr;
    }
    try {
        auto* lazy = new lazy_shader_module{};
        lazy->device = device;
        lazy->label.assign(label.data(), label.size());
        lazy->wgsl.assign(wgsl.data(), wgsl.size());
        auto& reg = state();
        {
            const std::lock_guard lock(reg.mutex);
            reg.lazy_modules.insert(lazy);
            reg.lazy_module_count.fetch_add(1U, std::memory_order_release);
        }
        return lazy;
    } catch (...) {
        return nullptr;
    }
}

bool retain_lazy_shader_module(void* module) noexcept {
    if (module == nullptr) {
        return false;
    }
    auto& reg = state();
    if (reg.lazy_module_count.load(std::memory_order_acquire) == 0U) {
        return false;
    }
    const std::lock_guard lock(reg.mutex);
    if (reg.lazy_modules.find(module) == reg.lazy_modules.end()) {
        return false;
    }
    static_cast<lazy_shader_module*>(module)->refs.fetch_add(1U, std::memory_order_relaxed);
    return true;
}

bool release_lazy_shader_module(
    void* module,
    void** out_materialized_to_release) noexcept {
    if (out_materialized_to_release != nullptr) {
        *out_materialized_to_release = nullptr;
    }
    if (module == nullptr) {
        return false;
    }
    auto& reg = state();
    if (reg.lazy_module_count.load(std::memory_order_acquire) == 0U) {
        return false;
    }
    lazy_shader_module* to_delete = nullptr;
    {
        const std::lock_guard lock(reg.mutex);
        auto found = reg.lazy_modules.find(module);
        if (found == reg.lazy_modules.end()) {
            return false;
        }
        auto* lazy = static_cast<lazy_shader_module*>(module);
        if (lazy->refs.fetch_sub(1U, std::memory_order_acq_rel) == 1U) {
            reg.lazy_modules.erase(found);
            reg.lazy_module_count.fetch_sub(1U, std::memory_order_release);
            to_delete = lazy;
        }
    }
    if (to_delete != nullptr) {
        if (out_materialized_to_release != nullptr) {
            *out_materialized_to_release = to_delete->materialized;
        }
        delete to_delete;
    }
    return true;
}

void* resolve_stage_module(
    void* device,
    void* pipeline_layout,
    void* module_handle,
    progpu_native_shader_stage stage,
    std::string_view entry_point,
    std::string_view fragment_entry_point,
    std::uint32_t zero_initialize_workgroup_memory,
    device_pipeline_store* store,
    bool& out_caller_owns_ref,
    materialize_module_fn materialize) noexcept {
    out_caller_owns_ref = false;
    if (module_handle == nullptr) {
        return nullptr;
    }
    auto& reg = state();
    lazy_shader_module* lazy = nullptr;
    factory_binding binding{};
    bool layout_valid = false;
    std::uint32_t bind_group_count = 0U;
    std::vector<progpu_native_bind_group_entry_desc> bindings;
    {
        const std::lock_guard lock(reg.mutex);
        if (reg.lazy_modules.find(module_handle) == reg.lazy_modules.end()) {
            return module_handle;
        }
        lazy = static_cast<lazy_shader_module*>(module_handle);
        if (auto f_it = reg.factories.find(device); f_it != reg.factories.end()) {
            binding = f_it->second;
        }
        if (binding.factory != nullptr && pipeline_layout != nullptr) {
            if (auto p_it = reg.pipeline_layouts.find(pipeline_layout);
                p_it != reg.pipeline_layouts.end() && p_it->second.valid) {
                layout_valid = true;
                bind_group_count = p_it->second.bind_group_count;
                try {
                    bindings = p_it->second.bindings;
                } catch (...) {
                    layout_valid = false;
                }
            }
        }
    }

    if (binding.factory != nullptr && layout_valid) {
        const auto [key_lo, key_hi] = compute_stage_cache_key(
            stage,
            zero_initialize_workgroup_memory,
            bind_group_count,
            bindings,
            entry_point,
            fragment_entry_point,
            lazy->wgsl);
        if (store != nullptr) {
            if (auto* cached = store->find_stage_module(key_lo, key_hi); cached != nullptr) {
                out_caller_owns_ref = true;
                return cached;
            }
        }
        progpu_native_stage_shader_request request{};
        request.struct_size = sizeof(request);
        request.stage = static_cast<std::uint32_t>(stage);
        request.zero_initialize_workgroup_memory = zero_initialize_workgroup_memory;
        request.bind_group_count = bind_group_count;
        request.device = device;
        request.wgsl_source = lazy->wgsl.data();
        request.wgsl_source_size = lazy->wgsl.size();
        request.shader_label = lazy->label.data();
        request.shader_label_size = lazy->label.size();
        request.entry_point = entry_point.data();
        request.entry_point_size = entry_point.size();
        request.fragment_entry_point = fragment_entry_point.data();
        request.fragment_entry_point_size = fragment_entry_point.size();
        request.bindings = bindings.empty() ? nullptr : bindings.data();
        request.binding_count = bindings.size();
        if (void* created = binding.factory(binding.user_data, &request); created != nullptr) {
            if (store != nullptr) {
                store->keep_stage_module(key_lo, key_hi, static_cast<WGPUShaderModule>(created));
            }
            out_caller_owns_ref = true;
            return created;
        }
    }

    const std::lock_guard lock(lazy->materialize_mutex);
    if (lazy->materialized == nullptr && materialize != nullptr) {
        lazy->materialized = materialize(
            device,
            lazy->label.c_str(),
            lazy->label.size(),
            lazy->wgsl.c_str(),
            lazy->wgsl.size());
    }
    return lazy->materialized;
}

} // namespace webgpu::stage_hook
#endif

} // namespace progpu::native

extern "C" progpu_native_status progpu_native_device_set_stage_shader_factory(
    void* device,
    progpu_native_stage_shader_factory_fn factory,
    void* user_data) {
#if defined(PROGPU_NATIVE_BROWSER)
    (void)device;
    (void)factory;
    (void)user_data;
    return PROGPU_NATIVE_STATUS_UNSUPPORTED;
#else
    if (device == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    auto& reg = progpu::native::webgpu::stage_hook::state();
    const std::lock_guard lock(reg.mutex);
    auto found = reg.factories.find(device);
    if (factory == nullptr) {
        if (found != reg.factories.end()) {
            reg.factories.erase(found);
            reg.factory_count.fetch_sub(1U, std::memory_order_release);
        }
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    try {
        if (found == reg.factories.end()) {
            reg.factories.emplace(
                device,
                progpu::native::webgpu::stage_hook::factory_binding{factory, user_data});
            reg.factory_count.fetch_add(1U, std::memory_order_release);
        } else {
            found->second.factory = factory;
            found->second.user_data = user_data;
        }
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
#endif
}

namespace progpu::native {

} // namespace progpu::native

#if defined(_WIN32)
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#elif !defined(PROGPU_NATIVE_BROWSER)
#include <pthread.h>
#endif

namespace progpu::native {

namespace {

struct large_stack_state final {
    void (*entry)(void*) noexcept = nullptr;
    void* context = nullptr;
#if defined(_WIN32)
    HANDLE handle = nullptr;
#elif !defined(PROGPU_NATIVE_BROWSER)
    pthread_t handle{};
#endif
};

#if defined(_WIN32)
DWORD WINAPI run_large_stack(void* argument) {
    const auto* state = static_cast<large_stack_state*>(argument);
    state->entry(state->context);
    return 0U;
}
#elif !defined(PROGPU_NATIVE_BROWSER)
void* run_large_stack(void* argument) {
    const auto* state = static_cast<large_stack_state*>(argument);
    state->entry(state->context);
    return nullptr;
}
#endif

} // namespace

bool large_stack_thread::start(void (*entry)(void*) noexcept, void* context, std::size_t stack_bytes) noexcept {
#if defined(PROGPU_NATIVE_BROWSER)
    (void)entry;
    (void)context;
    (void)stack_bytes;
    return false;
#else
    if (state_ != nullptr || entry == nullptr) {
        return false;
    }
    auto* state = new (std::nothrow) large_stack_state{};
    if (state == nullptr) {
        return false;
    }
    state->entry = entry;
    state->context = context;
#if defined(_WIN32)
    state->handle = CreateThread(nullptr, stack_bytes, run_large_stack, state,
        STACK_SIZE_PARAM_IS_A_RESERVATION, nullptr);
    if (state->handle == nullptr) {
        delete state;
        return false;
    }
#else
    pthread_attr_t attributes;
    if (pthread_attr_init(&attributes) != 0) {
        delete state;
        return false;
    }
    const bool sized = pthread_attr_setstacksize(&attributes, stack_bytes) == 0;
    const bool created = sized && pthread_create(&state->handle, &attributes, run_large_stack, state) == 0;
    pthread_attr_destroy(&attributes);
    if (!created) {
        delete state;
        return false;
    }
#endif
    state_ = state;
    return true;
#endif
}

void large_stack_thread::join() noexcept {
    auto* state = static_cast<large_stack_state*>(state_);
    if (state == nullptr) {
        return;
    }
#if defined(_WIN32)
    WaitForSingleObject(state->handle, INFINITE);
    CloseHandle(state->handle);
#elif !defined(PROGPU_NATIVE_BROWSER)
    pthread_join(state->handle, nullptr);
#endif
    delete state;
    state_ = nullptr;
}

} // namespace progpu::native
