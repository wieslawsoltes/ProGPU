#include "progpu_native_direct2d_render_target.hpp"
#include "progpu_native_direct2d_stroke_metrics.hpp"
#include "progpu_native_direct2d_prepared_glyphs.hpp"
#include "progpu_native_direct2d_path.hpp"
#include "progpu_native_direct2d_clear.hpp"
#include "progpu_native_direct2d_text_capture.hpp"

#include "progpu_native_scene_builder.hpp"
#include "../Scene/progpu_native_semantic_path_stroke.hpp"

#include <algorithm>
#include <array>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstring>
#include <limits>
#include <memory>
#include <mutex>
#include <new>
#include <numbers>
#include <span>
#include <utility>
#include <vector>

#if defined(__ARM_NEON) || defined(__ARM_NEON__) || defined(_M_ARM64)
#include <arm_neon.h>
#define PROGPU_NATIVE_DIRECT2D_RENDER_TARGET_INTRINSICS_NEON 1
#elif defined(__SSE2__) || defined(_M_X64) || \
    (defined(_M_IX86_FP) && _M_IX86_FP >= 2)
#include <emmintrin.h>
#define PROGPU_NATIVE_DIRECT2D_RENDER_TARGET_INTRINSICS_SSE2 1
#elif defined(__wasm_simd128__)
#include <wasm_simd128.h>
#define PROGPU_NATIVE_DIRECT2D_RENDER_TARGET_INTRINSICS_WASM 1
#endif

namespace progpu::native::direct2d::compat::detail {
namespace {

namespace semantic_path_stroke = progpu::native::semantic_path_stroke;

constexpr matrix_3x2_f identity_transform{
    1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
constexpr std::uint32_t dxgi_format_r8g8b8a8_unorm = 28U;
constexpr std::uint32_t dxgi_format_a8_unorm = 65U;
constexpr std::uint32_t dxgi_format_b8g8r8a8_unorm = 87U;
std::atomic<std::uint64_t> next_compatible_scene_id{
    0xD2D1000000000001ULL};
constexpr com::guid scene_bitmap_native_interface_id{
    0x559DFBE4U,
    0xD6B7U,
    0x45D2U,
    {0x82U, 0x25U, 0x75U, 0xF0U, 0x12U, 0xECU, 0x78U, 0xC3U}};
constexpr com::guid scene_bitmap_brush_native_interface_id{
    0x7FB7E4D7U,
    0xC094U,
    0x4ABAU,
    {0x8EU, 0x14U, 0x59U, 0xE8U, 0x67U, 0x75U, 0xC5U, 0x6BU}};
constexpr com::guid scene_layer_native_interface_id{
    0x71803498U,
    0x681EU,
    0x4B25U,
    {0xB1U, 0xEFU, 0x91U, 0x47U, 0x45U, 0x68U, 0x3CU, 0x17U}};
constexpr com::guid scene_mesh_native_interface_id{
    0x4F69A1E8U,
    0x46C1U,
    0x4CB8U,
    {0x9EU, 0xD4U, 0x23U, 0x24U, 0x58U, 0x36U, 0xBEU, 0x9BU}};

// A family probe has exactly three outcomes: owned capability, absent family,
// or error. Callers attach the output to local RAII before classification,
// including malformed failed queries which nevertheless return an interface.
// Only E_NOINTERFACE with null permits another family; S_FALSE with an owned
// output is still success. This O(1) check performs no callbacks or allocation.
[[nodiscard]] com::result classify_resource_query(
    com::result result, const void* value) noexcept
{
    if (result == com::no_interface && value == nullptr) return com::false_result;
    if (com::failed(result)) return result;
    return value == nullptr ? failure : com::ok;
}

[[nodiscard]] bool valid_color(const color_f& value) noexcept
{
    return std::isfinite(value.red) && std::isfinite(value.green) &&
        std::isfinite(value.blue) && std::isfinite(value.alpha);
}

[[nodiscard]] bool valid_point(point_2f value) noexcept
{
    return std::isfinite(value.x) && std::isfinite(value.y);
}

[[nodiscard]] bool valid_rectangle(const rectangle_f& value) noexcept
{
    return core::rectangle_geometry::valid_rectangle(value);
}

[[nodiscard]] bool valid_native_rectangle(
    const progpu_native_image_rect& value) noexcept
{
    return std::isfinite(value.x) && std::isfinite(value.y) &&
        std::isfinite(value.width) && std::isfinite(value.height) &&
        value.width >= 0.0F && value.height >= 0.0F;
}

[[nodiscard]] progpu_native_image_rect intersect_rectangles(
    const progpu_native_image_rect& left,
    const progpu_native_image_rect& right) noexcept
{
    const float x = std::max(left.x, right.x);
    const float y = std::max(left.y, right.y);
    const float far_x = std::min(
        left.x + left.width,
        right.x + right.width);
    const float far_y = std::min(
        left.y + left.height,
        right.y + right.height);
    return {
        x,
        y,
        std::max(0.0F, far_x - x),
        std::max(0.0F, far_y - y)};
}

[[nodiscard]] bool infinite_rectangle(const rectangle_f& value) noexcept
{
    const float maximum = std::numeric_limits<float>::max();
    return value.left == -maximum && value.top == -maximum &&
        value.right == maximum && value.bottom == maximum;
}

[[nodiscard]] bool axis_preserving_transform(
    const matrix_3x2_f& value) noexcept
{
    return value.m12 == 0.0F && value.m21 == 0.0F;
}

[[nodiscard]] bool valid_dpi(float dpi_x, float dpi_y) noexcept
{
    return std::isfinite(dpi_x) && std::isfinite(dpi_y) &&
        dpi_x > 0.0F && dpi_y > 0.0F;
}

[[nodiscard]] bool supported_target_format(pixel_format format) noexcept
{
    return (format.format == dxgi_format_r8g8b8a8_unorm ||
            format.format == dxgi_format_b8g8r8a8_unorm ||
            format.format == dxgi_format_a8_unorm) &&
        (format.alpha == alpha_mode::premultiplied ||
            (format.format != dxgi_format_a8_unorm && format.alpha == alpha_mode::ignore));
}

[[nodiscard]] bool valid_opacity(float value) noexcept
{
    return std::isfinite(value) && value >= 0.0F && value <= 1.0F;
}

[[nodiscard]] bool valid_extend_mode(extend_mode value) noexcept
{
    return value == extend_mode::clamp || value == extend_mode::wrap ||
        value == extend_mode::mirror;
}

[[nodiscard]] bool valid_bitmap_interpolation_mode(
    bitmap_interpolation_mode value) noexcept
{
    return value == bitmap_interpolation_mode::nearest_neighbor ||
        value == bitmap_interpolation_mode::linear;
}

[[nodiscard]] bool valid_brush_properties(
    const brush_properties& value) noexcept
{
    return valid_opacity(value.opacity) &&
        core::valid_transform(&value.transform);
}

[[nodiscard]] bool valid_rectangle(const rectangle_u& value) noexcept
{
    return value.left < value.right && value.top < value.bottom;
}

[[nodiscard]] bool try_map_wic_pixel_format(
    com::guid_ref wic_format,
    std::uint32_t& dxgi_format,
    bool& requires_premultiplication) noexcept
{
    requires_premultiplication = false;
    if (com::guid_equal(wic_format, wic_pixel_format_8bpp_alpha)) {
        // A8 straight/premultiplied storage is identical: preserve the byte
        // layout and let the shared GPU image encoder interpret coverage.
        dxgi_format = dxgi_format_a8_unorm;
        return true;
    }
    if (com::guid_equal(wic_format, wic_pixel_format_32bpp_pbgra)) {
        dxgi_format = dxgi_format_b8g8r8a8_unorm;
        return true;
    }
    if (com::guid_equal(wic_format, wic_pixel_format_32bpp_bgra)) {
        dxgi_format = dxgi_format_b8g8r8a8_unorm;
        requires_premultiplication = true;
        return true;
    }
    if (com::guid_equal(wic_format, wic_pixel_format_32bpp_prgba)) {
        dxgi_format = dxgi_format_r8g8b8a8_unorm;
        return true;
    }
    if (com::guid_equal(wic_format, wic_pixel_format_32bpp_rgba)) {
        dxgi_format = dxgi_format_r8g8b8a8_unorm;
        requires_premultiplication = true;
        return true;
    }
    dxgi_format = 0U;
    return false;
}

[[nodiscard]] constexpr std::uint32_t image_alpha_flags(
    alpha_mode alpha) noexcept
{
    constexpr std::uint32_t premultiplied = static_cast<std::uint32_t>(
        PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED);
    constexpr std::uint32_t ignore = static_cast<std::uint32_t>(
        PROGPU_NATIVE_SCENE_IMAGE_SOURCE_ALPHA_IGNORE);
    return premultiplied |
        (alpha == alpha_mode::ignore
            ? ignore
            : 0U);
}

[[nodiscard]] constexpr std::uint32_t bitmap_pixel_bytes(pixel_format format) noexcept
{
    return format.format == dxgi_format_a8_unorm ? 1U : 4U;
}

[[nodiscard]] progpu_native_scene_image_color_matrix bitmap_alpha_matrix(bool picture_image) noexcept
{
    progpu_native_scene_image_color_matrix matrix{};
    matrix.struct_size = sizeof(matrix);
    matrix.alpha[picture_image ? 3U : 0U] = 1.0F;
    return matrix;
}

[[nodiscard]] bool encode_bitmap_image(
    semantic_scene_builder& builder, std::uint32_t resource_index,
    progpu_native_scene_image_draw image, progpu_native_image_rect bounds,
    pixel_format format, std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX,
    bool picture_image = false) noexcept
{
    if (picture_image) image.flags |= PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED;
    if (format.format != dxgi_format_a8_unorm)
        return builder.draw_image(resource_index, image, bounds, state_index);
    // Algorithm: upload one byte per pixel, then map sampled R to alpha on the
    // GPU through the canonical color-matrix stage. O(1) CPU metadata, no pixel
    // expansion/readback or scalar/SIMD repacking; RGB is zero for alpha-only data.
    const auto matrix = bitmap_alpha_matrix(picture_image);
    image.flags |= PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX;
    return builder.draw_image(resource_index, image, bounds, state_index, nullptr, &matrix);
}

[[nodiscard]] constexpr std::uint8_t premultiply_unorm8(
    std::uint8_t channel,
    std::uint8_t alpha) noexcept
{
    const std::uint16_t product = static_cast<std::uint16_t>(channel) *
        static_cast<std::uint16_t>(alpha);
    const std::uint16_t rounded = static_cast<std::uint16_t>(product + 128U);
    return static_cast<std::uint8_t>(
        (rounded + (rounded >> 8U)) >> 8U);
}

void premultiply_rgba8(std::span<std::byte> pixels) noexcept
{
    auto* bytes = reinterpret_cast<std::uint8_t*>(pixels.data());
    const std::size_t pixel_count = pixels.size() / 4U;
    std::size_t pixel_index = 0U;

#if defined(PROGPU_NATIVE_DIRECT2D_RENDER_TARGET_INTRINSICS_NEON)
    const uint16x8_t rounding = vdupq_n_u16(128U);
    const auto premultiply_channel = [rounding](
        uint8x8_t channel,
        uint8x8_t alpha) noexcept {
        uint16x8_t product = vmull_u8(channel, alpha);
        product = vaddq_u16(product, rounding);
        product = vaddq_u16(product, vshrq_n_u16(product, 8));
        return vshrn_n_u16(product, 8);
    };
    for (; pixel_index + 8U <= pixel_count; pixel_index += 8U) {
        uint8x8x4_t values = vld4_u8(bytes + pixel_index * 4U);
        values.val[0] = premultiply_channel(values.val[0], values.val[3]);
        values.val[1] = premultiply_channel(values.val[1], values.val[3]);
        values.val[2] = premultiply_channel(values.val[2], values.val[3]);
        vst4_u8(bytes + pixel_index * 4U, values);
    }
#elif defined(PROGPU_NATIVE_DIRECT2D_RENDER_TARGET_INTRINSICS_SSE2)
    const __m128i zero = _mm_setzero_si128();
    const __m128i rounding = _mm_set1_epi16(128);
    const __m128i alpha_mask = _mm_set_epi16(
        static_cast<short>(-1), 0, 0, 0,
        static_cast<short>(-1), 0, 0, 0);
    const auto premultiply_words = [rounding](
        __m128i values,
        __m128i alpha) noexcept {
        __m128i product = _mm_mullo_epi16(values, alpha);
        product = _mm_add_epi16(product, rounding);
        product = _mm_add_epi16(product, _mm_srli_epi16(product, 8));
        return _mm_srli_epi16(product, 8);
    };
    for (; pixel_index + 4U <= pixel_count; pixel_index += 4U) {
        const __m128i packed = _mm_loadu_si128(
            reinterpret_cast<const __m128i*>(bytes + pixel_index * 4U));
        const __m128i low = _mm_unpacklo_epi8(packed, zero);
        const __m128i high = _mm_unpackhi_epi8(packed, zero);
        __m128i low_alpha = _mm_shufflelo_epi16(
            low, _MM_SHUFFLE(3, 3, 3, 3));
        low_alpha = _mm_shufflehi_epi16(
            low_alpha, _MM_SHUFFLE(3, 3, 3, 3));
        __m128i high_alpha = _mm_shufflelo_epi16(
            high, _MM_SHUFFLE(3, 3, 3, 3));
        high_alpha = _mm_shufflehi_epi16(
            high_alpha, _MM_SHUFFLE(3, 3, 3, 3));
        __m128i premultiplied_low = premultiply_words(low, low_alpha);
        __m128i premultiplied_high = premultiply_words(high, high_alpha);
        premultiplied_low = _mm_or_si128(
            _mm_andnot_si128(alpha_mask, premultiplied_low),
            _mm_and_si128(alpha_mask, low));
        premultiplied_high = _mm_or_si128(
            _mm_andnot_si128(alpha_mask, premultiplied_high),
            _mm_and_si128(alpha_mask, high));
        const __m128i result = _mm_packus_epi16(
            premultiplied_low, premultiplied_high);
        _mm_storeu_si128(
            reinterpret_cast<__m128i*>(bytes + pixel_index * 4U), result);
    }
#endif

    for (; pixel_index < pixel_count; ++pixel_index) {
        auto* pixel = bytes + pixel_index * 4U;
        const std::uint8_t alpha = pixel[3];
        pixel[0] = premultiply_unorm8(pixel[0], alpha);
        pixel[1] = premultiply_unorm8(pixel[1], alpha);
        pixel[2] = premultiply_unorm8(pixel[2], alpha);
    }
}

struct bitmap_snapshot final {
    std::uint32_t width = 0U;
    std::uint32_t height = 0U;
    std::uint32_t row_bytes = 0U;
    pixel_format format{};
    float dpi_x = 96.0F;
    float dpi_y = 96.0F;
    std::uint64_t generation = 0U;
    // Picture resources own their nested bytes; no source COM lease is needed.
    // Scene identity prevents cache collisions after a released target's address
    // is reused. Pixel storage continues to use its existing retained lease.
    std::uint64_t scene_id = 0U;
    bool picture_image = false;
    float picture_raster_dpi_scale = 1.0F;
    // Copy-only captures may expose an exact pixel crop of a larger immutable
    // image. Zero dimensions mean the normal width/height resource layout.
    std::uint32_t copy_image_width = 0U;
    std::uint32_t copy_image_height = 0U;
    std::uint32_t copy_source_x = 0U;
    std::uint32_t copy_source_y = 0U;
    float picture_raster_dpi_scale_y = 1.0F;
    // Full-copy unwrapping must retain an original recorder's opaque-alpha
    // operation. This is separate from a bitmap view reinterpreting raw bytes.
    bool copy_source_alpha_ignore = false;
};

struct scene_bitmap_native : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL CopyFromBitmap(
        const point_2u*, bitmap*, const rectangle_u*) noexcept
    {
        return not_implemented;
    }
    virtual com::result PROGPU_NATIVE_COM_CALL CopyFromRenderTarget(
        const point_2u*, render_target*, const rectangle_u*) noexcept
    {
        return not_implemented;
    }
    virtual com::result PROGPU_NATIVE_COM_CALL CopyFromMemory(
        const rectangle_u*, const void*, std::uint32_t) noexcept
    {
        return not_implemented;
    }
    virtual const void* PROGPU_NATIVE_COM_CALL GetStorageIdentity()
        const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL GetSnapshot(
        bitmap_snapshot* snapshot) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL AddToScene(
        semantic_scene_builder* builder,
        std::uint32_t* resource_index,
        bitmap_snapshot* snapshot) const noexcept = 0;
    virtual com::result PROGPU_NATIVE_COM_CALL CaptureForCopy(
        semantic_scene_builder* builder, std::uint32_t* resource_index,
        bitmap_snapshot* snapshot) const noexcept
    {
        return AddToScene(builder, resource_index, snapshot);
    }
    virtual com::result PROGPU_NATIVE_COM_CALL CopyPixels(
        const rectangle_u* source_rectangle,
        pixel_format expected_format,
        void* destination,
        std::uint32_t destination_pitch) const noexcept = 0;
};

struct scene_bitmap_brush_native : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL GetSceneSnapshot(
        bitmap** source,
        extend_mode* extend_x,
        extend_mode* extend_y,
        bitmap_interpolation_mode* interpolation,
        float* opacity,
        matrix_3x2_f* transform) const noexcept = 0;
};

struct scene_layer_native : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL BeginUse(
        const void* target,
        size_f required_size) noexcept = 0;
    virtual void PROGPU_NATIVE_COM_CALL EndUse(
        const void* target) noexcept = 0;
};

struct scene_mesh_native : com::unknown {
    virtual com::result PROGPU_NATIVE_COM_CALL GetTriangles(
        const void* target,
        const triangle** triangles,
        std::uint32_t* triangle_count) const noexcept = 0;
};

class portable_scene_path_sink final : public simplified_geometry_sink {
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
            com::guid_equal(
                interface_id, simplified_geometry_sink_interface_id)) {
            *value = static_cast<simplified_geometry_sink*>(this);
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

    void PROGPU_NATIVE_COM_CALL SetFillMode(fill_mode value) noexcept override
    {
        if (closed_ || figure_started_ ||
            (value != fill_mode::alternate && value != fill_mode::winding)) {
            set_failure(com::invalid_argument);
            return;
        }
        fill_mode_ = value;
    }

    void PROGPU_NATIVE_COM_CALL SetSegmentFlags(
        path_segment value) noexcept override
    {
        constexpr std::uint32_t supported =
            static_cast<std::uint32_t>(path_segment::force_unstroked) |
            static_cast<std::uint32_t>(path_segment::force_round_line_join);
        if (closed_ ||
            (static_cast<std::uint32_t>(value) & ~supported) != 0U) {
            set_failure(com::invalid_argument);
        }
    }

    void PROGPU_NATIVE_COM_CALL BeginFigure(
        point_2f start,
        figure_begin begin) noexcept override
    {
        if (closed_ || figure_open_ || !valid_point(start) ||
            (begin != figure_begin::filled &&
                begin != figure_begin::hollow)) {
            set_failure(com::invalid_argument);
            return;
        }
        figure_started_ = true;
        figure_open_ = true;
        figure_filled_ = begin == figure_begin::filled;
        figure_start_ = start;
        current_point_ = start;
    }

    void PROGPU_NATIVE_COM_CALL AddLines(
        const point_2f* points,
        std::uint32_t point_count) noexcept override
    {
        if (closed_ || !figure_open_ ||
            (point_count != 0U && points == nullptr)) {
            set_failure(com::invalid_argument);
            return;
        }
        for (std::uint32_t index = 0U; index < point_count; ++index) {
            if (!valid_point(points[index])) {
                set_failure(com::invalid_argument);
                return;
            }
            if (same_point(current_point_, points[index])) {
                current_point_ = points[index];
                continue;
            }
            if (figure_filled_ &&
                !append_line(current_point_, points[index])) {
                return;
            }
            current_point_ = points[index];
        }
    }

    void PROGPU_NATIVE_COM_CALL AddBeziers(
        const bezier_segment* beziers,
        std::uint32_t bezier_count) noexcept override
    {
        if (closed_ || !figure_open_ ||
            (bezier_count != 0U && beziers == nullptr)) {
            set_failure(com::invalid_argument);
            return;
        }
        for (std::uint32_t index = 0U; index < bezier_count; ++index) {
            const auto& bezier = beziers[index];
            if (!valid_point(bezier.point1) ||
                !valid_point(bezier.point2) ||
                !valid_point(bezier.point3)) {
                set_failure(com::invalid_argument);
                return;
            }
            if (figure_filled_ &&
                !append_cubic(current_point_, bezier)) {
                return;
            }
            current_point_ = bezier.point3;
        }
    }

    void PROGPU_NATIVE_COM_CALL EndFigure(figure_end end) noexcept override
    {
        if (closed_ || !figure_open_ ||
            (end != figure_end::open && end != figure_end::closed)) {
            set_failure(com::invalid_argument);
            return;
        }
        if (figure_filled_ && end == figure_end::closed &&
            !same_point(current_point_, figure_start_) &&
            !append_line(current_point_, figure_start_)) {
            return;
        }
        figure_open_ = false;
        figure_filled_ = false;
    }

    com::result PROGPU_NATIVE_COM_CALL Close() noexcept override
    {
        if (closed_ || figure_open_) {
            set_failure(wrong_state);
        }
        closed_ = true;
        return failure_;
    }

    [[nodiscard]] std::span<const progpu_native_path_segment> segments()
        const noexcept
    {
        return segments_;
    }

    [[nodiscard]] std::uint32_t native_fill_rule() const noexcept
    {
        return fill_mode_ == fill_mode::alternate
            ? PROGPU_NATIVE_FILL_RULE_EVEN_ODD
            : PROGPU_NATIVE_FILL_RULE_NON_ZERO;
    }

    // Capture the actual draw mapping before GPU coverage rasterization. The
    // existing mesh/brush compiler consumes target DIPs; late texture projection
    // must not turn a sheared aliased edge into filtered local atlas coverage.
    // O(S) in-place work in this private closed snapshot, two independent points
    // per SIMD batch. Original curves and fill topology are not flattened here.
    [[nodiscard]] bool project_to_target(const matrix_3x2_f& transform) noexcept
    {
        if (!closed_ || com::failed(failure_) || !core::valid_transform(&transform)) return false;
        const auto pair = [&](progpu_native_point& first, progpu_native_point& second) {
            alignas(16) float values[]{first.x, first.y, second.x, second.y};
            alignas(16) const float a[]{transform.m11, transform.m12, transform.m11, transform.m12};
            alignas(16) const float b[]{transform.m21, transform.m22, transform.m21, transform.m22};
            alignas(16) const float translation[]{transform.m31, transform.m32, transform.m31, transform.m32};
#if defined(PROGPU_NATIVE_DIRECT2D_RENDER_TARGET_INTRINSICS_NEON)
            const auto input = vld1q_f32(values);
            const auto x = vcombine_f32(vdup_lane_f32(vget_low_f32(input), 0), vdup_lane_f32(vget_high_f32(input), 0));
            const auto y = vcombine_f32(vdup_lane_f32(vget_low_f32(input), 1), vdup_lane_f32(vget_high_f32(input), 1));
            vst1q_f32(values, vaddq_f32(vaddq_f32(vmulq_f32(x, vld1q_f32(a)),
                vmulq_f32(y, vld1q_f32(b))), vld1q_f32(translation)));
#elif defined(PROGPU_NATIVE_DIRECT2D_RENDER_TARGET_INTRINSICS_SSE2)
            const auto input = _mm_load_ps(values);
            const auto x = _mm_shuffle_ps(input, input, _MM_SHUFFLE(2, 2, 0, 0));
            const auto y = _mm_shuffle_ps(input, input, _MM_SHUFFLE(3, 3, 1, 1));
            _mm_store_ps(values, _mm_add_ps(_mm_add_ps(_mm_mul_ps(x, _mm_load_ps(a)),
                _mm_mul_ps(y, _mm_load_ps(b))), _mm_load_ps(translation)));
#elif defined(PROGPU_NATIVE_DIRECT2D_RENDER_TARGET_INTRINSICS_WASM)
            const auto input = wasm_v128_load(values);
            const auto x = wasm_i32x4_shuffle(input, input, 0, 0, 2, 2);
            const auto y = wasm_i32x4_shuffle(input, input, 1, 1, 3, 3);
            wasm_v128_store(values, wasm_f32x4_add(wasm_f32x4_add(wasm_f32x4_mul(x, wasm_v128_load(a)),
                wasm_f32x4_mul(y, wasm_v128_load(b))), wasm_v128_load(translation)));
#else
            // Explicit scalar reference on targets without supported intrinsics.
            const float x[]{first.x, first.x, second.x, second.x};
            const float y[]{first.y, first.y, second.y, second.y};
            for (std::size_t lane = 0U; lane < 4U; ++lane)
                values[lane] = x[lane] * a[lane] + y[lane] * b[lane] + translation[lane];
#endif
            if (!std::all_of(std::begin(values), std::end(values), [](float value) { return std::isfinite(value); }))
                return false;
            first = {values[0], values[1]}; second = {values[2], values[3]};
            return true;
        };
        for (auto& segment : segments_) {
            if (!pair(segment.p0, segment.p1)) return false;
            if (segment.kind == PROGPU_NATIVE_PATH_SEGMENT_CUBIC) {
                if (!pair(segment.p2, segment.p3)) return false;
            } else if (segment.kind == PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC) {
                auto unused = segment.p2;
                if (!pair(segment.p2, unused)) return false;
            } else if (segment.kind != PROGPU_NATIVE_PATH_SEGMENT_LINE) return false;
        }
        return true;
    }

private:
    static constexpr std::size_t maximum_segment_count = 1U << 20U;

    [[nodiscard]] static bool same_point(
        point_2f left,
        point_2f right) noexcept
    {
        return left.x == right.x && left.y == right.y;
    }

    void set_failure(com::result value) noexcept
    {
        if (com::succeeded(failure_)) {
            failure_ = value;
        }
    }

    [[nodiscard]] bool append(progpu_native_path_segment segment) noexcept
    {
        if (segments_.size() == maximum_segment_count) {
            set_failure(failure);
            return false;
        }
        try {
            segments_.push_back(segment);
            return true;
        } catch (const std::bad_alloc&) {
            set_failure(com::out_of_memory);
            return false;
        } catch (...) {
            set_failure(failure);
            return false;
        }
    }

    [[nodiscard]] bool append_line(point_2f start, point_2f end) noexcept
    {
        progpu_native_path_segment segment{};
        segment.p0 = {start.x, start.y};
        segment.p1 = {end.x, end.y};
        segment.kind = PROGPU_NATIVE_PATH_SEGMENT_LINE;
        return append(segment);
    }

    [[nodiscard]] bool append_cubic(
        point_2f start,
        const bezier_segment& bezier) noexcept
    {
        progpu_native_path_segment segment{};
        segment.p0 = {start.x, start.y};
        segment.p1 = {bezier.point1.x, bezier.point1.y};
        segment.p2 = {bezier.point2.x, bezier.point2.y};
        segment.p3 = {bezier.point3.x, bezier.point3.y};
        segment.kind = PROGPU_NATIVE_PATH_SEGMENT_CUBIC;
        return append(segment);
    }

    friend class com::atomic_reference_count<portable_scene_path_sink>;
    ~portable_scene_path_sink() = default;

    com::atomic_reference_count<portable_scene_path_sink> reference_count_;
    std::vector<progpu_native_path_segment> segments_;
    point_2f figure_start_{};
    point_2f current_point_{};
    fill_mode fill_mode_ = fill_mode::alternate;
    com::result failure_ = com::ok;
    bool figure_open_ = false;
    bool figure_started_ = false;
    bool figure_filled_ = false;
    bool closed_ = false;
};

struct portable_scene_stroke_figure final {
    std::size_t segment_offset{};
    std::size_t segment_count{};
    point_2f start{};
    path_segment closing_flags = path_segment::none;
    bool closed{};
};

class portable_scene_stroke_sink final : public simplified_geometry_sink {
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
            com::guid_equal(
                interface_id, simplified_geometry_sink_interface_id)) {
            *value = static_cast<simplified_geometry_sink*>(this);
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

    void PROGPU_NATIVE_COM_CALL SetFillMode(fill_mode value) noexcept override
    {
        if (closed_ || figure_open_ ||
            (value != fill_mode::alternate && value != fill_mode::winding)) {
            set_failure(com::invalid_argument);
        }
    }

    void PROGPU_NATIVE_COM_CALL SetSegmentFlags(
        path_segment value) noexcept override
    {
        constexpr std::uint32_t supported =
            static_cast<std::uint32_t>(path_segment::force_unstroked) |
            static_cast<std::uint32_t>(path_segment::force_round_line_join);
        if (closed_ ||
            (static_cast<std::uint32_t>(value) & ~supported) != 0U) {
            set_failure(com::invalid_argument);
        } else {
            current_flags_ = value;
        }
    }

    void PROGPU_NATIVE_COM_CALL BeginFigure(
        point_2f start,
        figure_begin begin) noexcept override
    {
        if (closed_ || figure_open_ || !valid_point(start) ||
            (begin != figure_begin::filled &&
                begin != figure_begin::hollow)) {
            set_failure(com::invalid_argument);
            return;
        }
        if (figures_.size() == maximum_figure_count ||
            segments_.size() == maximum_segment_count) {
            set_failure(failure);
            return;
        }
        current_figure_ = {};
        current_figure_.segment_offset = segments_.size();
        current_figure_.start = start;
        current_point_ = start;
        figure_open_ = true;
    }

    void PROGPU_NATIVE_COM_CALL AddLines(
        const point_2f* points,
        std::uint32_t point_count) noexcept override
    {
        if (closed_ || !figure_open_ ||
            (point_count != 0U && points == nullptr) ||
            point_count > maximum_segment_count - segments_.size()) {
            set_failure(com::invalid_argument);
            return;
        }
        for (std::uint32_t index = 0U; index < point_count; ++index) {
            if (!valid_point(points[index])) {
                set_failure(com::invalid_argument);
                return;
            }
        }
        try {
            segments_.reserve(segments_.size() + point_count);
            segment_flags_.reserve(segment_flags_.size() + point_count);
            for (std::uint32_t index = 0U; index < point_count; ++index) {
                if (current_point_.x == points[index].x &&
                    current_point_.y == points[index].y &&
                    segments_.size() > current_figure_.segment_offset) {
                    current_point_ = points[index];
                    continue;
                }
                progpu_native_path_segment segment{};
                segment.p0 = {current_point_.x, current_point_.y};
                segment.p1 = {points[index].x, points[index].y};
                segment.kind = PROGPU_NATIVE_PATH_SEGMENT_LINE;
                segments_.push_back(segment);
                segment_flags_.push_back(current_flags_);
                current_point_ = points[index];
            }
        } catch (const std::bad_alloc&) {
            set_failure(com::out_of_memory);
        } catch (...) {
            set_failure(failure);
        }
    }

    void PROGPU_NATIVE_COM_CALL AddBeziers(
        const bezier_segment* beziers,
        std::uint32_t bezier_count) noexcept override
    {
        if (closed_ || !figure_open_ ||
            (bezier_count != 0U && beziers == nullptr) ||
            bezier_count > maximum_segment_count - segments_.size()) {
            set_failure(com::invalid_argument);
            return;
        }
        for (std::uint32_t index = 0U; index < bezier_count; ++index) {
            if (!valid_point(beziers[index].point1) ||
                !valid_point(beziers[index].point2) ||
                !valid_point(beziers[index].point3)) {
                set_failure(com::invalid_argument);
                return;
            }
        }
        try {
            segments_.reserve(segments_.size() + bezier_count);
            segment_flags_.reserve(segment_flags_.size() + bezier_count);
            for (std::uint32_t index = 0U; index < bezier_count; ++index) {
                const auto& bezier = beziers[index];
                progpu_native_path_segment segment{};
                segment.p0 = {current_point_.x, current_point_.y};
                segment.p1 = {bezier.point1.x, bezier.point1.y};
                segment.p2 = {bezier.point2.x, bezier.point2.y};
                segment.p3 = {bezier.point3.x, bezier.point3.y};
                segment.kind = PROGPU_NATIVE_PATH_SEGMENT_CUBIC;
                segments_.push_back(segment);
                segment_flags_.push_back(current_flags_);
                current_point_ = bezier.point3;
            }
        } catch (const std::bad_alloc&) {
            set_failure(com::out_of_memory);
        } catch (...) {
            set_failure(failure);
        }
    }

    void PROGPU_NATIVE_COM_CALL EndFigure(figure_end end) noexcept override
    {
        if (closed_ || !figure_open_ ||
            (end != figure_end::open && end != figure_end::closed)) {
            set_failure(com::invalid_argument);
            return;
        }
        current_figure_.segment_count =
            segments_.size() - current_figure_.segment_offset;
        current_figure_.closing_flags = current_flags_;
        current_figure_.closed = end == figure_end::closed;
        try {
            figures_.push_back(current_figure_);
        } catch (const std::bad_alloc&) {
            set_failure(com::out_of_memory);
        } catch (...) {
            set_failure(failure);
        }
        figure_open_ = false;
    }

    com::result PROGPU_NATIVE_COM_CALL Close() noexcept override
    {
        if (closed_ || figure_open_) {
            set_failure(wrong_state);
        }
        closed_ = true;
        return failure_;
    }

    [[nodiscard]] std::span<const portable_scene_stroke_figure> figures()
        const noexcept
    {
        return figures_;
    }

    [[nodiscard]] std::span<const progpu_native_path_segment> segments()
        const noexcept
    {
        return segments_;
    }

    [[nodiscard]] std::span<const path_segment> segment_flags()
        const noexcept
    {
        return segment_flags_;
    }

private:
    static constexpr std::size_t maximum_figure_count = 1U << 20U;
    static constexpr std::size_t maximum_segment_count = 1U << 20U;

    void set_failure(com::result value) noexcept
    {
        if (com::succeeded(failure_)) {
            failure_ = value;
        }
    }

    friend class com::atomic_reference_count<portable_scene_stroke_sink>;
    ~portable_scene_stroke_sink() = default;

    com::atomic_reference_count<portable_scene_stroke_sink> reference_count_;
    std::vector<portable_scene_stroke_figure> figures_;
    std::vector<progpu_native_path_segment> segments_;
    std::vector<path_segment> segment_flags_;
    portable_scene_stroke_figure current_figure_{};
    point_2f current_point_{};
    path_segment current_flags_ = path_segment::none;
    com::result failure_ = com::ok;
    bool figure_open_ = false;
    bool closed_ = false;
};

class portable_bitmap final : public bitmap1, public scene_bitmap_native {
public:
    portable_bitmap(
        factory* owner,
        size_u size,
        const bitmap_properties& properties,
        std::uint32_t row_bytes,
        std::vector<std::byte> pixels,
        bitmap_options options = bitmap_options::none,
        color_context* color_ctx = nullptr) noexcept
        : owner_(owner),
          size_(size),
          properties_(properties),
          row_bytes_(row_bytes),
          pixels_(std::move(pixels)),
          options_(options),
          color_context_(color_ctx)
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
            com::guid_equal(interface_id, image_interface_id) ||
            com::guid_equal(interface_id, bitmap_interface_id)) {
            *value = static_cast<bitmap*>(this);
        } else if (com::guid_equal(interface_id, bitmap1_interface_id)) {
            *value = static_cast<bitmap1*>(this);
        } else if (com::guid_equal(
                interface_id, scene_bitmap_native_interface_id)) {
            *value = static_cast<scene_bitmap_native*>(this);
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

    size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept override
    {
        return {
            static_cast<float>(size_.width) * 96.0F / properties_.dpi_x,
            static_cast<float>(size_.height) * 96.0F / properties_.dpi_y};
    }

    size_u PROGPU_NATIVE_COM_CALL GetPixelSize() const noexcept override
    {
        return size_;
    }

    pixel_format PROGPU_NATIVE_COM_CALL GetPixelFormat()
        const noexcept override
    {
        return properties_.pixel_format_value;
    }

    void PROGPU_NATIVE_COM_CALL GetDpi(
        float* dpi_x,
        float* dpi_y) const noexcept override
    {
        if (dpi_x != nullptr) {
            *dpi_x = properties_.dpi_x;
        }
        if (dpi_y != nullptr) {
            *dpi_y = properties_.dpi_y;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromBitmap(
        const point_2u* destination_point,
        bitmap* source,
        const rectangle_u* source_rectangle) noexcept override
    {
        if (source == nullptr) {
            return com::invalid_argument;
        }
        factory* raw_factory = nullptr;
        source->GetFactory(&raw_factory);
        com::pointer<factory> source_factory;
        source_factory.attach(raw_factory);
        if (source_factory.get() != owner_.get()) {
            return wrong_factory;
        }
        scene_bitmap_native* raw_native = nullptr;
        const com::result query = source->QueryInterface(
            scene_bitmap_native_interface_id,
            reinterpret_cast<void**>(&raw_native));
        com::pointer<scene_bitmap_native> native;
        native.attach(raw_native);
        if (com::failed(query) || !native) {
            return not_implemented;
        }
        bitmap_snapshot source_snapshot{};
        const com::result snapshot_result =
            native->GetSnapshot(&source_snapshot);
        if (snapshot_result == wrong_state ||
            (com::succeeded(snapshot_result) && source_snapshot.picture_image)) {
            return copy_from_scene_source(destination_point, source, source_rectangle);
        }
        if (com::failed(snapshot_result)) {
            return snapshot_result;
        }
        const rectangle_u actual_source = source_rectangle == nullptr
            ? rectangle_u{0U, 0U, source_snapshot.width,
                source_snapshot.height}
            : *source_rectangle;
        const point_2u actual_destination = destination_point == nullptr
            ? point_2u{0U, 0U}
            : *destination_point;
        if (!valid_rectangle(actual_source) ||
            actual_source.right > source_snapshot.width ||
            actual_source.bottom > source_snapshot.height ||
            actual_destination.x > size_.width ||
            actual_destination.y > size_.height) {
            return com::invalid_argument;
        }
        const std::uint32_t copy_width =
            actual_source.right - actual_source.left;
        const std::uint32_t copy_height =
            actual_source.bottom - actual_source.top;
        if (copy_width > size_.width - actual_destination.x ||
            copy_height > size_.height - actual_destination.y ||
            source_snapshot.format.format !=
                properties_.pixel_format_value.format ||
            source_snapshot.format.alpha !=
                properties_.pixel_format_value.alpha) {
            return com::invalid_argument;
        }
        const auto pixel_bytes = bitmap_pixel_bytes(properties_.pixel_format_value);
        const std::uint32_t compact_pitch = copy_width * pixel_bytes;
        try {
            std::vector<std::byte> copy(
                static_cast<std::size_t>(compact_pitch) * copy_height);
            const com::result copy_result = native->CopyPixels(
                &actual_source,
                properties_.pixel_format_value,
                copy.data(),
                compact_pitch);
            if (com::failed(copy_result)) {
                return copy_result;
            }
            const std::lock_guard lock(mutex_);
            if (generation_ == std::numeric_limits<std::uint64_t>::max()) {
                return failure;
            }
            if (retained_ && !(actual_destination.x == 0U && actual_destination.y == 0U &&
                    copy_width == size_.width && copy_height == size_.height)) {
                const rectangle_u rectangle{actual_destination.x, actual_destination.y,
                    actual_destination.x + copy_width, actual_destination.y + copy_height};
                return append_upload_locked(rectangle, copy.data(), compact_pitch);
            }
            for (std::uint32_t row = 0U; row < copy_height; ++row) {
                std::memcpy(
                    pixels_.data() +
                        static_cast<std::size_t>(actual_destination.y + row) *
                            row_bytes_ +
                        static_cast<std::size_t>(actual_destination.x) * pixel_bytes,
                    copy.data() + static_cast<std::size_t>(row) * compact_pitch,
                    compact_pitch);
            }
            retained_.reset();
            ++generation_;
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        } catch (...) {
            return failure;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromRenderTarget(
        const point_2u* destination, render_target* source, const rectangle_u* rectangle) noexcept override
    {
        return copy_from_scene_source(destination, source, rectangle);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromMemory(
        const rectangle_u* destination_rectangle,
        const void* source_data,
        std::uint32_t pitch) noexcept override
    {
        if (source_data == nullptr) {
            return com::pointer_error;
        }
        const rectangle_u rectangle = destination_rectangle == nullptr
            ? rectangle_u{0U, 0U, size_.width, size_.height}
            : *destination_rectangle;
        if (!valid_rectangle(rectangle) || rectangle.right > size_.width ||
            rectangle.bottom > size_.height) {
            return com::invalid_argument;
        }
        const std::uint32_t width = rectangle.right - rectangle.left;
        const std::uint32_t height = rectangle.bottom - rectangle.top;
        const auto pixel_bytes = bitmap_pixel_bytes(properties_.pixel_format_value);
        const std::uint32_t copy_bytes = width * pixel_bytes;
        if (pitch < copy_bytes) {
            return com::invalid_argument;
        }
        const std::lock_guard lock(mutex_);
        if (generation_ == std::numeric_limits<std::uint64_t>::max()) {
            return failure;
        }
        const bool whole = rectangle.left == 0U && rectangle.top == 0U &&
            rectangle.right == size_.width && rectangle.bottom == size_.height;
        if (retained_ && !whole) return append_upload_locked(rectangle, source_data, pitch);
        const auto* source = static_cast<const std::byte*>(source_data);
        for (std::uint32_t row = 0U; row < height; ++row) {
            std::memcpy(
                pixels_.data() +
                    static_cast<std::size_t>(rectangle.top + row) * row_bytes_ +
                    static_cast<std::size_t>(rectangle.left) * pixel_bytes,
                source + static_cast<std::size_t>(row) * pitch,
                copy_bytes);
        }
        // A complete raw upload restores readable storage without reconstructing
        // any pixels on the CPU. Partial writes retain the immutable GPU history.
        retained_.reset();
        ++generation_;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetSnapshot(
        bitmap_snapshot* snapshot) const noexcept override
    {
        if (snapshot == nullptr) {
            return com::pointer_error;
        }
        const std::lock_guard lock(mutex_);
        *snapshot = make_snapshot();
        return com::ok;
    }

    const void* PROGPU_NATIVE_COM_CALL GetStorageIdentity()
        const noexcept override
    {
        return this;
    }

    com::result PROGPU_NATIVE_COM_CALL AddToScene(
        semantic_scene_builder* builder,
        std::uint32_t* resource_index,
        bitmap_snapshot* snapshot) const noexcept override
    {
        if (builder == nullptr || resource_index == nullptr ||
            snapshot == nullptr) {
            return com::pointer_error;
        }
        const std::lock_guard lock(mutex_);
        if (retained_) return capture_retained_locked(*builder, *resource_index, *snapshot);
        const bool bgra = properties_.pixel_format_value.format ==
            dxgi_format_b8g8r8a8_unorm;
        const bool added = properties_.pixel_format_value.format == dxgi_format_a8_unorm
            ? builder->add_r8_image(size_.width, size_.height, row_bytes_, pixels_, *resource_index)
            : bgra
            ? builder->add_bgra8_image(
                size_.width, size_.height, row_bytes_, pixels_,
                *resource_index)
            : builder->add_rgba8_image(
                size_.width, size_.height, row_bytes_, pixels_,
                *resource_index);
        if (!added) {
            return builder->last_error() == scene_build_error::out_of_memory
                ? com::out_of_memory
                : failure;
        }
        *snapshot = make_snapshot();
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CopyPixels(
        const rectangle_u* source_rectangle,
        pixel_format expected_format,
        void* destination,
        std::uint32_t destination_pitch) const noexcept override
    {
        if (source_rectangle == nullptr || destination == nullptr) {
            return com::pointer_error;
        }
        if (!valid_rectangle(*source_rectangle) ||
            source_rectangle->right > size_.width ||
            source_rectangle->bottom > size_.height ||
            expected_format.format != properties_.pixel_format_value.format ||
            expected_format.alpha != properties_.pixel_format_value.alpha) {
            return com::invalid_argument;
        }
        const std::uint32_t width =
            source_rectangle->right - source_rectangle->left;
        const std::uint32_t height =
            source_rectangle->bottom - source_rectangle->top;
        const auto pixel_bytes = bitmap_pixel_bytes(properties_.pixel_format_value);
        const std::uint32_t copy_bytes = width * pixel_bytes;
        if (destination_pitch < copy_bytes) {
            return com::invalid_argument;
        }
        const std::lock_guard lock(mutex_);
        // Never return stale pre-promotion bytes. Caller-backed WIC destinations
        // observe this failure before their write-through storage is touched.
        if (retained_) return not_implemented;
        auto* output = static_cast<std::byte*>(destination);
        for (std::uint32_t row = 0U; row < height; ++row) {
            std::memcpy(
                output + static_cast<std::size_t>(row) * destination_pitch,
                pixels_.data() +
                    static_cast<std::size_t>(source_rectangle->top + row) *
                        row_bytes_ +
                    static_cast<std::size_t>(source_rectangle->left) * pixel_bytes,
                copy_bytes);
        }
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CaptureForCopy(
        semantic_scene_builder* builder, std::uint32_t* resource_index,
        bitmap_snapshot* snapshot) const noexcept override
    {
        if (builder == nullptr || resource_index == nullptr || snapshot == nullptr) return com::pointer_error;
        {
            const std::lock_guard lock(mutex_);
            if (retained_) return capture_retained_locked(*builder, *resource_index, *snapshot, true);
        }
        return AddToScene(builder, resource_index, snapshot);
    }

    void PROGPU_NATIVE_COM_CALL GetColorContext(
        color_context** value) const noexcept override
    {
        if (value == nullptr) {
            return;
        }
        const std::lock_guard lock(mutex_);
        *value = color_context_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    bitmap_options PROGPU_NATIVE_COM_CALL GetOptions() const noexcept override
    {
        return options_;
    }

    com::result PROGPU_NATIVE_COM_CALL GetSurface(
        com::unknown** dxgi_surface) const noexcept override
    {
        if (dxgi_surface == nullptr) {
            return com::pointer_error;
        }
        *dxgi_surface = nullptr;
        return not_implemented;
    }

    com::result PROGPU_NATIVE_COM_CALL Map(
        map_options options,
        mapped_rect* mapped_rect_value) noexcept override
    {
        if (mapped_rect_value == nullptr) {
            return com::pointer_error;
        }
        mapped_rect_value->pitch = 0U;
        mapped_rect_value->bits = nullptr;
        const std::uint32_t map_bits = static_cast<std::uint32_t>(options);
        const std::uint32_t known_bits =
            static_cast<std::uint32_t>(map_options::read) |
            static_cast<std::uint32_t>(map_options::write) |
            static_cast<std::uint32_t>(map_options::discard);
        if ((map_bits & ~known_bits) != 0U) {
            return com::invalid_argument;
        }
        const std::uint32_t opt_bits = static_cast<std::uint32_t>(options_);
        if ((map_bits & static_cast<std::uint32_t>(map_options::read)) != 0U &&
            (opt_bits & static_cast<std::uint32_t>(bitmap_options::cpu_read)) == 0U) {
            return com::invalid_argument;
        }
        const std::lock_guard lock(mutex_);
        if (mapped_) {
            return wrong_state;
        }
        if (retained_) {
            return not_implemented;
        }
        mapped_ = true;
        mapped_write_ =
            (map_bits & (static_cast<std::uint32_t>(map_options::write) |
                         static_cast<std::uint32_t>(map_options::discard))) != 0U;
        mapped_rect_value->pitch = row_bytes_;
        mapped_rect_value->bits =
            reinterpret_cast<std::uint8_t*>(pixels_.data());
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL Unmap() noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (!mapped_) {
            return wrong_state;
        }
        mapped_ = false;
        if (mapped_write_) {
            mapped_write_ = false;
            ++generation_;
        }
        return com::ok;
    }

private:
    static com::result recording_error(const semantic_scene_builder& builder) noexcept
    {
        return builder.last_error() == scene_build_error::out_of_memory ? com::out_of_memory : failure;
    }

    // Owned bitmap storage is in physical pixels at scale 1. Bitmap DPI and alpha
    // are view metadata; raw upload alpha must survive later shared-view changes.
    static progpu_native_scene_image_draw storage_draw(std::uint32_t width, std::uint32_t height,
        std::uint32_t pitch, progpu_native_image_rect source, progpu_native_image_rect destination) noexcept
    {
        progpu_native_scene_image_draw image{};
        image.image_width = width;
        image.image_height = height;
        image.row_bytes = pitch;
        image.flags = PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED;
        image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
        image.max_anisotropy = 1U;
        image.source_rect = source;
        image.destination_rect = destination;
        image.transform = semantic_scene_builder::identity_transform();
        image.opacity = 1.0F;
        return image;
    }

    bool record_upload(semantic_scene_builder& builder, rectangle_u rectangle,
        const void* source, std::uint32_t pitch) const noexcept
    {
        const auto width = rectangle.right - rectangle.left, height = rectangle.bottom - rectangle.top;
        const auto required = static_cast<std::uint64_t>(pitch) * (height - 1U) +
            static_cast<std::uint64_t>(width) * bitmap_pixel_bytes(properties_.pixel_format_value);
        if (required > PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES || required > std::numeric_limits<std::size_t>::max())
            return false;
        auto image = storage_draw(width, height, pitch, {0, 0, static_cast<float>(width), static_cast<float>(height)},
            {static_cast<float>(rectangle.left), static_cast<float>(rectangle.top),
                static_cast<float>(width), static_cast<float>(height)});
        const bool alpha_only = properties_.pixel_format_value.format == dxgi_format_a8_unorm;
        const auto matrix = bitmap_alpha_matrix(false);
        if (alpha_only) image.flags |= PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX;
        const std::uint32_t flags = alpha_only ? PROGPU_NATIVE_SCENE_IMAGE_R8
            : properties_.pixel_format_value.format == dxgi_format_b8g8r8a8_unorm ? PROGPU_NATIVE_SCENE_IMAGE_BGRA8 : 0U;
        return builder.copy_image_from_memory(image, flags,
            {static_cast<const std::byte*>(source), static_cast<std::size_t>(required)}, alpha_only ? &matrix : nullptr);
    }

    com::result append_upload_locked(rectangle_u rectangle, const void* source, std::uint32_t pitch) noexcept
    {
        const auto required = static_cast<std::uint64_t>(pitch) * (rectangle.bottom - rectangle.top - 1U) +
            static_cast<std::uint64_t>(rectangle.right - rectangle.left) * bitmap_pixel_bytes(properties_.pixel_format_value);
        if (required > PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES || required > std::numeric_limits<std::size_t>::max())
            return com::invalid_argument;
        if (!record_upload(*retained_, rectangle, source, pitch)) return recording_error(*retained_);
        retained_->advance_generation(++generation_);
        return com::ok;
    }

    com::result copy_from_scene_source(const point_2u* destination, resource* source,
        const rectangle_u* rectangle) noexcept
    {
        if (source == nullptr) return com::invalid_argument;
        com::pointer<factory> source_factory;
        source->GetFactory(source_factory.put());
        if (source_factory.get() != owner_.get()) return wrong_factory;
        com::pointer<scene_bitmap_native> native;
        const auto query = source->QueryInterface(scene_bitmap_native_interface_id,
            reinterpret_cast<void**>(native.put()));
        if (com::failed(query) || !native) return not_implemented;
        try {
            semantic_scene_builder captured(1U);
            std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
            bitmap_snapshot snapshot{};
            const auto result = native->CaptureForCopy(&captured, &index, &snapshot);
            if (com::failed(result)) return result;
            const bool same_storage = native->GetStorageIdentity() == this;
            const auto origin = destination == nullptr ? point_2u{} : *destination;
            const auto crop = rectangle == nullptr ? rectangle_u{0U, 0U, snapshot.width, snapshot.height} : *rectangle;
            if (!valid_rectangle(crop) || crop.right > snapshot.width || crop.bottom > snapshot.height ||
                origin.x > size_.width || origin.y > size_.height || crop.right - crop.left > size_.width - origin.x ||
                crop.bottom - crop.top > size_.height - origin.y ||
                snapshot.format.format != properties_.pixel_format_value.format ||
                snapshot.format.alpha != properties_.pixel_format_value.alpha) return com::invalid_argument;
            const std::lock_guard lock(mutex_);
            if (same_storage && origin.x == crop.left && origin.y == crop.top) return com::ok;
            if (generation_ == std::numeric_limits<std::uint64_t>::max()) return failure;
            const bool whole = origin.x == 0U && origin.y == 0U &&
                crop.right - crop.left == size_.width && crop.bottom - crop.top == size_.height;
            std::unique_ptr<semantic_scene_builder> replacement;
            auto scene_id = scene_id_;
            if (!retained_ || whole) {
                if (scene_id == 0U) scene_id = next_compatible_scene_id.fetch_add(1U, std::memory_order_relaxed);
                if (scene_id == 0U || scene_id == std::numeric_limits<std::uint64_t>::max()) return failure;
                replacement = std::make_unique<semantic_scene_builder>(scene_id, generation_);
                if (!whole && !record_upload(*replacement, {0U, 0U, size_.width, size_.height}, pixels_.data(), row_bytes_))
                    return recording_error(*replacement);
            }
            auto& recording = replacement ? *replacement : *retained_;
            auto image = storage_draw(snapshot.copy_image_width == 0U ? snapshot.width : snapshot.copy_image_width,
                snapshot.copy_image_height == 0U ? snapshot.height : snapshot.copy_image_height, snapshot.row_bytes,
                {static_cast<float>(snapshot.copy_source_x) + crop.left, static_cast<float>(snapshot.copy_source_y) + crop.top,
                    static_cast<float>(crop.right - crop.left), static_cast<float>(crop.bottom - crop.top)},
                {static_cast<float>(origin.x), static_cast<float>(origin.y),
                    static_cast<float>(crop.right - crop.left), static_cast<float>(crop.bottom - crop.top)});
            if (snapshot.copy_source_alpha_ignore) image.flags |= PROGPU_NATIVE_SCENE_IMAGE_SOURCE_ALPHA_IGNORE;
            const bool alpha_only = properties_.pixel_format_value.format == dxgi_format_a8_unorm;
            const auto matrix = bitmap_alpha_matrix(snapshot.picture_image);
            if (alpha_only) image.flags |= PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX;
            if (!recording.copy_image_from_builder(std::move(captured), index, image, alpha_only ? &matrix : nullptr))
                return recording_error(recording);
            if (replacement) retained_ = std::move(replacement);
            scene_id_ = scene_id;
            retained_->advance_generation(++generation_);
            return com::ok;
        } catch (const std::bad_alloc&) { return com::out_of_memory; }
        catch (...) { return failure; }
    }

    com::result capture_retained_locked(semantic_scene_builder& builder, std::uint32_t& index,
        bitmap_snapshot& snapshot, bool for_copy = false) const noexcept
    {
        index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (&builder == retained_.get()) return wrong_state;
        if (for_copy) {
            scene_full_image_copy copy{};
            progpu_native_scene_presentation presentation{};
            const progpu_native_image_rect bounds{0, 0, static_cast<float>(size_.width), static_cast<float>(size_.height)};
            if (retained_->try_get_full_image_copy(bounds, size_.width, size_.height, copy, presentation)) {
                const bool picture = (copy.resource_flags & PROGPU_NATIVE_SCENE_IMAGE_PICTURE) != 0U;
                const bool alpha_only = properties_.pixel_format_value.format == dxgi_format_a8_unorm;
                const auto matrix = bitmap_alpha_matrix(picture);
                const auto flags = PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED |
                    (alpha_only ? std::uint32_t{PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX} : 0U);
                const std::uint32_t storage = picture ? std::uint32_t{PROGPU_NATIVE_SCENE_IMAGE_PICTURE}
                    : alpha_only ? std::uint32_t{PROGPU_NATIVE_SCENE_IMAGE_R8}
                    : properties_.pixel_format_value.format == dxgi_format_b8g8r8a8_unorm
                        ? std::uint32_t{PROGPU_NATIVE_SCENE_IMAGE_BGRA8} : 0U;
                if ((copy.image.flags & ~PROGPU_NATIVE_SCENE_IMAGE_SOURCE_ALPHA_IGNORE) == flags &&
                    copy.resource_flags == (PROGPU_NATIVE_SCENE_RECORD_REQUIRED | storage) &&
                    (!alpha_only || std::memcmp(&copy.color_matrix, &matrix, sizeof(matrix)) == 0)) {
                    if (!builder.copy_image_resource_from(*retained_, copy.resource_index, index))
                        return recording_error(builder);
                    snapshot = make_snapshot();
                    snapshot.row_bytes = copy.image.row_bytes;
                    snapshot.picture_image = picture;
                    snapshot.picture_raster_dpi_scale = picture ? presentation.dpi_scale_x : 1.0F;
                    snapshot.picture_raster_dpi_scale_y = picture ? presentation.dpi_scale_y : 1.0F;
                    snapshot.copy_source_alpha_ignore =
                        (copy.image.flags & PROGPU_NATIVE_SCENE_IMAGE_SOURCE_ALPHA_IGNORE) != 0U;
                    snapshot.copy_image_width = copy.image.image_width;
                    snapshot.copy_image_height = copy.image.image_height;
                    snapshot.copy_source_x = static_cast<std::uint32_t>(copy.image.source_rect.x);
                    snapshot.copy_source_y = static_cast<std::uint32_t>(copy.image.source_rect.y);
                    return com::ok;
                }
            }
        }
        std::vector<std::byte> bytes;
        if (!retained_->build(bytes)) return recording_error(*retained_);
        const progpu_native_scene_picture_image picture{sizeof(picture), 0U, size_.width, size_.height,
            1.0F, {0U, 0U, 0U}, {0, 0, 0, 0}};
        if (!builder.add_picture_image(picture, bytes, index)) return recording_error(builder);
        snapshot = make_snapshot();
        return com::ok;
    }

    [[nodiscard]] bitmap_snapshot make_snapshot() const noexcept
    {
        return {
            size_.width,
            size_.height,
            retained_ ? size_.width * 4U : row_bytes_,
            properties_.pixel_format_value,
            properties_.dpi_x,
            properties_.dpi_y,
            generation_, retained_ ? scene_id_ : 0U, retained_ != nullptr};
    }

    friend class com::atomic_reference_count<portable_bitmap>;
    ~portable_bitmap() = default;

    com::atomic_reference_count<portable_bitmap> reference_count_;
    com::pointer<factory> owner_;
    mutable std::mutex mutex_;
    size_u size_{};
    bitmap_properties properties_{};
    std::uint32_t row_bytes_ = 0U;
    std::vector<std::byte> pixels_;
    std::uint64_t generation_ = 1U;
    std::unique_ptr<semantic_scene_builder> retained_;
    std::uint64_t scene_id_ = 0U;
    bitmap_options options_ = bitmap_options::none;
    com::pointer<color_context> color_context_;
    bool mapped_ = false;
    bool mapped_write_ = false;
};

class portable_wic_lock_bitmap final :
    public bitmap,
    public scene_bitmap_native {
public:
    portable_wic_lock_bitmap(
        factory* owner,
        wic_bitmap_lock* source,
        size_u size,
        const bitmap_properties& properties,
        std::uint32_t row_bytes,
        std::byte* pixels,
        std::size_t required_bytes) noexcept
        : owner_(owner),
          source_(source),
          size_(size),
          properties_(properties),
          row_bytes_(row_bytes),
          pixels_(pixels),
          required_bytes_(required_bytes)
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
            com::guid_equal(interface_id, image_interface_id) ||
            com::guid_equal(interface_id, bitmap_interface_id)) {
            *value = static_cast<bitmap*>(this);
        } else if (com::guid_equal(
                interface_id, scene_bitmap_native_interface_id)) {
            *value = static_cast<scene_bitmap_native*>(this);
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

    size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept override
    {
        return {
            static_cast<float>(size_.width) * 96.0F / properties_.dpi_x,
            static_cast<float>(size_.height) * 96.0F / properties_.dpi_y};
    }

    size_u PROGPU_NATIVE_COM_CALL GetPixelSize() const noexcept override
    {
        return size_;
    }

    pixel_format PROGPU_NATIVE_COM_CALL GetPixelFormat()
        const noexcept override
    {
        return properties_.pixel_format_value;
    }

    void PROGPU_NATIVE_COM_CALL GetDpi(
        float* dpi_x,
        float* dpi_y) const noexcept override
    {
        if (dpi_x != nullptr) {
            *dpi_x = properties_.dpi_x;
        }
        if (dpi_y != nullptr) {
            *dpi_y = properties_.dpi_y;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromBitmap(
        const point_2u* destination_point,
        bitmap* source,
        const rectangle_u* source_rectangle) noexcept override
    {
        if (source == nullptr) {
            return com::invalid_argument;
        }
        factory* raw_factory = nullptr;
        source->GetFactory(&raw_factory);
        com::pointer<factory> source_factory;
        source_factory.attach(raw_factory);
        if (source_factory.get() != owner_.get()) {
            return wrong_factory;
        }
        scene_bitmap_native* raw_native = nullptr;
        const com::result query = source->QueryInterface(
            scene_bitmap_native_interface_id,
            reinterpret_cast<void**>(&raw_native));
        com::pointer<scene_bitmap_native> native;
        native.attach(raw_native);
        if (com::failed(query) || !native) {
            return not_implemented;
        }
        bitmap_snapshot source_snapshot{};
        const com::result snapshot_result =
            native->GetSnapshot(&source_snapshot);
        if (com::failed(snapshot_result)) {
            return snapshot_result;
        }
        const rectangle_u actual_source = source_rectangle == nullptr
            ? rectangle_u{0U, 0U, source_snapshot.width,
                source_snapshot.height}
            : *source_rectangle;
        const point_2u actual_destination = destination_point == nullptr
            ? point_2u{0U, 0U}
            : *destination_point;
        if (!valid_rectangle(actual_source) ||
            actual_source.right > source_snapshot.width ||
            actual_source.bottom > source_snapshot.height ||
            actual_destination.x > size_.width ||
            actual_destination.y > size_.height) {
            return com::invalid_argument;
        }
        const std::uint32_t copy_width =
            actual_source.right - actual_source.left;
        const std::uint32_t copy_height =
            actual_source.bottom - actual_source.top;
        if (copy_width > size_.width - actual_destination.x ||
            copy_height > size_.height - actual_destination.y ||
            source_snapshot.format.format !=
                properties_.pixel_format_value.format ||
            source_snapshot.format.alpha !=
                properties_.pixel_format_value.alpha) {
            return com::invalid_argument;
        }
        const auto pixel_bytes = bitmap_pixel_bytes(properties_.pixel_format_value);
        const std::uint32_t compact_pitch = copy_width * pixel_bytes;
        try {
            std::vector<std::byte> copy(
                static_cast<std::size_t>(compact_pitch) * copy_height);
            const com::result copy_result = native->CopyPixels(
                &actual_source,
                properties_.pixel_format_value,
                copy.data(),
                compact_pitch);
            if (com::failed(copy_result)) {
                return copy_result;
            }
            const std::lock_guard lock(mutex_);
            if (generation_ == std::numeric_limits<std::uint64_t>::max()) {
                return failure;
            }
            for (std::uint32_t row = 0U; row < copy_height; ++row) {
                std::memcpy(
                    pixels_ +
                        static_cast<std::size_t>(actual_destination.y + row) *
                            row_bytes_ +
                        static_cast<std::size_t>(actual_destination.x) * pixel_bytes,
                    copy.data() + static_cast<std::size_t>(row) * compact_pitch,
                    compact_pitch);
            }
            ++generation_;
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        } catch (...) {
            return failure;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromRenderTarget(
        const point_2u*, render_target*, const rectangle_u*) noexcept override
    {
        return not_implemented;
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromMemory(
        const rectangle_u* destination_rectangle,
        const void* source_data,
        std::uint32_t pitch) noexcept override
    {
        if (source_data == nullptr) {
            return com::pointer_error;
        }
        const rectangle_u rectangle = destination_rectangle == nullptr
            ? rectangle_u{0U, 0U, size_.width, size_.height}
            : *destination_rectangle;
        if (!valid_rectangle(rectangle) || rectangle.right > size_.width ||
            rectangle.bottom > size_.height) {
            return com::invalid_argument;
        }
        const std::uint32_t width = rectangle.right - rectangle.left;
        const std::uint32_t height = rectangle.bottom - rectangle.top;
        const auto pixel_bytes = bitmap_pixel_bytes(properties_.pixel_format_value);
        const std::uint32_t copy_bytes = width * pixel_bytes;
        if (pitch < copy_bytes) {
            return com::invalid_argument;
        }
        const std::lock_guard lock(mutex_);
        if (generation_ == std::numeric_limits<std::uint64_t>::max()) {
            return failure;
        }
        const auto* source_bytes = static_cast<const std::byte*>(source_data);
        for (std::uint32_t row = 0U; row < height; ++row) {
            std::memcpy(
                pixels_ +
                    static_cast<std::size_t>(rectangle.top + row) * row_bytes_ +
                    static_cast<std::size_t>(rectangle.left) * pixel_bytes,
                source_bytes + static_cast<std::size_t>(row) * pitch,
                copy_bytes);
        }
        ++generation_;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetSnapshot(
        bitmap_snapshot* snapshot) const noexcept override
    {
        if (snapshot == nullptr) {
            return com::pointer_error;
        }
        const std::lock_guard lock(mutex_);
        *snapshot = make_snapshot();
        return com::ok;
    }

    const void* PROGPU_NATIVE_COM_CALL GetStorageIdentity()
        const noexcept override
    {
        return pixels_;
    }

    com::result PROGPU_NATIVE_COM_CALL AddToScene(
        semantic_scene_builder* builder,
        std::uint32_t* resource_index,
        bitmap_snapshot* snapshot) const noexcept override
    {
        if (builder == nullptr || resource_index == nullptr ||
            snapshot == nullptr) {
            return com::pointer_error;
        }
        const std::lock_guard lock(mutex_);
        const std::span<const std::byte> pixels(pixels_, required_bytes_);
        const bool bgra = properties_.pixel_format_value.format ==
            dxgi_format_b8g8r8a8_unorm;
        const bool added = properties_.pixel_format_value.format == dxgi_format_a8_unorm
            ? builder->add_r8_image(size_.width, size_.height, row_bytes_, pixels, *resource_index)
            : bgra
            ? builder->add_bgra8_image(
                size_.width, size_.height, row_bytes_, pixels,
                *resource_index)
            : builder->add_rgba8_image(
                size_.width, size_.height, row_bytes_, pixels,
                *resource_index);
        if (!added) {
            return builder->last_error() == scene_build_error::out_of_memory
                ? com::out_of_memory
                : failure;
        }
        *snapshot = make_snapshot();
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CopyPixels(
        const rectangle_u* source_rectangle,
        pixel_format expected_format,
        void* destination,
        std::uint32_t destination_pitch) const noexcept override
    {
        if (source_rectangle == nullptr || destination == nullptr) {
            return com::pointer_error;
        }
        if (!valid_rectangle(*source_rectangle) ||
            source_rectangle->right > size_.width ||
            source_rectangle->bottom > size_.height ||
            expected_format.format != properties_.pixel_format_value.format ||
            expected_format.alpha != properties_.pixel_format_value.alpha) {
            return com::invalid_argument;
        }
        const std::uint32_t width =
            source_rectangle->right - source_rectangle->left;
        const std::uint32_t height =
            source_rectangle->bottom - source_rectangle->top;
        const auto pixel_bytes = bitmap_pixel_bytes(properties_.pixel_format_value);
        const std::uint32_t copy_bytes = width * pixel_bytes;
        if (destination_pitch < copy_bytes) {
            return com::invalid_argument;
        }
        const std::lock_guard lock(mutex_);
        auto* output = static_cast<std::byte*>(destination);
        for (std::uint32_t row = 0U; row < height; ++row) {
            std::memcpy(
                output + static_cast<std::size_t>(row) * destination_pitch,
                pixels_ +
                    static_cast<std::size_t>(source_rectangle->top + row) *
                        row_bytes_ +
                    static_cast<std::size_t>(source_rectangle->left) * pixel_bytes,
                copy_bytes);
        }
        return com::ok;
    }

private:
    [[nodiscard]] bitmap_snapshot make_snapshot() const noexcept
    {
        return {
            size_.width,
            size_.height,
            row_bytes_,
            properties_.pixel_format_value,
            properties_.dpi_x,
            properties_.dpi_y,
            generation_};
    }

    friend class com::atomic_reference_count<portable_wic_lock_bitmap>;
    ~portable_wic_lock_bitmap() = default;

    com::atomic_reference_count<portable_wic_lock_bitmap> reference_count_;
    com::pointer<factory> owner_;
    com::pointer<wic_bitmap_lock> source_;
    mutable std::mutex mutex_;
    size_u size_{};
    bitmap_properties properties_{};
    std::uint32_t row_bytes_ = 0U;
    std::byte* pixels_ = nullptr;
    std::size_t required_bytes_ = 0U;
    std::uint64_t generation_ = 1U;
};

class portable_shared_bitmap final :
    public bitmap,
    public scene_bitmap_native,
    public scene_render_target_native {
public:
    portable_shared_bitmap(
        factory* owner,
        bitmap* source,
        com::pointer<scene_bitmap_native> source_native,
        size_u size,
        const bitmap_properties& properties,
        pixel_format source_format) noexcept
        : owner_(owner),
          source_(source),
          source_native_(std::move(source_native)),
          size_(size),
          properties_(properties),
          source_format_(source_format)
    {
        source_.as(scene_render_target_native_interface_id, source_scene_);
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
            com::guid_equal(interface_id, image_interface_id) ||
            com::guid_equal(interface_id, bitmap_interface_id)) {
            *value = static_cast<bitmap*>(this);
        } else if (com::guid_equal(
                interface_id, scene_bitmap_native_interface_id)) {
            *value = static_cast<scene_bitmap_native*>(this);
        } else if (source_scene_ && com::guid_equal(
                interface_id, scene_render_target_native_interface_id)) {
            *value = static_cast<scene_render_target_native*>(this);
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

    size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept override
    {
        return {
            static_cast<float>(size_.width) * 96.0F / properties_.dpi_x,
            static_cast<float>(size_.height) * 96.0F / properties_.dpi_y};
    }

    size_u PROGPU_NATIVE_COM_CALL GetPixelSize() const noexcept override
    {
        return size_;
    }

    pixel_format PROGPU_NATIVE_COM_CALL GetPixelFormat()
        const noexcept override
    {
        return properties_.pixel_format_value;
    }

    void PROGPU_NATIVE_COM_CALL GetDpi(
        float* dpi_x,
        float* dpi_y) const noexcept override
    {
        if (dpi_x != nullptr) {
            *dpi_x = properties_.dpi_x;
        }
        if (dpi_y != nullptr) {
            *dpi_y = properties_.dpi_y;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromBitmap(
        const point_2u* destination_point,
        bitmap* source,
        const rectangle_u* source_rectangle) noexcept override
    {
        return source_->CopyFromBitmap(
            destination_point, source, source_rectangle);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromRenderTarget(
        const point_2u* destination_point,
        render_target* source,
        const rectangle_u* source_rectangle) noexcept override
    {
        return source_->CopyFromRenderTarget(
            destination_point, source, source_rectangle);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromMemory(
        const rectangle_u* destination_rectangle,
        const void* source_data,
        std::uint32_t pitch) noexcept override
    {
        return source_->CopyFromMemory(
            destination_rectangle, source_data, pitch);
    }

    com::result PROGPU_NATIVE_COM_CALL GetSnapshot(
        bitmap_snapshot* snapshot) const noexcept override
    {
        if (snapshot == nullptr) {
            return com::pointer_error;
        }
        const com::result result = source_native_->GetSnapshot(snapshot);
        if (com::succeeded(result)) {
            apply_view(*snapshot);
        }
        return result;
    }

    const void* PROGPU_NATIVE_COM_CALL GetStorageIdentity()
        const noexcept override
    {
        return source_native_->GetStorageIdentity();
    }

    com::result PROGPU_NATIVE_COM_CALL AddToScene(
        semantic_scene_builder* builder,
        std::uint32_t* resource_index,
        bitmap_snapshot* snapshot) const noexcept override
    {
        if (snapshot == nullptr) {
            return com::pointer_error;
        }
        const com::result result = source_native_->AddToScene(
            builder, resource_index, snapshot);
        if (com::succeeded(result)) {
            apply_view(*snapshot);
        }
        return result;
    }

    com::result PROGPU_NATIVE_COM_CALL CopyPixels(
        const rectangle_u* source_rectangle,
        pixel_format expected_format,
        void* destination,
        std::uint32_t destination_pitch) const noexcept override
    {
        if (expected_format.format != properties_.pixel_format_value.format ||
            expected_format.alpha != properties_.pixel_format_value.alpha) {
            return com::invalid_argument;
        }
        return source_native_->CopyPixels(
            source_rectangle,
            source_format_,
            destination,
            destination_pitch);
    }

    com::result PROGPU_NATIVE_COM_CALL CaptureForCopy(
        semantic_scene_builder* builder, std::uint32_t* resource_index,
        bitmap_snapshot* snapshot) const noexcept override
    {
        if (snapshot == nullptr) return com::pointer_error;
        const auto result = source_native_->CaptureForCopy(builder, resource_index, snapshot);
        if (com::succeeded(result)) apply_view(*snapshot);
        return result;
    }

private:
    void apply_view(bitmap_snapshot& snapshot) const noexcept
    {
        snapshot.format = properties_.pixel_format_value;
        snapshot.dpi_x = properties_.dpi_x;
        snapshot.dpi_y = properties_.dpi_y;
    }

public:
    std::uint64_t PROGPU_NATIVE_COM_CALL GetRequiredSceneSize() const noexcept override
    {
        return source_scene_ ? source_scene_->GetRequiredSceneSize() : 0U;
    }

    com::result PROGPU_NATIVE_COM_CALL BuildScene(void* destination,
        std::uint64_t destination_size, std::uint64_t* written) const noexcept override
    {
        if (source_scene_) return source_scene_->BuildScene(destination, destination_size, written);
        if (written != nullptr) *written = 0U;
        return not_implemented;
    }

    void PROGPU_NATIVE_COM_CALL GetSummary(scene_render_target_summary* summary) const noexcept override
    {
        if (source_scene_) source_scene_->GetSummary(summary);
        else if (summary != nullptr) *summary = {};
    }

private:
    friend class com::atomic_reference_count<portable_shared_bitmap>;
    ~portable_shared_bitmap() = default;

    com::atomic_reference_count<portable_shared_bitmap> reference_count_;
    com::pointer<factory> owner_;
    com::pointer<bitmap> source_;
    com::pointer<scene_bitmap_native> source_native_;
    com::pointer<scene_render_target_native> source_scene_;
    size_u size_{};
    bitmap_properties properties_{};
    pixel_format source_format_{};
};

class portable_bitmap_brush final :
    public bitmap_brush1,
    public scene_bitmap_brush_native {
public:
    portable_bitmap_brush(
        factory* owner,
        bitmap* source,
        const bitmap_brush_properties& bitmap_properties_value,
        const brush_properties& properties,
        interpolation_mode interpolation1 = interpolation_mode::linear) noexcept
        : owner_(owner),
          source_(source),
          extend_x_(bitmap_properties_value.extend_mode_x),
          extend_y_(bitmap_properties_value.extend_mode_y),
          interpolation_(bitmap_properties_value.interpolation_mode),
          interpolation1_(
              bitmap_properties_value.interpolation_mode ==
                      bitmap_interpolation_mode::nearest_neighbor &&
                  interpolation1 == interpolation_mode::linear
                  ? interpolation_mode::nearest_neighbor
                  : interpolation1),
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
            com::guid_equal(interface_id, bitmap_brush_interface_id)) {
            *value = static_cast<bitmap_brush*>(this);
        } else if (com::guid_equal(
                interface_id, bitmap_brush1_interface_id)) {
            *value = static_cast<bitmap_brush1*>(this);
        } else if (com::guid_equal(
                interface_id, scene_bitmap_brush_native_interface_id)) {
            *value = static_cast<scene_bitmap_brush_native*>(this);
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
        if (valid_opacity(opacity)) {
            const std::lock_guard lock(mutex_);
            opacity_ = opacity;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept override
    {
        if (transform != nullptr && core::valid_transform(transform)) {
            const std::lock_guard lock(mutex_);
            transform_ = *transform;
        }
    }

    float PROGPU_NATIVE_COM_CALL GetOpacity() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return opacity_;
    }

    void PROGPU_NATIVE_COM_CALL GetTransform(
        matrix_3x2_f* transform) const noexcept override
    {
        if (transform != nullptr) {
            const std::lock_guard lock(mutex_);
            *transform = transform_;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetExtendModeX(
        extend_mode extend) noexcept override
    {
        if (valid_extend_mode(extend)) {
            const std::lock_guard lock(mutex_);
            extend_x_ = extend;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetExtendModeY(
        extend_mode extend) noexcept override
    {
        if (valid_extend_mode(extend)) {
            const std::lock_guard lock(mutex_);
            extend_y_ = extend;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetInterpolationMode(
        bitmap_interpolation_mode interpolation) noexcept override
    {
        if (valid_bitmap_interpolation_mode(interpolation)) {
            const std::lock_guard lock(mutex_);
            interpolation_ = interpolation;
            interpolation1_ =
                interpolation == bitmap_interpolation_mode::nearest_neighbor
                    ? interpolation_mode::nearest_neighbor
                    : interpolation_mode::linear;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetBitmap(bitmap* value) noexcept override
    {
        if (value != nullptr) {
            factory* raw_factory = nullptr;
            value->GetFactory(&raw_factory);
            com::pointer<factory> value_factory;
            value_factory.attach(raw_factory);
            if (value_factory.get() != owner_.get()) {
                return;
            }
        }
        const std::lock_guard lock(mutex_);
        source_ = com::pointer<bitmap>(value);
    }

    extend_mode PROGPU_NATIVE_COM_CALL GetExtendModeX()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return extend_x_;
    }

    extend_mode PROGPU_NATIVE_COM_CALL GetExtendModeY()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return extend_y_;
    }

    bitmap_interpolation_mode PROGPU_NATIVE_COM_CALL GetInterpolationMode()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return interpolation_;
    }

    void PROGPU_NATIVE_COM_CALL GetBitmap(bitmap** value)
        const noexcept override
    {
        if (value == nullptr) {
            return;
        }
        const std::lock_guard lock(mutex_);
        *value = source_.get();
        if (*value != nullptr) {
            (*value)->AddRef();
        }
    }

    void PROGPU_NATIVE_COM_CALL SetInterpolationMode1(
        interpolation_mode interpolation) noexcept override
    {
        if (static_cast<std::uint32_t>(interpolation) <=
            static_cast<std::uint32_t>(interpolation_mode::high_quality_cubic)) {
            const std::lock_guard lock(mutex_);
            interpolation1_ = interpolation;
            interpolation_ =
                interpolation == interpolation_mode::nearest_neighbor
                    ? bitmap_interpolation_mode::nearest_neighbor
                    : bitmap_interpolation_mode::linear;
        }
    }

    interpolation_mode PROGPU_NATIVE_COM_CALL GetInterpolationMode1()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return interpolation1_;
    }

    com::result PROGPU_NATIVE_COM_CALL GetSceneSnapshot(
        bitmap** source,
        extend_mode* extend_x,
        extend_mode* extend_y,
        bitmap_interpolation_mode* interpolation,
        float* opacity,
        matrix_3x2_f* transform) const noexcept override
    {
        if (source == nullptr || extend_x == nullptr || extend_y == nullptr ||
            interpolation == nullptr || opacity == nullptr ||
            transform == nullptr) {
            return com::pointer_error;
        }
        const std::lock_guard lock(mutex_);
        *source = source_.get();
        if (*source != nullptr) {
            (*source)->AddRef();
        }
        *extend_x = extend_x_;
        *extend_y = extend_y_;
        *interpolation = interpolation_;
        *opacity = opacity_;
        *transform = transform_;
        return com::ok;
    }

private:
    friend class com::atomic_reference_count<portable_bitmap_brush>;
    ~portable_bitmap_brush() = default;

    com::atomic_reference_count<portable_bitmap_brush> reference_count_;
    com::pointer<factory> owner_;
    mutable std::mutex mutex_;
    com::pointer<bitmap> source_;
    extend_mode extend_x_ = extend_mode::clamp;
    extend_mode extend_y_ = extend_mode::clamp;
    bitmap_interpolation_mode interpolation_ =
        bitmap_interpolation_mode::linear;
    interpolation_mode interpolation1_ = interpolation_mode::linear;
    float opacity_ = 1.0F;
    matrix_3x2_f transform_ = identity_transform;
};

class portable_gradient_stop_collection final :
    public gradient_stop_collection1 {
public:
    portable_gradient_stop_collection(
        factory* owner,
        std::vector<gradient_stop> stops,
        gamma interpolation_gamma,
        extend_mode extend,
        color_space pre_interpolation_space = color_space::srgb,
        color_space post_interpolation_space = color_space::srgb,
        buffer_precision precision = buffer_precision::precision_8bpc_unorm,
        color_interpolation_mode interpolation_mode_value =
            color_interpolation_mode::premultiplied) noexcept
        : owner_(owner),
          stops_(std::move(stops)),
          interpolation_gamma_(interpolation_gamma),
          extend_(extend),
          pre_interpolation_space_(pre_interpolation_space),
          post_interpolation_space_(post_interpolation_space),
          precision_(precision),
          interpolation_mode_(interpolation_mode_value)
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
            com::guid_equal(
                interface_id, gradient_stop_collection_interface_id)) {
            *value = static_cast<gradient_stop_collection*>(this);
            AddRef();
            return com::ok;
        }
        if (com::guid_equal(
                interface_id, gradient_stop_collection1_interface_id)) {
            *value = static_cast<gradient_stop_collection1*>(this);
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

    std::uint32_t PROGPU_NATIVE_COM_CALL GetGradientStopCount()
        const noexcept override
    {
        return static_cast<std::uint32_t>(stops_.size());
    }

    void PROGPU_NATIVE_COM_CALL GetGradientStops(
        gradient_stop* gradient_stops,
        std::uint32_t gradient_stop_count) const noexcept override
    {
        if (gradient_stops == nullptr || gradient_stop_count == 0U) {
            return;
        }
        const std::size_t copy_count = std::min<std::size_t>(
            gradient_stop_count, stops_.size());
        std::copy_n(stops_.begin(), copy_count, gradient_stops);
    }

    gamma PROGPU_NATIVE_COM_CALL GetColorInterpolationGamma()
        const noexcept override
    {
        return interpolation_gamma_;
    }

    extend_mode PROGPU_NATIVE_COM_CALL GetExtendMode()
        const noexcept override
    {
        return extend_;
    }

    void PROGPU_NATIVE_COM_CALL GetGradientStops1(
        gradient_stop* gradient_stops,
        std::uint32_t gradient_stop_count) const noexcept override
    {
        GetGradientStops(gradient_stops, gradient_stop_count);
    }

    color_space PROGPU_NATIVE_COM_CALL GetPreInterpolationSpace()
        const noexcept override
    {
        return pre_interpolation_space_;
    }

    color_space PROGPU_NATIVE_COM_CALL GetPostInterpolationSpace()
        const noexcept override
    {
        return post_interpolation_space_;
    }

    buffer_precision PROGPU_NATIVE_COM_CALL GetBufferPrecision()
        const noexcept override
    {
        return precision_;
    }

    color_interpolation_mode PROGPU_NATIVE_COM_CALL GetColorInterpolationMode()
        const noexcept override
    {
        return interpolation_mode_;
    }

private:
    friend class com::atomic_reference_count<
        portable_gradient_stop_collection>;
    ~portable_gradient_stop_collection() = default;

    com::atomic_reference_count<portable_gradient_stop_collection>
        reference_count_;
    com::pointer<factory> owner_;
    std::vector<gradient_stop> stops_;
    gamma interpolation_gamma_ = gamma::gamma_2_2;
    extend_mode extend_ = extend_mode::clamp;
    color_space pre_interpolation_space_ = color_space::srgb;
    color_space post_interpolation_space_ = color_space::srgb;
    buffer_precision precision_ = buffer_precision::precision_8bpc_unorm;
    color_interpolation_mode interpolation_mode_ =
        color_interpolation_mode::premultiplied;
};

class portable_linear_gradient_brush final :
    public linear_gradient_brush {
public:
    portable_linear_gradient_brush(
        factory* owner,
        const linear_gradient_brush_properties& gradient_properties,
        const brush_properties& properties,
        gradient_stop_collection* stops) noexcept
        : owner_(owner),
          stops_(stops),
          start_(gradient_properties.start_point),
          end_(gradient_properties.end_point),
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
            com::guid_equal(
                interface_id, linear_gradient_brush_interface_id)) {
            *value = static_cast<linear_gradient_brush*>(this);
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
        if (valid_opacity(opacity)) {
            const std::lock_guard lock(mutex_);
            opacity_ = opacity;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept override
    {
        if (transform != nullptr && core::valid_transform(transform)) {
            const std::lock_guard lock(mutex_);
            transform_ = *transform;
        }
    }

    float PROGPU_NATIVE_COM_CALL GetOpacity() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return opacity_;
    }

    void PROGPU_NATIVE_COM_CALL GetTransform(
        matrix_3x2_f* transform) const noexcept override
    {
        if (transform != nullptr) {
            const std::lock_guard lock(mutex_);
            *transform = transform_;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetStartPoint(point_2f start_point)
        noexcept override
    {
        if (valid_point(start_point)) {
            const std::lock_guard lock(mutex_);
            start_ = start_point;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetEndPoint(point_2f end_point)
        noexcept override
    {
        if (valid_point(end_point)) {
            const std::lock_guard lock(mutex_);
            end_ = end_point;
        }
    }

    point_2f PROGPU_NATIVE_COM_CALL GetStartPoint()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return start_;
    }

    point_2f PROGPU_NATIVE_COM_CALL GetEndPoint() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return end_;
    }

    void PROGPU_NATIVE_COM_CALL GetGradientStopCollection(
        gradient_stop_collection** collection) const noexcept override
    {
        if (collection == nullptr) {
            return;
        }
        *collection = stops_.get();
        if (*collection != nullptr) {
            (*collection)->AddRef();
        }
    }

private:
    friend class com::atomic_reference_count<portable_linear_gradient_brush>;
    ~portable_linear_gradient_brush() = default;

    com::atomic_reference_count<portable_linear_gradient_brush>
        reference_count_;
    com::pointer<factory> owner_;
    com::pointer<gradient_stop_collection> stops_;
    mutable std::mutex mutex_;
    point_2f start_{};
    point_2f end_{};
    float opacity_ = 1.0F;
    matrix_3x2_f transform_ = identity_transform;
};

class portable_radial_gradient_brush final :
    public radial_gradient_brush {
public:
    portable_radial_gradient_brush(
        factory* owner,
        const radial_gradient_brush_properties& gradient_properties,
        const brush_properties& properties,
        gradient_stop_collection* stops) noexcept
        : owner_(owner),
          stops_(stops),
          center_(gradient_properties.center),
          origin_offset_(gradient_properties.gradient_origin_offset),
          radius_x_(gradient_properties.radius_x),
          radius_y_(gradient_properties.radius_y),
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
            com::guid_equal(
                interface_id, radial_gradient_brush_interface_id)) {
            *value = static_cast<radial_gradient_brush*>(this);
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
        if (valid_opacity(opacity)) {
            const std::lock_guard lock(mutex_);
            opacity_ = opacity;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept override
    {
        if (transform != nullptr && core::valid_transform(transform)) {
            const std::lock_guard lock(mutex_);
            transform_ = *transform;
        }
    }

    float PROGPU_NATIVE_COM_CALL GetOpacity() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return opacity_;
    }

    void PROGPU_NATIVE_COM_CALL GetTransform(
        matrix_3x2_f* transform) const noexcept override
    {
        if (transform != nullptr) {
            const std::lock_guard lock(mutex_);
            *transform = transform_;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetCenter(point_2f center) noexcept override
    {
        if (valid_point(center)) {
            const std::lock_guard lock(mutex_);
            center_ = center;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetGradientOriginOffset(
        point_2f gradient_origin_offset) noexcept override
    {
        if (valid_point(gradient_origin_offset)) {
            const std::lock_guard lock(mutex_);
            origin_offset_ = gradient_origin_offset;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetRadiusX(float radius_x) noexcept override
    {
        if (std::isfinite(radius_x) && radius_x >= 0.0F) {
            const std::lock_guard lock(mutex_);
            radius_x_ = radius_x;
        }
    }

    void PROGPU_NATIVE_COM_CALL SetRadiusY(float radius_y) noexcept override
    {
        if (std::isfinite(radius_y) && radius_y >= 0.0F) {
            const std::lock_guard lock(mutex_);
            radius_y_ = radius_y;
        }
    }

    point_2f PROGPU_NATIVE_COM_CALL GetCenter() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return center_;
    }

    point_2f PROGPU_NATIVE_COM_CALL GetGradientOriginOffset()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return origin_offset_;
    }

    float PROGPU_NATIVE_COM_CALL GetRadiusX() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return radius_x_;
    }

    float PROGPU_NATIVE_COM_CALL GetRadiusY() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return radius_y_;
    }

    void PROGPU_NATIVE_COM_CALL GetGradientStopCollection(
        gradient_stop_collection** collection) const noexcept override
    {
        if (collection == nullptr) {
            return;
        }
        *collection = stops_.get();
        if (*collection != nullptr) {
            (*collection)->AddRef();
        }
    }

private:
    friend class com::atomic_reference_count<portable_radial_gradient_brush>;
    ~portable_radial_gradient_brush() = default;

    com::atomic_reference_count<portable_radial_gradient_brush>
        reference_count_;
    com::pointer<factory> owner_;
    com::pointer<gradient_stop_collection> stops_;
    mutable std::mutex mutex_;
    point_2f center_{};
    point_2f origin_offset_{};
    float radius_x_ = 0.0F;
    float radius_y_ = 0.0F;
    float opacity_ = 1.0F;
    matrix_3x2_f transform_ = identity_transform;
};

class portable_mesh;

class portable_tessellation_sink final : public tessellation_sink {
public:
    explicit portable_tessellation_sink(portable_mesh* owner) noexcept;

    com::result PROGPU_NATIVE_COM_CALL QueryInterface(
        com::guid_ref interface_id,
        void** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, tessellation_sink_interface_id)) {
            *value = static_cast<tessellation_sink*>(this);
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

    void PROGPU_NATIVE_COM_CALL AddTriangles(
        const triangle* values,
        std::uint32_t value_count) noexcept override
    {
        if (closed_ || com::failed(failure_) || value_count == 0U) {
            return;
        }
        const std::size_t maximum_count =
            (std::numeric_limits<std::uint32_t>::max)();
        if (values == nullptr || triangles_.size() > maximum_count ||
            value_count > maximum_count - triangles_.size()) {
            failure_ = com::invalid_argument;
            return;
        }
        for (std::uint32_t index = 0U; index < value_count; ++index) {
            if (!valid_point(values[index].point1) ||
                !valid_point(values[index].point2) ||
                !valid_point(values[index].point3)) {
                failure_ = com::invalid_argument;
                return;
            }
        }
        try {
            triangles_.insert(
                triangles_.end(), values, values + value_count);
        } catch (const std::bad_alloc&) {
            failure_ = com::out_of_memory;
        } catch (...) {
            failure_ = failure;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL Close() noexcept override;

private:
    friend class com::atomic_reference_count<portable_tessellation_sink>;
    ~portable_tessellation_sink() = default;

    com::atomic_reference_count<portable_tessellation_sink> reference_count_;
    com::pointer<portable_mesh> owner_;
    std::vector<triangle> triangles_;
    com::result failure_ = com::ok;
    bool closed_ = false;
};

class portable_mesh final : public mesh, public scene_mesh_native {
public:
    portable_mesh(factory* owner, const void* target) noexcept
        : owner_(owner), target_(target)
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
            com::guid_equal(interface_id, mesh_interface_id)) {
            *value = static_cast<mesh*>(this);
        } else if (com::guid_equal(
                interface_id, scene_mesh_native_interface_id)) {
            *value = static_cast<scene_mesh_native*>(this);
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

    com::result PROGPU_NATIVE_COM_CALL Open(
        tessellation_sink** sink) noexcept override;

    com::result PROGPU_NATIVE_COM_CALL GetTriangles(
        const void* target,
        const triangle** values,
        std::uint32_t* value_count) const noexcept override
    {
        if (values == nullptr || value_count == nullptr) {
            return com::pointer_error;
        }
        *values = nullptr;
        *value_count = 0U;
        const std::lock_guard lock(mutex_);
        if (target != target_) {
            return wrong_factory;
        }
        if (!closed_) {
            return wrong_state;
        }
        *values = triangles_.data();
        *value_count = static_cast<std::uint32_t>(triangles_.size());
        return com::ok;
    }

    com::result Commit(
        std::vector<triangle> values,
        com::result result) noexcept
    {
        const std::lock_guard lock(mutex_);
        if (!open_ || closed_) {
            return wrong_state;
        }
        closed_ = true;
        if (com::failed(result)) {
            return result;
        }
        triangles_ = std::move(values);
        return com::ok;
    }

private:
    friend class com::atomic_reference_count<portable_mesh>;
    ~portable_mesh() = default;

    com::atomic_reference_count<portable_mesh> reference_count_;
    com::pointer<factory> owner_;
    const void* target_ = nullptr;
    mutable std::mutex mutex_;
    std::vector<triangle> triangles_;
    bool open_ = false;
    bool closed_ = false;
};

portable_tessellation_sink::portable_tessellation_sink(
    portable_mesh* owner) noexcept
    : owner_(owner)
{
}

com::result portable_tessellation_sink::Close() noexcept
{
    if (closed_) {
        return wrong_state;
    }
    closed_ = true;
    const com::result result = owner_->Commit(
        std::move(triangles_), failure_);
    owner_.reset();
    return result;
}

com::result portable_mesh::Open(tessellation_sink** sink) noexcept
{
    if (sink == nullptr) {
        return com::pointer_error;
    }
    *sink = nullptr;
    const std::lock_guard lock(mutex_);
    if (open_ || closed_) {
        return wrong_state;
    }
    auto* created = new (std::nothrow) portable_tessellation_sink(this);
    if (created == nullptr) {
        return com::out_of_memory;
    }
    open_ = true;
    *sink = created;
    return com::ok;
}

class portable_layer final : public layer, public scene_layer_native {
public:
    portable_layer(factory* owner, size_f size) noexcept
        : owner_(owner), size_(size)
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
            com::guid_equal(interface_id, layer_interface_id)) {
            *value = static_cast<layer*>(this);
        } else if (com::guid_equal(
                interface_id, scene_layer_native_interface_id)) {
            *value = static_cast<scene_layer_native*>(this);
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

    size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return size_;
    }

    com::result PROGPU_NATIVE_COM_CALL BeginUse(
        const void* target,
        size_f required_size) noexcept override
    {
        if (target == nullptr || !std::isfinite(required_size.width) ||
            !std::isfinite(required_size.height) ||
            required_size.width < 0.0F || required_size.height < 0.0F) {
            return com::invalid_argument;
        }
        const std::lock_guard lock(mutex_);
        if (target_ != nullptr) {
            return wrong_state;
        }
        size_.width = std::max(size_.width, required_size.width);
        size_.height = std::max(size_.height, required_size.height);
        target_ = target;
        return com::ok;
    }

#if defined(__GNUC__) && !defined(__clang__) && __GNUC__ == 13 && \
    defined(__aarch64__) && defined(__SANITIZE_ADDRESS__)
    // GCC 13 ARM64 sanitizer IPA replaces this secondary-base thunk with
    // __ubsan_handle_builtin_unreachable even for a live portable_layer.
    // Keep the method instrumented, but opaque to that optimizer. Remove
    // this workaround when the GCC 13 sanitizer lane is retired/qualified.
    __attribute__((noipa))
#endif
    void PROGPU_NATIVE_COM_CALL EndUse(
        const void* target) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (target_ == target) {
            target_ = nullptr;
        }
    }

private:
    friend class com::atomic_reference_count<portable_layer>;
    ~portable_layer() = default;

    com::atomic_reference_count<portable_layer> reference_count_;
    com::pointer<factory> owner_;
    mutable std::mutex mutex_;
    size_f size_{};
    const void* target_ = nullptr;
};

class portable_render_target_bitmap final :
    public bitmap,
    public scene_render_target_native,
    public scene_bitmap_native {
public:
    portable_render_target_bitmap(
        factory* owner,
        render_target* target,
        scene_render_target_native* scene,
        scene_bitmap_native* bitmap_source,
        size_u pixel_size,
        pixel_format format,
        float dpi_x,
        float dpi_y) noexcept
        : owner_(owner),
          target_(target),
          scene_(scene),
          bitmap_source_(bitmap_source),
          pixel_size_(pixel_size),
          format_(format),
          dpi_x_(dpi_x),
          dpi_y_(dpi_y)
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
            com::guid_equal(interface_id, image_interface_id) ||
            com::guid_equal(interface_id, bitmap_interface_id)) {
            *value = static_cast<bitmap*>(this);
        } else if (com::guid_equal(
                interface_id, scene_render_target_native_interface_id)) {
            *value = static_cast<scene_render_target_native*>(this);
        } else if (com::guid_equal(interface_id, scene_bitmap_native_interface_id)) {
            *value = static_cast<scene_bitmap_native*>(this);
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

    size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept override
    {
        return {
            static_cast<float>(pixel_size_.width) * 96.0F / dpi_x_,
            static_cast<float>(pixel_size_.height) * 96.0F / dpi_y_};
    }

    size_u PROGPU_NATIVE_COM_CALL GetPixelSize() const noexcept override
    {
        return pixel_size_;
    }

    pixel_format PROGPU_NATIVE_COM_CALL GetPixelFormat()
        const noexcept override
    {
        return format_;
    }

    void PROGPU_NATIVE_COM_CALL GetDpi(
        float* dpi_x,
        float* dpi_y) const noexcept override
    {
        if (dpi_x != nullptr) {
            *dpi_x = dpi_x_;
        }
        if (dpi_y != nullptr) {
            *dpi_y = dpi_y_;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromBitmap(
        const point_2u* destination, bitmap* source, const rectangle_u* rectangle) noexcept override
    {
        return bitmap_source_->CopyFromBitmap(destination, source, rectangle);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromRenderTarget(
        const point_2u* destination, render_target* source, const rectangle_u* rectangle) noexcept override
    {
        return bitmap_source_->CopyFromRenderTarget(destination, source, rectangle);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromMemory(
        const rectangle_u* destination, const void* source, std::uint32_t pitch) noexcept override
    {
        return bitmap_source_->CopyFromMemory(destination, source, pitch);
    }

    const void* PROGPU_NATIVE_COM_CALL GetStorageIdentity() const noexcept override
    {
        return target_.get();
    }

    com::result PROGPU_NATIVE_COM_CALL GetSnapshot(bitmap_snapshot* snapshot) const noexcept override
    {
        return bitmap_source_->GetSnapshot(snapshot);
    }

    com::result PROGPU_NATIVE_COM_CALL AddToScene(
        semantic_scene_builder* builder, std::uint32_t* resource_index,
        bitmap_snapshot* snapshot) const noexcept override
    {
        return bitmap_source_->AddToScene(builder, resource_index, snapshot);
    }

    com::result PROGPU_NATIVE_COM_CALL CaptureForCopy(
        semantic_scene_builder* builder, std::uint32_t* resource_index,
        bitmap_snapshot* snapshot) const noexcept override
    {
        return bitmap_source_->CaptureForCopy(builder, resource_index, snapshot);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyPixels(
        const rectangle_u*, pixel_format, void*, std::uint32_t) const noexcept override
    {
        // CPU readback is a separate explicit API operation, never a draw fallback.
        return not_implemented;
    }

    std::uint64_t PROGPU_NATIVE_COM_CALL GetRequiredSceneSize()
        const noexcept override
    {
        return scene_->GetRequiredSceneSize();
    }

    com::result PROGPU_NATIVE_COM_CALL BuildScene(
        void* destination,
        std::uint64_t destination_size,
        std::uint64_t* bytes_written) const noexcept override
    {
        return scene_->BuildScene(
            destination, destination_size, bytes_written);
    }

    void PROGPU_NATIVE_COM_CALL GetSummary(
        scene_render_target_summary* summary) const noexcept override
    {
        scene_->GetSummary(summary);
    }

private:
    friend class com::atomic_reference_count<portable_render_target_bitmap>;
    ~portable_render_target_bitmap() = default;

    com::atomic_reference_count<portable_render_target_bitmap>
        reference_count_;
    com::pointer<factory> owner_;
    com::pointer<render_target> target_;
    com::pointer<scene_render_target_native> scene_;
    com::pointer<scene_bitmap_native> bitmap_source_;
    size_u pixel_size_{};
    pixel_format format_{};
    float dpi_x_ = 96.0F;
    float dpi_y_ = 96.0F;
};

class portable_shared_render_target_bitmap final :
    public bitmap,
    public scene_render_target_native {
public:
    portable_shared_render_target_bitmap(
        factory* owner,
        bitmap* source,
        com::pointer<scene_render_target_native> scene,
        size_u pixel_size,
        pixel_format format,
        float dpi_x,
        float dpi_y) noexcept
        : owner_(owner),
          source_(source),
          scene_(std::move(scene)),
          pixel_size_(pixel_size),
          format_(format),
          dpi_x_(dpi_x),
          dpi_y_(dpi_y)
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
            com::guid_equal(interface_id, image_interface_id) ||
            com::guid_equal(interface_id, bitmap_interface_id)) {
            *value = static_cast<bitmap*>(this);
        } else if (com::guid_equal(
                interface_id, scene_render_target_native_interface_id)) {
            *value = static_cast<scene_render_target_native*>(this);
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

    size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept override
    {
        return {
            static_cast<float>(pixel_size_.width) * 96.0F / dpi_x_,
            static_cast<float>(pixel_size_.height) * 96.0F / dpi_y_};
    }

    size_u PROGPU_NATIVE_COM_CALL GetPixelSize() const noexcept override
    {
        return pixel_size_;
    }

    pixel_format PROGPU_NATIVE_COM_CALL GetPixelFormat()
        const noexcept override
    {
        return format_;
    }

    void PROGPU_NATIVE_COM_CALL GetDpi(
        float* dpi_x,
        float* dpi_y) const noexcept override
    {
        if (dpi_x != nullptr) {
            *dpi_x = dpi_x_;
        }
        if (dpi_y != nullptr) {
            *dpi_y = dpi_y_;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromBitmap(
        const point_2u* destination_point,
        bitmap* source,
        const rectangle_u* source_rectangle) noexcept override
    {
        return source_->CopyFromBitmap(
            destination_point, source, source_rectangle);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromRenderTarget(
        const point_2u* destination_point,
        render_target* source,
        const rectangle_u* source_rectangle) noexcept override
    {
        return source_->CopyFromRenderTarget(
            destination_point, source, source_rectangle);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromMemory(
        const rectangle_u* destination_rectangle,
        const void* source_data,
        std::uint32_t pitch) noexcept override
    {
        return source_->CopyFromMemory(
            destination_rectangle, source_data, pitch);
    }

    std::uint64_t PROGPU_NATIVE_COM_CALL GetRequiredSceneSize()
        const noexcept override
    {
        return scene_->GetRequiredSceneSize();
    }

    com::result PROGPU_NATIVE_COM_CALL BuildScene(
        void* destination,
        std::uint64_t destination_size,
        std::uint64_t* bytes_written) const noexcept override
    {
        return scene_->BuildScene(
            destination, destination_size, bytes_written);
    }

    void PROGPU_NATIVE_COM_CALL GetSummary(
        scene_render_target_summary* summary) const noexcept override
    {
        scene_->GetSummary(summary);
    }

private:
    friend class com::atomic_reference_count<
        portable_shared_render_target_bitmap>;
    ~portable_shared_render_target_bitmap() = default;

    com::atomic_reference_count<portable_shared_render_target_bitmap>
        reference_count_;
    com::pointer<factory> owner_;
    com::pointer<bitmap> source_;
    com::pointer<scene_render_target_native> scene_;
    size_u pixel_size_{};
    pixel_format format_{};
    float dpi_x_ = 96.0F;
    float dpi_y_ = 96.0F;
};

using reserved_com_method = void (PROGPU_NATIVE_COM_CALL*)();

/* IDWriteTextLayout::Draw is vtable slot 58: IUnknown's three slots,
 * IDWriteTextFormat's 25 slots, and 30 layout slots precede it. Max width and
 * height are slots 42 and 43 and are needed only for D2D's clip option. */
struct text_layout_vtable final {
    com::result (PROGPU_NATIVE_COM_CALL* query_interface)(
        void*, com::guid_ref, void**);
    com::reference_count_value (PROGPU_NATIVE_COM_CALL* add_ref)(void*);
    com::reference_count_value (PROGPU_NATIVE_COM_CALL* release)(void*);
    reserved_com_method methods_before_maximum_size[39U];
    float (PROGPU_NATIVE_COM_CALL* get_max_width)(void*);
    float (PROGPU_NATIVE_COM_CALL* get_max_height)(void*);
    reserved_com_method methods_before_draw[14U];
    com::result (PROGPU_NATIVE_COM_CALL* draw)(
        void*, void*, text_renderer*, float, float);
};

struct text_layout_object final {
    const text_layout_vtable* vtable;
};

static_assert(
    offsetof(text_layout_vtable, draw) == 58U * sizeof(void*));

struct inline_object_vtable final {
    com::result (PROGPU_NATIVE_COM_CALL* query_interface)(
        void*, com::guid_ref, void**);
    com::reference_count_value (PROGPU_NATIVE_COM_CALL* add_ref)(void*);
    com::reference_count_value (PROGPU_NATIVE_COM_CALL* release)(void*);
    com::result (PROGPU_NATIVE_COM_CALL* draw)(
        void*, void*, text_renderer*, float, float, std::int32_t,
        std::int32_t, com::unknown*);
};

struct inline_object_value final {
    const inline_object_vtable* vtable;
};

[[nodiscard]] const text_layout_vtable* read_text_layout_vtable(
    text_layout* layout) noexcept
{
    return layout == nullptr
        ? nullptr
        : reinterpret_cast<const text_layout_object*>(layout)->vtable;
}

class text_layout_reference final {
public:
    explicit text_layout_reference(text_layout* value) noexcept
        : value_(value)
    {
    }

    text_layout_reference(const text_layout_reference&) = delete;
    text_layout_reference& operator=(const text_layout_reference&) = delete;

    ~text_layout_reference()
    {
        const auto* vtable = read_text_layout_vtable(value_);
        if (vtable != nullptr && vtable->release != nullptr) {
            vtable->release(value_);
        }
    }

    [[nodiscard]] explicit operator bool() const noexcept
    {
        return value_ != nullptr;
    }

private:
    text_layout* value_ = nullptr;
};

class portable_text_renderer final : public text_renderer {
public:
    portable_text_renderer(
        render_target* target,
        brush* default_brush,
        bool disable_pixel_snapping) noexcept
        : target_(target),
          default_brush_(default_brush),
          disable_pixel_snapping_(disable_pixel_snapping)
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
            com::guid_equal(interface_id, pixel_snapping_interface_id) ||
            com::guid_equal(interface_id, text_renderer_interface_id)) {
            *value = static_cast<text_renderer*>(this);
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

    com::result PROGPU_NATIVE_COM_CALL IsPixelSnappingDisabled(
        void*, std::int32_t* is_disabled) noexcept override
    {
        if (is_disabled == nullptr) {
            return com::pointer_error;
        }
        *is_disabled = disable_pixel_snapping_ ? 1 : 0;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetCurrentTransform(
        void*, matrix_3x2_f* transform) noexcept override
    {
        if (transform == nullptr) {
            return com::pointer_error;
        }
        target_->GetTransform(transform);
        return core::valid_transform(transform)
            ? com::ok
            : com::invalid_argument;
    }

    com::result PROGPU_NATIVE_COM_CALL GetPixelsPerDip(
        void*, float* pixels_per_dip) noexcept override
    {
        if (pixels_per_dip == nullptr) {
            return com::pointer_error;
        }
        float dpi_x = 0.0F;
        float dpi_y = 0.0F;
        target_->GetDpi(&dpi_x, &dpi_y);
        if (!valid_dpi(dpi_x, dpi_y)) {
            return com::invalid_argument;
        }
        *pixels_per_dip = dpi_x / 96.0F;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL DrawGlyphRun(
        void*,
        float baseline_origin_x,
        float baseline_origin_y,
        measuring_mode measuring,
        const glyph_run* glyphs,
        const void*,
        com::unknown* client_drawing_effect) noexcept override
    {
        com::pointer<brush> selected;
        const com::result result = select_brush(
            client_drawing_effect, selected);
        if (com::failed(result)) {
            return result;
        }
        target_->DrawGlyphRun(
            {baseline_origin_x, baseline_origin_y},
            glyphs,
            selected.get(),
            measuring);
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL DrawUnderline(
        void*,
        float baseline_origin_x,
        float baseline_origin_y,
        const underline* underline_value,
        com::unknown* client_drawing_effect) noexcept override
    {
        return draw_decoration(
            baseline_origin_x,
            baseline_origin_y,
            underline_value == nullptr ? 0.0F : underline_value->width,
            underline_value == nullptr ? 0.0F : underline_value->thickness,
            underline_value == nullptr ? 0.0F : underline_value->offset,
            underline_value == nullptr ? 0U : underline_value->reading_direction,
            underline_value == nullptr ? 0U : underline_value->flow_direction,
            underline_value != nullptr,
            client_drawing_effect);
    }

    com::result PROGPU_NATIVE_COM_CALL DrawStrikethrough(
        void*,
        float baseline_origin_x,
        float baseline_origin_y,
        const strikethrough* strikethrough_value,
        com::unknown* client_drawing_effect) noexcept override
    {
        return draw_decoration(
            baseline_origin_x,
            baseline_origin_y,
            strikethrough_value == nullptr
                ? 0.0F
                : strikethrough_value->width,
            strikethrough_value == nullptr
                ? 0.0F
                : strikethrough_value->thickness,
            strikethrough_value == nullptr
                ? 0.0F
                : strikethrough_value->offset,
            strikethrough_value == nullptr
                ? 0U
                : strikethrough_value->reading_direction,
            strikethrough_value == nullptr
                ? 0U
                : strikethrough_value->flow_direction,
            strikethrough_value != nullptr,
            client_drawing_effect);
    }

    com::result PROGPU_NATIVE_COM_CALL DrawInlineObject(
        void* client_drawing_context,
        float origin_x,
        float origin_y,
        com::unknown* inline_object,
        std::int32_t is_sideways,
        std::int32_t is_right_to_left,
        com::unknown* client_drawing_effect) noexcept override
    {
        if (inline_object == nullptr || !std::isfinite(origin_x) ||
            !std::isfinite(origin_y) ||
            (is_sideways != 0 && is_sideways != 1) ||
            (is_right_to_left != 0 && is_right_to_left != 1)) {
            return com::invalid_argument;
        }
        const auto* value = reinterpret_cast<const inline_object_value*>(
            inline_object);
        if (value->vtable == nullptr || value->vtable->draw == nullptr) {
            return com::invalid_argument;
        }
        return value->vtable->draw(
            inline_object,
            client_drawing_context,
            this,
            origin_x,
            origin_y,
            is_sideways,
            is_right_to_left,
            client_drawing_effect);
    }

private:
    [[nodiscard]] com::result select_brush(
        com::unknown* effect,
        com::pointer<brush>& selected) noexcept
    {
        if (effect == nullptr) {
            selected = default_brush_;
            return selected ? com::ok : com::invalid_argument;
        }
        brush* raw = nullptr;
        const com::result result = effect->QueryInterface(
            brush_interface_id,
            reinterpret_cast<void**>(&raw));
        selected.attach(raw);
        return com::succeeded(result) && selected
            ? com::ok
            : com::no_interface;
    }

    [[nodiscard]] com::result draw_decoration(
        float baseline_origin_x,
        float baseline_origin_y,
        float width,
        float thickness,
        float offset,
        std::uint32_t reading_direction,
        std::uint32_t flow_direction,
        bool has_value,
        com::unknown* effect) noexcept
    {
        if (!has_value || !std::isfinite(baseline_origin_x) ||
            !std::isfinite(baseline_origin_y) || !std::isfinite(width) ||
            !std::isfinite(thickness) || !std::isfinite(offset) ||
            width < 0.0F || thickness < 0.0F) {
            return com::invalid_argument;
        }
        if (width == 0.0F || thickness == 0.0F) {
            return com::ok;
        }
        com::pointer<brush> selected;
        const com::result result = select_brush(effect, selected);
        if (com::failed(result)) {
            return result;
        }
        // DWRITE_READING_DIRECTION: 0=LTR, 1=RTL, 2=TTB, 3=BTT.
        // DWRITE_FLOW_DIRECTION: 0=TTB, 1=BTT, 2=LTR, 3=RTL.
        const bool vertical = reading_direction == 2U || reading_direction == 3U;
        rectangle_f rectangle{};
        if (vertical) {
            const float x0 = flow_direction == 3U
                ? baseline_origin_x - offset - thickness
                : baseline_origin_x + offset;
            const float y0 = reading_direction == 3U
                ? baseline_origin_y - width
                : baseline_origin_y;
            rectangle = {x0, y0, x0 + thickness, y0 + width};
        } else {
            const float y0 = flow_direction == 1U
                ? baseline_origin_y - offset - thickness
                : baseline_origin_y + offset;
            rectangle = {
                baseline_origin_x,
                y0,
                baseline_origin_x + width,
                y0 + thickness};
        }
        if (!valid_rectangle(rectangle)) {
            return com::invalid_argument;
        }
        target_->FillRectangle(&rectangle, selected.get());
        return com::ok;
    }

    friend class com::atomic_reference_count<portable_text_renderer>;
    ~portable_text_renderer() = default;

    com::atomic_reference_count<portable_text_renderer> reference_count_;
    com::pointer<render_target> target_;
    com::pointer<brush> default_brush_;
    bool disable_pixel_snapping_ = false;
};

class portable_scene_render_target final :
    public bitmap_render_target,
    public scene_render_target_native,
    public scene_layer_options_native,
    public scene_bitmap_native,
    public direct2d::prepared_glyph_target {
public:
    portable_scene_render_target(
        factory* owner,
        const scene_render_target_properties& properties,
        bool compatible = false,
        pixel_format format = {0U, alpha_mode::premultiplied})
        : owner_(owner),
          builder_(properties.scene_id, properties.generation),
          scene_id_(properties.scene_id),
          generation_(properties.generation),
          pixel_width_(properties.pixel_width),
          pixel_height_(properties.pixel_height),
          dpi_x_(properties.dpi_x),
          dpi_y_(properties.dpi_y),
          bitmap_dpi_x_(properties.dpi_x),
          bitmap_dpi_y_(properties.dpi_y),
          pixel_format_(format),
          compatible_(compatible)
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
            com::guid_equal(interface_id, render_target_interface_id)) {
            *value = static_cast<render_target*>(this);
        } else if (compatible_ && com::guid_equal(
                interface_id, bitmap_render_target_interface_id)) {
            *value = static_cast<bitmap_render_target*>(this);
        } else if (pixel_format_.format != 0U &&
                com::guid_equal(interface_id, scene_bitmap_native_interface_id)) {
            *value = static_cast<scene_bitmap_native*>(this);
        } else if (com::guid_equal(
                interface_id, scene_render_target_native_interface_id)) {
            *value = static_cast<scene_render_target_native*>(this);
        } else if (com::guid_equal(
                interface_id, scene_layer_options_native_interface_id)) {
            *value = static_cast<scene_layer_options_native*>(this);
        } else if (com::guid_equal(interface_id, direct2d::prepared_glyph_target_id)) {
            *value = static_cast<direct2d::prepared_glyph_target*>(this);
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

    com::result PROGPU_NATIVE_COM_CALL CreateBitmap(
        size_u size,
        const void* source_data,
        std::uint32_t pitch,
        const bitmap_properties* properties,
        bitmap** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (properties == nullptr || size.width == 0U || size.height == 0U ||
            size.width > 16384U || size.height > 16384U) {
            return com::invalid_argument;
        }
        bitmap_properties actual = *properties;
        if (actual.pixel_format_value.format == 0U) {
            actual.pixel_format_value.format =
                dxgi_format_b8g8r8a8_unorm;
        }
        if (actual.pixel_format_value.alpha == alpha_mode::unknown) {
            actual.pixel_format_value.alpha = alpha_mode::premultiplied;
        }
        const bool alpha_only = actual.pixel_format_value.format == dxgi_format_a8_unorm;
        if ((!alpha_only && actual.pixel_format_value.format !=
                dxgi_format_r8g8b8a8_unorm &&
                actual.pixel_format_value.format !=
                    dxgi_format_b8g8r8a8_unorm) ||
            (actual.pixel_format_value.alpha != alpha_mode::premultiplied &&
                actual.pixel_format_value.alpha != (alpha_only ? alpha_mode::straight : alpha_mode::ignore))) {
            return not_implemented;
        }
        if (actual.dpi_x == 0.0F && actual.dpi_y == 0.0F) {
            const std::lock_guard lock(mutex_);
            actual.dpi_x = dpi_x_;
            actual.dpi_y = dpi_y_;
        } else if (!valid_dpi(actual.dpi_x, actual.dpi_y)) {
            return com::invalid_argument;
        }
        const std::uint64_t minimum_row_bytes =
            static_cast<std::uint64_t>(size.width) * bitmap_pixel_bytes(actual.pixel_format_value);
        const std::uint32_t stored_pitch = source_data == nullptr
            ? static_cast<std::uint32_t>(minimum_row_bytes)
            : pitch;
        const std::uint64_t required_bytes =
            static_cast<std::uint64_t>(stored_pitch) * (size.height - 1U) +
            minimum_row_bytes;
        if ((source_data != nullptr && pitch < minimum_row_bytes) ||
            required_bytes > PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES ||
            required_bytes > std::numeric_limits<std::size_t>::max()) {
            return com::invalid_argument;
        }
        try {
            std::vector<std::byte> pixels(
                static_cast<std::size_t>(required_bytes));
            if (source_data != nullptr) {
                std::memcpy(pixels.data(), source_data, pixels.size());
            }
            auto* created = new (std::nothrow) portable_bitmap(
                owner_.get(), size, actual, stored_pitch, std::move(pixels));
            if (created == nullptr) {
                return com::out_of_memory;
            }
            *value = created;
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        } catch (...) {
            return failure;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CreateBitmapFromWicBitmap(
        com::unknown* source,
        const bitmap_properties* properties,
        bitmap** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (source == nullptr) {
            return com::invalid_argument;
        }

        wic_bitmap_source* raw_wic_source = nullptr;
        const com::result query_result = source->QueryInterface(
            wic_bitmap_source_interface_id,
            reinterpret_cast<void**>(&raw_wic_source));
        com::pointer<wic_bitmap_source> wic_source;
        wic_source.attach(raw_wic_source);
        if (com::failed(query_result) || !wic_source) {
            // A foreign source cannot publish a successful bitmap creation
            // without supplying the queried interface. Keep genuine failures
            // and release any reference returned alongside them unchanged.
            return com::failed(query_result) ? query_result : failure;
        }

        size_u size{};
        const com::result size_result =
            wic_source->GetSize(&size.width, &size.height);
        if (com::failed(size_result)) {
            return size_result;
        }
        if (size.width == 0U || size.height == 0U ||
            size.width > 16384U || size.height > 16384U) {
            return com::invalid_argument;
        }

        com::guid wic_format{};
        const com::result format_result =
            wic_source->GetPixelFormat(&wic_format);
        if (com::failed(format_result)) {
            return format_result;
        }
        std::uint32_t dxgi_format = 0U;
        bool requires_premultiplication = false;
        if (!try_map_wic_pixel_format(
                wic_format,
                dxgi_format,
                requires_premultiplication)) {
            return not_implemented;
        }

        bitmap_properties actual = properties == nullptr
            ? bitmap_properties{
                {dxgi_format, alpha_mode::premultiplied}, 96.0F, 96.0F}
            : *properties;
        if (actual.pixel_format_value.format == 0U) {
            actual.pixel_format_value.format = dxgi_format;
        }
        if (actual.pixel_format_value.alpha == alpha_mode::unknown) {
            actual.pixel_format_value.alpha = alpha_mode::premultiplied;
        }
        if (actual.pixel_format_value.format != dxgi_format ||
            (actual.pixel_format_value.alpha != alpha_mode::premultiplied &&
                actual.pixel_format_value.alpha != (dxgi_format == dxgi_format_a8_unorm
                    ? alpha_mode::straight : alpha_mode::ignore))) {
            return not_implemented;
        }
        if (actual.dpi_x == 0.0F && actual.dpi_y == 0.0F) {
            actual.dpi_x = 96.0F;
            actual.dpi_y = 96.0F;
        } else if (!valid_dpi(actual.dpi_x, actual.dpi_y)) {
            return com::invalid_argument;
        }

        const std::uint64_t row_bytes_64 =
            static_cast<std::uint64_t>(size.width) * bitmap_pixel_bytes(actual.pixel_format_value);
        const std::uint64_t required_bytes =
            row_bytes_64 * static_cast<std::uint64_t>(size.height);
        if (row_bytes_64 > std::numeric_limits<std::uint32_t>::max() ||
            required_bytes > PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES ||
            required_bytes > std::numeric_limits<std::uint32_t>::max() ||
            required_bytes > std::numeric_limits<std::size_t>::max()) {
            return com::invalid_argument;
        }
        const auto row_bytes = static_cast<std::uint32_t>(row_bytes_64);
        try {
            std::vector<std::byte> pixels(
                static_cast<std::size_t>(required_bytes));
            const com::result copy_result = wic_source->CopyPixels(
                nullptr,
                row_bytes,
                static_cast<std::uint32_t>(required_bytes),
                reinterpret_cast<std::uint8_t*>(pixels.data()));
            if (com::failed(copy_result)) {
                return copy_result;
            }
            if (requires_premultiplication &&
                actual.pixel_format_value.alpha == alpha_mode::premultiplied) {
                premultiply_rgba8(pixels);
            }
            auto* created = new (std::nothrow) portable_bitmap(
                owner_.get(), size, actual, row_bytes, std::move(pixels));
            if (created == nullptr) {
                return com::out_of_memory;
            }
            *value = created;
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        } catch (...) {
            return failure;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CreateSharedBitmap(
        com::guid_ref interface_id,
        void* data,
        const bitmap_properties* properties,
        bitmap** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (data == nullptr) {
            return com::invalid_argument;
        }
        if (com::guid_equal(interface_id, wic_bitmap_lock_interface_id)) {
            auto* source_lock = static_cast<wic_bitmap_lock*>(data);
            size_u source_size{};
            com::result result = source_lock->GetSize(
                &source_size.width, &source_size.height);
            if (com::failed(result)) {
                return result;
            }
            std::uint32_t source_stride = 0U;
            result = source_lock->GetStride(&source_stride);
            if (com::failed(result)) {
                return result;
            }
            std::uint32_t source_buffer_size = 0U;
            std::uint8_t* source_data = nullptr;
            result = source_lock->GetDataPointer(
                &source_buffer_size, &source_data);
            if (com::failed(result)) {
                return result;
            }
            com::guid source_wic_format{};
            result = source_lock->GetPixelFormat(&source_wic_format);
            if (com::failed(result)) {
                return result;
            }
            std::uint32_t source_dxgi_format = 0U;
            bool requires_premultiplication = false;
            if (!try_map_wic_pixel_format(
                    source_wic_format,
                    source_dxgi_format,
                    requires_premultiplication)) {
                return not_implemented;
            }
            if (source_size.width == 0U || source_size.height == 0U ||
                source_size.width > 16384U || source_size.height > 16384U ||
                source_data == nullptr) {
                return com::invalid_argument;
            }
            const std::uint64_t minimum_row_bytes =
                static_cast<std::uint64_t>(source_size.width) *
                    bitmap_pixel_bytes({source_dxgi_format, alpha_mode::premultiplied});
            const std::uint64_t required_bytes =
                static_cast<std::uint64_t>(source_stride) *
                    (source_size.height - 1U) +
                minimum_row_bytes;
            if (source_stride < minimum_row_bytes ||
                required_bytes > source_buffer_size ||
                required_bytes > PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES ||
                required_bytes > std::numeric_limits<std::size_t>::max()) {
                return com::invalid_argument;
            }
            bitmap_properties actual = properties == nullptr
                ? bitmap_properties{
                    {source_dxgi_format, alpha_mode::premultiplied},
                    0.0F,
                    0.0F}
                : *properties;
            if (actual.pixel_format_value.format == 0U) {
                actual.pixel_format_value.format = source_dxgi_format;
            }
            if (actual.pixel_format_value.alpha == alpha_mode::unknown) {
                actual.pixel_format_value.alpha = alpha_mode::premultiplied;
            }
            if (actual.pixel_format_value.format != source_dxgi_format ||
                (actual.pixel_format_value.alpha !=
                        alpha_mode::premultiplied &&
                    actual.pixel_format_value.alpha != (source_dxgi_format == dxgi_format_a8_unorm
                        ? alpha_mode::straight : alpha_mode::ignore)) ||
                (requires_premultiplication &&
                    actual.pixel_format_value.alpha ==
                        alpha_mode::premultiplied)) {
                return not_implemented;
            }
            if (actual.dpi_x == 0.0F && actual.dpi_y == 0.0F) {
                const std::lock_guard lock(mutex_);
                actual.dpi_x = dpi_x_;
                actual.dpi_y = dpi_y_;
            } else if (!valid_dpi(actual.dpi_x, actual.dpi_y)) {
                return com::invalid_argument;
            }
            auto* created = new (std::nothrow) portable_wic_lock_bitmap(
                owner_.get(),
                source_lock,
                source_size,
                actual,
                source_stride,
                reinterpret_cast<std::byte*>(source_data),
                static_cast<std::size_t>(required_bytes));
            if (created == nullptr) {
                return com::out_of_memory;
            }
            *value = created;
            return com::ok;
        }
        if (!com::guid_equal(interface_id, bitmap_interface_id)) {
            return com::no_interface;
        }

        auto* source = static_cast<bitmap*>(data);
        factory* raw_source_factory = nullptr;
        source->GetFactory(&raw_source_factory);
        com::pointer<factory> source_factory;
        source_factory.attach(raw_source_factory);
        if (source_factory.get() != owner_.get()) {
            return wrong_factory;
        }
        scene_bitmap_native* raw_source_native = nullptr;
        const com::result query_result = source->QueryInterface(
            scene_bitmap_native_interface_id,
            reinterpret_cast<void**>(&raw_source_native));
        com::pointer<scene_bitmap_native> source_native;
        source_native.attach(raw_source_native);
        if (com::failed(query_result)) {
            // Only an absent interface permits the scene-target alternative.
            // A failed query may still hand back an owned malformed pointer;
            // keep it under RAII, but never use it as a successful capability.
            if (query_result != com::no_interface || source_native) {
                return query_result;
            }
        } else if (!source_native) {
            // Success without an interface is not E_NOINTERFACE and must not
            // be repaired by selecting a different source representation.
            return not_implemented;
        }
        scene_render_target_native* raw_source_scene = nullptr;
        const com::result scene_query_result = source_native
            ? com::no_interface
            : source->QueryInterface(
                scene_render_target_native_interface_id,
                reinterpret_cast<void**>(&raw_source_scene));
        com::pointer<scene_render_target_native> source_scene;
        source_scene.attach(raw_source_scene);
        if (!source_native &&
            (com::failed(scene_query_result) || !source_scene)) {
            return com::failed(scene_query_result)
                ? scene_query_result
                : not_implemented;
        }

        const size_u source_size = source->GetPixelSize();
        const pixel_format source_format = source->GetPixelFormat();
        const bool color_format =
            source_format.format == dxgi_format_r8g8b8a8_unorm ||
            source_format.format == dxgi_format_b8g8r8a8_unorm;
        if (source_size.width == 0U || source_size.height == 0U ||
            (!color_format && source_format.format != dxgi_format_a8_unorm) ||
            (color_format
                    ? source_format.alpha != alpha_mode::premultiplied &&
                        source_format.alpha != alpha_mode::ignore
                    : source_format.alpha != alpha_mode::premultiplied &&
                        source_format.alpha != alpha_mode::straight)) {
            return not_implemented;
        }
        bitmap_properties actual{};
        if (properties == nullptr) {
            actual.pixel_format_value = source_format;
            source->GetDpi(&actual.dpi_x, &actual.dpi_y);
        } else {
            actual = *properties;
            if (actual.pixel_format_value.format == 0U) {
                actual.pixel_format_value.format = source_format.format;
            }
            if (actual.pixel_format_value.alpha == alpha_mode::unknown) {
                actual.pixel_format_value.alpha = source_format.alpha;
            }
            if (actual.dpi_x == 0.0F && actual.dpi_y == 0.0F) {
                const std::lock_guard lock(mutex_);
                actual.dpi_x = dpi_x_;
                actual.dpi_y = dpi_y_;
            }
        }
        if (actual.pixel_format_value.format != source_format.format ||
            (color_format
                    ? actual.pixel_format_value.alpha !=
                            alpha_mode::premultiplied &&
                        actual.pixel_format_value.alpha != alpha_mode::ignore
                    : actual.pixel_format_value.alpha != alpha_mode::premultiplied &&
                        actual.pixel_format_value.alpha != alpha_mode::straight)) {
            return not_implemented;
        }
        if (!valid_dpi(actual.dpi_x, actual.dpi_y)) {
            return com::invalid_argument;
        }

        if (source_native) {
            auto* created = new (std::nothrow) portable_shared_bitmap(
                owner_.get(),
                source,
                std::move(source_native),
                source_size,
                actual,
                source_format);
            if (created == nullptr) {
                return com::out_of_memory;
            }
            *value = created;
        } else {
            auto* created = new (std::nothrow)
                portable_shared_render_target_bitmap(
                    owner_.get(),
                    source,
                    std::move(source_scene),
                    source_size,
                    actual.pixel_format_value,
                    actual.dpi_x,
                    actual.dpi_y);
            if (created == nullptr) {
                return com::out_of_memory;
            }
            *value = created;
        }
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateBitmapBrush(
        bitmap* source,
        const bitmap_brush_properties* bitmap_properties_value,
        const brush_properties* properties,
        bitmap_brush** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        const bitmap_brush_properties actual_bitmap_properties =
            bitmap_properties_value == nullptr
            ? bitmap_brush_properties{
                extend_mode::clamp,
                extend_mode::clamp,
                bitmap_interpolation_mode::linear}
            : *bitmap_properties_value;
        const brush_properties actual_properties = properties == nullptr
            ? brush_properties{1.0F, identity_transform}
            : *properties;
        if (!valid_extend_mode(actual_bitmap_properties.extend_mode_x) ||
            !valid_extend_mode(actual_bitmap_properties.extend_mode_y) ||
            !valid_bitmap_interpolation_mode(
                actual_bitmap_properties.interpolation_mode) ||
            !valid_brush_properties(actual_properties)) {
            return com::invalid_argument;
        }
        if (source != nullptr) {
            factory* raw_factory = nullptr;
            source->GetFactory(&raw_factory);
            com::pointer<factory> bitmap_factory;
            bitmap_factory.attach(raw_factory);
            if (bitmap_factory.get() != owner_.get()) {
                return wrong_factory;
            }
        }
        auto* created = new (std::nothrow) portable_bitmap_brush(
            owner_.get(),
            source,
            actual_bitmap_properties,
            actual_properties);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateSolidColorBrush(
        const color_f* color,
        const brush_properties* properties,
        solid_color_brush** value) noexcept override
    {
        com::pointer<factory_native> resource_factory;
        const com::result query = owner_.as(
            factory_native_interface_id, resource_factory);
        return com::failed(query)
            ? query
            : resource_factory->CreateSolidColorBrush(color, properties, value);
    }

    com::result PROGPU_NATIVE_COM_CALL CreateGradientStopCollection(
        const gradient_stop* gradient_stops,
        std::uint32_t gradient_stop_count,
        gamma color_interpolation_gamma,
        extend_mode extend_mode_value,
        gradient_stop_collection** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (gradient_stops == nullptr || gradient_stop_count == 0U ||
            gradient_stop_count > PROGPU_NATIVE_SCENE_MAX_GRADIENT_STOPS ||
            (color_interpolation_gamma != gamma::gamma_2_2 &&
                color_interpolation_gamma != gamma::gamma_1_0) ||
            (extend_mode_value != extend_mode::clamp &&
                extend_mode_value != extend_mode::wrap &&
                extend_mode_value != extend_mode::mirror)) {
            return com::invalid_argument;
        }
        for (std::uint32_t index = 0U;
             index < gradient_stop_count;
             ++index) {
            const gradient_stop& stop = gradient_stops[index];
            if (!std::isfinite(stop.position) || !valid_color(stop.color)) {
                return com::invalid_argument;
            }
        }
        try {
            std::vector<gradient_stop> stops(
                gradient_stops, gradient_stops + gradient_stop_count);
            auto* created = new (std::nothrow)
                portable_gradient_stop_collection(
                    owner_.get(), std::move(stops),
                    color_interpolation_gamma, extend_mode_value);
            if (created == nullptr) {
                return com::out_of_memory;
            }
            *value = created;
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        } catch (...) {
            return failure;
        }
    }

    com::result PROGPU_NATIVE_COM_CALL CreateLinearGradientBrush(
        const linear_gradient_brush_properties* gradient_properties,
        const brush_properties* properties,
        gradient_stop_collection* stops,
        linear_gradient_brush** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        const brush_properties actual_properties = properties == nullptr
            ? brush_properties{1.0F, identity_transform}
            : *properties;
        if (gradient_properties == nullptr || stops == nullptr ||
            !valid_point(gradient_properties->start_point) ||
            !valid_point(gradient_properties->end_point) ||
            !valid_brush_properties(actual_properties)) {
            return com::invalid_argument;
        }
        factory* raw_factory = nullptr;
        stops->GetFactory(&raw_factory);
        com::pointer<factory> stop_factory;
        stop_factory.attach(raw_factory);
        if (stop_factory.get() != owner_.get()) {
            return wrong_factory;
        }
        auto* created = new (std::nothrow) portable_linear_gradient_brush(
            owner_.get(), *gradient_properties, actual_properties, stops);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateRadialGradientBrush(
        const radial_gradient_brush_properties* gradient_properties,
        const brush_properties* properties,
        gradient_stop_collection* stops,
        radial_gradient_brush** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        const brush_properties actual_properties = properties == nullptr
            ? brush_properties{1.0F, identity_transform}
            : *properties;
        if (gradient_properties == nullptr || stops == nullptr ||
            !valid_point(gradient_properties->center) ||
            !valid_point(gradient_properties->gradient_origin_offset) ||
            !std::isfinite(gradient_properties->radius_x) ||
            !std::isfinite(gradient_properties->radius_y) ||
            gradient_properties->radius_x < 0.0F ||
            gradient_properties->radius_y < 0.0F ||
            (gradient_properties->radius_x == 0.0F &&
                gradient_properties->radius_y == 0.0F) ||
            !valid_brush_properties(actual_properties)) {
            return com::invalid_argument;
        }
        factory* raw_factory = nullptr;
        stops->GetFactory(&raw_factory);
        com::pointer<factory> stop_factory;
        stop_factory.attach(raw_factory);
        if (stop_factory.get() != owner_.get()) {
            return wrong_factory;
        }
        auto* created = new (std::nothrow) portable_radial_gradient_brush(
            owner_.get(), *gradient_properties, actual_properties, stops);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateCompatibleRenderTarget(
        const size_f* desired_size,
        const size_u* desired_pixel_size,
        const pixel_format* desired_format,
        compatible_render_target_options options,
        bitmap_render_target** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        if (options != compatible_render_target_options::none &&
            options != compatible_render_target_options::gdi_compatible) {
            return com::invalid_argument;
        }
        if (options == compatible_render_target_options::gdi_compatible) {
            return not_implemented;
        }
        if (desired_size != nullptr &&
            (!std::isfinite(desired_size->width) ||
                !std::isfinite(desired_size->height) ||
                desired_size->width <= 0.0F ||
                desired_size->height <= 0.0F)) {
            return com::invalid_argument;
        }
        if (desired_pixel_size != nullptr &&
            (desired_pixel_size->width == 0U ||
                desired_pixel_size->height == 0U ||
                desired_pixel_size->width > 16384U ||
                desired_pixel_size->height > 16384U)) {
            return com::invalid_argument;
        }
        pixel_format format = desired_format == nullptr
            ? pixel_format{
                pixel_format_.format == 0U ? dxgi_format_b8g8r8a8_unorm : pixel_format_.format,
                alpha_mode::premultiplied}
            : *desired_format;
        if (format.format == 0U) {
            format.format = pixel_format_.format == 0U ? dxgi_format_b8g8r8a8_unorm : pixel_format_.format;
        }
        if (format.alpha == alpha_mode::unknown) {
            format.alpha = alpha_mode::premultiplied;
        }
        if (!supported_target_format(format)) {
            return not_implemented;
        }
        float dpi_x = 96.0F;
        float dpi_y = 96.0F;
        size_u pixel_size{};
        {
            const std::lock_guard lock(mutex_);
            dpi_x = dpi_x_;
            dpi_y = dpi_y_;
            pixel_size = {pixel_width_, pixel_height_};
        }
        if (desired_pixel_size != nullptr) {
            pixel_size = *desired_pixel_size;
        } else if (desired_size != nullptr) {
            const double requested_width = static_cast<double>(desired_size->width) * dpi_x / 96.0;
            const double requested_height = static_cast<double>(desired_size->height) * dpi_y / 96.0;
            const double width = std::ceil(requested_width);
            const double height = std::ceil(requested_height);
            if (width < 1.0 || height < 1.0 || width > 16384.0 ||
                height > 16384.0) {
                return com::invalid_argument;
            }
            pixel_size = {
                static_cast<std::uint32_t>(width),
                static_cast<std::uint32_t>(height)};
            // Preserve an integral axis's exact parent DPI. Only a rounded-up
            // axis needs denser storage so the requested DIP corner still maps
            // to the actual physical corner, independently on X and Y.
            if (width != requested_width) dpi_x = static_cast<float>(width * 96.0 / desired_size->width);
            if (height != requested_height) dpi_y = static_cast<float>(height * 96.0 / desired_size->height);
            if (!valid_dpi(dpi_x, dpi_y)) return com::invalid_argument;
        }
        if (desired_size != nullptr && desired_pixel_size != nullptr) {
            dpi_x = static_cast<float>(
                static_cast<double>(pixel_size.width) * 96.0 /
                desired_size->width);
            dpi_y = static_cast<float>(
                static_cast<double>(pixel_size.height) * 96.0 /
                desired_size->height);
            if (!valid_dpi(dpi_x, dpi_y)) {
                return com::invalid_argument;
            }
        }
        const std::uint64_t child_scene_id =
            next_compatible_scene_id.fetch_add(
                1U, std::memory_order_relaxed);
        if (child_scene_id == 0U ||
            child_scene_id == (std::numeric_limits<std::uint64_t>::max)()) {
            return failure;
        }
        const scene_render_target_properties properties{
            pixel_size.width,
            pixel_size.height,
            dpi_x,
            dpi_y,
            child_scene_id,
            1U};
        auto* created = new (std::nothrow) portable_scene_render_target(
            owner_.get(), properties, true, format);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateLayer(
        const size_f* requested_size,
        layer** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        const size_f size = requested_size == nullptr
            ? size_f{}
            : *requested_size;
        if (!std::isfinite(size.width) || !std::isfinite(size.height) ||
            size.width < 0.0F || size.height < 0.0F) {
            return com::invalid_argument;
        }
        auto* created = new (std::nothrow) portable_layer(
            owner_.get(), size);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CreateMesh(mesh** value)
        noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        auto* created = new (std::nothrow) portable_mesh(owner_.get(), this);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    void PROGPU_NATIVE_COM_CALL DrawLine(
        point_2f point0,
        point_2f point1,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        if (style != nullptr) {
            draw_styled_line(
                point0, point1, brush_value, stroke_width, style);
            return;
        }
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (brush_value == nullptr || !valid_point(point0) || !valid_point(point1) ||
            !std::isfinite(stroke_width) || stroke_width < 0.0F) {
            latch(com::invalid_argument);
            return;
        }
        if (stroke_width == 0.0F) {
            ++draw_count_;
            return;
        }
        progpu_native_geometry_primitive primitive{};
        primitive.kind = PROGPU_NATIVE_GEOMETRY_LINE;
        primitive.flags = primitive_flags();
        primitive.p0 = {point0.x, point0.y};
        primitive.p1 = {point1.x, point1.y};
        primitive.stroke_thickness = stroke_width;
        primitive.color = {1.0F, 1.0F, 1.0F, 1.0F};
        primitive.transform = native_transform();
        const float radius = stroke_width * 0.5F;
        const rectangle_f local_bounds{
            std::min(point0.x, point1.x) - radius,
            std::min(point0.y, point1.y) - radius,
            std::max(point0.x, point1.x) + radius,
            std::max(point0.y, point1.y) + radius};
        const bitmap_brush_draw_result bitmap_result =
            draw_bitmap_brush_geometry(
                brush_value,
                std::span<const progpu_native_geometry_primitive>(
                    &primitive, 1U),
                local_bounds);
        if (bitmap_result != bitmap_brush_draw_result::not_bitmap) {
            return;
        }
        std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!add_brush(brush_value, brush_index)) {
            return;
        }
        const progpu_native_image_rect bounds = transformed_bounds(local_bounds);
        if (!builder_.draw_geometry(
                std::span<const progpu_native_geometry_primitive>(
                    &primitive, 1U),
                std::span<const std::uint32_t>(&brush_index, 1U),
                bounds)) {
            latch(builder_failure());
            return;
        }
        ++draw_count_;
    }

    void PROGPU_NATIVE_COM_CALL DrawRectangle(
        const rectangle_f* rectangle,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        draw_analytic_rectangle(
            rectangle, brush_value, stroke_width, style, false);
    }

    void PROGPU_NATIVE_COM_CALL FillRectangle(
        const rectangle_f* rectangle,
        brush* brush_value) noexcept override
    {
        draw_analytic_rectangle(rectangle, brush_value, 0.0F, nullptr, true);
    }

    void PROGPU_NATIVE_COM_CALL DrawRoundedRectangle(
        const rounded_rectangle* rectangle,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        draw_rounded_rectangle(
            rectangle, brush_value, stroke_width, style, false);
    }

    void PROGPU_NATIVE_COM_CALL FillRoundedRectangle(
        const rounded_rectangle* rectangle,
        brush* brush_value) noexcept override
    {
        draw_rounded_rectangle(rectangle, brush_value, 0.0F, nullptr, true);
    }

    void PROGPU_NATIVE_COM_CALL DrawEllipse(
        const ellipse* ellipse_value,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        draw_ellipse(ellipse_value, brush_value, stroke_width, style, false);
    }

    void PROGPU_NATIVE_COM_CALL FillEllipse(
        const ellipse* ellipse_value,
        brush* brush_value) noexcept override
    {
        draw_ellipse(ellipse_value, brush_value, 0.0F, nullptr, true);
    }

    void PROGPU_NATIVE_COM_CALL DrawGeometry(
        geometry* geometry_value,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept override
    {
        draw_stroked_geometry(
            geometry_value, brush_value, stroke_width, style);
    }

    void PROGPU_NATIVE_COM_CALL FillGeometry(
        geometry* geometry_value,
        brush* brush_value,
        brush* opacity_brush) noexcept override
    {
        draw_filled_geometry(geometry_value, brush_value, opacity_brush);
    }

    void PROGPU_NATIVE_COM_CALL FillMesh(
        mesh* mesh_value,
        brush* brush_value) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (mesh_value == nullptr || brush_value == nullptr) {
            latch(com::invalid_argument);
            return;
        }
        // Algorithm: reject incompatible raster state before retaining mesh
        // commands; Direct2D meshes require pixel-center (aliased) coverage.
        // Time/space: O(1). The existing O(T) triangle batch remains unchanged.
        if (antialias_mode_ != antialias_mode::aliased) {
            latch(wrong_state);
            return;
        }
        factory* raw_factory = nullptr;
        mesh_value->GetFactory(&raw_factory);
        com::pointer<factory> mesh_factory;
        mesh_factory.attach(raw_factory);
        if (mesh_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return;
        }
        raw_factory = nullptr;
        brush_value->GetFactory(&raw_factory);
        com::pointer<factory> brush_factory;
        brush_factory.attach(raw_factory);
        if (brush_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return;
        }
        scene_mesh_native* raw_native = nullptr;
        const com::result query = mesh_value->QueryInterface(
            scene_mesh_native_interface_id,
            reinterpret_cast<void**>(&raw_native));
        com::pointer<scene_mesh_native> native;
        native.attach(raw_native);
        if (com::failed(query) || !native) {
            latch(com::failed(query) ? query : not_implemented);
            return;
        }
        const triangle* triangles = nullptr;
        std::uint32_t triangle_count = 0U;
        const com::result read_result = native->GetTriangles(
            this, &triangles, &triangle_count);
        if (com::failed(read_result)) {
            latch(read_result);
            return;
        }
        if (triangle_count == 0U) {
            return;
        }
        if (triangles == nullptr) {
            latch(failure);
            return;
        }
        try {
            std::vector<progpu_native_path_segment> segments;
            std::vector<progpu_native_scene_path_fill> paths;
            std::vector<std::uint32_t> brush_indices;
            if (static_cast<std::size_t>(triangle_count) >
                segments.max_size() / 3U) {
                latch(com::out_of_memory);
                return;
            }
            segments.reserve(static_cast<std::size_t>(triangle_count) * 3U);
            paths.reserve(triangle_count);
            brush_indices.reserve(triangle_count);
            rectangle_f local_bounds{
                triangles[0].point1.x,
                triangles[0].point1.y,
                triangles[0].point1.x,
                triangles[0].point1.y};
            const auto include_point = [&](point_2f point) {
                local_bounds.left = std::min(local_bounds.left, point.x);
                local_bounds.top = std::min(local_bounds.top, point.y);
                local_bounds.right = std::max(local_bounds.right, point.x);
                local_bounds.bottom = std::max(local_bounds.bottom, point.y);
            };
            for (std::uint32_t index = 0U; index < triangle_count; ++index) {
                const triangle& value = triangles[index];
                include_point(value.point1);
                include_point(value.point2);
                include_point(value.point3);
                const std::uint32_t segment_offset =
                    static_cast<std::uint32_t>(segments.size());
                segments.push_back({
                    {value.point1.x, value.point1.y},
                    {value.point2.x, value.point2.y},
                    {},
                    {},
                    PROGPU_NATIVE_PATH_SEGMENT_LINE,
                    0U,
                    0U,
                    0U});
                segments.push_back({
                    {value.point2.x, value.point2.y},
                    {value.point3.x, value.point3.y},
                    {},
                    {},
                    PROGPU_NATIVE_PATH_SEGMENT_LINE,
                    0U,
                    0U,
                    0U});
                segments.push_back({
                    {value.point3.x, value.point3.y},
                    {value.point1.x, value.point1.y},
                    {},
                    {},
                    PROGPU_NATIVE_PATH_SEGMENT_LINE,
                    0U,
                    0U,
                    0U});
                paths.push_back({
                    segment_offset,
                    3U,
                    0U,
                    0U,
                    std::min({value.point1.x, value.point2.x, value.point3.x}),
                    std::min({value.point1.y, value.point2.y, value.point3.y}),
                    std::max({value.point1.x, value.point2.x, value.point3.x}),
                    std::max({value.point1.y, value.point2.y, value.point3.y}),
                    {1.0F, 1.0F, 1.0F, 1.0F},
                    native_transform(),
                    PROGPU_NATIVE_FILL_RULE_NON_ZERO,
                    1U});
            }
            if (local_bounds.right == local_bounds.left ||
                local_bounds.bottom == local_bounds.top) {
                return;
            }
            const bitmap_brush_draw_result bitmap_result =
                draw_bitmap_brush_path(
                    brush_value,
                    nullptr,
                    segments,
                    PROGPU_NATIVE_FILL_RULE_NON_ZERO,
                    local_bounds,
                    1U);
            if (bitmap_result != bitmap_brush_draw_result::not_bitmap) {
                return;
            }
            std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            if (!add_brush(brush_value, brush_index)) {
                return;
            }
            brush_indices.assign(paths.size(), brush_index);
            const progpu_native_image_rect bounds =
                transformed_bounds(local_bounds);
            if (com::failed(failure_)) {
                return;
            }
            if (!builder_.draw_paths(
                    paths, segments, brush_indices, bounds)) {
                latch(builder_failure());
                return;
            }
            ++draw_count_;
        } catch (const std::bad_alloc&) {
            latch(com::out_of_memory);
        } catch (...) {
            latch(failure);
        }
    }

    void PROGPU_NATIVE_COM_CALL FillOpacityMask(
        bitmap* mask,
        brush* brush_value,
        opacity_mask_content content,
        const rectangle_f* destination,
        const rectangle_f* source) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (mask == nullptr || brush_value == nullptr ||
            antialias_mode_ != antialias_mode::aliased ||
            (content != opacity_mask_content::graphics &&
                content != opacity_mask_content::text_natural &&
                content != opacity_mask_content::text_gdi_compatible)) {
            latch(mask == nullptr || brush_value == nullptr
                    ? com::invalid_argument
                    : wrong_state);
            return;
        }
        factory* raw_factory = nullptr;
        mask->GetFactory(&raw_factory);
        com::pointer<factory> mask_factory;
        mask_factory.attach(raw_factory);
        if (mask_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return;
        }
        raw_factory = nullptr;
        brush_value->GetFactory(&raw_factory);
        com::pointer<factory> brush_factory;
        brush_factory.attach(raw_factory);
        if (brush_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return;
        }
        scene_render_target_native* raw_scene_target = nullptr;
        const com::result scene_target_query = mask->QueryInterface(
            scene_render_target_native_interface_id,
            reinterpret_cast<void**>(&raw_scene_target));
        com::pointer<scene_render_target_native> scene_target;
        scene_target.attach(raw_scene_target);
        const auto scene_status = classify_resource_query(scene_target_query, scene_target.get());
        if (com::failed(scene_status)) {
            latch(scene_status);
            return;
        }
        if (scene_target.get() ==
            static_cast<scene_render_target_native*>(this)) {
            latch(wrong_state);
            return;
        }
        scene_bitmap_native* raw_native = nullptr;
        const com::result query = mask->QueryInterface(
                scene_bitmap_native_interface_id,
                reinterpret_cast<void**>(&raw_native));
        com::pointer<scene_bitmap_native> native;
        native.attach(raw_native);
        const auto bitmap_status = classify_resource_query(query, native.get());
        if (com::failed(bitmap_status)) {
            latch(bitmap_status);
            return;
        }
        if (native) {
            // Native compatible bitmaps now share the image path, preserving
            // clear color and source ownership as well as ordinary draw support.
            scene_target.reset();
            if (native->GetStorageIdentity() == static_cast<render_target*>(this)) {
                latch(wrong_state);
                return;
            }
        }
        if (!scene_target && !native) {
            // Preserve the terminal absent-mask result, without interpreting
            // any failed nonnull output as a usable bitmap.
            latch(query);
            return;
        }
        bitmap_snapshot snapshot{};
        if (native) {
            const com::result snapshot_result = native->GetSnapshot(&snapshot);
            if (com::failed(snapshot_result)) {
                latch(snapshot_result);
                return;
            }
        }
        const size_f mask_size = mask->GetSize();
        const rectangle_f bitmap_dips{
            0.0F,
            0.0F,
            mask_size.width,
            mask_size.height};
        const rectangle_f source_rectangle = source == nullptr
            ? bitmap_dips
            : *source;
        const rectangle_f destination_rectangle = destination == nullptr
            ? rectangle_f{
                0.0F,
                0.0F,
                source_rectangle.right - source_rectangle.left,
                source_rectangle.bottom - source_rectangle.top}
            : *destination;
        if (!valid_rectangle(source_rectangle) ||
            !valid_rectangle(destination_rectangle) ||
            source_rectangle.left < 0.0F || source_rectangle.top < 0.0F ||
            source_rectangle.right > bitmap_dips.right ||
            source_rectangle.bottom > bitmap_dips.bottom) {
            latch(com::invalid_argument);
            return;
        }
        const progpu_native_image_rect target_bounds =
            transformed_bounds(destination_rectangle);
        if (com::failed(failure_) || target_bounds.width == 0.0F ||
            target_bounds.height == 0.0F) {
            return;
        }
        try {
            std::vector<std::byte> nested_scene;
            progpu_native_scene_layer_picture_mask picture{};
            picture.struct_size = sizeof(picture);
            picture.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE;
            picture.opacity = 1.0F;
            if (scene_target) {
                const std::uint64_t required =
                    scene_target->GetRequiredSceneSize();
                if (required == 0U ||
                    required > (std::numeric_limits<std::uint32_t>::max)() ||
                    required > (std::numeric_limits<std::size_t>::max)()) {
                    latch(wrong_state);
                    return;
                }
                nested_scene.resize(static_cast<std::size_t>(required));
                std::uint64_t written = 0U;
                const com::result build_result = scene_target->BuildScene(
                    nested_scene.data(), required, &written);
                if (com::failed(build_result) || written != required) {
                    latch(com::failed(build_result) ? build_result : failure);
                    return;
                }
                const size_u source_pixels = mask->GetPixelSize();
                if (source_pixels.width == 0U ||
                    source_pixels.height == 0U) {
                    latch(wrong_state);
                    return;
                }
                const float source_width =
                    source_rectangle.right - source_rectangle.left;
                const float source_height =
                    source_rectangle.bottom - source_rectangle.top;
                const float destination_width =
                    destination_rectangle.right - destination_rectangle.left;
                const float destination_height =
                    destination_rectangle.bottom - destination_rectangle.top;
                const float scale_x = destination_width / source_width;
                const float scale_y = destination_height / source_height;
                const matrix_3x2_f source_to_destination{
                    scale_x,
                    0.0F,
                    0.0F,
                    scale_y,
                    destination_rectangle.left -
                        source_rectangle.left * scale_x,
                    destination_rectangle.top -
                        source_rectangle.top * scale_y};
                const matrix_3x2_f source_to_target = compose_transform(
                    source_to_destination, transform_);
                picture.flags =
                    PROGPU_NATIVE_SCENE_PICTURE_MASK_SOURCE_EXTENT;
                picture.reserved0 = source_pixels.width;
                picture.reserved1 = source_pixels.height;
                picture.bounds = {
                    bitmap_dips.left,
                    bitmap_dips.top,
                    bitmap_dips.right - bitmap_dips.left,
                    bitmap_dips.bottom - bitmap_dips.top};
                picture.transform = {
                    source_to_target.m11,
                    source_to_target.m12,
                    source_to_target.m21,
                    source_to_target.m22,
                    source_to_target.m31,
                    source_to_target.m32};
            } else {
                semantic_scene_builder mask_builder(
                    scene_id_ ^ 0xD2D1000000000000ULL ^
                        static_cast<std::uint64_t>(draw_count_ + 1U),
                    generation_);
                std::uint32_t image_resource_index =
                    PROGPU_NATIVE_SCENE_NO_INDEX;
                bitmap_snapshot nested_snapshot{};
                if (!add_bitmap_resource(native.get(), image_resource_index,
                        nested_snapshot, &mask_builder)) return;
                const float pixels_per_dip_x =
                    nested_snapshot.dpi_x / 96.0F;
                const float pixels_per_dip_y =
                    nested_snapshot.dpi_y / 96.0F;
                progpu_native_scene_image_draw image{};
                image.image_width = nested_snapshot.width;
                image.image_height = nested_snapshot.height;
                image.row_bytes = nested_snapshot.row_bytes;
                image.flags = image_alpha_flags(snapshot.format.alpha) |
                    PROGPU_NATIVE_SCENE_IMAGE_EXTENDED_SOURCE_RECT;
                image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
                image.source_rect = {
                    source_rectangle.left * pixels_per_dip_x,
                    source_rectangle.top * pixels_per_dip_y,
                    (source_rectangle.right - source_rectangle.left) *
                        pixels_per_dip_x,
                    (source_rectangle.bottom - source_rectangle.top) *
                        pixels_per_dip_y};
                image.destination_rect = {
                    destination_rectangle.left,
                    destination_rectangle.top,
                    destination_rectangle.right - destination_rectangle.left,
                    destination_rectangle.bottom - destination_rectangle.top};
                image.transform = native_transform();
                image.opacity = 1.0F;
                image.max_anisotropy = 1U;
                if (!encode_bitmap_image(mask_builder,
                        image_resource_index, image, target_bounds, nested_snapshot.format,
                        PROGPU_NATIVE_SCENE_NO_INDEX, nested_snapshot.picture_image) ||
                    !mask_builder.build(nested_scene)) {
                    latch(mask_builder.last_error() ==
                            scene_build_error::out_of_memory
                        ? com::out_of_memory
                        : failure);
                    return;
                }
                picture.bounds = target_bounds;
                picture.transform =
                    semantic_scene_builder::identity_transform();
            }
            if (nested_scene.size() >
                (std::numeric_limits<std::uint32_t>::max)()) {
                latch(failure);
                return;
            }
            picture.stream_size = static_cast<std::uint32_t>(
                nested_scene.size());
            std::uint32_t mask_resource_index =
                PROGPU_NATIVE_SCENE_NO_INDEX;
            if (!builder_.add_picture_mask(
                    picture, nested_scene, mask_resource_index)) {
                latch(builder_failure());
                return;
            }
            scene_bitmap_brush_native* raw_bitmap_brush = nullptr;
            const com::result bitmap_query = brush_value->QueryInterface(
                scene_bitmap_brush_native_interface_id,
                reinterpret_cast<void**>(&raw_bitmap_brush));
            com::pointer<scene_bitmap_brush_native> bitmap_brush;
            bitmap_brush.attach(raw_bitmap_brush);
            const auto brush_status = classify_resource_query(bitmap_query, bitmap_brush.get());
            if (brush_status == com::ok) {
                if (!draw_bitmap_brush_image(
                        bitmap_brush.get(),
                        mask_resource_index,
                        destination_rectangle) &&
                    !com::failed(failure_)) {
                    latch(failure);
                }
                return;
            }
            if (com::failed(brush_status)) {
                latch(brush_status);
                return;
            }
            std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            if (!add_brush(brush_value, brush_index)) {
                return;
            }
            auto state = semantic_scene_builder::identity_state();
            state.flags = PROGPU_NATIVE_SCENE_STATE_MASK;
            state.mask_resource_index = mask_resource_index;
            std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            if (!builder_.add_state(state, state_index)) {
                latch(builder_failure());
                return;
            }
            progpu_native_analytic_primitive primitive{};
            primitive.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
            primitive.flags = PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED;
            primitive.x = destination_rectangle.left;
            primitive.y = destination_rectangle.top;
            primitive.width = destination_rectangle.right -
                destination_rectangle.left;
            primitive.height = destination_rectangle.bottom -
                destination_rectangle.top;
            primitive.color = {1.0F, 1.0F, 1.0F, 1.0F};
            primitive.transform = native_transform();
            if (!builder_.draw_analytic(
                    std::span<const progpu_native_analytic_primitive>(
                        &primitive, 1U),
                    std::span<const std::uint32_t>(&brush_index, 1U),
                    target_bounds,
                    state_index)) {
                latch(builder_failure());
                return;
            }
            ++draw_count_;
        } catch (const std::bad_alloc&) {
            latch(com::out_of_memory);
        } catch (...) {
            latch(failure);
        }
    }

    void PROGPU_NATIVE_COM_CALL DrawBitmap(
        bitmap* bitmap_value,
        const rectangle_f* destination,
        float opacity,
        bitmap_interpolation_mode interpolation,
        const rectangle_f* source) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (bitmap_value == nullptr || !valid_opacity(opacity) ||
            (interpolation != bitmap_interpolation_mode::nearest_neighbor &&
                interpolation != bitmap_interpolation_mode::linear)) {
            latch(com::invalid_argument);
            return;
        }
        factory* raw_factory = nullptr;
        bitmap_value->GetFactory(&raw_factory);
        com::pointer<factory> bitmap_factory;
        bitmap_factory.attach(raw_factory);
        if (bitmap_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return;
        }
        scene_bitmap_native* raw_native = nullptr;
        const com::result query = bitmap_value->QueryInterface(
            scene_bitmap_native_interface_id,
            reinterpret_cast<void**>(&raw_native));
        com::pointer<scene_bitmap_native> native;
        native.attach(raw_native);
        const auto query_status = classify_resource_query(query, native.get());
        if (query_status != com::ok) {
            latch(query_status == com::false_result ? not_implemented : query_status);
            return;
        }
        std::uint32_t resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        bitmap_snapshot snapshot{};
        if (!add_bitmap_resource(native.get(), resource_index, snapshot)) {
            return;
        }
        const rectangle_f bitmap_dips{
            0.0F,
            0.0F,
            static_cast<float>(snapshot.width) * 96.0F / snapshot.dpi_x,
            static_cast<float>(snapshot.height) * 96.0F / snapshot.dpi_y};
        const rectangle_f source_rectangle = source == nullptr
            ? bitmap_dips
            : *source;
        const rectangle_f destination_rectangle = destination == nullptr
            ? rectangle_f{0.0F, 0.0F,
                source_rectangle.right - source_rectangle.left,
                source_rectangle.bottom - source_rectangle.top}
            : *destination;
        // A missing destination retains the selected source's DIP extent at
        // the target origin, not the complete bitmap size. Validate original
        // resource/source/nonfinite errors before the finite inverted no-op.
        if (!std::isfinite(destination_rectangle.left) ||
            !std::isfinite(destination_rectangle.top) ||
            !std::isfinite(destination_rectangle.right) ||
            !std::isfinite(destination_rectangle.bottom) ||
            !valid_rectangle(source_rectangle) ||
            source_rectangle.left < 0.0F || source_rectangle.top < 0.0F ||
            source_rectangle.right > bitmap_dips.right ||
            source_rectangle.bottom > bitmap_dips.bottom) {
            latch(com::invalid_argument);
            return;
        }
        // Direct2D explicitly leaves the target usable for a destination whose
        // finite edges are not well-ordered. This is not a mirrored image draw.
        if (destination_rectangle.left > destination_rectangle.right ||
            destination_rectangle.top > destination_rectangle.bottom) return;
        progpu_native_scene_image_draw image{};
        image.image_width = snapshot.width;
        image.image_height = snapshot.height;
        image.row_bytes = snapshot.row_bytes;
        image.flags = image_alpha_flags(snapshot.format.alpha);
        image.sampling = interpolation ==
                bitmap_interpolation_mode::nearest_neighbor
            ? PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST
            : PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
        image.max_anisotropy = 1U;
        const float pixels_per_dip_x = snapshot.dpi_x / 96.0F;
        const float pixels_per_dip_y = snapshot.dpi_y / 96.0F;
        image.source_rect = {
            source_rectangle.left * pixels_per_dip_x,
            source_rectangle.top * pixels_per_dip_y,
            (source_rectangle.right - source_rectangle.left) *
                pixels_per_dip_x,
            (source_rectangle.bottom - source_rectangle.top) *
                pixels_per_dip_y};
        image.destination_rect = {
            destination_rectangle.left,
            destination_rectangle.top,
            destination_rectangle.right - destination_rectangle.left,
            destination_rectangle.bottom - destination_rectangle.top};
        image.transform = native_transform();
        image.opacity = opacity;
        const progpu_native_image_rect bounds =
            transformed_bounds(destination_rectangle);
        if (com::failed(failure_)) {
            return;
        }
        if (!encode_bitmap_image(builder_, resource_index, image, bounds, snapshot.format,
                PROGPU_NATIVE_SCENE_NO_INDEX, snapshot.picture_image)) {
            latch(builder_failure());
            return;
        }
        ++draw_count_;
    }

    void PROGPU_NATIVE_COM_CALL DrawText(
        const wchar_t* text,
        std::uint32_t text_length,
        text_format* format,
        const rectangle_f* layout_rectangle,
        brush* default_brush,
        draw_text_options options,
        measuring_mode measuring) noexcept override
    {
        {
            const std::lock_guard lock(mutex_);
            if (!can_draw()) {
                return;
            }
            if (text == nullptr || format == nullptr ||
                layout_rectangle == nullptr || default_brush == nullptr ||
                !valid_rectangle(*layout_rectangle) ||
                text_length > maximum_text_length ||
                (measuring != measuring_mode::natural &&
                    measuring != measuring_mode::gdi_classic &&
                    measuring != measuring_mode::gdi_natural)) {
                latch(com::invalid_argument);
                return;
            }
            if (text_length == 0U) {
                return;
            }
        }

        portable_text_layout_factory* raw_layout_factory = nullptr;
        const com::result query_result =
            reinterpret_cast<com::unknown*>(format)->QueryInterface(
                portable_text_layout_factory_interface_id,
                reinterpret_cast<void**>(&raw_layout_factory));
        com::pointer<portable_text_layout_factory> layout_factory;
        layout_factory.attach(raw_layout_factory);
        if (com::failed(query_result) || !layout_factory) {
            latch_external_draw_failure(
                com::failed(query_result) ? query_result : com::no_interface);
            return;
        }
        const float width =
            layout_rectangle->right - layout_rectangle->left;
        const float height =
            layout_rectangle->bottom - layout_rectangle->top;
        text_layout* raw_layout = nullptr;
        const com::result create_result = layout_factory->CreateTextLayout(
            text,
            text_length,
            width,
            height,
            measuring,
            &raw_layout);
        const text_layout_reference layout_owner(raw_layout);
        if (com::failed(create_result) || !layout_owner) {
            latch_external_draw_failure(
                com::failed(create_result) ? create_result : failure);
            return;
        }
        DrawTextLayout(
            {layout_rectangle->left, layout_rectangle->top},
            raw_layout,
            default_brush,
            options);
    }

    void PROGPU_NATIVE_COM_CALL DrawTextLayout(
        point_2f origin,
        text_layout* layout,
        brush* default_brush,
        draw_text_options options) noexcept override
    {
        constexpr std::uint32_t known_options =
            static_cast<std::uint32_t>(draw_text_options::no_snap) |
            static_cast<std::uint32_t>(draw_text_options::clip) |
            static_cast<std::uint32_t>(draw_text_options::enable_color_font) |
            static_cast<std::uint32_t>(
                draw_text_options::disable_color_bitmap_snapping);
        const std::uint32_t option_bits =
            static_cast<std::uint32_t>(options);
        const auto* layout_vtable = read_text_layout_vtable(layout);
        {
            const std::lock_guard lock(mutex_);
            if (!can_draw()) {
                return;
            }
            if (!valid_point(origin) || layout == nullptr ||
                default_brush == nullptr ||
                (option_bits & ~known_options) != 0U ||
                layout_vtable == nullptr || layout_vtable->draw == nullptr) {
                latch(com::invalid_argument);
                return;
            }
            if ((option_bits &
                    static_cast<std::uint32_t>(
                        draw_text_options::enable_color_font)) != 0U) {
                latch(not_implemented);
                return;
            }
        }

        auto* raw_renderer = new (std::nothrow) portable_text_renderer(
            this,
            default_brush,
            (option_bits & static_cast<std::uint32_t>(
                draw_text_options::no_snap)) != 0U);
        if (raw_renderer == nullptr) {
            latch_external_draw_failure(com::out_of_memory);
            return;
        }
        com::pointer<portable_text_renderer> renderer;
        renderer.attach(raw_renderer);

        bool pushed_clip = false;
        if ((option_bits & static_cast<std::uint32_t>(
                draw_text_options::clip)) != 0U) {
            if (layout_vtable->get_max_width == nullptr ||
                layout_vtable->get_max_height == nullptr) {
                latch_external_draw_failure(com::invalid_argument);
                return;
            }
            const float width = layout_vtable->get_max_width(layout);
            const float height = layout_vtable->get_max_height(layout);
            if (!std::isfinite(width) || !std::isfinite(height) ||
                width < 0.0F || height < 0.0F ||
                origin.x > std::numeric_limits<float>::max() - width ||
                origin.y > std::numeric_limits<float>::max() - height) {
                latch_external_draw_failure(com::invalid_argument);
                return;
            }
            const rectangle_f clip{
                origin.x, origin.y, origin.x + width, origin.y + height};
            PushAxisAlignedClip(&clip, antialias_mode::aliased);
            pushed_clip = true;
        }

        const com::result result = layout_vtable->draw(
            layout,
            nullptr,
            static_cast<text_renderer*>(renderer.get()),
            origin.x,
            origin.y);
        if (pushed_clip) {
            PopAxisAlignedClip();
        }
        if (com::failed(result)) {
            latch_external_draw_failure(result);
        }
    }

    com::result PROGPU_NATIVE_COM_CALL DrawOwnedGlyphRun(
        const std::shared_ptr<direct2d::prepared_original_font>& source,
        point_2f baseline, const glyph_run* glyphs, brush* foreground,
        measuring_mode measuring) noexcept override
    {
        const com::pointer<render_target> retained_target(static_cast<render_target*>(this));
        const auto retained_source = source;
        if (!retained_source) return com::invalid_argument;
        glyph_run retained_run{};
        direct2d::glyph_run_capture<glyph_offset> captured;
        com::pointer<rendering_parameters> parameters;
        rendering_parameters* source_parameters = nullptr;
        direct2d::original_glyph_target target;
        std::uint64_t capture_id = 0U;
        bool source_coverage_scope = false;
        {
            const std::lock_guard lock(mutex_);
            if (!can_draw()) return failure_;
            if (glyphs == nullptr || foreground == nullptr || !valid_point(baseline) ||
                glyphs->font_face_value != retained_source->source()->face.get() ||
                !std::isfinite(glyphs->font_em_size) || glyphs->font_em_size <= 0.0F) {
                latch(com::invalid_argument);
                return failure_;
            }
            const auto result = captured.capture(glyphs->glyph_indices, glyphs->glyph_advances,
                glyphs->glyph_offsets, glyphs->glyph_count, [](const glyph_offset& offset) noexcept {
                    return std::isfinite(offset.advance_offset) && std::isfinite(offset.ascender_offset);
                });
            if (com::failed(result)) { latch(result); return failure_; }
            if (glyphs->glyph_count == 0U) return com::ok;
            if (glyph_capture_id_ == std::numeric_limits<std::uint64_t>::max()) {
                latch(com::out_of_memory);
                return failure_;
            }
            retained_run = *glyphs;
            retained_run.glyph_indices = captured.indices();
            retained_run.glyph_advances = captured.advances();
            retained_run.glyph_offsets = captured.offsets();
            target.generation = generation_;
            target.transform = transform_;
            target.baseline = baseline;
            target.pixels = {pixel_width_, pixel_height_};
            target.dpi_x = dpi_x_; target.dpi_y = dpi_y_;
            target.format = pixel_format_;
            target.antialias = text_antialias_mode_;
            target.tag1 = tag1_; target.tag2 = tag2_;
            // The original ID2D1RenderTarget recorder is DIP/SRC_OVER. No
            // command-list unit/blend capability is inferred here.
            target.units = unit_mode::dips;
            target.blend = primitive_blend::source_over;
            // Binary clips retain the original target frame. Plain opacity
            // layers may retain it too, provided every materialized ancestor
            // covers that complete frame. Masks and backdrop initialization
            // keep their existing geometry path and separate qualification.
            source_coverage_scope = true;
            for (std::size_t i = 0U; i < scope_depth_; ++i) {
                if (scope_stack_[i] == scope_axis_aligned_clip) continue;
                const auto bounds = layer_clear_bounds_[i];
                if (scope_stack_[i] != scope_opacity_layer || !layer_source_coverage_[i] ||
                    bounds.x > 0.F || bounds.y > 0.F ||
                    (double(bounds.x) + bounds.width) * dpi_x_ / 96.0 < pixel_width_ ||
                    (double(bounds.y) + bounds.height) * dpi_y_ / 96.0 < pixel_height_) {
                    source_coverage_scope = false; break;
                }
            }
            glyph_capture_active_ = true;
            prepared_glyph_capture_active_ = true;
            capture_id = ++glyph_capture_id_;
            target.identity = com::pointer<com::unknown>(static_cast<render_target*>(this));
            source_parameters = text_rendering_parameters_.get();
        }
        struct capture_release final {
            portable_scene_render_target& target;
            const std::uint64_t id;
            ~capture_release() {
                const std::lock_guard lock(target.mutex_);
                if (target.glyph_capture_id_ == id) {
                    target.glyph_capture_active_ = false;
                    target.prepared_glyph_capture_active_ = false;
                }
            }
        } release_capture{*this, capture_id};
        // The prepared capture guard forbids replacing this retained source
        // parameter object until the lease ends, so its external AddRef/getters
        // run outside the recorder mutex without a lifetime gap.
        parameters = com::pointer<rendering_parameters>(source_parameters);
        const com::pointer<brush> retained_foreground(foreground);
        const auto fail_capture = [&](com::result error) noexcept {
            latch_external_draw_failure(error, true);
            const std::lock_guard lock(mutex_);
            return failure_;
        };
        std::shared_ptr<const direct2d::original_glyph_request> request;
        auto result = direct2d::capture_original_glyph_request(retained_source->source(),
            retained_run, measuring, parameters.get(), target, request);
        if (com::failed(result)) return fail_capture(result);
        {
            const std::lock_guard lock(mutex_);
            if (com::failed(failure_)) return failure_;
        }
        std::shared_ptr<const direct2d::prepared_original_glyph_run> prepared;
        result = retained_source->prepare(std::move(request), prepared);
        if (com::failed(result)) return fail_capture(result);
        if (prepared->segments().empty()) return com::ok;
        if (source_coverage_scope) {
            direct2d::prepared_original_glyph_coverage coverage;
            result = prepared->prepare_coverage(owner_.get(), coverage);
            if (com::failed(result)) return fail_capture(result);
            const bool contained = target.pixels.width > 0U && target.pixels.height > 0U &&
                target.pixels.width <= 16384U && target.pixels.height <= 16384U &&
                std::all_of(coverage.vertices.begin(), coverage.vertices.end(), [&](const auto& vertex) {
                    return vertex.position.x >= 0.F && vertex.position.y >= 0.F &&
                        vertex.position.x <= target.pixels.width && vertex.position.y <= target.pixels.height;
                });
            if (result == com::ok && !coverage.meshes.empty() && contained) {
                // Bitmap brushes retain their original image/geometry path.
                // Probe before consuming the capture lease or publishing data.
                com::pointer<bitmap_brush> bitmap;
                const auto query = retained_foreground->QueryInterface(bitmap_brush_interface_id,
                    reinterpret_cast<void**>(bitmap.put()));
                const auto bitmap_status = classify_resource_query(query, bitmap.get());
                if (com::failed(bitmap_status)) return fail_capture(bitmap_status);
                if (bitmap_status == com::false_result) {
                    try {
                        std::vector<std::uint32_t> brushes(coverage.meshes.size());
                        const std::lock_guard lock(mutex_);
                        if (!glyph_capture_active_ || glyph_capture_id_ != capture_id) {
                            latch(wrong_state); return failure_;
                        }
                        glyph_capture_active_ = false;
                        if (!can_draw()) return failure_;
                        std::uint32_t brush_index{};
                        if (!add_brush(retained_foreground.get(), brush_index)) return failure_;
                        std::fill(brushes.begin(), brushes.end(), brush_index);
                        if (!builder_.draw_source_coverage(coverage.meshes, coverage.vertices, brushes,
                                coverage.bounds, coverage.frame)) {
                            latch(builder_failure()); return failure_;
                        }
                        ++draw_count_;
                        return failure_;
                    } catch (const std::bad_alloc&) { return fail_capture(com::out_of_memory); }
                    catch (...) { return fail_capture(failure); }
                }
            }
        }
        path_geometry* raw_path = nullptr;
        result = detail::create_native_fill_geometry(owner_.get(), prepared->segments(), fill_mode::winding, &raw_path);
        com::pointer<path_geometry> path;
        path.attach(raw_path);
        if (com::failed(result) || !path) {
            result = com::failed(result) ? result : failure;
            return fail_capture(result);
        }
        // The prepared path is in the original baseline-local target DIP frame.
        // Existing geometry publication applies the captured target transform
        // and all current clip/layer scopes once under the same generation lease.
        // Preparation uses owned cached nominal metrics only when source advances
        // are absent. No source font callback, font lookup or hinting occurs.
        const progpu_native_scene_source_coverage_frame source_frame{sizeof(progpu_native_scene_source_coverage_frame),1U,
            target.dpi_x/96.F,target.dpi_y/96.F,target.pixels.width,target.pixels.height,0U,0U};
        draw_filled_geometry(path.get(), retained_foreground.get(), nullptr,
            target.antialias == text_antialias_mode::aliased ? 1U : 8U, capture_id,
            source_coverage_scope && target.antialias == text_antialias_mode::grayscale ? &source_frame : nullptr);
        const std::lock_guard lock(mutex_);
        return failure_;
    }

    void PROGPU_NATIVE_COM_CALL DrawGlyphRun(
        point_2f baseline_origin,
        const glyph_run* glyphs,
        brush* foreground,
        measuring_mode measuring) noexcept override
    {
        // An external font/parameter callback may release the caller's last
        // target reference. Keep this exact recorder alive until the capture
        // lease ends; a returned callback is not target-lifetime ownership.
        const com::pointer<render_target> retained_target(static_cast<render_target*>(this));
        glyph_run retained_run{};
        direct2d::glyph_run_capture<glyph_offset> captured;
        com::pointer<rendering_parameters> parameters;
        std::uint32_t text_sample_grid = 8U;
        std::uint64_t capture_id = 0U;
        {
            const std::lock_guard lock(mutex_);
            if (!can_draw()) {
                return;
            }
            if (!valid_point(baseline_origin) || glyphs == nullptr ||
                foreground == nullptr ||
                (measuring != measuring_mode::natural &&
                    measuring != measuring_mode::gdi_classic &&
                    measuring != measuring_mode::gdi_natural) ||
                glyphs->font_face_value == nullptr ||
                !std::isfinite(glyphs->font_em_size) ||
                glyphs->font_em_size <= 0.0F ||
                (glyphs->glyph_count != 0U &&
                    glyphs->glyph_indices == nullptr)) {
                latch(com::invalid_argument);
                return;
            }
            const auto capture_result = captured.capture(
                glyphs->glyph_indices, glyphs->glyph_advances,
                glyphs->glyph_offsets, glyphs->glyph_count,
                [](const glyph_offset& offset) noexcept {
                    return std::isfinite(offset.advance_offset) &&
                        std::isfinite(offset.ascender_offset);
                });
            if (com::failed(capture_result)) {
                latch(capture_result);
                return;
            }
            if (glyphs->glyph_count == 0U) return;
            if (glyph_capture_id_ == std::numeric_limits<std::uint64_t>::max()) {
                latch(com::out_of_memory);
                return;
            }
            retained_run = *glyphs;
            retained_run.glyph_indices = captured.indices();
            retained_run.glyph_advances = captured.advances();
            retained_run.glyph_offsets = captured.offsets();
            parameters = text_rendering_parameters_;
            text_sample_grid = text_antialias_mode_ == text_antialias_mode::aliased ? 1U : 8U;
            glyph_capture_active_ = true;
            capture_id = ++glyph_capture_id_;
        }
        struct capture_release final {
            portable_scene_render_target& target;
            const std::uint64_t id;
            ~capture_release() {
                const std::lock_guard lock(target.mutex_);
                if (target.glyph_capture_id_ == id) target.glyph_capture_active_ = false;
            }
        } release_capture{*this, capture_id};

        // Retain original source identities before calling any source getter or
        // outline callback. Array/scalar ownership above is independent of those
        // callbacks, including a callback replacing caller-owned run storage.
        const com::pointer<font_face> retained_face(retained_run.font_face_value);
        const com::pointer<brush> retained_foreground(foreground);
        direct2d::text_rendering_values rendering_values{};
        const auto parameters_result = direct2d::capture_text_rendering_values(
            parameters.get(), rendering_values);
        if (com::failed(parameters_result)) {
            latch_external_draw_failure(parameters_result, true);
            return;
        }
        {
            const std::lock_guard lock(mutex_);
            if (com::failed(failure_)) return;
        }

        path_geometry* raw_path = nullptr;
        com::result result = owner_->CreatePathGeometry(&raw_path);
        com::pointer<path_geometry> path;
        path.attach(raw_path);
        if (com::failed(result) || !path) {
            latch_external_draw_failure(
                com::failed(result) ? result : failure, true);
            return;
        }
        geometry_sink* raw_sink = nullptr;
        result = path->Open(&raw_sink);
        com::pointer<geometry_sink> sink;
        sink.attach(raw_sink);
        if (com::failed(result) || !sink) {
            latch_external_draw_failure(
                com::failed(result) ? result : failure, true);
            return;
        }
        result = retained_face->GetGlyphRunOutline(
            retained_run.font_em_size,
            retained_run.glyph_indices,
            retained_run.glyph_advances,
            retained_run.glyph_offsets,
            retained_run.glyph_count,
            retained_run.is_sideways,
            (retained_run.bidi_level & 1U) != 0U ? 1 : 0,
            static_cast<simplified_geometry_sink*>(sink.get()));
        const com::result close_result = sink->Close();
        if (com::succeeded(result)) {
            result = close_result;
        }
        if (com::failed(result)) {
            latch_external_draw_failure(result, true);
            return;
        }

        const matrix_3x2_f baseline_transform{
            1.0F,
            0.0F,
            0.0F,
            1.0F,
            baseline_origin.x,
            baseline_origin.y};
        transformed_geometry* raw_transformed = nullptr;
        result = owner_->CreateTransformedGeometry(
            path.get(), &baseline_transform, &raw_transformed);
        com::pointer<transformed_geometry> transformed;
        transformed.attach(raw_transformed);
        if (com::failed(result) || !transformed) {
            latch_external_draw_failure(
                com::failed(result) ? result : failure, true);
            return;
        }
        draw_filled_geometry(
            transformed.get(), retained_foreground.get(), nullptr, text_sample_grid, capture_id);
    }

    void PROGPU_NATIVE_COM_CALL SetTransform(
        const matrix_3x2_f* transform) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (reject_glyph_capture_mutation()) return;
        if (transform == nullptr || !core::valid_transform(transform)) {
            latch(com::invalid_argument);
            return;
        }
        transform_ = *transform;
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

    void PROGPU_NATIVE_COM_CALL SetAntialiasMode(
        antialias_mode mode) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (mode != antialias_mode::per_primitive &&
            mode != antialias_mode::aliased) {
            latch(com::invalid_argument);
            return;
        }
        antialias_mode_ = mode;
    }

    antialias_mode PROGPU_NATIVE_COM_CALL GetAntialiasMode()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return antialias_mode_;
    }

    void PROGPU_NATIVE_COM_CALL SetTextAntialiasMode(
        text_antialias_mode mode) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (mode > text_antialias_mode::aliased) {
            latch(com::invalid_argument);
            return;
        }
        text_antialias_mode_ = mode;
    }

    text_antialias_mode PROGPU_NATIVE_COM_CALL GetTextAntialiasMode()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return text_antialias_mode_;
    }

    void PROGPU_NATIVE_COM_CALL SetTextRenderingParams(
        rendering_parameters* parameters) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (prepared_glyph_capture_active_) {
            latch(wrong_state);
            return;
        }
        text_rendering_parameters_ =
            com::pointer<rendering_parameters>(parameters);
    }

    void PROGPU_NATIVE_COM_CALL GetTextRenderingParams(
        rendering_parameters** parameters) const noexcept override
    {
        if (parameters == nullptr) {
            return;
        }
        const std::lock_guard lock(mutex_);
        *parameters = text_rendering_parameters_.get();
        if (*parameters != nullptr) {
            (*parameters)->AddRef();
        }
    }

    void PROGPU_NATIVE_COM_CALL SetTags(
        std::uint64_t tag1,
        std::uint64_t tag2) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (reject_glyph_capture_mutation()) return;
        tag1_ = tag1;
        tag2_ = tag2;
    }

    void PROGPU_NATIVE_COM_CALL GetTags(
        std::uint64_t* tag1,
        std::uint64_t* tag2) const noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (tag1 != nullptr) {
            *tag1 = tag1_;
        }
        if (tag2 != nullptr) {
            *tag2 = tag2_;
        }
    }

    void PROGPU_NATIVE_COM_CALL PushLayer(
        const layer_parameters* parameters,
        layer* layer_value) noexcept override
    {
        push_layer(parameters, layer_value, 0U, false);
    }

    void PROGPU_NATIVE_COM_CALL PushLayer1(
        const layer_parameters1* parameters,
        layer* layer_value) noexcept override
    {
        if (parameters == nullptr) {
            push_layer(nullptr, layer_value, 0U, true);
            return;
        }
        const layer_parameters legacy{
            parameters->content_bounds, parameters->geometric_mask,
            parameters->mask_antialias_mode, parameters->mask_transform,
            parameters->opacity, parameters->opacity_brush, layer_options::none};
        push_layer(&legacy, layer_value,
            static_cast<std::uint32_t>(parameters->options), true);
    }

    void push_layer(const layer_parameters* parameters, layer* layer_value,
        std::uint32_t options1, bool uses_options1) noexcept
    {
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (parameters == nullptr ||
            !valid_rectangle(parameters->content_bounds) ||
            !core::valid_transform(&parameters->mask_transform) ||
            !valid_opacity(parameters->opacity)) {
            latch(com::invalid_argument);
            return;
        }
        if (parameters->mask_antialias_mode !=
                antialias_mode::per_primitive &&
            parameters->mask_antialias_mode != antialias_mode::aliased) {
            latch(com::invalid_argument);
            return;
        }
        if (parameters->options != layer_options::none &&
            parameters->options != layer_options::initialize_for_cleartype) {
            latch(com::invalid_argument);
            return;
        }
        if (parameters->options != layer_options::none) {
            latch(not_implemented);
            return;
        }
        if (uses_options1 && (options1 & ~3U) != 0U) {
            latch(com::invalid_argument);
            return;
        }
        const std::uint32_t initialization_flags =
            ((options1 & 1U) != 0U
                ? static_cast<std::uint32_t>(PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND) : 0U) |
            ((options1 & 2U) != 0U
                ? static_cast<std::uint32_t>(PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA) : 0U);
        const bool full_target = infinite_rectangle(
            parameters->content_bounds);
        rectangle_f mask_content_bounds = parameters->content_bounds;
        if (full_target && parameters->opacity_brush != nullptr &&
            !try_resolve_full_target_local_bounds(mask_content_bounds)) {
            latch(not_implemented);
            return;
        }
        if (scope_depth_ == scope_stack_.size()) {
            latch(com::out_of_memory);
            return;
        }
        com::pointer<scene_layer_native> layer_native;
        // Algorithm: a null public layer uses the semantic compositor's own
        // intermediate storage; an explicit layer additionally owns a use lease.
        // Time/space: O(1) per scope, no synthetic COM object or pixel allocation.
        // Scope kind (not resource-pointer presence) records stack membership.
        if (layer_value != nullptr) {
            factory* raw_factory = nullptr;
            layer_value->GetFactory(&raw_factory);
            com::pointer<factory> layer_factory;
            layer_factory.attach(raw_factory);
            if (layer_factory.get() != owner_.get()) {
                latch(wrong_factory);
                return;
            }
            scene_layer_native* raw_native = nullptr;
            const com::result query_result = layer_value->QueryInterface(
                scene_layer_native_interface_id,
                reinterpret_cast<void**>(&raw_native));
            layer_native.attach(raw_native);
            if (com::failed(query_result) || !layer_native) {
                latch(com::failed(query_result) && query_result != com::no_interface
                    ? query_result : not_implemented);
                return;
            }
        }
        progpu_native_image_rect bounds = full_target
            ? progpu_native_image_rect{}
            : transformed_bounds(parameters->content_bounds);
        if (com::failed(failure_)) {
            return;
        }
        if (!valid_native_rectangle(bounds)) {
            latch(com::invalid_argument);
            return;
        }
        // Keep the target-aligned content extent independent from exact mask
        // geometry. Its inverse envelope is only the opacity material domain.
        if (!full_target && parameters->opacity_brush != nullptr &&
            !axis_preserving_transform(transform_) &&
            !try_resolve_rectangular_local_bounds(bounds, mask_content_bounds)) {
            latch(not_implemented);
            return;
        }
        std::uint32_t mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (parameters->geometric_mask != nullptr) {
            progpu_native_image_rect mask_bounds{};
            bool empty_mask = false;
            if (!add_geometric_layer_mask(
                    parameters->geometric_mask,
                    parameters->mask_transform,
                    parameters->mask_antialias_mode,
                    parameters->opacity_brush,
                    mask_content_bounds,
                    mask_resource_index,
                    mask_bounds,
                    empty_mask)) {
                return;
            }
            if (empty_mask) {
                bounds = {};
            } else {
                bounds = full_target
                    ? mask_bounds
                    : intersect_rectangles(bounds, mask_bounds);
            }
        } else if (parameters->opacity_brush != nullptr) {
            bool empty_mask = false;
            if (!add_opacity_brush_layer_mask(
                    parameters->opacity_brush,
                    mask_content_bounds,
                    mask_resource_index,
                    empty_mask)) {
                return;
            }
            if (empty_mask) {
                bounds = {};
            }
        }
        const bool has_bounds = !full_target ||
            parameters->geometric_mask != nullptr;
        const size_f required_size = has_bounds
            ? size_f{bounds.width, bounds.height}
            : size_f{
                static_cast<float>(pixel_width_) * 96.0F / dpi_x_,
                static_cast<float>(pixel_height_) * 96.0F / dpi_y_};
        if (layer_native) {
            const com::result begin_use_result = layer_native->BeginUse(
                this, required_size);
            if (com::failed(begin_use_result)) {
                latch(begin_use_result);
                return;
            }
        }
        const progpu_native_scene_layer native_layer{
            sizeof(progpu_native_scene_layer),
            (has_bounds
                ? static_cast<std::uint32_t>(
                    PROGPU_NATIVE_SCENE_LAYER_BOUNDS)
                : 0U) | initialization_flags | PROGPU_NATIVE_SCENE_LAYER_LINEAR_BYTE_OPACITY,
            bounds,
            parameters->opacity,
            PROGPU_NATIVE_BLEND_SRC_OVER,
            mask_resource_index,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            0U,
            0U,
            0U,
            0U};
        if (!builder_.push_layer(native_layer)) {
            if (layer_native) layer_native->EndUse(this);
            latch(builder_failure());
            return;
        }
        layer_stack_[scope_depth_] = layer_native;
        layer_clear_bounds_[scope_depth_] = has_bounds ? bounds : progpu_native_image_rect{
            0, 0, static_cast<float>(pixel_width_) * 96.0F / dpi_x_,
            static_cast<float>(pixel_height_) * 96.0F / dpi_y_};
        layer_initialization_[scope_depth_] = initialization_flags;
        layer_source_coverage_[scope_depth_] = mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
            initialization_flags == 0U;
        scope_stack_[scope_depth_] = scope_opacity_layer;
        ++scope_depth_;
    }

    void PROGPU_NATIVE_COM_CALL PopLayer() noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (scope_depth_ == 0U ||
            scope_stack_[scope_depth_ - 1U] != scope_opacity_layer) {
            latch(wrong_state);
            return;
        }
        if (!builder_.pop_layer()) {
            latch(builder_failure());
            return;
        }
        --scope_depth_;
        if (layer_stack_[scope_depth_]) layer_stack_[scope_depth_]->EndUse(this);
        layer_stack_[scope_depth_].reset();
        scope_stack_[scope_depth_] = scope_none;
    }

    com::result PROGPU_NATIVE_COM_CALL Flush(
        std::uint64_t* tag1,
        std::uint64_t* tag2) noexcept override
    {
        const std::lock_guard lock(mutex_);
        publish_tags(tag1, tag2);
        return failure_;
    }

    void PROGPU_NATIVE_COM_CALL SaveDrawingState(
        drawing_state_block* state) const noexcept override
    {
        if (state == nullptr) {
            return;
        }
        const std::lock_guard lock(mutex_);
        const drawing_state_description description{
            antialias_mode_,
            text_antialias_mode_,
            tag1_,
            tag2_,
            transform_};
        state->SetDescription(&description);
        state->SetTextRenderingParams(text_rendering_parameters_.get());
    }

    void PROGPU_NATIVE_COM_CALL RestoreDrawingState(
        drawing_state_block* state) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (reject_glyph_capture_mutation()) return;
        if (state == nullptr) {
            latch(com::invalid_argument);
            return;
        }
        drawing_state_description description{};
        state->GetDescription(&description);
        rendering_parameters* raw_text_rendering_parameters = nullptr;
        state->GetTextRenderingParams(&raw_text_rendering_parameters);
        com::pointer<rendering_parameters> text_rendering_parameters;
        text_rendering_parameters.attach(raw_text_rendering_parameters);
        if ((description.antialias != antialias_mode::per_primitive &&
                description.antialias != antialias_mode::aliased) ||
            description.text_antialias > text_antialias_mode::aliased ||
            !core::valid_transform(&description.transform)) {
            latch(com::invalid_argument);
            return;
        }
        antialias_mode_ = description.antialias;
        text_antialias_mode_ = description.text_antialias;
        tag1_ = description.tag1;
        tag2_ = description.tag2;
        transform_ = description.transform;
        text_rendering_parameters_ = std::move(text_rendering_parameters);
    }

    void PROGPU_NATIVE_COM_CALL PushAxisAlignedClip(
        const rectangle_f* rectangle,
        antialias_mode mode) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (rectangle == nullptr || !valid_rectangle(*rectangle)) {
            latch(com::invalid_argument);
            return;
        }
        if (mode != antialias_mode::per_primitive &&
            mode != antialias_mode::aliased) {
            latch(com::invalid_argument);
            return;
        }
        if (clip_depth_ == clip_stack_.size() ||
            scope_depth_ == scope_stack_.size()) {
            latch(com::out_of_memory);
            return;
        }
        progpu_native_image_rect clip = transformed_bounds(*rectangle);
        if (com::failed(failure_)) {
            return;
        }
        if (!valid_native_rectangle(clip)) {
            latch(com::invalid_argument);
            return;
        }
        const auto original_clip = clip;
        if (clip_depth_ != 0U) {
            clip = intersect_rectangles(
                clip_stack_[clip_depth_ - 1U], clip);
            if (!valid_native_rectangle(clip)) {
                latch(com::invalid_argument);
                return;
            }
        }
        const bool had_binary = clip_depth_ != 0U && binary_clip_active_[clip_depth_ - 1U];
        const bool binary = mode == antialias_mode::aliased;
        const auto binary_clip = binary
            ? (had_binary ? intersect_rectangles(binary_clip_stack_[clip_depth_ - 1U], original_clip) : original_clip)
            : (had_binary ? binary_clip_stack_[clip_depth_ - 1U] : progpu_native_image_rect{});
        std::uint8_t scope = scope_axis_aligned_clip;
        if (mode == antialias_mode::aliased) {
            auto state = semantic_scene_builder::identity_state();
            state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT | PROGPU_NATIVE_SCENE_STATE_CLIP_PIXEL_CENTERS;
            // SAVE state is absolute: preserve all binary ancestors, while
            // AA ancestors retain their independent fractional coverage.
            state.clip_rect = binary_clip;
            std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            if (!builder_.add_state(state, state_index) ||
                !builder_.save(state_index)) {
                latch(builder_failure());
                return;
            }
        } else {
            std::uint32_t mask_resource_index =
                PROGPU_NATIVE_SCENE_NO_INDEX;
            // Binary ancestors select complete physical pixels in retained
            // state. Keep this AA clip's original edges independent of them.
            if (!builder_.add_axis_aligned_clip_mask(original_clip, mask_resource_index)) {
                latch(builder_failure());
                return;
            }
            const progpu_native_scene_layer native_layer{
                sizeof(progpu_native_scene_layer),
                PROGPU_NATIVE_SCENE_LAYER_BOUNDS,
                original_clip,
                1.0F,
                PROGPU_NATIVE_BLEND_SRC_OVER,
                mask_resource_index,
                PROGPU_NATIVE_SCENE_NO_INDEX,
                0U,
                0U,
                0U,
                0U};
            if (!builder_.push_layer(native_layer)) {
                latch(builder_failure());
                return;
            }
            scope = scope_antialiased_axis_clip;
        }
        binary_clip_stack_[clip_depth_] = binary_clip;
        binary_clip_active_[clip_depth_] = binary || had_binary;
        clip_stack_[clip_depth_] = clip;
        ++clip_depth_;
        scope_stack_[scope_depth_] = scope;
        ++scope_depth_;
    }

    void PROGPU_NATIVE_COM_CALL PopAxisAlignedClip() noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (clip_depth_ == 0U || scope_depth_ == 0U ||
            (scope_stack_[scope_depth_ - 1U] != scope_axis_aligned_clip &&
                scope_stack_[scope_depth_ - 1U] !=
                    scope_antialiased_axis_clip)) {
            latch(wrong_state);
            return;
        }
        const bool antialiased = scope_stack_[scope_depth_ - 1U] ==
            scope_antialiased_axis_clip;
        if (!(antialiased ? builder_.pop_layer() : builder_.restore())) {
            latch(builder_failure());
            return;
        }
        --clip_depth_;
        clip_stack_[clip_depth_] = {};
        --scope_depth_;
        scope_stack_[scope_depth_] = scope_none;
    }

    void PROGPU_NATIVE_COM_CALL Clear(const color_f* clear_color)
        noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        const color_f value = clear_color == nullptr
            ? color_f{0.0F, 0.0F, 0.0F, 0.0F}
            : *clear_color;
        if (!valid_color(value)) {
            latch(com::invalid_argument);
            return;
        }
        if (scope_depth_ != 0U) {
            if (!std::all_of(scope_stack_.begin(), scope_stack_.begin() + scope_depth_,
                    [](std::uint8_t scope) { return scope == scope_axis_aligned_clip ||
                        scope == scope_antialiased_axis_clip || scope == scope_opacity_layer; })) {
                latch(not_implemented);
                return;
            }
            const bool has_antialiased_clip = std::any_of(scope_stack_.begin(),
                scope_stack_.begin() + scope_depth_, [](std::uint8_t scope) {
                    return scope == scope_antialiased_axis_clip;
                });
            if (has_antialiased_clip) {
                // AA clips are background-preserving groups, not binary clear
                // bounds. Replace actual current storage first; apply each AA
                // mask once at its original pop. Stop at the nearest ordinary
                // source layer, whose own initialization/opacity stays intact.
                std::uint32_t antialiased_layers = 0U;
                bool ordinary_owner = false;
                bool opaque = pixel_format_.alpha == alpha_mode::ignore;
                auto visible_bounds = clip_stack_[clip_depth_ - 1U];
                for (std::size_t index = scope_depth_; index != 0U; --index) {
                    const auto scope = scope_stack_[index - 1U];
                    if (scope == scope_opacity_layer) {
                        ordinary_owner = true;
                        opaque = (layer_initialization_[index - 1U] &
                            PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA) != 0U;
                        visible_bounds = intersect_rectangles(visible_bounds,
                            layer_clear_bounds_[index - 1U]);
                        break;
                    }
                    antialiased_layers += scope == scope_antialiased_axis_clip ? 1U : 0U;
                }
                if (visible_bounds.width == 0.0F || visible_bounds.height == 0.0F) return;
                if (draw_count_ == std::numeric_limits<std::uint32_t>::max()) {
                    latch(com::out_of_memory);
                    return;
                }
                if (!builder_.prepare_antialiased_clear_layers(antialiased_layers, ordinary_owner) ||
                    !builder_.clear_target({value.red, value.green, value.blue, opaque ? 1.0F : value.alpha})) {
                    latch(builder_failure());
                    return;
                }
                ++draw_count_;
                return;
            }
            progpu_native_image_rect clear_bounds = clip_depth_ == 0U
                ? progpu_native_image_rect{} : clip_stack_[clip_depth_ - 1U];
            bool opaque = pixel_format_.alpha == alpha_mode::ignore;
            for (std::size_t index = scope_depth_; index != 0U; --index) {
                if (scope_stack_[index - 1U] != scope_opacity_layer) continue;
                const auto initialization = layer_initialization_[index - 1U];
                clear_bounds = layer_clear_bounds_[index - 1U];
                if (clip_depth_ != 0U) clear_bounds = intersect_rectangles(clear_bounds, clip_stack_[clip_depth_ - 1U]);
                if (clear_bounds.width != 0.0F && clear_bounds.height != 0.0F &&
                    !builder_.isolate_current_layer()) {
                    latch(builder_failure());
                    return;
                }
                opaque = (initialization & PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA) != 0U;
                break;
            }
            if (draw_count_ == std::numeric_limits<std::uint32_t>::max()) {
                latch(com::out_of_memory);
                return;
            }
            const float alpha = opaque ? 1.0F : value.alpha;
            bool recorded = false;
            if (!direct2d::append_clipped_clear(builder_, clear_bounds,
                    {value.red, value.green, value.blue, alpha}, recorded)) {
                latch(builder_failure());
                return;
            }
            // Retained draw content participates in the existing DPI-history
            // guard, without changing leading-clear metadata or prior resources.
            if (recorded) ++draw_count_;
            return;
        }
        // Full-target Clear replaces the recorded scene for ordinary targets
        // and the complete retained history for compatible targets alike.
        // Reuse the shared reset, then retire only this recorder's resource
        // indices/leases. Exported/captured scenes own independent bytes.
        // O(C + R) retirement; retained vector capacity is reusable. Drawing
        // state (transform, AA, text and tags) is intentionally not reset.
        if (!builder_.reset(scene_id_, generation_)) {
            latch(builder_failure());
            return;
        }
        bitmap_resources_.clear();
        picture_bitmap_sources_.clear();
        draw_count_ = 0U;
        compatible_history_dpi_valid_ = true;
        clear_color_ = value;
        // Clear accepts straight RGBA, including on premultiplied targets.
        // Only an actual IGNORE target discards the caller's alpha.
        if (pixel_format_.alpha == alpha_mode::ignore) clear_color_.alpha = 1.0F;
        has_clear_ = true;
    }

    void PROGPU_NATIVE_COM_CALL BeginDraw() noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (reject_glyph_capture_mutation()) return;
        if (begun_ && !ended_) {
            latch(wrong_state);
            return;
        }
        const bool preserve_history = compatible_ && begun_ && ended_ &&
            com::succeeded(failure_) && scope_depth_ == 0U && clip_depth_ == 0U;
        if (begun_) {
            if (generation_ == std::numeric_limits<std::uint64_t>::max()) {
                failure_ = com::invalid_argument;
                return;
            }
            ++generation_;
        }
        release_active_layers();
        if (!(preserve_history ? builder_.advance_generation(generation_)
                               : builder_.reset(scene_id_, generation_))) {
            failure_ = builder_failure();
            return;
        }
        if (!preserve_history) {
            bitmap_resources_.clear();
            picture_bitmap_sources_.clear();
            clear_color_ = {};
            draw_count_ = 0U;
            // Native compatible bitmaps own their complete contents. A fresh
            // recorder starts transparent (opaque black for ignored alpha).
            if (pixel_format_.alpha == alpha_mode::ignore)
                clear_color_.alpha = 1.0F;
            has_clear_ = pixel_format_.format != 0U;
            compatible_history_dpi_valid_ = true;
        }
        clip_depth_ = 0U;
        scope_depth_ = 0U;
        clip_stack_.fill({});
        scope_stack_.fill(scope_none);
        layer_source_coverage_.fill(false);
        failure_ = com::ok;
        begun_ = true;
        ended_ = false;
    }

    com::result PROGPU_NATIVE_COM_CALL EndDraw(
        std::uint64_t* tag1,
        std::uint64_t* tag2) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (reject_glyph_capture_mutation()) {
            publish_tags(tag1, tag2);
            return failure_;
        }
        if (!begun_ || ended_) {
            publish_tags(tag1, tag2);
            return wrong_state;
        }
        if (scope_depth_ != 0U || clip_depth_ != 0U) {
            latch(wrong_state);
        }
        if (compatible_ && !compatible_history_dpi_valid_) latch(not_implemented);
        ended_ = true;
        publish_tags(tag1, tag2);
        return failure_;
    }

    pixel_format PROGPU_NATIVE_COM_CALL GetPixelFormat()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return pixel_format_;
    }

    com::result PROGPU_NATIVE_COM_CALL GetBitmap(
        bitmap** value) noexcept override
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        size_u pixel_size{};
        pixel_format format{};
        float dpi_x = 96.0F;
        float dpi_y = 96.0F;
        {
            const std::lock_guard lock(mutex_);
            if (!compatible_) {
                return not_implemented;
            }
            pixel_size = {pixel_width_, pixel_height_};
            format = pixel_format_;
            dpi_x = bitmap_dpi_x_;
            dpi_y = bitmap_dpi_y_;
        }
        auto* created = new (std::nothrow) portable_render_target_bitmap(
            owner_.get(),
            static_cast<render_target*>(this),
            static_cast<scene_render_target_native*>(this),
            static_cast<scene_bitmap_native*>(this),
            pixel_size,
            format,
            dpi_x,
            dpi_y);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    }

    void PROGPU_NATIVE_COM_CALL SetDpi(
        float dpi_x,
        float dpi_y) noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (reject_glyph_capture_mutation()) return;
        if (dpi_x == 0.0F && dpi_y == 0.0F) {
            dpi_x = 96.0F;
            dpi_y = 96.0F;
        }
        if (!valid_dpi(dpi_x, dpi_y)) {
            latch(com::invalid_argument);
            return;
        }
        // Replaying old DIP commands at a different raster DPI would change
        // existing pixels. Until mixed-DPI epochs have physical target backing,
        // require a full Clear to establish a new history at the requested DPI.
        if (pixel_format_.format != 0U && draw_count_ != 0U && (dpi_x != dpi_x_ || dpi_y != dpi_y_))
            compatible_history_dpi_valid_ = false;
        dpi_x_ = dpi_x;
        dpi_y_ = dpi_y;
    }

    void PROGPU_NATIVE_COM_CALL GetDpi(
        float* dpi_x,
        float* dpi_y) const noexcept override
    {
        const std::lock_guard lock(mutex_);
        if (dpi_x != nullptr) {
            *dpi_x = dpi_x_;
        }
        if (dpi_y != nullptr) {
            *dpi_y = dpi_y_;
        }
    }

    size_f PROGPU_NATIVE_COM_CALL GetSize() const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return {
            static_cast<float>(pixel_width_) * 96.0F / dpi_x_,
            static_cast<float>(pixel_height_) * 96.0F / dpi_y_};
    }

    size_u PROGPU_NATIVE_COM_CALL GetPixelSize() const noexcept override
    {
        return {pixel_width_, pixel_height_};
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetMaximumBitmapSize()
        const noexcept override
    {
        return std::numeric_limits<std::uint32_t>::max();
    }

    std::int32_t PROGPU_NATIVE_COM_CALL IsSupported(
        const render_target_properties* properties) const noexcept override
    {
        // This recorder has no selected device. Do not infer hardware/software,
        // GDI/remoting or a Direct3D feature level from the host OS. DPI is
        // deliberately not consulted by the Direct2D capability query.
        if (properties == nullptr || pixel_format_.format == 0U ||
            properties->type != render_target_type::default_value ||
            properties->usage != render_target_usage::none ||
            properties->minimum_level != feature_level::default_value) return 0;
        auto format = properties->pixel_format_value;
        if (format.format == 0U) format.format = pixel_format_.format;
        if (format.alpha == alpha_mode::unknown) format.alpha = alpha_mode::premultiplied;
        return supported_target_format(format) ? 1 : 0;
    }

    std::uint64_t PROGPU_NATIVE_COM_CALL GetRequiredSceneSize()
        const noexcept override
    {
        const std::lock_guard lock(mutex_);
        return com::succeeded(ensure_scene_export_locked()) ? exported_scene_.size() : 0U;
    }

    com::result PROGPU_NATIVE_COM_CALL BuildScene(
        void* destination,
        std::uint64_t destination_size,
        std::uint64_t* bytes_written) const noexcept override
    {
        if (bytes_written == nullptr) {
            return com::pointer_error;
        }
        *bytes_written = 0U;
        const std::lock_guard lock(mutex_);
        const auto result = ensure_scene_export_locked();
        if (com::failed(result)) return result;
        const auto required = exported_scene_.size();
        if (destination == nullptr || destination_size < required ||
            destination_size > std::numeric_limits<std::size_t>::max()) {
            return com::invalid_argument;
        }
        std::memcpy(destination, exported_scene_.data(), required);
        *bytes_written = required;
        return com::ok;
    }

    const void* PROGPU_NATIVE_COM_CALL GetStorageIdentity() const noexcept override
    {
        return static_cast<const render_target*>(this);
    }

    com::result PROGPU_NATIVE_COM_CALL GetSnapshot(bitmap_snapshot* snapshot) const noexcept override
    {
        if (snapshot == nullptr) return com::pointer_error;
        const std::lock_guard lock(mutex_);
        return get_bitmap_snapshot_locked(*snapshot);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromMemory(
        const rectangle_u* destination, const void* source, std::uint32_t pitch) noexcept override
    {
        if (source == nullptr) return com::pointer_error;
        const std::lock_guard lock(mutex_);
        if (!compatible_) return not_implemented;
        if (com::failed(failure_)) return failure_;
        // Copy is in physical pixels and ignores the target's drawing transform.
        // Storage replacement suspends only actual aliased clip scopes. Layers
        // own intermediate contents and require a distinct flush contract.
        if (!can_copy_outside_clips_locked()) return wrong_state;
        const rectangle_u rectangle = destination == nullptr
            ? rectangle_u{0U, 0U, pixel_width_, pixel_height_} : *destination;
        if (!valid_rectangle(rectangle) || rectangle.right > pixel_width_ ||
            rectangle.bottom > pixel_height_) return com::invalid_argument;
        const auto width = rectangle.right - rectangle.left;
        const auto height = rectangle.bottom - rectangle.top;
        const bool replace_contents = rectangle.left == 0U && rectangle.top == 0U &&
            width == pixel_width_ && height == pixel_height_;
        if (!compatible_history_dpi_valid_ && !replace_contents) return not_implemented;
        const auto pixel_bytes = bitmap_pixel_bytes(pixel_format_);
        const std::uint64_t row_bytes = static_cast<std::uint64_t>(width) * pixel_bytes;
        if (pitch < row_bytes) return com::invalid_argument;
        const std::uint64_t required_bytes = static_cast<std::uint64_t>(pitch) * (height - 1U) + row_bytes;
        if (required_bytes > PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES ||
            required_bytes > std::numeric_limits<std::size_t>::max()) return com::invalid_argument;
        if (generation_ == std::numeric_limits<std::uint64_t>::max() ||
            (!replace_contents && draw_count_ == std::numeric_limits<std::uint32_t>::max())) return failure;

        progpu_native_scene_image_draw image{};
        image.image_width = width;
        image.image_height = height;
        image.row_bytes = pitch;
        image.flags = image_alpha_flags(pixel_format_.alpha);
        image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
        image.max_anisotropy = 1U;
        image.source_rect = {0.0F, 0.0F, static_cast<float>(width), static_cast<float>(height)};
        const float dips_per_pixel_x = 96.0F / dpi_x_;
        const float dips_per_pixel_y = 96.0F / dpi_y_;
        image.destination_rect = {rectangle.left * dips_per_pixel_x, rectangle.top * dips_per_pixel_y,
            width * dips_per_pixel_x, height * dips_per_pixel_y};
        image.transform = {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
        image.opacity = 1.0F;
        const bool alpha_only = pixel_format_.format == dxgi_format_a8_unorm;
        const auto alpha_matrix = bitmap_alpha_matrix(false);
        if (alpha_only) image.flags |= PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX;
        const std::uint32_t storage_flags = alpha_only ? PROGPU_NATIVE_SCENE_IMAGE_R8
            : pixel_format_.format == dxgi_format_b8g8r8a8_unorm ? PROGPU_NATIVE_SCENE_IMAGE_BGRA8 : 0U;
        return record_bitmap_copy_locked(replace_contents, [&](semantic_scene_builder& recording) {
            return recording.copy_image_from_memory_outside_clips(image, storage_flags,
                {static_cast<const std::byte*>(source), static_cast<std::size_t>(required_bytes)},
                alpha_only ? &alpha_matrix : nullptr);
        });
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromBitmap(
        const point_2u* destination, bitmap* source, const rectangle_u* rectangle) noexcept override
    {
        return copy_from_source(destination, source, rectangle);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyFromRenderTarget(
        const point_2u* destination, render_target* source, const rectangle_u* rectangle) noexcept override
    {
        return copy_from_source(destination, source, rectangle);
    }

    com::result PROGPU_NATIVE_COM_CALL AddToScene(semantic_scene_builder* destination,
        std::uint32_t* resource_index, bitmap_snapshot* snapshot) const noexcept override
    {
        if (destination == nullptr || resource_index == nullptr || snapshot == nullptr) return com::pointer_error;
        *resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        const std::lock_guard lock(mutex_);
        return capture_picture_locked(*destination, *resource_index, *snapshot, false);
    }

    com::result PROGPU_NATIVE_COM_CALL CaptureForCopy(semantic_scene_builder* destination,
        std::uint32_t* resource_index, bitmap_snapshot* snapshot) const noexcept override
    {
        if (destination == nullptr || resource_index == nullptr || snapshot == nullptr) return com::pointer_error;
        *resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        const std::lock_guard lock(mutex_);
        return capture_picture_locked(*destination, *resource_index, *snapshot, true);
    }

    com::result PROGPU_NATIVE_COM_CALL CopyPixels(
        const rectangle_u*, pixel_format, void*, std::uint32_t) const noexcept override
    {
        return not_implemented;
    }

    void PROGPU_NATIVE_COM_CALL GetSummary(
        scene_render_target_summary* summary) const noexcept override
    {
        if (summary == nullptr) {
            return;
        }
        const std::lock_guard lock(mutex_);
        *summary = {
            scene_id_,
            generation_,
            draw_count_,
            has_clear_ ? 1 : 0,
            clear_color_};
    }

private:
    bool can_copy_outside_clips_locked() const noexcept
    {
        return !glyph_capture_active_ && scope_depth_ == clip_depth_ &&
            std::all_of(scope_stack_.begin(), scope_stack_.begin() + scope_depth_,
                [](auto scope) { return scope == scope_axis_aligned_clip; });
    }

    template<typename RecordCopy>
    com::result record_bitmap_copy_locked(bool replace_contents, RecordCopy&& record) noexcept
    {
        if (!replace_contents) {
            if (!record(builder_)) return builder_failure();
            publish_bitmap_copy_locked();
            return com::ok;
        }
        try {
            // Record a full overwrite independently: no reset, lease release or
            // history/DPI mutation is visible until all allocations succeed.
            semantic_scene_builder replacement(scene_id_, generation_);
            if (!record(replacement)) return replacement.last_error() == scene_build_error::out_of_memory
                ? com::out_of_memory : failure;
            // Full replacement discards old pixels/history, not the caller's
            // active drawing scopes. Recreate the original capture-time clip
            // rectangles before publishing the independently built replacement.
            for (std::size_t i = 0U; i < scope_depth_; ++i) {
                if (scope_stack_[i] != scope_axis_aligned_clip || i >= clip_depth_) return wrong_state;
                auto state = semantic_scene_builder::identity_state();
                state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT | PROGPU_NATIVE_SCENE_STATE_CLIP_PIXEL_CENTERS;
                state.clip_rect = clip_stack_[i];
                std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
                if (!replacement.add_state(state, state_index) || !replacement.save(state_index))
                    return replacement.last_error() == scene_build_error::out_of_memory
                        ? com::out_of_memory : failure;
            }
            builder_ = std::move(replacement);
            bitmap_resources_.clear();
            picture_bitmap_sources_.clear();
            std::vector<std::byte>().swap(exported_scene_);
            exported_generation_ = 0U;
            draw_count_ = 0U;
            clear_color_ = {};
            if (pixel_format_.alpha == alpha_mode::ignore) clear_color_.alpha = 1.0F;
            has_clear_ = true;
            compatible_history_dpi_valid_ = true;
            publish_bitmap_copy_locked();
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        } catch (...) {
            return failure;
        }
    }

    void publish_bitmap_copy_locked() noexcept
    {
        // Caller checks overflow before its atomic append. No fallible operation
        // remains; generation invalidates lazy exports and bitmap alias keys.
        builder_.advance_generation(++generation_);
        ++draw_count_;
        if (!begun_) {
            begun_ = true;
            ended_ = true;
            clear_color_ = {};
            if (pixel_format_.alpha == alpha_mode::ignore) clear_color_.alpha = 1.0F;
            has_clear_ = true;
        }
    }

    com::result copy_from_source(const point_2u* destination, resource* source,
        const rectangle_u* rectangle) noexcept
    {
        if (source == nullptr) return com::invalid_argument;
        factory* raw_factory = nullptr;
        source->GetFactory(&raw_factory);
        com::pointer<factory> source_factory;
        source_factory.attach(raw_factory);
        if (source_factory.get() != owner_.get()) return wrong_factory;
        com::pointer<scene_bitmap_native> native;
        scene_bitmap_native* raw_native = nullptr;
        const auto query = source->QueryInterface(scene_bitmap_native_interface_id,
            reinterpret_cast<void**>(&raw_native));
        native.attach(raw_native);
        if (com::failed(query) || !native) return not_implemented;
        const bool same_storage = native->GetStorageIdentity() == static_cast<render_target*>(this);
        try {
            // Capture before destination locking: self/alias overlap sees old
            // immutable bytes, and opposing cross-target copies never hold both
            // target locks. Only the staged image is moved into the destination.
            semantic_scene_builder captured(1U);
            std::uint32_t resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            bitmap_snapshot snapshot{};
            auto result = native->CaptureForCopy(&captured, &resource_index, &snapshot);
            if (com::failed(result)) return result;
            const std::lock_guard lock(mutex_);
            if (!compatible_) return not_implemented;
            if (com::failed(failure_)) return failure_;
            if (!can_copy_outside_clips_locked()) return wrong_state;
            const auto source_rect = rectangle == nullptr
                ? rectangle_u{0U, 0U, snapshot.width, snapshot.height} : *rectangle;
            const auto point = destination == nullptr ? point_2u{0U, 0U} : *destination;
            if (!valid_rectangle(source_rect) || source_rect.right > snapshot.width ||
                source_rect.bottom > snapshot.height || point.x > pixel_width_ || point.y > pixel_height_ ||
                source_rect.right - source_rect.left > pixel_width_ - point.x ||
                source_rect.bottom - source_rect.top > pixel_height_ - point.y ||
                snapshot.format.format != pixel_format_.format || snapshot.format.alpha != pixel_format_.alpha)
                return com::invalid_argument;
            if (same_storage && point.x == source_rect.left && point.y == source_rect.top)
                return compatible_history_dpi_valid_ ? com::ok : not_implemented;
            const bool replace_contents = point.x == 0U && point.y == 0U &&
                source_rect.right - source_rect.left == pixel_width_ &&
                source_rect.bottom - source_rect.top == pixel_height_;
            if (!compatible_history_dpi_valid_ && !replace_contents) return not_implemented;
            if (generation_ == std::numeric_limits<std::uint64_t>::max() ||
                (!replace_contents && draw_count_ == std::numeric_limits<std::uint32_t>::max())) return failure;
            const float dips_per_pixel_x = 96.0F / dpi_x_;
            const float dips_per_pixel_y = 96.0F / dpi_y_;
            progpu_native_scene_image_draw image{};
            image.image_width = snapshot.copy_image_width == 0U ? snapshot.width : snapshot.copy_image_width;
            image.image_height = snapshot.copy_image_height == 0U ? snapshot.height : snapshot.copy_image_height;
            image.row_bytes = snapshot.row_bytes;
            image.flags = image_alpha_flags(snapshot.format.alpha);
            if (snapshot.copy_source_alpha_ignore) image.flags |= PROGPU_NATIVE_SCENE_IMAGE_SOURCE_ALPHA_IGNORE;
            image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
            image.max_anisotropy = 1U;
            image.source_rect = {static_cast<float>(snapshot.copy_source_x) + static_cast<float>(source_rect.left),
                static_cast<float>(snapshot.copy_source_y) + static_cast<float>(source_rect.top),
                static_cast<float>(source_rect.right - source_rect.left), static_cast<float>(source_rect.bottom - source_rect.top)};
            image.destination_rect = {point.x * dips_per_pixel_x, point.y * dips_per_pixel_y,
                image.source_rect.width * dips_per_pixel_x, image.source_rect.height * dips_per_pixel_y};
            image.transform = semantic_scene_builder::identity_transform();
            image.opacity = 1.0F;
            const bool alpha_only = pixel_format_.format == dxgi_format_a8_unorm;
            const auto matrix = bitmap_alpha_matrix(snapshot.picture_image);
            if (alpha_only) image.flags |= PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX;
            return record_bitmap_copy_locked(replace_contents, [&](semantic_scene_builder& recording) {
                return recording.copy_image_from_builder_outside_clips(std::move(captured), resource_index, image,
                    alpha_only ? &matrix : nullptr);
            });
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        } catch (...) {
            return failure;
        }
    }

    com::result capture_picture_locked(semantic_scene_builder& destination,
        std::uint32_t& resource_index, bitmap_snapshot& snapshot, bool for_copy) const noexcept
    {
        if (&destination == &builder_) return wrong_state;
        if (for_copy) {
            if (com::failed(failure_)) return failure_;
            if (scope_depth_ != 0U || clip_depth_ != 0U) return render_target_has_layer_or_cliprect;
        }
        auto result = get_bitmap_snapshot_locked(snapshot, for_copy);
        if (com::failed(result)) return result;
        if (for_copy) {
            scene_full_image_copy copy{};
            progpu_native_scene_presentation copy_presentation{};
            const progpu_native_image_rect bounds{0.0F, 0.0F,
                pixel_width_ * (96.0F / dpi_x_), pixel_height_ * (96.0F / dpi_y_)};
            if (builder_.try_get_full_image_copy(bounds, pixel_width_, pixel_height_, copy, copy_presentation)) {
                const bool picture = (copy.resource_flags & PROGPU_NATIVE_SCENE_IMAGE_PICTURE) != 0U;
                const bool alpha_only = pixel_format_.format == dxgi_format_a8_unorm;
                const auto expected_matrix = bitmap_alpha_matrix(picture);
                const auto expected_image_flags = image_alpha_flags(pixel_format_.alpha) |
                    (alpha_only ? std::uint32_t{PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX} : 0U);
                const std::uint32_t expected_storage_flags = picture ? std::uint32_t{PROGPU_NATIVE_SCENE_IMAGE_PICTURE}
                    : alpha_only ? std::uint32_t{PROGPU_NATIVE_SCENE_IMAGE_R8}
                    : pixel_format_.format == dxgi_format_b8g8r8a8_unorm ? std::uint32_t{PROGPU_NATIVE_SCENE_IMAGE_BGRA8} : 0U;
                if (copy.image.flags == expected_image_flags &&
                    copy.resource_flags == (PROGPU_NATIVE_SCENE_RECORD_REQUIRED | expected_storage_flags) &&
                    (!alpha_only || std::memcmp(&copy.color_matrix, &expected_matrix, sizeof(expected_matrix)) == 0)) {
                    // A 1:1 full replacement is already the target's complete
                    // image. Capture its owned resource instead of nesting the
                    // three-command wrapper again. Matrix/alpha/format checks
                    // above prevent bypassing any target-visible conversion.
                    if (!destination.copy_image_resource_from(builder_, copy.resource_index, resource_index))
                        return destination.last_error() == scene_build_error::out_of_memory ? com::out_of_memory : failure;
                    snapshot.row_bytes = copy.image.row_bytes;
                    snapshot.picture_image = picture;
                    snapshot.picture_raster_dpi_scale = picture ? copy_presentation.dpi_scale_x : 1.0F;
                    snapshot.picture_raster_dpi_scale_y = picture ? copy_presentation.dpi_scale_y : 1.0F;
                    snapshot.copy_source_alpha_ignore =
                        (copy.image.flags & PROGPU_NATIVE_SCENE_IMAGE_SOURCE_ALPHA_IGNORE) != 0U;
                    snapshot.copy_image_width = copy.image.image_width;
                    snapshot.copy_image_height = copy.image.image_height;
                    snapshot.copy_source_x = static_cast<std::uint32_t>(copy.image.source_rect.x);
                    snapshot.copy_source_y = static_cast<std::uint32_t>(copy.image.source_rect.y);
                    return com::ok;
                }
            }
        }
        std::vector<std::byte> active_capture;
        std::span<const std::byte> bytes;
        if (!ended_) {
            // Active content can change without advancing its recording-session
            // generation. Never publish or reuse the completed-export cache here.
            if (!builder_.build(active_capture)) return builder_failure();
            bytes = active_capture;
        } else {
            result = ensure_scene_export_locked();
            if (com::failed(result)) return result;
            bytes = exported_scene_;
        }
        progpu_native_scene_picture_image picture{};
        picture.struct_size = sizeof(picture);
        picture.width = pixel_width_;
        picture.height = pixel_height_;
        picture.dpi_scale = snapshot.picture_raster_dpi_scale;
        picture.clear_color = {clear_color_.red, clear_color_.green, clear_color_.blue, clear_color_.alpha};
        if (pixel_format_.alpha == alpha_mode::ignore) picture.clear_color.a = 1.0F;
        const progpu_native_scene_presentation presentation{sizeof(presentation), 0U, 0U,
            pixel_width_, pixel_height_, snapshot.picture_raster_dpi_scale, snapshot.picture_raster_dpi_scale_y, 0U};
        const bool independent_axes = presentation.dpi_scale_x != presentation.dpi_scale_y;
        if (independent_axes) picture.flags = PROGPU_NATIVE_SCENE_PICTURE_IMAGE_PRESENTATION;
        return destination.add_picture_image(picture, independent_axes ? &presentation : nullptr, bytes, resource_index)
            ? com::ok : destination.last_error() == scene_build_error::out_of_memory ? com::out_of_memory : failure;
    }

    com::result get_bitmap_snapshot_locked(bitmap_snapshot& snapshot, bool allow_active = false) const noexcept
    {
        snapshot = {};
        if (pixel_format_.format == 0U) return not_implemented;
        if (!begun_ || (!ended_ && !allow_active) || com::failed(failure_) || !compatible_history_dpi_valid_) return wrong_state;
        snapshot = {pixel_width_, pixel_height_, pixel_width_ * 4U, pixel_format_,
            bitmap_dpi_x_, bitmap_dpi_y_, generation_, scene_id_, true, dpi_x_ / 96.0F};
        snapshot.picture_raster_dpi_scale_y = dpi_y_ / 96.0F;
        return com::ok;
    }

    com::result ensure_scene_export_locked() const noexcept
    {
        if (!ended_ || com::failed(failure_) || (compatible_ && !compatible_history_dpi_valid_)) return wrong_state;
        if (exported_generation_ == generation_) return com::ok;
        if (!builder_.build(exported_scene_))
            return builder_.last_error() == scene_build_error::out_of_memory ? com::out_of_memory : failure;
        exported_generation_ = generation_;
        return com::ok;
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

    [[nodiscard]] bool can_draw() noexcept
    {
        if (reject_glyph_capture_mutation()) return false;
        if (!begun_ || ended_) {
            latch(wrong_state);
            return false;
        }
        return com::succeeded(failure_);
    }

    [[nodiscard]] bool reject_glyph_capture_mutation() noexcept
    {
        if (!glyph_capture_active_) return false;
        latch(wrong_state);
        return true;
    }

    void latch(com::result value) noexcept
    {
        if (com::succeeded(failure_)) {
            failure_ = value;
        }
    }

    void unsupported_draw() noexcept
    {
        const std::lock_guard lock(mutex_);
        if (can_draw()) {
            latch(not_implemented);
        }
    }

    void latch_external_draw_failure(com::result value, bool captured_glyph = false) noexcept
    {
        const std::lock_guard lock(mutex_);
        if ((captured_glyph && glyph_capture_active_) || can_draw()) {
            latch(value);
        }
    }

    [[nodiscard]] com::result builder_failure() const noexcept
    {
        // Fixed compositor storage limits exhaust this target just like a
        // failed allocation; preserve the public PushLayer capacity contract.
        const auto error = builder_.last_error();
        return error == scene_build_error::out_of_memory ||
                error == scene_build_error::capacity_exceeded
            ? com::out_of_memory
            : failure;
    }

    [[nodiscard]] static bool try_invert_transform(
        const matrix_3x2_f& source,
        matrix_3x2_f& inverse) noexcept
    {
        const double determinant =
            static_cast<double>(source.m11) * source.m22 -
            static_cast<double>(source.m12) * source.m21;
        if (!std::isfinite(determinant) || determinant == 0.0) {
            return false;
        }
        const double reciprocal = 1.0 / determinant;
        const double m11 = static_cast<double>(source.m22) * reciprocal;
        const double m12 = -static_cast<double>(source.m12) * reciprocal;
        const double m21 = -static_cast<double>(source.m21) * reciprocal;
        const double m22 = static_cast<double>(source.m11) * reciprocal;
        const double m31 =
            (static_cast<double>(source.m21) * source.m32 -
                static_cast<double>(source.m31) * source.m22) * reciprocal;
        const double m32 =
            (static_cast<double>(source.m31) * source.m12 -
                static_cast<double>(source.m11) * source.m32) * reciprocal;
        constexpr double maximum = std::numeric_limits<float>::max();
        const double values[]{m11, m12, m21, m22, m31, m32};
        if (!std::all_of(
                std::begin(values), std::end(values),
                [](double value) {
                    return std::isfinite(value) && value >= -maximum &&
                        value <= maximum;
                })) {
            return false;
        }
        inverse = {
            static_cast<float>(m11),
            static_cast<float>(m12),
            static_cast<float>(m21),
            static_cast<float>(m22),
            static_cast<float>(m31),
            static_cast<float>(m32)};
        return true;
    }

    [[nodiscard]] bool try_resolve_full_target_local_bounds(
        rectangle_f& bounds) const noexcept
    {
        matrix_3x2_f inverse{};
        if (!try_invert_transform(transform_, inverse)) return false;
        return com::succeeded(core::viewport_coverage_bounds(
            inverse,
            static_cast<double>(pixel_width_) * 96.0 / dpi_x_,
            static_cast<double>(pixel_height_) * 96.0 / dpi_y_,
            &bounds));
    }

    [[nodiscard]] bool try_resolve_rectangular_local_bounds(
        const progpu_native_image_rect& target, rectangle_f& bounds) const noexcept
    {
        if (target.width == 0.0F || target.height == 0.0F) {
            bounds = {};
            return true;
        }
        matrix_3x2_f inverse{};
        return try_invert_transform(transform_, inverse) &&
            com::succeeded(core::rectangular_coverage_bounds(inverse,
                target.x, target.y, target.width, target.height, &bounds));
    }

    [[nodiscard]] static matrix_3x2_f compose_transform(
        const matrix_3x2_f& first,
        const matrix_3x2_f& second) noexcept
    {
        return {
            first.m11 * second.m11 + first.m12 * second.m21,
            first.m11 * second.m12 + first.m12 * second.m22,
            first.m21 * second.m11 + first.m22 * second.m21,
            first.m21 * second.m12 + first.m22 * second.m22,
            first.m31 * second.m11 + first.m32 * second.m21 + second.m31,
            first.m31 * second.m12 + first.m32 * second.m22 + second.m32};
    }

    struct bitmap_resource_entry final {
        com::pointer<scene_bitmap_native> source;
        const void* storage_identity = nullptr;
        bitmap_snapshot snapshot{};
        std::uint32_t resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    };

    [[nodiscard]] bool add_bitmap_resource(
        scene_bitmap_native* source,
        std::uint32_t& resource_index,
        bitmap_snapshot& snapshot,
        semantic_scene_builder* picture_scene = nullptr) noexcept
    {
        const void* storage_identity = source->GetStorageIdentity();
        if (storage_identity == nullptr || storage_identity == static_cast<render_target*>(this)) {
            latch(wrong_state);
            return false;
        }
        if (picture_scene != nullptr) {
            const com::result result = source->AddToScene(picture_scene, &resource_index, &snapshot);
            if (com::failed(result)) {
                latch(result);
                return false;
            }
            try {
                // Keep external/shared bitmap storage alive for the parent scene,
                // just as the normal scene's bitmap resource cache does.
                if (!snapshot.picture_image) picture_bitmap_sources_.emplace_back(source);
                return true;
            } catch (const std::bad_alloc&) {
                latch(com::out_of_memory);
                return false;
            } catch (...) {
                latch(failure);
                return false;
            }
        }
        const com::result snapshot_result = source->GetSnapshot(&snapshot);
        if (com::failed(snapshot_result)) {
            latch(snapshot_result);
            return false;
        }
        const auto existing = std::find_if(
            bitmap_resources_.begin(),
            bitmap_resources_.end(),
            [storage_identity, &snapshot](const bitmap_resource_entry& entry) {
                return entry.storage_identity == storage_identity &&
                    entry.snapshot.scene_id == snapshot.scene_id &&
                    entry.snapshot.generation == snapshot.generation;
            });
        if (existing != bitmap_resources_.end()) {
            resource_index = existing->resource_index;
            return true;
        }
        const com::result add_result =
            source->AddToScene(&builder_, &resource_index, &snapshot);
        if (com::failed(add_result)) {
            latch(add_result);
            return false;
        }
        try {
            bitmap_resources_.push_back({
                com::pointer<scene_bitmap_native>(snapshot.picture_image ? nullptr : source),
                storage_identity,
                snapshot,
                resource_index});
            return true;
        } catch (const std::bad_alloc&) {
            latch(com::out_of_memory);
            return false;
        } catch (...) {
            latch(failure);
            return false;
        }
    }

    enum class bitmap_brush_draw_result {
        not_bitmap,
        drawn,
        failed
    };

    static constexpr std::uint32_t maximum_text_length = 1U << 24U;

    [[nodiscard]] static std::uint32_t image_address_flags(
        extend_mode extend,
        std::uint32_t shift) noexcept
    {
        const std::uint32_t value = extend == extend_mode::wrap
            ? PROGPU_NATIVE_IMAGE_ADDRESS_REPEAT
            : extend == extend_mode::mirror
                ? PROGPU_NATIVE_IMAGE_ADDRESS_MIRROR_REPEAT
                : PROGPU_NATIVE_IMAGE_ADDRESS_CLAMP;
        return value << shift;
    }

    [[nodiscard]] bool draw_bitmap_brush_image(
        scene_bitmap_brush_native* brush_native,
        std::uint32_t mask_resource_index,
        const rectangle_f& local_bounds,
        semantic_scene_builder* picture_scene = nullptr) noexcept
    {
        bitmap* raw_bitmap = nullptr;
        extend_mode extend_x = extend_mode::clamp;
        extend_mode extend_y = extend_mode::clamp;
        bitmap_interpolation_mode interpolation =
            bitmap_interpolation_mode::linear;
        float opacity = 1.0F;
        matrix_3x2_f brush_transform = identity_transform;
        const com::result brush_result = brush_native->GetSceneSnapshot(
            &raw_bitmap,
            &extend_x,
            &extend_y,
            &interpolation,
            &opacity,
            &brush_transform);
        com::pointer<bitmap> bitmap_value;
        bitmap_value.attach(raw_bitmap);
        if (com::failed(brush_result) || !bitmap_value ||
            !valid_extend_mode(extend_x) || !valid_extend_mode(extend_y) ||
            !valid_bitmap_interpolation_mode(interpolation) ||
            !valid_opacity(opacity) ||
            !core::valid_transform(&brush_transform)) {
            latch(com::failed(brush_result)
                ? brush_result
                : com::invalid_argument);
            return false;
        }
        factory* raw_factory = nullptr;
        bitmap_value->GetFactory(&raw_factory);
        com::pointer<factory> bitmap_factory;
        bitmap_factory.attach(raw_factory);
        if (bitmap_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return false;
        }
        scene_bitmap_native* raw_source = nullptr;
        const com::result source_result = bitmap_value->QueryInterface(
            scene_bitmap_native_interface_id,
            reinterpret_cast<void**>(&raw_source));
        com::pointer<scene_bitmap_native> source;
        source.attach(raw_source);
        const auto source_status = classify_resource_query(source_result, source.get());
        if (source_status != com::ok) {
            latch(source_status == com::false_result ? not_implemented : source_status);
            return false;
        }
        std::uint32_t image_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        bitmap_snapshot snapshot{};
        if (!add_bitmap_resource(
                source.get(), image_resource_index, snapshot, picture_scene)) {
            return false;
        }
        matrix_3x2_f inverse_brush{};
        if (!try_invert_transform(brush_transform, inverse_brush)) {
            latch(com::invalid_argument);
            return false;
        }
        const auto transform_point = [](
            const matrix_3x2_f& transform,
            float x,
            float y) noexcept {
            return point_2f{
                x * transform.m11 + y * transform.m21 + transform.m31,
                x * transform.m12 + y * transform.m22 + transform.m32};
        };
        const std::array local_corners{
            point_2f{local_bounds.left, local_bounds.top},
            point_2f{local_bounds.right, local_bounds.top},
            point_2f{local_bounds.right, local_bounds.bottom},
            point_2f{local_bounds.left, local_bounds.bottom}};
        rectangle_f brush_bounds{};
        for (std::size_t index = 0U; index < local_corners.size(); ++index) {
            const point_2f point = transform_point(
                inverse_brush,
                local_corners[index].x,
                local_corners[index].y);
            if (!valid_point(point)) {
                latch(com::invalid_argument);
                return false;
            }
            if (index == 0U) {
                brush_bounds = {point.x, point.y, point.x, point.y};
            } else {
                brush_bounds.left = std::min(brush_bounds.left, point.x);
                brush_bounds.top = std::min(brush_bounds.top, point.y);
                brush_bounds.right = std::max(brush_bounds.right, point.x);
                brush_bounds.bottom = std::max(brush_bounds.bottom, point.y);
            }
        }
        if (!valid_rectangle(brush_bounds)) {
            latch(com::invalid_argument);
            return false;
        }
        const float pixels_per_dip_x = snapshot.dpi_x / 96.0F;
        const float pixels_per_dip_y = snapshot.dpi_y / 96.0F;
        progpu_native_scene_image_draw image{};
        image.image_width = snapshot.width;
        image.image_height = snapshot.height;
        image.row_bytes = snapshot.row_bytes;
        image.flags = image_alpha_flags(snapshot.format.alpha) |
            PROGPU_NATIVE_SCENE_IMAGE_EXTENDED_SOURCE_RECT |
            image_address_flags(
                extend_x, PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_U_SHIFT) |
            image_address_flags(
                extend_y, PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_V_SHIFT);
        image.sampling = interpolation ==
                bitmap_interpolation_mode::nearest_neighbor
            ? PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST
            : PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
        image.source_rect = {
            brush_bounds.left * pixels_per_dip_x,
            brush_bounds.top * pixels_per_dip_y,
            (brush_bounds.right - brush_bounds.left) * pixels_per_dip_x,
            (brush_bounds.bottom - brush_bounds.top) * pixels_per_dip_y};
        image.destination_rect = {
            brush_bounds.left,
            brush_bounds.top,
            brush_bounds.right - brush_bounds.left,
            brush_bounds.bottom - brush_bounds.top};
        const matrix_3x2_f image_transform = compose_transform(
            brush_transform, transform_);
        if (!core::valid_transform(&image_transform)) {
            latch(com::invalid_argument);
            return false;
        }
        image.transform = {
            image_transform.m11,
            image_transform.m12,
            image_transform.m21,
            image_transform.m22,
            image_transform.m31,
            image_transform.m32};
        image.opacity = opacity;
        image.max_anisotropy = 1U;

        auto state = semantic_scene_builder::identity_state();
        state.flags = mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX
            ? 0U : static_cast<std::uint32_t>(PROGPU_NATIVE_SCENE_STATE_MASK);
        state.mask_resource_index = mask_resource_index;
        std::uint32_t state_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        const progpu_native_image_rect bounds = transformed_bounds(
            local_bounds);
        if (com::failed(failure_)) {
            return false;
        }
        auto& destination = picture_scene == nullptr ? builder_ : *picture_scene;
        if (!destination.add_state(state, state_resource_index) ||
            !encode_bitmap_image(destination,
                image_resource_index,
                image,
                bounds,
                snapshot.format,
                state_resource_index,
                snapshot.picture_image)) {
            latch(destination.last_error() == scene_build_error::out_of_memory
                ? com::out_of_memory : failure);
            return false;
        }
        if (picture_scene == nullptr) ++draw_count_;
        return true;
    }

    [[nodiscard]] bitmap_brush_draw_result draw_bitmap_brush_geometry(
        brush* brush_value,
        std::span<const progpu_native_geometry_primitive> primitives,
        const rectangle_f& local_bounds) noexcept
    {
        if (brush_value == nullptr) {
            latch(com::invalid_argument);
            return bitmap_brush_draw_result::failed;
        }
        scene_bitmap_brush_native* raw_native = nullptr;
        const com::result query = brush_value->QueryInterface(
            scene_bitmap_brush_native_interface_id,
            reinterpret_cast<void**>(&raw_native));
        com::pointer<scene_bitmap_brush_native> native;
        native.attach(raw_native);
        const auto query_status = classify_resource_query(query, native.get());
        if (query_status == com::false_result) {
            return bitmap_brush_draw_result::not_bitmap;
        }
        if (com::failed(query_status)) {
            latch(query_status);
            return bitmap_brush_draw_result::failed;
        }
        progpu_native_scene_layer_geometry_mask mask{};
        mask.bounds = {
            local_bounds.left,
            local_bounds.top,
            local_bounds.right - local_bounds.left,
            local_bounds.bottom - local_bounds.top};
        mask.transform = native_transform();
        mask.opacity = 1.0F;
        mask.brush.type = PROGPU_NATIVE_SCENE_BRUSH_SOLID;
        mask.brush.opacity = 1.0F;
        mask.brush.colors[0] = {1.0F, 1.0F, 1.0F, 1.0F};
        std::uint32_t mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!builder_.add_geometry_mask(
                mask, primitives, {}, mask_resource_index) ||
            !draw_bitmap_brush_image(
                native.get(), mask_resource_index, local_bounds)) {
            if (!com::failed(failure_)) {
                latch(builder_failure());
            }
            return bitmap_brush_draw_result::failed;
        }
        return bitmap_brush_draw_result::drawn;
    }

    [[nodiscard]] bitmap_brush_draw_result draw_bitmap_brush_analytic_mask(
        brush* brush_value,
        const rectangle_f& local_bounds,
        float radius_x,
        float radius_y) noexcept
    {
        if (brush_value == nullptr) {
            latch(com::invalid_argument);
            return bitmap_brush_draw_result::failed;
        }
        scene_bitmap_brush_native* raw_native = nullptr;
        const com::result query = brush_value->QueryInterface(
            scene_bitmap_brush_native_interface_id,
            reinterpret_cast<void**>(&raw_native));
        com::pointer<scene_bitmap_brush_native> native;
        native.attach(raw_native);
        const auto query_status = classify_resource_query(query, native.get());
        if (query_status == com::false_result) {
            return bitmap_brush_draw_result::not_bitmap;
        }
        if (com::failed(query_status)) {
            latch(query_status);
            return bitmap_brush_draw_result::failed;
        }
        progpu_native_scene_layer_mask mask{};
        mask.bounds = {
            local_bounds.left,
            local_bounds.top,
            local_bounds.right - local_bounds.left,
            local_bounds.bottom - local_bounds.top};
        mask.transform = native_transform();
        std::fill_n(mask.corner_radii_x, 4U, radius_x);
        std::fill_n(mask.corner_radii_y, 4U, radius_y);
        mask.opacity = 1.0F;
        std::uint32_t mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!builder_.add_rounded_rectangle_mask(
                mask, mask_resource_index) ||
            !draw_bitmap_brush_image(
                native.get(), mask_resource_index, local_bounds)) {
            if (!com::failed(failure_)) {
                latch(builder_failure());
            }
            return bitmap_brush_draw_result::failed;
        }
        return bitmap_brush_draw_result::drawn;
    }

    [[nodiscard]] bitmap_brush_draw_result draw_bitmap_brush_path(
        brush* brush_value,
        brush* opacity_brush,
        std::span<const progpu_native_path_segment> segments,
        std::uint32_t fill_rule,
        const rectangle_f& local_bounds,
        std::uint32_t sample_grid = 8U) noexcept
    {
        if (brush_value == nullptr || segments.empty()) {
            latch(com::invalid_argument);
            return bitmap_brush_draw_result::failed;
        }
        scene_bitmap_brush_native* raw_native = nullptr;
        const com::result query = brush_value->QueryInterface(
            scene_bitmap_brush_native_interface_id,
            reinterpret_cast<void**>(&raw_native));
        com::pointer<scene_bitmap_brush_native> native;
        native.attach(raw_native);
        const auto query_status = classify_resource_query(query, native.get());
        if (query_status == com::false_result) {
            return bitmap_brush_draw_result::not_bitmap;
        }
        if (com::failed(query_status)) {
            latch(query_status);
            return bitmap_brush_draw_result::failed;
        }
        const progpu_native_scene_clip_path path{
            0U,
            segments.size(),
            0U,
            0U,
            local_bounds.left,
            local_bounds.top,
            local_bounds.right,
            local_bounds.bottom,
            native_transform(),
            fill_rule,
            sample_grid,
            PROGPU_NATIVE_CLIP_INTERSECT,
            0U};
        std::uint32_t mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (opacity_brush != nullptr) {
            bool empty = false;
            const auto bitmap_opacity = add_bitmap_opacity_layer_mask(opacity_brush,
                local_bounds, mask_resource_index, empty,
                std::span<const progpu_native_scene_clip_path>(&path, 1U), segments);
            if (bitmap_opacity == bitmap_brush_draw_result::failed)
                return bitmap_brush_draw_result::failed;
            if (bitmap_opacity == bitmap_brush_draw_result::drawn) {
                if (empty) return bitmap_brush_draw_result::drawn;
                return draw_bitmap_brush_image(native.get(), mask_resource_index, local_bounds)
                    ? bitmap_brush_draw_result::drawn : bitmap_brush_draw_result::failed;
            }
        }
        if (opacity_brush == nullptr) {
            if (!builder_.add_vector_clip_mask(
                    std::span<const progpu_native_scene_clip_path>(
                        &path, 1U),
                    segments,
                    1.0F,
                    mask_resource_index)) {
                latch(builder_failure());
                return bitmap_brush_draw_result::failed;
            }
        } else {
            progpu_native_scene_layer_brush_mask brush_mask{};
            std::vector<progpu_native_scene_gradient_stop> stops;
            bool empty = false;
            if (!translate_opacity_brush_layer_mask(
                    opacity_brush,
                    local_bounds,
                    brush_mask,
                    stops,
                    empty)) {
                return bitmap_brush_draw_result::failed;
            }
            if (empty) {
                return bitmap_brush_draw_result::drawn;
            }
            if (!builder_.add_composite_mask(
                    std::span<const progpu_native_scene_layer_brush_mask>(
                        &brush_mask, 1U),
                    {},
                    {},
                    {},
                    {},
                    std::span<const progpu_native_scene_clip_path>(
                        &path, 1U),
                    segments,
                    {},
                    stops,
                    1.0F,
                    mask_resource_index)) {
                latch(builder_failure());
                return bitmap_brush_draw_result::failed;
            }
        }
        if (!draw_bitmap_brush_image(
                native.get(), mask_resource_index, local_bounds)) {
            if (!com::failed(failure_)) {
                latch(builder_failure());
            }
            return bitmap_brush_draw_result::failed;
        }
        return bitmap_brush_draw_result::drawn;
    }

    [[nodiscard]] bool translate_opacity_brush_layer_mask(
        brush* source,
        const rectangle_f& content_bounds,
        progpu_native_scene_layer_brush_mask& mask,
        std::vector<progpu_native_scene_gradient_stop>& stops,
        bool& empty) noexcept
    {
        mask = {};
        stops.clear();
        empty = content_bounds.right == content_bounds.left ||
            content_bounds.bottom == content_bounds.top;
        if (empty) {
            return true;
        }
        if (source == nullptr || !valid_rectangle(content_bounds)) {
            latch(com::invalid_argument);
            return false;
        }
        factory* raw_factory = nullptr;
        source->GetFactory(&raw_factory);
        com::pointer<factory> brush_factory;
        brush_factory.attach(raw_factory);
        if (brush_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return false;
        }

        progpu_native_scene_brush native{};
        linear_gradient_brush* raw_linear = nullptr;
        const com::result linear_query = source->QueryInterface(
            linear_gradient_brush_interface_id,
            reinterpret_cast<void**>(&raw_linear));
        com::pointer<linear_gradient_brush> linear;
        linear.attach(raw_linear);
        const auto linear_status = classify_resource_query(linear_query, linear.get());
        if (com::failed(linear_status)) {
            latch(linear_status);
            return false;
        }
        if (linear_status == com::ok) {
            const point_2f start = linear->GetStartPoint();
            const point_2f end = linear->GetEndPoint();
            const float opacity = linear->GetOpacity();
            if (!valid_point(start) || !valid_point(end) ||
                !valid_opacity(opacity)) {
                latch(com::invalid_argument);
                return false;
            }
            gradient_stop_collection* raw_collection = nullptr;
            linear->GetGradientStopCollection(&raw_collection);
            com::pointer<gradient_stop_collection> collection;
            collection.attach(raw_collection);
            native.type = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT;
            native.opacity = opacity;
            native.start_point = {start.x, start.y};
            native.end_point = {end.x, end.y};
            if (!translate_gradient_brush(
                    linear.get(), collection.get(), native, stops)) {
                return false;
            }
        } else {
            radial_gradient_brush* raw_radial = nullptr;
            const com::result radial_query = source->QueryInterface(
                radial_gradient_brush_interface_id,
                reinterpret_cast<void**>(&raw_radial));
            com::pointer<radial_gradient_brush> radial;
            radial.attach(raw_radial);
            const auto radial_status = classify_resource_query(radial_query, radial.get());
            if (com::failed(radial_status)) {
                latch(radial_status);
                return false;
            }
            if (radial_status == com::ok) {
                const point_2f center = radial->GetCenter();
                const point_2f offset = radial->GetGradientOriginOffset();
                const point_2f origin{
                    center.x + offset.x,
                    center.y + offset.y};
                const float radius_x = radial->GetRadiusX();
                const float radius_y = radial->GetRadiusY();
                const float opacity = radial->GetOpacity();
                if (!valid_point(center) || !valid_point(offset) ||
                    !valid_point(origin) || !std::isfinite(radius_x) ||
                    !std::isfinite(radius_y) || radius_x < 0.0F ||
                    radius_y < 0.0F ||
                    (radius_x == 0.0F && radius_y == 0.0F) ||
                    !valid_opacity(opacity)) {
                    latch(com::invalid_argument);
                    return false;
                }
                gradient_stop_collection* raw_collection = nullptr;
                radial->GetGradientStopCollection(&raw_collection);
                com::pointer<gradient_stop_collection> collection;
                collection.attach(raw_collection);
                native.type = PROGPU_NATIVE_SCENE_BRUSH_RADIAL_GRADIENT;
                native.opacity = opacity;
                native.start_point = {origin.x, origin.y};
                native.center = {center.x, center.y};
                native.radius = radius_x;
                native.radius_y = radius_y;
                if (!translate_gradient_brush(
                        radial.get(), collection.get(), native, stops)) {
                    return false;
                }
            } else {
                solid_color_brush* raw_solid = nullptr;
                const com::result solid_query = source->QueryInterface(
                    solid_color_brush_interface_id,
                    reinterpret_cast<void**>(&raw_solid));
                com::pointer<solid_color_brush> solid;
                solid.attach(raw_solid);
                const auto solid_status = classify_resource_query(solid_query, solid.get());
                if (solid_status != com::ok) {
                    latch(solid_status == com::false_result ? not_implemented : solid_status);
                    return false;
                }
                const color_f color = solid->GetColor();
                const float opacity = solid->GetOpacity();
                if (!valid_color(color) || !valid_opacity(opacity)) {
                    latch(com::invalid_argument);
                    return false;
                }
                native.type = PROGPU_NATIVE_SCENE_BRUSH_SOLID;
                native.opacity = opacity;
                native.colors[0] = {
                    color.red, color.green, color.blue, color.alpha};
                native.coordinate_transform0[0] = 1.0F;
                native.coordinate_transform1[1] = 1.0F;
            }
        }

        mask.struct_size = sizeof(mask);
        mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH;
        mask.gradient_stop_count = static_cast<std::uint32_t>(stops.size());
        mask.bounds = {
            content_bounds.left,
            content_bounds.top,
            content_bounds.right - content_bounds.left,
            content_bounds.bottom - content_bounds.top};
        mask.transform = native_transform();
        mask.opacity = 1.0F;
        mask.brush = native;
        return true;
    }

    [[nodiscard]] bitmap_brush_draw_result add_bitmap_opacity_layer_mask(
        brush* source,
        const rectangle_f& content_bounds,
        std::uint32_t& resource_index,
        bool& empty,
        std::span<const progpu_native_scene_clip_path> paths = {},
        std::span<const progpu_native_path_segment> segments = {}) noexcept
    {
        if (source == nullptr) return bitmap_brush_draw_result::not_bitmap;
        scene_bitmap_brush_native* raw_native = nullptr;
        const com::result query = source->QueryInterface(scene_bitmap_brush_native_interface_id,
            reinterpret_cast<void**>(&raw_native));
        com::pointer<scene_bitmap_brush_native> native;
        native.attach(raw_native);
        const auto query_status = classify_resource_query(query, native.get());
        if (query_status == com::false_result) return bitmap_brush_draw_result::not_bitmap;
        if (com::failed(query_status)) {
            latch(query_status);
            return bitmap_brush_draw_result::failed;
        }
        factory* raw_factory = nullptr;
        source->GetFactory(&raw_factory);
        com::pointer<factory> source_factory;
        source_factory.attach(raw_factory);
        if (source_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return bitmap_brush_draw_result::failed;
        }
        if (!valid_rectangle(content_bounds)) {
            latch(com::invalid_argument);
            return bitmap_brush_draw_result::failed;
        }
        empty = content_bounds.left == content_bounds.right || content_bounds.top == content_bounds.bottom;
        if (empty) return bitmap_brush_draw_result::drawn;
        try {
            // Algorithm: encode one bitmap-brush draw in a retained picture and
            // consume its alpha as a mask, optionally intersected with geometry.
            // Time/space: O(B + S) serialized bitmap bytes B and clip segments S;
            // external images retain their existing zero-copy import contract.
            // GPU execution uses existing image/picture-mask pipelines, no CPU pixels.
            semantic_scene_builder picture_scene(builder_.scene_id(), builder_.generation());
            if (!draw_bitmap_brush_image(native.get(), PROGPU_NATIVE_SCENE_NO_INDEX,
                    content_bounds, &picture_scene)) return bitmap_brush_draw_result::failed;
            std::vector<std::byte> stream;
            if (!picture_scene.build(stream)) {
                latch(picture_scene.last_error() == scene_build_error::out_of_memory
                    ? com::out_of_memory : failure);
                return bitmap_brush_draw_result::failed;
            }
            progpu_native_scene_layer_picture_mask mask{};
            mask.struct_size = sizeof(mask);
            mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE;
            mask.bounds = transformed_bounds(content_bounds);
            mask.transform = {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
            mask.opacity = 1.0F;
            if (stream.size() > std::numeric_limits<std::uint32_t>::max()) {
                latch(com::out_of_memory);
                return bitmap_brush_draw_result::failed;
            }
            mask.stream_size = static_cast<std::uint32_t>(stream.size());
            if (com::failed(failure_)) return bitmap_brush_draw_result::failed;
            const bool added = paths.empty()
                ? builder_.add_picture_mask(mask, stream, resource_index)
                : builder_.add_composite_mask({}, {}, {},
                    std::span<const progpu_native_scene_layer_picture_mask>(&mask, 1U),
                    stream, paths, segments, {}, {}, 1.0F, resource_index);
            if (!added) {
                latch(builder_failure());
                return bitmap_brush_draw_result::failed;
            }
            return bitmap_brush_draw_result::drawn;
        } catch (const std::bad_alloc&) {
            latch(com::out_of_memory);
        } catch (...) {
            latch(failure);
        }
        return bitmap_brush_draw_result::failed;
    }

    [[nodiscard]] bool add_opacity_brush_layer_mask(
        brush* source,
        const rectangle_f& content_bounds,
        std::uint32_t& resource_index,
        bool& empty) noexcept
    {
        resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        const auto bitmap_result = add_bitmap_opacity_layer_mask(
            source, content_bounds, resource_index, empty);
        if (bitmap_result != bitmap_brush_draw_result::not_bitmap)
            return bitmap_result == bitmap_brush_draw_result::drawn;
        progpu_native_scene_layer_brush_mask mask{};
        std::vector<progpu_native_scene_gradient_stop> stops;
        if (!translate_opacity_brush_layer_mask(
                source, content_bounds, mask, stops, empty)) {
            return false;
        }
        if (empty) {
            return true;
        }
        if (!builder_.add_brush_mask(mask, stops, resource_index)) {
            latch(builder_failure());
            return false;
        }
        return true;
    }

    [[nodiscard]] bool add_geometric_layer_mask(
        geometry* geometry_value,
        const matrix_3x2_f& mask_transform,
        antialias_mode mask_antialias,
        brush* opacity_brush,
        const rectangle_f& content_bounds,
        std::uint32_t& resource_index,
        progpu_native_image_rect& target_bounds,
        bool& empty) noexcept
    {
        resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        target_bounds = {};
        empty = false;
        if (geometry_value == nullptr ||
            !core::valid_transform(&mask_transform)) {
            latch(com::invalid_argument);
            return false;
        }
        factory* raw_factory = nullptr;
        geometry_value->GetFactory(&raw_factory);
        com::pointer<factory> geometry_factory;
        geometry_factory.attach(raw_factory);
        if (geometry_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return false;
        }
        auto* raw_sink = new (std::nothrow) portable_scene_path_sink();
        if (raw_sink == nullptr) {
            latch(com::out_of_memory);
            return false;
        }
        com::pointer<portable_scene_path_sink> sink;
        sink.attach(raw_sink);
        com::result result = geometry_value->Simplify(
            geometry_simplification_option::cubics_and_lines,
            nullptr,
            core::default_flattening_tolerance,
            sink.get());
        const com::result close_result = sink->Close();
        if (com::succeeded(result)) {
            result = close_result;
        }
        if (com::failed(result)) {
            latch(result);
            return false;
        }
        const auto segments = sink->segments();
        if (segments.empty()) {
            empty = true;
            return true;
        }
        rectangle_f local_bounds{};
        result = geometry_value->GetBounds(nullptr, &local_bounds);
        const matrix_3x2_f target_transform = compose_transform(
            mask_transform, transform_);
        rectangle_f transformed_mask_bounds{};
        if (com::succeeded(result) &&
            core::valid_transform(&target_transform)) {
            result = geometry_value->GetBounds(
                &target_transform, &transformed_mask_bounds);
        }
        if (com::failed(result) || !valid_rectangle(local_bounds) ||
            !valid_rectangle(transformed_mask_bounds)) {
            latch(com::failed(result) ? result : com::invalid_argument);
            return false;
        }
        if (local_bounds.right == local_bounds.left ||
            local_bounds.bottom == local_bounds.top ||
            transformed_mask_bounds.right == transformed_mask_bounds.left ||
            transformed_mask_bounds.bottom == transformed_mask_bounds.top) {
            empty = true;
            return true;
        }
        const progpu_native_scene_clip_path path{
            0U,
            segments.size(),
            0U,
            0U,
            local_bounds.left,
            local_bounds.top,
            local_bounds.right,
            local_bounds.bottom,
            {
                target_transform.m11,
                target_transform.m12,
                target_transform.m21,
                target_transform.m22,
                target_transform.m31,
                target_transform.m32},
            sink->native_fill_rule(),
            mask_antialias == antialias_mode::aliased ? 1U : 8U,
            PROGPU_NATIVE_CLIP_INTERSECT,
            0U};
        if (opacity_brush != nullptr) {
            const auto bitmap_opacity = add_bitmap_opacity_layer_mask(opacity_brush,
                content_bounds, resource_index, empty,
                std::span<const progpu_native_scene_clip_path>(&path, 1U), segments);
            if (bitmap_opacity != bitmap_brush_draw_result::not_bitmap) {
                target_bounds = {transformed_mask_bounds.left, transformed_mask_bounds.top,
                    transformed_mask_bounds.right - transformed_mask_bounds.left,
                    transformed_mask_bounds.bottom - transformed_mask_bounds.top};
                return bitmap_opacity == bitmap_brush_draw_result::drawn;
            }
        }
        if (opacity_brush == nullptr) {
            if (!builder_.add_vector_clip_mask(
                    std::span<const progpu_native_scene_clip_path>(
                        &path, 1U),
                    segments,
                    1.0F,
                    resource_index)) {
                latch(builder_failure());
                return false;
            }
        } else {
            progpu_native_scene_layer_brush_mask brush_mask{};
            std::vector<progpu_native_scene_gradient_stop> stops;
            bool empty_brush = false;
            if (!translate_opacity_brush_layer_mask(
                    opacity_brush,
                    content_bounds,
                    brush_mask,
                    stops,
                    empty_brush)) {
                return false;
            }
            if (empty_brush) {
                empty = true;
                return true;
            }
            if (!builder_.add_composite_mask(
                    std::span<const progpu_native_scene_layer_brush_mask>(
                        &brush_mask, 1U),
                    {},
                    {},
                    {},
                    {},
                    std::span<const progpu_native_scene_clip_path>(
                        &path, 1U),
                    segments,
                    {},
                    stops,
                    1.0F,
                    resource_index)) {
                latch(builder_failure());
                return false;
            }
        }
        target_bounds = {
            transformed_mask_bounds.left,
            transformed_mask_bounds.top,
            transformed_mask_bounds.right - transformed_mask_bounds.left,
            transformed_mask_bounds.bottom - transformed_mask_bounds.top};
        return true;
    }

    void draw_filled_geometry(
        geometry* geometry_value,
        brush* brush_value,
        brush* opacity_brush,
        std::uint32_t sample_grid = 0U,
        std::uint64_t glyph_capture_id = 0U,
        const progpu_native_scene_source_coverage_frame* source_frame = nullptr) noexcept
    {
        const std::lock_guard lock(mutex_);
        if (glyph_capture_id != 0U) {
            if (!glyph_capture_active_ || glyph_capture_id_ != glyph_capture_id) {
                latch(wrong_state);
                return;
            }
            // Consume the original generation/scope lease under this same lock.
            // No mutation can slip between callback completion and publication.
            glyph_capture_active_ = false;
        }
        if (!can_draw()) {
            return;
        }
        // Algorithm: inherit geometry raster state only for ordinary draws;
        // glyph callers pass their independent text coverage grid explicitly.
        // Time/space: O(1). Existing path/bitmap coverage consumes the same grid.
        if (sample_grid == 0U) {
            sample_grid = antialias_mode_ == antialias_mode::aliased ? 1U : 8U;
        }
        if (geometry_value == nullptr || brush_value == nullptr ||
            (sample_grid != 1U && sample_grid != 8U)) {
            latch(com::invalid_argument);
            return;
        }
        factory* raw_factory = nullptr;
        geometry_value->GetFactory(&raw_factory);
        com::pointer<factory> geometry_factory;
        geometry_factory.attach(raw_factory);
        if (geometry_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return;
        }
        raw_factory = nullptr;
        brush_value->GetFactory(&raw_factory);
        com::pointer<factory> brush_factory;
        brush_factory.attach(raw_factory);
        if (brush_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return;
        }
        auto* raw_sink = new (std::nothrow) portable_scene_path_sink();
        if (raw_sink == nullptr) {
            latch(com::out_of_memory);
            return;
        }
        com::pointer<portable_scene_path_sink> sink;
        sink.attach(raw_sink);
        com::result result = geometry_value->Simplify(
            geometry_simplification_option::cubics_and_lines,
            nullptr,
            core::default_flattening_tolerance,
            sink.get());
        const com::result close_result = sink->Close();
        if (com::succeeded(result)) {
            result = close_result;
        }
        if (com::failed(result)) {
            latch(result);
            return;
        }
        const auto segments = sink->segments();
        if (segments.empty()) {
            return;
        }
        rectangle_f local_bounds{};
        rectangle_f target_bounds{};
        result = geometry_value->GetBounds(nullptr, &local_bounds);
        if (com::succeeded(result)) {
            result = geometry_value->GetBounds(&transform_, &target_bounds);
        }
        if (com::failed(result) || !valid_rectangle(local_bounds) ||
            !valid_rectangle(target_bounds)) {
            latch(com::failed(result) ? result : com::invalid_argument);
            return;
        }
        if (local_bounds.right == local_bounds.left ||
            local_bounds.bottom == local_bounds.top ||
            target_bounds.right == target_bounds.left ||
            target_bounds.bottom == target_bounds.top) {
            return;
        }

        const bitmap_brush_draw_result bitmap_result =
            draw_bitmap_brush_path(
                brush_value,
                opacity_brush,
                segments,
                sink->native_fill_rule(),
                local_bounds,
                sample_grid);
        if (bitmap_result != bitmap_brush_draw_result::not_bitmap) {
            return;
        }

        std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!add_brush(brush_value, brush_index)) {
            return;
        }
        std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (opacity_brush != nullptr) {
            std::uint32_t mask_resource_index =
                PROGPU_NATIVE_SCENE_NO_INDEX;
            bool empty = false;
            if (!add_opacity_brush_layer_mask(
                    opacity_brush,
                    local_bounds,
                    mask_resource_index,
                    empty)) {
                return;
            }
            if (empty) {
                return;
            }
            auto state = semantic_scene_builder::identity_state();
            state.flags = PROGPU_NATIVE_SCENE_STATE_MASK;
            state.mask_resource_index = mask_resource_index;
            if (!builder_.add_state(state, state_index)) {
                latch(builder_failure());
                return;
            }
        }
        if (source_frame != nullptr && sample_grid == 8U) {
            direct2d::prepared_original_path_coverage coverage;
            result = direct2d::prepare_original_path_coverage(segments,transform_,*source_frame,sink->native_fill_rule(),coverage);
            if (com::failed(result)) { latch(result); return; }
            if (result == com::ok) {
                const progpu_native_image_rect bounds{target_bounds.left,target_bounds.top,
                    target_bounds.right-target_bounds.left,target_bounds.bottom-target_bounds.top};
                if (!builder_.draw_source_paths({&coverage.path,1U},coverage.segments,{&brush_index,1U},bounds,*source_frame,state_index)) {
                    latch(builder_failure()); return;
                }
                ++draw_count_; return;
            }
        }
        // Paths and gradient paint already use target-DIP coordinates. Project
        // the private geometry snapshot before rasterization while retaining the
        // original draw/brush mapping for paint and opacity masks. Bitmap masks
        // above keep their separate representation. Exact singular mappings
        // retain their original rejection path; no identity inverse is invented.
        auto path_transform = native_transform();
        auto path_bounds = local_bounds;
        const double determinant = static_cast<double>(transform_.m11) * transform_.m22 -
            static_cast<double>(transform_.m12) * transform_.m21;
        if (determinant != 0.0 && (transform_.m11 != 1.F || transform_.m12 != 0.F ||
            transform_.m21 != 0.F || transform_.m22 != 1.F || transform_.m31 != 0.F || transform_.m32 != 0.F)) {
            if (!sink->project_to_target(transform_)) { latch(com::invalid_argument); return; }
            path_transform = {1, 0, 0, 1, 0, 0};
            path_bounds = target_bounds;
        }
        const progpu_native_scene_path_fill path{
            0U,
            segments.size(),
            0U,
            0U,
            path_bounds.left,
            path_bounds.top,
            path_bounds.right,
            path_bounds.bottom,
            {1.0F, 1.0F, 1.0F, 1.0F},
            path_transform,
            sink->native_fill_rule(),
            sample_grid};
        const progpu_native_image_rect bounds{
            target_bounds.left,
            target_bounds.top,
            target_bounds.right - target_bounds.left,
            target_bounds.bottom - target_bounds.top};
        if (!builder_.draw_paths(
                std::span<const progpu_native_scene_path_fill>(&path, 1U),
                segments,
                std::span<const std::uint32_t>(&brush_index, 1U),
                bounds,
                state_index)) {
            latch(builder_failure());
            return;
        }
        ++draw_count_;
    }

    struct stroke_style_snapshot final {
        stroke_transform_type transform_type = stroke_transform_type::normal;
        cap_style start_cap = cap_style::flat;
        cap_style end_cap = cap_style::flat;
        cap_style dash_cap = cap_style::flat;
        line_join join = line_join::miter;
        float miter_limit = 10.0F;
        double dash_offset{};
        std::vector<double> dash_intervals;
    };

    [[nodiscard]] static com::result read_stroke_style(
        stroke_style* source,
        stroke_style_snapshot& result) noexcept
    {
        result = {};
        if (source == nullptr) {
            return com::ok;
        }
        com::pointer<stroke_style1> extended;
        const com::result query = source->QueryInterface(
            stroke_style1_interface_id, reinterpret_cast<void**>(extended.put()));
        if (com::succeeded(query)) {
            if (!extended) {
                return failure;
            }
            result.transform_type = extended->GetStrokeTransformType();
        } else if (query != com::no_interface) {
            return query;
        }
        result.start_cap = source->GetStartCap();
        result.end_cap = source->GetEndCap();
        result.dash_cap = source->GetDashCap();
        result.join = source->GetLineJoin();
        result.miter_limit = source->GetMiterLimit();
        result.dash_offset = source->GetDashOffset();
        const dash_style dash = source->GetDashStyle();
        if (result.transform_type > stroke_transform_type::hairline ||
            result.start_cap > cap_style::triangle ||
            result.end_cap > cap_style::triangle ||
            result.dash_cap > cap_style::triangle ||
            result.join > line_join::miter_or_bevel ||
            !std::isfinite(result.miter_limit) ||
            result.miter_limit <= 0.0F ||
            !std::isfinite(result.dash_offset) ||
            dash > dash_style::custom) {
            return com::invalid_argument;
        }
        try {
            switch (dash) {
            case dash_style::solid:
                break;
            case dash_style::dash:
                result.dash_intervals = {2.0, 2.0};
                break;
            case dash_style::dot:
                result.dash_intervals = {0.0, 2.0};
                break;
            case dash_style::dash_dot:
                result.dash_intervals = {2.0, 2.0, 0.0, 2.0};
                break;
            case dash_style::dash_dot_dot:
                result.dash_intervals = {
                    2.0, 2.0, 0.0, 2.0, 0.0, 2.0};
                break;
            case dash_style::custom: {
                constexpr std::uint32_t maximum_dash_count = 1U << 20U;
                const std::uint32_t count = source->GetDashesCount();
                if (count == 0U || count > maximum_dash_count) {
                    return com::invalid_argument;
                }
                std::vector<float> dashes(count);
                source->GetDashes(dashes.data(), count);
                result.dash_intervals.reserve(count);
                bool has_positive = false;
                for (const float value : dashes) {
                    if (!std::isfinite(value) || value < 0.0F) {
                        return com::invalid_argument;
                    }
                    has_positive = has_positive || value > 0.0F;
                    result.dash_intervals.push_back(value);
                }
                if (!has_positive) {
                    return com::invalid_argument;
                }
                break;
            }
            }
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        } catch (...) {
            return failure;
        }
        return com::ok;
    }

    void latch_draw_failure(com::result result) noexcept
    {
        const std::lock_guard lock(mutex_);
        if (can_draw()) {
            latch(result);
        }
    }

    void draw_styled_line(
        point_2f point0,
        point_2f point1,
        brush* brush_value,
        float stroke_width,
        stroke_style* style) noexcept
    {
        if (!valid_point(point0) || !valid_point(point1) ||
            !std::isfinite(stroke_width) || stroke_width < 0.0F) {
            latch_draw_failure(com::invalid_argument);
            return;
        }
        path_geometry* raw_path = nullptr;
        com::result result = owner_->CreatePathGeometry(&raw_path);
        com::pointer<path_geometry> path;
        path.attach(raw_path);
        if (com::failed(result)) {
            latch_draw_failure(result);
            return;
        }
        geometry_sink* raw_sink = nullptr;
        result = path->Open(&raw_sink);
        com::pointer<geometry_sink> sink;
        sink.attach(raw_sink);
        if (com::failed(result)) {
            latch_draw_failure(result);
            return;
        }
        sink->BeginFigure(point0, figure_begin::hollow);
        sink->AddLine(point1);
        sink->EndFigure(figure_end::open);
        result = sink->Close();
        if (com::failed(result)) {
            latch_draw_failure(result);
            return;
        }
        draw_stroked_geometry(
            static_cast<geometry*>(path.get()),
            brush_value,
            stroke_width,
            style);
    }

    template<typename Geometry, typename Description, typename Create>
    void draw_geometry_shape(
        const Description* description,
        brush* brush_value,
        float stroke_width,
        stroke_style* style,
        bool fill,
        Create create) noexcept
    {
        Geometry* raw_geometry = nullptr;
        const com::result result =
            (owner_.get()->*create)(description, &raw_geometry);
        com::pointer<Geometry> geometry_value;
        geometry_value.attach(raw_geometry);
        if (com::failed(result)) {
            latch_draw_failure(result);
            return;
        }
        if (fill) {
            draw_filled_geometry(
                static_cast<geometry*>(geometry_value.get()),
                brush_value,
                nullptr);
        } else {
            draw_stroked_geometry(
                static_cast<geometry*>(geometry_value.get()),
                brush_value,
                stroke_width,
                style);
        }
    }

    void draw_stroked_geometry(
        geometry* geometry_value,
        brush* brush_value,
        float stroke_width,
        stroke_style* style_value) noexcept
    {
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (geometry_value == nullptr || brush_value == nullptr ||
            !std::isfinite(stroke_width) || stroke_width < 0.0F) {
            latch(com::invalid_argument);
            return;
        }
        const auto same_factory = [&](resource* value) {
            factory* raw_factory = nullptr;
            value->GetFactory(&raw_factory);
            com::pointer<factory> value_factory;
            value_factory.attach(raw_factory);
            return value_factory.get() == owner_.get();
        };
        if (!same_factory(geometry_value) || !same_factory(brush_value) ||
            (style_value != nullptr && !same_factory(style_value))) {
            latch(wrong_factory);
            return;
        }
        stroke_style_snapshot style{};
        com::result result = read_stroke_style(style_value, style);
        if (com::failed(result)) {
            latch(result);
            return;
        }
        if (stroke_width == 0.0F &&
            style.transform_type != stroke_transform_type::hairline) {
            return;
        }
        if (style.transform_type == stroke_transform_type::hairline) {
            if (dpi_x_ != dpi_y_) {
                latch(not_implemented);
                return;
            }
            core::scale_hairline_dashes(style.dash_intervals, style.dash_offset, dpi_x_);
        }

        auto* raw_sink = new (std::nothrow) portable_scene_stroke_sink();
        if (raw_sink == nullptr) {
            latch(com::out_of_memory);
            return;
        }
        com::pointer<portable_scene_stroke_sink> sink;
        sink.attach(raw_sink);
        result = geometry_value->Simplify(
            geometry_simplification_option::cubics_and_lines,
            nullptr,
            core::default_flattening_tolerance,
            sink.get());
        const com::result close_result = sink->Close();
        if (com::succeeded(result)) {
            result = close_result;
        }
        if (com::failed(result)) {
            latch(result);
            return;
        }

        struct stroke_run final {
            std::size_t segment_offset{};
            std::size_t segment_count{};
            std::size_t smooth_join_offset{};
            bool closed{};
            bool start_uses_dash_cap{};
            bool end_uses_dash_cap{};
        };
        try {
            std::vector<stroke_run> runs;
            std::vector<progpu_native_path_segment> run_segments;
            std::vector<std::uint8_t> run_smooth_joins;
            const auto captured_segments = sink->segments();
            const auto captured_flags = sink->segment_flags();
            if (captured_segments.size() != captured_flags.size()) {
                latch(failure);
                return;
            }
            run_segments.reserve(
                captured_segments.size() + sink->figures().size());
            run_smooth_joins.reserve(
                captured_segments.size() + sink->figures().size());
            runs.reserve(sink->figures().size());

            constexpr auto force_unstroked =
                static_cast<std::uint32_t>(path_segment::force_unstroked);
            constexpr auto force_round = static_cast<std::uint32_t>(
                path_segment::force_round_line_join);
            for (const auto& figure : sink->figures()) {
                if (figure.segment_offset > captured_segments.size() ||
                    figure.segment_count > captured_segments.size() -
                        figure.segment_offset) {
                    latch(failure);
                    return;
                }
                if (figure.segment_count == 0U) {
                    continue;
                }
                const auto figure_segments = captured_segments.subspan(
                    figure.segment_offset, figure.segment_count);
                const auto figure_flags = captured_flags.subspan(
                    figure.segment_offset, figure.segment_count);
                const auto last_point =
                    semantic_path_stroke::segment_end(figure_segments.back());
                const bool needs_closing_segment = figure.closed &&
                    (last_point.x != figure.start.x ||
                        last_point.y != figure.start.y);
                const std::size_t edge_count = figure.segment_count +
                    (needs_closing_segment ? 1U : 0U);
                const auto edge_segment = [&](std::size_t index) {
                    if (index < figure.segment_count) {
                        return figure_segments[index];
                    }
                    progpu_native_path_segment closing{};
                    closing.p0 = last_point;
                    closing.p1 = {figure.start.x, figure.start.y};
                    closing.kind = PROGPU_NATIVE_PATH_SEGMENT_LINE;
                    return closing;
                };
                const auto edge_flags = [&](std::size_t index) {
                    return index < figure.segment_count
                        ? figure_flags[index]
                        : figure.closing_flags;
                };
                const auto edge_stroked = [&](std::size_t index) {
                    return (static_cast<std::uint32_t>(edge_flags(index)) &
                        force_unstroked) == 0U;
                };
                const auto edge_round_join = [&](std::size_t index) {
                    return (static_cast<std::uint32_t>(edge_flags(index)) &
                        force_round) != 0U;
                };
                const auto append_run = [&](std::size_t first,
                                            std::size_t count,
                                            bool closed,
                                            bool start_uses_dash_cap,
                                            bool end_uses_dash_cap) {
                    if (count == 0U) {
                        return;
                    }
                    const std::size_t segment_offset = run_segments.size();
                    const std::size_t smooth_join_offset =
                        run_smooth_joins.size();
                    for (std::size_t index = 0U; index < count; ++index) {
                        run_segments.push_back(
                            edge_segment((first + index) % edge_count));
                    }
                    for (std::size_t index = 0U; index < count; ++index) {
                        const bool smooth = index + 1U < count
                            ? edge_round_join(
                                (first + index + 1U) % edge_count)
                            : closed && edge_round_join(first % edge_count);
                        run_smooth_joins.push_back(smooth ? 1U : 0U);
                    }
                    runs.push_back({
                        segment_offset,
                        count,
                        smooth_join_offset,
                        closed,
                        start_uses_dash_cap,
                        end_uses_dash_cap});
                };

                bool all_stroked = true;
                for (std::size_t index = 0U; index < edge_count; ++index) {
                    all_stroked = all_stroked && edge_stroked(index);
                }
                if (all_stroked) {
                    append_run(0U, edge_count, figure.closed, false, false);
                } else if (figure.closed) {
                    std::size_t gap = 0U;
                    while (gap < edge_count && edge_stroked(gap)) {
                        ++gap;
                    }
                    const std::size_t first_after_gap =
                        (gap + 1U) % edge_count;
                    std::size_t consumed = 0U;
                    while (consumed < edge_count) {
                        while (consumed < edge_count && !edge_stroked(
                                (first_after_gap + consumed) % edge_count)) {
                            ++consumed;
                        }
                        const std::size_t first = consumed;
                        while (consumed < edge_count && edge_stroked(
                                (first_after_gap + consumed) % edge_count)) {
                            ++consumed;
                        }
                        append_run(
                            first_after_gap + first,
                            consumed - first,
                            false,
                            true,
                            true);
                    }
                } else {
                    std::size_t index = 0U;
                    while (index < edge_count) {
                        while (index < edge_count && !edge_stroked(index)) {
                            ++index;
                        }
                        const std::size_t first = index;
                        while (index < edge_count && edge_stroked(index)) {
                            ++index;
                        }
                        append_run(
                            first,
                            index - first,
                            false,
                            first != 0U,
                            index != edge_count);
                    }
                }
            }
            if (runs.empty()) {
                return;
            }

            rectangle_f geometry_bounds{};
            result = geometry_value->GetBounds(nullptr, &geometry_bounds);
            if (com::failed(result) || !valid_rectangle(geometry_bounds)) {
                latch(com::failed(result) ? result : com::invalid_argument);
                return;
            }
            const float padding = style.transform_type == stroke_transform_type::normal
                ? stroke_width * 0.5F * std::max(1.0F, style.miter_limit)
                : 0.0F;
            rectangle_f local_bounds{
                geometry_bounds.left - padding,
                geometry_bounds.top - padding,
                geometry_bounds.right + padding,
                geometry_bounds.bottom + padding};
            progpu_native_image_rect target_bounds{};
            if (style.transform_type == stroke_transform_type::normal) {
                target_bounds = transformed_bounds(local_bounds);
            }
            if (style.transform_type != stroke_transform_type::normal) {
                result = geometry_value->GetBounds(&transform_, &geometry_bounds);
                if (com::failed(result) || !valid_rectangle(geometry_bounds)) {
                    latch(com::failed(result) ? result : com::invalid_argument);
                    return;
                }
                // Scene bounds are in target DIPs; a hairline is one physical pixel.
                const float extent = 0.5F * std::max(1.0F, style.miter_limit);
                const float pad_x = extent * (style.transform_type ==
                    stroke_transform_type::hairline ? 96.0F / dpi_x_ : stroke_width);
                const float pad_y = extent * (style.transform_type ==
                    stroke_transform_type::hairline ? 96.0F / dpi_y_ : stroke_width);
                target_bounds = {
                    geometry_bounds.left - pad_x,
                    geometry_bounds.top - pad_y,
                    geometry_bounds.right - geometry_bounds.left + pad_x * 2.0F,
                    geometry_bounds.bottom - geometry_bounds.top + pad_y * 2.0F};
            }
            if (com::failed(failure_)) {
                return;
            }

            bool bitmap_brush = false;
            scene_bitmap_brush_native* raw_bitmap_brush = nullptr;
            const com::result bitmap_query = brush_value->QueryInterface(
                scene_bitmap_brush_native_interface_id,
                reinterpret_cast<void**>(&raw_bitmap_brush));
            com::pointer<scene_bitmap_brush_native> bitmap_identity;
            bitmap_identity.attach(raw_bitmap_brush);
            const auto bitmap_status = classify_resource_query(bitmap_query, bitmap_identity.get());
            if (bitmap_status == com::ok) {
                bitmap_brush = true;
            } else if (com::failed(bitmap_status)) {
                latch(bitmap_status);
                return;
            }

            if (bitmap_brush && style.transform_type != stroke_transform_type::normal) {
                // Bitmap coverage is recorded in local coordinates. Inverse-map the
                // device-space stroke envelope, not a world-scaled local pen width.
                matrix_3x2_f inverse{};
                if (!try_invert_transform(transform_, inverse)) {
                    latch(com::invalid_argument);
                    return;
                }
                const core::rectangle_geometry envelope({
                    target_bounds.x, target_bounds.y,
                    target_bounds.x + target_bounds.width,
                    target_bounds.y + target_bounds.height});
                result = envelope.bounds(&inverse, &local_bounds);
                if (com::failed(result)) {
                    latch(result);
                    return;
                }
            }

            bool use_polyline_batch = !bitmap_brush;
            for (const auto& run : runs) {
                const auto segments = std::span(run_segments).subspan(
                    run.segment_offset, run.segment_count);
                const auto smooth_joins = std::span(run_smooth_joins).subspan(
                    run.smooth_join_offset, run.segment_count);
                use_polyline_batch = use_polyline_batch &&
                    (!run.closed || run.segment_count >= 2U) &&
                    std::all_of(
                        segments.begin(),
                        segments.end(),
                        [](const progpu_native_path_segment& segment) {
                            return segment.kind ==
                                PROGPU_NATIVE_PATH_SEGMENT_LINE;
                        }) &&
                    (style.join == line_join::round ||
                        std::none_of(
                            smooth_joins.begin(),
                            smooth_joins.end(),
                            [](std::uint8_t smooth) {
                                return smooth != 0U;
                            }));
            }

            if (use_polyline_batch) {
                std::vector<progpu_native_scene_stroke> strokes;
                std::vector<progpu_native_point> points;
                std::vector<double> doubles;
                std::vector<std::uint32_t> brush_indices;
                strokes.reserve(runs.size());
                brush_indices.reserve(runs.size());
                points.reserve(run_segments.size() + runs.size());
                if (!style.dash_intervals.empty()) {
                    doubles.reserve(style.dash_intervals.size() * runs.size());
                }
                for (const auto& run : runs) {
                    const auto segments = std::span(run_segments).subspan(
                        run.segment_offset, run.segment_count);
                    progpu_native_scene_stroke stroke{};
                    stroke.struct_size = sizeof(stroke);
                    stroke.kind = PROGPU_NATIVE_SCENE_STROKE_POLYLINE;
                    stroke.flags = run.closed
                        ? static_cast<std::uint32_t>(
                            PROGPU_NATIVE_POLYLINE_FLAG_CLOSED)
                        : 0U;
                    if (antialias_mode_ == antialias_mode::aliased) {
                        stroke.flags |= PROGPU_NATIVE_POLYLINE_FLAG_EDGE_ALIASED;
                    }
                    if (style.transform_type == stroke_transform_type::fixed) {
                        stroke.flags |= PROGPU_NATIVE_POLYLINE_FLAG_FIXED_DEVICE_STROKE;
                    } else if (style.transform_type == stroke_transform_type::hairline) {
                        stroke.flags |= PROGPU_NATIVE_POLYLINE_FLAG_HAIRLINE;
                    }
                    stroke.point_offset = points.size();
                    stroke.point_count = segments.size() +
                        (run.closed ? 0U : 1U);
                    stroke.dash_interval_offset = doubles.size();
                    stroke.dash_interval_count = style.dash_intervals.size();
                    stroke.color = {1.0F, 1.0F, 1.0F, 1.0F};
                    stroke.transform = native_transform();
                    stroke.stroke_thickness = style.transform_type ==
                        stroke_transform_type::hairline ? 0.0F : stroke_width;
                    stroke.miter_limit = std::max(1.0F, style.miter_limit);
                    stroke.dash_offset = style.dash_offset;
                    stroke.start_cap = run.start_uses_dash_cap
                        ? static_cast<std::uint32_t>(style.dash_cap)
                        : static_cast<std::uint32_t>(style.start_cap);
                    stroke.end_cap = run.end_uses_dash_cap
                        ? static_cast<std::uint32_t>(style.dash_cap)
                        : static_cast<std::uint32_t>(style.end_cap);
                    stroke.line_join = static_cast<std::uint32_t>(style.join);
                    if (style.join == line_join::miter) {
                        stroke.flags |= PROGPU_NATIVE_POLYLINE_FLAG_CLIP_MITER_AT_LIMIT;
                    }
                    stroke.dash_cap =
                        static_cast<std::uint32_t>(style.dash_cap);
                    points.push_back(segments.front().p0);
                    const std::size_t end_count = segments.size() -
                        (run.closed ? 1U : 0U);
                    for (std::size_t index = 0U; index < end_count; ++index) {
                        points.push_back(
                            semantic_path_stroke::segment_end(segments[index]));
                    }
                    doubles.insert(
                        doubles.end(),
                        style.dash_intervals.begin(),
                        style.dash_intervals.end());
                    strokes.push_back(stroke);
                    brush_indices.push_back(PROGPU_NATIVE_SCENE_NO_INDEX);
                }
                std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
                if (!add_brush(brush_value, brush_index)) {
                    return;
                }
                std::fill(
                    brush_indices.begin(), brush_indices.end(), brush_index);
                if (!builder_.draw_strokes(
                        strokes, points, doubles, brush_indices, target_bounds)) {
                    latch(builder_failure());
                    return;
                }
            } else {
                semantic_path_stroke::style semantic_style{};
                semantic_style.transform = native_transform();
                semantic_style.thickness = style.transform_type ==
                    stroke_transform_type::hairline ? 0.0F : stroke_width;
                semantic_style.miter_limit =
                    std::max(1.0F, style.miter_limit);
                semantic_style.dash_offset = style.dash_offset;
                semantic_style.dash_cap =
                    static_cast<std::uint32_t>(style.dash_cap);
                semantic_style.line_join = static_cast<std::uint32_t>(style.join);
                semantic_style.clip_miter_at_limit = style.join == line_join::miter;
                semantic_style.primitive_flags = primitive_flags();
                if (style.transform_type == stroke_transform_type::fixed) {
                    semantic_style.primitive_flags |=
                        PROGPU_NATIVE_PRIMITIVE_FLAG_FIXED_DEVICE_STROKE;
                } else if (style.transform_type == stroke_transform_type::hairline) {
                    semantic_style.primitive_flags |= PROGPU_NATIVE_PRIMITIVE_FLAG_HAIRLINE;
                }
                mil::curve_dash::run_buffer dash_scratch;
                std::vector<progpu_native_geometry_primitive> primitives;
                std::vector<std::uint32_t> brush_indices;
                primitives.reserve(
                    run_segments.size() * 2U + runs.size() * 2U);
                brush_indices.reserve(primitives.capacity());
                for (const auto& run : runs) {
                    semantic_style.start_cap = run.start_uses_dash_cap
                        ? static_cast<std::uint32_t>(style.dash_cap)
                        : static_cast<std::uint32_t>(style.start_cap);
                    semantic_style.end_cap = run.end_uses_dash_cap
                        ? static_cast<std::uint32_t>(style.dash_cap)
                        : static_cast<std::uint32_t>(style.end_cap);
                    const auto compile_result = semantic_path_stroke::compile(
                        std::span(run_segments).subspan(
                            run.segment_offset, run.segment_count),
                        std::span(run_smooth_joins).subspan(
                            run.smooth_join_offset, run.segment_count),
                        run.closed,
                        style.dash_intervals,
                        semantic_style,
                        PROGPU_NATIVE_SCENE_NO_INDEX,
                        dash_scratch,
                        primitives,
                        brush_indices);
                    if (compile_result ==
                        semantic_path_stroke::result::capacity_exceeded) {
                        latch(com::out_of_memory);
                        return;
                    }
                    if (compile_result !=
                        semantic_path_stroke::result::success) {
                        latch(failure);
                        return;
                    }
                }
                if (primitives.empty()) {
                    return;
                }
                if (bitmap_brush) {
                    const bitmap_brush_draw_result bitmap_result =
                        draw_bitmap_brush_geometry(
                            brush_value, primitives, local_bounds);
                    if (bitmap_result == bitmap_brush_draw_result::not_bitmap) {
                        latch(failure);
                    }
                    return;
                }
                std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
                if (!add_brush(brush_value, brush_index)) {
                    return;
                }
                std::fill(
                    brush_indices.begin(), brush_indices.end(), brush_index);
                if (!builder_.draw_geometry(
                        primitives, brush_indices, target_bounds)) {
                    latch(builder_failure());
                    return;
                }
            }
            ++draw_count_;
        } catch (const std::bad_alloc&) {
            latch(com::out_of_memory);
        } catch (...) {
            latch(failure);
        }
    }

    [[nodiscard]] bool set_gradient_coordinate_transform(
        brush* source,
        progpu_native_scene_brush& destination,
        bool analytic_local_coordinates) noexcept
    {
        matrix_3x2_f brush_transform{};
        source->GetTransform(&brush_transform);
        matrix_3x2_f inverse_draw{};
        matrix_3x2_f inverse_brush{};
        if (!core::valid_transform(&brush_transform) ||
            !try_invert_transform(transform_, inverse_draw) ||
            !try_invert_transform(brush_transform, inverse_brush)) {
            latch(com::invalid_argument);
            return false;
        }
        // Analytic rectangles/ellipses retain original center + local SDF
        // coordinates even when their vertices carry the draw transform.
        // Paths/geometry instead supply target coordinates. Keep the existing
        // transform validity gate in both cases; remove no native admission.
        const matrix_3x2_f coordinate = analytic_local_coordinates
            ? inverse_brush : compose_transform(inverse_draw, inverse_brush);
        if (!core::valid_transform(&coordinate)) {
            latch(com::invalid_argument);
            return false;
        }
        destination.coordinate_transform0[0] = coordinate.m11;
        destination.coordinate_transform0[1] = coordinate.m21;
        destination.coordinate_transform0[2] = coordinate.m31;
        destination.coordinate_transform1[0] = coordinate.m12;
        destination.coordinate_transform1[1] = coordinate.m22;
        destination.coordinate_transform1[2] = coordinate.m32;
        return true;
    }

    [[nodiscard]] bool translate_gradient_brush(
        brush* source,
        gradient_stop_collection* collection,
        progpu_native_scene_brush& native,
        std::vector<progpu_native_scene_gradient_stop>& native_stops,
        bool analytic_local_coordinates = false) noexcept
    {
        if (collection == nullptr) {
            latch(com::invalid_argument);
            return false;
        }
        factory* raw_factory = nullptr;
        collection->GetFactory(&raw_factory);
        com::pointer<factory> collection_factory;
        collection_factory.attach(raw_factory);
        if (collection_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return false;
        }
        const std::uint32_t stop_count = collection->GetGradientStopCount();
        if (stop_count == 0U ||
            stop_count > PROGPU_NATIVE_SCENE_MAX_GRADIENT_STOPS) {
            latch(com::invalid_argument);
            return false;
        }
        switch (collection->GetExtendMode()) {
        case extend_mode::clamp:
            native.spread_method = PROGPU_NATIVE_SCENE_GRADIENT_PAD;
            break;
        case extend_mode::wrap:
            native.spread_method = PROGPU_NATIVE_SCENE_GRADIENT_REPEAT;
            break;
        case extend_mode::mirror:
            native.spread_method = PROGPU_NATIVE_SCENE_GRADIENT_REFLECT;
            break;
        default:
            latch(com::invalid_argument);
            return false;
        }
        switch (collection->GetColorInterpolationGamma()) {
        case gamma::gamma_2_2:
            native.color_interpolation_mode =
                PROGPU_NATIVE_SCENE_GRADIENT_INTERPOLATE_SRGB;
            break;
        case gamma::gamma_1_0:
            native.color_interpolation_mode =
                PROGPU_NATIVE_SCENE_GRADIENT_INTERPOLATE_SCRGB;
            break;
        default:
            latch(com::invalid_argument);
            return false;
        }
        try {
            std::vector<gradient_stop> stops(stop_count);
            collection->GetGradientStops(stops.data(), stop_count);
            native_stops.clear();
            native_stops.reserve(stop_count);
            for (const gradient_stop& stop : stops) {
                if (!std::isfinite(stop.position) || !valid_color(stop.color)) {
                    latch(com::invalid_argument);
                    return false;
                }
                native_stops.push_back({
                    {stop.color.red, stop.color.green, stop.color.blue,
                        stop.color.alpha},
                    stop.position,
                    0U,
                    0U,
                    0U});
            }
            // The public collection retains original order/values. Only its
            // owned rendering snapshot is sorted: equal-position stops must
            // retain caller order, including the low/high sides of a hard edge.
            std::stable_sort(native_stops.begin(), native_stops.end(),
                [](const auto& left, const auto& right) { return left.offset < right.offset; });
            if (native.spread_method == PROGPU_NATIVE_SCENE_GRADIENT_PAD &&
                (native_stops.front().offset < 0.0F || native_stops.back().offset > 1.0F)) {
                native.spread_method = PROGPU_NATIVE_SCENE_GRADIENT_PAD_UNIT_INTERVAL;
            }
            native.stop_count = stop_count;
            const std::size_t inline_count = std::min<std::size_t>(
                native_stops.size(), 8U);
            for (std::size_t index = 0U; index < inline_count; ++index) {
                native.colors[index] = native_stops[index].color;
                if (index < 4U) {
                    native.offsets0[index] = native_stops[index].offset;
                } else {
                    native.offsets1[index - 4U] = native_stops[index].offset;
                }
            }
            if (!set_gradient_coordinate_transform(source, native, analytic_local_coordinates)) {
                return false;
            }
            return true;
        } catch (const std::bad_alloc&) {
            latch(com::out_of_memory);
            return false;
        } catch (...) {
            latch(failure);
            return false;
        }
    }

    [[nodiscard]] bool add_gradient_brush(
        brush* source,
        gradient_stop_collection* collection,
        progpu_native_scene_brush& native,
        std::uint32_t& brush_index,
        bool analytic_local_coordinates) noexcept
    {
        std::vector<progpu_native_scene_gradient_stop> native_stops;
        if (!translate_gradient_brush(
                source, collection, native, native_stops, analytic_local_coordinates)) {
            return false;
        }
        if (!builder_.add_brush(native, native_stops, brush_index)) {
            latch(builder_failure());
            return false;
        }
        return true;
    }

    [[nodiscard]] bool add_brush(
        brush* brush_value,
        std::uint32_t& brush_index,
        bool analytic_local_coordinates = false) noexcept
    {
        if (brush_value == nullptr) {
            latch(com::invalid_argument);
            return false;
        }
        factory* raw_factory = nullptr;
        brush_value->GetFactory(&raw_factory);
        com::pointer<factory> brush_factory;
        brush_factory.attach(raw_factory);
        if (brush_factory.get() != owner_.get()) {
            latch(wrong_factory);
            return false;
        }

        linear_gradient_brush* raw_linear = nullptr;
        const com::result linear_query = brush_value->QueryInterface(
            linear_gradient_brush_interface_id,
            reinterpret_cast<void**>(&raw_linear));
        com::pointer<linear_gradient_brush> linear;
        linear.attach(raw_linear);
        const auto linear_status = classify_resource_query(linear_query, linear.get());
        if (com::failed(linear_status)) {
            latch(linear_status);
            return false;
        }
        if (linear_status == com::ok) {
            const point_2f start = linear->GetStartPoint();
            const point_2f end = linear->GetEndPoint();
            const float opacity = linear->GetOpacity();
            if (!valid_point(start) || !valid_point(end) ||
                !valid_opacity(opacity)) {
                latch(com::invalid_argument);
                return false;
            }
            gradient_stop_collection* raw_collection = nullptr;
            linear->GetGradientStopCollection(&raw_collection);
            com::pointer<gradient_stop_collection> collection;
            collection.attach(raw_collection);
            progpu_native_scene_brush native{};
            native.type = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT;
            native.opacity = opacity;
            native.start_point = {start.x, start.y};
            native.end_point = {end.x, end.y};
            return add_gradient_brush(
                linear.get(), collection.get(), native, brush_index, analytic_local_coordinates);
        }

        radial_gradient_brush* raw_radial = nullptr;
        const com::result radial_query = brush_value->QueryInterface(
            radial_gradient_brush_interface_id,
            reinterpret_cast<void**>(&raw_radial));
        com::pointer<radial_gradient_brush> radial;
        radial.attach(raw_radial);
        const auto radial_status = classify_resource_query(radial_query, radial.get());
        if (com::failed(radial_status)) {
            latch(radial_status);
            return false;
        }
        if (radial_status == com::ok) {
            const point_2f center = radial->GetCenter();
            const point_2f offset = radial->GetGradientOriginOffset();
            const point_2f origin{center.x + offset.x, center.y + offset.y};
            const float radius_x = radial->GetRadiusX();
            const float radius_y = radial->GetRadiusY();
            const float opacity = radial->GetOpacity();
            if (!valid_point(center) || !valid_point(offset) ||
                !valid_point(origin) || !std::isfinite(radius_x) ||
                !std::isfinite(radius_y) || radius_x < 0.0F ||
                radius_y < 0.0F ||
                (radius_x == 0.0F && radius_y == 0.0F) ||
                !valid_opacity(opacity)) {
                latch(com::invalid_argument);
                return false;
            }
            gradient_stop_collection* raw_collection = nullptr;
            radial->GetGradientStopCollection(&raw_collection);
            com::pointer<gradient_stop_collection> collection;
            collection.attach(raw_collection);
            progpu_native_scene_brush native{};
            native.type = PROGPU_NATIVE_SCENE_BRUSH_RADIAL_GRADIENT;
            native.opacity = opacity;
            native.start_point = {origin.x, origin.y};
            native.center = {center.x, center.y};
            native.radius = radius_x;
            native.radius_y = radius_y;
            return add_gradient_brush(
                radial.get(), collection.get(), native, brush_index, analytic_local_coordinates);
        }

        solid_color_brush* raw_solid = nullptr;
        const com::result query = brush_value->QueryInterface(
            solid_color_brush_interface_id,
            reinterpret_cast<void**>(&raw_solid));
        com::pointer<solid_color_brush> solid;
        solid.attach(raw_solid);
        const auto solid_status = classify_resource_query(query, solid.get());
        if (solid_status != com::ok) {
            latch(solid_status == com::false_result ? not_implemented : solid_status);
            return false;
        }
        const color_f color = solid->GetColor();
        const float opacity = solid->GetOpacity();
        if (!valid_color(color) || !std::isfinite(opacity) ||
            opacity < 0.0F || opacity > 1.0F) {
            latch(com::invalid_argument);
            return false;
        }
        if (!builder_.add_solid_brush(
                {color.red, color.green, color.blue, color.alpha},
                opacity,
                brush_index)) {
            latch(builder_failure());
            return false;
        }
        return true;
    }

    [[nodiscard]] progpu_native_affine_2d native_transform() const noexcept
    {
        return {
            transform_.m11,
            transform_.m12,
            transform_.m21,
            transform_.m22,
            transform_.m31,
            transform_.m32};
    }

    [[nodiscard]] std::uint32_t primitive_flags() const noexcept
    {
        return antialias_mode_ == antialias_mode::aliased
            ? static_cast<std::uint32_t>(
                PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED)
            : 0U;
    }

    [[nodiscard]] progpu_native_image_rect transformed_bounds(
        const rectangle_f& local_bounds) noexcept
    {
        rectangle_f edges{};
        const core::rectangle_geometry bounds_geometry(local_bounds);
        if (com::failed(bounds_geometry.bounds(&transform_, &edges))) {
            latch(com::invalid_argument);
            return {};
        }
        return {
            edges.left,
            edges.top,
            edges.right - edges.left,
            edges.bottom - edges.top};
    }

    void draw_analytic_rectangle(
        const rectangle_f* rectangle,
        brush* brush_value,
        float stroke_width,
        stroke_style* style,
        bool fill) noexcept
    {
        if (!fill && style != nullptr) {
            draw_geometry_shape<rectangle_geometry>(
                rectangle,
                brush_value,
                stroke_width,
                style,
                false,
                &factory::CreateRectangleGeometry);
            return;
        }
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (brush_value == nullptr || rectangle == nullptr || !valid_rectangle(*rectangle) ||
            !std::isfinite(stroke_width) || stroke_width < 0.0F) {
            latch(com::invalid_argument);
            return;
        }
        if (!fill && stroke_width == 0.0F) {
            ++draw_count_;
            return;
        }
        progpu_native_analytic_primitive primitive{};
        primitive.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
        primitive.flags = primitive_flags();
        primitive.x = rectangle->left;
        primitive.y = rectangle->top;
        primitive.width = rectangle->right - rectangle->left;
        primitive.height = rectangle->bottom - rectangle->top;
        primitive.stroke_thickness = stroke_width;
        primitive.color = {1.0F, 1.0F, 1.0F, 1.0F};
        primitive.transform = native_transform();
        const float radius = stroke_width * 0.5F;
        const rectangle_f local_bounds{
            rectangle->left - radius,
            rectangle->top - radius,
            rectangle->right + radius,
            rectangle->bottom + radius};
        std::array<progpu_native_geometry_primitive, 4U> mask_primitives{};
        std::size_t mask_primitive_count = fill ? 1U : 4U;
        if (fill) {
            auto& mask = mask_primitives[0];
            mask.kind = PROGPU_NATIVE_GEOMETRY_QUADRILATERAL;
            mask.flags = primitive_flags();
            mask.p0 = {rectangle->left, rectangle->top};
            mask.p1 = {rectangle->right, rectangle->top};
            mask.p2 = {rectangle->right, rectangle->bottom};
            mask.p3 = {rectangle->left, rectangle->bottom};
            mask.color = {1.0F, 1.0F, 1.0F, 1.0F};
            mask.transform = native_transform();
        } else {
            constexpr std::array<std::array<std::size_t, 2U>, 4U> edges{{
                {0U, 1U}, {1U, 2U}, {2U, 3U}, {3U, 0U}}};
            const std::array points{
                progpu_native_point{rectangle->left, rectangle->top},
                progpu_native_point{rectangle->right, rectangle->top},
                progpu_native_point{rectangle->right, rectangle->bottom},
                progpu_native_point{rectangle->left, rectangle->bottom}};
            for (std::size_t index = 0U; index < edges.size(); ++index) {
                auto& mask = mask_primitives[index];
                mask.kind = PROGPU_NATIVE_GEOMETRY_LINE;
                mask.flags = primitive_flags();
                mask.p0 = points[edges[index][0]];
                mask.p1 = points[edges[index][1]];
                mask.stroke_thickness = stroke_width;
                mask.color = {1.0F, 1.0F, 1.0F, 1.0F};
                mask.transform = native_transform();
            }
        }
        const bitmap_brush_draw_result bitmap_result =
            draw_bitmap_brush_geometry(
                brush_value,
                std::span<const progpu_native_geometry_primitive>(
                    mask_primitives.data(), mask_primitive_count),
                local_bounds);
        if (bitmap_result != bitmap_brush_draw_result::not_bitmap) {
            return;
        }
        std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!add_brush(brush_value, brush_index, true)) {
            return;
        }
        const progpu_native_image_rect bounds = transformed_bounds(local_bounds);
        if (com::failed(failure_)) {
            return;
        }
        if (!builder_.draw_analytic(
                std::span<const progpu_native_analytic_primitive>(
                    &primitive, 1U),
                std::span<const std::uint32_t>(&brush_index, 1U),
                bounds)) {
            latch(builder_failure());
            return;
        }
        ++draw_count_;
    }

    void draw_rounded_rectangle(
        const rounded_rectangle* rectangle,
        brush* brush_value,
        float stroke_width,
        stroke_style* style,
        bool fill) noexcept
    {
        if (!fill && style != nullptr) {
            draw_geometry_shape<rounded_rectangle_geometry>(
                rectangle,
                brush_value,
                stroke_width,
                style,
                false,
                &factory::CreateRoundedRectangleGeometry);
            return;
        }
        if (rectangle == nullptr || !std::isfinite(rectangle->radius_x) ||
            !std::isfinite(rectangle->radius_y) ||
            rectangle->radius_x < 0.0F || rectangle->radius_y < 0.0F) {
            const std::lock_guard lock(mutex_);
            if (can_draw()) {
                latch(com::invalid_argument);
            }
            return;
        }
        if (rectangle->radius_x != rectangle->radius_y) {
            draw_geometry_shape<rounded_rectangle_geometry>(
                rectangle,
                brush_value,
                stroke_width,
                nullptr,
                fill,
                &factory::CreateRoundedRectangleGeometry);
            return;
        }
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (brush_value == nullptr || !valid_rectangle(rectangle->rectangle) ||
            !std::isfinite(stroke_width) || stroke_width < 0.0F) {
            latch(com::invalid_argument);
            return;
        }
        if (!fill && stroke_width == 0.0F) {
            ++draw_count_;
            return;
        }
        progpu_native_analytic_primitive primitive{};
        primitive.kind = PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE;
        primitive.flags = primitive_flags();
        primitive.x = rectangle->rectangle.left;
        primitive.y = rectangle->rectangle.top;
        primitive.width = rectangle->rectangle.right - rectangle->rectangle.left;
        primitive.height = rectangle->rectangle.bottom - rectangle->rectangle.top;
        primitive.corner_radius = rectangle->radius_x;
        primitive.stroke_thickness = stroke_width;
        primitive.color = {1.0F, 1.0F, 1.0F, 1.0F};
        primitive.transform = native_transform();
        const float radius = stroke_width * 0.5F;
        const rectangle_f local_bounds{
            rectangle->rectangle.left - radius,
            rectangle->rectangle.top - radius,
            rectangle->rectangle.right + radius,
            rectangle->rectangle.bottom + radius};
        bitmap_brush_draw_result bitmap_result =
            bitmap_brush_draw_result::not_bitmap;
        if (fill) {
            bitmap_result = draw_bitmap_brush_analytic_mask(
                brush_value,
                rectangle->rectangle,
                rectangle->radius_x,
                rectangle->radius_y);
        } else {
            std::array<progpu_native_geometry_primitive, 8U>
                mask_primitives{};
            std::size_t mask_count = 0U;
            const float width = rectangle->rectangle.right -
                rectangle->rectangle.left;
            const float height = rectangle->rectangle.bottom -
                rectangle->rectangle.top;
            const float radius_x = std::min(
                rectangle->radius_x, width * 0.5F);
            const float radius_y = std::min(
                rectangle->radius_y, height * 0.5F);
            const auto append_line = [&](point_2f start, point_2f end) {
                if (start.x == end.x && start.y == end.y) {
                    return;
                }
                auto& mask = mask_primitives[mask_count++];
                mask.kind = PROGPU_NATIVE_GEOMETRY_LINE;
                mask.flags = primitive_flags();
                mask.p0 = {start.x, start.y};
                mask.p1 = {end.x, end.y};
                mask.stroke_thickness = stroke_width;
                mask.color = {1.0F, 1.0F, 1.0F, 1.0F};
                mask.transform = native_transform();
            };
            append_line(
                {rectangle->rectangle.left + radius_x,
                    rectangle->rectangle.top},
                {rectangle->rectangle.right - radius_x,
                    rectangle->rectangle.top});
            append_line(
                {rectangle->rectangle.right,
                    rectangle->rectangle.top + radius_y},
                {rectangle->rectangle.right,
                    rectangle->rectangle.bottom - radius_y});
            append_line(
                {rectangle->rectangle.right - radius_x,
                    rectangle->rectangle.bottom},
                {rectangle->rectangle.left + radius_x,
                    rectangle->rectangle.bottom});
            append_line(
                {rectangle->rectangle.left,
                    rectangle->rectangle.bottom - radius_y},
                {rectangle->rectangle.left,
                    rectangle->rectangle.top + radius_y});
            if (radius_x > 0.0F && radius_y > 0.0F) {
                constexpr std::array<float, 4U> starts{
                    -std::numbers::pi_v<float> * 0.5F,
                    0.0F,
                    std::numbers::pi_v<float> * 0.5F,
                    std::numbers::pi_v<float>};
                const std::array centers{
                    point_2f{
                        rectangle->rectangle.right - radius_x,
                        rectangle->rectangle.top + radius_y},
                    point_2f{
                        rectangle->rectangle.right - radius_x,
                        rectangle->rectangle.bottom - radius_y},
                    point_2f{
                        rectangle->rectangle.left + radius_x,
                        rectangle->rectangle.bottom - radius_y},
                    point_2f{
                        rectangle->rectangle.left + radius_x,
                        rectangle->rectangle.top + radius_y}};
                for (std::size_t index = 0U; index < centers.size(); ++index) {
                    auto& mask = mask_primitives[mask_count++];
                    mask.kind = PROGPU_NATIVE_GEOMETRY_ARC;
                    mask.flags = primitive_flags();
                    mask.p0 = {centers[index].x, centers[index].y};
                    mask.p1 = {radius_x, 0.0F};
                    mask.p2 = {0.0F, radius_y};
                    mask.p3 = {
                        starts[index],
                        std::numbers::pi_v<float> * 0.5F};
                    mask.stroke_thickness = stroke_width;
                    mask.color = {1.0F, 1.0F, 1.0F, 1.0F};
                    mask.transform = native_transform();
                }
            }
            bitmap_result = draw_bitmap_brush_geometry(
                brush_value,
                std::span<const progpu_native_geometry_primitive>(
                    mask_primitives.data(), mask_count),
                local_bounds);
        }
        if (bitmap_result != bitmap_brush_draw_result::not_bitmap) {
            return;
        }
        std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!add_brush(brush_value, brush_index, true)) {
            return;
        }
        const progpu_native_image_rect bounds = transformed_bounds(local_bounds);
        if (com::failed(failure_)) {
            return;
        }
        if (!builder_.draw_analytic(
                std::span<const progpu_native_analytic_primitive>(
                    &primitive, 1U),
                std::span<const std::uint32_t>(&brush_index, 1U),
                bounds)) {
            latch(builder_failure());
            return;
        }
        ++draw_count_;
    }

    void draw_ellipse(
        const ellipse* ellipse_value,
        brush* brush_value,
        float stroke_width,
        stroke_style* style,
        bool fill) noexcept
    {
        if (!fill && style != nullptr) {
            draw_geometry_shape<ellipse_geometry>(
                ellipse_value,
                brush_value,
                stroke_width,
                style,
                false,
                &factory::CreateEllipseGeometry);
            return;
        }
        const std::lock_guard lock(mutex_);
        if (!can_draw()) {
            return;
        }
        if (brush_value == nullptr || ellipse_value == nullptr ||
            !valid_point(ellipse_value->point) ||
            !std::isfinite(ellipse_value->radius_x) ||
            !std::isfinite(ellipse_value->radius_y) ||
            ellipse_value->radius_x < 0.0F ||
            ellipse_value->radius_y < 0.0F ||
            !std::isfinite(stroke_width) || stroke_width < 0.0F) {
            latch(com::invalid_argument);
            return;
        }
        if (!fill && stroke_width == 0.0F) {
            ++draw_count_;
            return;
        }
        progpu_native_analytic_primitive primitive{};
        primitive.kind = PROGPU_NATIVE_PRIMITIVE_ELLIPSE;
        primitive.flags = primitive_flags();
        primitive.x = ellipse_value->point.x - ellipse_value->radius_x;
        primitive.y = ellipse_value->point.y - ellipse_value->radius_y;
        primitive.width = ellipse_value->radius_x * 2.0F;
        primitive.height = ellipse_value->radius_y * 2.0F;
        primitive.stroke_thickness = stroke_width;
        primitive.color = {1.0F, 1.0F, 1.0F, 1.0F};
        primitive.transform = native_transform();
        const float radius = stroke_width * 0.5F;
        const rectangle_f local_bounds{
            primitive.x - radius,
            primitive.y - radius,
            primitive.x + primitive.width + radius,
            primitive.y + primitive.height + radius};
        bitmap_brush_draw_result bitmap_result =
            bitmap_brush_draw_result::not_bitmap;
        if (fill) {
            const rectangle_f ellipse_bounds{
                primitive.x,
                primitive.y,
                primitive.x + primitive.width,
                primitive.y + primitive.height};
            bitmap_result = draw_bitmap_brush_analytic_mask(
                brush_value,
                ellipse_bounds,
                ellipse_value->radius_x,
                ellipse_value->radius_y);
        } else {
            progpu_native_geometry_primitive mask{};
            mask.kind = PROGPU_NATIVE_GEOMETRY_ARC;
            mask.flags = primitive_flags();
            mask.p0 = {
                ellipse_value->point.x,
                ellipse_value->point.y};
            mask.p1 = {ellipse_value->radius_x, 0.0F};
            mask.p2 = {0.0F, ellipse_value->radius_y};
            mask.p3 = {0.0F, std::numbers::pi_v<float> * 2.0F};
            mask.stroke_thickness = stroke_width;
            mask.color = {1.0F, 1.0F, 1.0F, 1.0F};
            mask.transform = native_transform();
            bitmap_result = draw_bitmap_brush_geometry(
                brush_value,
                std::span<const progpu_native_geometry_primitive>(
                    &mask, 1U),
                local_bounds);
        }
        if (bitmap_result != bitmap_brush_draw_result::not_bitmap) {
            return;
        }
        std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!add_brush(brush_value, brush_index, true)) {
            return;
        }
        const progpu_native_image_rect bounds = transformed_bounds(local_bounds);
        if (com::failed(failure_)) {
            return;
        }
        if (!builder_.draw_analytic(
                std::span<const progpu_native_analytic_primitive>(
                    &primitive, 1U),
                std::span<const std::uint32_t>(&brush_index, 1U),
                bounds)) {
            latch(builder_failure());
            return;
        }
        ++draw_count_;
    }

    void publish_tags(
        std::uint64_t* tag1,
        std::uint64_t* tag2) const noexcept
    {
        if (tag1 != nullptr) {
            *tag1 = tag1_;
        }
        if (tag2 != nullptr) {
            *tag2 = tag2_;
        }
    }

    void release_active_layers() noexcept
    {
        for (auto& active_layer : layer_stack_) {
            if (active_layer) {
                active_layer->EndUse(this);
                active_layer.reset();
            }
        }
    }

    friend class com::atomic_reference_count<portable_scene_render_target>;
    ~portable_scene_render_target()
    {
        release_active_layers();
    }

    com::atomic_reference_count<portable_scene_render_target> reference_count_;
    com::pointer<factory> owner_;
    mutable std::mutex mutex_;
    semantic_scene_builder builder_;
    mutable std::vector<std::byte> exported_scene_;
    mutable std::uint64_t exported_generation_ = 0U;
    std::vector<bitmap_resource_entry> bitmap_resources_;
    std::vector<com::pointer<scene_bitmap_native>> picture_bitmap_sources_;
    std::uint64_t scene_id_ = 0U;
    std::uint64_t generation_ = 1U;
    std::uint64_t tag1_ = 0U;
    std::uint64_t tag2_ = 0U;
    std::uint32_t pixel_width_ = 0U;
    std::uint32_t pixel_height_ = 0U;
    std::uint32_t draw_count_ = 0U;
    static constexpr std::uint8_t scope_none = 0U;
    static constexpr std::uint8_t scope_axis_aligned_clip = 1U;
    static constexpr std::uint8_t scope_opacity_layer = 2U;
    static constexpr std::uint8_t scope_antialiased_axis_clip = 3U;
    std::array<progpu_native_image_rect,
        PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> clip_stack_{};
    std::array<progpu_native_image_rect, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> binary_clip_stack_{};
    std::array<bool, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> binary_clip_active_{};
    std::array<std::uint8_t,
        PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> scope_stack_{};
    std::array<com::pointer<scene_layer_native>,
        PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> layer_stack_{};
    std::array<progpu_native_image_rect, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> layer_clear_bounds_{};
    std::array<std::uint32_t, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> layer_initialization_{};
    std::array<bool, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> layer_source_coverage_{};
    std::size_t clip_depth_ = 0U;
    std::size_t scope_depth_ = 0U;
    float dpi_x_ = 96.0F;
    float dpi_y_ = 96.0F;
    const float bitmap_dpi_x_ = 96.0F;
    const float bitmap_dpi_y_ = 96.0F;
    pixel_format pixel_format_{0U, alpha_mode::premultiplied};
    matrix_3x2_f transform_ = identity_transform;
    antialias_mode antialias_mode_ = antialias_mode::per_primitive;
    text_antialias_mode text_antialias_mode_ =
        text_antialias_mode::default_value;
    com::pointer<rendering_parameters> text_rendering_parameters_;
    color_f clear_color_{};
    com::result failure_ = com::ok;
    bool begun_ = false;
    bool ended_ = false;
    bool has_clear_ = false;
    bool compatible_ = false;
    bool compatible_history_dpi_valid_ = true;
    bool glyph_capture_active_ = false;
    bool prepared_glyph_capture_active_ = false;
    std::uint64_t glyph_capture_id_ = 0U;
};

} // namespace

com::result create_scene_render_target(
    factory* owner,
    const scene_render_target_properties* properties,
    render_target** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (owner == nullptr || properties == nullptr ||
        properties->pixel_width == 0U || properties->pixel_height == 0U ||
        properties->scene_id == 0U || properties->generation == 0U ||
        !valid_dpi(properties->dpi_x, properties->dpi_y)) {
        return com::invalid_argument;
    }
    auto* created = new (std::nothrow) portable_scene_render_target(
        owner, *properties);
    if (created == nullptr) {
        return com::out_of_memory;
    }
    *value = created;
    return com::ok;
}

com::result create_formatted_scene_render_target(
    factory* owner,
    const scene_render_target_properties* properties,
    const pixel_format* format,
    render_target** value) noexcept
{
    if (value == nullptr) return com::pointer_error;
    *value = nullptr;
    if (owner == nullptr || properties == nullptr || format == nullptr ||
        properties->pixel_width == 0U || properties->pixel_height == 0U ||
        properties->pixel_width > 16384U || properties->pixel_height > 16384U ||
        properties->scene_id == 0U || properties->generation == 0U ||
        !valid_dpi(properties->dpi_x, properties->dpi_y)) return com::invalid_argument;
    // Unlike the original formatless recorder, this caller selects concrete
    // immutable image semantics. UNKNOWN must not be guessed at copy time.
    if (!supported_target_format(*format)) return not_implemented;
    auto* created = new (std::nothrow) portable_scene_render_target(
        owner, *properties, false, *format);
    if (created == nullptr) return com::out_of_memory;
    *value = created;
    return com::ok;
}

com::result create_bitmap1(
    factory* owner,
    float default_dpi_x,
    float default_dpi_y,
    size_u size,
    const void* source_data,
    std::uint32_t pitch,
    const bitmap_properties1* properties,
    bitmap1** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (owner == nullptr || properties == nullptr ||
        size.width == 0U || size.height == 0U ||
        size.width > 16384U || size.height > 16384U) {
        return com::invalid_argument;
    }
    bitmap_properties actual{
        properties->pixel_format_value,
        properties->dpi_x,
        properties->dpi_y};
    if (actual.pixel_format_value.format == 0U) {
        actual.pixel_format_value.format = dxgi_format_b8g8r8a8_unorm;
    }
    if (actual.pixel_format_value.alpha == alpha_mode::unknown) {
        actual.pixel_format_value.alpha = alpha_mode::premultiplied;
    }
    const bool alpha_only =
        actual.pixel_format_value.format == dxgi_format_a8_unorm;
    if ((!alpha_only &&
         actual.pixel_format_value.format != dxgi_format_r8g8b8a8_unorm &&
         actual.pixel_format_value.format != dxgi_format_b8g8r8a8_unorm) ||
        (actual.pixel_format_value.alpha != alpha_mode::premultiplied &&
         actual.pixel_format_value.alpha !=
             (alpha_only ? alpha_mode::straight : alpha_mode::ignore))) {
        return not_implemented;
    }
    if (actual.dpi_x == 0.0F && actual.dpi_y == 0.0F) {
        actual.dpi_x = default_dpi_x;
        actual.dpi_y = default_dpi_y;
    } else if (!valid_dpi(actual.dpi_x, actual.dpi_y)) {
        return com::invalid_argument;
    }
    const std::uint64_t minimum_row_bytes =
        static_cast<std::uint64_t>(size.width) *
        bitmap_pixel_bytes(actual.pixel_format_value);
    const std::uint32_t stored_pitch = source_data == nullptr
        ? static_cast<std::uint32_t>(minimum_row_bytes)
        : pitch;
    const std::uint64_t required_bytes =
        static_cast<std::uint64_t>(stored_pitch) * (size.height - 1U) +
        minimum_row_bytes;
    if ((source_data != nullptr && pitch < minimum_row_bytes) ||
        required_bytes > PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES ||
        required_bytes > std::numeric_limits<std::size_t>::max()) {
        return com::invalid_argument;
    }
    try {
        std::vector<std::byte> pixels(
            static_cast<std::size_t>(required_bytes));
        if (source_data != nullptr) {
            std::memcpy(pixels.data(), source_data, pixels.size());
        }
        auto* created = new (std::nothrow) portable_bitmap(
            owner,
            size,
            actual,
            stored_pitch,
            std::move(pixels),
            properties->options,
            properties->color_context_value);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    } catch (const std::bad_alloc&) {
        return com::out_of_memory;
    } catch (...) {
        return failure;
    }
}

com::result create_bitmap_from_wic_bitmap1(
    factory* owner,
    float default_dpi_x,
    float default_dpi_y,
    com::unknown* source,
    const bitmap_properties1* properties,
    bitmap1** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (owner == nullptr || source == nullptr) {
        return com::invalid_argument;
    }
    wic_bitmap_source* raw_wic_source = nullptr;
    const com::result query_result = source->QueryInterface(
        wic_bitmap_source_interface_id,
        reinterpret_cast<void**>(&raw_wic_source));
    com::pointer<wic_bitmap_source> wic_source;
    wic_source.attach(raw_wic_source);
    if (com::failed(query_result) || !wic_source) {
        return com::failed(query_result) ? query_result : failure;
    }
    size_u size{};
    const com::result size_result =
        wic_source->GetSize(&size.width, &size.height);
    if (com::failed(size_result)) {
        return size_result;
    }
    if (size.width == 0U || size.height == 0U ||
        size.width > 16384U || size.height > 16384U) {
        return com::invalid_argument;
    }
    com::guid wic_format{};
    const com::result format_result = wic_source->GetPixelFormat(&wic_format);
    if (com::failed(format_result)) {
        return format_result;
    }
    std::uint32_t dxgi_format = 0U;
    bool requires_premultiplication = false;
    if (!try_map_wic_pixel_format(
            wic_format, dxgi_format, requires_premultiplication)) {
        return not_implemented;
    }
    bitmap_properties actual = properties == nullptr
        ? bitmap_properties{
              {dxgi_format, alpha_mode::premultiplied},
              default_dpi_x,
              default_dpi_y}
        : bitmap_properties{
              properties->pixel_format_value,
              properties->dpi_x,
              properties->dpi_y};
    if (actual.pixel_format_value.format == 0U) {
        actual.pixel_format_value.format = dxgi_format;
    }
    if (actual.pixel_format_value.alpha == alpha_mode::unknown) {
        actual.pixel_format_value.alpha = alpha_mode::premultiplied;
    }
    if (actual.pixel_format_value.format != dxgi_format ||
        (actual.pixel_format_value.alpha != alpha_mode::premultiplied &&
         actual.pixel_format_value.alpha !=
             (dxgi_format == dxgi_format_a8_unorm ? alpha_mode::straight
                                                  : alpha_mode::ignore))) {
        return not_implemented;
    }
    if (actual.dpi_x == 0.0F && actual.dpi_y == 0.0F) {
        actual.dpi_x = default_dpi_x;
        actual.dpi_y = default_dpi_y;
    } else if (!valid_dpi(actual.dpi_x, actual.dpi_y)) {
        return com::invalid_argument;
    }
    const std::uint64_t row_bytes_64 =
        static_cast<std::uint64_t>(size.width) *
        bitmap_pixel_bytes(actual.pixel_format_value);
    const std::uint64_t required_bytes =
        row_bytes_64 * static_cast<std::uint64_t>(size.height);
    if (row_bytes_64 > std::numeric_limits<std::uint32_t>::max() ||
        required_bytes > PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES ||
        required_bytes > std::numeric_limits<std::uint32_t>::max() ||
        required_bytes > std::numeric_limits<std::size_t>::max()) {
        return com::invalid_argument;
    }
    const auto row_bytes = static_cast<std::uint32_t>(row_bytes_64);
    try {
        std::vector<std::byte> pixels(
            static_cast<std::size_t>(required_bytes));
        const com::result copy_result = wic_source->CopyPixels(
            nullptr,
            row_bytes,
            static_cast<std::uint32_t>(required_bytes),
            reinterpret_cast<std::uint8_t*>(pixels.data()));
        if (com::failed(copy_result)) {
            return copy_result;
        }
        if (requires_premultiplication &&
            actual.pixel_format_value.alpha == alpha_mode::premultiplied) {
            premultiply_rgba8(pixels);
        }
        auto* created = new (std::nothrow) portable_bitmap(
            owner,
            size,
            actual,
            row_bytes,
            std::move(pixels),
            properties == nullptr ? bitmap_options::none : properties->options,
            properties == nullptr ? nullptr : properties->color_context_value);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    } catch (const std::bad_alloc&) {
        return com::out_of_memory;
    } catch (...) {
        return failure;
    }
}

com::result create_bitmap_brush1(
    factory* owner,
    bitmap* source,
    const bitmap_brush_properties1* bitmap_properties_value,
    const brush_properties* properties,
    bitmap_brush1** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (owner == nullptr) {
        return com::invalid_argument;
    }
    const bitmap_brush_properties1 actual_bp1 =
        bitmap_properties_value == nullptr
            ? bitmap_brush_properties1{
                  extend_mode::clamp,
                  extend_mode::clamp,
                  interpolation_mode::linear}
            : *bitmap_properties_value;
    const brush_properties actual_properties = properties == nullptr
        ? brush_properties{1.0F, identity_transform}
        : *properties;
    if (!valid_extend_mode(actual_bp1.extend_mode_x) ||
        !valid_extend_mode(actual_bp1.extend_mode_y) ||
        static_cast<std::uint32_t>(actual_bp1.interpolation) >
            static_cast<std::uint32_t>(interpolation_mode::high_quality_cubic) ||
        !valid_brush_properties(actual_properties)) {
        return com::invalid_argument;
    }
    if (source != nullptr) {
        factory* raw_factory = nullptr;
        source->GetFactory(&raw_factory);
        com::pointer<factory> bitmap_factory;
        bitmap_factory.attach(raw_factory);
        if (bitmap_factory.get() != owner) {
            return wrong_factory;
        }
    }
    const bitmap_brush_properties base_bp{
        actual_bp1.extend_mode_x,
        actual_bp1.extend_mode_y,
        actual_bp1.interpolation == interpolation_mode::nearest_neighbor
            ? bitmap_interpolation_mode::nearest_neighbor
            : bitmap_interpolation_mode::linear};
    auto* created = new (std::nothrow) portable_bitmap_brush(
        owner, source, base_bp, actual_properties, actual_bp1.interpolation);
    if (created == nullptr) {
        return com::out_of_memory;
    }
    *value = created;
    return com::ok;
}

com::result create_gradient_stop_collection1(
    factory* owner,
    const gradient_stop* stops,
    std::uint32_t stop_count,
    color_space pre_interpolation_space,
    color_space post_interpolation_space,
    buffer_precision precision,
    extend_mode extend,
    color_interpolation_mode interpolation_mode_value,
    gradient_stop_collection1** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (owner == nullptr || stops == nullptr || stop_count == 0U ||
        stop_count > PROGPU_NATIVE_SCENE_MAX_GRADIENT_STOPS ||
        (extend != extend_mode::clamp &&
         extend != extend_mode::wrap &&
         extend != extend_mode::mirror) ||
        static_cast<std::uint32_t>(pre_interpolation_space) >
            static_cast<std::uint32_t>(color_space::scrgb) ||
        static_cast<std::uint32_t>(post_interpolation_space) >
            static_cast<std::uint32_t>(color_space::scrgb) ||
        static_cast<std::uint32_t>(precision) >
            static_cast<std::uint32_t>(buffer_precision::precision_32bpc_float) ||
        static_cast<std::uint32_t>(interpolation_mode_value) >
            static_cast<std::uint32_t>(color_interpolation_mode::premultiplied)) {
        return com::invalid_argument;
    }
    for (std::uint32_t index = 0U; index < stop_count; ++index) {
        if (!std::isfinite(stops[index].position) ||
            !valid_color(stops[index].color)) {
            return com::invalid_argument;
        }
    }
    const gamma g = pre_interpolation_space == color_space::scrgb
        ? gamma::gamma_1_0
        : gamma::gamma_2_2;
    try {
        std::vector<gradient_stop> copy(stops, stops + stop_count);
        auto* created = new (std::nothrow) portable_gradient_stop_collection(
            owner,
            std::move(copy),
            g,
            extend,
            pre_interpolation_space,
            post_interpolation_space,
            precision,
            interpolation_mode_value);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    } catch (const std::bad_alloc&) {
        return com::out_of_memory;
    } catch (...) {
        return failure;
    }
}

} // namespace progpu::native::direct2d::compat::detail
