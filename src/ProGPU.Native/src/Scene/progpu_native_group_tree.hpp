#pragma once

#include "progpu_native.h"
#include "progpu_native_scene.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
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

inline void merge_properties(
    progpu_native_scene_group_properties& target,
    const progpu_native_scene_group_properties& source,
    std::uint32_t mask) noexcept {
    if ((mask & PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM) != 0U) {
        target.transform = source.transform;
    }
    if ((mask & PROGPU_NATIVE_GROUP_PROPERTY_CLIP) != 0U) {
        target.clip_kind = source.clip_kind;
        target.clip_rect = source.clip_rect;
        target.clip_radius_x = source.clip_radius_x;
        target.clip_radius_y = source.clip_radius_y;
    }
    if ((mask & PROGPU_NATIVE_GROUP_PROPERTY_OPACITY) != 0U) {
        target.opacity = source.opacity;
    }
}

struct apply_result final {
    progpu_native_status status = PROGPU_NATIVE_STATUS_SUCCESS;
    std::uint32_t validation_error = PROGPU_NATIVE_SCENE_VALIDATION_NONE;
    std::uint32_t error_record = 0U;
    std::uint32_t record_count = 0U;
    std::uint64_t contents_replaced = 0U;
    std::uint64_t contents_unchanged = 0U;
};

// One record of a delta, read and checked for its own fields.
struct parsed_record final {
    std::uint32_t kind = 0U;
    progpu_native_scene_group_record record{};
    std::span<const std::byte> fragment;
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

    std::size_t size() const noexcept {
        return groups_.size() - 1U;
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
        apply_result result{};
        std::vector<parsed_record> records;
        if (!parse(delta, records, result)) {
            result.status = PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            return result;
        }
        result.record_count = static_cast<std::uint32_t>(records.size());
        if (!check(records, result)) {
            result.status = PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            return result;
        }
        for (const auto& parsed : records) {
            apply_record(parsed, result);
        }
        return result;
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

    static bool parse(std::span<const std::byte> delta, std::vector<parsed_record>& records, apply_result& result) {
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
                if (!parsed.fragment.empty() &&
                    scene::validate(parsed.fragment.data(), parsed.fragment.size()).status !=
                        PROGPU_NATIVE_STATUS_SUCCESS) {
                    return fail(result, PROGPU_NATIVE_SCENE_VALIDATION_RANGE, index);
                }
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
            records.push_back(parsed);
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

    void apply_record(const parsed_record& parsed, apply_result& result) {
        const auto id = parsed.record.group_id;
        switch (parsed.kind) {
            case PROGPU_NATIVE_SCENE_COMMAND_GROUP_ADD: {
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
                detach(id);
                erase_subtree(id);
                break;
            case PROGPU_NATIVE_SCENE_COMMAND_GROUP_CONTENT: {
                auto& value = groups_.at(id);
                const auto hash = content_hash(parsed.fragment);
                if (hash == value.content_hash && value.content.size() == parsed.fragment.size() &&
                    std::equal(value.content.begin(), value.content.end(), parsed.fragment.begin())) {
                    ++result.contents_unchanged;
                    break;
                }
                value.content.assign(parsed.fragment.begin(), parsed.fragment.end());
                value.content_hash = hash;
                ++result.contents_replaced;
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_GROUP_PROPERTIES:
                merge_properties(groups_.at(id).properties, parsed.record.properties, parsed.record.properties.mask);
                break;
            case PROGPU_NATIVE_SCENE_COMMAND_GROUP_MOVE:
                detach(id);
                groups_.at(id).parent = parsed.record.parent_id;
                insert_child(groups_.at(parsed.record.parent_id).children, id, parsed.record.index);
                break;
            default:
                break;
        }
    }

    std::unordered_map<std::uint64_t, group> groups_;
};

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
