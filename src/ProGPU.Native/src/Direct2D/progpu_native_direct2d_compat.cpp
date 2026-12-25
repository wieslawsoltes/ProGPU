#include "progpu_native_direct2d_1_1.hpp"
#include "progpu_native_direct2d_compat.hpp"
#include "progpu_native_direct2d_drawing_state.hpp"
#include "progpu_native_direct2d_ellipse.hpp"
#include "progpu_native_direct2d_geometry_group.hpp"
#include "progpu_native_direct2d_path.hpp"
#include "progpu_native_direct2d_rectangle.hpp"
#include "progpu_native_direct2d_render_target.hpp"
#include "progpu_native_direct2d_rounded_rectangle.hpp"
#include "progpu_native_direct2d_stroke_style.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <mutex>
#include <new>
#include <vector>

namespace progpu::native::direct2d::compat {
namespace {

class portable_factory;

[[nodiscard]] bool axis_preserving_transform(
    const matrix_3x2_f* transform) noexcept
{
    return transform == nullptr ||
        (transform->m12 == 0.0F && transform->m21 == 0.0F) ||
        (transform->m11 == 0.0F && transform->m22 == 0.0F);
}

[[nodiscard]] com::result get_axis_aligned_rectangle(
    factory* owner,
    geometry* candidate,
    const matrix_3x2_f* transform,
    std::uint32_t depth,
    rectangle_f* rectangle) noexcept
{
    if (candidate == nullptr || rectangle == nullptr) {
        return com::pointer_error;
    }
    *rectangle = {};
    if (depth > 16U || !core::valid_transform(transform)) {
        return depth > 16U ? not_implemented : com::invalid_argument;
    }
    factory* raw_factory = nullptr;
    candidate->GetFactory(&raw_factory);
    com::pointer<factory> candidate_factory;
    candidate_factory.attach(raw_factory);
    if (candidate_factory.get() != owner) {
        return wrong_factory;
    }

    rectangle_geometry* raw_rectangle = nullptr;
    const com::result rectangle_query = candidate->QueryInterface(
        rectangle_geometry_interface_id,
        reinterpret_cast<void**>(&raw_rectangle));
    com::pointer<rectangle_geometry> rectangle_geometry_value;
    rectangle_geometry_value.attach(raw_rectangle);
    if (com::succeeded(rectangle_query) && rectangle_geometry_value) {
        if (!axis_preserving_transform(transform)) {
            return not_implemented;
        }
        rectangle_f source{};
        rectangle_geometry_value->GetRect(&source);
        return core::rectangle_geometry(source).bounds(transform, rectangle);
    }
    if (com::failed(rectangle_query) && rectangle_query != com::no_interface) {
        return rectangle_query;
    }

    transformed_geometry* raw_transformed = nullptr;
    const com::result transformed_query = candidate->QueryInterface(
        transformed_geometry_interface_id,
        reinterpret_cast<void**>(&raw_transformed));
    com::pointer<transformed_geometry> transformed;
    transformed.attach(raw_transformed);
    if (com::failed(transformed_query) || !transformed) {
        return com::failed(transformed_query) &&
                transformed_query != com::no_interface
            ? transformed_query
            : not_implemented;
    }
    matrix_3x2_f local{};
    transformed->GetTransform(&local);
    matrix_3x2_f composed{};
    const com::result compose_result = core::compose_transform(
        local, transform, &composed);
    if (com::failed(compose_result)) {
        return compose_result;
    }
    geometry* raw_source = nullptr;
    transformed->GetSourceGeometry(&raw_source);
    com::pointer<geometry> source;
    source.attach(raw_source);
    return source
        ? get_axis_aligned_rectangle(
              owner, source.get(), &composed, depth + 1U, rectangle)
        : failure;
}

using rectangle_vertices = std::array<point_2f, 4U>;

[[nodiscard]] com::result get_rectangle_vertices(
    factory* owner,
    geometry* candidate,
    const matrix_3x2_f* transform,
    std::uint32_t depth,
    rectangle_vertices* vertices) noexcept
{
    if (candidate == nullptr || vertices == nullptr) {
        return com::pointer_error;
    }
    *vertices = {};
    if (depth > 16U || !core::valid_transform(transform)) {
        return depth > 16U ? not_implemented : com::invalid_argument;
    }
    factory* raw_factory = nullptr;
    candidate->GetFactory(&raw_factory);
    com::pointer<factory> candidate_factory;
    candidate_factory.attach(raw_factory);
    if (candidate_factory.get() != owner) {
        return wrong_factory;
    }

    rectangle_geometry* raw_rectangle = nullptr;
    const com::result rectangle_query = candidate->QueryInterface(
        rectangle_geometry_interface_id,
        reinterpret_cast<void**>(&raw_rectangle));
    com::pointer<rectangle_geometry> rectangle_geometry_value;
    rectangle_geometry_value.attach(raw_rectangle);
    if (com::succeeded(rectangle_query) && rectangle_geometry_value) {
        rectangle_f source{};
        rectangle_geometry_value->GetRect(&source);
        if (source.right <= source.left || source.bottom <= source.top) {
            return not_implemented;
        }
        return core::rectangle_geometry(source).vertices(transform, *vertices);
    }
    if (com::failed(rectangle_query) && rectangle_query != com::no_interface) {
        return rectangle_query;
    }

    transformed_geometry* raw_transformed = nullptr;
    const com::result transformed_query = candidate->QueryInterface(
        transformed_geometry_interface_id,
        reinterpret_cast<void**>(&raw_transformed));
    com::pointer<transformed_geometry> transformed;
    transformed.attach(raw_transformed);
    if (com::failed(transformed_query) || !transformed) {
        return com::failed(transformed_query) &&
                transformed_query != com::no_interface
            ? transformed_query
            : not_implemented;
    }
    matrix_3x2_f local{};
    transformed->GetTransform(&local);
    matrix_3x2_f composed{};
    const com::result compose_result = core::compose_transform(
        local, transform, &composed);
    if (com::failed(compose_result)) {
        return compose_result;
    }
    geometry* raw_source = nullptr;
    transformed->GetSourceGeometry(&raw_source);
    com::pointer<geometry> source;
    source.attach(raw_source);
    return source
        ? get_rectangle_vertices(
              owner, source.get(), &composed, depth + 1U, vertices)
        : failure;
}

[[nodiscard]] double signed_twice_area(
    const rectangle_vertices& vertices) noexcept
{
    double result = 0.0;
    for (std::size_t index = 0U; index < vertices.size(); ++index) {
        const point_2f current = vertices[index];
        const point_2f next = vertices[(index + 1U) % vertices.size()];
        result += static_cast<double>(current.x) * next.y -
            static_cast<double>(next.x) * current.y;
    }
    return result;
}

[[nodiscard]] double edge_cross(
    point_2f start,
    point_2f end,
    point_2f point) noexcept
{
    return (static_cast<double>(end.x) - start.x) *
            (static_cast<double>(point.y) - start.y) -
        (static_cast<double>(end.y) - start.y) *
            (static_cast<double>(point.x) - start.x);
}

[[nodiscard]] bool convex_contains_point(
    const rectangle_vertices& vertices,
    double orientation,
    point_2f point) noexcept
{
    for (std::size_t index = 0U; index < vertices.size(); ++index) {
        const double cross = edge_cross(
            vertices[index],
            vertices[(index + 1U) % vertices.size()],
            point);
        if ((orientation > 0.0 && cross < 0.0) ||
            (orientation < 0.0 && cross > 0.0)) {
            return false;
        }
    }
    return true;
}

[[nodiscard]] bool convex_quadrilaterals_are_disjoint(
    const rectangle_vertices& first,
    const rectangle_vertices& second) noexcept
{
    const auto has_separating_axis = [](
        const rectangle_vertices& axes,
        const rectangle_vertices& left,
        const rectangle_vertices& right) {
        for (std::size_t index = 0U; index < axes.size(); ++index) {
            const point_2f start = axes[index];
            const point_2f end = axes[(index + 1U) % axes.size()];
            const double axis_x =
                -(static_cast<double>(end.y) - start.y);
            const double axis_y =
                static_cast<double>(end.x) - start.x;
            double left_min = static_cast<double>(left[0U].x) * axis_x +
                static_cast<double>(left[0U].y) * axis_y;
            double left_max = left_min;
            double right_min = static_cast<double>(right[0U].x) * axis_x +
                static_cast<double>(right[0U].y) * axis_y;
            double right_max = right_min;
            for (std::size_t point = 1U; point < left.size(); ++point) {
                const double projection =
                    static_cast<double>(left[point].x) * axis_x +
                    static_cast<double>(left[point].y) * axis_y;
                left_min = std::min(left_min, projection);
                left_max = std::max(left_max, projection);
            }
            for (std::size_t point = 1U; point < right.size(); ++point) {
                const double projection =
                    static_cast<double>(right[point].x) * axis_x +
                    static_cast<double>(right[point].y) * axis_y;
                right_min = std::min(right_min, projection);
                right_max = std::max(right_max, projection);
            }
            if (left_max < right_min || right_max < left_min) {
                return true;
            }
        }
        return false;
    };
    return has_separating_axis(first, first, second) ||
        has_separating_axis(second, first, second);
}

[[nodiscard]] com::result compare_rectangle_vertices_with_geometry(
    factory* owner,
    const rectangle_vertices& first,
    geometry* candidate,
    const matrix_3x2_f* candidate_transform,
    float flattening_tolerance,
    geometry_relation* relation) noexcept
{
    if (relation == nullptr) {
        return com::pointer_error;
    }
    *relation = geometry_relation::unknown;
    if (candidate == nullptr || !std::isfinite(flattening_tolerance) ||
        flattening_tolerance <= 0.0F ||
        !core::valid_transform(candidate_transform)) {
        return com::invalid_argument;
    }
    rectangle_vertices second{};
    const com::result rectangle_result = get_rectangle_vertices(
        owner, candidate, candidate_transform, 0U, &second);
    if (com::failed(rectangle_result)) {
        return rectangle_result;
    }
    const double first_orientation = signed_twice_area(first);
    const double second_orientation = signed_twice_area(second);
    if (first_orientation == 0.0 || second_orientation == 0.0) {
        return not_implemented;
    }
    const bool first_in_second = std::all_of(
        first.begin(),
        first.end(),
        [&](point_2f point) {
            return convex_contains_point(second, second_orientation, point);
        });
    const bool second_in_first = std::all_of(
        second.begin(),
        second.end(),
        [&](point_2f point) {
            return convex_contains_point(first, first_orientation, point);
        });
    if (first_in_second) {
        *relation = geometry_relation::is_contained;
    } else if (second_in_first) {
        *relation = geometry_relation::contains;
    } else if (convex_quadrilaterals_are_disjoint(first, second)) {
        *relation = geometry_relation::disjoint;
    } else {
        *relation = geometry_relation::overlap;
    }
    return com::ok;
}

[[nodiscard]] com::result compare_rectangle_with_geometry(
    factory* owner,
    const rectangle_f& rectangle,
    geometry* candidate,
    const matrix_3x2_f* candidate_transform,
    float flattening_tolerance,
    geometry_relation* relation) noexcept
{
    rectangle_vertices first{};
    const com::result vertex_result = core::rectangle_geometry(rectangle)
        .vertices(nullptr, first);
    return com::failed(vertex_result)
        ? vertex_result
        : compare_rectangle_vertices_with_geometry(
              owner,
              first,
              candidate,
              candidate_transform,
              flattening_tolerance,
              relation);
}

[[nodiscard]] com::result create_rectangle_path_geometry(
    factory* owner,
    const rectangle_vertices& vertices,
    com::pointer<path_geometry>& path) noexcept
{
    path_geometry* raw_path = nullptr;
    com::result status = detail::create_path_geometry(owner, &raw_path);
    path.attach(raw_path);
    if (com::failed(status)) {
        return status;
    }
    geometry_sink* raw_sink = nullptr;
    status = path->Open(&raw_sink);
    com::pointer<geometry_sink> sink;
    sink.attach(raw_sink);
    if (com::failed(status)) {
        return status;
    }
    sink->SetFillMode(fill_mode::winding);
    sink->BeginFigure(vertices[0U], figure_begin::filled);
    sink->AddLines(vertices.data() + 1U, 3U);
    sink->EndFigure(figure_end::closed);
    return sink->Close();
}

[[nodiscard]] com::result create_rectangle_path_geometry(
    factory* owner,
    const rectangle_f& rectangle,
    com::pointer<path_geometry>& path) noexcept
{
    return create_rectangle_path_geometry(owner, rectangle_vertices{{
        {rectangle.left, rectangle.top}, {rectangle.right, rectangle.top},
        {rectangle.right, rectangle.bottom}, {rectangle.left, rectangle.bottom}}}, path);
}

// The path stroker owns cap/join and dash arithmetic (dashes start at the
// top-left corner and run clockwise, as in Direct2D). Only its normal,
// positive-width contract is selected here; legacy rectangle/default and target-dependent modes
// keep their existing routes. A base-only style has normal transformation policy.
[[nodiscard]] com::result select_rectangle_stroke_path(
    factory* owner,
    float stroke_width,
    stroke_style* style,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    bool& selected) noexcept
{
    selected = false;
    if (style == nullptr) {
        return com::ok;
    }
    if (!std::isfinite(stroke_width) || stroke_width < 0.0F ||
        !std::isfinite(flattening_tolerance) || flattening_tolerance <= 0.0F ||
        !core::valid_transform(world_transform)) {
        return com::invalid_argument;
    }
    factory* raw_factory = nullptr;
    style->GetFactory(&raw_factory);
    com::pointer<factory> style_factory;
    style_factory.attach(raw_factory);
    if (style_factory.get() != owner) {
        return wrong_factory;
    }
    if (stroke_width == 0.0F) {
        return com::ok;
    }
    com::pointer<stroke_style1> extended;
    const com::result query = style->QueryInterface(
        stroke_style1_interface_id, reinterpret_cast<void**>(extended.put()));
    if (com::failed(query)) {
        if (query != com::no_interface || extended) {
            return query;
        }
    } else {
        if (!extended) {
            return failure;
        }
        const stroke_transform_type mode = extended->GetStrokeTransformType();
        if (mode > stroke_transform_type::hairline) {
            return com::invalid_argument;
        }
        if (mode != stroke_transform_type::normal) {
            return com::ok;
        }
    }
    selected = true;
    return com::ok;
}

struct orthogonal_edge final {
    std::uint8_t start_x = 0U;
    std::uint8_t start_y = 0U;
    std::uint8_t end_x = 0U;
    std::uint8_t end_y = 0U;
    bool used = false;
};

struct affine_boolean_segment final {
    point_2f start{};
    point_2f end{};
    bool used = false;
};

enum class convex_point_relation : std::uint8_t {
    outside,
    boundary,
    inside,
};

[[nodiscard]] double affine_boolean_tolerance(
    const rectangle_vertices& vertices,
    point_2f point) noexcept
{
    double scale = std::max(
        {1.0,
         std::abs(static_cast<double>(point.x)),
         std::abs(static_cast<double>(point.y))});
    for (const point_2f vertex : vertices) {
        scale = std::max(
            scale,
            std::max(
                std::abs(static_cast<double>(vertex.x)),
                std::abs(static_cast<double>(vertex.y))));
    }
    return 32.0 * std::numeric_limits<float>::epsilon() * scale;
}

[[nodiscard]] bool same_affine_boolean_point(
    point_2f first,
    point_2f second,
    double tolerance) noexcept
{
    return std::abs(static_cast<double>(first.x) - second.x) <= tolerance &&
        std::abs(static_cast<double>(first.y) - second.y) <= tolerance;
}

[[nodiscard]] convex_point_relation classify_convex_point(
    const rectangle_vertices& vertices,
    point_2f point) noexcept
{
    const double coordinate_tolerance =
        affine_boolean_tolerance(vertices, point);
    bool boundary = false;
    for (std::size_t index = 0U; index < vertices.size(); ++index) {
        const point_2f start = vertices[index];
        const point_2f end = vertices[(index + 1U) % vertices.size()];
        const double edge_length = std::hypot(
            static_cast<double>(end.x) - start.x,
            static_cast<double>(end.y) - start.y);
        const double cross = edge_cross(start, end, point);
        const double cross_tolerance = coordinate_tolerance *
            std::max(1.0, edge_length);
        if (cross < -cross_tolerance) {
            return convex_point_relation::outside;
        }
        boundary = boundary || std::abs(cross) <= cross_tolerance;
    }
    return boundary
        ? convex_point_relation::boundary
        : convex_point_relation::inside;
}

void normalize_affine_boolean_vertices(
    rectangle_vertices& vertices) noexcept
{
    if (signed_twice_area(vertices) < 0.0) {
        std::reverse(vertices.begin(), vertices.end());
    }
}

[[nodiscard]] point_2f interpolate_affine_boolean_point(
    point_2f start,
    point_2f end,
    double parameter) noexcept
{
    return {
        static_cast<float>(
            static_cast<double>(start.x) +
            (static_cast<double>(end.x) - start.x) * parameter),
        static_cast<float>(
            static_cast<double>(start.y) +
            (static_cast<double>(end.y) - start.y) * parameter)};
}

template <std::size_t Capacity>
[[nodiscard]] bool append_affine_boolean_parameter(
    std::array<double, Capacity>& parameters,
    std::size_t& count,
    double value) noexcept
{
    value = std::clamp(value, 0.0, 1.0);
    constexpr double parameter_tolerance = 1.0e-10;
    for (std::size_t index = 0U; index < count; ++index) {
        if (std::abs(parameters[index] - value) <= parameter_tolerance) {
            return true;
        }
    }
    if (count >= parameters.size()) {
        return false;
    }
    parameters[count++] = value;
    return true;
}

[[nodiscard]] com::result combine_rectangle_vertices_with_geometry(
    factory* owner,
    rectangle_vertices first,
    geometry* candidate,
    combine_mode mode,
    const matrix_3x2_f* candidate_transform,
    float flattening_tolerance,
    simplified_geometry_sink* sink) noexcept
{
    if (sink == nullptr) {
        return com::pointer_error;
    }
    if (candidate == nullptr ||
        (mode != combine_mode::union_value &&
            mode != combine_mode::intersect &&
            mode != combine_mode::xor_value &&
            mode != combine_mode::exclude) ||
        !std::isfinite(flattening_tolerance) ||
        flattening_tolerance <= 0.0F ||
        !core::valid_transform(candidate_transform)) {
        return com::invalid_argument;
    }
    rectangle_vertices second{};
    const com::result candidate_result = get_rectangle_vertices(
        owner, candidate, candidate_transform, 0U, &second);
    if (com::failed(candidate_result)) {
        return candidate_result;
    }
    if (signed_twice_area(first) == 0.0 ||
        signed_twice_area(second) == 0.0) {
        return not_implemented;
    }
    normalize_affine_boolean_vertices(first);
    normalize_affine_boolean_vertices(second);

    constexpr std::size_t parameter_capacity = 8U;
    std::array<std::array<double, parameter_capacity>, 4U>
        first_parameters{};
    std::array<std::array<double, parameter_capacity>, 4U>
        second_parameters{};
    std::array<std::size_t, 4U> first_parameter_counts{};
    std::array<std::size_t, 4U> second_parameter_counts{};
    for (std::size_t edge = 0U; edge < 4U; ++edge) {
        first_parameters[edge][0U] = 0.0;
        first_parameters[edge][1U] = 1.0;
        second_parameters[edge][0U] = 0.0;
        second_parameters[edge][1U] = 1.0;
        first_parameter_counts[edge] = 2U;
        second_parameter_counts[edge] = 2U;
    }

    constexpr double intersection_tolerance = 1.0e-10;
    for (std::size_t first_edge = 0U; first_edge < 4U; ++first_edge) {
        const point_2f first_start = first[first_edge];
        const point_2f first_end = first[(first_edge + 1U) % 4U];
        const double first_x =
            static_cast<double>(first_end.x) - first_start.x;
        const double first_y =
            static_cast<double>(first_end.y) - first_start.y;
        for (std::size_t second_edge = 0U;
             second_edge < 4U;
             ++second_edge) {
            const point_2f second_start = second[second_edge];
            const point_2f second_end = second[(second_edge + 1U) % 4U];
            const double second_x =
                static_cast<double>(second_end.x) - second_start.x;
            const double second_y =
                static_cast<double>(second_end.y) - second_start.y;
            const double offset_x =
                static_cast<double>(second_start.x) - first_start.x;
            const double offset_y =
                static_cast<double>(second_start.y) - first_start.y;
            const double denominator =
                first_x * second_y - first_y * second_x;
            if (denominator == 0.0) {
                const double collinear =
                    offset_x * first_y - offset_y * first_x;
                if (collinear != 0.0) {
                    continue;
                }
                const bool use_x = std::abs(first_x) >= std::abs(first_y);
                const double first_axis_start = use_x
                    ? first_start.x
                    : first_start.y;
                const double first_axis_end = use_x
                    ? first_end.x
                    : first_end.y;
                const double second_axis_start = use_x
                    ? second_start.x
                    : second_start.y;
                const double second_axis_end = use_x
                    ? second_end.x
                    : second_end.y;
                const double overlap = std::min(
                        std::max(first_axis_start, first_axis_end),
                        std::max(second_axis_start, second_axis_end)) -
                    std::max(
                        std::min(first_axis_start, first_axis_end),
                        std::min(second_axis_start, second_axis_end));
                if (overlap > 0.0) {
                    const double first_axis_delta =
                        first_axis_end - first_axis_start;
                    const double second_axis_delta =
                        second_axis_end - second_axis_start;
                    const auto append_if_on_edge = [](
                                                       auto& parameters,
                                                       std::size_t& count,
                                                       double value) {
                        if (value < -intersection_tolerance ||
                            value > 1.0 + intersection_tolerance) {
                            return true;
                        }
                        return append_affine_boolean_parameter(
                            parameters, count, value);
                    };
                    if (!append_if_on_edge(
                            first_parameters[first_edge],
                            first_parameter_counts[first_edge],
                            (second_axis_start - first_axis_start) /
                                first_axis_delta) ||
                        !append_if_on_edge(
                            first_parameters[first_edge],
                            first_parameter_counts[first_edge],
                            (second_axis_end - first_axis_start) /
                                first_axis_delta) ||
                        !append_if_on_edge(
                            second_parameters[second_edge],
                            second_parameter_counts[second_edge],
                            (first_axis_start - second_axis_start) /
                                second_axis_delta) ||
                        !append_if_on_edge(
                            second_parameters[second_edge],
                            second_parameter_counts[second_edge],
                            (first_axis_end - second_axis_start) /
                                second_axis_delta)) {
                        return not_implemented;
                    }
                }
                continue;
            }
            const double first_parameter =
                (offset_x * second_y - offset_y * second_x) / denominator;
            const double second_parameter =
                (offset_x * first_y - offset_y * first_x) / denominator;
            if (first_parameter < -intersection_tolerance ||
                first_parameter > 1.0 + intersection_tolerance ||
                second_parameter < -intersection_tolerance ||
                second_parameter > 1.0 + intersection_tolerance) {
                continue;
            }
            if (!append_affine_boolean_parameter(
                    first_parameters[first_edge],
                    first_parameter_counts[first_edge],
                    first_parameter) ||
                !append_affine_boolean_parameter(
                    second_parameters[second_edge],
                    second_parameter_counts[second_edge],
                    second_parameter)) {
                return not_implemented;
            }
        }
    }
    for (std::size_t edge = 0U; edge < 4U; ++edge) {
        std::sort(
            first_parameters[edge].begin(),
            first_parameters[edge].begin() +
                static_cast<std::ptrdiff_t>(first_parameter_counts[edge]));
        std::sort(
            second_parameters[edge].begin(),
            second_parameters[edge].begin() +
                static_cast<std::ptrdiff_t>(second_parameter_counts[edge]));
    }

    std::array<affine_boolean_segment, 64U> segments{};
    std::size_t segment_count = 0U;
    const auto evaluate_mode = [mode](
                                   bool in_first,
                                   bool in_second) noexcept {
        switch (mode) {
        case combine_mode::union_value:
            return in_first || in_second;
        case combine_mode::intersect:
            return in_first && in_second;
        case combine_mode::xor_value:
            return in_first != in_second;
        case combine_mode::exclude:
            return in_first && !in_second;
        }
        return false;
    };
    const auto classify_other_sides = [](
                                          const rectangle_vertices& other,
                                          point_2f source_start,
                                          point_2f source_end,
                                          point_2f midpoint,
                                          convex_point_relation relation,
                                          bool& inside_left,
                                          bool& inside_right) noexcept {
        if (relation != convex_point_relation::boundary) {
            inside_left = relation == convex_point_relation::inside;
            inside_right = inside_left;
            return true;
        }

        const double source_x =
            static_cast<double>(source_end.x) - source_start.x;
        const double source_y =
            static_cast<double>(source_end.y) - source_start.y;
        const double coordinate_tolerance =
            affine_boolean_tolerance(other, midpoint);
        for (std::size_t edge = 0U; edge < other.size(); ++edge) {
            const point_2f other_start = other[edge];
            const point_2f other_end = other[(edge + 1U) % other.size()];
            const double other_x =
                static_cast<double>(other_end.x) - other_start.x;
            const double other_y =
                static_cast<double>(other_end.y) - other_start.y;
            const double other_length = std::hypot(other_x, other_y);
            if (std::abs(edge_cross(other_start, other_end, midpoint)) >
                coordinate_tolerance * std::max(1.0, other_length)) {
                continue;
            }
            const double midpoint_x =
                static_cast<double>(midpoint.x) - other_start.x;
            const double midpoint_y =
                static_cast<double>(midpoint.y) - other_start.y;
            const double projection =
                midpoint_x * other_x + midpoint_y * other_y;
            const double squared_length =
                other_x * other_x + other_y * other_y;
            const double projection_tolerance =
                coordinate_tolerance * std::max(1.0, other_length);
            if (projection < -projection_tolerance ||
                projection > squared_length + projection_tolerance) {
                continue;
            }
            const double direction = source_x * other_x + source_y * other_y;
            if (direction == 0.0) {
                continue;
            }
            inside_left = direction > 0.0;
            inside_right = !inside_left;
            return true;
        }
        return false;
    };
    const auto append_boundary_segment = [&](point_2f start, point_2f end) {
        const double tolerance = std::max(
            affine_boolean_tolerance(first, start),
            affine_boolean_tolerance(second, start));
        for (std::size_t index = 0U; index < segment_count; ++index) {
            if (same_affine_boolean_point(
                    segments[index].start, start, tolerance) &&
                same_affine_boolean_point(
                    segments[index].end, end, tolerance)) {
                return true;
            }
        }
        if (segment_count >= segments.size()) {
            return false;
        }
        segments[segment_count++] = {start, end, false};
        return true;
    };
    const auto append_segments = [&](const rectangle_vertices& source,
                                     const rectangle_vertices& other,
                                     const auto& parameters,
                                     const auto& parameter_counts,
                                     bool first_operand) {
        for (std::size_t edge = 0U; edge < 4U; ++edge) {
            const point_2f edge_start = source[edge];
            const point_2f edge_end = source[(edge + 1U) % 4U];
            for (std::size_t part = 0U;
                 part + 1U < parameter_counts[edge];
                 ++part) {
                const double start_parameter = parameters[edge][part];
                const double end_parameter = parameters[edge][part + 1U];
                if (end_parameter - start_parameter <=
                    intersection_tolerance) {
                    continue;
                }
                const point_2f start = interpolate_affine_boolean_point(
                    edge_start, edge_end, start_parameter);
                const point_2f end = interpolate_affine_boolean_point(
                    edge_start, edge_end, end_parameter);
                const point_2f midpoint = interpolate_affine_boolean_point(
                    edge_start,
                    edge_end,
                    (start_parameter + end_parameter) * 0.5);
                const convex_point_relation relation =
                    classify_convex_point(other, midpoint);
                bool other_inside_left = false;
                bool other_inside_right = false;
                if (!classify_other_sides(
                        other,
                        start,
                        end,
                        midpoint,
                        relation,
                        other_inside_left,
                        other_inside_right)) {
                    return false;
                }
                const bool first_inside_left = first_operand
                    ? true
                    : other_inside_left;
                const bool first_inside_right = first_operand
                    ? false
                    : other_inside_right;
                const bool second_inside_left = first_operand
                    ? other_inside_left
                    : true;
                const bool second_inside_right = first_operand
                    ? other_inside_right
                    : false;
                const bool result_inside_left = evaluate_mode(
                    first_inside_left, second_inside_left);
                const bool result_inside_right = evaluate_mode(
                    first_inside_right, second_inside_right);
                if (result_inside_left == result_inside_right) {
                    continue;
                }
                if (!append_boundary_segment(
                        result_inside_left ? start : end,
                        result_inside_left ? end : start)) {
                    return false;
                }
            }
        }
        return true;
    };
    if (!append_segments(
            first,
            second,
            first_parameters,
            first_parameter_counts,
            true) ||
        !append_segments(
            second,
            first,
            second_parameters,
            second_parameter_counts,
            false)) {
        return not_implemented;
    }

    std::array<std::array<point_2f, 64U>, 8U> contours{};
    std::array<std::size_t, 8U> contour_point_counts{};
    std::size_t contour_count = 0U;
    constexpr double pi = 3.1415926535897932384626433832795;
    for (std::size_t first_segment = 0U;
         first_segment < segment_count;
         ++first_segment) {
        if (segments[first_segment].used) {
            continue;
        }
        if (contour_count >= contours.size()) {
            return not_implemented;
        }
        auto& points = contours[contour_count];
        std::size_t point_count = 1U;
        affine_boolean_segment* current = &segments[first_segment];
        current->used = true;
        points[0U] = current->start;
        const double point_tolerance = std::max(
            affine_boolean_tolerance(first, current->start),
            affine_boolean_tolerance(second, current->start));
        while (!same_affine_boolean_point(
            current->end, points[0U], point_tolerance)) {
            if (point_count >= points.size()) {
                return failure;
            }
            points[point_count++] = current->end;
            affine_boolean_segment* next = nullptr;
            double best_angle = std::numeric_limits<double>::infinity();
            const double incoming_x =
                static_cast<double>(current->end.x) - current->start.x;
            const double incoming_y =
                static_cast<double>(current->end.y) - current->start.y;
            for (std::size_t candidate_index = 0U;
                 candidate_index < segment_count;
                 ++candidate_index) {
                auto& candidate_segment = segments[candidate_index];
                if (candidate_segment.used ||
                    !same_affine_boolean_point(
                        candidate_segment.start,
                        current->end,
                        point_tolerance)) {
                    continue;
                }
                const double outgoing_x =
                    static_cast<double>(candidate_segment.end.x) -
                    candidate_segment.start.x;
                const double outgoing_y =
                    static_cast<double>(candidate_segment.end.y) -
                    candidate_segment.start.y;
                double angle = std::atan2(
                    incoming_x * outgoing_y - incoming_y * outgoing_x,
                    incoming_x * outgoing_x + incoming_y * outgoing_y);
                if (angle <= 0.0) {
                    angle += 2.0 * pi;
                }
                if (angle < best_angle) {
                    best_angle = angle;
                    next = &candidate_segment;
                }
            }
            if (next == nullptr) {
                return failure;
            }
            next->used = true;
            current = next;
        }
        if (point_count < 3U) {
            return failure;
        }
        contour_point_counts[contour_count++] = point_count;
    }

    sink->SetFillMode(fill_mode::alternate);
    sink->SetSegmentFlags(path_segment::force_unstroked);
    for (std::size_t contour = 0U; contour < contour_count; ++contour) {
        const auto& points = contours[contour];
        const std::size_t point_count = contour_point_counts[contour];
        sink->BeginFigure(points[0U], figure_begin::filled);
        sink->AddLines(
            points.data() + 1U,
            static_cast<std::uint32_t>(point_count - 1U));
        sink->AddLines(points.data(), 1U);
        sink->EndFigure(figure_end::closed);
    }
    return com::ok;
}

[[nodiscard]] com::result combine_rectangle_with_geometry(
    factory* owner,
    const rectangle_f& rectangle,
    geometry* candidate,
    combine_mode mode,
    const matrix_3x2_f* candidate_transform,
    float flattening_tolerance,
    simplified_geometry_sink* sink) noexcept
{
    if (sink == nullptr) {
        return com::pointer_error;
    }
    if (candidate == nullptr ||
        (mode != combine_mode::union_value &&
            mode != combine_mode::intersect && mode != combine_mode::xor_value &&
            mode != combine_mode::exclude) ||
        !std::isfinite(flattening_tolerance) ||
        flattening_tolerance <= 0.0F ||
        !core::valid_transform(candidate_transform)) {
        return com::invalid_argument;
    }
    if (rectangle.right <= rectangle.left ||
        rectangle.bottom <= rectangle.top) {
        return not_implemented;
    }
    rectangle_f other{};
    const com::result rectangle_result = get_axis_aligned_rectangle(
        owner, candidate, candidate_transform, 0U, &other);
    if (com::failed(rectangle_result)) {
        return rectangle_result;
    }
    if (other.right <= other.left || other.bottom <= other.top) {
        return not_implemented;
    }

    std::array<float, 4U> x_values{
        rectangle.left, rectangle.right, other.left, other.right};
    std::array<float, 4U> y_values{
        rectangle.top, rectangle.bottom, other.top, other.bottom};
    std::sort(x_values.begin(), x_values.end());
    std::sort(y_values.begin(), y_values.end());
    const std::size_t x_count = static_cast<std::size_t>(
        std::unique(x_values.begin(), x_values.end()) - x_values.begin());
    const std::size_t y_count = static_cast<std::size_t>(
        std::unique(y_values.begin(), y_values.end()) - y_values.begin());
    std::array<std::array<bool, 3U>, 3U> selected{};
    for (std::size_t y = 0U; y + 1U < y_count; ++y) {
        for (std::size_t x = 0U; x + 1U < x_count; ++x) {
            const double center_x =
                (static_cast<double>(x_values[x]) + x_values[x + 1U]) * 0.5;
            const double center_y =
                (static_cast<double>(y_values[y]) + y_values[y + 1U]) * 0.5;
            const bool in_first =
                center_x > rectangle.left && center_x < rectangle.right &&
                center_y > rectangle.top && center_y < rectangle.bottom;
            const bool in_second =
                center_x > other.left && center_x < other.right &&
                center_y > other.top && center_y < other.bottom;
            switch (mode) {
            case combine_mode::union_value:
                selected[y][x] = in_first || in_second;
                break;
            case combine_mode::intersect:
                selected[y][x] = in_first && in_second;
                break;
            case combine_mode::xor_value:
                selected[y][x] = in_first != in_second;
                break;
            case combine_mode::exclude:
                selected[y][x] = in_first && !in_second;
                break;
            }
        }
    }

    std::array<std::array<std::int8_t, 3U>, 3U> labels{};
    for (auto& row : labels) {
        row.fill(-1);
    }
    std::array<std::uint8_t, 9U> queue_x{};
    std::array<std::uint8_t, 9U> queue_y{};
    std::int8_t component_count = 0;
    constexpr std::array<std::int8_t, 4U> offsets_x{-1, 1, 0, 0};
    constexpr std::array<std::int8_t, 4U> offsets_y{0, 0, -1, 1};
    for (std::size_t start_y = 0U; start_y + 1U < y_count; ++start_y) {
        for (std::size_t start_x = 0U; start_x + 1U < x_count; ++start_x) {
            if (!selected[start_y][start_x] ||
                labels[start_y][start_x] >= 0) {
                continue;
            }
            std::size_t queue_begin = 0U;
            std::size_t queue_end = 1U;
            queue_x[0U] = static_cast<std::uint8_t>(start_x);
            queue_y[0U] = static_cast<std::uint8_t>(start_y);
            labels[start_y][start_x] = component_count;
            while (queue_begin < queue_end) {
                const std::int8_t x = static_cast<std::int8_t>(
                    queue_x[queue_begin]);
                const std::int8_t y = static_cast<std::int8_t>(
                    queue_y[queue_begin]);
                ++queue_begin;
                for (std::size_t direction = 0U;
                     direction < offsets_x.size();
                     ++direction) {
                    const std::int8_t next_x = x + offsets_x[direction];
                    const std::int8_t next_y = y + offsets_y[direction];
                    if (next_x < 0 || next_y < 0 ||
                        next_x >= static_cast<std::int8_t>(x_count - 1U) ||
                        next_y >= static_cast<std::int8_t>(y_count - 1U) ||
                        !selected[static_cast<std::size_t>(next_y)]
                            [static_cast<std::size_t>(next_x)] ||
                        labels[static_cast<std::size_t>(next_y)]
                            [static_cast<std::size_t>(next_x)] >= 0) {
                        continue;
                    }
                    labels[static_cast<std::size_t>(next_y)]
                        [static_cast<std::size_t>(next_x)] = component_count;
                    queue_x[queue_end] = static_cast<std::uint8_t>(next_x);
                    queue_y[queue_end] = static_cast<std::uint8_t>(next_y);
                    ++queue_end;
                }
            }
            ++component_count;
        }
    }

    sink->SetFillMode(fill_mode::alternate);
    sink->SetSegmentFlags(path_segment::force_unstroked);
    for (std::int8_t component = 0; component < component_count; ++component) {
        std::array<orthogonal_edge, 36U> edges{};
        std::size_t edge_count = 0U;
        const auto append_edge = [&](std::size_t start_x,
                                     std::size_t start_y,
                                     std::size_t end_x,
                                     std::size_t end_y) {
            edges[edge_count++] = {
                static_cast<std::uint8_t>(start_x),
                static_cast<std::uint8_t>(start_y),
                static_cast<std::uint8_t>(end_x),
                static_cast<std::uint8_t>(end_y),
                false};
        };
        for (std::size_t y = 0U; y + 1U < y_count; ++y) {
            for (std::size_t x = 0U; x + 1U < x_count; ++x) {
                if (labels[y][x] != component) {
                    continue;
                }
                if (y == 0U || labels[y - 1U][x] != component) {
                    append_edge(x, y, x + 1U, y);
                }
                if (x + 2U > x_count - 1U ||
                    labels[y][x + 1U] != component) {
                    append_edge(x + 1U, y, x + 1U, y + 1U);
                }
                if (y + 2U > y_count - 1U ||
                    labels[y + 1U][x] != component) {
                    append_edge(x + 1U, y + 1U, x, y + 1U);
                }
                if (x == 0U || labels[y][x - 1U] != component) {
                    append_edge(x, y + 1U, x, y);
                }
            }
        }
        for (std::size_t first_edge = 0U;
             first_edge < edge_count;
             ++first_edge) {
            if (edges[first_edge].used) {
                continue;
            }
            orthogonal_edge* current = &edges[first_edge];
            current->used = true;
            const std::uint8_t first_x = current->start_x;
            const std::uint8_t first_y = current->start_y;
            std::array<std::array<std::uint8_t, 2U>, 36U> vertices{};
            std::size_t vertex_count = 1U;
            vertices[0U] = {first_x, first_y};
            while (current->end_x != first_x || current->end_y != first_y) {
                vertices[vertex_count++] = {
                    current->end_x, current->end_y};
                orthogonal_edge* next = nullptr;
                for (std::size_t candidate_edge = 0U;
                     candidate_edge < edge_count;
                     ++candidate_edge) {
                    if (!edges[candidate_edge].used &&
                        edges[candidate_edge].start_x == current->end_x &&
                        edges[candidate_edge].start_y == current->end_y) {
                        next = &edges[candidate_edge];
                        break;
                    }
                }
                if (next == nullptr) {
                    return failure;
                }
                next->used = true;
                current = next;
            }
            std::array<point_2f, 36U> compact{};
            std::size_t compact_count = 0U;
            for (std::size_t index = 0U; index < vertex_count; ++index) {
                const auto& previous = vertices[
                    (index + vertex_count - 1U) % vertex_count];
                const auto& value = vertices[index];
                const auto& next = vertices[(index + 1U) % vertex_count];
                const bool vertical =
                    previous[0U] == value[0U] &&
                    value[0U] == next[0U];
                const bool horizontal =
                    previous[1U] == value[1U] &&
                    value[1U] == next[1U];
                if (!vertical && !horizontal) {
                    compact[compact_count++] = {
                        x_values[value[0U]], y_values[value[1U]]};
                }
            }
            if (compact_count < 4U) {
                return failure;
            }
            sink->BeginFigure(compact[0U], figure_begin::filled);
            sink->AddLines(
                compact.data() + 1U,
                static_cast<std::uint32_t>(compact_count - 1U));
            sink->AddLines(compact.data(), 1U);
            sink->EndFigure(figure_end::closed);
        }
    }
    return com::ok;
}

[[nodiscard]] com::result get_rectangle_widened_bounds_impl(
    factory* owner,
    const rectangle_f& rectangle,
    float stroke_width,
    stroke_style* style,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    rectangle_f* bounds) noexcept
{
    if (bounds == nullptr) {
        return com::pointer_error;
    }
    *bounds = {};
    if (!std::isfinite(stroke_width) || stroke_width < 0.0F ||
        !std::isfinite(flattening_tolerance) ||
        flattening_tolerance <= 0.0F ||
        !core::valid_transform(world_transform)) {
        return com::invalid_argument;
    }
    if (style != nullptr) {
        factory* raw_factory = nullptr;
        style->GetFactory(&raw_factory);
        com::pointer<factory> style_factory;
        style_factory.attach(raw_factory);
        if (style_factory.get() != owner) {
            return wrong_factory;
        }
    }
    if (rectangle.right <= rectangle.left ||
        rectangle.bottom <= rectangle.top) {
        return not_implemented;
    }
    bool selected = false;
    const com::result selection = select_rectangle_stroke_path(
        owner, stroke_width, style, world_transform, flattening_tolerance, selected);
    if (com::failed(selection)) {
        return selection;
    }
    if (selected) {
        com::pointer<path_geometry> path;
        const com::result creation = create_rectangle_path_geometry(owner, rectangle, path);
        if (com::failed(creation)) {
            return creation;
        }
        rectangle_f candidate{};
        const com::result status = path->GetWidenedBounds(
            stroke_width, style, world_transform, flattening_tolerance, &candidate);
        if (com::succeeded(status)) {
            *bounds = candidate;
        }
        return status;
    }
    if (style != nullptr && style->GetDashStyle() != dash_style::solid) {
        return not_implemented;
    }
    const double half_width = static_cast<double>(stroke_width) * 0.5;
    const std::array<double, 4U> expanded{
        static_cast<double>(rectangle.left) - half_width,
        static_cast<double>(rectangle.top) - half_width,
        static_cast<double>(rectangle.right) + half_width,
        static_cast<double>(rectangle.bottom) + half_width};
    constexpr double maximum =
        static_cast<double>(std::numeric_limits<float>::max());
    for (const double value : expanded) {
        if (!std::isfinite(value) || std::abs(value) > maximum) {
            return com::invalid_argument;
        }
    }
    return core::rectangle_geometry({
        static_cast<float>(expanded[0U]),
        static_cast<float>(expanded[1U]),
        static_cast<float>(expanded[2U]),
        static_cast<float>(expanded[3U])})
        .bounds(world_transform, bounds);
}

[[nodiscard]] bool convex_rectangle_contains(
    const std::array<point_2f, 4U>& points,
    point_2f point,
    bool include_boundary) noexcept
{
    bool positive = false;
    bool negative = false;
    bool boundary = false;
    for (std::size_t index = 0U; index < points.size(); ++index) {
        const auto& start = points[index];
        const auto& end = points[(index + 1U) % points.size()];
        const double cross =
            (static_cast<double>(end.x) - start.x) *
                (static_cast<double>(point.y) - start.y) -
            (static_cast<double>(end.y) - start.y) *
                (static_cast<double>(point.x) - start.x);
        positive = positive || cross > 0.0;
        negative = negative || cross < 0.0;
        boundary = boundary || cross == 0.0;
    }
    return !(positive && negative) && (include_boundary || !boundary);
}

[[nodiscard]] com::result rectangle_stroke_contains_point_impl(
    factory* owner,
    const rectangle_f& rectangle,
    point_2f point,
    float stroke_width,
    stroke_style* style,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    std::int32_t* contains) noexcept
{
    if (contains == nullptr) {
        return com::pointer_error;
    }
    *contains = 0;
    if (!std::isfinite(point.x) || !std::isfinite(point.y) ||
        !std::isfinite(stroke_width) || stroke_width < 0.0F ||
        !std::isfinite(flattening_tolerance) ||
        flattening_tolerance <= 0.0F ||
        !core::valid_transform(world_transform)) {
        return com::invalid_argument;
    }
    bool selected = false;
    const com::result selection = select_rectangle_stroke_path(
        owner, stroke_width, style, world_transform, flattening_tolerance, selected);
    if (com::failed(selection)) {
        return selection;
    }
    if (selected && rectangle.right > rectangle.left && rectangle.bottom > rectangle.top) {
        com::pointer<path_geometry> path;
        const com::result creation = create_rectangle_path_geometry(owner, rectangle, path);
        if (com::failed(creation)) {
            return creation;
        }
        std::int32_t candidate = 0;
        const com::result status = path->StrokeContainsPoint(
            point, stroke_width, style, world_transform, flattening_tolerance, &candidate);
        if (com::succeeded(status)) {
            *contains = candidate;
        }
        return status;
    }
    if (style != nullptr || rectangle.right <= rectangle.left ||
        rectangle.bottom <= rectangle.top) {
        return not_implemented;
    }
    if (world_transform != nullptr) {
        const double determinant =
            static_cast<double>(world_transform->m11) *
                world_transform->m22 -
            static_cast<double>(world_transform->m12) *
                world_transform->m21;
        if (determinant == 0.0) {
            return not_implemented;
        }
    }
    const double half_width = static_cast<double>(stroke_width) * 0.5;
    const std::array<double, 4U> outer_values{
        static_cast<double>(rectangle.left) - half_width,
        static_cast<double>(rectangle.top) - half_width,
        static_cast<double>(rectangle.right) + half_width,
        static_cast<double>(rectangle.bottom) + half_width};
    constexpr double maximum =
        static_cast<double>(std::numeric_limits<float>::max());
    for (const double value : outer_values) {
        if (!std::isfinite(value) || std::abs(value) > maximum) {
            return com::invalid_argument;
        }
    }
    std::array<point_2f, 4U> outer{};
    const com::result outer_result = core::rectangle_geometry({
        static_cast<float>(outer_values[0U]),
        static_cast<float>(outer_values[1U]),
        static_cast<float>(outer_values[2U]),
        static_cast<float>(outer_values[3U])})
        .vertices(world_transform, outer);
    if (com::failed(outer_result)) {
        return outer_result;
    }
    if (!convex_rectangle_contains(outer, point, true)) {
        return com::ok;
    }
    const double inner_left =
        static_cast<double>(rectangle.left) + half_width;
    const double inner_top =
        static_cast<double>(rectangle.top) + half_width;
    const double inner_right =
        static_cast<double>(rectangle.right) - half_width;
    const double inner_bottom =
        static_cast<double>(rectangle.bottom) - half_width;
    if (inner_right <= inner_left || inner_bottom <= inner_top) {
        *contains = 1;
        return com::ok;
    }
    std::array<point_2f, 4U> inner{};
    const com::result inner_result = core::rectangle_geometry({
        static_cast<float>(inner_left),
        static_cast<float>(inner_top),
        static_cast<float>(inner_right),
        static_cast<float>(inner_bottom)})
        .vertices(world_transform, inner);
    if (com::failed(inner_result)) {
        return inner_result;
    }
    *contains = convex_rectangle_contains(inner, point, false) ? 0 : 1;
    return com::ok;
}

[[nodiscard]] com::result widen_rectangle_impl(
    factory* owner,
    const rectangle_f& rectangle,
    float stroke_width,
    stroke_style* style,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    simplified_geometry_sink* sink) noexcept
{
    if (sink == nullptr) {
        return com::pointer_error;
    }
    if (!std::isfinite(stroke_width) || stroke_width < 0.0F ||
        !std::isfinite(flattening_tolerance) ||
        flattening_tolerance <= 0.0F ||
        !core::valid_transform(world_transform)) {
        return com::invalid_argument;
    }
    bool selected = false;
    const com::result selection = select_rectangle_stroke_path(
        owner, stroke_width, style, world_transform, flattening_tolerance, selected);
    if (com::failed(selection)) {
        return selection;
    }
    if (selected && rectangle.right > rectangle.left && rectangle.bottom > rectangle.top) {
        com::pointer<path_geometry> path;
        const com::result creation = create_rectangle_path_geometry(owner, rectangle, path);
        return com::failed(creation) ? creation : path->Widen(
            stroke_width, style, world_transform, flattening_tolerance, sink);
    }
    if (style != nullptr || rectangle.right <= rectangle.left ||
        rectangle.bottom <= rectangle.top) {
        return not_implemented;
    }
    const double half_width = static_cast<double>(stroke_width) * 0.5;
    const std::array<double, 4U> outer_values{
        static_cast<double>(rectangle.left) - half_width,
        static_cast<double>(rectangle.top) - half_width,
        static_cast<double>(rectangle.right) + half_width,
        static_cast<double>(rectangle.bottom) + half_width};
    constexpr double maximum =
        static_cast<double>(std::numeric_limits<float>::max());
    for (const double value : outer_values) {
        if (!std::isfinite(value) || std::abs(value) > maximum) {
            return com::invalid_argument;
        }
    }
    std::array<point_2f, 4U> outer{};
    const com::result outer_result = core::rectangle_geometry({
        static_cast<float>(outer_values[0U]),
        static_cast<float>(outer_values[1U]),
        static_cast<float>(outer_values[2U]),
        static_cast<float>(outer_values[3U])})
        .vertices(world_transform, outer);
    if (com::failed(outer_result)) {
        return outer_result;
    }
    sink->SetFillMode(fill_mode::alternate);
    sink->BeginFigure(outer[0U], figure_begin::filled);
    sink->AddLines(outer.data() + 1U, 3U);
    sink->EndFigure(figure_end::closed);

    const double inner_left =
        static_cast<double>(rectangle.left) + half_width;
    const double inner_top =
        static_cast<double>(rectangle.top) + half_width;
    const double inner_right =
        static_cast<double>(rectangle.right) - half_width;
    const double inner_bottom =
        static_cast<double>(rectangle.bottom) - half_width;
    if (inner_right <= inner_left || inner_bottom <= inner_top) {
        return com::ok;
    }
    std::array<point_2f, 4U> inner{};
    const com::result inner_result = core::rectangle_geometry({
        static_cast<float>(inner_left),
        static_cast<float>(inner_top),
        static_cast<float>(inner_right),
        static_cast<float>(inner_bottom)})
        .vertices(world_transform, inner);
    if (com::failed(inner_result)) {
        return inner_result;
    }
    sink->BeginFigure(inner[0U], figure_begin::filled);
    sink->AddLines(inner.data() + 1U, 3U);
    sink->EndFigure(figure_end::closed);
    return com::ok;
}

[[nodiscard]] com::result widen_transformed_rectangle_impl(
    const rectangle_f& rectangle,
    float stroke_width,
    stroke_style* style,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    simplified_geometry_sink* sink) noexcept
{
    if (sink == nullptr) {
        return com::pointer_error;
    }
    if (!std::isfinite(stroke_width) || stroke_width < 0.0F ||
        !std::isfinite(flattening_tolerance) ||
        flattening_tolerance <= 0.0F ||
        !core::valid_transform(world_transform)) {
        return com::invalid_argument;
    }
    if (style != nullptr || rectangle.right <= rectangle.left ||
        rectangle.bottom <= rectangle.top) {
        return not_implemented;
    }
    if (stroke_width == 0.0F) {
        sink->SetFillMode(fill_mode::winding);
        return com::ok;
    }
    const double half_width = static_cast<double>(stroke_width) * 0.5;
    const double outer_left =
        static_cast<double>(rectangle.left) - half_width;
    const double outer_top =
        static_cast<double>(rectangle.top) - half_width;
    const double outer_right =
        static_cast<double>(rectangle.right) + half_width;
    const double outer_bottom =
        static_cast<double>(rectangle.bottom) + half_width;
    const double inner_left =
        static_cast<double>(rectangle.left) + half_width;
    const double inner_top =
        static_cast<double>(rectangle.top) + half_width;
    const double inner_right =
        static_cast<double>(rectangle.right) - half_width;
    const double inner_bottom =
        static_cast<double>(rectangle.bottom) - half_width;
    constexpr double maximum =
        static_cast<double>(std::numeric_limits<float>::max());
    const std::array<double, 8U> bounds{
        outer_left,
        outer_top,
        outer_right,
        outer_bottom,
        inner_left,
        inner_top,
        inner_right,
        inner_bottom};
    for (const double value : bounds) {
        if (!std::isfinite(value) || std::abs(value) > maximum) {
            return com::invalid_argument;
        }
    }
    if (inner_right <= inner_left || inner_bottom <= inner_top) {
        return not_implemented;
    }

    const double left = static_cast<double>(rectangle.left);
    const double top = static_cast<double>(rectangle.top);
    const double right = static_cast<double>(rectangle.right);
    const double bottom = static_cast<double>(rectangle.bottom);
    std::array<point_2f, 27U> points{{
        {static_cast<float>(left), static_cast<float>(inner_top)},
        {static_cast<float>(left), static_cast<float>(outer_top)},
        {static_cast<float>(right), static_cast<float>(outer_top)},
        {static_cast<float>(outer_right), static_cast<float>(outer_top)},
        {static_cast<float>(outer_right), static_cast<float>(top)},
        {static_cast<float>(outer_right), static_cast<float>(bottom)},
        {static_cast<float>(outer_right), static_cast<float>(outer_bottom)},
        {static_cast<float>(right), static_cast<float>(outer_bottom)},
        {static_cast<float>(left), static_cast<float>(outer_bottom)},
        {static_cast<float>(outer_left), static_cast<float>(outer_bottom)},
        {static_cast<float>(outer_left), static_cast<float>(bottom)},
        {static_cast<float>(outer_left), static_cast<float>(top)},
        {static_cast<float>(outer_left), static_cast<float>(outer_top)},
        {static_cast<float>(left), static_cast<float>(outer_top)},
        {static_cast<float>(left), static_cast<float>(inner_top)},
        {static_cast<float>(left), static_cast<float>(top)},
        {static_cast<float>(inner_left), static_cast<float>(top)},
        {static_cast<float>(inner_left), static_cast<float>(bottom)},
        {static_cast<float>(left), static_cast<float>(bottom)},
        {static_cast<float>(left), static_cast<float>(inner_bottom)},
        {static_cast<float>(right), static_cast<float>(inner_bottom)},
        {static_cast<float>(right), static_cast<float>(bottom)},
        {static_cast<float>(inner_right), static_cast<float>(bottom)},
        {static_cast<float>(inner_right), static_cast<float>(top)},
        {static_cast<float>(right), static_cast<float>(top)},
        {static_cast<float>(right), static_cast<float>(inner_top)},
        {static_cast<float>(left), static_cast<float>(inner_top)},
    }};
    if (world_transform != nullptr) {
        for (point_2f& point : points) {
            const double x =
                static_cast<double>(point.x) * world_transform->m11 +
                static_cast<double>(point.y) * world_transform->m21 +
                world_transform->m31;
            const double y =
                static_cast<double>(point.x) * world_transform->m12 +
                static_cast<double>(point.y) * world_transform->m22 +
                world_transform->m32;
            if (!std::isfinite(x) || !std::isfinite(y) ||
                std::abs(x) > maximum || std::abs(y) > maximum) {
                return com::invalid_argument;
            }
            point = {static_cast<float>(x), static_cast<float>(y)};
        }
    }
    sink->SetFillMode(fill_mode::winding);
    sink->BeginFigure(points[0U], figure_begin::filled);
    sink->AddLines(points.data() + 1U, 26U);
    sink->EndFigure(figure_end::open);
    return com::ok;
}

class portable_solid_color_brush final : public solid_color_brush {
public:
    portable_solid_color_brush(
        factory* owner,
        color_f color,
        brush_properties properties) noexcept
        : owner_(owner),
          color_(color),
          opacity_(properties.opacity),
          transform_(properties.transform)
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, resource_interface_id) ||
            com::guid_equal(interface_id, brush_interface_id) ||
            com::guid_equal(interface_id, solid_color_brush_interface_id)) {
            *value = static_cast<solid_color_brush*>(this);
            AddRef();
            return com::ok;
        }
        return com::no_interface;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    void PROGPU_NATIVE_COM_CALL GetFactory(factory** value) const
        noexcept override
    {
        if (value == nullptr) {
            return;
        }
        *value = owner_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    void PROGPU_NATIVE_COM_CALL SetOpacity(float opacity) noexcept override
    {
        if (!valid_opacity(opacity)) {
            return;
        }
        const std::lock_guard lock(mutex_);
        opacity_ = opacity;
    }

    void PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept override
    {
        if (transform == nullptr || !core::valid_transform(transform)) {
            return;
        }
        const std::lock_guard lock(mutex_);
        transform_ = *transform;
    }

    float PROGPU_NATIVE_COM_CALL GetOpacity() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return opacity_;
    }

