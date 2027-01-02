#pragma once

// Exact CPU mirror of src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl used only
// when PROGPU_NATIVE_ENGINE_NO_COMPUTE_RASTER_FALLBACK is active (e.g. WebGL2
// fallback where compute shaders and storage buffers are unavailable).

#include "progpu_native.h"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <limits>
#include <span>

namespace progpu::native::cpu_hit_testing {

struct vec2 final {
    float x = 0.0F;
    float y = 0.0F;
};

inline vec2 operator+(vec2 a, vec2 b) noexcept { return {a.x + b.x, a.y + b.y}; }
inline vec2 operator-(vec2 a, vec2 b) noexcept { return {a.x - b.x, a.y - b.y}; }
inline vec2 operator*(vec2 a, vec2 b) noexcept { return {a.x * b.x, a.y * b.y}; }
inline vec2 operator*(vec2 a, float s) noexcept { return {a.x * s, a.y * s}; }
inline vec2 operator*(float s, vec2 a) noexcept { return {s * a.x, s * a.y}; }
inline vec2 operator/(vec2 a, vec2 b) noexcept { return {a.x / b.x, a.y / b.y}; }
inline vec2 operator/(vec2 a, float s) noexcept { return {a.x / s, a.y / s}; }
inline vec2 operator-(vec2 a) noexcept { return {-a.x, -a.y}; }

inline vec2 to_vec2(progpu_native_point p) noexcept { return {p.x, p.y}; }
inline vec2 xy(progpu_native_float_4 v) noexcept { return {v.x, v.y}; }
inline vec2 zw(progpu_native_float_4 v) noexcept { return {v.z, v.w}; }
inline vec2 vmin(vec2 a, vec2 b) noexcept { return {std::min(a.x, b.x), std::min(a.y, b.y)}; }
inline vec2 vmax(vec2 a, vec2 b) noexcept { return {std::max(a.x, b.x), std::max(a.y, b.y)}; }
inline vec2 vabs(vec2 a) noexcept { return {std::fabs(a.x), std::fabs(a.y)}; }
inline vec2 vclamp(vec2 v, vec2 lo, vec2 hi) noexcept {
    return {std::min(std::max(v.x, lo.x), hi.x), std::min(std::max(v.y, lo.y), hi.y)};
}
inline float vdot(vec2 a, vec2 b) noexcept { return a.x * b.x + a.y * b.y; }
inline float vlength(vec2 a) noexcept { return std::sqrt(vdot(a, a)); }
inline float cross2(vec2 a, vec2 b) noexcept { return a.x * b.y - a.y * b.x; }

constexpr std::uint32_t FLAG_VISIBLE = 1U;
constexpr std::uint32_t FLAG_HIT_TEST_VISIBLE = 2U;
constexpr std::uint32_t FLAG_POINT_ONLY = 4U;
constexpr std::uint32_t FLAG_REGION_ONLY = 8U;
constexpr std::uint32_t KIND_BOUNDS = 0U;
constexpr std::uint32_t KIND_RECT_FILL = 1U;
constexpr std::uint32_t KIND_RECT_STROKE = 2U;
constexpr std::uint32_t KIND_ELLIPSE_FILL = 3U;
constexpr std::uint32_t KIND_ELLIPSE_STROKE = 4U;
constexpr std::uint32_t KIND_LINE_STROKE = 5U;
constexpr std::uint32_t KIND_PATH_FILL = 6U;
constexpr std::uint32_t KIND_PATH_STROKE = 7U;
constexpr std::uint32_t FILL_RULE_EVEN_ODD = 0U;
constexpr std::uint32_t CAP_FLAT = 0U;
constexpr std::uint32_t CAP_SQUARE = 1U;
constexpr std::uint32_t CAP_ROUND = 2U;
constexpr std::uint32_t CAP_TRIANGLE = 3U;
constexpr std::uint32_t SEGMENT_LINE = 0U;
constexpr std::uint32_t SEGMENT_QUADRATIC = 1U;
constexpr std::uint32_t SEGMENT_CUBIC = 2U;
constexpr std::uint32_t SEGMENT_ARC = 3U;
constexpr std::uint32_t SEGMENT_RATIONAL_QUADRATIC = 4U;
constexpr std::uint32_t SEGMENT_RATIONAL_CUBIC = 5U;
constexpr std::uint32_t PATH_QUADRATIC_STEPS = 16U;
constexpr std::uint32_t PATH_CUBIC_STEPS = 24U;
constexpr std::uint32_t PATH_ARC_STEPS = 24U;
constexpr std::uint32_t QUERY_MODE_BOUNDS = 2147483648U;
constexpr std::uint32_t QUERY_MODE_ELLIPSE_REGION = 1073741824U;
constexpr std::uint32_t QUERY_MODE_WINDOW_CONTAINMENT = 536870912U;
constexpr std::uint32_t QUERY_RESULT_CAPACITY_MASK = 65535U;
constexpr std::uint32_t INTERSECTION_DETAIL_NOT_CALCULATED = 0U;
constexpr std::uint32_t INTERSECTION_DETAIL_EMPTY = 1U;
constexpr std::uint32_t INTERSECTION_DETAIL_FULLY_INSIDE = 2U;
constexpr std::uint32_t INTERSECTION_DETAIL_FULLY_CONTAINS = 3U;
constexpr std::uint32_t INTERSECTION_DETAIL_INTERSECTS = 4U;

inline bool finite2(vec2 value) noexcept {
    return std::fabs(value.x) < 3.402823e38F && std::fabs(value.y) < 3.402823e38F;
}

inline bool contains_bounds(vec2 point, vec2 min_value, vec2 max_value) noexcept {
    return point.x >= min_value.x && point.x <= max_value.x &&
        point.y >= min_value.y && point.y <= max_value.y;
}

inline bool intersects_bounds(vec2 a_min, vec2 a_max, vec2 b_min, vec2 b_max) noexcept {
    return a_max.x >= b_min.x && a_min.x <= b_max.x &&
        a_max.y >= b_min.y && a_min.y <= b_max.y;
}

inline bool contains_rect_bounds(vec2 outer_min, vec2 outer_max, vec2 inner_min, vec2 inner_max) noexcept {
    return inner_min.x >= outer_min.x && inner_max.x <= outer_max.x &&
        inner_min.y >= outer_min.y && inner_max.y <= outer_max.y;
}

inline vec2 transform_to_local(vec2 point, const progpu_native_hit_test_primitive& p) noexcept {
    return {
        point.x * p.inverse_transform0.x + point.y * p.inverse_transform0.y + p.inverse_transform0.z,
        point.x * p.inverse_transform1.x + point.y * p.inverse_transform1.y + p.inverse_transform1.z
    };
}

inline vec2 transform_bounds_to_local_min(vec2 rmin, vec2 rmax, const progpu_native_hit_test_primitive& p) noexcept {
    const vec2 p0 = transform_to_local(rmin, p);
    const vec2 p1 = transform_to_local({rmax.x, rmin.y}, p);
    const vec2 p2 = transform_to_local(rmax, p);
    const vec2 p3 = transform_to_local({rmin.x, rmax.y}, p);
    return vmin(vmin(p0, p1), vmin(p2, p3));
}

inline vec2 transform_bounds_to_local_max(vec2 rmin, vec2 rmax, const progpu_native_hit_test_primitive& p) noexcept {
    const vec2 p0 = transform_to_local(rmin, p);
    const vec2 p1 = transform_to_local({rmax.x, rmin.y}, p);
    const vec2 p2 = transform_to_local(rmax, p);
    const vec2 p3 = transform_to_local({rmin.x, rmax.y}, p);
    return vmax(vmax(p0, p1), vmax(p2, p3));
}

inline vec2 ellipse_inverse_radii_from_bounds(vec2 min_value, vec2 max_value) noexcept {
    const vec2 radii = (max_value - min_value) * 0.5F;
    if (radii.x <= 0.0F || radii.y <= 0.0F) return {0.0F, 0.0F};
    return {1.0F / radii.x, 1.0F / radii.y};
}

inline vec2 ellipse_radii_from_inverse(vec2 inv) noexcept {
    if (inv.x <= 0.0F || inv.y <= 0.0F) return {0.0F, 0.0F};
    return {1.0F / inv.x, 1.0F / inv.y};
}

inline bool ellipse_centers_close(vec2 a, vec2 b) noexcept {
    return std::fabs(a.x - b.x) <= 0.00001F && std::fabs(a.y - b.y) <= 0.00001F;
}

inline bool contains_ellipse(vec2 point, vec2 min_value, vec2 max_value) noexcept {
    if (!contains_bounds(point, min_value, max_value)) return false;
    const vec2 radii = (max_value - min_value) * 0.5F;
    if (radii.x <= 0.0F || radii.y <= 0.0F) return false;
    const vec2 center = (min_value + max_value) * 0.5F;
    const vec2 normalized = (point - center) / radii;
    return vdot(normalized, normalized) <= 1.0F;
}

inline bool contains_ellipse_from_inverse_radii(vec2 point, vec2 center, vec2 inv) noexcept {
    if (inv.x <= 0.0F || inv.y <= 0.0F) return false;
    const vec2 normalized = (point - center) * inv;
    return vdot(normalized, normalized) <= 1.0F;
}

inline bool contains_cached_ellipse(vec2 point, const progpu_native_hit_test_primitive& p) noexcept {
    return contains_bounds(point, xy(p.data0), zw(p.data0)) &&
        contains_ellipse_from_inverse_radii(point, xy(p.data2), zw(p.data2));
}

inline bool rect_intersects_ellipse(vec2 rect_min, vec2 rect_max, vec2 ellipse_min, vec2 ellipse_max) noexcept {
    const vec2 radii = (ellipse_max - ellipse_min) * 0.5F;
    if (radii.x <= 0.0F || radii.y <= 0.0F) return false;
    const vec2 center = (ellipse_min + ellipse_max) * 0.5F;
    const vec2 closest = vclamp(center, rect_min, rect_max);
    const vec2 normalized = (closest - center) / radii;
    return vdot(normalized, normalized) <= 1.0F;
}

inline bool rect_intersects_ellipse_from_inverse_radii(vec2 rect_min, vec2 rect_max, vec2 center, vec2 inv) noexcept {
    if (inv.x <= 0.0F || inv.y <= 0.0F) return false;
    const vec2 closest = vclamp(center, rect_min, rect_max);
    const vec2 normalized = (closest - center) * inv;
    return vdot(normalized, normalized) <= 1.0F;
}

inline bool rect_intersects_cached_ellipse(vec2 rect_min, vec2 rect_max, const progpu_native_hit_test_primitive& p) noexcept {
    return rect_intersects_ellipse_from_inverse_radii(rect_min, rect_max, xy(p.data2), zw(p.data2));
}

inline bool ellipse_contains_rect(vec2 rect_min, vec2 rect_max, vec2 ellipse_min, vec2 ellipse_max) noexcept {
    return contains_ellipse(rect_min, ellipse_min, ellipse_max) &&
        contains_ellipse({rect_max.x, rect_min.y}, ellipse_min, ellipse_max) &&
        contains_ellipse(rect_max, ellipse_min, ellipse_max) &&
        contains_ellipse({rect_min.x, rect_max.y}, ellipse_min, ellipse_max);
}

inline bool ellipse_contains_rect_from_inverse_radii(vec2 rect_min, vec2 rect_max, vec2 center, vec2 inv) noexcept {
    return contains_ellipse_from_inverse_radii(rect_min, center, inv) &&
        contains_ellipse_from_inverse_radii({rect_max.x, rect_min.y}, center, inv) &&
        contains_ellipse_from_inverse_radii(rect_max, center, inv) &&
        contains_ellipse_from_inverse_radii({rect_min.x, rect_max.y}, center, inv);
}

inline bool cached_ellipse_contains_rect(vec2 rect_min, vec2 rect_max, const progpu_native_hit_test_primitive& p) noexcept {
    return ellipse_contains_rect_from_inverse_radii(rect_min, rect_max, xy(p.data2), zw(p.data2));
}

inline bool ellipses_may_intersect(vec2 a_center, vec2 a_inv, vec2 b_center, vec2 b_inv) noexcept {
    const vec2 a_radii = ellipse_radii_from_inverse(a_inv);
    const vec2 b_radii = ellipse_radii_from_inverse(b_inv);
    if (a_radii.x <= 0.0F || a_radii.y <= 0.0F || b_radii.x <= 0.0F || b_radii.y <= 0.0F) return false;
    const vec2 radii_sum = a_radii + b_radii;
    const vec2 normalized = (b_center - a_center) / radii_sum;
    return vdot(normalized, normalized) <= 1.0F;
}

inline bool ellipse_contains_ellipse_same_center(vec2 c_center, vec2 c_inv, vec2 i_center, vec2 i_inv) noexcept {
    if (!ellipse_centers_close(c_center, i_center)) return false;
    const vec2 c_radii = ellipse_radii_from_inverse(c_inv);
    const vec2 i_radii = ellipse_radii_from_inverse(i_inv);
    if (c_radii.x <= 0.0F || c_radii.y <= 0.0F || i_radii.x <= 0.0F || i_radii.y <= 0.0F) return false;
    return i_radii.x <= c_radii.x + 0.00001F && i_radii.y <= c_radii.y + 0.00001F;
}

inline bool contains_rounded_rect(vec2 point, vec2 min_value, vec2 max_value, vec2 radius) noexcept {
    if (!contains_bounds(point, min_value, max_value)) return false;
    const vec2 size = max_value - min_value;
    const float rx = std::min(std::fabs(radius.x), size.x * 0.5F);
    const float ry = std::min(std::fabs(radius.y), size.y * 0.5F);
    if (rx <= 0.0F || ry <= 0.0F) return true;
    const float left = min_value.x + rx;
    const float right = max_value.x - rx;
    const float top = min_value.y + ry;
    const float bottom = max_value.y - ry;
    if ((point.x >= left && point.x <= right) || (point.y >= top && point.y <= bottom)) return true;
    const vec2 center{point.x < left ? left : right, point.y < top ? top : bottom};
    const vec2 normalized = (point - center) / vec2{rx, ry};
    return vdot(normalized, normalized) <= 1.0F;
}

inline bool rect_intersects_rounded_rect(vec2 rmin, vec2 rmax, vec2 min_value, vec2 max_value, vec2 radius) noexcept {
    if (!intersects_bounds(rmin, rmax, min_value, max_value)) return false;
    const vec2 size = max_value - min_value;
    const float rx = std::min(std::fabs(radius.x), size.x * 0.5F);
    const float ry = std::min(std::fabs(radius.y), size.y * 0.5F);
    if (rx <= 0.0F || ry <= 0.0F) return true;
    if (intersects_bounds(rmin, rmax, {min_value.x + rx, min_value.y}, {max_value.x - rx, max_value.y}) ||
        intersects_bounds(rmin, rmax, {min_value.x, min_value.y + ry}, {max_value.x, max_value.y - ry})) {
        return true;
    }
    const vec2 cr{rx, ry};
    return rect_intersects_ellipse(rmin, rmax, min_value, min_value + cr * 2.0F) ||
        rect_intersects_ellipse(rmin, rmax, {max_value.x - 2.0F * rx, min_value.y}, {max_value.x, min_value.y + 2.0F * ry}) ||
        rect_intersects_ellipse(rmin, rmax, {max_value.x - 2.0F * rx, max_value.y - 2.0F * ry}, max_value) ||
        rect_intersects_ellipse(rmin, rmax, {min_value.x, max_value.y - 2.0F * ry}, {min_value.x + 2.0F * rx, max_value.y});
}

inline bool rounded_rect_contains_rect(vec2 rmin, vec2 rmax, vec2 min_value, vec2 max_value, vec2 radius) noexcept {
    return contains_rounded_rect(rmin, min_value, max_value, radius) &&
        contains_rounded_rect({rmax.x, rmin.y}, min_value, max_value, radius) &&
        contains_rounded_rect(rmax, min_value, max_value, radius) &&
        contains_rounded_rect({rmin.x, rmax.y}, min_value, max_value, radius);
}

inline bool rect_intersects_rect_stroke(vec2 rmin, vec2 rmax, const progpu_native_hit_test_primitive& p) noexcept {
    const float stroke = std::fabs(p.data1.z);
    if (stroke <= 0.0F) return false;
    const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.w);
    const vec2 hs{half_stroke, half_stroke};
    const vec2 omin = xy(p.data0);
    const vec2 omax = zw(p.data0);
    const vec2 outer_radius = vabs(xy(p.data1)) + hs;
    if (!rect_intersects_rounded_rect(rmin, rmax, omin - hs, omax + hs, outer_radius)) return false;
    const vec2 imin = omin + hs;
    const vec2 imax = omax - hs;
    if (imax.x <= imin.x || imax.y <= imin.y) return true;
    const vec2 inner_radius = vmax({0.0F, 0.0F}, vabs(xy(p.data1)) - hs);
    return !rounded_rect_contains_rect(rmin, rmax, imin, imax, inner_radius);
}

