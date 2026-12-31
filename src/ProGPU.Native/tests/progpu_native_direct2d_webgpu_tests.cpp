#include "progpu_native.h"
#include "progpu_native_direct2d_scene_submission.hpp"
#include "progpu_native_direct2d_hairline_dpi_fixture.hpp"
#include "progpu_native_clipped_miter_fixture.hpp"
#include "progpu_native_direct2d_clipped_clear_fixture.hpp"
#include "progpu_native_direct2d_layer_background_fixture.hpp"
#include "progpu_native_direct2d_layer_clear_fixture.hpp"
#include "progpu_native_direct2d_aa_clear_fixture.hpp"
#include "progpu_native_scene_builder.hpp"
#include "progpu_native_group_tree.hpp"
#include "progpu_native_mil_visual_clip_fixture.hpp"
#include "progpu_native_mil_image_brush_fixture.hpp"
#include "progpu_native_mil_path_join_fixture.hpp"
#include "progpu_native_semantic_glyph_sharing_fixture.hpp"
#include "progpu_native_path_fill_fixture.hpp"
#include "progpu_native_path_pixel_mapping_fixture.hpp"
#include "progpu_native_picture_axis_fixture.hpp"
#include "progpu_native_shader_effect_pixel_fixture.hpp"
#include "progpu_native_shader_sampler_pixel_fixture.hpp"
#include "progpu_native_shader_sampler_animation_fixture.hpp"
#include "progpu_native_shader_sampler_transform_fixture.hpp"
#include "progpu_native_shader_drawing_image_fixture.hpp"
#include "progpu_native_shader_visual_brush_fixture.hpp"
#include "progpu_native_shader_bitmap_cache_fixture.hpp"
#include "progpu_native_drawing_image_brush_fixture.hpp"
#include "progpu_native_shader_derivative_pixel_fixture.hpp"
#include "progpu_native_shader_padding_fixture.hpp"
#include "progpu_native_rgb_glyph_scene_fixture.hpp"
#include "progpu_native_rgb_glyph_mask_fixture.hpp"
#include "progpu_native_shader_local_frame_fixture.hpp"
#include "progpu_native_shader_final_sample_fixture.hpp"
#include "progpu_native_shader_affine_fixture.hpp"
#include "progpu_native_shader_source_transform_fixture.hpp"
#include "progpu_native_shader_source_mask_fixture.hpp"
#include "progpu_native_shader_input_opacity_fixture.hpp"
#include "progpu_native_shader_sampled_opacity_fixture.hpp"
#include "progpu_native_target_clear_fixture.hpp"
#include "progpu_native_picture_layer_fixture.hpp"
#include "progpu_native_picture_ownership_fixture.hpp"
#include "progpu_native_direct2d_owned_bitmap_pixels.hpp"
#include "progpu_native_direct2d_scoped_copy_fixture.hpp"
#include "progpu_native_direct2d_scoped_source_copy_fixture.hpp"
#include "progpu_native_direct2d_bitmap_destination_fixture.hpp"
#include "progpu_native_direct2d_prepared_glyph_fixture.hpp"
#include "progpu_native_direct2d_source_path_glyph_fixture.hpp"
#include "progpu_native_direct2d_variable_glyph_fixture.hpp"
#include "progpu_native_direct2d_cff_glyph_fixture.hpp"
#include "progpu_native_direct2d_sideways_glyph_fixture.hpp"
#include "progpu_native_direct2d_cff_contour_origin_fixture.hpp"
#include "progpu_native_direct2d_variable_sideways_glyph_fixture.hpp"
#include "progpu_native_direct2d_gradient_stop_fixture.hpp"
#include "progpu_native_direct2d_compatible_dpi_fixture.hpp"
#if defined(PROGPU_NATIVE_FONT_HINTING)
#include "progpu_native_hinted_glyph_rendering_fixture.hpp"
#include "progpu_native_hinted_paragraph_rendering_fixture.hpp"
#endif

#include <wgpu.h>
#include "progpu_native_shader_sampler_gpu_reference.hpp"
#include "progpu_native_unorm_mask_diagnostics.hpp"

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <filesystem>
#include <limits>
#include <span>
#include <thread>
#include <utility>
#include <vector>

namespace d2d = progpu::native::direct2d::compat;
namespace native_com = progpu::native::com;

