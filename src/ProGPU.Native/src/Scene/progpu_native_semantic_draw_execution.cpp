#include "progpu_native_frame_execution_common.hpp"

namespace progpu::native::execution {

struct semantic_render_bundle_commands final {
    using encoder_type = WGPURenderBundleEncoder;

    static void set_pipeline(
        encoder_type encoder,
        WGPURenderPipeline pipeline) noexcept {
        wgpuRenderBundleEncoderSetPipeline(encoder, pipeline);
    }

    static void set_bind_group(
        encoder_type encoder,
        std::uint32_t index,
        WGPUBindGroup bind_group) noexcept {
        wgpuRenderBundleEncoderSetBindGroup(
            encoder, index, bind_group, 0U, nullptr);
    }

    static void set_vertex_buffer(
        encoder_type encoder,
        WGPUBuffer buffer,
        std::uint64_t size) noexcept {
        wgpuRenderBundleEncoderSetVertexBuffer(
            encoder, 0U, buffer, 0U, size);
    }

    static void set_index_buffer(
        encoder_type encoder,
        WGPUBuffer buffer,
        std::uint64_t size) noexcept {
        wgpuRenderBundleEncoderSetIndexBuffer(
            encoder, buffer, WGPUIndexFormat_Uint32, 0U, size);
    }

    static void draw(
        encoder_type encoder,
        std::uint32_t vertex_count,
        std::uint32_t instance_count,
        std::uint32_t first_vertex,
        std::uint32_t first_instance) noexcept {
        wgpuRenderBundleEncoderDraw(
            encoder,
            vertex_count,
            instance_count,
            first_vertex,
            first_instance);
    }

    static void draw_indexed(
        encoder_type encoder,
        std::uint32_t index_count,
        std::uint32_t first_index,
        std::int32_t base_vertex) noexcept {
        wgpuRenderBundleEncoderDrawIndexed(
            encoder, index_count, 1U, first_index, base_vertex, 0U);
    }
};

// Writes the commands of a draw into the command list of its span.
struct semantic_span_record_commands final {
    using encoder_type = semantic_span_command_store*;

    static void set_pipeline(
        encoder_type store,
        WGPURenderPipeline pipeline) noexcept {
        store->set_pipeline(reinterpret_cast<std::uintptr_t>(pipeline));
    }

    static void set_bind_group(
        encoder_type store,
        std::uint32_t index,
        WGPUBindGroup bind_group) noexcept {
        store->set_bind_group(
            index, reinterpret_cast<std::uintptr_t>(bind_group));
    }

    // A list binds the whole buffer and leaves the ranges to its draws. With
    // the bytes in use bound instead, content added or removed anywhere in
    // the scene would change the list of every span, and none of them would
    // find its kept bundle again.
    static void set_vertex_buffer(
        encoder_type store,
        WGPUBuffer buffer,
        std::uint64_t) noexcept {
        store->set_vertex_buffer(
            reinterpret_cast<std::uintptr_t>(buffer), WGPU_WHOLE_SIZE);
    }

    static void set_index_buffer(
        encoder_type store,
        WGPUBuffer buffer,
        std::uint64_t) noexcept {
        store->set_index_buffer(
            reinterpret_cast<std::uintptr_t>(buffer), WGPU_WHOLE_SIZE);
    }

    static void draw(
        encoder_type store,
        std::uint32_t vertex_count,
        std::uint32_t instance_count,
        std::uint32_t first_vertex,
        std::uint32_t first_instance) noexcept {
        store->draw(
            vertex_count, instance_count, first_vertex, first_instance);
    }

    static void draw_indexed(
        encoder_type store,
        std::uint32_t index_count,
        std::uint32_t first_index,
        std::int32_t base_vertex) noexcept {
        store->draw_indexed(index_count, first_index, base_vertex);
    }
};

// Does the commands of a list on a render pass.
struct semantic_span_pass_sink final {
    using encoder_type = WGPURenderPassEncoder;

    static void set_pipeline(
        encoder_type pass, std::uintptr_t pipeline) noexcept {
        wgpuRenderPassEncoderSetPipeline(
            pass, reinterpret_cast<WGPURenderPipeline>(pipeline));
    }

    static void set_bind_group(
        encoder_type pass,
        std::uint32_t index,
        std::uintptr_t bind_group) noexcept {
        wgpuRenderPassEncoderSetBindGroup(
            pass, index, reinterpret_cast<WGPUBindGroup>(bind_group),
            0U, nullptr);
    }

    static void set_vertex_buffer(
        encoder_type pass,
        std::uintptr_t buffer,
        std::uint64_t size) noexcept {
        wgpuRenderPassEncoderSetVertexBuffer(
            pass, 0U, reinterpret_cast<WGPUBuffer>(buffer), 0U, size);
    }

    static void set_index_buffer(
        encoder_type pass,
        std::uintptr_t buffer,
        std::uint64_t size) noexcept {
        wgpuRenderPassEncoderSetIndexBuffer(
            pass, reinterpret_cast<WGPUBuffer>(buffer),
            WGPUIndexFormat_Uint32, 0U, size);
    }

    static void draw(
        encoder_type pass,
        std::uint32_t vertex_count,
        std::uint32_t instance_count,
        std::uint32_t first_vertex,
        std::uint32_t first_instance) noexcept {
        wgpuRenderPassEncoderDraw(
            pass, vertex_count, instance_count, first_vertex,
            first_instance);
    }

    static void draw_indexed(
        encoder_type pass,
        std::uint32_t index_count,
        std::uint32_t first_index,
        std::int32_t base_vertex) noexcept {
        wgpuRenderPassEncoderDrawIndexed(
            pass, index_count, 1U, first_index, base_vertex, 0U);
    }
};

// Does the commands of a list on a bundle encoder, with the calls a draw
// encoded straight into a bundle makes.
struct semantic_span_bundle_sink final {
    using encoder_type = WGPURenderBundleEncoder;

    static void set_pipeline(
        encoder_type encoder, std::uintptr_t pipeline) noexcept {
        semantic_render_bundle_commands::set_pipeline(
            encoder, reinterpret_cast<WGPURenderPipeline>(pipeline));
    }

