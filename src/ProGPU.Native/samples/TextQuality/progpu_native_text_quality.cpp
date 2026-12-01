// Text quality gate: renders a fixed text corpus through the retained scene
// path (shaping, outline decoding, semantic_scene_builder, engine render) to
// PNG images with a manifest. Two output directories are compared with
// eng/native-text-quality.py. See docs/native/text-quality-gate.md.
//
// The same source builds against older releases: features a release lacks are
// switched off by the TQ_HAS_* definitions the script derives from its headers.
//
//   progpu_native_text_quality --fonts <repository root> --out <directory>
//       [--filter <substring>[,<substring>...]] [--no-shared] [--list]

#include "progpu_native.h"
#include "progpu_native_scene_builder.hpp"
#include "progpu_native_text.hpp"

#include <wgpu.h>
#include <zlib.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <functional>
#include <iostream>
#include <map>
#include <memory>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <thread>
#include <unordered_map>
#include <vector>

#ifndef TQ_HAS_GROUPS
#define TQ_HAS_GROUPS 0
#endif
#ifndef TQ_HAS_GROUPS_BEFORE_ROOT
#define TQ_HAS_GROUPS_BEFORE_ROOT 0
#endif
#ifndef TQ_HAS_GLYPH_KEYS
#define TQ_HAS_GLYPH_KEYS 0
#endif
#ifndef TQ_HAS_RGB_FIR5
#define TQ_HAS_RGB_FIR5 0
#endif
#ifndef TQ_HAS_TRANSFER_EXPONENT
#define TQ_HAS_TRANSFER_EXPONENT 0
#endif

namespace {

namespace fs = std::filesystem;
namespace text = progpu::native::text;
using progpu::native::semantic_scene_builder;

// ---------------------------------------------------------------------------
// WebGPU device, engine and readback

struct device_request {
    WGPUDevice device = nullptr;
    std::atomic_bool complete{false};
};

struct map_request {
    WGPUBufferMapAsyncStatus status = WGPUBufferMapAsyncStatus_Unknown;
    std::atomic_bool complete{false};
};

void on_device_requested(WGPURequestDeviceStatus status, WGPUDevice device,
    const char* message, void* userdata) {
    auto& request = *static_cast<device_request*>(userdata);
    if (status == WGPURequestDeviceStatus_Success) {
        request.device = device;
    } else {
        std::cerr << "WebGPU device request failed: " << (message ? message : "unknown") << '\n';
    }
    request.complete.store(true, std::memory_order_release);
}

void on_uncaptured_error(WGPUErrorType, const char* message, void*) {
    std::cerr << "WebGPU validation error: " << (message ? message : "unknown") << '\n';
}

void on_buffer_mapped(WGPUBufferMapAsyncStatus status, void* userdata) {
    auto& request = *static_cast<map_request*>(userdata);
    request.status = status;
    request.complete.store(true, std::memory_order_release);
}

WGPUInstanceBackendFlags platform_backends() {
#if defined(__APPLE__)
    return WGPUInstanceBackend_Metal;
#elif defined(_WIN32)
    return WGPUInstanceBackend_DX12;
#else
    return WGPUInstanceBackend_Vulkan;
#endif
}

struct gpu_context {
    WGPUInstance instance = nullptr;
    WGPUAdapter adapter = nullptr;
    WGPUDevice device = nullptr;
    WGPUQueue queue = nullptr;
    std::string adapter_name;

    ~gpu_context() {
        if (queue) wgpuQueueRelease(queue);
        if (device) wgpuDeviceRelease(device);
        if (adapter) wgpuAdapterRelease(adapter);
        if (instance) wgpuInstanceRelease(instance);
    }
};

bool create_gpu(gpu_context& gpu) {
    WGPUInstanceExtras extras{};
    extras.chain.sType = static_cast<WGPUSType>(WGPUSType_InstanceExtras);
    extras.backends = platform_backends();
    WGPUInstanceDescriptor instance_descriptor{};
    instance_descriptor.nextInChain = &extras.chain;
    gpu.instance = wgpuCreateInstance(&instance_descriptor);
    if (gpu.instance == nullptr) return false;
    WGPUInstanceEnumerateAdapterOptions options{};
    options.backends = platform_backends();
    const std::size_t count = wgpuInstanceEnumerateAdapters(gpu.instance, &options, nullptr);
    if (count == 0U) return false;
    std::vector<WGPUAdapter> adapters(count);
    const std::size_t written = wgpuInstanceEnumerateAdapters(gpu.instance, &options, adapters.data());
    if (written == 0U || adapters[0] == nullptr) return false;
    gpu.adapter = adapters[0];
    for (std::size_t index = 1U; index < written; ++index) {
        if (adapters[index]) wgpuAdapterRelease(adapters[index]);
    }
    WGPUAdapterProperties properties{};
    wgpuAdapterGetProperties(gpu.adapter, &properties);
    gpu.adapter_name = properties.name ? properties.name : "unknown";
    WGPUDeviceDescriptor descriptor{};
    descriptor.label = "ProGPU text quality device";
    device_request request{};
    wgpuAdapterRequestDevice(gpu.adapter, &descriptor, on_device_requested, &request);
    if (!request.complete.load(std::memory_order_acquire) || request.device == nullptr) return false;
    gpu.device = request.device;
    wgpuDeviceSetUncapturedErrorCallback(gpu.device, on_uncaptured_error, nullptr);
    gpu.queue = wgpuDeviceGetQueue(gpu.device);
    return gpu.queue != nullptr;
}

progpu_native_engine* create_engine(const gpu_context& gpu, std::uint64_t flags) {
    progpu_native_engine_options options{};
    options.struct_size = sizeof(options);
    options.abi_version = PROGPU_NATIVE_ABI_VERSION;
    options.backend_abi = PROGPU_NATIVE_BACKEND_ABI_WGPU_NATIVE_2024_05;
    options.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM;
    options.device = reinterpret_cast<std::uintptr_t>(gpu.device);
    options.queue = reinterpret_cast<std::uintptr_t>(gpu.queue);
    options.flags = flags;
    progpu_native_engine* engine = nullptr;
    if (progpu_native_engine_create(&options, &engine) != PROGPU_NATIVE_STATUS_SUCCESS) return nullptr;
    return engine;
}

std::string engine_error(progpu_native_engine* engine) {
    std::array<char, 1024U> error{};
    progpu_native_engine_get_last_error(engine, error.data(), error.size());
    return error.data();
}

struct render_target {
    const gpu_context* gpu = nullptr;
    WGPUTexture texture = nullptr;
    WGPUTextureView view = nullptr;
    std::uint32_t width = 0U;
    std::uint32_t height = 0U;

    render_target(const gpu_context& context, std::uint32_t w, std::uint32_t h) : gpu(&context), width(w), height(h) {
        WGPUTextureDescriptor descriptor{};
        descriptor.label = "ProGPU text quality target";
        descriptor.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
        descriptor.dimension = WGPUTextureDimension_2D;
        descriptor.size = {w, h, 1U};
        descriptor.format = WGPUTextureFormat_RGBA8Unorm;
        descriptor.mipLevelCount = 1U;
        descriptor.sampleCount = 1U;
        texture = wgpuDeviceCreateTexture(context.device, &descriptor);
        view = texture ? wgpuTextureCreateView(texture, nullptr) : nullptr;
    }
    ~render_target() {
        if (view) wgpuTextureViewRelease(view);
        if (texture) {
            wgpuTextureDestroy(texture);
            wgpuTextureRelease(texture);
        }
    }
    render_target(const render_target&) = delete;
    render_target& operator=(const render_target&) = delete;

