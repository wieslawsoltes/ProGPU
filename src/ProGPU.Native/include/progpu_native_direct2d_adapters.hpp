#pragma once

#include "progpu_native_direct2d_compat.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <string_view>

namespace progpu::native::direct2d::compat {

/* Cross-platform UTF-16 / UTF-8 <-> wchar_t helpers. On Windows wchar_t is
 * 16-bit UTF-16; on Linux/macOS/WASM wchar_t is 32-bit UTF-32. */
[[nodiscard]] std::wstring utf16_to_wide(std::u16string_view utf16);
[[nodiscard]] std::u16string wide_to_utf16(std::wstring_view wide);
[[nodiscard]] std::wstring utf8_to_wide(std::string_view utf8);
[[nodiscard]] std::string wide_to_utf8(std::wstring_view wide);

/* Portable WIC bitmap source & lock adapters usable on every platform. */
[[nodiscard]] com::result create_portable_wic_bitmap_from_memory(
    std::uint32_t width,
    std::uint32_t height,
    com::guid_ref pixel_format,
    std::uint32_t stride,
    std::span<const std::byte> data,
    double dpi_x,
    double dpi_y,
    wic_bitmap_source** value) noexcept;

[[nodiscard]] com::result create_portable_wic_bitmap_from_encoded_image(
    std::span<const std::byte> encoded_bytes,
    wic_bitmap_source** value) noexcept;

[[nodiscard]] com::result create_portable_wic_bitmap_lock(
    std::uint32_t width,
    std::uint32_t height,
    com::guid_ref pixel_format,
    std::uint32_t stride,
    std::uint8_t* data,
    std::uint32_t buffer_size,
    wic_bitmap_lock** value) noexcept;

/* Portable DirectWrite adapters backed by progpu_native_text SFNT parsing. */
struct portable_text_format_options final {
    bool word_wrap = true;
    bool underline = false;
    bool strikethrough = false;
    std::uint32_t reading_direction = 0U; // 0=LTR, 1=RTL, 2=TTB, 3=BTT
    std::uint32_t flow_direction = 0U;    // 0=TTB, 1=BTT, 2=LTR, 3=RTL
    std::uint32_t text_alignment = 0U;    // 0=leading, 1=trailing, 2=center
    std::uint32_t paragraph_alignment = 0U; // 0=near, 1=far, 2=center
    float line_spacing_multiplier = 1.2F;
};

[[nodiscard]] com::result create_portable_rendering_parameters(
    float gamma_value,
    float enhanced_contrast,
    float clear_type_level,
    pixel_geometry pixel_geometry_value,
    rendering_mode rendering_mode_value,
    rendering_parameters** value) noexcept;

[[nodiscard]] com::result create_portable_font_face_from_bytes(
    std::span<const std::byte> font_bytes,
    std::uint32_t face_index,
    font_face** value) noexcept;

[[nodiscard]] com::result create_portable_text_format(
    font_face* face,
    float font_size,
    const portable_text_format_options* options,
    text_format** value) noexcept;

[[nodiscard]] com::result create_portable_text_layout(
    const wchar_t* text,
    std::uint32_t text_length,
    font_face* face,
    float font_size,
    float maximum_width,
    float maximum_height,
    const portable_text_format_options* options,
    text_layout** value) noexcept;

com::reference_count_value release_portable_text_layout(
    text_layout* layout) noexcept;

} // namespace progpu::native::direct2d::compat