    static void set_bind_group(
        encoder_type encoder,
        std::uint32_t index,
        std::uintptr_t bind_group) noexcept {
        semantic_render_bundle_commands::set_bind_group(
            encoder, index, reinterpret_cast<WGPUBindGroup>(bind_group));
    }

    static void set_vertex_buffer(
        encoder_type encoder,
        std::uintptr_t buffer,
        std::uint64_t size) noexcept {
        semantic_render_bundle_commands::set_vertex_buffer(
            encoder, reinterpret_cast<WGPUBuffer>(buffer), size);
    }

    static void set_index_buffer(
        encoder_type encoder,
        std::uintptr_t buffer,
        std::uint64_t size) noexcept {
        semantic_render_bundle_commands::set_index_buffer(
            encoder, reinterpret_cast<WGPUBuffer>(buffer), size);
    }

    static void draw(
        encoder_type encoder,
        std::uint32_t vertex_count,
        std::uint32_t instance_count,
        std::uint32_t first_vertex,
        std::uint32_t first_instance) noexcept {
        semantic_render_bundle_commands::draw(
            encoder, vertex_count, instance_count, first_vertex,
            first_instance);
    }

    static void draw_indexed(
        encoder_type encoder,
        std::uint32_t index_count,
        std::uint32_t first_index,
        std::int32_t base_vertex) noexcept {
        semantic_render_bundle_commands::draw_indexed(
            encoder, index_count, first_index, base_vertex);
    }
};

WGPUBindGroup select_semantic_analytic_uniform_bind_group(
    progpu_native_engine& engine,
    std::uint32_t target_layer) noexcept {
    return target_layer == PROGPU_NATIVE_SCENE_NO_INDEX
        ? engine.semantic_destination_sampling_active
            ? engine.semantic_root_slot.analytic_uniform_bind_group
            : engine.compiled->analytic_uniform_bind_group
        : target_layer < engine.semantic_layer_slots.size()
            ? engine.semantic_layer_slots[target_layer]
                .analytic_uniform_bind_group
            : nullptr;
}

WGPUBindGroup select_semantic_text_uniform_bind_group(
    progpu_native_engine& engine,
    std::uint32_t target_layer) noexcept {
    return target_layer == PROGPU_NATIVE_SCENE_NO_INDEX
        ? engine.semantic_destination_sampling_active
            ? engine.semantic_root_slot.text_uniform_bind_group
            : engine.compiled->text_uniform_bind_group
        : target_layer < engine.semantic_layer_slots.size()
            ? engine.semantic_layer_slots[target_layer]
                .text_uniform_bind_group
            : nullptr;
}

WGPUBindGroup select_semantic_image_uniform_bind_group(
    progpu_native_engine& engine,
    std::uint32_t target_layer) noexcept {
    return target_layer == PROGPU_NATIVE_SCENE_NO_INDEX
        ? engine.semantic_destination_sampling_active
            ? engine.semantic_root_slot.image_uniform_bind_group
            : engine.image_uniform_bind_group
        : target_layer < engine.semantic_layer_slots.size()
            ? engine.semantic_layer_slots[target_layer]
                .image_uniform_bind_group
            : nullptr;
}

WGPUBindGroup select_semantic_native_fast_uniform_bind_group(
    progpu_native_engine& engine,
    std::uint32_t target_layer) noexcept {
    return target_layer == PROGPU_NATIVE_SCENE_NO_INDEX
        ? engine.semantic_destination_sampling_active
            ? engine.semantic_root_slot.native_fast_uniform_bind_group
            : engine.compiled->native_fast_uniform_bind_group
        : target_layer < engine.semantic_layer_slots.size()
            ? engine.semantic_layer_slots[target_layer]
                .native_fast_uniform_bind_group
            : nullptr;
}

WGPUBindGroup select_semantic_native_text_clip_uniform_bind_group(
    progpu_native_engine& engine,
    std::uint32_t target_layer) noexcept {
    return target_layer == PROGPU_NATIVE_SCENE_NO_INDEX
        ? engine.semantic_destination_sampling_active
            ? engine.semantic_root_slot.native_text_clip_uniform_bind_group
            : engine.compiled->native_text_clip_uniform_bind_group
        : target_layer < engine.semantic_layer_slots.size()
            ? engine.semantic_layer_slots[target_layer]
                .native_text_clip_uniform_bind_group
            : nullptr;
}

template<typename Commands>
progpu_native_status encode_semantic_analytic_draw(
    progpu_native_engine& engine,
    typename Commands::encoder_type encoder,
    const semantic_analytic_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group,
    WGPUBuffer batched_index_buffer = nullptr) {
    if (draw.vertex_count == 0U && draw.index_count == 0U) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    auto& page = engine.compiled->analytic_cache;
    WGPUBindGroup uniform_group =
        select_semantic_analytic_uniform_bind_group(
            engine,
            target_layer);
    if (!page.cache_valid || page.vertex_buffer == nullptr ||
        page.index_buffer == nullptr || encoder == nullptr ||
        uniform_group == nullptr || draw.vertex_count == 0U ||
        draw.index_count == 0U ||
        draw.vertex_offset_bytes >= page.vertex_bytes ||
        draw.index_offset_bytes >= page.index_bytes ||
        draw.vertex_count >
            (page.vertex_bytes - draw.vertex_offset_bytes) /
                sizeof(progpu::native::vector_vertex) ||
        draw.index_count >
            (page.index_bytes - draw.index_offset_bytes) /
                sizeof(std::uint32_t)) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic analytic packed page is incomplete.");
    }
    const bool masked = mask_bind_group != nullptr ||
        mask_chain_bind_group != nullptr;
    const bool chained = mask_chain_bind_group != nullptr;
    // On native backends, gradient boxes stay on the lean split
    // NativeVectorGradientBox.wgsl shader (unmasked, single-masked, and
    // mask-chained) so they never pull in monolithic Vector.wgsl. On browser
    // WebGPU (PROGPU_NATIVE_BROWSER), masked/chained draws share Vector.wgsl
    // to avoid extra software-adapter pipeline JIT compilations.
#if defined(PROGPU_NATIVE_BROWSER)
    const bool gradient_box_program = !masked &&
        draw.family == semantic_analytic_family::gradient_box;
#else
    const bool gradient_box_program =
        draw.family == semantic_analytic_family::gradient_box;
#endif
    const bool solid_family_program = !masked && !gradient_box_program &&
        draw.family != semantic_analytic_family::general;
    const bool general_program = !gradient_box_program && !solid_family_program;
    if ((gradient_box_program && !masked &&
            !create_analytic_gradient_box_pipeline(engine)) ||
        (gradient_box_program && masked && !chained &&
            !create_analytic_gradient_box_masked_pipeline(engine)) ||
        (gradient_box_program && chained &&
            !create_analytic_gradient_box_chain_pipeline(engine)) ||
        (solid_family_program && !create_analytic_family_pipelines(engine)) ||
        (general_program && !masked && engine.analytic_pipeline == nullptr &&
            !create_analytic_pipeline(engine)) ||
        (general_program && masked && !chained &&
            engine.analytic_masked_pipeline == nullptr &&
            !create_analytic_masked_pipeline(engine)) ||
        (general_program && chained &&
            engine.analytic_mask_chain_pipeline == nullptr &&
            !create_semantic_vector_mask_chain_pipeline(engine))) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic analytic WebGPU pipeline could not be created.");
    }

    WGPURenderPipeline selected_pipeline = nullptr;
    if (gradient_box_program) {
        selected_pipeline = chained
            ? engine.analytic_gradient_box_chain_pipeline
            : masked
                ? engine.analytic_gradient_box_masked_pipeline
                : engine.analytic_gradient_box_pipeline;
    } else if (solid_family_program) {
        selected_pipeline = draw.family == semantic_analytic_family::opaque
            ? engine.analytic_opaque_pipeline
            : engine.analytic_solid_box_pipeline;
    } else {
        selected_pipeline = chained
            ? engine.analytic_mask_chain_pipeline
            : masked
                ? engine.analytic_masked_pipeline
                : engine.analytic_pipeline;
    }
    Commands::set_pipeline(encoder, selected_pipeline);
    Commands::set_bind_group(
        encoder, 0U, uniform_group);
    Commands::set_bind_group(
        encoder, 1U, engine.analytic_atlas_bind_group);
    if (masked) {
        Commands::set_bind_group(
            encoder, 2U,
            chained ? mask_chain_bind_group : mask_bind_group);
    }
    Commands::set_vertex_buffer(
        encoder, page.vertex_buffer, page.vertex_bytes);
    Commands::set_index_buffer(
        encoder, batched_index_buffer != nullptr ? batched_index_buffer : page.index_buffer,
        page.index_bytes);
    Commands::draw_indexed(
        encoder,
        draw.index_count,
        static_cast<std::uint32_t>(
            draw.index_offset_bytes / sizeof(std::uint32_t)),
        0);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

