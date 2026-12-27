#include "progpu_native_frame_execution_common.hpp"
#include "progpu_native_fast_pipelines.hpp"
#include "progpu_native_glyph_raster_identity.hpp"
#include "progpu_native_glyph_coverage_frame.hpp"
#include "../Text/Font/progpu_native_binary_glyph_contract.hpp"

#if defined(__ARM_NEON) || defined(__ARM_NEON__) || defined(_M_ARM64)
#include <arm_neon.h>
#define PROGPU_NATIVE_GLYPH_INTRINSICS_NEON 1
#elif defined(__SSE2__) || defined(_M_X64) || \
    (defined(_M_IX86_FP) && _M_IX86_FP >= 2)
#include <emmintrin.h>
#define PROGPU_NATIVE_GLYPH_INTRINSICS_SSE2 1
#endif

namespace progpu::native::execution {

namespace {

struct cpu_roots {
    std::array<float, 3U> values{};
    std::uint32_t count = 0U;
};

struct cpu_crossing {
    float x = 0.0F;
    int direction = 0;
};

struct cpu_curve_y_metadata {
    float minimum = 0.0F;
    float maximum = 0.0F;
    float quadratic = 0.0F;
    float linear = 0.0F;
};

struct covered_sample_pair {
    std::uint32_t first = 0U;
    std::uint32_t second = 0U;
};

constexpr std::uint8_t coverage_from_sample_count(
    std::uint32_t covered_samples) noexcept {
    return static_cast<std::uint8_t>(
        (covered_samples * 255U + 32U) / 64U);
}

cpu_roots solve_quadratic_cpu(float a, float b, float c) noexcept {
    cpu_roots result{};
    if (std::abs(a) < 0.00001F) {
        if (std::abs(b) > 0.00001F) {
            result.values[0] = -c / b;
            result.count = 1U;
        }
        return result;
    }
    const float discriminant = b * b - 4.0F * a * c;
    if (discriminant == 0.0F) {
        result.values[0] = -b / (2.0F * a);
        result.count = 1U;
    } else if (discriminant > 0.0F) {
        const float root = std::sqrt(discriminant);
        result.values[0] = (-b - root) / (2.0F * a);
        result.values[1] = (-b + root) / (2.0F * a);
        result.count = 2U;
    }
    return result;
}

constexpr std::uint32_t curve_root_steps = 8U;

// A cubic crosses the sample row where the cubic with these Bernstein values
// of y - sample_y is zero. Closed-form roots lose the crossings of nearly
// straight curves to rounding, which leaves a row's winding open and draws a
// line across the glyph. The curve is split where it turns in y instead:
// whether a part crosses the row follows from the side of its two ends alone,
// neighbouring parts share an end, and the ends of the curve are compared as
// those of a line are. The crossings of a closed contour therefore cancel
// whatever the rounding is.
float cubic_value_cpu(const std::array<float, 4U>& k, float t) noexcept {
    const float s = 1.0F - t;
    return ((k[0] * s + 3.0F * k[1] * t) * s + 3.0F * k[2] * t * t) * s +
        k[3] * t * t * t;
}

// The parameters where the cubic turns, in order. One that is absent is 0.
std::array<float, 2U> cubic_turns_cpu(
    const std::array<float, 4U>& k) noexcept {
    const float d0 = k[1] - k[0];
    const float d1 = k[2] - k[1];
    const float d2 = k[3] - k[2];
    const float discriminant = d1 * d1 - d0 * d2;
    if (discriminant <= 0.0F) {
        return {0.0F, 0.0F};
    }
    // Roots of d0 (1-t)^2 + 2 d1 t (1-t) + d2 t^2 as t / (1-t), without
    // cancellation.
    const float q =
        -(d1 + (d1 >= 0.0F ? 1.0F : -1.0F) * std::sqrt(discriminant));
    const float first = q * d2 > 0.0F ? q / (q + d2) : 0.0F;
    const float second = q * d0 > 0.0F ? d0 / (d0 + q) : 0.0F;
    return {std::min(first, second), std::max(first, second)};
}

// The crossing between two parameters whose values lie on different sides of
// zero.
float cubic_root_between_cpu(
    const std::array<float, 4U>& k,
    float start,
    float end,
    bool rising) noexcept {
    float low = start;
    float high = end;
    float t = 0.5F * (start + end);
    for (std::uint32_t step = 0U; step < curve_root_steps; ++step) {
        const float value = cubic_value_cpu(k, t);
        if ((value <= 0.0F) == rising) {
            low = t;
        } else {
            high = t;
        }
        const float s = 1.0F - t;
        const float slope = 3.0F * ((k[1] - k[0]) * s * s +
            2.0F * (k[2] - k[1]) * s * t + (k[3] - k[2]) * t * t);
        const float next = t - value / (slope == 0.0F ? 1.0F : slope);
        t = slope != 0.0F && next >= low && next <= high
            ? next
            : 0.5F * (low + high);
    }
    return t;
}

bool is_winding_root_valid(
    float t,
    float derivative_y,
    float sample_y,
    float start_y,
    float end_y) noexcept {
    if (t < 0.005F) {
        return derivative_y > 0.0F
            ? sample_y >= start_y
            : derivative_y < 0.0F && sample_y < start_y;
    }
    if (t > 0.995F) {
        return derivative_y > 0.0F
            ? sample_y < end_y
            : derivative_y < 0.0F && sample_y >= end_y;
    }
    return true;
}

template<bool UseCurveMetadata, typename TVisitor>
void visit_glyph_crossings_cpu(
    float sample_y,
    const gpu_glyph_record& record,
    const progpu_native_path_segment* segments,
    const cpu_curve_y_metadata* curve_metadata,
    TVisitor&& visitor) noexcept {
    const std::uint32_t end = record.start_segment + record.segment_count;
    for (std::uint32_t index = record.start_segment;
         index < end;
         ++index) {
        const auto& segment = segments[index];
        const auto& a = segment.p0;
        const auto& b = segment.p1;
        if (segment.kind == PROGPU_NATIVE_PATH_SEGMENT_LINE) {
            if (a.y == b.y) {
                continue;
            }
            if (a.y <= sample_y && b.y > sample_y) {
                const float t = (sample_y - a.y) / (b.y - a.y);
                const float crossing_x = a.x + t * (b.x - a.x);
                visitor(crossing_x, 1);
            } else if (a.y > sample_y && b.y <= sample_y) {
                const float t = (sample_y - a.y) / (b.y - a.y);
                const float crossing_x = a.x + t * (b.x - a.x);
                visitor(crossing_x, -1);
            }
            continue;
        }

        const auto& c = segment.p2;
        if (segment.kind == PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC) {
            const float minimum_y = UseCurveMetadata
                ? curve_metadata[index].minimum
                : std::min(a.y, std::min(b.y, c.y));
            const float maximum_y = UseCurveMetadata
                ? curve_metadata[index].maximum
                : std::max(a.y, std::max(b.y, c.y));
            if (sample_y < minimum_y || sample_y > maximum_y) {
                continue;
            }
            const float qa = UseCurveMetadata
                ? curve_metadata[index].quadratic
                : a.y - 2.0F * b.y + c.y;
            const float qb = UseCurveMetadata
                ? curve_metadata[index].linear
                : 2.0F * (b.y - a.y);
            const float qc = a.y - sample_y;
            const cpu_roots roots = solve_quadratic_cpu(qa, qb, qc);
            for (std::uint32_t root_index = 0U;
                 root_index < roots.count;
                 ++root_index) {
                const float t = roots.values[root_index];
                if (t < -0.01F || t > 1.01F) {
                    continue;
                }
                const float evaluated_t = std::clamp(
                    t, 0.00001F, 0.99999F);
                const float evaluated_one_minus_t = 1.0F - evaluated_t;
                const float derivative_y =
                    2.0F * evaluated_one_minus_t * (b.y - a.y) +
                    2.0F * evaluated_t * (c.y - b.y);
                if (!is_winding_root_valid(
                        t, derivative_y, sample_y, a.y, c.y)) {
                    continue;
                }
                const float clamped_t = std::clamp(t, 0.0F, 1.0F);
                const float one_minus_t = 1.0F - clamped_t;
                const float crossing_x =
                    one_minus_t * one_minus_t * a.x +
                    2.0F * one_minus_t * clamped_t * b.x +
                    clamped_t * clamped_t * c.x;
                const int direction = derivative_y > 0.0F
                    ? 1
                    : derivative_y < 0.0F ? -1 : 0;
                if (direction != 0) {
                    visitor(crossing_x, direction);
                }
            }
            continue;
        }

        const auto& d = segment.p3;
        const float minimum_y = UseCurveMetadata
            ? curve_metadata[index].minimum
            : std::min(std::min(a.y, b.y), std::min(c.y, d.y));
        const float maximum_y = UseCurveMetadata
            ? curve_metadata[index].maximum
            : std::max(std::max(a.y, b.y), std::max(c.y, d.y));
        if (sample_y < minimum_y || sample_y > maximum_y) {
            continue;
        }
        // Bernstein values of y - sample_y and of x.
        const std::array<float, 4U> ky{
            a.y - sample_y, b.y - sample_y, c.y - sample_y, d.y - sample_y};
        const std::array<float, 4U> kx{a.x, b.x, c.x, d.x};
        const std::array<float, 2U> turns = cubic_turns_cpu(ky);
        // At most three monotone parts. The ends of the curve are compared as
        // the ends of a line are: upward [0,1), downward (0,1].
        float start = 0.0F;
        bool start_below = a.y <= sample_y;
        for (std::uint32_t part = 0U; part < 3U; ++part) {
            const bool is_last = part == 2U;
            const float part_end = is_last ? 1.0F : turns[part];
            if (part_end <= start) {
                continue;
            }
            const bool end_below = is_last
                ? d.y <= sample_y
                : cubic_value_cpu(ky, part_end) <= 0.0F;
            if (start_below != end_below) {
                // An end of the curve that lies on the row is the crossing
                // itself, as it is for a line.
                const float t = start == 0.0F && ky[0] == 0.0F
                    ? 0.0F
                    : is_last && ky[3] == 0.0F
                        ? 1.0F
                        : cubic_root_between_cpu(ky, start, part_end, start_below);
                visitor(cubic_value_cpu(kx, t), start_below ? 1 : -1);
            }
            start = part_end;
            start_below = end_below;
        }
    }
}

int glyph_winding_cpu(
    float sample_x,
    float sample_y,
    const gpu_glyph_record& record,
    const progpu_native_path_segment* segments) noexcept {
    int winding = 0;
    visit_glyph_crossings_cpu<false>(
        sample_y,
        record,
        segments,
        nullptr,
        [sample_x, &winding](float crossing_x, int direction) noexcept {
            winding += sample_x < crossing_x ? direction : 0;
        });
    return winding;
}

#if defined(PROGPU_NATIVE_GLYPH_INTRINSICS_NEON)

class intrinsic_winding_16 final {
public:
    intrinsic_winding_16(
        float first_sample_x,
        float second_sample_x,
        float sample_step) noexcept {
        const std::array<float, 4U> first_low{
            first_sample_x,
            first_sample_x + sample_step,
            first_sample_x + sample_step * 2.0F,
            first_sample_x + sample_step * 3.0F};
        const std::array<float, 4U> first_high{
            first_sample_x + sample_step * 4.0F,
            first_sample_x + sample_step * 5.0F,
            first_sample_x + sample_step * 6.0F,
            first_sample_x + sample_step * 7.0F};
        const std::array<float, 4U> second_low{
            second_sample_x,
            second_sample_x + sample_step,
            second_sample_x + sample_step * 2.0F,
            second_sample_x + sample_step * 3.0F};
        const std::array<float, 4U> second_high{
            second_sample_x + sample_step * 4.0F,
            second_sample_x + sample_step * 5.0F,
            second_sample_x + sample_step * 6.0F,
            second_sample_x + sample_step * 7.0F};
        samples_first_low_ = vld1q_f32(first_low.data());
        samples_first_high_ = vld1q_f32(first_high.data());
        samples_second_low_ = vld1q_f32(second_low.data());
        samples_second_high_ = vld1q_f32(second_high.data());
        reset_winding();
    }

    void reset_winding() noexcept {
        winding_first_low_ = vdupq_n_s32(0);
        winding_first_high_ = vdupq_n_s32(0);
        winding_second_low_ = vdupq_n_s32(0);
        winding_second_high_ = vdupq_n_s32(0);
    }

