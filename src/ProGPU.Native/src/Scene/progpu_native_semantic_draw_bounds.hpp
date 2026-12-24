#pragma once

// The pixels a draw of the analytic or the glyph family can touch, derived on the
// CPU from what the GPU's vertex stages do with the compiled records. Draws whose
// bounds do not overlap can be drawn in either order with the same pixels, which
// lets draws of one family be batched across draws of another.
//
// The rules hold for a pass whose frame uniforms are create_uniforms' (their `mvp`
// and `view` are the identity):
//
// - Analytic draws (Vector.wgsl `vs_main`): the device position of a vertex is
//   `projection * worldPos`, and `worldPos` is the vertex position, with `mvp` or
//   `view` applied for the static and GPU-transformed kinds, for every shape kind
//   but those the vertex stage moves itself: strokes and hairline lines (3, 5, 6,
//   19, 20), arcs (12), the hairline caps and joins (22, 23), 3D (8) and source
//   coverage (26, 27). The late-transform padding of hairline SDF and polygon SDF
//   shapes is `r / sigma - r` for the smallest singular value sigma of `mvp`, zero
//   for the identity. A draw of a kind left out has no bounds.
// - Glyph draws (TextGlyphGeometryCommon.wgsl `text_glyph_vertex`): the four
//   corners of an instance's quad, from its bearing and size over the DPI scale,
//   its scale ratio, bold offset and italic skew, along its basis; `mvp` is the
//   identity, so the use of it changes nothing.

#include "progpu_native_gpu_records.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <limits>
#include <span>
#include <vector>

namespace progpu::native::draw_bounds {

// The pixels a draw can touch: [x0, x1) by [y0, y1) in target pixels.
struct pixel_bounds final {
    std::int32_t x0 = 0;
    std::int32_t y0 = 0;
    std::int32_t x1 = 0;
    std::int32_t y1 = 0;
};

inline bool overlaps(const pixel_bounds& a, const pixel_bounds& b) noexcept {
    return a.x0 < b.x1 && b.x0 < a.x1 && a.y0 < b.y1 && b.y0 < a.y1;
}

inline pixel_bounds united(const pixel_bounds& a, const pixel_bounds& b) noexcept {
    return {std::min(a.x0, b.x0), std::min(a.y0, b.y0), std::max(a.x1, b.x1), std::max(a.y1, b.y1)};
}

// The corners of what a draw rasterizes, in DIPs, as pixel bounds.
class bounds_accumulator final {
public:
    void add(float x, float y) noexcept {
        if (!std::isfinite(x) || !std::isfinite(y)) {
            finite_ = false;
            return;
        }
        min_x_ = std::min(min_x_, x);
        min_y_ = std::min(min_y_, y);
        max_x_ = std::max(max_x_, x);
        max_y_ = std::max(max_y_, y);
    }

