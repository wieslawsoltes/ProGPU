#include "progpu_native.h"

#include <wgpu.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <iostream>
#include <thread>
#include <vector>

namespace {

static_assert(sizeof(progpu_native_sparse_strip_path_desc) == 144U, "PathDesc must be 144B");
static_assert(sizeof(progpu_native_sparse_strip_segment) == 48U, "Segment must be 48B");
static_assert(sizeof(progpu_native_sparse_strip_gradient_stop) == 32U, "GradientStop must be 32B");
static_assert(sizeof(progpu_native_slug_curve) == 64U, "SlugCurve must be 64B");
static_assert(sizeof(progpu_native_slug_instance_desc) == 128U, "SlugInstanceDesc must be 128B");

void check(bool cond, const char* msg) {
    if (!cond) {
        std::cerr << "FAILED: " << msg << '\n';
        std::exit(1);
    }
}

void make_identity(float m[16]) noexcept {
    std::memset(m, 0, 16U * sizeof(float));
    m[0] = 1.0F;
    m[5] = 1.0F;
    m[10] = 1.0F;
    m[15] = 1.0F;
}

void make_ortho_vp(float width, float height, float out[16]) noexcept {
    std::memset(out, 0, 16U * sizeof(float));
    out[0] = 2.0F / width;
    out[5] = -2.0F / height;
    out[10] = 1.0F;
    out[12] = -1.0F;
    out[13] = 1.0F;
    out[15] = 1.0F;
}

void make_translate_scale(float tx, float ty, float sx, float sy, float out[16]) noexcept {
    make_identity(out);
    out[0] = sx;
    out[5] = sy;
    out[12] = tx;
    out[13] = ty;
}

struct DiffStats {
    double mae = 0.0;
    int max_channel_diff = 0;
    std::size_t non_clear_a = 0U;
    std::size_t non_clear_b = 0U;
};

DiffStats compare_rgba(
    const std::vector<std::uint32_t>& a,
    const std::vector<std::uint32_t>& b,
    std::uint32_t clear_word) {
    check(a.size() == b.size(), "framebuffer size mismatch");
    double sum_abs = 0.0;
    int max_diff = 0;
    std::size_t nca = 0U;
    std::size_t ncb = 0U;
    for (std::size_t i = 0U; i < a.size(); ++i) {
        if (a[i] != clear_word) {
            ++nca;
        }
        if (b[i] != clear_word) {
            ++ncb;
        }
        for (int shift = 0; shift < 32; shift += 8) {
            const int ca = static_cast<int>((a[i] >> shift) & 255U);
            const int cb = static_cast<int>((b[i] >> shift) & 255U);
            const int d = std::abs(ca - cb);
            sum_abs += static_cast<double>(d);
            max_diff = std::max(max_diff, d);
        }
    }
    const double denom = static_cast<double>(a.size() * 4U);
    return DiffStats{denom > 0.0 ? sum_abs / denom : 0.0, max_diff, nca, ncb};
}

struct SparseTestScene {
    std::vector<progpu_native_sparse_strip_path_desc> paths;
    std::vector<progpu_native_sparse_strip_segment> segments;
    std::vector<progpu_native_sparse_strip_gradient_stop> stops;
};

void add_rect_contour(
    std::vector<progpu_native_sparse_strip_segment>& segs,
    std::uint32_t path_idx,
    float x0,
    float y0,
    float x1,
    float y1,
    bool reverse = false) {
    const std::array<std::array<float, 2>, 4> pts = reverse
        ? std::array<std::array<float, 2>, 4>{{{x0, y0}, {x0, y1}, {x1, y1}, {x1, y0}}}
        : std::array<std::array<float, 2>, 4>{{{x0, y0}, {x1, y0}, {x1, y1}, {x0, y1}}};
    for (std::size_t i = 0U; i < 4U; ++i) {
        const auto& a = pts[i];
        const auto& b = pts[(i + 1U) % 4U];
        progpu_native_sparse_strip_segment s{};
        s.p0[0] = a[0]; s.p0[1] = a[1];
        s.p1[0] = b[0]; s.p1[1] = b[1];
        s.segment_type = PROGPU_NATIVE_SPARSE_SEG_LINE;
        s.path_index = path_idx;
        segs.push_back(s);
    }
}

SparseTestScene build_sparse_test_scene(float width, float height) {
    SparseTestScene sc;

    // 0: Solid concave chevron extending past left viewport edge (tests x=0 backdrop clamping)
    {
        progpu_native_sparse_strip_path_desc p{};
        make_identity(p.transform);
        p.color[0] = 0.12F; p.color[1] = 0.55F; p.color[2] = 0.92F; p.color[3] = 1.0F;
        p.clip_rect[0] = 0.0F; p.clip_rect[1] = 0.0F; p.clip_rect[2] = width; p.clip_rect[3] = height;
        p.fill_rule = PROGPU_NATIVE_SPARSE_FILL_NONZERO;
        p.paint_type = PROGPU_NATIVE_SPARSE_PAINT_SOLID;
        sc.paths.push_back(p);
        const std::array<std::array<float, 2>, 5> poly = {{
            {-12.0F, 10.0F}, {54.0F, 14.0F}, {32.0F, 36.0F}, {54.0F, 58.0F}, {-12.0F, 62.0F}}};
        for (std::size_t i = 0U; i < poly.size(); ++i) {
            progpu_native_sparse_strip_segment s{};
            s.p0[0] = poly[i][0]; s.p0[1] = poly[i][1];
            s.p1[0] = poly[(i + 1U) % poly.size()][0]; s.p1[1] = poly[(i + 1U) % poly.size()][1];
            s.segment_type = PROGPU_NATIVE_SPARSE_SEG_LINE;
            s.path_index = 0U;
            sc.segments.push_back(s);
        }
    }

    // 1: EvenOdd concentric ring with transparent hole
    {
        progpu_native_sparse_strip_path_desc p{};
        make_identity(p.transform);
        p.color[0] = 0.95F; p.color[1] = 0.35F; p.color[2] = 0.18F; p.color[3] = 0.9F;
        p.clip_rect[0] = 0.0F; p.clip_rect[1] = 0.0F; p.clip_rect[2] = width; p.clip_rect[3] = height;
        p.fill_rule = PROGPU_NATIVE_SPARSE_FILL_EVENODD;
        p.paint_type = PROGPU_NATIVE_SPARSE_PAINT_SOLID;
        sc.paths.push_back(p);
        add_rect_contour(sc.segments, 1U, 66.0F, 12.0F, 118.0F, 64.0F, false);
        add_rect_contour(sc.segments, 1U, 80.0F, 26.0F, 104.0F, 50.0F, false);
    }

    // 2: Linear gradient quadratic/cubic arch
    {
        const auto stop_off = static_cast<std::uint32_t>(sc.stops.size());
        sc.stops.push_back(progpu_native_sparse_strip_gradient_stop{{0.10F, 0.90F, 0.45F, 1.0F}, 0.0F, 0.0F, 0.0F, 0.0F});
        sc.stops.push_back(progpu_native_sparse_strip_gradient_stop{{0.95F, 0.85F, 0.10F, 0.85F}, 1.0F, 0.0F, 0.0F, 0.0F});

        progpu_native_sparse_strip_path_desc p{};
        make_identity(p.transform);
        p.color[0] = 1.0F; p.color[1] = 1.0F; p.color[2] = 1.0F; p.color[3] = 1.0F;
        p.clip_rect[0] = 0.0F; p.clip_rect[1] = 0.0F; p.clip_rect[2] = width; p.clip_rect[3] = height;
        p.paint_params0[0] = 10.0F; p.paint_params0[1] = 72.0F;
        p.paint_params0[2] = 70.0F; p.paint_params0[3] = 118.0F;
        p.paint_params1[0] = 0.0F; p.paint_params1[3] = 1.0F;
        p.fill_rule = PROGPU_NATIVE_SPARSE_FILL_NONZERO;
        p.paint_type = PROGPU_NATIVE_SPARSE_PAINT_LINEAR_GRADIENT;
        p.stop_offset = stop_off;
        p.stop_count = 2U;
        sc.paths.push_back(p);

        progpu_native_sparse_strip_segment s0{};
        s0.p0[0] = 12.0F; s0.p0[1] = 116.0F;
        s0.p1[0] = 40.0F; s0.p1[1] = 64.0F;
        s0.p2[0] = 68.0F; s0.p2[1] = 116.0F;
        s0.segment_type = PROGPU_NATIVE_SPARSE_SEG_QUAD;
        s0.path_index = 2U;
        sc.segments.push_back(s0);

        progpu_native_sparse_strip_segment s1{};
        s1.p0[0] = 68.0F; s1.p0[1] = 116.0F;
        s1.p1[0] = 12.0F; s1.p1[1] = 116.0F;
        s1.segment_type = PROGPU_NATIVE_SPARSE_SEG_LINE;
        s1.path_index = 2U;
        sc.segments.push_back(s1);
    }

    // 3: Clipped radial gradient cubic circle
    {
        const auto stop_off = static_cast<std::uint32_t>(sc.stops.size());
        sc.stops.push_back(progpu_native_sparse_strip_gradient_stop{{0.98F, 0.25F, 0.78F, 1.0F}, 0.0F, 0.0F, 0.0F, 0.0F});
        sc.stops.push_back(progpu_native_sparse_strip_gradient_stop{{0.22F, 0.12F, 0.85F, 0.90F}, 1.0F, 0.0F, 0.0F, 0.0F});

        progpu_native_sparse_strip_path_desc p{};
        make_identity(p.transform);
        p.color[0] = 1.0F; p.color[1] = 1.0F; p.color[2] = 1.0F; p.color[3] = 1.0F;
        p.clip_rect[0] = 74.0F; p.clip_rect[1] = 70.0F; p.clip_rect[2] = 122.0F; p.clip_rect[3] = 120.0F;
        p.paint_params0[0] = 96.0F; p.paint_params0[1] = 96.0F; p.paint_params0[2] = 24.0F;
        p.paint_params1[0] = 0.0F; p.paint_params1[3] = 1.0F;
        p.fill_rule = PROGPU_NATIVE_SPARSE_FILL_NONZERO;
        p.paint_type = PROGPU_NATIVE_SPARSE_PAINT_RADIAL_GRADIENT;
        p.stop_offset = stop_off;
        p.stop_count = 2U;
        sc.paths.push_back(p);

        const float cx = 96.0F;
        const float cy = 96.0F;
        const float r = 22.0F;
        const float c = r * 0.5522848F;
        const std::array<std::array<float, 8>, 4> arcs = {{
            {cx + r, cy, cx + r, cy + c, cx + c, cy + r, cx, cy + r},
            {cx, cy + r, cx - c, cy + r, cx - r, cy + c, cx - r, cy},
            {cx - r, cy, cx - r, cy - c, cx - c, cy - r, cx, cy - r},
            {cx, cy - r, cx + c, cy - r, cx + r, cy - c, cx + r, cy},
        }};
        for (const auto& a : arcs) {
            progpu_native_sparse_strip_segment s{};
            s.p0[0] = a[0]; s.p0[1] = a[1];
            s.p1[0] = a[2]; s.p1[1] = a[3];
            s.p2[0] = a[4]; s.p2[1] = a[5];
            s.p3[0] = a[6]; s.p3[1] = a[7];
            s.segment_type = PROGPU_NATIVE_SPARSE_SEG_CUBIC;
            s.path_index = 3U;
            sc.segments.push_back(s);
        }
    }

    return sc;
}

std::vector<progpu_native_slug_curve> build_quadratic_o_glyph() {
    // TrueType-style quadratic Bezier ring 'O' in normalized em coordinates [0, 1] x [0, 1].
    std::vector<progpu_native_slug_curve> out;
    auto add_quad_circle = [&](float cx, float cy, float r, bool ccw) {
        const std::array<std::array<float, 2>, 8> oct = {{
            {cx + r, cy}, {cx + r, cy + r}, {cx, cy + r}, {cx - r, cy + r},
            {cx - r, cy}, {cx - r, cy - r}, {cx, cy - r}, {cx + r, cy - r}}};
        auto mid = [](const std::array<float, 2>& a, const std::array<float, 2>& b) {
            return std::array<float, 2>{0.5F * (a[0] + b[0]), 0.5F * (a[1] + b[1])};
        };
        for (int i = 0; i < 8; ++i) {
            const int idx0 = ccw ? i : ((8 - i) % 8);
            const int idx1 = ccw ? ((i + 1) % 8) : ((7 - i) % 8);
            const int idx2 = ccw ? ((i + 2) % 8) : ((6 - i + 8) % 8);
            const auto p0 = mid(oct[static_cast<std::size_t>(idx0)], oct[static_cast<std::size_t>(idx1)]);
            const auto p1 = oct[static_cast<std::size_t>(idx1)];
            const auto p2 = mid(oct[static_cast<std::size_t>(idx1)], oct[static_cast<std::size_t>(idx2)]);
            progpu_native_slug_curve c{};
            c.p0[0] = p0[0]; c.p0[1] = p0[1];
            c.p1[0] = p1[0]; c.p1[1] = p1[1];
            c.p2[0] = p2[0]; c.p2[1] = p2[1];
            c.curve_kind = PROGPU_NATIVE_SLUG_CURVE_QUAD;
            out.push_back(c);
        }
    };
    add_quad_circle(0.5F, 0.5F, 0.44F, true);
    add_quad_circle(0.5F, 0.5F, 0.22F, false);
    return out;
}

std::vector<progpu_native_slug_curve> build_cubic_s_glyph() {
    // OpenType CFF-style cubic Bezier curved pillar glyph in [0.1, 0.9] x [0.05, 0.95].
    std::vector<progpu_native_slug_curve> out;
    auto push_cubic = [&](float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3) {
        progpu_native_slug_curve c{};
        c.p0[0] = x0; c.p0[1] = y0;
        c.p1[0] = x1; c.p1[1] = y1;
        c.p2[0] = x2; c.p2[1] = y2;
        c.p3[0] = x3; c.p3[1] = y3;
        c.curve_kind = PROGPU_NATIVE_SLUG_CURVE_CUBIC;
        out.push_back(c);
    };
    auto push_line = [&](float x0, float y0, float x1, float y1) {
        progpu_native_slug_curve c{};
        c.p0[0] = x0; c.p0[1] = y0;
        c.p1[0] = x1; c.p1[1] = y1;
        c.curve_kind = PROGPU_NATIVE_SLUG_CURVE_LINE;
        out.push_back(c);
    };
    push_line(0.18F, 0.10F, 0.46F, 0.10F);
    push_cubic(0.46F, 0.10F, 0.88F, 0.30F, 0.20F, 0.65F, 0.78F, 0.90F);
    push_line(0.78F, 0.90F, 0.50F, 0.90F);
    push_cubic(0.50F, 0.90F, 0.04F, 0.68F, 0.72F, 0.34F, 0.18F, 0.10F);
    return out;
}

void test_execution_policy() {
    std::uint32_t path = 99U;

    // SparseStrip policy
    check(progpu_native_sparse_strip_resolve_execution(
        PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO, 1U, &path) == PROGPU_NATIVE_STATUS_SUCCESS &&
        path == PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE, "SparseStrip Auto+compute");
    check(progpu_native_sparse_strip_resolve_execution(
        PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO, 0U, &path) == PROGPU_NATIVE_STATUS_SUCCESS &&
        path == PROGPU_NATIVE_COMPUTE_PATH_RASTER_SHADER, "SparseStrip Auto-compute");
    check(progpu_native_sparse_strip_resolve_execution(
        PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE, 0U, &path) == PROGPU_NATIVE_STATUS_UNSUPPORTED,
        "SparseStrip ForceNativeCompute must fail closed without compute");
    check(progpu_native_sparse_strip_resolve_execution(
        PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_INTRINSIC_SIMD_CPU, 0U, &path) == PROGPU_NATIVE_STATUS_SUCCESS &&
        path == PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU, "SparseStrip ForceSimd");
    check(progpu_native_sparse_strip_resolve_execution(
        PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_SCALAR_CPU, 1U, &path) == PROGPU_NATIVE_STATUS_SUCCESS &&
        path == PROGPU_NATIVE_COMPUTE_PATH_SCALAR_CPU, "SparseStrip ForceScalar");

    // Slug policy
    check(progpu_native_slug_glyph_resolve_execution(
        PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO, 1U, &path) == PROGPU_NATIVE_STATUS_SUCCESS &&
        path == PROGPU_NATIVE_COMPUTE_PATH_FRAGMENT_SHADER, "Slug Auto -> FragmentShader");
    check(progpu_native_slug_glyph_resolve_execution(
        PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE, 0U, &path) == PROGPU_NATIVE_STATUS_UNSUPPORTED,
        "Slug ForceNativeCompute must fail closed without compute");
    check(progpu_native_slug_glyph_resolve_execution(
        PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE, 1U, &path) == PROGPU_NATIVE_STATUS_SUCCESS &&
        path == PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE, "Slug ForceNativeCompute+compute");

    // Null GPU device fail-closed vs Auto graceful degradation
    progpu_native_sparse_strip_context* ctx = nullptr;
    check(progpu_native_sparse_strip_context_create(
        nullptr, nullptr, PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE, &ctx) ==
        PROGPU_NATIVE_STATUS_UNSUPPORTED && ctx == nullptr,
        "Null device + ForceNativeCompute must fail closed");
    check(progpu_native_sparse_strip_context_create(
        nullptr, nullptr, PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO, &ctx) ==
        PROGPU_NATIVE_STATUS_SUCCESS && ctx != nullptr,
        "Null device + Auto degrades to SIMD CPU");
    check(progpu_native_sparse_strip_context_get_execution_path(ctx, &path) ==
        PROGPU_NATIVE_STATUS_SUCCESS && path == PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU,
        "Null device + Auto reports IntrinsicSimdCpu");
    progpu_native_sparse_strip_context_destroy(ctx);
}

struct DeviceRequest {
    WGPUDevice device = nullptr;
    std::atomic_bool done{false};
};

void on_device_req(WGPURequestDeviceStatus st, WGPUDevice dev, const char*, void* ud) {
    auto* r = static_cast<DeviceRequest*>(ud);
    if (st == WGPURequestDeviceStatus_Success) {
        r->device = dev;
    }
    r->done.store(true, std::memory_order_release);
}

void on_device_lost(WGPUDeviceLostReason reason, const char* message, void*) {
    if (reason != WGPUDeviceLostReason_Destroyed) {
        std::cerr << "[SparseStripSlugTest] WebGPU device lost (reason="
                  << static_cast<int>(reason) << "): "
                  << (message != nullptr ? message : "") << std::endl;
    }
}

void on_uncaptured_error(WGPUErrorType type, const char* message, void*) {
    std::cerr << "[SparseStripSlugTest] WebGPU error (type="
              << static_cast<int>(type) << "): "
              << (message != nullptr ? message : "") << std::endl;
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

bool acquire_wgpu_device(WGPUInstance& inst, WGPUAdapter& adapter, WGPUDevice& device, WGPUQueue& queue) {
    WGPUInstanceExtras extras{};
    extras.chain.sType = static_cast<WGPUSType>(WGPUSType_InstanceExtras);
    extras.backends = platform_backends();
    extras.flags = WGPUInstanceFlag_Validation;

    WGPUInstanceDescriptor idesc{};
    idesc.nextInChain = &extras.chain;
    inst = wgpuCreateInstance(&idesc);
    if (inst == nullptr) {
        return false;
    }
    WGPUInstanceEnumerateAdapterOptions opts{};
    opts.backends = platform_backends();
    const std::size_t count = wgpuInstanceEnumerateAdapters(inst, &opts, nullptr);
    if (count == 0U) {
        return false;
    }
    std::vector<WGPUAdapter> adapters(count);
    (void)wgpuInstanceEnumerateAdapters(inst, &opts, adapters.data());
    adapter = adapters[0];
    for (std::size_t i = 1U; i < adapters.size(); ++i) {
        wgpuAdapterRelease(adapters[i]);
    }

    WGPUAdapterProperties props{};
    wgpuAdapterGetProperties(adapter, &props);
    std::cout << "[SparseStripSlugTest] Adapter='"
              << (props.name != nullptr ? props.name : "unknown")
              << "' backend=" << static_cast<int>(props.backendType)
              << " type=" << static_cast<int>(props.adapterType) << std::endl;

    DeviceRequest req{};
    WGPUDeviceDescriptor ddesc{};
    ddesc.label = "ProGPU SparseStrip & Slug Test Device";
    ddesc.defaultQueue.label = "ProGPU SparseStrip & Slug Test Queue";
    ddesc.deviceLostCallback = on_device_lost;
    wgpuAdapterRequestDevice(adapter, &ddesc, on_device_req, &req);
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(15);
    while (!req.done.load(std::memory_order_acquire)) {
        if (std::chrono::steady_clock::now() >= deadline) {
            return false;
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    if (req.device == nullptr) {
        return false;
    }
    wgpuDeviceSetUncapturedErrorCallback(req.device, on_uncaptured_error, nullptr);
    device = req.device;
    queue = wgpuDeviceGetQueue(device);
    return queue != nullptr;
}

void test_sparse_strip_all_5_paths(WGPUDevice device, WGPUQueue queue) {
    constexpr std::uint32_t W = 128U;
    constexpr std::uint32_t H = 128U;
    constexpr float clear[4] = {0.0F, 0.0F, 0.0F, 0.0F};
    const auto scene = build_sparse_test_scene(static_cast<float>(W), static_cast<float>(H));

    auto run_path = [&](std::uint32_t pref, bool pure_compute, std::uint32_t expected_path,
                        std::vector<std::uint32_t>& out_px,
                        progpu_native_sparse_strip_counters& out_cnt) {
        progpu_native_sparse_strip_context* ctx = nullptr;
        check(progpu_native_sparse_strip_context_create(device, queue, pref, &ctx) ==
            PROGPU_NATIVE_STATUS_SUCCESS && ctx != nullptr, "create sparse strip context");
        std::uint32_t resolved = 99U;
        check(progpu_native_sparse_strip_context_get_execution_path(ctx, &resolved) ==
            PROGPU_NATIVE_STATUS_SUCCESS && resolved == expected_path, "resolved sparse strip path");
        out_px.assign(static_cast<std::size_t>(W) * H, 0U);
        std::memset(&out_cnt, 0, sizeof(out_cnt));
        out_cnt.struct_size = static_cast<std::uint32_t>(sizeof(out_cnt));
        check(progpu_native_sparse_strip_context_render_rgba(
            ctx,
            scene.paths.data(), static_cast<std::uint32_t>(scene.paths.size()),
            scene.segments.data(), static_cast<std::uint32_t>(scene.segments.size()),
            scene.stops.data(), static_cast<std::uint32_t>(scene.stops.size()),
            W, H, 1.0F, clear, pure_compute ? 1U : 0U,
            out_px.data(), out_px.size(), &out_cnt) == PROGPU_NATIVE_STATUS_SUCCESS,
            "render sparse strip");
        check(out_cnt.overflow_flags == 0U, "zero overflow flags");
        check(out_cnt.strip_count > 0U, "non-zero strip count");
        progpu_native_sparse_strip_context_destroy(ctx);
    };

    std::vector<std::uint32_t> px_scalar, px_simd, px_hybrid, px_gpu_indirect, px_gpu_compute;
    progpu_native_sparse_strip_counters c_scalar, c_simd, c_hybrid, c_indirect, c_compute;

    run_path(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_SCALAR_CPU, false, PROGPU_NATIVE_COMPUTE_PATH_SCALAR_CPU, px_scalar, c_scalar);
    run_path(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_INTRINSIC_SIMD_CPU, false, PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU, px_simd, c_simd);
    run_path(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_RASTER_SHADER, false, PROGPU_NATIVE_COMPUTE_PATH_RASTER_SHADER, px_hybrid, c_hybrid);
    run_path(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE, false, PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE, px_gpu_indirect, c_indirect);
    run_path(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE, true, PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE, px_gpu_compute, c_compute);

    const auto d_simd = compare_rgba(px_scalar, px_simd, 0U);
    const auto d_hybrid = compare_rgba(px_scalar, px_hybrid, 0U);
    const auto d_indirect = compare_rgba(px_scalar, px_gpu_indirect, 0U);
    const auto d_compute = compare_rgba(px_scalar, px_gpu_compute, 0U);
    const auto d_gpu_pair = compare_rgba(px_gpu_indirect, px_gpu_compute, 0U);

    std::cout << "[SparseStrip 5-Path Differential] non_clear=" << d_simd.non_clear_a
              << " strips(cpu=" << c_scalar.strip_count << ", gpu=" << c_indirect.strip_count << ")"
              << " MAE(simd=" << d_simd.mae
              << ", hybrid=" << d_hybrid.mae
              << ", gpu_indirect=" << d_indirect.mae
              << ", gpu_compute=" << d_compute.mae
              << ", gpu_pair=" << d_gpu_pair.mae << ")\n";

    check(d_simd.non_clear_a > 2000U, "SparseStrip rendered significant ink");
    check(d_simd.mae <= 1.0, "SIMD vs Scalar MAE <= 1.0");
    check(d_hybrid.mae <= 2.5, "Hybrid RasterShader vs Scalar MAE <= 2.5");
    check(d_indirect.mae <= 2.5, "GPU NativeCompute Indirect vs Scalar MAE <= 2.5");
    check(d_compute.mae <= 2.5, "GPU NativeCompute PureCompute vs Scalar MAE <= 2.5");
    check(d_gpu_pair.mae <= 1.5, "GPU Indirect vs GPU PureCompute MAE <= 1.5");
}

void test_slug_all_4_paths_and_pinch_zoom(WGPUDevice device, WGPUQueue queue) {
    constexpr std::uint32_t W = 128U;
    constexpr std::uint32_t H = 128U;
    constexpr float clear[4] = {0.0F, 0.0F, 0.0F, 0.0F};
    float vp[16];
    make_ortho_vp(static_cast<float>(W), static_cast<float>(H), vp);

    const auto glyph_o = build_quadratic_o_glyph();
    const auto glyph_s = build_cubic_s_glyph();

    auto make_instances = [](std::uint32_t id_o, std::uint32_t id_s) {
        std::vector<progpu_native_slug_instance_desc> insts;
        progpu_native_slug_instance_desc i0{};
        make_translate_scale(10.0F, 24.0F, 52.0F, 52.0F, i0.transform);
        i0.color[0] = 0.95F; i0.color[1] = 0.95F; i0.color[2] = 0.98F; i0.color[3] = 1.0F;
        i0.glyph_index = id_o;
        i0.sample_mode = PROGPU_NATIVE_SLUG_SAMPLE_ANALYTIC;
        insts.push_back(i0);

        progpu_native_slug_instance_desc i1{};
        make_translate_scale(66.0F, 22.0F, 54.0F, 64.0F, i1.transform);
        i1.color[0] = 0.20F; i1.color[1] = 0.88F; i1.color[2] = 0.95F; i1.color[3] = 1.0F;
        i1.glyph_index = id_s;
        i1.sample_mode = PROGPU_NATIVE_SLUG_SAMPLE_ANALYTIC;
        insts.push_back(i1);
        return insts;
    };

    auto run_slug = [&](std::uint32_t pref, std::uint32_t expected_path, std::vector<std::uint32_t>& out_px) {
        progpu_native_slug_context* ctx = nullptr;
        check(progpu_native_slug_context_create(device, queue, pref, &ctx) ==
            PROGPU_NATIVE_STATUS_SUCCESS && ctx != nullptr, "create slug context");
        std::uint32_t resolved = 99U;
        check(progpu_native_slug_context_get_execution_path(ctx, &resolved) ==
            PROGPU_NATIVE_STATUS_SUCCESS && resolved == expected_path, "resolved slug path");

        std::uint32_t id_o = 0U, id_s = 0U;
        check(progpu_native_slug_context_add_glyph(ctx, glyph_o.data(), static_cast<std::uint32_t>(glyph_o.size()),
            PROGPU_NATIVE_SPARSE_FILL_NONZERO, &id_o) == PROGPU_NATIVE_STATUS_SUCCESS, "add O");
        check(progpu_native_slug_context_add_glyph(ctx, glyph_s.data(), static_cast<std::uint32_t>(glyph_s.size()),
            PROGPU_NATIVE_SPARSE_FILL_NONZERO, &id_s) == PROGPU_NATIVE_STATUS_SUCCESS, "add S");

        const auto insts = make_instances(id_o, id_s);
        out_px.assign(static_cast<std::size_t>(W) * H, 0U);
        progpu_native_slug_glyph_counters cnt{};
        cnt.struct_size = static_cast<std::uint32_t>(sizeof(cnt));
        check(progpu_native_slug_context_render_rgba(
            ctx, insts.data(), static_cast<std::uint32_t>(insts.size()),
            vp, W, H, 1.0F, clear, out_px.data(), out_px.size(), &cnt) == PROGPU_NATIVE_STATUS_SUCCESS,
            "render slug");
        check(cnt.cached_glyph_count == 2U, "cached glyph count == 2");
        progpu_native_slug_context_destroy(ctx);
    };

    std::vector<std::uint32_t> px_scalar, px_simd, px_frag, px_compute;
    run_slug(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_SCALAR_CPU, PROGPU_NATIVE_COMPUTE_PATH_SCALAR_CPU, px_scalar);
    run_slug(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_INTRINSIC_SIMD_CPU, PROGPU_NATIVE_COMPUTE_PATH_INTRINSIC_SIMD_CPU, px_simd);
    run_slug(PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO, PROGPU_NATIVE_COMPUTE_PATH_FRAGMENT_SHADER, px_frag);
    run_slug(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE, PROGPU_NATIVE_COMPUTE_PATH_NATIVE_COMPUTE, px_compute);

    const auto d_simd = compare_rgba(px_scalar, px_simd, 0U);
    const auto d_frag = compare_rgba(px_scalar, px_frag, 0U);
    const auto d_comp = compare_rgba(px_scalar, px_compute, 0U);
    const auto d_gpu_pair = compare_rgba(px_frag, px_compute, 0U);

    std::cout << "[Slug 4-Path Differential] non_clear=" << d_simd.non_clear_a
              << " MAE(simd=" << d_simd.mae
              << ", frag=" << d_frag.mae
              << ", compute=" << d_comp.mae
              << ", frag_vs_compute=" << d_gpu_pair.mae << ")\n";

    check(d_simd.non_clear_a > 1200U, "Slug rendered significant glyph ink");
    check(d_simd.mae <= 1.0, "Slug SIMD vs Scalar MAE <= 1.0");
    check(d_frag.mae <= 2.5, "Slug Fragment vs Scalar MAE <= 2.5");
    check(d_comp.mae <= 2.5, "Slug Compute vs Scalar MAE <= 2.5");
    check(d_gpu_pair.mae <= 2.5, "Slug Fragment vs Compute MAE <= 2.5");

    // 20-frame CAD pinch-zoom sweep (0.25x -> 32.0x) with 3D tilt + ZERO curve re-uploads!
    progpu_native_slug_context* zoom_ctx = nullptr;
    check(progpu_native_slug_context_create(device, queue, PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO, &zoom_ctx) ==
        PROGPU_NATIVE_STATUS_SUCCESS && zoom_ctx != nullptr, "create zoom slug context");
    std::uint32_t id_o = 0U, id_s = 0U;
    check(progpu_native_slug_context_add_glyph(zoom_ctx, glyph_o.data(), static_cast<std::uint32_t>(glyph_o.size()),
        PROGPU_NATIVE_SPARSE_FILL_NONZERO, &id_o) == PROGPU_NATIVE_STATUS_SUCCESS, "zoom add O");
    check(progpu_native_slug_context_add_glyph(zoom_ctx, glyph_s.data(), static_cast<std::uint32_t>(glyph_s.size()),
        PROGPU_NATIVE_SPARSE_FILL_NONZERO, &id_s) == PROGPU_NATIVE_STATUS_SUCCESS, "zoom add S");

    std::vector<std::uint32_t> frame_px(static_cast<std::size_t>(W) * H, 0U);
    std::uint64_t initial_upload = 0U;
    for (int f = 0; f < 20; ++f) {
        const float t = static_cast<float>(f) / 19.0F;
        const float zoom = 0.25F * std::pow(128.0F, t);  // 0.25x -> 32.0x
        // Anchor focal point on the actual curved outer stem of 'O' at em (0.83, 0.50)
        // so every zoom level keeps live curved ink visible inside the viewport.
        const float base_size = 48.0F * zoom;
        const float anchor_x = 0.83F;
        const float anchor_y = 0.50F;
        const float tx = static_cast<float>(W) * 0.5F - anchor_x * base_size;
        const float ty = static_cast<float>(H) * 0.5F - anchor_y * base_size;

        progpu_native_slug_instance_desc inst{};
        make_translate_scale(tx, ty, base_size, base_size, inst.transform);
        // Apply slight projective skew on perspective row to test 3D transform invariance.
        inst.transform[3] = 0.0002F;
        inst.color[0] = 1.0F; inst.color[1] = 0.92F; inst.color[2] = 0.35F; inst.color[3] = 1.0F;
        inst.glyph_index = id_o;
        inst.sample_mode = PROGPU_NATIVE_SLUG_SAMPLE_SUPERSAMPLED_2X2;

        progpu_native_slug_glyph_counters cnt{};
        cnt.struct_size = static_cast<std::uint32_t>(sizeof(cnt));
        check(progpu_native_slug_context_render_rgba(
            zoom_ctx, &inst, 1U, vp, W, H, 2.0F, clear, frame_px.data(), frame_px.size(), &cnt) ==
            PROGPU_NATIVE_STATUS_SUCCESS, "zoom frame render");

        std::size_t ink = 0U;
        for (std::uint32_t px : frame_px) {
            if (px != 0U) {
                ++ink;
            }
        }
        check(ink > 10U, "pinch-zoom frame contains crisp visible ink");
        if (f == 0) {
            check(cnt.last_frame_uploaded_cache_bytes > 0U, "frame 0 uploads curve cache once");
            initial_upload = cnt.last_frame_uploaded_cache_bytes;
        } else {
            check(cnt.last_frame_uploaded_cache_bytes == 0U,
                "zoom frames 1..19 upload ZERO curve cache bytes");
            check(cnt.total_uploaded_cache_bytes == initial_upload,
                "cumulative uploaded bytes remain constant across 20x pinch-zoom sweep");
        }
    }
    std::cout << "[Slug 20-Frame Pinch-Zoom 0.25x->32x] initial_upload=" << initial_upload
              << " bytes, frames 1..19 reupload=0 bytes (PASS)\n";
    progpu_native_slug_context_destroy(zoom_ctx);
}

void test_sparse_strip_semitransparent_clear_zoomed_gradients_and_buffer_reuse(
    WGPUDevice device, WGPUQueue queue) {
    constexpr std::uint32_t W = 128U;
    constexpr std::uint32_t H = 96U;
    constexpr float clear[4] = {0.18F, 0.32F, 0.55F, 0.50F};

    // Build a zoomed linear + radial gradient scene with a non-identity similarity transform.
    SparseTestScene sc;
    sc.stops.push_back(progpu_native_sparse_strip_gradient_stop{{0.95F, 0.25F, 0.15F, 1.0F}, 0.0F, 0.0F, 0.0F, 0.0F});
    sc.stops.push_back(progpu_native_sparse_strip_gradient_stop{{0.15F, 0.45F, 0.95F, 1.0F}, 1.0F, 0.0F, 0.0F, 0.0F});

    progpu_native_sparse_strip_path_desc p0{};
    make_translate_scale(-20.0F, -14.0F, 2.2F, 2.2F, p0.transform);
    p0.color[0] = 1.0F; p0.color[1] = 1.0F; p0.color[2] = 1.0F; p0.color[3] = 1.0F;
    p0.clip_rect[0] = 0.0F; p0.clip_rect[1] = 0.0F;
    p0.clip_rect[2] = static_cast<float>(W); p0.clip_rect[3] = static_cast<float>(H);
    p0.paint_params0[0] = 12.0F; p0.paint_params0[1] = 10.0F;
    p0.paint_params0[2] = 58.0F; p0.paint_params0[3] = 44.0F;
    p0.paint_params1[0] = 0.0F; p0.paint_params1[3] = 0.90F;
    p0.fill_rule = PROGPU_NATIVE_SPARSE_FILL_NONZERO;
    p0.paint_type = PROGPU_NATIVE_SPARSE_PAINT_LINEAR_GRADIENT;
    p0.stop_offset = 0U;
    p0.stop_count = 2U;
    sc.paths.push_back(p0);
    auto add_line = [&](std::uint32_t pi, float x0, float y0, float x1, float y1) {
        progpu_native_sparse_strip_segment s{};
        s.p0[0] = x0; s.p0[1] = y0;
        s.p1[0] = x1; s.p1[1] = y1;
        s.segment_type = PROGPU_NATIVE_SPARSE_SEG_LINE;
        s.path_index = pi;
        sc.segments.push_back(s);
    };
    add_line(0U, 12.0F, 10.0F, 58.0F, 10.0F);
    add_line(0U, 58.0F, 10.0F, 58.0F, 44.0F);
    add_line(0U, 58.0F, 44.0F, 12.0F, 44.0F);
    add_line(0U, 12.0F, 44.0F, 12.0F, 10.0F);

    progpu_native_sparse_strip_context* gpu_ctx = nullptr;
    progpu_native_sparse_strip_context* simd_ctx = nullptr;
    progpu_native_sparse_strip_context* scalar_ctx = nullptr;
    check(progpu_native_sparse_strip_context_create(
        device, queue, PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE, &gpu_ctx) ==
        PROGPU_NATIVE_STATUS_SUCCESS, "create reusable gpu sparse ctx");
    check(progpu_native_sparse_strip_context_create(
        device, queue, PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_INTRINSIC_SIMD_CPU, &simd_ctx) ==
        PROGPU_NATIVE_STATUS_SUCCESS, "create simd sparse ctx");
    check(progpu_native_sparse_strip_context_create(
        device, queue, PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_SCALAR_CPU, &scalar_ctx) ==
        PROGPU_NATIVE_STATUS_SUCCESS, "create scalar sparse ctx");

    // Multi-frame render on the SAME GPU context to exercise retained scratch buffer reuse
    // across varying scene sizes and both indirect & pure-compute composite paths.
    std::vector<std::uint32_t> px_scalar(static_cast<std::size_t>(W) * H, 0U);
    std::vector<std::uint32_t> px_simd(static_cast<std::size_t>(W) * H, 0U);
    std::vector<std::uint32_t> px_gpu_ind(static_cast<std::size_t>(W) * H, 0U);
    std::vector<std::uint32_t> px_gpu_comp(static_cast<std::size_t>(W) * H, 0U);

    progpu_native_sparse_strip_counters cnt{};
    cnt.struct_size = static_cast<std::uint32_t>(sizeof(cnt));

    check(progpu_native_sparse_strip_context_render_rgba(
        scalar_ctx, sc.paths.data(), static_cast<std::uint32_t>(sc.paths.size()),
        sc.segments.data(), static_cast<std::uint32_t>(sc.segments.size()),
        sc.stops.data(), static_cast<std::uint32_t>(sc.stops.size()),
        W, H, 1.0F, clear, 0U, px_scalar.data(), px_scalar.size(), &cnt) == PROGPU_NATIVE_STATUS_SUCCESS,
        "scalar semi-transparent clear + zoomed gradient");
    check(progpu_native_sparse_strip_context_render_rgba(
        simd_ctx, sc.paths.data(), static_cast<std::uint32_t>(sc.paths.size()),
        sc.segments.data(), static_cast<std::uint32_t>(sc.segments.size()),
        sc.stops.data(), static_cast<std::uint32_t>(sc.stops.size()),
        W, H, 1.0F, clear, 0U, px_simd.data(), px_simd.size(), &cnt) == PROGPU_NATIVE_STATUS_SUCCESS,
        "simd semi-transparent clear + zoomed gradient");

    for (int frame = 0; frame < 3; ++frame) {
        check(progpu_native_sparse_strip_context_render_rgba(
            gpu_ctx, sc.paths.data(), static_cast<std::uint32_t>(sc.paths.size()),
            sc.segments.data(), static_cast<std::uint32_t>(sc.segments.size()),
            sc.stops.data(), static_cast<std::uint32_t>(sc.stops.size()),
            W, H, 1.0F, clear, 0U, px_gpu_ind.data(), px_gpu_ind.size(), &cnt) == PROGPU_NATIVE_STATUS_SUCCESS,
            "gpu reused indirect frame");
        check(cnt.overflow_flags == 0U, "zero overflow on reused gpu indirect frame");
        check(progpu_native_sparse_strip_context_render_rgba(
            gpu_ctx, sc.paths.data(), static_cast<std::uint32_t>(sc.paths.size()),
            sc.segments.data(), static_cast<std::uint32_t>(sc.segments.size()),
            sc.stops.data(), static_cast<std::uint32_t>(sc.stops.size()),
            W, H, 1.0F, clear, 1U, px_gpu_comp.data(), px_gpu_comp.size(), &cnt) == PROGPU_NATIVE_STATUS_SUCCESS,
            "gpu reused pure-compute frame");
        check(cnt.overflow_flags == 0U, "zero overflow on reused gpu pure-compute frame");
    }

    const auto d_simd = compare_rgba(px_scalar, px_simd, 0U);
    const auto d_ind = compare_rgba(px_scalar, px_gpu_ind, 0U);
    const auto d_comp = compare_rgba(px_scalar, px_gpu_comp, 0U);
    const auto d_pair = compare_rgba(px_gpu_ind, px_gpu_comp, 0U);
    std::cout << "[SparseStrip SemiClear+ZoomGrad+Reuse] MAE(simd=" << d_simd.mae
              << ", ind=" << d_ind.mae << ", comp=" << d_comp.mae << ", pair=" << d_pair.mae << ")\n";
    check(d_simd.mae <= 1.0, "SemiClear+ZoomGrad SIMD vs Scalar MAE <= 1.0");
    check(d_ind.mae <= 2.5, "SemiClear+ZoomGrad GPU Indirect vs Scalar MAE <= 2.5");
    check(d_comp.mae <= 2.5, "SemiClear+ZoomGrad GPU PureCompute vs Scalar MAE <= 2.5");
    check(d_pair.mae <= 1.5, "SemiClear+ZoomGrad GPU Indirect vs PureCompute MAE <= 1.5");

    progpu_native_sparse_strip_context_destroy(gpu_ctx);
    progpu_native_sparse_strip_context_destroy(simd_ctx);
    progpu_native_sparse_strip_context_destroy(scalar_ctx);
}

void test_slug_stem_boost_and_2x2_rgss_differential(WGPUDevice device, WGPUQueue queue) {
    constexpr std::uint32_t W = 96U;
    constexpr std::uint32_t H = 96U;
    constexpr float clear[4] = {0.06F, 0.08F, 0.12F, 1.0F};
    float vp[16];
    make_ortho_vp(static_cast<float>(W), static_cast<float>(H), vp);
    const auto glyph_o = build_quadratic_o_glyph();

    auto render_mode = [&](std::uint32_t pref, std::uint32_t flags, float stem_boost,
                           std::vector<std::uint32_t>& out_px) {
        progpu_native_slug_context* ctx = nullptr;
        check(progpu_native_slug_context_create(device, queue, pref, &ctx) == PROGPU_NATIVE_STATUS_SUCCESS,
            "create stem-boost slug ctx");
        std::uint32_t id_o = 0U;
        check(progpu_native_slug_context_add_glyph(ctx, glyph_o.data(), static_cast<std::uint32_t>(glyph_o.size()),
            PROGPU_NATIVE_SPARSE_FILL_NONZERO, &id_o) == PROGPU_NATIVE_STATUS_SUCCESS, "add O for stem boost");
        progpu_native_slug_instance_desc inst{};
        make_translate_scale(22.0F, 22.0F, 48.0F, 48.0F, inst.transform);
        inst.color[0] = 0.96F; inst.color[1] = 0.94F; inst.color[2] = 0.88F; inst.color[3] = 1.0F;
        inst.glyph_index = id_o;
        inst.sample_mode = PROGPU_NATIVE_SLUG_SAMPLE_SUPERSAMPLED_2X2;
        inst.flags = flags;
        inst.extra[1] = 1.0F;
        inst.extra[2] = stem_boost;
        out_px.assign(static_cast<std::size_t>(W) * H, 0U);
        progpu_native_slug_glyph_counters cnt{};
        cnt.struct_size = static_cast<std::uint32_t>(sizeof(cnt));
        check(progpu_native_slug_context_render_rgba(
            ctx, &inst, 1U, vp, W, H, 1.0F, clear, out_px.data(), out_px.size(), &cnt) ==
            PROGPU_NATIVE_STATUS_SUCCESS, "render stem-boost slug");
        progpu_native_slug_context_destroy(ctx);
    };

    std::vector<std::uint32_t> px_scalar, px_simd, px_comp, px_frag, px_unboosted;
    render_mode(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_SCALAR_CPU, 0U, 0.0F, px_unboosted);
    render_mode(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_SCALAR_CPU, 1U, 0.35F, px_scalar);
    render_mode(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_INTRINSIC_SIMD_CPU, 1U, 0.35F, px_simd);
    render_mode(PROGPU_NATIVE_COMPUTE_EXECUTION_FORCE_NATIVE_COMPUTE, 1U, 0.35F, px_comp);
    render_mode(PROGPU_NATIVE_COMPUTE_EXECUTION_AUTO, 1U, 0.35F, px_frag);

    auto sum_luma = [](const std::vector<std::uint32_t>& px) {
        std::uint64_t total = 0U;
        for (std::uint32_t v : px) {
            total += (v & 0xFFU) + ((v >> 8U) & 0xFFU) + ((v >> 16U) & 0xFFU);
        }
        return total;
    };
    check(sum_luma(px_scalar) > sum_luma(px_unboosted),
        "Optical stem boost must increase edge luminance over unboosted rendering");

    const auto d_simd = compare_rgba(px_scalar, px_simd, 0U);
    const auto d_comp = compare_rgba(px_scalar, px_comp, 0U);
    const auto d_frag = compare_rgba(px_scalar, px_frag, 0U);
    std::cout << "[Slug 2x2 RGSS + StemBoost] MAE(simd=" << d_simd.mae
              << ", comp=" << d_comp.mae << ", frag=" << d_frag.mae << ")\n";
    check(d_simd.mae <= 1.0, "StemBoost SIMD vs Scalar MAE <= 1.0");
    check(d_comp.mae <= 2.5, "StemBoost Compute vs Scalar MAE <= 2.5");
    check(d_frag.mae <= 3.0, "StemBoost Fragment vs Scalar MAE <= 3.0");
}

}  // namespace

int main() {
    std::cout << "[SparseStripSlugTest] Phase 1: execution policy" << std::endl;
    test_execution_policy();

    WGPUInstance inst = nullptr;
    WGPUAdapter adapter = nullptr;
    WGPUDevice device = nullptr;
    WGPUQueue queue = nullptr;
    std::cout << "[SparseStripSlugTest] Phase 2: acquire WebGPU device" << std::endl;
    check(acquire_wgpu_device(inst, adapter, device, queue),
        "WebGPU adapter/device acquisition succeeded");

    std::cout << "[SparseStripSlugTest] Phase 3: sparse-strip 5-path differential" << std::endl;
    test_sparse_strip_all_5_paths(device, queue);
    std::cout << "[SparseStripSlugTest] Phase 4: semi-transparent clear, zoomed gradients & buffer reuse" << std::endl;
    test_sparse_strip_semitransparent_clear_zoomed_gradients_and_buffer_reuse(device, queue);
    std::cout << "[SparseStripSlugTest] Phase 5: slug 4-path differential & 20-frame pinch-zoom" << std::endl;
    test_slug_all_4_paths_and_pinch_zoom(device, queue);
    std::cout << "[SparseStripSlugTest] Phase 6: slug 2x2 RGSS & stem boost differential" << std::endl;
    test_slug_stem_boost_and_2x2_rgss_differential(device, queue);

    std::cout << "[SparseStripSlugTest] Phase 7: cleanup" << std::endl;
    wgpuQueueRelease(queue);
    wgpuDeviceRelease(device);
    wgpuAdapterRelease(adapter);
    wgpuInstanceRelease(inst);

    std::cout << "ALL ProGPU.Native Sparse-Strip & Slug tests PASSED!" << std::endl;
    return 0;
}
