#pragma once

// Internal engine ownership is compiled only after the selected WebGPU C
// header and ProGPU dispatch compatibility layer have declared WGPU handles.
#include "progpu_native.h"
#include "progpu_native_buffer_capacity.hpp"
#include "progpu_native_compute_trace.hpp"
#include "progpu_native_geometry_base.hpp"
#include "progpu_native_geometry_spline.hpp"
#include "progpu_native_glyph_outline_registry.hpp"
#include "progpu_native_glyph_raster_identity.hpp"
#include "progpu_native_path_atlas_cache.hpp"
#include "progpu_native_gpu_records.hpp"
#include "progpu_native_mask_uniform_slots.hpp"
#include "progpu_native_semantic_effect_cache.hpp"
#include "progpu_native_semantic_group_pages.hpp"
#include "progpu_native_semantic_budget.hpp"
#include "progpu_native_semantic_identity.hpp"
#include "progpu_native_semantic_text_style.hpp"
#include "progpu_webgpu_compat.hpp"
#include "progpu_native_pipeline_cache.hpp"
#include "progpu_native_group_tree.hpp"
#include "progpu_native_semantic_draw_bounds.hpp"
#include "progpu_native_semantic_replay.hpp"
#include "progpu_native_semantic_state.hpp"
#include "progpu_native_semantic_span_commands.hpp"
#include "progpu_native_submission_resources.hpp"
#include "progpu_native_webgpu_resources.hpp"
#include "progpu_native_memory_inventory.hpp"
#include "progpu_native_rhi.hpp"
#include "progpu_native_worker_pool.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <limits>
#include <memory>
#include <string>
#include <thread>
#include <unordered_map>
#include <utility>
#include <vector>

using progpu::native::gpu_drop_shadow_params;
using progpu::native::gpu_advanced_blend_sampling_uniforms;
using progpu::native::gpu_gaussian_blur_params;
using progpu::native::gpu_glyph_instance;
using progpu::native::gpu_group_blend_uniforms;
using progpu::native::gpu_mask_sampling_uniforms;
using progpu::native::gpu_mask_chain_uniforms;
using progpu::native::gpu_uniforms;
using progpu::native::initial_index_buffer_size;
using progpu::native::initial_vertex_buffer_size;
using progpu::native::native_glyph_raster;
using progpu::native::native_initial_atlas_size;
using progpu::native::native_path_raster;
using progpu::native::vector_vertex;

// The reference counting of the handles a span command list names.
struct semantic_span_handle_ops final {
    using handle_kind = progpu::native::span_commands::handle_kind;

    static void retain(handle_kind kind, std::uintptr_t handle) noexcept {
        switch (kind) {
            case handle_kind::pipeline:
                wgpuRenderPipelineAddRef(
                    reinterpret_cast<WGPURenderPipeline>(handle));
                break;
            case handle_kind::bind_group:
                wgpuBindGroupAddRef(
                    reinterpret_cast<WGPUBindGroup>(handle));
                break;
            case handle_kind::buffer:
                wgpuBufferAddRef(reinterpret_cast<WGPUBuffer>(handle));
                break;
        }
    }

    static void release(handle_kind kind, std::uintptr_t handle) noexcept {
        switch (kind) {
            case handle_kind::pipeline:
                wgpuRenderPipelineRelease(
                    reinterpret_cast<WGPURenderPipeline>(handle));
                break;
            case handle_kind::bind_group:
                wgpuBindGroupRelease(
                    reinterpret_cast<WGPUBindGroup>(handle));
                break;
            case handle_kind::buffer:
                wgpuBufferRelease(reinterpret_cast<WGPUBuffer>(handle));
                break;
        }
    }

    static void release_bundle(std::uintptr_t bundle) noexcept {
        wgpuRenderBundleRelease(reinterpret_cast<WGPURenderBundle>(bundle));
    }
};

using semantic_span_command_store =
    progpu::native::span_commands::command_store<semantic_span_handle_ops>;
using semantic_span_bundle_cache =
    progpu::native::span_commands::kept_bundle_cache<
        semantic_span_handle_ops>;

// A scene an engine keeps for a target while another scene is the active one.
struct semantic_retained_scene {
    std::vector<std::byte> snapshot;
    std::uint64_t id = 0U;
    std::uint64_t generation = 0U;
    std::uint64_t hash = 0U;
    std::uint64_t resource_scope = 0U;
    std::uint64_t last_use = 0U;
    progpu::native::semantic::semantic_content_hashes hashes{};
    progpu_native_scene_header header{};
    progpu_native_scene_metrics metrics{};
};

enum class semantic_pending_draw_kind : std::uint8_t {
    none,
    analytic,
    solid_box,
    stroke,
    monotone_area,
    path,
    glyph,
    image,
    layer_composite,
};

struct semantic_pending_image {
    std::uint32_t index = 0U;
    std::uint32_t first_vertex = 0U;
    std::uint32_t quad_count = 0U;
};

struct semantic_layer_composite_draw {
    std::uint32_t source_layer = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t first_vertex = 0U;
    std::uint32_t quad_count = 1U;
    std::uint32_t blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    bool composite_nearest = false;
    bool target_ignores_alpha = false;
    bool linear_byte_opacity = false;
    bool has_bounds = false;
    float bounds_min[2]{};
    float bounds_max[2]{};
};

struct semantic_pending_batch {
    semantic_pending_draw_kind kind = semantic_pending_draw_kind::none;
    bool bounded = false;
    bool batched = false;
    std::uint32_t key = 0U;
    std::uint32_t state = 0U;
    progpu::native::draw_bounds::pixel_bounds bounds{};
    progpu::native::semantic::scissor draw_scissor{};
    union {
        semantic_analytic_draw analytic;
        semantic_solid_box_draw solid_box;
        semantic_stroke_draw stroke;
        semantic_monotone_area_draw monotone_area;
        semantic_path_draw path;
        semantic_glyph_draw glyph;
        semantic_pending_image image;
        semantic_layer_composite_draw layer_composite;
    };

    semantic_pending_batch() noexcept : analytic{} {}
};

// What render_scene compiles from a scene: the family pages, the spans of the root pass
// with their command lists and bundles, and the draw ranges of the path and glyph pages.
// The engine reaches it through `progpu_native_engine::compiled`, which points at the
// engine's own instance; a retained group compiled on its own will own one of its own
// (docs/native/retained-groups.md, stage 2 of #470).
template<typename T>
struct no_init_allocator : std::allocator<T> {
    using std::allocator<T>::allocator;
    template<typename U>
    struct rebind { using other = no_init_allocator<U>; };
    template<typename U>
    void construct(U*) noexcept {
        static_assert(std::is_trivially_copyable_v<U> && std::is_trivially_destructible_v<U>);
    }
    template<typename U, typename First, typename... Rest>
    void construct(U* ptr, First&& first, Rest&&... rest) {
        ::new (static_cast<void*>(ptr)) U(std::forward<First>(first), std::forward<Rest>(rest)...);
    }
};

struct semantic_compiled_scene {
    // The content hashes of the scene the pages were compiled from.
    progpu::native::semantic::semantic_content_hashes hashes{};
    // The pages of the groups of this frame, and the plan hash mixed into the content
    // hashes above, as the compiled family pages depend on where their groups are.
    progpu::native::semantic::group_page_plan group_plan;
    std::uint64_t group_plan_applied = 0U;
    progpu::native::semantic::semantic_brush_page brush_cache;
    progpu::native::semantic::semantic_text_style_page text_style_cache;
    semantic_analytic_page analytic_cache;
    semantic_path_page path_cache;
    semantic_glyph_page glyph_cache;
    semantic_glyph_key_frame glyph_keys;
    semantic_image_page image_cache;
    // Small FIFO bounded independently of page-owned picture snapshots.
    std::vector<std::shared_ptr<semantic_picture_backing>> picture_cache;
    semantic_3d_page scene_3d_cache;
    std::vector<semantic_render_bundle_span> render_bundle_spans;
    // The command lists of the spans above that have no bundle, and the
    // bundles kept across scene updates for the lists that repeat.
    semantic_span_command_store span_commands;
    semantic_span_bundle_cache span_bundles;
    // True until the compiled spans were drawn again unchanged once: that
    // frame turns the lists worth a bundle into bundles.
    bool span_promotion_pending = false;
    std::vector<semantic_effect_dispatch> effect_dispatches;
    bool render_bundle_valid = false;
    std::uint64_t render_bundle_scene_hash = 0U;
    float render_bundle_dpi_scale = 0.0F;
    std::uint32_t render_bundle_width = 0U;
    std::uint32_t render_bundle_height = 0U;
    std::uint32_t render_bundle_draw_call_count = 0U;
    std::uint32_t render_bundle_family_switch_count = 0U;
    bool render_bundle_uses_layer_vertices = false;
    std::uint64_t render_bundle_layer_vertex_generation = 0U;
    std::uint32_t render_bundle_layer_allocation_count = 0U;
    // The ranges of the path and glyph pages that the spans draw.
    bool path_draw_active = false;
    std::uint32_t path_first_index = 0U;
    std::uint32_t path_index_count = 0U;
    std::uint64_t path_gpu_scene_hash = 0U;
    bool glyph_draw_active = false;
    std::uint32_t glyph_first_instance = 0U;
    std::uint32_t glyph_instance_count = 0U;
    std::uint64_t glyph_gpu_scene_hash = 0U;
    // The GPU data of the families, with what the CPU keeps of it: the materials of the
    // analytic and path families and of the text styles, with the bind groups that name
    // them; the vertices and indices of the vector and path families; the glyph
    // instances. Each compiled scene owns its own, so that compiling one leaves the
    // others' as they were (#471). The atlases and the pipelines stay with the engine.
    WGPUBuffer analytic_brush_buffer = nullptr;
    std::uint64_t analytic_brush_buffer_size = 0U;
    WGPUBuffer analytic_gradient_buffer = nullptr;
    std::uint64_t analytic_gradient_buffer_size = 0U;
    std::uint64_t analytic_material_owner_hash = 0U;
    WGPUBindGroup analytic_uniform_bind_group = nullptr;
    WGPUBuffer text_style_buffer = nullptr;
    std::uint64_t text_style_buffer_size = 0U;
    std::uint64_t text_style_owner_hash = 0U;
    WGPUBindGroup text_uniform_bind_group = nullptr;
    WGPUBuffer text_vertex_buffer = nullptr;
    // What the buffer holds, so that new instances write what changed.
    progpu::native::range_upload_mirror text_vertex_mirror;
    std::uint64_t text_vertex_buffer_size = 0U;
    WGPUBuffer vertex_buffer = nullptr;
    WGPUBuffer index_buffer = nullptr;
    std::uint64_t vertex_buffer_size = 0U;
    std::uint64_t index_buffer_size = 0U;
    WGPUBuffer path_vertex_buffer = nullptr;
    WGPUBuffer path_index_buffer = nullptr;
    // What the two buffers hold, so that a new payload writes what changed.
    progpu::native::range_upload_mirror path_vertex_mirror;
    progpu::native::range_upload_mirror path_index_mirror;
    std::uint64_t path_vertex_buffer_size = 0U;
    std::uint64_t path_index_buffer_size = 0U;
    std::vector<progpu::native::vector_vertex> vertices;
    std::vector<std::uint32_t> indices;
    std::vector<std::uint32_t> primitive_brush_indices;
    std::vector<std::uint32_t> polyline_brush_indices;
    std::vector<std::uint32_t> spline_brush_indices;
    std::vector<std::size_t> spline_segment_counts;
    std::vector<std::byte> brush_bytes;
    std::uint32_t geometry_content_revision = 0U;
    float geometry_opacity = 1.0F;
    std::uint64_t geometry_payload_hash = 0U;
    bool geometry_cache_valid = false;
    bool geometry_gpu_cache_valid = false;
    std::vector<progpu::native::vector_vertex> path_vertices;
    std::vector<std::uint32_t> path_indices;
    // The indices of the analytic and path draws the spans batch out of drawing
    // order (each batch's draws gathered in the order they are drawn), with the
    // buffers the spans' command lists read them from. Each holds at most the
    // indices of its family's page.
    std::vector<std::uint32_t> batched_analytic_indices;
    std::vector<std::uint32_t> batched_path_indices;
    WGPUBuffer batched_analytic_index_buffer = nullptr;
    WGPUBuffer batched_path_index_buffer = nullptr;
    std::uint64_t batched_analytic_index_capacity = 0U;
    std::uint64_t batched_path_index_capacity = 0U;
    progpu::native::range_upload_mirror batched_analytic_index_mirror;
    progpu::native::range_upload_mirror batched_path_index_mirror;
    // The same for the instances of glyph draws (each instance is one glyph).
    std::vector<gpu_glyph_instance> batched_glyph_instances;
    WGPUBuffer batched_glyph_buffer = nullptr;
    std::uint64_t batched_glyph_capacity = 0U;
    progpu::native::range_upload_mirror batched_glyph_mirror;
    std::vector<progpu::native::gpu_upright_glyph_instance, no_init_allocator<progpu::native::gpu_upright_glyph_instance>> upright_glyph_instances;
    bool upright_glyphs_direct = false;
    std::vector<progpu::native::gpu_upright_glyph_instance, no_init_allocator<progpu::native::gpu_upright_glyph_instance>> batched_upright_glyph_instances;
    WGPUBuffer batched_upright_glyph_buffer = nullptr;
    std::uint64_t batched_upright_glyph_capacity = 0U;
    progpu::native::range_upload_mirror batched_upright_glyph_mirror;
    // Inline storage-buffer analytic clips + compact instanced solid-box and stroke pages.
    std::vector<progpu::native::gpu_mask_sampling_uniforms> inline_analytic_clips;
    WGPUBuffer inline_analytic_clip_buffer = nullptr;
    std::uint64_t inline_analytic_clip_buffer_size = 0U;
    progpu::native::range_upload_mirror inline_analytic_clip_mirror;
    WGPUBindGroup native_fast_uniform_bind_group = nullptr;
    WGPUBindGroup native_text_clip_uniform_bind_group = nullptr;
    WGPUBuffer native_text_clip_bound_style_buffer = nullptr;
    std::vector<progpu::native::gpu_solid_box_instance> solid_box_instances;
    WGPUBuffer solid_box_buffer = nullptr;
    std::uint64_t solid_box_buffer_size = 0U;
    std::vector<progpu::native::gpu_solid_box_instance, no_init_allocator<progpu::native::gpu_solid_box_instance>> batched_solid_box_instances;
    WGPUBuffer batched_solid_box_buffer = nullptr;
    std::uint64_t batched_solid_box_capacity = 0U;
    progpu::native::range_upload_mirror batched_solid_box_mirror;
    std::vector<progpu::native::gpu_ui_batch_instance, no_init_allocator<progpu::native::gpu_ui_batch_instance>> batched_ui_batch_instances;
    WGPUBuffer batched_ui_batch_buffer = nullptr;
    std::uint64_t batched_ui_batch_capacity = 0U;
    progpu::native::range_upload_mirror batched_ui_batch_mirror;
    std::vector<progpu::native::gpu_stroke_instance, no_init_allocator<progpu::native::gpu_stroke_instance>> stroke_instances;
    WGPUBuffer stroke_buffer = nullptr;
    std::uint64_t stroke_buffer_size = 0U;
    std::vector<progpu::native::gpu_stroke_instance, no_init_allocator<progpu::native::gpu_stroke_instance>> batched_stroke_instances;
    WGPUBuffer batched_stroke_buffer = nullptr;
    std::uint64_t batched_stroke_capacity = 0U;
    progpu::native::range_upload_mirror batched_stroke_mirror;
    std::vector<progpu::native::gpu_monotone_area_instance, no_init_allocator<progpu::native::gpu_monotone_area_instance>> monotone_area_instances;
    WGPUBuffer monotone_area_buffer = nullptr;
    std::uint64_t monotone_area_buffer_size = 0U;
    std::vector<progpu::native::gpu_monotone_area_instance, no_init_allocator<progpu::native::gpu_monotone_area_instance>> batched_monotone_area_instances;
    WGPUBuffer batched_monotone_area_buffer = nullptr;
    std::uint64_t batched_monotone_area_capacity = 0U;
    progpu::native::range_upload_mirror batched_monotone_area_mirror;
    bool own_monotone_area_pending = false;
    std::vector<std::byte> path_brush_bytes;
    std::uint32_t path_content_revision = 0U;
    float path_dpi_scale = 0.0F;
    float path_opacity = 1.0F;
    std::uint64_t path_payload_hash = 0U;
    // The payload hashes are diagnostics (a frame that asks for them): a compile
    // marks them stale, and the frame that asks computes them.
    bool path_payload_hash_stale = false;
    bool path_payload_hash_brushes = false;
    bool path_cache_valid = false;
    bool path_gpu_cache_valid = false;
    std::vector<gpu_glyph_instance> glyph_instances;
    std::vector<float> glyph_source_alphas;
    std::uint32_t glyph_content_revision = 0U;
    float glyph_dpi_scale = 0.0F;
    float glyph_opacity = 1.0F;
    std::uint64_t glyph_payload_hash = 0U;
    bool glyph_payload_hash_stale = false;
    bool glyph_cache_valid = false;
    bool glyph_gpu_cache_valid = false;
    // The epoch of the glyph atlas cache the instances were built in, and the
    // atlas bind group then (compared, never bound).
    std::uint64_t glyph_atlas_epoch = 0U;
    WGPUBindGroup glyph_atlas_bind_group = nullptr;
    // The transform slot of a retained group compiled on its own (step 5 of #470):
    // the frame uniforms with the group's translation as their late transform,
    // which the bind group of the analytic family names in place of the frame's.
    // Its analytic vertices are then marked to take that transform in the vertex
    // stage, so that a translation of the group writes this buffer and encodes
    // nothing. Null for the engine's own compiled scene.
    WGPUBuffer transform_uniform_buffer = nullptr;
    bool late_translation = false;
    // The epoch of the path atlas cache the path vertices were built in and the
    // atlas bind group then, as for the glyph instances, with the texels their
    // tiles cover (counted once per path) for the cache's count of what its epoch
    // still uses. Last, so that the fields before keep their offsets.
    std::uint64_t path_atlas_epoch = 0U;
    WGPUBindGroup path_atlas_bind_group = nullptr;
    std::uint64_t path_atlas_area = 0U;
    // What the transform slot holds, when `transform_slot_valid`: the target's
    // width, height and scale and the translation, as bits. A compile that would
    // write the same skips the write (step 17).
    std::array<std::uint32_t, 5U> transform_slot_key{};
    bool transform_slot_valid = false;
    // The writes of a retained group's own buffers that its compile leaves to the
    // root pass drawn from those buffers (step 20): the root pass over the shared
    // page reads the CPU copies above, never the buffers. Each names a family whose
    // buffer may not hold its CPU copy: the brushes and stops, the text styles, the
    // analytic page, the glyph instances, the path vertices and indices
    // (`write_own_buffers`).
    bool own_brushes_pending = false;
    bool own_styles_pending = false;
    bool own_analytic_pending = false;
    bool own_analytic_indices_pending = false;
    bool own_solid_box_pending = false;
    bool own_stroke_pending = false;
    bool own_glyphs_pending = false;
    bool own_paths_pending = false;
};

// Where a group's analytic data sits in the shared page of its tree (#471), and
// what was placed there: the compile and the translation.
struct semantic_group_placement {
    std::uint64_t serial = 0U;
    float translation_x = 0.0F;
    float translation_y = 0.0F;
    std::uint32_t vertex_base = 0U;
    std::uint32_t vertex_count = 0U;
    std::uint32_t index_base = 0U;
    std::uint32_t index_count = 0U;
    std::uint32_t brush_base = 0U;
    std::uint32_t brush_count = 0U;
    std::uint32_t stop_base = 0U;
    std::uint32_t stop_count = 0U;
    std::uint32_t glyph_base = 0U;
    std::uint32_t glyph_count = 0U;
    std::uint32_t style_base = 0U;
    std::uint32_t style_count = 0U;
    // The path vertices and indices follow the analytic ones of the group in the
    // page's vertices and indices: at `vertex_base + vertex_count` and
    // `index_base + index_count`.
    std::uint32_t path_vertex_count = 0U;
    std::uint32_t path_index_count = 0U;
};

// The handles of a group's own resources that its commands name and the root pass
// over the shared page replaces with the page's, as its last compile left them.
// The per-tree loops of a frame read these instead of the compiled scene, whose
// fields span many cache lines: a frame with records walks every group of the tree.
struct semantic_group_own_handles {
    WGPUBindGroup analytic_bind_group = nullptr;
    WGPUBuffer analytic_vertex_buffer = nullptr;
    WGPUBuffer analytic_index_buffer = nullptr;
    WGPUBindGroup text_bind_group = nullptr;
    WGPUBuffer text_vertex_buffer = nullptr;
    WGPUBuffer path_vertex_buffer = nullptr;
    WGPUBuffer path_index_buffer = nullptr;
};

// The part of a group's compile that reads only the group, made ahead of the walk
// on worker threads when a frame compiles many groups (step 18 of stage 2): the
// stream of its content with a transform composed into it, its validation and its
// hashes. A compile of the group with the same content, transform, scene,
// generation and resource scope takes it instead of making it again; no compile
// of the group can come between, so its resource identities are those it was
// made from. The stream and identities are exchanged with the group's: the
// identities' memory is kept for the next time, the replaced stream is released.
struct semantic_group_prepared {
    bool ready = false;
    std::uint64_t content_hash = 0U;
    progpu_native_affine_2d transform{};
    std::uint64_t scene_id = 0U;
    std::uint64_t generation = 0U;
    std::uint64_t resource_scope = 0U;
    std::vector<std::byte> stream;
    std::vector<progpu::native::groups::resource_identity> identities;
    progpu_native_scene_header header{};
    progpu_native_scene_metrics metrics{};
    std::uint64_t hash = 0U;
    progpu::native::semantic::semantic_content_hashes hashes{};
};

// A retained group compiled on its own (stage 2 of #470): the stream of its content
// with its full transform, what render_scene reads of that stream, and the compiled
// scene it compiles into. The engine keeps one per group with content, by scene id
// and group id, while its tree is drawn by the root pass of its groups.
//
// A frame whose records change the structure of the tree visits every group of it
// in `check_tree`, the walk of `render_group_tree`, `update_group_page` and
// `walk_page_draws` (a frame of contents and transforms only visits the groups its
// records name), and the records are far apart (each holds its compiled scene):
// such a frame costs about one cache miss per group for each cache line of a
// record it reads. The fields those visits
// read therefore come first, on cache lines of their own (the record is aligned to
// them), in the order the visits read them: 232 bytes, four lines, with the
// compiled scene read only for the groups a frame compiles (and the command lists
// of its spans by `walk_page_draws`). A field read by those visits belongs here,
// not after them.
#if defined(_MSC_VER)
#pragma warning(push)
#pragma warning(disable : 4324)
#endif
struct alignas(64) semantic_group_compiled {
    // The first line holds what `check_tree` reads (`alone_hash`, `alone`,
    // `last_frame`); the walk reads up to `order_index`.
    // Whether the content of `alone_hash` can be compiled on its own
    // (`groups::compiled_alone`).
    std::uint64_t alone_hash = 0U;
    // The frame of the tree that last drew it, so that groups removed from the
    // tree are found.
    std::uint64_t last_frame = 0U;
    // What the stream was made from: the group's content and the transform composed
    // into it (its full transform, or only the linear part of it when its
    // translation is late), and the target size and scale it was compiled for.
    std::uint64_t content_hash = 0U;
    // Names this compile of the group: no other compile of any group in the engine
    // has it. The root pass knows by it that the group's commands are unchanged.
    std::uint64_t compile_serial = 0U;
    progpu_native_affine_2d transform{};
    // Whether it draws glyph runs or paths: their atlas is then checked (the epoch
    // and bind group of the glyph atlas below, those of the path atlas in its
    // compiled scene, `path_atlas_epoch` and `path_atlas_bind_group`). Either one
    // changed, the group is compiled again before it is drawn.
    bool uses_glyph_atlas = false;
    bool uses_path_atlas = false;
    bool alone = false;
    // Whether that content takes its translation late (`groups::translates_late`).
    bool late = false;
    // The translation in the transform slot, when it is late.
    float translation_x = 0.0F;
    float translation_y = 0.0F;
    std::uint32_t width = 0U;
    std::uint32_t height = 0U;
    float dpi_scale = 0.0F;
    // Its place in the tree's groups in drawing order (`order`), as the last walk
    // of the whole tree found it, for the walks of the groups a delta names.
    std::uint32_t order_index = 0U;
    // Its place in the shared page of its tree (`update_group_page`, and
    // `walk_group_draws` for its bases).
    semantic_group_placement placement;
    // The handles its last compile left in its compiled scene, which
    // `walk_group_draws` replaces with the page's.
    semantic_group_own_handles own;
    // The glyph atlas its glyph instances and commands name, when it draws glyph
    // runs: the epoch of the atlas cache whose tiles they sample and the atlas
    // bind group its commands set.
    std::uint64_t glyph_atlas_epoch = 0U;
    WGPUBindGroup text_atlas_bind_group = nullptr;