    bool read(std::vector<std::uint8_t>& pixels) const {
        const std::uint32_t row_bytes = (width * 4U + 255U) & ~255U;
        const std::uint64_t size = static_cast<std::uint64_t>(row_bytes) * height;
        WGPUBufferDescriptor descriptor{};
        descriptor.label = "ProGPU text quality readback";
        descriptor.usage = WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead;
        descriptor.size = size;
        WGPUBuffer buffer = wgpuDeviceCreateBuffer(gpu->device, &descriptor);
        WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(gpu->device, nullptr);
        WGPUImageCopyTexture source{};
        source.texture = texture;
        source.aspect = WGPUTextureAspect_All;
        WGPUImageCopyBuffer destination{};
        destination.buffer = buffer;
        destination.layout.bytesPerRow = row_bytes;
        destination.layout.rowsPerImage = height;
        const WGPUExtent3D extent{width, height, 1U};
        wgpuCommandEncoderCopyTextureToBuffer(encoder, &source, &destination, &extent);
        WGPUCommandBuffer commands = wgpuCommandEncoderFinish(encoder, nullptr);
        wgpuQueueSubmit(gpu->queue, 1U, &commands);
        wgpuCommandBufferRelease(commands);
        wgpuCommandEncoderRelease(encoder);
        map_request mapped{};
        wgpuBufferMapAsync(buffer, WGPUMapMode_Read, 0U, size, on_buffer_mapped, &mapped);
        const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(60);
        while (!mapped.complete.load(std::memory_order_acquire)) {
            (void)wgpuDevicePoll(gpu->device, false, nullptr);
            if (std::chrono::steady_clock::now() >= deadline) break;
            std::this_thread::sleep_for(std::chrono::microseconds(200));
        }
        bool ok = false;
        if (mapped.complete && mapped.status == WGPUBufferMapAsyncStatus_Success) {
            const auto* data = static_cast<const std::uint8_t*>(wgpuBufferGetConstMappedRange(buffer, 0U, size));
            if (data) {
                pixels.resize(static_cast<std::size_t>(width) * height * 4U);
                for (std::uint32_t y = 0U; y < height; ++y) {
                    std::memcpy(pixels.data() + static_cast<std::size_t>(y) * width * 4U,
                        data + static_cast<std::size_t>(y) * row_bytes, width * 4U);
                }
                ok = true;
            }
            wgpuBufferUnmap(buffer);
        }
        wgpuBufferDestroy(buffer);
        wgpuBufferRelease(buffer);
        return ok;
    }
};

// ---------------------------------------------------------------------------
// PNG output (RGBA8, filter 0, zlib)

void put_u32(std::vector<std::uint8_t>& out, std::uint32_t value) {
    out.push_back(static_cast<std::uint8_t>(value >> 24U));
    out.push_back(static_cast<std::uint8_t>(value >> 16U));
    out.push_back(static_cast<std::uint8_t>(value >> 8U));
    out.push_back(static_cast<std::uint8_t>(value));
}

void put_chunk(std::vector<std::uint8_t>& out, const char* type, const std::vector<std::uint8_t>& data) {
    put_u32(out, static_cast<std::uint32_t>(data.size()));
    const std::size_t start = out.size();
    out.insert(out.end(), type, type + 4);
    out.insert(out.end(), data.begin(), data.end());
    const auto crc = crc32(0L, out.data() + start, static_cast<uInt>(out.size() - start));
    put_u32(out, static_cast<std::uint32_t>(crc));
}

bool write_png(const fs::path& path, const std::vector<std::uint8_t>& rgba, std::uint32_t width, std::uint32_t height) {
    std::vector<std::uint8_t> raw;
    raw.reserve(static_cast<std::size_t>(width * 4U + 1U) * height);
    for (std::uint32_t y = 0U; y < height; ++y) {
        raw.push_back(0U);
        const auto* row = rgba.data() + static_cast<std::size_t>(y) * width * 4U;
        raw.insert(raw.end(), row, row + width * 4U);
    }
    uLongf compressed_size = compressBound(static_cast<uLong>(raw.size()));
    std::vector<std::uint8_t> compressed(compressed_size);
    if (compress2(compressed.data(), &compressed_size, raw.data(), static_cast<uLong>(raw.size()), 6) != Z_OK) {
        return false;
    }
    compressed.resize(compressed_size);
    std::vector<std::uint8_t> out{0x89U, 'P', 'N', 'G', 0x0DU, 0x0AU, 0x1AU, 0x0AU};
    std::vector<std::uint8_t> header;
    put_u32(header, width);
    put_u32(header, height);
    header.insert(header.end(), {8U, 6U, 0U, 0U, 0U});
    put_chunk(out, "IHDR", header);
    put_chunk(out, "IDAT", compressed);
    put_chunk(out, "IEND", {});
    fs::create_directories(path.parent_path());
    std::ofstream file(path, std::ios::binary | std::ios::trunc);
    file.write(reinterpret_cast<const char*>(out.data()), static_cast<std::streamsize>(out.size()));
    return file.good();
}

std::uint64_t fnv1a(const std::vector<std::uint8_t>& bytes) {
    std::uint64_t hash = 0xCBF29CE484222325ULL;
    for (const std::uint8_t value : bytes) hash = (hash ^ value) * 0x100000001B3ULL;
    return hash;
}

// ---------------------------------------------------------------------------
// Fonts, shaping and outlines

constexpr std::uint32_t tag(char a, char b, char c, char d) {
    return text::open_type_tag::from_chars(a, b, c, d).value;
}

struct font_face {
    std::string id;
    std::vector<std::byte> bytes;
    text::sfnt_font_view view{};
    std::uint16_t units_per_em = 0U;
    std::uint16_t glyph_count = 0U;
};

bool load_font(const fs::path& path, const std::string& id, font_face& face) {
    std::ifstream file(path, std::ios::binary);
    if (!file) {
        std::cerr << "missing font " << path << '\n';
        return false;
    }
    std::vector<char> data((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
    face.id = id;
    face.bytes.resize(data.size());
    std::memcpy(face.bytes.data(), data.data(), data.size());
    text::sfnt_header_metrics header{};
    if (!text::sfnt_font_view::try_create(face.bytes, 0U, face.view) ||
        !face.view.try_get_header_metrics(header) || header.units_per_em == 0U ||
        !face.view.try_get_glyph_count(face.glyph_count)) {
        std::cerr << "unreadable font " << path << '\n';
        return false;
    }
    face.units_per_em = header.units_per_em;
    return true;
}

// Normalized coordinates for one named instance: each axis at its default,
// with the listed axes set to user values.
std::vector<std::int16_t> instance_coordinates(const font_face& face,
    std::initializer_list<std::pair<std::uint32_t, float>> values) {
    std::uint16_t axis_count = 0U;
    if (!face.view.try_get_variation_axis_count(axis_count) || axis_count == 0U) return {};
    std::vector<std::int16_t> coordinates(axis_count, 0);
    for (std::uint16_t axis = 0U; axis < axis_count; ++axis) {
        text::sfnt_variation_axis record{};
        if (!face.view.try_get_variation_axis(axis, record)) return {};
        for (const auto& [axis_tag, user] : values) {
            if (record.tag.value == axis_tag) {
                std::int16_t normalized = 0;
                if (face.view.try_normalize_variation_coordinate(
                        axis, static_cast<std::int32_t>(std::lround(user * 65536.0F)), normalized)) {
                    coordinates[axis] = normalized;
                }
            }
        }
    }
    return coordinates;
}

bool shape(const font_face& face, std::string_view utf8, std::uint32_t script,
    std::span<const std::int16_t> coordinates, std::vector<progpu_native_text_shaping_glyph>& glyphs) {
    const auto input_bytes = std::span<const std::byte>(reinterpret_cast<const std::byte*>(utf8.data()), utf8.size());
    text::unicode_decode_requirements decode{};
    if (!text::try_get_utf8_decode_requirements(input_bytes, decode)) return false;
    std::vector<text::unicode_scalar> decoded(decode.scalar_count);
    std::uint32_t decoded_count = 0U;
    if (!text::try_decode_utf8(input_bytes, decoded, decoded_count) || decoded_count != decoded.size()) return false;
    std::vector<progpu_native_text_scalar> input;
    input.reserve(decoded.size());
    for (const auto& scalar : decoded) {
        input.push_back({scalar.code_point, scalar.input_index, scalar.input_length,
            scalar.canonical_combining_class, 0U, scalar.script.value});
    }
    progpu_native_text_shape_request request{};
    request.struct_size = sizeof(request);
    request.abi_version = PROGPU_NATIVE_ABI_VERSION;
    request.font_data = reinterpret_cast<const std::uint8_t*>(face.bytes.data());
    request.font_size = face.bytes.size();
    request.flags = PROGPU_NATIVE_TEXT_SHAPE_ZERO_MARK_ADVANCES;
    request.input = input.data();
    request.input_count = static_cast<std::uint32_t>(input.size());
    request.normalized_coordinates = coordinates.empty() ? nullptr : coordinates.data();
    request.normalized_coordinate_count = static_cast<std::uint32_t>(coordinates.size());
    request.unicode_script = script;
    request.direction = PROGPU_NATIVE_TEXT_DIRECTION_LEFT_TO_RIGHT;
    request.cluster_level = PROGPU_NATIVE_TEXT_CLUSTER_MONOTONE_GRAPHEMES;
    request.alternate_value = 1U;
    progpu_native_text_shape_requirements requirements{};
    requirements.struct_size = sizeof(requirements);
    if (progpu_native_text_get_shape_requirements(&request, &requirements) != PROGPU_NATIVE_STATUS_SUCCESS ||
        requirements.glyph_capacity == 0U) {
        return false;
    }
    glyphs.resize(requirements.glyph_capacity);
    std::vector<std::uint8_t> scratch(static_cast<std::size_t>(requirements.scratch_bytes) + 16U);
    progpu_native_text_shape_result result{};
    result.struct_size = sizeof(result);
    if (progpu_native_text_shape(&request, glyphs.data(), static_cast<std::uint32_t>(glyphs.size()),
            scratch.data(), requirements.scratch_bytes, &result) != PROGPU_NATIVE_STATUS_SUCCESS ||
        result.glyph_count > glyphs.size()) {
        return false;
    }
    glyphs.resize(result.glyph_count);
    return true;
}

struct decoded_outline {
    std::vector<progpu_native_path_segment> segments;
    float min_x = 0.0F, min_y = 0.0F, max_x = 0.0F, max_y = 0.0F;
    bool empty = true;
};

bool decode_outline(const font_face& face, std::uint16_t glyph, std::span<const std::int16_t> coordinates,
    decoded_outline& out) {
    out = {};
    text::sfnt_glyph_outline_bounds_requirements source{};
    if (!face.view.try_get_outline_bounds_requirements(glyph, coordinates, source)) return false;
    std::uint32_t written = 0U;
    switch (source.source) {
        case text::sfnt_glyph_outline_source::none:
            return true;
        case text::sfnt_glyph_outline_source::true_type_static: {
            text::sfnt_expanded_glyph_requirements requirements{};
            if (!face.view.try_get_expanded_glyph_requirements(glyph, requirements)) return false;
            if (requirements.path_segment_count == 0U) return true;
            std::vector<std::uint16_t> contours(requirements.simple_contour_scratch_count);
            std::vector<text::sfnt_outline_point> point_scratch(requirements.simple_point_scratch_count);
            std::vector<progpu_native_point> points(requirements.point_count);
            out.segments.resize(requirements.path_segment_count);
            std::uint32_t points_written = 0U;
            if (!face.view.try_decode_glyph_outline(glyph, contours, point_scratch, points, out.segments,
                    points_written, written)) {
                return false;
            }
            break;
        }
        case text::sfnt_glyph_outline_source::true_type_varied: {
            const auto& r = source.varied;
            if (r.outline.path_segment_count == 0U) return true;
            std::vector<std::uint16_t> contours(r.outline.simple_contour_scratch_count);
            std::vector<text::sfnt_outline_point> simple_points(r.outline.simple_point_scratch_count);
            std::vector<progpu_native_point> varied_points(r.varied_simple_point_count);
            std::vector<progpu_native_point> offsets(r.component_offset_count);
            const auto& sv = r.simple_variation;
            const auto& cv = r.composite_variation;
            std::vector<text::sfnt_gvar_tuple_header> s_headers(sv.tuple_header_count), c_headers(cv.tuple_header_count);
            std::vector<std::int16_t> s_regions(sv.region_coordinate_count), c_regions(cv.region_coordinate_count);
            std::vector<std::uint32_t> s_shared(sv.point_number_count), s_private(sv.point_number_count);
            std::vector<std::uint32_t> c_shared(cv.point_number_count), c_private(cv.point_number_count);
            std::vector<std::int16_t> s_x(sv.delta_count), s_y(sv.delta_count), c_x(cv.delta_count), c_y(cv.delta_count);
            std::vector<float> tuple_x(sv.tuple_point_count), tuple_y(sv.tuple_point_count);
            std::vector<std::uint8_t> touched(sv.tuple_point_count);
            text::sfnt_varied_glyph_scratch scratch{};
            scratch.simple_contour_end_points = contours;
            scratch.simple_points = simple_points;
            scratch.varied_simple_points = varied_points;
            scratch.component_offsets = offsets;
            scratch.simple_variation = {s_headers, s_regions, s_shared, s_private, s_x, s_y, tuple_x, tuple_y, touched};
            scratch.composite_variation = {c_headers, c_regions, c_shared, c_private, c_x, c_y};
            std::vector<progpu_native_point> points(r.outline.point_count);
            out.segments.resize(r.outline.path_segment_count);
            std::uint32_t points_written = 0U;
            if (!face.view.try_decode_varied_glyph_outline(glyph, coordinates, scratch, points, out.segments,
                    points_written, written)) {
                return false;
            }
            break;
        }
        case text::sfnt_glyph_outline_source::cff1: {
            text::sfnt_cff1_font_view cff{};
            text::sfnt_cff1_outline_requirements requirements{};
            if (!face.view.try_get_cff1_font(face.glyph_count, cff) ||
                !text::sfnt_cff_data::try_get_outline_requirements(cff, glyph, requirements)) {
                return false;
            }
            if (requirements.path_segment_count == 0U) return true;
            out.segments.resize(requirements.path_segment_count);
            if (!text::sfnt_cff_data::try_decode_outline(cff, glyph, out.segments, written)) return false;
            break;
        }
        case text::sfnt_glyph_outline_source::cff2: {
            text::sfnt_cff2_font_view cff{};
            text::sfnt_cff2_outline_requirements requirements{};
            if (!face.view.try_get_cff2_font(face.glyph_count, cff) ||
                !text::sfnt_cff_data::try_get_outline_requirements(cff, glyph, coordinates, requirements)) {
                return false;
            }
            if (requirements.path_segment_count == 0U) return true;
            out.segments.resize(requirements.path_segment_count);
            if (!text::sfnt_cff_data::try_decode_outline(cff, glyph, coordinates, out.segments, written)) return false;
            break;
        }
    }
    out.segments.resize(written);
    if (out.segments.empty()) return true;
    float min_x = 1e30F, min_y = 1e30F, max_x = -1e30F, max_y = -1e30F;
    const auto update = [&](const progpu_native_point& p) {
        min_x = std::min(min_x, p.x);
        min_y = std::min(min_y, p.y);
        max_x = std::max(max_x, p.x);
        max_y = std::max(max_y, p.y);
    };
    for (const auto& segment : out.segments) {
        update(segment.p0);
        update(segment.p1);
        if (segment.kind == PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC || segment.kind == PROGPU_NATIVE_PATH_SEGMENT_CUBIC) {
            update(segment.p2);
        }
        if (segment.kind == PROGPU_NATIVE_PATH_SEGMENT_CUBIC) update(segment.p3);
    }
    if (!(max_x > min_x && max_y > min_y)) {
        out.segments.clear();
        return true;
    }
    out.min_x = std::floor(min_x);
    out.min_y = std::floor(min_y);
    out.max_x = std::ceil(max_x);
    out.max_y = std::ceil(max_y);
    out.empty = false;
    return true;
}

// ---------------------------------------------------------------------------
// The corpus

enum class render_mode { grayscale, aliased, cleartype, rgb, rgb_fir5 };

const char* mode_name(render_mode mode) {
    switch (mode) {
        case render_mode::grayscale: return "grayscale";
        case render_mode::aliased: return "aliased";
        case render_mode::cleartype: return "cleartype";
        case render_mode::rgb: return "rgb";
        case render_mode::rgb_fir5: return "rgb-fir5";
    }
    return "unknown";
}

enum class placement {
    horizontal,     // snapped pen, quarter-pixel phases
    basis_rotate,   // glyph basis vectors rotated by `angle`
    state_rotate,   // horizontal run under a scene state rotation
    basis_stretch,  // basis vectors scaled by `factor`, raster at the nominal size
    crisp_scale,    // raster at size * factor, basis scaled, atlas scale 1 / factor
    state_scale     // horizontal run under a scene state scale
};

struct line_spec {
    int font = 0;
    int instance = -1;
    std::string text;
    std::uint32_t script = tag('l', 'a', 't', 'n');
    float size = 16.0F;
    float x = 0.0F;
    float baseline = 0.0F;
    float phase = 0.0F;          // physical pixels added to the run origin
    placement kind = placement::horizontal;
    float angle = 0.0F;          // degrees
    float factor = 1.0F;
    std::uint32_t transfer = 0U; // text style coverage transfer
    bool color_glyphs = false;   // colour bitmap glyphs between the words
};

struct sheet_spec {
    std::string name;
    render_mode mode = render_mode::grayscale;
    bool dark_on_light = true;
    float scale = 1.0F;
    float width = 0.0F;   // logical
    float height = 0.0F;  // logical
    std::vector<line_spec> lines;
    std::vector<std::pair<std::string, std::string>> params;
};

struct corpus_context {
    std::vector<std::unique_ptr<font_face>> fonts;
    std::vector<std::pair<int, std::vector<std::int16_t>>> instances; // font, coordinates
    std::map<std::string, int> font_index;
};

constexpr std::array<float, 14U> all_sizes{8, 9, 10, 11, 12, 13, 14, 16, 18, 20, 24, 32, 48, 72};
constexpr std::array<float, 3U> all_scales{1.0F, 1.5F, 2.0F};
constexpr std::array<float, 4U> all_phases{0.0F, 0.25F, 0.5F, 0.75F};

// Latin: pair kerning (AV, To, Wa, Yo), standard ligatures (fi, fl, ffi, ffl),
// figures and the confusable Il1| set.
constexpr std::string_view latin_text = "AVATAR To Wa Yo office affinity fjord waffle 0O 1Il| 2026";
// Han, kana and hangul from the CJK face, with full-width punctuation.
constexpr std::string_view cjk_text =
    "\xE6\xB0\xB8\xE5\x92\x8C\xE4\xB9\x9D\xE5\xB9\xB4\xE3\x80\x81"          // 永和九年、
    "\xE6\x97\xA5\xE6\x9C\xAC\xE8\xAA\x9E\xE3\x81\xAE\xE6\x96\x87\xE7\xAB\xA0"  // 日本語の文章
    "\xE3\x81\xA8\xE3\x82\xAB\xE3\x82\xBF\xE3\x82\xAB\xE3\x83\x8A\xE3\x80\x82"  // とカタカナ。
    "\xED\x95\x9C\xEA\xB5\xAD\xEC\x96\xB4 \xE9\xAC\xB1\xE9\xBE\x9C";           // 한국어 鬱龜

float advance_of(const corpus_context& context, const line_spec& line) {
    const auto& face = *context.fonts[static_cast<std::size_t>(line.font)];
    std::span<const std::int16_t> coordinates{};
    if (line.instance >= 0) coordinates = context.instances[static_cast<std::size_t>(line.instance)].second;
    std::vector<progpu_native_text_shaping_glyph> glyphs;
    if (!shape(face, line.text, line.script, coordinates, glyphs)) return 0.0F;
    float total = 0.0F;
    for (const auto& glyph : glyphs) total += static_cast<float>(glyph.advance_x);
    float advance = total * line.size / static_cast<float>(face.units_per_em);
    if (line.color_glyphs) advance += 3.0F * line.size * 1.1F;
    return advance;
}

std::string format_float(float value) {
    std::ostringstream out;
    out << value;
    return out.str();
}

struct band {
    const char* name;
    std::span<const float> sizes;
};

void build_corpus(const corpus_context& context, std::vector<sheet_spec>& sheets) {
    const int inter = context.font_index.at("inter");
    const int cjk = context.font_index.at("cjk");
    const int symbols = context.font_index.at("symbols");
    const std::span<const float> sizes(all_sizes);
    const std::array<band, 2U> bands{{{"small", sizes.first(10U)}, {"large", sizes.last(4U)}}};
    constexpr float margin = 6.0F;

    const auto finish = [&](sheet_spec& sheet) {
        float width = 0.0F;
        for (const auto& line : sheet.lines) {
            if (line.kind == placement::horizontal || line.kind == placement::crisp_scale ||
                line.kind == placement::basis_stretch || line.kind == placement::state_scale) {
                width = std::max(width, line.x + advance_of(context, line) * line.factor);
            }
        }
        sheet.width = std::max(sheet.width, std::ceil(width + margin));
    };

    // 1. The matrix: script x size band x mode x polarity x scale, each size at
    // the four subpixel phases.
    struct script_entry {
        const char* name;
        int font;
        std::string_view text;
        std::uint32_t script;
    };
    const std::array<script_entry, 2U> scripts{{
        {"latin", inter, latin_text, tag('l', 'a', 't', 'n')},
        {"cjk", cjk, cjk_text, tag('h', 'a', 'n', 'i')}}};
    std::vector<render_mode> modes{render_mode::grayscale, render_mode::aliased, render_mode::cleartype, render_mode::rgb};
#if TQ_HAS_RGB_FIR5
    modes.push_back(render_mode::rgb_fir5);
#endif
    for (const auto& script : scripts) {
        for (const auto& size_band : bands) {
            for (const auto mode : modes) {
                for (const bool dark : {true, false}) {
                    for (const float scale : all_scales) {
                        sheet_spec sheet;
                        sheet.mode = mode;
                        sheet.dark_on_light = dark;
                        sheet.scale = scale;
                        sheet.name = std::string("matrix/") + script.name + "-" + size_band.name + "/" + mode_name(mode) +
                            "-" + (dark ? "dark-on-light" : "light-on-dark") + "-x" + format_float(scale);
                        sheet.params = {{"group", "matrix"}, {"script", script.name}, {"band", size_band.name},
                            {"mode", mode_name(mode)}, {"polarity", dark ? "dark-on-light" : "light-on-dark"},
                            {"scale", format_float(scale)}};
                        float y = margin;
                        for (const float size : size_band.sizes) {
                            const float line_height = std::ceil(size * 1.3F) + 2.0F;
                            for (const float phase : all_phases) {
                                line_spec line;
                                line.font = script.font;
                                line.text = std::string(script.text);
                                line.script = script.script;
                                line.size = size;
                                line.x = margin;
                                line.baseline = y + std::ceil(size * 1.05F);
                                line.phase = phase;
                                sheet.lines.push_back(line);
                                y += line_height;
                            }
                        }
                        sheet.height = std::ceil(y + margin);
                        finish(sheet);
                        sheets.push_back(std::move(sheet));
                    }
                }
            }
        }
    }

    // Sheets of one mode in both polarities and the three scales.
    const auto per_polarity_scale = [&](const std::string& name, render_mode mode,
                                        const std::function<void(sheet_spec&)>& fill) {
        for (const bool dark : {true, false}) {
            for (const float scale : all_scales) {
                sheet_spec sheet;
                sheet.mode = mode;
                sheet.dark_on_light = dark;
                sheet.scale = scale;
                sheet.name = name + "/" + mode_name(mode) + "-" + (dark ? "dark-on-light" : "light-on-dark") + "-x" +
                    format_float(scale);
                sheet.params = {{"group", name}, {"mode", mode_name(mode)},
                    {"polarity", dark ? "dark-on-light" : "light-on-dark"}, {"scale", format_float(scale)}};
                fill(sheet);
                finish(sheet);
                sheets.push_back(std::move(sheet));
            }
        }
    };

    // 2. Other Latin-face scripts (Greek, Cyrillic, Vietnamese stacked marks)
    // and symbols, horizontal at phase 0.
    per_polarity_scale("scripts", render_mode::grayscale, [&](sheet_spec& sheet) {
        struct entry {
            int font;
            std::string_view text;
            std::uint32_t script;
        };
        const std::array<entry, 4U> entries{{
            {inter, "\xCE\x95\xCE\xBB\xCE\xBB\xCE\xB7\xCE\xBD\xCE\xB9\xCE\xBA\xCE\xAC \xCE\xA9\xCE\xBC\xCE\xAD\xCE\xB3\xCE\xB1 "
                    "\xCE\xB1\xCE\xB2\xCE\xB3\xCE\xB4", tag('g', 'r', 'e', 'k')},
            {inter, "\xD0\x9A\xD0\xB8\xD1\x80\xD0\xB8\xD0\xBB\xD0\xBB\xD0\xB8\xD1\x86\xD0\xB0 \xD0\xA9\xD0\xB8 "
                    "\xD0\xB6\xD1\x91\xD0\xBB\xD1\x82\xD1\x8B\xD0\xB9", tag('c', 'y', 'r', 'l')},
            {inter, "Ti\xE1\xBA\xBFng Vi\xE1\xBB\x87t \xE1\xBB\x9Ei \xE1\xBA\xA4 \xE1\xBB\xB2 a\xCC\x88\xCC\x81 o\xCC\x82\xCC\x81",
                tag('l', 'a', 't', 'n')},
            {symbols, "\xE2\x99\x94\xE2\x99\x95\xE2\x99\x96\xE2\x99\x97\xE2\x99\x98\xE2\x99\x99 "
                      "\xE2\xAC\x86\xE2\xAC\x87\xE2\xAC\x85\xE2\x9E\xA1 \xE2\x99\xA0\xE2\x99\xA3\xE2\x99\xA5\xE2\x99\xA6",
                tag('Z', 'y', 'y', 'y')}}};
        constexpr std::array<float, 6U> script_sizes{10, 12, 14, 16, 20, 28};
        float y = margin;
        for (const float size : script_sizes) {
            for (const auto& item : entries) {
                line_spec line;
                line.font = item.font;
                line.text = std::string(item.text);
                line.script = item.script;
                line.size = size;
                line.x = margin;
                line.baseline = y + std::ceil(size * 1.05F);
                sheet.lines.push_back(line);
                y += std::ceil(size * 1.45F) + 2.0F;
            }
        }
        sheet.height = std::ceil(y + margin);
    });

    // 3. The variable face at several weights.
    per_polarity_scale("variable", render_mode::grayscale, [&](sheet_spec& sheet) {
        constexpr std::array<float, 6U> variable_sizes{9, 11, 13, 16, 24, 40};
        float y = margin;
        for (const float size : variable_sizes) {
            for (std::size_t instance = 0U; instance < context.instances.size(); ++instance) {
                line_spec line;
                line.font = context.instances[instance].first;
                line.instance = static_cast<int>(instance);
                line.text = "Hamburgefonstiv AVATAR office 0123";
                line.size = size;
                line.x = margin;
                line.baseline = y + std::ceil(size * 1.05F);
                sheet.lines.push_back(line);
                y += std::ceil(size * 1.3F) + 2.0F;
            }
        }
        sheet.height = std::ceil(y + margin);
    });

    // 4. Transformed runs: rotations by the glyph basis and by a scene state,
    // stretched, crisp and state-scaled runs, and a minified run.
    for (const auto mode : {render_mode::grayscale, render_mode::aliased}) {
        per_polarity_scale("transforms", mode, [&](sheet_spec& sheet) {
            constexpr std::array<float, 4U> transform_sizes{10, 13, 16, 24};
            const std::string sample = "Rotated AVATAR office 0123";
            float y = margin;
            // Horizontal-extent runs first, stacked.
            struct scaled {
                placement kind;
                float factor;
            };
            const std::array<scaled, 4U> scaled_runs{{{placement::basis_stretch, 1.75F},
                {placement::crisp_scale, 1.75F}, {placement::state_scale, 1.75F}, {placement::basis_stretch, 0.6F}}};
            for (const auto& run : scaled_runs) {
                for (const float size : transform_sizes) {
                    line_spec line;
                    line.font = inter;
                    line.text = sample;
                    line.size = size;
                    line.x = margin;
                    line.baseline = y + std::ceil(size * run.factor * 1.05F);
                    line.kind = run.kind;
                    line.factor = run.factor;
                    sheet.lines.push_back(line);
                    y += std::ceil(size * run.factor * 1.3F) + 2.0F;
                }
            }
            // Rotated runs in fixed cells below.
            float x = margin;
            const float cell = 360.0F;
            struct rotated {
                placement kind;
                float angle;
            };
            const std::array<rotated, 4U> rotated_runs{{{placement::basis_rotate, 15.0F},
                {placement::basis_rotate, 90.0F}, {placement::state_rotate, 15.0F}, {placement::state_rotate, 90.0F}}};
            float column_x = x;
            for (const auto& run : rotated_runs) {
                float row = y + 8.0F;
                float column = column_x + 4.0F;
                for (const float size : transform_sizes) {
                    line_spec line;
                    line.font = inter;
                    line.text = sample;
                    line.size = size;
                    line.kind = run.kind;
                    line.angle = run.angle;
                    if (run.angle >= 89.0F) {
                        // Reading downwards; the ascent lies to the right of the baseline.
                        column += std::ceil(size * 0.3F);
                        line.x = column;
                        line.baseline = y + 8.0F;
                        column += std::ceil(size * 1.2F) + 6.0F;
                    } else {
                        line.x = column;
                        line.baseline = row + size;
                        row += size * 1.6F + 6.0F;
                    }
                    sheet.lines.push_back(line);
                }
                column_x += cell;
            }
            sheet.width = std::max(sheet.width, column_x + margin);
            sheet.height = std::ceil(y + cell + margin);
        });
    }

    // 5. Colour bitmap glyphs between words. The repository has no colour
    // emoji face; these synthetic straight-alpha bitmaps exercise the colour
    // atlas, its sampling when minified and magnified, and its placement.
    per_polarity_scale("color", render_mode::grayscale, [&](sheet_spec& sheet) {
        constexpr std::array<float, 6U> color_sizes{12, 16, 24, 32, 48, 72};
        float y = margin;
        for (const float size : color_sizes) {
            line_spec line;
            line.font = inter;
            line.text = "Colour glyphs in a run";
            line.size = size;
            line.x = margin;
            line.baseline = y + std::ceil(size * 1.05F);
            line.color_glyphs = true;
            sheet.lines.push_back(line);
            y += std::ceil(size * 1.35F) + 2.0F;
        }
        sheet.height = std::ceil(y + margin);
    });

    // 6. Grayscale coverage transfers (contrast levels).
    const auto transfer_sheet = [&](const std::string& name, std::span<const std::uint32_t> transfers) {
        per_polarity_scale(name, render_mode::grayscale, [&](sheet_spec& sheet) {
            constexpr std::array<float, 5U> transfer_sizes{9, 11, 13, 16, 20};
            float y = margin;
            for (const std::uint32_t transfer : transfers) {
                for (const float size : transfer_sizes) {
                    line_spec line;
                    line.font = inter;
                    line.text = std::string(latin_text);
                    line.size = size;
                    line.x = margin;
                    line.baseline = y + std::ceil(size * 1.05F);
                    line.transfer = transfer;
                    sheet.lines.push_back(line);
                    y += std::ceil(size * 1.3F) + 2.0F;
                }
            }
            sheet.height = std::ceil(y + margin);
        });
    };
    constexpr std::array<std::uint32_t, 4U> contrast_transfers{0U, 1U, 5U, 13U};
    transfer_sheet("transfer", contrast_transfers);
#if TQ_HAS_TRANSFER_EXPONENT
    constexpr std::array<std::uint32_t, 4U> exponent_transfers{14U, 30U, 46U, 78U};
    transfer_sheet("transfer-exponent", exponent_transfers);
#endif
}

// ---------------------------------------------------------------------------
// Synthetic colour glyph bitmaps

struct color_bitmap {
    std::uint32_t width;
    std::uint32_t height;
    std::vector<std::byte> rgba;
};

std::vector<color_bitmap> make_color_bitmaps() {
    std::vector<color_bitmap> bitmaps;
    for (const std::uint32_t extent : {64U, 24U, 136U}) {
        color_bitmap bitmap{extent, extent, std::vector<std::byte>(static_cast<std::size_t>(extent) * extent * 4U)};
        const double c = (extent - 1) / 2.0;
        const double radius = extent * 0.46;
        for (std::uint32_t y = 0U; y < extent; ++y) {
            for (std::uint32_t x = 0U; x < extent; ++x) {
                const double dx = x - c, dy = y - c;
                const double d = std::sqrt(dx * dx + dy * dy) / radius;
                double r = 0, g = 0, b = 0, a = 0;
                if (d <= 1.0) {
                    r = 255.0 * (0.95 - 0.25 * d);
                    g = 255.0 * (0.75 - 0.35 * d + 0.1 * dy / radius);
                    b = 255.0 * (0.10 + 0.15 * d);
                    a = d > 0.92 ? 255.0 * (1.0 - d) / 0.08 : 255.0;
                    const double ex = std::abs(std::abs(dx) - radius * 0.35) / radius;
                    const double ey = std::abs(dy + radius * 0.25) / radius;
                    if (ex < 0.1 && ey < 0.16) r = g = b = 40.0;
                    const double mouth = std::abs(std::sqrt(dx * dx + (dy + radius * 0.1) * (dy + radius * 0.1)) / radius - 0.55);
                    if (mouth < 0.06 && dy > radius * 0.15) {
                        r = 150.0;
                        g = 30.0;
                        b = 40.0;
                    }
                }
                const std::size_t offset = (static_cast<std::size_t>(y) * extent + x) * 4U;
                bitmap.rgba[offset + 0] = static_cast<std::byte>(std::clamp(static_cast<int>(std::lround(r)), 0, 255));
                bitmap.rgba[offset + 1] = static_cast<std::byte>(std::clamp(static_cast<int>(std::lround(g)), 0, 255));
                bitmap.rgba[offset + 2] = static_cast<std::byte>(std::clamp(static_cast<int>(std::lround(b)), 0, 255));
                bitmap.rgba[offset + 3] = static_cast<std::byte>(std::clamp(static_cast<int>(std::lround(a)), 0, 255));
            }
        }
        bitmaps.push_back(std::move(bitmap));
    }
    return bitmaps;
}

// ---------------------------------------------------------------------------
// Scene construction

struct glyph_key {
    int font;
    int instance;
    std::uint32_t glyph;
    bool operator==(const glyph_key&) const = default;
};

struct glyph_key_hash {
    std::size_t operator()(const glyph_key& key) const noexcept {
        return (static_cast<std::size_t>(key.font) * 1315423911U) ^ (static_cast<std::size_t>(key.instance + 7) << 20U) ^
            key.glyph;
    }
};

struct record_key {
    std::uint32_t source; // index of the decoded glyph
    std::uint32_t scale_bits;
    std::uint32_t phase_bits;
    bool operator==(const record_key&) const = default;
};

struct record_key_hash {
    std::size_t operator()(const record_key& key) const noexcept {
        return (static_cast<std::size_t>(key.source) * 2654435761U) ^ (static_cast<std::size_t>(key.scale_bits) << 7U) ^
            key.phase_bits;
    }
};

struct source_glyph {
    std::uint64_t segment_offset;
    std::uint32_t segment_count;
    float min_x, min_y, max_x, max_y;
    glyph_key key;
};

struct placed_run {
    const line_spec* line = nullptr;
    std::vector<progpu_native_positioned_glyph> glyphs;
    std::vector<progpu_native_scene_rgb_glyph_tile> tiles;
    std::vector<progpu_native_positioned_glyph> color_glyphs;
    bool has_state = false;
    progpu_native_affine_2d state_transform{1, 0, 0, 1, 0, 0};
};

struct sheet_scene {
    std::vector<progpu_native_path_segment> segments;
    std::vector<source_glyph> sources;
    std::vector<progpu_native_scene_glyph_outline> outlines;
    std::vector<record_key> outline_keys;
    std::vector<placed_run> runs;
    std::uint32_t pixel_width = 0U;
    std::uint32_t pixel_height = 0U;
    progpu_native_color background{};
    progpu_native_color foreground{};
};

std::uint32_t float_bits(float value) {
    std::uint32_t bits;
    std::memcpy(&bits, &value, sizeof(bits));
    return bits;
}

class scene_composer {
public:
    explicit scene_composer(const corpus_context& context) : context_(context) {}

    bool compose(const sheet_spec& sheet, sheet_scene& scene) {
        scene = {};
        decoded_.clear();
        record_index_.clear();
        scene.pixel_width = static_cast<std::uint32_t>(std::ceil(sheet.width * sheet.scale));
        scene.pixel_height = static_cast<std::uint32_t>(std::ceil(sheet.height * sheet.scale));
        scene.background = sheet.dark_on_light ? progpu_native_color{0.98F, 0.976F, 0.96F, 1.0F}
                                               : progpu_native_color{0.067F, 0.075F, 0.098F, 1.0F};
        scene.foreground = sheet.dark_on_light ? progpu_native_color{0.086F, 0.09F, 0.11F, 1.0F}
                                               : progpu_native_color{0.93F, 0.94F, 0.955F, 1.0F};
        for (const auto& line : sheet.lines) {
            if (!place_line(sheet, line, scene)) {
                std::cerr << "could not place a line of " << sheet.name << ": " << line.text << '\n';
                return false;
            }
        }
        return true;
    }

private:
    // Index of an outline record for one glyph at one raster scale and phase;
    // a glyph's first record is appended with its segments, so records first
    // cover the segment arena in order.
    bool record_for(const glyph_key& key, float raster_scale, float phase, sheet_scene& scene,
        std::uint32_t& record, const source_glyph** source_out) {
        std::uint32_t source_index;
        auto found = decoded_.find(key);
        if (found == decoded_.end()) {
            const auto& face = *context_.fonts[static_cast<std::size_t>(key.font)];
            std::span<const std::int16_t> coordinates{};
            if (key.instance >= 0) coordinates = context_.instances[static_cast<std::size_t>(key.instance)].second;
            decoded_outline outline;
            if (!decode_outline(face, static_cast<std::uint16_t>(key.glyph), coordinates, outline)) return false;
            if (outline.empty) {
                decoded_.emplace(key, std::numeric_limits<std::uint32_t>::max());
                record = std::numeric_limits<std::uint32_t>::max();
                return true;
            }
            source_index = static_cast<std::uint32_t>(scene.sources.size());
            scene.sources.push_back({scene.segments.size(), static_cast<std::uint32_t>(outline.segments.size()),
                outline.min_x, outline.min_y, outline.max_x, outline.max_y, key});
            scene.segments.insert(scene.segments.end(), outline.segments.begin(), outline.segments.end());
            decoded_.emplace(key, source_index);
        } else {
            source_index = found->second;
            if (source_index == std::numeric_limits<std::uint32_t>::max()) {
                record = source_index;
                return true;
            }
        }
        const record_key rk{source_index, float_bits(raster_scale), float_bits(phase)};
        auto existing = record_index_.find(rk);
        if (existing == record_index_.end()) {
            const auto& source = scene.sources[source_index];
            record = static_cast<std::uint32_t>(scene.outlines.size());
            scene.outlines.push_back({source.segment_offset, source.segment_count, source.min_x, source.min_y,
                source.max_x, source.max_y, raster_scale, phase});
            scene.outline_keys.push_back(rk);
            record_index_.emplace(rk, record);
        } else {
            record = existing->second;
        }
        if (source_out) *source_out = &scene.sources[source_index];
        return true;
    }

    bool place_line(const sheet_spec& sheet, const line_spec& line, sheet_scene& scene) {
        const auto& face = *context_.fonts[static_cast<std::size_t>(line.font)];
        std::span<const std::int16_t> coordinates{};
        if (line.instance >= 0) coordinates = context_.instances[static_cast<std::size_t>(line.instance)].second;
        std::vector<progpu_native_text_shaping_glyph> shaped;
        if (!shape(face, line.text, line.script, coordinates, shaped)) return false;
        const float s = sheet.scale;
        const float upem = static_cast<float>(face.units_per_em);
        const auto color = scene.foreground;
        placed_run run;
        run.line = &line;
        const bool rgb = sheet.mode == render_mode::rgb || sheet.mode == render_mode::rgb_fir5;

        const auto place_horizontal = [&](float origin_x, float origin_y, float size, float atlas_scale,
                                          float basis_scale, bool snapped) -> bool {
            const float raster_size = size;
            const float raster_scale = raster_size * s / upem;
            const float design_to_physical = raster_size * s / upem * basis_scale * atlas_scale;
            float pen = std::round(origin_x * s) + (snapped ? line.phase : 0.0F);
            const float baseline = std::round(origin_y * s);
            std::size_t color_slot = 0U;
            for (std::size_t index = 0U; index < shaped.size(); ++index) {
                const auto& glyph = shaped[index];
                if (line.color_glyphs && index > 0U && glyph.code_point == U' ' && color_slot < 3U) {
                    // A colour glyph takes the place of this space.
                    const float advance = size * 1.1F * s;
                    const auto bitmap = static_cast<std::uint32_t>(color_slot);
                    run.color_glyphs.push_back({bitmap, 0U, {std::floor(pen + size * 0.05F * s) / s, baseline / s},
                        {1, 0}, {0, 1}, {1, 1, 1, 1}, 1.0F, 0.0F, 0.0F, 0.0F});
                    pen += advance;
                    ++color_slot;
                }
                const float gx = pen + static_cast<float>(glyph.offset_x) * design_to_physical;
                const float gy = baseline + static_cast<float>(glyph.offset_y) * design_to_physical;
                pen += static_cast<float>(glyph.advance_x) * design_to_physical;
                float ix = std::floor(gx);
                float phase = std::floor((gx - ix) * 4.0F + 0.5F) / 4.0F;
                if (phase >= 1.0F) {
                    ix += 1.0F;
                    phase = 0.0F;
                }
                if (!snapped) phase = 0.0F;
                const float iy = std::round(gy);
                std::uint32_t record = 0U;
                const source_glyph* source = nullptr;
                if (!record_for({line.font, line.instance, glyph.glyph_id}, raster_scale, phase, scene, record,
                        &source)) {
                    return false;
                }
                if (record == std::numeric_limits<std::uint32_t>::max()) continue;
                if (rgb) {
                    const float x_start = std::floor(source->min_x * raster_scale + phase) - 1.0F;
                    const float x_end = std::ceil(source->max_x * raster_scale + phase) + 1.0F;
                    const float y_start = std::floor(-source->max_y * raster_scale) - 1.0F;
                    const float y_end = std::ceil(-source->min_y * raster_scale) + 1.0F;
                    progpu_native_scene_rgb_glyph_tile tile{};
                    tile.outline_index = record;
                    tile.width = static_cast<std::uint32_t>(x_end - x_start);
                    tile.height = static_cast<std::uint32_t>(y_end - y_start);
                    tile.x_start = x_start;
                    tile.y_start = y_start;
                    tile.scale = raster_scale;
                    tile.subpixel_x = phase;
                    tile.target_x = static_cast<std::int32_t>(ix + x_start);
                    tile.target_y = static_cast<std::int32_t>(iy + y_start);
                    tile.foreground = color;
                    run.tiles.push_back(tile);
                } else {
                    run.glyphs.push_back({record, 0U, {snapped ? ix / s : gx / s, iy / s}, {basis_scale, 0},
                        {0, basis_scale}, color, atlas_scale, 0.0F, 0.0F, 0.0F});
                }
            }
            return true;
        };

        switch (line.kind) {
            case placement::horizontal:
                if (!place_horizontal(line.x, line.baseline, line.size, 1.0F, 1.0F, true)) return false;
                break;
            case placement::state_scale:
            case placement::state_rotate: {
                // The run is laid out at the origin and the state moves it.
                if (!place_horizontal(0.0F, 0.0F, line.size, 1.0F, 1.0F, true)) return false;
                run.has_state = true;
                if (line.kind == placement::state_scale) {
                    run.state_transform = {line.factor, 0, 0, line.factor, line.x, line.baseline};
                } else {
                    const float radians = line.angle * 3.14159265358979F / 180.0F;
                    const float c = std::cos(radians), sn = std::sin(radians);
                    run.state_transform = {c, sn, -sn, c, line.x, line.baseline};
                }
                break;
            }
            case placement::basis_stretch: {
                // Raster at the nominal size, quads scaled by the basis.
                const float raster_scale = line.size * s / upem;
                float pen = line.x;
                for (const auto& glyph : shaped) {
                    std::uint32_t record = 0U;
                    if (!record_for({line.font, line.instance, glyph.glyph_id}, raster_scale, 0.0F, scene, record, nullptr)) {
                        return false;
                    }
                    const float gx = pen + glyph.offset_x * line.size / upem * line.factor;
                    pen += glyph.advance_x * line.size / upem * line.factor;
                    if (record == std::numeric_limits<std::uint32_t>::max()) continue;
                    run.glyphs.push_back({record, 0U, {gx, line.baseline}, {line.factor, 0}, {0, line.factor}, color,
                        1.0F, 0.0F, 0.0F, 0.0F});
                }
                break;
            }
            case placement::crisp_scale: {
                // Raster at the scaled size; the atlas scale undoes the basis.
                const float raster_scale = line.size * line.factor * s / upem;
                float pen = std::round(line.x * s);
                for (const auto& glyph : shaped) {
                    const float gx = pen + glyph.offset_x * raster_scale;
                    pen += glyph.advance_x * raster_scale;
                    const float ix = std::floor(gx);
                    std::uint32_t record = 0U;
                    if (!record_for({line.font, line.instance, glyph.glyph_id}, raster_scale, 0.0F, scene, record, nullptr)) {
                        return false;
                    }
                    if (record == std::numeric_limits<std::uint32_t>::max()) continue;
                    run.glyphs.push_back({record, 0U, {ix / s, std::round(line.baseline * s) / s}, {line.factor, 0},
                        {0, line.factor}, color, 1.0F / line.factor, 0.0F, 0.0F, 0.0F});
                }
                break;
            }
            case placement::basis_rotate: {
                const float radians = line.angle * 3.14159265358979F / 180.0F;
                const progpu_native_point bx{std::cos(radians), std::sin(radians)};
                const progpu_native_point by{-std::sin(radians), std::cos(radians)};
                const float raster_scale = line.size * s / upem;
                float pen = 0.0F;
                for (const auto& glyph : shaped) {
                    const float gx = pen + glyph.offset_x * line.size / upem;
                    const float gy = glyph.offset_y * line.size / upem;
                    pen += glyph.advance_x * line.size / upem;
                    std::uint32_t record = 0U;
                    if (!record_for({line.font, line.instance, glyph.glyph_id}, raster_scale, 0.0F, scene, record, nullptr)) {
                        return false;
                    }
                    if (record == std::numeric_limits<std::uint32_t>::max()) continue;
                    run.glyphs.push_back({record, 0U, {line.x + gx * bx.x + gy * by.x, line.baseline + gx * bx.y + gy * by.y},
                        bx, by, color, 1.0F, 0.0F, 0.0F, 0.0F});
                }
                break;
            }
        }
        scene.runs.push_back(std::move(run));
        return true;
    }

    const corpus_context& context_;
    std::unordered_map<glyph_key, std::uint32_t, glyph_key_hash> decoded_;
    std::unordered_map<record_key, std::uint32_t, record_key_hash> record_index_;
};

enum class glyph_source { inline_outlines, registered_keys };

struct build_options {
    glyph_source source = glyph_source::inline_outlines;
    progpu_native_affine_2d root_transform{1, 0, 0, 1, 0, 0};
    bool root_state = false;
    std::uint64_t scene_id = 0x5451U;
    std::uint64_t generation = 1U;
};

bool build_stream(const sheet_spec& sheet, const sheet_scene& scene, const std::vector<color_bitmap>& bitmaps,
    const build_options& options, std::vector<std::byte>& stream) {
    semantic_scene_builder builder(options.scene_id, options.generation);
    const auto fail = [&](const char* stage) {
        std::cerr << sheet.name << ": scene builder failed at " << stage << " (error "
                  << static_cast<unsigned>(builder.last_error()) << ")\n";
        return false;
    };
    const progpu_native_image_rect full{0.0F, 0.0F, sheet.width, sheet.height};
    if (options.root_state) {
        auto state = semantic_scene_builder::identity_state();
        state.transform = options.root_transform;
        std::uint32_t index = 0U;
        if (!builder.add_state(state, index) || !builder.save(index)) return fail("root state");
    }
    const bool rgb = sheet.mode == render_mode::rgb || sheet.mode == render_mode::rgb_fir5;
    if (rgb) {
        // RGB coverage needs a target proven opaque.
        progpu_native_scene_layer layer{};
        layer.struct_size = sizeof(layer);
        layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS | PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION |
            PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA;
        layer.bounds = full;
        layer.opacity = 1.0F;
        layer.mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!builder.push_layer(layer)) return fail("opaque layer");
    }
    {
        progpu_native_analytic_primitive background{};
        background.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
        background.x = 0.0F;
        background.y = 0.0F;
        background.width = sheet.width;
        background.height = sheet.height;
        background.color = {1, 1, 1, 1};
        background.transform = semantic_scene_builder::identity_transform();
        std::uint32_t brush = 0U;
        if (!builder.add_solid_brush(scene.background, 1.0F, brush) ||
            !builder.draw_analytic(std::span(&background, 1U), std::span(&brush, 1U), full)) {
            return fail("background");
        }
    }
    std::uint32_t glyph_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene.outlines.empty()) {
#if TQ_HAS_GLYPH_KEYS
        if (options.source == glyph_source::registered_keys) {
            std::vector<progpu_native_scene_glyph_key> keys;
            keys.reserve(scene.outlines.size());
            for (std::size_t index = 0U; index < scene.outlines.size(); ++index) {
                const auto& key = scene.outline_keys[index];
                const auto& source = scene.sources[key.source];
                progpu_native_scene_glyph_key entry{};
                entry.outline.face = static_cast<std::uint64_t>(source.key.font + 1) * 64U +
                    static_cast<std::uint64_t>(source.key.instance + 1);
                entry.outline.glyph = source.key.glyph;
                entry.outline.variant = 0U;
                entry.raster_scale = scene.outlines[index].raster_scale;
                entry.subpixel_x = scene.outlines[index].subpixel_x;
                keys.push_back(entry);
            }
            if (!builder.add_glyph_keys(keys, glyph_resource)) return fail("glyph keys");
        } else
#endif
        if (!builder.add_glyph_outlines(scene.outlines, scene.segments, glyph_resource)) {
            return fail("glyph outlines");
        }
    }
    std::uint32_t color_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
    bool any_color = false;
    for (const auto& run : scene.runs) any_color = any_color || !run.color_glyphs.empty();
    if (any_color) {
        std::vector<progpu_native_scene_color_glyph_bitmap> records;
        std::vector<std::byte> pixels;
        // One record per (bitmap, rendered size) of the sheet's colour lines.
        for (const auto& run : scene.runs) {
            for (std::size_t slot = 0U; slot < run.color_glyphs.size(); ++slot) {
                const auto& bitmap = bitmaps[slot % bitmaps.size()];
                const float extent = run.line->size * sheet.scale;
                progpu_native_scene_color_glyph_bitmap record{};
                record.pixel_offset = pixels.size();
                record.width = bitmap.width;
                record.height = bitmap.height;
                record.row_bytes = bitmap.width * 4U;
                record.bear_x = 0.0F;
                record.bear_y = -std::round(extent * 0.85F);
                record.render_width = extent;
                record.render_height = extent;
                records.push_back(record);
                pixels.insert(pixels.end(), bitmap.rgba.begin(), bitmap.rgba.end());
            }
        }
        if (!builder.add_color_glyph_bitmaps(records, pixels, color_resource)) return fail("colour bitmaps");
    }
    std::map<std::pair<render_mode, std::uint32_t>, std::uint32_t> styles;
    std::uint32_t color_slot_base = 0U;
    for (const auto& run : scene.runs) {
        const auto& line = *run.line;
        std::uint32_t state = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (run.has_state) {
            auto value = semantic_scene_builder::identity_state();
            value.transform = run.state_transform;
            if (options.root_state) {
                // x' = x*m11 + y*m21 + m31: compose the run's state with the root.
                const auto& a = run.state_transform;
                const auto& b = options.root_transform;
                value.transform = {a.m11 * b.m11 + a.m12 * b.m21, a.m11 * b.m12 + a.m12 * b.m22,
                    a.m21 * b.m11 + a.m22 * b.m21, a.m21 * b.m12 + a.m22 * b.m22,
                    a.m31 * b.m11 + a.m32 * b.m21 + b.m31, a.m31 * b.m12 + a.m32 * b.m22 + b.m32};
            }
            if (!builder.add_state(value, state)) return fail("run state");
        }
        if (rgb) {
            if (!run.tiles.empty()) {
                progpu_native_scene_rgb_glyph_draw draw{};
                draw.struct_size = sizeof(draw);
                draw.glyph_count = static_cast<std::uint32_t>(run.tiles.size());
                draw.filter_model = PROGPU_NATIVE_RGB_GLYPH_FULL_PIXEL_BOX_8X8;
#if TQ_HAS_RGB_FIR5
                if (sheet.mode == render_mode::rgb_fir5) draw.filter_model = PROGPU_NATIVE_RGB_GLYPH_FIR5_8X8;
#endif
                draw.pixel_geometry = 1U;
                draw.gamma = 1.0F;
                draw.enhanced_contrast = 0.0F;
                draw.cleartype_level = 1.0F;
                draw.dpi_scale = sheet.scale;
                if (!builder.draw_rgb_glyph_run(glyph_resource, draw, run.tiles, full, state)) return fail("rgb run");
            }
        } else if (!run.glyphs.empty()) {
            const auto mode_key = std::make_pair(sheet.mode, line.transfer);
            auto found = styles.find(mode_key);
            std::uint32_t style_index = 0U;
            if (found == styles.end()) {
                progpu_native_scene_text_style style{};
                style.color = scene.foreground;
                style.text_rendering_mode = sheet.mode == render_mode::aliased ? PROGPU_NATIVE_SCENE_TEXT_ALIASED
                    : sheet.mode == render_mode::cleartype                     ? PROGPU_NATIVE_SCENE_TEXT_CLEARTYPE
                                                                               : PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE;
                style.coverage_transfer = line.transfer;
                if (!builder.add_text_style(style, style_index)) return fail("text style");
                styles.emplace(mode_key, style_index);
            } else {
                style_index = found->second;
            }
            if (!builder.draw_glyph_run(glyph_resource, run.glyphs, full, state, style_index)) return fail("glyph run");
        }
        if (!run.color_glyphs.empty()) {
            std::vector<progpu_native_positioned_glyph> glyphs = run.color_glyphs;
            for (std::size_t slot = 0U; slot < glyphs.size(); ++slot) {
                glyphs[slot].outline_index = color_slot_base + static_cast<std::uint32_t>(slot);
            }
            color_slot_base += static_cast<std::uint32_t>(glyphs.size());
            progpu_native_scene_text_style style{};
            style.color = {1, 1, 1, 1};
            style.text_rendering_mode = PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE;
            std::uint32_t style_index = 0U;
            if (!builder.add_text_style(style, style_index) ||
                !builder.draw_glyph_run(color_resource, glyphs, full, state, style_index)) {
                return fail("colour run");
            }
        }
    }
    if (rgb && !builder.pop_layer()) return fail("pop layer");
    if (options.root_state && !builder.restore()) return fail("root restore");
    if (!builder.build(stream)) return fail("build");
    return true;
}

#if TQ_HAS_GLYPH_KEYS
bool register_outlines(progpu_native_engine* engine, const sheet_scene& scene) {
    std::vector<progpu_native_registered_glyph_outline> outlines;
    outlines.reserve(scene.sources.size());
    for (const auto& source : scene.sources) {
        progpu_native_registered_glyph_outline outline{};
        outline.key.face = static_cast<std::uint64_t>(source.key.font + 1) * 64U +
            static_cast<std::uint64_t>(source.key.instance + 1);
        outline.key.glyph = source.key.glyph;
        outline.key.variant = 0U;
        outline.segment_offset = source.segment_offset;
        outline.segment_count = source.segment_count;
        outline.min_x = source.min_x;
        outline.min_y = source.min_y;
        outline.max_x = source.max_x;
        outline.max_y = source.max_y;
        outlines.push_back(outline);
    }
    return outlines.empty() || progpu_native_engine_register_glyph_outlines(engine, outlines.data(), outlines.size(),
        scene.segments.data(), scene.segments.size()) == PROGPU_NATIVE_STATUS_SUCCESS;
}
#endif

#if TQ_HAS_GROUPS
// A group delta: GROUP_ADD and GROUP_CONTENT records in the arena, fragments
// after them (the layout the engine's delta reader takes).
struct group_record_entry {
    std::uint32_t kind;
    progpu_native_scene_group_record record;
    std::vector<std::byte> fragment;
};

std::vector<std::byte> write_group_delta(const std::vector<group_record_entry>& entries, std::uint64_t scene_id,
    std::uint64_t generation) {
    progpu_native_scene_header header{};
    header.struct_size = sizeof(header);
    header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    header.flags = PROGPU_NATIVE_SCENE_FLAG_GROUP_DELTA;
    header.scene_id = scene_id;
    header.generation = generation;
    header.command_offset = sizeof(header);
    header.command_count = static_cast<std::uint32_t>(entries.size());
    header.command_stride = sizeof(progpu_native_scene_command);
    header.resource_offset = header.command_offset + header.command_count * header.command_stride;
    header.arena_offset = header.resource_offset;
    const std::size_t records_bytes = entries.size() * sizeof(progpu_native_scene_group_record);
    std::size_t fragment_bytes = 0U;
    for (const auto& entry : entries) fragment_bytes += (entry.fragment.size() + 15U) & ~std::size_t{15U};
    header.arena_size = static_cast<std::uint32_t>(records_bytes + fragment_bytes);
    header.total_size = header.arena_offset + header.arena_size;
    std::vector<std::byte> bytes(header.total_size);
    std::memcpy(bytes.data(), &header, sizeof(header));
    std::size_t fragment_at = header.arena_offset + records_bytes;
    for (std::size_t index = 0U; index < entries.size(); ++index) {
        auto record = entries[index].record;
        const auto& fragment = entries[index].fragment;
        if (!fragment.empty()) {
            record.fragment_offset = static_cast<std::uint32_t>(fragment_at);
            record.fragment_size = static_cast<std::uint32_t>(fragment.size());
            std::memcpy(bytes.data() + fragment_at, fragment.data(), fragment.size());
            fragment_at += (fragment.size() + 15U) & ~std::size_t{15U};
        }
        const std::size_t payload = header.arena_offset + index * sizeof(record);
        std::memcpy(bytes.data() + payload, &record, sizeof(record));
        progpu_native_scene_command command{};
        command.struct_size = sizeof(command);
        command.kind = entries[index].kind;
        command.command_id = index + 1U;
        command.state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        command.resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        command.payload_offset = static_cast<std::uint32_t>(payload);
        command.payload_size = sizeof(record);
        std::memcpy(bytes.data() + header.command_offset + index * sizeof(command), &command, sizeof(command));
    }
    return bytes;
}

group_record_entry group_add(std::uint64_t id, std::uint64_t parent, const progpu_native_affine_2d& transform) {
    group_record_entry entry{};
    entry.kind = PROGPU_NATIVE_SCENE_COMMAND_GROUP_ADD;
    entry.record.struct_size = sizeof(entry.record);
    entry.record.group_id = id;
    entry.record.parent_id = parent;
    entry.record.index = PROGPU_NATIVE_GROUP_APPEND;
    entry.record.properties.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM | PROGPU_NATIVE_GROUP_PROPERTY_CLIP |
        PROGPU_NATIVE_GROUP_PROPERTY_OPACITY;
    entry.record.properties.transform = transform;
    entry.record.properties.opacity = 1.0F;
    entry.record.properties.clip_kind = PROGPU_NATIVE_GROUP_CLIP_NONE;
    return entry;
}

group_record_entry group_content(std::uint64_t id, std::vector<std::byte> fragment) {
    group_record_entry entry{};
    entry.kind = PROGPU_NATIVE_SCENE_COMMAND_GROUP_CONTENT;
    entry.record.struct_size = sizeof(entry.record);
    entry.record.group_id = id;
    entry.fragment = std::move(fragment);
    return entry;
}
#endif

// ---------------------------------------------------------------------------
// Rendering

progpu_native_scene_frame make_frame(const render_target& target, float scale, const progpu_native_color& clear,
    std::uint64_t scene_id, std::uint64_t generation) {
    progpu_native_scene_frame frame{};
    frame.struct_size = sizeof(frame);
    frame.width = target.width;
    frame.height = target.height;
    frame.dpi_scale = scale;
    frame.target_view = reinterpret_cast<std::uintptr_t>(target.view);
    frame.clear_color = clear;
    frame.scene_id = scene_id;
    frame.generation = generation;
    return frame;
}

bool render_stream(progpu_native_engine* engine, const render_target& target, float scale,
    const progpu_native_color& clear, const std::vector<std::byte>& stream, std::vector<std::uint8_t>& pixels,
    const std::string& name) {
    progpu_native_scene_header header{};
    std::memcpy(&header, stream.data(), sizeof(header));
    progpu_native_scene_metrics metrics{};
    metrics.struct_size = sizeof(metrics);
    if (progpu_native_engine_update_scene(engine, stream.data(), stream.size(), &metrics) != PROGPU_NATIVE_STATUS_SUCCESS) {
        std::cerr << name << ": update failed: " << engine_error(engine) << '\n';
        return false;
    }
    auto frame = make_frame(target, scale, clear, header.scene_id, header.generation);
    progpu_native_scene_frame_metrics frame_metrics{};
    frame_metrics.struct_size = sizeof(frame_metrics);
    if (progpu_native_engine_render_scene(engine, &frame, &frame_metrics) != PROGPU_NATIVE_STATUS_SUCCESS) {
        std::cerr << name << ": render failed: " << engine_error(engine) << '\n';
        return false;
    }
    return target.read(pixels);
}

struct image_record {
    std::string name;
    std::uint32_t width = 0U;
    std::uint32_t height = 0U;
    std::uint64_t hash = 0U;
    std::vector<std::pair<std::string, std::string>> params;
};

struct invariant_record {
    std::string name;
    std::string reference;
    bool equal = false;
    std::size_t differing = 0U;
};

std::size_t count_differing(const std::vector<std::uint8_t>& a, const std::vector<std::uint8_t>& b) {
    if (a.size() != b.size()) return std::max(a.size(), b.size()) / 4U;
    std::size_t count = 0U;
    for (std::size_t index = 0U; index < a.size(); index += 4U) {
        if (std::memcmp(a.data() + index, b.data() + index, 4U) != 0) ++count;
    }
    return count;
}

// The image a translated draw of `plain` should give: `plain` at (dx, dy)
// physical pixels over the background. Every sheet's first pixel is its
// background, which is also the frame's clear colour.
std::vector<std::uint8_t> moved_expectation(const std::vector<std::uint8_t>& actual, std::uint32_t width,
    const std::vector<std::uint8_t>& plain, std::uint32_t plain_width, std::uint32_t plain_height, std::uint32_t dx,
    std::uint32_t dy) {
    std::vector<std::uint8_t> expected(actual.size());
    for (std::size_t index = 0U; index + 4U <= expected.size(); index += 4U) {
        std::memcpy(expected.data() + index, plain.data(), 4U);
    }
    for (std::uint32_t y = 0U; y < plain_height; ++y) {
        std::memcpy(expected.data() + (static_cast<std::size_t>(y + dy) * width + dx) * 4U,
            plain.data() + static_cast<std::size_t>(y) * plain_width * 4U, plain_width * 4U);
    }
    return expected;
}

std::string json_escape(const std::string& value) {
    std::string out;
    for (const char c : value) {
        if (c == '"' || c == '\\') out.push_back('\\');
        out.push_back(c);
    }
    return out;
}

} // namespace