template<typename Commands>
progpu_native_status encode_semantic_path_draw(
    progpu_native_engine& engine,
    typename Commands::encoder_type encoder,
    const semantic_path_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group,
    WGPUBuffer batched_index_buffer = nullptr) {
    const std::uint64_t vertex_bytes = engine.compiled->path_vertices.size() *
        sizeof(progpu::native::vector_vertex);
    const std::uint64_t index_bytes = engine.compiled->path_indices.size() *
        sizeof(std::uint32_t);
    WGPUBindGroup uniform_group =
        select_semantic_analytic_uniform_bind_group(
            engine,
            target_layer);
    if (!engine.compiled->path_cache.cache_valid ||
        !engine.compiled->path_cache_valid || !engine.compiled->path_gpu_cache_valid ||
        engine.compiled->path_vertex_buffer == nullptr ||
        engine.compiled->path_index_buffer == nullptr ||
        engine.path_atlas_bind_group == nullptr ||
        encoder == nullptr || uniform_group == nullptr ||
        draw.index_count == 0U ||
        draw.first_index > engine.compiled->path_indices.size() ||
        draw.index_count >
            engine.compiled->path_indices.size() - draw.first_index) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic path packed page is incomplete.");
    }
    const bool masked = mask_bind_group != nullptr ||
        mask_chain_bind_group != nullptr;
    const bool chained = mask_chain_bind_group != nullptr;
    WGPURenderPipeline selected_pipeline = nullptr;
#if defined(PROGPU_NATIVE_BROWSER)
    const bool use_solid_path_pipeline = false;
#else
    const bool use_solid_path_pipeline = draw.solid_only;
#endif
    if (use_solid_path_pipeline) {
        if ((!masked && !create_analytic_solid_path_pipeline(engine)) ||
            (masked && !chained &&
                !create_analytic_solid_path_masked_pipeline(engine)) ||
            (chained &&
                !create_analytic_solid_path_chain_pipeline(engine))) {
            return engine.fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic solid-path pipeline could not be created.");
        }
        selected_pipeline = chained
            ? engine.analytic_solid_path_chain_pipeline
            : masked
                ? engine.analytic_solid_path_masked_pipeline
                : engine.analytic_solid_path_pipeline;
    } else {
        if (!masked && engine.analytic_pipeline == nullptr &&
            !create_analytic_pipeline(engine)) {
            return engine.fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic path pipeline could not be created.");
        }
        if (masked && !chained && engine.analytic_masked_pipeline == nullptr &&
            !create_analytic_masked_pipeline(engine)) {
            return engine.fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic masked path pipeline could not be created.");
        }
        if (chained && engine.analytic_mask_chain_pipeline == nullptr &&
            !create_semantic_vector_mask_chain_pipeline(engine)) {
            return engine.fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic mask-chain path pipeline could not be created.");
        }
        selected_pipeline = chained
            ? engine.analytic_mask_chain_pipeline
            : masked
                ? engine.analytic_masked_pipeline
                : engine.analytic_pipeline;
    }
    Commands::set_pipeline(encoder, selected_pipeline);
    Commands::set_bind_group(
        encoder, 0U, uniform_group);
    Commands::set_bind_group(
        encoder, 1U, engine.path_atlas_bind_group);
    if (masked) {
        Commands::set_bind_group(
            encoder, 2U,
            chained ? mask_chain_bind_group : mask_bind_group);
    }
    Commands::set_vertex_buffer(
        encoder, engine.compiled->path_vertex_buffer, vertex_bytes);
    Commands::set_index_buffer(
        encoder,
        batched_index_buffer != nullptr ? batched_index_buffer : engine.compiled->path_index_buffer,
        index_bytes);
    Commands::draw_indexed(
        encoder, draw.index_count, draw.first_index, 0);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