    semantic_compiled_scene scene;
    std::vector<std::byte> stream;
    std::uint64_t generation = 0U;
    std::uint64_t hash = 0U;
    progpu_native_scene_header header{};
    progpu_native_scene_metrics metrics{};
    // A resource keeps its generation while its content does not change.
    std::vector<progpu::native::groups::resource_identity> identities;
    // Its stream made ahead of the walk, when a frame compiles many groups.
    semantic_group_prepared prepared;
};
#if defined(_MSC_VER)
#pragma warning(pop)
#endif

// Commands of the root pass over the shared page under one scissor: words of the
// page's command store.
struct semantic_group_page_run {
    std::array<std::uint32_t, 4U> clip{};
    std::size_t command_offset = 0U;
    std::size_t command_count = 0U;
    std::uint32_t draw_calls = 0U;
};

// What a draw of the root pass over the shared page reads of the page: its own
// buffers or a range the batches do not move, the analytic indices, or the
// glyph instances.
enum class semantic_group_page_family : std::uint8_t {
    none,
    indices,
    glyphs,
};

// A draw of the root pass over the shared page as a group's command list writes
// it, with the page's handles in place of the group's, and its key: draws of one
// key share their state, scissor and fixed parameters and may be one batch (a
// draw that reads no page range has a key of its own). Kept with the page, so
// that a move makes the batches again without reading the groups' commands.
struct semantic_group_page_source_draw {
    progpu::native::span_commands::replay_state state{};
    std::array<std::uint32_t, 4U> clip{};
    semantic_group_page_family family = semantic_group_page_family::none;
    bool indexed = false;
    // The group's place in drawing order.
    std::uint32_t group = 0U;
    // Indexed: index count, first index (in the page), base vertex. Instanced:
    // vertex count, instance count, first vertex, first instance (in the page).
    std::uint32_t a = 0U;
    std::uint32_t b = 0U;
    std::uint32_t c = 0U;
    std::uint32_t d = 0U;
    std::uint32_t key = 0U;
};

// Where a draw of the root pass over the shared page reads its range of the
// page's analytic indices or glyph instances (`family` 1 or 2; 0 for a draw from
// buffers of its own), and where that range sits in the GPU buffer, which holds
// the ranges in the order the batches draw them.
struct semantic_group_page_draw {
    std::uint32_t group = 0U;
    std::uint8_t family = 0U;
    std::uint32_t source = 0U;
    std::uint32_t count = 0U;
    std::uint32_t target = 0U;
};

// The analytic data of the groups of one tree in pages they share (#471): the
// vertices, indices, brushes and gradient stops of every group in drawing order,
// with each group's indices, brush indices and stop offsets moved past those
// before it, and the translation of a group that takes it late added to its
// vertices. One bind group names the brushes, the stops and the frame uniforms,
// so the draws of consecutive groups join into one.
struct semantic_group_page {
    std::vector<progpu::native::vector_vertex> vertices;
    std::vector<std::uint32_t> indices;
    std::vector<progpu_native_scene_brush> brushes;
    std::vector<progpu_native_scene_gradient_stop> stops;
    WGPUBuffer vertex_buffer = nullptr;
    WGPUBuffer index_buffer = nullptr;
    WGPUBuffer brush_buffer = nullptr;
    WGPUBuffer stop_buffer = nullptr;
    std::uint64_t vertex_capacity = 0U;
    std::uint64_t index_capacity = 0U;
    std::uint64_t brush_capacity = 0U;
    std::uint64_t stop_capacity = 0U;
    WGPUBindGroup bind_group = nullptr;
    // The glyph instances and text styles of the groups that draw glyph runs, with
    // each group's style indices moved past the styles before it and the
    // translation of a group that takes it late added to its instances. One bind
    // group names the styles with the frame uniforms.
    std::vector<gpu_glyph_instance> glyphs;
    std::vector<progpu_native_scene_text_style> styles;
    WGPUBuffer glyph_buffer = nullptr;
    WGPUBuffer style_buffer = nullptr;
    std::uint64_t glyph_capacity = 0U;
    std::uint64_t style_capacity = 0U;
    WGPUBindGroup text_bind_group = nullptr;
    // The groups the page was laid out for, in drawing order.
    std::vector<const semantic_group_compiled*> layout;
    // The root pass over the page, its draws made into batches by state where the
    // groups do not overlap (`build_page_commands`).
    semantic_span_command_store commands;
    std::vector<semantic_group_page_run> runs;
    // The draws of the root pass as the groups' command lists write them.
    std::vector<semantic_group_page_source_draw> source_draws;
    // Where each draw of the root pass reads its range of the analytic indices or
    // glyph instances, in the order the batches draw them.
    std::vector<semantic_group_page_draw> draw_map;
    // Whether those GPU buffers hold the batches' order rather than the page's:
    // then they hold these copies.
    bool permuted = false;
    std::vector<std::uint32_t> batched_indices;
    std::vector<gpu_glyph_instance> batched_glyphs;
    // Whether a draw is drawn before an earlier draw of another batch because
    // their bounds do not overlap: a group that moves then writes it again,
    // unless the levels still hold with its new bounds.
    bool reordered = false;
    // The level of each draw of `source_draws` and its pixel bounds ([x0, y0,
    // x1, y1), `draw_bounded` zero for a draw without bounds), when the levels
    // were made from bounds.
    std::vector<std::uint32_t> draw_levels;
    std::vector<std::array<std::int32_t, 4U>> draw_bounds;
    std::vector<std::uint8_t> draw_bounded;
    // Ranges of one buffer a frame writes, kept for their memory.
    std::vector<std::pair<std::uint32_t, std::uint32_t>> write_ranges;
    // Whether the root pass draws from the page.
    bool valid = false;
};

// Draws of the root pass of a tree drawn from its groups under one scissor: a
// render bundle recorded from the command lists of consecutive groups, or the
// bundle a span had of its own.
struct semantic_group_root_run {
    WGPURenderBundle bundle = nullptr;
    std::array<std::uint32_t, 4U> clip{};
    std::uint32_t draw_calls = 0U;
};

// How many consecutive groups a chunk of the root pass holds. A changed group
// sends its chunk back to the command lists for a frame, and each chunk costs one
// bundle execution: 64 keeps both small for trees of a few to many thousand
// groups (32 to 128 measure the same on 1,000 groups).
inline constexpr std::size_t semantic_group_root_chunk_groups = 64U;

// Consecutive groups of the root pass, replayed as render bundles while the
// groups it holds keep their compiles. A translation written into a group's
// transform slot changes what a draw reads, not the commands, so it keeps them.
// A chunk met with other compiles is replayed from the command lists, and
// recorded as bundles the next frame that meets it unchanged.
struct semantic_group_root_chunk {
    // The compile serials of its groups, in drawing order.
    std::vector<std::uint64_t> key;
    std::vector<semantic_group_root_run> runs;
    bool recorded = false;
};

// The groups of one tree compiled on their own, and what its root pass draws.
struct semantic_group_tree_compiled {
    std::unordered_map<std::uint64_t, semantic_group_compiled> groups;
    // The groups with content, in drawing order, and the compile serial of each.
    std::vector<semantic_group_compiled*> order;
    std::vector<std::uint64_t> order_serials;
    // The root pass over `order` from the shared page, or, when the page cannot
    // hold the tree, in chunks of consecutive groups drawn from their own buffers.
    semantic_group_page page;
    std::vector<semantic_group_root_chunk> root_chunks;
    // Whether every group of the tree as it is can be drawn this way (`checked`).
    bool checked = false;
    bool alone = false;
    // Whether `order` and the compiled scenes are those of the tree as it is, for a
    // target of this size and scale, and for the glyph atlas below when a group
    // draws glyph runs.
    bool current = false;
    bool uses_glyph_atlas = false;
    std::uint64_t glyph_atlas_epoch = 0U;
    WGPUBindGroup text_atlas_bind_group = nullptr;
    bool uses_path_atlas = false;
    std::uint64_t path_atlas_epoch = 0U;
    WGPUBindGroup path_atlas_bind_group = nullptr;
    std::uint32_t width = 0U;
    std::uint32_t height = 0U;
    float dpi_scale = 0.0F;
    // What the last frame did, for the frame counters of #463.
    std::uint32_t groups_reencoded = 0U;
    std::uint32_t groups_reused = 0U;
    std::uint32_t groups_removed = 0U;
    // Of the groups reused, those whose translation alone changed: their slot was written.
    std::uint32_t groups_moved = 0U;
    std::uint64_t group_upload_bytes = 0U;
};

