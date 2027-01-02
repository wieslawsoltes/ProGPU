#pragma once

#include "progpu_native_semantic_group_pages.hpp"
#include "progpu_native.h"
#include "progpu_native_semantic_budget.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <cmath>
#include <cstring>
#include <span>

namespace progpu::native::semantic {

// O(1) descriptor validation, without allocation, GPU work or state mutation.
// Publish only after complete validation. Subtraction avoids uint32 edge overflow.
inline bool try_resolve_scene_presentation(const progpu_native_scene_frame& frame,
    progpu_native_scene_presentation& result) noexcept {
    if (frame.struct_size < offsetof(progpu_native_scene_frame, flags) ||
        frame.width == 0U || frame.height == 0U ||
        !std::isfinite(frame.dpi_scale) || frame.dpi_scale <= 0.0F) return false;
    constexpr auto damage_end = offsetof(progpu_native_scene_frame, damage_height) + sizeof(float);
    const auto flags = frame.struct_size >= damage_end ? frame.flags : 0U;
    if ((flags & ~(PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET |
            PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT |
            PROGPU_NATIVE_SCENE_FRAME_PRESENTATION |
            PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES |
            PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED)) != 0U) return false;
    if ((flags & PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED) != 0U &&
        (flags & PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT) == 0U) return false;
    progpu_native_scene_presentation value{sizeof(value), 0U, 0U,
        frame.width, frame.height, frame.dpi_scale, frame.dpi_scale, 0U};
    if ((flags & PROGPU_NATIVE_SCENE_FRAME_PRESENTATION) != 0U) {
        if (frame.struct_size < sizeof(progpu_native_scene_frame)) return false;
        value = frame.presentation;
    }
    if (value.struct_size != sizeof(value) || value.reserved != 0U ||
        value.viewport_width == 0U || value.viewport_height == 0U ||
        value.viewport_x >= frame.width || value.viewport_y >= frame.height ||
        value.viewport_width > frame.width - value.viewport_x ||
        value.viewport_height > frame.height - value.viewport_y ||
        !std::isfinite(value.dpi_scale_x) || value.dpi_scale_x <= 0.0F ||
        !std::isfinite(value.dpi_scale_y) || value.dpi_scale_y <= 0.0F ||
        !std::isfinite(static_cast<float>(value.viewport_width) / value.dpi_scale_x) ||
        !std::isfinite(static_cast<float>(value.viewport_height) / value.dpi_scale_y)) return false;
    result = value;
    return true;
}

// Algorithm: WPF half-integer rounding toward the numerically larger integer.
// Time/space: O(1); floats without fractional bits have zero displacement.
inline float wpf_guideline_offset(float value) noexcept {
    if (!(std::abs(value) < 8388608.0F)) return 0.0F;
    float offset = std::floor(value + 0.5F) - value;
    if (offset <= -0.5F) offset += 1.0F;
    return offset;
}

// Shared nearest-coordinate policy: ties select the lower coordinate. The
// ordered search is O(log N), O(1) storage; each probe depends on the last, so
// SIMD batching is not applicable. Callers provide validated nonempty axes.
template<class ReadCoordinate>
inline std::uint32_t nearest_guideline_index(std::uint32_t count,
    float coordinate, ReadCoordinate read) noexcept {
    if (count <= 1U || coordinate <= read(0U)) return 0U;
    std::uint32_t lower = 0U, upper = count - 1U;
    float lower_value = read(lower), upper_value = read(upper);
    if (coordinate > upper_value) return upper;
    while (upper - lower > 1U) {
        const auto middle = (lower + upper) >> 1U;
        const float value = read(middle);
        if (coordinate > value) { lower = middle; lower_value = value; }
        else { upper = middle; upper_value = value; }
    }
    return upper_value - coordinate < coordinate - lower_value ? upper : lower;
}

// Algorithm: resolve at most one guideline per axis, including pre-resolved
// dynamic physical offsets. Time/space: O(1), alignment-safe fixed-size reads.
// Multi-coordinate deformation is deliberately not a uniform translation.
inline bool try_uniform_guideline_translation(std::span<const std::byte> payload,
    float dpi_x, float dpi_y, progpu_native_point& translation) noexcept {
    if (payload.size() < sizeof(progpu_native_scene_guideline_set) ||
        !std::isfinite(dpi_x) || dpi_x <= 0.0F ||
        !std::isfinite(dpi_y) || dpi_y <= 0.0F) return false;
    progpu_native_scene_guideline_set header{};
    std::memcpy(&header, payload.data(), sizeof(header));
    if (header.struct_size != sizeof(header) || header.guideline_x_count > 1U || header.guideline_y_count > 1U ||
        (header.flags & ~PROGPU_NATIVE_SCENE_GUIDELINE_EXPLICIT_OFFSETS) != 0U) return false;
    const bool explicit_offsets = (header.flags & PROGPU_NATIVE_SCENE_GUIDELINE_EXPLICIT_OFFSETS) != 0U;
    const auto count = header.guideline_x_count + header.guideline_y_count;
    if (payload.size() != sizeof(header) + count * sizeof(double) * (explicit_offsets ? 2U : 1U)) return false;
    const auto axis = [&](std::uint32_t index, float dpi) {
        double value = 0.0;
        std::memcpy(&value, payload.data() + sizeof(header) +
            (index + (explicit_offsets ? count : 0U)) * sizeof(double), sizeof(value));
        return (explicit_offsets ? static_cast<float>(value) : wpf_guideline_offset(static_cast<float>(value) * dpi)) / dpi;
    };
    const progpu_native_point result{header.guideline_x_count == 0U ? 0.0F : axis(0U, dpi_x),
        header.guideline_y_count == 0U ? 0.0F : axis(header.guideline_x_count, dpi_y)};
    if (!std::isfinite(result.x) || !std::isfinite(result.y)) return false;
    translation = result;
    return true;
}

inline bool try_uniform_guideline_translation(std::span<const std::byte> payload,
    float dpi, progpu_native_point& translation) noexcept {
    return try_uniform_guideline_translation(payload, dpi, dpi, translation);
}

progpu_native_scene_state semantic_identity_state() noexcept;

// Map effect distances (not positions) into the presentation's physical axes.
// Preserves output on failure and the existing finite 128-pixel kernel limit.
bool try_resolve_semantic_effect(const progpu_native_group_effect& logical,
    const progpu_native_scene_presentation& presentation,
    progpu_native_group_effect& physical) noexcept;

class semantic_state_cursor final {
public:
    semantic_state_cursor(
        const std::byte* bytes,
        const progpu_native_scene_header& header,
        float dpi_scale = 0.0F) noexcept;