    void add_crossing(float crossing_x, int direction) noexcept {
        const float32x4_t crossing = vdupq_n_f32(crossing_x);
        const int32x4_t first_low_mask = vreinterpretq_s32_u32(
            vcltq_f32(samples_first_low_, crossing));
        const int32x4_t first_high_mask = vreinterpretq_s32_u32(
            vcltq_f32(samples_first_high_, crossing));
        const int32x4_t second_low_mask = vreinterpretq_s32_u32(
            vcltq_f32(samples_second_low_, crossing));
        const int32x4_t second_high_mask = vreinterpretq_s32_u32(
            vcltq_f32(samples_second_high_, crossing));
        if (direction > 0) {
            winding_first_low_ = vsubq_s32(
                winding_first_low_, first_low_mask);
            winding_first_high_ = vsubq_s32(
                winding_first_high_, first_high_mask);
            winding_second_low_ = vsubq_s32(
                winding_second_low_, second_low_mask);
            winding_second_high_ = vsubq_s32(
                winding_second_high_, second_high_mask);
        } else {
            winding_first_low_ = vaddq_s32(
                winding_first_low_, first_low_mask);
            winding_first_high_ = vaddq_s32(
                winding_first_high_, first_high_mask);
            winding_second_low_ = vaddq_s32(
                winding_second_low_, second_low_mask);
            winding_second_high_ = vaddq_s32(
                winding_second_high_, second_high_mask);
        }
    }

    covered_sample_pair covered_counts() const noexcept {
        const auto count = [](int32x4_t low_winding,
                              int32x4_t high_winding) noexcept {
            const int32x4_t zero = vdupq_n_s32(0);
            const uint32x4_t low = vshrq_n_u32(
                vmvnq_u32(vceqq_s32(low_winding, zero)), 31);
            const uint32x4_t high = vshrq_n_u32(
                vmvnq_u32(vceqq_s32(high_winding, zero)), 31);
            const uint32x4_t combined = vaddq_u32(low, high);
            const uint32x2_t pair = vadd_u32(
                vget_low_u32(combined),
                vget_high_u32(combined));
            return vget_lane_u32(vpadd_u32(pair, pair), 0);
        };
        return {
            count(winding_first_low_, winding_first_high_),
            count(winding_second_low_, winding_second_high_)};
    }

private:
    float32x4_t samples_first_low_{};
    float32x4_t samples_first_high_{};
    float32x4_t samples_second_low_{};
    float32x4_t samples_second_high_{};
    int32x4_t winding_first_low_{};
    int32x4_t winding_first_high_{};
    int32x4_t winding_second_low_{};
    int32x4_t winding_second_high_{};
};

class intrinsic_winding_8 final {
public:
    intrinsic_winding_8(
        float sample_x,
        float sample_step) noexcept {
        const std::array<float, 4U> low{
            sample_x,
            sample_x + sample_step,
            sample_x + sample_step * 2.0F,
            sample_x + sample_step * 3.0F};
        const std::array<float, 4U> high{
            sample_x + sample_step * 4.0F,
            sample_x + sample_step * 5.0F,
            sample_x + sample_step * 6.0F,
            sample_x + sample_step * 7.0F};
        samples_low_ = vld1q_f32(low.data());
        samples_high_ = vld1q_f32(high.data());
        reset_winding();
    }

    void reset_winding() noexcept {
        winding_low_ = vdupq_n_s32(0);
        winding_high_ = vdupq_n_s32(0);
    }

    void add_crossing(float crossing_x, int direction) noexcept {
        const float32x4_t crossing = vdupq_n_f32(crossing_x);
        const int32x4_t low_mask = vreinterpretq_s32_u32(
            vcltq_f32(samples_low_, crossing));
        const int32x4_t high_mask = vreinterpretq_s32_u32(
            vcltq_f32(samples_high_, crossing));
        if (direction > 0) {
            winding_low_ = vsubq_s32(winding_low_, low_mask);
            winding_high_ = vsubq_s32(winding_high_, high_mask);
        } else {
            winding_low_ = vaddq_s32(winding_low_, low_mask);
            winding_high_ = vaddq_s32(winding_high_, high_mask);
        }
    }

    std::uint32_t covered_count() const noexcept {
        const int32x4_t zero = vdupq_n_s32(0);
        const uint32x4_t low = vshrq_n_u32(
            vmvnq_u32(vceqq_s32(winding_low_, zero)), 31);
        const uint32x4_t high = vshrq_n_u32(
            vmvnq_u32(vceqq_s32(winding_high_, zero)), 31);
        const uint32x4_t combined = vaddq_u32(low, high);
        const uint32x2_t pair = vadd_u32(
            vget_low_u32(combined),
            vget_high_u32(combined));
        return vget_lane_u32(vpadd_u32(pair, pair), 0);
    }

private:
    float32x4_t samples_low_{};
    float32x4_t samples_high_{};
    int32x4_t winding_low_{};
    int32x4_t winding_high_{};
};

#elif defined(PROGPU_NATIVE_GLYPH_INTRINSICS_SSE2)

class intrinsic_winding_16 final {
public:
    intrinsic_winding_16(
        float first_sample_x,
        float second_sample_x,
        float sample_step) noexcept
        : samples_first_low_(_mm_setr_ps(
              first_sample_x,
              first_sample_x + sample_step,
              first_sample_x + sample_step * 2.0F,
              first_sample_x + sample_step * 3.0F)),
          samples_first_high_(_mm_setr_ps(
              first_sample_x + sample_step * 4.0F,
              first_sample_x + sample_step * 5.0F,
              first_sample_x + sample_step * 6.0F,
              first_sample_x + sample_step * 7.0F)),
          samples_second_low_(_mm_setr_ps(
              second_sample_x,
              second_sample_x + sample_step,
              second_sample_x + sample_step * 2.0F,
              second_sample_x + sample_step * 3.0F)),
          samples_second_high_(_mm_setr_ps(
              second_sample_x + sample_step * 4.0F,
              second_sample_x + sample_step * 5.0F,
              second_sample_x + sample_step * 6.0F,
              second_sample_x + sample_step * 7.0F)),
          winding_first_low_(_mm_setzero_si128()),
          winding_first_high_(_mm_setzero_si128()),
          winding_second_low_(_mm_setzero_si128()),
          winding_second_high_(_mm_setzero_si128()) {
    }

    void reset_winding() noexcept {
        winding_first_low_ = _mm_setzero_si128();
        winding_first_high_ = _mm_setzero_si128();
        winding_second_low_ = _mm_setzero_si128();
        winding_second_high_ = _mm_setzero_si128();
    }

    void add_crossing(float crossing_x, int direction) noexcept {
        const __m128 crossing = _mm_set1_ps(crossing_x);
        const __m128i first_low_mask = _mm_castps_si128(
            _mm_cmplt_ps(samples_first_low_, crossing));
        const __m128i first_high_mask = _mm_castps_si128(
            _mm_cmplt_ps(samples_first_high_, crossing));
        const __m128i second_low_mask = _mm_castps_si128(
            _mm_cmplt_ps(samples_second_low_, crossing));
        const __m128i second_high_mask = _mm_castps_si128(
            _mm_cmplt_ps(samples_second_high_, crossing));
        if (direction > 0) {
            winding_first_low_ = _mm_sub_epi32(
                winding_first_low_, first_low_mask);
            winding_first_high_ = _mm_sub_epi32(
                winding_first_high_, first_high_mask);
            winding_second_low_ = _mm_sub_epi32(
                winding_second_low_, second_low_mask);
            winding_second_high_ = _mm_sub_epi32(
                winding_second_high_, second_high_mask);
        } else {
            winding_first_low_ = _mm_add_epi32(
                winding_first_low_, first_low_mask);
            winding_first_high_ = _mm_add_epi32(
                winding_first_high_, first_high_mask);
            winding_second_low_ = _mm_add_epi32(
                winding_second_low_, second_low_mask);
            winding_second_high_ = _mm_add_epi32(
                winding_second_high_, second_high_mask);
        }
    }

    covered_sample_pair covered_counts() const noexcept {
        const auto count = [](__m128i low, __m128i high) noexcept {
            const __m128i zero = _mm_setzero_si128();
            const int zero_mask = _mm_movemask_ps(_mm_castsi128_ps(
                _mm_cmpeq_epi32(low, zero))) |
                (_mm_movemask_ps(_mm_castsi128_ps(
                    _mm_cmpeq_epi32(high, zero))) << 4);
            return 8U - static_cast<std::uint32_t>(std::popcount(
                static_cast<unsigned int>(zero_mask)));
        };
        return {
            count(winding_first_low_, winding_first_high_),
            count(winding_second_low_, winding_second_high_)};
    }

private:
    __m128 samples_first_low_{};
    __m128 samples_first_high_{};
    __m128 samples_second_low_{};
    __m128 samples_second_high_{};
    __m128i winding_first_low_{};
    __m128i winding_first_high_{};
    __m128i winding_second_low_{};
    __m128i winding_second_high_{};
};

class intrinsic_winding_8 final {
public:
    intrinsic_winding_8(
        float sample_x,
        float sample_step) noexcept
        : samples_low_(_mm_setr_ps(
              sample_x,
              sample_x + sample_step,
              sample_x + sample_step * 2.0F,
              sample_x + sample_step * 3.0F)),
          samples_high_(_mm_setr_ps(
              sample_x + sample_step * 4.0F,
              sample_x + sample_step * 5.0F,
              sample_x + sample_step * 6.0F,
              sample_x + sample_step * 7.0F)),
          winding_low_(_mm_setzero_si128()),
          winding_high_(_mm_setzero_si128()) {
    }

    void reset_winding() noexcept {
        winding_low_ = _mm_setzero_si128();
        winding_high_ = _mm_setzero_si128();
    }

    void add_crossing(float crossing_x, int direction) noexcept {
        const __m128 crossing = _mm_set1_ps(crossing_x);
        const __m128i low_mask = _mm_castps_si128(
            _mm_cmplt_ps(samples_low_, crossing));
        const __m128i high_mask = _mm_castps_si128(
            _mm_cmplt_ps(samples_high_, crossing));
        if (direction > 0) {
            winding_low_ = _mm_sub_epi32(winding_low_, low_mask);
            winding_high_ = _mm_sub_epi32(winding_high_, high_mask);
        } else {
            winding_low_ = _mm_add_epi32(winding_low_, low_mask);
            winding_high_ = _mm_add_epi32(winding_high_, high_mask);
        }
    }