struct progpu_native_engine {
    progpu::native::diagnostics::compute_trace compute_trace;
    progpu::native::gpu_memory_inventory memory_inventory;
    std::thread::id owner_thread;
    progpu::native::webgpu::dispatch webgpu_dispatch{};
    // What the frames of this engine did; its dispatch table points here.
    progpu::native::frame_counters frame_counters;
    // The keys a host used (pipeline record) and its requests of the store.
    progpu::native::pipeline_cache pipelines;
    // The pipelines and shader modules of the device, shared by its engines.
    // Released after the destructor's dispatch scope, when the last engine of
    // the device goes, so the store can join its prewarm worker.
    std::shared_ptr<progpu::native::device_pipeline_store> pipeline_store;
    // Incremental owner-thread prewarm state (used on single-threaded hosts such as browser WASM).
    std::vector<progpu::native::pipeline_key> incremental_prewarm_keys;
    std::size_t incremental_prewarm_index = 0U;
    bool incremental_prewarm_initialized = false;
    // The trees of retained groups, one per scene id (docs/native/retained-groups.md).
    std::unordered_map<std::uint64_t, progpu::native::groups::tree> group_trees;
    // The scene stream of each tree as last flattened (stage 1 of #470).
    std::unordered_map<std::uint64_t, std::vector<std::byte>> group_streams;
    std::unordered_map<std::uint64_t, std::vector<progpu::native::groups::resource_identity>> group_identities;
    WGPUInstance instance = nullptr;
    WGPUDevice device = nullptr;
    WGPUQueue queue = nullptr;
    std::uint64_t max_buffer_size =
        progpu::native::portable_max_buffer_size;
    WGPUTextureFormat target_format = WGPUTextureFormat_Undefined;
    WGPUShaderModule shader = nullptr;
    WGPURenderPipeline pipeline = nullptr;
    // Picture child engines borrow the immutable vector shader/pipeline/layout
    // from their live parent. Their frame uniforms and every mutable scene
    // resource remain independently owned.
    bool borrows_shared_vector_pipeline = false;
    bool owns_solid_pipeline = false;
    bool borrows_shared_vector_shader = false;
    // The owning picture parent outlives this child. Its immutable analytic
    // pipeline and layouts may be borrowed; child resource readiness is separate.
    WGPURenderPipeline borrowed_analytic_pipeline = nullptr;
    WGPURenderPipeline analytic_pipeline = nullptr;
    WGPURenderPipeline analytic_masked_pipeline = nullptr;
    // The solid-box, gradient-box, solid-path, and opaque fill programs of semantic analytic/path draws.
    WGPURenderPipeline analytic_solid_box_pipeline = nullptr;
    WGPURenderPipeline analytic_gradient_box_pipeline = nullptr;
    WGPURenderPipeline analytic_gradient_box_masked_pipeline = nullptr;
    WGPURenderPipeline analytic_gradient_box_chain_pipeline = nullptr;
    WGPURenderPipeline analytic_solid_path_pipeline = nullptr;
    WGPURenderPipeline analytic_solid_path_masked_pipeline = nullptr;
    WGPURenderPipeline analytic_solid_path_chain_pipeline = nullptr;
    WGPURenderPipeline analytic_opaque_pipeline = nullptr;
    WGPURenderPipeline analytic_mask_chain_pipeline = nullptr;
    WGPURenderPipeline analytic_brush_mask_pipeline = nullptr;
    // Native lean instanced pipelines with inline storage-buffer analytic clipping.
    WGPUShaderModule native_solid_box_shader = nullptr;
    WGPUShaderModule native_stroke_shader = nullptr;
    WGPUShaderModule native_monotone_area_shader = nullptr;
    WGPUShaderModule native_image_clip_shader = nullptr;
    WGPUShaderModule native_text_clip_shader = nullptr;
    WGPUShaderModule native_text_upright_shader = nullptr;
    WGPUShaderModule native_ui_batch_shader = nullptr;
    WGPUShaderModule solid_rect_shader = nullptr;
    WGPUShaderModule solid_box_family_shader = nullptr;
    WGPUShaderModule gradient_box_shader = nullptr;
    WGPUShaderModule solid_path_shader = nullptr;
    WGPUShaderModule image_unmasked_shader = nullptr;
    WGPUBindGroupLayout native_fast_uniform_layout = nullptr;
    WGPUBindGroupLayout native_text_clip_uniform_layout = nullptr;
    WGPURenderPipeline native_solid_box_pipeline = nullptr;
    WGPURenderPipeline native_solid_box_opaque_pipeline = nullptr;
    WGPURenderPipeline native_stroke_pipeline = nullptr;
    WGPURenderPipeline native_monotone_area_pipeline = nullptr;
    WGPURenderPipeline native_image_clip_pipeline = nullptr;
    WGPURenderPipeline native_text_clip_pipeline = nullptr;
    WGPURenderPipeline native_text_upright_pipeline = nullptr;
    WGPURenderPipeline native_ui_batch_pipeline = nullptr;
    WGPUBindGroupLayout uniform_layout = nullptr;
    WGPUBindGroupLayout analytic_uniform_layout = nullptr;
    WGPUBindGroupLayout analytic_atlas_layout = nullptr;
    WGPUBuffer uniform_buffer = nullptr;
    WGPUBindGroup uniform_bind_group = nullptr;
    WGPUBuffer analytic_uniform_buffer = nullptr;
    // Optional one-shot present blit appended onto the next render_scene command encoder.
    WGPUTexture pending_present_copy_source = nullptr;
    WGPUTexture pending_present_copy_destination = nullptr;
    gpu_uniforms cached_uniforms{};
    gpu_uniforms cached_analytic_uniforms{};
    bool uniform_cache_valid = false;
    bool analytic_uniform_cache_valid = false;
    bool analytic_resources_ready = false;
    WGPUBindGroup analytic_atlas_bind_group = nullptr;
    WGPUSampler analytic_sentinel_sampler = nullptr;
    WGPUTexture analytic_sentinel_texture = nullptr;
    WGPUTextureView analytic_sentinel_texture_view = nullptr;
    WGPUShaderModule path_raster_shader = nullptr;
    WGPUShaderModule path_raster_fallback_shader = nullptr;
    WGPUShaderModule path_signed_winding_leaf_shader = nullptr;
    WGPUShaderModule path_signed_winding_evaluate_shader = nullptr;
    WGPUShaderModule path_signed_winding_coverage_shader = nullptr;
    WGPUComputePipeline path_raster_pipeline = nullptr;
    WGPUComputePipeline path_raster_single_path_pipeline = nullptr;
    WGPUComputePipeline path_raster_linear_path_pipeline = nullptr;
    WGPUComputePipeline path_raster_cubic_path_pipeline = nullptr;
    WGPUComputePipeline path_raster_linear_winding_pipeline = nullptr;
    WGPUComputePipeline path_raster_ordinary_pipeline = nullptr;
    WGPUComputePipeline path_split_leaf_pipeline = nullptr;
    WGPUComputePipeline path_split_signed_leaf_pipeline = nullptr;
    WGPUComputePipeline path_split_signed_rows_pipeline = nullptr;
    WGPUComputePipeline path_split_signed_coverage_pipeline = nullptr;
    WGPUComputePipeline path_split_boolean_combine_pipeline = nullptr;
    WGPUBindGroupLayout path_raster_layout = nullptr;
    WGPUPipelineLayout path_raster_pipeline_layout = nullptr;
    WGPUBindGroupLayout path_raster_fallback_layout = nullptr;
    WGPUPipelineLayout path_raster_fallback_pipeline_layout = nullptr;
    WGPURenderPipeline path_raster_fallback_linear_pipeline = nullptr;
    WGPURenderPipeline path_raster_fallback_cubic_pipeline = nullptr;
    WGPURenderPipeline path_raster_fallback_single_pipeline = nullptr;
    WGPURenderPipeline path_raster_fallback_ordinary_pipeline = nullptr;
    WGPURenderPipeline path_raster_fallback_signed_pipeline = nullptr;
    WGPURenderPipeline path_raster_fallback_linear_winding_pipeline = nullptr;
    // The pass that writes the coverage of many rasters into the path atlas with
    // one draw (ensure_path_scatter_pipeline).
    WGPUShaderModule path_scatter_shader = nullptr;
    WGPUBindGroupLayout path_scatter_layout = nullptr;
    WGPUPipelineLayout path_scatter_pipeline_layout = nullptr;
    WGPURenderPipeline path_scatter_pipeline = nullptr;
    WGPUSampler path_atlas_sampler = nullptr;
    WGPUTexture path_atlas_texture = nullptr;
    WGPUTextureView path_atlas_texture_view = nullptr;
    WGPUBindGroup path_atlas_bind_group = nullptr;
    std::uint32_t path_atlas_size = native_initial_atlas_size;
    std::uint32_t path_atlas_generation = 0U;
    WGPUShaderModule glyph_raster_shader = nullptr;
    progpu::native::rgb_glyph_pipeline_resources rgb_glyph_pipelines;
    progpu::native::binary_glyph_pipeline_resources binary_glyph_pipelines;
    progpu::native::target_clear_pipeline_resources target_clear_pipelines;
    WGPUComputePipeline glyph_raster_pipeline = nullptr;
    WGPUBindGroupLayout glyph_raster_layout = nullptr;
    WGPUPipelineLayout glyph_raster_pipeline_layout = nullptr;
    WGPURenderPipeline glyph_raster_fallback_pipeline = nullptr;
    WGPUBindGroupLayout glyph_raster_fallback_layout = nullptr;
    WGPUPipelineLayout glyph_raster_fallback_pipeline_layout = nullptr;
    WGPUShaderModule text_shader = nullptr;
    WGPURenderPipeline text_pipeline = nullptr;
    WGPURenderPipeline text_masked_pipeline = nullptr;
    WGPURenderPipeline text_mask_chain_pipeline = nullptr;
    WGPUBindGroupLayout text_uniform_layout = nullptr;
    WGPUBindGroupLayout text_atlas_layout = nullptr;
    WGPUSampler glyph_atlas_sampler = nullptr;
    WGPUTexture glyph_atlas_texture = nullptr;
    WGPUTextureView glyph_atlas_texture_view = nullptr;
    WGPUTexture color_glyph_atlas_texture = nullptr;
    WGPUTextureView color_glyph_atlas_texture_view = nullptr;
    WGPUBindGroup text_atlas_bind_group = nullptr;
    WGPUShaderModule glyph_paint_shader = nullptr;
    WGPURenderPipeline glyph_paint_pipeline = nullptr;
    WGPURenderPipeline glyph_paint_masked_pipeline = nullptr;
    WGPURenderPipeline glyph_paint_chain_pipeline = nullptr;
    WGPURenderPipeline glyph_paint_straight_pipeline = nullptr;
    WGPURenderPipeline glyph_paint_straight_masked_pipeline = nullptr;
    WGPURenderPipeline glyph_paint_straight_chain_pipeline = nullptr;
    WGPUBindGroupLayout glyph_paint_uniform_layout = nullptr;
    WGPUBindGroupLayout glyph_paint_texture_layout = nullptr;
    WGPUBindGroupLayout glyph_paint_empty_mask_layout = nullptr;
    WGPUBindGroup glyph_paint_empty_mask_bind_group = nullptr;
    WGPUBuffer glyph_paint_buffer = nullptr;
    std::uint64_t glyph_paint_buffer_size = 0U;
    std::uint64_t glyph_paint_owner_hash = 0U;
    std::uint64_t glyph_paint_storage_limit = 0U;
    std::uint64_t glyph_paint_max_buffer_size = 0U;
    std::uint32_t glyph_paint_texture_limit = 0U;
    std::vector<semantic_glyph_paint_uniform_binding> glyph_paint_uniform_bindings;
    std::vector<semantic_glyph_paint_texture_binding> glyph_paint_texture_bindings;
    std::uint32_t glyph_atlas_size = native_initial_atlas_size;
    std::uint32_t color_glyph_atlas_size = 0U;
    std::uint64_t color_glyph_atlas_owner_hash = 0U;
    std::uint32_t glyph_atlas_generation = 0U;
    std::uint32_t glyph_atlas_growth_count = 0U;
    // What the uploads of frames that capture their stages cost. Null on every other
    // frame, which then pays nothing for it.
    progpu::native::range_upload_counters upload_counters;
    progpu::native::range_upload_counters* counted_uploads = nullptr;
    std::array<progpu_native_point, 101U> spline_sampled_points{};
    std::vector<progpu::native::spline_homogeneous_point> spline_work;
    std::vector<native_path_raster> path_rasters;
    bool semantic_path_materials_active = false;
    std::vector<native_glyph_raster> glyph_rasters;
    // The coverage the scene path keeps in the atlas across raster rebuilds.
    progpu::native::glyph_atlas_cache glyph_atlas_cache;
    // Raster identity is independent of positioned instances and scene revision.
    // Own the validated bytes: callers may replace or mutate their next batch.
    std::vector<progpu_native_glyph_outline> glyph_raster_outlines;
    std::vector<progpu_native_path_segment> glyph_raster_segments;
    // The registry serials of the retained outlines (zero: segments above).
    std::vector<std::uint64_t> glyph_raster_entries;
    // The outlines registered by key. Never null. The picture child engine and
    // a replacement engine after device loss hold the same registry.
    std::shared_ptr<progpu::native::glyph_outline_registry> glyph_outlines =
        std::make_shared<progpu::native::glyph_outline_registry>();
    std::uint32_t glyph_raster_generation = 0U;
    float glyph_raster_dpi_scale = 0.0F;
    bool glyph_raster_cache_valid = false;
    WGPUShaderModule image_shader = nullptr;
    bool image_bindings_ready = false;
    WGPURenderPipeline image_pipeline = nullptr;
    WGPURenderPipeline image_mask_pipeline = nullptr;
    WGPURenderPipeline image_straight_mask_pipeline = nullptr;
    WGPURenderPipeline image_color_matrix_pipeline = nullptr;
    WGPURenderPipeline image_masked_color_matrix_pipeline = nullptr;
    WGPURenderPipeline image_mask_chain_pipeline = nullptr;
    WGPURenderPipeline image_mask_chain_color_matrix_pipeline = nullptr;
    WGPUShaderModule image_effect_shader = nullptr;
    WGPURenderPipeline image_effect_pipeline = nullptr;
    WGPURenderPipeline image_effect_mask_chain_pipeline = nullptr;
    WGPUBindGroupLayout image_uniform_layout = nullptr;
    WGPUBindGroupLayout image_texture_layout = nullptr;
    WGPUBindGroupLayout image_mask_layout = nullptr;
    WGPUBindGroupLayout image_effect_uniform_layout = nullptr;
    WGPUBindGroupLayout image_effect_texture_layout = nullptr;
    WGPUShaderModule semantic_image_blur_shader = nullptr;
    WGPURenderPipeline semantic_image_blur_pipeline = nullptr;
    WGPUBindGroupLayout semantic_image_blur_layout = nullptr;
    WGPUShaderModule semantic_image_blur_unfilterable_shader = nullptr;
    WGPURenderPipeline semantic_image_blur_unfilterable_pipeline = nullptr;
    WGPUBindGroupLayout semantic_image_blur_unfilterable_layout = nullptr;
    WGPUBindGroupLayout semantic_mask_chain_layout = nullptr;
    WGPUBuffer image_uniform_buffer = nullptr;
    WGPUBindGroup image_uniform_bind_group = nullptr;
    WGPUSampler image_nearest_sampler = nullptr;
    WGPUSampler image_linear_sampler = nullptr;
    WGPUSampler image_mipmap_sampler = nullptr;
    std::array<WGPUSampler, 6U> image_filtered_samplers{};
    std::array<WGPUSampler, 15U> image_anisotropic_samplers{};
    std::array<WGPUSampler, 11U * 17U * 9U>
        image_addressed_samplers{};
    WGPUTexture image_texture = nullptr;
    WGPUTextureView image_texture_view = nullptr;
    WGPUBindGroup image_texture_bind_group = nullptr;
    std::uint32_t image_binding_sampling =
        std::numeric_limits<std::uint32_t>::max();
    std::uint32_t image_binding_max_anisotropy = 0U;
    WGPUTextureView image_mask_view = nullptr;
    WGPUBuffer image_mask_uniform_buffer = nullptr;
    WGPUBindGroup image_mask_nearest_bind_group = nullptr;
    WGPUBindGroup image_mask_linear_bind_group = nullptr;
    WGPUBuffer image_vertex_buffer = nullptr;
    WGPUBuffer image_index_buffer = nullptr;
    std::array<progpu::native::vector_vertex, 4U> image_vertices{};
    gpu_uniforms cached_image_uniforms{};
    std::uint32_t image_revision = 0U;
    std::uint32_t image_content_revision = 0U;
    std::uint32_t image_compiled_sampling =
        std::numeric_limits<std::uint32_t>::max();
    float image_compiled_cubic_b = 0.0F;
    float image_compiled_cubic_c = 0.5F;
    float image_draw_opacity = 1.0F;
    std::uint32_t image_width = 0U;
    std::uint32_t image_height = 0U;
    std::uint32_t image_texture_generation = 0U;
    std::uint32_t image_mask_revision = 0U;
    std::uint32_t image_mask_width = 0U;
    std::uint32_t image_mask_height = 0U;
    gpu_mask_sampling_uniforms cached_image_mask_uniforms{};
    bool image_mask_uniform_cache_valid = false;
    bool image_source_is_external = false;
    std::uint64_t image_payload_hash = 0U;
    bool image_uniform_cache_valid = false;
    bool image_cache_valid = false;
    bool image_gpu_cache_valid = false;
    bool layer_bindings_ready = false;
    WGPURenderPipeline layer_composite_pipeline = nullptr;
    WGPURenderPipeline layer_mask_pipeline = nullptr;
    std::array<WGPURenderPipeline, 4U> layer_coverage_pipelines{};
    std::array<WGPURenderPipeline, 4U> layer_linear_byte_opacity_pipelines{};
    std::array<WGPURenderPipeline, PROGPU_NATIVE_BLEND_MODULATE + 1U>
        layer_rgb_blend_pipelines{};
    std::array<WGPURenderPipeline, PROGPU_NATIVE_BLEND_MODULATE + 1U>
        layer_rgb_mask_blend_pipelines{};
    std::array<WGPURenderPipeline, PROGPU_NATIVE_BLEND_MODULATE + 1U>
        layer_blend_pipelines{};
    std::array<WGPURenderPipeline, PROGPU_NATIVE_BLEND_MODULATE + 1U>
        layer_mask_blend_pipelines{};
    bool layer_mask_bindings_ready = false;
    WGPUBindGroupLayout layer_mask_layout = nullptr;
    WGPUBuffer layer_mask_uniform_buffer = nullptr;
    WGPUTexture layer_mask_dummy_texture = nullptr;
    WGPUTextureView layer_mask_dummy_view = nullptr;
    WGPUBindGroup layer_analytic_mask_bind_group = nullptr;
    WGPUTextureView layer_external_mask_view = nullptr;
    WGPUBindGroup layer_external_mask_nearest_bind_group = nullptr;
    WGPUBindGroup layer_external_mask_linear_bind_group = nullptr;
    std::uint32_t layer_external_mask_width = 0U;
    std::uint32_t layer_external_mask_height = 0U;
    std::uint32_t layer_mask_bind_group_generation = 0U;
    // The uniforms of the analytic masks of clip spans: pages of slots, one
    // buffer per page and one bind group per slot, see
    // progpu_native_mask_uniform_slots.hpp.
    progpu::native::mask_slots::slot_table layer_mask_slots;
    std::vector<WGPUBuffer> layer_mask_slot_pages;
    std::vector<WGPUBindGroup> layer_mask_slot_bind_groups;
    gpu_mask_sampling_uniforms cached_layer_mask_uniforms{};
    bool layer_mask_uniform_cache_valid = false;
    WGPUShaderModule group_blend_shader = nullptr;
    WGPURenderPipeline group_blend_pipeline = nullptr;
    WGPUBindGroupLayout group_blend_layout = nullptr;
    WGPUBuffer group_blend_uniform_buffer = nullptr;
    WGPUTexture group_blend_source_texture = nullptr;
    WGPUTextureView group_blend_source_view = nullptr;
    WGPUBindGroup group_blend_bind_group = nullptr;
    gpu_group_blend_uniforms cached_group_blend_uniforms{};
    std::uint32_t group_blend_source_width = 0U;
    std::uint32_t group_blend_source_height = 0U;
    std::uint32_t group_blend_source_texture_generation = 0U;
    std::uint32_t group_blend_source_allocation_count = 0U;
    std::uint64_t group_blend_source_signature = 0U;
    bool group_blend_uniform_cache_valid = false;
    bool group_blend_source_cache_valid = false;
    WGPUShaderModule clip_compose_shader = nullptr;
    WGPURenderPipeline clip_path_pipeline = nullptr;
    WGPURenderPipeline clip_compose_pipeline = nullptr;
    WGPURenderPipeline sampled_mask_compose_pipeline = nullptr;
    WGPUBindGroupLayout clip_compose_layout = nullptr;
    WGPUSampler clip_sampler = nullptr;
    WGPUTexture clip_atlas_texture = nullptr;
    WGPUTextureView clip_atlas_view = nullptr;
    WGPUBindGroup clip_path_bind_group = nullptr;
    std::uint32_t clip_atlas_size = native_initial_atlas_size;
    std::uint32_t clip_atlas_generation = 0U;
    WGPUTexture clip_node_texture = nullptr;
    WGPUTextureView clip_node_view = nullptr;
    std::array<WGPUTexture, 2U> clip_accumulation_textures{};
    std::array<WGPUTextureView, 2U> clip_accumulation_views{};
    std::array<WGPUBindGroup, 2U> clip_compose_bind_groups{};
    std::array<WGPUBindGroup, 2U> layer_clip_mask_bind_groups{};
    WGPUBuffer clip_compose_uniform_buffer = nullptr;
    std::uint64_t clip_compose_uniform_buffer_size = 0U;
    WGPUBuffer clip_vertex_buffer = nullptr;
    WGPUBuffer clip_index_buffer = nullptr;
    std::uint64_t clip_vertex_buffer_size = 0U;
    std::uint64_t clip_index_buffer_size = 0U;
    std::uint32_t clip_width = 0U;
    std::uint32_t clip_height = 0U;
    std::uint32_t clip_texture_generation = 0U;
    std::uint32_t clip_cached_revision = 0U;
    float clip_cached_dpi_scale = 0.0F;
    std::uint32_t clip_final_index = 0U;
    bool clip_cache_valid = false;
    WGPUShaderModule effect_blur_horizontal_shader = nullptr;
    std::vector<std::shared_ptr<semantic_shader_program>> semantic_shader_programs;
    WGPUShaderModule effect_blur_vertical_shader = nullptr;
    WGPUShaderModule effect_raster_shader = nullptr;
    WGPUComputePipeline effect_blur_horizontal_pipeline = nullptr;
    WGPUComputePipeline effect_blur_vertical_pipeline = nullptr;
    WGPURenderPipeline effect_blur_horizontal_render_pipeline = nullptr;
    WGPURenderPipeline effect_blur_vertical_render_pipeline = nullptr;
    WGPURenderPipeline effect_drop_shadow_render_pipeline = nullptr;
    WGPUBindGroupLayout effect_blur_layout = nullptr;
    WGPUBuffer effect_blur_horizontal_uniform_buffer = nullptr;
    WGPUBuffer effect_blur_vertical_uniform_buffer = nullptr;
    std::array<WGPUTexture, 2U> effect_textures{};
    std::array<WGPUTextureView, 2U> effect_texture_views{};
    WGPUBindGroup effect_blur_horizontal_bind_group = nullptr;
    WGPUBindGroup effect_blur_vertical_bind_group = nullptr;
    WGPUBindGroup effect_output_bind_group = nullptr;
    WGPUShaderModule effect_drop_shadow_shader = nullptr;
    WGPUComputePipeline effect_drop_shadow_pipeline = nullptr;
    WGPUBindGroupLayout effect_drop_shadow_layout = nullptr;
    WGPUBuffer effect_drop_shadow_uniform_buffer = nullptr;
    WGPUBindGroup effect_drop_shadow_bind_group = nullptr;
    WGPUBindGroup effect_drop_shadow_output_bind_group = nullptr;
    std::array<WGPUTexture, 3U> effect_chain_textures{};
    std::array<WGPUTextureView, 3U> effect_chain_texture_views{};
    std::array<WGPUBindGroup, 3U> effect_chain_output_bind_groups{};
    std::array<WGPUBuffer, PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        effect_chain_blur_horizontal_uniform_buffers{};
    std::array<WGPUBuffer, PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        effect_chain_blur_vertical_uniform_buffers{};
    std::array<WGPUBuffer, PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        effect_chain_drop_shadow_uniform_buffers{};
    std::array<WGPUBindGroup, PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        effect_chain_blur_horizontal_bind_groups{};
    std::array<WGPUBindGroup, PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        effect_chain_blur_vertical_bind_groups{};
    std::array<WGPUBindGroup, PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        effect_chain_drop_shadow_bind_groups{};
    std::array<gpu_gaussian_blur_params,
        PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        cached_effect_chain_blur_horizontal{};
    std::array<gpu_gaussian_blur_params,
        PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        cached_effect_chain_blur_vertical{};
    std::array<gpu_drop_shadow_params,
        PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        cached_effect_chain_drop_shadow{};
    std::array<bool, PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        effect_chain_blur_horizontal_uniform_cache_valid{};
    std::array<bool, PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        effect_chain_blur_vertical_uniform_cache_valid{};
    std::array<bool, PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        effect_chain_drop_shadow_uniform_cache_valid{};
    std::array<std::uint32_t, PROGPU_NATIVE_MAX_GROUP_EFFECTS>
        effect_chain_cached_kinds{};
    std::uint32_t effect_chain_cached_count = 0U;
    std::uint32_t effect_chain_final_texture_index = 0U;
    std::uint32_t effect_chain_width = 0U;
    std::uint32_t effect_chain_height = 0U;
    std::uint32_t effect_chain_texture_generation = 0U;
    std::uint32_t effect_chain_allocation_count = 0U;
    bool effect_chain_bindings_valid = false;
    gpu_gaussian_blur_params cached_effect_blur_horizontal{};
    gpu_gaussian_blur_params cached_effect_blur_vertical{};
    gpu_drop_shadow_params cached_effect_drop_shadow{};
    std::uint32_t effect_width = 0U;
    std::uint32_t effect_height = 0U;
    std::uint32_t effect_texture_generation = 0U;
    std::uint32_t effect_allocation_count = 0U;
    std::uint32_t effect_cached_revision = 0U;
    std::uint32_t effect_cached_content_revision = 0U;
    std::uint32_t effect_cached_kind = PROGPU_NATIVE_GROUP_EFFECT_NONE;
    float effect_cached_dpi_scale = 0.0F;
    bool effect_blur_horizontal_uniform_cache_valid = false;
    bool effect_blur_vertical_uniform_cache_valid = false;
    bool effect_drop_shadow_uniform_cache_valid = false;
    bool effect_cache_valid = false;
    WGPUBuffer layer_uniform_buffer = nullptr;
    WGPUBindGroup layer_uniform_bind_group = nullptr;
    WGPUBuffer layer_vertex_buffer = nullptr;
    WGPUBuffer layer_index_buffer = nullptr;
    WGPUTexture layer_texture = nullptr;
    WGPUTextureView layer_texture_view = nullptr;
    WGPUBindGroup layer_texture_bind_group = nullptr;
    std::array<progpu::native::vector_vertex, 4U> layer_vertices{};
    gpu_uniforms cached_layer_uniforms{};
    bool layer_uniform_cache_valid = false;
    bool layer_vertex_cache_valid = false;
    std::uint32_t layer_width = 0U;
    std::uint32_t layer_height = 0U;
    std::uint32_t layer_texture_generation = 0U;
    std::uint32_t layer_allocation_count = 0U;
    std::uint32_t layer_cached_family = 0U;
    std::uint32_t layer_cached_revision = 0U;
    float layer_cached_dpi_scale = 0.0F;
    float layer_cached_primitive_opacity = 1.0F;
    bool layer_content_cache_valid = false;
    progpu_native_layer_metrics last_layer_metrics{};
    // The scenes of other targets, kept while the byte budget allows (zero keeps
    // only the scene above, which is the engine's default). They hold their
    // stream and what was computed from it; the family pages are shared.
    std::vector<semantic_retained_scene> semantic_parked_scenes;
    std::uint64_t semantic_parked_scene_bytes = 0U;
    std::uint64_t semantic_scene_budget = 0U;
    std::uint64_t semantic_scene_clock = 0U;
    std::vector<std::byte> semantic_scene_snapshot;
    const std::byte* borrowed_scene_bytes = nullptr;
    std::size_t borrowed_scene_size = 0U;
    // Reusable per-frame level-batching scratch buffers: eliminates per-frame MALLOC_LARGE
    // alloc/free churn across band workers; released on trim_memory().
    std::vector<semantic_pending_batch> scratch_span_draws;
    std::vector<std::array<std::uint32_t, 4U>> scratch_run_sort;
    std::vector<std::uint32_t> scratch_span_levels;
    std::vector<std::array<std::uint32_t, 3U>> scratch_span_order;
    std::vector<std::uint32_t> scratch_span_group_starts;
    progpu::native::draw_bounds::level_grid scratch_level_grid;

    const std::byte* active_scene_data() const noexcept {
        return borrowed_scene_bytes != nullptr
            ? borrowed_scene_bytes
            : semantic_scene_snapshot.data();
    }
    std::size_t active_scene_size() const noexcept {
        return borrowed_scene_bytes != nullptr
            ? borrowed_scene_size
            : semantic_scene_snapshot.size();
    }
    bool has_active_scene_bytes() const noexcept {
        return active_scene_size() != 0U;
    }

