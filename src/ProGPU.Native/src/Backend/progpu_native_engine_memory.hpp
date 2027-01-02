#pragma once

#include "progpu_native_engine.hpp"

#include <unordered_set>

namespace progpu::native {

inline void collect_memory(gpu_memory_inventory& inventory, const semantic_shader_binding& value) {
    if (value.sampler_picture) inventory.texture(value.sampler_picture->texture);
    if (value.input_picture) inventory.texture(value.input_picture->texture);
    inventory.buffer(value.uniforms);
}

inline void collect_memory(gpu_memory_inventory& inventory, const path_raster_resources& value) {
    inventory.buffer(value.uniforms);
    for (auto buffer : value.split_leaf_uniforms) inventory.buffer(buffer);
    for (auto buffer : value.split_signed_leaf_uniforms) inventory.buffer(buffer);
    inventory.buffer(value.records);
    inventory.buffer(value.segments);
    inventory.buffer(value.coverage);
    inventory.buffer(value.scatter_rasters);
    inventory.buffer(value.binary_horizontal);
    inventory.buffer(value.coverage_combine_uniforms);
    inventory.buffer(value.signed_coverage_combine_uniforms);
    inventory.buffer(value.rgb_policy);
    inventory.buffer(value.rgb_instances);
    inventory.buffer(value.rgb_cells);
    inventory.buffer(value.rgb_references);
    inventory.buffer(value.rgb_frame);
    inventory.texture(value.rgb_coverage);
    inventory.texture(value.rgb_backdrop);
}

inline void collect_memory(gpu_memory_inventory& inventory, const semantic_layer_slot& value) {
    inventory.texture(value.texture);
    inventory.texture(value.depth_texture);
    inventory.buffer(value.uniform_buffer);
    for (auto texture : value.effect_textures) inventory.texture(texture);
    // bound_analytic_brush_buffer, bound_analytic_gradient_buffer and
    // bound_text_style_buffer are non-owning binding-cache identity keys.
    // They may be stale after invalidation; never dereference those keys.
}

inline void collect_memory(gpu_memory_inventory& inventory, const semantic_image_draw& value) {
    inventory.texture(value.texture);
    if (value.picture_backing) inventory.texture(value.picture_backing->texture);
    inventory.buffer(value.color_matrix_buffer);
    inventory.buffer(value.effect_uniform_buffer);
    inventory.buffer(value.effect_mask_uniform_buffer);
    inventory.texture(value.blur_intermediate_texture);
    inventory.texture(value.blur_output_texture);
    inventory.buffer(value.blur_horizontal_uniform_buffer);
    inventory.buffer(value.blur_vertical_uniform_buffer);
}

// The buffers a compiled scene owns: the engine's own, or a retained group's.
inline void collect_memory(gpu_memory_inventory& inventory, const semantic_compiled_scene& value) {
    inventory.buffer(value.analytic_brush_buffer);
    inventory.buffer(value.analytic_gradient_buffer);
    inventory.buffer(value.text_style_buffer);
    inventory.buffer(value.text_vertex_buffer);
    inventory.buffer(value.vertex_buffer);
    inventory.buffer(value.index_buffer);
    inventory.buffer(value.path_vertex_buffer);
    inventory.buffer(value.path_index_buffer);
    inventory.buffer(value.batched_analytic_index_buffer);
    inventory.buffer(value.batched_path_index_buffer);
    inventory.buffer(value.batched_glyph_buffer);
    inventory.buffer(value.batched_upright_glyph_buffer);
    inventory.buffer(value.inline_analytic_clip_buffer);
    inventory.buffer(value.solid_box_buffer);
    inventory.buffer(value.batched_solid_box_buffer);
    inventory.buffer(value.batched_ui_batch_buffer);
    inventory.buffer(value.stroke_buffer);
    inventory.buffer(value.batched_stroke_buffer);
    inventory.buffer(value.monotone_area_buffer);
    inventory.buffer(value.batched_monotone_area_buffer);
    inventory.buffer(value.transform_uniform_buffer);
    inventory.buffer(value.analytic_cache.vertex_buffer);
    inventory.buffer(value.analytic_cache.index_buffer);
    inventory.buffer(value.image_cache.vertex_buffer);
    inventory.buffer(value.image_cache.batched_vertex_buffer);
    inventory.buffer(value.scene_3d_cache.camera_buffer);
    inventory.buffer(value.scene_3d_cache.line_buffer);
    inventory.buffer(value.scene_3d_cache.mesh_buffer);
    inventory.buffer(value.scene_3d_cache.vertex_buffer);
    inventory.buffer(value.scene_3d_cache.index_buffer);
    inventory.buffer(value.scene_3d_cache.edge_buffer);
    inventory.buffer(value.scene_3d_cache.light_buffer);
    inventory.buffer(value.scene_3d_cache.material_buffer);
    inventory.buffer(value.scene_3d_cache.material_gradient_stop_buffer);
}

// The retained groups of a tree compiled on their own and their shared page.
inline void collect_memory(gpu_memory_inventory& inventory, const semantic_group_tree_compiled& value) {
    for (const auto& entry : value.groups) {
        collect_memory(inventory, entry.second.scene);
    }
    inventory.buffer(value.page.vertex_buffer);
    inventory.buffer(value.page.index_buffer);
    inventory.buffer(value.page.brush_buffer);
    inventory.buffer(value.page.stop_buffer);
    inventory.buffer(value.page.glyph_buffer);
    inventory.buffer(value.page.style_buffer);
}

inline void collect_engine_memory(
    gpu_memory_inventory& inventory,
    progpu_native_engine& engine) {
    // Enumerate the owning graph, not draw counts, nominal atlas dimensions or
    // texture views. Shared picture/clip aliases are deduplicated by live handle.
#define B(field) inventory.buffer(engine.field)
#define T(field) inventory.texture(engine.field)
    B(uniform_buffer);
    B(analytic_uniform_buffer);
    B(glyph_paint_buffer);
    B(image_uniform_buffer);
    B(image_mask_uniform_buffer);
    B(image_vertex_buffer);
    B(image_index_buffer);
    B(layer_mask_uniform_buffer);
    B(group_blend_uniform_buffer);
    B(clip_compose_uniform_buffer);
    B(clip_vertex_buffer);
    B(clip_index_buffer);
    B(effect_blur_horizontal_uniform_buffer);
    B(effect_blur_vertical_uniform_buffer);
    B(effect_drop_shadow_uniform_buffer);
    for (auto buffer : engine.effect_chain_blur_horizontal_uniform_buffers) inventory.buffer(buffer);
    for (auto buffer : engine.effect_chain_blur_vertical_uniform_buffers) inventory.buffer(buffer);
    for (auto buffer : engine.effect_chain_drop_shadow_uniform_buffers) inventory.buffer(buffer);
    B(layer_uniform_buffer);
    B(layer_vertex_buffer);
    B(layer_index_buffer);
    B(semantic_hit_test_candidates);
    B(semantic_hit_test_dispatch_arguments);
    B(semantic_hit_test_query_buffer);
    B(semantic_hit_test_node_buffer);
    B(semantic_hit_test_primitive_index_buffer);
    B(semantic_hit_test_primitive_buffer);
    B(semantic_hit_test_result_buffer);
    B(semantic_hit_test_readback_buffer);
    B(semantic_hit_test_path_segment_buffer);
    B(semantic_layer_vertex_buffer);
    B(semantic_effect_uniform_buffer);
    B(semantic_advanced_blend_uniform_buffer);
    B(frame_capture_timestamp_resolve_buffer);
    B(frame_capture_timestamp_readback_buffer);
    T(analytic_sentinel_texture);
    T(path_atlas_texture);
    T(glyph_atlas_texture);
    T(color_glyph_atlas_texture);
    T(image_texture);
    T(layer_mask_dummy_texture);
    T(group_blend_source_texture);
    T(clip_atlas_texture);
    T(clip_node_texture);
    for (auto texture : engine.clip_accumulation_textures) inventory.texture(texture);
    for (auto texture : engine.effect_textures) inventory.texture(texture);
    for (auto texture : engine.effect_chain_textures) inventory.texture(texture);
    T(layer_texture);
    T(semantic_3d_sentinel_texture);
    T(semantic_hit_test_readback_texture);
#undef B
#undef T
    collect_memory(inventory, *engine.compiled);
    for (const auto& tree : engine.group_compiled) {
        collect_memory(inventory, tree.second);
    }
    for (const auto& picture : engine.compiled->picture_cache)
        if (picture) inventory.texture(picture->texture);
    for (const auto& picture : engine.semantic_picture_mask_cache)
        if (picture) inventory.texture(picture->texture);
    for (const auto& draw : engine.compiled->image_cache.draws) collect_memory(inventory, draw);
    for (const auto& [key, image] : engine.semantic_image_textures) inventory.texture(image.texture);
    for (const auto& slot : engine.semantic_layer_slots) collect_memory(inventory, slot);
    collect_memory(inventory, engine.semantic_root_slot);
    collect_memory(inventory, engine.semantic_advanced_source_slot);
    collect_memory(inventory, engine.semantic_layer_coverage_slot);
    collect_memory(inventory, engine.semantic_advanced_output_slot);
    for (const auto page : engine.layer_mask_slot_pages) inventory.buffer(page);
    for (const auto& span : engine.compiled->render_bundle_spans) {
        if (span.shader_effect) collect_memory(inventory, *span.shader_effect);
        inventory.buffer(span.mask_uniform_buffer);
        inventory.buffer(span.mask_chain_uniform_buffer);
        inventory.texture(span.mask_picture_backing
                ? span.mask_picture_backing->texture
                : span.mask_texture);
    }
    engine.retained_raster_resources.visit_resources([&](const auto& resources) {
        collect_memory(inventory, resources);
    });
    engine.raster_staging.visit([&](WGPUBuffer buffer) { inventory.buffer(buffer); });
    // Only external/borrowed bindings enter this distinct view count. Views of
    // owned textures above are aliases, not new allocations or borrowed images.
    inventory.borrowed_view(engine.image_mask_view);
    inventory.borrowed_view(engine.layer_external_mask_view);
    for (const auto& binding : engine.semantic_external_image_bindings)
        inventory.borrowed_view(binding.view);
    for (const auto& binding : engine.glyph_paint_texture_bindings)
        inventory.borrowed_view(binding.view);
    // glyph_paint_uniform_bindings owns only bind groups. Its buffer fields
    // are identity-only keys and must never be dereferenced by this inventory.
    if (engine.semantic_picture_child_engine) {
        collect_engine_memory(
            inventory, *engine.semantic_picture_child_engine);
    }
}

inline progpu_native_gpu_memory_snapshot collect_memory(progpu_native_engine& engine) {
    auto& inventory = engine.memory_inventory;
    inventory.reset();
    collect_engine_memory(inventory, engine);
    auto result = inventory.summarize();
    result.scene_id = engine.semantic_scene_id;
    result.scene_generation = engine.semantic_scene_generation;
    result.submission_index = engine.last_submission_index;
    result.retained_submission_batch_count = engine.retained_raster_resources.size();
    return result;
}

// The memory of an engine by owner (progpu_native_engine_get_memory_census).
class memory_census final {
public:
    explicit memory_census(progpu_native_memory_census& result) : result_(result) {}

