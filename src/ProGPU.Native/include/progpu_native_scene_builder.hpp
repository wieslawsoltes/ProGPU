#ifndef PROGPU_NATIVE_SCENE_BUILDER_HPP
#define PROGPU_NATIVE_SCENE_BUILDER_HPP

#include "progpu_native.h"
#include "progpu_native_text.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <vector>

namespace progpu::native {

enum class scene_build_error : std::uint32_t {
    none = 0U,
    invalid_argument,
    invalid_state,
    unbalanced_stack,
    capacity_exceeded,
    out_of_memory,
    unsupported_hit_test
};

enum class scene_layer_hit_test_mode : std::uint32_t {
    unspecified = 0U,
    // Source drawing opacity changes pixels, not geometric input coverage.
    // Admitted only for an unmasked, effect-free SrcOver opacity layer.
    source_opacity,
    // Source-owned identity input mapping through built-in blur/shadow. Raster
    // bounds are not input bounds; an optional final composite clip still applies.
    source_identity_effect,
    // Cached commands use a separate raster-local frame. The caller supplies
    // its unsnapped content-to-parent input transform; storage bounds are not clips.
    source_local_cache,
    // Source drawing PushOpacityMask changes alpha only. Its mask and storage
    // bounds do not clip input; actual source geometry clips stay in draw state.
    // Never use this annotation for a geometric clipping layer.
    source_opacity_mask
};

enum class scene_hit_test_opacity_mode : std::uint32_t {
    rendered_visibility = 0U,
    source_geometry
};

struct scene_build_metrics final {
    std::uint32_t command_count = 0U;
    std::uint32_t resource_count = 0U;
    std::uint32_t brush_count = 0U;
    std::uint32_t text_style_count = 0U;
    std::uint32_t maximum_stack_depth = 0U;
    std::uint64_t arena_bytes = 0U;
    std::uint64_t stream_bytes = 0U;
};

struct shaped_text_scene_options final {
    progpu_native_point basis_x{1.0F, 0.0F};
    progpu_native_point basis_y{0.0F, 1.0F};
    progpu_native_color color{1.0F, 1.0F, 1.0F, 1.0F};
    float atlas_to_logical_scale = 1.0F;
    float bold_offset = 0.0F;
    float italic_skew = 0.0F;
};

// Typed metadata only; no pointer into builder-owned resource storage is exposed.
struct scene_full_image_copy final {
    std::uint32_t resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t resource_flags = 0U;
    progpu_native_scene_image_draw image{};
    progpu_native_scene_image_color_matrix color_matrix{};
    progpu_native_scene_picture_image picture{};
};

/*
 * Standalone retained-scene recorder/compiler for native C++ clients.
 * Recording is O(C + R + P) in commands, resources, and payload bytes.
 * build() performs one deterministic O(C + R + P) pointer-free serialization.
 * Stable replay owns no builder work: callers retain the resulting byte vector
 * and submit one update only when its generation changes.
 */
class semantic_scene_builder final {
public:
    explicit semantic_scene_builder(
        std::uint64_t scene_id,
        std::uint64_t generation = 1U);
    ~semantic_scene_builder();

    semantic_scene_builder(semantic_scene_builder&&) noexcept;
    semantic_scene_builder& operator=(semantic_scene_builder&&) noexcept;
    semantic_scene_builder(const semantic_scene_builder&) = delete;
    semantic_scene_builder& operator=(const semantic_scene_builder&) = delete;

    bool reserve(
        std::uint32_t command_count,
        std::uint32_t resource_count,
        std::uint64_t arena_bytes) noexcept;
    bool reset(std::uint64_t scene_id, std::uint64_t generation) noexcept;
    bool advance_generation(std::uint64_t generation) noexcept;
    bool set_resource_identity(
        std::uint32_t resource_index,
        std::uint64_t resource_id,
        std::uint64_t generation) noexcept;

