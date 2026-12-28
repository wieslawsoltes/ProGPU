#include "progpu_native_direct2d_adapters.hpp"
#include "progpu_native_image.hpp"
#include "progpu_native_text.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <new>
#include <string>
#include <utility>
#include <vector>

namespace progpu::native::direct2d::compat {
namespace {

struct dwrite_font_metrics_abi final {
    std::uint16_t design_units_per_em;
    std::uint16_t ascent;
    std::uint16_t descent;
    std::int16_t line_gap;
    std::uint16_t cap_height;
    std::uint16_t x_height;
    std::int16_t underline_position;
    std::uint16_t underline_thickness;
    std::int16_t strikethrough_position;
    std::uint16_t strikethrough_thickness;
};
static_assert(sizeof(dwrite_font_metrics_abi) == 20U);

struct dwrite_glyph_metrics_abi final {
    std::int32_t left_side_bearing;
    std::uint32_t advance_width;
    std::int32_t right_side_bearing;
    std::int32_t top_side_bearing;
    std::uint32_t advance_height;
    std::int32_t bottom_side_bearing;
    std::int32_t vertical_origin_y;
};
static_assert(sizeof(dwrite_glyph_metrics_abi) == 28U);

[[nodiscard]] std::uint32_t wic_pixel_bytes(com::guid_ref fmt) noexcept
{
    if (com::guid_equal(fmt, wic_pixel_format_8bpp_alpha)) {
        return 1U;
    }
    if (com::guid_equal(fmt, wic_pixel_format_32bpp_pbgra) ||
        com::guid_equal(fmt, wic_pixel_format_32bpp_bgra) ||
        com::guid_equal(fmt, wic_pixel_format_32bpp_prgba) ||
        com::guid_equal(fmt, wic_pixel_format_32bpp_rgba)) {
        return 4U;
    }
    return 0U;
}

class portable_wic_bitmap final : public wic_bitmap_source {
public:
    portable_wic_bitmap(
        std::uint32_t width,
        std::uint32_t height,
        com::guid pixel_format,
        std::uint32_t stride,
        std::vector<std::byte> pixels,
        double dpi_x,
        double dpi_y) noexcept
        : width_(width),
          height_(height),
          pixel_format_(pixel_format),
          stride_(stride),
          pixels_(std::move(pixels)),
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
            com::guid_equal(interface_id, wic_bitmap_source_interface_id)) {
            *value = static_cast<wic_bitmap_source*>(this);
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

    com::result PROGPU_NATIVE_COM_CALL GetSize(
        std::uint32_t* width,
        std::uint32_t* height) noexcept override
    {
        if (width == nullptr || height == nullptr) {
            return com::pointer_error;
        }
        *width = width_;
        *height = height_;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetPixelFormat(
        com::guid* pixel_format) noexcept override
    {
        if (pixel_format == nullptr) {
            return com::pointer_error;
        }
        *pixel_format = pixel_format_;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetResolution(
        double* dpi_x,
        double* dpi_y) noexcept override
    {
        if (dpi_x == nullptr || dpi_y == nullptr) {
            return com::pointer_error;
        }
        *dpi_x = dpi_x_;
        *dpi_y = dpi_y_;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL CopyPalette(
        com::unknown*) noexcept override
    {
        return not_implemented;
    }

    com::result PROGPU_NATIVE_COM_CALL CopyPixels(
        const wic_rectangle* rectangle,
        std::uint32_t stride,
        std::uint32_t buffer_size,
        std::uint8_t* buffer) noexcept override
    {
        if (buffer == nullptr) {
            return com::pointer_error;
        }
        const std::uint32_t bpp = wic_pixel_bytes(pixel_format_);
        if (bpp == 0U) {
            return not_implemented;
        }
        wic_rectangle area{
            0,
            0,
            static_cast<std::int32_t>(width_),
            static_cast<std::int32_t>(height_)};
        if (rectangle != nullptr) {
            area = *rectangle;
        }
        if (area.x < 0 || area.y < 0 || area.width <= 0 || area.height <= 0 ||
            static_cast<std::uint64_t>(area.x) +
                    static_cast<std::uint64_t>(area.width) >
                width_ ||
            static_cast<std::uint64_t>(area.y) +
                    static_cast<std::uint64_t>(area.height) >
                height_) {
            return com::invalid_argument;
        }
        const std::uint64_t row_bytes =
            static_cast<std::uint64_t>(area.width) * bpp;
        const std::uint64_t required =
            static_cast<std::uint64_t>(stride) *
                static_cast<std::uint64_t>(area.height - 1) +
            row_bytes;
        if (stride < row_bytes || buffer_size < required) {
            return com::invalid_argument;
        }
        for (std::int32_t row = 0; row < area.height; ++row) {
            const std::size_t src_off =
                static_cast<std::size_t>(area.y + row) * stride_ +
                static_cast<std::size_t>(area.x) * bpp;
            const std::size_t dst_off =
                static_cast<std::size_t>(row) * stride;
            std::memcpy(
                buffer + dst_off,
                pixels_.data() + src_off,
                static_cast<std::size_t>(row_bytes));
        }
        return com::ok;
    }

private:
    friend class com::atomic_reference_count<portable_wic_bitmap>;
    ~portable_wic_bitmap() = default;

    com::atomic_reference_count<portable_wic_bitmap> reference_count_;
    std::uint32_t width_ = 0U;
    std::uint32_t height_ = 0U;
    com::guid pixel_format_{};
    std::uint32_t stride_ = 0U;
    std::vector<std::byte> pixels_;
    double dpi_x_ = 96.0;
    double dpi_y_ = 96.0;
};

class portable_wic_bitmap_lock final : public wic_bitmap_lock {
public:
    portable_wic_bitmap_lock(
        std::uint32_t width,
        std::uint32_t height,
        com::guid pixel_format,
        std::uint32_t stride,
        std::uint8_t* data,
        std::uint32_t buffer_size) noexcept
        : width_(width),
          height_(height),
          pixel_format_(pixel_format),
          stride_(stride),
          data_(data),
          buffer_size_(buffer_size)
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
            com::guid_equal(interface_id, wic_bitmap_lock_interface_id)) {
            *value = static_cast<wic_bitmap_lock*>(this);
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

    com::result PROGPU_NATIVE_COM_CALL GetSize(
        std::uint32_t* width,
        std::uint32_t* height) noexcept override
    {
        if (width == nullptr || height == nullptr) {
            return com::pointer_error;
        }
        *width = width_;
        *height = height_;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetStride(
        std::uint32_t* stride) noexcept override
    {
        if (stride == nullptr) {
            return com::pointer_error;
        }
        *stride = stride_;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetDataPointer(
        std::uint32_t* buffer_size,
        std::uint8_t** data) noexcept override
    {
        if (buffer_size == nullptr || data == nullptr) {
            return com::pointer_error;
        }
        *buffer_size = buffer_size_;
        *data = data_;
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetPixelFormat(
        com::guid* pixel_format) noexcept override
    {
        if (pixel_format == nullptr) {
            return com::pointer_error;
        }
        *pixel_format = pixel_format_;
        return com::ok;
    }

private:
    friend class com::atomic_reference_count<portable_wic_bitmap_lock>;
    ~portable_wic_bitmap_lock() = default;

    com::atomic_reference_count<portable_wic_bitmap_lock> reference_count_;
    std::uint32_t width_ = 0U;
    std::uint32_t height_ = 0U;
    com::guid pixel_format_{};
    std::uint32_t stride_ = 0U;
    std::uint8_t* data_ = nullptr;
    std::uint32_t buffer_size_ = 0U;
};

class portable_rendering_parameters final : public rendering_parameters {
public:
    portable_rendering_parameters(
        float gamma_value,
        float enhanced_contrast,
        float clear_type_level,
        pixel_geometry pixel_geometry_value,
        rendering_mode rendering_mode_value) noexcept
        : gamma_(gamma_value),
          enhanced_contrast_(enhanced_contrast),
          clear_type_level_(clear_type_level),
          pixel_geometry_(pixel_geometry_value),
          rendering_mode_(rendering_mode_value)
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
            com::guid_equal(interface_id, rendering_parameters_interface_id)) {
            *value = static_cast<rendering_parameters*>(this);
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

    float PROGPU_NATIVE_COM_CALL GetGamma() noexcept override
    {
        return gamma_;
    }

    float PROGPU_NATIVE_COM_CALL GetEnhancedContrast() noexcept override
    {
        return enhanced_contrast_;
    }

    float PROGPU_NATIVE_COM_CALL GetClearTypeLevel() noexcept override
    {
        return clear_type_level_;
    }

    pixel_geometry PROGPU_NATIVE_COM_CALL GetPixelGeometry() noexcept override
    {
        return pixel_geometry_;
    }

    rendering_mode PROGPU_NATIVE_COM_CALL GetRenderingMode() noexcept override
    {
        return rendering_mode_;
    }

private:
    friend class com::atomic_reference_count<portable_rendering_parameters>;
    ~portable_rendering_parameters() = default;

    com::atomic_reference_count<portable_rendering_parameters> reference_count_;
    float gamma_ = 2.2F;
    float enhanced_contrast_ = 0.5F;
    float clear_type_level_ = 0.5F;
    pixel_geometry pixel_geometry_ = pixel_geometry::rgb;
    rendering_mode rendering_mode_ = rendering_mode::natural;
};

class portable_font_face final : public font_face {
public:
    portable_font_face(
        std::vector<std::byte> bytes,
        std::uint32_t face_index,
        text::sfnt_font_view view,
        text::sfnt_header_metrics head,
        text::sfnt_horizontal_header_metrics hhea,
        std::uint16_t glyph_count) noexcept
        : bytes_(std::move(bytes)),
          face_index_(face_index),
          view_(view),
          head_(head),
          hhea_(hhea),
          glyph_count_(glyph_count)
    {
        // Re-bind sfnt_font_view to our owned bytes_ storage after move.
        (void)text::sfnt_font_view::try_create(
            std::span<const std::byte>(bytes_.data(), bytes_.size()),
            face_index_,
            view_);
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
            com::guid_equal(interface_id, font_face_interface_id)) {
            *value = static_cast<font_face*>(this);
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

    std::uint32_t PROGPU_NATIVE_COM_CALL GetType() noexcept override
    {
        text::sfnt_table_view cff_table{};
        if (view_.try_get_table(
                text::open_type_tag::from_chars('C', 'F', 'F', ' '),
                cff_table)) {
            return 0U; // DWRITE_FONT_FACE_TYPE_CFF
        }
        return 2U; // DWRITE_FONT_FACE_TYPE_TRUETYPE
    }

    com::result PROGPU_NATIVE_COM_CALL GetFiles(
        std::uint32_t* file_count,
        com::unknown** font_files) noexcept override
    {
        if (file_count == nullptr) {
            return com::pointer_error;
        }
        if (font_files == nullptr) {
            *file_count = 0U;
            return com::ok;
        }
        *file_count = 0U;
        return com::ok;
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetIndex() noexcept override
    {
        return face_index_;
    }

    std::uint32_t PROGPU_NATIVE_COM_CALL GetSimulations() noexcept override
    {
        return 0U;
    }

    std::int32_t PROGPU_NATIVE_COM_CALL IsSymbolFont() noexcept override
    {
        return 0;
    }

    void PROGPU_NATIVE_COM_CALL GetMetrics(void* metrics) noexcept override
    {
        if (metrics == nullptr) {
            return;
        }
        const std::uint16_t upm =
            head_.units_per_em > 0U ? head_.units_per_em : 2048U;
        const std::uint16_t ascent = hhea_.ascender > 0
            ? static_cast<std::uint16_t>(hhea_.ascender)
            : static_cast<std::uint16_t>(upm * 4U / 5U);
        const std::uint16_t descent = hhea_.descender < 0
            ? static_cast<std::uint16_t>(-hhea_.descender)
            : static_cast<std::uint16_t>(upm / 5U);
        dwrite_font_metrics_abi out{};
        out.design_units_per_em = upm;
        out.ascent = ascent;
        out.descent = descent;
        out.line_gap = hhea_.line_gap;
        out.cap_height = static_cast<std::uint16_t>(ascent * 7U / 10U);
        out.x_height = static_cast<std::uint16_t>(ascent / 2U);
        out.underline_position = -static_cast<std::int16_t>(descent / 2U);
        out.underline_thickness =
            static_cast<std::uint16_t>(std::max<std::uint32_t>(1U, upm / 20U));
        out.strikethrough_position = static_cast<std::int16_t>(ascent / 3U);
        out.strikethrough_thickness = out.underline_thickness;
        std::memcpy(metrics, &out, sizeof(out));
    }

    std::uint16_t PROGPU_NATIVE_COM_CALL GetGlyphCount() noexcept override
    {
        return glyph_count_;
    }

    com::result PROGPU_NATIVE_COM_CALL GetDesignGlyphMetrics(
        const std::uint16_t* glyph_indices,
        std::uint32_t glyph_count,
        void* glyph_metrics,
        std::int32_t) noexcept override
    {
        if (glyph_count > 0U &&
            (glyph_indices == nullptr || glyph_metrics == nullptr)) {
            return com::pointer_error;
        }
        auto* out = reinterpret_cast<dwrite_glyph_metrics_abi*>(glyph_metrics);
        const std::uint32_t default_height = static_cast<std::uint32_t>(
            std::max<std::int32_t>(
                1,
                static_cast<std::int32_t>(hhea_.ascender) -
                    static_cast<std::int32_t>(hhea_.descender)));
        for (std::uint32_t i = 0U; i < glyph_count; ++i) {
            text::sfnt_horizontal_glyph_metrics hm{};
            if (!view_.try_get_horizontal_glyph_metrics(
                    glyph_indices[i], hm)) {
                hm.advance_width = head_.units_per_em / 2U;
                hm.left_side_bearing = 0;
            }
            dwrite_glyph_metrics_abi gm{};
            gm.left_side_bearing = hm.left_side_bearing;
            gm.advance_width = hm.advance_width;
            gm.right_side_bearing = 0;
            gm.top_side_bearing = 0;
            gm.advance_height = default_height;
            gm.bottom_side_bearing = 0;
            gm.vertical_origin_y = hhea_.ascender;
            out[i] = gm;
        }
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL GetGlyphIndices(
        const std::uint32_t* code_points,
        std::uint32_t code_point_count,
        std::uint16_t* glyph_indices) noexcept override
    {
        if (code_point_count > 0U &&
            (code_points == nullptr || glyph_indices == nullptr)) {
            return com::pointer_error;
        }
        for (std::uint32_t i = 0U; i < code_point_count; ++i) {
            std::uint16_t gid = 0U;
            if (!view_.try_get_glyph_index(code_points[i], gid)) {
                gid = 0U;
            }
            glyph_indices[i] = gid;
        }
        return com::ok;
    }

    com::result PROGPU_NATIVE_COM_CALL TryGetFontTable(
        std::uint32_t open_type_table_tag,
        const void** table_data,
        std::uint32_t* table_size,
        void** table_context,
        std::int32_t* exists) noexcept override
    {
        if (table_data == nullptr || table_size == nullptr ||
            table_context == nullptr || exists == nullptr) {
            return com::pointer_error;
        }
        *table_data = nullptr;
        *table_size = 0U;
        *table_context = nullptr;
        *exists = 0;
        // DirectWrite passes DWRITE_MAKE_OPENTYPE_TAG (little-endian), while
        // sfnt_font_view uses big-endian OpenType tags.
        const text::open_type_tag swapped{
            ((open_type_table_tag & 0x000000FFU) << 24U) |
            ((open_type_table_tag & 0x0000FF00U) << 8U) |
            ((open_type_table_tag & 0x00FF0000U) >> 8U) |
            ((open_type_table_tag & 0xFF000000U) >> 24U)};
        text::sfnt_table_view table{};
        if (!view_.try_get_table(swapped, table)) {
            const text::open_type_tag direct{open_type_table_tag};
            if (!view_.try_get_table(direct, table)) {
                return com::ok;
            }
        }
        *table_data = table.bytes.data();
        *table_size = static_cast<std::uint32_t>(table.bytes.size());
        *table_context = nullptr;
        *exists = 1;
        return com::ok;
    }

    void PROGPU_NATIVE_COM_CALL ReleaseFontTable(void*) noexcept override
    {
    }

    com::result PROGPU_NATIVE_COM_CALL GetGlyphRunOutline(
        float em_size,
        const std::uint16_t* glyph_indices,
        const float* glyph_advances,
        const glyph_offset* glyph_offsets,
        std::uint32_t glyph_count,
        std::int32_t is_sideways,
        std::int32_t is_right_to_left,
        simplified_geometry_sink* geometry_sink_value) noexcept override
    {
        if (geometry_sink_value == nullptr) {
            return com::pointer_error;
        }
        if (!std::isfinite(em_size) || em_size <= 0.0F ||
            (glyph_count > 0U && glyph_indices == nullptr)) {
            return com::invalid_argument;
        }
        const float upm = static_cast<float>(
            head_.units_per_em > 0U ? head_.units_per_em : 2048U);
        const float scale = em_size / upm;
        const float dir = is_right_to_left != 0 ? -1.0F : 1.0F;
        float pen_advance = 0.0F;

        try {
            std::vector<std::uint16_t> contour_scratch;
            std::vector<text::sfnt_outline_point> point_scratch;
            std::vector<progpu_native_point> points;
            std::vector<progpu_native_path_segment> segments;

            for (std::uint32_t i = 0U; i < glyph_count; ++i) {
                const std::uint16_t gid = glyph_indices[i];
                float advance = 0.0F;
                if (glyph_advances != nullptr) {
                    advance = glyph_advances[i];
                } else {
                    text::sfnt_horizontal_glyph_metrics hm{};
                    if (view_.try_get_horizontal_glyph_metrics(gid, hm)) {
                        advance = static_cast<float>(hm.advance_width) * scale;
                    }
                }
                const float off_adv =
                    glyph_offsets != nullptr ? glyph_offsets[i].advance_offset : 0.0F;
                const float off_asc =
                    glyph_offsets != nullptr ? glyph_offsets[i].ascender_offset : 0.0F;
                const float glyph_adv_origin = is_right_to_left != 0
                    ? (pen_advance - advance + off_adv * dir)
                    : (pen_advance + off_adv * dir);

                const auto map_pt = [&](progpu_native_point p) noexcept -> point_2f {
                    const float gx = p.x * scale;
                    const float gy = p.y * scale; // SFNT Y-up
                    if (is_sideways != 0) {
                        return {
                            gy - off_asc,
                            glyph_adv_origin + gx};
                    }
                    return {
                        glyph_adv_origin + gx,
                        -(gy + off_asc)};
                };

                text::sfnt_expanded_glyph_requirements req{};
                if (view_.try_get_expanded_glyph_requirements(gid, req) &&
                    req.path_segment_count > 0U) {
                    contour_scratch.resize(req.simple_contour_scratch_count);
                    point_scratch.resize(req.simple_point_scratch_count);
                    points.resize(req.point_count);
                    segments.resize(req.path_segment_count);
                    std::uint32_t pts_written = 0U;
                    std::uint32_t segs_written = 0U;
                    if (view_.try_decode_glyph_outline(
                            gid,
                            contour_scratch,
                            point_scratch,
                            points,
                            segments,
                            pts_written,
                            segs_written) &&
                        segs_written > 0U) {
                        bool figure_open = false;
                        point_2f current{};
                        for (std::uint32_t s = 0U; s < segs_written; ++s) {
                            const auto& seg = segments[s];
                            const point_2f p0 = map_pt(seg.p0);
                            if (!figure_open ||
                                std::fabs(p0.x - current.x) > 1e-4F ||
                                std::fabs(p0.y - current.y) > 1e-4F) {
                                if (figure_open) {
                                    geometry_sink_value->EndFigure(
                                        figure_end::closed);
                                }
                                geometry_sink_value->BeginFigure(
                                    p0, figure_begin::filled);
                                figure_open = true;
                                current = p0;
                            }
                            if (seg.kind == PROGPU_NATIVE_PATH_SEGMENT_LINE) {
                                const point_2f p1 = map_pt(seg.p1);
                                geometry_sink_value->AddLines(&p1, 1U);
                                current = p1;
                            } else if (
                                seg.kind ==
                                PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC) {
                                const point_2f q1 = map_pt(seg.p1);
                                const point_2f q2 = map_pt(seg.p2);
                                const bezier_segment cubic{
                                    {p0.x + (2.0F / 3.0F) * (q1.x - p0.x),
                                     p0.y + (2.0F / 3.0F) * (q1.y - p0.y)},
                                    {q2.x + (2.0F / 3.0F) * (q1.x - q2.x),
                                     q2.y + (2.0F / 3.0F) * (q1.y - q2.y)},
                                    q2};
                                geometry_sink_value->AddBeziers(&cubic, 1U);
                                current = q2;
                            } else if (
                                seg.kind == PROGPU_NATIVE_PATH_SEGMENT_CUBIC) {
                                const bezier_segment cubic{
                                    map_pt(seg.p1),
                                    map_pt(seg.p2),
                                    map_pt(seg.p3)};
                                geometry_sink_value->AddBeziers(&cubic, 1U);
                                current = cubic.point3;
                            }
                        }
                        if (figure_open) {
                            geometry_sink_value->EndFigure(figure_end::closed);
                        }
                    }
                }
                pen_advance += advance * dir;
            }
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        } catch (...) {
            return failure;
        }
    }

private:
    friend class com::atomic_reference_count<portable_font_face>;
    ~portable_font_face() = default;

    com::atomic_reference_count<portable_font_face> reference_count_;
    std::vector<std::byte> bytes_;
    std::uint32_t face_index_ = 0U;
    text::sfnt_font_view view_{};
    text::sfnt_header_metrics head_{};
    text::sfnt_horizontal_header_metrics hhea_{};
    std::uint16_t glyph_count_ = 0U;
};

/* Exact 59-slot IDWriteTextLayout COM vtable so portable_scene_render_target
 * can call GetMaxWidth (slot 42), GetMaxHeight (slot 43), and Draw (slot 58). */
using reserved_slot_fn = void (PROGPU_NATIVE_COM_CALL*)();

struct portable_text_layout_vtable final {
    com::result (PROGPU_NATIVE_COM_CALL* query_interface)(
        void*, com::guid_ref, void**);
    com::reference_count_value (PROGPU_NATIVE_COM_CALL* add_ref)(void*);
    com::reference_count_value (PROGPU_NATIVE_COM_CALL* release)(void*);
    reserved_slot_fn before_max_size[39U];
    float (PROGPU_NATIVE_COM_CALL* get_max_width)(void*);
    float (PROGPU_NATIVE_COM_CALL* get_max_height)(void*);
    reserved_slot_fn before_draw[14U];
    com::result (PROGPU_NATIVE_COM_CALL* draw)(
        void*, void*, text_renderer*, float, float);
};

static_assert(
    offsetof(portable_text_layout_vtable, get_max_width) == 42U * sizeof(void*));
static_assert(
    offsetof(portable_text_layout_vtable, get_max_height) == 43U * sizeof(void*));
static_assert(
    offsetof(portable_text_layout_vtable, draw) == 58U * sizeof(void*));

struct portable_text_layout_impl final {
    const portable_text_layout_vtable* vtable;
    com::atomic_reference_count<portable_text_layout_impl> reference_count;
    com::pointer<font_face> face;
    std::wstring text;
    float font_size = 16.0F;
    float max_width = 0.0F;
    float max_height = 0.0F;
    portable_text_format_options options{};
    measuring_mode measuring = measuring_mode::natural;

    static void PROGPU_NATIVE_COM_CALL unused_slot() noexcept {}

    static com::result PROGPU_NATIVE_COM_CALL qi(
        void* self_ptr,
        com::guid_ref interface_id,
        void** value) noexcept
    {
        if (value == nullptr) {
            return com::pointer_error;
        }
        *value = nullptr;
        auto* self = static_cast<portable_text_layout_impl*>(self_ptr);
        if (com::guid_equal(interface_id, com::unknown_interface_id()) ||
            com::guid_equal(interface_id, text_format_interface_id) ||
            com::guid_equal(interface_id, text_layout_interface_id)) {
            *value = self;
            static_cast<void>(self->reference_count.add_ref());
            return com::ok;
        }
        return com::no_interface;
    }

    static com::reference_count_value PROGPU_NATIVE_COM_CALL add_ref_fn(
        void* self_ptr) noexcept
    {
        return static_cast<portable_text_layout_impl*>(self_ptr)
            ->reference_count.add_ref();
    }

    static com::reference_count_value PROGPU_NATIVE_COM_CALL release_fn(
        void* self_ptr) noexcept
    {
        auto* self = static_cast<portable_text_layout_impl*>(self_ptr);
        return self->reference_count.release(self);
    }

    static float PROGPU_NATIVE_COM_CALL get_max_width_fn(
        void* self_ptr) noexcept
    {
        return static_cast<portable_text_layout_impl*>(self_ptr)->max_width;
    }

    static float PROGPU_NATIVE_COM_CALL get_max_height_fn(
        void* self_ptr) noexcept
    {
        return static_cast<portable_text_layout_impl*>(self_ptr)->max_height;
    }

    static com::result PROGPU_NATIVE_COM_CALL draw_fn(
        void* self_ptr,
        void* client_drawing_context,
        text_renderer* renderer,
        float origin_x,
        float origin_y) noexcept
    {
        auto* self = static_cast<portable_text_layout_impl*>(self_ptr);
        if (renderer == nullptr) {
            return com::pointer_error;
        }
        if (!self->face) {
            return com::invalid_argument;
        }
        if (self->text.empty()) {
            return com::ok;
        }
        try {
            dwrite_font_metrics_abi fm{};
            self->face->GetMetrics(&fm);
            const float upm = static_cast<float>(
                fm.design_units_per_em > 0U ? fm.design_units_per_em : 2048U);
            const float scale = self->font_size / upm;
            const float ascent = static_cast<float>(fm.ascent) * scale;
            const float descent = static_cast<float>(fm.descent) * scale;
            const float line_height =
                std::max(self->font_size, ascent + descent) *
                std::max(0.5F, self->options.line_spacing_multiplier);

            struct shaped_line final {
                std::vector<std::uint16_t> glyphs;
                std::vector<float> advances;
                float width = 0.0F;
            };
            std::vector<shaped_line> lines;
            shaped_line current_line;
            const bool vertical = self->options.reading_direction == 2U ||
                self->options.reading_direction == 3U;
            const float wrap_limit = self->options.word_wrap
                ? (vertical ? self->max_height : self->max_width)
                : 0.0F;

            for (std::size_t idx = 0U; idx < self->text.size(); ++idx) {
                const std::uint32_t cp =
                    static_cast<std::uint32_t>(self->text[idx]);
                if (cp == U'\r') {
                    continue;
                }
                if (cp == U'\n') {
                    lines.push_back(std::move(current_line));
                    current_line = {};
                    continue;
                }
                std::uint16_t gid = 0U;
                (void)self->face->GetGlyphIndices(&cp, 1U, &gid);
                dwrite_glyph_metrics_abi gm{};
                (void)self->face->GetDesignGlyphMetrics(&gid, 1U, &gm, 0);
                const float adv = static_cast<float>(gm.advance_width) * scale;
                if (wrap_limit > 0.0F && !current_line.glyphs.empty() &&
                    current_line.width + adv > wrap_limit) {
                    lines.push_back(std::move(current_line));
                    current_line = {};
                }
                current_line.glyphs.push_back(gid);
                current_line.advances.push_back(adv);
                current_line.width += adv;
            }
            if (!current_line.glyphs.empty() || lines.empty()) {
                lines.push_back(std::move(current_line));
            }

            const float total_block_height =
                static_cast<float>(lines.size()) * line_height;
            float block_offset = 0.0F;
            if (!vertical && self->max_height > total_block_height) {
                if (self->options.paragraph_alignment == 1U) {
                    block_offset = self->max_height - total_block_height;
                } else if (self->options.paragraph_alignment == 2U) {
                    block_offset =
                        (self->max_height - total_block_height) * 0.5F;
                }
            }

            for (std::size_t li = 0U; li < lines.size(); ++li) {
                const auto& line = lines[li];
                if (line.glyphs.empty()) {
                    continue;
                }
                float inline_offset = 0.0F;
                if (!vertical && self->max_width > line.width) {
                    if (self->options.text_alignment == 1U) {
                        inline_offset = self->max_width - line.width;
                    } else if (self->options.text_alignment == 2U) {
                        inline_offset = (self->max_width - line.width) * 0.5F;
                    }
                }
                const float bx = vertical
                    ? (origin_x + static_cast<float>(li) * line_height + ascent)
                    : (origin_x + inline_offset);
                const float by = vertical
                    ? (origin_y + inline_offset)
                    : (origin_y + block_offset +
                       static_cast<float>(li) * line_height + ascent);

                glyph_run run{};
                run.font_face_value = self->face.get();
                run.font_em_size = self->font_size;
                run.glyph_count = static_cast<std::uint32_t>(line.glyphs.size());
                run.glyph_indices = line.glyphs.data();
                run.glyph_advances = line.advances.data();
                run.glyph_offsets = nullptr;
                run.is_sideways = vertical ? 1 : 0;
                run.bidi_level = self->options.reading_direction == 1U ? 1U : 0U;

                com::result status = renderer->DrawGlyphRun(
                    client_drawing_context,
                    bx,
                    by,
                    self->measuring,
                    &run,
                    nullptr,
                    nullptr);
                if (com::failed(status)) {
                    return status;
                }
                if (self->options.underline) {
                    const underline ul{
                        line.width,
                        std::max(1.0F,
                                 static_cast<float>(fm.underline_thickness) *
                                     scale),
                        static_cast<float>(-fm.underline_position) * scale,
                        line_height,
                        self->options.reading_direction,
                        self->options.flow_direction,
                        nullptr,
                        self->measuring};
                    status = renderer->DrawUnderline(
                        client_drawing_context, bx, by, &ul, nullptr);
                    if (com::failed(status)) {
                        return status;
                    }
                }
                if (self->options.strikethrough) {
                    const strikethrough st{
                        line.width,
                        std::max(
                            1.0F,
                            static_cast<float>(fm.strikethrough_thickness) *
                                scale),
                        -static_cast<float>(fm.strikethrough_position) * scale,
                        self->options.reading_direction,
                        self->options.flow_direction,
                        nullptr,
                        self->measuring};
                    status = renderer->DrawStrikethrough(
                        client_drawing_context, bx, by, &st, nullptr);
                    if (com::failed(status)) {
                        return status;
                    }
                }
            }
            return com::ok;
        } catch (const std::bad_alloc&) {
            return com::out_of_memory;
        } catch (...) {
            return failure;
        }
    }

    static const portable_text_layout_vtable* static_vtable() noexcept
    {
        static const portable_text_layout_vtable table = []() {
            portable_text_layout_vtable t{};
            t.query_interface = &qi;
            t.add_ref = &add_ref_fn;
            t.release = &release_fn;
            for (auto& fn : t.before_max_size) {
                fn = &unused_slot;
            }
            t.get_max_width = &get_max_width_fn;
            t.get_max_height = &get_max_height_fn;
            for (auto& fn : t.before_draw) {
                fn = &unused_slot;
            }
            t.draw = &draw_fn;
            return t;
        }();
        return &table;
    }
};

class portable_text_format final : public portable_text_layout_factory {
public:
    portable_text_format(
        font_face* face,
        float font_size,
        const portable_text_format_options& options) noexcept
        : face_(face), font_size_(font_size), options_(options)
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
            com::guid_equal(interface_id, text_format_interface_id) ||
            com::guid_equal(
                interface_id, portable_text_layout_factory_interface_id)) {
            *value = static_cast<portable_text_layout_factory*>(this);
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

    com::result PROGPU_NATIVE_COM_CALL CreateTextLayout(
        const wchar_t* text,
        std::uint32_t text_length,
        float maximum_width,
        float maximum_height,
        measuring_mode measuring,
        text_layout** layout) noexcept override
    {
        com::result status = create_portable_text_layout(
            text,
            text_length,
            face_.get(),
            font_size_,
            maximum_width,
            maximum_height,
            &options_,
            layout);
        if (com::succeeded(status) && layout != nullptr && *layout != nullptr) {
            reinterpret_cast<portable_text_layout_impl*>(*layout)->measuring =
                measuring;
        }
        return status;
    }

private:
    friend class com::atomic_reference_count<portable_text_format>;
    ~portable_text_format() = default;

    com::atomic_reference_count<portable_text_format> reference_count_;
    com::pointer<font_face> face_;
    float font_size_ = 16.0F;
    portable_text_format_options options_{};
};

} // namespace

std::wstring utf16_to_wide(std::u16string_view utf16)
{
    std::wstring result;
    result.reserve(utf16.size());
    for (std::size_t i = 0U; i < utf16.size(); ++i) {
        const std::uint32_t unit = utf16[i];
        if constexpr (sizeof(wchar_t) == 2U) {
            result.push_back(static_cast<wchar_t>(unit));
        } else {
            if (unit >= 0xD800U && unit <= 0xDBFFU && i + 1U < utf16.size()) {
                const std::uint32_t low = utf16[i + 1U];
                if (low >= 0xDC00U && low <= 0xDFFFU) {
                    const std::uint32_t cp =
                        0x10000U + (((unit - 0xD800U) << 10U) | (low - 0xDC00U));
                    result.push_back(static_cast<wchar_t>(cp));
                    ++i;
                    continue;
                }
            }
            result.push_back(static_cast<wchar_t>(unit));
        }
    }
    return result;
}

std::u16string wide_to_utf16(std::wstring_view wide)
{
    std::u16string result;
    result.reserve(wide.size());
    for (const wchar_t ch : wide) {
        const auto cp = static_cast<std::uint32_t>(ch);
        if constexpr (sizeof(wchar_t) == 2U) {
            result.push_back(static_cast<char16_t>(cp));
        } else {
            if (cp <= 0xFFFFU) {
                result.push_back(static_cast<char16_t>(cp));
            } else if (cp <= 0x10FFFFU) {
                const std::uint32_t adjusted = cp - 0x10000U;
                result.push_back(
                    static_cast<char16_t>(0xD800U + (adjusted >> 10U)));
                result.push_back(
                    static_cast<char16_t>(0xDC00U + (adjusted & 0x3FFU)));
            }
        }
    }
    return result;
}

std::wstring utf8_to_wide(std::string_view utf8)
{
    std::wstring result;
    result.reserve(utf8.size());
    std::size_t i = 0U;
    while (i < utf8.size()) {
        const auto c0 = static_cast<std::uint8_t>(utf8[i]);
        std::uint32_t cp = 0xFFFDU;
        if (c0 < 0x80U) {
            cp = c0;
            ++i;
        } else if ((c0 & 0xE0U) == 0xC0U && i + 1U < utf8.size()) {
            const auto c1 = static_cast<std::uint8_t>(utf8[i + 1U]);
            cp = ((c0 & 0x1FU) << 6U) | (c1 & 0x3FU);
            i += 2U;
        } else if ((c0 & 0xF0U) == 0xE0U && i + 2U < utf8.size()) {
            const auto c1 = static_cast<std::uint8_t>(utf8[i + 1U]);
            const auto c2 = static_cast<std::uint8_t>(utf8[i + 2U]);
            cp = ((c0 & 0x0FU) << 12U) | ((c1 & 0x3FU) << 6U) | (c2 & 0x3FU);
            i += 3U;
        } else if ((c0 & 0xF8U) == 0xF0U && i + 3U < utf8.size()) {
            const auto c1 = static_cast<std::uint8_t>(utf8[i + 1U]);
            const auto c2 = static_cast<std::uint8_t>(utf8[i + 2U]);
            const auto c3 = static_cast<std::uint8_t>(utf8[i + 3U]);
            cp = ((c0 & 0x07U) << 18U) | ((c1 & 0x3FU) << 12U) |
                ((c2 & 0x3FU) << 6U) | (c3 & 0x3FU);
            i += 4U;
        } else {
            ++i;
        }
        if constexpr (sizeof(wchar_t) == 2U) {
            if (cp <= 0xFFFFU) {
                result.push_back(static_cast<wchar_t>(cp));
            } else {
                const std::uint32_t adjusted = cp - 0x10000U;
                result.push_back(
                    static_cast<wchar_t>(0xD800U + (adjusted >> 10U)));
                result.push_back(
                    static_cast<wchar_t>(0xDC00U + (adjusted & 0x3FFU)));
            }
        } else {
            result.push_back(static_cast<wchar_t>(cp));
        }
    }
    return result;
}

std::string wide_to_utf8(std::wstring_view wide)
{
    std::string result;
    result.reserve(wide.size());
    for (std::size_t i = 0U; i < wide.size(); ++i) {
        std::uint32_t cp = static_cast<std::uint32_t>(wide[i]);
        if constexpr (sizeof(wchar_t) == 2U) {
            if (cp >= 0xD800U && cp <= 0xDBFFU && i + 1U < wide.size()) {
                const std::uint32_t low =
                    static_cast<std::uint32_t>(wide[i + 1U]);
                if (low >= 0xDC00U && low <= 0xDFFFU) {
                    cp = 0x10000U + (((cp - 0xD800U) << 10U) | (low - 0xDC00U));
                    ++i;
                }
            }
        }
        if (cp < 0x80U) {
            result.push_back(static_cast<char>(cp));
        } else if (cp < 0x800U) {
            result.push_back(static_cast<char>(0xC0U | (cp >> 6U)));
            result.push_back(static_cast<char>(0x80U | (cp & 0x3FU)));
        } else if (cp < 0x10000U) {
            result.push_back(static_cast<char>(0xE0U | (cp >> 12U)));
            result.push_back(static_cast<char>(0x80U | ((cp >> 6U) & 0x3FU)));
            result.push_back(static_cast<char>(0x80U | (cp & 0x3FU)));
        } else {
            result.push_back(static_cast<char>(0xF0U | (cp >> 18U)));
            result.push_back(static_cast<char>(0x80U | ((cp >> 12U) & 0x3FU)));
            result.push_back(static_cast<char>(0x80U | ((cp >> 6U) & 0x3FU)));
            result.push_back(static_cast<char>(0x80U | (cp & 0x3FU)));
        }
    }
    return result;
}

com::result create_portable_wic_bitmap_from_memory(
    std::uint32_t width,
    std::uint32_t height,
    com::guid_ref pixel_format,
    std::uint32_t stride,
    std::span<const std::byte> data,
    double dpi_x,
    double dpi_y,
    wic_bitmap_source** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    const std::uint32_t bpp = wic_pixel_bytes(pixel_format);
    if (width == 0U || height == 0U || bpp == 0U ||
        !std::isfinite(dpi_x) || !std::isfinite(dpi_y) ||
        dpi_x <= 0.0 || dpi_y <= 0.0) {
        return com::invalid_argument;
    }
    const std::uint64_t row_bytes = static_cast<std::uint64_t>(width) * bpp;
    const std::uint64_t required =
        static_cast<std::uint64_t>(stride) *
            static_cast<std::uint64_t>(height - 1U) +
        row_bytes;
    if (stride < row_bytes || data.size() < required) {
        return com::invalid_argument;
    }
    try {
        std::vector<std::byte> copy(
            data.begin(),
            data.begin() + static_cast<std::ptrdiff_t>(required));
        auto* created = new (std::nothrow) portable_wic_bitmap(
            width, height, pixel_format, stride, std::move(copy), dpi_x, dpi_y);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    } catch (const std::bad_alloc&) {
        return com::out_of_memory;
    }
}

com::result create_portable_wic_bitmap_from_encoded_image(
    std::span<const std::byte> encoded_bytes,
    wic_bitmap_source** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (encoded_bytes.empty()) {
        return com::invalid_argument;
    }
    const ::progpu::native::image::image_format fmt =
        ::progpu::native::image::detect_image_format(encoded_bytes);
    if (fmt == ::progpu::native::image::image_format::unknown) {
        return com::invalid_argument;
    }
    try {
        std::uint32_t width = 0U;
        std::uint32_t height = 0U;
        std::vector<std::byte> rgba;
        if (fmt == ::progpu::native::image::image_format::png) {
            ::progpu::native::image::png_decode_requirements req{};
            if (!::progpu::native::image::try_get_png_decode_requirements(
                    encoded_bytes, req)) {
                return com::invalid_argument;
            }
            std::vector<std::byte> compressed(req.compressed_bytes);
            std::vector<std::byte> filtered(req.filtered_bytes);
            rgba.resize(req.rgba_bytes);
            if (!::progpu::native::image::try_decode_png_rgba(
                    encoded_bytes, compressed, filtered, rgba, req)) {
                return failure;
            }
            width = req.width;
            height = req.height;
        } else {
            ::progpu::native::image::raster_image_size info{};
            if (!::progpu::native::image::try_get_raster_image_size(
                    encoded_bytes, info)) {
                return com::invalid_argument;
            }
            rgba.resize(info.rgba_bytes);
            if (!::progpu::native::image::try_decode_raster_image_rgba(
                    encoded_bytes, rgba)) {
                return failure;
            }
            width = info.width;
            height = info.height;
        }
        auto* created = new (std::nothrow) portable_wic_bitmap(
            width,
            height,
            wic_pixel_format_32bpp_rgba,
            width * 4U,
            std::move(rgba),
            96.0,
            96.0);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    } catch (const std::bad_alloc&) {
        return com::out_of_memory;
    }
}

com::result create_portable_wic_bitmap_lock(
    std::uint32_t width,
    std::uint32_t height,
    com::guid_ref pixel_format,
    std::uint32_t stride,
    std::uint8_t* data,
    std::uint32_t buffer_size,
    wic_bitmap_lock** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    const std::uint32_t bpp = wic_pixel_bytes(pixel_format);
    if (width == 0U || height == 0U || bpp == 0U || data == nullptr) {
        return com::invalid_argument;
    }
    const std::uint64_t row_bytes = static_cast<std::uint64_t>(width) * bpp;
    const std::uint64_t required =
        static_cast<std::uint64_t>(stride) *
            static_cast<std::uint64_t>(height - 1U) +
        row_bytes;
    if (stride < row_bytes || buffer_size < required) {
        return com::invalid_argument;
    }
    auto* created = new (std::nothrow) portable_wic_bitmap_lock(
        width, height, pixel_format, stride, data, buffer_size);
    if (created == nullptr) {
        return com::out_of_memory;
    }
    *value = created;
    return com::ok;
}

com::result create_portable_rendering_parameters(
    float gamma_value,
    float enhanced_contrast,
    float clear_type_level,
    pixel_geometry pixel_geometry_value,
    rendering_mode rendering_mode_value,
    rendering_parameters** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (!std::isfinite(gamma_value) || gamma_value <= 0.0F ||
        !std::isfinite(enhanced_contrast) || enhanced_contrast < 0.0F ||
        !std::isfinite(clear_type_level) || clear_type_level < 0.0F ||
        clear_type_level > 1.0F) {
        return com::invalid_argument;
    }
    auto* created = new (std::nothrow) portable_rendering_parameters(
        gamma_value,
        enhanced_contrast,
        clear_type_level,
        pixel_geometry_value,
        rendering_mode_value);
    if (created == nullptr) {
        return com::out_of_memory;
    }
    *value = created;
    return com::ok;
}

com::result create_portable_font_face_from_bytes(
    std::span<const std::byte> font_bytes,
    std::uint32_t face_index,
    font_face** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (font_bytes.empty()) {
        return com::invalid_argument;
    }
    try {
        std::vector<std::byte> owned(font_bytes.begin(), font_bytes.end());
        text::sfnt_font_view view{};
        if (!text::sfnt_font_view::try_create(owned, face_index, view)) {
            return com::invalid_argument;
        }
        text::sfnt_header_metrics head{};
        text::sfnt_horizontal_header_metrics hhea{};
        std::uint16_t glyph_count = 0U;
        if (!view.try_get_header_metrics(head) ||
            !view.try_get_horizontal_header_metrics(hhea) ||
            !view.try_get_glyph_count(glyph_count)) {
            return com::invalid_argument;
        }
        auto* created = new (std::nothrow) portable_font_face(
            std::move(owned), face_index, view, head, hhea, glyph_count);
        if (created == nullptr) {
            return com::out_of_memory;
        }
        *value = created;
        return com::ok;
    } catch (const std::bad_alloc&) {
        return com::out_of_memory;
    }
}

com::result create_portable_text_format(
    font_face* face,
    float font_size,
    const portable_text_format_options* options,
    text_format** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if (face == nullptr || !std::isfinite(font_size) || font_size <= 0.0F) {
        return com::invalid_argument;
    }
    const portable_text_format_options actual =
        options != nullptr ? *options : portable_text_format_options{};
    auto* created = new (std::nothrow)
        portable_text_format(face, font_size, actual);
    if (created == nullptr) {
        return com::out_of_memory;
    }
    *value = reinterpret_cast<text_format*>(
        static_cast<portable_text_layout_factory*>(created));
    return com::ok;
}

com::result create_portable_text_layout(
    const wchar_t* text,
    std::uint32_t text_length,
    font_face* face,
    float font_size,
    float maximum_width,
    float maximum_height,
    const portable_text_format_options* options,
    text_layout** value) noexcept
{
    if (value == nullptr) {
        return com::pointer_error;
    }
    *value = nullptr;
    if ((text_length > 0U && text == nullptr) || face == nullptr ||
        !std::isfinite(font_size) || font_size <= 0.0F ||
        !std::isfinite(maximum_width) || maximum_width < 0.0F ||
        !std::isfinite(maximum_height) || maximum_height < 0.0F) {
        return com::invalid_argument;
    }
    try {
        auto* created = new (std::nothrow) portable_text_layout_impl{};
        if (created == nullptr) {
            return com::out_of_memory;
        }
        created->vtable = portable_text_layout_impl::static_vtable();
        created->face = com::pointer<font_face>(face);
        if (text_length > 0U) {
            created->text.assign(text, text_length);
        }
        created->font_size = font_size;
        created->max_width = maximum_width;
        created->max_height = maximum_height;
        created->options =
            options != nullptr ? *options : portable_text_format_options{};
        *value = reinterpret_cast<text_layout*>(created);
        return com::ok;
    } catch (const std::bad_alloc&) {
        return com::out_of_memory;
    }
}

com::reference_count_value release_portable_text_layout(
    text_layout* layout) noexcept
{
    if (layout == nullptr) {
        return 0U;
    }
    const portable_text_layout_vtable* vtable = nullptr;
    std::memcpy(&vtable, layout, sizeof(vtable));
    if (vtable == nullptr || vtable->release == nullptr) {
        return 0U;
    }
    return vtable->release(layout);
}

} // namespace progpu::native::direct2d::compat
