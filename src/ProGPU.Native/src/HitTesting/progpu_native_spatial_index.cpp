#include "progpu_native_spatial_index.h"

#if defined(__has_include)
#  if __has_include("GpuSpatialIndexWgsl.generated.hpp")
#    include "GpuSpatialIndexWgsl.generated.hpp"
#    define PROGPU_NATIVE_SPATIAL_HAS_EMBEDDED_WGSL 1
#  endif
#  if __has_include("progpu_native_engine.hpp") && __has_include(<webgpu.h>) && \
      defined(PROGPU_NATIVE_SPATIAL_HAS_EMBEDDED_WGSL) && !defined(PROGPU_NATIVE_BROWSER)
#    define PROGPU_NATIVE_SPATIAL_HAS_WEBGPU 1
#  endif
#endif

#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
#  if !defined(PROGPU_NATIVE_DAWN_ABI)
#    include <webgpu.h>
#    include <wgpu.h>
#  else
#    define WGPU_SKIP_DECLARATIONS
#    include <webgpu.h>
#    include "progpu_native_dawn.h"
#  endif
#  include "progpu_webgpu_compat.hpp"
#  include "progpu_native_engine.hpp"
#endif

#include <algorithm>
#include <array>
#include <bit>
#include <chrono>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <mutex>
#include <new>
#include <shared_mutex>
#include <thread>
#include <utility>
#include <vector>

static_assert(sizeof(progpu_native_spatial_entity) == 32U);
static_assert(sizeof(progpu_native_spatial_entity_span) == 16U);
static_assert(sizeof(progpu_native_spatial_segment) == 48U);
static_assert(sizeof(progpu_native_spatial_bvh_node) == 32U);
static_assert(sizeof(progpu_native_spatial_group_instance) == 64U);
static_assert(sizeof(progpu_native_spatial_hit_result) == 32U);