    // The projection of the pass maps a DIP to `dpi_scale` pixels
    // (create_uniforms). A pixel is touched only when one of its samples lies in a
    // triangle of the draw, so it lies in [floor(min), ceil(max)) of the device
    // coordinates; a sixteenth of a pixel more on each side covers the rounding of
    // the GPU's arithmetic against the CPU's and the snapping of the rasterizer.
    bool pixels(float dpi_scale, pixel_bounds& out) const noexcept {
        if (!finite_ || !(min_x_ <= max_x_) || !(min_y_ <= max_y_)) {
            return false;
        }
        constexpr double margin = 1.0 / 16.0;
        static constexpr double limit = 1073741824.0;
        const double scale = dpi_scale;
        const auto clamp = [](double value) noexcept {
            return static_cast<std::int32_t>(std::clamp(value, -limit, limit));
        };
        out.x0 = clamp(std::floor(min_x_ * scale - margin));
        out.y0 = clamp(std::floor(min_y_ * scale - margin));
        out.x1 = clamp(std::ceil(max_x_ * scale + margin));
        out.y1 = clamp(std::ceil(max_y_ * scale + margin));
        return true;
    }

private:
    float min_x_ = std::numeric_limits<float>::infinity();
    float min_y_ = std::numeric_limits<float>::infinity();
    float max_x_ = -std::numeric_limits<float>::infinity();
    float max_y_ = -std::numeric_limits<float>::infinity();
    bool finite_ = true;
};

// The bounds of an indexed analytic draw of `count` indices from `first`, its
// vertices at `base_vertex` plus each index. False when the draw holds a shape
// kind the vertex stage moves itself, or reads outside the arrays.
inline bool analytic(std::span<const vector_vertex> vertices, std::span<const std::uint32_t> indices,
    std::uint32_t first, std::uint32_t count, std::int32_t base_vertex, float dpi_scale,
    pixel_bounds& out) noexcept {
    if (!(dpi_scale > 0.0F) || count == 0U || first > indices.size() || count > indices.size() - first) {
        return false;
    }
    bounds_accumulator bounds;
    for (std::uint32_t index = first; index < first + count; ++index) {
        const std::int64_t vertex_index = static_cast<std::int64_t>(indices[index]) + base_vertex;
        if (vertex_index < 0 || static_cast<std::uint64_t>(vertex_index) >= vertices.size()) {
            return false;
        }
        const auto& vertex = vertices[static_cast<std::size_t>(vertex_index)];
        // The shape kind as the vertex stage decodes it.
        float encoded = vertex.shape_type;
        if (!std::isfinite(encoded)) {
            return false;
        }
        if (encoded >= 1000.0F) {
            encoded -= 1000.0F;
        }
        if (encoded >= 195.0F) {
            encoded -= 200.0F;
        } else if (encoded >= 95.0F) {
            encoded -= 100.0F;
        }
        const float rounded = std::round(encoded);
        if (rounded < 0.0F) {
            return false;
        }
        switch (static_cast<std::uint32_t>(rounded)) {
            case 3U:
            case 5U:
            case 6U:
            case 8U:
            case 12U:
            case 19U:
            case 20U:
            case 22U:
            case 23U:
            case 26U:
            case 27U:
                return false;
            default:
                break;
        }
        bounds.add(vertex.position[0], vertex.position[1]);
    }
    return bounds.pixels(dpi_scale, out);
}

// The bounds of `count` glyph instances from `first`.
inline bool glyphs(std::span<const gpu_glyph_instance> instances, std::uint32_t first, std::uint32_t count,
    float dpi_scale, pixel_bounds& out) noexcept {
    if (!(dpi_scale > 0.0F) || count == 0U || first > instances.size() || count > instances.size() - first) {
        return false;
    }
    bounds_accumulator bounds;
    for (std::uint32_t index = first; index < first + count; ++index) {
        const auto& glyph = instances[index];
        const float scale = glyph.scale_bold_italic_flags[0];
        const float bold = glyph.scale_bold_italic_flags[1];
        const float italic = glyph.scale_bold_italic_flags[2];
        const float bear_x = glyph.bear_size[0] / dpi_scale;
        const float bear_y = glyph.bear_size[1] / dpi_scale;
        const float size_x = glyph.bear_size[2] / dpi_scale;
        const float size_y = glyph.bear_size[3] / dpi_scale;
        const float lx0 = bear_x * scale + bold;
        const float ly0 = bear_y * scale;
        const float lx1 = lx0 + size_x * scale;
        const float ly1 = ly0 + size_y * scale;
        const std::array<std::array<float, 2U>, 4U> corners{{{lx0 - ly0 * italic, ly0},
            {lx1 - ly0 * italic, ly0}, {lx1 - ly1 * italic, ly1}, {lx0 - ly1 * italic, ly1}}};
        for (const auto& corner : corners) {
            bounds.add(glyph.snapped_logical_position[0] + corner[0] * glyph.basis_x[0] + corner[1] * glyph.basis_y[0],
                glyph.snapped_logical_position[1] + corner[0] * glyph.basis_x[1] + corner[1] * glyph.basis_y[1]);
        }
    }
    return bounds.pixels(dpi_scale, out);
}

// The bounds of `count` direct upright 32-byte glyph instances from `first`.
inline bool upright_glyphs(std::span<const gpu_upright_glyph_instance> instances, std::uint32_t first,
    std::uint32_t count, float dpi_scale, pixel_bounds& out) noexcept {
    if (!(dpi_scale > 0.0F) || count == 0U || first > instances.size() || count > instances.size() - first) {
        return false;
    }
    const float inv_dpi = 1.0F / dpi_scale;
    bounds_accumulator bounds;
    for (std::uint32_t index = first; index < first + count; ++index) {
        const auto& g = instances[index];
        const float sx = g.color_rgba8 != 0U ? std::bit_cast<float>(g.color_rgba8) : 1.0F;
        const float sy = g.flags != 0U ? std::bit_cast<float>(g.flags) : 1.0F;
        const float w = static_cast<float>(g.atlas_wh & 0xFFFFU) * inv_dpi * sx;
        const float h = static_cast<float>(g.atlas_wh >> 16U) * inv_dpi * sy;
        bounds.add(g.pos_xy[0], g.pos_xy[1]);
        bounds.add(g.pos_xy[0] + w, g.pos_xy[1] + h);
    }
    return bounds.pixels(dpi_scale, out);
}

// The levels of the draws placed so far, by cells of the target: for each cell,
// the draws that touch it with their bounds, level and key.
class level_grid final {
public:
    level_grid() = default;

