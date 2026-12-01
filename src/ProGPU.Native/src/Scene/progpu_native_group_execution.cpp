#include "progpu_native_frame_execution_common.hpp"

#include <algorithm>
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

} // namespace

progpu_native_status compile_group(
    progpu_native_engine* engine,
    const progpu_native_scene_frame& frame,
    std::uint64_t scene_id,
    std::uint64_t generation,
    const progpu::native::groups::group& value,
    const progpu_native_affine_2d& transform,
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
    group.content_hash = value.content_hash;
    group.transform = transform;
    group.width = frame.width;
    group.height = frame.height;
    group.dpi_scale = frame.dpi_scale;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

} // namespace progpu::native::execution
