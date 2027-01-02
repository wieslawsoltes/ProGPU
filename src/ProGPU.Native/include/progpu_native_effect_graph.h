#pragma once

#include "progpu_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/*
 * Unified WGSL Effect Graph native runtime: compiles a multi-pass DAG of WGSL fragment passes
 * (from ProGPU.Transpiler, FerroUI, or built-in Acrylic/Mica/LiquidGlass/Transition presets),
 * pools intermediate textures (RGBA8Unorm, BGRA8Unorm, RGBA16Float), updates per-pass uniforms
 * dynamically with zero pipeline rebuilds, and executes the entire graph inside a SINGLE
 * WGPUCommandEncoder submission.
 *
 * The object belongs to the owner thread of its engine and must be destroyed before the engine.
 */
typedef struct progpu_native_effect_graph progpu_native_effect_graph;

enum {
    PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASSES = 64U,
    PROGPU_NATIVE_EFFECT_GRAPH_MAX_EXTRA_INPUTS = 8U,
    PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASS_INPUTS = 9U,
    PROGPU_NATIVE_EFFECT_GRAPH_MAX_SLOTS = 32U,
    PROGPU_NATIVE_EFFECT_GRAPH_MAX_UNIFORM_BYTES = 65536U,
    PROGPU_NATIVE_EFFECT_GRAPH_MAX_DOWNSAMPLE_SHIFT = 6U
};

#define PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL UINT32_C(0xFFFFFFFF)

typedef enum progpu_native_effect_graph_sampler_mode {
    PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_CLAMP = 0,
    PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_REPEAT = 1,
    PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_LINEAR_MIRROR = 2,
    PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_NEAREST_CLAMP = 3,
    PROGPU_NATIVE_EFFECT_GRAPH_SAMPLER_NEAREST_REPEAT = 4
} progpu_native_effect_graph_sampler_mode;

typedef enum progpu_native_effect_graph_format {
    PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA8_UNORM = 0,
    PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_BGRA8_UNORM = 1,
    PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA16_FLOAT = 2
} progpu_native_effect_graph_format;

typedef enum progpu_native_effect_graph_input_source {
    PROGPU_NATIVE_EFFECT_GRAPH_INPUT_NONE = 0,
    PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CONTENT = 1,
    PROGPU_NATIVE_EFFECT_GRAPH_INPUT_BACKDROP = 2,
    PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CHILD_IMAGE = 3,
    PROGPU_NATIVE_EFFECT_GRAPH_INPUT_INTERMEDIATE_SLOT = 4,
    PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_LUMA = 5,
    PROGPU_NATIVE_EFFECT_GRAPH_INPUT_PLANAR_CHROMA = 6
} progpu_native_effect_graph_input_source;

typedef enum progpu_native_effect_graph_transition_kind {
    PROGPU_NATIVE_EFFECT_GRAPH_TRANSITION_DISSOLVE = 0,
    PROGPU_NATIVE_EFFECT_GRAPH_TRANSITION_MASK = 1,
    PROGPU_NATIVE_EFFECT_GRAPH_TRANSITION_WIPE = 2,
    PROGPU_NATIVE_EFFECT_GRAPH_TRANSITION_BLUR_CROSSFADE = 3
} progpu_native_effect_graph_transition_kind;

typedef enum progpu_native_effect_graph_glass_shape {
    PROGPU_NATIVE_EFFECT_GRAPH_GLASS_ROUNDED_RECT = 0,
    PROGPU_NATIVE_EFFECT_GRAPH_GLASS_CAPSULE = 1,
    PROGPU_NATIVE_EFFECT_GRAPH_GLASS_MERGED_SDF = 2
} progpu_native_effect_graph_glass_shape;

typedef struct progpu_native_effect_graph_input_binding {
    uint32_t source_kind;
    uint32_t slot_index;
} progpu_native_effect_graph_input_binding;