    void PROGPU_NATIVE_COM_CALL GetTransform(
        matrix_3x2_f* transform) const noexcept override
    {
        if (transform == nullptr) {
            return;
        }
        const std::lock_guard lock(mutex_);
        *transform = transform_;
    }

    void PROGPU_NATIVE_COM_CALL SetColor(
        const color_f* color) noexcept override
    {
        if (color == nullptr || !valid_color(*color)) {
            return;
        }
        const std::lock_guard lock(mutex_);
        color_ = *color;
    }

    color_f PROGPU_NATIVE_COM_CALL GetColor() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return color_;
    }

    [[nodiscard]] static bool valid_color(const color_f& color) noexcept
    {
        return std::isfinite(color.red) && std::isfinite(color.green) &&
            std::isfinite(color.blue) && std::isfinite(color.alpha);
    }

    [[nodiscard]] static bool valid_opacity(float opacity) noexcept
    {
        return std::isfinite(opacity) && opacity >= 0.0F && opacity <= 1.0F;
    }

private:
    friend class com::atomic_reference_count<portable_solid_color_brush>;
    ~portable_solid_color_brush() = default;

    com::atomic_reference_count<portable_solid_color_brush> reference_count_;
    com::pointer<factory> owner_;
    mutable std::mutex mutex_;
    color_f color_{};
    float opacity_ = 1.0F;
    matrix_3x2_f transform_{};
};

