#include "progpu_native_frame_execution_common.hpp"
#include "progpu_native_glyph_coverage_frame.hpp"

#include <algorithm>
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
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

namespace {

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
        if (!compiled.current || compiled.width != frame.width || compiled.height != frame.height ||
            compiled.dpi_scale != frame.dpi_scale) {
            compiled.current = false;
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
                        record.dpi_scale != frame.dpi_scale) {
                        progpu_native_scene_frame_metrics compile_metrics{};
                        compile_metrics.struct_size = sizeof(compile_metrics);
                        const auto status = compile_group(engine, frame, scene_id, generation, value, composed,
                            record.late, transform.m31, transform.m32, record, &compile_metrics);
                        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                            if (engine->semantic_encoder != nullptr) {
                                wgpuCommandEncoderRelease(engine->semantic_encoder);
                                engine->semantic_encoder = nullptr;
                            }
                            compiled.order.clear();
                            compiled.order_serials.clear();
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
                    compiled.order.push_back(&record.scene);
                    compiled.order_serials.push_back(record.compile_serial);
                }
                for (auto child = value.children.rbegin(); child != value.children.rend(); ++child) {
                    pending.push_back({*child, transform});
                }
            }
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