int main(int argc, char** argv) {
    fs::path fonts_root;
    fs::path out_dir;
    std::string filter;
    bool shared_pass = true;
    bool list_only = false;
    for (int index = 1; index < argc; ++index) {
        const std::string_view argument = argv[index];
        if (argument == "--fonts" && index + 1 < argc) fonts_root = argv[++index];
        else if (argument == "--out" && index + 1 < argc) out_dir = argv[++index];
        else if (argument == "--filter" && index + 1 < argc) filter = argv[++index];
        else if (argument == "--no-shared") shared_pass = false;
        else if (argument == "--list") list_only = true;
        else {
            std::cerr << "usage: progpu_native_text_quality --fonts <repository root> --out <directory> "
                         "[--filter <substring>] [--no-shared] [--list]\n";
            return 2;
        }
    }
    if (fonts_root.empty() || (out_dir.empty() && !list_only)) {
        std::cerr << "--fonts and --out are required\n";
        return 2;
    }

    corpus_context context;
    const std::array<std::pair<const char*, const char*>, 4U> font_files{{
        {"inter", "src/ProGPU.Fonts.Inter/Fonts/Inter-Regular.ttf"},
        {"variable", "src/ProGPU.Fonts.Inter/Fonts/InterVariable.ttf"},
        {"cjk", "src/ProGPU.Fonts.Noto/Fonts/NotoSansCJKjp-Regular.otf"},
        {"symbols", "src/ProGPU.Fonts.Noto/Fonts/NotoSansSymbols2-Regular.ttf"}}};
    for (const auto& [id, relative] : font_files) {
        auto face = std::make_unique<font_face>();
        if (!load_font(fonts_root / relative, id, *face)) return 1;
        context.font_index[id] = static_cast<int>(context.fonts.size());
        context.fonts.push_back(std::move(face));
    }
    const int variable = context.font_index.at("variable");
    for (const float weight : {100.0F, 300.0F, 400.0F, 500.0F, 700.0F, 900.0F}) {
        auto coordinates = instance_coordinates(*context.fonts[static_cast<std::size_t>(variable)],
            {{tag('w', 'g', 'h', 't'), weight}});
        if (coordinates.empty()) {
            std::cerr << "the variable face has no axes\n";
            return 1;
        }
        context.instances.emplace_back(variable, std::move(coordinates));
    }

    std::vector<sheet_spec> sheets;
    build_corpus(context, sheets);
    if (!filter.empty()) {
        // Comma-separated substrings; a sheet is kept when its name holds any.
        std::vector<std::string> parts;
        for (std::size_t begin = 0U; begin <= filter.size();) {
            const std::size_t end = std::min(filter.find(',', begin), filter.size());
            if (end > begin) parts.push_back(filter.substr(begin, end - begin));
            begin = end + 1U;
        }
        std::erase_if(sheets, [&](const sheet_spec& sheet) {
            return std::none_of(parts.begin(), parts.end(),
                [&](const std::string& part) { return sheet.name.find(part) != std::string::npos; });
        });
    }
    if (list_only) {
        for (const auto& sheet : sheets) {
            std::cout << sheet.name << ' ' << static_cast<int>(std::ceil(sheet.width * sheet.scale)) << 'x'
                      << static_cast<int>(std::ceil(sheet.height * sheet.scale)) << '\n';
        }
        return 0;
    }

    gpu_context gpu;
    if (!create_gpu(gpu)) {
        std::cerr << "no WebGPU device\n";
        return 1;
    }
    const auto bitmaps = make_color_bitmaps();
    scene_composer composer(context);
    std::vector<image_record> images;
    std::vector<invariant_record> invariants;
    bool failed = false;
    const auto start = std::chrono::steady_clock::now();
    std::unique_ptr<progpu_native_engine, void (*)(progpu_native_engine*)> shared_engine(nullptr,
        progpu_native_engine_destroy);
    if (shared_pass) shared_engine.reset(create_engine(gpu, 0U));
    std::uint64_t shared_generation = 1U;

    // A failed invariant keeps the image it produced, under invariants/, for
    // the compare step to diff against the reference.
    const auto record_invariant = [&](const std::string& name, const std::string& reference,
                                      const std::vector<std::uint8_t>& expected,
                                      const std::vector<std::uint8_t>& actual, std::uint32_t width,
                                      std::uint32_t height) {
        invariant_record value{name, reference, expected == actual, count_differing(expected, actual)};
        if (!value.equal) {
            std::cerr << "INVARIANT FAILED " << name << " vs " << reference << ": " << value.differing
                      << " pixels differ\n";
            std::string file = name;
            std::replace(file.begin(), file.end(), '#', '.');
            write_png(out_dir / "invariants" / (file + ".png"), actual, width, height);
            if (reference.find('#') != std::string::npos) {
                // The reference is not one of the images: keep it too.
                write_png(out_dir / "invariants" / (file + ".reference.png"), expected, width, height);
            }
        }
        invariants.push_back(value);
    };

    for (const auto& sheet : sheets) {
        sheet_scene scene;
        if (!composer.compose(sheet, scene)) {
            failed = true;
            continue;
        }
        std::vector<std::byte> stream;
        build_options options{};
        if (!build_stream(sheet, scene, bitmaps, options, stream)) {
            failed = true;
            continue;
        }
        render_target target(gpu, scene.pixel_width, scene.pixel_height);
        if (target.view == nullptr) {
            std::cerr << sheet.name << ": no target " << scene.pixel_width << 'x' << scene.pixel_height << '\n';
            failed = true;
            continue;
        }
        std::unique_ptr<progpu_native_engine, void (*)(progpu_native_engine*)> engine(create_engine(gpu, 0U),
            progpu_native_engine_destroy);
        std::vector<std::uint8_t> cold;
        if (!engine || !render_stream(engine.get(), target, sheet.scale, scene.background, stream, cold, sheet.name)) {
            failed = true;
            continue;
        }
        const fs::path image_path = out_dir / (sheet.name + ".png");
        if (!write_png(image_path, cold, target.width, target.height)) {
            std::cerr << "could not write " << image_path << '\n';
            failed = true;
        }
        images.push_back({sheet.name, target.width, target.height, fnv1a(cold), sheet.params});

        // The same scene again on the same engine, as a new generation: the
        // kept atlas serves it.
        std::vector<std::byte> again;
        options.generation = 2U;
        std::vector<std::uint8_t> warm;
        if (build_stream(sheet, scene, bitmaps, options, again) &&
            render_stream(engine.get(), target, sheet.scale, scene.background, again, warm, sheet.name)) {
            record_invariant(sheet.name + "#warm", sheet.name, cold, warm, target.width, target.height);
        } else {
            failed = true;
        }

        if (shared_engine) {
            build_options shared_options{};
            shared_options.generation = ++shared_generation;
            std::vector<std::byte> shared_stream;
            std::vector<std::uint8_t> shared_pixels;
            if (build_stream(sheet, scene, bitmaps, shared_options, shared_stream) &&
                render_stream(shared_engine.get(), target, sheet.scale, scene.background, shared_stream, shared_pixels,
                    sheet.name)) {
                record_invariant(sheet.name + "#shared-engine", sheet.name, cold, shared_pixels, target.width, target.height);
            } else {
                failed = true;
            }
        }

#if TQ_HAS_GLYPH_KEYS
        const bool horizontal_grey = sheet.mode != render_mode::rgb && sheet.mode != render_mode::rgb_fir5;
        // Registered outlines named by key must draw what inline outlines draw.
        if (horizontal_grey && !scene.outlines.empty()) {
            std::unique_ptr<progpu_native_engine, void (*)(progpu_native_engine*)> keyed(create_engine(gpu, 0U),
                progpu_native_engine_destroy);
            build_options keyed_options{};
            keyed_options.source = glyph_source::registered_keys;
            std::vector<std::byte> keyed_stream;
            std::vector<std::uint8_t> keyed_pixels;
            if (keyed && register_outlines(keyed.get(), scene) &&
                build_stream(sheet, scene, bitmaps, keyed_options, keyed_stream) &&
                render_stream(keyed.get(), target, sheet.scale, scene.background, keyed_stream, keyed_pixels,
                    sheet.name + "#keys")) {
                record_invariant(sheet.name + "#glyph-keys", sheet.name, cold, keyed_pixels, target.width, target.height);
            } else {
                std::cerr << sheet.name << ": registered outlines did not render\n";
                failed = true;
            }
        }
#endif
        // The whole scene under a SAVE with an integral translation must give
        // the same pixels, moved. Scale 1.5 is left out: 16 x 8 logical pixels
        // are integral there too, but one translation per sheet is enough.
        constexpr float move_x = 16.0F, move_y = 8.0F;
        std::vector<std::uint8_t> moved_pixels;
        if (sheet.scale != 1.5F) {
            const auto dx = static_cast<std::uint32_t>(move_x * sheet.scale);
            const auto dy = static_cast<std::uint32_t>(move_y * sheet.scale);
            render_target moved_target(gpu, scene.pixel_width + dx, scene.pixel_height + dy);
            build_options moved_options{};
            moved_options.root_state = true;
            moved_options.root_transform = {1, 0, 0, 1, move_x, move_y};
            std::vector<std::byte> moved_stream;
            std::unique_ptr<progpu_native_engine, void (*)(progpu_native_engine*)> moved_engine(create_engine(gpu, 0U),
                progpu_native_engine_destroy);
            if (moved_engine && build_stream(sheet, scene, bitmaps, moved_options, moved_stream) &&
                render_stream(moved_engine.get(), moved_target, sheet.scale, scene.background, moved_stream,
                    moved_pixels, sheet.name + "#state-translation")) {
                record_invariant(sheet.name + "#state-translation", sheet.name + "#moved",
                    moved_expectation(moved_pixels, moved_target.width, cold, target.width, target.height, dx, dy),
                    moved_pixels, moved_target.width, moved_target.height);
            } else {
                failed = true;
            }
        }
#if TQ_HAS_GROUPS
        // Retained groups: the same content as a group (identity), under a
        // translated group, and nested. Each must equal the flattened stream:
        // the scene itself for the identity group (rendered again on an engine
        // with the case's flags), the scene under the SAVE translation above
        // for the others.
        if (sheet.scale != 1.5F) {
            struct group_case {
                const char* name;
                float dx, dy;
                bool nested;
                std::uint64_t flags;
            };
            std::vector<group_case> cases{{"identity", 0, 0, false, 0U}, {"translated", move_x, move_y, false, 0U},
                {"nested", move_x, move_y, true, 0U}};
#if TQ_HAS_GROUPS_BEFORE_ROOT
            cases.push_back({"nested-before-root", move_x, move_y, true, PROGPU_NATIVE_ENGINE_GROUPS_BEFORE_ROOT_PASS});
#endif
            for (const auto& value : cases) {
                const std::uint32_t width = scene.pixel_width + static_cast<std::uint32_t>(value.dx * sheet.scale);
                const std::uint32_t height = scene.pixel_height + static_cast<std::uint32_t>(value.dy * sheet.scale);
                render_target group_target(gpu, width, height);
                const bool translated = value.dx != 0.0F || value.dy != 0.0F;
                std::vector<std::uint8_t> flat_pixels;
                if (!translated) {
                    // The flattened stream on an engine with the same flags.
                    std::unique_ptr<progpu_native_engine, void (*)(progpu_native_engine*)> flat_engine(
                        create_engine(gpu, value.flags), progpu_native_engine_destroy);
                    if (!flat_engine || !render_stream(flat_engine.get(), group_target, sheet.scale, scene.background,
                                            stream, flat_pixels, sheet.name + "#flat")) {
                        failed = true;
                        continue;
                    }
                }
                std::vector<group_record_entry> entries;
                const progpu_native_affine_2d moved{1, 0, 0, 1, value.dx, value.dy};
                const progpu_native_affine_2d identity{1, 0, 0, 1, 0, 0};
                if (value.nested) {
                    entries.push_back(group_add(1U, 0U, moved));
                    entries.push_back(group_add(2U, 1U, identity));
                    entries.push_back(group_content(2U, stream));
                } else {
                    entries.push_back(group_add(1U, 0U, moved));
                    entries.push_back(group_content(1U, stream));
                }
                const auto delta = write_group_delta(entries, 0x5452U, 1U);
                std::unique_ptr<progpu_native_engine, void (*)(progpu_native_engine*)> group_engine(
                    create_engine(gpu, value.flags), progpu_native_engine_destroy);
                auto frame = make_frame(group_target, sheet.scale, scene.background, 0x5452U, 1U);
                progpu_native_scene_frame_metrics frame_metrics{};
                frame_metrics.struct_size = sizeof(frame_metrics);
                std::vector<std::uint8_t> group_pixels;
                if (!group_engine ||
                    progpu_native_engine_submit_scene_stream(group_engine.get(), &frame, delta.data(), delta.size(),
                        nullptr, &frame_metrics) != PROGPU_NATIVE_STATUS_SUCCESS ||
                    !group_target.read(group_pixels)) {
                    std::cerr << sheet.name << ": group frame failed: "
                              << (group_engine ? engine_error(group_engine.get()) : std::string("no engine")) << '\n';
                    failed = true;
                    continue;
                }
                const std::string group_name = "groups/" + std::string(value.name) + "/" + sheet.name;
                write_png(out_dir / (group_name + ".png"), group_pixels, width, height);
                auto params = sheet.params;
                params.emplace_back("groups", value.name);
                images.push_back({group_name, width, height, fnv1a(group_pixels), params});
                if (translated) {
                    record_invariant(group_name + "#flattened", sheet.name + "#state-translation", moved_pixels,
                        group_pixels, width, height);
                } else {
                    record_invariant(group_name + "#flattened", sheet.name + "#flattened", flat_pixels, group_pixels,
                        width, height);
                }
            }
        }
#endif
        std::cerr << "rendered " << sheet.name << ' ' << target.width << 'x' << target.height << '\n';
    }

    const auto seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - start).count();
    std::size_t failed_invariants = 0U;
    for (const auto& value : invariants) failed_invariants += value.equal ? 0U : 1U;

    fs::create_directories(out_dir);
    std::ofstream manifest(out_dir / "manifest.json", std::ios::trunc);
    manifest << "{\n  \"tool\": \"progpu_native_text_quality\",\n  \"format\": 1,\n"
             << "  \"adapter\": \"" << json_escape(gpu.adapter_name) << "\",\n"
             << "  \"features\": {\"groups\": " << TQ_HAS_GROUPS << ", \"groups_before_root\": "
             << TQ_HAS_GROUPS_BEFORE_ROOT << ", \"glyph_keys\": " << TQ_HAS_GLYPH_KEYS
             << ", \"rgb_fir5\": " << TQ_HAS_RGB_FIR5 << ", \"transfer_exponent\": " << TQ_HAS_TRANSFER_EXPONENT
             << "},\n  \"seconds\": " << seconds << ",\n  \"images\": [\n";
    for (std::size_t index = 0U; index < images.size(); ++index) {
        const auto& image = images[index];
        char hash[17];
        std::snprintf(hash, sizeof(hash), "%016llx", static_cast<unsigned long long>(image.hash));
        manifest << "    {\"name\": \"" << json_escape(image.name) << "\", \"file\": \"" << json_escape(image.name)
                 << ".png\", \"width\": " << image.width << ", \"height\": " << image.height << ", \"fnv1a\": \""
                 << hash << "\", \"params\": {";
        for (std::size_t p = 0U; p < image.params.size(); ++p) {
            manifest << (p ? ", " : "") << '"' << json_escape(image.params[p].first) << "\": \""
                     << json_escape(image.params[p].second) << '"';
        }
        manifest << "}}" << (index + 1U < images.size() ? "," : "") << '\n';
    }
    manifest << "  ],\n  \"invariants\": [\n";
    for (std::size_t index = 0U; index < invariants.size(); ++index) {
        const auto& value = invariants[index];
        manifest << "    {\"name\": \"" << json_escape(value.name) << "\", \"reference\": \""
                 << json_escape(value.reference) << "\", \"equal\": " << (value.equal ? "true" : "false")
                 << ", \"differing_pixels\": " << value.differing << "}" << (index + 1U < invariants.size() ? "," : "")
                 << '\n';
    }
    manifest << "  ]\n}\n";
    std::cerr << images.size() << " images, " << invariants.size() << " invariants (" << failed_invariants
              << " failed) in " << seconds << " s\n";
    if (failed) return 1;
    return failed_invariants == 0U ? 0 : 3;
}