/*
 * Descriptor for a single compiled WGSL fullscreen-triangle render pass in group(0):
 *   @binding(0) var<uniform> u_pass: ... (uniform_size bytes, multiple of 16, >= 16)
 *   @binding(1) var u_sampler: sampler (selected by sampler_mode)
 *   @binding(2) var u_tex0: texture_2d<f32> (inputs[0])
 *   @binding(3..10) var u_texK: texture_2d<f32> (inputs[1..input_count-1])
 */
typedef struct progpu_native_effect_graph_pass_desc {
    uint32_t struct_size;
    uint32_t uniform_size;
    const char* wgsl;
    size_t wgsl_size;
    const char* vertex_entry;
    const char* fragment_entry;
    const void* initial_uniforms;
    uint32_t sampler_mode;
    uint32_t input_count;
    progpu_native_effect_graph_input_binding inputs[PROGPU_NATIVE_EFFECT_GRAPH_MAX_PASS_INPUTS];
    uint32_t output_slot;
    uint32_t downsample_shift;
    uint32_t target_format;
    uint32_t reserved;
} progpu_native_effect_graph_pass_desc;

typedef struct progpu_native_effect_graph_desc {
    uint32_t struct_size;
    uint32_t pass_count;
    uint32_t intermediate_slot_count;
    uint32_t reserved;
    uint64_t structural_hash;
    const progpu_native_effect_graph_pass_desc* passes;
} progpu_native_effect_graph_desc;

typedef struct progpu_native_effect_graph_execute_params {
    uint32_t struct_size;
    uint32_t width;
    uint32_t height;
    uint32_t child_view_count;
    uintptr_t content_view;
    uintptr_t backdrop_view;
    uintptr_t output_view;
    const uintptr_t* child_views;
    /* Optional v2 planar video inputs (accepted when struct_size >= sizeof(*params)). */
    uintptr_t planar_luma_view;
    uintptr_t planar_chroma_view;
} progpu_native_effect_graph_execute_params;

/* Built-in WinUI Acrylic material preset (Dual-Kawase pyramid + single fused Acrylic pass). */
typedef struct progpu_native_effect_graph_acrylic_desc {
    uint32_t struct_size;
    uint32_t blur_iterations;
    uint32_t use_fallback;
    uint32_t target_format;
    float tint_color[4];
    float luminosity_color[4];
    float fallback_color[4];
    float noise_color[4];
    float corner_radii[4];
    float blur_radius;
    float tint_opacity;
    float luminosity_opacity;
    float material_opacity;
    float noise_opacity;
    float saturation;
    float noise_origin_x;
    float noise_origin_y;
} progpu_native_effect_graph_acrylic_desc;

/* Built-in WinUI Mica / MicaAlt material preset (subtle Dual-Kawase blur + fused Mica pass). */
typedef struct progpu_native_effect_graph_mica_desc {
    uint32_t struct_size;
    uint32_t blur_iterations;
    uint32_t is_alt;
    uint32_t use_fallback;
    uint32_t target_format;
    uint32_t reserved;
    float tint_color[4];
    float luminosity_color[4];
    float fallback_color[4];
    float blur_radius;
    float tint_opacity;
    float luminosity_opacity;
    float saturation;
} progpu_native_effect_graph_mica_desc;

/* Built-in macOS 26 Liquid Glass preset (Dual-Kawase pyramid + fused SDF/Snell/dispersion/Fresnel pass). */
typedef struct progpu_native_effect_graph_liquid_glass_desc {
    uint32_t struct_size;
    uint32_t blur_iterations;
    uint32_t shape_kind;
    uint32_t secondary_rect_count;
    uint32_t reduce_transparency;
    uint32_t increase_contrast;
    uint32_t dark_mode;
    uint32_t target_format;
    float tint_color[4];
    float fallback_color[4];
    float corner_radii[4];
    float secondary_rects[3][4];
    float blur_radius;
    float refraction_strength;
    float chromatic_dispersion;
    float fresnel_intensity;
    float specular_intensity;
    float specular_angle_rad;
    float vibrancy;
    float merge_smoothness;
    float secondary_corner_radius;
    float opacity;
    float rim_thickness;
    float ior;
} progpu_native_effect_graph_liquid_glass_desc;