inline bool rect_contains_ellipse_region(vec2 rmin, vec2 rmax, vec2 q_center, vec2 q_inv) noexcept {
    if (rmax.x < rmin.x || rmax.y < rmin.y) return false;
    const vec2 qr = ellipse_radii_from_inverse(q_inv);
    if (qr.x <= 0.0F || qr.y <= 0.0F) return false;
    return contains_rect_bounds(rmin, rmax, q_center - qr, q_center + qr);
}

inline bool rounded_rect_intersects_ellipse_region(vec2 q_center, vec2 q_inv, vec2 min_value, vec2 max_value, vec2 radius) noexcept {
    const vec2 qr = ellipse_radii_from_inverse(q_inv);
    if (qr.x <= 0.0F || qr.y <= 0.0F) return false;
    if (!intersects_bounds(q_center - qr, q_center + qr, min_value, max_value)) return false;
    const vec2 size = max_value - min_value;
    const float rx = std::min(std::fabs(radius.x), size.x * 0.5F);
    const float ry = std::min(std::fabs(radius.y), size.y * 0.5F);
    if (rx <= 0.0F || ry <= 0.0F) {
        return rect_intersects_ellipse_from_inverse_radii(min_value, max_value, q_center, q_inv);
    }
    if (rect_intersects_ellipse_from_inverse_radii({min_value.x + rx, min_value.y}, {max_value.x - rx, max_value.y}, q_center, q_inv) ||
        rect_intersects_ellipse_from_inverse_radii({min_value.x, min_value.y + ry}, {max_value.x, max_value.y - ry}, q_center, q_inv)) {
        return true;
    }
    const vec2 cinv{1.0F / rx, 1.0F / ry};
    return ellipses_may_intersect(q_center, q_inv, {min_value.x + rx, min_value.y + ry}, cinv) ||
        ellipses_may_intersect(q_center, q_inv, {max_value.x - rx, min_value.y + ry}, cinv) ||
        ellipses_may_intersect(q_center, q_inv, {max_value.x - rx, max_value.y - ry}, cinv) ||
        ellipses_may_intersect(q_center, q_inv, {min_value.x + rx, max_value.y - ry}, cinv);
}

inline bool rounded_rect_contains_ellipse_region(vec2 q_center, vec2 q_inv, vec2 min_value, vec2 max_value, vec2 radius) noexcept {
    if (!rect_contains_ellipse_region(min_value, max_value, q_center, q_inv)) return false;
    const vec2 size = max_value - min_value;
    const float rx = std::min(std::fabs(radius.x), size.x * 0.5F);
    const float ry = std::min(std::fabs(radius.y), size.y * 0.5F);
    if (rx <= 0.0F || ry <= 0.0F) return true;
    return rect_contains_ellipse_region({min_value.x + rx, min_value.y}, {max_value.x - rx, max_value.y}, q_center, q_inv) ||
        rect_contains_ellipse_region({min_value.x, min_value.y + ry}, {max_value.x, max_value.y - ry}, q_center, q_inv);
}

inline bool rect_stroke_intersects_ellipse_region(vec2 q_center, vec2 q_inv, const progpu_native_hit_test_primitive& p) noexcept {
    const float stroke = std::fabs(p.data1.z);
    if (stroke <= 0.0F) return false;
    const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.w);
    const vec2 hs{half_stroke, half_stroke};
    const vec2 omin = xy(p.data0);
    const vec2 omax = zw(p.data0);
    if (!rounded_rect_intersects_ellipse_region(q_center, q_inv, omin - hs, omax + hs, vabs(xy(p.data1)) + hs)) return false;
    const vec2 imin = omin + hs;
    const vec2 imax = omax - hs;
    if (imax.x <= imin.x || imax.y <= imin.y) return true;
    return !rounded_rect_contains_ellipse_region(q_center, q_inv, imin, imax, vmax({0.0F, 0.0F}, vabs(xy(p.data1)) - hs));
}

