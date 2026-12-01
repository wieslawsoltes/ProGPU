#include "progpu_native_frame_execution_common.hpp"
#include "progpu_native_glyph_coverage_frame.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <limits>
#include <memory>
#include <span>
#include <cmath>
#include <vector>
#include <cstddef>
#include <cstring>
#include <new>
#include <unordered_map>
#include <utility>

// Retained groups compiled on their own (stage 2 of #470,
// docs/native/retained-groups.md): each group's content is a scene of its own,
// compiled into a compiled scene of its own.
namespace progpu::native::execution {

namespace {

// Installs a group's stream as the scene render_scene reads, and its compiled
// scene as the one it compiles into, and puts the engine's back when it ends.
// The fields are exchanged, not parked: the scenes kept per target (#454) never
// see the group's stream, and the active scene stays as it was.
class group_scene_input final {
public:
    group_scene_input(progpu_native_engine& engine, semantic_group_compiled& group, std::uint64_t scene_id) noexcept
        : engine_(engine), group_(group), compiled_(engine.compiled), scene_id_(scene_id) {
        exchange();
        engine_.compiled = &group_.scene;
    }
    ~group_scene_input() {
        exchange();
        engine_.compiled = compiled_;
    }
    group_scene_input(const group_scene_input&) = delete;
    group_scene_input& operator=(const group_scene_input&) = delete;

private:
    void exchange() noexcept {
        std::swap(engine_.semantic_scene_snapshot, group_.stream);
        std::swap(engine_.semantic_scene_id, scene_id_);
        std::swap(engine_.semantic_scene_generation, group_.generation);
        std::swap(engine_.semantic_scene_hash, group_.hash);
        std::swap(engine_.semantic_scene_header, group_.header);
        std::swap(engine_.semantic_scene_metrics, group_.metrics);
    }