namespace {

constexpr std::uint32_t width = 64U;
constexpr std::uint32_t height = 64U;
constexpr std::uint32_t row_bytes = width * 4U;
constexpr auto gpu_timeout = std::chrono::seconds(30);

[[noreturn]] void fail(const char* message)
{
    std::fprintf(stderr, "ProGPU portable Direct2D WebGPU failed: %s\n",
        message);
    std::abort();
}

void require(bool condition, const char* message)
{
    if (!condition) {
        fail(message);
    }
}

struct device_request final {
    WGPUDevice device = nullptr;
    std::atomic_bool complete{false};
};

struct map_request final {
    WGPUBufferMapAsyncStatus status = WGPUBufferMapAsyncStatus_Unknown;
    std::atomic_bool complete{false};
};

void on_device_requested(
    WGPURequestDeviceStatus status,
    WGPUDevice device,
    const char* message,
    void* userdata)
{
    auto* request = static_cast<device_request*>(userdata);
    if (status != WGPURequestDeviceStatus_Success) {
        std::fprintf(stderr, "WebGPU device request failed: %s\n",
            message == nullptr ? "unknown error" : message);
    }
    request->device = status == WGPURequestDeviceStatus_Success
        ? device
        : nullptr;
    request->complete.store(true, std::memory_order_release);
}

void on_device_lost(WGPUDeviceLostReason, const char* message, void*)
{
    std::fprintf(stderr, "WebGPU device lost: %s\n",
        message == nullptr ? "unknown error" : message);
}

void on_uncaptured_error(WGPUErrorType, const char* message, void*)
{
    std::fprintf(stderr, "WebGPU validation error: %s\n",
        message == nullptr ? "unknown error" : message);
    std::abort();
}

void on_buffer_mapped(WGPUBufferMapAsyncStatus status, void* userdata)
{
    auto* request = static_cast<map_request*>(userdata);
    request->status = status;
    request->complete.store(true, std::memory_order_release);
}

[[nodiscard]] WGPUInstanceBackendFlags platform_backends() noexcept
{
#if defined(__APPLE__)
    return WGPUInstanceBackend_Metal;
#elif defined(_WIN32)
    return WGPUInstanceBackend_DX12;
#else
    return WGPUInstanceBackend_Vulkan;
#endif
}

[[nodiscard]] WGPUBackendType platform_backend_type() noexcept
{
#if defined(__APPLE__)
    return WGPUBackendType_Metal;
#elif defined(_WIN32)
    return WGPUBackendType_D3D12;
#else
    return WGPUBackendType_Vulkan;
#endif
}

[[nodiscard]] const char* backend_name(WGPUBackendType backend) noexcept
{
    switch (backend) {
        case WGPUBackendType_D3D12:
            return "D3D12";
        case WGPUBackendType_Metal:
            return "Metal";
        case WGPUBackendType_Vulkan:
            return "Vulkan";
        default:
            return "Unexpected";
    }
}

template<typename Request>
void wait_for_gpu_callback(
    WGPUDevice device,
    const Request& request,
    const char* timeout_message)
{
    const auto deadline = std::chrono::steady_clock::now() + gpu_timeout;
    while (!request.complete.load(std::memory_order_acquire)) {
        (void)wgpuDevicePoll(device, false, nullptr);
        if (std::chrono::steady_clock::now() >= deadline) {
            fail(timeout_message);
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
}

struct gpu_context final {
    WGPUInstance instance = nullptr;
    WGPUAdapter adapter = nullptr;
    WGPUDevice device = nullptr;
    WGPUQueue queue = nullptr;
    WGPUAdapterProperties properties{};
};

[[nodiscard]] gpu_context create_gpu(bool software = false)
{
    WGPUInstanceExtras extras{};
    extras.chain.sType = static_cast<WGPUSType>(WGPUSType_InstanceExtras);
    extras.backends = platform_backends();
    extras.flags = WGPUInstanceFlag_Validation;
    WGPUInstanceDescriptor instance_descriptor{};
    instance_descriptor.nextInChain = &extras.chain;
    WGPUInstance instance = wgpuCreateInstance(&instance_descriptor);
    require(instance != nullptr, "WebGPU instance creation failed");

    WGPUInstanceEnumerateAdapterOptions adapter_options{};
    adapter_options.backends = platform_backends();
    const std::size_t adapter_count = wgpuInstanceEnumerateAdapters(
        instance, &adapter_options, nullptr);
    require(adapter_count != 0U, "requested WebGPU adapter is unavailable");
    std::vector<WGPUAdapter> adapters(adapter_count);
    const std::size_t written = wgpuInstanceEnumerateAdapters(
        instance, &adapter_options, adapters.data());
    require(written != 0U && adapters[0U] != nullptr,
        "WebGPU adapter enumeration failed");
    std::size_t selected = 0U;
    if (software) {
        selected = written;
        for (std::size_t index = 0U; index < written; ++index) {
            WGPUAdapterProperties candidate{};
            wgpuAdapterGetProperties(adapters[index], &candidate);
            if (candidate.adapterType == WGPUAdapterType_CPU) selected = index;
        }
        require(selected != written, "requested software adapter is unavailable");
    }
    WGPUAdapter adapter = adapters[selected];
    for (std::size_t index = 0U; index < written; ++index) {
        if (index != selected) wgpuAdapterRelease(adapters[index]);
    }

    WGPUAdapterProperties properties{};
    wgpuAdapterGetProperties(adapter, &properties);
    require(properties.backendType == platform_backend_type(),
        "WebGPU selected the wrong platform backend");

    WGPUDeviceDescriptor device_descriptor{};
    device_descriptor.label = "ProGPU portable Direct2D WebGPU device";
    device_descriptor.defaultQueue.label =
        "ProGPU portable Direct2D WebGPU queue";
    device_descriptor.deviceLostCallback = on_device_lost;
    device_request requested{};
    wgpuAdapterRequestDevice(
        adapter,
        &device_descriptor,
        on_device_requested,
        &requested);
    require(requested.complete.load(std::memory_order_acquire) &&
        requested.device != nullptr,
        "WebGPU device request did not complete synchronously");
    wgpuDeviceSetUncapturedErrorCallback(
        requested.device, on_uncaptured_error, nullptr);
    WGPUQueue queue = wgpuDeviceGetQueue(requested.device);
    require(queue != nullptr, "WebGPU queue creation failed");
    return {instance, adapter, requested.device, queue, properties};
}

void release_gpu(gpu_context& gpu)
{
    wgpuQueueRelease(gpu.queue);
    wgpuDeviceRelease(gpu.device);
    wgpuAdapterRelease(gpu.adapter);
    wgpuInstanceRelease(gpu.instance);
    gpu = {};
}

struct portable_scene final {
    native_com::pointer<d2d::factory> factory;
    native_com::pointer<d2d::render_target> target;
    native_com::pointer<d2d::scene_render_target_native> scene_target;
};

[[nodiscard]] portable_scene record_scene(std::uint64_t scene_id = 9301U)
{
    d2d::factory* raw_factory = nullptr;
    require(d2d::create_factory(&raw_factory) == native_com::ok &&
        raw_factory != nullptr, "portable factory creation failed");
    native_com::pointer<d2d::factory> factory;
    factory.attach(raw_factory);
    native_com::pointer<d2d::scene_factory_native> scene_factory;
    require(factory.as(
            d2d::scene_factory_native_interface_id,
            scene_factory) == native_com::ok &&
        scene_factory, "portable scene factory query failed");
    const d2d::scene_render_target_properties properties{
        width, height, 96.0F, 96.0F, scene_id, 1U};
    d2d::render_target* raw_target = nullptr;
    require(scene_factory->CreateSceneRenderTarget(
            &properties, &raw_target) == native_com::ok &&
        raw_target != nullptr, "portable render target creation failed");
    native_com::pointer<d2d::render_target> target;
    target.attach(raw_target);

    constexpr std::array<d2d::color_f, 4U> colors{
        d2d::color_f{0.0F, 0.0F, 1.0F, 1.0F},
        d2d::color_f{1.0F, 0.0F, 1.0F, 1.0F},
        d2d::color_f{1.0F, 1.0F, 0.0F, 1.0F},
        d2d::color_f{1.0F, 1.0F, 1.0F, 0.5F}};
    std::array<native_com::pointer<d2d::solid_color_brush>, 4U> brushes;
    for (std::size_t index = 0U; index < brushes.size(); ++index) {
        d2d::solid_color_brush* raw_brush = nullptr;
        require(target->CreateSolidColorBrush(
                &colors[index], nullptr, &raw_brush) == native_com::ok &&
            raw_brush != nullptr, "portable brush creation failed");
        brushes[index].attach(raw_brush);
    }
    constexpr d2d::gradient_stop linear_stops[]{
        {0.0F, {1.0F, 0.0F, 0.0F, 1.0F}},
        {1.0F, {1.0F, 1.0F, 0.0F, 1.0F}}};
    d2d::gradient_stop_collection* raw_linear_stops = nullptr;
    require(target->CreateGradientStopCollection(
            linear_stops,
            2U,
            d2d::gamma::gamma_2_2,
            d2d::extend_mode::clamp,
            &raw_linear_stops) == native_com::ok &&
        raw_linear_stops != nullptr,
        "portable linear gradient stops creation failed");
    native_com::pointer<d2d::gradient_stop_collection> linear_collection;
    linear_collection.attach(raw_linear_stops);
    const d2d::linear_gradient_brush_properties linear_properties{
        {4.0F, 12.0F}, {20.0F, 12.0F}};
    d2d::linear_gradient_brush* raw_linear = nullptr;
    require(target->CreateLinearGradientBrush(
            &linear_properties,
            nullptr,
            linear_collection.get(),
            &raw_linear) == native_com::ok &&
        raw_linear != nullptr,
        "portable linear gradient brush creation failed");
    native_com::pointer<d2d::linear_gradient_brush> linear;
    linear.attach(raw_linear);

    constexpr d2d::gradient_stop radial_stops[]{
        {0.0F, {0.0F, 1.0F, 0.0F, 1.0F}},
        {1.0F, {0.0F, 1.0F, 1.0F, 1.0F}}};
    d2d::gradient_stop_collection* raw_radial_stops = nullptr;
    require(target->CreateGradientStopCollection(
            radial_stops,
            2U,
            d2d::gamma::gamma_2_2,
            d2d::extend_mode::clamp,
            &raw_radial_stops) == native_com::ok &&
        raw_radial_stops != nullptr,
        "portable radial gradient stops creation failed");
    native_com::pointer<d2d::gradient_stop_collection> radial_collection;
    radial_collection.attach(raw_radial_stops);
    const d2d::radial_gradient_brush_properties radial_properties{
        {40.0F, 14.0F}, {0.0F, 0.0F}, 8.0F, 8.0F};
    d2d::radial_gradient_brush* raw_radial = nullptr;
    require(target->CreateRadialGradientBrush(
            &radial_properties,
            nullptr,
            radial_collection.get(),
            &raw_radial) == native_com::ok &&
        raw_radial != nullptr,
        "portable radial gradient brush creation failed");
    native_com::pointer<d2d::radial_gradient_brush> radial;
    radial.attach(raw_radial);

    constexpr std::array<std::byte, 16U> bitmap_pixels{
        std::byte{0x00}, std::byte{0x00}, std::byte{0xff}, std::byte{0xff},
        std::byte{0x00}, std::byte{0xff}, std::byte{0x00}, std::byte{0xff},
        std::byte{0xff}, std::byte{0x00}, std::byte{0x00}, std::byte{0xff},
        std::byte{0xff}, std::byte{0xff}, std::byte{0xff}, std::byte{0xff}};
    const d2d::bitmap_properties bitmap_properties{
        {87U, d2d::alpha_mode::premultiplied}, 96.0F, 96.0F};
    d2d::bitmap* raw_bitmap = nullptr;
    require(target->CreateBitmap(
            {2U, 2U},
            bitmap_pixels.data(),
            8U,
            &bitmap_properties,
            &raw_bitmap) == native_com::ok &&
        raw_bitmap != nullptr,
        "portable BGRA bitmap creation failed");
    native_com::pointer<d2d::bitmap> bitmap;
    bitmap.attach(raw_bitmap);
    constexpr std::array<std::byte, 4U> alpha_ignore_pixels{
        std::byte{0x20}, std::byte{0x40}, std::byte{0x80}, std::byte{0x00}};
    const d2d::bitmap_properties alpha_ignore_properties{
        {87U, d2d::alpha_mode::ignore}, 96.0F, 96.0F};
    d2d::bitmap* raw_alpha_ignore_bitmap = nullptr;
    require(target->CreateBitmap(
            {1U, 1U},
            alpha_ignore_pixels.data(),
            4U,
            &alpha_ignore_properties,
            &raw_alpha_ignore_bitmap) == native_com::ok &&
        raw_alpha_ignore_bitmap != nullptr,
        "portable alpha-ignore BGRA bitmap creation failed");
    native_com::pointer<d2d::bitmap> alpha_ignore_bitmap;
    alpha_ignore_bitmap.attach(raw_alpha_ignore_bitmap);
    constexpr std::array<std::byte, 16U> opacity_mask_pixels{
        std::byte{0x00}, std::byte{0x00}, std::byte{0x00}, std::byte{0x00},
        std::byte{0xff}, std::byte{0xff}, std::byte{0xff}, std::byte{0xff},
        std::byte{0x00}, std::byte{0x00}, std::byte{0x00}, std::byte{0x00},
        std::byte{0xff}, std::byte{0xff}, std::byte{0xff}, std::byte{0xff}};
    d2d::bitmap* raw_opacity_mask = nullptr;
    require(target->CreateBitmap(
            {2U, 2U},
            opacity_mask_pixels.data(),
            8U,
            &bitmap_properties,
            &raw_opacity_mask) == native_com::ok &&
        raw_opacity_mask != nullptr,
        "portable opacity-mask bitmap creation failed");
    native_com::pointer<d2d::bitmap> opacity_mask;
    opacity_mask.attach(raw_opacity_mask);
    const d2d::bitmap_brush_properties bitmap_brush_properties{
        d2d::extend_mode::wrap,
        d2d::extend_mode::wrap,
        d2d::bitmap_interpolation_mode::nearest_neighbor};
    d2d::bitmap_brush* raw_bitmap_brush = nullptr;
    require(target->CreateBitmapBrush(
            bitmap.get(),
            &bitmap_brush_properties,
            nullptr,
            &raw_bitmap_brush) == native_com::ok &&
        raw_bitmap_brush != nullptr,
        "portable bitmap brush creation failed");
    native_com::pointer<d2d::bitmap_brush> bitmap_brush;
    bitmap_brush.attach(raw_bitmap_brush);

    d2d::path_geometry* raw_bitmap_brush_path = nullptr;
    require(factory->CreatePathGeometry(&raw_bitmap_brush_path) ==
            native_com::ok &&
        raw_bitmap_brush_path != nullptr,
        "portable bitmap-brush path creation failed");
    native_com::pointer<d2d::path_geometry> bitmap_brush_path;
    bitmap_brush_path.attach(raw_bitmap_brush_path);
    d2d::geometry_sink* raw_bitmap_brush_path_sink = nullptr;
    require(bitmap_brush_path->Open(&raw_bitmap_brush_path_sink) ==
            native_com::ok &&
        raw_bitmap_brush_path_sink != nullptr,
        "portable bitmap-brush path sink creation failed");
    native_com::pointer<d2d::geometry_sink> bitmap_brush_path_sink;
    bitmap_brush_path_sink.attach(raw_bitmap_brush_path_sink);
    bitmap_brush_path_sink->SetFillMode(d2d::fill_mode::winding);
    bitmap_brush_path_sink->BeginFigure(
        {1.0F, 30.0F}, d2d::figure_begin::filled);
    const d2d::point_2f bitmap_brush_path_points[]{
        {7.0F, 30.0F}, {4.0F, 44.0F}};
    bitmap_brush_path_sink->AddLines(
        bitmap_brush_path_points,
        2U);
    bitmap_brush_path_sink->EndFigure(d2d::figure_end::closed);
    require(bitmap_brush_path_sink->Close() == native_com::ok,
        "portable bitmap-brush path close failed");
    bitmap_brush_path_sink.Reset();

    d2d::path_geometry* raw_layer_mask_path = nullptr;
    require(factory->CreatePathGeometry(&raw_layer_mask_path) ==
            native_com::ok &&
        raw_layer_mask_path != nullptr,
        "portable layer-mask path creation failed");
    native_com::pointer<d2d::path_geometry> layer_mask_path;
    layer_mask_path.attach(raw_layer_mask_path);
    d2d::geometry_sink* raw_layer_mask_sink = nullptr;
    require(layer_mask_path->Open(&raw_layer_mask_sink) == native_com::ok &&
        raw_layer_mask_sink != nullptr,
        "portable layer-mask path sink creation failed");
    native_com::pointer<d2d::geometry_sink> layer_mask_sink;
    layer_mask_sink.attach(raw_layer_mask_sink);
    layer_mask_sink->SetFillMode(d2d::fill_mode::winding);
    layer_mask_sink->BeginFigure(
        {49.0F, 62.0F}, d2d::figure_begin::filled);
    const d2d::point_2f layer_mask_points[]{
        {56.0F, 49.0F}, {63.0F, 62.0F}};
    layer_mask_sink->AddLines(layer_mask_points, 2U);
    layer_mask_sink->EndFigure(d2d::figure_end::closed);
    require(layer_mask_sink->Close() == native_com::ok,
        "portable layer-mask path close failed");
    layer_mask_sink.Reset();

    d2d::layer* raw_layer = nullptr;
    require(target->CreateLayer(nullptr, &raw_layer) == native_com::ok &&
        raw_layer != nullptr, "portable layer creation failed");
    native_com::pointer<d2d::layer> layer;
    layer.attach(raw_layer);

    const d2d::size_f compatible_size{8.0F, 8.0F};
    const d2d::size_u compatible_pixel_size{8U, 8U};
    const d2d::pixel_format compatible_format{
        65U, d2d::alpha_mode::premultiplied};
    d2d::bitmap_render_target* raw_compatible_target = nullptr;
    require(target->CreateCompatibleRenderTarget(
            &compatible_size,
            &compatible_pixel_size,
            &compatible_format,
            d2d::compatible_render_target_options::none,
            &raw_compatible_target) == native_com::ok &&
        raw_compatible_target != nullptr,
        "portable compatible render target creation failed");
    native_com::pointer<d2d::bitmap_render_target> compatible_target;
    compatible_target.attach(raw_compatible_target);
    d2d::solid_color_brush* raw_compatible_brush = nullptr;
    const d2d::color_f compatible_white{1.0F, 1.0F, 1.0F, 1.0F};
    require(compatible_target->CreateSolidColorBrush(
            &compatible_white, nullptr, &raw_compatible_brush) ==
            native_com::ok &&
        raw_compatible_brush != nullptr,
        "portable compatible render target brush creation failed");
    native_com::pointer<d2d::solid_color_brush> compatible_brush;
    compatible_brush.attach(raw_compatible_brush);
    const d2d::color_f compatible_clear{};
    const d2d::rectangle_f compatible_opaque_half{
        4.0F, 0.0F, 8.0F, 8.0F};
    compatible_target->BeginDraw();
    compatible_target->Clear(&compatible_clear);
    compatible_target->FillRectangle(
        &compatible_opaque_half,
        static_cast<d2d::brush*>(compatible_brush.get()));
    require(compatible_target->EndDraw(nullptr, nullptr) == native_com::ok,
        "portable compatible render target recording failed");
    d2d::bitmap* raw_compatible_bitmap = nullptr;
    require(compatible_target->GetBitmap(&raw_compatible_bitmap) ==
            native_com::ok &&
        raw_compatible_bitmap != nullptr,
        "portable compatible render target bitmap retrieval failed");
    native_com::pointer<d2d::bitmap> compatible_bitmap;
    compatible_bitmap.attach(raw_compatible_bitmap);

    const d2d::color_f clear{0.05F, 0.1F, 0.15F, 1.0F};
    const d2d::rectangle_f rectangle{4.0F, 4.0F, 20.0F, 20.0F};
    const d2d::ellipse ellipse_value{{40.0F, 14.0F}, 8.0F, 8.0F};
    const d2d::rectangle_f stroked{8.0F, 28.0F, 28.0F, 42.0F};
    const d2d::rounded_rectangle rounded{
        {36.0F, 28.0F, 56.0F, 44.0F}, 4.0F, 2.0F};
    const d2d::rectangle_f bitmap_destination{
        24.0F, 4.0F, 30.0F, 10.0F};
    const d2d::rectangle_f alpha_ignore_destination{
        56.0F, 20.0F, 64.0F, 28.0F};
    const d2d::rectangle_f bitmap_brush_rectangle{
        22.0F, 12.0F, 30.0F, 20.0F};
    const d2d::ellipse bitmap_brush_ellipse{{26.0F, 24.0F}, 4.0F, 4.0F};
    const d2d::rectangle_f aliased_fill{0.0F, 48.0F, 16.0F, 64.0F};
    const d2d::rectangle_f aliased_clip{3.0F, 51.0F, 13.0F, 61.0F};
    const d2d::rectangle_f antialiased_fill{16.0F, 48.0F, 32.0F, 64.0F};
    const d2d::rectangle_f antialiased_clip{
        19.5F, 51.5F, 29.5F, 61.5F};
    const d2d::rectangle_f opacity_mask_destination{
        30.0F, 48.0F, 34.0F, 52.0F};
    const d2d::rectangle_f compatible_mask_destination{
        56.0F, 0.0F, 64.0F, 16.0F};
    const d2d::rectangle_f full_opacity_layer_bounds{
        32.0F, 20.0F, 36.0F, 24.0F};
    const d2d::rectangle_f opacity_layer_bounds{
        34.0F, 50.0F, 46.0F, 62.0F};
    const d2d::rectangle_f mask_layer_bounds{
        48.0F, 48.0F, 64.0F, 64.0F};
    const d2d::layer_parameters opacity_layer_parameters{
        opacity_layer_bounds,
        nullptr,
        d2d::antialias_mode::per_primitive,
        {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F},
        0.5F,
        nullptr,
        d2d::layer_options::none};
    constexpr float maximum_float = std::numeric_limits<float>::max();
    const d2d::layer_parameters full_opacity_layer_parameters{
        {-maximum_float, -maximum_float, maximum_float, maximum_float},
        nullptr,
        d2d::antialias_mode::per_primitive,
        {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F},
        1.0F,
        static_cast<d2d::brush*>(brushes[3U].get()),
        d2d::layer_options::none};
    const d2d::layer_parameters mask_layer_parameters{
        mask_layer_bounds,
        static_cast<d2d::geometry*>(layer_mask_path.get()),
        d2d::antialias_mode::per_primitive,
        {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F},
        1.0F,
        static_cast<d2d::brush*>(brushes[3U].get()),
        d2d::layer_options::none};
    target->BeginDraw();
    target->Clear(&clear);
    target->FillRectangle(
        &rectangle, static_cast<d2d::brush*>(linear.get()));
    target->FillEllipse(
        &ellipse_value, static_cast<d2d::brush*>(radial.get()));
    target->DrawRectangle(
        &stroked,
        static_cast<d2d::brush*>(brushes[0U].get()),
        3.0F,
        nullptr);
    target->FillRoundedRectangle(
        &rounded, static_cast<d2d::brush*>(brushes[1U].get()));
    target->DrawBitmap(
        bitmap.get(),
        &bitmap_destination,
        1.0F,
        d2d::bitmap_interpolation_mode::nearest_neighbor,
        nullptr);
    target->DrawBitmap(
        alpha_ignore_bitmap.get(),
        &alpha_ignore_destination,
        1.0F,
        d2d::bitmap_interpolation_mode::nearest_neighbor,
        nullptr);
    target->FillRectangle(
        &bitmap_brush_rectangle,
        static_cast<d2d::brush*>(bitmap_brush.get()));
    target->DrawEllipse(
        &bitmap_brush_ellipse,
        static_cast<d2d::brush*>(bitmap_brush.get()),
        2.0F,
        nullptr);
    target->FillGeometry(
        static_cast<d2d::geometry*>(bitmap_brush_path.get()),
        static_cast<d2d::brush*>(bitmap_brush.get()),
        nullptr);
    target->DrawGeometry(
        static_cast<d2d::geometry*>(bitmap_brush_path.get()),
        static_cast<d2d::brush*>(brushes[1U].get()),
        2.0F,
        nullptr);
    target->PushAxisAlignedClip(
        &aliased_clip, d2d::antialias_mode::aliased);
    target->FillRectangle(
        &aliased_fill, static_cast<d2d::brush*>(brushes[2U].get()));
    target->PopAxisAlignedClip();
    target->PushAxisAlignedClip(
        &antialiased_clip, d2d::antialias_mode::per_primitive);
    target->FillRectangle(
        &antialiased_fill, static_cast<d2d::brush*>(brushes[0U].get()));
    target->PopAxisAlignedClip();
    target->SetAntialiasMode(d2d::antialias_mode::aliased);
    target->FillOpacityMask(
        opacity_mask.get(),
        static_cast<d2d::brush*>(brushes[2U].get()),
        d2d::opacity_mask_content::graphics,
        &opacity_mask_destination,
        nullptr);
    const native_com::result opacity_mask_status =
        target->Flush(nullptr, nullptr);
    if (opacity_mask_status != native_com::ok) {
        std::fprintf(
            stderr,
            "portable Direct2D opacity mask status: %d\n",
            static_cast<int>(opacity_mask_status));
    }
    require(opacity_mask_status == native_com::ok,
        "portable Direct2D opacity mask recording failed");
    target->FillOpacityMask(
        compatible_bitmap.get(),
        static_cast<d2d::brush*>(brushes[2U].get()),
        d2d::opacity_mask_content::graphics,
        &compatible_mask_destination,
        nullptr);
    require(target->Flush(nullptr, nullptr) == native_com::ok,
        "portable compatible-target opacity mask recording failed");
    target->SetAntialiasMode(d2d::antialias_mode::per_primitive);
    target->PushLayer(&full_opacity_layer_parameters, layer.get());
    target->FillRectangle(
        &full_opacity_layer_bounds,
        static_cast<d2d::brush*>(brushes[1U].get()));
    // Active layer lifetime belongs to the render target's retained COM
    // interface, not to the caller's primary layer pointer.
    layer.reset();
    target->PopLayer();
    raw_layer = nullptr;
    require(target->CreateLayer(nullptr, &raw_layer) == native_com::ok &&
        raw_layer != nullptr, "portable replacement layer creation failed");
    layer.attach(raw_layer);
    target->PushLayer(&opacity_layer_parameters, layer.get());
    target->FillRectangle(
        &opacity_layer_bounds,
        static_cast<d2d::brush*>(brushes[1U].get()));
    target->PopLayer();
    target->PushLayer(&mask_layer_parameters, layer.get());
    target->FillRectangle(
        &mask_layer_bounds,
        static_cast<d2d::brush*>(brushes[2U].get()));
    target->PopLayer();
    const native_com::result end_draw_status =
        target->EndDraw(nullptr, nullptr);
    if (end_draw_status != native_com::ok) {
        std::fprintf(
            stderr,
            "portable Direct2D EndDraw status: %d\n",
            static_cast<int>(end_draw_status));
    }
    require(end_draw_status == native_com::ok,
        "portable scene recording failed");
    native_com::pointer<d2d::scene_render_target_native> scene_target;
    require(target.as(
            d2d::scene_render_target_native_interface_id,
            scene_target) == native_com::ok &&
        scene_target, "portable scene target query failed");
    return {std::move(factory), std::move(target), std::move(scene_target)};
}

enum class sampler_engine_policy { original, native, four_load };

[[nodiscard]] progpu_native_engine* create_engine(const gpu_context& gpu, bool sampler_diagnostic = false,
    sampler_engine_policy sampler_policy = sampler_engine_policy::original)
{
    progpu_native_engine_options options{};
    options.struct_size = sizeof(options);
    options.abi_version = PROGPU_NATIVE_ABI_VERSION;
    options.backend_abi = PROGPU_NATIVE_BACKEND_ABI_WGPU_NATIVE_2024_05;
    options.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM;
    options.device = reinterpret_cast<std::uintptr_t>(gpu.device);
    options.queue = reinterpret_cast<std::uintptr_t>(gpu.queue);
    const bool explicit_sampling = sampler_policy == sampler_engine_policy::four_load ||
        (sampler_policy == sampler_engine_policy::original &&
        gpu.properties.backendType == WGPUBackendType_D3D12 &&
        gpu.properties.name != nullptr &&
        std::strstr(gpu.properties.name, "Parallels Display Adapter") != nullptr);
    if (explicit_sampling)
        options.flags |= PROGPU_NATIVE_ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING;
    std::fprintf(stderr, "Native image base-level sampling: %s\n",
        explicit_sampling ? "explicit-shader" : "native-sampler");
    if (sampler_diagnostic)
        std::fprintf(stderr, "Sampler direct diagnostic engine flags=%llu\n",
            static_cast<unsigned long long>(options.flags));
    progpu_native_engine* engine = nullptr;
    require(progpu_native_engine_create(&options, &engine) ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        engine != nullptr, "ProGPU WebGPU engine creation failed");
    progpu_native_gpu_memory_snapshot memory{};
    memory.struct_size = sizeof(memory);
    require(progpu_native_engine_get_gpu_memory_snapshot(engine, &memory) ==
            PROGPU_NATIVE_STATUS_SUCCESS && memory.engine_id != 0U &&
        memory.owned_buffer_count != 0U && memory.owned_buffer_bytes != 0U,
        "native memory omitted initialized buffers");
    auto invalid_memory = memory;
    --invalid_memory.struct_size;
    const auto invalid_before = invalid_memory;
    require(progpu_native_engine_get_gpu_memory_snapshot(engine, &invalid_memory) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        std::memcmp(&invalid_memory, &invalid_before, sizeof(memory)) == 0,
        "invalid memory record changed caller output");
    auto wrong_thread_memory = memory;
    progpu_native_status wrong_thread_status = PROGPU_NATIVE_STATUS_SUCCESS;
    std::thread worker([&] {
        wrong_thread_status = progpu_native_engine_get_gpu_memory_snapshot(engine, &wrong_thread_memory);
    });
    worker.join();
    require(wrong_thread_status == PROGPU_NATIVE_STATUS_WRONG_THREAD &&
        std::memcmp(&wrong_thread_memory, &memory, sizeof(memory)) == 0,
        "wrong-thread memory query changed output or entered WebGPU");
    return engine;
}

[[nodiscard]] std::vector<std::uint8_t> render_scene(
    const gpu_context& gpu,
    progpu_native_engine* engine,
    d2d::scene_render_target_native* scene_target,
    std::uint32_t expected_draws = 17U,
    std::uint32_t expected_commands = 27U,
    std::uint64_t expected_submissions = 5U,
    std::span<const std::byte> mil_scene = {},
    std::uint64_t mil_scene_id = 9011U,
    std::uint64_t mil_generation = 1U,
    progpu_native_scene_frame_metrics* observed_metrics = nullptr,
    float dpi_scale = 1.0F,
    const progpu_native_scene_presentation* presentation = nullptr,
    progpu_native_status expected_status = PROGPU_NATIVE_STATUS_SUCCESS,
    bool expect_picture_rejection = false,
    std::uint32_t target_extent = width,
    const progpu_native_scene_picture_image* capture_frame = nullptr,
    std::uint32_t rectangular_height = 0U)
{
    require((rectangular_height == 0U && (target_extent == 64U || target_extent == 128U ||
            target_extent == 256U || target_extent == 512U)) ||
        (capture_frame == nullptr && (target_extent == 96U || target_extent == 128U) && rectangular_height == 64U),
        "retained fixture target extent is unsupported");
    const auto target_width = capture_frame != nullptr ? capture_frame->width : target_extent;
    const auto target_height = capture_frame != nullptr ? capture_frame->height :
        rectangular_height != 0U ? rectangular_height : target_extent;
    require(capture_frame == nullptr || (target_width == 32U && target_height == 24U),
        "sampler diagnostic physical frame is unsupported");
    const auto target_row_bytes = (target_width * 4U + 255U) & ~255U;
    WGPUTextureDescriptor texture_descriptor{};
    texture_descriptor.label = "ProGPU portable Direct2D target";
    texture_descriptor.usage = WGPUTextureUsage_RenderAttachment |
        WGPUTextureUsage_CopySrc;
    texture_descriptor.dimension = WGPUTextureDimension_2D;
    texture_descriptor.size = {target_width, target_height, 1U};
    texture_descriptor.format = WGPUTextureFormat_RGBA8Unorm;
    texture_descriptor.mipLevelCount = 1U;
    texture_descriptor.sampleCount = 1U;
    WGPUTexture texture = wgpuDeviceCreateTexture(
        gpu.device, &texture_descriptor);
    require(texture != nullptr, "WebGPU target texture creation failed");
    WGPUTextureView view = wgpuTextureCreateView(texture, nullptr);
    require(view != nullptr, "WebGPU target view creation failed");

    std::vector<std::byte> scratch(
        scene_target == nullptr ? 0U :
        static_cast<std::size_t>(scene_target->GetRequiredSceneSize()));
    progpu_native_scene_metrics scene_metrics{};
    scene_metrics.struct_size = sizeof(scene_metrics);
    progpu_native_scene_frame_metrics frame_metrics{};
    frame_metrics.struct_size = sizeof(frame_metrics);
    d2d::scene_submission_diagnostics diagnostics{};
    const d2d::scene_render_options render_options{
        reinterpret_cast<std::uintptr_t>(view),
        PROGPU_NATIVE_SCENE_FRAME_NONE};
    progpu_native_status render_status = PROGPU_NATIVE_STATUS_SUCCESS;
    bool scene_updated = false;
    std::uint64_t submission_before{};
    if (expect_picture_rejection || expected_status != PROGPU_NATIVE_STATUS_SUCCESS)
        require(progpu_native_engine_get_last_submission(engine, &submission_before) == PROGPU_NATIVE_STATUS_SUCCESS,
            "rejected frame submission query failed");
    if (!mil_scene.empty()) {
        render_status = progpu_native_engine_update_scene(
            engine, mil_scene.data(), mil_scene.size(), &scene_metrics);
        if (expect_picture_rejection) require(render_status == PROGPU_NATIVE_STATUS_SUCCESS,
            "mapped prohibited fixture failed wire validation instead of render admission");
        if (render_status == PROGPU_NATIVE_STATUS_SUCCESS) {
            scene_updated = true;
            progpu_native_scene_frame frame{};
            frame.struct_size = sizeof(frame);
            frame.width = target_width;
            frame.height = target_height;
            frame.dpi_scale = dpi_scale;
            frame.target_view = reinterpret_cast<std::uintptr_t>(view);
            frame.clear_color = capture_frame != nullptr ? capture_frame->clear_color
                : progpu_native_color{0.0F, 0.0F, 0.0F, 1.0F};
            frame.scene_id = mil_scene_id;
            frame.generation = mil_generation;
            if (presentation != nullptr) {
                frame.flags |= PROGPU_NATIVE_SCENE_FRAME_PRESENTATION;
                frame.presentation = *presentation;
            }
            render_status = progpu_native_engine_render_scene(
                engine, &frame, &frame_metrics);
        }
    } else {
        render_status = d2d::render_scene_target(
            scene_target,
            engine,
            render_options,
            scratch,
            &scene_metrics,
            &frame_metrics,
            &diagnostics);
    }
    if (expected_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        std::uint64_t submission_after{};
        const bool rejected_before_submission = !expect_picture_rejection &&
            progpu_native_engine_get_last_submission(engine, &submission_after) == PROGPU_NATIVE_STATUS_SUCCESS &&
            submission_after == submission_before &&
            expected_status == PROGPU_NATIVE_STATUS_UNSUPPORTED && scene_updated &&
            render_status == expected_status && scene_metrics.draw_count == expected_draws &&
            frame_metrics.submission_count == 0U;
        if (!rejected_before_submission) {
            std::array<char, 512U> error{};
            (void)progpu_native_engine_get_last_error(engine, error.data(), error.size());
            std::fprintf(stderr, "Expected source rejection: scene=%llu/%llu status=%u/%u updated=%u draws=%u/%u submissions=%llu validation=%u offset=%u error=%s\n",
                static_cast<unsigned long long>(mil_scene_id), static_cast<unsigned long long>(mil_generation),
                static_cast<unsigned>(render_status), static_cast<unsigned>(expected_status), scene_updated ? 1U : 0U,
                scene_metrics.draw_count, expected_draws, static_cast<unsigned long long>(frame_metrics.submission_count),
                scene_metrics.validation_error, scene_metrics.error_offset, error.data());
        }
        require(rejected_before_submission, "unsupported source frame did not reject before submission");
        if (observed_metrics != nullptr) *observed_metrics = frame_metrics;
        wgpuTextureViewRelease(view);
        wgpuTextureDestroy(texture); wgpuTextureRelease(texture);
        return {};
    }
    if (expect_picture_rejection) {
        std::uint64_t submission_after{};
        require(scene_updated && progpu_native_engine_get_last_submission(engine, &submission_after) == PROGPU_NATIVE_STATUS_SUCCESS &&
            submission_after == submission_before && render_status == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
            scene_metrics.draw_count == 1U && frame_metrics.command_count == 0U && frame_metrics.submission_count == 0U,
            "mapped prohibited picture contract was rendered or submitted");
        wgpuTextureViewRelease(view);
        wgpuTextureDestroy(texture);
        wgpuTextureRelease(texture);
        return {};
    }
    if (render_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        d2d::scene_render_target_summary target_summary{};
        if (scene_target != nullptr) scene_target->GetSummary(&target_summary);
        std::array<char, 512U> error{};
        (void)progpu_native_engine_get_last_error(
            engine, error.data(), error.size());
        std::fprintf(
            stderr,
            "Direct2D scene failure: status=%u stage=%u validation=%u "
            "offset=%u scene=%llu/%llu error=%s\n",
            static_cast<unsigned>(render_status),
            static_cast<unsigned>(diagnostics.stage),
            scene_metrics.validation_error,
            scene_metrics.error_offset,
            static_cast<unsigned long long>(scene_target != nullptr ? target_summary.scene_id : mil_scene_id),
            static_cast<unsigned long long>(scene_target != nullptr ? target_summary.generation : mil_generation),
            error.data());
    }
    const bool render_matches = render_status ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        diagnostics.stage == d2d::scene_submission_stage::none &&
        scene_metrics.draw_count == expected_draws &&
        frame_metrics.command_count == expected_commands &&
        (expected_submissions == 0U ? frame_metrics.submission_count > 0U
                                    : frame_metrics.submission_count == expected_submissions);
    if (!render_matches) {
        std::fprintf(
            stderr,
            "Direct2D scene metrics: scene=%llu/%llu draws=%u/%u commands=%u/%u submissions=%llu/%llu\n",
            static_cast<unsigned long long>(mil_scene_id),
            static_cast<unsigned long long>(mil_generation),
            scene_metrics.draw_count,
            expected_draws,
            frame_metrics.command_count,
            expected_commands,
            static_cast<unsigned long long>(frame_metrics.submission_count),
            static_cast<unsigned long long>(expected_submissions));
    }
    require(render_matches,
        "portable Direct2D scene submission failed");
    if (observed_metrics != nullptr) *observed_metrics = frame_metrics;

    progpu_native_gpu_memory_snapshot memory{};
    memory.struct_size = sizeof(memory);
    require(progpu_native_engine_get_gpu_memory_snapshot(engine, &memory) ==
            PROGPU_NATIVE_STATUS_SUCCESS && memory.owned_buffer_bytes > 0U,
        "rendered scene memory inventory failed");
    auto repeated_memory = memory;
    require(progpu_native_engine_get_gpu_memory_snapshot(engine, &repeated_memory) ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        std::memcmp(&memory, &repeated_memory, sizeof(memory)) == 0,
        "rendered scene memory inspection changed retained ownership");

    WGPUBufferDescriptor buffer_descriptor{};
    buffer_descriptor.label = "ProGPU portable Direct2D readback";
    buffer_descriptor.size = static_cast<std::uint64_t>(target_row_bytes) * target_height;
    buffer_descriptor.usage = WGPUBufferUsage_CopyDst |
        WGPUBufferUsage_MapRead;
    WGPUBuffer buffer = wgpuDeviceCreateBuffer(
        gpu.device, &buffer_descriptor);
    require(buffer != nullptr, "WebGPU readback buffer creation failed");
    WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(
        gpu.device, nullptr);
    require(encoder != nullptr, "WebGPU copy encoder creation failed");
    WGPUImageCopyTexture source{};
    source.texture = texture;
    source.aspect = WGPUTextureAspect_All;
    WGPUImageCopyBuffer destination{};
    destination.buffer = buffer;
    destination.layout.bytesPerRow = target_row_bytes;
    destination.layout.rowsPerImage = target_height;
    const WGPUExtent3D extent{target_width, target_height, 1U};
    wgpuCommandEncoderCopyTextureToBuffer(
        encoder, &source, &destination, &extent);
    WGPUCommandBuffer command = wgpuCommandEncoderFinish(encoder, nullptr);
    require(command != nullptr, "WebGPU copy command creation failed");
    wgpuQueueSubmit(gpu.queue, 1U, &command);

    map_request mapped{};
    wgpuBufferMapAsync(
        buffer,
        WGPUMapMode_Read,
        0U,
        buffer_descriptor.size,
        on_buffer_mapped,
        &mapped);
    wait_for_gpu_callback(
        gpu.device, mapped, "WebGPU readback mapping timed out");
    require(mapped.status == WGPUBufferMapAsyncStatus_Success,
        "WebGPU readback mapping failed");
    const auto* bytes = static_cast<const std::uint8_t*>(
        wgpuBufferGetConstMappedRange(buffer, 0U, buffer_descriptor.size));
    require(bytes != nullptr, "WebGPU readback range unavailable");
    std::vector<std::uint8_t> result(static_cast<std::size_t>(target_width) * target_height * 4U);
    for (std::uint32_t row = 0U; row < target_height; ++row)
        std::copy_n(bytes + static_cast<std::size_t>(row) * target_row_bytes, target_width * 4U,
            result.data() + static_cast<std::size_t>(row) * target_width * 4U);
    wgpuBufferUnmap(buffer);

    wgpuCommandBufferRelease(command);
    wgpuCommandEncoderRelease(encoder);
    wgpuBufferDestroy(buffer);
    wgpuBufferRelease(buffer);
    wgpuTextureViewRelease(view);
    wgpuTextureDestroy(texture);
    wgpuTextureRelease(texture);
    return result;
}

#if defined(PROGPU_NATIVE_FONT_HINTING)
// Target/copy/map lifecycle is the original render_scene harness above. The
// controlled draw supplies one actual glyph renderer call, with no added poll
// or renderer submission and the same callback-owned 30-second map deadline.
template<class Draw>
std::vector<std::uint8_t> render_hinted_glyphs(const gpu_context& gpu,
    progpu_native_engine* engine, Draw draw)
{
    WGPUTextureDescriptor texture_descriptor{};
    texture_descriptor.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
    texture_descriptor.dimension = WGPUTextureDimension_2D;
    texture_descriptor.size = {width, height, 1U};
    texture_descriptor.format = WGPUTextureFormat_RGBA8Unorm;
    texture_descriptor.mipLevelCount = 1U;
    texture_descriptor.sampleCount = 1U;
    auto texture = wgpuDeviceCreateTexture(gpu.device, &texture_descriptor);
    require(texture != nullptr, "hinted WebGPU target creation failed");
    auto view = wgpuTextureCreateView(texture, nullptr);
    require(view != nullptr, "hinted WebGPU target view creation failed");
    draw(engine, reinterpret_cast<std::uintptr_t>(view));
    WGPUBufferDescriptor buffer_descriptor{};
    buffer_descriptor.size = static_cast<std::uint64_t>(row_bytes) * height;
    buffer_descriptor.usage = WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead;
    auto buffer = wgpuDeviceCreateBuffer(gpu.device, &buffer_descriptor);
    require(buffer != nullptr, "hinted WebGPU readback creation failed");
    auto encoder = wgpuDeviceCreateCommandEncoder(gpu.device, nullptr);
    require(encoder != nullptr, "hinted WebGPU copy encoder creation failed");
    WGPUImageCopyTexture source{};
    source.texture = texture; source.aspect = WGPUTextureAspect_All;
    WGPUImageCopyBuffer destination{};
    destination.buffer = buffer;
    destination.layout.bytesPerRow = row_bytes; destination.layout.rowsPerImage = height;
    const WGPUExtent3D extent{width, height, 1U};
    wgpuCommandEncoderCopyTextureToBuffer(encoder, &source, &destination, &extent);
    auto command = wgpuCommandEncoderFinish(encoder, nullptr);
    require(command != nullptr, "hinted WebGPU copy command creation failed");
    wgpuQueueSubmit(gpu.queue, 1U, &command);
    map_request mapped{};
    wgpuBufferMapAsync(buffer, WGPUMapMode_Read, 0U, buffer_descriptor.size, on_buffer_mapped, &mapped);
    wait_for_gpu_callback(gpu.device, mapped, "hinted WebGPU readback mapping timed out");
    require(mapped.status == WGPUBufferMapAsyncStatus_Success, "hinted WebGPU readback mapping failed");
    const auto* bytes = static_cast<const std::uint8_t*>(
        wgpuBufferGetConstMappedRange(buffer, 0U, buffer_descriptor.size));
    require(bytes != nullptr, "hinted WebGPU mapped range unavailable");
    std::vector<std::uint8_t> pixels(static_cast<std::size_t>(buffer_descriptor.size));
    std::copy_n(bytes, pixels.size(), pixels.data());
    wgpuBufferUnmap(buffer);
    wgpuCommandBufferRelease(command); wgpuCommandEncoderRelease(encoder);
    wgpuBufferDestroy(buffer); wgpuBufferRelease(buffer);
    wgpuTextureViewRelease(view); wgpuTextureDestroy(texture); wgpuTextureRelease(texture);
    return pixels;
}
#endif

// The frame counters: what a frame created, uploaded and encoded, published
// when its outermost render call returns; the same scene rendered again
// creates no pipeline and writes no texture.
void verify_frame_counters(const gpu_context& gpu)
{
    using progpu::native::semantic_scene_builder;
    progpu_native_engine* engine = create_engine(gpu);
    progpu_native_frame_counters before{};
    before.struct_size = sizeof(before);
    require(progpu_native_engine_read_frame_counters(engine, &before) == PROGPU_NATIVE_STATUS_SUCCESS &&
        before.struct_size == sizeof(before) && before.frame_index == 0U &&
        before.render_pipelines_total == 0U && before.shader_modules_total == 0U,
        "engine creation waited for a pipeline or its shader module was not counted");
    progpu_native_frame_counters short_counters{};
    short_counters.struct_size = offsetof(progpu_native_frame_counters, groups_reencoded) - 1U;
    require(progpu_native_engine_read_frame_counters(engine, &short_counters) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "frame counters accepted a structure without its glyph counters");
    progpu_native_frame_counters minimal{};
    minimal.struct_size = offsetof(progpu_native_frame_counters, groups_reencoded);
    minimal.groups_reencoded = 77U;
    require(progpu_native_engine_read_frame_counters(engine, &minimal) == PROGPU_NATIVE_STATUS_SUCCESS &&
        minimal.struct_size == offsetof(progpu_native_frame_counters, groups_reencoded) &&
        minimal.groups_reencoded == 77U,
        "frame counters wrote past the size the caller knows");
    progpu_native_status wrong_thread = PROGPU_NATIVE_STATUS_SUCCESS;
    std::thread worker([&] {
        progpu_native_frame_counters other{};
        other.struct_size = sizeof(other);
        wrong_thread = progpu_native_engine_read_frame_counters(engine, &other);
    });
    worker.join();
    require(wrong_thread == PROGPU_NATIVE_STATUS_WRONG_THREAD, "frame counters were read from another thread");

    semantic_scene_builder builder(0x9463U, 1U);
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    require(builder.add_solid_brush({0.2F, 0.5F, 0.8F, 1.0F}, 1.0F, brush), "frame counter brush");
    for (std::uint32_t index = 0U; index < 16U; ++index) {
        progpu_native_analytic_primitive rectangle{};
        rectangle.kind = PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE;
        rectangle.x = static_cast<float>((index % 4U) * 16U);
        rectangle.y = static_cast<float>((index / 4U) * 16U);
        rectangle.width = rectangle.height = 12.0F;
        rectangle.corner_radius = 3.0F;
        rectangle.color = {1.0F, 1.0F, 1.0F, 1.0F};
        rectangle.transform = semantic_scene_builder::identity_transform();
        require(builder.draw_analytic({&rectangle, 1U}, {&brush, 1U},
                    {rectangle.x, rectangle.y, rectangle.width, rectangle.height}),
            "frame counter rectangle");
    }
    std::vector<std::byte> stream;
    require(builder.build(stream), "frame counter scene");
    progpu_native_scene_metrics scene_metrics{};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(engine, stream.data(), stream.size(), &scene_metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS, "frame counter scene update");

    WGPUTextureDescriptor texture_descriptor{};
    texture_descriptor.label = "ProGPU frame counter target";
    texture_descriptor.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
    texture_descriptor.dimension = WGPUTextureDimension_2D;
    texture_descriptor.size = {64U, 64U, 1U};
    texture_descriptor.format = WGPUTextureFormat_RGBA8Unorm;
    texture_descriptor.mipLevelCount = 1U;
    texture_descriptor.sampleCount = 1U;
    WGPUTexture texture = wgpuDeviceCreateTexture(gpu.device, &texture_descriptor);
    require(texture != nullptr, "frame counter target texture");
    WGPUTextureView view = wgpuTextureCreateView(texture, nullptr);
    require(view != nullptr, "frame counter target view");
    const auto render = [&] {
        progpu_native_scene_frame frame{};
        frame.struct_size = sizeof(frame);
        frame.width = frame.height = 64U;
        frame.dpi_scale = 1.0F;
        frame.target_view = reinterpret_cast<std::uintptr_t>(view);
        frame.clear_color = {0.0F, 0.0F, 0.0F, 1.0F};
        frame.scene_id = 0x9463U;
        frame.generation = 1U;
        progpu_native_scene_frame_metrics metrics{};
        metrics.struct_size = sizeof(metrics);
        require(progpu_native_engine_render_scene(engine, &frame, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
            "frame counter render");
        progpu_native_frame_counters counters{};
        counters.struct_size = sizeof(counters);
        require(progpu_native_engine_read_frame_counters(engine, &counters) == PROGPU_NATIVE_STATUS_SUCCESS,
            "frame counter read");
        return counters;
    };
    const auto first = render();
    const auto second = render();
    std::fprintf(stderr,
        "Frame counters: first pipelines=%llu modules=%llu buffer=%llu/%llu texture=%llu passes=%llu draws=%llu "
        "submits=%llu encode=%lluns; second pipelines=%llu buffer=%llu/%llu draws=%llu encode=%lluns\n",
        static_cast<unsigned long long>(first.render_pipelines_created),
        static_cast<unsigned long long>(first.shader_modules_created),
        static_cast<unsigned long long>(first.buffer_upload_bytes),
        static_cast<unsigned long long>(first.buffer_write_count),
        static_cast<unsigned long long>(first.texture_upload_bytes),
        static_cast<unsigned long long>(first.render_pass_count),
        static_cast<unsigned long long>(first.draw_call_count),
        static_cast<unsigned long long>(first.submit_count),
        static_cast<unsigned long long>(first.encode_nanoseconds),
        static_cast<unsigned long long>(second.render_pipelines_created),
        static_cast<unsigned long long>(second.buffer_upload_bytes),
        static_cast<unsigned long long>(second.buffer_write_count),
        static_cast<unsigned long long>(second.draw_call_count),
        static_cast<unsigned long long>(second.encode_nanoseconds));
    require(first.frame_index == 1U && first.render_pass_count != 0U && first.draw_call_count != 0U &&
        first.submit_count != 0U && first.buffer_upload_bytes != 0U && first.buffer_write_count != 0U &&
        first.encode_nanoseconds != 0U,
        "the first frame counted no pass, draw, submission or upload");
    require(second.frame_index == 2U && second.render_pipelines_created == 0U &&
        second.compute_pipelines_created == 0U && second.shader_modules_created == 0U &&
        second.pipeline_create_nanoseconds == 0U && second.texture_upload_bytes == 0U &&
        second.buffer_upload_bytes == 0U && second.buffer_write_count == 0U &&
        second.render_pipelines_total == first.render_pipelines_total &&
        second.groups_reencoded == 0U &&
        second.draw_call_count + second.render_bundles_replayed != 0U,
        "the unchanged frame created pipelines or uploaded what did not change");
    // The record of the keys this engine used, read back by a second engine.
    progpu_native_pipeline_record_info info{};
    info.struct_size = sizeof(info);
    require(progpu_native_engine_get_pipeline_record_info(engine, &info) == PROGPU_NATIVE_STATUS_SUCCESS &&
        info.used_keys >= 1U && info.stored_keys == 0U && info.key_mismatches == 0U,
        "the engine noted no pipeline keys or a key named two pipelines");
    std::size_t record_size = 0U;
    require(progpu_native_engine_write_pipeline_record(engine, nullptr, 0U, &record_size) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && record_size == 32U + 24U * info.used_keys,
        "the pipeline record size is not its header and keys");
    std::vector<std::byte> record(record_size);
    require(progpu_native_engine_write_pipeline_record(engine, record.data(), record.size(), &record_size) ==
            PROGPU_NATIVE_STATUS_SUCCESS && record_size == record.size(),
        "the pipeline record was not written");
    progpu_native_engine* reader = create_engine(gpu);
    progpu_native_pipeline_record_info read_info{};
    read_info.struct_size = sizeof(read_info);
    require(progpu_native_engine_read_pipeline_record(reader, record.data(), record.size()) ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        progpu_native_engine_get_pipeline_record_info(reader, &read_info) == PROGPU_NATIVE_STATUS_SUCCESS &&
        read_info.stored_keys == info.used_keys,
        "a record of the same build, adapter and format was not stored");
    auto foreign = record;
    foreign[8] ^= std::byte{1};
    require(progpu_native_engine_read_pipeline_record(reader, foreign.data(), foreign.size()) ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        progpu_native_engine_get_pipeline_record_info(reader, &read_info) == PROGPU_NATIVE_STATUS_SUCCESS &&
        read_info.stored_keys == 0U,
        "a record of another build was not ignored");
    require(progpu_native_engine_read_pipeline_record(reader, record.data(), record.size() - 1U) ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        progpu_native_engine_get_pipeline_record_info(reader, &read_info) == PROGPU_NATIVE_STATUS_SUCCESS &&
        read_info.stored_keys == 0U,
        "a truncated record was not ignored");
    progpu_native_engine_destroy(reader);
    wgpuTextureViewRelease(view);
    wgpuTextureDestroy(texture);
    wgpuTextureRelease(texture);
    progpu_native_engine_destroy(engine);
}

// A scene of rounded rectangles on an engine, rendered into a target of its
// own; returns the counters of the frame.
struct counted_scene final {
    WGPUTexture texture = nullptr;
    WGPUTextureView view = nullptr;

    explicit counted_scene(const gpu_context& gpu) {
        WGPUTextureDescriptor descriptor{};
        descriptor.label = "ProGPU prewarm target";
        descriptor.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
        descriptor.dimension = WGPUTextureDimension_2D;
        descriptor.size = {64U, 64U, 1U};
        descriptor.format = WGPUTextureFormat_RGBA8Unorm;
        descriptor.mipLevelCount = 1U;
        descriptor.sampleCount = 1U;
        texture = wgpuDeviceCreateTexture(gpu.device, &descriptor);
        require(texture != nullptr, "prewarm target texture");
        view = wgpuTextureCreateView(texture, nullptr);
        require(view != nullptr, "prewarm target view");
    }

    ~counted_scene() {
        wgpuTextureViewRelease(view);
        wgpuTextureDestroy(texture);
        wgpuTextureRelease(texture);
    }

    progpu_native_frame_counters render(progpu_native_engine* engine, std::uint64_t scene_id) const {
        using progpu::native::semantic_scene_builder;
        semantic_scene_builder builder(scene_id, 1U);
        std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_solid_brush({0.8F, 0.4F, 0.1F, 1.0F}, 1.0F, brush), "prewarm brush");
        for (std::uint32_t index = 0U; index < 8U; ++index) {
            progpu_native_analytic_primitive shape{};
            shape.kind = PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE;
            shape.x = static_cast<float>(index * 8U);
            shape.width = shape.height = 6.0F;
            shape.corner_radius = 2.0F;
            shape.color = {1.0F, 1.0F, 1.0F, 1.0F};
            shape.transform = semantic_scene_builder::identity_transform();
            require(builder.draw_analytic({&shape, 1U}, {&brush, 1U}, {shape.x, 0.0F, 6.0F, 6.0F}),
                "prewarm rectangle");
        }
        std::vector<std::byte> stream;
        require(builder.build(stream), "prewarm scene");
        progpu_native_scene_metrics scene_metrics{};
        scene_metrics.struct_size = sizeof(scene_metrics);
        require(progpu_native_engine_update_scene(engine, stream.data(), stream.size(), &scene_metrics) ==
                PROGPU_NATIVE_STATUS_SUCCESS, "prewarm scene update");
        progpu_native_scene_frame frame{};
        frame.struct_size = sizeof(frame);
        frame.width = frame.height = 64U;
        frame.dpi_scale = 1.0F;
        frame.target_view = reinterpret_cast<std::uintptr_t>(view);
        frame.clear_color = {0.0F, 0.0F, 0.0F, 1.0F};
        frame.scene_id = scene_id;
        frame.generation = 1U;
        progpu_native_scene_frame_metrics metrics{};
        metrics.struct_size = sizeof(metrics);
        require(progpu_native_engine_render_scene(engine, &frame, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
            "prewarm render");
        progpu_native_frame_counters counters{};
        counters.struct_size = sizeof(counters);
        require(progpu_native_engine_read_frame_counters(engine, &counters) == PROGPU_NATIVE_STATUS_SUCCESS,
            "prewarm counters");
        return counters;
    }
};

// The prewarm: pipelines of a record made on a worker thread before the first
// draw, frames rendered while it runs, and an engine destroyed while it runs.
// Each part has a device of its own, so its store starts empty.
void verify_prewarm()
{
    std::vector<std::byte> record;
    {
        auto gpu = create_gpu();
        progpu_native_engine* engine = create_engine(gpu);
        const counted_scene scene(gpu);
        const auto first = scene.render(engine, 0x9466U);
        require(first.render_pipelines_created != 0U, "the scene made no pipeline on a new device");
        std::size_t size = 0U;
        (void)progpu_native_engine_write_pipeline_record(engine, nullptr, 0U, &size);
        record.resize(size);
        require(progpu_native_engine_write_pipeline_record(engine, record.data(), size, &size) ==
                PROGPU_NATIVE_STATUS_SUCCESS, "prewarm record");
        progpu_native_engine_destroy(engine);
        release_gpu(gpu);
    }
    {
        // With the record: the prewarm makes the scene's pipelines, and the
        // first frame after it creates none.
        auto gpu = create_gpu();
        progpu_native_engine* engine = create_engine(gpu);
        require(progpu_native_engine_read_pipeline_record(engine, record.data(), record.size()) ==
                PROGPU_NATIVE_STATUS_SUCCESS &&
            progpu_native_engine_prewarm(engine) == PROGPU_NATIVE_STATUS_SUCCESS &&
            progpu_native_engine_wait_prewarm(engine) == PROGPU_NATIVE_STATUS_SUCCESS,
            "the prewarm of a record could not run");
        progpu_native_prewarm_status status{};
        status.struct_size = sizeof(status);
        require(progpu_native_engine_get_prewarm_status(engine, &status) == PROGPU_NATIVE_STATUS_SUCCESS &&
            status.running == 0U && status.queued != 0U && status.made != 0U,
            "the prewarm made nothing of the record");
        const counted_scene scene(gpu);
        const auto first = scene.render(engine, 0x9466U);
        progpu_native_pipeline_record_info prewarm_info{};
        prewarm_info.struct_size = sizeof(prewarm_info);
        (void)progpu_native_engine_get_pipeline_record_info(engine, &prewarm_info);
        std::fprintf(stderr, "Prewarm keys: reused=%llu mismatches=%llu\n",
            static_cast<unsigned long long>(prewarm_info.reused_pipelines),
            static_cast<unsigned long long>(prewarm_info.key_mismatches));
        std::fprintf(stderr, "Prewarm: queued=%llu made=%llu skipped=%llu %.2f ms; first frame pipelines=%llu waits=%llu\n",
            static_cast<unsigned long long>(status.queued), static_cast<unsigned long long>(status.made),
            static_cast<unsigned long long>(status.skipped), static_cast<double>(status.nanoseconds) / 1.0e6,
            static_cast<unsigned long long>(first.render_pipelines_created),
            static_cast<unsigned long long>(first.prewarm_waits));
        require(first.render_pipelines_created == 0U && first.shader_modules_created == 0U,
            "the first frame after the prewarm created a pipeline of the record");
        progpu_native_engine_destroy(engine);
        release_gpu(gpu);
    }
    {
        // Frames while the prewarm runs: each draw gets its pipeline once,
        // made by the frame, by the prewarm, or waited for.
        auto gpu = create_gpu();
        progpu_native_engine* engine = create_engine(gpu);
        require(progpu_native_engine_prewarm(engine) == PROGPU_NATIVE_STATUS_SUCCESS, "the common prewarm");
        const counted_scene scene(gpu);
        std::uint64_t created_first = 0U;
        std::uint64_t created_after = 0U;
        for (std::uint64_t frame = 0U; frame < 8U; ++frame) {
            const std::uint64_t count = scene.render(engine, 0x9467U + frame).render_pipelines_created;
            if (frame == 0U) {
                created_first = count;
            } else {
                created_after += count;
            }
        }
        require(progpu_native_engine_wait_prewarm(engine) == PROGPU_NATIVE_STATUS_SUCCESS, "the common prewarm wait");
        require(created_first <= 4U && created_after == 0U,
            "frames made a pipeline more than once while the prewarm ran");
        progpu_native_pipeline_record_info info{};
        info.struct_size = sizeof(info);
        require(progpu_native_engine_get_pipeline_record_info(engine, &info) == PROGPU_NATIVE_STATUS_SUCCESS &&
            info.key_mismatches == 0U, "a prewarmed pipeline did not match its key");
        progpu_native_engine_destroy(engine);
        release_gpu(gpu);
    }
    {
        // An engine destroyed while its prewarm runs: the store stops the
        // worker and releases what it made.
        auto gpu = create_gpu();
        progpu_native_engine* engine = create_engine(gpu);
        require(progpu_native_engine_prewarm(engine) == PROGPU_NATIVE_STATUS_SUCCESS, "the prewarm to cancel");
        progpu_native_engine_destroy(engine);
        release_gpu(gpu);
    }
}

// One call per frame: a stream submitted renders what the same stream updated
// and rendered renders; a stream the engine refuses renders nothing.
std::vector<std::uint8_t> read_target(const gpu_context& gpu, WGPUTexture texture, std::uint32_t extent)
{
    const std::uint32_t row_stride = (extent * 4U + 255U) & ~255U;
    WGPUBufferDescriptor buffer_descriptor{};
    buffer_descriptor.label = "ProGPU submit readback";
    buffer_descriptor.size = static_cast<std::uint64_t>(row_stride) * extent;
    buffer_descriptor.usage = WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead;
    WGPUBuffer buffer = wgpuDeviceCreateBuffer(gpu.device, &buffer_descriptor);
    require(buffer != nullptr, "submit readback buffer");
    WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(gpu.device, nullptr);
    WGPUImageCopyTexture source{};
    source.texture = texture;
    source.aspect = WGPUTextureAspect_All;
    WGPUImageCopyBuffer destination{};
    destination.buffer = buffer;
    destination.layout.bytesPerRow = row_stride;
    destination.layout.rowsPerImage = extent;
    const WGPUExtent3D size{extent, extent, 1U};
    wgpuCommandEncoderCopyTextureToBuffer(encoder, &source, &destination, &size);
    WGPUCommandBuffer command = wgpuCommandEncoderFinish(encoder, nullptr);
    wgpuQueueSubmit(gpu.queue, 1U, &command);
    map_request mapped{};
    wgpuBufferMapAsync(buffer, WGPUMapMode_Read, 0U, buffer_descriptor.size, on_buffer_mapped, &mapped);
    wait_for_gpu_callback(gpu.device, mapped, "submit readback mapping timed out");
    require(mapped.status == WGPUBufferMapAsyncStatus_Success, "submit readback mapping failed");
    const auto* bytes = static_cast<const std::uint8_t*>(
        wgpuBufferGetConstMappedRange(buffer, 0U, buffer_descriptor.size));
    std::vector<std::uint8_t> result(static_cast<std::size_t>(extent) * extent * 4U);
    for (std::uint32_t row = 0U; row < extent; ++row)
        std::copy_n(bytes + static_cast<std::size_t>(row) * row_stride, extent * 4U,
            result.data() + static_cast<std::size_t>(row) * extent * 4U);
    wgpuBufferUnmap(buffer);
    wgpuCommandBufferRelease(command);
    wgpuCommandEncoderRelease(encoder);
    wgpuBufferDestroy(buffer);
    wgpuBufferRelease(buffer);
    return result;
}

void verify_scene_stream_submit(const gpu_context& gpu)
{
    using progpu::native::semantic_scene_builder;
    constexpr std::uint32_t extent = 64U;
    const auto make_stream = [](std::uint64_t scene_id, std::uint64_t generation) {
        semantic_scene_builder builder(scene_id, generation);
        std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_solid_brush({0.9F, 0.3F, 0.1F, 1.0F}, 1.0F, brush), "submit brush");
        for (std::uint32_t index = 0U; index < 6U; ++index) {
            progpu_native_analytic_primitive shape{};
            shape.kind = (index % 2U) == 0U ? PROGPU_NATIVE_PRIMITIVE_RECTANGLE : PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE;
            shape.x = static_cast<float>(index * 10U + 1U);
            shape.y = static_cast<float>(index * 7U + 2U);
            shape.width = shape.height = 9.0F;
            shape.corner_radius = 2.0F;
            shape.color = {1.0F, 1.0F, 1.0F, 1.0F};
            shape.transform = semantic_scene_builder::identity_transform();
            require(builder.draw_analytic({&shape, 1U}, {&brush, 1U}, {shape.x, shape.y, 9.0F, 9.0F}),
                "submit shape");
        }
        std::vector<std::byte> stream;
        require(builder.build(stream), "submit stream");
        return stream;
    };
    const auto make_target = [&](WGPUTexture& texture, WGPUTextureView& view) {
        WGPUTextureDescriptor descriptor{};
        descriptor.label = "ProGPU submit target";
        descriptor.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
        descriptor.dimension = WGPUTextureDimension_2D;
        descriptor.size = {extent, extent, 1U};
        descriptor.format = WGPUTextureFormat_RGBA8Unorm;
        descriptor.mipLevelCount = 1U;
        descriptor.sampleCount = 1U;
        texture = wgpuDeviceCreateTexture(gpu.device, &descriptor);
        view = wgpuTextureCreateView(texture, nullptr);
        require(texture != nullptr && view != nullptr, "submit target");
    };
    const auto frame_for = [&](WGPUTextureView view) {
        progpu_native_scene_frame frame{};
        frame.struct_size = sizeof(frame);
        frame.width = frame.height = extent;
        frame.dpi_scale = 1.0F;
        frame.target_view = reinterpret_cast<std::uintptr_t>(view);
        frame.clear_color = {0.0F, 0.0F, 0.0F, 1.0F};
        // Ignored by the submit: the stream names its scene and generation.
        frame.scene_id = 77U;
        frame.generation = 99U;
        return frame;
    };
    const auto stream = make_stream(0x9468U, 1U);

    progpu_native_engine* reference_engine = create_engine(gpu);
    WGPUTexture reference_texture = nullptr;
    WGPUTextureView reference_view = nullptr;
    make_target(reference_texture, reference_view);
    progpu_native_scene_metrics scene_metrics{};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(reference_engine, stream.data(), stream.size(), &scene_metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS, "submit reference update");
    auto reference_frame = frame_for(reference_view);
    reference_frame.scene_id = 0x9468U;
    reference_frame.generation = 1U;
    progpu_native_scene_frame_metrics frame_metrics{};
    frame_metrics.struct_size = sizeof(frame_metrics);
    require(progpu_native_engine_render_scene(reference_engine, &reference_frame, &frame_metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS, "submit reference render");
    const auto expected = read_target(gpu, reference_texture, extent);

    progpu_native_engine* engine = create_engine(gpu);
    WGPUTexture texture = nullptr;
    WGPUTextureView view = nullptr;
    make_target(texture, view);
    const auto frame = frame_for(view);
    progpu_native_scene_frame_metrics submitted{};
    submitted.struct_size = sizeof(submitted);
    require(progpu_native_engine_submit_scene_stream(engine, &frame, stream.data(), stream.size(), nullptr,
                &submitted) == PROGPU_NATIVE_STATUS_SUCCESS && submitted.draw_call_count != 0U,
        "the submitted stream did not render");
    require(read_target(gpu, texture, extent) == expected,
        "the submitted stream rendered other pixels than its update and render");
    // The same stream again: no validation, the same pixels.
    progpu_native_scene_metrics again{};
    again.struct_size = sizeof(again);
    require(progpu_native_engine_submit_scene_stream(engine, &frame, stream.data(), stream.size(), &again,
                &submitted) == PROGPU_NATIVE_STATUS_SUCCESS &&
            (again.flags & PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED) != 0U &&
            read_target(gpu, texture, extent) == expected,
        "the same stream submitted again was validated or rendered otherwise");
    // A stream the engine refuses renders nothing and keeps the installed scene.
    auto broken = make_stream(0x9468U, 2U);
    broken[8] = std::byte{0xFF};
    require(progpu_native_engine_submit_scene_stream(engine, &frame, broken.data(), broken.size(), nullptr,
                &submitted) != PROGPU_NATIVE_STATUS_SUCCESS,
        "a broken stream was accepted");
    require(progpu_native_engine_submit_scene_stream(engine, &frame, stream.data(), 8U, nullptr, &submitted) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        progpu_native_engine_submit_scene_stream(engine, nullptr, stream.data(), stream.size(), nullptr,
            &submitted) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "a submit without its frame or header was accepted");
    wgpuTextureViewRelease(view);
    wgpuTextureDestroy(texture);
    wgpuTextureRelease(texture);
    wgpuTextureViewRelease(reference_view);
    wgpuTextureDestroy(reference_texture);
    wgpuTextureRelease(reference_texture);
    progpu_native_engine_destroy(engine);
    progpu_native_engine_destroy(reference_engine);
}

// Retained groups, flattened (#470 stage 1): a tree of groups draws the pixels
// of the same scene written whole, and a frame with no delta reuses the scene.
void verify_group_pixels(const gpu_context& gpu)
{
    using progpu::native::semantic_scene_builder;
    namespace groups = progpu::native::groups;
    constexpr std::uint32_t extent = 64U;
    const auto shape = [](std::uint32_t kind, float x, float y, float size) {
        progpu_native_analytic_primitive value{};
        value.kind = kind;
        value.x = x;
        value.y = y;
        value.width = value.height = size;
        value.corner_radius = 3.0F;
        value.color = {1.0F, 1.0F, 1.0F, 1.0F};
        value.transform = semantic_scene_builder::identity_transform();
        return value;
    };
    // The content of a group, in its own coordinates.
    const auto content = [&](semantic_scene_builder& builder, std::uint32_t kind, progpu_native_color color,
                             float size, std::uint32_t state) {
        std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_solid_brush(color, 1.0F, brush), "group brush");
        const auto first = shape(kind, 0.0F, 0.0F, size);
        const auto second = shape(kind, size + 2.0F, 2.0F, size * 0.5F);
        require(builder.draw_analytic({&first, 1U}, {&brush, 1U}, {0.0F, 0.0F, size, size}, state) &&
                builder.draw_analytic({&second, 1U}, {&brush, 1U}, {size + 2.0F, 2.0F, size * 0.5F, size * 0.5F},
                    state),
            "group content");
    };
    const progpu_native_color red{0.9F, 0.2F, 0.1F, 1.0F};
    const progpu_native_color green{0.1F, 0.8F, 0.3F, 1.0F};
    const progpu_native_color blue{0.2F, 0.3F, 0.9F, 1.0F};
    const auto translation = [](float x, float y) { return progpu_native_affine_2d{1.0F, 0.0F, 0.0F, 1.0F, x, y}; };

    // The scene written whole.
    const auto state_of = [&](semantic_scene_builder& builder, const progpu_native_affine_2d& transform) {
        auto state = semantic_scene_builder::identity_state();
        state.transform = transform;
        std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_state(state, index), "group reference state");
        return index;
    };
    progpu_native_scene_layer faded{};
    faded.struct_size = sizeof(faded);
    faded.opacity = 0.5F;
    faded.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    faded.mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    faded.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    auto clipped = faded;
    clipped.opacity = 1.0F;
    clipped.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS;
    clipped.bounds = {30.0F, 30.0F, 20.0F, 20.0F};
    const auto whole_scene = [&](float x1, float y1, progpu_native_color third, std::uint64_t generation) {
        semantic_scene_builder whole(0x9471U, generation);
        require(whole.save(state_of(whole, translation(x1, y1))), "reference save 1");
        content(whole, PROGPU_NATIVE_PRIMITIVE_RECTANGLE, red, 12.0F, PROGPU_NATIVE_SCENE_NO_INDEX);
        require(whole.push_layer(faded), "reference layer 2");
        require(whole.save(state_of(whole, translation(x1 + 4.0F, y1 + 20.0F))), "reference save 2");
        content(whole, PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, green, 10.0F, PROGPU_NATIVE_SCENE_NO_INDEX);
        require(whole.restore() && whole.pop_layer() && whole.restore(), "reference end 1");
        require(whole.push_layer(clipped), "reference layer 3");
        require(whole.save(state_of(whole, translation(30.0F, 30.0F))), "reference save 3");
        content(whole, PROGPU_NATIVE_PRIMITIVE_RECTANGLE, third, 24.0F, PROGPU_NATIVE_SCENE_NO_INDEX);
        require(whole.restore() && whole.pop_layer(), "reference end 3");
        std::vector<std::byte> bytes;
        require(whole.build(bytes), "reference scene");
        return bytes;
    };
    const auto whole_stream = whole_scene(10.0F, 5.0F, blue, 1U);

    // The same as groups.
    const auto fragment = [&](std::uint32_t kind, progpu_native_color color, float size) {
        semantic_scene_builder builder(0x9472U, 1U);
        content(builder, kind, color, size, PROGPU_NATIVE_SCENE_NO_INDEX);
        std::vector<std::byte> bytes;
        require(builder.build(bytes), "group fragment");
        return bytes;
    };
    auto properties = groups::default_properties();
    groups::delta_writer delta;
    properties.transform = translation(10.0F, 5.0F);
    delta.add(1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, properties);
    properties.transform = translation(4.0F, 20.0F);
    properties.opacity = 0.5F;
    delta.add(2U, 1U, PROGPU_NATIVE_GROUP_APPEND, properties);
    properties = groups::default_properties();
    properties.transform = translation(30.0F, 30.0F);
    properties.clip_kind = PROGPU_NATIVE_GROUP_CLIP_RECTANGLE;
    properties.clip_rect = {0.0F, 0.0F, 20.0F, 20.0F};
    delta.add(3U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, properties);
    delta.content(1U, fragment(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, red, 12.0F));
    delta.content(2U, fragment(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, green, 10.0F));
    delta.content(3U, fragment(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, blue, 24.0F));
    const auto first_delta = delta.build(0x9473U, 1U);

    WGPUTextureDescriptor descriptor{};
    descriptor.label = "ProGPU group target";
    descriptor.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
    descriptor.dimension = WGPUTextureDimension_2D;
    descriptor.size = {extent, extent, 1U};
    descriptor.format = WGPUTextureFormat_RGBA8Unorm;
    descriptor.mipLevelCount = 1U;
    descriptor.sampleCount = 1U;
    WGPUTexture texture = wgpuDeviceCreateTexture(gpu.device, &descriptor);
    WGPUTextureView view = wgpuTextureCreateView(texture, nullptr);
    require(texture != nullptr && view != nullptr, "group target");
    progpu_native_scene_frame frame{};
    frame.struct_size = sizeof(frame);
    frame.width = frame.height = extent;
    frame.dpi_scale = 1.0F;
    frame.target_view = reinterpret_cast<std::uintptr_t>(view);
    frame.clear_color = {0.0F, 0.0F, 0.0F, 1.0F};
    progpu_native_scene_frame_metrics metrics{};
    metrics.struct_size = sizeof(metrics);

    progpu_native_engine* reference_engine = create_engine(gpu);
    require(progpu_native_engine_submit_scene_stream(reference_engine, &frame, whole_stream.data(),
                whole_stream.size(), nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "the whole scene did not render");
    const auto expected = read_target(gpu, texture, extent);
    progpu_native_engine_destroy(reference_engine);

    progpu_native_engine* engine = create_engine(gpu);
    progpu_native_scene_metrics scene_metrics{};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_submit_scene_stream(engine, &frame, first_delta.data(), first_delta.size(),
                &scene_metrics, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "the groups did not render");
    require(read_target(gpu, texture, extent) == expected, "the groups drew other pixels than the whole scene");
    progpu_native_group_info info{};
    info.struct_size = sizeof(info);
    require(progpu_native_engine_get_group(engine, 0x9473U, 2U, &info) == PROGPU_NATIVE_STATUS_SUCCESS &&
            info.parent_id == 1U && info.properties.opacity == 0.5F && info.content_size != 0U,
        "the group tree was not kept");

    // A frame with no delta: the same scene, taken as a snapshot.
    const auto empty_delta = groups::delta_writer{}.build(0x9473U, 2U);
    require(progpu_native_engine_submit_scene_stream(engine, &frame, empty_delta.data(), empty_delta.size(),
                &scene_metrics, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
            (scene_metrics.flags & PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED) != 0U &&
            read_target(gpu, texture, extent) == expected,
        "a frame with no delta was not a snapshot of the scene");

    // A second frame that moves one group and replaces the content of another:
    // the pixels of the whole scene written with the same changes.
    {
        reference_engine = create_engine(gpu);
        const auto changed_stream = whole_scene(12.0F, 6.0F, red, 1U);
        require(progpu_native_engine_submit_scene_stream(reference_engine, &frame, changed_stream.data(),
                    changed_stream.size(), nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
            "the changed whole scene did not render");
        const auto changed_expected = read_target(gpu, texture, extent);
        progpu_native_engine_destroy(reference_engine);
        groups::delta_writer change;
        auto moved = groups::default_properties();
        moved.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
        moved.transform = translation(12.0F, 6.0F);
        change.properties(1U, moved);
        change.content(3U, fragment(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, red, 24.0F));
        const auto change_delta = change.build(0x9473U, 3U);
        require(progpu_native_engine_submit_scene_stream(engine, &frame, change_delta.data(), change_delta.size(),
                    nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
            "the changed groups did not render");
        require(read_target(gpu, texture, extent) == changed_expected,
            "the changed groups drew other pixels than the changed whole scene");
    }

    // A refused delta leaves the tree and the picture as they were.
    groups::delta_writer refused;
    refused.remove(42U);
    const auto refused_delta = refused.build(0x9473U, 4U);
    require(progpu_native_engine_submit_scene_stream(engine, &frame, refused_delta.data(), refused_delta.size(),
                nullptr, &metrics) != PROGPU_NATIVE_STATUS_SUCCESS &&
            progpu_native_engine_get_group(engine, 0x9473U, 3U, &info) == PROGPU_NATIVE_STATUS_SUCCESS,
        "a refused delta changed the tree");

    // Groups compiled on their own (#470 stage 2): a tree of groups with no clip
    // and no opacity is drawn from a compiled scene per group in one root pass,
    // with the pixels of the same scene written whole, through changed contents,
    // transforms, added and removed groups, and a change to the flattened path
    // and back.
    {
        const auto plain_scene = [&](float x1, float y1, progpu_native_color third, bool fourth,
                                     std::uint64_t generation) {
            semantic_scene_builder whole(0x9475U, generation);
            require(whole.save(state_of(whole, translation(x1, y1))), "plain save 1");
            content(whole, PROGPU_NATIVE_PRIMITIVE_RECTANGLE, red, 12.0F, PROGPU_NATIVE_SCENE_NO_INDEX);
            require(whole.save(state_of(whole, translation(x1 + 4.0F, y1 + 20.0F))), "plain save 2");
            content(whole, PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, green, 10.0F, PROGPU_NATIVE_SCENE_NO_INDEX);
            require(whole.restore() && whole.restore(), "plain end 1");
            require(whole.save(state_of(whole, translation(30.0F, 30.0F))), "plain save 3");
            content(whole, PROGPU_NATIVE_PRIMITIVE_RECTANGLE, third, 24.0F, PROGPU_NATIVE_SCENE_NO_INDEX);
            require(whole.restore(), "plain end 3");
            if (fourth) {
                require(whole.save(state_of(whole, translation(2.0F, 40.0F))), "plain save 4");
                content(whole, PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, blue, 8.0F, PROGPU_NATIVE_SCENE_NO_INDEX);
                require(whole.restore(), "plain end 4");
            }
            std::vector<std::byte> bytes;
            require(whole.build(bytes), "plain scene");
            return bytes;
        };
        const auto expected_of = [&](const std::vector<std::byte>& stream) {
            progpu_native_engine* reference = create_engine(gpu);
            require(progpu_native_engine_submit_scene_stream(reference, &frame, stream.data(), stream.size(), nullptr,
                        &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "the plain whole scene did not render");
            const auto pixels = read_target(gpu, texture, extent);
            progpu_native_engine_destroy(reference);
            return pixels;
        };
        const auto submit = [&](const std::vector<std::byte>& stream, progpu_native_scene_metrics* reused) {
            require(progpu_native_engine_submit_scene_stream(engine, &frame, stream.data(), stream.size(), reused,
                        &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "the compiled groups did not render");
            return read_target(gpu, texture, extent);
        };
        constexpr std::uint64_t scene = 0x9476U;
        auto plain = groups::default_properties();
        groups::delta_writer build;
        plain.transform = translation(10.0F, 5.0F);
        build.add(1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(4.0F, 20.0F);
        build.add(2U, 1U, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(30.0F, 30.0F);
        build.add(3U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        build.content(1U, fragment(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, red, 12.0F));
        build.content(2U, fragment(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, green, 10.0F));
        build.content(3U, fragment(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, blue, 24.0F));
        const auto first_expected = expected_of(plain_scene(10.0F, 5.0F, blue, false, 1U));
        require(submit(build.build(scene, 1U), nullptr) == first_expected,
            "the compiled groups drew other pixels than the whole scene");
        require(metrics.draw_call_count != 0U, "the compiled groups drew nothing");

        // No delta: nothing is compiled, the same pixels.
        progpu_native_scene_metrics reused{};
        reused.struct_size = sizeof(reused);
        require(submit(groups::delta_writer{}.build(scene, 2U), &reused) == first_expected &&
                (reused.flags & PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED) != 0U && metrics.command_count == 0U &&
                metrics.draw_call_count != 0U,
            "a frame of compiled groups with no delta compiled or drew otherwise");
        // The groups share pages (#471): the tree is one draw, and a frame with no
        // delta writes none of their bytes.
        require(metrics.draw_call_count == 1U && metrics.vertex_upload_bytes == 0U &&
                metrics.index_upload_bytes == 0U && metrics.brush_upload_bytes == 0U,
            "the compiled groups did not draw from their shared page in one call, or wrote it again");

        // A moved group with a child: their translations are written to their
        // transform slots and nothing is compiled.
        groups::delta_writer move;
        auto moved = groups::default_properties();
        moved.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
        moved.transform = translation(12.0F, 6.0F);
        move.properties(1U, moved);
        const auto moved_expected = expected_of(plain_scene(12.0F, 6.0F, blue, false, 1U));
        require(submit(move.build(scene, 3U), nullptr) == moved_expected && metrics.command_count == 0U &&
                metrics.uniform_upload_bytes != 0U,
            "a moved compiled group drew other pixels or was compiled again");
        // In the shared page a move writes the vertices of the moved groups only.
        require(metrics.vertex_upload_bytes != 0U && metrics.index_upload_bytes == 0U &&
                metrics.brush_upload_bytes == 0U && metrics.draw_call_count == 1U,
            "a moved compiled group wrote more than its vertices to the shared page");

        // A replaced content and an added group.
        groups::delta_writer change;
        change.properties(1U, moved);
        change.content(3U, fragment(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, red, 24.0F));
        plain = groups::default_properties();
        plain.transform = translation(2.0F, 40.0F);
        change.add(4U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        change.content(4U, fragment(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, blue, 8.0F));
        require(submit(change.build(scene, 4U), nullptr) == expected_of(plain_scene(12.0F, 6.0F, red, true, 1U)),
            "the changed compiled groups drew other pixels than the changed whole scene");

        // A removed group.
        groups::delta_writer removal;
        removal.remove(4U);
        const auto removed_expected = expected_of(plain_scene(12.0F, 6.0F, red, false, 1U));
        require(submit(removal.build(scene, 5U), nullptr) == removed_expected,
            "a removed compiled group was still drawn");

        // Frames that keep the compiles of the groups after a removal: a frame with
        // no delta, and moves that write the moved group's vertices in the shared
        // page (without a page, the root pass would keep its bundles and write the
        // slot).
        require(submit(groups::delta_writer{}.build(scene, 6U), nullptr) == removed_expected,
            "a frame with no delta after a removal drew other pixels");
        groups::delta_writer move_back;
        auto placed = groups::default_properties();
        placed.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
        placed.transform = translation(10.0F, 5.0F);
        move_back.properties(1U, placed);
        // The expected pixels first: their engine writes the metrics too.
        const auto placed_expected = expected_of(plain_scene(10.0F, 5.0F, red, false, 1U));
        const auto placed_pixels = submit(move_back.build(scene, 7U), nullptr);
        require(placed_pixels == placed_expected && metrics.command_count == 0U,
            "a group moved after a removal drew other pixels or was compiled again");
        groups::delta_writer move_again;
        move_again.properties(1U, moved);
        require(submit(move_again.build(scene, 8U), nullptr) == removed_expected,
            "a group moved back after a removal drew other pixels");

        // A clip sends the tree to the flattened path, and taking it away brings it
        // back; the clip holds the whole content, so the pixels stay.
        groups::delta_writer clip;
        auto clipped_group = groups::default_properties();
        clipped_group.mask = PROGPU_NATIVE_GROUP_PROPERTY_CLIP;
        clipped_group.clip_kind = PROGPU_NATIVE_GROUP_CLIP_RECTANGLE;
        clipped_group.clip_rect = {0.0F, 0.0F, 30.0F, 30.0F};
        clip.properties(3U, clipped_group);
        require(submit(clip.build(scene, 9U), nullptr) == removed_expected,
            "a clipped tree drew other pixels on the flattened path");
        groups::delta_writer unclip;
        clipped_group.clip_kind = PROGPU_NATIVE_GROUP_CLIP_NONE;
        clipped_group.clip_rect = {};
        unclip.properties(3U, clipped_group);
        unclip.content(2U, fragment(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, green, 10.0F));
        require(submit(unclip.build(scene, 10U), nullptr) == removed_expected,
            "a tree back from the flattened path drew other pixels");
        // And to the flattened path again, after compiled frames that changed the tree.
        groups::delta_writer clip_again;
        clipped_group.clip_kind = PROGPU_NATIVE_GROUP_CLIP_RECTANGLE;
        clipped_group.clip_rect = {0.0F, 0.0F, 30.0F, 30.0F};
        clip_again.properties(3U, clipped_group);
        clip_again.properties(1U, moved);
        require(submit(clip_again.build(scene, 11U), nullptr) == removed_expected &&
                submit(groups::delta_writer{}.build(scene, 12U), nullptr) == removed_expected,
            "the flattened path drew a stream of the tree from before the compiled frames");
    }

    // The shared page of a tree (#471) with a group whose content has a clip in its
    // states: that group keeps its translation in its vertices and draws under its
    // own scissor, between groups that take theirs late. Each frame is compared
    // with the same tree drawn on the flattened path (a frame that captures CPU
    // stages takes it).
    {
        constexpr std::uint64_t scene = 0x9477U;
        const auto clipped_fragment = [&](progpu_native_color color, float size) {
            semantic_scene_builder builder(0x9478U, 1U);
            auto state = semantic_scene_builder::identity_state();
            state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
            state.clip_rect = {1.0F, 1.0F, size * 0.75F, size * 0.75F};
            std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
            require(builder.add_state(state, index), "clipped group state");
            content(builder, PROGPU_NATIVE_PRIMITIVE_RECTANGLE, color, size, index);
            std::vector<std::byte> bytes;
            require(builder.build(bytes), "clipped group fragment");
            return bytes;
        };
        progpu_native_engine* flattened = create_engine(gpu);
        const auto compare = [&](const std::vector<std::byte>& delta, const char* what) {
            auto captured = frame;
            captured.flags = PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES;
            require(progpu_native_engine_submit_scene_stream(flattened, &captured, delta.data(), delta.size(),
                        nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "the flattened tree did not render");
            const auto expected = read_target(gpu, texture, extent);
            require(progpu_native_engine_submit_scene_stream(engine, &frame, delta.data(), delta.size(), nullptr,
                        &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "the paged tree did not render");
            // One draw per run of groups under one scissor: here three.
            require(read_target(gpu, texture, extent) == expected && metrics.draw_call_count == 3U, what);
        };
        auto plain = groups::default_properties();
        groups::delta_writer build;
        plain.transform = translation(6.0F, 4.0F);
        build.add(1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(20.0F, 10.0F);
        build.add(2U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(3.0F, 12.0F);
        build.add(3U, 2U, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(40.0F, 30.0F);
        build.add(4U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        build.content(1U, fragment(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, red, 12.0F));
        build.content(2U, clipped_fragment(green, 16.0F));
        build.content(3U, fragment(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, blue, 10.0F));
        build.content(4U, fragment(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, red, 8.0F));
        compare(build.build(scene, 1U), "a paged tree with a clipped group drew other pixels than the flattened tree");
        compare(groups::delta_writer{}.build(scene, 2U), "a paged tree with no delta drew other pixels");
        // The clipped group moves with its child: it is compiled again, the child
        // writes its vertices with the new translation.
        groups::delta_writer move;
        auto moved = groups::default_properties();
        moved.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
        moved.transform = translation(24.0F, 7.0F);
        move.properties(2U, moved);
        compare(move.build(scene, 3U), "a moved clipped group drew other pixels in the paged tree");
        // A changed content of another size relays the page out.
        groups::delta_writer change;
        change.content(1U, clipped_fragment(blue, 14.0F));
        change.remove(4U);
        compare(change.build(scene, 4U), "a relaid paged tree drew other pixels than the flattened tree");
        progpu_native_engine_destroy(flattened);
    }

    // Groups that draw glyph runs (#470): compiled on their own and drawn from the
    // shared page of the tree, with the pixels of the same tree on the flattened
    // path, through a move (written to the page), a changed run and a frame with
    // no delta. Then glyphs large enough that a few fill the atlas at
    // its largest size: a group whose new glyphs find it full starts a new epoch
    // of the atlas, and the groups compiled before it are compiled again with
    // their glyphs placed anew. The atlas also grows on the way, while the
    // raster work of the groups compiled before in the frame is not submitted.
    {
        constexpr std::uint64_t scene = 0x947AU;
        // A notched glyph outline of eight units, rasterized at `scale` and drawn
        // eight pixels wide, after a background rectangle.
        const auto glyph_fragment = [&](progpu_native_color color, float scale, std::uint32_t count, bool styled) {
            semantic_scene_builder builder(0x947BU, 1U);
            std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
            require(builder.add_solid_brush({0.3F, 0.3F, 0.3F, 1.0F}, 1.0F, brush), "glyph group brush");
            const auto back = shape(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 0.0F, 0.0F, 10.0F);
            require(builder.draw_analytic({&back, 1U}, {&brush, 1U}, {0.0F, 0.0F, 10.0F, 10.0F}),
                "glyph group background");
            const std::array segments{
                progpu_native_path_segment{{0.0F, 0.0F}, {8.0F, 0.0F}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
                progpu_native_path_segment{{8.0F, 0.0F}, {8.0F, 8.0F}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
                progpu_native_path_segment{{8.0F, 8.0F}, {3.0F, 5.0F}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
                progpu_native_path_segment{{3.0F, 5.0F}, {0.0F, 8.0F}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
                progpu_native_path_segment{{0.0F, 8.0F}, {0.0F, 0.0F}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
            const progpu_native_scene_glyph_outline outline{0U, static_cast<std::uint32_t>(segments.size()), 0.0F, 0.0F,
                8.0F, 8.0F, scale, 0.0F};
            std::uint32_t glyph_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
            require(builder.add_glyph_outlines({&outline, 1U}, segments, glyph_resource), "glyph group outlines");
            std::uint32_t style = PROGPU_NATIVE_SCENE_NO_INDEX;
            if (styled) {
                progpu_native_scene_text_style value{};
                value.color = color;
                require(builder.add_text_style(value, style), "glyph group style");
            }
            std::vector<progpu_native_positioned_glyph> glyphs;
            for (std::uint32_t index = 0U; index < count; ++index) {
                glyphs.push_back({0U, 0U, {1.0F + static_cast<float>(index) * 9.0F, 9.0F}, {1.0F, 0.0F},
                    {0.0F, 1.0F}, color, 1.0F / scale, 0.0F, 0.0F, 0.0F});
            }
            require(builder.draw_glyph_run(glyph_resource, glyphs,
                        {1.0F, 1.0F, static_cast<float>(count) * 9.0F, 8.0F}, PROGPU_NATIVE_SCENE_NO_INDEX, style),
                "glyph group run");
            std::vector<std::byte> bytes;
            require(builder.build(bytes), "glyph group fragment");
            return bytes;
        };
        progpu_native_engine* flattened = create_engine(gpu);
        progpu_native_engine* glyph_engine = create_engine(gpu);
        progpu_native_scene_metrics reused{};
        reused.struct_size = sizeof(reused);
        const auto compare = [&](const std::vector<std::byte>& delta, const char* what,
                                 bool allow_atlas_repack_tie = false) {
            auto captured = frame;
            captured.flags = PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES;
            require(progpu_native_engine_submit_scene_stream(flattened, &captured, delta.data(), delta.size(),
                        nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "the flattened glyph tree did not render");
            const auto expected = read_target(gpu, texture, extent);
            require(progpu_native_engine_submit_scene_stream(glyph_engine, &frame, delta.data(), delta.size(),
                        &reused, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "the compiled glyph groups did not render");
            const auto actual = read_target(gpu, texture, extent);
            if (actual == expected) {
                return;
            }
            if (allow_atlas_repack_tie && actual.size() == expected.size()) {
                std::size_t diff_pixels = 0U;
                int max_diff = 0;
                for (std::size_t p = 0U; p + 3U < actual.size(); p += 4U) {
                    int pd = 0;
                    for (std::size_t c = 0U; c < 4U; ++c) {
                        pd = std::max(pd, std::abs(static_cast<int>(actual[p + c]) - static_cast<int>(expected[p + c])));
                    }
                    if (pd > 0) {
                        ++diff_pixels;
                        max_diff = std::max(max_diff, pd);
                    }
                }
                if (max_diff <= 1 && diff_pixels <= 4U) {
                    return;
                }
            }
            require(false, what);
        };
        auto plain = groups::default_properties();
        groups::delta_writer build;
        plain.transform = translation(2.0F, 3.0F);
        build.add(1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(5.0F, 22.0F);
        build.add(2U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(3.0F, 14.0F);
        build.add(3U, 2U, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(30.5F, 44.0F);
        build.add(4U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        build.content(1U, glyph_fragment(red, 1.0F, 4U, false));
        build.content(2U, glyph_fragment(green, 1.0F, 3U, true));
        build.content(3U, fragment(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, blue, 10.0F));
        build.content(4U, glyph_fragment(blue, 2.0F, 2U, true));
        compare(build.build(scene, 1U), "compiled glyph groups drew other pixels than the flattened tree");
        // A frame with no delta compiles nothing: the groups are drawn from their
        // compiles (the flattened path would replay its scene, a command list each).
        compare(groups::delta_writer{}.build(scene, 2U), "compiled glyph groups with no delta drew other pixels");
        require(metrics.command_count == 0U && metrics.draw_call_count != 0U &&
                (reused.flags & PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED) != 0U,
            "a frame of glyph groups with no delta compiled them again");
        groups::delta_writer move;
        auto moved = groups::default_properties();
        moved.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
        moved.transform = translation(7.0F, 25.0F);
        move.properties(2U, moved);
        compare(move.build(scene, 3U), "a moved glyph group drew other pixels than the flattened tree");
        // Its translation goes into its glyph instances in the shared page.
        require(metrics.command_count == 0U && metrics.vertex_upload_bytes != 0U,
            "a moved glyph group was compiled again");
        groups::delta_writer change;
        change.content(1U, glyph_fragment(green, 1.0F, 5U, true));
        compare(change.build(scene, 4U), "a changed glyph group drew other pixels than the flattened tree");

        // Large glyphs: each tile is about 1,290 texels wide, nine fill the atlas.
        groups::delta_writer large;
        large.content(1U, glyph_fragment(red, 160.0F, 1U, false));
        large.content(4U, glyph_fragment(blue, 150.0F, 1U, true));
        compare(large.build(scene, 5U), "large glyph groups drew other pixels than the flattened tree");
        for (std::uint32_t turn = 0U; turn < 12U; ++turn) {
            groups::delta_writer next;
            next.content(4U, glyph_fragment(blue, 140.0F - static_cast<float>(turn), 1U, (turn % 2U) == 0U));
            if ((turn % 3U) == 0U) {
                auto placed = moved;
                placed.transform = (turn % 2U) == 0U ? translation(5.0F, 22.0F) : translation(7.0F, 25.0F);
                next.properties(2U, placed);
            }
            compare(next.build(scene, 6U + turn),
                "glyph groups drew other pixels than the flattened tree after the atlas filled", true);
        }
        compare(groups::delta_writer{}.build(scene, 20U),
            "glyph groups with no delta drew other pixels after the atlas filled", true);
        require(metrics.command_count == 0U && (reused.flags & PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED) != 0U,
            "glyph groups were compiled again on a frame with no delta");

        // A glyph group replaced by another for 2,000 frames: the shared page, the
        // compiled scenes of the groups and their glyph buffers stay flat. A group's
        // own buffers are sized to its content (step 20), so the bytes may differ by
        // what one group holds: a group left behind would add its buffers each frame.
        const auto snapshot = [&]() {
            progpu_native_gpu_memory_snapshot value{};
            value.struct_size = sizeof(value);
            require(progpu_native_engine_get_gpu_memory_snapshot(glyph_engine, &value) ==
                    PROGPU_NATIVE_STATUS_SUCCESS,
                "the memory of the glyph engine could not be read");
            return value;
        };
        progpu_native_gpu_memory_snapshot settled{};
        for (std::uint64_t index = 0U; index < 2000U; ++index) {
            groups::delta_writer turn;
            const std::uint64_t id = 100U + index;
            if (index != 0U) {
                turn.remove(id - 1U);
            }
            auto value = groups::default_properties();
            value.transform = translation(static_cast<float>(index % 7U) * 5.0F, 50.0F);
            turn.add(id, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, value);
            turn.content(id, glyph_fragment((index % 2U) == 0U ? red : green, 1.0F,
                1U + static_cast<std::uint32_t>(index % 4U), (index % 3U) == 0U));
            const auto bytes = turn.build(scene, 21U + index);
            require(progpu_native_engine_submit_scene_stream(glyph_engine, &frame, bytes.data(), bytes.size(),
                        nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "a frame of replaced glyph groups did not render");
            if (index == 100U) {
                settled = snapshot();
            }
        }
        const auto last = snapshot();
        require(last.owned_buffer_count == settled.owned_buffer_count &&
                last.owned_buffer_bytes <= settled.owned_buffer_bytes + 64U * 1024U,
            "the memory of replaced glyph groups grew");

        // Draws batched across groups (#470): glyph groups in a grid that do not
        // overlap draw their backgrounds in one draw and their glyphs in another,
        // with the pixels of the flattened tree. Groups moved over others, glyph
        // runs that reach into the next group and groups without glyphs among them
        // keep drawing order where they overlap; the batches follow the moves.
        {
            constexpr std::uint64_t grid_scene = 0x947CU;
            progpu_native_engine* grid_flattened = create_engine(gpu);
            progpu_native_engine* grid_engine = create_engine(gpu);
            const auto grid_compare = [&](const std::vector<std::byte>& delta, const char* what) {
                auto captured = frame;
                captured.flags = PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES;
                require(progpu_native_engine_submit_scene_stream(grid_flattened, &captured, delta.data(),
                            delta.size(), nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                    "the flattened grid of glyph groups did not render");
                const auto expected = read_target(gpu, texture, extent);
                require(progpu_native_engine_submit_scene_stream(grid_engine, &frame, delta.data(), delta.size(),
                            &reused, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                    "the batched grid of glyph groups did not render");
                require(read_target(gpu, texture, extent) == expected, what);
            };
            const auto cell = [&](std::uint32_t index) {
                return translation(2.0F + static_cast<float>(index % 4U) * 16.0F,
                    2.0F + static_cast<float>(index / 4U) * 16.0F);
            };
            groups::delta_writer grid_build;
            for (std::uint32_t index = 0U; index < 16U; ++index) {
                auto value = groups::default_properties();
                value.transform = cell(index);
                grid_build.add(index + 1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, value);
                grid_build.content(index + 1U,
                    glyph_fragment((index % 2U) == 0U ? red : green, 1.0F, 1U, (index % 3U) == 0U));
            }
            std::uint64_t generation = 1U;
            grid_compare(grid_build.build(grid_scene, generation++),
                "glyph groups in a grid drew other pixels than the flattened tree");
            grid_compare(groups::delta_writer{}.build(grid_scene, generation++),
                "glyph groups in a grid with no delta drew other pixels");
            require(metrics.draw_call_count == 2U, "glyph groups that do not overlap were not drawn in two draws");

            auto moved_to = groups::default_properties();
            moved_to.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
            // A later group over an earlier one, then an earlier one over a later one.
            {
                groups::delta_writer over;
                moved_to.transform = translation(8.0F, 5.0F);
                over.properties(2U, moved_to);
                grid_compare(over.build(grid_scene, generation++),
                    "a glyph group moved over an earlier one drew other pixels");
                require(metrics.draw_call_count > 2U, "overlapping glyph groups were drawn out of order");
            }
            {
                groups::delta_writer over;
                moved_to.transform = translation(22.0F, 20.0F);
                over.properties(1U, moved_to);
                moved_to.transform = cell(1U);
                over.properties(2U, moved_to);
                grid_compare(over.build(grid_scene, generation++),
                    "a glyph group moved over a later one drew other pixels");
            }
            {
                groups::delta_writer back;
                moved_to.transform = cell(0U);
                back.properties(1U, moved_to);
                grid_compare(back.build(grid_scene, generation++),
                    "glyph groups moved back drew other pixels");
                grid_compare(groups::delta_writer{}.build(grid_scene, generation++),
                    "glyph groups moved back drew other pixels with no delta");
                require(metrics.draw_call_count == 2U, "glyph groups moved apart were not drawn in two draws");
            }
            // Runs that reach into the next group, a group without glyphs, a group
            // removed and a child added.
            {
                groups::delta_writer grid_change;
                grid_change.content(5U, glyph_fragment(blue, 1.0F, 3U, true));
                grid_change.content(10U, glyph_fragment(red, 1.0F, 2U, false));
                grid_change.content(7U, fragment(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, blue, 10.0F));
                grid_change.remove(3U);
                auto child = groups::default_properties();
                child.transform = translation(6.0F, 6.0F);
                grid_change.add(17U, 12U, PROGPU_NATIVE_GROUP_APPEND, child);
                grid_change.content(17U, glyph_fragment(green, 1.0F, 2U, true));
                grid_compare(grid_change.build(grid_scene, generation++),
                    "overlapping glyph runs and a group without glyphs drew other pixels");
            }
            // Many frames of moves and changes over each other: the pixels stay those
            // of the flattened tree and the memory stays flat.
            const auto grid_snapshot = [&]() {
                progpu_native_gpu_memory_snapshot value{};
                value.struct_size = sizeof(value);
                require(progpu_native_engine_get_gpu_memory_snapshot(grid_engine, &value) ==
                        PROGPU_NATIVE_STATUS_SUCCESS,
                    "the memory of the batched grid could not be read");
                return value;
            };
            progpu_native_gpu_memory_snapshot grid_settled{};
            for (std::uint32_t turn = 0U; turn < 600U; ++turn) {
                groups::delta_writer next;
                const std::uint32_t id = 1U + (turn * 7U) % 16U;
                if (id != 3U) {
                    moved_to.transform = (turn % 3U) == 0U ? cell(id - 1U)
                                                           : translation(static_cast<float>((turn * 5U) % 48U),
                                                                 static_cast<float>((turn * 11U) % 48U));
                    next.properties(id, moved_to);
                }
                if ((turn % 4U) == 1U) {
                    next.content(1U + (turn * 3U) % 16U == 3U ? 4U : 1U + (turn * 3U) % 16U,
                        glyph_fragment((turn % 2U) == 0U ? red : blue, 1.0F, 1U + turn % 3U, (turn % 5U) == 0U));
                }
                const auto bytes = next.build(grid_scene, generation++);
                if ((turn % 50U) == 0U || turn + 1U == 600U) {
                    grid_compare(bytes, "glyph groups moved and changed over each other drew other pixels");
                } else {
                    require(progpu_native_engine_submit_scene_stream(grid_engine, &frame, bytes.data(), bytes.size(),
                                nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
                            progpu_native_engine_submit_scene_stream(grid_flattened, &frame, bytes.data(),
                                bytes.size(), nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                        "a frame of glyph groups moved over each other did not render");
                }
                if (turn == 100U) {
                    grid_settled = grid_snapshot();
                }
            }
            const auto grid_last = grid_snapshot();
            require(grid_last.owned_buffer_count == grid_settled.owned_buffer_count &&
                    grid_last.owned_buffer_bytes == grid_settled.owned_buffer_bytes,
                "the memory of batched glyph groups grew");
            progpu_native_engine_destroy(grid_engine);
            progpu_native_engine_destroy(grid_flattened);
        }
        progpu_native_engine_destroy(glyph_engine);
        progpu_native_engine_destroy(flattened);
    }

    // Groups that draw paths (#470): compiled on their own, with their tiles kept
    // in the path atlas across compiles, with the pixels of the same tree on the
    // flattened path through a move by whole pixels (which compiles the group and
    // rasterizes nothing), a changed path and a frame with no delta. Then paths
    // large enough that a few fill the atlas: it grows while the raster work of
    // the groups compiled before in the frame is not submitted, and later starts
    // new epochs, after which the groups compiled before are compiled again with
    // their paths placed anew. Then a path group replaced for 2,000 frames by
    // paths never drawn before: the atlas keeps its size and the memory is flat.
    {
        constexpr std::uint64_t scene = 0x947DU;
        // `count` stars of `points` points and radius `radius` side by side, after a
        // background rectangle; a difference of two triangles when `boolean`.
        const auto path_fragment = [&](progpu_native_color color, float radius, std::uint32_t points,
                                       std::uint32_t count, bool boolean) {
            semantic_scene_builder builder(0x947EU, 1U);
            std::uint32_t back_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
            std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
            require(builder.add_solid_brush({0.3F, 0.3F, 0.3F, 1.0F}, 1.0F, back_brush) &&
                        builder.add_solid_brush(color, 1.0F, brush),
                "path group brushes");
            const auto back = shape(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 0.0F, 0.0F, 10.0F);
            require(builder.draw_analytic({&back, 1U}, {&back_brush, 1U}, {0.0F, 0.0F, 10.0F, 10.0F}),
                "path group background");
            std::vector<progpu_native_path_segment> segments;
            std::vector<progpu_native_scene_path_fill> paths;
            std::vector<std::uint32_t> brushes;
            const auto identity = semantic_scene_builder::identity_transform();
            for (std::uint32_t index = 0U; index < count; ++index) {
                const float cx = radius + 1.0F + static_cast<float>(index) * (2.0F * radius + 2.0F);
                const float cy = radius + 1.0F;
                const auto first = static_cast<std::uint64_t>(segments.size());
                std::vector<progpu_native_point> corners;
                for (std::uint32_t corner = 0U; corner < points * 2U; ++corner) {
                    const float angle = 3.14159265F * static_cast<float>(corner) / static_cast<float>(points);
                    const float r = (corner % 2U) == 0U ? radius : radius * 0.45F;
                    corners.push_back({cx + r * std::sin(angle), cy - r * std::cos(angle)});
                }
                for (std::size_t corner = 0U; corner < corners.size(); ++corner) {
                    segments.push_back({corners[corner], corners[(corner + 1U) % corners.size()], {}, {},
                        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
                }
                paths.push_back({first, segments.size() - first, 0U, 0U, cx - radius, cy - radius, cx + radius,
                    cy + radius, color, identity, PROGPU_NATIVE_FILL_RULE_NON_ZERO, 4U});
                brushes.push_back(brush);
            }
            std::vector<progpu_native_scene_path_boolean_node> nodes;
            if (boolean) {
                const auto first = static_cast<std::uint64_t>(segments.size());
                const std::array<progpu_native_point, 6U> triangles{{{0.0F, 0.0F}, {9.0F, 0.0F}, {0.0F, 9.0F},
                    {2.0F, 2.0F}, {6.0F, 2.0F}, {2.0F, 6.0F}}};
                for (std::size_t corner = 0U; corner < triangles.size(); ++corner) {
                    const std::size_t base = (corner / 3U) * 3U;
                    segments.push_back({triangles[corner], triangles[base + (corner + 1U) % 3U], {}, {},
                        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
                }
                nodes = {{0U, 3U, 0.0F, 0.0F, 9.0F, 9.0F, PROGPU_NATIVE_FILL_RULE_NON_ZERO,
                             PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
                    {3U, 3U, 2.0F, 2.0F, 6.0F, 6.0F, PROGPU_NATIVE_FILL_RULE_NON_ZERO,
                        PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
                    {0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, PROGPU_NATIVE_FILL_RULE_NON_ZERO,
                        PROGPU_NATIVE_PATH_BOOLEAN_DIFFERENCE, 0U, 0U}};
                // The boolean program reads its own segments: they come first.
                std::vector<progpu_native_path_segment> ordered(segments.begin() + static_cast<std::ptrdiff_t>(first),
                    segments.end());
                ordered.insert(ordered.end(), segments.begin(), segments.begin() + static_cast<std::ptrdiff_t>(first));
                segments = std::move(ordered);
                for (auto& path : paths) {
                    path.segment_offset += 6U;
                }
                paths.insert(paths.begin(), {0U, 6U, 0U, nodes.size(), 0.0F, 0.0F, 9.0F, 9.0F, color, identity,
                    PROGPU_NATIVE_FILL_RULE_NON_ZERO, 4U});
                brushes.push_back(brush);
            }
            require(builder.draw_paths(paths, segments, brushes,
                        {0.0F, 0.0F, static_cast<float>(count) * (2.0F * radius + 2.0F) + 10.0F, 2.0F * radius + 10.0F},
                        PROGPU_NATIVE_SCENE_NO_INDEX, nodes),
                "path group paths");
            std::vector<std::byte> bytes;
            require(builder.build(bytes), "path group fragment");
            return bytes;
        };
        progpu_native_engine* flattened = create_engine(gpu);
        progpu_native_engine* path_engine = create_engine(gpu);
        progpu_native_scene_metrics reused{};
        reused.struct_size = sizeof(reused);
        const auto compare = [&](const std::vector<std::byte>& delta, const char* what) {
            auto captured = frame;
            captured.flags = PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES;
            require(progpu_native_engine_submit_scene_stream(flattened, &captured, delta.data(), delta.size(),
                        nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "the flattened path tree did not render");
            const auto expected = read_target(gpu, texture, extent);
            require(progpu_native_engine_submit_scene_stream(path_engine, &frame, delta.data(), delta.size(),
                        &reused, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "the compiled path groups did not render");
            require(read_target(gpu, texture, extent) == expected, what);
        };
        const auto snapshot = [&]() {
            progpu_native_gpu_memory_snapshot value{};
            value.struct_size = sizeof(value);
            require(progpu_native_engine_get_gpu_memory_snapshot(path_engine, &value) ==
                    PROGPU_NATIVE_STATUS_SUCCESS,
                "the memory of the path engine could not be read");
            return value;
        };
        auto plain = groups::default_properties();
        groups::delta_writer build;
        plain.transform = translation(2.0F, 3.0F);
        build.add(1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(5.0F, 22.0F);
        build.add(2U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(3.0F, 14.0F);
        build.add(3U, 2U, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(30.5F, 44.0F);
        build.add(4U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        build.content(1U, path_fragment(red, 4.0F, 5U, 3U, false));
        build.content(2U, path_fragment(green, 3.0F, 4U, 2U, true));
        build.content(3U, fragment(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, blue, 10.0F));
        build.content(4U, path_fragment(blue, 5.5F, 6U, 1U, false));
        compare(build.build(scene, 1U), "compiled path groups drew other pixels than the flattened tree");
        compare(groups::delta_writer{}.build(scene, 2U), "compiled path groups with no delta drew other pixels");
        require(metrics.command_count == 0U && metrics.draw_call_count != 0U &&
                (reused.flags & PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED) != 0U,
            "a frame of path groups with no delta compiled them again");
        // The path vertices are in the shared page: all three path draws batch into
        // one draw, and the backgrounds split only by analytic family (opaque vs
        // solid-box) and overlap with group 2's path quad (4 draws instead of 7).
        require(metrics.draw_call_count <= 4U, "the path draws of the groups were not batched");
        // A move by whole pixels compiles the group, and its paths keep their tiles.
        groups::delta_writer move;
        auto moved = groups::default_properties();
        moved.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
        moved.transform = translation(7.0F, 25.0F);
        move.properties(2U, moved);
        compare(move.build(scene, 3U), "a moved path group drew other pixels than the flattened tree");
        require(metrics.command_count != 0U && metrics.coverage_staging_bytes == 0U,
            "a path group moved by whole pixels rasterized its paths again");
        // A changed group rasterizes only its new path.
        groups::delta_writer change;
        change.content(1U, path_fragment(green, 4.0F, 5U, 4U, false));
        compare(change.build(scene, 4U), "a changed path group drew other pixels than the flattened tree");
        // A move by a fraction of a pixel takes other subpixel phases.
        groups::delta_writer fraction;
        moved.transform = translation(7.25F, 24.5F);
        fraction.properties(2U, moved);
        compare(fraction.build(scene, 5U), "a path group moved by a fraction drew other pixels");

        // Large paths: tiles of about 1,300 to 1,800 texels, a few fill the atlas
        // at its largest size (8,192 texels).
        const auto texture_bytes_before = snapshot().owned_texture_bytes;
        groups::delta_writer large;
        large.content(1U, path_fragment(red, 900.0F, 5U, 1U, false));
        large.content(4U, path_fragment(blue, 850.0F, 7U, 1U, true));
        compare(large.build(scene, 6U), "large path groups drew other pixels than the flattened tree");
        require(snapshot().owned_texture_bytes > texture_bytes_before, "the path atlas did not grow");
        for (std::uint32_t turn = 0U; turn < 24U; ++turn) {
            groups::delta_writer next;
            next.content(4U, path_fragment(blue, 800.0F - static_cast<float>(turn) * 7.0F, 5U + turn % 3U, 1U,
                (turn % 2U) == 0U));
            if ((turn % 4U) == 0U) {
                next.content(1U, path_fragment(red, 700.0F + static_cast<float>(turn) * 3.0F, 6U, 1U, false));
            }
            if ((turn % 3U) == 0U) {
                auto placed = moved;
                placed.transform = (turn % 2U) == 0U ? translation(5.0F, 22.0F) : translation(7.0F, 25.0F);
                next.properties(2U, placed);
            }
            compare(next.build(scene, 7U + turn),
                "path groups drew other pixels than the flattened tree after the atlas filled");
        }
        compare(groups::delta_writer{}.build(scene, 40U),
            "path groups with no delta drew other pixels after the atlas filled");
        require(metrics.command_count == 0U && (reused.flags & PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED) != 0U,
            "path groups were compiled again on a frame with no delta");

        // A path group replaced for 2,000 frames by paths never drawn before, on new
        // engines whose atlas has its first size: the tiles no group uses go with a
        // new epoch, so the atlas keeps its size, and the buffers of the groups and
        // their page stay flat.
        progpu_native_engine_destroy(path_engine);
        progpu_native_engine_destroy(flattened);
        flattened = create_engine(gpu);
        path_engine = create_engine(gpu);
        groups::delta_writer small_writer;
        plain.transform = translation(2.0F, 3.0F);
        small_writer.add(1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        plain.transform = translation(30.5F, 44.0F);
        small_writer.add(4U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, plain);
        small_writer.content(1U, path_fragment(red, 4.0F, 5U, 2U, false));
        small_writer.content(4U, path_fragment(blue, 3.0F, 5U, 1U, false));
        compare(small_writer.build(scene + 1U, 1U), "small path groups drew other pixels than the flattened tree");
        progpu_native_gpu_memory_snapshot settled{};
        for (std::uint64_t index = 0U; index < 2000U; ++index) {
            groups::delta_writer turn;
            const std::uint64_t id = 100U + index;
            if (index != 0U) {
                turn.remove(id - 1U);
            }
            auto value = groups::default_properties();
            value.transform = translation(static_cast<float>(index % 7U) * 5.0F, 50.0F);
            turn.add(id, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, value);
            turn.content(id, path_fragment((index % 2U) == 0U ? red : green,
                6.0F + static_cast<float>(index % 400U) * 0.0625F, 5U + static_cast<std::uint32_t>(index / 400U), 2U,
                (index % 5U) == 0U));
            const auto bytes = turn.build(scene + 1U, 2U + index);
            if ((index % 250U) == 0U || index + 1U == 2000U) {
                compare(bytes, "replaced path groups drew other pixels than the flattened tree");
            } else {
                require(progpu_native_engine_submit_scene_stream(path_engine, &frame, bytes.data(), bytes.size(),
                            nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
                        progpu_native_engine_submit_scene_stream(flattened, &frame, bytes.data(), bytes.size(),
                            nullptr, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                    "a frame of replaced path groups did not render");
            }
            if (index == 100U) {
                settled = snapshot();
            }
        }
        const auto last = snapshot();
        // The staging buffers of a raster live in raster_staging_pool (capped at
        // free_capacity = 32) until quiet_submissions have passed without reuse:
        // when faster CPU submission overlaps more frames on WARP, the pool can
        // hold up to free_capacity buffers by frame 2,000 while still bounded.
        // A group's own buffers are sized to its content, which grows here by a
        // few vertices (step 20): the bytes may differ by what the pool and one
        // group hold.
        std::fprintf(stderr, "Replaced path groups: buffers %llu / %llu, bytes %llu / %llu (settled / last)\n",
            static_cast<unsigned long long>(settled.owned_buffer_count),
            static_cast<unsigned long long>(last.owned_buffer_count),
            static_cast<unsigned long long>(settled.owned_buffer_bytes),
            static_cast<unsigned long long>(last.owned_buffer_bytes));
        require(last.owned_buffer_count <= settled.owned_buffer_count + 32U &&
                last.owned_buffer_bytes <= settled.owned_buffer_bytes + 512U * 1024U &&
                last.owned_texture_count == settled.owned_texture_count &&
                last.owned_texture_bytes == settled.owned_texture_bytes,
            "the memory of replaced path groups grew");
        progpu_native_engine_destroy(path_engine);
        progpu_native_engine_destroy(flattened);
    }

    // Groups added and removed for 10,000 frames (#471): the shared page is laid
    // out again every frame, and its memory, with that of the groups compiled on
    // their own, stays flat.
    {
        constexpr std::uint64_t scene = 0x9479U;
        constexpr std::uint64_t live = 16U;
        constexpr std::uint64_t frames = 10000U;
        const auto place = [&](std::uint64_t id) {
            auto value = groups::default_properties();
            value.transform = translation(static_cast<float>(id % 8U) * 8.0F, static_cast<float>(id % 5U) * 9.0F);
            return value;
        };
        const auto content_of = [&](std::uint64_t id) {
            return fragment((id % 2U) == 0U ? PROGPU_NATIVE_PRIMITIVE_RECTANGLE
                                            : PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE,
                (id % 3U) == 0U ? red : blue, 4.0F + static_cast<float>(id % 3U));
        };
        groups::delta_writer first;
        for (std::uint64_t id = 1U; id <= live; ++id) {
            first.add(id, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, place(id));
            first.content(id, content_of(id));
        }
        const auto submit_delta = [&](const std::vector<std::byte>& delta) {
            require(progpu_native_engine_submit_scene_stream(engine, &frame, delta.data(), delta.size(), nullptr,
                        &metrics) == PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 1U,
                "a frame of added and removed groups did not draw from the shared page");
        };
        submit_delta(first.build(scene, 1U));
        const auto snapshot = [&]() {
            progpu_native_gpu_memory_snapshot value{};
            value.struct_size = sizeof(value);
            require(progpu_native_engine_get_gpu_memory_snapshot(engine, &value) == PROGPU_NATIVE_STATUS_SUCCESS,
                "the memory of the engine could not be read");
            return value;
        };
        progpu_native_gpu_memory_snapshot settled{};
        for (std::uint64_t index = 1U; index <= frames; ++index) {
            groups::delta_writer turn;
            turn.remove(index);
            turn.add(index + live, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, place(index + live));
            turn.content(index + live, content_of(index + live));
            submit_delta(turn.build(scene, index + 1U));
            if (index == 100U) {
                settled = snapshot();
            }
        }
        const auto last = snapshot();
        // As above: a group's own buffers are sized to its content (step 20).
        require(last.owned_buffer_count == settled.owned_buffer_count &&
                last.owned_buffer_bytes <= settled.owned_buffer_bytes + 64U * 1024U,
            "the memory of added and removed groups grew");
    }
    wgpuTextureViewRelease(view);
    wgpuTextureDestroy(texture);
    wgpuTextureRelease(texture);
    progpu_native_engine_destroy(engine);
}

// The streams of a frame's changed groups and the checks of a delta's fragments
// are made on worker threads when there are enough of them (step 18 of stage 2
// in docs/native/retained-groups.md). An engine with one thread and one with four
// draw the same deltas: their pixels and what they report must be the same.
void verify_group_compile_threads(const gpu_context& gpu)
{
    using progpu::native::semantic_scene_builder;
    namespace groups = progpu::native::groups;
    constexpr std::uint32_t extent = 160U;
    constexpr std::uint32_t count = 192U;
    const auto identity = semantic_scene_builder::identity_transform();
    // Analytic shapes, a glyph run of carried outlines and path fills: the families
    // a group compiled on its own draws.
    const auto analytic = [&](float tint) {
        semantic_scene_builder builder(0x9481U, 1U);
        std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_solid_brush({tint, 0.4F, 0.7F, 1.0F}, 1.0F, brush), "thread test brush");
        for (std::uint32_t index = 0U; index < 6U; ++index) {
            progpu_native_analytic_primitive shape{};
            shape.kind = (index % 2U) == 0U ? PROGPU_NATIVE_PRIMITIVE_RECTANGLE
                                            : PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE;
            shape.x = static_cast<float>(index) * 1.5F;
            shape.width = shape.height = 2.5F + tint;
            shape.corner_radius = 1.0F;
            shape.color = {1.0F, 1.0F, 1.0F, 1.0F};
            shape.transform = identity;
            require(builder.draw_analytic({&shape, 1U}, {&brush, 1U}, {shape.x, 0.0F, shape.width, shape.height}),
                "thread test shape");
        }
        std::vector<std::byte> bytes;
        require(builder.build(bytes), "thread test analytic fragment");
        return bytes;
    };
    const auto glyphs = [&](float tint) {
        semantic_scene_builder builder(0x9482U, 1U);
        std::vector<progpu_native_path_segment> segments;
        std::vector<progpu_native_scene_glyph_outline> outlines;
        for (std::uint32_t outline = 0U; outline < 3U; ++outline) {
            const float notch = 1.0F + static_cast<float>(outline) + tint;
            const std::array<progpu_native_point, 5U> points{
                {{0.0F, 0.0F}, {6.0F, 0.0F}, {6.0F, 6.0F}, {notch, 3.0F}, {0.0F, 6.0F}}};
            outlines.push_back({static_cast<std::uint32_t>(segments.size()), 5U, 0.0F, 0.0F, 6.0F, 6.0F, 0.25F, 0.0F});
            for (std::size_t point = 0U; point < points.size(); ++point) {
                segments.push_back({points[point], points[(point + 1U) % points.size()], {}, {},
                    PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
            }
        }
        std::uint32_t outline_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_glyph_outlines(outlines, segments, outline_resource), "thread test outlines");
        progpu_native_scene_text_style style{};
        style.color = {tint, 0.9F, 0.9F, 1.0F};
        std::uint32_t style_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_text_style(style, style_index), "thread test style");
        std::vector<progpu_native_positioned_glyph> run;
        for (std::uint32_t glyph = 0U; glyph < 3U; ++glyph) {
            run.push_back({glyph, 0U, {static_cast<float>(glyph) * 3.0F, 6.0F}, {1.0F, 0.0F}, {0.0F, 1.0F},
                {1.0F, 1.0F, 1.0F, 1.0F}, 1.0F, 0.0F, 0.0F, 0.0F});
        }
        require(builder.draw_glyph_run(outline_resource, run, {0.0F, 0.0F, 10.0F, 6.0F}, PROGPU_NATIVE_SCENE_NO_INDEX,
                    style_index),
            "thread test glyph run");
        std::vector<std::byte> bytes;
        require(builder.build(bytes), "thread test glyph fragment");
        return bytes;
    };
    const auto paths = [&](float tint) {
        semantic_scene_builder builder(0x9483U, 1U);
        std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_solid_brush({tint, 0.8F, 0.4F, 1.0F}, 1.0F, brush), "thread test path brush");
        std::vector<progpu_native_path_segment> segments;
        std::vector<progpu_native_scene_path_fill> fills;
        for (std::uint32_t star = 0U; star < 2U; ++star) {
            const float cx = 2.5F + static_cast<float>(star) * 4.5F;
            const auto first = static_cast<std::uint64_t>(segments.size());
            std::array<progpu_native_point, 10U> corners{};
            for (std::uint32_t corner = 0U; corner < corners.size(); ++corner) {
                const float angle = 3.14159265F * static_cast<float>(corner) / 5.0F;
                const float radius = (corner % 2U) == 0U ? 2.2F + tint * 0.3F : 1.0F;
                corners[corner] = {cx + radius * std::sin(angle), 3.0F - radius * std::cos(angle)};
            }
            for (std::size_t corner = 0U; corner < corners.size(); ++corner) {
                segments.push_back({corners[corner], corners[(corner + 1U) % corners.size()], {}, {},
                    PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
            }
            fills.push_back({first, segments.size() - first, 0U, 0U, cx - 2.5F, 0.5F, cx + 2.5F, 5.5F,
                {1.0F, 1.0F, 1.0F, 1.0F}, identity, PROGPU_NATIVE_FILL_RULE_NON_ZERO, 4U});
        }
        const std::array<std::uint32_t, 2U> brushes{brush, brush};
        require(builder.draw_paths(fills, segments, brushes, {0.0F, 0.0F, 10.0F, 6.0F}), "thread test paths");
        std::vector<std::byte> bytes;
        require(builder.build(bytes), "thread test path fragment");
        return bytes;
    };
    const std::array<std::array<std::vector<std::byte>, 2U>, 3U> contents{{
        {analytic(0.3F), analytic(0.8F)},
        {glyphs(0.3F), glyphs(0.8F)},
        {paths(0.3F), paths(0.8F)},
    }};
    const auto place = [](std::uint64_t id, float shift) {
        auto properties = groups::default_properties();
        properties.transform = {1.0F, 0.0F, 0.0F, 1.0F, static_cast<float>(((id - 1U) % 16U) * 10U) + shift,
            static_cast<float>(((id - 1U) / 16U) * 13U)};
        return properties;
    };
    // Without glyph runs (the root pass from the groups' own buffers below: a tree
    // whose glyph runs take a late translation is otherwise flattened), the glyph
    // groups draw analytic contents.
    bool with_glyphs = true;
    const auto family = [&](std::uint64_t id) {
        const auto value = static_cast<std::size_t>(id % 3U);
        return value == 1U && !with_glyphs ? std::size_t{0U} : value;
    };
    // The deltas: the tree; half and then all of the contents replaced; every group
    // moved by a fraction of a pixel (the path groups are compiled again); groups
    // removed and added with contents replaced (a change of the structure); a frame
    // with no delta; and a delta refused for a fragment in its middle.
    constexpr std::uint64_t scene = 0x9484U;
    std::size_t refused_index = 0U;
    const auto build_deltas = [&]() {
        std::vector<std::vector<std::byte>> deltas;
        {
            groups::delta_writer delta;
            for (std::uint64_t id = 1U; id <= count; ++id) {
                delta.add(id, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, place(id, 0.0F));
                delta.content(id, contents[family(id)][0]);
            }
            deltas.push_back(delta.build(scene, 1U));
        }
        for (std::uint64_t stride = 2U; stride >= 1U; --stride) {
            groups::delta_writer delta;
            for (std::uint64_t id = 1U; id <= count; id += stride) {
                delta.content(id, contents[family(id)][stride == 2U ? 1U : (id % 2U)]);
            }
            deltas.push_back(delta.build(scene, deltas.size() + 1U));
        }
        {
            groups::delta_writer delta;
            for (std::uint64_t id = 1U; id <= count; ++id) {
                auto moved = place(id, 0.375F);
                moved.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
                delta.properties(id, moved);
            }
            deltas.push_back(delta.build(scene, deltas.size() + 1U));
        }
        {
            groups::delta_writer delta;
            for (std::uint64_t id = 1U; id <= 8U; ++id) {
                delta.remove(id);
            }
            for (std::uint64_t id = count + 1U; id <= count + 8U; ++id) {
                delta.add(id, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, place(id - count, 0.0F));
                delta.content(id, contents[family(id)][1]);
            }
            for (std::uint64_t id = 9U; id <= count; ++id) {
                delta.content(id, contents[family(id)][(id + 1U) % 2U]);
            }
            deltas.push_back(delta.build(scene, deltas.size() + 1U));
        }
        deltas.push_back(groups::delta_writer{}.build(scene, deltas.size()));
        refused_index = deltas.size();
        {
            groups::delta_writer delta;
            auto broken = contents[0][0];
            broken[8] = std::byte{0xFFU};
            for (std::uint64_t id = 9U; id <= count; ++id) {
                delta.content(id, id == count / 2U || id == count - 3U ? broken : contents[family(id)][id % 2U]);
            }
            deltas.push_back(delta.build(scene, deltas.size() + 1U));
        }
        return deltas;
    };
    const auto deltas = build_deltas();

    WGPUTextureDescriptor descriptor{};
    descriptor.label = "ProGPU group thread target";
    descriptor.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
    descriptor.dimension = WGPUTextureDimension_2D;
    descriptor.size = {extent, extent, 1U};
    descriptor.format = WGPUTextureFormat_RGBA8Unorm;
    descriptor.mipLevelCount = 1U;
    descriptor.sampleCount = 1U;
    WGPUTexture texture = wgpuDeviceCreateTexture(gpu.device, &descriptor);
    WGPUTextureView view = wgpuTextureCreateView(texture, nullptr);
    require(texture != nullptr && view != nullptr, "group thread target");
    progpu_native_scene_frame frame{};
    frame.struct_size = sizeof(frame);
    frame.width = frame.height = extent;
    frame.dpi_scale = 1.0F;
    frame.target_view = reinterpret_cast<std::uintptr_t>(view);
    frame.clear_color = {0.0F, 0.0F, 0.0F, 1.0F};
    // The engine reads its number of threads when it is made.
    // With `page` false the trees are drawn from the groups' own buffers, which
    // their compiles leave to that root pass to write (step 20).
    const auto engine_with_threads = [&](const char* threads, bool page) {
#if defined(_WIN32)
        _putenv_s("PROGPU_NATIVE_GROUP_COMPILE_THREADS", threads);
        _putenv_s("PROGPU_NATIVE_GROUP_SHARED_PAGE", page ? "" : "0");
#else
        setenv("PROGPU_NATIVE_GROUP_COMPILE_THREADS", threads, 1);
        if (!page) setenv("PROGPU_NATIVE_GROUP_SHARED_PAGE", "0", 1);
#endif
        progpu_native_engine* value = create_engine(gpu);
#if defined(_WIN32)
        _putenv_s("PROGPU_NATIVE_GROUP_COMPILE_THREADS", "");
        _putenv_s("PROGPU_NATIVE_GROUP_SHARED_PAGE", "");
#else
        unsetenv("PROGPU_NATIVE_GROUP_COMPILE_THREADS");
        unsetenv("PROGPU_NATIVE_GROUP_SHARED_PAGE");
#endif
        return value;
    };
    struct frame_result final {
        progpu_native_status status = PROGPU_NATIVE_STATUS_SUCCESS;
        std::vector<std::uint8_t> pixels;
        progpu_native_scene_frame_metrics metrics{};
        progpu_native_group_delta_metrics delta{};
    };
    const auto draw_all = [&](const char* threads, bool page, const std::vector<std::vector<std::byte>>& frames) {
        progpu_native_engine* engine = engine_with_threads(threads, page);
        std::vector<frame_result> results;
        for (std::size_t index = 0U; index < frames.size(); ++index) {
            frame_result result{};
            result.metrics.struct_size = sizeof(result.metrics);
            result.status = progpu_native_engine_submit_scene_stream(engine, &frame, frames[index].data(),
                frames[index].size(), nullptr, &result.metrics);
            if (index == refused_index) {
                // The same delta, applied alone, names the record it refused.
                result.delta.struct_size = sizeof(result.delta);
                (void)progpu_native_engine_apply_group_delta(engine, frames[index].data(), frames[index].size(),
                    &result.delta);
            } else {
                result.pixels = read_target(gpu, texture, extent);
            }
            results.push_back(std::move(result));
        }
        // The memory census names every resource the snapshot counts, each once,
        // and finds the tree, its shared pages (when drawn from them) and the
        // glyph tiles (when it draws glyph runs).
        progpu_native_memory_census census{};
        census.struct_size = sizeof(census);
        progpu_native_gpu_memory_snapshot snapshot{};
        snapshot.struct_size = sizeof(snapshot);
        require(progpu_native_engine_get_memory_census(engine, &census) == PROGPU_NATIVE_STATUS_SUCCESS &&
                progpu_native_engine_get_gpu_memory_snapshot(engine, &snapshot) == PROGPU_NATIVE_STATUS_SUCCESS,
            "group thread memory census");
        std::uint64_t gpu_objects = 0U;
        for (std::uint32_t owner = 0U; owner <= PROGPU_NATIVE_MEMORY_GPU_OTHER; ++owner) {
            gpu_objects += census.objects[owner];
        }
        require(census.owner_count == PROGPU_NATIVE_MEMORY_OWNER_COUNT &&
                gpu_objects == snapshot.owned_buffer_count + snapshot.owned_texture_count &&
                (census.bytes[PROGPU_NATIVE_MEMORY_GPU_GROUP_PAGES] != 0U) == page &&
                census.objects[PROGPU_NATIVE_MEMORY_CPU_GROUP_TREES] == count &&
                (census.glyph_atlas_tiles != 0U && census.glyph_atlas_tile_texels != 0U) == with_glyphs,
            "group thread memory census owners");
        progpu_native_engine_destroy(engine);
        return results;
    };
    const auto one = draw_all("1", true, deltas);
    const auto four = draw_all("4", true, deltas);
    with_glyphs = false;
    const auto plain = build_deltas();
    const auto plain_page = draw_all("4", true, plain);
    const auto own = draw_all("4", false, plain);
    for (std::size_t index = 0U; index < deltas.size(); ++index) {
        const bool refused = index == refused_index;
        require(one[index].status == (refused ? PROGPU_NATIVE_STATUS_INVALID_ARGUMENT : PROGPU_NATIVE_STATUS_SUCCESS) &&
                four[index].status == one[index].status,
            "a delta drawn with one and with four threads did not succeed or fail alike");
        require(one[index].pixels == four[index].pixels,
            "the groups drawn with four threads drew other pixels than with one");
        require(own[index].status == plain_page[index].status && own[index].pixels == plain_page[index].pixels,
            "the groups drawn from their own buffers drew other pixels than from the shared page");
        require(one[index].metrics.draw_call_count == four[index].metrics.draw_call_count &&
                one[index].metrics.command_count == four[index].metrics.command_count &&
                one[index].metrics.vertex_upload_bytes == four[index].metrics.vertex_upload_bytes &&
                one[index].metrics.index_upload_bytes == four[index].metrics.index_upload_bytes,
            "the groups drawn with four threads drew or wrote otherwise than with one");
    }
    // The first fragment refused in the delta's order: the record of group
    // `count / 2`, the 88th of the records (groups 9 on).
    require(one[refused_index].delta.error_record == count / 2U - 9U &&
            one[refused_index].delta.validation_error == PROGPU_NATIVE_SCENE_VALIDATION_RANGE &&
            four[refused_index].delta.error_record == one[refused_index].delta.error_record &&
            four[refused_index].delta.validation_error == one[refused_index].delta.validation_error,
        "a delta with refused fragments did not name its first refused record with four threads");
    wgpuTextureViewRelease(view);
    wgpuTextureDestroy(texture);
    wgpuTextureRelease(texture);
}

void verify_incremental_picture_backing(const gpu_context& gpu, progpu_native_engine* engine)
{
    using progpu::native::semantic_scene_builder;
    semantic_scene_builder history(0x91F0U, 1U);
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_analytic_primitive rectangle{};
    rectangle.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
    rectangle.width = rectangle.height = 8.0F;
    rectangle.color = {1.0F, 1.0F, 1.0F, 1.0F};
    rectangle.transform = semantic_scene_builder::identity_transform();
    require(history.add_solid_brush({1.0F, 0.0F, 0.0F, 0.5F}, 1.0F, brush) &&
        history.draw_analytic({&rectangle, 1U}, {&brush, 1U}, {0.0F, 0.0F, 8.0F, 8.0F}), "picture history first draw");
    std::vector<std::byte> first, first_generation_two, appended;
    require(history.build(first), "picture first capture");
    semantic_scene_builder equivalent_history(0x91F0U, 2U);
    std::uint32_t equivalent_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    require(equivalent_history.add_solid_brush(
                {1.0F, 0.0F, 0.0F, 0.5F}, 1.0F, equivalent_brush) &&
            equivalent_history.draw_analytic(
                {&rectangle, 1U}, {&equivalent_brush, 1U},
                {0.0F, 0.0F, 8.0F, 8.0F}) &&
            equivalent_history.build(first_generation_two) &&
            history.advance_generation(2U),
        "picture generation-only capture");
    rectangle.x = rectangle.width = 4.0F;
    require(history.add_solid_brush({0.0F, 1.0F, 0.0F, 0.5F}, 1.0F, brush) &&
        history.draw_analytic({&rectangle, 1U}, {&brush, 1U}, {4.0F, 0.0F, 4.0F, 8.0F}) &&
        history.build(appended), "picture history append");
    semantic_scene_builder alternate_history(0x91F0U, 1U);
    auto alternate_rectangle = rectangle;
    alternate_rectangle.x = 0.0F;
    alternate_rectangle.width = 8.0F;
    std::uint32_t alternate_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::vector<std::byte> alternate;
    require(alternate_history.add_solid_brush(
                {0.0F, 0.0F, 1.0F, 0.5F}, 1.0F, alternate_brush) &&
            alternate_history.draw_analytic(
                {&alternate_rectangle, 1U}, {&alternate_brush, 1U},
                {0.0F, 0.0F, 8.0F, 8.0F}) &&
            alternate_history.build(alternate),
        "picture alternate capture");
    const auto make_parent = [&](std::uint64_t generation, std::span<const std::byte> nested,
                                 bool include_old = false) {
        semantic_scene_builder parent(0x91F1U, generation);
        progpu_native_scene_picture_image descriptor{};
        descriptor.struct_size = sizeof(descriptor);
        descriptor.width = descriptor.height = 8U;
        descriptor.dpi_scale = 1.0F;
        progpu_native_scene_image_draw image{};
        image.image_width = image.image_height = 8U;
        image.row_bytes = 32U;
        image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
        image.flags = PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED;
        image.source_rect = {0.0F, 0.0F, 8.0F, 8.0F};
        image.destination_rect = {0.0F, 0.0F, 16.0F, 16.0F};
        image.transform = semantic_scene_builder::identity_transform();
        image.opacity = 1.0F;
        const auto append_image = [&](std::span<const std::byte> bytes) {
            std::uint32_t resource = PROGPU_NATIVE_SCENE_NO_INDEX;
            require(parent.add_picture_image(descriptor, bytes, resource) &&
                parent.draw_image(resource, image, image.destination_rect), "picture parent image");
        };
        if (include_old) { append_image(first); image.destination_rect.x = 32.0F; }
        append_image(nested);
        std::vector<std::byte> result;
        require(parent.build(result), "picture parent capture");
        return result;
    };
    const auto make_mask_parent = [&](std::uint64_t scene_id,
                                      std::uint64_t generation,
                                      float extent,
                                      std::span<const std::byte> nested) {
        semantic_scene_builder parent(scene_id, generation);
        progpu_native_scene_layer_picture_mask picture_mask{};
        picture_mask.struct_size = sizeof(picture_mask);
        picture_mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE;
        picture_mask.flags = PROGPU_NATIVE_SCENE_PICTURE_MASK_SOURCE_EXTENT;
        picture_mask.stream_size = static_cast<std::uint32_t>(nested.size());
        picture_mask.bounds = {0.0F, 0.0F, extent, extent};
        picture_mask.transform = semantic_scene_builder::identity_transform();
        picture_mask.opacity = 1.0F;
        picture_mask.reserved0 = static_cast<std::uint32_t>(extent);
        picture_mask.reserved1 = static_cast<std::uint32_t>(extent);
        std::uint32_t mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        auto content = rectangle;
        content.color = {0.0F, 0.0F, 1.0F, 1.0F};
        progpu_native_scene_layer picture_layer{};
        picture_layer.struct_size = sizeof(picture_layer);
        picture_layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
        picture_layer.bounds = picture_mask.bounds;
        picture_layer.opacity = 1.0F;
        picture_layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
        picture_layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        picture_layer.content_revision = 1U;
        picture_layer.composite_revision = 1U;
        require(parent.add_picture_mask(picture_mask, nested, mask_index) &&
            parent.add_solid_brush(
                {0.0F, 0.0F, 1.0F, 1.0F}, 1.0F, brush_index),
            "picture-mask working-set resources");
        picture_layer.mask_resource_index = mask_index;
        require(parent.push_layer(picture_layer) &&
            parent.draw_analytic({&content, 1U}, {&brush_index, 1U},
                picture_layer.bounds) &&
            parent.pop_layer(),
            "picture-mask working-set commands");
        std::vector<std::byte> result;
        require(parent.build(result), "picture-mask working-set capture");
        return result;
    };
    auto* working_set_engine = create_engine(gpu);
    for (std::uint64_t index = 0U; index < 9U; ++index) {
        const auto parent = make_mask_parent(
            0x91D0U + index, 1U, 8.0F + static_cast<float>(index), first);
        (void)render_scene(gpu, working_set_engine, nullptr, 1U, 3U, 2U,
            parent, 0x91D0U + index, 1U);
    }
    const auto revisited = make_mask_parent(
        0x91D0U, 2U, 8.0F, first_generation_two);
    (void)render_scene(gpu, working_set_engine, nullptr, 1U, 3U, 1U,
        revisited, 0x91D0U, 2U);
    progpu_native_engine_destroy(working_set_engine);
    auto* collision_engine = create_engine(gpu);
    WGPUTextureDescriptor external_descriptor{};
    external_descriptor.label = "Unrelated retained picture cache binding";
    external_descriptor.usage = WGPUTextureUsage_TextureBinding;
    external_descriptor.dimension = WGPUTextureDimension_2D;
    external_descriptor.size = {1U, 1U, 1U};
    external_descriptor.format = WGPUTextureFormat_RGBA8Unorm;
    external_descriptor.mipLevelCount = 1U;
    external_descriptor.sampleCount = 1U;
    WGPUTexture external_texture =
        wgpuDeviceCreateTexture(gpu.device, &external_descriptor);
    WGPUTextureView external_view = external_texture == nullptr
        ? nullptr
        : wgpuTextureCreateView(external_texture, nullptr);
    require(external_view != nullptr,
        "picture-mask unrelated external binding texture");
    progpu_native_scene_external_image_binding external_binding{
        sizeof(progpu_native_scene_external_image_binding),
        PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY,
        0x91C2U,
        1U,
        reinterpret_cast<std::uintptr_t>(external_view),
        1U,
        1U,
        0U,
        0U};
    require(progpu_native_engine_bind_scene_external_images(
                collision_engine, &external_binding, 1U) ==
            PROGPU_NATIVE_STATUS_SUCCESS,
        "picture-mask unrelated external binding");
    const auto collision_first =
        make_mask_parent(0x91C0U, 1U, 8.0F, first);
    const auto collision_alternate =
        make_mask_parent(0x91C1U, 1U, 8.0F, alternate);
    (void)render_scene(gpu, collision_engine, nullptr, 1U, 3U, 2U,
        collision_first, 0x91C0U, 1U);
    (void)render_scene(gpu, collision_engine, nullptr, 1U, 3U, 2U,
        collision_alternate, 0x91C1U, 1U);
    external_binding.generation = 2U;
    require(progpu_native_engine_bind_scene_external_images(
                collision_engine, &external_binding, 1U) ==
            PROGPU_NATIVE_STATUS_SUCCESS,
        "picture-mask changed unrelated external binding");
    const auto collision_revisited =
        make_mask_parent(0x91C0U, 2U, 8.0F, first_generation_two);
    (void)render_scene(gpu, collision_engine, nullptr, 1U, 3U, 1U,
        collision_revisited, 0x91C0U, 2U);
    progpu_native_engine_destroy(collision_engine);
    semantic_scene_builder external_nested_builder(0x91C3U, 1U);
    std::uint32_t external_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_scene_image_draw external_draw{};
    external_draw.image_width = external_draw.image_height = 1U;
    external_draw.row_bytes = 4U;
    external_draw.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    external_draw.flags = PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED;
    external_draw.source_rect = {0.0F, 0.0F, 1.0F, 1.0F};
    external_draw.destination_rect = {0.0F, 0.0F, 8.0F, 8.0F};
    external_draw.transform = semantic_scene_builder::identity_transform();
    external_draw.opacity = 1.0F;
    std::vector<std::byte> external_nested;
    require(external_nested_builder.add_external_image(
                1U, 1U, external_resource) &&
            external_nested_builder.draw_image(external_resource,
                external_draw, external_draw.destination_rect) &&
            external_nested_builder.build(external_nested),
        "picture-mask external-image nested capture");
    auto* external_mask_engine = create_engine(gpu);
    const progpu_native_scene_external_image_binding nested_binding{
        sizeof(progpu_native_scene_external_image_binding),
        PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY,
        1U,
        1U,
        reinterpret_cast<std::uintptr_t>(external_view),
        1U,
        1U,
        0U,
        0U};
    require(progpu_native_engine_bind_scene_external_images(
                external_mask_engine, &nested_binding, 1U) ==
            PROGPU_NATIVE_STATUS_SUCCESS,
        "picture-mask nested external binding");
    const auto external_mask_first =
        make_mask_parent(0x91C4U, 1U, 8.0F, external_nested);
    const auto external_mask_revisited =
        make_mask_parent(0x91C4U, 2U, 8.0F, external_nested);
    (void)render_scene(gpu, external_mask_engine, nullptr, 1U, 3U, 2U,
        external_mask_first, 0x91C4U, 1U);
    (void)render_scene(gpu, external_mask_engine, nullptr, 1U, 3U, 2U,
        external_mask_revisited, 0x91C4U, 2U);
    progpu_native_engine_destroy(external_mask_engine);
    wgpuTextureViewRelease(external_view);
    wgpuTextureDestroy(external_texture);
    wgpuTextureRelease(external_texture);
    semantic_scene_builder mask_parent(0x91F2U, 1U);
    progpu_native_scene_layer_picture_mask mask{};
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE;
    mask.stream_size = static_cast<std::uint32_t>(first.size());
    mask.bounds = {0.0F, 0.0F, 8.0F, 8.0F};
    mask.transform = semantic_scene_builder::identity_transform();
    mask.opacity = 1.0F;
    std::uint32_t mask_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t mask_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    auto mask_content = rectangle;
    mask_content.color = {0.0F, 0.0F, 1.0F, 1.0F};
    progpu_native_scene_layer layer{};
    layer.struct_size = sizeof(layer);
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    layer.bounds = mask.bounds;
    layer.opacity = 1.0F;
    layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    layer.content_revision = 1U;
    layer.composite_revision = 1U;
    require(mask_parent.add_picture_mask(mask, first, mask_resource) &&
        mask_parent.add_solid_brush(
            {0.0F, 0.0F, 1.0F, 1.0F}, 1.0F, mask_brush),
        "picture-mask cache seed resources");
    layer.mask_resource_index = mask_resource;
    require(mask_parent.push_layer(layer) &&
        mask_parent.draw_analytic({&mask_content, 1U}, {&mask_brush, 1U},
            layer.bounds) &&
        mask_parent.pop_layer(),
        "picture-mask cache seed commands");
    std::vector<std::byte> mask_parent_scene;
    require(mask_parent.build(mask_parent_scene),
        "picture-mask cache seed capture");
    (void)render_scene(gpu, engine, nullptr, 1U, 3U, 2U,
        mask_parent_scene, 0x91F2U, 1U);
    const auto first_parent = make_parent(1U, first);
    const auto first_pixels = render_scene(gpu, engine, nullptr, 1U, 1U, 2U, first_parent, 0x91F1U, 1U);
    require(mask_parent.advance_generation(2U) &&
            mask_parent.build(mask_parent_scene),
        "picture-mask cache cross-kind revisit capture");
    (void)render_scene(gpu, engine, nullptr, 1U, 3U, 1U,
        mask_parent_scene, 0x91F2U, 2U);
    const auto appended_parent = make_parent(2U, appended);
    const auto incremental = render_scene(gpu, engine, nullptr, 1U, 1U, 3U, appended_parent, 0x91F1U, 2U);
    auto* reference_engine = create_engine(gpu);
    const auto full = render_scene(gpu, reference_engine, nullptr, 1U, 1U, 2U, appended_parent, 0x91F1U, 2U);
    if (incremental != full || incremental == first_pixels) {
        const auto mismatch = std::mismatch(incremental.begin(), incremental.end(), full.begin(), full.end());
        std::fprintf(stderr,
            "incremental picture: format=RGBA8 dpi=(1,1) source=0x91f0/2 parent=0x91f1/2 "
            "sizes=(%zu,%zu,%zu) equalsFull=%u equalsFirst=%u\n",
            incremental.size(), full.size(), first_pixels.size(),
            incremental == full ? 1U : 0U, incremental == first_pixels ? 1U : 0U);
        if (mismatch.first != incremental.end() && mismatch.second != full.end()) {
            const auto offset = static_cast<std::size_t>(mismatch.first - incremental.begin());
            const auto pixel_offset = offset - offset % 4U;
            std::fprintf(stderr, "incremental picture first mismatch: pixel=(%zu,%zu) channel=%zu "
                "incremental=(%u,%u,%u,%u) full=(%u,%u,%u,%u) first=(%u,%u,%u,%u)\n",
                pixel_offset / 4U % width, pixel_offset / row_bytes, offset % 4U,
                incremental[pixel_offset], incremental[pixel_offset + 1U], incremental[pixel_offset + 2U], incremental[pixel_offset + 3U],
                full[pixel_offset], full[pixel_offset + 1U], full[pixel_offset + 2U], full[pixel_offset + 3U],
                first_pixels[pixel_offset], first_pixels[pixel_offset + 1U], first_pixels[pixel_offset + 2U], first_pixels[pixel_offset + 3U]);
        }
    }
    require(incremental == full && incremental != first_pixels, "incremental picture differs from full replay");
    const auto warm = render_scene(gpu, engine, nullptr, 1U, 1U, 1U, appended_parent, 0x91F1U, 2U);
    require(warm == full, "warm picture backing changed pixels");
    // Two generations in the same parent must keep distinct pixels. The old
    // resource is rendered first; appending the new one must not mutate it.
    const auto combined_parent = make_parent(3U, appended, true);
    const auto combined = render_scene(gpu, engine, nullptr, 2U, 2U, 4U, combined_parent, 0x91F1U, 3U);
    const auto pixel = [&](std::uint32_t x, std::uint32_t y) {
        return combined.data() + static_cast<std::size_t>(y) * row_bytes + x * 4U;
    };
    const auto near_rgba = [](const std::uint8_t* value, int red, int green, int blue) {
        return std::abs(static_cast<int>(value[0]) - red) <= 1 &&
            std::abs(static_cast<int>(value[1]) - green) <= 1 &&
            std::abs(static_cast<int>(value[2]) - blue) <= 1 && value[3] == 255U;
    };
    if (!near_rgba(pixel(12U, 4U), 128, 0, 0) || !near_rgba(pixel(44U, 4U), 64, 128, 0)) {
        const auto* old_pixel = pixel(12U, 4U);
        const auto* new_pixel = pixel(44U, 4U);
        std::fprintf(stderr, "picture generations old=(%u,%u,%u,%u) new=(%u,%u,%u,%u)\n",
            old_pixel[0], old_pixel[1], old_pixel[2], old_pixel[3],
            new_pixel[0], new_pixel[1], new_pixel[2], new_pixel[3]);
    }
    require(near_rgba(pixel(12U, 4U), 128, 0, 0) && near_rgba(pixel(44U, 4U), 64, 128, 0),
        "picture copy-on-write mutated an older capture");
    // Scratch captures may reuse one owner/resource generation with genuinely
    // different bytes. The renderer must retire the child's family identity,
    // not reuse the preceding brush or disable byte-identical warm retention.
    std::uint64_t capture_generation = 3U;
    for (const bool blue : {false, true, false}) {
        const auto captured_parent = make_parent(++capture_generation, blue ? alternate : first);
        const auto cold = render_scene(gpu, reference_engine, nullptr, 1U, 1U, 2U,
            captured_parent, 0x91F1U, capture_generation);
        const auto replay = render_scene(gpu, reference_engine, nullptr, 1U, 1U, 1U,
            captured_parent, 0x91F1U, capture_generation);
        require(cold == replay, "colliding picture warm replay changed pixels");
        for (std::uint32_t y = 0U; y < height; ++y) {
            for (std::uint32_t x = 0U; x < width; ++x) {
                const auto* actual = cold.data() + y * row_bytes + x * 4U;
                const auto ink = x < 16U && y < 16U ? 128U : 0U;
                require(actual[0] == (blue ? 0U : ink) && actual[1] == 0U &&
                    actual[2] == (blue ? ink : 0U) && actual[3] == 255U,
                    "same-owner/version picture capture reused another payload");
            }
        }
    }
    progpu_native_engine_destroy(reference_engine);
}

void verify_full_target_clear(const gpu_context& gpu, progpu_native_engine* engine)
{
    d2d::factory* raw_factory = nullptr;
    require(d2d::create_factory(&raw_factory) == native_com::ok, "clear pixel factory creation failed");
    native_com::pointer<d2d::factory> factory;
    factory.attach(raw_factory);
    native_com::pointer<d2d::scene_factory_native> scene_factory;
    require(factory.as(d2d::scene_factory_native_interface_id, scene_factory) == native_com::ok,
        "clear pixel scene factory query failed");
    const d2d::scene_render_target_properties properties{width, height, 96, 96, 0x94F1U, 1U};
    d2d::render_target* raw_target = nullptr;
    require(scene_factory->CreateSceneRenderTarget(&properties, &raw_target) == native_com::ok,
        "clear pixel target creation failed");
    native_com::pointer<d2d::render_target> target;
    target.attach(raw_target);
    native_com::pointer<d2d::scene_render_target_native> scene_target;
    require(target.as(d2d::scene_render_target_native_interface_id, scene_target) == native_com::ok,
        "clear pixel scene query failed");
    const d2d::color_f red{1, 0, 0, 1}, blue{0, 0, 1, 1}, clear{0.75F, 0.5F, 0.25F, 0.5F};
    d2d::solid_color_brush* raw_brush = nullptr;
    require(target->CreateSolidColorBrush(&red, nullptr, &raw_brush) == native_com::ok,
        "clear pixel brush creation failed");
    native_com::pointer<d2d::solid_color_brush> brush;
    brush.attach(raw_brush);
    const d2d::matrix_3x2_f identity{1, 0, 0, 1, 0, 0}, transform{2, 0, 0, 3, 5, 7};
    const d2d::rectangle_f whole{0, 0, static_cast<float>(width), static_cast<float>(height)};
    const d2d::rectangle_f rectangle{1, 2, 9, 10};
    for (const bool null_clear : {false, true}) {
        target->BeginDraw();
        target->SetAntialiasMode(d2d::antialias_mode::aliased);
        target->SetTransform(&identity);
        brush->SetColor(&red);
        target->FillRectangle(&whole, brush.get());
        target->SetTransform(&transform);
        target->Clear(&clear);
        if (null_clear) target->Clear(nullptr);
        brush->SetColor(&blue);
        target->FillRectangle(&rectangle, brush.get());
        require(target->EndDraw(nullptr, nullptr) == native_com::ok, "clear pixel recording failed");
        // Actual shared submission and GPU readback, not a synthesized image.
        const auto pixels = render_scene(gpu, engine, scene_target.get(), 1U, 1U, 1U);
        require(pixels.size() == static_cast<std::size_t>(row_bytes) * height, "clear pixel image size mismatch");
        for (std::uint32_t y = 0U; y < height; ++y) {
            for (std::uint32_t x = 0U; x < width; ++x) {
                const bool ink = x >= 7U && x < 23U && y >= 13U && y < 37U;
                const std::array<int, 4U> expected = ink ? std::array<int, 4U>{0, 0, 255, 255}
                    : null_clear ? std::array<int, 4U>{0, 0, 0, 0}
                                 : std::array<int, 4U>{96, 64, 32, 128};
                const auto* pixel = pixels.data() + static_cast<std::size_t>(y) * row_bytes + x * 4U;
                for (std::size_t channel = 0U; channel < expected.size(); ++channel) {
                    require(std::abs(static_cast<int>(pixel[channel]) - expected[channel]) <= 1,
                        "full Clear pixels retained old ink, changed draw state or multiplied straight alpha incorrectly");
                }
            }
        }
    }
}

void verify_formatted_scene_copies(const gpu_context& gpu, progpu_native_engine* engine)
{
    auto parent = record_scene(9303U);
    native_com::pointer<d2d::formatted_scene_factory_native> factory;
    require(parent.factory.as(d2d::formatted_scene_factory_native_interface_id, factory) == native_com::ok,
        "formatted scene factory query");
    std::uint64_t source_id = 9304U;
    for (const d2d::size_f density : {d2d::size_f{192, 192}, d2d::size_f{192, 144}, d2d::size_f{144, 192}}) {
    for (const d2d::pixel_format format : {
            d2d::pixel_format{28U, d2d::alpha_mode::premultiplied},
            d2d::pixel_format{87U, d2d::alpha_mode::premultiplied},
            d2d::pixel_format{28U, d2d::alpha_mode::ignore},
            d2d::pixel_format{87U, d2d::alpha_mode::ignore},
            d2d::pixel_format{65U, d2d::alpha_mode::premultiplied}}) {
        const d2d::scene_render_target_properties properties{16U, 16U, density.width, density.height, source_id++, 1U};
        native_com::pointer<d2d::render_target> source;
        require(factory->CreateFormattedSceneRenderTarget(&properties, &format, source.put()) == native_com::ok,
            "formatted scene target creation");
        const d2d::color_f red{1, 0, 0, 0.5F}, blue{0, 0, 1, 1}, green{0, 1, 0, 1}, white{1, 1, 1, 1};
        native_com::pointer<d2d::solid_color_brush> brush;
        require(source->CreateSolidColorBrush(&blue, nullptr, brush.put()) == native_com::ok,
            "formatted scene source brush");
        source->BeginDraw();
        source->Clear(&red);
        source->SetAntialiasMode(d2d::antialias_mode::aliased);
        const d2d::rectangle_f patch{2, 2, 4, 4};
        source->FillRectangle(&patch, brush.get());
        const d2d::size_u pixel_size{16U, 16U};
        // Keep the original uniform control; additional cases use 192 x 96 destination DPI.
        const d2d::size_f logical_size{density.width == density.height ? 16.0F : 8.0F, 16.0F};
        native_com::pointer<d2d::bitmap_render_target> destination;
        native_com::pointer<d2d::bitmap> bitmap;
        require(parent.target->CreateCompatibleRenderTarget(&logical_size, &pixel_size, &format,
                d2d::compatible_render_target_options::none, destination.put()) == native_com::ok &&
            destination->GetBitmap(bitmap.put()) == native_com::ok &&
            bitmap->CopyFromRenderTarget(nullptr, source.get(), nullptr) == native_com::ok,
            "formatted active scene copy to independent DPI target");
        source->Clear(&green);
        require(source->EndDraw(nullptr, nullptr) == native_com::ok, "formatted source completion after capture");
        source.reset();
        brush.reset();
        parent.target->BeginDraw();
        parent.target->Clear(&white);
        const d2d::rectangle_f bounds{0, 0, 16, 16};
        parent.target->DrawBitmap(bitmap.get(), &bounds, 1.0F,
            d2d::bitmap_interpolation_mode::nearest_neighbor, nullptr);
        require(parent.target->EndDraw(nullptr, nullptr) == native_com::ok, "formatted copy parent recording");
        const auto pixels = render_scene(gpu, engine, parent.scene_target.get(), 1U, 1U, 0U);
        for (std::uint32_t y = 0U; y < 16U; ++y) {
            for (std::uint32_t x = 0U; x < 16U; ++x) {
                const bool opaque_patch = x >= 2.0F * density.width / 96.0F && x < 4.0F * density.width / 96.0F &&
                    y >= 2.0F * density.height / 96.0F && y < 4.0F * density.height / 96.0F;
                const bool alpha_only = format.format == 65U;
                const int transparent_channel = format.alpha == d2d::alpha_mode::ignore ? 0 : 127;
                const std::array<int, 3U> expected = opaque_patch
                    ? std::array<int, 3U>{0, 0, alpha_only ? 0 : 255}
                    : alpha_only ? std::array<int, 3U>{127, 127, 127}
                    : std::array<int, 3U>{255, transparent_channel, transparent_channel};
                const auto* actual = pixels.data() + y * row_bytes + x * 4U;
                require(std::abs(int{actual[0]} - expected[0]) <= 1 &&
                    std::abs(int{actual[1]} - expected[1]) <= 1 &&
                    std::abs(int{actual[2]} - expected[2]) <= 1 && actual[3] == 255U,
                    "formatted copy changed source pixels, alpha, DPI or snapshot lifetime");
            }
        }
    }
    }
}

void verify_owned_bitmap_scene_copies(const gpu_context& gpu, progpu_native_engine* engine)
{
    auto parent = record_scene(9350U);
    progpu::native::direct2d::tests::verify_owned_bitmap_scene_copy_pixels(parent.factory.get(),
        [&](d2d::scene_render_target_native* scene, std::uint32_t draws,
            std::uint32_t commands, std::uint64_t submissions) {
            return render_scene(gpu, engine, scene, draws, commands, submissions);
        }, require);
}

void verify_compatible_bitmap_uploads(const gpu_context& gpu, progpu_native_engine* engine)
{
    // This independently updated target must not rewind the later main fixture.
    auto parent = record_scene(9302U);
    for (const d2d::pixel_format format : {
            d2d::pixel_format{28U, d2d::alpha_mode::premultiplied},
            d2d::pixel_format{87U, d2d::alpha_mode::premultiplied},
            d2d::pixel_format{87U, d2d::alpha_mode::ignore},
            d2d::pixel_format{65U, d2d::alpha_mode::premultiplied}}) {
        const bool alpha_only = format.format == 65U;
        const auto bytes_per_pixel = alpha_only ? 1U : 4U;
        const d2d::size_f logical_size{8.0F, 8.0F};
        const d2d::size_u pixels{16U, 16U};
        d2d::bitmap_render_target* raw_source = nullptr;
        const auto compatible_status = parent.target->CreateCompatibleRenderTarget(&logical_size, &pixels,
            &format, d2d::compatible_render_target_options::none, &raw_source);
        if (compatible_status != native_com::ok)
            std::fprintf(stderr, "compatible bitmap format=%u alpha=%u status=%x\n",
                format.format, static_cast<unsigned>(format.alpha), static_cast<unsigned>(compatible_status));
        require(compatible_status == native_com::ok,
            "copy bitmap target creation");
        native_com::pointer<d2d::bitmap_render_target> source;
        source.attach(raw_source);
        source->BeginDraw();
        const d2d::color_f green{0.0F, 1.0F, 0.0F, 1.0F};
        source->Clear(&green);
        require(source->EndDraw(nullptr, nullptr) == native_com::ok, "copy bitmap initial clear");
        d2d::bitmap* raw_bitmap = nullptr;
        require(source->GetBitmap(&raw_bitmap) == native_com::ok, "copy bitmap view");
        native_com::pointer<d2d::bitmap> bitmap;
        bitmap.attach(raw_bitmap);
        const auto pitch = 8U * bytes_per_pixel + 4U;
        std::vector<std::byte> upload(7U * pitch + 8U * bytes_per_pixel, std::byte{0});
        for (std::uint32_t y = 0U; y < 8U; ++y) {
            for (std::uint32_t x = 0U; x < 8U; ++x) {
                auto* pixel = upload.data() + y * pitch + x * bytes_per_pixel;
                pixel[alpha_only || format.format == 28U ? 0U : 2U] = std::byte{128};
                if (!alpha_only) pixel[3] = std::byte{128};
            }
        }
        const d2d::rectangle_u patch{4U, 4U, 12U, 12U};
        const d2d::matrix_3x2_f unrelated{2.0F, 0.0F, 0.0F, 2.0F, 100.0F, 100.0F};
        source->SetTransform(&unrelated);
        require(bitmap->CopyFromMemory(&patch, upload.data(), pitch) == native_com::ok,
            "copy bitmap padded color patch");
        const d2d::rectangle_u transparent_patch{7U, 7U, 9U, 9U};
        const std::array<std::byte, 16U> transparent{};
        require(bitmap->CopyFromMemory(&transparent_patch, transparent.data(), 2U * bytes_per_pixel) == native_com::ok,
            "copy bitmap transparent replacement");
        // Mutation after return must not change the captured upload.
        std::fill(upload.begin(), upload.end(), std::byte{255});
        parent.target->BeginDraw();
        const d2d::color_f background = alpha_only ? d2d::color_f{1.0F, 1.0F, 1.0F, 1.0F}
            : d2d::color_f{0.0F, 0.0F, 0.0F, 1.0F};
        parent.target->Clear(&background);
        const d2d::rectangle_f destination{0.0F, 0.0F, 16.0F, 16.0F};
        parent.target->DrawBitmap(bitmap.get(), &destination, 1.0F,
            d2d::bitmap_interpolation_mode::nearest_neighbor, nullptr);
        require(parent.target->EndDraw(nullptr, nullptr) == native_com::ok, "copy bitmap parent end");
        // This fixture asserts pixels, not a fixed materialized-layer submission
        // schedule. Existing transport fixtures retain their exact count checks.
        const auto rendered = render_scene(gpu, engine, parent.scene_target.get(), 1U, 1U, 0U);
        const auto near_pixel = [&](std::uint32_t x, std::uint32_t y, int r, int g, int b) {
            const auto* value = rendered.data() + y * row_bytes + x * 4U;
            return std::abs(static_cast<int>(value[0]) - r) <= 1 &&
                std::abs(static_cast<int>(value[1]) - g) <= 1 &&
                std::abs(static_cast<int>(value[2]) - b) <= 1 && value[3] == 255U;
        };
        require(alpha_only ? near_pixel(2U, 2U, 0, 0, 0) && near_pixel(5U, 5U, 127, 127, 127) &&
                near_pixel(8U, 8U, 255, 255, 255)
            : near_pixel(2U, 2U, 0, 255, 0) && near_pixel(5U, 5U, 128, 0, 0) &&
                near_pixel(8U, 8U, 0, 0, 0), "copy bitmap replaced pixels/alpha or physical placement mismatch");

        // Copy from an active 192-DPI source into a 96-DPI destination. Its
        // dimensions are physical pixels, not either bitmap's logical view.
        const d2d::size_f copied_logical{16.0F, 16.0F};
        d2d::bitmap_render_target* raw_copied_target = nullptr;
        require(parent.target->CreateCompatibleRenderTarget(&copied_logical, &pixels, &format,
            d2d::compatible_render_target_options::none, &raw_copied_target) == native_com::ok,
            "copy target destination creation");
        native_com::pointer<d2d::bitmap_render_target> copied_target;
        copied_target.attach(raw_copied_target);
        d2d::bitmap* raw_copied_bitmap = nullptr;
        require(copied_target->GetBitmap(&raw_copied_bitmap) == native_com::ok, "copy target destination bitmap");
        native_com::pointer<d2d::bitmap> copied_bitmap;
        copied_bitmap.attach(raw_copied_bitmap);
        const std::vector<std::byte> obsolete_pixels(16U * 16U * bytes_per_pixel, std::byte{255});
        require(copied_bitmap->CopyFromMemory(nullptr, obsolete_pixels.data(), 16U * bytes_per_pixel) == native_com::ok,
            "full copy obsolete destination upload");
        source->BeginDraw();
        require(copied_bitmap->CopyFromRenderTarget(nullptr, source.get(), nullptr) == native_com::ok,
            "active render target copy");
        native_com::pointer<d2d::scene_render_target_native> copied_scene;
        require(copied_bitmap.as(d2d::scene_render_target_native_interface_id, copied_scene) == native_com::ok,
            "full copy scene query");
        std::vector<std::byte> copied_stream(static_cast<std::size_t>(copied_scene->GetRequiredSceneSize()));
        std::uint64_t copied_written = 0U;
        require(copied_scene->BuildScene(copied_stream.data(), copied_stream.size(), &copied_written) == native_com::ok,
            "full copy scene export");
        const auto* copied_header = reinterpret_cast<const progpu_native_scene_header*>(copied_stream.data());
        require(copied_header->command_count == 3U && copied_header->resource_count == 1U,
            "full target copy retained obsolete destination commands/resources");
        const d2d::color_f blue{0.0F, 0.0F, 1.0F, 1.0F};
        source->Clear(&blue);
        require(source->EndDraw(nullptr, nullptr) == native_com::ok, "copy source mutation end");
        for (unsigned int copy = 0U; copy < 24U; ++copy) {
            require(bitmap->CopyFromBitmap(nullptr, copied_bitmap.get(), nullptr) == native_com::ok &&
                copied_bitmap->CopyFromRenderTarget(nullptr, source.get(), nullptr) == native_com::ok &&
                copied_scene->GetRequiredSceneSize() == copied_stream.size(), "full picture copy chain grew nesting");
        }
        const d2d::point_2u overlap_destination{6U, 4U};
        // An overlapping rightward shift must sample the complete pre-copy
        // rectangle, including the transparent center, not earlier copy writes.
        copied_target->BeginDraw();
        require(copied_bitmap->CopyFromBitmap(&overlap_destination, copied_bitmap.get(), &patch) == native_com::ok &&
            copied_target->EndDraw(nullptr, nullptr) == native_com::ok, "overlapping active bitmap copy");
        parent.target->BeginDraw();
        parent.target->Clear(&background);
        parent.target->DrawBitmap(copied_bitmap.get(), &destination, 1.0F,
            d2d::bitmap_interpolation_mode::nearest_neighbor, nullptr);
        require(parent.target->EndDraw(nullptr, nullptr) == native_com::ok, "overlap parent end");
        const auto overlap_pixels = render_scene(gpu, engine, parent.scene_target.get(), 1U, 1U, 0U);
        const auto near_copy_pixel = [&](std::uint32_t x, std::uint32_t y, int r, int g, int b) {
            const auto* value = overlap_pixels.data() + y * row_bytes + x * 4U;
            return std::abs(static_cast<int>(value[0]) - r) <= 1 &&
                std::abs(static_cast<int>(value[1]) - g) <= 1 &&
                std::abs(static_cast<int>(value[2]) - b) <= 1 && value[3] == 255U;
        };
        require(alpha_only ? near_copy_pixel(2U, 2U, 0, 0, 0) && near_copy_pixel(7U, 7U, 127, 127, 127) &&
                near_copy_pixel(9U, 7U, 255, 255, 255) && near_copy_pixel(13U, 5U, 127, 127, 127)
            : near_copy_pixel(2U, 2U, 0, 255, 0) && near_copy_pixel(7U, 7U, 128, 0, 0) &&
                near_copy_pixel(9U, 7U, 0, 0, 0) && near_copy_pixel(13U, 5U, 128, 0, 0),
            "snapshot copy changed source, alpha, DPI or overlapping pixels");
        std::array<native_com::pointer<d2d::bitmap_render_target>, 2U> crop_targets;
        std::array<native_com::pointer<d2d::bitmap>, 2U> crop_bitmaps;
        for (unsigned int crop = 0U; crop < 2U; ++crop) {
            const auto size = crop == 0U ? 8U : 2U;
            const d2d::size_u crop_pixels{size, size};
            const d2d::size_f crop_logical{crop == 0U ? 4.0F : 2.0F, crop == 0U ? 4.0F : 2.0F};
            d2d::bitmap_render_target* raw_crop_target = nullptr;
            require(parent.target->CreateCompatibleRenderTarget(&crop_logical, &crop_pixels, &format,
                d2d::compatible_render_target_options::none, &raw_crop_target) == native_com::ok, "crop target creation");
            crop_targets[crop].attach(raw_crop_target);
            d2d::bitmap* raw_crop_bitmap = nullptr;
            require(crop_targets[crop]->GetBitmap(&raw_crop_bitmap) == native_com::ok, "crop bitmap creation");
            crop_bitmaps[crop].attach(raw_crop_bitmap);
            const d2d::rectangle_u region = crop == 0U ? patch : d2d::rectangle_u{2U, 2U, 4U, 4U};
            require(crop_bitmaps[crop]->CopyFromBitmap(nullptr,
                crop == 0U ? bitmap.get() : crop_bitmaps[0].get(), &region) == native_com::ok, "composed pixel crop");
        }
        parent.target->BeginDraw();
        parent.target->Clear(&background);
        const d2d::rectangle_f enlarged_crop{0.0F, 0.0F, 8.0F, 8.0F};
        parent.target->DrawBitmap(crop_bitmaps[1].get(), &enlarged_crop, 1.0F,
            d2d::bitmap_interpolation_mode::nearest_neighbor, nullptr);
        require(parent.target->EndDraw(nullptr, nullptr) == native_com::ok, "crop parent end");
        const auto cropped_pixels = render_scene(gpu, engine, parent.scene_target.get(), 1U, 1U, 0U);
        const auto near_crop = [&](std::uint32_t x, std::uint32_t y, int r, int g, int b) {
            const auto* value = cropped_pixels.data() + y * row_bytes + x * 4U;
            return std::abs(static_cast<int>(value[0]) - r) <= 1 &&
                std::abs(static_cast<int>(value[1]) - g) <= 1 &&
                std::abs(static_cast<int>(value[2]) - b) <= 1 && value[3] == 255U;
        };
        require(alpha_only ? near_crop(2U, 2U, 127, 127, 127) && near_crop(6U, 6U, 255, 255, 255)
            : near_crop(2U, 2U, 128, 0, 0) && near_crop(6U, 6U, 0, 0, 0), "composed source crop pixel/alpha mismatch");
    }
}

void verify_pixels(std::span<const std::uint8_t> pixels)
{
    require(pixels.size() == static_cast<std::size_t>(row_bytes) * height,
        "portable Direct2D image size mismatch");
    const auto pixel = [pixels](std::uint32_t x, std::uint32_t y) {
        return pixels.data() + static_cast<std::size_t>(y) * row_bytes +
            static_cast<std::size_t>(x) * 4U;
    };
    const auto near_rgba = [](const std::uint8_t* value,
                              int red,
                              int green,
                              int blue) {
        constexpr int tolerance = 48;
        return std::abs(static_cast<int>(value[0U]) - red) <= tolerance &&
            std::abs(static_cast<int>(value[1U]) - green) <= tolerance &&
            std::abs(static_cast<int>(value[2U]) - blue) <= tolerance &&
            value[3U] >= 240U;
    };
    require(near_rgba(pixel(2U, 2U), 13, 26, 38),
        "portable Direct2D clear pixel is missing");
    require(near_rgba(pixel(10U, 10U), 255, 96, 0),
        "portable Direct2D linear-gradient pixel is missing");
    require(near_rgba(pixel(40U, 14U), 0, 255, 0),
        "portable Direct2D radial-gradient center is missing");
    require(near_rgba(pixel(46U, 14U), 0, 255, 191),
        "portable Direct2D radial-gradient edge is missing");
    require(near_rgba(pixel(18U, 28U), 0, 0, 255),
        "portable Direct2D stroke pixel is missing");
    require(near_rgba(pixel(46U, 36U), 255, 0, 255),
        "portable Direct2D rounded-rectangle pixel is missing");
    require(near_rgba(pixel(60U, 24U), 128, 64, 32),
        "portable Direct2D alpha-ignore bitmap is not opaque");
    require(near_rgba(pixel(34U, 22U), 134, 13, 147),
        "portable Direct2D full-target opacity-brush layer is missing");
    require(near_rgba(pixel(22U, 12U), 255, 0, 0) &&
            near_rgba(pixel(23U, 12U), 0, 255, 0) &&
            near_rgba(pixel(22U, 13U), 0, 0, 255) &&
            near_rgba(pixel(23U, 13U), 255, 255, 255),
        "portable Direct2D bitmap-brush repeat pixels are missing");
    require(near_rgba(pixel(26U, 20U), 255, 0, 0),
        "portable Direct2D bitmap-brush ellipse stroke is missing");
    require(near_rgba(pixel(4U, 34U), 255, 0, 0),
        "portable Direct2D bitmap-brush path fill is missing");
    require(near_rgba(pixel(2U, 34U), 255, 0, 255),
        "portable Direct2D geometry stroke is missing");
    require(near_rgba(pixel(8U, 56U), 255, 255, 0),
        "portable Direct2D aliased clip is missing");
    require(near_rgba(pixel(1U, 56U), 13, 26, 38),
        "portable Direct2D aliased clip leaked outside its bounds");
    require(near_rgba(pixel(24U, 56U), 0, 0, 255),
        "portable Direct2D antialiased clip is missing");
    require(near_rgba(pixel(30U, 49U), 13, 26, 38),
        "portable Direct2D opacity mask leaked through transparent alpha");
    require(near_rgba(pixel(33U, 49U), 255, 255, 0),
        "portable Direct2D opacity mask did not preserve bitmap alpha");
    require(near_rgba(pixel(57U, 8U), 13, 26, 38),
        "portable compatible-target mask leaked transparent alpha");
    require(near_rgba(pixel(62U, 8U), 255, 255, 0),
        "portable compatible-target mask lost opaque alpha");
    require(near_rgba(pixel(38U, 56U), 134, 13, 147),
        "portable Direct2D opacity layer is missing");
    require(near_rgba(pixel(56U, 56U), 134, 140, 19),
        "portable Direct2D geometric/opacity mask layer is missing");
    require(near_rgba(pixel(63U, 50U), 13, 26, 38),
        "portable Direct2D geometric mask leaked outside its path");
}

void verify_stroke_transforms(const gpu_context& gpu,
    progpu_native_engine* engine, portable_scene& scene)
{
    const d2d::stroke_style_properties properties{
        d2d::cap_style::flat, d2d::cap_style::flat, d2d::cap_style::flat,
        d2d::line_join::miter, 4.0F, d2d::dash_style::solid, 0.0F};
    const d2d::color_f blue{0.0F, 0.0F, 1.0F, 1.0F};
    const d2d::color_f clear{0.0F, 0.0F, 0.0F, 1.0F};
    native_com::pointer<d2d::solid_color_brush> brush;
    require(scene.target->CreateSolidColorBrush(&blue, nullptr, brush.put()) == native_com::ok,
        "device stroke brush creation failed");
    for (const bool curved : {false, true}) {
      for (const float dpi_scale : {1.0F, 2.0F}) {
        scene.target->SetDpi(96.0F * dpi_scale, 96.0F * dpi_scale);
        const d2d::matrix_3x2_f transform{
            2.0F, 0.0F, 0.0F, 3.0F, 0.0F, 0.5F / dpi_scale};
        scene.target->SetTransform(&transform);
        scene.target->SetAntialiasMode(d2d::antialias_mode::aliased);
        scene.target->BeginDraw();
        scene.target->Clear(&clear);
        for (std::uint32_t index = 0U; index < 3U; ++index) {
            native_com::pointer<d2d::stroke_style1> style;
            require(d2d::create_stroke_style1(scene.factory.get(), &properties,
                    static_cast<d2d::stroke_transform_type>(index), nullptr, 0U,
                    style.put()) == native_com::ok,
                "device stroke style creation failed");
            const float y = 2.0F + 3.0F * static_cast<float>(index);
            const float stroke_width = index == 2U ? 0.0F : 2.0F;
            if (curved) {
                native_com::pointer<d2d::path_geometry> path;
                native_com::pointer<d2d::geometry_sink> sink;
                require(scene.factory->CreatePathGeometry(path.put()) == native_com::ok &&
                    path->Open(sink.put()) == native_com::ok, "stroke curve creation failed");
                sink->BeginFigure({2.0F, y}, d2d::figure_begin::hollow);
                const d2d::bezier_segment curve{{5.0F, y}, {9.0F, y}, {12.0F, y}};
                sink->AddBezier(&curve);
                sink->EndFigure(d2d::figure_end::open);
                require(sink->Close() == native_com::ok, "stroke curve close failed");
                scene.target->DrawGeometry(path.get(), brush.get(), stroke_width, style.get());
            } else {
                scene.target->DrawLine({2.0F, y}, {12.0F, y}, brush.get(),
                    stroke_width, style.get());
            }
        }
        require(scene.target->EndDraw(nullptr, nullptr) == native_com::ok,
            "device stroke recording failed");
        const auto pixels = render_scene(gpu, engine,
            scene.scene_target.get(), 3U, 3U, 1U);
        const auto is_blue = [&](std::uint32_t y) {
            const auto offset = static_cast<std::size_t>(y) * row_bytes + 20U * 4U;
            return pixels[offset] == 0U && pixels[offset + 1U] == 0U &&
                pixels[offset + 2U] == 255U;
        };
        const auto scale = static_cast<std::uint32_t>(dpi_scale);
        require(is_blue(6U * scale) && is_blue(6U * scale + 2U * scale),
            "normal stroke lost world/DPI scaling");
        require(is_blue(15U * scale) && !is_blue(15U * scale + 2U * scale),
            "fixed stroke incorrectly inherited world scaling");
        if (scale == 2U) {
            require(is_blue(15U * scale + 1U),
                "fixed stroke lost DPI scaling");
        }
        require(is_blue(24U * scale) && !is_blue(24U * scale - 1U) &&
                !is_blue(24U * scale + 1U),
            "hairline did not remain one physical pixel at changed DPI");
      }
    }
}

void write_capture(const char* path, std::span<const std::uint8_t> pixels);

std::string image_brush_capture_directory()
{
#if defined(_MSC_VER)
    char* value = nullptr;
    std::size_t length = 0U;
    if (_dupenv_s(&value, &length, "PROGPU_NATIVE_MIL_IMAGE_BRUSH_CAPTURE_DIR") != 0)
        fail("could not read ImageBrush capture directory");
    const std::string result = value == nullptr ? "" : value;
    std::free(value);
    return result;
#else
    const char* value = std::getenv("PROGPU_NATIVE_MIL_IMAGE_BRUSH_CAPTURE_DIR");
    return value == nullptr ? "" : value;
#endif
}

void verify_mil_image_brushes(const gpu_context& gpu, progpu_native_engine* engine)
{
    using progpu::native::tests::mil_image_brush_fixture_options;
    struct box { std::uint32_t left, top, right, bottom; };
    struct sample { mil_image_brush_fixture_options options; box red; box blue; };
    const std::array cases{
        sample{{}, {8, 8, 32, 56}, {32, 8, 56, 56}},
        sample{{.stretch = 2U}, {8, 20, 32, 44}, {32, 20, 56, 44}},
        sample{{.stretch = 3U}, {8, 8, 32, 56}, {32, 8, 56, 56}},
        sample{{.stretch = 0U, .dpi_x = 6.0, .dpi_y = 12.0},
            {16, 28, 32, 36}, {32, 28, 48, 36}},
        // Viewbox is mapping-only. The red source outside it must be visible.
        sample{{.stretch = 2U, .viewbox = {1.0, 0.0, 1.0, 2.0}, .viewbox_units = 0U},
            {8, 8, 20, 32}, {20, 8, 44, 32}},
        sample{{.rotate = true}, {8, 8, 56, 32}, {8, 32, 56, 56}},
        sample{{.relative_scale = true}, {20, 20, 32, 44}, {32, 20, 44, 44}},
        sample{{.opacity = 0.5}, {8, 8, 32, 56}, {32, 8, 56, 56}}};
    for (std::size_t i = 0U; i < cases.size(); ++i) {
        std::vector<std::byte> stream;
        const auto identity = 9400U + i;
        require(progpu::native::tests::build_mil_image_brush_fixture(
            stream, cases[i].options, identity), "MIL ImageBrush fixture failed");
        progpu_native_scene_header header{};
        std::memcpy(&header, stream.data(), sizeof(header));
        require(header.command_count == 5U, "MIL ImageBrush command budget changed");
        const auto pixels = render_scene(gpu, engine, nullptr, 1U,
            header.command_count, 1U, stream, identity);
        const auto directory = image_brush_capture_directory();
        if (!directory.empty()) {
            std::filesystem::create_directories(directory);
            const auto path = std::filesystem::path(directory) /
                ("image-brush-" + std::to_string(i) + ".ppm");
            write_capture(path.string().c_str(), pixels);
            auto linear_options = cases[i].options;
            linear_options.linear = true;
            std::vector<std::byte> linear_stream;
            require(progpu::native::tests::build_mil_image_brush_fixture(
                linear_stream, linear_options, identity + 100U), "linear ImageBrush fixture failed");
            bool found_linear = false;
            for (std::uint32_t command_index = 0U; command_index < header.command_count; ++command_index) {
                progpu_native_scene_command command{};
                std::memcpy(&command, linear_stream.data() + header.command_offset +
                    command_index * sizeof(command), sizeof(command));
                if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE) {
                    progpu_native_scene_image_draw draw{};
                    std::memcpy(&draw, linear_stream.data() + command.payload_offset, sizeof(draw));
                    require(draw.sampling == PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR,
                        "ImageBrush linear sampling was lost during MIL lowering");
                    found_linear = true;
                }
            }
            require(found_linear, "linear ImageBrush image record missing");
            const auto linear_pixels = render_scene(gpu, engine, nullptr, 1U,
                header.command_count, 1U, linear_stream, identity + 100U);
            if (i == 0U) {
                const auto offset = (8U * width + 20U) * 4U;
                if (std::abs(static_cast<int>(linear_pixels[offset]) - 250) > 1 ||
                    std::abs(static_cast<int>(linear_pixels[offset + 2U]) - 5) > 1)
                    fail("ImageBrush linear sampler did not interpolate the source texels");
            }
            const auto linear_path = std::filesystem::path(directory) /
                ("image-brush-linear-" + std::to_string(i) + ".ppm");
            write_capture(linear_path.string().c_str(), linear_pixels);
        }
        const auto inside = [](box area, std::uint32_t x, std::uint32_t y) {
            return x >= area.left && x < area.right && y >= area.top && y < area.bottom;
        };
        // Explicit scalar pixel oracle: independent integer rectangles, not a
        // copy of the product's viewbox/stretch/transform algorithm.
        for (std::uint32_t y = 0U; y < height; ++y) {
            for (std::uint32_t x = 0U; x < width; ++x) {
                const auto offset = (y * width + x) * 4U;
                const int intensity = cases[i].options.opacity == 1.0 ? 255 : 128;
                const int red = inside(cases[i].red, x, y) ? intensity : 0;
                const int blue = inside(cases[i].blue, x, y) ? intensity : 0;
                if (std::abs(static_cast<int>(pixels[offset]) - red) > 1 ||
                    pixels[offset + 1U] != 0U ||
                    std::abs(static_cast<int>(pixels[offset + 2U]) - blue) > 1 ||
                    pixels[offset + 3U] != 255U) {
                    std::fprintf(stderr, "ImageBrush case=%zu pixel=%u,%u rgba=%u,%u,%u,%u expected=%d,0,%d,255\n",
                        i, x, y, pixels[offset], pixels[offset+1U], pixels[offset+2U], pixels[offset+3U], red, blue);
                    fail("MIL ImageBrush pixel oracle mismatch");
                }
            }
        }
        const auto warm = render_scene(gpu, engine, nullptr, 1U,
            header.command_count, 1U, stream, identity);
        if (pixels != warm) {
            const auto mismatch = std::mismatch(pixels.begin(), pixels.end(), warm.begin());
            std::fprintf(stderr, "ImageBrush warm mismatch: case=%zu byte=%zu initial=%u warm=%u\n",
                i, static_cast<std::size_t>(mismatch.first - pixels.begin()),
                *mismatch.first, *mismatch.second);
        }
        require(pixels == warm, "MIL ImageBrush stable replay changed pixels");
    }
    std::vector<std::byte> skewed;
    require(progpu::native::tests::build_mil_image_brush_fixture(skewed,
        {.skew = true}, 9490U), "skewed ImageBrush fixture failed");
    progpu_native_scene_header header{};
    std::memcpy(&header, skewed.data(), sizeof(header));
    require(header.command_count == 5U, "skewed ImageBrush command budget changed");
    const auto pixels = render_scene(gpu, engine, nullptr, 1U,
        header.command_count, 1U, skewed, 9490U);
    const auto rgb = [&pixels](std::uint32_t x, std::uint32_t y) {
        const auto offset = (y * width + x) * 4U;
        return std::array{pixels[offset], pixels[offset + 1U], pixels[offset + 2U]};
    };
    require(rgb(10U, 50U) == std::array<std::uint8_t, 3U>{0, 0, 0},
        "skewed viewport clip was broadened to bounds");
    require(rgb(24U, 32U) == std::array<std::uint8_t, 3U>{255, 0, 0} &&
        rgb(40U, 32U) == std::array<std::uint8_t, 3U>{0, 0, 255},
        "skewed viewport lost its source mapping");
}

void verify_mil_shared_tile_pages(const gpu_context& gpu, progpu_native_engine* engine)
{
    using namespace progpu::native::tests;
    std::uint64_t identity = 9850U;
    for (const auto source : {mil_brush_fixture_source::bitmap, mil_brush_fixture_source::drawing_image,
        mil_brush_fixture_source::drawing, mil_brush_fixture_source::visual}) {
        for (std::uint32_t tile_mode = 1U; tile_mode <= 4U; ++tile_mode) {
            for (const bool repeated : {false, true}) {
                mil_image_brush_fixture_options options{};
                options.source = source;
                options.tile_mode = tile_mode;
                options.viewport = {0, 0, 0.25, 0.25};
                options.opacity = 0.5;
                options.repeat_paint = repeated;
                std::vector<std::byte> stream;
                require(build_mil_image_brush_fixture(stream, options, ++identity), "shared tile fixture failed");
                progpu_native_scene_header header{};
                std::memcpy(&header, stream.data(), sizeof(header));
                const auto pixels = render_scene(gpu, engine, nullptr, repeated ? 2U : 1U,
                    header.command_count, 0U, stream, identity);
                progpu_native_layer_metrics metrics{};
                metrics.struct_size = sizeof(metrics);
                require(progpu_native_engine_get_layer_metrics(engine, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
                    metrics.content_pass_count == 1U, "sequential tile consumers did not share one capture");
                // Independent nearest-sampling oracle: 12px tiles, 2-color
                // bitmap halves (solid red vector sources), and two 50% paints.
                for (std::uint32_t y = 0U; y < height; ++y) {
                    for (std::uint32_t x = 0U; x < width; ++x) {
                        const auto offset = (y * width + x) * 4U;
                        const bool inside = x >= 8U && x < 56U && y >= 8U && y < 56U;
                        const std::uint32_t local_x = (x + 4U) % 12U;
                        const bool flipped = (tile_mode == 1U || tile_mode == 3U) && ((x - 8U) / 12U) % 2U != 0U;
                        const bool blue = source == mil_brush_fixture_source::bitmap && ((local_x >= 6U) != flipped);
                        const int value = inside ? (repeated ? 191 : 128) : 0;
                        require(std::abs(static_cast<int>(pixels[offset]) - (blue ? 0 : value)) <= 1 &&
                            pixels[offset + 1U] == 0U &&
                            std::abs(static_cast<int>(pixels[offset + 2U]) - (blue ? value : 0)) <= 1 &&
                            pixels[offset + 3U] == 255U, "shared tile pixel oracle mismatch");
                    }
                }
                const auto warm = render_scene(gpu, engine, nullptr, repeated ? 2U : 1U,
                    header.command_count, 0U, stream, identity);
                require(warm == pixels, "shared tile retained replay changed pixels");
                require(progpu_native_engine_get_layer_metrics(engine, &metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
                    metrics.content_pass_count == 0U, "warm shared tile content was rerasterized");
            }
        }
    }
}

void verify_mil_bitmap_cache_brushes(const gpu_context& gpu, progpu_native_engine* engine)
{
    using namespace progpu::native::tests;
    for (const double scale : {0.5, 1.0, 2.0}) {
        for (const bool repeated : {false, true}) {
            mil_image_brush_fixture_options options{};
            options.source = mil_brush_fixture_source::visual;
            options.opacity = 0.5;
            options.bitmap_cache_brush = true;
            options.explicit_source_cache = true;
            options.source_cache_scale = scale;
            options.repeat_paint = repeated;
            const auto identity = 9500U + static_cast<std::uint64_t>(scale * 4.0) +
                (repeated ? 16U : 0U);
            std::vector<std::byte> stream;
            require(build_mil_image_brush_fixture(stream, options, identity),
                "BitmapCacheBrush fixture failed");
            progpu_native_scene_header header{};
            std::memcpy(&header, stream.data(), sizeof(header));
            const auto pixels = render_scene(gpu, engine, nullptr, repeated ? 2U : 1U,
                header.command_count, 0U, stream, identity);
            progpu_native_layer_metrics metrics{};
            metrics.struct_size = sizeof(metrics);
            require(progpu_native_engine_get_layer_metrics(engine, &metrics) ==
                PROGPU_NATIVE_STATUS_SUCCESS, "BitmapCacheBrush layer metrics unavailable");
            require(metrics.content_pass_count == 1U,
                "BitmapCacheBrush consumers did not share one cold capture");
            // Independent scalar oracle: the source occupies [10,30)x[20,30),
            // irrespective of cache resolution or the 48x48 paint rectangle.
            for (std::uint32_t y = 0U; y < height; ++y) {
                for (std::uint32_t x = 0U; x < width; ++x) {
                    const auto offset = (y * width + x) * 4U;
                    const bool inside = x >= 10U && x < 30U && y >= 20U && y < 30U;
                    const int red = inside ? (repeated ? 191 : 128) : 0;
                    require(std::abs(static_cast<int>(pixels[offset]) - red) <= 1 &&
                        pixels[offset + 1U] == 0U && pixels[offset + 2U] == 0U &&
                        pixels[offset + 3U] == 255U, "BitmapCacheBrush pixel oracle mismatch");
                }
            }
            const auto warm = render_scene(gpu, engine, nullptr, repeated ? 2U : 1U,
                header.command_count, 0U, stream, identity);
            require(warm == pixels, "BitmapCacheBrush retained replay changed pixels");
            require(progpu_native_engine_get_layer_metrics(engine, &metrics) ==
                PROGPU_NATIVE_STATUS_SUCCESS && metrics.content_pass_count == 0U,
                "BitmapCacheBrush warm shared page rerasterized content");
        }
    }
}

void write_capture(
    const char* path,
    std::span<const std::uint8_t> pixels)
{
    if (path == nullptr || path[0] == '\0') {
        return;
    }
    std::ofstream output(path, std::ios::binary | std::ios::trunc);
    require(output.good(), "could not create Direct2D capture");
    output << "P6\n" << width << ' ' << height << "\n255\n";
    require(output.good(), "could not write Direct2D capture header");
    for (std::uint32_t y = 0U; y < height; ++y) {
        for (std::uint32_t x = 0U; x < width; ++x) {
            const std::size_t offset =
                static_cast<std::size_t>(y) * row_bytes +
                static_cast<std::size_t>(x) * 4U;
            output.write(
                reinterpret_cast<const char*>(pixels.data() + offset), 3);
            require(output.good(), "could not write Direct2D capture pixel");
        }
    }
    output.close();
    require(output.good(), "could not close Direct2D capture");
}

void verify_masked_advanced_blend_nonzero_origin(
    const gpu_context& gpu,
    progpu_native_engine* engine)
{
    using progpu::native::semantic_scene_builder;
    const auto identity = semantic_scene_builder::identity_transform();
    struct blend_mask_case {
        std::uint64_t scene_id;
        std::uint32_t blend_mode;
        bool vector_mask;
        progpu_native_color source_color;
        std::array<std::uint8_t, 3U> expected_blended;
    };
    // Destination across the 64x64 target is (0.2, 0.8, 0.4, 1.0) -> (51, 204, 102).
    // Layer occupies non-zero origin (24, 16, 32, 24).
    // Mask covers sub-rects inside the layer:
    //   rounded-rect mask: (32, 20, 16, 12)
    //   vector-clip mask:  (32, 20, 6, 12) U (42, 20, 6, 12) (gap at x=38..42).
    // If mask_target mistakenly used target_extent (0, 0) instead of source_extent (24, 16),
    // source-local resolve coordinates (12, 8) for screen (36, 24) would fall outside the mask.
    const std::array<blend_mask_case, 3U> cases{{
        {0x95A1U, PROGPU_NATIVE_BLEND_MULTIPLY, false, {0.5F, 0.5F, 0.5F, 1.0F}, {26U, 102U, 51U}},
        {0x95A2U, PROGPU_NATIVE_BLEND_MULTIPLY, true,  {0.5F, 0.5F, 0.5F, 1.0F}, {26U, 102U, 51U}},
        // Luminosity blend of gray (0.25, 0.25, 0.25) onto (0.2, 0.8, 0.4) (lum ~= 0.58)
        // lowers luminance significantly while preserving hue/saturation.
        {0x95A3U, PROGPU_NATIVE_BLEND_LUMINOSITY, true, {0.25F, 0.25F, 0.25F, 1.0F}, {0U, 109U, 28U}},
    }};
    for (const auto& test : cases) {
        semantic_scene_builder builder(test.scene_id, 1U);
        std::uint32_t dst_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
        std::uint32_t src_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
        std::uint32_t mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_solid_brush({0.2F, 0.8F, 0.4F, 1.0F}, 1.0F, dst_brush) &&
                builder.add_solid_brush(test.source_color, 1.0F, src_brush),
            "masked advanced-blend brushes failed");
        if (test.vector_mask) {
            const std::array<progpu_native_image_rect, 2U> rects{{
                {32.0F, 20.0F, 6.0F, 12.0F},
                {42.0F, 20.0F, 6.0F, 12.0F}}};
            std::array<progpu_native_path_segment, 8U> segments{};
            for (std::size_t i = 0U; i < rects.size(); ++i) {
                const auto& r = rects[i];
                const std::array<progpu_native_point, 4U> pts{{
                    {r.x, r.y}, {r.x + r.width, r.y},
                    {r.x + r.width, r.y + r.height}, {r.x, r.y + r.height}}};
                for (std::size_t j = 0U; j < 4U; ++j) {
                    segments[i * 4U + j] = {pts[j], pts[(j + 1U) % 4U], {}, {},
                        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
                }
            }
            const progpu_native_scene_clip_path path{0U, segments.size(), 0U, 0U,
                32.0F, 20.0F, 48.0F, 32.0F,
                identity, PROGPU_NATIVE_FILL_RULE_NON_ZERO, 8U, PROGPU_NATIVE_CLIP_INTERSECT, 0U};
            require(builder.add_vector_clip_mask(std::span(&path, 1U), segments, 1.0F, mask_index),
                "masked advanced-blend vector mask failed");
        } else {
            progpu_native_scene_layer_mask mask{};
            mask.struct_size = sizeof(mask);
            mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE;
            mask.bounds = {32.0F, 20.0F, 16.0F, 12.0F};
            mask.transform = identity;
            mask.opacity = 1.0F;
            require(builder.add_rounded_rectangle_mask(mask, mask_index),
                "masked advanced-blend rounded-rect mask failed");
        }
        progpu_native_analytic_primitive dst_rect{};
        dst_rect.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
        dst_rect.x = 0.0F;
        dst_rect.y = 0.0F;
        dst_rect.width = 64.0F;
        dst_rect.height = 64.0F;
        dst_rect.color = {1.0F, 1.0F, 1.0F, 1.0F};
        dst_rect.transform = identity;
        require(builder.draw_analytic({&dst_rect, 1U}, {&dst_brush, 1U}, {0.0F, 0.0F, 64.0F, 64.0F}),
            "masked advanced-blend destination draw failed");

        progpu_native_scene_layer layer{};
        layer.struct_size = sizeof(layer);
        layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS | PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
        layer.bounds = {24.0F, 16.0F, 32.0F, 24.0F};
        layer.opacity = 1.0F;
        layer.blend_mode = test.blend_mode;
        layer.mask_resource_index = mask_index;
        layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        layer.content_revision = static_cast<std::uint32_t>(test.scene_id);
        layer.composite_revision = static_cast<std::uint32_t>(test.scene_id + 1U);
        require(builder.push_layer(layer), "masked advanced-blend push_layer failed");

        progpu_native_analytic_primitive src_rect{};
        src_rect.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
        src_rect.x = 24.0F;
        src_rect.y = 16.0F;
        src_rect.width = 32.0F;
        src_rect.height = 24.0F;
        src_rect.color = {1.0F, 1.0F, 1.0F, 1.0F};
        src_rect.transform = identity;
        require(builder.draw_analytic({&src_rect, 1U}, {&src_brush, 1U}, {24.0F, 16.0F, 32.0F, 24.0F}) &&
                builder.pop_layer(),
            "masked advanced-blend source draw/pop failed");

        std::vector<std::byte> stream;
        require(builder.build(stream), "masked advanced-blend stream build failed");
        const auto pixels = render_scene(gpu, engine, nullptr, 2U, 4U, 0U, stream, test.scene_id, 1U);
        const auto px = [&pixels](std::uint32_t x, std::uint32_t y) {
            return &pixels[(y * width + x) * 4U];
        };
        const auto near_rgb = [](const std::uint8_t* actual, std::array<std::uint8_t, 3U> expected) {
            return std::abs(static_cast<int>(actual[0]) - static_cast<int>(expected[0])) <= 12 &&
                   std::abs(static_cast<int>(actual[1]) - static_cast<int>(expected[1])) <= 12 &&
                   std::abs(static_cast<int>(actual[2]) - static_cast<int>(expected[2])) <= 12 &&
                   actual[3] >= 245U;
        };
        constexpr std::array<std::uint8_t, 3U> kDst{51U, 204U, 102U};
        // Inside masked sub-rect(s): must be blended!
        require(near_rgb(px(35U, 26U), test.expected_blended),
            "masked advanced blend at non-zero origin lost its mask inside left region");
        require(near_rgb(px(45U, 26U), test.expected_blended),
            "masked advanced blend at non-zero origin lost its mask inside right region");
        // Inside layer bounds (24..56, 16..40) but outside the mask: must preserve destination!
        require(near_rgb(px(27U, 18U), kDst),
            "masked advanced blend at non-zero origin bled outside its mask (top-left)");
        require(near_rgb(px(52U, 36U), kDst),
            "masked advanced blend at non-zero origin bled outside its mask (bottom-right)");
        if (test.vector_mask) {
            // Gap between disjoint vector clip rects (x=38..42): must preserve destination!
            require(near_rgb(px(40U, 26U), kDst),
                "masked advanced blend vector clip failed to exclude disjoint gap");
        }
    }
}

void verify_mil_viewport_clips(const gpu_context& gpu, progpu_native_engine* engine)
{
    using progpu::native::tests::mil_clip_cache_options;
    using progpu::native::tests::mil_clip_effect;
    std::vector<std::byte> mil_scene;
    const std::array viewport_cases{
        mil_clip_cache_options{.viewport3d = true},
        mil_clip_cache_options{.enabled = true, .viewport3d = true},
        mil_clip_cache_options{.enabled = true, .gradient = true, .viewport3d = true},
        mil_clip_cache_options{.enabled = true, .scale = 2.0, .viewport3d = true},
        mil_clip_cache_options{.viewport3d = true},
        mil_clip_cache_options{.viewport3d = true},
        mil_clip_cache_options{.enabled = true, .nested = true, .viewport3d = true},
        mil_clip_cache_options{.viewport3d = true, .mixed2d = true},
        mil_clip_cache_options{.viewport3d = true, .mixed2d = true, .rectangular_clips = true},
        mil_clip_cache_options{.enabled = true, .nested = true, .viewport3d = true, .mixed2d = true}};
    std::vector<std::uint8_t> viewport_reference;
    for (std::size_t index = 0; index < viewport_cases.size(); ++index) {
        const auto& viewport_options = viewport_cases[index];
        const auto viewport_effect = index == 4U ? mil_clip_effect::blur :
            index == 5U ? mil_clip_effect::cached_blur : mil_clip_effect::none;
        const std::uint64_t viewport_id = 9300U + index;
        std::fprintf(stderr, "Native GPU Viewport3D variant: %zu\n", index);
        require(progpu::native::tests::build_mil_visual_clip_fixture(
            mil_scene, viewport_effect, viewport_id, viewport_options),
            "MIL Viewport3D output geometry clip compilation failed");
        const std::uint32_t viewport_commands = (viewport_options.enabled ?
            (viewport_options.nested ? 20U : 16U) : index == 5U ? 20U : 12U) +
            (viewport_options.mixed2d ? 4U : 0U) -
            (viewport_options.rectangular_clips ? 4U : 0U);
        const std::uint32_t viewport_submissions = viewport_options.rectangular_clips ? 1U :
            viewport_options.mixed2d && !viewport_options.nested ? 4U :
            viewport_options.nested ? 3U : 2U;
        const auto viewport_pixels = render_scene(gpu, engine, nullptr,
            viewport_options.mixed2d ? 4U : 2U,
            viewport_commands, viewport_submissions, mil_scene, viewport_id);
        const auto viewport_channel = [&viewport_pixels](std::uint32_t x,
            std::uint32_t y, std::uint32_t component) {
            return viewport_pixels[(y * width + x) * 4U + component];
        };
        std::fprintf(stderr, "MIL viewport centers red=%u green=%u blue=%u green=%u\n",
            viewport_channel(16U, 32U, 0U), viewport_channel(16U, 32U, 1U),
            viewport_channel(48U, 32U, 2U), viewport_channel(48U, 32U, 1U));
        if (!viewport_options.gradient &&
            (viewport_channel(16U, 32U, 0U) != 255U ||
             viewport_channel(48U, 32U, 2U) != 255U)) {
            for (std::uint32_t component = 0U; component < 3U; ++component) {
                std::uint32_t count = 0U, min_x = width, min_y = height;
                std::uint32_t max_x = 0U, max_y = 0U;
                for (std::uint32_t y = 0U; y < height; ++y) {
                    for (std::uint32_t x = 0U; x < width; ++x) {
                        if (viewport_channel(x, y, component) == 0U) continue;
                        ++count;
                        min_x = std::min(min_x, x);
                        min_y = std::min(min_y, y);
                        max_x = std::max(max_x, x);
                        max_y = std::max(max_y, y);
                    }
                }
                std::fprintf(stderr,
                    "MIL viewport component=%u pixels=%u bounds=%u,%u..%u,%u\n",
                    component, count, min_x, min_y, max_x, max_y);
            }
            progpu_native_layer_metrics failure_metrics{};
            failure_metrics.struct_size = sizeof(failure_metrics);
            if (progpu_native_engine_get_layer_metrics(engine, &failure_metrics) ==
                PROGPU_NATIVE_STATUS_SUCCESS) {
                std::fprintf(stderr, "MIL viewport cold content=%u cache=%u effect=%u\n",
                    failure_metrics.content_pass_count, failure_metrics.cache_hit,
                    failure_metrics.effect_cache_hit);
            }
        }
        require(std::abs(static_cast<int>(viewport_channel(16U, 32U, 0U)) -
                    (viewport_options.gradient ? 66 : 255)) <= (viewport_options.gradient ? 1 : 0) &&
                std::abs(static_cast<int>(viewport_channel(48U, 32U, 2U)) -
                    (viewport_options.gradient ? 193 : 255)) <= (viewport_options.gradient ? 1 : 0) &&
                viewport_channel(16U, 32U, 1U) == 0U &&
                viewport_channel(48U, 32U, 1U) == 0U,
            "MIL clipped Viewport3D lost sibling pixels or isolated depth");
        require(viewport_channel(5U, 17U, 0U) ==
                    (viewport_options.rectangular_clips ? 255U : 0U) &&
                viewport_channel(32U, 32U, 0U) == 0U &&
                viewport_channel(32U, 32U, 2U) == 0U &&
                viewport_channel(58U, 32U, 2U) == 0U,
            "MIL Viewport3D geometry clip broadened or leaked");
        if (index == 0U) viewport_reference = viewport_pixels;
        if (viewport_options.mixed2d) {
            for (const auto y : {2U, 60U}) {
                require(viewport_channel(16U, y, 1U) == 255U &&
                        viewport_channel(16U, y, 2U) == 255U &&
                        viewport_channel(16U, y, 0U) == 0U,
                    "MIL 2D content before/after Viewport3D lost its output");
            }
        }
        if (index == 1U) require(viewport_reference == viewport_pixels,
            "MIL Viewport3D identity cache changed exact clip coverage");
        if (viewport_options.enabled || index == 5U || viewport_options.mixed2d) {
            const auto warm_pixels = render_scene(gpu, engine, nullptr,
                viewport_options.mixed2d ? 4U : 2U,
                viewport_commands, 1U, mil_scene, viewport_id);
            require(warm_pixels == viewport_pixels,
                "MIL Viewport3D warm cache changed depth/clip pixels");
            progpu_native_layer_metrics metrics{};
            metrics.struct_size = sizeof(metrics);
            require(progpu_native_engine_get_layer_metrics(engine, &metrics) ==
                    PROGPU_NATIVE_STATUS_SUCCESS, "MIL Viewport3D metrics unavailable");
            std::fprintf(stderr, "MIL viewport warm content=%u cache=%u effect=%u\n",
                metrics.content_pass_count, metrics.cache_hit, metrics.effect_cache_hit);
            // An uncached outer blur still composes its cached mesh source in
            // two sibling effect targets; neither retained mesh page is redrawn.
            require(metrics.content_pass_count ==
                    (index == 5U || index == 7U ? 2U : 0U),
                "MIL Viewport3D unchanged cache rerasterized its content");
        }
    }
}

void verify_explicit_target_storage_clear(const gpu_context& gpu, progpu_native_engine* engine)
{
    progpu::native::tests::verify_native_target_clear(
        [&](const auto& stream, const progpu_native_scene_metrics& validated,
            std::uint32_t draws, std::uint32_t submissions,
            const progpu_native_scene_presentation* presentation,
            progpu_native_status expected, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, engine, nullptr, draws, validated.command_count, submissions,
                stream, validated.scene_id, validated.generation, &metrics, 1.0F, presentation, expected);
        }, require);
}

progpu::native::tests::source_unorm_observation diagnose_mask_precision(
    const gpu_context& gpu, float original_source_alpha = -1.0F)
{
    const progpu::native::tests::sampler_reference_api api{
#define PROGPU_LOAD_UNORM_PROC(name) wgpu##name,
        PROGPU_SAMPLER_REFERENCE_PROCS(PROGPU_LOAD_UNORM_PROC)
#undef PROGPU_LOAD_UNORM_PROC
    };
    return progpu::native::tests::diagnose_unorm_mask_precision(api, gpu.device, gpu.queue,
        [&](WGPUBuffer buffer, std::size_t size) {
            map_request mapped{};
            wgpuBufferMapAsync(buffer, WGPUMapMode_Read, 0U, size, on_buffer_mapped, &mapped);
            wait_for_gpu_callback(gpu.device, mapped, "UNORM diagnostic mapping timed out");
            require(mapped.status == WGPUBufferMapAsyncStatus_Success, "UNORM diagnostic mapping failed");
            const auto* bytes = static_cast<const std::uint8_t*>(wgpuBufferGetConstMappedRange(buffer, 0U, size));
            require(bytes != nullptr, "UNORM diagnostic mapped range unavailable");
            std::vector<std::uint8_t> result(bytes, bytes + size);
            wgpuBufferUnmap(buffer);
            return result;
        }, require, original_source_alpha);
}

void verify_explicit_rgb_glyphs(const gpu_context& gpu)
{
    // Explicit policies are isolated from the ordinary engine and adapter
    // defaults. Both routes retain the real owned scene/layer/readback path.
    std::array<progpu_native_engine*, 5U> rgb_engines{};
    const auto rgb_engine = [&](unsigned route) {
        auto*& selected = rgb_engines[route];
        if (selected == nullptr) {
            progpu_native_engine_options options{};
            options.struct_size = sizeof(options);
            options.abi_version = PROGPU_NATIVE_ABI_VERSION;
            options.backend_abi = PROGPU_NATIVE_BACKEND_ABI_WGPU_NATIVE_2024_05;
            options.target_format = route == 4U ? PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM_SRGB
                : PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM;
            options.device = reinterpret_cast<std::uintptr_t>(gpu.device);
            options.queue = reinterpret_cast<std::uintptr_t>(gpu.queue);
            options.flags = progpu::native::tests::rgb_scene_engine_flags(route);
            require(progpu_native_engine_create(&options, &selected) == PROGPU_NATIVE_STATUS_SUCCESS && selected,
                "RGB retained-scene wgpu engine creation failed");
        }
        return selected;
    };
    const auto render_rgb =
        [&](unsigned route, const auto& stream, const progpu_native_scene_header& header,
            const progpu::native::tests::rgb_scene_case& test, progpu_native_scene_frame_metrics& metrics,
            std::uint64_t submissions = 1U) {
            return render_scene(gpu, rgb_engine(route), nullptr, 4U, header.command_count, submissions,
                stream, header.scene_id, header.generation, &metrics, test.dpi,
                test.mapped ? &test.presentation : nullptr,
                test.accepted ? PROGPU_NATIVE_STATUS_SUCCESS : PROGPU_NATIVE_STATUS_UNSUPPORTED);
        };
    progpu::native::tests::verify_rgb_glyph_scene_pixels(render_rgb, require);
    progpu::native::tests::verify_rgb_glyph_mask_scene_pixels(render_rgb,
        [&](bool condition, const char* message) {
            if (!condition) diagnose_mask_precision(gpu);
            require(condition, message);
        });
    progpu::native::tests::verify_rgb_glyph_destination_pixels(render_rgb, require);
    for (auto* selected : rgb_engines) progpu_native_engine_destroy(selected);
}

void verify_sampled_source_opacity(gpu_context& gpu)
{
    std::array<progpu_native_engine*, 3U> sampled_engines{};
    progpu::native::tests::verify_shader_sampled_input_opacity(
        [&](unsigned family, unsigned lane, const auto& stream, const progpu_native_scene_header& header,
            float dpi, bool baseline, std::uint64_t minimum_submissions, std::uint64_t maximum_submissions,
            progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
            require(family < 3U && lane < sampled_engines.size(), "sampled input engine lane is invalid");
            auto*& selected = sampled_engines[lane];
            if (selected == nullptr) selected = create_engine(gpu);
            auto pixels = render_scene(gpu, selected, nullptr, baseline ? 1U : 0U, header.command_count,
                minimum_submissions == maximum_submissions ? minimum_submissions : 0U,
                stream, header.scene_id, header.generation, &metrics, dpi, nullptr,
                PROGPU_NATIVE_STATUS_SUCCESS, false, 128U, nullptr, 64U);
            require(metrics.submission_count >= minimum_submissions && metrics.submission_count <= maximum_submissions &&
                progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                "sampled input dependency counts/layer metrics differ");
            return pixels;
        }, require);
    for (auto* selected : sampled_engines) progpu_native_engine_destroy(selected);
}

} // namespace

int main(int argc, char** argv)
{
    require(argc == 1 || argc == 2,
        "usage: test [CAPTURE_PPM|--mil-image-brush-only|--mil-image-brush-software|"
        "--mil-viewport3d-only|--target-clear-only|--target-clear-software|--rgb-glyph-only|--rgb-glyph-software|"
        "--sampled-opacity-only|--sampled-opacity-software|--unorm-mask-precision|--software-adapter]");
    const auto started = std::chrono::steady_clock::now();
    const auto phase = [&started](const char* name) {
        const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(
            std::chrono::steady_clock::now() - started).count();
        std::fprintf(stderr, "Native GPU phase: %s (%lld ms)\n", name,
            static_cast<long long>(elapsed));
    };
    phase("request adapter");
    const bool software = argc == 2 && std::strcmp(argv[1], "--mil-image-brush-software") == 0;
    const bool clear_software = argc == 2 && std::strcmp(argv[1], "--target-clear-software") == 0;
    const bool rgb_software = argc == 2 && std::strcmp(argv[1], "--rgb-glyph-software") == 0;
    const bool sampled_software = argc == 2 && std::strcmp(argv[1], "--sampled-opacity-software") == 0;
    const bool full_software = argc == 2 && std::strcmp(argv[1], "--software-adapter") == 0;
    gpu_context gpu = create_gpu(software || clear_software || rgb_software || sampled_software || full_software);
    std::fprintf(stderr, "Native GPU adapter: backend=%s name=%s\n",
        backend_name(gpu.properties.backendType),
        gpu.properties.name == nullptr ? "unknown" : gpu.properties.name);
    if (argc == 2 && std::strcmp(argv[1], "--unorm-mask-precision") == 0) {
        diagnose_mask_precision(gpu);
        diagnose_mask_precision(gpu, 112867.0F / 113984.0F);
        release_gpu(gpu);
        return EXIT_SUCCESS;
    }
    // A host owns one engine across scene updates. Keep its device-local
    // pipelines alive across fixtures too: recreating them per image repeats
    // expensive cold D3D12 shader compilation, not rendering validation.
    verify_frame_counters(gpu);
    verify_prewarm();
    verify_scene_stream_submit(gpu);
    verify_group_pixels(gpu);
    verify_group_compile_threads(gpu);
    progpu_native_engine* engine = create_engine(gpu);
    if (clear_software || (argc == 2 && std::strcmp(argv[1], "--target-clear-only") == 0)) {
        // Diagnostic entry only. The default corpus still executes every
        // original family, including these same cold/warm Clear cases below.
        verify_explicit_target_storage_clear(gpu, engine);
        phase("explicit target-storage Clear passed");
        progpu_native_engine_destroy(engine);
        release_gpu(gpu);
        return EXIT_SUCCESS;
    }
    if (rgb_software || (argc == 2 && std::strcmp(argv[1], "--rgb-glyph-only") == 0)) {
        // Diagnose the same original scene/mask cases without running the
        // preceding corpus. Default execution still calls this exact helper.
        verify_explicit_rgb_glyphs(gpu);
        phase("explicit RGB retained scene compute/fragment pixels passed");
        progpu_native_engine_destroy(engine);
        release_gpu(gpu);
        return EXIT_SUCCESS;
    }
    if (sampled_software || (argc == 2 && std::strcmp(argv[1], "--sampled-opacity-only") == 0)) {
        // All source families, generations and independent engine owners are
        // identical to default execution; this only avoids preceding fixtures.
        verify_sampled_source_opacity(gpu);
        phase("original sampled source opacity captures passed");
        progpu_native_engine_destroy(engine);
        release_gpu(gpu);
        return EXIT_SUCCESS;
    }
    if (argc == 2 && std::strcmp(argv[1], "--masked-advanced-blend-only") == 0) {
        verify_masked_advanced_blend_nonzero_origin(gpu, engine);
        phase("Masked advanced-blend non-zero origin clips passed");
        progpu_native_engine_destroy(engine);
        release_gpu(gpu);
        return EXIT_SUCCESS;
    }
    if (argc == 2 && std::strcmp(argv[1], "--mil-viewport3d-only") == 0) {
        verify_mil_viewport_clips(gpu, engine);
        phase("MIL Viewport3D geometry clips passed");
        progpu_native_engine_destroy(engine);
        release_gpu(gpu);
        return EXIT_SUCCESS;
    }
    if (software || (argc == 2 && std::strcmp(argv[1], "--mil-image-brush-only") == 0)) {
        verify_mil_image_brushes(gpu, engine);
        verify_mil_bitmap_cache_brushes(gpu, engine);
        verify_mil_shared_tile_pages(gpu, engine);
        progpu_native_engine_destroy(engine);
        release_gpu(gpu);
        return EXIT_SUCCESS;
    }
    progpu::native::tests::verify_path_pixel_mapping(
        [&](bool clip, const auto& stream, float dpi, std::uint32_t extent, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, engine, nullptr, 2U, 2U, 1U, stream,
                clip ? 0x9482U : 0x9481U, 1U, &metrics, dpi, nullptr,
                PROGPU_NATIVE_STATUS_SUCCESS, false, extent);
        }, require);
    phase("exact path pixel mapping passed");
    progpu::native::tests::verify_exact_line_winding(
        [&](const auto& stream, const progpu_native_scene_header& header, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, engine, nullptr, 1U, header.command_count, 1U,
                stream, header.scene_id, header.generation, &metrics);
        }, require);
    progpu::native::tests::verify_path_fills(
        [&](const auto& stream, const progpu_native_scene_header& header, std::uint32_t draws,
            progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, engine, nullptr, draws, header.command_count, 1U,
                stream, header.scene_id, header.generation, &metrics);
        }, require);
    phase("path fills after a covering path passed");

    auto* picture_reference_engine = create_engine(gpu);
    const auto render_picture =
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions) {
            return render_scene(gpu, reference ? picture_reference_engine : engine,
                nullptr, 1U, 1U, submissions, stream, 0x9491U, generation, nullptr, 1.0F,
                nullptr, PROGPU_NATIVE_STATUS_SUCCESS, submissions == 0U);
        };
    progpu::native::tests::verify_picture_axis_presentation(render_picture, require);
    progpu::native::tests::verify_picture_resource_ownership(render_picture, require);
    progpu::native::tests::verify_picture_layer_presentation(render_picture, require);
    progpu::native::direct2d::tests::verify_bitmap_destination_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions) {
            return render_scene(gpu, reference ? picture_reference_engine : engine, nullptr,
                1U, 1U, submissions, stream, 0x95C3U, generation);
        }, require);
    progpu::native::direct2d::tests::verify_gradient_stop_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation) {
            return render_scene(gpu, reference ? picture_reference_engine : engine,
                nullptr, 1U, 1U, 1U, stream, 0x95C5U, generation);
        }, require);
    progpu::native::direct2d::tests::verify_gradient_interval_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation) {
            return render_scene(gpu, reference ? picture_reference_engine : engine,
                nullptr, 1U, 1U, 1U, stream, 0x95C7U, generation);
        }, require);
    progpu::native::direct2d::tests::verify_compatible_dpi_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions) {
            return render_scene(gpu, reference ? picture_reference_engine : engine,
                nullptr, 1U, 1U, submissions, stream, 0x95CAU, generation);
        }, require);
    progpu_native_engine_destroy(picture_reference_engine);
    auto* prepared_reference_engine = create_engine(gpu);
    progpu::native::tests::verify_mil_path_join_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header, bool tiled) {
            progpu_native_scene_frame_metrics metrics{};
            const auto pixels = render_scene(gpu, reference ? prepared_reference_engine : engine,
                nullptr, 1U, header.command_count, tiled ? 0U : 1U, stream,
                header.scene_id, header.generation, &metrics);
            // One main replay plus at most one independently encoded geometry
            // mask. This does not qualify mask-cache retention performance.
            require(metrics.submission_count >= 1U && metrics.submission_count <= (tiled ? 2U : 1U),
                "MIL PathJoin exceeded its bounded mask dependency graph");
            return pixels;
        }, require);
    progpu::native::direct2d::tests::verify_clipped_miter_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header) {
            return render_scene(gpu, reference ? prepared_reference_engine : engine, nullptr,
                1U, 1U, 1U, stream, header.scene_id, header.generation);
        }, require);
    progpu::native::direct2d::tests::verify_hairline_dpi_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header, float dpi) {
            return render_scene(gpu, reference ? prepared_reference_engine : engine, nullptr,
                4U, 4U, 1U, stream, header.scene_id, header.generation, nullptr, dpi);
        }, require);
    progpu::native::direct2d::tests::verify_source_coverage_frames(
        [&](const auto& stream, const progpu_native_scene_header& header, float dpi,
            const progpu_native_scene_presentation& presentation, progpu_native_status expected) {
            return render_scene(gpu, engine, nullptr, 1U, header.command_count, 1U,
                stream, header.scene_id, header.generation, nullptr, dpi, &presentation, expected);
        }, require);
    progpu::native::direct2d::tests::verify_prepared_glyph_coverage_pixels(
        [&](const auto& stream, const progpu_native_scene_header& header) {
            return render_scene(gpu, engine, nullptr, 1U, header.command_count, 1U,
                stream, header.scene_id, header.generation);
        }, require, [&] {
            return diagnose_mask_precision(gpu, 112867.0F / 113984.0F);
        });
    progpu::native::direct2d::tests::verify_filled_path_projection_pixels(
        [&](const auto& stream, const progpu_native_scene_header& header, float dpi,
            const progpu_native_scene_presentation& presentation) {
            return render_scene(gpu, engine, nullptr, 1U, header.command_count, 1U,
                stream, header.scene_id, header.generation, nullptr, dpi, &presentation);
        }, require);
    progpu::native::direct2d::tests::verify_original_path_glyph_pixels(
        [&](const auto& stream, const progpu_native_scene_header& header, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, engine, nullptr, 1U, header.command_count, 1U,
                stream, header.scene_id, header.generation, &metrics);
        }, require);
    bool original_glyph_pixels_match = true;
    const auto require_original_glyph = [&](bool condition, const char* message) {
        if (std::strcmp(message, "prepared glyph matches every original Microsoft DrawGlyphRun pixel") == 0) {
            original_glyph_pixels_match = original_glyph_pixels_match && condition;
            return; // Report the complete original corpus, then fail below.
        }
        require(condition, message);
    };
    progpu::native::direct2d::tests::verify_prepared_glyph_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, reference ? prepared_reference_engine : engine, nullptr,
                draws, header.command_count, 1U, stream, header.scene_id, header.generation, &metrics);
        }, require_original_glyph, diagnose_mask_precision(gpu, 112867.0F / 113984.0F));
    progpu::native::direct2d::tests::verify_variable_glyph_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, reference ? prepared_reference_engine : engine, nullptr,
                draws, header.command_count, 1U, stream, header.scene_id, header.generation, &metrics);
        }, require_original_glyph);
    progpu::native::direct2d::tests::verify_cff_glyph_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, reference ? prepared_reference_engine : engine, nullptr,
                draws, header.command_count, 1U, stream, header.scene_id, header.generation, &metrics);
        }, require_original_glyph);
    progpu::native::direct2d::tests::verify_sideways_glyph_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, reference ? prepared_reference_engine : engine, nullptr,
                draws, header.command_count, 1U, stream, header.scene_id, header.generation, &metrics);
        }, require_original_glyph);
    progpu::native::direct2d::tests::verify_variable_sideways_glyph_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, reference ? prepared_reference_engine : engine, nullptr,
                draws, header.command_count, 1U, stream, header.scene_id, header.generation, &metrics);
        }, require_original_glyph);
    progpu::native::direct2d::tests::verify_cff_contour_origin_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, reference ? prepared_reference_engine : engine, nullptr,
                draws, header.command_count, 1U, stream, header.scene_id, header.generation, &metrics);
        }, require_original_glyph);
    require(original_glyph_pixels_match, "complete original Microsoft glyph corpus must match every pixel");
    progpu_native_engine_destroy(prepared_reference_engine);
    phase("per-axis picture pixels passed");
    auto* shader_reference_engine = create_engine(gpu);
    progpu::native::tests::verify_original_shader_effect_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation,
            progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
            auto* selected = reference ? shader_reference_engine : engine;
            auto pixels = render_scene(gpu, selected, nullptr, 1U, 3U, 1U,
                stream, 0x9493U, generation, &metrics);
            require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                "original shader layer metrics unavailable");
            return pixels;
        }, require);
    {
        progpu_native_pipeline_record_info shader_ref_info{};
        shader_ref_info.struct_size = sizeof(shader_ref_info);
        require(progpu_native_engine_get_pipeline_record_info(shader_reference_engine, &shader_ref_info) ==
                PROGPU_NATIVE_STATUS_SUCCESS &&
            shader_ref_info.reused_pipelines > 0U && shader_ref_info.key_mismatches == 0U,
            "sibling engine on the same device did not reuse shared WPF shader-effect pipelines");
    }
    progpu_native_engine_destroy(shader_reference_engine);
    phase("original bytecode shader effects passed");
    {
    auto* sampler_reference_engine = create_engine(gpu);
    // Lazy policy pairs retain one owner across source revisions, without
    // disturbing the existing default engine/counters for cases 0–12.
    std::array<std::array<progpu_native_engine*, 2U>, 2U> sampler_engines{};
    std::array<progpu_native_engine*, 2U> capture_engines{};
    const auto sampler_engine = [&](bool four_load, bool reference) {
        auto*& selected = sampler_engines[four_load ? 1U : 0U][reference ? 1U : 0U];
        if (!selected) selected = create_engine(gpu, true,
            four_load ? sampler_engine_policy::four_load : sampler_engine_policy::native);
        return selected;
    };
    const progpu::native::tests::sampler_reference_api reference_api{
#define PROGPU_LOAD_SAMPLER_PROC(name) wgpu##name,
        PROGPU_SAMPLER_REFERENCE_PROCS(PROGPU_LOAD_SAMPLER_PROC)
#undef PROGPU_LOAD_SAMPLER_PROC
    };
    progpu::native::tests::shader_sampler_gpu_reference raw_sampler(reference_api, gpu.device, gpu.queue);
    const auto sampler_readback = [&](WGPUBuffer buffer, std::size_t size) {
        map_request mapped{};
        wgpuBufferMapAsync(buffer, WGPUMapMode_Read, 0U, size, on_buffer_mapped, &mapped);
        wait_for_gpu_callback(gpu.device, mapped, "sampler reference readback mapping timed out");
        require(mapped.status == WGPUBufferMapAsyncStatus_Success,
            "sampler reference readback mapping failed");
        const auto* bytes = static_cast<const std::uint8_t*>(wgpuBufferGetConstMappedRange(buffer, 0U, size));
        require(bytes != nullptr, "sampler reference readback range unavailable");
        std::vector<std::uint8_t> result(bytes, bytes + size);
        wgpuBufferUnmap(buffer);
        return result;
    };
    progpu::native::tests::verify_original_shader_sampler_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions,
            std::uint32_t commands, std::uint32_t target_extent,
            progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics, bool four_load) {
            auto* selected = generation >= 14U ? sampler_engine(four_load, reference)
                : reference ? sampler_reference_engine : engine;
            auto pixels = render_scene(gpu, selected, nullptr, 1U, commands, submissions,
                stream, 0x9494U, generation, &metrics, 1.0F, nullptr,
                PROGPU_NATIVE_STATUS_SUCCESS, false, target_extent);
            require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                "owned sampler layer metrics unavailable");
            return pixels;
        }, require, [&](bool four_load, const auto& stream, const progpu_native_scene_header& header,
            const progpu_native_scene_picture_image& picture) {
            auto*& capture_engine = capture_engines[four_load ? 1U : 0U];
            if (!capture_engine) capture_engine = create_engine(gpu, true,
                four_load ? sampler_engine_policy::four_load : sampler_engine_policy::native);
            std::array<std::vector<std::uint8_t>, 2U> pixels;
            for (auto& replay : pixels)
                replay = raw_sampler.capture([&](WGPUTextureView target_view) {
                    progpu::native::tests::replay_original_shader_sampler_capture(capture_engine,
                        reinterpret_cast<std::uintptr_t>(target_view), stream, header, picture, require);
                }, sampler_readback, require);
            return pixels;
        }, [&](std::uint32_t variant) { return raw_sampler.render(variant, sampler_readback, require); });
    for (auto& policy : sampler_engines)
        for (auto* selected : policy) if (selected) progpu_native_engine_destroy(selected);
    for (auto* selected : capture_engines) if (selected) progpu_native_engine_destroy(selected);
    progpu_native_engine_destroy(sampler_reference_engine);
    }
    phase("original ImageBrush shader samplers passed");
    {
        std::array<std::array<progpu_native_engine*, 2U>, 2U> animation_engines{};
        const auto render_animated_sampler = [&](bool absolute, bool reference, const auto& stream,
                const progpu_native_scene_header& header, std::uint64_t submissions,
                progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
                auto*& selected = animation_engines[absolute ? 1U : 0U][reference ? 1U : 0U];
                if (!selected) selected = create_engine(gpu);
                auto pixels = render_scene(gpu, selected, nullptr, 1U, 5U, submissions,
                    stream, header.scene_id, header.generation, &metrics);
                require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                    "animated sampler layer metrics unavailable");
                return pixels;
            };
        progpu::native::tests::verify_shader_sampler_animation_pixels(render_animated_sampler,require);
        progpu::native::tests::verify_sampler_transform_animation_pixels(render_animated_sampler,require);
        progpu::native::tests::verify_shader_drawing_image_pixels(render_animated_sampler,require);
        progpu::native::tests::verify_shader_visual_brush_pixels(render_animated_sampler,require);
        if (!animation_engines[0][0]) animation_engines[0][0]=create_engine(gpu);
        const auto cache_limits=progpu::native::tests::read_owned_cache_raster_limits(animation_engines[0][0],require);
        progpu::native::tests::verify_shader_bitmap_cache_pixels(render_animated_sampler,require,cache_limits);
        for (auto& family : animation_engines)
            for (auto* selected : family) if (selected) progpu_native_engine_destroy(selected);
    }
    phase("original animated ImageBrush shader samplers passed");
    {
        std::array<std::array<progpu_native_engine*, 2U>, 2U> drawing_engines{};
        progpu::native::tests::verify_ordinary_drawing_image_brush_pixels(
            [&](bool explicit_bounds, bool reference, const auto& stream,
                const progpu_native_scene_header& header, progpu_native_scene_frame_metrics& frame) {
                auto*& selected = drawing_engines[explicit_bounds ? 1U : 0U][reference ? 1U : 0U];
                if (!selected) selected = create_engine(gpu);
                return render_scene(gpu, selected, nullptr, 2U, 10U, 1U,
                    stream, header.scene_id, header.generation, &frame);
            }, require);
        for (auto& family : drawing_engines)
            for (auto* selected : family) if (selected) progpu_native_engine_destroy(selected);
    }
    auto* scoped_copy_reference_engine = create_engine(gpu);
    progpu::native::direct2d::tests::verify_scoped_memory_copy_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions) {
            return render_scene(gpu, reference ? scoped_copy_reference_engine : engine, nullptr,
                1U, 1U, submissions, stream, 0x95A3U, generation);
        }, require);
    progpu::native::direct2d::tests::verify_scoped_source_copy_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions) {
            return render_scene(gpu, reference ? scoped_copy_reference_engine : engine, nullptr,
                1U, 1U, submissions, stream, 0x95B3U, generation);
        }, require);
    progpu_native_engine_destroy(scoped_copy_reference_engine);
    phase("scoped bitmap memory copies passed");
    {
        auto* clear_engine = create_engine(gpu);
        verify_explicit_target_storage_clear(gpu, clear_engine);
        progpu_native_engine_destroy(clear_engine);
    }
    phase("explicit target-storage Clear passed");
    auto* derivative_reference_engine = create_engine(gpu);
    progpu::native::tests::verify_original_shader_derivative_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation,
            const progpu::native::tests::shader_derivative_frame_case& test,
            progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
            auto* selected = reference ? derivative_reference_engine : engine;
            const progpu_native_scene_presentation presentation{
                sizeof(presentation), test.viewport_x, 0U, 64U - test.viewport_x, 64U, test.dpi, test.dpi, 0U};
            auto pixels = render_scene(gpu, selected, nullptr, 1U, 3U, 1U,
                stream, 0x9495U, generation, &metrics, test.dpi, test.mapped ? &presentation : nullptr, test.expected);
            if (test.expected == PROGPU_NATIVE_STATUS_SUCCESS)
                require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                    "derivative layer metrics unavailable");
            return pixels;
        }, require);
    progpu_native_engine_destroy(derivative_reference_engine);
    phase("original shader UV derivative registers passed");
    auto* padding_reference_engine = create_engine(gpu);
    progpu::native::tests::verify_original_shader_padding_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation,
            const progpu::native::tests::shader_padding_case& test, std::uint32_t commands,
            std::uint32_t submissions, progpu_native_layer_metrics& layers,
            progpu_native_scene_frame_metrics& metrics) {
            auto* selected = reference ? padding_reference_engine : engine;
            auto pixels = render_scene(gpu, selected, nullptr, 1U, commands, submissions,
                stream, 0x9496U, generation, &metrics, test.dpi, nullptr, test.expected);
            if (test.expected == PROGPU_NATIVE_STATUS_SUCCESS)
                require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                    "padding effect layer metrics unavailable");
            return pixels;
        }, require);
    progpu::native::tests::verify_original_shader_local_frame_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            const progpu::native::tests::shader_local_case& test, std::uint32_t submissions,
            progpu_native_status expected_status, progpu_native_layer_metrics& layers,
            progpu_native_scene_frame_metrics& metrics) {
            auto* selected = reference ? padding_reference_engine : engine;
            auto pixels = render_scene(gpu, selected, nullptr, 1U, header.command_count, submissions,
                stream, header.scene_id, header.generation, &metrics, test.dpi, nullptr, expected_status,
                false, 96U, nullptr, 64U);
            if (expected_status == PROGPU_NATIVE_STATUS_SUCCESS)
                require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                    "local-frame effect layer metrics unavailable");
            return pixels;
        }, require);
    progpu::native::tests::verify_original_shader_final_samples(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            const progpu::native::tests::shader_local_case& test, std::uint32_t submissions,
            progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
            auto* selected = reference ? padding_reference_engine : engine;
            auto pixels = render_scene(gpu, selected, nullptr, 0U, header.command_count, submissions,
                stream, header.scene_id, header.generation, &metrics, test.dpi, nullptr,
                PROGPU_NATIVE_STATUS_SUCCESS, false, 128U, nullptr, 64U);
            require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                "final-sample effect metrics unavailable");
            return pixels;
        }, require);
    progpu::native::tests::verify_shader_affine_frames(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t submissions, progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
            auto* selected = reference ? padding_reference_engine : engine;
            auto pixels = render_scene(gpu, selected, nullptr, 0U, header.command_count, submissions,
                stream, header.scene_id, header.generation, &metrics, 1.0F, nullptr,
                PROGPU_NATIVE_STATUS_SUCCESS, false, 128U, nullptr, 64U);
            require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                "affine shader metrics unavailable");
            return pixels;
        }, require);
    progpu::native::tests::verify_shader_source_transform_frames(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t submissions, progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
            auto* selected = reference ? padding_reference_engine : engine;
            auto pixels = render_scene(gpu, selected, nullptr, 0U, header.command_count, submissions,
                stream, header.scene_id, header.generation, &metrics, 1.0F, nullptr,
                PROGPU_NATIVE_STATUS_SUCCESS, false, 128U, nullptr, 64U);
            require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                "typed transform shader metrics unavailable");
            return pixels;
        }, require);
    progpu::native::tests::verify_shader_source_masks(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            float dpi, bool baseline, std::uint32_t submissions, progpu_native_layer_metrics& layers,
            progpu_native_scene_frame_metrics& metrics, progpu_native_status expected) {
            auto* selected = reference ? padding_reference_engine : engine;
            auto pixels = render_scene(gpu, selected, nullptr, baseline ? 1U : 0U, header.command_count, submissions,
                stream, header.scene_id, header.generation, &metrics, dpi, nullptr, expected, false, 128U, nullptr, 64U);
            if (expected == PROGPU_NATIVE_STATUS_SUCCESS)
                require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                    "source mask layer metrics unavailable");
            return pixels;
        }, require);
    progpu::native::tests::verify_shader_input_opacity(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            float dpi, bool baseline, std::uint32_t submissions, progpu_native_layer_metrics& layers,
            progpu_native_scene_frame_metrics& metrics) {
            auto* selected = reference ? padding_reference_engine : engine;
            auto pixels = render_scene(gpu, selected, nullptr, baseline ? 1U : 0U, header.command_count, submissions,
                stream, header.scene_id, header.generation, &metrics, dpi, nullptr,
                PROGPU_NATIVE_STATUS_SUCCESS, false, 128U, nullptr, 64U);
            require(progpu_native_engine_get_layer_metrics(selected, &layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                "input opacity layer metrics unavailable");
            return pixels;
        }, require);
    progpu_native_engine_destroy(padding_reference_engine);
    phase("original shader padded captures passed");
    verify_sampled_source_opacity(gpu);
    phase("original sampled source opacity captures passed");
    verify_explicit_rgb_glyphs(gpu);
    phase("explicit RGB retained scene compute/fragment pixels passed");
    auto* glyph_reference_engine = create_engine(gpu);
    progpu::native::tests::verify_semantic_glyph_sharing(
        [&](bool reference, const auto& stream, std::uint64_t generation,
            float dpi, progpu_native_scene_frame_metrics& metrics) {
            return render_scene(gpu, reference ? glyph_reference_engine : engine,
                nullptr, 4U, 6U, 1U, stream, reference ? 0x9472U : 0x9471U,
                generation, &metrics, dpi);
        }, require);
    progpu_native_engine_destroy(glyph_reference_engine);
    phase("semantic glyph sharing passed");
