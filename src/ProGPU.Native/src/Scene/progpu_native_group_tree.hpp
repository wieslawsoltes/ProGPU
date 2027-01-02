#pragma once

#include "progpu_native.h"
#include "progpu_native_scene.hpp"
#include "../Backend/progpu_native_container_bytes.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <new>
#include <span>
#include <unordered_map>
#include <unordered_set>
#include <vector>

// The tree of retained groups of one scene, and the deltas that change it
// (docs/native/retained-groups.md, #470). A delta is checked as a whole
// against the tree before any record applies, so a refused delta leaves the
// tree as it was.
namespace progpu::native::groups {

inline constexpr std::uint64_t root_id = 0U;

struct group final {
    std::uint64_t parent = root_id;
    std::vector<std::uint64_t> children;
    progpu_native_scene_group_properties properties{};
    std::vector<std::byte> content;
    std::uint64_t content_hash = 0U;
    std::uint32_t owner_id = 0U;
    std::uint32_t hit_test_flags = 0U;
};

inline progpu_native_scene_group_properties default_properties() noexcept {
    progpu_native_scene_group_properties properties{};
    properties.transform = {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    properties.opacity = 1.0F;
    properties.clip_kind = PROGPU_NATIVE_GROUP_CLIP_NONE;
    return properties;
}

inline std::uint64_t content_hash(std::span<const std::byte> bytes) noexcept {
    std::uint64_t hash = 0xCBF29CE484222325ULL;
    for (const std::byte value : bytes) {
        hash = (hash ^ static_cast<std::uint8_t>(value)) * 0x100000001B3ULL;
    }
    return hash ^ bytes.size();
}

inline bool finite(float value) noexcept {
    return std::isfinite(value);
}

// The fields a mask names must hold usable values.
inline bool valid_properties(const progpu_native_scene_group_properties& properties, std::uint32_t mask) noexcept {
    constexpr std::uint32_t known = PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM | PROGPU_NATIVE_GROUP_PROPERTY_CLIP |
        PROGPU_NATIVE_GROUP_PROPERTY_OPACITY;
    if ((mask & ~known) != 0U || properties.reserved != 0U) {
        return false;
    }
    if ((mask & PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM) != 0U) {
        const auto& t = properties.transform;
        if (!finite(t.m11) || !finite(t.m12) || !finite(t.m21) || !finite(t.m22) || !finite(t.m31) ||
            !finite(t.m32)) {
            return false;
        }
    }
    if ((mask & PROGPU_NATIVE_GROUP_PROPERTY_CLIP) != 0U) {
        if (properties.clip_kind > PROGPU_NATIVE_GROUP_CLIP_ROUNDED_RECTANGLE) {
            return false;
        }
        if (properties.clip_kind != PROGPU_NATIVE_GROUP_CLIP_NONE) {
            const auto& r = properties.clip_rect;
            if (!finite(r.x) || !finite(r.y) || !finite(r.width) || !finite(r.height) || r.width < 0.0F ||
                r.height < 0.0F || !finite(properties.clip_radius_x) || !finite(properties.clip_radius_y) ||
                properties.clip_radius_x < 0.0F || properties.clip_radius_y < 0.0F) {
                return false;
            }
        }
    }
    if ((mask & PROGPU_NATIVE_GROUP_PROPERTY_OPACITY) != 0U &&
        (!finite(properties.opacity) || properties.opacity < 0.0F || properties.opacity > 1.0F)) {
        return false;
    }
    return true;
}

// Stage 1 of #470 flattens the tree into one scene: a group's transform must
// keep axes axis-aligned there (scale and translation), so that its clips and
// bounds stay rectangles. Per-group transforms on the GPU lift this.
inline bool axis_aligned(const progpu_native_affine_2d& transform) noexcept {
    return transform.m12 == 0.0F && transform.m21 == 0.0F;
}

template<class Record>
inline Record read_at(std::span<const std::byte> bytes, std::size_t offset) noexcept {
    Record record{};
    std::memcpy(&record, bytes.data() + offset, sizeof(record));
    return record;
}

// What a group's content may hold while groups are flattened: the commands
// and resources a UI host writes (shapes, paths, strokes, glyph runs, images,
// layers with rounded, chained or brush masks and effect chains).
inline bool fragment_supported(std::span<const std::byte> fragment) noexcept {
    const auto header = read_at<progpu_native_scene_header>(fragment, 0U);
    for (std::uint32_t index = 0U; index < header.resource_count; ++index) {
        const auto resource = read_at<progpu_native_scene_resource>(
            fragment, header.resource_offset + static_cast<std::size_t>(index) * header.resource_stride);
        switch (resource.kind) {
            case PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH:
            case PROGPU_NATIVE_SCENE_RESOURCE_PATH_BATCH:
            case PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN:
            case PROGPU_NATIVE_SCENE_RESOURCE_IMAGE:
            case PROGPU_NATIVE_SCENE_RESOURCE_EFFECT_CHAIN:
            case PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE:
            case PROGPU_NATIVE_SCENE_RESOURCE_TEXT_STYLE_TABLE:
            case PROGPU_NATIVE_SCENE_RESOURCE_STROKE_BATCH:
            case PROGPU_NATIVE_SCENE_RESOURCE_HIT_TEST_INDEX:
                break;
            case PROGPU_NATIVE_SCENE_RESOURCE_STATE: {
                const auto state = read_at<progpu_native_scene_state>(fragment, resource.payload_offset);
                if ((state.flags & PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET) != 0U) return false;
                break;
            }
            case PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK: {
                const auto kind = read_at<std::uint32_t>(fragment, resource.payload_offset + sizeof(std::uint32_t));
                if (kind != PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE &&
                    kind != PROGPU_NATIVE_SCENE_LAYER_MASK_ANALYTIC_CHAIN &&
                    kind != PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH) return false;
                break;
            }
            default:
                return false;
        }
    }
    for (std::uint32_t index = 0U; index < header.command_count; ++index) {
        const auto command = read_at<progpu_native_scene_command>(
            fragment, header.command_offset + static_cast<std::size_t>(index) * header.command_stride);
        switch (command.kind) {
            case PROGPU_NATIVE_SCENE_COMMAND_SAVE:
            case PROGPU_NATIVE_SCENE_COMMAND_RESTORE:
            case PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_RGB_GLYPH_RUN:
                break;
            case PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER: {
                const auto layer = read_at<progpu_native_scene_layer>(fragment, command.payload_offset);
                constexpr std::uint32_t indexed = PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE |
                    PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE | PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE |
                    PROGPU_NATIVE_SCENE_LAYER_BACKDROP | PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE;
                if ((layer.flags & indexed) != 0U) return false;
                break;
            }
            default:
                return false;
        }
    }
    return true;
}

// Whether a group's own properties let it be drawn in the root pass with no
// layer: a clip or an opacity below one keeps the flattened path until groups
// have layers of their own.
inline bool drawn_without_layer(const progpu_native_scene_group_properties& properties) noexcept {
    return properties.clip_kind == PROGPU_NATIVE_GROUP_CLIP_NONE && properties.opacity >= 1.0F;
}

inline bool same_transform(const progpu_native_affine_2d& a, const progpu_native_affine_2d& b) noexcept {
    return a.m11 == b.m11 && a.m12 == b.m12 && a.m21 == b.m21 && a.m22 == b.m22 && a.m31 == b.m31 &&
        a.m32 == b.m32;
}

inline bool same_clip(
    const progpu_native_scene_group_properties& a,
    const progpu_native_scene_group_properties& b) noexcept {
    if (a.clip_kind != b.clip_kind) {
        return false;
    }
    if (a.clip_kind == PROGPU_NATIVE_GROUP_CLIP_NONE) {
        return true;
    }
    if (a.clip_rect.x != b.clip_rect.x || a.clip_rect.y != b.clip_rect.y ||
        a.clip_rect.width != b.clip_rect.width || a.clip_rect.height != b.clip_rect.height) {
        return false;
    }
    if (a.clip_kind == PROGPU_NATIVE_GROUP_CLIP_ROUNDED_RECTANGLE) {
        return a.clip_radius_x == b.clip_radius_x && a.clip_radius_y == b.clip_radius_y;
    }
    return true;
}

inline void merge_properties(
    progpu_native_scene_group_properties& target,
    const progpu_native_scene_group_properties& source,
    std::uint32_t mask) noexcept {
    if ((mask & PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM) != 0U) {
        target.transform = source.transform;
    }
    if ((mask & PROGPU_NATIVE_GROUP_PROPERTY_CLIP) != 0U) {
        target.clip_kind = source.clip_kind;
        if (source.clip_kind == PROGPU_NATIVE_GROUP_CLIP_NONE) {
            target.clip_rect = {};
            target.clip_radius_x = 0.0F;
            target.clip_radius_y = 0.0F;
        } else {
            target.clip_rect = source.clip_rect;
            if (source.clip_kind == PROGPU_NATIVE_GROUP_CLIP_ROUNDED_RECTANGLE) {
                target.clip_radius_x = source.clip_radius_x;
                target.clip_radius_y = source.clip_radius_y;
            } else {
                target.clip_radius_x = 0.0F;
                target.clip_radius_y = 0.0F;
            }
        }
    }
    if ((mask & PROGPU_NATIVE_GROUP_PROPERTY_OPACITY) != 0U) {
        target.opacity = source.opacity;
    }
}

// What the deltas applied to a tree since its groups were last drawn changed
// (`tree::changes`): the groups whose content was replaced, those whose
// transform was set, and those whose non-structural properties changed, or, for
// any other change, `structure`. A record that adds, removes or moves a group,
// gives content to a group without or takes it from one, or changes the clip or
// opacity of a group drawn with a layer (before or after) changes the structure
// while still keeping the group's content bytes and hash untouched, as do more
// named groups than the tree holds.
struct tree_changes final {
    bool structure = false;
    std::vector<std::uint64_t> contents;
    std::vector<std::uint64_t> transforms;
    std::vector<std::uint64_t> properties;

    bool empty() const noexcept {
        return !structure && contents.empty() && transforms.empty() && properties.empty();
    }

    void clear() noexcept {
        structure = false;
        contents.clear();
        transforms.clear();
        properties.clear();
    }
};

struct apply_result final {
    progpu_native_status status = PROGPU_NATIVE_STATUS_SUCCESS;
    std::uint32_t validation_error = PROGPU_NATIVE_SCENE_VALIDATION_NONE;
    std::uint32_t error_record = 0U;
    std::uint32_t record_count = 0U;
    std::uint64_t contents_replaced = 0U;
    std::uint64_t contents_unchanged = 0U;
    std::uint64_t properties_updated = 0U;
    std::uint64_t properties_unchanged = 0U;
};

// One record of a delta, read and checked for its own fields. A content record
// also holds what the check of its fragment found and the fragment's hash.
struct parsed_record final {
    std::uint32_t kind = 0U;
    progpu_native_scene_group_record record{};
    std::span<const std::byte> fragment;
    std::uint32_t fragment_error = PROGPU_NATIVE_SCENE_VALIDATION_NONE;
    std::uint64_t hash = 0U;
};

// Runs `job(begin, end)` over [0, count) on the calling thread. A tree applies a
// delta's fragment checks with it unless it is given a runner that spreads them
// over threads (the engine's worker pool): `runner(count, cost, job)` with
// `cost(index)` the estimated cost of item `index`.
struct serial_runner final {
    template<class Cost, class Job>
    void operator()(std::size_t count, Cost&&, Job&& job) const {
        if (count != 0U) {
            job(std::size_t{0U}, count);
        }
    }
};

class tree final {
public:
    tree() {
        groups_.emplace(root_id, group{});
    }

    const group* find(std::uint64_t id) const noexcept {
        const auto found = groups_.find(id);
        return found == groups_.end() ? nullptr : &found->second;
    }

    bool set_hit_test_metadata(std::uint64_t id, std::uint32_t owner_id, std::uint32_t hit_test_flags) noexcept {
        if (id == root_id) {
            return false;
        }
        const auto found = groups_.find(id);
        if (found == groups_.end()) {
            return false;
        }
        found->second.owner_id = owner_id;
        found->second.hit_test_flags = hit_test_flags;
        return true;
    }

    std::size_t size() const noexcept {
        return groups_.size() - 1U;
    }

    // The heap bytes of the tree: its groups, their children and their contents.
    std::uint64_t memory_bytes() const noexcept {
        std::uint64_t total = hash_bytes(groups_) + vector_bytes(changes_.contents) +
            vector_bytes(changes_.transforms) + vector_bytes(changes_.properties);
        for (const auto& [id, value] : groups_) {
            total += vector_bytes(value.children) + vector_bytes(value.content);
        }
        return total;
    }

    std::uint64_t content_bytes() const noexcept {
        std::uint64_t total = 0U;
        for (const auto& [id, value] : groups_) {
            total += value.content.size();
        }
        return total;
    }

    std::uint32_t index_of(std::uint64_t id) const noexcept {
        const auto* value = find(id);
        if (value == nullptr || id == root_id) {
            return 0U;
        }
        const auto& siblings = groups_.at(value->parent).children;
        return static_cast<std::uint32_t>(std::find(siblings.begin(), siblings.end(), id) - siblings.begin());
    }

    // Checks the delta against the tree, then applies it. Nothing applies when
    // any record is refused.
    apply_result apply(std::span<const std::byte> delta) {
        return apply(delta, serial_runner{}, 0U);
    }

    // The same, with the fragments of the content records checked and hashed by
    // `runner` when they hold at least `parallel_bytes` (step 18 of stage 2 in
    // docs/native/retained-groups.md). Each fragment is checked on its own; the
    // record refused is the first in the delta's order, as without a runner.
    template<class Runner>
    apply_result apply(std::span<const std::byte> delta, Runner&& runner, std::uint64_t parallel_bytes) {
        apply_result result{};
        std::vector<parsed_record> records;
        // The records whose fragments are checked before a refusal of `parse`
        // stands: those before the refused one, and the refused one when its
        // fragment comes before the check it failed.
        std::size_t fragments_before = 0U;
        const bool parsed = parse(delta, records, result, fragments_before);
        const std::size_t checked = parsed ? records.size() : std::min(fragments_before, records.size());
        std::uint64_t fragment_bytes = 0U;
        for (std::size_t index = 0U; index < checked; ++index) {
            fragment_bytes += records[index].fragment.size();
        }
        const auto check_fragments = [&](std::size_t begin, std::size_t end) noexcept {
            for (std::size_t index = begin; index < end; ++index) {
                check_fragment(records[index]);
            }
        };
        if (fragment_bytes >= parallel_bytes && parallel_bytes != 0U) {
            runner(checked, [&](std::size_t index) noexcept { return records[index].fragment.size() + 64U; },
                check_fragments);
        } else {
            check_fragments(0U, checked);
        }
        for (std::size_t index = 0U; index < checked; ++index) {
            if (records[index].fragment_error != PROGPU_NATIVE_SCENE_VALIDATION_NONE) {
                fail(result, records[index].fragment_error, static_cast<std::uint32_t>(index));
                result.status = PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
                return result;
            }
        }
        if (!parsed) {
            result.status = PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            return result;
        }
        result.record_count = static_cast<std::uint32_t>(records.size());
        if (!check(records, result)) {
            result.status = PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            return result;
        }
        for (const auto& record : records) {
            apply_record(record, result);
        }
        return result;
    }

    // What the deltas applied since the last `clear_changes` changed.
    const tree_changes& changes() const noexcept {
        return changes_;
    }

    void clear_changes() noexcept {
        changes_.clear();
    }

    // The ids of a subtree in drawing order: the group, then its children.
    template<class Visit>
    void walk(std::uint64_t id, Visit&& visit) const {
        const auto* value = find(id);
        if (value == nullptr) {
            return;
        }
        visit(id, *value);
        for (const auto child : value->children) {
            walk(child, visit);
        }
    }

private:
    static bool fail(apply_result& result, std::uint32_t error, std::uint32_t record) noexcept {
        result.validation_error = error;
        result.error_record = record;
        return false;
    }

    // Checks a content record's fragment and hashes it. Reads only the record, so
    // the records of a delta are checked on any threads.
    static void check_fragment(parsed_record& parsed) noexcept {
        if (parsed.kind != PROGPU_NATIVE_SCENE_COMMAND_GROUP_CONTENT) {
            return;
        }
        if (!parsed.fragment.empty()) {
            bool valid = false;
            try {
                valid = scene::validate(parsed.fragment.data(), parsed.fragment.size()).status ==
                    PROGPU_NATIVE_STATUS_SUCCESS;
            } catch (...) {
                valid = false;
            }
            if (!valid) {
                parsed.fragment_error = PROGPU_NATIVE_SCENE_VALIDATION_RANGE;
                return;
            }
            if (!fragment_supported(parsed.fragment)) {
                parsed.fragment_error = PROGPU_NATIVE_SCENE_VALIDATION_UNSUPPORTED;
                return;
            }
        }
        parsed.hash = content_hash(parsed.fragment);
    }

    // Reads the records and checks their own fields, but for the fragments of
    // content records (`check_fragment`). On a refusal, `fragments_before` is the
    // number of records whose fragments a check of the records one after the
    // other would have looked at before it.
    static bool parse(std::span<const std::byte> delta, std::vector<parsed_record>& records, apply_result& result,
        std::size_t& fragments_before) {
        fragments_before = 0U;
        progpu_native_scene_header header{};
        if (delta.size() < sizeof(header)) {
            return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_HEADER, 0U);
        }
        std::memcpy(&header, delta.data(), sizeof(header));
        if (header.struct_size != sizeof(header) || header.magic != PROGPU_NATIVE_SCENE_STREAM_MAGIC ||
            header.stream_version != PROGPU_NATIVE_SCENE_STREAM_VERSION ||
            header.endian_marker != PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER ||
            header.flags != PROGPU_NATIVE_SCENE_FLAG_GROUP_DELTA || header.total_size != delta.size() ||
            header.scene_id == 0U || header.resource_count != 0U ||
            header.command_stride != sizeof(progpu_native_scene_command) ||
            header.command_count > PROGPU_NATIVE_SCENE_MAX_COMMANDS) {
            return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_HEADER, 0U);
        }
        const auto in_range = [&](std::uint64_t offset, std::uint64_t size) {
            return offset <= delta.size() && size <= delta.size() - offset;
        };
        if (!in_range(header.command_offset,
                static_cast<std::uint64_t>(header.command_count) * sizeof(progpu_native_scene_command)) ||
            !in_range(header.arena_offset, header.arena_size)) {
            return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, 0U);
        }
        records.reserve(header.command_count);
        for (std::uint32_t index = 0U; index < header.command_count; ++index) {
            fragments_before = index;
            progpu_native_scene_command command{};
            std::memcpy(&command,
                delta.data() + header.command_offset + static_cast<std::size_t>(index) * sizeof(command),
                sizeof(command));
            if (command.struct_size != sizeof(command) || command.kind < PROGPU_NATIVE_SCENE_COMMAND_GROUP_ADD ||
                command.kind > PROGPU_NATIVE_SCENE_COMMAND_GROUP_MOVE ||
                command.payload_size != sizeof(progpu_native_scene_group_record) ||
                command.payload_offset < header.arena_offset ||
                !in_range(command.payload_offset, command.payload_size) ||
                command.payload_offset + command.payload_size > header.arena_offset + header.arena_size) {
                return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
            }
            parsed_record parsed{};
            parsed.kind = command.kind;
            std::memcpy(&parsed.record, delta.data() + command.payload_offset, sizeof(parsed.record));
            if (parsed.record.struct_size != sizeof(parsed.record) || parsed.record.group_id == root_id) {
                return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
            }
            if (parsed.kind == PROGPU_NATIVE_SCENE_COMMAND_GROUP_CONTENT) {
                if (!in_range(parsed.record.fragment_offset, parsed.record.fragment_size)) {
                    return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
                }
                parsed.fragment = delta.subspan(parsed.record.fragment_offset, parsed.record.fragment_size);
                // Its fragment is checked before the checks that follow: kept
                // with the records, it is looked at should one of them fail.
                records.push_back(parsed);
                fragments_before = index + 1U;
            } else if (parsed.record.fragment_offset != 0U || parsed.record.fragment_size != 0U) {
                return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
            }
            const std::uint32_t mask = parsed.kind == PROGPU_NATIVE_SCENE_COMMAND_GROUP_ADD
                ? (PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM | PROGPU_NATIVE_GROUP_PROPERTY_CLIP |
                      PROGPU_NATIVE_GROUP_PROPERTY_OPACITY)
                : parsed.kind == PROGPU_NATIVE_SCENE_COMMAND_GROUP_PROPERTIES ? parsed.record.properties.mask
                                                                              : 0U;
            if (parsed.kind == PROGPU_NATIVE_SCENE_COMMAND_GROUP_PROPERTIES && mask == 0U) {
                return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
            }
            if (!valid_properties(parsed.record.properties, mask)) {
                return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
            }
            if ((mask & PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM) != 0U &&
                !axis_aligned(parsed.record.properties.transform)) {
                return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_UNSUPPORTED, index);
            }
            if (parsed.kind != PROGPU_NATIVE_SCENE_COMMAND_GROUP_CONTENT) {
                records.push_back(parsed);
            }
        }
        return true;
    }

    // Simulates the records on the shape of the tree: ids that exist, parents
    // that exist, no group moved into its own subtree.
    bool check(const std::vector<parsed_record>& records, apply_result& result) const {
        std::unordered_map<std::uint64_t, std::uint64_t> parent_of;
        std::unordered_set<std::uint64_t> removed;
        const auto exists = [&](std::uint64_t id) {
            if (id == root_id) return true;
            if (removed.count(id) != 0U) return false;
            return parent_of.count(id) != 0U || groups_.count(id) != 0U;
        };
        const auto parent = [&](std::uint64_t id) -> std::uint64_t {
            const auto moved = parent_of.find(id);
            return moved != parent_of.end() ? moved->second : groups_.at(id).parent;
        };
        const auto inside = [&](std::uint64_t id, std::uint64_t ancestor) {
            for (std::uint64_t current = id; current != root_id; current = parent(current)) {
                if (current == ancestor) return true;
            }
            return false;
        };
        for (std::uint32_t index = 0U; index < records.size(); ++index) {
            const auto& parsed = records[index];
            const auto id = parsed.record.group_id;
            switch (parsed.kind) {
                case PROGPU_NATIVE_SCENE_COMMAND_GROUP_ADD:
                    if (exists(id) || !exists(parsed.record.parent_id)) {
                        return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
                    }
                    removed.erase(id);
                    parent_of[id] = parsed.record.parent_id;
                    break;
                case PROGPU_NATIVE_SCENE_COMMAND_GROUP_REMOVE: {
                    if (!exists(id)) {
                        return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
                    }
                    // The subtree goes with it: what was under it no longer exists.
                    if (parent_of.empty()) {
                        // No record before moved or added a group: the subtree is that of
                        // the tree, walked down from the group (a delta of many removals
                        // does not walk the whole tree for each).
                        std::vector<std::uint64_t> pending{id};
                        while (!pending.empty()) {
                            const auto current = pending.back();
                            pending.pop_back();
                            if (!removed.insert(current).second) continue;
                            for (const auto child : groups_.at(current).children) pending.push_back(child);
                        }
                        break;
                    }
                    std::vector<std::uint64_t> gone;
                    for (const auto& [candidate, value] : groups_) {
                        if (candidate != root_id && exists(candidate) && inside(candidate, id)) gone.push_back(candidate);
                    }
                    for (const auto& [candidate, value] : parent_of) {
                        if (exists(candidate) && inside(candidate, id)) gone.push_back(candidate);
                    }
                    for (const auto candidate : gone) {
                        removed.insert(candidate);
                        parent_of.erase(candidate);
                    }
                    break;
                }
                case PROGPU_NATIVE_SCENE_COMMAND_GROUP_CONTENT:
                case PROGPU_NATIVE_SCENE_COMMAND_GROUP_PROPERTIES:
                    if (!exists(id)) {
                        return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
                    }
                    break;
                case PROGPU_NATIVE_SCENE_COMMAND_GROUP_MOVE:
                    if (!exists(id) || !exists(parsed.record.parent_id) || inside(parsed.record.parent_id, id)) {
                        return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
                    }
                    parent_of[id] = parsed.record.parent_id;
                    break;
                default:
                    return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
            }
        }
        return true;
    }

    static void insert_child(std::vector<std::uint64_t>& children, std::uint64_t id, std::uint32_t index) {
        const std::size_t at = index == PROGPU_NATIVE_GROUP_APPEND ? children.size()
                                                                    : std::min<std::size_t>(index, children.size());
        children.insert(children.begin() + static_cast<std::ptrdiff_t>(at), id);
    }

    void detach(std::uint64_t id) {
        auto& siblings = groups_.at(groups_.at(id).parent).children;
        siblings.erase(std::find(siblings.begin(), siblings.end(), id));
    }

    void erase_subtree(std::uint64_t id) {
        const auto children = groups_.at(id).children;
        for (const auto child : children) {
            erase_subtree(child);
        }
        groups_.erase(id);
    }

    // Notes a group whose content, transform or properties changed. Without
    // memory for it, the change is noted as one of the structure: a delta
    // applies as a whole.
    void note(std::vector<std::uint64_t>& ids, std::uint64_t id) noexcept {
        if (changes_.structure) {
            return;
        }
        if (changes_.contents.size() + changes_.transforms.size() + changes_.properties.size() >= groups_.size()) {
            note_structure();
            return;
        }
        try {
            ids.push_back(id);
        } catch (const std::bad_alloc&) {
            note_structure();
        }
    }

    void note_structure() noexcept {
        changes_.clear();
        changes_.structure = true;
    }

    void apply_record(const parsed_record& parsed, apply_result& result) {
        const auto id = parsed.record.group_id;
        switch (parsed.kind) {
            case PROGPU_NATIVE_SCENE_COMMAND_GROUP_ADD: {
                note_structure();
                group value{};
                value.parent = parsed.record.parent_id;
                value.properties = default_properties();
                merge_properties(value.properties, parsed.record.properties,
                    PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM | PROGPU_NATIVE_GROUP_PROPERTY_CLIP |
                        PROGPU_NATIVE_GROUP_PROPERTY_OPACITY);
                value.content_hash = content_hash({});
                groups_.emplace(id, std::move(value));
                insert_child(groups_.at(parsed.record.parent_id).children, id, parsed.record.index);
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_GROUP_REMOVE:
                note_structure();
                detach(id);
                erase_subtree(id);
                break;
            case PROGPU_NATIVE_SCENE_COMMAND_GROUP_CONTENT: {
                auto& value = groups_.at(id);
                const auto hash = parsed.hash;
                if (hash == value.content_hash && value.content.size() == parsed.fragment.size() &&
                    std::equal(value.content.begin(), value.content.end(), parsed.fragment.begin())) {
                    ++result.contents_unchanged;
                    break;
                }
                if (value.content.empty() != parsed.fragment.empty()) {
                    note_structure();
                } else {
                    note(changes_.contents, id);
                }
                value.content.assign(parsed.fragment.begin(), parsed.fragment.end());
                value.content_hash = hash;
                ++result.contents_replaced;
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_GROUP_PROPERTIES: {
                auto& properties = groups_.at(id).properties;
                const auto before = properties;
                merge_properties(properties, parsed.record.properties, parsed.record.properties.mask);
                const bool clip_or_opacity_changed =
                    !same_clip(before, properties) || before.opacity != properties.opacity;
                const bool transform_changed = !same_transform(before.transform, properties.transform);
                if (!clip_or_opacity_changed && !transform_changed) {
                    ++result.properties_unchanged;
                    break;
                }
                ++result.properties_updated;
                // A clip or opacity change of a group drawn with a layer (before or
                // after) marks `structure` so Stage 2 execution updates layer
                // eligibility cleanly, while preserving the group's content bytes
                // and content_hash in-place without forcing content replacement.
                if (clip_or_opacity_changed) {
                    if (!drawn_without_layer(before) || !drawn_without_layer(properties)) {
                        note_structure();
                    } else {
                        note(changes_.properties, id);
                    }
                }
                if (transform_changed) {
                    note(changes_.transforms, id);
                }
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_GROUP_MOVE:
                note_structure();
                detach(id);
                groups_.at(id).parent = parsed.record.parent_id;
                insert_child(groups_.at(parsed.record.parent_id).children, id, parsed.record.index);
                break;
            default:
                break;
        }
    }

    std::unordered_map<std::uint64_t, group> groups_;
    tree_changes changes_;
};

// Stage 1 of #470: the tree as one scene stream, drawn by the engine as any
// scene. Each group's fragment is copied with its resource indices and ids
// moved past those of the groups before it; the group's full transform (its
// own after its ancestors') is composed into its states and masks, and its
// rectangles (clips, layer bounds, command bounds) are mapped. A group with a
// transform wraps its commands in SAVE of a state of that transform, so draws
// without a state of their own get it; a group with a clip or an opacity below
// one wraps them and its children in a layer. An unchanged tree flattens to
// the same bytes, which the engine takes as a snapshot hit.
namespace flatten_detail {

inline progpu_native_affine_2d compose(const progpu_native_affine_2d& a, const progpu_native_affine_2d& b) noexcept {
    return {a.m11 * b.m11 + a.m12 * b.m21, a.m11 * b.m12 + a.m12 * b.m22,
        a.m21 * b.m11 + a.m22 * b.m21, a.m21 * b.m12 + a.m22 * b.m22,
        a.m31 * b.m11 + a.m32 * b.m21 + b.m31, a.m31 * b.m12 + a.m32 * b.m22 + b.m32};
}

inline bool identity(const progpu_native_affine_2d& t) noexcept {
    return t.m11 == 1.0F && t.m12 == 0.0F && t.m21 == 0.0F && t.m22 == 1.0F && t.m31 == 0.0F && t.m32 == 0.0F;
}

// The rectangle under an axis-aligned transform.
inline progpu_native_image_rect map(const progpu_native_image_rect& r, const progpu_native_affine_2d& t) noexcept {
    const float x0 = r.x * t.m11 + t.m31;
    const float x1 = (r.x + r.width) * t.m11 + t.m31;
    const float y0 = r.y * t.m22 + t.m32;
    const float y1 = (r.y + r.height) * t.m22 + t.m32;
    return {std::min(x0, x1), std::min(y0, y1), std::abs(x1 - x0), std::abs(y1 - y0)};
}

struct output final {
    std::vector<progpu_native_scene_resource> resources;
    std::vector<progpu_native_scene_command> commands;
    // Offsets of records are relative to the arena until the layout is known.
    std::vector<std::byte> arena;

    std::uint32_t append(const void* data, std::size_t size) {
        const std::size_t at = (arena.size() + 15U) & ~std::size_t{15U};
        arena.resize(at + size);
        std::memcpy(arena.data() + at, data, size);
        return static_cast<std::uint32_t>(at);
    }

    std::uint32_t add_resource(std::uint32_t kind, const void* payload, std::size_t size) {
        progpu_native_scene_resource resource{};
        resource.struct_size = sizeof(resource);
        resource.kind = kind;
        resource.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.generation = 1U;
        resource.payload_offset = append(payload, size);
        resource.payload_size = static_cast<std::uint32_t>(size);
        resources.push_back(resource);
        return static_cast<std::uint32_t>(resources.size() - 1U);
    }

    void add_command(std::uint32_t kind, std::uint32_t state, const void* payload, std::size_t size) {
        progpu_native_scene_command command{};
        command.struct_size = sizeof(command);
        command.kind = kind;
        command.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        command.state_index = state;
        command.resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (size != 0U) {
            command.payload_offset = append(payload, size);
            command.payload_size = static_cast<std::uint32_t>(size);
        }
        commands.push_back(command);
    }
};

inline void remap_index(std::uint32_t& index, std::uint32_t base) noexcept {
    if (index != PROGPU_NATIVE_SCENE_NO_INDEX) {
        index += base;
    }
}

inline void copy_fragment(output& out, std::span<const std::byte> fragment, const progpu_native_affine_2d& transform) {
    const auto header = read_at<progpu_native_scene_header>(fragment, 0U);
    const std::uint32_t base = static_cast<std::uint32_t>(out.resources.size());
    // The fragment's arena as one block, so offsets inside payloads stay valid.
    const std::size_t block = (out.arena.size() + 15U) & ~std::size_t{15U};
    out.arena.resize(block + header.arena_size);
    if (header.arena_size != 0U) {
        std::memcpy(out.arena.data() + block, fragment.data() + header.arena_offset, header.arena_size);
    }
    const auto relocate = [&](std::uint32_t offset, std::uint32_t size) -> std::uint32_t {
        return size == 0U ? 0U : static_cast<std::uint32_t>(block + (offset - header.arena_offset));
    };
    const bool moved = !identity(transform);
    for (std::uint32_t index = 0U; index < header.resource_count; ++index) {
        auto resource = read_at<progpu_native_scene_resource>(
            fragment, header.resource_offset + static_cast<std::size_t>(index) * header.resource_stride);
        resource.struct_size = sizeof(resource);
        resource.payload_offset = relocate(resource.payload_offset, resource.payload_size);
        resource.auxiliary_offset = relocate(resource.auxiliary_offset, resource.auxiliary_size);
        std::byte* payload = out.arena.data() + resource.payload_offset;
        if (resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_STATE) {
            progpu_native_scene_state state{};
            std::memcpy(&state, payload, sizeof(state));
            if ((state.flags & PROGPU_NATIVE_SCENE_STATE_MASK) != 0U) {
                state.mask_resource_index += base;
            }
            if (moved) {
                state.transform = compose(state.transform, transform);
                if ((state.flags & PROGPU_NATIVE_SCENE_STATE_CLIP_RECT) != 0U) {
                    state.clip_rect = map(state.clip_rect, transform);
                }
            }
            std::memcpy(payload, &state, sizeof(state));
        } else if (resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK && moved) {
            std::uint32_t kind = 0U;
            std::memcpy(&kind, payload + sizeof(std::uint32_t), sizeof(kind));
            if (kind == PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE) {
                progpu_native_scene_layer_mask mask{};
                std::memcpy(&mask, payload, sizeof(mask));
                mask.transform = compose(mask.transform, transform);
                std::memcpy(payload, &mask, sizeof(mask));
            } else if (kind == PROGPU_NATIVE_SCENE_LAYER_MASK_ANALYTIC_CHAIN) {
                progpu_native_scene_layer_mask_chain chain{};
                std::memcpy(&chain, payload, sizeof(chain));
                for (std::uint32_t mask = 0U; mask < chain.mask_count && mask < PROGPU_NATIVE_SCENE_MAX_ANALYTIC_MASKS; ++mask) {
                    chain.masks[mask].transform = compose(chain.masks[mask].transform, transform);
                }
                std::memcpy(payload, &chain, sizeof(chain));
            } else if (kind == PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH) {
                progpu_native_scene_layer_brush_mask brush{};
                std::memcpy(&brush, payload, sizeof(brush));
                brush.transform = compose(brush.transform, transform);
                std::memcpy(payload, &brush, sizeof(brush));
            }
        }
        out.resources.push_back(resource);
    }
    for (std::uint32_t index = 0U; index < header.command_count; ++index) {
        auto command = read_at<progpu_native_scene_command>(
            fragment, header.command_offset + static_cast<std::size_t>(index) * header.command_stride);
        command.struct_size = sizeof(command);
        remap_index(command.state_index, base);
        remap_index(command.resource_index, base);
        command.payload_offset = relocate(command.payload_offset, command.payload_size);
        std::byte* payload = out.arena.data() + command.payload_offset;
        switch (command.kind) {
            case PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER: {
                progpu_native_scene_layer layer{};
                std::memcpy(&layer, payload, sizeof(layer));
                remap_index(layer.mask_resource_index, base);
                remap_index(layer.effect_resource_index, base);
                if (moved && (layer.flags & PROGPU_NATIVE_SCENE_LAYER_BOUNDS) != 0U) {
                    layer.bounds = map(layer.bounds, transform);
                }
                std::memcpy(payload, &layer, sizeof(layer));
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH:
                if (command.payload_size >= sizeof(progpu_native_scene_draw_brushes)) {
                    progpu_native_scene_draw_brushes brushes{};
                    std::memcpy(&brushes, payload, sizeof(brushes));
                    remap_index(brushes.brush_resource_index, base);
                    std::memcpy(payload, &brushes, sizeof(brushes));
                }
                break;
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN:
                if ((command.flags & PROGPU_NATIVE_SCENE_GLYPH_STYLED) != 0U &&
                    command.payload_size >= sizeof(progpu_native_scene_glyph_draw)) {
                    progpu_native_scene_glyph_draw draw{};
                    std::memcpy(&draw, payload, sizeof(draw));
                    remap_index(draw.style_resource_index, base);
                    std::memcpy(payload, &draw, sizeof(draw));
                }
                break;
            default:
                break;
        }
        if (moved) {
            const auto bounds = map({command.bounds_x, command.bounds_y, command.bounds_width, command.bounds_height},
                transform);
            command.bounds_x = bounds.x;
            command.bounds_y = bounds.y;
            command.bounds_width = bounds.width;
            command.bounds_height = bounds.height;
        }
        out.commands.push_back(command);
    }
}

inline void flatten_group(output& out, const tree& groups, std::uint64_t id, const group& value,
    const progpu_native_affine_2d& parent_transform) {
    const auto transform = id == root_id ? parent_transform : compose(value.properties.transform, parent_transform);
    const auto& properties = value.properties;
    const bool clipped = id != root_id && properties.clip_kind != PROGPU_NATIVE_GROUP_CLIP_NONE;
    const bool faded = id != root_id && properties.opacity < 1.0F;
    const bool layered = clipped || faded;
    if (layered) {
        progpu_native_scene_layer layer{};
        layer.struct_size = sizeof(layer);
        layer.opacity = properties.opacity;
        layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
        layer.mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (clipped) {
            layer.flags |= PROGPU_NATIVE_SCENE_LAYER_BOUNDS;
            layer.bounds = map(properties.clip_rect, transform);
        }
        if (clipped && properties.clip_kind == PROGPU_NATIVE_GROUP_CLIP_ROUNDED_RECTANGLE &&
            (properties.clip_radius_x > 0.0F || properties.clip_radius_y > 0.0F)) {
            progpu_native_scene_layer_mask mask{};
            mask.struct_size = sizeof(mask);
            mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE;
            mask.bounds = properties.clip_rect;
            mask.transform = transform;
            for (int corner = 0; corner < 4; ++corner) {
                mask.corner_radii_x[corner] = properties.clip_radius_x;
                mask.corner_radii_y[corner] = properties.clip_radius_y;
            }
            mask.opacity = 1.0F;
            layer.mask_resource_index =
                out.add_resource(PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK, &mask, sizeof(mask));
        }
        out.add_command(PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER, PROGPU_NATIVE_SCENE_NO_INDEX, &layer, sizeof(layer));
    }
    const bool transformed = !identity(transform);
    if (transformed) {
        progpu_native_scene_state state{};
        state.struct_size = sizeof(state);
        state.transform = transform;
        state.opacity = 1.0F;
        const std::uint32_t index = out.add_resource(PROGPU_NATIVE_SCENE_RESOURCE_STATE, &state, sizeof(state));
        out.add_command(PROGPU_NATIVE_SCENE_COMMAND_SAVE, index, nullptr, 0U);
    }
    if (!value.content.empty()) {
        copy_fragment(out, value.content, transform);
    }
    for (const auto child : value.children) {
        flatten_group(out, groups, child, *groups.find(child), transform);
    }
    if (transformed) {
        out.add_command(PROGPU_NATIVE_SCENE_COMMAND_RESTORE, PROGPU_NATIVE_SCENE_NO_INDEX, nullptr, 0U);
    }
    if (layered) {
        out.add_command(PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER, PROGPU_NATIVE_SCENE_NO_INDEX, nullptr, 0U);
    }
}

} // namespace flatten_detail

// What the flattened stream of the frame before held at each resource id: a
// hash of the resource's content and the generation it was given. A resource
// keeps its generation while its content does not change, and takes the new
// scene generation when it does, as the engine's retained identities require.
struct resource_identity final {
    std::uint64_t hash = 0U;
    std::uint64_t generation = 0U;
};

namespace flatten_detail {

// The stream of what `out` holds. Its resources and commands are numbered in
// drawing order; its offsets are absolute.
inline std::vector<std::byte> write(const output& out, std::uint64_t scene_id, std::uint64_t generation,
    std::vector<resource_identity>& identities) {
    progpu_native_scene_header header{};
    header.struct_size = sizeof(header);
    header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    header.scene_id = scene_id;
    header.generation = generation;
    header.command_offset = sizeof(header);
    header.command_count = static_cast<std::uint32_t>(out.commands.size());
    header.command_stride = sizeof(progpu_native_scene_command);
    header.resource_offset = header.command_offset + header.command_count * header.command_stride;
    header.resource_count = static_cast<std::uint32_t>(out.resources.size());
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.arena_offset = (header.resource_offset + header.resource_count * header.resource_stride + 15U) & ~15U;
    header.arena_size = static_cast<std::uint32_t>((out.arena.size() + 15U) & ~std::size_t{15U});
    header.total_size = header.arena_offset + header.arena_size;
    std::vector<std::byte> bytes(header.total_size);
    std::memcpy(bytes.data(), &header, sizeof(header));
    std::uint64_t command_id = 0U;
    for (std::size_t index = 0U; index < out.commands.size(); ++index) {
        auto command = out.commands[index];
        command.command_id = ++command_id;
        if (command.payload_size != 0U) {
            command.payload_offset += header.arena_offset;
        }
        std::memcpy(bytes.data() + header.command_offset + index * sizeof(command), &command, sizeof(command));
    }
    // An external image keeps the identity the host binds its texture by; the
    // other resources are numbered around those identities.
    const auto external = [](const progpu_native_scene_resource& resource) noexcept {
        return resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_IMAGE &&
            (resource.flags & PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE) != 0U;
    };
    std::vector<std::uint64_t> external_ids;
    for (const auto& resource : out.resources) {
        if (external(resource)) {
            external_ids.push_back(resource.resource_id);
        }
    }
    std::sort(external_ids.begin(), external_ids.end());
    std::uint64_t resource_id = 0U;
    identities.resize(out.resources.size());
    for (std::size_t index = 0U; index < out.resources.size(); ++index) {
        auto resource = out.resources[index];
        if (external(resource)) {
            if (resource.payload_size != 0U) resource.payload_offset += header.arena_offset;
            if (resource.auxiliary_size != 0U) resource.auxiliary_offset += header.arena_offset;
            std::memcpy(bytes.data() + header.resource_offset + index * sizeof(resource), &resource, sizeof(resource));
            continue;
        }
        do {
            ++resource_id;
        } while (std::binary_search(external_ids.begin(), external_ids.end(), resource_id));
        resource.resource_id = resource_id;
        std::uint64_t hash = content_hash(std::span(out.arena.data() + resource.payload_offset, resource.payload_size));
        hash = hash * 31U + content_hash(std::span(out.arena.data() + resource.auxiliary_offset, resource.auxiliary_size));
        hash = hash * 31U + resource.kind;
        hash = hash * 31U + resource.flags;
        auto& identity = identities[index];
        if (identity.generation == 0U || identity.hash != hash) {
            identity.hash = hash;
            identity.generation = generation;
        }
        resource.generation = identity.generation;
        if (resource.payload_size != 0U) resource.payload_offset += header.arena_offset;
        if (resource.auxiliary_size != 0U) resource.auxiliary_offset += header.arena_offset;
        std::memcpy(bytes.data() + header.resource_offset + index * sizeof(resource), &resource, sizeof(resource));
    }
    if (!out.arena.empty()) {
        std::memcpy(bytes.data() + header.arena_offset, out.arena.data(), out.arena.size());
    }
    return bytes;
}

} // namespace flatten_detail

// The scene stream of the tree. Its resources and commands are numbered in
// drawing order; its offsets are absolute.
inline std::vector<std::byte> flatten(const tree& groups, std::uint64_t scene_id, std::uint64_t generation,
    std::vector<resource_identity>& identities) {
    flatten_detail::output out;
    const progpu_native_affine_2d identity{1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    flatten_detail::flatten_group(out, groups, root_id, *groups.find(root_id), identity);
    return flatten_detail::write(out, scene_id, generation, identities);
}

// Stage 2 of #470: what a group's content may hold to be compiled on its own,
// into a compiled scene of its own, and drawn in the root pass with the others.
// - Analytic shapes, in states without a mask.
// - Path fills (not source paths). Their vertices name tiles of the engine's
//   path atlas, which keeps them for the epoch of its cache, as the glyph atlas
//   does below.
// - Glyph runs of outlines (carried or registered with the engine), styled or
//   not. Their instances name tiles of the engine's glyph atlas, which keeps
//   them for the epoch of its cache: a group compiled in an earlier epoch, or
//   against an atlas texture since replaced, is compiled again before it is
//   drawn (docs/native/retained-groups.md). Color glyphs, painted glyph runs
//   and RGB glyph runs wait: their atlas and paint bindings are per scene.
// - Retained hit-test index resources (`PROGPU_NATIVE_SCENE_RESOURCE_HIT_TEST_INDEX`)
//   carry local-space hit-test metadata without affecting root-pass rendering.
// - Images, strokes, layers and masks wait for their own steps.
// A tree with any other content keeps the flattened path of stage 1.
inline bool compiled_alone(std::span<const std::byte> fragment) noexcept {
    const auto header = read_at<progpu_native_scene_header>(fragment, 0U);
    for (std::uint32_t index = 0U; index < header.resource_count; ++index) {
        const auto resource = read_at<progpu_native_scene_resource>(
            fragment, header.resource_offset + static_cast<std::size_t>(index) * header.resource_stride);
        switch (resource.kind) {
            case PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH:
            case PROGPU_NATIVE_SCENE_RESOURCE_PATH_BATCH:
            case PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE:
            case PROGPU_NATIVE_SCENE_RESOURCE_TEXT_STYLE_TABLE:
            case PROGPU_NATIVE_SCENE_RESOURCE_HIT_TEST_INDEX:
                break;
            case PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN:
                if ((resource.flags & PROGPU_NATIVE_SCENE_COLOR_GLYPH_BITMAPS) != 0U) {
                    return false;
                }
                break;
            case PROGPU_NATIVE_SCENE_RESOURCE_STATE: {
                const auto state = read_at<progpu_native_scene_state>(fragment, resource.payload_offset);
                if ((state.flags & (PROGPU_NATIVE_SCENE_STATE_MASK | PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET)) != 0U) {
                    return false;
                }
                break;
            }
            default:
                return false;
        }
    }
    for (std::uint32_t index = 0U; index < header.command_count; ++index) {
        const auto command = read_at<progpu_native_scene_command>(
            fragment, header.command_offset + static_cast<std::size_t>(index) * header.command_stride);
        switch (command.kind) {
            case PROGPU_NATIVE_SCENE_COMMAND_SAVE:
            case PROGPU_NATIVE_SCENE_COMMAND_RESTORE:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN:
                break;
            default:
                return false;
        }
    }
    return true;
}

// Whether a group's content can take its translation late, from a transform
// slot read in the vertex stage (step 5 of #470): content that
// `compiled_alone` accepts, with no clip in its states, since a clip becomes a
// scissor in target pixels when the content is compiled. Glyph runs take it in
// the shared page of the tree, added to their instance positions: the text vertex
// stage reads no slot (its late transform would leave the certified glyph
// coverage frame), so a tree with such a group needs its page. Paths do not
// take it late: the subpixel phase of their coverage and the exact pixel mapping
// of their quads are made from the full transform, so a move compiles the group
// again (its tiles are found in the atlas, nothing is rasterized for a move by
// whole pixels).
inline bool translates_late(std::span<const std::byte> fragment) noexcept {
    const auto header = read_at<progpu_native_scene_header>(fragment, 0U);
    for (std::uint32_t index = 0U; index < header.command_count; ++index) {
        const auto command = read_at<progpu_native_scene_command>(
            fragment, header.command_offset + static_cast<std::size_t>(index) * header.command_stride);
        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH) {
            return false;
        }
    }
    for (std::uint32_t index = 0U; index < header.resource_count; ++index) {
        const auto resource = read_at<progpu_native_scene_resource>(
            fragment, header.resource_offset + static_cast<std::size_t>(index) * header.resource_stride);
        if (resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_STATE &&
            (read_at<progpu_native_scene_state>(fragment, resource.payload_offset).flags &
                PROGPU_NATIVE_SCENE_STATE_CLIP_RECT) != 0U) {
            return false;
        }
    }
    return compiled_alone(fragment);
}

// The scene stream of one group's own content, with its full transform: what
// `flatten` makes of the group, without its children and its layer. Draws
// without a state of their own get the transform from a SAVE, as there.
inline std::vector<std::byte> group_stream(const group& value, const progpu_native_affine_2d& transform,
    std::uint64_t scene_id, std::uint64_t generation, std::vector<resource_identity>& identities) {
    flatten_detail::output out;
    const bool transformed = !flatten_detail::identity(transform);
    if (transformed) {
        progpu_native_scene_state state{};
        state.struct_size = sizeof(state);
        state.transform = transform;
        state.opacity = 1.0F;
        const std::uint32_t index = out.add_resource(PROGPU_NATIVE_SCENE_RESOURCE_STATE, &state, sizeof(state));
        out.add_command(PROGPU_NATIVE_SCENE_COMMAND_SAVE, index, nullptr, 0U);
    }
    if (!value.content.empty()) {
        flatten_detail::copy_fragment(out, value.content, transform);
    }
    if (transformed) {
        out.add_command(PROGPU_NATIVE_SCENE_COMMAND_RESTORE, PROGPU_NATIVE_SCENE_NO_INDEX, nullptr, 0U);
    }
    return flatten_detail::write(out, scene_id, generation, identities);
}

// Writes a delta: the records in order, their payloads and fragments in the
// arena. For tests and C++ hosts; the Rust writer is #472.
class delta_writer final {
public:
    void add(std::uint64_t id, std::uint64_t parent, std::uint32_t index,
        const progpu_native_scene_group_properties& properties) {
        push(PROGPU_NATIVE_SCENE_COMMAND_GROUP_ADD, id, parent, index, properties, {});
    }
    void remove(std::uint64_t id) {
        push(PROGPU_NATIVE_SCENE_COMMAND_GROUP_REMOVE, id, 0U, 0U, {}, {});
    }
    void content(std::uint64_t id, std::span<const std::byte> fragment) {
        push(PROGPU_NATIVE_SCENE_COMMAND_GROUP_CONTENT, id, 0U, 0U, {}, fragment);
    }
    void properties(std::uint64_t id, const progpu_native_scene_group_properties& properties) {
        push(PROGPU_NATIVE_SCENE_COMMAND_GROUP_PROPERTIES, id, 0U, 0U, properties, {});
    }
    void move(std::uint64_t id, std::uint64_t parent, std::uint32_t index) {
        push(PROGPU_NATIVE_SCENE_COMMAND_GROUP_MOVE, id, parent, index, {}, {});
    }

    std::vector<std::byte> build(std::uint64_t scene_id, std::uint64_t generation) const {
        progpu_native_scene_header header{};
        header.struct_size = sizeof(header);
        header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
        header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
        header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
        header.flags = PROGPU_NATIVE_SCENE_FLAG_GROUP_DELTA;
        header.scene_id = scene_id;
        header.generation = generation;
        header.command_offset = sizeof(header);
        header.command_count = static_cast<std::uint32_t>(records_.size());
        header.command_stride = sizeof(progpu_native_scene_command);
        header.resource_offset = header.command_offset + header.command_count * header.command_stride;
        header.arena_offset = header.resource_offset;
        const std::size_t records_bytes = records_.size() * sizeof(progpu_native_scene_group_record);
        std::size_t fragment_bytes = 0U;
        for (const auto& fragment : fragments_) {
            fragment_bytes += (fragment.size() + 15U) & ~std::size_t{15U};
        }
        header.arena_size = static_cast<std::uint32_t>(records_bytes + fragment_bytes);
        header.total_size = header.arena_offset + header.arena_size;
        std::vector<std::byte> bytes(header.total_size);
        std::memcpy(bytes.data(), &header, sizeof(header));
        std::size_t fragment_at = header.arena_offset + records_bytes;
        for (std::size_t index = 0U; index < records_.size(); ++index) {
            auto record = records_[index].record;
            const auto& fragment = fragments_[index];
            if (!fragment.empty()) {
                record.fragment_offset = static_cast<std::uint32_t>(fragment_at);
                record.fragment_size = static_cast<std::uint32_t>(fragment.size());
                std::memcpy(bytes.data() + fragment_at, fragment.data(), fragment.size());
                fragment_at += (fragment.size() + 15U) & ~std::size_t{15U};
            }
            const std::size_t payload = header.arena_offset + index * sizeof(record);
            std::memcpy(bytes.data() + payload, &record, sizeof(record));
            progpu_native_scene_command command{};
            command.struct_size = sizeof(command);
            command.kind = records_[index].kind;
            command.command_id = index + 1U;
            command.state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            command.resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            command.payload_offset = static_cast<std::uint32_t>(payload);
            command.payload_size = sizeof(record);
            std::memcpy(bytes.data() + header.command_offset + index * sizeof(command), &command, sizeof(command));
        }
        return bytes;
    }

private:
    struct entry final {
        std::uint32_t kind = 0U;
        progpu_native_scene_group_record record{};
    };

    void push(std::uint32_t kind, std::uint64_t id, std::uint64_t parent, std::uint32_t index,
        const progpu_native_scene_group_properties& properties, std::span<const std::byte> fragment) {
        entry value{};
        value.kind = kind;
        value.record.struct_size = sizeof(value.record);
        value.record.group_id = id;
        value.record.parent_id = parent;
        value.record.index = index;
        value.record.properties = properties;
        records_.push_back(value);
        fragments_.emplace_back(fragment.begin(), fragment.end());
    }

    std::vector<entry> records_;
    std::vector<std::vector<std::byte>> fragments_;
};

} // namespace progpu::native::groups