    bool add_solid_brush(
        progpu_native_color color,
        float opacity,
        std::uint32_t& brush_index) noexcept;
    bool add_brush(
        const progpu_native_scene_brush& brush,
        std::span<const progpu_native_scene_gradient_stop> gradient_stops,
        std::uint32_t& brush_index) noexcept;
    bool add_state(
        const progpu_native_scene_state& state,
        std::uint32_t& resource_index) noexcept;
    bool add_guideline_set(
        std::span<const double> guidelines_x,
        std::span<const double> guidelines_y,
        std::uint32_t& resource_index,
        bool composite_only = false,
        bool per_point = false) noexcept;
    bool add_guideline_set_with_offsets(
        std::span<const double> guidelines_x,
        std::span<const double> guidelines_y,
        std::span<const double> offsets_x,
        std::span<const double> offsets_y,
        std::uint32_t& resource_index,
        bool composite_only = false,
        bool per_point = false) noexcept;
    // Copy one typed guideline resource into an independently owned scene.
    // Preserves coordinates, flags and resolved dynamic offsets without a
    // serialize/parse round trip. Source indices never escape into the target.
    bool copy_guideline_set_from(
        const semantic_scene_builder& source,
        std::uint32_t source_resource_index,
        std::uint32_t& resource_index) noexcept;
    // Resolve a single-coordinate-per-axis resource with the executor's exact
    // rounding/offset rules. Multi-coordinate resources fail without mutation.
    // Resolve the Y-only physical displacement of a bitmap-text run origin.
    // The caller retains source geometry and emits a uniform raster-only scope.
    bool try_glyph_guideline_offset(std::uint32_t resource_index,
        float origin_y, float dpi_scale, float& physical_offset) const noexcept;