template<typename Commands>
progpu_native_status encode_semantic_glyph_draw(
    progpu_native_engine& engine,
    typename Commands::encoder_type encoder,
    const semantic_glyph_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group,
    WGPUBuffer batched_instance_buffer = nullptr) {
    const std::size_t source_count = draw.uses_upright_fast
        ? engine.compiled->batched_upright_glyph_instances.size()
        : engine.compiled->glyph_instances.size();
    const std::uint64_t instance_bytes = draw.uses_upright_fast
        ? engine.compiled->batched_upright_glyph_capacity
        : engine.compiled->glyph_instances.size() * sizeof(gpu_glyph_instance);
    const bool painted = draw.paint_index != PROGPU_NATIVE_SCENE_NO_INDEX;
    WGPUBindGroup uniform_group = painted
        ? semantic::glyph_paint_uniform_binding(engine, target_layer)
        : select_semantic_text_uniform_bind_group(engine, target_layer);
    if (!engine.compiled->glyph_cache.cache_valid ||
        !engine.compiled->glyph_cache_valid || !engine.compiled->glyph_gpu_cache_valid ||
        (!draw.uses_upright_fast && engine.compiled->text_vertex_buffer == nullptr) ||
        (draw.uses_upright_fast && batched_instance_buffer == nullptr) ||
        engine.text_atlas_bind_group == nullptr ||
        encoder == nullptr || uniform_group == nullptr ||
        draw.instance_count == 0U ||
        draw.first_instance > source_count ||
        draw.instance_count > source_count - draw.first_instance) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic glyph packed page is incomplete.");
    }
    const bool masked = mask_bind_group != nullptr ||
        mask_chain_bind_group != nullptr;
    const bool chained = mask_chain_bind_group != nullptr;
    if (painted) {
        if (draw.paint_index >= engine.compiled->glyph_cache.paints.size() ||
            draw.paint_index >= engine.glyph_paint_texture_bindings.size() ||
            engine.glyph_paint_texture_bindings[draw.paint_index].bind_group == nullptr)
            return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The original hinted glyph paint binding is incomplete.");
        const bool premultiplied_output = semantic::glyph_paint_premultiplied_output(
            engine.compiled->glyph_cache.paints[draw.paint_index],
            engine.target_format == WGPUTextureFormat_R8Unorm);
        if (!semantic::ensure_glyph_paint_pipeline(engine, masked, chained, premultiplied_output))
            return engine.fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The original hinted glyph paint pipeline is incomplete.");
        Commands::set_pipeline(encoder, semantic::select_glyph_paint_pipeline(
            engine, masked, chained, premultiplied_output));
        Commands::set_bind_group(encoder, 0U, uniform_group);
        Commands::set_bind_group(encoder, 1U, engine.text_atlas_bind_group);
        Commands::set_bind_group(encoder, 2U,
            chained ? mask_chain_bind_group : masked ? mask_bind_group :
                engine.glyph_paint_empty_mask_bind_group);
        Commands::set_bind_group(encoder, 3U,
            engine.glyph_paint_texture_bindings[draw.paint_index].bind_group);
        Commands::set_vertex_buffer(encoder, engine.compiled->text_vertex_buffer, instance_bytes);
        const auto& paint = engine.compiled->glyph_cache.paints[draw.paint_index];
        const std::uint32_t vertex_count = paint.kind == PROGPU_NATIVE_SCENE_GLYPH_PAINT_TEXTURE &&
            (paint.flags & PROGPU_NATIVE_SCENE_GLYPH_PAINT_BOUNDED) != 0U ? 12U : 6U;
        Commands::draw(encoder, vertex_count, draw.instance_count, 0U, draw.first_instance);
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (!masked && draw.uses_inline_clip) {
        if (!ensure_native_text_clip_uniform_bind_group(engine)) {
            return engine.fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native inline-clipped glyph pipeline could not be prepared.");
        }
        WGPUBindGroup clip_uniform_group =
            select_semantic_native_text_clip_uniform_bind_group(engine, target_layer);
        if (clip_uniform_group == nullptr) {
            return engine.fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native inline-clipped glyph binding is incomplete.");
        }
        if (draw.uses_upright_fast &&
            batched_instance_buffer != nullptr &&
            ensure_native_text_upright_pipeline(engine)) {
            Commands::set_pipeline(encoder, engine.native_text_upright_pipeline);
            Commands::set_bind_group(encoder, 0U, clip_uniform_group);
            Commands::set_bind_group(encoder, 1U, engine.text_atlas_bind_group);
            Commands::set_vertex_buffer(
                encoder,
                batched_instance_buffer,
                instance_bytes);
            Commands::draw(
                encoder, 6U, draw.instance_count, 0U, draw.first_instance);
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }
        if (!ensure_native_text_clip_only_pipeline(engine)) {
            return engine.fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native inline-clipped glyph pipeline could not be created.");
        }
        Commands::set_pipeline(encoder, engine.native_text_clip_pipeline);
        Commands::set_bind_group(encoder, 0U, clip_uniform_group);
        Commands::set_bind_group(encoder, 1U, engine.text_atlas_bind_group);
        Commands::set_vertex_buffer(
            encoder,
            batched_instance_buffer != nullptr ? batched_instance_buffer : engine.compiled->text_vertex_buffer,
            instance_bytes);
        Commands::draw(
            encoder, 6U, draw.instance_count, 0U, draw.first_instance);
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (!masked && engine.text_pipeline == nullptr &&
        !create_text_pipeline(engine)) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic unmasked glyph pipeline could not be created.");
    }
    if (masked && !chained && engine.text_masked_pipeline == nullptr &&
        !create_text_masked_pipeline(engine)) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic masked glyph pipeline could not be created.");
    }
    if (chained && engine.text_mask_chain_pipeline == nullptr &&
        !create_semantic_text_mask_chain_pipeline(engine)) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic mask-chain glyph pipeline could not be created.");
    }
    Commands::set_pipeline(
        encoder,
        chained ? engine.text_mask_chain_pipeline :
        masked ? engine.text_masked_pipeline : engine.text_pipeline);
    Commands::set_bind_group(
        encoder, 0U, uniform_group);
    Commands::set_bind_group(
        encoder, 1U, engine.text_atlas_bind_group);
    if (masked) {
        Commands::set_bind_group(
            encoder, 2U,
            chained ? mask_chain_bind_group : mask_bind_group);
    }
    Commands::set_vertex_buffer(
        encoder,
        batched_instance_buffer != nullptr ? batched_instance_buffer : engine.compiled->text_vertex_buffer,
        instance_bytes);
    Commands::draw(
        encoder, 6U, draw.instance_count, 0U, draw.first_instance);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

