#include "progpu_native_frame_execution_common.hpp"
#include "progpu_native_semantic_draw_execution.hpp"
#include "progpu_native_semantic_draw_bounds.hpp"
#include "progpu_native_semantic_layer_mask_resources.hpp"
#include "progpu_native_semantic_layer_mask.hpp"
#include "progpu_native_semantic_glyph_identity.hpp"
#include "progpu_native_semantic_glyph_keys.hpp"
#include "../Text/Font/progpu_native_binary_glyph_contract.hpp"
#include "progpu_native_semantic_rgb_glyph.hpp"
#include "progpu_native_target_clear.hpp"
#include "progpu_native_shader_effect_resource.hpp"
#include "progpu_native_glyph_coverage_frame.hpp"
#include "progpu_native_3d_execution.hpp"
#include <type_traits>
#include <unordered_map>
#include <array>
#include <cstdio>
#include <chrono>
#include <cstdlib>
#include <cstring>
#include <span>

namespace progpu::native::execution {

namespace {
// Captured source coverage may retain its physical sampling lattice through an
// integral placement and an unchanged viewport/DPI generation only. Target-local
// origin is subtracted in pixels. No inverse, inferred DPI, epsilon or new shape.
bool source_coverage_placement(const progpu_native_scene_source_coverage_frame& captured,
    const progpu_native_scene_state& state, const semantic_scissor& target,
    const progpu_native_scene_presentation& presentation, float& x, float& y) noexcept {
    if (!valid_source_coverage_frame(captured) ||
        captured.dpi_scale_x != presentation.dpi_scale_x || captured.dpi_scale_y != presentation.dpi_scale_y ||
        captured.pixel_width != presentation.viewport_width || captured.pixel_height != presentation.viewport_height ||
        state.transform.m11 != 1.0F || state.transform.m12 != 0.0F || state.transform.m21 != 0.0F || state.transform.m22 != 1.0F)
        return false;
    const double px = double(state.transform.m31 * captured.dpi_scale_x) + presentation.viewport_x - double(target.x);
    const double py = double(state.transform.m32 * captured.dpi_scale_y) + presentation.viewport_y - double(target.y);
    if (!std::isfinite(px) || !std::isfinite(py) || px != std::floor(px) || py != std::floor(py) ||
        px < -16384.0 || px > 16384.0 || py < -16384.0 || py > 16384.0) return false;
    x = static_cast<float>(px); y = static_cast<float>(py); return true;
}
}

progpu_native_status render_scene(
    progpu_native_engine* engine,
    const progpu_native_scene_frame* frame,
    progpu_native_scene_frame_metrics* metrics) {
    const progpu::native::webgpu::dispatch_scope dispatch_scope(
        engine == nullptr ? nullptr : &engine->webgpu_dispatch);
    constexpr std::uint32_t legacy_metrics_size = offsetof(
        progpu_native_scene_frame_metrics,
        brush_upload_bytes);
    constexpr std::uint32_t legacy_frame_size = offsetof(
        progpu_native_scene_frame,
        flags);
    if (metrics != nullptr &&
        metrics->struct_size >= legacy_metrics_size) {
        const std::uint32_t struct_size = metrics->struct_size;
        std::memset(
            metrics,
            0,
            std::min<std::size_t>(
                struct_size,
                sizeof(progpu_native_scene_frame_metrics)));
        metrics->struct_size = struct_size;
    }
    if (engine == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (!engine->is_owner_thread()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_WRONG_THREAD,
            "Semantic scene rendering is owner-thread affine.");
    }
    WGPUTexture present_copy_source = engine->pending_present_copy_source;
    WGPUTexture present_copy_destination = engine->pending_present_copy_destination;
    engine->pending_present_copy_source = nullptr;
    engine->pending_present_copy_destination = nullptr;
    // What this render compiles into, and replays.
    auto& compiled = *engine->compiled;
    // No commands are open between two frames, so the mask uniform slots
    // that were given back since the last frame began can be used again.
    engine->layer_mask_slots.recycle();
    if (frame == nullptr ||
        frame->struct_size < legacy_frame_size ||
        frame->width == 0U ||
        frame->height == 0U || !std::isfinite(frame->dpi_scale) ||
        frame->dpi_scale <= 0.0F || frame->target_view == 0U ||
        !std::isfinite(frame->clear_color.r) ||
        !std::isfinite(frame->clear_color.g) ||
        !std::isfinite(frame->clear_color.b) ||
        !std::isfinite(frame->clear_color.a) ||
        frame->scene_id == 0U || frame->generation == 0U) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The semantic scene frame descriptor is invalid.");
    }
    constexpr std::uint32_t allowed_frame_flags =
        PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET |
        PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT |
        PROGPU_NATIVE_SCENE_FRAME_PRESENTATION |
        PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES |
        PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED;
    const bool has_extended_frame =
        frame->struct_size >= offsetof(progpu_native_scene_frame, damage_height) + sizeof(float);
    const auto frame_flags = has_extended_frame ? frame->flags : 0U;
    const bool capture_cpu_stages =
        (frame_flags & PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES) != 0U;
    const bool trusted_stream =
        (engine->engine_flags & PROGPU_NATIVE_ENGINE_TRUSTED_SCENE_STREAM) != 0U;
    if (capture_cpu_stages &&
        (metrics == nullptr ||
         metrics->struct_size < sizeof(progpu_native_scene_frame_metrics))) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "Native scene CPU stage capture requires complete frame metrics.");
    }
    engine->counted_uploads = capture_cpu_stages ? &engine->upload_counters : nullptr;
    progpu_native_scene_presentation presentation{};
    if (!semantic::try_resolve_scene_presentation(*frame, presentation)) {
        return engine->fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The semantic scene presentation descriptor is invalid.");
    }
    const bool mapped_presentation =
        presentation.viewport_x != 0U || presentation.viewport_y != 0U ||
        presentation.viewport_width != frame->width ||
        presentation.viewport_height != frame->height ||
        presentation.dpi_scale_x != frame->dpi_scale ||
        presentation.dpi_scale_y != frame->dpi_scale;
    const bool damage_requested =
        (frame_flags & PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT) != 0U;
    const bool preserve_requested =
        (frame_flags & PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET) != 0U;
    const bool band_preculled_requested =
        (frame_flags & PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED) != 0U;
    const auto logical_width = static_cast<float>(
        static_cast<double>(presentation.viewport_width) /
        presentation.dpi_scale_x);
    const auto logical_height = static_cast<float>(
        static_cast<double>(presentation.viewport_height) /
        presentation.dpi_scale_y);
    if ((frame_flags & ~allowed_frame_flags) != 0U ||
        (band_preculled_requested && !damage_requested) ||
        (damage_requested &&
            (!preserve_requested || !std::isfinite(frame->damage_x) ||
                !std::isfinite(frame->damage_y) ||
                !std::isfinite(frame->damage_width) ||
                !std::isfinite(frame->damage_height) ||
                frame->damage_width <= 0.0F ||
                frame->damage_height <= 0.0F ||
                frame->damage_x >= logical_width ||
                frame->damage_y >= logical_height ||
                frame->damage_x + frame->damage_width <= 0.0F ||
                frame->damage_y + frame->damage_height <= 0.0F))) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The semantic scene frame damage descriptor is invalid.");
    }
    select_retained_scene(engine, frame->scene_id);
    if (frame->scene_id != engine->semantic_scene_id ||
        frame->generation != engine->semantic_scene_generation ||
        !engine->has_active_scene_bytes()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "The requested immutable semantic scene generation is not installed.");
    }

    using cpu_clock = std::chrono::steady_clock;
    const auto cpu_start = capture_cpu_stages
        ? cpu_clock::now() : cpu_clock::time_point{};
    const auto trace_encode_requested = []() noexcept {
#if defined(_WIN32)
        char* value = nullptr;
        std::size_t length = 0U;
        if (_dupenv_s(
                &value, &length,
                "PROGPU_NATIVE_TRACE_SCENE_ENCODE") != 0) {
            return false;
        }
        const bool enabled = value != nullptr &&
            std::strcmp(value, "1") == 0;
        std::free(value);
        return enabled;
#else
        const char* value =
            std::getenv("PROGPU_NATIVE_TRACE_SCENE_ENCODE");
        return value != nullptr && std::strcmp(value, "1") == 0;
#endif
    };
    const bool trace_encode_checkpoints =
        capture_cpu_stages && trace_encode_requested();
    cpu_clock::time_point cpu_preflight_end{};
    cpu_clock::time_point cpu_resource_end{};
    std::uint64_t counting_before_encode = 0U;
    cpu_clock::time_point cpu_prepare_end{};
    cpu_clock::time_point cpu_bundle_end{};
    cpu_clock::time_point cpu_encode_end{};
    cpu_clock::time_point cpu_flush_end{};
    const auto stage_nanoseconds = [](cpu_clock::time_point begin,
                                      cpu_clock::time_point end) noexcept {
        return static_cast<std::uint64_t>(
            std::chrono::duration_cast<std::chrono::nanoseconds>(
                end - begin).count());
    };
    const auto trace_encode_checkpoint = [&](const char* phase,
                                             cpu_clock::time_point begin,
                                             cpu_clock::time_point end,
                                             std::uint32_t command_count,
                                             bool bundle_hit,
                                             std::size_t span_count) noexcept {
        if (!trace_encode_checkpoints) {
            return;
        }
        const double phase_ms =
            std::chrono::duration<double, std::milli>(end - begin).count();
        const double elapsed_ms =
            std::chrono::duration<double, std::milli>(end - cpu_start).count();
        std::fprintf(
            stderr,
            "ProGPU native semantic encode checkpoint: scene=%llu, "
            "generation=%llu, phase=%s, commands=%u, bundleHit=%u, "
            "spans=%zu, phaseMs=%.3f, elapsedMs=%.3f\n",
            static_cast<unsigned long long>(frame->scene_id),
            static_cast<unsigned long long>(frame->generation),
            phase,
            command_count,
            bundle_hit ? 1U : 0U,
            span_count,
            phase_ms,
            elapsed_ms);
        std::fflush(stderr);
    };

    const auto* bytes = engine->active_scene_data();
    const auto& header = engine->semantic_scene_header;
    const auto read_command = [&](std::uint32_t index) noexcept {
        progpu_native_scene_command command{};
        std::memcpy(
            &command,
            bytes + header.command_offset +
                static_cast<std::size_t>(index) * header.command_stride,
            sizeof(command));
        return command;
    };
    const auto read_resource = [&](std::uint32_t index) noexcept {
        progpu_native_scene_resource resource{};
        std::memcpy(
            &resource,
            bytes + header.resource_offset +
                static_cast<std::size_t>(index) * header.resource_stride,
            sizeof(resource));
        return resource;
    };
    const auto is_axis_clip = [&](const progpu_native_scene_layer& layer) noexcept {
        if ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_BOUNDS) == 0U ||
            layer.opacity != 1.0F || layer.blend_mode != PROGPU_NATIVE_BLEND_SRC_OVER ||
            (layer.flags & ~(PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
                PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND)) != 0U ||
            layer.effect_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX ||
            layer.mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX) return false;
        const auto resource = read_resource(layer.mask_resource_index);
        if (resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK ||
            resource.payload_size != sizeof(progpu_native_scene_layer_mask)) return false;
        progpu_native_scene_layer_mask mask{};
        std::memcpy(&mask, bytes + resource.payload_offset, sizeof(mask));
        return mask.kind == PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE &&
            mask.flags == PROGPU_NATIVE_SCENE_LAYER_MASK_AXIS_CLIP_AREA;
    };
    const auto is_byte_axis_clip = [&](const progpu_native_scene_layer& layer) noexcept {
        return (engine->target_format == WGPUTextureFormat_RGBA8Unorm ||
            engine->target_format == WGPUTextureFormat_BGRA8Unorm) && is_axis_clip(layer);
    };
    const auto replaces_axis_clip_background = [&](const progpu_native_scene_layer& layer) noexcept {
        return (layer.flags & PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND) != 0U &&
            is_axis_clip(layer);
    };
    const auto revision32 = [](std::uint64_t value) noexcept {
        std::uint32_t result = static_cast<std::uint32_t>(
            value ^ (value >> 32U));
        return result == 0U ? 1U : result;
    };
    const auto span_is_multiple = [](std::uint32_t size,
                                     std::size_t stride) noexcept {
        return stride != 0U && size != 0U && size % stride == 0U;
    };
    const auto try_get_path_resource_counts = [&](
        const progpu_native_scene_resource& resource,
        std::uint64_t& path_count,
        std::uint64_t& segment_count,
        std::uint64_t& boolean_node_count) noexcept {
        path_count = 0U;
        segment_count = 0U;
        boolean_node_count = 0U;
        if (!span_is_multiple(
                resource.payload_size,
                sizeof(progpu_native_scene_path_fill))) {
            return false;
        }
        path_count = resource.payload_size /
            sizeof(progpu_native_scene_path_fill);
        for (std::uint64_t index = 0U; index < path_count; ++index) {
            progpu_native_scene_path_fill path{};
            std::memcpy(
                &path,
                bytes + resource.payload_offset +
                    index * sizeof(path),
                sizeof(path));
            if (path.segment_offset > segment_count ||
                (path.boolean_node_count != 0U &&
                    path.boolean_node_offset != boolean_node_count) ||
                path.segment_count >
                    std::numeric_limits<std::uint64_t>::max() -
                        path.segment_offset ||
                path.boolean_node_count >
                    std::numeric_limits<std::uint64_t>::max() -
                        boolean_node_count) {
                return false;
            }
            segment_count = std::max(
                segment_count,
                path.segment_offset + path.segment_count);
            boolean_node_count += path.boolean_node_count;
        }
        if (segment_count >
                std::numeric_limits<std::uint64_t>::max() /
                    sizeof(progpu_native_path_segment) ||
            boolean_node_count >
                (std::numeric_limits<std::uint64_t>::max() -
                    segment_count * sizeof(progpu_native_path_segment)) /
                    sizeof(progpu_native_scene_path_boolean_node)) {
            return false;
        }
        const std::uint64_t required_auxiliary =
            segment_count * sizeof(progpu_native_path_segment) +
            boolean_node_count *
                sizeof(progpu_native_scene_path_boolean_node);
        return required_auxiliary == resource.auxiliary_size;
    };

    auto& semantic_brush_page = compiled.brush_cache;
    if (!semantic_brush_page.cache_valid ||
        semantic_brush_page.scene_hash != compiled.hashes.brush) {
        if (!compile_brush_page(
                bytes,
                header,
                compiled.hashes.brush,
                semantic_brush_page)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The semantic retained-brush page could not be compiled.");
        }
    }
    auto& semantic_text_style_page = compiled.text_style_cache;
    if (!semantic_text_style_page.cache_valid ||
        semantic_text_style_page.scene_hash !=
            compiled.hashes.text_style) {
        if (!compile_text_style_page(
                bytes,
                header,
                compiled.hashes.text_style,
                semantic_text_style_page)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The semantic retained text-style page could not be compiled.");
        }
    }
    const auto resolve_brush = [&](
        std::uint32_t command_index,
        const progpu_native_scene_command& command,
        std::uint32_t record_index,
        std::uint32_t& packed_index,
        const progpu_native_scene_brush*& brush) noexcept {
        packed_index = 0U;
        brush = nullptr;
        if (command.payload_size == 0U) {
            return true;
        }
        if (!try_get_draw_brush_index(
                semantic_brush_page,
                command_index,
                record_index,
                packed_index)) {
            return false;
        }
        brush = try_get_packed_brush(semantic_brush_page, packed_index);
        return brush != nullptr;
    };
    const auto apply_analytic_material = [](
        progpu_native_analytic_primitive& primitive,
        const progpu_native_scene_brush& brush) noexcept {
        if (brush.type == PROGPU_NATIVE_SCENE_BRUSH_SOLID) {
            primitive.color = brush.colors[0];
        } else {
            primitive.color = {
                primitive.x + primitive.width * 0.5F,
                primitive.y + primitive.height * 0.5F,
                0.0F,
                1.0F};
        }
    };
    const auto apply_path_material = [](
        auto& path,
        const progpu_native_scene_brush& brush) noexcept {
        if (brush.type == PROGPU_NATIVE_SCENE_BRUSH_SOLID) {
            path.color = brush.colors[0];
        }
    };
    const auto apply_geometry_material = [](
        progpu_native_geometry_primitive& primitive,
        const progpu_native_scene_brush& brush) noexcept {
        if (brush.type == PROGPU_NATIVE_SCENE_BRUSH_SOLID) {
            primitive.color = brush.colors[0];
        }
    };

    // Groups that read nothing of their surroundings are drawn before the root pass.
    auto& group_plan = compiled.group_plan;
    group_plan.reset();
    if ((engine->engine_flags & PROGPU_NATIVE_ENGINE_GROUPS_BEFORE_ROOT_PASS) != 0U &&
        (engine->engine_flags & PROGPU_NATIVE_ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING) == 0U &&
        !mapped_presentation) {
        try {
            semantic::build_group_page_plan(bytes, header, frame->width, frame->height, presentation, group_plan);
        } catch (const std::bad_alloc&) {
            group_plan.reset();
        }
    }
    apply_group_plan_hash(engine, group_plan.hash);
    const std::uint64_t group_page_bytes = static_cast<std::uint64_t>(group_plan.page_count) *
        frame->width * frame->height * 4U;
    std::uint32_t budget_layer_ordinal = 0U;

    semantic_layer_budget layer_budget{};
    semantic::cache_budget cache_budget{};
    std::array<std::uint64_t, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> active_cache_owners{};
    std::uint32_t cache_scope_depth = 0U;
    semantic_layer_target_cursor layer_budget_cursor(
        bytes,
        frame->width,
        frame->height,
        presentation);
    bool semantic_has_materialized_layers = false;
    bool semantic_has_target_clears = false;
    bool semantic_has_layer_masks = false;
    std::uint32_t semantic_layer_mask_kind =
        PROGPU_NATIVE_GROUP_MASK_NONE;
    bool semantic_has_layer_effects = false;
    bool semantic_has_builtin_effects = false;
    bool semantic_has_drop_shadows = false;
    std::uint32_t semantic_materialized_layer_count = 0U;
    std::uint32_t semantic_perspective_layer_count = 0U;
    std::uint32_t semantic_backdrop_layer_count = 0U;
    std::uint32_t semantic_root_backdrop_layer_count = 0U;
    std::uint32_t semantic_effected_backdrop_layer_count = 0U;
    std::uint32_t semantic_advanced_layer_count = 0U;
    std::uint32_t semantic_root_advanced_layer_count = 0U;
    bool semantic_needs_layer_coverage = false;
    std::uint32_t semantic_advanced_source_width = 0U;
    std::uint32_t semantic_advanced_source_height = 0U;
    std::uint32_t semantic_advanced_target_width = 0U;
    std::uint32_t semantic_advanced_target_height = 0U;
    std::uint32_t semantic_effect_node_count = 0U;
    std::uint32_t semantic_effect_pass_count = 0U;
    std::uint32_t semantic_shader_effect_count = 0U;
    std::uint32_t semantic_shader_sample_count = 0U;
    std::uint64_t semantic_shader_sampler_bytes = 0U;
    std::uint32_t semantic_effect_chain_revision = 0U;
    std::uint64_t semantic_layer_coverage_texture_bytes = 0U;
    for (std::uint32_t index = 0U; index < header.command_count; ++index) {
        const auto command = read_command(index);
        if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER &&
            command.kind != PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER) {
            continue;
        }
        const bool parent_is_root = layer_budget_cursor.materialized_depth() == 0U;
        const auto parent_target_extent = layer_budget_cursor.current();
        const auto target_extent = layer_budget_cursor.advance(command);
        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER) {
            auto layer = semantic_default_layer();
            if (command.payload_size != 0U) {
                std::memcpy(
                    &layer,
                    bytes + command.payload_offset,
                    sizeof(layer));
            }
            const bool materialized =
                progpu::native::scene::layer_requires_materialization(layer);
            progpu_native_scene_shader_sample_frame physical_sample_frame{};
            const bool final_sample_layer = shader_effect::layer_output_frame(bytes, layer, physical_sample_frame);
            // Direct root attachments may carry the source's independent DPI
            // axes for this explicit physical-area clip family. Picture child
            // engines and arbitrary viewport/mask mappings retain their gates.
            const bool source_axis_clip = !engine->borrows_shared_vector_pipeline &&
                presentation.viewport_x == 0U && presentation.viewport_y == 0U &&
                presentation.viewport_width == frame->width && presentation.viewport_height == frame->height &&
                is_byte_axis_clip(layer);
            if (mapped_presentation && materialized &&
                !final_sample_layer && !source_axis_clip && !semantic::supports_mapped_semantic_layer(layer)) {
                return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                    "Mapped semantic layers require transient SRC or SRC_OVER composition without cache, backdrop, effects or layer masks.");
            }
            const bool cached =
                (layer.flags &
                    PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT) != 0U;
            if (cache_scope_depth == active_cache_owners.size() ||
                (cached && std::find(active_cache_owners.begin(),
                    active_cache_owners.begin() + cache_scope_depth, layer.composite_revision) !=
                        active_cache_owners.begin() + cache_scope_depth)) {
                return engine->fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                    "A semantic cache owner recursively references its active page.");
            }
            active_cache_owners[cache_scope_depth++] = cached ? layer.composite_revision : 0U;
            semantic_has_materialized_layers |= materialized;
            if (layer.mask_resource_index !=
                    PROGPU_NATIVE_SCENE_NO_INDEX) {
                semantic_has_layer_masks = true;
                const auto mask_resource = read_resource(
                    layer.mask_resource_index);
                std::uint32_t mask_kind = 0U;
                std::memcpy(
                    &mask_kind,
                    bytes + mask_resource.payload_offset +
                        sizeof(std::uint32_t),
                    sizeof(mask_kind));
                if (mask_kind ==
                    PROGPU_NATIVE_SCENE_LAYER_MASK_ANALYTIC_CHAIN) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_UNSUPPORTED,
                        "Nested analytic masks are currently supported for per-draw state, not isolated layer composites.");
                }
                semantic_layer_mask_kind = mask_kind ==
                        PROGPU_NATIVE_SCENE_LAYER_MASK_COVERAGE_BITMAP ||
                        mask_kind ==
                            PROGPU_NATIVE_SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN ||
                        mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH ||
                        mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_GEOMETRY ||
                        mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE ||
                        mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_COMPOSITE
                    ? PROGPU_NATIVE_GROUP_MASK_TEXTURE
                    : PROGPU_NATIVE_GROUP_MASK_ROUNDED_RECTANGLE;
                if (mask_kind ==
                        PROGPU_NATIVE_SCENE_LAYER_MASK_COVERAGE_BITMAP ||
                    mask_kind ==
                        PROGPU_NATIVE_SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN ||
                    mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH ||
                    mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_GEOMETRY ||
                    mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE ||
                    mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_COMPOSITE) {
                    std::uint64_t texture_multiplier = 1U;
                    if (mask_kind ==
                        PROGPU_NATIVE_SCENE_LAYER_MASK_COMPOSITE) {
                        progpu_native_scene_layer_composite_mask composite{};
                        std::memcpy(
                            &composite,
                            bytes + mask_resource.payload_offset,
                            std::min<std::size_t>(
                                sizeof(composite),
                                mask_resource.payload_size));
                        texture_multiplier =
                            static_cast<std::uint64_t>(
                                composite.component_count) + 2U +
                            static_cast<std::uint64_t>(
                                composite.picture_mask_count) * 4U;
                    } else if (mask_kind ==
                        PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE) {
                        texture_multiplier = 5U;
                    }
                    const std::uint64_t mask_texture_bytes = mask_kind ==
                            PROGPU_NATIVE_SCENE_LAYER_MASK_COVERAGE_BITMAP
                        ? mask_resource.auxiliary_size
                        : static_cast<std::uint64_t>(
                            parent_target_extent.width) *
                            parent_target_extent.height * texture_multiplier;
                    if (mask_texture_bytes >
                            PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES -
                                semantic_layer_coverage_texture_bytes) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                            "The semantic coverage-mask textures exceed their bounded aggregate budget.");
                    }
                    semantic_layer_coverage_texture_bytes +=
                        mask_texture_bytes;
                }
            }
            const bool effected = layer.effect_resource_index !=
                PROGPU_NATIVE_SCENE_NO_INDEX;
            if (cached && !cache_budget.add(
                    layer.composite_revision,
                    target_extent,
                    effected,
                    (layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_SHARED) != 0U,
                    layer.content_revision)) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                    "A semantic retained cache owner conflicts or the bounded cache-page pool is exceeded.");
            }
            semantic_has_layer_effects |= effected;
            if (effected) {
                const auto effect_resource = read_resource(
                    layer.effect_resource_index);
                if (effect_resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT) {
                    progpu_native_scene_shader_effect shader{};
                    progpu_native_scene_shader_capture_frame capture_frame{};
                    progpu_native_scene_shader_sample_frame sample_frame{};
                    progpu_native_scene_shader_affine_frame affine_frame{};
                    std::uint32_t input_picture = PROGPU_NATIVE_SCENE_NO_INDEX;
                    std::uint32_t sampler_picture = PROGPU_NATIVE_SCENE_NO_INDEX;
                    std::uint32_t derivative_register = PROGPU_NATIVE_SCENE_NO_INDEX;
                    if (!shader_effect::read_resource(
                            std::span(bytes + effect_resource.payload_offset, effect_resource.payload_size),
                            std::span(bytes + effect_resource.auxiliary_offset, effect_resource.auxiliary_size),
                            shader, sampler_picture, derivative_register, capture_frame, input_picture, sample_frame, affine_frame))
                        return engine->fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                            "A retained WPF shader descriptor is invalid.");
                    // Old versions keep their exact integral-domain gate. V4
                    // independently proves original local allocation and final
                    // integer placement, never a cropped input or UV repair.
                    const auto source_presentation = layer_budget_cursor.current_presentation();
                    const double left = static_cast<double>(layer.bounds.x) * source_presentation.dpi_scale_x + source_presentation.viewport_x;
                    const double top = static_cast<double>(layer.bounds.y) * source_presentation.dpi_scale_y + source_presentation.viewport_y;
                    const double width = static_cast<double>(layer.bounds.width) * source_presentation.dpi_scale_x;
                    const double height = static_cast<double>(layer.bounds.height) * source_presentation.dpi_scale_y;
                    bool complete_frame = left == target_extent.x && top == target_extent.y &&
                        width == target_extent.width && height == target_extent.height;
                    if (capture_frame.capture_width != 0U) {
                        const auto& f = capture_frame;
                        const auto mapped_edge = [](float value, float scale, float offset) {
                            return shader_effect::source_sum(shader_effect::source_product(value, scale), offset);
                        };
                        const double expected_left = mapped_edge(f.local_left, f.source_scale_x, f.source_offset_x);
                        const double expected_top = mapped_edge(f.local_top, f.source_scale_y, f.source_offset_y);
                        const double expected_right = mapped_edge(f.local_right, f.source_scale_x, f.source_offset_x);
                        const double expected_bottom = mapped_edge(f.local_bottom, f.source_scale_y, f.source_offset_y);
                        complete_frame = f.source_dpi_x == source_presentation.dpi_scale_x &&
                            f.source_dpi_y == source_presentation.dpi_scale_y &&
                            left == expected_left + source_presentation.viewport_x &&
                            top == expected_top + source_presentation.viewport_y &&
                            width == expected_right - expected_left && height == expected_bottom - expected_top &&
                            static_cast<std::int64_t>(f.final_x) + source_presentation.viewport_x == static_cast<std::int64_t>(target_extent.x) &&
                            static_cast<std::int64_t>(f.final_y) + source_presentation.viewport_y == static_cast<std::int64_t>(target_extent.y) &&
                            f.capture_width == target_extent.width && f.capture_height == target_extent.height &&
                            layer.mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                            (layer.flags & PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE) != 0U &&
                            std::none_of(active_cache_owners.begin(), active_cache_owners.begin() + cache_scope_depth,
                                [](std::uint64_t owner) { return owner != 0U; });
                        if ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE) != 0U) {
                            progpu_native_scene_state final_state{};
                            const auto final_state_resource = read_resource(layer.reserved0);
                            std::memcpy(&final_state, bytes + final_state_resource.payload_offset, sizeof(final_state));
                            const auto& m = final_state.transform;
                            const auto coverage = shader_effect::output_coverage(f);
                            const auto& clip = final_state.clip_rect;
                            const auto integral_edge = [](float edge, double dpi) {
                                const double physical = static_cast<double>(edge) * dpi;
                                return std::isfinite(physical) && physical == std::floor(physical);
                            };
                            complete_frame = complete_frame &&
                                final_state.flags == PROGPU_NATIVE_SCENE_STATE_CLIP_RECT &&
                                m.m11 == 1.0F && m.m12 == 0.0F && m.m21 == 0.0F && m.m22 == 1.0F &&
                                m.m31 == 0.0F && m.m32 == 0.0F && final_state.opacity == 1.0F &&
                                static_cast<double>(clip.x) * f.source_dpi_x >= coverage.left &&
                                static_cast<double>(clip.y) * f.source_dpi_y >= coverage.top &&
                                static_cast<double>(clip.x + clip.width) * f.source_dpi_x <= coverage.right &&
                                static_cast<double>(clip.y + clip.height) * f.source_dpi_y <= coverage.bottom &&
                                integral_edge(clip.x, f.source_dpi_x) && integral_edge(clip.y, f.source_dpi_y) &&
                                integral_edge(clip.x + clip.width, f.source_dpi_x) &&
                                integral_edge(clip.y + clip.height, f.source_dpi_y);
                        }
                    }
                    if (input_picture != PROGPU_NATIVE_SCENE_NO_INDEX) {
                        // V5 has an independent complete input picture. Its
                        // output may intersect the target without changing UVs.
                        // Physical clip transport avoids logical-DPI round trips.
                        bool source_vector_mask = layer.mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX;
                        if (!source_vector_mask) {
                            const auto mask_resource = read_resource(layer.mask_resource_index);
                            semantic::semantic_layer_mask parsed{};
                            std::uint32_t mask_error = mask_resource.payload_offset;
                            source_vector_mask = semantic::validate_layer_mask_resource(bytes, mask_resource, mask_error, &parsed) &&
                                parsed.kind == PROGPU_NATIVE_SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN && parsed.vector.opacity == 1.0F;
                        }
                        complete_frame = static_cast<float>(sample_frame.source_dpi_x) == source_presentation.dpi_scale_x &&
                            static_cast<float>(sample_frame.source_dpi_y) == source_presentation.dpi_scale_y &&
                            source_vector_mask &&
                            (layer.flags & PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE) == 0U &&
                            layer.blend_mode == PROGPU_NATIVE_BLEND_SRC_OVER && layer.opacity == 1.0F &&
                            index + 1U < header.command_count &&
                            read_command(index + 1U).kind == PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER &&
                            std::none_of(active_cache_owners.begin(), active_cache_owners.begin() + cache_scope_depth,
                                [](std::uint64_t owner) { return owner != 0U; });
                    }
                    if ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_BOUNDS) == 0U ||
                        (layer.flags & (PROGPU_NATIVE_SCENE_LAYER_BACKDROP | PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT)) != 0U ||
                        !complete_frame ||
                        width <= 0.0 || height <= 0.0 ||
                        semantic_effect_node_count == semantic_max_effect_passes ||
                        semantic_effect_pass_count == semantic_max_effect_passes)
                        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                            "WPF bytecode effects require a complete proven physical capture and integral final placement.");
                    ++semantic_effect_node_count;
                    ++semantic_effect_pass_count;
                    ++semantic_shader_effect_count;
                    semantic_shader_sample_count += input_picture != PROGPU_NATIVE_SCENE_NO_INDEX ? 1U : 0U;
                    const std::array dependencies{input_picture, sampler_picture};
                    for (std::size_t dependency_index = 0U; dependency_index < dependencies.size(); ++dependency_index) {
                        const auto dependency = dependencies[dependency_index];
                        if (dependency == PROGPU_NATIVE_SCENE_NO_INDEX ||
                            (dependency_index == 1U && dependency == input_picture)) continue;
                        const auto sampler = read_resource(dependency);
                        progpu_native_scene_picture_image picture{};
                        progpu_native_scene_presentation sampler_presentation{};
                        if (!semantic::read_semantic_picture_image(bytes + sampler.payload_offset,
                                sampler.payload_size, picture, sampler_presentation) ||
                            // The implicit input retains the exact source frame.
                            // An explicitly owned sampler has its own complete
                            // physical extent (including a raw cache or absent
                            // 1x1 texture), independent of receiving dimensions.
                            (dependency_index == 0U &&
                                (picture.width != sample_frame.capture_width ||
                                    picture.height != sample_frame.capture_height)) ||
                            sampler_presentation.dpi_scale_x != 1.0F || sampler_presentation.dpi_scale_y != 1.0F)
                            return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                                "A WPF shader picture must retain its implicit-input extent and normalized physical presentation.");
                        const std::uint64_t cost = static_cast<std::uint64_t>(picture.width) * picture.height * 4U;
                        if (cost > semantic_max_total_compiled_bytes ||
                            semantic_shader_sampler_bytes > semantic_max_total_compiled_bytes - cost)
                            return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                                "WPF shader sampler captures exceed the scene budget.");
                        semantic_shader_sampler_bytes += cost;
                    }
                    semantic_effect_chain_revision = shader.revision;
                } else {
                semantic_has_builtin_effects = true;
                progpu_native_scene_effect_chain chain{};
                std::memcpy(
                    &chain,
                    bytes + effect_resource.payload_offset,
                    sizeof(chain));
                if (chain.effect_count >
                    PROGPU_NATIVE_MAX_GROUP_EFFECTS ||
                    semantic_effect_node_count >
                        semantic_max_effect_passes - chain.effect_count) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "The semantic effect-chain node count exceeds its bounded compilation budget.");
                }
                semantic_effect_node_count += chain.effect_count;
                semantic_effect_chain_revision = chain.revision;
                for (std::uint32_t effect_index = 0U;
                     effect_index < chain.effect_count;
                     ++effect_index) {
                    progpu_native_group_effect effect{};
                    std::memcpy(
                        &effect,
                        bytes + effect_resource.auxiliary_offset +
                            static_cast<std::size_t>(effect_index) *
                                sizeof(effect),
                        sizeof(effect));
                    const bool drop_shadow = effect.kind ==
                        PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW;
                    const std::uint32_t passes = drop_shadow ? 3U : 2U;
                    if (semantic_effect_pass_count >
                        semantic_max_effect_passes - passes) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                            "The semantic effect-chain pass count exceeds its bounded compilation budget.");
                    }
                    semantic_effect_pass_count += passes;
                    semantic_has_drop_shadows |= drop_shadow;
                    progpu_native_group_effect physical_effect{};
                    if (!semantic::try_resolve_semantic_effect(effect, presentation, physical_effect)) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                            "A semantic effect exceeds the finite physical kernel contract.");
                    }
                }
                }
            }
            if (materialized && semantic_materialized_layer_count ==
                    semantic_max_draw_passes) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                    "The semantic isolated-layer pass count exceeds its bounded compilation budget.");
            }
            semantic_materialized_layer_count += materialized ? 1U : 0U;
            if ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE) != 0U) {
                ++semantic_perspective_layer_count;
            }
            semantic_needs_layer_coverage |=
                replaces_axis_clip_background(layer) ||
                is_byte_axis_clip(layer);
            const bool backdrop = materialized &&
                (layer.flags & (PROGPU_NATIVE_SCENE_LAYER_BACKDROP |
                    PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND)) != 0U;
            semantic_backdrop_layer_count += backdrop ? 1U : 0U;
            semantic_root_backdrop_layer_count += (backdrop && parent_is_root) ? 1U : 0U;
            semantic_effected_backdrop_layer_count +=
                backdrop && (effected || (layer.flags & PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA) != 0U) ? 1U : 0U;
            if (materialized &&
                (is_advanced_group_blend(layer.blend_mode) ||
                    replaces_axis_clip_background(layer) ||
                    is_byte_axis_clip(layer))) {
                ++semantic_advanced_layer_count;
                if (parent_is_root) {
                    ++semantic_root_advanced_layer_count;
                }
                semantic_advanced_source_width = std::max(
                    semantic_advanced_source_width,
                    target_extent.width);
                semantic_advanced_source_height = std::max(
                    semantic_advanced_source_height,
                    target_extent.height);
                semantic_advanced_target_width = std::max(
                    semantic_advanced_target_width,
                    parent_target_extent.width);
                semantic_advanced_target_height = std::max(
                    semantic_advanced_target_height,
                    parent_target_extent.height);
            }
            const bool on_group_page = materialized && group_plan.page_of(budget_layer_ordinal) != 0U;
            budget_layer_ordinal += materialized ? 1U : 0U;
            if (!layer_budget.push(
                    final_sample_layer ? semantic_scissor{0U, 0U, 1U, 1U, true} : target_extent,
                    materialized && !cached && !on_group_page,
                    effected && !cached && !final_sample_layer)) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                    "The semantic isolated-layer stack exceeds its bounded depth or aggregate pixel budget.");
            }
        } else if (command.kind ==
            PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER) {
            --cache_scope_depth;
            layer_budget.pop();
        }
    }

    std::array<bool, semantic::max_cached_layers> retained_cache_slots{};
    for (std::uint32_t cache_index = 0U;
         cache_index < cache_budget.count;
         ++cache_index) {
        const std::uint64_t identity = cache_budget.identities[cache_index];
        std::uint32_t retained_index = semantic::max_cached_layers;
        for (std::uint32_t index = 0U;
             index < semantic::max_cached_layers;
             ++index) {
            if (engine->semantic_cached_layer_identities[index] == identity) {
                retained_index = index;
                break;
            }
        }
        if (retained_index == semantic::max_cached_layers) {
            for (std::uint32_t index = 0U;
                 index < semantic::max_cached_layers;
                 ++index) {
                if (!retained_cache_slots[index] &&
                    std::find(
                        cache_budget.identities.begin(),
                        cache_budget.identities.begin() +
                            cache_budget.count,
                        engine->semantic_cached_layer_identities[index]) ==
                        cache_budget.identities.begin() +
                            cache_budget.count) {
                    retained_index = index;
                    break;
                }
            }
        }
        if (retained_index == semantic::max_cached_layers) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "A semantic retained cache page could not obtain a stable GPU slot.");
        }
        auto& slot = engine->semantic_layer_slots[
            semantic::cached_layer_slot_base + retained_index];
        if (engine->semantic_cached_layer_identities[retained_index] !=
            identity) {
            engine->semantic_cached_layer_identities[retained_index] =
                identity;
            slot.effect_output_cache = {};
        }
        retained_cache_slots[retained_index] = true;
        cache_budget.slots[cache_index] =
            semantic::cached_layer_slot_base + retained_index;
    }
    for (std::uint32_t index = 0U;
         index < semantic::max_cached_layers;
         ++index) {
        if (!retained_cache_slots[index]) {
            engine->semantic_cached_layer_identities[index] = 0U;
            engine->semantic_layer_slots[
                semantic::cached_layer_slot_base + index]
                .effect_output_cache = {};
        }
    }

    /* Preflight every typed payload before the first target submission. */
    std::uint32_t semantic_draw_count = 0U;
    std::uint32_t semantic_analytic_draw_count = 0U;
    std::uint32_t semantic_path_draw_count = 0U;
    std::uint32_t semantic_glyph_draw_count = 0U;
    std::uint32_t semantic_image_draw_count = 0U;
    std::uint64_t semantic_image_vertex_count = 0U;
    std::uint32_t semantic_3d_draw_count = 0U;
    std::uint64_t semantic_analytic_vertex_bytes = 0U;
    std::uint64_t semantic_analytic_index_bytes = 0U;
    std::uint64_t semantic_path_count = 0U;
    std::uint64_t semantic_path_segment_count = 0U;
    std::uint64_t semantic_path_boolean_node_count = 0U;
    std::uint64_t semantic_glyph_outline_count = 0U;
    std::uint64_t semantic_glyph_segment_count = 0U;
    std::uint64_t semantic_glyph_count = 0U;
    std::uint64_t semantic_color_glyph_bitmap_count = 0U;
    std::uint64_t semantic_color_glyph_pixel_bytes = 0U;
    bool semantic_has_styled_glyphs = false;
    bool semantic_has_binary_glyphs = false;
    bool semantic_has_vector_glyphs = false;
    std::uint64_t semantic_glyph_coverage_bytes = 0U;
    std::uint32_t semantic_glyph_paint_count = 0U;
    bool semantic_has_image_color_matrices = false;
    bool semantic_has_state_masks = false;
    bool semantic_has_vector_mask_chains = false;
    bool semantic_has_text_mask_chains = false;
    bool semantic_has_image_mask_chains = false;
    bool semantic_has_masked_glyphs = false;
    bool semantic_has_masked_images = false;
    const bool can_use_fast_instanced =
        !engine->semantic_compile_only &&
        !compiled.late_translation &&
        !mapped_presentation &&
        &compiled == &engine->compiled_root &&
        engine->target_format != WGPUTextureFormat_R8Unorm;
    const auto stroke_qualifies_for_fast_instanced =
        [&](const progpu_native_scene_stroke& stroke,
            const progpu_native_scene_brush* brush) noexcept -> bool {
        if (!can_use_fast_instanced ||
            stroke.kind != PROGPU_NATIVE_SCENE_STROKE_POLYLINE ||
            stroke.dash_interval_count != 0U ||
            (stroke.flags & (PROGPU_NATIVE_POLYLINE_FLAG_HAIRLINE |
                PROGPU_NATIVE_POLYLINE_FLAG_FIXED_DEVICE_STROKE)) != 0U ||
            (brush != nullptr && brush->type != PROGPU_NATIVE_SCENE_BRUSH_SOLID)) {
            return false;
        }
        if (progpu::native::requires_affine_stroke_geometry(stroke.transform)) {
            return false;
        }
        float max_scale = 0.0F;
        float min_scale = 0.0F;
        if (!progpu::native::try_get_stroke_scales(
                stroke.transform, max_scale, min_scale)) {
            return false;
        }
        const float effective_alpha = brush != nullptr
            ? stroke.color.a * brush->opacity
            : stroke.color.a;
        const bool closed = (stroke.flags & PROGPU_NATIVE_POLYLINE_FLAG_CLOSED) != 0U;
        if (!closed && stroke.point_count == 2U) {
            return true;
        }
        return effective_alpha >= 0.999F &&
            stroke.stroke_thickness * max_scale <= 4.5F;
    };
    semantic_compilation_budget compilation_budget{};
    semantic_state_cursor preflight_state_cursor(
        bytes, header, presentation.dpi_scale_x, presentation.dpi_scale_y);
    semantic_layer_target_cursor preflight_target_cursor(
        bytes,
        frame->width,
        frame->height,
        presentation);
    preflight_target_cursor.use_group_pages(&group_plan);
    const bool band_cull_active =
        damage_requested &&
        trusted_stream &&
        !compiled.late_translation &&
        semantic_effect_node_count == 0U &&
        semantic_backdrop_layer_count == 0U &&
        semantic_advanced_layer_count == 0U;
    // When caller pre-culled the band stream (PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED),
    // keep exact hardware band scissors (`band_damage`) while skipping redundant per-command
    // bounding-box rejection tests and full-stream vector under-reservation.
    const bool band_cull_commands = band_cull_active && !band_preculled_requested;
    const semantic_scissor band_damage = band_cull_active
        ? semantic::resolve_semantic_damage_scissor(
            {frame->damage_x, frame->damage_y,
                frame->damage_width, frame->damage_height},
            presentation)
        : semantic_scissor{};
    std::vector<std::uint32_t> active_analytic_cmds;
    std::vector<std::uint32_t> active_path_cmds;
    std::vector<std::uint32_t> active_glyph_cmds;
    std::vector<std::uint32_t> active_image_cmds;
    std::vector<std::uint32_t> active_replay_cmds;
    std::vector<std::uint8_t> semantic_generated_masks_budgeted;
    std::vector<std::uint8_t> semantic_glyph_resources_budgeted;
    std::vector<std::uint8_t> semantic_image_resources_budgeted;
    std::vector<std::uint8_t> semantic_path_resources_validated;
    std::vector<std::uint64_t> semantic_path_resource_geom_hash;
    progpu::native::preflight_path_tile_table semantic_path_tiles_budgeted;
    compiled.glyph_keys.reset();
    try {
        const std::size_t est_active = band_cull_commands
            ? std::min<std::size_t>(header.command_count, (header.command_count / 3U) + 64U)
            : header.command_count;
        active_replay_cmds.reserve(est_active);
        active_analytic_cmds.reserve(est_active / 2U + 32U);
        active_glyph_cmds.reserve(est_active / 2U + 32U);
        semantic_generated_masks_budgeted.resize(header.resource_count, 0U);
        semantic_glyph_resources_budgeted.resize(header.resource_count, 0U);
        semantic_image_resources_budgeted.resize(header.resource_count, 0U);
        semantic_path_resources_validated.resize(header.resource_count, 0U);
        semantic_path_resource_geom_hash.resize(header.resource_count, 0U);
    } catch (const std::bad_alloc&) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The semantic vector-mask budget table could not be allocated.");
    }
    const auto draw_culled_by_band = [&](
        const progpu_native_scene_command& cmd,
        const progpu_native_scene_state& src_state,
        const semantic_scissor& tgt_extent,
        const progpu_native_scene_presentation& tgt_pres) noexcept -> bool {
        if (!band_cull_active) {
            return false;
        }
        if (!band_damage.drawable) {
            return true;
        }
        const float bx0 = static_cast<float>(band_damage.x);
        const float by0 = static_cast<float>(band_damage.y);
        const float bx1 = static_cast<float>(band_damage.x + band_damage.width);
        const float by1 = static_cast<float>(band_damage.y + band_damage.height);
        // Check target_extent (in root physical pixels for materialized layers).
        if (tgt_extent.drawable &&
            (static_cast<float>(tgt_extent.x + tgt_extent.width) <= bx0 ||
             static_cast<float>(tgt_extent.x) >= bx1 ||
             static_cast<float>(tgt_extent.y + tgt_extent.height) <= by0 ||
             static_cast<float>(tgt_extent.y) >= by1)) {
            return true;
        }
        // Check source clip rect in root physical pixels.
        const auto draw_sc = resolve_semantic_target_scissor(
            src_state, tgt_extent, frame->width, frame->height, tgt_pres);
        if (!draw_sc.drawable) {
            return true;
        }
        const float sc_x0 = static_cast<float>(tgt_extent.x + draw_sc.x);
        const float sc_y0 = static_cast<float>(tgt_extent.y + draw_sc.y);
        const float sc_x1 = sc_x0 + static_cast<float>(draw_sc.width);
        const float sc_y1 = sc_y0 + static_cast<float>(draw_sc.height);
        if (sc_x1 <= bx0 || sc_x0 >= bx1 || sc_y1 <= by0 || sc_y0 >= by1) {
            return true;
        }
        // Check command bounds with a generous 8px margin (covers strokes & AA fringes).
        // Command bounds are in scene logical coordinates; if a non-identity state transform is
        // present, conservatively union raw and transformed bounds so callers that pass local
        // bounds are never over-culled.
        if (cmd.bounds_width > 0.0F && cmd.bounds_height > 0.0F &&
            std::isfinite(cmd.bounds_x) && std::isfinite(cmd.bounds_y) &&
            std::isfinite(cmd.bounds_width) && std::isfinite(cmd.bounds_height)) {
            const float lx0 = cmd.bounds_x;
            const float ly0 = cmd.bounds_y;
            const float lx1 = lx0 + cmd.bounds_width;
            const float ly1 = ly0 + cmd.bounds_height;
            float min_x = lx0;
            float max_x = lx1;
            float min_y = ly0;
            float max_y = ly1;
            const auto& t = src_state.transform;
            const bool identity_xform =
                t.m11 == 1.0F && t.m12 == 0.0F &&
                t.m21 == 0.0F && t.m22 == 1.0F &&
                t.m31 == 0.0F && t.m32 == 0.0F;
            if (!identity_xform) {
                const float cx[4] = {
                    lx0 * t.m11 + ly0 * t.m21 + t.m31,
                    lx1 * t.m11 + ly0 * t.m21 + t.m31,
                    lx0 * t.m11 + ly1 * t.m21 + t.m31,
                    lx1 * t.m11 + ly1 * t.m21 + t.m31,
                };
                const float cy[4] = {
                    lx0 * t.m12 + ly0 * t.m22 + t.m32,
                    lx1 * t.m12 + ly0 * t.m22 + t.m32,
                    lx0 * t.m12 + ly1 * t.m22 + t.m32,
                    lx1 * t.m12 + ly1 * t.m22 + t.m32,
                };
                for (int c = 0; c < 4; ++c) {
                    min_x = std::min(min_x, cx[c]);
                    max_x = std::max(max_x, cx[c]);
                    min_y = std::min(min_y, cy[c]);
                    max_y = std::max(max_y, cy[c]);
                }
            }
            constexpr float margin = 8.0F;
            const float px0 = static_cast<float>(tgt_pres.viewport_x) + min_x * tgt_pres.dpi_scale_x - margin;
            const float py0 = static_cast<float>(tgt_pres.viewport_y) + min_y * tgt_pres.dpi_scale_y - margin;
            const float px1 = static_cast<float>(tgt_pres.viewport_x) + max_x * tgt_pres.dpi_scale_x + margin;
            const float py1 = static_cast<float>(tgt_pres.viewport_y) + max_y * tgt_pres.dpi_scale_y + margin;
            if (px1 <= bx0 || px0 >= bx1 || py1 <= by0 || py0 >= by1) {
                return true;
            }
        }
        return false;
    };
    const bool fast_band_bounds_cull =
        band_cull_commands &&
        !semantic_has_materialized_layers &&
        !mapped_presentation &&
        presentation.dpi_scale_x == 1.0F &&
        presentation.dpi_scale_y == 1.0F;
    const float fast_bx0 = static_cast<float>(band_damage.x);
    const float fast_by0 = static_cast<float>(band_damage.y);
    const float fast_bx1 = static_cast<float>(band_damage.x + band_damage.width);
    const float fast_by1 = static_cast<float>(band_damage.y + band_damage.height);
    for (std::uint32_t index = 0U; index < header.command_count; ++index) {
        const auto command = read_command(index);
        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_SAVE ||
            command.kind == PROGPU_NATIVE_SCENE_COMMAND_RESTORE) {
            (void)preflight_target_cursor.advance(command);
            (void)preflight_state_cursor.advance(command);
            active_analytic_cmds.push_back(index);
            active_path_cmds.push_back(index);
            active_glyph_cmds.push_back(index);
            active_image_cmds.push_back(index);
            active_replay_cmds.push_back(index);
            continue;
        }
        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER ||
            command.kind == PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER) {
            (void)preflight_target_cursor.advance(command);
            (void)preflight_state_cursor.advance(command);
            active_analytic_cmds.push_back(index);
            active_path_cmds.push_back(index);
            active_glyph_cmds.push_back(index);
            active_image_cmds.push_back(index);
            active_replay_cmds.push_back(index);
            continue;
        }
        if (fast_band_bounds_cull &&
            command.kind >= PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC &&
            command.kind <= PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH &&
            command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH &&
            command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH &&
            command.state_index != PROGPU_NATIVE_SCENE_NO_INDEX) {
            if (!band_damage.drawable) {
                continue;
            }
            if (command.bounds_width > 0.0F && command.bounds_height > 0.0F) {
                constexpr float margin = 8.0F;
                if (command.bounds_y + command.bounds_height + margin <= fast_by0 ||
                    command.bounds_y - margin >= fast_by1 ||
                    command.bounds_x + command.bounds_width + margin <= fast_bx0 ||
                    command.bounds_x - margin >= fast_bx1) {
                    continue;
                }
            }
        }
        const auto target_extent = preflight_target_cursor.advance(command);
        const auto source_state = preflight_state_cursor.advance(command);
        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_CLEAR_TARGET) {
            if ((source_state.flags & PROGPU_NATIVE_SCENE_STATE_MASK) != 0U)
                return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                    "Target Clear requires per-draw coverage to be owned by an enclosing layer.");
            semantic_has_target_clears = true;
            ++semantic_draw_count;
            active_replay_cmds.push_back(index);
            continue;
        }
        if (command.kind < PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC ||
            command.kind >
                PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH) {
            continue;
        }
        if (band_cull_commands &&
            command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH &&
            command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH &&
            draw_culled_by_band(command, source_state, target_extent, preflight_target_cursor.current_presentation())) {
            continue;
        }
        const auto state = localize_semantic_state(
            source_state,
            target_extent,
            preflight_target_cursor.current_presentation(),
            frame->dpi_scale);
        const bool per_point_guidelines =
            preflight_state_cursor.has_per_point_guidelines(state);
        if (per_point_guidelines &&
            command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH) {
            char message[192]{};
            std::snprintf(message, sizeof(message),
                "Static multi-guideline deformation is unsupported for command %u (kind %u, resource %u).",
                static_cast<unsigned>(index), static_cast<unsigned>(command.kind),
                static_cast<unsigned>(command.resource_index));
            return engine->fail(
                PROGPU_NATIVE_STATUS_UNSUPPORTED,
                message);
        }
        if ((state.flags & PROGPU_NATIVE_SCENE_STATE_MASK) != 0U) {
            if (command.kind ==
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH ||
                command.kind ==
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_UNSUPPORTED,
                    "Per-draw masks over native retained 3D commands require an isolated layer.");
            }
            const auto mask_resource = read_resource(
                state.mask_resource_index);
            std::uint32_t mask_kind = 0U;
            std::memcpy(
                &mask_kind,
                bytes + mask_resource.payload_offset +
                    sizeof(std::uint32_t),
                sizeof(mask_kind));
            if (mask_kind !=
                    PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE &&
                mask_kind !=
                    PROGPU_NATIVE_SCENE_LAYER_MASK_COVERAGE_BITMAP &&
                mask_kind !=
                    PROGPU_NATIVE_SCENE_LAYER_MASK_ANALYTIC_CHAIN &&
                mask_kind !=
                    PROGPU_NATIVE_SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN &&
                mask_kind != PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH &&
                mask_kind != PROGPU_NATIVE_SCENE_LAYER_MASK_GEOMETRY &&
                mask_kind != PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE &&
                mask_kind != PROGPU_NATIVE_SCENE_LAYER_MASK_COMPOSITE) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_UNSUPPORTED,
                    "The per-draw semantic mask kind is unsupported.");
            }
            if ((mask_kind ==
                    PROGPU_NATIVE_SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN ||
                    mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH ||
                    mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_GEOMETRY ||
                    mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE ||
                    mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_COMPOSITE) &&
                semantic_generated_masks_budgeted[
                    state.mask_resource_index] == 0U) {
                std::uint64_t texture_multiplier = 1U;
                if (mask_kind == PROGPU_NATIVE_SCENE_LAYER_MASK_COMPOSITE) {
                    progpu_native_scene_layer_composite_mask composite{};
                    std::memcpy(
                        &composite,
                        bytes + mask_resource.payload_offset,
                        std::min<std::size_t>(
                            sizeof(composite),
                            mask_resource.payload_size));
                    texture_multiplier =
                        static_cast<std::uint64_t>(
                            composite.component_count) + 2U +
                        static_cast<std::uint64_t>(
                            composite.picture_mask_count) * 4U;
                } else if (mask_kind ==
                    PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE) {
                    texture_multiplier = 5U;
                }
                const std::uint64_t mask_texture_bytes =
                    static_cast<std::uint64_t>(target_extent.width) *
                        target_extent.height * texture_multiplier;
                if (mask_texture_bytes >
                        PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES -
                            semantic_layer_coverage_texture_bytes) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "The semantic generated-mask textures exceed their bounded aggregate budget.");
                }
                semantic_layer_coverage_texture_bytes += mask_texture_bytes;
                semantic_generated_masks_budgeted[
                    state.mask_resource_index] = 1U;
            }
            semantic_has_state_masks = true;
            const bool mask_chain = mask_kind ==
                PROGPU_NATIVE_SCENE_LAYER_MASK_ANALYTIC_CHAIN;
            if (mask_chain) {
                if (semantic::is_glyph_command(command.kind)) {
                    semantic_has_text_mask_chains = true;
                } else if (command.kind ==
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE) {
                    semantic_has_image_mask_chains = true;
                } else if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_RGB_GLYPH_RUN) {
                    semantic_has_vector_mask_chains = true;
                }
            }
            semantic_layer_mask_kind =
                mask_kind ==
                    PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE ||
                mask_kind ==
                    PROGPU_NATIVE_SCENE_LAYER_MASK_ANALYTIC_CHAIN
                ? PROGPU_NATIVE_GROUP_MASK_ROUNDED_RECTANGLE
                : PROGPU_NATIVE_GROUP_MASK_TEXTURE;
            semantic_has_masked_glyphs |= !mask_chain && semantic::is_glyph_command(command.kind);
            semantic_has_masked_images |= !mask_chain && command.kind ==
                PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE;
        }
        const auto resource = read_resource(command.resource_index);
        bool valid = false;
        bool budget_valid = true;
        std::uint64_t compiled_vertex_bytes = 0U;
        std::uint64_t compiled_index_bytes = 0U;
        std::uint64_t compiled_texture_bytes = 0U;
        std::uint64_t compiled_coverage_bytes = 0U;
        bool first_semantic_glyph_resource = true;
        std::uint64_t keyed_new_outline_count = 0U;
        switch (command.kind) {
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC: {
                valid = span_is_multiple(
                    resource.payload_size,
                    sizeof(progpu_native_analytic_primitive)) &&
                    resource.auxiliary_size == 0U;
                const std::uint64_t primitive_count = resource.payload_size /
                    sizeof(progpu_native_analytic_primitive);
                valid = valid && primitive_count <=
                    std::numeric_limits<std::uint32_t>::max() / 6U;
                compiled_vertex_bytes = primitive_count * 4U *
                    sizeof(progpu::native::vector_vertex);
                compiled_index_bytes = primitive_count * 6U *
                    sizeof(std::uint32_t);
                if (!trusted_stream) {
                    for (std::uint64_t primitive_index = 0U;
                         valid && primitive_index < primitive_count;
                         ++primitive_index) {
                        progpu_native_analytic_primitive primitive{};
                        std::memcpy(
                            &primitive,
                            bytes + resource.payload_offset +
                                primitive_index * sizeof(primitive),
                            sizeof(primitive));
                        std::uint32_t brush_index = 0U;
                        const progpu_native_scene_brush* brush = nullptr;
                        valid = resolve_brush(
                            index,
                            command,
                            static_cast<std::uint32_t>(primitive_index),
                            brush_index,
                            brush);
                        if (!valid) {
                            break;
                        }
                        if (brush == nullptr) {
                            apply_semantic_state(primitive, state);
                        } else {
                            apply_semantic_transform(primitive, state);
                            apply_analytic_material(primitive, *brush);
                        }
                        valid = is_valid_semantic_analytic(primitive) &&
                            (primitive.kind != PROGPU_NATIVE_PRIMITIVE_SHADOW || brush == nullptr ||
                                brush->type == PROGPU_NATIVE_SCENE_BRUSH_SOLID);
                    }
                }
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY: {
                valid = span_is_multiple(
                        resource.payload_size,
                        sizeof(progpu_native_geometry_primitive)) &&
                    resource.auxiliary_size == 0U;
                const std::uint64_t primitive_count = resource.payload_size /
                    sizeof(progpu_native_geometry_primitive);
                valid = valid && primitive_count <=
                    std::numeric_limits<std::uint32_t>::max();
                for (std::uint64_t primitive_index = 0U;
                     valid && budget_valid &&
                        primitive_index < primitive_count;
                     ++primitive_index) {
                    progpu_native_geometry_primitive primitive{};
                    std::memcpy(
                        &primitive,
                        bytes + resource.payload_offset +
                            primitive_index * sizeof(primitive),
                        sizeof(primitive));
                    std::uint32_t brush_index = 0U;
                    const progpu_native_scene_brush* brush = nullptr;
                    valid = resolve_brush(
                        index,
                        command,
                        static_cast<std::uint32_t>(primitive_index),
                        brush_index,
                        brush);
                    if (!valid) {
                        break;
                    }
                    if (brush == nullptr) {
                        apply_semantic_state(primitive, state);
                    } else {
                        apply_semantic_transform(primitive, state);
                        apply_geometry_material(primitive, *brush);
                    }
                    std::size_t vertex_count = 0U;
                    std::size_t index_count = 0U;
                    valid = progpu::native::geometry_primitive_capacity(
                        primitive,
                        vertex_count,
                        index_count);
                    budget_valid = valid &&
                        vertex_count <=
                            (std::numeric_limits<std::uint64_t>::max() -
                                compiled_vertex_bytes) /
                                sizeof(progpu::native::vector_vertex) &&
                        index_count <=
                            (std::numeric_limits<std::uint64_t>::max() -
                                compiled_index_bytes) /
                                sizeof(std::uint32_t);
                    if (budget_valid) {
                        compiled_vertex_bytes += vertex_count *
                            sizeof(progpu::native::vector_vertex);
                        compiled_index_bytes += index_count *
                            sizeof(std::uint32_t);
                    }
                }
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_POINT_BATCH: {
                valid = span_is_multiple(
                        resource.payload_size,
                        sizeof(progpu_native_scene_point_batch)) &&
                    span_is_multiple(
                        resource.auxiliary_size,
                        sizeof(progpu_native_point));
                const std::uint64_t batch_count = resource.payload_size /
                    sizeof(progpu_native_scene_point_batch);
                const std::uint64_t point_count = resource.auxiliary_size /
                    sizeof(progpu_native_point);
                valid = valid && batch_count != 0U && point_count != 0U &&
                    batch_count <=
                        PROGPU_NATIVE_SCENE_MAX_DRAW_BRUSH_INDICES &&
                    point_count <=
                        std::numeric_limits<std::uint32_t>::max();
                const auto* points = reinterpret_cast<
                    const progpu_native_point*>(
                        bytes + resource.auxiliary_offset);
                for (std::uint64_t batch_index = 0U;
                     valid && budget_valid && batch_index < batch_count;
                     ++batch_index) {
                    progpu_native_scene_point_batch batch{};
                    std::memcpy(
                        &batch,
                        bytes + resource.payload_offset + batch_index *
                            sizeof(batch),
                        sizeof(batch));
                    std::uint32_t brush_index = 0U;
                    const progpu_native_scene_brush* brush = nullptr;
                    valid = resolve_brush(
                        index,
                        command,
                        static_cast<std::uint32_t>(batch_index),
                        brush_index,
                        brush);
                    if (!valid) {
                        break;
                    }
                    if (brush == nullptr) {
                        apply_semantic_state(batch, state);
                    } else {
                        apply_semantic_transform(batch, state);
                        if (brush->type ==
                            PROGPU_NATIVE_SCENE_BRUSH_SOLID) {
                            batch.color = brush->colors[0];
                        }
                    }
                    std::size_t vertex_count = 0U;
                    std::size_t index_count = 0U;
                    valid = progpu::native::is_valid_point_batch(
                            batch,
                            points,
                            static_cast<std::size_t>(point_count)) &&
                        progpu::native::point_batch_capacity(
                            batch,
                            static_cast<std::size_t>(point_count),
                            vertex_count,
                            index_count);
                    budget_valid = valid &&
                        vertex_count <=
                            (std::numeric_limits<std::uint64_t>::max() -
                                compiled_vertex_bytes) /
                                sizeof(progpu::native::vector_vertex) &&
                        index_count <=
                            (std::numeric_limits<std::uint64_t>::max() -
                                compiled_index_bytes) /
                                sizeof(std::uint32_t);
                    if (budget_valid) {
                        compiled_vertex_bytes += vertex_count *
                            sizeof(progpu::native::vector_vertex);
                        compiled_index_bytes += index_count *
                            sizeof(std::uint32_t);
                    }
                }
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH: {
                valid = span_is_multiple(
                    resource.payload_size,
                    sizeof(progpu_native_scene_vertex_mesh));
                const std::size_t mesh_count = resource.payload_size /
                    sizeof(progpu_native_scene_vertex_mesh);
                const auto* meshes = reinterpret_cast<
                    const progpu_native_scene_vertex_mesh*>(
                        bytes + resource.payload_offset);
                std::size_t source_vertex_count = 0U;
                std::size_t source_index_count = 0U;
                valid = valid && mesh_count <=
                        PROGPU_NATIVE_SCENE_MAX_DRAW_BRUSH_INDICES &&
                    progpu::native::vertex_mesh_resource_layout(
                        meshes,
                        mesh_count,
                        resource.auxiliary_size,
                        source_vertex_count,
                        source_index_count);
                const auto* source_vertices = reinterpret_cast<
                    const progpu_native_scene_mesh_vertex*>(
                        bytes + resource.auxiliary_offset);
                float source_x = 0.0F, source_y = 0.0F;
                if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE) {
                    progpu_native_scene_source_coverage_frame captured{};
                    std::memcpy(&captured, bytes + command.payload_offset + command.payload_size - sizeof(captured), sizeof(captured));
                    if (!source_coverage_placement(captured, source_state, target_extent,
                            preflight_target_cursor.current_presentation(), source_x, source_y))
                        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                            "Source coverage requires its original physical viewport/DPI and integral state translation.");
                    for (std::size_t v = 0U; v < source_vertex_count; ++v) {
                        const auto p = source_vertices[v].position;
                        if (p.x + source_x < 0.0F || p.y + source_y < 0.0F ||
                            p.x + source_x > target_extent.width || p.y + source_y > target_extent.height)
                            return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                                "Source coverage triangles require complete physical target containment before clip-created vertex admission.");
                    }
                }
                for (std::size_t mesh_index = 0U;
                     valid && budget_valid && mesh_index < mesh_count;
                     ++mesh_index) {
                    auto mesh = meshes[mesh_index];
                    std::uint32_t brush_index = 0U;
                    const progpu_native_scene_brush* brush = nullptr;
                    valid = resolve_brush(
                        index,
                        command,
                        static_cast<std::uint32_t>(mesh_index),
                        brush_index,
                        brush);
                    if (!valid) {
                        break;
                    }
                    if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE) apply_semantic_transform(mesh, state);
                    std::size_t vertex_count = 0U;
                    std::size_t index_count = 0U;
                    valid = progpu::native::is_valid_vertex_mesh(
                            mesh,
                            source_vertices,
                            source_vertex_count,
                            source_index_count) &&
                        progpu::native::vertex_mesh_capacity(
                            mesh,
                            source_vertex_count,
                            source_index_count,
                            vertex_count,
                            index_count);
                    budget_valid = valid &&
                        vertex_count <=
                            (std::numeric_limits<std::uint64_t>::max() -
                                compiled_vertex_bytes) /
                                sizeof(progpu::native::vector_vertex) &&
                        index_count <=
                            (std::numeric_limits<std::uint64_t>::max() -
                                compiled_index_bytes) /
                                sizeof(std::uint32_t);
                    if (budget_valid) {
                        compiled_vertex_bytes += vertex_count *
                            sizeof(progpu::native::vector_vertex);
                        compiled_index_bytes += index_count *
                            sizeof(std::uint32_t);
                    }
                }
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH: {
                valid = span_is_multiple(
                    resource.payload_size,
                    sizeof(progpu_native_scene_stroke));
                const std::size_t stroke_count = resource.payload_size /
                    sizeof(progpu_native_scene_stroke);
                const auto* strokes = reinterpret_cast<
                    const progpu_native_scene_stroke*>(
                        bytes + resource.payload_offset);
                std::size_t point_count = 0U;
                std::size_t double_count = 0U;
                valid = valid && stroke_count <=
                        PROGPU_NATIVE_SCENE_MAX_DRAW_BRUSH_INDICES &&
                    progpu::native::semantic_stroke_resource_layout(
                        strokes,
                        stroke_count,
                        resource.auxiliary_size,
                        point_count,
                        double_count);
                const auto* points = reinterpret_cast<
                    const progpu_native_point*>(
                        bytes + resource.auxiliary_offset);
                const auto* doubles = reinterpret_cast<const double*>(
                    bytes + resource.auxiliary_offset +
                        point_count * sizeof(progpu_native_point));
                if (!trusted_stream) {
                    for (std::size_t double_index = 0U;
                         valid && double_index < double_count;
                         ++double_index) {
                        valid = std::isfinite(doubles[double_index]);
                    }
                }
                if (trusted_stream && valid && double_count == 0U &&
                    can_use_fast_instanced && command.payload_size == 0U &&
                    stroke_count != 0U &&
                    !progpu::native::requires_affine_stroke_geometry(state.transform)) {
                    std::uint32_t shared_brush_idx = 0U;
                    const progpu_native_scene_brush* shared_brush = nullptr;
                    float st_max_scale = 0.0F;
                    float st_min_scale = 0.0F;
                    if (resolve_brush(index, command, 0U, shared_brush_idx, shared_brush) &&
                        (shared_brush == nullptr ||
                            shared_brush->type == PROGPU_NATIVE_SCENE_BRUSH_SOLID) &&
                        progpu::native::try_get_stroke_scales(
                            state.transform, st_max_scale, st_min_scale)) {
                        bool all_fast = true;
                        std::uint64_t fast_bytes = 0U;
                        for (std::size_t stroke_index = 0U; stroke_index < stroke_count; ++stroke_index) {
                            const auto& s = strokes[stroke_index];
                            if (s.kind != PROGPU_NATIVE_SCENE_STROKE_POLYLINE ||
                                s.dash_interval_count != 0U ||
                                (s.flags & (PROGPU_NATIVE_POLYLINE_FLAG_HAIRLINE |
                                    PROGPU_NATIVE_POLYLINE_FLAG_FIXED_DEVICE_STROKE)) != 0U ||
                                s.transform.m11 != 1.0F || s.transform.m12 != 0.0F ||
                                s.transform.m21 != 0.0F || s.transform.m22 != 1.0F) {
                                all_fast = false;
                                break;
                            }
                            const bool closed =
                                (s.flags & PROGPU_NATIVE_POLYLINE_FLAG_CLOSED) != 0U;
                            const std::size_t segs = closed
                                ? s.point_count
                                : (s.point_count > 1U ? s.point_count - 1U : 0U);
                            fast_bytes += static_cast<std::uint64_t>(segs) * sizeof(gpu_stroke_instance);
                        }
                        if (all_fast) {
                            compiled_vertex_bytes = fast_bytes;
                            break;
                        }
                    }
                }
                for (std::size_t stroke_index = 0U;
                     valid && budget_valid && stroke_index < stroke_count;
                     ++stroke_index) {
                    auto stroke = strokes[stroke_index];
                    std::uint32_t brush_index = 0U;
                    const progpu_native_scene_brush* brush = nullptr;
                    valid = resolve_brush(
                        index,
                        command,
                        static_cast<std::uint32_t>(stroke_index),
                        brush_index,
                        brush);
                    if (!valid) {
                        break;
                    }
                    apply_semantic_transform(stroke, state);
                    if (brush == nullptr) {
                        stroke.color.a *= state.opacity;
                    } else if (brush->type ==
                        PROGPU_NATIVE_SCENE_BRUSH_SOLID) {
                        stroke.color = brush->colors[0];
                    }
                    if (stroke_qualifies_for_fast_instanced(stroke, brush)) {
                        const bool closed =
                            (stroke.flags & PROGPU_NATIVE_POLYLINE_FLAG_CLOSED) != 0U;
                        const std::size_t segs = closed
                            ? stroke.point_count
                            : (stroke.point_count > 1U ? stroke.point_count - 1U : 0U);
                        const std::uint64_t bytes_needed =
                            static_cast<std::uint64_t>(segs) * sizeof(gpu_stroke_instance);
                        budget_valid = bytes_needed <=
                            std::numeric_limits<std::uint64_t>::max() - compiled_vertex_bytes;
                        if (budget_valid) {
                            compiled_vertex_bytes += bytes_needed;
                        }
                        continue;
                    }
                    std::size_t vertex_count = 0U;
                    std::size_t index_count = 0U;
                    valid = progpu::native::semantic_stroke_capacity(
                        stroke,
                        points + stroke.point_offset,
                        doubles,
                        double_count,
                        engine->spline_sampled_points,
                        engine->spline_work,
                        vertex_count,
                        index_count);
                    budget_valid = valid &&
                        vertex_count <=
                            (std::numeric_limits<std::uint64_t>::max() -
                                compiled_vertex_bytes) /
                                sizeof(progpu::native::vector_vertex) &&
                        index_count <=
                            (std::numeric_limits<std::uint64_t>::max() -
                                compiled_index_bytes) /
                                sizeof(std::uint32_t);
                    if (budget_valid) {
                        compiled_vertex_bytes += vertex_count *
                            sizeof(progpu::native::vector_vertex);
                        compiled_index_bytes += index_count *
                            sizeof(std::uint32_t);
                    }
                }
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH: {
                const bool source_path = command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH;
                if (source_path) {
                    progpu_native_scene_source_coverage_frame captured{};
                    std::memcpy(&captured, bytes + command.payload_offset + command.payload_size - sizeof(captured), sizeof(captured));
                    float x{},y{};
                    if (!source_coverage_placement(captured, source_state, target_extent,
                            preflight_target_cursor.current_presentation(), x, y))
                        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                            "Source paths require their original physical viewport/DPI and integral state translation.");
                }
                std::uint64_t path_count = 0U;
                std::uint64_t segment_count = 0U;
                std::uint64_t boolean_node_count = 0U;
                valid = try_get_path_resource_counts(
                    resource,
                    path_count,
                    segment_count,
                    boolean_node_count);
                valid = valid && path_count <= (1U << 20U) &&
                    segment_count <= (1U << 24U) &&
                    boolean_node_count <= (1U << 22U) &&
                    path_count <=
                        std::numeric_limits<std::uint32_t>::max() / 6U;
                if (per_point_guidelines && boolean_node_count != 0U) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_UNSUPPORTED,
                        "Static multi-guideline path deformation does not yet support boolean path programs.");
                }
                const std::byte* resource_segment_bytes =
                    bytes + resource.auxiliary_offset;
                const std::byte* resource_boolean_bytes =
                    resource_segment_bytes +
                    segment_count * sizeof(progpu_native_path_segment);
                const auto* boolean_nodes = reinterpret_cast<const
                    progpu_native_scene_path_boolean_node*>(
                        resource_boolean_bytes);
                compiled_vertex_bytes = path_count * 4U *
                    sizeof(progpu::native::vector_vertex);
                compiled_index_bytes = path_count * 6U *
                    sizeof(std::uint32_t);
                const bool first_path_resource =
                    (semantic_path_resources_validated[
                        command.resource_index] & 1U) == 0U;
                bool resource_has_arc =
                    (semantic_path_resources_validated[
                        command.resource_index] & 2U) != 0U;
                if (valid && first_path_resource) {
                    for (std::uint64_t segment_index = 0U;
                         valid && segment_index < segment_count;
                         ++segment_index) {
                        progpu_native_path_segment segment{};
                        std::memcpy(
                            &segment,
                            resource_segment_bytes +
                                segment_index * sizeof(segment),
                            sizeof(segment));
                        valid = is_valid_semantic_segment(segment, true);
                        if (segment.kind == PROGPU_NATIVE_PATH_SEGMENT_ARC) {
                            resource_has_arc = true;
                        }
                    }
                    if (valid) {
                        semantic_path_resources_validated[
                            command.resource_index] |=
                                static_cast<std::uint8_t>(
                                    1U | (resource_has_arc ? 2U : 0U));
                    }
                }
                if (valid && per_point_guidelines && resource_has_arc) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_UNSUPPORTED,
                        "Static multi-guideline deformation of analytic arc segments requires path lowering.");
                }
                std::uint64_t per_point_segment_end = 0U;
                for (std::uint64_t path_index = 0U;
                     valid && budget_valid && path_index < path_count;
                     ++path_index) {
                    progpu_native_scene_path_fill path{};
                    std::memcpy(
                        &path,
                        bytes + resource.payload_offset +
                            path_index * sizeof(path),
                        sizeof(path));
                    std::uint32_t brush_index = 0U;
                    const progpu_native_scene_brush* brush = nullptr;
                    valid = resolve_brush(
                        index,
                        command,
                        static_cast<std::uint32_t>(path_index),
                        brush_index,
                        brush);
                    if (!valid) {
                        break;
                    }
                    if (brush == nullptr) {
                        apply_semantic_state(path, state);
                    } else {
                        if (!source_path) apply_semantic_transform(path, state);
                        apply_path_material(path, *brush);
                    }
                    std::uint64_t path_coverage_bytes = 0U;
                    valid = is_valid_semantic_path(
                        path,
                        segment_count,
                        boolean_nodes,
                        boolean_node_count,
                        &path_coverage_bytes);
                    if (valid && per_point_guidelines) {
                        const std::uint64_t path_segment_offset =
                            path.segment_offset;
                        const std::uint64_t path_segment_end =
                            path_segment_offset + path.segment_count;
                        if (path_segment_offset < per_point_segment_end) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_UNSUPPORTED,
                                "Static multi-guideline path deformation requires ordered disjoint segment ranges.");
                        }
                        per_point_segment_end = path_segment_end;
                    }
                    // Deduplicate coverage budget across identical rasterized
                    // path tiles (matching path_atlas_cache in render_paths),
                    // so multi-clip / multi-instance draws of the same path
                    // charge its coverage tile once instead of N times.
                    if (valid && !per_point_guidelines) {
                        float max_scale = 0.0F;
                        float min_scale = 0.0F;
                        if (progpu::native::try_get_stroke_scales(
                                path.transform, max_scale, min_scale)) {
                            const float raw_raster_scale = source_path
                                ? 1.0F
                                : max_scale * frame->dpi_scale;
                            if (std::isfinite(raw_raster_scale) &&
                                raw_raster_scale > 0.0F) {
                                const float raster_scale =
                                    progpu::native::compute_path_raster_scale(
                                        raw_raster_scale,
                                        source_path,
                                        (engine->engine_flags &
                                            PROGPU_NATIVE_ENGINE_MEMORY_PROFILE_BROWSER) != 0U);
                                const float subpixel_x = source_path
                                    ? 0.0F
                                    : progpu::native::quantize_subpixel_phase(
                                        path.transform.m31 * frame->dpi_scale);
                                const float subpixel_y = source_path
                                    ? 0.0F
                                    : progpu::native::quantize_subpixel_phase(
                                        path.transform.m32 * frame->dpi_scale);
                                const auto raster_bits =
                                    progpu::native::make_path_raster_bits(
                                        path,
                                        raster_scale,
                                        subpixel_x,
                                        subpixel_y,
                                        false);
                                std::uint64_t* cached_geom_hash =
                                    (path_count == 1U)
                                        ? &semantic_path_resource_geom_hash[
                                            command.resource_index]
                                        : nullptr;
                                try {
                                    if (!semantic_path_tiles_budgeted.try_insert(
                                            raster_bits,
                                            path,
                                            resource_segment_bytes,
                                            resource_boolean_bytes,
                                            cached_geom_hash)) {
                                        path_coverage_bytes = 0U;
                                    }
                                } catch (const std::bad_alloc&) {
                                    return engine->fail(
                                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                                        "The semantic path tile budget table could not be allocated.");
                                }
                            }
                        }
                    }
                    budget_valid = valid &&
                        path_coverage_bytes <=
                            semantic_max_coverage_bytes -
                                compiled_coverage_bytes;
                    if (budget_valid) {
                        compiled_coverage_bytes += path_coverage_bytes;
                    }
                }
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_RGB_GLYPH_RUN: {
                std::uint32_t error_offset = 0U;
                valid = semantic::validate_rgb_glyph_draw(bytes, header, command, error_offset);
                if (!valid) break;
                progpu_native_scene_rgb_glyph_draw draw{};
                std::memcpy(&draw, bytes + command.payload_offset, sizeof(draw));
                std::int32_t offset_x{}, offset_y{};
                if (!semantic::try_resolve_rgb_glyph_translation(draw, source_state,
                        target_extent, preflight_target_cursor.current_presentation(),
                        preflight_target_cursor.current_ignores_alpha(), offset_x, offset_y) ||
                    target_extent.width > native_max_atlas_size || target_extent.height > native_max_atlas_size ||
                    (engine->target_format != WGPUTextureFormat_RGBA8Unorm &&
                        engine->target_format != WGPUTextureFormat_BGRA8Unorm) ||
                    (engine->engine_flags & (PROGPU_NATIVE_ENGINE_GLYPH_INTRINSIC_SIMD_CPU_FALLBACK |
                        PROGPU_NATIVE_ENGINE_GLYPH_SCALAR_CPU_FALLBACK)) != 0U) {
                    return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                        "RGB glyph replay requires an actual opaque linear target, exact original DPI, integral translation and an owned GPU scope.");
                }
                compiled_vertex_bytes = resource.auxiliary_size + std::uint64_t{draw.glyph_count} *
                    (sizeof(rgb_glyph_tile) + sizeof(gpu_glyph_record) + 256U + 48U);
                std::uint64_t rgb_area = 0U;
                std::uint32_t rgb_atlas_width = 64U;
                for (std::uint32_t glyph = 0U; glyph < draw.glyph_count; ++glyph) {
                    progpu_native_scene_rgb_glyph_tile tile{};
                    std::memcpy(&tile, bytes + command.payload_offset + sizeof(draw) +
                        std::size_t{glyph} * sizeof(tile), sizeof(tile));
                    const auto x = std::int64_t{tile.target_x} + offset_x;
                    const auto y = std::int64_t{tile.target_y} + offset_y;
                    if (x < -4096 || x > 4096 || y < -4096 || y > 4096) {
                        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                            "An RGB glyph occurrence exceeds its physical target placement domain.");
                    }
                    rgb_area += std::uint64_t{tile.width} * tile.height;
                    while (rgb_atlas_width < tile.width) rgb_atlas_width *= 2U;
                    compiled_coverage_bytes = (compiled_coverage_bytes + 511U) & ~std::uint64_t{511U};
                    compiled_coverage_bytes += std::uint64_t{(tile.width * 4U + 255U) & ~255U} * tile.height;
                }
                while (std::uint64_t{rgb_atlas_width} * rgb_atlas_width < rgb_area && rgb_atlas_width < 4096U)
                    rgb_atlas_width *= 2U;
                std::uint32_t shelf_x = 0U, shelf_y = 0U, shelf_height = 0U;
                for (std::uint32_t glyph = 0U; glyph < draw.glyph_count; ++glyph) {
                    progpu_native_scene_rgb_glyph_tile tile{};
                    std::memcpy(&tile, bytes + command.payload_offset + sizeof(draw) +
                        std::size_t{glyph} * sizeof(tile), sizeof(tile));
                    if (tile.width > rgb_atlas_width - shelf_x) {
                        shelf_x = 0U;
                        shelf_y += shelf_height;
                        shelf_height = 0U;
                    }
                    if (shelf_y > 4096U || tile.height > 4096U - shelf_y)
                        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                            "The original RGB glyph batch exceeds its bounded shelf extent.");
                    shelf_x += tile.width;
                    shelf_height = std::max(shelf_height, tile.height);
                }
                compiled_texture_bytes = std::uint64_t{rgb_atlas_width} * (shelf_y + shelf_height) * 4U;
                // Budget the actual RGBA allocation and aligned staging, not
                // just the sum of ink rectangles. Fragment mode retains the
                // same admission budget without allocating staging storage.
                budget_valid = compiled_coverage_bytes <= std::min({semantic_max_coverage_bytes,
                    engine->max_buffer_size, std::uint64_t{128U * 1024U * 1024U}});
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN: {
                std::uint32_t glyph_payload_offset = 0U;
                std::uint32_t glyph_count32 = 0U;
                const bool color_glyphs = is_color_glyph_resource(resource);
                // Outlines named by key: the resource is a key table and the
                // segments are in the engine's registry, not in the frame.
                const bool keyed_glyphs =
                    semantic::is_keyed_glyph_resource(resource);
                valid = try_get_glyph_payload(
                        bytes,
                        command,
                        glyph_payload_offset,
                        glyph_count32);
                const std::uint64_t outline_count = color_glyphs
                    ? resource.payload_size /
                        sizeof(progpu_native_scene_color_glyph_bitmap)
                    : keyed_glyphs
                        ? resource.payload_size /
                            sizeof(progpu_native_scene_glyph_key)
                    : resource.payload_size /
                        sizeof(progpu_native_scene_glyph_outline);
                const std::uint64_t segment_count = color_glyphs || keyed_glyphs
                    ? 0U
                    : resource.auxiliary_size /
                        sizeof(progpu_native_path_segment);
                valid = valid && (color_glyphs
                    ? span_is_multiple(
                        resource.payload_size,
                        sizeof(progpu_native_scene_color_glyph_bitmap))
                    : keyed_glyphs
                        ? span_is_multiple(
                                resource.payload_size,
                                sizeof(progpu_native_scene_glyph_key)) &&
                            resource.auxiliary_size == 0U
                    : span_is_multiple(
                            resource.payload_size,
                            sizeof(progpu_native_scene_glyph_outline)) &&
                        span_is_multiple(
                            resource.auxiliary_size,
                            sizeof(progpu_native_path_segment)));
                const std::uint64_t glyph_count = glyph_count32;
                if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN) {
                    // Hinted coverage is already in its original physical unit
                    // frame. Only finite translation may be applied after it.
                    if (state.transform.m11 != 1.0F || state.transform.m12 != 0.0F ||
                        state.transform.m21 != 0.0F || state.transform.m22 != 1.0F) {
                        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
                            "Direct hinted glyph paint requires its original unit basis.");
                    }
                    progpu_native_scene_painted_glyph_draw draw{};
                    progpu_native_scene_glyph_paint paint{};
                    std::memcpy(&draw, bytes + command.payload_offset, sizeof(draw));
                    std::memcpy(&paint, bytes + command.payload_offset + sizeof(draw), sizeof(paint));
                    std::uint32_t error_offset = 0U;
                    valid = valid && !color_glyphs && !keyed_glyphs &&
                        semantic::validate_painted_glyph_draw(
                            bytes, header, command, error_offset);
                    if (paint.kind == PROGPU_NATIVE_SCENE_GLYPH_PAINT_TEXTURE) {
                        const auto image = read_resource(draw.paint_resource_index);
                        const auto* binding = engine->find_semantic_external_image_binding(
                            image.resource_id, image.generation);
                        valid = valid && binding != nullptr && binding->view != nullptr &&
                            binding->width != 0U && binding->height != 0U &&
                            binding->width <= 16384U && binding->height <= 16384U;
                    }
                    ++semantic_glyph_paint_count;
                }
                first_semantic_glyph_resource =
                    semantic_glyph_resources_budgeted[
                        command.resource_index] == 0U;
                valid = valid && outline_count <= (1U << 20U) &&
                    segment_count <= (1U << 24U) &&
                    glyph_count <= (1U << 24U);
                compiled_vertex_bytes = glyph_count *
                    sizeof(gpu_glyph_instance);
                if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN)
                    compiled_vertex_bytes += sizeof(progpu_native_scene_glyph_paint);
                compiled_texture_bytes = color_glyphs &&
                        first_semantic_glyph_resource
                    ? resource.auxiliary_size
                    : 0U;
                // The snapshot owns one immutable outline/segment payload per
                // resource index. Validate and budget that payload on its
                // first draw; later commands still validate their independent
                // positioned-glyph payload below.
                for (std::uint64_t segment_index = 0U;
                     valid && first_semantic_glyph_resource &&
                         segment_index < segment_count;
                     ++segment_index) {
                    progpu_native_path_segment segment{};
                    std::memcpy(
                        &segment,
                        bytes + resource.auxiliary_offset +
                            segment_index * sizeof(segment),
                        sizeof(segment));
                    valid = text::valid_glyph_scan_segment(segment);
                    semantic_has_binary_glyphs |= segment.pad0 != 0U;
                    semantic_has_vector_glyphs |= segment.pad0 == 0U;
                }
                if (valid && keyed_glyphs && first_semantic_glyph_resource) {
                    // Resolve every key once per frame. An outline named by
                    // several resources, or several times by one, is one
                    // outline of the glyph page and one tile of the atlas, so
                    // it is counted and budgeted once.
                    auto& keys = compiled.glyph_keys;
                    const auto& registry = *engine->glyph_outlines;
                    try {
                        if (keys.resource_starts.size() != header.resource_count) {
                            keys.resource_starts.resize(header.resource_count, 0U);
                        }
                        keys.resource_starts[command.resource_index] =
                            keys.remap.size();
                        for (std::uint64_t key_index = 0U;
                             valid && budget_valid && key_index < outline_count;
                             ++key_index) {
                            progpu_native_scene_glyph_key key{};
                            std::memcpy(
                                &key,
                                bytes + resource.payload_offset +
                                    key_index * sizeof(key),
                                sizeof(key));
                            const auto serial = registry.find(key.outline);
                            const auto* registered = registry.get(serial);
                            if (registered == nullptr) {
                                return engine->fail(
                                    PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                                    "A semantic glyph resource names a glyph outline that is not registered with the engine.");
                            }
                            const progpu::native::glyph_atlas_key atlas_key{
                                serial,
                                std::bit_cast<std::uint32_t>(key.raster_scale),
                                std::bit_cast<std::uint32_t>(key.subpixel_x)};
                            const auto [slot, inserted] = keys.indices.try_emplace(
                                atlas_key,
                                static_cast<std::uint32_t>(keys.outlines.size()));
                            if (inserted) {
                                const progpu_native_scene_glyph_outline outline{
                                    0U,
                                    0U,
                                    registered->min_x,
                                    registered->min_y,
                                    registered->max_x,
                                    registered->max_y,
                                    key.raster_scale,
                                    key.subpixel_x};
                                keys.outlines.push_back(outline);
                                keys.serials.push_back(serial);
                                ++keyed_new_outline_count;
                                std::uint64_t outline_coverage_bytes = 0U;
                                valid = semantic::is_valid_semantic_glyph_raster(
                                    outline, &outline_coverage_bytes);
                                budget_valid = valid &&
                                    outline_coverage_bytes <=
                                        semantic_max_coverage_bytes -
                                            compiled_coverage_bytes;
                                if (budget_valid) {
                                    compiled_coverage_bytes +=
                                        outline_coverage_bytes;
                                }
                            }
                            keys.remap.push_back(slot->second);
                        }
                    } catch (const std::bad_alloc&) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                            "The glyph outlines a frame names could not be resolved.");
                    }
                    semantic_has_vector_glyphs = true;
                }
                for (std::uint64_t outline_index = 0U;
                     valid && budget_valid && first_semantic_glyph_resource &&
                         outline_index < outline_count;
                     ++outline_index) {
                    if (color_glyphs || keyed_glyphs) {
                        continue;
                    }
                    progpu_native_scene_glyph_outline outline{};
                    std::memcpy(
                        &outline,
                        bytes + resource.payload_offset +
                            outline_index * sizeof(outline),
                        sizeof(outline));
                    std::uint64_t outline_coverage_bytes = 0U;
                    valid = is_valid_semantic_glyph_outline(
                        outline,
                        segment_count,
                        &outline_coverage_bytes);
                    if (valid) {
                        valid = text::valid_glyph_scan_outline(outline,
                            static_cast<std::size_t>(outline.segment_count), [&](std::size_t index) {
                                progpu_native_path_segment segment{};
                                std::memcpy(&segment, bytes + resource.auxiliary_offset +
                                    (outline.segment_offset + index) * sizeof(segment), sizeof(segment));
                                return segment;
                            });
                    }
                    budget_valid = valid &&
                        outline_coverage_bytes <=
                            semantic_max_coverage_bytes -
                                compiled_coverage_bytes;
                    if (budget_valid) {
                        compiled_coverage_bytes += outline_coverage_bytes;
                    }
                }
                if (!trusted_stream) {
                    const bool compact_glyphs =
                        command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN &&
                        (command.flags & PROGPU_NATIVE_SCENE_GLYPH_COMPACT) != 0U;
                    float compact_scale = 1.0F;
                    if (compact_glyphs) {
                        progpu_native_scene_glyph_draw draw_hdr{};
                        std::memcpy(&draw_hdr, bytes + command.payload_offset, sizeof(draw_hdr));
                        compact_scale = std::bit_cast<float>(draw_hdr.reserved0);
                    }
                    for (std::uint64_t glyph_index = 0U;
                         valid && glyph_index < glyph_count;
                         ++glyph_index) {
                        progpu_native_positioned_glyph glyph{};
                        if (compact_glyphs) {
                            progpu_native_compact_glyph cg{};
                            std::memcpy(
                                &cg,
                                bytes + glyph_payload_offset +
                                    glyph_index * sizeof(cg),
                                sizeof(cg));
                            glyph.outline_index = cg.outline_index;
                            glyph.position = {cg.x, cg.y};
                            glyph.basis_x = {1.0F, 0.0F};
                            glyph.basis_y = {0.0F, 1.0F};
                            glyph.atlas_to_logical_scale = compact_scale;
                        } else {
                            std::memcpy(
                                &glyph,
                                bytes + glyph_payload_offset +
                                    glyph_index * sizeof(glyph),
                                sizeof(glyph));
                        }
                        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN || (command.flags &
                                PROGPU_NATIVE_SCENE_GLYPH_STYLED) != 0U) {
                            apply_semantic_transform(glyph, state);
                        } else {
                            apply_semantic_state(glyph, state);
                        }
                        valid = is_valid_semantic_positioned_glyph(
                            glyph,
                            outline_count);
                    }
                }
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE: {
                if (command.payload_size <
                    sizeof(progpu_native_scene_image_draw)) {
                    break;
                }
                progpu_native_scene_image_draw image{};
                std::memcpy(
                    &image,
                    bytes + command.payload_offset,
                    sizeof(image));
                apply_semantic_state(image, state);
                semantic_image_options image_options{};
                const bool external_image =
                    (resource.flags & PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE) != 0U;
                const bool picture_image = (resource.flags & PROGPU_NATIVE_SCENE_IMAGE_PICTURE) != 0U;
                progpu_native_scene_picture_image picture{};
                progpu_native_scene_presentation picture_presentation{};
                const bool valid_picture = !picture_image || semantic::read_semantic_picture_image(
                    bytes + resource.payload_offset, resource.payload_size, picture, picture_presentation);
                const std::uint64_t validation_bytes = (external_image || picture_image)
                    ? static_cast<std::uint64_t>(image.row_bytes) *
                            (image.image_height - 1U) +
                        static_cast<std::uint64_t>(image.image_width) * 4U
                    : resource.payload_size;
                const auto* external_binding = external_image
                    ? engine->find_semantic_external_image_binding(
                        resource.resource_id,
                        resource.generation)
                    : nullptr;
                const auto* chroma_binding = external_image
                    ? engine->find_semantic_external_image_binding(
                        resource.resource_id,
                        resource.generation,
                        PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_CHROMA)
                    : nullptr;
                const auto* effect_mask_binding = external_image
                    ? engine->find_semantic_external_image_binding(
                        resource.resource_id,
                        resource.generation,
                        PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_MASK)
                    : nullptr;
                valid = valid_picture && (picture_image || resource.auxiliary_size == 0U) &&
                    (!picture_image || (picture.width == image.image_width && picture.height == image.image_height &&
                        image.row_bytes == picture.width * 4U &&
                        (image.flags & PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED) != 0U)) &&
                    validate_image_draw_payload(
                        bytes,
                        command,
                        image,
                        validation_bytes,
                        image_options, (resource.flags & PROGPU_NATIVE_SCENE_IMAGE_R8) != 0U ? 1U : 4U) &&
                    (!external_image ||
                        (external_binding != nullptr &&
                            external_binding->width == image.image_width &&
                            external_binding->height == image.image_height)) &&
                    (!image_options.has_effect || (
                        (image_options.effect.flags0[0] <= 0.5F ||
                            chroma_binding != nullptr) &&
                        (image_options.effect.flags0[1] <= 0.5F ||
                            effect_mask_binding != nullptr)));
                semantic_has_image_color_matrices |=
                    valid && image_options.has_color_matrix;
                const std::uint64_t image_vertex_count =
                    image_options.patch_count == 0U
                    ? 4U
                    : static_cast<std::uint64_t>(image_options.patch_count) *
                        6U;
                compiled_vertex_bytes = image_vertex_count *
                    sizeof(progpu::native::vector_vertex);
                compiled_index_bytes = image_options.patch_count == 0U
                    ? 6U * sizeof(std::uint32_t)
                    : 0U;
                const bool first_semantic_image_resource =
                    semantic_image_resources_budgeted[command.resource_index] == 0U;
                compiled_texture_bytes = (external_image || !first_semantic_image_resource)
                    ? 0U
                    : picture_image ? static_cast<std::uint64_t>(picture.width) * picture.height * 4U
                    : resource.payload_size;
                if (valid) {
                    semantic_image_resources_budgeted[command.resource_index] = 1U;
                    semantic_image_vertex_count += image_vertex_count;
                }
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH: {
                valid = resource.kind ==
                        PROGPU_NATIVE_SCENE_RESOURCE_LINE_3D_BATCH &&
                    resource.payload_size != 0U &&
                    span_is_multiple(resource.payload_size,
                        sizeof(progpu_native_scene_line_3d)) &&
                    command.payload_size ==
                        sizeof(progpu_native_scene_camera_3d);
                compiled_vertex_bytes = resource.payload_size +
                    sizeof(progpu::native::three_d::camera_record);
                break;
            }
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH: {
                const std::uint64_t mesh_count = resource.payload_size /
                    sizeof(progpu_native_scene_mesh_3d);
                const std::uint64_t material_payload_size =
                    sizeof(progpu_native_scene_camera_3d) +
                    sizeof(progpu_native_scene_mesh_3d_materials) +
                    mesh_count * sizeof(std::uint32_t);
                valid = resource.kind ==
                        PROGPU_NATIVE_SCENE_RESOURCE_MESH_3D_BATCH &&
                    resource.payload_size != 0U &&
                    resource.auxiliary_size != 0U &&
                    span_is_multiple(resource.payload_size,
                        sizeof(progpu_native_scene_mesh_3d)) &&
                    (command.payload_size ==
                            sizeof(progpu_native_scene_camera_3d) ||
                        command.payload_size == material_payload_size);
                compiled_vertex_bytes = resource.payload_size +
                    resource.auxiliary_size +
                    sizeof(progpu::native::three_d::camera_record) +
                    (command.payload_size == material_payload_size
                        ? command.payload_size -
                            sizeof(progpu_native_scene_camera_3d)
                        : 0U);
                break;
            }
            default:
                break;
        }
        if (!valid) {
            const char* family = command.kind ==
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC
                ? "analytic"
                : command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH
                    ? "path"
                    : semantic::is_glyph_command(command.kind)
                        ? "glyph"
                        : command.kind ==
                                PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE
                            ? "image"
                            : command.kind ==
                                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_POINT_BATCH
                                ? "point-batch"
                            : (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH ||
                                command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE)
                                ? "vertex-mesh"
                            : command.kind ==
                                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH
                                ? "stroke-batch"
                            : command.kind ==
                                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH
                                ? "line-3d-batch"
                            : command.kind ==
                                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH
                                ? "mesh-3d-batch"
                                : "geometry";
            const std::string detail = std::string("A typed semantic ") +
                family + " scene resource payload is invalid.";
            return engine->fail(
                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                detail.c_str());
        }
        if (!budget_valid || !compilation_budget.add(
                compiled_vertex_bytes,
                compiled_index_bytes,
                compiled_texture_bytes,
                compiled_coverage_bytes)) {
            const std::string detail = std::string(
                "The semantic scene exceeds the bounded aggregate compilation budget (cmd=") +
                std::to_string(command.kind) +
                " draws=" + std::to_string(compilation_budget.draw_commands) +
                " v=" + std::to_string(compilation_budget.vertex_bytes + compiled_vertex_bytes) +
                " i=" + std::to_string(compilation_budget.index_bytes + compiled_index_bytes) +
                " t=" + std::to_string(compilation_budget.texture_bytes + compiled_texture_bytes) +
                " c=" + std::to_string(compilation_budget.coverage_bytes + compiled_coverage_bytes) +
                " valid=" + (budget_valid ? "1" : "0") + ").";
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                detail.c_str());
        }
        if (semantic::is_glyph_command(command.kind) &&
            first_semantic_glyph_resource) {
            semantic_glyph_coverage_bytes += compiled_coverage_bytes;
            semantic_glyph_resources_budgeted[
                command.resource_index] = 1U;
        }
        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC ||
            command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY ||
            command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_POINT_BATCH ||
            command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH ||
            command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE ||
            command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH) {
            ++semantic_analytic_draw_count;
            semantic_analytic_vertex_bytes += compiled_vertex_bytes;
            semantic_analytic_index_bytes += compiled_index_bytes;
            active_analytic_cmds.push_back(index);
        } else if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH || command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH) {
            std::uint64_t path_count = 0U;
            std::uint64_t segment_count = 0U;
            std::uint64_t boolean_node_count = 0U;
            if (!try_get_path_resource_counts(
                    resource,
                    path_count,
                    segment_count,
                    boolean_node_count)) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "A validated semantic path resource could not be decoded.");
            }
            ++semantic_path_draw_count;
            semantic_path_count += path_count;
            if (per_point_guidelines ||
                (semantic_path_resources_validated[
                    command.resource_index] & 4U) == 0U) {
                semantic_path_segment_count += segment_count;
                if (!per_point_guidelines) {
                    semantic_path_resources_validated[
                        command.resource_index] |= 4U;
                }
            }
            semantic_path_boolean_node_count += boolean_node_count;
            active_path_cmds.push_back(index);
        } else if (semantic::is_glyph_command(command.kind)) {
            std::uint32_t glyph_payload_offset = 0U;
            std::uint32_t glyph_count = 0U;
            if (!try_get_glyph_payload(
                    bytes,
                    command,
                    glyph_payload_offset,
                    glyph_count)) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                    "A semantic glyph payload prefix is invalid.");
            }
            ++semantic_glyph_draw_count;
            active_glyph_cmds.push_back(index);
            if (first_semantic_glyph_resource &&
                is_color_glyph_resource(resource)) {
                semantic_color_glyph_bitmap_count += resource.payload_size /
                    sizeof(progpu_native_scene_color_glyph_bitmap);
                semantic_color_glyph_pixel_bytes += resource.auxiliary_size;
            } else if (first_semantic_glyph_resource &&
                semantic::is_keyed_glyph_resource(resource)) {
                // Only the outlines no earlier resource of the frame named.
                semantic_glyph_outline_count += keyed_new_outline_count;
            } else if (first_semantic_glyph_resource) {
                semantic_glyph_outline_count += resource.payload_size /
                    sizeof(progpu_native_scene_glyph_outline);
                semantic_glyph_segment_count += resource.auxiliary_size /
                    sizeof(progpu_native_path_segment);
            }
            semantic_glyph_count += glyph_count;
            semantic_has_styled_glyphs =
                semantic_has_styled_glyphs ||
                (command.flags & PROGPU_NATIVE_SCENE_GLYPH_STYLED) != 0U;
        } else if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE) {
            ++semantic_image_draw_count;
            active_image_cmds.push_back(index);
        } else if (command.kind ==
                PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH ||
            command.kind ==
                PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH) {
            ++semantic_3d_draw_count;
        }
        active_replay_cmds.push_back(index);
        ++semantic_draw_count;
    }

    // Transient 2D layer extents and draw clips are projected by their own
    // presentation axes. Composition consumes those physical extents in the
    // unchanged raster basis, not a second application of either DPI axis.
    // Other layer families fail in preflight above; depth remains separate.
    if (mapped_presentation && semantic_3d_draw_count != 0U) {
        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
            "Mapped semantic presentation does not support retained 3D draws.");
    }

    const std::uint64_t semantic_effect_uniform_bytes =
        static_cast<std::uint64_t>(semantic_effect_pass_count - semantic_shader_effect_count) *
            semantic_effect_uniform_alignment;
    const std::uint64_t semantic_all_effect_uniform_bytes = semantic_effect_uniform_bytes +
        static_cast<std::uint64_t>(semantic_shader_effect_count) * 528U +
        static_cast<std::uint64_t>(semantic_shader_sample_count) * 64U + semantic_shader_sampler_bytes;
    const std::uint64_t pooled_layer_bytes = layer_budget.pooled_bytes() + group_page_bytes;
    const std::uint64_t pooled_effect_bytes =
        layer_budget.pooled_effect_bytes();
    const std::uint64_t pooled_cache_bytes = cache_budget.pooled_bytes();
    const std::uint64_t pooled_cache_effect_bytes =
        cache_budget.pooled_effect_bytes();
    const auto texture_bytes = [](std::uint32_t width,
                                  std::uint32_t height,
                                  std::uint64_t texture_count,
                                  std::uint64_t& result) noexcept {
        const std::uint64_t pixels =
            static_cast<std::uint64_t>(width) * height;
        if (pixels > std::numeric_limits<std::uint64_t>::max() / 4U ||
            pixels * 4U >
                std::numeric_limits<std::uint64_t>::max() / texture_count) {
            return false;
        }
        result = pixels * 4U * texture_count;
        return true;
    };
    const bool semantic_destination_sampling_active =
        semantic_root_advanced_layer_count != 0U ||
        semantic_root_backdrop_layer_count != 0U;
    const bool semantic_partial_replay_supported =
        ((!semantic_has_materialized_layers && !semantic_has_state_masks) ||
            band_cull_active) &&
        !semantic_destination_sampling_active && semantic_3d_draw_count == 0U;
    const bool semantic_partial_damage_active =
        damage_requested && semantic_partial_replay_supported;
    const bool semantic_preserve_target_active =
        preserve_requested &&
        (!damage_requested || semantic_partial_damage_active);
    semantic_scissor semantic_frame_damage{
        presentation.viewport_x,
        presentation.viewport_y,
        presentation.viewport_width,
        presentation.viewport_height,
        true};
    if (semantic_partial_damage_active) {
        semantic_frame_damage = semantic::resolve_semantic_damage_scissor(
            {frame->damage_x, frame->damage_y,
                frame->damage_width, frame->damage_height},
            presentation);
    }
    std::uint64_t semantic_destination_frame_bytes = 0U;
    std::uint64_t semantic_advanced_output_bytes = 0U;
    std::uint64_t semantic_advanced_source_bytes = 0U;
    const bool invalid_destination_pool =
        (semantic_destination_sampling_active &&
            !texture_bytes(
                frame->width,
                frame->height,
                1U,
                semantic_destination_frame_bytes)) ||
        (semantic_advanced_layer_count != 0U &&
            (!texture_bytes(
                std::max(semantic_advanced_target_width, 1U),
                std::max(semantic_advanced_target_height, 1U),
                1U,
                semantic_advanced_output_bytes) ||
             !texture_bytes(
                std::max(semantic_advanced_source_width, 1U),
                std::max(semantic_advanced_source_height, 1U),
                semantic_needs_layer_coverage ? 2U : 1U,
                semantic_advanced_source_bytes))) ||
        semantic_destination_frame_bytes >
            PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES ||
        semantic_advanced_output_bytes >
            PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES -
                semantic_destination_frame_bytes ||
        semantic_advanced_source_bytes >
            PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES -
                semantic_destination_frame_bytes -
                semantic_advanced_output_bytes;
    const std::uint64_t semantic_destination_texture_bytes =
        invalid_destination_pool
            ? std::numeric_limits<std::uint64_t>::max()
            : semantic_destination_frame_bytes +
                semantic_advanced_output_bytes +
                semantic_advanced_source_bytes;
    const bool invalid_layer_pool =
        pooled_layer_bytes > PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES ||
        pooled_cache_bytes >
            PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES - pooled_layer_bytes ||
        pooled_effect_bytes > PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES -
                pooled_layer_bytes - pooled_cache_bytes ||
        pooled_cache_effect_bytes > PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES -
                pooled_layer_bytes - pooled_cache_bytes -
                pooled_effect_bytes ||
        invalid_destination_pool;
    const std::uint64_t retained_layer_base = invalid_layer_pool
        ? std::numeric_limits<std::uint64_t>::max()
        : pooled_layer_bytes + pooled_cache_bytes + pooled_effect_bytes +
            pooled_cache_effect_bytes +
            semantic_destination_texture_bytes;
    const bool invalid_mask_pool = invalid_layer_pool ||
        semantic_layer_coverage_texture_bytes >
            PROGPU_NATIVE_SCENE_MAX_LAYER_BYTES - retained_layer_base;
    const std::uint64_t retained_layer_bytes = invalid_mask_pool
        ? std::numeric_limits<std::uint64_t>::max()
        : retained_layer_base +
            semantic_layer_coverage_texture_bytes;
    const std::uint64_t semantic_brush_bytes =
        semantic_brush_page.brushes.size() *
            sizeof(progpu_native_scene_brush);
    const std::uint64_t semantic_gradient_stop_bytes =
        semantic_brush_page.gradient_stops.size() *
            sizeof(progpu_native_scene_gradient_stop);
    const std::uint64_t semantic_text_style_bytes =
        semantic_text_style_page.styles.size() *
            sizeof(progpu_native_scene_text_style);
    const std::uint64_t semantic_material_bytes =
        semantic_brush_bytes + semantic_gradient_stop_bytes +
            semantic_text_style_bytes;
    // Glyph resources are flattened into one native raster page. If any outline
    // needs the horizontal snapshot, its allocation spans the complete page,
    // including vector outlines from other resources. Budget that actual second
    // buffer once, independently of source resource ordering or duplication.
    if (semantic_has_binary_glyphs && !compilation_budget.add(
            0U, 0U, 0U, semantic_glyph_coverage_bytes)) {
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The semantic binary glyph snapshot exceeds the aggregate compilation budget.");
    }
    const std::uint64_t compiled_payload_bytes =
        compilation_budget.total_bytes();
    const bool invalid_compiled_materials =
        semantic_material_bytes > semantic_max_total_compiled_bytes ||
        compiled_payload_bytes >
            semantic_max_total_compiled_bytes - semantic_material_bytes;
    const std::uint64_t compiled_bytes = invalid_compiled_materials
        ? std::numeric_limits<std::uint64_t>::max()
        : compiled_payload_bytes + semantic_material_bytes;
    if (invalid_compiled_materials || invalid_layer_pool ||
        semantic_all_effect_uniform_bytes >
            semantic_max_total_compiled_bytes - compiled_bytes ||
        std::max(layer_budget.peak_bytes, retained_layer_bytes) >
            semantic_max_total_compiled_bytes - compiled_bytes -
                semantic_all_effect_uniform_bytes) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The semantic scene exceeds the combined layer, effect, and compiled-payload budget.");
    }

    if (semantic_path_count > (1U << 20U) ||
        semantic_path_segment_count > (1U << 24U) ||
        semantic_path_boolean_node_count > (1U << 22U) ||
        semantic_path_count >
            std::numeric_limits<std::uint32_t>::max() / 6U) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The aggregate semantic path page exceeds the native safety bound.");
    }
    if (semantic_glyph_outline_count > (1U << 20U) ||
        semantic_glyph_segment_count > (1U << 24U) ||
        semantic_glyph_count > (1U << 24U) ||
        semantic_glyph_count >
            std::numeric_limits<std::uint32_t>::max()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The aggregate semantic glyph page exceeds the native safety bound.");
    }
    if (semantic_color_glyph_bitmap_count > (1U << 20U) ||
        semantic_color_glyph_pixel_bytes >
            PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The aggregate semantic color-glyph page exceeds the native safety bound.");
    }

    if (capture_cpu_stages) cpu_preflight_end = cpu_clock::now();
    if (semantic_glyph_paint_count != 0U && !semantic::admit_glyph_paint_storage(*engine,
            static_cast<std::uint64_t>(semantic_glyph_paint_count) * sizeof(progpu_native_scene_glyph_paint)))
        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED,
            "The actual device cannot bind the original hinted paint page.");

    std::uint64_t semantic_brush_upload_bytes = 0U;
    std::uint64_t semantic_gradient_stop_upload_bytes = 0U;
    std::uint64_t semantic_text_style_upload_bytes = 0U;
    std::uint64_t semantic_color_glyph_upload_bytes = 0U;
    if (semantic_analytic_draw_count != 0U ||
        semantic_path_draw_count != 0U || semantic_glyph_paint_count != 0U) {
        const bool has_vector_work =
            semantic_analytic_draw_count != 0U || semantic_path_draw_count != 0U;
        if (has_vector_work
                ? engine->analytic_pipeline == nullptr &&
                    !create_analytic_pipeline(*engine)
                : !create_analytic_resources(*engine)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic retained-brush pipeline could not be created.");
        }
        if (!ensure_analytic_material_buffers(
                *engine,
                semantic_brush_bytes,
                semantic_gradient_stop_bytes)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The semantic retained-brush GPU page could not be allocated.");
        }
        std::uint64_t effective_brush_hash = compiled.hashes.brush;
        if (trusted_stream && semantic_brush_bytes <= 65536U &&
            semantic_gradient_stop_bytes <= 65536U) {
            std::uint64_t h = 14695981039346656037ULL;
            h = append_content_hash64(
                h,
                semantic_brush_page.brushes.data(),
                static_cast<std::size_t>(semantic_brush_bytes));
            h = append_content_hash64(
                h,
                semantic_brush_page.gradient_stops.data(),
                static_cast<std::size_t>(semantic_gradient_stop_bytes));
            effective_brush_hash = h == 0U ? 1U : h;
        }
        if ((compiled.analytic_material_owner_hash !=
                effective_brush_hash ||
            compiled.analytic_material_owner_hash == 0U) &&
            engine->semantic_compile_only) {
            // A retained group's: written when its own buffers are drawn.
            compiled.own_brushes_pending = true;
        } else if (compiled.analytic_material_owner_hash !=
                effective_brush_hash ||
            compiled.analytic_material_owner_hash == 0U) {
            wgpuQueueWriteBuffer(
                engine->queue,
                compiled.analytic_brush_buffer,
                0U,
                semantic_brush_page.brushes.data(),
                semantic_brush_bytes);
            wgpuQueueWriteBuffer(
                engine->queue,
                compiled.analytic_gradient_buffer,
                0U,
                semantic_brush_page.gradient_stops.data(),
                semantic_gradient_stop_bytes);
            compiled.analytic_material_owner_hash =
                effective_brush_hash;
            semantic_brush_upload_bytes = semantic_brush_bytes;
            semantic_gradient_stop_upload_bytes =
                semantic_gradient_stop_bytes;
        }
    }
    if (semantic_has_styled_glyphs) {
        if (!create_glyph_resources(*engine, semantic_has_vector_glyphs)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic retained text-style pipeline could not be created.");
        }
        if (!ensure_text_style_buffer(
                *engine,
                semantic_text_style_bytes)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The semantic retained text-style GPU page could not be allocated.");
        }
        std::uint64_t effective_style_hash = compiled.hashes.text_style;
        if (trusted_stream && semantic_text_style_bytes <= 65536U) {
            std::uint64_t h = 14695981039346656037ULL;
            h = append_content_hash64(
                h,
                semantic_text_style_page.styles.data(),
                static_cast<std::size_t>(semantic_text_style_bytes));
            effective_style_hash = h == 0U ? 1U : h;
        }
        if ((compiled.text_style_owner_hash !=
                effective_style_hash ||
            compiled.text_style_owner_hash == 0U) &&
            engine->semantic_compile_only) {
            compiled.own_styles_pending = true;
        } else if (compiled.text_style_owner_hash !=
                effective_style_hash ||
            compiled.text_style_owner_hash == 0U) {
            wgpuQueueWriteBuffer(
                engine->queue,
                compiled.text_style_buffer,
                0U,
                semantic_text_style_page.styles.data(),
                semantic_text_style_bytes);
            compiled.text_style_owner_hash =
                effective_style_hash;
            semantic_text_style_upload_bytes = semantic_text_style_bytes;
        }
    }

    auto analytic_replay_hash = semantic::presentation_content_hash(compiled.hashes.analytic, *frame, presentation);
    auto path_replay_hash = semantic::presentation_content_hash(compiled.hashes.path, *frame, presentation);
    auto glyph_replay_hash = semantic::presentation_content_hash(compiled.hashes.glyph, *frame, presentation);
    auto image_replay_hash = semantic::presentation_content_hash(compiled.hashes.image, *frame, presentation);
    auto semantic_bundle_replay_hash = semantic::presentation_content_hash(engine->semantic_scene_hash, *frame, presentation);
    semantic_bundle_replay_hash = append_content_hash64(
        semantic_bundle_replay_hash,
        &semantic_partial_damage_active,
        sizeof(semantic_partial_damage_active));
    if (semantic_partial_damage_active) {
        const std::array damage_identity{
            semantic_frame_damage.x,
            semantic_frame_damage.y,
            semantic_frame_damage.width,
            semantic_frame_damage.height};
        semantic_bundle_replay_hash = append_content_hash64(
            semantic_bundle_replay_hash,
            damage_identity.data(),
            sizeof(damage_identity));
        if (band_cull_active) {
            analytic_replay_hash = append_content_hash64(
                analytic_replay_hash, damage_identity.data(), sizeof(damage_identity));
            path_replay_hash = append_content_hash64(
                path_replay_hash, damage_identity.data(), sizeof(damage_identity));
            glyph_replay_hash = append_content_hash64(
                glyph_replay_hash, damage_identity.data(), sizeof(damage_identity));
            image_replay_hash = append_content_hash64(
                image_replay_hash, damage_identity.data(), sizeof(damage_identity));
        }
    }
    // The glyph instances name tiles of one epoch of the atlas cache, and the
    // recorded commands the atlas bind group: another compiled scene (a retained
    // group's, or one kept for another target) may have cleared the atlas or
    // replaced its texture since this one was prepared.
    const bool semantic_glyph_atlas_current = semantic_glyph_draw_count == 0U ||
        (compiled.glyph_atlas_epoch == engine->glyph_atlas_cache.epoch() &&
            compiled.glyph_atlas_bind_group == engine->text_atlas_bind_group);
    // The same for the path vertices and the path atlas.
    const bool semantic_path_atlas_current = semantic_path_draw_count == 0U ||
        (compiled.path_atlas_epoch == engine->path_atlas_cache.epoch() &&
            compiled.path_atlas_bind_group == engine->path_atlas_bind_group);
    const bool semantic_render_bundle_hit =
        semantic_glyph_atlas_current && semantic_path_atlas_current &&
        compiled.render_bundle_valid &&
        compiled.render_bundle_scene_hash ==
            semantic_bundle_replay_hash &&
        compiled.render_bundle_dpi_scale == frame->dpi_scale &&
        compiled.render_bundle_width == frame->width &&
        compiled.render_bundle_height == frame->height &&
        (!compiled.render_bundle_uses_layer_vertices ||
            (compiled.render_bundle_layer_vertex_generation == engine->semantic_layer_vertex_generation &&
             compiled.render_bundle_layer_allocation_count == engine->semantic_layer_allocation_count)) &&
        (semantic_path_draw_count == 0U ||
            compiled.path_gpu_scene_hash ==
                path_replay_hash) &&
        (semantic_glyph_draw_count == 0U ||
            compiled.glyph_gpu_scene_hash ==
                glyph_replay_hash);
    if (!semantic_render_bundle_hit) {
        engine->release_semantic_render_bundle();
    }

    std::uint64_t semantic_analytic_vertex_upload_bytes = 0U;
    std::uint64_t semantic_analytic_index_upload_bytes = 0U;
    auto& semantic_analytic_page = compiled.analytic_cache;
    auto& semantic_path_page = compiled.path_cache;
    auto& semantic_glyph_page = compiled.glyph_cache;
    auto& semantic_image_page = compiled.image_cache;
    bool semantic_analytic_page_hit =
        semantic_analytic_draw_count != 0U &&
        semantic_analytic_page.cache_valid &&
        semantic_analytic_page.scene_hash ==
            analytic_replay_hash &&
        semantic_analytic_page.dpi_scale == frame->dpi_scale &&
        semantic_analytic_page.target_width == frame->width &&
        semantic_analytic_page.target_height == frame->height &&
        semantic_analytic_page.draws.size() ==
            semantic_analytic_draw_count;
    bool semantic_path_page_hit =
        semantic_path_draw_count != 0U &&
        semantic_path_page.cache_valid &&
        semantic_path_page.scene_hash == path_replay_hash &&
        semantic_path_page.dpi_scale == frame->dpi_scale &&
        semantic_path_page.target_width == frame->width &&
        semantic_path_page.target_height == frame->height &&
        semantic_path_page.boolean_nodes.size() ==
            semantic_path_boolean_node_count &&
        semantic_path_page.draws.size() == semantic_path_draw_count;
    bool semantic_glyph_page_hit =
        semantic_glyph_draw_count != 0U &&
        semantic_glyph_page.cache_valid &&
        semantic_glyph_page.scene_hash == glyph_replay_hash &&
        semantic_glyph_page.dpi_scale == frame->dpi_scale &&
        semantic_glyph_page.target_width == frame->width &&
        semantic_glyph_page.target_height == frame->height &&
        semantic_glyph_page.style_indices.size() == semantic_glyph_count &&
        semantic_glyph_page.paint_indices.size() == semantic_glyph_count &&
        semantic_glyph_page.rendering_modes.size() == semantic_glyph_count &&
        semantic_glyph_page.paints.size() == semantic_glyph_paint_count &&
        semantic_glyph_page.paint_resources.size() == semantic_glyph_paint_count &&
        semantic_glyph_page.color_bitmap_indices.size() ==
            semantic_glyph_count &&
        semantic_glyph_page.color_bitmaps.size() ==
            semantic_color_glyph_bitmap_count &&
        semantic_glyph_page.draws.size() == semantic_glyph_draw_count;
    bool semantic_image_page_hit =
        semantic_image_draw_count != 0U &&
        semantic_image_page.cache_valid &&
        semantic_image_page.scene_hash == image_replay_hash &&
        semantic_image_page.dpi_scale == frame->dpi_scale &&
        semantic_image_page.target_width == frame->width &&
        semantic_image_page.target_height == frame->height &&
        semantic_image_page.draws.size() == semantic_image_draw_count;
    bool inline_clips_rebuilt = false;
    struct inline_mask_cache_entry {
        bool valid = false;
        std::uint32_t count = 0U;
        std::array<gpu_mask_sampling_uniforms, 4U> uniforms{};
    };
    std::unordered_map<std::uint64_t, inline_mask_cache_entry> inline_mask_cache;
    std::unordered_map<std::uint64_t, std::uint32_t> inline_clip_content_cache;
    if (can_use_fast_instanced) {
        const bool need_analytic = semantic_analytic_draw_count != 0U && !semantic_analytic_page_hit;
        const bool need_path = semantic_path_draw_count != 0U && !semantic_path_page_hit;
        const bool need_glyph = semantic_glyph_draw_count != 0U && !semantic_glyph_page_hit;
        const bool need_image = semantic_image_draw_count != 0U && !semantic_image_page_hit;
        const bool any_page_hit =
            semantic_analytic_page_hit || semantic_path_page_hit ||
            semantic_glyph_page_hit || semantic_image_page_hit;
        if (compiled.inline_analytic_clips.empty()) {
            compiled.inline_analytic_clips.assign(1U, gpu_mask_sampling_uniforms{});
            inline_clips_rebuilt = true;
        } else if (need_analytic || need_path || need_glyph || need_image) {
            // Preserve existing clip indices during incremental single-page updates so unrelated
            // cached pages (e.g. color glyphs on an image update) are never invalidated; only
            // reset the table on a full rebuild or when the incremental clip table exceeds 512.
            if (!any_page_hit || compiled.inline_analytic_clips.size() > 512U) {
                if (compiled.inline_analytic_clips.size() > 1U && any_page_hit) {
                    semantic_analytic_page_hit = false;
                    semantic_path_page_hit = false;
                    semantic_glyph_page_hit = false;
                    semantic_image_page_hit = false;
                }
                compiled.inline_analytic_clips.assign(1U, gpu_mask_sampling_uniforms{});
                inline_clips_rebuilt = true;
            }
        }
    }
    const auto try_get_command_pixel_bounds = [&](
        const progpu_native_scene_command& cmd,
        const progpu_native_scene_state& st,
        const semantic_scissor& target_extent,
        const progpu_native_scene_presentation& pres,
        double margin_px,
        double out_bounds[4]) noexcept -> bool {
        if (compiled.late_translation ||
            cmd.bounds_width <= 0.0F || cmd.bounds_height <= 0.0F) {
            return false;
        }
        const double lx0 = static_cast<double>(cmd.bounds_x);
        const double ly0 = static_cast<double>(cmd.bounds_y);
        const double lx1 = lx0 + static_cast<double>(cmd.bounds_width);
        const double ly1 = ly0 + static_cast<double>(cmd.bounds_height);
        const auto& t = st.transform;
        const bool identity_xform =
            t.m11 == 1.0F && t.m12 == 0.0F &&
            t.m21 == 0.0F && t.m22 == 1.0F &&
            t.m31 == 0.0F && t.m32 == 0.0F;
        double min_x = lx0;
        double max_x = lx1;
        double min_y = ly0;
        double max_y = ly1;
        if (!identity_xform) {
            const double m11 = static_cast<double>(t.m11);
            const double m12 = static_cast<double>(t.m12);
            const double m21 = static_cast<double>(t.m21);
            const double m22 = static_cast<double>(t.m22);
            const double m31 = static_cast<double>(t.m31);
            const double m32 = static_cast<double>(t.m32);
            const double xs[4] = {
                lx0 * m11 + ly0 * m21 + m31,
                lx1 * m11 + ly0 * m21 + m31,
                lx0 * m11 + ly1 * m21 + m31,
                lx1 * m11 + ly1 * m21 + m31,
            };
            const double ys[4] = {
                lx0 * m12 + ly0 * m22 + m32,
                lx1 * m12 + ly0 * m22 + m32,
                lx0 * m12 + ly1 * m22 + m32,
                lx1 * m12 + ly1 * m22 + m32,
            };
            min_x = std::min({min_x, xs[0], xs[1], xs[2], xs[3]});
            max_x = std::max({max_x, xs[0], xs[1], xs[2], xs[3]});
            min_y = std::min({min_y, ys[0], ys[1], ys[2], ys[3]});
            max_y = std::max({max_y, ys[0], ys[1], ys[2], ys[3]});
        }
        out_bounds[0] = static_cast<double>(pres.viewport_x) +
            min_x * pres.dpi_scale_x - static_cast<double>(target_extent.x) - margin_px;
        out_bounds[1] = static_cast<double>(pres.viewport_y) +
            min_y * pres.dpi_scale_y - static_cast<double>(target_extent.y) - margin_px;
        out_bounds[2] = static_cast<double>(pres.viewport_x) +
            max_x * pres.dpi_scale_x - static_cast<double>(target_extent.x) + margin_px;
        out_bounds[3] = static_cast<double>(pres.viewport_y) +
            max_y * pres.dpi_scale_y - static_cast<double>(target_extent.y) + margin_px;
        return std::isfinite(out_bounds[0]) && std::isfinite(out_bounds[1]) &&
            std::isfinite(out_bounds[2]) && std::isfinite(out_bounds[3]);
    };
    const auto clip_uniform_always_opaque_for_bounds = [](
        const gpu_mask_sampling_uniforms& u,
        const double target_bounds[4]) noexcept -> bool {
        if (u.options[1] != 1.0F) {
            return false;
        }
        if (u.options[0] == 5.0F) {
            if (u.coordinate0[0] == 1.0F && u.coordinate0[1] == 0.0F && u.coordinate0[2] == 0.0F &&
                u.coordinate1[0] == 0.0F && u.coordinate1[1] == 1.0F && u.coordinate1[2] == 0.0F) {
                return target_bounds[0] >= static_cast<double>(u.bounds[0]) + 1.0 &&
                    target_bounds[1] >= static_cast<double>(u.bounds[1]) + 1.0 &&
                    target_bounds[2] <= static_cast<double>(u.bounds[2]) - 1.0 &&
                    target_bounds[3] <= static_cast<double>(u.bounds[3]) - 1.0;
            }
            return false;
        }
        if (u.options[0] < 2.5F &&
            u.coordinate0[1] == 0.0F && u.coordinate1[0] == 0.0F &&
            u.coordinate0[0] > 0.0F && u.coordinate1[1] > 0.0F) {
            const double c0x = static_cast<double>(u.coordinate0[0]);
            const double c0z = static_cast<double>(u.coordinate0[2]);
            const double c1y = static_cast<double>(u.coordinate1[1]);
            const double c1z = static_cast<double>(u.coordinate1[2]);
            const double lx0 = target_bounds[0] * c0x + c0z;
            const double lx1 = target_bounds[2] * c0x + c0z;
            const double ly0 = target_bounds[1] * c1y + c1z;
            const double ly1 = target_bounds[3] * c1y + c1z;
            const double max_rx = static_cast<double>(std::max({
                u.corner_radii_x[0], u.corner_radii_x[1], u.corner_radii_x[2], u.corner_radii_x[3]}));
            const double max_ry = static_cast<double>(std::max({
                u.corner_radii_y[0], u.corner_radii_y[1], u.corner_radii_y[2], u.corner_radii_y[3]}));
            const double bx0 = static_cast<double>(u.bounds[0]);
            const double by0 = static_cast<double>(u.bounds[1]);
            const double bx1 = static_cast<double>(u.bounds[2]);
            const double by1 = static_cast<double>(u.bounds[3]);
            const bool inside_edges =
                lx0 >= bx0 + c0x && lx1 <= bx1 - c0x &&
                ly0 >= by0 + c1y && ly1 <= by1 - c1y;
            if (!inside_edges) {
                return false;
            }
            const bool clear_corners_x = lx0 >= bx0 + max_rx && lx1 <= bx1 - max_rx;
            const bool clear_corners_y = ly0 >= by0 + max_ry && ly1 <= by1 - max_ry;
            return clear_corners_x || clear_corners_y;
        }
        return false;
    };
    const auto clip_uniform_contained_in_scissor = [](
        const gpu_mask_sampling_uniforms& u,
        const semantic_scissor& sc,
        const semantic_scissor& target_extent) noexcept -> bool {
        const double ox = static_cast<double>(target_extent.x);
        const double oy = static_cast<double>(target_extent.y);
        const double sx0 = static_cast<double>(sc.x) + ox;
        const double sy0 = static_cast<double>(sc.y) + oy;
        const double sx1 = sx0 + static_cast<double>(sc.width);
        const double sy1 = sy0 + static_cast<double>(sc.height);
        if (u.options[0] == 5.0F) {
            if (u.coordinate0[0] == 1.0F && u.coordinate0[1] == 0.0F && u.coordinate0[2] == 0.0F &&
                u.coordinate1[0] == 0.0F && u.coordinate1[1] == 1.0F && u.coordinate1[2] == 0.0F) {
                return static_cast<double>(u.bounds[0]) >= sx0 &&
                    static_cast<double>(u.bounds[1]) >= sy0 &&
                    static_cast<double>(u.bounds[2]) <= sx1 &&
                    static_cast<double>(u.bounds[3]) <= sy1;
            }
            return false;
        }
        if (u.options[0] < 2.5F &&
            u.coordinate0[1] == 0.0F && u.coordinate1[0] == 0.0F &&
            u.coordinate0[0] > 0.0F && u.coordinate1[1] > 0.0F) {
            const double inv_c0x = 1.0 / static_cast<double>(u.coordinate0[0]);
            const double inv_c1y = 1.0 / static_cast<double>(u.coordinate1[1]);
            // Rounded mask AA reaches 0.0 at edge >= +0.5 px; any pixel center outside
            // integer scissor [sx0, sx1) is >= 0.5 px outside [bounds.x, bounds.z].
            const double outer_x0 = (static_cast<double>(u.bounds[0]) - static_cast<double>(u.coordinate0[2])) * inv_c0x;
            const double outer_y0 = (static_cast<double>(u.bounds[1]) - static_cast<double>(u.coordinate1[2])) * inv_c1y;
            const double outer_x1 = (static_cast<double>(u.bounds[2]) - static_cast<double>(u.coordinate0[2])) * inv_c0x;
            const double outer_y1 = (static_cast<double>(u.bounds[3]) - static_cast<double>(u.coordinate1[2])) * inv_c1y;
            return outer_x0 >= sx0 && outer_y0 >= sy0 && outer_x1 <= sx1 && outer_y1 <= sy1;
        }
        return false;
    };
    const auto resolve_inline_clip = [&](
        const progpu_native_scene_state& state,
        const semantic_scissor& target_extent,
        const progpu_native_scene_presentation& target_presentation,
        const semantic_scissor* inline_scissor,
        std::uint32_t& out_clip_packed,
        const progpu_native_scene_command* draw_command = nullptr) -> bool {
        out_clip_packed = 0U;
        if (!can_use_fast_instanced) {
            return false;
        }
        const bool has_mask = (state.flags & PROGPU_NATIVE_SCENE_STATE_MASK) != 0U &&
            state.mask_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX;
        const bool has_scissor = inline_scissor != nullptr;
        if (!has_mask && !has_scissor) {
            return true;
        }
        double target_draw_bounds[4] = {};
        bool has_draw_bounds = false;
        if (draw_command != nullptr &&
            try_get_command_pixel_bounds(
                *draw_command, state, target_extent, target_presentation, 2.0, target_draw_bounds)) {
            target_draw_bounds[0] += static_cast<double>(target_extent.x);
            target_draw_bounds[1] += static_cast<double>(target_extent.y);
            target_draw_bounds[2] += static_cast<double>(target_extent.x);
            target_draw_bounds[3] += static_cast<double>(target_extent.y);
            has_draw_bounds = true;
        }
        std::array<gpu_mask_sampling_uniforms, 5U> clip_uniforms{};
        std::uint32_t clip_count = 0U;
        bool scissor_redundant = false;
        if (has_mask) {
            std::uint64_t mask_key = 14695981039346656037ULL;
            const auto mix = [&](std::uint32_t v) noexcept {
                mask_key = (mask_key ^ static_cast<std::uint64_t>(v)) * 1099511628211ULL;
            };
            mix(state.mask_resource_index);
            mix(target_extent.x);
            mix(target_extent.y);
            mix(target_extent.width);
            mix(target_extent.height);
            mix(target_presentation.viewport_x);
            mix(target_presentation.viewport_y);
            mix(target_presentation.viewport_width);
            mix(target_presentation.viewport_height);
            auto it = inline_mask_cache.find(mask_key);
            if (it == inline_mask_cache.end()) {
                inline_mask_cache_entry entry{};
                const auto mask_resource = read_resource(state.mask_resource_index);
                if (create_inline_analytic_mask_uniforms(
                        bytes,
                        mask_resource,
                        target_extent,
                        frame->dpi_scale,
                        target_presentation,
                        entry.uniforms,
                        entry.count) &&
                    entry.count != 0U && entry.count <= 4U) {
                    entry.valid = true;
                }
                it = inline_mask_cache.emplace(mask_key, entry).first;
            }
            if (!it->second.valid) {
                return false;
            }
            for (std::uint32_t ci = 0U; ci < it->second.count; ++ci) {
                const auto& u = it->second.uniforms[ci];
                if (has_draw_bounds && clip_uniform_always_opaque_for_bounds(u, target_draw_bounds)) {
                    continue;
                }
                if (has_scissor && !scissor_redundant &&
                    clip_uniform_contained_in_scissor(u, *inline_scissor, target_extent)) {
                    scissor_redundant = true;
                }
                clip_uniforms[clip_count++] = u;
            }
        }
        if (has_scissor && !scissor_redundant) {
            gpu_mask_sampling_uniforms sc_uniform{};
            sc_uniform.bounds[0] = static_cast<float>(inline_scissor->x);
            sc_uniform.bounds[1] = static_cast<float>(inline_scissor->y);
            sc_uniform.bounds[2] = static_cast<float>(inline_scissor->x + inline_scissor->width);
            sc_uniform.bounds[3] = static_cast<float>(inline_scissor->y + inline_scissor->height);
            sc_uniform.options[0] = 6.0F;
            sc_uniform.options[1] = 1.0F;
            clip_uniforms[clip_count++] = sc_uniform;
        }
        if (clip_count == 0U) {
            out_clip_packed = 0U;
            return true;
        }
        if (clip_count > 5U) {
            return false;
        }
        std::uint64_t content_hash = append_content_hash64(
            14695981039346656037ULL ^ static_cast<std::uint64_t>(clip_count),
            clip_uniforms.data(),
            static_cast<std::size_t>(clip_count) * sizeof(gpu_mask_sampling_uniforms));
        if (const auto cit = inline_clip_content_cache.find(content_hash);
            cit != inline_clip_content_cache.end()) {
            const std::uint32_t existing = cit->second;
            const std::uint32_t existing_count = existing >> 24U;
            const std::uint32_t existing_base = existing & 0x00FFFFFFU;
            if (existing_count == clip_count &&
                existing_base + clip_count <= compiled.inline_analytic_clips.size() &&
                std::memcmp(
                    compiled.inline_analytic_clips.data() + existing_base,
                    clip_uniforms.data(),
                    static_cast<std::size_t>(clip_count) * sizeof(gpu_mask_sampling_uniforms)) == 0) {
                out_clip_packed = existing;
                return true;
            }
        }
        // On incremental updates where existing clips were preserved, scan for an identical
        // clip sequence before appending so repeated partial updates do not grow the table.
        if (!inline_clips_rebuilt &&
            compiled.inline_analytic_clips.size() >= 1U + static_cast<std::size_t>(clip_count)) {
            const std::size_t limit =
                compiled.inline_analytic_clips.size() - static_cast<std::size_t>(clip_count);
            for (std::size_t existing_base = 1U; existing_base <= limit; ++existing_base) {
                if (std::memcmp(
                        compiled.inline_analytic_clips.data() + existing_base,
                        clip_uniforms.data(),
                        static_cast<std::size_t>(clip_count) * sizeof(gpu_mask_sampling_uniforms)) == 0) {
                    const std::uint32_t existing =
                        (clip_count << 24U) | static_cast<std::uint32_t>(existing_base);
                    inline_clip_content_cache[content_hash] = existing;
                    out_clip_packed = existing;
                    return true;
                }
            }
        }
        if (compiled.inline_analytic_clips.size() + clip_count >= 0x00FFFFFFU) {
            return false;
        }
        const std::uint32_t base =
            static_cast<std::uint32_t>(compiled.inline_analytic_clips.size());
        for (std::uint32_t ci = 0U; ci < clip_count; ++ci) {
            compiled.inline_analytic_clips.push_back(clip_uniforms[ci]);
        }
        inline_clips_rebuilt = true;
        const std::uint32_t packed = (clip_count << 24U) | base;
        inline_clip_content_cache[content_hash] = packed;
        out_clip_packed = packed;
        return true;
    };
    const auto resolve_pass_scissor = [&](
        const semantic_scissor& target_extent,
        const progpu_native_scene_presentation& target_presentation) noexcept {
        progpu_native_scene_state unclipped{};
        return resolve_semantic_target_scissor(
            unclipped, target_extent, frame->width, frame->height, target_presentation);
    };
    const auto command_contained_in_scissor = [&](
        const progpu_native_scene_command& cmd,
        const progpu_native_scene_state& st,
        const semantic_scissor& sc,
        const semantic_scissor& target_extent,
        const progpu_native_scene_presentation& pres,
        double margin_px) noexcept -> bool {
        if (!sc.drawable) {
            return false;
        }
        double bounds[4] = {};
        if (!try_get_command_pixel_bounds(cmd, st, target_extent, pres, margin_px, bounds)) {
            return false;
        }
        return bounds[0] >= static_cast<double>(sc.x) &&
            bounds[1] >= static_cast<double>(sc.y) &&
            bounds[2] <= static_cast<double>(sc.x + sc.width) &&
            bounds[3] <= static_cast<double>(sc.y + sc.height);
    };
    if (semantic_analytic_draw_count != 0U &&
        !semantic_analytic_page_hit) {
        std::vector<semantic_analytic_draw> compiled_draws;
        std::vector<std::uint8_t> compiled_draw_fast_kind;
        std::vector<std::uint32_t> compiled_draw_fast_index;
        std::vector<semantic_solid_box_draw> compiled_solid_box_draws;
        std::vector<semantic_stroke_draw> compiled_stroke_draws;
        compiled.solid_box_instances.clear();
        compiled.stroke_instances.clear();
        // A prepared analytic primitive of the command being compiled, with its
        // pixel-aligned bounds when it is an opaque pixel-aligned rectangle.
        struct analytic_family_rectangle {
            progpu_native_analytic_primitive primitive{};
            std::uint32_t brush_index = 0U;
            float brush_opacity = 1.0F;
            bool aligned = false;
            float left = 0.0F;
            float top = 0.0F;
            float right = 0.0F;
            float bottom = 0.0F;
        };
        std::vector<analytic_family_rectangle> analytic_family_scratch;
        try {
            compiled_draws.reserve(semantic_analytic_draw_count);
            compiled_draw_fast_kind.reserve(semantic_analytic_draw_count);
            compiled_draw_fast_index.reserve(semantic_analytic_draw_count);
            compiled.vertices.clear();
            compiled.indices.clear();
            if (!can_use_fast_instanced) {
                compiled.vertices.reserve(static_cast<std::size_t>(
                    semantic_analytic_vertex_bytes /
                        sizeof(progpu::native::vector_vertex)));
                compiled.indices.reserve(static_cast<std::size_t>(
                    semantic_analytic_index_bytes /
                        sizeof(std::uint32_t)));
            }
            compiled.geometry_cache_valid = false;
            compiled.geometry_gpu_cache_valid = false;

            semantic_state_cursor state_cursor(
                bytes, header, presentation.dpi_scale_x, presentation.dpi_scale_y);
            semantic_layer_target_cursor target_cursor(
                bytes,
                frame->width,
                frame->height,
                presentation);
            target_cursor.use_group_pages(&group_plan);
            std::vector<std::array<float, 2U>> stroke_envelope_pts;
            for (const std::uint32_t index : active_analytic_cmds) {
                const auto command = read_command(index);
                const auto target_extent = target_cursor.advance(command);
                const auto source_state = state_cursor.advance(command);
                const auto state = localize_semantic_state(
                    source_state, target_extent, target_cursor.current_presentation(), frame->dpi_scale);
                if (command.kind !=
                        PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC &&
                    command.kind !=
                        PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY &&
                    command.kind !=
                        PROGPU_NATIVE_SCENE_COMMAND_DRAW_POINT_BATCH &&
                    command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH &&
                    command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE &&
                    command.kind !=
                        PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH) {
                    continue;
                }
                const auto resource = read_resource(command.resource_index);
                const std::size_t vertex_start = compiled.vertices.size();
                const std::size_t index_start = compiled.indices.size();
                auto family = semantic_analytic_family::general;
                std::uint8_t fast_kind = 0U;
                std::uint32_t fast_index = 0U;
                if (command.kind ==
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC) {
                    const std::size_t primitive_count = resource.payload_size /
                        sizeof(progpu_native_analytic_primitive);
                    // The family of the draw: every primitive a solid-brush
                    // fill of a box or circular rounded box (solid box), an
                    // opaque pixel-aligned rectangle (opaque), or a solid /
                    // gradient fill of a box or circular rounded box (gradient_box).
                    bool solid_box = primitive_count != 0U;
                    bool gradient_box = primitive_count != 0U;
                    bool fast_box = can_use_fast_instanced && primitive_count != 0U;
                    bool opaque = solid_box;
                    analytic_family_scratch.clear();
                    for (std::size_t primitive_index = 0U;
                         primitive_index < primitive_count;
                         ++primitive_index) {
                        progpu_native_analytic_primitive primitive{};
                        std::memcpy(
                            &primitive,
                            bytes + resource.payload_offset +
                                primitive_index * sizeof(primitive),
                            sizeof(primitive));
                        std::uint32_t brush_index = 0U;
                        const progpu_native_scene_brush* brush = nullptr;
                        if (!resolve_brush(
                                index,
                                command,
                                static_cast<std::uint32_t>(primitive_index),
                                brush_index,
                                brush)) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                                "A validated semantic analytic brush map could not be resolved.");
                        }
                        if (brush == nullptr) {
                            apply_semantic_state(primitive, state);
                        } else {
                            apply_semantic_transform(primitive, state);
                            apply_analytic_material(primitive, *brush);
                        }
                        // The material the fragment program reads at the
                        // primitive's brush index.
                        const auto* material = brush != nullptr
                            ? brush
                            : try_get_packed_brush(
                                semantic_brush_page,
                                brush_index);
                        const bool solid_box_shape = material != nullptr &&
                            material->type == PROGPU_NATIVE_SCENE_BRUSH_SOLID &&
                            primitive.stroke_thickness >= 0.0F &&
                            (primitive.flags & PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED) == 0U &&
                            (primitive.kind == PROGPU_NATIVE_PRIMITIVE_RECTANGLE ||
                                primitive.kind ==
                                    PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE ||
                                primitive.kind ==
                                    PROGPU_NATIVE_PRIMITIVE_ELLIPSE ||
                                (primitive.kind == PROGPU_NATIVE_PRIMITIVE_SHADOW &&
                                    primitive.stroke_thickness > 0.0F));
                        const bool solid_fill = solid_box_shape &&
                            primitive.kind != PROGPU_NATIVE_PRIMITIVE_ELLIPSE &&
                            primitive.kind != PROGPU_NATIVE_PRIMITIVE_SHADOW &&
                            primitive.stroke_thickness == 0.0F;
                        const bool gradient_fill = material != nullptr &&
                            (material->type == PROGPU_NATIVE_SCENE_BRUSH_SOLID ||
                             material->type == PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT ||
                             material->type == PROGPU_NATIVE_SCENE_BRUSH_RADIAL_GRADIENT ||
                             material->type == PROGPU_NATIVE_SCENE_BRUSH_TWO_POINT_CONICAL_GRADIENT ||
                             material->type == PROGPU_NATIVE_SCENE_BRUSH_SWEEP_GRADIENT) &&
                            primitive.stroke_thickness == 0.0F &&
                            (primitive.kind == PROGPU_NATIVE_PRIMITIVE_RECTANGLE ||
                             primitive.kind == PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE);
                        analytic_family_rectangle bounds{};
                        bounds.primitive = primitive;
                        bounds.brush_index = brush_index;
                        bounds.brush_opacity = material != nullptr ? material->opacity : 1.0F;
                        bounds.aligned = solid_fill &&
                            material->opacity == 1.0F &&
                            primitive.color.a == 1.0F &&
                            progpu::native::try_get_pixel_aligned_rectangle(
                                primitive,
                                frame->dpi_scale,
                                bounds.left,
                                bounds.top,
                                bounds.right,
                                bounds.bottom);
                        solid_box = solid_box && solid_fill;
                        gradient_box = gradient_box && gradient_fill;
                        fast_box = fast_box && solid_box_shape;
                        opaque = opaque && bounds.aligned;
                        analytic_family_scratch.push_back(bounds);
                    }
                    // A group that takes its translation late (in the vertex
                    // stage, or in the page) may move by a fraction of a pixel,
                    // so its rectangles are not known to be on pixel bounds.
                    opaque = opaque && !compiled.late_translation;
                    std::uint32_t inline_clip_packed = 0U;
                    const auto draw_scissor = resolve_semantic_target_scissor(
                        source_state, target_extent, frame->width, frame->height, target_cursor.current_presentation());
                    const auto pass_scissor = resolve_pass_scissor(
                        target_extent, target_cursor.current_presentation());
                    const bool needs_inline_scissor =
                        draw_scissor.drawable &&
                        !(draw_scissor == pass_scissor) &&
                        !command_contained_in_scissor(
                            command,
                            source_state,
                            draw_scissor,
                            target_extent,
                            target_cursor.current_presentation(),
                            0.0);
                    const semantic_scissor* inline_scissor_ptr =
                        needs_inline_scissor ? &draw_scissor : nullptr;
                    const bool has_source_mask =
                        (source_state.flags & PROGPU_NATIVE_SCENE_STATE_MASK) != 0U &&
                        source_state.mask_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX;
                    const bool clamp_opaque_to_scissor =
                        fast_box && opaque && inline_scissor_ptr != nullptr && !has_source_mask &&
                        frame->dpi_scale == 1.0F &&
                        target_extent.x == 0U && target_extent.y == 0U &&
                        target_cursor.current_presentation().viewport_x == 0U &&
                        target_cursor.current_presentation().viewport_y == 0U;
                    const semantic_scissor* clip_resolve_scissor =
                        clamp_opaque_to_scissor ? nullptr : inline_scissor_ptr;
                    if (fast_box &&
                        resolve_inline_clip(
                            source_state,
                            target_extent,
                            target_cursor.current_presentation(),
                            clip_resolve_scissor,
                            inline_clip_packed,
                            &command)) {
                        const bool inst_opaque = opaque && inline_clip_packed == 0U;
                        const std::uint32_t first_inst =
                            static_cast<std::uint32_t>(compiled.solid_box_instances.size());
                        float bmin_x = std::numeric_limits<float>::infinity();
                        float bmin_y = std::numeric_limits<float>::infinity();
                        float bmax_x = -std::numeric_limits<float>::infinity();
                        float bmax_y = -std::numeric_limits<float>::infinity();
                        bool all_valid = true;
                        const float clamp_x0 = clamp_opaque_to_scissor
                            ? static_cast<float>(inline_scissor_ptr->x) : 0.0F;
                        const float clamp_y0 = clamp_opaque_to_scissor
                            ? static_cast<float>(inline_scissor_ptr->y) : 0.0F;
                        const float clamp_x1 = clamp_opaque_to_scissor
                            ? static_cast<float>(inline_scissor_ptr->x + inline_scissor_ptr->width) : 0.0F;
                        const float clamp_y1 = clamp_opaque_to_scissor
                            ? static_cast<float>(inline_scissor_ptr->y + inline_scissor_ptr->height) : 0.0F;
                        for (std::size_t primitive_index = 0U;
                             draw_scissor.drawable && primitive_index < primitive_count;
                             ++primitive_index) {
                            const auto& prepared = analytic_family_scratch[primitive_index];
                            const auto& primitive = prepared.primitive;
                            gpu_solid_box_instance inst{};
                            if (inst_opaque) {
                                const float inv_dpi = 1.0F / frame->dpi_scale;
                                float left = prepared.left * inv_dpi;
                                float top = prepared.top * inv_dpi;
                                float right = prepared.right * inv_dpi;
                                float bottom = prepared.bottom * inv_dpi;
                                if (clamp_opaque_to_scissor) {
                                    left = std::max(left, clamp_x0);
                                    top = std::max(top, clamp_y0);
                                    right = std::min(right, clamp_x1);
                                    bottom = std::min(bottom, clamp_y1);
                                    if (!(left < right && top < bottom)) {
                                        continue;
                                    }
                                }
                                const float cx = 0.5F * (left + right);
                                const float cy = 0.5F * (top + bottom);
                                const float hw = 0.5F * (right - left);
                                const float hh = 0.5F * (bottom - top);
                                inst.center_half[0] = cx;
                                inst.center_half[1] = cy;
                                inst.center_half[2] = hw;
                                inst.center_half[3] = hh;
                                inst.axes[0] = 1.0F;
                                inst.axes[1] = 0.0F;
                                inst.axes[2] = 0.0F;
                                inst.axes[3] = 1.0F;
                                inst.color[0] = primitive.color.r;
                                inst.color[1] = primitive.color.g;
                                inst.color[2] = primitive.color.b;
                                inst.color[3] = primitive.color.a * prepared.brush_opacity;
                                inst.radii_tltr = 0U;
                                inst.radii_brbl = 0U;
                                inst.params_packed = 0U;
                                inst.clip_flags = 0U;
                                bmin_x = std::min(bmin_x, left);
                                bmin_y = std::min(bmin_y, top);
                                bmax_x = std::max(bmax_x, right);
                                bmax_y = std::max(bmax_y, bottom);
                            } else {
                                float minimum_scale = 0.0F;
                                if (!progpu::native::try_get_minimum_scale(
                                        primitive.transform, minimum_scale)) {
                                    all_valid = false;
                                    break;
                                }
                                const float hw = primitive.width * 0.5F;
                                const float hh = primitive.height * 0.5F;
                                const float lx = primitive.x + hw;
                                const float ly = primitive.y + hh;
                                const auto& t = primitive.transform;
                                const float cx = t.m11 * lx + t.m21 * ly + t.m31;
                                const float cy = t.m12 * lx + t.m22 * ly + t.m32;
                                const bool is_shadow =
                                    primitive.kind == PROGPU_NATIVE_PRIMITIVE_SHADOW;
                                const float stroke = primitive.stroke_thickness;
                                const float pad = (is_shadow ? stroke * 3.0F : stroke * 0.5F) +
                                    antialias_padding_pixels / minimum_scale;
                                const bool is_ellipse =
                                    primitive.kind == PROGPU_NATIVE_PRIMITIVE_ELLIPSE;
                                const float cr = (primitive.kind == PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE ||
                                        is_shadow)
                                    ? std::clamp(std::abs(primitive.corner_radius), 0.0F, std::min(hw, hh))
                                    : 0.0F;
                                const bool aliased =
                                    (primitive.flags & PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED) != 0U;
                                inst.center_half[0] = cx;
                                inst.center_half[1] = cy;
                                inst.center_half[2] = hw;
                                inst.center_half[3] = hh;
                                inst.axes[0] = t.m11;
                                inst.axes[1] = t.m12;
                                inst.axes[2] = t.m21;
                                inst.axes[3] = t.m22;
                                inst.color[0] = primitive.color.r;
                                inst.color[1] = primitive.color.g;
                                inst.color[2] = primitive.color.b;
                                inst.color[3] = primitive.color.a * prepared.brush_opacity;
                                const std::uint32_t packed_cr = progpu::native::pack_2x16_float(cr, cr);
                                inst.radii_tltr = packed_cr;
                                inst.radii_brbl = packed_cr;
                                inst.params_packed = progpu::native::pack_2x16_float(stroke, pad);
                                inst.clip_flags = inline_clip_packed |
                                    (aliased ? 0x10000000U : 0U) |
                                    (is_ellipse ? 0x40000000U : 0U) |
                                    (is_shadow ? 0x80000000U : 0U);
                                const float ex = (hw + pad) * std::abs(t.m11) + (hh + pad) * std::abs(t.m21);
                                const float ey = (hw + pad) * std::abs(t.m12) + (hh + pad) * std::abs(t.m22);
                                bmin_x = std::min(bmin_x, cx - ex);
                                bmin_y = std::min(bmin_y, cy - ey);
                                bmax_x = std::max(bmax_x, cx + ex);
                                bmax_y = std::max(bmax_y, cy + ey);
                            }
                            compiled.solid_box_instances.push_back(inst);
                        }
                        if (all_valid) {
                            if (inline_scissor_ptr != nullptr && frame->dpi_scale > 0.0F) {
                                const float inv_dpi = 1.0F / frame->dpi_scale;
                                bmin_x = std::max(bmin_x, static_cast<float>(inline_scissor_ptr->x) * inv_dpi);
                                bmin_y = std::max(bmin_y, static_cast<float>(inline_scissor_ptr->y) * inv_dpi);
                                bmax_x = std::min(bmax_x, static_cast<float>(inline_scissor_ptr->x + inline_scissor_ptr->width) * inv_dpi);
                                bmax_y = std::min(bmax_y, static_cast<float>(inline_scissor_ptr->y + inline_scissor_ptr->height) * inv_dpi);
                                if (!(bmin_x < bmax_x && bmin_y < bmax_y)) {
                                    compiled.solid_box_instances.resize(first_inst);
                                }
                            }
                            const std::uint32_t inst_count =
                                static_cast<std::uint32_t>(compiled.solid_box_instances.size()) - first_inst;
                            fast_kind = 1U;
                            fast_index = static_cast<std::uint32_t>(compiled_solid_box_draws.size());
                            compiled_solid_box_draws.push_back({
                                first_inst,
                                inst_count,
                                inst_opaque,
                                {bmin_x, bmin_y},
                                {bmax_x, bmax_y}});
                        } else {
                            compiled.solid_box_instances.resize(first_inst);
                        }
                    }
                    if (fast_kind == 0U) {
                    if (opaque) {
                        family = semantic_analytic_family::opaque;
                    } else if (solid_box) {
                        family = semantic_analytic_family::solid_box;
                    } else if (gradient_box) {
                        family = semantic_analytic_family::gradient_box;
                    }
                    for (std::size_t primitive_index = 0U;
                         primitive_index < primitive_count;
                         ++primitive_index) {
                        const auto& prepared =
                            analytic_family_scratch[primitive_index];
                        const auto& primitive = prepared.primitive;
                        const std::uint32_t brush_index = prepared.brush_index;
                        if (opaque) {
                            if (!progpu::native::append_pixel_aligned_rectangle(
                                    primitive,
                                    frame->dpi_scale,
                                    prepared.left,
                                    prepared.top,
                                    prepared.right,
                                    prepared.bottom,
                                    compiled.vertices,
                                    compiled.indices,
                                    static_cast<float>(brush_index))) {
                                return engine->fail(
                                    PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                                    "A preflighted semantic analytic payload could not be compiled.");
                            }
                            continue;
                        }
                        float minimum_scale = 0.0F;
                        if (!progpu::native::try_get_minimum_scale(
                                primitive.transform,
                                minimum_scale) ||
                            !progpu::native::append_analytic_primitive(
                                primitive,
                                antialias_padding_pixels / minimum_scale,
                                compiled.vertices,
                                compiled.indices,
                                static_cast<float>(brush_index))) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                                "A preflighted semantic analytic payload could not be compiled.");
                        }
                    }
                    if (compiled.late_translation) {
                        // The vertex stage applies the group's translation from
                        // its transform slot, as it applies a static buffer's.
                        for (std::size_t vertex = vertex_start; vertex < compiled.vertices.size(); ++vertex) {
                            compiled.vertices[vertex].shape_type += 200.0F;
                        }
                    }
                    }
                } else if (command.kind ==
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY) {
                    const std::size_t primitive_count = resource.payload_size /
                        sizeof(progpu_native_geometry_primitive);
                    bool fast_rrect4 = can_use_fast_instanced && primitive_count != 0U;
                    std::uint32_t rrect4_clip_packed = 0U;
                    semantic_scissor rrect4_draw_scissor{};
                    const semantic_scissor* rrect4_inline_scissor = nullptr;
                    if (fast_rrect4) {
                        for (std::size_t primitive_index = 0U;
                             primitive_index < primitive_count;
                             ++primitive_index) {
                            progpu_native_geometry_primitive probe{};
                            std::memcpy(
                                &probe,
                                bytes + resource.payload_offset +
                                    primitive_index * sizeof(probe),
                                sizeof(probe));
                            if (probe.kind != PROGPU_NATIVE_GEOMETRY_ROUNDED_RECTANGLE ||
                                (probe.flags & PROGPU_NATIVE_PRIMITIVE_FLAG_EDGE_ALIASED) != 0U ||
                                probe.stroke_thickness < 0.0F) {
                                fast_rrect4 = false;
                                break;
                            }
                            std::uint32_t probe_brush_index = 0U;
                            const progpu_native_scene_brush* probe_brush = nullptr;
                            if (!resolve_brush(
                                    index,
                                    command,
                                    static_cast<std::uint32_t>(primitive_index),
                                    probe_brush_index,
                                    probe_brush)) {
                                fast_rrect4 = false;
                                break;
                            }
                            const auto* material = probe_brush != nullptr
                                ? probe_brush
                                : try_get_packed_brush(semantic_brush_page, probe_brush_index);
                            if (material == nullptr ||
                                material->type != PROGPU_NATIVE_SCENE_BRUSH_SOLID) {
                                fast_rrect4 = false;
                                break;
                            }
                        }
                        if (fast_rrect4) {
                            rrect4_draw_scissor = resolve_semantic_target_scissor(
                                source_state, target_extent, frame->width, frame->height,
                                target_cursor.current_presentation());
                            const auto rrect4_pass_scissor = resolve_pass_scissor(
                                target_extent, target_cursor.current_presentation());
                            const bool rrect4_needs_scissor =
                                rrect4_draw_scissor.drawable &&
                                !(rrect4_draw_scissor == rrect4_pass_scissor) &&
                                !command_contained_in_scissor(
                                    command,
                                    source_state,
                                    rrect4_draw_scissor,
                                    target_extent,
                                    target_cursor.current_presentation(),
                                    0.0);
                            rrect4_inline_scissor =
                                rrect4_needs_scissor ? &rrect4_draw_scissor : nullptr;
                            if (!resolve_inline_clip(
                                    source_state,
                                    target_extent,
                                    target_cursor.current_presentation(),
                                    rrect4_inline_scissor,
                                    rrect4_clip_packed,
                                    &command)) {
                                fast_rrect4 = false;
                            }
                        }
                    }
                    if (fast_rrect4) {
                        const std::uint32_t first_inst =
                            static_cast<std::uint32_t>(compiled.solid_box_instances.size());
                        float bmin_x = std::numeric_limits<float>::infinity();
                        float bmin_y = std::numeric_limits<float>::infinity();
                        float bmax_x = -std::numeric_limits<float>::infinity();
                        float bmax_y = -std::numeric_limits<float>::infinity();
                        bool all_valid = true;
                        for (std::size_t primitive_index = 0U;
                             rrect4_draw_scissor.drawable && primitive_index < primitive_count;
                             ++primitive_index) {
                            progpu_native_geometry_primitive primitive{};
                            std::memcpy(
                                &primitive,
                                bytes + resource.payload_offset +
                                    primitive_index * sizeof(primitive),
                                sizeof(primitive));
                            std::uint32_t brush_index = 0U;
                            const progpu_native_scene_brush* brush = nullptr;
                            if (!resolve_brush(
                                    index,
                                    command,
                                    static_cast<std::uint32_t>(primitive_index),
                                    brush_index,
                                    brush)) {
                                all_valid = false;
                                break;
                            }
                            if (brush == nullptr) {
                                apply_semantic_state(primitive, state);
                            } else {
                                apply_semantic_transform(primitive, state);
                                apply_geometry_material(primitive, *brush);
                            }
                            const auto* material = brush != nullptr
                                ? brush
                                : try_get_packed_brush(semantic_brush_page, brush_index);
                            const float brush_opacity = material != nullptr ? material->opacity : 1.0F;
                            float minimum_scale = 0.0F;
                            if (!progpu::native::try_get_minimum_scale(
                                    primitive.transform, minimum_scale)) {
                                all_valid = false;
                                break;
                            }
                            const float hw = primitive.p1.x * 0.5F;
                            const float hh = primitive.p1.y * 0.5F;
                            const float lx = primitive.p0.x + hw;
                            const float ly = primitive.p0.y + hh;
                            const auto& t = primitive.transform;
                            const float cx = t.m11 * lx + t.m21 * ly + t.m31;
                            const float cy = t.m12 * lx + t.m22 * ly + t.m32;
                            const float stroke = primitive.stroke_thickness;
                            const float pad = stroke * 0.5F +
                                antialias_padding_pixels / minimum_scale;
                            const float max_r = std::min(hw, hh);
                            gpu_solid_box_instance inst{};
                            inst.center_half[0] = cx;
                            inst.center_half[1] = cy;
                            inst.center_half[2] = hw;
                            inst.center_half[3] = hh;
                            inst.axes[0] = t.m11;
                            inst.axes[1] = t.m12;
                            inst.axes[2] = t.m21;
                            inst.axes[3] = t.m22;
                            inst.color[0] = primitive.color.r;
                            inst.color[1] = primitive.color.g;
                            inst.color[2] = primitive.color.b;
                            inst.color[3] = primitive.color.a * brush_opacity;
                            inst.radii_tltr = progpu::native::pack_2x16_float(
                                std::clamp(primitive.p2.x, 0.0F, max_r),
                                std::clamp(primitive.p2.y, 0.0F, max_r));
                            inst.radii_brbl = progpu::native::pack_2x16_float(
                                std::clamp(primitive.p3.x, 0.0F, max_r),
                                std::clamp(primitive.p3.y, 0.0F, max_r));
                            inst.params_packed = progpu::native::pack_2x16_float(stroke, pad);
                            inst.clip_flags = rrect4_clip_packed;
                            const float ex = (hw + pad) * std::abs(t.m11) + (hh + pad) * std::abs(t.m21);
                            const float ey = (hw + pad) * std::abs(t.m12) + (hh + pad) * std::abs(t.m22);
                            bmin_x = std::min(bmin_x, cx - ex);
                            bmin_y = std::min(bmin_y, cy - ey);
                            bmax_x = std::max(bmax_x, cx + ex);
                            bmax_y = std::max(bmax_y, cy + ey);
                            compiled.solid_box_instances.push_back(inst);
                        }
                        if (all_valid) {
                            if (rrect4_inline_scissor != nullptr && frame->dpi_scale > 0.0F) {
                                const float inv_dpi = 1.0F / frame->dpi_scale;
                                bmin_x = std::max(bmin_x, static_cast<float>(rrect4_inline_scissor->x) * inv_dpi);
                                bmin_y = std::max(bmin_y, static_cast<float>(rrect4_inline_scissor->y) * inv_dpi);
                                bmax_x = std::min(bmax_x, static_cast<float>(rrect4_inline_scissor->x + rrect4_inline_scissor->width) * inv_dpi);
                                bmax_y = std::min(bmax_y, static_cast<float>(rrect4_inline_scissor->y + rrect4_inline_scissor->height) * inv_dpi);
                                if (!(bmin_x < bmax_x && bmin_y < bmax_y)) {
                                    compiled.solid_box_instances.resize(first_inst);
                                }
                            }
                            const std::uint32_t inst_count =
                                static_cast<std::uint32_t>(compiled.solid_box_instances.size()) - first_inst;
                            fast_kind = 1U;
                            fast_index = static_cast<std::uint32_t>(compiled_solid_box_draws.size());
                            compiled_solid_box_draws.push_back({
                                first_inst,
                                inst_count,
                                false,
                                {bmin_x, bmin_y},
                                {bmax_x, bmax_y}});
                        } else {
                            compiled.solid_box_instances.resize(first_inst);
                        }
                    }
                    if (fast_kind == 0U) {
                    for (std::size_t primitive_index = 0U;
                         primitive_index < primitive_count;
                         ++primitive_index) {
                        progpu_native_geometry_primitive primitive{};
                        std::memcpy(
                            &primitive,
                            bytes + resource.payload_offset +
                                primitive_index * sizeof(primitive),
                            sizeof(primitive));
                        std::uint32_t brush_index = 0U;
                        const progpu_native_scene_brush* brush = nullptr;
                        if (!resolve_brush(
                                index,
                                command,
                                static_cast<std::uint32_t>(primitive_index),
                                brush_index,
                                brush)) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                                "A validated semantic geometry brush map could not be resolved.");
                        }
                        if (brush == nullptr) {
                            apply_semantic_state(primitive, state);
                        } else {
                            apply_semantic_transform(primitive, state);
                            apply_geometry_material(primitive, *brush);
                        }
                        if (!progpu::native::append_geometry_primitive(
                                primitive,
                                static_cast<float>(brush_index),
                                compiled.vertices,
                                compiled.indices)) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                                "A preflighted semantic geometry payload could not be compiled.");
                        }
                    }
                    }
                } else if (command.kind ==
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_POINT_BATCH) {
                    const std::size_t batch_count = resource.payload_size /
                        sizeof(progpu_native_scene_point_batch);
                    const std::size_t point_count = resource.auxiliary_size /
                        sizeof(progpu_native_point);
                    const auto* points = reinterpret_cast<
                        const progpu_native_point*>(
                            bytes + resource.auxiliary_offset);
                    for (std::size_t batch_index = 0U;
                         batch_index < batch_count;
                         ++batch_index) {
                        progpu_native_scene_point_batch batch{};
                        std::memcpy(
                            &batch,
                            bytes + resource.payload_offset + batch_index *
                                sizeof(batch),
                            sizeof(batch));
                        std::uint32_t brush_index = 0U;
                        const progpu_native_scene_brush* brush = nullptr;
                        if (!resolve_brush(
                                index,
                                command,
                                static_cast<std::uint32_t>(batch_index),
                                brush_index,
                                brush)) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                                "A validated semantic point-batch brush map could not be resolved.");
                        }
                        if (brush == nullptr) {
                            apply_semantic_state(batch, state);
                        } else {
                            apply_semantic_transform(batch, state);
                            if (brush->type ==
                                PROGPU_NATIVE_SCENE_BRUSH_SOLID) {
                                batch.color = brush->colors[0];
                            }
                        }
                        const bool local_brush_coordinates = brush != nullptr &&
                            brush->type != PROGPU_NATIVE_SCENE_BRUSH_SOLID;
                        if (!progpu::native::append_point_batch(
                                batch,
                                points,
                                point_count,
                                static_cast<float>(brush_index),
                                local_brush_coordinates,
                                compiled.vertices,
                                compiled.indices)) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                                "A preflighted semantic point-batch payload could not be compiled.");
                        }
                    }
                } else if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH ||
                    command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE) {
                    const std::size_t mesh_count = resource.payload_size /
                        sizeof(progpu_native_scene_vertex_mesh);
                    const auto* meshes = reinterpret_cast<
                        const progpu_native_scene_vertex_mesh*>(
                            bytes + resource.payload_offset);
                    std::size_t source_vertex_count = 0U;
                    std::size_t source_index_count = 0U;
                    if (!progpu::native::vertex_mesh_resource_layout(
                            meshes,
                            mesh_count,
                            resource.auxiliary_size,
                            source_vertex_count,
                            source_index_count)) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "A preflighted semantic vertex-mesh layout could not be resolved.");
                    }
                    const auto* source_vertices = reinterpret_cast<
                        const progpu_native_scene_mesh_vertex*>(
                            bytes + resource.auxiliary_offset);
                    const auto* source_indices = reinterpret_cast<
                        const std::uint16_t*>(
                            bytes + resource.auxiliary_offset +
                            source_vertex_count *
                                sizeof(progpu_native_scene_mesh_vertex));
                    for (std::size_t mesh_index = 0U;
                         mesh_index < mesh_count;
                         ++mesh_index) {
                        auto mesh = meshes[mesh_index];
                        std::uint32_t brush_index = 0U;
                        const progpu_native_scene_brush* brush = nullptr;
                        if (!resolve_brush(
                                index,
                                command,
                                static_cast<std::uint32_t>(mesh_index),
                                brush_index,
                                brush)) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                                "A validated semantic vertex-mesh brush map could not be resolved.");
                        }
                        if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE) {
                            progpu_native_scene_source_coverage_frame captured{};
                            std::memcpy(&captured, bytes + command.payload_offset + command.payload_size - sizeof(captured), sizeof(captured));
                            float source_x{}, source_y{};
                            if (!source_coverage_placement(captured, source_state, target_extent,
                                    target_cursor.current_presentation(), source_x, source_y))
                                return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "A preflighted source coverage frame changed during compilation.");
                            append_source_coverage(mesh, source_vertices, source_x, source_y, state.opacity,
                                static_cast<float>(brush_index), compiled.vertices, compiled.indices);
                            continue;
                        }
                        apply_semantic_transform(mesh, state);
                        if (!progpu::native::append_vertex_mesh(
                                mesh,
                                source_vertices,
                                source_vertex_count,
                                source_indices,
                                source_index_count,
                                state.opacity,
                                static_cast<float>(brush_index),
                                compiled.vertices,
                                compiled.indices)) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                                "A preflighted semantic vertex-mesh payload could not be compiled.");
                        }
                    }
                } else {
                    const std::size_t stroke_count = resource.payload_size /
                        sizeof(progpu_native_scene_stroke);
                    const auto* strokes = reinterpret_cast<
                        const progpu_native_scene_stroke*>(
                            bytes + resource.payload_offset);
                    std::size_t point_count = 0U;
                    std::size_t double_count = 0U;
                    if (!progpu::native::semantic_stroke_resource_layout(
                            strokes,
                            stroke_count,
                            resource.auxiliary_size,
                            point_count,
                            double_count)) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "A preflighted semantic stroke-batch layout could not be resolved.");
                    }
                    const auto* points = reinterpret_cast<
                        const progpu_native_point*>(
                            bytes + resource.auxiliary_offset);
                    const auto* doubles = reinterpret_cast<const double*>(
                        bytes + resource.auxiliary_offset +
                            point_count * sizeof(progpu_native_point));
                    std::uint32_t stroke_clip_packed = 0U;
                    bool fast_stroke_batch = can_use_fast_instanced && stroke_count != 0U;
                    const auto stroke_draw_scissor = fast_stroke_batch
                        ? resolve_semantic_target_scissor(
                            source_state, target_extent, frame->width, frame->height, target_cursor.current_presentation())
                        : semantic_scissor{};
                    const auto stroke_pass_scissor = fast_stroke_batch
                        ? resolve_pass_scissor(
                            target_extent, target_cursor.current_presentation())
                        : semantic_scissor{};
                    const bool has_stroke_scissor = fast_stroke_batch &&
                        stroke_draw_scissor.drawable && !(stroke_draw_scissor == stroke_pass_scissor);
                    if (fast_stroke_batch) {
                        const bool stroke_needs_inline_scissor =
                            has_stroke_scissor &&
                            !command_contained_in_scissor(
                                command,
                                source_state,
                                stroke_draw_scissor,
                                target_extent,
                                target_cursor.current_presentation(),
                                2.0);
                        const semantic_scissor* stroke_inline_scissor =
                            stroke_needs_inline_scissor ? &stroke_draw_scissor : nullptr;
                        if (!resolve_inline_clip(
                                source_state,
                                target_extent,
                                target_cursor.current_presentation(),
                                stroke_inline_scissor,
                                stroke_clip_packed,
                                &command)) {
                            fast_stroke_batch = false;
                        }
                    }
                    if (fast_stroke_batch) {
                        const std::uint32_t first_inst =
                            static_cast<std::uint32_t>(compiled.stroke_instances.size());
                        float bmin_x = std::numeric_limits<float>::infinity();
                        float bmin_y = std::numeric_limits<float>::infinity();
                        float bmax_x = -std::numeric_limits<float>::infinity();
                        float bmax_y = -std::numeric_limits<float>::infinity();
                        const auto map_cap = [](std::uint32_t cap) noexcept -> std::uint32_t {
                            if (cap == PROGPU_NATIVE_STROKE_CAP_ROUND) return 2U;
                            if (cap == PROGPU_NATIVE_STROKE_CAP_SQUARE) return 1U;
                            return 0U;
                        };
                        for (std::size_t stroke_index = 0U; stroke_draw_scissor.drawable && stroke_index < stroke_count; ++stroke_index) {
                            auto stroke = strokes[stroke_index];
                            std::uint32_t brush_index = 0U;
                            const progpu_native_scene_brush* brush = nullptr;
                            if (!resolve_brush(
                                    index, command, static_cast<std::uint32_t>(stroke_index), brush_index, brush)) {
                                fast_stroke_batch = false;
                                break;
                            }
                            apply_semantic_transform(stroke, state);
                            float alpha_mul = 1.0F;
                            if (brush == nullptr) {
                                alpha_mul = state.opacity;
                                stroke.color.a *= state.opacity;
                            } else if (brush->type == PROGPU_NATIVE_SCENE_BRUSH_SOLID) {
                                stroke.color = brush->colors[0];
                                alpha_mul = brush->opacity;
                            }
                            if (!stroke_qualifies_for_fast_instanced(stroke, brush)) {
                                fast_stroke_batch = false;
                                break;
                            }
                            if (brush == nullptr) {
                                // `alpha_mul` was already applied into `stroke.color.a` above for qualification;
                                // keep `alpha_mul = 1.0F` so we don't multiply twice below.
                                alpha_mul = 1.0F;
                            }
                            float max_scale = 0.0F;
                            float min_scale = 0.0F;
                            if (!progpu::native::try_get_stroke_scales(
                                    stroke.transform, max_scale, min_scale)) {
                                continue;
                            }
                            const float half_w = stroke.stroke_thickness * max_scale * 0.5F;
                            const float pad = half_w + 2.0F / std::max(frame->dpi_scale, 1.0F);
                            const bool closed =
                                (stroke.flags & PROGPU_NATIVE_POLYLINE_FLAG_CLOSED) != 0U;
                            const bool aliased =
                                (stroke.flags & PROGPU_NATIVE_POLYLINE_FLAG_EDGE_ALIASED) != 0U;
                            const std::uint32_t sc = map_cap(stroke.start_cap);
                            const std::uint32_t ec = map_cap(stroke.end_cap);
                            const auto* pts = points + stroke.point_offset;
                            const std::size_t n = stroke.point_count;
                            const std::size_t seg_count = closed ? n : (n > 1U ? n - 1U : 0U);
                            const auto& t = stroke.transform;
                            const float r = stroke.color.r;
                            const float g = stroke.color.g;
                            const float b = stroke.color.b;
                            const float a = stroke.color.a * alpha_mul;
                            const auto pack_u8 = [](float v) noexcept -> std::uint32_t {
                                return static_cast<std::uint32_t>(
                                    std::clamp(v, 0.0F, 1.0F) * 255.0F + 0.5F);
                            };
                            const std::uint32_t color_rgba8 =
                                pack_u8(r) |
                                (pack_u8(g) << 8U) |
                                (pack_u8(b) << 16U) |
                                (pack_u8(a) << 24U);
                            if (seg_count != 0U) {
                                const std::uint32_t aliased_flag = aliased ? 16U : 0U;
                                bool emitted_envelope = false;
                                if (!closed && seg_count >= 16U && half_w >= 0.35F &&
                                    t.m12 == 0.0F && t.m21 == 0.0F && t.m11 > 0.0F &&
                                    frame->dpi_scale > 0.0F) {
                                    const float x0 = t.m11 * pts[0].x + t.m31;
                                    const float x_last = t.m11 * pts[n - 1U].x + t.m31;
                                    const float span_px = (x_last - x0) * frame->dpi_scale;
                                    if (span_px > 0.0F && span_px < 0.5F * static_cast<float>(seg_count)) {
                                        stroke_envelope_pts.clear();
                                        const float y0 = t.m22 * pts[0].y + t.m32;
                                        const float bin_scale = frame->dpi_scale * 2.0F;
                                        stroke_envelope_pts.push_back({x0, y0});
                                        std::int32_t cur_bin = static_cast<std::int32_t>(std::floor(x0 * bin_scale));
                                        float min_y = y0, min_x = x0;
                                        float max_y = y0, max_x = x0;
                                        std::size_t min_idx = 0U, max_idx = 0U;
                                        float prev_px = x0;
                                        bool monotone = true;
                                        const auto push_pt = [&](float rx, float ry) {
                                            const auto& back = stroke_envelope_pts.back();
                                            if (rx != back[0] || ry != back[1]) {
                                                stroke_envelope_pts.push_back({rx, ry});
                                            }
                                        };
                                        const auto flush_bin = [&]() {
                                            if (min_idx < max_idx) {
                                                push_pt(min_x, min_y);
                                                push_pt(max_x, max_y);
                                            } else {
                                                push_pt(max_x, max_y);
                                                push_pt(min_x, min_y);
                                            }
                                        };
                                        for (std::size_t pi = 1U; pi < n; ++pi) {
                                            const float px = t.m11 * pts[pi].x + t.m31;
                                            if (px < prev_px - 1e-4F) {
                                                monotone = false;
                                                break;
                                            }
                                            prev_px = px;
                                            const float py = t.m22 * pts[pi].y + t.m32;
                                            const std::int32_t bin = static_cast<std::int32_t>(std::floor(px * bin_scale));
                                            if (bin != cur_bin) {
                                                flush_bin();
                                                cur_bin = bin;
                                                min_y = max_y = py;
                                                min_x = max_x = px;
                                                min_idx = max_idx = pi;
                                            } else {
                                                if (py < min_y) { min_y = py; min_x = px; min_idx = pi; }
                                                if (py > max_y) { max_y = py; max_x = px; max_idx = pi; }
                                            }
                                        }
                                        if (monotone) {
                                            flush_bin();
                                            push_pt(x_last, t.m22 * pts[n - 1U].y + t.m32);
                                            const std::size_t out_segs = stroke_envelope_pts.size() > 1U
                                                ? stroke_envelope_pts.size() - 1U : 0U;
                                            if (out_segs != 0U) {
                                                const std::size_t dst_start = compiled.stroke_instances.size();
                                                compiled.stroke_instances.resize(dst_start + out_segs);
                                                gpu_stroke_instance* dst = compiled.stroke_instances.data() + dst_start;
                                                for (std::size_t s = 0U; s < out_segs; ++s) {
                                                    const float ax = stroke_envelope_pts[s][0];
                                                    const float ay = stroke_envelope_pts[s][1];
                                                    const float bx = stroke_envelope_pts[s + 1U][0];
                                                    const float by = stroke_envelope_pts[s + 1U][1];
                                                    const std::uint32_t seg_sc = (s == 0U) ? sc : 2U;
                                                    const std::uint32_t seg_ec = (s + 1U == out_segs) ? ec : 2U;
                                                    gpu_stroke_instance& inst = dst[s];
                                                    inst.endpoints[0] = ax;
                                                    inst.endpoints[1] = ay;
                                                    inst.endpoints[2] = bx;
                                                    inst.endpoints[3] = by;
                                                    inst.color_rgba8 = color_rgba8;
                                                    inst.half_width = half_w;
                                                    inst.caps_flags = seg_sc | (seg_ec << 2U) | aliased_flag;
                                                    inst.clip_packed = stroke_clip_packed;
                                                    bmin_x = std::min(bmin_x, std::min(ax, bx) - pad);
                                                    bmin_y = std::min(bmin_y, std::min(ay, by) - pad);
                                                    bmax_x = std::max(bmax_x, std::max(ax, bx) + pad);
                                                    bmax_y = std::max(bmax_y, std::max(ay, by) + pad);
                                                }
                                            }
                                            emitted_envelope = true;
                                        }
                                    }
                                }
                                if (!emitted_envelope) {
                                const std::size_t dst_start = compiled.stroke_instances.size();
                                compiled.stroke_instances.resize(dst_start + seg_count);
                                gpu_stroke_instance* dst =
                                    compiled.stroke_instances.data() + dst_start;
                                float prev_x = t.m11 * pts[0].x + t.m21 * pts[0].y + t.m31;
                                float prev_y = t.m12 * pts[0].x + t.m22 * pts[0].y + t.m32;
                                const float first_x = prev_x;
                                const float first_y = prev_y;
                                for (std::size_t s = 0U; s < seg_count; ++s) {
                                    float next_x = first_x;
                                    float next_y = first_y;
                                    if (s + 1U < n) {
                                        const auto& pb = pts[s + 1U];
                                        next_x = t.m11 * pb.x + t.m21 * pb.y + t.m31;
                                        next_y = t.m12 * pb.x + t.m22 * pb.y + t.m32;
                                    }
                                    const std::uint32_t seg_sc = (!closed && s == 0U) ? sc : 2U;
                                    const std::uint32_t seg_ec = (!closed && s + 1U == seg_count) ? ec : 2U;
                                    gpu_stroke_instance& inst = dst[s];
                                    inst.endpoints[0] = prev_x;
                                    inst.endpoints[1] = prev_y;
                                    inst.endpoints[2] = next_x;
                                    inst.endpoints[3] = next_y;
                                    inst.color_rgba8 = color_rgba8;
                                    inst.half_width = half_w;
                                    inst.caps_flags = seg_sc | (seg_ec << 2U) | aliased_flag;
                                    inst.clip_packed = stroke_clip_packed;
                                    bmin_x = std::min(bmin_x, std::min(prev_x, next_x) - pad);
                                    bmin_y = std::min(bmin_y, std::min(prev_y, next_y) - pad);
                                    bmax_x = std::max(bmax_x, std::max(prev_x, next_x) + pad);
                                    bmax_y = std::max(bmax_y, std::max(prev_y, next_y) + pad);
                                    prev_x = next_x;
                                    prev_y = next_y;
                                }
                                }
                            }
                        }
                        if (fast_stroke_batch) {
                            if (has_stroke_scissor && frame->dpi_scale > 0.0F) {
                                const float inv_dpi = 1.0F / frame->dpi_scale;
                                bmin_x = std::max(bmin_x, static_cast<float>(stroke_draw_scissor.x) * inv_dpi);
                                bmin_y = std::max(bmin_y, static_cast<float>(stroke_draw_scissor.y) * inv_dpi);
                                bmax_x = std::min(bmax_x, static_cast<float>(stroke_draw_scissor.x + stroke_draw_scissor.width) * inv_dpi);
                                bmax_y = std::min(bmax_y, static_cast<float>(stroke_draw_scissor.y + stroke_draw_scissor.height) * inv_dpi);
                                if (!(bmin_x < bmax_x && bmin_y < bmax_y)) {
                                    compiled.stroke_instances.resize(first_inst);
                                }
                            }
                            const std::uint32_t inst_count =
                                static_cast<std::uint32_t>(compiled.stroke_instances.size()) - first_inst;
                            fast_kind = 2U;
                            fast_index = static_cast<std::uint32_t>(compiled_stroke_draws.size());
                            compiled_stroke_draws.push_back({
                                first_inst,
                                inst_count,
                                {bmin_x, bmin_y},
                                {bmax_x, bmax_y}});
                        } else {
                            compiled.stroke_instances.resize(first_inst);
                        }
                    }
                    if (!fast_stroke_batch) {
                    for (std::size_t stroke_index = 0U;
                         stroke_index < stroke_count;
                         ++stroke_index) {
                        auto stroke = strokes[stroke_index];
                        std::uint32_t brush_index = 0U;
                        const progpu_native_scene_brush* brush = nullptr;
                        if (!resolve_brush(
                                index,
                                command,
                                static_cast<std::uint32_t>(stroke_index),
                                brush_index,
                                brush)) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                                "A validated semantic stroke-batch brush map could not be resolved.");
                        }
                        apply_semantic_transform(stroke, state);
                        if (brush == nullptr) {
                            stroke.color.a *= state.opacity;
                        } else if (brush->type ==
                            PROGPU_NATIVE_SCENE_BRUSH_SOLID) {
                            stroke.color = brush->colors[0];
                        }
                        if (!progpu::native::append_semantic_stroke(
                                stroke,
                                points + stroke.point_offset,
                                doubles,
                                double_count,
                                static_cast<float>(brush_index),
                                engine->spline_sampled_points,
                                engine->spline_work,
                                compiled.vertices,
                                compiled.indices)) {
                            return engine->fail(
                                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                                "A preflighted semantic stroke-batch payload could not be compiled.");
                        }
                    }
                    }
                }
                const std::size_t vertex_count =
                    compiled.vertices.size() - vertex_start;
                const std::size_t index_count =
                    compiled.indices.size() - index_start;
                if (vertex_count >
                        std::numeric_limits<std::uint32_t>::max() ||
                    index_count >
                        std::numeric_limits<std::uint32_t>::max()) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "A semantic analytic packed draw exceeds WebGPU index limits.");
                }
                compiled_draws.push_back({
                    vertex_start *
                        sizeof(progpu::native::vector_vertex),
                    index_start * sizeof(std::uint32_t),
                    static_cast<std::uint32_t>(vertex_count),
                    static_cast<std::uint32_t>(index_count),
                    family});
                compiled_draw_fast_kind.push_back(fast_kind);
                compiled_draw_fast_index.push_back(fast_index);
            }
        } catch (const std::bad_alloc&) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The semantic analytic packed page could not be compiled.");
        }

        const std::uint64_t compiled_vertex_bytes =
            compiled.vertices.size() *
                sizeof(progpu::native::vector_vertex);
        const std::uint64_t compiled_index_bytes =
            compiled.indices.size() * sizeof(std::uint32_t);
        if (compiled_draws.size() != semantic_analytic_draw_count ||
            compiled_vertex_bytes > semantic_analytic_vertex_bytes ||
            compiled_index_bytes > semantic_analytic_index_bytes) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic analytic packed-page budget did not match compilation.");
        }
        if (!engine->ensure_semantic_analytic_page_buffers(
                compiled_vertex_bytes,
                compiled_index_bytes)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The semantic analytic packed GPU page could not be allocated.");
        }
        const auto write_to = [engine](WGPUBuffer buffer) noexcept {
            return [engine, buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                wgpuQueueWriteBuffer(engine->queue, buffer, offset, data, size);
            };
        };
        if (engine->semantic_compile_only) {
            compiled.own_analytic_pending = true;
            compiled.own_analytic_indices_pending = false;
        } else {
            semantic_analytic_vertex_upload_bytes = semantic_analytic_page.vertex_mirror.upload(
                std::as_bytes(std::span(compiled.vertices)),
                write_to(semantic_analytic_page.vertex_buffer),
                engine->counted_uploads);
            compiled.own_analytic_indices_pending = !compiled.indices.empty();
        }
        if (!compiled.solid_box_instances.empty()) {
            if (engine->semantic_compile_only || compiled.late_translation) {
                const std::uint64_t box_bytes =
                    compiled.solid_box_instances.size() * sizeof(gpu_solid_box_instance);
                if (!ensure_solid_box_buffer(*engine, box_bytes)) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "The native instanced solid-box GPU buffer could not be allocated.");
                }
            }
            compiled.own_solid_box_pending = true;
        } else {
            compiled.own_solid_box_pending = false;
        }
        if (!compiled.stroke_instances.empty()) {
            if (engine->semantic_compile_only || compiled.late_translation) {
                const std::uint64_t stroke_bytes =
                    compiled.stroke_instances.size() * sizeof(gpu_stroke_instance);
                if (!ensure_stroke_buffer(*engine, stroke_bytes)) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "The native instanced stroke GPU buffer could not be allocated.");
                }
            }
            compiled.own_stroke_pending = true;
        } else {
            compiled.own_stroke_pending = false;
        }
        semantic_analytic_page.draws = std::move(compiled_draws);
        semantic_analytic_page.draw_fast_kind = std::move(compiled_draw_fast_kind);
        semantic_analytic_page.draw_fast_index = std::move(compiled_draw_fast_index);
        semantic_analytic_page.solid_box_draws = std::move(compiled_solid_box_draws);
        semantic_analytic_page.stroke_draws = std::move(compiled_stroke_draws);
        semantic_analytic_page.vertex_bytes = compiled_vertex_bytes;
        semantic_analytic_page.index_bytes = compiled_index_bytes;
        semantic_analytic_page.scene_hash =
            analytic_replay_hash;
        semantic_analytic_page.dpi_scale = frame->dpi_scale;
        semantic_analytic_page.target_width = frame->width;
        semantic_analytic_page.target_height = frame->height;
        semantic_analytic_page.cache_valid = true;
    }

    if (semantic_path_draw_count != 0U && !semantic_path_page_hit) {
        std::vector<progpu_native_scene_path_fill> compiled_paths;
        std::vector<semantic_source_path> compiled_source_frames;
        std::vector<progpu_native_path_segment> compiled_segments;
        std::vector<progpu_native_scene_path_boolean_node>
            compiled_boolean_nodes;
        std::vector<std::uint32_t> compiled_brush_indices;
        std::vector<semantic_path_draw> compiled_draws;
        std::vector<std::uint8_t> compiled_draw_fast_kind;
        std::vector<std::uint32_t> compiled_draw_fast_index;
        std::vector<semantic_monotone_area_draw> compiled_monotone_area_draws;
        compiled.monotone_area_instances.clear();
        std::vector<progpu_native_point> monotone_poly_scratch;
        std::vector<progpu_native_point> monotone_chain_scratch;
        const auto try_compile_monotone_area_path = [&](
            const progpu_native_scene_command& command,
            const progpu_native_scene_state& target_state,
            const progpu_native_scene_state& state,
            const semantic_scissor& target_extent,
            const progpu_native_scene_presentation& target_presentation,
            const progpu_native_scene_path_fill& raw_path,
            const progpu_native_path_segment* segs,
            std::size_t seg_count,
            const progpu_native_scene_brush* brush,
            semantic_monotone_area_draw& out_draw) -> bool {
            if (!can_use_fast_instanced || seg_count < 5U || seg_count > 4096U ||
                raw_path.boolean_node_count != 0U) {
                return false;
            }
            // Check axis-aligned positive-scale transform (no rotation/shear/flip).
            progpu_native_scene_path_fill xform_path = raw_path;
            apply_semantic_transform(xform_path, state);
            const auto& t = xform_path.transform;
            if (t.m12 != 0.0F || t.m21 != 0.0F || t.m11 <= 0.0F || t.m22 <= 0.0F ||
                !std::isfinite(t.m11) || !std::isfinite(t.m22) ||
                !std::isfinite(t.m31) || !std::isfinite(t.m32)) {
                return false;
            }
            // Check brush: solid OR 2-stop Pad sRGB linear gradient.
            const auto pack_u8 = [](float v) noexcept -> std::uint32_t {
                return static_cast<std::uint32_t>(std::clamp(v, 0.0F, 1.0F) * 255.0F + 0.5F);
            };
            const auto pack_rgba = [&](float r, float g, float b, float a) noexcept -> std::uint32_t {
                return pack_u8(r) | (pack_u8(g) << 8U) | (pack_u8(b) << 16U) | (pack_u8(a) << 24U);
            };
            std::uint32_t color0_rgba8 = 0U;
            std::uint32_t color1_rgba8 = 0U;
            float grad_kx = 0.0F;
            float grad_ky = 0.0F;
            float grad_kc = 0.0F;
            if (brush == nullptr) {
                const float a = raw_path.color.a * state.opacity;
                color0_rgba8 = pack_rgba(raw_path.color.r, raw_path.color.g, raw_path.color.b, a);
                color1_rgba8 = color0_rgba8;
            } else if (brush->type == PROGPU_NATIVE_SCENE_BRUSH_SOLID) {
                const float a = brush->colors[0].a * brush->opacity * state.opacity;
                color0_rgba8 = pack_rgba(brush->colors[0].r, brush->colors[0].g, brush->colors[0].b, a);
                color1_rgba8 = color0_rgba8;
            } else if (brush->type == PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT &&
                brush->stop_count == 2U &&
                (brush->spread_method & 0x3FFFFFFFU) == 0U &&
                brush->color_interpolation_mode == 0U &&
                static_cast<std::size_t>(brush->stop_offset) + 2U <=
                    semantic_brush_page.gradient_stops.size()) {
                const auto& s0 = semantic_brush_page.gradient_stops[brush->stop_offset];
                const auto& s1 = semantic_brush_page.gradient_stops[brush->stop_offset + 1U];
                const float gv_x = brush->end_point.x - brush->start_point.x;
                const float gv_y = brush->end_point.y - brush->start_point.y;
                const float len_sq = gv_x * gv_x + gv_y * gv_y;
                const float d_off = s1.offset - s0.offset;
                if (len_sq <= 0.0001F || d_off <= 0.0001F) {
                    return false;
                }
                const float scale = 1.0F / (len_sq * d_off);
                const float inv_m11 = 1.0F / t.m11;
                const float inv_m22 = 1.0F / t.m22;
                const float c0x = brush->coordinate_transform0[0];
                const float c0y = brush->coordinate_transform0[1];
                const float c0z = brush->coordinate_transform0[2];
                const float c1x = brush->coordinate_transform1[0];
                const float c1y = brush->coordinate_transform1[1];
                const float c1z = brush->coordinate_transform1[2];
                // Local point l = ((wx - m31) / m11, (wy - m32) / m22);
                // brushCoord = (c0x*lx + c0y*ly + c0z, c1x*lx + c1y*ly + c1z).
                const float b_xx = c0x * inv_m11;
                const float b_xy = c0y * inv_m22;
                const float b_xc = c0z - b_xx * t.m31 - b_xy * t.m32;
                const float b_yx = c1x * inv_m11;
                const float b_yy = c1y * inv_m22;
                const float b_yc = c1z - b_yx * t.m31 - b_yy * t.m32;
                grad_kx = (b_xx * gv_x + b_yx * gv_y) * scale;
                grad_ky = (b_xy * gv_x + b_yy * gv_y) * scale;
                grad_kc = (((b_xc - brush->start_point.x) * gv_x +
                            (b_yc - brush->start_point.y) * gv_y) / len_sq - s0.offset) / d_off;
                const float op = brush->opacity * state.opacity;
                color0_rgba8 = pack_rgba(s0.color.r, s0.color.g, s0.color.b, s0.color.a * op);
                color1_rgba8 = pack_rgba(s1.color.r, s1.color.g, s1.color.b, s1.color.a * op);
            } else {
                return false;
            }
            // Extract single closed linear polygon loop in world DIP coordinates.
            monotone_poly_scratch.clear();
            monotone_poly_scratch.reserve(seg_count);
            constexpr float eps = 1e-3F;
            progpu_native_point expected_start{};
            bool has_loop = false;
            for (std::size_t si = 0U; si < seg_count; ++si) {
                const auto& seg = segs[si];
                if (seg.kind != PROGPU_NATIVE_PATH_SEGMENT_LINE) {
                    return false;
                }
                const float p0x = t.m11 * seg.p0.x + t.m31;
                const float p0y = t.m22 * seg.p0.y + t.m32;
                const float p1x = t.m11 * seg.p1.x + t.m31;
                const float p1y = t.m22 * seg.p1.y + t.m32;
                if (!std::isfinite(p0x) || !std::isfinite(p0y) ||
                    !std::isfinite(p1x) || !std::isfinite(p1y)) {
                    return false;
                }
                if (std::fabs(p1x - p0x) <= 1e-5F && std::fabs(p1y - p0y) <= 1e-5F) {
                    continue;
                }
                if (!has_loop) {
                    expected_start = {p1x, p1y};
                    monotone_poly_scratch.push_back({p0x, p0y});
                    has_loop = true;
                } else {
                    if (std::fabs(p0x - expected_start.x) > eps ||
                        std::fabs(p0y - expected_start.y) > eps) {
                        return false; // Disconnected subpath / multiple contours.
                    }
                    monotone_poly_scratch.push_back({p0x, p0y});
                    expected_start = {p1x, p1y};
                }
            }
            const std::size_t n = monotone_poly_scratch.size();
            if (!has_loop || n < 3U ||
                std::fabs(expected_start.x - monotone_poly_scratch[0].x) > eps ||
                std::fabs(expected_start.y - monotone_poly_scratch[0].y) > eps) {
                return false;
            }
            // Find the widest horizontal baseline edge.
            float min_x = monotone_poly_scratch[0].x;
            float max_x = monotone_poly_scratch[0].x;
            float min_y = monotone_poly_scratch[0].y;
            float max_y = monotone_poly_scratch[0].y;
            for (const auto& pt : monotone_poly_scratch) {
                min_x = std::min(min_x, pt.x);
                max_x = std::max(max_x, pt.x);
                min_y = std::min(min_y, pt.y);
                max_y = std::max(max_y, pt.y);
            }
            const float span_x = max_x - min_x;
            if (span_x <= eps) {
                return false;
            }
            std::size_t base_edge = n;
            for (std::size_t i = 0U; i < n; ++i) {
                const auto& a = monotone_poly_scratch[i];
                const auto& b = monotone_poly_scratch[(i + 1U) % n];
                if (std::fabs(a.y - b.y) <= eps &&
                    std::fabs(std::fabs(b.x - a.x) - span_x) <= eps) {
                    base_edge = i;
                    break;
                }
            }
            if (base_edge == n) {
                return false;
            }
            const auto& base_a = monotone_poly_scratch[base_edge];
            const auto& base_b = monotone_poly_scratch[(base_edge + 1U) % n];
            const float base_y = 0.5F * (base_a.y + base_b.y);
            // Walk the non-baseline chain from base_b -> ... -> base_a.
            monotone_chain_scratch.clear();
            monotone_chain_scratch.reserve(n);
            for (std::size_t k = 0U; k < n; ++k) {
                monotone_chain_scratch.push_back(
                    monotone_poly_scratch[(base_edge + 1U + k) % n]);
            }
            if (monotone_chain_scratch.front().x > monotone_chain_scratch.back().x) {
                std::reverse(monotone_chain_scratch.begin(), monotone_chain_scratch.end());
            }
            // Trim optional vertical drop edges at left/right boundaries.
            std::size_t c_begin = 0U;
            std::size_t c_end = monotone_chain_scratch.size();
            while (c_begin + 1U < c_end &&
                std::fabs(monotone_chain_scratch[c_begin].x - min_x) <= eps &&
                std::fabs(monotone_chain_scratch[c_begin + 1U].x - min_x) <= eps) {
                ++c_begin;
            }
            while (c_end > c_begin + 1U &&
                std::fabs(monotone_chain_scratch[c_end - 1U].x - max_x) <= eps &&
                std::fabs(monotone_chain_scratch[c_end - 2U].x - max_x) <= eps) {
                --c_end;
            }
            if (c_end - c_begin < 2U ||
                std::fabs(monotone_chain_scratch[c_begin].x - min_x) > eps ||
                std::fabs(monotone_chain_scratch[c_end - 1U].x - max_x) > eps) {
                return false;
            }
            // Validate strictly non-decreasing X and single-sided Y relative to base_y.
            bool has_above = false;
            bool has_below = false;
            for (std::size_t i = c_begin; i < c_end; ++i) {
                if (i > c_begin &&
                    monotone_chain_scratch[i].x < monotone_chain_scratch[i - 1U].x - eps) {
                    return false;
                }
                const float dy = monotone_chain_scratch[i].y - base_y;
                if (dy < -eps) {
                    has_above = true;
                } else if (dy > eps) {
                    has_below = true;
                }
            }
            if (has_above && has_below) {
                return false;
            }
            const bool top_below_base = has_below;
            // Resolve inline clip & scissor.
            const auto draw_scissor = resolve_semantic_target_scissor(
                target_state, target_extent, frame->width, frame->height, target_presentation);
            const auto pass_scissor = resolve_pass_scissor(target_extent, target_presentation);
            const bool needs_inline_scissor =
                draw_scissor.drawable &&
                !(draw_scissor == pass_scissor) &&
                !command_contained_in_scissor(
                    command,
                    target_state,
                    draw_scissor,
                    target_extent,
                    target_presentation,
                    0.0);
            std::uint32_t inline_clip_packed = 0U;
            if (!resolve_inline_clip(
                    target_state,
                    target_extent,
                    target_presentation,
                    needs_inline_scissor ? &draw_scissor : nullptr,
                    inline_clip_packed,
                    &command)) {
                return false;
            }
            const std::uint32_t first_inst =
                static_cast<std::uint32_t>(compiled.monotone_area_instances.size());
            const std::uint32_t base_flags =
                (top_below_base ? 4U : 0U) |
                ((raw_path.sample_grid == 1U) ? 8U : 0U) |
                (compiled.late_translation ? 32U : 0U);
            if (draw_scissor.drawable) {
                for (std::size_t i = c_begin; i + 1U < c_end; ++i) {
                    const float x0 = monotone_chain_scratch[i].x;
                    const float y0 = monotone_chain_scratch[i].y;
                    const float x1 = monotone_chain_scratch[i + 1U].x;
                    const float y1 = monotone_chain_scratch[i + 1U].y;
                    if (x1 - x0 <= 1e-5F) {
                        continue;
                    }
                    gpu_monotone_area_instance inst{};
                    inst.top_segment[0] = x0;
                    inst.top_segment[1] = y0;
                    inst.top_segment[2] = x1;
                    inst.top_segment[3] = y1;
                    inst.grad_plane[0] = grad_kx;
                    inst.grad_plane[1] = grad_ky;
                    inst.grad_plane[2] = grad_kc;
                    inst.grad_plane[3] = base_y;
                    inst.color0_rgba8 = color0_rgba8;
                    inst.color1_rgba8 = color1_rgba8;
                    inst.flags = base_flags;
                    inst.clip_packed = inline_clip_packed;
                    compiled.monotone_area_instances.push_back(inst);
                }
            }
            const std::uint32_t inst_count =
                static_cast<std::uint32_t>(compiled.monotone_area_instances.size()) - first_inst;
            if (inst_count != 0U) {
                compiled.monotone_area_instances[first_inst].flags |= 1U;
                compiled.monotone_area_instances[first_inst + inst_count - 1U].flags |= 2U;
            }
            const float pad = 1.0F / std::max(frame->dpi_scale, 1.0F);
            out_draw = {
                first_inst,
                inst_count,
                {min_x - pad, min_y - pad},
                {max_x + pad, max_y + pad},
            };
            return true;
        };
        try {
            compiled_paths.reserve(
                static_cast<std::size_t>(semantic_path_count));
            compiled_source_frames.reserve(static_cast<std::size_t>(semantic_path_count));
            compiled_segments.reserve(
                static_cast<std::size_t>(semantic_path_segment_count));
            compiled_boolean_nodes.reserve(
                static_cast<std::size_t>(
                    semantic_path_boolean_node_count));
            compiled_brush_indices.reserve(
                static_cast<std::size_t>(semantic_path_count));
            compiled_draws.reserve(semantic_path_draw_count);
            compiled_draw_fast_kind.reserve(semantic_path_draw_count);
            compiled_draw_fast_index.reserve(semantic_path_draw_count);
            std::vector<std::size_t> shared_resource_segment_start(
                header.resource_count,
                std::numeric_limits<std::size_t>::max());
            semantic_state_cursor state_cursor(
                bytes, header, presentation.dpi_scale_x, presentation.dpi_scale_y);
            semantic_layer_target_cursor target_cursor(
                bytes,
                frame->width,
                frame->height,
                presentation);
            target_cursor.use_group_pages(&group_plan);
            for (const std::uint32_t index : active_path_cmds) {
                const auto command = read_command(index);
                const auto target_extent = target_cursor.advance(command);
                const auto target_state = state_cursor.advance(command);
                const auto state = localize_semantic_state(
                    target_state,
                    target_extent,
                    target_cursor.current_presentation(),
                    frame->dpi_scale);
                if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH && command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH) {
                    continue;
                }
                semantic_source_path source_frame{};
                if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH) {
                    progpu_native_scene_source_coverage_frame captured{};
                    std::memcpy(&captured, bytes + command.payload_offset + command.payload_size - sizeof(captured), sizeof(captured));
                    if (!source_coverage_placement(captured, target_state, target_extent,
                            target_cursor.current_presentation(), source_frame.offset_x, source_frame.offset_y))
                        return engine->fail(PROGPU_NATIVE_STATUS_UNSUPPORTED, "Source path placement changed after preflight.");
                    source_frame.physical = true; source_frame.dpi_x = captured.dpi_scale_x; source_frame.dpi_y = captured.dpi_scale_y;
                }
                const auto resource = read_resource(command.resource_index);
                std::uint64_t path_count64 = 0U;
                std::uint64_t segment_count64 = 0U;
                std::uint64_t boolean_node_count64 = 0U;
                if (!try_get_path_resource_counts(
                        resource,
                        path_count64,
                        segment_count64,
                        boolean_node_count64)) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                        "A validated semantic path page could not be decoded.");
                }
                const std::size_t path_count =
                    static_cast<std::size_t>(path_count64);
                const std::size_t segment_count =
                    static_cast<std::size_t>(segment_count64);
                const std::size_t boolean_node_count =
                    static_cast<std::size_t>(boolean_node_count64);
                const auto* source_segments = reinterpret_cast<
                    const progpu_native_path_segment*>(
                        bytes + resource.auxiliary_offset);
                // Analytical GPU monotone-area fast path: bypass compute path rasterization
                // and atlas staging for simple monotone-X linear area polygons.
                if (can_use_fast_instanced &&
                    command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH &&
                    path_count == 1U && boolean_node_count == 0U &&
                    !source_frame.physical &&
                    !state_cursor.has_per_point_guidelines(target_state)) {
                    progpu_native_scene_path_fill single_path{};
                    std::memcpy(
                        &single_path,
                        bytes + resource.payload_offset,
                        sizeof(single_path));
                    std::uint32_t single_brush_index = 0U;
                    const progpu_native_scene_brush* single_brush = nullptr;
                    if (resolve_brush(index, command, 0U, single_brush_index, single_brush) &&
                        single_path.segment_offset <= segment_count &&
                        single_path.segment_count <= segment_count - single_path.segment_offset) {
                        semantic_monotone_area_draw area_draw{};
                        if (try_compile_monotone_area_path(
                                command,
                                target_state,
                                state,
                                target_extent,
                                target_cursor.current_presentation(),
                                single_path,
                                source_segments + single_path.segment_offset,
                                static_cast<std::size_t>(single_path.segment_count),
                                single_brush,
                                area_draw)) {
                            const std::uint32_t fast_idx =
                                static_cast<std::uint32_t>(compiled_monotone_area_draws.size());
                            compiled_monotone_area_draws.push_back(area_draw);
                            compiled_draws.push_back({0U, 0U});
                            compiled_draw_fast_kind.push_back(1U);
                            compiled_draw_fast_index.push_back(fast_idx);
                            continue;
                        }
                    }
                }
                const bool cmd_per_point_guidelines =
                    state_cursor.has_per_point_guidelines(target_state);
                const std::size_t path_start = compiled_paths.size();
                std::size_t segment_start = compiled_segments.size();
                const std::size_t boolean_node_start =
                    compiled_boolean_nodes.size();
                if (!cmd_per_point_guidelines &&
                    shared_resource_segment_start[command.resource_index] !=
                        std::numeric_limits<std::size_t>::max()) {
                    segment_start =
                        shared_resource_segment_start[command.resource_index];
                } else {
                    compiled_segments.insert(
                        compiled_segments.end(),
                        source_segments,
                        source_segments + segment_count);
                    if (!cmd_per_point_guidelines) {
                        shared_resource_segment_start[command.resource_index] =
                            segment_start;
                    }
                }
                const auto* source_boolean_nodes = reinterpret_cast<const
                    progpu_native_scene_path_boolean_node*>(
                        bytes + resource.auxiliary_offset +
                            segment_count *
                                sizeof(progpu_native_path_segment));
                for (std::size_t node_index = 0U;
                     node_index < boolean_node_count;
                     ++node_index) {
                    auto node = source_boolean_nodes[node_index];
                    if (node.kind == PROGPU_NATIVE_PATH_BOOLEAN_LEAF ||
                        node.kind ==
                            PROGPU_NATIVE_PATH_BOOLEAN_WINDING_LEAF) {
                        node.segment_offset += segment_start;
                    }
                    compiled_boolean_nodes.push_back(node);
                }
                bool all_solid = !source_frame.physical;
                for (std::size_t path_index = 0U;
                     path_index < path_count;
                     ++path_index) {
                    progpu_native_scene_path_fill path{};
                    std::memcpy(
                        &path,
                        bytes + resource.payload_offset +
                            path_index *
                                sizeof(progpu_native_scene_path_fill),
                        sizeof(path));
                    std::uint32_t brush_index = 0U;
                    const progpu_native_scene_brush* brush = nullptr;
                    if (!resolve_brush(
                            index,
                            command,
                            static_cast<std::uint32_t>(path_index),
                            brush_index,
                            brush)) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "A validated semantic path brush map could not be resolved.");
                    }
                    const auto* material = brush != nullptr
                        ? brush
                        : try_get_packed_brush(
                            semantic_brush_page,
                            brush_index);
                    if (material == nullptr ||
                        material->type != PROGPU_NATIVE_SCENE_BRUSH_SOLID ||
                        (path.sample_grid >> 8U) != 0U) {
                        all_solid = false;
                    }
                    const bool per_point_guidelines =
                        state_cursor.has_per_point_guidelines(target_state);
                    if (source_frame.physical) {
                        path.transform = {1,0,0,1,source_frame.offset_x,source_frame.offset_y};
                        apply_path_material(path, *brush);
                    } else if (brush == nullptr && !per_point_guidelines) {
                        apply_semantic_state(path, state);
                    } else if (brush == nullptr) {
                        path.color.a *= state.opacity;
                    } else if (!per_point_guidelines) {
                        apply_semantic_transform(path, state);
                        apply_path_material(path, *brush);
                    } else {
                        apply_path_material(path, *brush);
                    }
                    if (per_point_guidelines) {
                        const auto transform = compose_affine(
                            path.transform,
                            target_state.transform);
                        const auto target_presentation = target_cursor.current_presentation();
                        float min_x =
                            std::numeric_limits<float>::infinity();
                        float min_y =
                            std::numeric_limits<float>::infinity();
                        float max_x =
                            -std::numeric_limits<float>::infinity();
                        float max_y =
                            -std::numeric_limits<float>::infinity();
                        const auto deform_point = [&](progpu_native_point& point) {
                            transform_point(
                                transform,
                                point.x,
                                point.y,
                                point.x,
                                point.y);
                            state_cursor.snap_draw_point(
                                target_state,
                                point.x,
                                point.y);
                            semantic::localize_semantic_point(point.x, point.y, target_extent,
                                target_presentation, frame->dpi_scale);
                            min_x = std::min(min_x, point.x);
                            min_y = std::min(min_y, point.y);
                            max_x = std::max(max_x, point.x);
                            max_y = std::max(max_y, point.y);
                        };
                        const std::size_t first_segment = segment_start +
                            static_cast<std::size_t>(path.segment_offset);
                        const std::size_t last_segment = first_segment +
                            static_cast<std::size_t>(path.segment_count);
                        for (std::size_t segment_index = first_segment;
                             segment_index < last_segment;
                             ++segment_index) {
                            auto& segment = compiled_segments[segment_index];
                            deform_point(segment.p0);
                            deform_point(segment.p1);
                            if (segment.kind ==
                                    PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC ||
                                segment.kind ==
                                    PROGPU_NATIVE_PATH_SEGMENT_CUBIC) {
                                deform_point(segment.p2);
                            }
                            if (segment.kind ==
                                PROGPU_NATIVE_PATH_SEGMENT_CUBIC) {
                                deform_point(segment.p3);
                            }
                        }
                        path.min_x = min_x;
                        path.min_y = min_y;
                        path.max_x = max_x;
                        path.max_y = max_y;
                        // Guideline snapping may collapse an otherwise valid
                        // filled path onto a single device-coordinate line.
                        // Keep the snapped segments unchanged (and therefore
                        // empty), while giving the raster tile a finite,
                        // strictly positive descriptor extent.
                        if (path.max_x == path.min_x) {
                            path.max_x = std::nextafter(
                                path.min_x,
                                std::numeric_limits<float>::infinity());
                        }
                        if (path.max_y == path.min_y) {
                            path.max_y = std::nextafter(
                                path.min_y,
                                std::numeric_limits<float>::infinity());
                        }
                        path.transform = {
                            1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
                    }
                    path.segment_offset += segment_start;
                    if (path.boolean_node_count != 0U) {
                        path.boolean_node_offset += boolean_node_start;
                    }
                    compiled_paths.push_back(path);
                    compiled_source_frames.push_back(source_frame);
                    compiled_brush_indices.push_back(brush_index);
                }
                compiled_draws.push_back({
                    static_cast<std::uint32_t>(path_start * 6U),
                    static_cast<std::uint32_t>(path_count * 6U),
                    all_solid});
                compiled_draw_fast_kind.push_back(0U);
                compiled_draw_fast_index.push_back(0U);
            }
        } catch (const std::bad_alloc&) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The semantic path packed page could not be compiled.");
        }
        if (compiled_source_frames.size() != compiled_paths.size() ||
            compiled_paths.size() > semantic_path_count ||
            compiled_segments.size() > semantic_path_segment_count ||
            compiled_boolean_nodes.size() !=
                semantic_path_boolean_node_count ||
            compiled_brush_indices.size() != compiled_paths.size() ||
            compiled_draws.size() != semantic_path_draw_count ||
            compiled_draw_fast_kind.size() != semantic_path_draw_count ||
            compiled_draw_fast_index.size() != semantic_path_draw_count) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic path packed-page budget did not match compilation.");
        }
        semantic_path_page.paths = std::move(compiled_paths);
        semantic_path_page.source_frames = std::move(compiled_source_frames);
        semantic_path_page.segments = std::move(compiled_segments);
        semantic_path_page.boolean_nodes =
            std::move(compiled_boolean_nodes);
        semantic_path_page.brush_indices =
            std::move(compiled_brush_indices);
        semantic_path_page.draws = std::move(compiled_draws);
        semantic_path_page.draw_fast_kind = std::move(compiled_draw_fast_kind);
        semantic_path_page.draw_fast_index = std::move(compiled_draw_fast_index);
        semantic_path_page.monotone_area_draws = std::move(compiled_monotone_area_draws);
        compiled.own_monotone_area_pending = !compiled.monotone_area_instances.empty();
        semantic_path_page.scene_hash = path_replay_hash;
        semantic_path_page.dpi_scale = frame->dpi_scale;
        semantic_path_page.target_width = frame->width;
        semantic_path_page.target_height = frame->height;
        semantic_path_page.cache_valid = true;
        compiled.path_gpu_scene_hash = 0U;
    }

    if (semantic_path_draw_count != 0U &&
        compiled.path_gpu_scene_hash !=
            path_replay_hash) {
        if (semantic_path_page.paths.empty()) {
            compiled.path_cache_valid = true;
            compiled.path_gpu_cache_valid = true;
            compiled.path_gpu_scene_hash = path_replay_hash;
        } else {
            compiled.path_cache_valid = false;
            compiled.path_gpu_cache_valid = false;
        }
    }

    if (semantic_glyph_draw_count != 0U && !semantic_glyph_page_hit) {
        // Reuse retained page vectors in-place so heavy text frames avoid
        // tens of megabytes of per-frame heap allocation and page faults.
        semantic_glyph_page.cache_valid = false;
        auto& compiled_outlines = semantic_glyph_page.outlines;
        auto& compiled_outline_entries = semantic_glyph_page.outline_entries;
        auto& compiled_segments = semantic_glyph_page.segments;
        auto& compiled_glyphs = semantic_glyph_page.glyphs;
        auto& compiled_style_indices = semantic_glyph_page.style_indices;
        auto& compiled_inline_clips = semantic_glyph_page.inline_clips;
        auto& compiled_paint_indices = semantic_glyph_page.paint_indices;
        auto& compiled_rendering_modes = semantic_glyph_page.rendering_modes;
        auto& compiled_paints = semantic_glyph_page.paints;
        auto& compiled_paint_resources = semantic_glyph_page.paint_resources;
        auto& compiled_color_bitmaps = semantic_glyph_page.color_bitmaps;
        auto& compiled_color_pixels = semantic_glyph_page.color_pixels;
        auto& compiled_color_bitmap_indices = semantic_glyph_page.color_bitmap_indices;
        auto& compiled_draws = semantic_glyph_page.draws;
        compiled_outlines.clear();
        compiled_outline_entries.clear();
        compiled_segments.clear();
        compiled_glyphs.clear();
        compiled_style_indices.clear();
        compiled_inline_clips.clear();
        compiled_paint_indices.clear();
        compiled_rendering_modes.clear();
        compiled_paints.clear();
        compiled_paint_resources.clear();
        compiled_color_bitmaps.clear();
        compiled_color_pixels.clear();
        compiled_color_bitmap_indices.clear();
        compiled_draws.clear();
        struct compiled_glyph_resource_layout {
            std::size_t outline_start = 0U;
            std::size_t segment_start = 0U;
            std::size_t color_bitmap_start = 0U;
            std::size_t color_pixel_start = 0U;
            bool compiled = false;
            bool color = false;
        };
        std::vector<compiled_glyph_resource_layout> compiled_resources;
        std::unordered_map<semantic::glyph_resource_identity, std::uint32_t,
            semantic::glyph_resource_identity_hash> shared_glyph_resources;
        std::uint64_t shared_outline_count = 0U;
        std::uint64_t shared_segment_count = 0U;
        try {
            compiled_outlines.reserve(
                static_cast<std::size_t>(semantic_glyph_outline_count));
            // The registered outlines the frame names come first, each once;
            // the outlines carried by resources follow them.
            const auto& glyph_keys = compiled.glyph_keys;
            compiled_outlines.insert(
                compiled_outlines.end(),
                glyph_keys.outlines.begin(),
                glyph_keys.outlines.end());
            if (!glyph_keys.serials.empty()) {
                compiled_outline_entries.reserve(
                    static_cast<std::size_t>(semantic_glyph_outline_count));
                compiled_outline_entries = glyph_keys.serials;
            }
            compiled_segments.reserve(
                static_cast<std::size_t>(semantic_glyph_segment_count));
            compiled_glyphs.reserve(
                static_cast<std::size_t>(semantic_glyph_count));
            compiled_style_indices.reserve(
                static_cast<std::size_t>(semantic_glyph_count));
            compiled_inline_clips.reserve(
                static_cast<std::size_t>(semantic_glyph_count));
            compiled_paint_indices.reserve(static_cast<std::size_t>(semantic_glyph_count));
            compiled_rendering_modes.reserve(static_cast<std::size_t>(semantic_glyph_count));
            compiled_paints.reserve(semantic_glyph_paint_count);
            compiled_paint_resources.reserve(semantic_glyph_paint_count);
            compiled_color_bitmaps.reserve(static_cast<std::size_t>(
                semantic_color_glyph_bitmap_count));
            compiled_color_pixels.reserve(static_cast<std::size_t>(
                semantic_color_glyph_pixel_bytes));
            compiled_color_bitmap_indices.reserve(
                static_cast<std::size_t>(semantic_glyph_count));
            compiled_draws.reserve(semantic_glyph_draw_count);
            compiled_resources.resize(header.resource_count);
            // At most one entry per admitted glyph draw/resource, bounded by
            // the original preflight draw and compilation budgets. Color bitmap
            // resources keep their existing separate ownership and packing.
            shared_glyph_resources.reserve(std::min(
                header.resource_count, semantic_glyph_draw_count));
            semantic_state_cursor state_cursor(
                bytes, header, presentation.dpi_scale_x, presentation.dpi_scale_y);
            semantic_layer_target_cursor target_cursor(
                bytes,
                frame->width,
                frame->height,
                presentation);
            target_cursor.use_group_pages(&group_plan);
            for (const std::uint32_t index : active_glyph_cmds) {
                const auto command = read_command(index);
                const auto target_extent = target_cursor.advance(command);
                const auto source_state = state_cursor.advance(command);
                const auto state = localize_semantic_state(
                    source_state,
                    target_extent,
                    target_cursor.current_presentation(),
                    frame->dpi_scale);
                if (!semantic::is_glyph_command(command.kind)) {
                    continue;
                }
                const auto resource = read_resource(command.resource_index);
                const bool color_glyphs = is_color_glyph_resource(resource);
                const bool keyed_glyphs =
                    semantic::is_keyed_glyph_resource(resource);
                auto& resource_layout =
                    compiled_resources[command.resource_index];
                if (!resource_layout.compiled && !color_glyphs && !keyed_glyphs) {
                    const semantic::glyph_resource_identity identity{
                        resource.flags,
                        {bytes + resource.payload_offset, resource.payload_size},
                        {bytes + resource.auxiliary_offset, resource.auxiliary_size}};
                    const auto [entry, inserted] = shared_glyph_resources.try_emplace(
                        identity, command.resource_index);
                    if (!inserted) {
                        // Equality compares every original outline/segment byte,
                        // including raster size, bounds and subpixel phase. The
                        // first compiled resource owns this pack; all source draw,
                        // style, instance, clip and owner ordering remains intact.
                        resource_layout = compiled_resources[entry->second];
                        shared_outline_count += resource.payload_size /
                            sizeof(progpu_native_scene_glyph_outline);
                        shared_segment_count += resource.auxiliary_size /
                            sizeof(progpu_native_path_segment);
                    }
                }
                if (!resource_layout.compiled) {
                    resource_layout.outline_start = compiled_outlines.size();
                    resource_layout.segment_start = compiled_segments.size();
                    resource_layout.color_bitmap_start =
                        compiled_color_bitmaps.size();
                    resource_layout.color_pixel_start =
                        compiled_color_pixels.size();
                    resource_layout.color = color_glyphs;
                } else if (resource_layout.color != color_glyphs) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                        "A retained semantic glyph resource changed kind during compilation.");
                }
                const std::size_t outline_start =
                    resource_layout.outline_start;
                const std::size_t segment_start =
                    resource_layout.segment_start;
                const std::size_t color_bitmap_start =
                    resource_layout.color_bitmap_start;
                const std::size_t color_pixel_start =
                    resource_layout.color_pixel_start;
                const std::size_t glyph_start = compiled_glyphs.size();
                const std::size_t outline_count = color_glyphs
                    ? resource.payload_size /
                        sizeof(progpu_native_scene_color_glyph_bitmap)
                    : keyed_glyphs
                        ? resource.payload_size /
                            sizeof(progpu_native_scene_glyph_key)
                    : resource.payload_size /
                        sizeof(progpu_native_scene_glyph_outline);
                const std::size_t segment_count = color_glyphs || keyed_glyphs
                    ? 0U
                    : resource.auxiliary_size /
                        sizeof(progpu_native_path_segment);
                // Where the keys of a keyed resource start in the frame's
                // table of distinct registered outlines.
                const std::uint32_t* keyed_outline_indices = nullptr;
                if (keyed_glyphs) {
                    // Only a resource the preflight resolved has a start.
                    const bool resolved = command.resource_index <
                            glyph_keys.resource_starts.size() &&
                        command.resource_index <
                            semantic_glyph_resources_budgeted.size() &&
                        semantic_glyph_resources_budgeted[
                            command.resource_index] != 0U;
                    const auto key_start = resolved
                        ? glyph_keys.resource_starts[command.resource_index]
                        : glyph_keys.remap.size() + 1U;
                    if (key_start > glyph_keys.remap.size() ||
                        outline_count > glyph_keys.remap.size() - key_start) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "The registered glyph outlines of a frame changed after validation.");
                    }
                    keyed_outline_indices = glyph_keys.remap.data() + key_start;
                }
                std::uint32_t glyph_payload_offset = 0U;
                std::uint32_t glyph_count32 = 0U;
                if (!try_get_glyph_payload(
                        bytes,
                        command,
                        glyph_payload_offset,
                        glyph_count32)) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                        "The semantic glyph payload changed after validation.");
                }
                const std::size_t glyph_count = glyph_count32;
                std::uint32_t text_style_index =
                    PROGPU_NATIVE_SCENE_NO_INDEX;
                std::uint32_t paint_index = PROGPU_NATIVE_SCENE_NO_INDEX;
                std::uint32_t rendering_mode = PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE;
                if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN) {
                    progpu_native_scene_painted_glyph_draw draw{};
                    progpu_native_scene_glyph_paint paint{};
                    std::memcpy(&draw, bytes + command.payload_offset, sizeof(draw));
                    std::memcpy(&paint, bytes + command.payload_offset + sizeof(draw), sizeof(paint));
                    rendering_mode = draw.rendering_mode;
                    paint_index = static_cast<std::uint32_t>(compiled_paints.size());
                    if (paint.kind == PROGPU_NATIVE_SCENE_GLYPH_PAINT_MATERIAL) {
                        if (!try_get_draw_brush_index(semantic_brush_page, index, 0U, paint.brush_index))
                            return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                                "The original hinted material remap changed after validation.");
                    } else {
                        paint.source_offset_opacity[2] *= state.opacity;
                        const auto mode = (paint.flags & PROGPU_NATIVE_SCENE_GLYPH_PAINT_SAMPLING_MASK) >> 8U;
                        const auto sampling = mode == 0U ? static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR) :
                            mode == 1U ? static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST) : mode;
                        if (mode != 2U && paint.sampling[0] == 0.0F)
                            paint.sampling[0] = base_image_sampling_coefficient(engine->engine_flags, sampling);
                        for (auto* quad : {paint.texture_quad01, paint.texture_quad23}) {
                            quad[0] += state.transform.m31; quad[1] += state.transform.m32;
                            quad[2] += state.transform.m31; quad[3] += state.transform.m32;
                        }
                    }
                    paint.source_offset_opacity[0] += state.transform.m31;
                    paint.source_offset_opacity[1] += state.transform.m32;
                    // State localization/opacity arithmetic must remain finite
                    // before any immutable page or GPU binding is published.
                    if (!semantic::is_valid_glyph_paint(paint))
                        return engine->fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                            "The localized original hinted paint overflows its source frame.");
                    compiled_paints.push_back(paint);
                    const auto paint_resource = read_resource(draw.paint_resource_index);
                    compiled_paint_resources.push_back({paint_resource.resource_id, paint_resource.generation});
                }
                // Unstyled glyphs consume their inline color and do not depend
                // on the command-indexed retained text-style page. Its family-
                // local identity may therefore remain valid across unrelated
                // command insertions that change this command's global index.
                if ((command.flags &
                        PROGPU_NATIVE_SCENE_GLYPH_STYLED) != 0U &&
                    (!try_get_command_text_style_index(
                            semantic_text_style_page,
                            index,
                            text_style_index) ||
                        text_style_index ==
                            PROGPU_NATIVE_SCENE_NO_INDEX)) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                        "The semantic glyph text style changed after validation.");
                }
                if (!resource_layout.compiled && color_glyphs) {
                    compiled_color_pixels.insert(
                        compiled_color_pixels.end(),
                        bytes + resource.auxiliary_offset,
                        bytes + resource.auxiliary_offset +
                            resource.auxiliary_size);
                    for (std::size_t bitmap_index = 0U;
                         bitmap_index < outline_count;
                         ++bitmap_index) {
                        progpu_native_scene_color_glyph_bitmap bitmap{};
                        std::memcpy(
                            &bitmap,
                            bytes + resource.payload_offset +
                                bitmap_index * sizeof(bitmap),
                            sizeof(bitmap));
                        bitmap.pixel_offset += color_pixel_start;
                        compiled_color_bitmaps.push_back(bitmap);
                    }
                } else if (!resource_layout.compiled && !keyed_glyphs) {
                    const auto* source_segments = reinterpret_cast<
                        const progpu_native_path_segment*>(
                            bytes + resource.auxiliary_offset);
                    compiled_segments.insert(
                        compiled_segments.end(),
                        source_segments,
                        source_segments + segment_count);
                    for (std::size_t outline_index = 0U;
                         outline_index < outline_count;
                         ++outline_index) {
                        progpu_native_scene_glyph_outline outline{};
                        std::memcpy(
                            &outline,
                            bytes + resource.payload_offset +
                                outline_index * sizeof(outline),
                            sizeof(outline));
                        outline.segment_offset += segment_start;
                        compiled_outlines.push_back(outline);
                    }
                }
                resource_layout.compiled = true;
                std::uint32_t glyph_clip_packed = 0U;
                const auto glyph_draw_scissor = resolve_semantic_target_scissor(
                    source_state, target_extent, frame->width, frame->height, target_cursor.current_presentation());
                const auto glyph_pass_scissor = resolve_pass_scissor(
                    target_extent, target_cursor.current_presentation());
                const bool glyph_has_inline_scissor =
                    glyph_draw_scissor.drawable &&
                    !(glyph_draw_scissor == glyph_pass_scissor) &&
                    !command_contained_in_scissor(
                        command,
                        source_state,
                        glyph_draw_scissor,
                        target_extent,
                        target_cursor.current_presentation(),
                        2.0);
                    const bool glyph_uses_inline_clip =
                    paint_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                    command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN &&
                    resolve_inline_clip(
                        source_state,
                        target_extent,
                        target_cursor.current_presentation(),
                        glyph_has_inline_scissor ? &glyph_draw_scissor : nullptr,
                        glyph_clip_packed,
                        &command);
                const bool identity_state_transform =
                    state.transform.m11 == 1.0F && state.transform.m12 == 0.0F &&
                    state.transform.m21 == 0.0F && state.transform.m22 == 1.0F &&
                    state.transform.m31 == 0.0F && state.transform.m32 == 0.0F;
                const std::uint32_t effective_inline_clip =
                    glyph_uses_inline_clip ? glyph_clip_packed : 0U;
                compiled_style_indices.insert(
                    compiled_style_indices.end(), glyph_count, text_style_index);
                compiled_inline_clips.insert(
                    compiled_inline_clips.end(), glyph_count, effective_inline_clip);
                compiled_paint_indices.insert(
                    compiled_paint_indices.end(), glyph_count, paint_index);
                compiled_rendering_modes.insert(
                    compiled_rendering_modes.end(), glyph_count, rendering_mode);
                if (!color_glyphs) {
                    compiled_color_bitmap_indices.insert(
                        compiled_color_bitmap_indices.end(),
                        glyph_count,
                        PROGPU_NATIVE_SCENE_NO_INDEX);
                }
                const bool compact_glyphs =
                    command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN &&
                    (command.flags & PROGPU_NATIVE_SCENE_GLYPH_COMPACT) != 0U;
                float compact_scale = 1.0F;
                if (compact_glyphs) {
                    progpu_native_scene_glyph_draw draw_hdr{};
                    std::memcpy(&draw_hdr, bytes + command.payload_offset, sizeof(draw_hdr));
                    compact_scale = std::bit_cast<float>(draw_hdr.reserved0);
                }
                const bool bulk_keyed_identity =
                    identity_state_transform && !color_glyphs &&
                    keyed_outline_indices != nullptr &&
                    (text_style_index != PROGPU_NATIVE_SCENE_NO_INDEX ||
                        paint_index != PROGPU_NATIVE_SCENE_NO_INDEX);
                if (compact_glyphs && bulk_keyed_identity) {
                    const std::size_t dst_start = compiled_glyphs.size();
                    compiled_glyphs.resize(dst_start + glyph_count);
                    progpu_native_positioned_glyph* dst =
                        compiled_glyphs.data() + dst_start;
                    const std::byte* src_bytes = bytes + glyph_payload_offset;
                    for (std::size_t glyph_index = 0U;
                         glyph_index < glyph_count;
                         ++glyph_index) {
                        progpu_native_compact_glyph cg{};
                        std::memcpy(
                            &cg,
                            src_bytes + glyph_index * sizeof(cg),
                            sizeof(cg));
                        progpu_native_positioned_glyph& g = dst[glyph_index];
                        g.outline_index = keyed_outline_indices[cg.outline_index];
                        g.reserved = 0U;
                        g.position = {cg.x, cg.y};
                        g.basis_x = {1.0F, 0.0F};
                        g.basis_y = {0.0F, 1.0F};
                        g.color = {0.0F, 0.0F, 0.0F, 0.0F};
                        g.atlas_to_logical_scale = compact_scale;
                        g.bold_offset = 0.0F;
                        g.italic_skew = 0.0F;
                        g.reserved2 = 0.0F;
                    }
                } else if (bulk_keyed_identity) {
                    const std::size_t dst_start = compiled_glyphs.size();
                    compiled_glyphs.resize(dst_start + glyph_count);
                    progpu_native_positioned_glyph* dst =
                        compiled_glyphs.data() + dst_start;
                    std::memcpy(
                        dst,
                        bytes + glyph_payload_offset,
                        glyph_count * sizeof(progpu_native_positioned_glyph));
                    for (std::size_t glyph_index = 0U;
                         glyph_index < glyph_count;
                         ++glyph_index) {
                        dst[glyph_index].outline_index =
                            keyed_outline_indices[dst[glyph_index].outline_index];
                    }
                } else {
                    for (std::size_t glyph_index = 0U;
                         glyph_index < glyph_count;
                         ++glyph_index) {
                        progpu_native_positioned_glyph glyph{};
                        if (compact_glyphs) {
                            progpu_native_compact_glyph cg{};
                            std::memcpy(
                                &cg,
                                bytes + glyph_payload_offset +
                                    glyph_index * sizeof(cg),
                                sizeof(cg));
                            glyph.outline_index = cg.outline_index;
                            glyph.position = {cg.x, cg.y};
                            glyph.basis_x = {1.0F, 0.0F};
                            glyph.basis_y = {0.0F, 1.0F};
                            glyph.atlas_to_logical_scale = compact_scale;
                        } else {
                            std::memcpy(
                                &glyph,
                                bytes + glyph_payload_offset +
                                    glyph_index * sizeof(glyph),
                                sizeof(glyph));
                        }
                        if (text_style_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                            paint_index == PROGPU_NATIVE_SCENE_NO_INDEX) {
                            apply_semantic_state(glyph, state);
                        } else if (!identity_state_transform) {
                            apply_semantic_transform(glyph, state);
                        }
                        const std::uint32_t source_index = glyph.outline_index;
                        if (color_glyphs) {
                            compiled_color_bitmap_indices.push_back(
                                static_cast<std::uint32_t>(
                                    color_bitmap_start + source_index));
                            glyph.outline_index = 0U;
                        } else if (keyed_outline_indices != nullptr) {
                            glyph.outline_index = keyed_outline_indices[source_index];
                        } else {
                            glyph.outline_index += static_cast<std::uint32_t>(
                                outline_start);
                        }
                        compiled_glyphs.push_back(glyph);
                    }
                }
                const bool fast_glyph_bounds = identity_state_transform &&
                    !mapped_presentation && target_extent.x == 0U && target_extent.y == 0U &&
                    command.bounds_width > 0.0F && command.bounds_height > 0.0F &&
                    std::isfinite(command.bounds_x) && std::isfinite(command.bounds_y) &&
                    std::isfinite(command.bounds_width) && std::isfinite(command.bounds_height);
                compiled_draws.push_back({
                    static_cast<std::uint32_t>(glyph_start),
                    static_cast<std::uint32_t>(glyph_count),
                    paint_index,
                    glyph_uses_inline_clip,
                    glyph_uses_inline_clip && glyph_has_inline_scissor,
                    false,
                    fast_glyph_bounds,
                    glyph_draw_scissor.x,
                    glyph_draw_scissor.y,
                    glyph_draw_scissor.width,
                    glyph_draw_scissor.height,
                    {command.bounds_x, command.bounds_y},
                    {command.bounds_x + command.bounds_width, command.bounds_y + command.bounds_height}});
            }
            if (!compiled_outline_entries.empty()) {
                compiled_outline_entries.resize(compiled_outlines.size(), 0U);
            }
        } catch (const std::bad_alloc&) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The semantic glyph packed page could not be compiled.");
        }
        if (compiled_outlines.size() + shared_outline_count != semantic_glyph_outline_count ||
            compiled_segments.size() + shared_segment_count != semantic_glyph_segment_count ||
            compiled_glyphs.size() != semantic_glyph_count ||
            compiled_style_indices.size() != semantic_glyph_count ||
            compiled_paint_indices.size() != semantic_glyph_count ||
            compiled_rendering_modes.size() != semantic_glyph_count ||
            compiled_paints.size() != semantic_glyph_paint_count ||
            compiled_paint_resources.size() != semantic_glyph_paint_count ||
            compiled_color_bitmaps.size() !=
                semantic_color_glyph_bitmap_count ||
            compiled_color_pixels.size() !=
                semantic_color_glyph_pixel_bytes ||
            compiled_color_bitmap_indices.size() != semantic_glyph_count ||
            compiled_draws.size() != semantic_glyph_draw_count) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic glyph packed-page budget did not match compilation.");
        }
        engine->glyph_paint_owner_hash = 0U;
        semantic_glyph_page.color_rasters.clear();
        semantic_glyph_page.scene_hash = glyph_replay_hash;
        semantic_glyph_page.dpi_scale = frame->dpi_scale;
        semantic_glyph_page.target_width = frame->width;
        semantic_glyph_page.target_height = frame->height;
        semantic_glyph_page.cache_valid = true;
        compiled.glyph_gpu_scene_hash = 0U;
        compiled.glyph_cache_valid = false;
    }

    if (semantic_glyph_draw_count != 0U &&
        compiled.glyph_gpu_scene_hash !=
            glyph_replay_hash) {
        compiled.glyph_cache_valid = false;
        compiled.glyph_gpu_cache_valid = false;
    }
    if (semantic_glyph_draw_count != 0U &&
        !prepare_color_glyph_atlas(
            *engine,
            semantic_glyph_page,
            compiled.hashes.glyph,
            semantic_color_glyph_upload_bytes)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The semantic retained color-glyph atlas could not be prepared.");
    }

    const std::uint64_t submission_start = engine->submission_count;
    std::uint64_t picture_vertex_upload_bytes = 0U;
    std::uint64_t picture_index_upload_bytes = 0U;
    std::uint64_t semantic_image_vertex_upload_bytes = 0U;
    std::uint64_t semantic_image_index_upload_bytes = 0U;
    std::uint64_t semantic_image_texture_upload_bytes = 0U;
    std::uint64_t semantic_image_color_uniform_upload_bytes = 0U;
    if (semantic_image_draw_count != 0U && !semantic_image_page_hit) {
        const bool created_resources = engine->image_pipeline == nullptr;
        if (!create_image_resources(*engine)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic image WebGPU resources could not be created.");
        }
        if (semantic_has_image_color_matrices &&
            !create_image_mask_resources(*engine)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic image color-matrix WebGPU resources could not be created.");
        }
        std::vector<progpu::native::vector_vertex> vertices;
        std::vector<semantic_image_draw> compiled_draws;
        // Borrowed views remain owned by the first draw in this page. Repeated
        // picture instances rasterize once per resource, not once per draw.
        std::unordered_map<std::uint32_t, WGPUTextureView> picture_views;
        WGPUBuffer compiled_vertex_buffer = nullptr;
        const auto release_compiled = [&]() noexcept {
            for (auto& draw : compiled_draws) {
                semantic::release_semantic_image_blur_resources(draw);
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
            compiled_draws.clear();
            if (compiled_vertex_buffer != nullptr) {
                wgpuBufferDestroy(compiled_vertex_buffer);
                wgpuBufferRelease(compiled_vertex_buffer);
                compiled_vertex_buffer = nullptr;
            }
        };
        try {
            vertices.reserve(static_cast<std::size_t>(
                semantic_image_vertex_count));
            compiled_draws.reserve(semantic_image_draw_count);
            struct cached_image_bind_group {
                WGPUSampler sampler;
                WGPUTextureView view;
                WGPUBindGroup bind_group;
            };
            std::vector<cached_image_bind_group> page_image_bind_groups;
            page_image_bind_groups.reserve(16U);
            semantic_state_cursor state_cursor(
                bytes, header, presentation.dpi_scale_x, presentation.dpi_scale_y);
            semantic_layer_target_cursor target_cursor(
                bytes,
                frame->width,
                frame->height,
                presentation);
            target_cursor.use_group_pages(&group_plan);
            for (const std::uint32_t index : active_image_cmds) {
                const auto command = read_command(index);
                const auto target_extent = target_cursor.advance(command);
                const auto source_state = state_cursor.advance(command);
                const auto state = localize_semantic_state(
                    source_state,
                    target_extent,
                    target_cursor.current_presentation(),
                    frame->dpi_scale);
                if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE) {
                    continue;
                }
                const auto resource = read_resource(command.resource_index);
                progpu_native_scene_image_draw image{};
                std::memcpy(
                    &image,
                    bytes + command.payload_offset,
                    sizeof(image));
                apply_semantic_state(image, state);
                semantic_image_options image_options{};
                const bool external_image =
                    (resource.flags & PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE) != 0U;
                const bool picture_image = (resource.flags & PROGPU_NATIVE_SCENE_IMAGE_PICTURE) != 0U;
                const std::uint64_t validation_bytes = (external_image || picture_image)
                    ? static_cast<std::uint64_t>(image.row_bytes) *
                            (image.image_height - 1U) +
                        static_cast<std::uint64_t>(image.image_width) * 4U
                    : resource.payload_size;
                const auto* external_binding = external_image
                    ? engine->find_semantic_external_image_binding(
                        resource.resource_id,
                        resource.generation)
                    : nullptr;
                const auto* chroma_binding = external_image
                    ? engine->find_semantic_external_image_binding(
                        resource.resource_id,
                        resource.generation,
                        PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_CHROMA)
                    : nullptr;
                const auto* effect_mask_binding = external_image
                    ? engine->find_semantic_external_image_binding(
                        resource.resource_id,
                        resource.generation,
                        PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_MASK)
                    : nullptr;
                if (!validate_image_draw_payload(
                        bytes,
                        command,
                        image,
                        validation_bytes,
                        image_options, (resource.flags & PROGPU_NATIVE_SCENE_IMAGE_R8) != 0U ? 1U : 4U) ||
                    (external_image &&
                        (external_binding == nullptr ||
                            external_binding->width != image.image_width ||
                            external_binding->height != image.image_height))) {
                    release_compiled();
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                        "A retained image sampling payload is invalid.");
                }
                const bool cubic_sampling =
                    image.sampling == PROGPU_NATIVE_IMAGE_SAMPLING_CUBIC;
                const std::uint32_t first_vertex =
                    static_cast<std::uint32_t>(vertices.size());
                const float base_sampling = base_image_sampling_coefficient(
                    engine->engine_flags, image.sampling);
                const auto append_quad = [&image, &image_options, &vertices,
                    frame, cubic_sampling, base_sampling](
                    const progpu_native_scene_image_patch* patch) {
                    const auto& source = patch == nullptr
                        ? image.source_rect
                        : patch->source_rect;
                    const auto& destination = patch == nullptr
                        ? image.destination_rect
                        : patch->destination_rect;
                    const auto transform = patch == nullptr
                        ? image.transform
                        : progpu::native::compose_affine(
                            patch->transform,
                            image.transform);
                    float color[4]{};
                    float patch_kind = 0.0F;
                    float color_blend_mode = static_cast<float>(
                        (image.flags &
                            PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_U_MASK) >>
                        PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_U_SHIFT);
                    float patch_opacity = static_cast<float>(
                        (image.flags &
                            PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_V_MASK) >>
                        PROGPU_NATIVE_SCENE_IMAGE_ADDRESS_V_SHIFT);
                    if (patch == nullptr) {
                        semantic::resolve_image_vertex_color(
                            image,
                            image_options.has_effect,
                            color);
                    } else {
                        semantic::resolve_image_patch_vertex_attributes(
                            image,
                            *patch,
                            image_options.has_effect,
                            color,
                            patch_kind,
                            color_blend_mode,
                            patch_opacity);
                    }
                    const bool samples_texture = patch == nullptr ||
                        patch->kind !=
                            PROGPU_NATIVE_SCENE_IMAGE_PATCH_FIXED_COLOR;
                    const float x0 = destination.x;
                    const float y0 = destination.y;
                    const float x1 = x0 + destination.width;
                    const float y1 = y0 + destination.height;
                    const float u0 = samples_texture
                        ? source.x / static_cast<float>(image.image_width)
                        : 0.0F;
                    const float v0 = samples_texture
                        ? source.y / static_cast<float>(image.image_height)
                        : 0.0F;
                    const float u1 = samples_texture
                        ? (source.x + source.width) /
                            static_cast<float>(image.image_width)
                        : 1.0F;
                    const float v1 = samples_texture
                        ? (source.y + source.height) /
                            static_cast<float>(image.image_height)
                        : 1.0F;
                    constexpr std::array<std::uint32_t, 6U>
                        triangle_corners{0U, 1U, 2U, 0U, 2U, 3U};
                    constexpr std::array<
                        std::array<std::uint32_t, 2U>, 4U> corners{{
                        {0U, 0U}, {1U, 0U}, {1U, 1U}, {0U, 1U}
                    }};
                    const std::uint32_t vertex_count = patch == nullptr
                        ? 4U
                        : 6U;
                    for (std::uint32_t index = 0U;
                         index < vertex_count;
                         ++index) {
                        const auto& corner = corners[patch == nullptr
                            ? index
                            : triangle_corners[index]];
                        progpu::native::vector_vertex vertex{};
                        progpu::native::transform_point(
                            transform,
                            corner[0] == 0U ? x0 : x1,
                            corner[1] == 0U ? y0 : y1,
                            vertex.position[0],
                            vertex.position[1]);
                        if ((image.flags &
                                PROGPU_NATIVE_SCENE_IMAGE_SNAP_TO_PIXELS) !=
                            0U) {
                            semantic::snap_semantic_image_point(
                                vertex.position[0],
                                vertex.position[1],
                                frame->dpi_scale);
                        }
                        std::copy(
                            std::begin(color),
                            std::end(color),
                            std::begin(vertex.color));
                        vertex.texture_coordinate[0] =
                            corner[0] == 0U ? u0 : u1;
                        vertex.texture_coordinate[1] =
                            corner[1] == 0U ? v0 : v1;
                        vertex.brush_index = patch_kind;
                        vertex.shape_size[0] = cubic_sampling
                            ? image_options.cubic_b
                            : base_sampling;
                        vertex.shape_size[1] = cubic_sampling
                            ? image_options.cubic_c
                            : 0.5F;
                        vertex.corner_radius = color_blend_mode;
                        vertex.stroke_thickness = patch_opacity;
                        vertex.shape_type = 0.0F;
                        vertices.push_back(vertex);
                    }
                };
                if (image_options.patch_count == 0U) {
                    append_quad(nullptr);
                } else {
                    for (std::uint32_t patch_index = 0U;
                         patch_index < image_options.patch_count;
                         ++patch_index) {
                        progpu_native_scene_image_patch patch{};
                        std::memcpy(
                            &patch,
                            image_options.patch_bytes +
                                static_cast<std::size_t>(patch_index) *
                                    sizeof(patch),
                            sizeof(patch));
                        append_quad(&patch);
                    }
                }

                WGPUTextureDescriptor texture_descriptor{};
                texture_descriptor.label =
                    progpu::native::webgpu::string_view(
                        (resource.flags & PROGPU_NATIVE_SCENE_IMAGE_R8) != 0U
                            ? "ProGPU semantic retained R8 image"
                            : (resource.flags & PROGPU_NATIVE_SCENE_IMAGE_BGRA8) != 0U
                            ? "ProGPU semantic retained BGRA image"
                            : "ProGPU semantic retained RGBA image");
                texture_descriptor.usage = WGPUTextureUsage_TextureBinding |
                    WGPUTextureUsage_CopyDst;
                texture_descriptor.dimension = WGPUTextureDimension_2D;
                texture_descriptor.size = {
                    image.image_width, image.image_height, 1U};
                texture_descriptor.format =
                    (resource.flags & PROGPU_NATIVE_SCENE_IMAGE_R8) != 0U
                    ? WGPUTextureFormat_R8Unorm
                    : (resource.flags & PROGPU_NATIVE_SCENE_IMAGE_BGRA8) != 0U
                    ? WGPUTextureFormat_BGRA8Unorm
                    : WGPUTextureFormat_RGBA8Unorm;
                texture_descriptor.mipLevelCount = 1U;
                texture_descriptor.sampleCount = 1U;
                semantic_image_draw draw{};
                draw.first_vertex = first_vertex;
                draw.vertex_count = image_options.patch_count == 0U
                    ? 4U
                    : image_options.patch_count * 6U;
                draw.sampling = image.sampling;
                draw.has_color_matrix = image_options.has_color_matrix;
                draw.has_effect = image_options.has_effect;
                if (can_use_fast_instanced &&
                    image_options.patch_count == 0U &&
                    !draw.has_effect &&
                    !draw.has_color_matrix) {
                    const auto img_draw_scissor = resolve_semantic_target_scissor(
                        source_state, target_extent, frame->width, frame->height, target_cursor.current_presentation());
                    const auto img_pass_scissor = resolve_pass_scissor(
                        target_extent, target_cursor.current_presentation());
                    const bool img_needs_scissor =
                        img_draw_scissor.drawable &&
                        !(img_draw_scissor == img_pass_scissor) &&
                        !command_contained_in_scissor(
                            command,
                            source_state,
                            img_draw_scissor,
                            target_extent,
                            target_cursor.current_presentation(),
                            0.0);
                    const bool img_has_mask =
                        (source_state.flags & PROGPU_NATIVE_SCENE_STATE_MASK) != 0U &&
                        source_state.mask_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX;
                    std::uint32_t img_clip_packed = 0U;
                    if ((img_has_mask || img_needs_scissor) &&
                        resolve_inline_clip(
                            source_state,
                            target_extent,
                            target_cursor.current_presentation(),
                            img_needs_scissor ? &img_draw_scissor : nullptr,
                            img_clip_packed,
                            &command)) {
                        for (std::uint32_t vi = first_vertex; vi < first_vertex + draw.vertex_count; ++vi) {
                            std::memcpy(&vertices[vi].shape_type, &img_clip_packed, sizeof(std::uint32_t));
                        }
                        draw.uses_inline_clip = true;
                    }
                }
                const bool requires_chroma = draw.has_effect &&
                    image_options.effect.flags0[0] > 0.5F;
                if (requires_chroma && chroma_binding == nullptr) {
                    release_compiled();
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                        "A planar image effect is missing its chroma binding.");
                }
                const bool requires_effect_mask = draw.has_effect &&
                    image_options.effect.flags0[1] > 0.5F;
                if (requires_effect_mask && effect_mask_binding == nullptr) {
                    release_compiled();
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                        "An image effect is missing its mask binding.");
                }
                draw.has_effect_mask = requires_effect_mask;
                if (picture_image) {
                    const auto existing_picture = picture_views.find(command.resource_index);
                    if (existing_picture != picture_views.end()) {
                        draw.view = existing_picture->second;
                        progpu::native::webgpu::texture_view_add_ref(draw.view);
                    } else {
                        progpu_native_scene_picture_image picture{};
                        progpu_native_scene_presentation picture_presentation{};
                        progpu_native_scene_frame_metrics child_metrics{};
                        if (!semantic::read_semantic_picture_image(bytes + resource.payload_offset,
                                resource.payload_size, picture, picture_presentation) ||
                            !create_semantic_picture_image(*engine, picture, picture_presentation,
                                bytes + resource.auxiliary_offset, resource.auxiliary_size, draw, child_metrics)) {
                            release_compiled();
                            return engine->fail(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
                                "A retained picture image could not be rendered.");
                        }
                        semantic_image_texture_upload_bytes += child_metrics.texture_upload_bytes;
                        semantic_image_color_uniform_upload_bytes += child_metrics.uniform_upload_bytes;
                        picture_vertex_upload_bytes += child_metrics.vertex_upload_bytes;
                        picture_index_upload_bytes += child_metrics.index_upload_bytes;
                    }
                } else if (external_image) {
                    draw.view = external_binding->view;
                    progpu::native::webgpu::texture_view_add_ref(draw.view);
                } else {
                    // The texture of the image's content: made and written by the
                    // first draw of these pixels, shared by every later one.
                    const std::uint32_t bytes_per_pixel =
                        (resource.flags & PROGPU_NATIVE_SCENE_IMAGE_R8) != 0U ? 1U : 4U;
                    const std::uint64_t upload_bytes =
                        static_cast<std::uint64_t>(image.row_bytes) *
                            (image.image_height - 1U) +
                        static_cast<std::uint64_t>(image.image_width) * bytes_per_pixel;
                    const progpu_native_engine::semantic_image_texture_key key{
                        scene_stream_hash(bytes + resource.payload_offset,
                            static_cast<std::size_t>(upload_bytes)),
                        upload_bytes, image.image_width, image.image_height, image.row_bytes,
                        static_cast<std::uint32_t>(texture_descriptor.format)};
                    auto found = engine->semantic_image_textures.find(key);
                    if (found == engine->semantic_image_textures.end()) {
                        progpu_native_engine::semantic_image_texture made{};
                        made.texture = wgpuDeviceCreateTexture(
                            engine->device,
                            &texture_descriptor);
                        made.view = made.texture == nullptr
                            ? nullptr
                            : wgpuTextureCreateView(made.texture, nullptr);
                        if (made.view != nullptr) {
                            progpu::native::webgpu::image_copy_texture destination{};
                            destination.texture = made.texture;
                            destination.aspect = WGPUTextureAspect_All;
                            progpu::native::webgpu::texture_data_layout layout{};
                            layout.bytesPerRow = image.row_bytes;
                            layout.rowsPerImage = image.image_height;
                            const WGPUExtent3D extent{
                                image.image_width, image.image_height, 1U};
                            wgpuQueueWriteTexture(
                                engine->queue,
                                &destination,
                                bytes + resource.payload_offset,
                                static_cast<std::size_t>(upload_bytes),
                                &layout,
                                &extent);
                            semantic_image_texture_upload_bytes += upload_bytes;
                            try {
                                found = engine->semantic_image_textures.emplace(key, made).first;
                            } catch (...) {
                                wgpuTextureViewRelease(made.view);
                                wgpuTextureRelease(made.texture);
                                throw;
                            }
                        } else if (made.texture != nullptr) {
                            wgpuTextureRelease(made.texture);
                        }
                    }
                    if (found != engine->semantic_image_textures.end()) {
                        found->second.last_frame = engine->semantic_image_frame;
                        draw.view = found->second.view;
                        progpu::native::webgpu::texture_view_add_ref(draw.view);
                    }
                }
                const WGPUSampler image_sampler =
                    semantic::resolve_semantic_image_sampler(
                        *engine,
                        image.sampling,
                        image.max_anisotropy,
                        image.flags);
                if (draw.view != nullptr && image_sampler != nullptr) {
                    WGPUBindGroup cached_bg = nullptr;
                    std::uint32_t cached_bg_slot = 0U;
                    for (std::size_t bg_idx = 0U; bg_idx < page_image_bind_groups.size(); ++bg_idx) {
                        const auto& entry = page_image_bind_groups[bg_idx];
                        if (entry.sampler == image_sampler && entry.view == draw.view) {
                            cached_bg = entry.bind_group;
                            cached_bg_slot = static_cast<std::uint32_t>(bg_idx + 1U);
                            break;
                        }
                    }
                    if (cached_bg != nullptr) {
                        wgpuBindGroupAddRef(cached_bg);
                        draw.texture_bind_group = cached_bg;
                    } else {
                        draw.texture_bind_group = create_image_texture_bind_group(
                            *engine,
                            image_sampler,
                            draw.view,
                            "ProGPU semantic retained image bind group");
                        if (draw.texture_bind_group != nullptr && page_image_bind_groups.size() < 64U) {
                            page_image_bind_groups.push_back({image_sampler, draw.view, draw.texture_bind_group});
                            cached_bg_slot = static_cast<std::uint32_t>(page_image_bind_groups.size());
                        }
                    }
                    if (cached_bg_slot != 0U &&
                        !draw.has_effect &&
                        !draw.has_color_matrix &&
                        !draw.has_live_blur &&
                        draw.vertex_count == 4U) {
                        draw.batch_group_id = (cached_bg_slot << 1U) | (draw.uses_inline_clip ? 1U : 0U);
                    }
                    if (draw.has_color_matrix &&
                        !create_semantic_image_color_matrix_resources(
                            *engine,
                            draw.view,
                            image_options.color_matrix,
                            draw.color_matrix_buffer,
                            draw.color_matrix_bind_group)) {
                        draw.has_color_matrix = false;
                    }
                    progpu_native_scene_image_effect render_effect =
                        image_options.effect;
                    if (draw.has_effect &&
                        (render_effect.effects1[2] > 0.01F ||
                            (render_effect.flags &
                                PROGPU_NATIVE_SCENE_IMAGE_EFFECT_UNFILTERABLE_PLANAR) !=
                                0U) &&
                        !semantic::create_semantic_image_blur_resources(
                            *engine,
                            draw.view,
                            requires_chroma ? chroma_binding->view : nullptr,
                            image.image_width,
                            image.image_height,
                            render_effect,
                            draw)) {
                        draw.has_effect = false;
                    }
                    if (draw.has_live_blur) {
                        render_effect.effects1[2] = 0.0F;
                        render_effect.flags0[0] = 0.0F;
                        render_effect.flags = 0U;
                    }
                    if (draw.has_effect &&
                        !create_semantic_image_effect_resources(
                            *engine,
                            draw.has_live_blur
                                ? draw.blur_output_view
                                : draw.view,
                            requires_chroma && !draw.has_live_blur
                                ? chroma_binding->view
                                : nullptr,
                            requires_effect_mask
                                ? effect_mask_binding->view
                                : nullptr,
                            requires_effect_mask
                                ? effect_mask_binding->width
                                : 0U,
                            requires_effect_mask
                                ? effect_mask_binding->height
                                : 0U,
                            image_sampler,
                            render_effect,
                            draw.effect_uniform_buffer,
                            draw.effect_mask_uniform_buffer,
                            draw.effect_uniform_bind_group,
                            draw.effect_texture_bind_group,
                            draw.effect_dummy_mask_bind_group)) {
                        draw.has_effect = false;
                    }
                }
                if (!draw.has_effect && !draw.has_live_blur && draw.vertex_count != 0U &&
                    draw.first_vertex + draw.vertex_count <= vertices.size()) {
                    draw.bounded = true;
                    draw.bounds_min[0] = draw.bounds_min[1] = std::numeric_limits<float>::infinity();
                    draw.bounds_max[0] = draw.bounds_max[1] = -std::numeric_limits<float>::infinity();
                    for (std::uint32_t vertex = draw.first_vertex; vertex < draw.first_vertex + draw.vertex_count;
                         ++vertex) {
                        for (std::uint32_t axis = 0U; axis < 2U; ++axis) {
                            const float value = vertices[vertex].position[axis];
                            draw.bounded = draw.bounded && std::isfinite(value);
                            draw.bounds_min[axis] = std::min(draw.bounds_min[axis], value);
                            draw.bounds_max[axis] = std::max(draw.bounds_max[axis], value);
                        }
                    }
                }
                compiled_draws.push_back(draw);
                auto& retained_draw = compiled_draws.back();
                if (retained_draw.view == nullptr ||
                    retained_draw.texture_bind_group == nullptr ||
                    (image_options.has_color_matrix &&
                        retained_draw.color_matrix_bind_group == nullptr) ||
                    (image_options.has_effect &&
                        (retained_draw.effect_uniform_bind_group == nullptr ||
                            retained_draw.effect_texture_bind_group == nullptr ||
                            retained_draw.effect_dummy_mask_bind_group ==
                                nullptr))) {
                    release_compiled();
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "A semantic image page texture could not be allocated.");
                }
                if (picture_image)
                    picture_views.emplace(command.resource_index, retained_draw.view);
                semantic_image_color_uniform_upload_bytes +=
                    image_options.has_color_matrix
                    ? sizeof(progpu::native::gpu_mask_sampling_uniforms)
                    : image_options.has_effect
                    ? offsetof(
                        progpu_native_scene_image_effect,
                        struct_size) +
                        (draw.has_live_blur ? 1824U : 0U)
                    : 0U;
            }
        } catch (const std::bad_alloc&) {
            release_compiled();
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The semantic image packed page could not be compiled.");
        }
        const std::uint64_t vertex_bytes = vertices.size() *
            sizeof(progpu::native::vector_vertex);
        if (compiled_draws.size() != semantic_image_draw_count ||
            vertex_bytes != semantic_image_vertex_count *
                    sizeof(progpu::native::vector_vertex)) {
            release_compiled();
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic image packed-page budget did not match compilation.");
        }
        // A page that fits the buffer of the page before keeps it and writes what changed.
        const bool keep_vertex_buffer = semantic_image_page.vertex_buffer != nullptr &&
            vertex_bytes <= semantic_image_page.vertex_buffer_capacity;
        std::uint64_t allocated_vertex_capacity = vertex_bytes;
        if (!keep_vertex_buffer) {
            if (!progpu::native::try_calculate_buffer_capacity(
                    semantic_image_page.vertex_buffer_capacity,
                    vertex_bytes,
                    4096U,
                    engine->max_buffer_size,
                    allocated_vertex_capacity)) {
                allocated_vertex_capacity = vertex_bytes;
            }
            WGPUBufferDescriptor vertex_descriptor{};
            vertex_descriptor.label = progpu::native::webgpu::string_view(
                "ProGPU semantic image packed vertex page");
            vertex_descriptor.usage =
                WGPUBufferUsage_Vertex | WGPUBufferUsage_CopyDst;
            vertex_descriptor.size = allocated_vertex_capacity;
            compiled_vertex_buffer = wgpuDeviceCreateBuffer(
                engine->device,
                &vertex_descriptor);
            if (compiled_vertex_buffer == nullptr) {
                release_compiled();
                return engine->fail(
                    PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                    "The semantic image packed vertex page could not be allocated.");
            }
        }
        const WGPUBuffer image_vertex_target =
            keep_vertex_buffer ? semantic_image_page.vertex_buffer : compiled_vertex_buffer;
        const std::uint64_t image_vertex_capacity =
            keep_vertex_buffer ? semantic_image_page.vertex_buffer_capacity : allocated_vertex_capacity;
        progpu::native::range_upload_mirror image_vertex_mirror;
        if (keep_vertex_buffer) {
            image_vertex_mirror = std::move(semantic_image_page.vertex_mirror);
            // It outlives the release of the page below.
            semantic_image_page.vertex_buffer = nullptr;
        }
        // Keep the batched image vertex buffer across animated frames so we do
        // not destroy and reallocate it whenever image positions change.
        WGPUBuffer preserved_batched_image_buf = semantic_image_page.batched_vertex_buffer;
        const std::uint64_t preserved_batched_image_cap = semantic_image_page.batched_vertex_buffer_capacity;
        progpu::native::range_upload_mirror preserved_batched_image_mirror =
            std::move(semantic_image_page.batched_vertex_mirror);
        semantic_image_page.batched_vertex_buffer = nullptr;
        semantic_image_page.batched_vertex_buffer_capacity = 0U;
        semantic_image_vertex_upload_bytes = image_vertex_mirror.upload(
            std::as_bytes(std::span(vertices)),
            [engine, image_vertex_target](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                wgpuQueueWriteBuffer(engine->queue, image_vertex_target, offset, data, size);
            },
            engine->counted_uploads);
        engine->release_semantic_image_page();
        semantic_image_page.vertex_buffer = image_vertex_target;
        semantic_image_page.vertex_buffer_capacity = image_vertex_capacity;
        semantic_image_page.vertex_mirror = std::move(image_vertex_mirror);
        semantic_image_page.batched_vertex_buffer = preserved_batched_image_buf;
        semantic_image_page.batched_vertex_buffer_capacity = preserved_batched_image_cap;
        semantic_image_page.batched_vertex_mirror = std::move(preserved_batched_image_mirror);
        compiled_vertex_buffer = nullptr;
        semantic_image_page.vertex_bytes = vertex_bytes;
        semantic_image_page.cpu_vertices = std::move(vertices);
        semantic_image_page.draws = std::move(compiled_draws);
        semantic_image_page.scene_hash = image_replay_hash;
        semantic_image_page.dpi_scale = frame->dpi_scale;
        semantic_image_page.target_width = frame->width;
        semantic_image_page.target_height = frame->height;
        semantic_image_page.cache_valid = true;
        semantic_image_index_upload_bytes = created_resources
            ? 6U * sizeof(std::uint32_t)
            : 0U;
    }

    const bool any_glyph_uses_inline_clip = semantic_glyph_draw_count != 0U &&
        std::any_of(
            semantic_glyph_page.draws.begin(),
            semantic_glyph_page.draws.end(),
            [](const semantic_glyph_draw& draw) noexcept { return draw.uses_inline_clip; });
    const bool any_image_uses_inline_clip = semantic_image_draw_count != 0U &&
        std::any_of(
            semantic_image_page.draws.begin(),
            semantic_image_page.draws.end(),
            [](const semantic_image_draw& draw) noexcept { return draw.uses_inline_clip; });
    const bool uses_inline_clip_table =
        !compiled.solid_box_instances.empty() ||
        !compiled.stroke_instances.empty() ||
        !compiled.monotone_area_instances.empty() ||
        any_glyph_uses_inline_clip ||
        any_image_uses_inline_clip;
    if (can_use_fast_instanced &&
        uses_inline_clip_table &&
        (inline_clips_rebuilt || compiled.inline_analytic_clip_buffer == nullptr) &&
        !compiled.inline_analytic_clips.empty()) {
        const std::uint64_t clip_bytes =
            compiled.inline_analytic_clips.size() * sizeof(gpu_mask_sampling_uniforms);
        if (!ensure_inline_analytic_clip_buffer(*engine, clip_bytes)) {
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The inline analytic clip storage buffer could not be allocated.");
        }
        (void)compiled.inline_analytic_clip_mirror.upload(
            std::as_bytes(std::span(compiled.inline_analytic_clips)),
            [engine, buf = compiled.inline_analytic_clip_buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                wgpuQueueWriteBuffer(engine->queue, buf, offset, data, size);
            },
            engine->counted_uploads);
    }
    if (can_use_fast_instanced &&
        (!compiled.solid_box_instances.empty() || !compiled.stroke_instances.empty()) &&
        !ensure_native_fast_uniform_layout(*engine)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native fast instanced uniform layout could not be created.");
    }
    if (can_use_fast_instanced &&
        !compiled.monotone_area_instances.empty() &&
        !ensure_native_monotone_area_pipeline(*engine)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native instanced monotone-area pipeline could not be created.");
    }
    if (can_use_fast_instanced &&
        any_image_uses_inline_clip &&
        engine->image_texture_layout != nullptr &&
        !ensure_native_image_clip_pipeline(*engine)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native inline-clipped image pipeline could not be created.");
    }
    if (can_use_fast_instanced &&
        any_glyph_uses_inline_clip &&
        engine->text_atlas_layout != nullptr &&
        !ensure_native_text_upright_pipeline(*engine)) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The native inline-clipped upright text pipeline could not be created.");
    }

    if (capture_cpu_stages) {
        cpu_resource_end = cpu_clock::now();
        counting_before_encode = engine->upload_counters.counting_nanoseconds;
    }
    if (trace_encode_checkpoints) {
        trace_encode_checkpoint(
            "resources", cpu_preflight_end, cpu_resource_end,
            header.command_count, semantic_render_bundle_hit,
            compiled.render_bundle_spans.size());
    }

    std::uint32_t draw_calls = 0U;
    std::uint32_t family_switches = 0U;
    std::uint32_t previous_family = 0U;
    std::uint64_t vertex_upload_bytes =
        semantic_analytic_vertex_upload_bytes +
        semantic_image_vertex_upload_bytes + picture_vertex_upload_bytes;
    std::uint64_t index_upload_bytes =
        semantic_analytic_index_upload_bytes +
        semantic_image_index_upload_bytes + picture_index_upload_bytes;
    std::uint64_t texture_upload_bytes =
        semantic_image_texture_upload_bytes +
        semantic_color_glyph_upload_bytes;
    std::uint64_t uniform_upload_bytes =
        semantic_image_color_uniform_upload_bytes;
    std::uint64_t coverage_staging_bytes = 0U;
    std::uint64_t semantic_layer_vertex_upload_bytes = 0U;
    std::uint64_t semantic_layer_uniform_upload_bytes = 0U;
    std::uint64_t semantic_layer_mask_uniform_upload_bytes = 0U;
    std::uint64_t semantic_layer_effect_uniform_upload_bytes = 0U;
    std::uint32_t semantic_layer_effect_pass_count = 0U;
    std::uint32_t semantic_effect_operation_count = 0U;
    std::uint32_t semantic_effect_cache_hit_count = 0U;
    std::array<progpu::native::effects::semantic_output_cache,
        semantic::layer_slot_count>
        semantic_effect_working_caches{};
    std::array<bool, semantic::layer_slot_count>
        semantic_effect_cache_updates{};
    for (std::size_t index = 0U;
         index < semantic_effect_working_caches.size();
         ++index) {
        semantic_effect_working_caches[index] =
            engine->semantic_layer_slots[index].effect_output_cache;
    }
    const std::uint64_t payload_hash = engine->semantic_scene_hash;
    std::uint32_t semantic_analytic_draw_index = 0U;
    std::uint32_t semantic_path_draw_index = 0U;
    std::uint32_t semantic_glyph_draw_index = 0U;
    std::uint32_t semantic_image_draw_index = 0U;
    std::uint32_t semantic_3d_draw_index = 0U;

    const auto discard_encoder = [&]() noexcept {
        // Prepared coverage is not resident if its command encoder is abandoned.
        // The atlas cache may hold tiles that encoder was to write.
        engine->glyph_atlas_cache.clear();
        engine->glyph_raster_cache_valid = false;
        engine->path_atlas_cache.clear();
        compiled.glyph_cache_valid = false;
        compiled.glyph_gpu_cache_valid = false;
        if (engine->semantic_encoder != nullptr) {
            wgpuCommandEncoderRelease(engine->semantic_encoder);
            engine->semantic_encoder = nullptr;
        }
        engine->semantic_vector_mask_uses_shared_clip_resources = false;
    };
    const auto begin_encoder = [&]() noexcept {
        if (engine->semantic_encoder != nullptr) {
            return true;
        }
        WGPUCommandEncoderDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native semantic scene encoder");
        engine->semantic_encoder = wgpuDeviceCreateCommandEncoder(
            engine->device,
            &descriptor);
        return engine->semantic_encoder != nullptr;
    };
    const auto flush_encoder = [&]() noexcept {
        if (engine->semantic_encoder == nullptr) {
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }
        WGPUCommandEncoder encoder = engine->semantic_encoder;
        engine->semantic_encoder = nullptr;
        engine->semantic_vector_mask_uses_shared_clip_resources = false;
        WGPUCommandBufferDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view(
            "ProGPU native semantic scene commands");
        WGPUCommandBuffer command = wgpuCommandEncoderFinish(
            encoder,
            &descriptor);
        wgpuCommandEncoderRelease(encoder);
        if (command == nullptr) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic scene command buffer could not be finished.");
        }
        engine->submit(command);
        wgpuCommandBufferRelease(command);
        return PROGPU_NATIVE_STATUS_SUCCESS;
    };

    const auto note_family = [&](std::uint32_t family) noexcept {
        if (family != previous_family) {
            ++family_switches;
            previous_family = family;
        }
    };
    const auto reset_semantic_prepare_state = [&]() noexcept {
        engine->semantic_prepare_only = false;
        engine->semantic_load_target = false;
        compiled.path_draw_active = false;
        compiled.path_first_index = 0U;
        compiled.path_index_count = 0U;
        engine->semantic_path_materials_active = false;
        compiled.glyph_draw_active = false;
        compiled.glyph_first_instance = 0U;
        compiled.glyph_instance_count = 0U;
    };

    std::uint32_t profile_span_direct_count = 0U;
    std::uint32_t profile_span_kept_count = 0U;
    std::uint32_t profile_bundle_create_count = 0U;
    std::uint32_t profile_bundle_finish_count = 0U;
    std::uint32_t profile_bundle_release_count = 0U;
    std::uint32_t profile_bundle_draw_count = 0U;
    std::uint32_t profile_bundle_mask_count = 0U;
    std::array<std::uint32_t, 9U> profile_bundle_mask_kind_count{};
    std::uint32_t profile_bundle_advanced_blend_count = 0U;
    std::uint64_t profile_bundle_create_ns = 0U;
    std::uint64_t profile_bundle_finish_ns = 0U;
    std::uint64_t profile_bundle_release_ns = 0U;
    std::uint64_t profile_bundle_draw_ns = 0U;
    std::uint64_t profile_bundle_mask_ns = 0U;
    std::array<std::uint64_t, 9U> profile_bundle_mask_kind_ns{};
    std::uint64_t profile_bundle_advanced_blend_ns = 0U;
    const auto record_mask_profile = [&](
        const progpu_native_scene_resource& resource,
        const cpu_clock::time_point begin,
        bool created) {
        const auto elapsed_ns = stage_nanoseconds(begin, cpu_clock::now());
        ++profile_bundle_mask_count;
        profile_bundle_mask_ns += elapsed_ns;
        // Successful mask construction already validated the resource span.
        // Do not inspect malformed payloads merely for diagnostic attribution.
        if (!created) return;
        std::uint32_t kind = 0U;
        std::memcpy(&kind, bytes + resource.payload_offset +
            sizeof(std::uint32_t), sizeof(kind));
        if (kind >= profile_bundle_mask_kind_count.size()) return;
        ++profile_bundle_mask_kind_count[kind];
        profile_bundle_mask_kind_ns[kind] += elapsed_ns;
    };
    const bool band_needs_clear =
        band_cull_active &&
        !semantic_preserve_target_active &&
        band_damage.drawable;
    if ((semantic_draw_count != 0U ||
            semantic_has_materialized_layers ||
            band_needs_clear) &&
        !begin_encoder()) {
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic scene command encoder could not be created.");
    }

    if (engine->semantic_encoder != nullptr &&
        !semantic::encode_semantic_image_blurs(
            *engine,
            engine->semantic_encoder,
            semantic_image_page)) {
        discard_encoder();
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic image live-blur passes could not be encoded.");
    }

    if (semantic_path_draw_count != 0U &&
        !semantic_path_page.paths.empty() &&
        (!semantic_path_atlas_current ||
            compiled.path_gpu_scene_hash !=
                path_replay_hash ||
            !compiled.path_cache_valid ||
            !compiled.path_gpu_cache_valid)) {
        progpu_native_path_frame family{};
        family.struct_size = sizeof(family);
        family.width = frame->width;
        family.height = frame->height;
        family.dpi_scale = frame->dpi_scale;
        family.target_view = frame->target_view;
        family.clear_color = frame->clear_color;
#if SIZE_MAX == UINT64_MAX
        static_assert(sizeof(std::size_t) == sizeof(std::uint64_t));
        static_assert(sizeof(progpu_native_scene_path_fill) ==
            sizeof(progpu_native_path_fill));
        static_assert(offsetof(
            progpu_native_scene_path_fill,
            segment_offset) == offsetof(
            progpu_native_path_fill,
            segment_offset));
        static_assert(offsetof(
            progpu_native_scene_path_fill,
            fill_rule) == offsetof(
            progpu_native_path_fill,
            fill_rule));
        static_assert(sizeof(progpu_native_scene_path_boolean_node) ==
            sizeof(progpu_native_path_boolean_node));
        family.paths = reinterpret_cast<const progpu_native_path_fill*>(
            semantic_path_page.paths.data());
        family.path_count = semantic_path_page.paths.size();
        family.boolean_nodes = reinterpret_cast<const
            progpu_native_path_boolean_node*>(
                semantic_path_page.boolean_nodes.data());
        family.boolean_node_count =
            semantic_path_page.boolean_nodes.size();
#else
        std::vector<progpu_native_path_fill> translated_paths;
        std::vector<progpu_native_path_boolean_node>
            translated_boolean_nodes;
        try {
            translated_paths.reserve(semantic_path_page.paths.size());
            translated_boolean_nodes.reserve(
                semantic_path_page.boolean_nodes.size());
            for (const auto& source : semantic_path_page.paths) {
                if (source.segment_offset > SIZE_MAX ||
                    source.segment_count > SIZE_MAX ||
                    source.boolean_node_offset > SIZE_MAX ||
                    source.boolean_node_count > SIZE_MAX) {
                    discard_encoder();
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "A semantic path index exceeds the wasm32 address range.");
                }
                translated_paths.push_back({
                    static_cast<std::size_t>(source.segment_offset),
                    static_cast<std::size_t>(source.segment_count),
                    static_cast<std::size_t>(source.boolean_node_offset),
                    static_cast<std::size_t>(source.boolean_node_count),
                    source.min_x,
                    source.min_y,
                    source.max_x,
                    source.max_y,
                    source.color,
                    source.transform,
                    source.fill_rule,
                    source.sample_grid});
            }
            for (const auto& source : semantic_path_page.boolean_nodes) {
                if (source.segment_offset > SIZE_MAX ||
                    source.segment_count > SIZE_MAX) {
                    discard_encoder();
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "A semantic boolean-path index exceeds the wasm32 address range.");
                }
                translated_boolean_nodes.push_back({
                    static_cast<std::size_t>(source.segment_offset),
                    static_cast<std::size_t>(source.segment_count),
                    source.min_x,
                    source.min_y,
                    source.max_x,
                    source.max_y,
                    source.fill_rule,
                    source.kind,
                    source.reserved0,
                    source.reserved1});
            }
        } catch (const std::bad_alloc&) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The wasm32 semantic path translation could not be allocated.");
        }
        family.paths = translated_paths.data();
        family.path_count = translated_paths.size();
        family.boolean_nodes = translated_boolean_nodes.data();
        family.boolean_node_count = translated_boolean_nodes.size();
#endif
        family.segments = semantic_path_page.segments.data();
        family.segment_count = semantic_path_page.segments.size();
        family.flags =
            PROGPU_NATIVE_GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD;
        family.content_revision = revision32(path_replay_hash);
        progpu_native_path_frame_metrics family_metrics{};
        family_metrics.struct_size = sizeof(family_metrics);
        engine->semantic_prepare_only = true;
        compiled.path_draw_active = true;
        engine->semantic_path_materials_active = true;
        compiled.path_first_index =
            semantic_path_page.draws.front().first_index;
        compiled.path_index_count =
            semantic_path_page.draws.front().index_count;
        const auto status = progpu_native_engine_render_paths(
            engine, &family, &family_metrics);
        reset_semantic_prepare_state();
        vertex_upload_bytes += family_metrics.vertex_upload_bytes;
        index_upload_bytes += family_metrics.index_upload_bytes;
        uniform_upload_bytes += family_metrics.uniform_upload_bytes;
        coverage_staging_bytes += family_metrics.coverage_staging_bytes;
        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
            discard_encoder();
            return status;
        }
        compiled.path_gpu_scene_hash =
            path_replay_hash;
    }

    if (semantic_glyph_draw_count != 0U &&
        (!semantic_glyph_atlas_current ||
            compiled.glyph_gpu_scene_hash !=
                glyph_replay_hash ||
            !compiled.glyph_cache_valid ||
            !compiled.glyph_gpu_cache_valid)) {
        progpu_native_glyph_frame family{};
        family.struct_size = sizeof(family);
        family.width = frame->width;
        family.height = frame->height;
        family.dpi_scale = frame->dpi_scale;
        family.target_view = frame->target_view;
        family.clear_color = frame->clear_color;
#if SIZE_MAX == UINT64_MAX
        static_assert(sizeof(std::size_t) == sizeof(std::uint64_t));
        static_assert(sizeof(progpu_native_scene_glyph_outline) ==
            sizeof(progpu_native_glyph_outline));
        static_assert(offsetof(
            progpu_native_scene_glyph_outline,
            segment_offset) == offsetof(
            progpu_native_glyph_outline,
            segment_offset));
        static_assert(offsetof(
            progpu_native_scene_glyph_outline,
            raster_scale) == offsetof(
            progpu_native_glyph_outline,
            raster_scale));
        family.outlines = reinterpret_cast<
            const progpu_native_glyph_outline*>(
                semantic_glyph_page.outlines.data());
        family.outline_count = semantic_glyph_page.outlines.size();
#else
        std::vector<progpu_native_glyph_outline> translated_outlines;
        try {
            translated_outlines.reserve(
                semantic_glyph_page.outlines.size());
            for (const auto& source : semantic_glyph_page.outlines) {
                if (source.segment_offset > SIZE_MAX ||
                    source.segment_count > SIZE_MAX) {
                    discard_encoder();
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "A semantic glyph index exceeds the wasm32 address range.");
                }
                translated_outlines.push_back({
                    static_cast<std::size_t>(source.segment_offset),
                    static_cast<std::size_t>(source.segment_count),
                    source.min_x,
                    source.min_y,
                    source.max_x,
                    source.max_y,
                    source.raster_scale,
                    source.subpixel_x});
            }
        } catch (const std::bad_alloc&) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The wasm32 semantic glyph translation could not be allocated.");
        }
        family.outlines = translated_outlines.data();
        family.outline_count = translated_outlines.size();
#endif
        family.segments = semantic_glyph_page.segments.data();
        family.segment_count = semantic_glyph_page.segments.size();
        family.glyphs = semantic_glyph_page.glyphs.data();
        family.glyph_count = semantic_glyph_page.glyphs.size();
        family.flags =
            PROGPU_NATIVE_GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD;
        family.content_revision = revision32(glyph_replay_hash);
        progpu_native_glyph_frame_metrics family_metrics{};
        family_metrics.struct_size = sizeof(family_metrics);
        engine->semantic_prepare_only = true;
        compiled.glyph_draw_active = true;
        compiled.glyph_first_instance =
            semantic_glyph_page.draws.front().first_instance;
        compiled.glyph_instance_count =
            semantic_glyph_page.draws.front().instance_count;
        const auto status = progpu_native_engine_render_glyphs(
            engine, &family, &family_metrics);
        reset_semantic_prepare_state();
        vertex_upload_bytes += family_metrics.instance_upload_bytes;
        uniform_upload_bytes += family_metrics.uniform_upload_bytes;
        coverage_staging_bytes += family_metrics.coverage_staging_bytes;
        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
            discard_encoder();
            return status;
        }
        compiled.glyph_gpu_scene_hash =
            glyph_replay_hash;
    }

    std::uint64_t glyph_paint_upload_bytes = 0U;
    if (semantic_glyph_paint_count != 0U &&
        (!semantic::prepare_glyph_paints(*engine, glyph_replay_hash, glyph_paint_upload_bytes) ||
            (semantic_has_masked_glyphs && !semantic::prepare_glyph_paint_pipelines(*engine, true, false)) ||
            (semantic_has_text_mask_chains && !semantic::prepare_glyph_paint_pipelines(*engine, true, true)))) {
        discard_encoder();
        return engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
            "The original hinted glyph paint GPU resources could not be prepared.");
    }
    uniform_upload_bytes += glyph_paint_upload_bytes;
    if (semantic_has_masked_glyphs &&
        !create_text_masked_pipeline(*engine)) {
        discard_encoder();
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic per-draw masked glyph pipeline could not be created.");
    }
    if (semantic_has_masked_images &&
        !create_image_mask_resources(*engine)) {
        discard_encoder();
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic per-draw masked image pipeline could not be created.");
    }
    if (semantic_has_vector_mask_chains &&
        !create_semantic_vector_mask_chain_pipeline(*engine)) {
        discard_encoder();
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic bounded vector mask-chain pipeline could not be created.");
    }
    if (semantic_has_text_mask_chains &&
        !create_semantic_text_mask_chain_pipeline(*engine)) {
        discard_encoder();
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic bounded text mask-chain pipeline could not be created.");
    }
    if (semantic_has_image_mask_chains &&
        !create_semantic_image_mask_chain_pipelines(*engine)) {
        discard_encoder();
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic bounded image mask-chain pipelines could not be created.");
    }

    gpu_uniforms uniforms = create_uniforms(
        frame->width,
        frame->height,
        frame->dpi_scale);
    // Ordinary semantic root passes explicitly encode the physical viewport.
    // Destination/layer slots retain their separate uncertified uniforms.
    if (!semantic_destination_sampling_active) {
        certify_root_glyph_coverage_frame(uniforms,
            frame->width, frame->height, 0.0F, 0.0F,
            static_cast<float>(frame->width),
            static_cast<float>(frame->height));
    }
    if (semantic_analytic_draw_count != 0U ||
        semantic_path_draw_count != 0U ||
        semantic_glyph_draw_count != 0U ||
        uses_inline_clip_table) {
        const bool has_vector_work =
            semantic_analytic_draw_count != 0U ||
            (semantic_path_draw_count != 0U && !semantic_path_page.paths.empty());
        if (has_vector_work
                ? engine->analytic_pipeline == nullptr &&
                    !create_analytic_pipeline(*engine)
                : !create_analytic_resources(*engine)) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic vector pipeline could not be created.");
        }
        // A retained group's compile draws nothing: the root pass of its tree
        // writes the frame uniforms it draws with.
        const bool uploaded = !engine->semantic_compile_only &&
            engine->upload_uniform_if_changed(
                engine->analytic_uniform_buffer,
                uniforms,
                engine->cached_analytic_uniforms,
                engine->analytic_uniform_cache_valid);
        uniform_upload_bytes += uploaded ? sizeof(gpu_uniforms) : 0U;
    }
    if (semantic_image_draw_count != 0U) {
        if (!create_image_resources(*engine)) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic image pipeline could not be created.");
        }
        const bool uploaded = engine->upload_uniform_if_changed(
            engine->image_uniform_buffer,
            uniforms,
            engine->cached_image_uniforms,
            engine->image_uniform_cache_valid);
        uniform_upload_bytes += uploaded ? sizeof(gpu_uniforms) : 0U;
    }
    std::uint64_t semantic_3d_upload_bytes = 0U;
    if (semantic_3d_draw_count != 0U) {
        const auto status = compile_semantic_3d_page(
            *engine,
            bytes,
            header,
            *frame,
            semantic_3d_draw_count,
            semantic_3d_upload_bytes);
        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
            discard_encoder();
            return status;
        }
        if (!prepare_semantic_depth_resources(
                *engine,
                layer_budget,
                cache_budget,
                frame->width,
                frame->height)) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The native retained 3D depth targets could not be prepared.");
        }
        vertex_upload_bytes += semantic_3d_upload_bytes;
    }
    if (semantic_has_materialized_layers) {
        const std::uint32_t semantic_layer_quad_count =
            semantic_materialized_layer_count +
            semantic_perspective_layer_count * 2U +
            semantic_advanced_layer_count * 2U +
            (semantic_destination_sampling_active ? 1U : 0U) +
            semantic_effected_backdrop_layer_count;
        if ((semantic_has_layer_masks || semantic_has_state_masks) &&
            !create_layer_mask_binding_resources(*engine)) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The retained semantic layer-mask bindings could not be prepared.");
        }
        if (semantic_has_builtin_effects &&
            (!create_gaussian_effect_resources(*engine) ||
             (semantic_has_drop_shadows &&
                !create_drop_shadow_effect_resources(*engine)) ||
             !ensure_semantic_effect_uniform_buffer(
                *engine,
                semantic_effect_uniform_bytes))) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The retained semantic effect-chain resources could not be prepared.");
        }
        if (!prepare_semantic_layer_resources(
                *engine,
                layer_budget,
                cache_budget,
                frame->width,
                frame->height,
                frame->dpi_scale,
                semantic_layer_quad_count,
                semantic_layer_uniform_upload_bytes,
                group_plan.page_count)) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The bounded semantic isolated-layer GPU pool could not be prepared.");
        }
        std::uint64_t advanced_uniform_upload_bytes = 0U;
        if (!prepare_semantic_advanced_blend_resources(
                *engine,
                frame->width,
                frame->height,
                std::max(semantic_advanced_target_width, 1U),
                std::max(semantic_advanced_target_height, 1U),
                std::max(semantic_advanced_source_width, 1U),
                std::max(semantic_advanced_source_height, 1U),
                semantic_advanced_layer_count,
                semantic_root_advanced_layer_count != 0U,
                semantic_needs_layer_coverage,
                frame->dpi_scale,
                advanced_uniform_upload_bytes)) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The bounded semantic destination-aware blend pool could not be prepared.");
        }
        semantic_layer_uniform_upload_bytes +=
            advanced_uniform_upload_bytes;
        std::uint64_t backdrop_uniform_upload_bytes = 0U;
        if (!prepare_semantic_backdrop_resources(
                *engine,
                frame->width,
                frame->height,
                semantic_root_backdrop_layer_count,
                frame->dpi_scale,
                backdrop_uniform_upload_bytes)) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The bounded semantic backdrop-capture root could not be prepared.");
        }
        semantic_layer_uniform_upload_bytes +=
            backdrop_uniform_upload_bytes;
    }
    engine->semantic_destination_sampling_active =
        semantic_destination_sampling_active;
    if (trace_encode_checkpoints) {
        cpu_prepare_end = cpu_clock::now();
        trace_encode_checkpoint(
            "prepare", cpu_resource_end, cpu_prepare_end,
            header.command_count, semantic_render_bundle_hit,
            compiled.render_bundle_spans.size());
    }

    if ((semantic_draw_count != 0U ||
            semantic_has_materialized_layers) &&
        !compiled.render_bundle_valid) {
        std::vector<semantic_render_bundle_span> compiled_spans;
        std::vector<semantic_effect_dispatch> compiled_effect_dispatches;
        std::vector<std::byte> semantic_effect_uniform_data;
        std::vector<progpu::native::vector_vertex>
            semantic_layer_vertices;
        std::size_t expected_semantic_layer_vertices =
            static_cast<std::size_t>(
                semantic_materialized_layer_count +
                semantic_advanced_layer_count * 2U +
                (semantic_destination_sampling_active ? 1U : 0U) +
                semantic_effected_backdrop_layer_count) * 4U;
        try {
            compiled_spans.reserve(std::min<std::size_t>(header.command_count, 512U));
            compiled_effect_dispatches.reserve(semantic_effect_node_count);
            semantic_effect_uniform_data.resize(
                static_cast<std::size_t>(semantic_effect_uniform_bytes));
            semantic_layer_vertices.reserve(
                expected_semantic_layer_vertices +
                static_cast<std::size_t>(semantic_perspective_layer_count) * 5U);
        } catch (const std::bad_alloc&) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The retained semantic clip-span table could not be allocated.");
        }
        // A span that uses depth is encoded into a bundle at once, as its
        // draws are. Every other span records its commands: they are
        // replayed into the pass, or come from a bundle kept for them.
        WGPURenderBundleEncoder bundle_encoder = nullptr;
        compiled.span_commands.clear();
        auto& compiled_commands = compiled.span_commands;
        bool recording_span = false;
        compiled.span_bundles.begin_compile();
        std::uint32_t semantic_effect_uniform_cursor = 0U;
        std::uint32_t active_bundle_draw_count = 0U;
        bool active_bundle_uses_depth = false;
        semantic_scissor active_scissor{};
        bool has_active_scissor = false;
        std::uint32_t active_target_layer =
            PROGPU_NATIVE_SCENE_NO_INDEX;
        std::uint32_t active_mask_resource_index =
            PROGPU_NATIVE_SCENE_NO_INDEX;
        semantic_render_bundle_span active_mask{};
        using pending_draw_kind = semantic_pending_draw_kind;
        using pending_image = semantic_pending_image;
        using pending_batch = semantic_pending_batch;
        // A scissor and a mask of the active run. A state without a mask is found
        // again when a later span of the run has its scissor; a mask is bound for
        // each span that names it, as before. The state owns its mask resources
        // until the first span written for it takes them.
        struct span_mask {
            WGPUBuffer mask_uniform_buffer = nullptr;
            WGPUBuffer mask_chain_uniform_buffer = nullptr;
            WGPUTexture mask_texture = nullptr;
            WGPUTextureView mask_texture_view = nullptr;
            WGPUBindGroup mask_bind_group = nullptr;
            WGPUBindGroup mask_chain_bind_group = nullptr;
            std::uint32_t mask_slot = progpu::native::mask_slots::no_slot;
            std::uint32_t mask_uniform_upload_bytes = 0U;
        };
        struct run_state {
            semantic_scissor scissor{};
            std::uint32_t mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            span_mask mask{};
            bool written = false;
        };
        // A run ends at a span of another kind or target before it has more states.
        constexpr std::size_t run_state_capacity = 512U;
        // The first state is kept here, the others in run_more: a run of one
        // state, as every compile that keeps the drawing order has, allocates
        // nothing.
        run_state run_first{};
        std::vector<run_state> run_more;
        std::uint32_t run_state_count = 0U;
        const auto run_at = [&](std::uint32_t state) noexcept -> run_state& {
            return state == 0U ? run_first : run_more[state - 1U];
        };
        std::uint32_t active_run_state = 0U;
        // The span being written while a run is encoded: its state and first command.
        std::uint32_t out_state = 0U;
        bool out_open = false;
        std::size_t out_command_begin = 0U;
        semantic_scissor out_tight_scissor{};
        bool out_tight_scissor_valid = false;
        semantic_scissor active_command_scissor{};
        const auto union_semantic_scissors = [](
            const semantic_scissor& a,
            const semantic_scissor& b) noexcept -> semantic_scissor {
            if (!a.drawable) {
                return b;
            }
            if (!b.drawable) {
                return a;
            }
            const std::uint32_t x0 = std::min(a.x, b.x);
            const std::uint32_t y0 = std::min(a.y, b.y);
            const std::uint64_t x1 = std::max(
                static_cast<std::uint64_t>(a.x) + a.width,
                static_cast<std::uint64_t>(b.x) + b.width);
            const std::uint64_t y1 = std::max(
                static_cast<std::uint64_t>(a.y) + a.height,
                static_cast<std::uint64_t>(b.y) + b.height);
            return semantic_scissor{
                x0, y0,
                static_cast<std::uint32_t>(x1 - x0),
                static_cast<std::uint32_t>(y1 - y0),
                true};
        };
        auto& run_sort = engine->scratch_run_sort;
        auto& span_draws = engine->scratch_span_draws;
        run_sort.clear();
        span_draws.clear();
        pending_batch single_draw{};
        bool has_single_draw = false;
        auto& span_levels = engine->scratch_span_levels;
        auto& span_order = engine->scratch_span_order;
        auto& span_group_starts = engine->scratch_span_group_starts;
        auto& reusable_level_grid = engine->scratch_level_grid;
        span_levels.clear();
        span_order.clear();
        span_group_starts.clear();
        const bool batches_reorder = !engine->semantic_compile_only && !compiled.late_translation;
        bool used_raw_analytic_indices = false;
        bool used_raw_solid_box = false;
        bool used_raw_stroke = false;
        bool used_raw_monotone_area = false;
        bool used_raw_glyph = false;
        bool used_inline_layer_composite = false;
        compiled.batched_analytic_indices.clear();
        compiled.batched_path_indices.clear();
        compiled.batched_glyph_instances.clear();
        compiled.batched_upright_glyph_instances.clear();
        compiled.batched_solid_box_instances.clear();
        compiled.batched_ui_batch_instances.clear();
        semantic_image_page.batched_vertices.clear();
        compiled.batched_stroke_instances.clear();
        compiled.batched_monotone_area_instances.clear();
        const std::size_t upright_glyph_count =
            compiled.glyph_instances.size() + compiled.upright_glyph_instances.size();
        if (upright_glyph_count > compiled.batched_upright_glyph_instances.capacity()) {
            compiled.batched_upright_glyph_instances.reserve(upright_glyph_count);
        }
        if (compiled.solid_box_instances.size() > compiled.batched_solid_box_instances.capacity()) {
            compiled.batched_solid_box_instances.reserve(compiled.solid_box_instances.size());
        }
        if (compiled.stroke_instances.size() > compiled.batched_stroke_instances.capacity()) {
            compiled.batched_stroke_instances.reserve(compiled.stroke_instances.size());
        }
        if (compiled.monotone_area_instances.size() > compiled.batched_monotone_area_instances.capacity()) {
            compiled.batched_monotone_area_instances.reserve(compiled.monotone_area_instances.size());
        }
        const std::size_t initial_span_draws_reserve =
            std::min<std::size_t>(semantic_draw_count, 2048U);
        if (initial_span_draws_reserve > span_draws.capacity()) {
            span_draws.reserve(initial_span_draws_reserve);
        }
        struct saved_page_span {
            bool active = false;
            run_state run_first{};
            std::vector<run_state> run_more;
            std::uint32_t run_state_count = 0U;
            std::uint32_t active_run_state = 0U;
            std::vector<pending_batch> span_draws;
            semantic_scissor active_scissor{};
            std::uint32_t active_target_layer = PROGPU_NATIVE_SCENE_NO_INDEX;
            std::uint32_t active_mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
            std::uint32_t active_bundle_draw_count = 0U;
            semantic_render_bundle_span active_mask{};
        };
        std::array<saved_page_span, 4U> deferred_page_spans{};
        saved_page_span deferred_root_span{};
        // The batched index buffers hold at most the indices of their pages; the
        // command lists name them while they are recorded.
        const auto ensure_batched_buffer = [&](WGPUBuffer& buffer, std::uint64_t& capacity, std::uint64_t count,
                                               progpu::native::webgpu::buffer_usage_flags usage, const char* label) -> bool {
            const std::uint64_t bytes = std::max<std::uint64_t>(count, 256U);
            if (buffer != nullptr && capacity >= bytes) {
                return false;
            }
            if (buffer != nullptr) {
                wgpuBufferDestroy(buffer);
                wgpuBufferRelease(buffer);
                buffer = nullptr;
            }
            capacity = 0U;
            WGPUBufferDescriptor descriptor{};
            descriptor.label = progpu::native::webgpu::string_view(label);
            descriptor.usage = usage | WGPUBufferUsage_CopyDst;
            descriptor.size = std::max<std::uint64_t>(bytes, bytes + bytes / 4U) & ~std::uint64_t{3U};
            if (descriptor.size <= engine->max_buffer_size) {
                buffer = wgpuDeviceCreateBuffer(engine->device, &descriptor);
                capacity = buffer != nullptr ? descriptor.size : 0U;
            }
            return true;
        };
        if (batches_reorder && semantic_draw_count > 0U) {
            if (!compiled.indices.empty()) {
                if (ensure_batched_buffer(compiled.batched_analytic_index_buffer, compiled.batched_analytic_index_capacity,
                        compiled.indices.size() * sizeof(std::uint32_t),
                        WGPUBufferUsage_Index, "ProGPU semantic batched analytic indices")) {
                    compiled.batched_analytic_index_mirror.invalidate();
                }
            }
            if (!compiled.path_indices.empty()) {
                if (ensure_batched_buffer(compiled.batched_path_index_buffer, compiled.batched_path_index_capacity,
                        compiled.path_indices.size() * sizeof(std::uint32_t),
                        WGPUBufferUsage_Index, "ProGPU semantic batched path indices")) {
                    compiled.batched_path_index_mirror.invalidate();
                }
            }
            const bool has_unpainted_glyph_draw = !compiled.glyph_instances.empty() &&
                std::any_of(
                    semantic_glyph_page.draws.begin(),
                    semantic_glyph_page.draws.end(),
                    [](const semantic_glyph_draw& draw) noexcept {
                        return draw.paint_index == PROGPU_NATIVE_SCENE_NO_INDEX;
                    });
            if (has_unpainted_glyph_draw) {
                if (ensure_batched_buffer(compiled.batched_glyph_buffer, compiled.batched_glyph_capacity,
                        compiled.glyph_instances.size() * sizeof(gpu_glyph_instance),
                        WGPUBufferUsage_Vertex, "ProGPU semantic batched glyph instances")) {
                    compiled.batched_glyph_mirror.invalidate();
                }
            }
            if (upright_glyph_count != 0U &&
                (compiled.upright_glyphs_direct ||
                    engine->native_text_upright_pipeline != nullptr)) {
                if (ensure_batched_buffer(compiled.batched_upright_glyph_buffer, compiled.batched_upright_glyph_capacity,
                        upright_glyph_count * sizeof(progpu::native::gpu_upright_glyph_instance),
                        WGPUBufferUsage_Vertex, "ProGPU semantic batched upright glyph instances")) {
                    compiled.batched_upright_glyph_mirror.invalidate();
                }
            }
            if (!compiled.solid_box_instances.empty()) {
                if (ensure_batched_buffer(compiled.batched_solid_box_buffer, compiled.batched_solid_box_capacity,
                        compiled.solid_box_instances.size() * sizeof(gpu_solid_box_instance),
                        WGPUBufferUsage_Vertex, "ProGPU semantic batched solid-box instances")) {
                    compiled.batched_solid_box_mirror.invalidate();
                }
                if ((compiled.upright_glyphs_direct || !compiled.upright_glyph_instances.empty()) &&
                    upright_glyph_count != 0U) {
                    const std::size_t ui_batch_count =
                        compiled.solid_box_instances.size() + upright_glyph_count;
                    if (ensure_batched_buffer(compiled.batched_ui_batch_buffer, compiled.batched_ui_batch_capacity,
                            ui_batch_count * sizeof(progpu::native::gpu_ui_batch_instance),
                            WGPUBufferUsage_Vertex, "ProGPU semantic batched 32B UI instances")) {
                        compiled.batched_ui_batch_mirror.invalidate();
                    }
                }
            }
            if (!compiled.stroke_instances.empty()) {
                if (ensure_batched_buffer(compiled.batched_stroke_buffer, compiled.batched_stroke_capacity,
                        compiled.stroke_instances.size() * sizeof(gpu_stroke_instance),
                        WGPUBufferUsage_Vertex, "ProGPU semantic batched stroke instances")) {
                    compiled.batched_stroke_mirror.invalidate();
                }
            }
            if (!compiled.monotone_area_instances.empty()) {
                if (ensure_batched_buffer(compiled.batched_monotone_area_buffer, compiled.batched_monotone_area_capacity,
                        compiled.monotone_area_instances.size() * sizeof(gpu_monotone_area_instance),
                        WGPUBufferUsage_Vertex, "ProGPU semantic batched monotone-area instances")) {
                    compiled.batched_monotone_area_mirror.invalidate();
                }
            }
            if (!semantic_image_page.cpu_vertices.empty()) {
                if (ensure_batched_buffer(
                        semantic_image_page.batched_vertex_buffer,
                        semantic_image_page.batched_vertex_buffer_capacity,
                        semantic_image_page.cpu_vertices.size() * sizeof(progpu::native::vector_vertex),
                        WGPUBufferUsage_Vertex, "ProGPU semantic batched image vertices")) {
                    semantic_image_page.batched_vertex_mirror.invalidate();
                }
            }
        }
        const auto release_mask_resources = [engine](
            semantic_render_bundle_span& span) noexcept {
            if (span.mask_bind_group != nullptr) {
                wgpuBindGroupRelease(span.mask_bind_group);
                span.mask_bind_group = nullptr;
            }
            engine->layer_mask_slots.give(span.mask_slot);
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
        };
        const auto release_compiled_spans = [&]() noexcept {
            for (auto& span : compiled_spans) {
                release_mask_resources(span);
                if (span.advanced_blend_bind_group != nullptr) {
                    wgpuBindGroupRelease(span.advanced_blend_bind_group);
                    span.advanced_blend_bind_group = nullptr;
                }
                if (span.bundle != nullptr) {
                    wgpuRenderBundleRelease(span.bundle);
                    span.bundle = nullptr;
                }
            }
            compiled_spans.clear();
        };
        // Moves the mask resources of `from` to `to` (a picture backing stays where
        // it is, as it did).
        const auto take_mask = [](auto& to, auto& from) noexcept {
            to.mask_uniform_buffer = from.mask_uniform_buffer;
            to.mask_chain_uniform_buffer = from.mask_chain_uniform_buffer;
            to.mask_texture = from.mask_texture;
            to.mask_texture_view = from.mask_texture_view;
            to.mask_bind_group = from.mask_bind_group;
            to.mask_slot = from.mask_slot;
            to.mask_chain_bind_group = from.mask_chain_bind_group;
            to.mask_uniform_upload_bytes = from.mask_uniform_upload_bytes;
            from.mask_uniform_buffer = nullptr;
            from.mask_chain_uniform_buffer = nullptr;
            from.mask_texture = nullptr;
            from.mask_texture_view = nullptr;
            from.mask_bind_group = nullptr;
            from.mask_slot = progpu::native::mask_slots::no_slot;
            from.mask_chain_bind_group = nullptr;
            from.mask_uniform_upload_bytes = 0U;
        };
        const auto fail_bundle = [&](progpu_native_status status) noexcept {
            if (bundle_encoder != nullptr) {
                wgpuRenderBundleEncoderRelease(bundle_encoder);
                bundle_encoder = nullptr;
            }
            release_mask_resources(active_mask);
            for (std::uint32_t index = 0U; index < run_state_count; ++index) {
                auto& state = run_at(index);
                if (!state.written) {
                    semantic_render_bundle_span owner{};
                    take_mask(owner, state.mask);
                    release_mask_resources(owner);
                }
            }
            run_state_count = 0U;
            run_more.clear();
            for (auto& saved : deferred_page_spans) {
                if (!saved.active) {
                    continue;
                }
                release_mask_resources(saved.active_mask);
                for (std::uint32_t si = 0U; si < saved.run_state_count; ++si) {
                    auto& st = si == 0U ? saved.run_first : saved.run_more[si - 1U];
                    if (!st.written) {
                        semantic_render_bundle_span owner{};
                        take_mask(owner, st.mask);
                        release_mask_resources(owner);
                    }
                }
                saved.run_state_count = 0U;
                saved.run_more.clear();
                saved.span_draws.clear();
                saved.active = false;
            }
            if (deferred_root_span.active) {
                release_mask_resources(deferred_root_span.active_mask);
                for (std::uint32_t si = 0U; si < deferred_root_span.run_state_count; ++si) {
                    auto& st = si == 0U ? deferred_root_span.run_first : deferred_root_span.run_more[si - 1U];
                    if (!st.written) {
                        semantic_render_bundle_span owner{};
                        take_mask(owner, st.mask);
                        release_mask_resources(owner);
                    }
                }
                deferred_root_span.run_state_count = 0U;
                deferred_root_span.run_more.clear();
                deferred_root_span.span_draws.clear();
                deferred_root_span.active = false;
            }
            release_compiled_spans();
            compiled_commands.clear();
            discard_encoder();
            return status;
        };
        // The span a run writes for each change of state: the commands since
        // out_command_begin with the scissor and the mask of out_state, from a
        // kept bundle when it has enough draws. The first span of a state takes
        // its mask resources; later ones bind the same groups.
        const auto open_out_span = [&](std::uint32_t state) noexcept {
            out_state = state;
            out_open = true;
            out_command_begin = compiled_commands.size();
            out_tight_scissor = semantic_scissor{};
            out_tight_scissor_valid = false;
            active_bundle_draw_count = 0U;
        };
        const auto close_out_span = [&]() {
            out_open = false;
            auto& state = run_at(out_state);
            semantic_render_bundle_span operation{};
            operation.kind = semantic_replay_kind::bundle;
            const std::size_t command_count =
                compiled_commands.size() - out_command_begin;
            if (compiled_commands.failed() ||
                command_count >
                    std::numeric_limits<std::uint32_t>::max()) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                    "The commands of a semantic clip span could not be retained.");
            }
            operation.command_offset = out_command_begin;
            operation.command_count =
                static_cast<std::uint32_t>(command_count);
            if (active_bundle_draw_count >=
                progpu::native::span_commands::kept_bundle_min_draws) {
                // Enough draws for a bundle to pay off once the span
                // repeats: use the bundle kept for exactly these
                // commands, or make it when the compile before this one
                // met them too.
                const auto* words =
                    compiled_commands.data() + out_command_begin;
                const auto format =
                    static_cast<std::uint32_t>(engine->target_format);
                const auto hash =
                    progpu::native::span_commands::hash_words(
                        format, words, command_count);
                auto& kept = compiled.span_bundles;
                auto bundle = reinterpret_cast<WGPURenderBundle>(
                    kept.find(hash, format, words, command_count));
                if (bundle != nullptr) {
                    wgpuRenderBundleAddRef(bundle);
                    ++profile_span_kept_count;
                } else if (kept.met_before(hash)) {
                    const auto finish_begin = trace_encode_checkpoints
                        ? cpu_clock::now() : cpu_clock::time_point{};
                    bundle = create_semantic_span_bundle(
                        *engine, words, command_count);
                    if (trace_encode_checkpoints) {
                        ++profile_bundle_create_count;
                        ++profile_bundle_finish_count;
                        profile_bundle_finish_ns += stage_nanoseconds(
                            finish_begin, cpu_clock::now());
                    }
                    if (bundle == nullptr) {
                        return engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "A kept semantic clip-span bundle could not be finished.");
                    }
                    if (kept.insert(
                            hash, format, words, command_count,
                            reinterpret_cast<std::uintptr_t>(bundle))) {
                        wgpuRenderBundleAddRef(bundle);
                    }
                } else {
                    kept.note(hash);
                }
                operation.bundle = bundle;
            }
            if (operation.bundle == nullptr) {
                ++profile_span_direct_count;
            }
            semantic_scissor effective_scissor = state.scissor;
            if (out_tight_scissor_valid && !engine->semantic_compile_only) {
                const semantic_scissor tight = intersect_semantic_scissors(
                    state.scissor, out_tight_scissor);
                if (tight.drawable) {
                    effective_scissor = tight;
                }
            }
            operation.clip_x = effective_scissor.x;
            operation.clip_y = effective_scissor.y;
            operation.clip_width = effective_scissor.width;
            operation.clip_height = effective_scissor.height;
            operation.target_layer = active_target_layer;
            operation.draw_call_count = active_bundle_draw_count;
            operation.uses_depth = false;
            if (!state.written) {
                take_mask(operation, state.mask);
                state.written = true;
                state.mask.mask_bind_group = operation.mask_bind_group;
                state.mask.mask_chain_bind_group = operation.mask_chain_bind_group;
            }
            compiled_spans.push_back(operation);
            active_bundle_draw_count = 0U;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        };
        const auto encode_pending_batch = [&](const pending_batch& batch) {
            progpu_native_status status = PROGPU_NATIVE_STATUS_SUCCESS;
            if (recording_span && (!out_open || batch.state != out_state)) {
                if (out_open) {
                    status = close_out_span();
                    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return status;
                    }
                }
                open_out_span(batch.state);
            }
            if (recording_span) {
                const semantic_scissor contrib = batch.draw_scissor.drawable
                    ? batch.draw_scissor
                    : run_at(out_state).scissor;
                if (!out_tight_scissor_valid) {
                    out_tight_scissor = contrib;
                    out_tight_scissor_valid = true;
                } else {
                    out_tight_scissor = union_semantic_scissors(out_tight_scissor, contrib);
                }
            }
            const WGPUBindGroup mask_group = recording_span
                ? run_at(out_state).mask.mask_bind_group : active_mask.mask_bind_group;
            const WGPUBindGroup mask_chain_group = recording_span
                ? run_at(out_state).mask.mask_chain_bind_group : active_mask.mask_chain_bind_group;
            const auto draw_begin = trace_encode_checkpoints
                ? cpu_clock::now() : cpu_clock::time_point{};
            switch (batch.kind) {
                case pending_draw_kind::analytic:
                    if (!recording_span || !batch.batched) {
                        used_raw_analytic_indices = true;
                    }
                    status = recording_span
                        ? record_semantic_analytic_draw(
                            *engine,
                            compiled_commands,
                            batch.analytic,
                            active_target_layer,
                            mask_group,
                            mask_chain_group,
                            batch.batched ? compiled.batched_analytic_index_buffer : nullptr)
                        : encode_semantic_analytic_bundle_draw(
                            *engine,
                            bundle_encoder,
                            batch.analytic,
                            active_target_layer,
                            mask_group,
                            mask_chain_group);
                    break;
                case pending_draw_kind::solid_box:
                    if (!recording_span || !batch.batched) {
                        used_raw_solid_box = true;
                        if (!compiled.solid_box_instances.empty() &&
                            !ensure_solid_box_buffer(
                                *engine,
                                compiled.solid_box_instances.size() * sizeof(gpu_solid_box_instance))) {
                            status = PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
                            break;
                        }
                    }
                    status = recording_span
                        ? (batch.solid_box.ui_batch && batch.batched
                            ? record_semantic_ui_batch_draw(
                                *engine,
                                compiled_commands,
                                batch.solid_box.first_instance,
                                batch.solid_box.instance_count,
                                active_target_layer,
                                compiled.batched_ui_batch_buffer)
                            : record_semantic_solid_box_draw(
                                *engine,
                                compiled_commands,
                                batch.solid_box,
                                active_target_layer,
                                batch.batched ? compiled.batched_solid_box_buffer : nullptr))
                        : encode_semantic_solid_box_bundle_draw(
                            *engine,
                            bundle_encoder,
                            batch.solid_box,
                            active_target_layer);
                    break;
                case pending_draw_kind::stroke:
                    if (!recording_span || !batch.batched) {
                        used_raw_stroke = true;
                        if (!compiled.stroke_instances.empty() &&
                            !ensure_stroke_buffer(
                                *engine,
                                compiled.stroke_instances.size() * sizeof(gpu_stroke_instance))) {
                            status = PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
                            break;
                        }
                    }
                    status = recording_span
                        ? record_semantic_stroke_draw(
                            *engine,
                            compiled_commands,
                            batch.stroke,
                            active_target_layer,
                            batch.batched ? compiled.batched_stroke_buffer : nullptr)
                        : encode_semantic_stroke_bundle_draw(
                            *engine,
                            bundle_encoder,
                            batch.stroke,
                            active_target_layer);
                    break;
                case pending_draw_kind::monotone_area:
                    if (!recording_span || !batch.batched) {
                        used_raw_monotone_area = true;
                        if (!compiled.monotone_area_instances.empty() &&
                            !ensure_monotone_area_buffer(
                                *engine,
                                compiled.monotone_area_instances.size() * sizeof(gpu_monotone_area_instance))) {
                            status = PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
                            break;
                        }
                    }
                    status = recording_span
                        ? record_semantic_monotone_area_draw(
                            *engine,
                            compiled_commands,
                            batch.monotone_area,
                            active_target_layer,
                            batch.batched ? compiled.batched_monotone_area_buffer : nullptr)
                        : encode_semantic_monotone_area_bundle_draw(
                            *engine,
                            bundle_encoder,
                            batch.monotone_area,
                            active_target_layer);
                    break;
                case pending_draw_kind::path:
                    status = recording_span
                        ? record_semantic_path_draw(
                            *engine,
                            compiled_commands,
                            batch.path,
                            active_target_layer,
                            mask_group,
                            mask_chain_group,
                            batch.batched ? compiled.batched_path_index_buffer : nullptr)
                        : encode_semantic_path_bundle_draw(
                            *engine,
                            bundle_encoder,
                            batch.path,
                            active_target_layer,
                            mask_group,
                            mask_chain_group);
                    break;
                case pending_draw_kind::glyph: {
                    auto draw_to_encode = batch.glyph;
                    WGPUBuffer glyph_buffer = nullptr;
                    if (recording_span) {
                        if (batch.batched) {
                            glyph_buffer = draw_to_encode.uses_upright_fast
                                ? compiled.batched_upright_glyph_buffer
                                : compiled.batched_glyph_buffer;
                        } else if (draw_to_encode.uses_upright_fast &&
                            compiled.batched_upright_glyph_buffer != nullptr &&
                            draw_to_encode.first_instance <= compiled.upright_glyph_instances.size() &&
                            draw_to_encode.instance_count <=
                                compiled.upright_glyph_instances.size() - draw_to_encode.first_instance) {
                            // Unbatched fallback for direct-upright draws: copy into
                            // batched_upright_glyph_instances so the GPU buffer matches.
                            auto& upright_target = compiled.batched_upright_glyph_instances;
                            const auto upright_start = upright_target.size();
                            upright_target.resize(upright_start + draw_to_encode.instance_count);
                            if (draw_to_encode.instance_count != 0U) {
                                std::memcpy(
                                    upright_target.data() + upright_start,
                                    compiled.upright_glyph_instances.data() + draw_to_encode.first_instance,
                                    draw_to_encode.instance_count *
                                        sizeof(progpu::native::gpu_upright_glyph_instance));
                            }
                            draw_to_encode.first_instance = static_cast<std::uint32_t>(upright_start);
                            glyph_buffer = compiled.batched_upright_glyph_buffer;
                        } else {
                            used_raw_glyph = true;
                        }
                    } else {
                        used_raw_glyph = true;
                    }
                    status = recording_span
                        ? record_semantic_glyph_draw(
                            *engine,
                            compiled_commands,
                            draw_to_encode,
                            active_target_layer,
                            mask_group,
                            mask_chain_group,
                            glyph_buffer)
                        : encode_semantic_glyph_bundle_draw(
                            *engine,
                            bundle_encoder,
                            draw_to_encode,
                            active_target_layer,
                            mask_group,
                            mask_chain_group);
                    break;
                }
                case pending_draw_kind::image: {
                    if (batch.batched && batch.image.quad_count > 1U &&
                        semantic_image_page.batched_vertex_buffer != nullptr) {
                        auto batched_draw = semantic_image_page.draws[batch.image.index];
                        batched_draw.first_vertex = batch.image.first_vertex;
                        batched_draw.vertex_count = batch.image.quad_count * 4U;
                        batched_draw.batched_quads = true;
                        status = record_semantic_image_draw(
                            *engine,
                            compiled_commands,
                            batched_draw,
                            active_target_layer,
                            mask_group,
                            mask_chain_group,
                            semantic_image_page.batched_vertex_buffer);
                    } else {
                        status = record_semantic_image_draw(
                            *engine,
                            compiled_commands,
                            semantic_image_page.draws[batch.image.index],
                            active_target_layer,
                            mask_group,
                            mask_chain_group);
                    }
                    break;
                }
                case pending_draw_kind::layer_composite:
                    status = record_semantic_layer_composite_draw(
                        *engine,
                        compiled_commands,
                        batch.layer_composite,
                        active_target_layer,
                        mask_group);
                    break;
                case pending_draw_kind::none:
                    return PROGPU_NATIVE_STATUS_SUCCESS;
            }
            if (trace_encode_checkpoints) {
                ++profile_bundle_draw_count;
                profile_bundle_draw_ns += stage_nanoseconds(
                    draw_begin, cpu_clock::now());
            }
            if (status == PROGPU_NATIVE_STATUS_SUCCESS) {
                ++draw_calls;
                ++active_bundle_draw_count;
            }
            return status;
        };
        // The pixels a draw of the span can touch, found when its span is drawn by
        // levels.
        const auto bound_pending = [&](pending_batch& entry) {
            switch (entry.kind) {
                case pending_draw_kind::analytic: {
                    const auto& draw = entry.analytic;
                    entry.bounded = draw.vertex_offset_bytes % sizeof(progpu::native::vector_vertex) == 0U &&
                        draw.index_offset_bytes % sizeof(std::uint32_t) == 0U &&
                        progpu::native::draw_bounds::analytic(compiled.vertices, compiled.indices,
                            static_cast<std::uint32_t>(draw.index_offset_bytes / sizeof(std::uint32_t)),
                            draw.index_count, 0, frame->dpi_scale, entry.bounds);
                    break;
                }
                case pending_draw_kind::solid_box: {
                    progpu::native::draw_bounds::bounds_accumulator corners;
                    corners.add(entry.solid_box.bounds_min[0], entry.solid_box.bounds_min[1]);
                    corners.add(entry.solid_box.bounds_max[0], entry.solid_box.bounds_max[1]);
                    entry.bounded = corners.pixels(frame->dpi_scale, entry.bounds);
                    break;
                }
                case pending_draw_kind::stroke: {
                    progpu::native::draw_bounds::bounds_accumulator corners;
                    corners.add(entry.stroke.bounds_min[0], entry.stroke.bounds_min[1]);
                    corners.add(entry.stroke.bounds_max[0], entry.stroke.bounds_max[1]);
                    entry.bounded = corners.pixels(frame->dpi_scale, entry.bounds);
                    break;
                }
                case pending_draw_kind::monotone_area: {
                    progpu::native::draw_bounds::bounds_accumulator corners;
                    corners.add(entry.monotone_area.bounds_min[0], entry.monotone_area.bounds_min[1]);
                    corners.add(entry.monotone_area.bounds_max[0], entry.monotone_area.bounds_max[1]);
                    entry.bounded = corners.pixels(frame->dpi_scale, entry.bounds);
                    break;
                }
                case pending_draw_kind::path:
                    entry.bounded = progpu::native::draw_bounds::analytic(compiled.path_vertices,
                        compiled.path_indices, entry.path.first_index, entry.path.index_count, 0,
                        frame->dpi_scale, entry.bounds);
                    break;
                case pending_draw_kind::glyph:
                    if (entry.glyph.paint_index == PROGPU_NATIVE_SCENE_NO_INDEX && entry.glyph.has_bounds) {
                        progpu::native::draw_bounds::bounds_accumulator corners;
                        corners.add(entry.glyph.bounds_min[0], entry.glyph.bounds_min[1]);
                        corners.add(entry.glyph.bounds_max[0], entry.glyph.bounds_max[1]);
                        entry.bounded = corners.pixels(frame->dpi_scale, entry.bounds);
                    } else if (entry.glyph.uses_upright_fast || compiled.upright_glyphs_direct) {
                        entry.bounded = entry.glyph.paint_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                            progpu::native::draw_bounds::upright_glyphs(compiled.upright_glyph_instances,
                                entry.glyph.first_instance, entry.glyph.instance_count, frame->dpi_scale,
                                entry.bounds);
                    } else {
                        entry.bounded = entry.glyph.paint_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                            progpu::native::draw_bounds::glyphs(compiled.glyph_instances, entry.glyph.first_instance,
                                entry.glyph.instance_count, frame->dpi_scale, entry.bounds);
                    }
                    if (entry.bounded && entry.glyph.has_inline_scissor) {
                        const std::int32_t sx0 = static_cast<std::int32_t>(entry.glyph.scissor_x);
                        const std::int32_t sy0 = static_cast<std::int32_t>(entry.glyph.scissor_y);
                        const std::int32_t sx1 = static_cast<std::int32_t>(entry.glyph.scissor_x + entry.glyph.scissor_width);
                        const std::int32_t sy1 = static_cast<std::int32_t>(entry.glyph.scissor_y + entry.glyph.scissor_height);
                        entry.bounds.x0 = std::max(entry.bounds.x0, sx0);
                        entry.bounds.y0 = std::max(entry.bounds.y0, sy0);
                        entry.bounds.x1 = std::min(entry.bounds.x1, sx1);
                        entry.bounds.y1 = std::min(entry.bounds.y1, sy1);
                    }
                    break;
                case pending_draw_kind::image: {
                    const auto& image = semantic_image_page.draws[entry.image.index];
                    entry.bounded = false;
                    if (image.bounded) {
                        progpu::native::draw_bounds::bounds_accumulator corners;
                        corners.add(image.bounds_min[0], image.bounds_min[1]);
                        corners.add(image.bounds_max[0], image.bounds_max[1]);
                        entry.bounded = corners.pixels(frame->dpi_scale, entry.bounds);
                    }
                    break;
                }
                case pending_draw_kind::layer_composite: {
                    entry.bounded = false;
                    if (entry.layer_composite.has_bounds) {
                        progpu::native::draw_bounds::bounds_accumulator corners;
                        corners.add(entry.layer_composite.bounds_min[0], entry.layer_composite.bounds_min[1]);
                        corners.add(entry.layer_composite.bounds_max[0], entry.layer_composite.bounds_max[1]);
                        entry.bounded = corners.pixels(frame->dpi_scale, entry.bounds);
                    }
                    break;
                }
                case pending_draw_kind::none:
                    entry.bounded = false;
                    break;
            }
        };
        const auto merge_pending = [&](pending_batch& batch, const pending_batch& next) {
            if (batch.kind != next.kind || batch.state != next.state || batch.batched || next.batched) {
                return false;
            }
            bool merged = false;
            switch (batch.kind) {
                case pending_draw_kind::analytic:
                    merged = try_merge_semantic_analytic_draw(batch.analytic, next.analytic);
                    break;
                case pending_draw_kind::solid_box:
                    merged = try_merge_semantic_solid_box_draw(batch.solid_box, next.solid_box);
                    break;
                case pending_draw_kind::stroke:
                    merged = try_merge_semantic_stroke_draw(batch.stroke, next.stroke);
                    break;
                case pending_draw_kind::monotone_area:
                    merged = try_merge_semantic_monotone_area_draw(batch.monotone_area, next.monotone_area);
                    break;
                case pending_draw_kind::path:
                    merged = try_merge_semantic_path_draw(batch.path, next.path);
                    break;
                case pending_draw_kind::glyph:
                    merged = try_merge_semantic_glyph_draw(batch.glyph, next.glyph);
                    break;
                case pending_draw_kind::layer_composite:
                    if (batch.layer_composite.source_layer == next.layer_composite.source_layer &&
                        batch.layer_composite.blend_mode == next.layer_composite.blend_mode &&
                        batch.layer_composite.composite_nearest == next.layer_composite.composite_nearest &&
                        batch.layer_composite.target_ignores_alpha == next.layer_composite.target_ignores_alpha &&
                        batch.layer_composite.linear_byte_opacity == next.layer_composite.linear_byte_opacity &&
                        batch.layer_composite.first_vertex + batch.layer_composite.quad_count * 4U ==
                            next.layer_composite.first_vertex &&
                        batch.layer_composite.quad_count + next.layer_composite.quad_count <= 512U) {
                        batch.layer_composite.quad_count += next.layer_composite.quad_count;
                        merged = true;
                    }
                    break;
                default:
                    return false;
            }
            if (merged) {
                batch.draw_scissor = (batch.draw_scissor.drawable && next.draw_scissor.drawable)
                    ? union_semantic_scissors(batch.draw_scissor, next.draw_scissor)
                    : semantic_scissor{};
            }
            return merged;
        };
        // Encodes draws first..last of `sequence` (indices into span_draws), joining
        // each to the one before where their records follow.
        const auto encode_in_sequence = [&](const auto& sequence, std::size_t first, std::size_t last) {
            if (first >= last) {
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
            pending_batch current = span_draws[sequence(first)];
            for (std::size_t position = first + 1U; position < last; ++position) {
                const auto& next = span_draws[sequence(position)];
                if (!merge_pending(current, next)) {
                    const auto status = encode_pending_batch(current);
                    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return status;
                    }
                    current = next;
                }
            }
            return encode_pending_batch(current);
        };
        // The draws of one batch of a level: one draw from the page when their
        // records follow each other, else their indices gathered (analytic, path)
        // or the runs whose records follow (glyphs, images).
        const auto encode_level_batch = [&](std::size_t first, std::size_t last) {
            const auto at = [&](std::size_t position) { return span_order[position][2]; };
            const auto kind = span_draws[at(first)].kind;
            const bool gathers =
                (kind == pending_draw_kind::analytic && compiled.batched_analytic_index_buffer != nullptr) ||
                (kind == pending_draw_kind::path && compiled.batched_path_index_buffer != nullptr) ||
                (kind == pending_draw_kind::solid_box && compiled.batched_solid_box_buffer != nullptr) ||
                (kind == pending_draw_kind::stroke && compiled.batched_stroke_buffer != nullptr) ||
                (kind == pending_draw_kind::monotone_area && compiled.batched_monotone_area_buffer != nullptr) ||
                (kind == pending_draw_kind::image &&
                    last - first > 1U &&
                    semantic_image_page.batched_vertex_buffer != nullptr &&
                    !semantic_image_page.cpu_vertices.empty() &&
                    semantic_image_page.draws[span_draws[at(first)].image.index].batch_group_id != 0U) ||
                (kind == pending_draw_kind::glyph &&
                    span_draws[at(first)].glyph.paint_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                    (span_draws[at(first)].glyph.uses_upright_fast
                        ? compiled.batched_upright_glyph_buffer != nullptr
                        : (compiled.batched_glyph_buffer != nullptr ||
                            (compiled.upright_glyphs_direct &&
                                compiled.batched_upright_glyph_buffer != nullptr))));
            if (!gathers) {
                return encode_in_sequence(at, first, last);
            }
            pending_batch gathered = span_draws[at(first)];
            gathered.batched = true;
            for (std::size_t position = first + 1U; position < last; ++position) {
                const auto& next_sc = span_draws[at(position)].draw_scissor;
                if (gathered.draw_scissor.drawable && next_sc.drawable) {
                    gathered.draw_scissor = union_semantic_scissors(gathered.draw_scissor, next_sc);
                } else {
                    gathered.draw_scissor = semantic_scissor{};
                    break;
                }
            }
            if (kind == pending_draw_kind::analytic) {
                auto& target = compiled.batched_analytic_indices;
                const auto start = target.size();
                for (std::size_t position = first; position < last; ++position) {
                    const auto& draw = span_draws[at(position)].analytic;
                    const auto begin = draw.index_offset_bytes / sizeof(std::uint32_t);
                    if (begin > compiled.indices.size() || draw.index_count > compiled.indices.size() - begin) {
                        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "A batched semantic analytic draw reads outside its page.");
                    }
                    target.insert(target.end(), compiled.indices.begin() + static_cast<std::ptrdiff_t>(begin),
                        compiled.indices.begin() + static_cast<std::ptrdiff_t>(begin + draw.index_count));
                }
                // The vertices stay where the page holds them; the indices name them.
                gathered.analytic.vertex_offset_bytes = 0U;
                gathered.analytic.vertex_count = static_cast<std::uint32_t>(compiled.vertices.size());
                gathered.analytic.index_offset_bytes = start * sizeof(std::uint32_t);
                gathered.analytic.index_count = static_cast<std::uint32_t>(target.size() - start);
            } else if (kind == pending_draw_kind::solid_box) {
                auto& target = compiled.batched_solid_box_instances;
                const auto start = target.size();
                std::size_t total = 0U;
                for (std::size_t position = first; position < last; ++position) {
                    const auto& draw = span_draws[at(position)].solid_box;
                    if (draw.first_instance > compiled.solid_box_instances.size() ||
                        draw.instance_count > compiled.solid_box_instances.size() - draw.first_instance) {
                        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "A batched semantic solid-box draw reads outside its page.");
                    }
                    total += draw.instance_count;
                }
                if (total != 0U) {
                    target.resize(start + total);
                    auto* dst = target.data() + start;
                    const auto* src_base = compiled.solid_box_instances.data();
                    for (std::size_t position = first; position < last; ++position) {
                        const auto& draw = span_draws[at(position)].solid_box;
                        if (draw.instance_count != 0U) {
                            std::memcpy(dst, src_base + draw.first_instance,
                                draw.instance_count * sizeof(progpu::native::gpu_solid_box_instance));
                            dst += draw.instance_count;
                        }
                    }
                }
                gathered.solid_box.first_instance = static_cast<std::uint32_t>(start);
                gathered.solid_box.instance_count = static_cast<std::uint32_t>(total);
            } else if (kind == pending_draw_kind::stroke) {
                auto& target = compiled.batched_stroke_instances;
                const auto start = target.size();
                std::size_t total = 0U;
                for (std::size_t position = first; position < last; ++position) {
                    const auto& draw = span_draws[at(position)].stroke;
                    if (draw.first_instance > compiled.stroke_instances.size() ||
                        draw.instance_count > compiled.stroke_instances.size() - draw.first_instance) {
                        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "A batched semantic stroke draw reads outside its page.");
                    }
                    total += draw.instance_count;
                }
                if (total != 0U) {
                    target.resize(start + total);
                    auto* dst = target.data() + start;
                    const auto* src_base = compiled.stroke_instances.data();
                    for (std::size_t position = first; position < last; ++position) {
                        const auto& draw = span_draws[at(position)].stroke;
                        if (draw.instance_count != 0U) {
                            std::memcpy(dst, src_base + draw.first_instance,
                                draw.instance_count * sizeof(progpu::native::gpu_stroke_instance));
                            dst += draw.instance_count;
                        }
                    }
                }
                gathered.stroke.first_instance = static_cast<std::uint32_t>(start);
                gathered.stroke.instance_count = static_cast<std::uint32_t>(total);
            } else if (kind == pending_draw_kind::monotone_area) {
                auto& target = compiled.batched_monotone_area_instances;
                const auto start = target.size();
                std::size_t total = 0U;
                for (std::size_t position = first; position < last; ++position) {
                    const auto& draw = span_draws[at(position)].monotone_area;
                    if (draw.first_instance > compiled.monotone_area_instances.size() ||
                        draw.instance_count > compiled.monotone_area_instances.size() - draw.first_instance) {
                        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "A batched semantic monotone-area draw reads outside its page.");
                    }
                    total += draw.instance_count;
                }
                if (total != 0U) {
                    target.resize(start + total);
                    auto* dst = target.data() + start;
                    const auto* src_base = compiled.monotone_area_instances.data();
                    for (std::size_t position = first; position < last; ++position) {
                        const auto& draw = span_draws[at(position)].monotone_area;
                        if (draw.instance_count != 0U) {
                            std::memcpy(dst, src_base + draw.first_instance,
                                draw.instance_count * sizeof(progpu::native::gpu_monotone_area_instance));
                            dst += draw.instance_count;
                        }
                    }
                }
                gathered.monotone_area.first_instance = static_cast<std::uint32_t>(start);
                gathered.monotone_area.instance_count = static_cast<std::uint32_t>(total);
            } else if (kind == pending_draw_kind::glyph) {
                bool packed_upright = false;
                if ((compiled.upright_glyphs_direct || gathered.glyph.uses_upright_fast) &&
                    compiled.batched_upright_glyph_buffer != nullptr &&
                    engine->native_text_upright_pipeline != nullptr) {
                    auto& upright_target = compiled.batched_upright_glyph_instances;
                    const auto upright_start = upright_target.size();
                    std::size_t total = 0U;
                    for (std::size_t position = first; position < last; ++position) {
                        const auto& draw = span_draws[at(position)].glyph;
                        if (draw.first_instance > compiled.upright_glyph_instances.size() ||
                            draw.instance_count > compiled.upright_glyph_instances.size() - draw.first_instance) {
                            return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                                "A batched semantic direct upright glyph draw reads outside its page.");
                        }
                        total += draw.instance_count;
                    }
                    if (total != 0U) {
                        upright_target.resize(upright_start + total);
                        auto* dst = upright_target.data() + upright_start;
                        const auto* src_base = compiled.upright_glyph_instances.data();
                        for (std::size_t position = first; position < last; ++position) {
                            const auto& draw = span_draws[at(position)].glyph;
                            if (draw.instance_count != 0U) {
                                std::memcpy(dst, src_base + draw.first_instance,
                                    draw.instance_count * sizeof(progpu::native::gpu_upright_glyph_instance));
                                dst += draw.instance_count;
                            }
                        }
                    }
                    gathered.glyph.first_instance = static_cast<std::uint32_t>(upright_start);
                    gathered.glyph.instance_count = static_cast<std::uint32_t>(total);
                    gathered.glyph.uses_upright_fast = true;
                    packed_upright = true;
                } else if (gathered.glyph.uses_inline_clip &&
                    compiled.batched_upright_glyph_buffer != nullptr &&
                    engine->native_text_upright_pipeline != nullptr &&
                    frame->dpi_scale > 0.0F) {
                    auto& upright_target = compiled.batched_upright_glyph_instances;
                    const auto upright_start = upright_target.size();
                    const float inv_dpi = 1.0F / frame->dpi_scale;
                    const auto style_count = compiled.text_style_cache.styles.size();
                    bool all_upright = true;
                    for (std::size_t position = first; all_upright && position < last; ++position) {
                        const auto& draw = span_draws[at(position)].glyph;
                        if (!draw.uses_inline_clip ||
                            draw.first_instance > compiled.glyph_instances.size() ||
                            draw.instance_count > compiled.glyph_instances.size() - draw.first_instance) {
                            all_upright = false;
                            break;
                        }
                        const auto* src = compiled.glyph_instances.data() + draw.first_instance;
                        for (std::uint32_t gi = 0U; gi < draw.instance_count; ++gi) {
                            const auto& g = src[gi];
                            const float sx = g.basis_x[0] * g.scale_bold_italic_flags[0];
                            const float sy = g.basis_y[1] * g.scale_bold_italic_flags[0];
                            if (!(g.basis_x[0] > 0.0F) || g.basis_x[1] != 0.0F ||
                                g.basis_y[0] != 0.0F || !(g.basis_y[1] > 0.0F) ||
                                !(g.scale_bold_italic_flags[0] > 0.0F) ||
                                !std::isfinite(sx) || !std::isfinite(sy) ||
                                !(sx > 0.0F) || !(sy > 0.0F) ||
                                g.scale_bold_italic_flags[1] != 0.0F ||
                                g.scale_bold_italic_flags[2] != 0.0F ||
                                g.brush_index < 0.0F) {
                                all_upright = false;
                                break;
                            }
                            const auto style_idx = static_cast<std::uint32_t>(g.brush_index);
                            if (style_idx >= style_count || style_idx > 0xFFFFFU ||
                                compiled.text_style_cache.styles[style_idx].text_rendering_mode ==
                                    PROGPU_NATIVE_SCENE_TEXT_CLEARTYPE) {
                                all_upright = false;
                                break;
                            }
                            const float raw_flags = g.scale_bold_italic_flags[3];
                            const float transfer = std::floor(std::max(raw_flags, 0.0F) / 16.0F);
                            if (raw_flags - transfer * 16.0F != 0.0F || transfer > 255.0F) {
                                all_upright = false;
                                break;
                            }
                            const float ax = g.texture_coordinates[0];
                            const float ay = g.texture_coordinates[1];
                            const float aw = g.texture_coordinates[2] - ax;
                            const float ah = g.texture_coordinates[3] - ay;
                            if (!(ax >= 0.0F && ay >= 0.0F && aw > 0.0F && ah > 0.0F &&
                                  ax <= 65535.0F && ay <= 65535.0F && aw <= 65535.0F && ah <= 65535.0F &&
                                  g.bear_size[2] == aw && g.bear_size[3] == ah)) {
                                all_upright = false;
                                break;
                            }
                            const bool unit_scale = sx == 1.0F && sy == 1.0F;
                            progpu::native::gpu_upright_glyph_instance u{};
                            u.pos_xy[0] = g.snapped_logical_position[0] + g.bear_size[0] * inv_dpi * sx;
                            u.pos_xy[1] = g.snapped_logical_position[1] + g.bear_size[1] * inv_dpi * sy;
                            u.atlas_xy = static_cast<std::uint32_t>(ax) |
                                (static_cast<std::uint32_t>(ay) << 16U);
                            u.atlas_wh = static_cast<std::uint32_t>(aw) |
                                (static_cast<std::uint32_t>(ah) << 16U);
                            u.style_packed = style_idx |
                                (static_cast<std::uint32_t>(transfer) << 20U);
                            u.color_rgba8 = unit_scale ? 0U : std::bit_cast<std::uint32_t>(sx);
                            u.clip_packed = g.clip_packed;
                            u.flags = unit_scale ? 0U : std::bit_cast<std::uint32_t>(sy);
                            upright_target.push_back(u);
                        }
                    }
                    if (all_upright && upright_target.size() > upright_start) {
                        gathered.glyph.first_instance = static_cast<std::uint32_t>(upright_start);
                        gathered.glyph.instance_count =
                            static_cast<std::uint32_t>(upright_target.size() - upright_start);
                        gathered.glyph.uses_upright_fast = true;
                        packed_upright = true;
                    } else {
                        upright_target.resize(upright_start);
                    }
                }
                if (!packed_upright) {
                    auto& target = compiled.batched_glyph_instances;
                    const auto start = target.size();
                    for (std::size_t position = first; position < last; ++position) {
                        const auto& draw = span_draws[at(position)].glyph;
                        if (draw.first_instance > compiled.glyph_instances.size() ||
                            draw.instance_count > compiled.glyph_instances.size() - draw.first_instance) {
                            return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                                "A batched semantic glyph draw reads outside its page.");
                        }
                        target.insert(target.end(),
                            compiled.glyph_instances.begin() + static_cast<std::ptrdiff_t>(draw.first_instance),
                            compiled.glyph_instances.begin() +
                                static_cast<std::ptrdiff_t>(draw.first_instance + draw.instance_count));
                    }
                    gathered.glyph.first_instance = static_cast<std::uint32_t>(start);
                    gathered.glyph.instance_count = static_cast<std::uint32_t>(target.size() - start);
                    gathered.glyph.uses_upright_fast = false;
                }
            } else if (kind == pending_draw_kind::image) {
                auto& target = semantic_image_page.batched_vertices;
                constexpr std::size_t max_chunk_quads = 512U;
                for (std::size_t chunk_begin = first; chunk_begin < last; chunk_begin += max_chunk_quads) {
                    const std::size_t chunk_end = std::min(chunk_begin + max_chunk_quads, last);
                    const std::size_t quad_count = chunk_end - chunk_begin;
                    const auto start = target.size();
                    target.resize(start + quad_count * 4U);
                    auto* dst = target.data() + start;
                    const auto* src_base = semantic_image_page.cpu_vertices.data();
                    pending_batch chunk = span_draws[at(chunk_begin)];
                    chunk.batched = true;
                    for (std::size_t position = chunk_begin; position < chunk_end; ++position) {
                        const auto& img_draw = semantic_image_page.draws[span_draws[at(position)].image.index];
                        if (img_draw.first_vertex > semantic_image_page.cpu_vertices.size() ||
                            4U > semantic_image_page.cpu_vertices.size() - img_draw.first_vertex) {
                            return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                                "A batched semantic image draw reads outside its page.");
                        }
                        std::memcpy(dst, src_base + img_draw.first_vertex,
                            4U * sizeof(progpu::native::vector_vertex));
                        dst += 4U;
                        if (position > chunk_begin) {
                            const auto& next_sc = span_draws[at(position)].draw_scissor;
                            if (chunk.draw_scissor.drawable && next_sc.drawable) {
                                chunk.draw_scissor = union_semantic_scissors(chunk.draw_scissor, next_sc);
                            } else {
                                chunk.draw_scissor = semantic_scissor{};
                            }
                        }
                    }
                    chunk.image.first_vertex = static_cast<std::uint32_t>(start);
                    chunk.image.quad_count = static_cast<std::uint32_t>(quad_count);
                    const auto chunk_status = encode_pending_batch(chunk);
                    if (chunk_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return chunk_status;
                    }
                }
                return PROGPU_NATIVE_STATUS_SUCCESS;
            } else {
                auto& target = compiled.batched_path_indices;
                const auto start = target.size();
                for (std::size_t position = first; position < last; ++position) {
                    const auto& draw = span_draws[at(position)].path;
                    if (draw.first_index > compiled.path_indices.size() ||
                        draw.index_count > compiled.path_indices.size() - draw.first_index) {
                        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "A batched semantic path draw reads outside its page.");
                    }
                    target.insert(target.end(),
                        compiled.path_indices.begin() + static_cast<std::ptrdiff_t>(draw.first_index),
                        compiled.path_indices.begin() + static_cast<std::ptrdiff_t>(draw.first_index + draw.index_count));
                }
                gathered.path.first_index = static_cast<std::uint32_t>(start);
                gathered.path.index_count = static_cast<std::uint32_t>(target.size() - start);
            }
            return encode_pending_batch(gathered);
        };
        const auto flush_pending_draw = [&]() {
            if (has_single_draw) {
                // A span that keeps the drawing order: its last draw.
                has_single_draw = false;
                const auto status = encode_pending_batch(single_draw);
                if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                    return status;
                }
            }
            if (span_draws.empty()) {
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
            const bool reorder = batches_reorder && recording_span &&
                (compiled.indices.empty() || compiled.batched_analytic_index_buffer != nullptr) &&
                (compiled.path_indices.empty() || compiled.batched_path_index_buffer != nullptr);
            if (reorder && span_draws.size() > 1U) {
                // Compute pixel bounds up-front so we can cull off-scissor draws,
                // clamp clipped draw bounds to their scissor, and elide no-op
                // scissors when a draw lies completely inside a wider unmasked state.
                std::uint32_t wide_state = PROGPU_NATIVE_SCENE_NO_INDEX;
                std::uint64_t wide_area = 0U;
                for (std::uint32_t state_index = 0U; state_index < run_state_count; ++state_index) {
                    const auto& candidate = run_at(state_index);
                    if (candidate.mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX) {
                        const std::uint64_t area =
                            static_cast<std::uint64_t>(candidate.scissor.width) *
                            static_cast<std::uint64_t>(candidate.scissor.height);
                        if (area > wide_area || wide_state == PROGPU_NATIVE_SCENE_NO_INDEX) {
                            wide_area = area;
                            wide_state = state_index;
                        }
                    }
                }
                const auto contains_bounds = [](const semantic_scissor& sc,
                                                const progpu::native::draw_bounds::pixel_bounds& b) noexcept {
                    const std::int64_t sx0 = static_cast<std::int64_t>(sc.x);
                    const std::int64_t sy0 = static_cast<std::int64_t>(sc.y);
                    const std::int64_t sx1 = sx0 + static_cast<std::int64_t>(sc.width);
                    const std::int64_t sy1 = sy0 + static_cast<std::int64_t>(sc.height);
                    return static_cast<std::int64_t>(b.x0) >= sx0 &&
                        static_cast<std::int64_t>(b.y0) >= sy0 &&
                        static_cast<std::int64_t>(b.x1) <= sx1 &&
                        static_cast<std::int64_t>(b.y1) <= sy1;
                };
                std::size_t kept = 0U;
                for (std::size_t index = 0U; index < span_draws.size(); ++index) {
                    auto& draw = span_draws[index];
                    bound_pending(draw);
                    if (draw.bounded) {
                        const auto& st = run_at(draw.state);
                        const std::int64_t sx0 = static_cast<std::int64_t>(st.scissor.x);
                        const std::int64_t sy0 = static_cast<std::int64_t>(st.scissor.y);
                        const std::int64_t sx1 = sx0 + static_cast<std::int64_t>(st.scissor.width);
                        const std::int64_t sy1 = sy0 + static_cast<std::int64_t>(st.scissor.height);
                        const std::int64_t cx0 = std::max<std::int64_t>(draw.bounds.x0, sx0);
                        const std::int64_t cy0 = std::max<std::int64_t>(draw.bounds.y0, sy0);
                        const std::int64_t cx1 = std::min<std::int64_t>(draw.bounds.x1, sx1);
                        const std::int64_t cy1 = std::min<std::int64_t>(draw.bounds.y1, sy1);
                        if (cx0 >= cx1 || cy0 >= cy1) {
                            continue;
                        }
                        if (wide_state != PROGPU_NATIVE_SCENE_NO_INDEX &&
                            draw.state != wide_state &&
                            st.mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                            contains_bounds(st.scissor, draw.bounds) &&
                            contains_bounds(run_at(wide_state).scissor, draw.bounds)) {
                            draw.state = wide_state;
                        } else {
                            draw.bounds.x0 = static_cast<std::int32_t>(cx0);
                            draw.bounds.y0 = static_cast<std::int32_t>(cy0);
                            draw.bounds.x1 = static_cast<std::int32_t>(cx1);
                            draw.bounds.y1 = static_cast<std::int32_t>(cy1);
                        }
                    }
                    if (kept != index) {
                        span_draws[kept] = draw;
                    }
                    ++kept;
                }
                span_draws.resize(kept);
                if (span_draws.empty()) {
                    return PROGPU_NATIVE_STATUS_SUCCESS;
                }
            }
            bool one_key = true;
            for (const auto& draw : span_draws) {
                one_key = one_key && draw.key == span_draws.front().key;
            }
            bool one_state = true;
            for (std::size_t index = 1U; run_state_count > 1U && index < span_draws.size(); ++index) {
                one_state = one_state && span_draws[index].state == span_draws.front().state;
            }
            if (reorder && !one_state) {
                // The batch key of a draw of a run with more than one state names
                // the state: the 9 primary families (0=general, 1=path, 2=glyph,
                // 3=solid_box, 4=opaque, 5=stroke, 6=monotone_area,
                // 7=gradient_box, 8=solid_path) get state * 9 + family;
                // painted runs get one key for each state and paint from 0x40000000;
                // images already have unique keys.
                bool painted = false;
                bool has_layer_composites = false;
                for (auto& draw : span_draws) {
                    if (draw.key < 9U) {
                        draw.key = draw.state * 9U + draw.key;
                    } else if (draw.kind == pending_draw_kind::layer_composite) {
                        has_layer_composites = true;
                    } else if (draw.key < 0x80000000U) {
                        painted = true;
                    }
                }
                if (painted) {
                    std::vector<std::uint64_t> paints;
                    for (const auto& draw : span_draws) {
                        if (draw.kind == pending_draw_kind::glyph && draw.key >= 0x20000000U) {
                            paints.push_back((std::uint64_t{draw.state} << 32U) | draw.key);
                        }
                    }
                    std::sort(paints.begin(), paints.end());
                    paints.erase(std::unique(paints.begin(), paints.end()), paints.end());
                    for (auto& draw : span_draws) {
                        if (draw.kind == pending_draw_kind::glyph && draw.key >= 0x20000000U) {
                            const auto at = std::lower_bound(paints.begin(), paints.end(),
                                (std::uint64_t{draw.state} << 32U) | draw.key);
                            draw.key = 0x40000000U + static_cast<std::uint32_t>(at - paints.begin());
                        }
                    }
                }
                if (has_layer_composites) {
                    std::vector<std::uint64_t> comp_keys;
                    for (const auto& draw : span_draws) {
                        if (draw.kind == pending_draw_kind::layer_composite) {
                            comp_keys.push_back((std::uint64_t{draw.state} << 32U) | draw.key);
                        }
                    }
                    std::sort(comp_keys.begin(), comp_keys.end());
                    comp_keys.erase(std::unique(comp_keys.begin(), comp_keys.end()), comp_keys.end());
                    for (auto& draw : span_draws) {
                        if (draw.kind == pending_draw_kind::layer_composite) {
                            const auto at = std::lower_bound(comp_keys.begin(), comp_keys.end(),
                                (std::uint64_t{draw.state} << 32U) | draw.key);
                            draw.key = 0x60000000U + static_cast<std::uint32_t>(at - comp_keys.begin());
                        }
                    }
                }
                one_key = false;
            }
            progpu_native_status status = PROGPU_NATIVE_STATUS_SUCCESS;
            if (!reorder) {
                status = encode_in_sequence([](std::size_t position) { return position; }, 0U, span_draws.size());
            } else if (one_key) {
                span_order.resize(span_draws.size());
                for (std::size_t index = 0U; index < span_draws.size(); ++index) {
                    span_order[index] = {0U, span_draws[index].key, static_cast<std::uint32_t>(index)};
                }
                status = encode_level_batch(0U, span_order.size());
            } else {
                // Levels, then the draws by level, by batch (first met first) and
                // in drawing order.
                const bool layer = active_target_layer != PROGPU_NATIVE_SCENE_NO_INDEX &&
                    active_target_layer < engine->semantic_layer_slots.size();
                reusable_level_grid.reset(
                    layer ? engine->semantic_layer_slots[active_target_layer].width : frame->width,
                    layer ? engine->semantic_layer_slots[active_target_layer].height : frame->height);
                span_levels.resize(span_draws.size());
                for (std::size_t index = 0U; index < span_draws.size(); ++index) {
                    auto& draw = span_draws[index];
                    const auto* bounds = draw.bounded ? &draw.bounds : nullptr;
                    span_levels[index] = reusable_level_grid.level_of(bounds, draw.key);
                    reusable_level_grid.add(bounds, span_levels[index], draw.key);
                }
                const bool can_ui_batch = recording_span &&
                    compiled.batched_ui_batch_buffer != nullptr &&
                    !compiled.solid_box_instances.empty() &&
                    !compiled.upright_glyph_instances.empty() &&
                    engine->text_atlas_bind_group != nullptr;
                const auto box_is_compact_ui = [&](const semantic_solid_box_draw& sb) noexcept -> bool {
                    const auto* src = compiled.solid_box_instances.data() + sb.first_instance;
                    for (std::uint32_t bi = 0U; bi < sb.instance_count; ++bi) {
                        const auto& b = src[bi];
                        if (b.axes[1] != 0.0F || b.axes[2] != 0.0F ||
                            !(b.axes[0] > 0.0F) || !(b.axes[3] > 0.0F) ||
                            b.radii_tltr != b.radii_brbl ||
                            (b.radii_tltr & 0xFFFFU) != (b.radii_tltr >> 16U)) {
                            return false;
                        }
                        if (b.axes[0] != 1.0F || b.axes[3] != 1.0F) {
                            // Axis-aligned scaled boxes without corner radius or stroke/shadow
                            // fold exact scales into halfSize without f16 re-encoding.
                            if (b.radii_tltr != 0U || (b.params_packed & 0xFFFFU) != 0U) {
                                return false;
                            }
                        }
                        // NativeUiBatch packs color into rgba8; keep non-8-bit float colors
                        // (e.g. half-integer unorm ties like 0.9f * 255 = 229.5) on float32
                        // NativeSolidBox for bit-exact hardware rounding parity.
                        for (int ci = 0; ci < 4; ++ci) {
                            const float scaled = b.color[ci] * 255.0F;
                            if (std::abs(scaled - std::round(scaled)) > 0.01F) {
                                return false;
                            }
                        }
                    }
                    return true;
                };
                const auto glyph_is_unscaled_upright = [&](const semantic_glyph_draw& gl) noexcept -> bool {
                    if (gl.first_instance > compiled.upright_glyph_instances.size() ||
                        gl.instance_count > compiled.upright_glyph_instances.size() - gl.first_instance) {
                        return false;
                    }
                    const auto* gsrc = compiled.upright_glyph_instances.data() + gl.first_instance;
                    for (std::uint32_t gi = 0U; gi < gl.instance_count; ++gi) {
                        if (gsrc[gi].color_rgba8 != 0U || gsrc[gi].flags != 0U) {
                            return false;
                        }
                    }
                    return true;
                };
                const auto ui_batch_eligible = [&](const pending_batch& d) noexcept -> bool {
                    if (d.kind == pending_draw_kind::solid_box) {
                        return box_is_compact_ui(d.solid_box);
                    }
                    if (d.kind == pending_draw_kind::glyph) {
                        return d.glyph.paint_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                            (compiled.upright_glyphs_direct || d.glyph.uses_upright_fast) &&
                            glyph_is_unscaled_upright(d.glyph);
                    }
                    return false;
                };
                // Batches of one level touch no common pixel, so they may go in any
                // order: by level, then the 9 primary families, then draws that bind
                // their own resources (images, painted runs), each in drawing order.
                if (!one_state) {
                    run_sort.resize(span_draws.size());
                    for (std::size_t index = 0U; index < span_draws.size(); ++index) {
                        const auto& draw = span_draws[index];
                        const std::uint32_t level = span_levels[index];
                        std::uint32_t family = draw.key < 0x40000000U
                            ? (draw.key % 9U)
                            : (draw.key < 0x80000000U ? 9U : 10U);
                        // Co-locate NativeUiBatch-eligible boxes and upright glyphs in
                        // the same primary family so per-state solid boxes and text on
                        // the same level land back-to-back and merge into a single
                        // NativeUiBatch draw call even when run_state_count > 1.
                        if (can_ui_batch &&
                            run_at(draw.state).mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                            ui_batch_eligible(draw)) {
                            family = 2U;
                        }
                        // Non-overlapping draws on the same level may execute in any order:
                        // sort by (level, family) FIRST so sibling states sharing a shader
                        // family run back-to-back without redundant GPU pipeline switches,
                        // then by (state, key, drawing index) so same-state batches still merge.
                        const std::uint32_t level_family = level < (1U << 28U)
                            ? ((level << 4U) | family)
                            : 0xFFFFFFFFU;
                        run_sort[index] = {level_family, draw.state, draw.key, static_cast<std::uint32_t>(index)};
                    }
                    std::sort(run_sort.begin(), run_sort.end());
                    span_order.resize(span_draws.size());
                    for (std::size_t position = 0U; position < run_sort.size(); ++position) {
                        const auto index = run_sort[position][3];
                        span_order[position] = {span_levels[index], span_draws[index].key, index};
                    }
                }
                const auto group_of = [&](std::size_t index) noexcept {
                    const auto& draw = span_draws[index];
                    if (can_ui_batch &&
                        run_at(draw.state).mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                        ui_batch_eligible(draw)) {
                        return span_levels[index] * 10U + 2U;
                    }
                    const auto key = draw.key;
                    return span_levels[index] * 10U + (key < 9U ? key : 9U);
                };
                std::uint32_t groups = 0U;
                for (std::size_t index = 0U; one_state && index < span_draws.size(); ++index) {
                    groups = std::max(groups, group_of(index) + 1U);
                }
                if (one_state) {
                    span_group_starts.assign(static_cast<std::size_t>(groups) + 1U, 0U);
                    for (std::size_t index = 0U; index < span_draws.size(); ++index) {
                        ++span_group_starts[group_of(index) + 1U];
                    }
                    for (std::size_t group = 1U; group < span_group_starts.size(); ++group) {
                        span_group_starts[group] += span_group_starts[group - 1U];
                    }
                    span_order.resize(span_draws.size());
                    for (std::size_t index = 0U; index < span_draws.size(); ++index) {
                        span_order[span_group_starts[group_of(index)]++] = {
                            span_levels[index], span_draws[index].key, static_cast<std::uint32_t>(index)};
                    }
                }
                std::size_t first = 0U;
                while (status == PROGPU_NATIVE_STATUS_SUCCESS && first < span_order.size()) {
                    const auto first_state = span_draws[span_order[first][2]].state;
                    const auto first_kind = span_draws[span_order[first][2]].kind;
                    if (can_ui_batch &&
                        run_at(first_state).mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                        ui_batch_eligible(span_draws[span_order[first][2]])) {
                        std::size_t run_end = first;
                        bool has_box = false;
                        bool has_glyph = false;
                        std::size_t total_instances = 0U;
                        while (run_end < span_order.size()) {
                            const auto& d = span_draws[span_order[run_end][2]];
                            if (d.state != first_state || !ui_batch_eligible(d)) {
                                break;
                            }
                            if (d.kind == pending_draw_kind::solid_box) {
                                has_box = true;
                                total_instances += d.solid_box.instance_count;
                            } else {
                                has_glyph = true;
                                total_instances += d.glyph.instance_count;
                            }
                            ++run_end;
                        }
                        if (has_box && has_glyph && total_instances != 0U &&
                            (compiled.batched_ui_batch_instances.size() + total_instances) *
                                sizeof(progpu::native::gpu_ui_batch_instance) <=
                                compiled.batched_ui_batch_capacity &&
                            ensure_native_ui_batch_pipeline(*engine)) {
                            auto& target = compiled.batched_ui_batch_instances;
                            const auto start = target.size();
                            target.resize(start + total_instances);
                            auto* dst = target.data() + start;
                            const auto* box_base = compiled.solid_box_instances.data();
                            const auto* glyph_base = compiled.upright_glyph_instances.data();
                            pending_batch gathered{};
                            gathered.kind = pending_draw_kind::solid_box;
                            gathered.state = first_state;
                            gathered.batched = true;
                            gathered.draw_scissor = span_draws[span_order[first][2]].draw_scissor;
                            for (std::size_t pos = first; pos < run_end; ++pos) {
                                const auto& d = span_draws[span_order[pos][2]];
                                if (pos > first) {
                                    if (gathered.draw_scissor.drawable && d.draw_scissor.drawable) {
                                        gathered.draw_scissor = union_semantic_scissors(
                                            gathered.draw_scissor, d.draw_scissor);
                                    } else {
                                        gathered.draw_scissor = semantic_scissor{};
                                    }
                                }
                                if (d.kind == pending_draw_kind::solid_box) {
                                    const auto& sb = d.solid_box;
                                    const auto* bsrc = box_base + sb.first_instance;
                                    for (std::uint32_t bi = 0U; bi < sb.instance_count; ++bi) {
                                        const auto& b = bsrc[bi];
                                        progpu::native::gpu_ui_batch_instance inst{};
                                        inst.a0[0] = b.center_half[0];
                                        inst.a0[1] = b.center_half[1];
                                        inst.a0[2] = b.center_half[2] * b.axes[0];
                                        inst.a0[3] = b.center_half[3] * b.axes[3];
                                        inst.u0 = progpu::native::pack_rgba8_from_f32(
                                            b.color[0], b.color[1], b.color[2], b.color[3]);
                                        inst.u1 = (b.radii_tltr & 0xFFFFU) |
                                            ((b.params_packed & 0xFFFFU) << 16U);
                                        inst.clip_flags = b.clip_flags;
                                        inst.mode = 0U;
                                        *dst++ = inst;
                                    }
                                } else {
                                    const auto& gl = d.glyph;
                                    const auto* gsrc = glyph_base + gl.first_instance;
                                    for (std::uint32_t gi = 0U; gi < gl.instance_count; ++gi) {
                                        const auto& u = gsrc[gi];
                                        progpu::native::gpu_ui_batch_instance inst{};
                                        inst.a0[0] = u.pos_xy[0];
                                        inst.a0[1] = u.pos_xy[1];
                                        inst.a0[2] = static_cast<float>(u.atlas_xy & 0xFFFFU);
                                        inst.a0[3] = static_cast<float>(u.atlas_xy >> 16U);
                                        inst.u0 = u.atlas_wh;
                                        inst.u1 = u.style_packed;
                                        inst.clip_flags = u.clip_packed;
                                        inst.mode = 1U;
                                        *dst++ = inst;
                                    }
                                }
                            }
                            gathered.solid_box.first_instance = static_cast<std::uint32_t>(start);
                            gathered.solid_box.instance_count = static_cast<std::uint32_t>(total_instances);
                            gathered.solid_box.opaque = false;
                            gathered.solid_box.ui_batch = true;
                            status = encode_pending_batch(gathered);
                            first = run_end;
                            continue;
                        }
                    }
                    std::size_t last = first + 1U;
                    while (last < span_order.size() && span_order[last][0] == span_order[first][0] &&
                        span_order[last][1] == span_order[first][1] &&
                        span_draws[span_order[last][2]].state == first_state &&
                        span_draws[span_order[last][2]].kind == first_kind) {
                        ++last;
                    }
                    status = encode_level_batch(first, last);
                    first = last;
                }
            }
            span_draws.clear();
            return status;
        };
        // Takes a draw of the active span (see pending_batch).
        const auto queue_pending_draw = [&](pending_draw_kind kind, const auto& draw) {
            pending_batch entry{};
            entry.kind = kind;
            entry.state = recording_span ? active_run_state : 0U;
            entry.draw_scissor = active_command_scissor;
            using draw_type = std::decay_t<decltype(draw)>;
            const bool reorder = batches_reorder && recording_span;
            if constexpr (std::is_same_v<draw_type, semantic_analytic_draw>) {
                entry.analytic = draw;
                entry.key = draw.family == semantic_analytic_family::general ? 0U
                    : draw.family == semantic_analytic_family::solid_box ? 3U
                    : draw.family == semantic_analytic_family::gradient_box ? 7U
                                                                          : 4U;
            } else if constexpr (std::is_same_v<draw_type, semantic_solid_box_draw>) {
                entry.solid_box = draw;
                entry.key = draw.opaque ? 4U : 3U;
            } else if constexpr (std::is_same_v<draw_type, semantic_stroke_draw>) {
                entry.stroke = draw;
                entry.key = 5U;
            } else if constexpr (std::is_same_v<draw_type, semantic_monotone_area_draw>) {
                entry.monotone_area = draw;
                entry.key = 6U;
            } else if constexpr (std::is_same_v<draw_type, semantic_path_draw>) {
                entry.path = draw;
#if defined(PROGPU_NATIVE_BROWSER)
                entry.key = 1U;
#else
                entry.key = draw.solid_only ? 8U : 1U;
#endif
            } else if constexpr (std::is_same_v<draw_type, semantic_glyph_draw>) {
                entry.glyph = draw;
                // Painted runs bind their paint: a batch for each paint.
                // In hybrid direct-upright mode, keep non-upright (96-byte) draws
                // in a separate batch key so direct-upright draws gather via memcpy.
                entry.key = draw.paint_index != PROGPU_NATIVE_SCENE_NO_INDEX
                    ? 0x20000000U + std::min<std::uint32_t>(draw.paint_index, 0x1FFFFFF0U)
                    : ((!compiled.upright_glyph_instances.empty() && !draw.uses_upright_fast)
                        ? 0x3FFFFFF8U
                        : 2U);
            } else if constexpr (std::is_same_v<draw_type, semantic_layer_composite_draw>) {
                entry.layer_composite = draw;
                entry.key = 0x60000000U |
                    ((draw.source_layer & 0xFFU) << 12U) |
                    ((draw.blend_mode & 0xFFU) << 4U) |
                    (draw.composite_nearest ? 1U : 0U) |
                    (draw.target_ignores_alpha ? 2U : 0U) |
                    (draw.linear_byte_opacity ? 4U : 0U);
            } else {
                entry.image = draw;
                const auto& img = semantic_image_page.draws[draw.index];
                entry.key = img.batch_group_id != 0U
                    ? (0x80000000U | img.batch_group_id)
                    : (0xC0000000U | draw.index);
            }
            if (!reorder) {
                // The drawing order: a draw joins the one before when its records
                // follow, as it always did, and is encoded when the next does not.
                if (has_single_draw && merge_pending(single_draw, entry)) {
                    return PROGPU_NATIVE_STATUS_SUCCESS;
                }
                if (has_single_draw) {
                    const auto status = encode_pending_batch(single_draw);
                    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return status;
                    }
                }
                single_draw = entry;
                has_single_draw = true;
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
            span_draws.push_back(entry);
            return PROGPU_NATIVE_STATUS_SUCCESS;
        };
        // Binds the mask of a span into `into` (nothing without a mask).
        const auto bind_span_mask = [&](
            std::uint32_t mask_resource_index,
            semantic_scissor target_extent,
            const progpu_native_scene_presentation& target_presentation,
            semantic_render_bundle_span& into) {
            if (mask_resource_index !=
                PROGPU_NATIVE_SCENE_NO_INDEX) {
                const auto resource = read_resource(mask_resource_index);
                std::uint64_t mask_texture_upload_bytes = 0U;
                const auto mask_begin = trace_encode_checkpoints
                    ? cpu_clock::now() : cpu_clock::time_point{};
                const bool mask_created = create_semantic_layer_mask_binding(
                        *engine,
                        bytes,
                        resource,
                        target_extent,
                        frame->dpi_scale,
                        nullptr,
                        nullptr,
                        into,
                        mask_texture_upload_bytes,
                        target_presentation);
                if (trace_encode_checkpoints) {
                    record_mask_profile(resource, mask_begin, mask_created);
                }
                if (!mask_created) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "A retained per-draw semantic mask binding could not be prepared.");
                }
                texture_upload_bytes += mask_texture_upload_bytes;
                semantic_layer_mask_uniform_upload_bytes +=
                    into.mask_uniform_upload_bytes;
                semantic_layer_uniform_upload_bytes +=
                    into.mask_uniform_upload_bytes;
            }
            return PROGPU_NATIVE_STATUS_SUCCESS;
        };
        const auto finish_active_bundle = [&]() {
            if (bundle_encoder == nullptr && !recording_span) {
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
            const auto flush_status = flush_pending_draw();
            if (flush_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                return flush_status;
            }
            if (recording_span) {
                // The spans of the run were written while its draws were encoded;
                // a state no draw was written for has an empty span, which owns
                // its mask as before.
                if (out_open) {
                    const auto close_status = close_out_span();
                    if (close_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return close_status;
                    }
                }
                for (std::uint32_t state = 0U; state < run_state_count; ++state) {
                    if (!run_at(state).written) {
                        open_out_span(state);
                        const auto close_status = close_out_span();
                        if (close_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                            return close_status;
                        }
                    }
                }
                run_state_count = 0U;
                run_more.clear();
                recording_span = false;
                active_bundle_draw_count = 0U;
                active_mask_resource_index =
                    PROGPU_NATIVE_SCENE_NO_INDEX;
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
            // A span that uses depth: its bundle.
            semantic_render_bundle_span operation{};
            operation.kind = semantic_replay_kind::bundle;
            WGPURenderBundleDescriptor finish_descriptor{};
            finish_descriptor.label =
                progpu::native::webgpu::string_view(
                    "ProGPU retained semantic clip-span bundle");
            const auto finish_begin = trace_encode_checkpoints
                ? cpu_clock::now() : cpu_clock::time_point{};
            WGPURenderBundle bundle = wgpuRenderBundleEncoderFinish(
                bundle_encoder,
                &finish_descriptor);
            if (trace_encode_checkpoints) {
                ++profile_bundle_finish_count;
                profile_bundle_finish_ns += stage_nanoseconds(
                    finish_begin, cpu_clock::now());
            }
            const auto release_begin = trace_encode_checkpoints
                ? cpu_clock::now() : cpu_clock::time_point{};
            wgpuRenderBundleEncoderRelease(bundle_encoder);
            if (trace_encode_checkpoints) {
                ++profile_bundle_release_count;
                profile_bundle_release_ns += stage_nanoseconds(
                    release_begin, cpu_clock::now());
            }
            bundle_encoder = nullptr;
            if (bundle == nullptr) {
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "A retained semantic clip-span bundle could not be finished.");
            }
            operation.bundle = bundle;
            operation.clip_x = active_scissor.x;
            operation.clip_y = active_scissor.y;
            operation.clip_width = active_scissor.width;
            operation.clip_height = active_scissor.height;
            operation.target_layer = active_target_layer;
            operation.draw_call_count = active_bundle_draw_count;
            operation.uses_depth = active_bundle_uses_depth;
            take_mask(operation, active_mask);
            compiled_spans.push_back(operation);
            active_bundle_draw_count = 0U;
            active_mask_resource_index =
                PROGPU_NATIVE_SCENE_NO_INDEX;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        };
        const auto pause_group_page_span = [&](std::uint32_t page_idx) noexcept {
            auto& saved = deferred_page_spans[page_idx];
            saved.active = true;
            saved.run_first = run_first;
            run_first = run_state{};
            saved.run_more.swap(run_more);
            run_more.clear();
            saved.run_state_count = run_state_count;
            run_state_count = 0U;
            saved.active_run_state = active_run_state;
            active_run_state = 0U;
            saved.span_draws.swap(span_draws);
            span_draws.clear();
            saved.active_scissor = active_scissor;
            saved.active_target_layer = active_target_layer;
            saved.active_mask_resource_index = active_mask_resource_index;
            saved.active_bundle_draw_count = active_bundle_draw_count;
            saved.active_mask = std::move(active_mask);
            active_mask = semantic_render_bundle_span{};
            recording_span = false;
            has_active_scissor = false;
            active_bundle_draw_count = 0U;
            active_mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        };
        const auto resume_group_page_span = [&](std::uint32_t page_idx) noexcept {
            auto& saved = deferred_page_spans[page_idx];
            if (!saved.active) {
                return;
            }
            saved.active = false;
            run_first = saved.run_first;
            saved.run_first = run_state{};
            run_more.swap(saved.run_more);
            saved.run_more.clear();
            run_state_count = saved.run_state_count;
            saved.run_state_count = 0U;
            active_run_state = saved.active_run_state;
            span_draws.swap(saved.span_draws);
            saved.span_draws.clear();
            active_scissor = saved.active_scissor;
            active_target_layer = saved.active_target_layer;
            active_mask_resource_index = saved.active_mask_resource_index;
            active_bundle_draw_count = saved.active_bundle_draw_count;
            active_mask = std::move(saved.active_mask);
            saved.active_mask = semantic_render_bundle_span{};
            recording_span = true;
            has_active_scissor = true;
            active_bundle_uses_depth = false;
            out_open = false;
        };
        const auto flush_deferred_page_span = [&](std::uint32_t page_idx) {
            if (page_idx >= deferred_page_spans.size() || !deferred_page_spans[page_idx].active) {
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
            const auto first_status = finish_active_bundle();
            if (first_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                return first_status;
            }
            resume_group_page_span(page_idx);
            return finish_active_bundle();
        };
        const auto pause_root_span = [&]() noexcept {
            auto& saved = deferred_root_span;
            saved.active = true;
            saved.run_first = run_first;
            run_first = run_state{};
            saved.run_more.swap(run_more);
            run_more.clear();
            saved.run_state_count = run_state_count;
            run_state_count = 0U;
            saved.active_run_state = active_run_state;
            active_run_state = 0U;
            saved.span_draws.swap(span_draws);
            span_draws.clear();
            saved.active_scissor = active_scissor;
            saved.active_target_layer = active_target_layer;
            saved.active_mask_resource_index = active_mask_resource_index;
            saved.active_bundle_draw_count = active_bundle_draw_count;
            saved.active_mask = std::move(active_mask);
            active_mask = semantic_render_bundle_span{};
            recording_span = false;
            has_active_scissor = false;
            active_bundle_draw_count = 0U;
            active_mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        };
        const auto resume_root_span = [&]() noexcept {
            auto& saved = deferred_root_span;
            if (!saved.active) {
                return;
            }
            saved.active = false;
            run_first = saved.run_first;
            saved.run_first = run_state{};
            run_more.swap(saved.run_more);
            saved.run_more.clear();
            run_state_count = saved.run_state_count;
            saved.run_state_count = 0U;
            active_run_state = saved.active_run_state;
            span_draws.swap(saved.span_draws);
            saved.span_draws.clear();
            active_scissor = saved.active_scissor;
            active_target_layer = saved.active_target_layer;
            active_mask_resource_index = saved.active_mask_resource_index;
            active_bundle_draw_count = saved.active_bundle_draw_count;
            active_mask = std::move(saved.active_mask);
            saved.active_mask = semantic_render_bundle_span{};
            recording_span = true;
            has_active_scissor = true;
            active_bundle_uses_depth = false;
            out_open = false;
        };
        const auto flush_deferred_root_span = [&]() {
            if (!deferred_root_span.active) {
                return PROGPU_NATIVE_STATUS_SUCCESS;
            }
            const auto first_status = finish_active_bundle();
            if (first_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                return first_status;
            }
            resume_root_span();
            return finish_active_bundle();
        };
        const auto begin_active_bundle = [&](
            semantic_scissor scissor,
            std::uint32_t target_layer,
            std::uint32_t mask_resource_index,
            semantic_scissor target_extent,
            const progpu_native_scene_presentation& target_presentation,
            bool uses_depth) {
            if (uses_depth) {
                WGPURenderBundleEncoderDescriptor bundle_descriptor{};
                bundle_descriptor.label =
                    progpu::native::webgpu::string_view(
                        "ProGPU retained semantic 3D bundle encoder");
                bundle_descriptor.colorFormatCount = 1U;
                bundle_descriptor.colorFormats = &engine->target_format;
                bundle_descriptor.depthStencilFormat =
                    WGPUTextureFormat_Depth24Plus;
                bundle_descriptor.sampleCount = 1U;
                const auto create_begin = trace_encode_checkpoints
                    ? cpu_clock::now() : cpu_clock::time_point{};
                bundle_encoder = wgpuDeviceCreateRenderBundleEncoder(
                    engine->device,
                    &bundle_descriptor);
                if (trace_encode_checkpoints) {
                    ++profile_bundle_create_count;
                    profile_bundle_create_ns += stage_nanoseconds(
                        create_begin, cpu_clock::now());
                }
                if (bundle_encoder == nullptr) {
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                        "A retained semantic clip-span encoder could not be created.");
                }
            } else {
                recording_span = true;
                run_state_count = 0U;
                run_more.clear();
                active_run_state = 0U;
                out_open = false;
            }
            active_scissor = scissor;
            active_target_layer = target_layer;
            active_mask_resource_index = mask_resource_index;
            active_bundle_draw_count = 0U;
            active_bundle_uses_depth = uses_depth;
            has_active_scissor = true;
            const auto mask_status = bind_span_mask(
                mask_resource_index, target_extent, target_presentation, active_mask);
            if (mask_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                return mask_status;
            }
            if (!uses_depth) {
                // The first state of the run; it owns the mask from here on.
                run_first = run_state{};
                run_first.scissor = scissor;
                run_first.mask_resource_index = mask_resource_index;
                take_mask(run_first.mask, active_mask);
                run_state_count = 1U;
            }
            return PROGPU_NATIVE_STATUS_SUCCESS;
        };
        // Takes the draws that follow into the state of this scissor and mask in
        // the active run, a state without a mask found again by its scissor.
        // `switched` stays false when the run has no room for another state.
        const auto switch_run_state = [&](
            semantic_scissor scissor,
            std::uint32_t mask_resource_index,
            semantic_scissor target_extent,
            const progpu_native_scene_presentation& target_presentation,
            bool& switched) {
            switched = false;
            auto found = run_state_count;
            if (mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX) {
                for (std::uint32_t state = 0U; state < run_state_count; ++state) {
                    if (run_at(state).mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                        run_at(state).scissor == scissor) {
                        found = state;
                        break;
                    }
                }
            }
            if (found == run_state_count) {
                if (run_state_count >= run_state_capacity) {
                    return PROGPU_NATIVE_STATUS_SUCCESS;
                }
                const auto mask_status = bind_span_mask(
                    mask_resource_index, target_extent, target_presentation, active_mask);
                if (mask_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                    return mask_status;
                }
                run_state state{};
                state.scissor = scissor;
                state.mask_resource_index = mask_resource_index;
                take_mask(state.mask, active_mask);
                try {
                    run_more.push_back(state);
                    ++run_state_count;
                } catch (const std::bad_alloc&) {
                    take_mask(active_mask, state.mask);
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "The states of a semantic span run could not be allocated.");
                }
            }
            active_run_state = found;
            active_scissor = scissor;
            active_mask_resource_index = mask_resource_index;
            switched = true;
            return PROGPU_NATIVE_STATUS_SUCCESS;
        };
        const auto append_effect_program = [&](
            std::uint32_t resource_index,
            semantic_render_bundle_span& operation,
            const semantic_scissor& source_extent,
            const semantic_scissor& parent_extent, bool source_vector_mask = false) {
            if (resource_index == PROGPU_NATIVE_SCENE_NO_INDEX) {
                return true;
            }
            const auto resource = read_resource(resource_index);
            if (resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT) {
                if (operation.source_layer >= engine->semantic_layer_slots.size()) return false;
                progpu_native_scene_shader_effect shader{};
                progpu_native_scene_shader_capture_frame capture_frame{};
                progpu_native_scene_shader_sample_frame sample_frame{};
                progpu_native_scene_shader_affine_frame affine_frame{};
                std::uint32_t input_index = PROGPU_NATIVE_SCENE_NO_INDEX;
                std::uint32_t sampler_index = PROGPU_NATIVE_SCENE_NO_INDEX;
                std::uint32_t derivative_register = PROGPU_NATIVE_SCENE_NO_INDEX;
                if (!shader_effect::read_resource(
                        std::span(bytes + resource.payload_offset, resource.payload_size),
                        std::span(bytes + resource.auxiliary_offset, resource.auxiliary_size),
                        shader, sampler_index, derivative_register, capture_frame, input_index, sample_frame, affine_frame)) return false;
                if (capture_frame.capture_width != 0U &&
                    (capture_frame.capture_width != source_extent.width ||
                     capture_frame.capture_height != source_extent.height)) return false;
                operation.final_sample_shader = input_index != PROGPU_NATIVE_SCENE_NO_INDEX;
                if (operation.final_sample_shader &&
                    (!parent_extent.drawable || !source_extent.drawable)) {
                    // Whole-scene resource/program/frame validation already
                    // succeeded. A clipped parent cannot supply a viewport;
                    // retain the empty wrapper identity without inventing one
                    // or capturing unused input on the GPU. A later visible
                    // generation obtains its real input and binding normally.
                    operation.effect_count = 1U;
                    operation.composite_drawable = false;
                    return true;
                }
                std::shared_ptr<semantic_picture_backing> sampler_picture;
                std::shared_ptr<semantic_picture_backing> input_picture;
                const auto capture_picture = [&](std::uint32_t index,
                    std::shared_ptr<semantic_picture_backing>& result) {
                    if (index == PROGPU_NATIVE_SCENE_NO_INDEX) return true;
                    const auto sampler = read_resource(index);
                    progpu_native_scene_picture_image picture{};
                    progpu_native_scene_presentation sampler_presentation{};
                    progpu_native_scene_frame_metrics child_metrics{};
                    semantic_image_draw capture{};
                    const bool captured = semantic::read_semantic_picture_image(bytes + sampler.payload_offset,
                        sampler.payload_size, picture, sampler_presentation) && create_semantic_picture_image(
                            *engine, picture, sampler_presentation, bytes + sampler.auxiliary_offset,
                            sampler.auxiliary_size, capture, child_metrics);
                    result = std::move(capture.picture_backing);
                    if (capture.view != nullptr) wgpuTextureViewRelease(capture.view);
                    if (capture.texture != nullptr) {
                        wgpuTextureDestroy(capture.texture); wgpuTextureRelease(capture.texture);
                    }
                    if (!captured || !result) return false;
                    texture_upload_bytes += child_metrics.texture_upload_bytes;
                    semantic_layer_uniform_upload_bytes += child_metrics.uniform_upload_bytes;
                    picture_vertex_upload_bytes += child_metrics.vertex_upload_bytes;
                    picture_index_upload_bytes += child_metrics.index_upload_bytes;
                    return true;
                };
                if (!capture_picture(input_index, input_picture)) return false;
                if (sampler_index == input_index) sampler_picture = input_picture;
                else if (!capture_picture(sampler_index, sampler_picture)) return false;
                if (input_index != PROGPU_NATIVE_SCENE_NO_INDEX) {
                    shader_effect::sample_frame actual_frame{};
                    const bool affine = affine_frame.placement.capture_width != 0U;
                    if (!(affine ? shader_effect::create_affine_sample_frame(shader_effect::sample_request(affine_frame), actual_frame)
                                 : shader_effect::create_sample_frame(shader_effect::sample_request(sample_frame), actual_frame)))
                        return false;
                    const shader_effect::sample_lattice actual_target{
                        static_cast<std::int32_t>(parent_extent.x) - static_cast<std::int32_t>(presentation.viewport_x),
                        static_cast<std::int32_t>(parent_extent.y) - static_cast<std::int32_t>(presentation.viewport_y),
                        parent_extent.width, parent_extent.height};
                    if (!sampler_picture) sampler_picture = input_picture;
                    operation.shader_effect = create_semantic_sample_shader_binding(*engine, shader,
                        std::span(bytes + resource.auxiliary_offset, resource.auxiliary_size), actual_frame, actual_target,
                        std::move(sampler_picture), sample_frame, std::move(input_picture), derivative_register,
                        source_vector_mask, affine ? &affine_frame : nullptr);
                } else {
                    operation.shader_effect = create_semantic_shader_binding(*engine, shader,
                        std::span(bytes + resource.auxiliary_offset, resource.auxiliary_size),
                        engine->semantic_layer_slots[operation.source_layer], source_extent.width, source_extent.height,
                        std::move(sampler_picture), derivative_register);
                }
                if (!operation.shader_effect) return false;
                operation.effect_count = 1U;
                operation.final_effect_texture = 0U;
                const std::uint32_t uniform_bytes = affine_frame.placement.capture_width != 0U ? 608U :
                    input_index != PROGPU_NATIVE_SCENE_NO_INDEX ? 592U : 528U;
                semantic_layer_uniform_upload_bytes += uniform_bytes;
                semantic_layer_effect_uniform_upload_bytes += uniform_bytes;
                return true;
            }
            progpu_native_scene_effect_chain chain{};
            std::memcpy(
                &chain,
                bytes + resource.payload_offset,
                sizeof(chain));
            std::array<progpu_native_group_effect,
                PROGPU_NATIVE_MAX_GROUP_EFFECTS> effects{};
            for (std::uint32_t effect_index = 0U;
                 effect_index < chain.effect_count;
                 ++effect_index) {
                std::memcpy(
                    &effects[effect_index],
                    bytes + resource.auxiliary_offset +
                        static_cast<std::size_t>(effect_index) *
                            sizeof(progpu_native_group_effect),
                    sizeof(progpu_native_group_effect));
            }
            const auto plan =
                progpu::native::effects::create_chain_plan(
                    effects.data(),
                    chain.effect_count);
            operation.first_effect_dispatch =
                static_cast<std::uint32_t>(
                    compiled_effect_dispatches.size());
            operation.effect_count = chain.effect_count;
            operation.final_effect_texture =
                plan[chain.effect_count - 1U].output;
            const auto append_effect_uniform = [&]<typename T>(
                const T& value) {
                const std::uint32_t offset =
                    semantic_effect_uniform_cursor;
                std::memcpy(
                    semantic_effect_uniform_data.data() + offset,
                    &value,
                    sizeof(value));
                semantic_effect_uniform_cursor +=
                    semantic_effect_uniform_alignment;
                return offset;
            };
            for (std::uint32_t effect_index = 0U;
                 effect_index < chain.effect_count;
                 ++effect_index) {
                progpu_native_group_effect effect{};
                // The identical mapping was qualified during preflight, before
                // resource allocation. The immutable stream cannot change here.
                if (!semantic::try_resolve_semantic_effect(effects[effect_index], presentation, effect))
                    return false;
                semantic_effect_dispatch dispatch{};
                dispatch.kind = effect.kind;
                dispatch.source_texture = plan[effect_index].source;
                dispatch.horizontal_texture =
                    plan[effect_index].horizontal;
                dispatch.vertical_texture = plan[effect_index].vertical;
                dispatch.output_texture = plan[effect_index].output;
                const auto create_blur = [](
                                             const progpu_native_group_effect& node,
                                             bool horizontal) {
                    gpu_gaussian_blur_params parameters{};
                    const float value = horizontal
                        ? node.sigma_x
                        : node.sigma_y;
                    if (node.kind == PROGPU_NATIVE_GROUP_EFFECT_BOX_BLUR) {
                        parameters.radius =
                            static_cast<std::uint32_t>(std::clamp(
                                static_cast<int>(std::floor(
                                    value)),
                                0,
                                128));
                        parameters.kernel_type = 1U;
                    } else {
                        parameters.sigma = value;
                        parameters.radius =
                            static_cast<std::uint32_t>(std::clamp(
                                static_cast<int>(std::ceil(
                                    parameters.sigma * 3.0F)),
                                0,
                                128));
                    }
                    return parameters;
                };
                const auto horizontal = create_blur(effect, true);
                const auto vertical = create_blur(effect, false);
                dispatch.horizontal_uniform_offset =
                    append_effect_uniform(horizontal);
                dispatch.vertical_uniform_offset =
                    append_effect_uniform(vertical);
                if (effect.kind ==
                    PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW) {
                    gpu_drop_shadow_params drop{};
                    drop.offset[0] = effect.offset_x;
                    drop.offset[1] = effect.offset_y;
                    drop.color[0] = effect.color_r;
                    drop.color[1] = effect.color_g;
                    drop.color[2] = effect.color_b;
                    drop.color[3] = effect.color_a;
                    dispatch.drop_shadow_uniform_offset =
                        append_effect_uniform(drop);
                }
                compiled_effect_dispatches.push_back(dispatch);
            }
            return true;
        };

        semantic_state_cursor state_cursor(
            bytes, header, presentation.dpi_scale_x, presentation.dpi_scale_y);
        semantic_layer_target_cursor target_cursor(
            bytes,
            frame->width,
            frame->height,
            presentation);
        target_cursor.use_group_pages(&group_plan);
        std::array<bool,
            PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH>
            layer_scope_materialized{};
        std::array<progpu_native_scene_layer,
            PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS>
            materialized_layers{};
        std::array<semantic_scissor,
            PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS>
            materialized_extents{};
        std::array<std::size_t,
            PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS>
            materialized_push_span_indices{};
        std::array<std::uint32_t,
            PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS>
            materialized_slots{};
        std::uint32_t layer_scope_depth = 0U;
        std::uint32_t materialized_depth = 0U;
        std::uint32_t transient_materialized_depth = 0U;
        std::uint32_t compiled_layer_ordinal = 0U;
        std::array<bool, PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS> materialized_on_page{};
        std::uint32_t advanced_operation_index = 0U;
        std::uint32_t current_target_layer =
            PROGPU_NATIVE_SCENE_NO_INDEX;
        for (const std::uint32_t index : active_replay_cmds) {
            const auto command = read_command(index);
            const auto state = state_cursor.advance(command);
            const auto target_extent = target_cursor.advance(command);
            if (command.kind ==
                PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER) {
                auto layer = semantic_default_layer();
                if (command.payload_size != 0U) {
                    std::memcpy(
                        &layer,
                        bytes + command.payload_offset,
                        sizeof(layer));
                }
                const bool materialized =
                    progpu::native::scene::layer_requires_materialization(
                        layer);
                if ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE) != 0U &&
                    (engine->engine_flags & PROGPU_NATIVE_ENGINE_IMAGE_REQUIRE_NATIVE_SAMPLING) != 0U) {
                    return fail_bundle(PROGPU_NATIVE_STATUS_UNSUPPORTED);
                }
                layer_scope_materialized[layer_scope_depth++] =
                    materialized;
                if (materialized) {
                    const std::uint32_t parent_layer =
                        materialized_depth == 0U
                            ? PROGPU_NATIVE_SCENE_NO_INDEX
                            : materialized_slots[materialized_depth - 1U];
                    const semantic_scissor parent_extent =
                        parent_layer == PROGPU_NATIVE_SCENE_NO_INDEX
                            ? semantic_scissor{
                                0U,
                                0U,
                                frame->width,
                                frame->height,
                                true}
                            : materialized_extents[
                                materialized_depth - 1U];
                    const bool cached =
                        (layer.flags &
                            PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT) != 0U;
                    const std::uint32_t group_page = group_plan.page_of(compiled_layer_ordinal++);
                    if (group_page != 0U && group_page <= deferred_page_spans.size() && batches_reorder &&
                        parent_layer == PROGPU_NATIVE_SCENE_NO_INDEX && !deferred_root_span.active &&
                        recording_span && !active_bundle_uses_depth && !has_single_draw && !out_open &&
                        active_target_layer == PROGPU_NATIVE_SCENE_NO_INDEX) {
                        pause_root_span();
                    } else {
                        const auto finish_status = finish_active_bundle();
                        if (finish_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                            return fail_bundle(finish_status);
                        }
                        if (group_page == 0U && deferred_root_span.active) {
                            const auto root_status = flush_deferred_root_span();
                            if (root_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                                return fail_bundle(root_status);
                            }
                        }
                    }
                    std::uint32_t slot = group_page != 0U
                        ? semantic::group_page_slot_base + group_page - 1U
                        : transient_materialized_depth;
                    if (cached) {
                        slot = PROGPU_NATIVE_SCENE_NO_INDEX;
                        for (std::uint32_t cache_index = 0U;
                             cache_index < cache_budget.count;
                             ++cache_index) {
                            if (cache_budget.identities[cache_index] ==
                                layer.composite_revision) {
                                slot = cache_budget.slots[cache_index];
                                break;
                            }
                        }
                        if (slot == PROGPU_NATIVE_SCENE_NO_INDEX) {
                            return fail_bundle(engine->fail(
                                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                                "A retained cache layer lost its stable GPU slot during compilation."));
                        }
                    } else if (group_page == 0U) {
                        ++transient_materialized_depth;
                    }
                    const std::uint32_t depth_index = materialized_depth++;
                    materialized_layers[depth_index] = layer;
                    // The source of the composite: on a page, the rectangle of the group.
                    const auto group_extent = group_page != 0U ? target_cursor.true_current() : target_extent;
                    materialized_extents[depth_index] = group_extent;
                    materialized_on_page[depth_index] = group_page != 0U;
                    materialized_slots[depth_index] = slot;
                    semantic_render_bundle_span operation{};
                    operation.kind = semantic_replay_kind::push_layer;
                    operation.group_page = group_page != 0U;
                    operation.group_x = group_extent.x;
                    operation.group_y = group_extent.y;
                    operation.group_width = group_extent.width;
                    operation.group_height = group_extent.height;
                    operation.target_layer = slot;
                    operation.source_layer = slot;
                    operation.parent_layer = parent_layer;
                    operation.ignore_alpha = (layer.flags & PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA) != 0U;
                    operation.operation_id = command.command_id;
                    operation.cache_content = cached;
                    operation.cache_identity = layer.composite_revision;
                    operation.cache_content_revision =
                        semantic::presentation_content_hash(layer.content_revision, *frame, presentation);
                    operation.backdrop =
                        (layer.flags &
                            (PROGPU_NATIVE_SCENE_LAYER_BACKDROP |
                                PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND)) != 0U;
                    if (operation.backdrop) {
                        operation.source_width = target_extent.width;
                        operation.source_height = target_extent.height;
                        operation.backdrop_source_x =
                            target_extent.x - parent_extent.x;
                        operation.backdrop_source_y =
                            target_extent.y - parent_extent.y;
                        if (!append_effect_program(
                            layer.effect_resource_index,
                            operation, target_extent, parent_extent))
                            return fail_bundle(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
                        if (operation.effect_count != 0U || operation.ignore_alpha) {
                            operation.first_backdrop_resolve_vertex =
                                static_cast<std::uint32_t>(
                                    semantic_layer_vertices.size());
                            append_semantic_layer_quad(
                                semantic_layer_vertices,
                                target_extent,
                                target_extent,
                                engine->semantic_layer_slots[slot].width,
                                engine->semantic_layer_slots[slot].height,
                                frame->dpi_scale,
                                1.0F);
                        }
                        draw_calls += operation.effect_count == 0U && !operation.ignore_alpha
                            ? 0U
                            : 1U;
                    }
                    operation.composite_drawable = true;
                    materialized_push_span_indices[depth_index] =
                        compiled_spans.size();
                    compiled_spans.push_back(operation);
                    current_target_layer = slot;
                    has_active_scissor = false;
                    if (parent_layer != PROGPU_NATIVE_SCENE_NO_INDEX &&
                        parent_layer >= semantic::group_page_slot_base) {
                        const auto flush_parent = flush_deferred_page_span(
                            parent_layer - semantic::group_page_slot_base);
                        if (flush_parent != PROGPU_NATIVE_STATUS_SUCCESS) {
                            return fail_bundle(flush_parent);
                        }
                    }
                    if (group_page != 0U && group_page <= deferred_page_spans.size() && batches_reorder) {
                        resume_group_page_span(group_page - 1U);
                    }
                }
                continue;
            }
            if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER) {
                const bool materialized =
                    layer_scope_materialized[--layer_scope_depth];
                if (materialized) {
                    const std::uint32_t peek_depth = materialized_depth - 1U;
                    const bool peek_on_page = materialized_on_page[peek_depth];
                    const std::uint32_t peek_layer = materialized_slots[peek_depth];
                    if (peek_on_page && batches_reorder &&
                        peek_layer >= semantic::group_page_slot_base &&
                        peek_layer - semantic::group_page_slot_base < deferred_page_spans.size() &&
                        recording_span && !active_bundle_uses_depth && !has_single_draw && !out_open &&
                        active_target_layer == peek_layer) {
                        pause_group_page_span(peek_layer - semantic::group_page_slot_base);
                    } else {
                        const auto finish_status = finish_active_bundle();
                        if (finish_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                            return fail_bundle(finish_status);
                        }
                    }
                    const std::uint32_t source_depth =
                        --materialized_depth;
                    const std::uint32_t source_layer =
                        materialized_slots[source_depth];
                    const auto& layer = materialized_layers[source_depth];
                    const auto& source_extent =
                        materialized_extents[source_depth];
                    const bool cached =
                        (layer.flags &
                            PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT) != 0U;
                    const bool source_on_page = materialized_on_page[source_depth];
                    if (!cached && !source_on_page) {
                        --transient_materialized_depth;
                    }
                    const std::uint32_t first_vertex =
                        static_cast<std::uint32_t>(
                            semantic_layer_vertices.size());
                    const bool local_cache =
                        (layer.flags &
                            PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE) !=
                        0U;
                    const bool has_composite_state = local_cache ||
                        (layer.flags &
                            PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE) != 0U;
                    semantic_scissor composite_scissor{
                        0U,
                        0U,
                        target_extent.width,
                        target_extent.height,
                        target_extent.drawable};
                    bool has_composite_scissor = true;
                    bool composite_drawable = target_extent.drawable;
                    progpu_native_scene_state composite_state{};
                    if (has_composite_state) {
                        composite_state =
                            state_cursor.read_composite_state(layer.reserved0);
                        if ((composite_state.flags &
                                PROGPU_NATIVE_SCENE_STATE_CLIP_RECT) != 0U) {
                            composite_scissor =
                                resolve_semantic_target_scissor(
                                    composite_state,
                                    target_extent,
                                    frame->width,
                                    frame->height,
                                    target_cursor.current_presentation());
                            composite_drawable = composite_scissor.drawable;
                        }
                    }
                    if ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_ALIASED_COMPOSITE_BOUNDS) != 0U) {
                        composite_scissor = intersect_semantic_scissors(composite_scissor,
                            semantic::resolve_semantic_aliased_composite_scissor(layer.bounds,
                                target_extent, target_cursor.current_presentation()));
                        composite_drawable = composite_scissor.drawable;
                    }
                    const bool perspective =
                        (layer.flags & PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE) != 0U;
                    std::uint32_t composite_vertex_count = 0U;
                    std::uint32_t perspective_sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
                    if (perspective) {
                        const auto resource = read_resource(layer.reserved1);
                        progpu_native_scene_perspective_composite perspective_composite{};
                        std::memcpy(
                            &perspective_composite,
                            bytes + resource.payload_offset,
                            sizeof(perspective_composite));
                        perspective_sampling = perspective_composite.sampling;
                        const bool explicit_sampling =
                            (engine->engine_flags & PROGPU_NATIVE_ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING) != 0U;
                        if (explicit_sampling &&
                            perspective_composite.sampling == PROGPU_NATIVE_IMAGE_SAMPLING_FANT) {
                            return fail_bundle(PROGPU_NATIVE_STATUS_UNSUPPORTED);
                        }
                        std::array<::progpu::native::vector_vertex, 9U> triangles{};
                        std::uint32_t triangle_vertex_count = 0U;
                        const float source_dpi_x = presentation.dpi_scale_x > 0.0F
                            ? presentation.dpi_scale_x : frame->dpi_scale;
                        const float source_dpi_y = presentation.dpi_scale_y > 0.0F
                            ? presentation.dpi_scale_y : frame->dpi_scale;
                        if (!::progpu::native::try_write_perspective_layer_triangles(
                                triangles,
                                triangle_vertex_count,
                                layer.bounds.width,
                                layer.bounds.height,
                                source_dpi_x,
                                source_dpi_y,
                                source_extent.width,
                                source_extent.height,
                                engine->semantic_layer_slots[source_layer].width,
                                engine->semantic_layer_slots[source_layer].height,
                                perspective_composite,
                                layer.opacity,
                                explicit_sampling,
                                base_image_sampling_coefficient(
                                    engine->engine_flags,
                                    PROGPU_NATIVE_IMAGE_SAMPLING_FANT))) {
                            return fail_bundle(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
                        }
                        const auto target_presentation = target_cursor.current_presentation();
                        for (std::uint32_t vertex_index = 0U;
                             vertex_index < triangle_vertex_count;
                             ++vertex_index) {
                            semantic::localize_semantic_point(
                                triangles[vertex_index].position[0],
                                triangles[vertex_index].position[1],
                                target_extent,
                                target_presentation,
                                frame->dpi_scale);
                        }
                        semantic_layer_vertices.insert(
                            semantic_layer_vertices.end(),
                            triangles.begin(),
                            triangles.begin() + triangle_vertex_count);
                        expected_semantic_layer_vertices =
                            expected_semantic_layer_vertices - 4U + triangle_vertex_count;
                        composite_vertex_count = triangle_vertex_count;
                        if (triangle_vertex_count == 0U) {
                            composite_drawable = false;
                        }
                    } else if ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE) != 0U) {
                        const auto resource = read_resource(layer.reserved1);
                        progpu_native_scene_tile_composite tile{};
                        std::memcpy(&tile, bytes + resource.payload_offset, sizeof(tile));
                        std::array<::progpu::native::vector_vertex, 4U> quad{};
                        if (!::progpu::native::try_write_tile_page_quad(quad,
                                {tile.output_x, tile.output_y, tile.output_width, tile.output_height},
                                {tile.m11, tile.m12, tile.m21, tile.m22, tile.m31, tile.m32},
                                source_extent.width, source_extent.height,
                                engine->semantic_layer_slots[source_layer].width,
                                engine->semantic_layer_slots[source_layer].height,
                                tile.address_u, tile.address_v,
                                (layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST) != 0U
                                    ? PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST :
                                    (layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT) != 0U
                                        ? PROGPU_NATIVE_IMAGE_SAMPLING_FANT : PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR,
                                layer.opacity)) {
                            return fail_bundle(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
                        }
                        const auto target_presentation = target_cursor.current_presentation();
                        for (auto& vertex : quad) {
                            semantic::localize_semantic_point(vertex.position[0], vertex.position[1],
                                target_extent, target_presentation, frame->dpi_scale);
                        }
                        semantic_layer_vertices.insert(semantic_layer_vertices.end(), quad.begin(), quad.end());
                    } else if (local_cache) {
                        const auto target_presentation = target_cursor.current_presentation();
                        const bool legacy_mapping = target_presentation.viewport_x == 0U &&
                            target_presentation.viewport_y == 0U &&
                            presentation.dpi_scale_x == frame->dpi_scale &&
                            presentation.dpi_scale_y == frame->dpi_scale;
                        // Advanced mapping first reconstructs logical source coordinates
                        // from each physical cache axis, then snaps and localizes once.
                        append_semantic_transformed_layer_quad(
                            semantic_layer_vertices,
                            source_extent,
                            legacy_mapping ? target_extent : semantic_scissor{},
                            engine->semantic_layer_slots[source_layer].width,
                            engine->semantic_layer_slots[source_layer].height,
                            frame->dpi_scale,
                            layer.opacity,
                            composite_state.transform,
                            presentation.dpi_scale_x,
                            presentation.dpi_scale_y);
                        if (!legacy_mapping || (composite_state.flags &
                                PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET) !=
                            0U) {
                            const float target_x =
                                static_cast<float>(target_extent.x) /
                                frame->dpi_scale;
                            const float target_y =
                                static_cast<float>(target_extent.y) /
                                frame->dpi_scale;
                            for (std::size_t vertex_index = first_vertex;
                                 vertex_index <
                                    semantic_layer_vertices.size();
                                 ++vertex_index) {
                                auto& vertex =
                                    semantic_layer_vertices[vertex_index];
                                float absolute_x =
                                    vertex.position[0] + (legacy_mapping ? target_x : 0.0F);
                                float absolute_y =
                                    vertex.position[1] + (legacy_mapping ? target_y : 0.0F);
                                state_cursor.snap_composite_point(
                                    composite_state,
                                    absolute_x,
                                    absolute_y);
                                if (legacy_mapping) {
                                    vertex.position[0] = absolute_x - target_x;
                                    vertex.position[1] = absolute_y - target_y;
                                } else {
                                    semantic::localize_semantic_point(absolute_x, absolute_y,
                                        target_extent, target_presentation, frame->dpi_scale);
                                    vertex.position[0] = absolute_x;
                                    vertex.position[1] = absolute_y;
                                }
                            }
                        }
                    } else {
                        append_semantic_layer_quad(
                            semantic_layer_vertices,
                            source_extent,
                            target_extent,
                            engine->semantic_layer_slots[source_layer].width,
                            engine->semantic_layer_slots[source_layer].height,
                            frame->dpi_scale,
                            layer.opacity);
                        if (source_on_page) {
                            // The group is at its own place on the page.
                            const auto& page = engine->semantic_layer_slots[source_layer];
                            for (std::size_t vertex = first_vertex; vertex < semantic_layer_vertices.size(); ++vertex) {
                                semantic_layer_vertices[vertex].texture_coordinate[0] +=
                                    static_cast<float>(source_extent.x) / static_cast<float>(page.width);
                                semantic_layer_vertices[vertex].texture_coordinate[1] +=
                                    static_cast<float>(source_extent.y) / static_cast<float>(page.height);
                            }
                        }
                    }
                    if (!perspective &&
                        (layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE) == 0U &&
                        (engine->engine_flags & PROGPU_NATIVE_ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING) != 0U &&
                        source_extent.width != 0U && source_extent.height != 0U) {
                        const auto sampling = (layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST) != 0U
                            ? PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST :
                            (layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT) != 0U
                                ? PROGPU_NATIVE_IMAGE_SAMPLING_FANT : PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
                        if (!::progpu::native::try_encode_captured_page_quad(
                                std::span(semantic_layer_vertices).subspan(first_vertex, 4U),
                                source_extent.width, source_extent.height,
                                engine->semantic_layer_slots[source_layer].width,
                                engine->semantic_layer_slots[source_layer].height,
                                sampling, layer.opacity))
                            return fail_bundle(PROGPU_NATIVE_STATUS_UNSUPPORTED);
                    } else if (!perspective &&
                        (layer.flags & (PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT |
                            PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE)) == PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT) {
                        for (std::size_t vertex_index = first_vertex;
                             vertex_index < semantic_layer_vertices.size();
                             ++vertex_index) {
                            semantic_layer_vertices[vertex_index].brush_index =
                                -1.0F;
                            semantic_layer_vertices[vertex_index].shape_size[0] =
                                base_image_sampling_coefficient(engine->engine_flags,
                                    PROGPU_NATIVE_IMAGE_SAMPLING_FANT);
                            // Cached layers use clamp, not image repeat modes.
                            semantic_layer_vertices[vertex_index].corner_radius = 0.0F;
                            semantic_layer_vertices[vertex_index].stroke_thickness = 0.0F;
                        }
                    }
                    semantic_render_bundle_span operation{};
                    operation.kind = semantic_replay_kind::pop_layer;
                    operation.group_page = source_on_page;
                    operation.operation_id = command.command_id;
                    operation.target_layer = materialized_depth == 0U
                        ? PROGPU_NATIVE_SCENE_NO_INDEX
                        : materialized_slots[materialized_depth - 1U];
                    operation.target_ignores_alpha = materialized_depth != 0U &&
                        (materialized_layers[materialized_depth - 1U].flags & PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA) != 0U;
                    operation.source_layer = source_layer;
                    operation.first_composite_vertex = first_vertex;
                    operation.composite_vertex_count = composite_vertex_count;
                    operation.blend_mode = layer.blend_mode;
                    operation.backdrop =
                        (layer.flags &
                            PROGPU_NATIVE_SCENE_LAYER_BACKDROP) != 0U;
                    // Ordinary initialized layers still composite with source-over.
                    // Only explicit source AA clips replace their saved backdrop.
                    operation.replace_axis_clip_background = replaces_axis_clip_background(layer);
                    operation.axis_clip_composite = is_byte_axis_clip(layer);
                    operation.linear_byte_opacity =
                        (layer.flags & PROGPU_NATIVE_SCENE_LAYER_LINEAR_BYTE_OPACITY) != 0U &&
                        (engine->target_format == WGPUTextureFormat_RGBA8Unorm ||
                         engine->target_format == WGPUTextureFormat_BGRA8Unorm);
                    operation.cache_content = cached;
                    operation.cache_identity = layer.composite_revision;
                    operation.cache_content_revision =
                        semantic::presentation_content_hash(layer.content_revision, *frame, presentation);
                    if (semantic_partial_damage_active &&
                        operation.target_layer == PROGPU_NATIVE_SCENE_NO_INDEX) {
                        const semantic_scissor target_sc = has_composite_scissor
                            ? composite_scissor
                            : semantic_scissor{0U, 0U, frame->width, frame->height, true};
                        const semantic_scissor clipped = intersect_semantic_scissors(
                            target_sc, semantic_frame_damage);
                        has_composite_scissor = true;
                        composite_drawable = composite_drawable && clipped.drawable;
                        composite_scissor = clipped;
                        if (band_cull_active && !composite_drawable &&
                            !operation.backdrop && operation.effect_count == 0U &&
                            materialized_push_span_indices[source_depth] < compiled_spans.size()) {
                            compiled_spans[materialized_push_span_indices[source_depth]]
                                .composite_drawable = false;
                        }
                    }
                    operation.has_composite_scissor =
                        has_composite_scissor;
                    operation.composite_drawable = composite_drawable;
                    operation.composite_nearest =
                        (layer.flags &
                            PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST) != 0U ||
                        (perspective &&
                            perspective_sampling == PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST);
                    if (has_composite_scissor && composite_drawable) {
                        operation.clip_x = composite_scissor.x;
                        operation.clip_y = composite_scissor.y;
                        operation.clip_width = composite_scissor.width;
                        operation.clip_height = composite_scissor.height;
                    }
                    const bool advanced_blend =
                        is_advanced_group_blend(layer.blend_mode) ||
                        operation.replace_axis_clip_background || operation.axis_clip_composite;
                    if (!operation.backdrop) {
                        if (!append_effect_program(
                            layer.effect_resource_index,
                            operation, source_extent, target_extent,
                            layer.mask_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX))
                            return fail_bundle(PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
                    }
                    if (operation.effect_count != 0U &&
                        !operation.backdrop) {
                        auto& push_operation = compiled_spans[
                            materialized_push_span_indices[source_depth]];
                        push_operation.effect_cache_operation_id =
                            operation.operation_id;
                        push_operation.effect_count =
                            operation.effect_count;
                        if (operation.final_sample_shader) {
                            push_operation.final_sample_shader = true;
                            push_operation.shader_effect = operation.shader_effect;
                            composite_drawable = operation.composite_drawable;
                        }
                        push_operation.can_skip_content_on_effect_cache =
                            !operation.final_sample_shader;
                    }
                    if (cached) {
                        auto& push_operation = compiled_spans[
                            materialized_push_span_indices[source_depth]];
                        push_operation.can_skip_content_on_effect_cache =
                            true;
                        push_operation.effect_cache_operation_id =
                            layer.composite_revision;
                    }
                    const bool mask_in_source_space =
                        advanced_blend && !operation.final_sample_shader;
                    const bool mask_extent_drawable = !mask_in_source_space ||
                        (source_extent.width != 0U && source_extent.height != 0U);
                    // Replay does not composite a non-drawable parent target,
                    // nor resolve a mask into an empty advanced-blend source.
                    // In particular a zero extent cannot host a picture mask.
                    // Retain the layer operation and source input; only omit
                    // the unused GPU mask binding, not resource validation.
                    if (composite_drawable && mask_extent_drawable &&
                        layer.mask_resource_index !=
                            PROGPU_NATIVE_SCENE_NO_INDEX) {
                        const auto resource = read_resource(
                            layer.mask_resource_index);
                        std::uint64_t mask_texture_upload_bytes = 0U;
                        const bool deform_mask_with_composite_guidelines =
                            local_cache &&
                            (composite_state.flags &
                                PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET) != 0U;
                        const auto mask_begin = trace_encode_checkpoints
                            ? cpu_clock::now() : cpu_clock::time_point{};
                        semantic_layer_mask_failure_detail mask_failure;
                        const auto& mask_target = mask_in_source_space
                            ? source_extent : target_extent;
                        const bool mask_created = create_semantic_layer_mask_binding(
                                *engine,
                                bytes,
                                resource,
                                // Advanced-blend resolve passes sample the mask
                                // in source-local scratch coordinates, whereas
                                // direct and final-shader composites sample it
                                // in parent target coordinates.
                                mask_target,
                                frame->dpi_scale,
                                deform_mask_with_composite_guidelines
                                    ? &state_cursor
                                    : nullptr,
                                deform_mask_with_composite_guidelines
                                    ? &composite_state
                                    : nullptr,
                                operation,
                                mask_texture_upload_bytes,
                                target_cursor.current_presentation(),
                                &mask_failure);
                        if (trace_encode_checkpoints) {
                            record_mask_profile(resource, mask_begin, mask_created);
                        }
                        if (!mask_created) {
                            char message[320]{};
                            std::snprintf(message, sizeof(message),
                                "A retained semantic layer-mask binding could not be prepared "
                                "(stage: %s, kind: %u, mask raster: %ux%u px, "
                                "layer: %ux%u px, target: %u,%u %ux%u px, DPI scale: %.3g).",
                                mask_failure.stage,
                                static_cast<unsigned>(mask_failure.kind),
                                static_cast<unsigned>(mask_failure.raster_width),
                                static_cast<unsigned>(mask_failure.raster_height),
                                static_cast<unsigned>(source_extent.width),
                                static_cast<unsigned>(source_extent.height),
                                static_cast<unsigned>(mask_target.x),
                                static_cast<unsigned>(mask_target.y),
                                static_cast<unsigned>(mask_target.width),
                                static_cast<unsigned>(mask_target.height),
                                static_cast<double>(frame->dpi_scale));
                            return fail_bundle(engine->fail(
                                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                                message));
                        }
                        texture_upload_bytes += mask_texture_upload_bytes;
                        semantic_layer_mask_uniform_upload_bytes +=
                            operation.mask_uniform_upload_bytes;
                        semantic_layer_uniform_upload_bytes +=
                            operation.mask_uniform_upload_bytes;
                    }
                    if (advanced_blend) {
                        operation.first_resolve_vertex =
                            static_cast<std::uint32_t>(
                                semantic_layer_vertices.size());
                        append_semantic_layer_quad(
                            semantic_layer_vertices,
                            source_extent,
                            source_extent,
                            engine->semantic_layer_slots[source_layer].width,
                            engine->semantic_layer_slots[source_layer].height,
                            frame->dpi_scale,
                            layer.opacity);
                        operation.target_width =
                            operation.target_layer ==
                                PROGPU_NATIVE_SCENE_NO_INDEX
                                ? frame->width
                                : engine->semantic_layer_slots[
                                    operation.target_layer].width;
                        operation.target_height =
                            operation.target_layer ==
                                PROGPU_NATIVE_SCENE_NO_INDEX
                                ? frame->height
                                : engine->semantic_layer_slots[
                                    operation.target_layer].height;
                        // WebGPU rejects zero-sized scissors. Empty semantic
                        // sources retain their canonical zero sampling extent,
                        // but resolve through the one-pixel bounded scratch
                        // allocation established by preflight.
                        operation.source_width =
                            std::max(source_extent.width, 1U);
                        operation.source_height =
                            std::max(source_extent.height, 1U);
                        operation.first_copy_vertex =
                            static_cast<std::uint32_t>(
                                semantic_layer_vertices.size());
                        const semantic_scissor full_target{
                            target_extent.x,
                            target_extent.y,
                            operation.target_width,
                            operation.target_height,
                            true};
                        append_semantic_layer_quad(
                            semantic_layer_vertices,
                            full_target,
                            full_target,
                            engine->semantic_advanced_output_slot.width,
                            engine->semantic_advanced_output_slot.height,
                            frame->dpi_scale,
                            1.0F);
                        operation.advanced_uniform_offset =
                            advanced_operation_index * 256U;
                        gpu_advanced_blend_sampling_uniforms sampling{};
                        sampling.source_origin[0] =
                            static_cast<float>(source_extent.x) -
                            static_cast<float>(target_extent.x);
                        sampling.source_origin[1] =
                            static_cast<float>(source_extent.y) -
                            static_cast<float>(target_extent.y);
                        sampling.source_extent[0] =
                            static_cast<float>(source_extent.width);
                        sampling.source_extent[1] =
                            static_cast<float>(source_extent.height);
                        sampling.blend_mode = layer.blend_mode;
                        const bool linear_unorm_bytes = engine->target_format == WGPUTextureFormat_RGBA8Unorm ||
                            engine->target_format == WGPUTextureFormat_BGRA8Unorm;
                        sampling.operation_kind = operation.replace_axis_clip_background
                            ? (linear_unorm_bytes ? 3U : 2U) : operation.axis_clip_composite ? 4U : 0U;
                        if ((operation.replace_axis_clip_background || operation.axis_clip_composite) && materialized_depth != 0U) {
                            const auto axis_bounds = [&](const progpu_native_scene_layer& candidate,
                                std::array<float, 4U>& bounds) {
                                if (candidate.mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX)
                                    return false;
                                const auto resource = read_resource(candidate.mask_resource_index);
                                if (resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK ||
                                    resource.payload_size != sizeof(progpu_native_scene_layer_mask)) return false;
                                progpu_native_scene_layer_mask mask{};
                                std::memcpy(&mask, bytes + resource.payload_offset, sizeof(mask));
                                return mask.kind == PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE &&
                                    mask.flags == PROGPU_NATIVE_SCENE_LAYER_MASK_AXIS_CLIP_AREA &&
                                    semantic::try_resolve_semantic_axis_clip_pixel_bounds(mask.bounds,
                                        target_extent, target_cursor.current_presentation(), bounds);
                            };
                            std::array<float, 4U> child{}, parent{};
                            if (axis_bounds(layer, child) &&
                                axis_bounds(materialized_layers[materialized_depth - 1U], parent)) {
                                // Only consecutive source axis clips participate. Ordinary
                                // groups retain their own alpha, masks and opacity boundary.
                                for (auto depth = materialized_depth - 1U; depth != 0U; --depth) {
                                    std::array<float, 4U> ancestor{};
                                    if (!axis_bounds(materialized_layers[depth - 1U], ancestor)) break;
                                    parent[0] = std::max(parent[0], ancestor[0]);
                                    parent[1] = std::max(parent[1], ancestor[1]);
                                    parent[2] = std::min(parent[2], ancestor[2]);
                                    parent[3] = std::min(parent[3], ancestor[3]);
                                }
                                sampling.pattern_kind = 1U;
                                std::copy(parent.begin(), parent.end(), sampling.pattern_color);
                                child[0] = std::max(child[0], parent[0]);
                                child[1] = std::max(child[1], parent[1]);
                                child[2] = std::min(child[2], parent[2]);
                                child[3] = std::min(child[3], parent[3]);
                                std::copy(child.begin(), child.end(), sampling.pattern_background_color);
                            }
                        }
                        WGPUTextureView destination_view =
                            operation.target_layer ==
                                PROGPU_NATIVE_SCENE_NO_INDEX
                                ? engine->semantic_root_slot.view
                                : engine->semantic_layer_slots[
                                    operation.target_layer].view;
                        const auto advanced_begin = trace_encode_checkpoints
                            ? cpu_clock::now() : cpu_clock::time_point{};
                        const bool advanced_created = create_semantic_advanced_blend_binding(
                                *engine,
                                destination_view,
                                sampling,
                                operation);
                        if (trace_encode_checkpoints) {
                            ++profile_bundle_advanced_blend_count;
                            profile_bundle_advanced_blend_ns += stage_nanoseconds(
                                advanced_begin, cpu_clock::now());
                        }
                        if (!advanced_created) {
                            return fail_bundle(engine->fail(
                                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                                "A retained semantic destination-aware blend binding could not be prepared."));
                        }
                        semantic_layer_uniform_upload_bytes +=
                            sizeof(sampling);
                        ++advanced_operation_index;
                    }
                    const bool can_inline_group_composite =
                        source_on_page &&
                        batches_reorder &&
                        operation.target_layer == PROGPU_NATIVE_SCENE_NO_INDEX &&
                        !operation.final_sample_shader &&
                        operation.effect_count == 0U &&
                        !advanced_blend &&
                        !operation.backdrop &&
                        !perspective &&
                        layer.mask_resource_index == PROGPU_NATIVE_SCENE_NO_INDEX &&
                        !operation.linear_byte_opacity &&
                        !operation.target_ignores_alpha &&
                        (layer.flags &
                            (PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE |
                                PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT)) == 0U &&
                        (engine->engine_flags &
                            PROGPU_NATIVE_ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING) == 0U &&
                        composite_vertex_count == 0U &&
                        engine->semantic_layer_vertex_buffer != nullptr &&
                        engine->layer_index_buffer != nullptr &&
                        engine->layer_uniform_bind_group != nullptr;
                    if (can_inline_group_composite) {
                        if (deferred_root_span.active) {
                            resume_root_span();
                        }
                        if (composite_drawable) {
                            const semantic_scissor draw_scissor = has_composite_scissor
                                ? composite_scissor
                                : semantic_scissor{0U, 0U, frame->width, frame->height, true};
                            const semantic_scissor root_extent{0U, 0U, frame->width, frame->height, true};
                            const auto target_presentation = target_cursor.current_presentation();
                            if (!recording_span || active_target_layer != PROGPU_NATIVE_SCENE_NO_INDEX ||
                                active_bundle_uses_depth) {
                                const auto finish_status = finish_active_bundle();
                                if (finish_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                                    return fail_bundle(finish_status);
                                }
                                const auto begin_status = begin_active_bundle(
                                    draw_scissor,
                                    PROGPU_NATIVE_SCENE_NO_INDEX,
                                    PROGPU_NATIVE_SCENE_NO_INDEX,
                                    root_extent,
                                    target_presentation,
                                    false);
                                if (begin_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                                    return fail_bundle(begin_status);
                                }
                            } else if (!has_active_scissor || active_scissor != draw_scissor ||
                                active_mask_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX) {
                                bool switched = false;
                                const auto switch_status = switch_run_state(
                                    draw_scissor,
                                    PROGPU_NATIVE_SCENE_NO_INDEX,
                                    root_extent,
                                    target_presentation,
                                    switched);
                                if (switch_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                                    return fail_bundle(switch_status);
                                }
                                if (!switched) {
                                    const auto finish_status = finish_active_bundle();
                                    if (finish_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                                        return fail_bundle(finish_status);
                                    }
                                    const auto begin_status = begin_active_bundle(
                                        draw_scissor,
                                        PROGPU_NATIVE_SCENE_NO_INDEX,
                                        PROGPU_NATIVE_SCENE_NO_INDEX,
                                        root_extent,
                                        target_presentation,
                                        false);
                                    if (begin_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                                        return fail_bundle(begin_status);
                                    }
                                }
                            }
                            semantic_layer_composite_draw comp_draw{};
                            comp_draw.source_layer = source_layer;
                            comp_draw.first_vertex = first_vertex;
                            comp_draw.quad_count = 1U;
                            comp_draw.blend_mode = operation.blend_mode;
                            comp_draw.composite_nearest = operation.composite_nearest;
                            comp_draw.target_ignores_alpha = operation.target_ignores_alpha;
                            comp_draw.linear_byte_opacity = operation.linear_byte_opacity;
                            if (first_vertex + 4U <= semantic_layer_vertices.size()) {
                                bool finite = true;
                                float min_x = std::numeric_limits<float>::infinity();
                                float min_y = std::numeric_limits<float>::infinity();
                                float max_x = -std::numeric_limits<float>::infinity();
                                float max_y = -std::numeric_limits<float>::infinity();
                                for (std::uint32_t vi = first_vertex; vi < first_vertex + 4U; ++vi) {
                                    const float vx = semantic_layer_vertices[vi].position[0];
                                    const float vy = semantic_layer_vertices[vi].position[1];
                                    finite = finite && std::isfinite(vx) && std::isfinite(vy);
                                    min_x = std::min(min_x, vx);
                                    min_y = std::min(min_y, vy);
                                    max_x = std::max(max_x, vx);
                                    max_y = std::max(max_y, vy);
                                }
                                if (finite) {
                                    comp_draw.has_bounds = true;
                                    comp_draw.bounds_min[0] = min_x;
                                    comp_draw.bounds_min[1] = min_y;
                                    comp_draw.bounds_max[0] = max_x;
                                    comp_draw.bounds_max[1] = max_y;
                                }
                            }
                            active_command_scissor = draw_scissor;
                            const auto queue_status = queue_pending_draw(
                                pending_draw_kind::layer_composite, comp_draw);
                            if (queue_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                                return fail_bundle(queue_status);
                            }
                            used_inline_layer_composite = true;
                        }
                        operation.inlined_composite = true;
                        operation.composite_drawable = false;
                        compiled_spans.push_back(operation);
                        current_target_layer = operation.target_layer;
                        if (!recording_span) {
                            has_active_scissor = false;
                        }
                        continue;
                    }
                    if (operation.target_layer == PROGPU_NATIVE_SCENE_NO_INDEX && deferred_root_span.active) {
                        const auto root_status = flush_deferred_root_span();
                        if (root_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                            return fail_bundle(root_status);
                        }
                    }
                    compiled_spans.push_back(operation);
                    current_target_layer = operation.target_layer;
                    has_active_scissor = false;
                    draw_calls += composite_drawable
                        ? (advanced_blend ? 3U : 1U)
                        : 0U;
                }
                continue;
            }
            if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_CLEAR_TARGET) {
                const auto finish_status = finish_active_bundle();
                if (finish_status != PROGPU_NATIVE_STATUS_SUCCESS) return fail_bundle(finish_status);
                has_active_scissor = false;
                // Target allocation stays outward-rounded. The active binary
                // source clip instead owns pixel-center coverage: admitting an
                // allocation fringe here would erase untouched target pixels.
                auto scissor = (state.flags & PROGPU_NATIVE_SCENE_STATE_CLIP_RECT) != 0U
                    ? resolve_semantic_aliased_composite_scissor(state.clip_rect, target_extent,
                        target_cursor.current_presentation())
                    : resolve_semantic_target_scissor(state, target_extent,
                        frame->width, frame->height, target_cursor.current_presentation());
                if (semantic_partial_damage_active && current_target_layer == PROGPU_NATIVE_SCENE_NO_INDEX)
                    scissor = intersect_semantic_scissors(scissor, semantic_frame_damage);
                if (!scissor.drawable) continue;
                semantic_render_bundle_span operation{};
                operation.kind = semantic_replay_kind::clear_target;
                std::memcpy(&operation.clear_color, bytes + command.payload_offset, sizeof(operation.clear_color));
                operation.target_layer = current_target_layer;
                operation.target_width = current_target_layer == PROGPU_NATIVE_SCENE_NO_INDEX
                    ? frame->width : engine->semantic_layer_slots[current_target_layer].width;
                operation.target_height = current_target_layer == PROGPU_NATIVE_SCENE_NO_INDEX
                    ? frame->height : engine->semantic_layer_slots[current_target_layer].height;
                operation.target_ignores_alpha = target_cursor.current_ignores_alpha();
                operation.clip_x = scissor.x; operation.clip_y = scissor.y;
                operation.clip_width = scissor.width; operation.clip_height = scissor.height;
                operation.draw_call_count = 1U;
                compiled_spans.push_back(std::move(operation));
                ++draw_calls;
                continue;
            }
            if (command.kind <
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC ||
                command.kind >
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH) {
                continue;
            }
            auto scissor = resolve_semantic_target_scissor(
                state,
                target_extent,
                frame->width,
                frame->height,
                target_cursor.current_presentation());
            if (semantic_partial_damage_active &&
                current_target_layer == PROGPU_NATIVE_SCENE_NO_INDEX) {
                scissor = intersect_semantic_scissors(
                    scissor,
                    semantic_frame_damage);
            }
            if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_RGB_GLYPH_RUN) {
                const auto finish_status = finish_active_bundle();
                if (finish_status != PROGPU_NATIVE_STATUS_SUCCESS) return fail_bundle(finish_status);
                // A direct pass separates surrounding bundles even when this
                // occurrence clips out. Never append later draws to a closed
                // encoder merely because its cached scissor still matches.
                has_active_scissor = false;
                if (!scissor.drawable) continue;
                progpu_native_scene_rgb_glyph_draw draw{};
                std::memcpy(&draw, bytes + command.payload_offset, sizeof(draw));
                std::int32_t offset_x{}, offset_y{};
                if (!semantic::try_resolve_rgb_glyph_translation(draw, state, target_extent,
                        target_cursor.current_presentation(), target_cursor.current_ignores_alpha(),
                        offset_x, offset_y) || current_target_layer >= engine->semantic_layer_slots.size())
                    return fail_bundle(engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                        "A preflighted RGB glyph scope lost its physical target identity."));
                semantic_render_bundle_span operation{};
                try {
                    auto packet = std::make_shared<semantic_rgb_glyph_packet>();
                    packet->policy = {draw.gamma, draw.enhanced_contrast, draw.cleartype_level,
                        draw.pixel_geometry, static_cast<rgb_glyph_filter_model>(draw.filter_model),
                        draw.coverage_transfer};
                    const auto resource = read_resource(command.resource_index);
                    packet->segments.resize(resource.auxiliary_size / sizeof(progpu_native_path_segment));
                    std::memcpy(packet->segments.data(), bytes + resource.auxiliary_offset, resource.auxiliary_size);
                    packet->tiles.reserve(draw.glyph_count);
                    for (std::uint32_t glyph = 0U; glyph < draw.glyph_count; ++glyph) {
                        progpu_native_scene_rgb_glyph_tile tile{};
                        progpu_native_scene_glyph_outline outline{};
                        std::memcpy(&tile, bytes + command.payload_offset + sizeof(draw) +
                            std::size_t{glyph} * sizeof(tile), sizeof(tile));
                        std::memcpy(&outline, bytes + resource.payload_offset +
                            std::size_t{tile.outline_index} * sizeof(outline), sizeof(outline));
                        auto color = tile.foreground;
                        color.a *= state.opacity;
                        packet->tiles.push_back({
                            {static_cast<std::uint32_t>(outline.segment_offset),
                                static_cast<std::uint32_t>(outline.segment_count),
                                outline.min_x, outline.min_y, outline.max_x, outline.max_y, 0U, 0U},
                            tile.x_start, tile.y_start, tile.scale, tile.subpixel_x, tile.width, tile.height,
                            tile.target_x + offset_x, tile.target_y + offset_y, color});
                    }
                    operation.kind = semantic_replay_kind::rgb_glyphs;
                    operation.rgb_glyphs = std::move(packet);
                    operation.target_layer = current_target_layer;
                    const auto& target_slot = engine->semantic_layer_slots[current_target_layer];
                    operation.target_width = target_slot.width;
                    operation.target_height = target_slot.height;
                    operation.target_ignores_alpha = true;
                    operation.clip_x = scissor.x;
                    operation.clip_y = scissor.y;
                    operation.clip_width = scissor.width;
                    operation.clip_height = scissor.height;
                    operation.draw_call_count = 3U;
                    if ((state.flags & PROGPU_NATIVE_SCENE_STATE_MASK) != 0U) {
                        const auto mask_resource = read_resource(state.mask_resource_index);
                        std::uint64_t mask_texture_upload_bytes = 0U;
                        const auto mask_begin = trace_encode_checkpoints
                            ? cpu_clock::now() : cpu_clock::time_point{};
                        const bool mask_created = create_semantic_layer_mask_binding(*engine, bytes,
                            mask_resource, target_extent, frame->dpi_scale, nullptr, nullptr,
                            operation, mask_texture_upload_bytes, target_cursor.current_presentation());
                        if (trace_encode_checkpoints)
                            record_mask_profile(mask_resource, mask_begin, mask_created);
                        if (!mask_created) {
                            release_mask_resources(operation);
                            return fail_bundle(engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                                "The original RGB glyph source mask could not be retained."));
                        }
                        texture_upload_bytes += mask_texture_upload_bytes;
                        semantic_layer_mask_uniform_upload_bytes += operation.mask_uniform_upload_bytes;
                        semantic_layer_uniform_upload_bytes += operation.mask_uniform_upload_bytes;
                    }
                    compiled_spans.push_back(std::move(operation));
                    note_family(command.kind);
                } catch (const std::bad_alloc&) {
                    release_mask_resources(operation);
                    return fail_bundle(engine->fail(PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                        "The immutable RGB glyph replay packet could not be retained."));
                }
                continue;
            }
            bool command_uses_inline_clip = false;
            if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC ||
                command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY ||
                command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH) {
                command_uses_inline_clip =
                    semantic_analytic_draw_index < semantic_analytic_page.draw_fast_kind.size() &&
                    semantic_analytic_page.draw_fast_kind[semantic_analytic_draw_index] != 0U;
            } else if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH) {
                command_uses_inline_clip =
                    semantic_path_draw_index < semantic_path_page.draw_fast_kind.size() &&
                    semantic_path_page.draw_fast_kind[semantic_path_draw_index] != 0U;
            } else if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN) {
                command_uses_inline_clip =
                    semantic_glyph_draw_index < semantic_glyph_page.draws.size() &&
                    semantic_glyph_page.draws[semantic_glyph_draw_index].uses_inline_clip;
            } else if (command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE) {
                command_uses_inline_clip =
                    semantic_image_draw_index < semantic_image_page.draws.size() &&
                    semantic_image_page.draws[semantic_image_draw_index].uses_inline_clip;
            }
            const std::uint32_t mask_resource_index =
                (!command_uses_inline_clip &&
                    (state.flags & PROGPU_NATIVE_SCENE_STATE_MASK) != 0U)
                ? state.mask_resource_index
                : PROGPU_NATIVE_SCENE_NO_INDEX;
            const semantic_scissor orig_draw_scissor = scissor;
            if (scissor.drawable && command_uses_inline_clip) {
                scissor = resolve_pass_scissor(
                    target_extent, target_cursor.current_presentation());
                if (semantic_partial_damage_active &&
                    current_target_layer == PROGPU_NATIVE_SCENE_NO_INDEX) {
                    scissor = intersect_semantic_scissors(
                        scissor,
                        semantic_frame_damage);
                }
            }
            active_command_scissor = (!engine->semantic_compile_only &&
                !compiled.late_translation && orig_draw_scissor.drawable)
                ? orig_draw_scissor
                : scissor;
            const bool command_uses_depth =
                command.kind ==
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH ||
                command.kind ==
                    PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH;
            if (scissor.drawable &&
                (!has_active_scissor || scissor != active_scissor ||
                    current_target_layer != active_target_layer ||
                    mask_resource_index != active_mask_resource_index ||
                    command_uses_depth != active_bundle_uses_depth)) {
                // A change of scissor or mask within the target of a run whose
                // draws may be reordered continues the run in another state.
                bool switched = false;
                if (recording_span && batches_reorder && has_active_scissor &&
                    current_target_layer == active_target_layer && !command_uses_depth) {
                    const auto switch_status = switch_run_state(
                        scissor,
                        mask_resource_index,
                        target_extent,
                        target_cursor.current_presentation(),
                        switched);
                    if (switch_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return fail_bundle(switch_status);
                    }
                }
                if (!switched) {
                    const auto finish_status = finish_active_bundle();
                    if (finish_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return fail_bundle(finish_status);
                    }
                    const auto begin_status = begin_active_bundle(
                        scissor,
                        current_target_layer,
                        mask_resource_index,
                        target_extent,
                        target_cursor.current_presentation(),
                        command_uses_depth);
                    if (begin_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        return fail_bundle(begin_status);
                    }
                }
            }
            if (scissor.drawable) {
                note_family((command.kind ==
                            PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY ||
                        command.kind ==
                            PROGPU_NATIVE_SCENE_COMMAND_DRAW_POINT_BATCH ||
                        command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH ||
                        command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE ||
                        command.kind ==
                            PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH)
                    ? static_cast<std::uint32_t>(
                        PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC)
                    : command.kind);
            }
            progpu_native_status status =
                PROGPU_NATIVE_STATUS_SUCCESS;
            switch (command.kind) {
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC: {
                    if (semantic_analytic_draw_index >=
                        semantic_analytic_page.draws.size()) {
                        return fail_bundle(engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "The semantic analytic packed-page index is invalid."));
                    }
                    const auto draw_index = semantic_analytic_draw_index;
                    ++semantic_analytic_draw_index;
                    if (scissor.drawable) {
                        if (draw_index < semantic_analytic_page.draw_fast_kind.size() &&
                            semantic_analytic_page.draw_fast_kind[draw_index] == 1U) {
                            const auto& box_draw = semantic_analytic_page.solid_box_draws[
                                semantic_analytic_page.draw_fast_index[draw_index]];
                            if (box_draw.instance_count != 0U) {
                                status = queue_pending_draw(pending_draw_kind::solid_box, box_draw);
                            }
                        } else {
                            const auto& draw =
                                semantic_analytic_page.draws[draw_index];
                            status = queue_pending_draw(pending_draw_kind::analytic, draw);
                        }
                    }
                    break;
                }
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY: {
                    if (semantic_analytic_draw_index >=
                        semantic_analytic_page.draws.size()) {
                        return fail_bundle(engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "The semantic geometry packed-page index is invalid."));
                    }
                    const auto draw_index = semantic_analytic_draw_index;
                    ++semantic_analytic_draw_index;
                    if (scissor.drawable) {
                        if (draw_index < semantic_analytic_page.draw_fast_kind.size() &&
                            semantic_analytic_page.draw_fast_kind[draw_index] == 1U) {
                            const auto& box_draw = semantic_analytic_page.solid_box_draws[
                                semantic_analytic_page.draw_fast_index[draw_index]];
                            if (box_draw.instance_count != 0U) {
                                status = queue_pending_draw(pending_draw_kind::solid_box, box_draw);
                            }
                        } else {
                            const auto& draw =
                                semantic_analytic_page.draws[draw_index];
                            status = queue_pending_draw(pending_draw_kind::analytic, draw);
                        }
                    }
                    break;
                }
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_POINT_BATCH: {
                    if (semantic_analytic_draw_index >=
                        semantic_analytic_page.draws.size()) {
                        return fail_bundle(engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "The semantic point-batch packed-page index is invalid."));
                    }
                    const auto draw_index = semantic_analytic_draw_index;
                    ++semantic_analytic_draw_index;
                    if (scissor.drawable) {
                        const auto& draw =
                            semantic_analytic_page.draws[draw_index];
                        status = queue_pending_draw(pending_draw_kind::analytic, draw);
                    }
                    break;
                }
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE:
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH: {
                    if (semantic_analytic_draw_index >=
                        semantic_analytic_page.draws.size()) {
                        return fail_bundle(engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "The semantic vertex-mesh packed-page index is invalid."));
                    }
                    const auto draw_index = semantic_analytic_draw_index;
                    ++semantic_analytic_draw_index;
                    if (scissor.drawable) {
                        const auto& draw =
                            semantic_analytic_page.draws[draw_index];
                        status = queue_pending_draw(pending_draw_kind::analytic, draw);
                    }
                    break;
                }
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH: {
                    if (semantic_analytic_draw_index >=
                        semantic_analytic_page.draws.size()) {
                        return fail_bundle(engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "The semantic stroke-batch packed-page index is invalid."));
                    }
                    const auto draw_index = semantic_analytic_draw_index;
                    ++semantic_analytic_draw_index;
                    if (scissor.drawable) {
                        if (draw_index < semantic_analytic_page.draw_fast_kind.size() &&
                            semantic_analytic_page.draw_fast_kind[draw_index] == 2U) {
                            const auto& stroke_draw = semantic_analytic_page.stroke_draws[
                                semantic_analytic_page.draw_fast_index[draw_index]];
                            if (stroke_draw.instance_count != 0U) {
                                status = queue_pending_draw(pending_draw_kind::stroke, stroke_draw);
                            }
                        } else {
                            const auto& draw =
                                semantic_analytic_page.draws[draw_index];
                            status = queue_pending_draw(pending_draw_kind::analytic, draw);
                        }
                    }
                    break;
                }
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH:
            case PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH: {
                    if (semantic_path_draw_index >=
                        semantic_path_page.draws.size()) {
                        return fail_bundle(engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "The semantic path packed-page index is invalid."));
                    }
                    const auto draw_index = semantic_path_draw_index;
                    ++semantic_path_draw_index;
                    if (scissor.drawable) {
                        if (draw_index < semantic_path_page.draw_fast_kind.size() &&
                            semantic_path_page.draw_fast_kind[draw_index] == 1U) {
                            const auto& area_draw = semantic_path_page.monotone_area_draws[
                                semantic_path_page.draw_fast_index[draw_index]];
                            if (area_draw.instance_count != 0U) {
                                status = queue_pending_draw(pending_draw_kind::monotone_area, area_draw);
                            }
                        } else {
                            const auto& draw = semantic_path_page.draws[draw_index];
                            status = queue_pending_draw(pending_draw_kind::path, draw);
                        }
                    }
                    break;
                }
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_PAINTED_GLYPH_RUN:
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN: {
                    if (semantic_glyph_draw_index >=
                        semantic_glyph_page.draws.size()) {
                        return fail_bundle(engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "The semantic glyph packed-page index is invalid."));
                    }
                    const auto draw_index = semantic_glyph_draw_index;
                    ++semantic_glyph_draw_index;
                    if (scissor.drawable) {
                        const auto& draw =
                            semantic_glyph_page.draws[draw_index];
                        status = queue_pending_draw(pending_draw_kind::glyph, draw);
                    }
                    break;
                }
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE: {
                    if (semantic_image_draw_index >=
                        semantic_image_page.draws.size()) {
                        return fail_bundle(engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "The semantic image packed-page index is invalid."));
                    }
                    const auto draw_index = semantic_image_draw_index;
                    ++semantic_image_draw_index;
                    if (scissor.drawable && recording_span) {
                        status = queue_pending_draw(pending_draw_kind::image, pending_image{draw_index});
                    } else if (scissor.drawable) {
                        status = flush_pending_draw();
                        if (status == PROGPU_NATIVE_STATUS_SUCCESS) {
                            const auto draw_begin = trace_encode_checkpoints
                                ? cpu_clock::now() : cpu_clock::time_point{};
                            status = encode_semantic_image_bundle_draw(
                                    *engine,
                                    bundle_encoder,
                                    semantic_image_page.draws[draw_index],
                                    current_target_layer,
                                    active_mask.mask_bind_group,
                                    active_mask.mask_chain_bind_group);
                            if (trace_encode_checkpoints) {
                                ++profile_bundle_draw_count;
                                profile_bundle_draw_ns += stage_nanoseconds(
                                    draw_begin, cpu_clock::now());
                            }
                            if (status == PROGPU_NATIVE_STATUS_SUCCESS) {
                                ++draw_calls;
                                ++active_bundle_draw_count;
                            }
                        }
                    }
                    break;
                }
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH:
                case PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH: {
                    if (semantic_3d_draw_index >=
                        compiled.scene_3d_cache.draws.size()) {
                        return fail_bundle(engine->fail(
                            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                            "The semantic retained 3D packed-page index is invalid."));
                    }
                    const auto draw_index = semantic_3d_draw_index++;
                    if (scissor.drawable) {
                        status = flush_pending_draw();
                        if (status == PROGPU_NATIVE_STATUS_SUCCESS) {
                            const auto draw_begin = trace_encode_checkpoints
                                ? cpu_clock::now() : cpu_clock::time_point{};
                            status = encode_semantic_3d_bundle_draw(
                                *engine,
                                bundle_encoder,
                                compiled.scene_3d_cache.draws[draw_index]);
                            if (trace_encode_checkpoints) {
                                ++profile_bundle_draw_count;
                                profile_bundle_draw_ns += stage_nanoseconds(
                                    draw_begin, cpu_clock::now());
                            }
                            if (status == PROGPU_NATIVE_STATUS_SUCCESS) {
                                ++draw_calls;
                                ++active_bundle_draw_count;
                            }
                        }
                    }
                    break;
                }
                default:
                    break;
            }
            if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
                return fail_bundle(status);
            }
        }

        if (semantic_destination_sampling_active) {
            engine->semantic_root_copy_vertex =
                static_cast<std::uint32_t>(
                    semantic_layer_vertices.size());
            const semantic_scissor root_extent{
                0U, 0U, frame->width, frame->height, true};
            append_semantic_layer_quad(
                semantic_layer_vertices,
                root_extent,
                root_extent,
                engine->semantic_root_slot.width,
                engine->semantic_root_slot.height,
                frame->dpi_scale,
                1.0F);
            ++draw_calls;
        }

        if (semantic_analytic_draw_index !=
                semantic_analytic_draw_count ||
            semantic_path_draw_index != semantic_path_draw_count ||
            semantic_glyph_draw_index != semantic_glyph_draw_count ||
            semantic_image_draw_index != semantic_image_draw_count ||
            semantic_3d_draw_index != semantic_3d_draw_count) {
            return fail_bundle(engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "A semantic packed-page draw count is inconsistent."));
        }
        if (layer_scope_depth != 0U || materialized_depth != 0U ||
            semantic_layer_vertices.size() !=
                expected_semantic_layer_vertices ||
            advanced_operation_index != semantic_advanced_layer_count ||
            compiled_effect_dispatches.size() !=
                semantic_effect_node_count - semantic_shader_effect_count ||
            semantic_effect_uniform_cursor !=
                semantic_effect_uniform_bytes) {
            return fail_bundle(engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic isolated-layer replay program is inconsistent."));
        }

        const auto finish_status = finish_active_bundle();
        if (finish_status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return fail_bundle(finish_status);
        }
        const auto root_finish_status = flush_deferred_root_span();
        if (root_finish_status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return fail_bundle(root_finish_status);
        }
        for (std::uint32_t page_idx = 0U;
             page_idx < group_plan.page_count && page_idx < deferred_page_spans.size();
             ++page_idx) {
            const auto page_status = flush_deferred_page_span(page_idx);
            if (page_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                return fail_bundle(page_status);
            }
        }
        // What the spans gathered, before the passes that read it. It is gathered
        // anew whenever the spans are recorded, so it is written whole.
        {
            const auto write = [&](WGPUBuffer buffer, const auto& values) noexcept -> std::uint64_t {
                const std::uint64_t bytes = values.size() * sizeof(values[0]);
                if (bytes != 0U) {
                    wgpuQueueWriteBuffer(engine->queue, buffer, 0U, values.data(), static_cast<std::size_t>(bytes));
                }
                return bytes;
            };
            if (!compiled.batched_analytic_indices.empty() && compiled.batched_analytic_index_buffer != nullptr) {
                index_upload_bytes += compiled.batched_analytic_index_mirror.upload(
                    std::as_bytes(std::span(compiled.batched_analytic_indices)),
                    [engine, buf = compiled.batched_analytic_index_buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                        wgpuQueueWriteBuffer(engine->queue, buf, offset, data, size);
                    },
                    engine->counted_uploads,
                    progpu::native::range_upload_content::indices);
            }
            if (!compiled.batched_path_indices.empty() && compiled.batched_path_index_buffer != nullptr) {
                index_upload_bytes += compiled.batched_path_index_mirror.upload(
                    std::as_bytes(std::span(compiled.batched_path_indices)),
                    [engine, buf = compiled.batched_path_index_buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                        wgpuQueueWriteBuffer(engine->queue, buf, offset, data, size);
                    },
                    engine->counted_uploads,
                    progpu::native::range_upload_content::indices);
            }
            std::uint64_t bg_bytes = 0U;
            if (!compiled.batched_glyph_instances.empty() && compiled.batched_glyph_buffer != nullptr) {
                bg_bytes = compiled.batched_glyph_mirror.upload(
                    std::as_bytes(std::span(compiled.batched_glyph_instances)),
                    [engine, buf = compiled.batched_glyph_buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                        wgpuQueueWriteBuffer(engine->queue, buf, offset, data, size);
                    },
                    engine->counted_uploads);
            }
            std::uint64_t bug_bytes = 0U;
            if (!compiled.batched_upright_glyph_instances.empty() && compiled.batched_upright_glyph_buffer != nullptr) {
                bug_bytes = compiled.batched_upright_glyph_mirror.upload(
                    std::as_bytes(std::span(compiled.batched_upright_glyph_instances)),
                    [engine, buf = compiled.batched_upright_glyph_buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                        wgpuQueueWriteBuffer(engine->queue, buf, offset, data, size);
                    },
                    engine->counted_uploads);
            }
            std::uint64_t bsb_bytes = 0U;
            if (!compiled.batched_solid_box_instances.empty() && compiled.batched_solid_box_buffer != nullptr) {
                bsb_bytes = compiled.batched_solid_box_mirror.upload(
                    std::as_bytes(std::span(compiled.batched_solid_box_instances)),
                    [engine, buf = compiled.batched_solid_box_buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                        wgpuQueueWriteBuffer(engine->queue, buf, offset, data, size);
                    },
                    engine->counted_uploads);
            }
            std::uint64_t bui_bytes = 0U;
            if (!compiled.batched_ui_batch_instances.empty() && compiled.batched_ui_batch_buffer != nullptr) {
                bui_bytes = compiled.batched_ui_batch_mirror.upload(
                    std::as_bytes(std::span(compiled.batched_ui_batch_instances)),
                    [engine, buf = compiled.batched_ui_batch_buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                        wgpuQueueWriteBuffer(engine->queue, buf, offset, data, size);
                    },
                    engine->counted_uploads);
            }
            std::uint64_t bst_bytes = 0U;
            if (!compiled.batched_stroke_instances.empty() && compiled.batched_stroke_buffer != nullptr) {
                bst_bytes = compiled.batched_stroke_mirror.upload(
                    std::as_bytes(std::span(compiled.batched_stroke_instances)),
                    [engine, buf = compiled.batched_stroke_buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                        wgpuQueueWriteBuffer(engine->queue, buf, offset, data, size);
                    },
                    engine->counted_uploads);
            }
            std::uint64_t bma_bytes = 0U;
            if (!compiled.batched_monotone_area_instances.empty() && compiled.batched_monotone_area_buffer != nullptr) {
                bma_bytes = compiled.batched_monotone_area_mirror.upload(
                    std::as_bytes(std::span(compiled.batched_monotone_area_instances)),
                    [engine, buf = compiled.batched_monotone_area_buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                        wgpuQueueWriteBuffer(engine->queue, buf, offset, data, size);
                    },
                    engine->counted_uploads);
            }
            std::uint64_t bi_bytes = 0U;
            if (!semantic_image_page.batched_vertices.empty() && semantic_image_page.batched_vertex_buffer != nullptr) {
                bi_bytes = semantic_image_page.batched_vertex_mirror.upload(
                    std::as_bytes(std::span(semantic_image_page.batched_vertices)),
                    [engine, buf = semantic_image_page.batched_vertex_buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                        wgpuQueueWriteBuffer(engine->queue, buf, offset, data, size);
                    },
                    engine->counted_uploads);
            }
            vertex_upload_bytes += bg_bytes + bug_bytes + bsb_bytes + bui_bytes + bst_bytes + bma_bytes + bi_bytes;
            if (trace_encode_checkpoints) {
                std::fprintf(
                    stderr,
                    "ProGPU native geometry breakdown: analyticVtx=%zu(%zu kB) solidBox=%zu(%zu kB) stroke=%zu(%zu kB) "
                    "monoArea=%zu(%zu kB) glyph96=%zu(%zu kB) upright32=%zu(%zu kB) pathVtx=%zu(%zu kB) inlineClips=%zu(%zu kB) rawFlags=%u%u%u%u\n",
                    compiled.vertices.size(), compiled.vertices.size() * sizeof(progpu::native::vector_vertex) / 1024U,
                    compiled.batched_solid_box_instances.size(), static_cast<std::size_t>(bsb_bytes / 1024U),
                    compiled.batched_stroke_instances.size(), static_cast<std::size_t>(bst_bytes / 1024U),
                    compiled.batched_monotone_area_instances.size(), static_cast<std::size_t>(bma_bytes / 1024U),
                    compiled.batched_glyph_instances.size(), static_cast<std::size_t>(bg_bytes / 1024U),
                    compiled.batched_upright_glyph_instances.size(), static_cast<std::size_t>(bug_bytes / 1024U),
                    compiled.path_vertices.size(), compiled.path_vertices.size() * sizeof(progpu::native::vector_vertex) / 1024U,
                    compiled.inline_analytic_clips.size(), compiled.inline_analytic_clips.size() * sizeof(gpu_mask_sampling_uniforms) / 1024U,
                    used_raw_analytic_indices ? 1U : 0U,
                    used_raw_solid_box ? 1U : 0U,
                    used_raw_stroke ? 1U : 0U,
                    used_raw_glyph ? 1U : 0U);
            }
            // Only upload raw unbatched family buffers when at least one recorded
            // span actually binds them (eliminates double geometry upload).
            if (!engine->semantic_compile_only) {
                const auto write_raw = [engine](WGPUBuffer buffer) noexcept {
                    return [engine, buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
                        wgpuQueueWriteBuffer(engine->queue, buffer, offset, data, size);
                    };
                };
                if (used_raw_analytic_indices && compiled.own_analytic_indices_pending &&
                    semantic_analytic_page.index_buffer != nullptr) {
                    const std::uint64_t uploaded = semantic_analytic_page.index_mirror.upload(
                        std::as_bytes(std::span(compiled.indices)),
                        write_raw(semantic_analytic_page.index_buffer),
                        engine->counted_uploads,
                        progpu::native::range_upload_content::indices);
                    semantic_analytic_index_upload_bytes += uploaded;
                    index_upload_bytes += uploaded;
                    compiled.own_analytic_indices_pending = false;
                }
                if (used_raw_solid_box && compiled.own_solid_box_pending &&
                    compiled.solid_box_buffer != nullptr) {
                    const std::uint64_t uploaded = write(compiled.solid_box_buffer, compiled.solid_box_instances);
                    semantic_analytic_vertex_upload_bytes += uploaded;
                    vertex_upload_bytes += uploaded;
                    compiled.own_solid_box_pending = false;
                }
                if (used_raw_stroke && compiled.own_stroke_pending &&
                    compiled.stroke_buffer != nullptr) {
                    const std::uint64_t uploaded = write(compiled.stroke_buffer, compiled.stroke_instances);
                    semantic_analytic_vertex_upload_bytes += uploaded;
                    vertex_upload_bytes += uploaded;
                    compiled.own_stroke_pending = false;
                }
                if (used_raw_monotone_area && compiled.own_monotone_area_pending &&
                    compiled.monotone_area_buffer != nullptr) {
                    const std::uint64_t uploaded = write(compiled.monotone_area_buffer, compiled.monotone_area_instances);
                    vertex_upload_bytes += uploaded;
                    compiled.own_monotone_area_pending = false;
                }
                if (used_raw_glyph && compiled.own_glyphs_pending &&
                    compiled.text_vertex_buffer != nullptr &&
                    !compiled.glyph_instances.empty()) {
                    const std::uint64_t uploaded = compiled.text_vertex_mirror.upload(
                        std::as_bytes(std::span(compiled.glyph_instances)),
                        write_raw(compiled.text_vertex_buffer),
                        engine->counted_uploads);
                    vertex_upload_bytes += uploaded;
                    compiled.own_glyphs_pending = false;
                }
            }
        }
        if (!semantic_layer_vertices.empty()) {
            const std::uint64_t layer_vertex_bytes =
                semantic_layer_vertices.size() *
                sizeof(progpu::native::vector_vertex);
            const std::uint64_t layer_vertex_hash = append_content_hash64(
                14695981039346656037ULL,
                semantic_layer_vertices.data(),
                static_cast<std::size_t>(layer_vertex_bytes));
            if (engine->semantic_layer_vertex_content_hash !=
                    layer_vertex_hash ||
                engine->semantic_layer_vertex_content_bytes !=
                    layer_vertex_bytes) {
                wgpuQueueWriteBuffer(
                    engine->queue,
                    engine->semantic_layer_vertex_buffer,
                    0U,
                    semantic_layer_vertices.data(),
                    layer_vertex_bytes);
                engine->semantic_layer_vertex_content_hash =
                    layer_vertex_hash;
                engine->semantic_layer_vertex_content_bytes =
                    layer_vertex_bytes;
                vertex_upload_bytes += layer_vertex_bytes;
                semantic_layer_vertex_upload_bytes = layer_vertex_bytes;
            }
        }
        if (!semantic_effect_uniform_data.empty()) {
            wgpuQueueWriteBuffer(
                engine->queue,
                engine->semantic_effect_uniform_buffer,
                0U,
                semantic_effect_uniform_data.data(),
                semantic_effect_uniform_data.size());
            semantic_layer_effect_uniform_upload_bytes +=
                semantic_effect_uniform_data.size();
            semantic_layer_uniform_upload_bytes +=
                semantic_effect_uniform_data.size();
        }
        if (compiled_commands.failed()) {
            return fail_bundle(engine->fail(
                PROGPU_NATIVE_STATUS_OUT_OF_MEMORY,
                "The commands of the semantic clip spans could not be retained."));
        }
        compiled.render_bundle_spans = std::move(compiled_spans);
        compiled.span_bundles.end_compile();
        compiled.span_promotion_pending = true;
        compiled.effect_dispatches =
            std::move(compiled_effect_dispatches);
        compiled.render_bundle_valid = true;
        compiled.render_bundle_scene_hash =
            semantic_bundle_replay_hash;
        compiled.render_bundle_dpi_scale = frame->dpi_scale;
        compiled.render_bundle_width = frame->width;
        compiled.render_bundle_height = frame->height;
        compiled.render_bundle_draw_call_count = draw_calls;
        compiled.render_bundle_family_switch_count =
            family_switches;
        compiled.render_bundle_uses_layer_vertices = used_inline_layer_composite;
        compiled.render_bundle_layer_vertex_generation = engine->semantic_layer_vertex_generation;
        compiled.render_bundle_layer_allocation_count = engine->semantic_layer_allocation_count;
    } else if (semantic_draw_count != 0U ||
        semantic_has_materialized_layers) {
        draw_calls = compiled.render_bundle_draw_call_count;
        family_switches =
            compiled.render_bundle_family_switch_count;
        if (compiled.span_promotion_pending) {
            // The compiled scene is drawn again as it is. Its command lists
            // repeat from here on, so every list with enough draws becomes
            // a bundle now. A list that cannot is still replayed directly.
            compiled.span_promotion_pending = false;
            auto& kept = compiled.span_bundles;
            const auto format =
                static_cast<std::uint32_t>(engine->target_format);
            for (auto& span : compiled.render_bundle_spans) {
                if (span.kind != semantic_replay_kind::bundle ||
                    span.bundle != nullptr ||
                    span.draw_call_count <
                        progpu::native::span_commands::
                            kept_bundle_min_draws) {
                    continue;
                }
                const auto* words = compiled.span_commands.data() +
                    span.command_offset;
                const auto hash =
                    progpu::native::span_commands::hash_words(
                        format, words, span.command_count);
                auto bundle = reinterpret_cast<WGPURenderBundle>(
                    kept.find(hash, format, words, span.command_count));
                if (bundle != nullptr) {
                    wgpuRenderBundleAddRef(bundle);
                    ++profile_span_kept_count;
                } else {
                    bundle = create_semantic_span_bundle(
                        *engine, words, span.command_count);
                    ++profile_bundle_create_count;
                    ++profile_bundle_finish_count;
                    if (bundle != nullptr &&
                        kept.insert(
                            hash, format, words, span.command_count,
                            reinterpret_cast<std::uintptr_t>(bundle))) {
                        wgpuRenderBundleAddRef(bundle);
                    }
                }
                span.bundle = bundle;
            }
        }
    }
    uniform_upload_bytes += semantic_layer_uniform_upload_bytes;
    if (engine->semantic_destination_sampling_active !=
            semantic_destination_sampling_active) {
        discard_encoder();
        return engine->fail(
            PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "Semantic destination sampling changed during bundle compilation.");
    }
    if (engine->semantic_compile_only) {
        // A retained group compiled on its own (stage 2 of #470): its spans are
        // drawn by the root pass of its tree, and the encoder stays open with the
        // compute work of the compile for the submit of that pass.
        if (metrics != nullptr && metrics->struct_size >= legacy_metrics_size) {
            metrics->command_count = header.command_count;
            metrics->draw_call_count = draw_calls;
            metrics->vertex_upload_bytes = vertex_upload_bytes;
            metrics->index_upload_bytes = index_upload_bytes;
            metrics->texture_upload_bytes = texture_upload_bytes;
            metrics->uniform_upload_bytes = uniform_upload_bytes;
            if (metrics->struct_size >= offsetof(progpu_native_scene_frame_metrics,
                    gradient_stop_upload_bytes) + sizeof(std::uint64_t)) {
                metrics->brush_upload_bytes = semantic_brush_upload_bytes;
                metrics->gradient_stop_upload_bytes = semantic_gradient_stop_upload_bytes;
            }
        }
        // Retire completed raster batches and trim idle staging buffers on every frame
    // even when no new path rasters are emitted (e.g. after chart entrance animations end).
    if (!engine->semantic_compile_only) {
        engine->poll_raster_retirement();
    }
    engine->last_error.clear();
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (trace_encode_checkpoints) {
        cpu_bundle_end = cpu_clock::now();
        trace_encode_checkpoint(
            "bundles", cpu_prepare_end, cpu_bundle_end,
            header.command_count, semantic_render_bundle_hit,
            compiled.render_bundle_spans.size());
        const auto to_ms = [](std::uint64_t nanoseconds) noexcept {
            return static_cast<double>(nanoseconds) / 1'000'000.0;
        };
        const auto measured_ns = profile_bundle_create_ns +
            profile_bundle_finish_ns + profile_bundle_release_ns +
            profile_bundle_draw_ns + profile_bundle_mask_ns +
            profile_bundle_advanced_blend_ns;
        const auto total_ns = stage_nanoseconds(cpu_prepare_end, cpu_bundle_end);
        const auto other_ns = total_ns > measured_ns
            ? total_ns - measured_ns : 0U;
        std::fprintf(stderr,
            "ProGPU native semantic bundle operations: scene=%llu, "
            "generation=%llu, commands=%u, spans=%zu, "
            "direct=%u, kept=%u, keptBundles=%zu, "
            "create=%u/%.3fms, draw=%u/%.3fms, finish=%u/%.3fms, "
            "release=%u/%.3fms, mask=%u/%.3fms, "
            "advancedBlend=%u/%.3fms, otherMs=%.3f\n",
            static_cast<unsigned long long>(frame->scene_id),
            static_cast<unsigned long long>(frame->generation),
            header.command_count,
            compiled.render_bundle_spans.size(),
            profile_span_direct_count, profile_span_kept_count,
            compiled.span_bundles.size(),
            profile_bundle_create_count, to_ms(profile_bundle_create_ns),
            profile_bundle_draw_count, to_ms(profile_bundle_draw_ns),
            profile_bundle_finish_count, to_ms(profile_bundle_finish_ns),
            profile_bundle_release_count, to_ms(profile_bundle_release_ns),
            profile_bundle_mask_count, to_ms(profile_bundle_mask_ns),
            profile_bundle_advanced_blend_count,
            to_ms(profile_bundle_advanced_blend_ns),
            to_ms(other_ns));
        static constexpr std::array<const char*, 9U> mask_kind_names{
            "invalid", "rounded", "coverage", "analyticChain",
            "vectorClip", "brush", "composite", "geometry", "picture"};
        for (std::size_t kind = 1U; kind < mask_kind_names.size(); ++kind) {
            if (profile_bundle_mask_kind_count[kind] == 0U) continue;
            std::fprintf(stderr,
                "ProGPU native semantic mask kind: scene=%llu, generation=%llu, "
                "kind=%zu/%s, count=%u, cpuMs=%.3f\n",
                static_cast<unsigned long long>(frame->scene_id),
                static_cast<unsigned long long>(frame->generation),
                kind, mask_kind_names[kind],
                profile_bundle_mask_kind_count[kind],
                to_ms(profile_bundle_mask_kind_ns[kind]));
        }
        std::fflush(stderr);
    }

    const auto straight_band_clear_color = [](const progpu_native_color& premul) noexcept {
        if (premul.a <= 0.0F) {
            return progpu_native_color{0.0F, 0.0F, 0.0F, 0.0F};
        }
        if (premul.a >= 1.0F) {
            return progpu_native_color{premul.r, premul.g, premul.b, 1.0F};
        }
        const float inv = 1.0F / premul.a;
        return progpu_native_color{premul.r * inv, premul.g * inv, premul.b * inv, premul.a};
    };
    WGPURenderPassEncoder pass = nullptr;
    std::uint32_t executed_draw_calls = 0U;
    std::uint32_t semantic_layer_content_pass_count = 0U;
    if ((semantic_draw_count != 0U || band_needs_clear) &&
        !semantic_has_materialized_layers && !semantic_has_target_clears) {
        bool color_initialized = semantic_preserve_target_active || band_cull_active;
        bool depth_initialized = false;
        bool active_pass_uses_depth = false;
        // What the open pass was last given by the spans replayed into it.
        progpu::native::span_commands::replay_state direct_state{};
        const auto finish_pass = [&]() noexcept {
            if (pass != nullptr) {
                wgpuRenderPassEncoderEnd(pass);
                wgpuRenderPassEncoderRelease(pass);
                pass = nullptr;
            }
        };
        const auto begin_pass = [&](bool uses_depth) {
            WGPURenderPassColorAttachment color_attachment{};
            progpu::native::webgpu::initialize_color_attachment(
                color_attachment);
            color_attachment.view = reinterpret_cast<WGPUTextureView>(
                frame->target_view);
            color_attachment.loadOp = color_initialized
                ? WGPULoadOp_Load
                : WGPULoadOp_Clear;
            color_attachment.storeOp = WGPUStoreOp_Store;
            color_attachment.clearValue = WGPUColor{
                frame->clear_color.r,
                frame->clear_color.g,
                frame->clear_color.b,
                frame->clear_color.a};
            WGPURenderPassDescriptor pass_descriptor{};
            pass_descriptor.label = progpu::native::webgpu::string_view(
                uses_depth
                    ? "ProGPU retained semantic 3D bundle replay pass"
                    : "ProGPU retained semantic 2D bundle replay pass");
            pass_descriptor.colorAttachmentCount = 1U;
            pass_descriptor.colorAttachments = &color_attachment;
            WGPURenderPassDepthStencilAttachment depth_attachment{};
            if (uses_depth) {
                depth_attachment.view =
                    engine->semantic_root_slot.depth_view;
                depth_attachment.depthLoadOp = depth_initialized
                    ? WGPULoadOp_Load
                    : WGPULoadOp_Clear;
                depth_attachment.depthStoreOp = WGPUStoreOp_Store;
                depth_attachment.depthClearValue = 1.0F;
                depth_attachment.stencilLoadOp = WGPULoadOp_Undefined;
                depth_attachment.stencilStoreOp = WGPUStoreOp_Undefined;
                pass_descriptor.depthStencilAttachment = &depth_attachment;
            }
            pass = wgpuCommandEncoderBeginRenderPass(
                engine->semantic_encoder,
                &pass_descriptor);
            if (pass != nullptr) {
                if (uniforms.pad0 == -1.0F) {
                    wgpuRenderPassEncoderSetViewport(pass, 0.0F, 0.0F,
                        static_cast<float>(frame->width),
                        static_cast<float>(frame->height), 0.0F, 1.0F);
                }
                color_initialized = true;
                depth_initialized = depth_initialized || uses_depth;
                active_pass_uses_depth = uses_depth;
                direct_state.reset();
            }
            return pass != nullptr;
        };
        const bool initial_uses_depth =
            !compiled.render_bundle_spans.empty() &&
            compiled.render_bundle_spans.front().uses_depth;
        if (!begin_pass(initial_uses_depth)) {
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic bundle replay pass could not be created.");
        }
        if (band_needs_clear) {
            const auto clear_status = encode_target_clear_in_pass(
                *engine, pass, frame->width, frame->height,
                band_damage, straight_band_clear_color(frame->clear_color),
                false, uniform_upload_bytes);
            if (clear_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                finish_pass();
                discard_encoder();
                return clear_status;
            }
            ++executed_draw_calls;
            direct_state.reset();
        }
        bool has_pass_scissor = false;
        semantic_scissor pass_scissor_state{};
        for (const auto& span : compiled.render_bundle_spans) {
            if (span.uses_depth != active_pass_uses_depth) {
                finish_pass();
                if (!begin_pass(span.uses_depth)) {
                    discard_encoder();
                    return engine->fail(
                        PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                        "A compatible semantic bundle replay pass could not be created.");
                }
                has_pass_scissor = false;
            }
            const semantic_scissor next_scissor{
                span.clip_x, span.clip_y, span.clip_width, span.clip_height, true};
            if (!has_pass_scissor || !(next_scissor == pass_scissor_state)) {
                wgpuRenderPassEncoderSetScissorRect(
                    pass,
                    span.clip_x,
                    span.clip_y,
                    span.clip_width,
                    span.clip_height);
                pass_scissor_state = next_scissor;
                has_pass_scissor = true;
            }
            if (span.bundle != nullptr) {
                wgpuRenderPassEncoderExecuteBundles(
                    pass, 1U, &span.bundle);
                // Executing a bundle leaves the pass without a pipeline,
                // bind groups or buffers.
                direct_state.reset();
            } else if (!replay_semantic_span_commands(
                    pass,
                    compiled.span_commands.data() +
                        span.command_offset,
                    span.command_count,
                    direct_state)) {
                finish_pass();
                discard_encoder();
                return engine->fail(
                    PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                    "The commands of a semantic clip span could not be replayed.");
            }
            executed_draw_calls += span.draw_call_count;
        }
        finish_pass();
    } else if (semantic_has_materialized_layers || semantic_has_target_clears) {
        std::uint32_t active_target_layer =
            PROGPU_NATIVE_SCENE_NO_INDEX;
        bool active_pass_uses_depth = false;
        bool root_depth_initialized = false;
        // Retained caches occupy the second slot range, after transient
        // layers. Depth initialization follows the actual attachment slot,
        // including those cache slots, and is reset for each cold content pass.
        std::array<bool, semantic::layer_slot_count>
            layer_depth_initialized{};
        std::array<bool, semantic::layer_slot_count>
            layer_opaque_replay{};
        std::uint32_t skipped_cached_depth = 0U;
        std::array<bool, semantic::layer_slot_count>
            cached_layer_replay{};
        const auto output_cache_key = [&engine, frame, &presentation](
            const semantic_render_bundle_span& operation,
            const semantic_layer_slot& slot) noexcept {
            const bool effect_output = operation.effect_count != 0U;
            if (operation.cache_content) {
                return progpu::native::effects::semantic_output_cache_key{
                    operation.cache_content_revision,
                    operation.cache_identity,
                    effect_output
                        ? slot.effect_generation
                        : slot.generation,
                    effect_output ? slot.effect_width : slot.width,
                    effect_output ? slot.effect_height : slot.height};
            }
            return progpu::native::effects::semantic_output_cache_key{
                semantic::presentation_content_hash(engine->semantic_scene_hash, *frame, presentation),
                operation.effect_cache_operation_id != 0U
                    ? operation.effect_cache_operation_id
                    : operation.operation_id,
                slot.effect_generation,
                slot.effect_width,
                slot.effect_height};
        };
        const auto finish_pass = [&]() noexcept {
            if (pass != nullptr) {
                wgpuRenderPassEncoderEnd(pass);
                wgpuRenderPassEncoderRelease(pass);
                pass = nullptr;
            }
        };
        const auto target_view = [&](std::uint32_t target_layer) {
            if (target_layer == PROGPU_NATIVE_SCENE_NO_INDEX) {
                return engine->semantic_destination_sampling_active
                    ? engine->semantic_root_slot.view
                    : reinterpret_cast<WGPUTextureView>(
                        frame->target_view);
            }
            return target_layer < engine->semantic_layer_slots.size()
                ? engine->semantic_layer_slots[target_layer].view
                : nullptr;
        };
        const auto target_depth_view = [&](std::uint32_t target_layer) {
            if (semantic_3d_draw_count == 0U) {
                return static_cast<WGPUTextureView>(nullptr);
            }
            if (target_layer == PROGPU_NATIVE_SCENE_NO_INDEX) {
                return engine->semantic_root_slot.depth_view;
            }
            return target_layer < engine->semantic_layer_slots.size()
                ? engine->semantic_layer_slots[target_layer].depth_view
                : nullptr;
        };
        const auto begin_pass = [&](
            std::uint32_t target_layer,
            WGPULoadOp load_op,
            bool uses_depth) {
            WGPUTextureView view = target_view(target_layer);
            if (view == nullptr) {
                return false;
            }
            WGPURenderPassColorAttachment color_attachment{};
            progpu::native::webgpu::initialize_color_attachment(
                color_attachment);
            color_attachment.view = view;
            color_attachment.loadOp = load_op;
            color_attachment.storeOp = WGPUStoreOp_Store;
            color_attachment.clearValue = target_layer ==
                    PROGPU_NATIVE_SCENE_NO_INDEX
                ? WGPUColor{
                    frame->clear_color.r,
                    frame->clear_color.g,
                    frame->clear_color.b,
                    frame->clear_color.a}
                : WGPUColor{0.0, 0.0, 0.0, layer_opaque_replay[target_layer] ? 1.0 : 0.0};
            WGPURenderPassDescriptor pass_descriptor{};
            pass_descriptor.label = progpu::native::webgpu::string_view(
                "ProGPU retained semantic isolated-layer replay pass");
            pass_descriptor.colorAttachmentCount = 1U;
            pass_descriptor.colorAttachments = &color_attachment;
            WGPURenderPassDepthStencilAttachment depth_attachment{};
            bool* depth_initialized = nullptr;
            if (uses_depth) {
                depth_attachment.view = target_depth_view(target_layer);
                if (depth_attachment.view == nullptr) {
                    return false;
                }
                depth_initialized = target_layer ==
                        PROGPU_NATIVE_SCENE_NO_INDEX
                    ? &root_depth_initialized
                    : &layer_depth_initialized[target_layer];
                depth_attachment.depthLoadOp = *depth_initialized
                    ? WGPULoadOp_Load
                    : WGPULoadOp_Clear;
                depth_attachment.depthStoreOp = WGPUStoreOp_Store;
                depth_attachment.depthClearValue = 1.0F;
                depth_attachment.stencilLoadOp = WGPULoadOp_Undefined;
                depth_attachment.stencilStoreOp = WGPUStoreOp_Undefined;
                pass_descriptor.depthStencilAttachment = &depth_attachment;
            }
            pass = wgpuCommandEncoderBeginRenderPass(
                engine->semantic_encoder,
                &pass_descriptor);
            if (pass != nullptr &&
                target_layer == PROGPU_NATIVE_SCENE_NO_INDEX &&
                uniforms.pad0 == -1.0F) {
                wgpuRenderPassEncoderSetViewport(pass, 0.0F, 0.0F,
                    static_cast<float>(frame->width),
                    static_cast<float>(frame->height), 0.0F, 1.0F);
            }
            active_target_layer = target_layer;
            active_pass_uses_depth = uses_depth;
            if (pass != nullptr && depth_initialized != nullptr) {
                *depth_initialized = true;
            }
            return pass != nullptr;
        };
        const auto fail_replay = [&](const char* message) {
            finish_pass();
            discard_encoder();
            return engine->fail(
                PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                message);
        };

        // The pages of the groups, deepest first: a group's composite samples the page below it.
        for (std::uint32_t page = group_plan.page_count; page-- != 0U;) {
            const std::uint32_t page_slot = semantic::group_page_slot_base + page;
            if (!begin_pass(page_slot, WGPULoadOp_Clear, false)) {
                return fail_replay("A semantic group page pass could not be created.");
            }
            ++semantic_layer_content_pass_count;
            std::array<semantic_scissor, PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS> open_groups{};
            std::uint32_t open_group_count = 0U;
            progpu::native::span_commands::replay_state page_state{};
            bool page_state_continues = false;
            bool page_has_scissor = false;
            semantic_scissor page_scissor_state{};
            for (const auto& operation : compiled.render_bundle_spans) {
                if (operation.kind == semantic_replay_kind::push_layer) {
                    if (operation.group_page) {
                        open_groups[open_group_count++] = {
                            operation.group_x, operation.group_y,
                            operation.group_width, operation.group_height, true};
                    }
                    continue;
                }
                if (operation.kind == semantic_replay_kind::pop_layer) {
                    if (operation.group_page) {
                        --open_group_count;
                        if (operation.target_layer == page_slot) {
                            page_state_continues = false;
                            page_has_scissor = false;
                            if (!encode_semantic_layer_composite(*engine, pass, operation)) {
                                return fail_replay("A semantic group could not be composited on its page.");
                            }
                            executed_draw_calls += operation.composite_drawable ? 1U : 0U;
                        }
                    }
                    continue;
                }
                if (operation.kind != semantic_replay_kind::bundle || operation.target_layer != page_slot) {
                    continue;
                }
                const auto clip = open_group_count != 0U
                    ? intersect_semantic_scissors(
                        {operation.clip_x, operation.clip_y, operation.clip_width, operation.clip_height, true},
                        open_groups[open_group_count - 1U])
                    : semantic_scissor{operation.clip_x, operation.clip_y, operation.clip_width, operation.clip_height, true};
                if (!clip.drawable || clip.width == 0U || clip.height == 0U) {
                    continue;
                }
                if (!page_has_scissor || !(clip == page_scissor_state)) {
                    wgpuRenderPassEncoderSetScissorRect(pass, clip.x, clip.y, clip.width, clip.height);
                    page_scissor_state = clip;
                    page_has_scissor = true;
                }
                if (operation.bundle != nullptr) {
                    wgpuRenderPassEncoderExecuteBundles(pass, 1U, &operation.bundle);
                    page_state_continues = false;
                } else {
                    if (!page_state_continues) {
                        page_state.reset();
                    }
                    if (!replay_semantic_span_commands(
                            pass,
                            compiled.span_commands.data() + operation.command_offset,
                            operation.command_count,
                            page_state)) {
                        return fail_replay("The commands of a semantic group span could not be replayed.");
                    }
                    page_state_continues = true;
                }
                executed_draw_calls += operation.draw_call_count;
            }
            finish_pass();
        }
        if (engine->semantic_destination_sampling_active &&
            semantic_preserve_target_active) {
            if (!encode_semantic_root_preserve_seed(
                    *engine,
                    engine->semantic_encoder,
                    reinterpret_cast<WGPUTextureView>(frame->target_view),
                    engine->semantic_root_copy_vertex)) {
                return fail_replay(
                    "The semantic destination-aware root preserve seed could not be encoded.");
            }
            ++executed_draw_calls;
        }
        if (!begin_pass(
                PROGPU_NATIVE_SCENE_NO_INDEX,
                (semantic_preserve_target_active || band_cull_active)
                    ? WGPULoadOp_Load
                    : WGPULoadOp_Clear,
                false)) {
            return fail_replay(
                "The semantic isolated-layer root pass could not be created.");
        }
        if (band_needs_clear) {
            const auto clear_status = encode_target_clear_in_pass(
                *engine, pass, frame->width, frame->height,
                band_damage, straight_band_clear_color(frame->clear_color),
                false, uniform_upload_bytes);
            if (clear_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                finish_pass();
                discard_encoder();
                return clear_status;
            }
            ++executed_draw_calls;
        }
        progpu::native::span_commands::replay_state direct_state{};
        bool last_was_direct = false;
        bool main_has_scissor = false;
        semantic_scissor main_scissor_state{};
        for (const auto& operation :
             compiled.render_bundle_spans) {
            const bool previous_was_direct = last_was_direct;
            last_was_direct = false;
            // What is drawn on a page is done: only the composite of a group into a
            // target that is not a page is left (and inlined group composites were
            // already recorded directly inside the parent target's unified span).
            if ((operation.kind == semantic_replay_kind::push_layer && operation.group_page) ||
                (operation.kind == semantic_replay_kind::pop_layer && operation.inlined_composite) ||
                (operation.target_layer != PROGPU_NATIVE_SCENE_NO_INDEX &&
                    operation.target_layer >= semantic::group_page_slot_base &&
                    operation.kind != semantic_replay_kind::push_layer)) {
                last_was_direct = previous_was_direct;
                continue;
            }
            if (skipped_cached_depth != 0U) {
                if (operation.kind == semantic_replay_kind::push_layer) {
                    ++skipped_cached_depth;
                    continue;
                }
                if (operation.kind != semantic_replay_kind::pop_layer) {
                    continue;
                }
                --skipped_cached_depth;
                if (skipped_cached_depth != 0U) {
                    continue;
                }
            }
            if (operation.kind == semantic_replay_kind::push_layer) {
                if (operation.final_sample_shader) {
                    // V5's complete input is a separate owned picture. Its
                    // validated empty wrapper has no content pass to clear.
                    continue;
                }
                if (band_cull_active && !operation.composite_drawable) {
                    skipped_cached_depth = 1U;
                    continue;
                }
                if (operation.can_skip_content_on_effect_cache &&
                    operation.source_layer <
                        engine->semantic_layer_slots.size()) {
                    const auto& slot = engine->semantic_layer_slots[
                        operation.source_layer];
                    const auto cache_key = output_cache_key(
                        operation,
                        slot);
                    if (progpu::native::effects::semantic_output_cache_hit(
                            semantic_effect_working_caches[
                                operation.source_layer],
                            cache_key)) {
                        cached_layer_replay[operation.source_layer] = true;
                        ++semantic_effect_cache_hit_count;
                        skipped_cached_depth = 1U;
                        continue;
                    }
                }
                finish_pass();
                if (operation.target_layer <
                    layer_depth_initialized.size()) {
                    layer_depth_initialized[operation.target_layer] = false;
                    layer_opaque_replay[operation.target_layer] = operation.ignore_alpha;
                }
                if (operation.backdrop) {
                    if (operation.effect_count != 0U) {
                        ++semantic_effect_operation_count;
                    }
                    if (!encode_semantic_backdrop_capture(
                            *engine,
                            engine->semantic_encoder,
                            operation,
                            semantic_layer_effect_pass_count)) {
                        return fail_replay(
                            "A semantic backdrop capture could not be encoded.");
                    }
                    executed_draw_calls +=
                        operation.effect_count == 0U && !operation.ignore_alpha ? 0U : 1U;
                }
                if (!begin_pass(
                        operation.target_layer,
                        operation.backdrop
                            ? WGPULoadOp_Load
                            : WGPULoadOp_Clear,
                        false)) {
                    return fail_replay(
                        "A semantic isolated-layer content pass could not be created.");
                }
                ++semantic_layer_content_pass_count;
                continue;
            }
            if (operation.kind == semantic_replay_kind::pop_layer) {
                if (operation.final_sample_shader) {
                    // Evaluate bytecode on the actual current parent target,
                    // using its original target-dependent projection. No
                    // evaluated texture is cached or filtered for placement.
                    if (!operation.composite_drawable) continue;
                    if (!operation.shader_effect)
                        return fail_replay("A visible final-device WPF shader binding is absent.");
                    ++semantic_effect_operation_count;
                    finish_pass();
                    if (!begin_pass(operation.target_layer, WGPULoadOp_Load, false) ||
                        !encode_semantic_sample_shader_draw(pass, *operation.shader_effect, operation.mask_bind_group))
                        return fail_replay("A final-device WPF shader draw could not be encoded.");
                    ++semantic_layer_effect_pass_count;
                    ++executed_draw_calls;
                    // Other retained pipelines project into the actual pooled
                    // allocation, which may exceed the current logical extent.
                    const auto restore_width = operation.target_layer == PROGPU_NATIVE_SCENE_NO_INDEX
                        ? frame->width : engine->semantic_layer_slots[operation.target_layer].width;
                    const auto restore_height = operation.target_layer == PROGPU_NATIVE_SCENE_NO_INDEX
                        ? frame->height : engine->semantic_layer_slots[operation.target_layer].height;
                    wgpuRenderPassEncoderSetViewport(pass, 0.0F, 0.0F, static_cast<float>(restore_width),
                        static_cast<float>(restore_height), 0.0F, 1.0F);
                    // Reset dynamic clip as well; the next ordinary retained
                    // operation supplies its own qualified scissor.
                    wgpuRenderPassEncoderSetScissorRect(pass, 0U, 0U, restore_width, restore_height);
                    continue;
                }
                const bool content_cached =
                    operation.source_layer < cached_layer_replay.size() &&
                    cached_layer_replay[operation.source_layer];
                if (operation.source_layer < cached_layer_replay.size()) {
                    cached_layer_replay[operation.source_layer] = false;
                }
                const bool advanced_blend =
                    is_advanced_group_blend(operation.blend_mode) ||
                    operation.replace_axis_clip_background || operation.axis_clip_composite;
                if (operation.group_page) {
                    // Its content is on a page: it is one more draw of the parent's pass.
                    if (pass != nullptr &&
                        (active_target_layer != operation.target_layer || active_pass_uses_depth)) {
                        finish_pass();
                    }
                } else if (!content_cached || advanced_blend ||
                    active_pass_uses_depth) {
                    finish_pass();
                }
                bool effect_ready = true;
                if (operation.effect_count != 0U) {
                    ++semantic_effect_operation_count;
                    if (operation.source_layer >=
                            engine->semantic_layer_slots.size()) {
                        return fail_replay(
                            "A semantic effect layer index is invalid.");
                    }
                    const auto& slot = engine->semantic_layer_slots[
                        operation.source_layer];
                    const auto cache_key = output_cache_key(
                        operation,
                        slot);
                    if (content_cached) {
                        // Push-layer cache lookup already proved that the
                        // immutable effect output belongs to this exact scene,
                        // operation, texture generation, and extent.
                    } else if (progpu::native::effects::semantic_output_cache_hit(
                            semantic_effect_working_caches[
                                operation.source_layer],
                            cache_key)) {
                        ++semantic_effect_cache_hit_count;
                    } else {
                        effect_ready = encode_semantic_effect_chain(
                            *engine,
                            engine->semantic_encoder,
                            operation,
                            semantic_layer_effect_pass_count);
                        if (effect_ready) {
                            progpu::native::effects::
                                commit_semantic_output_cache(
                                    semantic_effect_working_caches[
                                        operation.source_layer],
                                    cache_key);
                            semantic_effect_cache_updates[
                                operation.source_layer] = true;
                        }
                    }
                } else if (operation.cache_content && !content_cached) {
                    if (operation.source_layer >=
                            engine->semantic_layer_slots.size()) {
                        return fail_replay(
                            "A semantic retained cache layer index is invalid.");
                    }
                    const auto& slot = engine->semantic_layer_slots[
                        operation.source_layer];
                    progpu::native::effects::commit_semantic_output_cache(
                        semantic_effect_working_caches[
                            operation.source_layer],
                        output_cache_key(operation, slot));
                    semantic_effect_cache_updates[
                        operation.source_layer] = true;
                }
                const bool composite_ready = effect_ready &&
                    (advanced_blend
                        ? ([&]() {
                            WGPUBindGroup parent_uniform_group =
                                operation.target_layer ==
                                    PROGPU_NATIVE_SCENE_NO_INDEX
                                    ? engine->semantic_root_slot
                                        .image_uniform_bind_group
                                    : engine->semantic_layer_slots[
                                        operation.target_layer]
                                        .image_uniform_bind_group;
                            return encode_semantic_advanced_blend(
                                    *engine,
                                    engine->semantic_encoder,
                                    target_view(operation.target_layer),
                                    parent_uniform_group,
                                    operation) &&
                                begin_pass(
                                    operation.target_layer,
                                    WGPULoadOp_Load,
                                    false);
                        })()
                        : (((pass != nullptr) || begin_pass(
                                  operation.target_layer,
                                  WGPULoadOp_Load,
                                  false)) &&
                            encode_semantic_layer_composite(
                                *engine,
                                pass,
                                operation)));
                if (!composite_ready) {
                    return fail_replay(
                        "A semantic isolated-layer composite pass could not be encoded.");
                }
                executed_draw_calls += operation.composite_drawable
                    ? (advanced_blend ? 3U : 1U)
                    : 0U;
                continue;
            }
            if (operation.kind == semantic_replay_kind::clear_target) {
                const bool root_target = operation.target_layer == PROGPU_NATIVE_SCENE_NO_INDEX;
                if ((!root_target && operation.target_layer >= engine->semantic_layer_slots.size()) ||
                    operation.target_width != (root_target ? frame->width : engine->semantic_layer_slots[operation.target_layer].width) ||
                    operation.target_height != (root_target ? frame->height : engine->semantic_layer_slots[operation.target_layer].height) ||
                    operation.target_ignores_alpha != (!root_target && layer_opaque_replay[operation.target_layer])) {
                    finish_pass();
                    return fail_replay("A target Clear lost its actual attachment identity.");
                }
                // The open pass of the Clear's attachment draws it in place:
                // the pass is not ended, so many clears do not each load and
                // store the whole attachment.
                if (pass != nullptr &&
                    active_target_layer == operation.target_layer &&
                    !active_pass_uses_depth) {
                    const auto clear_status = encode_target_clear_in_pass(*engine, pass,
                        operation.target_width, operation.target_height,
                        {operation.clip_x, operation.clip_y, operation.clip_width, operation.clip_height, true},
                        operation.clear_color, operation.target_ignores_alpha, uniform_upload_bytes);
                    if (clear_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                        finish_pass();
                        discard_encoder();
                        return clear_status;
                    }
                    ++executed_draw_calls;
                    continue;
                }
                finish_pass();
                const auto clear_status = encode_target_clear(*engine, target_view(operation.target_layer),
                    operation.target_width, operation.target_height,
                    {operation.clip_x, operation.clip_y, operation.clip_width, operation.clip_height, true},
                    operation.clear_color, operation.target_ignores_alpha);
                if (clear_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                    discard_encoder();
                    return clear_status;
                }
                ++executed_draw_calls;
                uniform_upload_bytes += sizeof(progpu_native_color);
                if (!begin_pass(operation.target_layer, WGPULoadOp_Load, false))
                    return fail_replay("The target Clear continuation pass could not be created.");
                continue;
            }
            if (operation.kind == semantic_replay_kind::rgb_glyphs) {
                finish_pass();
                if (operation.rgb_glyphs == nullptr ||
                    operation.target_layer >= engine->semantic_layer_slots.size() ||
                    !layer_opaque_replay[operation.target_layer] ||
                    engine->semantic_layer_slots[operation.target_layer].width != operation.target_width ||
                    engine->semantic_layer_slots[operation.target_layer].height != operation.target_height)
                    return fail_replay("An RGB glyph replay packet lost its actual opaque target.");
                const auto& packet = *operation.rgb_glyphs;
                rgb_glyph_metrics rgb_metrics{};
                const auto& rgb_target = engine->semantic_layer_slots[operation.target_layer];
                const auto rgb_status = encode_linear_rgb_glyphs(*engine, rgb_target.texture, rgb_target.view,
                    operation.target_width, operation.target_height, true, packet.policy,
                    {operation.clip_x, operation.clip_y, operation.clip_width, operation.clip_height},
                    operation.mask_bind_group, operation.mask_chain_bind_group,
                    packet.tiles, packet.segments, rgb_metrics);
                if (rgb_status != PROGPU_NATIVE_STATUS_SUCCESS) {
                    discard_encoder();
                    return rgb_status;
                }
                executed_draw_calls += rgb_metrics.draw_calls;
                vertex_upload_bytes += rgb_metrics.vertex_upload_bytes;
                uniform_upload_bytes += rgb_metrics.uniform_upload_bytes;
                if (!begin_pass(operation.target_layer, WGPULoadOp_Load, false))
                    return fail_replay("The RGB glyph source-order continuation pass could not be created.");
                continue;
            }
            bool direct_state_continues = previous_was_direct;
            if (operation.target_layer != active_target_layer ||
                operation.uses_depth != active_pass_uses_depth) {
                finish_pass();
                if (!begin_pass(
                        operation.target_layer,
                        WGPULoadOp_Load,
                        operation.uses_depth)) {
                    return fail_replay(
                        "A semantic isolated-layer continuation pass could not be created.");
                }
                direct_state_continues = false;
            }
            if (!direct_state_continues) {
                main_has_scissor = false;
            }
            const semantic_scissor next_main_scissor{
                operation.clip_x, operation.clip_y, operation.clip_width, operation.clip_height, true};
            if (!main_has_scissor || !(next_main_scissor == main_scissor_state)) {
                wgpuRenderPassEncoderSetScissorRect(
                    pass,
                    operation.clip_x,
                    operation.clip_y,
                    operation.clip_width,
                    operation.clip_height);
                main_scissor_state = next_main_scissor;
                main_has_scissor = true;
            }
            if (operation.bundle != nullptr) {
                wgpuRenderPassEncoderExecuteBundles(
                    pass,
                    1U,
                    &operation.bundle);
            } else {
                // The state of the pass is known only while nothing but
                // directly replayed spans drew into it.
                if (!direct_state_continues) {
                    direct_state.reset();
                }
                if (!replay_semantic_span_commands(
                        pass,
                        compiled.span_commands.data() +
                            operation.command_offset,
                        operation.command_count,
                        direct_state)) {
                    return fail_replay(
                        "The commands of a semantic clip span could not be replayed.");
                }
                last_was_direct = true;
            }
            executed_draw_calls += operation.draw_call_count;
        }
        finish_pass();
        if (engine->semantic_destination_sampling_active &&
            !encode_semantic_root_copy(
                *engine,
                engine->semantic_encoder,
                reinterpret_cast<WGPUTextureView>(frame->target_view),
                engine->semantic_root_copy_vertex)) {
            return fail_replay(
                "The semantic destination-aware root copy could not be encoded.");
        }
        executed_draw_calls +=
            engine->semantic_destination_sampling_active ? 1U : 0U;
    }

    draw_calls = executed_draw_calls;

    if (capture_cpu_stages) {
        cpu_encode_end = cpu_clock::now();
        engine->upload_counters.counting_in_encode_nanoseconds +=
            engine->upload_counters.counting_nanoseconds - counting_before_encode;
    }
    if (trace_encode_checkpoints) {
        trace_encode_checkpoint(
            "replay", cpu_bundle_end, cpu_encode_end,
            header.command_count, semantic_render_bundle_hit,
            compiled.render_bundle_spans.size());
    }
    if (present_copy_source != nullptr && present_copy_destination != nullptr &&
        engine->semantic_encoder != nullptr &&
        frame->width > 0U && frame->height > 0U) {
        progpu::native::webgpu::image_copy_texture src_info{};
        src_info.texture = present_copy_source;
        src_info.mipLevel = 0U;
        src_info.origin = {0U, 0U, 0U};
        src_info.aspect = WGPUTextureAspect_All;
        progpu::native::webgpu::image_copy_texture dst_info{};
        dst_info.texture = present_copy_destination;
        dst_info.mipLevel = 0U;
        dst_info.origin = {0U, 0U, 0U};
        dst_info.aspect = WGPUTextureAspect_All;
        const WGPUExtent3D copy_extent{frame->width, frame->height, 1U};
        wgpuCommandEncoderCopyTextureToTexture(
            engine->semantic_encoder, &src_info, &dst_info, &copy_extent);
        present_copy_source = nullptr;
        present_copy_destination = nullptr;
    }
    const auto flush_status = flush_encoder();
    if (flush_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        engine->semantic_load_target = false;
        return flush_status;
    }
    if (capture_cpu_stages) cpu_flush_end = cpu_clock::now();
    if (trace_encode_checkpoints) {
        trace_encode_checkpoint(
            "flush", cpu_encode_end, cpu_flush_end,
            header.command_count, semantic_render_bundle_hit,
            compiled.render_bundle_spans.size());
    }
    for (std::size_t index = 0U;
         index < semantic_effect_cache_updates.size();
         ++index) {
        if (semantic_effect_cache_updates[index]) {
            engine->semantic_layer_slots[index].effect_output_cache =
                semantic_effect_working_caches[index];
        }
    }

    if (semantic_draw_count == 0U &&
        !semantic_has_materialized_layers &&
        !semantic_preserve_target_active &&
        !band_cull_active) {
        progpu_native_analytic_frame clear{};
        clear.struct_size = sizeof(clear);
        clear.width = frame->width;
        clear.height = frame->height;
        clear.dpi_scale = frame->dpi_scale;
        clear.target_view = frame->target_view;
        clear.clear_color = frame->clear_color;
        progpu_native_analytic_frame_metrics clear_metrics{};
        clear_metrics.struct_size = sizeof(clear_metrics);
        const auto status = progpu_native_engine_render_analytic(
            engine, &clear, &clear_metrics);
        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return status;
        }
        uniform_upload_bytes += clear_metrics.uniform_upload_bytes;
    }
    if (present_copy_source != nullptr && present_copy_destination != nullptr &&
        frame->width > 0U && frame->height > 0U) {
        WGPUCommandEncoderDescriptor enc_desc{};
        enc_desc.label = progpu::native::webgpu::string_view("ProGPU present copy");
        WGPUCommandEncoder copy_enc = wgpuDeviceCreateCommandEncoder(engine->device, &enc_desc);
        if (copy_enc != nullptr) {
            progpu::native::webgpu::image_copy_texture src_info{};
            src_info.texture = present_copy_source;
            src_info.aspect = WGPUTextureAspect_All;
            progpu::native::webgpu::image_copy_texture dst_info{};
            dst_info.texture = present_copy_destination;
            dst_info.aspect = WGPUTextureAspect_All;
            const WGPUExtent3D copy_extent{frame->width, frame->height, 1U};
            wgpuCommandEncoderCopyTextureToTexture(copy_enc, &src_info, &dst_info, &copy_extent);
            WGPUCommandBufferDescriptor cb_desc{};
            WGPUCommandBuffer cb = wgpuCommandEncoderFinish(copy_enc, &cb_desc);
            if (cb != nullptr) {
                progpu::native::webgpu::submit(engine->queue, 1U, &cb);
                wgpuCommandBufferRelease(cb);
            }
            wgpuCommandEncoderRelease(copy_enc);
        }
    }

    // A successful layer-free frame must not report the previous scene's
    // offscreen passes or cache hits when the same engine is reused.
    engine->last_layer_metrics = {};
    engine->last_layer_metrics.struct_size = sizeof(progpu_native_layer_metrics);
    if (semantic_has_materialized_layers || semantic_has_state_masks) {
        std::uint32_t texture_generation = 0U;
        std::uint32_t effect_texture_generation = 0U;
        for (std::uint32_t index = 0U;
             index < layer_budget.peak_materialized_depth;
             ++index) {
            texture_generation = std::max(
                texture_generation,
                engine->semantic_layer_slots[index].generation);
            effect_texture_generation = std::max(
                effect_texture_generation,
                engine->semantic_layer_slots[index].effect_generation);
        }
        for (std::uint32_t index = 0U;
             index < cache_budget.count;
             ++index) {
            const auto& slot = engine->semantic_layer_slots[
                cache_budget.slots[index]];
            texture_generation = std::max(
                texture_generation,
                slot.generation);
            effect_texture_generation = std::max(
                effect_texture_generation,
                slot.effect_generation);
        }
        engine->last_layer_metrics.texture_width =
            std::max(
                layer_budget.maximum_width(),
                cache_budget.maximum_width());
        engine->last_layer_metrics.texture_height =
            std::max(
                layer_budget.maximum_height(),
                cache_budget.maximum_height());
        engine->last_layer_metrics.texture_generation = texture_generation;
        engine->last_layer_metrics.allocation_count =
            engine->semantic_layer_allocation_count;
        engine->last_layer_metrics.content_pass_count =
            semantic_layer_content_pass_count;
        engine->last_layer_metrics.composite_pass_count =
            semantic_materialized_layer_count;
        engine->last_layer_metrics.cache_hit =
            semantic_render_bundle_hit ? 1U : 0U;
        engine->last_layer_metrics.texture_bytes =
            layer_budget.pooled_bytes() +
            group_page_bytes +
            cache_budget.pooled_bytes() +
            semantic_destination_texture_bytes;
        engine->last_layer_metrics.vertex_upload_bytes =
            semantic_layer_vertex_upload_bytes;
        engine->last_layer_metrics.uniform_upload_bytes =
            semantic_layer_uniform_upload_bytes;
        engine->last_layer_metrics.mask_kind = semantic_layer_mask_kind;
        engine->last_layer_metrics.mask_bind_group_generation =
            engine->layer_mask_bind_group_generation;
        engine->last_layer_metrics.mask_uniform_upload_bytes =
            semantic_layer_mask_uniform_upload_bytes;
        engine->last_layer_metrics.effect_kind =
            semantic_shader_effect_count != 0U
                ? PROGPU_NATIVE_GROUP_EFFECT_WPF_SHADER
                : semantic_has_layer_effects
                ? semantic_has_drop_shadows
                    ? PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW
                    : PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR
                : PROGPU_NATIVE_GROUP_EFFECT_NONE;
        engine->last_layer_metrics.effect_revision =
            semantic_has_layer_effects
                ? semantic_effect_chain_revision
                : 0U;
        engine->last_layer_metrics.effect_pass_count =
            semantic_layer_effect_pass_count;
        engine->last_layer_metrics.effect_texture_generation =
            semantic_has_layer_effects ? effect_texture_generation : 0U;
        engine->last_layer_metrics.effect_allocation_count =
            semantic_has_layer_effects
                ? engine->semantic_effect_allocation_count
                : 0U;
        engine->last_layer_metrics.effect_cache_hit =
            semantic_effect_operation_count != 0U &&
                semantic_effect_cache_hit_count ==
                    semantic_effect_operation_count
            ? 1U
            : 0U;
        engine->last_layer_metrics.effect_texture_bytes =
            pooled_effect_bytes + pooled_cache_effect_bytes;
        engine->last_layer_metrics.effect_uniform_upload_bytes =
            semantic_layer_effect_uniform_upload_bytes;
        engine->last_layer_metrics.effect_count =
            semantic_effect_node_count;
        engine->last_layer_metrics.effect_chain_revision =
            semantic_has_layer_effects
                ? semantic_effect_chain_revision
                : 0U;
        engine->last_layer_metrics.blend_mode =
            PROGPU_NATIVE_BLEND_SRC_OVER;
    }

    // Retire completed raster batches and trim idle staging buffers on every frame
    // even when no new path rasters are emitted (e.g. after chart entrance animations end).
    if (!engine->semantic_compile_only) {
        engine->poll_raster_retirement();
    }
    engine->last_error.clear();
    if (metrics != nullptr &&
        metrics->struct_size >= legacy_metrics_size) {
        metrics->command_count = header.command_count;
        metrics->draw_call_count = draw_calls;
        metrics->family_switch_count = family_switches;
        metrics->submission_count =
            engine->submission_count - submission_start;
        metrics->vertex_upload_bytes = vertex_upload_bytes;
        metrics->index_upload_bytes = index_upload_bytes;
        metrics->texture_upload_bytes = texture_upload_bytes;
        metrics->uniform_upload_bytes = uniform_upload_bytes;
        metrics->coverage_staging_bytes = coverage_staging_bytes;
        metrics->payload_hash = payload_hash;
        if (metrics->struct_size >= offsetof(
                progpu_native_scene_frame_metrics,
                brush_upload_bytes) + sizeof(std::uint64_t)) {
            metrics->brush_upload_bytes =
                semantic_brush_upload_bytes;
        }
        if (metrics->struct_size >= offsetof(
                progpu_native_scene_frame_metrics,
                gradient_stop_upload_bytes) + sizeof(std::uint64_t)) {
            metrics->gradient_stop_upload_bytes =
                semantic_gradient_stop_upload_bytes;
        }
        if (metrics->struct_size >= offsetof(
                progpu_native_scene_frame_metrics,
                text_style_upload_bytes) + sizeof(std::uint64_t)) {
            metrics->text_style_upload_bytes =
                semantic_text_style_upload_bytes;
        }
        if (metrics->struct_size >= offsetof(
                progpu_native_scene_frame_metrics,
                color_glyph_upload_bytes) + sizeof(std::uint64_t)) {
            metrics->color_glyph_upload_bytes =
                semantic_color_glyph_upload_bytes;
        }
    }
    if (capture_cpu_stages) {
        const auto cpu_end = cpu_clock::now();
        metrics->cpu_preflight_nanoseconds =
            stage_nanoseconds(cpu_start, cpu_preflight_end);
        metrics->cpu_resource_nanoseconds =
            stage_nanoseconds(cpu_preflight_end, cpu_resource_end);
        metrics->cpu_encode_nanoseconds =
            stage_nanoseconds(cpu_resource_end, cpu_encode_end);
        metrics->cpu_flush_nanoseconds =
            stage_nanoseconds(cpu_encode_end, cpu_flush_end);
        metrics->cpu_finalize_nanoseconds =
            stage_nanoseconds(cpu_flush_end, cpu_end);
        metrics->cpu_total_nanoseconds =
            stage_nanoseconds(cpu_start, cpu_end);
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

namespace {

// Writes what a retained group's compile left out of its own buffers (step 20),
// from the CPU copies its compile made: before the root pass draws the group from
// those buffers rather than from the shared page. Returns the bytes written.
std::uint64_t write_own_buffers(progpu_native_engine& engine, semantic_compiled_scene& scene) noexcept {
    const auto write_to = [&engine](WGPUBuffer buffer) noexcept {
        return [&engine, buffer](std::size_t offset, const std::byte* data, std::size_t size) noexcept {
            wgpuQueueWriteBuffer(engine.queue, buffer, offset, data, size);
        };
    };
    std::uint64_t bytes = 0U;
    if (scene.own_brushes_pending && scene.analytic_brush_buffer != nullptr &&
        scene.analytic_gradient_buffer != nullptr) {
        const auto& page = scene.brush_cache;
        const std::uint64_t brush_bytes = page.brushes.size() * sizeof(progpu_native_scene_brush);
        const std::uint64_t stop_bytes = page.gradient_stops.size() * sizeof(progpu_native_scene_gradient_stop);
        wgpuQueueWriteBuffer(engine.queue, scene.analytic_brush_buffer, 0U, page.brushes.data(), brush_bytes);
        wgpuQueueWriteBuffer(engine.queue, scene.analytic_gradient_buffer, 0U, page.gradient_stops.data(),
            stop_bytes);
        scene.analytic_material_owner_hash = scene.hashes.brush;
        bytes += brush_bytes + stop_bytes;
    }
    if (scene.own_styles_pending && scene.text_style_buffer != nullptr) {
        const auto& styles = scene.text_style_cache.styles;
        const std::uint64_t style_bytes = styles.size() * sizeof(progpu_native_scene_text_style);
        wgpuQueueWriteBuffer(engine.queue, scene.text_style_buffer, 0U, styles.data(), style_bytes);
        scene.text_style_owner_hash = scene.hashes.text_style;
        bytes += style_bytes;
    }
    auto& analytic = scene.analytic_cache;
    if (scene.own_analytic_pending && analytic.vertex_buffer != nullptr && analytic.index_buffer != nullptr) {
        bytes += analytic.vertex_mirror.upload(std::as_bytes(std::span(scene.vertices)),
            write_to(analytic.vertex_buffer), engine.counted_uploads);
        bytes += analytic.index_mirror.upload(std::as_bytes(std::span(scene.indices)),
            write_to(analytic.index_buffer), engine.counted_uploads,
            progpu::native::range_upload_content::indices);
    }
    if (scene.own_glyphs_pending && scene.text_vertex_buffer != nullptr) {
        bytes += scene.text_vertex_mirror.upload(std::as_bytes(std::span(scene.glyph_instances)),
            write_to(scene.text_vertex_buffer), engine.counted_uploads);
    }
    if (scene.own_paths_pending && scene.path_vertex_buffer != nullptr && scene.path_index_buffer != nullptr) {
        bytes += scene.path_vertex_mirror.upload(std::as_bytes(std::span(scene.path_vertices)),
            write_to(scene.path_vertex_buffer), engine.counted_uploads);
        bytes += scene.path_index_mirror.upload(std::as_bytes(std::span(scene.path_indices)),
            write_to(scene.path_index_buffer), engine.counted_uploads,
            progpu::native::range_upload_content::indices);
    }
    scene.own_brushes_pending = false;
    scene.own_styles_pending = false;
    scene.own_analytic_pending = false;
    scene.own_glyphs_pending = false;
    scene.own_paths_pending = false;
    return bytes;
}

} // namespace

progpu_native_status replay_compiled_scenes(
    progpu_native_engine* engine,
    const progpu_native_scene_frame& frame,
    semantic_group_tree_compiled& tree,
    progpu_native_scene_frame_metrics* metrics) {
    const progpu::native::webgpu::dispatch_scope dispatch_scope(&engine->webgpu_dispatch);
    const auto& groups = tree.order;
    const std::uint64_t submission_start = engine->submission_count;
    // The frame uniforms of the root pass, as render_scene writes them for a frame
    // without destination sampling.
    gpu_uniforms uniforms = create_uniforms(frame.width, frame.height, frame.dpi_scale);
    certify_root_glyph_coverage_frame(uniforms, frame.width, frame.height, 0.0F, 0.0F,
        static_cast<float>(frame.width), static_cast<float>(frame.height));
    std::uint64_t uniform_upload_bytes = 0U;
    if (engine->analytic_uniform_buffer != nullptr &&
        engine->upload_uniform_if_changed(engine->analytic_uniform_buffer, uniforms,
            engine->cached_analytic_uniforms, engine->analytic_uniform_cache_valid)) {
        uniform_upload_bytes = sizeof(gpu_uniforms);
    }
    if (engine->semantic_encoder == nullptr) {
        WGPUCommandEncoderDescriptor descriptor{};
        descriptor.label = progpu::native::webgpu::string_view("ProGPU native semantic scene encoder");
        engine->semantic_encoder = wgpuDeviceCreateCommandEncoder(engine->device, &descriptor);
        if (engine->semantic_encoder == nullptr) {
            return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
                "The semantic scene command encoder could not be created.");
        }
    }
    const auto discard_encoder = [&]() noexcept {
        wgpuCommandEncoderRelease(engine->semantic_encoder);
        engine->semantic_encoder = nullptr;
        // The encoder may hold the raster work of the groups compiled this frame.
        engine->glyph_atlas_cache.clear();
        engine->glyph_raster_cache_valid = false;
        engine->path_atlas_cache.clear();
    };
    const bool has_flags = frame.struct_size >= offsetof(progpu_native_scene_frame, flags) + sizeof(frame.flags);
    const bool preserve = has_flags && (frame.flags & PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET) != 0U;
    WGPURenderPassColorAttachment color_attachment{};
    progpu::native::webgpu::initialize_color_attachment(color_attachment);
    color_attachment.view = reinterpret_cast<WGPUTextureView>(frame.target_view);
    color_attachment.loadOp = preserve ? WGPULoadOp_Load : WGPULoadOp_Clear;
    color_attachment.storeOp = WGPUStoreOp_Store;
    color_attachment.clearValue = WGPUColor{
        frame.clear_color.r, frame.clear_color.g, frame.clear_color.b, frame.clear_color.a};
    WGPURenderPassDescriptor pass_descriptor{};
    pass_descriptor.label = progpu::native::webgpu::string_view("ProGPU retained semantic 2D group replay pass");
    pass_descriptor.colorAttachmentCount = 1U;
    pass_descriptor.colorAttachments = &color_attachment;
    WGPURenderPassEncoder pass = wgpuCommandEncoderBeginRenderPass(engine->semantic_encoder, &pass_descriptor);
    if (pass == nullptr) {
        discard_encoder();
        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR, "The group replay pass could not be created.");
    }
    if (uniforms.pad0 == -1.0F) {
        wgpuRenderPassEncoderSetViewport(pass, 0.0F, 0.0F,
            static_cast<float>(frame.width), static_cast<float>(frame.height), 0.0F, 1.0F);
    }
    // Each scene's spans in order, as render_scene replays the spans of one. A span's
    // commands bind the scene's own buffers and bind groups.
    progpu::native::span_commands::replay_state state{};
    std::uint32_t draw_calls = 0U;
    // The scissor of the pass, set again only when a span has another one.
    std::array<std::uint32_t, 4U> scissor{0U, 0U, frame.width, frame.height};
    const auto set_scissor = [&](const std::array<std::uint32_t, 4U>& clip) noexcept {
        if (clip != scissor) {
            wgpuRenderPassEncoderSetScissorRect(pass, clip[0], clip[1], clip[2], clip[3]);
            scissor = clip;
        }
    };
    const auto span_clip = [](const semantic_render_bundle_span& span) noexcept {
        return std::array<std::uint32_t, 4U>{span.clip_x, span.clip_y, span.clip_width, span.clip_height};
    };
    const auto replay_direct = [&](std::size_t begin, std::size_t end) noexcept {
        for (std::size_t index = begin; index < end; ++index) {
            const auto* scene = &groups[index]->scene;
            for (const auto& span : scene->render_bundle_spans) {
                set_scissor(span_clip(span));
                if (span.bundle != nullptr) {
                    wgpuRenderPassEncoderExecuteBundles(pass, 1U, &span.bundle);
                    state.reset();
                } else if (!replay_semantic_span_commands(
                        pass, scene->span_commands.data() + span.command_offset, span.command_count, state)) {
                    return false;
                }
                draw_calls += span.draw_call_count;
            }
        }
        return true;
    };
    // Records the spans of groups [begin, end) as bundles, one per run of spans
    // under one scissor; a span with a bundle of its own keeps it. False when a
    // bundle could not be made: the chunk is then replayed from its lists.
    const auto record_chunk = [&](semantic_group_root_chunk& chunk, std::size_t begin, std::size_t end) {
        WGPURenderBundleEncoder encoder = nullptr;
        progpu::native::span_commands::replay_state bundle_state{};
        semantic_group_root_run run{};
        bool recorded = true;
        const auto finish_run = [&]() {
            if (encoder == nullptr) {
                return;
            }
            run.bundle = finish_semantic_span_bundle(encoder, recorded);
            encoder = nullptr;
            if (run.bundle == nullptr) {
                recorded = false;
                return;
            }
            chunk.runs.push_back(run);
        };
        for (std::size_t index = begin; index < end && recorded; ++index) {
            const auto* scene = &groups[index]->scene;
            for (const auto& span : scene->render_bundle_spans) {
                const auto clip = span_clip(span);
                if (encoder != nullptr && (span.bundle != nullptr || clip != run.clip)) {
                    finish_run();
                    if (!recorded) {
                        break;
                    }
                }
                if (span.bundle != nullptr) {
                    wgpuRenderBundleAddRef(span.bundle);
                    chunk.runs.push_back(semantic_group_root_run{span.bundle, clip, span.draw_call_count});
                    continue;
                }
                if (encoder == nullptr) {
                    encoder = begin_semantic_span_bundle(*engine);
                    if (encoder == nullptr) {
                        recorded = false;
                        break;
                    }
                    bundle_state.reset();
                    run = semantic_group_root_run{nullptr, clip, 0U};
                }
                if (!record_semantic_span_bundle_commands(encoder,
                        scene->span_commands.data() + span.command_offset, span.command_count, bundle_state)) {
                    recorded = false;
                    break;
                }
                run.draw_calls += span.draw_call_count;
            }
        }
        finish_run();
        if (!recorded) {
            progpu_native_engine::release_group_root_chunk(chunk);
        }
        return recorded;
    };
    bool replayed = true;
    std::uint64_t own_upload_bytes = 0U;
    if (tree.page.valid) {
        // The groups from their shared page: a few draws for the whole tree.
        for (const auto& run : tree.page.runs) {
            set_scissor(run.clip);
            if (!replay_semantic_span_commands(
                    pass, tree.page.commands.data() + run.command_offset, run.command_count, state)) {
                replayed = false;
                break;
            }
            draw_calls += run.draw_calls;
        }
    } else try {
        // The groups from their own buffers: what their compiles left out of them
        // is written first (step 20).
        for (auto* group : groups) {
            auto& scene = group->scene;
            if (scene.own_brushes_pending || scene.own_styles_pending || scene.own_analytic_pending ||
                scene.own_glyphs_pending || scene.own_paths_pending) {
                own_upload_bytes += write_own_buffers(*engine, scene);
            }
        }
        const std::size_t count = groups.size();
        const std::size_t chunk_groups = semantic_group_root_chunk_groups;
        const std::size_t chunk_count = (count + chunk_groups - 1U) / chunk_groups;
        while (tree.root_chunks.size() > chunk_count) {
            progpu_native_engine::release_group_root_chunk(tree.root_chunks.back());
            tree.root_chunks.pop_back();
        }
        tree.root_chunks.resize(chunk_count);
        for (std::size_t chunk_index = 0U; chunk_index < chunk_count && replayed; ++chunk_index) {
            auto& chunk = tree.root_chunks[chunk_index];
            const std::size_t begin = chunk_index * chunk_groups;
            const std::size_t end = std::min(count, begin + chunk_groups);
            const std::span<const std::uint64_t> key(tree.order_serials.data() + begin, end - begin);
            if (!std::equal(key.begin(), key.end(), chunk.key.begin(), chunk.key.end())) {
                // Groups compiled since the chunk was last met: replayed from their
                // lists, and recorded the next frame that meets them unchanged.
                progpu_native_engine::release_group_root_chunk(chunk);
                chunk.key.assign(key.begin(), key.end());
                replayed = replay_direct(begin, end);
                continue;
            }
            if (!chunk.recorded) {
                chunk.recorded = true;
                if (!record_chunk(chunk, begin, end)) {
                    replayed = replay_direct(begin, end);
                    continue;
                }
            }
            for (const auto& run : chunk.runs) {
                set_scissor(run.clip);
                wgpuRenderPassEncoderExecuteBundles(pass, 1U, &run.bundle);
                draw_calls += run.draw_calls;
            }
            state.reset();
        }
    } catch (const std::bad_alloc&) {
        // The root pass is drawn from the lists of every group, and no chunk is kept.
        progpu_native_engine::release_group_root_pass(tree);
        state.reset();
        draw_calls = 0U;
        replayed = false;
    }
    if (!replayed) {
        wgpuRenderPassEncoderEnd(pass);
        wgpuRenderPassEncoderRelease(pass);
        discard_encoder();
        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The commands of a group's span could not be replayed.");
    }
    wgpuRenderPassEncoderEnd(pass);
    wgpuRenderPassEncoderRelease(pass);
    WGPUCommandEncoder encoder = engine->semantic_encoder;
    engine->semantic_encoder = nullptr;
    engine->semantic_vector_mask_uses_shared_clip_resources = false;
    WGPUCommandBufferDescriptor descriptor{};
    descriptor.label = progpu::native::webgpu::string_view("ProGPU native semantic scene commands");
    WGPUCommandBuffer command = wgpuCommandEncoderFinish(encoder, &descriptor);
    wgpuCommandEncoderRelease(encoder);
    if (command == nullptr) {
        return engine->fail(PROGPU_NATIVE_STATUS_INTERNAL_ERROR,
            "The semantic scene command buffer could not be finished.");
    }
    engine->submit(command);
    wgpuCommandBufferRelease(command);
    engine->last_layer_metrics = {};
    engine->last_layer_metrics.struct_size = sizeof(progpu_native_layer_metrics);
    if (metrics != nullptr && metrics->struct_size >= offsetof(progpu_native_scene_frame_metrics, brush_upload_bytes)) {
        metrics->draw_call_count = draw_calls;
        metrics->submission_count = engine->submission_count - submission_start;
        metrics->uniform_upload_bytes += uniform_upload_bytes;
        metrics->vertex_upload_bytes += own_upload_bytes;
    }
    // Retire completed raster batches and trim idle staging buffers on every frame
    // even when no new path rasters are emitted (e.g. after chart entrance animations end).
    if (!engine->semantic_compile_only) {
        engine->poll_raster_retirement();
    }
    engine->last_error.clear();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

} // namespace progpu::native::execution
