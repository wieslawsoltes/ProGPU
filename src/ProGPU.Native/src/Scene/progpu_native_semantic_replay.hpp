#pragma once

// Internal semantic replay records are compiled only after the selected
// WebGPU C header has declared the WGPU handle types.
#include "progpu_native.h"
#include "progpu_native_glyph_raster_identity.hpp"
#include "progpu_native_gpu_records.hpp"
#include "progpu_native_range_upload.hpp"
#include "progpu_native_semantic_brush.hpp"
#include "progpu_native_semantic_draw_merge.hpp"
#include "progpu_native_semantic_effect_cache.hpp"
#include "progpu_native_shader_effect_execution.hpp"
#include "progpu_native_rgb_glyph_execution.hpp"

#include <array>
#include <cstdint>
#include <memory>
#include <unordered_map>
#include <vector>

struct semantic_analytic_page {
    WGPUBuffer vertex_buffer = nullptr;
    WGPUBuffer index_buffer = nullptr;
    std::uint64_t vertex_buffer_size = 0U;
    std::uint64_t index_buffer_size = 0U;
    std::uint64_t vertex_bytes = 0U;
    std::uint64_t index_bytes = 0U;
    std::uint64_t scene_hash = 0U;
    float dpi_scale = 0.0F;
    std::uint32_t target_width = 0U;
    std::uint32_t target_height = 0U;
    bool cache_valid = false;
    std::vector<semantic_analytic_draw> draws;
    // Per-draw routing: 0 = legacy vector_vertex, 1 = instanced solid_box, 2 = instanced stroke.
    std::vector<std::uint8_t> draw_fast_kind;
    std::vector<std::uint32_t> draw_fast_index;
    std::vector<semantic_solid_box_draw> solid_box_draws;
    std::vector<semantic_stroke_draw> stroke_draws;
    // What the two buffers hold, so that a new page writes what changed.
    progpu::native::range_upload_mirror vertex_mirror;
    progpu::native::range_upload_mirror index_mirror;
};

struct semantic_source_path {
    bool physical = false;
    float offset_x = 0.F;
    float offset_y = 0.F;
    float dpi_x = 1.F;
    float dpi_y = 1.F;
};

struct semantic_path_page {
    std::uint64_t scene_hash = 0U;
    float dpi_scale = 0.0F;
    std::uint32_t target_width = 0U;
    std::uint32_t target_height = 0U;
    bool cache_valid = false;
    std::vector<progpu_native_scene_path_fill> paths;
    std::vector<semantic_source_path> source_frames;
    std::vector<progpu_native_path_segment> segments;
    std::vector<progpu_native_scene_path_boolean_node> boolean_nodes;
    std::vector<std::uint32_t> brush_indices;
    std::vector<semantic_path_draw> draws;
    std::vector<std::uint8_t> draw_fast_kind;
    std::vector<std::uint32_t> draw_fast_index;
    std::vector<semantic_monotone_area_draw> monotone_area_draws;
};

struct semantic_color_glyph_raster {
    std::uint32_t atlas_x = 0U;
    std::uint32_t atlas_y = 0U;
};

struct semantic_glyph_paint_resource {
    std::uint64_t resource_id = 0U;
    std::uint64_t generation = 0U;
};

struct semantic_glyph_page {
    std::uint64_t scene_hash = 0U;
    float dpi_scale = 0.0F;
    std::uint32_t target_width = 0U;
    std::uint32_t target_height = 0U;
    bool cache_valid = false;
    // Keep the pointer-free uint64 scene ABI in retained storage. Native
    // 64-bit execution reinterprets it after layout assertions; wasm32
    // performs one checked narrowing translation at execution time.
    std::vector<progpu_native_scene_glyph_outline> outlines;
    // Parallel to outlines when the page holds outlines registered with the
    // engine, empty otherwise: the registry serial of an outline, or zero for
    // an outline whose segments are in this page. A registered outline has no
    // segment range here.
    std::vector<std::uint64_t> outline_entries;
    std::vector<progpu_native_path_segment> segments;
    std::vector<progpu_native_positioned_glyph> glyphs;
    std::vector<std::uint32_t> style_indices;
    std::vector<std::uint32_t> inline_clips;
    std::vector<std::uint32_t> paint_indices;
    std::vector<std::uint32_t> rendering_modes;
    std::vector<progpu_native_scene_glyph_paint> paints;
    // Exact stable original identities, never global scene ordinals (which
    // can move while a family-local page remains valid). External views are
    // retained separately by the engine's original binding ownership.
    std::vector<semantic_glyph_paint_resource> paint_resources;
    std::vector<progpu_native_scene_color_glyph_bitmap> color_bitmaps;
    std::vector<std::byte> color_pixels;
    std::vector<std::uint32_t> color_bitmap_indices;
    std::vector<semantic_color_glyph_raster> color_rasters;
    std::vector<semantic_glyph_draw> draws;
};

