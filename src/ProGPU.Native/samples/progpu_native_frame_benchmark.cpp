// The CPU cost of a large frame where most of the content changes on every frame
// (docs/native/large-frames.md): a dense card UI of about 8,000 draws written whole
// on every frame, the way a host without retained groups sends it.
//
// Each card holds rounded rectangles with solid and gradient brushes, glyph runs
// of registered outlines (a key table per run, the glyphs placed at device
// pixels), small path fills (icons) and a sparkline (a gradient area and the
// outline of its line, filled as a path), an image, and a tilted badge. Some
// cards clip their image to a rounded rectangle, and some draw the badge in an
// opacity layer. Every card scrolls, its numbers, bars and sparkline change and
// its colors drift, so nearly every value of the stream changes on every frame.
//
//   progpu_native_frame_benchmark [frames] [steady] [static] [submit] [capture] [images] [plain] [lag] [cards N]
//       medians over the frames of each stage of a frame, wall clock and the
//       instructions and cycles of the thread (where the platform counts them):
//       - write: the stream written by the scene builder;
//       - update: progpu_native_engine_update_scene;
//       - render: progpu_native_engine_render_scene;
//       - wait: the GPU's completion after the render;
//       and the frame counters of the engine (draws, uploads, stream bytes).
//       `submit` sends the frame through progpu_native_engine_submit_scene_stream
//       instead (update and render then count as one).
//   progpu_native_frame_benchmark dump DIRECTORY
//       renders frames 0, 1 and 7, and the same `plain`, and writes each image as
//       DIRECTORY/frame-N.rgba or DIRECTORY/plain-N.rgba
//       (two little-endian u32, width and height, then the RGBA rows), to compare
//       builds pixel by pixel, and each stream as DIRECTORY/frame-N.stream
//
// - `steady` keeps the CPU busy for 6 ms after each frame, so the clock does not
//   drop while the CPU waits for the GPU;
// - `static` sends the same scene on every frame (a new generation of the same
//   content);
// - `capture` asks the engine for the times of its stages
//   (PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES), which also makes it look for
//   moved bytes in its uploads;
// - `images` gives every image new pixels on every frame;
// - `plain` leaves out the rounded clips and the opacity layers;
// - `lag` waits for the frame before instead, as a host that keeps one frame in
//   flight (the wait is then that of the frame before);
// - `cards N` sets the number of cards (204 by default, about 8,000 draws).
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
#include <memory>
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
    std::uint64_t instructions = 0U;
    std::uint64_t cycles = 0U;
};

// The instructions and cycles this thread retired, where the platform counts them.
counters thread_counters() {
    counters value{};
#if defined(__APPLE__)
    std::uint64_t buffer[2]{};
    if (thread_selfcounts(1, buffer, sizeof(buffer)) == 0) {
        value.instructions = buffer[0];
        value.cycles = buffer[1];
    }
#endif
    return value;
}

constexpr std::uint32_t target_width = 1920U;
constexpr std::uint32_t target_height = 1080U;
constexpr std::uint32_t columns = 12U;
constexpr float card_width = 156.0F;
constexpr float card_height = 62.0F;
constexpr float gap = 4.0F;
constexpr float pi = 3.14159265F;
constexpr std::uint64_t face = 77U;
constexpr std::uint32_t glyph_count = 48U;
constexpr float units_per_em = 1000.0F;
constexpr std::uint32_t avatar_count = 8U;
constexpr std::uint32_t avatar_size = 24U;