    std::uint32_t covered_count() const noexcept {
        const __m128i zero = _mm_setzero_si128();
        const int zero_mask = _mm_movemask_ps(_mm_castsi128_ps(
            _mm_cmpeq_epi32(winding_low_, zero))) |
            (_mm_movemask_ps(_mm_castsi128_ps(
                _mm_cmpeq_epi32(winding_high_, zero))) << 4);
        return 8U - static_cast<std::uint32_t>(std::popcount(
            static_cast<unsigned int>(zero_mask)));
    }

private:
    __m128 samples_low_{};
    __m128 samples_high_{};
    __m128i winding_low_{};
    __m128i winding_high_{};
};

#endif

#if !defined(PROGPU_NATIVE_GLYPH_INTRINSICS_NEON) && \
    !defined(PROGPU_NATIVE_GLYPH_INTRINSICS_SSE2)
covered_sample_pair glyph_covered_samples_pair_scalar(
    float first_sample_x,
    float second_sample_x,
    float sample_step,
    std::span<const cpu_crossing> crossings) noexcept {
    covered_sample_pair covered{};
    for (std::uint32_t pixel = 0U; pixel < 2U; ++pixel) {
        for (std::uint32_t sample_x = 0U; sample_x < 8U; ++sample_x) {
            const float position =
                (pixel == 0U ? first_sample_x : second_sample_x) +
                static_cast<float>(sample_x) * sample_step;
            int winding = 0;
            for (const auto& crossing : crossings) {
                winding += position < crossing.x ? crossing.direction : 0;
            }
            (pixel == 0U ? covered.first : covered.second) +=
                winding != 0 ? 1U : 0U;
        }
    }
    return covered;
}
#endif

bool rasterize_glyph_coverage_cpu(
    std::span<const progpu_native_path_segment> segments,
    const std::vector<gpu_glyph_record>& records,
    const std::vector<gpu_glyph_uniforms>& uniforms,
    const std::vector<native_glyph_raster>& rasters,
    std::span<const std::uint32_t> raster_work_indices,
    std::uint64_t coverage_size,
    std::vector<std::byte>& coverage,
    bool use_intrinsic_simd) {
    std::vector<cpu_crossing> crossings;
    std::vector<cpu_curve_y_metadata> curve_metadata;
    try {
        coverage.assign(static_cast<std::size_t>(coverage_size), std::byte{});
        if (use_intrinsic_simd) {
            std::uint32_t maximum_segment_count = 0U;
            for (const auto glyph_index : raster_work_indices) {
                const auto& record = records[uniforms[glyph_index].glyph_index];
                maximum_segment_count = std::max(
                    maximum_segment_count,
                    record.segment_count);
            }
            crossings.reserve(
                static_cast<std::size_t>(maximum_segment_count) * 24U);
            curve_metadata.resize(segments.size());
            for (std::size_t index = 0U;
                 index < segments.size();
                 ++index) {
                const auto& segment = segments[index];
                auto& metadata = curve_metadata[index];
                const auto& a = segment.p0;
                const auto& b = segment.p1;
                const auto& c = segment.p2;
                if (segment.kind == PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC) {
                    metadata.minimum = std::min(
                        a.y, std::min(b.y, c.y));
                    metadata.maximum = std::max(
                        a.y, std::max(b.y, c.y));
                    metadata.quadratic = a.y - 2.0F * b.y + c.y;
                    metadata.linear = 2.0F * (b.y - a.y);
                } else if (segment.kind == PROGPU_NATIVE_PATH_SEGMENT_CUBIC) {
                    const auto& d = segment.p3;
                    metadata.minimum = std::min(
                        std::min(a.y, b.y), std::min(c.y, d.y));
                    metadata.maximum = std::max(
                        std::max(a.y, b.y), std::max(c.y, d.y));
                }
            }
        }
    } catch (const std::bad_alloc&) {
        return false;
    }
    for (const auto glyph_index : raster_work_indices) {
        const auto& uniform = uniforms[glyph_index];
        const auto& raster = rasters[glyph_index];
        const auto& record = records[uniform.glyph_index];
        const float inverse_scale = 1.0F / uniform.scale;
        const float glyph_sample_step = 0.125F * inverse_scale;
        for (std::uint32_t y = 0U; y < raster.height; ++y) {
            if (use_intrinsic_simd) {
                const float pixel_y = uniform.y_start +
                    static_cast<float>(y);
                std::array<std::size_t, 9U> scanline_offsets{};
                crossings.clear();
                for (std::uint32_t sample_y = 0U;
                     sample_y < 8U;
                     ++sample_y) {
                    scanline_offsets[sample_y] = crossings.size();
                    const float glyph_y = -(
                        pixel_y + 0.0625F +
                        static_cast<float>(sample_y) * 0.125F) *
                        inverse_scale;
                    visit_glyph_crossings_cpu<true>(
                        glyph_y,
                        record,
                        segments.data(),
                        curve_metadata.data(),
                        [&crossings](
                            float crossing_x,
                            int direction) noexcept {
                            crossings.push_back({crossing_x, direction});
                        });
                }
                scanline_offsets[8U] = crossings.size();
                std::uint32_t x = 0U;
                for (; x + 1U < raster.width; x += 2U) {
                    const float first_glyph_x = (
                        uniform.x_start + static_cast<float>(x) +
                        0.0625F - uniform.subpixel_x) * inverse_scale;
                    const float second_glyph_x = (
                        uniform.x_start + static_cast<float>(x + 1U) +
                        0.0625F - uniform.subpixel_x) * inverse_scale;
                    covered_sample_pair total{};
#if defined(PROGPU_NATIVE_GLYPH_INTRINSICS_NEON) || \
    defined(PROGPU_NATIVE_GLYPH_INTRINSICS_SSE2)
                    intrinsic_winding_16 winding(
                        first_glyph_x,
                        second_glyph_x,
                        glyph_sample_step);
#endif
                    for (std::uint32_t sample_y = 0U;
                         sample_y < 8U;
                         ++sample_y) {
                        const std::span<const cpu_crossing>
                            scanline_crossings =
                                std::span<const cpu_crossing>(crossings).subspan(
                                    scanline_offsets[sample_y],
                                    scanline_offsets[sample_y + 1U] -
                                        scanline_offsets[sample_y]);
#if defined(PROGPU_NATIVE_GLYPH_INTRINSICS_NEON) || \
    defined(PROGPU_NATIVE_GLYPH_INTRINSICS_SSE2)
                        winding.reset_winding();
                        for (const auto& crossing : scanline_crossings) {
                            winding.add_crossing(
                                crossing.x, crossing.direction);
                        }
                        const covered_sample_pair covered =
                            winding.covered_counts();
#else
                        const covered_sample_pair covered =
                            glyph_covered_samples_pair_scalar(
                                first_glyph_x,
                                second_glyph_x,
                                glyph_sample_step,
                                scanline_crossings);
#endif
                        total.first += covered.first;
                        total.second += covered.second;
                    }
                    const std::size_t first_offset = raster.output_offset +
                        static_cast<std::size_t>(y) *
                            raster.output_bytes_per_row + x;
                    coverage[first_offset] = static_cast<std::byte>(
                        coverage_from_sample_count(total.first));
                    coverage[first_offset + 1U] = static_cast<std::byte>(
                        coverage_from_sample_count(total.second));
                }
                if (x < raster.width) {
                    const float glyph_x = (
                        uniform.x_start + static_cast<float>(x) +
                        0.0625F - uniform.subpixel_x) * inverse_scale;
                    std::uint32_t total = 0U;
#if defined(PROGPU_NATIVE_GLYPH_INTRINSICS_NEON) || \
    defined(PROGPU_NATIVE_GLYPH_INTRINSICS_SSE2)
                    intrinsic_winding_8 winding(
                        glyph_x,
                        glyph_sample_step);
#endif
                    for (std::uint32_t sample_y = 0U;
                         sample_y < 8U;
                         ++sample_y) {
                        const std::span<const cpu_crossing>
                            scanline_crossings =
                                std::span<const cpu_crossing>(crossings).subspan(
                                    scanline_offsets[sample_y],
                                    scanline_offsets[sample_y + 1U] -
                                        scanline_offsets[sample_y]);
#if defined(PROGPU_NATIVE_GLYPH_INTRINSICS_NEON) || \
    defined(PROGPU_NATIVE_GLYPH_INTRINSICS_SSE2)
                        winding.reset_winding();
                        for (const auto& crossing : scanline_crossings) {
                            winding.add_crossing(
                                crossing.x, crossing.direction);
                        }
                        total += winding.covered_count();
#else
                        total += glyph_covered_samples_pair_scalar(
                            glyph_x,
                            glyph_x,
                            glyph_sample_step,
                            scanline_crossings).first;
#endif
                    }
                    const std::size_t offset = raster.output_offset +
                        static_cast<std::size_t>(y) *
                            raster.output_bytes_per_row + x;
                    coverage[offset] = static_cast<std::byte>(
                        coverage_from_sample_count(total));
                }
                continue;
            }
            for (std::uint32_t x = 0U; x < raster.width; ++x) {
                std::uint32_t covered_samples = 0U;
                const float pixel_x = uniform.x_start +
                    static_cast<float>(x);
                const float pixel_y = uniform.y_start +
                    static_cast<float>(y);
                const float first_glyph_x = (
                    pixel_x + 0.0625F - uniform.subpixel_x) /
                    uniform.scale;
                for (std::uint32_t sample_y = 0U;
                     sample_y < 8U;
                     ++sample_y) {
                    const float glyph_y = -(
                        pixel_y + 0.0625F +
                        static_cast<float>(sample_y) * 0.125F) /
                        uniform.scale;
                    for (std::uint32_t sample_x = 0U;
                         sample_x < 8U;
                         ++sample_x) {
                        const float glyph_x = first_glyph_x +
                            static_cast<float>(sample_x) * glyph_sample_step;
                        covered_samples += glyph_winding_cpu(
                            glyph_x,
                            glyph_y,
                            record,
                            segments.data()) != 0
                            ? 1U
                            : 0U;
                    }
                }
                const std::size_t offset = raster.output_offset +
                    static_cast<std::size_t>(y) *
                        raster.output_bytes_per_row + x;
                coverage[offset] = static_cast<std::byte>(
                    coverage_from_sample_count(covered_samples));
            }
        }
    }
    return true;
}

} // namespace

progpu_native_status render_glyphs(
    progpu_native_engine* engine,
    const progpu_native_glyph_frame* frame,
    progpu_native_glyph_frame_metrics* metrics) {
    const progpu::native::webgpu::dispatch_scope dispatch_scope(
        engine == nullptr ? nullptr : &engine->webgpu_dispatch);
    clear_metrics(metrics);
    if (engine == nullptr || frame == nullptr ||
        frame->struct_size < offsetof(progpu_native_glyph_frame, draw_state) ||
        frame->width == 0U || frame->height == 0U ||
        !std::isfinite(frame->dpi_scale) || frame->dpi_scale <= 0.0F ||
        frame->target_view == 0U ||
        (frame->outline_count != 0U && frame->outlines == nullptr) ||
        (frame->segment_count != 0U && frame->segments == nullptr) ||
        (frame->glyph_count != 0U && frame->glyphs == nullptr) ||
        (frame->flags &
            ~(PROGPU_NATIVE_GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH |
              PROGPU_NATIVE_GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD)) != 0U ||
        (((frame->flags &
                PROGPU_NATIVE_GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD) != 0U) !=
            (frame->content_revision != 0U)) ||
        !progpu::native::is_finite(frame->clear_color)) {
        return engine == nullptr
            ? PROGPU_NATIVE_STATUS_INVALID_ARGUMENT
            : engine->fail(
                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                "The positioned glyph frame descriptor is invalid.");
    }
    resolved_draw_state draw_state{};
    const auto* requested_draw_state =
        frame->struct_size >= sizeof(progpu_native_glyph_frame)
            ? frame->draw_state
            : nullptr;
    if (!resolve_draw_state(
            requested_draw_state,
            frame->target_view,
            frame->width,
            frame->height,
            frame->dpi_scale,
            draw_state)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The positioned glyph frame draw state is invalid.");
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "The native renderer must be used from its owner thread.");
    }
    if (!engine->compiled->glyph_draw_active) {
        engine->release_semantic_render_bundle();
        engine->compiled->glyph_gpu_scene_hash = 0U;
    }
    reset_layer_metrics(*engine);
    if (frame->outline_count > (1U << 20U) ||
        frame->segment_count > (1U << 24U) ||
        frame->glyph_count > (1U << 24U)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The positioned glyph batch exceeds the native safety bound.");
    }
    bool use_group_layer = false;
    bool group_cache_hit = false;
    const auto group_status = prepare_group_layer(
        *engine,
        layer_family::glyph,
        frame->width,
        frame->height,
        frame->dpi_scale,
        reinterpret_cast<WGPUTextureView>(frame->target_view),
        frame->clear_color,
        draw_state,
        use_group_layer,
        group_cache_hit);
    if (group_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return group_status;
    }
    if (group_cache_hit) {
        if (metrics != nullptr && metrics->struct_size >=
                sizeof(progpu_native_glyph_frame_metrics)) {
            metrics->submission_count = engine->submission_count;
        }
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }

    const bool retain_compiled_payload =
        (frame->flags &
            PROGPU_NATIVE_GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD) != 0U;
    // The instances of a compiled scene name tiles of the atlas epoch they were
    // built in: another compiled scene (a retained group's) may have started a new
    // epoch since, with the raster cache valid for its own payload.
    const bool compiled_payload_hit = retain_compiled_payload &&
        engine->compiled->glyph_cache_valid &&
        engine->compiled->glyph_atlas_epoch == engine->glyph_atlas_cache.epoch() &&
        engine->glyph_raster_cache_valid &&
        engine->glyph_raster_generation == engine->glyph_atlas_generation &&
        engine->compiled->glyph_content_revision == frame->content_revision &&
        engine->compiled->glyph_dpi_scale == frame->dpi_scale;
    // A scene names the outlines registered with the engine by serial, one per
    // outline of its glyph page (zero: the page carries the outline). Such an
    // outline has no segments in the frame; the registry holds them.
    const std::uint64_t* outline_entries = nullptr;
    if (engine->compiled->glyph_draw_active &&
        !engine->compiled->glyph_cache.outline_entries.empty()) {
        if (engine->compiled->glyph_cache.outline_entries.size() !=
                frame->outline_count) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The registered outlines of a glyph page do not match its outlines.");
        }
        outline_entries = engine->compiled->glyph_cache.outline_entries.data();
    }
    const std::size_t outline_entry_count =
        outline_entries != nullptr ? frame->outline_count : 0U;
    // Exact, bounded native byte comparisons avoid hash-collision admission.
    // Scale, phase, bounds and segment offsets are part of the owned payload;
    // glyph positions, colors and brushes only change the instance upload.
    const bool raster_payload_hit = retain_compiled_payload &&
        engine->glyph_raster_cache_valid &&
        engine->glyph_raster_generation == engine->glyph_atlas_generation &&
        engine->glyph_raster_dpi_scale == frame->dpi_scale &&
        engine->glyph_raster_outlines.size() == frame->outline_count &&
        engine->glyph_raster_segments.size() == frame->segment_count &&
        engine->glyph_raster_entries.size() == outline_entry_count &&
        engine->glyph_rasters.size() == frame->outline_count &&
        (compiled_payload_hit ||
            (semantic::scene_bytes_equal(
                std::as_bytes(std::span(engine->glyph_raster_outlines)),
                std::as_bytes(std::span(frame->outlines, frame->outline_count))) &&
             semantic::scene_bytes_equal(
                std::as_bytes(std::span(engine->glyph_raster_segments)),
                std::as_bytes(std::span(frame->segments, frame->segment_count))) &&
             semantic::scene_bytes_equal(
                std::as_bytes(std::span(engine->glyph_raster_entries)),
                std::as_bytes(std::span(outline_entries, outline_entry_count)))));
    const bool rebuild_rasters = !compiled_payload_hit && !raster_payload_hit;
    std::vector<gpu_glyph_record> records;
    std::vector<gpu_glyph_uniforms> uniforms;
    std::vector<std::uint32_t> raster_work_indices;
    bool has_binary_glyphs = false;
    bool has_vector_glyphs = false;
    std::uint64_t coverage_staging_bytes = 0U;
    std::uint64_t outline_upload_bytes = 0U;
    std::uint32_t rasterized_glyph_count = 0U;
    std::uint32_t required_atlas_size = engine->glyph_atlas_size;
    // A scene keeps the coverage of its glyphs in the atlas across raster
    // rebuilds: an outline the atlas cache holds is not rasterized again and
    // keeps its tile. A direct glyph frame owns the atlas for its payload and
    // packs it from the origin, as before.
    const bool persistent_atlas = engine->compiled->glyph_draw_active;
    // `hash` is the content hash of an outline the frame carries; an outline
    // registered with the engine is kept by `serial` instead.
    struct pending_atlas_tile {
        std::uint32_t outline_index;
        std::uint64_t hash;
        std::uint64_t serial;
    };
    std::vector<pending_atlas_tile> pending_atlas_tiles;
    // The segments the raster work of this call reads. A frame without
    // registered outlines reads its own array; otherwise the segments of the
    // outlines that need coverage are gathered here, registered or carried.
    std::vector<progpu_native_path_segment> work_segments;
    std::span<const progpu_native_path_segment> raster_segments(
        frame->segments, frame->segment_count);
    glyph_atlas_cursor atlas_cursor{};

    if (!compiled_payload_hit) {
        engine->compiled->glyph_cache_valid = false;
        engine->compiled->glyph_gpu_cache_valid = false;
        engine->compiled->upright_glyphs_direct = false;
        try {
            engine->compiled->glyph_instances.clear();
            engine->compiled->glyph_source_alphas.clear();
            engine->compiled->upright_glyph_instances.clear();

            if (rebuild_rasters) {
                engine->glyph_raster_cache_valid = false;
                records.reserve(frame->outline_count);
                uniforms.reserve(frame->outline_count);
                raster_work_indices.reserve(frame->outline_count);
                std::unordered_map<hashed_glyph_raster_identity, std::uint32_t,
                    hashed_glyph_raster_identity_hash> shared_rasters;
                shared_rasters.reserve(frame->outline_count);
                engine->glyph_rasters.clear();
                engine->glyph_rasters.reserve(frame->outline_count);
                if (!persistent_atlas ||
                    engine->glyph_raster_dpi_scale != frame->dpi_scale) {
                    // The direct frame overwrites the tiles a scene kept. A
                    // scene at another DPI scale rasterizes its coverage
                    // again: the tiles made for the scale of the last frame
                    // are dropped here, and that scale is replaced when this
                    // frame is encoded, so they are dropped once per change.
                    engine->glyph_atlas_cache.clear();
                }
                for (std::size_t index = 0U;
                     index < frame->segment_count;
                     ++index) {
                    const auto& segment = frame->segments[index];
                    if (!progpu::native::text::valid_glyph_scan_segment(segment)) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                            "A glyph segment kind, point, or reserved field is invalid.");
                    }
                }

                std::uint32_t output_offset = 0U;
                // At most two rounds: when the tiles the atlas keeps leave no
                // room for the new ones at its largest size, the atlas starts
                // over and the frame is packed alone.
                for (bool packed = false; !packed;) {
                records.clear();
                uniforms.clear();
                raster_work_indices.clear();
                shared_rasters.clear();
                pending_atlas_tiles.clear();
                engine->glyph_rasters.clear();
                has_binary_glyphs = false;
                has_vector_glyphs = false;
                output_offset = 0U;
                required_atlas_size = engine->glyph_atlas_size;
                atlas_cursor = engine->glyph_atlas_cache.cursor();
                bool atlas_full = false;
                for (std::size_t index = 0U;
                     index < frame->outline_count;
                     ++index) {
                    const auto& outline = frame->outlines[index];
                    const std::uint64_t serial = outline_entries != nullptr
                        ? outline_entries[index]
                        : 0U;
                    const progpu::native::glyph_outline_registry::entry*
                        registered = nullptr;
                    if (serial != 0U) {
                        registered = engine->glyph_outlines->get(serial);
                        if (registered == nullptr) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                                "A glyph page names a glyph outline that is no longer registered with the engine.");
                        }
                    }
                    if ((registered == nullptr &&
                            (outline.segment_count == 0U ||
                                outline.segment_offset > frame->segment_count ||
                                outline.segment_count >
                                    frame->segment_count -
                                        outline.segment_offset)) ||
                        (registered != nullptr &&
                            (outline.segment_count != 0U ||
                                outline.segment_offset != 0U)) ||
                        !std::isfinite(outline.min_x) ||
                        !std::isfinite(outline.min_y) ||
                        !std::isfinite(outline.max_x) ||
                        !std::isfinite(outline.max_y) ||
                        outline.max_x <= outline.min_x ||
                        outline.max_y <= outline.min_y ||
                        !std::isfinite(outline.raster_scale) ||
                        outline.raster_scale <= 0.0F ||
                        !std::isfinite(outline.subpixel_x) ||
                        outline.subpixel_x < 0.0F ||
                        outline.subpixel_x > 0.75F ||
                        std::abs(
                            outline.subpixel_x * 4.0F -
                            std::round(outline.subpixel_x * 4.0F)) > 0.0001F) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                            "A glyph outline range, bound, scale, or phase is invalid.");
                    }
                    const float scaled_min_x =
                        outline.min_x * outline.raster_scale;
                    // A registered outline was validated when it was
                    // registered and is vector coverage; its bytes are not
                    // read here.
                    const auto original_segments = registered != nullptr
                        ? std::span<const progpu_native_path_segment>(
                            registered->segments)
                        : std::span(frame->segments, frame->segment_count).subspan(
                            outline.segment_offset, outline.segment_count);
                    if (registered == nullptr &&
                        !progpu::native::text::valid_glyph_scan_outline(outline, original_segments))
                        return engine->fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                            "A glyph scan descriptor, contour partition, or physical raster frame is invalid.");
                    const bool binary = registered == nullptr &&
                        original_segments.front().pad0 != 0U;
                    if (binary && (engine->engine_flags & (PROGPU_NATIVE_ENGINE_GLYPH_RASTER_SHADER_FALLBACK |
                            PROGPU_NATIVE_ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK |
                            PROGPU_NATIVE_ENGINE_GLYPH_SCALAR_CPU_FALLBACK |
                            PROGPU_NATIVE_ENGINE_NO_COMPUTE_RASTER_FALLBACK)) != 0U)
                        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                            "Binary glyph scan conversion requires native compute; vector coverage is not a substitute.");
                    has_binary_glyphs = has_binary_glyphs || binary;
                    has_vector_glyphs = has_vector_glyphs || !binary;
                    const float scaled_min_y =
                        -outline.max_y * outline.raster_scale;
                    const float scaled_max_x =
                        outline.max_x * outline.raster_scale;
                    const float scaled_max_y =
                        -outline.min_y * outline.raster_scale;
                    const float x_start = std::floor(scaled_min_x) - path_padding;
                    const float y_start = std::floor(scaled_min_y) - path_padding;
                    const double width_value =
                        std::ceil(scaled_max_x) + path_padding - x_start;
                    const double height_value =
                        std::ceil(scaled_max_y) + path_padding - y_start;
                    if (!std::isfinite(width_value) ||
                        !std::isfinite(height_value) ||
                        width_value <= 0.0 || height_value <= 0.0 ||
                        width_value > native_max_atlas_size - 4U ||
                        height_value > native_max_atlas_size - 4U) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_UNSUPPORTED,
                            "A glyph exceeds the bounded native atlas tile size.");
                    }
                    const auto width = static_cast<std::uint32_t>(width_value);
                    const auto height = static_cast<std::uint32_t>(height_value);
                    records.push_back({
                        static_cast<std::uint32_t>(outline.segment_offset),
                        static_cast<std::uint32_t>(original_segments.size()),
                        outline.min_x, outline.min_y, outline.max_x, outline.max_y,
                        binary ? 1U : 0U, 0U});
                    // The raster identity of a registered outline is its
                    // serial, scale and phase: the page names each of them
                    // once, and no segment byte is hashed or compared.
                    std::uint64_t identity_hash = 0U;
                    const glyph_atlas_tile* kept_tile = nullptr;
                    if (registered != nullptr) {
                        kept_tile = engine->glyph_atlas_cache.find(
                            glyph_atlas_key{
                                serial,
                                std::bit_cast<std::uint32_t>(
                                    outline.raster_scale),
                                std::bit_cast<std::uint32_t>(
                                    outline.subpixel_x)});
                    } else {
                        const auto identity = make_hashed_glyph_raster_identity(
                            make_glyph_raster_identity(outline, original_segments));
                        const auto [entry, inserted] = shared_rasters.try_emplace(
                            identity, static_cast<std::uint32_t>(index));
                        if (!inserted) {
                            // Keep one source-indexed raster descriptor and uniform
                            // slot per outline. Only exact coverage work is shared;
                            // original positioned glyphs, style and draw order remain.
                            engine->glyph_rasters.push_back(engine->glyph_rasters[entry->second]);
                            uniforms.push_back(uniforms[entry->second]);
                            continue;
                        }
                        identity_hash = identity.hash;
                        if (persistent_atlas) {
                            kept_tile = engine->glyph_atlas_cache.find(
                                identity.hash, identity.identity);
                        }
                    }
                    const std::uint32_t output_bytes_per_row = align_up(
                        width,
                        webgpu_copy_row_alignment);
                    if (persistent_atlas) {
                        if (const auto* tile = kept_tile) {
                            // The coverage is in the atlas: no raster work.
                            ++engine->glyph_census.tiles_reused;
                            engine->glyph_rasters.push_back({
                                tile->atlas_x,
                                tile->atlas_y,
                                tile->width,
                                tile->height,
                                0U,
                                output_bytes_per_row,
                                tile->x_start,
                                tile->y_start
                            });
                            uniforms.push_back({
                                tile->x_start,
                                tile->y_start,
                                outline.raster_scale,
                                static_cast<std::uint32_t>(index),
                                0U,
                                output_bytes_per_row / 4U,
                                tile->width,
                                tile->height,
                                outline.subpixel_x,
                                static_cast<float>(tile->atlas_x),
                                static_cast<float>(tile->atlas_y),
                                0.0F
                            });
                            continue;
                        }
                    }
                    std::uint32_t atlas_x = 0U;
                    std::uint32_t atlas_y = 0U;
                    if (!place_glyph_atlas_tile(
                            atlas_cursor,
                            width,
                            height,
                            native_max_atlas_size,
                            required_atlas_size,
                            atlas_x,
                            atlas_y)) {
                        if (engine->glyph_atlas_cache.empty()) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                                "The retained native glyph set does not fit the bounded atlas.");
                        }
                        atlas_full = true;
                        break;
                    }
                    raster_work_indices.push_back(static_cast<std::uint32_t>(index));
                    if (persistent_atlas) {
                        pending_atlas_tiles.push_back({
                            static_cast<std::uint32_t>(index),
                            identity_hash,
                            serial});
                    }
                    output_offset = align_up(
                        output_offset,
                        webgpu_copy_offset_alignment);
                    const std::uint64_t next_output =
                        static_cast<std::uint64_t>(output_offset) +
                        static_cast<std::uint64_t>(output_bytes_per_row) * height;
                    if (next_output >
                        std::numeric_limits<std::uint32_t>::max()) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                            "The glyph coverage staging batch exceeds 4 GiB.");
                    }
                    engine->glyph_rasters.push_back({
                        atlas_x,
                        atlas_y,
                        width,
                        height,
                        output_offset,
                        output_bytes_per_row,
                        x_start,
                        y_start
                    });
                    uniforms.push_back({
                        x_start,
                        y_start,
                        outline.raster_scale,
                        static_cast<std::uint32_t>(index),
                        output_offset / 4U,
                        output_bytes_per_row / 4U,
                        width,
                        height,
                        outline.subpixel_x,
                        static_cast<float>(atlas_x),
                        static_cast<float>(atlas_y),
                        0.0F
                    });
                    output_offset = static_cast<std::uint32_t>(next_output);
                }
                if (atlas_full) {
                    // Nothing was written yet: forget the tiles before any of
                    // them is overwritten.
                    progpu::native::count(
                        &progpu::native::frame_counter_values::glyph_atlas_evictions);
                    engine->glyph_atlas_cache.clear();
                    continue;
                }
                packed = true;
                }
                coverage_staging_bytes = output_offset;
                rasterized_glyph_count = static_cast<std::uint32_t>(
                    raster_work_indices.size());
                if (outline_entries != nullptr) {
                    // Gather the segments of the outlines that need coverage,
                    // in work order, and point their records at the copy. The
                    // other records are not read by the raster work.
                    std::uint64_t work_segment_count = 0U;
                    for (const auto index : raster_work_indices) {
                        work_segment_count += records[index].segment_count;
                    }
                    if (work_segment_count >
                            std::numeric_limits<std::uint32_t>::max()) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                            "The glyph raster work exceeds the segment index range.");
                    }
                    work_segments.reserve(
                        static_cast<std::size_t>(work_segment_count));
                    for (const auto index : raster_work_indices) {
                        auto& record = records[index];
                        const auto* registered =
                            engine->glyph_outlines->get(outline_entries[index]);
                        const auto* source = registered != nullptr
                            ? registered->segments.data()
                            : frame->segments + record.start_segment;
                        record.start_segment =
                            static_cast<std::uint32_t>(work_segments.size());
                        work_segments.insert(
                            work_segments.end(),
                            source,
                            source + record.segment_count);
                    }
                    raster_segments = work_segments;
                }
                if (retain_compiled_payload) {
                    engine->glyph_raster_outlines.resize(frame->outline_count);
                    engine->glyph_raster_segments.resize(frame->segment_count);
                    engine->glyph_raster_entries.assign(
                        outline_entries,
                        outline_entries + outline_entry_count);
                    if (frame->outline_count != 0U) {
                        std::memcpy(engine->glyph_raster_outlines.data(), frame->outlines,
                            frame->outline_count * sizeof(progpu_native_glyph_outline));
                    }
                    if (frame->segment_count != 0U) {
                        std::memcpy(engine->glyph_raster_segments.data(), frame->segments,
                            frame->segment_count * sizeof(progpu_native_path_segment));
                    }
                }
            }

            const auto append_glyph96 = [&](std::size_t index) -> progpu_native_status {
                const auto& glyph = frame->glyphs[index];
                const bool has_color_bitmap =
                    engine->compiled->glyph_draw_active &&
                    engine->compiled->glyph_cache.color_bitmap_indices.size() ==
                        frame->glyph_count &&
                    engine->compiled->glyph_cache.color_bitmap_indices[index] !=
                        PROGPU_NATIVE_SCENE_NO_INDEX;
                const std::uint32_t color_bitmap_index = has_color_bitmap
                    ? engine->compiled->glyph_cache.color_bitmap_indices[index]
                    : PROGPU_NATIVE_SCENE_NO_INDEX;
                if ((engine->engine_flags & PROGPU_NATIVE_ENGINE_TRUSTED_SCENE_STREAM) == 0U &&
                    ((!has_color_bitmap &&
                        glyph.outline_index >= frame->outline_count) ||
                    (has_color_bitmap &&
                        (color_bitmap_index >= engine->compiled->glyph_cache
                                .color_bitmaps.size() ||
                            color_bitmap_index >= engine->compiled->glyph_cache
                                .color_rasters.size())) ||
                    glyph.reserved != 0U || glyph.reserved2 != 0.0F ||
                    !progpu::native::is_finite(glyph.position) ||
                    !progpu::native::is_finite(glyph.basis_x) ||
                    !progpu::native::is_finite(glyph.basis_y) ||
                    !progpu::native::is_finite(glyph.color) ||
                    !std::isfinite(glyph.atlas_to_logical_scale) ||
                    glyph.atlas_to_logical_scale <= 0.0F ||
                    !std::isfinite(glyph.bold_offset) ||
                    !std::isfinite(glyph.italic_skew))) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                        "A positioned glyph reference or presentation value is invalid.");
                }
                gpu_glyph_instance instance{};
                std::memcpy(
                    instance.snapped_logical_position,
                    &glyph.position,
                    sizeof(glyph.position));
                std::memcpy(
                    instance.basis_x,
                    &glyph.basis_x,
                    sizeof(glyph.basis_x));
                std::memcpy(
                    instance.basis_y,
                    &glyph.basis_y,
                    sizeof(glyph.basis_y));
                if (has_color_bitmap) {
                    const auto& bitmap = engine->compiled->glyph_cache
                        .color_bitmaps[color_bitmap_index];
                    const auto& raster = engine->compiled->glyph_cache
                        .color_rasters[color_bitmap_index];
                    instance.bear_size[0] = bitmap.bear_x;
                    instance.bear_size[1] = bitmap.bear_y;
                    instance.bear_size[2] = bitmap.render_width > 0.0F
                        ? bitmap.render_width
                        : static_cast<float>(bitmap.width);
                    instance.bear_size[3] = bitmap.render_height > 0.0F
                        ? bitmap.render_height
                        : static_cast<float>(bitmap.height);
                    instance.texture_coordinates[0] =
                        static_cast<float>(raster.atlas_x);
                    instance.texture_coordinates[1] =
                        static_cast<float>(raster.atlas_y);
                    instance.texture_coordinates[2] =
                        static_cast<float>(raster.atlas_x + bitmap.width);
                    instance.texture_coordinates[3] =
                        static_cast<float>(raster.atlas_y + bitmap.height);
                } else {
                    const auto& raster =
                        engine->glyph_rasters[glyph.outline_index];
                    instance.bear_size[0] = raster.x_start;
                    instance.bear_size[1] = raster.y_start;
                    instance.bear_size[2] = static_cast<float>(raster.width);
                    instance.bear_size[3] = static_cast<float>(raster.height);
                    instance.texture_coordinates[0] =
                        static_cast<float>(raster.atlas_x);
                    instance.texture_coordinates[1] =
                        static_cast<float>(raster.atlas_y);
                    instance.texture_coordinates[2] =
                        static_cast<float>(raster.atlas_x + raster.width);
                    instance.texture_coordinates[3] =
                        static_cast<float>(raster.atlas_y + raster.height);
                }
                std::memcpy(
                    instance.color,
                    &glyph.color,
                    sizeof(glyph.color));
                instance.color[3] *= draw_state.opacity;
                instance.scale_bold_italic_flags[0] =
                    glyph.atlas_to_logical_scale;
                instance.scale_bold_italic_flags[1] = glyph.bold_offset;
                instance.scale_bold_italic_flags[2] = glyph.italic_skew;
                instance.scale_bold_italic_flags[3] =
                    has_color_bitmap ? 8.0F : 0.0F;
                const bool has_semantic_style =
                    engine->compiled->glyph_draw_active &&
                    engine->compiled->glyph_cache.style_indices.size() ==
                        frame->glyph_count &&
                    engine->compiled->glyph_cache.style_indices[index] !=
                        PROGPU_NATIVE_SCENE_NO_INDEX;
                if (has_semantic_style) {
                    const auto style_index =
                        engine->compiled->glyph_cache.style_indices[index];
                    if (style_index >=
                        engine->compiled->text_style_cache.styles.size()) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "A retained semantic text style index is invalid.");
                    }
                    instance.brush_index = static_cast<float>(style_index);
                    instance.scale_bold_italic_flags[3] += 16.0F * static_cast<float>(
                        engine->compiled->text_style_cache.styles[style_index].coverage_transfer);
                } else {
                    instance.brush_index = -1.0F;
                }
                instance.clip_packed = (engine->compiled->glyph_draw_active &&
                    engine->compiled->glyph_cache.inline_clips.size() == frame->glyph_count)
                    ? engine->compiled->glyph_cache.inline_clips[index]
                    : 0U;
                if (engine->compiled->glyph_draw_active &&
                    engine->compiled->glyph_cache.paint_indices.size() == frame->glyph_count &&
                    engine->compiled->glyph_cache.paint_indices[index] != PROGPU_NATIVE_SCENE_NO_INDEX) {
                    const auto paint_index = engine->compiled->glyph_cache.paint_indices[index];
                    if (paint_index >= engine->compiled->glyph_cache.paints.size() ||
                        engine->compiled->glyph_cache.rendering_modes.size() != frame->glyph_count ||
                        engine->compiled->glyph_cache.rendering_modes[index] > PROGPU_NATIVE_SCENE_TEXT_ALIASED)
                        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "An original hinted glyph paint occurrence is incomplete.");
                    instance.clip_packed = paint_index;
                    instance.scale_bold_italic_flags[3] =
                        engine->compiled->glyph_cache.rendering_modes[index] == PROGPU_NATIVE_SCENE_TEXT_ALIASED
                        ? -1.0F : 16.0F * static_cast<float>(
                            engine->compiled->glyph_cache.paints[paint_index].coverage_transfer);
                }
                engine->compiled->glyph_instances.push_back(instance);
                engine->compiled->glyph_source_alphas.push_back(glyph.color.a);
                return PROGPU_NATIVE_STATUS_SUCCESS;
            };

            bool hybrid_upright_eligible =
                engine->semantic_prepare_only &&
                !engine->semantic_compile_only &&
                !engine->compiled->late_translation &&
                engine->compiled->glyph_draw_active &&
                !use_group_layer &&
                (engine->native_text_upright_pipeline != nullptr ||
                    ensure_native_text_upright_pipeline(*engine)) &&
                frame->dpi_scale > 0.0F &&
                frame->glyph_count != 0U &&
                engine->compiled->glyph_cache.paints.empty() &&
                engine->compiled->glyph_cache.style_indices.size() == frame->glyph_count &&
                engine->compiled->glyph_cache.inline_clips.size() == frame->glyph_count &&
                engine->compiled->glyph_cache.paint_indices.size() == frame->glyph_count &&
                engine->compiled->glyph_cache.color_bitmap_indices.size() == frame->glyph_count;
            if (hybrid_upright_eligible) {
                std::size_t draw_total = 0U;
                for (const auto& draw : engine->compiled->glyph_cache.draws) {
                    draw_total += draw.instance_count;
                }
                hybrid_upright_eligible = draw_total == frame->glyph_count;
            }
            if (hybrid_upright_eligible) {
                const bool trusted =
                    (engine->engine_flags & PROGPU_NATIVE_ENGINE_TRUSTED_SCENE_STREAM) != 0U;
                const float inv_dpi = 1.0F / frame->dpi_scale;
                const auto* const style_indices = engine->compiled->glyph_cache.style_indices.data();
                const auto* const inline_clips = engine->compiled->glyph_cache.inline_clips.data();
                const auto* const paint_indices = engine->compiled->glyph_cache.paint_indices.data();
                const auto* const color_bitmaps = engine->compiled->glyph_cache.color_bitmap_indices.data();
                const auto* const styles = engine->compiled->text_style_cache.styles.data();
                const std::size_t style_count = engine->compiled->text_style_cache.styles.size();
                const auto* const rasters = engine->glyph_rasters.data();
                const std::size_t raster_count = engine->glyph_rasters.size();
                auto& out_upright = engine->compiled->upright_glyph_instances;
                if (frame->glyph_count > out_upright.capacity()) {
                    out_upright.reserve(frame->glyph_count);
                }
                std::size_t src_cursor = 0U;
                for (auto& draw : engine->compiled->glyph_cache.draws) {
                    const std::size_t src_first = src_cursor;
                    const std::size_t src_count = draw.instance_count;
                    src_cursor += src_count;
                    bool draw_upright_ok = draw.uses_inline_clip &&
                        draw.paint_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                        src_count != 0U;
                    if (draw_upright_ok) {
                        const std::size_t upright_start = out_upright.size();
                        out_upright.resize(upright_start + src_count);
                        auto* const dst = out_upright.data() + upright_start;
                        for (std::size_t offset = 0U; offset < src_count; ++offset) {
                            const std::size_t index = src_first + offset;
                            const auto& glyph = frame->glyphs[index];
                            const std::uint32_t style_idx = style_indices[index];
                            const float sx = glyph.basis_x.x * glyph.atlas_to_logical_scale;
                            const float sy = glyph.basis_y.y * glyph.atlas_to_logical_scale;
                            if (color_bitmaps[index] != PROGPU_NATIVE_SCENE_NO_INDEX ||
                                paint_indices[index] != PROGPU_NATIVE_SCENE_NO_INDEX ||
                                style_idx == PROGPU_NATIVE_SCENE_NO_INDEX ||
                                style_idx >= style_count || style_idx > 0xFFFFFU ||
                                !(glyph.basis_x.x > 0.0F) || glyph.basis_x.y != 0.0F ||
                                glyph.basis_y.x != 0.0F || !(glyph.basis_y.y > 0.0F) ||
                                !(glyph.atlas_to_logical_scale > 0.0F) ||
                                !std::isfinite(sx) || !std::isfinite(sy) ||
                                !(sx > 0.0F) || !(sy > 0.0F) ||
                                glyph.bold_offset != 0.0F || glyph.italic_skew != 0.0F ||
                                glyph.outline_index >= raster_count ||
                                (!trusted && (glyph.reserved != 0U || glyph.reserved2 != 0.0F ||
                                    !progpu::native::is_finite(glyph.position) ||
                                    !progpu::native::is_finite(glyph.color)))) {
                                draw_upright_ok = false;
                                break;
                            }
                            const auto& st = styles[style_idx];
                            if (st.text_rendering_mode == PROGPU_NATIVE_SCENE_TEXT_CLEARTYPE ||
                                st.coverage_transfer > 255U) {
                                draw_upright_ok = false;
                                break;
                            }
                            const auto& raster = rasters[glyph.outline_index];
                            if (raster.width == 0U || raster.height == 0U ||
                                raster.atlas_x > 65535U || raster.atlas_y > 65535U ||
                                raster.width > 65535U || raster.height > 65535U) {
                                draw_upright_ok = false;
                                break;
                            }
                            const bool unit_scale = sx == 1.0F && sy == 1.0F;
                            progpu::native::gpu_upright_glyph_instance u{};
                            u.pos_xy[0] = glyph.position.x + raster.x_start * inv_dpi * sx;
                            u.pos_xy[1] = glyph.position.y + raster.y_start * inv_dpi * sy;
                            u.atlas_xy = raster.atlas_x | (raster.atlas_y << 16U);
                            u.atlas_wh = raster.width | (raster.height << 16U);
                            u.style_packed = style_idx | (st.coverage_transfer << 20U);
                            u.color_rgba8 = unit_scale ? 0U : std::bit_cast<std::uint32_t>(sx);
                            u.clip_packed = inline_clips[index];
                            u.flags = unit_scale ? 0U : std::bit_cast<std::uint32_t>(sy);
                            dst[offset] = u;
                        }
                        if (draw_upright_ok) {
                            draw.first_instance = static_cast<std::uint32_t>(upright_start);
                            draw.uses_upright_fast = true;
                            continue;
                        }
                        out_upright.resize(upright_start);
                    }
                    const std::size_t g96_start = engine->compiled->glyph_instances.size();
                    for (std::size_t offset = 0U; offset < src_count; ++offset) {
                        const auto status = append_glyph96(src_first + offset);
                        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                            return status;
                        }
                    }
                    draw.first_instance = static_cast<std::uint32_t>(g96_start);
                    draw.uses_upright_fast = false;
                }
                if (engine->compiled->glyph_instances.empty() && !out_upright.empty()) {
                    engine->compiled->upright_glyphs_direct = true;
                } else if (!engine->compiled->glyph_instances.empty() &&
                    !out_upright.empty() && out_upright.size() < 64U) {
                    // For tiny mixed frames (< 64 upright glyphs alongside rotated,
                    // color-bitmap, or ClearType glyphs), keep all glyphs in the
                    // unified 96-byte vertex stream so a single draw call handles
                    // the span without an extra pipeline switch.
                    out_upright.clear();
                    engine->compiled->glyph_instances.clear();
                    engine->compiled->glyph_source_alphas.clear();
                    engine->compiled->glyph_instances.reserve(frame->glyph_count);
                    engine->compiled->glyph_source_alphas.reserve(frame->glyph_count);
                    std::size_t reset_cursor = 0U;
                    for (auto& draw : engine->compiled->glyph_cache.draws) {
                        draw.first_instance = static_cast<std::uint32_t>(reset_cursor);
                        draw.uses_upright_fast = false;
                        reset_cursor += draw.instance_count;
                    }
                    for (std::size_t index = 0U; index < frame->glyph_count; ++index) {
                        const auto status = append_glyph96(index);
                        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                            return status;
                        }
                    }
                }
            } else {
                if (engine->compiled->glyph_draw_active) {
                    std::size_t reset_cursor = 0U;
                    for (auto& draw : engine->compiled->glyph_cache.draws) {
                        draw.first_instance = static_cast<std::uint32_t>(reset_cursor);
                        draw.uses_upright_fast = false;
                        reset_cursor += draw.instance_count;
                    }
                }
                engine->compiled->glyph_instances.reserve(frame->glyph_count);
                engine->compiled->glyph_source_alphas.reserve(frame->glyph_count);
                for (std::size_t index = 0U; index < frame->glyph_count; ++index) {
                    const auto status = append_glyph96(index);
                    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return status;
                    }
                }
            }

            if (retain_compiled_payload) {
                engine->compiled->glyph_content_revision = frame->content_revision;
                engine->compiled->glyph_dpi_scale = frame->dpi_scale;
                engine->compiled->glyph_opacity = draw_state.opacity;
                engine->compiled->glyph_payload_hash_stale = true;
                engine->compiled->glyph_cache_valid = true;
            }
        } catch (const std::bad_alloc&) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The native positioned glyph batch could not be allocated.");
        }
    }

    const bool opacity_changed = compiled_payload_hit &&
        engine->compiled->glyph_opacity != draw_state.opacity;
    if (opacity_changed) {
        if (engine->compiled->glyph_source_alphas.size() !=
            engine->compiled->glyph_instances.size()) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The retained glyph opacity cache is inconsistent.");
        }
        for (std::size_t index = 0U;
             index < engine->compiled->glyph_instances.size();
             ++index) {
            engine->compiled->glyph_instances[index].color[3] =
                engine->compiled->glyph_source_alphas[index] * draw_state.opacity;
        }
        engine->compiled->glyph_opacity = draw_state.opacity;
        engine->compiled->glyph_payload_hash_stale = true;
    }

    const std::uint32_t atlas_generation_before =
        engine->glyph_atlas_generation;
    if (engine->glyph_atlas_texture == nullptr) {
        while (engine->glyph_atlas_size < required_atlas_size) {
            engine->glyph_atlas_size *= 2U;
            ++engine->glyph_atlas_growth_count;
            progpu::native::count(
                &progpu::native::frame_counter_values::glyph_atlas_growths);
        }
    }
    const bool glyph_raster_shader_fallback = engine->glyph_uses_raster_shader();
    const bool glyph_cpu_fallback =
        (engine->engine_flags &
            (PROGPU_NATIVE_ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK |
             PROGPU_NATIVE_ENGINE_GLYPH_SCALAR_CPU_FALLBACK)) != 0U;
    const bool glyph_intrinsic_simd_fallback =
        (engine->engine_flags &
            PROGPU_NATIVE_ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK) != 0U;
    if (!create_glyph_resources(*engine, has_vector_glyphs && !glyph_cpu_fallback) ||
        (has_binary_glyphs && !create_binary_glyph_resources(*engine)) ||
        !resize_glyph_atlas(
            *engine,
            required_atlas_size,
            persistent_atlas && !engine->glyph_atlas_cache.empty())) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native glyph atlas WebGPU resources could not be created.");
    }