    // Scene state and results stay logical. Integer viewport placement adds no
    // snapping phase; explicit guideline offsets are already physical per-axis.
    semantic_state_cursor(const std::byte* bytes,
        const progpu_native_scene_header& header,
        float dpi_scale_x, float dpi_scale_y) noexcept;

    inline progpu_native_scene_state advance(
        const progpu_native_scene_command& command) noexcept {
        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_SAVE ||
            command.kind == PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER) {
            stack_[depth_++] = current_;
            if (command.state_index != PROGPU_NATIVE_SCENE_NO_INDEX) {
                current_ = resolve_state(command.state_index);
            }
            return current_;
        }
        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_RESTORE ||
            command.kind == PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER) {
            current_ = stack_[--depth_];
            return current_;
        }
        if (command.state_index != PROGPU_NATIVE_SCENE_NO_INDEX) {
            return resolve_state(command.state_index);
        }
        return current_;
    }

    inline progpu_native_scene_state resolve_state(
        std::uint32_t index) const noexcept {
        progpu_native_scene_state state = read_state(index);
        if ((state.flags & PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET) != 0U) {
            return resolve_guidelines(state);
        }
        return state;
    }

    inline progpu_native_scene_state read_composite_state(
        std::uint32_t index) const noexcept {
        return read_state(index);
    }

    void snap_composite_point(
        const progpu_native_scene_state& state,
        float& target_x,
        float& target_y) const noexcept;

    bool try_composite_rectangle_inverse(
        const progpu_native_scene_state& state,
        progpu_native_image_rect bounds,
        progpu_native_affine_2d& inverse,
        bool& visible) const noexcept;

    inline bool has_per_point_guidelines(
        const progpu_native_scene_state& state) const noexcept {
        if ((state.flags & PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET) == 0U) {
            return false;
        }
        return (read_guideline_flags(state) &
            PROGPU_NATIVE_SCENE_GUIDELINE_PER_POINT) != 0U;
    }

    inline void snap_draw_point(
        const progpu_native_scene_state& state,
        float& target_x,
        float& target_y) const noexcept {
        if ((state.flags & PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET) == 0U) {
            return;
        }
        if ((read_guideline_flags(state) &
                PROGPU_NATIVE_SCENE_GUIDELINE_PER_POINT) != 0U) {
            snap_point(state, target_x, target_y);
        }
    }

