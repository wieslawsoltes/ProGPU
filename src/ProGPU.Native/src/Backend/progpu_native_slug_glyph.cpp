#include "progpu_native.h"
#include "progpu_native_slug_glyph.hpp"

#if !defined(PROGPU_NATIVE_DAWN_ABI)
#include <webgpu.h>
#include <wgpu.h>
#else
#define WGPU_SKIP_DECLARATIONS
#include <webgpu.h>
#include "progpu_native_dawn.h"
#endif

#include "progpu_webgpu_compat.hpp"
#include "SlugGlyphWgsl.generated.hpp"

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
#define PROGPU_SLUG_SIMD_SSE2 1
#include <emmintrin.h>
#elif defined(__aarch64__) || defined(_M_ARM64)
#define PROGPU_SLUG_SIMD_NEON 1
#include <arm_neon.h>
#endif

namespace progpu::native::slug {
namespace {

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

inline float eval_cubic_1d(float a, float b, float c, float d, float t) noexcept {
    const float s = 1.0F - t;
    return ((a * s + 3.0F * b * t) * s + 3.0F * c * t * t) * s + d * t * t * t;
}

inline void split_cubic_de_casteljau(
    const std::array<std::array<float, 2>, 4>& p,
    float t,
    std::array<std::array<float, 2>, 4>& left,
    std::array<std::array<float, 2>, 4>& right) noexcept {
    auto lerp2 = [](const std::array<float, 2>& u, const std::array<float, 2>& v, float k) noexcept {
        return std::array<float, 2>{u[0] + (v[0] - u[0]) * k, u[1] + (v[1] - u[1]) * k};
    };
    const auto p01 = lerp2(p[0], p[1], t);
    const auto p12 = lerp2(p[1], p[2], t);
    const auto p23 = lerp2(p[2], p[3], t);
    const auto p012 = lerp2(p01, p12, t);
    const auto p123 = lerp2(p12, p23, t);
    const auto p0123 = lerp2(p012, p123, t);
    left = {p[0], p01, p012, p0123};
    right = {p0123, p123, p23, p[3]};
}

progpu_native_slug_curve normalize_curve_bounds(progpu_native_slug_curve c) noexcept {
    float min_x = std::min(c.p0[0], c.p1[0]);
    float max_x = std::max(c.p0[0], c.p1[0]);
    float min_y = std::min(c.p0[1], c.p1[1]);
    float max_y = std::max(c.p0[1], c.p1[1]);
    if (c.curve_kind >= PROGPU_NATIVE_SLUG_CURVE_QUAD) {
        min_x = std::min(min_x, c.p2[0]);
        max_x = std::max(max_x, c.p2[0]);
        min_y = std::min(min_y, c.p2[1]);
        max_y = std::max(max_y, c.p2[1]);
    }
    if (c.curve_kind == PROGPU_NATIVE_SLUG_CURVE_CUBIC) {
        min_x = std::min(min_x, c.p3[0]);
        max_x = std::max(max_x, c.p3[0]);
        min_y = std::min(min_y, c.p3[1]);
        max_y = std::max(max_y, c.p3[1]);
    }
    c.min_bounds[0] = min_x;
    c.min_bounds[1] = min_y;
    c.max_bounds[0] = max_x;
    c.max_bounds[1] = max_y;
    return c;
}

void collect_cubic_extrema(float k0, float k1, float k2, float k3, std::vector<float>& splits) {
    const float a = -k0 + 3.0F * k1 - 3.0F * k2 + k3;
    const float b = 2.0F * (k0 - 2.0F * k1 + k2);
    const float c = k1 - k0;
    if (std::fabs(a) < 1.0e-7F) {
        if (std::fabs(b) > 1.0e-7F) {
            const float t = -c / b;
            if (t > 1.0e-4F && t < 1.0F - 1.0e-4F) {
                splits.push_back(t);
            }
        }
        return;
    }
    const float disc = b * b - 4.0F * a * c;
    if (disc < 0.0F) {
        return;
    }
    const float sd = std::sqrt(disc);
    const float t0 = (-b - sd) / (2.0F * a);
    const float t1 = (-b + sd) / (2.0F * a);
    if (t0 > 1.0e-4F && t0 < 1.0F - 1.0e-4F) {
        splits.push_back(t0);
    }
    if (t1 > 1.0e-4F && t1 < 1.0F - 1.0e-4F) {
        splits.push_back(t1);
    }
}

void append_monotone_cubic(
    const progpu_native_slug_curve& raw,
    std::vector<progpu_native_slug_curve>& out) {
    std::vector<float> splits;
    collect_cubic_extrema(raw.p0[0], raw.p1[0], raw.p2[0], raw.p3[0], splits);
    collect_cubic_extrema(raw.p0[1], raw.p1[1], raw.p2[1], raw.p3[1], splits);
    std::sort(splits.begin(), splits.end());

    std::array<std::array<float, 2>, 4> cur = {{
        {raw.p0[0], raw.p0[1]},
        {raw.p1[0], raw.p1[1]},
        {raw.p2[0], raw.p2[1]},
        {raw.p3[0], raw.p3[1]},
    }};
    float prev_t = 0.0F;
    for (float t : splits) {
        if (t - prev_t < 1.0e-4F) {
            continue;
        }
        const float local_t = clampf((t - prev_t) / std::max(1.0F - prev_t, 1.0e-6F), 0.0F, 1.0F);
        std::array<std::array<float, 2>, 4> left{};
        std::array<std::array<float, 2>, 4> right{};
        split_cubic_de_casteljau(cur, local_t, left, right);
        progpu_native_slug_curve sub{};
        sub.p0[0] = left[0][0]; sub.p0[1] = left[0][1];
        sub.p1[0] = left[1][0]; sub.p1[1] = left[1][1];
        sub.p2[0] = left[2][0]; sub.p2[1] = left[2][1];
        sub.p3[0] = left[3][0]; sub.p3[1] = left[3][1];
        sub.curve_kind = PROGPU_NATIVE_SLUG_CURVE_CUBIC;
        out.push_back(normalize_curve_bounds(sub));
        cur = right;
        prev_t = t;
    }
    progpu_native_slug_curve tail{};
    tail.p0[0] = cur[0][0]; tail.p0[1] = cur[0][1];
    tail.p1[0] = cur[1][0]; tail.p1[1] = cur[1][1];
    tail.p2[0] = cur[2][0]; tail.p2[1] = cur[2][1];
    tail.p3[0] = cur[3][0]; tail.p3[1] = cur[3][1];
    tail.curve_kind = PROGPU_NATIVE_SLUG_CURVE_CUBIC;
    out.push_back(normalize_curve_bounds(tail));
}

inline std::array<float, 2> slug_cubic_turns(const float k[4]) noexcept {
    const float d0 = k[1] - k[0];
    const float d1 = k[2] - k[1];
    const float d2 = k[3] - k[2];
    const float disc = d1 * d1 - d0 * d2;
    if (disc <= 0.0F) {
        return {0.0F, 0.0F};
    }
    const float q = -(d1 + (d1 >= 0.0F ? 1.0F : -1.0F) * std::sqrt(disc));
    float tx = 0.0F;
    float ty = 0.0F;
    if (q * d2 > 0.0F) {
        tx = q / (q + d2);
    }
    if (q * d0 > 0.0F) {
        ty = d0 / (d0 + q);
    }
    return {std::min(tx, ty), std::max(tx, ty)};
}

inline float slug_cubic_root_between(
    const float k[4],
    float start,
    float end,
    bool rising) noexcept {
    float low = start;
    float high = end;
    float t = 0.5F * (start + end);
    for (std::uint32_t step = 0U; step < kCubicRootSteps; ++step) {
        const float val = eval_cubic_1d(k[0], k[1], k[2], k[3], t);
        const bool before = (val <= 0.0F) == rising;
        if (before) {
            low = t;
        } else {
            high = t;
        }
        const float s = 1.0F - t;
        const float slope = 3.0F * (
            (k[1] - k[0]) * s * s +
            2.0F * (k[2] - k[1]) * s * t +
            (k[3] - k[2]) * t * t);
        const float next = t - val / (slope == 0.0F ? 1.0F : slope);
        t = (slope != 0.0F && next >= low && next <= high) ? next : 0.5F * (low + high);
    }
    return t;
}

std::array<float, 2> slug_eval_curve_ray_x(
    const std::array<float, 2>& q0,
    const std::array<float, 2>& q1,
    const std::array<float, 2>& q2,
    const std::array<float, 2>& q3,
    std::uint32_t kind,
    float inv_pixel_x,
    float dir_sign,
    bool aliased) noexcept {
    float cov = 0.0F;
    float wgt = 0.0F;

    if (kind == PROGPU_NATIVE_SLUG_CURVE_LINE) {
        const bool s0 = q0[1] > 0.0F;
        const bool s1 = q1[1] > 0.0F;
        if (s0 != s1) {
            const float denom = q1[1] - q0[1];
            if (denom != 0.0F) {
                const float t = clampf(-q0[1] / denom, 0.0F, 1.0F);
                const float x_cross = q0[0] + (q1[0] - q0[0]) * t;
                const float dir = s1 ? dir_sign : -dir_sign;
                if (aliased) {
                    cov += (x_cross > 0.0F) ? dir : 0.0F;
                } else {
                    const float c = clampf(x_cross * inv_pixel_x + 0.5F, 0.0F, 1.0F);
                    const float w = std::max(0.0F, 1.0F - std::fabs(x_cross * inv_pixel_x) * 2.0F);
                    cov += dir * c;
                    wgt = std::max(wgt, w);
                }
            }
        }
        return {cov, wgt};
    }

    if (kind == PROGPU_NATIVE_SLUG_CURVE_QUAD) {
        const std::uint32_t code =
            (q0[1] > 0.0F ? 1U : 0U) |
            (q1[1] > 0.0F ? 2U : 0U) |
            (q2[1] > 0.0F ? 4U : 0U);
        if (code == 0U || code == 7U) {
            return {0.0F, 0.0F};
        }
        const float a = q0[1] - 2.0F * q1[1] + q2[1];
        const float b = q0[1] - q1[1];
        const float c = q0[1];
        const float disc = b * b - a * c;
        const bool both_same_side = (code == 2U || code == 5U);
        if (both_same_side && disc < 0.0F) {
            return {0.0F, 0.0F};
        }
        const float sqrt_d = std::sqrt(std::max(disc, 0.0F));
        float t_down = 0.0F;
        float t_up = 0.0F;
        if (std::fabs(a) < 1.0e-6F) {
            const float lin_t = std::fabs(b) > 1.0e-7F ? clampf(c / (2.0F * b), 0.0F, 1.0F) : 0.0F;
            t_down = lin_t;
            t_up = lin_t;
        } else {
            t_down = clampf((b - sqrt_d) / a, 0.0F, 1.0F);
            t_up = clampf((b + sqrt_d) / a, 0.0F, 1.0F);
        }
        const bool has_down = (code == 1U || code == 2U || code == 3U || code == 5U);
        const bool has_up = (code == 2U || code == 4U || code == 5U || code == 6U);
        const float ax = q0[0] - 2.0F * q1[0] + q2[0];
        const float bx = q0[0] - q1[0];
        const float cx = q0[0];
        if (has_down) {
            const float x_d = (ax * t_down - 2.0F * bx) * t_down + cx;
            if (aliased) {
                cov += (x_d > 0.0F) ? -dir_sign : 0.0F;
            } else {
                const float cd = clampf(x_d * inv_pixel_x + 0.5F, 0.0F, 1.0F);
                const float wd = std::max(0.0F, 1.0F - std::fabs(x_d * inv_pixel_x) * 2.0F);
                cov -= dir_sign * cd;
                wgt = std::max(wgt, wd);
            }
        }
        if (has_up) {
            const float x_u = (ax * t_up - 2.0F * bx) * t_up + cx;
            if (aliased) {
                cov += (x_u > 0.0F) ? dir_sign : 0.0F;
            } else {
                const float cu = clampf(x_u * inv_pixel_x + 0.5F, 0.0F, 1.0F);
                const float wu = std::max(0.0F, 1.0F - std::fabs(x_u * inv_pixel_x) * 2.0F);
                cov += dir_sign * cu;
                wgt = std::max(wgt, wu);
            }
        }
        return {cov, wgt};
    }

    // Cubic curve via monotone turn bracketing + 8-step bracketed Newton-Raphson.
    const float ky[4] = {q0[1], q1[1], q2[1], q3[1]};
    const float kx[4] = {q0[0], q1[0], q2[0], q3[0]};
    const auto turns = slug_cubic_turns(ky);
    const float ts[4] = {0.0F, turns[0], turns[1], 1.0F};
    for (int i = 0; i < 3; ++i) {
        const float start = ts[i];
        const float end = ts[i + 1];
        if (end <= start) {
            continue;
        }
        const float v0 = (i == 0) ? ky[0] : eval_cubic_1d(ky[0], ky[1], ky[2], ky[3], start);
        const float v1 = (i == 2) ? ky[3] : eval_cubic_1d(ky[0], ky[1], ky[2], ky[3], end);
        const bool s0 = v0 > 0.0F;
        const bool s1 = v1 > 0.0F;
        if (s0 != s1) {
            const float root_t = slug_cubic_root_between(ky, start, end, s1);
            const float x_cross = eval_cubic_1d(kx[0], kx[1], kx[2], kx[3], root_t);
            const float dir = s1 ? dir_sign : -dir_sign;
            if (aliased) {
                cov += (x_cross > 0.0F) ? dir : 0.0F;
            } else {
                const float c = clampf(x_cross * inv_pixel_x + 0.5F, 0.0F, 1.0F);
                const float w = std::max(0.0F, 1.0F - std::fabs(x_cross * inv_pixel_x) * 2.0F);
                cov += dir * c;
                wgt = std::max(wgt, w);
            }
        }
    }
    return {cov, wgt};
}

float slug_eval_single_point(
    const GlyphCache& cache,
    const SlugGlyphHeader& hdr,
    const std::array<float, 2>& pos,
    const std::array<float, 2>& inv_footprint,
    bool aliased) noexcept {
    const float ext_x = std::max(hdr.bounds_max[0] - hdr.bounds_min[0], 1.0e-5F);
    const float ext_y = std::max(hdr.bounds_max[1] - hdr.bounds_min[1], 1.0e-5F);
    const float fp_x = 1.0F / std::max(inv_footprint[0], 1.0e-6F);
    const float fp_y = 1.0F / std::max(inv_footprint[1], 1.0e-6F);

    auto resolve = [&](float w) noexcept {
        if (hdr.fill_rule == PROGPU_NATIVE_SPARSE_FILL_EVENODD) {
            const float a = std::fabs(w);
            const float m = a - 2.0F * std::floor(a * 0.5F);
            return clampf(1.0F - std::fabs(1.0F - m), 0.0F, 1.0F);
        }
        return clampf(std::fabs(w), 0.0F, 1.0F);
    };

    // Horizontal band (+X ray)
    float h_cov = 0.0F;
    float h_wgt = 0.0F;
    if (hdr.h_band_count > 0U) {
        const float ny = clampf((pos[1] - hdr.bounds_min[1]) / ext_y, 0.0F, 0.999999F);
        const std::uint32_t bi = std::min(
            static_cast<std::uint32_t>(ny * static_cast<float>(hdr.h_band_count)),
            hdr.h_band_count - 1U);
        const SlugBand& band = cache.bands[hdr.h_band_offset + bi];
        const float x_cutoff = pos[0] - (aliased ? 0.0F : 0.5F * fp_x);
        for (std::uint32_t i = 0U; i < band.curve_count; ++i) {
            const std::uint32_t ci = cache.band_indices[band.curve_offset + i];
            const auto& cv = cache.curves[ci];
            if (cv.max_bounds[0] < x_cutoff) {
                break;
            }
            const auto res = slug_eval_curve_ray_x(
                {cv.p0[0] - pos[0], cv.p0[1] - pos[1]},
                {cv.p1[0] - pos[0], cv.p1[1] - pos[1]},
                {cv.p2[0] - pos[0], cv.p2[1] - pos[1]},
                {cv.p3[0] - pos[0], cv.p3[1] - pos[1]},
                cv.curve_kind,
                inv_footprint[0],
                1.0F,
                aliased);
            h_cov += res[0];
            h_wgt = std::max(h_wgt, res[1]);
        }
    }

    if (aliased) {
        return resolve(h_cov) >= 0.5F ? 1.0F : 0.0F;
    }

    // Vertical band (+Y ray via swapped coordinates with -1 orientation sign)
    float v_cov = 0.0F;
    float v_wgt = 0.0F;
    if (hdr.v_band_count > 0U) {
        const float nx = clampf((pos[0] - hdr.bounds_min[0]) / ext_x, 0.0F, 0.999999F);
        const std::uint32_t bi = std::min(
            static_cast<std::uint32_t>(nx * static_cast<float>(hdr.v_band_count)),
            hdr.v_band_count - 1U);
        const SlugBand& band = cache.bands[hdr.v_band_offset + bi];
        const float y_cutoff = pos[1] - 0.5F * fp_y;
        for (std::uint32_t i = 0U; i < band.curve_count; ++i) {
            const std::uint32_t ci = cache.band_indices[band.curve_offset + i];
            const auto& cv = cache.curves[ci];
            if (cv.max_bounds[1] < y_cutoff) {
                break;
            }
            const auto res = slug_eval_curve_ray_x(
                {cv.p0[1] - pos[1], cv.p0[0] - pos[0]},
                {cv.p1[1] - pos[1], cv.p1[0] - pos[0]},
                {cv.p2[1] - pos[1], cv.p2[0] - pos[0]},
                {cv.p3[1] - pos[1], cv.p3[0] - pos[0]},
                cv.curve_kind,
                inv_footprint[1],
                -1.0F,
                false);
            v_cov += res[0];
            v_wgt = std::max(v_wgt, res[1]);
        }
    }

    const float cx = resolve(h_cov);
    const float cy = resolve(v_cov);
    const float denom = std::max(h_wgt + v_wgt, 1.0F / 65536.0F);
    const float weighted = (cx * h_wgt + cy * v_wgt) / denom;
    return clampf(std::max(weighted, std::min(cx, cy)), 0.0F, 1.0F);
}

float slug_eval_coverage(
    const GlyphCache& cache,
    const SlugGlyphHeader& hdr,
    const std::array<float, 2>& pos,
    const std::array<float, 2>& em_dx,
    const std::array<float, 2>& em_dy,
    std::uint32_t sample_mode) noexcept {
    const float fp_x = std::max(1.0e-6F, std::sqrt(em_dx[0] * em_dx[0] + em_dy[0] * em_dy[0]));
    const float fp_y = std::max(1.0e-6F, std::sqrt(em_dx[1] * em_dx[1] + em_dy[1] * em_dy[1]));
    const std::array<float, 2> inv_fp = {1.0F / fp_x, 1.0F / fp_y};

    if (sample_mode == PROGPU_NATIVE_SLUG_SAMPLE_ALIASED) {
        return slug_eval_single_point(cache, hdr, pos, inv_fp, true);
    }
    if (sample_mode == PROGPU_NATIVE_SLUG_SAMPLE_SUPERSAMPLED_2X2) {
        const std::array<float, 2> half_inv = {inv_fp[0] * 2.0F, inv_fp[1] * 2.0F};
        const std::array<std::array<float, 2>, 4> offs = {{
            {em_dx[0] * -0.375F + em_dy[0] * -0.125F, em_dx[1] * -0.375F + em_dy[1] * -0.125F},
            {em_dx[0] *  0.125F + em_dy[0] * -0.375F, em_dx[1] *  0.125F + em_dy[1] * -0.375F},
            {em_dx[0] *  0.375F + em_dy[0] *  0.125F, em_dx[1] *  0.375F + em_dy[1] *  0.125F},
            {em_dx[0] * -0.125F + em_dy[0] *  0.375F, em_dx[1] * -0.125F + em_dy[1] *  0.375F},
        }};
        float sum = 0.0F;
        for (const auto& o : offs) {
            sum += slug_eval_single_point(cache, hdr, {pos[0] + o[0], pos[1] + o[1]}, half_inv, false);
        }
        return 0.25F * sum;
    }
    return slug_eval_single_point(cache, hdr, pos, inv_fp, false);
}

inline std::array<float, 2> unproject_scalar(
    const float inv[16],
    float screen_x,
    float screen_y,
    float inv_w,
    float inv_h) noexcept {
    const float nx = screen_x * inv_w - 1.0F;
    const float ny = 1.0F - screen_y * inv_h;
    const float px = inv[0] * nx + inv[4] * ny + inv[12];
    const float py = inv[1] * nx + inv[5] * ny + inv[13];
    const float pw = inv[3] * nx + inv[7] * ny + inv[15];
    const float w = std::fabs(pw) < 1.0e-5F ? 1.0e-5F : pw;
    return {px / w, py / w};
}

inline std::uint32_t blend_slug_pixel(
    std::uint32_t dst_word,
    const float color[4],
    float cov,
    bool use_simd) noexcept {
    const float src_a = color[3] * cov;
#if defined(PROGPU_SLUG_SIMD_SSE2)
    if (use_simd) {
        const __m128 v_src = _mm_set_ps(src_a, color[2] * src_a, color[1] * src_a, color[0] * src_a);
        const __m128 v_dst = _mm_mul_ps(
            _mm_set_ps(
                static_cast<float>((dst_word >> 24U) & 255U),
                static_cast<float>((dst_word >> 16U) & 255U),
                static_cast<float>((dst_word >> 8U) & 255U),
                static_cast<float>(dst_word & 255U)),
            _mm_set1_ps(1.0F / 255.0F));
        const __m128 v_res = _mm_add_ps(v_src, _mm_mul_ps(v_dst, _mm_set1_ps(1.0F - src_a)));
        const __m128 v_clamped = _mm_min_ps(_mm_max_ps(v_res, _mm_setzero_ps()), _mm_set1_ps(1.0F));
        const __m128i v_int = _mm_cvtps_epi32(_mm_mul_ps(v_clamped, _mm_set1_ps(255.0F)));
        alignas(16) std::int32_t out[4];
        _mm_store_si128(reinterpret_cast<__m128i*>(out), v_int);
        return static_cast<std::uint32_t>(out[0]) |
               (static_cast<std::uint32_t>(out[1]) << 8U) |
               (static_cast<std::uint32_t>(out[2]) << 16U) |
               (static_cast<std::uint32_t>(out[3]) << 24U);
    }
#elif defined(PROGPU_SLUG_SIMD_NEON)
    if (use_simd) {
        alignas(16) const float src_arr[4] = {color[0] * src_a, color[1] * src_a, color[2] * src_a, src_a};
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
    return static_cast<std::uint32_t>(float_to_u8(color[0] * src_a + dr * inv_a)) |
           (static_cast<std::uint32_t>(float_to_u8(color[1] * src_a + dg * inv_a)) << 8U) |
           (static_cast<std::uint32_t>(float_to_u8(color[2] * src_a + db * inv_a)) << 16U) |
           (static_cast<std::uint32_t>(float_to_u8(src_a + da * inv_a)) << 24U);
}

#if defined(PROGPU_NATIVE_DAWN_ABI)
void slug_map_complete(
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
void slug_map_complete(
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
    cb.callback = slug_map_complete;
    cb.userdata1 = state;
    (void)webgpu::buffer_map_async(readback, WGPUMapMode_Read, 0U, bytes, cb);
#else
    wgpuBufferMapAsync(readback, WGPUMapMode_Read, 0U, bytes, slug_map_complete, state);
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

bool query_slug_compute_supported(WGPUDevice device) noexcept {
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
    return limits.maxComputeWorkgroupSizeX >= 64U &&
           limits.maxStorageBuffersPerShaderStage >= 6U;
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

inline float slug_finalize_coverage(
    float raw_cov,
    float coverage_gamma,
    std::uint32_t flags,
    float stem_boost) noexcept {
    float cov = clampf(raw_cov, 0.0F, 1.0F);
    if ((flags & 1U) != 0U && stem_boost > 0.0F) {
        const float boosted = std::sqrt(cov);
        cov = cov + (boosted - cov) * clampf(stem_boost, 0.0F, 1.0F);
    }
    if (coverage_gamma < 0.0F) {
        const float encoding = -coverage_gamma;
        const float exponent = encoding > 13.5F
            ? 0.5F + (encoding - 14.0F) / 32.0F
            : 1.0F / (1.0F + (encoding - 1.0F) / 10.0F);
        const float bg = std::pow(clampf(1.0F - cov, 0.0F, 1.0F), exponent);
        cov = (255.0F - std::floor(bg * 255.0F + 0.5F)) / 255.0F;
    } else if (coverage_gamma > 0.0F && coverage_gamma != 1.0F) {
        cov = std::pow(cov, coverage_gamma);
    }
    return clampf(cov, 0.0F, 1.0F);
}

}  // namespace

std::uint32_t GlyphCache::add_glyph(
    const progpu_native_slug_curve* raw_curves,
    std::uint32_t curve_count,
    std::uint32_t fill_rule) {
    const std::uint32_t curve_offset = static_cast<std::uint32_t>(curves.size());
    std::vector<progpu_native_slug_curve> prepared;
    prepared.reserve(static_cast<std::size_t>(curve_count) * 2U);
    for (std::uint32_t i = 0U; i < curve_count; ++i) {
        const auto& rc = raw_curves[i];
        if (rc.curve_kind == PROGPU_NATIVE_SLUG_CURVE_CUBIC) {
            append_monotone_cubic(rc, prepared);
        } else {
            prepared.push_back(normalize_curve_bounds(rc));
        }
    }

    float min_x = std::numeric_limits<float>::infinity();
    float min_y = std::numeric_limits<float>::infinity();
    float max_x = -std::numeric_limits<float>::infinity();
    float max_y = -std::numeric_limits<float>::infinity();
    for (const auto& cv : prepared) {
        min_x = std::min(min_x, cv.min_bounds[0]);
        min_y = std::min(min_y, cv.min_bounds[1]);
        max_x = std::max(max_x, cv.max_bounds[0]);
        max_y = std::max(max_y, cv.max_bounds[1]);
        curves.push_back(cv);
    }
    if (prepared.empty()) {
        min_x = min_y = max_x = max_y = 0.0F;
    }

    const std::uint32_t actual_count = static_cast<std::uint32_t>(prepared.size());
    const std::uint32_t band_count = std::clamp<std::uint32_t>((actual_count + 3U) / 4U, 1U, 16U);
    const float ext_x = std::max(max_x - min_x, 1.0e-5F);
    const float ext_y = std::max(max_y - min_y, 1.0e-5F);

    const std::uint32_t h_band_offset = static_cast<std::uint32_t>(bands.size());
    for (std::uint32_t b = 0U; b < band_count; ++b) {
        const float y0 = min_y + (ext_y * static_cast<float>(b)) / static_cast<float>(band_count);
        const float y1 = min_y + (ext_y * static_cast<float>(b + 1U)) / static_cast<float>(band_count);
        std::vector<std::uint32_t> members;
        for (std::uint32_t i = 0U; i < actual_count; ++i) {
            const auto& cv = curves[curve_offset + i];
            if (cv.max_bounds[1] >= y0 - 1.0e-4F && cv.min_bounds[1] <= y1 + 1.0e-4F) {
                members.push_back(curve_offset + i);
            }
        }
        std::sort(members.begin(), members.end(),
            [&](std::uint32_t ia, std::uint32_t ib) noexcept {
                return curves[ia].max_bounds[0] > curves[ib].max_bounds[0];
            });
        const std::uint32_t offset = static_cast<std::uint32_t>(band_indices.size());
        band_indices.insert(band_indices.end(), members.begin(), members.end());
        bands.push_back(SlugBand{offset, static_cast<std::uint32_t>(members.size())});
    }

    const std::uint32_t v_band_offset = static_cast<std::uint32_t>(bands.size());
    for (std::uint32_t b = 0U; b < band_count; ++b) {
        const float x0 = min_x + (ext_x * static_cast<float>(b)) / static_cast<float>(band_count);
        const float x1 = min_x + (ext_x * static_cast<float>(b + 1U)) / static_cast<float>(band_count);
        std::vector<std::uint32_t> members;
        for (std::uint32_t i = 0U; i < actual_count; ++i) {
            const auto& cv = curves[curve_offset + i];
            if (cv.max_bounds[0] >= x0 - 1.0e-4F && cv.min_bounds[0] <= x1 + 1.0e-4F) {
                members.push_back(curve_offset + i);
            }
        }
        std::sort(members.begin(), members.end(),
            [&](std::uint32_t ia, std::uint32_t ib) noexcept {
                return curves[ia].max_bounds[1] > curves[ib].max_bounds[1];
            });
        const std::uint32_t offset = static_cast<std::uint32_t>(band_indices.size());
        band_indices.insert(band_indices.end(), members.begin(), members.end());
        bands.push_back(SlugBand{offset, static_cast<std::uint32_t>(members.size())});
    }

    const std::uint32_t glyph_index = static_cast<std::uint32_t>(headers.size());
    SlugGlyphHeader hdr{};
    hdr.bounds_min[0] = min_x;
    hdr.bounds_min[1] = min_y;
    hdr.bounds_max[0] = max_x;
    hdr.bounds_max[1] = max_y;
    hdr.h_band_offset = h_band_offset;
    hdr.h_band_count = band_count;
    hdr.v_band_offset = v_band_offset;
    hdr.v_band_count = band_count;
    hdr.curve_offset = curve_offset;
    hdr.curve_count = actual_count;
    hdr.fill_rule = fill_rule;
    hdr.flags = 0U;
    headers.push_back(hdr);
    ++generation;
    return glyph_index;
}

progpu_native_status resolve_execution_path(
    std::uint32_t preference,
    bool compute_supported,
    std::uint32_t* out_path) noexcept {
    if (out_path == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    switch (preference) {
        case PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO:
        case PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_RASTER_SHADER:
        case PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_GPU_ONLY:
            *out_path = PROGPU_NATIVE_COMPUTE_PATH_FRAGMENT_SHADER;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        case PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE:
            if (!compute_supported) {
                return PROGPU_NATIVE_STATUS_UNSUPPORTED;
            }
            *out_path = PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        case PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_INTRINSIC_SIMD_CPU:
            *out_path = PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        case PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_SCALAR_CPU:
            *out_path = PROGPU_NATIVE_COMPUTE_PATH_SCALAR_CPU;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        default:
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
}

void mat4_mul_col_major(
    const float a[16],
    const float b[16],
    float out[16]) noexcept {
    float res[16] = {};
    for (int col = 0; col < 4; ++col) {
        for (int row = 0; row < 4; ++row) {
            float sum = 0.0F;
            for (int k = 0; k < 4; ++k) {
                sum += a[k * 4 + row] * b[col * 4 + k];
            }
            res[col * 4 + row] = sum;
        }
    }
    std::memcpy(out, res, sizeof(res));
}

void compute_planar_inverse_homography(
    const float m[16],
    float out_inv[16]) noexcept {
    std::memset(out_inv, 0, 16U * sizeof(float));
    out_inv[0] = 1.0F;
    out_inv[5] = 1.0F;
    out_inv[10] = 1.0F;
    out_inv[15] = 1.0F;

    // 3x3 planar homography mapping (u, v, 1) -> (clip.x, clip.y, clip.w).
    const double h00 = static_cast<double>(m[0]);
    const double h01 = static_cast<double>(m[4]);
    const double h02 = static_cast<double>(m[12]);
    const double h10 = static_cast<double>(m[1]);
    const double h11 = static_cast<double>(m[5]);
    const double h12 = static_cast<double>(m[13]);
    const double h20 = static_cast<double>(m[3]);
    const double h21 = static_cast<double>(m[7]);
    const double h22 = static_cast<double>(m[15]);

    const double c00 = h11 * h22 - h12 * h21;
    const double c01 = -(h10 * h22 - h12 * h20);
    const double c02 = h10 * h21 - h11 * h20;
    const double det = h00 * c00 + h01 * c01 + h02 * c02;
    if (std::fabs(det) < 1.0e-18) {
        return;
    }
    const double inv_det = 1.0 / det;
    const double c10 = -(h01 * h22 - h02 * h21);
    const double c11 = h00 * h22 - h02 * h20;
    const double c12 = -(h00 * h21 - h01 * h20);
    const double c20 = h01 * h12 - h02 * h11;
    const double c21 = -(h00 * h12 - h02 * h10);
    const double c22 = h00 * h11 - h01 * h10;

    // Adjugate transpose divided by det -> stored in columns 0, 1, 3 and rows 0, 1, 3.
    out_inv[0] = static_cast<float>(c00 * inv_det);
    out_inv[4] = static_cast<float>(c10 * inv_det);
    out_inv[12] = static_cast<float>(c20 * inv_det);

    out_inv[1] = static_cast<float>(c01 * inv_det);
    out_inv[5] = static_cast<float>(c11 * inv_det);
    out_inv[13] = static_cast<float>(c21 * inv_det);

    out_inv[3] = static_cast<float>(c02 * inv_det);
    out_inv[7] = static_cast<float>(c12 * inv_det);
    out_inv[15] = static_cast<float>(c22 * inv_det);
    out_inv[10] = 1.0F;
}

void render_scalar(
    const GlyphCache& cache,
    const SlugGlyphInstanceGpu* instances,
    std::uint32_t instance_count,
    std::uint32_t width,
    std::uint32_t height,
    const float clear_color[4],
    std::uint32_t* out_rgba) {
    const std::size_t pixel_count = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
    std::fill_n(out_rgba, pixel_count, pack_premul_clear(clear_color));
    if (instances == nullptr || instance_count == 0U || width == 0U || height == 0U) {
        return;
    }
    const float inv_w = 2.0F / static_cast<float>(width);
    const float inv_h = 2.0F / static_cast<float>(height);

    for (std::uint32_t i = 0U; i < instance_count; ++i) {
        const auto& inst = instances[i];
        if (inst.glyph_index >= cache.headers.size()) {
            continue;
        }
        const auto& hdr = cache.headers[inst.glyph_index];
        for (std::uint32_t py = 0U; py < height; ++py) {
            const float cy = static_cast<float>(py) + 0.5F;
            if (inst.clip_enabled != 0U && (cy < inst.clip_rect[1] || cy > inst.clip_rect[3])) {
                continue;
            }
            for (std::uint32_t px = 0U; px < width; ++px) {
                const float cx = static_cast<float>(px) + 0.5F;
                if (inst.clip_enabled != 0U && (cx < inst.clip_rect[0] || cx > inst.clip_rect[2])) {
                    continue;
                }
                const auto pos = unproject_scalar(inst.inv_transform, cx, cy, inv_w, inv_h);
                const auto pos_dx = unproject_scalar(inst.inv_transform, cx + 1.0F, cy, inv_w, inv_h);
                const auto pos_dy = unproject_scalar(inst.inv_transform, cx, cy + 1.0F, inv_w, inv_h);
                const std::array<float, 2> dx = {pos_dx[0] - pos[0], pos_dx[1] - pos[1]};
                const std::array<float, 2> dy = {pos_dy[0] - pos[0], pos_dy[1] - pos[1]};
                const float pad_x = std::max(1.0e-6F, std::sqrt(dx[0] * dx[0] + dy[0] * dy[0]));
                const float pad_y = std::max(1.0e-6F, std::sqrt(dx[1] * dx[1] + dy[1] * dy[1]));
                if (pos[0] < inst.bounds_min[0] - pad_x || pos[0] > inst.bounds_max[0] + pad_x ||
                    pos[1] < inst.bounds_min[1] - pad_y || pos[1] > inst.bounds_max[1] + pad_y) {
                    continue;
                }
                const float raw_cov = slug_eval_coverage(cache, hdr, pos, dx, dy, inst.sample_mode);
                const float cov = slug_finalize_coverage(raw_cov, inst.extra[0], inst.flags, inst.extra[2]);
                if (cov <= 1.0e-4F) {
                    continue;
                }
                const std::size_t idx = static_cast<std::size_t>(py) * width + px;
                out_rgba[idx] = blend_slug_pixel(out_rgba[idx], inst.color, cov, false);
            }
        }
    }
}

void render_simd(
    const GlyphCache& cache,
    const SlugGlyphInstanceGpu* instances,
    std::uint32_t instance_count,
    std::uint32_t width,
    std::uint32_t height,
    const float clear_color[4],
    std::uint32_t* out_rgba) {
#if defined(PROGPU_SLUG_SIMD_SSE2)
    const std::size_t pixel_count = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
    std::fill_n(out_rgba, pixel_count, pack_premul_clear(clear_color));
    if (instances == nullptr || instance_count == 0U || width == 0U || height == 0U) {
        return;
    }
    const float inv_w = 2.0F / static_cast<float>(width);
    const float inv_h = 2.0F / static_cast<float>(height);
    const __m128 v_lane_offs = _mm_set_ps(3.5F, 2.5F, 1.5F, 0.5F);
    const __m128 v_inv_w = _mm_set1_ps(inv_w);
    const __m128 v_one = _mm_set1_ps(1.0F);
    const __m128 v_eps = _mm_set1_ps(1.0e-5F);
    const __m128 v_sign_mask = _mm_set1_ps(-0.0F);

    for (std::uint32_t i = 0U; i < instance_count; ++i) {
        const auto& inst = instances[i];
        if (inst.glyph_index >= cache.headers.size()) {
            continue;
        }
        const auto& hdr = cache.headers[inst.glyph_index];
        const __m128 h00 = _mm_set1_ps(inst.inv_transform[0]);
        const __m128 h10 = _mm_set1_ps(inst.inv_transform[4]);
        const __m128 h30 = _mm_set1_ps(inst.inv_transform[12]);
        const __m128 h01 = _mm_set1_ps(inst.inv_transform[1]);
        const __m128 h11 = _mm_set1_ps(inst.inv_transform[5]);
        const __m128 h31 = _mm_set1_ps(inst.inv_transform[13]);
        const __m128 h03 = _mm_set1_ps(inst.inv_transform[3]);
        const __m128 h13 = _mm_set1_ps(inst.inv_transform[7]);
        const __m128 h33 = _mm_set1_ps(inst.inv_transform[15]);

        auto safe_w = [&](__m128 w) noexcept {
            const __m128 abs_w = _mm_andnot_ps(v_sign_mask, w);
            const __m128 tiny = _mm_cmplt_ps(abs_w, v_eps);
            return _mm_or_ps(_mm_and_ps(tiny, v_eps), _mm_andnot_ps(tiny, w));
        };

        for (std::uint32_t py = 0U; py < height; ++py) {
            const float cy = static_cast<float>(py) + 0.5F;
            if (inst.clip_enabled != 0U && (cy < inst.clip_rect[1] || cy > inst.clip_rect[3])) {
                continue;
            }
            const __m128 v_ny = _mm_set1_ps(1.0F - cy * inv_h);
            const __m128 v_ny_dy = _mm_set1_ps(1.0F - (cy + 1.0F) * inv_h);

            for (std::uint32_t px = 0U; px < width; px += 4U) {
                const std::uint32_t lanes = std::min<std::uint32_t>(4U, width - px);
                const __m128 v_cx = _mm_add_ps(_mm_set1_ps(static_cast<float>(px)), v_lane_offs);
                const __m128 v_nx = _mm_sub_ps(_mm_mul_ps(v_cx, v_inv_w), v_one);
                const __m128 v_nx_dx = _mm_sub_ps(_mm_mul_ps(_mm_add_ps(v_cx, v_one), v_inv_w), v_one);

                const __m128 w0 = safe_w(_mm_add_ps(_mm_add_ps(_mm_mul_ps(v_nx, h03), _mm_mul_ps(v_ny, h13)), h33));
                const __m128 ex = _mm_div_ps(_mm_add_ps(_mm_add_ps(_mm_mul_ps(v_nx, h00), _mm_mul_ps(v_ny, h10)), h30), w0);
                const __m128 ey = _mm_div_ps(_mm_add_ps(_mm_add_ps(_mm_mul_ps(v_nx, h01), _mm_mul_ps(v_ny, h11)), h31), w0);

                const __m128 w_dx = safe_w(_mm_add_ps(_mm_add_ps(_mm_mul_ps(v_nx_dx, h03), _mm_mul_ps(v_ny, h13)), h33));
                const __m128 ex_dx = _mm_div_ps(_mm_add_ps(_mm_add_ps(_mm_mul_ps(v_nx_dx, h00), _mm_mul_ps(v_ny, h10)), h30), w_dx);
                const __m128 ey_dx = _mm_div_ps(_mm_add_ps(_mm_add_ps(_mm_mul_ps(v_nx_dx, h01), _mm_mul_ps(v_ny, h11)), h31), w_dx);

                const __m128 w_dy = safe_w(_mm_add_ps(_mm_add_ps(_mm_mul_ps(v_nx, h03), _mm_mul_ps(v_ny_dy, h13)), h33));
                const __m128 ex_dy = _mm_div_ps(_mm_add_ps(_mm_add_ps(_mm_mul_ps(v_nx, h00), _mm_mul_ps(v_ny_dy, h10)), h30), w_dy);
                const __m128 ey_dy = _mm_div_ps(_mm_add_ps(_mm_add_ps(_mm_mul_ps(v_nx, h01), _mm_mul_ps(v_ny_dy, h11)), h31), w_dy);

                const __m128 dxx = _mm_sub_ps(ex_dx, ex);
                const __m128 dxy = _mm_sub_ps(ey_dx, ey);
                const __m128 dyx = _mm_sub_ps(ex_dy, ex);
                const __m128 dyy = _mm_sub_ps(ey_dy, ey);
                const __m128 fp_x = _mm_max_ps(_mm_sqrt_ps(_mm_add_ps(_mm_mul_ps(dxx, dxx), _mm_mul_ps(dyx, dyx))), v_eps);
                const __m128 fp_y = _mm_max_ps(_mm_sqrt_ps(_mm_add_ps(_mm_mul_ps(dxy, dxy), _mm_mul_ps(dyy, dyy))), v_eps);

                alignas(16) float a_ex[4], a_ey[4], a_dxx[4], a_dxy[4], a_dyx[4], a_dyy[4], a_fpx[4], a_fpy[4];
                _mm_store_ps(a_ex, ex);
                _mm_store_ps(a_ey, ey);
                _mm_store_ps(a_dxx, dxx);
                _mm_store_ps(a_dxy, dxy);
                _mm_store_ps(a_dyx, dyx);
                _mm_store_ps(a_dyy, dyy);
                _mm_store_ps(a_fpx, fp_x);
                _mm_store_ps(a_fpy, fp_y);

                for (std::uint32_t l = 0U; l < lanes; ++l) {
                    const std::uint32_t cpx = px + l;
                    const float fx = static_cast<float>(cpx) + 0.5F;
                    if (inst.clip_enabled != 0U && (fx < inst.clip_rect[0] || fx > inst.clip_rect[2])) {
                        continue;
                    }
                    if (a_ex[l] < inst.bounds_min[0] - a_fpx[l] || a_ex[l] > inst.bounds_max[0] + a_fpx[l] ||
                        a_ey[l] < inst.bounds_min[1] - a_fpy[l] || a_ey[l] > inst.bounds_max[1] + a_fpy[l]) {
                        continue;
                    }
                    const float raw_cov = slug_eval_coverage(
                        cache, hdr,
                        {a_ex[l], a_ey[l]},
                        {a_dxx[l], a_dxy[l]},
                        {a_dyx[l], a_dyy[l]},
                        inst.sample_mode);
                    const float cov = slug_finalize_coverage(raw_cov, inst.extra[0], inst.flags, inst.extra[2]);
                    if (cov <= 1.0e-4F) {
                        continue;
                    }
                    const std::size_t idx = static_cast<std::size_t>(py) * width + cpx;
                    out_rgba[idx] = blend_slug_pixel(out_rgba[idx], inst.color, cov, true);
                }
            }
        }
    }
#elif defined(PROGPU_SLUG_SIMD_NEON)
    const std::size_t pixel_count = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
    std::fill_n(out_rgba, pixel_count, pack_premul_clear(clear_color));
    if (instances == nullptr || instance_count == 0U || width == 0U || height == 0U) {
        return;
    }
    const float inv_w = 2.0F / static_cast<float>(width);
    const float inv_h = 2.0F / static_cast<float>(height);
    alignas(16) const float offs_init[4] = {0.5F, 1.5F, 2.5F, 3.5F};
    const float32x4_t v_lane_offs = vld1q_f32(offs_init);
    const float32x4_t v_inv_w = vdupq_n_f32(inv_w);
    const float32x4_t v_one = vdupq_n_f32(1.0F);
    const float32x4_t v_eps = vdupq_n_f32(1.0e-5F);

    for (std::uint32_t i = 0U; i < instance_count; ++i) {
        const auto& inst = instances[i];
        if (inst.glyph_index >= cache.headers.size()) {
            continue;
        }
        const auto& hdr = cache.headers[inst.glyph_index];
        const float32x4_t h00 = vdupq_n_f32(inst.inv_transform[0]);
        const float32x4_t h10 = vdupq_n_f32(inst.inv_transform[4]);
        const float32x4_t h30 = vdupq_n_f32(inst.inv_transform[12]);
        const float32x4_t h01 = vdupq_n_f32(inst.inv_transform[1]);
        const float32x4_t h11 = vdupq_n_f32(inst.inv_transform[5]);
        const float32x4_t h31 = vdupq_n_f32(inst.inv_transform[13]);
        const float32x4_t h03 = vdupq_n_f32(inst.inv_transform[3]);
        const float32x4_t h13 = vdupq_n_f32(inst.inv_transform[7]);
        const float32x4_t h33 = vdupq_n_f32(inst.inv_transform[15]);

        auto safe_w = [&](float32x4_t w) noexcept {
            return vbslq_f32(vcltq_f32(vabsq_f32(w), v_eps), v_eps, w);
        };

        for (std::uint32_t py = 0U; py < height; ++py) {
            const float cy = static_cast<float>(py) + 0.5F;
            if (inst.clip_enabled != 0U && (cy < inst.clip_rect[1] || cy > inst.clip_rect[3])) {
                continue;
            }
            const float32x4_t v_ny = vdupq_n_f32(1.0F - cy * inv_h);
            const float32x4_t v_ny_dy = vdupq_n_f32(1.0F - (cy + 1.0F) * inv_h);

            for (std::uint32_t px = 0U; px < width; px += 4U) {
                const std::uint32_t lanes = std::min<std::uint32_t>(4U, width - px);
                const float32x4_t v_cx = vaddq_f32(vdupq_n_f32(static_cast<float>(px)), v_lane_offs);
                const float32x4_t v_nx = vsubq_f32(vmulq_f32(v_cx, v_inv_w), v_one);
                const float32x4_t v_nx_dx = vsubq_f32(vmulq_f32(vaddq_f32(v_cx, v_one), v_inv_w), v_one);

                const float32x4_t w0 = safe_w(vaddq_f32(vaddq_f32(vmulq_f32(v_nx, h03), vmulq_f32(v_ny, h13)), h33));
                const float32x4_t ex = vdivq_f32(vaddq_f32(vaddq_f32(vmulq_f32(v_nx, h00), vmulq_f32(v_ny, h10)), h30), w0);
                const float32x4_t ey = vdivq_f32(vaddq_f32(vaddq_f32(vmulq_f32(v_nx, h01), vmulq_f32(v_ny, h11)), h31), w0);

                const float32x4_t w_dx = safe_w(vaddq_f32(vaddq_f32(vmulq_f32(v_nx_dx, h03), vmulq_f32(v_ny, h13)), h33));
                const float32x4_t ex_dx = vdivq_f32(vaddq_f32(vaddq_f32(vmulq_f32(v_nx_dx, h00), vmulq_f32(v_ny, h10)), h30), w_dx);
                const float32x4_t ey_dx = vdivq_f32(vaddq_f32(vaddq_f32(vmulq_f32(v_nx_dx, h01), vmulq_f32(v_ny, h11)), h31), w_dx);

                const float32x4_t w_dy = safe_w(vaddq_f32(vaddq_f32(vmulq_f32(v_nx, h03), vmulq_f32(v_ny_dy, h13)), h33));
                const float32x4_t ex_dy = vdivq_f32(vaddq_f32(vaddq_f32(vmulq_f32(v_nx, h00), vmulq_f32(v_ny_dy, h10)), h30), w_dy);
                const float32x4_t ey_dy = vdivq_f32(vaddq_f32(vaddq_f32(vmulq_f32(v_nx, h01), vmulq_f32(v_ny_dy, h11)), h31), w_dy);

                const float32x4_t dxx = vsubq_f32(ex_dx, ex);
                const float32x4_t dxy = vsubq_f32(ey_dx, ey);
                const float32x4_t dyx = vsubq_f32(ex_dy, ex);
                const float32x4_t dyy = vsubq_f32(ey_dy, ey);
                const float32x4_t fp_x = vmaxq_f32(vsqrtq_f32(vaddq_f32(vmulq_f32(dxx, dxx), vmulq_f32(dyx, dyx))), v_eps);
                const float32x4_t fp_y = vmaxq_f32(vsqrtq_f32(vaddq_f32(vmulq_f32(dxy, dxy), vmulq_f32(dyy, dyy))), v_eps);

                alignas(16) float a_ex[4];
                alignas(16) float a_ey[4];
                alignas(16) float a_dxx[4];
                alignas(16) float a_dxy[4];
                alignas(16) float a_dyx[4];
                alignas(16) float a_dyy[4];
                alignas(16) float a_fpx[4];
                alignas(16) float a_fpy[4];
                vst1q_f32(a_ex, ex);
                vst1q_f32(a_ey, ey);
                vst1q_f32(a_dxx, dxx);
                vst1q_f32(a_dxy, dxy);
                vst1q_f32(a_dyx, dyx);
                vst1q_f32(a_dyy, dyy);
                vst1q_f32(a_fpx, fp_x);
                vst1q_f32(a_fpy, fp_y);

                for (std::uint32_t l = 0U; l < lanes; ++l) {
                    const std::uint32_t cpx = px + l;
                    const float fx = static_cast<float>(cpx) + 0.5F;
                    if (inst.clip_enabled != 0U && (fx < inst.clip_rect[0] || fx > inst.clip_rect[2])) {
                        continue;
                    }
                    if (a_ex[l] < inst.bounds_min[0] - a_fpx[l] || a_ex[l] > inst.bounds_max[0] + a_fpx[l] ||
                        a_ey[l] < inst.bounds_min[1] - a_fpy[l] || a_ey[l] > inst.bounds_max[1] + a_fpy[l]) {
                        continue;
                    }
                    const float raw_cov = slug_eval_coverage(
                        cache, hdr,
                        {a_ex[l], a_ey[l]},
                        {a_dxx[l], a_dxy[l]},
                        {a_dyx[l], a_dyy[l]},
                        inst.sample_mode);
                    const float cov = slug_finalize_coverage(raw_cov, inst.extra[0], inst.flags, inst.extra[2]);
                    if (cov <= 1.0e-4F) {
                        continue;
                    }
                    const std::size_t idx = static_cast<std::size_t>(py) * width + cpx;
                    out_rgba[idx] = blend_slug_pixel(out_rgba[idx], inst.color, cov, true);
                }
            }
        }
    }
#else
    render_scalar(cache, instances, instance_count, width, height, clear_color, out_rgba);
#endif
}

}  // namespace progpu::native::slug

struct progpu_native_slug_context final {
    WGPUDevice device = nullptr;
    WGPUQueue queue = nullptr;
    std::uint32_t execution_path = PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU;

    progpu::native::slug::GlyphCache cache;
    std::uint32_t uploaded_generation = std::numeric_limits<std::uint32_t>::max();
    std::uint64_t last_frame_uploaded_cache_bytes = 0U;
    std::uint64_t total_uploaded_cache_bytes = 0U;

    WGPUShaderModule shader = nullptr;
    WGPUBindGroupLayout render_bgl = nullptr;
    WGPUPipelineLayout render_pl = nullptr;
    WGPURenderPipeline render_pipeline = nullptr;

    WGPUBindGroupLayout compute_bgl = nullptr;
    WGPUPipelineLayout compute_pl = nullptr;
    WGPUComputePipeline compute_pipeline = nullptr;

    WGPUBuffer headers_buf = nullptr;
    WGPUBuffer bands_buf = nullptr;
    WGPUBuffer band_indices_buf = nullptr;
    WGPUBuffer curves_buf = nullptr;

    ~progpu_native_slug_context() {
        release_gpu();
    }

    void release_cache_buffers() noexcept {
        using namespace progpu::native::slug;
        release_buf(curves_buf);
        release_buf(band_indices_buf);
        release_buf(bands_buf);
        release_buf(headers_buf);
    }

    void release_gpu() noexcept {
        release_cache_buffers();
        if (compute_pipeline != nullptr) { wgpuComputePipelineRelease(compute_pipeline); compute_pipeline = nullptr; }
        if (compute_pl != nullptr) { wgpuPipelineLayoutRelease(compute_pl); compute_pl = nullptr; }
        if (compute_bgl != nullptr) { wgpuBindGroupLayoutRelease(compute_bgl); compute_bgl = nullptr; }
        if (render_pipeline != nullptr) { wgpuRenderPipelineRelease(render_pipeline); render_pipeline = nullptr; }
        if (render_pl != nullptr) { wgpuPipelineLayoutRelease(render_pl); render_pl = nullptr; }
        if (render_bgl != nullptr) { wgpuBindGroupLayoutRelease(render_bgl); render_bgl = nullptr; }
        if (shader != nullptr) { wgpuShaderModuleRelease(shader); shader = nullptr; }
        if (queue != nullptr) { wgpuQueueRelease(queue); queue = nullptr; }
        if (device != nullptr) { wgpuDeviceRelease(device); device = nullptr; }
    }

    bool init_gpu_pipelines() noexcept {
        using namespace progpu::native;
        webgpu::wgsl_source src(generated::slug_glyph_wgsl, generated::slug_glyph_wgsl_size);
        WGPUShaderModuleDescriptor sm_desc{};
        sm_desc.label = webgpu::string_view("ProGPU SlugGlyph");
        sm_desc.nextInChain = src.chain();
        shader = wgpuDeviceCreateShaderModule(device, &sm_desc);
        if (shader == nullptr) {
            return false;
        }

        if (execution_path == PROGPU_NATIVE_COMPUTE_PATH_FRAGMENT_SHADER) {
            std::array<WGPUBindGroupLayoutEntry, 6U> entries{};
            entries[0].binding = 0U; entries[0].visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment; entries[0].buffer.type = WGPUBufferBindingType_Uniform;
            entries[1].binding = 1U; entries[1].visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment; entries[1].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
            entries[2].binding = 2U; entries[2].visibility = WGPUShaderStage_Fragment; entries[2].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
            entries[3].binding = 3U; entries[3].visibility = WGPUShaderStage_Fragment; entries[3].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
            entries[4].binding = 4U; entries[4].visibility = WGPUShaderStage_Fragment; entries[4].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
            entries[5].binding = 5U; entries[5].visibility = WGPUShaderStage_Vertex | WGPUShaderStage_Fragment; entries[5].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;

            WGPUBindGroupLayoutDescriptor bgl_desc{};
            bgl_desc.entryCount = entries.size();
            bgl_desc.entries = entries.data();
            render_bgl = wgpuDeviceCreateBindGroupLayout(device, &bgl_desc);
            if (render_bgl == nullptr) {
                return false;
            }
            WGPUPipelineLayoutDescriptor pl_desc{};
            pl_desc.bindGroupLayoutCount = 1U;
            pl_desc.bindGroupLayouts = &render_bgl;
            render_pl = wgpuDeviceCreatePipelineLayout(device, &pl_desc);
            if (render_pl == nullptr) {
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
            frag.module = shader;
            frag.entryPoint = webgpu::string_view("fs_slug_glyph");
            frag.targetCount = 1U;
            frag.targets = &target;

            WGPURenderPipelineDescriptor rp_desc{};
            rp_desc.label = webgpu::string_view("ProGPU SlugGlyph RenderPipeline");
            rp_desc.layout = render_pl;
            rp_desc.vertex.module = shader;
            rp_desc.vertex.entryPoint = webgpu::string_view("vs_slug_glyph");
            rp_desc.primitive.topology = WGPUPrimitiveTopology_TriangleList;
            rp_desc.primitive.frontFace = WGPUFrontFace_CCW;
            rp_desc.primitive.cullMode = WGPUCullMode_None;
            rp_desc.multisample.count = 1U;
            rp_desc.multisample.mask = 0xFFFFFFFFU;
            rp_desc.fragment = &frag;
            render_pipeline = wgpuDeviceCreateRenderPipeline(device, &rp_desc);
            return render_pipeline != nullptr;
        }

        if (execution_path == PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE) {
            std::array<WGPUBindGroupLayoutEntry, 7U> entries{};
            entries[0].binding = 0U; entries[0].visibility = WGPUShaderStage_Compute; entries[0].buffer.type = WGPUBufferBindingType_Uniform;
            entries[1].binding = 1U; entries[1].visibility = WGPUShaderStage_Compute; entries[1].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
            entries[2].binding = 2U; entries[2].visibility = WGPUShaderStage_Compute; entries[2].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
            entries[3].binding = 3U; entries[3].visibility = WGPUShaderStage_Compute; entries[3].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
            entries[4].binding = 4U; entries[4].visibility = WGPUShaderStage_Compute; entries[4].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
            entries[5].binding = 5U; entries[5].visibility = WGPUShaderStage_Compute; entries[5].buffer.type = WGPUBufferBindingType_ReadOnlyStorage;
            entries[6].binding = 6U; entries[6].visibility = WGPUShaderStage_Compute; entries[6].buffer.type = WGPUBufferBindingType_Storage;

            WGPUBindGroupLayoutDescriptor bgl_desc{};
            bgl_desc.entryCount = entries.size();
            bgl_desc.entries = entries.data();
            compute_bgl = wgpuDeviceCreateBindGroupLayout(device, &bgl_desc);
            if (compute_bgl == nullptr) {
                return false;
            }
            WGPUPipelineLayoutDescriptor pl_desc{};
            pl_desc.bindGroupLayoutCount = 1U;
            pl_desc.bindGroupLayouts = &compute_bgl;
            compute_pl = wgpuDeviceCreatePipelineLayout(device, &pl_desc);
            if (compute_pl == nullptr) {
                return false;
            }
            WGPUComputePipelineDescriptor cp_desc{};
            cp_desc.label = webgpu::string_view("ProGPU SlugGlyph ComputePipeline");
            cp_desc.layout = compute_pl;
            cp_desc.compute.module = shader;
            cp_desc.compute.entryPoint = webgpu::string_view("cs_slug_glyph");
            compute_pipeline = wgpuDeviceCreateComputePipeline(device, &cp_desc);
            return compute_pipeline != nullptr;
        }
        return true;
    }

    bool sync_cache_to_gpu() noexcept {
        using namespace progpu::native::slug;
        last_frame_uploaded_cache_bytes = 0U;
        if (uploaded_generation == cache.generation && headers_buf != nullptr) {
            return true;
        }
        release_cache_buffers();

        const SlugGlyphHeader dummy_hdr{};
        const SlugBand dummy_band{};
        const std::uint32_t dummy_idx = 0U;
        const progpu_native_slug_curve dummy_curve{};

        const std::size_t h_bytes = cache.headers.empty() ? sizeof(dummy_hdr) : cache.headers.size() * sizeof(SlugGlyphHeader);
        const std::size_t b_bytes = cache.bands.empty() ? sizeof(dummy_band) : cache.bands.size() * sizeof(SlugBand);
        const std::size_t i_bytes = cache.band_indices.empty() ? sizeof(dummy_idx) : cache.band_indices.size() * sizeof(std::uint32_t);
        const std::size_t c_bytes = cache.curves.empty() ? sizeof(dummy_curve) : cache.curves.size() * sizeof(progpu_native_slug_curve);

        headers_buf = create_buf(device, queue, "Slug Headers", h_bytes, WGPUBufferUsage_Storage,
            cache.headers.empty() ? &dummy_hdr : cache.headers.data(), h_bytes);
        bands_buf = create_buf(device, queue, "Slug Bands", b_bytes, WGPUBufferUsage_Storage,
            cache.bands.empty() ? &dummy_band : cache.bands.data(), b_bytes);
        band_indices_buf = create_buf(device, queue, "Slug BandIndices", i_bytes, WGPUBufferUsage_Storage,
            cache.band_indices.empty() ? &dummy_idx : cache.band_indices.data(), i_bytes);
        curves_buf = create_buf(device, queue, "Slug Curves", c_bytes, WGPUBufferUsage_Storage,
            cache.curves.empty() ? &dummy_curve : cache.curves.data(), c_bytes);

        if (headers_buf == nullptr || bands_buf == nullptr ||
            band_indices_buf == nullptr || curves_buf == nullptr) {
            release_cache_buffers();
            return false;
        }

        const std::uint64_t uploaded = static_cast<std::uint64_t>(h_bytes + b_bytes + i_bytes + c_bytes);
        last_frame_uploaded_cache_bytes = uploaded;
        total_uploaded_cache_bytes += uploaded;
        uploaded_generation = cache.generation;
        return true;
    }

    progpu_native_status render_gpu(
        const std::vector<progpu::native::slug::SlugGlyphInstanceGpu>& gpu_instances,
        const float view_projection[16],
        std::uint32_t width,
        std::uint32_t height,
        float dpi_scale,
        const float clear_color[4],
        std::uint32_t* out_rgba) noexcept {
        using namespace progpu::native;
        using namespace progpu::native::slug;

        if (!sync_cache_to_gpu()) {
            return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        }

        SlugUniforms u{};
        std::memcpy(u.view_projection, view_projection, 16U * sizeof(float));
        u.viewport_size[0] = static_cast<float>(width);
        u.viewport_size[1] = static_cast<float>(height);
        u.dpi_scale = dpi_scale;
        u.instance_count = static_cast<std::uint32_t>(gpu_instances.size());
        u.target_width = width;
        u.target_height = height;

        WGPUBuffer uniforms_buf = create_buf(
            device, queue, "Slug Uniforms", sizeof(u), WGPUBufferUsage_Uniform, &u, sizeof(u));
        WGPUBuffer instances_buf = create_buf(
            device, queue, "Slug Instances",
            static_cast<std::uint64_t>(gpu_instances.size()) * sizeof(SlugGlyphInstanceGpu),
            WGPUBufferUsage_Storage,
            gpu_instances.data(),
            gpu_instances.size() * sizeof(SlugGlyphInstanceGpu));
        if (uniforms_buf == nullptr || instances_buf == nullptr) {
            release_buf(instances_buf);
            release_buf(uniforms_buf);
            return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        }

        if (execution_path == PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE) {
            const std::size_t pixel_count = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
            std::fill_n(out_rgba, pixel_count, pack_premul_clear(clear_color));
            const std::uint64_t pixel_bytes = static_cast<std::uint64_t>(pixel_count) * 4U;

            WGPUBuffer pixels_buf = create_buf(
                device, queue, "Slug ComputePixels", pixel_bytes,
                WGPUBufferUsage_Storage | WGPUBufferUsage_CopySrc, out_rgba, static_cast<std::size_t>(pixel_bytes));
            WGPUBuffer readback_buf = create_buf(
                device, queue, "Slug ComputeReadback", pixel_bytes,
                WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead);
            if (pixels_buf == nullptr || readback_buf == nullptr) {
                release_buf(readback_buf);
                release_buf(pixels_buf);
                release_buf(instances_buf);
                release_buf(uniforms_buf);
                return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
            }

            std::array<WGPUBindGroupEntry, 7U> entries{};
            entries[0].binding = 0U; entries[0].buffer = uniforms_buf; entries[0].size = sizeof(SlugUniforms);
            entries[1].binding = 1U; entries[1].buffer = headers_buf; entries[1].size = WGPU_WHOLE_SIZE;
            entries[2].binding = 2U; entries[2].buffer = bands_buf; entries[2].size = WGPU_WHOLE_SIZE;
            entries[3].binding = 3U; entries[3].buffer = band_indices_buf; entries[3].size = WGPU_WHOLE_SIZE;
            entries[4].binding = 4U; entries[4].buffer = curves_buf; entries[4].size = WGPU_WHOLE_SIZE;
            entries[5].binding = 5U; entries[5].buffer = instances_buf; entries[5].size = WGPU_WHOLE_SIZE;
            entries[6].binding = 6U; entries[6].buffer = pixels_buf; entries[6].size = WGPU_WHOLE_SIZE;

            WGPUBindGroupDescriptor bg_desc{};
            bg_desc.layout = compute_bgl;
            bg_desc.entryCount = entries.size();
            bg_desc.entries = entries.data();
            WGPUBindGroup bg = wgpuDeviceCreateBindGroup(device, &bg_desc);

            bool ok = (bg != nullptr);
            if (ok) {
                WGPUCommandEncoderDescriptor enc_desc{};
                WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(device, &enc_desc);
                if (encoder == nullptr) {
                    ok = false;
                } else {
                    WGPUComputePassDescriptor cp_desc{};
                    WGPUComputePassEncoder pass = wgpuCommandEncoderBeginComputePass(encoder, &cp_desc);
                    if (pass != nullptr) {
                        wgpuComputePassEncoderSetPipeline(pass, compute_pipeline);
                        wgpuComputePassEncoderSetBindGroup(pass, 0U, bg, 0U, nullptr);
                        wgpuComputePassEncoderDispatchWorkgroups(pass, (width + 7U) / 8U, (height + 7U) / 8U, 1U);
                        wgpuComputePassEncoderEnd(pass);
                        wgpuComputePassEncoderRelease(pass);
                    }
                    WGPUCommandBufferDescriptor cb_desc{};
                    WGPUCommandBuffer cmd = wgpuCommandEncoderFinish(encoder, &cb_desc);
                    wgpuCommandEncoderRelease(encoder);
                    if (cmd == nullptr) {
                        ok = false;
                    } else {
                        (void)webgpu::submit(queue, 1U, &cmd);
                        wgpuCommandBufferRelease(cmd);
                    }
                }
            }
            if (ok) {
                WGPUCommandEncoderDescriptor enc_desc{};
                WGPUCommandEncoder copy_enc = wgpuDeviceCreateCommandEncoder(device, &enc_desc);
                if (copy_enc == nullptr) {
                    ok = false;
                } else {
                    wgpuCommandEncoderCopyBufferToBuffer(copy_enc, pixels_buf, 0U, readback_buf, 0U, pixel_bytes);
                    WGPUCommandBufferDescriptor cb_desc{};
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
                ok = readback_buffer_sync(device, readback_buf, out_rgba, pixel_bytes);
            }

            if (bg != nullptr) { wgpuBindGroupRelease(bg); }
            release_buf(readback_buf);
            release_buf(pixels_buf);
            release_buf(instances_buf);
            release_buf(uniforms_buf);
            return ok ? PROGPU_NATIVE_STATUS_SUCCESS : PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
        }

        // Hardware Fragment Shader path (`vs_slug_glyph` / `fs_slug_glyph`)
        WGPUTextureDescriptor tex_desc{};
        tex_desc.label = webgpu::string_view("Slug Render Target");
        tex_desc.dimension = WGPUTextureDimension_2D;
        tex_desc.size = WGPUExtent3D{width, height, 1U};
        tex_desc.mipLevelCount = 1U;
        tex_desc.sampleCount = 1U;
        tex_desc.format = WGPUTextureFormat_RGBA8Unorm;
        tex_desc.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
        WGPUTexture target_tex = wgpuDeviceCreateTexture(device, &tex_desc);
        if (target_tex == nullptr) {
            release_buf(instances_buf);
            release_buf(uniforms_buf);
            return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        }
        WGPUTextureView target_view = wgpuTextureCreateView(target_tex, nullptr);

        std::array<WGPUBindGroupEntry, 6U> entries{};
        entries[0].binding = 0U; entries[0].buffer = uniforms_buf; entries[0].size = sizeof(SlugUniforms);
        entries[1].binding = 1U; entries[1].buffer = headers_buf; entries[1].size = WGPU_WHOLE_SIZE;
        entries[2].binding = 2U; entries[2].buffer = bands_buf; entries[2].size = WGPU_WHOLE_SIZE;
        entries[3].binding = 3U; entries[3].buffer = band_indices_buf; entries[3].size = WGPU_WHOLE_SIZE;
        entries[4].binding = 4U; entries[4].buffer = curves_buf; entries[4].size = WGPU_WHOLE_SIZE;
        entries[5].binding = 5U; entries[5].buffer = instances_buf; entries[5].size = WGPU_WHOLE_SIZE;

        WGPUBindGroupDescriptor bg_desc{};
        bg_desc.layout = render_bgl;
        bg_desc.entryCount = entries.size();
        bg_desc.entries = entries.data();
        WGPUBindGroup bg = wgpuDeviceCreateBindGroup(device, &bg_desc);

        const std::uint32_t row_bytes = width * 4U;
        const std::uint32_t padded_row = (row_bytes + 255U) & ~255U;
        const std::uint64_t readback_bytes =
            static_cast<std::uint64_t>(padded_row) * static_cast<std::uint64_t>(height);
        WGPUBuffer readback_buf = create_buf(
            device, queue, "Slug Target Readback", readback_bytes,
            WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead);

        bool ok = (target_view != nullptr && bg != nullptr && readback_buf != nullptr);
        if (ok) {
            WGPUCommandEncoderDescriptor enc_desc{};
            WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(device, &enc_desc);
            if (encoder == nullptr) {
                ok = false;
            } else {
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
                    wgpuRenderPassEncoderSetPipeline(rp, render_pipeline);
                    wgpuRenderPassEncoderSetBindGroup(rp, 0U, bg, 0U, nullptr);
                    wgpuRenderPassEncoderDraw(rp, 6U, static_cast<std::uint32_t>(gpu_instances.size()), 0U, 0U);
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
                    ok = false;
                } else {
                    (void)webgpu::submit(queue, 1U, &cmd);
                    wgpuCommandBufferRelease(cmd);
                }
            }
        }

        if (ok) {
            std::vector<std::uint8_t> raw(static_cast<std::size_t>(readback_bytes));
            ok = readback_buffer_sync(device, readback_buf, raw.data(), readback_bytes);
            if (ok) {
                for (std::uint32_t y = 0U; y < height; ++y) {
                    std::memcpy(
                        out_rgba + static_cast<std::size_t>(y) * width,
                        raw.data() + static_cast<std::size_t>(y) * padded_row,
                        row_bytes);
                }
            }
        }

        release_buf(readback_buf);
        if (bg != nullptr) { wgpuBindGroupRelease(bg); }
        if (target_view != nullptr) { wgpuTextureViewRelease(target_view); }
        wgpuTextureDestroy(target_tex);
        wgpuTextureRelease(target_tex);
        release_buf(instances_buf);
        release_buf(uniforms_buf);
        return ok ? PROGPU_NATIVE_STATUS_SUCCESS : PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
    }
};

extern "C" {

PROGPU_NATIVE_API progpu_native_status
progpu_native_slug_glyph_resolve_execution(
    uint32_t preference,
    uint32_t compute_supported,
    uint32_t* out_execution_path) {
    return progpu::native::slug::resolve_execution_path(
        preference, compute_supported != 0U, out_execution_path);
}

PROGPU_NATIVE_API progpu_native_status
progpu_native_slug_context_create(
    void* device_ptr,
    void* queue_ptr,
    uint32_t preference,
    progpu_native_slug_context** out_context) {
    if (out_context == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_context = nullptr;

    auto* device = static_cast<WGPUDevice>(device_ptr);
    auto* queue = static_cast<WGPUQueue>(queue_ptr);
    const bool has_gpu = (device != nullptr && queue != nullptr);
    const bool compute_supported = has_gpu &&
        progpu::native::slug::query_slug_compute_supported(device);

    std::uint32_t resolved = 0U;
    progpu_native_status st = progpu::native::slug::resolve_execution_path(
        preference, compute_supported, &resolved);
    if (st != PROGPU_NATIVE_STATUS_SUCCESS) {
        return st;
    }
    if (!has_gpu &&
        (resolved == PROGPU_NATIVE_COMPUTE_PATH_FRAGMENT_SHADER ||
         resolved == PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE)) {
        if (preference == PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO) {
            resolved = PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU;
        } else {
            return PROGPU_NATIVE_STATUS_UNSUPPORTED;
        }
    }

    auto* ctx = new (std::nothrow) progpu_native_slug_context{};
    if (ctx == nullptr) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
    ctx->execution_path = resolved;

    if (resolved == PROGPU_NATIVE_COMPUTE_PATH_FRAGMENT_SHADER ||
        resolved == PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE) {
        progpu::native::webgpu::device_add_ref(device);
        progpu::native::webgpu::queue_add_ref(queue);
        ctx->device = device;
        ctx->queue = queue;
        if (!ctx->init_gpu_pipelines()) {
            delete ctx;
            return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
        }
    }

    *out_context = ctx;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

PROGPU_NATIVE_API void
progpu_native_slug_context_destroy(
    progpu_native_slug_context* context) {
    delete context;
}

PROGPU_NATIVE_API progpu_native_status
progpu_native_slug_context_get_execution_path(
    const progpu_native_slug_context* context,
    uint32_t* out_execution_path) {
    if (context == nullptr || out_execution_path == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_execution_path = context->execution_path;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

PROGPU_NATIVE_API progpu_native_status
progpu_native_slug_context_add_glyph(
    progpu_native_slug_context* context,
    const progpu_native_slug_curve* curves,
    uint32_t curve_count,
    uint32_t fill_rule,
    uint32_t* out_glyph_index) {
    if (context == nullptr || out_glyph_index == nullptr ||
        (curve_count > 0U && curves == nullptr)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    try {
        *out_glyph_index = context->cache.add_glyph(curves, curve_count, fill_rule);
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }
}

PROGPU_NATIVE_API progpu_native_status
progpu_native_slug_context_render_rgba(
    progpu_native_slug_context* context,
    const progpu_native_slug_instance_desc* instances,
    uint32_t instance_count,
    const float view_projection[16],
    uint32_t width,
    uint32_t height,
    float dpi_scale,
    const float clear_color[4],
    uint32_t* out_rgba_pixels,
    size_t rgba_pixel_capacity,
    progpu_native_slug_glyph_counters* out_counters) {
    if (context == nullptr || view_projection == nullptr || clear_color == nullptr ||
        out_rgba_pixels == nullptr || width == 0U || height == 0U ||
        !(dpi_scale > 0.0F) || !std::isfinite(dpi_scale)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const std::size_t required = static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
    if (rgba_pixel_capacity < required) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (out_counters != nullptr &&
        out_counters->struct_size != 0U &&
        out_counters->struct_size != sizeof(progpu_native_slug_glyph_counters)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (instance_count > 0U && instances == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    context->last_frame_uploaded_cache_bytes = 0U;

    progpu_native_status st = PROGPU_NATIVE_STATUS_SUCCESS;
    if (instance_count == 0U || context->cache.headers.empty()) {
        std::fill_n(out_rgba_pixels, required, progpu::native::slug::pack_premul_clear(clear_color));
    } else {
        std::vector<progpu::native::slug::SlugGlyphInstanceGpu> gpu_instances;
        gpu_instances.reserve(instance_count);
        for (std::uint32_t i = 0U; i < instance_count; ++i) {
            const auto& desc = instances[i];
            if (desc.glyph_index >= context->cache.headers.size()) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            const auto& hdr = context->cache.headers[desc.glyph_index];
            progpu::native::slug::SlugGlyphInstanceGpu gi{};
            std::memcpy(gi.transform, desc.transform, 16U * sizeof(float));
            float mvp[16];
            progpu::native::slug::mat4_mul_col_major(view_projection, desc.transform, mvp);
            progpu::native::slug::compute_planar_inverse_homography(mvp, gi.inv_transform);
            std::memcpy(gi.color, desc.color, 4U * sizeof(float));
            gi.bounds_min[0] = hdr.bounds_min[0];
            gi.bounds_min[1] = hdr.bounds_min[1];
            gi.bounds_max[0] = hdr.bounds_max[0];
            gi.bounds_max[1] = hdr.bounds_max[1];
            gi.glyph_index = desc.glyph_index;
            gi.sample_mode = desc.sample_mode;
            gi.flags = desc.flags;
            gi.clip_enabled = desc.clip_enabled;
            std::memcpy(gi.clip_rect, desc.clip_rect, 4U * sizeof(float));
            std::memcpy(gi.extra, desc.extra, 4U * sizeof(float));
            gpu_instances.push_back(gi);
        }

        if (context->execution_path == PROGPU_NATIVE_COMPUTE_PATH_SCALAR_CPU) {
            progpu::native::slug::render_scalar(
                context->cache, gpu_instances.data(), static_cast<std::uint32_t>(gpu_instances.size()),
                width, height, clear_color, out_rgba_pixels);
        } else if (context->execution_path == PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU) {
            progpu::native::slug::render_simd(
                context->cache, gpu_instances.data(), static_cast<std::uint32_t>(gpu_instances.size()),
                width, height, clear_color, out_rgba_pixels);
        } else {
            st = context->render_gpu(
                gpu_instances, view_projection, width, height, dpi_scale, clear_color, out_rgba_pixels);
        }
    }

    if (st == PROGPU_NATIVE_STATUS_SUCCESS && out_counters != nullptr) {
        std::memset(out_counters, 0, sizeof(*out_counters));
        out_counters->struct_size = static_cast<std::uint32_t>(sizeof(*out_counters));
        out_counters->resolved_execution_path = context->execution_path;
        out_counters->cached_glyph_count = static_cast<std::uint32_t>(context->cache.headers.size());
        out_counters->instance_count = instance_count;
        out_counters->last_frame_uploaded_cache_bytes = context->last_frame_uploaded_cache_bytes;
        out_counters->total_uploaded_cache_bytes = context->total_uploaded_cache_bytes;
    }
    return st;
}

}  // extern "C"