    void buffer(progpu_native_memory_owner owner, WGPUBuffer value) {
        if (value == nullptr || !seen_.insert(value).second) return;
        result_.bytes[owner] += wgpuBufferGetSize(value);
        ++result_.objects[owner];
    }
    void texture(progpu_native_memory_owner owner, WGPUTexture value) {
        if (value == nullptr || !seen_.insert(value).second) return;
        std::uint64_t bytes = 0U;
        if (gpu_memory_inventory::texture_bytes(value, bytes)) result_.bytes[owner] += bytes;
        ++result_.objects[owner];
    }
    void cpu(progpu_native_memory_owner owner, std::uint64_t bytes, std::uint64_t objects = 1U) {
        result_.bytes[owner] += bytes;
        result_.objects[owner] += objects;
    }
    void bind_group(WGPUBindGroup value) {
        if (value != nullptr && seen_.insert(value).second) ++result_.bind_groups;
    }
    void bundles(std::uint64_t count) { result_.render_bundles += count; }

private:
    progpu_native_memory_census& result_;
    std::unordered_set<const void*> seen_;
};

// The heap bytes of what a compiled scene keeps on the CPU, apart from the
// mirrors of its buffers.
inline std::uint64_t compiled_scene_cpu_bytes(const semantic_compiled_scene& value) noexcept {
    std::uint64_t total = vector_bytes(value.group_plan.pages) +
        vector_bytes(value.brush_cache.brushes) + vector_bytes(value.brush_cache.gradient_stops) +
        vector_bytes(value.brush_cache.remapped_indices) + vector_bytes(value.brush_cache.command_draws) +
        vector_bytes(value.text_style_cache.styles) +
        vector_bytes(value.text_style_cache.command_style_indices) +
        vector_bytes(value.analytic_cache.draws) +
        vector_bytes(value.path_cache.paths) + vector_bytes(value.path_cache.source_frames) +
        vector_bytes(value.path_cache.segments) + vector_bytes(value.path_cache.boolean_nodes) +
        vector_bytes(value.path_cache.brush_indices) + vector_bytes(value.path_cache.draws) +
        vector_bytes(value.glyph_cache.outlines) + vector_bytes(value.glyph_cache.outline_entries) +
        vector_bytes(value.glyph_cache.segments) + vector_bytes(value.glyph_cache.glyphs) +
        vector_bytes(value.glyph_cache.style_indices) + vector_bytes(value.glyph_cache.paint_indices) +
        vector_bytes(value.glyph_cache.rendering_modes) + vector_bytes(value.glyph_cache.paints) +
        vector_bytes(value.glyph_cache.paint_resources) + vector_bytes(value.glyph_cache.color_bitmaps) +
        vector_bytes(value.glyph_cache.color_pixels) + vector_bytes(value.glyph_cache.color_bitmap_indices) +
        vector_bytes(value.glyph_cache.color_rasters) + vector_bytes(value.glyph_cache.draws) +
        hash_bytes(value.glyph_keys.indices) + vector_bytes(value.glyph_keys.outlines) +
        vector_bytes(value.glyph_keys.serials) + vector_bytes(value.glyph_keys.remap) +
        vector_bytes(value.glyph_keys.resource_starts) +
        vector_bytes(value.image_cache.draws) + vector_bytes(value.picture_cache) +
        vector_bytes(value.render_bundle_spans) + value.span_commands.memory_bytes() +
        value.span_bundles.memory_bytes() + vector_bytes(value.effect_dispatches) +
        vector_bytes(value.vertices) + vector_bytes(value.indices) +
        vector_bytes(value.primitive_brush_indices) + vector_bytes(value.polyline_brush_indices) +
        vector_bytes(value.spline_brush_indices) + vector_bytes(value.spline_segment_counts) +
        vector_bytes(value.brush_bytes) + vector_bytes(value.path_vertices) +
        vector_bytes(value.path_indices) + vector_bytes(value.path_brush_bytes) +
        vector_bytes(value.glyph_instances) + vector_bytes(value.glyph_source_alphas) +
        vector_bytes(value.batched_analytic_indices) + vector_bytes(value.batched_path_indices) +
        vector_bytes(value.batched_glyph_instances) +
        vector_bytes(value.upright_glyph_instances) +
        vector_bytes(value.batched_upright_glyph_instances) +
        vector_bytes(value.inline_analytic_clips) +
        vector_bytes(value.solid_box_instances) +
        vector_bytes(value.batched_solid_box_instances) +
        vector_bytes(value.batched_ui_batch_instances) +
        vector_bytes(value.stroke_instances) +
        vector_bytes(value.batched_stroke_instances);
    return total;
}

inline std::uint64_t compiled_scene_mirror_bytes(const semantic_compiled_scene& value) noexcept {
    return value.text_vertex_mirror.memory_bytes() + value.path_vertex_mirror.memory_bytes() +
        value.path_index_mirror.memory_bytes() + value.analytic_cache.vertex_mirror.memory_bytes() +
        value.analytic_cache.index_mirror.memory_bytes() + value.image_cache.vertex_mirror.memory_bytes() +
        value.batched_upright_glyph_mirror.memory_bytes() +
        value.inline_analytic_clip_mirror.memory_bytes() +
        value.batched_solid_box_mirror.memory_bytes() +
        value.batched_ui_batch_mirror.memory_bytes() +
        value.batched_stroke_mirror.memory_bytes();
}

// The GPU buffers and bind groups of a compiled scene, under `owner`, with its
// transform slot under `slot_owner`.
inline void census_compiled_scene_gpu(
    memory_census& census,
    const semantic_compiled_scene& value,
    progpu_native_memory_owner owner,
    progpu_native_memory_owner slot_owner) {
    census.buffer(slot_owner, value.transform_uniform_buffer);
    gpu_memory_inventory inventory;
    collect_memory(inventory, value);
    for (const auto buffer : inventory.buffers()) census.buffer(owner, buffer);
    census.bind_group(value.analytic_uniform_bind_group);
    census.bind_group(value.text_uniform_bind_group);
    census.bundles(value.span_bundles.bundle_count());
}

inline progpu_native_memory_census collect_census(progpu_native_engine& engine) {
    progpu_native_memory_census result{};
    result.struct_size = sizeof(result);
    result.owner_count = PROGPU_NATIVE_MEMORY_OWNER_COUNT;
    memory_census census(result);
    // The atlases.
    census.texture(PROGPU_NATIVE_MEMORY_GPU_GLYPH_ATLAS, engine.glyph_atlas_texture);
    census.texture(PROGPU_NATIVE_MEMORY_GPU_COLOR_GLYPH_ATLAS, engine.color_glyph_atlas_texture);
    census.texture(PROGPU_NATIVE_MEMORY_GPU_PATH_ATLAS, engine.path_atlas_texture);
    census.texture(PROGPU_NATIVE_MEMORY_GPU_CLIP, engine.clip_atlas_texture);
    census.texture(PROGPU_NATIVE_MEMORY_GPU_CLIP, engine.clip_node_texture);
    for (const auto texture : engine.clip_accumulation_textures) {
        census.texture(PROGPU_NATIVE_MEMORY_GPU_CLIP, texture);
    }
    // The retained groups: the shared pages, then each group's own compile.
    for (const auto& [scene_id, tree] : engine.group_compiled) {
        const auto& page = tree.page;
        census.buffer(PROGPU_NATIVE_MEMORY_GPU_GROUP_PAGES, page.vertex_buffer);
        census.buffer(PROGPU_NATIVE_MEMORY_GPU_GROUP_PAGES, page.index_buffer);
        census.buffer(PROGPU_NATIVE_MEMORY_GPU_GROUP_PAGES, page.brush_buffer);
        census.buffer(PROGPU_NATIVE_MEMORY_GPU_GROUP_PAGES, page.stop_buffer);
        census.buffer(PROGPU_NATIVE_MEMORY_GPU_GROUP_PAGES, page.glyph_buffer);
        census.buffer(PROGPU_NATIVE_MEMORY_GPU_GROUP_PAGES, page.style_buffer);
        census.bind_group(page.bind_group);
        census.bind_group(page.text_bind_group);
        census.cpu(PROGPU_NATIVE_MEMORY_CPU_GROUP_PAGES,
            vector_bytes(page.vertices) + vector_bytes(page.indices) + vector_bytes(page.brushes) +
            vector_bytes(page.stops) + vector_bytes(page.glyphs) + vector_bytes(page.styles) +
            vector_bytes(page.layout) + page.commands.memory_bytes() + vector_bytes(page.runs) +
            vector_bytes(page.source_draws) + vector_bytes(page.draw_map) +
            vector_bytes(page.batched_indices) + vector_bytes(page.batched_glyphs) +
            vector_bytes(page.draw_levels) + vector_bytes(page.draw_bounds) +
            vector_bytes(page.draw_bounded) + vector_bytes(page.write_ranges));
        std::uint64_t chunk_bytes = vector_bytes(tree.root_chunks);
        for (const auto& chunk : tree.root_chunks) {
            chunk_bytes += vector_bytes(chunk.key) + vector_bytes(chunk.runs);
            for (const auto& run : chunk.runs) census.bundles(run.bundle != nullptr ? 1U : 0U);
        }
        census.cpu(PROGPU_NATIVE_MEMORY_CPU_GROUP_COMPILED,
            hash_bytes(tree.groups) + vector_bytes(tree.order) + vector_bytes(tree.order_serials) +
            chunk_bytes, tree.groups.size());
        for (const auto& [group_id, group] : tree.groups) {
            census_compiled_scene_gpu(census, group.scene,
                PROGPU_NATIVE_MEMORY_GPU_GROUP_OWN, PROGPU_NATIVE_MEMORY_GPU_GROUP_SLOTS);
            census.cpu(PROGPU_NATIVE_MEMORY_CPU_GROUP_STREAMS,
                vector_bytes(group.stream) + vector_bytes(group.identities) +
                vector_bytes(group.prepared.stream) + vector_bytes(group.prepared.identities),
                0U);
            census.cpu(PROGPU_NATIVE_MEMORY_CPU_GROUP_COMPILED,
                compiled_scene_cpu_bytes(group.scene), 0U);
            census.cpu(PROGPU_NATIVE_MEMORY_CPU_GROUP_MIRRORS,
                compiled_scene_mirror_bytes(group.scene), 0U);
        }
    }
    for (const auto& [scene_id, tree] : engine.group_trees) {
        census.cpu(PROGPU_NATIVE_MEMORY_CPU_GROUP_TREES, tree.memory_bytes(), tree.size());
    }
    census.cpu(PROGPU_NATIVE_MEMORY_CPU_GROUP_TREES, hash_bytes(engine.group_trees), 0U);
    // The flattened streams of stage 1.
    std::uint64_t flattened = hash_bytes(engine.group_streams) + hash_bytes(engine.group_identities);
    for (const auto& [scene_id, stream] : engine.group_streams) flattened += vector_bytes(stream);
    for (const auto& [scene_id, identities] : engine.group_identities) flattened += vector_bytes(identities);
    census.cpu(PROGPU_NATIVE_MEMORY_CPU_GROUP_STREAMS, flattened, engine.group_streams.size());
    // The engine's own compiled scene.
    census_compiled_scene_gpu(census, engine.compiled_root,
        PROGPU_NATIVE_MEMORY_GPU_SCENE, PROGPU_NATIVE_MEMORY_GPU_SCENE);
    for (const auto& draw : engine.compiled_root.image_cache.draws) {
        gpu_memory_inventory inventory;
        collect_memory(inventory, draw);
        for (const auto buffer : inventory.buffers()) census.buffer(PROGPU_NATIVE_MEMORY_GPU_SCENE, buffer);
        for (const auto texture : inventory.textures()) census.texture(PROGPU_NATIVE_MEMORY_GPU_SCENE, texture);
    }
    // The textures of the images the streams carry, shared by the image pages.
    for (const auto& [key, image] : engine.semantic_image_textures) {
        census.texture(PROGPU_NATIVE_MEMORY_GPU_SCENE, image.texture);
    }
    census.cpu(PROGPU_NATIVE_MEMORY_CPU_SCENE, hash_bytes(engine.semantic_image_textures), 0U);
    census.cpu(PROGPU_NATIVE_MEMORY_CPU_SCENE,
        compiled_scene_cpu_bytes(engine.compiled_root) + compiled_scene_mirror_bytes(engine.compiled_root) +
        vector_bytes(engine.semantic_scene_snapshot) +
        vector_bytes(engine.semantic_hit_test_cpu_nodes) +
        vector_bytes(engine.semantic_hit_test_cpu_primitive_indices) +
        vector_bytes(engine.semantic_hit_test_cpu_primitives) +
        vector_bytes(engine.semantic_hit_test_cpu_path_segments) +
        vector_bytes(engine.semantic_hit_test_cpu_results) +
        vector_bytes(engine.frame_capture_active_passes) +
        vector_bytes(engine.frame_capture_last_bytes) +
        vector_bytes(engine.frame_capture_last.command_stream) +
        vector_bytes(engine.frame_capture_last.overdraw_grid) +
        vector_bytes(engine.frame_capture_last.passes));
    // Layers, effects and pictures.
    {
        gpu_memory_inventory inventory;
        for (const auto& slot : engine.semantic_layer_slots) collect_memory(inventory, slot);
        collect_memory(inventory, engine.semantic_root_slot);
        collect_memory(inventory, engine.semantic_advanced_source_slot);
        collect_memory(inventory, engine.semantic_layer_coverage_slot);
        collect_memory(inventory, engine.semantic_advanced_output_slot);
        inventory.texture(engine.layer_texture);
        inventory.texture(engine.group_blend_source_texture);
        for (const auto texture : engine.effect_textures) inventory.texture(texture);
        for (const auto texture : engine.effect_chain_textures) inventory.texture(texture);
        for (const auto& picture : engine.compiled_root.picture_cache)
            if (picture) inventory.texture(picture->texture);
        for (const auto& picture : engine.semantic_picture_mask_cache)
            if (picture) inventory.texture(picture->texture);
        for (const auto buffer : inventory.buffers()) census.buffer(PROGPU_NATIVE_MEMORY_GPU_LAYERS, buffer);
        for (const auto texture : inventory.textures()) census.texture(PROGPU_NATIVE_MEMORY_GPU_LAYERS, texture);
    }
    // The raster work still in flight, and the staging buffers kept for it.
    {
        gpu_memory_inventory inventory;
        engine.retained_raster_resources.visit_resources([&](const auto& resources) {
            collect_memory(inventory, resources);
        });
        // And the staging buffers kept for the next frames.
        engine.raster_staging.visit([&](WGPUBuffer buffer) { inventory.buffer(buffer); });
        for (const auto buffer : inventory.buffers())
            census.buffer(PROGPU_NATIVE_MEMORY_GPU_RASTER_STAGING, buffer);
        for (const auto texture : inventory.textures())
            census.texture(PROGPU_NATIVE_MEMORY_GPU_RASTER_STAGING, texture);
    }
    // Everything else the snapshot counts.
    {
        gpu_memory_inventory inventory;
        collect_engine_memory(inventory, engine);
        for (const auto buffer : inventory.buffers()) census.buffer(PROGPU_NATIVE_MEMORY_GPU_OTHER, buffer);
        for (const auto texture : inventory.textures()) census.texture(PROGPU_NATIVE_MEMORY_GPU_OTHER, texture);
    }
    // The caches of glyphs and paths.
    census.cpu(PROGPU_NATIVE_MEMORY_CPU_GLYPH_CACHE,
        engine.glyph_atlas_cache.memory_bytes() +
            (engine.glyph_outlines != nullptr ? engine.glyph_outlines->memory_bytes() : 0U) +
            vector_bytes(engine.glyph_rasters) + vector_bytes(engine.glyph_raster_outlines) +
            vector_bytes(engine.glyph_raster_segments) + vector_bytes(engine.glyph_raster_entries),
        engine.glyph_atlas_cache.size());
    census.cpu(PROGPU_NATIVE_MEMORY_CPU_PATH_CACHE,
        engine.path_atlas_cache.memory_bytes() + vector_bytes(engine.path_rasters),
        engine.path_atlas_cache.tile_count());
    std::uint64_t parked = vector_bytes(engine.semantic_parked_scenes);
    for (const auto& scene : engine.semantic_parked_scenes) parked += vector_bytes(scene.snapshot);
    census.cpu(PROGPU_NATIVE_MEMORY_CPU_PARKED_SCENES, parked, engine.semantic_parked_scenes.size());
    // The glyph atlas.
    result.glyph_atlas_edge = engine.glyph_atlas_texture != nullptr ? engine.glyph_atlas_size : 0U;
    result.glyph_atlas_tiles = engine.glyph_atlas_cache.size();
    engine.glyph_atlas_cache.visit_tiles([&](const glyph_atlas_tile& tile) {
        result.glyph_atlas_tile_texels +=
            static_cast<std::uint64_t>(tile.width + 2U) * (tile.height + 2U);
    });
    const auto& cursor = engine.glyph_atlas_cache.cursor();
    result.glyph_atlas_row_texels = engine.glyph_atlas_cache.empty()
        ? 0U
        : static_cast<std::uint64_t>(cursor.y + cursor.row_height + 2U) * result.glyph_atlas_edge;
    result.glyph_atlas_epoch = engine.glyph_atlas_cache.epoch();
    result.glyph_atlas_growths = engine.glyph_atlas_growth_count;
    result.glyph_tiles_rasterized = engine.glyph_census.tiles_rasterized;
    result.glyph_raster_upload_bytes = engine.glyph_census.raster_upload_bytes;
    result.glyph_raster_batches = engine.glyph_census.raster_batches;
    result.glyph_tiles_reused = engine.glyph_census.tiles_reused;
    result.glyph_atlas_clears = engine.glyph_atlas_cache.epoch() - 1U;
    result.path_atlas_edge = engine.path_atlas_texture != nullptr ? engine.path_atlas_size : 0U;
    result.path_atlas_tiles = engine.path_atlas_cache.tile_count();
    return result;
}

} // namespace progpu::native