    bool try_uniform_guideline_translation(
        std::uint32_t resource_index, float dpi_scale,
        progpu_native_point& translation) const noexcept;
    bool add_rgba8_image(
        std::uint32_t width,
        std::uint32_t height,
        std::uint32_t row_bytes,
        std::span<const std::byte> pixels,
        std::uint32_t& resource_index) noexcept;
    bool add_bgra8_image(
        std::uint32_t width,
        std::uint32_t height,
        std::uint32_t row_bytes,
        std::span<const std::byte> pixels,
        std::uint32_t& resource_index) noexcept;
    // Retain compact one-channel bytes, including row padding but no final-row
    // padding. Samples are (R, 0, 0, 1); use a color matrix for alpha-only masks.
    bool add_r8_image(
        std::uint32_t width,
        std::uint32_t height,
        std::uint32_t row_bytes,
        std::span<const std::byte> pixels,
        std::uint32_t& resource_index) noexcept;
    // Atomically append an owned upload and a bounded SRC layer/image/pop.
    // Root scope only, identity transform, nearest sampling and full opacity.
    // storage_flags is zero (RGBA8), IMAGE_BGRA8 or IMAGE_R8. An optional
    // canonical color matrix supports compact alpha-only uploads. Failure
    // leaves prior commands/resources unchanged; last_error reports the cause.
    bool copy_image_from_memory(
        const progpu_native_scene_image_draw& image,
        std::uint32_t storage_flags,
        std::span<const std::byte> pixels,
        const progpu_native_scene_image_color_matrix* color_matrix = nullptr) noexcept;
    // Same storage copy outside active clip-only SAVE frames. Suspends and
    // restores their exact owned state indices in one append transaction.
    // Rejects layers, transforms, masks, guidelines and input/owner scopes;
    // every pre-existing command, resource and stack entry survives failure.
    bool copy_image_from_memory_outside_clips(
        const progpu_native_scene_image_draw& image,
        std::uint32_t storage_flags,
        std::span<const std::byte> pixels,
        const progpu_native_scene_image_color_matrix* color_matrix = nullptr) noexcept;
    // Consume a staging builder and move its selected owned image into an
    // atomic SRC copy. Accepts uploaded or picture images, not external handles.
    // The staging builder is consumed even on failure; destination history is
    // unchanged on failure. No second payload/scene byte copy is performed.
    bool copy_image_from_builder(
        semantic_scene_builder source,
        std::uint32_t source_resource_index,
        const progpu_native_scene_image_draw& image,
        const progpu_native_scene_image_color_matrix* color_matrix = nullptr) noexcept;
    // Same owned-resource move outside clip-only SAVE frames, sharing the
    // memory-copy transaction and exclusions. Source is consumed on failure.
    bool copy_image_from_builder_outside_clips(
        semantic_scene_builder source,
        std::uint32_t source_resource_index,
        const progpu_native_scene_image_draw& image,
        const progpu_native_scene_image_color_matrix* color_matrix = nullptr) noexcept;
    // Recognize exactly one root SRC-layer/full-image/pop covering bounds with
    // 1:1 pixel sampling and integral source origin (including exact crops).
    // No allocations or serialization. The caller must also
    // qualify alpha flags/matrix and storage format before bypassing rasterization.
    bool try_get_full_image_copy(
        progpu_native_image_rect bounds, std::uint32_t pixel_width,
        std::uint32_t pixel_height, scene_full_image_copy& copy) const noexcept;
    // The legacy metadata layout stays unchanged and rejects flagged pictures.
    // This overload additionally returns the original per-axis presentation.
    bool try_get_full_image_copy(
        progpu_native_image_rect bounds, std::uint32_t pixel_width,
        std::uint32_t pixel_height, scene_full_image_copy& copy,
        progpu_native_scene_presentation& presentation) const noexcept;
    // Copy an owned upload/picture resource without adding a drawing command.
    // Resource ownership is independent; rejects self-import/external handles.
    bool copy_image_resource_from(
        const semantic_scene_builder& source, std::uint32_t source_resource_index,
        std::uint32_t& resource_index) noexcept;
    // Rasterize an owned nested scene at its declared source resolution before
    // sampling it as an ordinary premultiplied image. No CPU pixel materialization.
    bool add_picture_image(
        const progpu_native_scene_picture_image& picture,
        std::span<const std::byte> nested_scene,
        std::uint32_t& resource_index) noexcept;
    bool add_picture_image(
        const progpu_native_scene_picture_image& picture,
        const progpu_native_scene_presentation* presentation,
        std::span<const std::byte> nested_scene,
        std::uint32_t& resource_index) noexcept;
    bool add_external_image(
        std::uint32_t width,
        std::uint32_t height,
        std::uint32_t& resource_index) noexcept;
    bool update_rgba8_image(
        std::uint32_t resource_index,
        std::uint32_t width,
        std::uint32_t height,
        std::uint32_t row_bytes,
        std::span<const std::byte> pixels,
        std::uint64_t resource_generation) noexcept;
    bool update_bgra8_image(
        std::uint32_t resource_index,
        std::uint32_t width,
        std::uint32_t height,
        std::uint32_t row_bytes,
        std::span<const std::byte> pixels,
        std::uint64_t resource_generation) noexcept;
    bool add_text_style(
        const progpu_native_scene_text_style& style,
        std::uint32_t& style_index) noexcept;
    bool add_hit_test_index(
        std::span<const progpu_native_hit_test_primitive> primitives,
        std::span<const progpu_native_hit_test_node> nodes,
        std::span<const std::uint32_t> primitive_indices,
        std::span<const progpu_native_path_segment> path_segments,
        std::uint32_t& resource_index) noexcept;
    // CPU-only owner boundaries, not draw commands or native object pointers.
    // nullopt excludes subsequent draws until a source owner is selected.
    bool set_hit_test_owner(std::optional<std::int32_t> owner) noexcept;
    // Lower owned retained commands into the canonical GPU hit-test index.
    // Transactional: unsupported coverage never installs a partial index.
    bool add_recorded_hit_test_index(std::uint32_t& resource_index,
        scene_hit_test_opacity_mode opacity_mode = scene_hit_test_opacity_mode::rendered_visibility) noexcept;
    bool add_glyph_outlines(
        std::span<const progpu_native_scene_glyph_outline> outlines,
        std::span<const progpu_native_path_segment> segments,
        std::uint32_t& resource_index) noexcept;
    // A glyph resource that names outlines registered with the engine
    // (progpu_native_engine_register_glyph_outlines) instead of carrying them.
    // A positioned glyph's outline_index is an index into `keys`. Whether the
    // engine holds an outline is checked when the scene is rendered. Such a
    // resource serves draw_glyph_run and draw_shaped_text_run only.
    bool add_glyph_keys(
        std::span<const progpu_native_scene_glyph_key> keys,
        std::uint32_t& resource_index) noexcept;
    bool add_color_glyph_bitmaps(
        std::span<const progpu_native_scene_color_glyph_bitmap> bitmaps,
        std::span<const std::byte> rgba_pixels,
        std::uint32_t& resource_index) noexcept;
    bool add_axis_aligned_clip_mask(progpu_native_image_rect bounds,
        std::uint32_t& resource_index) noexcept;
    bool add_rounded_rectangle_mask(
        const progpu_native_scene_layer_mask& mask,
        std::uint32_t& resource_index) noexcept;
    bool add_coverage_mask(
        const progpu_native_scene_layer_coverage_mask& mask,
        std::span<const std::byte> coverage,
        std::uint32_t& resource_index) noexcept;
    // Records one canonical typed brush mask and its inline gradient stops.
    bool add_brush_mask(
        const progpu_native_scene_layer_brush_mask& mask,
        std::span<const progpu_native_scene_gradient_stop> gradient_stops,
        std::uint32_t& resource_index) noexcept;
    // Records one canonical GPU-rasterized geometry mask. The primitive span
    // is retained directly and never round-trips through CPU pixels.
    bool add_geometry_mask(
        const progpu_native_scene_layer_geometry_mask& mask,
        std::span<const progpu_native_geometry_primitive> primitives,
        std::span<const progpu_native_scene_gradient_stop> gradient_stops,
        std::uint32_t& resource_index) noexcept;
    // Records one GPU-rendered nested scene as an alpha opacity mask.
    bool add_picture_mask(
        const progpu_native_scene_layer_picture_mask& mask,
        std::span<const std::byte> nested_scene,
        std::uint32_t& resource_index) noexcept;
    bool add_analytic_mask_chain(
        std::span<const progpu_native_scene_layer_mask> masks,
        std::uint32_t& resource_index) noexcept;
    bool add_vector_clip_mask(
        std::span<const progpu_native_scene_clip_path> paths,
        std::span<const progpu_native_path_segment> segments,
        float opacity,
        std::uint32_t& resource_index,
        bool source_geometry_clip = false) noexcept;
    // Source annotation declares original input clipping, not raster/material
    // coverage. The hit producer separately admits its supported exact topology.
    bool add_vector_clip_mask(
        std::span<const progpu_native_scene_clip_path> paths,
        std::span<const progpu_native_path_segment> segments,
        std::span<const progpu_native_scene_path_boolean_node> boolean_nodes,
        float opacity,
        std::uint32_t& resource_index,
        bool source_geometry_clip = false) noexcept;
    bool add_composite_mask(
        std::span<const progpu_native_scene_layer_brush_mask> brush_masks,
        std::span<const progpu_native_scene_layer_geometry_mask> geometry_masks,
        std::span<const progpu_native_geometry_primitive> geometry_primitives,
        std::span<const progpu_native_scene_layer_picture_mask> picture_masks,
        std::span<const std::byte> picture_streams,
        std::span<const progpu_native_scene_clip_path> paths,
        std::span<const progpu_native_path_segment> segments,
        std::span<const progpu_native_scene_path_boolean_node> boolean_nodes,
        std::span<const progpu_native_scene_gradient_stop> gradient_stops,
        float opacity,
        std::uint32_t& resource_index) noexcept;
    bool add_effect_chain(
        std::span<const progpu_native_group_effect> effects,
        std::uint32_t revision,
        std::uint32_t& resource_index) noexcept;
    bool add_shader_effect(
        const progpu_native_scene_shader_effect& effect,
        std::span<const std::byte> bytecode,
        std::uint32_t& resource_index) noexcept;
    // Version 2: sampler_picture is a previously owned picture resource in
    // this builder. The original version-1 overload remains unchanged.
    bool add_shader_effect(
        const progpu_native_scene_shader_effect& effect,
        std::span<const std::byte> bytecode,
        std::uint32_t sampler_picture,
        std::uint32_t& resource_index) noexcept;
    bool add_shader_effect(
        const progpu_native_scene_shader_effect_derivatives& effect,
        std::span<const std::byte> bytecode,
        std::uint32_t& resource_index) noexcept;
    bool add_shader_effect(
        const progpu_native_scene_shader_effect_capture& effect,
        std::span<const std::byte> bytecode,
        std::uint32_t& resource_index) noexcept;
    bool add_shader_effect(
        const progpu_native_scene_shader_effect_samples& effect,
        std::span<const std::byte> bytecode,
        std::uint32_t& resource_index) noexcept;

