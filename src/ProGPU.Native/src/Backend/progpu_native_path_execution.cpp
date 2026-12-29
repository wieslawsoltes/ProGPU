#include "progpu_native_frame_execution_common.hpp"
#include "progpu_native_path_boolean_gpu.hpp"
#include "progpu_native_path_pixel_mapping.hpp"
#include "progpu_native_path_dispatch.hpp"
#include "progpu_native_glyph_coverage_transfer.hpp"
#include <unordered_map>
#include <unordered_set>

namespace progpu::native::execution {

constexpr std::uint32_t native_max_path_atlas_size = 8192U;

progpu_native_status render_paths(
    progpu_native_engine* engine,
    const progpu_native_path_frame* frame,
    progpu_native_path_frame_metrics* metrics) {
    const progpu::native::webgpu::dispatch_scope dispatch_scope(
        engine == nullptr ? nullptr : &engine->webgpu_dispatch);
    clear_metrics(metrics);
    if (engine == nullptr || frame == nullptr ||
        frame->struct_size < offsetof(progpu_native_path_frame, draw_state) ||
        frame->width == 0U || frame->height == 0U ||
        !std::isfinite(frame->dpi_scale) || frame->dpi_scale <= 0.0F ||
        frame->target_view == 0U ||
        (frame->path_count != 0U && frame->paths == nullptr) ||
        (frame->segment_count != 0U && frame->segments == nullptr) ||
        (frame->flags &
            ~(PROGPU_NATIVE_GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH |
              PROGPU_NATIVE_GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD |
              PROGPU_NATIVE_PATH_FRAME_STAGED_SIGNED_WINDING)) != 0U ||
        (((frame->flags &
                PROGPU_NATIVE_GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD) != 0U) !=
            (frame->content_revision != 0U)) ||
        !progpu::native::is_finite(frame->clear_color)) {
        return engine == nullptr
            ? PROGPU_NATIVE_STATUS_INVALID_ARGUMENT
            : engine->fail(
                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                "The path frame descriptor is invalid.");
    }
    const bool staged_signed_winding =
        (frame->flags &
            PROGPU_NATIVE_PATH_FRAME_STAGED_SIGNED_WINDING) != 0U;
    const bool has_boolean_program_fields =
        frame->struct_size >= sizeof(progpu_native_path_frame);
    const auto* boolean_nodes = has_boolean_program_fields
        ? frame->boolean_nodes
        : nullptr;
    const std::size_t boolean_node_count = has_boolean_program_fields
        ? frame->boolean_node_count
        : 0U;
    if (boolean_node_count > (1U << 22U) ||
        (boolean_node_count != 0U && boolean_nodes == nullptr)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The path boolean-program arena is invalid.");
    }
    resolved_draw_state draw_state{};
    const auto* requested_draw_state =
        frame->struct_size >= offsetof(
            progpu_native_path_frame,
            boolean_nodes)
            ? frame->draw_state
            : nullptr;
    if (!resolve_draw_state(
            requested_draw_state,
            frame->target_view,
            frame->width,
            frame->height,
            frame->dpi_scale,
            draw_state)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The path frame draw state is invalid.");
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "The native renderer must be used from its owner thread.");
    }
    if (!engine->compiled->path_draw_active) {
        engine->release_semantic_render_bundle();
        engine->compiled->path_gpu_scene_hash = 0U;
    }
    reset_layer_metrics(*engine);
    if (frame->path_count > (1U << 20U) ||
        frame->segment_count > (1U << 24U) ||
        frame->path_count >
            std::numeric_limits<std::uint32_t>::max() / 6U) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The path batch exceeds the native safety bound.");
    }
    const bool semantic_materials =
        engine->semantic_path_materials_active;
    if (semantic_materials &&
        (engine->compiled->path_cache.brush_indices.size() != frame->path_count ||
         engine->compiled->path_cache.source_frames.size() != frame->path_count)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic path brush map does not match the retained path page.");
    }
    bool use_group_layer = false;
    bool group_cache_hit = false;
    const auto group_status = prepare_group_layer(
        *engine,
        layer_family::path,
        frame->width,
        frame->height,
        frame->dpi_scale,
        reinterpret_cast<WGPUTextureView>(frame->target_view),
        frame->clear_color,
        draw_state,
        use_group_layer,
        group_cache_hit);
    if (group_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return group_status;
    }
    if (group_cache_hit) {
        if (metrics != nullptr && metrics->struct_size >=
                sizeof(progpu_native_path_frame_metrics)) {
            metrics->submission_count = engine->submission_count;
        }
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }

    const bool retain_compiled_payload =
        (frame->flags &
            PROGPU_NATIVE_GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD) != 0U;
    // The vertices of a compiled scene name tiles of the path atlas epoch they were
    // built in: another compiled scene (a retained group's, or one kept for another
    // target) may have started a new epoch since.
    auto& atlas_cache = engine->path_atlas_cache;
    const bool compiled_payload_hit = retain_compiled_payload &&
        engine->compiled->path_cache_valid &&
        engine->compiled->path_atlas_epoch == atlas_cache.epoch() &&
        engine->compiled->path_content_revision == frame->content_revision &&
        engine->compiled->path_dpi_scale == frame->dpi_scale;
    // Tiles this compile adds to the cache are rasterized by the work it encodes:
    // a compile that fails before that work is encoded forgets them.
    struct atlas_cache_guard final {
        progpu::native::path_atlas_cache& cache;
        bool armed = false;
        ~atlas_cache_guard() {
            if (armed) {
                cache.clear();
            }
        }
    } atlas_guard{atlas_cache};
    // The texels of the tiles this compile's paths use, and whether the atlas
    // holds tiles of earlier compiles that a growth must keep.
    std::uint64_t compile_area = 0U;
    bool preserve_atlas = true;
    std::uint64_t coverage_staging_bytes = 0U;
    std::uint64_t path_upload_bytes = 0U;
    std::uint32_t rasterized_path_count = 0U;
    std::uint32_t required_atlas_size = engine->path_atlas_size;
    bool has_inline_signed_winding = false;
    bool has_inline_path_operation = false;
    bool has_only_linear_segments = true;
    bool has_only_line_or_cubic_segments = true;

    const bool no_compute = engine->no_compute_raster_fallback();
    std::vector<gpu_path_uniforms> path_uniforms;
    std::vector<std::vector<gpu_path_uniforms>> split_leaf_uniforms;
    std::vector<std::vector<gpu_path_uniforms>>
        split_signed_leaf_uniforms;
    std::vector<gpu_path_record> path_records;
    std::vector<gpu_path_coverage_combine_uniforms>
        coverage_combine_uniforms;
    std::vector<gpu_path_coverage_combine_uniforms>
        signed_coverage_combine_uniforms;
    if (!compiled_payload_hit) {
        engine->compiled->path_cache_valid = false;
        engine->compiled->path_gpu_cache_valid = false;
        try {
            engine->compiled->path_vertices.clear();
            engine->compiled->path_indices.clear();
            engine->compiled->path_brush_bytes.clear();
            engine->path_rasters.clear();
            path_uniforms.reserve(frame->path_count);
            coverage_combine_uniforms.reserve(frame->path_count);
            signed_coverage_combine_uniforms.reserve(frame->path_count);
            path_records.reserve(
                frame->path_count + boolean_node_count * 2U);
            engine->path_rasters.reserve(frame->path_count);
            engine->compiled->path_vertices.reserve(frame->path_count * 4U);
            engine->compiled->path_indices.reserve(frame->path_count * 6U);
            if (!semantic_materials) {
                engine->compiled->path_brush_bytes.resize(
                    (frame->path_count + 1U) * gpu_brush_size);
                set_brush_opacity(
                    engine->compiled->path_brush_bytes,
                    draw_state.opacity);
            }

            std::uint32_t output_offset = 0U;
            for (std::size_t segment_index = 0U;
                 segment_index < frame->segment_count;
                 ++segment_index) {
                const auto& segment = frame->segments[segment_index];
                has_only_linear_segments = has_only_linear_segments &&
                    segment.kind == PROGPU_NATIVE_PATH_SEGMENT_LINE;
                has_only_line_or_cubic_segments = has_only_line_or_cubic_segments &&
                    (segment.kind == PROGPU_NATIVE_PATH_SEGMENT_LINE ||
                        segment.kind == PROGPU_NATIVE_PATH_SEGMENT_CUBIC);
                const bool is_arc =
                    segment.kind == PROGPU_NATIVE_PATH_SEGMENT_ARC;
                const bool is_rational_quadratic = segment.kind ==
                    PROGPU_NATIVE_PATH_SEGMENT_RATIONAL_QUADRATIC;
                const bool is_rational_cubic = segment.kind ==
                    PROGPU_NATIVE_PATH_SEGMENT_RATIONAL_CUBIC;
                const float rational_weight1 =
                    std::bit_cast<float>(segment.pad0);
                const float rational_weight2 =
                    std::bit_cast<float>(segment.pad1);
                const double rational_scale = std::fmax(1.0, std::fmax(
                    std::fmax(std::abs(segment.p0.x), std::abs(segment.p0.y)),
                    std::fmax(
                        std::fmax(std::abs(segment.p1.x), std::abs(segment.p1.y)),
                        std::fmax(
                            std::fmax(std::abs(segment.p2.x), std::abs(segment.p2.y)),
                            std::fmax(std::abs(segment.p3.x), std::abs(segment.p3.y))))));
                const double quadratic_weight_limit =
                    std::numeric_limits<float>::max() /
                    (4.0 * rational_scale);
                const double cubic_weight_limit =
                    std::numeric_limits<float>::max() /
                    (8.0 * rational_scale);
                if (segment.kind >
                        PROGPU_NATIVE_PATH_SEGMENT_RATIONAL_CUBIC ||
                    !progpu::native::is_finite(segment.p0) ||
                    !progpu::native::is_finite(segment.p1) ||
                    !progpu::native::is_finite(segment.p2) ||
                    !progpu::native::is_finite(segment.p3) ||
                    (is_arc &&
                        (segment.p3.x <= 0.0F || segment.p3.y <= 0.0F ||
                         !std::isfinite(std::bit_cast<float>(segment.pad0)) ||
                         !std::isfinite(std::bit_cast<float>(segment.pad1)) ||
                         !std::isfinite(std::bit_cast<float>(segment.pad2)))) ||
                    (is_rational_quadratic &&
                        (segment.p3.x != 0.0F || segment.p3.y != 0.0F ||
                         !std::isfinite(rational_weight1) ||
                         rational_weight1 <= 0.0F || segment.pad1 != 0U ||
                         rational_weight1 > quadratic_weight_limit ||
                         segment.pad2 != 0U)) ||
                    (is_rational_cubic &&
                        (!std::isfinite(rational_weight1) ||
                         !std::isfinite(rational_weight2) ||
                         rational_weight1 <= 0.0F ||
                         rational_weight2 <= 0.0F ||
                         rational_weight1 > cubic_weight_limit ||
                         rational_weight2 > cubic_weight_limit ||
                         segment.pad2 != 0U)) ||
                    (!is_arc && !is_rational_quadratic &&
                        !is_rational_cubic &&
                        (segment.pad0 != 0U || segment.pad1 != 0U ||
                         segment.pad2 != 0U))) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                        "A path segment kind, point, arc, rational weight, or reserved field is invalid.");
                }
            }
            // Direct path frames pack their atlas from the origin, as they always
            // did: they start a new epoch. The scene path keeps the tiles.
            if (!semantic_materials) {
                atlas_cache.clear();
            }
            std::vector<std::byte> path_content;
            struct local_tile_key {
                std::uint64_t segment_offset = 0U;
                std::uint64_t segment_count = 0U;
                progpu::native::path_raster_bits bits{};
                bool operator==(const local_tile_key&) const noexcept = default;
            };
            struct local_tile_key_hash {
                std::size_t operator()(const local_tile_key& key) const noexcept {
                    std::uint64_t h = 0x9E3779B97F4A7C15ULL;
                    h = progpu::native::preflight_path_tile_table::mix_word(
                        h, key.segment_offset);
                    h = progpu::native::preflight_path_tile_table::mix_word(
                        h, key.segment_count);
                    for (std::size_t i = 0U; i < key.bits.size(); i += 2U) {
                        h = progpu::native::preflight_path_tile_table::mix_word(
                            h,
                            static_cast<std::uint64_t>(key.bits[i]) |
                                (static_cast<std::uint64_t>(key.bits[i + 1U]) << 32U));
                    }
                    return static_cast<std::size_t>(h);
                }
            };
            std::unordered_map<
                local_tile_key,
                progpu::native::path_atlas_tile,
                local_tile_key_hash> local_tiles;
            std::unordered_set<std::uint64_t> counted_tiles;
            // A compile that starts a new epoch places its paths again from the
            // origin: at most once.
          for (std::uint32_t attempt = 0U;; ++attempt) {
            preserve_atlas = !atlas_cache.empty();
            // The texels the tiles of this compiled scene's last compile cover, when
            // they are of this epoch: they are counted in the cache's `live`.
            const std::uint64_t own_live = engine->compiled->path_atlas_epoch == atlas_cache.epoch()
                ? engine->compiled->path_atlas_area
                : 0U;
            bool restart = false;
            std::size_t expected_boolean_node_offset = 0U;
            for (std::size_t index = 0U;
                 index < frame->path_count;
                 ++index) {
                const auto& path = frame->paths[index];
                if (path.segment_count == 0U ||
                    path.segment_offset > frame->segment_count ||
                    path.segment_count >
                        frame->segment_count - path.segment_offset ||
                    !std::isfinite(path.min_x) ||
                    !std::isfinite(path.min_y) ||
                    !std::isfinite(path.max_x) ||
                    !std::isfinite(path.max_y) ||
                    path.max_x <= path.min_x ||
                    path.max_y <= path.min_y ||
                    !progpu::native::is_finite(path.color) ||
                    !progpu::native::is_finite(path.transform) ||
                    path.fill_rule > PROGPU_NATIVE_FILL_RULE_EVEN_ODD ||
                    !valid_glyph_path_sampling(path.sample_grid) ||
                    (path.boolean_node_count != 0U &&
                        path.boolean_node_offset !=
                            expected_boolean_node_offset) ||
                    !path_boolean::validate(
                        path,
                        boolean_nodes,
                        boolean_node_count)) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                        "A path range, bound, transform, fill rule, or sample grid is invalid.");
                }
                expected_boolean_node_offset += path.boolean_node_count;
                const auto source_frame = semantic_materials ? engine->compiled->path_cache.source_frames[index] : semantic_source_path{};
                float maximum_scale = 0.0F;
                float minimum_scale = 0.0F;
                if (!progpu::native::try_get_stroke_scales(
                        path.transform,
                        maximum_scale,
                        minimum_scale)) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                        "A path transform is singular.");
                }
                (void)minimum_scale;
                // Geometry and transforms are in target DIPs; atlas texels are
                // physical pixels. Rasterize at the complete device scale so
                // a one-pixel fill is not reduced to a half-pixel source tile
                // before the final DPI projection enlarges its quad again.
                const float raw_raster_scale = source_frame.physical ? 1.F : maximum_scale * frame->dpi_scale;
                if (!std::isfinite(raw_raster_scale) || raw_raster_scale <= 0.0F) {
                    return engine->fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                        "A path physical raster scale is invalid.");
                }
                const float raster_scale =
                    progpu::native::compute_path_raster_scale(
                        raw_raster_scale,
                        source_frame.physical,
                        (engine->engine_flags &
                            PROGPU_NATIVE_ENGINE_MEMORY_PROFILE_BROWSER) != 0U);
                const float subpixel_x = source_frame.physical ? 0.F : quantize_subpixel_phase(
                    path.transform.m31 * frame->dpi_scale);
                const float subpixel_y = source_frame.physical ? 0.F : quantize_subpixel_phase(
                    path.transform.m32 * frame->dpi_scale);
                // A tile is found by the path's content, not by its place in
                // the frame: the same path in another compile keeps its tile.
                const progpu::native::path_raster_bits raster_bits =
                    progpu::native::make_path_raster_bits(
                        path,
                        raster_scale,
                        subpixel_x,
                        subpixel_y,
                        staged_signed_winding);
                const float raster_min_x =
                    std::floor(path.min_x * raster_scale) - path_padding;
                const float raster_min_y =
                    std::floor(path.min_y * raster_scale) - path_padding;
                const float raster_max_x =
                    std::ceil(path.max_x * raster_scale) + path_padding;
                const float raster_max_y =
                    std::ceil(path.max_y * raster_scale) + path_padding;
                const double raster_width = raster_max_x - raster_min_x;
                const double raster_height = raster_max_y - raster_min_y;
                if (!std::isfinite(raster_width) ||
                    !std::isfinite(raster_height) ||
                    raster_width <= 0.0 || raster_height <= 0.0 ||
                    raster_width > native_max_atlas_size - 4U ||
                    raster_height > native_max_atlas_size - 4U) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_UNSUPPORTED,
                        "A transformed path exceeds the bounded native atlas tile size.");
                }
                progpu::native::path_atlas_tile tile{};
                bool tile_resolved = false;
                const local_tile_key local_key{
                    path.segment_offset, path.segment_count, raster_bits};
                if (path.boolean_node_count == 0U) {
                    if (const auto it = local_tiles.find(local_key);
                        it != local_tiles.end()) {
                        tile = it->second;
                        tile_resolved = true;
                    }
                }
                if (!tile_resolved) {
                    progpu::native::write_path_content(
                        path,
                        boolean_nodes,
                        std::span<const progpu_native_path_segment>(
                            frame->segments,
                            frame->segment_count),
                        path_content);
                    const std::uint64_t content_hash =
                        progpu::native::path_content_hash(
                            raster_bits, path_content);
                    if (const auto* found = atlas_cache.find(
                            content_hash, raster_bits, path_content)) {
                        tile = *found;
                        tile_resolved = true;
                        if (path.boolean_node_count == 0U) {
                            local_tiles.emplace(local_key, tile);
                        }
                    } else {
                    const auto width =
                        static_cast<std::uint32_t>(raster_width);
                    const auto height =
                        static_cast<std::uint32_t>(raster_height);
                    std::uint32_t atlas_x = atlas_cache.x();
                    std::uint32_t atlas_y = atlas_cache.y();
                    std::uint32_t row_height = atlas_cache.row_height();
                    const bool browser_cap_active =
                        attempt == 0U &&
                        (engine->engine_flags &
                            PROGPU_NATIVE_ENGINE_MEMORY_PROFILE_BROWSER) != 0U &&
                        (preserve_atlas ||
                            (width + 4U <= 2048U && height + 4U <= 2048U));
                    const std::uint32_t effective_max_path_atlas_size =
                        browser_cap_active
                            ? std::min<std::uint32_t>(
                                native_max_path_atlas_size, 2048U)
                            : native_max_path_atlas_size;
                    std::uint32_t atlas_size = required_atlas_size;
                    while (width + 4U > atlas_size &&
                           atlas_size < effective_max_path_atlas_size) {
                        atlas_size *= 2U;
                    }
                    if (atlas_x + width + 2U > atlas_size) {
                        atlas_x = 2U;
                        atlas_y += row_height + 2U;
                        row_height = 0U;
                    }
                    while (atlas_y + height + 2U > atlas_size &&
                           atlas_size < effective_max_path_atlas_size) {
                        atlas_size *= 2U;
                    }
                    // A tile that does not fit the atlas at its largest, or that
                    // would grow an atlas whose epoch placed more than twice the
                    // texels the compiled scenes use, starts a new epoch: the
                    // cache is cleared and this compile places its paths again
                    // from the origin. The tiles no compiled scene uses go, and
                    // the atlas keeps its size.
                    const std::uint64_t needed =
                        atlas_cache.live() - std::min(atlas_cache.live(), own_live) +
                        compile_area +
                        progpu::native::path_atlas_cache::area({0U, 0U, width, height});
                    if (atlas_y + height + 2U > atlas_size ||
                        (attempt == 0U && atlas_size > engine->path_atlas_size &&
                            atlas_cache.placed() > 2U * needed)) {
                        if (attempt != 0U) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                                "The retained native path set does not fit the bounded atlas.");
                        }
                        atlas_cache.clear();
                        restart = true;
                        break;
                    }
                    required_atlas_size = atlas_size;
                    tile = {atlas_x, atlas_y, width, height};
                    const std::uint32_t output_bytes_per_row = align_up(
                        width,
                        webgpu_copy_row_alignment);
                    const std::uint64_t aligned_output_offset = align_up_u64(
                        output_offset,
                        webgpu_copy_offset_alignment);
                    if (aligned_output_offset >
                        std::numeric_limits<std::uint32_t>::max()) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                            "The aligned path coverage staging batch exceeds 4 GiB.");
                    }
                    output_offset =
                        static_cast<std::uint32_t>(aligned_output_offset);
                    const std::uint64_t next_output =
                        static_cast<std::uint64_t>(output_offset) +
                        static_cast<std::uint64_t>(output_bytes_per_row) * height;
                    if (next_output >
                        std::numeric_limits<std::uint32_t>::max()) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                            "The path coverage staging batch exceeds 4 GiB.");
                    }
                    engine->path_rasters.push_back({
                        atlas_x,
                        atlas_y,
                        width,
                        height,
                        output_offset,
                        output_bytes_per_row,
                        raster_scale,
                        raster_scale,
                        raster_min_x,
                        raster_min_y,
                        subpixel_x,
                        subpixel_y
                    });
                    const auto program = path_boolean::append_gpu_records(
                        path,
                        boolean_nodes,
                        path_records,
                        std::span<const progpu_native_path_segment>(
                            frame->segments,
                            frame->segment_count));
                    const bool signed_winding_program =
                        (program.operation_kind &
                            path_boolean::gpu_signed_winding_program_flag) !=
                        0U;
                    if (!no_compute && program.split_leaf_count != 0U &&
                        (!signed_winding_program || staged_signed_winding)) {
                        const std::uint64_t leaf_words_per_pixel =
                            signed_winding_program
                                ? path_maximum_sample_count
                                : path_sample_mask_word_count;
                        const std::uint64_t leaf_words_per_row =
                            static_cast<std::uint64_t>(width) *
                            leaf_words_per_pixel;
                        const std::uint64_t leaf_bytes =
                            leaf_words_per_row * sizeof(std::uint32_t) *
                            height;
                        const std::uint64_t source_offset = align_up_u64(
                            next_output,
                            webgpu_copy_row_alignment);
                        const std::uint64_t signed_result_bytes =
                            signed_winding_program
                                ? static_cast<std::uint64_t>(width) * height *
                                    path_sample_mask_word_count *
                                    sizeof(std::uint32_t)
                                : 0U;
                        const std::uint64_t split_next_output =
                            source_offset + leaf_bytes *
                                program.split_leaf_count +
                            signed_result_bytes;
                        if (split_next_output >
                            std::numeric_limits<std::uint32_t>::max()) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                                "The split path coverage staging batch exceeds 4 GiB.");
                        }
                        const auto append_leaf_uniform = [
                            raster_min_x,
                            raster_min_y,
                            subpixel_x,
                            subpixel_y,
                            raster_scale,
                            leaf_words_per_row,
                            signed_winding_program,
                            width,
                            height,
                            &path](
                            std::vector<gpu_path_uniforms>& destination,
                            std::uint32_t record_index,
                            std::uint32_t leaf_output_offset) {
                            destination.push_back({
                                raster_min_x - subpixel_x,
                                raster_min_y - subpixel_y,
                                raster_scale,
                                raster_scale,
                                record_index,
                                leaf_output_offset / 4U,
                                static_cast<std::uint32_t>(
                                    leaf_words_per_row),
                                width,
                                height,
                                glyph_path_sample_grid(path.sample_grid),
                                0U,
                                signed_winding_program
                                    ? path_boolean::
                                        gpu_signed_winding_program_flag
                                    : 0U});
                        };
                        auto& selected_leaf_uniforms = signed_winding_program
                            ? split_signed_leaf_uniforms
                            : split_leaf_uniforms;
                        if (selected_leaf_uniforms.size() <
                            program.split_leaf_count) {
                            selected_leaf_uniforms.resize(
                                program.split_leaf_count);
                        }
                        for (std::uint32_t leaf_index = 0U;
                             leaf_index < program.split_leaf_count;
                             ++leaf_index) {
                            const std::uint64_t leaf_output_offset =
                                source_offset + leaf_bytes * leaf_index;
                            append_leaf_uniform(
                                selected_leaf_uniforms[leaf_index],
                                program.path_record_index + leaf_index,
                                static_cast<std::uint32_t>(
                                    leaf_output_offset));
                        }
                        const gpu_path_coverage_combine_uniforms
                            combine_uniform{
                            static_cast<std::uint32_t>(source_offset) / 4U,
                            static_cast<std::uint32_t>(leaf_bytes) / 4U,
                            program.split_leaf_count,
                            program.program_index,
                            program.operation_kind &
                                ~path_boolean::gpu_program_flag,
                            output_offset / 4U,
                            output_bytes_per_row / 4U,
                            width,
                            height,
                            glyph_path_sample_grid(path.sample_grid)};
                        if (signed_winding_program) {
                            signed_coverage_combine_uniforms.push_back(
                                combine_uniform);
                        } else {
                            coverage_combine_uniforms.push_back(
                                combine_uniform);
                        }
                        output_offset =
                            static_cast<std::uint32_t>(split_next_output);
                    } else {
                        has_inline_path_operation =
                            has_inline_path_operation || program.operation_kind != 0U;
                        has_inline_signed_winding =
                            has_inline_signed_winding ||
                            signed_winding_program;
                        path_uniforms.push_back({
                            raster_min_x - subpixel_x,
                            raster_min_y - subpixel_y,
                            raster_scale,
                            raster_scale,
                            program.path_record_index,
                            no_compute
                                ? ((atlas_y << 16U) | atlas_x)
                                : (output_offset / 4U),
                            no_compute
                                ? required_atlas_size
                                : (output_bytes_per_row / 4U),
                            width,
                            height,
                            glyph_path_sample_grid(path.sample_grid),
                            program.program_index,
                            program.operation_kind
                        });
                        if (!no_compute) {
                            output_offset = static_cast<std::uint32_t>(next_output);
                        }
                    }
                    atlas_cache.insert(content_hash, raster_bits, path_content, tile);
                    if (path.boolean_node_count == 0U) {
                        local_tiles.emplace(local_key, tile);
                    }
                    atlas_guard.armed = true;
                    atlas_cache.set_cursor(
                        atlas_x + width + 2U,
                        atlas_y,
                        std::max(row_height, height));
                    }
                }
                const std::uint64_t tile_id =
                    (static_cast<std::uint64_t>(tile.atlas_x) << 32U) |
                    tile.atlas_y;
                if (counted_tiles.insert(tile_id).second) {
                    compile_area += progpu::native::path_atlas_cache::area(tile);
                }

                const float local_min_x = raster_min_x / raster_scale;
                const float local_min_y = raster_min_y / raster_scale;
                const float local_max_x = raster_max_x / raster_scale;
                const float local_max_y = raster_max_y / raster_scale;
                const std::array<progpu_native_point, 4U> local_points{{
                    {local_min_x, local_min_y},
                    {local_max_x, local_min_y},
                    {local_max_x, local_max_y},
                    {local_min_x, local_max_y}
                }};
                const std::array<progpu_native_point, 4U> atlas_points{{
                    {tile.atlas_x + subpixel_x, tile.atlas_y + subpixel_y},
                    {tile.atlas_x + tile.width + subpixel_x, tile.atlas_y + subpixel_y},
                    {tile.atlas_x + tile.width + subpixel_x, tile.atlas_y + tile.height + subpixel_y},
                    {tile.atlas_x + subpixel_x, tile.atlas_y + tile.height + subpixel_y}
                }};
                const std::uint32_t vertex_start = static_cast<std::uint32_t>(
                    engine->compiled->path_vertices.size());
                const std::uint32_t brush_index = semantic_materials
                    ? engine->compiled->path_cache.brush_indices[index]
                    : static_cast<std::uint32_t>(index + 1U);
                std::array<progpu_native_point, 4U> device_points{};
                for (std::size_t corner = 0U; corner < 4U; ++corner) {
                    progpu::native::vector_vertex vertex{};
                    progpu::native::transform_point(
                        path.transform,
                        local_points[corner].x,
                        local_points[corner].y,
                        vertex.position[0],
                        vertex.position[1]);
                    device_points[corner] = {vertex.position[0] * frame->dpi_scale,
                        vertex.position[1] * frame->dpi_scale};
                    std::memcpy(
                        vertex.color,
                        &path.color,
                        sizeof(path.color));
                    vertex.texture_coordinate[0] = atlas_points[corner].x;
                    vertex.texture_coordinate[1] = atlas_points[corner].y;
                    vertex.brush_index = static_cast<float>(brush_index);
                    vertex.shape_size[0] = local_points[corner].x;
                    vertex.shape_size[1] = local_points[corner].y;
                    vertex.corner_radius = glyph_path_transfer(path.sample_grid);
                    vertex.shape_type = 4.0F;
                    if (source_frame.physical) {
                        device_points[corner] = {vertex.position[0],vertex.position[1]};
                        vertex.shape_size[0] = local_points[corner].x / source_frame.dpi_x;
                        vertex.shape_size[1] = local_points[corner].y / source_frame.dpi_y;
                        vertex.shape_type = 27.F;
                    }
                    engine->compiled->path_vertices.push_back(vertex);
                }
                if (!source_frame.physical && exact_path_pixel_projection(frame->dpi_scale) &&
                    exact_path_pixel_mapping(device_points, atlas_points)) {
                    for (std::size_t corner = 0U; corner < 4U; ++corner)
                        engine->compiled->path_vertices[vertex_start + corner].stroke_thickness =
                            frame->dpi_scale == 1.0F ? -1.0F : -2.0F;
                }
                engine->compiled->path_indices.insert(
                    engine->compiled->path_indices.end(),
                    {vertex_start, vertex_start + 1U, vertex_start + 2U,
                     vertex_start, vertex_start + 2U, vertex_start + 3U});
                if (!semantic_materials) {
                    std::memcpy(
                        engine->compiled->path_brush_bytes.data() +
                            (index + 1U) * gpu_brush_size + 64U,
                        &path.color,
                        sizeof(path.color));
                }

            }
            if (restart) {
                path_uniforms.clear();
                split_leaf_uniforms.clear();
                split_signed_leaf_uniforms.clear();
                path_records.clear();
                coverage_combine_uniforms.clear();
                signed_coverage_combine_uniforms.clear();
                engine->compiled->path_vertices.clear();
                engine->compiled->path_indices.clear();
                engine->path_rasters.clear();
                output_offset = 0U;
                has_inline_signed_winding = false;
                has_inline_path_operation = false;
                compile_area = 0U;
                local_tiles.clear();
                counted_tiles.clear();
                continue;
            }
            if (expected_boolean_node_offset != boolean_node_count) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                    "Every path boolean-program node must have one owner.");
            }
            break;
          }
            coverage_staging_bytes = no_compute ? 0U : output_offset;
            rasterized_path_count = static_cast<std::uint32_t>(
                engine->path_rasters.size());
            if (retain_compiled_payload) {
                engine->compiled->path_content_revision = frame->content_revision;
                engine->compiled->path_dpi_scale = frame->dpi_scale;
                engine->compiled->path_opacity = draw_state.opacity;
                engine->compiled->path_payload_hash_stale = true;
                engine->compiled->path_payload_hash_brushes = !semantic_materials;
                engine->compiled->path_cache_valid = true;
            }
        } catch (const std::bad_alloc&) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The native path batch could not be allocated.");
        }
    }

    const bool opacity_changed = !semantic_materials &&
        compiled_payload_hit &&
        engine->compiled->path_opacity != draw_state.opacity;
    if (opacity_changed) {
        set_brush_opacity(engine->compiled->path_brush_bytes, draw_state.opacity);
        engine->compiled->path_opacity = draw_state.opacity;
        engine->compiled->path_payload_hash_stale = true;
        engine->compiled->path_payload_hash_brushes = true;
    }

    const std::uint32_t atlas_generation_before =
        engine->path_atlas_generation;
    const bool atlas_created_fresh = engine->path_atlas_texture == nullptr;
    if (atlas_created_fresh) {
        engine->path_atlas_size = required_atlas_size;
    }
    if (!create_path_resources(*engine)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native path atlas WebGPU resources could not be created.");
    }
    if (!resize_path_atlas(*engine, required_atlas_size, preserve_atlas || atlas_created_fresh)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native path atlas WebGPU resources could not be created.");
    }
    if (!compiled_payload_hit && frame->path_count != 0U &&
        engine->path_atlas_generation == atlas_generation_before) {
        ++engine->path_atlas_generation;
    }
    const std::uint64_t vertex_bytes = engine->compiled->path_vertices.size() *
        sizeof(progpu::native::vector_vertex);
    const std::uint64_t index_bytes = engine->compiled->path_indices.size() *
        sizeof(std::uint32_t);
    const std::uint64_t brush_bytes = engine->compiled->path_brush_bytes.size();
    const bool upload_draw_payload =
        !compiled_payload_hit || !engine->compiled->path_gpu_cache_valid;
    const bool upload_brush_payload = !semantic_materials &&
        (upload_draw_payload || opacity_changed ||
            engine->compiled->analytic_material_owner_hash != 0U);
    bool uploaded_uniforms = false;
    std::uint64_t path_vertex_upload_bytes = 0U;
    std::uint64_t path_index_upload_bytes = 0U;
    if (vertex_bytes != 0U &&
        (!engine->ensure_path_vertex_buffer(vertex_bytes) ||
         !engine->ensure_path_index_buffer(index_bytes) ||
         (!semantic_materials &&
            !ensure_analytic_brush_buffer(*engine, brush_bytes)))) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The native path draw buffers could not be allocated.");
    }
    const gpu_uniforms uniforms = create_uniforms(
        frame->width,
        frame->height,
        frame->dpi_scale);
    if (vertex_bytes != 0U) {
        // A retained group's compile draws nothing: the root pass of its tree
        // writes the frame uniforms, and its vertices and indices when it draws
        // them from the group's own buffers (step 20).
        uploaded_uniforms = !engine->semantic_compile_only &&
            engine->upload_uniform_if_changed(
                engine->analytic_uniform_buffer,
                uniforms,
                engine->cached_analytic_uniforms,
                engine->analytic_uniform_cache_valid);
        if (upload_draw_payload && engine->semantic_compile_only) {
            engine->compiled->own_paths_pending = true;
            engine->compiled->path_gpu_cache_valid = retain_compiled_payload;
            engine->compiled->geometry_gpu_cache_valid = false;
        } else if (upload_draw_payload) {
            const auto write_to = [engine](WGPUBuffer buffer) noexcept {
                return [engine, buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                    wgpuQueueWriteBuffer(engine->queue, buffer, offset, data, size);
                };
            };
            path_vertex_upload_bytes = engine->compiled->path_vertex_mirror.upload(
                std::span(reinterpret_cast<const std::byte*>(engine->compiled->path_vertices.data()),
                    static_cast<std::size_t>(vertex_bytes)),
                write_to(engine->compiled->path_vertex_buffer),
                engine->counted_uploads);
            path_index_upload_bytes = engine->compiled->path_index_mirror.upload(
                std::span(reinterpret_cast<const std::byte*>(engine->compiled->path_indices.data()),
                    static_cast<std::size_t>(index_bytes)),
                write_to(engine->compiled->path_index_buffer),
                engine->counted_uploads,
                progpu::native::range_upload_content::indices);
            engine->compiled->path_gpu_cache_valid = retain_compiled_payload;
            engine->compiled->geometry_gpu_cache_valid = false;
        }
        if (upload_brush_payload) {
            wgpuQueueWriteBuffer(
                engine->queue,
                engine->compiled->analytic_brush_buffer,
                0U,
                engine->compiled->path_brush_bytes.data(),
                brush_bytes);
            engine->compiled->analytic_material_owner_hash = 0U;
        }
    }
    // Only paths whose tiles the cache did not hold are rasterized.
    const bool rasterizes = !compiled_payload_hit && !engine->path_rasters.empty();
    progpu_native_engine::raster_resource_lease temporary_lease(
        *engine, rasterizes);
    auto& temporary = temporary_lease.get();
    WGPUBuffer& path_uniform_buffer = temporary.uniforms;
    auto& split_leaf_uniform_buffers = temporary.split_leaf_uniforms;
    auto& split_signed_leaf_uniform_buffers =
        temporary.split_signed_leaf_uniforms;
    WGPUBuffer& path_record_buffer = temporary.records;
    WGPUBuffer& path_segment_buffer = temporary.segments;
    WGPUBuffer& coverage_buffer = temporary.coverage;
    WGPUBuffer& coverage_combine_uniform_buffer =
        temporary.coverage_combine_uniforms;
    WGPUBuffer& signed_coverage_combine_uniform_buffer =
        temporary.signed_coverage_combine_uniforms;
    WGPUBindGroup& raster_bind_group = temporary.bind_group;
    auto& split_leaf_bind_groups = temporary.split_leaf_bind_groups;
    auto& split_signed_leaf_bind_groups =
        temporary.split_signed_leaf_bind_groups;
    WGPUBindGroup& signed_combine_bind_group =
        temporary.signed_combine_bind_group;
    path_raster_dispatch_plan size_dispatches;
    progpu::native::no_compute_path_buckets fallback_buckets{};
    std::vector<progpu_native_path_segment> compacted_segments;
    if (!no_compute && !has_inline_path_operation && split_leaf_uniforms.empty() &&
        split_signed_leaf_uniforms.empty() && coverage_combine_uniforms.empty() &&
        signed_coverage_combine_uniforms.empty()) {
        size_dispatches = group_single_path_dispatches(path_uniforms);
    }
    const std::uint64_t uniform_bytes = size_dispatches.groups.empty()
        ? path_uniforms.size() * sizeof(gpu_path_uniforms)
        : size_dispatches.uniforms.size();
    const auto create_buffer = [&](
        const char* label,
        std::uint64_t size,
        progpu::native::webgpu::buffer_usage_flags usage) -> WGPUBuffer {
        WGPUBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(label);
        descriptor.size = std::max<std::uint64_t>(size, 4U);
        if (descriptor.size > engine->max_buffer_size) {
            return nullptr;
        }
        descriptor.usage = usage;
        return wgpuDeviceCreateBuffer(engine->device, &descriptor);
    };
    // The records, segments and scatter rasters are written whole before the
    // passes read them, and bound by the bytes written: they come from the
    // staging pool, which keeps them for the next frames. The coverage staging is
    // made anew, as the passes rely on its zeroed bytes where they write none.
    const auto staging_buffer = [&](
        const char* label,
        std::uint64_t size,
        progpu::native::webgpu::buffer_usage_flags usage) -> WGPUBuffer {
        if (size == 0U) {
            return create_buffer(label, size, usage);
        }
        return engine->acquire_raster_staging(temporary, label, size, usage);
    };
    if (rasterizes) {
        if (no_compute) {
            for (auto& uniform : path_uniforms) {
                uniform.output_row_words = engine->path_atlas_size;
            }
            fallback_buckets = progpu::native::bucket_no_compute_path_uniforms(
                path_uniforms,
                path_records,
                std::span<const progpu_native_path_segment>(frame->segments, frame->segment_count));
            if (!has_inline_path_operation &&
                path_uniforms.size() < frame->path_count &&
                !path_records.empty()) {
                std::size_t work_seg_count = 0U;
                for (const auto& rec : path_records) {
                    work_seg_count += rec.segment_count;
                }
                if (work_seg_count > 0U && work_seg_count < frame->segment_count) {
                    compacted_segments.reserve(work_seg_count);
                    for (auto& rec : path_records) {
                        const auto* first = frame->segments + rec.start_segment;
                        rec.start_segment = static_cast<std::uint32_t>(compacted_segments.size());
                        compacted_segments.insert(
                            compacted_segments.end(),
                            first,
                            first + rec.segment_count);
                    }
                }
            }
        }
        const progpu_native_path_segment* upload_segments = compacted_segments.empty()
            ? frame->segments
            : compacted_segments.data();
        const std::size_t upload_segment_count = compacted_segments.empty()
            ? frame->segment_count
            : compacted_segments.size();
        path_uniform_buffer = staging_buffer(
            "ProGPU native path uniforms",
            std::max<std::uint64_t>(uniform_bytes, sizeof(gpu_path_uniforms)),
            WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
        split_leaf_uniform_buffers.resize(
            split_leaf_uniforms.size(),
            nullptr);
        for (std::size_t phase_index = 0U;
             phase_index < split_leaf_uniforms.size();
             ++phase_index) {
            if (!split_leaf_uniforms[phase_index].empty()) {
                split_leaf_uniform_buffers[phase_index] = staging_buffer(
                    "ProGPU native split boolean leaf uniforms",
                    split_leaf_uniforms[phase_index].size() *
                        sizeof(gpu_path_uniforms),
                    WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
            }
        }
        split_signed_leaf_uniform_buffers.resize(
            split_signed_leaf_uniforms.size(),
            nullptr);
        for (std::size_t phase_index = 0U;
             phase_index < split_signed_leaf_uniforms.size();
             ++phase_index) {
            if (!split_signed_leaf_uniforms[phase_index].empty()) {
                split_signed_leaf_uniform_buffers[phase_index] =
                    staging_buffer(
                        "ProGPU native split signed-winding leaf uniforms",
                        split_signed_leaf_uniforms[phase_index].size() *
                            sizeof(gpu_path_uniforms),
                        WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
            }
        }
        path_record_buffer = staging_buffer(
            "ProGPU native path records",
            path_records.size() * sizeof(gpu_path_record),
            WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
        path_segment_buffer = staging_buffer(
            "ProGPU native path segments",
            upload_segment_count * sizeof(progpu_native_path_segment),
            WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
        if (!no_compute) {
            const std::uint64_t coverage_alloc_bytes =
                (coverage_staging_bytes + 3U) & ~std::uint64_t{3U};
            coverage_buffer = staging_buffer(
                "ProGPU native path coverage staging",
                coverage_alloc_bytes,
                WGPUBufferUsage_Storage | WGPUBufferUsage_CopySrc | WGPUBufferUsage_CopyDst);
            coverage_combine_uniform_buffer = staging_buffer(
                "ProGPU native path coverage combine uniforms",
                std::max<std::size_t>(
                    coverage_combine_uniforms.size(),
                    1U) * sizeof(gpu_path_coverage_combine_uniforms),
                WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
            signed_coverage_combine_uniform_buffer = staging_buffer(
                "ProGPU native signed-winding combine uniforms",
                std::max<std::size_t>(
                    signed_coverage_combine_uniforms.size(),
                    1U) * sizeof(gpu_path_coverage_combine_uniforms),
                WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
        }
        bool split_buffer_allocation_failed = false;
        for (std::size_t phase_index = 0U;
             phase_index < split_leaf_uniforms.size();
             ++phase_index) {
            split_buffer_allocation_failed |=
                !split_leaf_uniforms[phase_index].empty() &&
                split_leaf_uniform_buffers[phase_index] == nullptr;
        }
        for (std::size_t phase_index = 0U;
             phase_index < split_signed_leaf_uniforms.size();
             ++phase_index) {
            split_buffer_allocation_failed |=
                !split_signed_leaf_uniforms[phase_index].empty() &&
                split_signed_leaf_uniform_buffers[phase_index] == nullptr;
        }
        if (path_uniform_buffer == nullptr || split_buffer_allocation_failed ||
            path_record_buffer == nullptr ||
            path_segment_buffer == nullptr ||
            (!no_compute && (coverage_buffer == nullptr ||
                coverage_combine_uniform_buffer == nullptr ||
                signed_coverage_combine_uniform_buffer == nullptr))) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The native path raster staging buffers could not be allocated.");
        }
        std::uint64_t split_leaf_uniform_bytes = 0U;
        const std::uint64_t record_bytes = path_records.size() *
            sizeof(gpu_path_record);
        const std::uint64_t segment_bytes = upload_segment_count *
            sizeof(progpu_native_path_segment);
        if (uniform_bytes != 0U) {
            wgpuQueueWriteBuffer(engine->queue, path_uniform_buffer, 0U,
                size_dispatches.groups.empty()
                    ? static_cast<const void*>(path_uniforms.data())
                    : static_cast<const void*>(size_dispatches.uniforms.data()), uniform_bytes);
        }
        for (std::size_t phase_index = 0U;
             phase_index < split_leaf_uniforms.size();
             ++phase_index) {
            const std::uint64_t phase_bytes =
                split_leaf_uniforms[phase_index].size() *
                    sizeof(gpu_path_uniforms);
            split_leaf_uniform_bytes += phase_bytes;
            if (phase_bytes != 0U) {
                wgpuQueueWriteBuffer(
                    engine->queue,
                    split_leaf_uniform_buffers[phase_index],
                    0U,
                    split_leaf_uniforms[phase_index].data(),
                    phase_bytes);
            }
        }
        for (std::size_t phase_index = 0U;
             phase_index < split_signed_leaf_uniforms.size();
             ++phase_index) {
            const std::uint64_t phase_bytes =
                split_signed_leaf_uniforms[phase_index].size() *
                    sizeof(gpu_path_uniforms);
            split_leaf_uniform_bytes += phase_bytes;
            if (phase_bytes != 0U) {
                wgpuQueueWriteBuffer(
                    engine->queue,
                    split_signed_leaf_uniform_buffers[phase_index],
                    0U,
                    split_signed_leaf_uniforms[phase_index].data(),
                    phase_bytes);
            }
        }
        wgpuQueueWriteBuffer(engine->queue, path_record_buffer, 0U,
            path_records.data(), record_bytes);
        wgpuQueueWriteBuffer(engine->queue, path_segment_buffer, 0U,
            upload_segments, segment_bytes);
        const std::uint64_t combine_uniform_bytes =
            coverage_combine_uniforms.size() *
                sizeof(gpu_path_coverage_combine_uniforms);
        if (!no_compute && combine_uniform_bytes != 0U) {
            wgpuQueueWriteBuffer(
                engine->queue,
                coverage_combine_uniform_buffer,
                0U,
                coverage_combine_uniforms.data(),
                combine_uniform_bytes);
        }
        const std::uint64_t signed_combine_uniform_bytes =
            signed_coverage_combine_uniforms.size() *
                sizeof(gpu_path_coverage_combine_uniforms);
        if (!no_compute && signed_combine_uniform_bytes != 0U) {
            wgpuQueueWriteBuffer(
                engine->queue,
                signed_coverage_combine_uniform_buffer,
                0U,
                signed_coverage_combine_uniforms.data(),
                signed_combine_uniform_bytes);
        }
        path_upload_bytes = uniform_bytes + split_leaf_uniform_bytes +
            record_bytes + segment_bytes + combine_uniform_bytes +
            signed_combine_uniform_bytes;

        if (no_compute) {
            const std::array<WGPUBindGroupEntry, 3U> entries{{
                {nullptr, 0U, path_uniform_buffer, 0U,
                    std::max<std::uint64_t>(uniform_bytes, sizeof(gpu_path_uniforms)),
                    nullptr, nullptr},
                {nullptr, 1U, path_record_buffer, 0U, record_bytes, nullptr, nullptr},
                {nullptr, 2U, path_segment_buffer, 0U, segment_bytes, nullptr, nullptr}
            }};
            WGPUBindGroupDescriptor descriptor{};
            descriptor.label = progpu::native::webgpu::string_view("ProGPU native path raster fallback bind group");
            descriptor.layout = engine->path_raster_fallback_layout;
            descriptor.entryCount = entries.size();
            descriptor.entries = entries.data();
            raster_bind_group = wgpuDeviceCreateBindGroup(engine->device, &descriptor);
            if (raster_bind_group == nullptr) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "The native path raster fallback bind group could not be created.");
            }
        } else {
        const auto create_raster_bind_group = [
            engine,
            path_record_buffer,
            record_bytes,
            path_segment_buffer,
            segment_bytes,
            coverage_buffer,
            coverage_staging_bytes](
            const char* label,
            WGPUBuffer uniform_buffer,
            std::uint64_t uniform_size,
            WGPUBuffer combine_buffer,
            std::uint64_t combine_size,
            std::uint64_t uniform_offset = 0U) {
            const std::array<WGPUBindGroupEntry, 5U> entries{{
                {nullptr, 0U, uniform_buffer, uniform_offset,
                    std::max<std::uint64_t>(
                        uniform_size,
                        sizeof(gpu_path_uniforms)),
                    nullptr, nullptr},
                {nullptr, 1U, path_record_buffer, 0U, record_bytes,
                    nullptr, nullptr},
                {nullptr, 2U, path_segment_buffer, 0U, segment_bytes,
                    nullptr, nullptr},
                {nullptr, 3U, coverage_buffer, 0U,
                    coverage_staging_bytes, nullptr, nullptr},
                {nullptr, 4U, combine_buffer, 0U,
                    std::max<std::uint64_t>(
                        combine_size,
                        sizeof(gpu_path_coverage_combine_uniforms)),
                    nullptr, nullptr}
            }};
            WGPUBindGroupDescriptor descriptor{};
            descriptor.label = progpu::native::webgpu::string_view(label);
            descriptor.layout = engine->path_raster_layout;
            descriptor.entryCount = entries.size();
            descriptor.entries = entries.data();
            return wgpuDeviceCreateBindGroup(engine->device, &descriptor);
        };
        raster_bind_group = create_raster_bind_group(
            "ProGPU native path raster bind group",
            path_uniform_buffer,
            size_dispatches.groups.empty() ? uniform_bytes : size_dispatches.groups.front().bytes,
            coverage_combine_uniform_buffer,
            combine_uniform_bytes);
        temporary.size_bind_groups.resize(
            size_dispatches.groups.empty() ? 0U : size_dispatches.groups.size() - 1U, nullptr);
        bool size_bind_group_creation_failed = false;
        for (std::size_t i = 1U; i < size_dispatches.groups.size(); ++i) {
            const auto& group = size_dispatches.groups[i];
            temporary.size_bind_groups[i - 1U] = create_raster_bind_group(
                "ProGPU native path size bind group", path_uniform_buffer, group.bytes,
                coverage_combine_uniform_buffer, combine_uniform_bytes, group.offset);
            size_bind_group_creation_failed |= temporary.size_bind_groups[i - 1U] == nullptr;
        }
        split_leaf_bind_groups.resize(split_leaf_uniforms.size(), nullptr);
        bool split_bind_group_creation_failed = false;
        for (std::size_t phase_index = 0U;
             phase_index < split_leaf_uniforms.size();
             ++phase_index) {
            const std::uint64_t phase_bytes =
                split_leaf_uniforms[phase_index].size() *
                    sizeof(gpu_path_uniforms);
            if (phase_bytes != 0U) {
                split_leaf_bind_groups[phase_index] =
                    create_raster_bind_group(
                        "ProGPU native split boolean leaf bind group",
                        split_leaf_uniform_buffers[phase_index],
                        phase_bytes,
                        coverage_combine_uniform_buffer,
                        combine_uniform_bytes);
                split_bind_group_creation_failed |=
                    split_leaf_bind_groups[phase_index] == nullptr;
            }
        }
        split_signed_leaf_bind_groups.resize(
            split_signed_leaf_uniforms.size(),
            nullptr);
        for (std::size_t phase_index = 0U;
             phase_index < split_signed_leaf_uniforms.size();
             ++phase_index) {
            const std::uint64_t phase_bytes =
                split_signed_leaf_uniforms[phase_index].size() *
                    sizeof(gpu_path_uniforms);
            if (phase_bytes != 0U) {
                split_signed_leaf_bind_groups[phase_index] =
                    create_raster_bind_group(
                        "ProGPU native split signed-winding leaf bind group",
                        split_signed_leaf_uniform_buffers[phase_index],
                        phase_bytes,
                        signed_coverage_combine_uniform_buffer,
                        signed_combine_uniform_bytes);
                split_bind_group_creation_failed |=
                    split_signed_leaf_bind_groups[phase_index] == nullptr;
            }
        }
        if (!signed_coverage_combine_uniforms.empty()) {
            signed_combine_bind_group = create_raster_bind_group(
                "ProGPU native signed-winding combine bind group",
                path_uniform_buffer,
                uniform_bytes,
                signed_coverage_combine_uniform_buffer,
                signed_combine_uniform_bytes);
            split_bind_group_creation_failed |=
                signed_combine_bind_group == nullptr;
        }
        if (raster_bind_group == nullptr || size_bind_group_creation_failed ||
            split_bind_group_creation_failed) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native path raster bind group could not be created.");
        }
        }
    }

    if (raster_bind_group != nullptr) {
        const auto has_work = [](const auto& phases) {
            return std::any_of(phases.begin(), phases.end(),
                [](const auto& phase) { return !phase.empty(); });
        };
        const path_raster_pipeline_requirements required = no_compute
            ? path_raster_pipeline_requirements{
                .linear_path = fallback_buckets.counts[0] != 0U,
                .cubic_path = fallback_buckets.counts[1] != 0U,
                .single_path = fallback_buckets.counts[2] != 0U,
                .ordinary = fallback_buckets.counts[3] != 0U,
                .inline_signed = fallback_buckets.counts[4] != 0U,
                .linear_winding = fallback_buckets.counts[5] != 0U,
                .split_leaf = false,
                .split_boolean = false,
                .split_signed = false
            }
            : path_raster_pipeline_requirements{
                .linear_path = !path_uniforms.empty() && !has_inline_path_operation &&
                    has_only_linear_segments,
                .cubic_path = !path_uniforms.empty() && !has_inline_path_operation &&
                    !has_only_linear_segments && has_only_line_or_cubic_segments,
                .single_path = !path_uniforms.empty() && !has_inline_path_operation &&
                    !has_only_line_or_cubic_segments,
                .ordinary = !path_uniforms.empty() && has_inline_path_operation &&
                    !has_inline_signed_winding,
                .inline_signed = !path_uniforms.empty() && has_inline_signed_winding &&
                    !has_only_linear_segments,
                .linear_winding = !path_uniforms.empty() && has_inline_signed_winding &&
                    has_only_linear_segments,
                .split_leaf = has_work(split_leaf_uniforms),
                .split_boolean = !coverage_combine_uniforms.empty(),
                .split_signed = has_work(split_signed_leaf_uniforms) ||
                    !signed_coverage_combine_uniforms.empty()
            };
        if (!ensure_path_raster_pipelines(*engine, required)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The requested native path raster pipelines could not be created.");
        }
    }

    const bool split_raster_submissions =
        !coverage_combine_uniforms.empty() ||
        !signed_coverage_combine_uniforms.empty();
    const bool restore_semantic_encoder = split_raster_submissions &&
        engine->semantic_encoder != nullptr;
    if (restore_semantic_encoder) {
        WGPUCommandEncoder semantic_encoder = engine->semantic_encoder;
        engine->semantic_encoder = nullptr;
        engine->semantic_vector_mask_uses_shared_clip_resources = false;
        WGPUCommandBufferDescriptor command_descriptor{};
        command_descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native pre-XOR semantic commands");
        WGPUCommandBuffer command = wgpuCommandEncoderFinish(
            semantic_encoder,
            &command_descriptor);
        wgpuCommandEncoderRelease(semantic_encoder);
        if (command == nullptr) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The pre-XOR semantic command buffer could not be finished.");
        }
        engine->submit(command);
        wgpuCommandBufferRelease(command);
    }
    const bool owns_encoder = engine->semantic_encoder == nullptr;
    WGPUCommandEncoder encoder = engine->semantic_encoder;
    WGPUCommandEncoderDescriptor encoder_descriptor{};
    encoder_descriptor.label = progpu::native::webgpu::string_view("ProGPU native retained path frame encoder");
    if (owns_encoder) {
        encoder = wgpuDeviceCreateCommandEncoder(
            engine->device,
            &encoder_descriptor);
    }
    if (encoder == nullptr) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native path command encoder could not be created.");
    }
    const auto submit_raster_phase = [&](const char* label) {
        WGPUCommandBufferDescriptor command_descriptor{};
        command_descriptor.label =
            progpu::native::webgpu::string_view(label);
        WGPUCommandBuffer command = wgpuCommandEncoderFinish(
            encoder,
            &command_descriptor);
        wgpuCommandEncoderRelease(encoder);
        encoder = nullptr;
        if (command == nullptr) {
            return false;
        }
        engine->submit(command);
        wgpuCommandBufferRelease(command);
        encoder = wgpuDeviceCreateCommandEncoder(
            engine->device,
            &encoder_descriptor);
        return encoder != nullptr;
    };

    if (raster_bind_group != nullptr && no_compute) {
        if (!path_uniforms.empty()) {
            const std::array<WGPURenderPipeline, 6U> bucket_pipelines{{
                engine->path_raster_fallback_linear_pipeline,
                engine->path_raster_fallback_cubic_pipeline,
                engine->path_raster_fallback_single_pipeline,
                engine->path_raster_fallback_ordinary_pipeline,
                engine->path_raster_fallback_signed_pipeline,
                engine->path_raster_fallback_linear_winding_pipeline
            }};
            WGPURenderPassColorAttachment raster_attachment{};
            progpu::native::webgpu::initialize_color_attachment(raster_attachment);
            raster_attachment.view = engine->path_atlas_texture_view;
            raster_attachment.loadOp = WGPULoadOp_Load;
            raster_attachment.storeOp = WGPUStoreOp_Store;
            WGPURenderPassDescriptor raster_descriptor{};
            raster_descriptor.label = progpu::native::webgpu::string_view(
                "ProGPU native path raster fallback pass");
            raster_descriptor.colorAttachmentCount = 1U;
            raster_descriptor.colorAttachments = &raster_attachment;
            WGPURenderPassEncoder raster_pass =
                wgpuCommandEncoderBeginRenderPass(encoder, &raster_descriptor);
            if (raster_pass == nullptr) {
                if (owns_encoder && encoder != nullptr) {
                    wgpuCommandEncoderRelease(encoder);
                }
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "A native path raster fallback pass could not be created.");
            }
            wgpuRenderPassEncoderSetBindGroup(raster_pass, 0U, raster_bind_group, 0U, nullptr);
            for (std::size_t b = 0U; b < bucket_pipelines.size(); ++b) {
                if (fallback_buckets.counts[b] == 0U) {
                    continue;
                }
                if (bucket_pipelines[b] == nullptr) {
                    wgpuRenderPassEncoderEnd(raster_pass);
                    wgpuRenderPassEncoderRelease(raster_pass);
                    if (owns_encoder && encoder != nullptr) {
                        wgpuCommandEncoderRelease(encoder);
                    }
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                        "A native path raster fallback pipeline could not be bound.");
                }
                wgpuRenderPassEncoderSetPipeline(raster_pass, bucket_pipelines[b]);
                wgpuRenderPassEncoderDraw(
                    raster_pass,
                    6U,
                    fallback_buckets.counts[b],
                    0U,
                    fallback_buckets.offsets[b]);
            }
            wgpuRenderPassEncoderEnd(raster_pass);
            wgpuRenderPassEncoderRelease(raster_pass);
        }
    } else if (raster_bind_group != nullptr) {
        std::uint32_t workgroups_x = 0U;
        std::uint32_t split_workgroups_x = 0U;
        std::uint32_t workgroups_y = 0U;
        for (const auto& raster : engine->path_rasters) {
            workgroups_x = std::max(
                workgroups_x,
                (raster.width + 63U) / 64U);
            split_workgroups_x = std::max(
                split_workgroups_x,
                (raster.width + 15U) / 16U);
            workgroups_y = std::max(
                workgroups_y,
                (raster.height + 15U) / 16U);
        }
        std::uint32_t signed_leaf_workgroups_x = 0U;
        std::uint32_t signed_leaf_workgroups_y = 0U;
        for (const auto& phase : split_signed_leaf_uniforms) {
            for (const auto& uniform : phase) {
                signed_leaf_workgroups_x = std::max(
                    signed_leaf_workgroups_x,
                    (uniform.width + 15U) / 16U);
                signed_leaf_workgroups_y = std::max(
                    signed_leaf_workgroups_y,
                    (uniform.height * 8U + 15U) / 16U);
            }
        }
        std::uint32_t signed_pack_workgroups_x = 0U;
        std::uint32_t signed_pack_workgroups_y = 0U;
        std::uint32_t signed_sample_workgroups_x = 0U;
        std::uint32_t signed_sample_workgroups_y = 0U;
        for (const auto& uniform : signed_coverage_combine_uniforms) {
            signed_pack_workgroups_x = std::max(
                signed_pack_workgroups_x,
                (uniform.width + 63U) / 64U);
            signed_pack_workgroups_y = std::max(
                signed_pack_workgroups_y,
                (uniform.height + 15U) / 16U);
            signed_sample_workgroups_x = std::max(
                signed_sample_workgroups_x,
                (uniform.width + 15U) / 16U);
            signed_sample_workgroups_y = std::max(
                signed_sample_workgroups_y,
                (uniform.height + 15U) / 16U);
        }
        const auto encode_raster_pass = [&](
            const char* label,
            WGPUBindGroup bind_group,
            std::size_t uniform_count,
            WGPUComputePipeline pipeline,
            std::uint32_t dispatch_x,
            std::uint32_t dispatch_y,
            std::span<const path_raster_dispatch> groups = {}) {
            if (uniform_count == 0U) {
                return true;
            }
            WGPUComputePassDescriptor compute_descriptor{};
            compute_descriptor.label =
                progpu::native::webgpu::string_view(label);
            WGPUComputePassEncoder compute_pass =
                wgpuCommandEncoderBeginComputePass(
                    encoder,
                    &compute_descriptor);
            if (compute_pass == nullptr) {
                return false;
            }
            wgpuComputePassEncoderSetPipeline(
                compute_pass,
                pipeline);
            if (groups.empty()) {
                wgpuComputePassEncoderSetBindGroup(compute_pass, 0U, bind_group, 0U, nullptr);
                engine->dispatch_compute(compute_pass, pipeline, dispatch_x, dispatch_y,
                    static_cast<std::uint32_t>(uniform_count));
            } else {
                // Independent output slices share one pass and original submission.
                for (std::size_t i = 0U; i < groups.size(); ++i) {
                    const auto& group = groups[i];
                    wgpuComputePassEncoderSetBindGroup(compute_pass, 0U,
                        i == 0U ? bind_group : temporary.size_bind_groups[i - 1U], 0U, nullptr);
                    engine->dispatch_compute(compute_pass, pipeline, group.x, group.y, group.count);
                }
            }
            wgpuComputePassEncoderEnd(compute_pass);
            wgpuComputePassEncoderRelease(compute_pass);
            return true;
        };
        if (coverage_staging_bytes != 0U && coverage_buffer != nullptr) {
            const std::uint64_t clear_bytes =
                (coverage_staging_bytes + 3U) & ~std::uint64_t{3U};
            wgpuCommandEncoderClearBuffer(encoder, coverage_buffer, 0U, clear_bytes);
        }
        if (!encode_raster_pass(
                "ProGPU native path coverage pass",
                raster_bind_group,
                path_uniforms.size(),
                has_inline_signed_winding
                    ? has_only_linear_segments
                        ? engine->path_raster_linear_winding_pipeline
                        : engine->path_raster_pipeline
                    : has_inline_path_operation
                        ? engine->path_raster_ordinary_pipeline
                        : has_only_linear_segments
                            ? engine->path_raster_linear_path_pipeline
                            : has_only_line_or_cubic_segments
                                ? engine->path_raster_cubic_path_pipeline
                                : engine->path_raster_single_path_pipeline,
                workgroups_x,
                workgroups_y, size_dispatches.groups)) {
            if (owns_encoder && encoder != nullptr) {
                wgpuCommandEncoderRelease(encoder);
            }
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "A native path compute pass could not be created.");
        }
        for (std::size_t phase_index = 0U;
             phase_index < split_leaf_uniforms.size();
             ++phase_index) {
            if (!encode_raster_pass(
                    "ProGPU native path split boolean leaf coverage pass",
                    split_leaf_bind_groups[phase_index],
                    split_leaf_uniforms[phase_index].size(),
                    engine->path_split_leaf_pipeline,
                    split_workgroups_x,
                    workgroups_y)) {
                if (owns_encoder && encoder != nullptr) {
                    wgpuCommandEncoderRelease(encoder);
                }
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "A native path split boolean compute pass could not be created.");
            }
            if (split_raster_submissions &&
                !submit_raster_phase(
                    "ProGPU native path split boolean raster phase commands")) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "A native path split boolean raster phase could not be submitted.");
            }
        }
        for (std::size_t phase_index = 0U;
             phase_index < split_signed_leaf_uniforms.size();
             ++phase_index) {
            if (!encode_raster_pass(
                    "ProGPU native path signed-winding leaf coverage pass",
                    split_signed_leaf_bind_groups[phase_index],
                    split_signed_leaf_uniforms[phase_index].size(),
                    engine->path_split_signed_leaf_pipeline,
                    signed_leaf_workgroups_x,
                    signed_leaf_workgroups_y)) {
                if (owns_encoder && encoder != nullptr) {
                    wgpuCommandEncoderRelease(encoder);
                }
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "A native path signed-winding leaf pass could not be created.");
            }
            if (!submit_raster_phase(
                    "ProGPU native path signed-winding leaf commands")) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "A native path signed-winding leaf phase could not be submitted.");
            }
        }

        if (!signed_coverage_combine_uniforms.empty()) {
            WGPUComputePassDescriptor row_descriptor{};
            row_descriptor.label =
                progpu::native::webgpu::string_view(
                    "ProGPU native path signed-winding sample combine pass");
            WGPUComputePassEncoder row_pass =
                wgpuCommandEncoderBeginComputePass(
                    encoder,
                    &row_descriptor);
            if (row_pass == nullptr) {
                if (owns_encoder) {
                    wgpuCommandEncoderRelease(encoder);
                }
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "The native path signed-winding sample pass could not be created.");
            }
            wgpuComputePassEncoderSetPipeline(
                row_pass,
                engine->path_split_signed_rows_pipeline);
            wgpuComputePassEncoderSetBindGroup(
                row_pass,
                0U,
                signed_combine_bind_group,
                0U,
                nullptr);
            engine->dispatch_compute(
                row_pass,
                engine->path_split_signed_rows_pipeline,
                signed_sample_workgroups_x,
                signed_sample_workgroups_y,
                static_cast<std::uint32_t>(
                    signed_coverage_combine_uniforms.size()));
            wgpuComputePassEncoderEnd(row_pass);
            wgpuComputePassEncoderRelease(row_pass);
        }

        if (!coverage_combine_uniforms.empty()) {
            WGPUComputePassDescriptor combine_descriptor{};
            combine_descriptor.label =
                progpu::native::webgpu::string_view(
                    "ProGPU native path split boolean coverage combine pass");
            WGPUComputePassEncoder combine_pass =
                wgpuCommandEncoderBeginComputePass(
                    encoder,
                    &combine_descriptor);
            if (combine_pass == nullptr) {
                if (owns_encoder) {
                    wgpuCommandEncoderRelease(encoder);
                }
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "The native path split boolean combine pass could not be created.");
            }
            wgpuComputePassEncoderSetPipeline(
                combine_pass,
                engine->path_split_boolean_combine_pipeline);
            wgpuComputePassEncoderSetBindGroup(
                combine_pass,
                0U,
                raster_bind_group,
                0U,
                nullptr);
            engine->dispatch_compute(
                combine_pass,
                engine->path_split_boolean_combine_pipeline,
                workgroups_x,
                workgroups_y,
                static_cast<std::uint32_t>(
                    coverage_combine_uniforms.size()));
            wgpuComputePassEncoderEnd(combine_pass);
            wgpuComputePassEncoderRelease(combine_pass);
        }

        if (!signed_coverage_combine_uniforms.empty()) {
            WGPUComputePassDescriptor combine_descriptor{};
            combine_descriptor.label =
                progpu::native::webgpu::string_view(
                    "ProGPU native path signed-winding coverage pack pass");
            WGPUComputePassEncoder combine_pass =
                wgpuCommandEncoderBeginComputePass(
                    encoder,
                    &combine_descriptor);
            if (combine_pass == nullptr) {
                if (owns_encoder) {
                    wgpuCommandEncoderRelease(encoder);
                }
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "The native path signed-winding pack pass could not be created.");
            }
            wgpuComputePassEncoderSetPipeline(
                combine_pass,
                engine->path_split_signed_coverage_pipeline);
            wgpuComputePassEncoderSetBindGroup(
                combine_pass,
                0U,
                signed_combine_bind_group,
                0U,
                nullptr);
            engine->dispatch_compute(
                combine_pass,
                engine->path_split_signed_coverage_pipeline,
                signed_pack_workgroups_x,
                signed_pack_workgroups_y,
                static_cast<std::uint32_t>(
                    signed_coverage_combine_uniforms.size()));
            wgpuComputePassEncoderEnd(combine_pass);
            wgpuComputePassEncoderRelease(combine_pass);
        }

        // Many rasters go into the atlas with one draw of the scatter pass, which
        // writes the texels their copies would; a few are copied, one command each.
        constexpr std::size_t scatter_min_rasters = 8U;
        bool scattered = false;
        if (engine->path_rasters.size() >= scatter_min_rasters &&
            engine->path_atlas_texture_view != nullptr &&
            ensure_path_scatter_pipeline(*engine)) {
            std::vector<std::uint32_t> words;
            words.reserve(engine->path_rasters.size() * 8U);
            for (const auto& raster : engine->path_rasters) {
                words.insert(words.end(), {raster.atlas_x, raster.atlas_y, raster.width, raster.height,
                    raster.output_offset, raster.output_bytes_per_row, engine->path_atlas_size, 0U});
            }
            temporary.scatter_rasters = staging_buffer(
                "ProGPU native path coverage scatter rasters",
                words.size() * sizeof(std::uint32_t),
                WGPUBufferUsage_Storage | WGPUBufferUsage_CopyDst);
            if (temporary.scatter_rasters != nullptr) {
                wgpuQueueWriteBuffer(engine->queue, temporary.scatter_rasters, 0U, words.data(),
                    words.size() * sizeof(std::uint32_t));
                const std::array<WGPUBindGroupEntry, 2U> entries{{
                    {nullptr, 0U, coverage_buffer, 0U, coverage_staging_bytes, nullptr, nullptr},
                    {nullptr, 1U, temporary.scatter_rasters, 0U, words.size() * sizeof(std::uint32_t), nullptr,
                        nullptr},
                }};
                WGPUBindGroupDescriptor group_descriptor{};
                group_descriptor.label =
                    progpu::native::webgpu::string_view("ProGPU native path coverage scatter bind group");
                group_descriptor.layout = engine->path_scatter_layout;
                group_descriptor.entryCount = entries.size();
                group_descriptor.entries = entries.data();
                temporary.scatter_bind_group = wgpuDeviceCreateBindGroup(engine->device, &group_descriptor);
            }
            if (temporary.scatter_bind_group != nullptr) {
                WGPURenderPassColorAttachment scatter_attachment{};
                progpu::native::webgpu::initialize_color_attachment(scatter_attachment);
                scatter_attachment.view = engine->path_atlas_texture_view;
                scatter_attachment.loadOp = WGPULoadOp_Load;
                scatter_attachment.storeOp = WGPUStoreOp_Store;
                WGPURenderPassDescriptor scatter_descriptor{};
                scatter_descriptor.label =
                    progpu::native::webgpu::string_view("ProGPU native path coverage scatter pass");
                scatter_descriptor.colorAttachmentCount = 1U;
                scatter_descriptor.colorAttachments = &scatter_attachment;
                WGPURenderPassEncoder scatter_pass =
                    wgpuCommandEncoderBeginRenderPass(encoder, &scatter_descriptor);
                if (scatter_pass != nullptr) {
                    wgpuRenderPassEncoderSetPipeline(scatter_pass, engine->path_scatter_pipeline);
                    wgpuRenderPassEncoderSetBindGroup(scatter_pass, 0U, temporary.scatter_bind_group, 0U, nullptr);
                    wgpuRenderPassEncoderDraw(scatter_pass, 6U,
                        static_cast<std::uint32_t>(engine->path_rasters.size()), 0U, 0U);
                    wgpuRenderPassEncoderEnd(scatter_pass);
                    wgpuRenderPassEncoderRelease(scatter_pass);
                    scattered = true;
                }
            }
        }
        for (std::size_t index = 0U; !scattered && index < engine->path_rasters.size(); ++index) {
            const auto& raster = engine->path_rasters[index];
            progpu::native::webgpu::image_copy_buffer source{};
            source.buffer = coverage_buffer;
            source.layout.offset = raster.output_offset;
            source.layout.bytesPerRow = raster.output_bytes_per_row;
            source.layout.rowsPerImage = raster.height;
            progpu::native::webgpu::image_copy_texture destination{};
            destination.texture = engine->path_atlas_texture;
            destination.origin = {raster.atlas_x, raster.atlas_y, 0U};
            destination.aspect = WGPUTextureAspect_All;
            const WGPUExtent3D extent{raster.width, raster.height, 1U};
            wgpuCommandEncoderCopyBufferToTexture(
                encoder,
                &source,
                &destination,
                &extent);
        }
    }

    const std::uint32_t selected_first_index =
        engine->compiled->path_draw_active
        ? engine->compiled->path_first_index
        : 0U;
    const std::uint32_t selected_index_count =
        engine->compiled->path_draw_active
        ? engine->compiled->path_index_count
        : static_cast<std::uint32_t>(engine->compiled->path_indices.size());
    if (!engine->semantic_prepare_only) {
    WGPURenderPassColorAttachment color_attachment{};
    progpu::native::webgpu::initialize_color_attachment(color_attachment);
    color_attachment.view = use_group_layer
        ? engine->layer_texture_view
        : reinterpret_cast<WGPUTextureView>(frame->target_view);
    color_attachment.loadOp = !use_group_layer &&
            engine->semantic_load_target
        ? WGPULoadOp_Load
        : WGPULoadOp_Clear;
    color_attachment.storeOp = WGPUStoreOp_Store;
    color_attachment.clearValue = use_group_layer
        ? WGPUColor{0.0, 0.0, 0.0, 0.0}
        : WGPUColor{
            frame->clear_color.r,
            frame->clear_color.g,
            frame->clear_color.b,
            frame->clear_color.a};
    WGPURenderPassDescriptor pass_descriptor{};
    pass_descriptor.label = progpu::native::webgpu::string_view("ProGPU native retained path pass");
    pass_descriptor.colorAttachmentCount = 1U;
    pass_descriptor.colorAttachments = &color_attachment;
    WGPURenderPassEncoder pass = wgpuCommandEncoderBeginRenderPass(
        encoder,
        &pass_descriptor);
    if (pass == nullptr) {
        if (owns_encoder) {
            wgpuCommandEncoderRelease(encoder);
        }
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native path render pass could not be created.");
    }
    if (selected_first_index > engine->compiled->path_indices.size() ||
        selected_index_count >
            engine->compiled->path_indices.size() - selected_first_index) {
        wgpuRenderPassEncoderEnd(pass);
        wgpuRenderPassEncoderRelease(pass);
        if (owns_encoder) {
            wgpuCommandEncoderRelease(encoder);
        }
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic path packed-page draw range is invalid.");
    }
    if (selected_index_count != 0U && draw_state.opacity != 0.0F &&
        (use_group_layer || draw_state.has_drawable_clip)) {
        if (engine->analytic_pipeline == nullptr && !create_analytic_pipeline(*engine)) {
            wgpuRenderPassEncoderEnd(pass);
            wgpuRenderPassEncoderRelease(pass);
            if (owns_encoder) {
                wgpuCommandEncoderRelease(encoder);
            }
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native analytic path pipeline could not be created.");
        }
        if (!use_group_layer) {
            apply_scissor(pass, draw_state);
        }
        wgpuRenderPassEncoderSetPipeline(pass, engine->analytic_pipeline);
        wgpuRenderPassEncoderSetBindGroup(
            pass, 0U, engine->compiled->analytic_uniform_bind_group, 0U, nullptr);
        wgpuRenderPassEncoderSetBindGroup(
            pass, 1U, engine->path_atlas_bind_group, 0U, nullptr);
        wgpuRenderPassEncoderSetVertexBuffer(
            pass, 0U, engine->compiled->path_vertex_buffer, 0U, vertex_bytes);
        wgpuRenderPassEncoderSetIndexBuffer(
            pass,
            engine->compiled->path_index_buffer,
            WGPUIndexFormat_Uint32,
            0U,
            index_bytes);
        wgpuRenderPassEncoderDrawIndexed(
            pass,
            selected_index_count,
            1U,
            selected_first_index,
            0,
            0U);
    }
    wgpuRenderPassEncoderEnd(pass);
    wgpuRenderPassEncoderRelease(pass);
    if (use_group_layer) {
        engine->last_layer_metrics.content_pass_count = 1U;
        if (!encode_group_effect(
                *engine,
                encoder,
                draw_state,
                frame->dpi_scale) ||
            !encode_layer_composite(
                *engine,
                encoder,
                reinterpret_cast<WGPUTextureView>(frame->target_view),
                frame->clear_color,
                draw_state)) {
            if (owns_encoder) {
                wgpuCommandEncoderRelease(encoder);
            }
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The path group composite pass could not be created.");
        }
    }

    }

    if (owns_encoder) {
        WGPUCommandBufferDescriptor command_descriptor{};
        command_descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native retained path commands");
        WGPUCommandBuffer command = wgpuCommandEncoderFinish(
            encoder,
            &command_descriptor);
        wgpuCommandEncoderRelease(encoder);
        if (command == nullptr) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The native path command buffer could not be finished.");
        }
        engine->submit(command);
        wgpuCommandBufferRelease(command);
    }
    if (restore_semantic_encoder) {
        engine->semantic_encoder = wgpuDeviceCreateCommandEncoder(
            engine->device,
            &encoder_descriptor);
        if (engine->semantic_encoder == nullptr) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The post-XOR semantic command encoder could not be created.");
        }
    }
    if (!engine->semantic_prepare_only && use_group_layer) {
        retain_group_layer_content(
            *engine,
            layer_family::path,
            frame->dpi_scale,
            draw_state);
    }

    // The vertices name tiles of this epoch, and the commands that draw them
    // (the scene path records them) the atlas bind group of now.
    if (!compiled_payload_hit) {
        atlas_cache.retain(
            engine->compiled->path_atlas_epoch,
            engine->compiled->path_atlas_area,
            compile_area);
        engine->compiled->path_atlas_area = compile_area;
    }
    engine->compiled->path_atlas_epoch = atlas_cache.epoch();
    engine->compiled->path_atlas_bind_group = engine->path_atlas_bind_group;
    atlas_guard.armed = false;

    std::uint64_t payload_hash = 0U;
    if ((frame->flags &
            PROGPU_NATIVE_GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH) != 0U) {
        if (retain_compiled_payload && engine->compiled->path_payload_hash_stale) {
            auto hash = append_content_hash64(
                14695981039346656037ULL,
                engine->compiled->path_vertices.data(),
                engine->compiled->path_vertices.size() * sizeof(progpu::native::vector_vertex));
            hash = append_content_hash64(hash, engine->compiled->path_indices.data(),
                engine->compiled->path_indices.size() * sizeof(std::uint32_t));
            if (engine->compiled->path_payload_hash_brushes) {
                hash = append_content_hash64(hash, engine->compiled->path_brush_bytes.data(),
                    engine->compiled->path_brush_bytes.size());
            }
            engine->compiled->path_payload_hash = hash;
            engine->compiled->path_payload_hash_stale = false;
        }
        payload_hash = retain_compiled_payload
            ? engine->compiled->path_payload_hash
            : append_content_hash64(
                append_content_hash64(
                    append_content_hash64(
                        14695981039346656037ULL,
                        engine->compiled->path_vertices.data(),
                        vertex_bytes),
                    engine->compiled->path_indices.data(),
                    index_bytes),
                engine->compiled->path_brush_bytes.data(),
                engine->compiled->path_brush_bytes.size());
    }
    engine->last_error.clear();
    if (metrics != nullptr && metrics->struct_size >=
            sizeof(progpu_native_path_frame_metrics)) {
        metrics->draw_call_count = engine->semantic_prepare_only ||
            selected_index_count == 0U ||
            draw_state.opacity == 0.0F ||
            (!use_group_layer && !draw_state.has_drawable_clip)
            ? 0U
            : 1U;
        metrics->vertex_count = static_cast<std::uint32_t>(
            engine->compiled->path_vertices.size());
        metrics->index_count = static_cast<std::uint32_t>(
            engine->compiled->path_indices.size());
        metrics->rasterized_path_count = rasterized_path_count;
        metrics->atlas_width = engine->path_atlas_size;
        metrics->atlas_height = engine->path_atlas_size;
        metrics->atlas_generation = engine->path_atlas_generation;
        metrics->vertex_upload_bytes = path_vertex_upload_bytes;
        metrics->index_upload_bytes = path_index_upload_bytes;
        metrics->brush_upload_bytes = upload_brush_payload ? brush_bytes : 0U;
        metrics->path_upload_bytes = path_upload_bytes;
        metrics->coverage_staging_bytes = coverage_staging_bytes;
        metrics->uniform_upload_bytes = uploaded_uniforms
            ? sizeof(gpu_uniforms)
            : 0U;
        metrics->submission_count = engine->submission_count;
        metrics->payload_hash = payload_hash;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

} // namespace progpu::native::execution
