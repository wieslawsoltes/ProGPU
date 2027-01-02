#pragma once

#include "progpu_native.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace progpu::native::slug {

inline constexpr std::uint32_t kCubicRootSteps = 8U;
inline constexpr std::uint32_t kFlagOpticalStemBoost = 1U;

// Exact WGSL layout structs verified by static_assert against SlugGlyph.wgsl.

struct SlugUniforms {
    float view_projection[16] = {};
    float viewport_size[2] = {0.0F, 0.0F};
    float dpi_scale = 1.0F;
    std::uint32_t instance_count = 0U;
    std::uint32_t target_width = 0U;
    std::uint32_t target_height = 0U;
    std::uint32_t flags = 0U;
    std::uint32_t pad0 = 0U;
};
static_assert(sizeof(SlugUniforms) == 96U, "SlugUniforms WGSL size mismatch");

static_assert(sizeof(progpu_native_slug_curve) == 64U,
    "SlugCurve WGSL size mismatch");

struct SlugBand {
    std::uint32_t curve_offset = 0U;
    std::uint32_t curve_count = 0U;
};
static_assert(sizeof(SlugBand) == 8U, "SlugBand WGSL size mismatch");

struct SlugGlyphHeader {
    float bounds_min[2] = {0.0F, 0.0F};
    float bounds_max[2] = {0.0F, 0.0F};
    std::uint32_t h_band_offset = 0U;
    std::uint32_t h_band_count = 0U;
    std::uint32_t v_band_offset = 0U;
    std::uint32_t v_band_count = 0U;
    std::uint32_t curve_offset = 0U;
    std::uint32_t curve_count = 0U;
    std::uint32_t fill_rule = 0U;
    std::uint32_t flags = 0U;
};
static_assert(sizeof(SlugGlyphHeader) == 48U, "SlugGlyphHeader WGSL size mismatch");

struct SlugGlyphInstanceGpu {
    float transform[16] = {};
    float inv_transform[16] = {};
    float color[4] = {};
    float bounds_min[2] = {};
    float bounds_max[2] = {};
    std::uint32_t glyph_index = 0U;
    std::uint32_t sample_mode = 0U;
    std::uint32_t flags = 0U;
    std::uint32_t clip_enabled = 0U;
    float clip_rect[4] = {};
    float extra[4] = {};
};
static_assert(sizeof(SlugGlyphInstanceGpu) == 208U, "SlugGlyphInstance WGSL size mismatch");

static_assert(sizeof(progpu_native_slug_instance_desc) == 128U,
    "NativeSlugInstanceDesc size mismatch");

// Resolution-independent glyph curve & H/V spatial band cache.
// Built once per unique glyph; zoom/pan/3D transforms reuse cached curves with zero re-upload.
struct GlyphCache {
    std::vector<SlugGlyphHeader> headers;
    std::vector<SlugBand> bands;
    std::vector<std::uint32_t> band_indices;
    std::vector<progpu_native_slug_curve> curves;
    std::uint32_t generation = 0U;

    std::uint32_t add_glyph(
        const progpu_native_slug_curve* raw_curves,
        std::uint32_t curve_count,
        std::uint32_t fill_rule);
};

progpu_native_status resolve_execution_path(
    std::uint32_t preference,
    bool compute_supported,
    std::uint32_t* out_path) noexcept;

void compute_planar_inverse_homography(
    const float clip_from_local[16],
    float out_inv[16]) noexcept;

void mat4_mul_col_major(
    const float a[16],
    const float b[16],
    float out[16]) noexcept;

void render_scalar(
    const GlyphCache& cache,
    const SlugGlyphInstanceGpu* instances,
    std::uint32_t instance_count,
    std::uint32_t width,
    std::uint32_t height,
    const float clear_color[4],
    std::uint32_t* out_rgba);

void render_simd(
    const GlyphCache& cache,
    const SlugGlyphInstanceGpu* instances,
    std::uint32_t instance_count,
    std::uint32_t width,
    std::uint32_t height,
    const float clear_color[4],
    std::uint32_t* out_rgba);

}  // namespace progpu::native::slug
