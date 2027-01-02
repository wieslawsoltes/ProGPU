#include "progpu_native.h"
#include "progpu_native_sparse_strip.hpp"

#if !defined(PROGPU_NATIVE_DAWN_ABI)
#include <webgpu.h>
#include <wgpu.h>
#else
#define WGPU_SKIP_DECLARATIONS
#include <webgpu.h>
#include "progpu_native_dawn.h"
#endif

#include "progpu_webgpu_compat.hpp"
#include "SparseStripComputeWgsl.generated.hpp"
#include "SparseStripCompositeWgsl.generated.hpp"

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <new>
#include <thread>
#include <vector>

#if defined(__SSE2__) || defined(_M_X64) || (defined(_M_IX86_FP) && _M_IX86_FP >= 2)
#define PROGPU_SPARSE_SIMD_SSE2 1
#include <emmintrin.h>
#elif defined(__aarch64__) || defined(_M_ARM64)
#define PROGPU_SPARSE_SIMD_NEON 1
#include <arm_neon.h>
#endif

namespace progpu::native::sparse_strip {
namespace {

constexpr std::uint32_t kDefaultMaxFlatLines = 65536U;
constexpr std::uint32_t kDefaultMaxTileSegments = 65536U;
constexpr std::uint32_t kDefaultMaxActiveTiles = 65536U;
constexpr std::uint32_t kDefaultMaxActiveRows = 32768U;
constexpr std::uint32_t kDefaultMaxStrips = 65536U;
constexpr std::uint32_t kDefaultMaxAlphaCols = 262144U;

inline float clampf(float v, float lo, float hi) noexcept {
    return std::max(lo, std::min(hi, v));
}

inline std::uint8_t float_to_u8(float v) noexcept {
    return static_cast<std::uint8_t>(std::lround(clampf(v, 0.0F, 1.0F) * 255.0F));
}

inline std::uint32_t pack_premul_clear(const float clear_color[4]) noexcept {
    const float a = clampf(clear_color[3], 0.0F, 1.0F);
    const std::uint32_t r = float_to_u8(clear_color[0] * a);
    const std::uint32_t g = float_to_u8(clear_color[1] * a);
    const std::uint32_t b = float_to_u8(clear_color[2] * a);
    const std::uint32_t au = float_to_u8(a);
    return r | (g << 8U) | (b << 16U) | (au << 24U);
}

inline std::array<float, 2> transform_point(
    const float m[16],
    const float p[2],
    float dpi) noexcept {
    const float hx = m[0] * p[0] + m[4] * p[1] + m[12];
    const float hy = m[1] * p[0] + m[5] * p[1] + m[13];
    const float hw = m[3] * p[0] + m[7] * p[1] + m[15];
    const float w = std::fabs(hw) < 1.0e-5F ? 1.0e-5F : hw;
    return {(hx / w) * dpi, (hy / w) * dpi};
}

inline std::array<float, 2> eval_quad(
    const std::array<float, 2>& p0,
    const std::array<float, 2>& p1,
    const std::array<float, 2>& p2,
    float t) noexcept {
    const float omt = 1.0F - t;
    return {
        omt * omt * p0[0] + 2.0F * omt * t * p1[0] + t * t * p2[0],
        omt * omt * p0[1] + 2.0F * omt * t * p1[1] + t * t * p2[1],
    };
}

inline std::array<float, 2> eval_cubic(
    const std::array<float, 2>& p0,
    const std::array<float, 2>& p1,
    const std::array<float, 2>& p2,
    const std::array<float, 2>& p3,
    float t) noexcept {
    const float omt = 1.0F - t;
    const float omt2 = omt * omt;
    const float t2 = t * t;
    return {
        omt2 * omt * p0[0] + 3.0F * omt2 * t * p1[0] + 3.0F * omt * t2 * p2[0] + t2 * t * p3[0],
        omt2 * omt * p0[1] + 3.0F * omt2 * t * p1[1] + 3.0F * omt * t2 * p2[1] + t2 * t * p3[1],
    };
}

inline float length2(float x, float y) noexcept {
    return std::sqrt(x * x + y * y);
}

inline float coverage_from_winding(float w, std::uint32_t fill_rule) noexcept {
    if (fill_rule == PROGPU_NATIVE_SPARSE_FILL_EVENODD) {
        const float m = std::fabs(w - 2.0F * std::round(w * 0.5F));
        return clampf(m, 0.0F, 1.0F);
    }
    return clampf(std::fabs(w), 0.0F, 1.0F);
}

inline std::uint32_t pack_cov4(const float cov[4]) noexcept {
    const std::uint32_t b0 = float_to_u8(cov[0]);
    const std::uint32_t b1 = float_to_u8(cov[1]);
    const std::uint32_t b2 = float_to_u8(cov[2]);
    const std::uint32_t b3 = float_to_u8(cov[3]);
    return b0 | (b1 << 8U) | (b2 << 16U) | (b3 << 24U);
}

inline void emit_flat_line_cpu(
    std::array<float, 2> a,
    std::array<float, 2> b,
    std::uint32_t path_index,
    const float clip_rect[4],
    std::uint32_t vp_w,
    std::uint32_t vp_h,
    std::vector<FlatLine>& out) {
    if (a[1] == b[1]) {
        return;
    }
    std::uint32_t dir_flag = 1U;
    if (a[1] > b[1]) {
        std::swap(a, b);
        dir_flag = 0U;
    }
    const float min_y = std::max(0.0F, clip_rect[1]);
    const float max_y = std::min(static_cast<float>(vp_h), clip_rect[3]);
    if (b[1] <= min_y || a[1] >= max_y || max_y <= min_y) {
        return;
    }
    const float dy_full = b[1] - a[1];
    if (dy_full < 1.0e-7F) {
        return;
    }
    if (a[1] < min_y) {
        const float t = (min_y - a[1]) / dy_full;
        a[0] = a[0] + (b[0] - a[0]) * t;
        a[1] = min_y;
    }
    if (b[1] > max_y) {
        const float t = (max_y - a[1]) / (b[1] - a[1]);
        b[0] = a[0] + (b[0] - a[0]) * t;
        b[1] = max_y;
    }
    const float f_vp_w = static_cast<float>(vp_w);
    if (std::min(a[0], b[0]) >= f_vp_w) {
        return;
    }
    if (std::max(a[0], b[0]) > f_vp_w) {
        const float t = (f_vp_w - a[0]) / (b[0] - a[0]);
        const float y_cross = a[1] + (b[1] - a[1]) * t;
        if (a[0] > f_vp_w) {
            a[0] = f_vp_w;
            a[1] = y_cross;
        } else {
            b[0] = f_vp_w;
            b[1] = y_cross;
        }
        if (b[1] <= a[1]) {
            return;
        }
    }
    if (std::max(a[0], b[0]) <= 0.0F) {
        out.push_back(FlatLine{{0.0F, a[1]}, {0.0F, b[1]}, path_index, dir_flag, 0U, 0U});
        return;
    }
    if (std::min(a[0], b[0]) < 0.0F) {
        const float t = (0.0F - a[0]) / (b[0] - a[0]);
        const float y_cross = a[1] + (b[1] - a[1]) * t;
        if (a[0] < 0.0F) {
            if (y_cross > a[1]) {
                out.push_back(FlatLine{{0.0F, a[1]}, {0.0F, y_cross}, path_index, dir_flag, 0U, 0U});
            }
            if (b[1] > y_cross) {
                out.push_back(FlatLine{{0.0F, y_cross}, {b[0], b[1]}, path_index, dir_flag, 0U, 0U});
            }
        } else {
            if (y_cross > a[1]) {
                out.push_back(FlatLine{{a[0], a[1]}, {0.0F, y_cross}, path_index, dir_flag, 0U, 0U});
            }
            if (b[1] > y_cross) {
                out.push_back(FlatLine{{0.0F, y_cross}, {0.0F, b[1]}, path_index, dir_flag, 0U, 0U});
            }
        }
        return;
    }
    if (b[1] <= a[1]) {
        return;
    }
    out.push_back(FlatLine{{a[0], a[1]}, {b[0], b[1]}, path_index, dir_flag, 0U, 0U});
}

void bin_flat_lines_cpu(
    const std::vector<FlatLine>& flat_lines,
    std::uint32_t tile_cols,
    std::uint32_t tile_rows,
    std::vector<TileSegment>& tile_segs,
    std::vector<TileSortEntry>& sort_entries) {
    if (tile_cols == 0U || tile_rows == 0U) {
        return;
    }
    auto emit_tile_seg = [&](
        std::uint32_t path_index,
        std::uint32_t tx,
        std::uint32_t ty,
        float ax, float ay, float bx, float by,
        std::uint32_t dir_flag) {
        if (by <= ay) {
            return;
        }
        const auto seg_idx = static_cast<std::uint32_t>(tile_segs.size());
        tile_segs.push_back(TileSegment{{ax, ay}, {bx, by}, dir_flag, 0U});
        sort_entries.push_back(TileSortEntry{path_index, (ty << 16U) | tx, seg_idx, 0U});
    };

    for (const FlatLine& fl : flat_lines) {
        const float x0 = fl.p0[0];
        const float y0 = fl.p0[1];
        const float x1 = fl.p1[0];
        const float y1 = fl.p1[1];
        if (y1 <= y0) {
            continue;
        }
        const std::uint32_t ty_min = std::min<std::uint32_t>(
            tile_rows - 1U,
            static_cast<std::uint32_t>(std::floor(std::max(y0, 0.0F) * 0.25F)));
        const std::uint32_t ty_max = std::min<std::uint32_t>(
            tile_rows - 1U,
            static_cast<std::uint32_t>(std::floor(std::max(y1 - 1.0e-5F, y0) * 0.25F)));
        const float inv_dy = 1.0F / (y1 - y0);

        for (std::uint32_t ty = ty_min; ty <= ty_max; ++ty) {
            const float row_y0 = static_cast<float>(ty * 4U);
            const float row_y1 = row_y0 + 4.0F;
            const float ya = std::max(y0, row_y0);
            const float yb = std::min(y1, row_y1);
            if (yb <= ya) {
                continue;
            }
            const float xa = x0 + (x1 - x0) * ((ya - y0) * inv_dy);
            const float xb = x0 + (x1 - x0) * ((yb - y0) * inv_dy);

            const float left_x = std::min(xa, xb);
            const float right_x = std::max(xa, xb);
            const std::uint32_t tx_min = std::min<std::uint32_t>(
                tile_cols - 1U,
                static_cast<std::uint32_t>(std::floor(std::max(left_x, 0.0F) * 0.25F)));
            const std::uint32_t tx_max = std::min<std::uint32_t>(
                tile_cols - 1U,
                static_cast<std::uint32_t>(std::floor(std::max(right_x - 1.0e-5F, left_x) * 0.25F)));

            if (tx_min == tx_max) {
                const float ox = static_cast<float>(tx_min * 4U);
                emit_tile_seg(
                    fl.path_index, tx_min, ty,
                    clampf(xa - ox, 0.0F, 4.0F), clampf(ya - row_y0, 0.0F, 4.0F),
                    clampf(xb - ox, 0.0F, 4.0F), clampf(yb - row_y0, 0.0F, 4.0F),
                    fl.dir_flag);
            } else {
                const float inv_dx = 1.0F / (xb - xa);
                for (std::uint32_t tx = tx_min; tx <= tx_max; ++tx) {
                    const float ox = static_cast<float>(tx * 4U);
                    const float tx_lo = ox;
                    const float tx_hi = ox + 4.0F;
                    const float cx0 = clampf(xa, tx_lo, tx_hi);
                    const float cx1 = clampf(xb, tx_lo, tx_hi);
                    if (cx0 == cx1) {
                        continue;
                    }
                    const float cy0 = ya + (cx0 - xa) * inv_dx * (yb - ya);
                    const float cy1 = ya + (cx1 - xa) * inv_dx * (yb - ya);
                    if (cy0 <= cy1) {
                        emit_tile_seg(
                            fl.path_index, tx, ty,
                            clampf(cx0 - ox, 0.0F, 4.0F), clampf(cy0 - row_y0, 0.0F, 4.0F),
                            clampf(cx1 - ox, 0.0F, 4.0F), clampf(cy1 - row_y0, 0.0F, 4.0F),
                            fl.dir_flag);
                    } else {
                        emit_tile_seg(
                            fl.path_index, tx, ty,
                            clampf(cx1 - ox, 0.0F, 4.0F), clampf(cy1 - row_y0, 0.0F, 4.0F),
                            clampf(cx0 - ox, 0.0F, 4.0F), clampf(cy0 - row_y0, 0.0F, 4.0F),
                            fl.dir_flag);
                    }
                }
            }
        }
    }
}

CpuStripBuildResult build_strips_cpu_impl(
    const progpu_native_sparse_strip_path_desc* paths,
    std::uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    std::uint32_t segment_count,
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale,
    bool use_simd) {
    CpuStripBuildResult result;
    if (paths == nullptr || segments == nullptr || path_count == 0U || segment_count == 0U ||
        width == 0U || height == 0U) {
        return result;
    }

    const std::uint32_t tile_cols = (width + 3U) / 4U;
    const std::uint32_t tile_rows = (height + 3U) / 4U;

    std::vector<FlatLine> flat_lines;
    flat_lines.reserve(static_cast<std::size_t>(segment_count) * 4U);

    for (std::uint32_t i = 0U; i < segment_count; ++i) {
        const auto& seg = segments[i];
        if (seg.path_index >= path_count) {
            continue;
        }
        const auto& path = paths[seg.path_index];
        const auto p0 = transform_point(path.transform, seg.p0, dpi_scale);
        const auto p1 = transform_point(path.transform, seg.p1, dpi_scale);

        if (seg.segment_type == PROGPU_NATIVE_SPARSE_SEG_LINE) {
            emit_flat_line_cpu(p0, p1, seg.path_index, path.clip_rect, width, height, flat_lines);
        } else if (seg.segment_type == PROGPU_NATIVE_SPARSE_SEG_QUAD) {
            const auto p2 = transform_point(path.transform, seg.p2, dpi_scale);
            const float d = length2(
                p0[0] - 2.0F * p1[0] + p2[0],
                p0[1] - 2.0F * p1[1] + p2[1]);
            const float est = std::ceil(std::sqrt((0.75F * d) / kFlattenTolerance));
            const std::uint32_t steps = std::clamp<std::uint32_t>(
                static_cast<std::uint32_t>(est), 1U, kMaxSubdiv);
            auto prev = p0;
            for (std::uint32_t s = 1U; s <= steps; ++s) {
                const float t = static_cast<float>(s) / static_cast<float>(steps);
                const auto cur = eval_quad(p0, p1, p2, t);
                emit_flat_line_cpu(prev, cur, seg.path_index, path.clip_rect, width, height, flat_lines);
                prev = cur;
            }
        } else {
            const auto p2 = transform_point(path.transform, seg.p2, dpi_scale);
            const auto p3 = transform_point(path.transform, seg.p3, dpi_scale);
            const float d1 = length2(
                p0[0] - 2.0F * p1[0] + p2[0],
                p0[1] - 2.0F * p1[1] + p2[1]);
            const float d2 = length2(
                p1[0] - 2.0F * p2[0] + p3[0],
                p1[1] - 2.0F * p2[1] + p3[1]);
            const float est = std::ceil(std::sqrt((1.5F * std::max(d1, d2)) / kFlattenTolerance));
            const std::uint32_t steps = std::clamp<std::uint32_t>(
                static_cast<std::uint32_t>(est), 1U, kMaxSubdiv);
            auto prev = p0;
            for (std::uint32_t s = 1U; s <= steps; ++s) {
                const float t = static_cast<float>(s) / static_cast<float>(steps);
                const auto cur = eval_cubic(p0, p1, p2, p3, t);
                emit_flat_line_cpu(prev, cur, seg.path_index, path.clip_rect, width, height, flat_lines);
                prev = cur;
            }
        }
    }

    result.counters.flat_line_count = static_cast<std::uint32_t>(flat_lines.size());
    std::vector<TileSegment> tile_segs;
    std::vector<TileSortEntry> sort_entries;
    tile_segs.reserve(flat_lines.size() * 2U);
    sort_entries.reserve(flat_lines.size() * 2U);
    bin_flat_lines_cpu(flat_lines, tile_cols, tile_rows, tile_segs, sort_entries);

    result.counters.tile_seg_count = static_cast<std::uint32_t>(tile_segs.size());
    if (sort_entries.empty()) {
        return result;
    }

    std::sort(sort_entries.begin(), sort_entries.end(),
        [](const TileSortEntry& a, const TileSortEntry& b) noexcept {
            if (a.path_index != b.path_index) {
                return a.path_index < b.path_index;
            }
            if (a.tile_xy != b.tile_xy) {
                return a.tile_xy < b.tile_xy;
            }
            return a.seg_index < b.seg_index;
        });

    std::vector<ActiveTile> active_tiles;
    std::vector<ActiveRow> active_rows;
    std::vector<std::array<std::array<float, 4>, 4>> tile_areas;

    std::size_t idx = 0U;
    while (idx < sort_entries.size()) {
        const auto p_idx = sort_entries[idx].path_index;
        const auto t_xy = sort_entries[idx].tile_xy;
        const std::size_t start = idx;
        while (idx < sort_entries.size() &&
               sort_entries[idx].path_index == p_idx &&
               sort_entries[idx].tile_xy == t_xy) {
            ++idx;
        }
        const std::uint32_t ty = t_xy >> 16U;
        if (active_rows.empty() ||
            active_rows.back().path_index != p_idx ||
            active_rows.back().tile_y != ty) {
            active_rows.push_back(ActiveRow{
                p_idx,
                ty,
                static_cast<std::uint32_t>(active_tiles.size()),
                static_cast<std::uint32_t>(active_tiles.size()) + 1U,
                0U, 0U, 0U, 0U});
        } else {
            active_rows.back().tile_end = static_cast<std::uint32_t>(active_tiles.size()) + 1U;
        }

        std::array<std::array<float, 4>, 4> area{};
        std::array<float, 4> row_delta{};

#if defined(PROGPU_SPARSE_SIMD_SSE2)
        if (use_simd) {
            const __m128 v_r0 = _mm_set_ps(3.0F, 2.0F, 1.0F, 0.0F);
            const __m128 v_r1 = _mm_set_ps(4.0F, 3.0F, 2.0F, 1.0F);
            const __m128 v_zero = _mm_setzero_ps();
            const __m128 v_one = _mm_set1_ps(1.0F);
            const __m128 v_half = _mm_set1_ps(0.5F);
            __m128 v_row_delta = _mm_setzero_ps();
            __m128 v_col_area[4] = {
                _mm_setzero_ps(), _mm_setzero_ps(), _mm_setzero_ps(), _mm_setzero_ps()};

            for (std::size_t s = start; s < idx; ++s) {
                const TileSegment& ts = tile_segs[sort_entries[s].seg_index];
                const float sign = ts.dir_flag != 0U ? 1.0F : -1.0F;
                const float dy_total = ts.p1[1] - ts.p0[1];
                if (dy_total < 1.0e-7F) {
                    continue;
                }
                const __m128 v_sign = _mm_set1_ps(sign);
                const __m128 v_p0x = _mm_set1_ps(ts.p0[0]);
                const __m128 v_p0y = _mm_set1_ps(ts.p0[1]);
                const __m128 v_p1y = _mm_set1_ps(ts.p1[1]);
                const __m128 v_inv_dy = _mm_set1_ps(1.0F / dy_total);
                const __m128 v_dx_total = _mm_set1_ps(ts.p1[0] - ts.p0[0]);

                const __m128 v_y0 = _mm_max_ps(v_p0y, v_r0);
                const __m128 v_y1 = _mm_min_ps(v_p1y, v_r1);
                const __m128 v_dy = _mm_max_ps(_mm_sub_ps(v_y1, v_y0), v_zero);
                const __m128 v_t0 = _mm_mul_ps(_mm_sub_ps(v_y0, v_p0y), v_inv_dy);
                const __m128 v_t1 = _mm_mul_ps(_mm_sub_ps(v_y1, v_p0y), v_inv_dy);
                const __m128 v_x0 = _mm_add_ps(v_p0x, _mm_mul_ps(v_dx_total, v_t0));
                const __m128 v_x1 = _mm_add_ps(v_p0x, _mm_mul_ps(v_dx_total, v_t1));
                const __m128 v_sdy = _mm_mul_ps(v_sign, v_dy);
                v_row_delta = _mm_add_ps(v_row_delta, v_sdy);

                const __m128 v_xmin = _mm_min_ps(v_x0, v_x1);
                const __m128 v_xmax = _mm_max_ps(v_x0, v_x1);
                const __m128 v_span = _mm_sub_ps(v_xmax, v_xmin);
                const __m128 v_eps = _mm_set1_ps(1.0e-6F);
                const __m128 v_safe_span = _mm_max_ps(v_span, v_eps);
                const __m128 v_inv_dx = _mm_div_ps(v_one, v_safe_span);
                const __m128 v_is_vert = _mm_cmplt_ps(v_span, v_eps);

                for (int c = 0; c < 4; ++c) {
                    const __m128 v_cl = _mm_set1_ps(static_cast<float>(c));
                    const __m128 v_cr = _mm_set1_ps(static_cast<float>(c + 1));
                    // Vertical / near-vertical contribution: sdy * clamp(cr - xmin, 0, 1)
                    const __m128 v_vert_cov = _mm_min_ps(_mm_max_ps(_mm_sub_ps(v_cr, v_xmin), v_zero), v_one);
                    const __m128 v_vert_area = _mm_mul_ps(v_sdy, v_vert_cov);

                    // General trapezoidal contribution
                    const __m128 v_u0 = _mm_min_ps(_mm_max_ps(_mm_mul_ps(_mm_sub_ps(v_cl, v_xmin), v_inv_dx), v_zero), v_one);
                    const __m128 v_u1 = _mm_min_ps(_mm_max_ps(_mm_mul_ps(_mm_sub_ps(v_cr, v_xmin), v_inv_dx), v_zero), v_one);
                    const __m128 v_sub_dy = _mm_mul_ps(_mm_sub_ps(v_u1, v_u0), v_dy);
                    const __m128 v_mid_x = _mm_add_ps(
                        v_xmin,
                        _mm_mul_ps(_mm_mul_ps(v_span, v_half), _mm_add_ps(v_u0, v_u1)));
                    const __m128 v_trap = _mm_mul_ps(v_sub_dy, _mm_sub_ps(v_cr, v_mid_x));
                    const __m128 v_left_full = _mm_mul_ps(v_u0, v_dy);
                    const __m128 v_gen_area = _mm_mul_ps(v_sign, _mm_add_ps(v_trap, v_left_full));

                    // Select vertical when span < eps, else general
                    const __m128 v_contrib = _mm_or_ps(
                        _mm_and_ps(v_is_vert, v_vert_area),
                        _mm_andnot_ps(v_is_vert, v_gen_area));
                    v_col_area[c] = _mm_add_ps(v_col_area[c], v_contrib);
                }
            }

            alignas(16) float rd_arr[4];
            _mm_store_ps(rd_arr, v_row_delta);
            for (int r = 0; r < 4; ++r) {
                row_delta[static_cast<std::size_t>(r)] = rd_arr[r];
            }
            for (int c = 0; c < 4; ++c) {
                alignas(16) float col_arr[4];
                _mm_store_ps(col_arr, v_col_area[c]);
                for (int r = 0; r < 4; ++r) {
                    area[static_cast<std::size_t>(r)][static_cast<std::size_t>(c)] = col_arr[r];
                }
            }
        } else
#elif defined(PROGPU_SPARSE_SIMD_NEON)
        if (use_simd) {
            alignas(16) const float r0_init[4] = {0.0F, 1.0F, 2.0F, 3.0F};
            alignas(16) const float r1_init[4] = {1.0F, 2.0F, 3.0F, 4.0F};
            const float32x4_t v_r0 = vld1q_f32(r0_init);
            const float32x4_t v_r1 = vld1q_f32(r1_init);
            const float32x4_t v_zero = vdupq_n_f32(0.0F);
            const float32x4_t v_one = vdupq_n_f32(1.0F);
            const float32x4_t v_half = vdupq_n_f32(0.5F);
            const float32x4_t v_eps = vdupq_n_f32(1.0e-6F);
            float32x4_t v_row_delta = v_zero;
            float32x4_t v_col_area[4] = {v_zero, v_zero, v_zero, v_zero};

            for (std::size_t s = start; s < idx; ++s) {
                const TileSegment& ts = tile_segs[sort_entries[s].seg_index];
                const float sign = ts.dir_flag != 0U ? 1.0F : -1.0F;
                const float dy_total = ts.p1[1] - ts.p0[1];
                if (dy_total < 1.0e-7F) {
                    continue;
                }
                const float32x4_t v_sign = vdupq_n_f32(sign);
                const float32x4_t v_p0x = vdupq_n_f32(ts.p0[0]);
                const float32x4_t v_p0y = vdupq_n_f32(ts.p0[1]);
                const float32x4_t v_p1y = vdupq_n_f32(ts.p1[1]);
                const float32x4_t v_inv_dy = vdupq_n_f32(1.0F / dy_total);
                const float32x4_t v_dx_total = vdupq_n_f32(ts.p1[0] - ts.p0[0]);

                const float32x4_t v_y0 = vmaxq_f32(v_p0y, v_r0);
                const float32x4_t v_y1 = vminq_f32(v_p1y, v_r1);
                const float32x4_t v_dy = vmaxq_f32(vsubq_f32(v_y1, v_y0), v_zero);
                const float32x4_t v_t0 = vmulq_f32(vsubq_f32(v_y0, v_p0y), v_inv_dy);
                const float32x4_t v_t1 = vmulq_f32(vsubq_f32(v_y1, v_p0y), v_inv_dy);
                const float32x4_t v_x0 = vaddq_f32(v_p0x, vmulq_f32(v_dx_total, v_t0));
                const float32x4_t v_x1 = vaddq_f32(v_p0x, vmulq_f32(v_dx_total, v_t1));
                const float32x4_t v_sdy = vmulq_f32(v_sign, v_dy);
                v_row_delta = vaddq_f32(v_row_delta, v_sdy);

                const float32x4_t v_xmin = vminq_f32(v_x0, v_x1);
                const float32x4_t v_xmax = vmaxq_f32(v_x0, v_x1);
                const float32x4_t v_span = vsubq_f32(v_xmax, v_xmin);
                const float32x4_t v_safe_span = vmaxq_f32(v_span, v_eps);
                const float32x4_t v_inv_dx = vdivq_f32(v_one, v_safe_span);
                const uint32x4_t v_is_vert = vcltq_f32(v_span, v_eps);

                for (int c = 0; c < 4; ++c) {
                    const float32x4_t v_cl = vdupq_n_f32(static_cast<float>(c));
                    const float32x4_t v_cr = vdupq_n_f32(static_cast<float>(c + 1));
                    const float32x4_t v_vert_cov = vminq_f32(vmaxq_f32(vsubq_f32(v_cr, v_xmin), v_zero), v_one);
                    const float32x4_t v_vert_area = vmulq_f32(v_sdy, v_vert_cov);

                    const float32x4_t v_u0 = vminq_f32(vmaxq_f32(vmulq_f32(vsubq_f32(v_cl, v_xmin), v_inv_dx), v_zero), v_one);
                    const float32x4_t v_u1 = vminq_f32(vmaxq_f32(vmulq_f32(vsubq_f32(v_cr, v_xmin), v_inv_dx), v_zero), v_one);
                    const float32x4_t v_sub_dy = vmulq_f32(vsubq_f32(v_u1, v_u0), v_dy);
                    const float32x4_t v_mid_x = vaddq_f32(
                        v_xmin,
                        vmulq_f32(vmulq_f32(v_span, v_half), vaddq_f32(v_u0, v_u1)));
                    const float32x4_t v_trap = vmulq_f32(v_sub_dy, vsubq_f32(v_cr, v_mid_x));
                    const float32x4_t v_left_full = vmulq_f32(v_u0, v_dy);
                    const float32x4_t v_gen_area = vmulq_f32(v_sign, vaddq_f32(v_trap, v_left_full));

                    const float32x4_t v_contrib = vbslq_f32(v_is_vert, v_vert_area, v_gen_area);
                    v_col_area[c] = vaddq_f32(v_col_area[c], v_contrib);
                }
            }

            alignas(16) float rd_arr[4];
            vst1q_f32(rd_arr, v_row_delta);
            for (int r = 0; r < 4; ++r) {
                row_delta[static_cast<std::size_t>(r)] = rd_arr[r];
            }
            for (int c = 0; c < 4; ++c) {
                alignas(16) float col_arr[4];
                vst1q_f32(col_arr, v_col_area[c]);
                for (int r = 0; r < 4; ++r) {
                    area[static_cast<std::size_t>(r)][static_cast<std::size_t>(c)] = col_arr[r];
                }
            }
        } else
#else
        (void)use_simd;
#endif
        {
            for (std::size_t s = start; s < idx; ++s) {
                const TileSegment& ts = tile_segs[sort_entries[s].seg_index];
                const float sign = ts.dir_flag != 0U ? 1.0F : -1.0F;
                const float dy_total = ts.p1[1] - ts.p0[1];
                if (dy_total < 1.0e-7F) {
                    continue;
                }
                const float inv_dy = 1.0F / dy_total;
                const float dx_total = ts.p1[0] - ts.p0[0];
                for (std::size_t r = 0U; r < 4U; ++r) {
                    const float y0 = std::max(ts.p0[1], static_cast<float>(r));
                    const float y1 = std::min(ts.p1[1], static_cast<float>(r + 1U));
                    const float dy = y1 - y0;
                    if (dy <= 0.0F) {
                        continue;
                    }
                    const float t0 = (y0 - ts.p0[1]) * inv_dy;
                    const float t1 = (y1 - ts.p0[1]) * inv_dy;
                    const float x0 = ts.p0[0] + dx_total * t0;
                    const float x1 = ts.p0[0] + dx_total * t1;
                    const float signed_dy = sign * dy;
                    row_delta[r] += signed_dy;

                    const float x_min = std::min(x0, x1);
                    const float x_max = std::max(x0, x1);
                    for (std::size_t c = 0U; c < 4U; ++c) {
                        const float cl = static_cast<float>(c);
                        const float cr = cl + 1.0F;
                        if (x_min >= cr) {
                            continue;
                        }
                        if (x_max <= cl) {
                            area[r][c] += signed_dy;
                        } else if ((x_max - x_min) < 1.0e-6F) {
                            area[r][c] += signed_dy * clampf(cr - x_min, 0.0F, 1.0F);
                        } else {
                            const float inv_dx = 1.0F / (x_max - x_min);
                            const float u0 = clampf((cl - x_min) * inv_dx, 0.0F, 1.0F);
                            const float u1 = clampf((cr - x_min) * inv_dx, 0.0F, 1.0F);
                            const float sub_dy = (u1 - u0) * dy;
                            const float mid_x = x_min + (x_max - x_min) * 0.5F * (u0 + u1);
                            const float trap = sub_dy * (cr - mid_x);
                            const float left_full = u0 * dy;
                            area[r][c] += sign * (trap + left_full);
                        }
                    }
                }
            }
        }

        ActiveTile at{};
        at.path_index = p_idx;
        at.tile_xy = t_xy;
        at.seg_start = static_cast<std::uint32_t>(start);
        at.seg_end = static_cast<std::uint32_t>(idx);
        for (std::size_t r = 0U; r < 4U; ++r) {
            at.row_delta[r] = row_delta[r];
        }
        active_tiles.push_back(at);
        tile_areas.push_back(area);
    }

    result.counters.active_tile_count = static_cast<std::uint32_t>(active_tiles.size());
    result.counters.active_row_count = static_cast<std::uint32_t>(active_rows.size());

    for (const ActiveRow& row : active_rows) {
        const std::uint32_t fill_rule = paths[row.path_index].fill_rule;
        std::array<float, 4> backdrop{};
        std::uint32_t prev_tx = 0U;
        bool has_prev = false;
        bool in_edge = false;
        std::uint32_t edge_start_tx = 0U;
        std::uint32_t edge_tile_count = 0U;
        std::uint32_t edge_alpha_offset = 0U;

        auto flush_edge = [&]() {
            if (in_edge && edge_tile_count > 0U) {
                result.strips.push_back(SparseStrip{
                    row.path_index,
                    (row.tile_y << 16U) | edge_start_tx,
                    edge_tile_count,
                    edge_alpha_offset});
                in_edge = false;
                edge_tile_count = 0U;
            }
        };

        for (std::uint32_t ti = row.tile_start; ti < row.tile_end; ++ti) {
            const ActiveTile& t = active_tiles[ti];
            const std::uint32_t tx = t.tile_xy & 0xFFFFU;
            if (has_prev && tx > prev_tx + 1U) {
                flush_edge();
                const float cov[4] = {
                    coverage_from_winding(backdrop[0], fill_rule),
                    coverage_from_winding(backdrop[1], fill_rule),
                    coverage_from_winding(backdrop[2], fill_rule),
                    coverage_from_winding(backdrop[3], fill_rule),
                };
                const std::uint32_t packed = pack_cov4(cov);
                if (packed != 0U) {
                    result.strips.push_back(SparseStrip{
                        row.path_index,
                        (row.tile_y << 16U) | (prev_tx + 1U),
                        (tx - (prev_tx + 1U)) | kFlagSolidSpan,
                        packed});
                }
            }
            if (!in_edge) {
                in_edge = true;
                edge_start_tx = tx;
                edge_tile_count = 0U;
                edge_alpha_offset = static_cast<std::uint32_t>(result.alphas.size());
            }
            const auto& area = tile_areas[ti];
            for (std::size_t col = 0U; col < 4U; ++col) {
                const float cov[4] = {
                    coverage_from_winding(backdrop[0] + area[0][col], fill_rule),
                    coverage_from_winding(backdrop[1] + area[1][col], fill_rule),
                    coverage_from_winding(backdrop[2] + area[2][col], fill_rule),
                    coverage_from_winding(backdrop[3] + area[3][col], fill_rule),
                };
                result.alphas.push_back(pack_cov4(cov));
            }
            ++edge_tile_count;
            for (std::size_t r = 0U; r < 4U; ++r) {
                backdrop[r] += t.row_delta[r];
            }
            prev_tx = tx;
            has_prev = true;
        }
        flush_edge();
        if (has_prev && prev_tx + 1U < tile_cols) {
            const float cov[4] = {
                coverage_from_winding(backdrop[0], fill_rule),
                coverage_from_winding(backdrop[1], fill_rule),
                coverage_from_winding(backdrop[2], fill_rule),
                coverage_from_winding(backdrop[3], fill_rule),
            };
            const std::uint32_t packed = pack_cov4(cov);
            if (packed != 0U) {
                result.strips.push_back(SparseStrip{
                    row.path_index,
                    (row.tile_y << 16U) | (prev_tx + 1U),
                    (tile_cols - (prev_tx + 1U)) | kFlagSolidSpan,
                    packed});
            }
        }
    }

    result.counters.strip_count = static_cast<std::uint32_t>(result.strips.size());
    result.counters.alpha_col_count = static_cast<std::uint32_t>(result.alphas.size());
    return result;
}

std::array<float, 4> eval_gradient_cpu(
    const progpu_native_sparse_strip_path_desc& path,
    const progpu_native_sparse_strip_gradient_stop* stops,
    std::uint32_t stop_count,
    float t_raw) noexcept {
    if (stops == nullptr || path.stop_count == 0U || path.stop_offset >= stop_count) {
        return {path.color[0], path.color[1], path.color[2], path.color[3]};
    }
    const std::uint32_t spread = static_cast<std::uint32_t>(std::lround(path.paint_params1[0]));
    float t = t_raw;
    if (spread == 1U) {
        const float period = (t * 0.5F - std::floor(t * 0.5F)) * 2.0F;
        t = period > 1.0F ? 2.0F - period : period;
    } else if (spread == 2U) {
        t = t - std::floor(t);
    } else {
        t = clampf(t, 0.0F, 1.0F);
    }
    const std::uint32_t available = std::min(path.stop_count, stop_count - path.stop_offset);
    const auto& first = stops[path.stop_offset];
    if (t <= first.offset || available == 1U) {
        return {first.color[0], first.color[1], first.color[2], first.color[3]};
    }
    for (std::uint32_t i = 1U; i < available; ++i) {
        const auto& prev = stops[path.stop_offset + i - 1U];
        const auto& cur = stops[path.stop_offset + i];
        if (t <= cur.offset) {
            const float span = std::max(cur.offset - prev.offset, 1.0e-6F);
            const float u = clampf((t - prev.offset) / span, 0.0F, 1.0F);
            return {
                prev.color[0] + (cur.color[0] - prev.color[0]) * u,
                prev.color[1] + (cur.color[1] - prev.color[1]) * u,
                prev.color[2] + (cur.color[2] - prev.color[2]) * u,
                prev.color[3] + (cur.color[3] - prev.color[3]) * u,
            };
        }
    }
    const auto& last = stops[path.stop_offset + available - 1U];
    return {last.color[0], last.color[1], last.color[2], last.color[3]};
}

std::array<float, 4> eval_paint_cpu(
    const progpu_native_sparse_strip_path_desc& path,
    const progpu_native_sparse_strip_gradient_stop* stops,
    std::uint32_t stop_count,
    float px,
    float py,
    float dpi_scale) noexcept {
    if (path.paint_type == PROGPU_NATIVE_SPARSE_PAINT_SOLID) {
        return {path.color[0], path.color[1], path.color[2], path.color[3]};
    }
    const float dpi = std::max(dpi_scale, 1.0e-5F);
    const float lx = px / dpi;
    const float ly = py / dpi;
    if (path.paint_type == PROGPU_NATIVE_SPARSE_PAINT_LINEAR_GRADIENT) {
        const float ax = path.paint_params0[0];
        const float ay = path.paint_params0[1];
        const float abx = path.paint_params0[2] - ax;
        const float aby = path.paint_params0[3] - ay;
        const float denom = std::max(abx * abx + aby * aby, 1.0e-6F);
        const float t = ((lx - ax) * abx + (ly - ay) * aby) / denom;
        auto c = eval_gradient_cpu(path, stops, stop_count, t);
        c[3] *= path.paint_params1[3];
        return c;
    }
    if (path.paint_type == PROGPU_NATIVE_SPARSE_PAINT_RADIAL_GRADIENT) {
        const float cx = path.paint_params0[0];
        const float cy = path.paint_params0[1];
        const float radius = std::max(path.paint_params0[2], 1.0e-5F);
        const float t = length2(lx - cx, ly - cy) / radius;
        auto c = eval_gradient_cpu(path, stops, stop_count, t);
        c[3] *= path.paint_params1[3];
        return c;
    }
    return {path.color[0], path.color[1], path.color[2], path.color[3]};
}

inline std::uint32_t blend_src_over_pixel(
    std::uint32_t dst_word,
    const std::array<float, 4>& paint,
    float cov,
    bool use_simd) noexcept {
    const float src_a = paint[3] * cov;
#if defined(PROGPU_SPARSE_SIMD_SSE2)
    if (use_simd) {
        const __m128 v_src = _mm_set_ps(src_a, paint[2] * src_a, paint[1] * src_a, paint[0] * src_a);
        const __m128 v_dst = _mm_mul_ps(
            _mm_set_ps(
                static_cast<float>((dst_word >> 24U) & 255U),
                static_cast<float>((dst_word >> 16U) & 255U),
                static_cast<float>((dst_word >> 8U) & 255U),
                static_cast<float>(dst_word & 255U)),
            _mm_set1_ps(1.0F / 255.0F));
        const __m128 v_inv = _mm_set1_ps(1.0F - src_a);
        const __m128 v_res = _mm_add_ps(v_src, _mm_mul_ps(v_dst, v_inv));
        const __m128 v_clamped = _mm_min_ps(_mm_max_ps(v_res, _mm_setzero_ps()), _mm_set1_ps(1.0F));
        const __m128 v_scaled = _mm_mul_ps(v_clamped, _mm_set1_ps(255.0F));
        const __m128i v_int = _mm_cvtps_epi32(v_scaled);
        alignas(16) std::int32_t out[4];
        _mm_store_si128(reinterpret_cast<__m128i*>(out), v_int);
        return static_cast<std::uint32_t>(out[0]) |
               (static_cast<std::uint32_t>(out[1]) << 8U) |
               (static_cast<std::uint32_t>(out[2]) << 16U) |
               (static_cast<std::uint32_t>(out[3]) << 24U);
    }
#elif defined(PROGPU_SPARSE_SIMD_NEON)
    if (use_simd) {
        alignas(16) const float src_arr[4] = {paint[0] * src_a, paint[1] * src_a, paint[2] * src_a, src_a};
        alignas(16) const float dst_arr[4] = {
            static_cast<float>(dst_word & 255U),
            static_cast<float>((dst_word >> 8U) & 255U),
            static_cast<float>((dst_word >> 16U) & 255U),
            static_cast<float>((dst_word >> 24U) & 255U),
        };
        const float32x4_t v_src = vld1q_f32(src_arr);
        const float32x4_t v_dst = vmulq_f32(vld1q_f32(dst_arr), vdupq_n_f32(1.0F / 255.0F));
        const float32x4_t v_res = vaddq_f32(v_src, vmulq_f32(v_dst, vdupq_n_f32(1.0F - src_a)));
        const float32x4_t v_clamped = vminq_f32(vmaxq_f32(v_res, vdupq_n_f32(0.0F)), vdupq_n_f32(1.0F));
        alignas(16) float out[4];
        vst1q_f32(out, vmulq_f32(v_clamped, vdupq_n_f32(255.0F)));
        return static_cast<std::uint32_t>(std::lround(out[0])) |
               (static_cast<std::uint32_t>(std::lround(out[1])) << 8U) |
               (static_cast<std::uint32_t>(std::lround(out[2])) << 16U) |
               (static_cast<std::uint32_t>(std::lround(out[3])) << 24U);
    }
#else
    (void)use_simd;
#endif
    const float inv_a = 1.0F - src_a;
    const float dr = static_cast<float>(dst_word & 255U) * (1.0F / 255.0F);
    const float dg = static_cast<float>((dst_word >> 8U) & 255U) * (1.0F / 255.0F);
    const float db = static_cast<float>((dst_word >> 16U) & 255U) * (1.0F / 255.0F);
    const float da = static_cast<float>((dst_word >> 24U) & 255U) * (1.0F / 255.0F);
    const std::uint32_t rr = float_to_u8(paint[0] * src_a + dr * inv_a);
    const std::uint32_t rg = float_to_u8(paint[1] * src_a + dg * inv_a);
    const std::uint32_t rb = float_to_u8(paint[2] * src_a + db * inv_a);
    const std::uint32_t ra = float_to_u8(src_a + da * inv_a);
    return rr | (rg << 8U) | (rb << 16U) | (ra << 24U);
}

SparseCountersGpu composite_strips_cpu(
    const CpuStripBuildResult& built,
    const progpu_native_sparse_strip_path_desc* paths,
    std::uint32_t path_count,
    const progpu_native_sparse_strip_gradient_stop* stops,
    std::uint32_t stop_count,
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale,
    const float clear_color[4],
    std::uint32_t* out_rgba,
    bool use_simd) noexcept {
    const std::uint32_t clear_word = pack_premul_clear(clear_color);
    const std::size_t pixel_count = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
    std::fill_n(out_rgba, pixel_count, clear_word);

    for (const SparseStrip& strip : built.strips) {
        if (strip.path_index >= path_count) {
            continue;
        }
        const auto& path = paths[strip.path_index];
        const std::uint32_t tile_x = strip.tile_x_and_y & 0xFFFFU;
        const std::uint32_t tile_y = strip.tile_x_and_y >> 16U;
        const std::uint32_t tile_cnt = strip.tile_count_flags & 0xFFFFU;
        const bool is_solid = (strip.tile_count_flags & kFlagSolidSpan) != 0U;
        const std::uint32_t px_start = tile_x * 4U;
        const std::uint32_t px_end = std::min(width, px_start + tile_cnt * 4U);
        const std::uint32_t py_start = tile_y * 4U;
        const std::uint32_t py_end = std::min(height, py_start + 4U);

        for (std::uint32_t px = px_start; px < px_end; ++px) {
            const float fpx = static_cast<float>(px) + 0.5F;
            if (fpx < path.clip_rect[0] || fpx > path.clip_rect[2]) {
                continue;
            }
            std::uint32_t word = 0U;
            if (is_solid) {
                word = strip.alpha_or_offset;
            } else {
                const std::uint32_t col_idx = strip.alpha_or_offset + (px - px_start);
                if (col_idx < built.alphas.size()) {
                    word = built.alphas[col_idx];
                }
            }
            if (word == 0U) {
                continue;
            }
            for (std::uint32_t py = py_start; py < py_end; ++py) {
                const float fpy = static_cast<float>(py) + 0.5F;
                if (fpy < path.clip_rect[1] || fpy > path.clip_rect[3]) {
                    continue;
                }
                const std::uint32_t cov_byte = (word >> ((py - py_start) * 8U)) & 255U;
                if (cov_byte == 0U) {
                    continue;
                }
                const float cov = static_cast<float>(cov_byte) * (1.0F / 255.0F);
                const auto paint = eval_paint_cpu(path, stops, stop_count, fpx, fpy, dpi_scale);
                const std::size_t idx = static_cast<std::size_t>(py) * width + px;
                out_rgba[idx] = blend_src_over_pixel(out_rgba[idx], paint, cov, use_simd);
            }
        }
    }
    return built.counters;
}

// ---------------------------------------------------------------------------
// WebGPU GPU-Driven Sparse-Strip Engine (explicit BGLs, wgpu-native & Dawn)
// ---------------------------------------------------------------------------

struct ComputeStage {
    WGPUBindGroupLayout bgl0 = nullptr;
    WGPUBindGroupLayout bgl1 = nullptr;
    WGPUPipelineLayout pipeline_layout = nullptr;
    WGPUComputePipeline pipeline = nullptr;

