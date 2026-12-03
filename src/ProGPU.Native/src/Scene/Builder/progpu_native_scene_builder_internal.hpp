#pragma once

#include "progpu_native_scene_builder.hpp"
#include "progpu_native_scene_builder_capacity.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <span>
#include <vector>

namespace progpu::native {

namespace scene_builder_detail {

// Finds the first of a list of records with the content of a new one, without
// visiting the list: an open-addressed table of positions, keyed by a hash of
// the content and checked against the record itself. A frame with thousands of
// distinct brushes would otherwise compare every new brush with every earlier
// one. The table holds positions only (the list holds the content), and it
// keeps its capacity across scenes.
class first_record_index final {
public:
    void clear() noexcept {
        std::fill(slots_.begin(), slots_.end(), slot{});
        count_ = 0U;
    }

    // The position of the first record equal to the one hashed, or none.
    template<typename Same>
    std::uint32_t find(std::uint64_t hash, Same&& same) const noexcept {
        if (slots_.empty()) {
            return none;
        }
        const std::size_t mask = slots_.size() - 1U;
        for (std::size_t at = static_cast<std::size_t>(hash) & mask;; at = (at + 1U) & mask) {
            const slot& value = slots_[at];
            if (value.position_plus_one == 0U) {
                return none;
            }
            if (value.hash == static_cast<std::uint32_t>(hash) && same(value.position_plus_one - 1U)) {
                return value.position_plus_one - 1U;
            }
        }
    }

    // Room for one more position, allocated before the record is appended, so
    // that the insertion that follows cannot fail.
    void reserve_one() {
        if ((count_ + 1U) * 2U <= slots_.size()) {
            return;
        }
        std::vector<slot> grown(std::max<std::size_t>(64U, slots_.size() * 2U));
        const std::size_t mask = grown.size() - 1U;
        for (const slot& value : slots_) {
            if (value.position_plus_one != 0U) {
                std::size_t at = static_cast<std::size_t>(value.hash) & mask;
                while (grown[at].position_plus_one != 0U) {
                    at = (at + 1U) & mask;
                }
                grown[at] = value;
            }
        }
        slots_.swap(grown);
    }

    // Adds a position; the caller found no equal record before it.
    void insert(std::uint64_t hash, std::uint32_t position) noexcept {
        const std::size_t mask = slots_.size() - 1U;
        std::size_t at = static_cast<std::size_t>(hash) & mask;
        while (slots_[at].position_plus_one != 0U) {
            at = (at + 1U) & mask;
        }
        slots_[at] = {static_cast<std::uint32_t>(hash), position + 1U};
        ++count_;
    }

    static constexpr std::uint32_t none = 0xFFFFFFFFU;

private:
    struct slot {
        std::uint32_t hash = 0U;
        std::uint32_t position_plus_one = 0U;
    };
    std::vector<slot> slots_{};
    std::size_t count_ = 0U;
};

// A hash of the words of a record, for first_record_index.
inline std::uint64_t record_words_hash(const void* data, std::size_t size) noexcept {
    std::uint64_t hash = 0x9E3779B97F4A7C15ULL ^ size;
    const auto* bytes = static_cast<const unsigned char*>(data);
    for (std::size_t at = 0U; at + 4U <= size; at += 4U) {
        std::uint32_t word = 0U;
        std::memcpy(&word, bytes + at, sizeof(word));
        hash = (hash ^ word) * 0x100000001B3ULL;
        hash ^= hash >> 29U;
    }
    return hash ^ (hash >> 32U);
}

} // namespace scene_builder_detail

struct semantic_scene_builder::implementation final {
    struct resource_entry final {
        progpu_native_scene_resource record{};
        std::vector<std::byte> payload{};
        std::vector<std::byte> auxiliary{};
        bool brush_table = false;
        bool text_style_table = false;
        bool rgba8_image = false;
        bool bgra8_image = false;
        bool r8_image = false;
        bool picture_image = false;
        bool source_geometry_clip = false;
        std::uint32_t image_width = 0U;
        std::uint32_t image_height = 0U;
        std::uint32_t image_row_bytes = 0U;
        std::uint32_t glyph_outline_count = 0U;
        bool glyph_outline_keys = false;
    };

