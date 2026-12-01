// The CPU time of a frame of 1,000 retained groups (docs/native/retained-groups.md),
// each a translated group of six rectangles and rounded rectangles, against the
// same scene written whole:
//
//   progpu_native_group_benchmark [frames]           the five medians below
//   progpu_native_group_benchmark [frames] steady    the same, with the CPU kept
//                                                    busy for 6 ms after each round
//   progpu_native_group_benchmark [frames] groups    only frames with one changed
//                                                    group, for a profiler
//   progpu_native_group_benchmark [frames] many [steady] [threads]
//                                                    frames where many groups change:
//                                                    10, 50 and 100 % of each tree's
//                                                    contents replaced, the submit
//                                                    alone timed; `threads` sets the
//                                                    engine's compile threads
//
// The CPU lowers its clock while it waits for the GPU between frames, and the
// shorter the group frames are, the lower it goes before the next frame: a change
// that makes some frames much cheaper makes the others look slower. `steady`
// holds the clock up, so builds compare by their own work.
//
// - whole, one changed: the host writes the whole scene with one group changed;
// - whole, rewritten unchanged: the host writes the whole scene again, unchanged;
// - groups, one changed: a delta that replaces one group's content;
// - groups, no delta: a delta with no records;
// - groups, one moved: a delta that changes one group's translation;
// - glyph groups, the same three frames for a second tree of 1,000 groups, each a
//   rectangle and a styled run of eight glyphs of four outlines;
// - path groups, the same three frames for a third tree of 1,000 groups, each a
//   rectangle and three path fills (two stars and a rounded shape of cubics).
//
// Each frame starts with an idle GPU, so its time is the CPU's: writing the
// stream and the one submit.
#include "progpu_native.h"
#include "progpu_native_scene_builder.hpp"
#include "progpu_native_group_tree.hpp"
#include <webgpu.h>
#include <wgpu.h>
#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

using progpu::native::semantic_scene_builder;
namespace groups = progpu::native::groups;

