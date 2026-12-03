#pragma once

#include "progpu_native_geometry_base.hpp"

namespace progpu::native {

inline bool is_valid_analytic_primitive(
    const progpu_native_analytic_primitive& primitive,
    float antialias_padding) noexcept {
    if (primitive.kind > PROGPU_NATIVE_PRIMITIVE_SHADOW ||
        (primitive.flags & ~PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED) != 0U ||
        (primitive.kind == PROGPU_NATIVE_PRIMITIVE_SHADOW &&
            (primitive.flags != 0U || !(primitive.stroke_thickness > 0.0F))) ||
        !std::isfinite(primitive.x) || !std::isfinite(primitive.y) ||
        !std::isfinite(primitive.width) || !std::isfinite(primitive.height) ||
        primitive.width < 0.0F || primitive.height < 0.0F ||
        !std::isfinite(primitive.corner_radius) ||
        !std::isfinite(primitive.stroke_thickness) ||
        primitive.stroke_thickness < 0.0F ||
        !is_finite(primitive.color) || !is_finite(primitive.transform) ||
        !std::isfinite(antialias_padding) || antialias_padding <= 0.0F) {
        return false;
    }
    return true;
}

inline bool append_analytic_primitive(
    const progpu_native_analytic_primitive& primitive,
    float antialias_padding,
    std::vector<vector_vertex>& vertices,
    std::vector<std::uint32_t>& indices,
    float brush_index = 0.0F) {
    if (!is_valid_analytic_primitive(primitive, antialias_padding) ||
        vertices.size() > std::numeric_limits<std::uint32_t>::max() - 4U ||
        vertices.size() > std::numeric_limits<std::size_t>::max() - 4U ||
        indices.size() > std::numeric_limits<std::size_t>::max() - 6U) {
        return false;
    }

    float radius = 0.0F;
    if (primitive.kind == PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE ||
        primitive.kind == PROGPU_NATIVE_PRIMITIVE_SHADOW) {
        radius = std::min(
            std::abs(primitive.corner_radius),
            std::min(primitive.width, primitive.height) * 0.5F);
    }
    // A shadow's stroke_thickness is its deviation: its coverage reaches three
    // deviations beyond the rectangle (below 1/740 of its peak there).
    const bool shadow = primitive.kind == PROGPU_NATIVE_PRIMITIVE_SHADOW;
    const float stroke_padding = shadow
        ? primitive.stroke_thickness * 3.0F
        : primitive.stroke_thickness * 0.5F;
    // Aliased rectangle fills need no coverage fringe. Their original four
    // transformed edges let the rasterizer own exact top/left pixel centers;
    // a padded quad plus interpolated SDF can leak its right/bottom boundary.
    const bool aliased_fill_rectangle = primitive.kind == PROGPU_NATIVE_PRIMITIVE_RECTANGLE &&
        primitive.stroke_thickness == 0.0F &&
        (primitive.flags & PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED) != 0U;
    const float padding = aliased_fill_rectangle ? 0.0F : antialias_padding + stroke_padding;
    const float half_width = primitive.width * 0.5F;
    const float half_height = primitive.height * 0.5F;
    const float left = primitive.x - padding;
    const float top = primitive.y - padding;
    const float right = primitive.x + primitive.width + padding;
    const float bottom = primitive.y + primitive.height + padding;
    const float local_left = -half_width - padding;
    const float local_top = -half_height - padding;
    const float local_right = half_width + padding;
    const float local_bottom = half_height + padding;
    // The vector shader's shape type of a shadow is 28.
    const float encoded_shape_type =
        (shadow ? 28.0F : static_cast<float>(primitive.kind)) +
        ((primitive.flags & PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED) != 0U
            ? 1000.0F
            : 0.0F);

    const auto make_vertex = [&](float x, float y, float u, float v) {
        vector_vertex vertex{};
        transform_point(
            primitive.transform,
            x,
            y,
            vertex.position[0],
            vertex.position[1]);
        vertex.color[0] = primitive.color.r;
        vertex.color[1] = primitive.color.g;
        vertex.color[2] = primitive.color.b;
        vertex.color[3] = primitive.color.a;
        vertex.texture_coordinate[0] = u;
        vertex.texture_coordinate[1] = v;
        vertex.brush_index = brush_index;
        vertex.shape_size[0] = primitive.width;
        vertex.shape_size[1] = primitive.height;
        vertex.corner_radius = radius;
        vertex.stroke_thickness = primitive.stroke_thickness;
        vertex.shape_type = encoded_shape_type;
        return vertex;
    };

    const std::uint32_t base = static_cast<std::uint32_t>(vertices.size());
    vertices.push_back(make_vertex(left, top, local_left, local_top));
    vertices.push_back(make_vertex(right, top, local_right, local_top));
    vertices.push_back(make_vertex(right, bottom, local_right, local_bottom));
    vertices.push_back(make_vertex(left, bottom, local_left, local_bottom));
    indices.push_back(base);
    indices.push_back(base + 1U);
    indices.push_back(base + 2U);
    indices.push_back(base);
    indices.push_back(base + 2U);
    indices.push_back(base + 3U);
    return true;
}

// The framebuffer-pixel bounds of an axis-aligned rectangle fill whose four
// edges lie on pixel boundaries (within 1/1024 of a pixel), at `dpi_scale`
// framebuffer pixels per unit of its transformed coordinates. At every pixel
// center inside such bounds the analytic coverage of the fill is exactly one
// and outside it zero, so the fill is the exact quad of the bounds. O(1).
inline bool try_get_pixel_aligned_rectangle(
    const progpu_native_analytic_primitive& primitive,
    float dpi_scale,
    float& left,
    float& top,
    float& right,
    float& bottom) noexcept {
    if (primitive.kind != PROGPU_NATIVE_PRIMITIVE_RECTANGLE ||
        primitive.stroke_thickness != 0.0F ||
        primitive.transform.m12 != 0.0F || primitive.transform.m21 != 0.0F ||
        !(dpi_scale > 0.0F) || !std::isfinite(dpi_scale)) {
        return false;
    }
    float x0 = 0.0F;
    float y0 = 0.0F;
    float x1 = 0.0F;
    float y1 = 0.0F;
    transform_point(primitive.transform, primitive.x, primitive.y, x0, y0);
    transform_point(
        primitive.transform,
        primitive.x + primitive.width,
        primitive.y + primitive.height,
        x1,
        y1);
    const float edges[4] = {
        std::min(x0, x1) * dpi_scale,
        std::min(y0, y1) * dpi_scale,
        std::max(x0, x1) * dpi_scale,
        std::max(y0, y1) * dpi_scale};
    float snapped[4] = {};
    for (int index = 0; index < 4; ++index) {
        if (!std::isfinite(edges[index]) ||
            std::abs(edges[index]) > 16777216.0F) {
            return false;
        }
        snapped[index] = std::round(edges[index]);
        if (std::abs(edges[index] - snapped[index]) > 1.0F / 1024.0F) {
            return false;
        }
    }
    if (!(snapped[2] > snapped[0]) || !(snapped[3] > snapped[1])) {
        return false;
    }
    left = snapped[0];
    top = snapped[1];
    right = snapped[2];
    bottom = snapped[3];
    return true;
}

// The exact quad of a pixel-aligned rectangle fill (see
// try_get_pixel_aligned_rectangle) with the attributes of
// append_analytic_primitive and no coverage fringe. The local coordinates of
// its corners are those of the fill at the quad's positions, so the general
// coverage program evaluates the same fill on it. O(1).
inline bool append_pixel_aligned_rectangle(
    const progpu_native_analytic_primitive& primitive,
    float dpi_scale,
    float left,
    float top,
    float right,
    float bottom,
    std::vector<vector_vertex>& vertices,
    std::vector<std::uint32_t>& indices,
    float brush_index) {
    if (vertices.size() > std::numeric_limits<std::uint32_t>::max() - 4U ||
        indices.size() > std::numeric_limits<std::size_t>::max() - 6U ||
        primitive.transform.m11 == 0.0F || primitive.transform.m22 == 0.0F) {
        return false;
    }
    const float center_x = primitive.x + primitive.width * 0.5F;
    const float center_y = primitive.y + primitive.height * 0.5F;
    const float encoded_shape_type =
        static_cast<float>(primitive.kind) +
        ((primitive.flags & PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED) != 0U
            ? 1000.0F
            : 0.0F);
    const auto make_vertex = [&](float device_x, float device_y) {
        vector_vertex vertex{};
        vertex.position[0] = device_x / dpi_scale;
        vertex.position[1] = device_y / dpi_scale;
        vertex.color[0] = primitive.color.r;
        vertex.color[1] = primitive.color.g;
        vertex.color[2] = primitive.color.b;
        vertex.color[3] = primitive.color.a;
        vertex.texture_coordinate[0] =
            (vertex.position[0] - primitive.transform.m31) /
                primitive.transform.m11 - center_x;
        vertex.texture_coordinate[1] =
            (vertex.position[1] - primitive.transform.m32) /
                primitive.transform.m22 - center_y;
        vertex.brush_index = brush_index;
        vertex.shape_size[0] = primitive.width;
        vertex.shape_size[1] = primitive.height;
        vertex.corner_radius = 0.0F;
        vertex.stroke_thickness = 0.0F;
        vertex.shape_type = encoded_shape_type;
        return vertex;
    };
    const std::uint32_t base = static_cast<std::uint32_t>(vertices.size());
    vertices.push_back(make_vertex(left, top));
    vertices.push_back(make_vertex(right, top));
    vertices.push_back(make_vertex(right, bottom));
    vertices.push_back(make_vertex(left, bottom));
    indices.push_back(base);
    indices.push_back(base + 1U);
    indices.push_back(base + 2U);
    indices.push_back(base);
    indices.push_back(base + 2U);
    indices.push_back(base + 3U);
    return true;
}

inline bool append_solid_rect(
    const progpu_native_rect& rect,
    float antialias_padding,
    std::vector<vector_vertex>& destination) {
    if (!is_finite(rect) || rect.width < 0.0F || rect.height < 0.0F ||
        !std::isfinite(antialias_padding) || antialias_padding <= 0.0F) {
        return false;
    }

    if (destination.size() >
        std::numeric_limits<std::size_t>::max() - 6U) {
        return false;
    }

    const float half_width = rect.width * 0.5F;
    const float half_height = rect.height * 0.5F;
    const float left = rect.x - antialias_padding;
    const float top = rect.y - antialias_padding;
    const float right = rect.x + rect.width + antialias_padding;
    const float bottom = rect.y + rect.height + antialias_padding;
    const float local_left = -half_width - antialias_padding;
    const float local_top = -half_height - antialias_padding;
    const float local_right = half_width + antialias_padding;
    const float local_bottom = half_height + antialias_padding;

    const auto make_vertex = [&](float x, float y, float u, float v) {
        vector_vertex vertex{};
        vertex.position[0] = x;
        vertex.position[1] = y;
        vertex.color[0] = rect.color.r;
        vertex.color[1] = rect.color.g;
        vertex.color[2] = rect.color.b;
        vertex.color[3] = rect.color.a;
        vertex.texture_coordinate[0] = u;
        vertex.texture_coordinate[1] = v;
        vertex.shape_size[0] = rect.width;
        vertex.shape_size[1] = rect.height;
        return vertex;
    };

    const vector_vertex top_left =
        make_vertex(left, top, local_left, local_top);
    const vector_vertex top_right =
        make_vertex(right, top, local_right, local_top);
    const vector_vertex bottom_right =
        make_vertex(right, bottom, local_right, local_bottom);
    const vector_vertex bottom_left =
        make_vertex(left, bottom, local_left, local_bottom);

    destination.push_back(top_left);
    destination.push_back(top_right);
    destination.push_back(bottom_right);
    destination.push_back(top_left);
    destination.push_back(bottom_right);
    destination.push_back(bottom_left);
    return true;
}

} // namespace progpu::native
