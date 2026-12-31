#include "progpu_native_prewarm.hpp"

#if !defined(PROGPU_NATIVE_DAWN_ABI)
#include <webgpu.h>
#include <wgpu.h>
#else
#define WGPU_SKIP_DECLARATIONS
#include <webgpu.h>
#endif

#include "progpu_webgpu_compat.hpp"
#include "progpu_native_engine.hpp"
#include "progpu_native_fast_pipelines.hpp"
#include "progpu_native_pipeline.hpp"
#include "progpu_native_replay_execution.hpp"

bool create_advanced_group_blend_resources(progpu_native_engine& engine);
bool create_semantic_vector_mask_chain_pipeline(progpu_native_engine& engine);
bool create_semantic_text_mask_chain_pipeline(progpu_native_engine& engine);
bool create_semantic_image_mask_chain_pipelines(progpu_native_engine& engine);

namespace progpu::native::execution {

bool prewarm_target_clear(progpu_native_engine& engine);
bool prewarm_destination_blend(progpu_native_engine& engine);
bool prewarm_rgb_glyph(progpu_native_engine& engine, bool composite, std::uint32_t recipe);
bool prewarm_retained_3d(progpu_native_engine& engine);
bool prewarm_hit_test(progpu_native_engine& engine, std::uint32_t recipe);
bool prewarm_layer_effect(progpu_native_engine& engine, std::uint32_t recipe);
bool prewarm_image_blur(progpu_native_engine& engine);
bool prewarm_image_effect(progpu_native_engine& engine);

bool prewarm_family(progpu_native_engine& engine, const pipeline_key& key) {
    const auto recipe = key.recipe;
    switch (static_cast<pipeline_family>(key.family)) {
        case pipeline_family::solid_rectangle:
            return ensure_solid_pipeline(engine);
        case pipeline_family::analytic_primitive:
#if defined(PROGPU_NATIVE_BROWSER)
            return create_analytic_pipeline(engine) &&
                create_analytic_family_pipelines(engine) &&
                create_analytic_gradient_box_pipeline(engine);
#else
            if (recipe == 1U) {
                return create_analytic_family_pipelines(engine) &&
                    create_analytic_gradient_box_pipeline(engine) &&
                    create_analytic_solid_path_pipeline(engine);
            }
            return create_analytic_pipeline(engine) &&
                create_analytic_family_pipelines(engine) &&
                create_analytic_gradient_box_pipeline(engine) &&
                create_analytic_solid_path_pipeline(engine);
#endif
        case pipeline_family::native_fast_ui:
            if (recipe == 1U) {
                return create_glyph_resources(engine, false) &&
                    ensure_native_text_clip_pipeline(engine);
            }
            if (recipe == 2U) {
                return create_glyph_resources(engine, false) &&
                    ensure_native_ui_batch_pipeline(engine);
            }
            if (recipe == 3U) {
                return ensure_native_monotone_area_pipeline(engine);
            }
            return ensure_native_fast_pipelines(engine);
        case pipeline_family::retained_image:
            if (recipe == 1U) {
                return create_image_resources(engine) &&
                    ensure_native_image_clip_pipeline(engine);
            }
            return create_image_resources(engine);
        case pipeline_family::group_composite:
            return create_layer_resources(engine);
        case pipeline_family::masked_group_composite:
            return create_layer_mask_resources(engine);
        case pipeline_family::fixed_group_blend: {
            bool cache_hit = false;
            const auto channels = static_cast<layer_write_channels>((recipe >> 10U) & 3U);
            if (channels != layer_write_channels::all && channels != layer_write_channels::rgb &&
                channels != layer_write_channels::alpha) {
                return false;
            }
            return get_or_create_fixed_group_blend_pipeline(engine, recipe & 0xFFU, (recipe & (1U << 8U)) != 0U,
                cache_hit, (recipe & (1U << 9U)) != 0U, channels, (recipe & (1U << 12U)) != 0U) != nullptr;
        }
        case pipeline_family::advanced_group_blend:
            return create_advanced_group_blend_resources(engine);
        case pipeline_family::path_raster: {
            if (engine.no_compute_raster_fallback()) {
                if (recipe >= 6U && recipe <= 9U) {
                    return true;
                }
            }
            if (recipe == 9U) {
                return ensure_path_scatter_pipeline(engine);
            }
            path_raster_pipeline_requirements required{};
            bool* const flags[] = {&required.linear_path, &required.cubic_path, &required.single_path,
                &required.ordinary, &required.inline_signed, &required.linear_winding, &required.split_leaf,
                &required.split_boolean, &required.split_signed};
            if (recipe >= std::size(flags)) {
                return false;
            }
            *flags[recipe] = true;
            return ensure_path_raster_pipelines(engine, required);
        }
        case pipeline_family::binary_glyph_scan:
            if (engine.no_compute_raster_fallback()) {
                return false;
            }
            return create_binary_glyph_resources(engine);
        case pipeline_family::glyph_raster:
            return create_glyph_resources(
                engine,
                !engine.no_compute_raster_fallback() || engine.glyph_uses_raster_shader());
        case pipeline_family::image_mask:
            return create_image_mask_resources(engine);
        case pipeline_family::layer_effect:
            return prewarm_layer_effect(engine, recipe);
        case pipeline_family::image_blur:
            return prewarm_image_blur(engine);
        case pipeline_family::image_effect:
            return prewarm_image_effect(engine);
        case pipeline_family::mask_chain:
            if (recipe == 1U) {
                return create_semantic_text_mask_chain_pipeline(engine);
            }
            if (recipe == 2U) {
                return create_semantic_image_mask_chain_pipelines(engine);
            }
            if (recipe == 3U) {
                return create_analytic_gradient_box_chain_pipeline(engine) &&
                    create_analytic_solid_path_chain_pipeline(engine);
            }
            return create_semantic_vector_mask_chain_pipeline(engine);
        case pipeline_family::sampled_mask_composition:
            return create_sampled_mask_composition_resources(engine);
        case pipeline_family::clip_path:
        case pipeline_family::clip_compose:
            return create_clip_chain_resources(engine);
        case pipeline_family::destination_blend:
            return prewarm_destination_blend(engine);
        case pipeline_family::target_clear:
            return prewarm_target_clear(engine);
        case pipeline_family::group_effect:
            return create_gaussian_effect_resources(engine) && create_drop_shadow_effect_resources(engine);
        case pipeline_family::brush_mask:
            return create_analytic_brush_mask_pipeline(engine);
        case pipeline_family::masked_vector:
#if defined(PROGPU_NATIVE_BROWSER)
            return create_analytic_masked_pipeline(engine);
#else
            if (recipe == 1U) {
                return create_analytic_gradient_box_masked_pipeline(engine) &&
                    create_analytic_solid_path_masked_pipeline(engine);
            }
            return create_analytic_gradient_box_masked_pipeline(engine) &&
                create_analytic_solid_path_masked_pipeline(engine) &&
                create_analytic_masked_pipeline(engine);
#endif
        case pipeline_family::masked_text:
            return create_text_pipeline(engine) && create_text_masked_pipeline(engine);
        case pipeline_family::retained_3d:
            return prewarm_retained_3d(engine);
        case pipeline_family::rgb_glyph_composite:
            return prewarm_rgb_glyph(engine, true, recipe);
        case pipeline_family::rgb_glyph_raster:
            return prewarm_rgb_glyph(engine, false, recipe);
        case pipeline_family::hit_test:
            return prewarm_hit_test(engine, recipe);
        default:
            // Made from a host program, or from parameters a key does not
            // carry yet: the first draw makes these.
            return false;
    }
}

std::vector<pipeline_key> common_prewarm_keys() {
    const auto key = [](pipeline_family family, std::uint32_t recipe = 0U) {
        pipeline_key value{};
        value.family = static_cast<std::uint16_t>(family);
        value.recipe = recipe;
        return value;
    };
    // Hot-first order: fast split UI & upright/clipped text shaders compile first
    // so the very first UI frame rarely waits on cold legacy shaders, followed by
    // deferred mask/path/effect/3D pipelines so first page visits never stall.
    const std::uint32_t source_over = PROGPU_NATIVE_BLEND_SRC_OVER;
    return {
        key(pipeline_family::native_fast_ui, 0U),
        key(pipeline_family::native_fast_ui, 1U),
        key(pipeline_family::native_fast_ui, 2U),
        key(pipeline_family::native_fast_ui, 3U),
        key(pipeline_family::glyph_raster),
        key(pipeline_family::solid_rectangle),
        key(pipeline_family::retained_image, 0U),
        key(pipeline_family::retained_image, 1U),
#if defined(PROGPU_NATIVE_BROWSER)
        key(pipeline_family::analytic_primitive),
#else
        key(pipeline_family::analytic_primitive, 1U),
        key(pipeline_family::masked_vector, 1U),
        key(pipeline_family::mask_chain, 3U),
#endif
        key(pipeline_family::group_composite),
        key(pipeline_family::masked_group_composite),
        key(pipeline_family::fixed_group_blend, source_over),
        key(pipeline_family::fixed_group_blend, source_over | (1U << 8U)),
        key(pipeline_family::path_raster, 9U),
        key(pipeline_family::path_raster, 0U),
        key(pipeline_family::path_raster, 1U),
        key(pipeline_family::path_raster, 2U),
        key(pipeline_family::path_raster, 3U),
        key(pipeline_family::masked_text),
        key(pipeline_family::image_mask),
        key(pipeline_family::clip_path),
        key(pipeline_family::sampled_mask_composition),
        key(pipeline_family::brush_mask),
#if defined(PROGPU_NATIVE_BROWSER)
        key(pipeline_family::masked_vector),
#else
        key(pipeline_family::analytic_primitive, 0U),
        key(pipeline_family::masked_vector, 0U),
#endif
        key(pipeline_family::mask_chain, 0U),
        key(pipeline_family::mask_chain, 1U),
        key(pipeline_family::mask_chain, 2U),
        key(pipeline_family::group_effect),
        key(pipeline_family::layer_effect, 5U), // material_noise (Acrylic)
        key(pipeline_family::layer_effect, 0U), // color_matrix
        key(pipeline_family::layer_effect, 3U), // lighting (Shadows & Reveal)
        key(pipeline_family::layer_effect, 2U), // composite (Blend effects)
        key(pipeline_family::layer_effect, 1U), // convolution (Image effects)
        key(pipeline_family::layer_effect, 4U), // factor_multiply
        key(pipeline_family::advanced_group_blend),
        key(pipeline_family::image_blur),
        key(pipeline_family::image_effect),
        key(pipeline_family::retained_3d),
    };
}

} // namespace progpu::native::execution
