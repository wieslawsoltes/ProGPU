#pragma once

#include "progpu_native_container_bytes.hpp"
#include "progpu_native.h"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <span>
#include <unordered_map>
#include <vector>

namespace progpu::native {

// Where a path's coverage sits in the path atlas.
struct path_atlas_tile {
    std::uint32_t atlas_x = 0U;
    std::uint32_t atlas_y = 0U;
    std::uint32_t width = 0U;
    std::uint32_t height = 0U;
};

// What a path's coverage is made from besides its segments: its bounds, the
// raster scale and subpixel phases, the fill rule, the sample grid and how a
// signed-winding program is staged. Compared bit for bit.
using path_raster_bits = std::array<std::uint32_t, 10U>;

// The content of a path as its coverage reads it: its segments and, for a
// boolean program, each node with its segments. The offsets into the frame are
// not part of it, so the same path in another compile (another group's, or the
// next compile of a scene) finds its tile. Written into `bytes`, which the caller
// keeps between paths. May throw std::bad_alloc.
template<typename Path, typename Node>
void write_path_content(const Path& path, const Node* nodes,
    std::span<const progpu_native_path_segment> segments, std::vector<std::byte>& bytes) {
    bytes.clear();
    const auto append = [&bytes](const void* data, std::size_t size) {
        const auto* first = static_cast<const std::byte*>(data);
        bytes.insert(bytes.end(), first, first + size);
    };
    append(segments.data() + path.segment_offset, path.segment_count * sizeof(progpu_native_path_segment));
    for (std::size_t index = 0U; index < path.boolean_node_count; ++index) {
        const auto& node = nodes[path.boolean_node_offset + index];
        const std::array<std::uint32_t, 10U> fields{static_cast<std::uint32_t>(node.segment_count),
            static_cast<std::uint32_t>(static_cast<std::uint64_t>(node.segment_count) >> 32U),
            std::bit_cast<std::uint32_t>(node.min_x), std::bit_cast<std::uint32_t>(node.min_y),
            std::bit_cast<std::uint32_t>(node.max_x), std::bit_cast<std::uint32_t>(node.max_y), node.fill_rule,
            node.kind, node.reserved0, node.reserved1};
        append(fields.data(), sizeof(fields));
        append(segments.data() + node.segment_offset, node.segment_count * sizeof(progpu_native_path_segment));
    }
}

// The hash of a path's content and raster bits, eight bytes at a time.
inline std::uint64_t path_content_hash(const path_raster_bits& bits, std::span<const std::byte> content) noexcept {
    std::uint64_t hash = 0x9E3779B97F4A7C15ULL;
    const auto mix = [&hash](std::uint64_t word) noexcept {
        hash ^= word;
        hash *= 0xBF58476D1CE4E5B9ULL;
        hash ^= hash >> 31U;
    };
    for (std::size_t index = 0U; index < bits.size(); index += 2U) {
        mix(static_cast<std::uint64_t>(bits[index]) | (static_cast<std::uint64_t>(bits[index + 1U]) << 32U));
    }
    std::size_t offset = 0U;
    for (; offset + 8U <= content.size(); offset += 8U) {
        std::uint64_t word = 0U;
        std::memcpy(&word, content.data() + offset, 8U);
        mix(word);
    }
    if (offset != content.size()) {
        std::uint64_t word = 0U;
        std::memcpy(&word, content.data() + offset, content.size() - offset);
        mix(word);
    }
    mix(content.size());
    return hash;
}

// The tiles of the path atlas the scene path keeps across compiles
// (docs/native/retained-groups.md). A tile is found by the content of its path,
// checked against a copy the cache owns, so that the same path in any compiled
// scene (a retained group's, or the next compile of a whole scene) keeps its tile
// and is not rasterized again.
//
// Every clear starts a new epoch. Within an epoch tiles are only added, never
// moved or overwritten: path vertices built against the tiles of one epoch stay
// valid while it lasts. The atlas texture may grow within an epoch; it is then
// copied, so the tiles keep their place.
//
// The cache also counts the texels its epoch placed and those the compiled
// scenes of the epoch use (`live`), so that a full atlas holding mostly tiles no
// compiled scene uses starts a new epoch instead of growing.
class path_atlas_cache {
public:
    std::uint64_t epoch() const noexcept { return epoch_; }

    const path_atlas_tile* find(std::uint64_t hash, const path_raster_bits& bits,
        std::span<const std::byte> content) const noexcept {
        const auto range = entries_.equal_range(hash);
        for (auto entry = range.first; entry != range.second; ++entry) {
            const auto& value = entry->second;
            if (value.bits == bits && value.content.size() == content.size() &&
                (content.empty() || std::memcmp(value.content.data(), content.data(), content.size()) == 0)) {
                return &value.tile;
            }
        }
        return nullptr;
    }

    // May throw std::bad_alloc; the cache is unchanged then.
    void insert(std::uint64_t hash, const path_raster_bits& bits, std::span<const std::byte> content,
        const path_atlas_tile& tile) {
        entries_.emplace(hash, entry{bits, std::vector<std::byte>(content.begin(), content.end()), tile});
        placed_ += area(tile);
    }

    void clear() noexcept {
        entries_.clear();
        x_ = 2U;
        y_ = 2U;
        row_height_ = 0U;
        placed_ = 0U;
        live_ = 0U;
        ++epoch_;
    }

    bool empty() const noexcept { return entries_.empty(); }

    // The shelf the next tile goes on: its left edge, its top and its height.
    std::uint32_t x() const noexcept { return x_; }
    std::uint32_t y() const noexcept { return y_; }
    std::uint32_t row_height() const noexcept { return row_height_; }
    void set_cursor(std::uint32_t x, std::uint32_t y, std::uint32_t row_height) noexcept {
        x_ = x;
        y_ = y;
        row_height_ = row_height;
    }

    // The texels the epoch placed, with the gaps around them.
    std::uint64_t placed() const noexcept { return placed_; }
    // The texels the compiled scenes of the epoch use (counted once per path).
    std::uint64_t live() const noexcept { return live_; }

    // A compiled scene that used `old_area` texels of the epoch `old_epoch` now
    // uses `new_area` of this one.
    void retain(std::uint64_t old_epoch, std::uint64_t old_area, std::uint64_t new_area) noexcept {
        release(old_epoch, old_area);
        live_ += new_area;
    }

    // A compiled scene that used `area` texels of the epoch `epoch` uses none.
    void release(std::uint64_t epoch, std::uint64_t area) noexcept {
        if (epoch == epoch_) {
            live_ -= std::min(live_, area);
        }
    }

    static std::uint64_t area(const path_atlas_tile& tile) noexcept {
        return static_cast<std::uint64_t>(tile.width + 2U) * (tile.height + 2U);
    }

    // The heap bytes of the cache, with the path bytes it keeps as keys, and
    // the count of its tiles.
    std::uint64_t memory_bytes() const noexcept {
        std::uint64_t total = hash_bytes(entries_);
        for (const auto& [hash, value] : entries_) total += vector_bytes(value.content);
        return total;
    }
    std::size_t tile_count() const noexcept { return entries_.size(); }

private:
    struct entry {
        path_raster_bits bits;
        std::vector<std::byte> content;
        path_atlas_tile tile;
    };
    std::unordered_multimap<std::uint64_t, entry> entries_;
    std::uint32_t x_ = 2U;
    std::uint32_t y_ = 2U;
    std::uint32_t row_height_ = 0U;
    std::uint64_t placed_ = 0U;
    std::uint64_t live_ = 0U;
    std::uint64_t epoch_ = 1U;
};

} // namespace progpu::native