    progpu_native_engine& engine_;
    semantic_group_compiled& group_;
    semantic_compiled_scene* compiled_;
    std::uint64_t scene_id_ = 0U;
};

// The bytes of the translation in a transform slot: the last column of the late
// transform the vertex stage reads.
constexpr std::size_t slot_translation_offset =
    offsetof(gpu_uniforms, model_view_projection) + 12U * sizeof(float);

// Writes a group's transform slot: the frame uniforms of the root pass, with the
// group's translation as their late transform. Creates the slot the first time,
// and writes nothing when it holds these already: a group compiled again for a new
// content keeps its target and translation (step 17).
bool write_transform_slot(progpu_native_engine& engine, semantic_compiled_scene& scene,
    const progpu_native_scene_frame& frame, float translation_x, float translation_y,
    std::uint64_t& upload_bytes) noexcept {
    const std::array<std::uint32_t, 5U> key{frame.width, frame.height, std::bit_cast<std::uint32_t>(frame.dpi_scale),
        std::bit_cast<std::uint32_t>(translation_x), std::bit_cast<std::uint32_t>(translation_y)};
    if (scene.transform_uniform_buffer != nullptr && scene.transform_slot_valid && scene.transform_slot_key == key) {
        return true;
    }
    if (scene.transform_uniform_buffer == nullptr) {
        WGPUBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view("ProGPU native group transform slot");
        descriptor.usage = WGPUBufferUsage_Uniform | WGPUBufferUsage_CopyDst;
        descriptor.size = sizeof(gpu_uniforms);
        scene.transform_uniform_buffer = wgpuDeviceCreateBuffer(engine.device, &descriptor);
        if (scene.transform_uniform_buffer == nullptr) {
            return false;
        }
    }
    gpu_uniforms uniforms = create_uniforms(frame.width, frame.height, frame.dpi_scale);
    certify_root_glyph_coverage_frame(uniforms, frame.width, frame.height, 0.0F, 0.0F,
        static_cast<float>(frame.width), static_cast<float>(frame.height));
    uniforms.model_view_projection[12] = translation_x;
    uniforms.model_view_projection[13] = translation_y;
    wgpuQueueWriteBuffer(engine.queue, scene.transform_uniform_buffer, 0U, &uniforms, sizeof(uniforms));
    upload_bytes += sizeof(uniforms);
    scene.transform_slot_key = key;
    scene.transform_slot_valid = true;
    return true;
}

// Makes the part of a group's compile that reads only the group (step 18): the
// stream of its content with `transform` composed into it, from `identities`,
// its validation and its hashes. Reads nothing of the engine, so it runs on any
// thread. False when it could not be made; the compile then makes it again on
// the engine's thread and reports why.
bool prepare_group(const progpu::native::groups::group& value, const progpu_native_affine_2d& transform,
    std::uint64_t scene_id, std::uint64_t generation, std::uint64_t resource_scope,
    const std::vector<progpu::native::groups::resource_identity>& identities,
    semantic_group_prepared& prepared) noexcept {
    prepared.ready = false;
    try {
        prepared.identities = identities;
        prepared.stream = progpu::native::groups::group_stream(value, transform, scene_id, generation,
            prepared.identities);
        const auto validation = progpu::native::scene::validate(prepared.stream.data(), prepared.stream.size());
        if (validation.status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return false;
        }
        prepared.header = validation.header;
        prepared.metrics = {};
        prepared.metrics.struct_size = sizeof(progpu_native_scene_metrics);
        progpu::native::scene::write_metrics(validation, &prepared.metrics);
        prepared.hash = append_content_hash64(14695981039346656037ULL, prepared.stream.data(), prepared.stream.size());
        prepared.hashes = progpu::native::semantic::compute_content_hashes(
            prepared.stream.data(), prepared.header, resource_scope);
    } catch (...) {
        return false;
    }
    prepared.content_hash = value.content_hash;
    prepared.transform = transform;
    prepared.scene_id = scene_id;
    prepared.generation = generation;
    prepared.resource_scope = resource_scope;
    prepared.ready = true;
    return true;
}

// Whether a group's prepared stream is the one its compile with these inputs
// makes. The transform is compared bit for bit, as the stream holds its bits.
bool prepared_for(const semantic_group_prepared& prepared, const progpu::native::groups::group& value,
    const progpu_native_affine_2d& transform, std::uint64_t scene_id, std::uint64_t generation,
    std::uint64_t resource_scope) noexcept {
    return prepared.ready && prepared.content_hash == value.content_hash && prepared.scene_id == scene_id &&
        prepared.generation == generation && prepared.resource_scope == resource_scope &&
        std::memcmp(&prepared.transform, &transform, sizeof(transform)) == 0;
}

} // namespace

progpu_native_status compile_group(
    progpu_native_engine* engine,
    const progpu_native_scene_frame& frame,
    std::uint64_t scene_id,
    std::uint64_t generation,
    const progpu::native::groups::group& value,
    const progpu_native_affine_2d& transform,
    bool late,
    float translation_x,
    float translation_y,
    semantic_group_compiled& group,
    progpu_native_scene_frame_metrics* metrics) {
    auto& prepared = group.prepared;
    if (prepared_for(prepared, value, transform, scene_id, generation, engine->semantic_resource_scope)) {
        // Made ahead of the walk (step 18), from the identities the group still has.
        std::swap(group.stream, prepared.stream);
        std::swap(group.identities, prepared.identities);
        group.generation = generation;
        group.header = prepared.header;
        group.metrics = prepared.metrics;
        group.hash = prepared.hash;
        group.scene.hashes = prepared.hashes;
        prepared.ready = false;
        // The stream it replaced is not kept: the next one is written anew.
        std::vector<std::byte>().swap(prepared.stream);
    } else {
        prepared.ready = false;
        try {
            group.stream =
                progpu::native::groups::group_stream(value, transform, scene_id, generation, group.identities);
        } catch (const std::bad_alloc&) {
            group.content_hash = 0U;
            return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The stream of a group could not be written.");
        }
        const auto validation = progpu::native::scene::validate(group.stream.data(), group.stream.size());
        if (validation.status != PROGPU_NATIVE_STATUS_SUCCESS) {
            group.content_hash = 0U;
            return engine->fail(validation.status, "The stream of a group failed validation.");
        }
        group.generation = generation;
        group.header = validation.header;
        group.metrics = {};
        group.metrics.struct_size = sizeof(progpu_native_scene_metrics);
        progpu::native::scene::write_metrics(validation, &group.metrics);
        group.hash = append_content_hash64(14695981039346656037ULL, group.stream.data(), group.stream.size());
        try {
            group.scene.hashes = progpu::native::semantic::compute_content_hashes(
                group.stream.data(), group.header, engine->semantic_resource_scope);
        } catch (const std::bad_alloc&) {
            group.content_hash = 0U;
            return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The hashes of a group could not be computed.");
        }
    }
    group.scene.group_plan_applied = 0U;
    group.scene.late_translation = late;
    std::uint64_t slot_bytes = 0U;
    if (!write_transform_slot(*engine, group.scene, frame, late ? translation_x : 0.0F,
            late ? translation_y : 0.0F, slot_bytes)) {
        group.content_hash = 0U;
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The transform slot of a group could not be created.");
    }

    progpu_native_scene_frame target{};
    std::memcpy(&target, &frame, std::min<std::size_t>(frame.struct_size, sizeof(target)));
    target.scene_id = scene_id;
    target.generation = generation;
    if (target.struct_size >= offsetof(progpu_native_scene_frame, flags) + sizeof(target.flags)) {
        target.flags = 0U;
    }
    progpu_native_status status = PROGPU_NATIVE_STATUS_SUCCESS;
    {
        group_scene_input input(*engine, group, scene_id);
        engine->semantic_compile_only = true;
        status = render_scene(engine, &target, metrics);
        engine->semantic_compile_only = false;
    }
    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        group.content_hash = 0U;
        return status;
    }
    if (metrics != nullptr && metrics->struct_size >= offsetof(progpu_native_scene_frame_metrics,
            brush_upload_bytes)) {
        metrics->uniform_upload_bytes += slot_bytes;
    }
    group.content_hash = value.content_hash;
    group.transform = transform;
    group.translation_x = late ? translation_x : 0.0F;
    group.translation_y = late ? translation_y : 0.0F;
    group.width = frame.width;
    group.height = frame.height;
    group.dpi_scale = frame.dpi_scale;
    group.compile_serial = ++engine->group_compile_serial;
    group.uses_glyph_atlas = !group.scene.glyph_instances.empty();
    group.glyph_atlas_epoch = engine->glyph_atlas_cache.epoch();
    group.text_atlas_bind_group = engine->text_atlas_bind_group;
    group.uses_path_atlas = !group.scene.path_vertices.empty();
    group.own = {group.scene.analytic_uniform_bind_group, group.scene.analytic_cache.vertex_buffer,
        group.scene.analytic_cache.index_buffer, group.scene.text_uniform_bind_group,
        group.scene.text_vertex_buffer, group.scene.path_vertex_buffer, group.scene.path_index_buffer};
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

namespace {

// Whether a group's glyph instances or commands name an atlas the engine no
// longer has: tiles of an earlier epoch of the atlas cache (cleared when full, at
// another scale, or by a direct glyph frame), or an atlas texture since replaced
// (grown, or its color atlas made again). Such a group is compiled again.
bool glyph_atlas_changed(const progpu_native_engine& engine, const semantic_group_compiled& group) noexcept {
    return group.uses_glyph_atlas && (group.glyph_atlas_epoch != engine.glyph_atlas_cache.epoch() ||
        group.text_atlas_bind_group != engine.text_atlas_bind_group);
}

// The same for the path atlas: a group whose path vertices name tiles of an
// earlier epoch of the path atlas cache (cleared when full, or by a direct path
// frame), or whose commands bind an atlas texture since replaced (grown).
bool path_atlas_changed(const progpu_native_engine& engine, const semantic_group_compiled& group) noexcept {
    return group.uses_path_atlas && (group.scene.path_atlas_epoch != engine.path_atlas_cache.epoch() ||
        group.scene.path_atlas_bind_group != engine.path_atlas_bind_group);
}

bool atlas_changed(const progpu_native_engine& engine, const semantic_group_compiled& group) noexcept {
    return glyph_atlas_changed(engine, group) || path_atlas_changed(engine, group);
}

// Whether the atlases are those the tree recorded at the end of its last walk:
// every group of the tree then names them, and none needs to be looked into.
bool atlases_of_tree(const progpu_native_engine& engine, const semantic_group_tree_compiled& tree) noexcept {
    return tree.glyph_atlas_epoch == engine.glyph_atlas_cache.epoch() &&
        tree.text_atlas_bind_group == engine.text_atlas_bind_group &&
        tree.path_atlas_epoch == engine.path_atlas_cache.epoch() &&
        tree.path_atlas_bind_group == engine.path_atlas_bind_group;
}

// Abandons the open scene encoder, with the raster work it holds for the atlas:
// the tiles that work was to write are forgotten.
void discard_scene_encoder(progpu_native_engine& engine) noexcept {
    if (engine.semantic_encoder != nullptr) {
        wgpuCommandEncoderRelease(engine.semantic_encoder);
        engine.semantic_encoder = nullptr;
    }
    engine.glyph_atlas_cache.clear();
    engine.glyph_raster_cache_valid = false;
    engine.path_atlas_cache.clear();
}

bool same_transform(const progpu_native_affine_2d& a, const progpu_native_affine_2d& b) noexcept {
    return a.m11 == b.m11 && a.m12 == b.m12 && a.m21 == b.m21 && a.m22 == b.m22 && a.m31 == b.m31 &&
        a.m32 == b.m32;
}

// Whether every group of the tree can be drawn from a compiled scene of its own.
// Keeps a record for each group with content, and releases the records of the
// groups no longer in the tree. May throw std::bad_alloc.
// `changed_bytes` adds up the contents of the groups whose content is not the one
// they were last compiled with: the work the walk has ahead (step 18).
bool check_tree(progpu_native_engine& engine, const progpu::native::groups::tree& tree,
    semantic_group_tree_compiled& compiled, std::uint64_t clock, std::uint64_t& changed_bytes) {
    namespace groups = progpu::native::groups;
    bool alone = true;
    std::vector<std::uint64_t> pending{groups::root_id};
    while (!pending.empty()) {
        const std::uint64_t id = pending.back();
        pending.pop_back();
        const auto* value = tree.find(id);
        if (value == nullptr) {
            continue;
        }
        if (id != groups::root_id && !groups::drawn_without_layer(value->properties)) {
            alone = false;
        }
        if (!value->content.empty()) {
            auto& record = compiled.groups[id];
            record.last_frame = clock;
            if (record.alone_hash != value->content_hash) {
                record.alone = groups::compiled_alone(value->content);
                record.late = record.alone && groups::translates_late(value->content);
                record.alone_hash = value->content_hash;
            }
            alone = alone && record.alone;
            if (record.content_hash != value->content_hash) {
                changed_bytes += value->content.size();
            }
        }
        pending.insert(pending.end(), value->children.begin(), value->children.end());
    }
    for (auto entry = compiled.groups.begin(); entry != compiled.groups.end();) {
        if (entry->second.last_frame != clock) {
            engine.release_compiled_scene(entry->second.scene);
            entry = compiled.groups.erase(entry);
            ++compiled.groups_removed;
        } else {
            ++entry;
        }
    }
    return alone;
}

bool valid_frame(const progpu_native_scene_frame& frame) noexcept {
    return frame.width != 0U && frame.height != 0U && std::isfinite(frame.dpi_scale) && frame.dpi_scale > 0.0F &&
        frame.target_view != 0U && std::isfinite(frame.clear_color.r) && std::isfinite(frame.clear_color.g) &&
        std::isfinite(frame.clear_color.b) && std::isfinite(frame.clear_color.a);
}

std::uint64_t upload_bytes(const progpu_native_scene_frame_metrics& metrics) noexcept {
    return metrics.vertex_upload_bytes + metrics.index_upload_bytes + metrics.texture_upload_bytes +
        metrics.uniform_upload_bytes + metrics.brush_upload_bytes + metrics.gradient_stop_upload_bytes;
}

} // namespace

// The shared page of a tree (#471, docs/native/retained-groups.md).
namespace {

using span_handle = std::uintptr_t;

template<typename Handle>
span_handle handle_of(Handle handle) noexcept {
    return reinterpret_cast<span_handle>(handle);
}

// Whether a group's root pass can come from the shared page: spans of command
// lists only, and an analytic page whose CPU copy is what its buffers hold.
bool page_eligible(const semantic_group_compiled& group) noexcept {
    const auto& scene = group.scene;
    for (const auto& span : scene.render_bundle_spans) {
        if (span.kind != semantic_replay_kind::bundle || span.bundle != nullptr || span.uses_depth ||
            span.group_page) {
            return false;
        }
    }
    // Glyph instances, when the group draws glyph runs, are the CPU copy of what
    // its own instance buffer holds; their style indices name its text styles.
    if (!scene.glyph_instances.empty() &&
        (!scene.glyph_cache_valid || !scene.glyph_gpu_cache_valid || scene.text_vertex_buffer == nullptr ||
            scene.glyph_instances.size() > std::numeric_limits<std::uint32_t>::max() ||
            scene.text_style_cache.styles.size() > std::numeric_limits<std::uint32_t>::max())) {
        return false;
    }
    // Path vertices and indices, when the group draws paths, are the CPU copy of
    // what its own path buffers hold; their brush indices name its brushes.
    if (!scene.path_vertices.empty() &&
        (!scene.path_cache_valid || !scene.path_gpu_cache_valid || scene.path_vertex_buffer == nullptr ||
            scene.path_index_buffer == nullptr ||
            scene.vertices.size() + scene.path_vertices.size() > std::numeric_limits<std::uint32_t>::max() ||
            scene.indices.size() + scene.path_indices.size() > std::numeric_limits<std::uint32_t>::max())) {
        return false;
    }
    const auto& analytic = scene.analytic_cache;
    if (scene.render_bundle_spans.empty() || !analytic.cache_valid) {
        return scene.vertices.empty() && scene.indices.empty();
    }
    return analytic.vertex_bytes == scene.vertices.size() * sizeof(progpu::native::vector_vertex) &&
        analytic.index_bytes == scene.indices.size() * sizeof(std::uint32_t) &&
        scene.vertices.size() <= std::numeric_limits<std::uint32_t>::max() &&
        scene.indices.size() <= std::numeric_limits<std::uint32_t>::max();
}

// The text styles a group places in the page: those its glyph instances name.
std::size_t page_styles(const semantic_compiled_scene& scene) noexcept {
    return scene.glyph_instances.empty() ? 0U : scene.text_style_cache.styles.size();
}

// Writes a group's glyph instances and text styles at their place in the page,
// with its style indices moved past the styles before it. A group that takes its
// translation late has it added to its instance positions, which the text vertex
// stage reads as they are: the sum the CPU makes when it applies the whole
// transform, since the instances were compiled with its linear part only.
void fill_group_glyphs(semantic_group_page& page, const semantic_group_compiled& group) noexcept {
    const auto& placement = group.placement;
    const auto& scene = group.scene;
    const float style_base = static_cast<float>(placement.style_base);
    const bool late = scene.late_translation;
    for (std::uint32_t index = 0U; index < placement.glyph_count; ++index) {
        auto instance = scene.glyph_instances[index];
        if (instance.brush_index >= 0.0F) {
            instance.brush_index += style_base;
        }
        if (late) {
            instance.snapped_logical_position[0] += placement.translation_x;
            instance.snapped_logical_position[1] += placement.translation_y;
        }
        page.glyphs[placement.glyph_base + index] = instance;
    }
    std::copy_n(scene.text_style_cache.styles.begin(), placement.style_count,
        page.styles.begin() + placement.style_base);
}

// Writes a group's analytic data at its place in the page, with its indices,
// brush indices and stop offsets moved past those of the groups before it.
void fill_group(semantic_group_page& page, const semantic_group_compiled& group) noexcept {
    const auto& placement = group.placement;
    const auto& scene = group.scene;
    const float brush_base = static_cast<float>(placement.brush_base);
    const bool late = scene.late_translation;
    for (std::uint32_t index = 0U; index < placement.vertex_count; ++index) {
        auto vertex = scene.vertices[index];
        vertex.brush_index += brush_base;
        if (late) {
            // As the vertex stage adds the slot's translation (mvp is otherwise the
            // identity for these vertices).
            vertex.position[0] += placement.translation_x;
            vertex.position[1] += placement.translation_y;
        }
        page.vertices[placement.vertex_base + index] = vertex;
    }
    for (std::uint32_t index = 0U; index < placement.index_count; ++index) {
        page.indices[placement.index_base + index] = scene.indices[index] + placement.vertex_base;
    }
    // The path vertices after the analytic ones, their brush indices moved as
    // theirs: a path's brush is one of the group's brushes.
    const std::uint32_t path_vertex_base = placement.vertex_base + placement.vertex_count;
    for (std::uint32_t index = 0U; index < placement.path_vertex_count; ++index) {
        auto vertex = scene.path_vertices[index];
        vertex.brush_index += brush_base;
        page.vertices[path_vertex_base + index] = vertex;
    }
    const std::uint32_t path_index_base = placement.index_base + placement.index_count;
    for (std::uint32_t index = 0U; index < placement.path_index_count; ++index) {
        page.indices[path_index_base + index] = scene.path_indices[index] + path_vertex_base;
    }
    for (std::uint32_t index = 0U; index < placement.brush_count; ++index) {
        auto brush = scene.brush_cache.brushes[index];
        brush.stop_offset += placement.stop_base;
        page.brushes[placement.brush_base + index] = brush;
    }
    std::copy_n(scene.brush_cache.gradient_stops.begin(), placement.stop_count,
        page.stops.begin() + placement.stop_base);
    fill_group_glyphs(page, group);
}

// Grows a buffer of the page to hold `required` bytes. True when it was made
// again (its content is gone).
bool ensure_page_buffer(progpu_native_engine& engine, WGPUBuffer& buffer, std::uint64_t& capacity,
    std::uint64_t required, std::uint64_t initial, WGPUBufferUsage usage, const char* label, bool& remade) {
    remade = false;
    required = std::max(required, initial);
    if (buffer != nullptr && required <= capacity) {
        return true;
    }
    std::uint64_t next = 0U;
    if (!progpu::native::try_calculate_buffer_capacity(capacity, required, initial, engine.max_buffer_size, next)) {
        return false;
    }
    WGPUBufferDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(label);
    descriptor.usage = usage | WGPUBufferUsage_CopyDst;
    descriptor.size = next;
    WGPUBuffer replacement = wgpuDeviceCreateBuffer(engine.device, &descriptor);
    if (replacement == nullptr) {
        return false;
    }
    if (buffer != nullptr) {
        wgpuBufferDestroy(buffer);
        wgpuBufferRelease(buffer);
    }
    buffer = replacement;
    capacity = next;
    remade = true;
    return true;
}

template<typename Value>
std::uint64_t write_range(progpu_native_engine& engine, WGPUBuffer buffer, const std::vector<Value>& values,
    std::size_t first, std::size_t count) noexcept {
    if (count == 0U) {
        return 0U;
    }
    const std::uint64_t bytes = count * sizeof(Value);
    wgpuQueueWriteBuffer(engine.queue, buffer, first * sizeof(Value), values.data() + first, bytes);
    return bytes;
}

// The bytes a write of the page also writes between two ranges rather than write
// them on their own (step 17): each write of the queue stages its bytes in a
// buffer of its own, which costs more than a few kilobytes copied. The page's
// arrays hold what its buffers hold, so the bytes between are those there.
constexpr std::size_t page_write_gap_bytes = 16U * 1024U;

// Writes the ranges [first, end) of `values` in `ranges`, joined where they
// overlap, touch or lie closer than `page_write_gap_bytes`, and empties them.
template<typename Value>
std::uint64_t write_ranges(progpu_native_engine& engine, WGPUBuffer buffer, const std::vector<Value>& values,
    std::vector<std::pair<std::uint32_t, std::uint32_t>>& ranges) noexcept {
    if (ranges.size() > 1U && !std::is_sorted(ranges.begin(), ranges.end())) {
        std::sort(ranges.begin(), ranges.end());
    }
    constexpr auto gap = static_cast<std::uint32_t>(std::max<std::size_t>(page_write_gap_bytes / sizeof(Value), 1U));
    std::uint64_t bytes = 0U;
    std::size_t index = 0U;
    while (index < ranges.size()) {
        const std::uint32_t first = ranges[index].first;
        std::uint32_t end = ranges[index].second;
        while (++index < ranges.size() && ranges[index].first <= end + gap) {
            end = std::max(end, ranges[index].second);
        }
        bytes += write_range(engine, buffer, values, first, end - first);
    }
    ranges.clear();
    return bytes;
}

// The pixels a draw can touch: [x0, x1) by [y0, y1) in target pixels.
struct pixel_bounds final {
    std::int32_t x0 = 0;
    std::int32_t y0 = 0;
    std::int32_t x1 = 0;
    std::int32_t y1 = 0;
};

bool overlaps(const pixel_bounds& a, const pixel_bounds& b) noexcept {
    return a.x0 < b.x1 && b.x0 < a.x1 && a.y0 < b.y1 && b.y0 < a.y1;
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

    // The projection of the root pass maps a DIP to `dpi_scale` pixels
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

using page_family = semantic_group_page_family;
using page_draw = semantic_group_page_source_draw;

std::uint32_t first_of(const page_draw& draw) noexcept {
    return draw.indexed ? draw.b : draw.d;
}

std::uint32_t count_of(const page_draw& draw) noexcept {
    return draw.indexed ? draw.a : draw.b;
}

// The bounds of the draws of the page that the GPU rasterizes, derived from the
// vertex stages of the two families the page holds, as the root pass runs them:
// its frame uniforms are create_uniforms' (replay_compiled_scenes), whose `mvp`
// and `view` are the identity.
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
//
// Any other draw (another pipeline, its own buffers, a bind group not the page's)
// has no bounds: it keeps its place against every draw.
class page_bounds final {
public:
    page_bounds(const progpu_native_engine& engine, const semantic_group_page& page, float dpi_scale) noexcept
        : engine_(engine), page_(page), dpi_scale_(dpi_scale) {}

    bool of(const page_draw& draw, pixel_bounds& out) const noexcept {
        const auto& state = draw.state;
        if (!(dpi_scale_ > 0.0F) || state.pipeline == 0U) {
            return false;
        }
        if (draw.family == page_family::indices) {
            // The opaque and solid-box programs share the general program's
            // vertex stage, so their draws have the same bounds.
            const bool analytic_program = state.pipeline == handle_of(engine_.analytic_pipeline) ||
                state.pipeline == handle_of(engine_.analytic_solid_box_pipeline) ||
                state.pipeline == handle_of(engine_.analytic_opaque_pipeline);
            if (!analytic_program ||
                state.bind_groups[0] != handle_of(page_.bind_group) ||
                state.vertex_buffer != handle_of(page_.vertex_buffer)) {
                return false;
            }
            return analytic(draw.b, draw.a, static_cast<std::int32_t>(draw.c), out);
        }
        if (draw.family == page_family::glyphs) {
            if (state.pipeline != handle_of(engine_.text_pipeline) ||
                state.bind_groups[0] != handle_of(page_.text_bind_group)) {
                return false;
            }
            return glyphs(draw.d, draw.b, out);
        }
        return false;
    }

private:
    bool analytic(std::uint32_t first, std::uint32_t count, std::int32_t base_vertex, pixel_bounds& out) const noexcept {
        if (count == 0U || first > page_.indices.size() || count > page_.indices.size() - first) {
            return false;
        }
        bounds_accumulator bounds;
        for (std::uint32_t index = first; index < first + count; ++index) {
            const std::int64_t vertex_index = static_cast<std::int64_t>(page_.indices[index]) + base_vertex;
            if (vertex_index < 0 || static_cast<std::uint64_t>(vertex_index) >= page_.vertices.size()) {
                return false;
            }
            const auto& vertex = page_.vertices[static_cast<std::size_t>(vertex_index)];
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
        return bounds.pixels(dpi_scale_, out);
    }

    bool glyphs(std::uint32_t first, std::uint32_t count, pixel_bounds& out) const noexcept {
        if (count == 0U || first > page_.glyphs.size() || count > page_.glyphs.size() - first) {
            return false;
        }
        bounds_accumulator bounds;
        for (std::uint32_t index = first; index < first + count; ++index) {
            const auto& glyph = page_.glyphs[index];
            const float scale = glyph.scale_bold_italic_flags[0];
            const float bold = glyph.scale_bold_italic_flags[1];
            const float italic = glyph.scale_bold_italic_flags[2];
            const float bear_x = glyph.bear_size[0] / dpi_scale_;
            const float bear_y = glyph.bear_size[1] / dpi_scale_;
            const float size_x = glyph.bear_size[2] / dpi_scale_;
            const float size_y = glyph.bear_size[3] / dpi_scale_;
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
        return bounds.pixels(dpi_scale_, out);
    }

    const progpu_native_engine& engine_;
    const semantic_group_page& page_;
    float dpi_scale_;
};

// The levels of the draws placed so far, by cells of the target: for each cell,
// the draws that touch it with their bounds, level and key.
class level_grid final {
public:
    level_grid(std::uint32_t width, std::uint32_t height)
        : columns_(cells(width)), rows_(cells(height)),
          highest_(static_cast<std::size_t>(columns_) * static_cast<std::size_t>(rows_), 0U),
          heads_(highest_.size(), -1) {}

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
        constexpr std::uint32_t search_limit = 256U;
        const auto range = cell_range(*bounds);
        for (std::int32_t row = range.y0; row <= range.y1; ++row) {
            for (std::int32_t column = range.x0; column <= range.x1; ++column) {
                const std::size_t cell = static_cast<std::size_t>(row) * columns_ + static_cast<std::size_t>(column);
                if (heads_[cell] < 0 || highest_[cell] + 1U <= level) {
                    continue;
                }
                std::uint32_t searched = 0U;
                for (std::int32_t entry = heads_[cell]; entry >= 0; entry = entries_[entry].next) {
                    const auto& value = entries_[static_cast<std::size_t>(entry)];
                    if (++searched > search_limit) {
                        // A crowded cell: as if every draw in it were touched.
                        level = std::max(level, highest_[cell] + 1U);
                        break;
                    }
                    if (overlaps(value.bounds, *bounds)) {
                        level = std::max(level, value.level + (value.key != key ? 1U : 0U));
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
        for (std::int32_t row = range.y0; row <= range.y1; ++row) {
            for (std::int32_t column = range.x0; column <= range.x1; ++column) {
                const std::size_t cell = static_cast<std::size_t>(row) * columns_ + static_cast<std::size_t>(column);
                highest_[cell] = std::max(highest_[cell], level);
                entries_.push_back({*bounds, level, key, heads_[cell]});
                heads_[cell] = static_cast<std::int32_t>(entries_.size() - 1U);
            }
        }
    }

private:
    static constexpr std::int32_t cell_size = 32;

    struct entry final {
        pixel_bounds bounds;
        std::uint32_t level;
        std::uint32_t key;
        std::int32_t next;
    };

    static std::int32_t cells(std::uint32_t extent) noexcept {
        return static_cast<std::int32_t>(std::clamp<std::uint32_t>(
            extent / static_cast<std::uint32_t>(cell_size) + 1U, 1U, 1024U));
    }

    // The cells of the bounds, those outside the target in its edge cells: two
    // bounds that overlap share a cell.
    pixel_bounds cell_range(const pixel_bounds& bounds) const noexcept {
        const auto cell_of = [](std::int32_t value, std::int32_t count) noexcept {
            const std::int32_t cell = value >= 0 ? value / cell_size : -1;
            return std::clamp(cell, 0, count - 1);
        };
        return {cell_of(bounds.x0, columns_), cell_of(bounds.y0, rows_), cell_of(bounds.x1 - 1, columns_),
            cell_of(bounds.y1 - 1, rows_)};
    }

    std::int32_t columns_;
    std::int32_t rows_;
    std::vector<std::uint32_t> highest_;
    std::vector<std::int32_t> heads_;
    std::vector<entry> entries_;
    bool placed_ = false;
    std::uint32_t highest_level_ = 0U;
    bool has_barrier_ = false;
    std::uint32_t barrier_level_ = 0U;
    std::uint32_t barrier_key_ = 0U;
};

std::uint64_t mix_word(std::uint64_t hash, std::uint64_t word) noexcept {
    hash ^= word;
    hash *= 1099511628211ULL;
    return hash ^ (hash >> 29U);
}

bool same_key(const page_draw& a, const page_draw& b) noexcept {
    const auto& x = a.state;
    const auto& y = b.state;
    return x.pipeline == y.pipeline && x.bind_groups == y.bind_groups && x.vertex_buffer == y.vertex_buffer &&
        x.vertex_size == y.vertex_size && x.index_buffer == y.index_buffer && x.index_size == y.index_size &&
        a.clip == b.clip && a.family == b.family && a.indexed == b.indexed &&
        (a.indexed ? a.c == b.c : a.a == b.a && a.c == b.c);
}

std::uint64_t key_hash(const page_draw& draw) noexcept {
    std::uint64_t hash = 14695981039346656037ULL;
    hash = mix_word(hash, draw.state.pipeline);
    for (const auto handle : draw.state.bind_groups) {
        hash = mix_word(hash, handle);
    }
    hash = mix_word(hash, draw.state.vertex_buffer);
    hash = mix_word(hash, draw.state.vertex_size);
    hash = mix_word(hash, draw.state.index_buffer);
    hash = mix_word(hash, draw.state.index_size);
    hash = mix_word(hash, static_cast<std::uint64_t>(draw.clip[0]) | (static_cast<std::uint64_t>(draw.clip[1]) << 32U));
    hash = mix_word(hash, static_cast<std::uint64_t>(draw.clip[2]) | (static_cast<std::uint64_t>(draw.clip[3]) << 32U));
    hash = mix_word(hash, static_cast<std::uint64_t>(draw.family) | (draw.indexed ? 0x100U : 0U));
    return mix_word(hash, draw.indexed ? draw.c : static_cast<std::uint64_t>(draw.a) | (static_cast<std::uint64_t>(draw.c) << 32U));
}

// Whether the draws that read page ranges read disjoint ranges of each family,
// in drawing order: the ranges can then be written in another order. A range no
// draw reads (glyph instances a compile leaves undrawn) is not written.
bool partitions(const semantic_group_page& page, const std::vector<page_draw>& draws) noexcept {
    std::uint64_t index_end = 0U;
    std::uint64_t glyph_end = 0U;
    for (const auto& draw : draws) {
        if (draw.family == page_family::none) {
            continue;
        }
        auto& end = draw.family == page_family::indices ? index_end : glyph_end;
        if (first_of(draw) < end) {
            return false;
        }
        end = static_cast<std::uint64_t>(first_of(draw)) + count_of(draw);
    }
    return index_end <= page.indices.size() && glyph_end <= page.glyphs.size();
}

// Appends the draws of the root pass over the page that one group's command
// lists write, with the page's handles in place of the group's and its first
// indices and instances moved to its place. What each draw needs is what its span
// set before it: a span's command list sets all the state its draws read, as it
// is also replayed alone and recorded into bundles that start empty. The keys are
// not set. Throws std::bad_alloc.
bool walk_group_draws(const semantic_group_page& page, const semantic_group_compiled& group,
    std::uint32_t group_index, std::vector<page_draw>& draws) {
    using progpu::native::span_commands::replay_state;
    const auto vertex_bytes = page.vertices.size() * sizeof(progpu::native::vector_vertex);
    const auto index_bytes = page.indices.size() * sizeof(std::uint32_t);
    const auto glyph_bytes = page.glyphs.size() * sizeof(gpu_glyph_instance);
    const auto& scene = group.scene;
    for (const auto& span : scene.render_bundle_spans) {
        struct visitor_type final {
            std::vector<page_draw>& draws;
            const semantic_group_page& page;
            // A copy: the draws written do not make the compiler read it again.
            const semantic_group_own_handles own;
            std::array<std::uint32_t, 4U> clip;
            std::uint32_t group;
            std::uint32_t index_base;
            std::uint32_t glyph_base;
            std::uint64_t vertex_bytes;
            std::uint64_t index_bytes;
            std::uint64_t glyph_bytes;
            std::uint32_t path_index_base;
            replay_state state{};
            bool page_indices = false;
            bool page_path_indices = false;
            bool page_glyphs = false;

            void set_pipeline(span_handle handle) {
                state.pipeline = handle;
            }
            void set_bind_group(std::uint32_t slot, span_handle handle) {
                if (handle == handle_of(own.analytic_bind_group)) {
                    handle = handle_of(page.bind_group);
                } else if (own.text_bind_group != nullptr &&
                    handle == handle_of(own.text_bind_group)) {
                    handle = handle_of(page.text_bind_group);
                }
                state.bind_groups[slot] = handle;
            }
            void set_vertex_buffer(span_handle handle, std::uint64_t size) {
                page_glyphs = own.text_vertex_buffer != nullptr && handle == handle_of(own.text_vertex_buffer);
                if (handle == handle_of(own.analytic_vertex_buffer) ||
                    (own.path_vertex_buffer != nullptr && handle == handle_of(own.path_vertex_buffer))) {
                    handle = handle_of(page.vertex_buffer);
                    size = vertex_bytes;
                } else if (page_glyphs) {
                    handle = handle_of(page.glyph_buffer);
                    size = glyph_bytes;
                }
                state.vertex_buffer = handle;
                state.vertex_size = size;
            }
            void set_index_buffer(span_handle handle, std::uint64_t size) {
                const bool analytic_indices = handle == handle_of(own.analytic_index_buffer);
                page_path_indices = !analytic_indices && own.path_index_buffer != nullptr &&
                    handle == handle_of(own.path_index_buffer);
                page_indices = analytic_indices || page_path_indices;
                if (page_indices) {
                    handle = handle_of(page.index_buffer);
                    size = index_bytes;
                }
                state.index_buffer = handle;
                state.index_size = size;
            }
            void draw(std::uint32_t vertex_count, std::uint32_t instance_count, std::uint32_t first_vertex,
                std::uint32_t first_instance) {
                page_draw value{};
                value.state = state;
                value.clip = clip;
                value.group = group;
                if (page_glyphs) {
                    first_instance += glyph_base;
                    value.family = page_family::glyphs;
                }
                value.a = vertex_count;
                value.b = instance_count;
                value.c = first_vertex;
                value.d = first_instance;
                draws.push_back(value);
            }
            void draw_indexed(std::uint32_t index_count, std::uint32_t first_index, std::int32_t base_vertex) {
                page_draw value{};
                value.state = state;
                value.clip = clip;
                value.group = group;
                value.indexed = true;
                if (page_indices) {
                    first_index += page_path_indices ? path_index_base : index_base;
                    value.family = page_family::indices;
                }
                value.a = index_count;
                value.b = first_index;
                value.c = static_cast<std::uint32_t>(base_vertex);
                draws.push_back(value);
            }
        };
        if (!progpu::native::span_commands::visit(scene.span_commands.data() + span.command_offset,
                span.command_count,
                visitor_type{draws, page, group.own, {span.clip_x, span.clip_y, span.clip_width, span.clip_height},
                    group_index, group.placement.index_base,
                    group.placement.glyph_base, vertex_bytes, index_bytes, glyph_bytes,
                    group.placement.index_base + group.placement.index_count})) {
            return false;
        }
    }
    return true;
}

// Whether two draws of the root pass over the page are the same draw: the same
// state, scissor and range.
bool same_draw(const page_draw& a, const page_draw& b) noexcept {
    const auto& x = a.state;
    const auto& y = b.state;
    return x.pipeline == y.pipeline && x.bind_groups == y.bind_groups && x.vertex_buffer == y.vertex_buffer &&
        x.vertex_size == y.vertex_size && x.index_buffer == y.index_buffer && x.index_size == y.index_size &&
        a.clip == b.clip && a.family == b.family && a.indexed == b.indexed && a.group == b.group && a.a == b.a &&
        a.b == b.b && a.c == b.c && a.d == b.d;
}

// Sets the keys of the draws: draws of one key may be one batch. A draw that
// reads no page range has one of its own. False when there are too many draws.
// Throws std::bad_alloc.
bool key_page_draws(std::vector<page_draw>& draws) {
    if (draws.size() >= std::numeric_limits<std::uint32_t>::max()) {
        return false;
    }
    {
        std::unordered_map<std::uint64_t, std::uint32_t> keys;
        std::vector<std::uint32_t> first_of_key;
        for (std::uint32_t index = 0U; index < draws.size(); ++index) {
            auto& draw = draws[index];
            const auto fresh = static_cast<std::uint32_t>(first_of_key.size());
            if (draw.family != page_family::none && index != 0U && draws[index - 1U].family == draw.family &&
                same_key(draws[index - 1U], draw)) {
                // Consecutive draws of one key, as in a tree of one family.
                draw.key = draws[index - 1U].key;
                continue;
            }
            if (draw.family != page_family::none) {
                const auto [found, added] = keys.try_emplace(key_hash(draw), fresh);
                if (!added && same_key(draws[first_of_key[found->second]], draw)) {
                    draw.key = found->second;
                    continue;
                }
            }
            draw.key = fresh;
            first_of_key.push_back(index);
        }
    }
    return true;
}

// The draws of the root pass over the page, as the groups' command lists write
// them, with the page's handles and their keys (`page.source_draws`). Throws
// std::bad_alloc.
bool walk_page_draws(semantic_group_page& page, std::span<semantic_group_compiled* const> groups) {
    auto& draws = page.source_draws;
    for (std::size_t group_index = 0U; group_index < groups.size(); ++group_index) {
        if (group_index >= std::numeric_limits<std::uint32_t>::max() ||
            !walk_group_draws(page, *groups[group_index], static_cast<std::uint32_t>(group_index), draws)) {
            return false;
        }
    }
    return key_page_draws(draws);
}

// Takes into `page.source_draws` the draws of the groups compiled again while
// the page kept its layout and handles (`compiled`, their indices in drawing
// order, ascending), read from their command lists; the other groups' draws are
// those kept with the page. Sets `same` when every such group adds the draws it
// added before: the batches and the root pass then depend on them only through
// their bounds, as after a move. Throws std::bad_alloc.
bool rewalk_page_draws(semantic_group_page& page, std::span<semantic_group_compiled* const> groups,
    const std::vector<std::uint32_t>& compiled, bool& same) {
    auto& draws = page.source_draws;
    same = true;
    std::vector<page_draw> fresh;
    std::vector<std::size_t> fresh_end;
    std::vector<std::pair<std::size_t, std::size_t>> kept;
    fresh_end.reserve(compiled.size());
    kept.reserve(compiled.size());
    for (const auto index : compiled) {
        const auto begin = std::lower_bound(draws.begin(), draws.end(), index,
            [](const page_draw& draw, std::uint32_t group) noexcept { return draw.group < group; });
        auto end = begin;
        while (end != draws.end() && end->group == index) {
            ++end;
        }
        const auto first = fresh.size();
        if (!walk_group_draws(page, *groups[index], index, fresh)) {
            return false;
        }
        fresh_end.push_back(fresh.size());
        kept.emplace_back(static_cast<std::size_t>(begin - draws.begin()), static_cast<std::size_t>(end - draws.begin()));
        if (same) {
            same = static_cast<std::size_t>(end - begin) == fresh.size() - first &&
                std::equal(begin, end, fresh.begin() + static_cast<std::ptrdiff_t>(first), same_draw);
        }
    }
    if (same) {
        return true;
    }
    // The kept draws between the compiled groups' and their fresh ones, in drawing
    // order; the keys are made again.
    std::vector<page_draw> spliced;
    spliced.reserve(draws.size() - kept.size() + fresh.size());
    std::size_t at = 0U;
    std::size_t fresh_at = 0U;
    for (std::size_t k = 0U; k < kept.size(); ++k) {
        spliced.insert(spliced.end(), draws.begin() + static_cast<std::ptrdiff_t>(at),
            draws.begin() + static_cast<std::ptrdiff_t>(kept[k].first));
        spliced.insert(spliced.end(), fresh.begin() + static_cast<std::ptrdiff_t>(fresh_at),
            fresh.begin() + static_cast<std::ptrdiff_t>(fresh_end[k]));
        at = kept[k].second;
        fresh_at = fresh_end[k];
    }
    spliced.insert(spliced.end(), draws.begin() + static_cast<std::ptrdiff_t>(at), draws.end());
    draws = std::move(spliced);
    return key_page_draws(draws);
}

// Makes the batches of `page.source_draws` and writes the root pass. Throws
// std::bad_alloc.
bool batch_page_draws(const progpu_native_engine& engine, semantic_group_page& page, std::uint32_t width,
    std::uint32_t height, float dpi_scale) {
    using progpu::native::span_commands::replay_state;
    const auto& draws = page.source_draws;
    std::vector<std::uint32_t> levels(draws.size(), 0U);
    std::vector<std::uint32_t> batches(draws.size(), 0U);
    // Levels and batches.
    std::uint32_t batch_count = 0U;
    std::vector<std::uint32_t> batch_level;
    const bool permutable = partitions(page, draws);
    bool reordered = false;
    // The bounds of each draw, kept with the levels when the grid made them.
    std::vector<std::array<std::int32_t, 4U>> draw_bounds;
    std::vector<std::uint8_t> draw_bounded;
    if (permutable) {
        const page_bounds bounds_of(engine, page, dpi_scale);
        std::unique_ptr<level_grid> grid;
        const auto bounds_at = [&](std::uint32_t index, pixel_bounds& bounds) {
            const bool bounded = bounds_of.of(draws[index], bounds);
            draw_bounds[index] = {bounds.x0, bounds.y0, bounds.x1, bounds.y1};
            draw_bounded[index] = bounded ? 1U : 0U;
            return bounded;
        };
        const auto place = [&](std::uint32_t index) {
            pixel_bounds bounds{};
            grid->add(bounds_at(index, bounds) ? &bounds : nullptr, levels[index], draws[index].key);
        };
        std::unordered_map<std::uint64_t, std::uint32_t> batch_of;
        for (std::uint32_t index = 0U; index < draws.size(); ++index) {
            const auto& draw = draws[index];
            if (grid == nullptr && (draw.key != draws.front().key || draw.family == page_family::none)) {
                // A second key: the draws before, all of the first key at level
                // zero, are placed with their bounds.
                grid = std::make_unique<level_grid>(width, height);
                draw_bounds.resize(draws.size());
                draw_bounded.resize(draws.size());
                for (std::uint32_t placed = 0U; placed < index; ++placed) {
                    place(placed);
                }
            }
            if (grid != nullptr) {
                pixel_bounds bounds{};
                const bool bounded = bounds_at(index, bounds);
                levels[index] = grid->level_of(bounded ? &bounds : nullptr, draw.key);
                grid->add(bounded ? &bounds : nullptr, levels[index], draw.key);
            }
            if (index != 0U && levels[index] == levels[index - 1U] && draw.key == draws[index - 1U].key &&
                draw.family != page_family::none) {
                batches[index] = batches[index - 1U];
                continue;
            }
            const auto [found, added] = batch_of.try_emplace(
                (static_cast<std::uint64_t>(levels[index]) << 32U) | draw.key, batch_count);
            if (added) {
                batch_level.push_back(levels[index]);
                ++batch_count;
            }
            batches[index] = found->second;
        }
    } else {
        // Drawing order: a draw that continues the one before with the same state
        // joins it.
        for (std::uint32_t index = 0U; index < draws.size(); ++index) {
            const auto& draw = draws[index];
            const bool joins = index != 0U && draw.family != page_family::none &&
                draws[index - 1U].key == draw.key &&
                first_of(draws[index - 1U]) + count_of(draws[index - 1U]) == first_of(draw);
            if (!joins) {
                batch_level.push_back(batch_count);
                ++batch_count;
            }
            levels[index] = batch_level.back();
            batches[index] = batch_count - 1U;
        }
    }

    // The batches by level, each first met first within its level; the draws of
    // each batch in drawing order.
    std::vector<std::uint32_t> batch_order(batch_count);
    for (std::uint32_t index = 0U; index < batch_count; ++index) {
        batch_order[index] = index;
    }
    std::stable_sort(batch_order.begin(), batch_order.end(),
        [&](std::uint32_t a, std::uint32_t b) { return batch_level[a] < batch_level[b]; });
    std::vector<std::uint32_t> batch_start(static_cast<std::size_t>(batch_count) + 1U, 0U);
    for (const auto batch : batches) {
        ++batch_start[batch + 1U];
    }
    {
        // Prefix sums in drawing order of the batches.
        std::vector<std::uint32_t> sizes(batch_start.begin() + 1, batch_start.end());
        std::uint32_t offset = 0U;
        for (const auto batch : batch_order) {
            batch_start[batch] = offset;
            offset += sizes[batch];
        }
    }
    std::vector<std::uint32_t> sequence(draws.size());
    {
        std::vector<std::uint32_t> cursor(batch_start.begin(), batch_start.end() - 1);
        for (std::uint32_t index = 0U; index < draws.size(); ++index) {
            sequence[cursor[batches[index]]++] = index;
        }
    }

    // The place of each draw's range in the GPU buffers, and the commands. What
    // sets the state already set is left out, and a run starts where the scissor
    // changes.
    std::vector<semantic_group_page_draw> map(draws.size());
    semantic_span_command_store commands;
    std::vector<semantic_group_page_run> runs;
    replay_state emitted{};
    std::uint32_t index_target = 0U;
    std::uint32_t glyph_target = 0U;
    bool permuted = false;
    std::size_t position = 0U;
    while (position < sequence.size()) {
        const auto& head = draws[sequence[position]];
        const std::uint32_t head_batch = batches[sequence[position]];
        std::uint32_t total = 0U;
        const std::uint32_t target = !permutable ? first_of(head)
            : head.family == page_family::glyphs ? glyph_target : index_target;
        do {
            const auto index = sequence[position];
            const auto& draw = draws[index];
            reordered = reordered || (position != 0U && index < sequence[position - 1U]);
            auto& entry = map[index];
            entry.group = draw.group;
            entry.family = static_cast<std::uint8_t>(draw.family);
            entry.source = first_of(draw);
            entry.count = count_of(draw);
            entry.target = first_of(draw);
            if (draw.family != page_family::none) {
                entry.target = target + total;
                permuted = permuted || entry.target != entry.source;
            }
            total += count_of(draw);
            ++position;
        } while (position < sequence.size() && batches[sequence[position]] == head_batch &&
            head.family != page_family::none);
        if (head.family == page_family::glyphs) {
            glyph_target += total;
        } else if (head.family == page_family::indices) {
            index_target += total;
        }

        if (runs.empty() || runs.back().clip != head.clip) {
            if (!runs.empty()) {
                runs.back().command_count = commands.size() - runs.back().command_offset;
            }
            semantic_group_page_run run{};
            run.clip = head.clip;
            run.command_offset = commands.size();
            runs.push_back(run);
        }
        const auto& state = head.state;
        if (state.pipeline != 0U && emitted.pipeline != state.pipeline) {
            emitted.pipeline = state.pipeline;
            commands.set_pipeline(state.pipeline);
        }
        for (std::uint32_t slot = 0U; slot < state.bind_groups.size(); ++slot) {
            if (state.bind_groups[slot] != 0U && emitted.bind_groups[slot] != state.bind_groups[slot]) {
                emitted.bind_groups[slot] = state.bind_groups[slot];
                commands.set_bind_group(slot, state.bind_groups[slot]);
            }
        }
        if (state.vertex_buffer != 0U &&
            (emitted.vertex_buffer != state.vertex_buffer || emitted.vertex_size != state.vertex_size)) {
            emitted.vertex_buffer = state.vertex_buffer;
            emitted.vertex_size = state.vertex_size;
            commands.set_vertex_buffer(state.vertex_buffer, state.vertex_size);
        }
        if (head.indexed && state.index_buffer != 0U &&
            (emitted.index_buffer != state.index_buffer || emitted.index_size != state.index_size)) {
            emitted.index_buffer = state.index_buffer;
            emitted.index_size = state.index_size;
            commands.set_index_buffer(state.index_buffer, state.index_size);
        }
        if (head.family == page_family::none) {
            if (head.indexed) {
                commands.draw_indexed(head.a, head.b, static_cast<std::int32_t>(head.c));
            } else {
                commands.draw(head.a, head.b, head.c, head.d);
            }
        } else if (head.indexed) {
            commands.draw_indexed(total, target, static_cast<std::int32_t>(head.c));
        } else {
            commands.draw(head.a, total, head.c, target);
        }
        ++runs.back().draw_calls;
    }
    if (!runs.empty()) {
        runs.back().command_count = commands.size() - runs.back().command_offset;
    }
    if (commands.failed()) {
        return false;
    }
    page.commands = std::move(commands);
    page.runs = std::move(runs);
    page.draw_map = std::move(map);
    page.permuted = permuted;
    page.reordered = reordered;
    if (reordered) {
        page.draw_levels = std::move(levels);
        page.draw_bounds = std::move(draw_bounds);
        page.draw_bounded = std::move(draw_bounded);
    } else {
        page.draw_levels.clear();
        page.draw_bounds.clear();
        page.draw_bounded.clear();
    }
    return true;
}

// Whether the levels of the root pass over the page are still those
// `batch_page_draws` would make after the groups `moved` lists (their indices in
// drawing order) moved. A draw's level depends only on the earlier draws it
// touches: the levels of the moved groups' draws, with their new bounds, and of
// the other draws that touch their old or new bounds are made again from the
// kept levels, and when each is the one kept, every level is, and so are the
// batches and the root pass. Only the moved groups' ranges are then written.
// Records the new bounds when the levels hold. Trees with draws without bounds
// make the root pass again.
bool levels_hold(const progpu_native_engine& engine, semantic_group_page& page,
    const std::vector<std::uint32_t>& moved, float dpi_scale) {
    const auto& draws = page.source_draws;
    if (!page.reordered || page.draw_levels.size() != draws.size() || page.draw_bounds.size() != draws.size() ||
        page.draw_bounded.size() != draws.size() || moved.empty()) {
        return false;
    }
    std::vector<std::uint8_t> moving(page.layout.size(), 0U);
    for (const auto group : moved) {
        if (group >= moving.size()) {
            return false;
        }
        moving[group] = 1U;
    }
    const auto stored = [&](std::uint32_t index) noexcept {
        const auto& value = page.draw_bounds[index];
        return pixel_bounds{value[0], value[1], value[2], value[3]};
    };
    // The moved draws with their old and new bounds.
    const page_bounds bounds_of(engine, page, dpi_scale);
    struct moved_draw final {
        std::uint32_t index;
        pixel_bounds before;
        pixel_bounds after;
    };
    std::vector<moved_draw> changed;
    for (std::uint32_t index = 0U; index < draws.size(); ++index) {
        if (page.draw_bounded[index] == 0U) {
            return false;
        }
        if (draws[index].group < moving.size() && moving[draws[index].group] != 0U) {
            pixel_bounds bounds{};
            if (!bounds_of.of(draws[index], bounds)) {
                return false;
            }
            changed.push_back({index, stored(index), bounds});
        }
    }
    // Each draw whose level may change is checked against every draw before it:
    // with more than a sixteenth of the draws moved, making the levels again
    // (`batch_page_draws`, which finds the draws a draw touches in a grid) costs less.
    if (changed.empty() || changed.size() * 16U > draws.size()) {
        return false;
    }
    std::vector<std::uint8_t> is_moved(draws.size(), 0U);
    for (const auto& value : changed) {
        is_moved[value.index] = 1U;
    }
    // The bounds a draw has now: the moved draws' new ones.
    std::vector<std::uint32_t> slot(draws.size(), 0U);
    for (std::uint32_t k = 0U; k < changed.size(); ++k) {
        slot[changed[k].index] = k;
    }
    const auto now = [&](std::uint32_t index) noexcept {
        return is_moved[index] != 0U ? changed[slot[index]].after : stored(index);
    };
    // The draws whose level may change: the moved ones, and those touching the old
    // or new bounds of one after it.
    std::vector<std::uint32_t> candidates;
    for (std::uint32_t index = 0U; index < draws.size(); ++index) {
        if (is_moved[index] != 0U) {
            candidates.push_back(index);
            continue;
        }
        const auto bounds = stored(index);
        for (const auto& value : changed) {
            if (value.index < index && (overlaps(bounds, value.before) || overlaps(bounds, value.after))) {
                candidates.push_back(index);
                break;
            }
        }
    }
    for (const auto index : candidates) {
        const auto bounds = now(index);
        std::uint32_t level = 0U;
        for (std::uint32_t other = 0U; other < index; ++other) {
            if (overlaps(now(other), bounds)) {
                level = std::max(level, page.draw_levels[other] + (draws[other].key != draws[index].key ? 1U : 0U));
            }
        }
        if (level != page.draw_levels[index]) {
            return false;
        }
    }
    for (const auto& value : changed) {
        page.draw_bounds[value.index] = {value.after.x0, value.after.y0, value.after.x1, value.after.y1};
    }
    return true;
}

// Writes the root pass over the page: each group's draws with its analytic and
// text bind groups, vertex, index and instance buffers replaced by the page's and
// its first indices and instances moved to its place, made into batches.
//
// Each draw gets a level: the lowest above every earlier draw of another key it
// touches a pixel of, and not below an earlier draw of its key it touches. Draws
// of one key and level are one batch, drawn in drawing order; the batches are
// drawn by level. Two draws that touch a common pixel are then drawn in drawing
// order, and draws that touch none commute, so the pixels are those of the draws
// in drawing order. Where groups do not overlap, each family of the tree is one
// draw; where they do, there are as many as the longest chain of overlapping
// draws of alternating families. The batches read the page's analytic indices
// and glyph instances in their order (`draw_map`): the GPU buffers of those hold
// that order when it is not the page's (`permuted`).
//
// The bounds (`page_bounds`) are looked at only once a draw of a second key
// comes: draws of one key are one batch in drawing order without them. A tree
// whose draws do not read each range of the page once keeps drawing order, with
// a draw that continues the one before with the same state joining it.
// `reordered` records whether the order relies on bounds: a move changes bounds,
// so the root pass is written again then. `walk` reads every group's command
// lists again; otherwise the draws are those kept with the page (the page's
// handles and ranges did not change), with those of the groups compiled again
// read anew (`rewalk_page_draws`), and only the levels are made again.
// Throws std::bad_alloc.
bool build_page_commands(const progpu_native_engine& engine, semantic_group_page& page,
    std::span<semantic_group_compiled* const> groups, std::uint32_t width, std::uint32_t height, float dpi_scale,
    bool walk) {
    auto& draws = page.source_draws;
    if (walk || draws.empty()) {
        draws.clear();
        if (!walk_page_draws(page, groups)) {
            draws.clear();
            return false;
        }
    }
    return batch_page_draws(engine, page, width, height, dpi_scale);
}

// Writes the analytic indices or glyph instances of the page into its GPU buffer.
// In the page's order, `whole` writes them all and otherwise the ranges of the
// groups `touched` lists with at least `rank` (1 moved, 2 compiled). In the
// order of the batches, each draw's range is copied to its place in `batched`
// when it is new there, or its group was touched, and those places are written.
template<typename Value>
std::uint64_t write_family(progpu_native_engine& engine, WGPUBuffer buffer, const std::vector<Value>& source,
    std::vector<Value>& batched, page_family family, const semantic_group_page& page,
    const std::vector<semantic_group_page_draw>& previous, bool was_permuted, bool whole,
    const std::vector<std::pair<std::uint32_t, std::uint8_t>>& touched, std::uint8_t rank,
    std::span<semantic_group_compiled* const> groups, std::vector<std::pair<std::uint32_t, std::uint32_t>>& ranges) {
    if (source.empty()) {
        return 0U;
    }
    if (!page.permuted) {
        if (whole || was_permuted) {
            return write_range(engine, buffer, source, 0U, source.size());
        }
        for (const auto& [index, kind] : touched) {
            if (kind < rank) {
                continue;
            }
            const auto& placement = groups[index]->placement;
            const std::uint32_t first = family == page_family::indices ? placement.index_base : placement.glyph_base;
            const std::uint32_t count = family == page_family::indices
                ? placement.index_count + placement.path_index_count
                : placement.glyph_count;
            if (count != 0U) {
                ranges.emplace_back(first, first + count);
            }
        }
        return write_ranges(engine, buffer, source, ranges);
    }
    const bool all = whole || !was_permuted || previous.size() != page.draw_map.size() ||
        batched.size() != source.size();
    batched.resize(source.size());
    ranges.clear();
    std::vector<std::uint8_t> touched_groups;
    if (!all && !touched.empty()) {
        touched_groups.assign(groups.size(), 0U);
        for (const auto& [index, kind] : touched) {
            touched_groups[index] = kind;
        }
    }
    const auto family_tag = static_cast<std::uint8_t>(family);
    for (std::size_t index = 0U; index < page.draw_map.size(); ++index) {
        const auto& entry = page.draw_map[index];
        if (entry.family != family_tag) {
            continue;
        }
        const bool dirty = all || (entry.group < touched_groups.size() && touched_groups[entry.group] != 0U) ||
            previous[index].family != entry.family || previous[index].source != entry.source ||
            previous[index].count != entry.count || previous[index].target != entry.target;
        if (!dirty) {
            continue;
        }
        std::copy_n(source.begin() + entry.source, entry.count, batched.begin() + entry.target);
        if (!all) {
            ranges.emplace_back(entry.target, entry.target + entry.count);
        }
    }
    if (all) {
        return write_range(engine, buffer, batched, 0U, batched.size());
    }
    return write_ranges(engine, buffer, batched, ranges);
}

} // namespace

// Places the analytic data of the groups of `tree.order` in the shared page of
// the tree, writes what changed and makes the root pass over it. A group whose
// compile and translation are those placed writes nothing; one that only moved
// writes its vertices; one compiled again writes its own ranges while the page
// keeps its layout. False, with the page no longer valid, when the tree cannot
// be drawn from a page: the root pass then draws each group from its own buffers.
// `visited`, when not null, lists (ascending) the only groups of `tree.order`
// the frame visited: a walk of the groups a delta names leaves the others with
// the compile and translation they had, so a page that keeps its layout looks
// into those only. Throws std::bad_alloc.
bool update_group_page(progpu_native_engine& engine, semantic_group_tree_compiled& tree,
    const progpu_native_scene_frame& frame, progpu_native_scene_frame_metrics& uploads,
    const std::vector<std::uint32_t>* visited) {
    auto& page = tree.page;
    const auto& order = tree.order;
    if (order.empty() || !engine.group_shared_page) {
        page.valid = false;
        return false;
    }
    // Only the groups compiled since they were placed are looked into: a placed
    // compile was eligible and keeps its sizes and commands.
    bool relayout = !page.valid || page.layout.size() != order.size();
    bool commands_changed = relayout;
    const bool subset = visited != nullptr && !relayout;
    const std::size_t looked = subset ? visited->size() : order.size();
    for (std::size_t at = 0U; at < looked; ++at) {
        const std::size_t index = subset ? (*visited)[at] : at;
        auto& group = *order[index];
        relayout = relayout || page.layout[index] != &group;
        auto& placement = group.placement;
        if (placement.serial == group.compile_serial) {
            continue;
        }
        if (!page_eligible(group)) {
            page.valid = false;
            return false;
        }
        relayout = relayout || placement.vertex_count != group.scene.vertices.size() ||
            placement.index_count != group.scene.indices.size() ||
            placement.path_vertex_count != group.scene.path_vertices.size() ||
            placement.path_index_count != group.scene.path_indices.size() ||
            placement.brush_count != group.scene.brush_cache.brushes.size() ||
            placement.stop_count != group.scene.brush_cache.gradient_stops.size() ||
            placement.glyph_count != group.scene.glyph_instances.size() ||
            placement.style_count != page_styles(group.scene);
    }
    commands_changed = commands_changed || relayout;
    if (relayout) {
        std::uint64_t vertex_total = 0U;
        std::uint64_t index_total = 0U;
        std::uint64_t brush_total = 0U;
        std::uint64_t stop_total = 0U;
        std::uint64_t glyph_total = 0U;
        std::uint64_t style_total = 0U;
        for (const auto* group : order) {
            vertex_total += group->scene.vertices.size() + group->scene.path_vertices.size();
            index_total += group->scene.indices.size() + group->scene.path_indices.size();
            brush_total += group->scene.brush_cache.brushes.size();
            stop_total += group->scene.brush_cache.gradient_stops.size();
            glyph_total += group->scene.glyph_instances.size();
            style_total += page_styles(group->scene);
        }
        constexpr std::uint64_t limit = std::numeric_limits<std::uint32_t>::max();
        // Brush and style indices are vertex floats: exact below 2^24.
        if (vertex_total > limit || index_total > limit || brush_total > (1U << 24U) || stop_total > limit ||
            glyph_total > limit || style_total > (1U << 24U)) {
            page.valid = false;
            return false;
        }
        page.vertices.resize(static_cast<std::size_t>(vertex_total));
        page.indices.resize(static_cast<std::size_t>(index_total));
        page.brushes.resize(static_cast<std::size_t>(brush_total));
        page.stops.resize(static_cast<std::size_t>(stop_total));
        page.glyphs.resize(static_cast<std::size_t>(glyph_total));
        page.styles.resize(static_cast<std::size_t>(style_total));
        page.layout.assign(order.begin(), order.end());
        std::uint32_t vertex_base = 0U;
        std::uint32_t index_base = 0U;
        std::uint32_t brush_base = 0U;
        std::uint32_t stop_base = 0U;
        std::uint32_t glyph_base = 0U;
        std::uint32_t style_base = 0U;
        for (auto* group : order) {
            auto& placement = group->placement;
            placement.serial = group->compile_serial;
            placement.translation_x = group->translation_x;
            placement.translation_y = group->translation_y;
            placement.vertex_base = vertex_base;
            placement.vertex_count = static_cast<std::uint32_t>(group->scene.vertices.size());
            placement.index_base = index_base;
            placement.index_count = static_cast<std::uint32_t>(group->scene.indices.size());
            placement.path_vertex_count = static_cast<std::uint32_t>(group->scene.path_vertices.size());
            placement.path_index_count = static_cast<std::uint32_t>(group->scene.path_indices.size());
            placement.brush_base = brush_base;
            placement.brush_count = static_cast<std::uint32_t>(group->scene.brush_cache.brushes.size());
            placement.stop_base = stop_base;
            placement.stop_count = static_cast<std::uint32_t>(group->scene.brush_cache.gradient_stops.size());
            placement.glyph_base = glyph_base;
            placement.glyph_count = static_cast<std::uint32_t>(group->scene.glyph_instances.size());
            placement.style_base = style_base;
            placement.style_count = static_cast<std::uint32_t>(page_styles(group->scene));
            glyph_base += placement.glyph_count;
            style_base += placement.style_count;
            vertex_base += placement.vertex_count + placement.path_vertex_count;
            index_base += placement.index_count + placement.path_index_count;
            brush_base += placement.brush_count;
            stop_base += placement.stop_count;
            fill_group(page, *group);
        }
    }
    bool remade_vertices = false;
    bool remade_indices = false;
    bool remade_brushes = false;
    bool remade_stops = false;
    bool remade_glyphs = false;
    bool remade_styles = false;
    if (!ensure_page_buffer(engine, page.vertex_buffer, page.vertex_capacity,
            page.vertices.size() * sizeof(progpu::native::vector_vertex), 256U, WGPUBufferUsage_Vertex,
            "ProGPU native group page vertices", remade_vertices) ||
        !ensure_page_buffer(engine, page.index_buffer, page.index_capacity, page.indices.size() * sizeof(std::uint32_t),
            256U, WGPUBufferUsage_Index, "ProGPU native group page indices", remade_indices) ||
        !ensure_page_buffer(engine, page.brush_buffer, page.brush_capacity,
            page.brushes.size() * sizeof(progpu_native_scene_brush), gpu_brush_size, WGPUBufferUsage_Storage,
            "ProGPU native group page brushes", remade_brushes) ||
        !ensure_page_buffer(engine, page.stop_buffer, page.stop_capacity,
            page.stops.size() * sizeof(progpu_native_scene_gradient_stop), sizeof(progpu_native_scene_gradient_stop),
            WGPUBufferUsage_Storage, "ProGPU native group page gradient stops", remade_stops) ||
        (!page.glyphs.empty() &&
            (!ensure_page_buffer(engine, page.glyph_buffer, page.glyph_capacity,
                 page.glyphs.size() * sizeof(gpu_glyph_instance), 256U, WGPUBufferUsage_Vertex,
                 "ProGPU native group page glyph instances", remade_glyphs) ||
                !ensure_page_buffer(engine, page.style_buffer, page.style_capacity,
                    page.styles.size() * sizeof(progpu_native_scene_text_style), 32U, WGPUBufferUsage_Storage,
                    "ProGPU native group page text styles", remade_styles)))) {
        page.valid = false;
        return false;
    }
    if (!page.glyphs.empty() && (remade_styles || page.text_bind_group == nullptr)) {
        WGPUBindGroup bind_group = create_text_uniform_bind_group_for_buffer(engine, page.style_buffer,
            page.style_capacity, "ProGPU native group page text bind group");
        if (bind_group == nullptr) {
            page.valid = false;
            return false;
        }
        if (page.text_bind_group != nullptr) {
            wgpuBindGroupRelease(page.text_bind_group);
        }
        page.text_bind_group = bind_group;
        commands_changed = true;
    }
    if (remade_brushes || remade_stops || page.bind_group == nullptr) {
        WGPUBindGroup bind_group = create_analytic_uniform_bind_group_for_buffer(engine,
            engine.analytic_uniform_buffer, page.brush_buffer, page.brush_capacity, page.stop_buffer,
            page.stop_capacity, "ProGPU native group page bind group");
        if (bind_group == nullptr) {
            page.valid = false;
            return false;
        }
        if (page.bind_group != nullptr) {
            wgpuBindGroupRelease(page.bind_group);
        }
        page.bind_group = bind_group;
        commands_changed = true;
    }
    commands_changed = commands_changed || remade_vertices || remade_indices || remade_glyphs;
    // The draws are read from every group again when the page's layout or
    // handles changed; otherwise only from the groups compiled again.
    const bool walk = commands_changed;
    // The groups compiled (2) or only moved (1) since they were placed take their
    // place in the page again.
    std::vector<std::pair<std::uint32_t, std::uint8_t>> touched;
    std::vector<std::uint32_t> recompiled;
    if (!relayout) {
        for (std::size_t at = 0U; at < looked; ++at) {
            const std::size_t index = subset ? (*visited)[at] : at;
            auto* group = order[index];
            auto& placement = group->placement;
            const bool compiled = placement.serial != group->compile_serial;
            const bool moved = placement.translation_x != group->translation_x ||
                placement.translation_y != group->translation_y;
            if (!compiled && !moved) {
                continue;
            }
            placement.serial = group->compile_serial;
            placement.translation_x = group->translation_x;
            placement.translation_y = group->translation_y;
            fill_group(page, *group);
            touched.emplace_back(static_cast<std::uint32_t>(index), compiled ? 2U : 1U);
            if (compiled) {
                recompiled.push_back(static_cast<std::uint32_t>(index));
            }
        }
    }
    // A group compiled again in a page that kept its layout and handles reads its
    // draws again; the others keep theirs. When each adds the draws it added
    // before, its new content changes only their bounds, as a move does.
    if (!walk && !recompiled.empty()) {
        bool same = false;
        if (!rewalk_page_draws(page, order, recompiled, same)) {
            page.source_draws.clear();
            page.valid = false;
            return false;
        }
        commands_changed = !same;
    }
    // Batches made by bounds hold while the groups keep their place, and after a
    // move or a compile that breaks no level (`levels_hold`).
    if (!commands_changed && page.reordered && !touched.empty()) {
        std::vector<std::uint32_t> moved;
        moved.reserve(touched.size());
        for (const auto& [index, kind] : touched) {
            moved.push_back(index);
        }
        commands_changed = !levels_hold(engine, page, moved, frame.dpi_scale);
    }
    const bool was_permuted = page.permuted;
    std::vector<semantic_group_page_draw> previous;
    if (commands_changed) {
        previous = std::move(page.draw_map);
        if (!build_page_commands(engine, page, order, frame.width, frame.height, frame.dpi_scale, walk)) {
            page.valid = false;
            return false;
        }
    }
    const auto& before = commands_changed ? previous : page.draw_map;
    // The vertices, brushes, stops and styles keep the page's order.
    if (relayout || remade_vertices) {
        uploads.vertex_upload_bytes += write_range(engine, page.vertex_buffer, page.vertices, 0U, page.vertices.size());
    }
    if (relayout || remade_brushes) {
        uploads.brush_upload_bytes += write_range(engine, page.brush_buffer, page.brushes, 0U, page.brushes.size());
    }
    if (relayout || remade_stops) {
        uploads.gradient_stop_upload_bytes += write_range(engine, page.stop_buffer, page.stops, 0U, page.stops.size());
    }
    if (!page.styles.empty() && (relayout || remade_styles)) {
        uploads.brush_upload_bytes += write_range(engine, page.style_buffer, page.styles, 0U, page.styles.size());
    }
    // The ranges of the groups touched, each buffer's written together where they
    // lie close (`write_ranges`).
    auto& ranges = page.write_ranges;
    const auto write_touched = [&](auto& buffer, const auto& values, bool remade, std::uint8_t rank,
                                   auto&& range) -> std::uint64_t {
        if (remade) {
            return 0U;
        }
        for (const auto& [index, kind] : touched) {
            if (kind < rank) {
                continue;
            }
            const auto [first, count] = range(order[index]->placement);
            if (count != 0U) {
                ranges.emplace_back(first, first + count);
            }
        }
        return write_ranges(engine, buffer, values, ranges);
    };
    uploads.vertex_upload_bytes += write_touched(page.vertex_buffer, page.vertices, remade_vertices, 1U,
        [](const semantic_group_placement& placement) {
            return std::pair{placement.vertex_base, placement.vertex_count + placement.path_vertex_count};
        });
    uploads.brush_upload_bytes += write_touched(page.brush_buffer, page.brushes, remade_brushes, 2U,
        [](const semantic_group_placement& placement) {
            return std::pair{placement.brush_base, placement.brush_count};
        });
    uploads.gradient_stop_upload_bytes += write_touched(page.stop_buffer, page.stops, remade_stops, 2U,
        [](const semantic_group_placement& placement) {
            return std::pair{placement.stop_base, placement.stop_count};
        });
    uploads.brush_upload_bytes += write_touched(page.style_buffer, page.styles, remade_styles, 2U,
        [](const semantic_group_placement& placement) {
            return std::pair{placement.style_base, placement.style_count};
        });
    // The indices and glyph instances in the order the batches draw them.
    uploads.index_upload_bytes += write_family(engine, page.index_buffer, page.indices, page.batched_indices,
        page_family::indices, page, before, was_permuted, relayout || remade_indices, touched, 2U, order, ranges);
    if (!page.glyphs.empty()) {
        uploads.vertex_upload_bytes += write_family(engine, page.glyph_buffer, page.glyphs, page.batched_glyphs,
            page_family::glyphs, page, before, was_permuted, relayout || remade_glyphs, touched, 1U, order, ranges);
    }
    page.valid = true;
    return true;
}

namespace {

// Makes the streams of `engine.group_prepare_items` on the worker threads: each
// item's group, with the transform its compile in the walk composes. The walk
// then takes each one in its own order (`compile_group`), so the compiles are
// those of a walk on one thread. Nothing is made when the pool cannot be had.
void prepare_ahead(progpu_native_engine& engine, std::uint64_t scene_id, std::uint64_t generation) noexcept {
    auto& items = engine.group_prepare_items;
    auto* pool = engine.group_worker_pool();
    try {
        if (pool == nullptr) {
            items.clear();
            return;
        }
        const std::uint64_t scope = engine.semantic_resource_scope;
        pool->run(
            items.size(),
            [&](std::size_t index) noexcept { return items[index].value->content.size() + 64U; },
            [&](std::size_t begin, std::size_t end) noexcept {
                for (std::size_t index = begin; index < end; ++index) {
                    const auto& item = items[index];
                    prepare_group(*item.value, item.transform, scene_id, generation, scope, item.record->identities,
                        item.record->prepared);
                }
            });
    } catch (...) {
    }
    items.clear();
}

} // namespace

progpu_native_status render_group_tree(
    progpu_native_engine* engine,
    const progpu_native_scene_frame& frame,
    std::uint64_t scene_id,
    std::uint64_t generation,
    bool tree_changed,
    progpu_native_scene_metrics* scene_metrics,
    progpu_native_scene_frame_metrics* metrics,
    bool& drawn) {
    namespace groups = progpu::native::groups;
    drawn = false;
    const auto found = engine->group_trees.find(scene_id);
    if (found == engine->group_trees.end()) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    auto& tree = found->second;
    // Frames with damage, a mapped presentation or captured CPU stages keep the
    // flattened path, which knows them. The changes of their deltas stay noted for
    // the next frame drawn from the groups.
    const bool has_flags = frame.struct_size >= offsetof(progpu_native_scene_frame, flags) + sizeof(frame.flags);
    if (has_flags && (frame.flags & ~static_cast<std::uint32_t>(PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET)) != 0U) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    // This frame takes what the deltas since the last one changed.
    struct changes_taken final {
        groups::tree& tree;
        ~changes_taken() {
            tree.clear_changes();
        }
    } taken{tree};
    const auto& changes = tree.changes();
    try {
        auto& compiled = engine->group_compiled[scene_id];
        compiled.groups_reencoded = 0U;
        compiled.groups_reused = 0U;
        compiled.groups_removed = 0U;
        compiled.groups_moved = 0U;
        compiled.group_upload_bytes = 0U;
        // A tree drawn from its groups as it was, which the deltas changed only in
        // contents and transforms, visits the groups they name: the groups whose
        // content changed and the subtrees of the transforms. The others keep their
        // compile, translation, place in the page and draws.
        const bool changed = tree_changed || !changes.empty();
        bool named = changed && compiled.checked && compiled.alone && compiled.current && !changes.structure &&
            compiled.width == frame.width && compiled.height == frame.height &&
            compiled.dpi_scale == frame.dpi_scale &&
            !(compiled.uses_glyph_atlas && (compiled.glyph_atlas_epoch != engine->glyph_atlas_cache.epoch() ||
                compiled.text_atlas_bind_group != engine->text_atlas_bind_group)) &&
            !(compiled.uses_path_atlas && (compiled.path_atlas_epoch != engine->path_atlas_cache.epoch() ||
                compiled.path_atlas_bind_group != engine->path_atlas_bind_group));
        // Whether each changed content can still be compiled on its own, as
        // `check_tree` finds it; one that cannot sends the tree to the whole check.
        for (std::size_t index = 0U; named && index < changes.contents.size(); ++index) {
            const auto id = changes.contents[index];
            const auto* value = tree.find(id);
            const auto record = compiled.groups.find(id);
            if (value == nullptr || value->content.empty() || record == compiled.groups.end()) {
                named = false;
                break;
            }
            if (record->second.alone_hash != value->content_hash) {
                record->second.alone = groups::compiled_alone(value->content);
                record->second.late = record->second.alone && groups::translates_late(value->content);
                record->second.alone_hash = value->content_hash;
            }
            named = record->second.alone;
        }
        // Until the walk of the named groups is done, the tree is not current: a
        // frame that stops before it leaves the next one the whole walk.
        if (named) {
            compiled.current = false;
        }
        std::uint64_t changed_bytes = 0U;
        if ((changed && !named) || !compiled.checked) {
            compiled.alone = check_tree(*engine, tree, compiled, ++engine->group_frame_clock, changed_bytes);
            compiled.checked = true;
            compiled.current = false;
            if (!compiled.alone) {
                // The flattened path draws this tree: what was compiled per group goes.
                for (auto& entry : compiled.groups) {
                    engine->release_compiled_scene(entry.second.scene);
                    entry.second.content_hash = 0U;
                }
                progpu_native_engine::release_group_root_pass(compiled);
                compiled.order.clear();
                compiled.order_serials.clear();
            }
        }
        if (!compiled.alone) {
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }
        if (!valid_frame(frame)) {
            return engine->fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                "The semantic scene frame descriptor is invalid.");
        }
        if (metrics != nullptr && metrics->struct_size >= offsetof(progpu_native_scene_frame_metrics,
                brush_upload_bytes)) {
            const std::uint32_t struct_size = metrics->struct_size;
            std::memset(metrics, 0, std::min<std::size_t>(struct_size, sizeof(progpu_native_scene_frame_metrics)));
            metrics->struct_size = struct_size;
        }
        // What the compiles of this frame wrote and read.
        progpu_native_scene_frame_metrics uploads{};
        // Sends the tree to the flattened path until it changes: what was compiled
        // this frame is abandoned with its encoder.
        const auto to_flattened = [&]() noexcept {
            discard_scene_encoder(*engine);
            for (auto& entry : compiled.groups) {
                engine->release_compiled_scene(entry.second.scene);
                entry.second.content_hash = 0U;
            }
            progpu_native_engine::release_group_root_pass(compiled);
            compiled.order.clear();
            compiled.order_serials.clear();
            compiled.current = false;
            compiled.alone = false;
        };
        // Compiles a group whose content, transform, target or atlas changed since
        // its last compile, or writes the slot of one whose late translation alone
        // moved.
        const auto visit_group = [&](const groups::group& value, const progpu_native_affine_2d& transform,
                                     semantic_group_compiled& record,
                                     bool& atlases_current) -> progpu_native_status {
            // A group that takes its translation late is compiled with the linear
            // part of its transform only.
            const auto composed = record.late
                ? progpu_native_affine_2d{transform.m11, transform.m12, transform.m21, transform.m22, 0.0F, 0.0F}
                : transform;
            if (record.content_hash != value.content_hash || !same_transform(record.transform, composed) ||
                record.width != frame.width || record.height != frame.height || record.dpi_scale != frame.dpi_scale ||
                (!atlases_current && atlas_changed(*engine, record))) {
                progpu_native_scene_frame_metrics compile_metrics{};
                compile_metrics.struct_size = sizeof(compile_metrics);
                const auto status = compile_group(engine, frame, scene_id, generation, value, composed, record.late,
                    transform.m31, transform.m32, record, &compile_metrics);
                atlases_current = atlases_of_tree(*engine, compiled);
                if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                    discard_scene_encoder(*engine);
                    compiled.order.clear();
                    compiled.order_serials.clear();
                    compiled.page.valid = false;
                    compiled.current = false;
                    return status;
                }
                ++compiled.groups_reencoded;
                compiled.group_upload_bytes += upload_bytes(compile_metrics);
                uploads.vertex_upload_bytes += compile_metrics.vertex_upload_bytes;
                uploads.index_upload_bytes += compile_metrics.index_upload_bytes;
                uploads.texture_upload_bytes += compile_metrics.texture_upload_bytes;
                uploads.uniform_upload_bytes += compile_metrics.uniform_upload_bytes;
                uploads.brush_upload_bytes += compile_metrics.brush_upload_bytes;
                uploads.gradient_stop_upload_bytes += compile_metrics.gradient_stop_upload_bytes;
                uploads.command_count += compile_metrics.command_count;
                uploads.coverage_staging_bytes += compile_metrics.coverage_staging_bytes;
            } else {
                if (record.late && (record.translation_x != transform.m31 || record.translation_y != transform.m32)) {
                    // Only the translation moved: the slot is written, nothing is encoded.
                    const float translation[2]{transform.m31, transform.m32};
                    wgpuQueueWriteBuffer(engine->queue, record.scene.transform_uniform_buffer, slot_translation_offset,
                        translation, sizeof(translation));
                    record.scene.transform_slot_key[3] = std::bit_cast<std::uint32_t>(transform.m31);
                    record.scene.transform_slot_key[4] = std::bit_cast<std::uint32_t>(transform.m32);
                    record.translation_x = transform.m31;
                    record.translation_y = transform.m32;
                    uploads.uniform_upload_bytes += sizeof(translation);
                    compiled.group_upload_bytes += sizeof(translation);
                    ++compiled.groups_moved;
                }
                ++compiled.groups_reused;
            }
            return PROGPU_NATIVE_STATUS_SUCCESS;
        };
        // The groups the walk will compile, with the transform it composes for
        // each, for `prepare_ahead` (step 18): those whose content, transform or
        // target changed. A group a compile of the walk sends back to its atlas
        // is not foreseen; its stream is made in the walk.
        auto& ahead = engine->group_prepare_items;
        std::uint64_t ahead_bytes = 0U;
        const bool parallel = engine->group_compile_threads > 1U;
        const auto plan_group = [&](const groups::group& value, const progpu_native_affine_2d& transform,
                                    semantic_group_compiled& record) {
            const auto composed = record.late
                ? progpu_native_affine_2d{transform.m11, transform.m12, transform.m21, transform.m22, 0.0F, 0.0F}
                : transform;
            if (record.content_hash != value.content_hash || !same_transform(record.transform, composed) ||
                record.width != frame.width || record.height != frame.height || record.dpi_scale != frame.dpi_scale) {
                try {
                    ahead.push_back({&record, &value, composed});
                    ahead_bytes += value.content.size();
                } catch (const std::bad_alloc&) {
                    // Without memory for the plan, the walk makes every stream.
                    ahead.clear();
                    ahead_bytes = 0U;
                }
            }
        };
        // The walk of the groups a delta names (`named`): each group whose content
        // changed, and each subtree whose transform changed, once. The order of the
        // groups and their places in it are those of the last whole walk. A compile
        // that starts a new epoch of an atlas or replaces its texture leaves the
        // walk to the whole tree, which compiles again the groups naming the old one.
        std::vector<std::uint32_t> visited;
        bool walked = false;
        if (named) {
            const std::uint64_t epoch_before = engine->glyph_atlas_cache.epoch();
            const WGPUBindGroup atlas_before = engine->text_atlas_bind_group;
            const std::uint64_t path_epoch_before = engine->path_atlas_cache.epoch();
            const WGPUBindGroup path_atlas_before = engine->path_atlas_bind_group;
            bool atlases_current = atlases_of_tree(*engine, compiled);
            bool uses_glyph_atlas = compiled.uses_glyph_atlas;
            bool uses_path_atlas = compiled.uses_path_atlas;
            std::vector<std::uint64_t> moved(changes.transforms.begin(), changes.transforms.end());
            std::sort(moved.begin(), moved.end());
            moved.erase(std::unique(moved.begin(), moved.end()), moved.end());
            std::vector<std::uint64_t> replaced(changes.contents.begin(), changes.contents.end());
            std::sort(replaced.begin(), replaced.end());
            replaced.erase(std::unique(replaced.begin(), replaced.end()), replaced.end());
            struct pending_group final {
                std::uint64_t id;
                progpu_native_affine_2d transform;
            };
            std::vector<pending_group> pending;
            std::vector<std::uint64_t> chain;
            bool whole_tree = false;
            // Visits a group, and its subtree when `subtree`, unless an ancestor's
            // transform changed: the walk of that subtree visits it. `planning`
            // only notes the groups the walk will compile (`plan_group`).
            const auto visit_named = [&](std::uint64_t id, bool subtree, bool planning) -> progpu_native_status {
                chain.clear();
                const auto* value = tree.find(id);
                if (value == nullptr) {
                    whole_tree = true;
                    return PROGPU_NATIVE_STATUS_SUCCESS;
                }
                for (auto parent = value->parent; parent != groups::root_id;) {
                    if (std::binary_search(moved.begin(), moved.end(), parent)) {
                        return PROGPU_NATIVE_STATUS_SUCCESS;
                    }
                    const auto* ancestor = tree.find(parent);
                    if (ancestor == nullptr) {
                        whole_tree = true;
                        return PROGPU_NATIVE_STATUS_SUCCESS;
                    }
                    chain.push_back(parent);
                    parent = ancestor->parent;
                }
                // The full transform of its parent: the ancestors' composed from the root.
                progpu_native_affine_2d parent_transform{1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
                for (auto ancestor = chain.rbegin(); ancestor != chain.rend(); ++ancestor) {
                    parent_transform = groups::flatten_detail::compose(tree.find(*ancestor)->properties.transform,
                        parent_transform);
                }
                pending.clear();
                pending.push_back({id, parent_transform});
                while (!pending.empty()) {
                    const auto next = pending.back();
                    pending.pop_back();
                    const auto& group = *tree.find(next.id);
                    const auto transform = groups::flatten_detail::compose(group.properties.transform, next.transform);
                    if (!group.content.empty()) {
                        const auto found_record = compiled.groups.find(next.id);
                        if (found_record == compiled.groups.end() ||
                            found_record->second.order_index >= compiled.order.size() ||
                            compiled.order[found_record->second.order_index] != &found_record->second) {
                            whole_tree = true;
                            return PROGPU_NATIVE_STATUS_SUCCESS;
                        }
                        auto& record = found_record->second;
                        if (planning) {
                            plan_group(group, transform, record);
                        } else {
                            const auto status = visit_group(group, transform, record, atlases_current);
                            if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                                return status;
                            }
                            uses_glyph_atlas = uses_glyph_atlas || record.uses_glyph_atlas;
                            uses_path_atlas = uses_path_atlas || record.uses_path_atlas;
                            compiled.order_serials[record.order_index] = record.compile_serial;
                            visited.push_back(record.order_index);
                        }
                    }
                    if (subtree) {
                        for (auto child = group.children.rbegin(); child != group.children.rend(); ++child) {
                            pending.push_back({*child, transform});
                        }
                    }
                }
                return PROGPU_NATIVE_STATUS_SUCCESS;
            };
            // The named groups, first planned when there are enough of them for
            // the worker threads, then walked.
            const bool plan = parallel && moved.size() + replaced.size() >= 2U;
            for (std::uint32_t pass = plan ? 0U : 1U; pass < 2U; ++pass) {
                const bool planning = pass == 0U;
                for (std::size_t index = 0U; !whole_tree && index < moved.size(); ++index) {
                    const auto status = visit_named(moved[index], true, planning);
                    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return status;
                    }
                }
                for (std::size_t index = 0U; !whole_tree && index < replaced.size(); ++index) {
                    if (std::binary_search(moved.begin(), moved.end(), replaced[index])) {
                        continue;
                    }
                    const auto status = visit_named(replaced[index], false, planning);
                    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return status;
                    }
                }
                if (planning) {
                    if (!whole_tree && ahead_bytes >= progpu_native_engine::group_parallel_bytes) {
                        prepare_ahead(*engine, scene_id, generation);
                    }
                    ahead.clear();
                    ahead_bytes = 0U;
                    whole_tree = false;
                }
            }
            if (!whole_tree && engine->glyph_atlas_cache.epoch() == epoch_before &&
                engine->text_atlas_bind_group == atlas_before && engine->path_atlas_cache.epoch() == path_epoch_before &&
                engine->path_atlas_bind_group == path_atlas_before) {
                // The atlases every group names: the tree's, as no compile changed them,
                // and the engine's for the groups that start to use one.
                compiled.uses_glyph_atlas = uses_glyph_atlas;
                compiled.glyph_atlas_epoch = engine->glyph_atlas_cache.epoch();
                compiled.text_atlas_bind_group = engine->text_atlas_bind_group;
                compiled.uses_path_atlas = uses_path_atlas;
                compiled.path_atlas_epoch = engine->path_atlas_cache.epoch();
                compiled.path_atlas_bind_group = engine->path_atlas_bind_group;
                std::sort(visited.begin(), visited.end());
                visited.erase(std::unique(visited.begin(), visited.end()), visited.end());
                compiled.groups_reused = static_cast<std::uint32_t>(compiled.order.size()) - compiled.groups_reencoded;
                walked = true;
            }
        }
        const bool whole = !walked &&
            (!compiled.current || compiled.width != frame.width || compiled.height != frame.height ||
            compiled.dpi_scale != frame.dpi_scale ||
            (compiled.uses_glyph_atlas && (compiled.glyph_atlas_epoch != engine->glyph_atlas_cache.epoch() ||
                compiled.text_atlas_bind_group != engine->text_atlas_bind_group)) ||
            (compiled.uses_path_atlas && (compiled.path_atlas_epoch != engine->path_atlas_cache.epoch() ||
                compiled.path_atlas_bind_group != engine->path_atlas_bind_group)));
        if (whole) {
          // A walk that compiles groups of enough content plans them first, for
          // the worker threads: every group, when the target changed, else those
          // whose content `check_tree` found changed.
          if (parallel &&
              (changed_bytes >= progpu_native_engine::group_parallel_bytes || compiled.width != frame.width ||
                  compiled.height != frame.height || compiled.dpi_scale != frame.dpi_scale)) {
            struct planned_group final {
                std::uint64_t id;
                progpu_native_affine_2d transform;
            };
            std::vector<planned_group> pending{{groups::root_id, {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F}}};
            while (!pending.empty()) {
                const auto next = pending.back();
                pending.pop_back();
                const auto& value = *tree.find(next.id);
                const auto transform = next.id == groups::root_id
                    ? next.transform
                    : groups::flatten_detail::compose(value.properties.transform, next.transform);
                if (!value.content.empty()) {
                    plan_group(value, transform, compiled.groups.at(next.id));
                }
                for (auto child = value.children.rbegin(); child != value.children.rend(); ++child) {
                    pending.push_back({*child, transform});
                }
            }
            if (ahead_bytes >= progpu_native_engine::group_parallel_bytes) {
                prepare_ahead(*engine, scene_id, generation);
            }
            ahead.clear();
          }
          // A compile that starts a new epoch of the glyph or path atlas (it was
          // full) or replaces its texture leaves the groups compiled before it in
          // the frame that use it naming the old one: a second walk compiles them
          // again, and their glyphs and paths are placed anew. Glyphs or paths that
          // do not fit their atlas together even then send the tree to the
          // flattened path.
          for (std::uint32_t walk = 0U;; ++walk) {
            // The atlas as the walk starts: a group the walk reuses was current then.
            const std::uint64_t epoch_before = engine->glyph_atlas_cache.epoch();
            const WGPUBindGroup atlas_before = engine->text_atlas_bind_group;
            const std::uint64_t path_epoch_before = engine->path_atlas_cache.epoch();
            const WGPUBindGroup path_atlas_before = engine->path_atlas_bind_group;
            bool uses_glyph_atlas = false;
            bool uses_path_atlas = false;
            compiled.current = false;
            compiled.groups_reused = 0U;
            compiled.order.clear();
            compiled.order_serials.clear();
            compiled.order.reserve(compiled.groups.size());
            compiled.order_serials.reserve(compiled.groups.size());
            // The groups in drawing order: a group's content, then its children.
            struct pending_group final {
                std::uint64_t id;
                progpu_native_affine_2d transform;
            };
            std::vector<pending_group> pending{{groups::root_id, {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F}}};
            // Whether the atlases are those of the tree's last walk: only a compile
            // changes them, so this is looked at again after each one, not per group.
            bool atlases_current = atlases_of_tree(*engine, compiled);
            while (!pending.empty()) {
                const auto next = pending.back();
                pending.pop_back();
                const auto& value = *tree.find(next.id);
                const auto transform = next.id == groups::root_id
                    ? next.transform
                    : groups::flatten_detail::compose(value.properties.transform, next.transform);
                if (!value.content.empty()) {
                    auto& record = compiled.groups.at(next.id);
                    const auto status = visit_group(value, transform, record, atlases_current);
                    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return status;
                    }
                    uses_glyph_atlas = uses_glyph_atlas || record.uses_glyph_atlas;
                    uses_path_atlas = uses_path_atlas || record.uses_path_atlas;
                    const auto order_index = static_cast<std::uint32_t>(compiled.order.size());
                    if (record.order_index != order_index) {
                        record.order_index = order_index;
                    }
                    compiled.order.push_back(&record);
                    compiled.order_serials.push_back(record.compile_serial);
                }
                for (auto child = value.children.rbegin(); child != value.children.rend(); ++child) {
                    pending.push_back({*child, transform});
                }
            }
            // Only a walk during which the atlas changed can leave a group naming the
            // old one: the groups are looked into then only.
            bool changed = false;
            if ((uses_glyph_atlas && (engine->glyph_atlas_cache.epoch() != epoch_before ||
                                         engine->text_atlas_bind_group != atlas_before)) ||
                (uses_path_atlas && (engine->path_atlas_cache.epoch() != path_epoch_before ||
                                        engine->path_atlas_bind_group != path_atlas_before))) {
                for (const auto* group : compiled.order) {
                    changed = changed || atlas_changed(*engine, *group);
                }
            }
            if (!changed) {
                // The atlases every group now names. A walk that leaves a group
                // naming an older one keeps the older record, so that the second
                // walk looks into the groups.
                compiled.uses_glyph_atlas = uses_glyph_atlas;
                compiled.glyph_atlas_epoch = engine->glyph_atlas_cache.epoch();
                compiled.text_atlas_bind_group = engine->text_atlas_bind_group;
                compiled.uses_path_atlas = uses_path_atlas;
                compiled.path_atlas_epoch = engine->path_atlas_cache.epoch();
                compiled.path_atlas_bind_group = engine->path_atlas_bind_group;
                break;
            }
            if (walk != 0U) {
                // The glyphs or paths of the tree do not fit their atlas together.
                to_flattened();
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
          }
        }
        if (walked || whole) {
            // The shared page takes what this walk compiled and moved.
            const auto page_bytes = upload_bytes(uploads);
            if (update_group_page(*engine, compiled, frame, uploads, walked ? &visited : nullptr)) {
                progpu_native_engine::release_group_root_chunks(compiled);
            } else if (std::any_of(compiled.order.begin(), compiled.order.end(),
                           [](const semantic_group_compiled* group) {
                               return group->scene.late_translation && !group->scene.glyph_instances.empty();
                           })) {
                // Glyph runs take a late translation in the page only.
                to_flattened();
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
            compiled.group_upload_bytes += upload_bytes(uploads) - page_bytes;
            compiled.current = true;
            compiled.width = frame.width;
            compiled.height = frame.height;
            compiled.dpi_scale = frame.dpi_scale;
        } else {
            compiled.groups_reused = static_cast<std::uint32_t>(compiled.order.size());
        }
        const auto status = replay_compiled_scenes(engine, frame, compiled, metrics);
        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return status;
        }
        if (metrics != nullptr && metrics->struct_size >= offsetof(progpu_native_scene_frame_metrics,
                brush_upload_bytes)) {
            metrics->command_count = uploads.command_count;
            metrics->vertex_upload_bytes = uploads.vertex_upload_bytes;
            metrics->index_upload_bytes = uploads.index_upload_bytes;
            metrics->texture_upload_bytes = uploads.texture_upload_bytes;
            metrics->uniform_upload_bytes += uploads.uniform_upload_bytes;
            metrics->coverage_staging_bytes = uploads.coverage_staging_bytes;
            if (metrics->struct_size >= offsetof(progpu_native_scene_frame_metrics, gradient_stop_upload_bytes) +
                    sizeof(std::uint64_t)) {
                metrics->brush_upload_bytes = uploads.brush_upload_bytes;
                metrics->gradient_stop_upload_bytes = uploads.gradient_stop_upload_bytes;
            }
        }
        if (scene_metrics != nullptr && scene_metrics->struct_size >= sizeof(progpu_native_scene_metrics)) {
            const std::uint32_t struct_size = scene_metrics->struct_size;
            *scene_metrics = {};
            scene_metrics->struct_size = struct_size;
            if (compiled.groups_reencoded == 0U) {
                scene_metrics->flags |= PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED;
            }
        }
        drawn = true;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    } catch (const std::bad_alloc&) {
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY, "The groups of a tree could not be compiled.");
    }
}

} // namespace progpu::native::execution