template<typename Commands>
progpu_native_status encode_semantic_image_draw(
    progpu_native_engine& engine,
    typename Commands::encoder_type encoder,
    const semantic_image_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group,
    WGPUBuffer batched_vertex_buffer = nullptr) {
    auto& page = engine.compiled->image_cache;
    WGPUBindGroup texture_group = draw.texture_bind_group;
    WGPUBindGroup uniform_group =
        select_semantic_image_uniform_bind_group(
            engine,
            target_layer);
    const bool use_batched = draw.batched_quads && batched_vertex_buffer != nullptr;
    const WGPUBuffer active_vertex_buffer = use_batched ? batched_vertex_buffer : page.vertex_buffer;
    const std::uint64_t active_vertex_bytes = use_batched
        ? page.batched_vertex_buffer_capacity
        : page.vertex_bytes;
    constexpr std::uint32_t max_batched_image_quads = 512U;
    const bool valid_count = use_batched
        ? (draw.vertex_count >= 4U && draw.vertex_count % 4U == 0U &&
            draw.vertex_count / 4U <= max_batched_image_quads)
        : (draw.vertex_count == 4U ||
            (draw.vertex_count != 0U && draw.vertex_count % 6U == 0U));
    if (!page.cache_valid || active_vertex_buffer == nullptr ||
        active_vertex_bytes == 0U || texture_group == nullptr ||
        engine.image_index_buffer == nullptr || uniform_group == nullptr ||
        encoder == nullptr ||
        !valid_count ||
        draw.first_vertex >
            std::numeric_limits<std::uint32_t>::max() - draw.vertex_count ||
        static_cast<std::uint64_t>(draw.first_vertex + draw.vertex_count) *
                sizeof(progpu::native::vector_vertex) >
            active_vertex_bytes) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic image packed page is incomplete.");
    }
    const bool masked = draw.has_effect_mask ||
        mask_bind_group != nullptr || mask_chain_bind_group != nullptr;
    const bool chained = !draw.has_effect_mask &&
        mask_chain_bind_group != nullptr;
    const auto encode_vertices = [&]() noexcept {
        Commands::set_vertex_buffer(
            encoder, active_vertex_buffer, active_vertex_bytes);
        if (use_batched) {
            const std::uint32_t quad_count = draw.vertex_count / 4U;
            Commands::set_index_buffer(
                encoder, engine.image_index_buffer,
                static_cast<std::uint64_t>(max_batched_image_quads) * 6U * sizeof(std::uint32_t));
            Commands::draw_indexed(
                encoder, quad_count * 6U, 0U,
                static_cast<std::int32_t>(draw.first_vertex));
        } else if (draw.vertex_count == 4U) {
            Commands::set_index_buffer(
                encoder, engine.image_index_buffer,
                6U * sizeof(std::uint32_t));
            Commands::draw_indexed(
                encoder, 6U, 0U,
                static_cast<std::int32_t>(draw.first_vertex));
        } else {
            Commands::draw(
                encoder,
                draw.vertex_count,
                1U,
                draw.first_vertex,
                0U);
        }
    };
    if (draw.has_effect) {
        if ((!chained && !create_semantic_image_effect_pipelines(engine)) ||
            (chained &&
                !create_semantic_image_effect_mask_chain_pipeline(engine)) ||
            draw.effect_uniform_bind_group == nullptr ||
            draw.effect_texture_bind_group == nullptr ||
            draw.effect_dummy_mask_bind_group == nullptr) {
            return engine.fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic image-effect pipeline is incomplete.");
        }
        Commands::set_pipeline(
            encoder,
            chained
                ? engine.image_effect_mask_chain_pipeline
                : engine.image_effect_pipeline);
        Commands::set_bind_group(encoder, 0U, uniform_group);
        Commands::set_bind_group(
            encoder, 1U, draw.effect_uniform_bind_group);
        Commands::set_bind_group(
            encoder, 2U, draw.effect_texture_bind_group);
        Commands::set_bind_group(
            encoder,
            3U,
            chained
                ? mask_chain_bind_group
                : draw.has_effect_mask
                ? draw.effect_dummy_mask_bind_group
                : masked
                    ? mask_bind_group
                    : draw.effect_dummy_mask_bind_group);
        encode_vertices();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (!masked && !draw.has_effect && !draw.has_color_matrix && draw.uses_inline_clip) {
        if (!ensure_native_image_clip_pipeline(engine) ||
            !ensure_native_fast_uniform_bind_group(engine)) {
            return engine.fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native inline-clipped image pipeline could not be prepared.");
        }
        WGPUBindGroup clip_uniform_group =
            select_semantic_native_fast_uniform_bind_group(engine, target_layer);
        if (clip_uniform_group == nullptr || engine.native_image_clip_pipeline == nullptr) {
            return engine.fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native inline-clipped image binding is incomplete.");
        }
        Commands::set_pipeline(encoder, engine.native_image_clip_pipeline);
        Commands::set_bind_group(encoder, 0U, clip_uniform_group);
        Commands::set_bind_group(encoder, 1U, texture_group);
        encode_vertices();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (masked && !chained && engine.image_mask_pipeline == nullptr &&
        !create_image_mask_resources(engine)) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic masked image pipeline could not be created.");
    }
    if (chained && engine.image_mask_chain_pipeline == nullptr &&
        !create_semantic_image_mask_chain_pipelines(engine)) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic mask-chain image pipeline could not be created.");
    }
    WGPURenderPipeline pipeline = chained
        ? draw.has_color_matrix
            ? engine.image_mask_chain_color_matrix_pipeline
            : engine.image_mask_chain_pipeline
        : masked
        ? draw.has_color_matrix
            ? engine.image_masked_color_matrix_pipeline
            : engine.image_mask_pipeline
        : draw.has_color_matrix
            ? engine.image_color_matrix_pipeline
            : engine.image_pipeline;
    if (pipeline == nullptr ||
        (draw.has_color_matrix && draw.color_matrix_bind_group == nullptr)) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic image color pipeline is incomplete.");
    }
    Commands::set_pipeline(encoder, pipeline);
    Commands::set_bind_group(
        encoder, 0U, uniform_group);
    Commands::set_bind_group(encoder, 1U, texture_group);
    if (masked) {
        Commands::set_bind_group(
            encoder, 2U,
            chained ? mask_chain_bind_group : mask_bind_group);
        if (draw.has_color_matrix) {
            Commands::set_bind_group(
                encoder, 3U, draw.color_matrix_bind_group);
        }
    } else if (draw.has_color_matrix) {
        Commands::set_bind_group(
            encoder, 2U, draw.color_matrix_bind_group);
    }
    encode_vertices();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status encode_semantic_analytic_bundle_draw(
    progpu_native_engine& engine,
    WGPURenderBundleEncoder encoder,
    const semantic_analytic_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group) {
    return encode_semantic_analytic_draw<semantic_render_bundle_commands>(
        engine, encoder, draw, target_layer, mask_bind_group,
        mask_chain_bind_group);
}