    bool add_shader_effect(
        const progpu_native_scene_shader_effect_affine& effect,
        std::span<const std::byte> bytecode,
        std::uint32_t& resource_index) noexcept;

    // Optional source-owned local rectangle replaces input coverage for this
    // complete save/restore scope, including nested render-only content. The
    // selected owner and saved state's transform/clip own that rectangle; this
    // is not a culling-bounds fallback. Copied only when an owner is active.
    // point_only_rectangle instead replaces just point input, preserving the
    // enclosed drawing for region queries. End it before source child traversal.
    // empty_point_region requires point_only_rectangle and suppresses rectangle
    // emission while retaining region drawing. It is not a zero-size point hit.
    // input_only retains the entire balanced scope for hit-index capture while
    // excluding its commands from serialization; resources remain builder-owned.
    // render_only is the complementary material/coverage scope: preserve raster
    // commands but exclude their internals from source input. The producer must
    // retain original geometry separately (for example an input_only scope).
    bool save(
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX,
        const progpu_native_image_rect* local_hit_rectangle = nullptr,
        bool point_only_rectangle = false,
        bool input_only = false,
        bool empty_point_region = false,
        bool render_only = false) noexcept;
    bool restore() noexcept;

    // Replace the actual current target through its binary clip. Source
    // transform/opacity/guidelines do not affect this storage operation.
    bool clear_target(const progpu_native_color& color) noexcept;
    bool add_tile_composite(const progpu_native_scene_tile_composite& tile,
        std::uint32_t& resource_index) noexcept;
    bool add_perspective_composite(
        const progpu_native_scene_perspective_composite& perspective,
        std::uint32_t& resource_index) noexcept;
    bool push_layer(const progpu_native_scene_layer& layer,
        scene_layer_hit_test_mode hit_test_mode = scene_layer_hit_test_mode::unspecified,
        const progpu_native_affine_2d* source_content_to_parent = nullptr) noexcept;
    bool pop_layer() noexcept;
    // Give the innermost open layer its own storage before a destination-
    // replacing operation. Already materialized layers are unchanged. Existing
    // closed child scopes participate in the capacity preflight; no command is
    // changed on failure. Ordinary layers remain eligible for elision until used.
    bool isolate_current_layer() noexcept;
    // Source-proven AA clip scopes, counted inward of the nearest ordinary
    // source layer, need their original parent pixels before storage Clear.
    // SAVE scopes do not own storage. Atomically initialize these clips from
    // background and isolate the ordinary owner, when present; never promote
    // older AA scopes across that owner. Closed and open child peaks count.
    bool prepare_antialiased_clear_layers(std::uint32_t antialiased_layer_count,
        bool has_ordinary_owner) noexcept;

