// The GPU cost of filled paths and strokes (docs/native/fast-paths.md): the
// sparklines of a dashboard card (a gradient area under a polyline and the
// polyline's stroke) and scenes of many polylines, every path changed on every
// frame, as a host that animates them sends them.
//
//   progpu_native_path_benchmark [frames] [steady] [static] [only NAME]
//       one row per scene, medians over the frames:
//       - Frame: the submit call and the wait for the GPU after it;
//       - Submit: the submit call alone (wall clock), with the instructions and
//         cycles of the thread where the platform counts them;
//       - GPU wait: from the end of the submit to the GPU's completion;
//       - Back to back: the same number of frames submitted without waiting,
//         then one wait, per frame: the time of whichever of the CPU and the GPU
//         is slower, so the GPU time of a scene whose GPU work is the longer;
//       - Coverage: the bytes of path coverage the frame rasterized;
//       - Engine memory: the engine's census (CPU and GPU) after the scene.
//   progpu_native_path_benchmark dump DIRECTORY
//       renders the quality set and the first frame of each scene, and writes
//       each image as DIRECTORY/NAME.rgba (two little-endian u32, width and
//       height, then the RGBA rows), to compare builds pixel by pixel
//
// - `steady` keeps the CPU busy for 6 ms after each frame, so the clock does not
//   drop while the CPU waits for the GPU;
// - `static` sends the same paths on every frame (the coverage is kept);
// - strokes are sent the way a host with its own stroker sends them (the outline
//   of the pen, filled as a path: `outline` scenes) and as the engine's stroke
//   command (`stroke` scenes).
//
// The wait polls the device without blocking: a blocking poll returns on a
// period of about 1.5 ms here, which hides the GPU time of short frames.
#include "progpu_native.h"
#include "progpu_native_scene_builder.hpp"
#include <webgpu.h>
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
#include <functional>
#include <string>
#include <vector>

#if defined(__APPLE__)
extern "C" int thread_selfcounts(int type, void* buffer, std::size_t size);
#endif

using progpu::native::semantic_scene_builder;