progpu_native_path_segment line(progpu_native_point a, progpu_native_point b) {
    return {a, b, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
}

// A glyph of the face: a box with a notch on one side and a bowl of two cubics on
// the other, in design units with Y up; every glyph differs in its notch and bowl.
void glyph_outline(std::uint32_t glyph, std::vector<progpu_native_path_segment>& segments) {
    const float width = 420.0F + static_cast<float>(glyph % 5U) * 60.0F;
    const float height = 520.0F + static_cast<float>(glyph % 3U) * 90.0F;
    const float notch = 120.0F + static_cast<float>(glyph % 7U) * 25.0F;
    const float bowl = 80.0F + static_cast<float>(glyph % 4U) * 40.0F;
    const progpu_native_point a{40.0F, 0.0F}, b{40.0F + width, 0.0F}, c{40.0F + width, height},
        d{40.0F + width * 0.5F, height - notch}, e{40.0F, height};
    segments.push_back(line(a, b));
    segments.push_back(line(b, c));
    segments.push_back(line(c, d));
    segments.push_back(line(d, e));
    segments.push_back({e, {40.0F - bowl, height * 0.66F}, {40.0F - bowl, height * 0.33F}, a,
        PROGPU_NATIVE_PATH_SEGMENT_CUBIC, 0U, 0U, 0U});
}

float advance_of(std::uint32_t glyph) {
    return 560.0F + static_cast<float>(glyph % 5U) * 60.0F;
}

void register_glyphs(progpu_native_engine* engine) {
    std::vector<progpu_native_path_segment> segments;
    std::vector<progpu_native_registered_glyph_outline> outlines;
    for (std::uint32_t glyph = 0U; glyph < glyph_count; ++glyph) {
        const auto first = static_cast<std::uint64_t>(segments.size());
        glyph_outline(glyph, segments);
        float min_x = 1e30F, min_y = 1e30F, max_x = -1e30F, max_y = -1e30F;
        for (std::size_t s = first; s < segments.size(); ++s) {
            const auto& segment = segments[s];
            const progpu_native_point all[4]{segment.p0, segment.p1, segment.p2, segment.p3};
            const int points = segment.kind == PROGPU_NATIVE_PATH_SEGMENT_CUBIC ? 4 : 2;
            for (int i = 0; i < points; ++i) {
                min_x = std::min(min_x, all[i].x);
                min_y = std::min(min_y, all[i].y);
                max_x = std::max(max_x, all[i].x);
                max_y = std::max(max_y, all[i].y);
            }
        }
        outlines.push_back({{face, glyph, 0U}, first, segments.size() - first, min_x, min_y, max_x, max_y});
    }
    need(progpu_native_engine_register_glyph_outlines(engine, outlines.data(), outlines.size(), segments.data(),
             segments.size()) == PROGPU_NATIVE_STATUS_SUCCESS,
        "register glyphs");
}

std::vector<std::byte> avatar_pixels(std::uint32_t index) {
    std::vector<std::byte> pixels(static_cast<std::size_t>(avatar_size) * avatar_size * 4U);
    for (std::uint32_t y = 0U; y < avatar_size; ++y) {
        for (std::uint32_t x = 0U; x < avatar_size; ++x) {
            const auto at = (static_cast<std::size_t>(y) * avatar_size + x) * 4U;
            pixels[at] = static_cast<std::byte>((x * 9U + index * 31U) & 255U);
            pixels[at + 1U] = static_cast<std::byte>((y * 9U + index * 57U) & 255U);
            pixels[at + 2U] = static_cast<std::byte>(((x + y) * 5U + index * 83U) & 255U);
            pixels[at + 3U] = std::byte{255};
        }
    }
    return pixels;
}

struct palette_color {
    float r, g, b;
};
constexpr std::array<palette_color, 4U> palette{{
    {0.23F, 0.51F, 0.96F}, {0.13F, 0.77F, 0.37F}, {0.94F, 0.27F, 0.27F}, {0.55F, 0.36F, 0.96F}}};

progpu_native_affine_2d translate(float x, float y) {
    return {1.0F, 0.0F, 0.0F, 1.0F, x, y};
}

// The writer of one frame. Like a host's drawing context, it adds a brush for
// every draw, a state for every change of transform or clip, a text style for
// every color and a key table for every glyph run.
class card_writer {
public:
    card_writer(semantic_scene_builder& b, const std::vector<std::vector<std::byte>>& avatars, int frame,
        bool animate, bool plain)
        : b_(b), avatars_(avatars), frame_(animate ? frame : 0), animate_(animate), plain_(plain) {}

    void scene(std::uint32_t cards) {
        need(b_.clear_target({0.06F, 0.07F, 0.09F, 1.0F}), "clear");
        identity_state_ = state(translate(0.0F, 0.0F));
        for (std::uint32_t image = 0U; image < avatar_count; ++image) {
            std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
            need(b_.add_rgba8_image(avatar_size, avatar_size, avatar_size * 4U, avatars_[image], index), "image");
            images_[image] = index;
        }
        const float scroll = animate_ ? -static_cast<float>(frame_ % 60) * 1.25F : 0.0F;
        for (std::uint32_t card = 0U; card < cards; ++card) {
            const float x = 8.0F + static_cast<float>(card % columns) * (card_width + gap);
            const float y = 8.0F + scroll + static_cast<float>(card / columns) * (card_height + gap);
            this->card(card, x, y);
        }
    }

private:
    std::uint32_t state(const progpu_native_affine_2d& transform, std::uint32_t mask = PROGPU_NATIVE_SCENE_NO_INDEX) {
        auto value = semantic_scene_builder::identity_state();
        value.transform = transform;
        if (mask != PROGPU_NATIVE_SCENE_NO_INDEX) {
            value.flags |= PROGPU_NATIVE_SCENE_STATE_MASK;
            value.mask_resource_index = mask;
        }
        std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
        need(b_.add_state(value, index), "state");
        return index;
    }

    std::uint32_t solid(float r, float g, float bl, float a = 1.0F) {
        std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
        need(b_.add_solid_brush({r, g, bl, a}, 1.0F, brush), "solid");
        return brush;
    }

    std::uint32_t gradient(palette_color c, progpu_native_point from, progpu_native_point to, float top, float bottom) {
        progpu_native_scene_brush linear{};
        linear.type = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT;
        linear.opacity = 1.0F;
        linear.start_point = from;
        linear.end_point = to;
        linear.stop_count = 2U;
        linear.coordinate_transform0[0] = 1.0F;
        linear.coordinate_transform1[1] = 1.0F;
        const std::array stops{progpu_native_scene_gradient_stop{{c.r, c.g, c.b, top}, 0.0F, 0U, 0U, 0U},
            progpu_native_scene_gradient_stop{{c.r, c.g, c.b, bottom}, 1.0F, 0U, 0U, 0U}};
        std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
        need(b_.add_brush(linear, stops, brush), "gradient");
        return brush;
    }

    void shape(std::uint32_t kind, float x, float y, float w, float h, float radius, std::uint32_t brush,
        std::uint32_t state_index, float stroke = 0.0F) {
        progpu_native_analytic_primitive p{};
        p.kind = kind;
        p.x = x;
        p.y = y;
        p.width = w;
        p.height = h;
        p.corner_radius = radius;
        p.stroke_thickness = stroke;
        p.color = {1.0F, 1.0F, 1.0F, 1.0F};
        p.transform = semantic_scene_builder::identity_transform();
        const float pad = stroke + 1.0F;
        need(b_.draw_analytic({&p, 1U}, {&brush, 1U}, {x - pad, y - pad, w + 2.0F * pad, h + 2.0F * pad},
                 state_index),
            "analytic");
    }

    void fill(std::span<const progpu_native_path_segment> segments, std::uint32_t brush, std::uint32_t state_index,
        float ox, float oy) {
        float min_x = 1e30F, min_y = 1e30F, max_x = -1e30F, max_y = -1e30F;
        for (const auto& segment : segments) {
            const progpu_native_point all[4]{segment.p0, segment.p1, segment.p2, segment.p3};
            const int points = segment.kind == PROGPU_NATIVE_PATH_SEGMENT_CUBIC ? 4 : 2;
            for (int i = 0; i < points; ++i) {
                min_x = std::min(min_x, all[i].x);
                min_y = std::min(min_y, all[i].y);
                max_x = std::max(max_x, all[i].x);
                max_y = std::max(max_y, all[i].y);
            }
        }
        progpu_native_scene_path_fill path{0U, segments.size(), 0U, 0U, min_x, min_y,
            std::max(max_x, min_x + 0.001F), std::max(max_y, min_y + 0.001F), {1.0F, 1.0F, 1.0F, 1.0F},
            semantic_scene_builder::identity_transform(), PROGPU_NATIVE_FILL_RULE_NON_ZERO, 4U};
        need(b_.draw_paths({&path, 1U}, segments, {&brush, 1U},
                 {ox + min_x - 1.0F, oy + min_y - 1.0F, max_x - min_x + 2.0F, max_y - min_y + 2.0F}, state_index),
            "paths");
    }

    // A run of `count` glyphs from `seed` at a pen position in device pixels:
    // the pen is snapped to whole pixels and the phase of each glyph quantized
    // to a quarter pixel, as a host's text renderer does.
    void text(std::uint32_t seed, std::uint32_t count, float x, float y, float size, palette_color c, float alpha,
        std::uint32_t state_index) {
        const float scale = size / units_per_em;
        keys_.clear();
        glyphs_.clear();
        const float base_x = std::floor(x);
        const float base_y = std::floor(y);
        float pen = x - base_x;
        for (std::uint32_t i = 0U; i < count; ++i) {
            const std::uint32_t glyph = (seed * 7U + i * 13U + (i * i) % 5U) % glyph_count;
            const float whole = std::floor(pen);
            const float phase = std::floor((pen - whole) * 4.0F) * 0.25F;
            progpu_native_scene_glyph_key key{{face, glyph, 0U}, scale, phase};
            std::uint32_t outline = 0U;
            while (outline < keys_.size() &&
                (keys_[outline].outline.glyph != glyph || keys_[outline].subpixel_x != phase)) {
                ++outline;
            }
            if (outline == keys_.size()) keys_.push_back(key);
            glyphs_.push_back({outline, 0U, {base_x + whole, base_y}, {1.0F, 0.0F}, {0.0F, 1.0F},
                {c.r, c.g, c.b, alpha}, 1.0F, 0.0F, 0.0F, 0.0F});
            pen += advance_of(glyph) * scale;
        }
        std::uint32_t resource = PROGPU_NATIVE_SCENE_NO_INDEX;
        need(b_.add_glyph_keys(keys_, resource), "glyph keys");
        progpu_native_scene_text_style style{};
        style.color = {c.r, c.g, c.b, alpha};
        style.text_rendering_mode = PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE;
        std::uint32_t style_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        need(b_.add_text_style(style, style_index), "text style");
        need(b_.draw_glyph_run(resource, glyphs_, {base_x - 2.0F, base_y - size - 2.0F, pen + 4.0F, size * 1.5F + 4.0F},
                 state_index, style_index),
            "glyph run");
    }

    float wave(std::uint32_t card, float speed, float offset) const {
        return 0.5F + 0.5F * std::sin(static_cast<float>(frame_) * speed + static_cast<float>(card) * 0.37F + offset);
    }

    // A card in the order a tree of controls draws it: each element's background
    // and then its content, so the families alternate.
    void card(std::uint32_t card, float x, float y) {
        const auto accent = palette[card % palette.size()];
        const float drift = 0.1F * wave(card, 0.05F, 0.0F);
        const auto ink = palette_color{0.92F, 0.93F, 0.95F};
        const auto dim = palette_color{0.62F, 0.64F, 0.7F};
        const auto moving = static_cast<std::uint32_t>(frame_);
        const std::uint32_t at = state(translate(x, y));
        // Background and frame.
        shape(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, 0.0F, 0.0F, card_width, card_height, 6.0F,
            solid(0.13F + drift, 0.14F, 0.17F), at);
        shape(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, 0.5F, 0.5F, card_width - 1.0F, card_height - 1.0F, 6.0F,
            solid(accent.r, accent.g, accent.b, 0.35F + drift), at, 1.0F);
        // Header: the avatar (clipped to a rounded rectangle on every eighth card),
        // a title, a percent that changes, a dot and a subtitle.
        image(card, x, y, at);
        text(card * 3U, 10U, x + 20.0F, y + 9.0F, 7.0F, ink, 1.0F, identity_state_);
        text(card + moving, 4U, x + card_width - 22.0F, y + 9.0F, 6.5F, accent, 1.0F, identity_state_);
        shape(PROGPU_NATIVE_PRIMITIVE_ELLIPSE, card_width - 8.0F, 3.0F, 4.0F, 4.0F, 0.0F,
            solid(accent.r, accent.g + drift, accent.b), at);
        text(card * 5U + 1U, 14U, x + 20.0F, y + 16.0F, 5.5F, dim, 1.0F, identity_state_);
        // Chips: a rounded rectangle and a label each.
        for (std::uint32_t c = 0U; c < 3U; ++c) {
            const float cx = card_width - 60.0F + static_cast<float>(c) * 19.0F;
            shape(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, cx, 12.0F, 17.0F, 6.0F, 3.0F,
                solid(accent.r * 0.5F, accent.g * 0.5F, accent.b * 0.5F + drift), at);
            text(card + c * 17U, 5U, x + cx + 1.5F, y + 17.0F, 4.0F, ink, 1.0F, identity_state_);
        }
        // Body: a divider over each of three lines, then a last divider.
        for (std::uint32_t l = 0U; l < 3U; ++l) {
            divider(l, drift, at);
            text(card * 11U + l + moving / 8U, 22U, x + 4.0F, y + 26.0F + static_cast<float>(l) * 6.0F, 5.0F, dim,
                0.9F, identity_state_);
        }
        divider(3U, drift, at);
        // A sparkline: a gradient area under a line of 16 points, and the line's
        // outline (left side forward, right side back), filled as paths.
        sparkline(card, accent, x, y, at);
        // Progress: a track and a gradient fill of a changing width.
        const float progress = (card_width - 60.0F) * wave(card, 0.07F, 1.0F);
        shape(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, 4.0F, 44.0F, card_width - 60.0F, 3.0F, 1.5F,
            solid(0.25F, 0.26F, 0.3F), at);
        shape(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, 4.0F, 44.0F, std::max(progress, 3.0F), 3.0F, 1.5F,
            gradient(accent, {4.0F, 0.0F}, {card_width - 56.0F, 0.0F}, 1.0F, 0.4F), at);
        // Footer: stats with a bar of a changing height after each, two more bars,
        // and icons (small stars turning).
        for (std::uint32_t s = 0U; s < 4U; ++s) {
            text(card * 13U + s * 3U + moving, 4U, x + 4.0F + static_cast<float>(s) * 24.0F, y + 52.0F, 5.0F, ink,
                1.0F, identity_state_);
            bar(card, s, accent, at);
        }
        bar(card, 4U, accent, at);
        bar(card, 5U, accent, at);
        for (std::uint32_t icon = 0U; icon < 4U; ++icon) star(card, icon, drift, x, y, at);
        // A badge tilting with the frame, in an opacity layer on every fourth card.
        badge(card, accent, ink, x, y);
    }

    void divider(std::uint32_t d, float drift, std::uint32_t at) {
        shape(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 4.0F, 21.0F + static_cast<float>(d) * 6.0F, card_width - 60.0F,
            0.5F + 0.25F * static_cast<float>(d % 2U), 0.0F, solid(0.3F, 0.3F, 0.34F + drift), at);
    }

    void bar(std::uint32_t card, std::uint32_t bar, palette_color accent, std::uint32_t at) {
        const float h = 2.0F + 8.0F * wave(card, 0.09F, static_cast<float>(bar));
        shape(PROGPU_NATIVE_PRIMITIVE_RECTANGLE, card_width - 52.0F + static_cast<float>(bar) * 4.0F, 58.0F - h, 3.0F,
            h, 0.0F, solid(accent.r, accent.g, accent.b, 0.8F), at);
    }

    void image(std::uint32_t card, float x, float y, std::uint32_t at) {
        std::uint32_t image_state = at;
        if (!plain_ && card % 8U == 0U) {
            progpu_native_scene_layer_mask mask{};
            mask.struct_size = sizeof(mask);
            mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE;
            mask.bounds = {x + 3.0F, y + 3.0F, 14.0F, 14.0F};
            mask.transform = semantic_scene_builder::identity_transform();
            for (int c = 0; c < 4; ++c) {
                mask.corner_radii_x[c] = 5.0F;
                mask.corner_radii_y[c] = 5.0F;
            }
            mask.opacity = 1.0F;
            std::uint32_t mask_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            need(b_.add_rounded_rectangle_mask(mask, mask_index), "mask");
            image_state = state(translate(x, y), mask_index);
        }
        const std::uint32_t avatar = card % avatar_count;
        progpu_native_scene_image_draw draw{};
        draw.struct_size = sizeof(draw);
        draw.flags = PROGPU_NATIVE_SCENE_IMAGE_SOURCE_ALPHA_IGNORE;
        draw.image_width = draw.image_height = avatar_size;
        draw.row_bytes = avatar_size * 4U;
        draw.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
        draw.source_rect = {0.0F, 0.0F, static_cast<float>(avatar_size), static_cast<float>(avatar_size)};
        draw.destination_rect = {3.0F, 3.0F, 14.0F, 14.0F};
        draw.transform = semantic_scene_builder::identity_transform();
        draw.opacity = 1.0F;
        draw.max_anisotropy = 1U;
        need(b_.draw_image(images_[avatar], draw, {x + 2.0F, y + 2.0F, 16.0F, 16.0F}, image_state), "draw image");
    }

    void sparkline(std::uint32_t card, palette_color accent, float x, float y, std::uint32_t at) {
        constexpr int points = 16;
        std::array<progpu_native_point, points> spine{};
        const float sx = card_width - 52.0F, sy = 22.0F, sw = 48.0F, sh = 14.0F;
        for (int i = 0; i < points; ++i) {
            const float v = 0.5F + 0.4F * std::sin(static_cast<float>(i) * 0.5F + static_cast<float>(frame_) * 0.11F +
                                                 static_cast<float>(card));
            spine[static_cast<std::size_t>(i)] = {sx + sw * static_cast<float>(i) / (points - 1), sy + sh * (1.0F - v)};
        }
        segments_.clear();
        segments_.push_back(line({sx, sy + sh}, spine[0]));
        for (int i = 1; i < points; ++i) {
            segments_.push_back(line(spine[static_cast<std::size_t>(i - 1)], spine[static_cast<std::size_t>(i)]));
        }
        segments_.push_back(line(spine.back(), {sx + sw, sy + sh}));
        segments_.push_back(line({sx + sw, sy + sh}, {sx, sy + sh}));
        fill(segments_, gradient(accent, {0.0F, sy}, {0.0F, sy + sh}, 0.3F, 0.0F), at, x, y);
        segments_.clear();
        std::array<progpu_native_point, points * 2> contour{};
        for (int i = 0; i < points; ++i) {
            const auto& p = spine[static_cast<std::size_t>(i)];
            const auto& q = spine[static_cast<std::size_t>(i == points - 1 ? i - 1 : i + 1)];
            float nx = -(q.y - p.y), ny = q.x - p.x;
            const float length = std::sqrt(nx * nx + ny * ny);
            const float sign = i == points - 1 ? -1.0F : 1.0F;
            nx = sign * nx / length * 0.5F;
            ny = sign * ny / length * 0.5F;
            contour[static_cast<std::size_t>(i)] = {p.x + nx, p.y + ny};
            contour[static_cast<std::size_t>(points * 2 - 1 - i)] = {p.x - nx, p.y - ny};
        }
        for (std::size_t i = 0U; i < contour.size(); ++i) {
            segments_.push_back(line(contour[i], contour[(i + 1U) % contour.size()]));
        }
        fill(segments_, solid(accent.r, accent.g, accent.b), at, x, y);
    }

    void star(std::uint32_t card, std::uint32_t icon, float drift, float x, float y, std::uint32_t at) {
        segments_.clear();
        const float cx = 104.0F + static_cast<float>(icon) * 6.0F, cy = 51.0F;
        const float turn = static_cast<float>(frame_) * 0.05F + static_cast<float>(card + icon) * 0.3F;
        std::array<progpu_native_point, 10U> corners{};
        for (std::uint32_t c = 0U; c < corners.size(); ++c) {
            const float angle = turn + pi * static_cast<float>(c) / 5.0F;
            const float r = (c % 2U) == 0U ? 2.6F : 1.1F;
            corners[c] = {cx + r * std::sin(angle), cy - r * std::cos(angle)};
        }
        for (std::size_t c = 0U; c < corners.size(); ++c) {
            segments_.push_back(line(corners[c], corners[(c + 1U) % corners.size()]));
        }
        fill(segments_, solid(0.95F, 0.8F + drift, 0.3F), at, x, y);
    }

    void badge(std::uint32_t card, palette_color accent, palette_color ink, float x, float y) {
        const float angle = (card % 2U == 0U ? 1.0F : -1.0F) * (0.06F + 0.05F * wave(card, 0.08F, 2.0F));
        const float c = std::cos(angle), s = std::sin(angle);
        const float bx = x + 60.0F, by = y + 2.0F;
        const std::uint32_t tilted = state({c, s, -s, c, bx, by});
        const bool layered = !plain_ && card % 4U == 1U;
        if (layered) {
            progpu_native_scene_layer layer{};
            layer.struct_size = sizeof(layer);
            layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS;
            layer.bounds = {bx - 4.0F, by - 4.0F, 44.0F, 16.0F};
            layer.opacity = 0.9F;
            layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
            layer.mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            need(b_.push_layer(layer), "layer");
        }
        shape(PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE, 0.0F, 0.0F, 34.0F, 8.0F, 3.0F,
            solid(accent.r, accent.g, accent.b, 0.85F), tilted);
        text(card + static_cast<std::uint32_t>(frame_) / 4U, 5U, 3.0F, 6.5F, 5.0F, ink, 1.0F, tilted);
        if (layered) need(b_.pop_layer(), "pop layer");
    }

    semantic_scene_builder& b_;
    const std::vector<std::vector<std::byte>>& avatars_;
    int frame_;
    bool animate_;
    bool plain_;
    std::uint32_t identity_state_ = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::array<std::uint32_t, avatar_count> images_{};
    std::vector<progpu_native_scene_glyph_key> keys_;
    std::vector<progpu_native_positioned_glyph> glyphs_;
    std::vector<progpu_native_path_segment> segments_;
};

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

void fail(const gpu& g, progpu_native_status status, const char* what) {
    if (status == PROGPU_NATIVE_STATUS_SUCCESS) return;
    char error[512]{};
    progpu_native_engine_get_last_error(g.engine, error, sizeof(error));
    std::fprintf(stderr, "%s %u: %s\n", what, static_cast<unsigned>(status), error);
    std::exit(1);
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

// The completion of the work submitted so far, to wait for later.
std::shared_ptr<std::atomic_bool> watch_idle(const gpu& g) {
    auto done = std::make_shared<std::atomic_bool>(false);
    wgpuQueueOnSubmittedWorkDone(g.queue,
        [](WGPUQueueWorkDoneStatus, void* user) {
            auto* value = static_cast<std::shared_ptr<std::atomic_bool>*>(user);
            (*value)->store(true);
            delete value;
        },
        new std::shared_ptr<std::atomic_bool>(done));
    return done;
}

void wait_for(const gpu& g, const std::shared_ptr<std::atomic_bool>& done) {
    while (done && !done->load()) (void)wgpuDevicePoll(g.device, false, nullptr);
}

double median(std::vector<double> values) {
    std::sort(values.begin(), values.end());
    return values.empty() ? 0.0 : values[values.size() / 2U];
}

struct stage {
    std::vector<double> ms, instructions, cycles;
    void add(std::chrono::steady_clock::time_point start, std::chrono::steady_clock::time_point end,
        const counters& before, const counters& after) {
        ms.push_back(std::chrono::duration<double, std::milli>(end - start).count());
        instructions.push_back(static_cast<double>(after.instructions - before.instructions) / 1.0e6);
        cycles.push_back(static_cast<double>(after.cycles - before.cycles) / 1.0e6);
    }
};
} // namespace

int main(int argc, char** argv) {
    gpu g = open_gpu();
    register_glyphs(g.engine);
    std::vector<std::vector<std::byte>> avatars;
    for (std::uint32_t i = 0U; i < avatar_count; ++i) avatars.push_back(avatar_pixels(i));
    std::uint32_t cards = 204U;
    for (int arg = 1; arg + 1 < argc; ++arg) {
        if (std::strcmp(argv[arg], "cards") == 0 && std::atoi(argv[arg + 1]) > 0) {
            cards = static_cast<std::uint32_t>(std::atoi(argv[arg + 1]));
        }
    }
    progpu_native_scene_frame frame{};
    frame.struct_size = sizeof(frame);
    frame.width = target_width;
    frame.height = target_height;
    frame.dpi_scale = 1.0F;
    frame.target_view = reinterpret_cast<std::uintptr_t>(g.view);
    frame.clear_color = {0.06F, 0.07F, 0.09F, 1.0F};
    progpu_native_scene_metrics scene_metrics{};
    progpu_native_scene_frame_metrics metrics{};
    constexpr std::uint64_t scene_id = 8100U;
    std::uint64_t generation = 0U;
    semantic_scene_builder builder(scene_id, 1U);
    std::vector<std::byte> stream;
    bool new_images = false;
    bool plain = false;
    const auto write = [&](int f, bool animate) {
        if (new_images) {
            // Every image gets new pixels on every frame.
            for (auto& pixels : avatars) pixels[0] = static_cast<std::byte>(f & 255);
        }
        need(builder.reset(scene_id, ++generation), "reset");
        card_writer(builder, avatars, f, animate, plain).scene(cards);
        need(builder.build(stream), "build");
    };
    const auto update = [&]() {
        scene_metrics = {};
        scene_metrics.struct_size = sizeof(scene_metrics);
        fail(g, progpu_native_engine_update_scene(g.engine, stream.data(), stream.size(), &scene_metrics), "update");
    };
    const auto render = [&]() {
        metrics = {};
        metrics.struct_size = sizeof(metrics);
        frame.scene_id = scene_id;
        frame.generation = generation;
        fail(g, progpu_native_engine_render_scene(g.engine, &frame, &metrics), "render");
    };
    const auto submit = [&]() {
        metrics = {};
        metrics.struct_size = sizeof(metrics);
        fail(g, progpu_native_engine_submit_scene_stream(g.engine, &frame, stream.data(), stream.size(), nullptr, &metrics),
            "submit");
    };
    if (argc > 2 && std::strcmp(argv[1], "dump") == 0) {
        const std::string directory = argv[2];
        for (const bool variant : {false, true}) {
            plain = variant;
            for (const int f : {0, 1, 7}) {
                write(f, true);
                update();
                render();
                wait_idle(g);
                const std::string name = directory + (variant ? "/plain-" : "/frame-") + std::to_string(f);
                need(dump(g, name + ".rgba"), "dump");
                std::FILE* file = nullptr;
#if defined(_WIN32)
                (void)fopen_s(&file, (name + ".stream").c_str(), "wb");
#else
                file = std::fopen((name + ".stream").c_str(), "wb");
#endif
                need(file != nullptr && std::fwrite(stream.data(), 1U, stream.size(), file) == stream.size(), "stream");
                std::fclose(file);
            }
        }
        progpu_native_engine_destroy(g.engine);
        return 0;
    }
    const int frames = argc > 1 && std::atoi(argv[1]) > 0 ? std::atoi(argv[1]) : 60;
    bool steady = false;
    bool still = false;
    bool one_call = false;
    bool lag = false;
    std::shared_ptr<std::atomic_bool> previous;
    for (int arg = 2; arg < argc; ++arg) {
        if (std::strcmp(argv[arg], "lag") == 0) lag = true;
        if (std::strcmp(argv[arg], "steady") == 0) steady = true;
        if (std::strcmp(argv[arg], "static") == 0) still = true;
        if (std::strcmp(argv[arg], "submit") == 0) one_call = true;
        if (std::strcmp(argv[arg], "capture") == 0) frame.flags |= PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES;
        if (std::strcmp(argv[arg], "images") == 0) new_images = true;
        if (std::strcmp(argv[arg], "plain") == 0) plain = true;
    }
    constexpr int warm_up = 10;
    stage write_stage, update_stage, render_stage, wait_stage;
    std::vector<double> streams, draws, commands, vertex, uniform, brush, style;
    for (int f = 0; f < warm_up + frames; ++f) {
        const bool measured = f >= warm_up;
        auto c0 = thread_counters();
        auto t0 = std::chrono::steady_clock::now();
        write(f, !still);
        auto t1 = std::chrono::steady_clock::now();
        auto c1 = thread_counters();
        if (one_call) {
            submit();
        } else {
            update();
        }
        auto t2 = std::chrono::steady_clock::now();
        auto c2 = thread_counters();
        if (!one_call) render();
        auto t3 = std::chrono::steady_clock::now();
        auto c3 = thread_counters();
        if (lag) {
            auto current = watch_idle(g);
            wait_for(g, previous);
            previous = std::move(current);
        } else {
            wait_idle(g);
        }
        auto t4 = std::chrono::steady_clock::now();
        if (measured) {
            write_stage.add(t0, t1, c0, c1);
            update_stage.add(t1, t2, c1, c2);
            render_stage.add(t2, t3, c2, c3);
            wait_stage.add(t3, t4, c3, c3);
            streams.push_back(static_cast<double>(stream.size()) / 1024.0);
            draws.push_back(metrics.draw_call_count);
            commands.push_back(metrics.command_count);
            vertex.push_back(static_cast<double>(metrics.vertex_upload_bytes + metrics.index_upload_bytes) / 1024.0);
            uniform.push_back(static_cast<double>(metrics.uniform_upload_bytes) / 1024.0);
            brush.push_back(static_cast<double>(metrics.brush_upload_bytes + metrics.gradient_stop_upload_bytes) / 1024.0);
            style.push_back(static_cast<double>(metrics.text_style_upload_bytes) / 1024.0);
        }
        if (steady) {
            const auto until = std::chrono::steady_clock::now() + std::chrono::milliseconds(6);
            volatile std::uint64_t spins = 0U;
            while (std::chrono::steady_clock::now() < until) spins = spins + 1U;
        }
    }
    progpu_native_memory_census census{};
    census.struct_size = sizeof(census);
    double memory = 0.0;
    bool print_census = false;
#if defined(_WIN32)
    {
        char* env_value = nullptr;
        std::size_t env_len = 0U;
        if (_dupenv_s(&env_value, &env_len, "FRAME_BENCHMARK_CENSUS") == 0 && env_value != nullptr) {
            print_census = true;
            std::free(env_value);
        }
    }
#else
    print_census = std::getenv("FRAME_BENCHMARK_CENSUS") != nullptr;
#endif
    if (progpu_native_engine_get_memory_census(g.engine, &census) == PROGPU_NATIVE_STATUS_SUCCESS) {
        for (std::uint32_t owner = 0U; owner < census.owner_count && owner < PROGPU_NATIVE_MEMORY_OWNER_COUNT; ++owner) {
            memory += static_cast<double>(census.bytes[owner]);
            if (print_census && census.bytes[owner] != 0U) {
                std::printf("owner %u: %.2f MB, %llu objects\n", owner, static_cast<double>(census.bytes[owner]) / 1048576.0,
                    static_cast<unsigned long long>(census.objects[owner]));
            }
        }
    }
    std::printf("| Stage | ms | Instructions, M | Cycles, M |\n| --- | ---: | ---: | ---: |\n");
    const auto row = [](const char* name, const stage& s) {
        std::printf("| %s | %.3f | %.2f | %.2f |\n", name, median(s.ms), median(s.instructions), median(s.cycles));
    };
    row("write", write_stage);
    row(one_call ? "submit" : "update", update_stage);
    if (!one_call) row("render", render_stage);
    row("GPU wait", wait_stage);
    std::printf("\nstream %.0f kB, commands %.0f, draws %.0f, vertex+index upload %.0f kB, uniform %.0f kB, "
                "brush %.0f kB, text style %.0f kB, engine memory %.1f MB\n",
        median(streams), median(commands), median(draws), median(vertex), median(uniform), median(brush),
        median(style), memory / 1048576.0);
    progpu_native_engine_destroy(g.engine);
    return 0;
}
