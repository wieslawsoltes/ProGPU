#include "progpu_native_scene_builder_internal.hpp"

#include "progpu_native_scene.hpp"
#include "progpu_native_geometry_base.hpp"
#include "progpu_native_semantic_layer_mask.hpp"
#include "progpu_native_semantic_validation.hpp"
#include "progpu_native_shader_effect_resource.hpp"

#include <algorithm>
#include <cstring>
#include <limits>
#include <new>
#include <utility>

namespace progpu::native {
using scene_builder_detail::copy_bytes;

bool semantic_scene_builder::add_axis_aligned_clip_mask(
    progpu_native_image_rect bounds, std::uint32_t& resource_index) noexcept {
    progpu_native_scene_layer_mask mask{};
    mask.bounds = bounds;
    mask.transform = identity_transform();
    mask.opacity = 1.0F;
    mask.flags = PROGPU_NATIVE_SCENE_LAYER_MASK_AXIS_CLIP_AREA;
    return add_rounded_rectangle_mask(mask, resource_index);
}

bool semantic_scene_builder::add_rounded_rectangle_mask(
    const progpu_native_scene_layer_mask& source,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_scene_layer_mask mask = source;
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE;
    mask.flags &= PROGPU_NATIVE_SCENE_LAYER_MASK_AXIS_CLIP_AREA;
    mask.reserved = 0U;
    mask.reserved0 = 0U;
    mask.reserved1 = 0U;
    mask.reserved2 = 0U;
    if (!semantic::is_valid_semantic_layer_mask(mask) ||
        implementation_->resources.size() >=
            PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        scene_builder_detail::reserve_append(
            implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(
            std::span<const progpu_native_scene_layer_mask>(&mask, 1U));
        resource_index = static_cast<std::uint32_t>(
            implementation_->resources.size());
        implementation_->resources.push_back(std::move(resource));
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_coverage_mask(
    const progpu_native_scene_layer_coverage_mask& source,
    std::span<const std::byte> coverage,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_scene_layer_coverage_mask mask = source;
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_COVERAGE_BITMAP;
    mask.flags = 0U;
    mask.reserved0 = 0U;
    mask.reserved1 = 0U;
    if (!semantic::is_valid_semantic_layer_coverage_mask(
            mask,
            coverage.size()) ||
        implementation_->resources.size() >=
            PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        scene_builder_detail::reserve_append(
            implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(
            std::span<const progpu_native_scene_layer_coverage_mask>(
                &mask,
                1U));
        resource.auxiliary.assign(coverage.begin(), coverage.end());
        resource_index = static_cast<std::uint32_t>(
            implementation_->resources.size());
        implementation_->resources.push_back(std::move(resource));
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_brush_mask(
    const progpu_native_scene_layer_brush_mask& source,
    std::span<const progpu_native_scene_gradient_stop> gradient_stops,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (gradient_stops.size() >
            std::numeric_limits<std::uint32_t>::max() ||
        gradient_stops.size() > PROGPU_NATIVE_SCENE_MAX_GRADIENT_STOPS ||
        implementation_->resources.size() >=
            PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    progpu_native_scene_layer_brush_mask mask = source;
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH;
    mask.flags = 0U;
    mask.gradient_stop_count = static_cast<std::uint32_t>(
        gradient_stops.size());
    mask.reserved0 = 0U;
    mask.brush.stop_offset = 0U;
    if (!semantic::is_valid_semantic_layer_brush_mask(
            mask, gradient_stops)) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        scene_builder_detail::reserve_append(
            implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(
            std::span<const progpu_native_scene_layer_brush_mask>(&mask, 1U));
        resource.auxiliary = copy_bytes(gradient_stops);
        resource_index = static_cast<std::uint32_t>(
            implementation_->resources.size());
        implementation_->resources.push_back(std::move(resource));
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_geometry_mask(
    const progpu_native_scene_layer_geometry_mask& source,
    std::span<const progpu_native_geometry_primitive> primitives,
    std::span<const progpu_native_scene_gradient_stop> gradient_stops,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (primitives.empty() ||
        primitives.size() > std::numeric_limits<std::uint32_t>::max() ||
        gradient_stops.size() >
            std::numeric_limits<std::uint32_t>::max() ||
        gradient_stops.size() > PROGPU_NATIVE_SCENE_MAX_GRADIENT_STOPS ||
        implementation_->resources.size() >=
            PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    progpu_native_scene_layer_geometry_mask mask = source;
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_GEOMETRY;
    mask.flags = 0U;
    mask.primitive_offset = 0U;
    mask.primitive_count = static_cast<std::uint32_t>(primitives.size());
    mask.gradient_stop_count = static_cast<std::uint32_t>(
        gradient_stops.size());
    mask.reserved0 = 0U;
    mask.reserved1 = 0U;
    mask.reserved2 = 0U;
    mask.brush.stop_offset = 0U;
    if (!semantic::is_valid_semantic_layer_geometry_mask(
            mask, primitives, gradient_stops)) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    const std::size_t primitive_bytes = primitives.size_bytes();
    if (gradient_stops.size_bytes() >
        std::numeric_limits<std::size_t>::max() - primitive_bytes) {
        return implementation_->fail(scene_build_error::capacity_exceeded);
    }
    try {
        scene_builder_detail::reserve_append(
            implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(
            std::span<const progpu_native_scene_layer_geometry_mask>(
                &mask, 1U));
        resource.auxiliary.resize(
            primitive_bytes + gradient_stops.size_bytes());
        std::memcpy(
            resource.auxiliary.data(),
            primitives.data(),
            primitive_bytes);
        if (!gradient_stops.empty()) {
            std::memcpy(
                resource.auxiliary.data() + primitive_bytes,
                gradient_stops.data(),
                gradient_stops.size_bytes());
        }
        resource_index = static_cast<std::uint32_t>(
            implementation_->resources.size());
        implementation_->resources.push_back(std::move(resource));
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_picture_mask(
    const progpu_native_scene_layer_picture_mask& source,
    std::span<const std::byte> nested_scene,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (nested_scene.empty() ||
        nested_scene.size() > std::numeric_limits<std::uint32_t>::max() ||
        implementation_->resources.size() >=
            PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    progpu_native_scene_layer_picture_mask mask = source;
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_PICTURE;
    mask.stream_offset = 0U;
    mask.stream_size = static_cast<std::uint32_t>(nested_scene.size());
    if (!semantic::is_valid_semantic_layer_picture_mask(
            mask, nested_scene)) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        scene_builder_detail::reserve_append(
            implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(
            std::span<const progpu_native_scene_layer_picture_mask>(
                &mask, 1U));
        resource.auxiliary.assign(nested_scene.begin(), nested_scene.end());
        resource_index = static_cast<std::uint32_t>(
            implementation_->resources.size());
        implementation_->resources.push_back(std::move(resource));
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_analytic_mask_chain(
    std::span<const progpu_native_scene_layer_mask> masks,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (masks.size() < 2U ||
        masks.size() > PROGPU_NATIVE_SCENE_MAX_ANALYTIC_MASKS ||
        implementation_->resources.size() >=
            PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    progpu_native_scene_layer_mask_chain chain{};
    chain.struct_size = sizeof(chain);
    chain.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_ANALYTIC_CHAIN;
    chain.mask_count = static_cast<std::uint32_t>(masks.size());
    for (std::size_t index = 0U; index < masks.size(); ++index) {
        auto mask = masks[index];
        mask.struct_size = sizeof(mask);
        mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE;
        mask.flags &= PROGPU_NATIVE_SCENE_LAYER_MASK_AXIS_CLIP_AREA;
        mask.reserved = 0U;
        mask.reserved0 = 0U;
        mask.reserved1 = 0U;
        mask.reserved2 = 0U;
        chain.masks[index] = mask;
    }
    if (!semantic::is_valid_semantic_layer_mask_chain(chain)) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        scene_builder_detail::reserve_append(
            implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(
            std::span<const progpu_native_scene_layer_mask_chain>(
                &chain,
                1U));
        resource_index = static_cast<std::uint32_t>(
            implementation_->resources.size());
        implementation_->resources.push_back(std::move(resource));
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_vector_clip_mask(
    std::span<const progpu_native_scene_clip_path> paths,
    std::span<const progpu_native_path_segment> segments,
    float opacity,
    std::uint32_t& resource_index,
    bool source_geometry_clip) noexcept {
    return add_vector_clip_mask(
        paths, segments, {}, opacity, resource_index, source_geometry_clip);
}

bool semantic_scene_builder::add_vector_clip_mask(
    std::span<const progpu_native_scene_clip_path> paths,
    std::span<const progpu_native_path_segment> segments,
    std::span<const progpu_native_scene_path_boolean_node> boolean_nodes,
    float opacity,
    std::uint32_t& resource_index,
    bool source_geometry_clip) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (paths.size() > std::numeric_limits<std::uint32_t>::max() ||
        segments.size() > std::numeric_limits<std::uint32_t>::max() ||
        boolean_nodes.size() > std::numeric_limits<std::uint32_t>::max() ||
        implementation_->resources.size() >=
            PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    progpu_native_scene_layer_vector_mask mask{};
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN;
    mask.path_count = static_cast<std::uint32_t>(paths.size());
    mask.segment_count = static_cast<std::uint32_t>(segments.size());
    mask.boolean_node_count =
        static_cast<std::uint32_t>(boolean_nodes.size());
    mask.opacity = opacity;
    if ((source_geometry_clip && opacity != 1.0F) || !semantic::is_valid_semantic_layer_vector_mask(
            mask, paths, segments, boolean_nodes)) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        scene_builder_detail::reserve_append(
            implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.source_geometry_clip = source_geometry_clip;
        resource.payload = copy_bytes(
            std::span<const progpu_native_scene_layer_vector_mask>(
                &mask, 1U));
        resource.auxiliary.resize(
            paths.size_bytes() + segments.size_bytes() +
            boolean_nodes.size_bytes());
        std::memcpy(
            resource.auxiliary.data(),
            paths.data(),
            paths.size_bytes());
        std::memcpy(
            resource.auxiliary.data() + paths.size_bytes(),
            segments.data(),
            segments.size_bytes());
        if (!boolean_nodes.empty()) {
            std::memcpy(
                resource.auxiliary.data() + paths.size_bytes() +
                    segments.size_bytes(),
                boolean_nodes.data(),
                boolean_nodes.size_bytes());
        }
        resource_index = static_cast<std::uint32_t>(
            implementation_->resources.size());
        implementation_->resources.push_back(std::move(resource));
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_composite_mask(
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
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    const std::size_t maximum_count =
        std::numeric_limits<std::uint32_t>::max();
    const std::size_t component_count = brush_masks.size() +
        geometry_masks.size() + picture_masks.size() +
        (paths.empty() ? 0U : 1U);
    if (component_count > maximum_count ||
        brush_masks.size() > maximum_count ||
        geometry_masks.size() > maximum_count ||
        geometry_primitives.size() > maximum_count ||
        picture_masks.size() > maximum_count ||
        picture_streams.size() > maximum_count ||
        paths.size() > maximum_count || segments.size() > maximum_count ||
        boolean_nodes.size() > maximum_count ||
        gradient_stops.size() > maximum_count ||
        implementation_->resources.size() >=
            PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }

    progpu_native_scene_layer_composite_mask mask{};
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_COMPOSITE;
    mask.component_count = static_cast<std::uint32_t>(component_count);
    mask.brush_mask_count = static_cast<std::uint32_t>(brush_masks.size());
    mask.path_count = static_cast<std::uint32_t>(paths.size());
    mask.segment_count = static_cast<std::uint32_t>(segments.size());
    mask.boolean_node_count = static_cast<std::uint32_t>(boolean_nodes.size());
    mask.gradient_stop_count = static_cast<std::uint32_t>(
        gradient_stops.size());
    mask.opacity = opacity;
    mask.geometry_mask_count = static_cast<std::uint32_t>(
        geometry_masks.size());
    mask.geometry_primitive_count = static_cast<std::uint32_t>(
        geometry_primitives.size());
    mask.picture_mask_count = static_cast<std::uint32_t>(
        picture_masks.size());
    mask.picture_stream_bytes = static_cast<std::uint32_t>(
        picture_streams.size());
    if (!semantic::is_valid_semantic_layer_composite_mask(
            mask,
            brush_masks,
            geometry_masks,
            geometry_primitives,
            picture_masks,
            picture_streams,
            paths,
            segments,
            boolean_nodes,
            gradient_stops)) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }

    std::size_t auxiliary_size = 0U;
    const auto add_size = [&](std::size_t size) noexcept {
        if (size > std::numeric_limits<std::size_t>::max() - auxiliary_size) {
            return false;
        }
        auxiliary_size += size;
        return true;
    };
    if (!add_size(brush_masks.size_bytes()) ||
        !add_size(geometry_masks.size_bytes()) ||
        !add_size(geometry_primitives.size_bytes()) ||
        !add_size(picture_masks.size_bytes()) ||
        !add_size(picture_streams.size_bytes()) ||
        !add_size(paths.size_bytes()) || !add_size(segments.size_bytes()) ||
        !add_size(boolean_nodes.size_bytes()) ||
        !add_size(gradient_stops.size_bytes()) ||
        auxiliary_size > maximum_count) {
        return implementation_->fail(scene_build_error::capacity_exceeded);
    }
    try {
        scene_builder_detail::reserve_append(
            implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(
            std::span<const progpu_native_scene_layer_composite_mask>(
                &mask, 1U));
        resource.auxiliary.resize(auxiliary_size);
        std::size_t offset = 0U;
        const auto append = [&](const auto& values) {
            if (!values.empty()) {
                std::memcpy(
                    resource.auxiliary.data() + offset,
                    values.data(),
                    values.size_bytes());
                offset += values.size_bytes();
            }
        };
        append(brush_masks);
        append(geometry_masks);
        append(geometry_primitives);
        append(picture_masks);
        append(picture_streams);
        append(paths);
        append(segments);
        append(boolean_nodes);
        append(gradient_stops);
        resource_index = static_cast<std::uint32_t>(
            implementation_->resources.size());
        implementation_->resources.push_back(std::move(resource));
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_shader_effect(
    const progpu_native_scene_shader_effect& effect,
    std::span<const std::byte> bytecode,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!shader_effect::validate(effect, bytecode) ||
        implementation_->resources.size() >= PROGPU_NATIVE_SCENE_MAX_RESOURCES)
        return implementation_->fail(scene_build_error::invalid_argument);
    try {
        scene_builder_detail::reserve_append(implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(std::span(&effect, 1U));
        resource.auxiliary = copy_bytes(bytecode);
        resource_index = static_cast<std::uint32_t>(implementation_->resources.size());
        implementation_->resources.push_back(std::move(resource));
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_shader_effect(
    const progpu_native_scene_shader_effect& effect,
    std::span<const std::byte> bytecode,
    std::uint32_t sampler_picture,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!shader_effect::validate(effect, bytecode) ||
        sampler_picture >= implementation_->resources.size() ||
        implementation_->resources[sampler_picture].record.kind != PROGPU_NATIVE_SCENE_RESOURCE_IMAGE ||
        (implementation_->resources[sampler_picture].record.flags & PROGPU_NATIVE_SCENE_IMAGE_PICTURE) == 0U ||
        implementation_->resources.size() >= PROGPU_NATIVE_SCENE_MAX_RESOURCES)
        return implementation_->fail(scene_build_error::invalid_argument);
    try {
        const progpu_native_scene_shader_effect_picture descriptor{
            sizeof(descriptor), 2U, sampler_picture, 0U, effect};
        scene_builder_detail::reserve_append(implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(std::span(&descriptor, 1U));
        resource.auxiliary = copy_bytes(bytecode);
        implementation_->resources.push_back(std::move(resource));
        resource_index = static_cast<std::uint32_t>(implementation_->resources.size() - 1U);
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_shader_effect(
    const progpu_native_scene_shader_effect_derivatives& effect,
    std::span<const std::byte> bytecode,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_scene_shader_effect program{};
    std::uint32_t picture{}, derivatives{};
    if (!shader_effect::read_resource(std::as_bytes(std::span(&effect, 1U)), bytecode,
            program, picture, derivatives) ||
        (picture != PROGPU_NATIVE_SCENE_NO_INDEX &&
            (picture >= implementation_->resources.size() ||
             implementation_->resources[picture].record.kind != PROGPU_NATIVE_SCENE_RESOURCE_IMAGE ||
             (implementation_->resources[picture].record.flags & PROGPU_NATIVE_SCENE_IMAGE_PICTURE) == 0U)) ||
        implementation_->resources.size() >= PROGPU_NATIVE_SCENE_MAX_RESOURCES)
        return implementation_->fail(scene_build_error::invalid_argument);
    try {
        scene_builder_detail::reserve_append(implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(std::span(&effect, 1U));
        resource.auxiliary = copy_bytes(bytecode);
        implementation_->resources.push_back(std::move(resource));
        resource_index = static_cast<std::uint32_t>(implementation_->resources.size() - 1U);
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_shader_effect(
    const progpu_native_scene_shader_effect_capture& effect,
    std::span<const std::byte> bytecode,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_scene_shader_effect program{};
    progpu_native_scene_shader_capture_frame frame{};
    std::uint32_t picture{}, derivatives{};
    if (!shader_effect::read_resource(std::as_bytes(std::span(&effect, 1U)), bytecode,
            program, picture, derivatives, frame) ||
        (picture != PROGPU_NATIVE_SCENE_NO_INDEX &&
            (picture >= implementation_->resources.size() ||
             implementation_->resources[picture].record.kind != PROGPU_NATIVE_SCENE_RESOURCE_IMAGE ||
             (implementation_->resources[picture].record.flags & PROGPU_NATIVE_SCENE_IMAGE_PICTURE) == 0U)) ||
        implementation_->resources.size() >= PROGPU_NATIVE_SCENE_MAX_RESOURCES)
        return implementation_->fail(scene_build_error::invalid_argument);
    try {
        scene_builder_detail::reserve_append(implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(std::span(&effect, 1U));
        resource.auxiliary = copy_bytes(bytecode);
        implementation_->resources.push_back(std::move(resource));
        resource_index = static_cast<std::uint32_t>(implementation_->resources.size() - 1U);
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_shader_effect(
    const progpu_native_scene_shader_effect_samples& effect,
    std::span<const std::byte> bytecode,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_scene_shader_effect program{};
    progpu_native_scene_shader_capture_frame capture{};
    progpu_native_scene_shader_sample_frame frame{};
    std::uint32_t picture{}, derivatives{}, input{};
    if (!shader_effect::read_resource(std::as_bytes(std::span(&effect, 1U)), bytecode,
            program, picture, derivatives, capture, input, frame) ||
        implementation_->resources.size() >= PROGPU_NATIVE_SCENE_MAX_RESOURCES)
        return implementation_->fail(scene_build_error::invalid_argument);
    for (const auto index : {input, picture}) {
        if (index == PROGPU_NATIVE_SCENE_NO_INDEX) continue;
        if (index >= implementation_->resources.size() ||
            implementation_->resources[index].record.kind != PROGPU_NATIVE_SCENE_RESOURCE_IMAGE ||
            (implementation_->resources[index].record.flags & PROGPU_NATIVE_SCENE_IMAGE_PICTURE) == 0U)
            return implementation_->fail(scene_build_error::invalid_argument);
        progpu_native_scene_picture_image retained{};
        progpu_native_scene_presentation presentation{};
        const auto& bytes = implementation_->resources[index].payload;
        if (!semantic::read_semantic_picture_image(bytes.data(), bytes.size(), retained, presentation) ||
            retained.width != frame.capture_width || retained.height != frame.capture_height ||
            presentation.dpi_scale_x != 1.0F || presentation.dpi_scale_y != 1.0F ||
            presentation.viewport_x != 0U || presentation.viewport_y != 0U)
            return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        scene_builder_detail::reserve_append(implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(std::span(&effect, 1U));
        resource.auxiliary = copy_bytes(bytecode);
        implementation_->resources.push_back(std::move(resource));
        resource_index = static_cast<std::uint32_t>(implementation_->resources.size() - 1U);
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_shader_effect(
    const progpu_native_scene_shader_effect_affine& effect,
    std::span<const std::byte> bytecode,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_scene_shader_effect program{};
    progpu_native_scene_shader_capture_frame capture{};
    progpu_native_scene_shader_sample_frame frame{};
    progpu_native_scene_shader_affine_frame affine{};
    std::uint32_t picture{}, derivatives{}, input{};
    if (!shader_effect::read_resource(std::as_bytes(std::span(&effect, 1U)), bytecode,
            program, picture, derivatives, capture, input, frame, affine) ||
        implementation_->resources.size() >= PROGPU_NATIVE_SCENE_MAX_RESOURCES)
        return implementation_->fail(scene_build_error::invalid_argument);
    for (const auto index : {input, picture}) {
        if (index == PROGPU_NATIVE_SCENE_NO_INDEX) continue;
        if (index >= implementation_->resources.size() ||
            implementation_->resources[index].record.kind != PROGPU_NATIVE_SCENE_RESOURCE_IMAGE ||
            (implementation_->resources[index].record.flags & PROGPU_NATIVE_SCENE_IMAGE_PICTURE) == 0U)
            return implementation_->fail(scene_build_error::invalid_argument);
        progpu_native_scene_picture_image retained{};
        progpu_native_scene_presentation presentation{};
        const auto& bytes = implementation_->resources[index].payload;
        if (!semantic::read_semantic_picture_image(bytes.data(), bytes.size(), retained, presentation) ||
            retained.width != frame.capture_width || retained.height != frame.capture_height ||
            presentation.dpi_scale_x != 1.0F || presentation.dpi_scale_y != 1.0F ||
            presentation.viewport_x != 0U || presentation.viewport_y != 0U)
            return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        scene_builder_detail::reserve_append(implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(std::span(&effect, 1U));
        resource.auxiliary = copy_bytes(bytecode);
        implementation_->resources.push_back(std::move(resource));
        resource_index = static_cast<std::uint32_t>(implementation_->resources.size() - 1U);
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_effect_chain(
    std::span<const progpu_native_group_effect> sources,
    std::uint32_t revision,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (sources.empty() || sources.size() > PROGPU_NATIVE_MAX_GROUP_EFFECTS ||
        revision == 0U || implementation_->resources.size() >=
            PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        std::vector<progpu_native_group_effect> effects;
        effects.reserve(sources.size());
        for (const auto& source : sources) {
            auto effect = source;
            effect.struct_size = sizeof(effect);
            effect.flags = 0U;
            effect.reserved = 0U;
            effect.reserved2 = 0U;
            if (!semantic::is_valid_semantic_effect(effect)) {
                return implementation_->fail(
                    scene_build_error::invalid_argument);
            }
            effects.push_back(effect);
        }
        const progpu_native_scene_effect_chain chain{
            sizeof(progpu_native_scene_effect_chain),
            static_cast<std::uint32_t>(effects.size()),
            revision,
            0U};
        scene_builder_detail::reserve_append(
            implementation_->resources, 1U);
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_EFFECT_CHAIN;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(
            std::span<const progpu_native_scene_effect_chain>(&chain, 1U));
        resource.auxiliary = copy_bytes(
            std::span<const progpu_native_group_effect>(effects));
        resource_index = static_cast<std::uint32_t>(
            implementation_->resources.size());
        implementation_->resources.push_back(std::move(resource));
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_tile_composite(
    const progpu_native_scene_tile_composite& tile,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!semantic::is_valid_semantic_tile_composite(tile) ||
        implementation_->resources.size() >= PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_TILE_COMPOSITE;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(std::span(&tile, 1U));
        implementation_->resources.push_back(std::move(resource));
        resource_index = static_cast<std::uint32_t>(implementation_->resources.size() - 1U);
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::add_perspective_composite(
    const progpu_native_scene_perspective_composite& perspective,
    std::uint32_t& resource_index) noexcept {
    resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!semantic::is_valid_semantic_perspective_composite(perspective) ||
        implementation_->resources.size() >= PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    try {
        implementation::resource_entry resource{};
        resource.record.struct_size = sizeof(resource.record);
        resource.record.kind = PROGPU_NATIVE_SCENE_RESOURCE_PERSPECTIVE_COMPOSITE;
        resource.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        resource.record.resource_id = implementation_->resources.size() + 1U;
        resource.record.generation = implementation_->generation;
        resource.payload = copy_bytes(std::span(&perspective, 1U));
        implementation_->resources.push_back(std::move(resource));
        resource_index = static_cast<std::uint32_t>(implementation_->resources.size() - 1U);
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::push_layer(
    const progpu_native_scene_layer& source,
    scene_layer_hit_test_mode hit_test_mode,
    const progpu_native_affine_2d* source_content_to_parent) noexcept {
    if (hit_test_mode != scene_layer_hit_test_mode::unspecified &&
        hit_test_mode != scene_layer_hit_test_mode::source_opacity &&
        hit_test_mode != scene_layer_hit_test_mode::source_identity_effect &&
        hit_test_mode != scene_layer_hit_test_mode::source_local_cache &&
        hit_test_mode != scene_layer_hit_test_mode::source_opacity_mask) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    const bool source_opacity = hit_test_mode == scene_layer_hit_test_mode::source_opacity;
    const bool source_effect = hit_test_mode == scene_layer_hit_test_mode::source_identity_effect;
    const bool source_cache = hit_test_mode == scene_layer_hit_test_mode::source_local_cache;
    const bool source_mask = hit_test_mode == scene_layer_hit_test_mode::source_opacity_mask;
    const bool source_geometry = source_opacity || source_effect || source_cache || source_mask;
    if (source_cache != (source_content_to_parent != nullptr))
        return implementation_->fail(scene_build_error::invalid_argument);
    if (source_cache) {
        constexpr std::uint32_t required = PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT |
            PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE;
        constexpr std::uint32_t allowed = required | PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_CACHE_SHARED | PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST |
            PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT;
        const auto& frame = *source_content_to_parent;
        const double determinant = double{frame.m11} * frame.m22 - double{frame.m12} * frame.m21;
        if ((source.flags & required) != required || (source.flags & ~allowed) != 0U ||
            source.blend_mode != PROGPU_NATIVE_BLEND_SRC_OVER ||
            source.mask_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX ||
            source.effect_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX ||
            !is_finite(frame) || !std::isfinite(determinant) || determinant == 0.0)
            return implementation_->fail(scene_build_error::invalid_argument);
    }
    if ((source_opacity || source_mask) &&
        ((source.flags & ~(PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION |
            PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_LINEAR_BYTE_OPACITY)) != 0U ||
         source.blend_mode != PROGPU_NATIVE_BLEND_SRC_OVER ||
         (!source_mask && source.mask_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX) ||
         source.effect_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX)) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    if (source_effect &&
        ((source.flags & ~(PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION |
            PROGPU_NATIVE_SCENE_LAYER_BOUNDS | PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE)) != 0U ||
         source.blend_mode != PROGPU_NATIVE_BLEND_SRC_OVER)) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    progpu_native_scene_layer layer = source;
    layer.struct_size = sizeof(layer);
    const bool local_cache = (layer.flags &
        PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE) != 0U;
    const bool explicit_composite_state = (layer.flags &
        PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE) != 0U;
    if (!local_cache && !explicit_composite_state) {
        layer.reserved0 = 0U;
    }
    const bool tile_cache = (layer.flags & PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE) != 0U;
    const bool perspective = (layer.flags & PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE) != 0U;
    if (!tile_cache && !perspective) layer.reserved1 = 0U;
    const auto valid_resource = [&](std::uint32_t index,
                                    std::uint32_t kind) noexcept {
        return index == PROGPU_NATIVE_SCENE_NO_INDEX ||
            (index < implementation_->resources.size() &&
                implementation_->resources[index].record.kind == kind);
    };
    const auto valid_composite_state = [&]() noexcept {
        if (!local_cache && !explicit_composite_state) {
            return true;
        }
        if (layer.reserved0 >= implementation_->resources.size()) {
            return false;
        }
        const auto& resource = implementation_->resources[layer.reserved0];
        if (resource.record.kind != PROGPU_NATIVE_SCENE_RESOURCE_STATE ||
            resource.payload.size() != sizeof(progpu_native_scene_state)) {
            return false;
        }
        progpu_native_scene_state state{};
        std::memcpy(&state, resource.payload.data(), sizeof(state));
        const std::uint32_t composite_flags = local_cache
            ? PROGPU_NATIVE_SCENE_STATE_CLIP_RECT |
                PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET
            : PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
        const bool guideline_is_valid =
            (state.flags & PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET) == 0U ||
            (state.guideline_resource_index <
                    implementation_->resources.size() &&
                implementation_->resources[state.guideline_resource_index]
                        .record.kind ==
                    PROGPU_NATIVE_SCENE_RESOURCE_GUIDELINE_SET && [&]() {
                        const auto& guideline_resource =
                            implementation_->resources[
                                state.guideline_resource_index];
                        progpu_native_scene_guideline_set guidelines{};
                        std::memcpy(
                            &guidelines,
                            guideline_resource.payload.data(),
                            sizeof(guidelines));
                        return (guidelines.flags &
                            PROGPU_NATIVE_SCENE_GUIDELINE_PER_POINT) == 0U;
                    }());
        const bool canonical_transform = (local_cache && !tile_cache) ||
            (state.transform.m11 == 1.0F &&
                state.transform.m12 == 0.0F &&
                state.transform.m21 == 0.0F &&
                state.transform.m22 == 1.0F &&
                state.transform.m31 == 0.0F &&
                state.transform.m32 == 0.0F);
        return (state.flags & ~composite_flags) == 0U &&
            canonical_transform &&
            state.opacity == 1.0F && state.mask_resource_index == 0U &&
            guideline_is_valid && (!tile_cache || state.flags ==
                (state.flags & PROGPU_NATIVE_SCENE_STATE_CLIP_RECT));
    };
    const bool materialized = scene::layer_requires_materialization(layer);
    if (!semantic::is_valid_semantic_layer(layer) ||
        (tile_cache && (layer.reserved1 == PROGPU_NATIVE_SCENE_NO_INDEX ||
            !valid_resource(layer.reserved1, PROGPU_NATIVE_SCENE_RESOURCE_TILE_COMPOSITE))) ||
        (perspective && (layer.reserved1 == PROGPU_NATIVE_SCENE_NO_INDEX ||
            !valid_resource(layer.reserved1, PROGPU_NATIVE_SCENE_RESOURCE_PERSPECTIVE_COMPOSITE))) ||
        !valid_resource(
            layer.mask_resource_index,
            PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK) ||
        (!valid_resource(
            layer.effect_resource_index,
            PROGPU_NATIVE_SCENE_RESOURCE_EFFECT_CHAIN) &&
         !valid_resource(layer.effect_resource_index,
             PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT)) ||
        !valid_composite_state()) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    if (layer.effect_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX &&
        implementation_->resources[layer.effect_resource_index].record.kind ==
            PROGPU_NATIVE_SCENE_RESOURCE_WPF_SHADER_EFFECT &&
        (((layer.flags & PROGPU_NATIVE_SCENE_LAYER_BOUNDS) == 0U) ||
         (layer.flags & (PROGPU_NATIVE_SCENE_LAYER_BACKDROP |
             PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT)) != 0U))
        return implementation_->fail(scene_build_error::invalid_argument);
    if (source_mask && layer.mask_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX &&
        implementation_->resources[layer.mask_resource_index].source_geometry_clip) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    if (source_effect && layer.mask_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX &&
        !implementation_->resources[layer.mask_resource_index].source_geometry_clip) {
        return implementation_->fail(scene_build_error::invalid_argument);
    }
    if (source_effect && layer.effect_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX) {
        if (implementation_->resources[layer.effect_resource_index].record.kind !=
            PROGPU_NATIVE_SCENE_RESOURCE_EFFECT_CHAIN)
            return implementation_->fail(scene_build_error::invalid_argument);
        const auto& effects = implementation_->resources[layer.effect_resource_index].auxiliary;
        for (std::size_t offset = 0U; offset < effects.size(); offset += sizeof(progpu_native_group_effect)) {
            progpu_native_group_effect effect{};
            std::memcpy(&effect, effects.data() + offset, sizeof(effect));
            if (effect.kind != PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR &&
                effect.kind != PROGPU_NATIVE_GROUP_EFFECT_BOX_BLUR &&
                effect.kind != PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW)
                return implementation_->fail(scene_build_error::invalid_argument);
        }
    }
    if (implementation_->stack_depth >=
            PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH ||
        (materialized && implementation_->materialized_layer_depth >=
            PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS) ||
        implementation_->commands.size() >=
            PROGPU_NATIVE_SCENE_MAX_COMMANDS) {
        return implementation_->fail(scene_build_error::capacity_exceeded);
    }
    try {
        scene_builder_detail::reserve_append(
            implementation_->commands, 1U);
        implementation::command_entry command{};
        command.record.struct_size = sizeof(command.record);
        command.record.kind = PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER;
        command.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        command.record.command_id = implementation_->commands.size() + 1U;
        command.record.state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        command.record.resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        command.payload = copy_bytes(
            std::span<const progpu_native_scene_layer>(&layer, 1U));
        auto& hit_layers = implementation_->source_geometry_hit_layers;
        if (source_geometry && hit_layers.size() == hit_layers.capacity()) {
            hit_layers.reserve(std::max<std::size_t>(16U, hit_layers.size() * 2U));
        }
        if (source_geometry) hit_layers.push_back({implementation_->commands.size(), source_cache,
            source_cache ? *source_content_to_parent : identity_transform(),
            source_effect ? layer.mask_resource_index : PROGPU_NATIVE_SCENE_NO_INDEX});
        implementation_->commands.push_back(std::move(command));
        implementation_->layer_command_indices[implementation_->stack_depth] =
            implementation_->commands.size() - 1U;
        implementation_->stack_kinds[implementation_->stack_depth] =
            materialized ? 3U : 2U;
        ++implementation_->stack_depth;
        implementation_->materialized_layer_depth += materialized ? 1U : 0U;
        implementation_->maximum_stack_depth = std::max(
            implementation_->maximum_stack_depth,
            implementation_->stack_depth);
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

bool semantic_scene_builder::isolate_current_layer() noexcept {
    return prepare_antialiased_clear_layers(0U, true);
}

bool semantic_scene_builder::prepare_antialiased_clear_layers(
    std::uint32_t antialiased_layer_count, bool has_ordinary_owner) noexcept {
    auto& state = *implementation_;
    if (antialiased_layer_count > PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH ||
        (antialiased_layer_count == 0U && !has_ordinary_owner))
        return state.fail(scene_build_error::invalid_argument);
    struct pending_layer final {
        std::uint32_t scope{};
        std::size_t command_index{};
        progpu_native_scene_layer value{};
    };
    std::array<pending_layer, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> pending{};
    const std::uint32_t count = antialiased_layer_count + (has_ordinary_owner ? 1U : 0U);
    if (count > pending.size()) return state.fail(scene_build_error::unbalanced_stack);
    std::uint32_t scope = state.stack_depth;
    for (std::uint32_t i = 0U; i < count; ++i) {
        while (scope != 0U && state.stack_kinds[scope - 1U] == 1U) --scope;
        if (scope == 0U || (state.stack_kinds[scope - 1U] != 2U &&
            state.stack_kinds[scope - 1U] != 3U))
            return state.fail(scene_build_error::unbalanced_stack);
        auto& item = pending[i];
        item.scope = --scope;
        item.command_index = state.layer_command_indices[scope];
        if (item.command_index >= state.commands.size())
            return state.fail(scene_build_error::invalid_state);
        const auto& command = state.commands[item.command_index];
        if (command.record.kind != PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER ||
            command.payload.size() != sizeof(progpu_native_scene_layer))
            return state.fail(scene_build_error::invalid_state);
        std::memcpy(&item.value, command.payload.data(), sizeof(item.value));
        if (i >= antialiased_layer_count) continue;
        // Only the exact clip family emitted by the source hosts is eligible.
        // A regular opacity/effect/mask group is never guessed to be an AA clip.
        const auto& layer = item.value;
        constexpr auto allowed = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND;
        if ((layer.flags & PROGPU_NATIVE_SCENE_LAYER_BOUNDS) == 0U ||
            (layer.flags & ~allowed) != 0U || layer.opacity != 1.0F ||
            layer.blend_mode != PROGPU_NATIVE_BLEND_SRC_OVER ||
            layer.effect_resource_index != PROGPU_NATIVE_SCENE_NO_INDEX ||
            layer.mask_resource_index >= state.resources.size() ||
            layer.content_revision != 0U || layer.composite_revision != 0U ||
            layer.reserved0 != 0U || layer.reserved1 != 0U ||
            state.stack_kinds[scope] != 3U)
            return state.fail(scene_build_error::invalid_argument);
        const auto& resource = state.resources[layer.mask_resource_index];
        if (resource.record.kind != PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK ||
            resource.payload.size() != sizeof(progpu_native_scene_layer_mask))
            return state.fail(scene_build_error::invalid_argument);
        progpu_native_scene_layer_mask mask{};
        std::memcpy(&mask, resource.payload.data(), sizeof(mask));
        const auto identity = identity_transform();
        if (mask.kind != PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE ||
            mask.opacity != 1.0F ||
            (mask.flags & ~PROGPU_NATIVE_SCENE_LAYER_MASK_AXIS_CLIP_AREA) != 0U ||
            std::memcmp(&mask.transform, &identity, sizeof(identity)) != 0 ||
            std::memcmp(&mask.bounds, &layer.bounds, sizeof(layer.bounds)) != 0 ||
            !std::all_of(std::begin(mask.corner_radii_x), std::end(mask.corner_radii_x),
                [](float value) { return value == 0.0F; }) ||
            !std::all_of(std::begin(mask.corner_radii_y), std::end(mask.corner_radii_y),
                [](float value) { return value == 0.0F; }))
            return state.fail(scene_build_error::invalid_argument);
        for (const auto& hit_layer : state.source_geometry_hit_layers)
            if (hit_layer.command_index == item.command_index)
                return state.fail(scene_build_error::invalid_argument);
    }
    if (!has_ordinary_owner) {
        while (scope != 0U && state.stack_kinds[scope - 1U] == 1U) --scope;
        if (scope != 0U) return state.fail(scene_build_error::unbalanced_stack);
    }
    const bool promote_owner = has_ordinary_owner &&
        state.stack_kinds[pending[antialiased_layer_count].scope] == 2U;

    if (promote_owner) {
        const auto& owner = pending[antialiased_layer_count];
        // Count only ancestors before the promoted owner. Open AA children are
        // already included in the historical peak; adding live depth would
        // count them twice. Closed child peaks remain equally authoritative.
        std::uint32_t ancestors = 0U;
        for (std::uint32_t i = 0U; i < owner.scope; ++i)
            ancestors += state.stack_kinds[i] == 3U ? 1U : 0U;
        std::array<std::size_t, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> children{};
        std::array<bool, PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH> materialized_children{};
        std::uint32_t depth = 0U, live = 0U, peak = 0U;
        for (std::size_t index = owner.command_index + 1U; index < state.commands.size(); ++index) {
            const auto& command = state.commands[index];
            if (command.record.kind == PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER) {
                if (depth == children.size() || command.payload.size() != sizeof(progpu_native_scene_layer))
                    return state.fail(scene_build_error::invalid_state);
                progpu_native_scene_layer child{};
                std::memcpy(&child, command.payload.data(), sizeof(child));
                const bool materialized = scene::layer_requires_materialization(child);
                children[depth] = index;
                materialized_children[depth++] = materialized;
                live += materialized ? 1U : 0U;
                peak = std::max(peak, live);
            } else if (command.record.kind == PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER) {
                if (depth == 0U) return state.fail(scene_build_error::invalid_state);
                live -= materialized_children[--depth] ? 1U : 0U;
            }
        }
        std::uint32_t open_child = 0U;
        for (std::uint32_t i = owner.scope + 1U; i < state.stack_depth; ++i) {
            if (state.stack_kinds[i] == 1U) continue;
            if (open_child >= depth || children[open_child++] != state.layer_command_indices[i])
                return state.fail(scene_build_error::invalid_state);
        }
        if (open_child != depth) return state.fail(scene_build_error::invalid_state);
        if (ancestors + 1U + peak > PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS)
            return state.fail(scene_build_error::capacity_exceeded);
    }
    // Publication is allocation-free and begins only after every original
    // scope and historical depth has been checked. No partial background flag.
    for (std::uint32_t i = 0U; i < antialiased_layer_count; ++i) {
        auto& item = pending[i];
        item.value.flags |= PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND;
        std::memcpy(state.commands[item.command_index].payload.data(), &item.value, sizeof(item.value));
    }
    if (promote_owner) {
        auto& owner = pending[antialiased_layer_count];
        owner.value.flags |= PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
        std::memcpy(state.commands[owner.command_index].payload.data(), &owner.value, sizeof(owner.value));
        state.stack_kinds[owner.scope] = 3U;
        ++state.materialized_layer_depth;
    }
    state.error = scene_build_error::none;
    return true;
}

bool semantic_scene_builder::pop_layer() noexcept {
    if (implementation_->stack_depth == 0U) {
        return implementation_->fail(scene_build_error::unbalanced_stack);
    }
    const std::uint8_t kind =
        implementation_->stack_kinds[implementation_->stack_depth - 1U];
    if (kind != 2U && kind != 3U) {
        return implementation_->fail(scene_build_error::unbalanced_stack);
    }
    if (implementation_->commands.size() >=
        PROGPU_NATIVE_SCENE_MAX_COMMANDS) {
        return implementation_->fail(scene_build_error::capacity_exceeded);
    }
    try {
        scene_builder_detail::reserve_append(
            implementation_->commands, 1U);
        implementation::command_entry command{};
        command.record.struct_size = sizeof(command.record);
        command.record.kind = PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER;
        command.record.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
        command.record.command_id = implementation_->commands.size() + 1U;
        command.record.state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        command.record.resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        implementation_->commands.push_back(std::move(command));
        --implementation_->stack_depth;
        implementation_->stack_kinds[implementation_->stack_depth] = 0U;
        implementation_->layer_command_indices[implementation_->stack_depth] = 0U;
        implementation_->materialized_layer_depth -= kind == 3U ? 1U : 0U;
        implementation_->error = scene_build_error::none;
        return true;
    } catch (const std::bad_alloc&) {
        return implementation_->fail(scene_build_error::out_of_memory);
    } catch (...) {
        return implementation_->fail(scene_build_error::invalid_state);
    }
}

} // namespace progpu::native