// The registered outlines one frame names, found while the frame is checked:
// each distinct (outline, raster scale, subpixel phase) once, however many
// glyph resources name it, and for every key of every keyed resource the
// index of its distinct outline.
struct semantic_glyph_key_frame {
    std::unordered_map<progpu::native::glyph_atlas_key, std::uint32_t,
        progpu::native::glyph_atlas_key_hash> indices;
    std::vector<progpu_native_scene_glyph_outline> outlines;
    std::vector<std::uint64_t> serials;
    std::vector<std::uint32_t> remap;
    // By resource index: where the keys of that resource start in remap.
    std::vector<std::uint64_t> resource_starts;

    void reset() noexcept {
        indices.clear();
        outlines.clear();
        serials.clear();
        remap.clear();
        resource_starts.clear();
    }
};

struct semantic_glyph_paint_uniform_binding {
    // Identity-only keys. The bind group owns its resources; never query these
    // keys after their source container retires.
    WGPUBuffer uniform = nullptr;
    WGPUBuffer brushes = nullptr;
    WGPUBuffer stops = nullptr;
    WGPUBuffer paints = nullptr;
    WGPUBindGroup bind_group = nullptr;
};

struct semantic_glyph_paint_texture_binding {
    WGPUTextureView view = nullptr;
    WGPUSampler sampler = nullptr; // Identity-only; the bind group retains it.
    std::uint32_t kind = 0U;
    WGPUBindGroup bind_group = nullptr;
};

struct semantic_picture_backing {
    const progpu_native_engine* owner = nullptr;
    struct external_image_identity {
        std::uint64_t resource_id = 0U;
        std::uint64_t generation = 0U;
        std::uint32_t role = PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY;
        std::uintptr_t view = 0U;
        std::uint32_t width = 0U;
        std::uint32_t height = 0U;
    };

    WGPUTexture texture = nullptr;
    WGPUTextureView view = nullptr;
    progpu_native_scene_picture_image descriptor{};
    progpu_native_scene_presentation presentation{};
    std::uint64_t engine_flags = 0U;
    bool copy_source_compatible = false;
    std::vector<std::byte> scene;
    // Incremental picture-image history depends on the sideband image table.
    // Immutable mask rasters leave this empty because eligibility rejects
    // external-image dependencies recursively.
    std::vector<external_image_identity> external_images;
    ~semantic_picture_backing();
    std::uint64_t byte_cost() const noexcept {
        return static_cast<std::uint64_t>(descriptor.width) * descriptor.height * 4U + scene.size();
    }
};

struct semantic_image_draw {
    std::shared_ptr<semantic_picture_backing> picture_backing;
    WGPUTexture texture = nullptr;
    WGPUTextureView view = nullptr;
    WGPUBindGroup texture_bind_group = nullptr;
    WGPUBuffer color_matrix_buffer = nullptr;
    WGPUBindGroup color_matrix_bind_group = nullptr;
    WGPUBuffer effect_uniform_buffer = nullptr;
    WGPUBuffer effect_mask_uniform_buffer = nullptr;
    WGPUBindGroup effect_uniform_bind_group = nullptr;
    WGPUBindGroup effect_texture_bind_group = nullptr;
    WGPUBindGroup effect_dummy_mask_bind_group = nullptr;
    WGPUTexture blur_intermediate_texture = nullptr;
    WGPUTextureView blur_intermediate_view = nullptr;
    WGPUTexture blur_output_texture = nullptr;
    WGPUTextureView blur_output_view = nullptr;
    WGPUBuffer blur_horizontal_uniform_buffer = nullptr;
    WGPUBuffer blur_vertical_uniform_buffer = nullptr;
    WGPUBindGroup blur_horizontal_bind_group = nullptr;
    WGPUBindGroup blur_vertical_bind_group = nullptr;
    std::uint32_t first_vertex = 0U;
    std::uint32_t vertex_count = 4U;
    // The extent of its vertices in DIPs, for a draw whose vertex stage draws them
    // where they are (Texture.wgsl `vs_main`: neither an effect nor a live blur).
    float bounds_min[2]{};
    float bounds_max[2]{};
    bool bounded = false;
    std::uint32_t sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    bool has_color_matrix = false;
    bool has_effect = false;
    bool has_effect_mask = false;
    bool has_live_blur = false;
    bool blur_unfilterable_source = false;
    bool uses_inline_clip = false;
    std::uint32_t batch_group_id = 0U;
    bool batched_quads = false;
};