    // Releases CPU scene snapshot, compiled staging vectors, upload mirrors, and
    // per-scene GPU buffers while keeping the WGPUDevice, pipelines, and atlases
    // intact for immediate reuse.
    void trim_memory() noexcept {
        if (device_lost) {
            return;
        }
        const progpu::native::webgpu::dispatch_scope dispatch_scope(&webgpu_dispatch);
        std::vector<std::byte>().swap(semantic_scene_snapshot);
        semantic_parked_scenes.clear();
        semantic_parked_scenes.shrink_to_fit();
        semantic_parked_scene_bytes = 0U;
        semantic_scene_id = 0U;
        semantic_scene_generation = 0U;
        semantic_scene_hash = 0U;
        semantic_scene_header = {};
        semantic_scene_metrics = {};

        release_compiled_scene(compiled_root);
        auto& scene = compiled_root;
        auto free_vec = [](auto& vec) noexcept {
            using Vec = std::remove_reference_t<decltype(vec)>;
            Vec().swap(vec);
        };
        free_vec(scene.vertices);
        free_vec(scene.indices);
        free_vec(scene.primitive_brush_indices);
        free_vec(scene.polyline_brush_indices);
        free_vec(scene.spline_brush_indices);
        free_vec(scene.spline_segment_counts);
        free_vec(scene.brush_bytes);
        free_vec(scene.path_vertices);
        free_vec(scene.path_indices);
        free_vec(scene.path_brush_bytes);
        free_vec(scene.batched_analytic_indices);
        free_vec(scene.batched_path_indices);
        free_vec(scene.batched_glyph_instances);
        free_vec(scene.upright_glyph_instances);
        free_vec(scene.batched_upright_glyph_instances);
        free_vec(scene.inline_analytic_clips);
        free_vec(scene.solid_box_instances);
        free_vec(scene.batched_solid_box_instances);
        free_vec(scene.batched_ui_batch_instances);
        free_vec(scene.stroke_instances);
        free_vec(scene.batched_stroke_instances);
        free_vec(scene.monotone_area_instances);
        free_vec(scene.batched_monotone_area_instances);
        free_vec(scene.glyph_instances);
        free_vec(scene.glyph_source_alphas);
        free_vec(scene.render_bundle_spans);
        free_vec(scene.effect_dispatches);
        free_vec(scene.brush_cache.brushes);
        free_vec(scene.brush_cache.gradient_stops);
        free_vec(scene.brush_cache.remapped_indices);
        free_vec(scene.brush_cache.command_draws);
        scene.brush_cache.cache_valid = false;
        free_vec(scene.text_style_cache.styles);
        free_vec(scene.text_style_cache.command_style_indices);
        scene.text_style_cache.cache_valid = false;
        free_vec(scene.analytic_cache.draws);
        free_vec(scene.analytic_cache.draw_fast_kind);
        free_vec(scene.analytic_cache.draw_fast_index);
        free_vec(scene.analytic_cache.solid_box_draws);
        free_vec(scene.analytic_cache.stroke_draws);
        scene.analytic_cache.cache_valid = false;
        free_vec(scene.path_cache.paths);
        free_vec(scene.path_cache.source_frames);
        free_vec(scene.path_cache.segments);
        free_vec(scene.path_cache.boolean_nodes);
        free_vec(scene.path_cache.brush_indices);
        free_vec(scene.path_cache.draws);
        free_vec(scene.path_cache.draw_fast_kind);
        free_vec(scene.path_cache.draw_fast_index);
        free_vec(scene.path_cache.monotone_area_draws);
        scene.path_cache.cache_valid = false;
        free_vec(scene.glyph_cache.outlines);
        free_vec(scene.glyph_cache.outline_entries);
        free_vec(scene.glyph_cache.segments);
        free_vec(scene.glyph_cache.glyphs);
        free_vec(scene.glyph_cache.style_indices);
        free_vec(scene.glyph_cache.paint_indices);
        free_vec(scene.glyph_cache.rendering_modes);
        free_vec(scene.glyph_cache.paints);
        free_vec(scene.glyph_cache.paint_resources);
        free_vec(scene.glyph_cache.color_bitmaps);
        free_vec(scene.glyph_cache.color_pixels);
        free_vec(scene.glyph_cache.color_bitmap_indices);
        free_vec(scene.glyph_cache.color_rasters);
        free_vec(scene.glyph_cache.draws);
        scene.glyph_cache.cache_valid = false;
        scene.text_vertex_mirror.trim();
        scene.path_vertex_mirror.trim();
        scene.path_index_mirror.trim();
        scene.batched_analytic_index_mirror.trim();
        scene.batched_path_index_mirror.trim();
        scene.batched_glyph_mirror.trim();
        scene.batched_upright_glyph_mirror.trim();
        scene.inline_analytic_clip_mirror.trim();
        scene.batched_solid_box_mirror.trim();
        scene.batched_ui_batch_mirror.trim();
        scene.batched_stroke_mirror.trim();
        scene.batched_monotone_area_mirror.trim();
        scene.analytic_cache.vertex_mirror.trim();
        scene.analytic_cache.index_mirror.trim();
        scene.image_cache.vertex_mirror.trim();
        scene.span_commands.trim();
        free_vec(glyph_rasters);
        free_vec(path_rasters);
        free_vec(scratch_span_draws);
        free_vec(scratch_run_sort);
        free_vec(scratch_span_levels);
        free_vec(scratch_span_order);
        free_vec(scratch_span_group_starts);
        scratch_level_grid = {};
        scene.hashes = {};

        // Drain pending GPU submissions and release transient GPU targets, staging buffers,
        // atlases, and retained group caches while keeping compiled pipelines and layouts warm.
        if (retained_raster_resources.size() != 0U || !raster_submissions.empty()) {
            if (last_submission_index != 0U) {
                (void)progpu::native::webgpu::poll_submission(
                    instance, device, queue, last_submission_index, true);
            }
            raster_submissions.clear();
            retained_raster_resources.clear();
        }
        raster_staging.clear();
        release_group_compiled();
        release_semantic_layer_resources();
        semantic_cached_layer_identities.fill(0U);
        semantic_picture_mask_cache.clear();
        semantic_picture_mask_cache.shrink_to_fit();
        semantic_picture_child_engine.reset();
        release_semantic_image_textures();
        release_semantic_external_image_bindings();

        // Release transient layer, group-blend, effect, and clip backing textures (pipelines stay warm).
        if (layer_texture_bind_group != nullptr) {
            wgpuBindGroupRelease(layer_texture_bind_group);
            layer_texture_bind_group = nullptr;
        }
        if (layer_texture_view != nullptr) {
            wgpuTextureViewRelease(layer_texture_view);
            layer_texture_view = nullptr;
        }
        if (layer_texture != nullptr) {
            wgpuTextureDestroy(layer_texture);
            wgpuTextureRelease(layer_texture);
            layer_texture = nullptr;
        }
        layer_width = 0U;
        layer_height = 0U;
        if (group_blend_bind_group != nullptr) {
            wgpuBindGroupRelease(group_blend_bind_group);
            group_blend_bind_group = nullptr;
        }
        if (group_blend_source_view != nullptr) {
            wgpuTextureViewRelease(group_blend_source_view);
            group_blend_source_view = nullptr;
        }
        if (group_blend_source_texture != nullptr) {
            wgpuTextureDestroy(group_blend_source_texture);
            wgpuTextureRelease(group_blend_source_texture);
            group_blend_source_texture = nullptr;
        }
        group_blend_source_width = 0U;
        group_blend_source_height = 0U;
        group_blend_source_cache_valid = false;

        for (auto& bg : effect_chain_drop_shadow_bind_groups) {
            if (bg != nullptr) { wgpuBindGroupRelease(bg); bg = nullptr; }
        }
        for (auto& bg : effect_chain_blur_vertical_bind_groups) {
            if (bg != nullptr) { wgpuBindGroupRelease(bg); bg = nullptr; }
        }
        for (auto& bg : effect_chain_blur_horizontal_bind_groups) {
            if (bg != nullptr) { wgpuBindGroupRelease(bg); bg = nullptr; }
        }
        for (auto& bg : effect_chain_output_bind_groups) {
            if (bg != nullptr) { wgpuBindGroupRelease(bg); bg = nullptr; }
        }
        for (auto& view : effect_chain_texture_views) {
            if (view != nullptr) { wgpuTextureViewRelease(view); view = nullptr; }
        }
        for (auto& tex : effect_chain_textures) {
            if (tex != nullptr) { wgpuTextureDestroy(tex); wgpuTextureRelease(tex); tex = nullptr; }
        }
        if (effect_drop_shadow_output_bind_group != nullptr) {
            wgpuBindGroupRelease(effect_drop_shadow_output_bind_group);
            effect_drop_shadow_output_bind_group = nullptr;
        }
        if (effect_drop_shadow_bind_group != nullptr) {
            wgpuBindGroupRelease(effect_drop_shadow_bind_group);
            effect_drop_shadow_bind_group = nullptr;
        }
        if (effect_output_bind_group != nullptr) {
            wgpuBindGroupRelease(effect_output_bind_group);
            effect_output_bind_group = nullptr;
        }
        if (effect_blur_vertical_bind_group != nullptr) {
            wgpuBindGroupRelease(effect_blur_vertical_bind_group);
            effect_blur_vertical_bind_group = nullptr;
        }
        if (effect_blur_horizontal_bind_group != nullptr) {
            wgpuBindGroupRelease(effect_blur_horizontal_bind_group);
            effect_blur_horizontal_bind_group = nullptr;
        }
        for (auto& view : effect_texture_views) {
            if (view != nullptr) { wgpuTextureViewRelease(view); view = nullptr; }
        }
        for (auto& tex : effect_textures) {
            if (tex != nullptr) { wgpuTextureDestroy(tex); wgpuTextureRelease(tex); tex = nullptr; }
        }
        effect_width = 0U;
        effect_height = 0U;
        effect_chain_width = 0U;
        effect_chain_height = 0U;
        effect_cache_valid = false;
        effect_chain_cached_count = 0U;
        effect_chain_bindings_valid = false;
        effect_chain_blur_horizontal_uniform_cache_valid.fill(false);
        effect_chain_blur_vertical_uniform_cache_valid.fill(false);
        effect_chain_drop_shadow_uniform_cache_valid.fill(false);

        for (auto& bg : layer_clip_mask_bind_groups) {
            if (bg != nullptr) { wgpuBindGroupRelease(bg); bg = nullptr; }
        }
        for (auto& bg : clip_compose_bind_groups) {
            if (bg != nullptr) { wgpuBindGroupRelease(bg); bg = nullptr; }
        }
        if (clip_path_bind_group != nullptr) {
            wgpuBindGroupRelease(clip_path_bind_group);
            clip_path_bind_group = nullptr;
        }
        for (auto& view : clip_accumulation_views) {
            if (view != nullptr) { wgpuTextureViewRelease(view); view = nullptr; }
        }
        for (auto& tex : clip_accumulation_textures) {
            if (tex != nullptr) { wgpuTextureDestroy(tex); wgpuTextureRelease(tex); tex = nullptr; }
        }
        if (clip_node_view != nullptr) {
            wgpuTextureViewRelease(clip_node_view);
            clip_node_view = nullptr;
        }
        if (clip_node_texture != nullptr) {
            wgpuTextureDestroy(clip_node_texture);
            wgpuTextureRelease(clip_node_texture);
            clip_node_texture = nullptr;
        }
        if (clip_atlas_view != nullptr) {
            wgpuTextureViewRelease(clip_atlas_view);
            clip_atlas_view = nullptr;
        }
        if (clip_atlas_texture != nullptr) {
            wgpuTextureDestroy(clip_atlas_texture);
            wgpuTextureRelease(clip_atlas_texture);
            clip_atlas_texture = nullptr;
        }
        clip_width = 0U;
        clip_height = 0U;
        clip_atlas_size = native_initial_atlas_size;
        clip_cache_valid = false;

        // Release large path and glyph coverage atlases; create_path_resources / create_glyph_resources
        // lazily recreate ONLY the textures and atlas bind groups while keeping compiled pipelines warm.
        if (path_atlas_bind_group != nullptr) {
            wgpuBindGroupRelease(path_atlas_bind_group);
            path_atlas_bind_group = nullptr;
        }
        if (path_atlas_texture_view != nullptr) {
            wgpuTextureViewRelease(path_atlas_texture_view);
            path_atlas_texture_view = nullptr;
        }
        if (path_atlas_texture != nullptr) {
            wgpuTextureDestroy(path_atlas_texture);
            wgpuTextureRelease(path_atlas_texture);
            path_atlas_texture = nullptr;
        }
        path_atlas_cache.clear();
        path_atlas_size = native_initial_atlas_size;
        ++path_atlas_generation;

        if (text_atlas_bind_group != nullptr) {
            wgpuBindGroupRelease(text_atlas_bind_group);
            text_atlas_bind_group = nullptr;
        }
        if (glyph_atlas_texture_view != nullptr) {
            wgpuTextureViewRelease(glyph_atlas_texture_view);
            glyph_atlas_texture_view = nullptr;
        }
        if (glyph_atlas_texture != nullptr) {
            wgpuTextureDestroy(glyph_atlas_texture);
            wgpuTextureRelease(glyph_atlas_texture);
            glyph_atlas_texture = nullptr;
        }
        if (color_glyph_atlas_texture_view != nullptr) {
            wgpuTextureViewRelease(color_glyph_atlas_texture_view);
            color_glyph_atlas_texture_view = nullptr;
        }
        if (color_glyph_atlas_texture != nullptr) {
            wgpuTextureDestroy(color_glyph_atlas_texture);
            wgpuTextureRelease(color_glyph_atlas_texture);
            color_glyph_atlas_texture = nullptr;
        }
        glyph_atlas_cache.clear();
        glyph_atlas_size = native_initial_atlas_size;
        color_glyph_atlas_size = 0U;
        color_glyph_atlas_owner_hash = 0U;
        glyph_raster_cache_valid = false;
        ++glyph_atlas_generation;
    }
    std::uint64_t semantic_scene_id = 0U;
    std::uint64_t semantic_scene_generation = 0U;
    // Only private picture capture replacement advances this namespace. Public
    // scene resource generations remain authoritative and are never rewritten.
    std::uint64_t semantic_resource_scope = 0U;
    std::uint64_t semantic_scene_hash = 0U;
    progpu_native_scene_header semantic_scene_header{};
    progpu_native_scene_metrics semantic_scene_metrics{};
    // Immutable picture-mask rasters have different identity and replacement
    // rules from append-only picture images. Keep their working set separate so
    // an image update cannot evict every mask that happens to share a scene id.
    std::vector<std::shared_ptr<semantic_picture_backing>>
        semantic_picture_mask_cache;
    // Picture rasters are rendered serially on the engine owner thread. Retain
    // one scratch child so its immutable pipelines survive between distinct
    // pictures instead of recompiling them for every first-use mask.
    std::unique_ptr<progpu_native_engine> semantic_picture_child_engine;
    std::vector<semantic_external_image_binding>
        semantic_external_image_bindings;
    // The textures of the images a stream carries, by their content. A host that
    // copies its bitmaps into every frame's stream, and draws one bitmap many
    // times, gets one texture for each distinct image: it is made and written
    // once and kept while frames use it. An image page holds views of these
    // textures; the textures go when no page and no frame of the last few uses
    // them (wgpu frees a texture with its last view).
    struct semantic_image_texture_key {
        std::uint64_t content_hash = 0U;
        std::uint64_t upload_bytes = 0U;
        std::uint32_t width = 0U;
        std::uint32_t height = 0U;
        std::uint32_t row_bytes = 0U;
        std::uint32_t format = 0U;
        bool operator==(const semantic_image_texture_key&) const = default;
    };
    struct semantic_image_texture_key_hash {
        std::size_t operator()(const semantic_image_texture_key& key) const noexcept {
            return static_cast<std::size_t>(key.content_hash ^ (key.upload_bytes * 0x9E3779B97F4A7C15ULL) ^
                (static_cast<std::uint64_t>(key.width) << 32U) ^ key.height ^
                (static_cast<std::uint64_t>(key.format) << 48U));
        }
    };
    struct semantic_image_texture {
        WGPUTexture texture = nullptr;
        WGPUTextureView view = nullptr;
        std::uint64_t last_frame = 0U;
    };
    std::unordered_map<semantic_image_texture_key, semantic_image_texture,
        semantic_image_texture_key_hash> semantic_image_textures;
    // Counts the frames a host renders (render_scene and submit_scene_stream calls),
    // for the age of the image textures.
    std::uint64_t semantic_image_frame = 0U;
    // The frames an image texture no frame used is kept for.
    static constexpr std::uint64_t semantic_image_texture_frames = 2U;
    WGPUShaderModule semantic_3d_shader = nullptr;
    WGPURenderPipeline semantic_line_3d_pipeline = nullptr;
    WGPURenderPipeline semantic_mesh_3d_pipeline = nullptr;
    WGPURenderPipeline semantic_mesh_strip_3d_pipeline = nullptr;
    WGPURenderPipeline semantic_mesh_edge_3d_pipeline = nullptr;
    WGPURenderPipeline semantic_mesh_occluded_edge_3d_pipeline = nullptr;
    WGPURenderPipeline semantic_mesh_front_3d_pipeline = nullptr;
    WGPURenderPipeline semantic_mesh_back_3d_pipeline = nullptr;
    WGPURenderPipeline semantic_mesh_front_strip_3d_pipeline = nullptr;
    WGPURenderPipeline semantic_mesh_back_strip_3d_pipeline = nullptr;
    WGPUBindGroupLayout semantic_3d_layout = nullptr;
    WGPUBindGroupLayout semantic_3d_material_layout = nullptr;
    WGPUPipelineLayout semantic_3d_pipeline_layout = nullptr;
    WGPUPipelineLayout semantic_line_3d_pipeline_layout = nullptr;
    WGPUSampler semantic_3d_material_sampler = nullptr;
    WGPUTexture semantic_3d_sentinel_texture = nullptr;
    WGPUTextureView semantic_3d_sentinel_view = nullptr;
    WGPUShaderModule semantic_hit_test_shader = nullptr;
    std::array<WGPUComputePipeline, 3U> semantic_hit_test_pipelines{};
    std::array<WGPUComputePipeline, 32U> semantic_hit_test_ordered_pipelines{};
    WGPUBuffer semantic_hit_test_candidates = nullptr;
    WGPUBuffer semantic_hit_test_dispatch_arguments = nullptr;
    std::uint32_t semantic_hit_test_family_mask = 0U;
    WGPUBindGroupLayout semantic_hit_test_layout = nullptr;
    WGPUPipelineLayout semantic_hit_test_pipeline_layout = nullptr;
    WGPUBindGroup semantic_hit_test_bind_group = nullptr;
    WGPUBuffer semantic_hit_test_query_buffer = nullptr;
    WGPUBuffer semantic_hit_test_node_buffer = nullptr;
    WGPUBuffer semantic_hit_test_primitive_index_buffer = nullptr;
    WGPUBuffer semantic_hit_test_primitive_buffer = nullptr;
    WGPUBuffer semantic_hit_test_result_buffer = nullptr;
    WGPUBuffer semantic_hit_test_readback_buffer = nullptr;
    WGPUShaderModule semantic_hit_test_readback_shader = nullptr;
    WGPUComputePipeline semantic_hit_test_readback_pipeline = nullptr;
    WGPUBindGroupLayout semantic_hit_test_readback_layout = nullptr;
    WGPUPipelineLayout semantic_hit_test_readback_pipeline_layout = nullptr;
    WGPUBindGroup semantic_hit_test_readback_bind_group = nullptr;
    WGPUTexture semantic_hit_test_readback_texture = nullptr;
    WGPUTextureView semantic_hit_test_readback_texture_view = nullptr;
    progpu::native::webgpu::buffer_map_read_state*
        semantic_hit_test_map_state = nullptr;
    WGPUBuffer semantic_hit_test_path_segment_buffer = nullptr;
    std::uint64_t semantic_hit_test_gpu_hash = 0U;
    std::uint64_t semantic_hit_test_next_token = 0U;
    std::uint64_t semantic_hit_test_pending_token = 0U;
    std::uint64_t semantic_hit_test_map_future = 0U;
    std::uint64_t semantic_hit_test_pending_bytes = 0U;
    std::uint32_t semantic_hit_test_primitive_count = 0U;
    std::uint32_t semantic_hit_test_node_count = 0U;
    std::uint32_t semantic_hit_test_primitive_index_count = 0U;
    std::uint32_t semantic_hit_test_path_segment_count = 0U;
    std::uint32_t semantic_hit_test_requested_result_count = 0U;
    std::vector<progpu_native_hit_test_node> semantic_hit_test_cpu_nodes;
    std::vector<std::uint32_t> semantic_hit_test_cpu_primitive_indices;
    std::vector<progpu_native_hit_test_primitive> semantic_hit_test_cpu_primitives;
    std::vector<progpu_native_path_segment> semantic_hit_test_cpu_path_segments;
    std::vector<progpu_native_hit_test_result> semantic_hit_test_cpu_results;
    bool semantic_hit_test_cpu_index_ready = false;
    bool semantic_hit_test_cpu_results_ready = false;
    std::array<semantic_layer_slot,
        progpu::native::semantic::layer_slot_count> semantic_layer_slots{};
    std::array<std::uint64_t,
        progpu::native::semantic::max_cached_layers>
        semantic_cached_layer_identities{};
    semantic_layer_slot semantic_root_slot{};
    semantic_layer_slot semantic_advanced_source_slot{};
    semantic_layer_slot semantic_layer_coverage_slot{};
    semantic_layer_slot semantic_advanced_output_slot{};
    WGPUBuffer semantic_layer_vertex_buffer = nullptr;
    std::uint64_t semantic_layer_vertex_buffer_size = 0U;
    std::uint64_t semantic_layer_vertex_content_hash = 0U;
    std::uint64_t semantic_layer_vertex_content_bytes = 0U;
    std::uint64_t semantic_layer_vertex_generation = 0U;
    WGPUBuffer semantic_effect_uniform_buffer = nullptr;
    std::uint64_t semantic_effect_uniform_buffer_size = 0U;
    std::uint32_t semantic_layer_allocation_count = 0U;
    std::uint32_t semantic_effect_allocation_count = 0U;
    WGPUShaderModule semantic_advanced_blend_shader = nullptr;
    WGPURenderPipeline semantic_advanced_blend_pipeline = nullptr;
    WGPUBindGroupLayout semantic_advanced_blend_layout = nullptr;
    WGPUBuffer semantic_advanced_blend_uniform_buffer = nullptr;
    std::uint64_t semantic_advanced_blend_uniform_buffer_size = 0U;
    bool semantic_destination_sampling_active = false;
    std::uint32_t semantic_root_copy_vertex = 0U;
    WGPUCommandEncoder semantic_encoder = nullptr;
    bool semantic_vector_mask_uses_shared_clip_resources = false;
    bool semantic_load_target = false;
    bool semantic_prepare_only = false;
    std::string last_error;
    std::uint64_t submission_count = 0;
    std::uint64_t last_submission_index = 0U;
    std::uint64_t engine_flags = 0U;
    progpu_native_memory_budget_options memory_budget{
        sizeof(progpu_native_memory_budget_options), 0U, 0U, 0U, 0U};
    progpu_native_profiler_hooks profiler_hooks{};
    bool has_profiler_hooks = false;
    bool zero_alloc_mode = false;
    progpu::rhi::upload_ring_arena zero_alloc_ring;
    progpu_native_hdr_options hdr_options{
        sizeof(progpu_native_hdr_options),
        PROGPU_NATIVE_HDR_COLOR_SPACE_SDR_SRGB,
        PROGPU_NATIVE_HDR_COMPOSITE_POST_TONEMAP,
        200.0F,
        1000.0F,
        0.005F,
        0.0F,
        0U};
    progpu_native_upscale_options upscale_options{
        sizeof(progpu_native_upscale_options),
        PROGPU_NATIVE_FSR_MODE_OFF,
        0U,
        0U,
        1U,
        1.0F,
        0U,
        0U};
    progpu_native_color_vision_options color_vision_options{
        sizeof(progpu_native_color_vision_options),
        PROGPU_NATIVE_COLOR_VISION_NONE,
        0U,
        1.0F,
        0U};
    progpu::native::webgpu::submission_retirement_tracker
        submission_retirement;
    std::uint64_t device_loss_generation = 0U;
    bool device_lost = false;

    using raster_retention = progpu::native::submission_resource_retention<
        progpu::native::path_raster_resources>;
    // Declared before the retention, whose batches hold references of its.
    progpu::native::raster_staging_pool raster_staging;
    raster_retention retained_raster_resources;

    // Retires the raster work of the submissions up to `completed`: the
    // staging buffers of the pool go back to it, and the free ones no frame
    // took for a while are released.
    void retire_raster_resources(std::uint64_t completed) noexcept {
        retained_raster_resources.retire(completed,
            [this, completed](progpu::native::path_raster_resources& resources) noexcept {
                try {
                    raster_staging.give_back(resources.pooled, completed);
                } catch (const std::bad_alloc&) {
                    // The buffers are released with their batch instead.
                }
            });
        raster_staging.trim(completed);
    }

    // The submissions made while raster work was in flight, by count and
    // index, oldest first, each watched for its completion alone.
    progpu::native::webgpu::submission_watch raster_watch;
    std::deque<std::pair<std::uint64_t, std::uint64_t>> raster_submissions;
    static constexpr std::size_t raster_submission_capacity = 256U;

    // Periodic submission retirement watch: tracks every poll_interval submission
    // individually via nonblocking queue work-done callbacks so `retired_count_`
    // advances smoothly when earlier frames complete instead of hitting the
    // 64-submission forced blocking drain while a host keeps frames in flight.
    progpu::native::webgpu::submission_watch retirement_watch;
    std::deque<std::pair<std::uint64_t, std::uint64_t>> watched_submissions;
    static constexpr std::size_t watched_submission_capacity = 64U;

    // Before new raster work: the work of earlier submissions that has
    // completed retires now. The periodic poll after a submission learns only
    // that the queue is empty, which a host that keeps a frame or more in
    // flight never sees: the work of up to 64 frames waited for the forced
    // drain. Each submission made while raster work is in flight is watched on
    // its own instead, so the work retires once its own submission completes.
    void poll_raster_retirement() noexcept {
#if defined(PROGPU_NATIVE_BROWSER)
        // WebGPU queue.writeBuffer is strictly ordered on the queue timeline
        // after all previously submitted command buffers, so staging buffers
        // from earlier submissions can safely return to the pool once their
        // submission has been issued (submission_count >= required).
        if (submission_count > submission_retirement.retired_count()) {
            submission_retirement.observe_completion(submission_count);
            retire_raster_resources(submission_count);
        }
#else
        if (device_lost) {
            return;
        }
        if (last_submission_index == 0U ||
            !retained_raster_resources.waits_after(submission_retirement.retired_count())) {
            if (!raster_staging.empty()) {
                raster_staging.trim(submission_count);
            }
            return;
        }
        std::uint64_t completed = submission_retirement.retired_count();
        while (!raster_submissions.empty()) {
            const auto [count, index] = raster_submissions.front();
            if (count > completed && !raster_watch.done(instance, device, queue, index, count)) {
                break;
            }
            completed = std::max(completed, count);
            raster_submissions.pop_front();
        }
        if (raster_submissions.empty() && completed < submission_count &&
            progpu::native::webgpu::poll_submission(instance, device, queue, last_submission_index, false)) {
            completed = submission_count;
        }
        if (completed > submission_retirement.retired_count()) {
            submission_retirement.observe_completion(completed);
            retire_raster_resources(completed);
        }
#endif
    }

    // Aggregate bytes of raster staging buffers currently retained by in-flight submissions.
    std::uint64_t retained_raster_staging_bytes() const noexcept {
        std::uint64_t total = 0U;
        retained_raster_resources.visit_resources(
            [&](const progpu::native::path_raster_resources& resources) noexcept {
                for (const auto& entry : resources.pooled) {
                    total += entry.size;
                }
            });
        return total;
    }

    // A staging buffer of raster work for `size` bytes, from the pool (see
    // raster_staging_pool) and owned by `resources`. It may hold an earlier
    // frame's bytes.
    WGPUBuffer acquire_raster_staging(progpu::native::path_raster_resources& resources, const char* label,
        std::uint64_t size, progpu::native::webgpu::buffer_usage_flags usage) {
        size = std::max<std::uint64_t>(size, 4U);
        if (size > max_buffer_size) {
            return nullptr;
        }
        const auto key = static_cast<std::uint64_t>(usage);
        try {
            resources.pooled.reserve(resources.pooled.size() + 1U);
        } catch (const std::bad_alloc&) {
            return nullptr;
        }
        WGPUBuffer buffer = raster_staging.take(size, key, resources.pooled);
        if (buffer != nullptr) {
            wgpuBufferAddRef(buffer);
            return buffer;
        }
#if !defined(PROGPU_NATIVE_BROWSER)
        // Bound in-flight raster staging memory under heavy animated path workloads
        // (e.g. 4K SankeyChart ribbons) by draining the oldest in-flight submission so
        // its staging buffers recycle immediately instead of piling up across 64 frames.
        constexpr std::uint64_t max_in_flight_raster_staging_bytes =
            20ULL * 1024ULL * 1024ULL;
        const std::uint64_t rounded_size = std::min<std::uint64_t>(
            progpu::native::raster_staging_pool::rounded(size), max_buffer_size);
        if (!device_lost && !raster_submissions.empty() &&
            retained_raster_staging_bytes() + rounded_size > max_in_flight_raster_staging_bytes) {
            while (!raster_submissions.empty() &&
                   retained_raster_staging_bytes() + rounded_size > max_in_flight_raster_staging_bytes) {
                const auto [count, index] = raster_submissions.front();
                raster_submissions.pop_front();
                if (count > submission_retirement.retired_count()) {
                    if (!progpu::native::webgpu::poll_submission(
                            instance, device, queue, index, true)) {
                        break;
                    }
                    submission_retirement.observe_completion(count);
                    retire_raster_resources(count);
                }
                buffer = raster_staging.take(size, key, resources.pooled);
                if (buffer != nullptr) {
                    wgpuBufferAddRef(buffer);
                    return buffer;
                }
            }
        }
        raster_staging.evict_for(rounded_size);
#else
        const std::uint64_t rounded_size = std::min<std::uint64_t>(
            progpu::native::raster_staging_pool::rounded(size), max_buffer_size);
        raster_staging.evict_for(rounded_size);
#endif
        WGPUBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(label);
        descriptor.size = rounded_size;
        descriptor.usage = usage;
        buffer = wgpuDeviceCreateBuffer(device, &descriptor);
        if (buffer == nullptr) {
            return nullptr;
        }
        resources.pooled.push_back({buffer, descriptor.size, key, 0U});
        wgpuBufferAddRef(buffer);
        return buffer;
    }

    class raster_resource_lease final {
    public:
        raster_resource_lease(progpu_native_engine& owner, bool allocate)
            : owner_(owner), first_submission_(owner.submission_count) {
            if (allocate) {
                owner.poll_raster_retirement();
                batch_ = &owner.retained_raster_resources.begin();
            }
        }
        raster_resource_lease(const raster_resource_lease&) = delete;
        raster_resource_lease& operator=(const raster_resource_lease&) = delete;
        ~raster_resource_lease() {
            if (batch_ == nullptr) return;
            if (owner_.semantic_encoder == nullptr &&
                owner_.submission_count == first_submission_) {
                // No submission consumed this batch and no borrowed encoder
                // can still submit it: failed setup owns no in-flight use.
                owner_.retained_raster_resources.cancel(*batch_);
                return;
            }
            const auto required = owner_.submission_count +
                (owner_.semantic_encoder != nullptr ? 1U : 0U);
            owner_.retained_raster_resources.seal(*batch_, required);
            const auto completed = owner_.submission_retirement.retired_count();
            if (required <= completed) {
                owner_.retire_raster_resources(completed);
            }
        }
        progpu::native::path_raster_resources& get() noexcept {
            return batch_ == nullptr ? immediate_ : batch_->resources;
        }
    private:
        progpu_native_engine& owner_;
        std::uint64_t first_submission_;
        raster_retention::batch* batch_ = nullptr;
        progpu::native::path_raster_resources immediate_;
    };

