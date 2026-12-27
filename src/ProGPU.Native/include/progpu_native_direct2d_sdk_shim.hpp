#pragma once

/* Opt-in cross-platform Direct2D 1.0 / 1.1 SDK compatibility shim.
 * On non-Windows platforms (or when PROGPU_DIRECT2D_FORCE_PORTABLE_SHIM is
 * defined), exposes familiar ID2D1*, D2D1_*, D2D1::* and D2D1CreateFactory
 * symbols mapped directly onto progpu::native::direct2d::compat. */

#include "progpu_native_direct2d_adapters.hpp"
#include "progpu_native_direct2d_compat.hpp"

#include <cmath>
#include <cstdint>

#if !defined(_WIN32) || defined(PROGPU_DIRECT2D_FORCE_PORTABLE_SHIM)

using HRESULT = progpu::native::com::result;
using IID = progpu::native::com::guid;
using REFIID = progpu::native::com::guid_ref;
using CLSID = progpu::native::com::guid;
using REFCLSID = progpu::native::com::guid_ref;
using IUnknown = progpu::native::com::unknown;

using D2D1_POINT_2F = progpu::native::direct2d::compat::point_2f;
using D2D1_POINT_2U = progpu::native::direct2d::compat::point_2u;
using D2D1_RECT_F = progpu::native::direct2d::compat::rectangle_f;
using D2D1_RECT_U = progpu::native::direct2d::compat::rectangle_u;
using D2D1_SIZE_F = progpu::native::direct2d::compat::size_f;
using D2D1_SIZE_U = progpu::native::direct2d::compat::size_u;
using D2D1_COLOR_F = progpu::native::direct2d::compat::color_f;
using D2D1_MATRIX_3X2_F = progpu::native::direct2d::compat::matrix_3x2_f;
using D2D1_MATRIX_4X4_F = progpu::native::direct2d::compat::matrix_4x4_f;
using D2D1_MATRIX_5X4_F = progpu::native::direct2d::compat::matrix_5x4_f;
using D2D1_ELLIPSE = progpu::native::direct2d::compat::ellipse;
using D2D1_ROUNDED_RECT = progpu::native::direct2d::compat::rounded_rectangle;
using D2D1_BEZIER_SEGMENT = progpu::native::direct2d::compat::bezier_segment;
using D2D1_QUADRATIC_BEZIER_SEGMENT =
    progpu::native::direct2d::compat::quadratic_bezier_segment;
using D2D1_ARC_SEGMENT = progpu::native::direct2d::compat::arc_segment;
using D2D1_BRUSH_PROPERTIES =
    progpu::native::direct2d::compat::brush_properties;
using D2D1_GRADIENT_STOP = progpu::native::direct2d::compat::gradient_stop;
using D2D1_LINEAR_GRADIENT_BRUSH_PROPERTIES =
    progpu::native::direct2d::compat::linear_gradient_brush_properties;
using D2D1_RADIAL_GRADIENT_BRUSH_PROPERTIES =
    progpu::native::direct2d::compat::radial_gradient_brush_properties;
using D2D1_PIXEL_FORMAT = progpu::native::direct2d::compat::pixel_format;
using D2D1_BITMAP_PROPERTIES =
    progpu::native::direct2d::compat::bitmap_properties;
using D2D1_BITMAP_PROPERTIES1 =
    progpu::native::direct2d::compat::bitmap_properties1;
using D2D1_BITMAP_BRUSH_PROPERTIES =
    progpu::native::direct2d::compat::bitmap_brush_properties;
using D2D1_BITMAP_BRUSH_PROPERTIES1 =
    progpu::native::direct2d::compat::bitmap_brush_properties1;
using D2D1_IMAGE_BRUSH_PROPERTIES =
    progpu::native::direct2d::compat::image_brush_properties;
using D2D1_STROKE_STYLE_PROPERTIES =
    progpu::native::direct2d::compat::stroke_style_properties;
using D2D1_STROKE_STYLE_PROPERTIES1 =
    progpu::native::direct2d::compat::stroke_style_properties1;