struct semantic_image_page {
    WGPUBuffer vertex_buffer = nullptr;
    std::uint64_t vertex_buffer_capacity = 0U;
    // What the buffer holds, so that a new page writes what changed.
    progpu::native::range_upload_mirror vertex_mirror;
    std::uint64_t vertex_bytes = 0U;
    std::vector<progpu::native::vector_vertex> cpu_vertices;
    std::vector<progpu::native::vector_vertex> batched_vertices;
    WGPUBuffer batched_vertex_buffer = nullptr;
    std::uint64_t batched_vertex_buffer_capacity = 0U;
    progpu::native::range_upload_mirror batched_vertex_mirror;
    std::uint64_t scene_hash = 0U;
    float dpi_scale = 0.0F;
    std::uint32_t target_width = 0U;
    std::uint32_t target_height = 0U;
    bool cache_valid = false;
    std::vector<semantic_image_draw> draws;
};

struct semantic_external_image_binding {
    std::uint64_t resource_id = 0U;
    std::uint64_t generation = 0U;
    std::uint32_t role = PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY;
    WGPUTextureView view = nullptr;
    std::uint32_t width = 0U;
    std::uint32_t height = 0U;
};

namespace progpu::native::three_d {

struct alignas(16) camera_record {
    progpu_native_matrix_4x4 projection{};
    progpu_native_matrix_4x4 view{};
    float camera_position[4]{};
    float viewport[4]{};
    float viewport_rect[4]{};
};

struct alignas(16) line_record {
    float start[4]{};
    float end[4]{};
    progpu_native_color color{};
    float thickness = 0.0F;
    float opacity = 0.0F;
    std::uint32_t camera_index = 0U;
    std::uint32_t flags = 0U;
    progpu_native_matrix_4x4 transform{};
};

struct alignas(16) mesh_record {
    std::uint32_t flags = 0U;
    std::uint32_t topology = 0U;
    std::uint32_t render_mode = 0U;
    std::uint32_t camera_index = 0U;
    std::uint32_t vertex_offset = 0U;
    std::uint32_t vertex_count = 0U;
    std::uint32_t index_offset = 0U;
    std::uint32_t index_count = 0U;
    progpu_native_matrix_4x4 model_transform{};
    progpu_native_matrix_4x4 normal_transform{};
    progpu_native_color color{};
    progpu_native_float_4 light_direction{};
    progpu_native_float_4 ambient_color{};
    progpu_native_float_4 specular_color{};
    progpu_native_float_4 material_ambient{};
    float opacity = 0.0F;
    std::uint32_t shading_mode = 0U;
    std::uint32_t material_image_resource_index = 0U;
    std::uint32_t material_factors = 0U;
    std::uint32_t light_offset = 0U;
    std::uint32_t light_count = 0U;
    std::uint32_t reserved0 = 0U;
    std::uint32_t reserved1 = 0U;
};

struct alignas(16) edge_record {
    std::array<float, 4U> start{};
    std::array<float, 4U> end{};
    std::array<float, 4U> first_normal{};
    std::array<float, 4U> second_normal{};
    std::uint32_t mesh_index = 0U;
    std::uint32_t topology = 0U;
    std::uint32_t reserved0 = 0U;
    std::uint32_t reserved1 = 0U;
};

static_assert(sizeof(camera_record) == 176U);
static_assert(sizeof(line_record) == 128U);
static_assert(sizeof(mesh_record) == 272U);
static_assert(sizeof(progpu_native_scene_mesh_3d) == 264U);
static_assert(sizeof(edge_record) == 80U);
static_assert(sizeof(progpu_native_scene_light_3d) == 80U);
static_assert(sizeof(progpu_native_scene_mesh_3d_vertex) == 48U);

} // namespace progpu::native::three_d