inline bool contains_rect_stroke(vec2 point, const progpu_native_hit_test_primitive& p) noexcept {
    const float stroke = std::fabs(p.data1.z);
    if (stroke <= 0.0F) return false;
    const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.w);
    const vec2 hs{half_stroke, half_stroke};
    const vec2 omin = xy(p.data0);
    const vec2 omax = zw(p.data0);
    if (!contains_rounded_rect(point, omin - hs, omax + hs, vabs(xy(p.data1)) + hs)) return false;
    const vec2 imin = omin + hs;
    const vec2 imax = omax - hs;
    if (imax.x <= imin.x || imax.y <= imin.y) return true;
    return !contains_rounded_rect(point, imin, imax, vmax({0.0F, 0.0F}, vabs(xy(p.data1)) - hs));
}

inline bool ellipse_stroke_intersects_ellipse_region(vec2 q_center, vec2 q_inv, const progpu_native_hit_test_primitive& p) noexcept {
    const float stroke = std::fabs(p.data1.x);
    if (stroke <= 0.0F) return false;
    const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.y);
    const vec2 p_center = xy(p.data2);
    const vec2 p_radii = ellipse_radii_from_inverse(zw(p.data2));
    if (p_radii.x <= 0.0F || p_radii.y <= 0.0F) return false;
    const vec2 hs{half_stroke, half_stroke};
    const vec2 outer_inv = vec2{1.0F, 1.0F} / (p_radii + hs);
    if (!ellipses_may_intersect(q_center, q_inv, p_center, outer_inv)) return false;
    const vec2 inner_radii = p_radii - hs;
    if (inner_radii.x <= 0.0F || inner_radii.y <= 0.0F) return true;
    return !ellipse_contains_ellipse_same_center(p_center, vec2{1.0F, 1.0F} / inner_radii, q_center, q_inv);
}

inline bool rect_intersects_ellipse_stroke(vec2 rmin, vec2 rmax, const progpu_native_hit_test_primitive& p) noexcept {
    const float stroke = std::fabs(p.data1.x);
    if (stroke <= 0.0F) return false;
    const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.y);
    const vec2 center = xy(p.data2);
    const vec2 inv = zw(p.data2);
    if (inv.x <= 0.0F || inv.y <= 0.0F) return false;
    const vec2 radii{1.0F / inv.x, 1.0F / inv.y};
    const vec2 hs{half_stroke, half_stroke};
    if (!rect_intersects_ellipse_from_inverse_radii(rmin, rmax, center, vec2{1.0F, 1.0F} / (radii + hs))) return false;
    const vec2 inner_radii = radii - hs;
    if (inner_radii.x <= 0.0F || inner_radii.y <= 0.0F) return true;
    return !ellipse_contains_rect_from_inverse_radii(rmin, rmax, center, vec2{1.0F, 1.0F} / inner_radii);
}

inline bool contains_ellipse_stroke(vec2 point, const progpu_native_hit_test_primitive& p) noexcept {
    const float stroke = std::fabs(p.data1.x);
    if (stroke <= 0.0F) return false;
    const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.y);
    const vec2 center = xy(p.data2);
    const vec2 inv = zw(p.data2);
    if (inv.x <= 0.0F || inv.y <= 0.0F) return false;
    const vec2 radii{1.0F / inv.x, 1.0F / inv.y};
    const vec2 hs{half_stroke, half_stroke};
    if (!contains_ellipse_from_inverse_radii(point, center, vec2{1.0F, 1.0F} / (radii + hs))) return false;
    const vec2 inner_radii = radii - hs;
    if (inner_radii.x <= 0.0F || inner_radii.y <= 0.0F) return true;
    return !contains_ellipse_from_inverse_radii(point, center, vec2{1.0F, 1.0F} / inner_radii);
}

inline bool point_in_triangle(vec2 p, vec2 a, vec2 b, vec2 c) noexcept {
    const vec2 ab = b - a;
    const vec2 bc = c - b;
    const vec2 ca = a - c;
    const float d0 = ab.x * (p.y - a.y) - ab.y * (p.x - a.x);
    const float d1 = bc.x * (p.y - b.y) - bc.y * (p.x - b.x);
    const float d2 = ca.x * (p.y - c.y) - ca.y * (p.x - c.x);
    const bool has_neg = (d0 < 0.0F) || (d1 < 0.0F) || (d2 < 0.0F);
    const bool has_pos = (d0 > 0.0F) || (d1 > 0.0F) || (d2 > 0.0F);
    return !(has_neg && has_pos);
}

inline bool point_in_quad(vec2 p, vec2 a, vec2 b, vec2 c, vec2 d) noexcept {
    return point_in_triangle(p, a, b, c) || point_in_triangle(p, a, c, d);
}

inline bool contains_triangle_cap(vec2 point, vec2 base_center, vec2 outward, float half_stroke) noexcept {
    const vec2 normal{-outward.y, outward.x};
    return point_in_triangle(point,
        base_center - normal * half_stroke,
        base_center + normal * half_stroke,
        base_center + outward * half_stroke);
}

inline bool contains_line_cap(vec2 point, vec2 center, vec2 direction, float signed_distance, float along, float half_stroke, std::uint32_t cap, bool is_start) noexcept {
    if (cap == CAP_SQUARE) {
        return std::fabs(signed_distance) <= half_stroke && std::fabs(along) <= half_stroke;
    }
    if (cap == CAP_ROUND) {
        const vec2 delta = point - center;
        return vdot(delta, delta) <= half_stroke * half_stroke;
    }
    if (cap == CAP_TRIANGLE) {
        return contains_triangle_cap(point, center, is_start ? -direction : direction, half_stroke);
    }
    return false;
}

inline bool contains_line_stroke(vec2 point, const progpu_native_hit_test_primitive& p) noexcept {
    const vec2 start = xy(p.data0);
    const float stroke = std::fabs(p.data1.x);
    if (stroke <= 0.0F) return false;
    const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.y);
    const vec2 direction = xy(p.data2);
    const float segment_length = p.data2.z;
    const auto start_cap = static_cast<std::uint32_t>(p.data1.z);
    const auto end_cap = static_cast<std::uint32_t>(p.data1.w);
    if (segment_length <= 0.0001F) {
        if (start_cap == CAP_FLAT && end_cap == CAP_FLAT) return false;
        const vec2 delta = point - start;
        return vdot(delta, delta) <= half_stroke * half_stroke;
    }
    const vec2 offset = point - start;
    const float along = vdot(offset, direction);
    const float signed_distance = cross2(offset, direction);
    if (along >= 0.0F && along <= segment_length && std::fabs(signed_distance) <= half_stroke) return true;
    if (along < 0.0F) return contains_line_cap(point, start, direction, signed_distance, along, half_stroke, start_cap, true);
    return contains_line_cap(point, zw(p.data0), direction, signed_distance, along - segment_length, half_stroke, end_cap, false);
}

inline float distance_squared_to_segment(vec2 point, vec2 start, vec2 end) noexcept {
    const vec2 seg = end - start;
    const float len2 = vdot(seg, seg);
    if (len2 <= 0.00000001F) {
        const vec2 d = point - start;
        return vdot(d, d);
    }
    const float t = std::clamp(vdot(point - start, seg) / len2, 0.0F, 1.0F);
    const vec2 d = point - (start + seg * t);
    return vdot(d, d);
}

inline float distance_squared_to_rect(vec2 point, vec2 rmin, vec2 rmax) noexcept {
    const vec2 d = point - vclamp(point, rmin, rmax);
    return vdot(d, d);
}

inline bool segment_intersects_ellipse_region(vec2 start, vec2 end, vec2 q_center, vec2 q_inv) noexcept {
    if (q_inv.x <= 0.0F || q_inv.y <= 0.0F) return false;
    return distance_squared_to_segment({0.0F, 0.0F}, (start - q_center) * q_inv, (end - q_center) * q_inv) <= 1.0F;
}

inline bool quad_intersects_ellipse_region(vec2 a, vec2 b, vec2 c, vec2 d, vec2 q_center, vec2 q_inv) noexcept {
    if (contains_ellipse_from_inverse_radii(a, q_center, q_inv) ||
        contains_ellipse_from_inverse_radii(b, q_center, q_inv) ||
        contains_ellipse_from_inverse_radii(c, q_center, q_inv) ||
        contains_ellipse_from_inverse_radii(d, q_center, q_inv) ||
        point_in_quad(q_center, a, b, c, d)) {
        return true;
    }
    return segment_intersects_ellipse_region(a, b, q_center, q_inv) ||
        segment_intersects_ellipse_region(b, c, q_center, q_inv) ||
        segment_intersects_ellipse_region(c, d, q_center, q_inv) ||
        segment_intersects_ellipse_region(d, a, q_center, q_inv);
}

inline bool triangle_cap_intersects_ellipse_region(vec2 center, vec2 direction, float half_stroke, vec2 q_center, vec2 q_inv) noexcept {
    const vec2 normal{-direction.y, direction.x};
    const vec2 a = center - normal * half_stroke;
    const vec2 b = center + normal * half_stroke;
    const vec2 c = center + direction * half_stroke;
    if (contains_ellipse_from_inverse_radii(a, q_center, q_inv) ||
        contains_ellipse_from_inverse_radii(b, q_center, q_inv) ||
        contains_ellipse_from_inverse_radii(c, q_center, q_inv) ||
        point_in_triangle(q_center, a, b, c)) {
        return true;
    }
    return segment_intersects_ellipse_region(a, b, q_center, q_inv) ||
        segment_intersects_ellipse_region(b, c, q_center, q_inv) ||
        segment_intersects_ellipse_region(c, a, q_center, q_inv);
}