    level_grid(std::uint32_t width, std::uint32_t height) {
        reset(width, height);
    }

    void reset(std::uint32_t width, std::uint32_t height) {
        const std::int32_t cols = cells(width);
        const std::int32_t rows = cells(height);
        const std::size_t cell_count =
            static_cast<std::size_t>(cols) * static_cast<std::size_t>(rows);
        if (cols != columns_ || rows != rows_ || cells_.size() != cell_count) {
            columns_ = cols;
            rows_ = rows;
            cells_.assign(cell_count, cell_header{});
            stamp_ = 1U;
        } else {
            if (++stamp_ == 0U) {
                for (auto& c : cells_) {
                    c.stamp = 0U;
                }
                stamp_ = 1U;
            }
        }
        entries_.clear();
        large_entries_.clear();
        large_max_level_ = 0U;
        placed_ = false;
        highest_level_ = 0U;
        has_barrier_ = false;
        barrier_level_ = 0U;
        barrier_key_ = 0U;
    }

    // The lowest level a draw of `key` with these bounds (none: it may touch any
    // pixel) can take after the draws placed: above every draw of another key it
    // touches, and not below one of its key.
    std::uint32_t level_of(const pixel_bounds* bounds, std::uint32_t key) const noexcept {
        std::uint32_t level = 0U;
        if (has_barrier_) {
            level = barrier_level_ + (barrier_key_ != key ? 1U : 0U);
        }
        if (bounds == nullptr) {
            return std::max(level, placed_ ? highest_level_ + 1U : 0U);
        }
        if (!large_entries_.empty() && large_max_level_ >= level) {
            for (const auto& large : large_entries_) {
                const std::uint32_t candidate = large.level + (large.key != key ? 1U : 0U);
                if (candidate > level && overlaps(large.bounds, *bounds)) {
                    level = candidate;
                }
            }
        }
        constexpr std::uint32_t search_limit = 64U;
        const auto range = cell_range(*bounds);
        const std::uint32_t current_stamp = stamp_;
        const cell_header* const cell_data = cells_.data();
        const entry* const entry_data = entries_.data();
        const std::size_t cols = static_cast<std::size_t>(columns_);
        for (std::int32_t row = range.y0; row <= range.y1; ++row) {
            const cell_header* const row_cells = cell_data + static_cast<std::size_t>(row) * cols;
            for (std::int32_t column = range.x0; column <= range.x1; ++column) {
                const cell_header& cell = row_cells[static_cast<std::size_t>(column)];
                if (cell.stamp != current_stamp) {
                    continue;
                }
                const std::uint32_t cell_highest = cell.highest;
                if (cell_highest < level ||
                    (cell_highest == level && cell.highest_key == key)) {
                    continue;
                }
                std::uint32_t searched = 0U;
                for (std::int32_t idx = cell.head; idx >= 0; ) {
                    const entry& value = entry_data[static_cast<std::size_t>(idx)];
                    idx = value.next;
                    if (++searched > search_limit) {
                        // A crowded cell: as if every draw in it were touched.
                        level = std::max(level, cell_highest + 1U);
                        break;
                    }
                    const std::uint32_t candidate = value.level + (value.key != key ? 1U : 0U);
                    if (candidate > level && overlaps(value.bounds, *bounds)) {
                        level = candidate;
                        if (level > cell_highest) {
                            break;
                        }
                    }
                }
            }
        }
        return level;
    }

