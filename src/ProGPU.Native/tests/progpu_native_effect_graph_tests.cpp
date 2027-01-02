#include "progpu_native_effect_graph.h"
#include "progpu_native_layer_effects.h"

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <iostream>
#include <limits>

namespace {

bool require_cond(bool value, int line, const char* expr) {
    if (!value) {
        std::cerr << "progpu_native_effect_graph_tests failed at line " << line
                  << ": " << expr << '\n';
    }
    return value;
}

#define EG_REQUIRE(cond)                                    \
    do {                                                    \
        if (!require_cond((cond), __LINE__, #cond)) {       \
            return false;                                   \
        }                                                   \
    } while (false)

constexpr const char kDummyWgsl[] =
    "@vertex fn vs_main(@builtin(vertex_index) v: u32) -> @builtin(position) vec4<f32> { return vec4<f32>(0.0); }\n"
    "@fragment fn fs_main() -> @location(0) vec4<f32> { return vec4<f32>(1.0); }\n";

progpu_native_effect_graph_pass_desc make_valid_pass(
    std::uint32_t output_slot,
    std::uint32_t downsample_shift = 0U,
    std::uint32_t format = PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA8_UNORM) {
    progpu_native_effect_graph_pass_desc p{};
    p.struct_size = sizeof(p);
    p.uniform_size = 32U;
    p.wgsl = kDummyWgsl;
    p.wgsl_size = sizeof(kDummyWgsl) - 1U;
    p.vertex_entry = "vs_main";
    p.fragment_entry = "fs_main";
    p.sampler_mode = PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_CLAMP;
    p.input_count = 1U;
    p.inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CONTENT, 0U};
    p.output_slot = output_slot;
    p.downsample_shift = downsample_shift;
    p.target_format = format;
    return p;
}

bool test_abi_struct_invariants() {
    static_assert(sizeof(progpu_native_effect_graph_input_binding) == 8U);
    static_assert(sizeof(progpu_native_effect_graph_acrylic_desc) == 128U);
    static_assert(sizeof(progpu_native_effect_graph_mica_desc) == 88U);
    static_assert(sizeof(progpu_native_effect_graph_liquid_glass_desc) == 176U);
    static_assert(sizeof(progpu_native_effect_graph_transition_desc) == 32U);
    static_assert(PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT == 4U);
    static_assert(PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_LUMA == 5U);
    static_assert(PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_CHROMA == 6U);
    static_assert(
        offsetof(progpu_native_effect_graph_execute_params, planar_luma_view) <
        sizeof(progpu_native_effect_graph_execute_params));
    static_assert(PROGPU_NATIVE_LAYER_EFFECT_PROGRAM_LINEAR_SAMPLER_BINDING == 11U);
    static_assert(PROGPU_NATIVE_LAYER_EFFECT_PROGRAM_FLAG_LINEAR_SAMPLER == 1U);

    // Null guards on query/lifecycle functions must never crash.
    EG_REQUIRE(progpu_native_effect_graph_get_pass_count(nullptr) == 0U);
    EG_REQUIRE(progpu_native_effect_graph_get_structural_hash(nullptr) == 0U);
    progpu_native_effect_graph_destroy(nullptr);

    progpu_native_effect_graph* out_graph = nullptr;
    EG_REQUIRE(progpu_native_effect_graph_create(nullptr, nullptr, &out_graph) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    EG_REQUIRE(progpu_native_effect_graph_update_pass_uniforms(nullptr, 0U, nullptr, 0U) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    EG_REQUIRE(progpu_native_effect_graph_execute(nullptr, nullptr) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    progpu_native_layer_effect_program* out_prog = nullptr;
    EG_REQUIRE(
        progpu_native_layer_effects_create_program_ex(
            nullptr,
            kDummyWgsl,
            sizeof(kDummyWgsl) - 1U,
            16U,
            0U,
            PROGPU_NATIVE_LAYER_EFFECT_PROGRAM_FLAG_LINEAR_SAMPLER,
            &out_prog) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    return true;
}

bool test_descriptor_validation() {
    // Valid single-pass graph writing final output with RGBA16Float target.
    auto p0 = make_valid_pass(
        PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL,
        0U,
        PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA16_FLOAT);
    progpu_native_effect_graph_desc desc{};
    desc.struct_size = sizeof(desc);
    desc.pass_count = 1U;
    desc.intermediate_slot_count = 0U;
    desc.passes = &p0;
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_SUCCESS);

    // Valid planar NV12/P010 video pass binding PLANAR_LUMA + PLANAR_CHROMA inputs.
    auto planar_pass = make_valid_pass(
        PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL,
        0U,
        PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA16_FLOAT);
    planar_pass.input_count = 2U;
    planar_pass.inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_LUMA, 0U};
    planar_pass.inputs[1] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_CHROMA, 1U};
    desc.passes = &planar_pass;
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_SUCCESS);

    // Reject unknown input source kind above PLANAR_CHROMA.
    auto bad_source_kind = planar_pass;
    bad_source_kind.inputs[1] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_CHROMA + 1U, 0U};
    desc.passes = &bad_source_kind;
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Valid multi-pass Dual-Kawase 2-iteration pyramid + fused material pass (5 passes, 3 pooled slots).
    std::array<progpu_native_effect_graph_pass_desc, 5U> kawase{
        make_valid_pass(0U, 1U),
        make_valid_pass(1U, 2U),
        make_valid_pass(0U, 1U), // Reuses slot 0 with matching (shift=1, RGBA8) after pass 1 finishes reading it.
        make_valid_pass(2U, 0U),
        make_valid_pass(PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL, 0U)
    };
    kawase[0].inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_BACKDROP, 0U};
    kawase[1].inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, 0U};
    kawase[2].inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, 1U};
    kawase[3].inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, 0U};
    kawase[4].inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, 2U};

    desc.pass_count = static_cast<std::uint32_t>(kawase.size());
    desc.intermediate_slot_count = 3U;
    desc.passes = kawase.data();
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_SUCCESS);

    // Reject slot reuse collision when downsample_shift differs on the same output_slot (P0 #1).
    auto bad_slot_shift = kawase;
    bad_slot_shift[2].downsample_shift = 2U; // Pass 0 wrote slot 0 with shift 1; pass 2 writes slot 0 with shift 2!
    desc.passes = bad_slot_shift.data();
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Reject slot reuse collision when target_format differs on the same output_slot (P0 #1).
    auto bad_slot_format = kawase;
    bad_slot_format[2].target_format = PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA16_FLOAT;
    desc.passes = bad_slot_format.data();
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Reject read-before-write intermediate slot hazard.
    auto bad_read_unwritten = kawase;
    bad_read_unwritten[0].inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, 0U};
    desc.passes = bad_read_unwritten.data();
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Reject simultaneous read+write aliasing of the same intermediate slot within one pass.
    auto bad_alias = kawase;
    bad_alias[1].inputs[0] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT, 0U};
    bad_alias[1].output_slot = 0U;
    desc.passes = bad_alias.data();
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Reject non-16-byte uniform alignment.
    auto bad_uniform = p0;
    bad_uniform.uniform_size = 20U;
    desc.pass_count = 1U;
    desc.intermediate_slot_count = 0U;
    desc.passes = &bad_uniform;
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Reject out-of-range child image slot (> 7).
    auto bad_child = p0;
    bad_child.input_count = 2U;
    bad_child.inputs[1] = {PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CHILD_IMAGE, 8U};
    desc.passes = &bad_child;
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Reject invalid target format and invalid sampler mode.
    auto bad_fmt = p0;
    bad_fmt.target_format = 99U;
    desc.passes = &bad_fmt;
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    auto bad_sampler = p0;
    bad_sampler.sampler_mode = 99U;
    desc.passes = &bad_sampler;
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Reject missing final output pass.
    auto no_final = make_valid_pass(0U, 0U);
    desc.pass_count = 1U;
    desc.intermediate_slot_count = 1U;
    desc.passes = &no_final;
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Reject invalid struct_size or zero pass count.
    desc.pass_count = 0U;
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    desc.pass_count = 1U;
    desc.struct_size = 4U;
    EG_REQUIRE(progpu_native_effect_graph_validate_desc(&desc) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    return true;
}