    void trace_compute_pipeline(WGPUComputePipeline selected,
                                const char* event,
                                std::uint32_t x, std::uint32_t y,
                                std::uint32_t z) noexcept {
        if (!compute_trace.enabled()) return;
        const std::pair<WGPUComputePipeline, const char*> traced[]{
            {path_raster_pipeline, "path_signed"},
            {path_raster_single_path_pipeline, "path_single"},
            {path_raster_linear_path_pipeline, "path_linear"},
            {path_raster_cubic_path_pipeline, "path_cubic"},
            {path_raster_linear_winding_pipeline, "path_linear_winding"},
            {path_raster_ordinary_pipeline, "path_boolean"},
            {path_split_leaf_pipeline, "path_split_leaf"},
            {path_split_signed_leaf_pipeline, "path_signed_leaf"},
            {path_split_signed_rows_pipeline, "path_signed_rows"},
            {path_split_signed_coverage_pipeline, "path_signed_pack"},
            {path_split_boolean_combine_pipeline, "path_boolean_combine"},
            {glyph_raster_pipeline, "glyph"},
            {rgb_glyph_pipelines.compute, "glyph_rgb"},
            {binary_glyph_pipelines.horizontal, "glyph_binary_horizontal"},
            {binary_glyph_pipelines.vertical, "glyph_binary_vertical"},
            {effect_blur_horizontal_pipeline, "blur_horizontal"},
            {effect_blur_vertical_pipeline, "blur_vertical"},
            {effect_drop_shadow_pipeline, "drop_shadow"},
            {semantic_hit_test_readback_pipeline, "hit_readback"}};
        const char* name = "unknown";
        std::uint32_t slot = 0U;
        if (selected != nullptr) {
            for (const auto& [owned_pipeline, key] : traced) {
                if (owned_pipeline == selected) { name = key; break; }
            }
            for (std::uint32_t index = 0U;
                 index < semantic_hit_test_pipelines.size(); ++index) {
                if (semantic_hit_test_pipelines[index] == selected) {
                    name = "hit_query";
                    slot = index;
                }
            }
            for (std::uint32_t index = 0U;
                 index < semantic_hit_test_ordered_pipelines.size(); ++index) {
                if (semantic_hit_test_ordered_pipelines[index] == selected) {
                    name = "ordered_hit_query";
                    slot = index;
                }
            }
        }
        compute_trace.record(this, semantic_scene_id, semantic_scene_generation,
            submission_count, event, name, slot, x, y, z);
    }

    void dispatch_compute(WGPUComputePassEncoder pass,
                          WGPUComputePipeline selected_pipeline,
                          std::uint32_t x, std::uint32_t y,
                          std::uint32_t z) noexcept {
        wgpuComputePassEncoderDispatchWorkgroups(pass, x, y, z);
        trace_compute_pipeline(selected_pipeline, "encoded", x, y, z);
    }

    void dispatch_compute_indirect(WGPUComputePassEncoder pass,
                                   WGPUComputePipeline selected_pipeline,
                                   WGPUBuffer arguments,
                                   std::uint64_t offset) noexcept {
        wgpuComputePassEncoderDispatchWorkgroupsIndirect(pass, arguments, offset);
        // Zeroes denote unavailable GPU-owned dimensions, not a zero-work dispatch.
        trace_compute_pipeline(selected_pipeline, "encoded-indirect", 0U, 0U, 0U);
    }

    // Sends the staged uniforms of mask slots to their pages. Queue writes
    // take effect in the order of the submissions, so this runs before each
    // of them.
    void flush_layer_mask_slots() noexcept {
        layer_mask_slots.flush([this](
            std::uint32_t page,
            std::uint32_t offset,
            const std::byte* bytes,
            std::uint32_t size) noexcept {
            if (page < layer_mask_slot_pages.size() &&
                layer_mask_slot_pages[page] != nullptr) {
                wgpuQueueWriteBuffer(
                    queue,
                    layer_mask_slot_pages[page],
                    offset,
                    bytes,
                    size);
            }
        });
    }

    // Only once no span holds a slot any more.
    void release_layer_mask_slots() noexcept {
        for (auto& bind_group : layer_mask_slot_bind_groups) {
            if (bind_group != nullptr) {
                wgpuBindGroupRelease(bind_group);
            }
        }
        layer_mask_slot_bind_groups.clear();
        for (auto& page : layer_mask_slot_pages) {
            if (page != nullptr) {
                wgpuBufferDestroy(page);
                wgpuBufferRelease(page);
            }
        }
        layer_mask_slot_pages.clear();
        layer_mask_slots.clear();
    }

    void submit(WGPUCommandBuffer command) noexcept {
        flush_layer_mask_slots();
        last_submission_index = progpu::native::webgpu::submit(
            queue,
            1U,
            &command);
        ++submission_count;
        compute_trace.record(this, semantic_scene_id, semantic_scene_generation,
            submission_count, "submitted", "none", 0U, 0U, 0U, 0U);
#if !defined(PROGPU_NATIVE_BROWSER)
        if (raster_submissions.size() < raster_submission_capacity &&
            retained_raster_resources.pending_after(submission_retirement.retired_count()) &&
            raster_watch.watch(queue, submission_count)) {
            try {
                raster_submissions.emplace_back(submission_count, last_submission_index);
            } catch (const std::bad_alloc&) {
                // Its completion is learned with a later one's.
            }
        }
        // Advance retirement non-blockingly using per-submission completion
        // callbacks before deciding whether a forced queue drain is needed.
        if (!watched_submissions.empty()) {
            std::uint64_t completed = submission_retirement.retired_count();
            while (!watched_submissions.empty()) {
                const auto [count, index] = watched_submissions.front();
                if (count > completed && !retirement_watch.done(instance, device, queue, index, count)) {
                    break;
                }
                completed = std::max(completed, count);
                watched_submissions.pop_front();
            }
            if (completed > submission_retirement.retired_count()) {
                submission_retirement.observe_completion(completed);
                retire_raster_resources(completed);
            }
        }
        const auto retirement_action =
            submission_retirement.on_submission(submission_count);
        if (retirement_action ==
            progpu::native::webgpu::submission_retirement_action::poll) {
            if (watched_submissions.size() < watched_submission_capacity &&
                retirement_watch.watch(queue, submission_count)) {
                try {
                    watched_submissions.emplace_back(submission_count, last_submission_index);
                } catch (const std::bad_alloc&) {
                }
            }
        }
        if (retirement_action !=
            progpu::native::webgpu::submission_retirement_action::none) {
            const bool completed =
                progpu::native::webgpu::poll_submission(
                    instance,
                    device,
                    queue,
                    last_submission_index,
                    retirement_action == progpu::native::webgpu::
                        submission_retirement_action::wait);
            if (completed) {
                submission_retirement.observe_latest_completion(
                    submission_count);
                raster_submissions.clear();
                watched_submissions.clear();
                retire_raster_resources(submission_count);
            }
        }
#endif
    }

    // The first size of a buffer of the compiled scene: `floor` for the engine's own,
    // whose sizes are made for whole scenes. A retained group's own buffers start at
    // what they hold: the root pass over its shared page does not draw from them
    // (step 20 of stage 2), and a group holds a few hundred bytes of each.
    std::uint64_t first_buffer_size(std::uint64_t floor) const noexcept {
        return compiled == &compiled_root ? floor : std::min<std::uint64_t>(floor, 256U);
    }

    bool upload_uniform_if_changed(
        WGPUBuffer buffer,
        const gpu_uniforms& uniforms,
        gpu_uniforms& cached,
        bool& cache_valid) noexcept {
        if (cache_valid &&
            std::memcmp(&cached, &uniforms, sizeof(uniforms)) == 0) {
            return false;
        }
        wgpuQueueWriteBuffer(
            queue,
            buffer,
            0U,
            &uniforms,
            sizeof(uniforms));
        cached = uniforms;
        cache_valid = true;
        return true;
    }

    void release_clip_resources() noexcept {
        for (auto& bind_group : layer_clip_mask_bind_groups) {
            if (bind_group != nullptr) {
                wgpuBindGroupRelease(bind_group);
                bind_group = nullptr;
            }
        }
        for (auto& bind_group : clip_compose_bind_groups) {
            if (bind_group != nullptr) {
                wgpuBindGroupRelease(bind_group);
                bind_group = nullptr;
            }
        }
        if (clip_path_bind_group != nullptr) {
            wgpuBindGroupRelease(clip_path_bind_group);
            clip_path_bind_group = nullptr;
        }
        if (clip_index_buffer != nullptr) {
            wgpuBufferDestroy(clip_index_buffer);
            wgpuBufferRelease(clip_index_buffer);
            clip_index_buffer = nullptr;
        }
        if (clip_vertex_buffer != nullptr) {
            wgpuBufferDestroy(clip_vertex_buffer);
            wgpuBufferRelease(clip_vertex_buffer);
            clip_vertex_buffer = nullptr;
        }
        if (clip_compose_uniform_buffer != nullptr) {
            wgpuBufferDestroy(clip_compose_uniform_buffer);
            wgpuBufferRelease(clip_compose_uniform_buffer);
            clip_compose_uniform_buffer = nullptr;
        }
        for (auto& view : clip_accumulation_views) {
            if (view != nullptr) {
                wgpuTextureViewRelease(view);
                view = nullptr;
            }
        }
        for (auto& texture : clip_accumulation_textures) {
            if (texture != nullptr) {
                wgpuTextureDestroy(texture);
                wgpuTextureRelease(texture);
                texture = nullptr;
            }
        }
        if (clip_node_view != nullptr) {
            wgpuTextureViewRelease(clip_node_view);
            clip_node_view = nullptr;
        }
        if (clip_node_texture != nullptr) {
            wgpuTextureDestroy(clip_node_texture);
            wgpuTextureRelease(clip_node_texture);
            clip_node_texture = nullptr;
        }
        if (clip_atlas_view != nullptr) {
            wgpuTextureViewRelease(clip_atlas_view);
            clip_atlas_view = nullptr;
        }
        if (clip_atlas_texture != nullptr) {
            wgpuTextureDestroy(clip_atlas_texture);
            wgpuTextureRelease(clip_atlas_texture);
            clip_atlas_texture = nullptr;
        }
        if (clip_sampler != nullptr) {
            wgpuSamplerRelease(clip_sampler);
            clip_sampler = nullptr;
        }
        if (clip_compose_layout != nullptr) {
            wgpuBindGroupLayoutRelease(clip_compose_layout);
            clip_compose_layout = nullptr;
        }
        if (clip_compose_pipeline != nullptr) {
            wgpuRenderPipelineRelease(clip_compose_pipeline);
            clip_compose_pipeline = nullptr;
        }
        if (sampled_mask_compose_pipeline != nullptr) {
            wgpuRenderPipelineRelease(sampled_mask_compose_pipeline);
            sampled_mask_compose_pipeline = nullptr;
        }
        if (clip_path_pipeline != nullptr) {
            wgpuRenderPipelineRelease(clip_path_pipeline);
            clip_path_pipeline = nullptr;
        }
        if (clip_compose_shader != nullptr) {
            wgpuShaderModuleRelease(clip_compose_shader);
            clip_compose_shader = nullptr;
        }
    }

    void release_effect_resources() noexcept {
        semantic_shader_programs.clear();
        for (auto& slot : semantic_layer_slots) {
            for (auto& bind_group : slot.effect_drop_shadow_bind_groups) {
                if (bind_group != nullptr) {
                    wgpuBindGroupRelease(bind_group);
                    bind_group = nullptr;
                }
            }
            for (auto& bind_group : slot.effect_blur_bind_groups) {
                if (bind_group != nullptr) {
                    wgpuBindGroupRelease(bind_group);
                    bind_group = nullptr;
                }
            }
        }
        for (auto& bind_group : effect_chain_drop_shadow_bind_groups) {
            if (bind_group != nullptr) {
                wgpuBindGroupRelease(bind_group);
                bind_group = nullptr;
            }
        }
        for (auto& bind_group : effect_chain_blur_vertical_bind_groups) {
            if (bind_group != nullptr) {
                wgpuBindGroupRelease(bind_group);
                bind_group = nullptr;
            }
        }
        for (auto& bind_group : effect_chain_blur_horizontal_bind_groups) {
            if (bind_group != nullptr) {
                wgpuBindGroupRelease(bind_group);
                bind_group = nullptr;
            }
        }
        for (auto& bind_group : effect_chain_output_bind_groups) {
            if (bind_group != nullptr) {
                wgpuBindGroupRelease(bind_group);
                bind_group = nullptr;
            }
        }
        for (auto& view : effect_chain_texture_views) {
            if (view != nullptr) {
                wgpuTextureViewRelease(view);
                view = nullptr;
            }
        }
        for (auto& texture : effect_chain_textures) {
            if (texture != nullptr) {
                wgpuTextureDestroy(texture);
                wgpuTextureRelease(texture);
                texture = nullptr;
            }
        }
        const auto release_buffers = [](auto& buffers) {
            for (auto& buffer : buffers) {
                if (buffer != nullptr) {
                    wgpuBufferDestroy(buffer);
                    wgpuBufferRelease(buffer);
                    buffer = nullptr;
                }
            }
        };
        release_buffers(effect_chain_drop_shadow_uniform_buffers);
        release_buffers(effect_chain_blur_vertical_uniform_buffers);
        release_buffers(effect_chain_blur_horizontal_uniform_buffers);
        if (effect_drop_shadow_output_bind_group != nullptr) {
            wgpuBindGroupRelease(effect_drop_shadow_output_bind_group);
            effect_drop_shadow_output_bind_group = nullptr;
        }
        if (effect_drop_shadow_bind_group != nullptr) {
            wgpuBindGroupRelease(effect_drop_shadow_bind_group);
            effect_drop_shadow_bind_group = nullptr;
        }
        if (effect_output_bind_group != nullptr) {
            wgpuBindGroupRelease(effect_output_bind_group);
            effect_output_bind_group = nullptr;
        }
        if (effect_blur_vertical_bind_group != nullptr) {
            wgpuBindGroupRelease(effect_blur_vertical_bind_group);
            effect_blur_vertical_bind_group = nullptr;
        }
        if (effect_blur_horizontal_bind_group != nullptr) {
            wgpuBindGroupRelease(effect_blur_horizontal_bind_group);
            effect_blur_horizontal_bind_group = nullptr;
        }
        for (auto& view : effect_texture_views) {
            if (view != nullptr) {
                wgpuTextureViewRelease(view);
                view = nullptr;
            }
        }
        for (auto& texture : effect_textures) {
            if (texture != nullptr) {
                wgpuTextureDestroy(texture);
                wgpuTextureRelease(texture);
                texture = nullptr;
            }
        }
        if (effect_blur_vertical_uniform_buffer != nullptr) {
            wgpuBufferDestroy(effect_blur_vertical_uniform_buffer);
            wgpuBufferRelease(effect_blur_vertical_uniform_buffer);
            effect_blur_vertical_uniform_buffer = nullptr;
        }
        if (effect_blur_horizontal_uniform_buffer != nullptr) {
            wgpuBufferDestroy(effect_blur_horizontal_uniform_buffer);
            wgpuBufferRelease(effect_blur_horizontal_uniform_buffer);
            effect_blur_horizontal_uniform_buffer = nullptr;
        }
        if (effect_drop_shadow_uniform_buffer != nullptr) {
            wgpuBufferDestroy(effect_drop_shadow_uniform_buffer);
            wgpuBufferRelease(effect_drop_shadow_uniform_buffer);
            effect_drop_shadow_uniform_buffer = nullptr;
        }
        if (effect_drop_shadow_render_pipeline != nullptr) {
            wgpuRenderPipelineRelease(effect_drop_shadow_render_pipeline);
            effect_drop_shadow_render_pipeline = nullptr;
        }
        if (effect_drop_shadow_pipeline != nullptr) {
            wgpuComputePipelineRelease(effect_drop_shadow_pipeline);
            effect_drop_shadow_pipeline = nullptr;
        }
        if (effect_drop_shadow_layout != nullptr) {
            wgpuBindGroupLayoutRelease(effect_drop_shadow_layout);
            effect_drop_shadow_layout = nullptr;
        }
        if (effect_drop_shadow_shader != nullptr) {
            wgpuShaderModuleRelease(effect_drop_shadow_shader);
            effect_drop_shadow_shader = nullptr;
        }
        if (effect_blur_vertical_render_pipeline != nullptr) {
            wgpuRenderPipelineRelease(effect_blur_vertical_render_pipeline);
            effect_blur_vertical_render_pipeline = nullptr;
        }
        if (effect_blur_horizontal_render_pipeline != nullptr) {
            wgpuRenderPipelineRelease(effect_blur_horizontal_render_pipeline);
            effect_blur_horizontal_render_pipeline = nullptr;
        }
        if (effect_blur_vertical_pipeline != nullptr) {
            wgpuComputePipelineRelease(effect_blur_vertical_pipeline);
            effect_blur_vertical_pipeline = nullptr;
        }
        if (effect_blur_horizontal_pipeline != nullptr) {
            wgpuComputePipelineRelease(effect_blur_horizontal_pipeline);
            effect_blur_horizontal_pipeline = nullptr;
        }
        if (effect_blur_layout != nullptr) {
            wgpuBindGroupLayoutRelease(effect_blur_layout);
            effect_blur_layout = nullptr;
        }
        if (effect_raster_shader != nullptr) {
            wgpuShaderModuleRelease(effect_raster_shader);
            effect_raster_shader = nullptr;
        }
        if (effect_blur_vertical_shader != nullptr) {
            wgpuShaderModuleRelease(effect_blur_vertical_shader);
            effect_blur_vertical_shader = nullptr;
        }
        if (effect_blur_horizontal_shader != nullptr) {
            wgpuShaderModuleRelease(effect_blur_horizontal_shader);
            effect_blur_horizontal_shader = nullptr;
        }
        effect_width = 0U;
        effect_height = 0U;
        effect_chain_width = 0U;
        effect_chain_height = 0U;
        effect_chain_cached_count = 0U;
        effect_chain_bindings_valid = false;
        effect_cache_valid = false;
        effect_drop_shadow_uniform_cache_valid = false;
        effect_chain_blur_horizontal_uniform_cache_valid.fill(false);
        effect_chain_blur_vertical_uniform_cache_valid.fill(false);
        effect_chain_drop_shadow_uniform_cache_valid.fill(false);
    }

    void release_semantic_analytic_page() noexcept {
        auto& page = compiled->analytic_cache;
        if (page.index_buffer != nullptr) {
            wgpuBufferDestroy(page.index_buffer);
            wgpuBufferRelease(page.index_buffer);
            page.index_buffer = nullptr;
        }
        if (page.vertex_buffer != nullptr) {
            wgpuBufferDestroy(page.vertex_buffer);
            wgpuBufferRelease(page.vertex_buffer);
            page.vertex_buffer = nullptr;
        }
        page.vertex_mirror.invalidate();
        page.index_mirror.invalidate();
        page.index_buffer_size = 0U;
        page.vertex_buffer_size = 0U;
        page.index_bytes = 0U;
        page.vertex_bytes = 0U;
        page.scene_hash = 0U;
        page.dpi_scale = 0.0F;
        page.target_width = 0U;
        page.target_height = 0U;
        page.cache_valid = false;
        page.draws.clear();
    }

    void release_semantic_3d_resources() noexcept {
        auto& page = compiled->scene_3d_cache;
        for (auto& binding : page.material_bind_groups) {
            if (binding != nullptr) {
                wgpuBindGroupRelease(binding);
            }
        }
        page.material_bind_groups.clear();
        if (page.bind_group != nullptr) {
            wgpuBindGroupRelease(page.bind_group);
            page.bind_group = nullptr;
        }
        const auto release_buffer = [](WGPUBuffer& buffer) noexcept {
            if (buffer != nullptr) {
                wgpuBufferDestroy(buffer);
                wgpuBufferRelease(buffer);
                buffer = nullptr;
            }
        };
        release_buffer(page.camera_buffer);
        release_buffer(page.line_buffer);
        release_buffer(page.mesh_buffer);
        release_buffer(page.vertex_buffer);
        release_buffer(page.index_buffer);
        release_buffer(page.light_buffer);
        release_buffer(page.material_buffer);
        release_buffer(page.material_gradient_stop_buffer);
        release_buffer(page.edge_buffer);
        page.draws.clear();
        page.mesh_topologies.clear();
        page.mesh_flags.clear();
        page.mesh_face_flags.clear();
        page.mesh_index_counts.clear();
        page.mesh_edge_offsets.clear();
        page.mesh_edge_counts.clear();
        page.mesh_edge_vertex_counts.clear();
        page.cache_valid = false;
        if (semantic_mesh_strip_3d_pipeline != nullptr) {
            wgpuRenderPipelineRelease(semantic_mesh_strip_3d_pipeline);
            semantic_mesh_strip_3d_pipeline = nullptr;
        }
        if (semantic_mesh_front_strip_3d_pipeline != nullptr) {
            wgpuRenderPipelineRelease(semantic_mesh_front_strip_3d_pipeline);
            semantic_mesh_front_strip_3d_pipeline = nullptr;
        }
        if (semantic_mesh_back_strip_3d_pipeline != nullptr) {
            wgpuRenderPipelineRelease(semantic_mesh_back_strip_3d_pipeline);
            semantic_mesh_back_strip_3d_pipeline = nullptr;
        }
        if (semantic_mesh_back_3d_pipeline != nullptr) {
            wgpuRenderPipelineRelease(semantic_mesh_back_3d_pipeline);
            semantic_mesh_back_3d_pipeline = nullptr;
        }
        if (semantic_mesh_front_3d_pipeline != nullptr) {
            wgpuRenderPipelineRelease(semantic_mesh_front_3d_pipeline);
            semantic_mesh_front_3d_pipeline = nullptr;
        }
        if (semantic_mesh_3d_pipeline != nullptr) {
            wgpuRenderPipelineRelease(semantic_mesh_3d_pipeline);
            semantic_mesh_3d_pipeline = nullptr;
        }
        if (semantic_mesh_edge_3d_pipeline != nullptr) {
            wgpuRenderPipelineRelease(semantic_mesh_edge_3d_pipeline);
            semantic_mesh_edge_3d_pipeline = nullptr;
        }
        if (semantic_mesh_occluded_edge_3d_pipeline != nullptr) {
            wgpuRenderPipelineRelease(
                semantic_mesh_occluded_edge_3d_pipeline);
            semantic_mesh_occluded_edge_3d_pipeline = nullptr;
        }
        if (semantic_line_3d_pipeline != nullptr) {
            wgpuRenderPipelineRelease(semantic_line_3d_pipeline);
            semantic_line_3d_pipeline = nullptr;
        }
        if (semantic_3d_pipeline_layout != nullptr) {
            wgpuPipelineLayoutRelease(semantic_3d_pipeline_layout);
            semantic_3d_pipeline_layout = nullptr;
        }
        if (semantic_line_3d_pipeline_layout != nullptr) {
            wgpuPipelineLayoutRelease(semantic_line_3d_pipeline_layout);
            semantic_line_3d_pipeline_layout = nullptr;
        }
        if (semantic_3d_material_layout != nullptr) {
            wgpuBindGroupLayoutRelease(semantic_3d_material_layout);
            semantic_3d_material_layout = nullptr;
        }
        if (semantic_3d_layout != nullptr) {
            wgpuBindGroupLayoutRelease(semantic_3d_layout);
            semantic_3d_layout = nullptr;
        }
        if (semantic_3d_material_sampler != nullptr) {
            wgpuSamplerRelease(semantic_3d_material_sampler);
            semantic_3d_material_sampler = nullptr;
        }
        if (semantic_3d_sentinel_view != nullptr) {
            wgpuTextureViewRelease(semantic_3d_sentinel_view);
            semantic_3d_sentinel_view = nullptr;
        }
        if (semantic_3d_sentinel_texture != nullptr) {
            wgpuTextureDestroy(semantic_3d_sentinel_texture);
            wgpuTextureRelease(semantic_3d_sentinel_texture);
            semantic_3d_sentinel_texture = nullptr;
        }
        if (semantic_3d_shader != nullptr) {
            wgpuShaderModuleRelease(semantic_3d_shader);
            semantic_3d_shader = nullptr;
        }
    }