    struct command_entry final {
        progpu_native_scene_command record{};
        std::vector<std::byte> payload{};
    };

    struct hit_test_owner_boundary final {
        std::size_t first_command{};
        std::optional<std::int32_t> owner;
    };
    std::vector<hit_test_owner_boundary> hit_test_owners{};
    struct glyph_hit_bounds_entry final {
        std::size_t command_index{};
        progpu_native_image_rect local_bounds{};
    };
    // Sparse optional input metadata: do not enlarge every retained draw record.
    std::vector<glyph_hit_bounds_entry> glyph_hit_bounds{};
    struct hit_rectangle_scope final {
        std::size_t first_command{};
        std::size_t last_command{};
        progpu_native_image_rect local_bounds{};
        bool point_only{};
        bool empty_point_region{};
    };
    std::vector<hit_rectangle_scope> hit_rectangle_scopes{};
    struct source_hit_layer final {
        std::size_t command_index{};
        bool changes_frame{};
        progpu_native_affine_2d content_to_parent{};
        std::uint32_t geometry_clip{PROGPU_NATIVE_SCENE_NO_INDEX};
    };
    std::vector<source_hit_layer> source_geometry_hit_layers{};
    struct input_only_range final {
        std::size_t first_command{}, last_command{};
    };
    // Balanced source-only saves remain available to input capture but are not
    // serialized as raster commands. Nested ranges are covered by their parent.
    std::vector<input_only_range> input_only_ranges{};
    std::array<std::size_t, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> input_only_stack{};
    std::vector<input_only_range> render_only_ranges{};
    std::array<std::size_t, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> render_only_stack{};

    std::size_t render_command_count() const noexcept {
        std::size_t count = commands.size(), covered_end = 0U;
        for (const auto& range : input_only_ranges) {
            if (range.first_command < covered_end) continue;
            count -= range.last_command - range.first_command + 1U;
            covered_end = range.last_command + 1U;
        }
        return count;
    }

    template<class Visitor>
    bool visit_render_commands(Visitor&& visit) const {
        std::size_t range_index = 0U;
        for (std::size_t index = 0U; index < commands.size(); ++index) {
            while (range_index < input_only_ranges.size() &&
                input_only_ranges[range_index].first_command < index) ++range_index;
            if (range_index < input_only_ranges.size() &&
                input_only_ranges[range_index].first_command == index) {
                index = input_only_ranges[range_index++].last_command;
                continue;
            }
            if (!visit(commands[index])) return false;
        }
        return true;
    }
    // One-based sparse scope indices, zero for ordinary saves. Layer slots are
    // never read here: restore admits only a matching save stack kind.
    std::array<std::size_t, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> hit_rectangle_stack{};

    std::uint64_t scene_id = 0U;
    std::uint64_t generation = 0U;
    std::vector<resource_entry> resources{};
    std::vector<command_entry> commands{};
    std::vector<progpu_native_scene_brush> brushes{};
    std::vector<progpu_native_scene_gradient_stop> gradient_stops{};
    std::vector<progpu_native_scene_text_style> text_styles{};
    // The first solid brush of each color and opacity, and the first text style
    // of each content: what add_solid_brush and add_text_style return again.
    scene_builder_detail::first_record_index solid_brush_index{};
    scene_builder_detail::first_record_index text_style_index{};
    std::uint32_t brush_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t text_style_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t stack_depth = 0U;
    std::uint32_t materialized_layer_depth = 0U;
    std::uint32_t maximum_stack_depth = 0U;
    std::array<std::uint8_t, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH>
        stack_kinds{};
    std::array<std::size_t, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH>
        layer_command_indices{};
    std::array<std::uint32_t, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH>
        stack_state_indices{};
    std::uint64_t arena_reserve = 0U;
    scene_build_error error = scene_build_error::none;

    bool fail(scene_build_error value) noexcept {
        error = value;
        return false;
    }