namespace {
struct device_request { WGPUDevice device = nullptr; };
void need(bool v, const char* w) { if (!v) { std::fprintf(stderr, "failed: %s\n", w); std::exit(1); } }
constexpr std::uint32_t group_count = 1000U;

void content(semantic_scene_builder& b, float tint, std::uint32_t state) {
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    need(b.add_solid_brush({tint, 0.4F, 0.7F, 1.0F}, 1.0F, brush), "brush");
    for (std::uint32_t i = 0U; i < 6U; ++i) {
        progpu_native_analytic_primitive p{};
        p.kind = (i % 2U) == 0U ? PROGPU_NATIVE_PRIMITIVE_RECTANGLE : PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE;
        p.x = static_cast<float>(i * 3U); p.y = 0.0F; p.width = p.height = 3.0F; p.corner_radius = 1.0F;
        p.color = {1.0F, 1.0F, 1.0F, 1.0F};
        p.transform = semantic_scene_builder::identity_transform();
        need(b.draw_analytic({&p, 1U}, {&brush, 1U}, {p.x, 0.0F, 3.0F, 3.0F}, state), "draw");
    }
}

// A run of eight glyphs over a rectangle: four notched outlines of nine units.
std::vector<std::byte> glyph_fragment(float tint) {
    semantic_scene_builder b(4901U, 1U);
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    need(b.add_solid_brush({0.2F, 0.2F, 0.25F, 1.0F}, 1.0F, brush), "glyph brush");
    progpu_native_analytic_primitive back{};
    back.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
    back.width = 18.0F;
    back.height = 10.0F;
    back.color = {1.0F, 1.0F, 1.0F, 1.0F};
    back.transform = semantic_scene_builder::identity_transform();
    need(b.draw_analytic({&back, 1U}, {&brush, 1U}, {0.0F, 0.0F, 18.0F, 10.0F}), "glyph back");
    std::vector<progpu_native_path_segment> segments;
    std::vector<progpu_native_scene_glyph_outline> outlines;
    for (std::uint32_t o = 0U; o < 4U; ++o) {
        const float notch = 2.0F + static_cast<float>(o);
        const std::array<progpu_native_point, 5U> points{{{0.0F, 0.0F}, {9.0F, 0.0F}, {9.0F, 9.0F}, {notch, 5.0F}, {0.0F, 9.0F}}};
        outlines.push_back({static_cast<std::uint32_t>(segments.size()), 5U, 0.0F, 0.0F, 9.0F, 9.0F, 0.25F, 0.0F});
        for (std::size_t i = 0U; i < points.size(); ++i) {
            segments.push_back({points[i], points[(i + 1U) % points.size()], {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
        }
    }
    std::uint32_t glyph_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
    need(b.add_glyph_outlines(outlines, segments, glyph_resource), "glyph outlines");
    progpu_native_scene_text_style style{};
    style.color = {tint, 0.9F, 0.9F, 1.0F};
    std::uint32_t style_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    need(b.add_text_style(style, style_index), "glyph style");
    std::vector<progpu_native_positioned_glyph> glyphs;
    for (std::uint32_t i = 0U; i < 8U; ++i) {
        glyphs.push_back({i % 4U, 0U, {1.0F + static_cast<float>(i) * 2.0F, 8.0F}, {1.0F, 0.0F}, {0.0F, 1.0F},
            {1.0F, 1.0F, 1.0F, 1.0F}, 1.0F, 0.0F, 0.0F, 0.0F});
    }
    need(b.draw_glyph_run(glyph_resource, glyphs, {1.0F, 6.0F, 16.0F, 3.0F}, PROGPU_NATIVE_SCENE_NO_INDEX, style_index),
        "glyph run");
    std::vector<std::byte> bytes;
    need(b.build(bytes), "glyph fragment");
    return bytes;
}

// Three path fills over a rectangle: two stars of lines and a shape of cubics.
std::vector<std::byte> path_fragment(float tint) {
    semantic_scene_builder b(5001U, 1U);
    std::uint32_t back_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    need(b.add_solid_brush({0.2F, 0.25F, 0.2F, 1.0F}, 1.0F, back_brush) &&
            b.add_solid_brush({tint, 0.8F, 0.4F, 1.0F}, 1.0F, brush),
        "path brushes");
    progpu_native_analytic_primitive back{};
    back.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
    back.width = 18.0F;
    back.height = 10.0F;
    back.color = {1.0F, 1.0F, 1.0F, 1.0F};
    back.transform = semantic_scene_builder::identity_transform();
    need(b.draw_analytic({&back, 1U}, {&back_brush, 1U}, {0.0F, 0.0F, 18.0F, 10.0F}), "path back");
    std::vector<progpu_native_path_segment> segments;
    std::vector<progpu_native_scene_path_fill> paths;
    const auto identity = semantic_scene_builder::identity_transform();
    for (std::uint32_t s = 0U; s < 2U; ++s) {
        const float cx = 3.5F + static_cast<float>(s) * 6.0F;
        const auto first = static_cast<std::uint64_t>(segments.size());
        std::array<progpu_native_point, 10U> corners{};
        for (std::uint32_t c = 0U; c < corners.size(); ++c) {
            const float angle = 3.14159265F * static_cast<float>(c) / 5.0F;
            const float r = (c % 2U) == 0U ? 3.0F : 1.3F;
            corners[c] = {cx + r * std::sin(angle), 5.0F - r * std::cos(angle)};
        }
        for (std::size_t c = 0U; c < corners.size(); ++c) {
            segments.push_back({corners[c], corners[(c + 1U) % corners.size()], {}, {},
                PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U});
        }
        paths.push_back({first, segments.size() - first, 0U, 0U, cx - 3.0F, 2.0F, cx + 3.0F, 8.0F,
            {1.0F, 1.0F, 1.0F, 1.0F}, identity, PROGPU_NATIVE_FILL_RULE_NON_ZERO, 4U});
    }
    {
        const auto first = static_cast<std::uint64_t>(segments.size());
        const std::array<progpu_native_point, 4U> p{{{13.0F, 2.5F}, {17.0F, 3.5F}, {16.0F, 7.5F}, {12.5F, 7.0F}}};
        for (std::size_t c = 0U; c < p.size(); ++c) {
            const auto a = p[c];
            const auto d = p[(c + 1U) % p.size()];
            segments.push_back({a, {a.x + (d.x - a.x) * 0.3F + 0.8F, a.y + (d.y - a.y) * 0.3F},
                {a.x + (d.x - a.x) * 0.7F + 0.8F, a.y + (d.y - a.y) * 0.7F}, d, PROGPU_NATIVE_PATH_SEGMENT_CUBIC, 0U, 0U,
                0U});
        }
        paths.push_back({first, segments.size() - first, 0U, 0U, 12.0F, 2.0F, 18.0F, 8.0F,
            {1.0F, 1.0F, 1.0F, 1.0F}, identity, PROGPU_NATIVE_FILL_RULE_NON_ZERO, 4U});
    }
    const std::array<std::uint32_t, 3U> brushes{brush, brush, brush};
    need(b.draw_paths(paths, segments, brushes, {0.0F, 0.0F, 18.0F, 10.0F}), "paths");
    std::vector<std::byte> bytes;
    need(b.build(bytes), "path fragment");
    return bytes;
}

progpu_native_affine_2d at(std::uint32_t g) {
    return {1.0F, 0.0F, 0.0F, 1.0F, static_cast<float>((g % 25U) * 20U), static_cast<float>((g / 25U) * 12U)};
}

std::vector<std::byte> whole(std::uint64_t generation, std::uint32_t changed, float tint) {
    semantic_scene_builder b(4700U, generation);
    for (std::uint32_t g = 0U; g < group_count; ++g) {
        auto state = semantic_scene_builder::identity_state();
        state.transform = at(g);
        std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
        need(b.add_state(state, index) && b.save(index), "save");
        content(b, g == changed ? tint : 0.2F, PROGPU_NATIVE_SCENE_NO_INDEX);
        need(b.restore(), "restore");
    }
    std::vector<std::byte> bytes;
    need(b.build(bytes), "build");
    return bytes;
}

std::vector<std::byte> fragment(float tint) {
    semantic_scene_builder b(4701U, 1U);
    content(b, tint, PROGPU_NATIVE_SCENE_NO_INDEX);
    std::vector<std::byte> bytes;
    need(b.build(bytes), "fragment");
    return bytes;
}
} // namespace

int main(int argc, char** argv) {
    const int frames = argc > 1 ? std::atoi(argv[1]) : 200;
    // `many ... threads`: the compile threads of the engine, read when it is made.
    if (argc > 2 && std::strcmp(argv[2], "many") == 0) {
        for (int arg = 3; arg < argc; ++arg) {
            if (std::atoi(argv[arg]) > 0) {
#if defined(_WIN32)
                _putenv_s("PROGPU_NATIVE_GROUP_COMPILE_THREADS", argv[arg]);
#else
                setenv("PROGPU_NATIVE_GROUP_COMPILE_THREADS", argv[arg], 1);
#endif
            }
        }
    }
    WGPUInstance instance = wgpuCreateInstance(nullptr);
    WGPURequestAdapterOptions adapter_options{};
    WGPUAdapter adapter = nullptr;
    wgpuInstanceRequestAdapter(instance, &adapter_options,
        [](WGPURequestAdapterStatus, WGPUAdapter value, const char*, void* user) { *static_cast<WGPUAdapter*>(user) = value; }, &adapter);
    device_request request{};
    wgpuAdapterRequestDevice(adapter, nullptr,
        [](WGPURequestDeviceStatus, WGPUDevice device, const char*, void* user) { static_cast<device_request*>(user)->device = device; }, &request);
    WGPUDevice device = request.device;
    WGPUQueue queue = wgpuDeviceGetQueue(device);
    progpu_native_engine_options options{};
    options.struct_size = sizeof(options);
    options.abi_version = PROGPU_NATIVE_ABI_VERSION;
    options.backend_abi = PROGPU_NATIVE_BACKEND_ABI_WGPU_NATIVE_2024_05;
    options.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM;
    options.device = reinterpret_cast<std::uintptr_t>(device);
    options.queue = reinterpret_cast<std::uintptr_t>(queue);
    progpu_native_engine* engine = nullptr;
    need(progpu_native_engine_create(&options, &engine) == PROGPU_NATIVE_STATUS_SUCCESS, "engine");
    WGPUTextureDescriptor td{};
    td.usage = WGPUTextureUsage_RenderAttachment;
    td.dimension = WGPUTextureDimension_2D;
    td.size = {512U, 512U, 1U};
    td.format = WGPUTextureFormat_RGBA8Unorm;
    td.mipLevelCount = 1U; td.sampleCount = 1U;
    WGPUTexture texture = wgpuDeviceCreateTexture(device, &td);
    WGPUTextureView view = wgpuTextureCreateView(texture, nullptr);
    progpu_native_scene_frame frame{};
    frame.struct_size = sizeof(frame);
    frame.width = frame.height = 512U;
    frame.dpi_scale = 1.0F;
    frame.target_view = reinterpret_cast<std::uintptr_t>(view);
    frame.clear_color = {0.0F, 0.0F, 0.0F, 1.0F};
    progpu_native_scene_frame_metrics metrics{};
    metrics.struct_size = sizeof(metrics);
    const auto submit = [&](const std::vector<std::byte>& bytes) {
        const auto status = progpu_native_engine_submit_scene_stream(engine, &frame, bytes.data(), bytes.size(), nullptr, &metrics);
        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
            char error[512]{};
            progpu_native_engine_get_last_error(engine, error, sizeof(error));
            std::fprintf(stderr, "submit %u: %s\n", static_cast<unsigned>(status), error);
            std::exit(1);
        }
    };
    const auto median = [](std::vector<double> v) { std::sort(v.begin(), v.end()); return v[v.size() / 2U]; };
    // Groups: build the tree once.
    {
        groups::delta_writer delta;
        auto properties = groups::default_properties();
        for (std::uint32_t g = 0U; g < group_count; ++g) {
            properties.transform = at(g);
            delta.add(g + 1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, properties);
            delta.content(g + 1U, fragment(0.2F));
        }
        // A different scene id from the whole scene's.
        submit(delta.build(4800U, 1U));
        groups::delta_writer glyph_delta;
        for (std::uint32_t g = 0U; g < group_count; ++g) {
            properties.transform = at(g);
            glyph_delta.add(g + 1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, properties);
            glyph_delta.content(g + 1U, glyph_fragment(0.2F));
        }
        submit(glyph_delta.build(4900U, 1U));
        groups::delta_writer path_delta;
        for (std::uint32_t g = 0U; g < group_count; ++g) {
            properties.transform = at(g);
            path_delta.add(g + 1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, properties);
            path_delta.content(g + 1U, path_fragment(0.2F));
        }
        submit(path_delta.build(5000U, 1U));
    }
    std::vector<double> whole_changed, groups_changed, groups_unchanged, whole_unchanged, groups_moved;
    std::vector<double> glyphs_changed, glyphs_unchanged, glyphs_moved;
    std::vector<double> paths_changed, paths_unchanged, paths_moved;
    const auto paths_light = path_fragment(0.9F);
    const auto paths_dark = path_fragment(0.5F);
    std::uint64_t path_generation = 1U;
    // The fragments the glyph frames replace a group's content with, written before.
    const auto glyphs_light = glyph_fragment(0.9F);
    const auto glyphs_dark = glyph_fragment(0.5F);
    // The tree of glyph groups takes the flattened path where its groups cannot be
    // compiled on their own, which needs a new generation for each changed tree.
    std::uint64_t glyph_generation = 1U;
    std::uint64_t generation = 1U;
    const auto unchanged_whole = whole(1U, 0U, 0.2F);
    const bool only_groups = argc > 2 && std::strcmp(argv[2], "groups") == 0;
    const bool many = argc > 2 && std::strcmp(argv[2], "many") == 0;
    const bool steady = argc > 2 && (std::strcmp(argv[2], "steady") == 0 ||
                                        (many && argc > 3 && std::strcmp(argv[3], "steady") == 0));
    if (many) {
        // Frames where many groups change: a tenth, half and every group of each
        // tree gets a new content, alternating between two fragments so that every
        // replaced content differs from the one it replaces. The groups replaced
        // are spread over the tree and move on each frame.
        const std::array<const char*, 3U> trees{"groups", "glyph groups", "path groups"};
        const std::array<std::uint64_t, 3U> scene_ids{4800U, 4900U, 5000U};
        const std::array<std::uint32_t, 3U> percents{10U, 50U, 100U};
        const std::array<std::array<std::vector<std::byte>, 2U>, 3U> contents{{
            {fragment(0.9F), fragment(0.5F)},
            {glyph_fragment(0.9F), glyph_fragment(0.5F)},
            {path_fragment(0.9F), path_fragment(0.5F)},
        }};
        std::array<std::uint64_t, 3U> generations{generation, glyph_generation, path_generation};
        std::array<std::array<std::vector<double>, 3U>, 3U> times{};
        for (int f = 0; f < frames; ++f) {
            for (std::size_t t = 0U; t < trees.size(); ++t) {
                for (std::size_t p = 0U; p < percents.size(); ++p) {
                    const std::uint32_t stride = 100U / percents[p];
                    groups::delta_writer delta;
                    for (std::uint32_t g = static_cast<std::uint32_t>(f) % stride; g < group_count; g += stride) {
                        delta.content(g + 1U, contents[t][static_cast<std::size_t>(f) % 2U]);
                    }
                    const auto bytes = delta.build(scene_ids[t], ++generations[t]);
                    const auto start = std::chrono::steady_clock::now();
                    submit(bytes);
                    times[t][p].push_back(
                        std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count());
                    (void)wgpuDevicePoll(device, true, nullptr);
                }
            }
            if (steady) {
                const auto until = std::chrono::steady_clock::now() + std::chrono::milliseconds(6);
                volatile std::uint64_t spins = 0U;
                while (std::chrono::steady_clock::now() < until) {
                    spins = spins + 1U;
                }
            }
        }
        std::printf("medians in ms:");
        for (std::size_t t = 0U; t < trees.size(); ++t) {
            for (std::size_t p = 0U; p < percents.size(); ++p) {
                std::printf("%s %s, %u %% changed %.3f", t + p == 0U ? "" : " |", trees[t], percents[p],
                    median(times[t][p]));
            }
        }
        std::printf("\n");
        progpu_native_engine_destroy(engine);
        return 0;
    }
    for (int f = 0; f < frames; ++f) {
        ++generation;
        if (only_groups) {
            const float tint = (f % 2) == 0 ? 0.9F : 0.5F;
            groups::delta_writer delta;
            delta.content(static_cast<std::uint32_t>(f) % group_count + 1U, fragment(tint));
            submit(delta.build(4800U, generation));
            (void)wgpuDevicePoll(device, true, nullptr);
            continue;
        }
        const float tint = (f % 2) == 0 ? 0.9F : 0.5F;
        const std::uint32_t changed = static_cast<std::uint32_t>(f) % group_count;
        auto t = std::chrono::steady_clock::now();
        submit(whole(generation * 2U, changed, tint));
        whole_changed.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        t = std::chrono::steady_clock::now();
        submit(whole(generation * 2U + 1U, group_count, 0.2F));
        whole_unchanged.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        t = std::chrono::steady_clock::now();
        {
            groups::delta_writer delta;
            delta.content(changed + 1U, fragment(tint));
            submit(delta.build(4800U, generation));
        }
        groups_changed.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        t = std::chrono::steady_clock::now();
        submit(groups::delta_writer{}.build(4800U, generation));
        groups_unchanged.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        t = std::chrono::steady_clock::now();
        {
            groups::delta_writer delta;
            auto moved = groups::default_properties();
            moved.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
            moved.transform = at(changed);
            moved.transform.m32 += (f % 2) == 0 ? 3.0F : 0.0F;
            delta.properties(changed + 1U, moved);
            submit(delta.build(4800U, ++generation));
        }
        groups_moved.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        t = std::chrono::steady_clock::now();
        {
            groups::delta_writer delta;
            delta.content(changed + 1U, (f % 2) == 0 ? glyphs_light : glyphs_dark);
            submit(delta.build(4900U, ++glyph_generation));
        }
        glyphs_changed.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        t = std::chrono::steady_clock::now();
        submit(groups::delta_writer{}.build(4900U, glyph_generation));
        glyphs_unchanged.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        t = std::chrono::steady_clock::now();
        {
            groups::delta_writer delta;
            auto moved = groups::default_properties();
            moved.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
            moved.transform = at(changed);
            moved.transform.m32 += (f % 2) == 0 ? 3.0F : 0.0F;
            delta.properties(changed + 1U, moved);
            submit(delta.build(4900U, ++glyph_generation));
        }
        glyphs_moved.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        t = std::chrono::steady_clock::now();
        {
            groups::delta_writer delta;
            delta.content(changed + 1U, (f % 2) == 0 ? paths_light : paths_dark);
            submit(delta.build(5000U, ++path_generation));
        }
        paths_changed.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        t = std::chrono::steady_clock::now();
        submit(groups::delta_writer{}.build(5000U, path_generation));
        paths_unchanged.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        t = std::chrono::steady_clock::now();
        {
            groups::delta_writer delta;
            auto moved = groups::default_properties();
            moved.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
            moved.transform = at(changed);
            moved.transform.m32 += (f % 2) == 0 ? 3.0F : 0.0F;
            delta.properties(changed + 1U, moved);
            submit(delta.build(5000U, ++path_generation));
        }
        paths_moved.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - t).count());
        (void)wgpuDevicePoll(device, true, nullptr);
        if (steady) {
            const auto until = std::chrono::steady_clock::now() + std::chrono::milliseconds(6);
            volatile std::uint64_t spins = 0U;
            while (std::chrono::steady_clock::now() < until) {
                spins = spins + 1U;
            }
        }
    }
    if (only_groups) return 0;
    std::printf("medians in ms: whole, one changed %.3f | whole, rewritten unchanged %.3f | "
        "groups, one changed %.3f | groups, no delta %.3f | groups, one moved %.3f | "
        "glyph groups, one changed %.3f | glyph groups, no delta %.3f | glyph groups, one moved %.3f | "
        "path groups, one changed %.3f | path groups, no delta %.3f | path groups, one moved %.3f\n",
        median(whole_changed), median(whole_unchanged), median(groups_changed), median(groups_unchanged),
        median(groups_moved), median(glyphs_changed), median(glyphs_unchanged), median(glyphs_moved),
        median(paths_changed), median(paths_unchanged), median(paths_moved));
    progpu_native_engine_destroy(engine);
    return 0;
}