    void add(const pixel_bounds* bounds, std::uint32_t level, std::uint32_t key) {
        highest_level_ = placed_ ? std::max(highest_level_, level) : level;
        placed_ = true;
        if (bounds == nullptr) {
            // Every draw after it is ordered after it: the newest such draw is the
            // highest, as it was placed above all before it.
            has_barrier_ = true;
            barrier_level_ = level;
            barrier_key_ = key;
            return;
        }
        const auto range = cell_range(*bounds);
        const std::uint64_t touched =
            static_cast<std::uint64_t>(range.x1 - range.x0 + 1) *
            static_cast<std::uint64_t>(range.y1 - range.y0 + 1);
        constexpr std::uint64_t large_cell_threshold = 64U;
        if (touched > large_cell_threshold && large_entries_.size() < 64U) {
            large_entries_.push_back({*bounds, level, key, -1});
            if (level + 1U > large_max_level_) {
                large_max_level_ = level + 1U;
            }
            return;
        }
        const std::uint32_t current_stamp = stamp_;
        cell_header* const cell_data = cells_.data();
        const std::size_t cols = static_cast<std::size_t>(columns_);
        for (std::int32_t row = range.y0; row <= range.y1; ++row) {
            cell_header* const row_cells = cell_data + static_cast<std::size_t>(row) * cols;
            for (std::int32_t column = range.x0; column <= range.x1; ++column) {
                cell_header& cell = row_cells[static_cast<std::size_t>(column)];
                if (cell.stamp != current_stamp) {
                    cell.stamp = current_stamp;
                    cell.highest = level;
                    cell.highest_key = key;
                    cell.head = -1;
                } else if (level > cell.highest) {
                    cell.highest = level;
                    cell.highest_key = key;
                } else if (level == cell.highest && cell.highest_key != key) {
                    cell.highest_key = mixed_key;
                }
                const std::int32_t next_idx = cell.head;
                cell.head = static_cast<std::int32_t>(entries_.size());
                entries_.push_back({*bounds, level, key, next_idx});
            }
        }
    }

private:
    static constexpr std::int32_t cell_shift = 5;
    static constexpr std::int32_t cell_size = 1 << cell_shift;
    static constexpr std::uint32_t mixed_key = 0xFFFFFFFFU;

    struct cell_header final {
        std::uint32_t stamp = 0U;
        std::uint32_t highest = 0U;
        std::uint32_t highest_key = mixed_key;
        std::int32_t head = -1;
    };

    struct entry final {
        pixel_bounds bounds;
        std::uint32_t level;
        std::uint32_t key;
        std::int32_t next;
    };

    static std::int32_t cells(std::uint32_t extent) noexcept {
        return static_cast<std::int32_t>(std::clamp<std::uint32_t>(
            (extent >> cell_shift) + 1U, 1U, 1024U));
    }

    // The cells of the bounds, those outside the target in its edge cells: two
    // bounds that overlap share a cell.
    pixel_bounds cell_range(const pixel_bounds& bounds) const noexcept {
        const auto cell_of = [](std::int32_t value, std::int32_t count) noexcept {
            const std::int32_t cell = value >= 0 ? (value >> cell_shift) : -1;
            return std::clamp(cell, 0, count - 1);
        };
        return {cell_of(bounds.x0, columns_), cell_of(bounds.y0, rows_), cell_of(bounds.x1 - 1, columns_),
            cell_of(bounds.y1 - 1, rows_)};
    }

    std::int32_t columns_ = 0;
    std::int32_t rows_ = 0;
    std::uint32_t stamp_ = 0U;
    std::vector<cell_header> cells_;
    std::vector<entry> entries_;
    std::vector<entry> large_entries_;
    std::uint32_t large_max_level_ = 0U;
    bool placed_ = false;
    std::uint32_t highest_level_ = 0U;
    bool has_barrier_ = false;
    std::uint32_t barrier_level_ = 0U;
    std::uint32_t barrier_key_ = 0U;
};

} // namespace progpu::native::draw_bounds