using D2D1_LAYER_PARAMETERS =
    progpu::native::direct2d::compat::layer_parameters;
using D2D1_LAYER_PARAMETERS1 =
    progpu::native::direct2d::compat::layer_parameters1;
using D2D1_POINT_DESCRIPTION =
    progpu::native::direct2d::compat::point_description;
using D2D1_MAPPED_RECT = progpu::native::direct2d::compat::mapped_rect;

using ID2D1Resource = progpu::native::direct2d::compat::resource;
using ID2D1Image = progpu::native::direct2d::compat::image;
using ID2D1Multithread = progpu::native::direct2d::compat::multithread;
using ID2D1Factory = progpu::native::direct2d::compat::factory;
using ID2D1Factory1 = progpu::native::direct2d::compat::factory1;
using ID2D1Device = progpu::native::direct2d::compat::device;
using ID2D1DeviceContext = progpu::native::direct2d::compat::device_context;
using ID2D1RenderTarget = progpu::native::direct2d::compat::render_target;
using ID2D1BitmapRenderTarget =
    progpu::native::direct2d::compat::bitmap_render_target;
using ID2D1Bitmap = progpu::native::direct2d::compat::bitmap;
using ID2D1Bitmap1 = progpu::native::direct2d::compat::bitmap1;
using ID2D1ColorContext = progpu::native::direct2d::compat::color_context;
using ID2D1Brush = progpu::native::direct2d::compat::brush;
using ID2D1SolidColorBrush =
    progpu::native::direct2d::compat::solid_color_brush;
using ID2D1LinearGradientBrush =
    progpu::native::direct2d::compat::linear_gradient_brush;
using ID2D1RadialGradientBrush =
    progpu::native::direct2d::compat::radial_gradient_brush;
using ID2D1BitmapBrush = progpu::native::direct2d::compat::bitmap_brush;
using ID2D1BitmapBrush1 = progpu::native::direct2d::compat::bitmap_brush1;
using ID2D1ImageBrush = progpu::native::direct2d::compat::image_brush;
using ID2D1GradientStopCollection =
    progpu::native::direct2d::compat::gradient_stop_collection;
using ID2D1GradientStopCollection1 =
    progpu::native::direct2d::compat::gradient_stop_collection1;
using ID2D1Geometry = progpu::native::direct2d::compat::geometry;
using ID2D1RectangleGeometry =
    progpu::native::direct2d::compat::rectangle_geometry;
using ID2D1RoundedRectangleGeometry =
    progpu::native::direct2d::compat::rounded_rectangle_geometry;
using ID2D1EllipseGeometry = progpu::native::direct2d::compat::ellipse_geometry;
using ID2D1GeometryGroup = progpu::native::direct2d::compat::geometry_group;
using ID2D1TransformedGeometry =
    progpu::native::direct2d::compat::transformed_geometry;
using ID2D1PathGeometry = progpu::native::direct2d::compat::path_geometry;
using ID2D1PathGeometry1 = progpu::native::direct2d::compat::path_geometry1;
using ID2D1SimplifiedGeometrySink =
    progpu::native::direct2d::compat::simplified_geometry_sink;
using ID2D1GeometrySink = progpu::native::direct2d::compat::geometry_sink;
using ID2D1TessellationSink =
    progpu::native::direct2d::compat::tessellation_sink;
using ID2D1Mesh = progpu::native::direct2d::compat::mesh;
using ID2D1Layer = progpu::native::direct2d::compat::layer;
using ID2D1StrokeStyle = progpu::native::direct2d::compat::stroke_style;
using ID2D1StrokeStyle1 = progpu::native::direct2d::compat::stroke_style1;
using ID2D1DrawingStateBlock =
    progpu::native::direct2d::compat::drawing_state_block;
using ID2D1DrawingStateBlock1 =
    progpu::native::direct2d::compat::drawing_state_block1;
