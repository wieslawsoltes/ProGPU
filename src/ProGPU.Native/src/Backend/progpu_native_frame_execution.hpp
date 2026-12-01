#pragma once

#include <cstdint>

#include "progpu_native.h"

#include <cstddef>
#include <span>

struct progpu_native_engine;
struct semantic_group_compiled;
struct semantic_compiled_scene;
struct semantic_group_tree_compiled;

namespace progpu::native::groups {
struct group;
}

namespace progpu::native::execution {

progpu_native_status update_scene(
    progpu_native_engine* engine,
    const void* stream,
    std::size_t stream_size,
    progpu_native_scene_metrics* metrics);

// Mixes the hash of the groups plan of a frame into the content hashes of the active
// scene, in place of the one mixed in before.
void apply_group_plan_hash(progpu_native_engine* engine, std::uint64_t plan_hash) noexcept;

// Makes the scene kept for a target the active one, if it is kept.
void select_retained_scene(progpu_native_engine* engine, std::uint64_t scene_id) noexcept;

progpu_native_status set_scene_budget(progpu_native_engine* engine, std::uint64_t bytes);

progpu_native_status release_scene(progpu_native_engine* engine, std::uint64_t scene_id);

progpu_native_status get_scene_store(
    const progpu_native_engine* engine,
    progpu_native_scene_store_metrics* metrics);

progpu_native_status update_scene_delta(
    progpu_native_engine* engine,
    const progpu_native_scene_delta* delta,
    progpu_native_scene_metrics* metrics);

progpu_native_status bind_scene_external_images(
    progpu_native_engine* engine,
    const progpu_native_scene_external_image_binding* bindings,
    std::size_t binding_count);

progpu_native_status render_solid(
    progpu_native_engine* engine,
    const progpu_native_frame* frame,
    progpu_native_frame_metrics* metrics);

progpu_native_status render_analytic(
    progpu_native_engine* engine,
    const progpu_native_analytic_frame* frame,
    progpu_native_analytic_frame_metrics* metrics);

progpu_native_status render_geometry(
    progpu_native_engine* engine,
    const progpu_native_geometry_frame* frame,
    progpu_native_geometry_frame_metrics* metrics);

progpu_native_status render_paths(
    progpu_native_engine* engine,
    const progpu_native_path_frame* frame,
    progpu_native_path_frame_metrics* metrics);

progpu_native_status render_glyphs(
    progpu_native_engine* engine,
    const progpu_native_glyph_frame* frame,
    progpu_native_glyph_frame_metrics* metrics);

progpu_native_status render_image(
    progpu_native_engine* engine,
    const progpu_native_image_frame* frame,
    progpu_native_image_frame_metrics* metrics);

progpu_native_status render_scene(
    progpu_native_engine* engine,
    const progpu_native_scene_frame* frame,
    progpu_native_scene_frame_metrics* metrics);

// Compiles a retained group's content, with `transform` composed into it, into the
// group's own compiled scene for `frame`, and stops before any pass (stage 2 of
// #470). The encoder stays open with the compute work of the compile, for the root
// pass. With `late`, the group's analytic vertices take the translation of its
// transform slot in the vertex stage, and `transform` is the linear part of the
// group's full transform.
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
    progpu_native_scene_frame_metrics* metrics);

// The root pass of a tree of groups compiled on their own: the spans of each
// compiled scene of `tree.order` in order, in one pass into the frame's target,
// then the submit of the encoder with the compute work of the compiles before
// it. Chunks of groups whose compiles did not change are replayed as the render
// bundles of `tree.root_chunks`.
progpu_native_status replay_compiled_scenes(
    progpu_native_engine* engine,
    const progpu_native_scene_frame& frame,
    semantic_group_tree_compiled& tree,
    progpu_native_scene_frame_metrics* metrics);

// Draws the tree of `scene_id` from its groups compiled on their own, when every
// group can be (`drawn`); otherwise leaves the frame to the flattened path of
// stage 1. `tree_changed` says that the delta of this frame had records.
progpu_native_status render_group_tree(
    progpu_native_engine* engine,
    const progpu_native_scene_frame& frame,
    std::uint64_t scene_id,
    std::uint64_t generation,
    bool tree_changed,
    progpu_native_scene_metrics* scene_metrics,
    progpu_native_scene_frame_metrics* metrics,
    bool& drawn);

} // namespace progpu::native::execution