inline bool capped_line_stroke_intersects_ellipse_region(vec2 start, vec2 end, float half_stroke, std::uint32_t start_cap, std::uint32_t end_cap, vec2 q_center, vec2 q_inv) noexcept {
    if (half_stroke <= 0.0F || q_inv.x <= 0.0F || q_inv.y <= 0.0F) return false;
    const vec2 delta = end - start;
    const float segment_length = vlength(delta);
    if (segment_length <= 0.0001F) {
        if (start_cap == CAP_FLAT && end_cap == CAP_FLAT) return false;
        return ellipses_may_intersect(q_center, q_inv, start, {1.0F / half_stroke, 1.0F / half_stroke});
    }
    const vec2 direction = delta / segment_length;
    const vec2 normal{-direction.y, direction.x};
    const vec2 body_start = start - direction * (start_cap == CAP_SQUARE ? half_stroke : 0.0F);
    const vec2 body_end = end + direction * (end_cap == CAP_SQUARE ? half_stroke : 0.0F);
    if (quad_intersects_ellipse_region(
            body_start + normal * half_stroke,
            body_end + normal * half_stroke,
            body_end - normal * half_stroke,
            body_start - normal * half_stroke,
            q_center, q_inv)) {
        return true;
    }
    const vec2 cap_inv{1.0F / half_stroke, 1.0F / half_stroke};
    if (start_cap == CAP_ROUND && ellipses_may_intersect(q_center, q_inv, start, cap_inv)) return true;
    if (end_cap == CAP_ROUND && ellipses_may_intersect(q_center, q_inv, end, cap_inv)) return true;
    if (start_cap == CAP_TRIANGLE && triangle_cap_intersects_ellipse_region(start, -direction, half_stroke, q_center, q_inv)) return true;
    return end_cap == CAP_TRIANGLE && triangle_cap_intersects_ellipse_region(end, direction, half_stroke, q_center, q_inv);
}

inline bool line_stroke_intersects_ellipse_region(vec2 q_center, vec2 q_inv, const progpu_native_hit_test_primitive& p) noexcept {
    const float stroke = std::fabs(p.data1.x);
    if (stroke <= 0.0F || q_inv.x <= 0.0F || q_inv.y <= 0.0F) return false;
    const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.y);
    return capped_line_stroke_intersects_ellipse_region(
        xy(p.data0), zw(p.data0), half_stroke,
        static_cast<std::uint32_t>(p.data1.z), static_cast<std::uint32_t>(p.data1.w),
        q_center, q_inv);
}

inline bool segments_intersect(vec2 a, vec2 b, vec2 c, vec2 d) noexcept {
    const vec2 ab = b - a;
    const vec2 cd = d - c;
    const float denom = ab.x * cd.y - ab.y * cd.x;
    const vec2 ca = c - a;
    const float ca_cross_ab = ca.x * ab.y - ca.y * ab.x;
    if (std::fabs(denom) <= 0.000001F) {
        if (std::fabs(ca_cross_ab) > 0.0001F) return false;
        const vec2 ab_min = vmin(a, b);
        const vec2 ab_max = vmax(a, b);
        return ab_max.x >= std::min(c.x, d.x) && ab_min.x <= std::max(c.x, d.x) &&
            ab_max.y >= std::min(c.y, d.y) && ab_min.y <= std::max(c.y, d.y);
    }
    const float t = (ca.x * cd.y - ca.y * cd.x) / denom;
    const float u = ca_cross_ab / denom;
    return t >= 0.0F && t <= 1.0F && u >= 0.0F && u <= 1.0F;
}

inline bool segment_intersects_rect(vec2 start, vec2 end, vec2 rmin, vec2 rmax) noexcept {
    if (contains_bounds(start, rmin, rmax) || contains_bounds(end, rmin, rmax)) return true;
    const vec2 c0 = rmin;
    const vec2 c1{rmax.x, rmin.y};
    const vec2 c2 = rmax;
    const vec2 c3{rmin.x, rmax.y};
    return segments_intersect(start, end, c0, c1) ||
        segments_intersect(start, end, c1, c2) ||
        segments_intersect(start, end, c2, c3) ||
        segments_intersect(start, end, c3, c0);
}

inline bool quad_intersects_rect(vec2 a, vec2 b, vec2 c, vec2 d, vec2 rmin, vec2 rmax) noexcept {
    if (contains_bounds(a, rmin, rmax) || contains_bounds(b, rmin, rmax) ||
        contains_bounds(c, rmin, rmax) || contains_bounds(d, rmin, rmax)) {
        return true;
    }
    const std::array<vec2, 4U> corners{{{rmin.x, rmin.y}, {rmax.x, rmin.y}, {rmax.x, rmax.y}, {rmin.x, rmax.y}}};
    for (const auto corner : corners) {
        if (point_in_quad(corner, a, b, c, d)) return true;
    }
    return segment_intersects_rect(a, b, rmin, rmax) ||
        segment_intersects_rect(b, c, rmin, rmax) ||
        segment_intersects_rect(c, d, rmin, rmax) ||
        segment_intersects_rect(d, a, rmin, rmax);
}

inline bool triangle_cap_intersects_rect(vec2 center, vec2 direction, float half_stroke, vec2 rmin, vec2 rmax) noexcept {
    const vec2 normal{-direction.y, direction.x};
    const vec2 a = center - normal * half_stroke;
    const vec2 b = center + normal * half_stroke;
    const vec2 c = center + direction * half_stroke;
    if (contains_bounds(a, rmin, rmax) || contains_bounds(b, rmin, rmax) || contains_bounds(c, rmin, rmax)) return true;
    const std::array<vec2, 4U> corners{{{rmin.x, rmin.y}, {rmax.x, rmin.y}, {rmax.x, rmax.y}, {rmin.x, rmax.y}}};
    for (const auto corner : corners) {
        if (point_in_triangle(corner, a, b, c)) return true;
    }
    return segment_intersects_rect(a, b, rmin, rmax) ||
        segment_intersects_rect(b, c, rmin, rmax) ||
        segment_intersects_rect(c, a, rmin, rmax);
}

inline bool capped_line_stroke_intersects_rect(vec2 start, vec2 end, float half_stroke, std::uint32_t start_cap, std::uint32_t end_cap, vec2 rmin, vec2 rmax) noexcept {
    if (half_stroke <= 0.0F) return false;
    const vec2 delta = end - start;
    const float segment_length = vlength(delta);
    if (segment_length <= 0.0001F) {
        if (start_cap == CAP_FLAT && end_cap == CAP_FLAT) return false;
        return distance_squared_to_rect(start, rmin, rmax) <= half_stroke * half_stroke;
    }
    const vec2 direction = delta / segment_length;
    const vec2 normal{-direction.y, direction.x};
    const vec2 body_start = start - direction * (start_cap == CAP_SQUARE ? half_stroke : 0.0F);
    const vec2 body_end = end + direction * (end_cap == CAP_SQUARE ? half_stroke : 0.0F);
    if (quad_intersects_rect(
            body_start + normal * half_stroke,
            body_end + normal * half_stroke,
            body_end - normal * half_stroke,
            body_start - normal * half_stroke,
            rmin, rmax)) {
        return true;
    }
    if (start_cap == CAP_ROUND && distance_squared_to_rect(start, rmin, rmax) <= half_stroke * half_stroke) return true;
    if (end_cap == CAP_ROUND && distance_squared_to_rect(end, rmin, rmax) <= half_stroke * half_stroke) return true;
    if (start_cap == CAP_TRIANGLE && triangle_cap_intersects_rect(start, -direction, half_stroke, rmin, rmax)) return true;
    return end_cap == CAP_TRIANGLE && triangle_cap_intersects_rect(end, direction, half_stroke, rmin, rmax);
}

inline bool line_stroke_intersects_rect(vec2 rmin, vec2 rmax, const progpu_native_hit_test_primitive& p) noexcept {
    const float stroke = std::fabs(p.data1.x);
    if (stroke <= 0.0F) return false;
    const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.y);
    return capped_line_stroke_intersects_rect(
        xy(p.data0), zw(p.data0), half_stroke,
        static_cast<std::uint32_t>(p.data1.z), static_cast<std::uint32_t>(p.data1.w),
        rmin, rmax);
}

inline vec2 evaluate_quadratic_segment(const progpu_native_path_segment& seg, float t) noexcept {
    const float u = 1.0F - t;
    const vec2 p0 = to_vec2(seg.p0);
    const vec2 p1 = to_vec2(seg.p1);
    const vec2 p2 = to_vec2(seg.p2);
    if (seg.kind == SEGMENT_RATIONAL_QUADRATIC) {
        const float w = std::bit_cast<float>(seg.pad0);
        const float denom = u * u + 2.0F * w * u * t + t * t;
        return (u * u * p0 + (2.0F * w * u * t) * p1 + t * t * p2) / denom;
    }
    return u * u * p0 + (2.0F * u * t) * p1 + t * t * p2;
}

inline vec2 evaluate_cubic_segment(const progpu_native_path_segment& seg, float t) noexcept {
    const float u = 1.0F - t;
    const float uu = u * u;
    const float tt = t * t;
    const vec2 p0 = to_vec2(seg.p0);
    const vec2 p1 = to_vec2(seg.p1);
    const vec2 p2 = to_vec2(seg.p2);
    const vec2 p3 = to_vec2(seg.p3);
    if (seg.kind == SEGMENT_RATIONAL_CUBIC) {
        const float w1 = std::bit_cast<float>(seg.pad0);
        const float w2 = std::bit_cast<float>(seg.pad1);
        const float denom = uu * u + 3.0F * w1 * uu * t + 3.0F * w2 * u * tt + tt * t;
        return (uu * u * p0 + (3.0F * w1 * uu * t) * p1 + (3.0F * w2 * u * tt) * p2 + tt * t * p3) / denom;
    }
    return uu * u * p0 + (3.0F * uu * t) * p1 + (3.0F * u * tt) * p2 + tt * t * p3;
}

inline vec2 evaluate_arc(const progpu_native_path_segment& seg, float t) noexcept {
    const float theta_start = std::bit_cast<float>(seg.pad0);
    const float delta_theta = std::bit_cast<float>(seg.pad1);
    const float rotation = std::bit_cast<float>(seg.pad2);
    const float theta = theta_start + delta_theta * t;
    const vec2 local{std::cos(theta) * seg.p3.x, std::sin(theta) * seg.p3.y};
    const float c = std::cos(rotation);
    const float s = std::sin(rotation);
    return to_vec2(seg.p2) + vec2{local.x * c - local.y * s, local.x * s + local.y * c};
}