    void release_semantic_3d_page() noexcept {
        auto& page = compiled->scene_3d_cache;
        for (auto& binding : page.material_bind_groups) {
            if (binding != nullptr) {
                wgpuBindGroupRelease(binding);
            }
        }
        page.material_bind_groups.clear();
        if (page.bind_group != nullptr) {
            wgpuBindGroupRelease(page.bind_group);
            page.bind_group = nullptr;
        }
        const auto release_buffer = [](WGPUBuffer& buffer) noexcept {
            if (buffer != nullptr) {
                wgpuBufferDestroy(buffer);
                wgpuBufferRelease(buffer);
                buffer = nullptr;
            }
        };
        release_buffer(page.camera_buffer);
        release_buffer(page.line_buffer);
        release_buffer(page.mesh_buffer);
        release_buffer(page.vertex_buffer);
        release_buffer(page.index_buffer);
        release_buffer(page.edge_buffer);
        page.draws.clear();
        page.mesh_topologies.clear();
        page.mesh_flags.clear();
        page.mesh_index_counts.clear();
        page.mesh_edge_offsets.clear();
        page.mesh_edge_counts.clear();
        page.mesh_edge_vertex_counts.clear();
        page.cache_valid = false;
    }

    void release_semantic_hit_test_index() noexcept {
        if (semantic_hit_test_bind_group != nullptr) {
            wgpuBindGroupRelease(semantic_hit_test_bind_group);
            semantic_hit_test_bind_group = nullptr;
        }
        const auto release = [](WGPUBuffer& buffer) noexcept {
            if (buffer != nullptr) {
                wgpuBufferDestroy(buffer);
                wgpuBufferRelease(buffer);
                buffer = nullptr;
            }
        };
        release(semantic_hit_test_node_buffer);
        release(semantic_hit_test_primitive_index_buffer);
        release(semantic_hit_test_primitive_buffer);
        release(semantic_hit_test_path_segment_buffer);
        release(semantic_hit_test_candidates);
        release(semantic_hit_test_dispatch_arguments);
        semantic_hit_test_family_mask = 0U;
        semantic_hit_test_gpu_hash = 0U;
        semantic_hit_test_primitive_count = 0U;
        semantic_hit_test_node_count = 0U;
        semantic_hit_test_primitive_index_count = 0U;
        semantic_hit_test_path_segment_count = 0U;
        semantic_hit_test_cpu_nodes.clear();
        semantic_hit_test_cpu_primitive_indices.clear();
        semantic_hit_test_cpu_primitives.clear();
        semantic_hit_test_cpu_path_segments.clear();
        semantic_hit_test_cpu_index_ready = false;
    }

    void release_semantic_hit_test_resources() noexcept {
        if (semantic_hit_test_readback_buffer != nullptr &&
            semantic_hit_test_pending_token != 0U &&
            semantic_hit_test_map_state != nullptr &&
            semantic_hit_test_map_state->completion.load(
                std::memory_order_acquire) ==
                progpu::native::webgpu::buffer_map_pending) {
            wgpuBufferUnmap(semantic_hit_test_readback_buffer);
#if !defined(PROGPU_NATIVE_DAWN_ABI)
            if (!device_lost && last_submission_index != 0U) {
                (void)progpu::native::webgpu::poll_submission(
                    instance, device, queue, last_submission_index, true);
            }
#endif
        }
        if (semantic_hit_test_readback_buffer != nullptr &&
            semantic_hit_test_map_state != nullptr &&
#if defined(PROGPU_NATIVE_BROWSER)
            semantic_hit_test_map_state->completion.load(
                std::memory_order_acquire) ==
                progpu::native::webgpu::buffer_map_succeeded
#elif defined(PROGPU_NATIVE_DAWN_ABI)
            wgpuBufferGetMapState(semantic_hit_test_readback_buffer) ==
                WGPUBufferMapState_Mapped
#else
            semantic_hit_test_map_state->completion.load(
                std::memory_order_acquire) ==
                progpu::native::webgpu::buffer_map_succeeded
#endif
            ) {
            progpu::native::webgpu::buffer_unmap(
                semantic_hit_test_readback_buffer);
        }
        semantic_hit_test_pending_token = 0U;
        semantic_hit_test_map_future = 0U;
        semantic_hit_test_pending_bytes = 0U;
        semantic_hit_test_requested_result_count = 0U;
        semantic_hit_test_cpu_results.clear();
        semantic_hit_test_cpu_results_ready = false;
        release_semantic_hit_test_index();
        const auto release = [](WGPUBuffer& buffer) noexcept {
            if (buffer != nullptr) {
                wgpuBufferDestroy(buffer);
                wgpuBufferRelease(buffer);
                buffer = nullptr;
            }
        };
        if (semantic_hit_test_readback_bind_group != nullptr) {
            wgpuBindGroupRelease(semantic_hit_test_readback_bind_group);
            semantic_hit_test_readback_bind_group = nullptr;
        }
        if (semantic_hit_test_readback_pipeline != nullptr) {
            wgpuComputePipelineRelease(semantic_hit_test_readback_pipeline);
            semantic_hit_test_readback_pipeline = nullptr;
        }
        if (semantic_hit_test_readback_pipeline_layout != nullptr) {
            wgpuPipelineLayoutRelease(
                semantic_hit_test_readback_pipeline_layout);
            semantic_hit_test_readback_pipeline_layout = nullptr;
        }
        if (semantic_hit_test_readback_layout != nullptr) {
            wgpuBindGroupLayoutRelease(semantic_hit_test_readback_layout);
            semantic_hit_test_readback_layout = nullptr;
        }
        if (semantic_hit_test_readback_shader != nullptr) {
            wgpuShaderModuleRelease(semantic_hit_test_readback_shader);
            semantic_hit_test_readback_shader = nullptr;
        }
        if (semantic_hit_test_readback_texture_view != nullptr) {
            wgpuTextureViewRelease(semantic_hit_test_readback_texture_view);
            semantic_hit_test_readback_texture_view = nullptr;
        }
        if (semantic_hit_test_readback_texture != nullptr) {
            wgpuTextureDestroy(semantic_hit_test_readback_texture);
            wgpuTextureRelease(semantic_hit_test_readback_texture);
            semantic_hit_test_readback_texture = nullptr;
        }
        release(semantic_hit_test_readback_buffer);
        progpu::native::webgpu::release_buffer_map_read_state(
            semantic_hit_test_map_state);
        semantic_hit_test_map_state = nullptr;
        release(semantic_hit_test_result_buffer);
        release(semantic_hit_test_query_buffer);
        for (auto& hit_pipeline : semantic_hit_test_pipelines) {
            if (hit_pipeline != nullptr) {
                wgpuComputePipelineRelease(hit_pipeline);
                hit_pipeline = nullptr;
            }
        }
        for (auto& hit_pipeline : semantic_hit_test_ordered_pipelines) {
            if (hit_pipeline != nullptr) {
                wgpuComputePipelineRelease(hit_pipeline);
                hit_pipeline = nullptr;
            }
        }
        if (semantic_hit_test_pipeline_layout != nullptr) {
            wgpuPipelineLayoutRelease(semantic_hit_test_pipeline_layout);
            semantic_hit_test_pipeline_layout = nullptr;
        }
        if (semantic_hit_test_layout != nullptr) {
            wgpuBindGroupLayoutRelease(semantic_hit_test_layout);
            semantic_hit_test_layout = nullptr;
        }
        if (semantic_hit_test_shader != nullptr) {
            wgpuShaderModuleRelease(semantic_hit_test_shader);
            semantic_hit_test_shader = nullptr;
        }
    }

    void release_semantic_render_bundle() noexcept {
        for (auto& span : compiled->render_bundle_spans) {
            if (span.advanced_blend_bind_group != nullptr) {
                wgpuBindGroupRelease(span.advanced_blend_bind_group);
                span.advanced_blend_bind_group = nullptr;
            }
            if (span.mask_bind_group != nullptr) {
                wgpuBindGroupRelease(span.mask_bind_group);
                span.mask_bind_group = nullptr;
            }
            layer_mask_slots.give(span.mask_slot);
            span.mask_slot = progpu::native::mask_slots::no_slot;
            if (span.mask_chain_bind_group != nullptr) {
                wgpuBindGroupRelease(span.mask_chain_bind_group);
                span.mask_chain_bind_group = nullptr;
            }
            if (span.mask_uniform_buffer != nullptr) {
                wgpuBufferDestroy(span.mask_uniform_buffer);
                wgpuBufferRelease(span.mask_uniform_buffer);
                span.mask_uniform_buffer = nullptr;
            }
            if (span.mask_chain_uniform_buffer != nullptr) {
                wgpuBufferDestroy(span.mask_chain_uniform_buffer);
                wgpuBufferRelease(span.mask_chain_uniform_buffer);
                span.mask_chain_uniform_buffer = nullptr;
            }
            if (span.mask_texture_view != nullptr) {
                wgpuTextureViewRelease(span.mask_texture_view);
                span.mask_texture_view = nullptr;
            }
            span.mask_picture_backing.reset();
            if (span.mask_texture != nullptr) {
                wgpuTextureDestroy(span.mask_texture);
                wgpuTextureRelease(span.mask_texture);
                span.mask_texture = nullptr;
            }
            if (span.bundle != nullptr) {
                wgpuRenderBundleRelease(span.bundle);
                span.bundle = nullptr;
            }
        }
        compiled->render_bundle_spans.clear();
        compiled->span_commands.clear();
        compiled->span_promotion_pending = false;
        compiled->effect_dispatches.clear();
        compiled->render_bundle_valid = false;
        compiled->render_bundle_scene_hash = 0U;
        compiled->render_bundle_dpi_scale = 0.0F;
        compiled->render_bundle_width = 0U;
        compiled->render_bundle_height = 0U;
        compiled->render_bundle_draw_call_count = 0U;
        compiled->render_bundle_family_switch_count = 0U;
        compiled->render_bundle_uses_layer_vertices = false;
        compiled->render_bundle_layer_vertex_generation = 0U;
        compiled->render_bundle_layer_allocation_count = 0U;
        semantic_destination_sampling_active = false;
        semantic_root_copy_vertex = 0U;
    }

    // Releases what the compiled scene that `compiled` points at owns: its spans with
    // their command lists and kept bundles, its family pages, and the GPU data of its
    // families with the bind groups that name it. The structure can then compile again.
    void release_compiled_scene() noexcept {
        release_semantic_render_bundle();
        compiled->span_bundles.clear();
        release_semantic_image_page();
        compiled->picture_cache.clear();
        release_semantic_analytic_page();
        release_semantic_3d_page();
        const auto release_buffer = [](WGPUBuffer& buffer) noexcept {
            if (buffer != nullptr) {
                wgpuBufferDestroy(buffer);
                wgpuBufferRelease(buffer);
                buffer = nullptr;
            }
        };
        const auto release_bind_group = [](WGPUBindGroup& group) noexcept {
            if (group != nullptr) {
                wgpuBindGroupRelease(group);
                group = nullptr;
            }
        };
        auto& scene = *compiled;
        release_bind_group(scene.analytic_uniform_bind_group);
        release_bind_group(scene.text_uniform_bind_group);
        release_bind_group(scene.native_fast_uniform_bind_group);
        release_bind_group(scene.native_text_clip_uniform_bind_group);
        scene.native_text_clip_bound_style_buffer = nullptr;
        release_buffer(scene.inline_analytic_clip_buffer);
        scene.inline_analytic_clip_buffer_size = 0U;
        release_buffer(scene.solid_box_buffer);
        scene.solid_box_buffer_size = 0U;
        release_buffer(scene.batched_solid_box_buffer);
        scene.batched_solid_box_capacity = 0U;
        scene.batched_solid_box_mirror.invalidate();
        release_buffer(scene.batched_ui_batch_buffer);
        scene.batched_ui_batch_capacity = 0U;
        scene.batched_ui_batch_mirror.invalidate();
        scene.batched_stroke_mirror.invalidate();
        scene.batched_monotone_area_mirror.invalidate();
        scene.batched_upright_glyph_mirror.invalidate();
        scene.inline_analytic_clip_mirror.invalidate();
        release_buffer(scene.stroke_buffer);
        scene.stroke_buffer_size = 0U;
        release_buffer(scene.batched_stroke_buffer);
        scene.batched_stroke_capacity = 0U;
        release_buffer(scene.monotone_area_buffer);
        scene.monotone_area_buffer_size = 0U;
        release_buffer(scene.batched_monotone_area_buffer);
        scene.batched_monotone_area_capacity = 0U;
        scene.own_monotone_area_pending = false;
        release_buffer(scene.analytic_brush_buffer);
        release_buffer(scene.analytic_gradient_buffer);
        release_buffer(scene.text_style_buffer);
        release_buffer(scene.text_vertex_buffer);
        release_buffer(scene.vertex_buffer);
        release_buffer(scene.index_buffer);
        release_buffer(scene.path_vertex_buffer);
        release_buffer(scene.path_index_buffer);
        release_buffer(scene.batched_analytic_index_buffer);
        release_buffer(scene.batched_path_index_buffer);
        scene.batched_analytic_index_capacity = 0U;
        scene.batched_path_index_capacity = 0U;
        release_buffer(scene.batched_glyph_buffer);
        scene.batched_glyph_capacity = 0U;
        release_buffer(scene.batched_upright_glyph_buffer);
        scene.batched_upright_glyph_capacity = 0U;
        release_buffer(scene.transform_uniform_buffer);
        scene.transform_slot_valid = false;
        path_atlas_cache.release(scene.path_atlas_epoch, scene.path_atlas_area);
        scene.path_atlas_epoch = 0U;
        scene.path_atlas_bind_group = nullptr;
        scene.path_atlas_area = 0U;
        scene.late_translation = false;
        scene.analytic_brush_buffer_size = 0U;
        scene.analytic_gradient_buffer_size = 0U;
        scene.analytic_material_owner_hash = 0U;
        scene.text_style_buffer_size = 0U;
        scene.text_style_owner_hash = 0U;
        scene.text_vertex_buffer_size = 0U;
        scene.vertex_buffer_size = 0U;
        scene.index_buffer_size = 0U;
        scene.path_vertex_buffer_size = 0U;
        scene.path_index_buffer_size = 0U;
        scene.text_vertex_mirror.invalidate();
        scene.path_vertex_mirror.invalidate();
        scene.path_index_mirror.invalidate();
        scene.batched_analytic_index_mirror.invalidate();
        scene.batched_path_index_mirror.invalidate();
        scene.batched_glyph_mirror.invalidate();
        scene.batched_upright_glyph_mirror.invalidate();
        scene.inline_analytic_clip_mirror.invalidate();
        scene.batched_solid_box_mirror.invalidate();
        scene.batched_stroke_mirror.invalidate();
        scene.geometry_cache_valid = false;
        scene.geometry_gpu_cache_valid = false;
        scene.path_cache_valid = false;
        scene.path_gpu_cache_valid = false;
        scene.glyph_cache_valid = false;
        scene.glyph_gpu_cache_valid = false;
    }

    // The same for a compiled scene the engine does not point at, such as a retained
    // group's.
    void release_compiled_scene(semantic_compiled_scene& scene) noexcept {
        auto* const current = compiled;
        compiled = &scene;
        release_compiled_scene();
        compiled = current;
    }

    // Releases the bundles of a chunk of a root pass of groups.
    static void release_group_root_chunk(semantic_group_root_chunk& chunk) noexcept {
        for (auto& run : chunk.runs) {
            if (run.bundle != nullptr) {
                wgpuRenderBundleRelease(run.bundle);
            }
        }
        chunk.runs.clear();
        chunk.recorded = false;
    }

    // Releases the chunks of the root pass of a tree of groups.
    static void release_group_root_chunks(semantic_group_tree_compiled& tree) noexcept {
        for (auto& chunk : tree.root_chunks) {
            release_group_root_chunk(chunk);
        }
        tree.root_chunks.clear();
    }

    // Releases the shared page of a tree of groups.
    static void release_group_page(semantic_group_page& page) noexcept {
        const auto release_buffer = [](WGPUBuffer& buffer) noexcept {
            if (buffer != nullptr) {
                wgpuBufferDestroy(buffer);
                wgpuBufferRelease(buffer);
                buffer = nullptr;
            }
        };
        if (page.bind_group != nullptr) {
            wgpuBindGroupRelease(page.bind_group);
            page.bind_group = nullptr;
        }
        if (page.text_bind_group != nullptr) {
            wgpuBindGroupRelease(page.text_bind_group);
            page.text_bind_group = nullptr;
        }
        page.commands.clear();
        page.source_draws.clear();
        release_buffer(page.glyph_buffer);
        release_buffer(page.style_buffer);
        release_buffer(page.vertex_buffer);
        release_buffer(page.index_buffer);
        release_buffer(page.brush_buffer);
        release_buffer(page.stop_buffer);
        page = semantic_group_page{};
    }

    // Releases the root pass of a tree of groups.
    static void release_group_root_pass(semantic_group_tree_compiled& tree) noexcept {
        release_group_root_chunks(tree);
        release_group_page(tree.page);
    }

    // Releases the groups of a scene compiled on their own, or of every scene.
    void release_group_compiled(std::uint64_t scene_id) noexcept {
        const auto found = group_compiled.find(scene_id);
        if (found == group_compiled.end()) {
            return;
        }
        release_group_root_pass(found->second);
        for (auto& entry : found->second.groups) {
            release_compiled_scene(entry.second.scene);
        }
        group_compiled.erase(found);
    }

    void release_group_compiled() noexcept {
        for (auto& scene : group_compiled) {
            release_group_root_pass(scene.second);
            for (auto& entry : scene.second.groups) {
                release_compiled_scene(entry.second.scene);
            }
        }
        group_compiled.clear();
    }

