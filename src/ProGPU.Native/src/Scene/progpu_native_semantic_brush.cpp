#include "progpu_native_semantic_brush.hpp"

#include "progpu_native_semantic_state.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstring>
#include <limits>
#include <new>
#include <unordered_map>
#include <vector>

namespace progpu::native::semantic {
namespace {

// Positions by key for one compile of a brush page: an open-addressed table that
// keeps its slots across the compiles of a thread, where a node-based map would
// allocate for every distinct brush of every frame.
template<typename Key, typename Hash>
class compile_positions final {
public:
    static constexpr std::uint32_t none = 0xFFFFFFFFU;

    // Empties the table for a compile of about `expected` keys: only that many
    // slots are cleared and used, so a small compile after a large one does not
    // clear the large one's table. Throws std::bad_alloc.
    void reset(std::size_t expected) {
        std::size_t size = 16U;
        while (size < expected * 2U && size < (std::size_t{1} << 30U)) {
            size *= 2U;
        }
        if (slots_.size() < size) {
            slots_.resize(size);
        }
        size_ = size;
        std::fill(slots_.begin(), slots_.begin() + static_cast<std::ptrdiff_t>(size_), slot{});
        count_ = 0U;
    }

    std::uint32_t find(const Key& key) const noexcept {
        const std::size_t mask = size_ - 1U;
        for (std::size_t at = Hash{}(key) & mask;; at = (at + 1U) & mask) {
            const slot& value = slots_[at];
            if (!value.used) {
                return none;
            }
            if (value.key == key) {
                return value.position;
            }
        }
    }

    // Adds a key the table does not hold. Throws std::bad_alloc.
    void add(const Key& key, std::uint32_t position) {
        if ((count_ + 1U) * 2U > size_) {
            std::vector<slot> grown(std::max(slots_.size(), size_ * 2U));
            for (std::size_t at = 0U; at < size_; ++at) {
                if (slots_[at].used) {
                    place(grown, size_ * 2U, slots_[at]);
                }
            }
            slots_.swap(grown);
            size_ *= 2U;
        }
        place(slots_, size_, slot{key, position, true});
        ++count_;
    }

private:
    struct slot {
        Key key{};
        std::uint32_t position = 0U;
        bool used = false;
    };

    static void place(std::vector<slot>& slots, std::size_t size, const slot& value) noexcept {
        const std::size_t mask = size - 1U;
        std::size_t at = Hash{}(value.key) & mask;
        while (slots[at].used) {
            at = (at + 1U) & mask;
        }
        slots[at] = value;
    }

    std::vector<slot> slots_{};
    std::size_t size_ = 0U;
    std::size_t count_ = 0U;
};

template<typename T>
T read_record(const std::byte* bytes, std::size_t offset) noexcept {
    T value{};
    std::memcpy(&value, bytes + offset, sizeof(value));
    return value;
}

progpu_native_scene_resource read_resource(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    std::uint32_t index) noexcept {
    return read_record<progpu_native_scene_resource>(
        bytes,
        header.resource_offset +
            static_cast<std::size_t>(index) * header.resource_stride);
}

progpu_native_scene_command read_command(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    std::uint32_t index) noexcept {
    return read_record<progpu_native_scene_command>(
        bytes,
        header.command_offset +
            static_cast<std::size_t>(index) * header.command_stride);
}

struct brush_variant_key final {
    std::uint32_t resource_index = 0U;
    std::uint32_t local_index = 0U;
    std::uint32_t opacity_bits = 0U;

    bool operator==(const brush_variant_key&) const = default;
};

struct brush_variant_hash final {
    std::size_t operator()(const brush_variant_key& key) const noexcept {
        std::uint64_t value = key.resource_index;
        value = (value * 0x9e3779b185ebca87ULL) ^ key.local_index;
        value = (value * 0x9e3779b185ebca87ULL) ^ key.opacity_bits;
        return static_cast<std::size_t>(value ^ (value >> 32U));
    }
};

struct brush_stop_key final {
    std::uint32_t resource_index = 0U;
    std::uint32_t stop_offset = 0U;
    std::uint32_t stop_count = 0U;

