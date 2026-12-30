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
#include <functional>
#include <new>
#include <string_view>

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