    void release_semantic_layer_resources() noexcept {
        release_glyph_paint_uniform_bindings();
        if (semantic_layer_vertex_buffer != nullptr) {
            wgpuBufferDestroy(semantic_layer_vertex_buffer);
            wgpuBufferRelease(semantic_layer_vertex_buffer);
            semantic_layer_vertex_buffer = nullptr;
        }
        const auto release_slot = [](semantic_layer_slot& slot) noexcept {
            for (auto& bind_group : slot.effect_drop_shadow_bind_groups) {
                if (bind_group != nullptr) {
                    wgpuBindGroupRelease(bind_group);
                    bind_group = nullptr;
                }
            }
            for (auto& bind_group : slot.effect_blur_bind_groups) {
                if (bind_group != nullptr) {
                    wgpuBindGroupRelease(bind_group);
                    bind_group = nullptr;
                }
            }
            for (auto& bind_group : slot.effect_output_bind_groups) {
                if (bind_group != nullptr) {
                    wgpuBindGroupRelease(bind_group);
                    bind_group = nullptr;
                }
            }
            for (auto& view : slot.effect_views) {
                if (view != nullptr) {
                    wgpuTextureViewRelease(view);
                    view = nullptr;
                }
            }
            for (auto& texture : slot.effect_textures) {
                if (texture != nullptr) {
                    wgpuTextureDestroy(texture);
                    wgpuTextureRelease(texture);
                    texture = nullptr;
                }
            }
            if (slot.analytic_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.analytic_uniform_bind_group);
                slot.analytic_uniform_bind_group = nullptr;
            }
            if (slot.text_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.text_uniform_bind_group);
                slot.text_uniform_bind_group = nullptr;
            }
            if (slot.image_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.image_uniform_bind_group);
                slot.image_uniform_bind_group = nullptr;
            }
            if (slot.native_fast_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.native_fast_uniform_bind_group);
                slot.native_fast_uniform_bind_group = nullptr;
            }
            if (slot.native_text_clip_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.native_text_clip_uniform_bind_group);
                slot.native_text_clip_uniform_bind_group = nullptr;
            }
            if (slot.bind_group != nullptr) {
                wgpuBindGroupRelease(slot.bind_group);
                slot.bind_group = nullptr;
            }
            if (slot.nearest_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.nearest_bind_group);
                slot.nearest_bind_group = nullptr;
            }
            if (slot.view != nullptr) {
                wgpuTextureViewRelease(slot.view);
                slot.view = nullptr;
            }
            if (slot.texture != nullptr) {
                wgpuTextureDestroy(slot.texture);
                wgpuTextureRelease(slot.texture);
                slot.texture = nullptr;
            }
            if (slot.depth_view != nullptr) {
                wgpuTextureViewRelease(slot.depth_view);
                slot.depth_view = nullptr;
            }
            if (slot.depth_texture != nullptr) {
                wgpuTextureDestroy(slot.depth_texture);
                wgpuTextureRelease(slot.depth_texture);
                slot.depth_texture = nullptr;
            }
            if (slot.uniform_buffer != nullptr) {
                wgpuBufferDestroy(slot.uniform_buffer);
                wgpuBufferRelease(slot.uniform_buffer);
                slot.uniform_buffer = nullptr;
            }
            slot.bound_analytic_brush_buffer = nullptr;
            slot.bound_analytic_gradient_buffer = nullptr;
            slot.bound_text_style_buffer = nullptr;
            slot.bound_inline_clip_buffer = nullptr;
            slot.bound_native_text_style_buffer = nullptr;
            slot.uniform_cache_valid = false;
            slot.width = 0U;
            slot.height = 0U;
            slot.depth_width = 0U;
            slot.depth_height = 0U;
            slot.effect_width = 0U;
            slot.effect_height = 0U;
            progpu::native::effects::invalidate_semantic_output_cache(
                slot.effect_output_cache);
        };
        for (auto& slot : semantic_layer_slots) {
            release_slot(slot);
        }
        release_slot(semantic_root_slot);
        release_slot(semantic_advanced_source_slot);
        release_slot(semantic_layer_coverage_slot);
        release_slot(semantic_advanced_output_slot);
        if (semantic_effect_uniform_buffer != nullptr) {
            wgpuBufferDestroy(semantic_effect_uniform_buffer);
            wgpuBufferRelease(semantic_effect_uniform_buffer);
            semantic_effect_uniform_buffer = nullptr;
        }
        semantic_layer_vertex_buffer_size = 0U;
        semantic_layer_vertex_content_hash = 0U;
        semantic_layer_vertex_content_bytes = 0U;
        semantic_effect_uniform_buffer_size = 0U;
        if (semantic_advanced_blend_uniform_buffer != nullptr) {
            wgpuBufferDestroy(semantic_advanced_blend_uniform_buffer);
            wgpuBufferRelease(semantic_advanced_blend_uniform_buffer);
            semantic_advanced_blend_uniform_buffer = nullptr;
        }
        semantic_advanced_blend_uniform_buffer_size = 0U;
    }

    void release_semantic_image_page() noexcept {
        auto& page = compiled->image_cache;
        for (auto& draw : page.draws) {
            if (draw.blur_vertical_bind_group != nullptr) {
                wgpuBindGroupRelease(draw.blur_vertical_bind_group);
            }
            if (draw.blur_horizontal_bind_group != nullptr) {
                wgpuBindGroupRelease(draw.blur_horizontal_bind_group);
            }
            if (draw.blur_vertical_uniform_buffer != nullptr) {
                wgpuBufferDestroy(draw.blur_vertical_uniform_buffer);
                wgpuBufferRelease(draw.blur_vertical_uniform_buffer);
            }
            if (draw.blur_horizontal_uniform_buffer != nullptr) {
                wgpuBufferDestroy(draw.blur_horizontal_uniform_buffer);
                wgpuBufferRelease(draw.blur_horizontal_uniform_buffer);
            }
            if (draw.blur_output_view != nullptr) {
                wgpuTextureViewRelease(draw.blur_output_view);
            }
            if (draw.blur_output_texture != nullptr) {
                wgpuTextureDestroy(draw.blur_output_texture);
                wgpuTextureRelease(draw.blur_output_texture);
            }
            if (draw.blur_intermediate_view != nullptr) {
                wgpuTextureViewRelease(draw.blur_intermediate_view);
            }
            if (draw.blur_intermediate_texture != nullptr) {
                wgpuTextureDestroy(draw.blur_intermediate_texture);
                wgpuTextureRelease(draw.blur_intermediate_texture);
            }
            if (draw.effect_dummy_mask_bind_group != nullptr) {
                wgpuBindGroupRelease(draw.effect_dummy_mask_bind_group);
            }
            if (draw.effect_texture_bind_group != nullptr) {
                wgpuBindGroupRelease(draw.effect_texture_bind_group);
            }
            if (draw.effect_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(draw.effect_uniform_bind_group);
            }
            if (draw.effect_uniform_buffer != nullptr) {
                wgpuBufferDestroy(draw.effect_uniform_buffer);
                wgpuBufferRelease(draw.effect_uniform_buffer);
            }
            if (draw.effect_mask_uniform_buffer != nullptr) {
                wgpuBufferDestroy(draw.effect_mask_uniform_buffer);
                wgpuBufferRelease(draw.effect_mask_uniform_buffer);
            }
            if (draw.color_matrix_bind_group != nullptr) {
                wgpuBindGroupRelease(draw.color_matrix_bind_group);
            }
            if (draw.color_matrix_buffer != nullptr) {
                wgpuBufferDestroy(draw.color_matrix_buffer);
                wgpuBufferRelease(draw.color_matrix_buffer);
            }
            if (draw.texture_bind_group != nullptr) {
                wgpuBindGroupRelease(draw.texture_bind_group);
            }
            if (draw.view != nullptr) {
                wgpuTextureViewRelease(draw.view);
            }
            if (draw.texture != nullptr) {
                wgpuTextureDestroy(draw.texture);
                wgpuTextureRelease(draw.texture);
            }
        }
        page.draws.clear();
        if (page.vertex_buffer != nullptr) {
            wgpuBufferDestroy(page.vertex_buffer);
            wgpuBufferRelease(page.vertex_buffer);
            page.vertex_buffer = nullptr;
        }
        page.vertex_buffer_capacity = 0U;
        page.vertex_mirror.invalidate();
        page.vertex_bytes = 0U;
        page.cpu_vertices.clear();
        page.batched_vertices.clear();
        if (page.batched_vertex_buffer != nullptr) {
            wgpuBufferDestroy(page.batched_vertex_buffer);
            wgpuBufferRelease(page.batched_vertex_buffer);
            page.batched_vertex_buffer = nullptr;
        }
        page.batched_vertex_buffer_capacity = 0U;
        page.batched_vertex_mirror.invalidate();
        page.scene_hash = 0U;
        page.dpi_scale = 0.0F;
        page.target_width = 0U;
        page.target_height = 0U;
        page.cache_valid = false;
    }

    // Releases the engine's references to the image textures; the views pages
    // still hold keep a texture until they are released.
    void release_semantic_image_textures() noexcept {
        for (auto& [key, value] : semantic_image_textures) {
            if (value.view != nullptr) wgpuTextureViewRelease(value.view);
            if (value.texture != nullptr) wgpuTextureRelease(value.texture);
        }
        semantic_image_textures.clear();
    }

    // A new frame: the image textures no frame used for a while are released.
    void begin_semantic_image_frame() noexcept {
        ++semantic_image_frame;
        if (semantic_image_textures.empty()) return;
        const progpu::native::webgpu::dispatch_scope dispatch_scope(&webgpu_dispatch);
        for (auto entry = semantic_image_textures.begin(); entry != semantic_image_textures.end();) {
            if (entry->second.last_frame + semantic_image_texture_frames < semantic_image_frame) {
                if (entry->second.view != nullptr) wgpuTextureViewRelease(entry->second.view);
                if (entry->second.texture != nullptr) wgpuTextureRelease(entry->second.texture);
                entry = semantic_image_textures.erase(entry);
            } else {
                ++entry;
            }
        }
    }

    void release_semantic_external_image_bindings() noexcept {
        for (auto& binding : semantic_external_image_bindings) {
            if (binding.view != nullptr) {
                wgpuTextureViewRelease(binding.view);
            }
        }
        semantic_external_image_bindings.clear();
    }

    const semantic_external_image_binding*
    find_semantic_external_image_binding(
        std::uint64_t resource_id,
        std::uint64_t generation,
        std::uint32_t role =
            PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY) const noexcept {
        const auto iterator = std::lower_bound(
            semantic_external_image_bindings.begin(),
            semantic_external_image_bindings.end(),
            std::pair{resource_id, role},
            [](const semantic_external_image_binding& binding,
                const std::pair<std::uint64_t, std::uint32_t>& key) noexcept {
                return binding.resource_id < key.first ||
                    (binding.resource_id == key.first &&
                        binding.role < key.second);
            });
        return iterator != semantic_external_image_bindings.end() &&
                iterator->resource_id == resource_id &&
                iterator->generation == generation &&
                iterator->role == role
            ? &*iterator
            : nullptr;
    }

    void release_semantic_layer_analytic_bindings() noexcept {
        release_semantic_render_bundle();
        for (auto& slot : semantic_layer_slots) {
            if (slot.analytic_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.analytic_uniform_bind_group);
                slot.analytic_uniform_bind_group = nullptr;
            }
            slot.bound_analytic_brush_buffer = nullptr;
            slot.bound_analytic_gradient_buffer = nullptr;
        }
        const auto release_slot = [](semantic_layer_slot& slot) noexcept {
            if (slot.analytic_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.analytic_uniform_bind_group);
                slot.analytic_uniform_bind_group = nullptr;
            }
            slot.bound_analytic_brush_buffer = nullptr;
            slot.bound_analytic_gradient_buffer = nullptr;
        };
        release_slot(semantic_root_slot);
        release_slot(semantic_advanced_source_slot);
        release_slot(semantic_layer_coverage_slot);
        release_slot(semantic_advanced_output_slot);
    }

    void release_semantic_layer_text_bindings() noexcept {
        release_semantic_render_bundle();
        const auto release_slot = [](semantic_layer_slot& slot) noexcept {
            if (slot.text_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.text_uniform_bind_group);
                slot.text_uniform_bind_group = nullptr;
            }
            if (slot.native_text_clip_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.native_text_clip_uniform_bind_group);
                slot.native_text_clip_uniform_bind_group = nullptr;
            }
            slot.bound_text_style_buffer = nullptr;
            slot.bound_native_text_style_buffer = nullptr;
        };
        for (auto& slot : semantic_layer_slots) {
            release_slot(slot);
        }
        release_slot(semantic_root_slot);
        release_slot(semantic_advanced_source_slot);
        release_slot(semantic_layer_coverage_slot);
        release_slot(semantic_advanced_output_slot);
    }

    void release_semantic_layer_inline_clip_bindings() noexcept {
        release_semantic_render_bundle();
        const auto release_slot = [](semantic_layer_slot& slot) noexcept {
            if (slot.native_fast_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.native_fast_uniform_bind_group);
                slot.native_fast_uniform_bind_group = nullptr;
            }
            if (slot.native_text_clip_uniform_bind_group != nullptr) {
                wgpuBindGroupRelease(slot.native_text_clip_uniform_bind_group);
                slot.native_text_clip_uniform_bind_group = nullptr;
            }
            slot.bound_inline_clip_buffer = nullptr;
            slot.bound_native_text_style_buffer = nullptr;
        };
        for (auto& slot : semantic_layer_slots) {
            release_slot(slot);
        }
        release_slot(semantic_root_slot);
        release_slot(semantic_advanced_source_slot);
        release_slot(semantic_layer_coverage_slot);
        release_slot(semantic_advanced_output_slot);
    }

    bool ensure_semantic_analytic_page_buffers(
        std::uint64_t required_vertex_bytes,
        std::uint64_t required_index_bytes) noexcept {
        auto& page = compiled->analytic_cache;
        const bool grow_vertex = page.vertex_buffer == nullptr ||
            required_vertex_bytes > page.vertex_buffer_size;
        const bool grow_index = page.index_buffer == nullptr ||
            required_index_bytes > page.index_buffer_size;
        std::uint64_t vertex_capacity = page.vertex_buffer_size;
        std::uint64_t index_capacity = page.index_buffer_size;
        if ((grow_vertex && !progpu::native::try_calculate_buffer_capacity(
                page.vertex_buffer_size,
                required_vertex_bytes,
                256U,
                max_buffer_size,
                vertex_capacity)) ||
            (grow_index && !progpu::native::try_calculate_buffer_capacity(
                page.index_buffer_size,
                required_index_bytes,
                256U,
                max_buffer_size,
                index_capacity))) {
            return false;
        }

        WGPUBuffer replacement_vertex = nullptr;
        WGPUBuffer replacement_index = nullptr;
        if (grow_vertex) {
            WGPUBufferDescriptor descriptor{};
            descriptor.label = progpu::native::webgpu::string_view(
                "ProGPU semantic analytic packed vertex page");
            descriptor.usage =
                WGPUBufferUsage_Vertex | WGPUBufferUsage_CopyDst;
            descriptor.size = vertex_capacity;
            replacement_vertex = wgpuDeviceCreateBuffer(device, &descriptor);
            if (replacement_vertex == nullptr) {
                return false;
            }
        }
        if (grow_index) {
            WGPUBufferDescriptor descriptor{};
            descriptor.label = progpu::native::webgpu::string_view(
                "ProGPU semantic analytic packed index page");
            descriptor.usage =
                WGPUBufferUsage_Index | WGPUBufferUsage_CopyDst;
            descriptor.size = index_capacity;
            replacement_index = wgpuDeviceCreateBuffer(device, &descriptor);
            if (replacement_index == nullptr) {
                if (replacement_vertex != nullptr) {
                    wgpuBufferDestroy(replacement_vertex);
                    wgpuBufferRelease(replacement_vertex);
                }
                return false;
            }
        }

        if (replacement_vertex != nullptr) {
            if (page.vertex_buffer != nullptr) {
                wgpuBufferDestroy(page.vertex_buffer);
                wgpuBufferRelease(page.vertex_buffer);
            }
            page.vertex_buffer = replacement_vertex;
            page.vertex_buffer_size = vertex_capacity;
            page.vertex_mirror.invalidate();
        }
        if (replacement_index != nullptr) {
            if (page.index_buffer != nullptr) {
                wgpuBufferDestroy(page.index_buffer);
                wgpuBufferRelease(page.index_buffer);
            }
            page.index_mirror.invalidate();
            page.index_buffer = replacement_index;
            page.index_buffer_size = index_capacity;
        }
        return true;
    }

    void release_glyph_paint_uniform_bindings() noexcept {
        for (auto& binding : glyph_paint_uniform_bindings) {
            if (binding.bind_group != nullptr) {
                wgpuBindGroupRelease(binding.bind_group);
            }
        }
        glyph_paint_uniform_bindings.clear();
    }

    void release_glyph_paint_texture_bindings() noexcept {
        for (auto& binding : glyph_paint_texture_bindings) {
            if (binding.bind_group != nullptr) {
                wgpuBindGroupRelease(binding.bind_group);
            }
            if (binding.view != nullptr) {
                wgpuTextureViewRelease(binding.view);
            }
        }
        glyph_paint_texture_bindings.clear();
    }

    progpu_native_engine() = default;
    // `compiled` points into the engine itself.
    progpu_native_engine(const progpu_native_engine&) = delete;
    progpu_native_engine& operator=(const progpu_native_engine&) = delete;

    ~progpu_native_engine() {
        const progpu::native::webgpu::dispatch_scope dispatch_scope(
            &webgpu_dispatch);
        // The child borrows this engine's immutable pipelines and layouts. Destroy
        // it before releasing any parent WebGPU pipeline resources below.
        semantic_picture_child_engine.reset();
        release_glyph_paint_uniform_bindings();
        release_glyph_paint_texture_bindings();
        if (glyph_paint_buffer != nullptr) {
            wgpuBufferDestroy(glyph_paint_buffer);
            wgpuBufferRelease(glyph_paint_buffer);
        }
        if (glyph_paint_pipeline != nullptr) wgpuRenderPipelineRelease(glyph_paint_pipeline);
        if (glyph_paint_masked_pipeline != nullptr) wgpuRenderPipelineRelease(glyph_paint_masked_pipeline);
        if (glyph_paint_chain_pipeline != nullptr) wgpuRenderPipelineRelease(glyph_paint_chain_pipeline);
        if (glyph_paint_straight_pipeline != nullptr) wgpuRenderPipelineRelease(glyph_paint_straight_pipeline);
        if (glyph_paint_straight_masked_pipeline != nullptr) wgpuRenderPipelineRelease(glyph_paint_straight_masked_pipeline);
        if (glyph_paint_straight_chain_pipeline != nullptr) wgpuRenderPipelineRelease(glyph_paint_straight_chain_pipeline);
        if (glyph_paint_empty_mask_bind_group != nullptr) wgpuBindGroupRelease(glyph_paint_empty_mask_bind_group);
        if (glyph_paint_empty_mask_layout != nullptr) wgpuBindGroupLayoutRelease(glyph_paint_empty_mask_layout);
        if (glyph_paint_uniform_layout != nullptr) wgpuBindGroupLayoutRelease(glyph_paint_uniform_layout);
        if (glyph_paint_texture_layout != nullptr) wgpuBindGroupLayoutRelease(glyph_paint_texture_layout);
        if (glyph_paint_shader != nullptr) wgpuShaderModuleRelease(glyph_paint_shader);
        if (semantic_encoder != nullptr) {
            wgpuCommandEncoderRelease(semantic_encoder);
            semantic_encoder = nullptr;
        }
        if (retained_raster_resources.size() != 0U || !raster_submissions.empty()) {
            // Also runs the work-done callbacks of the watched submissions.
            if (!device_lost && last_submission_index != 0U) {
                (void)progpu::native::webgpu::poll_submission(
                    instance, device, queue, last_submission_index, true);
            }
            retained_raster_resources.clear();
        }
        raster_staging.clear();
        release_group_compiled();
        release_compiled_scene();
        release_semantic_layer_resources();
        semantic_picture_mask_cache.clear();
        release_semantic_image_textures();
        release_semantic_external_image_bindings();
        release_semantic_3d_resources();
        release_semantic_hit_test_resources();
        release_effect_resources();
        release_clip_resources();
        if (semantic_advanced_blend_layout != nullptr) {
            wgpuBindGroupLayoutRelease(semantic_advanced_blend_layout);
        }
        if (semantic_advanced_blend_pipeline != nullptr) {
            wgpuRenderPipelineRelease(semantic_advanced_blend_pipeline);
        }
        if (semantic_advanced_blend_shader != nullptr) {
            wgpuShaderModuleRelease(semantic_advanced_blend_shader);
        }
        if (group_blend_bind_group != nullptr) {
            wgpuBindGroupRelease(group_blend_bind_group);
        }
        if (group_blend_source_view != nullptr) {
            wgpuTextureViewRelease(group_blend_source_view);
        }
        if (group_blend_source_texture != nullptr) {
            wgpuTextureDestroy(group_blend_source_texture);
            wgpuTextureRelease(group_blend_source_texture);
        }
        if (group_blend_uniform_buffer != nullptr) {
            wgpuBufferDestroy(group_blend_uniform_buffer);
            wgpuBufferRelease(group_blend_uniform_buffer);
        }
        if (group_blend_layout != nullptr) {
            wgpuBindGroupLayoutRelease(group_blend_layout);
        }
        if (group_blend_pipeline != nullptr) {
            wgpuRenderPipelineRelease(group_blend_pipeline);
        }
        if (group_blend_shader != nullptr) {
            wgpuShaderModuleRelease(group_blend_shader);
        }
        if (layer_external_mask_linear_bind_group != nullptr) {
            wgpuBindGroupRelease(layer_external_mask_linear_bind_group);
        }
        if (layer_external_mask_nearest_bind_group != nullptr) {
            wgpuBindGroupRelease(layer_external_mask_nearest_bind_group);
        }
        if (layer_external_mask_view != nullptr) {
            wgpuTextureViewRelease(layer_external_mask_view);
        }
        if (layer_analytic_mask_bind_group != nullptr) {
            wgpuBindGroupRelease(layer_analytic_mask_bind_group);
        }
        release_layer_mask_slots();
        if (layer_mask_dummy_view != nullptr) {
            wgpuTextureViewRelease(layer_mask_dummy_view);
        }
        if (layer_mask_dummy_texture != nullptr) {
            wgpuTextureDestroy(layer_mask_dummy_texture);
            wgpuTextureRelease(layer_mask_dummy_texture);
        }
        if (layer_mask_uniform_buffer != nullptr) {
            wgpuBufferDestroy(layer_mask_uniform_buffer);
            wgpuBufferRelease(layer_mask_uniform_buffer);
        }
        if (layer_mask_layout != nullptr) {
            wgpuBindGroupLayoutRelease(layer_mask_layout);
        }
        if (layer_mask_pipeline != nullptr) {
            wgpuRenderPipelineRelease(layer_mask_pipeline);
        }
        for (auto coverage_pipeline : layer_coverage_pipelines) {
            if (coverage_pipeline != nullptr) {
                wgpuRenderPipelineRelease(coverage_pipeline);
            }
        }
        for (auto rgb_pipeline : layer_rgb_blend_pipelines) {
            if (rgb_pipeline != nullptr) wgpuRenderPipelineRelease(rgb_pipeline);
        }
        for (auto byte_pipeline : layer_linear_byte_opacity_pipelines) {
            if (byte_pipeline != nullptr) wgpuRenderPipelineRelease(byte_pipeline);
        }
        for (auto rgb_pipeline : layer_rgb_mask_blend_pipelines) {
            if (rgb_pipeline != nullptr) wgpuRenderPipelineRelease(rgb_pipeline);
        }
        for (auto mask_blend_pipeline : layer_mask_blend_pipelines) {
            if (mask_blend_pipeline != nullptr) {
                wgpuRenderPipelineRelease(mask_blend_pipeline);
            }
        }
        for (auto blend_pipeline : layer_blend_pipelines) {
            if (blend_pipeline != nullptr) {
                wgpuRenderPipelineRelease(blend_pipeline);
            }
        }
        if (layer_texture_bind_group != nullptr) {
            wgpuBindGroupRelease(layer_texture_bind_group);
        }
        if (layer_texture_view != nullptr) {
            wgpuTextureViewRelease(layer_texture_view);
        }
        if (layer_texture != nullptr) {
            wgpuTextureDestroy(layer_texture);
            wgpuTextureRelease(layer_texture);
        }
        if (layer_index_buffer != nullptr) {
            wgpuBufferDestroy(layer_index_buffer);
            wgpuBufferRelease(layer_index_buffer);
        }
        if (layer_vertex_buffer != nullptr) {
            wgpuBufferDestroy(layer_vertex_buffer);
            wgpuBufferRelease(layer_vertex_buffer);
        }
        if (layer_uniform_bind_group != nullptr) {
            wgpuBindGroupRelease(layer_uniform_bind_group);
        }
        if (layer_uniform_buffer != nullptr) {
            wgpuBufferDestroy(layer_uniform_buffer);
            wgpuBufferRelease(layer_uniform_buffer);
        }
        if (layer_composite_pipeline != nullptr) {
            wgpuRenderPipelineRelease(layer_composite_pipeline);
        }
        if (image_mask_linear_bind_group != nullptr) {
            wgpuBindGroupRelease(image_mask_linear_bind_group);
        }
        if (image_mask_nearest_bind_group != nullptr) {
            wgpuBindGroupRelease(image_mask_nearest_bind_group);
        }
        if (image_mask_view != nullptr) {
            wgpuTextureViewRelease(image_mask_view);
        }
        if (image_mask_uniform_buffer != nullptr) {
            wgpuBufferDestroy(image_mask_uniform_buffer);
            wgpuBufferRelease(image_mask_uniform_buffer);
        }
        if (image_masked_color_matrix_pipeline != nullptr) {
            wgpuRenderPipelineRelease(image_masked_color_matrix_pipeline);
        }
        if (image_effect_pipeline != nullptr) {
            wgpuRenderPipelineRelease(image_effect_pipeline);
        }
        if (image_effect_mask_chain_pipeline != nullptr) {
            wgpuRenderPipelineRelease(image_effect_mask_chain_pipeline);
        }
        if (semantic_image_blur_pipeline != nullptr) {
            wgpuRenderPipelineRelease(semantic_image_blur_pipeline);
        }
        if (semantic_image_blur_unfilterable_pipeline != nullptr) {
            wgpuRenderPipelineRelease(
                semantic_image_blur_unfilterable_pipeline);
        }
        if (semantic_image_blur_unfilterable_layout != nullptr) {
            wgpuBindGroupLayoutRelease(
                semantic_image_blur_unfilterable_layout);
        }
        if (semantic_image_blur_unfilterable_shader != nullptr) {
            wgpuShaderModuleRelease(
                semantic_image_blur_unfilterable_shader);
        }
        if (semantic_image_blur_layout != nullptr) {
            wgpuBindGroupLayoutRelease(semantic_image_blur_layout);
        }
        if (semantic_image_blur_shader != nullptr) {
            wgpuShaderModuleRelease(semantic_image_blur_shader);
        }
        if (image_effect_texture_layout != nullptr) {
            wgpuBindGroupLayoutRelease(image_effect_texture_layout);
        }
        if (image_effect_uniform_layout != nullptr) {
            wgpuBindGroupLayoutRelease(image_effect_uniform_layout);
        }
        if (image_effect_shader != nullptr) {
            wgpuShaderModuleRelease(image_effect_shader);
        }
        if (image_mask_chain_color_matrix_pipeline != nullptr) {
            wgpuRenderPipelineRelease(image_mask_chain_color_matrix_pipeline);
        }
        if (image_mask_chain_pipeline != nullptr) {
            wgpuRenderPipelineRelease(image_mask_chain_pipeline);
        }
        if (image_color_matrix_pipeline != nullptr) {
            wgpuRenderPipelineRelease(image_color_matrix_pipeline);
        }
        if (image_mask_pipeline != nullptr) {
            wgpuRenderPipelineRelease(image_mask_pipeline);
        }
        if (image_straight_mask_pipeline != nullptr) {
            wgpuRenderPipelineRelease(image_straight_mask_pipeline);
        }
        if (image_mask_layout != nullptr) {
            wgpuBindGroupLayoutRelease(image_mask_layout);
        }
        if (image_index_buffer != nullptr) {
            wgpuBufferDestroy(image_index_buffer);
            wgpuBufferRelease(image_index_buffer);
        }
        if (image_vertex_buffer != nullptr) {
            wgpuBufferDestroy(image_vertex_buffer);
            wgpuBufferRelease(image_vertex_buffer);
        }
        if (image_texture_bind_group != nullptr) {
            wgpuBindGroupRelease(image_texture_bind_group);
        }
        if (image_texture_view != nullptr) {
            wgpuTextureViewRelease(image_texture_view);
        }
        if (image_texture != nullptr) {
            wgpuTextureDestroy(image_texture);
            wgpuTextureRelease(image_texture);
        }
        if (image_linear_sampler != nullptr) {
            wgpuSamplerRelease(image_linear_sampler);
        }
        if (image_nearest_sampler != nullptr) {
            wgpuSamplerRelease(image_nearest_sampler);
        }
        if (image_mipmap_sampler != nullptr) {
            wgpuSamplerRelease(image_mipmap_sampler);
        }
        for (auto sampler : image_filtered_samplers) {
            if (sampler != nullptr) {
                wgpuSamplerRelease(sampler);
            }
        }
        for (auto sampler : image_anisotropic_samplers) {
            if (sampler != nullptr) {
                wgpuSamplerRelease(sampler);
            }
        }
        for (auto sampler : image_addressed_samplers) {
            if (sampler != nullptr) {
                wgpuSamplerRelease(sampler);
            }
        }
        if (image_uniform_bind_group != nullptr) {
            wgpuBindGroupRelease(image_uniform_bind_group);
        }
        if (image_uniform_buffer != nullptr) {
            wgpuBufferDestroy(image_uniform_buffer);
            wgpuBufferRelease(image_uniform_buffer);
        }
        if (image_texture_layout != nullptr) {
            wgpuBindGroupLayoutRelease(image_texture_layout);
        }
        if (image_uniform_layout != nullptr) {
            wgpuBindGroupLayoutRelease(image_uniform_layout);
        }
        if (image_pipeline != nullptr) {
            wgpuRenderPipelineRelease(image_pipeline);
        }
        if (image_shader != nullptr) {
            wgpuShaderModuleRelease(image_shader);
        }
        if (text_atlas_bind_group != nullptr) {
            wgpuBindGroupRelease(text_atlas_bind_group);
        }
        if (glyph_atlas_texture_view != nullptr) {
            wgpuTextureViewRelease(glyph_atlas_texture_view);
        }
        if (glyph_atlas_texture != nullptr) {
            wgpuTextureDestroy(glyph_atlas_texture);
            wgpuTextureRelease(glyph_atlas_texture);
        }
        if (color_glyph_atlas_texture_view != nullptr) {
            wgpuTextureViewRelease(color_glyph_atlas_texture_view);
        }
        if (color_glyph_atlas_texture != nullptr) {
            wgpuTextureDestroy(color_glyph_atlas_texture);
            wgpuTextureRelease(color_glyph_atlas_texture);
        }
        if (glyph_atlas_sampler != nullptr) {
            wgpuSamplerRelease(glyph_atlas_sampler);
        }
        if (text_uniform_layout != nullptr) {
            wgpuBindGroupLayoutRelease(text_uniform_layout);
        }
        if (text_atlas_layout != nullptr) {
            wgpuBindGroupLayoutRelease(text_atlas_layout);
        }
        if (text_pipeline != nullptr) {
            wgpuRenderPipelineRelease(text_pipeline);
        }
        if (text_masked_pipeline != nullptr) {
            wgpuRenderPipelineRelease(text_masked_pipeline);
        }
        if (text_mask_chain_pipeline != nullptr) {
            wgpuRenderPipelineRelease(text_mask_chain_pipeline);
        }
        if (text_shader != nullptr) {
            wgpuShaderModuleRelease(text_shader);
        }
        if (glyph_raster_pipeline != nullptr) {
            wgpuComputePipelineRelease(glyph_raster_pipeline);
        }
        rgb_glyph_pipelines.reset();
        binary_glyph_pipelines.reset();
        target_clear_pipelines.reset();
        if (glyph_raster_fallback_pipeline != nullptr) {
            wgpuRenderPipelineRelease(glyph_raster_fallback_pipeline);
        }
        if (glyph_raster_fallback_pipeline_layout != nullptr) {
            wgpuPipelineLayoutRelease(glyph_raster_fallback_pipeline_layout);
        }
        if (glyph_raster_fallback_layout != nullptr) {
            wgpuBindGroupLayoutRelease(glyph_raster_fallback_layout);
        }
        if (glyph_raster_pipeline_layout != nullptr) {
            wgpuPipelineLayoutRelease(glyph_raster_pipeline_layout);
        }
        if (glyph_raster_layout != nullptr) {
            wgpuBindGroupLayoutRelease(glyph_raster_layout);
        }
        if (glyph_raster_shader != nullptr) {
            wgpuShaderModuleRelease(glyph_raster_shader);
        }
        if (path_atlas_bind_group != nullptr) {
            wgpuBindGroupRelease(path_atlas_bind_group);
        }
        if (path_atlas_texture_view != nullptr) {
            wgpuTextureViewRelease(path_atlas_texture_view);
        }
        if (path_atlas_texture != nullptr) {
            wgpuTextureDestroy(path_atlas_texture);
            wgpuTextureRelease(path_atlas_texture);
        }
        if (path_atlas_sampler != nullptr) {
            wgpuSamplerRelease(path_atlas_sampler);
        }
        if (path_raster_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_raster_pipeline);
        }
        if (path_raster_ordinary_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_raster_ordinary_pipeline);
        }
        if (path_raster_single_path_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_raster_single_path_pipeline);
        }
        if (path_raster_linear_path_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_raster_linear_path_pipeline);
        }
        if (path_raster_cubic_path_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_raster_cubic_path_pipeline);
        }
        if (path_raster_linear_winding_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_raster_linear_winding_pipeline);
        }
        if (path_split_leaf_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_split_leaf_pipeline);
        }
        if (path_split_signed_leaf_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_split_signed_leaf_pipeline);
        }
        if (path_split_signed_rows_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_split_signed_rows_pipeline);
        }
        if (path_split_signed_coverage_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_split_signed_coverage_pipeline);
        }
        if (path_split_boolean_combine_pipeline != nullptr) {
            wgpuComputePipelineRelease(path_split_boolean_combine_pipeline);
        }
        if (path_raster_pipeline_layout != nullptr) {
            wgpuPipelineLayoutRelease(path_raster_pipeline_layout);
        }
        if (path_raster_fallback_linear_pipeline != nullptr) {
            wgpuRenderPipelineRelease(path_raster_fallback_linear_pipeline);
        }
        if (path_raster_fallback_cubic_pipeline != nullptr) {
            wgpuRenderPipelineRelease(path_raster_fallback_cubic_pipeline);
        }
        if (path_raster_fallback_single_pipeline != nullptr) {
            wgpuRenderPipelineRelease(path_raster_fallback_single_pipeline);
        }
        if (path_raster_fallback_ordinary_pipeline != nullptr) {
            wgpuRenderPipelineRelease(path_raster_fallback_ordinary_pipeline);
        }
        if (path_raster_fallback_signed_pipeline != nullptr) {
            wgpuRenderPipelineRelease(path_raster_fallback_signed_pipeline);
        }
        if (path_raster_fallback_linear_winding_pipeline != nullptr) {
            wgpuRenderPipelineRelease(path_raster_fallback_linear_winding_pipeline);
        }
        if (path_raster_fallback_pipeline_layout != nullptr) {
            wgpuPipelineLayoutRelease(path_raster_fallback_pipeline_layout);
        }
        if (path_raster_fallback_layout != nullptr) {
            wgpuBindGroupLayoutRelease(path_raster_fallback_layout);
        }
        if (path_raster_fallback_shader != nullptr) {
            wgpuShaderModuleRelease(path_raster_fallback_shader);
        }
        if (path_scatter_pipeline != nullptr) {
            wgpuRenderPipelineRelease(path_scatter_pipeline);
        }
        if (path_scatter_pipeline_layout != nullptr) {
            wgpuPipelineLayoutRelease(path_scatter_pipeline_layout);
        }
        if (path_scatter_layout != nullptr) {
            wgpuBindGroupLayoutRelease(path_scatter_layout);
        }
        if (path_scatter_shader != nullptr) {
            wgpuShaderModuleRelease(path_scatter_shader);
        }
        if (path_raster_layout != nullptr) {
            wgpuBindGroupLayoutRelease(path_raster_layout);
        }
        if (path_raster_shader != nullptr) {
            wgpuShaderModuleRelease(path_raster_shader);
        }
        if (path_signed_winding_leaf_shader != nullptr) {
            wgpuShaderModuleRelease(path_signed_winding_leaf_shader);
        }
        if (path_signed_winding_evaluate_shader != nullptr) {
            wgpuShaderModuleRelease(path_signed_winding_evaluate_shader);
        }
        if (path_signed_winding_coverage_shader != nullptr) {
            wgpuShaderModuleRelease(path_signed_winding_coverage_shader);
        }
        if (uniform_bind_group != nullptr) {
            wgpuBindGroupRelease(uniform_bind_group);
        }
        if (analytic_atlas_bind_group != nullptr) {
            wgpuBindGroupRelease(analytic_atlas_bind_group);
        }
        if (analytic_sentinel_texture_view != nullptr) {
            wgpuTextureViewRelease(analytic_sentinel_texture_view);
        }
        if (analytic_sentinel_texture != nullptr) {
            wgpuTextureDestroy(analytic_sentinel_texture);
            wgpuTextureRelease(analytic_sentinel_texture);
        }
        if (analytic_sentinel_sampler != nullptr) {
            wgpuSamplerRelease(analytic_sentinel_sampler);
        }
        if (analytic_uniform_buffer != nullptr) {
            wgpuBufferDestroy(analytic_uniform_buffer);
            wgpuBufferRelease(analytic_uniform_buffer);
        }
        if (uniform_buffer != nullptr) {
            wgpuBufferDestroy(uniform_buffer);
            wgpuBufferRelease(uniform_buffer);
        }
        if (uniform_layout != nullptr && !borrows_shared_vector_pipeline) {
            wgpuBindGroupLayoutRelease(uniform_layout);
        }
        if (analytic_uniform_layout != nullptr && borrowed_analytic_pipeline == nullptr) {
            wgpuBindGroupLayoutRelease(analytic_uniform_layout);
        }
        if (analytic_atlas_layout != nullptr && borrowed_analytic_pipeline == nullptr) {
            wgpuBindGroupLayoutRelease(analytic_atlas_layout);
        }
        if (analytic_pipeline != nullptr && analytic_pipeline != borrowed_analytic_pipeline) {
            wgpuRenderPipelineRelease(analytic_pipeline);
        }
        if (analytic_masked_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_masked_pipeline);
        }
        if (analytic_solid_box_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_solid_box_pipeline);
        }
        if (analytic_gradient_box_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_gradient_box_pipeline);
        }
        if (analytic_gradient_box_masked_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_gradient_box_masked_pipeline);
        }
        if (analytic_gradient_box_chain_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_gradient_box_chain_pipeline);
        }
        if (analytic_solid_path_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_solid_path_pipeline);
        }
        if (analytic_solid_path_masked_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_solid_path_masked_pipeline);
        }
        if (analytic_solid_path_chain_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_solid_path_chain_pipeline);
        }
        if (analytic_opaque_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_opaque_pipeline);
        }
        if (analytic_mask_chain_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_mask_chain_pipeline);
        }
        if (analytic_brush_mask_pipeline != nullptr) {
            wgpuRenderPipelineRelease(analytic_brush_mask_pipeline);
        }
        if (native_solid_box_pipeline != nullptr) {
            wgpuRenderPipelineRelease(native_solid_box_pipeline);
        }
        if (native_solid_box_opaque_pipeline != nullptr) {
            wgpuRenderPipelineRelease(native_solid_box_opaque_pipeline);
        }
        if (native_stroke_pipeline != nullptr) {
            wgpuRenderPipelineRelease(native_stroke_pipeline);
        }
        if (native_monotone_area_pipeline != nullptr) {
            wgpuRenderPipelineRelease(native_monotone_area_pipeline);
        }
        if (native_image_clip_pipeline != nullptr) {
            wgpuRenderPipelineRelease(native_image_clip_pipeline);
        }
        if (native_text_clip_pipeline != nullptr) {
            wgpuRenderPipelineRelease(native_text_clip_pipeline);
        }
        if (native_text_upright_pipeline != nullptr) {
            wgpuRenderPipelineRelease(native_text_upright_pipeline);
        }
        if (native_ui_batch_pipeline != nullptr) {
            wgpuRenderPipelineRelease(native_ui_batch_pipeline);
        }
        if (native_fast_uniform_layout != nullptr) {
            wgpuBindGroupLayoutRelease(native_fast_uniform_layout);
        }
        if (native_text_clip_uniform_layout != nullptr) {
            wgpuBindGroupLayoutRelease(native_text_clip_uniform_layout);
        }
        if (native_solid_box_shader != nullptr) {
            wgpuShaderModuleRelease(native_solid_box_shader);
        }
        if (native_stroke_shader != nullptr) {
            wgpuShaderModuleRelease(native_stroke_shader);
        }
        if (native_monotone_area_shader != nullptr) {
            wgpuShaderModuleRelease(native_monotone_area_shader);
        }
        if (native_image_clip_shader != nullptr) {
            wgpuShaderModuleRelease(native_image_clip_shader);
        }
        if (native_text_clip_shader != nullptr) {
            wgpuShaderModuleRelease(native_text_clip_shader);
        }
        if (native_text_upright_shader != nullptr) {
            wgpuShaderModuleRelease(native_text_upright_shader);
        }
        if (native_ui_batch_shader != nullptr) {
            wgpuShaderModuleRelease(native_ui_batch_shader);
        }
        if (solid_rect_shader != nullptr) {
            wgpuShaderModuleRelease(solid_rect_shader);
        }
        if (solid_box_family_shader != nullptr) {
            wgpuShaderModuleRelease(solid_box_family_shader);
        }
        if (gradient_box_shader != nullptr) {
            wgpuShaderModuleRelease(gradient_box_shader);
        }
        if (solid_path_shader != nullptr) {
            wgpuShaderModuleRelease(solid_path_shader);
        }
        if (image_unmasked_shader != nullptr) {
            wgpuShaderModuleRelease(image_unmasked_shader);
        }
        if (semantic_mask_chain_layout != nullptr) {
            wgpuBindGroupLayoutRelease(semantic_mask_chain_layout);
        }
        if (pipeline != nullptr && (!borrows_shared_vector_pipeline || owns_solid_pipeline)) {
            wgpuRenderPipelineRelease(pipeline);
        }
        if (shader != nullptr && !borrows_shared_vector_shader) {
            wgpuShaderModuleRelease(shader);
        }
        if (queue != nullptr) {
            wgpuQueueRelease(queue);
        }
        if (device != nullptr) {
            wgpuDeviceRelease(device);
        }
        if (instance != nullptr) {
            progpu::native::webgpu::instance_release(instance);
        }
    }

    progpu_native_status fail(
        progpu_native_status status,
        const char* message) {
        last_error = message == nullptr ? "Unknown native renderer error." : message;
        return status;
    }

    bool is_owner_thread() const noexcept {
        return owner_thread == std::this_thread::get_id();
    }

    bool no_compute_raster_fallback() const noexcept {
        return (engine_flags & PROGPU_NATIVE_ENGINE_NO_COMPUTE_RASTER_FALLBACK) != 0U;
    }

    bool glyph_uses_raster_shader() const noexcept {
        return (engine_flags & (PROGPU_NATIVE_ENGINE_GLYPH_RASTER_SHADER_FALLBACK |
                PROGPU_NATIVE_ENGINE_NO_COMPUTE_RASTER_FALLBACK)) != 0U &&
            (engine_flags & (PROGPU_NATIVE_ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK |
                PROGPU_NATIVE_ENGINE_GLYPH_SCALAR_CPU_FALLBACK)) == 0U;
    }

    bool ensure_vertex_buffer(std::uint64_t required_size) {
        if (required_size <= compiled->vertex_buffer_size && compiled->vertex_buffer != nullptr) {
            return true;
        }

        std::uint64_t new_size = 0U;
        if (!progpu::native::try_calculate_buffer_capacity(
                compiled->vertex_buffer_size,
                required_size,
                first_buffer_size(initial_vertex_buffer_size),
                max_buffer_size,
                new_size)) {
            return false;
        }

        WGPUBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view("ProGPU native vector vertex buffer");
        descriptor.usage = WGPUBufferUsage_Vertex | WGPUBufferUsage_CopyDst;
        descriptor.size = new_size;
        WGPUBuffer replacement = wgpuDeviceCreateBuffer(device, &descriptor);
        if (replacement == nullptr) {
            return false;
        }

        if (compiled->vertex_buffer != nullptr) {
            wgpuBufferDestroy(compiled->vertex_buffer);
            wgpuBufferRelease(compiled->vertex_buffer);
        }
        compiled->vertex_buffer = replacement;
        compiled->vertex_buffer_size = new_size;
        compiled->geometry_gpu_cache_valid = false;
        return true;
    }

    bool ensure_index_buffer(std::uint64_t required_size) {
        if (required_size <= compiled->index_buffer_size && compiled->index_buffer != nullptr) {
            return true;
        }

        std::uint64_t new_size = 0U;
        if (!progpu::native::try_calculate_buffer_capacity(
                compiled->index_buffer_size,
                required_size,
                first_buffer_size(initial_index_buffer_size),
                max_buffer_size,
                new_size)) {
            return false;
        }

        WGPUBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view("ProGPU native vector index buffer");
        descriptor.usage = WGPUBufferUsage_Index | WGPUBufferUsage_CopyDst;
        descriptor.size = new_size;
        WGPUBuffer replacement = wgpuDeviceCreateBuffer(device, &descriptor);
        if (replacement == nullptr) {
            return false;
        }

        if (compiled->index_buffer != nullptr) {
            wgpuBufferDestroy(compiled->index_buffer);
            wgpuBufferRelease(compiled->index_buffer);
        }
        compiled->index_buffer = replacement;
        compiled->index_buffer_size = new_size;
        compiled->geometry_gpu_cache_valid = false;
        return true;
    }

    bool ensure_path_vertex_buffer(std::uint64_t required_size) {
        if (required_size <= compiled->path_vertex_buffer_size &&
            compiled->path_vertex_buffer != nullptr) {
            return true;
        }
        std::uint64_t new_size = 0U;
        if (!progpu::native::try_calculate_buffer_capacity(
                compiled->path_vertex_buffer_size,
                required_size,
                first_buffer_size(initial_vertex_buffer_size),
                max_buffer_size,
                new_size)) {
            return false;
        }
        WGPUBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native retained path vertex buffer");
        descriptor.usage = WGPUBufferUsage_Vertex | WGPUBufferUsage_CopyDst;
        descriptor.size = new_size;
        WGPUBuffer replacement = wgpuDeviceCreateBuffer(device, &descriptor);
        if (replacement == nullptr) {
            return false;
        }
        if (compiled->path_vertex_buffer != nullptr) {
            wgpuBufferDestroy(compiled->path_vertex_buffer);
            wgpuBufferRelease(compiled->path_vertex_buffer);
        }
        compiled->path_vertex_buffer = replacement;
        compiled->path_vertex_mirror.invalidate();
        compiled->path_vertex_buffer_size = new_size;
        compiled->path_gpu_cache_valid = false;
        return true;
    }

    bool ensure_path_index_buffer(std::uint64_t required_size) {
        if (required_size <= compiled->path_index_buffer_size &&
            compiled->path_index_buffer != nullptr) {
            return true;
        }
        std::uint64_t new_size = 0U;
        if (!progpu::native::try_calculate_buffer_capacity(
                compiled->path_index_buffer_size,
                required_size,
                first_buffer_size(initial_index_buffer_size),
                max_buffer_size,
                new_size)) {
            return false;
        }
        WGPUBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native retained path index buffer");
        descriptor.usage = WGPUBufferUsage_Index | WGPUBufferUsage_CopyDst;
        descriptor.size = new_size;
        WGPUBuffer replacement = wgpuDeviceCreateBuffer(device, &descriptor);
        if (replacement == nullptr) {
            return false;
        }
        if (compiled->path_index_buffer != nullptr) {
            wgpuBufferDestroy(compiled->path_index_buffer);
            wgpuBufferRelease(compiled->path_index_buffer);
        }
        compiled->path_index_buffer = replacement;
        compiled->path_index_mirror.invalidate();
        compiled->path_index_buffer_size = new_size;
        compiled->path_gpu_cache_valid = false;
        return true;
    }

    bool ensure_text_vertex_buffer(std::uint64_t required_size) {
        if (required_size <= compiled->text_vertex_buffer_size &&
            compiled->text_vertex_buffer != nullptr) {
            return true;
        }
        std::uint64_t new_size = 0U;
        if (!progpu::native::try_calculate_buffer_capacity(
                compiled->text_vertex_buffer_size,
                required_size,
                first_buffer_size(initial_vertex_buffer_size),
                max_buffer_size,
                new_size)) {
            return false;
        }
        WGPUBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view("ProGPU native positioned glyph instances");
        descriptor.usage = WGPUBufferUsage_Vertex | WGPUBufferUsage_CopyDst;
        descriptor.size = new_size;
        WGPUBuffer replacement = wgpuDeviceCreateBuffer(device, &descriptor);
        if (replacement == nullptr) {
            return false;
        }
        if (compiled->text_vertex_buffer != nullptr) {
            wgpuBufferDestroy(compiled->text_vertex_buffer);
            wgpuBufferRelease(compiled->text_vertex_buffer);
        }
        compiled->text_vertex_buffer = replacement;
        compiled->text_vertex_mirror.invalidate();
        compiled->text_vertex_buffer_size = new_size;
        compiled->glyph_gpu_cache_valid = false;
        return true;
    }

    // The compiled scene the engine renders. It points at `compiled_root` unless a
    // group is being compiled into a structure of its own. Kept after the other
    // fields, with what stage 2 of #470 added after it: between the other fields it
    // moves their offsets, which cost about 1 % of a frame.
    semantic_compiled_scene compiled_root;
    semantic_compiled_scene* compiled = &compiled_root;
    // The groups compiled on their own, by scene id and group id (stage 2 of #470).
    std::unordered_map<std::uint64_t, semantic_group_tree_compiled> group_compiled;
    std::uint64_t group_frame_clock = 0U;
    // The last compile serial given to a group (`semantic_group_compiled`).
    std::uint64_t group_compile_serial = 0U;
    // Set while a group is compiled: render_scene stops after the compile phase.
    bool semantic_compile_only = false;
    // The tiles of the path atlas the scene path keeps across compiles.
    progpu::native::path_atlas_cache path_atlas_cache;
    // The threads that make the streams of a frame's groups ahead of its walk
    // (step 18 of stage 2), the caller included, and the groups of the frame
    // to make them for. The pool starts its workers the first time a frame
    // has enough of them, and joins them when the engine goes.
    // PROGPU_NATIVE_GROUP_COMPILE_THREADS, read when an engine is made, sets their
    // number (1: the engine's thread alone); without it the engine takes its
    // performance cores, at most four.
    static std::uint32_t configured_group_compile_threads() noexcept {
#if defined(_WIN32)
        char* value = nullptr;
        std::size_t length = 0U;
        if (_dupenv_s(&value, &length, "PROGPU_NATIVE_GROUP_COMPILE_THREADS") == 0 && value != nullptr) {
            char* end = nullptr;
            const unsigned long threads = std::strtoul(value, &end, 10);
            const bool valid = end != value && *end == '\0' && threads >= 1UL && threads <= 64UL;
            std::free(value);
            if (valid) {
                return static_cast<std::uint32_t>(threads);
            }
        }
#else
        if (const char* value = std::getenv("PROGPU_NATIVE_GROUP_COMPILE_THREADS"); value != nullptr) {
            char* end = nullptr;
            const unsigned long threads = std::strtoul(value, &end, 10);
            if (end != value && *end == '\0' && threads >= 1UL && threads <= 64UL) {
                return static_cast<std::uint32_t>(threads);
            }
        }
#endif
        return progpu::native::worker_pool::default_threads(4U);
    }
    std::uint32_t group_compile_threads = configured_group_compile_threads();
    std::unique_ptr<progpu::native::worker_pool> group_workers;
    // The bytes of group content from which a frame's work on the groups goes to
    // the worker threads: below them it stays on the engine's thread, so that a
    // frame with a few changed groups wakes no thread (about 50 analytic groups
    // of the group benchmark).
    static constexpr std::uint64_t group_parallel_bytes = 32U * 1024U;
    // The pool, made the first time it is asked for; null with one thread, or
    // when it cannot be made (the engine's thread then does the work).
    progpu::native::worker_pool* group_worker_pool() noexcept {
        if (group_workers == nullptr && group_compile_threads > 1U) {
            try {
                group_workers = std::make_unique<progpu::native::worker_pool>(group_compile_threads);
            } catch (...) {
                group_compile_threads = 1U;
            }
        }
        return group_workers.get();
    }
    struct group_prepare_item {
        semantic_group_compiled* record = nullptr;
        const progpu::native::groups::group* value = nullptr;
        progpu_native_affine_2d transform{};
    };
    std::vector<group_prepare_item> group_prepare_items;
    // What the glyph atlas did since the engine was made, for the memory census:
    // tiles rasterized, the bytes uploaded for that work, the calls with such
    // work, and the outlines found in the atlas.
    struct glyph_census_counters {
        std::uint64_t tiles_rasterized = 0U;
        std::uint64_t raster_upload_bytes = 0U;
        std::uint64_t raster_batches = 0U;
        std::uint64_t tiles_reused = 0U;
    };
    glyph_census_counters glyph_census;
    // Whether a tree may be drawn from its shared page (#471). With
    // PROGPU_NATIVE_GROUP_SHARED_PAGE=0, read when an engine is made, every tree is
    // drawn from its groups' own buffers: for tests of that root pass.
    static bool configured_group_shared_page() noexcept {
#if defined(_WIN32)
        char* value = nullptr;
        std::size_t length = 0U;
        if (_dupenv_s(&value, &length, "PROGPU_NATIVE_GROUP_SHARED_PAGE") != 0 || value == nullptr) {
            return true;
        }
        const bool enabled = std::strcmp(value, "0") != 0;
        std::free(value);
        return enabled;
#else
        const char* value = std::getenv("PROGPU_NATIVE_GROUP_SHARED_PAGE");
        return value == nullptr || std::strcmp(value, "0") != 0;
#endif
    }
    bool group_shared_page = configured_group_shared_page();
};