inline std::uint32_t path_stroke_sample_count(const progpu_native_path_segment& seg) noexcept {
    if (seg.kind == SEGMENT_LINE) return 1U;
    if (seg.kind == SEGMENT_QUADRATIC || seg.kind == SEGMENT_RATIONAL_QUADRATIC) return PATH_QUADRATIC_STEPS;
    if (seg.kind == SEGMENT_CUBIC || seg.kind == SEGMENT_RATIONAL_CUBIC) return PATH_CUBIC_STEPS;
    if (seg.kind == SEGMENT_ARC) return PATH_ARC_STEPS;
    return 0U;
}

inline vec2 path_stroke_sample(const progpu_native_path_segment& seg, std::uint32_t step, std::uint32_t count) noexcept {
    if (seg.kind == SEGMENT_LINE) return to_vec2(seg.p1);
    const float t = static_cast<float>(step) / static_cast<float>(count);
    if (seg.kind == SEGMENT_QUADRATIC || seg.kind == SEGMENT_RATIONAL_QUADRATIC) return evaluate_quadratic_segment(seg, t);
    if (seg.kind == SEGMENT_CUBIC || seg.kind == SEGMENT_RATIONAL_CUBIC) return evaluate_cubic_segment(seg, t);
    return evaluate_arc(seg, t);
}

inline vec2 path_segment_end_point(const progpu_native_path_segment& seg) noexcept {
    if (seg.kind == SEGMENT_QUADRATIC || seg.kind == SEGMENT_RATIONAL_QUADRATIC) return to_vec2(seg.p2);
    if (seg.kind == SEGMENT_CUBIC || seg.kind == SEGMENT_RATIONAL_CUBIC) return to_vec2(seg.p3);
    return to_vec2(seg.p1);
}

inline vec2 evaluate_arc_tangent(const progpu_native_path_segment& seg, float t) noexcept {
    const float theta_start = std::bit_cast<float>(seg.pad0);
    const float delta_theta = std::bit_cast<float>(seg.pad1);
    const float rotation = std::bit_cast<float>(seg.pad2);
    const float theta = theta_start + delta_theta * t;
    const vec2 local = vec2{-std::sin(theta) * seg.p3.x, std::cos(theta) * seg.p3.y} * delta_theta;
    const float c = std::cos(rotation);
    const float s = std::sin(rotation);
    return {local.x * c - local.y * s, local.x * s + local.y * c};
}

inline vec2 path_segment_start_tangent(const progpu_native_path_segment& seg) noexcept {
    const vec2 p0 = to_vec2(seg.p0);
    const vec2 p1 = to_vec2(seg.p1);
    const vec2 p2 = to_vec2(seg.p2);
    const vec2 p3 = to_vec2(seg.p3);
    if (seg.kind == SEGMENT_LINE) return p1 - p0;
    if (seg.kind == SEGMENT_QUADRATIC || seg.kind == SEGMENT_RATIONAL_QUADRATIC) {
        const vec2 first = p1 - p0;
        return vdot(first, first) > 1e-12F ? first : (p2 - p0);
    }
    if (seg.kind == SEGMENT_CUBIC || seg.kind == SEGMENT_RATIONAL_CUBIC) {
        const vec2 first = p1 - p0;
        if (vdot(first, first) > 1e-12F) return first;
        const vec2 second = p2 - p0;
        return vdot(second, second) > 1e-12F ? second : (p3 - p0);
    }
    const vec2 tangent = evaluate_arc_tangent(seg, 0.0F);
    return vdot(tangent, tangent) > 1e-12F ? tangent : (p1 - p0);
}

inline vec2 path_segment_end_tangent(const progpu_native_path_segment& seg) noexcept {
    const vec2 p0 = to_vec2(seg.p0);
    const vec2 p1 = to_vec2(seg.p1);
    const vec2 p2 = to_vec2(seg.p2);
    const vec2 p3 = to_vec2(seg.p3);
    if (seg.kind == SEGMENT_LINE) return p1 - p0;
    if (seg.kind == SEGMENT_QUADRATIC || seg.kind == SEGMENT_RATIONAL_QUADRATIC) {
        const vec2 last = p2 - p1;
        return vdot(last, last) > 1e-12F ? last : (p2 - p0);
    }
    if (seg.kind == SEGMENT_CUBIC || seg.kind == SEGMENT_RATIONAL_CUBIC) {
        const vec2 last = p3 - p2;
        if (vdot(last, last) > 1e-12F) return last;
        const vec2 previous = p3 - p1;
        return vdot(previous, previous) > 1e-12F ? previous : (p3 - p0);
    }
    const vec2 tangent = evaluate_arc_tangent(seg, 1.0F);
    return vdot(tangent, tangent) > 1e-12F ? tangent : (p1 - p0);
}

struct evaluator final {
    progpu_native_hit_test_query query{};
    std::span<const progpu_native_hit_test_node> nodes;
    std::span<const std::uint32_t> primitive_indices;
    std::span<const progpu_native_hit_test_primitive> primitives;
    std::span<const progpu_native_path_segment> path_segments;
    std::span<progpu_native_hit_test_result> results;

    bool query_uses_bounds() const noexcept { return (query.flags & QUERY_MODE_BOUNDS) != 0U; }
    bool query_uses_ellipse_region() const noexcept { return (query.flags & QUERY_MODE_ELLIPSE_REGION) != 0U; }
    bool query_requires_window_containment() const noexcept { return (query.flags & QUERY_MODE_WINDOW_CONTAINMENT) != 0U; }
    std::uint32_t query_result_capacity() const noexcept { return query.flags & QUERY_RESULT_CAPACITY_MASK; }
    std::uint32_t effective_result_capacity() const noexcept {
        const std::uint32_t requested = query_result_capacity();
        if (requested == 0U || results.size() <= 1U) return 0U;
        return std::min(requested, static_cast<std::uint32_t>(results.size() - 1U));
    }
    bool detail_admitted(std::uint32_t detail, bool region_query, bool force_window = false) const noexcept {
        if (region_query && (force_window || query_requires_window_containment())) {
            return detail == INTERSECTION_DETAIL_FULLY_INSIDE;
        }
        return detail != INTERSECTION_DETAIL_EMPTY;
    }
    vec2 query_region_min() const noexcept { return vmin(to_vec2(query.point), to_vec2(query.region_max)); }
    vec2 query_region_max() const noexcept { return vmax(to_vec2(query.point), to_vec2(query.region_max)); }

    bool query_intersects_bounds(vec2 min_value, vec2 max_value) const noexcept {
        if (query_uses_ellipse_region()) return rect_intersects_ellipse(min_value, max_value, query_region_min(), query_region_max());
        if (query_uses_bounds()) return intersects_bounds(query_region_min(), query_region_max(), min_value, max_value);
        return contains_bounds(to_vec2(query.point), min_value, max_value);
    }

    bool primitive_is_hit_test_visible(const progpu_native_hit_test_primitive& p) const noexcept {
        const bool region_query = query_uses_bounds() || query_uses_ellipse_region();
        const std::uint32_t excluded = region_query ? FLAG_POINT_ONLY : FLAG_REGION_ONLY;
        return (p.flags & FLAG_VISIBLE) != 0U &&
            (p.flags & FLAG_HIT_TEST_VISIBLE) != 0U &&
            (p.flags & excluded) == 0U;
    }

    static bool primitive_is_axis_aligned(const progpu_native_hit_test_primitive& p) noexcept {
        return std::fabs(p.inverse_transform0.y) <= 0.00001F && std::fabs(p.inverse_transform1.x) <= 0.00001F;
    }

    bool primitive_has_clip(const progpu_native_hit_test_primitive& p) const noexcept {
        return p.clip_segment_count != 0U && p.clip_start_segment < query.path_segment_count && p.clip_flags != 0U;
    }

    bool primitive_can_fully_contain_query_bounds(const progpu_native_hit_test_primitive& p) const noexcept {
        if (primitive_has_clip(p)) return false;
        if (p.kind == KIND_BOUNDS) return primitive_is_axis_aligned(p);
        if (p.kind == KIND_RECT_FILL) {
            return primitive_is_axis_aligned(p) && std::fabs(p.data1.x) <= 0.00001F && std::fabs(p.data1.y) <= 0.00001F;
        }
        return false;
    }

    bool primitive_uses_precise_bounds_region_test(const progpu_native_hit_test_primitive& p) const noexcept {
        return primitive_has_clip(p) || (primitive_is_axis_aligned(p) && p.kind >= KIND_RECT_FILL && p.kind <= KIND_PATH_STROKE);
    }

    bool primitive_uses_precise_ellipse_region_test(const progpu_native_hit_test_primitive& p) const noexcept {
        return primitive_has_clip(p) || (primitive_is_axis_aligned(p) && p.kind <= KIND_PATH_STROKE);
    }

    static bool segment_convex_hull_bounds(
        const progpu_native_path_segment& seg,
        vec2& min_out,
        vec2& max_out) noexcept {
        if (seg.kind == SEGMENT_LINE) {
            const vec2 p0 = to_vec2(seg.p0);
            const vec2 p1 = to_vec2(seg.p1);
            min_out = vmin(p0, p1);
            max_out = vmax(p0, p1);
            return true;
        }
        if (seg.kind == SEGMENT_QUADRATIC || seg.kind == SEGMENT_RATIONAL_QUADRATIC) {
            const vec2 p0 = to_vec2(seg.p0);
            const vec2 p1 = to_vec2(seg.p1);
            const vec2 p2 = to_vec2(seg.p2);
            min_out = vmin(vmin(p0, p1), p2);
            max_out = vmax(vmax(p0, p1), p2);
            return true;
        }
        if (seg.kind == SEGMENT_CUBIC || seg.kind == SEGMENT_RATIONAL_CUBIC) {
            const vec2 p0 = to_vec2(seg.p0);
            const vec2 p1 = to_vec2(seg.p1);
            const vec2 p2 = to_vec2(seg.p2);
            const vec2 p3 = to_vec2(seg.p3);
            min_out = vmin(vmin(p0, p1), vmin(p2, p3));
            max_out = vmax(vmax(p0, p1), vmax(p2, p3));
            return true;
        }
        return false;
    }

