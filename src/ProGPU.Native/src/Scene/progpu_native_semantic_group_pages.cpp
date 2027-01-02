#include "progpu_native_semantic_group_pages.hpp"

#include "progpu_native_scene.hpp"
#include "progpu_native_semantic_state.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <unordered_map>

namespace progpu::native::semantic {
namespace {

// The side of a cell of the index of the rectangles on a page, in pixels.
constexpr std::uint32_t page_cell = 128U;

struct group_node final {
    scissor rect{};
    std::int32_t parent = -1;
    std::int32_t root = -1;
    std::uint32_t page = 0U;
    bool pure = false;
};

// The rectangles on one page, found by the cells they touch.
class page_rectangles final {
public:
    // Adds the rectangle unless it overlaps one that is there.
    bool try_add(const scissor& rect) {
        if (!rect.drawable || rect.width == 0U || rect.height == 0U) {
            return false;
        }
        const std::uint64_t right_px = static_cast<std::uint64_t>(rect.x) + rect.width - 1U;
        const std::uint64_t bottom_px = static_cast<std::uint64_t>(rect.y) + rect.height - 1U;
        const std::uint32_t right = static_cast<std::uint32_t>(right_px / page_cell);
        const std::uint32_t bottom = static_cast<std::uint32_t>(bottom_px / page_cell);
        for (std::uint32_t y = rect.y / page_cell; y <= bottom; ++y) {
            for (std::uint32_t x = rect.x / page_cell; x <= right; ++x) {
                const auto found = cells_.find(key(x, y));
                if (found == cells_.end()) {
                    continue;
                }
                for (const std::uint32_t index : found->second) {
                    if (overlap(rect, rects_[index])) {
                        return false;
                    }
                }
            }
        }
        const auto index = static_cast<std::uint32_t>(rects_.size());
        rects_.push_back(rect);
        for (std::uint32_t y = rect.y / page_cell; y <= bottom; ++y) {
            for (std::uint32_t x = rect.x / page_cell; x <= right; ++x) {
                cells_[key(x, y)].push_back(index);
            }
        }
        return true;
    }

private:
    static std::uint64_t key(std::uint32_t x, std::uint32_t y) noexcept {
        return (static_cast<std::uint64_t>(y) << 32U) | x;
    }

    static bool overlap(const scissor& a, const scissor& b) noexcept {
        const std::uint64_t a_right = static_cast<std::uint64_t>(a.x) + a.width;
        const std::uint64_t b_right = static_cast<std::uint64_t>(b.x) + b.width;
        const std::uint64_t a_bottom = static_cast<std::uint64_t>(a.y) + a.height;
        const std::uint64_t b_bottom = static_cast<std::uint64_t>(b.y) + b.height;
        return a.x < b_right && b.x < a_right &&
            a.y < b_bottom && b.y < a_bottom;
    }

    std::vector<scissor> rects_;
    std::unordered_map<std::uint64_t, std::vector<std::uint32_t>> cells_;
};

// The layer flags a group on a page may have.
constexpr std::uint32_t plain_layer_flags =
    PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
    PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION |
    PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE;

bool is_pure_composite_state(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    const progpu_native_scene_layer& layer) noexcept {
    if ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE) == 0U) {
        return true;
    }
    if (layer.reserved0 >= header.resource_count) {
        return false;
    }
    progpu_native_scene_resource resource{};
    std::memcpy(
        &resource,
        bytes + header.resource_offset +
            static_cast<std::size_t>(layer.reserved0) * header.resource_stride,
        sizeof(resource));
    if (resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_STATE ||
        resource.payload_size < sizeof(progpu_native_scene_state)) {
        return false;
    }
    progpu_native_scene_state state{};
    std::memcpy(&state, bytes + resource.payload_offset, sizeof(state));
    const auto& m = state.transform;
    return (state.flags & ~PROGPU_NATIVE_SCENE_STATE_CLIP_RECT) == 0U &&
        state.opacity == 1.0F &&
        m.m11 == 1.0F && m.m12 == 0.0F &&
        m.m21 == 0.0F && m.m22 == 1.0F &&
        m.m31 == 0.0F && m.m32 == 0.0F;
}

