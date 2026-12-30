#pragma once

#include "progpu_native_gpu_records.hpp"

#include <cstdint>
#include <limits>

// The fragment program of an analytic draw: the general vector program, the
// solid-box program (every primitive a solid-brush fill of a box or circular
// rounded box), the opaque program (every primitive an opaque solid rectangle
// on framebuffer pixel boundaries, drawn without blending), or the gradient-box
// program (every primitive a solid or linear/radial/conical/sweep gradient fill
// of a box or circular rounded box).
enum class semantic_analytic_family : std::uint32_t {
    general = 0U,
    solid_box = 1U,
    opaque = 2U,
    gradient_box = 3U,
};

struct semantic_analytic_draw {
    std::uint64_t vertex_offset_bytes = 0U;
    std::uint64_t index_offset_bytes = 0U;
    std::uint32_t vertex_count = 0U;
    std::uint32_t index_count = 0U;
    semantic_analytic_family family = semantic_analytic_family::general;

    bool operator==(const semantic_analytic_draw&) const = default;
};

inline bool try_merge_semantic_analytic_draw(
    semantic_analytic_draw& retained,
    const semantic_analytic_draw& next) noexcept {
    constexpr std::uint64_t vertex_stride =
        sizeof(progpu::native::vector_vertex);
    constexpr std::uint64_t index_stride = sizeof(std::uint32_t);
    if (retained.family != next.family ||
        retained.vertex_count == 0U || retained.index_count == 0U ||
        next.vertex_count == 0U || next.index_count == 0U ||
        retained.vertex_count >
            std::numeric_limits<std::uint32_t>::max() - next.vertex_count ||
        retained.index_count >
            std::numeric_limits<std::uint32_t>::max() - next.index_count ||
        retained.vertex_offset_bytes +
                static_cast<std::uint64_t>(retained.vertex_count) *
                    vertex_stride !=
            next.vertex_offset_bytes ||
        retained.index_offset_bytes +
                static_cast<std::uint64_t>(retained.index_count) *
                    index_stride !=
            next.index_offset_bytes) {
        return false;
    }
    retained.vertex_count += next.vertex_count;
    retained.index_count += next.index_count;
    return true;
}

struct semantic_path_draw {
    std::uint32_t first_index = 0U;
    std::uint32_t index_count = 0U;
    bool solid_only = false;
};

inline bool try_merge_semantic_path_draw(
    semantic_path_draw& retained,
    const semantic_path_draw& next) noexcept {
    if (retained.solid_only != next.solid_only ||
        retained.index_count == 0U || next.index_count == 0U ||
        retained.index_count >
            std::numeric_limits<std::uint32_t>::max() - next.index_count ||
        retained.first_index + retained.index_count != next.first_index) {
        return false;
    }
    retained.index_count += next.index_count;
    return true;
}

struct semantic_glyph_draw {
    std::uint32_t first_instance = 0U;
    std::uint32_t instance_count = 0U;
    std::uint32_t paint_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    bool uses_inline_clip = false;
    bool has_inline_scissor = false;
    bool uses_upright_fast = false;
    bool has_bounds = false;
    std::uint32_t scissor_x = 0U;
    std::uint32_t scissor_y = 0U;
    std::uint32_t scissor_width = 0U;
    std::uint32_t scissor_height = 0U;
    float bounds_min[2]{0.0F, 0.0F};
    float bounds_max[2]{0.0F, 0.0F};

    bool operator==(const semantic_glyph_draw&) const = default;
};

inline bool try_merge_semantic_glyph_draw(
    semantic_glyph_draw& retained,
    const semantic_glyph_draw& next) noexcept {
    if (retained.paint_index != next.paint_index ||
        retained.uses_inline_clip != next.uses_inline_clip ||
        retained.uses_upright_fast != next.uses_upright_fast ||
        retained.instance_count == 0U || next.instance_count == 0U ||
        retained.instance_count >
            std::numeric_limits<std::uint32_t>::max() - next.instance_count ||
        retained.first_instance + retained.instance_count !=
            next.first_instance) {
        return false;
    }
    retained.instance_count += next.instance_count;
    return true;
}

struct semantic_solid_box_draw {
    std::uint32_t first_instance = 0U;
    std::uint32_t instance_count = 0U;
    bool opaque = false;
    float bounds_min[2]{};
    float bounds_max[2]{};
    bool ui_batch = false;

    bool operator==(const semantic_solid_box_draw&) const = default;
};

inline bool try_merge_semantic_solid_box_draw(
    semantic_solid_box_draw& retained,
    const semantic_solid_box_draw& next) noexcept {
    if (retained.opaque != next.opaque ||
        retained.instance_count == 0U || next.instance_count == 0U ||
        retained.instance_count >
            std::numeric_limits<std::uint32_t>::max() - next.instance_count ||
        retained.first_instance + retained.instance_count !=
            next.first_instance) {
        return false;
    }
    retained.instance_count += next.instance_count;
    return true;
}

struct semantic_stroke_draw {
    std::uint32_t first_instance = 0U;
    std::uint32_t instance_count = 0U;
    float bounds_min[2]{};
    float bounds_max[2]{};

    bool operator==(const semantic_stroke_draw&) const = default;
};

inline bool try_merge_semantic_stroke_draw(
    semantic_stroke_draw& retained,
    const semantic_stroke_draw& next) noexcept {
    if (retained.instance_count == 0U || next.instance_count == 0U ||
        retained.instance_count >
            std::numeric_limits<std::uint32_t>::max() - next.instance_count ||
        retained.first_instance + retained.instance_count !=
            next.first_instance) {
        return false;
    }
    retained.instance_count += next.instance_count;
    return true;
}

struct semantic_monotone_area_draw {
    std::uint32_t first_instance = 0U;
    std::uint32_t instance_count = 0U;
    float bounds_min[2]{};
    float bounds_max[2]{};

    bool operator==(const semantic_monotone_area_draw&) const = default;
};

inline bool try_merge_semantic_monotone_area_draw(
    semantic_monotone_area_draw& retained,
    const semantic_monotone_area_draw& next) noexcept {
    if (retained.instance_count == 0U || next.instance_count == 0U ||
        retained.instance_count >
            std::numeric_limits<std::uint32_t>::max() - next.instance_count ||
        retained.first_instance + retained.instance_count !=
            next.first_instance) {
        return false;
    }
    retained.instance_count += next.instance_count;
    return true;
}
