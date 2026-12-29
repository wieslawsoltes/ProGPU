#include "progpu_native_draw_state.hpp"
#include "progpu_native_buffer_capacity.hpp"
#include "progpu_native_compute_trace.hpp"
#include "progpu_native_glyph_raster_identity.hpp"
#include "progpu_native_glyph_outline_registry.hpp"
#include "progpu_native_effect_plan.hpp"
#include "progpu_native_geometry_analytic.hpp"
#include "progpu_native_geometry_dash.hpp"
#include "progpu_native_geometry_spline.hpp"
#include "progpu_native_geometry_stroke.hpp"
#include "progpu_native_miter_or_bevel_fixture.hpp"
#include "progpu_native_clipped_miter_fixture.hpp"
#include "progpu_native_wpf_path_join_fixture.hpp"
#include "progpu_native_gpu_records.hpp"
#include "progpu_native_path_atlas_cache.hpp"
#include "progpu_native_path_boolean_gpu.hpp"
#include "progpu_native_path_dispatch.hpp"
#include "progpu_native_semantic_budget.hpp"
#include "progpu_native_semantic_brush.hpp"
#include "progpu_native_semantic_brush_tests.hpp"
#include "progpu_native_semantic_color_glyph.hpp"
#include "progpu_native_semantic_effect_cache.hpp"
#include "progpu_native_semantic_glyph_identity.hpp"
#include "progpu_native_semantic_glyph_keys.hpp"
#include "progpu_native_semantic_image_tests.hpp"
#include "progpu_native_mask_uniform_slots.hpp"
#include "progpu_native_pipeline_trace.hpp"
#include "progpu_native_pipeline_key.hpp"
#include "progpu_native_semantic_layer_mask_tests.hpp"
#include "progpu_native_semantic_draw_merge.hpp"
#include "progpu_native_semantic_span_commands.hpp"
#include "progpu_native_scene.hpp"
#include "progpu_native_group_tree.hpp"
#include "progpu_native_scene_builder.hpp"
#include "progpu_native_scene_builder_tests.hpp"
#include "progpu_native_semantic_state.hpp"
#include "progpu_native_semantic_identity.hpp"
#include "progpu_native_semantic_text_style.hpp"
#include "progpu_native_glyph_coverage_transfer.hpp"

static_assert(progpu::native::valid_glyph_path_sampling(4U));
static_assert(progpu::native::valid_glyph_path_sampling((13U << 8U) | 8U));
static_assert(!progpu::native::valid_glyph_path_sampling((14U << 8U) | 8U));
static_assert(!progpu::native::valid_glyph_path_sampling((1U << 8U) | 1U));
static_assert(!progpu::native::valid_glyph_path_sampling(0x80000104U));
static_assert(progpu::native::glyph_path_sample_grid(0xD08U) == 8U);
static_assert(progpu::native::glyph_path_transfer(0xD08U) == -13.0F);
#include "progpu_native_semantic_validation.hpp"
#include "progpu_native_webgpu_synchronization.hpp"
#include "progpu_native_submission_resources.hpp"
#include "progpu_native_glyph_paint_alpha.hpp"

#include <array>
#include <bit>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <cstdlib>
#include <future>
#include <limits>
#include <thread>
#include <cstdio>
#include <source_location>
#include <string>
#include <unordered_map>