namespace {
void need(bool value, const char* what) {
    if (!value) {
        std::fprintf(stderr, "failed: %s\n", what);
        std::exit(1);
    }
}

struct counters {
    std::uint64_t first = 0U;
    std::uint64_t second = 0U;
};

// The instructions and cycles this thread retired, where the platform counts them.
counters thread_counters() {
    counters value{};
#if defined(__APPLE__)
    std::uint64_t buffer[2]{};
    if (thread_selfcounts(1, buffer, sizeof(buffer)) == 0) {
        value.first = buffer[0];
        value.second = buffer[1];
    }
#endif
    return value;
}

constexpr std::uint32_t target_width = 1600U;
constexpr std::uint32_t target_height = 1000U;
constexpr float pi = 3.14159265F;

progpu_native_image_rect bounds_of(std::span<const progpu_native_path_segment> segments) {
    float min_x = segments[0].p0.x, min_y = segments[0].p0.y, max_x = min_x, max_y = min_y;
    for (const auto& segment : segments) {
        const int points = segment.kind == PROGPU_NATIVE_PATH_SEGMENT_CUBIC ? 4
            : segment.kind == PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC ? 3 : 2;
        const progpu_native_point all[4]{segment.p0, segment.p1, segment.p2, segment.p3};
        for (int i = 0; i < points; ++i) {
            min_x = std::min(min_x, all[i].x);
            min_y = std::min(min_y, all[i].y);
            max_x = std::max(max_x, all[i].x);
            max_y = std::max(max_y, all[i].y);
        }
    }
    return {min_x, min_y, max_x - min_x, max_y - min_y};
}

progpu_native_path_segment line(progpu_native_point a, progpu_native_point b) {
    return {a, b, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
}

struct pen {
    float thickness = 1.0F;
    std::uint32_t join = PROGPU_NATIVE_STROKE_JOIN_MITER;
    std::uint32_t start_cap = PROGPU_NATIVE_STROKE_CAP_FLAT;
    std::uint32_t end_cap = PROGPU_NATIVE_STROKE_CAP_FLAT;
    std::vector<float> dashes{};
};

// The outline of a stroke with the engine's own widening: the filled contours
// of the area the pen covers. Empty when the widening does not take the spine.
std::vector<progpu_native_path_segment> widen(
    std::span<const progpu_native_path_segment> spine, bool closed, const pen& style, std::uint32_t& fill_rule) {
    const progpu_native_geometry_query_figure figure{
        spine[0].p0, 0U, static_cast<std::uint32_t>(spine.size()), closed ? 1U : 0U};
    const std::vector<std::uint8_t> flags(spine.size(), 1U);
    progpu_native_geometry_query_pen query{};
    query.thickness = style.thickness;
    query.miter_limit = 10.0F;
    query.start_cap = style.start_cap;
    query.end_cap = style.end_cap;
    query.dash_cap = style.start_cap;
    query.line_join = style.join;
    progpu_native_geometry_path* result = nullptr;
    const progpu_native_path_segment* outline = nullptr;
    std::uint32_t count = 0U;
    const auto status = progpu_native_geometry_widen(&figure, 1U, spine.data(), flags.data(),
        static_cast<std::uint32_t>(spine.size()), &query, style.dashes.data(),
        static_cast<std::uint32_t>(style.dashes.size()), nullptr, 0.25F, &result, &outline, &count, &fill_rule);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return {};
    }
    std::vector<progpu_native_path_segment> segments(outline, outline + count);
    progpu_native_geometry_path_destroy(result);
    return segments;
}

// The outline a host's own stroker makes of a polyline with miter joins (bevelled
// past a limit of 4) and flat caps: one closed contour, the left side forward and
// the right side back, filled nonzero. Its segments overlap where the line turns.
std::vector<progpu_native_path_segment> offset_outline(std::span<const progpu_native_point> points, float thickness) {
    const float half = thickness * 0.5F;
    std::vector<progpu_native_point> left, right;
    const auto normal = [&](std::size_t i) {
        const float dx = points[i + 1U].x - points[i].x, dy = points[i + 1U].y - points[i].y;
        const float length = std::sqrt(dx * dx + dy * dy);
        return progpu_native_point{-dy / length, dx / length};
    };
    const std::size_t n = points.size();
    for (std::size_t i = 0U; i < n; ++i) {
        const auto p = points[i];
        if (i == 0U || i + 1U == n) {
            const auto m = normal(i == 0U ? 0U : n - 2U);
            left.push_back({p.x + m.x * half, p.y + m.y * half});
            right.push_back({p.x - m.x * half, p.y - m.y * half});
            continue;
        }
        const auto a = normal(i - 1U), c = normal(i);
        float mx = a.x + c.x, my = a.y + c.y;
        const float ml = std::sqrt(mx * mx + my * my);
        const float cosine = ml * 0.5F;
        if (ml > 1.0e-4F && cosine > 0.25F) {
            mx /= ml; my /= ml;
            const float scale = half / cosine;
            left.push_back({p.x + mx * scale, p.y + my * scale});
            right.push_back({p.x - mx * scale, p.y - my * scale});
        } else {
            left.push_back({p.x + a.x * half, p.y + a.y * half});
            left.push_back({p.x + c.x * half, p.y + c.y * half});
            right.push_back({p.x - a.x * half, p.y - a.y * half});
            right.push_back({p.x - c.x * half, p.y - c.y * half});
        }
    }
    std::vector<progpu_native_point> contour(left);
    contour.insert(contour.end(), right.rbegin(), right.rend());
    std::vector<progpu_native_path_segment> segments;
    for (std::size_t i = 0U; i < contour.size(); ++i) {
        segments.push_back(line(contour[i], contour[(i + 1U) % contour.size()]));
    }
    return segments;
}

void fill_path(semantic_scene_builder& b, std::span<const progpu_native_path_segment> segments,
    std::uint32_t fill_rule, std::uint32_t brush, std::uint32_t sample_grid = 4U,
    progpu_native_affine_2d transform = semantic_scene_builder::identity_transform()) {
    if (segments.empty()) {
        return;
    }
    const auto box = bounds_of(segments);
    progpu_native_scene_path_fill path{0U, segments.size(), 0U, 0U, box.x, box.y,
        box.x + std::max(box.width, 0.001F), box.y + std::max(box.height, 0.001F), {1.0F, 1.0F, 1.0F, 1.0F},
        transform, fill_rule, sample_grid};
    const float corners[4][2]{{box.x, box.y}, {box.x + box.width, box.y}, {box.x, box.y + box.height},
        {box.x + box.width, box.y + box.height}};
    float min_x = 1e30F, min_y = 1e30F, max_x = -1e30F, max_y = -1e30F;
    for (const auto& c : corners) {
        const float x = transform.m11 * c[0] + transform.m21 * c[1] + transform.m31;
        const float y = transform.m12 * c[0] + transform.m22 * c[1] + transform.m32;
        min_x = std::min(min_x, x); min_y = std::min(min_y, y); max_x = std::max(max_x, x); max_y = std::max(max_y, y);
    }
    need(b.draw_paths({&path, 1U}, segments, {&brush, 1U},
             {min_x - 1.0F, min_y - 1.0F, max_x - min_x + 2.0F, max_y - min_y + 2.0F}),
        "draw paths");
}

void stroke_polyline(semantic_scene_builder& b, std::span<const progpu_native_point> points, float thickness,
    std::uint32_t brush) {
    progpu_native_scene_stroke stroke{};
    stroke.struct_size = sizeof(stroke);
    stroke.kind = PROGPU_NATIVE_SCENE_STROKE_POLYLINE;
    stroke.point_count = points.size();
    stroke.color = {1.0F, 1.0F, 1.0F, 1.0F};
    stroke.transform = semantic_scene_builder::identity_transform();
    stroke.stroke_thickness = thickness;
    stroke.miter_limit = 10.0F;
    stroke.line_join = PROGPU_NATIVE_STROKE_JOIN_MITER;
    float min_x = points[0].x, min_y = points[0].y, max_x = min_x, max_y = min_y;
    for (const auto& p : points) {
        min_x = std::min(min_x, p.x); min_y = std::min(min_y, p.y);
        max_x = std::max(max_x, p.x); max_y = std::max(max_y, p.y);
    }
    const float pad = thickness * 10.0F + 2.0F;
    need(b.draw_strokes({&stroke, 1U}, points, {}, {&brush, 1U},
             {min_x - pad, min_y - pad, max_x - min_x + 2.0F * pad, max_y - min_y + 2.0F * pad}),
        "draw strokes");
}

std::uint32_t solid(semantic_scene_builder& b, progpu_native_color color) {
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    need(b.add_solid_brush(color, 1.0F, brush), "solid brush");
    return brush;
}

// A vertical gradient from a quarter of the color at the top to none at the bottom.
std::uint32_t area_gradient(semantic_scene_builder& b, progpu_native_color color, float top, float bottom) {
    progpu_native_scene_brush linear{};
    linear.type = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT;
    linear.opacity = 1.0F;
    linear.start_point = {0.0F, top};
    linear.end_point = {0.0F, bottom};
    linear.stop_count = 2U;
    linear.coordinate_transform0[0] = 1.0F;
    linear.coordinate_transform1[1] = 1.0F;
    const std::array stops{
        progpu_native_scene_gradient_stop{{color.r, color.g, color.b, 0.25F}, 0.0F, 0U, 0U, 0U},
        progpu_native_scene_gradient_stop{{color.r, color.g, color.b, 0.0F}, 1.0F, 0U, 0U, 0U}};
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    need(b.add_brush(linear, stops, brush), "gradient brush");
    return brush;
}

constexpr std::array<progpu_native_color, 4U> palette{{
    {0.23F, 0.51F, 0.96F, 1.0F}, {0.13F, 0.77F, 0.37F, 1.0F}, {0.94F, 0.27F, 0.27F, 1.0F}, {0.55F, 0.36F, 0.96F, 1.0F}}};

// The value of a sparkline at a point, as the dashboard's cards animate it.
float spark_value(int card, int point, int frame) {
    const float phase = (static_cast<float>(frame) + static_cast<float>(card) * 7.0F) * 0.11F;
    return 0.5F + 0.38F * std::sin(static_cast<float>(point) * 0.32F + phase) +
        0.08F * std::sin(static_cast<float>(point) * 1.7F + static_cast<float>(card));
}

enum class stroke_mode { none, outline, stroke };

struct spark_layout {
    std::uint32_t columns;
    std::uint32_t rows;
    float width;
    float height;
    int points;
};

// Cards of sparklines: an area under each line (a gradient) and the line.
std::vector<std::byte> sparklines(std::uint64_t generation, int frame, const spark_layout& layout, bool area,
    stroke_mode mode, float thickness) {
    semantic_scene_builder b(7100U, generation);
    std::vector<progpu_native_point> points(static_cast<std::size_t>(layout.points));
    std::vector<progpu_native_path_segment> segments;
    for (std::uint32_t card = 0U; card < layout.columns * layout.rows; ++card) {
        const float x0 = 20.0F + static_cast<float>(card % layout.columns) * (layout.width + 24.0F);
        const float y0 = 20.0F + static_cast<float>(card / layout.columns) * (layout.height + 24.0F);
        const float step = layout.width / static_cast<float>(layout.points - 1);
        for (int i = 0; i < layout.points; ++i) {
            points[static_cast<std::size_t>(i)] = {x0 + static_cast<float>(i) * step,
                y0 + layout.height * (1.0F - spark_value(static_cast<int>(card), i, frame))};
        }
        const auto color = palette[card % palette.size()];
        if (area) {
            segments.clear();
            const progpu_native_point bottom_left{x0, y0 + layout.height};
            const progpu_native_point bottom_right{x0 + layout.width, y0 + layout.height};
            segments.push_back(line(bottom_left, points[0]));
            for (std::size_t i = 1U; i < points.size(); ++i) {
                segments.push_back(line(points[i - 1U], points[i]));
            }
            segments.push_back(line(points.back(), bottom_right));
            segments.push_back(line(bottom_right, bottom_left));
            fill_path(b, segments, PROGPU_NATIVE_FILL_RULE_NON_ZERO, area_gradient(b, color, y0, y0 + layout.height));
        }
        if (mode == stroke_mode::outline) {
            fill_path(b, offset_outline(points, thickness), PROGPU_NATIVE_FILL_RULE_NON_ZERO, solid(b, color));
        } else if (mode == stroke_mode::stroke) {
            stroke_polyline(b, points, thickness, solid(b, color));
        }
    }
    std::vector<std::byte> bytes;
    need(b.build(bytes), "build sparklines");
    return bytes;
}

// Polylines of `points` points: a random walk of `span` pixels across and up to
// `rise` pixels up or down, each placed at its own spot of the target.
std::vector<std::byte> polylines(std::uint64_t generation, int frame, std::uint32_t count, int point_count,
    float span, float rise, stroke_mode mode, float thickness) {
    semantic_scene_builder b(7200U, generation);
    std::vector<progpu_native_point> points(static_cast<std::size_t>(point_count));
    std::uint32_t seed = 12345U;
    const auto next = [&seed]() {
        seed = seed * 1664525U + 1013904223U;
        return static_cast<float>(seed >> 8U) / 16777216.0F;
    };
    for (std::uint32_t index = 0U; index < count; ++index) {
        const float x0 = 10.0F + next() * (static_cast<float>(target_width) - span - 20.0F);
        const float y0 = 10.0F + rise + next() * (static_cast<float>(target_height) - 2.0F * rise - 20.0F);
        const float phase = next() * 6.28F + static_cast<float>(frame) * 0.07F;
        for (int i = 0; i < point_count; ++i) {
            const float t = static_cast<float>(i) / static_cast<float>(point_count - 1);
            points[static_cast<std::size_t>(i)] = {x0 + t * span,
                y0 + rise * (0.6F * std::sin(phase + t * 9.0F) + 0.4F * (next() * 2.0F - 1.0F))};
        }
        const auto color = palette[index % palette.size()];
        if (mode == stroke_mode::outline) {
            fill_path(b, offset_outline(points, thickness), PROGPU_NATIVE_FILL_RULE_NON_ZERO, solid(b, color));
        } else {
            stroke_polyline(b, points, thickness, solid(b, color));
        }
    }
    std::vector<std::byte> bytes;
    need(b.build(bytes), "build polylines");
    return bytes;
}

// Many small fills, as icons and glyph-sized shapes are: stars of ten lines and
// rounded shapes of four cubics, 12 to 30 px, turning a little on every frame.
std::vector<std::byte> small_shapes(std::uint64_t generation, int frame, std::uint32_t count) {
    semantic_scene_builder b(7400U, generation);
    std::vector<progpu_native_path_segment> segments;
    std::array<std::uint32_t, 4U> brushes{};
    for (std::size_t i = 0U; i < brushes.size(); ++i) brushes[i] = solid(b, palette[i]);
    for (std::uint32_t index = 0U; index < count; ++index) {
        const float size = 6.0F + static_cast<float>(index % 7U) * 1.5F;
        const float cx = 20.0F + static_cast<float>(index % 50U) * 31.0F + 0.3F * static_cast<float>(index % 3U);
        const float cy = 20.0F + static_cast<float>((index / 50U) % 31U) * 31.0F + 0.2F * static_cast<float>(index % 5U);
        const float turn = static_cast<float>(frame) * 0.05F + static_cast<float>(index) * 0.1F;
        segments.clear();
        if ((index % 2U) == 0U) {
            std::array<progpu_native_point, 10U> corners{};
            for (std::uint32_t c = 0U; c < corners.size(); ++c) {
                const float angle = turn + pi * static_cast<float>(c) / 5.0F;
                const float r = (c % 2U) == 0U ? size : size * 0.45F;
                corners[c] = {cx + r * std::sin(angle), cy - r * std::cos(angle)};
            }
            for (std::size_t c = 0U; c < corners.size(); ++c) segments.push_back(line(corners[c], corners[(c + 1U) % corners.size()]));
        } else {
            std::array<progpu_native_point, 4U> p{};
            for (std::uint32_t c = 0U; c < 4U; ++c) {
                const float angle = turn + pi * 0.5F * static_cast<float>(c);
                p[c] = {cx + size * std::cos(angle), cy + size * 0.8F * std::sin(angle)};
            }
            for (std::uint32_t c = 0U; c < 4U; ++c) {
                const auto a = p[c];
                const auto d = p[(c + 1U) % 4U];
                segments.push_back({a, {a.x + (d.x - a.x) * 0.2F + (d.y - a.y) * 0.4F, a.y + (d.y - a.y) * 0.2F - (d.x - a.x) * 0.4F},
                    {a.x + (d.x - a.x) * 0.8F + (d.y - a.y) * 0.4F, a.y + (d.y - a.y) * 0.8F - (d.x - a.x) * 0.4F}, d,
                    PROGPU_NATIVE_PATH_SEGMENT_CUBIC, 0U, 0U, 0U});
            }
        }
        fill_path(b, segments, PROGPU_NATIVE_FILL_RULE_NON_ZERO, brushes[index % brushes.size()]);
    }
    std::vector<std::byte> bytes;
    need(b.build(bytes), "build small shapes");
    return bytes;
}

// Paths and strokes for the pixel comparison: thin and thick strokes with every
// join and cap, dashes, curved spines, self-intersecting fills under both fill
// rules, curves of every polynomial kind, sample grids 1, 4 and 8, scaled and
// rotated transforms, places on and off the 1/16 grid, rows that cross more
// segments than a tile row lists, and fractional placements. Five sheets.
std::vector<std::byte> quality(int sheet) {
    semantic_scene_builder b(7300U + static_cast<std::uint64_t>(sheet), 1U);
    const std::uint32_t white = solid(b, {0.95F, 0.95F, 0.95F, 1.0F});
    const std::uint32_t blue = solid(b, {0.2F, 0.45F, 0.95F, 0.85F});
    std::vector<progpu_native_path_segment> segments;
    if (sheet == 0) {
        // Polyline strokes: rows of thickness, columns of join and caps.
        const std::array<float, 6U> thicknesses{0.5F, 1.0F, 1.5F, 2.0F, 5.0F, 14.0F};
        const std::array<std::uint32_t, 3U> joins{
            PROGPU_NATIVE_STROKE_JOIN_MITER, PROGPU_NATIVE_STROKE_JOIN_BEVEL, PROGPU_NATIVE_STROKE_JOIN_ROUND};
        const std::array<std::uint32_t, 4U> caps{PROGPU_NATIVE_STROKE_CAP_FLAT, PROGPU_NATIVE_STROKE_CAP_SQUARE,
            PROGPU_NATIVE_STROKE_CAP_ROUND, PROGPU_NATIVE_STROKE_CAP_TRIANGLE};
        for (std::size_t r = 0U; r < thicknesses.size(); ++r) {
            for (std::size_t c = 0U; c < joins.size() * 2U; ++c) {
                const float x0 = 30.3F + static_cast<float>(c) * 255.0F;
                const float y0 = 40.6F + static_cast<float>(r) * 160.0F;
                std::vector<progpu_native_point> p{{x0, y0 + 60.0F}, {x0 + 50.0F, y0}, {x0 + 90.0F, y0 + 100.0F},
                    {x0 + 140.0F, y0 + 20.0F}, {x0 + 150.0F, y0 + 110.0F}, {x0 + 210.0F, y0 + 70.0F}};
                segments.clear();
                for (std::size_t i = 1U; i < p.size(); ++i) segments.push_back(line(p[i - 1U], p[i]));
                pen style{thicknesses[r], joins[c % joins.size()], caps[(r + c) % caps.size()],
                    caps[(r + c + 1U) % caps.size()]};
                if (c >= joins.size()) style.dashes = {4.0F, 2.0F, 0.5F, 2.0F};
                std::uint32_t rule = 0U;
                const auto outline = widen(segments, false, style, rule);
                fill_path(b, outline, rule, (c % 2U) == 0U ? white : blue);
            }
        }
    } else if (sheet == 1) {
        // Fills: stars under both rules, curves, tiny and huge, sample grids.
        for (std::uint32_t i = 0U; i < 12U; ++i) {
            const float cx = 90.0F + static_cast<float>(i % 6U) * 180.0F + 0.37F * static_cast<float>(i);
            const float cy = 90.0F + static_cast<float>(i / 6U) * 190.0F;
            segments.clear();
            const std::uint32_t corners = 5U + i % 4U;
            // Six corners in steps of two go round a triangle twice: winding 2.
            const std::uint32_t skip = (corners % 2U) == 0U ? corners / 2U - 1U : corners / 2U;
            for (std::uint32_t c = 0U; c < corners; ++c) {
                const auto at = [&](std::uint32_t k) {
                    const float angle = 2.0F * pi * static_cast<float>((k * skip) % corners) / static_cast<float>(corners);
                    return progpu_native_point{cx + 80.0F * std::sin(angle), cy - 80.0F * std::cos(angle)};
                };
                segments.push_back(line(at(c), at(c + 1U)));
            }
            const std::array<std::uint32_t, 3U> grids{1U, 4U, 8U};
            fill_path(b, segments, (i % 2U) == 0U ? PROGPU_NATIVE_FILL_RULE_NON_ZERO : PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
                (i % 3U) == 0U ? blue : white, grids[(i / 2U) % 3U]);
        }
        // A shape of cubics and quadratics, nonzero and even-odd, self-overlapping.
        for (std::uint32_t i = 0U; i < 4U; ++i) {
            const float x0 = 60.0F + static_cast<float>(i) * 260.0F + 0.25F * static_cast<float>(i);
            const float y0 = 430.0F;
            segments.clear();
            const progpu_native_point a{x0, y0 + 100.0F}, b0{x0 + 200.0F, y0 + 100.0F}, c0{x0 + 100.0F, y0};
            segments.push_back({a, {x0 + 60.0F, y0 - 80.0F}, {x0 + 260.0F, y0 + 260.0F}, b0,
                PROGPU_NATIVE_PATH_SEGMENT_CUBIC, 0U, 0U, 0U});
            segments.push_back({b0, {x0 + 230.0F, y0 + 10.0F}, c0, {}, PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC, 0U, 0U, 0U});
            segments.push_back({c0, {x0 - 50.0F, y0 + 220.0F}, {x0 + 150.0F, y0 + 230.0F}, {x0 + 20.0F, y0 + 40.0F},
                PROGPU_NATIVE_PATH_SEGMENT_CUBIC, 0U, 0U, 0U});
            segments.push_back(line({x0 + 20.0F, y0 + 40.0F}, a));
            fill_path(b, segments, (i % 2U) == 0U ? PROGPU_NATIVE_FILL_RULE_NON_ZERO : PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
                (i % 2U) == 0U ? white : blue, i < 2U ? 4U : 8U);
        }
        // Tiny paths at fractional places, and one path larger than a tile row.
        for (std::uint32_t i = 0U; i < 40U; ++i) {
            const float x0 = 20.0F + static_cast<float>(i) * 26.13F;
            const float y0 = 720.0F + 0.17F * static_cast<float>(i);
            const float s = 1.0F + 0.35F * static_cast<float>(i % 7U);
            segments.clear();
            segments.push_back(line({x0, y0}, {x0 + s * 3.0F, y0 + s * 0.5F}));
            segments.push_back(line({x0 + s * 3.0F, y0 + s * 0.5F}, {x0 + s, y0 + s * 2.5F}));
            segments.push_back(line({x0 + s, y0 + s * 2.5F}, {x0, y0}));
            fill_path(b, segments, PROGPU_NATIVE_FILL_RULE_NON_ZERO, white);
        }
        segments.clear();
        std::vector<progpu_native_point> ring;
        for (int i = 0; i < 180; ++i) {
            const float angle = 2.0F * pi * static_cast<float>(i) / 180.0F;
            const float r = (i % 2) == 0 ? 700.0F : 640.0F;
            ring.push_back({800.0F + r * std::cos(angle), 900.0F + 0.3F * r * std::sin(angle)});
        }
        for (std::size_t i = 0U; i < ring.size(); ++i) segments.push_back(line(ring[i], ring[(i + 1U) % ring.size()]));
        fill_path(b, segments, PROGPU_NATIVE_FILL_RULE_EVEN_ODD, blue);
    } else if (sheet == 2) {
        // Curved spines widened, and transformed fills (raster scale and rotation).
        for (std::uint32_t i = 0U; i < 8U; ++i) {
            const float x0 = 40.0F + static_cast<float>(i % 4U) * 380.0F;
            const float y0 = 40.0F + static_cast<float>(i / 4U) * 240.0F;
            segments.clear();
            segments.push_back({{x0, y0 + 150.0F}, {x0 + 80.0F, y0 - 60.0F}, {x0 + 200.0F, y0 + 260.0F},
                {x0 + 300.0F, y0 + 40.0F}, PROGPU_NATIVE_PATH_SEGMENT_CUBIC, 0U, 0U, 0U});
            segments.push_back({{x0 + 300.0F, y0 + 40.0F}, {x0 + 340.0F, y0 + 200.0F}, {x0 + 250.0F, y0 + 190.0F}, {},
                PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC, 0U, 0U, 0U});
            pen style{0.75F + static_cast<float>(i) * 2.5F, (i % 3U), i % 4U, (i + 2U) % 4U};
            if (i % 2U == 1U) style.dashes = {3.0F, 1.5F};
            std::uint32_t rule = 0U;
            const auto outline = widen(segments, false, style, rule);
            fill_path(b, outline, rule, (i % 2U) == 0U ? white : blue);
        }
        for (std::uint32_t i = 0U; i < 6U; ++i) {
            segments.clear();
            for (std::uint32_t c = 0U; c < 7U; ++c) {
                const auto at = [&](std::uint32_t k) {
                    const float angle = 2.0F * pi * static_cast<float>((k * 3U) % 7U) / 7.0F;
                    return progpu_native_point{40.0F * std::sin(angle), -40.0F * std::cos(angle)};
                };
                segments.push_back(line(at(c), at(c + 1U)));
            }
            const float angle = 0.3F * static_cast<float>(i);
            const float scale = 0.6F + 0.45F * static_cast<float>(i);
            const progpu_native_affine_2d transform{scale * std::cos(angle), scale * std::sin(angle),
                -scale * std::sin(angle), scale * std::cos(angle), 140.0F + static_cast<float>(i) * 250.0F + 0.4F,
                700.0F + 0.3F * static_cast<float>(i)};
            fill_path(b, segments, (i % 2U) == 0U ? PROGPU_NATIVE_FILL_RULE_NON_ZERO : PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
                (i % 2U) == 0U ? white : blue, 4U, transform);
        }
    } else if (sheet == 4) {
        // Polygons on the 1/16 grid (the exact half-plane test of the coverage)
        // and off it, left and right of x = 1024, at raster scales 1, 2 and 0.5,
        // and a comb whose rows cross more segments than a tile row lists.
        const std::array<float, 3U> offsets{0.0F, 0.0625F, 0.3F};
        for (std::uint32_t i = 0U; i < 18U; ++i) {
            const float x0 = 30.0F + static_cast<float>(i % 9U) * 170.0F + offsets[i % 3U];
            const float y0 = 30.0F + static_cast<float>(i / 9U) * 170.0F + offsets[(i / 3U) % 3U];
            segments.clear();
            const std::array<progpu_native_point, 7U> p{{{x0, y0}, {x0 + 120.0F, y0 + 16.0F}, {x0 + 40.0F, y0 + 140.0F},
                {x0 + 60.0F, y0 + 8.0F}, {x0 + 130.0F, y0 + 120.0F}, {x0 + 2.0F, y0 + 90.0F}, {x0 + 1.0F, y0 + 30.0F}}};
            for (std::size_t c = 0U; c < p.size(); ++c) segments.push_back(line(p[c], p[(c + 1U) % p.size()]));
            const std::array<std::uint32_t, 3U> grids{4U, 1U, 8U};
            fill_path(b, segments, (i % 2U) == 0U ? PROGPU_NATIVE_FILL_RULE_NON_ZERO : PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
                (i % 2U) == 0U ? white : blue, grids[(i / 2U) % 3U]);
        }
        for (std::uint32_t i = 0U; i < 4U; ++i) {
            segments.clear();
            const std::array<progpu_native_point, 5U> p{{{0.0F, 0.0F}, {80.0F, 10.0F}, {30.0F, 70.0F}, {45.0F, 5.0F},
                {75.0F, 60.0F}}};
            for (std::size_t c = 0U; c < p.size(); ++c) segments.push_back(line(p[c], p[(c + 1U) % p.size()]));
            const float scale = i == 0U ? 2.0F : i == 1U ? 0.5F : i == 2U ? 1.5F : 3.0F;
            const progpu_native_affine_2d transform{scale, 0.0F, 0.0F, scale, 40.0F + static_cast<float>(i) * 330.0F,
                420.0F};
            fill_path(b, segments, (i % 2U) == 0U ? PROGPU_NATIVE_FILL_RULE_EVEN_ODD : PROGPU_NATIVE_FILL_RULE_NON_ZERO,
                white, 4U, transform);
        }
        segments.clear();
        std::vector<progpu_native_point> comb;
        for (int k = 0; k <= 300; ++k) {
            comb.push_back({40.0F + static_cast<float>(k) * 0.3F, (k % 2) == 0 ? 700.0F : 980.0F});
        }
        comb.push_back({20.0F, 990.0F});
        comb.push_back({20.0F, 690.0F});
        for (std::size_t c = 0U; c < comb.size(); ++c) segments.push_back(line(comb[c], comb[(c + 1U) % comb.size()]));
        fill_path(b, segments, PROGPU_NATIVE_FILL_RULE_EVEN_ODD, blue);
        for (std::size_t c = 0U; c < segments.size(); ++c) {
            segments[c].p0.x += 400.0F;
            segments[c].p1.x += 400.0F;
        }
        fill_path(b, segments, PROGPU_NATIVE_FILL_RULE_NON_ZERO, white);
    } else {
        // Self-intersecting widened strokes (a loop) and closed strokes, very thin
        // to thick, and long polylines that cross many tiles.
        for (std::uint32_t i = 0U; i < 6U; ++i) {
            const float cx = 140.0F + static_cast<float>(i) * 260.0F;
            const float cy = 160.0F;
            segments.clear();
            std::vector<progpu_native_point> p;
            for (int k = 0; k <= 40; ++k) {
                const float t = 2.0F * pi * static_cast<float>(k) / 40.0F;
                p.push_back({cx + 100.0F * std::sin(2.0F * t), cy + 110.0F * std::sin(t)});
            }
            for (std::size_t k = 1U; k < p.size(); ++k) segments.push_back(line(p[k - 1U], p[k]));
            pen style{0.4F + static_cast<float>(i * i) * 0.9F, i % 3U};
            std::uint32_t rule = 0U;
            auto outline = widen(segments, true, style, rule);
            if (outline.empty()) {
                // The figure eight crosses itself: the outline of the host's own
                // stroker overlaps itself there, filled nonzero.
                outline = offset_outline(p, style.thickness);
                rule = PROGPU_NATIVE_FILL_RULE_NON_ZERO;
            }
            fill_path(b, outline, rule, (i % 2U) == 0U ? white : blue);
        }
        for (std::uint32_t i = 0U; i < 12U; ++i) {
            segments.clear();
            std::vector<progpu_native_point> p;
            for (int k = 0; k < 64; ++k) {
                const float t = static_cast<float>(k) / 63.0F;
                p.push_back({20.0F + 1540.0F * t, 340.0F + static_cast<float>(i) * 52.0F +
                    40.0F * std::sin(t * 23.0F + static_cast<float>(i)) * std::cos(t * 5.0F)});
            }
            for (std::size_t k = 1U; k < p.size(); ++k) segments.push_back(line(p[k - 1U], p[k]));
            std::uint32_t rule = 0U;
            const auto outline = widen(segments, false, pen{0.5F + 0.25F * static_cast<float>(i)}, rule);
            fill_path(b, outline, rule, (i % 2U) == 0U ? white : blue);
        }
    }
    std::vector<std::byte> bytes;
    need(b.build(bytes), "build quality");
    return bytes;
}

struct scene {
    std::string name;
    std::function<std::vector<std::byte>(std::uint64_t, int)> make;
};

std::vector<std::byte> clipped_repeated_large_path(
    std::uint64_t generation, int frame, bool shared_resource, bool analytic_rrect4) {
    semantic_scene_builder b(1U, generation);
    const auto bg = solid(b, {0.95F, 0.96F, 0.97F, 1.0F});
    const float shift = static_cast<float>(frame % 16) * 1.0F;
    const float w = 1520.0F - shift;
    const float h = 940.0F;
    const progpu_native_image_rect bounds{20.0F, 20.0F, w, h};
    const std::array<progpu_native_path_segment, 4U> segs{{
        line({20.0F, 20.0F}, {20.0F + w, 20.0F}),
        line({20.0F + w, 20.0F}, {20.0F + w, 20.0F + h}),
        line({20.0F + w, 20.0F + h}, {20.0F, 20.0F + h}),
        line({20.0F, 20.0F + h}, {20.0F, 20.0F}),
    }};
    const progpu_native_scene_path_fill path{
        0U, segs.size(), 0U, 0U, 20.0F, 20.0F, 20.0F + w, 20.0F + h,
        {1.0F, 1.0F, 1.0F, 1.0F}, semantic_scene_builder::identity_transform(),
        PROGPU_NATIVE_FILL_RULE_NON_ZERO, 4U};
    std::uint32_t shared_path_res = PROGPU_NATIVE_SCENE_NO_INDEX;
    constexpr std::uint32_t slices = 88U;
    for (std::uint32_t s = 0U; s < slices; ++s) {
        progpu_native_scene_state state{};
        state.struct_size = sizeof(state);
        state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
        state.opacity = 1.0F;
        state.clip_rect = {20.0F, 20.0F + static_cast<float>(s) * 10.5F, w, 9.0F};
        state.transform = semantic_scene_builder::identity_transform();
        state.mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        state.guideline_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        need(b.add_state(state, state_index), "slice state");
        if (analytic_rrect4) {
            progpu_native_geometry_primitive prim{};
            prim.kind = PROGPU_NATIVE_GEOMETRY_ROUNDED_RECTANGLE;
            prim.p0 = {20.0F, 20.0F};
            prim.p1 = {w, h};
            prim.p2 = {8.0F, 0.0F};
            prim.p3 = {0.0F, 0.0F};
            prim.color = {1.0F, 1.0F, 1.0F, 1.0F};
            prim.transform = semantic_scene_builder::identity_transform();
            need(b.draw_geometry({&prim, 1U}, {&bg, 1U}, bounds, state_index), "rrect4 slice");
        } else if (shared_resource) {
            if (shared_path_res == PROGPU_NATIVE_SCENE_NO_INDEX) {
                need(b.draw_paths({&path, 1U}, segs, {&bg, 1U}, bounds, state_index), "path slice first");
                need(b.last_path_resource(shared_path_res), "last path resource");
            } else {
                need(b.draw_path_resource(shared_path_res, {&bg, 1U}, bounds, state_index), "path slice shared");
            }
        } else {
            need(b.draw_paths({&path, 1U}, segs, {&bg, 1U}, bounds, state_index), "path slice distinct");
        }
    }
    std::vector<std::byte> bytes;
    need(b.build(bytes), "build clipped repeated large path");
    return bytes;
}

std::vector<scene> scenes() {
    const spark_layout large{2U, 2U, 760.0F, 200.0F, 48};
    const spark_layout small{8U, 12U, 170.0F, 52.0F, 48};
    std::vector<scene> list;
    const auto spark = [&](const char* name, const spark_layout& layout, bool area, stroke_mode mode, float thickness) {
        list.push_back({name, [layout, area, mode, thickness](std::uint64_t g, int f) {
            return sparklines(g, f, layout, area, mode, thickness);
        }});
    };
    spark("spark large, area", large, true, stroke_mode::none, 1.0F);
    spark("spark large, outline 1", large, false, stroke_mode::outline, 1.0F);
    spark("spark large, outline 2", large, false, stroke_mode::outline, 2.0F);
    spark("spark large, area + outline 1", large, true, stroke_mode::outline, 1.0F);
    spark("spark large, stroke 1", large, false, stroke_mode::stroke, 1.0F);
    spark("spark large, area + stroke 1", large, true, stroke_mode::stroke, 1.0F);
    spark("spark small, area + outline 1", small, true, stroke_mode::outline, 1.0F);
    spark("spark small, area + outline 2", small, true, stroke_mode::outline, 2.0F);
    spark("spark small, area + stroke 1", small, true, stroke_mode::stroke, 1.0F);
    list.push_back({"lines 600 x 32, outline 1.5", [](std::uint64_t g, int f) {
        return polylines(g, f, 600U, 32, 220.0F, 18.0F, stroke_mode::outline, 1.5F);
    }});
    list.push_back({"lines 600 x 32, stroke 1.5", [](std::uint64_t g, int f) {
        return polylines(g, f, 600U, 32, 220.0F, 18.0F, stroke_mode::stroke, 1.5F);
    }});
    list.push_back({"long lines 60 x 128, outline 1", [](std::uint64_t g, int f) {
        return polylines(g, f, 60U, 128, 1500.0F, 120.0F, stroke_mode::outline, 1.0F);
    }});
    list.push_back({"long lines 60 x 128, stroke 1", [](std::uint64_t g, int f) {
        return polylines(g, f, 60U, 128, 1500.0F, 120.0F, stroke_mode::stroke, 1.0F);
    }});
    list.push_back({"small shapes 1500", [](std::uint64_t g, int f) { return small_shapes(g, f, 1500U); }});
    list.push_back({"clipped large path 88x (distinct res)", [](std::uint64_t g, int f) {
        return clipped_repeated_large_path(g, f, false, false);
    }});
    list.push_back({"clipped large path 88x (shared res)", [](std::uint64_t g, int f) {
        return clipped_repeated_large_path(g, f, true, false);
    }});
    list.push_back({"clipped large rrect4 88x (analytic)", [](std::uint64_t g, int f) {
        return clipped_repeated_large_path(g, f, false, true);
    }});
    return list;
}

struct gpu {
    WGPUInstance instance = nullptr;
    WGPUDevice device = nullptr;
    WGPUQueue queue = nullptr;
    WGPUTexture texture = nullptr;
    WGPUTextureView view = nullptr;
    progpu_native_engine* engine = nullptr;
};

gpu open_gpu() {
    gpu g{};
    g.instance = wgpuCreateInstance(nullptr);
    WGPURequestAdapterOptions adapter_options{};
    WGPUAdapter adapter = nullptr;
    wgpuInstanceRequestAdapter(g.instance, &adapter_options,
        [](WGPURequestAdapterStatus, WGPUAdapter value, const char*, void* user) {
            *static_cast<WGPUAdapter*>(user) = value;
        },
        &adapter);
    need(adapter != nullptr, "adapter");
    wgpuAdapterRequestDevice(adapter, nullptr,
        [](WGPURequestDeviceStatus, WGPUDevice device, const char*, void* user) {
            *static_cast<WGPUDevice*>(user) = device;
        },
        &g.device);
    need(g.device != nullptr, "device");
    g.queue = wgpuDeviceGetQueue(g.device);
    progpu_native_engine_options options{};
    options.struct_size = sizeof(options);
    options.abi_version = PROGPU_NATIVE_ABI_VERSION;
    options.backend_abi = PROGPU_NATIVE_BACKEND_ABI_WGPU_NATIVE_2024_05;
    options.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM;
    options.device = reinterpret_cast<std::uintptr_t>(g.device);
    options.queue = reinterpret_cast<std::uintptr_t>(g.queue);
    need(progpu_native_engine_create(&options, &g.engine) == PROGPU_NATIVE_STATUS_SUCCESS, "engine");
    WGPUTextureDescriptor td{};
    td.usage = WGPUTextureUsage_RenderAttachment | WGPUTextureUsage_CopySrc;
    td.dimension = WGPUTextureDimension_2D;
    td.size = {target_width, target_height, 1U};
    td.format = WGPUTextureFormat_RGBA8Unorm;
    td.mipLevelCount = 1U;
    td.sampleCount = 1U;
    g.texture = wgpuDeviceCreateTexture(g.device, &td);
    g.view = wgpuTextureCreateView(g.texture, nullptr);
    return g;
}

progpu_native_scene_frame frame_for(const gpu& g) {
    progpu_native_scene_frame frame{};
    frame.struct_size = sizeof(frame);
    frame.width = target_width;
    frame.height = target_height;
    frame.dpi_scale = 1.0F;
    frame.target_view = reinterpret_cast<std::uintptr_t>(g.view);
    frame.clear_color = {0.06F, 0.07F, 0.09F, 1.0F};
    return frame;
}

void submit(const gpu& g, progpu_native_scene_frame& frame, const std::vector<std::byte>& bytes,
    progpu_native_scene_frame_metrics& metrics) {
    metrics = {};
    metrics.struct_size = sizeof(metrics);
    const auto status =
        progpu_native_engine_submit_scene_stream(g.engine, &frame, bytes.data(), bytes.size(), nullptr, &metrics);
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        char error[512]{};
        progpu_native_engine_get_last_error(g.engine, error, sizeof(error));
        std::fprintf(stderr, "submit %u: %s\n", static_cast<unsigned>(status), error);
        std::exit(1);
    }
}

