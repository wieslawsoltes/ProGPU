#include "progpu_native_direct2d_portable.h"

#include "progpu_native_direct2d_adapters.hpp"
#include "progpu_native_direct2d_compat.hpp"

#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <new>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace com = progpu::native::com;
namespace compat = progpu::native::direct2d::compat;
namespace d2d_core = progpu::native::direct2d::core;

struct progpu_native_d2d_portable_factory final {
    com::pointer<compat::factory1> value;
};

struct progpu_native_d2d_portable_device final {
    com::pointer<compat::device> value;
};

struct progpu_native_d2d_portable_device_context final {
    com::pointer<compat::device_context> value;
};

struct progpu_native_d2d_portable_brush final {
    com::pointer<compat::brush> value;
};

struct progpu_native_d2d_portable_bitmap final {
    com::pointer<compat::bitmap1> value;
};

struct progpu_native_d2d_portable_command_list final {
    com::pointer<compat::command_list> value;
};

struct progpu_native_d2d_portable_effect final {
    com::pointer<compat::effect> value;
};

struct progpu_native_d2d_portable_path_geometry final {
    com::pointer<compat::path_geometry1> value;
    com::pointer<compat::geometry_sink> sink;
};

struct progpu_native_d2d_portable_stroke_style final {
    com::pointer<compat::stroke_style1> value;
};

struct progpu_native_d2d_portable_layer final {
    com::pointer<compat::layer> value;
};

struct progpu_native_d2d_portable_font_face final {
    com::pointer<compat::font_face> value;
};

namespace {

inline void write_hresult(int32_t* out_hresult, com::result hr) noexcept {
    if (out_hresult != nullptr) {
        *out_hresult = static_cast<int32_t>(hr);
    }
}

[[nodiscard]] progpu_native_d2d_portable_status status_from_hresult(
    com::result hr) noexcept {
    if (com::succeeded(hr)) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
    }
    if (hr == com::invalid_argument || hr == com::pointer_error) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    if (hr == com::out_of_memory) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    if (hr == compat::wrong_state || hr == compat::wrong_factory ||
        hr == compat::render_target_has_layer_or_cliprect) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_WRONG_STATE;
    }
    if (hr == compat::not_implemented || hr == com::no_interface) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_NOT_IMPLEMENTED;
    }
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_FAILED;
}

[[nodiscard]] compat::color_f to_color(
    const progpu_native_d2d_portable_color& value) noexcept {
    return compat::color_f{value.r, value.g, value.b, value.a};
}

[[nodiscard]] compat::point_2f to_point(
    const progpu_native_d2d_portable_point& value) noexcept {
    return compat::point_2f{value.x, value.y};
}

[[nodiscard]] compat::rectangle_f to_rect(
    const progpu_native_d2d_portable_rect& value) noexcept {
    return compat::rectangle_f{
        value.left,
        value.top,
        value.right,
        value.bottom};
}

[[nodiscard]] compat::matrix_3x2_f to_matrix(
    const progpu_native_d2d_portable_matrix_3x2* value) noexcept {
    if (value == nullptr) {
        return compat::matrix_3x2_f{1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    }
    return compat::matrix_3x2_f{
        value->m11,
        value->m12,
        value->m21,
        value->m22,
        value->m31,
        value->m32};
}

[[nodiscard]] com::guid to_guid(
    const progpu_native_d2d_portable_guid& value) noexcept {
    return com::guid{
        value.data1,
        value.data2,
        value.data3,
        {
            value.data4[0],
            value.data4[1],
            value.data4[2],
            value.data4[3],
            value.data4[4],
            value.data4[5],
            value.data4[6],
            value.data4[7],
        }};
}

[[nodiscard]] compat::brush_properties to_brush_properties(
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform) noexcept {
    return compat::brush_properties{opacity, to_matrix(transform)};
}

} // namespace