namespace {

constexpr std::uint32_t kDefaultMaxGridDimension = 256U;
constexpr std::uint32_t kDefaultMaxCellsPerEntity = 64U;
constexpr std::uint32_t kBezierSubdivisions = 24U;
constexpr std::uint32_t kQuadraticSubdivisions = 16U;
constexpr std::uint32_t kArcSubdivisions = 24U;

constexpr std::array<const char*, 9U> kWgslEntryPoints{{
    "cs_compute_morton",
    "cs_refit_bvh_leaves",
    "cs_refit_bvh_internal_level",
    "cs_build_tiled_grid_count",
    "cs_build_tiled_grid_scatter",
    "cs_query_point_batch",
    "cs_query_point_grid_batch",
    "cs_query_marquee",
    "cs_query_radius_snap"
}};

struct Vec2 {
    float x = 0.0F;
    float y = 0.0F;
};

struct ClosestPoint {
    Vec2 point{};
    float dist_sq = std::numeric_limits<float>::max();
    bool inside = false;
    bool inside_strict = false;
    float stroke_hw = 0.0F;
};

struct RefitLevelRange {
    std::uint32_t start = 0U;
    std::uint32_t count = 0U;
};

struct GroupRecord {
    progpu_native_spatial_group_tlas_desc desc{};
    progpu_native_spatial_group_instance instance{};
    progpu_native_affine_2d fwd_transform{1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    Vec2 local_min{};
    Vec2 local_max{};
    bool has_local_bounds = false;
    bool blas_built = false;
};

struct alignas(16) GpuSpatialIndexParams {
    float scene_bounds[4]{};
    std::uint32_t counts[4]{};
    std::uint32_t grid_info[4]{};
    std::uint32_t query_counts[4]{};
    float inv_camera_row0[4]{};
    float inv_camera_row1[4]{};
    std::uint32_t grid_bases[4]{};
    std::uint32_t refit_range[4]{};
};
static_assert(sizeof(GpuSpatialIndexParams) == 128U);

struct alignas(16) GpuSpatialPointQuery {
    float x = 0.0F;
    float y = 0.0F;
    float pick_tolerance = 0.0F;
    std::uint32_t filter_mask = 0U;
};
static_assert(sizeof(GpuSpatialPointQuery) == 16U);

struct alignas(16) GpuSpatialRadiusQuery {
    float x = 0.0F;
    float y = 0.0F;
    float radius = 0.0F;
    std::uint32_t filter_mask = 0U;
};
static_assert(sizeof(GpuSpatialRadiusQuery) == 16U);

struct alignas(16) GpuSpatialMarqueeQuery {
    float rect_bounds[4]{};
    std::uint32_t options[4]{};
    float inv_camera_row0[4]{};
    float inv_camera_row1[4]{};
};
static_assert(sizeof(GpuSpatialMarqueeQuery) == 64U);

struct alignas(16) GpuSpatialMarqueeHeader {
    std::uint32_t total_matches = 0U;
    std::uint32_t overflow_count = 0U;
    std::uint32_t capacity = 0U;
    std::uint32_t reserved = 0U;
};
static_assert(sizeof(GpuSpatialMarqueeHeader) == 16U);

inline bool is_finite_float(float v) noexcept {
    return std::isfinite(v);
}

inline bool is_finite_affine(const progpu_native_affine_2d& a) noexcept {
    return is_finite_float(a.m11) && is_finite_float(a.m12) &&
           is_finite_float(a.m21) && is_finite_float(a.m22) &&
           is_finite_float(a.m31) && is_finite_float(a.m32);
}

inline progpu_native_affine_2d identity_affine() noexcept {
    return {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
}

[[maybe_unused]] inline bool affines_equal(
    const progpu_native_affine_2d& a,
    const progpu_native_affine_2d& b) noexcept {
    return a.m11 == b.m11 && a.m12 == b.m12 &&
           a.m21 == b.m21 && a.m22 == b.m22 &&
           a.m31 == b.m31 && a.m32 == b.m32;
}

inline Vec2 transform_point(Vec2 p, const progpu_native_affine_2d& a) noexcept {
    return {
        p.x * a.m11 + p.y * a.m21 + a.m31,
        p.x * a.m12 + p.y * a.m22 + a.m32
    };
}

inline progpu_native_affine_2d compose_affine(
    const progpu_native_affine_2d& a,
    const progpu_native_affine_2d& b) noexcept {
    return {
        a.m11 * b.m11 + a.m12 * b.m21,
        a.m11 * b.m12 + a.m12 * b.m22,
        a.m21 * b.m11 + a.m22 * b.m21,
        a.m21 * b.m12 + a.m22 * b.m22,
        a.m31 * b.m11 + a.m32 * b.m21 + b.m31,
        a.m31 * b.m12 + a.m32 * b.m22 + b.m32
    };
}

inline bool invert_affine(
    const progpu_native_affine_2d& src,
    progpu_native_affine_2d& out) noexcept {
    if (!is_finite_affine(src)) {
        return false;
    }
    const double det = static_cast<double>(src.m11) * static_cast<double>(src.m22) -
                       static_cast<double>(src.m12) * static_cast<double>(src.m21);
    if (!std::isfinite(det) || std::abs(det) < 1e-12) {
        return false;
    }
    const double inv = 1.0 / det;
    out.m11 = static_cast<float>(static_cast<double>(src.m22) * inv);
    out.m12 = static_cast<float>(-static_cast<double>(src.m12) * inv);
    out.m21 = static_cast<float>(-static_cast<double>(src.m21) * inv);
    out.m22 = static_cast<float>(static_cast<double>(src.m11) * inv);
    out.m31 = static_cast<float>(
        (static_cast<double>(src.m21) * static_cast<double>(src.m32) -
         static_cast<double>(src.m31) * static_cast<double>(src.m22)) * inv);
    out.m32 = static_cast<float>(
        (static_cast<double>(src.m31) * static_cast<double>(src.m12) -
         static_cast<double>(src.m11) * static_cast<double>(src.m32)) * inv);
    return is_finite_affine(out);
}

// Exact largest singular value (spectral norm) of the 2x2 linear part.
inline float affine_max_scale(const progpu_native_affine_2d& a) noexcept {
    const float frob2 = a.m11 * a.m11 + a.m12 * a.m12 + a.m21 * a.m21 + a.m22 * a.m22;
    const float det = a.m11 * a.m22 - a.m12 * a.m21;
    const float disc = std::max(0.0F, frob2 * frob2 - 4.0F * det * det);
    return std::max(std::sqrt(std::max(0.0F, 0.5F * (frob2 + std::sqrt(disc)))), 1e-6F);
}

inline void transform_bounds(
    const progpu_native_affine_2d& a,
    Vec2 bmin,
    Vec2 bmax,
    Vec2& out_min,
    Vec2& out_max) noexcept {
    const Vec2 c0 = transform_point({bmin.x, bmin.y}, a);
    const Vec2 c1 = transform_point({bmax.x, bmin.y}, a);
    const Vec2 c2 = transform_point({bmax.x, bmax.y}, a);
    const Vec2 c3 = transform_point({bmin.x, bmax.y}, a);
    out_min.x = std::min(std::min(c0.x, c1.x), std::min(c2.x, c3.x));
    out_min.y = std::min(std::min(c0.y, c1.y), std::min(c2.y, c3.y));
    out_max.x = std::max(std::max(c0.x, c1.x), std::max(c2.x, c3.x));
    out_max.y = std::max(std::max(c0.y, c1.y), std::max(c2.y, c3.y));
}

inline progpu_native_affine_2d group_inv_affine(
    const progpu_native_spatial_group_instance& g) noexcept {
    return {g.inv_m11, g.inv_m12, g.inv_m21, g.inv_m22, g.inv_m31, g.inv_m32};
}

inline progpu_native_spatial_hit_result make_miss_result() noexcept {
    progpu_native_spatial_hit_result r{};
    r.hit = 0U;
    r.entity_id = 0U;
    r.owner_id = 0U;
    r.entity_index = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
    r.z_order = 0U;
    r.distance = std::numeric_limits<float>::max();
    r.hit_x = 0.0F;
    r.hit_y = 0.0F;
    return r;
}

inline std::uint32_t expand_bits_15(std::uint32_t v) noexcept {
    v &= 0x00007FFFU;
    v = (v | (v << 8U)) & 0x00FF00FFU;
    v = (v | (v << 4U)) & 0x0F0F0F0FU;
    v = (v | (v << 2U)) & 0x33333333U;
    v = (v | (v << 1U)) & 0x55555555U;
    return v;
}

inline std::uint32_t morton_encode_2d(float nx, float ny) noexcept {
    const float cx = std::clamp(nx, 0.0F, 1.0F);
    const float cy = std::clamp(ny, 0.0F, 1.0F);
    const auto ix = static_cast<std::uint32_t>(std::min(cx * 32767.0F, 32767.0F));
    const auto iy = static_cast<std::uint32_t>(std::min(cy * 32767.0F, 32767.0F));
    return expand_bits_15(ix) | (expand_bits_15(iy) << 1U);
}

inline bool entity_passes_filter(
    const progpu_native_spatial_entity& entity,
    std::uint32_t filter_mask) noexcept {
    constexpr std::uint32_t excluded =
        PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HIDDEN |
        PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_NON_PICKABLE;
    if ((entity.kind_flags & excluded) != 0U) {
        return false;
    }
    if (filter_mask != 0U && (entity.kind_flags & filter_mask) == 0U) {
        return false;
    }
    return true;
}

inline float cross2(Vec2 a, Vec2 b) noexcept {
    return a.x * b.y - a.y * b.x;
}

inline bool point_in_rect(Vec2 pt, Vec2 rmin, Vec2 rmax) noexcept {
    return pt.x >= rmin.x && pt.x <= rmax.x && pt.y >= rmin.y && pt.y <= rmax.y;
}

inline bool rect_intersects_rect(Vec2 a_min, Vec2 a_max, Vec2 b_min, Vec2 b_max) noexcept {
    return a_max.x >= b_min.x && a_min.x <= b_max.x &&
           a_max.y >= b_min.y && a_min.y <= b_max.y;
}

inline bool rect_contains_rect(Vec2 outer_min, Vec2 outer_max, Vec2 inner_min, Vec2 inner_max) noexcept {
    return inner_min.x >= outer_min.x && inner_max.x <= outer_max.x &&
           inner_min.y >= outer_min.y && inner_max.y <= outer_max.y;
}

inline bool point_in_triangle(Vec2 p, Vec2 a, Vec2 b, Vec2 c) noexcept {
    const float d0 = cross2({b.x - a.x, b.y - a.y}, {p.x - a.x, p.y - a.y});
    const float d1 = cross2({c.x - b.x, c.y - b.y}, {p.x - b.x, p.y - b.y});
    const float d2 = cross2({a.x - c.x, a.y - c.y}, {p.x - c.x, p.y - c.y});
    const bool has_neg = (d0 < 0.0F) || (d1 < 0.0F) || (d2 < 0.0F);
    const bool has_pos = (d0 > 0.0F) || (d1 > 0.0F) || (d2 > 0.0F);
    return !(has_neg && has_pos);
}

inline bool point_in_quad(Vec2 p, Vec2 q0, Vec2 q1, Vec2 q2, Vec2 q3) noexcept {
    return point_in_triangle(p, q0, q1, q2) || point_in_triangle(p, q0, q2, q3);
}

inline float point_to_aabb_dist_sq(Vec2 pt, Vec2 bmin, Vec2 bmax) noexcept {
    const float cx = std::clamp(pt.x, bmin.x, bmax.x);
    const float cy = std::clamp(pt.y, bmin.y, bmax.y);
    const float dx = pt.x - cx;
    const float dy = pt.y - cy;
    return dx * dx + dy * dy;
}

inline bool point_in_ellipse(Vec2 pt, Vec2 emin, Vec2 emax) noexcept {
    const float rx = 0.5F * (emax.x - emin.x);
    const float ry = 0.5F * (emax.y - emin.y);
    if (rx <= 1e-8F || ry <= 1e-8F) {
        return point_in_rect(pt, emin, emax);
    }
    const float cx = 0.5F * (emin.x + emax.x);
    const float cy = 0.5F * (emin.y + emax.y);
    const float nx = (pt.x - cx) / rx;
    const float ny = (pt.y - cy) / ry;
    return nx * nx + ny * ny <= 1.0F;
}

inline bool rect_intersects_ellipse(Vec2 rmin, Vec2 rmax, Vec2 emin, Vec2 emax) noexcept {
    const float rx = 0.5F * (emax.x - emin.x);
    const float ry = 0.5F * (emax.y - emin.y);
    if (rx <= 1e-8F || ry <= 1e-8F) {
        return rect_intersects_rect(rmin, rmax, emin, emax);
    }
    const float cx = 0.5F * (emin.x + emax.x);
    const float cy = 0.5F * (emin.y + emax.y);
    const float qx = std::clamp(cx, rmin.x, rmax.x);
    const float qy = std::clamp(cy, rmin.y, rmax.y);
    const float nx = (qx - cx) / rx;
    const float ny = (qy - cy) / ry;
    return nx * nx + ny * ny <= 1.0F;
}

inline ClosestPoint closest_point_on_line(Vec2 pt, Vec2 p0, Vec2 p1) noexcept {
    const float abx = p1.x - p0.x;
    const float aby = p1.y - p0.y;
    const float len_sq = abx * abx + aby * aby;
    float t = 0.0F;
    if (len_sq > 1e-12F) {
        t = std::clamp(((pt.x - p0.x) * abx + (pt.y - p0.y) * aby) / len_sq, 0.0F, 1.0F);
    }
    const Vec2 proj{p0.x + abx * t, p0.y + aby * t};
    const float dx = pt.x - proj.x;
    const float dy = pt.y - proj.y;
    return {proj, dx * dx + dy * dy, false, false, 0.0F};
}

// Iterative safeguarded Newton-bisection (Eberly) closest point on an axis-aligned ellipse.
inline ClosestPoint closest_point_on_ellipse(Vec2 pt, Vec2 bmin, Vec2 bmax) noexcept {
    const Vec2 center{0.5F * (bmin.x + bmax.x), 0.5F * (bmin.y + bmax.y)};
    const float rx = std::max(0.5F * (bmax.x - bmin.x), 0.0F);
    const float ry = std::max(0.5F * (bmax.y - bmin.y), 0.0F);
    if (rx <= 1e-6F || ry <= 1e-6F) {
        const Vec2 clamped{std::clamp(pt.x, bmin.x, bmax.x), std::clamp(pt.y, bmin.y, bmax.y)};
        const float dx = pt.x - clamped.x;
        const float dy = pt.y - clamped.y;
        const float d2 = dx * dx + dy * dy;
        return {clamped, d2, d2 == 0.0F, d2 == 0.0F, 0.0F};
    }
    const float delx = pt.x - center.x;
    const float dely = pt.y - center.y;
    const float nx = delx / rx;
    const float ny = dely / ry;
    if (nx * nx + ny * ny <= 1.0F) {
        return {pt, 0.0F, true, true, 0.0F};
    }

    const float sx = delx >= 0.0F ? 1.0F : -1.0F;
    const float sy = dely >= 0.0F ? 1.0F : -1.0F;
    const bool swapped = ry > rx;
    const float e0 = swapped ? ry : rx;
    const float e1 = swapped ? rx : ry;
    const float y0 = swapped ? std::abs(dely) : std::abs(delx);
    const float y1 = swapped ? std::abs(delx) : std::abs(dely);

    float x0 = e0;
    float x1 = 0.0F;
    const float ratio = e1 / e0;
    if (ratio < 1e-5F) {
        x0 = std::min(y0, e0);
        x1 = 0.0F;
    } else if (y1 > 0.0F) {
        if (y0 > 0.0F) {
            const float z0 = y0 / e0;
            const float z1 = y1 / e1;
            const float r = ratio * ratio;
            float lo = std::max(0.0F, std::max(z0 - 1.0F, r * (z1 - 1.0F)));
            float hi = std::max(lo, std::sqrt(z0 * z0 + z1 * z1) - 1.0F);
            float s = 0.5F * (lo + hi);
            for (std::uint32_t iter = 0U; iter < 12U; ++iter) {
                const float a = z0 / (s + 1.0F);
                const float b = (r * z1) / (s + r);
                const float g = a * a + b * b - 1.0F;
                if (std::abs(g) <= 1e-6F) {
                    break;
                }
                if (g > 0.0F) {
                    lo = s;
                } else {
                    hi = s;
                }
                const float dg = -2.0F * ((a * a) / (s + 1.0F) + (b * b) / (s + r));
                const float s_newton = s - g / std::min(dg, -1e-12F);
                if (s_newton > lo && s_newton < hi) {
                    s = s_newton;
                } else {
                    s = 0.5F * (lo + hi);
                }
            }
            x0 = (e0 * z0) / (s + 1.0F);
            x1 = (e1 * r * z1) / (s + r);
        } else {
            x0 = 0.0F;
            x1 = e1;
        }
    }

    const Vec2 boundary{
        center.x + (swapped ? x1 : x0) * sx,
        center.y + (swapped ? x0 : x1) * sy
    };
    const float dx = pt.x - boundary.x;
    const float dy = pt.y - boundary.y;
    return {boundary, dx * dx + dy * dy, false, false, 0.0F};
}

inline Vec2 eval_quadratic(Vec2 p0, Vec2 p1, Vec2 p2, float t) noexcept {
    const float u = 1.0F - t;
    return {
        u * u * p0.x + 2.0F * u * t * p1.x + t * t * p2.x,
        u * u * p0.y + 2.0F * u * t * p1.y + t * t * p2.y
    };
}

inline Vec2 eval_cubic(Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3, float t) noexcept {
    const float u = 1.0F - t;
    const float uu = u * u;
    const float tt = t * t;
    return {
        uu * u * p0.x + 3.0F * uu * t * p1.x + 3.0F * u * tt * p2.x + tt * t * p3.x,
        uu * u * p0.y + 3.0F * uu * t * p1.y + 3.0F * u * tt * p2.y + tt * t * p3.y
    };
}

inline Vec2 eval_cubic_deriv(Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3, float t) noexcept {
    const float u = 1.0F - t;
    return {
        3.0F * u * u * (p1.x - p0.x) + 6.0F * u * t * (p2.x - p1.x) + 3.0F * t * t * (p3.x - p2.x),
        3.0F * u * u * (p1.y - p0.y) + 6.0F * u * t * (p2.y - p1.y) + 3.0F * t * t * (p3.y - p2.y)
    };
}

inline Vec2 eval_arc(const progpu_native_spatial_segment& seg, float t) noexcept {
    const float angle = seg.p2_x + seg.p2_y * t;
    const float lx = std::cos(angle) * seg.p1_x;
    const float ly = std::sin(angle) * seg.p1_y;
    const float cr = std::cos(seg.p3_x);
    const float sr = std::sin(seg.p3_x);
    return {
        seg.p0_x + lx * cr - ly * sr,
        seg.p0_y + lx * sr + ly * cr
    };
}

ClosestPoint closest_point_on_cubic(Vec2 pt, Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3) noexcept {
    const float inv_steps = 1.0F / static_cast<float>(kBezierSubdivisions);
    Vec2 best_pt = p0;
    float best_d2 = (pt.x - p0.x) * (pt.x - p0.x) + (pt.y - p0.y) * (pt.y - p0.y);
    float best_t = 0.0F;
    Vec2 prev = p0;

    for (std::uint32_t i = 1U; i <= kBezierSubdivisions; ++i) {
        const float t1 = static_cast<float>(i) * inv_steps;
        const Vec2 curr = eval_cubic(p0, p1, p2, p3, t1);
        const ClosestPoint info = closest_point_on_line(pt, prev, curr);
        if (info.dist_sq < best_d2) {
            best_d2 = info.dist_sq;
            best_pt = info.point;
            const float cx = curr.x - prev.x;
            const float cy = curr.y - prev.y;
            const float cl2 = cx * cx + cy * cy;
            const float frac = (cl2 > 1e-12F)
                ? std::clamp(((info.point.x - prev.x) * cx + (info.point.y - prev.y) * cy) / cl2, 0.0F, 1.0F)
                : 0.0F;
            best_t = static_cast<float>(i - 1U) * inv_steps + frac * inv_steps;
        }
        prev = curr;
    }

    float t = best_t;
    for (std::uint32_t iter = 0U; iter < 4U; ++iter) {
        const Vec2 c = eval_cubic(p0, p1, p2, p3, t);
        const Vec2 dc = eval_cubic_deriv(p0, p1, p2, p3, t);
        const float denom = dc.x * dc.x + dc.y * dc.y;
        if (denom <= 1e-12F) {
            break;
        }
        const float dot = (c.x - pt.x) * dc.x + (c.y - pt.y) * dc.y;
        const float next_t = std::clamp(t - dot / denom, 0.0F, 1.0F);
        const Vec2 next_c = eval_cubic(p0, p1, p2, p3, next_t);
        const float next_d2 = (next_c.x - pt.x) * (next_c.x - pt.x) + (next_c.y - pt.y) * (next_c.y - pt.y);
        if (next_d2 < best_d2) {
            best_d2 = next_d2;
            best_pt = next_c;
            t = next_t;
        } else {
            break;
        }
    }
    return {best_pt, best_d2, false, false, 0.0F};
}

ClosestPoint closest_point_on_segment(Vec2 pt, const progpu_native_spatial_segment& seg) noexcept {
    const Vec2 p0{seg.p0_x, seg.p0_y};
    const Vec2 p1{seg.p1_x, seg.p1_y};
    if (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_LINE) {
        return closest_point_on_line(pt, p0, p1);
    }
    if (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_QUADRATIC_BEZIER) {
        const Vec2 p2{seg.p2_x, seg.p2_y};
        Vec2 prev = p0;
        ClosestPoint best{p0, (pt.x - p0.x) * (pt.x - p0.x) + (pt.y - p0.y) * (pt.y - p0.y), false, false, 0.0F};
        for (std::uint32_t i = 1U; i <= kQuadraticSubdivisions; ++i) {
            const Vec2 curr = eval_quadratic(p0, p1, p2, static_cast<float>(i) / static_cast<float>(kQuadraticSubdivisions));
            const ClosestPoint info = closest_point_on_line(pt, prev, curr);
            if (info.dist_sq < best.dist_sq) {
                best = info;
            }
            prev = curr;
        }
        return best;
    }
    if (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_CUBIC_BEZIER) {
        return closest_point_on_cubic(pt, p0, p1, {seg.p2_x, seg.p2_y}, {seg.p3_x, seg.p3_y});
    }
    Vec2 prev = eval_arc(seg, 0.0F);
    ClosestPoint best{prev, (pt.x - prev.x) * (pt.x - prev.x) + (pt.y - prev.y) * (pt.y - prev.y), false, false, 0.0F};
    for (std::uint32_t i = 1U; i <= kArcSubdivisions; ++i) {
        const Vec2 curr = eval_arc(seg, static_cast<float>(i) / static_cast<float>(kArcSubdivisions));
        const ClosestPoint info = closest_point_on_line(pt, prev, curr);
        if (info.dist_sq < best.dist_sq) {
            best = info;
        }
        prev = curr;
    }
    return best;
}

bool segment_intersects_rect(Vec2 p0, Vec2 p1, Vec2 rmin, Vec2 rmax) noexcept {
    float t0 = 0.0F;
    float t1 = 1.0F;
    const float dx = p1.x - p0.x;
    const float dy = p1.y - p0.y;
    if (std::abs(dx) < 1e-12F) {
        if (p0.x < rmin.x || p0.x > rmax.x) {
            return false;
        }
    } else {
        const float inv = 1.0F / dx;
        const float a = (rmin.x - p0.x) * inv;
        const float b = (rmax.x - p0.x) * inv;
        t0 = std::max(t0, std::min(a, b));
        t1 = std::min(t1, std::max(a, b));
    }
    if (std::abs(dy) < 1e-12F) {
        if (p0.y < rmin.y || p0.y > rmax.y) {
            return false;
        }
    } else {
        const float inv = 1.0F / dy;
        const float a = (rmin.y - p0.y) * inv;
        const float b = (rmax.y - p0.y) * inv;
        t0 = std::max(t0, std::min(a, b));
        t1 = std::min(t1, std::max(a, b));
    }
    return t0 <= t1;
}

float segment_dist_sq_to_rect(Vec2 p0, Vec2 p1, Vec2 rmin, Vec2 rmax) noexcept {
    if (segment_intersects_rect(p0, p1, rmin, rmax)) {
        return 0.0F;
    }
    float best = point_to_aabb_dist_sq(p0, rmin, rmax);
    best = std::min(best, point_to_aabb_dist_sq(p1, rmin, rmax));
    best = std::min(best, closest_point_on_line({rmin.x, rmin.y}, p0, p1).dist_sq);
    best = std::min(best, closest_point_on_line({rmax.x, rmin.y}, p0, p1).dist_sq);
    best = std::min(best, closest_point_on_line({rmax.x, rmax.y}, p0, p1).dist_sq);
    best = std::min(best, closest_point_on_line({rmin.x, rmax.y}, p0, p1).dist_sq);
    return best;
}

float segment_dist_sq_to_quad(
    Vec2 p0,
    Vec2 p1,
    Vec2 q0,
    Vec2 q1,
    Vec2 q2,
    Vec2 q3,
    const progpu_native_affine_2d& fwd_cam,
    Vec2 qmin,
    Vec2 qmax) noexcept {
    if (segment_intersects_rect(transform_point(p0, fwd_cam), transform_point(p1, fwd_cam), qmin, qmax)) {
        return 0.0F;
    }
    float best = closest_point_on_line(p0, q0, q1).dist_sq;
    best = std::min(best, closest_point_on_line(p0, q1, q2).dist_sq);
    best = std::min(best, closest_point_on_line(p0, q2, q3).dist_sq);
    best = std::min(best, closest_point_on_line(p0, q3, q0).dist_sq);
    best = std::min(best, closest_point_on_line(p1, q0, q1).dist_sq);
    best = std::min(best, closest_point_on_line(p1, q1, q2).dist_sq);
    best = std::min(best, closest_point_on_line(p1, q2, q3).dist_sq);
    best = std::min(best, closest_point_on_line(p1, q3, q0).dist_sq);
    best = std::min(best, closest_point_on_line(q0, p0, p1).dist_sq);
    best = std::min(best, closest_point_on_line(q1, p0, p1).dist_sq);
    best = std::min(best, closest_point_on_line(q2, p0, p1).dist_sq);
    best = std::min(best, closest_point_on_line(q3, p0, p1).dist_sq);
    return best;
}

bool quad_intersects_rect(Vec2 q0, Vec2 q1, Vec2 q2, Vec2 q3, Vec2 rmin, Vec2 rmax) noexcept {
    if (point_in_rect(q0, rmin, rmax) || point_in_rect(q1, rmin, rmax) ||
        point_in_rect(q2, rmin, rmax) || point_in_rect(q3, rmin, rmax)) {
        return true;
    }
    if (point_in_quad({rmin.x, rmin.y}, q0, q1, q2, q3) ||
        point_in_quad({rmax.x, rmin.y}, q0, q1, q2, q3) ||
        point_in_quad({rmax.x, rmax.y}, q0, q1, q2, q3) ||
        point_in_quad({rmin.x, rmax.y}, q0, q1, q2, q3)) {
        return true;
    }
    return segment_intersects_rect(q0, q1, rmin, rmax) ||
           segment_intersects_rect(q1, q2, rmin, rmax) ||
           segment_intersects_rect(q2, q3, rmin, rmax) ||
           segment_intersects_rect(q3, q0, rmin, rmax);
}

bool quad_intersects_ellipse(Vec2 q0, Vec2 q1, Vec2 q2, Vec2 q3, Vec2 emin, Vec2 emax) noexcept {
    const float rx = 0.5F * (emax.x - emin.x);
    const float ry = 0.5F * (emax.y - emin.y);
    if (rx <= 1e-8F || ry <= 1e-8F) {
        return quad_intersects_rect(q0, q1, q2, q3, emin, emax);
    }
    const Vec2 center{0.5F * (emin.x + emax.x), 0.5F * (emin.y + emax.y)};
    const Vec2 u0{(q0.x - center.x) / rx, (q0.y - center.y) / ry};
    const Vec2 u1{(q1.x - center.x) / rx, (q1.y - center.y) / ry};
    const Vec2 u2{(q2.x - center.x) / rx, (q2.y - center.y) / ry};
    const Vec2 u3{(q3.x - center.x) / rx, (q3.y - center.y) / ry};
    const Vec2 origin{0.0F, 0.0F};
    if (point_in_quad(origin, u0, u1, u2, u3)) {
        return true;
    }
    return closest_point_on_line(origin, u0, u1).dist_sq <= 1.0F ||
           closest_point_on_line(origin, u1, u2).dist_sq <= 1.0F ||
           closest_point_on_line(origin, u2, u3).dist_sq <= 1.0F ||
           closest_point_on_line(origin, u3, u0).dist_sq <= 1.0F;
}

bool segment_intersects_ellipse(Vec2 p0, Vec2 p1, Vec2 emin, Vec2 emax, float pad) noexcept {
    const float rx = 0.5F * (emax.x - emin.x) + pad;
    const float ry = 0.5F * (emax.y - emin.y) + pad;
    if (rx <= 1e-8F || ry <= 1e-8F) {
        return false;
    }
    const float cx = 0.5F * (emin.x + emax.x);
    const float cy = 0.5F * (emin.y + emax.y);
    const Vec2 np0{(p0.x - cx) / rx, (p0.y - cy) / ry};
    const Vec2 np1{(p1.x - cx) / rx, (p1.y - cy) / ry};
    return closest_point_on_line({0.0F, 0.0F}, np0, np1).dist_sq <= 1.0F;
}

void cubic_exact_bounds(Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3, Vec2& bmin, Vec2& bmax) noexcept {
    bmin = {std::min(p0.x, p3.x), std::min(p0.y, p3.y)};
    bmax = {std::max(p0.x, p3.x), std::max(p0.y, p3.y)};

    const auto check_axis = [&](float c0, float c1, float c2, float c3) {
        const float a = -c0 + 3.0F * c1 - 3.0F * c2 + c3;
        const float b = 2.0F * (c0 - 2.0F * c1 + c2);
        const float c = c1 - c0;
        std::array<float, 2U> roots{};
        std::size_t count = 0U;
        if (std::abs(a) < 1e-9F) {
            if (std::abs(b) > 1e-9F) {
                roots[count++] = -c / b;
            }
        } else {
            const float disc = b * b - 4.0F * a * c;
            if (disc >= 0.0F) {
                const float s = std::sqrt(disc);
                const float inv = 0.5F / a;
                roots[count++] = (-b - s) * inv;
                roots[count++] = (-b + s) * inv;
            }
        }
        for (std::size_t i = 0U; i < count; ++i) {
            const float t = roots[i];
            if (t > 0.0F && t < 1.0F) {
                const Vec2 pt = eval_cubic(p0, p1, p2, p3, t);
                bmin.x = std::min(bmin.x, pt.x);
                bmin.y = std::min(bmin.y, pt.y);
                bmax.x = std::max(bmax.x, pt.x);
                bmax.y = std::max(bmax.y, pt.y);
            }
        }
    };
    check_axis(p0.x, p1.x, p2.x, p3.x);
    check_axis(p0.y, p1.y, p2.y, p3.y);
}

void quadratic_exact_bounds(Vec2 p0, Vec2 p1, Vec2 p2, Vec2& bmin, Vec2& bmax) noexcept {
    bmin = {std::min(p0.x, p2.x), std::min(p0.y, p2.y)};
    bmax = {std::max(p0.x, p2.x), std::max(p0.y, p2.y)};
    const float dx = p0.x - 2.0F * p1.x + p2.x;
    if (std::abs(dx) > 1e-9F) {
        const float tx = (p0.x - p1.x) / dx;
        if (tx > 0.0F && tx < 1.0F) {
            const Vec2 pt = eval_quadratic(p0, p1, p2, tx);
            bmin.x = std::min(bmin.x, pt.x);
            bmin.y = std::min(bmin.y, pt.y);
            bmax.x = std::max(bmax.x, pt.x);
            bmax.y = std::max(bmax.y, pt.y);
        }
    }
    const float dy = p0.y - 2.0F * p1.y + p2.y;
    if (std::abs(dy) > 1e-9F) {
        const float ty = (p0.y - p1.y) / dy;
        if (ty > 0.0F && ty < 1.0F) {
            const Vec2 pt = eval_quadratic(p0, p1, p2, ty);
            bmin.x = std::min(bmin.x, pt.x);
            bmin.y = std::min(bmin.y, pt.y);
            bmax.x = std::max(bmax.x, pt.x);
            bmax.y = std::max(bmax.y, pt.y);
        }
    }
}

struct MarqueeContext {
    Vec2 qmin{};
    Vec2 qmax{};
    Vec2 rmin{};
    Vec2 rmax{};
    Vec2 q0{};
    Vec2 q1{};
    Vec2 q2{};
    Vec2 q3{};
    progpu_native_affine_2d fwd_cam{1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    float fwd_cam_max_scale = 1.0F;
    bool rotated_cam = false;
    std::uint32_t mode = PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW;
    std::uint32_t shape = PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_RECT;
};

inline bool point_inside_marquee_window(Vec2 pt_world, const MarqueeContext& ctx) noexcept {
    const Vec2 pt = ctx.rotated_cam ? transform_point(pt_world, ctx.fwd_cam) : pt_world;
    const Vec2 bmin = ctx.rotated_cam ? ctx.qmin : ctx.rmin;
    const Vec2 bmax = ctx.rotated_cam ? ctx.qmax : ctx.rmax;
    return ctx.shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE
        ? point_in_ellipse(pt, bmin, bmax)
        : point_in_rect(pt, bmin, bmax);
}

inline bool segment_matches_marquee_chord(
    Vec2 p0_w,
    Vec2 p1_w,
    float hw_world,
    const MarqueeContext& ctx) noexcept {
    if (ctx.rotated_cam) {
        if (ctx.shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE) {
            const Vec2 p0_q = transform_point(p0_w, ctx.fwd_cam);
            const Vec2 p1_q = transform_point(p1_w, ctx.fwd_cam);
            return segment_intersects_ellipse(p0_q, p1_q, ctx.qmin, ctx.qmax, hw_world * ctx.fwd_cam_max_scale);
        }
        return segment_dist_sq_to_quad(p0_w, p1_w, ctx.q0, ctx.q1, ctx.q2, ctx.q3, ctx.fwd_cam, ctx.qmin, ctx.qmax) <= hw_world * hw_world;
    }
    if (ctx.shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE) {
        return segment_intersects_ellipse(p0_w, p1_w, ctx.rmin, ctx.rmax, hw_world);
    }
    return segment_dist_sq_to_rect(p0_w, p1_w, ctx.rmin, ctx.rmax) <= hw_world * hw_world;
}

bool segment_matches_marquee(
    const progpu_native_spatial_segment& seg,
    float hw_world,
    bool has_to_world,
    const progpu_native_affine_2d& to_world,
    const MarqueeContext& ctx) noexcept {
    const auto xform = [&](Vec2 p) noexcept -> Vec2 {
        return has_to_world ? transform_point(p, to_world) : p;
    };

    const Vec2 p0_l{seg.p0_x, seg.p0_y};
    const Vec2 p1_l{seg.p1_x, seg.p1_y};
    if (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_LINE) {
        const Vec2 p0 = xform(p0_l);
        const Vec2 p1 = xform(p1_l);
        if (ctx.mode == PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW) {
            return point_inside_marquee_window(p0, ctx) && point_inside_marquee_window(p1, ctx);
        }
        return segment_matches_marquee_chord(p0, p1, hw_world, ctx);
    }

    if (ctx.mode == PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW &&
        ctx.shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_RECT &&
        (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_CUBIC_BEZIER ||
         seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_QUADRATIC_BEZIER)) {
        progpu_native_affine_2d xf = has_to_world ? to_world : identity_affine();
        if (ctx.rotated_cam) {
            xf = compose_affine(xf, ctx.fwd_cam);
        }
        const Vec2 bmin = ctx.rotated_cam ? ctx.qmin : ctx.rmin;
        const Vec2 bmax = ctx.rotated_cam ? ctx.qmax : ctx.rmax;
        Vec2 cmin{};
        Vec2 cmax{};
        if (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_CUBIC_BEZIER) {
            cubic_exact_bounds(
                transform_point(p0_l, xf),
                transform_point(p1_l, xf),
                transform_point({seg.p2_x, seg.p2_y}, xf),
                transform_point({seg.p3_x, seg.p3_y}, xf),
                cmin,
                cmax);
        } else {
            quadratic_exact_bounds(
                transform_point(p0_l, xf),
                transform_point(p1_l, xf),
                transform_point({seg.p2_x, seg.p2_y}, xf),
                cmin,
                cmax);
        }
        return rect_contains_rect(bmin, bmax, cmin, cmax);
    }

    const Vec2 p2_l{seg.p2_x, seg.p2_y};
    const Vec2 p3_l{seg.p3_x, seg.p3_y};
    const auto eval_at = [&](float t) noexcept -> Vec2 {
        if (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_QUADRATIC_BEZIER) {
            return xform(eval_quadratic(p0_l, p1_l, p2_l, t));
        }
        if (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_CUBIC_BEZIER) {
            return xform(eval_cubic(p0_l, p1_l, p2_l, p3_l, t));
        }
        return xform(eval_arc(seg, t));
    };

    const std::uint32_t steps =
        (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_CUBIC_BEZIER) ? kBezierSubdivisions : kArcSubdivisions;
    Vec2 prev = eval_at(0.0F);
    if (ctx.mode == PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW) {
        if (!point_inside_marquee_window(prev, ctx)) {
            return false;
        }
        for (std::uint32_t i = 1U; i <= steps; ++i) {
            const Vec2 curr = eval_at(static_cast<float>(i) / static_cast<float>(steps));
            if (!point_inside_marquee_window(curr, ctx)) {
                return false;
            }
        }
        return true;
    }

    for (std::uint32_t i = 1U; i <= steps; ++i) {
        const Vec2 curr = eval_at(static_cast<float>(i) / static_cast<float>(steps));
        if (segment_matches_marquee_chord(prev, curr, hw_world, ctx)) {
            return true;
        }
        prev = curr;
    }
    return false;
}

inline bool world_tolerance_accepts(
    Vec2 world_pt,
    float world_tol,
    bool has_group,
    const progpu_native_affine_2d& to_world,
    const ClosestPoint& info) noexcept {
    if (!info.inside) {
        return false;
    }
    if (!has_group || info.inside_strict) {
        return true;
    }
    const Vec2 wh = transform_point(info.point, to_world);
    const float dx = world_pt.x - wh.x;
    const float dy = world_pt.y - wh.y;
    const float world_dist = std::sqrt(dx * dx + dy * dy);
    const float local_dist = std::sqrt(info.dist_sq);
    const float boundary_scale = info.stroke_hw > 0.0F
        ? std::max(0.0F, 1.0F - info.stroke_hw / std::max(local_dist, 1e-12F))
        : 1.0F;
    return (world_dist * boundary_scale) <= world_tol;
}

// Strict total order: z_order DESC, distance ASC, entity_id DESC, entity_index DESC.
inline bool is_better_point_hit(
    const progpu_native_spatial_hit_result& cand,
    const progpu_native_spatial_hit_result& best) noexcept {
    if (best.hit == 0U) {
        return true;
    }
    if (cand.z_order != best.z_order) {
        return cand.z_order > best.z_order;
    }
    if (cand.distance != best.distance) {
        return cand.distance < best.distance;
    }
    if (cand.entity_id != best.entity_id) {
        return cand.entity_id > best.entity_id;
    }
    return cand.entity_index > best.entity_index;
}

inline bool compare_hits_descending(
    const progpu_native_spatial_hit_result& a,
    const progpu_native_spatial_hit_result& b) noexcept {
    if (a.z_order != b.z_order) {
        return a.z_order > b.z_order;
    }
    if (a.distance != b.distance) {
        return a.distance < b.distance;
    }
    if (a.entity_id != b.entity_id) {
        return a.entity_id > b.entity_id;
    }
    return a.entity_index > b.entity_index;
}

// Strict total order for radius snap: distance ASC, z_order DESC, entity_id DESC, entity_index DESC.
inline bool is_better_radius_hit(
    float cand_dist,
    std::uint32_t cand_z,
    std::uint32_t cand_id,
    std::uint32_t cand_idx,
    const progpu_native_spatial_hit_result& best) noexcept {
    if (best.hit == 0U) {
        return true;
    }
    if (cand_dist != best.distance) {
        return cand_dist < best.distance;
    }
    if (cand_z != best.z_order) {
        return cand_z > best.z_order;
    }
    if (cand_id != best.entity_id) {
        return cand_id > best.entity_id;
    }
    return cand_idx > best.entity_index;
}

inline bool validate_point_query_desc(const progpu_native_spatial_point_query_desc& q) noexcept {
    if (q.struct_size != sizeof(progpu_native_spatial_point_query_desc)) {
        return false;
    }
    if (!is_finite_float(q.x) || !is_finite_float(q.y) ||
        !is_finite_float(q.pick_tolerance) || q.pick_tolerance < 0.0F) {
        return false;
    }
    if (q.use_inv_camera != 0U && !is_finite_affine(q.inv_camera)) {
        return false;
    }
    return true;
}

#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)

#if defined(PROGPU_NATIVE_DAWN_ABI)
void spatial_buffer_map_complete(
    WGPUMapAsyncStatus status,
    WGPUStringView,
    void* userdata,
    void*) noexcept {
    auto* state = static_cast<progpu::native::webgpu::buffer_map_read_state*>(userdata);
    if (state != nullptr) {
        state->completion.store(
            status == WGPUMapAsyncStatus_Success
                ? progpu::native::webgpu::buffer_map_succeeded
                : progpu::native::webgpu::buffer_map_failed,
            std::memory_order_release);
        progpu::native::webgpu::release_buffer_map_read_state(state);
    }
}
#else
void spatial_buffer_map_complete(
    WGPUBufferMapAsyncStatus status,
    void* userdata) noexcept {
    auto* state = static_cast<progpu::native::webgpu::buffer_map_read_state*>(userdata);
    if (state != nullptr) {
        state->completion.store(
            status == WGPUBufferMapAsyncStatus_Success
                ? progpu::native::webgpu::buffer_map_succeeded
                : progpu::native::webgpu::buffer_map_failed,
            std::memory_order_release);
        progpu::native::webgpu::release_buffer_map_read_state(state);
    }
}
#endif

struct GpuBufferSlot {
    WGPUBuffer handle = nullptr;
    std::uint64_t capacity = 0U;

    void release() noexcept {
        if (handle != nullptr) {
            wgpuBufferDestroy(handle);
            wgpuBufferRelease(handle);
            handle = nullptr;
        }
        capacity = 0U;
    }

    bool ensure(
        WGPUDevice device,
        const char* label,
        WGPUBufferUsage usage,
        std::uint64_t required_bytes,
        bool& reallocated) noexcept {
        const std::uint64_t aligned = std::max<std::uint64_t>(64U, (required_bytes + 15U) & ~std::uint64_t{15U});
        if (handle != nullptr && capacity >= aligned) {
            return true;
        }
        std::uint64_t next_cap = std::max<std::uint64_t>(aligned, capacity * 2U);
        next_cap = (next_cap + 15U) & ~std::uint64_t{15U};
#if defined(PROGPU_NATIVE_DAWN_ABI)
        WGPUBufferDescriptor desc = WGPU_BUFFER_DESCRIPTOR_INIT;
#else
        WGPUBufferDescriptor desc{};
#endif
        desc.label = progpu::native::webgpu::string_view(label);
        desc.usage = usage;
        desc.size = next_cap;
        WGPUBuffer next = wgpuDeviceCreateBuffer(device, &desc);
        if (next == nullptr) {
            return false;
        }
        release();
        handle = next;
        capacity = next_cap;
        reallocated = true;
        return true;
    }
};

struct GpuSpatialBackend {
    mutable std::mutex gpu_mutex;
    bool ready = false;
    bool scene_dirty = true;
    bool bvh_dirty = true;
    bool groups_dirty = true;
    bool refit_map_dirty = true;
    std::uint32_t packed_grid_offsets_base = 0U;
    std::uint32_t packed_grid_entries_base = 0U;
    std::uint32_t packed_grid_offsets_len = 0U;
    std::uint32_t packed_grid_entries_len = 0U;

    WGPUShaderModule shader = nullptr;
    WGPUBindGroupLayout group0_layout = nullptr;
    WGPUBindGroupLayout point_g1_layout = nullptr;
    WGPUBindGroupLayout marquee_g1_layout = nullptr;
    WGPUBindGroupLayout radius_g1_layout = nullptr;
    WGPUBindGroupLayout refit_g1_layout = nullptr;

    WGPUPipelineLayout point_pipeline_layout = nullptr;
    WGPUPipelineLayout marquee_pipeline_layout = nullptr;
    WGPUPipelineLayout radius_pipeline_layout = nullptr;
    WGPUPipelineLayout refit_pipeline_layout = nullptr;

    WGPUComputePipeline pipeline_point_batch = nullptr;
    WGPUComputePipeline pipeline_point_grid_batch = nullptr;
    WGPUComputePipeline pipeline_marquee = nullptr;
    WGPUComputePipeline pipeline_radius = nullptr;
    WGPUComputePipeline pipeline_refit_leaves = nullptr;
    WGPUComputePipeline pipeline_refit_internal = nullptr;

    GpuBufferSlot buf_params;
    GpuBufferSlot buf_entities;
    GpuBufferSlot buf_spans;
    GpuBufferSlot buf_segments;
    GpuBufferSlot buf_bvh_nodes;
    GpuBufferSlot buf_packed_indices;
    GpuBufferSlot buf_groups;

    GpuBufferSlot buf_refit_nodes;
    GpuBufferSlot buf_refit_params_staging;
    GpuBufferSlot buf_point_queries;
    GpuBufferSlot buf_point_results;
    GpuBufferSlot buf_point_readback;
    GpuBufferSlot buf_marquee_query;
    GpuBufferSlot buf_marquee_output;
    GpuBufferSlot buf_marquee_readback;
    GpuBufferSlot buf_radius_queries;
    GpuBufferSlot buf_radius_results;
    GpuBufferSlot buf_radius_readback;

    WGPUBindGroup bg_group0 = nullptr;
    WGPUBindGroup bg_point = nullptr;
    WGPUBindGroup bg_marquee = nullptr;
    WGPUBindGroup bg_radius = nullptr;
    WGPUBindGroup bg_refit = nullptr;

    progpu::native::webgpu::buffer_map_read_state* map_state = nullptr;

    void release(progpu_native_engine* engine) noexcept {
        if (engine != nullptr && engine->device != nullptr) {
            const progpu::native::webgpu::dispatch_scope scope(&engine->webgpu_dispatch);
            release_handles_locked();
        } else {
            if (map_state != nullptr) {
                progpu::native::webgpu::release_buffer_map_read_state(map_state);
                map_state = nullptr;
            }
            ready = false;
        }
    }

    void release_handles_locked() noexcept {
        const auto rel_bg = [](WGPUBindGroup& bg) noexcept {
            if (bg != nullptr) {
                wgpuBindGroupRelease(bg);
                bg = nullptr;
            }
        };
        const auto rel_bgl = [](WGPUBindGroupLayout& bgl) noexcept {
            if (bgl != nullptr) {
                wgpuBindGroupLayoutRelease(bgl);
                bgl = nullptr;
            }
        };
        const auto rel_pl = [](WGPUPipelineLayout& pl) noexcept {
            if (pl != nullptr) {
                wgpuPipelineLayoutRelease(pl);
                pl = nullptr;
            }
        };
        const auto rel_cp = [](WGPUComputePipeline& cp) noexcept {
            if (cp != nullptr) {
                wgpuComputePipelineRelease(cp);
                cp = nullptr;
            }
        };

        rel_bg(bg_group0);
        rel_bg(bg_point);
        rel_bg(bg_marquee);
        rel_bg(bg_radius);
        rel_bg(bg_refit);

        buf_params.release();
        buf_entities.release();
        buf_spans.release();
        buf_segments.release();
        buf_bvh_nodes.release();
        buf_packed_indices.release();
        buf_groups.release();
        buf_refit_nodes.release();
        buf_refit_params_staging.release();
        buf_point_queries.release();
        buf_point_results.release();
        buf_point_readback.release();
        buf_marquee_query.release();
        buf_marquee_output.release();
        buf_marquee_readback.release();
        buf_radius_queries.release();
        buf_radius_results.release();
        buf_radius_readback.release();

        rel_cp(pipeline_point_batch);
        rel_cp(pipeline_point_grid_batch);
        rel_cp(pipeline_marquee);
        rel_cp(pipeline_radius);
        rel_cp(pipeline_refit_leaves);
        rel_cp(pipeline_refit_internal);

        rel_pl(point_pipeline_layout);
        rel_pl(marquee_pipeline_layout);
        rel_pl(radius_pipeline_layout);
        rel_pl(refit_pipeline_layout);

        rel_bgl(group0_layout);
        rel_bgl(point_g1_layout);
        rel_bgl(marquee_g1_layout);
        rel_bgl(radius_g1_layout);
        rel_bgl(refit_g1_layout);

        if (shader != nullptr) {
            wgpuShaderModuleRelease(shader);
            shader = nullptr;
        }
        if (map_state != nullptr) {
            progpu::native::webgpu::release_buffer_map_read_state(map_state);
            map_state = nullptr;
        }
        ready = false;
    }

    bool init(progpu_native_engine* engine) noexcept {
        if (engine == nullptr || engine->device == nullptr || engine->queue == nullptr ||
            engine->device_lost || engine->no_compute_raster_fallback() || !engine->is_owner_thread()) {
            return false;
        }
        const progpu::native::webgpu::dispatch_scope scope(&engine->webgpu_dispatch);

        map_state = progpu::native::webgpu::create_buffer_map_read_state();
        if (map_state == nullptr) {
            return false;
        }

        progpu::native::webgpu::wgsl_source wgsl(
            progpu::native::generated::gpu_spatial_index_wgsl,
            progpu::native::generated::gpu_spatial_index_wgsl_size);
        WGPUShaderModuleDescriptor shader_desc{};
        shader_desc.nextInChain = wgsl.chain();
        shader_desc.label = progpu::native::webgpu::string_view("ProGPU GpuSpatialIndex.wgsl");
        shader = wgpuDeviceCreateShaderModule(engine->device, &shader_desc);
        if (shader == nullptr) {
            release_handles_locked();
            return false;
        }

        // Group 0: 1 uniform + 6 storage buffers (6 <= 8).
        std::array<WGPUBindGroupLayoutEntry, 7U> g0{};
        g0[0U].binding = 0U;
        g0[0U].visibility = WGPUShaderStage_Compute;
        g0[0U].buffer.type = WGPUBufferBindingType_Uniform;
        g0[0U].buffer.minBindingSize = sizeof(GpuSpatialIndexParams);
        for (std::uint32_t i = 1U; i <= 6U; ++i) {
            g0[i].binding = i;
            g0[i].visibility = WGPUShaderStage_Compute;
            g0[i].buffer.type = (i == 4U)
                ? WGPUBufferBindingType_Storage
                : WGPUBufferBindingType_ReadOnlyStorage;
            g0[i].buffer.minBindingSize = 0U;
        }
        WGPUBindGroupLayoutDescriptor bgl_desc{};
        bgl_desc.label = progpu::native::webgpu::string_view("ProGPU spatial index group0");
        bgl_desc.entryCount = g0.size();
        bgl_desc.entries = g0.data();
        group0_layout = wgpuDeviceCreateBindGroupLayout(engine->device, &bgl_desc);

        // Point group 1: bindings 6 (read), 7 (read_write) -> total 6 + 2 = 8 storage buffers.
        std::array<WGPUBindGroupLayoutEntry, 2U> pt_g1{};
        pt_g1[0U].binding = 6U;
        pt_g1[0U].visibility = WGPUShaderStage_Compute;
        pt_g1[0U].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        pt_g1[1U].binding = 7U;
        pt_g1[1U].visibility = WGPUShaderStage_Compute;
        pt_g1[1U].buffer.type = WGPUBufferBindingType_Storage;
        bgl_desc.label = progpu::native::webgpu::string_view("ProGPU spatial index point g1");
        bgl_desc.entryCount = pt_g1.size();
        bgl_desc.entries = pt_g1.data();
        point_g1_layout = wgpuDeviceCreateBindGroupLayout(engine->device, &bgl_desc);

        // Marquee group 1: bindings 8 (uniform), 9 (read_write) -> total 6 + 1 = 7 storage buffers.
        std::array<WGPUBindGroupLayoutEntry, 2U> mq_g1{};
        mq_g1[0U].binding = 8U;
        mq_g1[0U].visibility = WGPUShaderStage_Compute;
        mq_g1[0U].buffer.type = WGPUBufferBindingType_Uniform;
        mq_g1[0U].buffer.minBindingSize = sizeof(GpuSpatialMarqueeQuery);
        mq_g1[1U].binding = 9U;
        mq_g1[1U].visibility = WGPUShaderStage_Compute;
        mq_g1[1U].buffer.type = WGPUBufferBindingType_Storage;
        bgl_desc.label = progpu::native::webgpu::string_view("ProGPU spatial index marquee g1");
        bgl_desc.entryCount = mq_g1.size();
        bgl_desc.entries = mq_g1.data();
        marquee_g1_layout = wgpuDeviceCreateBindGroupLayout(engine->device, &bgl_desc);

        // Radius group 1: bindings 10 (read), 11 (read_write) -> total 6 + 2 = 8 storage buffers.
        std::array<WGPUBindGroupLayoutEntry, 2U> rd_g1{};
        rd_g1[0U].binding = 10U;
        rd_g1[0U].visibility = WGPUShaderStage_Compute;
        rd_g1[0U].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        rd_g1[1U].binding = 11U;
        rd_g1[1U].visibility = WGPUShaderStage_Compute;
        rd_g1[1U].buffer.type = WGPUBufferBindingType_Storage;
        bgl_desc.label = progpu::native::webgpu::string_view("ProGPU spatial index radius g1");
        bgl_desc.entryCount = rd_g1.size();
        bgl_desc.entries = rd_g1.data();
        radius_g1_layout = wgpuDeviceCreateBindGroupLayout(engine->device, &bgl_desc);

        // Refit group 1: binding 1 (read) -> total 6 + 1 = 7 storage buffers.
        WGPUBindGroupLayoutEntry rf_g1{};
        rf_g1.binding = 1U;
        rf_g1.visibility = WGPUShaderStage_Compute;
        rf_g1.buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        bgl_desc.label = progpu::native::webgpu::string_view("ProGPU spatial index refit g1");
        bgl_desc.entryCount = 1U;
        bgl_desc.entries = &rf_g1;
        refit_g1_layout = wgpuDeviceCreateBindGroupLayout(engine->device, &bgl_desc);

        if (group0_layout == nullptr || point_g1_layout == nullptr ||
            marquee_g1_layout == nullptr || radius_g1_layout == nullptr ||
            refit_g1_layout == nullptr) {
            release_handles_locked();
            return false;
        }

        const auto make_pl = [&](WGPUBindGroupLayout g1, const char* label) noexcept -> WGPUPipelineLayout {
            std::array<WGPUBindGroupLayout, 2U> bgls{{group0_layout, g1}};
            WGPUPipelineLayoutDescriptor pl_desc{};
            pl_desc.label = progpu::native::webgpu::string_view(label);
            pl_desc.bindGroupLayoutCount = bgls.size();
            pl_desc.bindGroupLayouts = bgls.data();
            return wgpuDeviceCreatePipelineLayout(engine->device, &pl_desc);
        };

        point_pipeline_layout = make_pl(point_g1_layout, "ProGPU spatial point pipeline layout");
        marquee_pipeline_layout = make_pl(marquee_g1_layout, "ProGPU spatial marquee pipeline layout");
        radius_pipeline_layout = make_pl(radius_g1_layout, "ProGPU spatial radius pipeline layout");
        refit_pipeline_layout = make_pl(refit_g1_layout, "ProGPU spatial refit pipeline layout");

        if (point_pipeline_layout == nullptr || marquee_pipeline_layout == nullptr ||
            radius_pipeline_layout == nullptr || refit_pipeline_layout == nullptr) {
            release_handles_locked();
            return false;
        }

        const auto make_cp = [&](WGPUPipelineLayout pl, const char* entry) noexcept -> WGPUComputePipeline {
            WGPUComputePipelineDescriptor cp_desc{};
            cp_desc.label = progpu::native::webgpu::string_view(entry);
            cp_desc.layout = pl;
            cp_desc.compute.module = shader;
            cp_desc.compute.entryPoint = progpu::native::webgpu::string_view(entry);
            return wgpuDeviceCreateComputePipeline(engine->device, &cp_desc);
        };

        pipeline_point_batch = make_cp(point_pipeline_layout, "cs_query_point_batch");
        pipeline_point_grid_batch = make_cp(point_pipeline_layout, "cs_query_point_grid_batch");
        pipeline_marquee = make_cp(marquee_pipeline_layout, "cs_query_marquee");
        pipeline_radius = make_cp(radius_pipeline_layout, "cs_query_radius_snap");
        pipeline_refit_leaves = make_cp(refit_pipeline_layout, "cs_refit_bvh_leaves");
        pipeline_refit_internal = make_cp(refit_pipeline_layout, "cs_refit_bvh_internal_level");

        if (pipeline_point_batch == nullptr || pipeline_point_grid_batch == nullptr ||
            pipeline_marquee == nullptr || pipeline_radius == nullptr ||
            pipeline_refit_leaves == nullptr || pipeline_refit_internal == nullptr) {
            release_handles_locked();
            return false;
        }

        bool dummy = false;
        if (!buf_params.ensure(engine->device, "ProGPU spatial params",
                WGPUBufferUsage_Uniform | WGPUBufferUsage_CopyDst, sizeof(GpuSpatialIndexParams), dummy) ||
            !buf_marquee_query.ensure(engine->device, "ProGPU spatial marquee query",
                WGPUBufferUsage_Uniform | WGPUBufferUsage_CopyDst, sizeof(GpuSpatialMarqueeQuery), dummy)) {
            release_handles_locked();
            return false;
        }

        ready = true;
        return true;
    }

    bool readback_buffer_sync(
        progpu_native_engine* engine,
        WGPUBuffer src_buffer,
        GpuBufferSlot& readback_slot,
        const char* label,
        std::uint64_t bytes,
        void* dst) noexcept {
        bool reallocated = false;
        if (!readback_slot.ensure(engine->device, label,
                WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead, bytes, reallocated)) {
            return false;
        }
        const std::uint64_t copy_bytes = (bytes + 3U) & ~std::uint64_t{3U};

        WGPUCommandEncoderDescriptor enc_desc{};
        enc_desc.label = progpu::native::webgpu::string_view("ProGPU spatial readback encoder");
        WGPUCommandEncoder enc = wgpuDeviceCreateCommandEncoder(engine->device, &enc_desc);
        if (enc == nullptr) {
            return false;
        }
        wgpuCommandEncoderCopyBufferToBuffer(enc, src_buffer, 0U, readback_slot.handle, 0U, copy_bytes);
        WGPUCommandBufferDescriptor cb_desc{};
        WGPUCommandBuffer cb = wgpuCommandEncoderFinish(enc, &cb_desc);
        wgpuCommandEncoderRelease(enc);
        if (cb == nullptr) {
            return false;
        }
        engine->submit(cb);
        wgpuCommandBufferRelease(cb);

        map_state->completion.store(progpu::native::webgpu::buffer_map_pending, std::memory_order_relaxed);
        progpu::native::webgpu::retain_buffer_map_read_state(map_state);
#if defined(PROGPU_NATIVE_DAWN_ABI)
        WGPUBufferMapCallbackInfo callback = WGPU_BUFFER_MAP_CALLBACK_INFO_INIT;
        callback.mode = WGPUCallbackMode_AllowSpontaneous;
        callback.callback = spatial_buffer_map_complete;
        callback.userdata1 = map_state;
        const std::uint64_t future = progpu::native::webgpu::buffer_map_async(
            readback_slot.handle, WGPUMapMode_Read, 0U, copy_bytes, callback);
        if (!progpu::native::webgpu::poll_submission(
                engine->instance, engine->device, engine->queue, future, true)) {
            return false;
        }
#else
        wgpuBufferMapAsync(
            readback_slot.handle, WGPUMapMode_Read, 0U, copy_bytes, spatial_buffer_map_complete, map_state);
        (void)progpu::native::webgpu::poll_queue_completion(
            true,
            [&]() noexcept {
                return engine->device_lost ||
                       progpu::native::webgpu::poll_buffer_map(engine->device, readback_slot.handle, *map_state) !=
                           WGPUBufferMapState_Pending;
            },
            []() noexcept {
                std::this_thread::sleep_for(std::chrono::milliseconds(1));
            });
#endif
        const WGPUBufferMapState state = progpu::native::webgpu::poll_buffer_map(
            engine->device, readback_slot.handle, *map_state);
        if (state != WGPUBufferMapState_Mapped) {
            return false;
        }
        const void* mapped = progpu::native::webgpu::buffer_get_const_mapped_range(
            readback_slot.handle, copy_bytes);
        if (mapped == nullptr) {
            progpu::native::webgpu::buffer_unmap(readback_slot.handle);
            return false;
        }
        std::memcpy(dst, mapped, static_cast<std::size_t>(bytes));
        progpu::native::webgpu::buffer_unmap(readback_slot.handle);
        return true;
    }
};

#endif // PROGPU_NATIVE_SPATIAL_HAS_WEBGPU

} // namespace

struct progpu_native_spatial_index {
    mutable std::shared_mutex mutex;
    progpu_native_engine* engine = nullptr;
    std::uint32_t create_flags = 0U;
    std::uint32_t max_grid_dimension = kDefaultMaxGridDimension;
    std::uint32_t max_cells_per_entity = kDefaultMaxCellsPerEntity;

    std::vector<progpu_native_spatial_entity> entities;
    std::vector<progpu_native_spatial_entity_span> spans;
    std::vector<progpu_native_spatial_segment> segments;
    std::vector<progpu_native_spatial_bvh_node> bvh_nodes;
    std::vector<std::uint32_t> sorted_entity_indices;
    std::vector<std::uint32_t> world_entity_indices;
    std::vector<GroupRecord> groups;

    // Level-by-level refit schedule (leaves at [0..refit_leaf_count), internal levels below).
    std::vector<std::uint32_t> refit_level_nodes;
    std::uint32_t refit_leaf_count = 0U;
    std::vector<RefitLevelRange> refit_internal_levels;

    std::uint32_t world_blas_root = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
    std::uint32_t grid_width = 0U;
    std::uint32_t grid_height = 0U;
    std::vector<std::uint32_t> grid_cell_offsets;
    std::vector<std::uint32_t> grid_cell_entries;
    std::uint32_t grid_overflow_count = 0U;
    Vec2 grid_min{};
    Vec2 grid_max{};

    Vec2 scene_min{};
    Vec2 scene_max{};
    std::uint64_t blas_generation = 0U;
    std::uint64_t tlas_generation = 0U;
    bool has_built_blas = false;
    bool topology_dirty = true;
    bool bounds_dirty = false;

#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
    mutable GpuSpatialBackend gpu;
#endif

    ~progpu_native_spatial_index() {
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
        gpu.release(engine);
#endif
    }

    void clear_tiled_grid() noexcept {
        grid_width = 0U;
        grid_height = 0U;
        grid_cell_offsets.clear();
        grid_cell_entries.clear();
        grid_overflow_count = 0U;
        grid_min = {0.0F, 0.0F};
        grid_max = {0.0F, 0.0F};
    }

    void clear_built_acceleration() noexcept {
        bvh_nodes.clear();
        sorted_entity_indices.clear();
        world_entity_indices.clear();
        refit_level_nodes.clear();
        refit_leaf_count = 0U;
        refit_internal_levels.clear();
        world_blas_root = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
        clear_tiled_grid();
        for (auto& grp : groups) {
            grp.blas_built = false;
            grp.has_local_bounds = false;
            grp.instance.blas_root = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
            grp.instance.blas_node_count = 0U;
            grp.instance.world_min_x = 0.0F;
            grp.instance.world_min_y = 0.0F;
            grp.instance.world_max_x = 0.0F;
            grp.instance.world_max_y = 0.0F;
        }
        scene_min = {0.0F, 0.0F};
        scene_max = {0.0F, 0.0F};
        has_built_blas = false;
    }

    std::pair<std::uint32_t, std::uint32_t> build_lbvh_for_subset(
        const std::vector<std::uint32_t>& subset) {
        const std::size_t n = subset.size();
        if (n == 0U) {
            return {PROGPU_NATIVE_SPATIAL_INVALID_INDEX, 0U};
        }

        const auto base_node = static_cast<std::uint32_t>(bvh_nodes.size());
        const auto base_sorted = static_cast<std::uint32_t>(sorted_entity_indices.size());

        if (n == 1U) {
            const std::uint32_t eidx = subset[0U];
            const auto& e = entities[eidx];
            sorted_entity_indices.push_back(eidx);
            progpu_native_spatial_bvh_node leaf{};
            leaf.min_x = e.min_x;
            leaf.min_y = e.min_y;
            leaf.max_x = e.max_x;
            leaf.max_y = e.max_y;
            leaf.left_or_first = base_sorted;
            leaf.right_or_count = 1U;
            leaf.parent = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
            leaf.flags = PROGPU_NATIVE_SPATIAL_BVH_FLAG_LEAF | PROGPU_NATIVE_SPATIAL_BVH_FLAG_VALID;
            bvh_nodes.push_back(leaf);
            return {base_node, 1U};
        }

        float cmin_x = std::numeric_limits<float>::max();
        float cmin_y = std::numeric_limits<float>::max();
        float cmax_x = -std::numeric_limits<float>::max();
        float cmax_y = -std::numeric_limits<float>::max();
        for (const std::uint32_t eidx : subset) {
            const auto& e = entities[eidx];
            const float cx = 0.5F * (e.min_x + e.max_x);
            const float cy = 0.5F * (e.min_y + e.max_y);
            cmin_x = std::min(cmin_x, cx);
            cmin_y = std::min(cmin_y, cy);
            cmax_x = std::max(cmax_x, cx);
            cmax_y = std::max(cmax_y, cy);
        }
        const float ext_x = std::max(cmax_x - cmin_x, 1e-6F);
        const float ext_y = std::max(cmax_y - cmin_y, 1e-6F);

        struct MortonPair {
            std::uint32_t code;
            std::uint32_t entity_index;
        };
        std::vector<MortonPair> pairs;
        pairs.reserve(n);
        for (const std::uint32_t eidx : subset) {
            const auto& e = entities[eidx];
            const float cx = 0.5F * (e.min_x + e.max_x);
            const float cy = 0.5F * (e.min_y + e.max_y);
            pairs.push_back({morton_encode_2d((cx - cmin_x) / ext_x, (cy - cmin_y) / ext_y), eidx});
        }
        std::sort(pairs.begin(), pairs.end(), [](const MortonPair& a, const MortonPair& b) {
            return (a.code != b.code) ? (a.code < b.code) : (a.entity_index < b.entity_index);
        });

        const std::size_t internal_count = n - 1U;
        const std::size_t total_nodes = 2U * n - 1U;
        progpu_native_spatial_bvh_node empty_node{};
        empty_node.min_x = std::numeric_limits<float>::max();
        empty_node.min_y = std::numeric_limits<float>::max();
        empty_node.max_x = -std::numeric_limits<float>::max();
        empty_node.max_y = -std::numeric_limits<float>::max();
        empty_node.parent = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
        empty_node.flags = PROGPU_NATIVE_SPATIAL_BVH_FLAG_VALID;
        bvh_nodes.resize(bvh_nodes.size() + total_nodes, empty_node);

        for (std::size_t k = 0U; k < n; ++k) {
            const std::uint32_t eidx = pairs[k].entity_index;
            sorted_entity_indices.push_back(eidx);
            const auto& e = entities[eidx];
            auto& leaf = bvh_nodes[base_node + internal_count + k];
            leaf.min_x = e.min_x;
            leaf.min_y = e.min_y;
            leaf.max_x = e.max_x;
            leaf.max_y = e.max_y;
            leaf.left_or_first = base_sorted + static_cast<std::uint32_t>(k);
            leaf.right_or_count = 1U;
            leaf.parent = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
            leaf.flags = PROGPU_NATIVE_SPATIAL_BVH_FLAG_LEAF | PROGPU_NATIVE_SPATIAL_BVH_FLAG_VALID;
        }

        const auto n_i32 = static_cast<std::int32_t>(n);
        const auto delta = [&](std::int32_t i, std::int32_t j) noexcept -> std::int32_t {
            if (j < 0 || j >= n_i32) {
                return -1;
            }
            const std::uint32_t ki = pairs[static_cast<std::size_t>(i)].code;
            const std::uint32_t kj = pairs[static_cast<std::size_t>(j)].code;
            if (ki != kj) {
                return std::countl_zero(ki ^ kj);
            }
            return 32 + std::countl_zero(static_cast<std::uint32_t>(i) ^ static_cast<std::uint32_t>(j));
        };

        for (std::int32_t i = 0; i < static_cast<std::int32_t>(internal_count); ++i) {
            const std::int32_t d = (delta(i, i + 1) - delta(i, i - 1) >= 0) ? 1 : -1;
            const std::int32_t delta_min = delta(i, i - d);
            std::int32_t l_max = 2;
            while (delta(i, i + l_max * d) > delta_min) {
                l_max <<= 1;
            }
            std::int32_t l = 0;
            for (std::int32_t t = l_max >> 1; t >= 1; t >>= 1) {
                if (delta(i, i + (l + t) * d) > delta_min) {
                    l += t;
                }
            }
            const std::int32_t j = i + l * d;
            const std::int32_t delta_node = delta(i, j);
            std::int32_t s = 0;
            std::int32_t step = l;
            do {
                step = (step + 1) >> 1;
                if (s + step < l && delta(i, i + (s + step) * d) > delta_node) {
                    s += step;
                }
            } while (step > 1);
            const std::int32_t gamma = i + s * d + std::min(d, 0);
            const std::size_t left_local = (std::min(i, j) == gamma)
                ? (internal_count + static_cast<std::size_t>(gamma))
                : static_cast<std::size_t>(gamma);
            const std::size_t right_local = (std::max(i, j) == gamma + 1)
                ? (internal_count + static_cast<std::size_t>(gamma + 1))
                : static_cast<std::size_t>(gamma + 1);
            const std::uint32_t parent_global = base_node + static_cast<std::uint32_t>(i);
            const std::uint32_t left_global = base_node + static_cast<std::uint32_t>(left_local);
            const std::uint32_t right_global = base_node + static_cast<std::uint32_t>(right_local);
            bvh_nodes[parent_global].left_or_first = left_global;
            bvh_nodes[parent_global].right_or_count = right_global;
            bvh_nodes[parent_global].flags = PROGPU_NATIVE_SPATIAL_BVH_FLAG_VALID;
            bvh_nodes[left_global].parent = parent_global;
            bvh_nodes[right_global].parent = parent_global;
        }

        std::vector<std::uint8_t> arrived(total_nodes, 0U);
        for (std::size_t k = 0U; k < n; ++k) {
            std::uint32_t curr = base_node + static_cast<std::uint32_t>(internal_count + k);
            for (;;) {
                const std::uint32_t parent = bvh_nodes[curr].parent;
                if (parent == PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
                    break;
                }
                const std::size_t local_p = static_cast<std::size_t>(parent - base_node);
                arrived[local_p] = static_cast<std::uint8_t>(arrived[local_p] + 1U);
                if (arrived[local_p] < 2U) {
                    break;
                }
                const auto& ln = bvh_nodes[bvh_nodes[parent].left_or_first];
                const auto& rn = bvh_nodes[bvh_nodes[parent].right_or_count];
                auto& pn = bvh_nodes[parent];
                pn.min_x = std::min(ln.min_x, rn.min_x);
                pn.min_y = std::min(ln.min_y, rn.min_y);
                pn.max_x = std::max(ln.max_x, rn.max_x);
                pn.max_y = std::max(ln.max_y, rn.max_y);
                curr = parent;
            }
        }
        return {base_node, static_cast<std::uint32_t>(total_nodes)};
    }

    void build_refit_schedule() {
        refit_level_nodes.clear();
        refit_internal_levels.clear();
        refit_leaf_count = 0U;
        if (bvh_nodes.empty()) {
            return;
        }

        std::vector<std::uint32_t> leaves;
        std::vector<std::vector<std::uint32_t>> levels;
        std::vector<std::pair<std::uint32_t, std::uint32_t>> queue;
        if (world_blas_root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX && world_blas_root < bvh_nodes.size()) {
            queue.emplace_back(world_blas_root, 0U);
        }
        for (const auto& grp : groups) {
            const std::uint32_t r = grp.instance.blas_root;
            if (r != PROGPU_NATIVE_SPATIAL_INVALID_INDEX && r < bvh_nodes.size()) {
                queue.emplace_back(r, 0U);
            }
        }
        for (std::size_t head = 0U; head < queue.size(); ++head) {
            const auto [node_idx, depth] = queue[head];
            const auto& node = bvh_nodes[node_idx];
            if ((node.flags & PROGPU_NATIVE_SPATIAL_BVH_FLAG_VALID) == 0U) {
                continue;
            }
            if ((node.flags & PROGPU_NATIVE_SPATIAL_BVH_FLAG_LEAF) != 0U) {
                leaves.push_back(node_idx);
            } else {
                if (depth >= levels.size()) {
                    levels.resize(static_cast<std::size_t>(depth) + 1U);
                }
                levels[depth].push_back(node_idx);
                if (node.left_or_first < bvh_nodes.size()) {
                    queue.emplace_back(node.left_or_first, depth + 1U);
                }
                if (node.right_or_count < bvh_nodes.size()) {
                    queue.emplace_back(node.right_or_count, depth + 1U);
                }
            }
        }

        refit_level_nodes.reserve(bvh_nodes.size());
        refit_leaf_count = static_cast<std::uint32_t>(leaves.size());
        refit_level_nodes.insert(refit_level_nodes.end(), leaves.begin(), leaves.end());
        refit_internal_levels.reserve(levels.size());
        for (const auto& lvl : levels) {
            const auto start = static_cast<std::uint32_t>(refit_level_nodes.size());
            const auto count = static_cast<std::uint32_t>(lvl.size());
            refit_level_nodes.insert(refit_level_nodes.end(), lvl.begin(), lvl.end());
            refit_internal_levels.push_back({start, count});
        }
    }

    void refit_existing_bvh() {
        const std::size_t total = bvh_nodes.size();
        if (total == 0U) {
            return;
        }
        std::vector<std::uint8_t> arrived(total, 0U);
        for (std::size_t idx = 0U; idx < total; ++idx) {
            if ((bvh_nodes[idx].flags & PROGPU_NATIVE_SPATIAL_BVH_FLAG_LEAF) == 0U) {
                continue;
            }
            const std::size_t first = bvh_nodes[idx].left_or_first;
            const std::size_t end = std::min(
                first + static_cast<std::size_t>(bvh_nodes[idx].right_or_count),
                sorted_entity_indices.size());
            float min_x = std::numeric_limits<float>::max();
            float min_y = std::numeric_limits<float>::max();
            float max_x = -std::numeric_limits<float>::max();
            float max_y = -std::numeric_limits<float>::max();
            for (std::size_t slot = first; slot < end; ++slot) {
                const std::uint32_t eidx = sorted_entity_indices[slot];
                if (eidx < entities.size()) {
                    const auto& e = entities[eidx];
                    min_x = std::min(min_x, e.min_x);
                    min_y = std::min(min_y, e.min_y);
                    max_x = std::max(max_x, e.max_x);
                    max_y = std::max(max_y, e.max_y);
                }
            }
            bvh_nodes[idx].min_x = min_x;
            bvh_nodes[idx].min_y = min_y;
            bvh_nodes[idx].max_x = max_x;
            bvh_nodes[idx].max_y = max_y;

            std::uint32_t curr = static_cast<std::uint32_t>(idx);
            for (;;) {
                const std::uint32_t parent = bvh_nodes[curr].parent;
                if (parent == PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
                    break;
                }
                arrived[parent] = static_cast<std::uint8_t>(arrived[parent] + 1U);
                if (arrived[parent] < 2U) {
                    break;
                }
                const auto& ln = bvh_nodes[bvh_nodes[parent].left_or_first];
                const auto& rn = bvh_nodes[bvh_nodes[parent].right_or_count];
                bvh_nodes[parent].min_x = std::min(ln.min_x, rn.min_x);
                bvh_nodes[parent].min_y = std::min(ln.min_y, rn.min_y);
                bvh_nodes[parent].max_x = std::max(ln.max_x, rn.max_x);
                bvh_nodes[parent].max_y = std::max(ln.max_y, rn.max_y);
                curr = parent;
            }
        }
    }

    void refresh_group_world_bounds() noexcept {
        for (auto& grp : groups) {
            const std::uint32_t root = grp.instance.blas_root;
            if (root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX && root < bvh_nodes.size()) {
                const auto& rn = bvh_nodes[root];
                grp.local_min = {rn.min_x, rn.min_y};
                grp.local_max = {rn.max_x, rn.max_y};
                grp.has_local_bounds = true;
                Vec2 wmin{};
                Vec2 wmax{};
                transform_bounds(grp.fwd_transform, grp.local_min, grp.local_max, wmin, wmax);
                grp.instance.world_min_x = wmin.x;
                grp.instance.world_min_y = wmin.y;
                grp.instance.world_max_x = wmax.x;
                grp.instance.world_max_y = wmax.y;
            }
        }
    }

    void recompute_scene_bounds() noexcept {
        Vec2 smin{std::numeric_limits<float>::max(), std::numeric_limits<float>::max()};
        Vec2 smax{-std::numeric_limits<float>::max(), -std::numeric_limits<float>::max()};
        bool any = false;
        if (world_blas_root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX && world_blas_root < bvh_nodes.size()) {
            const auto& rn = bvh_nodes[world_blas_root];
            smin = {rn.min_x, rn.min_y};
            smax = {rn.max_x, rn.max_y};
            any = true;
        }
        for (const auto& grp : groups) {
            if (grp.has_local_bounds &&
                (grp.instance.flags & PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE) != 0U) {
                smin.x = std::min(smin.x, grp.instance.world_min_x);
                smin.y = std::min(smin.y, grp.instance.world_min_y);
                smax.x = std::max(smax.x, grp.instance.world_max_x);
                smax.y = std::max(smax.y, grp.instance.world_max_y);
                any = true;
            }
        }
        scene_min = any ? smin : Vec2{0.0F, 0.0F};
        scene_max = any ? smax : Vec2{0.0F, 0.0F};
    }

    void build_tiled_csr_grid() {
        const std::size_t n = world_entity_indices.size();
        if (n == 0U || world_blas_root == PROGPU_NATIVE_SPATIAL_INVALID_INDEX || world_blas_root >= bvh_nodes.size()) {
            clear_tiled_grid();
            return;
        }
        const auto& world_root_node = bvh_nodes[world_blas_root];
        grid_min = {world_root_node.min_x, world_root_node.min_y};
        grid_max = {world_root_node.max_x, world_root_node.max_y};

        const float max_dim = static_cast<float>(std::clamp(max_grid_dimension, 1U, 256U));
        const float ext_x = std::max(grid_max.x - grid_min.x, 1e-6F);
        const float ext_y = std::max(grid_max.y - grid_min.y, 1e-6F);
        const float target_cells = std::clamp(static_cast<float>(n) / 4.0F, 1.0F, max_dim * max_dim);
        const float aspect = std::clamp(ext_x / ext_y, 0.125F, 8.0F);
        const auto gw = static_cast<std::uint32_t>(
            std::clamp(std::round(std::sqrt(target_cells * aspect)), 1.0F, max_dim));
        const auto gh = static_cast<std::uint32_t>(
            std::clamp(std::round(std::sqrt(target_cells / aspect)), 1.0F, max_dim));
        grid_width = gw;
        grid_height = gh;

        const std::size_t overflow_bucket = static_cast<std::size_t>(gw) * static_cast<std::size_t>(gh);
        const std::size_t bucket_count = overflow_bucket + 1U;
        std::vector<std::uint32_t> counts(bucket_count, 0U);
        const float inv_x = static_cast<float>(gw) / ext_x;
        const float inv_y = static_cast<float>(gh) / ext_y;
        const std::uint32_t max_cells = std::max(max_cells_per_entity, 1U);

        const auto clamp_cell = [](float coord, std::uint32_t dim) noexcept -> std::uint32_t {
            const float floored = std::floor(coord);
            if (floored <= 0.0F) {
                return 0U;
            }
            const float upper = static_cast<float>(dim - 1U);
            return static_cast<std::uint32_t>(std::min(floored, upper));
        };

        constexpr std::uint32_t excluded =
            PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HIDDEN |
            PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_NON_PICKABLE;

        for (const std::uint32_t eidx : world_entity_indices) {
            const auto& e = entities[eidx];
            if ((e.kind_flags & excluded) != 0U) {
                continue;
            }
            const std::uint32_t cx0 = clamp_cell((e.min_x - grid_min.x) * inv_x, gw);
            const std::uint32_t cy0 = clamp_cell((e.min_y - grid_min.y) * inv_y, gh);
            const std::uint32_t cx1 = clamp_cell((e.max_x - grid_min.x) * inv_x, gw);
            const std::uint32_t cy1 = clamp_cell((e.max_y - grid_min.y) * inv_y, gh);
            const std::uint64_t span_cells =
                static_cast<std::uint64_t>(cx1 - cx0 + 1U) *
                static_cast<std::uint64_t>(cy1 - cy0 + 1U);
            if (span_cells > max_cells) {
                ++counts[overflow_bucket];
            } else {
                for (std::uint32_t cy = cy0; cy <= cy1; ++cy) {
                    const std::size_t row = static_cast<std::size_t>(cy) * gw;
                    for (std::uint32_t cx = cx0; cx <= cx1; ++cx) {
                        ++counts[row + cx];
                    }
                }
            }
        }

        grid_cell_offsets.assign(bucket_count + 1U, 0U);
        std::uint32_t total = 0U;
        for (std::size_t i = 0U; i < bucket_count; ++i) {
            grid_cell_offsets[i] = total;
            total += counts[i];
        }
        grid_cell_offsets[bucket_count] = total;
        grid_overflow_count = counts[overflow_bucket];

        grid_cell_entries.assign(total, 0U);
        std::vector<std::uint32_t> cursors(grid_cell_offsets.begin(), grid_cell_offsets.begin() + static_cast<std::ptrdiff_t>(bucket_count));
        for (const std::uint32_t eidx : world_entity_indices) {
            const auto& e = entities[eidx];
            if ((e.kind_flags & excluded) != 0U) {
                continue;
            }
            const std::uint32_t cx0 = clamp_cell((e.min_x - grid_min.x) * inv_x, gw);
            const std::uint32_t cy0 = clamp_cell((e.min_y - grid_min.y) * inv_y, gh);
            const std::uint32_t cx1 = clamp_cell((e.max_x - grid_min.x) * inv_x, gw);
            const std::uint32_t cy1 = clamp_cell((e.max_y - grid_min.y) * inv_y, gh);
            const std::uint64_t span_cells =
                static_cast<std::uint64_t>(cx1 - cx0 + 1U) *
                static_cast<std::uint64_t>(cy1 - cy0 + 1U);
            if (span_cells > max_cells) {
                grid_cell_entries[cursors[overflow_bucket]++] = eidx;
            } else {
                for (std::uint32_t cy = cy0; cy <= cy1; ++cy) {
                    const std::size_t row = static_cast<std::size_t>(cy) * gw;
                    for (std::uint32_t cx = cx0; cx <= cx1; ++cx) {
                        grid_cell_entries[cursors[row + cx]++] = eidx;
                    }
                }
            }
        }
    }

    ClosestPoint eval_entity_closest(
        Vec2 pt,
        std::uint32_t entity_idx,
        const progpu_native_spatial_entity& entity,
        float pick_tolerance,
        bool prefer_inside,
        Vec2 world_pt,
        float world_tol,
        bool has_group,
        const progpu_native_affine_2d& to_world) const noexcept {
        const std::uint32_t kind = entity.kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_KIND_MASK;
        const Vec2 bmin{entity.min_x, entity.min_y};
        const Vec2 bmax{entity.max_x, entity.max_y};

        if ((entity.kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HAS_SEGMENTS) != 0U &&
            entity_idx < spans.size()) {
            const auto& span = spans[entity_idx];
            const std::size_t first = span.first_segment;
            const std::size_t end = std::min(first + static_cast<std::size_t>(span.segment_count), segments.size());
            if (first < end) {
                ClosestPoint best{pt, std::numeric_limits<float>::max(), false, false, 0.0F};
                float best_metric_d2 = std::numeric_limits<float>::max();
                for (std::size_t s = first; s < end; ++s) {
                    const auto& seg = segments[s];
                    const ClosestPoint raw = closest_point_on_segment(pt, seg);
                    const float stroke_hw = std::max(span.stroke_half_width, seg.half_width);
                    const float total_hw = stroke_hw + pick_tolerance;
                    const bool strict = raw.dist_sq <= stroke_hw * stroke_hw;
                    const bool local_in = strict || (raw.dist_sq <= total_hw * total_hw);
                    ClosestPoint cand{raw.point, raw.dist_sq, local_in, strict, stroke_hw};
                    const bool accepted_in = (prefer_inside && has_group)
                        ? world_tolerance_accepts(world_pt, world_tol, true, to_world, cand)
                        : local_in;
                    cand.inside = accepted_in;
                    float metric_d2 = raw.dist_sq;
                    if (has_group) {
                        const Vec2 wh = transform_point(raw.point, to_world);
                        const float dx = world_pt.x - wh.x;
                        const float dy = world_pt.y - wh.y;
                        metric_d2 = dx * dx + dy * dy;
                    }
                    bool better = false;
                    if (prefer_inside) {
                        if (strict != best.inside_strict) {
                            better = strict;
                        } else if (accepted_in != best.inside) {
                            better = accepted_in;
                        } else {
                            better = metric_d2 < best_metric_d2;
                        }
                    } else {
                        better = metric_d2 < best_metric_d2;
                    }
                    if (better) {
                        best = cand;
                        best_metric_d2 = metric_d2;
                    }
                }
                return best;
            }
        }

        if (kind == PROGPU_NATIVE_SPATIAL_ENTITY_ELLIPSE) {
            ClosestPoint info = closest_point_on_ellipse(pt, bmin, bmax);
            info.inside = info.inside_strict || (info.dist_sq <= pick_tolerance * pick_tolerance);
            return info;
        }

        if (kind == PROGPU_NATIVE_SPATIAL_ENTITY_POINT) {
            const Vec2 center{0.5F * (bmin.x + bmax.x), 0.5F * (bmin.y + bmax.y)};
            const float dx = pt.x - center.x;
            const float dy = pt.y - center.y;
            const float d2 = dx * dx + dy * dy;
            const float base_r = 0.5F * std::max(bmax.x - bmin.x, bmax.y - bmin.y);
            const bool strict = d2 <= base_r * base_r;
            const float r = base_r + pick_tolerance;
            return {center, d2, strict || (d2 <= r * r), strict, base_r};
        }

        const Vec2 clamped{std::clamp(pt.x, bmin.x, bmax.x), std::clamp(pt.y, bmin.y, bmax.y)};
        const float dx = pt.x - clamped.x;
        const float dy = pt.y - clamped.y;
        const float d2 = dx * dx + dy * dy;
        const bool strict = d2 == 0.0F;
        return {clamped, d2, strict || (d2 <= pick_tolerance * pick_tolerance), strict, 0.0F};
    }

    void test_point_entity(
        std::uint32_t eidx,
        Vec2 local_pt,
        Vec2 world_pt,
        float local_tol,
        float world_tol,
        std::uint32_t filter_mask,
        bool has_group,
        const progpu_native_affine_2d& to_world,
        std::uint32_t group_z,
        progpu_native_spatial_hit_result& best,
        std::vector<progpu_native_spatial_hit_result>* all_hits) const {
        if (eidx >= entities.size()) {
            return;
        }
        const auto& entity = entities[eidx];
        if (!entity_passes_filter(entity, filter_mask)) {
            return;
        }
        if (local_pt.x < entity.min_x - local_tol || local_pt.x > entity.max_x + local_tol ||
            local_pt.y < entity.min_y - local_tol || local_pt.y > entity.max_y + local_tol) {
            return;
        }
        const ClosestPoint info = eval_entity_closest(
            local_pt, eidx, entity, local_tol, true, world_pt, world_tol, has_group, to_world);
        if (!world_tolerance_accepts(world_pt, world_tol, has_group, to_world, info)) {
            return;
        }
        Vec2 world_hit = info.point;
        float dist = std::sqrt(info.dist_sq);
        std::uint32_t eff_z = entity.z_order;
        if (has_group) {
            world_hit = transform_point(info.point, to_world);
            const float dx = world_pt.x - world_hit.x;
            const float dy = world_pt.y - world_hit.y;
            dist = std::sqrt(dx * dx + dy * dy);
            eff_z = std::max(entity.z_order, group_z);
        }
        progpu_native_spatial_hit_result record{};
        record.hit = 1U;
        record.entity_id = entity.entity_id;
        record.owner_id = entity.owner_id;
        record.entity_index = eidx;
        record.z_order = eff_z;
        record.distance = dist;
        record.hit_x = world_hit.x;
        record.hit_y = world_hit.y;
        if (all_hits != nullptr) {
            all_hits->push_back(record);
        }
        if (is_better_point_hit(record, best)) {
            best = record;
        }
    }

    void query_point_tiled_grid(
        Vec2 world_pt,
        float world_tol,
        std::uint32_t filter_mask,
        progpu_native_spatial_hit_result& best) const {
        const progpu_native_affine_2d id = identity_affine();
        if (world_pt.x + world_tol >= grid_min.x && world_pt.x - world_tol <= grid_max.x &&
            world_pt.y + world_tol >= grid_min.y && world_pt.y - world_tol <= grid_max.y) {
            const float ext_x = std::max(grid_max.x - grid_min.x, 1e-6F);
            const float ext_y = std::max(grid_max.y - grid_min.y, 1e-6F);
            const float inv_x = static_cast<float>(grid_width) / ext_x;
            const float inv_y = static_cast<float>(grid_height) / ext_y;
            const auto clamp_cell = [](float coord, std::uint32_t dim) noexcept -> std::uint32_t {
                const float floored = std::floor(coord);
                if (floored <= 0.0F) {
                    return 0U;
                }
                return static_cast<std::uint32_t>(std::min(floored, static_cast<float>(dim - 1U)));
            };
            const std::uint32_t cx0 = clamp_cell((world_pt.x - world_tol - grid_min.x) * inv_x, grid_width);
            const std::uint32_t cy0 = clamp_cell((world_pt.y - world_tol - grid_min.y) * inv_y, grid_height);
            const std::uint32_t cx1 = clamp_cell((world_pt.x + world_tol - grid_min.x) * inv_x, grid_width);
            const std::uint32_t cy1 = clamp_cell((world_pt.y + world_tol - grid_min.y) * inv_y, grid_height);

            for (std::uint32_t cy = cy0; cy <= cy1; ++cy) {
                const std::size_t row = static_cast<std::size_t>(cy) * grid_width;
                for (std::uint32_t cx = cx0; cx <= cx1; ++cx) {
                    const std::size_t cell = row + cx;
                    const std::uint32_t start = grid_cell_offsets[cell];
                    const std::uint32_t end = grid_cell_offsets[cell + 1U];
                    for (std::uint32_t c = start; c < end; ++c) {
                        test_point_entity(grid_cell_entries[c], world_pt, world_pt, world_tol, world_tol, filter_mask, false, id, 0U, best, nullptr);
                    }
                }
            }
        }
        const std::size_t overflow_bucket = static_cast<std::size_t>(grid_width) * grid_height;
        const std::uint32_t ov_start = grid_cell_offsets[overflow_bucket];
        const std::uint32_t ov_end = grid_cell_offsets[overflow_bucket + 1U];
        for (std::uint32_t c = ov_start; c < ov_end; ++c) {
            test_point_entity(grid_cell_entries[c], world_pt, world_pt, world_tol, world_tol, filter_mask, false, id, 0U, best, nullptr);
        }
    }

    void traverse_bvh_point(
        std::uint32_t root,
        Vec2 local_pt,
        Vec2 world_pt,
        float local_tol,
        float world_tol,
        std::uint32_t filter_mask,
        bool has_group,
        const progpu_native_affine_2d& to_world,
        std::uint32_t group_z,
        progpu_native_spatial_hit_result& best,
        std::vector<progpu_native_spatial_hit_result>* all_hits) const {
        if (root == PROGPU_NATIVE_SPATIAL_INVALID_INDEX || root >= bvh_nodes.size()) {
            return;
        }
        std::array<std::uint32_t, 128U> fast_stack{};
        std::size_t sp = 0U;
        std::vector<std::uint32_t> overflow_stack;
        fast_stack[sp++] = root;

        const auto push = [&](std::uint32_t node_idx) {
            if (sp < fast_stack.size()) {
                fast_stack[sp++] = node_idx;
            } else {
                overflow_stack.push_back(node_idx);
            }
        };
        const auto pop = [&]() -> std::uint32_t {
            if (!overflow_stack.empty()) {
                const std::uint32_t v = overflow_stack.back();
                overflow_stack.pop_back();
                return v;
            }
            return fast_stack[--sp];
        };

        while (sp > 0U || !overflow_stack.empty()) {
            const std::uint32_t node_idx = pop();
            if (node_idx >= bvh_nodes.size()) {
                continue;
            }
            const auto& node = bvh_nodes[node_idx];
            if ((node.flags & PROGPU_NATIVE_SPATIAL_BVH_FLAG_VALID) == 0U) {
                continue;
            }
            if (local_pt.x < node.min_x - local_tol || local_pt.x > node.max_x + local_tol ||
                local_pt.y < node.min_y - local_tol || local_pt.y > node.max_y + local_tol) {
                continue;
            }
            if ((node.flags & PROGPU_NATIVE_SPATIAL_BVH_FLAG_LEAF) != 0U) {
                const std::size_t first = node.left_or_first;
                const std::size_t end = std::min(first + static_cast<std::size_t>(node.right_or_count), sorted_entity_indices.size());
                for (std::size_t slot = first; slot < end; ++slot) {
                    test_point_entity(sorted_entity_indices[slot], local_pt, world_pt, local_tol, world_tol, filter_mask, has_group, to_world, group_z, best, all_hits);
                }
            } else {
                push(node.right_or_count);
                push(node.left_or_first);
            }
        }
    }

    bool entity_matches_marquee(
        std::uint32_t entity_idx,
        const progpu_native_spatial_entity& entity,
        Vec2 c0,
        Vec2 c1,
        Vec2 c2,
        Vec2 c3,
        Vec2 emin,
        Vec2 emax,
        bool has_to_world,
        const progpu_native_affine_2d& to_world,
        const MarqueeContext& ctx) const noexcept {
        const float hw_scale = has_to_world ? affine_max_scale(to_world) : 1.0F;
        if ((entity.kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HAS_SEGMENTS) != 0U &&
            entity_idx < spans.size()) {
            const auto& span = spans[entity_idx];
            const std::size_t first = span.first_segment;
            const std::size_t end = std::min(first + static_cast<std::size_t>(span.segment_count), segments.size());
            if (first < end) {
                if (ctx.mode == PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW) {
                    for (std::size_t s = first; s < end; ++s) {
                        const auto& seg = segments[s];
                        const float hw_world = std::max(span.stroke_half_width, seg.half_width) * hw_scale;
                        if (!segment_matches_marquee(seg, hw_world, has_to_world, to_world, ctx)) {
                            return false;
                        }
                    }
                    return true;
                }
                for (std::size_t s = first; s < end; ++s) {
                    const auto& seg = segments[s];
                    const float hw_world = std::max(span.stroke_half_width, seg.half_width) * hw_scale;
                    if (segment_matches_marquee(seg, hw_world, has_to_world, to_world, ctx)) {
                        return true;
                    }
                }
                return false;
            }
        }

        const std::uint32_t kind = entity.kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_KIND_MASK;
        if (ctx.mode == PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW) {
            if (kind == PROGPU_NATIVE_SPATIAL_ENTITY_ELLIPSE && (ctx.rotated_cam || has_to_world)) {
                const float ecx = 0.5F * (entity.min_x + entity.max_x);
                const float ecy = 0.5F * (entity.min_y + entity.max_y);
                const float erx = 0.5F * (entity.max_x - entity.min_x);
                const float ery = 0.5F * (entity.max_y - entity.min_y);
                for (std::uint32_t k = 0U; k < 16U; ++k) {
                    const float ang = static_cast<float>(k) * 0.3926990817F;
                    const Vec2 lp{ecx + std::cos(ang) * erx, ecy + std::sin(ang) * ery};
                    const Vec2 wp = has_to_world ? transform_point(lp, to_world) : lp;
                    if (!point_inside_marquee_window(wp, ctx)) {
                        return false;
                    }
                }
                return true;
            }
            if (ctx.rotated_cam || has_to_world) {
                return point_inside_marquee_window(c0, ctx) &&
                       point_inside_marquee_window(c1, ctx) &&
                       point_inside_marquee_window(c2, ctx) &&
                       point_inside_marquee_window(c3, ctx);
            }
            if (ctx.shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE) {
                return point_in_ellipse({emin.x, emin.y}, ctx.rmin, ctx.rmax) &&
                       point_in_ellipse({emax.x, emin.y}, ctx.rmin, ctx.rmax) &&
                       point_in_ellipse({emax.x, emax.y}, ctx.rmin, ctx.rmax) &&
                       point_in_ellipse({emin.x, emax.y}, ctx.rmin, ctx.rmax);
            }
            return rect_contains_rect(ctx.rmin, ctx.rmax, emin, emax);
        }

        if (ctx.rotated_cam) {
            if (ctx.shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE) {
                return quad_intersects_ellipse(
                    transform_point(c0, ctx.fwd_cam),
                    transform_point(c1, ctx.fwd_cam),
                    transform_point(c2, ctx.fwd_cam),
                    transform_point(c3, ctx.fwd_cam),
                    ctx.qmin,
                    ctx.qmax);
            }
            if (kind == PROGPU_NATIVE_SPATIAL_ENTITY_ELLIPSE && !has_to_world) {
                return quad_intersects_ellipse(ctx.q0, ctx.q1, ctx.q2, ctx.q3, emin, emax);
            }
            return quad_intersects_rect(
                transform_point(c0, ctx.fwd_cam),
                transform_point(c1, ctx.fwd_cam),
                transform_point(c2, ctx.fwd_cam),
                transform_point(c3, ctx.fwd_cam),
                ctx.qmin,
                ctx.qmax);
        }
        if (has_to_world) {
            if (ctx.shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE) {
                return quad_intersects_ellipse(c0, c1, c2, c3, ctx.rmin, ctx.rmax);
            }
            return quad_intersects_rect(c0, c1, c2, c3, ctx.rmin, ctx.rmax);
        }
        if (ctx.shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE) {
            return rect_intersects_ellipse(emin, emax, ctx.rmin, ctx.rmax);
        }
        if (kind == PROGPU_NATIVE_SPATIAL_ENTITY_ELLIPSE) {
            return rect_intersects_ellipse(ctx.rmin, ctx.rmax, emin, emax);
        }
        return true;
    }

    void traverse_bvh_marquee(
        std::uint32_t root,
        Vec2 local_min,
        Vec2 local_max,
        const MarqueeContext& ctx,
        std::uint32_t filter_mask,
        bool has_group,
        const progpu_native_affine_2d& to_world,
        std::uint32_t group_z,
        std::vector<progpu_native_spatial_hit_result>& matches) const {
        if (root == PROGPU_NATIVE_SPATIAL_INVALID_INDEX || root >= bvh_nodes.size()) {
            return;
        }
        std::vector<std::uint32_t> stack;
        stack.reserve(64U);
        stack.push_back(root);
        while (!stack.empty()) {
            const std::uint32_t node_idx = stack.back();
            stack.pop_back();
            if (node_idx >= bvh_nodes.size()) {
                continue;
            }
            const auto& node = bvh_nodes[node_idx];
            if ((node.flags & PROGPU_NATIVE_SPATIAL_BVH_FLAG_VALID) == 0U) {
                continue;
            }
            if (!rect_intersects_rect(local_min, local_max, {node.min_x, node.min_y}, {node.max_x, node.max_y})) {
                continue;
            }
            if ((node.flags & PROGPU_NATIVE_SPATIAL_BVH_FLAG_LEAF) != 0U) {
                const std::size_t first = node.left_or_first;
                const std::size_t end = std::min(first + static_cast<std::size_t>(node.right_or_count), sorted_entity_indices.size());
                for (std::size_t slot = first; slot < end; ++slot) {
                    const std::uint32_t eidx = sorted_entity_indices[slot];
                    if (eidx >= entities.size()) {
                        continue;
                    }
                    const auto& entity = entities[eidx];
                    if (!entity_passes_filter(entity, filter_mask)) {
                        continue;
                    }
                    Vec2 c0{entity.min_x, entity.min_y};
                    Vec2 c1{entity.max_x, entity.min_y};
                    Vec2 c2{entity.max_x, entity.max_y};
                    Vec2 c3{entity.min_x, entity.max_y};
                    std::uint32_t eff_z = entity.z_order;
                    if (has_group) {
                        c0 = transform_point(c0, to_world);
                        c1 = transform_point(c1, to_world);
                        c2 = transform_point(c2, to_world);
                        c3 = transform_point(c3, to_world);
                        eff_z = std::max(entity.z_order, group_z);
                    }
                    const Vec2 emin{
                        std::min(std::min(c0.x, c1.x), std::min(c2.x, c3.x)),
                        std::min(std::min(c0.y, c1.y), std::min(c2.y, c3.y))
                    };
                    const Vec2 emax{
                        std::max(std::max(c0.x, c1.x), std::max(c2.x, c3.x)),
                        std::max(std::max(c0.y, c1.y), std::max(c2.y, c3.y))
                    };
                    if (!rect_intersects_rect(ctx.rmin, ctx.rmax, emin, emax)) {
                        continue;
                    }
                    if (entity_matches_marquee(eidx, entity, c0, c1, c2, c3, emin, emax, has_group, to_world, ctx)) {
                        progpu_native_spatial_hit_result r{};
                        r.hit = 1U;
                        r.entity_id = entity.entity_id;
                        r.owner_id = entity.owner_id;
                        r.entity_index = eidx;
                        r.z_order = eff_z;
                        r.distance = 0.0F;
                        r.hit_x = 0.5F * (emin.x + emax.x);
                        r.hit_y = 0.5F * (emin.y + emax.y);
                        matches.push_back(r);
                    }
                }
            } else {
                stack.push_back(node.right_or_count);
                stack.push_back(node.left_or_first);
            }
        }
    }

    void traverse_bvh_radius(
        std::uint32_t root,
        Vec2 local_pt,
        Vec2 world_pt,
        float local_radius,
        std::uint32_t filter_mask,
        bool has_group,
        const progpu_native_affine_2d& to_world,
        std::uint32_t group_z,
        progpu_native_spatial_hit_result& best) const {
        if (root == PROGPU_NATIVE_SPATIAL_INVALID_INDEX || root >= bvh_nodes.size()) {
            return;
        }
        const float max_r2_local = local_radius * local_radius;
        std::vector<std::uint32_t> stack;
        stack.reserve(64U);
        stack.push_back(root);
        while (!stack.empty()) {
            const std::uint32_t node_idx = stack.back();
            stack.pop_back();
            if (node_idx >= bvh_nodes.size()) {
                continue;
            }
            const auto& node = bvh_nodes[node_idx];
            if ((node.flags & PROGPU_NATIVE_SPATIAL_BVH_FLAG_VALID) == 0U) {
                continue;
            }
            const float prune_d2 = has_group
                ? max_r2_local
                : std::min(max_r2_local, best.distance * best.distance);
            const float nd2 = point_to_aabb_dist_sq(local_pt, {node.min_x, node.min_y}, {node.max_x, node.max_y});
            if (nd2 > prune_d2) {
                continue;
            }
            if ((node.flags & PROGPU_NATIVE_SPATIAL_BVH_FLAG_LEAF) != 0U) {
                const std::size_t first = node.left_or_first;
                const std::size_t end = std::min(first + static_cast<std::size_t>(node.right_or_count), sorted_entity_indices.size());
                for (std::size_t slot = first; slot < end; ++slot) {
                    const std::uint32_t eidx = sorted_entity_indices[slot];
                    if (eidx >= entities.size()) {
                        continue;
                    }
                    const auto& entity = entities[eidx];
                    if (!entity_passes_filter(entity, filter_mask)) {
                        continue;
                    }
                    const float ed2 = point_to_aabb_dist_sq(local_pt, {entity.min_x, entity.min_y}, {entity.max_x, entity.max_y});
                    if (ed2 > max_r2_local) {
                        continue;
                    }
                    const ClosestPoint info = eval_entity_closest(
                        local_pt, eidx, entity, 0.0F, false, world_pt, 0.0F, has_group, to_world);
                    Vec2 wh = info.point;
                    float dist = std::sqrt(info.dist_sq);
                    std::uint32_t eff_z = entity.z_order;
                    if (has_group) {
                        wh = transform_point(info.point, to_world);
                        const float dx = world_pt.x - wh.x;
                        const float dy = world_pt.y - wh.y;
                        dist = std::sqrt(dx * dx + dy * dy);
                        eff_z = std::max(entity.z_order, group_z);
                    }
                    if (dist <= best.distance && is_better_radius_hit(dist, eff_z, entity.entity_id, eidx, best)) {
                        best.hit = 1U;
                        best.entity_id = entity.entity_id;
                        best.owner_id = entity.owner_id;
                        best.entity_index = eidx;
                        best.z_order = eff_z;
                        best.distance = dist;
                        best.hit_x = wh.x;
                        best.hit_y = wh.y;
                    }
                }
            } else {
                const std::uint32_t left = node.left_or_first;
                const std::uint32_t right = node.right_or_count;
                const float ld2 = (left < bvh_nodes.size())
                    ? point_to_aabb_dist_sq(local_pt, {bvh_nodes[left].min_x, bvh_nodes[left].min_y}, {bvh_nodes[left].max_x, bvh_nodes[left].max_y})
                    : std::numeric_limits<float>::max();
                const float rd2 = (right < bvh_nodes.size())
                    ? point_to_aabb_dist_sq(local_pt, {bvh_nodes[right].min_x, bvh_nodes[right].min_y}, {bvh_nodes[right].max_x, bvh_nodes[right].max_y})
                    : std::numeric_limits<float>::max();
                if (ld2 <= rd2) {
                    if (rd2 <= prune_d2) {
                        stack.push_back(right);
                    }
                    if (ld2 <= prune_d2) {
                        stack.push_back(left);
                    }
                } else {
                    if (ld2 <= prune_d2) {
                        stack.push_back(left);
                    }
                    if (rd2 <= prune_d2) {
                        stack.push_back(right);
                    }
                }
            }
        }
    }

    progpu_native_spatial_hit_result query_point_top_cpu_locked(
        const progpu_native_spatial_point_query_desc& q) const {
        if (!validate_point_query_desc(q)) {
            return make_miss_result();
        }
        Vec2 world_pt{q.x, q.y};
        float world_tol = q.pick_tolerance;
        if (q.use_inv_camera != 0U) {
            world_pt = transform_point(world_pt, q.inv_camera);
            world_tol *= affine_max_scale(q.inv_camera);
        }

        progpu_native_spatial_hit_result best = make_miss_result();
        if (grid_width > 0U && grid_height > 0U && !grid_cell_offsets.empty()) {
            query_point_tiled_grid(world_pt, world_tol, q.filter_mask, best);
        } else if (world_blas_root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
            traverse_bvh_point(world_blas_root, world_pt, world_pt, world_tol, world_tol, q.filter_mask, false, identity_affine(), 0U, best, nullptr);
        }

        for (const auto& grp : groups) {
            const std::uint32_t f = grp.instance.flags;
            if ((f & PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE) == 0U ||
                (f & (PROGPU_NATIVE_SPATIAL_GROUP_FLAG_HIDDEN | PROGPU_NATIVE_SPATIAL_GROUP_FLAG_NON_PICKABLE)) != 0U ||
                grp.instance.blas_root == PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
                continue;
            }
            if (world_pt.x < grp.instance.world_min_x - world_tol || world_pt.x > grp.instance.world_max_x + world_tol ||
                world_pt.y < grp.instance.world_min_y - world_tol || world_pt.y > grp.instance.world_max_y + world_tol) {
                continue;
            }
            const progpu_native_affine_2d inv = group_inv_affine(grp.instance);
            const Vec2 local_pt = transform_point(world_pt, inv);
            const float local_tol = world_tol * affine_max_scale(inv);
            traverse_bvh_point(grp.instance.blas_root, local_pt, world_pt, local_tol, world_tol, q.filter_mask, true, grp.fwd_transform, grp.instance.z_order, best, nullptr);
        }
        return best;
    }

#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
    bool can_use_gpu_locked() const noexcept {
        return gpu.ready && engine != nullptr && engine->device != nullptr &&
               engine->queue != nullptr && !engine->device_lost &&
               !engine->no_compute_raster_fallback() && engine->is_owner_thread();
    }

    GpuSpatialIndexParams build_gpu_params(
        std::uint32_t point_query_count,
        std::uint32_t radius_query_count,
        bool use_inv_camera,
        const progpu_native_affine_2d& inv_camera,
        bool use_grid_bounds,
        std::uint32_t refit_start = 0U,
        std::uint32_t refit_count = 0U,
        std::uint32_t refit_use_map = 0U) const noexcept {
        GpuSpatialIndexParams p{};
        const Vec2 bmin = (use_grid_bounds && grid_width > 0U && grid_height > 0U) ? grid_min : scene_min;
        const Vec2 bmax = (use_grid_bounds && grid_width > 0U && grid_height > 0U) ? grid_max : scene_max;
        p.scene_bounds[0] = bmin.x;
        p.scene_bounds[1] = bmin.y;
        p.scene_bounds[2] = bmax.x;
        p.scene_bounds[3] = bmax.y;
        p.counts[0] = static_cast<std::uint32_t>(entities.size());
        p.counts[1] = static_cast<std::uint32_t>(bvh_nodes.size());
        p.counts[2] = static_cast<std::uint32_t>(groups.size());
        p.counts[3] = static_cast<std::uint32_t>(segments.size());
        p.grid_info[0] = grid_width;
        p.grid_info[1] = grid_height;
        p.grid_info[2] = max_cells_per_entity;
        p.grid_info[3] = world_blas_root;
        p.query_counts[0] = point_query_count;
        p.query_counts[1] = radius_query_count;
        p.query_counts[2] = static_cast<std::uint32_t>(spans.size());
        p.query_counts[3] = 0U;
        if (use_inv_camera) {
            p.inv_camera_row0[0] = inv_camera.m11;
            p.inv_camera_row0[1] = inv_camera.m21;
            p.inv_camera_row0[2] = inv_camera.m31;
            p.inv_camera_row0[3] = 1.0F;
            p.inv_camera_row1[0] = inv_camera.m12;
            p.inv_camera_row1[1] = inv_camera.m22;
            p.inv_camera_row1[2] = inv_camera.m32;
            p.inv_camera_row1[3] = 0.0F;
        } else {
            p.inv_camera_row0[0] = 1.0F;
            p.inv_camera_row0[1] = 0.0F;
            p.inv_camera_row0[2] = 0.0F;
            p.inv_camera_row0[3] = 0.0F;
            p.inv_camera_row1[0] = 0.0F;
            p.inv_camera_row1[1] = 1.0F;
            p.inv_camera_row1[2] = 0.0F;
            p.inv_camera_row1[3] = 0.0F;
        }
        p.grid_bases[0] = gpu.packed_grid_offsets_base;
        p.grid_bases[1] = gpu.packed_grid_entries_base;
        p.grid_bases[2] = gpu.packed_grid_offsets_len;
        p.grid_bases[3] = gpu.packed_grid_entries_len;
        p.refit_range[0] = refit_start;
        p.refit_range[1] = refit_count;
        p.refit_range[2] = refit_use_map;
        p.refit_range[3] = 0U;
        return p;
    }

    // Must be called under gpu.gpu_mutex and dispatch_scope.
    bool sync_gpu_scene_locked() const noexcept {
        bool g0_reallocated = false;
        const auto sync_vec = [&](GpuBufferSlot& slot, const char* label, WGPUBufferUsage usage, const void* data, std::uint64_t bytes) noexcept {
            if (!slot.ensure(engine->device, label, usage, bytes, g0_reallocated)) {
                return false;
            }
            if (bytes > 0U && data != nullptr) {
                wgpuQueueWriteBuffer(engine->queue, slot.handle, 0U, data, static_cast<std::size_t>(bytes));
            }
            return true;
        };

        if (gpu.scene_dirty || gpu.bg_group0 == nullptr) {
            if (!sync_vec(gpu.buf_entities, "ProGPU spatial entities", WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst,
                    entities.data(), static_cast<std::uint64_t>(entities.size()) * sizeof(progpu_native_spatial_entity)) ||
                !sync_vec(gpu.buf_spans, "ProGPU spatial spans", WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst,
                    spans.data(), static_cast<std::uint64_t>(spans.size()) * sizeof(progpu_native_spatial_entity_span)) ||
                !sync_vec(gpu.buf_segments, "ProGPU spatial segments", WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst,
                    segments.data(), static_cast<std::uint64_t>(segments.size()) * sizeof(progpu_native_spatial_segment))) {
                return false;
            }
            gpu.scene_dirty = false;
        }

        if (gpu.bvh_dirty || gpu.bg_group0 == nullptr) {
            if (!sync_vec(gpu.buf_bvh_nodes, "ProGPU spatial bvh_nodes",
                    WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst | WGPUBufferUsage_CopySrc,
                    bvh_nodes.data(), static_cast<std::uint64_t>(bvh_nodes.size()) * sizeof(progpu_native_spatial_bvh_node))) {
                return false;
            }
            // Pack [sorted_entity_indices..., grid_cell_offsets..., grid_cell_entries...] into binding 5.
            std::vector<std::uint32_t> packed;
            packed.reserve(sorted_entity_indices.size() + grid_cell_offsets.size() + grid_cell_entries.size());
            packed.insert(packed.end(), sorted_entity_indices.begin(), sorted_entity_indices.end());
            gpu.packed_grid_offsets_base = static_cast<std::uint32_t>(packed.size());
            gpu.packed_grid_offsets_len = static_cast<std::uint32_t>(grid_cell_offsets.size());
            packed.insert(packed.end(), grid_cell_offsets.begin(), grid_cell_offsets.end());
            gpu.packed_grid_entries_base = static_cast<std::uint32_t>(packed.size());
            gpu.packed_grid_entries_len = static_cast<std::uint32_t>(grid_cell_entries.size());
            packed.insert(packed.end(), grid_cell_entries.begin(), grid_cell_entries.end());
            if (!sync_vec(gpu.buf_packed_indices, "ProGPU spatial packed indices",
                    WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst,
                    packed.data(), static_cast<std::uint64_t>(packed.size()) * sizeof(std::uint32_t))) {
                return false;
            }
            gpu.bvh_dirty = false;
        }

        if (gpu.groups_dirty || gpu.bg_group0 == nullptr) {
            std::vector<progpu_native_spatial_group_instance> insts;
            insts.reserve(groups.size());
            for (const auto& g : groups) {
                insts.push_back(g.instance);
            }
            if (!sync_vec(gpu.buf_groups, "ProGPU spatial groups", WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst,
                    insts.data(), static_cast<std::uint64_t>(insts.size()) * sizeof(progpu_native_spatial_group_instance))) {
                return false;
            }
            gpu.groups_dirty = false;
        }

        if (g0_reallocated || gpu.bg_group0 == nullptr) {
            if (gpu.bg_group0 != nullptr) {
                wgpuBindGroupRelease(gpu.bg_group0);
                gpu.bg_group0 = nullptr;
            }
            const std::array<WGPUBindGroupEntry, 7U> entries{{
                {nullptr, 0U, gpu.buf_params.handle, 0U, sizeof(GpuSpatialIndexParams), nullptr, nullptr},
                {nullptr, 1U, gpu.buf_entities.handle, 0U, gpu.buf_entities.capacity, nullptr, nullptr},
                {nullptr, 2U, gpu.buf_spans.handle, 0U, gpu.buf_spans.capacity, nullptr, nullptr},
                {nullptr, 3U, gpu.buf_segments.handle, 0U, gpu.buf_segments.capacity, nullptr, nullptr},
                {nullptr, 4U, gpu.buf_bvh_nodes.handle, 0U, gpu.buf_bvh_nodes.capacity, nullptr, nullptr},
                {nullptr, 5U, gpu.buf_packed_indices.handle, 0U, gpu.buf_packed_indices.capacity, nullptr, nullptr},
                {nullptr, 6U, gpu.buf_groups.handle, 0U, gpu.buf_groups.capacity, nullptr, nullptr}
            }};
            WGPUBindGroupDescriptor bg_desc{};
            bg_desc.label = progpu::native::webgpu::string_view("ProGPU spatial group0 bg");
            bg_desc.layout = gpu.group0_layout;
            bg_desc.entryCount = entries.size();
            bg_desc.entries = entries.data();
            gpu.bg_group0 = wgpuDeviceCreateBindGroup(engine->device, &bg_desc);
            if (gpu.bg_group0 == nullptr) {
                return false;
            }
        }
        return true;
    }

    bool gpu_refit_bvh_locked() noexcept {
        if (!can_use_gpu_locked() || bvh_nodes.empty() || refit_leaf_count == 0U) {
            return false;
        }
        std::lock_guard<std::mutex> g_lock(gpu.gpu_mutex);
        const progpu::native::webgpu::dispatch_scope scope(&engine->webgpu_dispatch);

        // Upload updated entity bounds without overwriting existing GPU bvh_nodes if already synced.
        const bool need_initial_bvh_upload = (gpu.bg_group0 == nullptr || gpu.bvh_dirty);
        if (!sync_gpu_scene_locked()) {
            return false;
        }
        (void)need_initial_bvh_upload;

        bool refit_reallocated = false;
        if (gpu.refit_map_dirty || gpu.bg_refit == nullptr) {
            const std::uint64_t bytes = static_cast<std::uint64_t>(refit_level_nodes.size()) * sizeof(std::uint32_t);
            if (!gpu.buf_refit_nodes.ensure(engine->device, "ProGPU spatial refit nodes",
                    WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst, bytes, refit_reallocated)) {
                return false;
            }
            if (bytes > 0U) {
                wgpuQueueWriteBuffer(engine->queue, gpu.buf_refit_nodes.handle, 0U,
                    refit_level_nodes.data(), static_cast<std::size_t>(bytes));
            }
            gpu.refit_map_dirty = false;
        }
        if (refit_reallocated || gpu.bg_refit == nullptr) {
            if (gpu.bg_refit != nullptr) {
                wgpuBindGroupRelease(gpu.bg_refit);
                gpu.bg_refit = nullptr;
            }
            WGPUBindGroupEntry entry{nullptr, 1U, gpu.buf_refit_nodes.handle, 0U, gpu.buf_refit_nodes.capacity, nullptr, nullptr};
            WGPUBindGroupDescriptor bg_desc{};
            bg_desc.label = progpu::native::webgpu::string_view("ProGPU spatial refit bg");
            bg_desc.layout = gpu.refit_g1_layout;
            bg_desc.entryCount = 1U;
            bg_desc.entries = &entry;
            gpu.bg_refit = wgpuDeviceCreateBindGroup(engine->device, &bg_desc);
            if (gpu.bg_refit == nullptr) {
                return false;
            }
        }

        // Stage per-pass params: slot 0 = leaves, slots 1..L = internal levels bottom-up.
        std::vector<GpuSpatialIndexParams> pass_params;
        pass_params.reserve(1U + refit_internal_levels.size());
        pass_params.push_back(build_gpu_params(0U, 0U, false, identity_affine(), false, 0U, refit_leaf_count, 1U));
        for (std::size_t i = refit_internal_levels.size(); i > 0U; --i) {
            const auto& lvl = refit_internal_levels[i - 1U];
            if (lvl.count > 0U) {
                pass_params.push_back(build_gpu_params(0U, 0U, false, identity_affine(), false, lvl.start, lvl.count, 1U));
            }
        }
        bool staging_realloc = false;
        const std::uint64_t staging_bytes = static_cast<std::uint64_t>(pass_params.size()) * sizeof(GpuSpatialIndexParams);
        if (!gpu.buf_refit_params_staging.ensure(engine->device, "ProGPU spatial refit params",
                WGPUBufferUsage_CopySrc | WGPUBufferUsage_CopyDst, staging_bytes, staging_realloc)) {
            return false;
        }
        wgpuQueueWriteBuffer(engine->queue, gpu.buf_refit_params_staging.handle, 0U,
            pass_params.data(), static_cast<std::size_t>(staging_bytes));

        WGPUCommandEncoderDescriptor enc_desc{};
        enc_desc.label = progpu::native::webgpu::string_view("ProGPU spatial refit encoder");
        WGPUCommandEncoder enc = wgpuDeviceCreateCommandEncoder(engine->device, &enc_desc);
        if (enc == nullptr) {
            return false;
        }
        for (std::size_t p = 0U; p < pass_params.size(); ++p) {
            wgpuCommandEncoderCopyBufferToBuffer(
                enc,
                gpu.buf_refit_params_staging.handle,
                static_cast<std::uint64_t>(p) * sizeof(GpuSpatialIndexParams),
                gpu.buf_params.handle,
                0U,
                sizeof(GpuSpatialIndexParams));
            WGPUComputePassDescriptor pass_desc{};
            WGPUComputePassEncoder pass = wgpuCommandEncoderBeginComputePass(enc, &pass_desc);
            if (pass == nullptr) {
                wgpuCommandEncoderRelease(enc);
                return false;
            }
            WGPUComputePipeline pipe = (p == 0U) ? gpu.pipeline_refit_leaves : gpu.pipeline_refit_internal;
            wgpuComputePassEncoderSetPipeline(pass, pipe);
            wgpuComputePassEncoderSetBindGroup(pass, 0U, gpu.bg_group0, 0U, nullptr);
            wgpuComputePassEncoderSetBindGroup(pass, 1U, gpu.bg_refit, 0U, nullptr);
            const std::uint32_t wg = (pass_params[p].refit_range[1] + 63U) / 64U;
            engine->dispatch_compute(pass, pipe, std::max(wg, 1U), 1U, 1U);
            wgpuComputePassEncoderEnd(pass);
            wgpuComputePassEncoderRelease(pass);
        }
        WGPUCommandBufferDescriptor cb_desc{};
        WGPUCommandBuffer cb = wgpuCommandEncoderFinish(enc, &cb_desc);
        wgpuCommandEncoderRelease(enc);
        if (cb == nullptr) {
            return false;
        }
        engine->submit(cb);
        wgpuCommandBufferRelease(cb);
        return true;
    }

    bool gpu_query_point_batch_locked(
        const progpu_native_spatial_point_query_desc* queries,
        std::uint32_t query_count,
        progpu_native_spatial_hit_result* out_hits) const noexcept {
        if (query_count == 0U) {
            return true;
        }
        if (!can_use_gpu_locked()) {
            return false;
        }
        std::lock_guard<std::mutex> g_lock(gpu.gpu_mutex);
        const progpu::native::webgpu::dispatch_scope scope(&engine->webgpu_dispatch);
        if (!sync_gpu_scene_locked()) {
            return false;
        }

        // Check if all queries share one camera inverse (otherwise pre-transform into world space).
        bool shared_cam = true;
        const bool first_use_cam = queries[0U].use_inv_camera != 0U;
        const progpu_native_affine_2d first_cam = queries[0U].inv_camera;
        for (std::uint32_t i = 1U; i < query_count; ++i) {
            const bool u = queries[i].use_inv_camera != 0U;
            if (u != first_use_cam || (u && !affines_equal(queries[i].inv_camera, first_cam))) {
                shared_cam = false;
                break;
            }
        }

        std::vector<GpuSpatialPointQuery> gpu_queries(query_count);
        for (std::uint32_t i = 0U; i < query_count; ++i) {
            const auto& q = queries[i];
            if (shared_cam) {
                gpu_queries[i] = {q.x, q.y, q.pick_tolerance, q.filter_mask};
            } else if (q.use_inv_camera != 0U) {
                const Vec2 wp = transform_point({q.x, q.y}, q.inv_camera);
                const float wt = q.pick_tolerance * affine_max_scale(q.inv_camera);
                gpu_queries[i] = {wp.x, wp.y, wt, q.filter_mask};
            } else {
                gpu_queries[i] = {q.x, q.y, q.pick_tolerance, q.filter_mask};
            }
        }

        const std::uint64_t q_bytes = static_cast<std::uint64_t>(query_count) * sizeof(GpuSpatialPointQuery);
        const std::uint64_t r_bytes = static_cast<std::uint64_t>(query_count) * sizeof(progpu_native_spatial_hit_result);
        bool g1_realloc = false;
        if (!gpu.buf_point_queries.ensure(engine->device, "ProGPU spatial point queries",
                WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst, q_bytes, g1_realloc) ||
            !gpu.buf_point_results.ensure(engine->device, "ProGPU spatial point results",
                WGPUBufferUsage_Storage | WGPUBufferUsage_CopySrc, r_bytes, g1_realloc)) {
            return false;
        }
        if (g1_realloc || gpu.bg_point == nullptr) {
            if (gpu.bg_point != nullptr) {
                wgpuBindGroupRelease(gpu.bg_point);
                gpu.bg_point = nullptr;
            }
            const std::array<WGPUBindGroupEntry, 2U> entries{{
                {nullptr, 6U, gpu.buf_point_queries.handle, 0U, gpu.buf_point_queries.capacity, nullptr, nullptr},
                {nullptr, 7U, gpu.buf_point_results.handle, 0U, gpu.buf_point_results.capacity, nullptr, nullptr}
            }};
            WGPUBindGroupDescriptor bg_desc{};
            bg_desc.label = progpu::native::webgpu::string_view("ProGPU spatial point g1 bg");
            bg_desc.layout = gpu.point_g1_layout;
            bg_desc.entryCount = entries.size();
            bg_desc.entries = entries.data();
            gpu.bg_point = wgpuDeviceCreateBindGroup(engine->device, &bg_desc);
            if (gpu.bg_point == nullptr) {
                return false;
            }
        }

        const bool use_grid = (grid_width > 0U && grid_height > 0U && !grid_cell_offsets.empty());
        const GpuSpatialIndexParams p = build_gpu_params(
            query_count, 0U, shared_cam && first_use_cam, first_cam, use_grid);
        wgpuQueueWriteBuffer(engine->queue, gpu.buf_params.handle, 0U, &p, sizeof(p));
        wgpuQueueWriteBuffer(engine->queue, gpu.buf_point_queries.handle, 0U, gpu_queries.data(), static_cast<std::size_t>(q_bytes));

        WGPUCommandEncoderDescriptor enc_desc{};
        WGPUCommandEncoder enc = wgpuDeviceCreateCommandEncoder(engine->device, &enc_desc);
        if (enc == nullptr) {
            return false;
        }
        WGPUComputePassDescriptor pass_desc{};
        WGPUComputePassEncoder pass = wgpuCommandEncoderBeginComputePass(enc, &pass_desc);
        if (pass == nullptr) {
            wgpuCommandEncoderRelease(enc);
            return false;
        }
        WGPUComputePipeline pipe = use_grid ? gpu.pipeline_point_grid_batch : gpu.pipeline_point_batch;
        wgpuComputePassEncoderSetPipeline(pass, pipe);
        wgpuComputePassEncoderSetBindGroup(pass, 0U, gpu.bg_group0, 0U, nullptr);
        wgpuComputePassEncoderSetBindGroup(pass, 1U, gpu.bg_point, 0U, nullptr);
        engine->dispatch_compute(pass, pipe, (query_count + 63U) / 64U, 1U, 1U);
        wgpuComputePassEncoderEnd(pass);
        wgpuComputePassEncoderRelease(pass);

        WGPUCommandBufferDescriptor cb_desc{};
        WGPUCommandBuffer cb = wgpuCommandEncoderFinish(enc, &cb_desc);
        wgpuCommandEncoderRelease(enc);
        if (cb == nullptr) {
            return false;
        }
        engine->submit(cb);
        wgpuCommandBufferRelease(cb);

        return gpu.readback_buffer_sync(
            engine, gpu.buf_point_results.handle, gpu.buf_point_readback,
            "ProGPU spatial point readback", r_bytes, out_hits);
    }

    bool gpu_query_marquee_locked(
        const progpu_native_spatial_marquee_query_desc& query,
        std::uint32_t result_capacity,
        std::vector<progpu_native_spatial_hit_result>& out_matches,
        std::uint32_t& out_total_matches) const noexcept {
        if (entities.empty()) {
            out_matches.clear();
            out_total_matches = 0U;
            return true;
        }
        if (!can_use_gpu_locked()) {
            return false;
        }
        std::lock_guard<std::mutex> g_lock(gpu.gpu_mutex);
        const progpu::native::webgpu::dispatch_scope scope(&engine->webgpu_dispatch);
        if (!sync_gpu_scene_locked()) {
            return false;
        }

        const auto entity_count = static_cast<std::uint32_t>(entities.size());
        std::uint32_t cap = std::max<std::uint32_t>(
            std::min<std::uint32_t>(entity_count, 4096U),
            std::min<std::uint32_t>(entity_count, result_capacity));
        cap = std::max<std::uint32_t>(cap, 1U);

        GpuSpatialMarqueeQuery mq{};
        mq.rect_bounds[0] = std::min(query.min_x, query.max_x);
        mq.rect_bounds[1] = std::min(query.min_y, query.max_y);
        mq.rect_bounds[2] = std::max(query.min_x, query.max_x);
        mq.rect_bounds[3] = std::max(query.min_y, query.max_y);
        mq.options[0] = query.mode;
        mq.options[1] = query.shape;
        mq.options[2] = query.filter_mask;
        mq.options[3] = 0U;
        if (query.use_inv_camera != 0U) {
            mq.inv_camera_row0[0] = query.inv_camera.m11;
            mq.inv_camera_row0[1] = query.inv_camera.m21;
            mq.inv_camera_row0[2] = query.inv_camera.m31;
            mq.inv_camera_row0[3] = 1.0F;
            mq.inv_camera_row1[0] = query.inv_camera.m12;
            mq.inv_camera_row1[1] = query.inv_camera.m22;
            mq.inv_camera_row1[2] = query.inv_camera.m32;
            mq.inv_camera_row1[3] = 0.0F;
        } else {
            mq.inv_camera_row0[0] = 1.0F;
            mq.inv_camera_row1[1] = 1.0F;
        }

        const GpuSpatialIndexParams p = build_gpu_params(0U, 0U, false, identity_affine(), false);
        wgpuQueueWriteBuffer(engine->queue, gpu.buf_params.handle, 0U, &p, sizeof(p));
        wgpuQueueWriteBuffer(engine->queue, gpu.buf_marquee_query.handle, 0U, &mq, sizeof(mq));

        for (int attempt = 0; attempt < 2; ++attempt) {
            const std::uint64_t out_bytes =
                sizeof(GpuSpatialMarqueeHeader) + static_cast<std::uint64_t>(cap) * sizeof(progpu_native_spatial_hit_result);
            bool g1_realloc = false;
            if (!gpu.buf_marquee_output.ensure(engine->device, "ProGPU spatial marquee output",
                    WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst | WGPUBufferUsage_CopySrc,
                    out_bytes, g1_realloc)) {
                return false;
            }
            if (g1_realloc || gpu.bg_marquee == nullptr) {
                if (gpu.bg_marquee != nullptr) {
                    wgpuBindGroupRelease(gpu.bg_marquee);
                    gpu.bg_marquee = nullptr;
                }
                const std::array<WGPUBindGroupEntry, 2U> entries{{
                    {nullptr, 8U, gpu.buf_marquee_query.handle, 0U, sizeof(GpuSpatialMarqueeQuery), nullptr, nullptr},
                    {nullptr, 9U, gpu.buf_marquee_output.handle, 0U, gpu.buf_marquee_output.capacity, nullptr, nullptr}
                }};
                WGPUBindGroupDescriptor bg_desc{};
                bg_desc.label = progpu::native::webgpu::string_view("ProGPU spatial marquee g1 bg");
                bg_desc.layout = gpu.marquee_g1_layout;
                bg_desc.entryCount = entries.size();
                bg_desc.entries = entries.data();
                gpu.bg_marquee = wgpuDeviceCreateBindGroup(engine->device, &bg_desc);
                if (gpu.bg_marquee == nullptr) {
                    return false;
                }
            }

            GpuSpatialMarqueeHeader init_hdr{0U, 0U, cap, 0U};
            wgpuQueueWriteBuffer(engine->queue, gpu.buf_marquee_output.handle, 0U, &init_hdr, sizeof(init_hdr));

            WGPUCommandEncoderDescriptor enc_desc{};
            WGPUCommandEncoder enc = wgpuDeviceCreateCommandEncoder(engine->device, &enc_desc);
            if (enc == nullptr) {
                return false;
            }
            WGPUComputePassDescriptor pass_desc{};
            WGPUComputePassEncoder pass = wgpuCommandEncoderBeginComputePass(enc, &pass_desc);
            if (pass == nullptr) {
                wgpuCommandEncoderRelease(enc);
                return false;
            }
            wgpuComputePassEncoderSetPipeline(pass, gpu.pipeline_marquee);
            wgpuComputePassEncoderSetBindGroup(pass, 0U, gpu.bg_group0, 0U, nullptr);
            wgpuComputePassEncoderSetBindGroup(pass, 1U, gpu.bg_marquee, 0U, nullptr);
            engine->dispatch_compute(pass, gpu.pipeline_marquee, (entity_count + 63U) / 64U, 1U, 1U);
            wgpuComputePassEncoderEnd(pass);
            wgpuComputePassEncoderRelease(pass);

            WGPUCommandBufferDescriptor cb_desc{};
            WGPUCommandBuffer cb = wgpuCommandEncoderFinish(enc, &cb_desc);
            wgpuCommandEncoderRelease(enc);
            if (cb == nullptr) {
                return false;
            }
            engine->submit(cb);
            wgpuCommandBufferRelease(cb);

            std::vector<std::byte> raw(static_cast<std::size_t>(out_bytes));
            if (!gpu.readback_buffer_sync(
                    engine, gpu.buf_marquee_output.handle, gpu.buf_marquee_readback,
                    "ProGPU spatial marquee readback", out_bytes, raw.data())) {
                return false;
            }
            GpuSpatialMarqueeHeader hdr{};
            std::memcpy(&hdr, raw.data(), sizeof(hdr));
            out_total_matches = hdr.total_matches;
            if (hdr.overflow_count > 0U && attempt == 0 && hdr.total_matches > cap) {
                cap = hdr.total_matches;
                continue;
            }
            const std::uint32_t stored = std::min(hdr.total_matches, cap);
            out_matches.resize(stored);
            if (stored > 0U) {
                std::memcpy(
                    out_matches.data(),
                    raw.data() + sizeof(GpuSpatialMarqueeHeader),
                    static_cast<std::size_t>(stored) * sizeof(progpu_native_spatial_hit_result));
            }
            return true;
        }
        return false;
    }

    bool gpu_query_radius_locked(
        const progpu_native_spatial_radius_query_desc& query,
        progpu_native_spatial_hit_result& out_hit) const noexcept {
        if (!can_use_gpu_locked()) {
            return false;
        }
        std::lock_guard<std::mutex> g_lock(gpu.gpu_mutex);
        const progpu::native::webgpu::dispatch_scope scope(&engine->webgpu_dispatch);
        if (!sync_gpu_scene_locked()) {
            return false;
        }

        const GpuSpatialRadiusQuery rq{query.x, query.y, query.radius, query.filter_mask};
        bool g1_realloc = false;
        if (!gpu.buf_radius_queries.ensure(engine->device, "ProGPU spatial radius queries",
                WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst, sizeof(rq), g1_realloc) ||
            !gpu.buf_radius_results.ensure(engine->device, "ProGPU spatial radius results",
                WGPUBufferUsage_Storage | WGPUBufferUsage_CopySrc, sizeof(progpu_native_spatial_hit_result), g1_realloc)) {
            return false;
        }
        if (g1_realloc || gpu.bg_radius == nullptr) {
            if (gpu.bg_radius != nullptr) {
                wgpuBindGroupRelease(gpu.bg_radius);
                gpu.bg_radius = nullptr;
            }
            const std::array<WGPUBindGroupEntry, 2U> entries{{
                {nullptr, 10U, gpu.buf_radius_queries.handle, 0U, gpu.buf_radius_queries.capacity, nullptr, nullptr},
                {nullptr, 11U, gpu.buf_radius_results.handle, 0U, gpu.buf_radius_results.capacity, nullptr, nullptr}
            }};
            WGPUBindGroupDescriptor bg_desc{};
            bg_desc.label = progpu::native::webgpu::string_view("ProGPU spatial radius g1 bg");
            bg_desc.layout = gpu.radius_g1_layout;
            bg_desc.entryCount = entries.size();
            bg_desc.entries = entries.data();
            gpu.bg_radius = wgpuDeviceCreateBindGroup(engine->device, &bg_desc);
            if (gpu.bg_radius == nullptr) {
                return false;
            }
        }

        const GpuSpatialIndexParams p = build_gpu_params(
            0U, 1U, query.use_inv_camera != 0U, query.inv_camera, false);
        wgpuQueueWriteBuffer(engine->queue, gpu.buf_params.handle, 0U, &p, sizeof(p));
        wgpuQueueWriteBuffer(engine->queue, gpu.buf_radius_queries.handle, 0U, &rq, sizeof(rq));

        WGPUCommandEncoderDescriptor enc_desc{};
        WGPUCommandEncoder enc = wgpuDeviceCreateCommandEncoder(engine->device, &enc_desc);
        if (enc == nullptr) {
            return false;
        }
        WGPUComputePassDescriptor pass_desc{};
        WGPUComputePassEncoder pass = wgpuCommandEncoderBeginComputePass(enc, &pass_desc);
        if (pass == nullptr) {
            wgpuCommandEncoderRelease(enc);
            return false;
        }
        wgpuComputePassEncoderSetPipeline(pass, gpu.pipeline_radius);
        wgpuComputePassEncoderSetBindGroup(pass, 0U, gpu.bg_group0, 0U, nullptr);
        wgpuComputePassEncoderSetBindGroup(pass, 1U, gpu.bg_radius, 0U, nullptr);
        engine->dispatch_compute(pass, gpu.pipeline_radius, 1U, 1U, 1U);
        wgpuComputePassEncoderEnd(pass);
        wgpuComputePassEncoderRelease(pass);

        WGPUCommandBufferDescriptor cb_desc{};
        WGPUCommandBuffer cb = wgpuCommandEncoderFinish(enc, &cb_desc);
        wgpuCommandEncoderRelease(enc);
        if (cb == nullptr) {
            return false;
        }
        engine->submit(cb);
        wgpuCommandBufferRelease(cb);

        return gpu.readback_buffer_sync(
            engine, gpu.buf_radius_results.handle, gpu.buf_radius_readback,
            "ProGPU spatial radius readback", sizeof(progpu_native_spatial_hit_result), &out_hit);
    }
#endif // PROGPU_NATIVE_SPATIAL_HAS_WEBGPU
};

extern "C" {

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_create(
    const progpu_native_spatial_index_create_desc* desc,
    progpu_native_spatial_index** out_index) {
    if (out_index == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_index = nullptr;
    if (desc != nullptr && desc->struct_size != sizeof(progpu_native_spatial_index_create_desc)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        auto* idx = new (std::nothrow) progpu_native_spatial_index();
        if (idx == nullptr) {
            return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        }
        if (desc != nullptr) {
            idx->engine = desc->engine;
            idx->create_flags = desc->flags;
            if (desc->max_grid_dimension != 0U) {
                idx->max_grid_dimension = std::clamp(desc->max_grid_dimension, 1U, 256U);
            }
            if (desc->max_cells_per_entity != 0U) {
                idx->max_cells_per_entity = desc->max_cells_per_entity;
            }
        }
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
        if (idx->engine != nullptr) {
            (void)idx->gpu.init(idx->engine);
        }
#endif
        *out_index = idx;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT void progpu_native_spatial_index_destroy(
    progpu_native_spatial_index* index) {
    delete index;
}

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_upload_entities(
    progpu_native_spatial_index* index,
    const progpu_native_spatial_entity* entities,
    uint32_t entity_count,
    const progpu_native_spatial_entity_span* spans,
    uint32_t span_count,
    const progpu_native_spatial_segment* segments,
    uint32_t segment_count) {
    if (index == nullptr ||
        (entity_count != 0U && entities == nullptr) ||
        (span_count != 0U && spans == nullptr) ||
        (segment_count != 0U && segments == nullptr)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        // Stage and validate ALL inputs atomically before touching index state.
        std::vector<progpu_native_spatial_entity> staged_entities(entities, entities + entity_count);
        for (auto& e : staged_entities) {
            if (!is_finite_float(e.min_x) || !is_finite_float(e.min_y) ||
                !is_finite_float(e.max_x) || !is_finite_float(e.max_y)) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            if (e.min_x > e.max_x) {
                std::swap(e.min_x, e.max_x);
            }
            if (e.min_y > e.max_y) {
                std::swap(e.min_y, e.max_y);
            }
        }

        std::vector<progpu_native_spatial_entity_span> staged_spans(spans, spans + span_count);
        for (const auto& s : staged_spans) {
            if (!is_finite_float(s.stroke_half_width) || s.stroke_half_width < 0.0F) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            if (s.segment_count > 0U &&
                (s.first_segment > segment_count || s.segment_count > (segment_count - s.first_segment))) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
        }

        std::vector<progpu_native_spatial_segment> staged_segments(segments, segments + segment_count);
        for (const auto& seg : staged_segments) {
            if (seg.segment_kind > PROGPU_NATIVE_SPATIAL_SEGMENT_ARC ||
                !is_finite_float(seg.half_width) || seg.half_width < 0.0F ||
                !is_finite_float(seg.p0_x) || !is_finite_float(seg.p0_y) ||
                !is_finite_float(seg.p1_x) || !is_finite_float(seg.p1_y) ||
                !is_finite_float(seg.p2_x) || !is_finite_float(seg.p2_y) ||
                !is_finite_float(seg.p3_x) || !is_finite_float(seg.p3_y)) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
        }

        std::unique_lock lock(index->mutex);
        bool same_topology = index->has_built_blas && !index->topology_dirty &&
                             staged_entities.size() == index->entities.size();
        if (same_topology) {
            for (std::size_t i = 0U; i < staged_entities.size(); ++i) {
                const std::uint32_t old_gl = index->entities[i].kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_GROUP_LOCAL;
                const std::uint32_t new_gl = staged_entities[i].kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_GROUP_LOCAL;
                if (old_gl != new_gl) {
                    same_topology = false;
                    break;
                }
            }
        }
        if (same_topology && !index->groups.empty()) {
            // Re-stamp group_index into staged spans if spans were re-uploaded so REFIT_ONLY keeps exact mapping.
            for (std::size_t gidx = 0U; gidx < index->groups.size(); ++gidx) {
                const auto& grp = index->groups[gidx];
                const std::size_t start = grp.desc.first_entity;
                const std::size_t end = std::min(start + static_cast<std::size_t>(grp.desc.entity_count), staged_entities.size());
                for (std::size_t eidx = start; eidx < end; ++eidx) {
                    if (eidx < staged_spans.size()) {
                        staged_spans[eidx].group_index = static_cast<std::uint32_t>(gidx);
                    }
                }
            }
        }

        index->entities = std::move(staged_entities);
        index->spans = std::move(staged_spans);
        index->segments = std::move(staged_segments);
        index->bounds_dirty = true;

        if (!same_topology) {
            index->topology_dirty = true;
            index->clear_built_acceleration();
        }
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
        index->gpu.scene_dirty = true;
        if (!same_topology) {
            index->gpu.bvh_dirty = true;
            index->gpu.groups_dirty = true;
            index->gpu.refit_map_dirty = true;
        }
#endif
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_upsert_group_tlas(
    progpu_native_spatial_index* index,
    const progpu_native_spatial_group_tlas_desc* group_desc) {
    if (index == nullptr || group_desc == nullptr ||
        group_desc->struct_size != sizeof(progpu_native_spatial_group_tlas_desc)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    progpu_native_affine_2d computed_inv{};
    if (!invert_affine(group_desc->world_transform, computed_inv)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    progpu_native_affine_2d inv = computed_inv;
    if (group_desc->has_explicit_inv_transform != 0U) {
        progpu_native_affine_2d check_fwd{};
        if (!invert_affine(group_desc->inv_transform, check_fwd)) {
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        }
        inv = group_desc->inv_transform;
    }

    try {
        std::unique_lock lock(index->mutex);
        for (auto& existing : index->groups) {
            if (existing.desc.group_id == group_desc->group_id) {
                const bool range_changed =
                    existing.desc.first_entity != group_desc->first_entity ||
                    existing.desc.entity_count != group_desc->entity_count;
                existing.desc = *group_desc;
                existing.fwd_transform = group_desc->world_transform;
                existing.instance.inv_m11 = inv.m11;
                existing.instance.inv_m12 = inv.m12;
                existing.instance.inv_m21 = inv.m21;
                existing.instance.inv_m22 = inv.m22;
                existing.instance.inv_m31 = inv.m31;
                existing.instance.inv_m32 = inv.m32;
                existing.instance.owner_id = group_desc->owner_id;
                existing.instance.z_order = group_desc->z_order;
                existing.instance.flags = group_desc->flags | PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE;
                if (range_changed) {
                    existing.blas_built = false;
                    existing.has_local_bounds = false;
                    existing.instance.blas_root = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
                    existing.instance.blas_node_count = 0U;
                    index->topology_dirty = true;
                }
                if (existing.has_local_bounds) {
                    Vec2 wmin{};
                    Vec2 wmax{};
                    transform_bounds(existing.fwd_transform, existing.local_min, existing.local_max, wmin, wmax);
                    existing.instance.world_min_x = wmin.x;
                    existing.instance.world_min_y = wmin.y;
                    existing.instance.world_max_x = wmax.x;
                    existing.instance.world_max_y = wmax.y;
                }
                index->recompute_scene_bounds();
                ++index->tlas_generation;
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
                index->gpu.groups_dirty = true;
#endif
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
        }

        GroupRecord rec{};
        rec.desc = *group_desc;
        rec.fwd_transform = group_desc->world_transform;
        rec.instance.inv_m11 = inv.m11;
        rec.instance.inv_m12 = inv.m12;
        rec.instance.inv_m21 = inv.m21;
        rec.instance.inv_m22 = inv.m22;
        rec.instance.inv_m31 = inv.m31;
        rec.instance.inv_m32 = inv.m32;
        rec.instance.blas_root = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
        rec.instance.blas_node_count = 0U;
        rec.instance.owner_id = group_desc->owner_id;
        rec.instance.z_order = group_desc->z_order;
        rec.instance.flags = group_desc->flags | PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE;
        rec.instance.group_id = group_desc->group_id;
        index->groups.push_back(rec);
        index->topology_dirty = true;
        index->recompute_scene_bounds();
        ++index->tlas_generation;
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
        index->gpu.groups_dirty = true;
#endif
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_remove_group_tlas(
    progpu_native_spatial_index* index,
    uint32_t group_id) {
    if (index == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        std::unique_lock lock(index->mutex);
        const auto it = std::find_if(index->groups.begin(), index->groups.end(),
            [group_id](const GroupRecord& g) noexcept { return g.desc.group_id == group_id; });
        if (it == index->groups.end()) {
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }
        const auto removed_idx = static_cast<std::uint32_t>(it - index->groups.begin());
        index->groups.erase(it);
        for (auto& span : index->spans) {
            if (span.group_index == removed_idx) {
                span.group_index = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
            } else if (span.group_index != PROGPU_NATIVE_SPATIAL_INVALID_INDEX && span.group_index > removed_idx) {
                --span.group_index;
            }
        }
        index->topology_dirty = true;
        index->recompute_scene_bounds();
        ++index->tlas_generation;
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
        index->gpu.groups_dirty = true;
        index->gpu.scene_dirty = true;
#endif
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_clear_groups(
    progpu_native_spatial_index* index) {
    if (index == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        std::unique_lock lock(index->mutex);
        if (!index->groups.empty()) {
            index->groups.clear();
            for (auto& span : index->spans) {
                span.group_index = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
            }
            index->topology_dirty = true;
            index->recompute_scene_bounds();
            ++index->tlas_generation;
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
            index->gpu.groups_dirty = true;
            index->gpu.scene_dirty = true;
#endif
        }
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_build_or_refit(
    progpu_native_spatial_index* index,
    uint32_t build_flags) {
    if (index == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if ((build_flags & PROGPU_NATIVE_SPATIAL_BUILD_ENABLE_TILED_GRID) != 0U &&
        (build_flags & PROGPU_NATIVE_SPATIAL_BUILD_DISABLE_TILED_GRID) != 0U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const bool refit_only = (build_flags & PROGPU_NATIVE_SPATIAL_BUILD_REFIT_ONLY) != 0U;
    const bool disable_grid = (build_flags & PROGPU_NATIVE_SPATIAL_BUILD_DISABLE_TILED_GRID) != 0U;
    const bool enable_tiled_grid = !disable_grid &&
        ((build_flags & PROGPU_NATIVE_SPATIAL_BUILD_ENABLE_TILED_GRID) != 0U ||
         build_flags == PROGPU_NATIVE_SPATIAL_BUILD_FULL);

    try {
        std::unique_lock lock(index->mutex);
        if (index->entities.empty()) {
            index->clear_built_acceleration();
            index->has_built_blas = true;
            index->topology_dirty = false;
            index->bounds_dirty = false;
            ++index->blas_generation;
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
            index->gpu.bvh_dirty = true;
            index->gpu.groups_dirty = true;
            index->gpu.refit_map_dirty = true;
#endif
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }

        bool all_groups_built = true;
        for (const auto& grp : index->groups) {
            if (!grp.blas_built) {
                all_groups_built = false;
                break;
            }
        }

        if (refit_only && index->has_built_blas && !index->topology_dirty &&
            !index->bvh_nodes.empty() && all_groups_built) {
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
            const bool gpu_refitted = index->gpu_refit_bvh_locked();
#endif
            index->refit_existing_bvh();
            index->refresh_group_world_bounds();
            index->recompute_scene_bounds();
            if (enable_tiled_grid) {
                index->build_tiled_csr_grid();
            } else {
                index->clear_tiled_grid();
            }
            index->bounds_dirty = false;
            ++index->blas_generation;
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
            index->gpu.groups_dirty = true;
            if (!gpu_refitted || enable_tiled_grid || !index->grid_cell_offsets.empty()) {
                index->gpu.bvh_dirty = true;
            }
#endif
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }

        index->bvh_nodes.clear();
        index->sorted_entity_indices.clear();
        index->world_entity_indices.clear();

        std::vector<std::uint8_t> in_group(index->entities.size(), 0U);
        for (std::size_t gidx = 0U; gidx < index->groups.size(); ++gidx) {
            const auto& grp = index->groups[gidx];
            const std::size_t start = grp.desc.first_entity;
            const std::size_t end = std::min(start + static_cast<std::size_t>(grp.desc.entity_count), index->entities.size());
            for (std::size_t eidx = start; eidx < end; ++eidx) {
                in_group[eidx] = 1U;
                if (eidx < index->spans.size()) {
                    index->spans[eidx].group_index = static_cast<std::uint32_t>(gidx);
                }
            }
        }
        for (std::size_t eidx = 0U; eidx < index->entities.size(); ++eidx) {
            if (in_group[eidx] == 0U &&
                (index->entities[eidx].kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_GROUP_LOCAL) == 0U) {
                index->world_entity_indices.push_back(static_cast<std::uint32_t>(eidx));
            }
        }

        const auto [world_root, world_nodes] = index->build_lbvh_for_subset(index->world_entity_indices);
        (void)world_nodes;
        index->world_blas_root = world_root;

        for (auto& grp : index->groups) {
            const std::size_t start = grp.desc.first_entity;
            const std::size_t end = std::min(start + static_cast<std::size_t>(grp.desc.entity_count), index->entities.size());
            std::vector<std::uint32_t> subset;
            subset.reserve(end > start ? end - start : 0U);
            for (std::size_t eidx = start; eidx < end; ++eidx) {
                subset.push_back(static_cast<std::uint32_t>(eidx));
            }
            const auto [root, node_count] = index->build_lbvh_for_subset(subset);
            grp.instance.blas_root = root;
            grp.instance.blas_node_count = node_count;
            grp.blas_built = true;
            if (root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX && root < index->bvh_nodes.size()) {
                const auto& rn = index->bvh_nodes[root];
                grp.local_min = {rn.min_x, rn.min_y};
                grp.local_max = {rn.max_x, rn.max_y};
                grp.has_local_bounds = true;
                Vec2 wmin{};
                Vec2 wmax{};
                transform_bounds(grp.fwd_transform, grp.local_min, grp.local_max, wmin, wmax);
                grp.instance.world_min_x = wmin.x;
                grp.instance.world_min_y = wmin.y;
                grp.instance.world_max_x = wmax.x;
                grp.instance.world_max_y = wmax.y;
            } else {
                grp.has_local_bounds = false;
            }
        }

        index->build_refit_schedule();
        index->recompute_scene_bounds();
        if (enable_tiled_grid) {
            index->build_tiled_csr_grid();
        } else {
            index->clear_tiled_grid();
        }
        index->has_built_blas = true;
        index->topology_dirty = false;
        index->bounds_dirty = false;
        ++index->blas_generation;
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
        index->gpu.scene_dirty = true;
        index->gpu.bvh_dirty = true;
        index->gpu.groups_dirty = true;
        index->gpu.refit_map_dirty = true;
#endif
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_query_point(
    const progpu_native_spatial_index* index,
    const progpu_native_spatial_point_query_desc* query,
    progpu_native_spatial_hit_result* out_results,
    uint32_t result_capacity,
    uint32_t* out_written_count,
    uint32_t* out_total_matches) {
    if (index == nullptr || query == nullptr ||
        !validate_point_query_desc(*query) ||
        (result_capacity != 0U && out_results == nullptr)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    try {
        std::shared_lock lock(index->mutex);
        if (result_capacity == 1U && out_total_matches == nullptr) {
            progpu_native_spatial_hit_result top = make_miss_result();
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
            if (!index->gpu_query_point_batch_locked(query, 1U, &top)) {
                top = index->query_point_top_cpu_locked(*query);
            }
#else
            top = index->query_point_top_cpu_locked(*query);
#endif
            if (top.hit != 0U) {
                out_results[0U] = top;
                if (out_written_count != nullptr) {
                    *out_written_count = 1U;
                }
            } else {
                out_results[0U] = make_miss_result();
                if (out_written_count != nullptr) {
                    *out_written_count = 0U;
                }
            }
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }

        Vec2 world_pt{query->x, query->y};
        float world_tol = query->pick_tolerance;
        if (query->use_inv_camera != 0U) {
            world_pt = transform_point(world_pt, query->inv_camera);
            world_tol *= affine_max_scale(query->inv_camera);
        }

        std::vector<progpu_native_spatial_hit_result> hits;
        progpu_native_spatial_hit_result dummy = make_miss_result();
        if (index->world_blas_root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
            index->traverse_bvh_point(
                index->world_blas_root, world_pt, world_pt, world_tol, world_tol, query->filter_mask,
                false, identity_affine(), 0U, dummy, &hits);
        }
        for (const auto& grp : index->groups) {
            const std::uint32_t f = grp.instance.flags;
            if ((f & PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE) == 0U ||
                (f & (PROGPU_NATIVE_SPATIAL_GROUP_FLAG_HIDDEN | PROGPU_NATIVE_SPATIAL_GROUP_FLAG_NON_PICKABLE)) != 0U ||
                grp.instance.blas_root == PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
                continue;
            }
            if (world_pt.x < grp.instance.world_min_x - world_tol || world_pt.x > grp.instance.world_max_x + world_tol ||
                world_pt.y < grp.instance.world_min_y - world_tol || world_pt.y > grp.instance.world_max_y + world_tol) {
                continue;
            }
            const progpu_native_affine_2d inv = group_inv_affine(grp.instance);
            const Vec2 local_pt = transform_point(world_pt, inv);
            const float local_tol = world_tol * affine_max_scale(inv);
            index->traverse_bvh_point(
                grp.instance.blas_root, local_pt, world_pt, local_tol, world_tol, query->filter_mask,
                true, grp.fwd_transform, grp.instance.z_order, dummy, &hits);
        }

        std::sort(hits.begin(), hits.end(), compare_hits_descending);
        const auto total = static_cast<std::uint32_t>(hits.size());
        const std::uint32_t written = std::min(total, result_capacity);
        for (std::uint32_t i = 0U; i < written; ++i) {
            out_results[i] = hits[i];
        }
        if (written == 0U && result_capacity > 0U) {
            out_results[0U] = make_miss_result();
        }
        if (out_written_count != nullptr) {
            *out_written_count = written;
        }
        if (out_total_matches != nullptr) {
            *out_total_matches = total;
        }
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_query_hover_batch(
    const progpu_native_spatial_index* index,
    const progpu_native_spatial_point_query_desc* queries,
    uint32_t query_count,
    progpu_native_spatial_hit_result* out_top_hits) {
    if (index == nullptr ||
        (query_count != 0U && (queries == nullptr || out_top_hits == nullptr))) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    // Pre-validate EVERY query before writing any output slots.
    for (std::uint32_t i = 0U; i < query_count; ++i) {
        if (!validate_point_query_desc(queries[i])) {
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        }
    }
    if (query_count == 0U) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    try {
        std::shared_lock lock(index->mutex);
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
        if (index->gpu_query_point_batch_locked(queries, query_count, out_top_hits)) {
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }
#endif
        for (std::uint32_t i = 0U; i < query_count; ++i) {
            out_top_hits[i] = index->query_point_top_cpu_locked(queries[i]);
        }
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_query_marquee(
    const progpu_native_spatial_index* index,
    const progpu_native_spatial_marquee_query_desc* query,
    progpu_native_spatial_hit_result* out_results,
    uint32_t result_capacity,
    uint32_t* out_written_count,
    uint32_t* out_total_matches) {
    if (index == nullptr || query == nullptr ||
        query->struct_size != sizeof(progpu_native_spatial_marquee_query_desc) ||
        (result_capacity != 0U && out_results == nullptr)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!is_finite_float(query->min_x) || !is_finite_float(query->min_y) ||
        !is_finite_float(query->max_x) || !is_finite_float(query->max_y) ||
        (query->mode != PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW && query->mode != PROGPU_NATIVE_SPATIAL_MARQUEE_CROSSING) ||
        (query->shape != PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_RECT && query->shape != PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE) ||
        (query->use_inv_camera != 0U && !is_finite_affine(query->inv_camera))) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    try {
        std::shared_lock lock(index->mutex);
        std::vector<progpu_native_spatial_hit_result> matches;
        std::uint32_t total = 0U;
        bool ran_on_gpu = false;
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
        ran_on_gpu = index->gpu_query_marquee_locked(*query, result_capacity, matches, total);
#endif
        if (!ran_on_gpu) {
            MarqueeContext ctx{};
            ctx.qmin = {std::min(query->min_x, query->max_x), std::min(query->min_y, query->max_y)};
            ctx.qmax = {std::max(query->min_x, query->max_x), std::max(query->min_y, query->max_y)};
            ctx.mode = query->mode;
            ctx.shape = query->shape;
            ctx.q0 = ctx.qmin;
            ctx.q1 = {ctx.qmax.x, ctx.qmin.y};
            ctx.q2 = ctx.qmax;
            ctx.q3 = {ctx.qmin.x, ctx.qmax.y};
            ctx.rmin = ctx.qmin;
            ctx.rmax = ctx.qmax;
            if (query->use_inv_camera != 0U) {
                if (!invert_affine(query->inv_camera, ctx.fwd_cam)) {
                    if (out_written_count != nullptr) {
                        *out_written_count = 0U;
                    }
                    if (out_total_matches != nullptr) {
                        *out_total_matches = 0U;
                    }
                    return PROGPU_NATIVE_STATUS_SUCCESS;
                }
                ctx.fwd_cam_max_scale = affine_max_scale(ctx.fwd_cam);
                ctx.rotated_cam = (std::abs(query->inv_camera.m12) > 1e-6F || std::abs(query->inv_camera.m21) > 1e-6F);
                ctx.q0 = transform_point(ctx.q0, query->inv_camera);
                ctx.q1 = transform_point(ctx.q1, query->inv_camera);
                ctx.q2 = transform_point(ctx.q2, query->inv_camera);
                ctx.q3 = transform_point(ctx.q3, query->inv_camera);
                ctx.rmin = {
                    std::min(std::min(ctx.q0.x, ctx.q1.x), std::min(ctx.q2.x, ctx.q3.x)),
                    std::min(std::min(ctx.q0.y, ctx.q1.y), std::min(ctx.q2.y, ctx.q3.y))
                };
                ctx.rmax = {
                    std::max(std::max(ctx.q0.x, ctx.q1.x), std::max(ctx.q2.x, ctx.q3.x)),
                    std::max(std::max(ctx.q0.y, ctx.q1.y), std::max(ctx.q2.y, ctx.q3.y))
                };
            }

            if (index->world_blas_root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
                index->traverse_bvh_marquee(
                    index->world_blas_root, ctx.rmin, ctx.rmax, ctx,
                    query->filter_mask, false, identity_affine(), 0U, matches);
            }

            for (const auto& grp : index->groups) {
                const std::uint32_t f = grp.instance.flags;
                if ((f & PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE) == 0U ||
                    (f & (PROGPU_NATIVE_SPATIAL_GROUP_FLAG_HIDDEN | PROGPU_NATIVE_SPATIAL_GROUP_FLAG_NON_PICKABLE)) != 0U ||
                    grp.instance.blas_root == PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
                    continue;
                }
                if (!rect_intersects_rect(
                        ctx.rmin, ctx.rmax,
                        {grp.instance.world_min_x, grp.instance.world_min_y},
                        {grp.instance.world_max_x, grp.instance.world_max_y})) {
                    continue;
                }
                const progpu_native_affine_2d inv = group_inv_affine(grp.instance);
                Vec2 local_min{};
                Vec2 local_max{};
                transform_bounds(inv, ctx.rmin, ctx.rmax, local_min, local_max);
                index->traverse_bvh_marquee(
                    grp.instance.blas_root, local_min, local_max, ctx,
                    query->filter_mask, true, grp.fwd_transform, grp.instance.z_order, matches);
            }
            total = static_cast<std::uint32_t>(matches.size());
        }

        std::sort(matches.begin(), matches.end(), compare_hits_descending);
        const std::uint32_t written = std::min(static_cast<std::uint32_t>(matches.size()), result_capacity);
        for (std::uint32_t i = 0U; i < written; ++i) {
            out_results[i] = matches[i];
        }
        if (out_written_count != nullptr) {
            *out_written_count = written;
        }
        if (out_total_matches != nullptr) {
            *out_total_matches = total;
        }
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_query_radius(
    const progpu_native_spatial_index* index,
    const progpu_native_spatial_radius_query_desc* query,
    progpu_native_spatial_hit_result* out_nearest_hit) {
    if (index == nullptr || query == nullptr || out_nearest_hit == nullptr ||
        query->struct_size != sizeof(progpu_native_spatial_radius_query_desc)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!is_finite_float(query->x) || !is_finite_float(query->y) ||
        !is_finite_float(query->radius) || query->radius < 0.0F ||
        (query->use_inv_camera != 0U && !is_finite_affine(query->inv_camera))) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    try {
        std::shared_lock lock(index->mutex);
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
        progpu_native_spatial_hit_result gpu_hit = make_miss_result();
        if (index->gpu_query_radius_locked(*query, gpu_hit)) {
            *out_nearest_hit = (gpu_hit.hit != 0U) ? gpu_hit : make_miss_result();
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }
#endif
        Vec2 world_pt{query->x, query->y};
        float world_radius = query->radius;
        if (query->use_inv_camera != 0U) {
            world_pt = transform_point(world_pt, query->inv_camera);
            world_radius *= affine_max_scale(query->inv_camera);
        }

        progpu_native_spatial_hit_result best = make_miss_result();
        best.distance = world_radius;

        if (index->world_blas_root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
            index->traverse_bvh_radius(
                index->world_blas_root, world_pt, world_pt, world_radius,
                query->filter_mask, false, identity_affine(), 0U, best);
        }

        for (const auto& grp : index->groups) {
            const std::uint32_t f = grp.instance.flags;
            if ((f & PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE) == 0U ||
                (f & (PROGPU_NATIVE_SPATIAL_GROUP_FLAG_HIDDEN | PROGPU_NATIVE_SPATIAL_GROUP_FLAG_NON_PICKABLE)) != 0U ||
                grp.instance.blas_root == PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
                continue;
            }
            const float gd2 = point_to_aabb_dist_sq(
                world_pt,
                {grp.instance.world_min_x, grp.instance.world_min_y},
                {grp.instance.world_max_x, grp.instance.world_max_y});
            if (gd2 > best.distance * best.distance) {
                continue;
            }
            const progpu_native_affine_2d inv = group_inv_affine(grp.instance);
            const Vec2 local_pt = transform_point(world_pt, inv);
            const float local_radius = best.distance * affine_max_scale(inv);
            index->traverse_bvh_radius(
                grp.instance.blas_root, local_pt, world_pt, local_radius,
                query->filter_mask, true, grp.fwd_transform, grp.instance.z_order, best);
        }

        if (best.hit == 0U) {
            best = make_miss_result();
        }
        *out_nearest_hit = best;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_get_stats(
    const progpu_native_spatial_index* index,
    progpu_native_spatial_index_stats* out_stats) {
    if (index == nullptr || out_stats == nullptr ||
        out_stats->struct_size != sizeof(progpu_native_spatial_index_stats)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        std::shared_lock lock(index->mutex);
        out_stats->entity_count = static_cast<std::uint32_t>(index->entities.size());
        out_stats->segment_count = static_cast<std::uint32_t>(index->segments.size());
        out_stats->bvh_node_count = static_cast<std::uint32_t>(index->bvh_nodes.size());
        out_stats->group_count = static_cast<std::uint32_t>(index->groups.size());
        out_stats->grid_width = index->grid_width;
        out_stats->grid_height = index->grid_height;
        out_stats->grid_entry_count = static_cast<std::uint32_t>(index->grid_cell_entries.size());
        out_stats->grid_overflow_count = index->grid_overflow_count;
#if defined(PROGPU_NATIVE_SPATIAL_HAS_WEBGPU)
        out_stats->backend_kind =
            (index->gpu.ready && index->engine != nullptr && !index->engine->device_lost)
                ? static_cast<std::uint32_t>(PROGPU_NATIVE_SPATIAL_BACKEND_GPU_COMPUTE)
                : static_cast<std::uint32_t>(PROGPU_NATIVE_SPATIAL_BACKEND_CPU);
#else
        out_stats->backend_kind = static_cast<std::uint32_t>(PROGPU_NATIVE_SPATIAL_BACKEND_CPU);
#endif
        out_stats->blas_generation = index->blas_generation;
        out_stats->tlas_generation = index->tlas_generation;
        out_stats->scene_min_x = index->scene_min.x;
        out_stats->scene_min_y = index->scene_min.y;
        out_stats->scene_max_x = index->scene_max.x;
        out_stats->scene_max_y = index->scene_max.y;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (...) {
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
}

PROGPU_NATIVE_EXPORT uint32_t progpu_native_spatial_index_get_wgsl_entry_point_count(void) {
    return static_cast<std::uint32_t>(kWgslEntryPoints.size());
}

PROGPU_NATIVE_EXPORT const char* progpu_native_spatial_index_get_wgsl_entry_point(
    uint32_t index) {
    if (index >= kWgslEntryPoints.size()) {
        return nullptr;
    }
    return kWgslEntryPoints[index];
}

} // extern "C"