bool test_kawase_slot_pooling_schedule() {
    EG_REQUIRE(progpu_native_effect_graph_compute_kawase_slot_count(1U, 0U) == 1U);
    EG_REQUIRE(progpu_native_effect_graph_compute_kawase_slot_count(3U, 0U) == 3U);
    EG_REQUIRE(progpu_native_effect_graph_compute_kawase_slot_count(2U, 1U) == 3U);
    EG_REQUIRE(progpu_native_effect_graph_compute_kawase_slot_count(3U, 1U) == 4U);
    return true;
}

bool test_preset_uniform_packing_and_validation() {
    // 1. Acrylic preset packing
    progpu_native_effect_graph_acrylic_desc acrylic{};
    acrylic.struct_size = sizeof(acrylic);
    acrylic.blur_iterations = 2U;
    acrylic.use_fallback = 0U;
    acrylic.target_format = PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_BGRA8_UNORM;
    acrylic.tint_color[0] = 0.96F;
    acrylic.tint_color[1] = 0.96F;
    acrylic.tint_color[2] = 0.96F;
    acrylic.tint_color[3] = 0.58F;
    acrylic.luminosity_color[0] = 0.94F;
    acrylic.luminosity_color[1] = 0.94F;
    acrylic.luminosity_color[2] = 0.94F;
    acrylic.luminosity_color[3] = 0.74F;
    acrylic.fallback_color[0] = 0.95F;
    acrylic.fallback_color[1] = 0.95F;
    acrylic.fallback_color[2] = 0.95F;
    acrylic.fallback_color[3] = 1.0F;
    acrylic.noise_color[0] = 1.0F;
    acrylic.noise_color[1] = 1.0F;
    acrylic.noise_color[2] = 1.0F;
    acrylic.noise_color[3] = 1.0F;
    acrylic.corner_radii[0] = 8.0F;
    acrylic.corner_radii[1] = 8.0F;
    acrylic.corner_radii[2] = 8.0F;
    acrylic.corner_radii[3] = 8.0F;
    acrylic.blur_radius = 30.0F;
    acrylic.tint_opacity = 1.0F;
    acrylic.luminosity_opacity = 1.0F;
    acrylic.material_opacity = 1.0F;
    acrylic.noise_opacity = 0.0225F;
    acrylic.saturation = 1.25F;

    float acrylic_u[36]{};
    EG_REQUIRE(progpu_native_effect_graph_pack_acrylic_uniforms(&acrylic, 800U, 600U, acrylic_u) == PROGPU_NATIVE_STATUS_SUCCESS);
    EG_REQUIRE(acrylic_u[0] == 800.0F && acrylic_u[1] == 600.0F);
    EG_REQUIRE(acrylic_u[24] == 1.25F && acrylic_u[25] == 0.0F && acrylic_u[26] == 0.0F);

    // NaN blur_radius must be rejected.
    acrylic.blur_radius = std::numeric_limits<float>::quiet_NaN();
    EG_REQUIRE(progpu_native_effect_graph_pack_acrylic_uniforms(&acrylic, 800U, 600U, acrylic_u) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // 2. MicaAlt preset packing
    progpu_native_effect_graph_mica_desc mica{};
    mica.struct_size = sizeof(mica);
    mica.blur_iterations = 1U;
    mica.is_alt = 1U;
    mica.use_fallback = 1U;
    mica.target_format = PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA8_UNORM;
    mica.tint_color[3] = 0.55F;
    mica.luminosity_color[3] = 0.76F;
    mica.fallback_color[3] = 1.0F;
    mica.blur_radius = 24.0F;
    mica.tint_opacity = 1.0F;
    mica.luminosity_opacity = 1.0F;
    mica.saturation = 0.85F;

    float mica_u[36]{};
    EG_REQUIRE(progpu_native_effect_graph_pack_mica_uniforms(&mica, 1920U, 1080U, mica_u) == PROGPU_NATIVE_STATUS_SUCCESS);
    EG_REQUIRE(mica_u[25] == 1.0F && mica_u[26] == 2.0F); // fallback=1, MicaAlt=2

    // 3. Liquid Glass preset packing (MergedSdf + ReduceTransparency + IncreaseContrast + opacity == 0.0)
    progpu_native_effect_graph_liquid_glass_desc glass{};
    glass.struct_size = sizeof(glass);
    glass.blur_iterations = 2U;
    glass.shape_kind = PROGPU_NATIVE_EFFECT_GRAPH_GLASS_MERGED_SDF;
    glass.secondary_rect_count = 2U;
    glass.reduce_transparency = 1U;
    glass.increase_contrast = 1U;
    glass.dark_mode = 1U;
    glass.target_format = PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA16_FLOAT;
    glass.tint_color[0] = 0.9F;
    glass.tint_color[1] = 0.95F;
    glass.tint_color[2] = 1.0F;
    glass.tint_color[3] = 0.18F;
    glass.fallback_color[0] = 0.15F;
    glass.fallback_color[1] = 0.16F;
    glass.fallback_color[2] = 0.18F;
    glass.fallback_color[3] = 1.0F;
    glass.corner_radii[0] = 22.0F;
    glass.corner_radii[1] = 22.0F;
    glass.corner_radii[2] = 22.0F;
    glass.corner_radii[3] = 22.0F;
    glass.secondary_rects[0][0] = 0.35F;
    glass.secondary_rects[0][1] = 0.5F;
    glass.secondary_rects[0][2] = 0.15F;
    glass.secondary_rects[0][3] = 0.25F;
    glass.blur_radius = 14.0F;
    glass.refraction_strength = 0.72F;
    glass.chromatic_dispersion = 0.25F;
    glass.fresnel_intensity = 0.9F;
    glass.specular_intensity = 0.95F;
    glass.specular_angle_rad = -1.1F;
    glass.vibrancy = 1.3F;
    glass.merge_smoothness = 20.0F;
    glass.secondary_corner_radius = 14.0F;
    glass.opacity = 1.0F;
    glass.rim_thickness = 18.0F;
    glass.ior = 1.48F;

    float glass_u[44]{};
    EG_REQUIRE(progpu_native_effect_graph_pack_liquid_glass_uniforms(&glass, 640U, 360U, glass_u) == PROGPU_NATIVE_STATUS_SUCCESS);
    EG_REQUIRE(glass_u[16] == 0.72F && glass_u[17] == 0.25F);
    EG_REQUIRE(glass_u[23] == 2.0F); // MergedSdf
    EG_REQUIRE(glass_u[24] == 1.0F && glass_u[25] == 1.0F && glass_u[26] == 1.0F && glass_u[27] == 2.0F);
    EG_REQUIRE(glass_u[41] == 1.0F && glass_u[43] == 1.48F);

    // Explicit opacity == 0.0 must remain 0.0 (never snap to 1.0); negative sentinel defaults to 1.0.
    glass.opacity = 0.0F;
    EG_REQUIRE(progpu_native_effect_graph_pack_liquid_glass_uniforms(&glass, 640U, 360U, glass_u) == PROGPU_NATIVE_STATUS_SUCCESS);
    EG_REQUIRE(glass_u[41] == 0.0F);
    glass.opacity = -1.0F;
    EG_REQUIRE(progpu_native_effect_graph_pack_liquid_glass_uniforms(&glass, 640U, 360U, glass_u) == PROGPU_NATIVE_STATUS_SUCCESS);
    EG_REQUIRE(glass_u[41] == 1.0F);

    // Reject > 3 secondary glass rects.
    glass.secondary_rect_count = 4U;
    EG_REQUIRE(progpu_native_effect_graph_pack_liquid_glass_uniforms(&glass, 640U, 360U, glass_u) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // 4. Transition preset packing
    progpu_native_effect_graph_transition_desc tr{};
    tr.struct_size = sizeof(tr);
    tr.kind = PROGPU_NATIVE_EFFECT_GRAPH_TRANSITION_BLUR_CROSSFADE;
    tr.stochastic_dissolve = 0U;
    tr.target_format = PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA8_UNORM;
    tr.progress = 0.42F;
    tr.smoothness = 0.1F;
    tr.angle_rad = 0.785F;
    tr.blur_strength = 16.0F;

    float tr_u[8]{};
    EG_REQUIRE(progpu_native_effect_graph_pack_transition_uniforms(&tr, 1280U, 720U, tr_u) == PROGPU_NATIVE_STATUS_SUCCESS);
    EG_REQUIRE(tr_u[0] == 3.0F && tr_u[1] == 0.42F && tr_u[4] == 16.0F && tr_u[6] == 1280.0F && tr_u[7] == 720.0F);

    // Reject invalid transition kind.
    tr.kind = 9U;
    EG_REQUIRE(progpu_native_effect_graph_pack_transition_uniforms(&tr, 1280U, 720U, tr_u) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    return true;
}

} // namespace

int main() {
    if (!test_abi_struct_invariants()) return 1;
    if (!test_descriptor_validation()) return 1;
    if (!test_kawase_slot_pooling_schedule()) return 1;
    if (!test_preset_uniform_packing_and_validation()) return 1;
    std::cout << "progpu_native_effect_graph_tests: ALL PASSED\n";
    return 0;
}