struct semantic_3d_draw {
    std::uint32_t kind = 0U;
    std::uint32_t first_record = 0U;
    std::uint32_t record_count = 0U;
};

struct semantic_3d_page {
    WGPUBuffer camera_buffer = nullptr;
    WGPUBuffer line_buffer = nullptr;
    WGPUBuffer mesh_buffer = nullptr;
    WGPUBuffer vertex_buffer = nullptr;
    WGPUBuffer index_buffer = nullptr;
    WGPUBuffer edge_buffer = nullptr;
    WGPUBuffer light_buffer = nullptr;
    WGPUBuffer material_buffer = nullptr;
    WGPUBuffer material_gradient_stop_buffer = nullptr;
    WGPUBindGroup bind_group = nullptr;
    std::vector<WGPUBindGroup> material_bind_groups;
    std::uint64_t scene_hash = 0U;
    float dpi_scale = 0.0F;
    std::uint32_t target_width = 0U;
    std::uint32_t target_height = 0U;
    bool cache_valid = false;
    std::vector<semantic_3d_draw> draws;
    std::vector<std::uint32_t> mesh_topologies;
    std::vector<std::uint32_t> mesh_flags;
    std::vector<std::uint32_t> mesh_face_flags;
    std::vector<std::uint32_t> mesh_index_counts;
    std::vector<std::uint32_t> mesh_edge_offsets;
    std::vector<std::uint32_t> mesh_edge_counts;
    std::vector<std::uint32_t> mesh_edge_vertex_counts;
};

enum class semantic_replay_kind : std::uint8_t {
    bundle,
    push_layer,
    pop_layer,
    rgb_glyphs,
    clear_target
};

// Owned CPU originals survive immutable-scene replacement and bundle reuse.
// GPU storage belongs to the encoder's existing submission retirement lease.
struct semantic_rgb_glyph_packet {
    progpu::native::execution::rgb_glyph_policy policy{};
    std::vector<progpu::native::execution::rgb_glyph_tile> tiles;
    std::vector<progpu_native_path_segment> segments;
};

struct semantic_effect_dispatch {
    std::uint32_t kind = PROGPU_NATIVE_GROUP_EFFECT_NONE;
    std::int32_t source_texture = -1;
    std::uint32_t horizontal_texture = 0U;
    std::uint32_t vertical_texture = 0U;
    std::uint32_t output_texture = 0U;
    std::uint32_t horizontal_uniform_offset = 0U;
    std::uint32_t vertical_uniform_offset = 0U;
    std::uint32_t drop_shadow_uniform_offset = 0U;
};

