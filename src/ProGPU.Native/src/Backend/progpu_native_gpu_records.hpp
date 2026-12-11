#pragma once

#include "progpu_native.h"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>

namespace progpu::native {

inline constexpr std::uint64_t initial_vertex_buffer_size = 64U * 1024U;
inline constexpr std::uint64_t initial_index_buffer_size = 16U * 1024U;
inline constexpr std::uint64_t initial_brush_buffer_size = 64U * 256U;
inline constexpr std::uint64_t gpu_brush_size = 256U;
inline constexpr float antialias_padding_pixels = 1.5F;
inline constexpr std::uint32_t native_initial_atlas_size = 1024U;
inline constexpr std::uint32_t native_max_atlas_size = 4096U;
inline constexpr std::uint32_t path_padding = 4U;
inline constexpr std::uint32_t webgpu_copy_row_alignment = 256U;
// WebGPU exposes a 256-byte row-pitch rule, while D3D12 placed texture
// footprints additionally require the source offset to be 512-byte aligned.
// Using the stricter portable placement alignment keeps buffer-to-atlas copies
// valid on native D3D12 drivers and translation layers.
inline constexpr std::uint32_t webgpu_copy_offset_alignment = 512U;
inline constexpr std::uint32_t path_maximum_sample_grid = 8U;
inline constexpr std::uint32_t path_maximum_sample_count =
    path_maximum_sample_grid * path_maximum_sample_grid;
inline constexpr std::uint32_t path_sample_mask_word_count = 2U;

static_assert(
    webgpu_copy_offset_alignment % webgpu_copy_row_alignment == 0U);

enum class layer_family : std::uint32_t {
    solid = 1U,
    analytic = 2U,
    geometry = 3U,
    path = 4U,
    glyph = 5U,
    image = 6U
};

struct gpu_uniforms {
    float projection[16];
    float model_view_projection[16];
    float view[16];
    float canvas_size[2];
    float dpi_scale;
    float pad0;
    float render_origin[2];
    float pad1[2];
};

struct gpu_mask_sampling_uniforms {
    float coordinate0[4];
    float coordinate1[4];
    float bounds[4];
    float corner_radii_x[4];
    float corner_radii_y[4];
    float options[4];
};

struct gpu_mask_chain_uniforms {
    gpu_mask_sampling_uniforms masks[3];
};

struct gpu_drop_shadow_params {
    float offset[2];
    float padding[2];
    float color[4];
};

struct gpu_group_blend_uniforms {
    float backdrop[4];
    std::uint32_t blend_mode;
    std::uint32_t padding[3];
};

struct gpu_advanced_blend_sampling_uniforms {
    float source_origin[2];
    float source_extent[2];
    std::uint32_t blend_mode;
    std::uint32_t operation_kind;
    std::uint32_t raster_operation_code;
    std::uint32_t pattern_kind;
    float pattern_color[4];
    float pattern_background_color[4];
    float pattern_origin[2];
    std::uint32_t pattern_mask_low;
    std::uint32_t pattern_mask_high;
    std::uint32_t pattern_flags;
    std::uint32_t padding;
    float pattern_texture_extent[2];
};

static_assert(sizeof(gpu_advanced_blend_sampling_uniforms) == 96U);
static_assert(offsetof(gpu_advanced_blend_sampling_uniforms, operation_kind) == 20U);
static_assert(offsetof(gpu_advanced_blend_sampling_uniforms, pattern_color) == 32U);
static_assert(offsetof(gpu_advanced_blend_sampling_uniforms, pattern_texture_extent) == 88U);

struct gpu_gaussian_blur_params {
    float sigma;
    std::uint32_t radius;
    std::uint32_t kernel_type;
    std::uint32_t padding1;
};

struct gpu_path_uniforms {
    float x_start;
    float y_start;
    float scale_x;
    float scale_y;
    std::uint32_t path_index;
    std::uint32_t output_offset_words;
    std::uint32_t output_row_words;
    std::uint32_t width;
    std::uint32_t height;
    std::uint32_t sample_grid;
    std::uint32_t path_index_b;
    std::uint32_t path_op_kind;
};

struct gpu_path_coverage_combine_uniforms {
    std::uint32_t source_offset_words;
    std::uint32_t source_stride_words;
    std::uint32_t source_count;
    std::uint32_t program_index;
    std::uint32_t program_count;
    std::uint32_t destination_offset_words;
    std::uint32_t destination_row_words;
    std::uint32_t width;
    std::uint32_t height;
    std::uint32_t sample_grid;
};

struct gpu_path_record {
    std::uint32_t start_segment;
    std::uint32_t segment_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    std::uint32_t fill_rule;
    std::uint32_t pad1;
};

struct native_path_raster {
    std::uint32_t atlas_x;
    std::uint32_t atlas_y;
    std::uint32_t width;
    std::uint32_t height;
    std::uint32_t output_offset;
    std::uint32_t output_bytes_per_row;
    float scale_x;
    float scale_y;
    float raster_min_x;
    float raster_min_y;
    float subpixel_x;
    float subpixel_y;
};

struct gpu_clip_vertex {
    float position[2];
    float atlas_uv[2];
};

struct gpu_clip_compose_uniforms {
    std::uint32_t operation;
    std::uint32_t first;
    std::uint32_t width;
    std::uint32_t height;
    std::int32_t pixel_mapping[4]{};
};

struct native_path_cache_key {
    std::size_t segment_offset;
    std::size_t segment_count;
    std::size_t boolean_node_offset;
    std::size_t boolean_node_count;
    std::uint32_t min_x;
    std::uint32_t min_y;
    std::uint32_t max_x;
    std::uint32_t max_y;
    std::uint32_t scale;
    std::uint32_t subpixel_x;
    std::uint32_t subpixel_y;
    std::uint32_t fill_rule;
    std::uint32_t sample_grid;

