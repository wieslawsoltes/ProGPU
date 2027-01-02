#include "progpu_native_spatial_index.h"

#if defined(__has_include)
#  if __has_include("GpuSpatialIndexWgsl.generated.hpp")
#    include "GpuSpatialIndexWgsl.generated.hpp"
#    define PROGPU_NATIVE_SPATIAL_HAS_EMBEDDED_WGSL 1
#  endif
#endif

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <mutex>
#include <new>
#include <shared_mutex>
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

constexpr std::array<const char*, 8U> kWgslEntryPoints{{
    "cs_compute_morton",
    "cs_refit_bvh_leaves",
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

inline Vec2 transform_point(Vec2 p, const progpu_native_affine_2d& a) noexcept {
    return {
        p.x * a.m11 + p.y * a.m21 + a.m31,
        p.x * a.m12 + p.y * a.m22 + a.m32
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

inline float affine_max_scale(const progpu_native_affine_2d& a) noexcept {
    const float sx = std::sqrt(a.m11 * a.m11 + a.m12 * a.m12);
    const float sy = std::sqrt(a.m21 * a.m21 + a.m22 * a.m22);
    return std::max(std::max(sx, sy), 1e-6F);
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
    return {proj, dx * dx + dy * dy, false};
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
    return {best_pt, best_d2, false};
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
        ClosestPoint best{p0, (pt.x - p0.x) * (pt.x - p0.x) + (pt.y - p0.y) * (pt.y - p0.y), false};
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
    ClosestPoint best{prev, (pt.x - prev.x) * (pt.x - prev.x) + (pt.y - prev.y) * (pt.y - prev.y), false};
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
        const float b = 3.0F * c0 - 6.0F * c1 + 3.0F * c2;
        const float c = -3.0F * c0 + 3.0F * c1;
        const float qa = 3.0F * a;
        const float qb = 2.0F * b;
        const float qc = c;
        std::array<float, 2U> roots{};
        std::size_t count = 0U;
        if (std::abs(qa) < 1e-10F) {
            if (std::abs(qb) > 1e-10F) {
                roots[count++] = -qc / qb;
            }
        } else {
            const float disc = qb * qb - 4.0F * qa * qc;
            if (disc >= 0.0F) {
                const float s = std::sqrt(disc);
                roots[count++] = (-qb - s) / (2.0F * qa);
                roots[count++] = (-qb + s) / (2.0F * qa);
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

bool segment_matches_marquee(
    const progpu_native_spatial_segment& seg,
    float hw,
    bool has_to_world,
    const progpu_native_affine_2d& to_world,
    Vec2 rmin,
    Vec2 rmax,
    std::uint32_t mode,
    std::uint32_t shape) noexcept {
    const auto xform = [&](Vec2 p) noexcept -> Vec2 {
        return has_to_world ? transform_point(p, to_world) : p;
    };

    const Vec2 p0_l{seg.p0_x, seg.p0_y};
    const Vec2 p1_l{seg.p1_x, seg.p1_y};
    if (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_LINE) {
        const Vec2 p0 = xform(p0_l);
        const Vec2 p1 = xform(p1_l);
        if (mode == PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW) {
            return shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE
                ? (point_in_ellipse(p0, rmin, rmax) && point_in_ellipse(p1, rmin, rmax))
                : (point_in_rect(p0, rmin, rmax) && point_in_rect(p1, rmin, rmax));
        }
        return shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE
            ? segment_intersects_ellipse(p0, p1, rmin, rmax, hw)
            : (segment_dist_sq_to_rect(p0, p1, rmin, rmax) <= hw * hw);
    }

    if (seg.segment_kind == PROGPU_NATIVE_SPATIAL_SEGMENT_CUBIC_BEZIER &&
        mode == PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW &&
        shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_RECT) {
        const Vec2 p0 = xform(p0_l);
        const Vec2 p1 = xform(p1_l);
        const Vec2 p2 = xform({seg.p2_x, seg.p2_y});
        const Vec2 p3 = xform({seg.p3_x, seg.p3_y});
        Vec2 cmin{};
        Vec2 cmax{};
        cubic_exact_bounds(p0, p1, p2, p3, cmin, cmax);
        return rect_contains_rect(rmin, rmax, cmin, cmax);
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

    Vec2 prev = eval_at(0.0F);
    if (mode == PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW) {
        const bool ok0 = shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE
            ? point_in_ellipse(prev, rmin, rmax)
            : point_in_rect(prev, rmin, rmax);
        if (!ok0) {
            return false;
        }
        for (std::uint32_t i = 1U; i <= kBezierSubdivisions; ++i) {
            const Vec2 curr = eval_at(static_cast<float>(i) / static_cast<float>(kBezierSubdivisions));
            const bool ok = shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE
                ? point_in_ellipse(curr, rmin, rmax)
                : point_in_rect(curr, rmin, rmax);
            if (!ok) {
                return false;
            }
        }
        return true;
    }

    for (std::uint32_t i = 1U; i <= kBezierSubdivisions; ++i) {
        const Vec2 curr = eval_at(static_cast<float>(i) / static_cast<float>(kBezierSubdivisions));
        const bool hits = shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE
            ? segment_intersects_ellipse(prev, curr, rmin, rmax, hw)
            : (segment_dist_sq_to_rect(prev, curr, rmin, rmax) <= hw * hw);
        if (hits) {
            return true;
        }
        prev = curr;
    }
    return false;
}

inline bool is_better_point_hit(
    const progpu_native_spatial_hit_result& cand,
    const progpu_native_spatial_hit_result& best) noexcept {
    if (best.hit == 0U) {
        return true;
    }
    if (cand.z_order != best.z_order) {
        return cand.z_order > best.z_order;
    }
    if (std::abs(cand.distance - best.distance) > 1e-5F) {
        return cand.distance < best.distance;
    }
    return cand.entity_id > best.entity_id;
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
    return a.entity_id > b.entity_id;
}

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

    std::uint32_t world_blas_root = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
    std::uint32_t grid_width = 0U;
    std::uint32_t grid_height = 0U;
    std::vector<std::uint32_t> grid_cell_offsets;
    std::vector<std::uint32_t> grid_cell_entries;
    std::uint32_t grid_overflow_count = 0U;

    Vec2 scene_min{};
    Vec2 scene_max{};
    std::uint64_t blas_generation = 0U;
    std::uint64_t tlas_generation = 0U;
    bool has_built_blas = false;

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
            if (grp.has_local_bounds) {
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

    void clear_tiled_grid() noexcept {
        grid_width = 0U;
        grid_height = 0U;
        grid_cell_offsets.clear();
        grid_cell_entries.clear();
        grid_overflow_count = 0U;
    }

    void build_tiled_csr_grid() {
        const std::size_t n = world_entity_indices.size();
        if (n == 0U) {
            clear_tiled_grid();
            return;
        }
        const float max_dim = static_cast<float>(std::clamp(max_grid_dimension, 1U, 256U));
        const float ext_x = std::max(scene_max.x - scene_min.x, 1e-6F);
        const float ext_y = std::max(scene_max.y - scene_min.y, 1e-6F);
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
            const std::uint32_t cx0 = clamp_cell((e.min_x - scene_min.x) * inv_x, gw);
            const std::uint32_t cy0 = clamp_cell((e.min_y - scene_min.y) * inv_y, gh);
            const std::uint32_t cx1 = clamp_cell((e.max_x - scene_min.x) * inv_x, gw);
            const std::uint32_t cy1 = clamp_cell((e.max_y - scene_min.y) * inv_y, gh);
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
            const std::uint32_t cx0 = clamp_cell((e.min_x - scene_min.x) * inv_x, gw);
            const std::uint32_t cy0 = clamp_cell((e.min_y - scene_min.y) * inv_y, gh);
            const std::uint32_t cx1 = clamp_cell((e.max_x - scene_min.x) * inv_x, gw);
            const std::uint32_t cy1 = clamp_cell((e.max_y - scene_min.y) * inv_y, gh);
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
        float pick_tolerance) const noexcept {
        const std::uint32_t kind = entity.kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_KIND_MASK;
        const Vec2 bmin{entity.min_x, entity.min_y};
        const Vec2 bmax{entity.max_x, entity.max_y};

        if ((entity.kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HAS_SEGMENTS) != 0U &&
            entity_idx < spans.size()) {
            const auto& span = spans[entity_idx];
            const std::size_t first = span.first_segment;
            const std::size_t end = std::min(first + static_cast<std::size_t>(span.segment_count), segments.size());
            if (first < end) {
                ClosestPoint best{pt, std::numeric_limits<float>::max(), false};
                for (std::size_t s = first; s < end; ++s) {
                    const auto& seg = segments[s];
                    const ClosestPoint info = closest_point_on_segment(pt, seg);
                    const float hw = std::max(span.stroke_half_width, seg.half_width) + pick_tolerance;
                    if (info.dist_sq < best.dist_sq) {
                        best.point = info.point;
                        best.dist_sq = info.dist_sq;
                        best.inside = info.dist_sq <= hw * hw;
                    }
                }
                return best;
            }
        }

        if (kind == PROGPU_NATIVE_SPATIAL_ENTITY_ELLIPSE) {
            const float cx = 0.5F * (bmin.x + bmax.x);
            const float cy = 0.5F * (bmin.y + bmax.y);
            const float rx = std::max(0.5F * (bmax.x - bmin.x), 1e-6F);
            const float ry = std::max(0.5F * (bmax.y - bmin.y), 1e-6F);
            const float nx = (pt.x - cx) / rx;
            const float ny = (pt.y - cy) / ry;
            const float norm_len = std::sqrt(nx * nx + ny * ny);
            if (norm_len <= 1.0F) {
                return {pt, 0.0F, true};
            }
            const Vec2 boundary{cx + (nx / norm_len) * rx, cy + (ny / norm_len) * ry};
            const float dx = pt.x - boundary.x;
            const float dy = pt.y - boundary.y;
            const float d2 = dx * dx + dy * dy;
            return {boundary, d2, d2 <= pick_tolerance * pick_tolerance};
        }

        if (kind == PROGPU_NATIVE_SPATIAL_ENTITY_POINT) {
            const Vec2 center{0.5F * (bmin.x + bmax.x), 0.5F * (bmin.y + bmax.y)};
            const float dx = pt.x - center.x;
            const float dy = pt.y - center.y;
            const float d2 = dx * dx + dy * dy;
            const float r = std::max(0.5F * std::max(bmax.x - bmin.x, bmax.y - bmin.y), pick_tolerance);
            return {center, d2, d2 <= r * r};
        }

        const Vec2 clamped{std::clamp(pt.x, bmin.x, bmax.x), std::clamp(pt.y, bmin.y, bmax.y)};
        const float dx = pt.x - clamped.x;
        const float dy = pt.y - clamped.y;
        const float d2 = dx * dx + dy * dy;
        return {clamped, d2, d2 <= pick_tolerance * pick_tolerance};
    }

    void test_point_entity(
        std::uint32_t eidx,
        Vec2 local_pt,
        float local_tol,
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
        const ClosestPoint info = eval_entity_closest(local_pt, eidx, entity, local_tol);
        if (!info.inside) {
            return;
        }
        Vec2 world_hit = info.point;
        float dist = std::sqrt(info.dist_sq);
        std::uint32_t eff_z = entity.z_order;
        if (has_group) {
            world_hit = transform_point(info.point, to_world);
            const Vec2 world_q = transform_point(local_pt, to_world);
            const float dx = world_q.x - world_hit.x;
            const float dy = world_q.y - world_hit.y;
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
        if (world_pt.x + world_tol < scene_min.x || world_pt.x - world_tol > scene_max.x ||
            world_pt.y + world_tol < scene_min.y || world_pt.y - world_tol > scene_max.y) {
            return;
        }
        const float ext_x = std::max(scene_max.x - scene_min.x, 1e-6F);
        const float ext_y = std::max(scene_max.y - scene_min.y, 1e-6F);
        const float inv_x = static_cast<float>(grid_width) / ext_x;
        const float inv_y = static_cast<float>(grid_height) / ext_y;
        const auto clamp_cell = [](float coord, std::uint32_t dim) noexcept -> std::uint32_t {
            const float floored = std::floor(coord);
            if (floored <= 0.0F) {
                return 0U;
            }
            return static_cast<std::uint32_t>(std::min(floored, static_cast<float>(dim - 1U)));
        };
        const std::uint32_t cx0 = clamp_cell((world_pt.x - world_tol - scene_min.x) * inv_x, grid_width);
        const std::uint32_t cy0 = clamp_cell((world_pt.y - world_tol - scene_min.y) * inv_y, grid_height);
        const std::uint32_t cx1 = clamp_cell((world_pt.x + world_tol - scene_min.x) * inv_x, grid_width);
        const std::uint32_t cy1 = clamp_cell((world_pt.y + world_tol - scene_min.y) * inv_y, grid_height);

        const progpu_native_affine_2d id = identity_affine();
        for (std::uint32_t cy = cy0; cy <= cy1; ++cy) {
            const std::size_t row = static_cast<std::size_t>(cy) * grid_width;
            for (std::uint32_t cx = cx0; cx <= cx1; ++cx) {
                const std::size_t cell = row + cx;
                const std::uint32_t start = grid_cell_offsets[cell];
                const std::uint32_t end = grid_cell_offsets[cell + 1U];
                for (std::uint32_t c = start; c < end; ++c) {
                    test_point_entity(grid_cell_entries[c], world_pt, world_tol, filter_mask, false, id, 0U, best, nullptr);
                }
            }
        }
        const std::size_t overflow_bucket = static_cast<std::size_t>(grid_width) * grid_height;
        const std::uint32_t ov_start = grid_cell_offsets[overflow_bucket];
        const std::uint32_t ov_end = grid_cell_offsets[overflow_bucket + 1U];
        for (std::uint32_t c = ov_start; c < ov_end; ++c) {
            test_point_entity(grid_cell_entries[c], world_pt, world_tol, filter_mask, false, id, 0U, best, nullptr);
        }
    }

    void traverse_bvh_point(
        std::uint32_t root,
        Vec2 local_pt,
        float local_tol,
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
                    test_point_entity(sorted_entity_indices[slot], local_pt, local_tol, filter_mask, has_group, to_world, group_z, best, all_hits);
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
        Vec2 emin,
        Vec2 emax,
        bool has_to_world,
        const progpu_native_affine_2d& to_world,
        Vec2 rmin,
        Vec2 rmax,
        std::uint32_t mode,
        std::uint32_t shape) const noexcept {
        if ((entity.kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HAS_SEGMENTS) != 0U &&
            entity_idx < spans.size()) {
            const auto& span = spans[entity_idx];
            const std::size_t first = span.first_segment;
            const std::size_t end = std::min(first + static_cast<std::size_t>(span.segment_count), segments.size());
            if (first < end) {
                if (mode == PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW) {
                    for (std::size_t s = first; s < end; ++s) {
                        const auto& seg = segments[s];
                        const float hw = std::max(span.stroke_half_width, seg.half_width);
                        if (!segment_matches_marquee(seg, hw, has_to_world, to_world, rmin, rmax, mode, shape)) {
                            return false;
                        }
                    }
                    return true;
                }
                for (std::size_t s = first; s < end; ++s) {
                    const auto& seg = segments[s];
                    const float hw = std::max(span.stroke_half_width, seg.half_width);
                    if (segment_matches_marquee(seg, hw, has_to_world, to_world, rmin, rmax, mode, shape)) {
                        return true;
                    }
                }
                return false;
            }
        }

        const std::uint32_t kind = entity.kind_flags & PROGPU_NATIVE_SPATIAL_ENTITY_KIND_MASK;
        if (mode == PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW) {
            if (shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE) {
                return point_in_ellipse({emin.x, emin.y}, rmin, rmax) &&
                       point_in_ellipse({emax.x, emin.y}, rmin, rmax) &&
                       point_in_ellipse({emax.x, emax.y}, rmin, rmax) &&
                       point_in_ellipse({emin.x, emax.y}, rmin, rmax);
            }
            return rect_contains_rect(rmin, rmax, emin, emax);
        }
        if (shape == PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE) {
            return rect_intersects_ellipse(emin, emax, rmin, rmax);
        }
        if (kind == PROGPU_NATIVE_SPATIAL_ENTITY_ELLIPSE && !has_to_world) {
            return rect_intersects_ellipse(rmin, rmax, emin, emax);
        }
        return true;
    }

    void traverse_bvh_marquee(
        std::uint32_t root,
        Vec2 local_min,
        Vec2 local_max,
        Vec2 world_min,
        Vec2 world_max,
        std::uint32_t mode,
        std::uint32_t shape,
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
                    Vec2 emin{entity.min_x, entity.min_y};
                    Vec2 emax{entity.max_x, entity.max_y};
                    std::uint32_t eff_z = entity.z_order;
                    if (has_group) {
                        transform_bounds(to_world, emin, emax, emin, emax);
                        eff_z = std::max(entity.z_order, group_z);
                    }
                    if (!rect_intersects_rect(world_min, world_max, emin, emax)) {
                        continue;
                    }
                    if (entity_matches_marquee(eidx, entity, emin, emax, has_group, to_world, world_min, world_max, mode, shape)) {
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
                    const ClosestPoint info = eval_entity_closest(local_pt, eidx, entity, 0.0F);
                    Vec2 wh = info.point;
                    float dist = std::sqrt(info.dist_sq);
                    if (has_group) {
                        wh = transform_point(info.point, to_world);
                        const float dx = world_pt.x - wh.x;
                        const float dy = world_pt.y - wh.y;
                        dist = std::sqrt(dx * dx + dy * dy);
                    }
                    if (dist <= best.distance) {
                        const bool better = (best.hit == 0U) ||
                            (dist < best.distance - 1e-5F) ||
                            (std::abs(dist - best.distance) <= 1e-5F &&
                             (entity.z_order > best.z_order ||
                              (entity.z_order == best.z_order && entity.entity_id > best.entity_id)));
                        if (better) {
                            best.hit = 1U;
                            best.entity_id = entity.entity_id;
                            best.owner_id = entity.owner_id;
                            best.entity_index = eidx;
                            best.z_order = entity.z_order;
                            best.distance = dist;
                            best.hit_x = wh.x;
                            best.hit_y = wh.y;
                        }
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

    progpu_native_spatial_hit_result query_point_top_locked(
        const progpu_native_spatial_point_query_desc& q) const {
        if (!is_finite_float(q.x) || !is_finite_float(q.y) || !is_finite_float(q.pick_tolerance)) {
            return make_miss_result();
        }
        Vec2 world_pt{q.x, q.y};
        float world_tol = std::max(0.0F, q.pick_tolerance);
        if (q.use_inv_camera != 0U) {
            if (!is_finite_affine(q.inv_camera)) {
                return make_miss_result();
            }
            world_pt = transform_point(world_pt, q.inv_camera);
            world_tol *= affine_max_scale(q.inv_camera);
        }

        progpu_native_spatial_hit_result best = make_miss_result();
        if (grid_width > 0U && grid_height > 0U && !grid_cell_offsets.empty()) {
            query_point_tiled_grid(world_pt, world_tol, q.filter_mask, best);
        } else if (world_blas_root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
            traverse_bvh_point(world_blas_root, world_pt, world_tol, q.filter_mask, false, identity_affine(), 0U, best, nullptr);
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
            traverse_bvh_point(grp.instance.blas_root, local_pt, local_tol, q.filter_mask, true, grp.fwd_transform, grp.instance.z_order, best, nullptr);
        }
        return best;
    }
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
        std::unique_lock lock(index->mutex);
        index->entities.assign(entities, entities + entity_count);
        for (auto& e : index->entities) {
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
        index->spans.assign(spans, spans + span_count);
        index->segments.assign(segments, segments + segment_count);
        index->has_built_blas = false;
        for (auto& grp : index->groups) {
            grp.blas_built = false;
            grp.instance.blas_root = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
            grp.instance.blas_node_count = 0U;
        }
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
    if (!is_finite_affine(group_desc->world_transform)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    progpu_native_affine_2d inv{};
    if (group_desc->has_explicit_inv_transform != 0U) {
        if (!is_finite_affine(group_desc->inv_transform)) {
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        }
        inv = group_desc->inv_transform;
    } else if (!invert_affine(group_desc->world_transform, inv)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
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
                ++index->tlas_generation;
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
        ++index->tlas_generation;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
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
    const bool refit_only = (build_flags & PROGPU_NATIVE_SPATIAL_BUILD_REFIT_ONLY) != 0U;
    const bool enable_tiled_grid = (build_flags & PROGPU_NATIVE_SPATIAL_BUILD_ENABLE_TILED_GRID) != 0U ||
                                   build_flags == PROGPU_NATIVE_SPATIAL_BUILD_FULL;

    try {
        std::unique_lock lock(index->mutex);
        if (index->entities.empty()) {
            index->bvh_nodes.clear();
            index->sorted_entity_indices.clear();
            index->world_entity_indices.clear();
            index->world_blas_root = PROGPU_NATIVE_SPATIAL_INVALID_INDEX;
            index->clear_tiled_grid();
            index->scene_min = {0.0F, 0.0F};
            index->scene_max = {0.0F, 0.0F};
            index->has_built_blas = true;
            ++index->blas_generation;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }

        bool all_groups_built = true;
        for (const auto& grp : index->groups) {
            if (!grp.blas_built) {
                all_groups_built = false;
                break;
            }
        }

        if (refit_only && index->has_built_blas && !index->bvh_nodes.empty() && all_groups_built) {
            index->refit_existing_bvh();
            index->refresh_group_world_bounds();
            index->recompute_scene_bounds();
            if (enable_tiled_grid) {
                index->build_tiled_csr_grid();
            } else {
                index->clear_tiled_grid();
            }
            ++index->blas_generation;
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

        index->recompute_scene_bounds();
        if (enable_tiled_grid) {
            index->build_tiled_csr_grid();
        } else {
            index->clear_tiled_grid();
        }
        index->has_built_blas = true;
        ++index->blas_generation;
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
        query->struct_size != sizeof(progpu_native_spatial_point_query_desc) ||
        (result_capacity != 0U && out_results == nullptr)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!is_finite_float(query->x) || !is_finite_float(query->y) || !is_finite_float(query->pick_tolerance) ||
        (query->use_inv_camera != 0U && !is_finite_affine(query->inv_camera))) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    try {
        std::shared_lock lock(index->mutex);
        if (result_capacity == 1U && out_total_matches == nullptr) {
            const auto top = index->query_point_top_locked(*query);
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
        float world_tol = std::max(0.0F, query->pick_tolerance);
        if (query->use_inv_camera != 0U) {
            world_pt = transform_point(world_pt, query->inv_camera);
            world_tol *= affine_max_scale(query->inv_camera);
        }

        std::vector<progpu_native_spatial_hit_result> hits;
        progpu_native_spatial_hit_result dummy = make_miss_result();
        if (index->world_blas_root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
            index->traverse_bvh_point(
                index->world_blas_root, world_pt, world_tol, query->filter_mask,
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
                grp.instance.blas_root, local_pt, local_tol, query->filter_mask,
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
    try {
        std::shared_lock lock(index->mutex);
        for (std::uint32_t i = 0U; i < query_count; ++i) {
            if (queries[i].struct_size != sizeof(progpu_native_spatial_point_query_desc)) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            out_top_hits[i] = index->query_point_top_locked(queries[i]);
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
        Vec2 qmin{std::min(query->min_x, query->max_x), std::min(query->min_y, query->max_y)};
        Vec2 qmax{std::max(query->min_x, query->max_x), std::max(query->min_y, query->max_y)};
        Vec2 rmin = qmin;
        Vec2 rmax = qmax;
        if (query->use_inv_camera != 0U) {
            transform_bounds(query->inv_camera, qmin, qmax, rmin, rmax);
        }

        std::vector<progpu_native_spatial_hit_result> matches;
        if (index->world_blas_root != PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
            index->traverse_bvh_marquee(
                index->world_blas_root, rmin, rmax, rmin, rmax,
                query->mode, query->shape, query->filter_mask,
                false, identity_affine(), 0U, matches);
        }

        for (const auto& grp : index->groups) {
            const std::uint32_t f = grp.instance.flags;
            if ((f & PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE) == 0U ||
                (f & (PROGPU_NATIVE_SPATIAL_GROUP_FLAG_HIDDEN | PROGPU_NATIVE_SPATIAL_GROUP_FLAG_NON_PICKABLE)) != 0U ||
                grp.instance.blas_root == PROGPU_NATIVE_SPATIAL_INVALID_INDEX) {
                continue;
            }
            if (!rect_intersects_rect(
                    rmin, rmax,
                    {grp.instance.world_min_x, grp.instance.world_min_y},
                    {grp.instance.world_max_x, grp.instance.world_max_y})) {
                continue;
            }
            const progpu_native_affine_2d inv = group_inv_affine(grp.instance);
            Vec2 local_min{};
            Vec2 local_max{};
            transform_bounds(inv, rmin, rmax, local_min, local_max);
            index->traverse_bvh_marquee(
                grp.instance.blas_root, local_min, local_max, rmin, rmax,
                query->mode, query->shape, query->filter_mask,
                true, grp.fwd_transform, grp.instance.z_order, matches);
        }

        std::sort(matches.begin(), matches.end(), compare_hits_descending);
        const auto total = static_cast<std::uint32_t>(matches.size());
        const std::uint32_t written = std::min(total, result_capacity);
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
                query->filter_mask, false, identity_affine(), best);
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
                query->filter_mask, true, grp.fwd_transform, best);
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
#if defined(PROGPU_NATIVE_SPATIAL_HAS_EMBEDDED_WGSL)
        out_stats->backend_kind = (index->engine != nullptr)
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