progpu_native_status encode_semantic_path_bundle_draw(
    progpu_native_engine& engine,
    WGPURenderBundleEncoder encoder,
    const semantic_path_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group) {
    return encode_semantic_path_draw<semantic_render_bundle_commands>(
        engine, encoder, draw, target_layer, mask_bind_group,
        mask_chain_bind_group);
}

progpu_native_status encode_semantic_glyph_bundle_draw(
    progpu_native_engine& engine,
    WGPURenderBundleEncoder encoder,
    const semantic_glyph_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group) {
    return encode_semantic_glyph_draw<semantic_render_bundle_commands>(
        engine, encoder, draw, target_layer, mask_bind_group,
        mask_chain_bind_group);
}

progpu_native_status encode_semantic_image_bundle_draw(
    progpu_native_engine& engine,
    WGPURenderBundleEncoder encoder,
    const semantic_image_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group) {
    return encode_semantic_image_draw<semantic_render_bundle_commands>(
        engine, encoder, draw, target_layer, mask_bind_group,
        mask_chain_bind_group);
}

progpu_native_status record_semantic_analytic_draw(
    progpu_native_engine& engine,
    semantic_span_command_store& store,
    const semantic_analytic_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group,
    WGPUBuffer batched_index_buffer) {
    return encode_semantic_analytic_draw<semantic_span_record_commands>(
        engine, &store, draw, target_layer, mask_bind_group,
        mask_chain_bind_group, batched_index_buffer);
}

progpu_native_status record_semantic_path_draw(
    progpu_native_engine& engine,
    semantic_span_command_store& store,
    const semantic_path_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group,
    WGPUBuffer batched_index_buffer) {
    return encode_semantic_path_draw<semantic_span_record_commands>(
        engine, &store, draw, target_layer, mask_bind_group,
        mask_chain_bind_group, batched_index_buffer);
}

progpu_native_status record_semantic_glyph_draw(
    progpu_native_engine& engine,
    semantic_span_command_store& store,
    const semantic_glyph_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group,
    WGPUBuffer batched_instance_buffer) {
    return encode_semantic_glyph_draw<semantic_span_record_commands>(
        engine, &store, draw, target_layer, mask_bind_group,
        mask_chain_bind_group, batched_instance_buffer);
}

progpu_native_status record_semantic_image_draw(
    progpu_native_engine& engine,
    semantic_span_command_store& store,
    const semantic_image_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group,
    WGPUBindGroup mask_chain_bind_group,
    WGPUBuffer batched_vertex_buffer) {
    return encode_semantic_image_draw<semantic_span_record_commands>(
        engine, &store, draw, target_layer, mask_bind_group,
        mask_chain_bind_group, batched_vertex_buffer);
}