    bool operator==(const native_path_cache_key&) const = default;
};

struct native_path_cache_key_hash {
    std::size_t operator()(const native_path_cache_key& key) const noexcept {
        std::uint64_t hash = 14695981039346656037ULL;
        const auto mix = [&hash](std::uint64_t value) {
            for (std::uint32_t byte = 0U; byte < 8U; ++byte) {
                hash = (hash ^ static_cast<std::uint8_t>(value)) *
                    1099511628211ULL;
                value >>= 8U;
            }
        };
        mix(key.segment_offset);
        mix(key.segment_count);
        mix(key.boolean_node_offset);
        mix(key.boolean_node_count);
        mix(key.min_x);
        mix(key.min_y);
        mix(key.max_x);
        mix(key.max_y);
        mix(key.scale);
        mix(key.subpixel_x);
        mix(key.subpixel_y);
        mix(key.fill_rule);
        mix(key.sample_grid);
        return static_cast<std::size_t>(hash);
    }
};

struct gpu_glyph_record {
    std::uint32_t start_segment;
    std::uint32_t segment_count;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    std::uint32_t pad0;
    std::uint32_t pad1;
};

struct gpu_glyph_uniforms {
    float x_start;
    float y_start;
    float scale;
    std::uint32_t glyph_index;
    std::uint32_t output_offset_words;
    std::uint32_t output_row_words;
    std::uint32_t width;
    std::uint32_t height;
    float subpixel_x;
    float atlas_x;
    float atlas_y;
    float pad2;
};

[[nodiscard]] inline std::uint16_t pack_f16(float value) noexcept {
    if (!std::isfinite(value)) {
        return 0U;
    }
    const float clamped = std::clamp(value, -65504.0F, 65504.0F);
    const std::uint32_t bits = std::bit_cast<std::uint32_t>(clamped);
    const std::uint32_t sign = (bits >> 16U) & 0x8000U;
    const std::int32_t exp = static_cast<std::int32_t>((bits >> 23U) & 0xFFU) - 127;
    std::uint32_t mant = bits & 0x007FFFFFU;
    if (exp < -24) {
        return static_cast<std::uint16_t>(sign);
    }
    if (exp < -14) {
        // Subnormal binary16.
        const std::uint32_t shift = static_cast<std::uint32_t>(-14 - exp);
        mant |= 0x00800000U;
        const std::uint32_t half_mant = mant >> (shift + 13U);
        const std::uint32_t round_bit = (mant >> (shift + 12U)) & 1U;
        return static_cast<std::uint16_t>(sign | (half_mant + round_bit));
    }
    const std::uint32_t h_exp = static_cast<std::uint32_t>(exp + 15);
    // Round to nearest even.
    const std::uint32_t round_bits = mant & 0x1FFFU;
    std::uint32_t h_mant = mant >> 13U;
    if (round_bits > 0x1000U || (round_bits == 0x1000U && (h_mant & 1U) != 0U)) {
        ++h_mant;
        if (h_mant == 0x0400U) {
            return static_cast<std::uint16_t>(sign | ((h_exp + 1U) << 10U));
        }
    }
    return static_cast<std::uint16_t>(sign | (h_exp << 10U) | h_mant);
}

[[nodiscard]] inline std::uint32_t pack_2x16_float(float lo, float hi) noexcept {
    return static_cast<std::uint32_t>(pack_f16(lo)) |
        (static_cast<std::uint32_t>(pack_f16(hi)) << 16U);
}

[[nodiscard]] inline float unpack_f16(std::uint16_t h) noexcept {
    const std::uint32_t sign = (static_cast<std::uint32_t>(h) & 0x8000U) << 16U;
    const std::uint32_t exp = (static_cast<std::uint32_t>(h) >> 10U) & 0x1FU;
    const std::uint32_t mant = static_cast<std::uint32_t>(h) & 0x03FFU;
    if (exp == 0U) {
        if (mant == 0U) {
            return std::bit_cast<float>(sign);
        }
        float v = std::ldexp(static_cast<float>(mant), -24);
        return sign != 0U ? -v : v;
    }
    if (exp == 31U) {
        return std::bit_cast<float>(sign | 0x7F800000U | (mant << 13U));
    }
    const std::uint32_t f_exp = (exp + 112U) << 23U;
    return std::bit_cast<float>(sign | f_exp | (mant << 13U));
}

[[nodiscard]] inline std::uint32_t pack_rgba8_from_f16(std::uint32_t rg, std::uint32_t ba) noexcept {
    const auto to_u8 = [](std::uint16_t h) noexcept -> std::uint32_t {
        const float v = std::clamp(unpack_f16(h), 0.0F, 1.0F);
        return static_cast<std::uint32_t>(v * 255.0F + 0.5F);
    };
    return to_u8(static_cast<std::uint16_t>(rg & 0xFFFFU)) |
        (to_u8(static_cast<std::uint16_t>(rg >> 16U)) << 8U) |
        (to_u8(static_cast<std::uint16_t>(ba & 0xFFFFU)) << 16U) |
        (to_u8(static_cast<std::uint16_t>(ba >> 16U)) << 24U);
}

struct gpu_solid_box_instance {
    float center_half[4];
    float axes[4];
    std::uint32_t color_rg;
    std::uint32_t color_ba;
    std::uint32_t radii_tltr;
    std::uint32_t radii_brbl;
    float params[3];
    std::uint32_t clip_flags;
};

struct gpu_ui_batch_instance {
    float a0[4];
    std::uint32_t u0;
    std::uint32_t u1;
    std::uint32_t clip_flags;
    std::uint32_t mode;
};
static_assert(sizeof(gpu_ui_batch_instance) == 32U);

struct gpu_stroke_instance {
    float endpoints[4];
    std::uint32_t color_rgba8;
    float half_width;
    std::uint32_t caps_flags;
    std::uint32_t clip_packed;
};

struct gpu_monotone_area_instance {
    float top_segment[4];
    float grad_plane[4];
    std::uint32_t color0_rgba8;
    std::uint32_t color1_rgba8;
    std::uint32_t flags;
    std::uint32_t clip_packed;
};

struct gpu_glyph_instance {
    float snapped_logical_position[2];
    float basis_x[2];
    float basis_y[2];
    float bear_size[4];
    float texture_coordinates[4];
    float color[4];
    float scale_bold_italic_flags[4];
    float brush_index;
    std::uint32_t clip_packed;
};

struct gpu_upright_glyph_instance {
    float pos_xy[2];
    std::uint32_t atlas_xy;
    std::uint32_t atlas_wh;
    std::uint32_t style_packed;
    std::uint32_t color_rgba8;
    std::uint32_t clip_packed;
    std::uint32_t flags;
};
static_assert(sizeof(gpu_upright_glyph_instance) == 32U);

struct native_glyph_raster {
    std::uint32_t atlas_x;
    std::uint32_t atlas_y;
    std::uint32_t width;
    std::uint32_t height;
    std::uint32_t output_offset;
    std::uint32_t output_bytes_per_row;
    float x_start;
    float y_start;
};

static_assert(sizeof(gpu_uniforms) == 224U);
static_assert(sizeof(gpu_mask_sampling_uniforms) == 96U);
static_assert(sizeof(gpu_mask_chain_uniforms) == 288U);
static_assert(sizeof(gpu_drop_shadow_params) == 32U);
static_assert(sizeof(gpu_group_blend_uniforms) == 32U);
static_assert(sizeof(gpu_gaussian_blur_params) == 16U);
static_assert(sizeof(gpu_path_uniforms) == 48U);
static_assert(sizeof(gpu_path_coverage_combine_uniforms) == 40U);
static_assert(sizeof(gpu_path_record) == 32U);
static_assert(sizeof(gpu_path_record) ==
    sizeof(progpu_native_path_segment) - 16U);
static_assert(sizeof(gpu_clip_vertex) == 16U);
static_assert(sizeof(gpu_clip_compose_uniforms) == 32U);
static_assert(sizeof(gpu_glyph_record) == 32U);
static_assert(sizeof(gpu_glyph_uniforms) == 48U);
static_assert(sizeof(gpu_solid_box_instance) == 64U);
static_assert(sizeof(gpu_stroke_instance) == 32U);
static_assert(sizeof(gpu_glyph_instance) == 96U);

[[nodiscard]] constexpr std::uint32_t align_up(
    std::uint32_t value,
    std::uint32_t alignment) noexcept {
    return (value + alignment - 1U) / alignment * alignment;
}

[[nodiscard]] constexpr std::uint64_t align_up_u64(
    std::uint64_t value,
    std::uint64_t alignment) noexcept {
    return (value + alignment - 1U) / alignment * alignment;
}

[[nodiscard]] inline float quantize_subpixel_phase(float value) noexcept {
    value -= std::floor(value);
    const float quantized = std::round(value * 64.0F) / 64.0F;
    return quantized >= 1.0F ? 0.0F : quantized;
}

} // namespace progpu::native