    bool contains_path_fill_segments(vec2 point, std::uint32_t start_segment, std::uint32_t segment_count, std::uint32_t fill_rule) const noexcept {
        if (segment_count == 0U || start_segment >= query.path_segment_count) return false;
        const std::uint32_t end_segment = std::min(start_segment + segment_count, query.path_segment_count);
        bool boundary = false;
        bool even_odd = false;
        std::int32_t winding = 0;
        const auto accum = [&](vec2 start, vec2 end) noexcept {
            const vec2 seg = end - start;
            const float len2 = vdot(seg, seg);
            const float sdx = point.x - start.x;
            const float sdy = point.y - start.y;
            float dist2 = sdx * sdx + sdy * sdy;
            if (len2 > 0.00000001F) {
                const float t = std::min(std::max((sdx * seg.x + sdy * seg.y) / len2, 0.0F), 1.0F);
                const float dx = point.x - (start.x + seg.x * t);
                const float dy = point.y - (start.y + seg.y * t);
                dist2 = dx * dx + dy * dy;
            }
            const bool on_b = dist2 <= (0.0001F * 0.0001F);
            boundary = boundary || on_b;
            if (seg.y != 0.0F && !on_b) {
                const bool crosses_y = (start.y > point.y) != (end.y > point.y);
                if (crosses_y) {
                    if (fill_rule == FILL_RULE_EVEN_ODD) {
                        const float ix = (seg.x * sdy / seg.y) + start.x;
                        if (point.x < ix) even_odd = !even_odd;
                    } else {
                        const float c = seg.x * sdy - seg.y * sdx;
                        if (start.y <= point.y && end.y > point.y && c > 0.0F) ++winding;
                        if (start.y > point.y && end.y <= point.y && c < 0.0F) --winding;
                    }
                }
            }
        };
        for (std::uint32_t idx = start_segment; idx < end_segment; ++idx) {
            const auto& seg = path_segments[idx];
            vec2 bmin{}, bmax{};
            if (segment_convex_hull_bounds(seg, bmin, bmax) &&
                (point.y < bmin.y - 0.0002F || point.y > bmax.y + 0.0002F ||
                 point.x > bmax.x + 0.0002F)) {
                continue;
            }
            const std::uint32_t count = path_stroke_sample_count(seg);
            vec2 prev = to_vec2(seg.p0);
            for (std::uint32_t step = 1U; step <= count; ++step) {
                const vec2 next = path_stroke_sample(seg, step, count);
                accum(prev, next);
                prev = next;
            }
            if (boundary) return true;
        }
        return fill_rule == FILL_RULE_EVEN_ODD ? (boundary || even_odd) : (boundary || winding != 0);
    }

    // Evaluate all 4 rectangle corners + boundary intersection in ONE pass over path segments (4x faster!).
    std::uint32_t classify_path_fill_rect_intersection_detail_range(vec2 rmin, vec2 rmax, std::uint32_t start_segment, std::uint32_t segment_count, std::uint32_t fill_rule) const noexcept {
        if (segment_count == 0U || start_segment >= query.path_segment_count) return INTERSECTION_DETAIL_EMPTY;
        const std::uint32_t end_segment = std::min(start_segment + segment_count, query.path_segment_count);
        const std::array<vec2, 4U> corners{{{rmin.x, rmin.y}, {rmax.x, rmin.y}, {rmax.x, rmax.y}, {rmin.x, rmax.y}}};
        std::array<bool, 4U> on_boundary{};
        std::array<bool, 4U> even_odd{};
        std::array<std::int32_t, 4U> winding{};
        bool rect_boundary_hit = false;

        const auto accum_subseg = [&](vec2 start, vec2 end) noexcept {
            if (!rect_boundary_hit && segment_intersects_rect(start, end, rmin, rmax)) {
                rect_boundary_hit = true;
            }
            const vec2 seg = end - start;
            const float len2 = vdot(seg, seg);
            const float min_y = std::min(start.y, end.y);
            const float max_y = std::max(start.y, end.y);
            if (rmax.y < min_y - 0.0002F || rmin.y > max_y + 0.0002F) {
                return;
            }
            for (std::size_t k = 0U; k < 4U; ++k) {
                if (on_boundary[k]) continue;
                const vec2 pt = corners[k];
                const float sdx = pt.x - start.x;
                const float sdy = pt.y - start.y;
                float dist2 = sdx * sdx + sdy * sdy;
                if (len2 > 0.00000001F) {
                    const float t = std::min(std::max((sdx * seg.x + sdy * seg.y) / len2, 0.0F), 1.0F);
                    const float dx = pt.x - (start.x + seg.x * t);
                    const float dy = pt.y - (start.y + seg.y * t);
                    dist2 = dx * dx + dy * dy;
                }
                if (dist2 <= (0.0001F * 0.0001F)) {
                    on_boundary[k] = true;
                    continue;
                }
                if (seg.y != 0.0F && ((start.y > pt.y) != (end.y > pt.y))) {
                    if (fill_rule == FILL_RULE_EVEN_ODD) {
                        const float ix = (seg.x * sdy / seg.y) + start.x;
                        if (pt.x < ix) even_odd[k] = !even_odd[k];
                    } else {
                        const float c = seg.x * sdy - seg.y * sdx;
                        if (start.y <= pt.y && end.y > pt.y && c > 0.0F) ++winding[k];
                        if (start.y > pt.y && end.y <= pt.y && c < 0.0F) --winding[k];
                    }
                }
            }
        };

        for (std::uint32_t idx = start_segment; idx < end_segment; ++idx) {
            const auto& seg = path_segments[idx];
            vec2 bmin{}, bmax{};
            if (segment_convex_hull_bounds(seg, bmin, bmax) &&
                (rmax.y < bmin.y - 0.0002F || rmin.y > bmax.y + 0.0002F ||
                 rmin.x > bmax.x + 0.0002F)) {
                continue;
            }
            const std::uint32_t count = path_stroke_sample_count(seg);
            vec2 prev = to_vec2(seg.p0);
            for (std::uint32_t step = 1U; step <= count; ++step) {
                const vec2 next = path_stroke_sample(seg, step, count);
                accum_subseg(prev, next);
                prev = next;
            }
        }
        const auto inside = [&](std::size_t k) noexcept {
            return fill_rule == FILL_RULE_EVEN_ODD
                ? (on_boundary[k] || even_odd[k])
                : (on_boundary[k] || winding[k] != 0);
        };
        const bool c0 = inside(0U), c1 = inside(1U), c2 = inside(2U), c3 = inside(3U);
        if (c0 && c1 && c2 && c3) return rect_boundary_hit ? INTERSECTION_DETAIL_INTERSECTS : INTERSECTION_DETAIL_FULLY_CONTAINS;
        if (c0 || c1 || c2 || c3 || rect_boundary_hit) return INTERSECTION_DETAIL_INTERSECTS;
        return INTERSECTION_DETAIL_EMPTY;
    }

    bool path_fill_segments_intersect_rect_range(vec2 rmin, vec2 rmax, std::uint32_t start_segment, std::uint32_t segment_count) const noexcept {
        if (segment_count == 0U || start_segment >= query.path_segment_count) return false;
        const std::uint32_t end_segment = std::min(start_segment + segment_count, query.path_segment_count);
        for (std::uint32_t idx = start_segment; idx < end_segment; ++idx) {
            const auto& seg = path_segments[idx];
            vec2 bmin{}, bmax{};
            if (segment_convex_hull_bounds(seg, bmin, bmax) &&
                !intersects_bounds(rmin, rmax, bmin, bmax)) {
                continue;
            }
            const std::uint32_t count = path_stroke_sample_count(seg);
            vec2 prev = to_vec2(seg.p0);
            for (std::uint32_t step = 1U; step <= count; ++step) {
                const vec2 next = path_stroke_sample(seg, step, count);
                if (segment_intersects_rect(prev, next, rmin, rmax)) return true;
                prev = next;
            }
        }
        return false;
    }

    bool path_fill_segments_intersect_ellipse_region_range(vec2 q_center, vec2 q_inv, std::uint32_t start_segment, std::uint32_t segment_count) const noexcept {
        if (segment_count == 0U || start_segment >= query.path_segment_count) return false;
        const std::uint32_t end_segment = std::min(start_segment + segment_count, query.path_segment_count);
        for (std::uint32_t idx = start_segment; idx < end_segment; ++idx) {
            const auto& seg = path_segments[idx];
            const std::uint32_t count = path_stroke_sample_count(seg);
            vec2 prev = to_vec2(seg.p0);
            for (std::uint32_t step = 1U; step <= count; ++step) {
                const vec2 next = path_stroke_sample(seg, step, count);
                if (segment_intersects_ellipse_region(prev, next, q_center, q_inv)) return true;
                prev = next;
            }
        }
        return false;
    }

    std::uint32_t classify_path_fill_ellipse_region_intersection_detail_range(vec2 q_center, vec2 q_inv, std::uint32_t start_segment, std::uint32_t segment_count, std::uint32_t fill_rule) const noexcept {
        const vec2 radii = ellipse_radii_from_inverse(q_inv);
        if (radii.x <= 0.0F || radii.y <= 0.0F) return INTERSECTION_DETAIL_EMPTY;
        if (path_fill_segments_intersect_ellipse_region_range(q_center, q_inv, start_segment, segment_count) ||
            contains_path_fill_segments(q_center, start_segment, segment_count, fill_rule)) {
            return INTERSECTION_DETAIL_INTERSECTS;
        }
        if (contains_path_fill_segments({q_center.x + radii.x, q_center.y}, start_segment, segment_count, fill_rule) ||
            contains_path_fill_segments({q_center.x - radii.x, q_center.y}, start_segment, segment_count, fill_rule) ||
            contains_path_fill_segments({q_center.x, q_center.y + radii.y}, start_segment, segment_count, fill_rule) ||
            contains_path_fill_segments({q_center.x, q_center.y - radii.y}, start_segment, segment_count, fill_rule)) {
            return INTERSECTION_DETAIL_INTERSECTS;
        }
        return INTERSECTION_DETAIL_EMPTY;
    }

    bool point_passes_path_endpoint_caps(vec2 point, float half_stroke, std::uint32_t start_segment, std::uint32_t end_segment, std::uint32_t start_cap, std::uint32_t end_cap) const noexcept {
        if (start_cap != CAP_ROUND) {
            const auto& first = path_segments[start_segment];
            const vec2 dd = path_segment_start_tangent(first);
            const float dl = vlength(dd);
            if (dl > 0.000001F) {
                const vec2 dir = dd / dl;
                const vec2 off = point - to_vec2(first.p0);
                const float along = vdot(off, dir);
                if (along < 0.0F && !contains_line_cap(point, to_vec2(first.p0), dir, cross2(off, dir), along, half_stroke, start_cap, true)) {
                    return false;
                }
            }
        }
        if (end_cap != CAP_ROUND) {
            const auto& last = path_segments[end_segment - 1U];
            const vec2 ep = path_segment_end_point(last);
            const vec2 dd = path_segment_end_tangent(last);
            const float dl = vlength(dd);
            if (dl > 0.000001F) {
                const vec2 dir = dd / dl;
                const vec2 off = point - ep;
                const float along = vdot(off, dir);
                if (along > 0.0F && !contains_line_cap(point, ep, dir, cross2(off, dir), along, half_stroke, end_cap, false)) {
                    return false;
                }
            }
        }
        return true;
    }