    bool draw_analytic(
        std::span<const progpu_native_analytic_primitive> primitives,
        std::span<const std::uint32_t> brush_indices,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    bool draw_geometry(
        std::span<const progpu_native_geometry_primitive> primitives,
        std::span<const std::uint32_t> brush_indices,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    // Own an immutable copy of the existing vertex-mesh wire payload and its
    // optional brush map. Publication is atomic after complete layout, vertex
    // and index validation; caller spans are never retained.
    bool draw_vertex_meshes(
        std::span<const progpu_native_scene_vertex_mesh> meshes,
        std::span<const progpu_native_scene_mesh_vertex> vertices,
        std::span<const std::uint16_t> indices,
        std::span<const std::uint32_t> brush_indices,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    // Explicit original physical coverage; binary vertex alpha is interpolated
    // from flat triangle metadata on the source's 1/256 pixel raster lattice.
    bool draw_source_coverage(
        std::span<const progpu_native_scene_vertex_mesh> meshes,
        std::span<const progpu_native_scene_mesh_vertex> vertices,
        std::span<const std::uint32_t> brush_indices,
        progpu_native_image_rect bounds,
        const progpu_native_scene_source_coverage_frame& frame,
        std::uint32_t state_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    bool draw_strokes(
        std::span<const progpu_native_scene_stroke> strokes,
        std::span<const progpu_native_point> points,
        std::span<const double> doubles,
        std::span<const std::uint32_t> brush_indices,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    bool draw_lines_3d(
        std::span<const progpu_native_scene_line_3d> lines,
        const progpu_native_scene_camera_3d& camera,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    bool draw_meshes_3d(
        std::span<const progpu_native_scene_mesh_3d> meshes,
        std::span<const progpu_native_scene_mesh_3d_vertex> vertices,
        std::span<const std::uint32_t> indices,
        std::span<const progpu_native_scene_light_3d> lights,
        std::span<const progpu_native_scene_brush> materials,
        std::span<const progpu_native_scene_gradient_stop> gradient_stops,
        const progpu_native_scene_camera_3d& camera,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    bool draw_meshes_3d(
        std::span<const progpu_native_scene_mesh_3d> meshes,
        std::span<const progpu_native_scene_mesh_3d_vertex> vertices,
        std::span<const std::uint32_t> indices,
        std::span<const progpu_native_scene_light_3d> lights,
        const progpu_native_scene_camera_3d& camera,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    bool draw_meshes_3d(
        std::span<const progpu_native_scene_mesh_3d> meshes,
        std::span<const progpu_native_scene_mesh_3d_vertex> vertices,
        std::span<const std::uint32_t> indices,
        const progpu_native_scene_camera_3d& camera,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    // Explicit closed physical contours and source presentation, independent of
    // ordinary path transforms and target-DIP brush coordinates.
    bool draw_source_paths(
        std::span<const progpu_native_scene_path_fill> paths,
        std::span<const progpu_native_path_segment> segments,
        std::span<const std::uint32_t> brush_indices,
        progpu_native_image_rect bounds,
        const progpu_native_scene_source_coverage_frame& frame,
        std::uint32_t state_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    bool draw_paths(
        std::span<const progpu_native_scene_path_fill> paths,
        std::span<const progpu_native_path_segment> segments,
        std::span<const std::uint32_t> brush_indices,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX,
        std::span<const progpu_native_scene_path_boolean_node>
            boolean_nodes = {}) noexcept;

    // The index of the resource the last successful draw_paths added.
    bool last_path_resource(std::uint32_t& resource_index) const noexcept;

    // Draws the paths of a resource draw_paths added to this generation again, under
    // another state and other brushes, without copying the segments into the stream.
    bool draw_path_resource(
        std::uint32_t resource_index,
        std::span<const std::uint32_t> brush_indices,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    bool draw_image(
        std::uint32_t image_resource_index,
        const progpu_native_scene_image_draw& image,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX,
        const progpu_native_scene_image_sampling_options*
            sampling_options = nullptr,
        const progpu_native_scene_image_color_matrix*
            color_matrix = nullptr,
        const progpu_native_scene_image_effect*
            effect = nullptr) noexcept;

    bool draw_image_patches(
        std::uint32_t image_resource_index,
        const progpu_native_scene_image_draw& image,
        std::span<const progpu_native_scene_image_patch> patches,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX,
        const progpu_native_scene_image_sampling_options*
            sampling_options = nullptr,
        const progpu_native_scene_image_color_matrix*
            color_matrix = nullptr,
        const progpu_native_scene_image_effect*
            effect = nullptr) noexcept;

    // Optional source-owned ink rectangle is local to the active scene state,
    // includes the baseline, and is copied only for an active hit-test owner.
    // Culling bounds, raster padding and font-size estimates are not substitutes.
    bool draw_glyph_run(
        std::uint32_t glyph_resource_index,
        std::span<const progpu_native_positioned_glyph> glyphs,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX,
        std::uint32_t text_style_index =
            PROGPU_NATIVE_SCENE_NO_INDEX,
        const progpu_native_image_rect* local_ink_bounds = nullptr) noexcept;

    // Explicit physical RGB transport over the same owned outline resource.
    // Descriptor/tiles are copied atomically. Runtime opacity, DPI and source
    // state admission remain authoritative; this does not select ClearType.
    bool draw_rgb_glyph_run(
        std::uint32_t glyph_resource_index,
        const progpu_native_scene_rgb_glyph_draw& descriptor,
        std::span<const progpu_native_scene_rgb_glyph_tile> glyphs,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    bool draw_shaped_text_run(
        std::uint32_t glyph_resource_index,
        std::span<const text::shaping_glyph> shaped_glyphs,
        std::span<const text::positioned_text_glyph> positioned_glyphs,
        std::span<progpu_native_positioned_glyph> conversion_scratch,
        const shaped_text_scene_options& options,
        progpu_native_image_rect bounds,
        std::span<const std::uint32_t> glyph_to_outline = {},
        std::uint32_t state_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX,
        std::uint32_t text_style_index =
            PROGPU_NATIVE_SCENE_NO_INDEX) noexcept;

    bool build(
        std::vector<std::byte>& stream,
        scene_build_metrics* metrics = nullptr) const noexcept;
    std::size_t required_stream_size() const noexcept;
    bool build_into(
        std::span<std::byte> destination,
        std::size_t& bytes_written,
        scene_build_metrics* metrics = nullptr) const noexcept;

    scene_build_error last_error() const noexcept;
    std::uint64_t scene_id() const noexcept;
    std::uint64_t generation() const noexcept;

    static progpu_native_affine_2d identity_transform() noexcept;
    static progpu_native_scene_state identity_state() noexcept;

private:
    bool draw_paths_core(
        std::span<const progpu_native_scene_path_fill> paths,
        std::span<const progpu_native_path_segment> segments,
        std::span<const std::uint32_t> brush_indices,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index,
        std::span<const progpu_native_scene_path_boolean_node> boolean_nodes,
        const progpu_native_scene_source_coverage_frame* frame) noexcept;
    bool draw_vertex_meshes_core(
        std::span<const progpu_native_scene_vertex_mesh> meshes,
        std::span<const progpu_native_scene_mesh_vertex> vertices,
        std::span<const std::uint16_t> indices,
        std::span<const std::uint32_t> brush_indices,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index,
        const progpu_native_scene_source_coverage_frame* frame) noexcept;
    template<class Copy>
    bool copy_image_outside_clips(Copy&& copy) noexcept;
    bool append_image_copy_commands(
        std::uint32_t resource_index,
        const progpu_native_scene_image_draw& image,
        const progpu_native_scene_image_color_matrix* color_matrix) noexcept;
    bool add_upload_image(
        std::uint32_t width,
        std::uint32_t height,
        std::uint32_t row_bytes,
        std::span<const std::byte> pixels,
        bool bgra8,
        std::uint32_t& resource_index,
        bool r8 = false) noexcept;
    bool update_32bit_image(
        std::uint32_t resource_index,
        std::uint32_t width,
        std::uint32_t height,
        std::uint32_t row_bytes,
        std::span<const std::byte> pixels,
        std::uint64_t resource_generation,
        bool bgra8) noexcept;
    bool try_measure_stream(
        std::uint32_t& command_offset,
        std::uint32_t& resource_offset,
        std::uint32_t& arena_offset,
        std::uint32_t& total_size) const noexcept;

    bool append_3d_command(
        std::uint32_t resource_kind,
        std::uint32_t command_kind,
        std::vector<std::byte> payload,
        std::vector<std::byte> auxiliary,
        const progpu_native_scene_camera_3d& camera,
        std::span<const std::uint32_t> material_brush_indices,
        progpu_native_image_rect bounds,
        std::uint32_t state_resource_index);

    struct implementation;
    std::unique_ptr<implementation> implementation_;
};

// One horizontal physical-row strip [y0, y1) produced by band partitioning.
struct scene_band_range final {
    std::uint32_t band_index = 0U;
    std::uint32_t y0 = 0U;
    std::uint32_t y1 = 0U;
};

// Computes monotonic horizontal band split edges covering [0, height] with
// splits[0] == 0 and splits.back() == height. Interior splits snap to `align`
// while guaranteeing each band has at least `min_band_height` rows.
inline std::vector<std::uint32_t> compute_band_splits(
    std::uint32_t height,
    std::uint32_t requested_bands,
    std::uint32_t align = 16U,
    std::uint32_t min_band_height = 64U) {
    if (height == 0U) {
        return {0U, 0U};
    }
    const std::uint32_t safe_min = min_band_height == 0U ? 1U : min_band_height;
    const std::uint32_t max_bands = height >= safe_min ? (height / safe_min) : 1U;
    std::uint32_t bands = requested_bands == 0U ? 1U : requested_bands;
    if (bands > max_bands) {
        bands = max_bands;
    }
    if (bands <= 1U) {
        return {0U, height};
    }
    const std::uint32_t safe_align = align == 0U ? 1U : align;
    std::vector<std::uint32_t> splits;
    splits.reserve(static_cast<std::size_t>(bands) + 1U);
    splits.push_back(0U);
    for (std::uint32_t i = 1U; i < bands; ++i) {
        const std::uint32_t raw = static_cast<std::uint32_t>(
            (static_cast<std::uint64_t>(height) * static_cast<std::uint64_t>(i)) /
            static_cast<std::uint64_t>(bands));
        const std::uint32_t aligned = (raw / safe_align) * safe_align;
        const std::uint32_t min_y = splits[i - 1U] + safe_min;
        const std::uint32_t remaining = (bands - i) * safe_min;
        const std::uint32_t max_y = height > remaining ? (height - remaining) : min_y;
        const std::uint32_t clamped = aligned < min_y ? min_y : (aligned > max_y ? max_y : aligned);
        splits.push_back(clamped);
    }
    splits.push_back(height);
    return splits;
}

// Filters band splits against an optional dirty row span [dirty_y0, dirty_y1).
inline std::vector<scene_band_range> active_bands_for_dirty_rows(
    std::span<const std::uint32_t> splits,
    std::optional<std::pair<std::int32_t, std::int32_t>> dirty_rows = std::nullopt) {
    std::vector<scene_band_range> active;
    if (splits.size() < 2U) {
        return active;
    }
    const std::size_t count = splits.size() - 1U;
    active.reserve(count);
    for (std::size_t i = 0U; i < count; ++i) {
        const std::uint32_t y0 = splits[i];
        const std::uint32_t y1 = splits[i + 1U];
        if (y1 <= y0) {
            continue;
        }
        if (dirty_rows.has_value()) {
            const auto [dy0, dy1] = *dirty_rows;
            if (static_cast<std::int64_t>(y1) <= static_cast<std::int64_t>(dy0) ||
                static_cast<std::int64_t>(y0) >= static_cast<std::int64_t>(dy1)) {
                continue;
            }
        }
        active.push_back(scene_band_range{static_cast<std::uint32_t>(i), y0, y1});
    }
    return active;
}

// Reusable multi-band scene recorder that recycles per-band `semantic_scene_builder`
// instances and backing byte buffers across frames so each band worker receives only
// the commands intersecting its horizontal strip.
class band_scene_recorder final {
public:
    explicit band_scene_recorder(std::uint64_t base_scene_id = 1U) noexcept
        : base_scene_id_(base_scene_id == 0U ? 1U : base_scene_id) {}

    template<class DrawBand>
    bool record_in_bands(
        std::uint32_t height,
        std::uint32_t band_count,
        std::uint64_t generation,
        DrawBand&& draw_band,
        std::optional<std::pair<std::int32_t, std::int32_t>> dirty_rows = std::nullopt,
        std::uint32_t align = 16U,
        std::uint32_t min_band_height = 64U) {
        recorded_descriptors_.clear();
        if (height == 0U || generation == 0U) {
            return false;
        }
        const auto splits = compute_band_splits(height, band_count, align, min_band_height);
        const auto active = active_bands_for_dirty_rows(splits, dirty_rows);
        const std::size_t total_bands = splits.size() > 1U ? (splits.size() - 1U) : 0U;
        while (builders_.size() < total_bands) {
            const std::uint64_t id = base_scene_id_ + static_cast<std::uint64_t>(builders_.size());
            builders_.push_back(std::make_unique<semantic_scene_builder>(id, generation));
            streams_.emplace_back();
        }
        recorded_descriptors_.reserve(active.size());
        for (const auto& band : active) {
            const std::size_t idx = band.band_index;
            auto& builder = *builders_[idx];
            const std::uint64_t id = base_scene_id_ + static_cast<std::uint64_t>(idx);
            if (!builder.reset(id, generation)) {
                recorded_descriptors_.clear();
                return false;
            }
            if (!draw_band(band, builder)) {
                recorded_descriptors_.clear();
                return false;
            }
            const std::size_t needed = builder.required_stream_size();
            auto& buf = streams_[idx];
            buf.resize(needed);
            std::size_t written = 0U;
            if (!builder.build_into(buf, written)) {
                recorded_descriptors_.clear();
                return false;
            }
            buf.resize(written);
            progpu_native_scene_band desc{};
            desc.struct_size = sizeof(progpu_native_scene_band);
            desc.flags = 0U;
            desc.y0 = band.y0;
            desc.y1 = band.y1;
            desc.stream = buf.data();
            desc.stream_size = buf.size();
            desc.scene_id = id;
            desc.generation = generation;
            recorded_descriptors_.push_back(desc);
        }
        return true;
    }

    std::span<const progpu_native_scene_band> bands() const noexcept {
        return recorded_descriptors_;
    }

private:
    std::uint64_t base_scene_id_ = 1U;
    std::vector<std::unique_ptr<semantic_scene_builder>> builders_;
    std::vector<std::vector<std::byte>> streams_;
    std::vector<progpu_native_scene_band> recorded_descriptors_;
};

} // namespace progpu::native

#endif