    bool operator==(const brush_stop_key&) const = default;
};

struct brush_stop_hash final {
    std::size_t operator()(const brush_stop_key& key) const noexcept {
        std::uint64_t value = key.resource_index;
        value = (value * 0x9e3779b185ebca87ULL) ^ key.stop_offset;
        value = (value * 0x9e3779b185ebca87ULL) ^ key.stop_count;
        return static_cast<std::size_t>(value ^ (value >> 32U));
    }
};

progpu_native_scene_brush solid_sentinel() noexcept {
    progpu_native_scene_brush brush{};
    brush.type = PROGPU_NATIVE_SCENE_BRUSH_SOLID;
    brush.opacity = 1.0F;
    brush.coordinate_transform0[0] = 1.0F;
    brush.coordinate_transform1[1] = 1.0F;
    return brush;
}

} // namespace

static_assert(sizeof(progpu_native_scene_brush) == 256U);
static_assert(offsetof(progpu_native_scene_brush, opacity) == 4U);
static_assert(offsetof(progpu_native_scene_brush, stop_offset) == 52U);
static_assert(offsetof(progpu_native_scene_brush, colors) == 64U);
static_assert(offsetof(progpu_native_scene_brush, offsets0) == 192U);
static_assert(offsetof(
    progpu_native_scene_brush, coordinate_transform0) == 224U);
static_assert(sizeof(progpu_native_scene_gradient_stop) == 32U);
static_assert(offsetof(progpu_native_scene_gradient_stop, offset) == 16U);
static_assert(sizeof(progpu_native_scene_draw_brushes) == 16U);

bool validate_brush_table(
    const std::byte* bytes,
    const progpu_native_scene_resource& resource,
    std::uint32_t& error_offset) noexcept {
    error_offset = resource.payload_offset;
    if (bytes == nullptr || resource.payload_size == 0U ||
        resource.payload_size % sizeof(progpu_native_scene_brush) != 0U ||
        resource.auxiliary_size %
            sizeof(progpu_native_scene_gradient_stop) != 0U) {
        return false;
    }
    const std::uint32_t brush_count = resource.payload_size /
        sizeof(progpu_native_scene_brush);
    const std::uint32_t stop_count = resource.auxiliary_size /
        sizeof(progpu_native_scene_gradient_stop);
    if (brush_count == 0U ||
        brush_count > PROGPU_NATIVE_SCENE_MAX_BRUSHES ||
        stop_count > PROGPU_NATIVE_SCENE_MAX_GRADIENT_STOPS) {
        return false;
    }
    for (std::uint32_t index = 0U; index < brush_count; ++index) {
        const std::uint32_t offset = resource.payload_offset +
            index * sizeof(progpu_native_scene_brush);
        const auto brush = read_record<progpu_native_scene_brush>(
            bytes,
            offset);
        if (!is_valid_semantic_brush(
                brush,
                std::span<const progpu_native_scene_gradient_stop>(
                    reinterpret_cast<
                        const progpu_native_scene_gradient_stop*>(
                            bytes + resource.auxiliary_offset),
                    stop_count))) {
            error_offset = offset;
            return false;
        }
    }
    return true;
}

bool validate_draw_brushes(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    const progpu_native_scene_command& command,
    std::uint32_t expected_count,
    std::uint32_t& error_offset) noexcept {
    error_offset = command.payload_offset;
    if (command.payload_size == 0U) {
        return command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE && command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH;
    }
    if (bytes == nullptr ||
        command.payload_size < sizeof(progpu_native_scene_draw_brushes)) {
        return false;
    }
    const auto draw = read_record<progpu_native_scene_draw_brushes>(
        bytes,
        command.payload_offset);
    const std::uint64_t expected_size = sizeof(draw) +
        static_cast<std::uint64_t>(draw.brush_count) * sizeof(std::uint32_t) +
        ((command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE || command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH) ? sizeof(progpu_native_scene_source_coverage_frame) : 0U);
    if (draw.struct_size != sizeof(draw) || draw.reserved != 0U ||
        draw.brush_count == 0U || draw.brush_count != expected_count ||
        draw.brush_count > PROGPU_NATIVE_SCENE_MAX_DRAW_BRUSH_INDICES ||
        expected_size != command.payload_size ||
        draw.brush_resource_index >= header.resource_count) {
        return false;
    }
    const auto resource = read_resource(
        bytes,
        header,
        draw.brush_resource_index);
    if (resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE ||
        resource.payload_size % sizeof(progpu_native_scene_brush) != 0U) {
        return false;
    }
    const std::uint32_t brush_count = resource.payload_size /
        sizeof(progpu_native_scene_brush);
    for (std::uint32_t index = 0U; index < draw.brush_count; ++index) {
        const std::uint32_t offset = command.payload_offset + sizeof(draw) +
            index * sizeof(std::uint32_t);
        const auto brush_index = read_record<std::uint32_t>(bytes, offset);
        if (brush_index >= brush_count) {
            error_offset = offset;
            return false;
        }
    }
    return true;
}

bool compile_brush_page(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    std::uint64_t scene_hash,
    semantic_brush_page& page) noexcept {
    // The page is compiled into the containers of the page before, which keep
    // their capacity: a large scene compiled again on every frame does not grow
    // them from nothing each time. A failed compile leaves the page invalid.
    semantic_brush_page compiled{};
    compiled.brushes = std::move(page.brushes);
    compiled.gradient_stops = std::move(page.gradient_stops);
    compiled.remapped_indices = std::move(page.remapped_indices);
    compiled.command_draws = std::move(page.command_draws);
    page = semantic_brush_page{};
    compiled.brushes.clear();
    compiled.gradient_stops.clear();
    compiled.remapped_indices.clear();
    compiled.command_draws.clear();
    try {
        // A scene of a few commands (a retained group's) keeps a few brushes: the
        // page is kept with its compile, so it reserves no more than its commands.
        const std::size_t expected = std::min<std::size_t>(64U, header.command_count + 1U);
        compiled.brushes.reserve(expected);
        compiled.gradient_stops.reserve(expected);
        compiled.command_draws.resize(header.command_count);
        compiled.brushes.push_back(solid_sentinel());
        compiled.gradient_stops.push_back({});

        thread_local compile_positions<brush_variant_key, brush_variant_hash> variants;
        thread_local compile_positions<brush_stop_key, brush_stop_hash> stop_ranges;
        thread_local std::vector<std::uint32_t> unit_opacity_remap;
        variants.reset(static_cast<std::size_t>(header.command_count) + 1U);
        stop_ranges.reset(std::min<std::size_t>(32U, static_cast<std::size_t>(header.command_count) + 1U));
        std::uint32_t unit_remap_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
        unit_opacity_remap.clear();
        semantic_state_cursor state_cursor(bytes, header);
        for (std::uint32_t command_index = 0U;
             command_index < header.command_count;
             ++command_index) {
            const auto command = read_command(bytes, header, command_index);
            const std::uint32_t kind = command.kind;
            const bool is_stack_cmd = kind == PROGPU_NATIVE_SCENE_COMMAND_SAVE ||
                kind == PROGPU_NATIVE_SCENE_COMMAND_RESTORE ||
                kind == PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER ||
                kind == PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER;
            if (is_stack_cmd) {
                (void)state_cursor.advance(command);
                continue;
            }
            const bool painted = kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN;
            if ((!painted && kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC &&
                    kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH &&
                    kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH &&
                    kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY &&
                    kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_POINT_BATCH &&
                    kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH &&
                    kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE &&
                    kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH) ||
                command.payload_size == 0U) {
                continue;
            }
            const auto state = state_cursor.advance(command);
            progpu_native_scene_painted_glyph_draw painted_draw{};
            if (painted) {
                painted_draw = read_record<progpu_native_scene_painted_glyph_draw>(bytes, command.payload_offset);
                const auto paint = read_record<progpu_native_scene_glyph_paint>(bytes,
                    command.payload_offset + sizeof(painted_draw));
                if (paint.kind != PROGPU_NATIVE_SCENE_GLYPH_PAINT_MATERIAL) continue;
            }
            const auto draw = painted
                ? progpu_native_scene_draw_brushes{sizeof(progpu_native_scene_draw_brushes),
                    painted_draw.paint_resource_index, 1U, 0U}
                : read_record<progpu_native_scene_draw_brushes>(bytes, command.payload_offset);
            const auto resource = read_resource(
                bytes,
                header,
                draw.brush_resource_index);
            const float opacity = (kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH ||
                kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE)
                ? 1.0F
                : state.opacity;
            const bool use_unit_remap = opacity == 1.0F;
            if (use_unit_remap && unit_remap_resource != draw.brush_resource_index) {
                unit_remap_resource = draw.brush_resource_index;
                const std::size_t table_count = resource.payload_size / sizeof(progpu_native_scene_brush);
                unit_opacity_remap.assign(std::min<std::size_t>(table_count, 4096U), PROGPU_NATIVE_SCENE_NO_INDEX);
            }
            auto& draw_record = compiled.command_draws[command_index];
            draw_record.first_index = static_cast<std::uint32_t>(
                compiled.remapped_indices.size());
            draw_record.index_count = draw.brush_count;
            compiled.remapped_indices.reserve(
                compiled.remapped_indices.size() + draw.brush_count);
            for (std::uint32_t index = 0U;
                 index < draw.brush_count;
                 ++index) {
                const auto local_index = painted ? painted_draw.paint_index : read_record<std::uint32_t>(
                    bytes,
                    command.payload_offset + sizeof(draw) +
                        static_cast<std::size_t>(index) * sizeof(std::uint32_t));
                if (use_unit_remap && local_index < unit_opacity_remap.size()) {
                    const std::uint32_t fast = unit_opacity_remap[local_index];
                    if (fast != PROGPU_NATIVE_SCENE_NO_INDEX) {
                        compiled.remapped_indices.push_back(fast);
                        continue;
                    }
                }
                const brush_variant_key key{
                    draw.brush_resource_index,
                    local_index,
                    std::bit_cast<std::uint32_t>(opacity)};
                const auto found = variants.find(key);
                if (found != variants.none) {
                    if (use_unit_remap && local_index < unit_opacity_remap.size()) {
                        unit_opacity_remap[local_index] = found;
                    }
                    compiled.remapped_indices.push_back(found);
                    continue;
                }
                if (compiled.brushes.size() >
                        PROGPU_NATIVE_SCENE_MAX_BRUSHES ||
                    compiled.brushes.size() >= (1U << 24U)) {
                    return false;
                }
                auto brush = read_record<progpu_native_scene_brush>(
                    bytes,
                    resource.payload_offset +
                        static_cast<std::size_t>(local_index) *
                            sizeof(progpu_native_scene_brush));
                brush.opacity *= opacity;
                const std::uint32_t physical_stop_count =
                    semantic_brush_stored_stop_count(brush);
                if (physical_stop_count != 0U) {
                    const brush_stop_key stop_key{
                        draw.brush_resource_index,
                        brush.stop_offset,
                        physical_stop_count};
                    const auto retained_range = stop_ranges.find(stop_key);
                    if (retained_range != stop_ranges.none) {
                        brush.stop_offset = retained_range;
                    } else {
                        const std::size_t retained_stop_count =
                            compiled.gradient_stops.size() - 1U;
                        if (physical_stop_count >
                            PROGPU_NATIVE_SCENE_MAX_GRADIENT_STOPS -
                                retained_stop_count) {
                            return false;
                        }
                        const auto packed_stop_offset =
                            static_cast<std::uint32_t>(
                                compiled.gradient_stops.size());
                        for (std::uint32_t stop_index = 0U;
                             stop_index < physical_stop_count;
                             ++stop_index) {
                            compiled.gradient_stops.push_back(
                                read_record<
                                    progpu_native_scene_gradient_stop>(
                                    bytes,
                                    resource.auxiliary_offset +
                                        static_cast<std::size_t>(
                                            brush.stop_offset + stop_index) *
                                            sizeof(
                                                progpu_native_scene_gradient_stop)));
                        }
                        stop_ranges.add(stop_key, packed_stop_offset);
                        brush.stop_offset = packed_stop_offset;
                    }
                    if (brush.stop_offset == 0U) {
                        return false;
                    }
                }
                const auto packed_index = static_cast<std::uint32_t>(
                    compiled.brushes.size());
                compiled.brushes.push_back(brush);
                variants.add(key, packed_index);
                if (use_unit_remap && local_index < unit_opacity_remap.size()) {
                    unit_opacity_remap[local_index] = packed_index;
                }
                compiled.remapped_indices.push_back(packed_index);
            }
        }
        compiled.scene_hash = scene_hash;
        compiled.cache_valid = true;
        page = std::move(compiled);
        return true;
    } catch (const std::bad_alloc&) {
        return false;
    } catch (...) {
        return false;
    }
}

bool try_get_draw_brush_index(
    const semantic_brush_page& page,
    std::uint32_t command_index,
    std::uint32_t record_index,
    std::uint32_t& brush_index) noexcept {
    brush_index = 0U;
    if (command_index >= page.command_draws.size()) {
        return false;
    }
    const auto draw = page.command_draws[command_index];
    if (draw.index_count == 0U) {
        return true;
    }
    if (record_index >= draw.index_count ||
        draw.first_index > page.remapped_indices.size() ||
        draw.index_count >
            page.remapped_indices.size() - draw.first_index) {
        return false;
    }
    const std::size_t index =
        static_cast<std::size_t>(draw.first_index) + record_index;
    if (index >= page.remapped_indices.size()) {
        return false;
    }
    brush_index = page.remapped_indices[index];
    return brush_index < page.brushes.size();
}

const progpu_native_scene_brush* try_get_packed_brush(
    const semantic_brush_page& page,
    std::uint32_t brush_index) noexcept {
    return brush_index < page.brushes.size()
        ? &page.brushes[brush_index]
        : nullptr;
}

} // namespace progpu::native::semantic