bool plain_layer(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    const progpu_native_scene_layer& layer) noexcept {
    return (layer.flags & ~plain_layer_flags) == 0U &&
        layer.blend_mode == PROGPU_NATIVE_BLEND_SRC_OVER &&
        layer.mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
        layer.effect_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
        is_pure_composite_state(bytes, header, layer);
}

// What may be drawn inside a group on a page: draws of the shared families, which depend on
// their target only through its extent.
bool plain_command(std::uint32_t kind) noexcept {
    switch (kind) {
    case PROGPU_NATIVE_SCENE_COMMAND_SAVE:
    case PROGPU_NATIVE_SCENE_COMMAND_RESTORE:
    case PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC:
    case PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH:
    case PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN:
    case PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE:
    case PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY:
    case PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH:
    case PROGPU_NATIVE_SCENE_COMMAND_DRAW_POINT_BATCH:
    case PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH:
        return true;
    default:
        return false;
    }
}

// Analytic state masks (rounded rectangles and analytic chains) depend only on
// pixel coordinates inside the target and read nothing from surrounding pixels,
// so groups containing them can safely render on group pages.
bool is_pure_state_mask(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    const progpu_native_scene_state& state) noexcept {
    if ((state.flags & PROGPU_NATIVE_SCENE_STATE_MASK) == 0U) {
        return true;
    }
    if (state.mask_resource_index >= header.resource_count) {
        return false;
    }
    progpu_native_scene_resource resource{};
    std::memcpy(
        &resource,
        bytes + header.resource_offset +
            static_cast<std::size_t>(state.mask_resource_index) * header.resource_stride,
        sizeof(resource));
    if (resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK ||
        resource.payload_size < sizeof(std::uint32_t) * 2U) {
        return false;
    }
    std::uint32_t mask_kind = 0U;
    std::memcpy(
        &mask_kind,
        bytes + resource.payload_offset + sizeof(std::uint32_t),
        sizeof(mask_kind));
    return mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE ||
        mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_ANALYTIC_CHAIN;
}

} // namespace

bool group_pages_fit(std::uint32_t page_count, std::uint32_t frame_width, std::uint32_t frame_height) noexcept {
    if (page_count == 0U || frame_width == 0U || frame_height == 0U) {
        return true;
    }
    // Half of what groups may take: the groups with their own passes keep the other half.
    constexpr std::uint64_t budget_bytes = PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES / 2U;
    const std::uint64_t pixels = static_cast<std::uint64_t>(frame_width) * frame_height;
    if (pixels > budget_bytes / 4U) {
        return false;
    }
    const std::uint64_t page_bytes = pixels * 4U;
    return page_bytes <= budget_bytes / page_count;
}