#if defined(PROGPU_NATIVE_DAWN_ABI) && defined(__APPLE__)
    // Direct uncached glyph frames overwrite the atlas and instance buffer in
    // place after a previous submission. On paravirtualized macOS Metal + Dawn,
    // reusing the previous frame's glyph atlas texture and instance buffer
    // across consecutive unretained RenderGlyphs submissions can drop the
    // overwritten frame contents. Reallocating the unretained atlas/instance
    // buffer and re-uploading frame uniforms makes repeated uncached direct
    // glyph frames self-contained without affecting retained scenes or
    // persistent glyph atlases.
    const bool refresh_unretained_dawn_glyph_resources =
        !retain_compiled_payload &&
        !persistent_atlas &&
        !engine->semantic_compile_only &&
        !engine->semantic_prepare_only &&
        engine->submission_count != 0U;
    if (refresh_unretained_dawn_glyph_resources &&
        engine->glyph_atlas_texture != nullptr &&
        engine->glyph_atlas_generation == atlas_generation_before &&
        !recreate_glyph_atlas(*engine)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native glyph atlas WebGPU resources could not be refreshed.");
    }
#endif
    if (rebuild_rasters && frame->outline_count != 0U &&
        engine->glyph_atlas_generation == atlas_generation_before) {
        ++engine->glyph_atlas_generation;
    }
    const std::uint64_t instance_bytes = engine->compiled->glyph_instances.size() *
        sizeof(gpu_glyph_instance);
    const bool upload_instances =
        !compiled_payload_hit || !engine->compiled->glyph_gpu_cache_valid ||
        opacity_changed;