    void release() noexcept {
        if (pipeline != nullptr) { wgpuComputePipelineRelease(pipeline); pipeline = nullptr; }
        if (pipeline_layout != nullptr) { wgpuPipelineLayoutRelease(pipeline_layout); pipeline_layout = nullptr; }
        if (bgl1 != nullptr) { wgpuBindGroupLayoutRelease(bgl1); bgl1 = nullptr; }
        if (bgl0 != nullptr) { wgpuBindGroupLayoutRelease(bgl0); bgl0 = nullptr; }
    }
};

WGPUBufferBindingType group0_binding_type(std::uint32_t binding) noexcept {
    switch (binding) {
        case 0U:
        case 8U:
            return WGPUBufferBindingType_Uniform;
        case 1U:
        case 2U:
        case 9U:
            return WGPUBufferBindingType_ReadOnlyStorage;
        default:
            return WGPUBufferBindingType_Storage;
    }
}

WGPUBufferBindingType group1_binding_type(std::uint32_t binding) noexcept {
    return (binding == 8U)
        ? WGPUBufferBindingType_ReadOnlyStorage
        : WGPUBufferBindingType_Storage;
}

bool init_compute_stage(
    WGPUDevice device,
    WGPUShaderModule shader,
    const char* entry_point,
    const std::vector<std::uint32_t>& g0_bindings,
    const std::vector<std::uint32_t>& g1_bindings,
    ComputeStage& out) noexcept {
    out.release();

    std::vector<WGPUBindGroupLayoutEntry> e0;
    e0.reserve(g0_bindings.size());
    for (std::uint32_t b : g0_bindings) {
        WGPUBindGroupLayoutEntry ent{};
        ent.binding = b;
        ent.visibility = WGPUShaderStage_Compute;
        ent.buffer.type = group0_binding_type(b);
        ent.buffer.hasDynamicOffset = (b == 8U) ? 1U : 0U;
        if (b == 8U) {
            ent.buffer.minBindingSize = 16U;
        }
        e0.push_back(ent);
    }
    WGPUBindGroupLayoutDescriptor bgl0_desc{};
    bgl0_desc.entryCount = e0.size();
    bgl0_desc.entries = e0.data();
    out.bgl0 = wgpuDeviceCreateBindGroupLayout(device, &bgl0_desc);
    if (out.bgl0 == nullptr) {
        out.release();
        return false;
    }

    WGPUBindGroupLayout layouts[2] = {out.bgl0, nullptr};
    std::size_t layout_count = 1U;
    if (!g1_bindings.empty()) {
        std::vector<WGPUBindGroupLayoutEntry> e1;
        e1.reserve(g1_bindings.size());
        for (std::uint32_t b : g1_bindings) {
            WGPUBindGroupLayoutEntry ent{};
            ent.binding = b;
            ent.visibility = WGPUShaderStage_Compute;
            ent.buffer.type = group1_binding_type(b);
            e1.push_back(ent);
        }
        WGPUBindGroupLayoutDescriptor bgl1_desc{};
        bgl1_desc.entryCount = e1.size();
        bgl1_desc.entries = e1.data();
        out.bgl1 = wgpuDeviceCreateBindGroupLayout(device, &bgl1_desc);
        if (out.bgl1 == nullptr) {
            out.release();
            return false;
        }
        layouts[1] = out.bgl1;
        layout_count = 2U;
    }

    WGPUPipelineLayoutDescriptor pl_desc{};
    pl_desc.bindGroupLayoutCount = layout_count;
    pl_desc.bindGroupLayouts = layouts;
    out.pipeline_layout = wgpuDeviceCreatePipelineLayout(device, &pl_desc);
    if (out.pipeline_layout == nullptr) {
        out.release();
        return false;
    }

    WGPUComputePipelineDescriptor cp_desc{};
    cp_desc.label = webgpu::string_view(entry_point);
    cp_desc.layout = out.pipeline_layout;
    cp_desc.compute.module = shader;
    cp_desc.compute.entryPoint = webgpu::string_view(entry_point);
    out.pipeline = wgpuDeviceCreateComputePipeline(device, &cp_desc);
    if (out.pipeline == nullptr) {
        out.release();
        return false;
    }
    return true;
}

#if defined(PROGPU_NATIVE_DAWN_ABI)
void sparse_map_complete(
    WGPUMapAsyncStatus status,
    WGPUStringView,
    void* userdata,
    void*) noexcept {
    auto* state = static_cast<webgpu::buffer_map_read_state*>(userdata);
    if (state != nullptr) {
        state->completion.store(
            status == WGPUMapAsyncStatus_Success
                ? webgpu::buffer_map_succeeded
                : webgpu::buffer_map_failed,
            std::memory_order_release);
        webgpu::release_buffer_map_read_state(state);
    }
}
#else
void sparse_map_complete(
    WGPUBufferMapAsyncStatus status,
    void* userdata) noexcept {
    auto* state = static_cast<webgpu::buffer_map_read_state*>(userdata);
    if (state != nullptr) {
        state->completion.store(
            status == WGPUBufferMapAsyncStatus_Success
                ? webgpu::buffer_map_succeeded
                : webgpu::buffer_map_failed,
            std::memory_order_release);
        webgpu::release_buffer_map_read_state(state);
    }
}
#endif

bool readback_buffer_sync(
    WGPUDevice device,
    WGPUBuffer readback,
    void* dst,
    std::uint64_t bytes) noexcept {
    auto* state = webgpu::create_buffer_map_read_state();
    if (state == nullptr) {
        return false;
    }
    webgpu::retain_buffer_map_read_state(state);
#if defined(PROGPU_NATIVE_DAWN_ABI)
    WGPUBufferMapCallbackInfo cb{};
    cb.mode = WGPUCallbackMode_AllowSpontaneous;
    cb.callback = sparse_map_complete;
    cb.userdata1 = state;
    (void)webgpu::buffer_map_async(readback, WGPUMapMode_Read, 0U, bytes, cb);
#else
    wgpuBufferMapAsync(readback, WGPUMapMode_Read, 0U, bytes, sparse_map_complete, state);
#endif
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(30);
    WGPUBufferMapState map_state = WGPUBufferMapState_Pending;
    while ((map_state = webgpu::poll_buffer_map(device, readback, *state)) ==
           WGPUBufferMapState_Pending) {
        if (std::chrono::steady_clock::now() >= deadline) {
            webgpu::release_buffer_map_read_state(state);
            return false;
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    webgpu::release_buffer_map_read_state(state);
    if (map_state != WGPUBufferMapState_Mapped) {
        return false;
    }
    const void* mapped = webgpu::buffer_get_const_mapped_range(readback, bytes);
    if (mapped == nullptr) {
        webgpu::buffer_unmap(readback);
        return false;
    }
    std::memcpy(dst, mapped, static_cast<std::size_t>(bytes));
    webgpu::buffer_unmap(readback);
    return true;
}

bool query_compute_supported(WGPUDevice device) noexcept {
    if (device == nullptr) {
        return false;
    }
#if defined(PROGPU_NATIVE_DAWN_ABI)
    WGPULimits limits = WGPU_LIMITS_INIT;
    if (wgpuDeviceGetLimits(device, &limits) != WGPUStatus_Success) {
        return false;
    }
#else
    WGPUSupportedLimits supported{};
    if (!wgpuDeviceGetLimits(device, &supported)) {
        return false;
    }
    const auto& limits = supported.limits;
#endif
    return limits.maxComputeWorkgroupSizeX >= 256U &&
           limits.maxComputeInvocationsPerWorkgroup >= 256U &&
           limits.maxStorageBuffersPerShaderStage >= 7U;
}

void build_sort_schedule(
    std::uint32_t max_sort_n,
    std::vector<SortStepSpec>& specs,
    std::vector<SortStepUniformAligned>& uniforms) {
    specs.clear();
    uniforms.clear();
    for (std::uint32_t k = 1024U; k <= max_sort_n; k <<= 1U) {
        for (std::uint32_t j = k >> 1U; j >= 512U; j >>= 1U) {
            specs.push_back(SortStepSpec{k, j, 0U, 0U});
            SortStepUniformAligned u{};
            u.stage_k = k;
            u.step_j = j;
            uniforms.push_back(u);
        }
        specs.push_back(SortStepSpec{k, 256U, 1U, 0U});
        SortStepUniformAligned u{};
        u.stage_k = k;
        u.step_j = 256U;
        uniforms.push_back(u);
    }
}

WGPUBuffer create_buf(
    WGPUDevice device,
    WGPUQueue queue,
    const char* label,
    std::uint64_t size,
    webgpu::buffer_usage_flags usage,
    const void* initial_data = nullptr,
    std::size_t initial_bytes = 0U) noexcept {
    WGPUBufferDescriptor desc{};
    desc.label = webgpu::string_view(label);
    desc.size = std::max<std::uint64_t>(size, 16U);
    desc.usage = usage | (initial_bytes != 0U
        ? static_cast<webgpu::buffer_usage_flags>(WGPUBufferUsage_CopyDst)
        : static_cast<webgpu::buffer_usage_flags>(0U));
    WGPUBuffer buf = wgpuDeviceCreateBuffer(device, &desc);
    if (buf != nullptr && initial_data != nullptr && initial_bytes != 0U) {
        wgpuQueueWriteBuffer(queue, buf, 0U, initial_data, initial_bytes);
    }
    return buf;
}

void release_buf(WGPUBuffer& buf) noexcept {
    if (buf != nullptr) {
        wgpuBufferDestroy(buf);
        wgpuBufferRelease(buf);
        buf = nullptr;
    }
}

struct CachedBuffer {
    WGPUBuffer buf = nullptr;
    std::uint64_t capacity = 0U;

    void release() noexcept {
        release_buf(buf);
        capacity = 0U;
    }

    bool ensure(
        WGPUDevice device,
        const char* label,
        std::uint64_t min_bytes,
        webgpu::buffer_usage_flags usage) noexcept {
        const std::uint64_t needed = std::max<std::uint64_t>(min_bytes, 16U);
        if (buf != nullptr && capacity >= needed) {
            return true;
        }
        release();
        WGPUBufferDescriptor desc{};
        desc.label = webgpu::string_view(label);
        desc.size = needed;
        desc.usage = usage;
        buf = wgpuDeviceCreateBuffer(device, &desc);
        if (buf == nullptr) {
            return false;
        }
        capacity = needed;
        return true;
    }

    bool ensure_and_write(
        WGPUDevice device,
        WGPUQueue queue,
        const char* label,
        std::uint64_t min_bytes,
        webgpu::buffer_usage_flags usage,
        const void* data,
        std::size_t write_bytes) noexcept {
        const webgpu::buffer_usage_flags full_usage =
            usage | static_cast<webgpu::buffer_usage_flags>(WGPUBufferUsage_CopyDst);
        if (!ensure(device, label, min_bytes, full_usage)) {
            return false;
        }
        if (data != nullptr && write_bytes != 0U) {
            wgpuQueueWriteBuffer(queue, buf, 0U, data, write_bytes);
        }
        return true;
    }
};

std::uint32_t next_power_of_two_min_512(std::uint32_t value) noexcept {
    std::uint32_t p = 512U;
    while (p < value && p < (1U << 21U)) {
        p <<= 1U;
    }
    return p;
}

}  // namespace

progpu_native_status resolve_execution_path(
    std::uint32_t preference,
    bool compute_supported,
    std::uint32_t* out_path) noexcept {
    if (out_path == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    switch (preference) {
        case PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO:
            *out_path = compute_supported
                ? PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE
                : PROGPU_NATIVE_COMPUTE_PATH_RASTER_SHADER;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        case PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE:
            if (!compute_supported) {
                return PROGPU_NATIVE_STATUS_UNSUPPORTED;
            }
            *out_path = PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        case PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_RASTER_SHADER:
            *out_path = PROGPU_NATIVE_COMPUTE_PATH_RASTER_SHADER;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        case PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_INTRINSIC_SIMD_CPU:
            *out_path = PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        case PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_SCALAR_CPU:
            *out_path = PROGPU_NATIVE_COMPUTE_PATH_SCALAR_CPU;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        case PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_GPU_ONLY:
            *out_path = compute_supported
                ? PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE
                : PROGPU_NATIVE_COMPUTE_PATH_RASTER_SHADER;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        default:
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
}

CpuStripBuildResult build_strips_scalar(
    const progpu_native_sparse_strip_path_desc* paths,
    std::uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    std::uint32_t segment_count,
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale) {
    return build_strips_cpu_impl(
        paths, path_count, segments, segment_count, width, height, dpi_scale, false);
}

CpuStripBuildResult build_strips_simd(
    const progpu_native_sparse_strip_path_desc* paths,
    std::uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    std::uint32_t segment_count,
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale) {
    return build_strips_cpu_impl(
        paths, path_count, segments, segment_count, width, height, dpi_scale, true);
}

SparseCountersGpu render_scalar(
    const progpu_native_sparse_strip_path_desc* paths,
    std::uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    std::uint32_t segment_count,
    const progpu_native_sparse_strip_gradient_stop* stops,
    std::uint32_t stop_count,
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale,
    const float clear_color[4],
    std::uint32_t* out_rgba) {
    auto built = build_strips_scalar(
        paths, path_count, segments, segment_count, width, height, dpi_scale);
    return composite_strips_cpu(
        built, paths, path_count, stops, stop_count, width, height, dpi_scale,
        clear_color, out_rgba, false);
}

SparseCountersGpu render_simd(
    const progpu_native_sparse_strip_path_desc* paths,
    std::uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    std::uint32_t segment_count,
    const progpu_native_sparse_strip_gradient_stop* stops,
    std::uint32_t stop_count,
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale,
    const float clear_color[4],
    std::uint32_t* out_rgba) {
    auto built = build_strips_simd(
        paths, path_count, segments, segment_count, width, height, dpi_scale);
    return composite_strips_cpu(
        built, paths, path_count, stops, stop_count, width, height, dpi_scale,
        clear_color, out_rgba, true);
}

}  // namespace progpu::native::sparse_strip

struct progpu_native_sparse_strip_context final {
    WGPUDevice device = nullptr;
    WGPUQueue queue = nullptr;
    std::uint32_t execution_path = PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU;

    WGPUShaderModule compute_shader = nullptr;
    WGPUShaderModule composite_shader = nullptr;
    WGPUBindGroupLayout composite_bgl = nullptr;
    WGPUPipelineLayout composite_pl = nullptr;
    WGPURenderPipeline composite_pipeline = nullptr;

    progpu::native::sparse_strip::ComputeStage flatten;
    progpu::native::sparse_strip::ComputeStage prepare_bin;
    progpu::native::sparse_strip::ComputeStage bin_tiles;
    progpu::native::sparse_strip::ComputeStage prepare_sort;
    progpu::native::sparse_strip::ComputeStage pad_sort;
    progpu::native::sparse_strip::ComputeStage bitonic_local;
    progpu::native::sparse_strip::ComputeStage bitonic_step;
    progpu::native::sparse_strip::ComputeStage bitonic_merge_local;
    progpu::native::sparse_strip::ComputeStage scan_tiles_local;
    progpu::native::sparse_strip::ComputeStage scan_blocks;
    progpu::native::sparse_strip::ComputeStage scatter_tiles;
    progpu::native::sparse_strip::ComputeStage rasterize_tiles;
    progpu::native::sparse_strip::ComputeStage count_rows;
    progpu::native::sparse_strip::ComputeStage scan_rows_local;
    progpu::native::sparse_strip::ComputeStage scan_row_blocks;
    progpu::native::sparse_strip::ComputeStage emit_strips;
    progpu::native::sparse_strip::ComputeStage fine_composite;

    // Retained growing GPU buffers across frames (zero steady-state device buffer allocations).
    std::uint32_t max_flat_lines = progpu::native::sparse_strip::kDefaultMaxFlatLines;
    std::uint32_t max_tile_segments = progpu::native::sparse_strip::kDefaultMaxTileSegments;
    std::uint32_t max_active_tiles = progpu::native::sparse_strip::kDefaultMaxActiveTiles;
    std::uint32_t max_active_rows = progpu::native::sparse_strip::kDefaultMaxActiveRows;
    std::uint32_t max_strips = progpu::native::sparse_strip::kDefaultMaxStrips;
    std::uint32_t max_alpha_cols = progpu::native::sparse_strip::kDefaultMaxAlphaCols;
    std::uint32_t cached_sort_capacity = 0U;
    std::vector<progpu::native::sparse_strip::SortStepSpec> cached_sort_specs;

    progpu::native::sparse_strip::CachedBuffer uniforms_buf;
    progpu::native::sparse_strip::CachedBuffer comp_uniforms_buf;
    progpu::native::sparse_strip::CachedBuffer paths_buf;
    progpu::native::sparse_strip::CachedBuffer stops_buf;
    progpu::native::sparse_strip::CachedBuffer segs_buf;
    progpu::native::sparse_strip::CachedBuffer flat_lines_buf;
    progpu::native::sparse_strip::CachedBuffer counters_buf;
    progpu::native::sparse_strip::CachedBuffer indirect_slots_buf;
    progpu::native::sparse_strip::CachedBuffer tile_segs_buf;
    progpu::native::sparse_strip::CachedBuffer sort_entries_buf;
    progpu::native::sparse_strip::CachedBuffer sort_uniforms_buf;
    progpu::native::sparse_strip::CachedBuffer sort_specs_buf;
    progpu::native::sparse_strip::CachedBuffer tile_scan_meta_buf;
    progpu::native::sparse_strip::CachedBuffer block_totals_buf;
    progpu::native::sparse_strip::CachedBuffer active_tiles_buf;
    progpu::native::sparse_strip::CachedBuffer active_rows_buf;
    progpu::native::sparse_strip::CachedBuffer tile_local_areas_buf;
    progpu::native::sparse_strip::CachedBuffer strips_buf;
    progpu::native::sparse_strip::CachedBuffer alphas_buf;
    progpu::native::sparse_strip::CachedBuffer draw_indirect_buf;
    progpu::native::sparse_strip::CachedBuffer compute_pixels_buf;
    progpu::native::sparse_strip::CachedBuffer counters_read_buf;
    progpu::native::sparse_strip::CachedBuffer pixels_read_buf;

    ~progpu_native_sparse_strip_context() {
        release_gpu();
    }

    void release_scratch_buffers() noexcept {
        pixels_read_buf.release();
        counters_read_buf.release();
        compute_pixels_buf.release();
        draw_indirect_buf.release();
        alphas_buf.release();
        strips_buf.release();
        tile_local_areas_buf.release();
        active_rows_buf.release();
        active_tiles_buf.release();
        block_totals_buf.release();
        tile_scan_meta_buf.release();
        sort_specs_buf.release();
        sort_uniforms_buf.release();
        sort_entries_buf.release();
        tile_segs_buf.release();
        indirect_slots_buf.release();
        counters_buf.release();
        flat_lines_buf.release();
        segs_buf.release();
        stops_buf.release();
        paths_buf.release();
        comp_uniforms_buf.release();
        uniforms_buf.release();
        cached_sort_capacity = 0U;
        cached_sort_specs.clear();
    }

    void release_gpu() noexcept {
        release_scratch_buffers();
        flatten.release();
        prepare_bin.release();
        bin_tiles.release();
        prepare_sort.release();
        pad_sort.release();
        bitonic_local.release();
        bitonic_step.release();
        bitonic_merge_local.release();
        scan_tiles_local.release();
        scan_blocks.release();
        scatter_tiles.release();
        rasterize_tiles.release();
        count_rows.release();
        scan_rows_local.release();
        scan_row_blocks.release();
        emit_strips.release();
        fine_composite.release();
        if (composite_pipeline != nullptr) { wgpuRenderPipelineRelease(composite_pipeline); composite_pipeline = nullptr; }
        if (composite_pl != nullptr) { wgpuPipelineLayoutRelease(composite_pl); composite_pl = nullptr; }
        if (composite_bgl != nullptr) { wgpuBindGroupLayoutRelease(composite_bgl); composite_bgl = nullptr; }
        if (composite_shader != nullptr) { wgpuShaderModuleRelease(composite_shader); composite_shader = nullptr; }
        if (compute_shader != nullptr) { wgpuShaderModuleRelease(compute_shader); compute_shader = nullptr; }
        if (queue != nullptr) { wgpuQueueRelease(queue); queue = nullptr; }
        if (device != nullptr) { wgpuDeviceRelease(device); device = nullptr; }
    }

    bool init_composite_pipeline() noexcept {
        using namespace progpu::native;
        webgpu::wgsl_source src(
            generated::sparse_strip_composite_wgsl,
            generated::sparse_strip_composite_wgsl_size);
        WGPUShaderModuleDescriptor sm_desc{};
        sm_desc.label = webgpu::string_view("ProGPU SparseStripComposite");
        sm_desc.nextInChain = src.chain();
        composite_shader = wgpuDeviceCreateShaderModule(device, &sm_desc);
        if (composite_shader == nullptr) {
            return false;
        }

        std::array<WGPUBindGroupLayoutEntry, 5U> entries{};
        entries[0].binding = 0U;
        entries[0].visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment;
        entries[0].buffer.type = WGPUBufferBindingType_Uniform;
        entries[1].binding = 1U;
        entries[1].visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment;
        entries[1].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        entries[2].binding = 2U;
        entries[2].visibility = WGPUShaderStage_Vertex;
        entries[2].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        entries[3].binding = 3U;
        entries[3].visibility = WGPUShaderStage_Fragment;
        entries[3].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
        entries[4].binding = 4U;
        entries[4].visibility = WGPUShaderStage_Fragment;
        entries[4].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;

        WGPUBindGroupLayoutDescriptor bgl_desc{};
        bgl_desc.entryCount = entries.size();
        bgl_desc.entries = entries.data();
        composite_bgl = wgpuDeviceCreateBindGroupLayout(device, &bgl_desc);
        if (composite_bgl == nullptr) {
            return false;
        }

        WGPUPipelineLayoutDescriptor pl_desc{};
        pl_desc.bindGroupLayoutCount = 1U;
        pl_desc.bindGroupLayouts = &composite_bgl;
        composite_pl = wgpuDeviceCreatePipelineLayout(device, &pl_desc);
        if (composite_pl == nullptr) {
            return false;
        }

        WGPUBlendState blend{};
        blend.color.srcFactor = WGPUBlendFactor_One;
        blend.color.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
        blend.color.operation = WGPUBlendOperation_Add;
        blend.alpha.srcFactor = WGPUBlendFactor_One;
        blend.alpha.dstFactor = WGPUBlendFactor_OneMinusSrcAlpha;
        blend.alpha.operation = WGPUBlendOperation_Add;

        WGPUColorTargetState target{};
        target.format = WGPUTextureFormat_RGBA8Unorm;
        target.blend = &blend;
        target.writeMask = WGPUColorWriteMask_All;

        WGPUFragmentState frag{};
        frag.module = composite_shader;
        frag.entryPoint = webgpu::string_view("fs_sparse_strip");
        frag.targetCount = 1U;
        frag.targets = &target;

        WGPURenderPipelineDescriptor rp_desc{};
        rp_desc.label = webgpu::string_view("ProGPU SparseStripComposite Pipeline");
        rp_desc.layout = composite_pl;
        rp_desc.vertex.module = composite_shader;
        rp_desc.vertex.entryPoint = webgpu::string_view("vs_sparse_strip");
        rp_desc.primitive.topology = WGPUPrimitiveTopology_TriangleList;
        rp_desc.primitive.frontFace = WGPUFrontFace_CCW;
        rp_desc.primitive.cullMode = WGPUCullMode_None;
        rp_desc.multisample.count = 1U;
        rp_desc.multisample.mask = 0xFFFFFFFFU;
        rp_desc.fragment = &frag;

        composite_pipeline = wgpuDeviceCreateRenderPipeline(device, &rp_desc);
        return composite_pipeline != nullptr;
    }

    bool init_compute_pipelines() noexcept {
        using namespace progpu::native;
        using namespace progpu::native::sparse_strip;
        webgpu::wgsl_source src(
            generated::sparse_strip_compute_wgsl,
            generated::sparse_strip_compute_wgsl_size);
        WGPUShaderModuleDescriptor sm_desc{};
        sm_desc.label = webgpu::string_view("ProGPU SparseStripCompute");
        sm_desc.nextInChain = src.chain();
        compute_shader = wgpuDeviceCreateShaderModule(device, &sm_desc);
        if (compute_shader == nullptr) {
            return false;
        }
        return init_compute_stage(device, compute_shader, "cs_flatten_paths", {0U, 1U, 2U, 3U, 4U}, {}, flatten) &&
               init_compute_stage(device, compute_shader, "cs_prepare_bin_dispatch", {0U, 4U, 5U}, {}, prepare_bin) &&
               init_compute_stage(device, compute_shader, "cs_bin_tile_segments", {0U, 3U, 4U, 6U, 7U}, {}, bin_tiles) &&
               init_compute_stage(device, compute_shader, "cs_prepare_sort_dispatch", {0U, 4U, 5U, 9U}, {7U}, prepare_sort) &&
               init_compute_stage(device, compute_shader, "cs_pad_sort_entries", {4U, 7U}, {}, pad_sort) &&
               init_compute_stage(device, compute_shader, "cs_bitonic_sort_local", {7U}, {}, bitonic_local) &&
               init_compute_stage(device, compute_shader, "cs_bitonic_sort_step", {4U, 7U, 8U}, {}, bitonic_step) &&
               init_compute_stage(device, compute_shader, "cs_bitonic_merge_local", {7U, 8U}, {}, bitonic_merge_local) &&
               init_compute_stage(device, compute_shader, "cs_scan_unique_tiles_local", {4U, 7U}, {0U, 1U}, scan_tiles_local) &&
               init_compute_stage(device, compute_shader, "cs_scan_block_totals", {0U, 4U, 5U}, {1U}, scan_blocks) &&
               init_compute_stage(device, compute_shader, "cs_scatter_active_tiles", {0U, 4U, 7U}, {0U, 1U, 2U, 3U}, scatter_tiles) &&
               init_compute_stage(device, compute_shader, "cs_rasterize_active_tiles", {4U, 6U, 7U}, {2U, 4U}, rasterize_tiles) &&
               init_compute_stage(device, compute_shader, "cs_count_row_strips", {0U, 1U, 4U}, {2U, 3U}, count_rows) &&
               init_compute_stage(device, compute_shader, "cs_scan_row_counts_local", {4U}, {1U, 3U}, scan_rows_local) &&
               init_compute_stage(device, compute_shader, "cs_scan_row_blocks", {0U, 4U}, {1U, 7U}, scan_row_blocks) &&
               init_compute_stage(device, compute_shader, "cs_emit_sparse_strips", {0U, 4U}, {1U, 2U, 3U, 4U, 5U, 6U}, emit_strips) &&
               init_compute_stage(device, compute_shader, "cs_fine_composite_strips", {0U, 1U, 4U}, {5U, 6U, 8U, 9U}, fine_composite);
    }

    bool render_graphics_composite_readback(
        std::uint32_t width,
        std::uint32_t height,
        const float clear_color[4],
        WGPUBuffer p_comp_uniforms_buf,
        WGPUBuffer p_paths_buf,
        WGPUBuffer p_strips_buf,
        WGPUBuffer p_alphas_buf,
        WGPUBuffer p_stops_buf,
        WGPUBuffer p_draw_indirect_buf,
        std::uint32_t direct_instance_count,
        std::uint32_t* out_rgba) noexcept {
        using namespace progpu::native;
        using namespace progpu::native::sparse_strip;

        WGPUTextureDescriptor tex_desc{};
        tex_desc.label = webgpu::string_view("SS Composite Target");
        tex_desc.dimension = WGPUTextureDimension_2D;
        tex_desc.size = WGPUExtent3D{width, height, 1U};
        tex_desc.mipLevelCount = 1U;
        tex_desc.sampleCount = 1U;
        tex_desc.format = WGPUTextureFormat_RGBA8Unorm;
        tex_desc.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
        WGPUTexture target_tex = wgpuDeviceCreateTexture(device, &tex_desc);
        if (target_tex == nullptr) {
            return false;
        }
        WGPUTextureView target_view = wgpuTextureCreateView(target_tex, nullptr);
        if (target_view == nullptr) {
            wgpuTextureDestroy(target_tex);
            wgpuTextureRelease(target_tex);
            return false;
        }

        std::array<WGPUBindGroupEntry, 5U> bg_entries{};
        bg_entries[0].binding = 0U; bg_entries[0].buffer = p_comp_uniforms_buf; bg_entries[0].size = sizeof(SparseCompositeUniforms);
        bg_entries[1].binding = 1U; bg_entries[1].buffer = p_paths_buf; bg_entries[1].size = WGPU_WHOLE_SIZE;
        bg_entries[2].binding = 2U; bg_entries[2].buffer = p_strips_buf; bg_entries[2].size = WGPU_WHOLE_SIZE;
        bg_entries[3].binding = 3U; bg_entries[3].buffer = p_alphas_buf; bg_entries[3].size = WGPU_WHOLE_SIZE;
        bg_entries[4].binding = 4U; bg_entries[4].buffer = p_stops_buf; bg_entries[4].size = WGPU_WHOLE_SIZE;

        WGPUBindGroupDescriptor bg_desc{};
        bg_desc.layout = composite_bgl;
        bg_desc.entryCount = bg_entries.size();
        bg_desc.entries = bg_entries.data();
        WGPUBindGroup bg = wgpuDeviceCreateBindGroup(device, &bg_desc);
        if (bg == nullptr) {
            wgpuTextureViewRelease(target_view);
            wgpuTextureDestroy(target_tex);
            wgpuTextureRelease(target_tex);
            return false;
        }

        const std::uint32_t row_bytes = width * 4U;
        const std::uint32_t padded_row = (row_bytes + 255U) & ~255U;
        const std::uint64_t readback_bytes =
            static_cast<std::uint64_t>(padded_row) * static_cast<std::uint64_t>(height);
        WGPUBuffer readback_buf = create_buf(
            device, queue, "SS Target Readback", readback_bytes,
            WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead);
        if (readback_buf == nullptr) {
            wgpuBindGroupRelease(bg);
            wgpuTextureViewRelease(target_view);
            wgpuTextureDestroy(target_tex);
            wgpuTextureRelease(target_tex);
            return false;
        }

        WGPUCommandEncoderDescriptor enc_desc{};
        WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(device, &enc_desc);
        if (encoder == nullptr) {
            release_buf(readback_buf);
            wgpuBindGroupRelease(bg);
            wgpuTextureViewRelease(target_view);
            wgpuTextureDestroy(target_tex);
            wgpuTextureRelease(target_tex);
            return false;
        }

        WGPURenderPassColorAttachment att{};
        webgpu::initialize_color_attachment(att);
        att.view = target_view;
        att.loadOp = WGPULoadOp_Clear;
        att.storeOp = WGPUStoreOp_Store;
        const double ca = static_cast<double>(clear_color[3]);
        att.clearValue = WGPUColor{
            static_cast<double>(clear_color[0]) * ca,
            static_cast<double>(clear_color[1]) * ca,
            static_cast<double>(clear_color[2]) * ca,
            ca};
        WGPURenderPassDescriptor rp_desc{};
        rp_desc.colorAttachmentCount = 1U;
        rp_desc.colorAttachments = &att;

        WGPURenderPassEncoder rp = wgpuCommandEncoderBeginRenderPass(encoder, &rp_desc);
        if (rp != nullptr) {
            wgpuRenderPassEncoderSetPipeline(rp, composite_pipeline);
            wgpuRenderPassEncoderSetBindGroup(rp, 0U, bg, 0U, nullptr);
            if (p_draw_indirect_buf != nullptr) {
#if !defined(PROGPU_NATIVE_DAWN_ABI)
                wgpuRenderPassEncoderDrawIndirect(rp, p_draw_indirect_buf, 0U);
#else
                if (direct_instance_count > 0U) {
                    wgpuRenderPassEncoderDraw(rp, 6U, direct_instance_count, 0U, 0U);
                }
#endif
            } else if (direct_instance_count > 0U) {
                wgpuRenderPassEncoderDraw(rp, 6U, direct_instance_count, 0U, 0U);
            }
            wgpuRenderPassEncoderEnd(rp);
            wgpuRenderPassEncoderRelease(rp);
        }

        webgpu::image_copy_texture src_tex{};
        src_tex.texture = target_tex;
        webgpu::image_copy_buffer dst_buf{};
        dst_buf.buffer = readback_buf;
        dst_buf.layout.bytesPerRow = padded_row;
        dst_buf.layout.rowsPerImage = height;
        WGPUExtent3D extent{width, height, 1U};
        wgpuCommandEncoderCopyTextureToBuffer(encoder, &src_tex, &dst_buf, &extent);

        WGPUCommandBufferDescriptor cb_desc{};
        WGPUCommandBuffer cmd = wgpuCommandEncoderFinish(encoder, &cb_desc);
        wgpuCommandEncoderRelease(encoder);
        if (cmd == nullptr) {
            release_buf(readback_buf);
            wgpuBindGroupRelease(bg);
            wgpuTextureViewRelease(target_view);
            wgpuTextureDestroy(target_tex);
            wgpuTextureRelease(target_tex);
            return false;
        }
        (void)webgpu::submit(queue, 1U, &cmd);
        wgpuCommandBufferRelease(cmd);

        std::vector<std::uint8_t> raw(static_cast<std::size_t>(readback_bytes));
        const bool ok = readback_buffer_sync(device, readback_buf, raw.data(), readback_bytes);
        if (ok) {
            for (std::uint32_t y = 0U; y < height; ++y) {
                std::memcpy(
                    out_rgba + static_cast<std::size_t>(y) * width,
                    raw.data() + static_cast<std::size_t>(y) * padded_row,
                    row_bytes);
            }
        }

        // Release transient bind group & target ONLY after submission completion.
        release_buf(readback_buf);
        wgpuBindGroupRelease(bg);
        wgpuTextureViewRelease(target_view);
        wgpuTextureDestroy(target_tex);
        wgpuTextureRelease(target_tex);
        return ok;
    }

    progpu_native_status render_gpu(
        const progpu_native_sparse_strip_path_desc* paths,
        std::uint32_t path_count,
        const progpu_native_sparse_strip_segment* segments,
        std::uint32_t segment_count,
        const progpu_native_sparse_strip_gradient_stop* stops,
        std::uint32_t stop_count,
        std::uint32_t width,
        std::uint32_t height,
        float dpi_scale,
        const float clear_color[4],
        bool use_pure_compute_composite,
        std::uint32_t* out_rgba,
        progpu::native::sparse_strip::SparseCountersGpu& out_counters) noexcept {
        using namespace progpu::native;
        using namespace progpu::native::sparse_strip;

        const progpu_native_sparse_strip_gradient_stop dummy_stop{};
        const progpu_native_sparse_strip_gradient_stop* stops_ptr =
            (stops != nullptr && stop_count > 0U) ? stops : &dummy_stop;
        const std::uint32_t stops_cnt = (stops != nullptr && stop_count > 0U) ? stop_count : 1U;

        const std::size_t path_bytes =
            static_cast<std::size_t>(path_count) * sizeof(progpu_native_sparse_strip_path_desc);
        const std::size_t stop_bytes =
            static_cast<std::size_t>(stops_cnt) * sizeof(progpu_native_sparse_strip_gradient_stop);
        if (!paths_buf.ensure_and_write(device, queue, "SS Paths", path_bytes, WGPUBufferUsage_Storage, paths, path_bytes) ||
            !stops_buf.ensure_and_write(device, queue, "SS Stops", stop_bytes, WGPUBufferUsage_Storage, stops_ptr, stop_bytes)) {
            return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        }

        // RasterShader hybrid path: SIMD CPU strips -> GPU hardware instanced composite.
        if (execution_path == PROGPU_NATIVE_COMPUTE_PATH_RASTER_SHADER) {
            auto built = build_strips_simd(
                paths, path_count, segments, segment_count, width, height, dpi_scale);
            out_counters = built.counters;
            if (built.strips.empty()) {
                const std::uint32_t clear_w = pack_premul_clear(clear_color);
                std::fill_n(
                    out_rgba,
                    static_cast<std::size_t>(width) * static_cast<std::size_t>(height),
                    clear_w);
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
            SparseCompositeUniforms comp_u{};
            comp_u.viewport_width = width;
            comp_u.viewport_height = height;
            comp_u.max_alpha_cols = std::max<std::uint32_t>(
                static_cast<std::uint32_t>(built.alphas.size()), 1U);
            comp_u.dpi_scale = dpi_scale;
            const std::uint32_t dummy_alpha = 0U;
            const std::size_t strip_bytes = built.strips.size() * sizeof(SparseStrip);
            const std::size_t alpha_bytes = built.alphas.empty()
                ? sizeof(std::uint32_t)
                : built.alphas.size() * sizeof(std::uint32_t);
            if (!comp_uniforms_buf.ensure_and_write(device, queue, "SS Composite Uniforms", sizeof(comp_u), WGPUBufferUsage_Uniform, &comp_u, sizeof(comp_u)) ||
                !strips_buf.ensure_and_write(device, queue, "SS Strips", strip_bytes, WGPUBufferUsage_Storage, built.strips.data(), strip_bytes) ||
                !alphas_buf.ensure_and_write(device, queue, "SS Alphas", alpha_bytes, WGPUBufferUsage_Storage,
                    built.alphas.empty() ? &dummy_alpha : built.alphas.data(), alpha_bytes)) {
                return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
            }
            const bool ok = render_graphics_composite_readback(
                width, height, clear_color, comp_uniforms_buf.buf, paths_buf.buf,
                strips_buf.buf, alphas_buf.buf, stops_buf.buf, nullptr,
                static_cast<std::uint32_t>(built.strips.size()), out_rgba);
            return ok ? PROGPU_NATIVE_STATUS_SUCCESS : PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
        }

        // Full 5-stage GPU-driven NativeCompute path with dynamic retained scratch buffers
        // and automatic single-retry growth on overflow.
        const std::uint32_t needed_flat = std::max(
            kDefaultMaxFlatLines,
            next_power_of_two_min_512(segment_count * 8U));
        const std::uint32_t needed_tile_segs = std::max(
            kDefaultMaxTileSegments,
            next_power_of_two_min_512(needed_flat * 2U));
        max_flat_lines = std::max(max_flat_lines, needed_flat);
        max_tile_segments = std::max(max_tile_segments, needed_tile_segs);
        max_active_tiles = std::max(max_active_tiles, max_tile_segments);
        max_active_rows = std::max(max_active_rows, max_active_tiles / 2U);
        max_strips = std::max(max_strips, max_active_tiles);
        max_alpha_cols = std::max(max_alpha_cols, max_active_tiles * 4U);

        const std::size_t seg_bytes =
            static_cast<std::size_t>(segment_count) * sizeof(progpu_native_sparse_strip_segment);
        if (!segs_buf.ensure_and_write(device, queue, "SS RawSegs", seg_bytes, WGPUBufferUsage_Storage, segments, seg_bytes)) {
            return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        }

        for (int attempt = 0; attempt < 2; ++attempt) {
            if (cached_sort_capacity != max_tile_segments || cached_sort_specs.empty()) {
                std::vector<SortStepUniformAligned> sort_uniforms;
                build_sort_schedule(max_tile_segments, cached_sort_specs, sort_uniforms);
                const std::size_t spec_bytes =
                    std::max<std::size_t>(sizeof(SortStepSpec), cached_sort_specs.size() * sizeof(SortStepSpec));
                const std::size_t su_bytes =
                    std::max<std::size_t>(sizeof(SortStepUniformAligned), sort_uniforms.size() * sizeof(SortStepUniformAligned));
                if (!sort_specs_buf.ensure_and_write(device, queue, "SS SortSpecs", spec_bytes, WGPUBufferUsage_Storage,
                        cached_sort_specs.data(), cached_sort_specs.size() * sizeof(SortStepSpec)) ||
                    !sort_uniforms_buf.ensure_and_write(device, queue, "SS SortUniforms", su_bytes, WGPUBufferUsage_Uniform,
                        sort_uniforms.data(), sort_uniforms.size() * sizeof(SortStepUniformAligned))) {
                    return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
                }
                cached_sort_capacity = max_tile_segments;
            }

            const std::uint32_t tile_cols = (width + 3U) / 4U;
            const std::uint32_t tile_rows = (height + 3U) / 4U;

            SparseStripUniforms u{};
            u.viewport_width = width;
            u.viewport_height = height;
            u.tile_cols = tile_cols;
            u.tile_rows = tile_rows;
            u.path_count = path_count;
            u.raw_segment_count = segment_count;
            u.max_flat_lines = max_flat_lines;
            u.max_tile_segments = max_tile_segments;
            u.max_active_tiles = max_active_tiles;
            u.max_active_rows = max_active_rows;
            u.max_strips = max_strips;
            u.max_alpha_cols = max_alpha_cols;
            u.dpi_scale = dpi_scale;
            u.clear_r = clear_color[0];
            u.clear_g = clear_color[1];
            u.clear_b = clear_color[2];
            u.clear_a = clear_color[3];
            u.sort_step_count = static_cast<std::uint32_t>(cached_sort_specs.size());

            SparseCompositeUniforms comp_u{};
            comp_u.viewport_width = width;
            comp_u.viewport_height = height;
            comp_u.max_alpha_cols = max_alpha_cols;
            comp_u.dpi_scale = dpi_scale;

            const SparseCountersGpu zero_counters{};
            const DrawIndirectArgs zero_draw{6U, 0U, 0U, 0U};
            const std::uint32_t max_scan_blocks =
                std::max<std::uint32_t>(256U, (max_tile_segments + 255U) / 256U);
            const std::uint64_t pixel_bytes =
                static_cast<std::uint64_t>(width) * static_cast<std::uint64_t>(height) * 4U;

            const bool alloc_ok =
                uniforms_buf.ensure_and_write(device, queue, "SS Uniforms", sizeof(u), WGPUBufferUsage_Uniform, &u, sizeof(u)) &&
                comp_uniforms_buf.ensure_and_write(device, queue, "SS Composite Uniforms", sizeof(comp_u), WGPUBufferUsage_Uniform, &comp_u, sizeof(comp_u)) &&
                flat_lines_buf.ensure(device, "SS FlatLines", static_cast<std::uint64_t>(max_flat_lines) * sizeof(FlatLine), WGPUBufferUsage_Storage) &&
                counters_buf.ensure_and_write(device, queue, "SS Counters", sizeof(SparseCountersGpu), WGPUBufferUsage_Storage | WGPUBufferUsage_CopySrc, &zero_counters, sizeof(zero_counters)) &&
                indirect_slots_buf.ensure(device, "SS IndirectSlots", static_cast<std::uint64_t>(kIndirectSortStepsBase + cached_sort_specs.size() + 4U) * sizeof(DispatchIndirectSlot), WGPUBufferUsage_Storage | WGPUBufferUsage_Indirect) &&
                tile_segs_buf.ensure(device, "SS TileSegs", static_cast<std::uint64_t>(max_tile_segments) * sizeof(TileSegment), WGPUBufferUsage_Storage) &&
                sort_entries_buf.ensure(device, "SS SortEntries", static_cast<std::uint64_t>(max_tile_segments) * sizeof(TileSortEntry), WGPUBufferUsage_Storage) &&
                tile_scan_meta_buf.ensure(device, "SS TileScanMeta", static_cast<std::uint64_t>(max_tile_segments) * 8U, WGPUBufferUsage_Storage) &&
                block_totals_buf.ensure(device, "SS BlockTotals", static_cast<std::uint64_t>(max_scan_blocks) * 8U, WGPUBufferUsage_Storage) &&
                active_tiles_buf.ensure(device, "SS ActiveTiles", static_cast<std::uint64_t>(max_active_tiles) * sizeof(ActiveTile), WGPUBufferUsage_Storage) &&
                active_rows_buf.ensure(device, "SS ActiveRows", static_cast<std::uint64_t>(max_active_rows) * sizeof(ActiveRow), WGPUBufferUsage_Storage) &&
                tile_local_areas_buf.ensure(device, "SS TileLocalAreas", static_cast<std::uint64_t>(max_active_tiles) * 4U * 16U, WGPUBufferUsage_Storage) &&
                strips_buf.ensure(device, "SS Strips", static_cast<std::uint64_t>(max_strips) * sizeof(SparseStrip), WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst) &&
                alphas_buf.ensure(device, "SS Alphas", static_cast<std::uint64_t>(max_alpha_cols) * sizeof(std::uint32_t), WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst) &&
                draw_indirect_buf.ensure_and_write(device, queue, "SS DrawIndirect", sizeof(DrawIndirectArgs), WGPUBufferUsage_Storage | WGPUBufferUsage_Indirect | WGPUBufferUsage_CopySrc, &zero_draw, sizeof(zero_draw)) &&
                compute_pixels_buf.ensure(device, "SS ComputePixels", use_pure_compute_composite ? pixel_bytes : 16U, WGPUBufferUsage_Storage | WGPUBufferUsage_CopySrc) &&
                counters_read_buf.ensure(device, "SS Counters Readback", sizeof(SparseCountersGpu), WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead) &&
                (!use_pure_compute_composite || pixels_read_buf.ensure(device, "SS ComputePixels Readback", pixel_bytes, WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead));

            if (!alloc_ok) {
                return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
            }

            WGPUBuffer g0_bufs[10] = {
                uniforms_buf.buf, paths_buf.buf, segs_buf.buf, flat_lines_buf.buf, counters_buf.buf,
                indirect_slots_buf.buf, tile_segs_buf.buf, sort_entries_buf.buf, sort_uniforms_buf.buf, sort_specs_buf.buf};
            WGPUBuffer g1_bufs[10] = {
                tile_scan_meta_buf.buf, block_totals_buf.buf, active_tiles_buf.buf, active_rows_buf.buf, tile_local_areas_buf.buf,
                strips_buf.buf, alphas_buf.buf, draw_indirect_buf.buf, stops_buf.buf, compute_pixels_buf.buf};

            std::vector<WGPUBindGroup> retained_bgs;
            retained_bgs.reserve(32U);
            auto make_bg = [&](WGPUBindGroupLayout layout, WGPUBuffer const* table, const std::vector<std::uint32_t>& bindings, bool g0) -> WGPUBindGroup {
                std::vector<WGPUBindGroupEntry> entries;
                entries.reserve(bindings.size());
                for (std::uint32_t b : bindings) {
                    WGPUBindGroupEntry ent{};
                    ent.binding = b;
                    ent.buffer = table[b];
                    ent.offset = 0U;
                    ent.size = (g0 && b == 8U) ? 16U : WGPU_WHOLE_SIZE;
                    entries.push_back(ent);
                }
                WGPUBindGroupDescriptor desc{};
                desc.layout = layout;
                desc.entryCount = entries.size();
                desc.entries = entries.data();
                WGPUBindGroup bg = wgpuDeviceCreateBindGroup(device, &desc);
                if (bg != nullptr) {
                    retained_bgs.push_back(bg);
                }
                return bg;
            };

            auto release_bgs = [&]() noexcept {
                for (WGPUBindGroup bg : retained_bgs) {
                    wgpuBindGroupRelease(bg);
                }
                retained_bgs.clear();
            };

            WGPUBindGroup step_bg0 = make_bg(bitonic_step.bgl0, g0_bufs, {4U, 7U, 8U}, true);
            WGPUBindGroup merge_bg0 = make_bg(bitonic_merge_local.bgl0, g0_bufs, {7U, 8U}, true);

            WGPUCommandEncoderDescriptor enc_desc{};
            WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(device, &enc_desc);
            if (encoder == nullptr || step_bg0 == nullptr || merge_bg0 == nullptr) {
                if (encoder != nullptr) { wgpuCommandEncoderRelease(encoder); }
                release_bgs();
                return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
            }

            WGPUComputePassDescriptor cp_desc{};
            WGPUComputePassEncoder pass = wgpuCommandEncoderBeginComputePass(encoder, &cp_desc);
            if (pass == nullptr) {
                wgpuCommandEncoderRelease(encoder);
                release_bgs();
                return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
            }

            bool dispatch_ok = true;
            auto dispatch_direct = [&](const ComputeStage& st, const std::vector<std::uint32_t>& b0, const std::vector<std::uint32_t>& b1, std::uint32_t x, std::uint32_t y) {
                if (!dispatch_ok) {
                    return;
                }
                WGPUBindGroup bg0 = make_bg(st.bgl0, g0_bufs, b0, true);
                if (bg0 == nullptr) {
                    dispatch_ok = false;
                    return;
                }
                WGPUBindGroup bg1 = nullptr;
                if (!b1.empty()) {
                    bg1 = make_bg(st.bgl1, g1_bufs, b1, false);
                    if (bg1 == nullptr) {
                        dispatch_ok = false;
                        return;
                    }
                }
                wgpuComputePassEncoderSetPipeline(pass, st.pipeline);
                wgpuComputePassEncoderSetBindGroup(pass, 0U, bg0, 0U, nullptr);
                if (bg1 != nullptr) {
                    wgpuComputePassEncoderSetBindGroup(pass, 1U, bg1, 0U, nullptr);
                }
                wgpuComputePassEncoderDispatchWorkgroups(pass, x, y, 1U);
            };
            auto dispatch_indirect = [&](const ComputeStage& st, const std::vector<std::uint32_t>& b0, const std::vector<std::uint32_t>& b1, std::uint32_t slot) {
                if (!dispatch_ok) {
                    return;
                }
                WGPUBindGroup bg0 = make_bg(st.bgl0, g0_bufs, b0, true);
                if (bg0 == nullptr) {
                    dispatch_ok = false;
                    return;
                }
                WGPUBindGroup bg1 = nullptr;
                if (!b1.empty()) {
                    bg1 = make_bg(st.bgl1, g1_bufs, b1, false);
                    if (bg1 == nullptr) {
                        dispatch_ok = false;
                        return;
                    }
                }
                wgpuComputePassEncoderSetPipeline(pass, st.pipeline);
                wgpuComputePassEncoderSetBindGroup(pass, 0U, bg0, 0U, nullptr);
                if (bg1 != nullptr) {
                    wgpuComputePassEncoderSetBindGroup(pass, 1U, bg1, 0U, nullptr);
                }
                wgpuComputePassEncoderDispatchWorkgroupsIndirect(pass, indirect_slots_buf.buf, static_cast<std::uint64_t>(slot) * 16U);
            };

            // Stage 1: Adaptive curve flattening
            dispatch_direct(flatten, {0U, 1U, 2U, 3U, 4U}, {}, (segment_count + 63U) / 64U, 1U);
            dispatch_direct(prepare_bin, {0U, 4U, 5U}, {}, 1U, 1U);

            // Stage 2: 4x4 tile clipping & binning
            dispatch_indirect(bin_tiles, {0U, 3U, 4U, 6U, 7U}, {}, kIndirectBin);
            dispatch_direct(prepare_sort, {0U, 4U, 5U, 9U}, {7U}, 1U, 1U);

            // Stage 3: Pad & GPU bitonic sort
            dispatch_indirect(pad_sort, {4U, 7U}, {}, kIndirectPad);
            dispatch_indirect(bitonic_local, {7U}, {}, kIndirectSortLocal);
            for (std::size_t s = 0U; dispatch_ok && s < cached_sort_specs.size(); ++s) {
                const std::uint32_t dyn_off = static_cast<std::uint32_t>(s) * 256U;
                const std::uint64_t ind_off = (static_cast<std::uint64_t>(kIndirectSortStepsBase) + s) * 16U;
                if (cached_sort_specs[s].is_local_merge != 0U) {
                    wgpuComputePassEncoderSetPipeline(pass, bitonic_merge_local.pipeline);
                    wgpuComputePassEncoderSetBindGroup(pass, 0U, merge_bg0, 1U, &dyn_off);
                } else {
                    wgpuComputePassEncoderSetPipeline(pass, bitonic_step.pipeline);
                    wgpuComputePassEncoderSetBindGroup(pass, 0U, step_bg0, 1U, &dyn_off);
                }
                wgpuComputePassEncoderDispatchWorkgroupsIndirect(pass, indirect_slots_buf.buf, ind_off);
            }

            // Stage 4: Prefix-scan tile/row compaction, Green's Theorem 4x4 integration & strip emission
            dispatch_indirect(scan_tiles_local, {4U, 7U}, {0U, 1U}, kIndirectScanTilesLocal);
            // Single-workgroup direct dispatch avoids WebGPU INDIRECT + STORAGE_READ_WRITE conflict.
            dispatch_direct(scan_blocks, {0U, 4U, 5U}, {1U}, 1U, 1U);
            dispatch_indirect(scatter_tiles, {0U, 4U, 7U}, {0U, 1U, 2U, 3U}, kIndirectScatterTiles);
            dispatch_indirect(rasterize_tiles, {4U, 6U, 7U}, {2U, 4U}, kIndirectRasterizeTiles);
            dispatch_indirect(count_rows, {0U, 1U, 4U}, {2U, 3U}, kIndirectCountRows);
            dispatch_indirect(scan_rows_local, {4U}, {1U, 3U}, kIndirectScanRowsLocal);
            dispatch_direct(scan_row_blocks, {0U, 4U}, {1U, 7U}, 1U, 1U);
            dispatch_indirect(emit_strips, {0U, 4U}, {1U, 2U, 3U, 4U, 5U, 6U}, kIndirectEmitStrips);

            if (use_pure_compute_composite) {
                dispatch_direct(
                    fine_composite, {0U, 1U, 4U}, {5U, 6U, 8U, 9U},
                    (width + 7U) / 8U, (height + 7U) / 8U);
            }

            wgpuComputePassEncoderEnd(pass);
            wgpuComputePassEncoderRelease(pass);

            if (!dispatch_ok) {
                wgpuCommandEncoderRelease(encoder);
                release_bgs();
                return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
            }

            WGPUCommandBufferDescriptor cb_desc{};
            WGPUCommandBuffer compute_cmd = wgpuCommandEncoderFinish(encoder, &cb_desc);
            wgpuCommandEncoderRelease(encoder);
            if (compute_cmd == nullptr) {
                release_bgs();
                return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
            }
            (void)webgpu::submit(queue, 1U, &compute_cmd);
            wgpuCommandBufferRelease(compute_cmd);

            // Separate readback submission avoids wgpu-native Vulkan storage-write->copy hazard.
            bool ok = true;
            {
                WGPUCommandEncoder copy_enc = wgpuDeviceCreateCommandEncoder(device, &enc_desc);
                if (copy_enc == nullptr) {
                    ok = false;
                } else {
                    wgpuCommandEncoderCopyBufferToBuffer(
                        copy_enc, counters_buf.buf, 0U, counters_read_buf.buf, 0U, sizeof(SparseCountersGpu));
                    if (use_pure_compute_composite) {
                        wgpuCommandEncoderCopyBufferToBuffer(
                            copy_enc, compute_pixels_buf.buf, 0U, pixels_read_buf.buf, 0U, pixel_bytes);
                    }
                    WGPUCommandBuffer copy_cmd = wgpuCommandEncoderFinish(copy_enc, &cb_desc);
                    wgpuCommandEncoderRelease(copy_enc);
                    if (copy_cmd == nullptr) {
                        ok = false;
                    } else {
                        (void)webgpu::submit(queue, 1U, &copy_cmd);
                        wgpuCommandBufferRelease(copy_cmd);
                    }
                }
            }

            if (ok) {
                ok = readback_buffer_sync(device, counters_read_buf.buf, &out_counters, sizeof(SparseCountersGpu));
            }
            if (ok && out_counters.overflow_flags != 0U && attempt == 0 && max_tile_segments < (1U << 20U)) {
                // Grow overflowing capacities and retry cleanly once.
                const std::uint32_t ov = out_counters.overflow_flags;
                if ((ov & 1U) != 0U) { max_flat_lines = std::min(max_flat_lines * 2U, 1U << 20U); }
                if ((ov & 2U) != 0U) { max_tile_segments = next_power_of_two_min_512(std::min(max_tile_segments * 2U, 1U << 20U)); }
                if ((ov & 4U) != 0U) { max_active_tiles = std::min(max_active_tiles * 2U, 1U << 20U); }
                if ((ov & 8U) != 0U) { max_active_rows = std::min(max_active_rows * 2U, 1U << 19U); }
                if ((ov & 16U) != 0U) { max_strips = std::min(max_strips * 2U, 1U << 20U); }
                if ((ov & 32U) != 0U) { max_alpha_cols = std::min(max_alpha_cols * 2U, 1U << 22U); }
                release_bgs();
                continue;
            }
            if (ok) {
                if (use_pure_compute_composite) {
                    ok = readback_buffer_sync(device, pixels_read_buf.buf, out_rgba, pixel_bytes);
                } else {
                    ok = render_graphics_composite_readback(
                        width, height, clear_color, comp_uniforms_buf.buf, paths_buf.buf,
                        strips_buf.buf, alphas_buf.buf, stops_buf.buf, draw_indirect_buf.buf,
                        out_counters.strip_count, out_rgba);
                }
            }

            release_bgs();
            return ok ? PROGPU_NATIVE_STATUS_SUCCESS : PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
        }
        return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
};

extern "C" {

PROGPU_NATIVE_API progpu_native_status
progpu_native_sparse_strip_resolve_execution(
    uint32_t preference,
    uint32_t compute_supported,
    uint32_t* out_execution_path) {
    return progpu::native::sparse_strip::resolve_execution_path(
        preference, compute_supported != 0U, out_execution_path);
}

PROGPU_NATIVE_API progpu_native_status
progpu_native_sparse_strip_context_create(
    void* device_ptr,
    void* queue_ptr,
    uint32_t preference,
    progpu_native_sparse_strip_context** out_context) {
    if (out_context == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_context = nullptr;

    auto* device = static_cast<WGPUDevice>(device_ptr);
    auto* queue = static_cast<WGPUQueue>(queue_ptr);
    const bool has_gpu = (device != nullptr && queue != nullptr);
    const bool compute_supported = has_gpu &&
        progpu::native::sparse_strip::query_compute_supported(device);

    std::uint32_t resolved = 0U;
    progpu_native_status st = progpu::native::sparse_strip::resolve_execution_path(
        preference, compute_supported, &resolved);
    if (st != PROGPU_NATIVE_STATUS_SUCCESS) {
        return st;
    }
    if (!has_gpu &&
        (resolved == PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE ||
         resolved == PROGPU_NATIVE_COMPUTE_PATH_RASTER_SHADER)) {
        if (preference == PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO) {
            resolved = PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU;
        } else {
            return PROGPU_NATIVE_STATUS_UNSUPPORTED;
        }
    }

    auto* ctx = new (std::nothrow) progpu_native_sparse_strip_context{};
    if (ctx == nullptr) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
    ctx->execution_path = resolved;

    if (resolved == PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE ||
        resolved == PROGPU_NATIVE_COMPUTE_PATH_RASTER_SHADER) {
        progpu::native::webgpu::device_add_ref(device);
        progpu::native::webgpu::queue_add_ref(queue);
        ctx->device = device;
        ctx->queue = queue;

        bool ok = ctx->init_composite_pipeline();
        if (ok && resolved == PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE) {
            ok = ctx->init_compute_pipelines();
        }
        if (!ok) {
            delete ctx;
            return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
        }
    }

    *out_context = ctx;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

PROGPU_NATIVE_API void
progpu_native_sparse_strip_context_destroy(
    progpu_native_sparse_strip_context* context) {
    delete context;
}

PROGPU_NATIVE_API progpu_native_status
progpu_native_sparse_strip_context_get_execution_path(
    const progpu_native_sparse_strip_context* context,
    uint32_t* out_execution_path) {
    if (context == nullptr || out_execution_path == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_execution_path = context->execution_path;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

PROGPU_NATIVE_API progpu_native_status
progpu_native_sparse_strip_context_render_rgba(
    progpu_native_sparse_strip_context* context,
    const progpu_native_sparse_strip_path_desc* paths,
    uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    uint32_t segment_count,
    const progpu_native_sparse_strip_gradient_stop* stops,
    uint32_t stop_count,
    uint32_t width,
    uint32_t height,
    float dpi_scale,
    const float clear_color[4],
    uint32_t use_pure_compute_composite,
    uint32_t* out_rgba_pixels,
    size_t rgba_pixel_capacity,
    progpu_native_sparse_strip_counters* out_counters) {
    if (context == nullptr || out_rgba_pixels == nullptr || clear_color == nullptr ||
        width == 0U || height == 0U || !(dpi_scale > 0.0F) || !std::isfinite(dpi_scale)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::size_t required = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
    if (rgba_pixel_capacity < required) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (out_counters != nullptr &&
        out_counters->struct_size != 0U &&
        out_counters->struct_size != sizeof(progpu_native_sparse_strip_counters)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if ((path_count > 0U && paths == nullptr) ||
        (segment_count > 0U && segments == nullptr) ||
        (stop_count > 0U && stops == nullptr)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    progpu::native::sparse_strip::SparseCountersGpu counters{};
    progpu_native_status st = PROGPU_NATIVE_STATUS_SUCCESS;

    if (path_count == 0U || segment_count == 0U) {
        std::fill_n(out_rgba_pixels, required, progpu::native::sparse_strip::pack_premul_clear(clear_color));
    } else if (context->execution_path == PROGPU_NATIVE_COMPUTE_PATH_SCALAR_CPU) {
        counters = progpu::native::sparse_strip::render_scalar(
            paths, path_count, segments, segment_count, stops, stop_count,
            width, height, dpi_scale, clear_color, out_rgba_pixels);
    } else if (context->execution_path == PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU) {
        counters = progpu::native::sparse_strip::render_simd(
            paths, path_count, segments, segment_count, stops, stop_count,
            width, height, dpi_scale, clear_color, out_rgba_pixels);
    } else {
        st = context->render_gpu(
            paths, path_count, segments, segment_count, stops, stop_count,
            width, height, dpi_scale, clear_color, use_pure_compute_composite != 0U,
            out_rgba_pixels, counters);
    }

    if (st == PROGPU_NATIVE_STATUS_SUCCESS && out_counters != nullptr) {
        std::memset(out_counters, 0, sizeof(*out_counters));
        out_counters->struct_size = static_cast<std::uint32_t>(sizeof(*out_counters));
        out_counters->resolved_execution_path = context->execution_path;
        out_counters->flat_line_count = counters.flat_line_count;
        out_counters->tile_seg_count = counters.tile_seg_count;
        out_counters->active_tile_count = counters.active_tile_count;
        out_counters->active_row_count = counters.active_row_count;
        out_counters->strip_count = counters.strip_count;
        out_counters->alpha_col_count = counters.alpha_col_count;
        out_counters->overflow_flags = counters.overflow_flags;
    }
    return st;
}

}  // extern "C"
