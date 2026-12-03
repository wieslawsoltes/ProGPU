#pragma once
#include "progpu_native_scene_builder.hpp"

#include <array>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <vector>

namespace progpu::native::tests {

// Filled paths as a host's backend sends them: one draw_paths of one path, a
// sample grid of 4, the brush on the path, an identity path transform and the
// transform and clips in the state. Each scene first covers the target with a
// blue path, so the coverage pass of the path under test runs after another
// pass has filled the workgroup memory it uses: a pass that reads its counts or
// sums before it clears them draws bands across the box of a path or leaves a
// tile out. (WGSL zero-initializes workgroup memory; a WebGPU implementation
// may compile compute pipelines without that initialization.)
//
// render(stream, header, draws, metrics) returns the 64 x 64 RGBA8 pixels.
template<typename Render, typename Require>
void verify_path_fills(Render render, Require require)
{
    constexpr std::uint32_t extent = 64U;
    constexpr std::array<std::uint8_t, 4> blue{{0U, 0U, 255U, 255U}};
    constexpr std::array<std::uint8_t, 4> red{{255U, 0U, 0U, 255U}};
    constexpr std::array<std::uint8_t, 4> green{{0U, 160U, 0U, 255U}};
    using segment_list = std::vector<progpu_native_path_segment>;
    const auto line = [](progpu_native_point a, progpu_native_point b) {
        return progpu_native_path_segment{a, b, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    };
    const auto polygon = [&](std::initializer_list<progpu_native_point> points) {
        const std::vector<progpu_native_point> list(points);
        segment_list segments;
        for (std::size_t i = 0U; i < list.size(); ++i) segments.push_back(line(list[i], list[(i + 1U) % list.size()]));
        return segments;
    };
    const auto bounds_of = [](const segment_list& segments) {
        progpu_native_image_rect bounds{1.0e9F, 1.0e9F, -1.0e9F, -1.0e9F};
        for (const auto& segment : segments) {
            const std::size_t count = segment.kind == PROGPU_NATIVE_PATH_SEGMENT_LINE ? 2U
                : segment.kind == PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC ? 3U : 4U;
            const std::array<progpu_native_point, 4> points{{segment.p0, segment.p1, segment.p2, segment.p3}};
            for (std::size_t i = 0U; i < count; ++i) {
                bounds.x = std::fmin(bounds.x, points[i].x);
                bounds.y = std::fmin(bounds.y, points[i].y);
                bounds.width = std::fmax(bounds.width, points[i].x);
                bounds.height = std::fmax(bounds.height, points[i].y);
            }
        }
        bounds.width -= bounds.x;
        bounds.height -= bounds.y;
        return bounds;
    };
    const auto draw = [&](semantic_scene_builder& builder, const segment_list& segments, std::uint32_t brush,
                          std::uint32_t state) {
        const auto bounds = bounds_of(segments);
        const progpu_native_scene_path_fill path{0U, segments.size(), 0U, 0U, bounds.x, bounds.y,
            bounds.x + bounds.width, bounds.y + bounds.height, {0, 0, 0, 1},
            semantic_scene_builder::identity_transform(), PROGPU_NATIVE_FILL_RULE_NON_ZERO, 4U};
        require(builder.draw_paths({&path, 1U}, segments, {&brush, 1U}, bounds, state),
            "path fill fixture draw failed");
    };
    // The scene's state and the blue path over the whole target.
    const auto begin = [&](semantic_scene_builder& builder, std::uint32_t mask) {
        auto state = semantic_scene_builder::identity_state();
        if (mask != PROGPU_NATIVE_SCENE_NO_INDEX) {
            state.flags |= PROGPU_NATIVE_SCENE_STATE_MASK;
            state.mask_resource_index = mask;
        }
        std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX, plain = PROGPU_NATIVE_SCENE_NO_INDEX;
        std::uint32_t cover = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_state(state, index) &&
                builder.add_state(semantic_scene_builder::identity_state(), plain) &&
                builder.add_solid_brush({0, 0, 1, 1}, 1.0F, cover),
            "path fill fixture state failed");
        draw(builder, polygon({{-8, -8}, {72, -8}, {72, 72}, {-8, 72}}), cover, plain);
        return index;
    };
    const auto pixel = [&](const std::vector<std::uint8_t>& pixels, std::uint32_t x, std::uint32_t y) {
        std::array<std::uint8_t, 4> value{};
        std::memcpy(value.data(), pixels.data() + (static_cast<std::size_t>(y) * extent + x) * 4U, 4U);
        return value;
    };
    std::uint64_t generation = 1U;
    const auto run = [&](const char* name, std::uint32_t draws, auto record, auto check) {
        for (unsigned frame = 0U; frame < 2U; ++frame) {
            semantic_scene_builder builder(0x9485U, ++generation);
            record(builder);
            std::vector<std::byte> stream;
            require(builder.build(stream), "path fill fixture serialization failed");
            progpu_native_scene_header header{};
            std::memcpy(&header, stream.data(), sizeof(header));
            progpu_native_scene_frame_metrics metrics{};
            const auto pixels = render(stream, header, draws, metrics);
            require(pixels.size() == extent * extent * 4U, "path fill fixture readback size changed");
            if (!check(pixels)) {
                std::fprintf(stderr, "Path fill fixture: %s, frame %u\n", name, frame);
                require(false, "a filled path drew outside its outline or left part of it out");
            }
        }
    };

    // The triangle (6,54)-(32,6)-(58,54): every pixel whose square lies wholly
    // inside is red, every pixel whose square lies wholly outside keeps the blue.
    const std::array<progpu_native_point, 3> corners{{{6, 54}, {32, 6}, {58, 54}}};
    const auto triangle = [&] { return polygon({corners[0], corners[1], corners[2]}); };
    const auto check_triangle = [&](const std::vector<std::uint8_t>& pixels) {
        std::uint32_t wrong = 0U;
        for (std::uint32_t y = 0U; y < extent; ++y) {
            for (std::uint32_t x = 0U; x < extent; ++x) {
                bool inside = true, outside = false;
                for (std::size_t i = 0U; i < 3U; ++i) {
                    const auto a = corners[i], b = corners[(i + 1U) % 3U];
                    const float dx = b.x - a.x, dy = b.y - a.y;
                    // The signed distance to the edge, positive on the side of the centroid (32, 38).
                    const auto side = [&](float px, float py) { return (dx * (py - a.y) - dy * (px - a.x)) / std::hypot(dx, dy); };
                    const float distance = side(x + 0.5F, y + 0.5F) * (side(32.0F, 38.0F) > 0.0F ? 1.0F : -1.0F);
                    inside = inside && distance > 0.75F;
                    outside = outside || distance < -0.75F;
                }
                if ((inside && pixel(pixels, x, y) != red) || (outside && pixel(pixels, x, y) != blue)) {
                    if (wrong++ == 0U) {
                        const auto value = pixel(pixels, x, y);
                        std::fprintf(stderr, "Path fill fixture: (%u,%u) = %u %u %u %u, expected %s\n", x, y,
                            value[0], value[1], value[2], value[3], inside ? "red" : "blue");
                    }
                }
            }
        }
        return wrong == 0U;
    };
    run("a triangle", 2U, [&](semantic_scene_builder& builder) {
        const auto state = begin(builder, PROGPU_NATIVE_SCENE_NO_INDEX);
        std::uint32_t ink = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_solid_brush({1, 0, 0, 1}, 1.0F, ink), "path fill fixture brush failed");
        draw(builder, triangle(), ink, state);
    }, check_triangle);