progpu_native_status record_semantic_layer_composite_draw(
    progpu_native_engine& engine,
    semantic_span_command_store& store,
    const semantic_layer_composite_draw& draw,
    std::uint32_t target_layer,
    WGPUBindGroup mask_bind_group) {
    if (draw.quad_count == 0U) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    const bool masked = mask_bind_group != nullptr;
    bool blend_pipeline_cache_hit = false;
    WGPURenderPipeline pipeline = get_or_create_fixed_group_blend_pipeline(
        engine,
        draw.blend_mode,
        masked,
        blend_pipeline_cache_hit,
        false,
        draw.target_ignores_alpha ? layer_write_channels::rgb : layer_write_channels::all,
        draw.linear_byte_opacity);
    WGPUBindGroup target_uniform_group =
        target_layer == PROGPU_NATIVE_SCENE_NO_INDEX
        ? engine.layer_uniform_bind_group
        : target_layer < engine.semantic_layer_slots.size()
            ? engine.semantic_layer_slots[target_layer].image_uniform_bind_group
            : nullptr;
    if (draw.source_layer >= engine.semantic_layer_slots.size() ||
        pipeline == nullptr ||
        target_uniform_group == nullptr ||
        engine.layer_index_buffer == nullptr ||
        engine.semantic_layer_vertex_buffer == nullptr) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "An inlined semantic layer composite draw binding is incomplete.");
    }
    const auto& slot = engine.semantic_layer_slots[draw.source_layer];
    WGPUBindGroup source_bind_group = draw.composite_nearest
        ? slot.nearest_bind_group
        : slot.bind_group;
    if (source_bind_group == nullptr) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "An inlined semantic layer composite source bind group is absent.");
    }
    constexpr std::uint32_t max_batched_layer_quads = 512U;
    if (draw.quad_count > max_batched_layer_quads) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "An inlined semantic layer composite draw exceeds the layer index buffer.");
    }
    const std::uint64_t vertex_end =
        (static_cast<std::uint64_t>(draw.first_vertex) +
            static_cast<std::uint64_t>(draw.quad_count) * 4U) *
        sizeof(::progpu::native::vector_vertex);
    if (vertex_end > engine.semantic_layer_vertex_buffer_size) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "An inlined semantic layer composite draw reads outside the layer vertex buffer.");
    }
    semantic_span_record_commands::set_pipeline(&store, pipeline);
    semantic_span_record_commands::set_bind_group(&store, 0U, target_uniform_group);
    semantic_span_record_commands::set_bind_group(&store, 1U, source_bind_group);
    if (masked) {
        semantic_span_record_commands::set_bind_group(&store, 2U, mask_bind_group);
    }
    semantic_span_record_commands::set_vertex_buffer(
        &store, engine.semantic_layer_vertex_buffer, engine.semantic_layer_vertex_buffer_size);
    semantic_span_record_commands::set_index_buffer(
        &store,
        engine.layer_index_buffer,
        static_cast<std::uint64_t>(max_batched_layer_quads) * 6U * sizeof(std::uint32_t));
    semantic_span_record_commands::draw_indexed(
        &store,
        draw.quad_count * 6U,
        0U,
        static_cast<std::int32_t>(draw.first_vertex));
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

template<typename Commands>
progpu_native_status encode_semantic_solid_box_draw(
    progpu_native_engine& engine,
    typename Commands::encoder_type encoder,
    const semantic_solid_box_draw& draw,
    std::uint32_t target_layer,
    WGPUBuffer batched_instance_buffer = nullptr) {
    if (draw.instance_count == 0U) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (!ensure_native_fast_uniform_bind_group(engine) ||
        !(draw.opaque
            ? ensure_native_solid_box_opaque_pipeline(engine)
            : ensure_native_solid_box_pipeline(engine))) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native instanced solid-box pipeline could not be prepared.");
    }
    WGPUBindGroup uniform_group =
        select_semantic_native_fast_uniform_bind_group(engine, target_layer);
    WGPUBuffer vertex_buffer = batched_instance_buffer != nullptr
        ? batched_instance_buffer
        : engine.compiled->solid_box_buffer;
    const std::uint64_t bytes = batched_instance_buffer != nullptr
        ? engine.compiled->batched_solid_box_capacity
        : engine.compiled->solid_box_buffer_size;
    if (encoder == nullptr || uniform_group == nullptr || vertex_buffer == nullptr) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native instanced solid-box draw binding is incomplete.");
    }
    Commands::set_pipeline(
        encoder,
        draw.opaque ? engine.native_solid_box_opaque_pipeline : engine.native_solid_box_pipeline);
    Commands::set_bind_group(encoder, 0U, uniform_group);
    Commands::set_vertex_buffer(encoder, vertex_buffer, bytes);
    Commands::draw(encoder, 6U, draw.instance_count, 0U, draw.first_instance);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

template<typename Commands>
progpu_native_status encode_semantic_stroke_draw(
    progpu_native_engine& engine,
    typename Commands::encoder_type encoder,
    const semantic_stroke_draw& draw,
    std::uint32_t target_layer,
    WGPUBuffer batched_instance_buffer = nullptr) {
    if (draw.instance_count == 0U) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (!ensure_native_fast_uniform_bind_group(engine) ||
        !ensure_native_stroke_pipeline(engine)) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native instanced stroke pipeline could not be prepared.");
    }
    WGPUBindGroup uniform_group =
        select_semantic_native_fast_uniform_bind_group(engine, target_layer);
    WGPUBuffer vertex_buffer = batched_instance_buffer != nullptr
        ? batched_instance_buffer
        : engine.compiled->stroke_buffer;
    const std::uint64_t bytes = batched_instance_buffer != nullptr
        ? engine.compiled->batched_stroke_capacity
        : engine.compiled->stroke_buffer_size;
    if (encoder == nullptr || uniform_group == nullptr || vertex_buffer == nullptr) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native instanced stroke draw binding is incomplete.");
    }
    Commands::set_pipeline(encoder, engine.native_stroke_pipeline);
    Commands::set_bind_group(encoder, 0U, uniform_group);
    Commands::set_vertex_buffer(encoder, vertex_buffer, bytes);
    Commands::draw(encoder, 6U, draw.instance_count, 0U, draw.first_instance);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status record_semantic_solid_box_draw(
    progpu_native_engine& engine,
    semantic_span_command_store& store,
    const semantic_solid_box_draw& draw,
    std::uint32_t target_layer,
    WGPUBuffer batched_instance_buffer) {
    return encode_semantic_solid_box_draw<semantic_span_record_commands>(
        engine, &store, draw, target_layer, batched_instance_buffer);
}