class portable_rectangle_geometry final : public rectangle_geometry {
public:
    portable_rectangle_geometry(
        factory* owner,
        rectangle_f rectangle) noexcept
        : owner_(owner), geometry_(rectangle)
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, resource_interface_id) ||
            com::guid_equal(interface_id, geometry_interface_id) ||
            com::guid_equal(interface_id, rectangle_geometry_interface_id)) {
            *value = static_cast<rectangle_geometry*>(this);
            AddRef();
            return com::ok;
        }
        return com::no_interface;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    void PROGPU_NATIVE_COM_CALL GetFactory(factory** value) const
        noexcept override
    {
        if (value == nullptr) {
            return;
        }
        *value = owner_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    com::result PROGPU_NATIVE_COM_CALL GetBounds(
        const matrix_3x2_f* world_transform,
        rectangle_f* bounds) const noexcept override
    {
        return geometry_.bounds(world_transform, bounds);
    }

    com::result PROGPU_NATIVE_COM_CALL GetWidenedBounds(
        float stroke_width,
        stroke_style* style,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        rectangle_f* bounds) const noexcept override
    {
        return detail::get_rectangle_widened_bounds(
            owner_.get(),
            geometry_.rectangle(),
            stroke_width,
            style,
            world_transform,
            flattening_tolerance,
            bounds);
    }

    com::result PROGPU_NATIVE_COM_CALL StrokeContainsPoint(
        point_2f point,
        float stroke_width,
        stroke_style* style,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        std::int32_t* contains) const noexcept override
    {
        return detail::rectangle_stroke_contains_point(
            owner_.get(),
            geometry_.rectangle(),
            point,
            stroke_width,
            style,
            world_transform,
            flattening_tolerance,
            contains);
    }

    com::result PROGPU_NATIVE_COM_CALL FillContainsPoint(
        point_2f point,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        std::int32_t* contains) const noexcept override
    {
        if (contains == nullptr) {
            return com::pointer_error;
        }
        std::uint32_t result = 0U;
        const com::result status = geometry_.fill_contains_point(
            point, world_transform, flattening_tolerance, &result);
        *contains = result == 0U ? 0 : 1;
        return status;
    }

    com::result PROGPU_NATIVE_COM_CALL CompareWithGeometry(
        geometry* candidate,
        const matrix_3x2_f* candidate_transform,
        float flattening_tolerance,
        geometry_relation* relation) const noexcept override
    {
        return detail::compare_rectangle(
            owner_.get(),
            geometry_.rectangle(),
            candidate,
            candidate_transform,
            flattening_tolerance,
            relation);
    }

    com::result PROGPU_NATIVE_COM_CALL Simplify(
        geometry_simplification_option option,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        simplified_geometry_sink* sink) const noexcept override
    {
        if (sink == nullptr) {
            return com::pointer_error;
        }
        if ((option != geometry_simplification_option::cubics_and_lines &&
                option != geometry_simplification_option::lines) ||
            !std::isfinite(flattening_tolerance) ||
            flattening_tolerance <= 0.0F) {
            return com::invalid_argument;
        }
        std::array<point_2f, 4U> points{};
        const com::result status = geometry_.vertices(
            world_transform, points);
        if (com::failed(status)) {
            return status;
        }
        sink->SetFillMode(fill_mode::winding);
        sink->SetSegmentFlags(path_segment::none);
        sink->BeginFigure(points[0U], figure_begin::filled);
        sink->AddLines(points.data() + 1U, 3U);
        sink->EndFigure(figure_end::closed);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL Tessellate(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        tessellation_sink* sink) const noexcept override
    {
        if (sink == nullptr) {
            return com::pointer_error;
        }
        std::array<triangle, 2U> triangles{};
        const com::result status = geometry_.tessellate(
            world_transform, flattening_tolerance, &triangles);
        if (com::failed(status)) {
            return status;
        }
        sink->AddTriangles(
            triangles.data(), static_cast<std::uint32_t>(triangles.size()));
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CombineWithGeometry(
        geometry* candidate,
        combine_mode mode,
        const matrix_3x2_f* candidate_transform,
        float flattening_tolerance,
        simplified_geometry_sink* sink) const noexcept override
    {
        return detail::combine_rectangle(
            owner_.get(),
            geometry_.rectangle(),
            candidate,
            mode,
            candidate_transform,
            flattening_tolerance,
            sink);
    }

    com::result PROGPU_NATIVE_COM_CALL Outline(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        simplified_geometry_sink* sink) const noexcept override
    {
        return detail::outline_rectangle(
            geometry_.rectangle(),
            world_transform,
            flattening_tolerance,
            sink);
    }

    com::result PROGPU_NATIVE_COM_CALL ComputeArea(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        float* area) const noexcept override
    {
        return geometry_.area(world_transform, flattening_tolerance, area);
    }

    com::result PROGPU_NATIVE_COM_CALL ComputeLength(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        float* length) const noexcept override
    {
        return geometry_.length(
            world_transform, flattening_tolerance, length);
    }

    com::result PROGPU_NATIVE_COM_CALL ComputePointAtLength(
        float length,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        point_2f* point,
        point_2f* unit_tangent) const noexcept override
    {
        return geometry_.point_at_length(
            length,
            world_transform,
            flattening_tolerance,
            point,
            unit_tangent);
    }

    com::result PROGPU_NATIVE_COM_CALL Widen(
        float stroke_width,
        stroke_style* style,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        simplified_geometry_sink* sink) const noexcept override
    {
        return detail::widen_rectangle(
            owner_.get(),
            geometry_.rectangle(),
            stroke_width,
            style,
            world_transform,
            flattening_tolerance,
            sink);
    }

    void PROGPU_NATIVE_COM_CALL GetRect(rectangle_f* rectangle) const
        noexcept override
    {
        if (rectangle != nullptr) {
            *rectangle = geometry_.rectangle();
        }
    }

private:
    friend class com::atomic_reference_count<portable_rectangle_geometry>;
    ~portable_rectangle_geometry() = default;

    com::atomic_reference_count<portable_rectangle_geometry> reference_count_;
    com::pointer<factory> owner_;
    core::rectangle_geometry geometry_;
};

class portable_transformed_geometry final : public transformed_geometry {
public:
    portable_transformed_geometry(
        factory* owner,
        geometry* source,
        matrix_3x2_f transform) noexcept
        : owner_(owner), source_(source), transform_(transform)
    {
    }

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, resource_interface_id) ||
            com::guid_equal(interface_id, geometry_interface_id) ||
            com::guid_equal(interface_id, transformed_geometry_interface_id)) {
            *value = static_cast<transformed_geometry*>(this);
            AddRef();
            return com::ok;
        }
        return com::no_interface;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    void PROGPU_NATIVE_COM_CALL GetFactory(factory** value) const
        noexcept override
    {
        if (value == nullptr) {
            return;
        }
        *value = owner_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    com::result PROGPU_NATIVE_COM_CALL GetBounds(
        const matrix_3x2_f* world_transform,
        rectangle_f* bounds) const noexcept override
    {
        matrix_3x2_f composed{};
        const com::result status = compose(world_transform, &composed);
        return com::failed(status)
            ? status
            : source_->GetBounds(&composed, bounds);
    }

    com::result PROGPU_NATIVE_COM_CALL GetWidenedBounds(
        float stroke_width,
        stroke_style* style,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        rectangle_f* bounds) const noexcept override
    {
        if (bounds == nullptr) {
            return com::pointer_error;
        }
        *bounds = {};
        com::pointer<path_geometry> styled_path;
        const com::result style_result = detail::create_transformed_rectangle_stroke_path(
            owner_.get(), source_.get(), transform_, stroke_width, style,
            world_transform, flattening_tolerance, styled_path.put());
        if (com::failed(style_result)) {
            return style_result;
        }
        if (styled_path) {
            rectangle_f candidate{};
            const com::result result = styled_path->GetWidenedBounds(
                stroke_width, style, world_transform, flattening_tolerance, &candidate);
            if (com::succeeded(result)) {
                *bounds = candidate;
            }
            return result;
        }
        rectangle_f transformed_rectangle{};
        const com::result rectangle_result =
            get_axis_preserving_rectangle(&transformed_rectangle);
        return com::failed(rectangle_result)
            ? rectangle_result
            : detail::get_rectangle_widened_bounds(
                  owner_.get(),
                  transformed_rectangle,
                  stroke_width,
                  style,
                  world_transform,
                  flattening_tolerance,
                  bounds);
    }

    com::result PROGPU_NATIVE_COM_CALL StrokeContainsPoint(
        point_2f point,
        float stroke_width,
        stroke_style* style,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        std::int32_t* contains) const noexcept override
    {
        if (contains == nullptr) {
            return com::pointer_error;
        }
        *contains = 0;
        if (style != nullptr && (!std::isfinite(point.x) || !std::isfinite(point.y))) {
            return com::invalid_argument;
        }
        com::pointer<path_geometry> styled_path;
        const com::result style_result = detail::create_transformed_rectangle_stroke_path(
            owner_.get(), source_.get(), transform_, stroke_width, style,
            world_transform, flattening_tolerance, styled_path.put());
        if (com::failed(style_result)) {
            return style_result;
        }
        if (styled_path) {
            std::int32_t candidate = 0;
            const com::result result = styled_path->StrokeContainsPoint(
                point, stroke_width, style, world_transform, flattening_tolerance, &candidate);
            if (com::succeeded(result)) {
                *contains = candidate;
            }
            return result;
        }
        rectangle_f transformed_rectangle{};
        const com::result rectangle_result =
            get_axis_preserving_rectangle(&transformed_rectangle);
        return com::failed(rectangle_result)
            ? rectangle_result
            : detail::rectangle_stroke_contains_point(
                  owner_.get(),
                  transformed_rectangle,
                  point,
                  stroke_width,
                  style,
                  world_transform,
                  flattening_tolerance,
                  contains);
    }

    com::result PROGPU_NATIVE_COM_CALL FillContainsPoint(
        point_2f point,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        std::int32_t* contains) const noexcept override
    {
        matrix_3x2_f composed{};
        const com::result status = compose(world_transform, &composed);
        return com::failed(status)
            ? status
            : source_->FillContainsPoint(
                  point, &composed, flattening_tolerance, contains);
    }

    com::result PROGPU_NATIVE_COM_CALL CompareWithGeometry(
        geometry* candidate,
        const matrix_3x2_f* candidate_transform,
        float flattening_tolerance,
        geometry_relation* relation) const noexcept override
    {
        if (relation == nullptr) {
            return com::pointer_error;
        }
        *relation = geometry_relation::unknown;
        rectangle_vertices first{};
        const com::result rectangle_result = get_rectangle_vertices(
            owner_.get(), source_.get(), &transform_, 0U, &first);
        if (com::succeeded(rectangle_result)) {
            const com::result fast_result =
                compare_rectangle_vertices_with_geometry(
                    owner_.get(),
                    first,
                    candidate,
                    candidate_transform,
                    flattening_tolerance,
                    relation);
            if (fast_result != not_implemented) {
                return fast_result;
            }
        } else if (rectangle_result != not_implemented) {
            return rectangle_result;
        }
        com::pointer<path_geometry> materialized;
        const com::result mat_status = materialize_transformed_path(
            flattening_tolerance, materialized);
        return com::failed(mat_status)
            ? mat_status
            : materialized->CompareWithGeometry(
                  candidate,
                  candidate_transform,
                  flattening_tolerance,
                  relation);
    }

    com::result PROGPU_NATIVE_COM_CALL Simplify(
        geometry_simplification_option option,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        simplified_geometry_sink* sink) const noexcept override
    {
        matrix_3x2_f composed{};
        const com::result status = compose(world_transform, &composed);
        return com::failed(status)
            ? status
            : source_->Simplify(
                  option, &composed, flattening_tolerance, sink);
    }

    com::result PROGPU_NATIVE_COM_CALL Tessellate(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        tessellation_sink* sink) const noexcept override
    {
        matrix_3x2_f composed{};
        const com::result status = compose(world_transform, &composed);
        return com::failed(status)
            ? status
            : source_->Tessellate(&composed, flattening_tolerance, sink);
    }

    com::result PROGPU_NATIVE_COM_CALL CombineWithGeometry(
        geometry* candidate,
        combine_mode mode,
        const matrix_3x2_f* candidate_transform,
        float flattening_tolerance,
        simplified_geometry_sink* sink) const noexcept override
    {
        rectangle_f transformed_rectangle{};
        const com::result rectangle_result =
            get_axis_preserving_rectangle(&transformed_rectangle);
        if (com::succeeded(rectangle_result)) {
            const com::result axis_aligned_result =
                combine_rectangle_with_geometry(
                    owner_.get(),
                    transformed_rectangle,
                    candidate,
                    mode,
                    candidate_transform,
                    flattening_tolerance,
                    sink);
            if (axis_aligned_result != not_implemented) {
                return axis_aligned_result;
            }
        } else if (rectangle_result != not_implemented) {
            return rectangle_result;
        }
        rectangle_vertices first{};
        const com::result vertex_result = get_rectangle_vertices(
            owner_.get(), source_.get(), &transform_, 0U, &first);
        if (com::succeeded(vertex_result)) {
            const com::result affine_result =
                combine_rectangle_vertices_with_geometry(
                    owner_.get(),
                    first,
                    candidate,
                    mode,
                    candidate_transform,
                    flattening_tolerance,
                    sink);
            if (affine_result != not_implemented) {
                return affine_result;
            }
        } else if (vertex_result != not_implemented) {
            return vertex_result;
        }
        com::pointer<path_geometry> materialized;
        const com::result mat_status = materialize_transformed_path(
            flattening_tolerance, materialized);
        return com::failed(mat_status)
            ? mat_status
            : materialized->CombineWithGeometry(
                  candidate,
                  mode,
                  candidate_transform,
                  flattening_tolerance,
                  sink);
    }

    com::result PROGPU_NATIVE_COM_CALL Outline(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        simplified_geometry_sink* sink) const noexcept override
    {
        matrix_3x2_f composed{};
        const com::result status = compose(world_transform, &composed);
        return com::failed(status)
            ? status
            : source_->Outline(&composed, flattening_tolerance, sink);
    }

    com::result PROGPU_NATIVE_COM_CALL ComputeArea(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        float* area) const noexcept override
    {
        matrix_3x2_f composed{};
        const com::result status = compose(world_transform, &composed);
        return com::failed(status)
            ? status
            : source_->ComputeArea(
                  &composed, flattening_tolerance, area);
    }

    com::result PROGPU_NATIVE_COM_CALL ComputeLength(
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        float* length) const noexcept override
    {
        matrix_3x2_f composed{};
        const com::result status = compose(world_transform, &composed);
        return com::failed(status)
            ? status
            : source_->ComputeLength(
                  &composed, flattening_tolerance, length);
    }

    com::result PROGPU_NATIVE_COM_CALL ComputePointAtLength(
        float length,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        point_2f* point,
        point_2f* unit_tangent) const noexcept override
    {
        matrix_3x2_f composed{};
        const com::result status = compose(world_transform, &composed);
        return com::failed(status)
            ? status
            : source_->ComputePointAtLength(
                  length,
                  &composed,
                  flattening_tolerance,
                  point,
                  unit_tangent);
    }

    com::result PROGPU_NATIVE_COM_CALL Widen(
        float stroke_width,
        stroke_style* style,
        const matrix_3x2_f* world_transform,
        float flattening_tolerance,
        simplified_geometry_sink* sink) const noexcept override
    {
        if (!is_rectangle_source(source_.get(), 0U)) {
            if (sink == nullptr) {
                return com::pointer_error;
            }
            if (!std::isfinite(stroke_width) || stroke_width < 0.0F ||
                !std::isfinite(flattening_tolerance) ||
                flattening_tolerance <= 0.0F ||
                !core::valid_transform(world_transform)) {
                return com::invalid_argument;
            }
            com::pointer<path_geometry> materialized;
            const com::result mat_status = materialize_transformed_path(
                flattening_tolerance, materialized);
            return com::failed(mat_status)
                ? mat_status
                : materialized->Widen(
                      stroke_width,
                      style,
                      world_transform,
                      flattening_tolerance,
                      sink);
        }
        if (style != nullptr) {
            if (sink == nullptr) {
                return com::pointer_error;
            }
            com::pointer<path_geometry> styled_path;
            const com::result style_result = detail::create_transformed_rectangle_stroke_path(
                owner_.get(), source_.get(), transform_, stroke_width, style,
                world_transform, flattening_tolerance, styled_path.put());
            if (com::failed(style_result)) {
                return style_result;
            }
            if (styled_path) {
                return styled_path->Widen(
                    stroke_width, style, world_transform, flattening_tolerance, sink);
            }
        }
        if (transform_.m12 != 0.0F || transform_.m21 != 0.0F ||
            transform_.m11 <= 0.0F || transform_.m22 <= 0.0F) {
            return not_implemented;
        }
        rectangle_f transformed_rectangle{};
        const com::result rectangle_result =
            get_axis_preserving_rectangle(&transformed_rectangle);
        return com::failed(rectangle_result)
            ? rectangle_result
            : detail::widen_transformed_rectangle(
                  transformed_rectangle,
                  stroke_width,
                  style,
                  world_transform,
                  flattening_tolerance,
                  sink);
    }

    void PROGPU_NATIVE_COM_CALL GetSourceGeometry(geometry** source) const
        noexcept override
    {
        if (source == nullptr) {
            return;
        }
        *source = source_.get();
        if (*source != nullptr) {
            (*source)->AddRef();
        }
    }

    void PROGPU_NATIVE_COM_CALL GetTransform(
        matrix_3x2_f* transform) const noexcept override
    {
        if (transform != nullptr) {
            *transform = transform_;
        }
    }

private:
    [[nodiscard]] static bool is_rectangle_source(
        geometry* candidate,
        std::uint32_t depth) noexcept
    {
        if (candidate == nullptr || depth > 16U) {
            return false;
        }
        rectangle_geometry* raw_rect = nullptr;
        if (com::succeeded(candidate->QueryInterface(
                rectangle_geometry_interface_id,
                reinterpret_cast<void**>(&raw_rect))) &&
            raw_rect != nullptr) {
            raw_rect->Release();
            return true;
        }
        transformed_geometry* raw_transformed = nullptr;
        if (com::succeeded(candidate->QueryInterface(
                transformed_geometry_interface_id,
                reinterpret_cast<void**>(&raw_transformed))) &&
            raw_transformed != nullptr) {
            com::pointer<transformed_geometry> tg;
            tg.attach(raw_transformed);
            com::pointer<geometry> inner;
            tg->GetSourceGeometry(inner.put());
            return is_rectangle_source(inner.get(), depth + 1U);
        }
        return false;
    }

    [[nodiscard]] com::result materialize_transformed_path(
        float flattening_tolerance,
        com::pointer<path_geometry>& out_path) const noexcept
    {
        if (!std::isfinite(flattening_tolerance) ||
            flattening_tolerance <= 0.0F) {
            return com::invalid_argument;
        }
        com::pointer<path_geometry> path;
        com::result status = owner_->CreatePathGeometry(path.put());
        if (com::failed(status) || !path) {
            return com::failed(status) ? status : failure;
        }
        com::pointer<geometry_sink> sink;
        status = path->Open(sink.put());
        if (com::failed(status) || !sink) {
            return com::failed(status) ? status : failure;
        }
        status = source_->Simplify(
            geometry_simplification_option::cubics_and_lines,
            &transform_,
            flattening_tolerance,
            sink.get());
        const com::result close_status = sink->Close();
        if (com::failed(status)) {
            return status;
        }
        if (com::failed(close_status)) {
            return close_status;
        }
        out_path = std::move(path);
        return com::ok;
    }

    [[nodiscard]] com::result get_axis_preserving_rectangle(
        rectangle_f* transformed_rectangle) const noexcept
    {
        if (transformed_rectangle == nullptr) {
            return com::pointer_error;
        }
        *transformed_rectangle = {};
        if (transform_.m12 == 0.0F && transform_.m21 == 0.0F &&
            transform_.m11 > 0.0F && transform_.m22 > 0.0F) {
            bool selected = false;
            const com::result status = detail::try_get_default_transformed_rectangle(
                owner_.get(), source_.get(), transform_, transformed_rectangle, &selected);
            return com::failed(status) ? status : selected ? com::ok : not_implemented;
        }
        const bool axis_preserving =
            (transform_.m12 == 0.0F && transform_.m21 == 0.0F) ||
            (transform_.m11 == 0.0F && transform_.m22 == 0.0F);
        if (!axis_preserving) {
            return not_implemented;
        }
        rectangle_geometry* raw_rectangle = nullptr;
        const com::result query = source_->QueryInterface(
            rectangle_geometry_interface_id,
            reinterpret_cast<void**>(&raw_rectangle));
        com::pointer<rectangle_geometry> rectangle;
        rectangle.attach(raw_rectangle);
        if (com::failed(query) || !rectangle) {
            return com::failed(query) && query != com::no_interface
                ? query
                : not_implemented;
        }
        rectangle_f source_rectangle{};
        rectangle->GetRect(&source_rectangle);
        return core::rectangle_geometry(source_rectangle).bounds(
            &transform_, transformed_rectangle);
    }

    [[nodiscard]] com::result compose(
        const matrix_3x2_f* world_transform,
        matrix_3x2_f* composed) const noexcept
    {
        return core::compose_transform(
            transform_, world_transform, composed);
    }

    friend class com::atomic_reference_count<portable_transformed_geometry>;
    ~portable_transformed_geometry() = default;

    com::atomic_reference_count<portable_transformed_geometry>
        reference_count_;
    com::pointer<factory> owner_;
    com::pointer<geometry> source_;
    matrix_3x2_f transform_{};
};

class portable_factory final :
    public factory1,
    public multithread,
    public factory_native,
    public scene_factory_native,
    public formatted_scene_factory_native {
public:
    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, factory_interface_id)) {
            *value = static_cast<factory*>(this);
        } else if (com::guid_equal(interface_id, factory1_interface_id)) {
            *value = static_cast<factory1*>(this);
        } else if (com::guid_equal(interface_id, multithread_interface_id)) {
            *value = static_cast<multithread*>(this);
        } else if (com::guid_equal(
                interface_id, factory_native_interface_id)) {
            *value = static_cast<factory_native*>(this);
        } else if (com::guid_equal(
                interface_id, scene_factory_native_interface_id)) {
            *value = static_cast<scene_factory_native*>(this);
        } else if (com::guid_equal(
                interface_id, formatted_scene_factory_native_interface_id)) {
            *value = static_cast<formatted_scene_factory_native*>(this);
        } else {
            return com::no_interface;
        }
        AddRef();
        return com::ok;
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL AddRef()
        noexcept override
    {
        return reference_count_.add_ref();
    }

    com::reference_count_value PROGPU_NATIVE_COM_CALL Release()
        noexcept override
    {
        return reference_count_.release(this);
    }

    com::result PROGPU_NATIVE_COM_CALL ReloadSystemMetrics()
        noexcept override
    {
        return com::ok;
    }

    void PROGPU_NATIVE_COM_CALL GetDesktopDpi(
        float* dpi_x,
        float* dpi_y) noexcept override
    {
        if (dpi_x != nullptr) {
            *dpi_x = 96.0F;
        }
        if (dpi_y != nullptr) {
            *dpi_y = 96.0F;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CreateRectangleGeometry(
        const rectangle_f* rectangle,
        rectangle_geometry** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (rectangle == nullptr ||
            !core::rectangle_geometry::valid_rectangle(*rectangle)) {
            return com::invalid_argument;
        }
        auto* created = new (std::nothrow) portable_rectangle_geometry(
            this, *rectangle);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateRoundedRectangleGeometry(
        const rounded_rectangle* rectangle,
        rounded_rectangle_geometry** value) noexcept override
    {
        return detail::create_rounded_rectangle_geometry(
            this, rectangle, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateEllipseGeometry(
        const ellipse* ellipse_value,
        ellipse_geometry** value) noexcept override
    {
        return detail::create_ellipse_geometry(this, ellipse_value, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateGeometryGroup(
        fill_mode mode,
        geometry** geometries,
        std::uint32_t geometry_count,
        geometry_group** value) noexcept override
    {
        return detail::create_geometry_group(
            this, mode, geometries, geometry_count, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateTransformedGeometry(
        geometry* source,
        const matrix_3x2_f* transform,
        transformed_geometry** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (source == nullptr || transform == nullptr ||
            !core::valid_transform(transform)) {
            return com::invalid_argument;
        }
        com::pointer<factory> source_factory;
        factory* raw_source_factory = nullptr;
        source->GetFactory(&raw_source_factory);
        source_factory.attach(raw_source_factory);
        if (!source_factory || source_factory.get() != this) {
            return wrong_factory;
        }
        auto* created = new (std::nothrow) portable_transformed_geometry(
            this, source, *transform);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CreatePathGeometry(
        path_geometry** value) noexcept override
    {
        return detail::create_path_geometry(this, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateStrokeStyle(
        const stroke_style_properties* properties,
        const float* dashes,
        std::uint32_t dash_count,
        stroke_style** value) noexcept override
    {
        return detail::create_stroke_style(
            this, properties, dashes, dash_count, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateDrawingStateBlock(
        const drawing_state_description* description,
        rendering_parameters* text_rendering_parameters,
        drawing_state_block** value) noexcept override
    {
        return detail::create_drawing_state_block(
            this, description, text_rendering_parameters, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateWicBitmapRenderTarget(
        com::unknown* target,
        const render_target_properties* properties,
        render_target** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (target == nullptr) {
            return not_implemented;
        }
        wic_bitmap_source* raw_wic = nullptr;
        const com::result query = target->QueryInterface(
            wic_bitmap_source_interface_id,
            reinterpret_cast<void**>(&raw_wic));
        com::pointer<wic_bitmap_source> wic;
        wic.attach(raw_wic);
        if (com::failed(query) || !wic) {
            return com::failed(query) ? query : com::invalid_argument;
        }
        std::uint32_t width = 0U;
        std::uint32_t height = 0U;
        const com::result size_status = wic->GetSize(&width, &height);
        if (com::failed(size_status)) {
            return size_status;
        }
        double res_x = 96.0;
        double res_y = 96.0;
        (void)wic->GetResolution(&res_x, &res_y);
        float dpi_x = res_x > 0.0 ? static_cast<float>(res_x) : 96.0F;
        float dpi_y = res_y > 0.0 ? static_cast<float>(res_y) : 96.0F;
        if (properties != nullptr) {
            if (properties->dpi_x > 0.0F) {
                dpi_x = properties->dpi_x;
            }
            if (properties->dpi_y > 0.0F) {
                dpi_y = properties->dpi_y;
            }
        }
        const scene_render_target_properties rt_props{
            width, height, dpi_x, dpi_y, 1U, 1U};
        if (properties != nullptr &&
            properties->pixel_format_value.format != 0U &&
            properties->pixel_format_value.alpha != alpha_mode::unknown) {
            return detail::create_formatted_scene_render_target(
                this, &rt_props, &properties->pixel_format_value, value);
        }
        return detail::create_scene_render_target(this, &rt_props, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateHwndRenderTarget(
        const render_target_properties*,
        const hwnd_render_target_properties*,
        hwnd_render_target** value) noexcept override
    {
        return unsupported_output(value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateDxgiSurfaceRenderTarget(
        com::unknown*,
        const render_target_properties*,
        render_target** value) noexcept override
    {
        return unsupported_output(value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateDCRenderTarget(
        const render_target_properties*,
        dc_render_target** value) noexcept override
    {
        return unsupported_output(value);
    }

    /* --- ID2D1Factory1 methods --- */

    com::result PROGPU_NATIVE_COM_CALL CreateDevice(
        com::unknown*,
        device** value) noexcept override
    {
        return detail::create_device(this, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateStrokeStyle1(
        const stroke_style_properties1* properties,
        const float* dashes,
        std::uint32_t dash_count,
        stroke_style1** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (properties == nullptr) {
            return com::invalid_argument;
        }
        const stroke_style_properties base_props{
            properties->start_cap,
            properties->end_cap,
            properties->dash_cap,
            properties->line_join_value,
            properties->miter_limit,
            properties->dash_style_value,
            properties->dash_offset};
        return create_stroke_style1(
            this,
            &base_props,
            properties->transform_type,
            dashes,
            dash_count,
            value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreatePathGeometry1(
        path_geometry1** value) noexcept override
    {
        return detail::create_path_geometry1(this, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateDrawingStateBlock1(
        const drawing_state_description1* description,
        rendering_parameters* text_rendering_parameters,
        drawing_state_block1** value) noexcept override
    {
        return detail::create_drawing_state_block1(
            this, description, text_rendering_parameters, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateGdiMetafile(
        com::unknown*,
        com::unknown** metafile) noexcept override
    {
        return unsupported_output(metafile);
    }

    com::result PROGPU_NATIVE_COM_CALL RegisterEffectFromStream(
        com::guid_ref class_id,
        com::unknown* property_xml,
        const property_binding*,
        std::uint32_t,
        effect_factory_callback effect_factory) noexcept override
    {
        if (property_xml == nullptr || effect_factory == nullptr) {
            return com::invalid_argument;
        }
        return register_custom_effect(class_id);
    }

    com::result PROGPU_NATIVE_COM_CALL RegisterEffectFromString(
        com::guid_ref class_id,
        const wchar_t* property_xml,
        const property_binding*,
        std::uint32_t,
        effect_factory_callback effect_factory) noexcept override
    {
        if (property_xml == nullptr || effect_factory == nullptr) {
            return com::invalid_argument;
        }
        return register_custom_effect(class_id);
    }

    com::result PROGPU_NATIVE_COM_CALL UnregisterEffect(
        com::guid_ref class_id) noexcept override
    {
        const std::lock_guard lock(effects_mutex_);
        const auto it = std::find_if(
            registered_effects_.begin(),
            registered_effects_.end(),
            [&](const com::guid& id) {
                return com::guid_equal(id, class_id);
            });
        if (it == registered_effects_.end()) {
            return com::invalid_argument;
        }
        registered_effects_.erase(it);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetRegisteredEffects(
        com::guid* effects,
        std::uint32_t effects_count,
        std::uint32_t* effects_returned,
        std::uint32_t* effects_registered) const noexcept override
    {
        const auto builtins = detail::builtin_effect_clsids();
        const std::lock_guard lock(effects_mutex_);
        const std::uint32_t total = static_cast<std::uint32_t>(
            builtins.size() + registered_effects_.size());
        if (effects_registered != nullptr) {
            *effects_registered = total;
        }
        std::uint32_t written = 0U;
        if (effects != nullptr && effects_count > 0U) {
            for (const auto& cid : builtins) {
                if (written >= effects_count) {
                    break;
                }
                effects[written++] = cid;
            }
            for (const auto& cid : registered_effects_) {
                if (written >= effects_count) {
                    break;
                }
                effects[written++] = cid;
            }
        }
        if (effects_returned != nullptr) {
            *effects_returned = written;
        }
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetEffectProperties(
        com::guid_ref effect_id,
        properties** value) const noexcept override
    {
        return detail::create_builtin_effect_properties(effect_id, value);
    }

    /* --- ID2D1Multithread methods --- */

    std::int32_t PROGPU_NATIVE_COM_CALL GetMultithreadProtected()
        const noexcept override
    {
        return 1;
    }

    void PROGPU_NATIVE_COM_CALL Enter() noexcept override
    {
        multithread_mutex_.lock();
    }

    void PROGPU_NATIVE_COM_CALL Leave() noexcept override
    {
        multithread_mutex_.unlock();
    }

    /* --- ProGPU native factory extensions --- */

    com::result PROGPU_NATIVE_COM_CALL CreateSolidColorBrush(
        const color_f* color,
        const brush_properties* properties,
        solid_color_brush** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (color == nullptr ||
            !portable_solid_color_brush::valid_color(*color)) {
            return com::invalid_argument;
        }
        constexpr matrix_3x2_f identity_transform{
            1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
        brush_properties actual_properties{1.0F, identity_transform};
        if (properties != nullptr) {
            if (!portable_solid_color_brush::valid_opacity(
                    properties->opacity) ||
                !core::valid_transform(&properties->transform)) {
                return com::invalid_argument;
            }
            actual_properties = *properties;
        }
        auto* created = new (std::nothrow) portable_solid_color_brush(
            this, *color, actual_properties);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateSceneRenderTarget(
        const scene_render_target_properties* properties,
        render_target** value) noexcept override
    {
        return detail::create_scene_render_target(this, properties, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateFormattedSceneRenderTarget(
        const scene_render_target_properties* properties,
        const pixel_format* format,
        render_target** value) noexcept override
    {
        return detail::create_formatted_scene_render_target(this, properties, format, value);
    }

private:
    [[nodiscard]] com::result register_custom_effect(
        com::guid_ref class_id) noexcept
    {
        const std::lock_guard lock(effects_mutex_);
        for (const auto& existing : registered_effects_) {
            if (com::guid_equal(existing, class_id)) {
                return com::ok;
            }
        }
        try {
            registered_effects_.push_back(class_id);
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        }
    }

    template<typename Interface>
    [[nodiscard]] static com::result unsupported_output(
        Interface** value) noexcept
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        return not_implemented;
    }

    friend class com::atomic_reference_count<portable_factory>;
    ~portable_factory() = default;

    com::atomic_reference_count<portable_factory> reference_count_;
    std::recursive_mutex multithread_mutex_;
    mutable std::mutex effects_mutex_;
    std::vector<com::guid> registered_effects_;
};

} // namespace

namespace detail {

com::result compare_rectangle(
    factory* owner,
    const rectangle_f& rectangle,
    geometry* candidate,
    const matrix_3x2_f* candidate_transform,
    float flattening_tolerance,
    geometry_relation* relation) noexcept
{
    const com::result fast_result = compare_rectangle_with_geometry(
        owner,
        rectangle,
        candidate,
        candidate_transform,
        flattening_tolerance,
        relation);
    if (fast_result != not_implemented) {
        return fast_result;
    }
    com::pointer<path_geometry> rectangle_path;
    const com::result path_status = create_rectangle_path_geometry(
        owner, rectangle, rectangle_path);
    return com::failed(path_status)
        ? path_status
        : rectangle_path->CompareWithGeometry(
              candidate,
              candidate_transform,
              flattening_tolerance,
              relation);
}

com::result combine_rectangle(
    factory* owner,
    const rectangle_f& rectangle,
    geometry* candidate,
    combine_mode mode,
    const matrix_3x2_f* candidate_transform,
    float flattening_tolerance,
    simplified_geometry_sink* sink) noexcept
{
    const com::result axis_aligned_result = combine_rectangle_with_geometry(
        owner,
        rectangle,
        candidate,
        mode,
        candidate_transform,
        flattening_tolerance,
        sink);
    if (axis_aligned_result != not_implemented) {
        return axis_aligned_result;
    }
    rectangle_vertices first{};
    const com::result vertex_result =
        core::rectangle_geometry(rectangle).vertices(nullptr, first);
    const com::result affine_result = com::failed(vertex_result)
        ? vertex_result
        : combine_rectangle_vertices_with_geometry(
              owner,
              first,
              candidate,
              mode,
              candidate_transform,
              flattening_tolerance,
              sink);
    if (affine_result != not_implemented) {
        return affine_result;
    }
    com::pointer<path_geometry> rectangle_path;
    const com::result path_status = create_rectangle_path_geometry(
        owner, rectangle, rectangle_path);
    return com::failed(path_status)
        ? path_status
        : rectangle_path->CombineWithGeometry(
              candidate,
              mode,
              candidate_transform,
              flattening_tolerance,
              sink);
}

com::result get_rectangle_widened_bounds(
    factory* owner,
    const rectangle_f& rectangle,
    float stroke_width,
    stroke_style* style,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    rectangle_f* bounds) noexcept
{
    return get_rectangle_widened_bounds_impl(
        owner,
        rectangle,
        stroke_width,
        style,
        world_transform,
        flattening_tolerance,
        bounds);
}

com::result rectangle_stroke_contains_point(
    factory* owner,
    const rectangle_f& rectangle,
    point_2f point,
    float stroke_width,
    stroke_style* style,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    std::int32_t* contains) noexcept
{
    return rectangle_stroke_contains_point_impl(
        owner,
        rectangle,
        point,
        stroke_width,
        style,
        world_transform,
        flattening_tolerance,
        contains);
}

com::result outline_rectangle(
    const rectangle_f& rectangle,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    simplified_geometry_sink* sink) noexcept
{
    if (sink == nullptr) {
        return com::pointer_error;
    }
    if (!std::isfinite(flattening_tolerance) ||
        flattening_tolerance <= 0.0F) {
        return com::invalid_argument;
    }
    std::array<point_2f, 4U> points{};
    const com::result status = core::rectangle_geometry(rectangle).vertices(
        world_transform, points);
    if (com::failed(status)) {
        return status;
    }
    sink->SetFillMode(fill_mode::alternate);
    sink->BeginFigure(points[0U], figure_begin::filled);
    sink->AddLines(points.data() + 1U, 3U);
    sink->AddLines(points.data(), 1U);
    sink->EndFigure(figure_end::closed);
    return com::ok;
}

com::result widen_rectangle(
    factory* owner,
    const rectangle_f& rectangle,
    float stroke_width,
    stroke_style* style,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    simplified_geometry_sink* sink) noexcept
{
    return widen_rectangle_impl(
        owner,
        rectangle,
        stroke_width,
        style,
        world_transform,
        flattening_tolerance,
        sink);
}

com::result create_transformed_rectangle_stroke_path(
    factory* owner,
    geometry* source,
    const matrix_3x2_f& intrinsic,
    float stroke_width,
    stroke_style* style,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    path_geometry** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    bool selected = false;
    const com::result selection = select_rectangle_stroke_path(
        owner, stroke_width, style, world_transform, flattening_tolerance, selected);
    if (com::failed(selection) || !selected) {
        return selection;
    }
    rectangle_vertices vertices{};
    const com::result extraction = get_rectangle_vertices(
        owner, source, &intrinsic, 0U, &vertices);
    if (extraction == not_implemented) {
        return com::ok;
    }
    if (com::failed(extraction)) {
        return extraction;
    }
    // An exactly collapsed centerline is not new rectangle admission. Retain the
    // original ordered vertices (including reflected orientation), never a bbox.
    if (edge_cross(vertices[0U], vertices[1U], vertices[3U]) == 0.0) {
        return not_implemented;
    }
    com::pointer<path_geometry> path;
    const com::result creation = create_rectangle_path_geometry(owner, vertices, path);
    if (com::succeeded(creation)) {
        *value = path.detach();
    }
    return creation;
}

com::result try_get_default_transformed_rectangle(
    factory* owner,
    geometry* source,
    const matrix_3x2_f& intrinsic,
    rectangle_f* rectangle,
    bool* selected) noexcept
{
    if (rectangle == nullptr || selected == nullptr) {
        return com::pointer_error;
    }
    *rectangle = {};
    *selected = false;
    if (owner == nullptr || source == nullptr) {
        return com::pointer_error;
    }
    if (!core::valid_transform(&intrinsic)) {
        return com::invalid_argument;
    }
    if (intrinsic.m12 != 0.0F || intrinsic.m21 != 0.0F ||
        intrinsic.m11 <= 0.0F || intrinsic.m22 <= 0.0F) {
        return com::ok;
    }
    factory* raw_factory = nullptr;
    source->GetFactory(&raw_factory);
    com::pointer<factory> source_factory;
    source_factory.attach(raw_factory);
    if (source_factory.get() != owner) {
        return wrong_factory;
    }
    com::pointer<rectangle_geometry> source_rectangle;
    const com::result query = source->QueryInterface(
        rectangle_geometry_interface_id, reinterpret_cast<void**>(source_rectangle.put()));
    if (com::failed(query)) {
        return query == com::no_interface && !source_rectangle ? com::ok : query;
    }
    if (!source_rectangle) {
        return failure;
    }
    rectangle_f original{};
    source_rectangle->GetRect(&original);
    rectangle_f candidate{};
    const com::result status = core::rectangle_geometry(original).bounds(&intrinsic, &candidate);
    if (com::failed(status)) {
        return status;
    }
    if (original.right <= original.left || original.bottom <= original.top ||
        candidate.right <= candidate.left || candidate.bottom <= candidate.top) {
        return not_implemented;
    }
    *rectangle = candidate;
    *selected = true;
    return com::ok;
}

com::result widen_transformed_rectangle(
    const rectangle_f& rectangle,
    float stroke_width,
    stroke_style* style,
    const matrix_3x2_f* world_transform,
    float flattening_tolerance,
    simplified_geometry_sink* sink) noexcept
{
    return widen_transformed_rectangle_impl(rectangle, stroke_width, style,
        world_transform, flattening_tolerance, sink);
}

} // namespace detail

com::result create_factory(factory** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = new (std::nothrow) portable_factory();
    return *value == nullptr ? com::out_of_memory : com::ok;
}

com::result create_factory1(factory1** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = new (std::nothrow) portable_factory();
    return *value == nullptr ? com::out_of_memory : com::ok;
}

} // namespace progpu::native::direct2d::compat