bool dump(const gpu& g, const std::string& path) {
    const std::uint32_t row_bytes = (target_width * 4U + 255U) & ~255U;
    WGPUBufferDescriptor descriptor{};
    descriptor.usage = WGPUBufferUsage_CopyDst | WGPUBufferUsage_MapRead;
    descriptor.size = static_cast<std::uint64_t>(row_bytes) * target_height;
    WGPUBuffer buffer = wgpuDeviceCreateBuffer(g.device, &descriptor);
    WGPUCommandEncoder encoder = wgpuDeviceCreateCommandEncoder(g.device, nullptr);
    WGPUImageCopyTexture source{};
    source.texture = g.texture;
    source.aspect = WGPUTextureAspect_All;
    WGPUImageCopyBuffer destination{};
    destination.buffer = buffer;
    destination.layout.bytesPerRow = row_bytes;
    destination.layout.rowsPerImage = target_height;
    const WGPUExtent3D extent{target_width, target_height, 1U};
    wgpuCommandEncoderCopyTextureToBuffer(encoder, &source, &destination, &extent);
    WGPUCommandBuffer commands = wgpuCommandEncoderFinish(encoder, nullptr);
    wgpuQueueSubmit(g.queue, 1U, &commands);
    wgpuCommandBufferRelease(commands);
    wgpuCommandEncoderRelease(encoder);
    std::atomic_bool done{false};
    wgpuBufferMapAsync(buffer, WGPUMapMode_Read, 0U, descriptor.size,
        [](WGPUBufferMapAsyncStatus, void* user) { static_cast<std::atomic_bool*>(user)->store(true); }, &done);
    while (!done.load()) {
        (void)wgpuDevicePoll(g.device, true, nullptr);
    }
    const auto* pixels = static_cast<const std::uint8_t*>(wgpuBufferGetConstMappedRange(buffer, 0U, descriptor.size));
    std::FILE* file = nullptr;
#if defined(_WIN32)
    (void)fopen_s(&file, path.c_str(), "wb");
#else
    file = std::fopen(path.c_str(), "wb");
#endif
    if (file == nullptr || pixels == nullptr) return false;
    const std::uint32_t header[2]{target_width, target_height};
    std::fwrite(header, sizeof(header), 1U, file);
    for (std::uint32_t y = 0U; y < target_height; ++y) {
        std::fwrite(pixels + static_cast<std::size_t>(y) * row_bytes, 4U, target_width, file);
    }
    std::fclose(file);
    wgpuBufferUnmap(buffer);
    wgpuBufferRelease(buffer);
    return true;
}

