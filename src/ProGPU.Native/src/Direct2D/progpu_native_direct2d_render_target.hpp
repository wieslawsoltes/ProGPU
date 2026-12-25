#pragma once

#include "progpu_native_direct2d_compat.hpp"

namespace progpu::native::direct2d::compat::detail {

[[nodiscard]] com::result create_scene_render_target(
    factory* owner,
    const scene_render_target_properties* properties,
    render_target** value) noexcept;

[[nodiscard]] com::result create_formatted_scene_render_target(
    factory* owner,
    const scene_render_target_properties* properties,
    const pixel_format* format,
    render_target** value) noexcept;

[[nodiscard]] com::result create_bitmap1(
    factory* owner,
    float default_dpi_x,
    float default_dpi_y,
    size_u size,
    const void* source_data,
    std::uint32_t pitch,
    const bitmap_properties1* properties,
    bitmap1** value) noexcept;

[[nodiscard]] com::result create_bitmap_from_wic_bitmap1(
    factory* owner,
    float default_dpi_x,
    float default_dpi_y,
    com::unknown* source,
    const bitmap_properties1* properties,
    bitmap1** value) noexcept;

[[nodiscard]] com::result create_bitmap_brush1(
    factory* owner,
    bitmap* source,
    const bitmap_brush_properties1* bitmap_properties_value,
    const brush_properties* properties,
    bitmap_brush1** value) noexcept;

[[nodiscard]] com::result create_gradient_stop_collection1(
    factory* owner,
    const gradient_stop* stops,
    std::uint32_t stop_count,
    color_space pre_interpolation_space,
    color_space post_interpolation_space,
    buffer_precision precision,
    extend_mode extend,
    color_interpolation_mode interpolation_mode_value,
    gradient_stop_collection1** value) noexcept;

} // namespace progpu::native::direct2d::compat::detail