private:
    std::uint32_t read_guideline_flags(
        const progpu_native_scene_state& state) const noexcept;
    void snap_point(
        const progpu_native_scene_state& state,
        float& target_x,
        float& target_y) const noexcept;
    inline progpu_native_scene_state read_state(std::uint32_t index) const noexcept {
        progpu_native_scene_resource resource{};
        std::memcpy(
            &resource,
            bytes_ + header_.resource_offset +
                static_cast<std::size_t>(index) * header_.resource_stride,
            sizeof(resource));
        progpu_native_scene_state state{};
        std::memcpy(&state, bytes_ + resource.payload_offset, sizeof(state));
        return state;
    }
    progpu_native_scene_state resolve_guidelines(
        progpu_native_scene_state state) const noexcept;

    const std::byte* bytes_;
    const progpu_native_scene_header& header_;
    float dpi_scale_x_ = 0.0F;
    float dpi_scale_y_ = 0.0F;
    std::array<progpu_native_scene_state,
        PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> stack_{};
    std::uint32_t depth_ = 0U;
    progpu_native_scene_state current_{};
};

void apply_semantic_state(
    progpu_native_analytic_primitive& primitive,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_transform(
    progpu_native_analytic_primitive& primitive,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_state(
    progpu_native_geometry_primitive& primitive,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_transform(
    progpu_native_geometry_primitive& primitive,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_state(
    progpu_native_scene_point_batch& batch,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_transform(
    progpu_native_scene_point_batch& batch,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_transform(
    progpu_native_scene_vertex_mesh& mesh,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_transform(
    progpu_native_scene_stroke& stroke,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_state(
    progpu_native_scene_path_fill& path,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_transform(
    progpu_native_scene_path_fill& path,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_state(
    progpu_native_path_fill& path,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_transform(
    progpu_native_path_fill& path,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_state(
    progpu_native_positioned_glyph& glyph,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_transform(
    progpu_native_positioned_glyph& glyph,
    const progpu_native_scene_state& state) noexcept;

void apply_semantic_state(
    progpu_native_scene_image_draw& image,
    const progpu_native_scene_state& state) noexcept;

void snap_semantic_image_point(
    float& x,
    float& y,
    float dpi_scale) noexcept;

scissor resolve_semantic_scissor(
    const progpu_native_scene_state& state,
    std::uint32_t target_width,
    std::uint32_t target_height,
    float dpi_scale) noexcept;

progpu_native_scene_layer semantic_default_layer() noexcept;

scissor resolve_semantic_layer_scissor(
    const progpu_native_scene_layer& layer,
    std::uint32_t target_width,
    std::uint32_t target_height,
    float dpi_scale) noexcept;

scissor resolve_semantic_scissor(const progpu_native_scene_state& state,
    std::uint32_t target_width, std::uint32_t target_height,
    const progpu_native_scene_presentation& presentation) noexcept;

scissor resolve_semantic_layer_scissor(const progpu_native_scene_layer& layer,
    std::uint32_t target_width, std::uint32_t target_height,
    const progpu_native_scene_presentation& presentation) noexcept;

scissor intersect_semantic_scissors(
    const scissor& first,
    const scissor& second) noexcept;

// Project one validated logical damage rectangle into the physical
// presentation viewport. Outward rounding preserves every touched device
// pixel; the returned scissor never escapes the viewport.
scissor resolve_semantic_damage_scissor(
    const progpu_native_image_rect& damage,
    const progpu_native_scene_presentation& presentation) noexcept;

scissor resolve_semantic_target_scissor(
    const progpu_native_scene_state& state,
    const scissor& target,
    std::uint32_t frame_width,
    std::uint32_t frame_height,
    float dpi_scale) noexcept;

scissor resolve_semantic_target_scissor(const progpu_native_scene_state& state,
    const scissor& target, std::uint32_t frame_width, std::uint32_t frame_height,
    const progpu_native_scene_presentation& presentation) noexcept;

// Final binary replacement coverage, not storage allocation: select precisely
// the half-open interval of physical pixel centers inside the original bounds.
// Returns a target-local scissor after actual presentation/target intersection.
// Exact physical edges in the current target frame, using the same four-lane
// source projection as binary clips. No inverse-DPI or raster-DPI round trip.
bool try_resolve_semantic_axis_clip_pixel_bounds(const progpu_native_image_rect& bounds,
    const scissor& target, const progpu_native_scene_presentation& presentation,
    std::array<float, 4U>& result) noexcept;

scissor resolve_semantic_aliased_composite_scissor(const progpu_native_image_rect& bounds,
    const scissor& target, const progpu_native_scene_presentation& presentation) noexcept;

// The final family projection multiplies this coordinate basis by raster_dpi
// exactly once. Clip and guideline metadata stay logical and resolve separately.
progpu_native_scene_state localize_semantic_state(progpu_native_scene_state state,
    const scissor& target, const progpu_native_scene_presentation& presentation,
    float raster_dpi) noexcept;

void localize_semantic_point(float& x, float& y, const scissor& target,
    const progpu_native_scene_presentation& presentation, float raster_dpi) noexcept;

progpu_native_affine_2d localize_semantic_transform(progpu_native_affine_2d transform,
    const scissor& target, const progpu_native_scene_presentation& presentation,
    float raster_dpi) noexcept;

// Fixed matrix inversion/setup, not a CPU coverage loop. UV row order is
// [x coefficient, y coefficient, constant] for each of U and V.
bool try_resolve_semantic_mask_uv(const progpu_native_affine_2d& transform,
    const progpu_native_image_rect& bounds, const scissor& target,
    const progpu_native_scene_presentation& presentation, float raster_dpi,
    std::array<double, 6U>& uv) noexcept;

// Resolve the child raster domain before creating a picture texture or engine.
// Explicit source extents own their DPI; target-space pictures inherit the
// parent's axes/origin, clipped to the allocated source. Publishes on success.
bool try_resolve_semantic_picture_frame(const progpu_native_scene_layer_picture_mask& picture,
    const scissor& target, float raster_dpi,
    const progpu_native_scene_presentation* parent,
    progpu_native_scene_frame& frame) noexcept;

// Admission after wire validation: transient source replacement/source-over
// layers use physical extents in the existing raster basis. Cache/composite,
// backdrop, effects and layer masks require their own mapped contracts.
bool supports_mapped_semantic_layer(const progpu_native_scene_layer& layer) noexcept;

progpu_native_scene_state localize_semantic_state(
    progpu_native_scene_state state,
    const scissor& target,
    float dpi_scale) noexcept;

class semantic_layer_target_cursor final {
public:
    semantic_layer_target_cursor(
        const std::byte* bytes,
        std::uint32_t frame_width,
        std::uint32_t frame_height,
        float dpi_scale) noexcept;

    semantic_layer_target_cursor(const std::byte* bytes,
        std::uint32_t frame_width, std::uint32_t frame_height,
        const progpu_native_scene_presentation& presentation) noexcept;

    scissor advance(
        const progpu_native_scene_command& command) noexcept;

    scissor current() const noexcept;
    std::uint32_t materialized_depth() const noexcept { return materialized_depth_; }

    progpu_native_scene_presentation current_presentation() const noexcept;

    // Descriptor of the actual materialized target, never an elided ancestor
    // or a claim made by a draw payload. Root opacity is not inferred.
    bool current_ignores_alpha() const noexcept;

    // With a plan, a group on a page is a target of the size of the frame: its content
    // is placed at its place on the frame, and true_current() is its rectangle there.
    void use_group_pages(const group_page_plan* plan) noexcept {
        plan_ = plan;
    }

    scissor true_current() const noexcept;

private:
    const std::byte* bytes_;
    const group_page_plan* plan_ = nullptr;
    std::uint32_t layer_ordinal_ = 0U;
    std::array<bool,
        PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS> on_page_{};
    scissor frame_extent_{};
    std::uint32_t frame_width_ = 0U;
    std::uint32_t frame_height_ = 0U;
    progpu_native_scene_presentation frame_presentation_{};
    std::array<bool,
        PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> scope_materialized_{};
    std::array<scissor,
        PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS> extents_{};
    std::array<progpu_native_scene_presentation,
        PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS> presentations_{};
    std::array<bool,
        PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS> ignores_alpha_{};
    std::uint32_t scope_depth_ = 0U;
    std::uint32_t materialized_depth_ = 0U;
};

} // namespace progpu::native::semantic