    static bool path_stroke_line_hit(vec2 point, vec2 start, vec2 end, float half_stroke, std::uint32_t start_cap, std::uint32_t end_cap, bool is_first, bool is_last) noexcept {
        const vec2 delta = end - start;
        const float len = vlength(delta);
        if (len <= 0.0001F) {
            const std::uint32_t sc = is_first ? start_cap : CAP_ROUND;
            const std::uint32_t ec = is_last ? end_cap : CAP_ROUND;
            if (sc == CAP_FLAT && ec == CAP_FLAT) return false;
            const vec2 d = point - start;
            return vdot(d, d) <= half_stroke * half_stroke;
        }
        const vec2 dir = delta / len;
        const vec2 off = point - start;
        const float along = vdot(off, dir);
        const float sd = cross2(off, dir);
        if (along >= 0.0F && along <= len && std::fabs(sd) <= half_stroke) return true;
        if (along < 0.0F) return contains_line_cap(point, start, dir, sd, along, half_stroke, is_first ? start_cap : CAP_ROUND, true);
        return contains_line_cap(point, end, dir, sd, along - len, half_stroke, is_last ? end_cap : CAP_ROUND, false);
    }

    bool contains_path_stroke(vec2 point, const progpu_native_hit_test_primitive& p) const noexcept {
        const auto start_seg = static_cast<std::uint32_t>(p.data1.x + 0.5F);
        const auto seg_count = static_cast<std::uint32_t>(p.data1.y + 0.5F);
        const float stroke = std::fabs(p.data1.z);
        if (stroke <= 0.0F || seg_count == 0U || start_seg >= query.path_segment_count) return false;
        const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.w);
        const auto start_cap = static_cast<std::uint32_t>(p.data2.x + 0.5F);
        const auto end_cap = static_cast<std::uint32_t>(p.data2.y + 0.5F);
        const std::uint32_t end_seg = std::min(start_seg + seg_count, query.path_segment_count);
        if (!point_passes_path_endpoint_caps(point, half_stroke, start_seg, end_seg, start_cap, end_cap)) return false;
        for (std::uint32_t idx = start_seg; idx < end_seg; ++idx) {
            const auto& seg = path_segments[idx];
            const std::uint32_t count = path_stroke_sample_count(seg);
            vec2 prev = to_vec2(seg.p0);
            for (std::uint32_t step = 1U; step <= count; ++step) {
                const vec2 next = path_stroke_sample(seg, step, count);
                if (path_stroke_line_hit(point, prev, next, half_stroke, start_cap, end_cap,
                        idx == start_seg && step == 1U, idx + 1U == end_seg && step == count)) {
                    return true;
                }
                prev = next;
            }
        }
        return false;
    }

    bool path_stroke_intersects_rect(vec2 rmin, vec2 rmax, const progpu_native_hit_test_primitive& p) const noexcept {
        const auto start_seg = static_cast<std::uint32_t>(p.data1.x + 0.5F);
        const auto seg_count = static_cast<std::uint32_t>(p.data1.y + 0.5F);
        const float stroke = std::fabs(p.data1.z);
        if (stroke <= 0.0F || seg_count == 0U || start_seg >= query.path_segment_count) return false;
        const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.w);
        const auto start_cap = static_cast<std::uint32_t>(p.data2.x + 0.5F);
        const auto end_cap = static_cast<std::uint32_t>(p.data2.y + 0.5F);
        const std::uint32_t end_seg = std::min(start_seg + seg_count, query.path_segment_count);
        for (std::uint32_t idx = start_seg; idx < end_seg; ++idx) {
            const auto& seg = path_segments[idx];
            const std::uint32_t count = path_stroke_sample_count(seg);
            vec2 prev = to_vec2(seg.p0);
            for (std::uint32_t step = 1U; step <= count; ++step) {
                const vec2 next = path_stroke_sample(seg, step, count);
                const std::uint32_t sc = (idx == start_seg && step == 1U) ? start_cap : CAP_ROUND;
                const std::uint32_t ec = (idx + 1U == end_seg && step == count) ? end_cap : CAP_ROUND;
                if (capped_line_stroke_intersects_rect(prev, next, half_stroke, sc, ec, rmin, rmax)) return true;
                prev = next;
            }
        }
        return false;
    }

    bool path_stroke_intersects_ellipse_region(vec2 q_center, vec2 q_inv, const progpu_native_hit_test_primitive& p) const noexcept {
        const auto start_seg = static_cast<std::uint32_t>(p.data1.x + 0.5F);
        const auto seg_count = static_cast<std::uint32_t>(p.data1.y + 0.5F);
        const float stroke = std::fabs(p.data1.z);
        if (stroke <= 0.0F || seg_count == 0U || start_seg >= query.path_segment_count) return false;
        const float half_stroke = stroke * 0.5F + std::max(0.0F, p.data1.w);
        const auto start_cap = static_cast<std::uint32_t>(p.data2.x + 0.5F);
        const auto end_cap = static_cast<std::uint32_t>(p.data2.y + 0.5F);
        const std::uint32_t end_seg = std::min(start_seg + seg_count, query.path_segment_count);
        for (std::uint32_t idx = start_seg; idx < end_seg; ++idx) {
            const auto& seg = path_segments[idx];
            const std::uint32_t count = path_stroke_sample_count(seg);
            vec2 prev = to_vec2(seg.p0);
            for (std::uint32_t step = 1U; step <= count; ++step) {
                const vec2 next = path_stroke_sample(seg, step, count);
                const std::uint32_t sc = (idx == start_seg && step == 1U) ? start_cap : CAP_ROUND;
                const std::uint32_t ec = (idx + 1U == end_seg && step == count) ? end_cap : CAP_ROUND;
                if (capped_line_stroke_intersects_ellipse_region(prev, next, half_stroke, sc, ec, q_center, q_inv)) return true;
                prev = next;
            }
        }
        return false;
    }

    bool precise_hit(vec2 point, const progpu_native_hit_test_primitive& p) const noexcept {
        if (!primitive_is_hit_test_visible(p)) return false;
        if (!contains_bounds(point, to_vec2(p.bounds_min), to_vec2(p.bounds_max))) return false;
        if (primitive_has_clip(p) && !contains_path_fill_segments(point, p.clip_start_segment, p.clip_segment_count, p.clip_fill_rule)) return false;
        const vec2 local = transform_to_local(point, p);
        switch (p.kind) {
            case KIND_BOUNDS: return contains_bounds(local, xy(p.data0), zw(p.data0));
            case KIND_RECT_FILL: return contains_rounded_rect(local, xy(p.data0), zw(p.data0), xy(p.data1));
            case KIND_RECT_STROKE: return contains_rect_stroke(local, p);
            case KIND_ELLIPSE_FILL: return contains_cached_ellipse(local, p);
            case KIND_ELLIPSE_STROKE: return contains_ellipse_stroke(local, p);
            case KIND_LINE_STROKE: return contains_line_stroke(local, p);
            case KIND_PATH_FILL: return contains_path_fill_segments(local,
                static_cast<std::uint32_t>(p.data1.x + 0.5F),
                static_cast<std::uint32_t>(p.data1.y + 0.5F),
                static_cast<std::uint32_t>(p.data1.z + 0.5F));
            case KIND_PATH_STROKE: return contains_path_stroke(local, p);
            default: return false;
        }
    }

    std::uint32_t classify_bounds_intersection_detail(const progpu_native_hit_test_primitive& p) const noexcept {
        const vec2 rmin = query_region_min();
        const vec2 rmax = query_region_max();
        if (!intersects_bounds(rmin, rmax, to_vec2(p.bounds_min), to_vec2(p.bounds_max))) return INTERSECTION_DETAIL_EMPTY;
        if (primitive_has_clip(p) &&
            classify_path_fill_rect_intersection_detail_range(rmin, rmax, p.clip_start_segment, p.clip_segment_count, p.clip_fill_rule) == INTERSECTION_DETAIL_EMPTY) {
            return INTERSECTION_DETAIL_EMPTY;
        }
        if (contains_rect_bounds(rmin, rmax, to_vec2(p.bounds_min), to_vec2(p.bounds_max))) return INTERSECTION_DETAIL_FULLY_INSIDE;
        if (primitive_uses_precise_bounds_region_test(p)) {
            const vec2 lmin = transform_bounds_to_local_min(rmin, rmax, p);
            const vec2 lmax = transform_bounds_to_local_max(rmin, rmax, p);
            if (p.kind == KIND_RECT_FILL) {
                if (!rect_intersects_rounded_rect(lmin, lmax, xy(p.data0), zw(p.data0), xy(p.data1))) return INTERSECTION_DETAIL_EMPTY;
                if (rounded_rect_contains_rect(lmin, lmax, xy(p.data0), zw(p.data0), xy(p.data1))) return INTERSECTION_DETAIL_FULLY_CONTAINS;
            } else if (p.kind == KIND_RECT_STROKE) {
                if (!rect_intersects_rect_stroke(lmin, lmax, p)) return INTERSECTION_DETAIL_EMPTY;
            } else if (p.kind == KIND_ELLIPSE_FILL) {
                if (!rect_intersects_cached_ellipse(lmin, lmax, p)) return INTERSECTION_DETAIL_EMPTY;
                if (cached_ellipse_contains_rect(lmin, lmax, p)) return INTERSECTION_DETAIL_FULLY_CONTAINS;
            } else if (p.kind == KIND_ELLIPSE_STROKE) {
                if (!rect_intersects_ellipse_stroke(lmin, lmax, p)) return INTERSECTION_DETAIL_EMPTY;
            } else if (p.kind == KIND_LINE_STROKE) {
                if (!line_stroke_intersects_rect(lmin, lmax, p)) return INTERSECTION_DETAIL_EMPTY;
            } else if (p.kind == KIND_PATH_FILL) {
                return classify_path_fill_rect_intersection_detail_range(lmin, lmax,
                    static_cast<std::uint32_t>(p.data1.x + 0.5F),
                    static_cast<std::uint32_t>(p.data1.y + 0.5F),
                    static_cast<std::uint32_t>(p.data1.z + 0.5F));
            } else if (p.kind == KIND_PATH_STROKE) {
                if (!path_stroke_intersects_rect(lmin, lmax, p)) return INTERSECTION_DETAIL_EMPTY;
            }
        }
        if (primitive_can_fully_contain_query_bounds(p) && contains_rect_bounds(to_vec2(p.bounds_min), to_vec2(p.bounds_max), rmin, rmax)) {
            return INTERSECTION_DETAIL_FULLY_CONTAINS;
        }
        return INTERSECTION_DETAIL_INTERSECTS;
    }

    std::uint32_t classify_ellipse_region_intersection_detail(const progpu_native_hit_test_primitive& p) const noexcept {
        const vec2 rmin = query_region_min();
        const vec2 rmax = query_region_max();
        if (!rect_intersects_ellipse(to_vec2(p.bounds_min), to_vec2(p.bounds_max), rmin, rmax)) return INTERSECTION_DETAIL_EMPTY;
        if (primitive_has_clip(p) &&
            classify_path_fill_ellipse_region_intersection_detail_range(
                (rmin + rmax) * 0.5F, ellipse_inverse_radii_from_bounds(rmin, rmax),
                p.clip_start_segment, p.clip_segment_count, p.clip_fill_rule) == INTERSECTION_DETAIL_EMPTY) {
            return INTERSECTION_DETAIL_EMPTY;
        }
        if (primitive_uses_precise_ellipse_region_test(p)) {
            const vec2 lmin = transform_bounds_to_local_min(rmin, rmax, p);
            const vec2 lmax = transform_bounds_to_local_max(rmin, rmax, p);
            const vec2 pmin = xy(p.data0);
            const vec2 pmax = zw(p.data0);
            const vec2 qc = (lmin + lmax) * 0.5F;
            const vec2 qinv = ellipse_inverse_radii_from_bounds(lmin, lmax);
            if (p.kind == KIND_ELLIPSE_FILL) {
                const vec2 pc = xy(p.data2);
                const vec2 pinv = zw(p.data2);
                if (!ellipses_may_intersect(qc, qinv, pc, pinv)) return INTERSECTION_DETAIL_EMPTY;
                if (ellipse_contains_ellipse_same_center(qc, qinv, pc, pinv)) return INTERSECTION_DETAIL_FULLY_INSIDE;
                if (ellipse_contains_ellipse_same_center(pc, pinv, qc, qinv)) return INTERSECTION_DETAIL_FULLY_CONTAINS;
            } else if (p.kind == KIND_ELLIPSE_STROKE) {
                if (!ellipse_stroke_intersects_ellipse_region(qc, qinv, p)) return INTERSECTION_DETAIL_EMPTY;
            } else if (p.kind == KIND_RECT_FILL) {
                if (!rounded_rect_intersects_ellipse_region(qc, qinv, pmin, pmax, xy(p.data1))) return INTERSECTION_DETAIL_EMPTY;
                if (std::fabs(p.data1.x) <= 0.00001F && std::fabs(p.data1.y) <= 0.00001F) {
                    if (contains_rect_bounds(pmin, pmax, lmin, lmax)) return INTERSECTION_DETAIL_FULLY_CONTAINS;
                    if (ellipse_contains_rect(pmin, pmax, lmin, lmax)) return INTERSECTION_DETAIL_FULLY_INSIDE;
                } else if (rounded_rect_contains_ellipse_region(qc, qinv, pmin, pmax, xy(p.data1))) {
                    return INTERSECTION_DETAIL_FULLY_CONTAINS;
                }
            } else if (p.kind == KIND_RECT_STROKE) {
                if (!rect_stroke_intersects_ellipse_region(qc, qinv, p)) return INTERSECTION_DETAIL_EMPTY;
            } else if (p.kind == KIND_LINE_STROKE) {
                if (!line_stroke_intersects_ellipse_region(qc, qinv, p)) return INTERSECTION_DETAIL_EMPTY;
            } else if (p.kind == KIND_PATH_FILL) {
                return classify_path_fill_ellipse_region_intersection_detail_range(qc, qinv,
                    static_cast<std::uint32_t>(p.data1.x + 0.5F),
                    static_cast<std::uint32_t>(p.data1.y + 0.5F),
                    static_cast<std::uint32_t>(p.data1.z + 0.5F));
            } else if (p.kind == KIND_PATH_STROKE) {
                if (!path_stroke_intersects_ellipse_region(qc, qinv, p)) return INTERSECTION_DETAIL_EMPTY;
            } else {
                if (!rect_intersects_ellipse(pmin, pmax, lmin, lmax)) return INTERSECTION_DETAIL_EMPTY;
                if (contains_rect_bounds(pmin, pmax, lmin, lmax)) return INTERSECTION_DETAIL_FULLY_CONTAINS;
                if (ellipse_contains_rect(pmin, pmax, lmin, lmax)) return INTERSECTION_DETAIL_FULLY_INSIDE;
            }
        }
        return INTERSECTION_DETAIL_INTERSECTS;
    }

    void write_hit_result(std::uint32_t slot, std::uint32_t primitive_index, const progpu_native_hit_test_primitive& p, std::uint32_t detail) noexcept {
        results[slot].hit = 1U;
        results[slot].id = p.id;
        results[slot].primitive_index = primitive_index;
        results[slot].z_index = p.z_index;
        results[slot].intersection_detail = detail;
    }

    void clear_hit_result(std::uint32_t slot) noexcept {
        results[slot].hit = 0U;
        results[slot].id = -1;
        results[slot].primitive_index = std::numeric_limits<std::uint32_t>::max();
        results[slot].z_index = -std::numeric_limits<float>::max();
        results[slot].intersection_detail = INTERSECTION_DETAIL_NOT_CALCULATED;
    }

    void record_hit(std::uint32_t primitive_index, const progpu_native_hit_test_primitive& p, std::uint32_t detail) noexcept {
        const std::uint32_t capacity = effective_result_capacity();
        if (capacity == 0U) {
            if (results[0].hit == 0U || p.z_index >= results[0].z_index) {
                write_hit_result(0U, primitive_index, p, detail);
            }
            return;
        }
        std::uint32_t stored_count = 0U;
        while (stored_count < capacity && results[stored_count + 1U].hit != 0U) {
            ++stored_count;
        }
        std::uint32_t existing_slot = 0U;
        for (std::uint32_t s = 1U; s <= stored_count; ++s) {
            if (results[s].hit != 0U && results[s].id == p.id) {
                existing_slot = s;
                break;
            }
        }
        if (existing_slot != 0U) {
            if (results[existing_slot].z_index >= p.z_index) return;
            for (std::uint32_t c = existing_slot; c < stored_count; ++c) {
                results[c] = results[c + 1U];
            }
            clear_hit_result(stored_count);
            --stored_count;
        }
        if (stored_count >= capacity && p.z_index <= results[capacity].z_index) return;
        std::uint32_t result_count = stored_count < capacity ? stored_count + 1U : stored_count;
        std::uint32_t slot = result_count;
        while (slot > 1U) {
            const auto previous = results[slot - 1U];
            if (previous.hit != 0U && previous.z_index > p.z_index) break;
            results[slot] = previous;
            --slot;
        }
        write_hit_result(slot, primitive_index, p, detail);
    }

    void execute() noexcept {
        const bool region_query = query_uses_bounds();
        const bool ellipse_region = query_uses_ellipse_region();
        if (query.node_count == 0U || query.primitive_count == 0U ||
            !finite2(to_vec2(query.point)) || !finite2(to_vec2(query.region_max))) {
            return;
        }
        std::array<std::uint32_t, 64U> stack{};
        std::uint32_t stack_count = 1U;
        stack[0] = query.root_node_index;
        std::uint32_t nodes_visited = results[0].nodes_visited;
        std::uint32_t candidate_count = results[0].candidate_count;
        std::uint32_t precise_tests = results[0].precise_tests;
        std::uint32_t hit_count = results[0].hit;

        while (stack_count > 0U) {
            --stack_count;
            const std::uint32_t node_index = stack[stack_count];
            if (node_index >= query.node_count) continue;
            const auto& node = nodes[node_index];
            ++nodes_visited;
            if (!query_intersects_bounds(to_vec2(node.bounds_min), to_vec2(node.bounds_max))) continue;

            for (std::uint32_t local = 0U; local < node.primitive_count; ++local) {
                const std::uint32_t lookup = node.first_primitive + local;
                if (lookup >= query.primitive_index_count) continue;
                const std::uint32_t primitive_index = primitive_indices[lookup];
                if (primitive_index >= query.primitive_count) continue;
                const auto& p = primitives[primitive_index];
                const bool candidate = region_query
                    ? (primitive_is_hit_test_visible(p) && query_intersects_bounds(to_vec2(p.bounds_min), to_vec2(p.bounds_max)))
                    : contains_bounds(to_vec2(query.point), to_vec2(p.bounds_min), to_vec2(p.bounds_max));
                if (!candidate) continue;
                ++candidate_count;
                precise_tests += region_query
                    ? (primitive_uses_precise_bounds_region_test(p) ? 1U : 0U)
                    : 1U;
                std::uint32_t detail = INTERSECTION_DETAIL_EMPTY;
                if (ellipse_region) {
                    detail = classify_ellipse_region_intersection_detail(p);
                } else if (region_query) {
                    detail = classify_bounds_intersection_detail(p);
                } else if (precise_hit(to_vec2(query.point), p)) {
                    detail = INTERSECTION_DETAIL_NOT_CALCULATED;
                }
                if (detail_admitted(detail, region_query)) {
                    ++hit_count;
                    record_hit(primitive_index, p, detail);
                }
            }
            for (std::uint32_t child = 0U; child < node.child_count; ++child) {
                if (stack_count < 64U) {
                    stack[stack_count++] = node.first_child + child;
                }
            }
        }
        results[0].nodes_visited = nodes_visited;
        results[0].candidate_count = candidate_count;
        results[0].precise_tests = precise_tests;
        if (query_result_capacity() != 0U) {
            results[0].hit = hit_count;
        }
    }
};

} // namespace progpu::native::cpu_hit_testing