using ID2D1Properties = progpu::native::direct2d::compat::properties;
using ID2D1Effect = progpu::native::direct2d::compat::effect;
using ID2D1CommandSink = progpu::native::direct2d::compat::command_sink;
using ID2D1CommandList = progpu::native::direct2d::compat::command_list;

enum D2D1_FACTORY_TYPE : std::uint32_t {
    D2D1_FACTORY_TYPE_SINGLE_THREADED = 0U,
    D2D1_FACTORY_TYPE_MULTI_THREADED = 1U
};

struct D2D1_FACTORY_OPTIONS final {
    std::uint32_t debugLevel = 0U;
};

inline HRESULT D2D1CreateFactory(
    D2D1_FACTORY_TYPE,
    REFIID riid,
    const D2D1_FACTORY_OPTIONS*,
    void** ppIFactory) noexcept
{
    if (ppIFactory == nullptr) {
        return progpu::native::com::pointer_error;
    }
    *ppIFactory = nullptr;
    progpu::native::com::pointer<ID2D1Factory1> factory;
    const HRESULT status =
        progpu::native::direct2d::compat::create_factory1(factory.put());
    if (progpu::native::com::failed(status)) {
        return status;
    }
    return factory->QueryInterface(riid, ppIFactory);
}

namespace D2D1 {

inline constexpr D2D1_POINT_2F Point2F(float x = 0.0F, float y = 0.0F) noexcept
{
    return {x, y};
}

inline constexpr D2D1_RECT_F RectF(
    float left = 0.0F,
    float top = 0.0F,
    float right = 0.0F,
    float bottom = 0.0F) noexcept
{
    return {left, top, right, bottom};
}

inline constexpr D2D1_SIZE_F SizeF(
    float width = 0.0F,
    float height = 0.0F) noexcept
{
    return {width, height};
}

inline constexpr D2D1_SIZE_U SizeU(
    std::uint32_t width = 0U,
    std::uint32_t height = 0U) noexcept
{
    return {width, height};
}

inline constexpr D2D1_COLOR_F ColorF(
    float r,
    float g,
    float b,
    float a = 1.0F) noexcept
{
    return {r, g, b, a};
}

inline constexpr D2D1_COLOR_F ColorF(
    std::uint32_t rgb,
    float a = 1.0F) noexcept
{
    return {
        static_cast<float>((rgb >> 16U) & 0xFFU) / 255.0F,
        static_cast<float>((rgb >> 8U) & 0xFFU) / 255.0F,
        static_cast<float>(rgb & 0xFFU) / 255.0F,
        a};
}

inline constexpr D2D1_ELLIPSE Ellipse(
    D2D1_POINT_2F center,
    float radiusX,
    float radiusY) noexcept
{
    return {center, radiusX, radiusY};
}

inline constexpr D2D1_ROUNDED_RECT RoundedRect(
    const D2D1_RECT_F& rect,
    float radiusX,
    float radiusY) noexcept
{
    return {rect, radiusX, radiusY};
}

struct Matrix3x2F final {
    static constexpr D2D1_MATRIX_3X2_F Identity() noexcept
    {
        return {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    }

    static constexpr D2D1_MATRIX_3X2_F Translation(float x, float y) noexcept
    {
        return {1.0F, 0.0F, 0.0F, 1.0F, x, y};
    }

    static constexpr D2D1_MATRIX_3X2_F Scale(
        float sx,
        float sy,
        D2D1_POINT_2F center = {0.0F, 0.0F}) noexcept
    {
        return {sx, 0.0F, 0.0F, sy, center.x * (1.0F - sx), center.y * (1.0F - sy)};
    }

    static D2D1_MATRIX_3X2_F Rotation(
        float angle_degrees,
        D2D1_POINT_2F center = {0.0F, 0.0F}) noexcept
    {
        const float radians = angle_degrees * (3.14159265358979323846F / 180.0F);
        const float c = std::cos(radians);
        const float s = std::sin(radians);
        return {
            c,
            s,
            -s,
            c,
            center.x - center.x * c + center.y * s,
            center.y - center.x * s - center.y * c};
    }
};

} // namespace D2D1

#endif