void build_group_page_plan(
    const std::byte* bytes,
    const progpu_native_scene_header& header,
    std::uint32_t frame_width,
    std::uint32_t frame_height,
    const progpu_native_scene_presentation& presentation,
    group_page_plan& plan) {
    plan.reset();
    if (bytes == nullptr || frame_width == 0U || frame_height == 0U) {
        return;
    }
    semantic_state_cursor state_cursor(bytes, header, presentation.dpi_scale_x, presentation.dpi_scale_y);
    semantic_layer_target_cursor target_cursor(bytes, frame_width, frame_height, presentation);
    std::vector<group_node> nodes;
    std::array<bool, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> scope_materialized{};
    std::array<std::int32_t, PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS> open{};
    std::uint32_t scope_depth = 0U;
    std::uint32_t open_depth = 0U;
    for (std::uint32_t index = 0U; index < header.command_count; ++index) {
        progpu_native_scene_command command{};
        std::memcpy(
            &command,
            bytes + header.command_offset + static_cast<std::size_t>(index) * header.command_stride,
            sizeof(command));
        const auto state = state_cursor.advance(command);
        const auto extent = target_cursor.advance(command);
        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER) {
            auto layer = semantic_default_layer();
            if (command.payload_size != 0U) {
                std::memcpy(&layer, bytes + command.payload_offset, sizeof(layer));
            }
            const bool materialized = scene::layer_requires_materialization(layer);
            if (scope_depth >= scope_materialized.size()) {
                return;
            }
            scope_materialized[scope_depth++] = materialized;
            if (materialized) {
                if (open_depth >= open.size()) {
                    return;
                }
                group_node node{};
                node.rect = extent;
                node.parent = open_depth == 0U ? -1 : open[open_depth - 1U];
                node.pure = plain_layer(bytes, header, layer) && extent.drawable && extent.width != 0U && extent.height != 0U &&
                    is_pure_state_mask(bytes, header, state);
                open[open_depth++] = static_cast<std::int32_t>(nodes.size());
                nodes.push_back(node);
            }
            continue;
        }
        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER) {
            if (scope_depth == 0U) {
                return;
            }
            if (scope_materialized[--scope_depth]) {
                if (open_depth == 0U) {
                    return;
                }
                const auto& closed = nodes[static_cast<std::size_t>(open[--open_depth])];
                // A group that is not plain keeps the groups around it off the pages.
                if (!closed.pure && closed.parent >= 0) {
                    nodes[static_cast<std::size_t>(closed.parent)].pure = false;
                }
            }
            continue;
        }
        if (open_depth != 0U &&
            (!plain_command(command.kind) || !is_pure_state_mask(bytes, header, state))) {
            nodes[static_cast<std::size_t>(open[open_depth - 1U])].pure = false;
        }
    }
    if (nodes.empty()) {
        return;
    }

    // A parent comes before its children. Pages are rendered deepest-first, so a
    // child always lives on a strictly higher page than its parent. Overlapping
    // siblings can spill onto the next free page (up to a bounded page cap) so
    // rotated/tilting cards share a handful of pre-passes instead of breaking
    // the root pass per layer.
    constexpr std::uint32_t max_planned_pages = 4U;
    std::uint32_t max_pages = 0U;
    while (max_pages < group_page_count && max_pages < max_planned_pages &&
           group_pages_fit(max_pages + 1U, frame_width, frame_height)) {
        ++max_pages;
    }
    if (max_pages == 0U) {
        return;
    }
    std::array<page_rectangles, group_page_count> page_rects;
    std::vector<bool> failed(nodes.size(), false);
    for (std::size_t index = 0U; index < nodes.size(); ++index) {
        auto& node = nodes[index];
        if (!node.pure) {
            continue;
        }
        const bool nested = node.parent >= 0 && nodes[static_cast<std::size_t>(node.parent)].pure;
        node.root = nested ? nodes[static_cast<std::size_t>(node.parent)].root : static_cast<std::int32_t>(index);
        if (failed[static_cast<std::size_t>(node.root)]) {
            continue;
        }
        const std::uint32_t min_page = nested
            ? nodes[static_cast<std::size_t>(node.parent)].page + 1U
            : 0U;
        bool placed = false;
        for (std::uint32_t p = min_page; p < max_pages; ++p) {
            if (page_rects[p].try_add(node.rect)) {
                node.page = p;
                placed = true;
                break;
            }
        }
        if (!placed) {
            failed[static_cast<std::size_t>(node.root)] = true;
        }
    }
    plan.pages.assign(nodes.size(), 0U);
    std::uint32_t page_count = 0U;
    for (std::size_t index = 0U; index < nodes.size(); ++index) {
        const auto& node = nodes[index];
        if (node.pure && !failed[static_cast<std::size_t>(node.root)]) {
            plan.pages[index] = static_cast<std::uint8_t>(node.page + 1U);
            page_count = std::max(page_count, node.page + 1U);
        }
    }
    if (page_count == 0U || !group_pages_fit(page_count, frame_width, frame_height)) {
        plan.reset();
        return;
    }
    plan.page_count = page_count;
    std::uint64_t hash = 14695981039346656037ULL;
    for (const std::uint8_t page : plan.pages) {
        hash = (hash ^ page) * 1099511628211ULL;
    }
    plan.hash = hash == 0U ? 1U : hash;
}

} // namespace progpu::native::semantic