#if defined(PROGPU_NATIVE_DAWN_ABI) && defined(__APPLE__)
    if (refresh_unretained_dawn_glyph_resources && instance_bytes != 0U) {
        if (engine->compiled->text_vertex_buffer != nullptr) {
            wgpuBufferRelease(engine->compiled->text_vertex_buffer);
            engine->compiled->text_vertex_buffer = nullptr;
            engine->compiled->text_vertex_buffer_size = 0U;
            engine->compiled->text_vertex_mirror.invalidate();
            engine->compiled->glyph_gpu_cache_valid = false;
        }
        engine->analytic_uniform_cache_valid = false;
    }
#endif
    if (instance_bytes != 0U &&
        !engine->ensure_text_vertex_buffer(instance_bytes)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The native positioned glyph instance buffer could not be allocated.");
    }
    bool uploaded_uniforms = false;
    bool canonical_glyph_coverage_frame = false;
    std::uint64_t instance_upload_bytes = 0U;
    if (instance_bytes != 0U) {
        gpu_uniforms frame_uniforms = create_uniforms(
            frame->width,
            frame->height,
            frame->dpi_scale);
        // This owned pass explicitly encodes the frame's physical viewport.
        // Semantic preparation/layer paths bind their own actual-pass uniforms.
        if (!engine->semantic_prepare_only &&
            !engine->compiled->glyph_draw_active && !use_group_layer) {
            canonical_glyph_coverage_frame = certify_root_glyph_coverage_frame(frame_uniforms,
                frame->width, frame->height, 0.0F, 0.0F,
                static_cast<float>(frame->width),
                static_cast<float>(frame->height));
        }
        // A retained group's compile draws nothing: the root pass of its tree
        // writes the frame uniforms, and its instances when it draws them from
        // the group's own buffer (step 20).
        uploaded_uniforms = !engine->semantic_compile_only &&
            engine->upload_uniform_if_changed(
                engine->analytic_uniform_buffer,
                frame_uniforms,
                engine->cached_analytic_uniforms,
                engine->analytic_uniform_cache_valid);
        if (upload_instances && (engine->semantic_compile_only || engine->semantic_prepare_only)) {
            engine->compiled->own_glyphs_pending = true;
            engine->compiled->glyph_gpu_cache_valid = retain_compiled_payload;
        } else if (upload_instances && !retain_compiled_payload) {
            wgpuQueueWriteBuffer(
                engine->queue,
                engine->compiled->text_vertex_buffer,
                0U,
                engine->compiled->glyph_instances.data(),
                instance_bytes);
            engine->compiled->text_vertex_mirror.invalidate();
            instance_upload_bytes = instance_bytes;
            engine->compiled->glyph_gpu_cache_valid = false;
        } else if (upload_instances) {
            instance_upload_bytes = engine->compiled->text_vertex_mirror.upload(
                std::span(reinterpret_cast<const std::byte*>(engine->compiled->glyph_instances.data()),
                    static_cast<std::size_t>(instance_bytes)),
                [engine](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                    wgpuQueueWriteBuffer(engine->queue, engine->compiled->text_vertex_buffer, offset, data, size);
                },
                engine->counted_uploads);
            engine->compiled->glyph_gpu_cache_valid = retain_compiled_payload;
        }
    } else if (engine->compiled->upright_glyphs_direct) {
        if (!engine->semantic_compile_only &&
            engine->analytic_uniform_buffer != nullptr) {
            const gpu_uniforms frame_uniforms = create_uniforms(
                frame->width,
                frame->height,
                frame->dpi_scale);
            uploaded_uniforms = engine->upload_uniform_if_changed(
                engine->analytic_uniform_buffer,
                frame_uniforms,
                engine->cached_analytic_uniforms,
                engine->analytic_uniform_cache_valid);
        }
        engine->compiled->glyph_gpu_cache_valid = retain_compiled_payload;
    }
    // A rebuild whose outlines are all in the atlas has no raster work.
    const bool raster_work = rebuild_rasters && !raster_work_indices.empty();
    progpu_native_engine::raster_resource_lease temporary_lease(
        *engine, raster_work);
    auto& temporary = temporary_lease.get();
    std::vector<std::byte> uniform_bytes;
    std::vector<gpu_glyph_record> work_records;
    std::vector<std::byte> cpu_coverage;
    if (raster_work) {
        if (glyph_cpu_fallback) {
            if (!rasterize_glyph_coverage_cpu(
                    raster_segments,
                    records,
                    uniforms,
                    engine->glyph_rasters,
                    raster_work_indices,
                    coverage_staging_bytes,
                    cpu_coverage,
                    glyph_intrinsic_simd_fallback)) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                    "The native CPU glyph coverage arena could not be allocated.");
            }
            for (const auto raster_index : raster_work_indices) {
                const auto& raster = engine->glyph_rasters[raster_index];
                progpu::native::webgpu::image_copy_texture destination{};
                destination.texture = engine->glyph_atlas_texture;
                destination.origin = {raster.atlas_x, raster.atlas_y, 0U};
                destination.aspect = WGPUTextureAspect_All;
                progpu::native::webgpu::texture_data_layout layout{};
                layout.bytesPerRow = raster.output_bytes_per_row;
                layout.rowsPerImage = raster.height;
                const WGPUExtent3D extent{
                    raster.width,
                    raster.height,
                    1U};
                const std::size_t source_bytes =
                    static_cast<std::size_t>(raster.output_bytes_per_row) *
                        (raster.height - 1U) + raster.width;
                wgpuQueueWriteTexture(
                    engine->queue,
                    &destination,
                    cpu_coverage.data() + raster.output_offset,
                    source_bytes,
                    &layout,
                    &extent);
            }
            outline_upload_bytes = coverage_staging_bytes;
        } else {
        // The raster work names only the outlines that need coverage: their
        // uniforms, records and segments are uploaded, in work order, and not
        // those of the outlines the atlas already holds. A uniform names its
        // record by its place in that order.
        const std::size_t uniform_stride = glyph_raster_shader_fallback
            ? sizeof(gpu_glyph_uniforms)
            : 256U;
        try {
            uniform_bytes.resize(raster_work_indices.size() * uniform_stride);
            work_records.reserve(raster_work_indices.size());
            if (outline_entries == nullptr) {
                // The segments are the frame's: gather those of the work. (With
                // registered outlines they were gathered above.)
                std::size_t work_segment_count = 0U;
                for (const auto index : raster_work_indices) {
                    work_segment_count += records[index].segment_count;
                }
                work_segments.reserve(work_segment_count);
            }
        } catch (const std::bad_alloc&) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The glyph uniform staging arena could not be allocated.");
        }
        const float glyph_atlas_edge = static_cast<float>(engine->glyph_atlas_size);
        for (std::size_t work = 0U; work < raster_work_indices.size(); ++work) {
            const auto index = raster_work_indices[work];
            auto record = records[index];
            if (outline_entries == nullptr) {
                const auto first = raster_segments.begin() + record.start_segment;
                record.start_segment = static_cast<std::uint32_t>(work_segments.size());
                work_segments.insert(work_segments.end(), first, first + record.segment_count);
            }
            work_records.push_back(record);
            auto uniform = uniforms[index];
            uniform.glyph_index = static_cast<std::uint32_t>(work);
            if (glyph_raster_shader_fallback) {
                uniform.pad2 = glyph_atlas_edge;
            }
            std::memcpy(
                uniform_bytes.data() + work * uniform_stride,
                &uniform,
                sizeof(gpu_glyph_uniforms));
        }
        raster_segments = work_segments;
        const auto staging_buffer = [&engine, &temporary](
            const char* label,
            std::uint64_t size,
            progpu::native::webgpu::buffer_usage_flags usage) -> WGPUBuffer {
            return engine->acquire_raster_staging(temporary, label, size, usage);
        };
        temporary.uniforms = staging_buffer(
            glyph_raster_shader_fallback
                ? "ProGPU native glyph raster batch uniforms"
                : "ProGPU native glyph uniform ring",
            uniform_bytes.size(),
            (glyph_raster_shader_fallback
                ? WGPUBufferUsage_Storage
                : WGPUBufferUsage_Uniform) | WGPUBufferUsage_CopyDst);
        temporary.records = staging_buffer(
            "ProGPU native glyph records",
            work_records.size() * sizeof(gpu_glyph_record),
            WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
        temporary.segments = staging_buffer(
            "ProGPU native glyph segments",
            raster_segments.size() * sizeof(progpu_native_path_segment),
            WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
        if (!glyph_raster_shader_fallback) {
            temporary.coverage = staging_buffer(
                "ProGPU native glyph coverage staging",
                coverage_staging_bytes,
                WGPUBufferUsage_Storage | WGPUBufferUsage_CopySrc | WGPUBufferUsage_CopyDst);
            if (has_binary_glyphs)
                temporary.binary_horizontal = staging_buffer("ProGPU native binary horizontal glyph coverage",
                    coverage_staging_bytes, WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
        }
        if (temporary.uniforms == nullptr || temporary.records == nullptr ||
            temporary.segments == nullptr ||
            (!glyph_raster_shader_fallback && temporary.coverage == nullptr) ||
            (has_binary_glyphs && temporary.binary_horizontal == nullptr)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The native glyph raster staging buffers could not be allocated.");
        }
        const std::uint64_t record_bytes = work_records.size() *
            sizeof(gpu_glyph_record);
        const std::uint64_t segment_bytes = raster_segments.size() *
            sizeof(progpu_native_path_segment);
        wgpuQueueWriteBuffer(
            engine->queue,
            temporary.uniforms,
            0U,
            uniform_bytes.data(),
            uniform_bytes.size());
        wgpuQueueWriteBuffer(
            engine->queue,
            temporary.records,
            0U,
            work_records.data(),
            record_bytes);
        wgpuQueueWriteBuffer(
            engine->queue,
            temporary.segments,
            0U,
            raster_segments.data(),
            segment_bytes);
        outline_upload_bytes = uniform_bytes.size() +
            record_bytes + segment_bytes;
        const std::array<WGPUBindGroupEntry, 4U> entries{{
            {nullptr, 0U, temporary.uniforms, 0U,
                sizeof(gpu_glyph_uniforms), nullptr, nullptr},
            {nullptr, 1U, temporary.records, 0U,
                record_bytes, nullptr, nullptr},
            {nullptr, 2U, temporary.segments, 0U,
                segment_bytes, nullptr, nullptr},
            {nullptr, 3U, temporary.coverage, 0U,
                coverage_staging_bytes, nullptr, nullptr}
        }};
        const std::array<WGPUBindGroupEntry, 3U> fallback_entries{{
            {nullptr, 5U, temporary.uniforms, 0U,
                uniform_bytes.size(), nullptr, nullptr},
            {nullptr, 1U, temporary.records, 0U,
                record_bytes, nullptr, nullptr},
            {nullptr, 2U, temporary.segments, 0U,
                segment_bytes, nullptr, nullptr}
        }};
        WGPUBindGroupDescriptor bind_group_descriptor{};
        bind_group_descriptor.label = progpu::native::webgpu::string_view(
            glyph_raster_shader_fallback
                ? "ProGPU native glyph raster shader bind group"
                : "ProGPU native glyph raster bind group");
        bind_group_descriptor.layout = glyph_raster_shader_fallback
            ? engine->glyph_raster_fallback_layout
            : engine->glyph_raster_layout;
        bind_group_descriptor.entryCount = glyph_raster_shader_fallback
            ? fallback_entries.size()
            : entries.size();
        bind_group_descriptor.entries = glyph_raster_shader_fallback
            ? fallback_entries.data()
            : entries.data();
        if (has_vector_glyphs)
            temporary.bind_group = wgpuDeviceCreateBindGroup(engine->device, &bind_group_descriptor);
        if (has_vector_glyphs && temporary.bind_group == nullptr) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native glyph raster bind group could not be created.");
        }
        if (has_binary_glyphs) {
            std::array<WGPUBindGroupEntry, 5U> binary_entries{};
            std::copy(entries.begin(), entries.end(), binary_entries.begin());
            binary_entries[4] = {nullptr, 4U, temporary.binary_horizontal, 0U,
                coverage_staging_bytes, nullptr, nullptr};
            bind_group_descriptor.layout = engine->binary_glyph_pipelines.binding_layout;
            bind_group_descriptor.entryCount = binary_entries.size();
            bind_group_descriptor.entries = binary_entries.data();
            temporary.binary_bind_group = wgpuDeviceCreateBindGroup(engine->device, &bind_group_descriptor);
            if (temporary.binary_bind_group == nullptr)
                return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "The native binary glyph raster bind group could not be created.");
        }
        }
    }

    const bool owns_encoder = engine->semantic_encoder == nullptr;
    WGPUCommandEncoder encoder = engine->semantic_encoder;
    WGPUCommandEncoderDescriptor encoder_descriptor{};
    encoder_descriptor.label = progpu::native::webgpu::string_view("ProGPU native positioned glyph frame encoder");
    if (owns_encoder) {
        encoder = wgpuDeviceCreateCommandEncoder(
            engine->device,
            &encoder_descriptor);
    }
    if (encoder == nullptr) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native positioned glyph command encoder could not be created.");
    }
    if (temporary.bind_group != nullptr || temporary.binary_bind_group != nullptr) {
        if (glyph_raster_shader_fallback) {
            WGPURenderPassColorAttachment color_attachment{};
            progpu::native::webgpu::initialize_color_attachment(
                color_attachment);
            color_attachment.view = engine->glyph_atlas_texture_view;
            color_attachment.loadOp = WGPULoadOp_Load;
            color_attachment.storeOp = WGPUStoreOp_Store;
            WGPURenderPassDescriptor render_descriptor{};
            render_descriptor.label =
                progpu::native::webgpu::string_view(
                    "ProGPU native glyph raster shader fallback pass");
            render_descriptor.colorAttachmentCount = 1U;
            render_descriptor.colorAttachments = &color_attachment;
            WGPURenderPassEncoder render_pass =
                wgpuCommandEncoderBeginRenderPass(
                    encoder,
                    &render_descriptor);
            if (render_pass == nullptr) {
                if (owns_encoder) {
                    wgpuCommandEncoderRelease(encoder);
                }
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "The native glyph raster shader pass could not be created.");
            }
            wgpuRenderPassEncoderSetPipeline(
                render_pass,
                engine->glyph_raster_fallback_pipeline);
            wgpuRenderPassEncoderSetBindGroup(
                render_pass,
                0U,
                temporary.bind_group,
                0U,
                nullptr);
            wgpuRenderPassEncoderDraw(
                render_pass,
                6U,
                static_cast<std::uint32_t>(raster_work_indices.size()),
                0U,
                0U);
            wgpuRenderPassEncoderEnd(render_pass);
            wgpuRenderPassEncoderRelease(render_pass);
        } else {
        // Pooled coverage staging buffers may hold bytes from an earlier frame;
        // zero the active range on the GPU before dispatching the glyph passes.
        if (temporary.coverage != nullptr && coverage_staging_bytes > 0U) {
            wgpuCommandEncoderClearBuffer(encoder, temporary.coverage, 0U, coverage_staging_bytes);
        }
        if (temporary.binary_horizontal != nullptr && coverage_staging_bytes > 0U) {
            wgpuCommandEncoderClearBuffer(encoder, temporary.binary_horizontal, 0U, coverage_staging_bytes);
        }
        WGPUComputePassDescriptor compute_descriptor{};
        compute_descriptor.label = progpu::native::webgpu::string_view("ProGPU native glyph coverage pass");
        WGPUComputePassEncoder compute_pass =
            wgpuCommandEncoderBeginComputePass(encoder, &compute_descriptor);
        if (compute_pass == nullptr) {
            if (owns_encoder) {
                wgpuCommandEncoderRelease(encoder);
            }
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native glyph compute pass could not be created.");
        }
        WGPUComputePipeline bound_compute_pipeline = nullptr;
        for (std::size_t work = 0U; work < raster_work_indices.size(); ++work) {
            const auto index = raster_work_indices[work];
            const std::uint32_t dynamic_offset = static_cast<std::uint32_t>(work) * 256U;
            const bool binary = records[index].pad0 != 0U;
            wgpuComputePassEncoderSetBindGroup(
                compute_pass,
                0U,
                binary ? temporary.binary_bind_group : temporary.bind_group,
                1U,
                &dynamic_offset);
            const auto& raster = engine->glyph_rasters[index];
            if (binary) {
                if (bound_compute_pipeline != engine->binary_glyph_pipelines.horizontal) {
                    wgpuComputePassEncoderSetPipeline(compute_pass, engine->binary_glyph_pipelines.horizontal);
                    bound_compute_pipeline = engine->binary_glyph_pipelines.horizontal;
                }
                engine->dispatch_compute(compute_pass, engine->binary_glyph_pipelines.horizontal, 1U, raster.height, 1U);
                if (bound_compute_pipeline != engine->binary_glyph_pipelines.vertical) {
                    wgpuComputePassEncoderSetPipeline(compute_pass, engine->binary_glyph_pipelines.vertical);
                    bound_compute_pipeline = engine->binary_glyph_pipelines.vertical;
                }
                engine->dispatch_compute(compute_pass, engine->binary_glyph_pipelines.vertical, 1U, raster.width, 1U);
                continue;
            }
            if (bound_compute_pipeline != engine->glyph_raster_pipeline) {
                wgpuComputePassEncoderSetPipeline(compute_pass, engine->glyph_raster_pipeline);
                bound_compute_pipeline = engine->glyph_raster_pipeline;
            }
            engine->dispatch_compute(
                compute_pass,
                engine->glyph_raster_pipeline,
                (raster.width + 63U) / 64U,
                (raster.height + 15U) / 16U,
                1U);
        }
        wgpuComputePassEncoderEnd(compute_pass);
        wgpuComputePassEncoderRelease(compute_pass);
        for (const auto raster_index : raster_work_indices) {
            const auto& raster = engine->glyph_rasters[raster_index];
            progpu::native::webgpu::image_copy_buffer source{};
            source.buffer = temporary.coverage;
            source.layout.offset = raster.output_offset;
            source.layout.bytesPerRow = raster.output_bytes_per_row;
            source.layout.rowsPerImage = raster.height;
            progpu::native::webgpu::image_copy_texture destination{};
            destination.texture = engine->glyph_atlas_texture;
            destination.origin = {raster.atlas_x, raster.atlas_y, 0U};
            destination.aspect = WGPUTextureAspect_All;
            const WGPUExtent3D extent{raster.width, raster.height, 1U};
            wgpuCommandEncoderCopyBufferToTexture(
                encoder,
                &source,
                &destination,
                &extent);
        }
        }
    }

    const std::uint32_t selected_first_instance =
        engine->compiled->glyph_draw_active
        ? engine->compiled->glyph_first_instance
        : 0U;
    const std::uint32_t selected_instance_count =
        engine->compiled->glyph_draw_active
        ? engine->compiled->glyph_instance_count
        : static_cast<std::uint32_t>(engine->compiled->glyph_instances.size());
    if (!engine->semantic_prepare_only) {
    WGPURenderPassColorAttachment color_attachment{};
    progpu::native::webgpu::initialize_color_attachment(color_attachment);
    color_attachment.view = use_group_layer
        ? engine->layer_texture_view
        : reinterpret_cast<WGPUTextureView>(frame->target_view);
    color_attachment.loadOp = !use_group_layer &&
            engine->semantic_load_target
        ? WGPULoadOp_Load
        : WGPULoadOp_Clear;
    color_attachment.storeOp = WGPUStoreOp_Store;
    color_attachment.clearValue = use_group_layer
        ? WGPUColor{0.0, 0.0, 0.0, 0.0}
        : WGPUColor{
            frame->clear_color.r,
            frame->clear_color.g,
            frame->clear_color.b,
            frame->clear_color.a};
    WGPURenderPassDescriptor pass_descriptor{};
    pass_descriptor.label = progpu::native::webgpu::string_view("ProGPU native positioned glyph pass");
    pass_descriptor.colorAttachmentCount = 1U;
    pass_descriptor.colorAttachments = &color_attachment;
    WGPURenderPassEncoder pass = wgpuCommandEncoderBeginRenderPass(
        encoder,
        &pass_descriptor);
    if (pass == nullptr) {
        if (owns_encoder) {
            wgpuCommandEncoderRelease(encoder);
        }
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native positioned glyph render pass could not be created.");
    }
    if (selected_first_instance > engine->compiled->glyph_instances.size() ||
        selected_instance_count >
            engine->compiled->glyph_instances.size() - selected_first_instance) {
        wgpuRenderPassEncoderEnd(pass);
        wgpuRenderPassEncoderRelease(pass);
        if (owns_encoder) {
            wgpuCommandEncoderRelease(encoder);
        }
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic glyph packed-page draw range is invalid.");
    }
    if (canonical_glyph_coverage_frame) {
        // target_view is borrowed: do not infer its viewport from opaque view
        // identity. Encode the actual mapping certified by the owned uniforms.
        wgpuRenderPassEncoderSetViewport(pass, 0.0F, 0.0F,
            static_cast<float>(frame->width),
            static_cast<float>(frame->height), 0.0F, 1.0F);
    }
    if (selected_instance_count != 0U && draw_state.opacity != 0.0F &&
        (use_group_layer || draw_state.has_drawable_clip)) {
        if (engine->text_pipeline == nullptr && !create_text_pipeline(*engine)) {
            wgpuRenderPassEncoderEnd(pass);
            wgpuRenderPassEncoderRelease(pass);
            if (owns_encoder) {
                wgpuCommandEncoderRelease(encoder);
            }
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native positioned glyph pipeline could not be created.");
        }
        if (!use_group_layer) {
            apply_scissor(pass, draw_state);
        }
        wgpuRenderPassEncoderSetPipeline(pass, engine->text_pipeline);
        wgpuRenderPassEncoderSetBindGroup(
            pass, 0U, engine->compiled->text_uniform_bind_group, 0U, nullptr);
        wgpuRenderPassEncoderSetBindGroup(
            pass, 1U, engine->text_atlas_bind_group, 0U, nullptr);
        wgpuRenderPassEncoderSetVertexBuffer(
            pass,
            0U,
            engine->compiled->text_vertex_buffer,
            0U,
            instance_bytes);
        wgpuRenderPassEncoderDraw(
            pass,
            6U,
            selected_instance_count,
            0U,
            selected_first_instance);
    }
    wgpuRenderPassEncoderEnd(pass);
    wgpuRenderPassEncoderRelease(pass);
    if (use_group_layer) {
        engine->last_layer_metrics.content_pass_count = 1U;
        if (!encode_group_effect(
                *engine,
                encoder,
                draw_state,
                frame->dpi_scale) ||
            !encode_layer_composite(
                *engine,
                encoder,
                reinterpret_cast<WGPUTextureView>(frame->target_view),
                frame->clear_color,
                draw_state)) {
            if (owns_encoder) {
                wgpuCommandEncoderRelease(encoder);
            }
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The glyph group composite pass could not be created.");
        }
    }
    if (owns_encoder) {
        WGPUCommandBufferDescriptor command_descriptor{};
        command_descriptor.label = progpu::native::webgpu::string_view("ProGPU native positioned glyph commands");
        WGPUCommandBuffer command = wgpuCommandEncoderFinish(
            encoder,
            &command_descriptor);
        wgpuCommandEncoderRelease(encoder);
        if (command == nullptr) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native positioned glyph command buffer could not be finished.");
        }
        engine->submit(command);
        wgpuCommandBufferRelease(command);
    }
    if (use_group_layer) {
        retain_group_layer_content(
            *engine,
            layer_family::glyph,
            frame->dpi_scale,
            draw_state);
    }
    }

    if (persistent_atlas && rebuild_rasters) {
        // The raster work of the new tiles is encoded: the atlas keeps them.
        try {
            for (const auto& pending : pending_atlas_tiles) {
                const auto& outline = frame->outlines[pending.outline_index];
                const auto& raster = engine->glyph_rasters[pending.outline_index];
                if (pending.serial != 0U) {
                    engine->glyph_atlas_cache.insert(
                        glyph_atlas_key{
                            pending.serial,
                            std::bit_cast<std::uint32_t>(outline.raster_scale),
                            std::bit_cast<std::uint32_t>(outline.subpixel_x)},
                        {raster.atlas_x, raster.atlas_y, raster.width,
                            raster.height, raster.x_start, raster.y_start});
                    continue;
                }
                engine->glyph_atlas_cache.insert(
                    pending.hash,
                    make_glyph_raster_identity(outline,
                        std::span(frame->segments, frame->segment_count).subspan(
                            outline.segment_offset, outline.segment_count)),
                    {raster.atlas_x, raster.atlas_y, raster.width, raster.height,
                        raster.x_start, raster.y_start});
            }
            engine->glyph_atlas_cache.set_cursor(atlas_cursor);
        } catch (const std::bad_alloc&) {
            // The tiles stay valid for this payload; later payloads rasterize.
            engine->glyph_atlas_cache.clear();
        }
    }
    progpu::native::count(
        &progpu::native::frame_counter_values::glyphs_rasterized,
        rasterized_glyph_count);
    engine->glyph_raster_generation = engine->glyph_atlas_generation;
    engine->compiled->glyph_atlas_epoch = engine->glyph_atlas_cache.epoch();
    engine->compiled->glyph_atlas_bind_group = engine->text_atlas_bind_group;
    engine->glyph_raster_dpi_scale = frame->dpi_scale;
    engine->glyph_raster_cache_valid = retain_compiled_payload;
    if (raster_work) {
        engine->glyph_census.tiles_rasterized += raster_work_indices.size();
        engine->glyph_census.raster_upload_bytes += outline_upload_bytes;
        ++engine->glyph_census.raster_batches;
    }
    std::uint64_t payload_hash = 0U;
    if ((frame->flags &
            PROGPU_NATIVE_GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH) != 0U) {
        if (retain_compiled_payload && engine->compiled->glyph_payload_hash_stale) {
            // The instances, outlines, segments and registered outlines of the
            // compiled payload: this frame's, which a payload hit holds unchanged.
            auto hash = append_content_hash64(
                14695981039346656037ULL,
                engine->compiled->glyph_instances.data(),
                engine->compiled->glyph_instances.size() * sizeof(gpu_glyph_instance));
            hash = append_content_hash64(hash, frame->outlines,
                frame->outline_count * sizeof(progpu_native_glyph_outline));
            hash = append_content_hash64(hash, frame->segments,
                frame->segment_count * sizeof(progpu_native_path_segment));
            hash = append_content_hash64(hash, outline_entries,
                outline_entry_count * sizeof(std::uint64_t));
            engine->compiled->glyph_payload_hash = hash;
            engine->compiled->glyph_payload_hash_stale = false;
        }
        payload_hash = retain_compiled_payload
            ? engine->compiled->glyph_payload_hash
            : append_content_hash64(
                14695981039346656037ULL,
                engine->compiled->glyph_instances.data(),
                instance_bytes);
    }
    engine->last_error.clear();
    if (metrics != nullptr && metrics->struct_size >=
            sizeof(progpu_native_glyph_frame_metrics)) {
        metrics->draw_call_count = engine->semantic_prepare_only ||
            selected_instance_count == 0U ||
            draw_state.opacity == 0.0F ||
            (!use_group_layer && !draw_state.has_drawable_clip)
            ? 0U
            : 1U;
        metrics->glyph_count = selected_instance_count;
        metrics->rasterized_glyph_count = rasterized_glyph_count;
        metrics->atlas_width = engine->glyph_atlas_size;
        metrics->atlas_height = engine->glyph_atlas_size;
        metrics->atlas_generation = engine->glyph_atlas_generation;
        metrics->atlas_growth_count = engine->glyph_atlas_growth_count;
        metrics->instance_upload_bytes = instance_upload_bytes;
        metrics->outline_upload_bytes = outline_upload_bytes;
        metrics->coverage_staging_bytes = glyph_raster_shader_fallback
            ? 0U
            : coverage_staging_bytes * (has_binary_glyphs ? 2U : 1U);
        metrics->uniform_upload_bytes = uploaded_uniforms
            ? sizeof(gpu_uniforms)
            : 0U;
        metrics->submission_count = engine->submission_count;
        metrics->payload_hash = payload_hash;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

} // namespace progpu::native::execution
