#include "progpu_native_frame_execution_common.hpp"
#include "progpu_native_glyph_coverage_frame.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <span>
#include <cmath>
#include <vector>
#include <cstddef>
#include <cstring>
#include <new>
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
// group's translation as their late transform. Creates the slot the first time.
bool write_transform_slot(progpu_native_engine& engine, semantic_compiled_scene& scene,
    const progpu_native_scene_frame& frame, float translation_x, float translation_y,
    std::uint64_t& upload_bytes) noexcept {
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
    return true;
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
    try {
        group.stream = progpu::native::groups::group_stream(value, transform, scene_id, generation, group.identities);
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

// Abandons the open scene encoder, with the raster work it holds for the atlas:
// the tiles that work was to write are forgotten.
void discard_scene_encoder(progpu_native_engine& engine) noexcept {
    if (engine.semantic_encoder != nullptr) {
        wgpuCommandEncoderRelease(engine.semantic_encoder);
        engine.semantic_encoder = nullptr;
    }
    engine.glyph_atlas_cache.clear();
    engine.glyph_raster_cache_valid = false;
}

bool same_transform(const progpu_native_affine_2d& a, const progpu_native_affine_2d& b) noexcept {
    return a.m11 == b.m11 && a.m12 == b.m12 && a.m21 == b.m21 && a.m22 == b.m22 && a.m31 == b.m31 &&
        a.m32 == b.m32;
}

// Whether every group of the tree can be drawn from a compiled scene of its own.
// Keeps a record for each group with content, and releases the records of the
// groups no longer in the tree. May throw std::bad_alloc.
bool check_tree(progpu_native_engine& engine, const progpu::native::groups::tree& tree,
    semantic_group_tree_compiled& compiled, std::uint64_t clock) {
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
    const auto& analytic = scene.analytic_cache;
    if (scene.render_bundle_spans.empty() || !analytic.cache_valid) {
        return scene.vertices.empty() && scene.indices.empty();
    }
    return analytic.vertex_bytes == scene.vertices.size() * sizeof(progpu::native::vector_vertex) &&
        analytic.index_bytes == scene.indices.size() * sizeof(std::uint32_t) &&
        scene.vertices.size() <= std::numeric_limits<std::uint32_t>::max() &&
        scene.indices.size() <= std::numeric_limits<std::uint32_t>::max();
}

// What a group adds to the root pass over the page, as a hash of its spans'
// clips and command lists with its own analytic bind group and buffers taken out:
// a compile with the same signature leaves the page's commands as they are.
std::uint64_t command_signature(const semantic_group_compiled& group) noexcept {
    const auto& scene = group.scene;
    const std::array<span_handle, 5U> own{handle_of(scene.analytic_uniform_bind_group),
        handle_of(scene.analytic_cache.vertex_buffer), handle_of(scene.analytic_cache.index_buffer),
        handle_of(scene.text_uniform_bind_group), handle_of(scene.text_vertex_buffer)};
    std::uint64_t hash = 14695981039346656037ULL;
    const auto add = [&](std::uint64_t word) noexcept {
        hash ^= word;
        hash *= 1099511628211ULL;
        hash ^= hash >> 29U;
    };
    for (const auto& span : scene.render_bundle_spans) {
        add(span.clip_x);
        add(span.clip_y);
        add(span.clip_width);
        add(span.clip_height);
        add(span.command_count);
        const auto* words = scene.span_commands.data() + span.command_offset;
        for (std::size_t index = 0U; index < span.command_count; ++index) {
            const auto word = words[index];
            std::uint64_t token = word;
            for (std::size_t own_index = 0U; own_index < own.size(); ++own_index) {
                if (own[own_index] != 0U && word == own[own_index]) {
                    token = own_index + 1U;
                }
            }
            add(token);
        }
    }
    return hash;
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

// Writes the root pass over the page: each group's command lists with its
// analytic bind group, vertex and index buffers replaced by the page's and its
// first indices moved to its place. What sets the state already set is left
// out, and an indexed draw that continues the one before with the same state
// joins it. Throws std::bad_alloc.
bool build_page_commands(semantic_group_page& page, std::span<semantic_group_compiled* const> groups) {
    struct op final {
        std::uint64_t code = 0U;
        std::uint64_t first = 0U;
        std::uint64_t second = 0U;
    };
    std::vector<op> ops;
    std::vector<semantic_group_page_run> runs;
    progpu::native::span_commands::replay_state state{};
    bool joinable = false;
    bool joinable_instances = false;
    const auto vertex_bytes = page.vertices.size() * sizeof(progpu::native::vector_vertex);
    const auto index_bytes = page.indices.size() * sizeof(std::uint32_t);
    const auto glyph_bytes = page.glyphs.size() * sizeof(gpu_glyph_instance);
    for (const auto* group : groups) {
        const auto& scene = group->scene;
        const span_handle own_bind_group = handle_of(scene.analytic_uniform_bind_group);
        const span_handle own_vertices = handle_of(scene.analytic_cache.vertex_buffer);
        const span_handle own_indices = handle_of(scene.analytic_cache.index_buffer);
        const span_handle own_text_bind_group = handle_of(scene.text_uniform_bind_group);
        const span_handle own_glyphs = handle_of(scene.text_vertex_buffer);
        const std::uint32_t index_base = group->placement.index_base;
        const std::uint32_t glyph_base = group->placement.glyph_base;
        bool page_indices = false;
        bool page_glyphs = false;
        for (const auto& span : scene.render_bundle_spans) {
            const std::array<std::uint32_t, 4U> clip{span.clip_x, span.clip_y, span.clip_width, span.clip_height};
            if (runs.empty() || runs.back().clip != clip) {
                semantic_group_page_run run{};
                run.clip = clip;
                run.command_offset = ops.size();
                runs.push_back(run);
                joinable = false;
                joinable_instances = false;
            }
            struct visitor_type final {
                std::vector<op>& ops;
                semantic_group_page_run& run;
                progpu::native::span_commands::replay_state& state;
                bool& joinable;
                bool& joinable_instances;
                bool& page_indices;
                bool& page_glyphs;
                const semantic_group_page& page;
                span_handle own_bind_group;
                span_handle own_vertices;
                span_handle own_indices;
                span_handle own_text_bind_group;
                span_handle own_glyphs;
                std::uint32_t index_base;
                std::uint32_t glyph_base;
                std::uint64_t vertex_bytes;
                std::uint64_t index_bytes;
                std::uint64_t glyph_bytes;

                void set_pipeline(span_handle handle) {
                    if (state.pipeline != handle) {
                        state.pipeline = handle;
                        ops.push_back({progpu::native::span_commands::op_set_pipeline, handle, 0U});
                        joinable = false;
                joinable_instances = false;
                    }
                }
                void set_bind_group(std::uint32_t slot, span_handle handle) {
                    if (handle == own_bind_group) {
                        handle = handle_of(page.bind_group);
                    } else if (own_text_bind_group != 0U && handle == own_text_bind_group) {
                        handle = handle_of(page.text_bind_group);
                    }
                    if (state.bind_groups[slot] != handle) {
                        state.bind_groups[slot] = handle;
                        ops.push_back({progpu::native::span_commands::op_set_bind_group |
                                (static_cast<std::uint64_t>(slot) << 8U), handle, 0U});
                        joinable = false;
                joinable_instances = false;
                    }
                }
                void set_vertex_buffer(span_handle handle, std::uint64_t size) {
                    page_glyphs = own_glyphs != 0U && handle == own_glyphs;
                    if (handle == own_vertices) {
                        handle = handle_of(page.vertex_buffer);
                        size = vertex_bytes;
                    } else if (page_glyphs) {
                        handle = handle_of(page.glyph_buffer);
                        size = glyph_bytes;
                    }
                    if (state.vertex_buffer != handle || state.vertex_size != size) {
                        state.vertex_buffer = handle;
                        state.vertex_size = size;
                        ops.push_back({progpu::native::span_commands::op_set_vertex_buffer, handle, size});
                        joinable = false;
                joinable_instances = false;
                    }
                }
                void set_index_buffer(span_handle handle, std::uint64_t size) {
                    page_indices = handle == own_indices;
                    if (page_indices) {
                        handle = handle_of(page.index_buffer);
                        size = index_bytes;
                    }
                    if (state.index_buffer != handle || state.index_size != size) {
                        state.index_buffer = handle;
                        state.index_size = size;
                        ops.push_back({progpu::native::span_commands::op_set_index_buffer, handle, size});
                        joinable = false;
                joinable_instances = false;
                    }
                }
                void draw(std::uint32_t vertex_count, std::uint32_t instance_count, std::uint32_t first_vertex,
                    std::uint32_t first_instance) {
                    if (page_glyphs) {
                        // Instanced glyph quads: a draw that continues the one before
                        // with the same state and quad joins it.
                        first_instance += glyph_base;
                        if (joinable_instances && !ops.empty()) {
                            auto& last = ops.back();
                            const auto last_vertices = static_cast<std::uint32_t>(last.first);
                            const auto last_instances = static_cast<std::uint32_t>(last.first >> 32U);
                            const auto last_first_vertex = static_cast<std::uint32_t>(last.second);
                            const auto last_first_instance = static_cast<std::uint32_t>(last.second >> 32U);
                            if (last_vertices == vertex_count && last_first_vertex == first_vertex &&
                                last_first_instance + last_instances == first_instance &&
                                last_instances <= std::numeric_limits<std::uint32_t>::max() - instance_count) {
                                last.first = static_cast<std::uint64_t>(vertex_count) |
                                    (static_cast<std::uint64_t>(last_instances + instance_count) << 32U);
                                return;
                            }
                        }
                        ops.push_back({progpu::native::span_commands::op_draw,
                            static_cast<std::uint64_t>(vertex_count) | (static_cast<std::uint64_t>(instance_count) << 32U),
                            static_cast<std::uint64_t>(first_vertex) | (static_cast<std::uint64_t>(first_instance) << 32U)});
                        ++run.draw_calls;
                        joinable = false;
                joinable_instances = false;
                        joinable_instances = true;
                        return;
                    }
                    ops.push_back({progpu::native::span_commands::op_draw,
                        static_cast<std::uint64_t>(vertex_count) | (static_cast<std::uint64_t>(instance_count) << 32U),
                        static_cast<std::uint64_t>(first_vertex) | (static_cast<std::uint64_t>(first_instance) << 32U)});
                    ++run.draw_calls;
                    joinable = false;
                joinable_instances = false;
                }
                void draw_indexed(std::uint32_t index_count, std::uint32_t first_index, std::int32_t base_vertex) {
                    if (page_indices) {
                        first_index += index_base;
                    }
                    if (joinable && !ops.empty()) {
                        auto& last = ops.back();
                        const auto last_count = static_cast<std::uint32_t>(last.first);
                        const auto last_first = static_cast<std::uint32_t>(last.first >> 32U);
                        if (static_cast<std::uint32_t>(last.second) == static_cast<std::uint32_t>(base_vertex) &&
                            last_first + last_count == first_index &&
                            last_count <= std::numeric_limits<std::uint32_t>::max() - index_count) {
                            last.first = static_cast<std::uint64_t>(last_count + index_count) |
                                (static_cast<std::uint64_t>(last_first) << 32U);
                            return;
                        }
                    }
                    ops.push_back({progpu::native::span_commands::op_draw_indexed,
                        static_cast<std::uint64_t>(index_count) | (static_cast<std::uint64_t>(first_index) << 32U),
                        static_cast<std::uint64_t>(static_cast<std::uint32_t>(base_vertex))});
                    ++run.draw_calls;
                    joinable = true;
                    joinable_instances = false;
                }
            };
            if (!progpu::native::span_commands::visit(scene.span_commands.data() + span.command_offset,
                    span.command_count,
                    visitor_type{ops, runs.back(), state, joinable, joinable_instances, page_indices, page_glyphs, page,
                        own_bind_group, own_vertices, own_indices, own_text_bind_group, own_glyphs, index_base,
                        glyph_base, vertex_bytes, index_bytes, glyph_bytes})) {
                return false;
            }
        }
    }
    // The ops become the page's command store, which holds a reference on every
    // handle it names; the run offsets move from ops to words.
    semantic_span_command_store commands;
    std::size_t run_index = 0U;
    std::vector<std::size_t> word_offsets(runs.size() + 1U, 0U);
    for (std::size_t index = 0U; index <= ops.size(); ++index) {
        while (run_index < runs.size() && runs[run_index].command_offset == index) {
            word_offsets[run_index++] = commands.size();
        }
        if (index == ops.size()) {
            break;
        }
        const auto& value = ops[index];
        switch (value.code & 0xFFU) {
            case progpu::native::span_commands::op_set_pipeline:
                commands.set_pipeline(static_cast<span_handle>(value.first));
                break;
            case progpu::native::span_commands::op_set_bind_group:
                commands.set_bind_group(static_cast<std::uint32_t>(value.code >> 8U),
                    static_cast<span_handle>(value.first));
                break;
            case progpu::native::span_commands::op_set_vertex_buffer:
                commands.set_vertex_buffer(static_cast<span_handle>(value.first), value.second);
                break;
            case progpu::native::span_commands::op_set_index_buffer:
                commands.set_index_buffer(static_cast<span_handle>(value.first), value.second);
                break;
            case progpu::native::span_commands::op_draw:
                commands.draw(static_cast<std::uint32_t>(value.first), static_cast<std::uint32_t>(value.first >> 32U),
                    static_cast<std::uint32_t>(value.second), static_cast<std::uint32_t>(value.second >> 32U));
                break;
            default:
                commands.draw_indexed(static_cast<std::uint32_t>(value.first),
                    static_cast<std::uint32_t>(value.first >> 32U),
                    static_cast<std::int32_t>(static_cast<std::uint32_t>(value.second)));
                break;
        }
    }
    word_offsets[runs.size()] = commands.size();
    if (commands.failed()) {
        return false;
    }
    for (std::size_t index = 0U; index < runs.size(); ++index) {
        runs[index].command_offset = word_offsets[index];
        runs[index].command_count = word_offsets[index + 1U] - word_offsets[index];
    }
    page.commands = std::move(commands);
    page.runs = std::move(runs);
    return true;
}

} // namespace

// Places the analytic data of the groups of `tree.order` in the shared page of
// the tree, writes what changed and makes the root pass over it. A group whose
// compile and translation are those placed writes nothing; one that only moved
// writes its vertices; one compiled again writes its own ranges while the page
// keeps its layout. False, with the page no longer valid, when the tree cannot
// be drawn from a page: the root pass then draws each group from its own buffers.
// Throws std::bad_alloc.
bool update_group_page(progpu_native_engine& engine, semantic_group_tree_compiled& tree,
    progpu_native_scene_frame_metrics& uploads) {
    auto& page = tree.page;
    const auto& order = tree.order;
    if (order.empty()) {
        page.valid = false;
        return false;
    }
    // Only the groups compiled since they were placed are looked into: a placed
    // compile was eligible and keeps its sizes and commands.
    bool relayout = !page.valid || page.layout.size() != order.size();
    bool commands_changed = relayout;
    for (std::size_t index = 0U; index < order.size(); ++index) {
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
            placement.brush_count != group.scene.brush_cache.brushes.size() ||
            placement.stop_count != group.scene.brush_cache.gradient_stops.size() ||
            placement.glyph_count != group.scene.glyph_instances.size() ||
            placement.style_count != page_styles(group.scene);
        const auto signature = command_signature(group);
        commands_changed = commands_changed || signature != placement.signature;
        placement.signature = signature;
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
            vertex_total += group->scene.vertices.size();
            index_total += group->scene.indices.size();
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
            vertex_base += placement.vertex_count;
            index_base += placement.index_count;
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
    if (relayout || remade_vertices) {
        uploads.vertex_upload_bytes += write_range(engine, page.vertex_buffer, page.vertices, 0U, page.vertices.size());
    }
    if (relayout || remade_indices) {
        uploads.index_upload_bytes += write_range(engine, page.index_buffer, page.indices, 0U, page.indices.size());
    }
    if (relayout || remade_brushes) {
        uploads.brush_upload_bytes += write_range(engine, page.brush_buffer, page.brushes, 0U, page.brushes.size());
    }
    if (relayout || remade_stops) {
        uploads.gradient_stop_upload_bytes += write_range(engine, page.stop_buffer, page.stops, 0U, page.stops.size());
    }
    if (!page.glyphs.empty() && (relayout || remade_glyphs)) {
        uploads.vertex_upload_bytes += write_range(engine, page.glyph_buffer, page.glyphs, 0U, page.glyphs.size());
    }
    if (!page.styles.empty() && (relayout || remade_styles)) {
        uploads.brush_upload_bytes += write_range(engine, page.style_buffer, page.styles, 0U, page.styles.size());
    }
    if (!relayout) {
        for (auto* group : order) {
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
            if (!remade_vertices) {
                uploads.vertex_upload_bytes += write_range(engine, page.vertex_buffer, page.vertices,
                    placement.vertex_base, placement.vertex_count);
            }
            if (!remade_glyphs && placement.glyph_count != 0U) {
                uploads.vertex_upload_bytes += write_range(engine, page.glyph_buffer, page.glyphs,
                    placement.glyph_base, placement.glyph_count);
            }
            if (compiled) {
                commands_changed = true;
                if (!remade_indices) {
                    uploads.index_upload_bytes += write_range(engine, page.index_buffer, page.indices,
                        placement.index_base, placement.index_count);
                }
                if (!remade_brushes) {
                    uploads.brush_upload_bytes += write_range(engine, page.brush_buffer, page.brushes,
                        placement.brush_base, placement.brush_count);
                }
                if (!remade_stops) {
                    uploads.gradient_stop_upload_bytes += write_range(engine, page.stop_buffer, page.stops,
                        placement.stop_base, placement.stop_count);
                }
                if (!remade_styles && placement.style_count != 0U) {
                    uploads.brush_upload_bytes += write_range(engine, page.style_buffer, page.styles,
                        placement.style_base, placement.style_count);
                }
            }
        }
    }
    if (commands_changed && !build_page_commands(page, order)) {
        page.valid = false;
        return false;
    }
    page.valid = true;
    return true;
}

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
    const auto& tree = found->second;
    // Frames with damage, a mapped presentation or captured CPU stages keep the
    // flattened path, which knows them.
    const bool has_flags = frame.struct_size >= offsetof(progpu_native_scene_frame, flags) + sizeof(frame.flags);
    if (has_flags && (frame.flags & ~static_cast<std::uint32_t>(PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET)) != 0U) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    try {
        auto& compiled = engine->group_compiled[scene_id];
        compiled.groups_reencoded = 0U;
        compiled.groups_reused = 0U;
        compiled.groups_removed = 0U;
        compiled.groups_moved = 0U;
        compiled.group_upload_bytes = 0U;
        if (tree_changed || !compiled.checked) {
            compiled.alone = check_tree(*engine, tree, compiled, ++engine->group_frame_clock);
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
        if (!compiled.current || compiled.width != frame.width || compiled.height != frame.height ||
            compiled.dpi_scale != frame.dpi_scale ||
            (compiled.uses_glyph_atlas && (compiled.glyph_atlas_epoch != engine->glyph_atlas_cache.epoch() ||
                compiled.text_atlas_bind_group != engine->text_atlas_bind_group))) {
          // A compile that starts a new epoch of the glyph atlas (it was full) or
          // replaces its texture leaves the glyph groups compiled before it in the
          // frame naming the old one: a second walk compiles them again, and their
          // glyphs are placed anew. Glyphs that do not fit the atlas together even
          // then send the tree to the flattened path.
          for (std::uint32_t walk = 0U;; ++walk) {
            // The atlas as the walk starts: a group the walk reuses was current then.
            const std::uint64_t epoch_before = engine->glyph_atlas_cache.epoch();
            const WGPUBindGroup atlas_before = engine->text_atlas_bind_group;
            bool uses_glyph_atlas = false;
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
            while (!pending.empty()) {
                const auto next = pending.back();
                pending.pop_back();
                const auto& value = *tree.find(next.id);
                const auto transform = next.id == groups::root_id
                    ? next.transform
                    : groups::flatten_detail::compose(value.properties.transform, next.transform);
                if (!value.content.empty()) {
                    auto& record = compiled.groups.at(next.id);
                    // A group that takes its translation late is compiled with the
                    // linear part of its transform only.
                    const auto composed = record.late
                        ? progpu_native_affine_2d{transform.m11, transform.m12, transform.m21, transform.m22, 0.0F, 0.0F}
                        : transform;
                    if (record.content_hash != value.content_hash || !same_transform(record.transform, composed) ||
                        record.width != frame.width || record.height != frame.height ||
                        record.dpi_scale != frame.dpi_scale || glyph_atlas_changed(*engine, record)) {
                        progpu_native_scene_frame_metrics compile_metrics{};
                        compile_metrics.struct_size = sizeof(compile_metrics);
                        const auto status = compile_group(engine, frame, scene_id, generation, value, composed,
                            record.late, transform.m31, transform.m32, record, &compile_metrics);
                        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                            discard_scene_encoder(*engine);
                            compiled.order.clear();
                            compiled.order_serials.clear();
                            compiled.page.valid = false;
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
                    } else {
                        if (record.late &&
                            (record.translation_x != transform.m31 || record.translation_y != transform.m32)) {
                            // Only the translation moved: the slot is written, nothing is encoded.
                            const float translation[2]{transform.m31, transform.m32};
                            wgpuQueueWriteBuffer(engine->queue, record.scene.transform_uniform_buffer,
                                slot_translation_offset, translation, sizeof(translation));
                            record.translation_x = transform.m31;
                            record.translation_y = transform.m32;
                            uploads.uniform_upload_bytes += sizeof(translation);
                            compiled.group_upload_bytes += sizeof(translation);
                            ++compiled.groups_moved;
                        }
                        ++compiled.groups_reused;
                    }
                    uses_glyph_atlas = uses_glyph_atlas || record.uses_glyph_atlas;
                    compiled.order.push_back(&record);
                    compiled.order_serials.push_back(record.compile_serial);
                }
                for (auto child = value.children.rbegin(); child != value.children.rend(); ++child) {
                    pending.push_back({*child, transform});
                }
            }
            // Only a walk during which the atlas changed can leave a group naming the
            // old one: the groups are looked into then only.
            bool atlas_changed = false;
            if (uses_glyph_atlas && (engine->glyph_atlas_cache.epoch() != epoch_before ||
                                        engine->text_atlas_bind_group != atlas_before)) {
                for (const auto* group : compiled.order) {
                    atlas_changed = atlas_changed || glyph_atlas_changed(*engine, *group);
                }
            }
            compiled.uses_glyph_atlas = uses_glyph_atlas;
            compiled.glyph_atlas_epoch = engine->glyph_atlas_cache.epoch();
            compiled.text_atlas_bind_group = engine->text_atlas_bind_group;
            if (!atlas_changed) {
                break;
            }
            if (walk != 0U) {
                // The glyphs of the tree do not fit the atlas together.
                to_flattened();
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
          }
            // The shared page takes what this walk compiled and moved.
            const auto page_bytes = upload_bytes(uploads);
            if (update_group_page(*engine, compiled, uploads)) {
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
