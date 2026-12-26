#include "progpu_native.h"
#include "progpu_native_sample_font.hpp"
#include "progpu_native_scene_builder.hpp"

#include <wgpu.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <iostream>
#include <string>
#include <thread>
#include <vector>

namespace {

struct device_request {
    WGPUDevice device = nullptr;
    std::atomic_bool complete{false};
};

struct map_request {
    WGPUBufferMapAsyncStatus status = WGPUBufferMapAsyncStatus_Unknown;
    std::atomic_bool complete{false};
};

constexpr auto gpu_async_timeout = std::chrono::seconds(30);

bool wait_for_gpu_callback(
    WGPUDevice device,
    const std::atomic_bool& complete,
    const char* operation) {
    const auto deadline = std::chrono::steady_clock::now() + gpu_async_timeout;
    while (!complete.load(std::memory_order_acquire)) {
        (void)wgpuDevicePoll(device, false, nullptr);
        if (complete.load(std::memory_order_acquire)) {
            return true;
        }
        if (std::chrono::steady_clock::now() >= deadline) {
            std::cerr << operation << " timed out after "
                      << gpu_async_timeout.count() << " seconds.\n";
            return false;
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    return true;
}

void on_device_requested(
    WGPURequestDeviceStatus status,
    WGPUDevice device,
    const char* message,
    void* userdata) {
    auto& request = *static_cast<device_request*>(userdata);
    if (status == WGPURequestDeviceStatus_Success) {
        request.device = device;
    } else {
        std::cerr << "WebGPU device request failed: "
                  << (message == nullptr ? "unknown error" : message)
                  << '\n';
    }
    request.complete.store(true, std::memory_order_release);
}

void on_device_lost(
    WGPUDeviceLostReason,
    const char* message,
    void*) {
    std::cerr << "WebGPU device lost: "
              << (message == nullptr ? "unknown error" : message)
              << '\n';
}

void on_uncaptured_error(
    WGPUErrorType,
    const char* message,
    void*) {
    std::cerr << "WebGPU validation error: "
              << (message == nullptr ? "unknown error" : message)
              << '\n';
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

WGPUBackendType platform_backend_type() {
#if defined(__APPLE__)
    return WGPUBackendType_Metal;
#elif defined(_WIN32)
    return WGPUBackendType_D3D12;
#else
    return WGPUBackendType_Vulkan;
#endif
}

const char* backend_name(WGPUBackendType backend) {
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

bool request_device(
    WGPUInstance instance,
    WGPUAdapter& adapter,
    WGPUDevice& device,
    WGPUQueue& queue,
    const std::string& adapter_filter) {
    std::cerr << "[ProGPUNative] enumerating platform adapters."
              << std::endl;
    WGPUInstanceEnumerateAdapterOptions adapter_options{};
    adapter_options.backends = platform_backends();
    const std::size_t adapter_count = wgpuInstanceEnumerateAdapters(
        instance,
        &adapter_options,
        nullptr);
    std::cerr << "[ProGPUNative] adapter count=" << adapter_count << '.'
              << std::endl;
    if (adapter_count == 0U) {
        std::cerr << "No requested WebGPU backend adapter was found.\n";
        return false;
    }
    std::vector<WGPUAdapter> adapters(adapter_count);
    const std::size_t written = wgpuInstanceEnumerateAdapters(
        instance,
        &adapter_options,
        adapters.data());
    std::cerr << "[ProGPUNative] enumerated " << written << " adapter(s)."
              << std::endl;
    if (written == 0U || adapters[0] == nullptr) {
        std::cerr << "WebGPU adapter enumeration failed.\n";
        return false;
    }
    auto to_native_adapter_type = [](WGPUAdapterType t) noexcept -> uint32_t {
        switch (t) {
            case WGPUAdapterType_DiscreteGPU: return PROGPU_NATIVE_ADAPTER_DISCRETE_GPU;
            case WGPUAdapterType_IntegratedGPU: return PROGPU_NATIVE_ADAPTER_INTEGRATED_GPU;
            case WGPUAdapterType_CPU: return PROGPU_NATIVE_ADAPTER_CPU;
            default: return PROGPU_NATIVE_ADAPTER_UNKNOWN;
        }
    };
    auto read_env_string = [](const char* name) -> std::string {
#ifdef _WIN32
        char* raw = nullptr;
        std::size_t length = 0U;
        if (_dupenv_s(&raw, &length, name) != 0 || raw == nullptr) {
            return {};
        }
        std::string value(raw);
        std::free(raw);
        return value;
#else
        const char* raw = std::getenv(name);
        return raw != nullptr ? std::string(raw) : std::string{};
#endif
    };
    auto normalize_env = [](std::string value) -> std::string {
        std::size_t start = 0U;
        while (start < value.size() &&
               (value[start] == ' ' || value[start] == '\t' || value[start] == '\r' || value[start] == '\n')) {
            ++start;
        }
        std::size_t end = value.size();
        while (end > start &&
               (value[end - 1U] == ' ' || value[end - 1U] == '\t' || value[end - 1U] == '\r' || value[end - 1U] == '\n')) {
            --end;
        }
        std::string out = value.substr(start, end - start);
        for (char& ch : out) {
            if (ch >= 'A' && ch <= 'Z') {
                ch = static_cast<char>(ch - 'A' + 'a');
            }
        }
        return out;
    };
    const std::string sw_env = normalize_env(read_env_string("PROGPU_SOFTWARE_ADAPTER"));
    const uint8_t force_fallback =
        (!sw_env.empty() && sw_env != "0" && sw_env != "false" && sw_env != "off" &&
         sw_env != "auto" && sw_env != "automatic" && sw_env != "disallow" &&
         sw_env != "disallow-software" && sw_env != "hardware-only" && sw_env != "none")
            ? 1U
            : 0U;
    uint32_t sw_pref = PROGPU_NATIVE_SOFTWARE_DRIVER_AUTO;
    std::string pref_env = normalize_env(read_env_string("PROGPU_SOFTWARE_DRIVER"));
    if (pref_env.empty()) {
        pref_env = sw_env;
    }
    if (!pref_env.empty()) {
        if (pref_env == "vrooom" || pref_env == "google-vrooom" || pref_env == "google_vrooom") {
            sw_pref = PROGPU_NATIVE_SOFTWARE_DRIVER_PREFER_VROOOM;
        } else if (pref_env == "lavapipe" || pref_env == "llvmpipe" ||
                   pref_env == "mesa" || pref_env == "mesa-lavapipe") {
            sw_pref = PROGPU_NATIVE_SOFTWARE_DRIVER_PREFER_LAVAPIPE;
        } else if (pref_env == "disallow" || pref_env == "disallow-software" ||
                   pref_env == "hardware-only" || pref_env == "none") {
            sw_pref = PROGPU_NATIVE_SOFTWARE_DRIVER_DISALLOW;
        }
    }

    std::size_t selected = written;
    if (!adapter_filter.empty()) {
        for (std::size_t index = 0U; index < written; ++index) {
            if (adapters[index] == nullptr) continue;
            WGPUAdapterProperties properties{};
            wgpuAdapterGetProperties(adapters[index], &properties);
            if (properties.name != nullptr && adapter_filter == properties.name) {
                selected = index;
                break;
            }
        }
    } else {
        int32_t best_score = -1;
        for (std::size_t index = 0U; index < written; ++index) {
            if (adapters[index] == nullptr) continue;
            WGPUAdapterProperties properties{};
            wgpuAdapterGetProperties(adapters[index], &properties);
            const int32_t score = progpu_native_adapter_score_candidate(
                to_native_adapter_type(properties.adapterType),
                properties.name,
                properties.driverDescription,
                0U,
                force_fallback,
                sw_pref);
            if (score > best_score) {
                best_score = score;
                selected = index;
            }
        }
    }
    for (std::size_t index = 0U; index < written; ++index) {
        if (index != selected && adapters[index] != nullptr) wgpuAdapterRelease(adapters[index]);
    }
    if (selected == written) {
        std::cerr << "Requested native sample adapter was not found: '"
                  << adapter_filter << "'.\n";
        return false;
    }
    adapter = adapters[selected];
    {
        WGPUAdapterProperties selected_props{};
        wgpuAdapterGetProperties(adapter, &selected_props);
        char tag[96]{};
        progpu_native_adapter_format_software_telemetry(
            to_native_adapter_type(selected_props.adapterType),
            selected_props.name,
            selected_props.driverDescription,
            0U,
            tag,
            sizeof(tag));
        std::cerr << "[ProGPUNative] selected adapter='"
                  << (selected_props.name ? selected_props.name : "")
                  << "' telemetry='" << tag << "'." << std::endl;
    }

    WGPUDeviceDescriptor descriptor{};
    descriptor.label = "ProGPU native sample device";
    descriptor.defaultQueue.label = "ProGPU native sample queue";
    descriptor.deviceLostCallback = on_device_lost;
    device_request request{};
    std::cerr << "[ProGPUNative] requesting WebGPU device." << std::endl;
    wgpuAdapterRequestDevice(
        adapter,
        &descriptor,
        on_device_requested,
        &request);
    std::cerr << "[ProGPUNative] device request returned." << std::endl;
    if (!request.complete.load(std::memory_order_acquire) ||
        request.device == nullptr) {
        std::cerr << "The wgpu-native ABI did not complete the device request.\n";
        return false;
    }
    device = request.device;
    wgpuDeviceSetUncapturedErrorCallback(
        device,
        on_uncaptured_error,
        nullptr);
    queue = wgpuDeviceGetQueue(device);
    return queue != nullptr;
}

std::uint32_t align_row_bytes(std::uint32_t value) {
    return (value + 255U) & ~255U;
}

bool write_ppm(
    const std::string& path,
    const std::uint8_t* pixels,
    std::uint32_t width,
    std::uint32_t height,
    std::uint32_t row_bytes) {
    std::ofstream output(path, std::ios::binary | std::ios::trunc);
    if (!output) {
        return false;
    }
    output << "P6\n" << width << ' ' << height << "\n255\n";
    for (std::uint32_t y = 0U; y < height; ++y) {
        const std::uint8_t* row = pixels + y * row_bytes;
        for (std::uint32_t x = 0U; x < width; ++x) {
            output.write(
                reinterpret_cast<const char*>(row + x * 4U),
                3);
        }
    }
    return output.good();
}

bool write_evidence(
    const std::string& path,
    const WGPUAdapterProperties& properties,
    const progpu_native_scene_frame_metrics& metrics,
    const char* hit_test_status,
    const std::string& capture_path) {
    std::ofstream output(path, std::ios::binary | std::ios::trunc);
    if (!output) {
        return false;
    }
    output << "backend=" << backend_name(properties.backendType) << '\n'
           << "adapter="
           << (properties.name == nullptr ? "unknown" : properties.name)
           << '\n'
           << "driver="
           << (properties.driverDescription == nullptr
               ? "unknown"
               : properties.driverDescription)
           << '\n'
           << "vendor_id=" << properties.vendorID << '\n'
           << "device_id=" << properties.deviceID << '\n'
           << "draw_calls=" << metrics.draw_call_count << '\n'
           << "vertex_upload_bytes=" << metrics.vertex_upload_bytes << '\n'
           << "gpu_hit_test=" << hit_test_status << '\n'
           << "capture=" << capture_path << '\n';
    return output.good();
}

bool has_expected_colors(
    const std::uint8_t* pixels,
    std::uint32_t row_bytes,
    bool requires_decoded_glyph) {
    const auto pixel = [&](std::uint32_t x, std::uint32_t y) {
        return pixels + y * row_bytes + x * 4U;
    };
    const std::uint8_t* blue = pixel(100U, 100U);
    const std::uint8_t* pad_start = pixel(300U, 180U);
    const std::uint8_t* inside_start = pixel(342U, 180U);
    const std::uint8_t* inside_end = pixel(498U, 180U);
    const std::uint8_t* pad_end = pixel(540U, 180U);
    const std::uint8_t* background = pixel(10U, 10U);
    const std::uint8_t* boolean_inside = pixel(204U, 12U);
    const std::uint8_t* boolean_hole = pixel(214U, 12U);
    const std::uint8_t* boolean_xor = pixel(244U, 12U);
    const std::uint8_t* binary_xor_left = pixel(285U, 12U);
    const std::uint8_t* binary_xor_overlap = pixel(295U, 12U);
    const std::uint8_t* binary_xor_right = pixel(305U, 12U);
    const std::uint8_t* ternary_xor_a = pixel(325U, 12U);
    const std::uint8_t* ternary_xor_ab = pixel(335U, 12U);
    const std::uint8_t* ternary_xor_abc = pixel(345U, 12U);
    const std::uint8_t* ternary_xor_bc = pixel(355U, 12U);
    const std::uint8_t* ternary_xor_c = pixel(365U, 12U);
    const std::uint8_t* quaternary_xor_a = pixel(385U, 12U);
    const std::uint8_t* quaternary_xor_ab = pixel(395U, 12U);
    const std::uint8_t* quaternary_xor_abc = pixel(405U, 12U);
    const std::uint8_t* quaternary_xor_abcd = pixel(415U, 12U);
    const std::uint8_t* quaternary_xor_bcd = pixel(425U, 12U);
    const std::uint8_t* quaternary_xor_cd = pixel(435U, 12U);
    const std::uint8_t* quaternary_xor_d = pixel(445U, 12U);
    const std::uint8_t* mixed_difference = pixel(465U, 12U);
    const std::uint8_t* mixed_gap = pixel(475U, 12U);
    const std::uint8_t* mixed_union_start = pixel(485U, 12U);
    const std::uint8_t* mixed_union_end = pixel(515U, 12U);
    const std::uint8_t* mixed_path_difference = pixel(465U, 44U);
    const std::uint8_t* mixed_path_gap = pixel(475U, 44U);
    const std::uint8_t* mixed_path_union = pixel(485U, 44U);
    const std::uint8_t* fractional_xor_left = pixel(540U, 12U);
    const std::uint8_t* fractional_xor_overlap = pixel(550U, 12U);
    const std::uint8_t* fractional_xor_right = pixel(570U, 12U);
    const std::uint8_t* winding_mask_cancelled = pixel(470U, 76U);
    const std::uint8_t* winding_mask_island = pixel(530U, 76U);
    const std::uint8_t* winding_path_cancelled = pixel(470U, 108U);
    const std::uint8_t* winding_path_island = pixel(530U, 108U);
    const std::uint8_t* nonzero_double_contour = pixel(580U, 76U);
    const std::uint8_t* even_odd_double_contour = pixel(580U, 108U);
    if (!(blue[2] > 180U && blue[0] < 100U &&
        pad_start[0] > 180U && pad_start[1] > 90U &&
        pad_start[2] < 80U &&
        inside_start[1] > 180U && inside_start[0] < 80U &&
        inside_end[1] > 180U && inside_end[2] > 180U &&
        pad_end[0] > 140U && pad_end[2] > 180U && pad_end[1] < 100U &&
        background[0] < 30U && background[1] < 30U &&
        boolean_inside[1] > 180U && boolean_inside[2] > 180U &&
        boolean_hole[0] < 30U && boolean_hole[1] < 30U &&
        boolean_xor[0] < 30U && boolean_xor[1] < 30U &&
        binary_xor_left[1] > 180U && binary_xor_left[2] > 180U &&
        binary_xor_overlap[0] < 30U &&
        binary_xor_overlap[1] < 30U &&
        binary_xor_right[1] > 180U && binary_xor_right[2] > 180U &&
        ternary_xor_a[1] > 180U && ternary_xor_a[2] > 180U &&
        ternary_xor_ab[0] < 30U && ternary_xor_ab[1] < 30U &&
        ternary_xor_abc[1] > 180U && ternary_xor_abc[2] > 180U &&
        ternary_xor_bc[0] < 30U && ternary_xor_bc[1] < 30U &&
        ternary_xor_c[1] > 180U && ternary_xor_c[2] > 180U &&
        quaternary_xor_a[1] > 180U && quaternary_xor_a[2] > 180U &&
        quaternary_xor_ab[0] < 30U && quaternary_xor_ab[1] < 30U &&
        quaternary_xor_abc[1] > 180U && quaternary_xor_abc[2] > 180U &&
        quaternary_xor_abcd[0] < 30U &&
        quaternary_xor_abcd[1] < 30U &&
        quaternary_xor_bcd[1] > 180U && quaternary_xor_bcd[2] > 180U &&
        quaternary_xor_cd[0] < 30U && quaternary_xor_cd[1] < 30U &&
        quaternary_xor_d[1] > 180U && quaternary_xor_d[2] > 180U &&
        mixed_difference[1] > 180U && mixed_difference[2] > 180U &&
        mixed_gap[0] < 30U && mixed_gap[1] < 30U &&
        mixed_union_start[1] > 180U && mixed_union_start[2] > 180U &&
        mixed_union_end[1] > 180U && mixed_union_end[2] > 180U &&
        mixed_path_difference[1] > 180U &&
        mixed_path_difference[2] > 180U &&
        mixed_path_gap[0] < 30U && mixed_path_gap[1] < 30U &&
        mixed_path_union[1] > 180U && mixed_path_union[2] > 180U &&
        fractional_xor_left[0] == 28U &&
        fractional_xor_left[1] == 108U &&
        fractional_xor_left[2] == 126U &&
        fractional_xor_overlap[0] < 30U &&
        fractional_xor_overlap[1] < 30U &&
        fractional_xor_right[0] == 28U &&
        fractional_xor_right[1] == 108U &&
        fractional_xor_right[2] == 126U &&
        winding_mask_cancelled[0] < 30U &&
        winding_mask_cancelled[1] < 30U &&
        winding_mask_island[1] > 180U &&
        winding_mask_island[2] > 180U &&
        winding_path_cancelled[0] < 30U &&
        winding_path_cancelled[1] < 30U &&
        winding_path_island[1] > 180U &&
        winding_path_island[2] > 180U &&
        nonzero_double_contour[1] > 180U &&
        nonzero_double_contour[2] > 180U &&
        even_odd_double_contour[0] < 30U &&
        even_odd_double_contour[1] < 30U)) {
        const auto print_pixel = [](const char* name,
                                    const std::uint8_t* value) {
            std::cerr << name << "="
                      << static_cast<unsigned int>(value[0]) << ","
                      << static_cast<unsigned int>(value[1]) << ","
                      << static_cast<unsigned int>(value[2]) << ","
                      << static_cast<unsigned int>(value[3]) << " ";
        };
        std::cerr << "Native sample color evidence mismatch: ";
        print_pixel("blue", blue);
        print_pixel("pad-start", pad_start);
        print_pixel("inside-start", inside_start);
        print_pixel("inside-end", inside_end);
        print_pixel("pad-end", pad_end);
        print_pixel("background", background);
        print_pixel("boolean-inside", boolean_inside);
        print_pixel("boolean-hole", boolean_hole);
        print_pixel("boolean-xor", boolean_xor);
        print_pixel("binary-xor-left", binary_xor_left);
        print_pixel("binary-xor-overlap", binary_xor_overlap);
        print_pixel("binary-xor-right", binary_xor_right);
        print_pixel("ternary-xor-a", ternary_xor_a);
        print_pixel("ternary-xor-ab", ternary_xor_ab);
        print_pixel("ternary-xor-abc", ternary_xor_abc);
        print_pixel("ternary-xor-bc", ternary_xor_bc);
        print_pixel("ternary-xor-c", ternary_xor_c);
        print_pixel("quaternary-xor-a", quaternary_xor_a);
        print_pixel("quaternary-xor-ab", quaternary_xor_ab);
        print_pixel("quaternary-xor-abc", quaternary_xor_abc);
        print_pixel("quaternary-xor-abcd", quaternary_xor_abcd);
        print_pixel("quaternary-xor-bcd", quaternary_xor_bcd);
        print_pixel("quaternary-xor-cd", quaternary_xor_cd);
        print_pixel("quaternary-xor-d", quaternary_xor_d);
        print_pixel("mixed-difference", mixed_difference);
        print_pixel("mixed-gap", mixed_gap);
        print_pixel("mixed-union-start", mixed_union_start);
        print_pixel("mixed-union-end", mixed_union_end);
        print_pixel("mixed-path-difference", mixed_path_difference);
        print_pixel("mixed-path-gap", mixed_path_gap);
        print_pixel("mixed-path-union", mixed_path_union);
        print_pixel("fractional-xor-left", fractional_xor_left);
        print_pixel("fractional-xor-overlap", fractional_xor_overlap);
        print_pixel("fractional-xor-right", fractional_xor_right);
        print_pixel("winding-mask-cancelled", winding_mask_cancelled);
        print_pixel("winding-mask-island", winding_mask_island);
        print_pixel("winding-path-cancelled", winding_path_cancelled);
        print_pixel("winding-path-island", winding_path_island);
        print_pixel("nonzero-double-contour", nonzero_double_contour);
        print_pixel("even-odd-double-contour", even_odd_double_contour);
        std::cerr << '\n';
        return false;
    }
    std::cout << "[ProGPUNativeGradient] pad-start="
              << static_cast<unsigned int>(pad_start[0]) << ","
              << static_cast<unsigned int>(pad_start[1]) << ","
              << static_cast<unsigned int>(pad_start[2])
              << " inside-start="
              << static_cast<unsigned int>(inside_start[0]) << ","
              << static_cast<unsigned int>(inside_start[1]) << ","
              << static_cast<unsigned int>(inside_start[2])
              << " inside-end="
              << static_cast<unsigned int>(inside_end[0]) << ","
              << static_cast<unsigned int>(inside_end[1]) << ","
              << static_cast<unsigned int>(inside_end[2])
              << " pad-end="
              << static_cast<unsigned int>(pad_end[0]) << ","
              << static_cast<unsigned int>(pad_end[1]) << ","
              << static_cast<unsigned int>(pad_end[2]) << '\n';
    std::cout << "[ProGPUNativeBoolean] inside="
              << static_cast<unsigned int>(boolean_inside[0]) << ","
              << static_cast<unsigned int>(boolean_inside[1]) << ","
              << static_cast<unsigned int>(boolean_inside[2])
              << " difference-hole="
              << static_cast<unsigned int>(boolean_hole[0]) << ","
              << static_cast<unsigned int>(boolean_hole[1]) << ","
              << static_cast<unsigned int>(boolean_hole[2])
              << " xor-island="
              << static_cast<unsigned int>(boolean_xor[0]) << ","
              << static_cast<unsigned int>(boolean_xor[1]) << ","
              << static_cast<unsigned int>(boolean_xor[2])
              << " binary-left="
              << static_cast<unsigned int>(binary_xor_left[0]) << ","
              << static_cast<unsigned int>(binary_xor_left[1]) << ","
              << static_cast<unsigned int>(binary_xor_left[2])
              << " binary-overlap="
              << static_cast<unsigned int>(binary_xor_overlap[0]) << ","
              << static_cast<unsigned int>(binary_xor_overlap[1]) << ","
              << static_cast<unsigned int>(binary_xor_overlap[2])
              << " binary-right="
              << static_cast<unsigned int>(binary_xor_right[0]) << ","
              << static_cast<unsigned int>(binary_xor_right[1]) << ","
              << static_cast<unsigned int>(binary_xor_right[2])
              << " ternary-a="
              << static_cast<unsigned int>(ternary_xor_a[0]) << ","
              << static_cast<unsigned int>(ternary_xor_a[1]) << ","
              << static_cast<unsigned int>(ternary_xor_a[2])
              << " ternary-ab="
              << static_cast<unsigned int>(ternary_xor_ab[0]) << ","
              << static_cast<unsigned int>(ternary_xor_ab[1]) << ","
              << static_cast<unsigned int>(ternary_xor_ab[2])
              << " ternary-abc="
              << static_cast<unsigned int>(ternary_xor_abc[0]) << ","
              << static_cast<unsigned int>(ternary_xor_abc[1]) << ","
              << static_cast<unsigned int>(ternary_xor_abc[2])
              << " ternary-bc="
              << static_cast<unsigned int>(ternary_xor_bc[0]) << ","
              << static_cast<unsigned int>(ternary_xor_bc[1]) << ","
              << static_cast<unsigned int>(ternary_xor_bc[2])
              << " ternary-c="
              << static_cast<unsigned int>(ternary_xor_c[0]) << ","
              << static_cast<unsigned int>(ternary_xor_c[1]) << ","
              << static_cast<unsigned int>(ternary_xor_c[2])
              << " quaternary-a="
              << static_cast<unsigned int>(quaternary_xor_a[0]) << ","
              << static_cast<unsigned int>(quaternary_xor_a[1]) << ","
              << static_cast<unsigned int>(quaternary_xor_a[2])
              << " quaternary-ab="
              << static_cast<unsigned int>(quaternary_xor_ab[0]) << ","
              << static_cast<unsigned int>(quaternary_xor_ab[1]) << ","
              << static_cast<unsigned int>(quaternary_xor_ab[2])
              << " quaternary-abc="
              << static_cast<unsigned int>(quaternary_xor_abc[0]) << ","
              << static_cast<unsigned int>(quaternary_xor_abc[1]) << ","
              << static_cast<unsigned int>(quaternary_xor_abc[2])
              << " quaternary-abcd="
              << static_cast<unsigned int>(quaternary_xor_abcd[0]) << ","
              << static_cast<unsigned int>(quaternary_xor_abcd[1]) << ","
              << static_cast<unsigned int>(quaternary_xor_abcd[2])
              << " quaternary-bcd="
              << static_cast<unsigned int>(quaternary_xor_bcd[0]) << ","
              << static_cast<unsigned int>(quaternary_xor_bcd[1]) << ","
              << static_cast<unsigned int>(quaternary_xor_bcd[2])
              << " quaternary-cd="
              << static_cast<unsigned int>(quaternary_xor_cd[0]) << ","
              << static_cast<unsigned int>(quaternary_xor_cd[1]) << ","
              << static_cast<unsigned int>(quaternary_xor_cd[2])
              << " quaternary-d="
              << static_cast<unsigned int>(quaternary_xor_d[0]) << ","
              << static_cast<unsigned int>(quaternary_xor_d[1]) << ","
              << static_cast<unsigned int>(quaternary_xor_d[2])
              << " mixed-difference="
              << static_cast<unsigned int>(mixed_difference[0]) << ","
              << static_cast<unsigned int>(mixed_difference[1]) << ","
              << static_cast<unsigned int>(mixed_difference[2])
              << " mixed-gap="
              << static_cast<unsigned int>(mixed_gap[0]) << ","
              << static_cast<unsigned int>(mixed_gap[1]) << ","
              << static_cast<unsigned int>(mixed_gap[2])
              << " mixed-union-start="
              << static_cast<unsigned int>(mixed_union_start[0]) << ","
              << static_cast<unsigned int>(mixed_union_start[1]) << ","
              << static_cast<unsigned int>(mixed_union_start[2])
              << " mixed-union-end="
              << static_cast<unsigned int>(mixed_union_end[0]) << ","
              << static_cast<unsigned int>(mixed_union_end[1]) << ","
              << static_cast<unsigned int>(mixed_union_end[2])
              << " mixed-path-difference="
              << static_cast<unsigned int>(mixed_path_difference[0]) << ","
              << static_cast<unsigned int>(mixed_path_difference[1]) << ","
              << static_cast<unsigned int>(mixed_path_difference[2])
              << " mixed-path-gap="
              << static_cast<unsigned int>(mixed_path_gap[0]) << ","
              << static_cast<unsigned int>(mixed_path_gap[1]) << ","
              << static_cast<unsigned int>(mixed_path_gap[2])
              << " mixed-path-union="
              << static_cast<unsigned int>(mixed_path_union[0]) << ","
              << static_cast<unsigned int>(mixed_path_union[1]) << ","
              << static_cast<unsigned int>(mixed_path_union[2])
              << " fractional-xor-left="
              << static_cast<unsigned int>(fractional_xor_left[0]) << ","
              << static_cast<unsigned int>(fractional_xor_left[1]) << ","
              << static_cast<unsigned int>(fractional_xor_left[2])
              << " fractional-xor-overlap="
              << static_cast<unsigned int>(fractional_xor_overlap[0]) << ","
              << static_cast<unsigned int>(fractional_xor_overlap[1]) << ","
              << static_cast<unsigned int>(fractional_xor_overlap[2])
              << " fractional-xor-right="
              << static_cast<unsigned int>(fractional_xor_right[0]) << ","
              << static_cast<unsigned int>(fractional_xor_right[1]) << ","
              << static_cast<unsigned int>(fractional_xor_right[2])
              << " winding-mask-cancelled="
              << static_cast<unsigned int>(winding_mask_cancelled[0]) << ","
              << static_cast<unsigned int>(winding_mask_cancelled[1]) << ","
              << static_cast<unsigned int>(winding_mask_cancelled[2])
              << " winding-mask-island="
              << static_cast<unsigned int>(winding_mask_island[0]) << ","
              << static_cast<unsigned int>(winding_mask_island[1]) << ","
              << static_cast<unsigned int>(winding_mask_island[2])
              << " winding-path-cancelled="
              << static_cast<unsigned int>(winding_path_cancelled[0]) << ","
              << static_cast<unsigned int>(winding_path_cancelled[1]) << ","
              << static_cast<unsigned int>(winding_path_cancelled[2])
              << " winding-path-island="
              << static_cast<unsigned int>(winding_path_island[0]) << ","
              << static_cast<unsigned int>(winding_path_island[1]) << ","
              << static_cast<unsigned int>(winding_path_island[2])
              << " nonzero-double-contour="
              << static_cast<unsigned int>(nonzero_double_contour[0]) << ","
              << static_cast<unsigned int>(nonzero_double_contour[1]) << ","
              << static_cast<unsigned int>(nonzero_double_contour[2])
              << " even-odd-double-contour="
              << static_cast<unsigned int>(even_odd_double_contour[0]) << ","
              << static_cast<unsigned int>(even_odd_double_contour[1]) << ","
              << static_cast<unsigned int>(even_odd_double_contour[2]) << '\n';
    if (!requires_decoded_glyph) {
        return true;
    }
    std::uint32_t yellow_coverage_pixels = 0U;
    for (std::uint32_t y = 230U; y < 300U; ++y) {
        for (std::uint32_t x = 68U; x < 116U; ++x) {
            const std::uint8_t* glyph_pixel = pixel(x, y);
            if (glyph_pixel[0] > 70U &&
                glyph_pixel[1] > 55U &&
                glyph_pixel[2] < 40U) {
                ++yellow_coverage_pixels;
            }
        }
    }
    return yellow_coverage_pixels >= 24U;
}

bool verify_retained_gpu_hit_test(
    progpu_native_engine* engine,
    WGPUDevice device) {
    progpu_native_hit_test_query query{};
    query.point = {80.0F, 80.0F};
    query.region_max = query.point;
    query.root_node_index = 0U;
    query.flags = 1U;
    std::uint64_t token = 0U;
    const auto begin_status = progpu_native_engine_begin_hit_test(
            engine,
            &query,
            &token);
    if (begin_status != PROGPU_NATIVE_STATUS_SUCCESS || token == 0U) {
        std::cerr << "GPU hit-test begin status="
                  << static_cast<int>(begin_status)
                  << " token=" << token << '\n';
        return false;
    }

    std::array<progpu_native_hit_test_result, 1U> hits{};
    progpu_native_hit_test_result summary{};
    std::uint32_t hit_count = 0U;
    std::uint8_t complete = 0U;
    const auto deadline = std::chrono::steady_clock::now() + gpu_async_timeout;
    while (complete == 0U) {
        const auto poll_status = progpu_native_engine_poll_hit_test(
                engine,
                token,
                hits.data(),
                static_cast<std::uint32_t>(hits.size()),
                &hit_count,
                &summary,
                &complete);
        if (poll_status != PROGPU_NATIVE_STATUS_SUCCESS) {
            std::cerr << "GPU hit-test poll status="
                      << static_cast<int>(poll_status) << '\n';
            return false;
        }
        if (complete == 0U) {
            (void)wgpuDevicePoll(device, false, nullptr);
            if (std::chrono::steady_clock::now() >= deadline) {
                std::cerr << "GPU hit testing timed out after "
                          << gpu_async_timeout.count() << " seconds.\n";
                return false;
            }
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        }
    }
    const bool passed = summary.hit == 1U &&
        summary.candidate_count == 1U &&
        summary.nodes_visited == 1U && summary.precise_tests == 1U &&
        hit_count == 1U && hits[0U].hit != 0U && hits[0U].id == 501 &&
        hits[0U].primitive_index == 0U;
    if (!passed) {
        std::cerr << "GPU hit-test result: summary(hit=" << summary.hit
                  << ", id=" << summary.id
                  << ", primitive=" << summary.primitive_index
                  << ", candidates=" << summary.candidate_count
                  << ", nodes=" << summary.nodes_visited
                  << ", precise=" << summary.precise_tests
                  << "), count=" << hit_count
                  << ", first(hit=" << hits[0U].hit
                  << ", id=" << hits[0U].id
                  << ", primitive=" << hits[0U].primitive_index
                  << ")\n";
    }
    return passed;
}

} // namespace

int main(int argc, char** argv) {
    const std::string output_path = argc > 1
        ? argv[1]
        : "progpu-native-sample.ppm";
    const std::string evidence_path = argc > 2 ? argv[2] : std::string{};
    const std::string font_path = argc > 3 ? argv[3] : std::string{};
    const std::string adapter_filter = argc > 4 ? argv[4] : std::string{};

    WGPUInstanceExtras extras{};
    extras.chain.sType = static_cast<WGPUSType>(WGPUSType_InstanceExtras);
    extras.backends = platform_backends();
    // Bit 3 = WGPUInstanceFlag_AllowUnderlyingNoncompliantAdapter in wgpu-native.
    constexpr auto kAllowUnderlyingNoncompliantAdapter =
        static_cast<decltype(extras.flags)>(1U << 3);
    extras.flags = WGPUInstanceFlag_Validation | kAllowUnderlyingNoncompliantAdapter;
    WGPUInstanceDescriptor instance_descriptor{};
    instance_descriptor.nextInChain = &extras.chain;
    std::cerr << "[ProGPUNative] creating WebGPU instance." << std::endl;
    WGPUInstance instance = wgpuCreateInstance(&instance_descriptor);
    std::cerr << "[ProGPUNative] WebGPU instance creation returned."
              << std::endl;
    if (instance == nullptr) {
        std::cerr << "Could not create the wgpu-native instance.\n";
        return EXIT_FAILURE;
    }

    WGPUAdapter adapter = nullptr;
    WGPUDevice device = nullptr;
    WGPUQueue queue = nullptr;
    if (!request_device(instance, adapter, device, queue, adapter_filter)) {
        wgpuInstanceRelease(instance);
        return EXIT_FAILURE;
    }
    WGPUAdapterProperties adapter_properties{};
    wgpuAdapterGetProperties(adapter, &adapter_properties);
    const std::string adapter_name = adapter_properties.name == nullptr
        ? "unknown"
        : adapter_properties.name;
    const bool is_d3d12_adapter =
        adapter_properties.backendType == WGPUBackendType_D3D12;
    const bool defer_software_d3d12_hit_test = is_d3d12_adapter &&
        adapter_name == "Microsoft Basic Render Driver";
    // The Parallels WDDM adapter currently stalls while creating/executing the
    // retained hit-test compute pipeline. Keep D3D12 render/readback coverage
    // live and publish the deferral in the provider evidence file.
    const bool defer_virtualized_d3d12_hit_test = is_d3d12_adapter &&
        adapter_name.find("Parallels Display Adapter") != std::string::npos;
    const bool defer_d3d12_hit_test =
        defer_software_d3d12_hit_test ||
        defer_virtualized_d3d12_hit_test;
    const char* hit_test_status = defer_software_d3d12_hit_test
        ? "deferred-software-adapter"
        : defer_virtualized_d3d12_hit_test
            ? "deferred-parallels-adapter"
            : "passed";
    if (adapter_properties.backendType != platform_backend_type()) {
        std::cerr << "Expected " << backend_name(platform_backend_type())
                  << " but selected "
                  << backend_name(adapter_properties.backendType) << ".\n";
        return EXIT_FAILURE;
    }
    std::cerr << "[ProGPUNative] selected "
              << backend_name(adapter_properties.backendType)
              << " adapter '" << adapter_name << "'." << std::endl;

    constexpr std::uint32_t width = 640U;
    constexpr std::uint32_t height = 360U;
    WGPUTextureDescriptor target_descriptor{};
    target_descriptor.label = "ProGPU native sample target";
    target_descriptor.usage =
        WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
    target_descriptor.dimension = WGPUTextureDimension_2D;
    target_descriptor.size = {width, height, 1U};
    target_descriptor.format = WGPUTextureFormat_RGBA8Unorm;
    target_descriptor.mipLevelCount = 1U;
    target_descriptor.sampleCount = 1U;
    WGPUTexture target = wgpuDeviceCreateTexture(device, &target_descriptor);
    WGPUTextureView target_view = target == nullptr
        ? nullptr
        : wgpuTextureCreateView(target, nullptr);
    if (target_view == nullptr) {
        std::cerr << "Could not create the native sample target.\n";
        return EXIT_FAILURE;
    }

    progpu_native_engine_options options{};
    options.struct_size = sizeof(options);
    options.abi_version = PROGPU_NATIVE_ABI_VERSION;
    options.backend_abi =
        PROGPU_NATIVE_BACKEND_ABI_WGPU_NATIVE_2024_05;
    options.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM;
    options.device = reinterpret_cast<std::uintptr_t>(device);
    options.queue = reinterpret_cast<std::uintptr_t>(queue);
    {
        bool no_compute_fallback = false;
#if defined(_WIN32)
        char* no_compute_env = nullptr;
        std::size_t no_compute_env_len = 0U;
        if (_dupenv_s(&no_compute_env, &no_compute_env_len,
                      "PROGPU_NATIVE_NO_COMPUTE_RASTER_FALLBACK") == 0 &&
            no_compute_env != nullptr) {
            no_compute_fallback = no_compute_env[0] == '1';
            std::free(no_compute_env);
        }
#else
        if (const char* no_compute_env =
                std::getenv("PROGPU_NATIVE_NO_COMPUTE_RASTER_FALLBACK");
            no_compute_env != nullptr && no_compute_env[0] == '1') {
            no_compute_fallback = true;
        }
#endif
        if (no_compute_fallback) {
            options.flags |= PROGPU_NATIVE_ENGINE_NO_COMPUTE_RASTER_FALLBACK;
        }
    }
    progpu_native_engine* engine = nullptr;
    const progpu_native_status create_status =
        progpu_native_engine_create(&options, &engine);
    if (create_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        std::cerr << "Could not create ProGPU native engine: "
                  << static_cast<int>(create_status) << '\n';
        return EXIT_FAILURE;
    }

    progpu::native::semantic_scene_builder scene_builder(501U, 1U);
    if (!scene_builder.reserve(16U, 16U, 12288U)) {
        std::cerr << "Could not reserve the native retained scene builder.\n";
        return EXIT_FAILURE;
    }
    std::array<std::uint32_t, 6U> brush_indices{};
    const auto identity =
        progpu::native::semantic_scene_builder::identity_transform();
    const std::array pad_gradient_stops{
        progpu_native_scene_gradient_stop{
            {0.0F, 1.0F, 0.0F, 1.0F}, 0.0F, 0U, 0U, 0U},
        progpu_native_scene_gradient_stop{
            {0.0F, 1.0F, 1.0F, 1.0F}, 1.0F, 0U, 0U, 0U}};
    progpu_native_scene_brush pad_gradient{};
    pad_gradient.type = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT;
    pad_gradient.opacity = 1.0F;
    pad_gradient.start_point = {340.0F, 0.0F};
    pad_gradient.end_point = {500.0F, 0.0F};
    pad_gradient.stop_count = static_cast<std::uint32_t>(
        pad_gradient_stops.size());
    pad_gradient.spread_method =
        static_cast<std::uint32_t>(PROGPU_NATIVE_SCENE_GRADIENT_PAD) |
        PROGPU_NATIVE_SCENE_GRADIENT_PAD_OUTSIDE_COLORS;
    pad_gradient.color_interpolation_mode =
        PROGPU_NATIVE_SCENE_GRADIENT_INTERPOLATE_SRGB;
    pad_gradient.colors[0] = {0.98F, 0.52F, 0.08F, 1.0F};
    pad_gradient.colors[1] = {0.72F, 0.20F, 0.96F, 1.0F};
    pad_gradient.coordinate_transform0[0] = 1.0F;
    pad_gradient.coordinate_transform1[1] = 1.0F;
    if (!scene_builder.add_solid_brush(
            {0.08F, 0.42F, 0.95F, 1.0F}, 1.0F, brush_indices[0]) ||
        !scene_builder.add_brush(
            pad_gradient, pad_gradient_stops, brush_indices[1]) ||
        !scene_builder.add_solid_brush(
            {0.20F, 0.82F, 0.48F, 1.0F}, 0.90F, brush_indices[2]) ||
        !scene_builder.add_solid_brush(
            {0.20F, 0.82F, 0.95F, 1.0F}, 1.0F, brush_indices[3]) ||
        !scene_builder.add_solid_brush(
            {0.72F, 0.34F, 0.96F, 1.0F}, 1.0F, brush_indices[4]) ||
        !scene_builder.add_solid_brush(
            {0.02F, 0.024F, 0.039F, 1.0F}, 1.0F, brush_indices[5])) {
        std::cerr << "Could not record native retained brushes.\n";
        return EXIT_FAILURE;
    }
    progpu_native_scene_layer_mask scene_mask{};
    scene_mask.bounds = {36.0F, 36.0F, 600.0F, 314.0F};
    scene_mask.transform = identity;
    for (std::size_t index = 0U; index < 4U; ++index) {
        scene_mask.corner_radii_x[index] = 18.0F;
        scene_mask.corner_radii_y[index] = 18.0F;
    }
    scene_mask.opacity = 1.0F;
    progpu_native_group_effect drop_shadow{};
    drop_shadow.kind = PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW;
    drop_shadow.revision = 1U;
    drop_shadow.sigma_x = 2.0F;
    drop_shadow.sigma_y = 2.0F;
    drop_shadow.offset_x = 5.0F;
    drop_shadow.offset_y = 5.0F;
    drop_shadow.color_r = 0.0F;
    drop_shadow.color_g = 0.0F;
    drop_shadow.color_b = 0.0F;
    drop_shadow.color_a = 0.65F;
    std::uint32_t scene_mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t scene_effect_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_rounded_rectangle_mask(
            scene_mask,
            scene_mask_index) ||
        !scene_builder.add_effect_chain(
            std::span<const progpu_native_group_effect>(&drop_shadow, 1U),
            1U,
            scene_effect_index)) {
        std::cerr << "Could not record native retained layer resources.\n";
        return EXIT_FAILURE;
    }
    progpu_native_scene_layer scene_layer{};
    scene_layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    scene_layer.bounds = {32.0F, 32.0F, 608.0F, 324.0F};
    scene_layer.opacity = 1.0F;
    scene_layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    scene_layer.mask_resource_index = scene_mask_index;
    scene_layer.effect_resource_index = scene_effect_index;
    scene_layer.content_revision = 1U;
    scene_layer.composite_revision = 1U;
    if (!scene_builder.push_layer(scene_layer)) {
        std::cerr << "Could not begin the native retained layer.\n";
        return EXIT_FAILURE;
    }
    const std::array primitives{
        progpu_native_analytic_primitive{
            PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 0U,
            48.0F, 48.0F, 180.0F, 120.0F, 0.0F, 0.0F,
            {1.0F, 1.0F, 1.0F, 1.0F}, identity},
        progpu_native_analytic_primitive{
            PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 0U,
            280.0F, 64.0F, 280.0F, 132.0F, 0.0F, 0.0F,
            {1.0F, 1.0F, 1.0F, 1.0F}, identity},
        progpu_native_analytic_primitive{
            PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, 0U,
            128.0F, 224.0F, 384.0F, 72.0F, 12.0F, 0.0F,
            {1.0F, 1.0F, 1.0F, 1.0F}, identity}};
    if (!scene_builder.draw_analytic(
            primitives,
            std::span<const std::uint32_t>(brush_indices.data(), 3U),
            {48.0F, 48.0F, 512.0F, 248.0F})) {
        std::cerr << "Could not record native retained primitives.\n";
        return EXIT_FAILURE;
    }
    progpu_native_geometry_primitive separator{};
    separator.kind = PROGPU_NATIVE_GEOMETRY_LINE;
    separator.p0 = {48.0F, 204.0F};
    separator.p1 = {560.0F, 204.0F};
    separator.stroke_thickness = 3.0F;
    separator.color = {1.0F, 1.0F, 1.0F, 1.0F};
    separator.transform = identity;
    if (!scene_builder.draw_geometry(
            std::span<const progpu_native_geometry_primitive>(
                &separator,
                1U),
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {46.0F, 200.0F, 516.0F, 8.0F})) {
        std::cerr << "Could not record native retained geometry.\n";
        return EXIT_FAILURE;
    }
    const std::array native_stroke_points{
        progpu_native_point{64.0F, 326.0F},
        progpu_native_point{196.0F, 310.0F},
        progpu_native_point{332.0F, 334.0F},
        progpu_native_point{548.0F, 314.0F}};
    const std::array native_stroke_dashes{8.0, 4.0};
    progpu_native_scene_stroke native_stroke{};
    native_stroke.struct_size = sizeof(native_stroke);
    native_stroke.kind = PROGPU_NATIVE_SCENE_STROKE_POLYLINE;
    native_stroke.point_count = native_stroke_points.size();
    native_stroke.dash_interval_count = native_stroke_dashes.size();
    native_stroke.color = {1.0F, 1.0F, 1.0F, 1.0F};
    native_stroke.transform = identity;
    native_stroke.stroke_thickness = 3.0F;
    native_stroke.miter_limit = 10.0F;
    native_stroke.start_cap = PROGPU_NATIVE_STROKE_CAP_ROUND;
    native_stroke.end_cap = PROGPU_NATIVE_STROKE_CAP_ROUND;
    native_stroke.line_join = PROGPU_NATIVE_STROKE_JOIN_ROUND;
    native_stroke.dash_cap = PROGPU_NATIVE_STROKE_CAP_ROUND;
    if (!scene_builder.draw_strokes(
            std::span<const progpu_native_scene_stroke>(&native_stroke, 1U),
            native_stroke_points,
            native_stroke_dashes,
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {60.0F, 304.0F, 492.0F, 34.0F})) {
        std::cerr << "Could not record native retained strokes.\n";
        return EXIT_FAILURE;
    }
    const std::array native_path_segments{
        progpu_native_path_segment{
            {566.0F, 228.0F}, {616.0F, 264.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {616.0F, 264.0F}, {566.0F, 298.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {566.0F, 298.0F}, {566.0F, 228.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const progpu_native_scene_path_fill native_path{
        0U,
        native_path_segments.size(),
        0U,
        0U,
        566.0F,
        228.0F,
        616.0F,
        298.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity,
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        8U};
    if (!scene_builder.draw_paths(
            std::span<const progpu_native_scene_path_fill>(&native_path, 1U),
            native_path_segments,
            std::span<const std::uint32_t>(&brush_indices[4], 1U),
            {562.0F, 224.0F, 58.0F, 78.0F})) {
        std::cerr << "Could not record native retained paths.\n";
        return EXIT_FAILURE;
    }
    constexpr std::array<std::byte, 16U> native_image_pixels{
        std::byte{0xff}, std::byte{0x20}, std::byte{0x70}, std::byte{0xff},
        std::byte{0x20}, std::byte{0xe8}, std::byte{0xff}, std::byte{0xff},
        std::byte{0x20}, std::byte{0xe8}, std::byte{0xff}, std::byte{0xff},
        std::byte{0xff}, std::byte{0x20}, std::byte{0x70}, std::byte{0xff}};
    std::uint32_t native_image_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_scene_image_draw native_image{};
    native_image.image_width = 2U;
    native_image.image_height = 2U;
    native_image.row_bytes = 8U;
    native_image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    native_image.source_rect = {0.0F, 0.0F, 2.0F, 2.0F};
    native_image.destination_rect = {430.0F, 92.0F, 88.0F, 64.0F};
    native_image.transform = identity;
    native_image.opacity = 1.0F;
    if (!scene_builder.add_rgba8_image(
            2U,
            2U,
            8U,
            native_image_pixels,
            native_image_index) ||
        !scene_builder.draw_image(
            native_image_index,
            native_image,
            {430.0F, 92.0F, 88.0F, 64.0F})) {
        std::cerr << "Could not record native retained image.\n";
        return EXIT_FAILURE;
    }
    const std::array fallback_glyph_segments{
        progpu_native_path_segment{
            {0.0F, 0.0F}, {30.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {30.0F, 0.0F}, {15.0F, 40.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {15.0F, 40.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    progpu::native::sample::decoded_font_glyph decoded_glyph{};
    std::string font_error;
    if (!font_path.empty() &&
        !progpu::native::sample::try_load_font_glyph(
            font_path,
            0x00e9U,
            decoded_glyph,
            font_error)) {
        std::cerr << "Could not decode U+00E9 from '" << font_path
                  << "': " << font_error << ".\n";
        return EXIT_FAILURE;
    }
    const bool uses_decoded_glyph = !decoded_glyph.segments.empty();
    const std::span<const progpu_native_path_segment> native_glyph_segments =
        uses_decoded_glyph
            ? std::span<const progpu_native_path_segment>(
                decoded_glyph.segments)
            : std::span<const progpu_native_path_segment>(
                fallback_glyph_segments);
    constexpr float font_size = 48.0F;
    constexpr float raster_font_size = 64.0F;
    const float units_per_em = uses_decoded_glyph
        ? static_cast<float>(decoded_glyph.units_per_em)
        : raster_font_size;
    const float design_to_logical = font_size / units_per_em;
    const float glyph_min_x = uses_decoded_glyph ? decoded_glyph.min_x : 0.0F;
    const float glyph_min_y = uses_decoded_glyph ? decoded_glyph.min_y : 0.0F;
    const float glyph_max_x = uses_decoded_glyph ? decoded_glyph.max_x : 30.0F;
    const float glyph_max_y = uses_decoded_glyph ? decoded_glyph.max_y : 40.0F;
    const float glyph_raster_scale = uses_decoded_glyph
        ? raster_font_size / units_per_em
        : 1.0F;
    const float atlas_to_logical_scale = uses_decoded_glyph
        ? font_size / raster_font_size
        : 1.0F;
    const progpu_native_scene_glyph_outline native_glyph_outline{
        0U,
        native_glyph_segments.size(),
        glyph_min_x,
        glyph_min_y,
        glyph_max_x,
        glyph_max_y,
        glyph_raster_scale,
        0.25F};
    constexpr progpu_native_point glyph_position{76.0F, 288.0F};
    const progpu_native_positioned_glyph native_glyph{
        0U,
        0U,
        glyph_position,
        {1.0F, 0.0F},
        {0.0F, 1.0F},
        {1.0F, 1.0F, 1.0F, 1.0F},
        atlas_to_logical_scale,
        0.0F,
        0.0F,
        0.0F};
    const progpu_native_scene_text_style native_text_style{
        {1.0F, 0.84F, 0.10F, 1.0F},
        PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE,
        0U,
        0U,
        0U};
    std::uint32_t native_glyph_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t native_text_style_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_glyph_outlines(
            std::span<const progpu_native_scene_glyph_outline>(
                &native_glyph_outline,
                1U),
            native_glyph_segments,
            native_glyph_resource) ||
        !scene_builder.add_text_style(
            native_text_style,
            native_text_style_index) ||
        !scene_builder.draw_glyph_run(
            native_glyph_resource,
            std::span<const progpu_native_positioned_glyph>(
                &native_glyph,
                1U),
            {
                glyph_position.x + glyph_min_x * design_to_logical,
                glyph_position.y - glyph_max_y * design_to_logical,
                (glyph_max_x - glyph_min_x) * design_to_logical,
                (glyph_max_y - glyph_min_y) * design_to_logical},
            PROGPU_NATIVE_SCENE_NO_INDEX,
            native_text_style_index)) {
        std::cerr << "Could not record native retained glyph.\n";
        return EXIT_FAILURE;
    }
    if (uses_decoded_glyph) {
        std::cout << "[ProGPUNativeText] decoded U+00E9 as glyph "
                  << decoded_glyph.glyph_index << " with "
                  << native_glyph_segments.size()
                  << " retained path records.\n";
    }
    const progpu_native_scene_color_glyph_bitmap native_color_bitmap{
        0U, 2U, 2U, 8U, 0U,
        0.0F, 0.0F, 36.0F, 40.0F, 0U, 0U};
    const progpu_native_positioned_glyph native_color_glyph{
        0U,
        0U,
        {378.0F, 104.0F},
        {1.0F, 0.0F},
        {0.0F, 1.0F},
        {1.0F, 1.0F, 1.0F, 1.0F},
        1.0F,
        0.0F,
        0.0F,
        0.0F};
    std::uint32_t native_color_glyph_resource =
        PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_color_glyph_bitmaps(
            std::span<const progpu_native_scene_color_glyph_bitmap>(
                &native_color_bitmap,
                1U),
            native_image_pixels,
            native_color_glyph_resource) ||
        !scene_builder.draw_glyph_run(
            native_color_glyph_resource,
            std::span<const progpu_native_positioned_glyph>(
                &native_color_glyph,
                1U),
            {378.0F, 104.0F, 36.0F, 40.0F})) {
        std::cerr << "Could not record native retained color glyph.\n";
        return EXIT_FAILURE;
    }
    if (!scene_builder.pop_layer()) {
        std::cerr << "Could not close the native retained layer.\n";
        return EXIT_FAILURE;
    }
    progpu_native_matrix_4x4 identity_3d{};
    identity_3d.m11 = 1.0F;
    identity_3d.m22 = 1.0F;
    identity_3d.m33 = 1.0F;
    identity_3d.m44 = 1.0F;
    progpu_native_scene_camera_3d camera_3d{};
    camera_3d.struct_size = sizeof(camera_3d);
    camera_3d.projection = identity_3d;
    camera_3d.view = identity_3d;
    camera_3d.camera_position = {0.0F, 0.0F, 2.0F, 0.0F};
    const std::array mesh_vertices_3d{
        progpu_native_scene_mesh_3d_vertex{
            {0.72F, 0.68F, 0.25F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F}, {0.0F, 1.0F}, 0U, 0U},
        progpu_native_scene_mesh_3d_vertex{
            {0.96F, 0.68F, 0.25F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F}, {1.0F, 1.0F}, 0U, 0U},
        progpu_native_scene_mesh_3d_vertex{
            {0.84F, 0.96F, 0.25F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F}, {0.5F, 0.0F}, 0U, 0U},
        progpu_native_scene_mesh_3d_vertex{
            {0.72F, 0.68F, 0.25F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F},
            {static_cast<float>(PROGPU_NATIVE_MESH_3D_EDGE_BOUNDARY), 0.0F},
            0U, 0U},
        progpu_native_scene_mesh_3d_vertex{
            {0.96F, 0.68F, 0.25F, 0.0F},
            {0.0F, 0.0F, 0.0F, 0.0F}, {0.0F, 0.0F}, 0U, 0U}};
    constexpr std::array<std::uint32_t, 3U> mesh_indices_3d{0U, 1U, 2U};
    progpu_native_scene_mesh_3d face_3d{};
    face_3d.struct_size = sizeof(face_3d);
    face_3d.topology = PROGPU_NATIVE_MESH_3D_TRIANGLES;
    face_3d.render_mode = PROGPU_NATIVE_MESH_3D_SOLID;
    face_3d.vertex_count = 3U;
    face_3d.index_count = 3U;
    face_3d.model_transform = identity_3d;
    face_3d.normal_transform = identity_3d;
    face_3d.color = {0.15F, 0.42F, 0.92F, 1.0F};
    face_3d.light_direction = {0.0F, 0.0F, -1.0F, 1.0F};
    face_3d.ambient_color = {1.0F, 1.0F, 1.0F, 0.25F};
    face_3d.specular_color = {1.0F, 1.0F, 1.0F, 16.0F};
    face_3d.material_ambient = {0.2F, 0.2F, 0.2F, 0.0F};
    face_3d.opacity = 1.0F;
    face_3d.shading_mode = PROGPU_NATIVE_MESH_3D_CONCEPTUAL;
    auto edge_3d = face_3d;
    edge_3d.flags =
        PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_BOUNDARY |
        PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_SILHOUETTE |
        PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_OCCLUDED;
    edge_3d.topology = PROGPU_NATIVE_MESH_3D_EDGE_LIST;
    edge_3d.vertex_offset = 3U;
    edge_3d.vertex_count = 2U;
    edge_3d.index_count = 0U;
    edge_3d.color = {0.95F, 0.95F, 1.0F, 1.0F};
    edge_3d.light_direction = {2.0F, 0.8660254F, 5.0F, 3.0F};
    edge_3d.ambient_color = {0.4F, 0.7F, 0.9F, 0.7F};
    edge_3d.specular_color = {};
    edge_3d.material_ambient = {};
    const std::array mesh_records_3d{face_3d, edge_3d};
    if (!scene_builder.draw_meshes_3d(
            mesh_records_3d,
            mesh_vertices_3d,
            mesh_indices_3d,
            camera_3d,
            {540.0F, 0.0F, 100.0F, 80.0F})) {
        std::cerr << "Could not record native retained CAD edge sample.\n";
        return EXIT_FAILURE;
    }
    const std::array boolean_mask_segments{
        progpu_native_path_segment{
            {200.0F, 4.0F}, {260.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {260.0F, 4.0F}, {260.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {260.0F, 24.0F}, {200.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {200.0F, 24.0F}, {200.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {210.0F, 8.0F}, {220.0F, 8.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {220.0F, 8.0F}, {220.0F, 16.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {220.0F, 16.0F}, {210.0F, 16.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {210.0F, 16.0F}, {210.0F, 8.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {240.0F, 8.0F}, {250.0F, 8.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {250.0F, 8.0F}, {250.0F, 16.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {250.0F, 16.0F}, {240.0F, 16.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {240.0F, 16.0F}, {240.0F, 8.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const std::array boolean_mask_nodes{
        progpu_native_scene_path_boolean_node{
            0U, 4U, 200.0F, 4.0F, 260.0F, 24.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            4U, 4U, 210.0F, 8.0F, 220.0F, 16.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_DIFFERENCE, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            8U, 4U, 240.0F, 8.0F, 250.0F, 16.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_XOR, 0U, 0U}};
    const progpu_native_scene_clip_path boolean_mask_path{
        0U,
        boolean_mask_segments.size(),
        0U,
        boolean_mask_nodes.size(),
        200.0F,
        4.0F,
        260.0F,
        24.0F,
        identity,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        8U,
        PROGPU_NATIVE_CLIP_INTERSECT,
        0U};
    std::uint32_t boolean_mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_vector_clip_mask(
            std::span<const progpu_native_scene_clip_path>(
                &boolean_mask_path,
                1U),
            boolean_mask_segments,
            boolean_mask_nodes,
            1.0F,
            boolean_mask_index)) {
        std::cerr << "Could not record native boolean vector mask.\n";
        return EXIT_FAILURE;
    }
    progpu_native_scene_layer boolean_layer{};
    boolean_layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    boolean_layer.bounds = {200.0F, 4.0F, 60.0F, 20.0F};
    boolean_layer.opacity = 1.0F;
    boolean_layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    boolean_layer.mask_resource_index = boolean_mask_index;
    boolean_layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    boolean_layer.content_revision = 1U;
    boolean_layer.composite_revision = 1U;
    const progpu_native_analytic_primitive boolean_content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        200.0F,
        4.0F,
        60.0F,
        20.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity};
    if (!scene_builder.push_layer(boolean_layer) ||
        !scene_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &boolean_content,
                1U),
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {200.0F, 4.0F, 60.0F, 20.0F}) ||
        !scene_builder.pop_layer()) {
        std::cerr << "Could not record native boolean vector-mask layer.\n";
        return EXIT_FAILURE;
    }
    const std::array binary_xor_segments{
        progpu_native_path_segment{
            {280.0F, 4.0F}, {300.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {300.0F, 4.0F}, {300.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {300.0F, 24.0F}, {280.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {280.0F, 24.0F}, {280.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {290.0F, 4.0F}, {310.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {310.0F, 4.0F}, {310.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {310.0F, 24.0F}, {290.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {290.0F, 24.0F}, {290.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const std::array binary_xor_nodes{
        progpu_native_scene_path_boolean_node{
            0U, 4U, 280.0F, 4.0F, 300.0F, 24.0F,
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            4U, 4U, 290.0F, 4.0F, 310.0F, 24.0F,
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_XOR, 0U, 0U}};
    const progpu_native_scene_clip_path binary_xor_path{
        0U,
        binary_xor_segments.size(),
        0U,
        binary_xor_nodes.size(),
        280.0F,
        4.0F,
        310.0F,
        24.0F,
        identity,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        8U,
        PROGPU_NATIVE_CLIP_INTERSECT,
        0U};
    std::uint32_t binary_xor_mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_vector_clip_mask(
            std::span<const progpu_native_scene_clip_path>(
                &binary_xor_path,
                1U),
            binary_xor_segments,
            binary_xor_nodes,
            1.0F,
            binary_xor_mask_index)) {
        std::cerr << "Could not record translated binary XOR mask.\n";
        return EXIT_FAILURE;
    }
    progpu_native_scene_layer binary_xor_layer{};
    binary_xor_layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    binary_xor_layer.bounds = {280.0F, 4.0F, 30.0F, 20.0F};
    binary_xor_layer.opacity = 1.0F;
    binary_xor_layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    binary_xor_layer.mask_resource_index = binary_xor_mask_index;
    binary_xor_layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    binary_xor_layer.content_revision = 1U;
    binary_xor_layer.composite_revision = 1U;
    const progpu_native_analytic_primitive binary_xor_content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        280.0F,
        4.0F,
        30.0F,
        20.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity};
    if (!scene_builder.push_layer(binary_xor_layer) ||
        !scene_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &binary_xor_content,
                1U),
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {280.0F, 4.0F, 30.0F, 20.0F}) ||
        !scene_builder.pop_layer()) {
        std::cerr << "Could not record translated binary XOR layer.\n";
        return EXIT_FAILURE;
    }
    const std::array ternary_xor_segments{
        progpu_native_path_segment{
            {320.0F, 4.0F}, {350.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {350.0F, 4.0F}, {350.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {350.0F, 24.0F}, {320.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {320.0F, 24.0F}, {320.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {330.0F, 4.0F}, {360.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {360.0F, 4.0F}, {360.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {360.0F, 24.0F}, {330.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {330.0F, 24.0F}, {330.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {340.0F, 4.0F}, {370.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {370.0F, 4.0F}, {370.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {370.0F, 24.0F}, {340.0F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {340.0F, 24.0F}, {340.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const std::array ternary_xor_nodes{
        progpu_native_scene_path_boolean_node{
            0U, 4U, 320.0F, 4.0F, 350.0F, 24.0F,
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            4U, 4U, 330.0F, 4.0F, 360.0F, 24.0F,
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_XOR, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            8U, 4U, 340.0F, 4.0F, 370.0F, 24.0F,
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_XOR, 0U, 0U}};
    const progpu_native_scene_clip_path ternary_xor_path{
        0U,
        ternary_xor_segments.size(),
        0U,
        ternary_xor_nodes.size(),
        320.0F,
        4.0F,
        370.0F,
        24.0F,
        identity,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        8U,
        PROGPU_NATIVE_CLIP_INTERSECT,
        0U};
    std::uint32_t ternary_xor_mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_vector_clip_mask(
            std::span<const progpu_native_scene_clip_path>(
                &ternary_xor_path,
                1U),
            ternary_xor_segments,
            ternary_xor_nodes,
            1.0F,
            ternary_xor_mask_index)) {
        std::cerr << "Could not record translated ternary XOR mask.\n";
        return EXIT_FAILURE;
    }
    progpu_native_scene_layer ternary_xor_layer{};
    ternary_xor_layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    ternary_xor_layer.bounds = {320.0F, 4.0F, 50.0F, 20.0F};
    ternary_xor_layer.opacity = 1.0F;
    ternary_xor_layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    ternary_xor_layer.mask_resource_index = ternary_xor_mask_index;
    ternary_xor_layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    ternary_xor_layer.content_revision = 1U;
    ternary_xor_layer.composite_revision = 1U;
    const progpu_native_analytic_primitive ternary_xor_content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        320.0F,
        4.0F,
        50.0F,
        20.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity};
    if (!scene_builder.push_layer(ternary_xor_layer) ||
        !scene_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &ternary_xor_content,
                1U),
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {320.0F, 4.0F, 50.0F, 20.0F}) ||
        !scene_builder.pop_layer()) {
        std::cerr << "Could not record translated ternary XOR layer.\n";
        return EXIT_FAILURE;
    }
    std::vector<progpu_native_path_segment> quaternary_xor_segments;
    std::vector<progpu_native_scene_path_boolean_node> quaternary_xor_nodes;
    quaternary_xor_segments.reserve(16U);
    quaternary_xor_nodes.reserve(7U);
    constexpr std::array quaternary_lefts{380.0F, 390.0F, 400.0F, 410.0F};
    for (std::size_t leaf_index = 0U;
         leaf_index < quaternary_lefts.size();
         ++leaf_index) {
        const float left = quaternary_lefts[leaf_index];
        const float right = left + 40.0F;
        quaternary_xor_segments.push_back({
            {left, 4.0F}, {right, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
        quaternary_xor_segments.push_back({
            {right, 4.0F}, {right, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
        quaternary_xor_segments.push_back({
            {right, 24.0F}, {left, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
        quaternary_xor_segments.push_back({
            {left, 24.0F}, {left, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
        quaternary_xor_nodes.push_back({
            static_cast<std::uint64_t>(leaf_index * 4U),
            4U,
            left,
            4.0F,
            right,
            24.0F,
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF,
            0U,
            0U});
        if (leaf_index != 0U) {
            progpu_native_scene_path_boolean_node operation{};
            operation.kind = PROGPU_NATIVE_PATH_BOOLEAN_XOR;
            quaternary_xor_nodes.push_back(operation);
        }
    }
    const progpu_native_scene_clip_path quaternary_xor_path{
        0U,
        quaternary_xor_segments.size(),
        0U,
        quaternary_xor_nodes.size(),
        380.0F,
        4.0F,
        450.0F,
        24.0F,
        identity,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        8U,
        PROGPU_NATIVE_CLIP_INTERSECT,
        0U};
    std::uint32_t quaternary_xor_mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_vector_clip_mask(
            std::span<const progpu_native_scene_clip_path>(
                &quaternary_xor_path,
                1U),
            quaternary_xor_segments,
            quaternary_xor_nodes,
            1.0F,
            quaternary_xor_mask_index)) {
        std::cerr << "Could not record translated quaternary XOR mask.\n";
        return EXIT_FAILURE;
    }
    progpu_native_scene_layer quaternary_xor_layer{};
    quaternary_xor_layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    quaternary_xor_layer.bounds = {380.0F, 4.0F, 70.0F, 20.0F};
    quaternary_xor_layer.opacity = 1.0F;
    quaternary_xor_layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    quaternary_xor_layer.mask_resource_index = quaternary_xor_mask_index;
    quaternary_xor_layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    quaternary_xor_layer.content_revision = 1U;
    quaternary_xor_layer.composite_revision = 1U;
    const progpu_native_analytic_primitive quaternary_xor_content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        380.0F,
        4.0F,
        70.0F,
        20.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity};
    if (!scene_builder.push_layer(quaternary_xor_layer) ||
        !scene_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &quaternary_xor_content,
                1U),
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {380.0F, 4.0F, 70.0F, 20.0F}) ||
        !scene_builder.pop_layer()) {
        std::cerr << "Could not record translated quaternary XOR layer.\n";
        return EXIT_FAILURE;
    }
    std::vector<progpu_native_path_segment> mixed_boolean_segments;
    std::vector<progpu_native_scene_path_boolean_node> mixed_boolean_nodes;
    mixed_boolean_segments.reserve(12U);
    mixed_boolean_nodes.reserve(5U);
    constexpr std::array mixed_lefts{460.0F, 470.0F, 480.0F};
    for (std::size_t leaf_index = 0U;
         leaf_index < mixed_lefts.size();
         ++leaf_index) {
        const float left = mixed_lefts[leaf_index];
        const float right = left + 40.0F;
        mixed_boolean_segments.push_back({
            {left, 4.0F}, {right, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
        mixed_boolean_segments.push_back({
            {right, 4.0F}, {right, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
        mixed_boolean_segments.push_back({
            {right, 24.0F}, {left, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
        mixed_boolean_segments.push_back({
            {left, 24.0F}, {left, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
        mixed_boolean_nodes.push_back({
            static_cast<std::uint64_t>(leaf_index * 4U),
            4U,
            left,
            4.0F,
            right,
            24.0F,
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF,
            0U,
            0U});
        if (leaf_index != 0U) {
            progpu_native_scene_path_boolean_node operation{};
            operation.kind = leaf_index == 1U
                ? PROGPU_NATIVE_PATH_BOOLEAN_DIFFERENCE
                : PROGPU_NATIVE_PATH_BOOLEAN_UNION;
            mixed_boolean_nodes.push_back(operation);
        }
    }
    const progpu_native_scene_clip_path mixed_boolean_path{
        0U,
        mixed_boolean_segments.size(),
        0U,
        mixed_boolean_nodes.size(),
        460.0F,
        4.0F,
        520.0F,
        24.0F,
        identity,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        8U,
        PROGPU_NATIVE_CLIP_INTERSECT,
        0U};
    std::uint32_t mixed_boolean_mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_vector_clip_mask(
            std::span<const progpu_native_scene_clip_path>(
                &mixed_boolean_path,
                1U),
            mixed_boolean_segments,
            mixed_boolean_nodes,
            1.0F,
            mixed_boolean_mask_index)) {
        std::cerr << "Could not record translated mixed boolean mask.\n";
        return EXIT_FAILURE;
    }
    progpu_native_scene_layer mixed_boolean_layer{};
    mixed_boolean_layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    mixed_boolean_layer.bounds = {460.0F, 4.0F, 60.0F, 20.0F};
    mixed_boolean_layer.opacity = 1.0F;
    mixed_boolean_layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    mixed_boolean_layer.mask_resource_index = mixed_boolean_mask_index;
    mixed_boolean_layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    mixed_boolean_layer.content_revision = 1U;
    mixed_boolean_layer.composite_revision = 1U;
    const progpu_native_analytic_primitive mixed_boolean_content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        460.0F,
        4.0F,
        60.0F,
        20.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity};
    if (!scene_builder.push_layer(mixed_boolean_layer) ||
        !scene_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &mixed_boolean_content,
                1U),
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {460.0F, 4.0F, 60.0F, 20.0F}) ||
        !scene_builder.pop_layer()) {
        std::cerr << "Could not record translated mixed boolean layer.\n";
        return EXIT_FAILURE;
    }
    auto mixed_path_transform = identity;
    mixed_path_transform.m32 = 32.0F;
    const progpu_native_scene_path_fill mixed_path_fill{
        0U,
        mixed_boolean_segments.size(),
        0U,
        mixed_boolean_nodes.size(),
        460.0F,
        4.0F,
        520.0F,
        24.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        mixed_path_transform,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        8U};
    if (!scene_builder.draw_paths(
            std::span<const progpu_native_scene_path_fill>(
                &mixed_path_fill,
                1U),
            mixed_boolean_segments,
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {460.0F, 36.0F, 60.0F, 20.0F},
            PROGPU_NATIVE_SCENE_NO_INDEX,
            mixed_boolean_nodes)) {
        std::cerr << "Could not record translated mixed boolean path.\n";
        return EXIT_FAILURE;
    }
    const std::array fractional_xor_segments{
        progpu_native_path_segment{
            {540.25F, 4.0F}, {570.25F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {570.25F, 4.0F}, {570.25F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {570.25F, 24.0F}, {540.25F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {540.25F, 24.0F}, {540.25F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {540.75F, 4.0F}, {570.75F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {570.75F, 4.0F}, {570.75F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {570.75F, 24.0F}, {540.75F, 24.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {540.75F, 24.0F}, {540.75F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const std::array fractional_xor_nodes{
        progpu_native_scene_path_boolean_node{
            0U, 4U, 540.25F, 4.0F, 570.25F, 24.0F,
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            4U, 4U, 540.75F, 4.0F, 570.75F, 24.0F,
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_XOR, 0U, 0U}};
    const progpu_native_scene_clip_path fractional_xor_path{
        0U,
        fractional_xor_segments.size(),
        0U,
        fractional_xor_nodes.size(),
        540.25F,
        4.0F,
        570.75F,
        24.0F,
        identity,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        8U,
        PROGPU_NATIVE_CLIP_INTERSECT,
        0U};
    std::uint32_t fractional_xor_mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_vector_clip_mask(
            std::span<const progpu_native_scene_clip_path>(
                &fractional_xor_path,
                1U),
            fractional_xor_segments,
            fractional_xor_nodes,
            1.0F,
            fractional_xor_mask_index)) {
        std::cerr << "Could not record fractional translated XOR mask.\n";
        return EXIT_FAILURE;
    }
    progpu_native_scene_layer fractional_xor_layer{};
    fractional_xor_layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    fractional_xor_layer.bounds = {540.0F, 4.0F, 31.0F, 20.0F};
    fractional_xor_layer.opacity = 1.0F;
    fractional_xor_layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    fractional_xor_layer.mask_resource_index = fractional_xor_mask_index;
    fractional_xor_layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    fractional_xor_layer.content_revision = 1U;
    fractional_xor_layer.composite_revision = 1U;
    const progpu_native_analytic_primitive fractional_xor_content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        540.0F,
        4.0F,
        31.0F,
        20.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity};
    if (!scene_builder.push_layer(fractional_xor_layer) ||
        !scene_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &fractional_xor_content,
                1U),
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {540.0F, 4.0F, 31.0F, 20.0F}) ||
        !scene_builder.pop_layer()) {
        std::cerr << "Could not record fractional translated XOR layer.\n";
        return EXIT_FAILURE;
    }
    std::vector<progpu_native_path_segment> winding_group_segments;
    const auto append_winding_rectangle = [
        &winding_group_segments](
        float left,
        float top,
        float right,
        float bottom,
        bool clockwise) {
        const std::size_t offset = winding_group_segments.size();
        const std::array clockwise_points{
            progpu_native_point{left, top},
            progpu_native_point{right, top},
            progpu_native_point{right, bottom},
            progpu_native_point{left, bottom}};
        const std::array counter_clockwise_points{
            progpu_native_point{left, top},
            progpu_native_point{left, bottom},
            progpu_native_point{right, bottom},
            progpu_native_point{right, top}};
        const auto& points = clockwise
            ? clockwise_points
            : counter_clockwise_points;
        for (std::size_t index = 0U; index < points.size(); ++index) {
            winding_group_segments.push_back({
                points[index],
                points[(index + 1U) % points.size()],
                {},
                {},
                PROGPU_NATIVE_PATH_SEGMENT_LINE,
                0U,
                0U,
                0U});
        }
        return offset;
    };
    const std::size_t winding_a = append_winding_rectangle(
        460.0F, 68.0F, 500.0F, 88.0F, true);
    const std::size_t winding_b = append_winding_rectangle(
        480.0F, 68.0F, 520.0F, 88.0F, true);
    const std::size_t winding_cancellation = append_winding_rectangle(
        460.0F, 68.0F, 520.0F, 88.0F, false);
    const std::size_t winding_island = append_winding_rectangle(
        520.0F, 68.0F, 540.0F, 88.0F, true);
    const std::array winding_group_nodes{
        progpu_native_scene_path_boolean_node{
            winding_a, 4U, 460.0F, 68.0F, 500.0F, 88.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            winding_b, 4U, 480.0F, 68.0F, 520.0F, 88.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_UNION, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            winding_cancellation, 4U, 460.0F, 68.0F, 520.0F, 88.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_WINDING_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_WINDING_ADD, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            winding_island, 4U, 520.0F, 68.0F, 540.0F, 88.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_WINDING_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_WINDING_ADD, 0U, 0U}};
    const std::array winding_test_backgrounds{
        progpu_native_analytic_primitive{
            PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
            0U,
            460.0F,
            68.0F,
            140.0F,
            20.0F,
            0.0F,
            0.0F,
            {1.0F, 1.0F, 1.0F, 1.0F},
            identity},
        progpu_native_analytic_primitive{
            PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
            0U,
            460.0F,
            100.0F,
            140.0F,
            20.0F,
            0.0F,
            0.0F,
            {1.0F, 1.0F, 1.0F, 1.0F},
            identity}};
    const std::array winding_test_background_brushes{
        brush_indices[5],
        brush_indices[5]};
    if (!scene_builder.draw_analytic(
            winding_test_backgrounds,
            winding_test_background_brushes,
            {460.0F, 68.0F, 140.0F, 52.0F})) {
        std::cerr << "Could not record signed-winding test backgrounds.\n";
        return EXIT_FAILURE;
    }
    const progpu_native_scene_clip_path winding_group_mask_path{
        0U,
        winding_group_segments.size(),
        0U,
        winding_group_nodes.size(),
        460.0F,
        68.0F,
        540.0F,
        88.0F,
        identity,
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        8U,
        PROGPU_NATIVE_CLIP_INTERSECT,
        0U};
    std::uint32_t winding_group_mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_vector_clip_mask(
            std::span<const progpu_native_scene_clip_path>(
                &winding_group_mask_path,
                1U),
            winding_group_segments,
            winding_group_nodes,
            1.0F,
            winding_group_mask_index)) {
        std::cerr << "Could not record signed-winding group mask.\n";
        return EXIT_FAILURE;
    }
    progpu_native_scene_layer winding_group_layer{};
    winding_group_layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    winding_group_layer.bounds = {460.0F, 68.0F, 80.0F, 20.0F};
    winding_group_layer.opacity = 1.0F;
    winding_group_layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    winding_group_layer.mask_resource_index = winding_group_mask_index;
    winding_group_layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    winding_group_layer.content_revision = 1U;
    winding_group_layer.composite_revision = 1U;
    const progpu_native_analytic_primitive winding_group_content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        460.0F,
        68.0F,
        80.0F,
        20.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity};
    if (!scene_builder.push_layer(winding_group_layer) ||
        !scene_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &winding_group_content,
                1U),
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {460.0F, 68.0F, 80.0F, 20.0F}) ||
        !scene_builder.pop_layer()) {
        std::cerr << "Could not record signed-winding group layer.\n";
        return EXIT_FAILURE;
    }
    auto winding_group_path_transform = identity;
    winding_group_path_transform.m32 = 32.0F;
    const progpu_native_scene_path_fill winding_group_path{
        0U,
        winding_group_segments.size(),
        0U,
        winding_group_nodes.size(),
        460.0F,
        68.0F,
        540.0F,
        88.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        winding_group_path_transform,
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        8U};
    if (!scene_builder.draw_paths(
            std::span<const progpu_native_scene_path_fill>(
                &winding_group_path,
                1U),
            winding_group_segments,
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {460.0F, 100.0F, 80.0F, 20.0F},
            PROGPU_NATIVE_SCENE_NO_INDEX,
            winding_group_nodes)) {
        std::cerr << "Could not record signed-winding group path.\n";
        return EXIT_FAILURE;
    }
    const std::array double_contour_segments{
        progpu_native_path_segment{
            {560.0F, 68.0F}, {600.0F, 68.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {600.0F, 68.0F}, {600.0F, 88.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {600.0F, 88.0F}, {560.0F, 88.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {560.0F, 88.0F}, {560.0F, 68.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {560.0F, 68.0F}, {600.0F, 68.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {600.0F, 68.0F}, {600.0F, 88.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {600.0F, 88.0F}, {560.0F, 88.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {560.0F, 88.0F}, {560.0F, 68.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const progpu_native_scene_path_fill nonzero_double_contour_path{
        0U,
        double_contour_segments.size(),
        0U,
        0U,
        560.0F,
        68.0F,
        600.0F,
        88.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity,
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        8U};
    auto even_odd_double_contour_transform = identity;
    even_odd_double_contour_transform.m32 = 32.0F;
    const progpu_native_scene_path_fill even_odd_double_contour_path{
        0U,
        double_contour_segments.size(),
        0U,
        0U,
        560.0F,
        68.0F,
        600.0F,
        88.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        even_odd_double_contour_transform,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        8U};
    if (!scene_builder.draw_paths(
            std::span<const progpu_native_scene_path_fill>(
                &nonzero_double_contour_path,
                1U),
            double_contour_segments,
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {560.0F, 68.0F, 40.0F, 20.0F}) ||
        !scene_builder.draw_paths(
            std::span<const progpu_native_scene_path_fill>(
                &even_odd_double_contour_path,
                1U),
            double_contour_segments,
            std::span<const std::uint32_t>(&brush_indices[3], 1U),
            {560.0F, 100.0F, 40.0F, 20.0F})) {
        std::cerr << "Could not record fill-rule differential paths.\n";
        return EXIT_FAILURE;
    }
    progpu_native_hit_test_primitive hit_primitive{};
    hit_primitive.bounds_min = {48.0F, 48.0F};
    hit_primitive.bounds_max = {228.0F, 168.0F};
    hit_primitive.data0 = {48.0F, 48.0F, 228.0F, 168.0F};
    hit_primitive.inverse_transform0 = {1.0F, 0.0F, 0.0F, 0.0F};
    hit_primitive.inverse_transform1 = {0.0F, 1.0F, 0.0F, 0.0F};
    hit_primitive.kind = PROGPU_NATIVE_HIT_TEST_RECTANGLE_FILL;
    hit_primitive.flags = PROGPU_NATIVE_HIT_TEST_VISIBLE |
        PROGPU_NATIVE_HIT_TEST_VISIBLE_TO_INPUT;
    hit_primitive.id = 501;
    hit_primitive.z_index = 1.0F;
    const progpu_native_hit_test_node hit_node{
        {48.0F, 48.0F},
        {228.0F, 168.0F},
        0U,
        0U,
        0U,
        1U};
    constexpr std::uint32_t hit_primitive_index = 0U;
    std::uint32_t hit_test_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scene_builder.add_hit_test_index(
            std::span<const progpu_native_hit_test_primitive>(
                &hit_primitive,
                1U),
            std::span<const progpu_native_hit_test_node>(&hit_node, 1U),
            std::span<const std::uint32_t>(&hit_primitive_index, 1U),
            {},
            hit_test_resource)) {
        std::cerr << "Could not record the native retained hit-test index.\n";
        return EXIT_FAILURE;
    }
    std::vector<std::byte> scene_stream;
    progpu::native::scene_build_metrics build_metrics{};
    const std::size_t scene_stream_size =
        scene_builder.required_stream_size();
    scene_stream.resize(scene_stream_size);
    std::size_t scene_stream_bytes = 0U;
    if (scene_stream_size == 0U ||
        !scene_builder.build_into(
            scene_stream,
            scene_stream_bytes,
            &build_metrics) ||
        scene_stream_bytes != scene_stream.size()) {
        std::cerr << "Could not compile the native retained scene.\n";
        return EXIT_FAILURE;
    }
    progpu_native_scene_metrics update_metrics{};
    update_metrics.struct_size = sizeof(update_metrics);
    if (progpu_native_engine_update_scene(
            engine,
            scene_stream.data(),
            scene_stream.size(),
            &update_metrics) != PROGPU_NATIVE_STATUS_SUCCESS) {
        std::cerr << "Could not install the native retained scene.\n";
        return EXIT_FAILURE;
    }
    if (!defer_d3d12_hit_test) {
        std::cerr << "[ProGPUNative] executing retained GPU hit test."
                  << std::endl;
    }
    if (!defer_d3d12_hit_test &&
        !verify_retained_gpu_hit_test(engine, device)) {
        std::array<char, 512U> error{};
        progpu_native_engine_get_last_error(
            engine,
            error.data(),
            error.size());
        std::cerr << "Native retained GPU hit testing failed: "
                  << error.data() << '\n';
        return EXIT_FAILURE;
    }
    if (defer_d3d12_hit_test) {
        std::cout
            << "[ProGPUNative] retained GPU hit test deferred on "
            << adapter_name
            << "; the full D3D12 renderer sample remains required.\n";
    }

    progpu_native_scene_frame frame{};
    frame.struct_size = sizeof(frame);
    frame.scene_id = scene_builder.scene_id();
    frame.generation = scene_builder.generation();
    frame.width = width;
    frame.height = height;
    frame.dpi_scale = 1.0F;
    frame.target_view = reinterpret_cast<std::uintptr_t>(target_view);
    frame.clear_color = {0.02F, 0.025F, 0.04F, 1.0F};
    progpu_native_scene_frame_metrics metrics{};
    metrics.struct_size = sizeof(metrics);
    std::cerr << "[ProGPUNative] rendering retained scene." << std::endl;
    const progpu_native_status render_status =
        progpu_native_engine_render_scene(engine, &frame, &metrics);
    if (render_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        std::array<char, 512U> error{};
        progpu_native_engine_get_last_error(
            engine,
            error.data(),
            error.size());
        std::cerr << "Native render failed: " << error.data() << '\n';
        return EXIT_FAILURE;
    }
    std::cerr << "[ProGPUNative] retained scene rendered; reading pixels."
              << std::endl;

    const std::uint32_t row_bytes = align_row_bytes(width * 4U);
    const std::uint64_t readback_size =
        static_cast<std::uint64_t>(row_bytes) * height;
    WGPUBufferDescriptor readback_descriptor{};
    readback_descriptor.label = "ProGPU native sample readback";
    readback_descriptor.usage = WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead;
    readback_descriptor.size = readback_size;
    WGPUBuffer readback = wgpuDeviceCreateBuffer(device, &readback_descriptor);

    WGPUCommandEncoder copy_encoder = wgpuDeviceCreateCommandEncoder(device, nullptr);
    WGPUImageCopyTexture source{};
    source.texture = target;
    source.aspect = WGPUTextureAspect_All;
    WGPUImageCopyBuffer destination{};
    destination.buffer = readback;
    destination.layout.bytesPerRow = row_bytes;
    destination.layout.rowsPerImage = height;
    const WGPUExtent3D extent{width, height, 1U};
    wgpuCommandEncoderCopyTextureToBuffer(
        copy_encoder,
        &source,
        &destination,
        &extent);
    WGPUCommandBuffer copy_commands = wgpuCommandEncoderFinish(copy_encoder, nullptr);
    wgpuQueueSubmit(queue, 1U, &copy_commands);
    wgpuCommandBufferRelease(copy_commands);
    wgpuCommandEncoderRelease(copy_encoder);

    map_request mapped{};
    wgpuBufferMapAsync(
        readback,
        WGPUMapMode_Read,
        0U,
        readback_size,
        on_buffer_mapped,
        &mapped);
    std::cerr << "[ProGPUNative] waiting for native sample readback."
              << std::endl;
    const bool map_completed = wait_for_gpu_callback(
        device,
        mapped.complete,
        "Native sample readback");
    const auto* pixels = map_completed &&
            mapped.status == WGPUBufferMapAsyncStatus_Success
        ? static_cast<const std::uint8_t*>(
            wgpuBufferGetConstMappedRange(readback, 0U, readback_size))
        : nullptr;
    bool passed =
        map_completed &&
        mapped.status == WGPUBufferMapAsyncStatus_Success &&
        pixels != nullptr &&
        has_expected_colors(pixels, row_bytes, uses_decoded_glyph) &&
        write_ppm(output_path, pixels, width, height, row_bytes) &&
        (evidence_path.empty() || write_evidence(
            evidence_path,
            adapter_properties,
            metrics,
            hit_test_status,
            output_path));

    if (pixels != nullptr) {
        wgpuBufferUnmap(readback);
    }
    wgpuBufferDestroy(readback);
    wgpuBufferRelease(readback);
    progpu_native_hit_test_query abandoned_query{};
    abandoned_query.point = {80.0F, 80.0F};
    abandoned_query.region_max = abandoned_query.point;
    std::uint64_t abandoned_token = 0U;
    passed = passed && (defer_d3d12_hit_test ||
        (progpu_native_engine_begin_hit_test(
            engine,
            &abandoned_query,
            &abandoned_token) == PROGPU_NATIVE_STATUS_SUCCESS &&
            abandoned_token != 0U));
    progpu_native_engine_destroy(engine);
    wgpuTextureViewRelease(target_view);
    wgpuTextureDestroy(target);
    wgpuTextureRelease(target);
    wgpuQueueRelease(queue);
    wgpuDeviceRelease(device);
    wgpuAdapterRelease(adapter);
    wgpuInstanceRelease(instance);

    if (!passed) {
        std::cerr << "Native sample image verification failed.\n";
        return EXIT_FAILURE;
    }

    std::cout << "[ProGPUNative] "
              << backend_name(adapter_properties.backendType)
              << " adapter '"
              << adapter_name
              << "' uploaded " << metrics.vertex_upload_bytes
              << " vertex bytes in " << metrics.draw_call_count
              << " draw call from " << build_metrics.command_count
              << " native retained command; retained GPU hit test "
              << hit_test_status << "; wrote "
              << output_path << '\n';
    return EXIT_SUCCESS;
}