#if defined(PROGPU_NATIVE_FONT_HINTING)
    std::array<progpu_native_engine*, 2U> hinted_engines{create_engine(gpu), create_engine(gpu)};
    progpu::native::tests::verify_hinted_glyph_rendering(
        [&](bool reference, float, auto draw) {
            return render_hinted_glyphs(gpu, hinted_engines[reference ? 1U : 0U], draw);
        }, require);
    for (auto* hinted_engine : hinted_engines) progpu_native_engine_destroy(hinted_engine);
    phase("retained hinted generation real GPU consumer passed");
    hinted_engines = {create_engine(gpu), create_engine(gpu)};
    progpu::native::tests::verify_hinted_paragraph_glyph_rendering(
        [&](bool reference, float, auto draw) {
            return render_hinted_glyphs(gpu, hinted_engines[reference ? 1U : 0U], draw);
        }, require);
    for (auto* hinted_engine : hinted_engines) progpu_native_engine_destroy(hinted_engine);
    phase("retained hinted paragraph real GPU consumer passed");
#endif
    phase("record Direct2D");
    verify_incremental_picture_backing(gpu, engine);
    verify_compatible_bitmap_uploads(gpu, engine);
    verify_formatted_scene_copies(gpu, engine);
    verify_owned_bitmap_scene_copies(gpu, engine);
    verify_full_target_clear(gpu, engine);
    progpu::native::direct2d::tests::verify_antialiased_clear(
        [&](d2d::scene_render_target_native* target, const auto& value) {
            namespace fixture = progpu::native::direct2d::tests;
            progpu_native_scene_frame_metrics metrics{};
            metrics.struct_size = sizeof(metrics);
            auto pixels = render_scene(gpu, engine, target, 3U + fixture::aa_clear_count(value),
                fixture::aa_clear_wire_count(value), 1U, {}, 9011U, 1U, &metrics);
            if (metrics.draw_call_count != fixture::aa_clear_draw_calls(value) ||
                metrics.uniform_upload_bytes < 16U * fixture::aa_clear_count(value))
                std::fprintf(stderr, "AA Clear metrics draws=%llu/%u uniforms=%llu/%u\n",
                    static_cast<unsigned long long>(metrics.draw_call_count), fixture::aa_clear_draw_calls(value),
                    static_cast<unsigned long long>(metrics.uniform_upload_bytes), 16U * fixture::aa_clear_count(value));
            require(metrics.draw_call_count == fixture::aa_clear_draw_calls(value) &&
                metrics.uniform_upload_bytes >= 16U * fixture::aa_clear_count(value),
                "AA Clear wgpu lost ordered draws or per-replay clear uniforms");
            return pixels;
        }, require);
    progpu::native::direct2d::tests::verify_transparent_layer_clear(
        [&](d2d::scene_render_target_native* target, std::uint32_t variant) {
            return render_scene(gpu, engine, target, 3U, (variant & 16U) != 0U ? 9U : 7U, 1U);
        }, require);
    progpu::native::direct2d::tests::verify_layer_background(
        [&](d2d::scene_render_target_native* target, bool cleared) {
            return render_scene(gpu, engine, target, cleared ? 3U : 2U, cleared ? 7U : 4U, 1U);
        }, require);
    progpu::native::direct2d::tests::verify_clipped_clear(
        [&](d2d::scene_render_target_native* target) { return render_scene(gpu, engine, target, 3U, 9U, 1U); }, require);
    portable_scene scene = record_scene();
    const std::vector<std::uint8_t> pixels = render_scene(
        gpu, engine, scene.scene_target.get());
    write_capture(argc == 2 && !full_software ? argv[1] : nullptr, pixels);
    verify_pixels(pixels);
    phase("Direct2D pixels passed; start stroke transforms");
    verify_stroke_transforms(gpu, engine, scene);
    phase("start MIL image brushes");
    verify_mil_image_brushes(gpu, engine);
    verify_mil_bitmap_cache_brushes(gpu, engine);
    verify_mil_shared_tile_pages(gpu, engine);
    phase("stroke transforms passed; start MIL geometry");
    std::vector<std::byte> mil_scene;
    require(progpu::native::tests::build_mil_visual_clip_fixture(mil_scene),
        "MIL visual geometry clip compilation failed");
    const auto mil_pixels = render_scene(gpu, engine, nullptr, 2U, 12U, 2U, mil_scene);
    const auto mil_pixel = [&mil_pixels](std::uint32_t x, std::uint32_t y,
                                       std::uint8_t red, std::uint8_t blue) {
        const std::size_t offset = (y * width + x) * 4U;
        return mil_pixels[offset] == red && mil_pixels[offset + 1U] == 0U &&
            mil_pixels[offset + 2U] == blue && mil_pixels[offset + 3U] == 255U;
    };
    require(mil_pixel(16U, 32U, 255U, 0U), "MIL first clipped sibling missing");
    require(mil_pixel(48U, 32U, 0U, 255U), "MIL sibling inherited wrong mask");
    require(mil_pixel(5U, 17U, 0U, 0U), "MIL ellipse clip broadened to bounds");
    require(mil_pixel(32U, 32U, 0U, 0U), "MIL sibling clip leaked");
    require(mil_pixel(58U, 32U, 0U, 0U), "MIL ancestor rounded clip leaked");
    require(mil_pixel(16U, 12U, 0U, 0U), "MIL nested render-data clip leaked");
    phase("MIL geometry passed; start effects");
    using progpu::native::tests::mil_clip_effect;
    for (const auto effect : {mil_clip_effect::zero_blur,
                             mil_clip_effect::blur,
                             mil_clip_effect::cached_blur,
                             mil_clip_effect::box_blur,
                             mil_clip_effect::shadow}) {
        std::fprintf(stderr, "Native GPU effect variant: %u\n",
            static_cast<unsigned>(effect));
        // Each independently compiled MIL channel has a distinct scene
        // identity; generation one must never replace different contents of
        // another generation-one scene or reuse its retained bitmap pixels.
        const std::uint64_t scene_id = 9011U + static_cast<std::uint64_t>(effect);
        require(progpu::native::tests::build_mil_visual_clip_fixture(
            mil_scene, effect, scene_id), "MIL effect geometry clip compilation failed");
        const auto effect_pixels = render_scene(gpu, engine, nullptr, 2U,
            effect == mil_clip_effect::cached_blur ? 24U : 16U,
            4U, mil_scene, scene_id);
        const auto component = [&effect_pixels](std::uint32_t x,
                                                std::uint32_t y,
                                                std::uint32_t channel) {
            return effect_pixels[(y * width + x) * 4U + channel];
        };
        std::fprintf(stderr, "MIL clip effect=%u edge=%u center=%u spread=%u\n",
            static_cast<unsigned>(effect),
            static_cast<unsigned>(component(7U, 32U, 0U)),
            static_cast<unsigned>(component(48U, 32U, 2U)),
            static_cast<unsigned>(component(16U, 12U, 0U)));
        // x=7 is outside the radius-six influence of the source's x=0
        // edge, but inside that of the visual ellipse's x=4 edge.
        require(component(7U, 32U, 0U) == 255U,
            "MIL effect source was prematurely clipped by its visual ellipse");
        require(component(48U, 32U, 2U) == 255U,
            "MIL effect sibling lost its independent clip frame");
        require(component(58U, 32U, 2U) == 0U &&
            component(58U, 32U, 1U) == 0U,
            "MIL effect output escaped its ancestor clip");
        require(component(32U, 32U, 0U) == 0U &&
            component(32U, 32U, 2U) == 0U &&
            component(32U, 32U, 1U) == 0U,
            "MIL effect output escaped its final ellipse clip");
        if (effect == mil_clip_effect::zero_blur) {
            require(effect_pixels == mil_pixels,
                "MIL zero-radius effect changed exact clip coverage");
        } else {
            const std::uint32_t spread_channel =
                effect == mil_clip_effect::shadow ? 1U : 0U;
            require(component(16U, 12U, spread_channel) > 0U &&
                component(16U, 12U, spread_channel) < 255U,
                "MIL nested content clip was incorrectly applied after blur");
        }
    }
    phase("MIL effects passed");
    using progpu::native::tests::mil_clip_cache_options;
    const std::array cache_cases{
        mil_clip_cache_options{.enabled = true},
        mil_clip_cache_options{.enabled = true, .gradient = true},
        mil_clip_cache_options{.enabled = true, .scale = 2.0},
        mil_clip_cache_options{.enabled = true, .gradient = true,
            .offset_x = 0.25, .offset_y = 0.25,
            .snaps = true, .guidelines = true},
        mil_clip_cache_options{.enabled = true, .nested = true}};
    for (std::size_t index = 0U; index < cache_cases.size(); ++index) {
        const auto& cache = cache_cases[index];
        const std::uint64_t scene_id = 9100U + index;
        std::fprintf(stderr, "Native GPU cache variant: %zu\n", index);
        progpu::native::tests::mil_clip_channel channel_owner;
        require(progpu::native::tests::build_mil_visual_clip_fixture(
            mil_scene, mil_clip_effect::none, scene_id, cache, &channel_owner),
            "MIL cached geometry clip compilation failed");
        const auto cached_pixels = render_scene(gpu, engine, nullptr, 2U,
            cache.nested ? 24U : 20U, cache.nested ? 5U : 4U,
            mil_scene, scene_id);
        const auto channel = [&cached_pixels](std::uint32_t x,
                                              std::uint32_t y,
                                              std::uint32_t component) {
            return cached_pixels[(y * width + x) * 4U + component];
        };
        std::fprintf(stderr, "MIL cache=%zu red=%u blue=%u\n", index,
            static_cast<unsigned>(channel(16U, 32U, 0U)),
            static_cast<unsigned>(channel(48U, 32U, 2U)));
        require(channel(32U, 32U, 0U) == 0U &&
                channel(32U, 32U, 2U) == 0U &&
                channel(58U, 32U, 2U) == 0U &&
                channel(5U, 17U, 0U) == 0U &&
                channel(16U, 12U, 0U) == 0U,
            "MIL cache geometry/content clip escaped or inherited a sibling mask");
        if (cache.gradient) {
            const int expected_red = cache.guidelines ? 64 : 66;
            require(std::abs(static_cast<int>(channel(16U, 32U, 0U)) -
                        expected_red) <= 1 &&
                    std::abs(static_cast<int>(channel(48U, 32U, 2U)) - 193) <= 1 &&
                    channel(8U, 32U, 0U) < channel(24U, 32U, 0U),
                "MIL cached gradient mask lost its world/guideline coordinates");
        } else {
            require(channel(16U, 32U, 0U) == 255U &&
                    channel(48U, 32U, 2U) == 255U,
                "MIL local cache lost clipped sibling contents");
            if (index == 0U) {
                require(cached_pixels == mil_pixels,
                    "MIL identity local cache changed exact clip coverage");
            }
        }
        const auto retained_pixels = render_scene(gpu, engine, nullptr, 2U,
            cache.nested ? 24U : 20U, 1U, mil_scene, scene_id);
        progpu_native_layer_metrics retained_metrics{};
        retained_metrics.struct_size = sizeof(retained_metrics);
        require(progpu_native_engine_get_layer_metrics(engine, &retained_metrics) ==
                PROGPU_NATIVE_STATUS_SUCCESS &&
                retained_metrics.content_pass_count == 0U,
            "MIL clipped bitmap cache rerasterized unchanged content");
        require(retained_pixels == cached_pixels,
            "MIL retained cache hit changed geometry/gradient clip pixels");
        if (index <= 1U) {
            require(progpu::native::tests::update_mil_visual_clip_fixture(
                channel_owner.get(), scene_id, 2U, mil_scene, 4.0),
                "MIL cache clip-only channel mutation failed");
            const auto reclipped = render_scene(gpu, engine, nullptr,
                2U, 20U, 4U, mil_scene, scene_id, 2U);
            require(progpu_native_engine_get_layer_metrics(engine, &retained_metrics) ==
                    PROGPU_NATIVE_STATUS_SUCCESS &&
                    retained_metrics.content_pass_count == 0U,
                "MIL clip-only mutation rerasterized retained cache content");
            require(cached_pixels[(32U * width + 8U) * 4U] > 0U &&
                    reclipped[(32U * width + 8U) * 4U] == 0U &&
                    reclipped[(32U * width + 16U) * 4U] ==
                        cached_pixels[(32U * width + 16U) * 4U] &&
                    reclipped[(32U * width + 48U) * 4U + 2U] ==
                        cached_pixels[(32U * width + 48U) * 4U + 2U],
                "MIL clip-only mutation reused stale mask pixels or changed cached source");
        }
    }
    phase("MIL cache clips passed");
    for (const auto effect : {mil_clip_effect::blur, mil_clip_effect::cached_blur}) {
        const mil_clip_cache_options cache{.nested = true, .root_scale = 2.0};
        const std::uint64_t scene_id = 9200U + static_cast<std::uint64_t>(effect);
        require(progpu::native::tests::build_mil_visual_clip_fixture(
            mil_scene, effect, scene_id, cache),
            "MIL effect inside oversized cache compilation failed");
        const auto nested_pixels = render_scene(gpu, engine, nullptr, 2U,
            effect == mil_clip_effect::cached_blur ? 28U : 20U,
            5U, mil_scene, scene_id);
        require(nested_pixels[(32U * width + 16U) * 4U] == 255U &&
                nested_pixels[(32U * width + 48U) * 4U + 2U] == 255U,
            "MIL nested effect was truncated to the root presentation extent");
        require(nested_pixels[(32U * width + 58U) * 4U + 2U] == 0U &&
                nested_pixels[(32U * width + 32U) * 4U] == 0U &&
                nested_pixels[(32U * width + 32U) * 4U + 2U] == 0U,
            "MIL nested effect escaped its output geometry clips");
    }
    phase("MIL oversized cache effects passed");
    verify_masked_advanced_blend_nonzero_origin(gpu, engine);
    phase("Masked advanced-blend non-zero origin clips passed");
    verify_mil_viewport_clips(gpu, engine);
    phase("MIL Viewport3D geometry clips passed");
    // Every pipeline the suite made on this engine went through its key: no
    // key named two different pipelines.
    progpu_native_pipeline_record_info suite_record{};
    suite_record.struct_size = sizeof(suite_record);
    require(progpu_native_engine_get_pipeline_record_info(engine, &suite_record) == PROGPU_NATIVE_STATUS_SUCCESS &&
        suite_record.used_keys != 0U && suite_record.key_mismatches == 0U,
        "a pipeline key of the suite named two different pipelines");
    std::fprintf(stderr, "Pipeline keys of the suite engine: used=%llu reused=%llu\n",
        static_cast<unsigned long long>(suite_record.used_keys),
        static_cast<unsigned long long>(suite_record.reused_pipelines));
    const char* adapter_name = gpu.properties.name == nullptr
        ? "unknown"
        : gpu.properties.name;
    std::printf(
        "Portable Direct2D WebGPU passed: backend=%s adapter=%s "
        "draws=17 submissions=4 bytes=%zu\n",
        backend_name(gpu.properties.backendType),
        adapter_name,
        pixels.size());
    scene = {};
    progpu_native_engine_destroy(engine);
    release_gpu(gpu);
    return EXIT_SUCCESS;
}
