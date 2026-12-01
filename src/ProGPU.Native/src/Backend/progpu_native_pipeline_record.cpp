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
#include "PathRasterizerWgsl.generated.hpp"
#include "PathSignedWindingCoverageWgsl.generated.hpp"
#include "PathSignedWindingEvaluateWgsl.generated.hpp"
#include "PathSignedWindingLeafWgsl.generated.hpp"
#include "TargetClearWgsl.generated.hpp"
#include "TextWgsl.generated.hpp"
#include "TextureGaussianBlurUnfilterableWgsl.generated.hpp"
#include "TextureGaussianBlurWgsl.generated.hpp"
#include "TextureWgsl.generated.hpp"
#include "VectorWgsl.generated.hpp"
#include "WpfBytecodeAffineEffectWgsl.generated.hpp"
#include "WpfBytecodeEffectWgsl.generated.hpp"
#include "WpfBytecodeSampleEffectWgsl.generated.hpp"

#include <array>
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
