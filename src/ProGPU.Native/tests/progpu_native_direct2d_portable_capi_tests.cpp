#include "progpu_native_direct2d_portable.h"
#include "progpu_native_image.hpp"

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <iostream>
#include <vector>

namespace {

int fail(const char* message) {
    std::cerr << "progpu_native_direct2d_portable_capi_tests failed: "
              << message << '\n';
    return 1;
}

bool near_equal(float a, float b, float eps = 1e-2F) {
    return std::fabs(a - b) <= eps;
}

} // namespace

int main() {
    if (progpu_native_direct2d_portable_get_abi_version() !=
        PROGPU_NATIVE_DIRECT2D_PORTABLE_ABI_VERSION) {
        return fail("unexpected portable ABI version");
    }

    int32_t hr = 0;
    progpu_native_d2d_portable_factory* factory = nullptr;
    if (progpu_native_d2d_portable_factory_create(&factory, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        factory == nullptr) {
        return fail("factory creation failed");
    }

    progpu_native_d2d_portable_device* device = nullptr;
    if (progpu_native_d2d_portable_device_create(factory, &device, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        device == nullptr) {
        progpu_native_d2d_portable_factory_destroy(factory);
        return fail("device creation failed");
    }

    progpu_native_d2d_portable_device_context* dc = nullptr;
    if (progpu_native_d2d_portable_dc_create_for_scene(
            device,
            404U,
            1U,
            256U,
            256U,
            96.0F,
            96.0F,
            87U, // DXGI_FORMAT_B8G8R8A8_UNORM
            1U,  // D2D1_ALPHA_MODE_PREMULTIPLIED
            &dc,
            &hr) != PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        dc == nullptr) {
        progpu_native_d2d_portable_device_destroy(device);
        progpu_native_d2d_portable_factory_destroy(factory);
        return fail("device context creation failed");
    }

    // Invalid arguments fail closed.
    if (progpu_native_d2d_portable_dc_set_unit_mode(dc, 99U) !=
        PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT) {
        return fail("invalid unit mode did not fail closed");
    }
    if (progpu_native_d2d_portable_dc_set_primitive_blend(dc, 99U) !=
        PROGPU_NATIVE_D2D_PORTABLE_STATUS_INVALID_ARGUMENT) {
        return fail("invalid primitive blend did not fail closed");
    }

    // State roundtrips.
    if (progpu_native_d2d_portable_dc_set_unit_mode(dc, 1U) !=
        PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS) {
        return fail("set unit mode failed");
    }
    uint32_t unit_mode = 0U;
    if (progpu_native_d2d_portable_dc_get_unit_mode(dc, &unit_mode) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        unit_mode != 1U) {
        return fail("get unit mode mismatch");
    }
    (void)progpu_native_d2d_portable_dc_set_unit_mode(dc, 0U);

    if (progpu_native_d2d_portable_dc_set_primitive_blend(dc, 3U) !=
        PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS) {
        return fail("set primitive blend failed");
    }
    uint32_t blend = 0U;
    if (progpu_native_d2d_portable_dc_get_primitive_blend(dc, &blend) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        blend != 3U) {
        return fail("get primitive blend mismatch");
    }
    (void)progpu_native_d2d_portable_dc_set_primitive_blend(dc, 0U);

    if (progpu_native_d2d_portable_dc_set_tags(dc, 11U, 22U) !=
        PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS) {
        return fail("set tags failed");
    }
    uint64_t t1 = 0U;
    uint64_t t2 = 0U;
    if (progpu_native_d2d_portable_dc_get_tags(dc, &t1, &t2) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        t1 != 11U || t2 != 22U) {
        return fail("get tags mismatch");
    }

    // Brushes
    progpu_native_d2d_portable_color red{1.0F, 0.2F, 0.1F, 1.0F};
    progpu_native_d2d_portable_brush* solid = nullptr;
    if (progpu_native_d2d_portable_dc_create_solid_color_brush(
            dc, &red, 0.9F, nullptr, &solid, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        solid == nullptr) {
        return fail("solid brush creation failed");
    }

    const progpu_native_d2d_portable_gradient_stop stops[2] = {
        {0.0F, {1.0F, 0.0F, 0.0F, 1.0F}},
        {1.0F, {0.0F, 0.0F, 1.0F, 1.0F}}};
    progpu_native_d2d_portable_brush* linear_brush = nullptr;
    if (progpu_native_d2d_portable_dc_create_linear_gradient_brush(
            dc,
            {0.0F, 0.0F},
            {100.0F, 0.0F},
            stops,
            2U,
            0U,
            0U,
            1.0F,
            nullptr,
            &linear_brush,
            &hr) != PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        linear_brush == nullptr) {
        return fail("linear gradient brush creation failed");
    }

    progpu_native_d2d_portable_brush* radial_brush = nullptr;
    if (progpu_native_d2d_portable_dc_create_radial_gradient_brush(
            dc,
            {64.0F, 64.0F},
            {0.0F, 0.0F},
            40.0F,
            40.0F,
            stops,
            2U,
            0U,
            0U,
            1.0F,
            nullptr,
            &radial_brush,
            &hr) != PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        radial_brush == nullptr) {
        return fail("radial gradient brush creation failed");
    }

    // Stroke style with custom dashes
    const float dashes[2] = {4.0F, 2.0F};
    progpu_native_d2d_portable_stroke_style* stroke_style = nullptr;
    if (progpu_native_d2d_portable_factory_create_stroke_style(
            factory, 2U, 2U, 2U, 2U, 10.0F, 5U, 0.0F, 0U, dashes, 2U,
            &stroke_style, &hr) != PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        stroke_style == nullptr) {
        return fail("stroke style creation failed");
    }

    // Path geometry + ComputePointAndSegmentAtLength
    progpu_native_d2d_portable_path_geometry* path = nullptr;
    if (progpu_native_d2d_portable_factory_create_path_geometry(
            factory, &path, &hr) != PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        path == nullptr) {
        return fail("path creation failed");
    }
    if (progpu_native_d2d_portable_path_open(path, 0U, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        progpu_native_d2d_portable_path_begin_figure(path, {10.0F, 10.0F}, 1) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        progpu_native_d2d_portable_path_add_line(path, {90.0F, 10.0F}) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        progpu_native_d2d_portable_path_add_line(path, {90.0F, 70.0F}) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        progpu_native_d2d_portable_path_end_figure(path, 1) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        progpu_native_d2d_portable_path_close(path, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS) {
        return fail("path recording failed");
    }

    float length = 0.0F;
    if (progpu_native_d2d_portable_path_compute_length(
            path, nullptr, &length, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        length < 200.0F) {
        return fail("path length computation failed");
    }

    progpu_native_d2d_portable_point_description pt_desc{};
    if (progpu_native_d2d_portable_path_compute_point_and_segment_at_length(
            path, 40.0F, 0U, nullptr, &pt_desc, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        !near_equal(pt_desc.point.x, 50.0F) ||
        !near_equal(pt_desc.point.y, 10.0F)) {
        return fail("path point and segment at length failed");
    }

    // Encoded PNG -> portable WIC -> Bitmap1
    std::vector<std::byte> rgba_pixels(4U * 4U * 4U, std::byte{0xFF});
    std::vector<std::byte> png_bytes;
    if (!progpu::native::image::try_encode_png_rgba(
            rgba_pixels,
            4U,
            4U,
            progpu::native::image::png_compression::none,
            png_bytes)) {
        return fail("PNG encoding helper failed");
    }
    progpu_native_d2d_portable_bitmap* bitmap = nullptr;
    if (progpu_native_d2d_portable_dc_create_bitmap_from_encoded_image(
            dc,
            reinterpret_cast<const uint8_t*>(png_bytes.data()),
            png_bytes.size(),
            &bitmap,
            &hr) != PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        bitmap == nullptr) {
        return fail("encoded PNG bitmap creation failed");
    }
    uint32_t bw = 0U;
    uint32_t bh = 0U;
    if (progpu_native_d2d_portable_bitmap_get_pixel_size(bitmap, &bw, &bh) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        bw != 4U || bh != 4U) {
        return fail("bitmap pixel size mismatch");
    }

    // Command list recording + replay
    progpu_native_d2d_portable_command_list* cmd_list = nullptr;
    if (progpu_native_d2d_portable_dc_create_command_list(
            dc, &cmd_list, &hr) != PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        cmd_list == nullptr) {
        return fail("command list creation failed");
    }
    if (progpu_native_d2d_portable_dc_set_target_command_list(dc, cmd_list) !=
        PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS) {
        return fail("set target command list failed");
    }
    (void)progpu_native_d2d_portable_dc_begin_draw(dc);
    const progpu_native_d2d_portable_rect cmd_rect{4.0F, 4.0F, 60.0F, 40.0F};
    (void)progpu_native_d2d_portable_dc_fill_rectangle(dc, &cmd_rect, solid);
    if (progpu_native_d2d_portable_dc_end_draw(dc, nullptr, nullptr, &hr) !=
        PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS) {
        return fail("command list end draw failed");
    }
    if (progpu_native_d2d_portable_command_list_close(cmd_list, &hr) !=
        PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS) {
        return fail("command list close failed");
    }
    // Restore scene target
    (void)progpu_native_d2d_portable_dc_set_target_command_list(dc, nullptr);

    // Effect (GaussianBlur over command list)
    const progpu_native_d2d_portable_guid clsid_blur{
        0x1FEB6D69U,
        0x2FE6U,
        0x4AC9U,
        {0x8CU, 0x58U, 0x1DU, 0x7FU, 0x93U, 0xE7U, 0xA6U, 0xA5U}};
    progpu_native_d2d_portable_effect* blur = nullptr;
    if (progpu_native_d2d_portable_dc_create_effect(
            dc, &clsid_blur, &blur, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        blur == nullptr) {
        return fail("GaussianBlur effect creation failed");
    }
    if (progpu_native_d2d_portable_effect_set_input_command_list(
            blur, 0U, cmd_list) != PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        progpu_native_d2d_portable_effect_set_float(blur, 0U, 2.5F, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS) {
        return fail("GaussianBlur effect configuration failed");
    }

    // ImageBrush from CommandList
    progpu_native_d2d_portable_brush* image_brush = nullptr;
    if (progpu_native_d2d_portable_dc_create_image_brush_from_command_list(
            dc, cmd_list, &cmd_rect, 0U, 0U, 1U, 0.85F, nullptr, &image_brush,
            &hr) != PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        image_brush == nullptr) {
        return fail("image brush creation failed");
    }

    // Record full frame into semantic scene
    progpu_native_d2d_portable_layer* layer = nullptr;
    (void)progpu_native_d2d_portable_dc_create_layer(dc, 256.0F, 256.0F, &layer, &hr);

    (void)progpu_native_d2d_portable_dc_begin_draw(dc);
    const progpu_native_d2d_portable_color bg{0.05F, 0.08F, 0.12F, 1.0F};
    (void)progpu_native_d2d_portable_dc_clear(dc, &bg);
    const progpu_native_d2d_portable_rect clip_rect{0.0F, 0.0F, 250.0F, 250.0F};
    (void)progpu_native_d2d_portable_dc_push_axis_aligned_clip(dc, &clip_rect, 0U);
    (void)progpu_native_d2d_portable_dc_push_layer(
        dc, &clip_rect, nullptr, 0U, nullptr, 0.9F, nullptr, 0U, layer);
    const progpu_native_d2d_portable_rect r1{10.0F, 10.0F, 110.0F, 90.0F};
    (void)progpu_native_d2d_portable_dc_fill_rectangle(dc, &r1, linear_brush);
    (void)progpu_native_d2d_portable_dc_draw_rounded_rectangle(
        dc, &r1, 8.0F, 8.0F, solid, 2.0F, stroke_style);
    (void)progpu_native_d2d_portable_dc_fill_ellipse(
        dc, {160.0F, 64.0F}, 30.0F, 24.0F, radial_brush);
    (void)progpu_native_d2d_portable_dc_draw_ellipse(
        dc, {160.0F, 64.0F}, 30.0F, 24.0F, solid, 0.0F, nullptr);
    (void)progpu_native_d2d_portable_dc_fill_path_geometry(
        dc, path, image_brush, nullptr);
    const progpu_native_d2d_portable_rect bmp_dst{10.0F, 120.0F, 42.0F, 152.0F};
    (void)progpu_native_d2d_portable_dc_draw_bitmap(
        dc, bitmap, &bmp_dst, 1.0F, 1U, nullptr);
    const progpu_native_d2d_portable_point offset{60.0F, 120.0F};
    (void)progpu_native_d2d_portable_dc_draw_command_list(
        dc, cmd_list, &offset, nullptr, 1U, 0U);
    const progpu_native_d2d_portable_point blur_offset{140.0F, 120.0F};
    (void)progpu_native_d2d_portable_dc_draw_effect(
        dc, blur, &blur_offset, nullptr, 1U, 0U);
    (void)progpu_native_d2d_portable_dc_pop_layer(dc);
    (void)progpu_native_d2d_portable_dc_pop_axis_aligned_clip(dc);

    uint64_t end_tag1 = 0U;
    uint64_t end_tag2 = 0U;
    if (progpu_native_d2d_portable_dc_end_draw(
            dc, &end_tag1, &end_tag2, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        end_tag1 != 11U || end_tag2 != 22U) {
        return fail("scene end draw failed");
    }

    uint64_t required = 0U;
    if (progpu_native_d2d_portable_dc_get_required_scene_size(dc, &required) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        required == 0U) {
        return fail("required scene size was zero");
    }

    // Small buffer returns INSUFFICIENT_BUFFER and reports required size.
    uint8_t tiny[4]{};
    uint64_t written = 0U;
    if (progpu_native_d2d_portable_dc_build_scene(
            dc, tiny, sizeof(tiny), &written, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_INSUFFICIENT_BUFFER ||
        written != required) {
        return fail("insufficient buffer contract mismatch");
    }

    std::vector<uint8_t> scene_bytes(static_cast<size_t>(required));
    if (progpu_native_d2d_portable_dc_build_scene(
            dc, scene_bytes.data(), required, &written, &hr) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        written != required) {
        return fail("scene build failed");
    }

    progpu_native_d2d_portable_scene_summary summary{};
    if (progpu_native_d2d_portable_dc_get_summary(dc, &summary) !=
            PROGPU_NATIVE_D2D_PORTABLE_STATUS_SUCCESS ||
        summary.scene_id != 404U || summary.generation != 1U ||
        summary.has_clear == 0 || summary.draw_count < 5U) {
        return fail("scene summary mismatch");
    }

    progpu_native_d2d_portable_layer_destroy(layer);
    progpu_native_d2d_portable_brush_destroy(image_brush);
    progpu_native_d2d_portable_effect_destroy(blur);
    progpu_native_d2d_portable_command_list_destroy(cmd_list);
    progpu_native_d2d_portable_bitmap_destroy(bitmap);
    progpu_native_d2d_portable_path_destroy(path);
    progpu_native_d2d_portable_stroke_style_destroy(stroke_style);
    progpu_native_d2d_portable_brush_destroy(radial_brush);
    progpu_native_d2d_portable_brush_destroy(linear_brush);
    progpu_native_d2d_portable_brush_destroy(solid);
    progpu_native_d2d_portable_dc_destroy(dc);
    progpu_native_d2d_portable_device_destroy(device);
    progpu_native_d2d_portable_factory_destroy(factory);
    return 0;
}