extern "C" {

uint32_t progpu_native_direct2d_portable_get_abi_version(void) {
    return PROGPU_NATIVE_DIRECT2D_PORTABLE_ABI_VERSION;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_factory_create(
    progpu_native_d2d_portable_factory** out_factory,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (out_factory == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_factory = nullptr;
    com::pointer<compat::factory1> raw;
    const com::result hr = compat::create_factory1(raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_factory{
        std::move(raw)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_factory = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

void progpu_native_d2d_portable_factory_destroy(
    progpu_native_d2d_portable_factory* factory) {
    delete factory;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_device_create(
    progpu_native_d2d_portable_factory* factory,
    progpu_native_d2d_portable_device** out_device,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (factory == nullptr || factory->value.get() == nullptr ||
        out_device == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_device = nullptr;
    com::pointer<compat::device> raw;
    const com::result hr = factory->value->CreateDevice(nullptr, raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper =
        new (std::nothrow) progpu_native_d2d_portable_device{std::move(raw)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_device = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

void progpu_native_d2d_portable_device_destroy(
    progpu_native_d2d_portable_device* device) {
    delete device;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_for_scene(
    progpu_native_d2d_portable_device* device,
    uint64_t scene_id,
    uint64_t generation,
    uint32_t pixel_width,
    uint32_t pixel_height,
    float dpi_x,
    float dpi_y,
    uint32_t dxgi_format,
    uint32_t alpha_mode,
    progpu_native_d2d_portable_device_context** out_dc,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (device == nullptr || device->value.get() == nullptr ||
        out_dc == nullptr || scene_id == 0U || generation == 0U ||
        pixel_width == 0U || pixel_height == 0U) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_dc = nullptr;
    const compat::scene_render_target_properties properties{
        pixel_width,
        pixel_height,
        dpi_x,
        dpi_y,
        scene_id,
        generation};
    compat::pixel_format format{
        dxgi_format,
        static_cast<compat::alpha_mode>(alpha_mode)};
    const compat::pixel_format* format_ptr =
        (dxgi_format != 0U || alpha_mode != 0U) ? &format : nullptr;
    com::pointer<compat::device_context> raw;
    const com::result hr = compat::create_scene_device_context(
        device->value.get(),
        &properties,
        format_ptr,
        raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_device_context{
        std::move(raw)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_dc = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

void progpu_native_d2d_portable_dc_destroy(
    progpu_native_d2d_portable_device_context* dc) {
    delete dc;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_begin_draw(
    progpu_native_d2d_portable_device_context* dc) {
    if (dc == nullptr || dc->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->BeginDraw();
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_end_draw(
    progpu_native_d2d_portable_device_context* dc,
    uint64_t* out_tag1,
    uint64_t* out_tag2,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    std::uint64_t tag1 = 0U;
    std::uint64_t tag2 = 0U;
    const com::result hr = dc->value->EndDraw(&tag1, &tag2);
    if (out_tag1 != nullptr) {
        *out_tag1 = tag1;
    }
    if (out_tag2 != nullptr) {
        *out_tag2 = tag2;
    }
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_clear(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_color* color) {
    if (dc == nullptr || dc->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    compat::color_f converted{};
    const compat::color_f* color_ptr = nullptr;
    if (color != nullptr) {
        converted = to_color(*color);
        color_ptr = &converted;
    }
    dc->value->Clear(color_ptr);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_transform(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_matrix_3x2* transform) {
    if (dc == nullptr || dc->value.get() == nullptr || transform == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::matrix_3x2_f matrix = to_matrix(transform);
    dc->value->SetTransform(&matrix);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_transform(
    const progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_matrix_3x2* out_transform) {
    if (dc == nullptr || dc->value.get() == nullptr ||
        out_transform == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    compat::matrix_3x2_f matrix{};
    dc->value->GetTransform(&matrix);
    out_transform->m11 = matrix.m11;
    out_transform->m12 = matrix.m12;
    out_transform->m21 = matrix.m21;
    out_transform->m22 = matrix.m22;
    out_transform->m31 = matrix.m31;
    out_transform->m32 = matrix.m32;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_antialias_mode(
    progpu_native_d2d_portable_device_context* dc,
    uint32_t antialias_mode) {
    if (dc == nullptr || dc->value.get() == nullptr || antialias_mode > 1U) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->SetAntialiasMode(
        static_cast<compat::antialias_mode>(antialias_mode));
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_text_antialias_mode(
    progpu_native_d2d_portable_device_context* dc,
    uint32_t text_antialias_mode) {
    if (dc == nullptr || dc->value.get() == nullptr ||
        text_antialias_mode > 3U) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->SetTextAntialiasMode(
        static_cast<compat::text_antialias_mode>(text_antialias_mode));
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_unit_mode(
    progpu_native_d2d_portable_device_context* dc,
    uint32_t unit_mode) {
    if (dc == nullptr || dc->value.get() == nullptr || unit_mode > 1U) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->SetUnitMode(static_cast<compat::unit_mode>(unit_mode));
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_unit_mode(
    const progpu_native_d2d_portable_device_context* dc,
    uint32_t* out_unit_mode) {
    if (dc == nullptr || dc->value.get() == nullptr ||
        out_unit_mode == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_unit_mode = static_cast<uint32_t>(dc->value->GetUnitMode());
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_primitive_blend(
    progpu_native_d2d_portable_device_context* dc,
    uint32_t primitive_blend) {
    if (dc == nullptr || dc->value.get() == nullptr || primitive_blend > 4U) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->SetPrimitiveBlend(
        static_cast<compat::primitive_blend>(primitive_blend));
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_primitive_blend(
    const progpu_native_d2d_portable_device_context* dc,
    uint32_t* out_primitive_blend) {
    if (dc == nullptr || dc->value.get() == nullptr ||
        out_primitive_blend == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_primitive_blend =
        static_cast<uint32_t>(dc->value->GetPrimitiveBlend());
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_dpi(
    progpu_native_d2d_portable_device_context* dc,
    float dpi_x,
    float dpi_y) {
    if (dc == nullptr || dc->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->SetDpi(dpi_x, dpi_y);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_dpi(
    const progpu_native_d2d_portable_device_context* dc,
    float* out_dpi_x,
    float* out_dpi_y) {
    if (dc == nullptr || dc->value.get() == nullptr ||
        out_dpi_x == nullptr || out_dpi_y == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->GetDpi(out_dpi_x, out_dpi_y);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_tags(
    progpu_native_d2d_portable_device_context* dc,
    uint64_t tag1,
    uint64_t tag2) {
    if (dc == nullptr || dc->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->SetTags(tag1, tag2);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_tags(
    const progpu_native_d2d_portable_device_context* dc,
    uint64_t* out_tag1,
    uint64_t* out_tag2) {
    if (dc == nullptr || dc->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->GetTags(out_tag1, out_tag2);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_push_axis_aligned_clip(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* clip_rect,
    uint32_t antialias_mode) {
    if (dc == nullptr || dc->value.get() == nullptr || clip_rect == nullptr ||
        antialias_mode > 1U) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::rectangle_f rect = to_rect(*clip_rect);
    dc->value->PushAxisAlignedClip(
        &rect,
        static_cast<compat::antialias_mode>(antialias_mode));
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_pop_axis_aligned_clip(
    progpu_native_d2d_portable_device_context* dc) {
    if (dc == nullptr || dc->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->PopAxisAlignedClip();
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_layer(
    progpu_native_d2d_portable_device_context* dc,
    float width,
    float height,
    progpu_native_d2d_portable_layer** out_layer,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr || out_layer == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_layer = nullptr;
    compat::size_f size{width, height};
    const compat::size_f* size_ptr =
        (width > 0.0F || height > 0.0F) ? &size : nullptr;
    com::pointer<compat::layer> raw;
    const com::result hr = dc->value->CreateLayer(size_ptr, raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper =
        new (std::nothrow) progpu_native_d2d_portable_layer{std::move(raw)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_layer = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

void progpu_native_d2d_portable_layer_destroy(
    progpu_native_d2d_portable_layer* layer) {
    delete layer;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_push_layer(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* content_bounds,
    progpu_native_d2d_portable_path_geometry* geometric_mask,
    uint32_t mask_antialias_mode,
    const progpu_native_d2d_portable_matrix_3x2* mask_transform,
    float opacity,
    progpu_native_d2d_portable_brush* opacity_brush,
    uint32_t layer_options,
    progpu_native_d2d_portable_layer* layer) {
    if (dc == nullptr || dc->value.get() == nullptr ||
        mask_antialias_mode > 1U) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    compat::layer_parameters1 params{};
    if (content_bounds != nullptr) {
        params.content_bounds = to_rect(*content_bounds);
    } else {
        const float max_v = std::numeric_limits<float>::max();
        params.content_bounds =
            compat::rectangle_f{-max_v, -max_v, max_v, max_v};
    }
    params.geometric_mask =
        geometric_mask != nullptr ? geometric_mask->value.get() : nullptr;
    params.mask_antialias_mode =
        static_cast<compat::antialias_mode>(mask_antialias_mode);
    params.mask_transform = to_matrix(mask_transform);
    params.opacity = opacity;
    params.opacity_brush =
        opacity_brush != nullptr ? opacity_brush->value.get() : nullptr;
    params.options = static_cast<compat::layer_options1>(layer_options);
    dc->value->PushLayer1(
        &params,
        layer != nullptr ? layer->value.get() : nullptr);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_pop_layer(
    progpu_native_d2d_portable_device_context* dc) {
    if (dc == nullptr || dc->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->PopLayer();
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_solid_color_brush(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_color* color,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr || color == nullptr ||
        out_brush == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_brush = nullptr;
    const compat::color_f converted = to_color(*color);
    const compat::brush_properties props =
        to_brush_properties(opacity, transform);
    com::pointer<compat::solid_color_brush> raw;
    const com::result hr =
        dc->value->CreateSolidColorBrush(&converted, &props, raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    com::pointer<compat::brush> base_brush;
    base_brush.attach(raw.detach());
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_brush{
        std::move(base_brush)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_brush = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_linear_gradient_brush(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_point start_point,
    progpu_native_d2d_portable_point end_point,
    const progpu_native_d2d_portable_gradient_stop* stops,
    uint32_t stop_count,
    uint32_t gamma_mode,
    uint32_t extend_mode,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr || stops == nullptr ||
        stop_count == 0U || out_brush == nullptr || gamma_mode > 1U ||
        extend_mode > 2U) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_brush = nullptr;
    std::vector<compat::gradient_stop> compat_stops;
    try {
        compat_stops.reserve(stop_count);
        for (uint32_t index = 0U; index < stop_count; ++index) {
            compat_stops.push_back(compat::gradient_stop{
                stops[index].position,
                to_color(stops[index].color)});
        }
    } catch (const std::bad_alloc&) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    com::pointer<compat::gradient_stop_collection> collection;
    com::result hr = dc->value->CreateGradientStopCollection(
        compat_stops.data(),
        stop_count,
        static_cast<compat::gamma>(gamma_mode),
        static_cast<compat::extend_mode>(extend_mode),
        collection.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    const compat::linear_gradient_brush_properties grad_props{
        to_point(start_point),
        to_point(end_point)};
    const compat::brush_properties brush_props =
        to_brush_properties(opacity, transform);
    com::pointer<compat::linear_gradient_brush> raw;
    hr = dc->value->CreateLinearGradientBrush(
        &grad_props,
        &brush_props,
        collection.get(),
        raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    com::pointer<compat::brush> base_brush;
    base_brush.attach(raw.detach());
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_brush{
        std::move(base_brush)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_brush = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_radial_gradient_brush(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_point center,
    progpu_native_d2d_portable_point origin_offset,
    float radius_x,
    float radius_y,
    const progpu_native_d2d_portable_gradient_stop* stops,
    uint32_t stop_count,
    uint32_t gamma_mode,
    uint32_t extend_mode,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr || stops == nullptr ||
        stop_count == 0U || out_brush == nullptr || gamma_mode > 1U ||
        extend_mode > 2U) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_brush = nullptr;
    std::vector<compat::gradient_stop> compat_stops;
    try {
        compat_stops.reserve(stop_count);
        for (uint32_t index = 0U; index < stop_count; ++index) {
            compat_stops.push_back(compat::gradient_stop{
                stops[index].position,
                to_color(stops[index].color)});
        }
    } catch (const std::bad_alloc&) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    com::pointer<compat::gradient_stop_collection> collection;
    com::result hr = dc->value->CreateGradientStopCollection(
        compat_stops.data(),
        stop_count,
        static_cast<compat::gamma>(gamma_mode),
        static_cast<compat::extend_mode>(extend_mode),
        collection.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    const compat::radial_gradient_brush_properties grad_props{
        to_point(center),
        to_point(origin_offset),
        radius_x,
        radius_y};
    const compat::brush_properties brush_props =
        to_brush_properties(opacity, transform);
    com::pointer<compat::radial_gradient_brush> raw;
    hr = dc->value->CreateRadialGradientBrush(
        &grad_props,
        &brush_props,
        collection.get(),
        raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    com::pointer<compat::brush> base_brush;
    base_brush.attach(raw.detach());
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_brush{
        std::move(base_brush)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_brush = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_bitmap_brush(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_bitmap* bitmap,
    uint32_t extend_mode_x,
    uint32_t extend_mode_y,
    uint32_t interpolation_mode,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr || bitmap == nullptr ||
        bitmap->value.get() == nullptr || out_brush == nullptr ||
        extend_mode_x > 2U || extend_mode_y > 2U || interpolation_mode > 5U) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_brush = nullptr;
    const compat::bitmap_brush_properties1 bb_props{
        static_cast<compat::extend_mode>(extend_mode_x),
        static_cast<compat::extend_mode>(extend_mode_y),
        static_cast<compat::interpolation_mode>(interpolation_mode)};
    const compat::brush_properties b_props =
        to_brush_properties(opacity, transform);
    com::pointer<compat::bitmap_brush1> raw;
    const com::result hr = dc->value->CreateBitmapBrush1(
        bitmap->value.get(),
        &bb_props,
        &b_props,
        raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    com::pointer<compat::brush> base_brush;
    base_brush.attach(raw.detach());
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_brush{
        std::move(base_brush)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_brush = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_image_brush_from_command_list(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_command_list* command_list,
    const progpu_native_d2d_portable_rect* source_rect,
    uint32_t extend_mode_x,
    uint32_t extend_mode_y,
    uint32_t interpolation_mode,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr ||
        command_list == nullptr || command_list->value.get() == nullptr ||
        source_rect == nullptr || out_brush == nullptr ||
        extend_mode_x > 2U || extend_mode_y > 2U || interpolation_mode > 5U) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_brush = nullptr;
    const compat::image_brush_properties ib_props{
        to_rect(*source_rect),
        static_cast<compat::extend_mode>(extend_mode_x),
        static_cast<compat::extend_mode>(extend_mode_y),
        static_cast<compat::interpolation_mode>(interpolation_mode)};
    const compat::brush_properties b_props =
        to_brush_properties(opacity, transform);
    com::pointer<compat::image_brush> raw;
    const com::result hr = dc->value->CreateImageBrush(
        command_list->value.get(),
        &ib_props,
        &b_props,
        raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    com::pointer<compat::brush> base_brush;
    base_brush.attach(raw.detach());
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_brush{
        std::move(base_brush)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_brush = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_image_brush_from_effect(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_effect* effect,
    const progpu_native_d2d_portable_rect* source_rect,
    uint32_t extend_mode_x,
    uint32_t extend_mode_y,
    uint32_t interpolation_mode,
    float opacity,
    const progpu_native_d2d_portable_matrix_3x2* transform,
    progpu_native_d2d_portable_brush** out_brush,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr || effect == nullptr ||
        effect->value.get() == nullptr || source_rect == nullptr ||
        out_brush == nullptr || extend_mode_x > 2U || extend_mode_y > 2U ||
        interpolation_mode > 5U) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_brush = nullptr;
    com::pointer<compat::image> output_image;
    effect->value->GetOutput(output_image.put());
    if (output_image.get() == nullptr) {
        write_hresult(out_hresult, compat::failure);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_FAILED;
    }
    const compat::image_brush_properties ib_props{
        to_rect(*source_rect),
        static_cast<compat::extend_mode>(extend_mode_x),
        static_cast<compat::extend_mode>(extend_mode_y),
        static_cast<compat::interpolation_mode>(interpolation_mode)};
    const compat::brush_properties b_props =
        to_brush_properties(opacity, transform);
    com::pointer<compat::image_brush> raw;
    const com::result hr = dc->value->CreateImageBrush(
        output_image.get(),
        &ib_props,
        &b_props,
        raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    com::pointer<compat::brush> base_brush;
    base_brush.attach(raw.detach());
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_brush{
        std::move(base_brush)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_brush = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_brush_set_opacity(
    progpu_native_d2d_portable_brush* brush,
    float opacity) {
    if (brush == nullptr || brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    brush->value->SetOpacity(opacity);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_brush_set_transform(
    progpu_native_d2d_portable_brush* brush,
    const progpu_native_d2d_portable_matrix_3x2* transform) {
    if (brush == nullptr || brush->value.get() == nullptr ||
        transform == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::matrix_3x2_f matrix = to_matrix(transform);
    brush->value->SetTransform(&matrix);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

void progpu_native_d2d_portable_brush_destroy(
    progpu_native_d2d_portable_brush* brush) {
    delete brush;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_factory_create_stroke_style(
    progpu_native_d2d_portable_factory* factory,
    uint32_t start_cap,
    uint32_t end_cap,
    uint32_t dash_cap,
    uint32_t line_join,
    float miter_limit,
    uint32_t dash_style,
    float dash_offset,
    uint32_t transform_type,
    const float* dashes,
    uint32_t dash_count,
    progpu_native_d2d_portable_stroke_style** out_style,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (factory == nullptr || factory->value.get() == nullptr ||
        out_style == nullptr || start_cap > 3U || end_cap > 3U ||
        dash_cap > 3U || line_join > 3U || dash_style > 5U ||
        transform_type > 2U) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_style = nullptr;
    const compat::stroke_style_properties1 props{
        static_cast<compat::cap_style>(start_cap),
        static_cast<compat::cap_style>(end_cap),
        static_cast<compat::cap_style>(dash_cap),
        static_cast<compat::line_join>(line_join),
        miter_limit,
        static_cast<compat::dash_style>(dash_style),
        dash_offset,
        static_cast<compat::stroke_transform_type>(transform_type)};
    com::pointer<compat::stroke_style1> raw;
    const com::result hr = factory->value->CreateStrokeStyle1(
        &props,
        dashes,
        dash_count,
        raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_stroke_style{
        std::move(raw)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_style = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

void progpu_native_d2d_portable_stroke_style_destroy(
    progpu_native_d2d_portable_stroke_style* style) {
    delete style;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_bitmap(
    progpu_native_d2d_portable_device_context* dc,
    uint32_t pixel_width,
    uint32_t pixel_height,
    const void* pixels,
    uint32_t pitch,
    uint32_t dxgi_format,
    uint32_t alpha_mode,
    float dpi_x,
    float dpi_y,
    uint32_t bitmap_options,
    progpu_native_d2d_portable_bitmap** out_bitmap,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr || out_bitmap == nullptr ||
        pixel_width == 0U || pixel_height == 0U) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_bitmap = nullptr;
    const compat::bitmap_properties1 props{
        compat::pixel_format{
            dxgi_format,
            static_cast<compat::alpha_mode>(alpha_mode)},
        dpi_x,
        dpi_y,
        static_cast<compat::bitmap_options>(bitmap_options),
        nullptr};
    com::pointer<compat::bitmap1> raw;
    const com::result hr = dc->value->CreateBitmap1(
        compat::size_u{pixel_width, pixel_height},
        pixels,
        pitch,
        &props,
        raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper =
        new (std::nothrow) progpu_native_d2d_portable_bitmap{std::move(raw)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_bitmap = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_bitmap_from_encoded_image(
    progpu_native_d2d_portable_device_context* dc,
    const uint8_t* encoded_bytes,
    size_t encoded_size,
    progpu_native_d2d_portable_bitmap** out_bitmap,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr ||
        encoded_bytes == nullptr || encoded_size == 0U ||
        out_bitmap == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_bitmap = nullptr;
    com::pointer<compat::wic_bitmap_source> wic_source;
    com::result hr = compat::create_portable_wic_bitmap_from_encoded_image(
        std::span<const std::byte>(
            reinterpret_cast<const std::byte*>(encoded_bytes),
            encoded_size),
        wic_source.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    com::pointer<compat::bitmap1> raw;
    hr = dc->value->CreateBitmapFromWicBitmap1(
        wic_source.get(),
        nullptr,
        raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper =
        new (std::nothrow) progpu_native_d2d_portable_bitmap{std::move(raw)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_bitmap = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_bitmap_get_pixel_size(
    const progpu_native_d2d_portable_bitmap* bitmap,
    uint32_t* out_width,
    uint32_t* out_height) {
    if (bitmap == nullptr || bitmap->value.get() == nullptr ||
        out_width == nullptr || out_height == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::size_u size = bitmap->value->GetPixelSize();
    *out_width = size.width;
    *out_height = size.height;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

void progpu_native_d2d_portable_bitmap_destroy(
    progpu_native_d2d_portable_bitmap* bitmap) {
    delete bitmap;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_command_list(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_command_list** out_command_list,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr ||
        out_command_list == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_command_list = nullptr;
    com::pointer<compat::command_list> raw;
    const com::result hr = dc->value->CreateCommandList(raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_command_list{
        std::move(raw)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_command_list = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_command_list_close(
    progpu_native_d2d_portable_command_list* command_list,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (command_list == nullptr || command_list->value.get() == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const com::result hr = command_list->value->Close();
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

void progpu_native_d2d_portable_command_list_destroy(
    progpu_native_d2d_portable_command_list* command_list) {
    delete command_list;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_set_target_command_list(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_command_list* command_list) {
    if (dc == nullptr || dc->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->SetTarget(
        command_list != nullptr ? command_list->value.get() : nullptr);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_create_effect(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_guid* effect_clsid,
    progpu_native_d2d_portable_effect** out_effect,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr ||
        effect_clsid == nullptr || out_effect == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_effect = nullptr;
    const com::guid clsid = to_guid(*effect_clsid);
    com::pointer<compat::effect> raw;
    const com::result hr = dc->value->CreateEffect(clsid, raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper =
        new (std::nothrow) progpu_native_d2d_portable_effect{std::move(raw)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_effect = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_input_bitmap(
    progpu_native_d2d_portable_effect* effect,
    uint32_t index,
    progpu_native_d2d_portable_bitmap* bitmap) {
    if (effect == nullptr || effect->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    effect->value->SetInput(
        index,
        bitmap != nullptr ? bitmap->value.get() : nullptr,
        1);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_input_command_list(
    progpu_native_d2d_portable_effect* effect,
    uint32_t index,
    progpu_native_d2d_portable_command_list* command_list) {
    if (effect == nullptr || effect->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    effect->value->SetInput(
        index,
        command_list != nullptr ? command_list->value.get() : nullptr,
        1);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_input_effect(
    progpu_native_d2d_portable_effect* effect,
    uint32_t index,
    progpu_native_d2d_portable_effect* input_effect) {
    if (effect == nullptr || effect->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    if (input_effect == nullptr || input_effect->value.get() == nullptr) {
        effect->value->SetInput(index, nullptr, 1);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
    }
    com::pointer<compat::image> output;
    input_effect->value->GetOutput(output.put());
    effect->value->SetInput(index, output.get(), 1);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_float(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    float value,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (effect == nullptr || effect->value.get() == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const com::result hr = effect->value->SetValue(
        property_index,
        compat::property_type::float_value,
        reinterpret_cast<const std::uint8_t*>(&value),
        static_cast<std::uint32_t>(sizeof(value)));
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_uint32(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    uint32_t value,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (effect == nullptr || effect->value.get() == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const com::result hr = effect->value->SetValue(
        property_index,
        compat::property_type::uint32,
        reinterpret_cast<const std::uint8_t*>(&value),
        static_cast<std::uint32_t>(sizeof(value)));
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_int32(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    int32_t value,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (effect == nullptr || effect->value.get() == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const com::result hr = effect->value->SetValue(
        property_index,
        compat::property_type::int32,
        reinterpret_cast<const std::uint8_t*>(&value),
        static_cast<std::uint32_t>(sizeof(value)));
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_bool(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    int32_t value,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (effect == nullptr || effect->value.get() == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const std::int32_t normalized = value != 0 ? 1 : 0;
    const com::result hr = effect->value->SetValue(
        property_index,
        compat::property_type::boolean,
        reinterpret_cast<const std::uint8_t*>(&normalized),
        static_cast<std::uint32_t>(sizeof(normalized)));
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_vector4(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    float x,
    float y,
    float z,
    float w,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (effect == nullptr || effect->value.get() == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const float vec[4] = {x, y, z, w};
    const com::result hr = effect->value->SetValue(
        property_index,
        compat::property_type::vector4,
        reinterpret_cast<const std::uint8_t*>(vec),
        static_cast<std::uint32_t>(sizeof(vec)));
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_effect_set_matrix_3x2(
    progpu_native_d2d_portable_effect* effect,
    uint32_t property_index,
    const progpu_native_d2d_portable_matrix_3x2* matrix,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (effect == nullptr || effect->value.get() == nullptr ||
        matrix == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::matrix_3x2_f converted = to_matrix(matrix);
    const com::result hr = effect->value->SetValue(
        property_index,
        compat::property_type::matrix_3x2,
        reinterpret_cast<const std::uint8_t*>(&converted),
        static_cast<std::uint32_t>(sizeof(converted)));
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

void progpu_native_d2d_portable_effect_destroy(
    progpu_native_d2d_portable_effect* effect) {
    delete effect;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_factory_create_path_geometry(
    progpu_native_d2d_portable_factory* factory,
    progpu_native_d2d_portable_path_geometry** out_path,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (factory == nullptr || factory->value.get() == nullptr ||
        out_path == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_path = nullptr;
    com::pointer<compat::path_geometry1> raw;
    const com::result hr = factory->value->CreatePathGeometry1(raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper = new (std::nothrow) progpu_native_d2d_portable_path_geometry{
        std::move(raw),
        {}};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_path = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_open(
    progpu_native_d2d_portable_path_geometry* path,
    uint32_t fill_mode,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (path == nullptr || path->value.get() == nullptr || fill_mode > 1U) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    if (path->sink.get() != nullptr) {
        write_hresult(out_hresult, compat::wrong_state);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_WRONG_STATE;
    }
    const com::result hr = path->value->Open(path->sink.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    path->sink->SetFillMode(static_cast<compat::fill_mode>(fill_mode));
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_begin_figure(
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_point start_point,
    int32_t filled) {
    if (path == nullptr || path->sink.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_WRONG_STATE;
    }
    path->sink->BeginFigure(
        to_point(start_point),
        filled != 0 ? compat::figure_begin::filled
                    : compat::figure_begin::hollow);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_add_line(
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_point point) {
    if (path == nullptr || path->sink.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_WRONG_STATE;
    }
    path->sink->AddLine(to_point(point));
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_add_quadratic_bezier(
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_point control,
    progpu_native_d2d_portable_point end_point) {
    if (path == nullptr || path->sink.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_WRONG_STATE;
    }
    const compat::quadratic_bezier_segment segment{
        to_point(control),
        to_point(end_point)};
    path->sink->AddQuadraticBezier(&segment);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_add_cubic_bezier(
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_point control1,
    progpu_native_d2d_portable_point control2,
    progpu_native_d2d_portable_point end_point) {
    if (path == nullptr || path->sink.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_WRONG_STATE;
    }
    const compat::bezier_segment segment{
        to_point(control1),
        to_point(control2),
        to_point(end_point)};
    path->sink->AddBezier(&segment);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_end_figure(
    progpu_native_d2d_portable_path_geometry* path,
    int32_t closed) {
    if (path == nullptr || path->sink.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_WRONG_STATE;
    }
    path->sink->EndFigure(
        closed != 0 ? compat::figure_end::closed : compat::figure_end::open);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_close(
    progpu_native_d2d_portable_path_geometry* path,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (path == nullptr || path->sink.get() == nullptr) {
        write_hresult(out_hresult, compat::wrong_state);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_WRONG_STATE;
    }
    const com::result hr = path->sink->Close();
    path->sink.reset();
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_compute_length(
    const progpu_native_d2d_portable_path_geometry* path,
    const progpu_native_d2d_portable_matrix_3x2* world_transform,
    float* out_length,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (path == nullptr || path->value.get() == nullptr ||
        out_length == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    compat::matrix_3x2_f transform{};
    const compat::matrix_3x2_f* transform_ptr = nullptr;
    if (world_transform != nullptr) {
        transform = to_matrix(world_transform);
        transform_ptr = &transform;
    }
    const com::result hr = path->value->ComputeLength(
        transform_ptr,
        d2d_core::default_flattening_tolerance,
        out_length);
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_path_compute_point_and_segment_at_length(
    const progpu_native_d2d_portable_path_geometry* path,
    float length,
    uint32_t start_segment,
    const progpu_native_d2d_portable_matrix_3x2* world_transform,
    progpu_native_d2d_portable_point_description* out_description,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (path == nullptr || path->value.get() == nullptr ||
        out_description == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    compat::matrix_3x2_f transform{};
    const compat::matrix_3x2_f* transform_ptr = nullptr;
    if (world_transform != nullptr) {
        transform = to_matrix(world_transform);
        transform_ptr = &transform;
    }
    compat::point_description desc{};
    const com::result hr = path->value->ComputePointAndSegmentAtLength(
        length,
        start_segment,
        transform_ptr,
        d2d_core::default_flattening_tolerance,
        &desc);
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    out_description->point.x = desc.point.x;
    out_description->point.y = desc.point.y;
    out_description->unit_tangent.x = desc.unit_tangent_vector.x;
    out_description->unit_tangent.y = desc.unit_tangent_vector.y;
    out_description->end_segment = desc.end_segment;
    out_description->end_figure = desc.end_figure;
    out_description->length_to_end_segment = desc.length_to_end_segment;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

void progpu_native_d2d_portable_path_destroy(
    progpu_native_d2d_portable_path_geometry* path) {
    delete path;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_font_face_create_from_bytes(
    const uint8_t* font_bytes,
    size_t byte_count,
    uint32_t face_index,
    progpu_native_d2d_portable_font_face** out_font_face,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (font_bytes == nullptr || byte_count == 0U ||
        out_font_face == nullptr) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_font_face = nullptr;
    com::pointer<compat::font_face> raw;
    const com::result hr = compat::create_portable_font_face_from_bytes(
        std::span<const std::byte>(
            reinterpret_cast<const std::byte*>(font_bytes),
            byte_count),
        face_index,
        raw.put());
    write_hresult(out_hresult, hr);
    if (com::failed(hr)) {
        return status_from_hresult(hr);
    }
    auto* wrapper =
        new (std::nothrow) progpu_native_d2d_portable_font_face{std::move(raw)};
    if (wrapper == nullptr) {
        write_hresult(out_hresult, com::out_of_memory);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    *out_font_face = wrapper;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

void progpu_native_d2d_portable_font_face_destroy(
    progpu_native_d2d_portable_font_face* font_face) {
    delete font_face;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_text_utf8(
    progpu_native_d2d_portable_device_context* dc,
    const char* utf8_text,
    size_t utf8_byte_length,
    progpu_native_d2d_portable_font_face* font_face,
    float font_size,
    const progpu_native_d2d_portable_rect* layout_rect,
    progpu_native_d2d_portable_brush* brush,
    uint32_t reading_direction,
    uint32_t flow_direction,
    uint32_t text_alignment,
    uint32_t paragraph_alignment,
    int32_t underline,
    int32_t strikethrough,
    uint32_t draw_text_options) {
    if (dc == nullptr || dc->value.get() == nullptr ||
        (utf8_text == nullptr && utf8_byte_length != 0U) ||
        font_face == nullptr || font_face->value.get() == nullptr ||
        layout_rect == nullptr || brush == nullptr ||
        brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    std::wstring wide_text;
    try {
        wide_text = compat::utf8_to_wide(
            std::string_view(utf8_text != nullptr ? utf8_text : "",
                             utf8_byte_length));
    } catch (const std::bad_alloc&) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_OUT_OF_MEMORY;
    }
    compat::portable_text_format_options options{};
    options.reading_direction = reading_direction;
    options.flow_direction = flow_direction;
    options.text_alignment = text_alignment;
    options.paragraph_alignment = paragraph_alignment;
    options.underline = underline != 0;
    options.strikethrough = strikethrough != 0;

    compat::text_format* raw_format = nullptr;
    const com::result hr = compat::create_portable_text_format(
        font_face->value.get(),
        font_size,
        &options,
        &raw_format);
    if (com::failed(hr) || raw_format == nullptr) {
        return status_from_hresult(hr);
    }
    const compat::rectangle_f rect = to_rect(*layout_rect);
    dc->value->DrawText(
        wide_text.c_str(),
        static_cast<std::uint32_t>(wide_text.size()),
        raw_format,
        &rect,
        brush->value.get(),
        static_cast<compat::draw_text_options>(draw_text_options),
        compat::measuring_mode::natural);
    reinterpret_cast<com::unknown*>(raw_format)->Release();
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_line(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_point point0,
    progpu_native_d2d_portable_point point1,
    progpu_native_d2d_portable_brush* brush,
    float stroke_width,
    progpu_native_d2d_portable_stroke_style* stroke_style) {
    if (dc == nullptr || dc->value.get() == nullptr || brush == nullptr ||
        brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->DrawLine(
        to_point(point0),
        to_point(point1),
        brush->value.get(),
        stroke_width,
        stroke_style != nullptr ? stroke_style->value.get() : nullptr);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_rectangle(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* rect,
    progpu_native_d2d_portable_brush* brush,
    float stroke_width,
    progpu_native_d2d_portable_stroke_style* stroke_style) {
    if (dc == nullptr || dc->value.get() == nullptr || rect == nullptr ||
        brush == nullptr || brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::rectangle_f converted = to_rect(*rect);
    dc->value->DrawRectangle(
        &converted,
        brush->value.get(),
        stroke_width,
        stroke_style != nullptr ? stroke_style->value.get() : nullptr);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_fill_rectangle(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* rect,
    progpu_native_d2d_portable_brush* brush) {
    if (dc == nullptr || dc->value.get() == nullptr || rect == nullptr ||
        brush == nullptr || brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::rectangle_f converted = to_rect(*rect);
    dc->value->FillRectangle(&converted, brush->value.get());
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_rounded_rectangle(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* rect,
    float radius_x,
    float radius_y,
    progpu_native_d2d_portable_brush* brush,
    float stroke_width,
    progpu_native_d2d_portable_stroke_style* stroke_style) {
    if (dc == nullptr || dc->value.get() == nullptr || rect == nullptr ||
        brush == nullptr || brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::rounded_rectangle converted{
        to_rect(*rect),
        radius_x,
        radius_y};
    dc->value->DrawRoundedRectangle(
        &converted,
        brush->value.get(),
        stroke_width,
        stroke_style != nullptr ? stroke_style->value.get() : nullptr);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_fill_rounded_rectangle(
    progpu_native_d2d_portable_device_context* dc,
    const progpu_native_d2d_portable_rect* rect,
    float radius_x,
    float radius_y,
    progpu_native_d2d_portable_brush* brush) {
    if (dc == nullptr || dc->value.get() == nullptr || rect == nullptr ||
        brush == nullptr || brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::rounded_rectangle converted{
        to_rect(*rect),
        radius_x,
        radius_y};
    dc->value->FillRoundedRectangle(&converted, brush->value.get());
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_ellipse(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_point center,
    float radius_x,
    float radius_y,
    progpu_native_d2d_portable_brush* brush,
    float stroke_width,
    progpu_native_d2d_portable_stroke_style* stroke_style) {
    if (dc == nullptr || dc->value.get() == nullptr || brush == nullptr ||
        brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::ellipse converted{to_point(center), radius_x, radius_y};
    dc->value->DrawEllipse(
        &converted,
        brush->value.get(),
        stroke_width,
        stroke_style != nullptr ? stroke_style->value.get() : nullptr);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_fill_ellipse(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_point center,
    float radius_x,
    float radius_y,
    progpu_native_d2d_portable_brush* brush) {
    if (dc == nullptr || dc->value.get() == nullptr || brush == nullptr ||
        brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    const compat::ellipse converted{to_point(center), radius_x, radius_y};
    dc->value->FillEllipse(&converted, brush->value.get());
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_path_geometry(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_brush* brush,
    float stroke_width,
    progpu_native_d2d_portable_stroke_style* stroke_style) {
    if (dc == nullptr || dc->value.get() == nullptr || path == nullptr ||
        path->value.get() == nullptr || brush == nullptr ||
        brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->DrawGeometry(
        path->value.get(),
        brush->value.get(),
        stroke_width,
        stroke_style != nullptr ? stroke_style->value.get() : nullptr);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_fill_path_geometry(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_path_geometry* path,
    progpu_native_d2d_portable_brush* brush,
    progpu_native_d2d_portable_brush* opacity_brush) {
    if (dc == nullptr || dc->value.get() == nullptr || path == nullptr ||
        path->value.get() == nullptr || brush == nullptr ||
        brush->value.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    dc->value->FillGeometry(
        path->value.get(),
        brush->value.get(),
        opacity_brush != nullptr ? opacity_brush->value.get() : nullptr);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_bitmap(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_bitmap* bitmap,
    const progpu_native_d2d_portable_rect* destination_rect,
    float opacity,
    uint32_t interpolation_mode,
    const progpu_native_d2d_portable_rect* source_rect) {
    if (dc == nullptr || dc->value.get() == nullptr || bitmap == nullptr ||
        bitmap->value.get() == nullptr || interpolation_mode > 5U) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    compat::rectangle_f dst{};
    compat::rectangle_f src{};
    const compat::rectangle_f* dst_ptr = nullptr;
    const compat::rectangle_f* src_ptr = nullptr;
    if (destination_rect != nullptr) {
        dst = to_rect(*destination_rect);
        dst_ptr = &dst;
    }
    if (source_rect != nullptr) {
        src = to_rect(*source_rect);
        src_ptr = &src;
    }
    dc->value->DrawBitmap1(
        bitmap->value.get(),
        dst_ptr,
        opacity,
        static_cast<compat::interpolation_mode>(interpolation_mode),
        src_ptr,
        nullptr);
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_command_list(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_command_list* command_list,
    const progpu_native_d2d_portable_point* target_offset,
    const progpu_native_d2d_portable_rect* image_rect,
    uint32_t interpolation_mode,
    uint32_t composite_mode) {
    if (dc == nullptr || dc->value.get() == nullptr ||
        command_list == nullptr || command_list->value.get() == nullptr ||
        interpolation_mode > 5U || composite_mode > 12U) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    compat::point_2f offset{};
    compat::rectangle_f rect{};
    const compat::point_2f* offset_ptr = nullptr;
    const compat::rectangle_f* rect_ptr = nullptr;
    if (target_offset != nullptr) {
        offset = to_point(*target_offset);
        offset_ptr = &offset;
    }
    if (image_rect != nullptr) {
        rect = to_rect(*image_rect);
        rect_ptr = &rect;
    }
    dc->value->DrawImage(
        command_list->value.get(),
        offset_ptr,
        rect_ptr,
        static_cast<compat::interpolation_mode>(interpolation_mode),
        static_cast<compat::composite_mode>(composite_mode));
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_draw_effect(
    progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_effect* effect,
    const progpu_native_d2d_portable_point* target_offset,
    const progpu_native_d2d_portable_rect* image_rect,
    uint32_t interpolation_mode,
    uint32_t composite_mode) {
    if (dc == nullptr || dc->value.get() == nullptr || effect == nullptr ||
        effect->value.get() == nullptr || interpolation_mode > 5U ||
        composite_mode > 12U) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    com::pointer<compat::image> output;
    effect->value->GetOutput(output.put());
    if (output.get() == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_FAILED;
    }
    compat::point_2f offset{};
    compat::rectangle_f rect{};
    const compat::point_2f* offset_ptr = nullptr;
    const compat::rectangle_f* rect_ptr = nullptr;
    if (target_offset != nullptr) {
        offset = to_point(*target_offset);
        offset_ptr = &offset;
    }
    if (image_rect != nullptr) {
        rect = to_rect(*image_rect);
        rect_ptr = &rect;
    }
    dc->value->DrawImage(
        output.get(),
        offset_ptr,
        rect_ptr,
        static_cast<compat::interpolation_mode>(interpolation_mode),
        static_cast<compat::composite_mode>(composite_mode));
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_required_scene_size(
    const progpu_native_d2d_portable_device_context* dc,
    uint64_t* out_required_bytes) {
    if (dc == nullptr || dc->value.get() == nullptr ||
        out_required_bytes == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_required_bytes = 0U;
    com::pointer<compat::scene_render_target_native> native_scene;
    const com::result hr = dc->value->QueryInterface(
        compat::scene_render_target_native_interface_id,
        reinterpret_cast<void**>(native_scene.put()));
    if (com::failed(hr) || native_scene.get() == nullptr) {
        return status_from_hresult(hr);
    }
    *out_required_bytes = native_scene->GetRequiredSceneSize();
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_build_scene(
    const progpu_native_d2d_portable_device_context* dc,
    void* destination,
    uint64_t destination_size,
    uint64_t* out_bytes_written,
    int32_t* out_hresult) {
    write_hresult(out_hresult, com::ok);
    if (dc == nullptr || dc->value.get() == nullptr ||
        out_bytes_written == nullptr ||
        (destination == nullptr && destination_size != 0U)) {
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    *out_bytes_written = 0U;
    com::pointer<compat::scene_render_target_native> native_scene;
    com::result hr = dc->value->QueryInterface(
        compat::scene_render_target_native_interface_id,
        reinterpret_cast<void**>(native_scene.put()));
    write_hresult(out_hresult, hr);
    if (com::failed(hr) || native_scene.get() == nullptr) {
        return status_from_hresult(hr);
    }
    const std::uint64_t required = native_scene->GetRequiredSceneSize();
    if (required == 0U) {
        write_hresult(out_hresult, compat::wrong_state);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_WRONG_STATE;
    }
    if (destination_size < required || destination == nullptr) {
        *out_bytes_written = required;
        write_hresult(out_hresult, com::invalid_argument);
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INSUFFICIENT_BUFFER;
    }
    hr = native_scene->BuildScene(
        destination,
        destination_size,
        out_bytes_written);
    write_hresult(out_hresult, hr);
    return status_from_hresult(hr);
}

progpu_native_d2d_portable_status
progpu_native_d2d_portable_dc_get_summary(
    const progpu_native_d2d_portable_device_context* dc,
    progpu_native_d2d_portable_scene_summary* out_summary) {
    if (dc == nullptr || dc->value.get() == nullptr ||
        out_summary == nullptr) {
        return PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT;
    }
    com::pointer<compat::scene_render_target_native> native_scene;
    const com::result hr = dc->value->QueryInterface(
        compat::scene_render_target_native_interface_id,
        reinterpret_cast<void**>(native_scene.put()));
    if (com::failed(hr) || native_scene.get() == nullptr) {
        return status_from_hresult(hr);
    }
    compat::scene_render_target_summary summary{};
    native_scene->GetSummary(&summary);
    out_summary->scene_id = summary.scene_id;
    out_summary->generation = summary.generation;
    out_summary->draw_count = summary.draw_count;
    out_summary->has_clear = summary.has_clear;
    out_summary->clear_color.r = summary.clear_color.red;
    out_summary->clear_color.g = summary.clear_color.green;
    out_summary->clear_color.b = summary.clear_color.blue;
    out_summary->clear_color.a = summary.clear_color.alpha;
    return PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS;
}

} // extern "C"