namespace {

void require(bool condition, std::source_location location = std::source_location::current()) {
    if (!condition) {
        std::fprintf(stderr, "%s:%u: native internal requirement failed\n", location.file_name(), location.line());
        std::abort();
    }
}

void path_size_batches_keep_original_uniforms_and_bound_work() {
    using namespace progpu::native;
    std::vector<gpu_path_uniforms> source;
    for (std::uint32_t width : {1U, 3U, 4U, 63U, 64U, 65U, 137U, 884U})
        for (std::uint32_t height : {1U, 15U, 16U, 17U, 719U}) {
            const auto i = static_cast<std::uint32_t>(source.size());
            source.push_back({-0.25F - i, 0.5F + i, 1.5F, 2.0F, i,
                101U * i, 256U + i, width, height, 8U, i + 17U, 0U});
        }
    const auto original = source;
    const auto plan = group_single_path_dispatches(source);
    require(std::memcmp(source.data(), original.data(), source.size() * sizeof(source[0])) == 0);
    std::vector<bool> seen(source.size());
    std::uint64_t work = 0U;
    std::size_t previous_end = 0U;
    for (const auto& group : plan.groups) {
        require(group.offset % 256U == 0U && group.offset >= previous_end);
        require(group.bytes == group.count * sizeof(gpu_path_uniforms));
        require(group.offset + group.bytes <= plan.uniforms.size() && group.count != 0U);
        for (std::size_t i = previous_end; i < group.offset; ++i)
            require(plan.uniforms[i] == std::byte{});
        for (std::uint32_t i = 0U; i < group.count; ++i) {
            gpu_path_uniforms value{};
            std::memcpy(&value, plan.uniforms.data() + group.offset + i * sizeof(value), sizeof(value));
            require(value.path_index < source.size() && !seen[value.path_index]);
            seen[value.path_index] = true;
            require(std::memcmp(&value, &source[value.path_index], sizeof(value)) == 0);
            require(group.x * 64U >= value.width && (group.x - 1U) * 64U < value.width);
            require(group.y * 16U >= value.height && (group.y - 1U) * 16U < value.height);
        }
        work += std::uint64_t{group.x} * group.y * group.count;
        previous_end = static_cast<std::size_t>(group.offset + group.bytes);
    }
    require(std::all_of(seen.begin(), seen.end(), [](bool value) { return value; }));
    require(work < 14U * 45U * source.size() / 4U);
    require(group_single_path_dispatches({}).groups.empty());
    source.back().path_op_kind = 1U;
    bool rejected = false;
    try { (void)group_single_path_dispatches(source); }
    catch (const std::invalid_argument&) { rejected = true; }
    require(rejected);
    source.assign(65536U, original.front());
    const auto split = group_single_path_dispatches(source);
    require(split.groups.size() == 2U && split.groups[0].count == 65535U &&
        split.groups[1].count == 1U && split.groups[1].offset % 256U == 0U);
}

void compute_trace_is_opt_in_bounded_and_encoding_only() {
    using progpu::native::diagnostics::compute_trace;
    std::FILE* output = nullptr;
#if defined(_WIN32)
    require(tmpfile_s(&output) == 0);
#else
    output = std::tmpfile();
#endif
    require(output != nullptr);
    compute_trace disabled(false, output);
    require(!disabled.enabled());
    disabled.record(&disabled, 1U, 2U, 3U, "encoded", "glyph", 0U, 4U, 5U, 6U);
    require(std::ftell(output) == 0L);
    compute_trace missing_sink(true, nullptr);
    missing_sink.record(&missing_sink, 1U, 2U, 3U, "encoded", "glyph", 0U, 4U, 5U, 6U);

    compute_trace enabled(true, output);
    require(enabled.enabled());
    enabled.record(&enabled, 1U, 2U, 3U, "encoded", "glyph", 0U, 4U, 5U, 6U);
    enabled.record(&enabled, 1U, 2U, 3U, "encoded-indirect", "ordered_hit_query", 31U, 0U, 0U, 0U);
    enabled.record(&enabled, 1U, 2U, 4U, "submitted", "none", 0U, 0U, 0U, 0U);
    for (std::uint32_t index = 3U; index < compute_trace::event_limit + 20U; ++index) {
        enabled.record(&enabled, 1U, 2U, 4U, "encoded", "path_single", 0U, 7U, 8U, 9U);
    }
    require(std::fseek(output, 0L, SEEK_SET) == 0);
    std::array<char, 512U> line{};
    std::uint32_t count = 0U;
    while (std::fgets(line.data(), static_cast<int>(line.size()), output) != nullptr) {
        require(std::strstr(line.data(), "ProGPU native compute trace: engine=") != nullptr);
        require(std::strstr(line.data(), "completed") == nullptr);
        if (count == 0U) {
            require(std::strstr(line.data(), "scene=1, generation=2, submissions=3") != nullptr);
            require(std::strstr(line.data(), "event=encoded, pipeline=glyph, slot=0, groups=4/5/6") != nullptr);
        } else if (count == 1U) {
            require(std::strstr(line.data(), "event=encoded-indirect, pipeline=ordered_hit_query, slot=31, groups=0/0/0") != nullptr);
        } else if (count == 2U) {
            require(std::strstr(line.data(), "submissions=4, event=submitted, pipeline=none") != nullptr);
        } else if (count == compute_trace::event_limit) {
            require(std::strstr(line.data(), "truncated=1, limit=4096") != nullptr);
        }
        ++count;
    }
    require(count == compute_trace::event_limit + 1U);
    require(std::ferror(output) == 0);
    require(std::fclose(output) == 0);
}

void semantic_glyph_resource_identity_requires_exact_raster_bytes() {
    using namespace progpu::native::semantic;
    progpu_native_scene_glyph_outline outline{};
    outline.segment_count = 1U;
    outline.max_x = 10.0F;
    outline.max_y = 12.0F;
    outline.raster_scale = 1.0F;
    outline.subpixel_x = 0.25F;
    std::array<progpu_native_path_segment, 1U> segments{};
    auto copied_outline = outline;
    auto copied_segments = segments;
    const auto key = [](const auto& value, const auto& curves) {
        return glyph_resource_identity{0U,
            std::as_bytes(std::span(&value, 1U)),
            std::as_bytes(std::span(curves))};
    };
    const auto original = key(outline, segments);
    const auto copy = key(copied_outline, copied_segments);
    require(original == copy);
    require(glyph_resource_identity_hash{}(original) ==
        glyph_resource_identity_hash{}(copy));
    copied_outline.subpixel_x = 0.5F;
    require(!(original == copy));
    copied_outline = outline;
    copied_outline.raster_scale = 2.0F;
    require(!(original == copy));
    copied_outline = outline;
    copied_outline.max_x += 1.0F;
    require(!(original == copy));
    copied_outline = outline;
    copied_outline.segment_offset = 1U;
    require(!(original == copy));
    copied_outline = outline;
    auto changed_bytes = std::as_writable_bytes(std::span(copied_segments));
    changed_bytes.back() = std::byte{1U};
    require(!(original == copy));

    // A hash collision must never alias different coverage payloads. The keys
    // remain immutable while resident in the table, just as in scene replay.
    struct constant_hash {
        std::size_t operator()(const glyph_resource_identity&) const noexcept {
            return 0U;
        }
    };
    std::unordered_map<glyph_resource_identity, std::uint32_t, constant_hash> table;
    require(table.emplace(original, 7U).second);
    require(table.emplace(copy, 9U).second);
    require(!table.emplace(key(outline, segments), 11U).second);
    require(table.at(original) == 7U && table.at(copy) == 9U);
    auto different_flags = original;
    different_flags.flags = 1U;
    require(!(original == different_flags));
    auto shorter = original;
    shorter.segments = shorter.segments.first(shorter.segments.size() - 1U);
    require(!(original == shorter));
}

void glyph_raster_identity_uses_exact_selected_bytes_not_arena_offsets() {
    using namespace progpu::native;
    progpu_native_glyph_outline outline{0U, 1U, 0.0F, 0.0F, 10.0F, 12.0F, 1.0F, 0.25F};
    std::array<progpu_native_path_segment, 1U> segments{};
    const auto original = make_glyph_raster_identity(outline, segments);
    auto relocated = outline;
    relocated.segment_offset = 321U;
    auto copied_segments = segments;
    const auto copy = make_glyph_raster_identity(relocated, copied_segments);
    require(original == copy);
    require(glyph_raster_identity_hash{}(original) == glyph_raster_identity_hash{}(copy));
    for (std::size_t index = 0U; index < original.raster_bits.size(); ++index) {
        auto changed = original;
        changed.raster_bits[index] ^= 1U;
        require(!(original == changed));
    }
    auto changed_segments = segments;
    changed_segments[0].p2.x = 1.0F; // Even unused line control points remain exact identity.
    const auto changed = make_glyph_raster_identity(outline, changed_segments);
    require(!(original == changed));
    auto shorter = original;
    shorter.segments = shorter.segments.first(shorter.segments.size() - 1U);
    require(!(original == shorter));
    struct constant_hash {
        std::size_t operator()(const glyph_raster_identity&) const noexcept { return 0U; }
    };
    std::unordered_map<glyph_raster_identity, std::uint32_t, constant_hash> table;
    require(table.emplace(original, 3U).second);
    require(table.emplace(changed, 7U).second);
    require(!table.emplace(copy, 9U).second);
    require(table.at(original) == 3U && table.at(changed) == 7U);
}

void glyph_atlas_cache_keeps_tiles_across_rebuilds_and_restarts_when_full() {
    using namespace progpu::native;
    const std::uint32_t maximum = 64U;
    std::array<progpu_native_path_segment, 3U> segments{};
    segments[1].p1.x = 1.0F;
    segments[2].p1.x = 2.0F;
    const auto outline_of = [](std::size_t segment) {
        return progpu_native_glyph_outline{
            segment, 1U, 0.0F, 0.0F, 10.0F, 12.0F, 1.0F, 0.0F};
    };
    const auto identity_of = [&](std::size_t segment) {
        return make_hashed_glyph_raster_identity(make_glyph_raster_identity(
            outline_of(segment), std::span(segments).subspan(segment, 1U)));
    };

    // The first rebuild places two tiles; the row wraps before the atlas grows.
    glyph_atlas_cache cache;
    require(cache.empty() && cache.cursor().x == 2U && cache.cursor().y == 2U);
    auto cursor = cache.cursor();
    std::uint32_t required = 32U;
    std::uint32_t x = 0U;
    std::uint32_t y = 0U;
    const auto first = identity_of(0U);
    const auto second = identity_of(1U);
    require(place_glyph_atlas_tile(cursor, 20U, 20U, maximum, required, x, y));
    require(x == 2U && y == 2U && required == 32U);
    cache.insert(first.hash, first.identity, {x, y, 20U, 20U, -4.0F, -16.0F});
    require(place_glyph_atlas_tile(cursor, 20U, 20U, maximum, required, x, y));
    require(x == 2U && y == 24U && required == 64U);
    cache.insert(second.hash, second.identity, {x, y, 20U, 20U, -4.0F, -16.0F});
    cache.set_cursor(cursor);
    require(cache.size() == 2U);

    // A later rebuild finds both by their bytes (not by their arena offsets)
    // and places only the new outline, after the tiles the atlas keeps.
    auto moved_segments = segments;
    auto moved = outline_of(0U);
    moved.segment_offset = 77U;
    const auto first_again = make_hashed_glyph_raster_identity(
        make_glyph_raster_identity(moved, std::span(moved_segments).subspan(0U, 1U)));
    const auto* kept = cache.find(first_again.hash, first_again.identity);
    require(kept != nullptr && kept->atlas_x == 2U && kept->atlas_y == 2U &&
        kept->x_start == -4.0F && kept->y_start == -16.0F);
    kept = cache.find(second.hash, second.identity);
    require(kept != nullptr && kept->atlas_x == 2U && kept->atlas_y == 24U);
    const auto third = identity_of(2U);
    require(cache.find(third.hash, third.identity) == nullptr);
    // An equal hash is not an equal identity.
    require(cache.find(first.hash, third.identity) == nullptr);
    auto other_phase = outline_of(0U);
    other_phase.subpixel_x = 0.25F;
    const auto phased = make_hashed_glyph_raster_identity(
        make_glyph_raster_identity(other_phase, std::span(segments).subspan(0U, 1U)));
    require(cache.find(phased.hash, phased.identity) == nullptr);
    cursor = cache.cursor();
    required = 64U;
    require(place_glyph_atlas_tile(cursor, 20U, 20U, maximum, required, x, y));
    require(x == 24U && y == 24U && required == 64U);
    cache.insert(third.hash, third.identity, {x, y, 20U, 20U, -4.0F, -16.0F});
    cache.set_cursor(cursor);
    require(cache.find(first.hash, first.identity)->atlas_y == 2U);
    require(cache.find(second.hash, second.identity)->atlas_y == 24U);
    require(cache.size() == 3U);

    // The atlas at its largest size has no third row: the caller starts over.
    cursor = cache.cursor();
    require(!place_glyph_atlas_tile(cursor, 20U, 20U, maximum, required, x, y));
    cache.clear();
    require(cache.empty() && cache.find(first.hash, first.identity) == nullptr);
    cursor = cache.cursor();
    required = 64U;
    require(place_glyph_atlas_tile(cursor, 20U, 20U, maximum, required, x, y));
    require(x == 2U && y == 2U);
    // A tile larger than the largest atlas never fits.
    cursor = {};
    required = 32U;
    require(!place_glyph_atlas_tile(cursor, 20U, 61U, maximum, required, x, y));
}

void glyph_outline_registry_keeps_one_content_per_key() {
    using namespace progpu::native;
    const auto line = [](float x0, float y0, float x1, float y1) {
        return progpu_native_path_segment{
            {x0, y0}, {x1, y1}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    };
    const std::array segments{
        line(0.0F, 0.0F, 8.0F, 0.0F),
        line(8.0F, 0.0F, 8.0F, 10.0F),
        line(8.0F, 10.0F, 0.0F, 0.0F),
        line(0.0F, 0.0F, 6.0F, 0.0F),
        line(6.0F, 0.0F, 0.0F, 9.0F),
        line(0.0F, 9.0F, 0.0F, 0.0F)};
    const auto outline_of = [](std::uint64_t face, std::uint32_t glyph,
            std::uint32_t variant, std::uint64_t offset, float width, float height) {
        return progpu_native_registered_glyph_outline{
            {face, glyph, variant}, offset, 3U, 0.0F, 0.0F, width, height};
    };
    using result = glyph_outline_registry::result;

    glyph_outline_registry registry;
    require(registry.size() == 0U);
    require(registry.find({7U, 1U, 0U}) == 0U && registry.get(0U) == nullptr &&
        registry.get(1U) == nullptr);
    const std::array first{
        outline_of(7U, 1U, 0U, 0U, 8.0F, 10.0F),
        outline_of(7U, 2U, 0U, 3U, 6.0F, 9.0F)};
    require(registry.add(first, segments) == result::registered);
    require(registry.size() == 2U);
    const auto one = registry.find({7U, 1U, 0U});
    const auto two = registry.find({7U, 2U, 0U});
    require(one == 1U && two == 2U);
    const auto* entry = registry.get(two);
    require(entry != nullptr && entry->max_x == 6.0F && entry->max_y == 9.0F &&
        entry->segments.size() == 3U &&
        std::memcmp(entry->segments.data(), segments.data() + 3U,
            3U * sizeof(progpu_native_path_segment)) == 0);
    // The variant and the face are part of the key.
    require(registry.find({7U, 1U, 1U}) == 0U && registry.find({8U, 1U, 0U}) == 0U);

    // The same content under the same key is not registered a second time,
    // also when its segments sit at another place of another arena.
    const std::array moved_segments{
        segments[3], segments[4], segments[5], segments[0], segments[1], segments[2]};
    const std::array again{
        outline_of(7U, 2U, 0U, 0U, 6.0F, 9.0F),
        outline_of(7U, 1U, 0U, 3U, 8.0F, 10.0F)};
    require(registry.add(again, moved_segments) == result::registered);
    require(registry.size() == 2U && registry.find({7U, 1U, 0U}) == one &&
        registry.get(two) == entry);

    // Other content under a held key is refused, and nothing of that call is
    // registered: neither other segments, nor other bounds, nor a key that is
    // twice in one call with two contents.
    const std::array other_segments{
        outline_of(9U, 5U, 0U, 0U, 8.0F, 10.0F),
        outline_of(7U, 1U, 0U, 3U, 8.0F, 10.0F)};
    require(registry.add(other_segments, segments) == result::other_content);
    const std::array other_bounds{outline_of(7U, 1U, 0U, 0U, 8.0F, 11.0F)};
    require(registry.add(other_bounds, segments) == result::other_content);
    const std::array twice{
        outline_of(9U, 5U, 0U, 0U, 8.0F, 10.0F),
        outline_of(9U, 5U, 0U, 3U, 8.0F, 10.0F)};
    require(registry.add(twice, segments) == result::other_content);
    require(registry.size() == 2U && registry.find({9U, 5U, 0U}) == 0U);
    // The same key twice in one call with one content is one outline.
    const std::array twice_equal{
        outline_of(9U, 5U, 0U, 0U, 8.0F, 10.0F),
        outline_of(9U, 5U, 0U, 0U, 8.0F, 10.0F)};
    require(registry.add(twice_equal, segments) == result::registered);
    require(registry.size() == 3U && registry.find({9U, 5U, 0U}) == 3U);

    // An invalid outline refuses the whole call.
    for (unsigned variant = 0U; variant < 9U; ++variant) {
        std::array candidates{
            outline_of(11U, 1U, 0U, 0U, 8.0F, 10.0F),
            outline_of(11U, 2U, 0U, 3U, 6.0F, 9.0F)};
        auto candidate_segments = segments;
        auto& bad = candidates[1];
        switch (variant) {
            case 0U: bad.segment_count = 0U; break;
            case 1U: bad.segment_offset = 4U; break;
            case 2U: bad.segment_offset = 7U; break;
            case 3U: bad.max_x = bad.min_x; break;
            case 4U: bad.max_y = std::numeric_limits<float>::infinity(); break;
            case 5U: bad.min_x = std::numeric_limits<float>::quiet_NaN(); break;
            case 6U: candidate_segments[4].pad0 = 1U; break;
            case 7U: candidate_segments[4].kind = 77U; break;
            case 8U:
                candidate_segments[5].p1.x = std::numeric_limits<float>::quiet_NaN();
                break;
        }
        require(registry.add(candidates, candidate_segments) == result::invalid_outline);
        require(registry.size() == 3U && registry.find({11U, 1U, 0U}) == 0U);
    }

    // A released face is gone, its serials resolve to nothing and are not
    // given again, and its number is refused afterwards.
    registry.release_face(7U);
    require(registry.size() == 1U);
    require(registry.find({7U, 1U, 0U}) == 0U && registry.find({7U, 2U, 0U}) == 0U);
    require(registry.get(one) == nullptr && registry.get(two) == nullptr);
    require(registry.get(3U) != nullptr && registry.find({9U, 5U, 0U}) == 3U);
    require(registry.add(first, segments) == result::released_face);
    const std::array later{outline_of(12U, 1U, 0U, 0U, 8.0F, 10.0F)};
    require(registry.add(later, segments) == result::registered);
    require(registry.find({12U, 1U, 0U}) == 4U);
    // Releasing an unknown face only retires its number.
    registry.release_face(13U);
    const std::array retired{outline_of(13U, 1U, 0U, 0U, 8.0F, 10.0F)};
    require(registry.add(retired, segments) == result::released_face);
    require(registry.size() == 2U);
    // An empty call registers nothing and succeeds.
    require(registry.add({}, {}) == result::registered && registry.size() == 2U);
}

void glyph_atlas_cache_finds_registered_outlines_by_key() {
    using namespace progpu::native;
    glyph_atlas_cache cache;
    const glyph_atlas_key key{
        5U, std::bit_cast<std::uint32_t>(1.5F), std::bit_cast<std::uint32_t>(0.25F)};
    require(cache.find(key) == nullptr);
    cache.insert(key, {2U, 2U, 20U, 24U, -3.0F, -17.0F});
    require(!cache.empty() && cache.size() == 1U);
    const auto* tile = cache.find(key);
    require(tile != nullptr && tile->atlas_x == 2U && tile->height == 24U &&
        tile->x_start == -3.0F && tile->y_start == -17.0F);
    // The serial, the raster scale and the subpixel phase each select a tile.
    auto other = key;
    other.serial = 6U;
    require(cache.find(other) == nullptr);
    other = key;
    other.raster_scale_bits = std::bit_cast<std::uint32_t>(1.25F);
    require(cache.find(other) == nullptr);
    other = key;
    other.subpixel_bits = std::bit_cast<std::uint32_t>(0.5F);
    require(cache.find(other) == nullptr);
    cache.insert(other, {24U, 2U, 20U, 24U, -3.0F, -17.0F});
    require(cache.size() == 2U && cache.find(other)->atlas_x == 24U &&
        cache.find(key)->atlas_x == 2U);
    // Keyed tiles and tiles found by their bytes live in one atlas: a restart
    // forgets both.
    std::array<progpu_native_path_segment, 1U> segments{};
    const progpu_native_glyph_outline outline{0U, 1U, 0.0F, 0.0F, 10.0F, 12.0F, 1.0F, 0.0F};
    const auto inline_identity = make_hashed_glyph_raster_identity(
        make_glyph_raster_identity(outline, segments));
    cache.insert(inline_identity.hash, inline_identity.identity,
        {2U, 30U, 20U, 20U, -4.0F, -16.0F});
    require(cache.size() == 3U);
    cache.clear();
    require(cache.empty() && cache.find(key) == nullptr && cache.find(other) == nullptr &&
        cache.find(inline_identity.hash, inline_identity.identity) == nullptr);
}

void glyph_keys_are_validated_exactly() {
    using namespace progpu::native;
    const progpu_native_scene_glyph_key valid{{3U, 9U, 1U}, 1.25F, 0.5F};
    require(semantic::is_valid_glyph_key(valid));
    for (const float phase : {0.0F, 0.25F, 0.5F, 0.75F}) {
        auto key = valid;
        key.subpixel_x = phase;
        require(semantic::is_valid_glyph_key(key));
    }
    for (const float phase : {-0.0F, -0.25F, 0.1F, 1.0F,
            std::numeric_limits<float>::quiet_NaN()}) {
        auto key = valid;
        key.subpixel_x = phase;
        require(!semantic::is_valid_glyph_key(key));
    }
    for (const float scale : {0.0F, -1.0F,
            std::numeric_limits<float>::infinity(),
            std::numeric_limits<float>::quiet_NaN()}) {
        auto key = valid;
        key.raster_scale = scale;
        require(!semantic::is_valid_glyph_key(key));
    }
}

// The references a test holds, by handle, and the calls a replay made.
struct span_test_ops {
    static inline std::unordered_map<std::uintptr_t, int> references;
    static inline std::unordered_map<std::uintptr_t, int> bundle_releases;

    static void retain(
        progpu::native::span_commands::handle_kind,
        std::uintptr_t handle) noexcept {
        ++references[handle];
    }
    static void release(
        progpu::native::span_commands::handle_kind,
        std::uintptr_t handle) noexcept {
        --references[handle];
    }
    static void release_bundle(std::uintptr_t bundle) noexcept {
        ++bundle_releases[bundle];
    }
    static int held(std::uintptr_t handle) {
        const auto found = references.find(handle);
        return found == references.end() ? 0 : found->second;
    }
    static int released(std::uintptr_t bundle) {
        const auto found = bundle_releases.find(bundle);
        return found == bundle_releases.end() ? 0 : found->second;
    }
    static void reset() {
        references.clear();
        bundle_releases.clear();
    }
};

struct span_test_sink {
    using encoder_type = std::string*;

    static void set_pipeline(std::string* out, std::uintptr_t handle) {
        *out += "P" + std::to_string(handle) + " ";
    }
    static void set_bind_group(
        std::string* out, std::uint32_t slot, std::uintptr_t handle) {
        *out += "G" + std::to_string(slot) + ":" + std::to_string(handle) + " ";
    }
    static void set_vertex_buffer(
        std::string* out, std::uintptr_t handle, std::uint64_t size) {
        *out += "V" + std::to_string(handle) + "/" + std::to_string(size) + " ";
    }
    static void set_index_buffer(
        std::string* out, std::uintptr_t handle, std::uint64_t size) {
        *out += "I" + std::to_string(handle) + "/" + std::to_string(size) + " ";
    }
    static void draw(
        std::string* out,
        std::uint32_t vertex_count,
        std::uint32_t instance_count,
        std::uint32_t first_vertex,
        std::uint32_t first_instance) {
        *out += "D" + std::to_string(vertex_count) + "," +
            std::to_string(instance_count) + "," +
            std::to_string(first_vertex) + "," +
            std::to_string(first_instance) + " ";
    }
    static void draw_indexed(
        std::string* out,
        std::uint32_t index_count,
        std::uint32_t first_index,
        std::int32_t base_vertex) {
        *out += "X" + std::to_string(index_count) + "," +
            std::to_string(first_index) + "," +
            std::to_string(base_vertex) + " ";
    }
};

void span_command_lists_hold_one_reference_and_replay_exactly() {
    using namespace progpu::native::span_commands;
    using store_type = command_store<span_test_ops>;
    span_test_ops::reset();
    {
        store_type store;
        // Span one: two draws that share everything but the group of slot 1.
        store.set_pipeline(10U);
        store.set_bind_group(0U, 20U);
        store.set_bind_group(1U, 21U);
        store.set_vertex_buffer(30U, 4096U);
        store.set_index_buffer(31U, 512U);
        store.draw_indexed(6U, 0U, 0);
        store.set_pipeline(10U);
        store.set_bind_group(0U, 20U);
        store.set_bind_group(1U, 22U);
        store.set_vertex_buffer(30U, 4096U);
        store.set_index_buffer(31U, 512U);
        store.draw_indexed(6U, 6U, -4);
        const std::size_t first_count = store.size();
        // Span two: the same pipeline and groups, an instanced draw whose
        // counts use every bit.
        store.set_pipeline(10U);
        store.set_bind_group(0U, 20U);
        store.set_vertex_buffer(30U, 8192U);
        store.draw(4U, 0xFFFFFFFFU, 0x80000000U, 7U);
        require(!store.failed());
        // One reference for every handle, however often it is named.
        require(store.held_count() == 6U);
        for (std::uintptr_t handle : {10U, 20U, 21U, 22U, 30U, 31U}) {
            require(span_test_ops::held(handle) == 1);
        }

        // A replay into a pass with nothing set gives every command once and
        // leaves out what is set already.
        std::string out;
        replay_state state{};
        require(replay<span_test_sink>(
            &out, store.data(), first_count, state));
        require(out ==
            "P10 G0:20 G1:21 V30/4096 I31/512 X6,0,0 "
            "G1:22 X6,6,-4 ");
        // The next span goes on from the state of the pass. The buffer is the
        // same one with another size, so it is set again.
        out.clear();
        require(replay<span_test_sink>(
            &out,
            store.data() + first_count,
            store.size() - first_count,
            state));
        require(out == "V30/8192 D4,4294967295,2147483648,7 ");
        // After something else drew into the pass nothing is taken as set.
        out.clear();
        state.reset();
        require(replay<span_test_sink>(
            &out,
            store.data() + first_count,
            store.size() - first_count,
            state));
        require(out == "P10 G0:20 V30/8192 D4,4294967295,2147483648,7 ");

        // The handles of a list, each once and with its kind.
        std::vector<held_handle> handles;
        require(collect_handles(store.data(), first_count, handles));
        require(handles.size() == 6U);
        require(handles[0].kind == handle_kind::pipeline &&
            handles[0].handle == 10U);
        require(handles[2].kind == handle_kind::bind_group &&
            handles[2].handle == 21U);
        require(handles[3].kind == handle_kind::buffer &&
            handles[3].handle == 30U);

        // A list that was cut short, an unknown command and a slot out of
        // range are refused and nothing is called for them.
        out.clear();
        state.reset();
        require(!replay<span_test_sink>(
            &out, store.data(), first_count - 1U, state));
        const std::array<std::uint64_t, 2U> unknown{9U, 1U};
        require(!replay<span_test_sink>(
            &out, unknown.data(), unknown.size(), state));
        const std::array<std::uint64_t, 2U> bad_slot{
            op_set_bind_group | (4ULL << 8U), 1U};
        out.clear();
        require(!replay<span_test_sink>(
            &out, bad_slot.data(), bad_slot.size(), state));
        require(out.empty());

        // The words are the identity of a list: one changed handle or count
        // is another hash, and the seed keeps target formats apart.
        const auto hash = hash_words(1U, store.data(), first_count);
        require(hash == hash_words(1U, store.data(), first_count));
        require(hash != hash_words(2U, store.data(), first_count));
        require(first_count > 0U);
        std::vector<std::uint64_t> changed(
            store.data(), store.data() + first_count);
        changed[first_count - 1U] ^= 1U;
        require(hash != hash_words(1U, changed.data(), changed.size()));

        // A moved store takes the references with it.
        store_type moved = std::move(store);
        require(store.size() == 0U && store.held_count() == 0U);
        require(moved.held_count() == 6U);
        require(span_test_ops::held(30U) == 1);
        store_type assigned;
        assigned.set_pipeline(40U);
        require(span_test_ops::held(40U) == 1);
        assigned = std::move(moved);
        require(span_test_ops::held(40U) == 0);
        require(assigned.held_count() == 6U);
        require(span_test_ops::held(22U) == 1);
        assigned.clear();
        require(assigned.size() == 0U);
        for (std::uintptr_t handle : {10U, 20U, 21U, 22U, 30U, 31U}) {
            require(span_test_ops::held(handle) == 0);
        }

        // A null handle or a slot the pass does not have marks the store.
        store_type bad;
        bad.set_pipeline(0U);
        require(bad.failed());
        store_type bad_group;
        bad_group.set_bind_group(4U, 5U);
        require(bad_group.failed() && span_test_ops::held(5U) == 0);
        // The destructor releases what is still held.
        store_type last;
        last.set_vertex_buffer(50U, 16U);
        require(span_test_ops::held(50U) == 1);
    }
    require(span_test_ops::held(50U) == 0);
}

void mask_uniform_slots_keep_given_slots_until_the_frame_begins() {
    using namespace progpu::native::mask_slots;
    struct write {
        std::uint32_t page;
        std::uint32_t offset;
        std::uint32_t size;
        std::vector<std::byte> bytes;
    };
    const auto flushed = [](slot_table& table) {
        std::vector<write> writes;
        table.flush([&writes](
            std::uint32_t page, std::uint32_t offset,
            const std::byte* bytes, std::uint32_t size) {
            writes.push_back(
                {page, offset, size,
                    std::vector<std::byte>(bytes, bytes + size)});
        });
        return writes;
    };
    std::array<std::uint8_t, 96U> uniforms{};
    const auto fill = [&uniforms](std::uint8_t value) {
        uniforms.fill(value);
        return static_cast<const void*>(uniforms.data());
    };

    slot_table table;
    require(table.page_count() == 0U && table.slot_count() == 0U);
    require(!table.pending());
    require(flushed(table).empty());

    // Bytes that do not fit a slot, no bytes and a null pointer are refused
    // and no page is made for them.
    std::array<std::uint8_t, slot_stride + 1U> large{};
    require(table.take(large.data(), large.size()) == no_slot);
    require(table.take(uniforms.data(), 0U) == no_slot);
    require(table.take(nullptr, uniforms.size()) == no_slot);
    require(table.page_count() == 0U);

    // The lowest slot first; the first page appears with the first slot.
    require(table.take(fill(1U), uniforms.size()) == 0U);
    require(table.take(fill(2U), uniforms.size()) == 1U);
    require(table.take(fill(3U), uniforms.size()) == 2U);
    require(table.page_count() == 1U);
    require(table.slot_count() == slots_per_page);
    require(table.taken() == 3U && table.pending());
    require(page_of(2U) == 0U && offset_of(2U) == 2U * slot_stride);
    require(page_of(slots_per_page + 3U) == 1U);
    require(offset_of(slots_per_page + 3U) == 3U * slot_stride);

    // One write per page: the slots staged since the last one, each with
    // its bytes at its offset and zero behind them.
    auto writes = flushed(table);
    require(writes.size() == 1U);
    require(writes[0].page == 0U && writes[0].offset == 0U);
    require(writes[0].size == 3U * slot_stride);
    for (std::uint32_t slot = 0U; slot < 3U; ++slot) {
        const auto* bytes = writes[0].bytes.data() + slot * slot_stride;
        require(bytes[0] == std::byte(slot + 1U));
        require(bytes[uniforms.size() - 1U] == std::byte(slot + 1U));
        require(bytes[uniforms.size()] == std::byte(0U));
        require(bytes[slot_stride - 1U] == std::byte(0U));
    }
    require(!table.pending() && flushed(table).empty());

    // A slot given back stays out of use until the frame begins: commands
    // encoded with it must still find their bytes.
    table.give(1U);
    require(table.taken() == 2U);
    require(table.take(fill(4U), uniforms.size()) == 3U);
    writes = flushed(table);
    require(writes.size() == 1U);
    require(writes[0].offset == 3U * slot_stride);
    require(writes[0].size == slot_stride);
    require(writes[0].bytes[0] == std::byte(4U));

    // A second give, a slot that was never taken and a slot out of range do
    // no harm.
    table.give(1U);
    table.give(200U);
    table.give(no_slot);
    table.give(slots_per_page * 9U);
    require(table.taken() == 3U);

    table.recycle();
    require(table.take(fill(5U), uniforms.size()) == 1U);
    require(table.take(fill(6U), uniforms.size()) == 4U);
    writes = flushed(table);
    require(writes.size() == 1U);
    // The range runs from the lowest to the highest staged slot; what lies
    // between keeps the bytes it had.
    require(writes[0].offset == slot_stride);
    require(writes[0].size == 4U * slot_stride);
    require(writes[0].bytes[0] == std::byte(5U));
    require(writes[0].bytes[slot_stride] == std::byte(3U));
    require(writes[0].bytes[2U * slot_stride] == std::byte(4U));
    require(writes[0].bytes[3U * slot_stride] == std::byte(6U));

    // Slots given back in any order come out lowest first after recycle.
    table.give(4U);
    table.give(0U);
    table.give(2U);
    table.recycle();
    require(table.take(fill(7U), uniforms.size()) == 0U);
    require(table.take(fill(8U), uniforms.size()) == 2U);
    require(table.take(fill(9U), uniforms.size()) == 4U);
    require(table.take(fill(10U), uniforms.size()) == 5U);
    require(flushed(table).size() == 1U);

    // A full page begins the next one; each page is written by itself.
    for (std::uint32_t slot = 6U; slot < slots_per_page; ++slot) {
        require(table.take(fill(11U), uniforms.size()) == slot);
    }
    require(table.page_count() == 1U);
    require(table.take(fill(12U), uniforms.size()) == slots_per_page);
    require(table.take(fill(13U), uniforms.size()) == slots_per_page + 1U);
    require(table.page_count() == 2U);
    require(table.slot_count() == 2U * slots_per_page);
    require(table.taken() == slots_per_page + 2U);
    writes = flushed(table);
    require(writes.size() == 2U);
    require(writes[0].page == 0U && writes[0].offset == 6U * slot_stride);
    require(writes[0].size == page_bytes - 6U * slot_stride);
    require(writes[1].page == 1U && writes[1].offset == 0U);
    require(writes[1].size == 2U * slot_stride);
    require(writes[1].bytes[0] == std::byte(12U));
    require(writes[1].bytes[slot_stride] == std::byte(13U));

    // With every slot given back and recycled the table hands out the
    // first page again and keeps both pages.
    for (std::uint32_t slot = 0U; slot < slots_per_page + 2U; ++slot) {
        table.give(slot);
    }
    require(table.taken() == 0U);
    table.recycle();
    require(table.take(fill(14U), uniforms.size()) == 0U);
    require(table.page_count() == 2U);

    table.clear();
    require(table.page_count() == 0U && table.slot_count() == 0U);
    require(table.taken() == 0U && !table.pending());
    require(table.take(fill(15U), uniforms.size()) == 0U);
}

void kept_span_bundles_follow_the_content_of_their_lists() {
    using namespace progpu::native::span_commands;
    using store_type = command_store<span_test_ops>;
    using cache_type = kept_bundle_cache<span_test_ops>;
    span_test_ops::reset();
    constexpr std::uint32_t format = 23U;
    const auto record = [](store_type& store, std::uintptr_t group) {
        const std::size_t begin = store.size();
        store.set_pipeline(10U);
        store.set_bind_group(0U, group);
        store.set_vertex_buffer(30U, 64U);
        store.draw(4U, 1U, 0U, 0U);
        return begin;
    };
    {
        cache_type cache;
        // What the engine does with the list of a span in one compile.
        // Returns the bundle the span draws by, zero when it is replayed.
        std::uintptr_t next_bundle = 1000U;
        std::uint32_t made = 0U;
        const auto compile_span = [&](const store_type& store,
                std::size_t begin, std::size_t count,
                std::uint32_t list_format) -> std::uintptr_t {
            const auto* words = store.data() + begin;
            const auto hash = hash_words(list_format, words, count);
            if (const auto kept = cache.find(hash, list_format, words, count);
                kept != 0U) {
                return kept;
            }
            if (cache.met_before(hash)) {
                const auto bundle = next_bundle++;
                ++made;
                require(cache.insert(hash, list_format, words, count, bundle));
                return bundle;
            }
            cache.note(hash);
            return 0U;
        };

        // Compile 1: both lists are new and are replayed directly.
        store_type first;
        cache.begin_compile();
        const auto a1 = record(first, 20U);
        const auto b1 = record(first, 21U);
        const auto length = b1 - a1;
        require(compile_span(first, a1, length, format) == 0U);
        require(compile_span(first, b1, length, format) == 0U);
        cache.end_compile();
        require(cache.size() == 0U && made == 0U);

        // Compile 2: the same lists again, so each becomes a bundle. The
        // entry holds a reference of its own on every handle.
        store_type second;
        cache.begin_compile();
        const auto a2 = record(second, 20U);
        const auto b2 = record(second, 21U);
        const auto bundle_a = compile_span(second, a2, length, format);
        const auto bundle_b = compile_span(second, b2, length, format);
        cache.end_compile();
        require(bundle_a == 1000U && bundle_b == 1001U && made == 2U);
        require(cache.size() == 2U);
        first.clear();
        require(span_test_ops::held(20U) == 2);
        require(span_test_ops::held(21U) == 2);
        require(span_test_ops::held(10U) == 3);

        // Compile 3: one list changed. The other is found by its content and
        // nothing is made; the changed one is replayed directly, and the
        // bundle nobody asked for is released with its references.
        store_type third;
        cache.begin_compile();
        const auto a3 = record(third, 20U);
        const auto c3 = record(third, 22U);
        require(compile_span(third, a3, length, format) == bundle_a);
        require(compile_span(third, c3, length, format) == 0U);
        cache.end_compile();
        second.clear();
        require(made == 2U && cache.size() == 1U);
        require(span_test_ops::released(bundle_b) == 1);
        require(span_test_ops::released(bundle_a) == 0);
        require(span_test_ops::held(21U) == 0);
        require(span_test_ops::held(20U) == 2);

        // Compile 4: the changed list repeats and becomes a bundle now. The
        // same words for another target format are another list.
        store_type fourth;
        cache.begin_compile();
        const auto a4 = record(fourth, 20U);
        const auto c4 = record(fourth, 22U);
        require(compile_span(fourth, a4, length, format + 1U) == 0U);
        require(compile_span(fourth, a4, length, format) == bundle_a);
        const auto bundle_c = compile_span(fourth, c4, length, format);
        cache.end_compile();
        third.clear();
        require(bundle_c == 1002U && made == 3U && cache.size() == 2U);

        // A list that was not met in the compile just before starts again:
        // being met twice with a compile between does not make a bundle.
        store_type fifth;
        cache.begin_compile();
        const auto d5 = record(fifth, 23U);
        require(compile_span(fifth, d5, length, format) == 0U);
        cache.end_compile();
        require(cache.size() == 0U);
        require(span_test_ops::released(bundle_a) == 1);
        require(span_test_ops::released(bundle_c) == 1);
        store_type sixth;
        cache.begin_compile();
        const auto a6 = record(sixth, 20U);
        require(compile_span(sixth, a6, length, format) == 0U);
        cache.end_compile();
        store_type seventh;
        cache.begin_compile();
        const auto d7 = record(seventh, 23U);
        require(compile_span(seventh, d7, length, format) == 0U);
        const auto a7 = record(seventh, 20U);
        const auto bundle_a7 = compile_span(seventh, a7, length, format);
        require(bundle_a7 == 1003U);
        cache.end_compile();
        require(cache.size() == 1U);

        // A compile that fails ends without end_compile: what is kept stays
        // until a compile that completes does not ask for it.
        cache.begin_compile();
        cache.begin_compile();
        store_type eighth;
        const auto a8 = record(eighth, 20U);
        require(compile_span(eighth, a8, length, format) == bundle_a7);
        cache.end_compile();
        require(cache.size() == 1U);
        require(span_test_ops::released(bundle_a7) == 0);

        // A list that is not well formed is not kept and its bundle stays
        // with the caller.
        const std::array<std::uint64_t, 2U> unknown{9U, 1U};
        require(!cache.insert(5U, format, unknown.data(), unknown.size(), 77U));
        require(span_test_ops::released(77U) == 0);
        fourth.clear();
        fifth.clear();
        sixth.clear();
        seventh.clear();
        eighth.clear();
        require(span_test_ops::held(20U) == 1);
        // The cache releases what it holds when it goes.
    }
    require(span_test_ops::released(1003U) == 1);
    require(span_test_ops::held(20U) == 0);
    require(span_test_ops::held(10U) == 0);
    require(span_test_ops::held(30U) == 0);
}

void content_hash_reads_words_and_keeps_ranges_apart() {
    using namespace progpu::native;
    constexpr std::uint64_t seed = 1469598103934665603ULL;
    std::array<std::uint8_t, 45U> bytes{};
    for (std::size_t index = 0U; index < bytes.size(); ++index) {
        bytes[index] = static_cast<std::uint8_t>(index * 37U + 11U);
    }
    const auto whole = append_content_hash64(seed, bytes.data(), bytes.size());
    require(whole == append_content_hash64(seed, bytes.data(), bytes.size()));
    // An empty range leaves the value as it is.
    require(append_content_hash64(seed, bytes.data(), 0U) == seed);
    // A range split at a multiple of eight bytes gives the value of the range;
    // the reads do not depend on the alignment of the bytes.
    for (const std::size_t split : {8U, 16U, 40U}) {
        const auto head = append_content_hash64(seed, bytes.data(), split);
        require(append_content_hash64(
            head, bytes.data() + split, bytes.size() - split) == whole);
    }
    std::array<std::uint8_t, 46U> shifted{};
    std::memcpy(shifted.data() + 1U, bytes.data(), bytes.size());
    require(append_content_hash64(seed, shifted.data() + 1U, bytes.size()) == whole);
    // Every byte and the length take part, also in the tail.
    for (std::size_t index = 0U; index < bytes.size(); ++index) {
        auto changed = bytes;
        changed[index] ^= 0x80U;
        require(append_content_hash64(seed, changed.data(), changed.size()) != whole);
    }
    for (std::size_t size = 0U; size < bytes.size(); ++size) {
        require(append_content_hash64(seed, bytes.data(), size) != whole);
    }
    // A short tail is not the same bytes followed by zeros.
    std::array<std::uint8_t, 16U> zeros{};
    zeros[0] = 1U;
    std::uint64_t previous = append_content_hash64(seed, zeros.data(), 1U);
    for (std::size_t size = 2U; size <= zeros.size(); ++size) {
        const auto next = append_content_hash64(seed, zeros.data(), size);
        require(next != previous);
        previous = next;
    }
    require(append_content_hash64(seed, zeros.data(), 9U) !=
        append_content_hash64(seed, zeros.data(), 8U));
    // The seed takes part.
    require(append_content_hash64(seed + 1U, bytes.data(), bytes.size()) != whole);
}

void native_texture_copy_staging_uses_portable_d3d12_alignment() {
    using progpu::native::align_up;
    using progpu::native::align_up_u64;
    using progpu::native::path_maximum_sample_count;
    using progpu::native::path_sample_mask_word_count;
    using progpu::native::webgpu_copy_offset_alignment;
    using progpu::native::webgpu_copy_row_alignment;

    require(webgpu_copy_row_alignment == 256U);
    require(webgpu_copy_offset_alignment == 512U);
    require(webgpu_copy_offset_alignment % webgpu_copy_row_alignment == 0U);
    require(path_maximum_sample_count == 64U);
    require(path_sample_mask_word_count == 2U);

    constexpr std::uint32_t width = 57U;
    constexpr std::uint32_t height = 19U;
    constexpr std::uint32_t leaf_count = 3U;
    const std::uint64_t row_bytes = align_up(
        width,
        webgpu_copy_row_alignment);
    const std::uint64_t first_output_offset = align_up_u64(
        0U,
        webgpu_copy_offset_alignment);
    const std::uint64_t first_output_end =
        first_output_offset + row_bytes * height;
    const std::uint64_t signed_source_offset = align_up_u64(
        first_output_end,
        webgpu_copy_row_alignment);
    const std::uint64_t signed_leaf_bytes =
        static_cast<std::uint64_t>(width) * height *
        path_maximum_sample_count * sizeof(std::uint32_t);
    const std::uint64_t signed_result_offset =
        signed_source_offset + signed_leaf_bytes * leaf_count;
    const std::uint64_t signed_result_bytes =
        static_cast<std::uint64_t>(width) * height *
        path_sample_mask_word_count * sizeof(std::uint32_t);
    const std::uint64_t next_output_offset = align_up_u64(
        signed_result_offset + signed_result_bytes,
        webgpu_copy_offset_alignment);

    require(row_bytes % webgpu_copy_row_alignment == 0U);
    require(first_output_offset % webgpu_copy_offset_alignment == 0U);
    require(signed_source_offset >= first_output_end);
    require(signed_result_offset ==
        signed_source_offset + signed_leaf_bytes * leaf_count);
    require(next_output_offset >= signed_result_offset + signed_result_bytes);
    require(next_output_offset % webgpu_copy_offset_alignment == 0U);
}

void translated_boolean_programs_split_into_independent_gpu_records() {
    progpu_native_scene_path_fill path{};
    path.boolean_node_count = 3U;
    std::array<progpu_native_scene_path_boolean_node, 3U> nodes{};
    nodes[0U] = {
        2U, 4U, 1.0F, 2.0F, 9.0F, 10.0F,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U};
    nodes[1U] = {
        6U, 4U, 2.0F, 3.0F, 10.0F, 11.0F,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U};
    nodes[2U].kind = PROGPU_NATIVE_PATH_BOOLEAN_XOR;

    std::vector<progpu::native::gpu_path_record> records;
    const auto program = progpu::native::path_boolean::append_gpu_records(
        path,
        nodes.data(),
        records);
    require(program.split_leaf_count == 2U);
    require(program.path_record_index == 0U);
    require(program.program_index == 2U);
    require(program.operation_kind != 0U);
    require(records.size() == 5U);
    require(records[0U].start_segment == 2U);
    require(records[1U].start_segment == 6U);

    path.boolean_node_count = 5U;
    std::array<progpu_native_scene_path_boolean_node, 5U> ternary_nodes{};
    ternary_nodes[0U] = nodes[0U];
    ternary_nodes[1U] = nodes[1U];
    ternary_nodes[2U] = nodes[2U];
    ternary_nodes[3U] = {
        10U, 4U, 3.0F, 4.0F, 11.0F, 12.0F,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U};
    ternary_nodes[4U].kind = PROGPU_NATIVE_PATH_BOOLEAN_XOR;
    records.clear();
    const auto ternary_program =
        progpu::native::path_boolean::append_gpu_records(
            path,
            ternary_nodes.data(),
            records);
    require(ternary_program.split_leaf_count == 3U);
    require(ternary_program.path_record_index == 0U);
    require(ternary_program.program_index == 3U);
    require(ternary_program.operation_kind != 0U);
    require(records.size() == 8U);
    require(records[0U].start_segment == 2U);
    require(records[1U].start_segment == 6U);
    require(records[2U].start_segment == 10U);

    path.boolean_node_count = 7U;
    std::array<progpu_native_scene_path_boolean_node, 7U> quaternary_nodes{};
    std::copy(
        ternary_nodes.begin(),
        ternary_nodes.end(),
        quaternary_nodes.begin());
    quaternary_nodes[5U] = {
        14U, 4U, 4.0F, 5.0F, 12.0F, 13.0F,
        PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
        PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U};
    quaternary_nodes[6U].kind = PROGPU_NATIVE_PATH_BOOLEAN_XOR;
    records.clear();
    const auto quaternary_program =
        progpu::native::path_boolean::append_gpu_records(
            path,
            quaternary_nodes.data(),
            records);
    require(quaternary_program.split_leaf_count == 4U);
    require(records.size() == 11U);
    require(records[3U].start_segment == 14U);

    quaternary_nodes[6U].kind = PROGPU_NATIVE_PATH_BOOLEAN_UNION;
    std::array<progpu_native_path_segment, 18U> translated_segments{};
    const auto set_rectangle = [&translated_segments](
        std::size_t offset,
        float left,
        float top) {
        const std::array<progpu_native_point, 4U> points{{
            {left, top},
            {left + 8.0F, top},
            {left + 8.0F, top + 8.0F},
            {left, top + 8.0F}}};
        for (std::size_t index = 0U; index < points.size(); ++index) {
            auto& segment = translated_segments[offset + index];
            segment.p0 = points[index];
            segment.p1 = points[(index + 1U) % points.size()];
            segment.kind = PROGPU_NATIVE_PATH_SEGMENT_LINE;
        }
    };
    set_rectangle(2U, 1.0F, 2.0F);
    set_rectangle(6U, 2.0F, 3.0F);
    set_rectangle(10U, 3.0F, 4.0F);
    set_rectangle(14U, 4.0F, 5.0F);
    records.clear();
    const auto mixed_program =
        progpu::native::path_boolean::append_gpu_records(
            path,
            quaternary_nodes.data(),
            records,
            translated_segments);
    require(mixed_program.split_leaf_count == 4U);
    require(mixed_program.operation_kind != 0U);
    require(records.size() == 11U);

    auto non_equivalent_segments = translated_segments;
    non_equivalent_segments[6U].p1.x += 0.25F;
    non_equivalent_segments[10U].p1.x += 0.5F;
    non_equivalent_segments[14U].p1.x += 0.75F;
    records.clear();
    const auto ordinary_mixed_program =
        progpu::native::path_boolean::append_gpu_records(
            path,
            quaternary_nodes.data(),
            records,
            non_equivalent_segments);
    require(ordinary_mixed_program.split_leaf_count == 0U);
    require(ordinary_mixed_program.operation_kind != 0U);
    require(records.size() == 11U);

    std::vector<progpu_native_scene_path_boolean_node> maximum_nodes;
    maximum_nodes.reserve(63U);
    for (std::uint32_t leaf_index = 0U; leaf_index < 32U; ++leaf_index) {
        maximum_nodes.push_back({
            leaf_index * 4U,
            4U,
            static_cast<float>(leaf_index),
            0.0F,
            static_cast<float>(leaf_index + 8U),
            8.0F,
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF,
            0U,
            0U});
        if (leaf_index != 0U) {
            progpu_native_scene_path_boolean_node operation{};
            operation.kind = PROGPU_NATIVE_PATH_BOOLEAN_XOR;
            maximum_nodes.push_back(operation);
        }
    }
    path.boolean_node_count = maximum_nodes.size();
    records.clear();
    const auto maximum_program =
        progpu::native::path_boolean::append_gpu_records(
            path,
            maximum_nodes.data(),
            records);
    require(maximum_program.split_leaf_count == 32U);
    require(records.size() == 95U);
    require(records[31U].start_segment == 124U);

    path.segment_offset = 0U;
    path.segment_count = 12U;
    path.boolean_node_offset = 0U;
    path.boolean_node_count = 6U;
    path.fill_rule = PROGPU_NATIVE_FILL_RULE_NON_ZERO;
    std::array<progpu_native_scene_path_boolean_node, 6U> winding_nodes{};
    winding_nodes[0U] = {
        0U, 4U, 0.0F, 0.0F, 8.0F, 8.0F,
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U};
    winding_nodes[1U] = {
        4U, 4U, 1.0F, 0.0F, 9.0F, 8.0F,
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U};
    winding_nodes[2U].kind = PROGPU_NATIVE_PATH_BOOLEAN_UNION;
    winding_nodes[3U].kind = PROGPU_NATIVE_PATH_BOOLEAN_WINDING_NEGATE;
    winding_nodes[4U] = {
        8U, 4U, 0.0F, 0.0F, 8.0F, 8.0F,
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        PROGPU_NATIVE_PATH_BOOLEAN_WINDING_LEAF, 0U, 0U};
    winding_nodes[5U].kind = PROGPU_NATIVE_PATH_BOOLEAN_WINDING_ADD;
    require(progpu::native::path_boolean::validate(
        path,
        winding_nodes.data(),
        winding_nodes.size()));
    records.clear();
    const auto winding_program =
        progpu::native::path_boolean::append_gpu_records(
            path,
            winding_nodes.data(),
            records,
            translated_segments);
    require(winding_program.split_leaf_count == 3U);
    require((winding_program.operation_kind &
        progpu::native::path_boolean::gpu_program_flag) != 0U);
    require((winding_program.operation_kind &
        progpu::native::path_boolean::gpu_signed_winding_program_flag) != 0U);
    require(records.size() == 9U);
    require(records[0U].pad1 == 0U);
    require(records[1U].pad1 == 0U);
    require(records[2U].pad1 == 1U);
    require(records[7U].start_segment ==
        (progpu::native::path_boolean::gpu_winding_leaf_token_flag | 2U));

    path.fill_rule = PROGPU_NATIVE_FILL_RULE_EVEN_ODD;
    require(!progpu::native::path_boolean::validate(
        path,
        winding_nodes.data(),
        winding_nodes.size()));
    path.fill_rule = PROGPU_NATIVE_FILL_RULE_NON_ZERO;
    winding_nodes[4U].fill_rule = PROGPU_NATIVE_FILL_RULE_EVEN_ODD;
    require(!progpu::native::path_boolean::validate(
        path,
        winding_nodes.data(),
        winding_nodes.size()));
}

void clipped_miter_join_uses_the_wpf_three_triangle_wedge() {
    std::array<progpu::native::stroke_triangle, 8U> triangles{};
    const std::size_t count = progpu::native::create_join_triangles(
        triangles,
        PROGPU_NATIVE_STROKE_JOIN_MITER,
        8.0F,
        1.0F,
        {25.0F, 15.0F},
        {30.0F, 7.5F},
        {7.5F, 15.0F},
        true);
    require(count == 3U);
    require(progpu::native::is_finite(triangles[0U].p2));
    require(progpu::native::is_finite(triangles[1U].p1));
    require(progpu::native::is_finite(triangles[1U].p2));
    require(progpu::native::is_finite(triangles[2U].p1));

    const std::size_t standard_count =
        progpu::native::create_join_triangles(
            triangles,
            PROGPU_NATIVE_STROKE_JOIN_MITER,
            8.0F,
            1.0F,
            {25.0F, 15.0F},
            {30.0F, 7.5F},
            {7.5F, 15.0F});
    require(standard_count == 1U);
}

void reversal_joins_match_wpf_collapsed_contours() {
    std::array<progpu::native::stroke_triangle, 8U> triangles{};
    const std::size_t square_count =
        progpu::native::create_join_triangles(
            triangles,
            PROGPU_NATIVE_STROKE_JOIN_BEVEL,
            2.0F,
            1.0F,
            {0.0F, 0.0F},
            {0.0F, -1.0F},
            {0.0F, 1.0F},
            true);
    require(square_count == 3U);
    require(triangles[0U].p1.x == 1.0F);
    require(triangles[0U].p2.x == 1.0F);
    require(triangles[0U].p2.y == -1.0F);
    require(triangles[1U].p2.x == -1.0F);
    require(triangles[1U].p2.y == -1.0F);
    require(triangles[2U].p2.x == -1.0F);

    const std::size_t round_count =
        progpu::native::create_join_triangles(
            triangles,
            PROGPU_NATIVE_STROKE_JOIN_ROUND,
            2.0F,
            1.0F,
            {0.0F, 0.0F},
            {0.0F, -1.0F},
            {0.0F, 1.0F},
            true);
    require(round_count == 8U);
    require(triangles[0U].p1.x == 1.0F);
    require(std::abs(triangles[3U].p2.x) < 0.000001F);
    require(std::abs(triangles[3U].p2.y + 1.0F) < 0.000001F);
    require(std::abs(triangles[7U].p2.x + 1.0F) < 0.000001F);
}

void native_webgpu_scopes_share_one_process_lock() {
    using namespace std::chrono_literals;
    using progpu::native::webgpu::process_render_scope;

    // Native renderer operations nest helpers under one outer dispatch scope.
    // The synchronization primitive must therefore be recursive.
    {
        process_render_scope outer;
        process_render_scope nested;
    }

    std::promise<void> first_entered;
    std::promise<void> release_first;
    std::promise<void> second_entered;
    auto first_entered_future = first_entered.get_future();
    auto release_first_future = release_first.get_future();
    auto second_entered_future = second_entered.get_future();

    std::thread first([&] {
        process_render_scope scope;
        first_entered.set_value();
        release_first_future.wait();
    });
    first_entered_future.wait();

    std::thread second([&] {
        process_render_scope scope;
        second_entered.set_value();
    });

    require(second_entered_future.wait_for(50ms) ==
        std::future_status::timeout);
    release_first.set_value();
    require(second_entered_future.wait_for(1s) ==
        std::future_status::ready);
    first.join();
    second.join();
}

void native_queue_wait_observes_completion_without_timed_poll() {
    using progpu::native::webgpu::poll_queue_completion;
    unsigned polls = 0U;
    unsigned pauses = 0U;
    const auto pending = [&]() noexcept { ++polls; return false; };
    const auto pause = [&]() noexcept { ++pauses; };
    require(!poll_queue_completion(false, pending, pause));
    require(polls == 1U && pauses == 0U);
    polls = 0U;
    const auto complete_later = [&]() noexcept { return ++polls == 8U; };
    require(poll_queue_completion(true, complete_later, pause));
    require(polls == 8U && pauses == 7U);
    polls = pauses = 0U;
    const auto complete = [&]() noexcept { ++polls; return true; };
    require(poll_queue_completion(true, complete, pause));
    require(polls == 1U && pauses == 0U);
    require(poll_queue_completion(false, complete, pause));
    require(polls == 2U && pauses == 0U);
}

void native_submission_retirement_is_periodic_and_bounded() {
    using progpu::native::webgpu::submission_retirement_action;
    using progpu::native::webgpu::submission_retirement_tracker;

    submission_retirement_tracker tracker;
    for (std::uint64_t submission = 1U; submission < 64U; ++submission) {
        const auto action = tracker.on_submission(submission);
        require(action == (submission % 8U == 0U
            ? submission_retirement_action::poll
            : submission_retirement_action::none));
    }
    require(tracker.on_submission(64U) ==
        submission_retirement_action::wait);
    require(tracker.polled_count() == 64U);
    require(tracker.retired_count() == 0U);

    tracker.observe_latest_completion(64U);
    require(tracker.retired_count() == 64U);
    for (std::uint64_t submission = 65U; submission < 72U; ++submission) {
        require(tracker.on_submission(submission) ==
            submission_retirement_action::none);
    }
    require(tracker.on_submission(72U) ==
        submission_retirement_action::poll);
    tracker.observe_latest_completion(72U);
    require(tracker.retired_count() == 72U);
}

void native_temporary_resources_follow_completed_submissions() {
    struct tracked_resource {
        std::uint32_t* released = nullptr;
        ~tracked_resource() { if (released != nullptr) ++*released; }
    };
    progpu::native::submission_resource_retention<tracked_resource> queue;
    std::uint32_t released = 0U;
    auto& active = queue.begin();
    active.resources.released = &released;
    std::size_t visited = 0U;
    queue.visit_resources([&](const auto& resource) {
        require(resource.released == &released);
        ++visited;
    });
    require(visited == 1U && released == 0U);
    queue.retire(8U);
    require(released == 0U && queue.size() == 1U);
    // Borrowed encoders require the following submission, not the previously
    // completed one. Active split-pass recording must also survive a drain.
    queue.seal(active, 9U);
    queue.retire(8U);
    require(released == 0U);
    auto& failed = queue.begin();
    failed.resources.released = &released;
    queue.cancel(failed);
    require(released == 1U && queue.size() == 1U);
    queue.retire(9U);
    require(released == 2U && queue.size() == 0U);

    auto& later = queue.begin();
    later.resources.released = &released;
    queue.seal(later, 11U);
    auto& earlier = queue.begin();
    earlier.resources.released = &released;
    queue.seal(earlier, 10U);
    queue.retire(10U);
    require(released == 3U && queue.size() == 1U);
    queue.retire(11U);
    require(released == 4U && queue.size() == 0U);
    for (std::uint64_t index = 1U; index <= 128U; ++index) {
        auto& batch = queue.begin();
        batch.resources.released = &released;
        queue.seal(batch, index);
        if (index % 8U == 0U) queue.retire(index);
        require(queue.size() < 8U);
    }
    require(released == 132U && queue.size() == 0U);
}

void native_buffer_growth_respects_the_portable_device_limit() {
    using progpu::native::try_calculate_buffer_capacity;
    constexpr std::uint64_t maximum = 256U;
    std::uint64_t capacity = 0U;

    require(try_calculate_buffer_capacity(64U, 129U, 16U, maximum, capacity));
    require(capacity == 256U);
    require(try_calculate_buffer_capacity(0U, 1U, 0U, maximum, capacity));
    require(capacity == 1U);
    require(!try_calculate_buffer_capacity(
        64U, maximum + 1U, 16U, maximum, capacity));
    require(!try_calculate_buffer_capacity(
        maximum + 1U, maximum, 16U, maximum, capacity));
}

void semantic_contiguous_draws_merge_without_reordering() {
    const auto vertex_stride =
        sizeof(progpu::native::vector_vertex);
    const auto index_stride = sizeof(std::uint32_t);
    semantic_analytic_draw analytic{
        0U,
        0U,
        4U,
        6U};
    require(try_merge_semantic_analytic_draw(
        analytic,
        semantic_analytic_draw{
            4U * vertex_stride,
            6U * index_stride,
            8U,
            12U}));
    require(analytic.vertex_count == 12U && analytic.index_count == 18U);
    const auto retained_analytic = analytic;
    require(!try_merge_semantic_analytic_draw(
        analytic,
        semantic_analytic_draw{
            13U * vertex_stride,
            18U * index_stride,
            4U,
            6U}));
    require(analytic.vertex_count == retained_analytic.vertex_count &&
        analytic.index_count == retained_analytic.index_count);

    semantic_path_draw path{4U, 6U};
    require(try_merge_semantic_path_draw(path, {10U, 9U}));
    require(path.first_index == 4U && path.index_count == 15U);
    require(!try_merge_semantic_path_draw(path, {20U, 3U}));

    semantic_glyph_draw glyph{7U, 3U};
    require(try_merge_semantic_glyph_draw(glyph, {10U, 5U}));
    require(glyph.first_instance == 7U && glyph.instance_count == 8U);
    require(!try_merge_semantic_glyph_draw(glyph, {16U, 1U}));

    semantic_glyph_draw overflow{
        0U,
        std::numeric_limits<std::uint32_t>::max()};
    require(!try_merge_semantic_glyph_draw(overflow, {0U, 1U}));
    semantic_glyph_draw painted{7U, 3U, 4U};
    require(try_merge_semantic_glyph_draw(painted, {10U, 2U, 4U}));
    const auto retained_painted = painted;
    require(!try_merge_semantic_glyph_draw(painted, {12U, 1U, 5U}));
    require(!try_merge_semantic_glyph_draw(painted, {12U, 1U}));
    require(painted == retained_painted);
}

progpu_native_group_effect effect(std::uint32_t kind) noexcept {
    progpu_native_group_effect result{};
    result.struct_size = sizeof(result);
    result.kind = kind;
    result.revision = 1U;
    result.sigma_x = 1.0F;
    result.sigma_y = 1.0F;
    return result;
}

void effect_plan_uses_three_bounded_intermediates() {
    const std::array effects{
        effect(PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR),
        effect(PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW),
        effect(PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR)};
    const auto plan = progpu::native::effects::create_chain_plan(
        effects.data(),
        static_cast<std::uint32_t>(effects.size()));

    require(plan[0].source == -1);
    require(plan[0].horizontal == 0U);
    require(plan[0].vertical == 1U);
    require(plan[0].output == 1U);
    require(plan[1].source == 1);
    require(plan[1].horizontal == 0U);
    require(plan[1].vertical == 2U);
    require(plan[1].output == 0U);
    require(plan[2].source == 0);
    require(plan[2].horizontal == 1U);
    require(plan[2].vertical == 0U);
    require(plan[2].output == 0U);

    std::array<progpu_native_group_effect,
        PROGPU_NATIVE_MAX_GROUP_EFFECTS> maximum{};
    for (std::uint32_t index = 0U; index < maximum.size(); ++index) {
        maximum[index] = effect(index % 2U == 0U
            ? PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR
            : PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW);
    }
    const auto maximum_plan =
        progpu::native::effects::create_chain_plan(
            maximum.data(),
            static_cast<std::uint32_t>(maximum.size()));
    for (std::uint32_t index = 0U; index < maximum.size(); ++index) {
        const auto& entry = maximum_plan[index];
        require(entry.source < 3);
        require(entry.horizontal < 3U);
        require(entry.vertical < 3U);
        require(entry.output < 3U);
        require(static_cast<std::int32_t>(entry.horizontal) !=
            entry.source);
        if (maximum[index].kind ==
            PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW) {
            require(entry.vertical != entry.horizontal);
            require(static_cast<std::int32_t>(entry.vertical) !=
                entry.source);
        }
    }
}

void retained_residency_budget_tracks_allocation_lifetimes() {
    using progpu::native::semantic::residency_budget;
    using progpu::native::semantic::residency_reservation;
    auto budget = std::make_shared<residency_budget>(64U);
    auto first = residency_reservation::try_acquire(budget, 48U);
    require(bool(first) && budget->bytes() == 48U);
    require(!residency_reservation::try_acquire(budget, 17U));
    auto second = residency_reservation::try_acquire(budget, 16U);
    require(bool(second) && budget->bytes() == 64U);
    first = std::move(second);
    require(!second && budget->bytes() == 16U);
    struct retained_payload {
        residency_reservation charge;
        std::uint32_t value;
    };
    auto owner = std::make_shared<retained_payload>(std::move(first), 7U);
    require(!first && budget->bytes() == 16U);
    std::shared_ptr<const std::uint32_t> consumer{owner, &owner->value};
    owner.reset(); // Evicted slot: the consumer still owns the allocation.
    require(budget->bytes() == 16U && *consumer == 7U);
    consumer.reset();
    require(budget->bytes() == 0U);
    auto all = residency_reservation::try_acquire(budget, 64U);
    require(bool(all) && !residency_reservation::try_acquire(budget, 1U));
    all.reset();
    all.reset();
    require(budget->bytes() == 0U);
    auto zero = std::make_shared<residency_budget>(0U);
    require(!residency_reservation::try_acquire(zero, 1U));
    require(bool(residency_reservation::try_acquire(zero, 0U)) && zero->bytes() == 0U);
    auto maximum = std::make_shared<residency_budget>(std::numeric_limits<std::uint64_t>::max());
    auto almost_all = residency_reservation::try_acquire(maximum, maximum->limit() - 1U);
    require(bool(almost_all) && !residency_reservation::try_acquire(maximum, 2U));
    almost_all.reset();
    require(maximum->bytes() == 0U);
    require(!residency_reservation::try_acquire({}, 1U));
}

void retained_residency_budget_concurrent_admission_is_bounded() {
    using progpu::native::semantic::residency_budget;
    using progpu::native::semantic::residency_reservation;
    const auto budget = std::make_shared<residency_budget>(3U);
    std::atomic<std::uint32_t> admitted{};
    std::array<std::thread, 4U> workers;
    for (auto& worker : workers) worker = std::thread([&] {
        for (std::uint32_t iteration = 0U; iteration < 500U; ++iteration) {
            auto charge = residency_reservation::try_acquire(budget, 1U);
            if (charge) admitted.fetch_add(1U, std::memory_order_relaxed);
            require(budget->bytes() <= budget->limit());
            std::this_thread::yield();
        }
    });
    for (auto& worker : workers) worker.join();
    require(admitted.load(std::memory_order_relaxed) > 0U && budget->bytes() == 0U);
}

void semantic_budget_counts_effected_depth_once() {
    using progpu::native::semantic::layer_budget;
    using progpu::native::semantic::scissor;
    layer_budget budget{};
    require(budget.push(scissor{0U, 0U, 40U, 32U, true}, true));
    require(budget.push(scissor{4U, 4U, 24U, 16U, true}, true, true));
    budget.pop();
    require(budget.push(scissor{8U, 8U, 32U, 24U, true}, true, true));
    budget.pop();
    budget.pop();

    require(budget.peak_materialized_depth == 2U);
    require(budget.pooled_bytes() ==
        (40U * 32U + 32U * 24U) * 4U);
    require(budget.pooled_effect_bytes() == 32U * 24U * 12U);
    require(budget.maximum_width() == 40U);
    require(budget.maximum_height() == 32U);
}

void semantic_compilation_budget_is_checked() {
    progpu::native::semantic::compilation_budget budget{};
    require(budget.add(16U, 16U, 16U, 16U));
    require(budget.total_bytes() == 64U);
    require(!budget.add(
        progpu::native::semantic::max_vertex_bytes,
        0U,
        0U,
        0U));
}

void semantic_cache_budget_is_owner_keyed_and_bounded() {
    using progpu::native::semantic::cache_budget;
    using progpu::native::semantic::scissor;
    cache_budget budget{};
    require(budget.add(71U, scissor{0U, 0U, 40U, 32U, true}, false));
    require(budget.add(72U, scissor{4U, 4U, 24U, 16U, true}, true));
    require(!budget.add(71U, scissor{0U, 0U, 8U, 8U, true}, false));
    require(!budget.add(0U, scissor{0U, 0U, 8U, 8U, true}, false));
    require(budget.count == 2U);
    require(budget.pooled_bytes() ==
        (40U * 32U + 24U * 16U) * 4U);
    require(budget.pooled_effect_bytes() == 24U * 16U * 12U);
    require(budget.maximum_width() == 40U);
    require(budget.maximum_height() == 32U);
    cache_budget shared{};
    const scissor extent{0U, 0U, 20U, 10U, true};
    require(shared.add(81U, extent, false, true, 7U));
    const auto bytes = shared.pooled_bytes();
    require(shared.add(81U, extent, false, true, 7U));
    require(shared.count == 1U && shared.pooled_bytes() == bytes);
    require(!shared.add(81U, extent, false, false, 7U));
    require(!shared.add(81U, extent, false, true, 8U));
    require(!shared.add(81U, {0U, 0U, 40U, 10U, true}, false, true, 7U));
    require(!shared.add(81U, {1U, 0U, 20U, 10U, true}, false, true, 7U));
    require(!shared.add(81U, extent, true, true, 7U));
    require(!shared.add(82U, extent, false, true, 0U));
    require(shared.count == 1U && shared.pooled_bytes() == bytes);
    require(!budget.add(71U, {0U, 0U, 40U, 32U, true}, false, true, 7U));
}

void semantic_brush_page_is_bounded_deduplicated_and_retained() {
    std::array<std::byte, 2048U> storage{};
    progpu_native_scene_header header{};
    header.resource_offset = 80U;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.resource_count = 2U;
    header.command_offset = 176U;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.command_count = 2U;

    progpu_native_scene_resource brush_resource{};
    brush_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE;
    brush_resource.payload_offset = 304U;
    brush_resource.payload_size = 2U *
        sizeof(progpu_native_scene_brush);
    brush_resource.auxiliary_offset =
        brush_resource.payload_offset + brush_resource.payload_size;
    brush_resource.auxiliary_size = 2U *
        sizeof(progpu_native_scene_gradient_stop);
    std::memcpy(
        storage.data() + header.resource_offset,
        &brush_resource,
        sizeof(brush_resource));

    progpu_native_scene_resource state_resource{};
    state_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_STATE;
    state_resource.payload_offset =
        brush_resource.auxiliary_offset + brush_resource.auxiliary_size;
    state_resource.payload_size = sizeof(progpu_native_scene_state);
    std::memcpy(
        storage.data() + header.resource_offset +
            sizeof(progpu_native_scene_resource),
        &state_resource,
        sizeof(state_resource));

    progpu_native_scene_brush solid{};
    solid.type = PROGPU_NATIVE_SCENE_BRUSH_SOLID;
    solid.opacity = 1.0F;
    solid.colors[0] = {0.25F, 0.5F, 0.75F, 1.0F};
    solid.coordinate_transform0[0] = 1.0F;
    solid.coordinate_transform1[1] = 1.0F;
    std::memcpy(
        storage.data() + brush_resource.payload_offset,
        &solid,
        sizeof(solid));
    progpu_native_scene_brush gradient{};
    gradient.type = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT;
    gradient.opacity = 0.8F;
    gradient.end_point = {64.0F, 0.0F};
    gradient.stop_count = 2U;
    gradient.coordinate_transform0[0] = 1.0F;
    gradient.coordinate_transform1[1] = 1.0F;
    std::memcpy(
        storage.data() + brush_resource.payload_offset + sizeof(solid),
        &gradient,
        sizeof(gradient));
    const std::array stops{
        progpu_native_scene_gradient_stop{
            {1.0F, 0.0F, 0.0F, 1.0F}, 0.0F, 0U, 0U, 0U},
        progpu_native_scene_gradient_stop{
            {0.0F, 0.0F, 1.0F, 1.0F}, 1.0F, 0U, 0U, 0U}};
    std::memcpy(
        storage.data() + brush_resource.auxiliary_offset,
        stops.data(),
        sizeof(stops));
    auto state =
        progpu::native::semantic::semantic_identity_state();
    state.opacity = 0.5F;
    std::memcpy(
        storage.data() + state_resource.payload_offset,
        &state,
        sizeof(state));

    const auto write_draw = [&](
        std::uint32_t command_index,
        std::uint32_t kind,
        std::uint32_t payload_offset,
        const std::uint32_t* indices,
        std::uint32_t count) {
        progpu_native_scene_command command{};
        command.kind = kind;
        command.state_index = 1U;
        command.payload_offset = payload_offset;
        command.payload_size = sizeof(progpu_native_scene_draw_brushes) +
            count * sizeof(std::uint32_t);
        std::memcpy(
            storage.data() + header.command_offset +
                command_index * sizeof(command),
            &command,
            sizeof(command));
        const progpu_native_scene_draw_brushes draw{
            sizeof(progpu_native_scene_draw_brushes),
            0U,
            count,
            0U};
        std::memcpy(storage.data() + payload_offset, &draw, sizeof(draw));
        std::memcpy(
            storage.data() + payload_offset + sizeof(draw),
            indices,
            count * sizeof(std::uint32_t));
    };
    const std::array analytic_indices{0U, 1U};
    const std::array path_indices{1U};
    write_draw(
        0U,
        PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
        944U,
        analytic_indices.data(),
        static_cast<std::uint32_t>(analytic_indices.size()));
    write_draw(
        1U,
        PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH,
        968U,
        path_indices.data(),
        static_cast<std::uint32_t>(path_indices.size()));

    std::uint32_t error_offset = 0U;
    require(progpu::native::semantic::validate_brush_table(
        storage.data(), brush_resource, error_offset));
    progpu_native_scene_command analytic_command{};
    std::memcpy(
        &analytic_command,
        storage.data() + header.command_offset,
        sizeof(analytic_command));
    require(progpu::native::semantic::validate_draw_brushes(
        storage.data(), header, analytic_command, 2U, error_offset));

    progpu::native::semantic::semantic_brush_page page{};
    require(progpu::native::semantic::compile_brush_page(
        storage.data(), header, 123U, page));
    require(page.cache_valid);
    require(page.scene_hash == 123U);
    require(page.brushes.size() == 3U);
    require(page.gradient_stops.size() == 3U);
    require(page.remapped_indices.size() == 3U);
    require(page.remapped_indices[0] == 1U);
    require(page.remapped_indices[1] == 2U);
    require(page.remapped_indices[2] == 2U);
    require(page.brushes[1].opacity == 0.5F);
    require(page.brushes[1].colors[0].b == 0.75F);
    require(page.brushes[2].opacity == 0.4F);
    require(page.brushes[2].stop_offset == 1U);
    std::uint32_t packed_index = 0U;
    require(progpu::native::semantic::try_get_draw_brush_index(
        page, 1U, 0U, packed_index));
    require(packed_index == 2U);
    require(!progpu::native::semantic::try_get_draw_brush_index(
        page, 1U, 1U, packed_index));

    auto invalid_stops = stops;
    invalid_stops[1].offset = -1.0F;
    std::memcpy(
        storage.data() + brush_resource.auxiliary_offset,
        invalid_stops.data(),
        sizeof(invalid_stops));
    require(!progpu::native::semantic::validate_brush_table(
        storage.data(), brush_resource, error_offset));
}

void semantic_mesh_brush_preserves_source_opacity_before_color_blend() {
    std::array<std::byte, 1024U> storage{};
    progpu_native_scene_header header{};
    header.resource_offset = 64U;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.resource_count = 2U;
    header.command_offset = 192U;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.command_count = 1U;

    progpu_native_scene_resource brush_resource{};
    brush_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE;
    brush_resource.payload_offset = 320U;
    brush_resource.payload_size = sizeof(progpu_native_scene_brush);
    std::memcpy(storage.data() + header.resource_offset, &brush_resource,
        sizeof(brush_resource));
    progpu_native_scene_resource state_resource{};
    state_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_STATE;
    state_resource.payload_offset = 576U;
    state_resource.payload_size = sizeof(progpu_native_scene_state);
    std::memcpy(storage.data() + header.resource_offset +
            sizeof(progpu_native_scene_resource),
        &state_resource, sizeof(state_resource));

    progpu_native_scene_brush brush{};
    brush.type = PROGPU_NATIVE_SCENE_BRUSH_SOLID;
    brush.opacity = 0.8F;
    brush.colors[0] = {0.25F, 0.5F, 0.75F, 1.0F};
    brush.coordinate_transform0[0] = 1.0F;
    brush.coordinate_transform1[1] = 1.0F;
    std::memcpy(storage.data() + brush_resource.payload_offset, &brush,
        sizeof(brush));
    auto state = progpu::native::semantic::semantic_identity_state();
    state.opacity = 0.5F;
    std::memcpy(storage.data() + state_resource.payload_offset, &state,
        sizeof(state));

    progpu_native_scene_command command{};
    command.kind = PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH;
    command.state_index = 1U;
    command.payload_offset = 672U;
    command.payload_size = sizeof(progpu_native_scene_draw_brushes) +
        sizeof(std::uint32_t);
    std::memcpy(storage.data() + header.command_offset, &command,
        sizeof(command));
    const progpu_native_scene_draw_brushes draw{
        sizeof(progpu_native_scene_draw_brushes), 0U, 1U, 0U};
    const std::uint32_t brush_index = 0U;
    std::memcpy(storage.data() + command.payload_offset, &draw, sizeof(draw));
    std::memcpy(storage.data() + command.payload_offset + sizeof(draw),
        &brush_index, sizeof(brush_index));

    progpu::native::semantic::semantic_brush_page page{};
    require(progpu::native::semantic::compile_brush_page(
        storage.data(), header, 456U, page));
    require(page.brushes.size() == 2U);
    require(page.remapped_indices.size() == 1U);
    require(page.brushes[1].opacity == 0.8F);
}

void semantic_text_style_page_is_validated_deduplicated_and_retained() {
    std::array<std::byte, 1536U> storage{};
    progpu_native_scene_header header{};
    header.resource_offset = 80U;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.resource_count = 2U;
    header.command_offset = 176U;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.command_count = 3U;

    progpu_native_scene_resource style_resource{};
    style_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_TEXT_STYLE_TABLE;
    style_resource.payload_offset = 384U;
    style_resource.payload_size = sizeof(progpu_native_scene_text_style);
    std::memcpy(
        storage.data() + header.resource_offset,
        &style_resource,
        sizeof(style_resource));

    progpu_native_scene_resource state_resource{};
    state_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_STATE;
    state_resource.payload_offset = 416U;
    state_resource.payload_size = sizeof(progpu_native_scene_state);
    std::memcpy(
        storage.data() + header.resource_offset +
            sizeof(progpu_native_scene_resource),
        &state_resource,
        sizeof(state_resource));

    const progpu_native_scene_text_style style{
        {0.25F, 0.5F, 0.75F, 0.8F},
        PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE,
        0U,
        0U,
        0U};
    std::memcpy(
        storage.data() + style_resource.payload_offset,
        &style,
        sizeof(style));
    auto state = progpu::native::semantic::semantic_identity_state();
    state.opacity = 0.5F;
    std::memcpy(
        storage.data() + state_resource.payload_offset,
        &state,
        sizeof(state));

    const auto write_draw = [&storage, &header](
        std::uint32_t command_index,
        std::uint32_t payload_offset,
        std::uint32_t state_index) {
        progpu_native_scene_command command{};
        command.kind = PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN;
        command.flags = PROGPU_NATIVE_SCENE_GLYPH_STYLED;
        command.state_index = state_index;
        command.payload_offset = payload_offset;
        command.payload_size = sizeof(progpu_native_scene_glyph_draw) +
            sizeof(progpu_native_positioned_glyph);
        std::memcpy(
            storage.data() + header.command_offset +
                command_index * sizeof(command),
            &command,
            sizeof(command));
        const progpu_native_scene_glyph_draw draw{
            sizeof(progpu_native_scene_glyph_draw), 0U, 0U, 1U, 0U, 0U};
        std::memcpy(storage.data() + payload_offset, &draw, sizeof(draw));
        progpu_native_positioned_glyph glyph{};
        glyph.basis_x = {1.0F, 0.0F};
        glyph.basis_y = {0.0F, 1.0F};
        glyph.color = {1.0F, 0.0F, 1.0F, 0.25F};
        glyph.atlas_to_logical_scale = 1.0F;
        std::memcpy(
            storage.data() + payload_offset + sizeof(draw),
            &glyph,
            sizeof(glyph));
    };
    write_draw(0U, 512U, 1U);
    write_draw(1U, 608U, 1U);
    write_draw(2U, 704U, PROGPU_NATIVE_SCENE_NO_INDEX);

    std::uint32_t error_offset = 0U;
    require(progpu::native::semantic::validate_text_style_table(
        storage.data(), style_resource, error_offset));
    progpu_native_scene_command command{};
    std::memcpy(
        &command,
        storage.data() + header.command_offset,
        sizeof(command));
    require(progpu::native::semantic::validate_styled_glyph_draw(
        storage.data(), header, command, error_offset));

    progpu::native::semantic::semantic_text_style_page page{};
    require(progpu::native::semantic::compile_text_style_page(
        storage.data(), header, 987U, page));
    require(page.cache_valid && page.scene_hash == 987U);
    require(page.styles.size() == 3U);
    require(page.command_style_indices.size() == 3U);
    require(page.command_style_indices[0] == 1U);
    require(page.command_style_indices[1] == 1U);
    require(page.command_style_indices[2] == 2U);
    require(page.styles[1].color.r == 0.25F);
    require(page.styles[1].color.b == 0.75F);
    require(page.styles[1].color.a == 0.4F);
    require(page.styles[2].color.a == 0.8F);
    std::uint32_t packed_index = 0U;
    require(progpu::native::semantic::try_get_command_text_style_index(
        page, 1U, packed_index));
    require(packed_index == 1U);
    require(!progpu::native::semantic::try_get_command_text_style_index(
        page, 3U, packed_index));

    for (std::uint32_t contrast = 0U; contrast <= 12U; ++contrast) {
        auto explicit_style = style;
        explicit_style.text_rendering_mode = PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE;
        explicit_style.coverage_transfer = contrast + 1U;
        std::memcpy(storage.data() + style_resource.payload_offset, &explicit_style, sizeof(explicit_style));
        require(progpu::native::semantic::validate_text_style_table(storage.data(), style_resource, error_offset));
        explicit_style.text_rendering_mode = PROGPU_NATIVE_SCENE_TEXT_ALIASED;
        std::memcpy(storage.data() + style_resource.payload_offset, &explicit_style, sizeof(explicit_style));
        require(!progpu::native::semantic::validate_text_style_table(storage.data(), style_resource, error_offset));
    }
    for (std::uint32_t power = 14U; power <= 78U; ++power) {
        auto power_style = style;
        power_style.text_rendering_mode = PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE;
        power_style.coverage_transfer = power;
        std::memcpy(storage.data() + style_resource.payload_offset, &power_style, sizeof(power_style));
        require(progpu::native::semantic::validate_text_style_table(storage.data(), style_resource, error_offset));
        power_style.text_rendering_mode = PROGPU_NATIVE_SCENE_TEXT_CLEARTYPE;
        std::memcpy(storage.data() + style_resource.payload_offset, &power_style, sizeof(power_style));
        require(!progpu::native::semantic::validate_text_style_table(storage.data(), style_resource, error_offset));
    }
    auto invalid_style = style;
    invalid_style.coverage_transfer = 79U;
    std::memcpy(storage.data() + style_resource.payload_offset, &invalid_style, sizeof(invalid_style));
    require(!progpu::native::semantic::validate_text_style_table(storage.data(), style_resource, error_offset));
    invalid_style = style;
    invalid_style.text_rendering_mode = 3U;
    std::memcpy(
        storage.data() + style_resource.payload_offset,
        &invalid_style,
        sizeof(invalid_style));
    require(!progpu::native::semantic::validate_text_style_table(
        storage.data(), style_resource, error_offset));
}

void semantic_original_glyph_paint_blending_preserves_alpha_representation() {
    using namespace progpu::native::semantic;
    progpu_native_scene_glyph_paint material{};
    material.kind = PROGPU_NATIVE_SCENE_GLYPH_PAINT_MATERIAL;
    progpu_native_scene_glyph_paint straight_texture{};
    straight_texture.kind = PROGPU_NATIVE_SCENE_GLYPH_PAINT_TEXTURE;
    auto premultiplied_texture = straight_texture;
    premultiplied_texture.flags = PROGPU_NATIVE_SCENE_GLYPH_PAINT_PREMULTIPLIED;
    // Mixed command order is source-owned. A later PMA texture never changes
    // the blend arithmetic selected for an earlier/later material command.
    const std::array<progpu_native_scene_glyph_paint, 5U> paints{{material, premultiplied_texture, straight_texture,
        premultiplied_texture, material}};
    constexpr std::array<bool, 5U> expected{{false, true, false, true, false}};
    for (std::size_t index = 0U; index < paints.size(); ++index) {
        require(glyph_paint_premultiplied_output(paints[index], false) == expected[index]);
        require(glyph_paint_premultiplied_output(paints[index], true));
    }
    // Sampling and bounded geometry do not change alpha representation.
    for (std::uint32_t sampling = 0U; sampling <= 9U; ++sampling) {
        straight_texture.flags = PROGPU_NATIVE_SCENE_GLYPH_PAINT_BOUNDED |
            PROGPU_NATIVE_SCENE_GLYPH_PAINT_CUBIC | (sampling << 8U);
        premultiplied_texture.flags = straight_texture.flags |
            PROGPU_NATIVE_SCENE_GLYPH_PAINT_PREMULTIPLIED;
        require(!glyph_paint_premultiplied_output(straight_texture, false));
        require(glyph_paint_premultiplied_output(premultiplied_texture, false));
        require(glyph_paint_premultiplied_output(straight_texture, true));
    }
}

void semantic_original_glyph_paint_wire_is_exact_and_independent() {
    using namespace progpu::native::semantic;
    static_assert(sizeof(progpu_native_scene_glyph_paint) == 96U);
    static_assert(sizeof(progpu_native_scene_painted_glyph_draw) == 32U);
    std::array<std::byte, 2048U> storage{};
    progpu_native_scene_header header{};
    header.resource_offset = 80U;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.resource_count = 3U;
    header.command_offset = 224U;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.command_count = 1U;
    progpu_native_scene_resource outline_resource{};
    outline_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN;
    outline_resource.resource_id = 10U; outline_resource.generation = 7U;
    progpu_native_scene_resource brush_resource{};
    brush_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE;
    brush_resource.resource_id = 20U; brush_resource.generation = 7U;
    brush_resource.payload_offset = 320U;
    brush_resource.payload_size = sizeof(progpu_native_scene_brush);
    progpu_native_scene_resource image_resource{};
    image_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_IMAGE;
    image_resource.flags = PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE;
    image_resource.resource_id = 30U; image_resource.generation = 7U;
    std::memcpy(storage.data() + 80U, &outline_resource, sizeof(outline_resource));
    std::memcpy(storage.data() + 128U, &brush_resource, sizeof(brush_resource));
    std::memcpy(storage.data() + 176U, &image_resource, sizeof(image_resource));
    progpu_native_scene_brush brush{};
    brush.type = PROGPU_NATIVE_SCENE_BRUSH_SOLID;
    brush.opacity = 0.75F;
    brush.colors[0] = {0.2F, 0.4F, 0.6F, 0.8F};
    std::memcpy(storage.data() + brush_resource.payload_offset, &brush, sizeof(brush));
    progpu_native_scene_command command{};
    command.kind = PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN;
    command.resource_index = 0U; command.state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    command.payload_offset = 640U;
    command.payload_size = sizeof(progpu_native_scene_painted_glyph_draw) +
        sizeof(progpu_native_scene_glyph_paint) + 2U * sizeof(progpu_native_positioned_glyph);
    progpu_native_scene_painted_glyph_draw draw{sizeof(draw), 2U, 1U, 0U,
        PROGPU_NATIVE_SCENE_TEXT_ALIASED, 0U, 0U, 0U};
    progpu_native_scene_glyph_paint paint{};
    paint.source_offset_opacity[0] = 3.25F;
    paint.source_offset_opacity[1] = -2.5F;
    const auto write = [&] {
        std::memcpy(storage.data() + header.command_offset, &command, sizeof(command));
        std::memcpy(storage.data() + command.payload_offset, &draw, sizeof(draw));
        std::memcpy(storage.data() + command.payload_offset + sizeof(draw), &paint, sizeof(paint));
    };
    write();
    std::uint32_t error = 0U, glyph_offset = 0U, glyph_count = 0U;
    require(validate_painted_glyph_draw(storage.data(), header, command, error));
    require(try_get_glyph_payload(storage.data(), command, glyph_offset, glyph_count));
    require(glyph_count == 2U && glyph_offset == command.payload_offset + 128U);
    semantic_brush_page page{};
    require(compile_brush_page(storage.data(), header, 123U, page));
    require(page.brushes.size() == 2U && page.remapped_indices.size() == 1U);
    require(page.brushes[page.remapped_indices[0]].opacity == 0.75F);
    const auto original = compute_content_hashes(storage.data(), header);
    const auto original_storage = storage;
    const auto original_brush = brush;
    brush.colors[0].r += 0.125F;
    std::memcpy(storage.data() + brush_resource.payload_offset, &brush, sizeof(brush));
    // Resource payloads are immutable within one generation. Exercise the
    // actual rejection before publishing the valid replacement generation.
    require(!progpu::native::scene::generations_do_not_regress(
        original_storage.data(), header, storage.data(), header, error));
    ++brush_resource.generation;
    std::memcpy(storage.data() + 128U, &brush_resource, sizeof(brush_resource));
    require(progpu::native::scene::generations_do_not_regress(
        original_storage.data(), header, storage.data(), header, error));
    const auto material_changed = compute_content_hashes(storage.data(), header);
    require(material_changed.brush != original.brush && material_changed.glyph != original.glyph);
    brush = original_brush;
    --brush_resource.generation;
    std::memcpy(storage.data() + 128U, &brush_resource, sizeof(brush_resource));
    std::memcpy(storage.data() + brush_resource.payload_offset, &brush, sizeof(brush));
    paint.source_offset_opacity[0] += 0.125F; write();
    const auto moved = compute_content_hashes(storage.data(), header);
    require(moved.glyph != original.glyph && moved.brush != original.brush);
    const auto valid_draw = draw;
    for (auto* reserved : {&draw.reserved0, &draw.reserved1, &draw.reserved2}) {
        *reserved = 1U; write();
        require(!validate_painted_glyph_draw(storage.data(), header, command, error));
        draw = valid_draw;
    }
    draw.rendering_mode = PROGPU_NATIVE_SCENE_TEXT_CLEARTYPE; write();
    require(!validate_painted_glyph_draw(storage.data(), header, command, error));
    draw = valid_draw;
    paint.kind = PROGPU_NATIVE_SCENE_GLYPH_PAINT_TEXTURE;
    paint.source_offset_opacity[2] = 0.5F;
    paint.uv_bounds[0] = -0.25F; paint.uv_bounds[1] = 0.125F;
    paint.uv_bounds[2] = 1.25F; paint.uv_bounds[3] = 0.875F;
    paint.texture_quad01[0] = 1.25F; paint.texture_quad01[1] = 2.5F;
    paint.texture_quad01[2] = 9.75F; paint.texture_quad01[3] = 3.5F;
    paint.texture_quad23[0] = 8.25F; paint.texture_quad23[1] = 12.5F;
    paint.texture_quad23[2] = 0.5F; paint.texture_quad23[3] = 11.25F;
    paint.sampling[1] = 0.5F; paint.sampling[2] = 1.0F; paint.sampling[3] = 2.0F;
    draw.paint_resource_index = 2U;
    for (std::uint32_t mode = 0U; mode <= 9U; ++mode) {
        paint.flags = PROGPU_NATIVE_SCENE_GLYPH_PAINT_BOUNDED | (mode << 8U) |
            (mode == 2U ? static_cast<std::uint32_t>(PROGPU_NATIVE_SCENE_GLYPH_PAINT_CUBIC) : 0U);
        write(); require(validate_painted_glyph_draw(storage.data(), header, command, error));
    }
    paint.flags = 0U;
    paint.sampling[0] = -64.0F; write();
    require(validate_painted_glyph_draw(storage.data(), header, command, error));
    paint.flags = 1U << 8U; paint.sampling[0] = -128.0F; write();
    require(validate_painted_glyph_draw(storage.data(), header, command, error));
    paint.flags = 0U; write();
    require(!validate_painted_glyph_draw(storage.data(), header, command, error));
    paint.sampling[0] = -65.0F; write();
    require(!validate_painted_glyph_draw(storage.data(), header, command, error));
    paint.sampling[0] = 0.0F;
    const auto valid_texture = paint;
    for (const auto flags : std::array<std::uint32_t, 4U>{{0x10U, 10U << 8U,
            PROGPU_NATIVE_SCENE_GLYPH_PAINT_CUBIC,
            8U | PROGPU_NATIVE_SCENE_GLYPH_PAINT_PREMULTIPLIED}}) {
        paint.flags = flags; write();
        require(!validate_painted_glyph_draw(storage.data(), header, command, error));
    }
    for (std::uint32_t contrast = 0U; contrast <= 12U; ++contrast) {
        paint = valid_texture;
        paint.coverage_transfer = contrast + 1U;
        draw.rendering_mode = PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE; write();
        require(validate_painted_glyph_draw(storage.data(), header, command, error));
        draw.rendering_mode = PROGPU_NATIVE_SCENE_TEXT_ALIASED; write();
        require(!validate_painted_glyph_draw(storage.data(), header, command, error));
    }
    draw.rendering_mode = PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE;
    paint = valid_texture; paint.coverage_transfer = 14U; write();
    require(!validate_painted_glyph_draw(storage.data(), header, command, error));
    paint = valid_texture; paint.sampling[2] = 0.5F; write();
    require(!validate_painted_glyph_draw(storage.data(), header, command, error));
    paint = valid_texture; paint.source_offset_opacity[0] = std::numeric_limits<float>::infinity(); write();
    require(!validate_painted_glyph_draw(storage.data(), header, command, error));
    paint = valid_texture; write();
    const auto image_original = compute_content_hashes(storage.data(), header);
    ++image_resource.generation;
    std::memcpy(storage.data() + 176U, &image_resource, sizeof(image_resource));
    const auto image_replaced = compute_content_hashes(storage.data(), header);
    require(image_replaced.glyph != image_original.glyph);
    // Wire-only identity control: legacy style/brush location7 remains intact,
    // and new location8 reads the complete uint bits, not a rounded float index.
    const std::uint32_t index = 0xfedcba98U;
    progpu::native::gpu_glyph_instance instance{};
    instance.brush_index = -1.0F;
    instance.clip_packed = index;
    require(instance.clip_packed == index && instance.brush_index == -1.0F);
}

void semantic_color_glyph_resource_is_strictly_validated() {
    std::array<std::byte, 256U> storage{};
    progpu_native_scene_resource resource{};
    resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN;
    resource.flags = PROGPU_NATIVE_SCENE_COLOR_GLYPH_BITMAPS;
    resource.payload_offset = 64U;
    resource.payload_size =
        sizeof(progpu_native_scene_color_glyph_bitmap);
    resource.auxiliary_offset = 128U;
    resource.auxiliary_size = 16U;
    const progpu_native_scene_color_glyph_bitmap bitmap{
        0U, 2U, 2U, 8U, 0U,
        1.0F, -2.0F, 12.0F, 14.0F, 0U, 0U};
    std::memcpy(
        storage.data() + resource.payload_offset,
        &bitmap,
        sizeof(bitmap));
    std::uint32_t error_offset = 0U;
    require(progpu::native::semantic::validate_color_glyph_resource(
        storage.data(), resource, error_offset));

    auto invalid = bitmap;
    invalid.row_bytes = 7U;
    std::memcpy(
        storage.data() + resource.payload_offset,
        &invalid,
        sizeof(invalid));
    require(!progpu::native::semantic::validate_color_glyph_resource(
        storage.data(), resource, error_offset));
    require(error_offset == resource.payload_offset);
}

void semantic_effect_output_cache_requires_exact_retained_identity() {
    using namespace progpu::native::effects;
    semantic_output_cache cache{};
    const semantic_output_cache_key key{
        17U, 29U, 3U, 960U, 540U};
    require(!semantic_output_cache_hit(cache, key));
    commit_semantic_output_cache(cache, key);
    require(semantic_output_cache_hit(cache, key));
    require(!semantic_output_cache_hit(
        cache,
        semantic_output_cache_key{18U, 29U, 3U, 960U, 540U}));
    require(!semantic_output_cache_hit(
        cache,
        semantic_output_cache_key{17U, 30U, 3U, 960U, 540U}));
    require(!semantic_output_cache_hit(
        cache,
        semantic_output_cache_key{17U, 29U, 4U, 960U, 540U}));
    require(!semantic_output_cache_hit(
        cache,
        semantic_output_cache_key{17U, 29U, 3U, 961U, 540U}));
    invalidate_semantic_output_cache(cache);
    require(!semantic_output_cache_hit(cache, key));
    commit_semantic_output_cache(cache, {});
    require(!semantic_output_cache_hit(cache, {}));
}

void gpu_records_preserve_alignment_phase_and_cache_identity() {
    using namespace progpu::native;
    static_assert(sizeof(gpu_uniforms) == 224U);
    static_assert(sizeof(gpu_path_record) == 32U);
    static_assert(sizeof(gpu_glyph_instance) == 96U);
    require(align_up(1U, 256U) == 256U);
    require(align_up(256U, 256U) == 256U);
    require(quantize_subpixel_phase(0.0F) == 0.0F);
    require(quantize_subpixel_phase(1.0F) == 0.0F);
    require(quantize_subpixel_phase(0.5F) == 0.5F);

    const native_path_cache_key first{
        1U, 2U, 3U, 4U, 5U, 6U, 7U, 8U, 9U, 10U, 11U, 12U, 13U};
    const native_path_cache_key same = first;
    auto different = first;
    different.subpixel_x = 12U;
    native_path_cache_key_hash hash{};
    require(first == same);
    require(hash(first) == hash(same));
    require(!(first == different));
}

void semantic_state_is_cpu_only_and_target_relative() {
    auto state = progpu::native::semantic::semantic_identity_state();
    state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
    state.transform.m31 = 12.0F;
    state.transform.m32 = 10.0F;
    state.opacity = 0.5F;
    state.clip_rect = {10.0F, 5.0F, 20.0F, 15.0F};

    const auto clipped =
        progpu::native::semantic::resolve_semantic_scissor(
            state, 100U, 80U, 2.0F);
    require(clipped == progpu::native::semantic::scissor{
        20U, 10U, 40U, 30U, true});

    const progpu::native::semantic::scissor target{
        18U, 8U, 30U, 20U, true};
    const auto target_clip =
        progpu::native::semantic::resolve_semantic_target_scissor(
            state, target, 100U, 80U, 2.0F);
    require(target_clip == progpu::native::semantic::scissor{
        2U, 2U, 28U, 18U, true});

    auto cache_state = progpu::native::semantic::semantic_identity_state();
    const progpu::native::semantic::scissor cache_page{
        0U, 0U, 128U, 128U, true};
    require(progpu::native::semantic::resolve_semantic_target_scissor(
        cache_state, cache_page, 64U, 64U, 1.0F) == cache_page);
    cache_state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
    cache_state.clip_rect = {72.0F, 80.0F, 80.0F, 64.0F};
    require(progpu::native::semantic::resolve_semantic_target_scissor(
        cache_state, cache_page, 64U, 64U, 1.0F) ==
        progpu::native::semantic::scissor{72U, 80U, 56U, 48U, true});
    const progpu::native::semantic::scissor offscreen_page{
        96U, 96U, 32U, 32U, true};
    require(progpu::native::semantic::resolve_semantic_target_scissor(
        cache_state, offscreen_page, 64U, 64U, 1.0F) ==
        progpu::native::semantic::scissor{0U, 0U, 32U, 32U, true});

    const auto localized =
        progpu::native::semantic::localize_semantic_state(
            state, target, 2.0F);
    require(localized.transform.m31 == 3.0F);
    require(localized.transform.m32 == 6.0F);

    progpu_native_analytic_primitive primitive{};
    primitive.transform = {1.0F, 0.0F, 0.0F, 1.0F, 2.0F, 3.0F};
    primitive.color.a = 0.75F;
    progpu::native::semantic::apply_semantic_state(primitive, state);
    require(primitive.transform.m31 == 14.0F);
    require(primitive.transform.m32 == 13.0F);
    require(primitive.color.a == 0.375F);
}

void semantic_state_and_layer_cursors_restore_scopes() {
    std::array<std::byte, 512U> storage{};
    progpu_native_scene_header header{};
    header.resource_offset = 64U;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    progpu_native_scene_resource resource{};
    resource.payload_offset = 256U;
    std::memcpy(storage.data() + header.resource_offset,
        &resource, sizeof(resource));
    auto stored_state =
        progpu::native::semantic::semantic_identity_state();
    stored_state.opacity = 0.25F;
    std::memcpy(storage.data() + resource.payload_offset,
        &stored_state, sizeof(stored_state));

    progpu::native::semantic::semantic_state_cursor state_cursor(
        storage.data(), header);
    progpu_native_scene_command save{};
    save.kind = PROGPU_NATIVE_SCENE_COMMAND_SAVE;
    save.state_index = 0U;
    require(state_cursor.advance(save).opacity == 0.25F);
    progpu_native_scene_command restore{};
    restore.kind = PROGPU_NATIVE_SCENE_COMMAND_RESTORE;
    restore.state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    require(state_cursor.advance(restore).opacity == 1.0F);

    std::array<std::byte, sizeof(progpu_native_scene_layer)> layer_bytes{};
    auto layer = progpu::native::semantic::semantic_default_layer();
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    layer.bounds = {4.0F, 5.0F, 20.0F, 10.0F};
    std::memcpy(layer_bytes.data(), &layer, sizeof(layer));
    progpu::native::semantic::semantic_layer_target_cursor layer_cursor(
        layer_bytes.data(), 64U, 48U, 1.0F);
    progpu_native_scene_command push{};
    push.kind = PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER;
    push.payload_size = sizeof(layer);
    require(layer_cursor.advance(push) ==
        progpu::native::semantic::scissor{4U, 5U, 20U, 10U, true});
    progpu_native_scene_command pop{};
    pop.kind = PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER;
    require(layer_cursor.advance(pop) ==
        progpu::native::semantic::scissor{0U, 0U, 64U, 48U, true});

    // Transient isolation inside a local cache uses that cache's domain,
    // including pixels outside the presentation window.
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE;
    layer.bounds = {0.0F, 0.0F, 128.0F, 128.0F};
    std::memcpy(layer_bytes.data(), &layer, sizeof(layer));
    require(layer_cursor.advance(push) ==
        progpu::native::semantic::scissor{0U, 0U, 128U, 128U, true});
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    layer.bounds = {72.0F, 80.0F, 80.0F, 64.0F};
    std::memcpy(layer_bytes.data(), &layer, sizeof(layer));
    require(layer_cursor.advance(push) ==
        progpu::native::semantic::scissor{72U, 80U, 56U, 48U, true});
    require(layer_cursor.advance(pop) ==
        progpu::native::semantic::scissor{0U, 0U, 128U, 128U, true});
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    std::memcpy(layer_bytes.data(), &layer, sizeof(layer));
    require(layer_cursor.advance(push) ==
        progpu::native::semantic::scissor{0U, 0U, 128U, 128U, true});
    (void)layer_cursor.advance(pop);
    require(layer_cursor.advance(pop) ==
        progpu::native::semantic::scissor{0U, 0U, 64U, 48U, true});
}

void semantic_presentation_layers_keep_independent_device_domains() {
    using namespace progpu::native::semantic;
    const progpu_native_scene_presentation presentation{
        sizeof(presentation), 13U, 17U, 100U, 80U, 2.0F, 3.0F, 0U};
    auto state = semantic_identity_state();
    require(resolve_semantic_scissor(state, 200U, 160U, presentation) ==
        scissor{13U, 17U, 100U, 80U, true});
    state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
    state.clip_rect = {4.0F, 5.0F, 20.0F, 10.0F};
    require(resolve_semantic_scissor(state, 200U, 160U, presentation) ==
        scissor{21U, 32U, 40U, 30U, true});
    state.clip_rect = {-10.0F, -10.0F, 20.0F, 20.0F};
    require(resolve_semantic_scissor(state, 200U, 160U, presentation) ==
        scissor{13U, 17U, 20U, 30U, true});
    state.clip_rect = {60.0F, 0.0F, 10.0F, 10.0F};
    require(!resolve_semantic_scissor(state, 200U, 160U, presentation).drawable);
    // Scalar oracle for the intrinsic four-edge mapper. Binary-fraction inputs
    // avoid the separate near-integer scissor-tolerance policy in this fixture.
    for (const float x : {-8.125F, 0.25F, 4.5F, 40.75F}) {
        for (const float y : {-4.25F, 0.125F, 7.5F, 20.25F}) {
            state.clip_rect = {x, y, 20.5F, 12.25F};
            const auto left = static_cast<std::uint32_t>(std::floor(std::clamp(x * 2.0F + 13.0F, 13.0F, 113.0F)));
            const auto top = static_cast<std::uint32_t>(std::floor(std::clamp(y * 3.0F + 17.0F, 17.0F, 97.0F)));
            const auto right = static_cast<std::uint32_t>(std::ceil(std::clamp((x + 20.5F) * 2.0F + 13.0F, 13.0F, 113.0F)));
            const auto bottom = static_cast<std::uint32_t>(std::ceil(std::clamp((y + 12.25F) * 3.0F + 17.0F, 17.0F, 97.0F)));
            require(resolve_semantic_scissor(state, 200U, 160U, presentation) ==
                scissor{left, top, right - left, bottom - top, true});
        }
    }

    // Explicit binary clips use exact physical pixel centers. Keep the legacy
    // outward-rounded grid above independent, including its original policy.
    state.flags |= PROGPU_NATIVE_SCENE_STATE_CLIP_PIXEL_CENTERS;
    state.clip_rect = {1.25F, 2.5F, 6.0F, 4.0F};
    require(resolve_semantic_scissor(state, 200U, 160U, presentation) ==
        scissor{15U, 24U, 12U, 12U, true});
    const progpu_native_scene_presentation identity{
        sizeof(identity), 0U, 0U, 100U, 80U, 1.0F, 1.0F, 0U};
    for (const float edge : {std::nextafter(4.5F, 0.0F), 4.5F,
            std::nextafter(4.5F, 10.0F)}) {
        state.clip_rect = {edge, 2.5F, 10.0F, 4.0F};
        const auto first = edge > 4.5F ? 5U : 4U;
        const auto last = static_cast<std::uint32_t>(std::ceil(
            static_cast<double>(edge + 10.0F) - 0.5));
        require(resolve_semantic_scissor(state, 200U, 160U, identity) ==
            scissor{first, 2U, last - first, 4U, true});
    }

    std::array<std::byte, sizeof(progpu_native_scene_layer)> storage{};
    auto layer = semantic_default_layer();
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS | PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    layer.bounds = {4.0F, 5.0F, 20.0F, 10.0F};
    std::memcpy(storage.data(), &layer, sizeof(layer));
    semantic_layer_target_cursor cursor(storage.data(), 200U, 160U, presentation);
    progpu_native_scene_command push{};
    push.kind = PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER;
    push.payload_size = sizeof(layer);
    progpu_native_scene_command pop{};
    pop.kind = PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER;
    require(cursor.advance(push) == scissor{21U, 32U, 40U, 30U, true});
    require(cursor.advance(pop) == scissor{0U, 0U, 200U, 160U, true});

    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS | PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE;
    layer.bounds = {0.0F, 0.0F, 128.0F, 128.0F};
    std::memcpy(storage.data(), &layer, sizeof(layer));
    require(cursor.advance(push) == scissor{0U, 0U, 256U, 384U, true});
    const auto local = cursor.current_presentation();
    require(local.viewport_x == 0U && local.viewport_y == 0U);
    require(local.dpi_scale_x == 2.0F && local.dpi_scale_y == 3.0F);
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS | PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    layer.bounds = {72.0F, 80.0F, 80.0F, 64.0F};
    std::memcpy(storage.data(), &layer, sizeof(layer));
    require(cursor.advance(push) == scissor{144U, 240U, 112U, 144U, true});
    require(cursor.advance(pop) == scissor{0U, 0U, 256U, 384U, true});
    require(cursor.advance(pop) == scissor{0U, 0U, 200U, 160U, true});
    require(cursor.current_presentation().viewport_x == 13U);
}

void semantic_picture_raster_domain_is_separate_from_parent_sampling() {
    using namespace progpu::native::semantic;
    progpu_native_scene_layer_picture_mask picture{};
    picture.bounds = {4.0F, 8.0F, 32.0F, 16.0F};
    const progpu_native_scene_presentation parent{
        sizeof(parent), 13U, 17U, 100U, 80U, 2.0F, 3.0F, 0U};
    const scissor target{21U, 32U, 40U, 30U, true};
    progpu_native_scene_frame frame{};
    require(try_resolve_semantic_picture_frame(picture, target, 2.0F, &parent, frame));
    require(frame.width == 61U && frame.height == 62U);
    require(frame.presentation.viewport_x == 13U && frame.presentation.viewport_y == 17U);
    require(frame.presentation.viewport_width == 48U && frame.presentation.viewport_height == 45U);
    require(frame.presentation.dpi_scale_x == 2.0F && frame.presentation.dpi_scale_y == 3.0F);
    require(frame.dpi_scale == 2.0F);
    require(frame.flags == PROGPU_NATIVE_SCENE_FRAME_PRESENTATION);

    picture.flags = PROGPU_NATIVE_SCENE_PICTURE_MASK_SOURCE_EXTENT;
    picture.reserved0 = 64U;
    picture.reserved1 = 64U;
    require(try_resolve_semantic_picture_frame(picture, target, 2.0F, &parent, frame));
    require(frame.width == 64U && frame.height == 64U);
    require(frame.presentation.viewport_x == 0U && frame.presentation.viewport_y == 0U);
    require(frame.presentation.viewport_width == 64U && frame.presentation.viewport_height == 64U);
    require(frame.presentation.dpi_scale_x == 2.0F && frame.presentation.dpi_scale_y == 4.0F);
    require(frame.dpi_scale == 4.0F);
    const auto previous = frame;
    picture.reserved0 = 0U;
    require(!try_resolve_semantic_picture_frame(picture, target, 2.0F, &parent, frame));
    require(std::memcmp(&frame, &previous, sizeof(frame)) == 0);
    picture = {};
    require(!try_resolve_semantic_picture_frame(picture,
        {0U, 0U, 16385U, 1U, true}, 2.0F, nullptr, frame));
    require(std::memcmp(&frame, &previous, sizeof(frame)) == 0);
    require(try_resolve_semantic_picture_frame(picture,
        {0U, 0U, 64U, 32U, true}, 1.5F, nullptr, frame));
    require(frame.width == 64U && frame.height == 32U && frame.dpi_scale == 1.5F);
    require(frame.presentation.dpi_scale_x == 1.5F && frame.presentation.dpi_scale_y == 1.5F);
}

void semantic_presentation_masks_share_device_coordinates() {
    using namespace progpu::native::semantic;
    const progpu_native_affine_2d transform{2.0F, 0.5F, -0.25F, 1.5F, 4.0F, 5.0F};
    const progpu_native_image_rect bounds{1.0F, 2.0F, 8.0F, 16.0F};
    progpu_native_scene_presentation presentation{
        sizeof(presentation), 13U, 17U, 100U, 80U, 2.0F, 3.0F, 0U};
    scissor target{21U, 32U, 40U, 30U, true};
    for (const bool large_origin : {false, true}) {
        if (large_origin) {
            presentation.viewport_x += 1U << 25U;
            presentation.viewport_y += 1U << 25U;
            target.x += 1U << 25U;
            target.y += 1U << 25U;
        }
        std::array<double, 6U> uv{};
        require(try_resolve_semantic_mask_uv(transform, bounds, target, presentation, 2.0F, uv));
        const auto localized = localize_semantic_transform(transform, target, presentation, 2.0F);
        for (const double u : {0.0, 0.25, 1.0}) {
            for (const double v : {0.0, 0.75, 1.0}) {
                const double x = bounds.x + u * bounds.width;
                const double y = bounds.y + v * bounds.height;
                const double logical_x = x * transform.m11 + y * transform.m21 + transform.m31;
                const double logical_y = x * transform.m12 + y * transform.m22 + transform.m32;
                const double physical_x = logical_x * presentation.dpi_scale_x +
                    (static_cast<double>(presentation.viewport_x) - target.x);
                const double physical_y = logical_y * presentation.dpi_scale_y +
                    (static_cast<double>(presentation.viewport_y) - target.y);
                require(std::abs(physical_x * uv[0] + physical_y * uv[1] + uv[2] - u) < 1e-12);
                require(std::abs(physical_x * uv[3] + physical_y * uv[4] + uv[5] - v) < 1e-12);
                require(std::abs((x * localized.m11 + y * localized.m21 + localized.m31) * 2.0 - physical_x) < 1e-12);
                require(std::abs((x * localized.m12 + y * localized.m22 + localized.m32) * 2.0 - physical_y) < 1e-12);
            }
        }
        const auto previous = uv;
        auto singular = transform;
        singular.m11 = singular.m12 = singular.m21 = singular.m22 = 0.0F;
        require(!try_resolve_semantic_mask_uv(singular, bounds, target, presentation, 2.0F, uv));
        require(uv == previous);
    }
    presentation = {sizeof(presentation), 0U, 0U, 100U, 80U, 2.0F, 2.0F, 0U};
    std::array<double, 6U> uv{};
    const progpu_native_affine_2d identity{1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    require(try_resolve_semantic_mask_uv(identity, bounds, {4U, 8U, 40U, 30U, true}, presentation, 2.0F, uv));
    require(uv == std::array<double, 6U>{1.0 / 16.0, 0.0, 1.0 / 8.0, 0.0, 1.0 / 32.0, 1.0 / 8.0});
}

void semantic_presentation_effects_use_independent_physical_distances() {
    using namespace progpu::native::semantic;
    progpu_native_scene_presentation presentation{
        sizeof(presentation), 13U, 17U, 100U, 80U, 2.0F, 3.0F, 0U};
    for (const auto kind : {PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR,
            PROGPU_NATIVE_GROUP_EFFECT_BOX_BLUR, PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW}) {
        auto logical = effect(kind);
        logical.sigma_x = 1.25F;
        logical.sigma_y = 2.5F;
        logical.offset_x = -4.0F;
        logical.offset_y = 5.0F;
        logical.color_a = 0.75F;
        progpu_native_group_effect physical{};
        require(try_resolve_semantic_effect(logical, presentation, physical));
        auto expected = logical;
        expected.sigma_x *= presentation.dpi_scale_x;
        expected.sigma_y *= presentation.dpi_scale_y;
        expected.offset_x *= presentation.dpi_scale_x;
        expected.offset_y *= presentation.dpi_scale_y;
        require(std::memcmp(&physical, &expected, sizeof(expected)) == 0);
        // Viewport translation affects positions, never blur or shadow distances.
        presentation.viewport_x += 20U;
        require(try_resolve_semantic_effect(logical, presentation, physical));
        require(std::memcmp(&physical, &expected, sizeof(expected)) == 0);
        logical.sigma_y = 128.0F;
        require(!try_resolve_semantic_effect(logical, presentation, physical));
        require(std::memcmp(&physical, &expected, sizeof(expected)) == 0);
        logical.sigma_y = -1.0F;
        require(!try_resolve_semantic_effect(logical, presentation, physical));
    }
    auto shadow = effect(PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW);
    progpu_native_group_effect physical{};
    shadow.offset_x = std::numeric_limits<float>::max();
    require(!try_resolve_semantic_effect(shadow, presentation, physical));
    shadow.offset_x = 0.0F;
    presentation.dpi_scale_x = std::numeric_limits<float>::infinity();
    require(!try_resolve_semantic_effect(shadow, presentation, physical));
    presentation.dpi_scale_x = presentation.dpi_scale_y = 2.0F;
    require(try_resolve_semantic_effect(shadow, presentation, physical));
    require(physical.sigma_x == shadow.sigma_x * 2.0F);
    require(physical.sigma_y == shadow.sigma_y * 2.0F);
}

void semantic_presentation_geometry_maps_once_into_target_space() {
    using namespace progpu::native::semantic;
    const progpu_native_scene_presentation presentation{
        sizeof(presentation), 13U, 17U, 100U, 80U, 2.0F, 3.0F, 0U};
    const scissor target{21U, 32U, 40U, 30U, true};
    auto state = semantic_identity_state();
    state.transform = {2.0F, 0.5F, -0.25F, 1.5F, 4.0F, 5.0F};
    state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
    state.clip_rect = {4.0F, 5.0F, 20.0F, 10.0F};
    const auto localized = localize_semantic_state(state, target, presentation, 2.0F);
    require(localized.transform.m11 == 2.0F && localized.transform.m12 == 0.75F);
    require(localized.transform.m21 == -0.25F && localized.transform.m22 == 2.25F);
    require(localized.transform.m31 == 0.0F && localized.transform.m32 == 0.0F);
    require(std::memcmp(&localized.clip_rect, &state.clip_rect, sizeof(state.clip_rect)) == 0);
    require(resolve_semantic_target_scissor(state, target, 200U, 160U, presentation) ==
        scissor{0U, 0U, 40U, 30U, true});
    for (const progpu_native_point point : {progpu_native_point{0.0F, 0.0F},
             progpu_native_point{-2.5F, 3.25F}, progpu_native_point{20.0F, 10.0F}}) {
        float logical_x = point.x * state.transform.m11 + point.y * state.transform.m21 + state.transform.m31;
        float logical_y = point.x * state.transform.m12 + point.y * state.transform.m22 + state.transform.m32;
        const float expected_x = (logical_x * 2.0F + 13.0F - 21.0F) / 2.0F;
        const float expected_y = (logical_y * 3.0F + 17.0F - 32.0F) / 2.0F;
        localize_semantic_point(logical_x, logical_y, target, presentation, 2.0F);
        require(logical_x == expected_x && logical_y == expected_y);
        float actual_x = 0.0F;
        float actual_y = 0.0F;
        progpu::native::transform_point(localized.transform, point.x, point.y, actual_x, actual_y);
        require(actual_x == expected_x && actual_y == expected_y);
    }
    const progpu_native_scene_presentation uniform{sizeof(uniform), 0U, 0U, 200U, 160U, 2.0F, 2.0F, 0U};
    const auto legacy = localize_semantic_state(state, target, 2.0F);
    const auto compatible = localize_semantic_state(state, target, uniform, 2.0F);
    require(std::memcmp(&legacy, &compatible, sizeof(legacy)) == 0);

    auto large = presentation;
    large.viewport_x = 16777217U;
    large.viewport_y = 16777219U;
    float x = 0.0F;
    float y = 0.0F;
    localize_semantic_point(x, y, {16777218U, 16777220U, 10U, 10U, true}, large, 2.0F);
    require(x == -0.5F && y == -0.5F);
}

void semantic_presentation_identity_tracks_every_device_field() {
    using progpu::native::semantic::presentation_content_hash;
    progpu_native_scene_frame frame{};
    frame.width = 200U;
    frame.height = 160U;
    frame.dpi_scale = 2.0F;
    const progpu_native_scene_presentation uniform{sizeof(uniform), 0U, 0U, 200U, 160U, 2.0F, 2.0F, 0U};
    require(presentation_content_hash(123U, frame, uniform) == 123U);
    const progpu_native_scene_presentation mapped{sizeof(mapped), 13U, 17U, 100U, 80U, 2.0F, 3.0F, 0U};
    const auto hash = presentation_content_hash(123U, frame, mapped);
    require(hash != 123U);
    require(hash == presentation_content_hash(123U, frame, mapped));
    for (std::uint32_t field = 0U; field < 6U; ++field) {
        auto changed = mapped;
        switch (field) {
        case 0U: ++changed.viewport_x; break;
        case 1U: ++changed.viewport_y; break;
        case 2U: ++changed.viewport_width; break;
        case 3U: ++changed.viewport_height; break;
        case 4U: changed.dpi_scale_x += 0.25F; break;
        default: changed.dpi_scale_y += 0.25F; break;
        }
        require(hash != presentation_content_hash(123U, frame, changed));
    }
    require(hash != presentation_content_hash(124U, frame, mapped));
}

void semantic_presentation_damage_projects_outward_into_viewport() {
    using progpu::native::semantic::resolve_semantic_damage_scissor;
    using progpu::native::semantic::scissor;
    const progpu_native_scene_presentation presentation{
        sizeof(presentation), 8U, 4U, 48U, 40U, 0.75F, 1.25F, 0U};
    require(resolve_semantic_damage_scissor(
        {2.25F, 3.25F, 10.5F, 5.5F}, presentation) ==
        scissor{9U, 8U, 9U, 7U, true});
    require(resolve_semantic_damage_scissor(
        {-4.0F, -2.0F, 12.0F, 8.0F}, presentation) ==
        scissor{8U, 4U, 6U, 8U, true});
    require(resolve_semantic_damage_scissor(
        {80.0F, 40.0F, 4.0F, 4.0F}, presentation) ==
        scissor{68U, 54U, 0U, 0U, false});
    const progpu_native_scene_presentation legacy{
        sizeof(legacy), 0U, 0U, 64U, 48U, 2.0F, 2.0F, 0U};
    require(resolve_semantic_damage_scissor(
        {1.25F, 2.25F, 4.5F, 3.5F}, legacy) ==
        scissor{2U, 4U, 10U, 8U, true});
}

void semantic_static_guidelines_adjust_state_at_target_dpi() {
    std::array<std::byte, 512U> storage{};
    progpu_native_scene_header header{};
    header.resource_offset = 64U;
    header.resource_count = 2U;
    header.resource_stride = sizeof(progpu_native_scene_resource);

    progpu_native_scene_resource guideline_resource{};
    guideline_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_GUIDELINE_SET;
    guideline_resource.payload_offset = 256U;
    guideline_resource.payload_size =
        sizeof(progpu_native_scene_guideline_set) + 2U * sizeof(double);
    std::memcpy(storage.data() + header.resource_offset,
        &guideline_resource, sizeof(guideline_resource));
    progpu_native_scene_guideline_set guidelines{};
    guidelines.struct_size = sizeof(guidelines);
    guidelines.guideline_x_count = 1U;
    guidelines.guideline_y_count = 1U;
    std::memcpy(storage.data() + guideline_resource.payload_offset,
        &guidelines, sizeof(guidelines));
    constexpr double guideline_x = 12.25;
    constexpr double guideline_y = 23.5;
    std::memcpy(
        storage.data() + guideline_resource.payload_offset +
            sizeof(guidelines),
        &guideline_x,
        sizeof(guideline_x));
    std::memcpy(
        storage.data() + guideline_resource.payload_offset +
            sizeof(guidelines) + sizeof(guideline_x),
        &guideline_y,
        sizeof(guideline_y));

    progpu_native_scene_resource state_resource{};
    state_resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_STATE;
    state_resource.payload_offset = 320U;
    std::memcpy(
        storage.data() + header.resource_offset +
            sizeof(progpu_native_scene_resource),
        &state_resource,
        sizeof(state_resource));
    auto state = progpu::native::semantic::semantic_identity_state();
    state.flags = PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET;
    state.guideline_resource_index = 0U;
    state.transform.m31 = 10.0F;
    state.transform.m32 = 20.0F;
    std::memcpy(storage.data() + state_resource.payload_offset,
        &state, sizeof(state));

    progpu::native::semantic::semantic_state_cursor cursor(
        storage.data(), header, 1.0F);
    progpu_native_scene_command save{};
    save.kind = PROGPU_NATIVE_SCENE_COMMAND_SAVE;
    save.state_index = 1U;
    const auto snapped = cursor.advance(save);
    require(snapped.transform.m31 == 9.75F);
    require(snapped.transform.m32 == 20.5F);
    progpu::native::semantic::semantic_state_cursor independent_cursor(
        storage.data(), header, 2.0F, 1.0F);
    const auto independently_snapped = independent_cursor.advance(save);
    require(independently_snapped.transform.m31 == 10.25F);
    require(independently_snapped.transform.m32 == 20.5F);

    guidelines.flags = PROGPU_NATIVE_SCENE_GUIDELINE_EXPLICIT_OFFSETS;
    guideline_resource.payload_size =
        sizeof(progpu_native_scene_guideline_set) + 4U * sizeof(double);
    std::memcpy(storage.data() + header.resource_offset,
        &guideline_resource, sizeof(guideline_resource));
    std::memcpy(storage.data() + guideline_resource.payload_offset,
        &guidelines, sizeof(guidelines));
    constexpr std::array<double, 2U> explicit_offsets{0.125, -0.25};
    std::memcpy(
        storage.data() + guideline_resource.payload_offset +
            sizeof(guidelines) + 2U * sizeof(double),
        explicit_offsets.data(),
        sizeof(explicit_offsets));
    progpu::native::semantic::semantic_state_cursor explicit_cursor(
        storage.data(), header, 2.0F);
    const auto explicitly_snapped = explicit_cursor.advance(save);
    require(explicitly_snapped.transform.m31 == 10.0625F);
    require(explicitly_snapped.transform.m32 == 19.875F);
    progpu::native::semantic::semantic_state_cursor independent_explicit_cursor(
        storage.data(), header, 2.0F, 1.0F);
    const auto independent_explicit = independent_explicit_cursor.advance(save);
    require(independent_explicit.transform.m31 == 10.0625F);
    require(independent_explicit.transform.m32 == 19.75F);

    guidelines.flags = PROGPU_NATIVE_SCENE_GUIDELINE_COMPOSITE_ONLY;
    guidelines.guideline_x_count = 2U;
    guidelines.guideline_y_count = 0U;
    guideline_resource.payload_size =
        sizeof(progpu_native_scene_guideline_set) + 2U * sizeof(double);
    std::memcpy(storage.data() + header.resource_offset,
        &guideline_resource, sizeof(guideline_resource));
    std::memcpy(storage.data() + guideline_resource.payload_offset,
        &guidelines, sizeof(guidelines));
    constexpr std::array<double, 2U> composite_guidelines{10.5, 12.0};
    std::memcpy(
        storage.data() + guideline_resource.payload_offset +
            sizeof(guidelines),
        composite_guidelines.data(),
        sizeof(composite_guidelines));
    progpu::native::semantic::semantic_state_cursor composite_cursor(
        storage.data(), header, 1.0F);
    const auto composite_state = composite_cursor.read_composite_state(1U);
    float midpoint_x = 11.25F;
    float midpoint_y = 4.0F;
    composite_cursor.snap_composite_point(
        composite_state, midpoint_x, midpoint_y);
    require(midpoint_x == 11.75F);
    require(midpoint_y == 4.0F);
    float upper_x = 11.26F;
    composite_cursor.snap_composite_point(
        composite_state, upper_x, midpoint_y);
    require(upper_x == 11.26F);

    guidelines.flags = PROGPU_NATIVE_SCENE_GUIDELINE_PER_POINT;
    std::memcpy(storage.data() + guideline_resource.payload_offset,
        &guidelines, sizeof(guidelines));
    constexpr std::array<double, 2U> per_point_guidelines{10.25, 12.75};
    std::memcpy(
        storage.data() + guideline_resource.payload_offset +
            sizeof(guidelines),
        per_point_guidelines.data(),
        sizeof(per_point_guidelines));
    progpu::native::semantic::semantic_state_cursor per_point_cursor(
        storage.data(), header, 1.0F);
    const auto per_point_state = per_point_cursor.resolve_state(1U);
    require(per_point_state.transform.m31 == 10.0F);
    require(per_point_state.transform.m32 == 20.0F);
    float lower_tie_x = 11.5F;
    float per_point_y = 4.0F;
    per_point_cursor.snap_draw_point(
        per_point_state, lower_tie_x, per_point_y);
    require(lower_tie_x == 11.25F);
    float upper_nearest_x = 11.51F;
    per_point_cursor.snap_draw_point(
        per_point_state, upper_nearest_x, per_point_y);
    require(std::abs(upper_nearest_x - 11.76F) < 0.0001F);
    progpu::native::semantic::semantic_state_cursor independent_point_cursor(
        storage.data(), header, 2.0F, 1.0F);
    float independent_point_x = 11.5F;
    independent_point_cursor.snap_draw_point(per_point_state, independent_point_x, per_point_y);
    require(independent_point_x == 11.75F);
    require(per_point_y == 4.0F);
    guidelines.flags = 0U;
    guidelines.guideline_x_count = 2U;
    guidelines.guideline_y_count = 2U;
    guideline_resource.payload_size = sizeof(guidelines) + 4U * sizeof(double);
    const std::array<double, 4U> both_axes{10.25, 12.75, 20.5, 23.5};
    std::memcpy(storage.data() + header.resource_offset, &guideline_resource, sizeof(guideline_resource));
    std::memcpy(storage.data() + guideline_resource.payload_offset, &guidelines, sizeof(guidelines));
    std::memcpy(storage.data() + guideline_resource.payload_offset + sizeof(guidelines),
        both_axes.data(), sizeof(both_axes));
    progpu::native::semantic::semantic_state_cursor multiple_cursor(storage.data(), header, 2.0F, 1.0F);
    const auto multiple_state = multiple_cursor.resolve_state(1U);
    require(multiple_state.transform.m31 == 10.25F);
    require(multiple_state.transform.m32 == 20.5F);
}

void semantic_payload_validation_is_bounded_and_cpu_only() {
    progpu_native_scene_path_fill path{};
    path.segment_count = 1U;
    path.max_x = 10.0F;
    path.max_y = 10.0F;
    path.transform = {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    path.sample_grid = 1U;
    std::uint64_t path_coverage = 0U;
    require(progpu::native::semantic::is_valid_semantic_path(
        path, 1U, &path_coverage));
    require(path_coverage == 256U * 18U);
    path.sample_grid = 2U;
    require(!progpu::native::semantic::is_valid_semantic_path(path, 1U));
    path.sample_grid = 4U;
    path.segment_count = 2U;
    require(!progpu::native::semantic::is_valid_semantic_path(path, 1U));

    progpu_native_scene_glyph_outline outline{};
    outline.segment_count = 1U;
    outline.max_x = 10.0F;
    outline.max_y = 10.0F;
    outline.raster_scale = 1.0F;
    std::uint64_t glyph_coverage = 0U;
    require(progpu::native::semantic::is_valid_semantic_glyph_outline(
        outline, 1U, &glyph_coverage));
    require(glyph_coverage == 256U * 18U);
    outline.subpixel_x = 0.125F;
    require(!progpu::native::semantic::is_valid_semantic_glyph_outline(
        outline, 1U));

    progpu_native_positioned_glyph glyph{};
    glyph.atlas_to_logical_scale = 1.0F;
    require(progpu::native::semantic::is_valid_semantic_positioned_glyph(
        glyph, 1U));
    require(!progpu::native::semantic::is_valid_semantic_positioned_glyph(
        glyph, 0U));

    progpu_native_scene_image_draw image{};
    image.struct_size = sizeof(image);
    image.image_width = 2U;
    image.image_height = 2U;
    image.row_bytes = 8U;
    image.source_rect = {0.0F, 0.0F, 2.0F, 2.0F};
    image.destination_rect = {4.0F, 5.0F, 2.0F, 2.0F};
    image.transform = {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    image.opacity = 1.0F;
    require(progpu::native::semantic::is_valid_semantic_image(image, 16U));
    require(!progpu::native::semantic::is_valid_semantic_image(image, 15U));
    image.flags = PROGPU_NATIVE_SCENE_IMAGE_SNAP_TO_PIXELS;
    require(progpu::native::semantic::is_valid_semantic_image(image, 16U));
    image.flags = PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED;
    require(progpu::native::semantic::is_valid_semantic_image(image, 16U));

    float snapped_x = 1.26F;
    float snapped_y = -2.24F;
    progpu::native::semantic::snap_semantic_image_point(
        snapped_x, snapped_y, 2.0F);
    require(snapped_x == 1.5F);
    require(snapped_y == -2.0F);

    snapped_x = 1.25F;
    snapped_y = -1.25F;
    progpu::native::semantic::snap_semantic_image_point(
        snapped_x, snapped_y, 2.0F);
    require(snapped_x == 1.0F);
    require(snapped_y == -1.0F);
    snapped_x = 1.75F;
    snapped_y = -1.75F;
    progpu::native::semantic::snap_semantic_image_point(
        snapped_x, snapped_y, 2.0F);
    require(snapped_x == 2.0F);
    require(snapped_y == -2.0F);
}

void draw_state_resolution_is_cpu_only_and_bounded() {
    resolved_draw_state resolved{};
    require(resolve_draw_state(nullptr, 0U, 32U, 24U, 2.0F, resolved));
    require(resolved.opacity == 1.0F);
    require(resolved.group_opacity == 1.0F);
    require(!resolved.has_clip);

    progpu_native_group_mask mask{};
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_GROUP_MASK_ROUNDED_RECTANGLE;
    mask.bounds = {0.0F, 0.0F, 10.0F, 8.0F};
    mask.transform = {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    mask.corner_radii_x[0] = 10.0F;
    mask.corner_radii_x[1] = 10.0F;
    mask.corner_radii_x[2] = 10.0F;
    mask.corner_radii_x[3] = 10.0F;
    mask.corner_radii_y[0] = 8.0F;
    mask.corner_radii_y[1] = 8.0F;
    mask.corner_radii_y[2] = 8.0F;
    mask.corner_radii_y[3] = 8.0F;
    mask.opacity = 0.75F;

    const std::array effects{
        effect(PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR),
        effect(PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW)};
    const progpu_native_group_effect_chain effect_chain{
        sizeof(progpu_native_group_effect_chain),
        static_cast<std::uint32_t>(effects.size()),
        12U,
        0U,
        effects.data()};
    progpu_native_draw_state state{};
    state.struct_size = sizeof(state);
    state.flags = PROGPU_NATIVE_DRAW_STATE_CLIP_RECT;
    state.opacity = 0.8F;
    state.clip_rect = {-0.2F, 0.2F, 10.4F, 8.6F};
    state.group_opacity = 0.5F;
    state.group_revision = 7U;
    state.group_mask = &mask;
    state.group_effect_chain = &effect_chain;
    state.group_blend_mode = PROGPU_NATIVE_BLEND_MULTIPLY;

    require(resolve_draw_state(&state, 0U, 32U, 24U, 2.0F, resolved));
    require(resolved.opacity == 0.8F);
    require(resolved.group_opacity == 0.5F);
    require(resolved.group_revision == 7U);
    require(resolved.group_blend_mode == PROGPU_NATIVE_BLEND_MULTIPLY);
    require(resolved.has_clip && resolved.has_drawable_clip);
    require(resolved.clip_x == 0U && resolved.clip_y == 0U);
    require(resolved.clip_width == 21U && resolved.clip_height == 18U);
    require(resolved.has_group_mask);
    require(resolved.group_mask.corner_radii_x[0] == 5.0F);
    require(resolved.group_mask.corner_radii_y[0] == 4.0F);
    require(resolved.has_group_effect && resolved.effect_count == 2U);
    require(resolved.effect_chain_revision == 12U);

    state.reserved2 = 1U;
    require(!resolve_draw_state(&state, 0U, 32U, 24U, 2.0F, resolved));

    constexpr std::uint64_t seed = 1469598103934665603ULL;
    const std::array<std::uint32_t, 3U> words{1U, 2U, 3U};
    const auto first = append_content_hash64(seed, words.data(), sizeof(words));
    const auto second = append_content_hash64(seed, words.data(), sizeof(words));
    require(first == second);
    require(first != append_content_hash64(seed, words.data(), sizeof(words[0])));
}

} // namespace

bool run_shader_effect_translation_tests();
bool run_shader_effect_arithmetic_tests();
bool run_shader_effect_uniform_tests();

// The frame counters publish at the outermost frame, and the pipeline census
// writes one line per creation, telling the phase and texture use.
void frame_counters_publish_and_pipeline_census_lines() {
    using namespace progpu::native;
    frame_counters counters;
    active_frame_counters = &counters;
    {
        const frame_counter_frame outer(counters);
        count(&frame_counter_values::draw_call_count, 3U);
        {
            const frame_counter_frame nested(counters);
            count(&frame_counter_values::draw_call_count);
        }
        require(counters.frames == 0U && counters.current.draw_call_count == 4U);
    }
    require(counters.frames == 1U && counters.last.draw_call_count == 4U &&
        counters.current.draw_call_count == 0U);

    pipeline_trace::state trace;
#if defined(_WIN32)
    require(tmpfile_s(&trace.file) == 0);
#else
    trace.file = std::tmpfile();
#endif
    require(trace.file != nullptr);
    const int sampling_module = 0;
    const int plain_module = 0;
    counters.creating_engine = true;
    pipeline_trace::record_module(trace, &sampling_module, "sampling",
        "let c = textureSample(t, s, uv);", 1500U);
    counters.creating_engine = false;
    pipeline_trace::record_module(trace, &plain_module, "plain", "let c = textureLoad(t, p, 0);", 20U);
    {
        const frame_counter_frame frame(counters);
        pipeline_trace::record_pipeline(trace, "render", "drawn", &sampling_module, &plain_module, 700U);
    }
    pipeline_trace::record_pipeline(trace, "compute", "unknown", nullptr, nullptr, 9U);
    std::rewind(trace.file);
    std::string text;
    for (int character = std::fgetc(trace.file); character != EOF; character = std::fgetc(trace.file)) {
        text.push_back(static_cast<char>(character));
    }
    std::fclose(trace.file);
    std::vector<std::string> fields;
    std::vector<std::vector<std::string>> lines;
    std::string field;
    for (const char character : text) {
        if (character == ',' || character == '\n') {
            fields.push_back(field);
            field.clear();
            if (character == '\n') {
                lines.push_back(fields);
                fields.clear();
            }
        } else {
            field.push_back(character);
        }
    }
    require(lines.size() == 4U);
    for (const auto& line : lines) require(line.size() == 8U);
    require(lines[0][0] == "module" && lines[0][1] == "sampling" && lines[0][3] == "1" &&
        lines[0][4] == "engine_create" && lines[0][5] == "1500" && lines[0][6] == "1" && lines[0][7] == "0");
    require(lines[1][1] == "plain" && lines[1][4] == "between" && lines[1][6] == "0" && lines[1][7] == "1");
    require(lines[2][0] == "render" && lines[2][4] == "frame" && lines[2][5] == "700" &&
        lines[2][6] == "1" && lines[2][7] == "1");
    require(lines[3][0] == "compute" && lines[3][3] == "2" && lines[3][6] == "0" && lines[3][7] == "0");
    active_frame_counters = nullptr;
}

// Retained groups: deltas build a tree, a refused delta leaves it as it was,
// and an unchanged content is told apart from a replaced one.
void group_deltas_build_the_tree_and_refuse_as_a_whole() {
    using namespace progpu::native;
    const auto fragment = [](float x) {
        semantic_scene_builder builder(0x9470U, 1U);
        std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
        require(builder.add_solid_brush({1.0F, 0.0F, 0.0F, 1.0F}, 1.0F, brush));
        progpu_native_analytic_primitive shape{};
        shape.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
        shape.x = x;
        shape.width = shape.height = 4.0F;
        shape.color = {1.0F, 1.0F, 1.0F, 1.0F};
        shape.transform = semantic_scene_builder::identity_transform();
        require(builder.draw_analytic({&shape, 1U}, {&brush, 1U}, {x, 0.0F, 4.0F, 4.0F}));
        std::vector<std::byte> bytes;
        require(builder.build(bytes));
        return bytes;
    };
    auto properties = groups::default_properties();
    groups::tree tree;
    {
        groups::delta_writer delta;
        delta.add(1U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, properties);
        delta.add(2U, 1U, PROGPU_NATIVE_GROUP_APPEND, properties);
        delta.add(3U, 1U, 0U, properties);
        delta.content(2U, fragment(0.0F));
        const auto result = tree.apply(delta.build(7U, 1U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS && result.record_count == 4U &&
            result.contents_replaced == 1U && tree.size() == 3U);
        const auto* parent = tree.find(1U);
        require(parent != nullptr && parent->children == std::vector<std::uint64_t>{3U, 2U});
        require(tree.find(2U)->content.size() == fragment(0.0F).size());
    }
    {
        // The same content again is unchanged; a property change keeps the content.
        groups::delta_writer delta;
        delta.content(2U, fragment(0.0F));
        properties.transform.m31 = 12.0F;
        properties.mask = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM;
        delta.properties(2U, properties);
        const auto result = tree.apply(delta.build(7U, 2U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS && result.contents_unchanged == 1U &&
            result.contents_replaced == 0U && tree.find(2U)->properties.transform.m31 == 12.0F &&
            tree.find(2U)->properties.opacity == 1.0F);
    }
    {
        // A delta with one bad record applies none of its records.
        groups::delta_writer delta;
        delta.add(4U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, groups::default_properties());
        delta.move(1U, 2U, PROGPU_NATIVE_GROUP_APPEND); // into its own subtree
        const auto result = tree.apply(delta.build(7U, 3U));
        require(result.status != PROGPU_NATIVE_STATUS_SUCCESS && result.error_record == 1U &&
            tree.find(4U) == nullptr && tree.size() == 3U);
    }
    for (int defect = 0; defect < 5; ++defect) {
        groups::delta_writer delta;
        auto bad = groups::default_properties();
        if (defect == 0) delta.remove(9U);
        if (defect == 1) delta.add(1U, groups::root_id, 0U, bad);
        if (defect == 2) { bad.opacity = 2.0F; delta.add(5U, groups::root_id, 0U, bad); }
        if (defect == 3) { bad.transform.m11 = std::numeric_limits<float>::infinity(); delta.add(5U, groups::root_id, 0U, bad); }
        if (defect == 4) { std::vector<std::byte> broken = fragment(1.0F); broken[4] = std::byte{0}; delta.content(2U, broken); }
        require(tree.apply(delta.build(7U, 4U)).status != PROGPU_NATIVE_STATUS_SUCCESS && tree.size() == 3U);
    }
    {
        // Moving and removing: the subtree goes with its group.
        groups::delta_writer delta;
        delta.move(3U, 2U, PROGPU_NATIVE_GROUP_APPEND);
        delta.add(6U, 3U, PROGPU_NATIVE_GROUP_APPEND, groups::default_properties());
        delta.remove(2U);
        delta.add(2U, groups::root_id, PROGPU_NATIVE_GROUP_APPEND, groups::default_properties());
        const auto result = tree.apply(delta.build(7U, 5U));
        require(result.status == PROGPU_NATIVE_STATUS_SUCCESS && tree.size() == 2U &&
            tree.find(3U) == nullptr && tree.find(6U) == nullptr && tree.find(2U)->content.empty() &&
            tree.find(1U)->children.empty() && tree.find(groups::root_id)->children ==
                std::vector<std::uint64_t>{1U, 2U});
    }
    std::vector<std::byte> header_only(sizeof(progpu_native_scene_header));
    require(tree.apply(header_only).status != PROGPU_NATIVE_STATUS_SUCCESS && tree.size() == 2U);
}

// The record of pipeline keys: a round trip, and records that are ignored.
void pipeline_record_round_trip_and_ignored_records() {
    using namespace progpu::native;
    pipeline_record::header identity{};
    identity.build = 0x1234U;
    identity.adapter = 0x5678U;
    identity.target_format = 18U;
    std::vector<pipeline_key> keys(3U);
    keys[0].family = static_cast<std::uint16_t>(pipeline_family::solid_rectangle);
    keys[0].variant = 7U;
    keys[1].family = static_cast<std::uint16_t>(pipeline_family::fixed_group_blend);
    keys[1].variant = 9U;
    keys[1].color_format = 18U;
    keys[2].family = static_cast<std::uint16_t>(pipeline_family::shader_effect);
    keys[2].program = 0xABCDEFU;
    const std::size_t size = pipeline_record::write({}, identity, keys);
    require(size == sizeof(pipeline_record::header) + 3U * sizeof(pipeline_key));
    std::vector<std::byte> bytes(size);
    require(pipeline_record::write(bytes, identity, keys) == size);
    require(pipeline_record::read(bytes, identity) == keys);
    for (int change = 0; change < 3; ++change) {
        auto other = identity;
        if (change == 0) other.build ^= 1U;
        if (change == 1) other.adapter ^= 1U;
        if (change == 2) other.target_format = 23U;
        require(pipeline_record::read(bytes, other).empty());
    }
    auto truncated = bytes;
    truncated.pop_back();
    require(pipeline_record::read(truncated, identity).empty());
    require(pipeline_record::read(std::span(bytes.data(), 8U), identity).empty());
    auto wrong_layout = bytes;
    wrong_layout[6] = std::byte{0xFF};
    require(pipeline_record::read(wrong_layout, identity).empty());
    auto unknown = keys;
    unknown[1].family = 0x7FFFU;
    std::vector<std::byte> unknown_bytes(size);
    (void)pipeline_record::write(unknown_bytes, identity, unknown);
    const auto skipped = pipeline_record::read(unknown_bytes, identity);
    require(skipped.size() == 2U && skipped[0] == keys[0] && skipped[1] == keys[2]);
    require(pipeline_record::read({}, identity).empty());
}

// Preflight path tile deduplication matches path_atlas_cache equivalence:
// repeated draws of the same resource or distinct resources with identical
// geometry/raster bits budget a single tile, while any geometry, transform,
// subpixel phase, fill rule, sample grid, or boolean-program difference
// budgets an independent tile.
void preflight_path_tile_deduplication_matches_atlas_cache() {
    using namespace progpu::native;
    const auto line = [](float x0, float y0, float x1, float y1) noexcept {
        return progpu_native_path_segment{
            {x0, y0}, {x1, y1}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    };
    const std::array<progpu_native_path_segment, 4U> segs_a{{
        line(0.0F, 0.0F, 1660.0F, 0.0F),
        line(1660.0F, 0.0F, 1660.0F, 1030.0F),
        line(1660.0F, 1030.0F, 0.0F, 1030.0F),
        line(0.0F, 1030.0F, 0.0F, 0.0F),
    }};
    const auto segs_b = segs_a; // Distinct memory with identical bytes.
    auto segs_c = segs_a;
    segs_c[1].p1.y = 1031.0F;
    segs_c[2].p0.y = 1031.0F;

    progpu_native_scene_path_fill path{};
    path.segment_offset = 0U;
    path.segment_count = segs_a.size();
    path.min_x = 0.0F;
    path.min_y = 0.0F;
    path.max_x = 1660.0F;
    path.max_y = 1030.0F;
    path.transform = {2.0F, 0.0F, 0.0F, 2.0F, 0.0F, 0.0F};
    path.fill_rule = PROGPU_NATIVE_FILL_RULE_NON_ZERO;
    path.sample_grid = 4U;

    const float scale = compute_path_raster_scale(2.0F, false, true);
    require(scale == 2.0F);
    require(compute_path_raster_scale(2.00001F, false, false) == 2.0F);
    const auto bits_a = make_path_raster_bits(path, scale, 0.0F, 0.0F, false);
    const auto bits_subpixel = make_path_raster_bits(path, scale, 0.25F, 0.0F, false);
    auto path_eo = path;
    path_eo.fill_rule = PROGPU_NATIVE_FILL_RULE_EVEN_ODD;
    const auto bits_eo = make_path_raster_bits(path_eo, scale, 0.0F, 0.0F, false);

    preflight_path_tile_table table{};
    std::uint64_t cached_hash = 0U;
    const auto* ptr_a = reinterpret_cast<const std::byte*>(segs_a.data());
    const auto* ptr_b = reinterpret_cast<const std::byte*>(segs_b.data());
    const auto* ptr_c = reinterpret_cast<const std::byte*>(segs_c.data());
    // First insert of resource A succeeds; 99 repeats of same resource deduplicate.
    require(table.try_insert(bits_a, path, ptr_a, nullptr, &cached_hash));
    require(cached_hash != 0U);
    for (int i = 0; i < 99; ++i) {
        require(!table.try_insert(bits_a, path, ptr_a, nullptr, &cached_hash));
    }
    // Distinct resource B with identical bytes also deduplicates.
    require(!table.try_insert(bits_a, path, ptr_b, nullptr, nullptr));
    require(table.size() == 1U);
    // Distinct geometry, subpixel phase, or fill rule each insert a new tile.
    require(table.try_insert(bits_a, path, ptr_c, nullptr, nullptr));
    require(table.try_insert(bits_subpixel, path, ptr_a, nullptr, &cached_hash));
    require(table.try_insert(bits_eo, path_eo, ptr_a, nullptr, &cached_hash));
    require(table.size() == 4U);

    // Boolean programs with identical node fields/segments deduplicate across
    // different segment offsets; differing boolean kind does not.
    std::array<progpu_native_path_segment, 8U> bool_segs{};
    for (std::size_t i = 0U; i < 4U; ++i) {
        bool_segs[i] = segs_a[i];
        bool_segs[4U + i] = segs_a[i];
    }
    progpu_native_scene_path_boolean_node leaf0{};
    leaf0.segment_offset = 0U;
    leaf0.segment_count = 4U;
    leaf0.min_x = 0.0F;
    leaf0.min_y = 0.0F;
    leaf0.max_x = 1660.0F;
    leaf0.max_y = 1030.0F;
    leaf0.fill_rule = PROGPU_NATIVE_FILL_RULE_NON_ZERO;
    leaf0.kind = PROGPU_NATIVE_PATH_BOOLEAN_LEAF;
    auto leaf1 = leaf0;
    leaf1.segment_offset = 4U;
    progpu_native_scene_path_fill bool_path0 = path;
    bool_path0.boolean_node_offset = 0U;
    bool_path0.boolean_node_count = 1U;
    progpu_native_scene_path_fill bool_path1 = path;
    bool_path1.segment_offset = 4U;
    bool_path1.boolean_node_offset = 0U;
    bool_path1.boolean_node_count = 1U;
    const auto* bool_seg_ptr = reinterpret_cast<const std::byte*>(bool_segs.data());
    require(table.try_insert(
        bits_a, bool_path0, bool_seg_ptr,
        reinterpret_cast<const std::byte*>(&leaf0), nullptr));
    require(!table.try_insert(
        bits_a, bool_path1, bool_seg_ptr,
        reinterpret_cast<const std::byte*>(&leaf1), nullptr));
    auto leaf_diff = leaf1;
    leaf_diff.fill_rule = PROGPU_NATIVE_FILL_RULE_EVEN_ODD;
    require(table.try_insert(
        bits_a, bool_path1, bool_seg_ptr,
        reinterpret_cast<const std::byte*>(&leaf_diff), nullptr));
    require(table.size() == 6U);
}

int main() {
    preflight_path_tile_deduplication_matches_atlas_cache();
    pipeline_record_round_trip_and_ignored_records();
    frame_counters_publish_and_pipeline_census_lines();
    group_deltas_build_the_tree_and_refuse_as_a_whole();
    require(progpu::native::tests::miter_or_bevel_join_triangles_and_masks());
    require(progpu::native::tests::miter_or_bevel_semantic_resources());
    require(progpu::native::tests::clipped_miter_triangles_and_flags());
    require(progpu::native::tests::wpf_path_join_triangles_and_flags());
    require(progpu::native::tests::wpf_path_join_semantic_atomic());
    require(run_shader_effect_translation_tests());
    require(run_shader_effect_arithmetic_tests());
    require(run_shader_effect_uniform_tests());
    native_texture_copy_staging_uses_portable_d3d12_alignment();
    translated_boolean_programs_split_into_independent_gpu_records();
    clipped_miter_join_uses_the_wpf_three_triangle_wedge();
    reversal_joins_match_wpf_collapsed_contours();
    native_webgpu_scopes_share_one_process_lock();
    native_queue_wait_observes_completion_without_timed_poll();
    native_submission_retirement_is_periodic_and_bounded();
    native_temporary_resources_follow_completed_submissions();
    native_buffer_growth_respects_the_portable_device_limit();
    semantic_contiguous_draws_merge_without_reordering();
    effect_plan_uses_three_bounded_intermediates();
    retained_residency_budget_tracks_allocation_lifetimes();
    retained_residency_budget_concurrent_admission_is_bounded();
    semantic_budget_counts_effected_depth_once();
    semantic_compilation_budget_is_checked();
    semantic_cache_budget_is_owner_keyed_and_bounded();
    semantic_brush_page_is_bounded_deduplicated_and_retained();
    semantic_mesh_brush_preserves_source_opacity_before_color_blend();
    require(progpu::native::tests::
        semantic_perlin_brush_table_is_exact_and_bounded());
    require(progpu::native::tests::
        semantic_image_sampling_payload_is_exact_and_bounded());
    require(progpu::native::tests::
        semantic_layer_coverage_mask_is_exact_and_bounded());
    require(progpu::native::tests::
        semantic_scene_builder_is_deterministic_and_valid());
    require(progpu::native::tests::
        semantic_scene_builder_vertex_mesh_is_owned_and_atomic());
    require(progpu::native::tests::
        semantic_scene_builder_source_coverage_is_owned_and_atomic());
    require(progpu::native::tests::semantic_scene_builder_source_paths_are_owned_and_atomic());
    require(progpu::native::tests::
        semantic_scene_builder_rgb_transport_is_owned_and_atomic());
    require(progpu::native::tests::
        semantic_scene_builder_target_clear_is_owned_and_atomic());
    require(progpu::native::tests::
        semantic_scene_builder_target_clear_preserves_input_owners());
    require(progpu::native::tests::
        semantic_scene_builder_append_capacity_is_amortized_and_atomic());
    require(progpu::native::tests::
        semantic_scene_builder_isolation_rejects_missing_layer_atomically());
    require(progpu::native::tests::
        semantic_scene_builder_clear_prepares_exact_aa_owner_chain());
    require(progpu::native::tests::
        semantic_scene_builder_axis_clip_area_is_explicit_and_atomic());
    require(progpu::native::tests::
        semantic_scene_builder_clear_rejects_nonclip_chain_atomically());
    require(progpu::native::tests::
        semantic_scene_builder_clear_counts_open_and_historical_children());
    require(progpu::native::tests::
        semantic_scene_builder_isolation_promotes_nearest_layer());
    require(progpu::native::tests::
        semantic_scene_builder_isolation_preserves_materialized_layers());
    require(progpu::native::tests::
        semantic_scene_builder_isolation_preserves_ordinary_elision());
    require(progpu::native::tests::
        semantic_scene_builder_isolation_tracks_depth_across_pop_and_reset());
    require(progpu::native::tests::
        semantic_scene_builder_isolation_rejects_historical_depth_atomically());
    require(progpu::native::tests::
        semantic_scene_builder_copies_outside_clips_atomically());
    require(progpu::native::tests::
        semantic_scene_builder_moves_sources_outside_clips_atomically());
    require(progpu::native::tests::
        semantic_scene_builder_bounds_composite_only_guidelines());
    require(progpu::native::tests::
        semantic_scene_builder_records_final_composite_clip());
    require(progpu::native::tests::
        semantic_scene_builder_preserves_shared_path_segments());
    require(progpu::native::tests::
        semantic_scene_builder_records_general_brushes());
    require(progpu::native::tests::
        semantic_scene_builder_records_native_svg_layers());
    require(progpu::native::tests::
        semantic_scene_builder_rejects_invalid_state());
    require(progpu::native::tests::
        semantic_scene_builder_reuses_retained_images());
    require(progpu::native::tests::
        semantic_scene_builder_records_image_patch_batches());
    require(progpu::native::tests::
        semantic_scene_builder_batches_compatible_image_draws());
    require(progpu::native::tests::
        semantic_scene_builder_serializes_external_images_pointer_free());
    require(progpu::native::tests::
        semantic_scene_builder_updates_retained_images_transactionally());
    require(progpu::native::tests::
        semantic_scene_builder_records_styled_glyph_runs());
    require(progpu::native::tests::
        semantic_scene_content_hashes_normalize_resource_ordinals());
    require(progpu::native::tests::
        semantic_scene_content_hashes_preserve_scene_ownership());
    require(progpu::native::tests::
        semantic_mapped_layers_preserve_bounded_copy_contract());
    require(progpu::native::tests::
        semantic_aliased_composite_bounds_preserve_pixel_centers());
    require(progpu::native::tests::
        semantic_linear_byte_opacity_is_explicit_and_atomic());
    require(progpu::native::tests::
        semantic_perspective_layer_is_explicit_and_atomic());
    require(progpu::native::tests::
        semantic_scene_builder_shares_glyph_segments_across_raster_sizes());
    require(progpu::native::tests::
        semantic_scene_builder_records_keyed_glyph_runs());
    require(progpu::native::tests::
        semantic_scene_builder_records_native_shaped_runs());
    require(progpu::native::tests::
        semantic_scene_builder_records_color_bitmap_glyphs());
    require(progpu::native::tests::
        semantic_scene_builder_records_layers_masks_and_effects());
    require(progpu::native::tests::
        semantic_scene_builder_preserves_stable_resource_identities());
    require(progpu::native::tests::
        semantic_scene_builder_records_retained_3d_families());
    require(progpu::native::tests::
        semantic_scene_builder_records_retained_hit_test_index());
    require(progpu::native::tests::
        semantic_scene_content_hashes_isolate_image_updates());
    require(progpu::native::tests::
        semantic_scene_builder_band_partitioning_and_recorder_are_sound());
    semantic_text_style_page_is_validated_deduplicated_and_retained();
    semantic_original_glyph_paint_wire_is_exact_and_independent();
    semantic_original_glyph_paint_blending_preserves_alpha_representation();
    compute_trace_is_opt_in_bounded_and_encoding_only();
    semantic_glyph_resource_identity_requires_exact_raster_bytes();
    path_size_batches_keep_original_uniforms_and_bound_work();
    glyph_raster_identity_uses_exact_selected_bytes_not_arena_offsets();
    glyph_atlas_cache_keeps_tiles_across_rebuilds_and_restarts_when_full();
    glyph_outline_registry_keeps_one_content_per_key();
    glyph_atlas_cache_finds_registered_outlines_by_key();
    glyph_keys_are_validated_exactly();
    content_hash_reads_words_and_keeps_ranges_apart();
    span_command_lists_hold_one_reference_and_replay_exactly();
    kept_span_bundles_follow_the_content_of_their_lists();
    mask_uniform_slots_keep_given_slots_until_the_frame_begins();
    semantic_color_glyph_resource_is_strictly_validated();
    semantic_effect_output_cache_requires_exact_retained_identity();
    gpu_records_preserve_alignment_phase_and_cache_identity();
    semantic_state_is_cpu_only_and_target_relative();
    semantic_state_and_layer_cursors_restore_scopes();
    semantic_static_guidelines_adjust_state_at_target_dpi();
    semantic_presentation_layers_keep_independent_device_domains();
    semantic_presentation_masks_share_device_coordinates();
    semantic_picture_raster_domain_is_separate_from_parent_sampling();
    semantic_presentation_effects_use_independent_physical_distances();
    semantic_presentation_geometry_maps_once_into_target_space();
    semantic_presentation_identity_tracks_every_device_field();
    semantic_presentation_damage_projects_outward_into_viewport();
    semantic_payload_validation_is_bounded_and_cpu_only();
    draw_state_resolution_is_cpu_only_and_bounded();
    return 0;
}