/* Built-in animated shader transition preset (Dissolve, Mask, Wipe, BlurCrossFade). */
typedef struct progpu_native_effect_graph_transition_desc {
    uint32_t struct_size;
    uint32_t kind;
    uint32_t stochastic_dissolve;
    uint32_t target_format;
    float progress;
    float smoothness;
    float angle_rad;
    float blur_strength;
} progpu_native_effect_graph_transition_desc;

/* Validates a graph descriptor on the CPU without requiring a GPU device. */
PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_validate_desc(
    const progpu_native_effect_graph_desc* desc);

/* Computes the minimal pooled intermediate slot count for a Dual-Kawase blur pyramid followed by a material pass. */
PROGPU_NATIVE_API uint32_t progpu_native_effect_graph_compute_kawase_slot_count(
    uint32_t blur_iterations,
    uint32_t has_post_material_pass);

/* Validates and packs preset uniform blocks (CPU-side, testable without a GPU device). */
PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_pack_acrylic_uniforms(
    const progpu_native_effect_graph_acrylic_desc* desc,
    uint32_t viewport_width,
    uint32_t viewport_height,
    float out_uniforms[36]);

PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_pack_mica_uniforms(
    const progpu_native_effect_graph_mica_desc* desc,
    uint32_t viewport_width,
    uint32_t viewport_height,
    float out_uniforms[36]);

PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_pack_liquid_glass_uniforms(
    const progpu_native_effect_graph_liquid_glass_desc* desc,
    uint32_t viewport_width,
    uint32_t viewport_height,
    float out_uniforms[44]);

PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_pack_transition_uniforms(
    const progpu_native_effect_graph_transition_desc* desc,
    uint32_t viewport_width,
    uint32_t viewport_height,
    float out_uniforms[8]);

/* Core multi-pass effect graph lifecycle and single-command-encoder execution. */
PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_create(
    progpu_native_engine* engine,
    const progpu_native_effect_graph_desc* desc,
    progpu_native_effect_graph** out_graph);

PROGPU_NATIVE_API void progpu_native_effect_graph_destroy(
    progpu_native_effect_graph* graph);

/* Updates a pass's dynamic uniform buffer without rebuilding any shader or render pipeline. */
PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_update_pass_uniforms(
    progpu_native_effect_graph* graph,
    uint32_t pass_index,
    const void* uniform_data,
    size_t uniform_size);

/* Executes all passes in the graph inside a SINGLE WGPUCommandEncoder submission. */
PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_execute(
    progpu_native_effect_graph* graph,
    const progpu_native_effect_graph_execute_params* params);

PROGPU_NATIVE_API uint32_t progpu_native_effect_graph_get_pass_count(
    const progpu_native_effect_graph* graph);

PROGPU_NATIVE_API uint64_t progpu_native_effect_graph_get_structural_hash(
    const progpu_native_effect_graph* graph);

/* Built-in material and transition preset constructors. */
PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_create_acrylic(
    progpu_native_engine* engine,
    const progpu_native_effect_graph_acrylic_desc* desc,
    progpu_native_effect_graph** out_graph);

PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_create_mica(
    progpu_native_engine* engine,
    const progpu_native_effect_graph_mica_desc* desc,
    progpu_native_effect_graph** out_graph);

PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_create_liquid_glass(
    progpu_native_engine* engine,
    const progpu_native_effect_graph_liquid_glass_desc* desc,
    progpu_native_effect_graph** out_graph);

PROGPU_NATIVE_API progpu_native_status progpu_native_effect_graph_create_transition(
    progpu_native_engine* engine,
    const progpu_native_effect_graph_transition_desc* desc,
    progpu_native_effect_graph** out_graph);

#ifdef __cplusplus
}
#endif