    // The triangle after a polyline whose rows list many segments.
    run("a triangle after a polyline", 3U, [&](semantic_scene_builder& builder) {
        const auto state = begin(builder, PROGPU_NATIVE_SCENE_NO_INDEX);
        std::uint32_t ink = PROGPU_NATIVE_SCENE_NO_INDEX, cover = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_solid_brush({1, 0, 0, 1}, 1.0F, ink) &&
                builder.add_solid_brush({0, 0, 1, 1}, 1.0F, cover),
            "path fill fixture brush failed");
        segment_list zigzag;
        for (std::uint32_t i = 0U; i < 60U; ++i) {
            const progpu_native_point a{1.0F + i, (i % 2U) == 0U ? 1.0F : 63.0F};
            const progpu_native_point b{2.0F + i, (i % 2U) == 0U ? 63.0F : 1.0F};
            zigzag.push_back(line(a, b));
        }
        zigzag.push_back(line({61, 1}, {1, 1}));
        draw(builder, zigzag, cover, state);
        draw(builder, triangle(), ink, state);
    }, check_triangle);

    // A path over the whole target under a square turned by 45 degrees about the
    // middle (one analytic mask in the state): the diamond is green.
    run("a path under a turned clip", 2U, [&](semantic_scene_builder& builder) {
        const float c = std::cos(0.785398163F), s = std::sin(0.785398163F);
        progpu_native_scene_layer_mask mask{};
        mask.struct_size = sizeof(mask);
        mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE;
        mask.bounds = {18, 18, 28, 28};
        mask.transform = {c, s, -s, c, 32.0F - 32.0F * c + 32.0F * s, 32.0F - 32.0F * s - 32.0F * c};
        mask.opacity = 1.0F;
        std::uint32_t mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_rounded_rectangle_mask(mask, mask_index), "path fill fixture mask failed");
        const auto state = begin(builder, mask_index);
        std::uint32_t ink = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_solid_brush({0, 160.0F / 255.0F, 0, 1}, 1.0F, ink), "path fill fixture brush failed");
        // An ellipse of four cubics around the target.
        constexpr float k = 0.5522848F * 60.0F;
        const segment_list ellipse{
            {{92, 32}, {92, 32 + k}, {32 + k, 92}, {32, 92}, PROGPU_NATIVE_PATH_SEGMENT_CUBIC, 0U, 0U, 0U},
            {{32, 92}, {32 - k, 92}, {-28, 32 + k}, {-28, 32}, PROGPU_NATIVE_PATH_SEGMENT_CUBIC, 0U, 0U, 0U},
            {{-28, 32}, {-28, 32 - k}, {32 - k, -28}, {32, -28}, PROGPU_NATIVE_PATH_SEGMENT_CUBIC, 0U, 0U, 0U},
            {{32, -28}, {32 + k, -28}, {92, 32 - k}, {92, 32}, PROGPU_NATIVE_PATH_SEGMENT_CUBIC, 0U, 0U, 0U}};
        draw(builder, ellipse, ink, state);
    }, [&](const std::vector<std::uint8_t>& pixels) {
        // The diamond reaches 14 * sqrt(2), about 19.8, from the middle.
        return pixel(pixels, 32, 32) == green && pixel(pixels, 32, 17) == green &&
            pixel(pixels, 47, 32) == green && pixel(pixels, 17, 32) == green && pixel(pixels, 32, 47) == green &&
            pixel(pixels, 20, 20) == blue && pixel(pixels, 44, 44) == blue && pixel(pixels, 32, 9) == blue &&
            pixel(pixels, 2, 2) == blue;
    });

    // The outlines of four letters H (straight quadratics, as the outlines of a
    // font) filled as one path with a gradient from red at the left of its box
    // to blue at its right.
    run("outlines with a gradient", 2U, [&](semantic_scene_builder& builder) {
        const auto state = begin(builder, PROGPU_NATIVE_SCENE_NO_INDEX);
        segment_list segments;
        for (int letter = 0; letter < 4; ++letter) {
            const float left = 4.0F + 14.0F * static_cast<float>(letter);
            const std::array<progpu_native_point, 12> outline{{{left, 20}, {left + 3, 20}, {left + 3, 30},
                {left + 7, 30}, {left + 7, 20}, {left + 10, 20}, {left + 10, 44}, {left + 7, 44}, {left + 7, 34},
                {left + 3, 34}, {left + 3, 44}, {left, 44}}};
            for (std::size_t i = 0U; i < outline.size(); ++i) {
                const auto a = outline[i], b = outline[(i + 1U) % outline.size()];
                segments.push_back({a, {(a.x + b.x) * 0.5F, (a.y + b.y) * 0.5F}, b, {},
                    PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC, 0U, 0U, 0U});
            }
        }
        progpu_native_scene_brush brush{};
        brush.type = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT;
        brush.opacity = 1.0F;
        brush.spread_method = PROGPU_NATIVE_SCENE_GRADIENT_PAD;
        brush.color_interpolation_mode = PROGPU_NATIVE_SCENE_GRADIENT_INTERPOLATE_SRGB;
        brush.stop_count = 2U;
        brush.colors[0] = {1, 0, 0, 1};
        brush.colors[1] = {0, 0, 1, 1};
        brush.offsets0[1] = 1.0F;
        brush.start_point = {4, 32};
        brush.end_point = {56, 32};
        brush.coordinate_transform0[0] = 1.0F;
        brush.coordinate_transform1[1] = 1.0F;
        const std::array<progpu_native_scene_gradient_stop, 2> stops{{{{1, 0, 0, 1}, 0.0F, 0U, 0U, 0U},
            {{0, 0, 1, 1}, 1.0F, 0U, 0U, 0U}}};
        std::uint32_t ink = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_brush(brush, stops, ink), "path fill fixture gradient failed");
        draw(builder, segments, ink, state);
    }, [&](const std::vector<std::uint8_t>& pixels) {
        const auto first = pixel(pixels, 5, 25), last = pixel(pixels, 54, 25);
        bool stems = true;
        for (std::uint32_t letter = 0U; letter < 4U; ++letter) {
            const auto stem = pixel(pixels, 5U + 14U * letter, 40U);
            stems = stems && stem[1] == 0U && stem[3] == 255U && stem[0] > 0U;
        }
        return first[0] > 200U && first[2] < 60U && last[2] > 200U && last[0] < 60U && stems &&
            pixel(pixels, 9, 25) == blue && pixel(pixels, 16, 25) == blue;
    });
    std::fprintf(stderr, "Path fills: 4 scenes after a covering path, 2 frames each, passed\n");
}

} // namespace progpu::native::tests