progpu_native_status record_semantic_ui_batch_draw(
    progpu_native_engine& engine,
    semantic_span_command_store& store,
    std::uint32_t first_instance,
    std::uint32_t instance_count,
    std::uint32_t target_layer,
    WGPUBuffer batched_instance_buffer) {
    if (instance_count == 0U) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (!ensure_native_text_clip_uniform_bind_group(engine) ||
        !ensure_native_ui_batch_pipeline(engine)) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native unified 2D UI batch pipeline could not be prepared.");
    }
    WGPUBindGroup uniform_group =
        select_semantic_native_text_clip_uniform_bind_group(engine, target_layer);
    if (uniform_group == nullptr ||
        engine.text_atlas_bind_group == nullptr ||
        batched_instance_buffer == nullptr) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native unified 2D UI batch draw binding is incomplete.");
    }
    semantic_span_record_commands::set_pipeline(&store, engine.native_ui_batch_pipeline);
    semantic_span_record_commands::set_bind_group(&store, 0U, uniform_group);
    semantic_span_record_commands::set_bind_group(&store, 1U, engine.text_atlas_bind_group);
    semantic_span_record_commands::set_vertex_buffer(
        &store, batched_instance_buffer, engine.compiled->batched_ui_batch_capacity);
    semantic_span_record_commands::draw(&store, 6U, instance_count, 0U, first_instance);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status encode_semantic_solid_box_bundle_draw(
    progpu_native_engine& engine,
    WGPURenderBundleEncoder encoder,
    const semantic_solid_box_draw& draw,
    std::uint32_t target_layer) {
    return encode_semantic_solid_box_draw<semantic_render_bundle_commands>(
        engine, encoder, draw, target_layer);
}

progpu_native_status record_semantic_stroke_draw(
    progpu_native_engine& engine,
    semantic_span_command_store& store,
    const semantic_stroke_draw& draw,
    std::uint32_t target_layer,
    WGPUBuffer batched_instance_buffer) {
    return encode_semantic_stroke_draw<semantic_span_record_commands>(
        engine, &store, draw, target_layer, batched_instance_buffer);
}

progpu_native_status encode_semantic_stroke_bundle_draw(
    progpu_native_engine& engine,
    WGPURenderBundleEncoder encoder,
    const semantic_stroke_draw& draw,
    std::uint32_t target_layer) {
    return encode_semantic_stroke_draw<semantic_render_bundle_commands>(
        engine, encoder, draw, target_layer);
}

template<typename Commands>
progpu_native_status encode_semantic_monotone_area_draw(
    progpu_native_engine& engine,
    typename Commands::encoder_type encoder,
    const semantic_monotone_area_draw& draw,
    std::uint32_t target_layer,
    WGPUBuffer batched_instance_buffer = nullptr) {
    if (draw.instance_count == 0U) {
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (!ensure_native_monotone_area_pipeline(engine) ||
        !ensure_native_fast_uniform_bind_group(engine)) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native instanced monotone-area pipeline could not be prepared.");
    }
    WGPUBindGroup uniform_group =
        select_semantic_native_fast_uniform_bind_group(engine, target_layer);
    WGPUBuffer vertex_buffer = batched_instance_buffer != nullptr
        ? batched_instance_buffer
        : engine.compiled->monotone_area_buffer;
    const std::uint64_t bytes = batched_instance_buffer != nullptr
        ? engine.compiled->batched_monotone_area_capacity
        : engine.compiled->monotone_area_buffer_size;
    if (encoder == nullptr || uniform_group == nullptr || vertex_buffer == nullptr) {
        return engine.fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native instanced monotone-area draw binding is incomplete.");
    }
    Commands::set_pipeline(encoder, engine.native_monotone_area_pipeline);
    Commands::set_bind_group(encoder, 0U, uniform_group);
    Commands::set_vertex_buffer(encoder, vertex_buffer, bytes);
    Commands::draw(encoder, 6U, draw.instance_count, 0U, draw.first_instance);
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status record_semantic_monotone_area_draw(
    progpu_native_engine& engine,
    semantic_span_command_store& store,
    const semantic_monotone_area_draw& draw,
    std::uint32_t target_layer,
    WGPUBuffer batched_instance_buffer) {
    return encode_semantic_monotone_area_draw<semantic_span_record_commands>(
        engine, &store, draw, target_layer, batched_instance_buffer);
}

progpu_native_status encode_semantic_monotone_area_bundle_draw(
    progpu_native_engine& engine,
    WGPURenderBundleEncoder encoder,
    const semantic_monotone_area_draw& draw,
    std::uint32_t target_layer) {
    return encode_semantic_monotone_area_draw<semantic_render_bundle_commands>(
        engine, encoder, draw, target_layer);
}

bool replay_semantic_span_commands(
    WGPURenderPassEncoder pass,
    const std::uint64_t* words,
    std::size_t count,
    progpu::native::span_commands::replay_state& state) {
    return pass != nullptr &&
        progpu::native::span_commands::replay<semantic_span_pass_sink>(
            pass, words, count, state);
}

WGPURenderBundleEncoder begin_semantic_span_bundle(
    progpu_native_engine& engine) {
    WGPURenderBundleEncoderDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view(
        "ProGPU kept semantic clip-span bundle encoder");
    descriptor.colorFormatCount = 1U;
    descriptor.colorFormats = &engine.target_format;
    descriptor.depthStencilFormat = WGPUTextureFormat_Undefined;
    descriptor.sampleCount = 1U;
    return wgpuDeviceCreateRenderBundleEncoder(engine.device, &descriptor);
}

bool record_semantic_span_bundle_commands(
    WGPURenderBundleEncoder encoder,
    const std::uint64_t* words,
    std::size_t count,
    progpu::native::span_commands::replay_state& state) {
    return encoder != nullptr &&
        progpu::native::span_commands::replay<semantic_span_bundle_sink>(
            encoder, words, count, state);
}

WGPURenderBundle finish_semantic_span_bundle(
    WGPURenderBundleEncoder encoder,
    bool recorded) {
    WGPURenderBundle bundle = nullptr;
    if (recorded) {
        WGPURenderBundleDescriptor finish_descriptor{};
        finish_descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU kept semantic clip-span bundle");
        bundle = wgpuRenderBundleEncoderFinish(encoder, &finish_descriptor);
    }
    wgpuRenderBundleEncoderRelease(encoder);
    return bundle;
}

WGPURenderBundle create_semantic_span_bundle(
    progpu_native_engine& engine,
    const std::uint64_t* words,
    std::size_t count) {
    WGPURenderBundleEncoder encoder = begin_semantic_span_bundle(engine);
    if (encoder == nullptr) {
        return nullptr;
    }
    progpu::native::span_commands::replay_state state{};
    const bool replayed =
        record_semantic_span_bundle_commands(encoder, words, count, state);
    return finish_semantic_span_bundle(encoder, replayed);
}

} // namespace progpu::native::execution