struct semantic_render_bundle_span {
    // A push or pop of a group drawn on a page before the root pass, and for a push its
    // rectangle on the page.
    bool group_page = false;
    std::uint32_t group_x = 0U;
    std::uint32_t group_y = 0U;
    std::uint32_t group_width = 0U;
    std::uint32_t group_height = 0U;
    std::shared_ptr<semantic_shader_binding> shader_effect;
    std::shared_ptr<const semantic_rgb_glyph_packet> rgb_glyphs;
    semantic_replay_kind kind = semantic_replay_kind::bundle;
    progpu_native_color clear_color{};
    // A span of kind bundle draws either by this bundle or, when it has none,
    // by its command list, replayed into the pass: the words from
    // command_offset on in the command store of the compiled scene.
    WGPURenderBundle bundle = nullptr;
    std::uint64_t command_offset = 0U;
    std::uint32_t command_count = 0U;
    std::uint32_t clip_x = 0U;
    std::uint32_t clip_y = 0U;
    std::uint32_t clip_width = 0U;
    std::uint32_t clip_height = 0U;
    std::uint32_t target_layer = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t source_layer = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t parent_layer = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t first_composite_vertex = 0U;
    // Zero means the default 4-vertex indexed quad; nonzero (3, 6, or 9) is a
    // non-indexed triangle list for a clipped perspective polygon composite.
    std::uint32_t composite_vertex_count = 0U;
    std::uint32_t first_resolve_vertex = 0U;
    std::uint32_t first_copy_vertex = 0U;
    std::uint32_t first_backdrop_resolve_vertex = 0U;
    std::uint32_t backdrop_source_x = 0U;
    std::uint32_t backdrop_source_y = 0U;
    std::uint32_t blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    std::uint32_t first_effect_dispatch = 0U;
    std::uint32_t effect_count = 0U;
    std::uint32_t final_effect_texture = 0U;
    std::uint64_t operation_id = 0U;
    WGPUBuffer mask_uniform_buffer = nullptr;
    WGPUBuffer mask_chain_uniform_buffer = nullptr;
    std::shared_ptr<semantic_picture_backing> mask_picture_backing;
    WGPUTexture mask_texture = nullptr;
    WGPUTextureView mask_texture_view = nullptr;
    WGPUBindGroup mask_bind_group = nullptr;
    // The uniform slot mask_bind_group binds, for a mask that has no buffer
    // of its own (progpu_native_mask_uniform_slots.hpp).
    std::uint32_t mask_slot = 0xFFFFFFFFU;
    WGPUBindGroup mask_chain_bind_group = nullptr;
    WGPUBindGroup advanced_blend_bind_group = nullptr;
    std::uint32_t advanced_uniform_offset = 0U;
    std::uint32_t target_width = 0U;
    std::uint32_t target_height = 0U;
    std::uint32_t source_width = 0U;
    std::uint32_t source_height = 0U;
    std::uint32_t draw_call_count = 0U;
    std::uint32_t mask_uniform_upload_bytes = 0U;
    std::uint32_t mask_source_x = 0U;
    std::uint32_t mask_source_y = 0U;
    std::uint64_t effect_cache_operation_id = 0U;
    std::uint64_t cache_identity = 0U;
    std::uint64_t cache_content_revision = 0U;
    bool uses_depth = false;
    bool backdrop = false;
    bool replace_axis_clip_background = false;
    bool axis_clip_composite = false;
    bool linear_byte_opacity = false;
    bool ignore_alpha = false;
    bool target_ignores_alpha = false;
    // Retained command identity also survives a completely clipped output,
    // for which no shader binding or input GPU capture is required.
    bool final_sample_shader = false;
    bool can_skip_content_on_effect_cache = false;
    bool cache_content = false;
    bool mask_uses_alpha_channel = false;
    bool has_composite_scissor = false;
    bool composite_drawable = true;
    bool composite_nearest = false;
    // True when a group-page pop_layer composite was inlined into the parent
    // target's unified span_draws; kept as a lightweight marker only so
    // open_groups in the page replay pass stays balanced.
    bool inlined_composite = false;
};

struct semantic_layer_slot {
    WGPUTexture texture = nullptr;
    WGPUTextureView view = nullptr;
    WGPUTexture depth_texture = nullptr;
    WGPUTextureView depth_view = nullptr;
    std::uint32_t depth_width = 0U;
    std::uint32_t depth_height = 0U;
    WGPUBindGroup bind_group = nullptr;
    WGPUBindGroup nearest_bind_group = nullptr;
    WGPUBuffer uniform_buffer = nullptr;
    WGPUBindGroup analytic_uniform_bind_group = nullptr;
    WGPUBindGroup text_uniform_bind_group = nullptr;
    WGPUBindGroup image_uniform_bind_group = nullptr;
    WGPUBindGroup native_fast_uniform_bind_group = nullptr;
    WGPUBindGroup native_text_clip_uniform_bind_group = nullptr;
    WGPUBuffer bound_analytic_brush_buffer = nullptr;
    WGPUBuffer bound_analytic_gradient_buffer = nullptr;
    WGPUBuffer bound_text_style_buffer = nullptr;
    WGPUBuffer bound_inline_clip_buffer = nullptr;
    WGPUBuffer bound_native_text_style_buffer = nullptr;
    progpu::native::gpu_uniforms cached_uniforms{};
    bool uniform_cache_valid = false;
    std::uint32_t width = 0U;
    std::uint32_t height = 0U;
    std::uint32_t generation = 0U;
    std::array<WGPUTexture, 3U> effect_textures{};
    std::array<WGPUTextureView, 3U> effect_views{};
    std::array<WGPUBindGroup, 3U> effect_output_bind_groups{};
    std::array<WGPUBindGroup, 12U> effect_blur_bind_groups{};
    std::array<WGPUBindGroup, 36U> effect_drop_shadow_bind_groups{};
    std::uint32_t effect_width = 0U;
    std::uint32_t effect_height = 0U;
    std::uint32_t effect_generation = 0U;
    progpu::native::effects::semantic_output_cache effect_output_cache{};
};