// Waits for the queue's work with a fine clock: the work-done callback, polled
// without blocking (a blocking poll returns on a coarse period here).
void wait_idle(const gpu& g) {
    std::atomic_bool done{false};
    wgpuQueueOnSubmittedWorkDone(g.queue,
        [](WGPUQueueWorkDoneStatus, void* user) { static_cast<std::atomic_bool*>(user)->store(true); }, &done);
    while (!done.load()) (void)wgpuDevicePoll(g.device, false, nullptr);
}

double median(std::vector<double> values) {
    std::sort(values.begin(), values.end());
    return values.empty() ? 0.0 : values[values.size() / 2U];
}
} // namespace

int main(int argc, char** argv) {
    gpu g = open_gpu();
    auto frame = frame_for(g);
    progpu_native_scene_frame_metrics metrics{};
    if (argc > 2 && std::strcmp(argv[1], "dump") == 0) {
        const std::string directory = argv[2];
        std::uint64_t generation = 1U;
        for (int sheet = 0; sheet < 5; ++sheet) {
            submit(g, frame, quality(sheet), metrics);
            need(dump(g, directory + "/quality-" + std::to_string(sheet) + ".rgba"), "dump");
        }
        for (const auto& s : scenes()) {
            submit(g, frame, s.make(++generation, 0), metrics);
            std::string name = s.name;
            for (auto& c : name) {
                if (c == ' ' || c == ',' || c == '+') c = '-';
            }
            need(dump(g, directory + "/" + name + ".rgba"), "dump");
        }
        progpu_native_engine_destroy(g.engine);
        return 0;
    }
    const int frames = argc > 1 && std::atoi(argv[1]) > 0 ? std::atoi(argv[1]) : 60;
    bool steady = false;
    bool still = false;
    const char* only = nullptr;
    for (int arg = 2; arg < argc; ++arg) {
        if (std::strcmp(argv[arg], "steady") == 0) steady = true;
        if (std::strcmp(argv[arg], "static") == 0) still = true;
        if (std::strcmp(argv[arg], "only") == 0 && arg + 1 < argc) only = argv[++arg];
    }
    constexpr int warm_up = 10;
    std::printf("| Scene | Frame, ms | Submit, ms | GPU wait, ms | Back to back, ms | Instructions, M | Cycles, M | Draws | Coverage, kB | Engine memory, MB |\n");
    std::printf("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |\n");
    std::uint64_t generation = 1U;
    for (const auto& s : scenes()) {
        if (only != nullptr && s.name.find(only) == std::string::npos) continue;
        std::vector<double> frame_ms, submit_ms, wait_ms, first, second, coverage;
        std::uint32_t draws = 0U;
        for (int f = 0; f < warm_up + frames; ++f) {
            const auto bytes = s.make(++generation, still ? 0 : f);
            const auto before = thread_counters();
            const auto start = std::chrono::steady_clock::now();
            submit(g, frame, bytes, metrics);
            const auto submitted = std::chrono::steady_clock::now();
            const auto after = thread_counters();
            wait_idle(g);
            const auto finished = std::chrono::steady_clock::now();
            if (f >= warm_up) {
                frame_ms.push_back(std::chrono::duration<double, std::milli>(finished - start).count());
                submit_ms.push_back(std::chrono::duration<double, std::milli>(submitted - start).count());
                wait_ms.push_back(std::chrono::duration<double, std::milli>(finished - submitted).count());
                first.push_back(static_cast<double>(after.first - before.first) / 1.0e6);
                second.push_back(static_cast<double>(after.second - before.second) / 1.0e6);
                coverage.push_back(static_cast<double>(metrics.coverage_staging_bytes) / 1024.0);
                draws = metrics.draw_call_count;
            }
            if (steady) {
                const auto until = std::chrono::steady_clock::now() + std::chrono::milliseconds(6);
                volatile std::uint64_t spins = 0U;
                while (std::chrono::steady_clock::now() < until) spins = spins + 1U;
            }
        }
        // The same frames sent back to back, waiting only after the last: the time
        // per frame of whichever of the CPU and the GPU is slower.
        std::vector<std::vector<std::byte>> streams;
        for (int f = 0; f < frames; ++f) streams.push_back(s.make(++generation, still ? 0 : warm_up + frames + f));
        const auto first_start = std::chrono::steady_clock::now();
        for (const auto& bytes : streams) submit(g, frame, bytes, metrics);
        wait_idle(g);
        const double back_to_back = std::chrono::duration<double, std::milli>(
            std::chrono::steady_clock::now() - first_start).count() / static_cast<double>(frames);
        // The engine's own memory, CPU and GPU, by its census, after the scene.
        progpu_native_memory_census census{};
        census.struct_size = sizeof(census);
        double memory = 0.0;
        if (progpu_native_engine_get_memory_census(g.engine, &census) == PROGPU_NATIVE_STATUS_SUCCESS) {
            for (std::uint32_t owner = 0U; owner < census.owner_count && owner < PROGPU_NATIVE_MEMORY_OWNER_COUNT; ++owner) {
                memory += static_cast<double>(census.bytes[owner]);
            }
        }
        std::printf("| %s | %.3f | %.3f | %.3f | %.3f | %.3f | %.3f | %u | %.0f | %.1f |\n", s.name.c_str(),
            median(frame_ms), median(submit_ms), median(wait_ms), back_to_back, median(first), median(second), draws,
            median(coverage), memory / 1048576.0);
        std::fflush(stdout);
    }
    progpu_native_engine_destroy(g.engine);
    return 0;
}