    bool valid_state_index(
        std::uint32_t index,
        bool allow_per_point = false) const noexcept {
        if (index == PROGPU_NATIVE_SCENE_NO_INDEX) {
            return true;
        }
        if (index >= resources.size() || resources[index].record.kind !=
                PROGPU_NATIVE_SCENE_RESOURCE_STATE ||
            resources[index].payload.size() !=
                sizeof(progpu_native_scene_state)) {
            return false;
        }
        progpu_native_scene_state state{};
        std::memcpy(
            &state,
            resources[index].payload.data(),
            sizeof(state));
        if ((state.flags & PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET) == 0U) {
            return true;
        }
        if (state.guideline_resource_index >= resources.size()) {
            return false;
        }
        const auto& guidelines = resources[state.guideline_resource_index];
        if (guidelines.record.kind !=
                PROGPU_NATIVE_SCENE_RESOURCE_GUIDELINE_SET ||
            guidelines.payload.size() <
                sizeof(progpu_native_scene_guideline_set)) {
            return false;
        }
        progpu_native_scene_guideline_set header{};
        std::memcpy(&header, guidelines.payload.data(), sizeof(header));
        return (header.flags &
                PROGPU_NATIVE_SCENE_GUIDELINE_COMPOSITE_ONLY) == 0U &&
            (allow_per_point || (header.flags &
                PROGPU_NATIVE_SCENE_GUIDELINE_PER_POINT) == 0U);
    }

    bool try_merge_image_draw(
        std::uint32_t image_resource_index,
        const progpu_native_scene_image_draw& image,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index,
        const progpu_native_scene_image_sampling_options*
            sampling_options);
};

namespace scene_builder_detail {

inline bool finite_color(const progpu_native_color& color) noexcept {
    return std::isfinite(color.r) && std::isfinite(color.g) &&
        std::isfinite(color.b) && std::isfinite(color.a);
}

inline bool finite_transform(const progpu_native_affine_2d& value) noexcept {
    return std::isfinite(value.m11) && std::isfinite(value.m12) &&
        std::isfinite(value.m21) && std::isfinite(value.m22) &&
        std::isfinite(value.m31) && std::isfinite(value.m32);
}

inline bool finite_rect(const progpu_native_image_rect& value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) &&
        std::isfinite(value.width) && std::isfinite(value.height) &&
        value.width >= 0.0F && value.height >= 0.0F;
}

inline bool finite_primitive(
    const progpu_native_analytic_primitive& value) noexcept {
    return value.kind <= PROGPU_NATIVE_PRIMITIVE_SHADOW &&
        (value.kind != PROGPU_NATIVE_PRIMITIVE_SHADOW ||
            (value.flags == 0U && value.stroke_thickness > 0.0F)) &&
        (value.flags & ~(PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED |
            PROGPU_NATIVE_PRIMITIVE_FLAG_HAIRLINE |
            PROGPU_NATIVE_PRIMITIVE_FLAG_FIXED_DEVICE_STROKE |
            PROGPU_NATIVE_PRIMITIVE_START_CAP_MASK |
            PROGPU_NATIVE_PRIMITIVE_END_CAP_MASK)) == 0U &&
        std::isfinite(value.x) && std::isfinite(value.y) &&
        std::isfinite(value.width) && std::isfinite(value.height) &&
        value.width >= 0.0F && value.height >= 0.0F &&
        std::isfinite(value.corner_radius) && value.corner_radius >= 0.0F &&
        std::isfinite(value.stroke_thickness) &&
        value.stroke_thickness >= 0.0F && finite_color(value.color) &&
        finite_transform(value.transform);
}

template<typename T>
std::vector<std::byte> copy_bytes(std::span<const T> values) {
    std::vector<std::byte> result(values.size_bytes());
    if (!result.empty()) {
        std::memcpy(result.data(), values.data(), values.size_bytes());
    }
    return result;
}

inline bool same_color(
    const progpu_native_color& left,
    const progpu_native_color& right) noexcept {
    return std::bit_cast<std::uint32_t>(left.r) ==
            std::bit_cast<std::uint32_t>(right.r) &&
        std::bit_cast<std::uint32_t>(left.g) ==
            std::bit_cast<std::uint32_t>(right.g) &&
        std::bit_cast<std::uint32_t>(left.b) ==
            std::bit_cast<std::uint32_t>(right.b) &&
        std::bit_cast<std::uint32_t>(left.a) ==
            std::bit_cast<std::uint32_t>(right.a);
}

} // namespace scene_builder_detail
} // namespace progpu::native
