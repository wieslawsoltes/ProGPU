#include "progpu_native_dawn.h"
#include "progpu_native_pipeline_key.hpp"
#include "progpu_native_direct2d_scene_submission.hpp"
#include "progpu_native_direct2d_hairline_dpi_fixture.hpp"
#include "progpu_native_clipped_miter_fixture.hpp"
#include "progpu_native_mil_path_join_fixture.hpp"
#include "progpu_native_direct2d_clipped_clear_fixture.hpp"
#include "progpu_native_direct2d_layer_background_fixture.hpp"
#include "progpu_native_direct2d_layer_clear_fixture.hpp"
#include "progpu_native_direct2d_aa_clear_fixture.hpp"
#include "progpu_native_scene_builder.hpp"
#include "progpu_native_semantic_backdrop_scene.hpp"
#include "progpu_native_semantic_color_glyph_scene.hpp"
#include "progpu_native_semantic_coverage_mask_scene.hpp"
#include "progpu_native_semantic_brush_mask_scene.hpp"
#include "progpu_native_semantic_image_scene.hpp"
#include "progpu_native_semantic_state_mask_scene.hpp"
#include "progpu_native_semantic_glyph_sharing_fixture.hpp"
#include "progpu_native_path_fill_fixture.hpp"
#include "progpu_native_path_pixel_mapping_fixture.hpp"
#include "progpu_native_picture_axis_fixture.hpp"
#include "progpu_native_shader_effect_pixel_fixture.hpp"
#include "progpu_native_shader_sampler_pixel_fixture.hpp"
#include "progpu_native_shader_sampler_animation_fixture.hpp"
#include "progpu_native_shader_sampler_transform_fixture.hpp"
#include "progpu_native_shader_drawing_image_fixture.hpp"
#include "progpu_native_shader_visual_brush_fixture.hpp"
#include "progpu_native_shader_bitmap_cache_fixture.hpp"
#include "progpu_native_drawing_image_brush_fixture.hpp"
#include "progpu_native_shader_derivative_pixel_fixture.hpp"
#include "progpu_native_shader_padding_fixture.hpp"
#include "progpu_native_rgb_glyph_scene_fixture.hpp"
#include "progpu_native_rgb_glyph_mask_fixture.hpp"
#include "progpu_native_shader_local_frame_fixture.hpp"
#include "progpu_native_shader_final_sample_fixture.hpp"
#include "progpu_native_shader_affine_fixture.hpp"
#include "progpu_native_shader_source_transform_fixture.hpp"
#include "progpu_native_shader_source_mask_fixture.hpp"
#include "progpu_native_shader_input_opacity_fixture.hpp"
#include "progpu_native_shader_sampled_opacity_fixture.hpp"
#include "progpu_native_target_clear_fixture.hpp"
#include "progpu_native_picture_layer_fixture.hpp"
#include "progpu_native_picture_ownership_fixture.hpp"
#include "progpu_native_direct2d_owned_bitmap_pixels.hpp"
#include "progpu_native_direct2d_scoped_copy_fixture.hpp"
#include "progpu_native_direct2d_scoped_source_copy_fixture.hpp"
#include "progpu_native_direct2d_bitmap_destination_fixture.hpp"
#include "progpu_native_direct2d_prepared_glyph_fixture.hpp"
#include "progpu_native_direct2d_source_path_glyph_fixture.hpp"
#include "progpu_native_direct2d_variable_glyph_fixture.hpp"
#include "progpu_native_direct2d_cff_glyph_fixture.hpp"
#include "progpu_native_direct2d_sideways_glyph_fixture.hpp"
#include "progpu_native_direct2d_cff_contour_origin_fixture.hpp"
#include "progpu_native_direct2d_variable_sideways_glyph_fixture.hpp"
#include "progpu_native_direct2d_gradient_stop_fixture.hpp"
#include "progpu_native_direct2d_compatible_dpi_fixture.hpp"
#include "progpu_native_webscene_advanced_blend_fixture.hpp"
#include "progpu_native_webscene_semantic_effect_fixture.hpp"
#include "progpu_native_webscene_state_mask_fixture.hpp"
#include "progpu_native_webscene_state_mask_media_fixture.hpp"
#if defined(PROGPU_NATIVE_FONT_HINTING)
#include "progpu_native_hinted_glyph_rendering_fixture.hpp"
#include "progpu_native_hinted_paragraph_rendering_fixture.hpp"
#endif
#include "webscene_gpu_provider.h"

#include <webgpu.h>
#define PROGPU_SAMPLER_REFERENCE_DAWN
#include "progpu_native_shader_sampler_gpu_reference.hpp"
#include "progpu_native_unorm_mask_diagnostics.hpp"
#undef PROGPU_SAMPLER_REFERENCE_DAWN

#include <IOSurface/IOSurface.h>
#include <dlfcn.h>
#include <chrono>
#include <array>
#include <condition_variable>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <iterator>
#include <limits>
#include <mutex>
#include <span>
#include <thread>
#include <type_traits>
#include <vector>

namespace {

void require(bool condition, const char* message);

std::vector<std::byte> create_gpu_hit_test_scene_stream(std::uint32_t participation = 0U) {
    progpu::native::semantic_scene_builder builder(796U, 1U + participation);
    progpu_native_hit_test_primitive primitive{};
    primitive.bounds_min = {4.0F, 4.0F};
    primitive.bounds_max = {20.0F, 20.0F};
    primitive.data0 = {4.0F, 4.0F, 20.0F, 20.0F};
    primitive.inverse_transform0 = {1.0F, 0.0F, 0.0F, 0.0F};
    primitive.inverse_transform1 = {0.0F, 1.0F, 0.0F, 0.0F};
    primitive.kind = PROGPU_NATIVE_HIT_TEST_RECTANGLE_FILL;
    primitive.flags = PROGPU_NATIVE_HIT_TEST_VISIBLE |
        PROGPU_NATIVE_HIT_TEST_VISIBLE_TO_INPUT | participation;
    primitive.id = 796;
    primitive.z_index = 2.0F;
    const progpu_native_hit_test_node node{
        {4.0F, 4.0F},
        {20.0F, 20.0F},
        0U,
        0U,
        0U,
        1U};
    constexpr std::uint32_t primitive_index = 0U;
    std::uint32_t resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::vector<std::byte> scene;
    require(builder.add_hit_test_index(
            std::span<const progpu_native_hit_test_primitive>(
                &primitive,
                1U),
            std::span<const progpu_native_hit_test_node>(&node, 1U),
            std::span<const std::uint32_t>(&primitive_index, 1U),
            {},
            resource_index) &&
        resource_index == 0U && builder.build(scene),
        "packaged Dawn GPU hit-test fixture build failed");
    return scene;
}

std::vector<std::byte> create_collapsed_stroke_scene_stream() {
    using progpu::native::semantic_scene_builder;
    semantic_scene_builder builder(797U, 1U);
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    require(builder.add_solid_brush(
        {0.9F, 0.2F, 0.4F, 1.0F}, 1.0F, brush),
        "collapsed-stroke brush recording failed");
    constexpr std::array points{
        progpu_native_point{4.0F, 4.0F},
        progpu_native_point{32.0F, 20.0F},
        progpu_native_point{60.0F, 4.0F}};
    progpu_native_scene_stroke stroke{};
    stroke.struct_size = sizeof(stroke);
    stroke.kind = PROGPU_NATIVE_SCENE_STROKE_POLYLINE;
    stroke.point_count = points.size();
    stroke.color = {0.9F, 0.2F, 0.4F, 1.0F};
    stroke.transform = {0.0F, 0.0F, 0.0F, 1.0F, 32.0F, 24.0F};
    stroke.stroke_thickness = 1.5F;
    stroke.miter_limit = 4.0F;
    stroke.start_cap = PROGPU_NATIVE_STROKE_CAP_ROUND;
    stroke.end_cap = PROGPU_NATIVE_STROKE_CAP_ROUND;
    stroke.line_join = PROGPU_NATIVE_STROKE_JOIN_ROUND;
    stroke.dash_cap = PROGPU_NATIVE_STROKE_CAP_ROUND;
    require(builder.draw_strokes(
        std::span<const progpu_native_scene_stroke>(&stroke, 1U),
        points,
        {},
        std::span<const std::uint32_t>(&brush, 1U),
        {0.0F, 0.0F, 64.0F, 48.0F}),
        "collapsed-stroke draw recording failed");
    std::vector<std::byte> scene;
    require(builder.build(scene), "collapsed-stroke scene build failed");
    return scene;
}

std::vector<std::byte> create_reused_glyph_resource_scene_stream(
    std::uint64_t scene_id = 798U,
    std::uint64_t generation = 1U) {
    using progpu::native::semantic_scene_builder;
    semantic_scene_builder builder(scene_id, generation);
    constexpr std::array segments{
        progpu_native_path_segment{{0.0F, 0.0F}, {8.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{{8.0F, 0.0F}, {8.0F, 8.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{{8.0F, 8.0F}, {0.0F, 8.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{{0.0F, 8.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const progpu_native_scene_glyph_outline outline{
        0U,
        segments.size(),
        0.0F,
        0.0F,
        8.0F,
        8.0F,
        1.0F,
        0.0F};
    std::uint32_t glyph_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
    require(builder.add_glyph_outlines(
        std::span<const progpu_native_scene_glyph_outline>(&outline, 1U),
        segments,
        glyph_resource),
        "reused-glyph fixture resource recording failed");
    const progpu_native_positioned_glyph glyph{
        0U,
        0U,
        {8.0F, 8.0F},
        {1.0F, 0.0F},
        {0.0F, 1.0F},
        {0.2F, 0.8F, 1.0F, 1.0F},
        1.0F,
        0.0F,
        0.0F,
        0.0F};
    for (std::uint32_t index = 0U; index < 3U; ++index) {
        require(builder.draw_glyph_run(
            glyph_resource,
            std::span<const progpu_native_positioned_glyph>(&glyph, 1U),
            {8.0F, 8.0F, 8.0F, 8.0F}),
            "reused-glyph fixture draw recording failed");
    }
    std::vector<std::byte> scene;
    require(builder.build(scene), "reused-glyph fixture build failed");
    return scene;
}

std::vector<std::byte> create_distinct_glyph_resource_scene_stream() {
    using progpu::native::semantic_scene_builder;
    semantic_scene_builder builder(800U, 2U);
    constexpr std::array segments{
        progpu_native_path_segment{{0.0F, 0.0F}, {8.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{{8.0F, 0.0F}, {8.0F, 8.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{{8.0F, 8.0F}, {0.0F, 8.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{{0.0F, 8.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const progpu_native_scene_glyph_outline outline{
        0U,
        segments.size(),
        0.0F,
        0.0F,
        8.0F,
        8.0F,
        1.0F,
        0.0F};
    std::array<std::uint32_t, 2U> glyph_resources{
        PROGPU_NATIVE_SCENE_NO_INDEX,
        PROGPU_NATIVE_SCENE_NO_INDEX};
    for (std::uint32_t index = 0U; index < glyph_resources.size(); ++index) {
        require(builder.add_glyph_outlines(
            std::span<const progpu_native_scene_glyph_outline>(&outline, 1U),
            segments,
            glyph_resources[index]),
            "distinct-glyph fixture resource recording failed");
    }
    require(builder.set_resource_identity(
            glyph_resources[0], 0x800501U, 7U) &&
        builder.set_resource_identity(
            glyph_resources[1], 0x800502U, 8U),
        "distinct-glyph fixture resource identity recording failed");
    const progpu_native_positioned_glyph glyph{
        0U,
        0U,
        {8.0F, 8.0F},
        {1.0F, 0.0F},
        {0.0F, 1.0F},
        {0.2F, 0.8F, 1.0F, 1.0F},
        1.0F,
        0.0F,
        0.0F,
        0.0F};
    for (const std::uint32_t glyph_resource : glyph_resources) {
        require(builder.draw_glyph_run(
            glyph_resource,
            std::span<const progpu_native_positioned_glyph>(&glyph, 1U),
            {8.0F, 8.0F, 8.0F, 8.0F}),
            "distinct-glyph fixture draw recording failed");
    }
    std::vector<std::byte> scene;
    require(builder.build(scene), "distinct-glyph fixture build failed");
    return scene;
}

std::vector<std::byte> create_native_3d_scene_stream() {
    using progpu::native::semantic_scene_builder;
    progpu_native_matrix_4x4 identity{};
    identity.m11 = 1.0F;
    identity.m22 = 1.0F;
    identity.m33 = 1.0F;
    identity.m44 = 1.0F;
    progpu_native_scene_camera_3d camera{};
    camera.struct_size = sizeof(camera);
    camera.projection = identity;
    camera.view = identity;
    camera.camera_position = {0.0F, 0.0F, 2.0F, 0.0F};
    progpu_native_scene_line_3d line{};
    line.struct_size = sizeof(line);
    line.start = {-0.85F, -0.75F, 0.0F, 0.0F};
    line.end = {0.85F, 0.75F, 0.0F, 0.0F};
    line.color = {0.0F, 0.8F, 1.0F, 1.0F};
    line.thickness = 3.0F;
    line.opacity = 1.0F;
    line.transform = identity;
    const std::array vertices{
        progpu_native_scene_mesh_3d_vertex{
            {-0.65F, -0.55F, 0.25F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F}, {0.0F, 1.0F}, 0U, 0U},
        progpu_native_scene_mesh_3d_vertex{
            {0.65F, -0.55F, 0.25F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F}, {1.0F, 1.0F}, 0U, 0U},
        progpu_native_scene_mesh_3d_vertex{
            {0.0F, 0.65F, 0.25F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F}, {0.5F, 0.0F}, 0U, 0U},
        progpu_native_scene_mesh_3d_vertex{
            {-0.65F, -0.55F, 0.25F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F},
            {static_cast<float>(PROGPU_NATIVE_MESH_3D_EDGE_BOUNDARY), 0.0F},
            0U, 0U},
        progpu_native_scene_mesh_3d_vertex{
            {0.65F, -0.55F, 0.25F, 0.0F},
            {0.0F, 0.0F, 0.0F, 0.0F}, {0.0F, 0.0F}, 0U, 0U}};
    constexpr std::array<std::uint32_t, 3U> indices{0U, 1U, 2U};
    progpu_native_scene_mesh_3d mesh{};
    mesh.struct_size = sizeof(mesh);
    mesh.topology = PROGPU_NATIVE_MESH_3D_TRIANGLES;
    mesh.render_mode = PROGPU_NATIVE_MESH_3D_SOLID_WIREFRAME;
    mesh.vertex_count = 3U;
    mesh.index_count = static_cast<std::uint32_t>(indices.size());
    mesh.model_transform = identity;
    mesh.normal_transform = identity;
    mesh.color = {1.0F, 0.2F, 0.5F, 1.0F};
    mesh.light_direction = {0.0F, 0.0F, -1.0F, 0.0F};
    mesh.ambient_color = {0.2F, 0.2F, 0.2F, 1.0F};
    mesh.specular_color = {1.0F, 1.0F, 1.0F, 1.0F};
    mesh.material_ambient = {1.0F, 1.0F, 1.0F, 1.0F};
    mesh.opacity = 1.0F;
    mesh.shading_mode = 1U;
    auto edge_mesh = mesh;
    edge_mesh.flags =
        PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_BOUNDARY |
        PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_SILHOUETTE |
        PROGPU_NATIVE_MESH_3D_EDGE_DISPLAY_OCCLUDED;
    edge_mesh.topology = PROGPU_NATIVE_MESH_3D_EDGE_LIST;
    edge_mesh.vertex_offset = 3U;
    edge_mesh.vertex_count = 2U;
    edge_mesh.index_count = 0U;
    edge_mesh.color = {0.9F, 0.9F, 0.9F, 1.0F};
    edge_mesh.light_direction = {2.0F, 0.8660254F, 5.0F, 3.0F};
    edge_mesh.ambient_color = {0.4F, 0.7F, 0.9F, 0.7F};
    edge_mesh.specular_color = {};
    edge_mesh.material_ambient = {};
    const std::array meshes{mesh, edge_mesh};
    semantic_scene_builder builder(793U, 1U);
    require(builder.draw_meshes_3d(
        meshes,
        vertices, indices, camera, {0.0F, 0.0F, 64.0F, 48.0F}),
        "native retained 3D mesh recording failed");
    require(builder.draw_lines_3d(
        std::span<const progpu_native_scene_line_3d>(&line, 1U),
        camera, {0.0F, 0.0F, 64.0F, 48.0F}),
        "native retained 3D line recording failed");
    std::vector<std::byte> stream;
    require(builder.build(stream), "native retained 3D stream build failed");
    return stream;
}

std::vector<std::byte> create_native_vector_mask_scene_stream() {
    using progpu::native::semantic_scene_builder;
    const auto identity = semantic_scene_builder::identity_transform();
    struct mask_rectangle {
        float x;
        float y;
        float width;
        float height;
    };
    constexpr std::array<mask_rectangle, 5U> rectangles{{
        {120.0F, 30.0F, 400.0F, 300.0F},
        {20.0F, 20.0F, 600.0F, 320.0F},
        {80.0F, 50.0F, 480.0F, 280.0F},
        {140.0F, 80.0F, 360.0F, 220.0F},
        {180.0F, 100.0F, 280.0F, 160.0F}}};
    constexpr mask_rectangle boolean_hole{200.0F, 110.0F, 40.0F, 30.0F};
    constexpr mask_rectangle group_xor_island{
        300.0F, 160.0F, 40.0F, 40.0F};
    std::array<progpu_native_path_segment,
        rectangles.size() * 4U + 8U> segments{};
    std::array<progpu_native_scene_clip_path, rectangles.size()> paths{};
    for (std::size_t index = 0; index < rectangles.size(); ++index) {
        const auto& rectangle = rectangles[index];
        const float right = rectangle.x + rectangle.width;
        const float bottom = rectangle.y + rectangle.height;
        const std::size_t offset = index * 4U;
        segments[offset + 0U] = {{rectangle.x, rectangle.y},
            {right, rectangle.y}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
        segments[offset + 1U] = {{right, rectangle.y},
            {right, bottom}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
        segments[offset + 2U] = {{right, bottom},
            {rectangle.x, bottom}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
        segments[offset + 3U] = {{rectangle.x, bottom},
            {rectangle.x, rectangle.y}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
        paths[index] = {
            offset,
            4U,
            0U,
            0U,
            rectangle.x,
            rectangle.y,
            right,
            bottom,
            identity,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            4U,
            PROGPU_NATIVE_CLIP_INTERSECT,
            0U};
    }
    const std::size_t hole_offset = rectangles.size() * 4U;
    const float hole_right = boolean_hole.x + boolean_hole.width;
    const float hole_bottom = boolean_hole.y + boolean_hole.height;
    segments[hole_offset + 0U] = {{boolean_hole.x, boolean_hole.y},
        {hole_right, boolean_hole.y}, {}, {},
        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    segments[hole_offset + 1U] = {{hole_right, boolean_hole.y},
        {hole_right, hole_bottom}, {}, {},
        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    segments[hole_offset + 2U] = {{hole_right, hole_bottom},
        {boolean_hole.x, hole_bottom}, {}, {},
        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    segments[hole_offset + 3U] = {{boolean_hole.x, hole_bottom},
        {boolean_hole.x, boolean_hole.y}, {}, {},
        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    const std::size_t island_offset = hole_offset + 4U;
    const float island_right = group_xor_island.x + group_xor_island.width;
    const float island_bottom = group_xor_island.y + group_xor_island.height;
    segments[island_offset + 0U] = {
        {group_xor_island.x, group_xor_island.y},
        {island_right, group_xor_island.y}, {}, {},
        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    segments[island_offset + 1U] = {
        {island_right, group_xor_island.y},
        {island_right, island_bottom}, {}, {},
        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    segments[island_offset + 2U] = {
        {island_right, island_bottom},
        {group_xor_island.x, island_bottom}, {}, {},
        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    segments[island_offset + 3U] = {
        {group_xor_island.x, island_bottom},
        {group_xor_island.x, group_xor_island.y}, {}, {},
        PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
    std::array<progpu_native_scene_path_boolean_node, 5U> boolean_nodes{};
    boolean_nodes[0].segment_count = 4U;
    boolean_nodes[0].min_x = rectangles[0].x;
    boolean_nodes[0].min_y = rectangles[0].y;
    boolean_nodes[0].max_x = rectangles[0].x + rectangles[0].width;
    boolean_nodes[0].max_y = rectangles[0].y + rectangles[0].height;
    boolean_nodes[0].kind = PROGPU_NATIVE_PATH_BOOLEAN_LEAF;
    boolean_nodes[1].segment_offset = hole_offset;
    boolean_nodes[1].segment_count = 4U;
    boolean_nodes[1].min_x = boolean_hole.x;
    boolean_nodes[1].min_y = boolean_hole.y;
    boolean_nodes[1].max_x = hole_right;
    boolean_nodes[1].max_y = hole_bottom;
    boolean_nodes[1].kind = PROGPU_NATIVE_PATH_BOOLEAN_LEAF;
    boolean_nodes[2].kind = PROGPU_NATIVE_PATH_BOOLEAN_DIFFERENCE;
    boolean_nodes[3].segment_offset = island_offset;
    boolean_nodes[3].segment_count = 4U;
    boolean_nodes[3].min_x = group_xor_island.x;
    boolean_nodes[3].min_y = group_xor_island.y;
    boolean_nodes[3].max_x = island_right;
    boolean_nodes[3].max_y = island_bottom;
    boolean_nodes[3].kind = PROGPU_NATIVE_PATH_BOOLEAN_LEAF;
    boolean_nodes[4].kind = PROGPU_NATIVE_PATH_BOOLEAN_XOR;
    paths[0].segment_count = segments.size();
    paths[0].boolean_node_count = boolean_nodes.size();
    const progpu_native_analytic_primitive content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        0.0F,
        0.0F,
        640.0F,
        360.0F,
        0.0F,
        0.0F,
        {0.0F, 0.85F, 1.0F, 1.0F},
        identity};
    semantic_scene_builder builder(794U, 1U);
    require(builder.reserve(3U, 4U, 2048U),
        "native vector-mask scene reserve failed");
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t mask = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    require(builder.add_solid_brush(
        {0.0F, 0.85F, 1.0F, 1.0F}, 1.0F, brush),
        "native vector-mask brush recording failed");
    require(builder.add_vector_clip_mask(
        paths,
        segments,
        boolean_nodes,
        1.0F,
        mask),
        "native vector-mask path recording failed");
    auto state = semantic_scene_builder::identity_state();
    state.flags = PROGPU_NATIVE_SCENE_STATE_MASK;
    state.mask_resource_index = mask;
    require(builder.add_state(state, state_index) &&
        builder.save(state_index) &&
        builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(&content, 1U),
            std::span<const std::uint32_t>(&brush, 1U),
            {0.0F, 0.0F, 640.0F, 360.0F}) &&
        builder.restore(),
        "native vector-mask scene recording failed");
    std::vector<std::byte> stream;
    require(builder.build(stream), "native vector-mask stream build failed");
    return stream;
}

using progpu::native::tests::
    create_semantic_advanced_blend_scene_stream;
using progpu::native::tests::create_semantic_backdrop_scene_stream;
using progpu::native::tests::create_semantic_color_glyph_scene_stream;
using progpu::native::tests::create_semantic_coverage_mask_scene_stream;
using progpu::native::tests::create_semantic_brush_mask_scene_stream;
using progpu::native::tests::create_semantic_composite_geometry_mask_scene_stream;
using progpu::native::tests::create_semantic_picture_mask_scene_stream;
using progpu::native::tests::create_semantic_image_patch_scene_stream;
using progpu::native::tests::
    create_semantic_state_mask_chain_media_scene_stream;
using progpu::native::tests::create_semantic_state_mask_media_scene_stream;
using progpu::native::tests::create_semantic_state_mask_scene_stream;
using progpu::native::tests::
    create_semantic_masked_effect_layer_scene_stream;
using progpu::native::tests::create_semantic_root_effect_layer_scene_stream;
using progpu::native::tests::verify_semantic_advanced_blend_scene;
using progpu::native::tests::verify_semantic_masked_effect_layer_scene;
using progpu::native::tests::verify_semantic_state_mask_scene;
using progpu::native::tests::verify_semantic_state_mask_media_scene;

[[noreturn]] void fail(const char* message) {
    std::fprintf(stderr, "ProGPU WebScene provider integration failed: %s\n",
        message);
    std::abort();
}

void require(bool condition, const char* message) {
    if (!condition) {
        fail(message);
    }
}

void verify_direct_image_sampler_contract(
    progpu_native_engine* engine,
    WGPUTextureView target_view) {
    constexpr std::array<std::uint8_t, 16U> pixels{
        255U, 0U, 0U, 255U,
        0U, 255U, 0U, 255U,
        0U, 0U, 255U, 255U,
        255U, 255U, 255U, 255U};
    progpu_native_image_frame frame{};
    frame.struct_size = sizeof(frame);
    frame.width = 64U;
    frame.height = 48U;
    frame.dpi_scale = 1.0F;
    frame.target_view = reinterpret_cast<std::uintptr_t>(target_view);
    frame.clear_color = {0.01F, 0.02F, 0.03F, 1.0F};
    frame.rgba_pixels = pixels.data();
    frame.pixel_bytes = pixels.size();
    frame.image_width = 2U;
    frame.image_height = 2U;
    frame.row_bytes = 8U;
    frame.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR_MIPMAP;
    frame.image_revision = 1U;
    frame.content_revision = 1U;
    frame.source_rect = {0.0F, 0.0F, 2.0F, 2.0F};
    frame.destination_rect = {4.0F, 4.0F, 56.0F, 40.0F};
    frame.transform = {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    frame.opacity = 1.0F;
    frame.cubic_c = 0.5F;
    frame.max_anisotropy = 8U;
    progpu_native_image_frame_metrics metrics{};
    metrics.struct_size = sizeof(metrics);
    require(progpu_native_engine_render_image(engine, &frame, &metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        metrics.draw_call_count == 1U &&
        metrics.vertex_upload_bytes != 0U &&
        metrics.texture_upload_bytes == pixels.size() &&
        metrics.payload_hash != 0U,
        "direct image mipmap/anisotropic sampling failed");
    const std::uint64_t mipmap_hash = metrics.payload_hash;

    metrics = {};
    metrics.struct_size = sizeof(metrics);
    require(progpu_native_engine_render_image(engine, &frame, &metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        metrics.vertex_upload_bytes == 0U &&
        metrics.texture_upload_bytes == 0U &&
        metrics.payload_hash == mipmap_hash,
        "stable direct image sampling rebuilt retained payload");

    frame.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_CUBIC;
    frame.content_revision = 2U;
    frame.cubic_b = 1.0F / 3.0F;
    frame.cubic_c = 1.0F / 3.0F;
    frame.max_anisotropy = 1U;
    metrics = {};
    metrics.struct_size = sizeof(metrics);
    require(progpu_native_engine_render_image(engine, &frame, &metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        metrics.vertex_upload_bytes != 0U &&
        metrics.texture_upload_bytes == 0U &&
        metrics.payload_hash != mipmap_hash,
        "direct image cubic sampling coefficients were not retained");

    frame.struct_size = static_cast<std::uint32_t>(
        offsetof(progpu_native_image_frame, draw_state) +
        sizeof(frame.draw_state));
    frame.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
    frame.content_revision = 3U;
    metrics = {};
    metrics.struct_size = sizeof(metrics);
    require(progpu_native_engine_render_image(engine, &frame, &metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS,
        "legacy direct image frame ABI was not accepted");

    frame.struct_size += sizeof(float);
    require(progpu_native_engine_render_image(engine, &frame, &metrics) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "partial direct image sampler extension did not fail closed");

    frame.struct_size = sizeof(frame);
    frame.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
    frame.max_anisotropy = 2U;
    require(progpu_native_engine_render_image(engine, &frame, &metrics) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "anisotropy on a non-mipmap direct image did not fail closed");

    frame.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_CUBIC;
    frame.max_anisotropy = 1U;
    frame.cubic_b = std::numeric_limits<float>::quiet_NaN();
    require(progpu_native_engine_render_image(engine, &frame, &metrics) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "non-finite direct image cubic coefficients did not fail closed");

    frame.cubic_b = 0.0F;
    frame.sampling = 11U;
    require(progpu_native_engine_render_image(engine, &frame, &metrics) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "unknown direct image sampling did not fail closed");
}

using semantic_scene_stream = std::array<std::byte, 200U>;

semantic_scene_stream create_semantic_scene_stream(
    std::uint64_t scene_generation,
    std::uint64_t resource_generation) {
    semantic_scene_stream stream{};
    progpu_native_scene_header header{};
    header.struct_size = sizeof(header);
    header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    header.total_size = static_cast<std::uint32_t>(stream.size());
    header.scene_id = 91U;
    header.generation = scene_generation;
    header.command_offset = 80U;
    header.command_count = 1U;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.resource_offset = 144U;
    header.resource_count = 1U;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.arena_offset = 192U;
    header.arena_size = 8U;
    std::memcpy(stream.data(), &header, sizeof(header));

    progpu_native_scene_command command{};
    command.struct_size = sizeof(command);
    command.kind = PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC;
    command.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
    command.command_id = 11U;
    command.state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    command.resource_index = 0U;
    command.bounds_width = 64.0F;
    command.bounds_height = 48.0F;
    std::memcpy(stream.data() + header.command_offset,
        &command, sizeof(command));

    progpu_native_scene_resource resource{};
    resource.struct_size = sizeof(resource);
    resource.kind = PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH;
    resource.flags = PROGPU_NATIVE_SCENE_RECORD_REQUIRED;
    resource.resource_id = 21U;
    resource.generation = resource_generation;
    resource.payload_offset = header.arena_offset;
    resource.payload_size = header.arena_size;
    std::memcpy(stream.data() + header.resource_offset,
        &resource, sizeof(resource));
    stream[header.arena_offset] = std::byte{0x5a};
    return stream;
}

template<typename T>
std::uint32_t append_scene_payload(
    std::vector<std::byte>& stream,
    const T* values,
    std::size_t count) {
    const std::size_t aligned_size = (stream.size() + 7U) & ~7U;
    stream.resize(aligned_size);
    const std::uint32_t offset = static_cast<std::uint32_t>(stream.size());
    const std::size_t byte_count = sizeof(T) * count;
    const auto* source = reinterpret_cast<const std::byte*>(values);
    stream.insert(stream.end(), source, source + byte_count);
    return offset;
}

std::vector<std::byte> create_renderable_semantic_scene_stream(
    std::uint64_t generation) {
    constexpr std::uint32_t command_count = 12U;
    constexpr std::uint32_t resource_count = 12U;
    constexpr std::uint32_t command_offset =
        sizeof(progpu_native_scene_header);
    constexpr std::uint32_t resource_offset = command_offset +
        command_count * sizeof(progpu_native_scene_command);
    constexpr std::uint32_t arena_offset = resource_offset +
        resource_count * sizeof(progpu_native_scene_resource);
    std::vector<std::byte> stream(arena_offset);
    const progpu_native_affine_2d identity{
        1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};

    const progpu_native_analytic_primitive analytic{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        4.0F,
        4.0F,
        12.0F,
        12.0F,
        0.0F,
        0.0F,
        {1.0F, 0.0F, 0.0F, 1.0F},
        identity};
    const std::uint32_t analytic_offset = append_scene_payload(
        stream, &analytic, 1U);
    const progpu_native_analytic_primitive second_analytic{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        4.0F,
        4.0F,
        12.0F,
        12.0F,
        0.0F,
        0.0F,
        {0.0F, 1.0F, 1.0F, 1.0F},
        identity};
    const std::uint32_t second_analytic_offset = append_scene_payload(
        stream, &second_analytic, 1U);
    const progpu_native_geometry_primitive geometry{
        PROGPU_NATIVE_GEOMETRY_LINE,
        0U,
        {4.0F, 42.0F},
        {60.0F, 42.0F},
        {},
        {},
        3.0F,
        0.0F,
        {0.15F, 0.45F, 1.0F, 1.0F},
        identity};
    const std::uint32_t geometry_offset = append_scene_payload(
        stream, &geometry, 1U);

    const progpu_native_path_segment path_segments[]{
        {{0.0F, 0.0F}, {12.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        {{12.0F, 0.0F}, {12.0F, 12.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        {{12.0F, 12.0F}, {0.0F, 12.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        {{0.0F, 12.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}
    };
    const progpu_native_scene_path_fill path{
        0U,
        std::size(path_segments),
        0U,
        0U,
        0.0F,
        0.0F,
        12.0F,
        12.0F,
        {0.0F, 1.0F, 0.0F, 1.0F},
        {1.0F, 0.0F, 0.0F, 1.0F, 20.0F, 4.0F},
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        4U};
    const std::uint32_t path_offset = append_scene_payload(
        stream, &path, 1U);
    const std::uint32_t path_segment_offset = append_scene_payload(
        stream, path_segments, std::size(path_segments));
    progpu_native_scene_path_fill second_path = path;
    second_path.color = {1.0F, 0.0F, 1.0F, 1.0F};
    second_path.transform.m31 = 20.0F;
    second_path.transform.m32 = 4.0F;
    const std::uint32_t second_path_offset = append_scene_payload(
        stream, &second_path, 1U);
    const std::uint32_t second_path_segment_offset = append_scene_payload(
        stream, path_segments, std::size(path_segments));

    const progpu_native_scene_glyph_outline outline{
        0U,
        std::size(path_segments),
        0.0F,
        0.0F,
        12.0F,
        12.0F,
        1.0F,
        0.0F};
    const std::uint32_t outline_offset = append_scene_payload(
        stream, &outline, 1U);
    const std::uint32_t outline_segment_offset = append_scene_payload(
        stream, path_segments, std::size(path_segments));
    const progpu_native_positioned_glyph glyph{
        0U,
        0U,
        {36.0F, 18.0F},
        {1.0F, 0.0F},
        {0.0F, 1.0F},
        {0.0F, 0.0F, 1.0F, 1.0F},
        1.0F,
        0.0F,
        0.0F,
        0.0F};
    const progpu_native_scene_glyph_draw glyph_draw{
        sizeof(progpu_native_scene_glyph_draw), 10U, 0U, 1U, 0U, 0U};
    const std::uint32_t glyph_offset = append_scene_payload(
        stream, &glyph_draw, 1U);
    append_scene_payload(stream, &glyph, 1U);
    const std::uint32_t second_outline_offset = append_scene_payload(
        stream, &outline, 1U);
    const std::uint32_t second_outline_segment_offset = append_scene_payload(
        stream, path_segments, std::size(path_segments));
    progpu_native_positioned_glyph second_glyph = glyph;
    second_glyph.position.y = 18.0F;
    second_glyph.color = {1.0F, 0.5F, 0.0F, 1.0F};
    const std::uint32_t second_glyph_offset = append_scene_payload(
        stream, &glyph_draw, 1U);
    append_scene_payload(stream, &second_glyph, 1U);
    const progpu_native_scene_text_style text_style{
        {1.0F, 0.15F, 0.05F, 0.9F},
        PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE,
        0U,
        0U,
        0U};
    const std::uint32_t text_style_offset = append_scene_payload(
        stream, &text_style, 1U);

    const std::array<std::uint8_t, 16U> image_pixels{
        255U, 255U, 0U, 255U, 255U, 255U, 0U, 255U,
        255U, 255U, 0U, 255U, 255U, 255U, 0U, 255U};
    const std::uint32_t image_offset = append_scene_payload(
        stream, image_pixels.data(), image_pixels.size());
    const progpu_native_scene_image_draw image{
        sizeof(progpu_native_scene_image_draw),
        PROGPU_NATIVE_SCENE_IMAGE_EFFECT,
        2U,
        2U,
        8U,
        PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST,
        {0.0F, 0.0F, 2.0F, 2.0F},
        {50.0F, 4.0F, 10.0F, 12.0F},
        identity,
        1.0F,
        0U};
    const std::uint32_t image_draw_offset = append_scene_payload(
        stream, &image, 1U);
    const progpu_native_scene_image_effect image_effect{
        {}, {}, {}, {}, {},
        {0.0F, 1.0F, 1.0F, 0.0F},
        {0.0F, 0.0F, 0.75F, 1.0F},
        {2.0F, 2.0F, 0.0F, 0.0F},
        {}, {}, {}, {}, {}, {}, {}, {}, {}, {},
        sizeof(progpu_native_scene_image_effect), 0U, 0U, 0U};
    append_scene_payload(stream, &image_effect, 1U);
    const std::array<std::uint8_t, 16U> second_image_pixels{
        255U, 0U, 0U, 255U, 0U, 255U, 0U, 255U,
        0U, 0U, 255U, 255U, 255U, 255U, 255U, 255U};
    const std::uint32_t second_image_offset = append_scene_payload(
        stream, second_image_pixels.data(), second_image_pixels.size());
    progpu_native_scene_image_draw second_image = image;
    second_image.flags = PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX;
    second_image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_CUBIC;
    second_image.destination_rect.y = 4.0F;
    const std::uint32_t second_image_draw_offset = append_scene_payload(
        stream, &second_image, 1U);
    const progpu_native_scene_image_sampling_options second_sampling{
        sizeof(progpu_native_scene_image_sampling_options),
        0U,
        1.0F / 3.0F,
        1.0F / 3.0F};
    append_scene_payload(stream, &second_sampling, 1U);
    const progpu_native_scene_image_color_matrix second_color_matrix{
        sizeof(progpu_native_scene_image_color_matrix),
        0U,
        {0.2126F, 0.7152F, 0.0722F, 0.0F},
        {0.2126F, 0.7152F, 0.0722F, 0.0F},
        {0.2126F, 0.7152F, 0.0722F, 0.0F},
        {0.0F, 0.0F, 0.0F, 1.0F},
        {0.0F, 0.0F, 0.0F, 0.0F},
        {0U, 0U}};
    append_scene_payload(stream, &second_color_matrix, 1U);
    const progpu_native_scene_state second_row_state{
        sizeof(progpu_native_scene_state),
        PROGPU_NATIVE_SCENE_STATE_CLIP_RECT,
        {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 20.0F},
        0.5F,
        0U,
        {8.0F, 20.0F, 48.0F, 16.0F},
        0U,
        0U};
    const std::uint32_t second_row_state_offset = append_scene_payload(
        stream, &second_row_state, 1U);
    const progpu_native_scene_state empty_clip_state{
        sizeof(progpu_native_scene_state),
        PROGPU_NATIVE_SCENE_STATE_CLIP_RECT,
        identity,
        1.0F,
        0U,
        {},
        0U,
        0U};
    const std::uint32_t empty_clip_state_offset = append_scene_payload(
        stream, &empty_clip_state, 1U);

    progpu_native_scene_header header{};
    header.struct_size = sizeof(header);
    header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    header.total_size = static_cast<std::uint32_t>(stream.size());
    header.scene_id = 91U;
    header.generation = generation;
    header.command_offset = command_offset;
    header.command_count = command_count;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.resource_offset = resource_offset;
    header.resource_count = resource_count;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.arena_offset = arena_offset;
    header.arena_size = header.total_size - arena_offset;
    std::memcpy(stream.data(), &header, sizeof(header));

    const progpu_native_scene_resource resources[]{
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 101U, 1U,
            analytic_offset, sizeof(analytic), 0U, 0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_PATH_BATCH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 102U, 1U,
            path_offset, sizeof(path), path_segment_offset,
            sizeof(path_segments)},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 103U, 1U,
            outline_offset, sizeof(outline), outline_segment_offset,
            sizeof(path_segments)},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_IMAGE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 104U, 1U,
            image_offset, image_pixels.size(), 0U, 0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 105U, 1U,
            second_analytic_offset, sizeof(second_analytic), 0U, 0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_PATH_BATCH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 106U, 1U,
            second_path_offset, sizeof(second_path),
            second_path_segment_offset, sizeof(path_segments)},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 107U, 1U,
            second_outline_offset, sizeof(outline),
            second_outline_segment_offset, sizeof(path_segments)},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_IMAGE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 108U, 1U,
            second_image_offset, second_image_pixels.size(), 0U, 0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_STATE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 109U, 1U,
            second_row_state_offset, sizeof(second_row_state), 0U, 0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_STATE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 110U, 1U,
            empty_clip_state_offset, sizeof(empty_clip_state), 0U, 0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_TEXT_STYLE_TABLE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 111U, 1U,
            text_style_offset, sizeof(text_style), 0U, 0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_GEOMETRY_BATCH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 112U, 1U,
            geometry_offset, sizeof(geometry), 0U, 0U}
    };
    std::memcpy(
        stream.data() + resource_offset,
        resources,
        sizeof(resources));

    const progpu_native_scene_command commands[]{
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 201U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 0U, 0U, 0U,
            4.0F, 4.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 202U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 1U, 0U, 0U,
            20.0F, 4.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED |
                PROGPU_NATIVE_SCENE_GLYPH_STYLED, 0U, 203U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 2U,
            glyph_offset, sizeof(glyph_draw) + sizeof(glyph),
            36.0F, 4.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 204U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 3U,
            image_draw_offset, sizeof(image) + sizeof(image_effect),
            50.0F, 4.0F, 10.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_SAVE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 205U,
            8U, PROGPU_NATIVE_SCENE_NO_INDEX, 0U, 0U,
            0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 206U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 5U, 0U, 0U,
            20.0F, 24.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED |
                PROGPU_NATIVE_SCENE_GLYPH_STYLED, 0U, 207U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 2U,
            second_glyph_offset, sizeof(glyph_draw) + sizeof(second_glyph),
            36.0F, 24.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 208U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 7U,
            second_image_draw_offset,
            sizeof(second_image) + sizeof(second_sampling) +
                sizeof(second_color_matrix),
            50.0F, 24.0F, 10.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 209U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 4U, 0U, 0U,
            4.0F, 24.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 210U,
            9U, 0U, 0U, 0U,
            4.0F, 4.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_RESTORE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 211U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_GEOMETRY,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 212U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 11U, 0U, 0U,
            4.0F, 40.0F, 56.0F, 4.0F, 0U, 0U}
    };
    std::memcpy(
        stream.data() + command_offset,
        commands,
        sizeof(commands));
    return stream;
}

std::vector<std::byte> create_over_budget_semantic_scene_stream() {
    // Emit a structurally valid scene whose aggregate compiled vertex bytes
    // exceed semantic::max_vertex_bytes (512 MiB): 2048 commands * 2048
    // analytic primitives * (4 * 56 B) = 939,524,096 B > 536,870,912 B.
    constexpr std::uint32_t command_count = 2048U;
    constexpr std::uint32_t primitive_count = 2048U;
    constexpr std::uint32_t command_offset =
        sizeof(progpu_native_scene_header);
    constexpr std::uint32_t resource_offset = command_offset +
        command_count * sizeof(progpu_native_scene_command);
    constexpr std::uint32_t arena_offset = resource_offset +
        sizeof(progpu_native_scene_resource);
    std::vector<std::byte> stream(arena_offset);
    const progpu_native_analytic_primitive analytic{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        4.0F,
        4.0F,
        12.0F,
        12.0F,
        0.0F,
        0.0F,
        {1.0F, 0.0F, 0.0F, 1.0F},
        {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F}};
    std::vector<progpu_native_analytic_primitive> analytics(
        primitive_count, analytic);
    const std::uint32_t analytic_offset = append_scene_payload(
        stream, analytics.data(), analytics.size());

    progpu_native_scene_header header{};
    header.struct_size = sizeof(header);
    header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    header.total_size = static_cast<std::uint32_t>(stream.size());
    header.scene_id = 92U;
    header.generation = 1U;
    header.command_offset = command_offset;
    header.command_count = command_count;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.resource_offset = resource_offset;
    header.resource_count = 1U;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.arena_offset = arena_offset;
    header.arena_size = header.total_size - arena_offset;
    std::memcpy(stream.data(), &header, sizeof(header));

    const progpu_native_scene_resource resource{
        sizeof(progpu_native_scene_resource),
        PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH,
        PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
        0U,
        301U,
        1U,
        analytic_offset,
        static_cast<std::uint32_t>(
            analytics.size() * sizeof(progpu_native_analytic_primitive)),
        0U,
        0U};
    std::memcpy(
        stream.data() + resource_offset,
        &resource,
        sizeof(resource));

    for (std::uint32_t index = 0U; index < command_count; ++index) {
        const progpu_native_scene_command command{
            sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
            0U,
            401U + index,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            0U,
            0U,
            0U,
            4.0F,
            4.0F,
            12.0F,
            12.0F,
            0U,
            0U};
        std::memcpy(
            stream.data() + command_offset +
                index * sizeof(progpu_native_scene_command),
            &command,
            sizeof(command));
    }
    return stream;
}

std::vector<std::byte> create_semantic_layer_scene_stream() {
    constexpr std::uint32_t command_count = 2U;
    constexpr std::uint32_t command_offset =
        sizeof(progpu_native_scene_header);
    constexpr std::uint32_t resource_offset = command_offset +
        command_count * sizeof(progpu_native_scene_command);
    constexpr std::uint32_t arena_offset = resource_offset;
    std::vector<std::byte> stream(arena_offset);

    const progpu_native_scene_layer layer{
        sizeof(progpu_native_scene_layer),
        PROGPU_NATIVE_SCENE_LAYER_BACKDROP |
            PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION,
        {},
        0.5F,
        PROGPU_NATIVE_BLEND_OVERLAY,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        11U,
        13U,
        0U,
        0U};
    const std::uint32_t layer_offset = append_scene_payload(
        stream, &layer, 1U);

    progpu_native_scene_header header{};
    header.struct_size = sizeof(header);
    header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    header.total_size = static_cast<std::uint32_t>(stream.size());
    header.scene_id = 93U;
    header.generation = 1U;
    header.command_offset = command_offset;
    header.command_count = command_count;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.resource_offset = resource_offset;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.arena_offset = arena_offset;
    header.arena_size = header.total_size - arena_offset;
    std::memcpy(stream.data(), &header, sizeof(header));

    const progpu_native_scene_command commands[]{
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 1U,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            layer_offset, sizeof(layer),
            0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 2U,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U}
    };
    std::memcpy(
        stream.data() + command_offset,
        commands,
        sizeof(commands));
    return stream;
}

std::vector<std::byte> create_semantic_retained_cache_scene_stream(
    std::uint64_t generation,
    std::uint64_t content_revision,
    float sibling_blue,
    float cached_green) {
    constexpr std::uint64_t scene_id = 1093U;
    constexpr std::uint64_t cache_identity = 7001U;
    constexpr std::uint32_t command_count = 4U;
    constexpr std::uint32_t resource_count = 2U;
    constexpr std::uint32_t command_offset =
        sizeof(progpu_native_scene_header);
    constexpr std::uint32_t resource_offset = command_offset +
        command_count * sizeof(progpu_native_scene_command);
    constexpr std::uint32_t arena_offset = resource_offset +
        resource_count * sizeof(progpu_native_scene_resource);
    std::vector<std::byte> stream(arena_offset);

    const progpu_native_affine_2d identity{
        1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    const progpu_native_analytic_primitive sibling{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        2.0F,
        2.0F,
        10.0F,
        10.0F,
        0.0F,
        0.0F,
        {0.1F, 0.2F, sibling_blue, 1.0F},
        identity};
    const progpu_native_analytic_primitive cached_content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        20.0F,
        12.0F,
        24.0F,
        18.0F,
        0.0F,
        0.0F,
        {0.2F, cached_green, 0.3F, 1.0F},
        identity};
    const std::uint32_t sibling_offset = append_scene_payload(
        stream,
        &sibling,
        1U);
    const std::uint32_t cached_content_offset = append_scene_payload(
        stream,
        &cached_content,
        1U);
    const progpu_native_scene_layer cache_layer{
        sizeof(progpu_native_scene_layer),
        PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT,
        {16.0F, 8.0F, 32.0F, 24.0F},
        1.0F,
        PROGPU_NATIVE_BLEND_SRC_OVER,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        content_revision,
        cache_identity,
        0U,
        0U};
    const std::uint32_t cache_layer_offset = append_scene_payload(
        stream,
        &cache_layer,
        1U);

    progpu_native_scene_header header{};
    header.struct_size = sizeof(header);
    header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    header.total_size = static_cast<std::uint32_t>(stream.size());
    header.scene_id = scene_id;
    header.generation = generation;
    header.command_offset = command_offset;
    header.command_count = command_count;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.resource_offset = resource_offset;
    header.resource_count = resource_count;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.arena_offset = arena_offset;
    header.arena_size = header.total_size - arena_offset;
    std::memcpy(stream.data(), &header, sizeof(header));

    const progpu_native_scene_resource resources[]{
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
            0U,
            7101U,
            generation,
            sibling_offset,
            sizeof(sibling),
            0U,
            0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
            0U,
            7102U,
            content_revision,
            cached_content_offset,
            sizeof(cached_content),
            0U,
            0U}
    };
    std::memcpy(
        stream.data() + resource_offset,
        resources,
        sizeof(resources));

    const progpu_native_scene_command commands[]{
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
            0U,
            7201U,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            0U,
            0U,
            0U,
            2.0F,
            2.0F,
            10.0F,
            10.0F,
            0U,
            0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
            0U,
            7202U,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            cache_layer_offset,
            sizeof(cache_layer),
            16.0F,
            8.0F,
            32.0F,
            24.0F,
            0U,
            0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
            0U,
            7203U,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            1U,
            0U,
            0U,
            20.0F,
            12.0F,
            24.0F,
            18.0F,
            0U,
            0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
            0U,
            7204U,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            0U,
            0U,
            16.0F,
            8.0F,
            32.0F,
            24.0F,
            0U,
            0U}
    };
    std::memcpy(
        stream.data() + command_offset,
        commands,
        sizeof(commands));
    return stream;
}

std::vector<std::byte> create_semantic_local_retained_cache_scene_stream(
    std::uint64_t generation,
    std::uint64_t content_revision,
    float outer_offset_x,
    float raster_scale,
    bool composite_clip = false,
    bool nearest_sampling = false,
    bool fant_sampling = false) {
    constexpr std::uint64_t scene_id = 1094U;
    constexpr std::uint64_t cache_identity = 7002U;
    constexpr std::uint32_t command_count = 5U;
    constexpr std::uint32_t resource_count = 3U;
    constexpr std::uint32_t command_offset =
        sizeof(progpu_native_scene_header);
    constexpr std::uint32_t resource_offset = command_offset +
        command_count * sizeof(progpu_native_scene_command);
    constexpr std::uint32_t arena_offset = resource_offset +
        resource_count * sizeof(progpu_native_scene_resource);
    std::vector<std::byte> stream(arena_offset);

    const progpu_native_affine_2d identity{
        1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    const progpu_native_analytic_primitive cached_content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        4.0F,
        6.0F,
        24.0F,
        18.0F,
        0.0F,
        0.0F,
        {0.2F, 0.7F, 0.3F, 1.0F},
        identity};
    progpu_native_scene_state composite_state{};
    composite_state.struct_size = sizeof(composite_state);
    composite_state.transform = {
        1.0F / raster_scale,
        0.0F,
        0.0F,
        1.0F / raster_scale,
        4.0F + outer_offset_x,
        6.0F};
    composite_state.opacity = 1.0F;
    if (composite_clip) {
        composite_state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
        composite_state.clip_rect = {
            4.0F + outer_offset_x,
            6.0F,
            12.0F,
            18.0F};
    }
    progpu_native_scene_state raster_state{};
    raster_state.struct_size = sizeof(raster_state);
    raster_state.transform = {
        raster_scale,
        0.0F,
        0.0F,
        raster_scale,
        -4.0F * raster_scale,
        -6.0F * raster_scale};
    raster_state.opacity = 1.0F;
    const std::uint32_t content_offset = append_scene_payload(
        stream, &cached_content, 1U);
    const std::uint32_t composite_state_offset = append_scene_payload(
        stream, &composite_state, 1U);
    const std::uint32_t raster_state_offset = append_scene_payload(
        stream, &raster_state, 1U);
    const progpu_native_scene_layer cache_layer{
        sizeof(progpu_native_scene_layer),
        PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT |
            PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE |
            (nearest_sampling
                ? static_cast<std::uint32_t>(
                    PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST)
                : 0U) |
            (fant_sampling
                ? static_cast<std::uint32_t>(
                    PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT)
                : 0U),
        {0.0F, 0.0F, 24.0F * raster_scale, 18.0F * raster_scale},
        1.0F,
        PROGPU_NATIVE_BLEND_SRC_OVER,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        content_revision,
        cache_identity,
        1U,
        0U};
    const std::uint32_t cache_layer_offset = append_scene_payload(
        stream, &cache_layer, 1U);

    progpu_native_scene_header header{};
    header.struct_size = sizeof(header);
    header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    header.total_size = static_cast<std::uint32_t>(stream.size());
    header.scene_id = scene_id;
    header.generation = generation;
    header.command_offset = command_offset;
    header.command_count = command_count;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.resource_offset = resource_offset;
    header.resource_count = resource_count;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.arena_offset = arena_offset;
    header.arena_size = header.total_size - arena_offset;
    std::memcpy(stream.data(), &header, sizeof(header));

    const progpu_native_scene_resource resources[]{
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U,
            7111U, content_revision, content_offset,
            sizeof(cached_content), 0U, 0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_STATE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U,
            7112U, generation, composite_state_offset,
            sizeof(composite_state), 0U, 0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_STATE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U,
            7113U, content_revision, raster_state_offset,
            sizeof(raster_state), 0U, 0U}
    };
    std::memcpy(
        stream.data() + resource_offset,
        resources,
        sizeof(resources));

    const progpu_native_scene_command commands[]{
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 7211U,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            cache_layer_offset, sizeof(cache_layer),
            0.0F, 0.0F, 24.0F * raster_scale, 18.0F * raster_scale,
            0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_SAVE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 7212U,
            2U, PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 7213U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 0U,
            0U, 0U, 0.0F, 0.0F,
            24.0F * raster_scale, 18.0F * raster_scale, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_RESTORE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 7214U,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 7215U,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F,
            24.0F * raster_scale, 18.0F * raster_scale, 0U, 0U}
    };
    std::memcpy(
        stream.data() + command_offset,
        commands,
        sizeof(commands));
    return stream;
}

std::vector<std::byte>
create_semantic_local_retained_cache_brush_mask_scene_stream(
    std::uint64_t generation,
    std::uint64_t content_revision,
    float mask_opacity) {
    using progpu::native::semantic_scene_builder;
    semantic_scene_builder builder(1095U, generation);

    auto composite_state = semantic_scene_builder::identity_state();
    composite_state.transform.m31 = 36.0F;
    composite_state.transform.m32 = 6.0F;
    std::uint32_t composite_state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    require(builder.add_state(composite_state, composite_state_index),
        "local cache mask composite-state recording failed");

    auto raster_state = semantic_scene_builder::identity_state();
    std::uint32_t raster_state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    require(builder.add_state(raster_state, raster_state_index),
        "local cache mask raster-state recording failed");

    progpu_native_scene_brush brush{};
    brush.type = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT;
    brush.opacity = mask_opacity;
    brush.start_point = {36.0F, 6.0F};
    brush.end_point = {60.0F, 6.0F};
    brush.stop_count = 2U;
    brush.spread_method = PROGPU_NATIVE_SCENE_GRADIENT_PAD;
    brush.color_interpolation_mode =
        PROGPU_NATIVE_SCENE_GRADIENT_INTERPOLATE_SRGB;
    brush.coordinate_transform0[0] = 1.0F;
    brush.coordinate_transform1[1] = 1.0F;
    const std::array stops{
        progpu_native_scene_gradient_stop{
            {1.0F, 1.0F, 1.0F, 0.0F}, 0.0F, 0U, 0U, 0U},
        progpu_native_scene_gradient_stop{
            {1.0F, 1.0F, 1.0F, 1.0F}, 1.0F, 0U, 0U, 0U}};
    progpu_native_scene_layer_brush_mask mask{};
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH;
    mask.gradient_stop_count = static_cast<std::uint32_t>(stops.size());
    mask.bounds = {36.0F, 6.0F, 24.0F, 18.0F};
    mask.transform = semantic_scene_builder::identity_transform();
    mask.opacity = 1.0F;
    mask.brush = brush;
    std::uint32_t mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    require(builder.add_brush_mask(mask, stops, mask_resource_index),
        "local cache brush-mask recording failed");

    progpu_native_scene_layer layer{};
    layer.struct_size = sizeof(layer);
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE;
    layer.bounds = {0.0F, 0.0F, 24.0F, 18.0F};
    layer.opacity = 1.0F;
    layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    layer.mask_resource_index = mask_resource_index;
    layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    layer.content_revision = content_revision;
    layer.composite_revision = 7003U;
    layer.reserved0 = composite_state_index;
    require(builder.push_layer(layer),
        "local cache masked-layer recording failed");
    require(builder.save(raster_state_index),
        "local cache mask raster save failed");
    const progpu_native_analytic_primitive content{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        0.0F,
        0.0F,
        24.0F,
        18.0F,
        0.0F,
        0.0F,
        {0.2F, 0.7F, 0.3F, 1.0F},
        semantic_scene_builder::identity_transform()};
    require(builder.draw_analytic(
        std::span<const progpu_native_analytic_primitive>(&content, 1U),
        {},
        {0.0F, 0.0F, 24.0F, 18.0F}),
        "local cache mask content recording failed");
    require(builder.restore(), "local cache mask raster restore failed");
    require(builder.pop_layer(), "local cache masked-layer pop failed");
    std::vector<std::byte> stream;
    require(builder.build(stream), "local cache brush-mask build failed");
    return stream;
}

std::vector<std::byte> create_semantic_opacity_layer_scene_stream(
    std::uint64_t generation = 1U,
    float glyph_raster_scale = 1.0F) {
    constexpr std::uint32_t command_count = 13U;
    constexpr std::uint32_t resource_count = 6U;
    constexpr std::uint32_t command_offset =
        sizeof(progpu_native_scene_header);
    constexpr std::uint32_t resource_offset = command_offset +
        command_count * sizeof(progpu_native_scene_command);
    constexpr std::uint32_t arena_offset = resource_offset +
        resource_count * sizeof(progpu_native_scene_resource);
    std::vector<std::byte> stream(arena_offset);

    constexpr progpu_native_affine_2d identity{
        1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    const progpu_native_analytic_primitive root_analytic{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 0U,
        4.0F, 4.0F, 12.0F, 12.0F, 0.0F, 0.0F,
        {1.0F, 0.0F, 0.0F, 1.0F}, identity};
    const progpu_native_analytic_primitive direct_analytic{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 0U,
            52.0F, 4.0F, 8.0F, 12.0F, 0.0F, 0.0F,
            {1.0F, 1.0F, 0.0F, 1.0F}, identity};
    const std::uint32_t root_analytic_offset = append_scene_payload(
        stream,
        &root_analytic,
        1U);
    const std::uint32_t direct_analytic_offset = append_scene_payload(
        stream,
        &direct_analytic,
        1U);

    const progpu_native_path_segment square_segments[]{
        {{0.0F, 0.0F}, {12.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        {{12.0F, 0.0F}, {12.0F, 12.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        {{12.0F, 12.0F}, {0.0F, 12.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        {{0.0F, 12.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}
    };
    const std::array path_segments{
        square_segments[0],
        square_segments[1],
        square_segments[2],
        square_segments[3],
        progpu_native_path_segment{
            {3.0F, 3.0F}, {9.0F, 3.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {9.0F, 3.0F}, {9.0F, 9.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {9.0F, 9.0F}, {3.0F, 9.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {3.0F, 9.0F}, {3.0F, 3.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const std::array path_boolean_nodes{
        progpu_native_scene_path_boolean_node{
            0U, 4U, 0.0F, 0.0F, 12.0F, 12.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            4U, 4U, 3.0F, 3.0F, 9.0F, 9.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_DIFFERENCE, 0U, 0U}};
    const progpu_native_scene_path_fill outer_path{
        0U,
        path_segments.size(),
        0U,
        path_boolean_nodes.size(),
        0.0F,
        0.0F,
        12.0F,
        12.0F,
        {0.0F, 1.0F, 0.0F, 1.0F},
        {1.0F, 0.0F, 0.0F, 1.0F, 20.0F, 4.0F},
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        4U};
    const std::uint32_t outer_path_offset = append_scene_payload(
        stream,
        &outer_path,
        1U);
    const std::uint32_t outer_path_segment_offset = append_scene_payload(
        stream,
        path_segments.data(),
        path_segments.size());
    const std::uint32_t outer_path_boolean_node_offset =
        append_scene_payload(
            stream,
            path_boolean_nodes.data(),
            path_boolean_nodes.size());
    if (outer_path_boolean_node_offset !=
        outer_path_segment_offset + sizeof(path_segments)) {
        std::abort();
    }

    const progpu_native_scene_glyph_outline inner_outline{
        0U,
        std::size(square_segments),
        0.0F,
        0.0F,
        12.0F,
        12.0F,
        glyph_raster_scale,
        0.0F};
    const std::uint32_t inner_outline_offset = append_scene_payload(
        stream,
        &inner_outline,
        1U);
    const std::uint32_t inner_outline_segment_offset = append_scene_payload(
        stream,
        square_segments,
        std::size(square_segments));
    const progpu_native_positioned_glyph inner_glyph{
        0U,
        0U,
        {36.0F, 18.0F},
        {1.0F, 0.0F},
        {0.0F, 1.0F},
        {0.0F, 0.0F, 1.0F, 1.0F},
        1.0F,
        0.0F,
        0.0F,
        0.0F};
    const std::uint32_t inner_glyph_offset = append_scene_payload(
        stream,
        &inner_glyph,
        1U);

    const std::array<std::uint8_t, 16U> sequential_image_pixels{
        255U, 0U, 255U, 255U, 255U, 0U, 255U, 255U,
        255U, 0U, 255U, 255U, 255U, 0U, 255U, 255U};
    const std::uint32_t sequential_image_offset = append_scene_payload(
        stream,
        sequential_image_pixels.data(),
        sequential_image_pixels.size());
    const progpu_native_scene_image_draw sequential_image{
        sizeof(progpu_native_scene_image_draw),
        0U,
        2U,
        2U,
        8U,
        PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST,
        {0.0F, 0.0F, 2.0F, 2.0F},
        {4.0F, 24.0F, 12.0F, 12.0F},
        identity,
        1.0F,
        0U};
    const std::uint32_t sequential_image_draw_offset = append_scene_payload(
        stream,
        &sequential_image,
        1U);
    const progpu_native_scene_state layer_state{
        sizeof(progpu_native_scene_state),
        0U,
        {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 20.0F},
        1.0F,
        0U,
        {},
        0U,
        0U};
    const std::uint32_t state_offset = append_scene_payload(
        stream,
        &layer_state,
        1U);
    const progpu_native_scene_layer outer_layer{
        sizeof(progpu_native_scene_layer),
        PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION,
        {22.0F, 22.0F, 28.0F, 16.0F},
        0.5F,
        PROGPU_NATIVE_BLEND_SRC_OVER,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        21U,
        31U,
        0U,
        0U};
    const progpu_native_scene_layer inner_layer{
        sizeof(progpu_native_scene_layer),
        PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION,
        {34.0F, 22.0F, 16.0F, 16.0F},
        0.5F,
        PROGPU_NATIVE_BLEND_SRC_OVER,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        22U,
        32U,
        0U,
        0U};
    const progpu_native_scene_layer sequential_layer{
        sizeof(progpu_native_scene_layer),
        PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION,
        {2.0F, 22.0F, 16.0F, 16.0F},
        0.25F,
        PROGPU_NATIVE_BLEND_PLUS,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        23U,
        33U,
        0U,
        0U};
    const progpu_native_scene_layer direct_layer{
        sizeof(progpu_native_scene_layer),
        0U,
        {},
        1.0F,
        PROGPU_NATIVE_BLEND_SRC_OVER,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        24U,
        34U,
        0U,
        0U};
    const std::uint32_t outer_layer_offset = append_scene_payload(
        stream,
        &outer_layer,
        1U);
    const std::uint32_t inner_layer_offset = append_scene_payload(
        stream,
        &inner_layer,
        1U);
    const std::uint32_t sequential_layer_offset = append_scene_payload(
        stream,
        &sequential_layer,
        1U);
    const std::uint32_t direct_layer_offset = append_scene_payload(
        stream,
        &direct_layer,
        1U);

    progpu_native_scene_header header{};
    header.struct_size = sizeof(header);
    header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    header.total_size = static_cast<std::uint32_t>(stream.size());
    header.scene_id = 94U;
    header.generation = generation;
    header.command_offset = command_offset;
    header.command_count = command_count;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.resource_offset = resource_offset;
    header.resource_count = resource_count;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.arena_offset = arena_offset;
    header.arena_size = header.total_size - arena_offset;
    std::memcpy(stream.data(), &header, sizeof(header));

    std::array<progpu_native_scene_resource, resource_count> resources{};
    resources[0] = {
        sizeof(progpu_native_scene_resource),
        PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH,
        PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
        0U,
        501U,
        generation,
        root_analytic_offset,
        sizeof(root_analytic),
        0U,
        0U};
    resources[1] = {
        sizeof(progpu_native_scene_resource),
        PROGPU_NATIVE_SCENE_RESOURCE_PATH_BATCH,
        PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
        0U,
        502U,
        generation,
        outer_path_offset,
        sizeof(outer_path),
        outer_path_segment_offset,
        sizeof(path_segments) + sizeof(path_boolean_nodes)};
    resources[2] = {
        sizeof(progpu_native_scene_resource),
        PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN,
        PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
        0U,
        503U,
        generation,
        inner_outline_offset,
        sizeof(inner_outline),
        inner_outline_segment_offset,
        sizeof(square_segments)};
    resources[3] = {
        sizeof(progpu_native_scene_resource),
        PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH,
        PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
        0U,
        504U,
        generation,
        direct_analytic_offset,
        sizeof(direct_analytic),
        0U,
        0U};
    resources[4] = {
        sizeof(progpu_native_scene_resource),
        PROGPU_NATIVE_SCENE_RESOURCE_IMAGE,
        PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
        0U,
        505U,
        generation,
        sequential_image_offset,
        sequential_image_pixels.size(),
        0U,
        0U};
    resources[5] = {
        sizeof(progpu_native_scene_resource),
        PROGPU_NATIVE_SCENE_RESOURCE_STATE,
        PROGPU_NATIVE_SCENE_RECORD_REQUIRED,
        0U,
        506U,
        generation,
        state_offset,
        sizeof(layer_state),
        0U,
        0U};
    std::memcpy(
        stream.data() + resource_offset,
        resources.data(),
        sizeof(resources));

    const progpu_native_scene_command commands[]{
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 601U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 0U, 0U, 0U,
            4.0F, 4.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 602U,
            5U, PROGPU_NATIVE_SCENE_NO_INDEX,
            outer_layer_offset, sizeof(outer_layer),
            0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_PATH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 603U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 1U, 0U, 0U,
            20.0F, 4.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 604U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            inner_layer_offset, sizeof(inner_layer),
            0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 605U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 2U,
            inner_glyph_offset, sizeof(inner_glyph),
            36.0F, 4.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 606U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 607U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 608U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            sequential_layer_offset, sizeof(sequential_layer),
            0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 609U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 4U,
            sequential_image_draw_offset, sizeof(sequential_image),
            4.0F, 24.0F, 12.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 610U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 611U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            direct_layer_offset, sizeof(direct_layer),
            0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 612U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 3U, 0U, 0U,
            52.0F, 4.0F, 8.0F, 12.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 613U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U}
    };
    std::memcpy(
        stream.data() + command_offset,
        commands,
        sizeof(commands));
    return stream;
}

std::vector<std::byte> create_semantic_masked_layer_scene_stream() {
    constexpr std::uint32_t command_count = 5U;
    constexpr std::uint32_t resource_count = 2U;
    constexpr std::uint32_t command_offset =
        sizeof(progpu_native_scene_header);
    constexpr std::uint32_t resource_offset = command_offset +
        command_count * sizeof(progpu_native_scene_command);
    constexpr std::uint32_t arena_offset = resource_offset +
        resource_count * sizeof(progpu_native_scene_resource);
    std::vector<std::byte> stream(arena_offset);

    constexpr progpu_native_affine_2d identity{
        1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    const progpu_native_analytic_primitive analytic{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 0U,
        12.0F, 12.0F, 32.0F, 24.0F, 0.0F, 0.0F,
        {1.0F, 0.0F, 0.0F, 1.0F}, identity};
    const std::uint32_t analytic_offset = append_scene_payload(
        stream,
        &analytic,
        1U);

    progpu_native_scene_layer_mask mask{};
    mask.struct_size = sizeof(mask);
    mask.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE;
    mask.bounds = {0.0F, 0.0F, 32.0F, 24.0F};
    mask.transform = {1.0F, 0.0F, 0.0F, 1.0F, 12.0F, 12.0F};
    std::fill_n(mask.corner_radii_x, 4U, 8.0F);
    std::fill_n(mask.corner_radii_y, 4U, 8.0F);
    mask.opacity = 1.0F;
    const std::uint32_t mask_offset = append_scene_payload(
        stream,
        &mask,
        1U);

    const progpu_native_scene_layer outer_layer{
        sizeof(progpu_native_scene_layer),
        PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION,
        {8.0F, 8.0F, 40.0F, 32.0F},
        1.0F,
        PROGPU_NATIVE_BLEND_SRC_OVER,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        41U,
        51U,
        0U,
        0U};
    const progpu_native_scene_layer masked_layer{
        sizeof(progpu_native_scene_layer),
        PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
            PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION,
        {12.0F, 12.0F, 32.0F, 24.0F},
        1.0F,
        PROGPU_NATIVE_BLEND_SRC_OVER,
        1U,
        PROGPU_NATIVE_SCENE_NO_INDEX,
        42U,
        52U,
        0U,
        0U};
    const std::uint32_t outer_layer_offset = append_scene_payload(
        stream,
        &outer_layer,
        1U);
    const std::uint32_t masked_layer_offset = append_scene_payload(
        stream,
        &masked_layer,
        1U);

    progpu_native_scene_header header{};
    header.struct_size = sizeof(header);
    header.magic = PROGPU_NATIVE_SCENE_STREAM_MAGIC;
    header.stream_version = PROGPU_NATIVE_SCENE_STREAM_VERSION;
    header.endian_marker = PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER;
    header.total_size = static_cast<std::uint32_t>(stream.size());
    header.scene_id = 95U;
    header.generation = 1U;
    header.command_offset = command_offset;
    header.command_count = command_count;
    header.command_stride = sizeof(progpu_native_scene_command);
    header.resource_offset = resource_offset;
    header.resource_count = resource_count;
    header.resource_stride = sizeof(progpu_native_scene_resource);
    header.arena_offset = arena_offset;
    header.arena_size = header.total_size - arena_offset;
    std::memcpy(stream.data(), &header, sizeof(header));

    const std::array<progpu_native_scene_resource, resource_count> resources{{
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 701U, 1U,
            analytic_offset, sizeof(analytic), 0U, 0U},
        {sizeof(progpu_native_scene_resource),
            PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 702U, 1U,
            mask_offset, sizeof(mask), 0U, 0U}
    }};
    std::memcpy(
        stream.data() + resource_offset,
        resources.data(),
        sizeof(resources));

    const progpu_native_scene_command commands[]{
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 801U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            outer_layer_offset, sizeof(outer_layer),
            0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 802U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            masked_layer_offset, sizeof(masked_layer),
            0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 803U,
            PROGPU_NATIVE_SCENE_NO_INDEX, 0U, 0U, 0U,
            12.0F, 12.0F, 32.0F, 24.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 804U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U},
        {sizeof(progpu_native_scene_command),
            PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER,
            PROGPU_NATIVE_SCENE_RECORD_REQUIRED, 0U, 805U,
            PROGPU_NATIVE_SCENE_NO_INDEX, PROGPU_NATIVE_SCENE_NO_INDEX,
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F, 0U, 0U}
    };
    std::memcpy(
        stream.data() + command_offset,
        commands,
        sizeof(commands));
    return stream;
}

template<typename T>
T load_symbol(void* module, const char* name) {
    static_assert(std::is_pointer_v<T>);
    void* symbol = dlsym(module, name);
    require(symbol != nullptr, name);
    T result{};
    static_assert(sizeof(result) == sizeof(symbol));
    std::memcpy(&result, &symbol, sizeof(result));
    return result;
}

struct provider_api final {
    decltype(&webscene_gpu_provider_get_abi_version) get_abi_version{};
    decltype(&webscene_gpu_provider_get_info) get_info{};
    decltype(&webscene_gpu_provider_create) create{};
    decltype(&webscene_gpu_provider_destroy) destroy{};
    decltype(&webscene_gpu_provider_get_wgpu_instance) get_instance{};
    decltype(&webscene_gpu_provider_get_wgpu_proc_address) get_proc{};
    decltype(&webscene_gpu_provider_create_canvas) create_canvas{};
    decltype(&webscene_gpu_provider_acquire_canvas_texture) acquire{};
    decltype(&webscene_gpu_provider_present_canvas) present{};
    decltype(&webscene_gpu_provider_destroy_canvas) destroy_canvas{};
    decltype(&webscene_gpu_provider_retain_external_texture) retain_external{};
    decltype(&webscene_gpu_provider_release_external_texture) release_external{};

    explicit provider_api(void* module)
        : get_abi_version(load_symbol<decltype(get_abi_version)>(
            module, "webscene_gpu_provider_get_abi_version")),
          get_info(load_symbol<decltype(get_info)>(
            module, "webscene_gpu_provider_get_info")),
          create(load_symbol<decltype(create)>(
            module, "webscene_gpu_provider_create")),
          destroy(load_symbol<decltype(destroy)>(
            module, "webscene_gpu_provider_destroy")),
          get_instance(load_symbol<decltype(get_instance)>(
            module, "webscene_gpu_provider_get_wgpu_instance")),
          get_proc(load_symbol<decltype(get_proc)>(
            module, "webscene_gpu_provider_get_wgpu_proc_address")),
          create_canvas(load_symbol<decltype(create_canvas)>(
            module, "webscene_gpu_provider_create_canvas")),
          acquire(load_symbol<decltype(acquire)>(
            module, "webscene_gpu_provider_acquire_canvas_texture")),
          present(load_symbol<decltype(present)>(
            module, "webscene_gpu_provider_present_canvas")),
          destroy_canvas(load_symbol<decltype(destroy_canvas)>(
            module, "webscene_gpu_provider_destroy_canvas")),
          retain_external(load_symbol<decltype(retain_external)>(
            module, "webscene_gpu_provider_retain_external_texture")),
          release_external(load_symbol<decltype(release_external)>(
            module, "webscene_gpu_provider_release_external_texture")) {}
};

template<typename T>
T resolve(const provider_api& api, webscene_gpu_provider* provider,
    const char* name) {
    static_assert(std::is_pointer_v<T>);
    void* symbol = api.get_proc(provider, name);
    require(symbol != nullptr, name);
    T result{};
    static_assert(sizeof(result) == sizeof(symbol));
    std::memcpy(&result, &symbol, sizeof(result));
    return result;
}

struct adapter_request final {
    std::mutex mutex;
    std::condition_variable changed;
    WGPUAdapter adapter{};
    bool complete{};
};

struct device_request final {
    std::mutex mutex;
    std::condition_variable changed;
    WGPUDevice device{};
    bool complete{};
};

template<typename T>
void wait_for_request(T& request, const char* message) {
    std::unique_lock lock(request.mutex);
    require(request.changed.wait_for(lock, std::chrono::seconds(15),
        [&request] { return request.complete; }), message);
}

WGPUDevice create_device(const provider_api& api,
    webscene_gpu_provider* provider) {
    adapter_request adapter_state;
    WGPURequestAdapterOptions adapter_options =
        WGPU_REQUEST_ADAPTER_OPTIONS_INIT;
    adapter_options.backendType = WGPUBackendType_Metal;
    adapter_options.featureLevel = WGPUFeatureLevel_Core;
    WGPURequestAdapterCallbackInfo adapter_callback =
        WGPU_REQUEST_ADAPTER_CALLBACK_INFO_INIT;
    adapter_callback.mode = WGPUCallbackMode_AllowSpontaneous;
    adapter_callback.userdata1 = &adapter_state;
    adapter_callback.callback = [](
        WGPURequestAdapterStatus status,
        WGPUAdapter adapter,
        WGPUStringView,
        void* userdata1,
        void*) {
        auto* state = static_cast<adapter_request*>(userdata1);
        {
            std::lock_guard lock(state->mutex);
            state->adapter = status == WGPURequestAdapterStatus_Success
                ? adapter
                : nullptr;
            state->complete = true;
        }
        state->changed.notify_one();
    };
    resolve<WGPUProcInstanceRequestAdapter>(
        api, provider, "wgpuInstanceRequestAdapter")(
        static_cast<WGPUInstance>(api.get_instance(provider)),
        &adapter_options,
        adapter_callback);
    wait_for_request(adapter_state, "adapter request timed out");
    require(adapter_state.adapter != nullptr, "Metal adapter unavailable");

    const WGPUFeatureName features[] = {
        WGPUFeatureName_SharedTextureMemoryIOSurface,
        WGPUFeatureName_SharedFenceMTLSharedEvent
    };
    device_request device_state;
    WGPUDeviceDescriptor descriptor = WGPU_DEVICE_DESCRIPTOR_INIT;
    descriptor.requiredFeatureCount = std::size(features);
    descriptor.requiredFeatures = features;
    descriptor.uncapturedErrorCallbackInfo.callback = [](
        WGPUDevice const*,
        WGPUErrorType type,
        WGPUStringView message,
        void*,
        void*) {
        std::fprintf(stderr, "Dawn validation error %u: %.*s\n",
            static_cast<unsigned>(type),
            static_cast<int>(message.length),
            message.data == nullptr ? "" : message.data);
        std::abort();
    };
    descriptor.deviceLostCallbackInfo.mode =
        WGPUCallbackMode_AllowSpontaneous;
    descriptor.deviceLostCallbackInfo.callback = [](
        WGPUDevice const*,
        WGPUDeviceLostReason reason,
        WGPUStringView message,
        void*,
        void*) {
        if (reason == WGPUDeviceLostReason_Destroyed) {
            return;
        }
        std::fprintf(stderr, "Dawn device lost %u: %.*s\n",
            static_cast<unsigned>(reason),
            static_cast<int>(message.length),
            message.data == nullptr ? "" : message.data);
        std::abort();
    };
    WGPURequestDeviceCallbackInfo device_callback =
        WGPU_REQUEST_DEVICE_CALLBACK_INFO_INIT;
    device_callback.mode = WGPUCallbackMode_AllowSpontaneous;
    device_callback.userdata1 = &device_state;
    device_callback.callback = [](
        WGPURequestDeviceStatus status,
        WGPUDevice device,
        WGPUStringView,
        void* userdata1,
        void*) {
        auto* state = static_cast<device_request*>(userdata1);
        {
            std::lock_guard lock(state->mutex);
            state->device = status == WGPURequestDeviceStatus_Success
                ? device
                : nullptr;
            state->complete = true;
        }
        state->changed.notify_one();
    };
    resolve<WGPUProcAdapterRequestDevice>(
        api, provider, "wgpuAdapterRequestDevice")(
        adapter_state.adapter,
        &descriptor,
        device_callback);
    wait_for_request(device_state, "device request timed out");
    resolve<WGPUProcAdapterRelease>(api, provider, "wgpuAdapterRelease")(
        adapter_state.adapter);
    require(device_state.device != nullptr, "Dawn device unavailable");
    return device_state.device;
}

struct resolver_context final {
    const provider_api* api{};
    webscene_gpu_provider* provider{};
};

void* resolve_for_progpu(void* context, const char* name) {
    auto* state = static_cast<resolver_context*>(context);
    return state->api->get_proc(state->provider, name);
}

void verify_semantic_scene(
    IOSurfaceRef surface,
    const char* output_path) {
    require(surface != nullptr, "semantic scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not lock semantic scene IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U && height == 48U &&
        row_bytes >= width * 4U, "unexpected semantic IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto is_bgra = [](const std::uint8_t* value,
                            std::uint8_t b,
                            std::uint8_t g,
                            std::uint8_t r) {
        constexpr int tolerance = 48;
        return std::abs(static_cast<int>(value[0]) - b) <= tolerance &&
            std::abs(static_cast<int>(value[1]) - g) <= tolerance &&
            std::abs(static_cast<int>(value[2]) - r) <= tolerance &&
            value[3] >= 240U;
    };
    const auto* semantic_clear = pixel(2U, 2U);
    const auto* semantic_analytic = pixel(8U, 8U);
    const auto* semantic_path = pixel(24U, 8U);
    const auto* semantic_glyph = pixel(40U, 8U);
    const auto* semantic_image = pixel(54U, 8U);
    const auto* semantic_second_analytic = pixel(8U, 28U);
    const auto* semantic_second_path = pixel(24U, 28U);
    const auto* semantic_second_glyph = pixel(40U, 28U);
    const auto* semantic_second_image = pixel(54U, 28U);
    std::fprintf(stderr,
        "semantic clear=%u,%u,%u,%u analytic=%u,%u,%u,%u "
        "path=%u,%u,%u,%u glyph=%u,%u,%u,%u image=%u,%u,%u,%u "
        "second-path=%u,%u,%u,%u second-glyph=%u,%u,%u,%u "
        "second-image=%u,%u,%u,%u second-analytic=%u,%u,%u,%u\n",
        semantic_clear[0], semantic_clear[1], semantic_clear[2], semantic_clear[3],
        semantic_analytic[0], semantic_analytic[1], semantic_analytic[2], semantic_analytic[3],
        semantic_path[0], semantic_path[1], semantic_path[2], semantic_path[3],
        semantic_glyph[0], semantic_glyph[1], semantic_glyph[2], semantic_glyph[3],
        semantic_image[0], semantic_image[1], semantic_image[2], semantic_image[3],
        semantic_second_path[0], semantic_second_path[1],
        semantic_second_path[2], semantic_second_path[3],
        semantic_second_glyph[0], semantic_second_glyph[1],
        semantic_second_glyph[2], semantic_second_glyph[3],
        semantic_second_image[0], semantic_second_image[1],
        semantic_second_image[2], semantic_second_image[3],
        semantic_second_analytic[0], semantic_second_analytic[1],
        semantic_second_analytic[2], semantic_second_analytic[3]);
    require(is_bgra(pixel(2U, 2U), 10U, 8U, 5U),
        "semantic clear color is missing");
    require(is_bgra(pixel(8U, 8U), 0U, 0U, 255U),
        "semantic analytic draw is missing");
    require(is_bgra(pixel(24U, 8U), 0U, 255U, 0U),
        "semantic path draw is missing");
    require(is_bgra(pixel(40U, 8U), 12U, 35U, 230U),
        "semantic styled positioned-glyph draw is missing");
    require(is_bgra(pixel(54U, 8U), 0U, 255U, 255U),
        "semantic image draw is missing");
    require(is_bgra(pixel(24U, 28U), 132U, 4U, 130U),
        "second distinct semantic path draw is missing");
    require(is_bgra(pixel(40U, 28U), 11U, 22U, 118U),
        "second state-opacity semantic styled glyph draw is missing");
    require(semantic_second_image[0] > 20U &&
            semantic_second_image[0] < 180U &&
            semantic_second_image[1] > 20U &&
            semantic_second_image[1] < 180U &&
            semantic_second_image[2] > 20U &&
            semantic_second_image[2] < 180U &&
            std::abs(static_cast<int>(semantic_second_image[0]) -
                static_cast<int>(semantic_second_image[1])) <= 8 &&
            std::abs(static_cast<int>(semantic_second_image[1]) -
                static_cast<int>(semantic_second_image[2])) <= 8 &&
            semantic_second_image[3] >= 240U,
        "fused cubic/color-matrix semantic image processing is missing");
    require(is_bgra(pixel(8U, 28U), 132U, 132U, 3U),
        "second distinct semantic analytic draw is missing");
    require(is_bgra(pixel(30U, 42U), 255U, 115U, 38U),
        "semantic retained geometry draw is missing");
    require(is_bgra(pixel(6U, 28U), 10U, 8U, 5U),
        "semantic state clip did not trim the analytic left edge");
    require(is_bgra(pixel(58U, 28U), 10U, 8U, 5U),
        "semantic state clip did not trim the image right edge");

    if (output_path != nullptr && output_path[0] != '\0') {
        std::FILE* output = std::fopen(output_path, "wb");
        require(output != nullptr, "could not create semantic capture");
        std::fprintf(output, "P6\n%zu %zu\n255\n", width, height);
        for (std::size_t y = 0; y < height; ++y) {
            for (std::size_t x = 0; x < width; ++x) {
                const std::uint8_t* source = pixel(x, y);
                const std::uint8_t rgb[]{
                    source[2], source[1], source[0]};
                require(std::fwrite(rgb, sizeof(rgb), 1U, output) == 1U,
                    "semantic capture write failed");
            }
        }
        require(std::fclose(output) == 0,
            "semantic capture close failed");
    }
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not unlock semantic scene IOSurface");
}

void verify_semantic_presentation_scene(IOSurfaceRef surface) {
    require(surface != nullptr,
        "semantic presentation scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess,
        "could not lock semantic presentation IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U && height == 48U &&
        row_bytes >= width * 4U,
        "unexpected semantic presentation IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto is_bgra = [](const std::uint8_t* value,
                            std::uint8_t b,
                            std::uint8_t g,
                            std::uint8_t r) {
        constexpr int tolerance = 48;
        return std::abs(static_cast<int>(value[0]) - b) <= tolerance &&
            std::abs(static_cast<int>(value[1]) - g) <= tolerance &&
            std::abs(static_cast<int>(value[2]) - r) <= tolerance &&
            value[3] >= 240U;
    };

    const auto* outside_left = pixel(6U, 14U);
    const auto* outside_right = pixel(57U, 20U);

    require(is_bgra(outside_left, 10U, 8U, 5U) &&
            is_bgra(outside_right, 10U, 8U, 5U),
        "semantic presentation viewport did not clip both physical edges");
    require(is_bgra(pixel(14U, 14U), 0U, 0U, 255U),
        "semantic presentation analytic mapping is missing");
    require(is_bgra(pixel(26U, 14U), 0U, 255U, 0U),
        "semantic presentation path mapping is missing");
    require(is_bgra(pixel(38U, 14U), 12U, 35U, 230U),
        "semantic presentation glyph mapping is missing");
    require(is_bgra(pixel(49U, 14U), 0U, 255U, 255U),
        "semantic presentation image mapping is missing");
    require(is_bgra(pixel(14U, 39U), 132U, 132U, 3U),
        "semantic presentation second-row mapping is missing");

    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess,
        "could not unlock semantic presentation IOSurface");
}

void verify_semantic_color_glyph_scene(
    IOSurfaceRef surface,
    const char* output_path) {
    require(surface != nullptr, "color-glyph scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not lock color-glyph IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U && height == 48U &&
        row_bytes >= width * 4U,
        "unexpected color-glyph IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto near_bgra = [](const std::uint8_t* value,
                              int b,
                              int g,
                              int r) {
        constexpr int tolerance = 64;
        return std::abs(static_cast<int>(value[0]) - b) <= tolerance &&
            std::abs(static_cast<int>(value[1]) - g) <= tolerance &&
            std::abs(static_cast<int>(value[2]) - r) <= tolerance &&
            value[3] >= 240U;
    };
    require(near_bgra(pixel(22U, 18U), 16, 34, 194),
        "color-glyph red quadrant is missing");
    require(near_bgra(pixel(34U, 18U), 46, 166, 15),
        "color-glyph green quadrant is missing");
    require(near_bgra(pixel(22U, 30U), 194, 64, 15),
        "color-glyph blue quadrant is missing");
    require(near_bgra(pixel(34U, 30U), 11, 85, 97),
        "color-glyph translucent quadrant is missing");
    require(near_bgra(pixel(46U, 14U), 26, 0, 230),
        "vector color-glyph transformed-gradient start is missing");
    require(near_bgra(pixel(54U, 14U), 230, 0, 26),
        "vector color-glyph transformed-gradient end is missing");
    require(near_bgra(pixel(50U, 18U), 255, 255, 0),
        "vector color-glyph inner layer is missing");
    require(near_bgra(pixel(10U, 26U), 218, 218, 218),
        "color-glyph strikethrough lowering is missing");
    require(near_bgra(pixel(10U, 40U), 218, 218, 218),
        "color-glyph underline lowering is missing");
    const auto* noise_a = pixel(3U, 3U);
    const auto* noise_b = pixel(10U, 6U);
    const int noise_delta =
        std::abs(static_cast<int>(noise_a[0]) - noise_b[0]) +
        std::abs(static_cast<int>(noise_a[1]) - noise_b[1]) +
        std::abs(static_cast<int>(noise_a[2]) - noise_b[2]);
    require(noise_a[3] >= 240U && noise_b[3] >= 240U &&
            noise_delta >= 20,
        "transformed retained Perlin-noise brush is missing");

    if (output_path != nullptr && output_path[0] != '\0') {
        std::FILE* output = std::fopen(output_path, "wb");
        require(output != nullptr, "could not create color-glyph capture");
        std::fprintf(output, "P6\n%zu %zu\n255\n", width, height);
        for (std::size_t y = 0U; y < height; ++y) {
            for (std::size_t x = 0U; x < width; ++x) {
                const auto* source = pixel(x, y);
                const std::uint8_t rgb[]{
                    source[2], source[1], source[0]};
                require(std::fwrite(rgb, sizeof(rgb), 1U, output) == 1U,
                    "color-glyph capture write failed");
            }
        }
        require(std::fclose(output) == 0,
            "color-glyph capture close failed");
    }
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not unlock color-glyph IOSurface");
}

void verify_semantic_layer_scene(
    IOSurfaceRef surface,
    const char* output_path,
    std::size_t scale = 1U) {
    require(surface != nullptr, "semantic layer scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not lock semantic layer IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U * scale &&
        height == 48U * scale &&
        row_bytes >= width * 4U,
        "unexpected semantic layer IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto is_bgra = [](const std::uint8_t* value,
                            std::uint8_t b,
                            std::uint8_t g,
                            std::uint8_t r,
                            int tolerance = 24) {
        return std::abs(static_cast<int>(value[0]) - b) <= tolerance &&
            std::abs(static_cast<int>(value[1]) - g) <= tolerance &&
            std::abs(static_cast<int>(value[2]) - r) <= tolerance &&
            value[3] >= 240U;
    };
    const auto* clear = pixel(2U * scale, 2U * scale);
    const auto* red = pixel(8U * scale, 8U * scale);
    const auto* unshifted_green = pixel(24U * scale, 8U * scale);
    const auto* bounded_green = pixel(20U * scale, 28U * scale);
    const auto* green = pixel(22U * scale, 28U * scale);
    const auto* path_hole = pixel(26U * scale, 28U * scale);
    const auto* blue = pixel(40U * scale, 28U * scale);
    const auto* magenta = pixel(8U * scale, 28U * scale);
    const auto* yellow = pixel(56U * scale, 8U * scale);
    std::fprintf(stderr,
        "semantic-layer clear=%u,%u,%u,%u red=%u,%u,%u,%u "
        "green=%u,%u,%u,%u blue=%u,%u,%u,%u "
        "path-hole=%u,%u,%u,%u "
        "magenta=%u,%u,%u,%u "
        "yellow=%u,%u,%u,%u\n",
        clear[0], clear[1], clear[2], clear[3],
        red[0], red[1], red[2], red[3],
        green[0], green[1], green[2], green[3],
        blue[0], blue[1], blue[2], blue[3],
        path_hole[0], path_hole[1], path_hole[2], path_hole[3],
        magenta[0], magenta[1], magenta[2], magenta[3],
        yellow[0], yellow[1], yellow[2], yellow[3]);
    require(is_bgra(clear, 10U, 8U, 5U),
        "semantic layer clear color is missing");
    require(is_bgra(red, 0U, 0U, 255U),
        "draw before semantic layer is missing");
    require(is_bgra(unshifted_green, 10U, 8U, 5U),
        "semantic layer state transform was not scoped");
    require(is_bgra(bounded_green, 10U, 8U, 5U),
        "bounded semantic layer did not crop its left edge");
    require(is_bgra(green, 5U, 131U, 3U),
        "outer semantic group opacity is incorrect");
    require(is_bgra(path_hole, 10U, 8U, 5U),
        "combined path subtraction did not preserve its GPU hole");
    require(is_bgra(blue, 71U, 6U, 4U),
        "nested semantic group opacity is incorrect");
    require(is_bgra(magenta, 74U, 8U, 69U, 4),
        "sequential same-depth semantic plus blend is incorrect");
    require(is_bgra(yellow, 0U, 255U, 255U),
        "semantic layer state was not restored after pop");

    if (output_path != nullptr && output_path[0] != '\0') {
        std::FILE* output = std::fopen(output_path, "wb");
        require(output != nullptr,
            "could not create semantic layer capture");
        std::fprintf(output, "P6\n%zu %zu\n255\n", width, height);
        for (std::size_t y = 0; y < height; ++y) {
            for (std::size_t x = 0; x < width; ++x) {
                const std::uint8_t* source = pixel(x, y);
                const std::uint8_t rgb[]{
                    source[2], source[1], source[0]};
                require(std::fwrite(rgb, sizeof(rgb), 1U, output) == 1U,
                    "semantic layer capture write failed");
            }
        }
        require(std::fclose(output) == 0,
            "semantic layer capture close failed");
    }
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not unlock semantic layer IOSurface");
}

void verify_semantic_backdrop_scene(
    IOSurfaceRef surface,
    const char* output_path) {
    require(surface != nullptr, "semantic backdrop scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not lock semantic backdrop IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U && height == 48U &&
        row_bytes >= width * 4U,
        "unexpected semantic backdrop IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto* outside_left = pixel(4U, 4U);
    const auto* outside_right = pixel(60U, 4U);
    const auto* bounded_left = pixel(14U, 24U);
    const auto* filtered_left = pixel(20U, 24U);
    const auto* transition = pixel(31U, 24U);
    const auto* marker = pixel(26U, 24U);
    const auto* filtered_right = pixel(36U, 24U);
    const auto* bounded_right = pixel(50U, 24U);
    const auto* initialized_previous = pixel(12U, 40U);
    const auto opaque = [](const std::uint8_t* value) {
        return value[3] >= 240U;
    };
    std::fprintf(stderr,
        "semantic-backdrop outside-left=%u,%u,%u,%u "
        "filtered-left=%u,%u,%u,%u transition=%u,%u,%u,%u "
        "marker=%u,%u,%u,%u filtered-right=%u,%u,%u,%u\n",
        outside_left[0], outside_left[1], outside_left[2], outside_left[3],
        filtered_left[0], filtered_left[1], filtered_left[2],
        filtered_left[3], transition[0], transition[1], transition[2],
        transition[3], marker[0], marker[1], marker[2], marker[3],
        filtered_right[0], filtered_right[1], filtered_right[2],
        filtered_right[3]);
    require(outside_left[2] >= 240U && outside_left[0] <= 16U &&
        opaque(outside_left),
        "left parent content outside the backdrop was lost");
    require(outside_right[0] >= 240U && outside_right[2] <= 16U &&
        opaque(outside_right),
        "right parent content outside the backdrop was lost");
    require(bounded_left[2] >= 240U && bounded_left[0] <= 16U &&
        opaque(bounded_left),
        "backdrop capture escaped its left bound");
    require(bounded_right[0] >= 240U && bounded_right[2] <= 16U &&
        opaque(bounded_right),
        "backdrop capture escaped its right bound");
    require(filtered_left[2] >= 160U && filtered_left[0] <= 96U &&
        opaque(filtered_left),
        "filtered backdrop lost its left source");
    require(transition[0] >= 40U && transition[2] >= 40U &&
        transition[0] <= 220U && transition[2] <= 220U &&
        opaque(transition),
        "backdrop Gaussian effect did not filter the parent transition");
    require(marker[1] >= 240U && marker[0] <= 16U &&
        marker[2] >= 80U && marker[2] <= 180U && opaque(marker),
        "retained linear gradient was not drawn over the filtered backdrop");
    require(filtered_right[0] >= 160U && filtered_right[2] <= 96U &&
        opaque(filtered_right),
        "filtered backdrop lost its right source");
    require(initialized_previous[2] >= 240U &&
        initialized_previous[0] <= 16U && opaque(initialized_previous),
        "unfiltered backdrop did not initialize from previous parent pixels");

    if (output_path != nullptr && output_path[0] != '\0') {
        std::FILE* output = std::fopen(output_path, "wb");
        require(output != nullptr,
            "could not create semantic backdrop capture");
        std::fprintf(output, "P6\n%zu %zu\n255\n", width, height);
        for (std::size_t y = 0U; y < height; ++y) {
            for (std::size_t x = 0U; x < width; ++x) {
                const std::uint8_t* source = pixel(x, y);
                const std::uint8_t rgb[]{source[2], source[1], source[0]};
                require(std::fwrite(rgb, sizeof(rgb), 1U, output) == 1U,
                    "semantic backdrop capture write failed");
            }
        }
        require(std::fclose(output) == 0,
            "semantic backdrop capture close failed");
    }
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not unlock semantic backdrop IOSurface");
}

void verify_semantic_masked_layer_scene(
    IOSurfaceRef surface,
    const char* output_path) {
    require(surface != nullptr,
        "semantic masked layer scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess,
        "could not lock semantic masked layer IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U && height == 48U &&
        row_bytes >= width * 4U,
        "unexpected semantic masked layer IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto is_bgra = [](const std::uint8_t* value,
                            std::uint8_t b,
                            std::uint8_t g,
                            std::uint8_t r,
                            int tolerance = 24) {
        return std::abs(static_cast<int>(value[0]) - b) <= tolerance &&
            std::abs(static_cast<int>(value[1]) - g) <= tolerance &&
            std::abs(static_cast<int>(value[2]) - r) <= tolerance &&
            value[3] >= 240U;
    };
    const auto* clear = pixel(2U, 2U);
    const auto* rounded_corner = pixel(13U, 13U);
    const auto* top_center = pixel(28U, 13U);
    const auto* center = pixel(28U, 24U);
    require(is_bgra(clear, 10U, 8U, 5U),
        "semantic masked layer clear color is missing");
    require(is_bgra(rounded_corner, 10U, 8U, 5U),
        "semantic rounded mask did not remove its corner");
    require(is_bgra(top_center, 0U, 0U, 255U),
        "semantic rounded mask removed its top-center interior");
    require(is_bgra(center, 0U, 0U, 255U),
        "semantic rounded mask removed its center interior");

    if (output_path != nullptr && output_path[0] != '\0') {
        std::FILE* output = std::fopen(output_path, "wb");
        require(output != nullptr,
            "could not create semantic masked layer capture");
        std::fprintf(output, "P6\n%zu %zu\n255\n", width, height);
        for (std::size_t y = 0; y < height; ++y) {
            for (std::size_t x = 0; x < width; ++x) {
                const std::uint8_t* source = pixel(x, y);
                const std::uint8_t rgb[]{
                    source[2], source[1], source[0]};
                require(std::fwrite(rgb, sizeof(rgb), 1U, output) == 1U,
                    "semantic masked layer capture write failed");
            }
        }
        require(std::fclose(output) == 0,
            "semantic masked layer capture close failed");
    }
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess,
        "could not unlock semantic masked layer IOSurface");
}

void verify_semantic_coverage_mask_scene(IOSurfaceRef surface) {
    require(surface != nullptr,
        "semantic coverage-mask scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
            kIOReturnSuccess,
        "could not lock semantic coverage-mask IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U && height == 48U &&
        row_bytes >= width * 4U,
        "unexpected semantic coverage-mask IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto cyan = [](const std::uint8_t* value) {
        return value[0] >= 230U && value[1] >= 190U &&
            value[2] <= 24U && value[3] >= 240U;
    };
    const auto clear = [](const std::uint8_t* value) {
        return value[0] <= 16U && value[1] <= 16U &&
            value[2] <= 16U && value[3] >= 240U;
    };
    require(cyan(pixel(23U, 15U)),
        "retained coverage mask lost the left H stem");
    require(clear(pixel(33U, 16U)),
        "retained coverage mask did not remove the H counter");
    require(cyan(pixel(34U, 24U)),
        "retained coverage mask lost the H bridge");
    require(clear(pixel(14U, 22U)),
        "retained coverage mask escaped its transformed bounds");
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess,
        "could not unlock semantic coverage-mask IOSurface");
}

void verify_semantic_brush_mask_scene(
    IOSurfaceRef surface,
    const char* output_path) {
    require(surface != nullptr,
        "semantic brush-mask scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
            kIOReturnSuccess,
        "could not lock semantic brush-mask IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U && height == 48U &&
        row_bytes >= width * 4U,
        "unexpected semantic brush-mask IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto* left = pixel(10U, 24U);
    const auto* middle = pixel(32U, 24U);
    const auto* right = pixel(52U, 24U);
    const auto* outside_geometry_bounds = pixel(52U, 12U);
    require(left[0] <= 32U && left[1] <= 32U && left[2] <= 32U,
        "GPU brush mask did not preserve its transparent gradient edge");
    require(middle[0] >= 42U && middle[0] <= 90U &&
            middle[1] >= 32U && middle[1] <= 80U && middle[2] <= 32U,
        "GPU composite brush mask lost its multiplied gradient midpoint");
    require(right[0] >= 95U && right[0] <= 150U &&
            right[1] >= 75U && right[1] <= 130U && right[2] <= 32U,
        "GPU composite brush mask lost its multiplied opaque edge");
    require(outside_geometry_bounds[0] <= 16U &&
            outside_geometry_bounds[1] <= 16U &&
            outside_geometry_bounds[2] <= 16U,
        "GPU stroked-geometry mask escaped its explicit padded bounds");

    if (output_path != nullptr && output_path[0] != '\0') {
        std::FILE* output = std::fopen(output_path, "wb");
        require(output != nullptr,
            "could not create semantic brush-mask capture");
        std::fprintf(output, "P6\n%zu %zu\n255\n", width, height);
        for (std::size_t y = 0; y < height; ++y) {
            for (std::size_t x = 0; x < width; ++x) {
                const std::uint8_t* source = pixel(x, y);
                const std::uint8_t rgb[]{
                    source[2], source[1], source[0]};
                require(std::fwrite(rgb, sizeof(rgb), 1U, output) == 1U,
                    "semantic brush-mask capture write failed");
            }
        }
        require(std::fclose(output) == 0,
            "semantic brush-mask capture close failed");
    }
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
            kIOReturnSuccess,
        "could not unlock semantic brush-mask IOSurface");
}

void verify_semantic_picture_mask_scene(
    IOSurfaceRef surface,
    const char* output_path) {
    require(surface != nullptr,
        "semantic picture-mask scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
            kIOReturnSuccess,
        "could not lock semantic picture-mask IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U && height == 48U &&
        row_bytes >= width * 4U,
        "unexpected semantic picture-mask IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto cyan = [](const std::uint8_t* value) {
        return value[0] >= 230U && value[1] >= 190U &&
            value[2] <= 24U && value[3] >= 240U;
    };
    const auto clear = [](const std::uint8_t* value) {
        return value[0] <= 16U && value[1] <= 16U &&
            value[2] <= 16U && value[3] >= 240U;
    };
    require(cyan(pixel(16U, 24U)),
        "retained picture mask lost its left opaque region");
    require(clear(pixel(32U, 24U)),
        "retained picture mask did not preserve its transparent gap");
    require(cyan(pixel(48U, 24U)),
        "retained picture mask lost its right opaque region");
    require(clear(pixel(4U, 24U)),
        "retained picture mask escaped its explicit bounds");
    if (output_path != nullptr && output_path[0] != '\0') {
        std::FILE* output = std::fopen(output_path, "wb");
        require(output != nullptr,
            "could not create semantic picture-mask capture");
        std::fprintf(output, "P6\n%zu %zu\n255\n", width, height);
        for (std::size_t y = 0; y < height; ++y) {
            for (std::size_t x = 0; x < width; ++x) {
                const std::uint8_t* source = pixel(x, y);
                const std::uint8_t rgb[]{
                    source[2], source[1], source[0]};
                require(std::fwrite(rgb, sizeof(rgb), 1U, output) == 1U,
                    "semantic picture-mask capture write failed");
            }
        }
        require(std::fclose(output) == 0,
            "semantic picture-mask capture close failed");
    }
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
            kIOReturnSuccess,
        "could not unlock semantic picture-mask IOSurface");
}

void verify_semantic_vector_mask_scene(IOSurfaceRef surface) {
    require(surface != nullptr,
        "semantic vector-mask scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
            kIOReturnSuccess,
        "could not lock semantic vector-mask IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 640U && height == 360U &&
        row_bytes >= width * 4U,
        "unexpected semantic vector-mask IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto cyan = [](const std::uint8_t* value) {
        return value[0] >= 240U && value[1] >= 190U &&
            value[2] <= 24U && value[3] >= 240U;
    };
    const auto clear = [](const std::uint8_t* value) {
        return value[0] <= 20U && value[1] <= 20U &&
            value[2] <= 20U && value[3] >= 240U;
    };
    require(cyan(pixel(280U, 180U)),
        "retained vector mask lost its interior coverage");
    require(clear(pixel(320U, 180U)),
        "retained vector-mask group XOR did not remove its island");
    require(clear(pixel(100U, 180U)),
        "retained vector mask escaped its path boundary");
    require(clear(pixel(500U, 180U)),
        "retained vector mask escaped its far boundary");
    require(clear(pixel(210U, 120U)),
        "retained vector-mask boolean difference did not remove its hole");
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess,
        "could not unlock semantic vector-mask IOSurface");
}

void verify_and_capture(IOSurfaceRef surface, const char* output_path) {
    require(surface != nullptr, "provider did not expose an IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not lock IOSurface");

    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U && height == 48U &&
        row_bytes >= width * 4U, "unexpected IOSurface storage");

    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const std::uint8_t* outside = pixel(2U, 2U);
    const std::uint8_t* clipped = pixel(12U, 20U);
    const std::uint8_t* inside = pixel(20U, 20U);
    std::fprintf(stderr,
        "IOSurface outside=%u,%u,%u,%u clipped=%u,%u,%u,%u "
        "inside=%u,%u,%u,%u row=%zu\n",
        outside[0], outside[1], outside[2], outside[3],
        clipped[0], clipped[1], clipped[2], clipped[3],
        inside[0], inside[1], inside[2], inside[3], row_bytes);

    if (output_path != nullptr && output_path[0] != '\0') {
        std::FILE* output = std::fopen(output_path, "wb");
        require(output != nullptr, "could not create capture");
        std::fprintf(output, "P6\n%zu %zu\n255\n", width, height);
        for (std::size_t y = 0; y < height; ++y) {
            for (std::size_t x = 0; x < width; ++x) {
                const std::uint8_t* source = pixel(x, y);
                const std::uint8_t rgb[] = {
                    source[2], source[1], source[0]
                };
                require(std::fwrite(rgb, sizeof(rgb), 1U, output) == 1U,
                    "capture write failed");
            }
        }
        require(std::fclose(output) == 0, "capture close failed");
    }

    require(outside[2] < 80U && outside[0] > outside[2],
        "clear-color pixel did not reach the IOSurface");
    require(std::memcmp(outside, clipped, 4U) == 0,
        "physical draw-state scissor did not preserve the clear color");
    require(inside[2] > 100U && inside[2] < 160U &&
        inside[2] > inside[1] * 2U &&
        inside[2] > inside[0] * 2U,
        "native primitive opacity did not reach the IOSurface");
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not unlock IOSurface");
}

void verify_direct2d_scene(IOSurfaceRef surface) {
    require(surface != nullptr, "Direct2D scene has no IOSurface");
    require(IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not lock Direct2D scene IOSurface");
    const auto* bytes = static_cast<const std::uint8_t*>(
        IOSurfaceGetBaseAddress(surface));
    const std::size_t width = IOSurfaceGetWidth(surface);
    const std::size_t height = IOSurfaceGetHeight(surface);
    const std::size_t row_bytes = IOSurfaceGetBytesPerRow(surface);
    require(bytes != nullptr && width == 64U && height == 48U &&
        row_bytes >= width * 4U,
        "unexpected Direct2D scene IOSurface storage");
    const auto pixel = [bytes, row_bytes](std::size_t x, std::size_t y) {
        return bytes + y * row_bytes + x * 4U;
    };
    const auto near_bgra = [](const std::uint8_t* value,
                              int blue,
                              int green,
                              int red) {
        constexpr int tolerance = 48;
        return std::abs(static_cast<int>(value[0]) - blue) <= tolerance &&
            std::abs(static_cast<int>(value[1]) - green) <= tolerance &&
            std::abs(static_cast<int>(value[2]) - red) <= tolerance &&
            value[3] >= 240U;
    };
    require(near_bgra(pixel(2U, 2U), 38, 26, 13),
        "Direct2D target clear color is missing");
    require(near_bgra(pixel(10U, 10U), 0, 0, 255),
        "Direct2D FillRectangle did not reach Metal");
    require(near_bgra(pixel(40U, 14U), 0, 255, 0),
        "Direct2D FillEllipse did not reach Metal");
    require(near_bgra(pixel(18U, 28U), 255, 0, 0),
        "Direct2D DrawRectangle did not reach Metal");
    require(near_bgra(pixel(46U, 36U), 255, 0, 255),
        "Direct2D FillRoundedRectangle did not reach Metal");
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) ==
        kIOReturnSuccess, "could not unlock Direct2D scene IOSurface");
}

} // namespace

namespace {
// Same canvas presentation/GPU_COMPLETE/IOSurface storage contract as the
// original glyph-sharing fixture. No extra queue wait, copy or global poll.
template<class Draw>
std::vector<std::uint8_t> render_retained_fixture(const provider_api& api,
    webscene_gpu_provider* provider, const webscene_gpu_canvas_configuration& configuration,
    progpu_native_engine* engine, Draw draw) {
    auto* canvas = api.create_canvas(provider, &configuration, 64U, 64U);
    require(canvas != nullptr, "hinted Dawn canvas creation failed");
    std::uintptr_t handle{};
    require(api.acquire(provider, canvas, &handle) == WEBSCENE_GPU_STATUS_SUCCESS && handle != 0U,
        "hinted Dawn canvas texture acquisition failed");
    auto texture = reinterpret_cast<WGPUTexture>(handle);
    WGPUTextureViewDescriptor descriptor = WGPU_TEXTURE_VIEW_DESCRIPTOR_INIT;
    auto view = resolve<WGPUProcTextureCreateView>(api, provider, "wgpuTextureCreateView")(texture, &descriptor);
    require(view != nullptr, "hinted Dawn canvas view creation failed");
    draw(engine, reinterpret_cast<std::uintptr_t>(view));
    resolve<WGPUProcTextureViewRelease>(api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture presented{};
    presented.struct_size = sizeof(presented);
    require(api.present(provider, canvas, &presented) == WEBSCENE_GPU_STATUS_SUCCESS &&
        presented.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (presented.flags & WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "hinted Dawn canvas GPU completion failed");
    auto surface = reinterpret_cast<IOSurfaceRef>(presented.shared_handle);
    require(surface != nullptr && IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) == kIOReturnSuccess,
        "hinted Dawn IOSurface lock failed");
    const auto* data = static_cast<const std::uint8_t*>(IOSurfaceGetBaseAddress(surface));
    const auto stride = IOSurfaceGetBytesPerRow(surface);
    require(data != nullptr && IOSurfaceGetWidth(surface) == 64U && IOSurfaceGetHeight(surface) == 64U &&
        stride >= 256U, "hinted Dawn IOSurface storage changed");
    std::vector<std::uint8_t> pixels(64U * 256U);
    for (std::size_t row = 0U; row < 64U; ++row) std::memcpy(pixels.data() + row * 256U, data + row * stride, 256U);
    require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) == kIOReturnSuccess,
        "hinted Dawn IOSurface unlock failed");
    api.release_external(provider, &presented);
    api.destroy_canvas(provider, canvas);
    return pixels;
}
} // namespace

#include "progpu_native_3d_pipeline_demand_fixture.hpp"
#include "progpu_native_mask_pipeline_demand_fixture.hpp"
#include "progpu_native_layer_pipeline_demand_fixture.hpp"
#include "progpu_native_picture_pipeline_reuse_fixture.hpp"

int main(int argc, char** argv) {
    if (argc == 4 && (std::strcmp(argv[2], "--layer-pipelines") == 0 ||
                     std::strcmp(argv[2], "--layer-pipelines-baseline") == 0)) {
        return verify_layer_pipeline_demand(argv[1], argv[3],
            std::strcmp(argv[2], "--layer-pipelines-baseline") == 0);
    }
    if (argc == 4 && (std::strcmp(argv[2], "--picture-pipelines") == 0 ||
                     std::strcmp(argv[2], "--picture-pipelines-baseline") == 0)) {
        return verify_picture_pipeline_reuse(argv[1], argv[3],
            std::strcmp(argv[2], "--picture-pipelines-baseline") == 0);
    }
    if (argc == 4 && (std::strcmp(argv[2], "--mask-pipelines") == 0 ||
                     std::strcmp(argv[2], "--mask-pipelines-baseline") == 0)) {
        return verify_mask_pipeline_demand(argv[1], argv[3],
            std::strcmp(argv[2], "--mask-pipelines-baseline") == 0);
    }
    if (argc == 4 && (std::strcmp(argv[2], "--3d-pipelines") == 0 ||
                     std::strcmp(argv[2], "--3d-pipelines-baseline") == 0)) {
        return verify_3d_pipeline_demand(argv[1], argv[3],
            std::strcmp(argv[2], "--3d-pipelines-baseline") == 0);
    }
    const auto corpus_started = std::chrono::steady_clock::now();
    const auto report_phase = [&](const char* label) {
        const auto seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - corpus_started).count();
        std::fprintf(stderr, "WebScene phase: %s at %.3f seconds\n", label, seconds);
    };
    require(argc == 2 || argc == 3,
        "usage: test PROVIDER_DYLIB [CAPTURE_PPM]");
    void* module = dlopen(argv[1], RTLD_NOW | RTLD_LOCAL);
    require(module != nullptr, dlerror());
    provider_api api(module);
    require(api.get_abi_version() == WEBSCENE_GPU_PROVIDER_ABI_VERSION,
        "provider ABI mismatch");

    webscene_gpu_provider_info provider_info{};
    provider_info.struct_size = sizeof(provider_info);
    require(api.get_info(&provider_info) != 0U &&
        provider_info.abi_version == WEBSCENE_GPU_PROVIDER_ABI_VERSION &&
        (provider_info.capabilities & WEBSCENE_GPU_CAPABILITY_WEBGPU) != 0U,
        "provider does not report WebGPU support");

    webscene_gpu_provider_options provider_options{};
    provider_options.struct_size = sizeof(provider_options);
    provider_options.required_capabilities =
        WEBSCENE_GPU_CAPABILITY_WEBGPU;
    webscene_gpu_provider* provider = api.create(&provider_options);
    require(provider != nullptr, "provider creation failed");
    WGPUDevice device = create_device(api, provider);
    WGPUQueue queue = resolve<WGPUProcDeviceGetQueue>(
        api, provider, "wgpuDeviceGetQueue")(device);
    require(queue != nullptr, "device queue unavailable");

    resolver_context resolver{&api, provider};
    progpu_native_dawn_engine_options engine_options{};
    engine_options.struct_size = sizeof(engine_options);
    engine_options.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    engine_options.adapter_abi_version =
        PROGPU_NATIVE_DAWN_ADAPTER_ABI_VERSION;
    engine_options.provider_abi_version =
        WEBSCENE_GPU_PROVIDER_ABI_VERSION;
    engine_options.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    engine_options.resolver_context = &resolver;
    engine_options.resolve_proc = resolve_for_progpu;
    engine_options.instance = reinterpret_cast<std::uintptr_t>(
        api.get_instance(provider));
    engine_options.device = reinterpret_cast<std::uintptr_t>(device);
    engine_options.queue = reinterpret_cast<std::uintptr_t>(queue);
    progpu_native_engine* engine{};
    require(progpu_native_dawn_engine_create(&engine_options, &engine) ==
        PROGPU_NATIVE_STATUS_SUCCESS && engine != nullptr,
        "ProGPU Dawn engine creation failed");

    namespace d2d = progpu::native::direct2d::compat;
    namespace native_com = progpu::native::com;
    d2d::factory* raw_d2d_factory = nullptr;
    require(d2d::create_factory(&raw_d2d_factory) == native_com::ok &&
        raw_d2d_factory != nullptr,
        "portable Direct2D factory creation failed");
    native_com::pointer<d2d::factory> d2d_factory;
    d2d_factory.attach(raw_d2d_factory);
    native_com::pointer<d2d::scene_factory_native> d2d_scene_factory;
    require(d2d_factory.as(
            d2d::scene_factory_native_interface_id,
            d2d_scene_factory) == native_com::ok &&
        d2d_scene_factory,
        "portable Direct2D scene factory query failed");
    const d2d::scene_render_target_properties d2d_target_properties{
        64U, 48U, 96.0F, 96.0F, 9001U, 1U};
    d2d::render_target* raw_d2d_target = nullptr;
    require(d2d_scene_factory->CreateSceneRenderTarget(
            &d2d_target_properties,
            &raw_d2d_target) == native_com::ok &&
        raw_d2d_target != nullptr,
        "portable Direct2D target creation failed");
    native_com::pointer<d2d::render_target> d2d_target;
    d2d_target.attach(raw_d2d_target);

    const d2d::color_f d2d_red{1.0F, 0.0F, 0.0F, 1.0F};
    const d2d::color_f d2d_green{0.0F, 1.0F, 0.0F, 1.0F};
    const d2d::color_f d2d_blue{0.0F, 0.0F, 1.0F, 1.0F};
    const d2d::color_f d2d_magenta{1.0F, 0.0F, 1.0F, 1.0F};
    d2d::solid_color_brush* raw_d2d_red_brush = nullptr;
    d2d::solid_color_brush* raw_d2d_green_brush = nullptr;
    d2d::solid_color_brush* raw_d2d_blue_brush = nullptr;
    d2d::solid_color_brush* raw_d2d_magenta_brush = nullptr;
    require(d2d_target->CreateSolidColorBrush(
            &d2d_red, nullptr, &raw_d2d_red_brush) == native_com::ok &&
        d2d_target->CreateSolidColorBrush(
            &d2d_green, nullptr, &raw_d2d_green_brush) == native_com::ok &&
        d2d_target->CreateSolidColorBrush(
            &d2d_blue, nullptr, &raw_d2d_blue_brush) == native_com::ok &&
        d2d_target->CreateSolidColorBrush(
            &d2d_magenta, nullptr, &raw_d2d_magenta_brush) == native_com::ok &&
        raw_d2d_red_brush != nullptr && raw_d2d_green_brush != nullptr &&
        raw_d2d_blue_brush != nullptr && raw_d2d_magenta_brush != nullptr,
        "portable Direct2D brush creation failed");
    native_com::pointer<d2d::solid_color_brush> d2d_red_brush;
    native_com::pointer<d2d::solid_color_brush> d2d_green_brush;
    native_com::pointer<d2d::solid_color_brush> d2d_blue_brush;
    native_com::pointer<d2d::solid_color_brush> d2d_magenta_brush;
    d2d_red_brush.attach(raw_d2d_red_brush);
    d2d_green_brush.attach(raw_d2d_green_brush);
    d2d_blue_brush.attach(raw_d2d_blue_brush);
    d2d_magenta_brush.attach(raw_d2d_magenta_brush);
    d2d_target->BeginDraw();
    const d2d::color_f d2d_clear{0.05F, 0.1F, 0.15F, 1.0F};
    const d2d::rectangle_f d2d_rectangle{4.0F, 4.0F, 20.0F, 20.0F};
    const d2d::ellipse d2d_ellipse{{40.0F, 14.0F}, 8.0F, 8.0F};
    const d2d::rectangle_f d2d_stroked_rectangle{
        8.0F, 28.0F, 28.0F, 42.0F};
    const d2d::rounded_rectangle d2d_rounded_rectangle{
        {36.0F, 28.0F, 56.0F, 44.0F}, 4.0F, 4.0F};
    d2d_target->Clear(&d2d_clear);
    d2d_target->FillRectangle(
        &d2d_rectangle, static_cast<d2d::brush*>(d2d_red_brush.get()));
    d2d_target->FillEllipse(
        &d2d_ellipse, static_cast<d2d::brush*>(d2d_green_brush.get()));
    d2d_target->DrawRectangle(
        &d2d_stroked_rectangle,
        static_cast<d2d::brush*>(d2d_blue_brush.get()),
        3.0F,
        nullptr);
    d2d_target->FillRoundedRectangle(
        &d2d_rounded_rectangle,
        static_cast<d2d::brush*>(d2d_magenta_brush.get()));
    require(d2d_target->EndDraw(nullptr, nullptr) == native_com::ok,
        "portable Direct2D recording failed");
    native_com::pointer<d2d::scene_render_target_native> d2d_scene_target;
    require(d2d_target.as(
            d2d::scene_render_target_native_interface_id,
            d2d_scene_target) == native_com::ok &&
        d2d_scene_target,
        "portable Direct2D scene target query failed");

    webscene_gpu_canvas_configuration d2d_canvas_configuration{};
    d2d_canvas_configuration.struct_size = sizeof(d2d_canvas_configuration);
    d2d_canvas_configuration.device = reinterpret_cast<std::uintptr_t>(device);
    d2d_canvas_configuration.usage = WGPUTextureUsage_RenderAttachment |
        WGPUTextureUsage_CopySrc;
    d2d_canvas_configuration.pixel_format =
        WEBSCENE_GPU_PIXEL_FORMAT_BGRA8_UNORM;
    d2d_canvas_configuration.alpha_mode =
        WEBSCENE_GPU_ALPHA_MODE_PREMULTIPLIED;
    d2d_canvas_configuration.buffer_count = 2U;
    webscene_gpu_canvas* d2d_canvas = api.create_canvas(
        provider, &d2d_canvas_configuration, 64U, 48U);
    require(d2d_canvas != nullptr, "Direct2D canvas creation failed");
    std::uintptr_t d2d_texture_handle = 0U;
    require(api.acquire(provider, d2d_canvas, &d2d_texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        d2d_texture_handle != 0U,
        "Direct2D canvas acquisition failed");
    auto d2d_texture = reinterpret_cast<WGPUTexture>(d2d_texture_handle);
    WGPUTextureViewDescriptor d2d_view_descriptor =
        WGPU_TEXTURE_VIEW_DESCRIPTOR_INIT;
    WGPUTextureView d2d_view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        d2d_texture, &d2d_view_descriptor);
    require(d2d_view != nullptr, "Direct2D target view creation failed");
    std::vector<std::byte> d2d_scene_scratch(
        static_cast<std::size_t>(d2d_scene_target->GetRequiredSceneSize()));
    progpu_native_scene_metrics d2d_scene_metrics{};
    d2d_scene_metrics.struct_size = sizeof(d2d_scene_metrics);
    progpu_native_scene_frame_metrics d2d_frame_metrics{};
    d2d_frame_metrics.struct_size = sizeof(d2d_frame_metrics);
    d2d::scene_submission_diagnostics d2d_diagnostics{};
    const d2d::scene_render_options d2d_render_options{
        reinterpret_cast<std::uintptr_t>(d2d_view),
        PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET};
    require(d2d::render_scene_target(
            d2d_scene_target.get(),
            engine,
            d2d_render_options,
            d2d_scene_scratch,
            &d2d_scene_metrics,
            &d2d_frame_metrics,
            &d2d_diagnostics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        d2d_diagnostics.stage == d2d::scene_submission_stage::none &&
        d2d_scene_metrics.draw_count == 4U &&
        d2d_frame_metrics.command_count == 4U &&
        d2d_frame_metrics.submission_count == 1U,
        "portable Direct2D scene submission failed");
    std::uint64_t d2d_submission = 0U;
    require(progpu_native_engine_get_last_submission(
            engine, &d2d_submission) == PROGPU_NATIVE_STATUS_SUCCESS &&
        d2d_submission != 0U,
        "Direct2D submission token unavailable");
    std::uint8_t d2d_complete = 0U;
    require(progpu_native_engine_poll_submission(
            engine, d2d_submission, 1U, &d2d_complete) ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        d2d_complete != 0U,
        "Direct2D scene submission did not complete");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(d2d_view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(d2d_texture);
    webscene_gpu_external_texture d2d_external{};
    d2d_external.struct_size = sizeof(d2d_external);
    require(api.present(provider, d2d_canvas, &d2d_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        d2d_external.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (d2d_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "Direct2D canvas presentation failed");
    verify_direct2d_scene(
        reinterpret_cast<IOSurfaceRef>(d2d_external.shared_handle));
    api.release_external(provider, &d2d_external);
    api.destroy_canvas(provider, d2d_canvas);

    auto semantic_scene = create_semantic_scene_stream(1U, 2U);
    progpu_native_scene_metrics scene_metrics{};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        semantic_scene.data(),
        semantic_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.draw_count == 1U && scene_metrics.flags == 0U,
        "semantic scene snapshot update failed");
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        semantic_scene.data(),
        semantic_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        (scene_metrics.flags &
            PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED) != 0U,
        "unchanged semantic scene snapshot was not retained");

    auto mutated_same_generation = semantic_scene;
    mutated_same_generation.back() = std::byte{0x33};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        mutated_same_generation.data(),
        mutated_same_generation.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        scene_metrics.validation_error ==
            PROGPU_NATIVE_SCENE_VALIDATION_GENERATION,
        "mutable same-generation semantic scene did not fail closed");

    auto regressing_resource = create_semantic_scene_stream(2U, 1U);
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        regressing_resource.data(),
        regressing_resource.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        scene_metrics.validation_error ==
            PROGPU_NATIVE_SCENE_VALIDATION_GENERATION,
        "regressing semantic resource generation did not fail closed");

    auto next_semantic_scene = create_semantic_scene_stream(2U, 3U);
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        next_semantic_scene.data(),
        next_semantic_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "next semantic scene generation failed");
    auto malformed_scene = next_semantic_scene;
    progpu_native_scene_command malformed_command{};
    std::memcpy(&malformed_command, malformed_scene.data() + 80U,
        sizeof(malformed_command));
    malformed_command.kind = PROGPU_NATIVE_SCENE_COMMAND_RESTORE;
    malformed_command.resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::memcpy(malformed_scene.data() + 80U, &malformed_command,
        sizeof(malformed_command));
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        malformed_scene.data(),
        malformed_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        scene_metrics.validation_error == PROGPU_NATIVE_SCENE_VALIDATION_STACK,
        "malformed semantic scene stack did not fail transactionally");
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        next_semantic_scene.data(),
        next_semantic_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        (scene_metrics.flags &
            PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED) != 0U,
        "failed semantic update mutated the retained snapshot");

    webscene_gpu_canvas_configuration canvas_configuration{};
    canvas_configuration.struct_size = sizeof(canvas_configuration);
    canvas_configuration.device = reinterpret_cast<std::uintptr_t>(device);
    canvas_configuration.usage = WGPUTextureUsage_RenderAttachment |
        WGPUTextureUsage_CopySrc;
    canvas_configuration.pixel_format =
        WEBSCENE_GPU_PIXEL_FORMAT_BGRA8_UNORM;
    canvas_configuration.alpha_mode =
        WEBSCENE_GPU_ALPHA_MODE_PREMULTIPLIED;
    canvas_configuration.buffer_count = 3U;
    std::array<progpu_native_engine*, 2U> picture_engines{};
    for (auto& picture_engine : picture_engines) {
        require(progpu_native_dawn_engine_create(&engine_options, &picture_engine) ==
                PROGPU_NATIVE_STATUS_SUCCESS && picture_engine != nullptr,
            "axis picture Dawn engine creation failed");
    }
    std::uint64_t retained_calls = 0U;
    double canvas_seconds = 0.0, render_seconds = 0.0, present_seconds = 0.0;
    const auto report_retained_cost = [&] {
        std::fprintf(stderr, "WebScene retained calls=%llu create-canvas=%.3f render=%.3f present=%.3f seconds\n",
            static_cast<unsigned long long>(retained_calls), canvas_seconds, render_seconds, present_seconds);
    };
    struct retained_canvas_pool final {
        const provider_api& api;
        webscene_gpu_provider* provider;
        const webscene_gpu_canvas_configuration& configuration;
        struct slot final {
            std::uint32_t width{};
            std::uint32_t height{};
            webscene_gpu_canvas* canvas{};
        };
        std::vector<slot> slots;

        webscene_gpu_canvas* acquire(std::uint32_t width, std::uint32_t height) {
            for (const auto& entry : slots) {
                if (entry.width == width && entry.height == height) {
                    return entry.canvas;
                }
            }
            auto* created = api.create_canvas(provider, &configuration, width, height);
            if (created != nullptr) {
                slots.push_back({width, height, created});
            }
            return created;
        }

        void retire(webscene_gpu_canvas* canvas) {
            if (canvas == nullptr) {
                return;
            }
            for (auto it = slots.begin(); it != slots.end(); ++it) {
                if (it->canvas == canvas) {
                    slots.erase(it);
                    break;
                }
            }
            api.destroy_canvas(provider, canvas);
        }

        void clear() {
            for (const auto& entry : slots) {
                api.destroy_canvas(provider, entry.canvas);
            }
            slots.clear();
        }

        ~retained_canvas_pool() {
            clear();
        }
    } retained_canvases{api, provider, canvas_configuration, {}};
    {
        // Overlap compilation of late fixed pipeline families with the retained
        // presentation loop on the shared device without altering engine state.
        std::size_t header_bytes = 0U;
        if (progpu_native_engine_write_pipeline_record(engine, nullptr, 0U, &header_bytes) ==
                PROGPU_NATIVE_STATUS_SUCCESS &&
            header_bytes >= sizeof(progpu::native::pipeline_record::header)) {
            std::vector<std::byte> current_record(header_bytes);
            if (progpu_native_engine_write_pipeline_record(
                    engine, current_record.data(), current_record.size(), &header_bytes) ==
                    PROGPU_NATIVE_STATUS_SUCCESS &&
                header_bytes >= sizeof(progpu::native::pipeline_record::header)) {
                progpu::native::pipeline_record::header identity{};
                std::memcpy(&identity, current_record.data(), sizeof(identity));
                const auto make_key = [](progpu::native::pipeline_family family, std::uint32_t recipe = 0U) {
                    progpu::native::pipeline_key value{};
                    value.family = static_cast<std::uint16_t>(family);
                    value.recipe = recipe;
                    return value;
                };
                const std::array prewarm_keys{
                    make_key(progpu::native::pipeline_family::rgb_glyph_raster, 0U),
                    make_key(progpu::native::pipeline_family::rgb_glyph_raster, 1U),
                    make_key(progpu::native::pipeline_family::rgb_glyph_composite, 0U),
                    make_key(progpu::native::pipeline_family::rgb_glyph_composite, 1U),
                    make_key(progpu::native::pipeline_family::rgb_glyph_composite, 2U),
                    make_key(progpu::native::pipeline_family::hit_test, 0U),
                    make_key(progpu::native::pipeline_family::hit_test, 1U),
                    make_key(progpu::native::pipeline_family::hit_test, 2U),
                    make_key(progpu::native::pipeline_family::retained_3d, 0U),
                    make_key(progpu::native::pipeline_family::group_effect, 0U),
                    make_key(progpu::native::pipeline_family::advanced_group_blend, 0U),
                    make_key(progpu::native::pipeline_family::destination_blend, 0U),
                    make_key(progpu::native::pipeline_family::image_mask, 0U),
                };
                std::vector<std::byte> prewarm_record(
                    sizeof(progpu::native::pipeline_record::header) +
                    prewarm_keys.size() * sizeof(progpu::native::pipeline_key));
                const auto written = progpu::native::pipeline_record::write(
                    prewarm_record, identity, prewarm_keys);
                if (written == prewarm_record.size() &&
                    progpu_native_engine_read_pipeline_record(
                        engine, prewarm_record.data(), prewarm_record.size()) ==
                        PROGPU_NATIVE_STATUS_SUCCESS) {
                    (void)progpu_native_engine_prewarm(engine);
                }
            }
        }
    }
    report_phase("retained source frames begin");
    const auto render_retained_scene =
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions,
            std::uint64_t scene_id, std::uint32_t draws, std::uint32_t commands,
            progpu_native_layer_metrics* layers = nullptr,
            progpu_native_scene_frame_metrics* observed_frame = nullptr, float dpi = 1.0F,
            const progpu_native_scene_presentation* presentation = nullptr,
            progpu_native_status expected_status = PROGPU_NATIVE_STATUS_SUCCESS,
            bool expect_picture_rejection = false,
            std::uint32_t target_extent = 64U,
            const progpu_native_scene_picture_image* capture_frame = nullptr,
            progpu_native_engine* diagnostic_engine = nullptr,
            std::uint32_t rectangular_height = 0U,
            std::uint64_t maximum_submissions = 0U) {
            require((rectangular_height == 0U && (target_extent == 64U || target_extent == 128U)) ||
                (capture_frame == nullptr && (target_extent == 96U || target_extent == 128U) && rectangular_height == 64U),
                "retained Dawn fixture target extent is unsupported");
            const auto target_width = capture_frame != nullptr ? capture_frame->width : target_extent;
            const auto target_height = capture_frame != nullptr ? capture_frame->height :
                rectangular_height != 0U ? rectangular_height : target_extent;
            require(capture_frame == nullptr || (target_width == 32U && target_height == 24U),
                "sampler Dawn diagnostic physical frame is unsupported");
            const auto target_row_bytes = target_width * 4U;
            auto* picture_engine = diagnostic_engine != nullptr ? diagnostic_engine : picture_engines[reference ? 1U : 0U];
            if (retained_calls != 0U && retained_calls % 100U == 0U) report_retained_cost();
            ++retained_calls;
            const auto canvas_started = std::chrono::steady_clock::now();
            auto* picture_canvas = retained_canvases.acquire(target_width, target_height);
            canvas_seconds += std::chrono::duration<double>(std::chrono::steady_clock::now() - canvas_started).count();
            require(picture_canvas != nullptr, "axis picture canvas creation failed");
            std::uintptr_t handle{};
            require(api.acquire(provider, picture_canvas, &handle) == WEBSCENE_GPU_STATUS_SUCCESS && handle != 0U,
                "axis picture texture acquisition failed");
            auto picture_texture = reinterpret_cast<WGPUTexture>(handle);
            WGPUTextureViewDescriptor descriptor = WGPU_TEXTURE_VIEW_DESCRIPTOR_INIT;
            auto picture_view = resolve<WGPUProcTextureCreateView>(api, provider,
                "wgpuTextureCreateView")(picture_texture, &descriptor);
            require(picture_view != nullptr, "axis picture view creation failed");
            progpu_native_scene_metrics update{};
            update.struct_size = sizeof(update);
            require(progpu_native_engine_update_scene(picture_engine, stream.data(), stream.size(), &update) ==
                    PROGPU_NATIVE_STATUS_SUCCESS && update.draw_count == draws,
                "axis picture Dawn snapshot failed");
            progpu_native_scene_frame frame{};
            frame.struct_size = sizeof(frame);
            frame.width = target_width;
            frame.height = target_height;
            frame.dpi_scale = dpi;
            frame.target_view = reinterpret_cast<std::uintptr_t>(picture_view);
            frame.clear_color = capture_frame != nullptr ? capture_frame->clear_color : progpu_native_color{0, 0, 0, 1};
            frame.scene_id = scene_id;
            frame.generation = generation;
            if (presentation != nullptr) {
                frame.flags |= PROGPU_NATIVE_SCENE_FRAME_PRESENTATION;
                frame.presentation = *presentation;
            }
            progpu_native_scene_frame_metrics metrics{};
            metrics.struct_size = sizeof(metrics);
            std::uint64_t before{};
            require(progpu_native_engine_get_last_submission(picture_engine, &before) == PROGPU_NATIVE_STATUS_SUCCESS,
                "retained Dawn submission query failed");
            const auto render_started = std::chrono::steady_clock::now();
            const auto rendered = progpu_native_engine_render_scene(picture_engine, &frame, &metrics);
            render_seconds += std::chrono::duration<double>(std::chrono::steady_clock::now() - render_started).count();
            if (expected_status != PROGPU_NATIVE_STATUS_SUCCESS || expect_picture_rejection) {
                std::uint64_t after{};
                require(progpu_native_engine_get_last_submission(picture_engine, &after) == PROGPU_NATIVE_STATUS_SUCCESS &&
                    before == after, "rejected Dawn frame changed the original submission timeline");
                if (expect_picture_rejection) {
                    require(expected_status == PROGPU_NATIVE_STATUS_SUCCESS &&
                        rendered == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && update.draw_count == 1U &&
                        metrics.command_count == 0U && metrics.submission_count == 0U,
                        "mapped prohibited Dawn picture contract was rendered or submitted");
                } else {
                    require(expected_status == PROGPU_NATIVE_STATUS_UNSUPPORTED && rendered == expected_status &&
                        metrics.submission_count == 0U, "unsupported derivative Dawn frame did not reject before submission");
                }
                if (observed_frame != nullptr) *observed_frame = metrics;
                resolve<WGPUProcTextureViewRelease>(api, provider, "wgpuTextureViewRelease")(picture_view);
                resolve<WGPUProcTextureRelease>(api, provider, "wgpuTextureRelease")(picture_texture);
                retained_canvases.retire(picture_canvas);
                return std::vector<std::uint8_t>{};
            }
            // Existing callers retain exact counts. Only an explicit bounded
            // dependency graph may supply an upper count for retained mutations.
            require(rendered == PROGPU_NATIVE_STATUS_SUCCESS && metrics.command_count == commands &&
                (maximum_submissions == 0U ? metrics.submission_count == submissions :
                    metrics.submission_count >= submissions && metrics.submission_count <= maximum_submissions),
                "axis picture Dawn render failed");
            if (observed_frame != nullptr) *observed_frame = metrics;
            if (layers != nullptr)
                require(progpu_native_engine_get_layer_metrics(picture_engine, layers) == PROGPU_NATIVE_STATUS_SUCCESS,
                    "original shader Dawn layer metrics unavailable");
            resolve<WGPUProcTextureViewRelease>(api, provider, "wgpuTextureViewRelease")(picture_view);
            resolve<WGPUProcTextureRelease>(api, provider, "wgpuTextureRelease")(picture_texture);
            webscene_gpu_external_texture presented{};
            presented.struct_size = sizeof(presented);
            const auto present_started = std::chrono::steady_clock::now();
            require(api.present(provider, picture_canvas, &presented) == WEBSCENE_GPU_STATUS_SUCCESS &&
                presented.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
                (presented.flags & WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
                "axis picture Dawn GPU completion failed");
            present_seconds += std::chrono::duration<double>(std::chrono::steady_clock::now() - present_started).count();
            auto surface = reinterpret_cast<IOSurfaceRef>(presented.shared_handle);
            require(surface != nullptr && IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
                kIOReturnSuccess, "axis picture IOSurface lock failed");
            const auto* data = static_cast<const std::uint8_t*>(IOSurfaceGetBaseAddress(surface));
            const auto stride = IOSurfaceGetBytesPerRow(surface);
            require(data != nullptr && IOSurfaceGetWidth(surface) == target_width &&
                IOSurfaceGetHeight(surface) == target_height && stride >= target_row_bytes,
                "axis picture IOSurface storage is invalid");
            // The configured surface is explicitly BGRA8; normalize this
            // readback to the shared fixture's RGBA byte order, without color
            // conversion or changing the actual premultiplied values.
            std::vector<std::uint8_t> pixels(target_height * target_row_bytes);
            for (std::size_t row = 0U; row < target_height; ++row)
                std::memcpy(pixels.data() + row * target_row_bytes, data + row * stride, target_row_bytes);
            for (std::size_t i = 0U; i < pixels.size(); i += 4U)
                std::swap(pixels[i], pixels[i + 2U]);
            require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) == kIOReturnSuccess,
                "axis picture IOSurface unlock failed");
            api.release_external(provider, &presented);
            return pixels;
        };
    const auto render_picture =
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions) {
            return render_retained_scene(reference, stream, generation, submissions, 0x9491U, 1U, 1U,
                nullptr, nullptr, 1.0F, nullptr, PROGPU_NATIVE_STATUS_SUCCESS, submissions == 0U);
        };
    progpu::native::tests::verify_picture_axis_presentation(render_picture, require);
    progpu::native::tests::verify_picture_resource_ownership(render_picture, require);
    progpu::native::tests::verify_picture_layer_presentation(render_picture, require);
    progpu::native::direct2d::tests::verify_gradient_stop_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation) {
            return render_retained_scene(reference, stream, generation, 1U, 0x95C5U, 1U, 1U);
        }, require);
    progpu::native::direct2d::tests::verify_gradient_interval_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation) {
            return render_retained_scene(reference, stream, generation, 1U, 0x95C7U, 1U, 1U);
        }, require);
    progpu::native::direct2d::tests::verify_compatible_dpi_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions) {
            return render_retained_scene(reference, stream, generation, submissions, 0x95CAU, 1U, 1U);
        }, require);
    progpu::native::tests::verify_original_shader_effect_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation,
            progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& frame) {
            return render_retained_scene(reference, stream, generation, 1U, 0x9493U, 1U, 3U, &layers, &frame);
        }, require);
    const progpu::native::tests::sampler_reference_api reference_api{
#define PROGPU_LOAD_SAMPLER_PROC(name) resolve<WGPUProc##name>(api, provider, "wgpu" #name),
        PROGPU_SAMPLER_REFERENCE_PROCS(PROGPU_LOAD_SAMPLER_PROC)
#undef PROGPU_LOAD_SAMPLER_PROC
    };
    const auto sampler_readback = [&](WGPUBuffer buffer, std::size_t size) {
        struct mapping_request {
            std::mutex mutex;
            std::condition_variable changed;
            bool complete{};
            WGPUMapAsyncStatus status{};
        } mapped;
        WGPUBufferMapCallbackInfo callback = WGPU_BUFFER_MAP_CALLBACK_INFO_INIT;
        callback.mode = WGPUCallbackMode_AllowSpontaneous;
        callback.userdata1 = &mapped;
        callback.callback = [](WGPUMapAsyncStatus status, WGPUStringView, void* userdata1, void*) {
            auto* request = static_cast<mapping_request*>(userdata1);
            {
                std::lock_guard lock(request->mutex);
                request->status = status;
                request->complete = true;
                request->changed.notify_one();
            }
        };
        resolve<WGPUProcBufferMapAsync>(api, provider, "wgpuBufferMapAsync")(
            buffer, WGPUMapMode_Read, 0U, size, callback);
        wait_for_request(mapped, "native sampler Dawn readback mapping timed out");
        require(mapped.status == WGPUMapAsyncStatus_Success, "native sampler Dawn readback mapping failed");
        const auto* bytes = static_cast<const std::uint8_t*>(
            resolve<WGPUProcBufferGetConstMappedRange>(api, provider, "wgpuBufferGetConstMappedRange")(buffer, 0U, size));
        require(bytes != nullptr, "native sampler Dawn readback range unavailable");
        std::vector<std::uint8_t> result(bytes, bytes + size);
        resolve<WGPUProcBufferUnmap>(api, provider, "wgpuBufferUnmap")(buffer);
        return result;
    };
    {
    std::array<std::array<progpu_native_engine*, 2U>, 2U> sampler_engines{};
    std::array<progpu_native_engine*, 2U> capture_engines{};
    const auto create_sampler_engine = [&](bool four_load, bool capture) {
        auto options = engine_options;
        options.flags = four_load ? PROGPU_NATIVE_ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING : 0U;
        if (capture) options.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM;
        progpu_native_engine* selected{};
        require(progpu_native_dawn_engine_create(&options, &selected) == PROGPU_NATIVE_STATUS_SUCCESS && selected,
            "sampler policy Dawn engine creation failed");
        return selected;
    };
    progpu::native::tests::shader_sampler_gpu_reference raw_sampler(reference_api, device, queue);
    progpu::native::tests::verify_original_shader_sampler_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions,
            std::uint32_t commands, std::uint32_t target_extent,
            progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& frame, bool four_load) {
            progpu_native_engine* selected{};
            if (generation >= 14U) {
                auto*& retained = sampler_engines[four_load ? 1U : 0U][reference ? 1U : 0U];
                if (!retained) retained = create_sampler_engine(four_load, false);
                selected = retained;
            }
            return render_retained_scene(reference, stream, generation, submissions, 0x9494U, 1U, commands,
                &layers, &frame, 1.0F, nullptr, PROGPU_NATIVE_STATUS_SUCCESS, false, target_extent, nullptr, selected);
        }, require, [&](bool four_load, const auto& stream, const progpu_native_scene_header& header,
            const progpu_native_scene_picture_image& picture) {
            auto*& capture_engine = capture_engines[four_load ? 1U : 0U];
            if (!capture_engine) capture_engine = create_sampler_engine(four_load, true);
            std::array<std::vector<std::uint8_t>, 2U> pixels;
            for (auto& replay : pixels)
                replay = raw_sampler.capture([&](WGPUTextureView target_view) {
                    progpu::native::tests::replay_original_shader_sampler_capture(capture_engine,
                        reinterpret_cast<std::uintptr_t>(target_view), stream, header, picture, require);
                }, sampler_readback, require);
            return pixels;
        }, [&](std::uint32_t variant) { return raw_sampler.render(variant, sampler_readback, require); });
    for (auto& policy : sampler_engines)
        for (auto* selected : policy) if (selected) progpu_native_engine_destroy(selected);
    for (auto* selected : capture_engines) if (selected) progpu_native_engine_destroy(selected);
    }
    {
        std::array<std::array<progpu_native_engine*, 2U>, 2U> animation_engines{};
        const auto render_animated_sampler = [&](bool absolute, bool reference, const auto& stream,
                const progpu_native_scene_header& header, std::uint64_t submissions,
                progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& frame) {
                auto*& selected = animation_engines[absolute ? 1U : 0U][reference ? 1U : 0U];
                if (!selected)
                    require(progpu_native_dawn_engine_create(&engine_options, &selected) == PROGPU_NATIVE_STATUS_SUCCESS && selected,
                        "animated sampler Dawn engine creation failed");
                return render_retained_scene(reference, stream, header.generation, submissions,
                    header.scene_id, 1U, 5U, &layers, &frame, 1.0F, nullptr,
                    PROGPU_NATIVE_STATUS_SUCCESS, false, 64U, nullptr, selected);
            };
        progpu::native::tests::verify_shader_sampler_animation_pixels(render_animated_sampler,require);
        progpu::native::tests::verify_sampler_transform_animation_pixels(render_animated_sampler,require);
        progpu::native::tests::verify_shader_drawing_image_pixels(render_animated_sampler,require);
        progpu::native::tests::verify_shader_visual_brush_pixels(render_animated_sampler,require);
        if (!animation_engines[0][0])
            require(progpu_native_dawn_engine_create(&engine_options,&animation_engines[0][0]) ==
                PROGPU_NATIVE_STATUS_SUCCESS && animation_engines[0][0],"cache sampler Dawn owner");
        const auto cache_limits=progpu::native::tests::read_owned_cache_raster_limits(animation_engines[0][0],require);
        progpu::native::tests::verify_shader_bitmap_cache_pixels(render_animated_sampler,require,cache_limits);
        for (auto& family : animation_engines)
            for (auto* selected : family) if (selected) progpu_native_engine_destroy(selected);
    }
    {
        std::array<std::array<progpu_native_engine*, 2U>, 2U> drawing_engines{};
        progpu::native::tests::verify_ordinary_drawing_image_brush_pixels(
            [&](bool explicit_bounds, bool reference, const auto& stream,
                const progpu_native_scene_header& header, progpu_native_scene_frame_metrics& frame) {
                auto*& selected = drawing_engines[explicit_bounds ? 1U : 0U][reference ? 1U : 0U];
                if (!selected)
                    require(progpu_native_dawn_engine_create(&engine_options, &selected) == PROGPU_NATIVE_STATUS_SUCCESS && selected,
                        "ordinary DrawingImage Dawn engine creation failed");
                return render_retained_scene(reference, stream, header.generation, 1U,
                    header.scene_id, 2U, 10U, nullptr, &frame, 1.0F, nullptr,
                    PROGPU_NATIVE_STATUS_SUCCESS, false, 64U, nullptr, selected);
            }, require);
        for (auto& family : drawing_engines)
            for (auto* selected : family) if (selected) progpu_native_engine_destroy(selected);
    }
    progpu::native::tests::verify_original_shader_derivative_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation,
            const progpu::native::tests::shader_derivative_frame_case& test,
            progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
            const progpu_native_scene_presentation presentation{
                sizeof(presentation), test.viewport_x, 0U, 64U - test.viewport_x, 64U, test.dpi, test.dpi, 0U};
            return render_retained_scene(reference, stream, generation, 1U, 0x9495U, 1U, 3U, &layers, &metrics,
                test.dpi, test.mapped ? &presentation : nullptr, test.expected);
        }, require);
    progpu::native::tests::verify_original_shader_padding_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation,
            const progpu::native::tests::shader_padding_case& test, std::uint32_t commands,
            std::uint32_t submissions, progpu_native_layer_metrics& layers,
            progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, generation, submissions, 0x9496U, 1U, commands,
                &layers, &metrics, test.dpi, nullptr, test.expected);
        }, require);
    progpu::native::tests::verify_original_shader_local_frame_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            const progpu::native::tests::shader_local_case& test, std::uint32_t submissions,
            progpu_native_status expected_status, progpu_native_layer_metrics& layers,
            progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, submissions, header.scene_id,
                1U, header.command_count, &layers, &metrics, test.dpi, nullptr, expected_status,
                false, 96U, nullptr, nullptr, 64U);
        }, require);
    progpu::native::tests::verify_original_shader_final_samples(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            const progpu::native::tests::shader_local_case& test, std::uint32_t submissions,
            progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, submissions, header.scene_id,
                0U, header.command_count, &layers, &metrics, test.dpi, nullptr, PROGPU_NATIVE_STATUS_SUCCESS,
                false, 128U, nullptr, nullptr, 64U);
        }, require);
    progpu::native::tests::verify_shader_affine_frames(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t submissions, progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, submissions, header.scene_id,
                0U, header.command_count, &layers, &metrics, 1.0F, nullptr, PROGPU_NATIVE_STATUS_SUCCESS,
                false, 128U, nullptr, nullptr, 64U);
        }, require);
    progpu::native::tests::verify_shader_source_transform_frames(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t submissions, progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, submissions, header.scene_id,
                0U, header.command_count, &layers, &metrics, 1.0F, nullptr, PROGPU_NATIVE_STATUS_SUCCESS,
                false, 128U, nullptr, nullptr, 64U);
        }, require);
    progpu::native::tests::verify_shader_source_masks(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            float dpi, bool baseline, std::uint32_t submissions, progpu_native_layer_metrics& layers,
            progpu_native_scene_frame_metrics& metrics, progpu_native_status expected) {
            return render_retained_scene(reference, stream, header.generation, submissions, header.scene_id,
                baseline ? 1U : 0U, header.command_count, &layers, &metrics, dpi, nullptr, expected,
                false, 128U, nullptr, nullptr, 64U);
        }, require);
    progpu::native::tests::verify_shader_input_opacity(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            float dpi, bool baseline, std::uint32_t submissions, progpu_native_layer_metrics& layers,
            progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, submissions, header.scene_id,
                baseline ? 1U : 0U, header.command_count, &layers, &metrics, dpi, nullptr,
                PROGPU_NATIVE_STATUS_SUCCESS, false, 128U, nullptr, nullptr, 64U);
        }, require);
    {
        std::array<progpu_native_engine*, 3U> sampled_engines{};
        progpu::native::tests::verify_shader_sampled_input_opacity(
            [&](unsigned family, unsigned lane, const auto& stream, const progpu_native_scene_header& header,
                float dpi, bool baseline, std::uint64_t minimum_submissions, std::uint64_t maximum_submissions,
                progpu_native_layer_metrics& layers, progpu_native_scene_frame_metrics& metrics) {
                require(family < 3U && lane < sampled_engines.size(), "sampled source Dawn engine lane is invalid");
                auto*& selected = sampled_engines[lane];
                if (selected == nullptr)
                    require(progpu_native_dawn_engine_create(&engine_options, &selected) == PROGPU_NATIVE_STATUS_SUCCESS && selected,
                        "sampled source Dawn engine creation failed");
                return render_retained_scene(false, stream, header.generation, minimum_submissions, header.scene_id,
                    baseline ? 1U : 0U, header.command_count, &layers, &metrics, dpi, nullptr,
                    PROGPU_NATIVE_STATUS_SUCCESS, false, 128U, nullptr, selected, 64U, maximum_submissions);
            }, require);
        for (auto* selected : sampled_engines) progpu_native_engine_destroy(selected);
    }
    {
        progpu_native_engine* clear_engine{};
        require(progpu_native_dawn_engine_create(&engine_options, &clear_engine) == PROGPU_NATIVE_STATUS_SUCCESS && clear_engine,
            "target Clear Dawn engine creation failed");
        progpu::native::tests::verify_native_target_clear(
            [&](const auto& stream, const progpu_native_scene_metrics& validated,
                std::uint32_t draws, std::uint32_t submissions,
                const progpu_native_scene_presentation* presentation,
                progpu_native_status expected, progpu_native_scene_frame_metrics& metrics) {
                return render_retained_scene(false, stream, validated.generation, submissions, validated.scene_id,
                    draws, validated.command_count, nullptr, &metrics, 1.0F, presentation, expected,
                    false, 64U, nullptr, clear_engine);
            }, require);
        progpu_native_engine_destroy(clear_engine);
    }
    progpu::native::direct2d::tests::verify_scoped_memory_copy_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions) {
            return render_retained_scene(reference, stream, generation, submissions, 0x95A3U, 1U, 1U);
        }, require);
    progpu::native::direct2d::tests::verify_scoped_source_copy_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions) {
            return render_retained_scene(reference, stream, generation, submissions, 0x95B3U, 1U, 1U);
        }, require);
    progpu::native::direct2d::tests::verify_bitmap_destination_pixels(
        [&](bool reference, const auto& stream, std::uint64_t generation, std::uint64_t submissions) {
            return render_retained_scene(reference, stream, generation, submissions, 0x95C3U, 1U, 1U);
        }, require);
    report_phase("retained shader and bitmap frames complete");
    {
        std::array<progpu_native_engine*, 5U> rgb_engines{};
        const auto rgb_engine = [&](unsigned route) {
            auto*& selected = rgb_engines[route];
            if (selected == nullptr) {
                auto options = engine_options;
                options.flags = progpu::native::tests::rgb_scene_engine_flags(route);
                options.target_format = route == 4U ? PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM_SRGB
                    : PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
                require(progpu_native_dawn_engine_create(&options, &selected) == PROGPU_NATIVE_STATUS_SUCCESS && selected,
                    "RGB retained-scene Dawn engine creation failed");
            }
            return selected;
        };
        const auto render_rgb =
            [&](unsigned route, const auto& stream, const progpu_native_scene_header& header,
                const progpu::native::tests::rgb_scene_case& test, progpu_native_scene_frame_metrics& metrics,
                std::uint64_t submissions = 1U) {
                // The existing completion-owned IOSurface reader returns RGBA
                // after its exact BGRA channel permutation, with no color repair.
                return render_retained_scene(false, stream, header.generation, submissions, header.scene_id,
                    4U, header.command_count, nullptr, &metrics, test.dpi,
                    test.mapped ? &test.presentation : nullptr,
                    test.accepted ? PROGPU_NATIVE_STATUS_SUCCESS : PROGPU_NATIVE_STATUS_UNSUPPORTED,
                    false, 64U, nullptr, rgb_engine(route));
            };
        progpu::native::tests::verify_rgb_glyph_scene_pixels(render_rgb, require);
        progpu::native::tests::verify_rgb_glyph_mask_scene_pixels(render_rgb, require);
        progpu::native::tests::verify_rgb_glyph_destination_pixels(render_rgb, require);
        for (auto* selected : rgb_engines) progpu_native_engine_destroy(selected);
    }
    report_phase("RGB source frames complete");
    progpu::native::tests::verify_mil_path_join_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header, bool tiled) {
            return render_retained_scene(reference, stream, header.generation, 1U, header.scene_id,
                1U, header.command_count, nullptr, nullptr, 1.0F, nullptr,
                PROGPU_NATIVE_STATUS_SUCCESS, false, 64U, nullptr, nullptr, 0U, tiled ? 2U : 0U);
        }, require);
    progpu::native::direct2d::tests::verify_clipped_miter_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header) {
            return render_retained_scene(reference, stream, header.generation, 1U, header.scene_id, 1U, 1U);
        }, require);
    progpu::native::direct2d::tests::verify_hairline_dpi_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header, float dpi) {
            return render_retained_scene(reference, stream, header.generation, 1U, header.scene_id,
                4U, 4U, nullptr, nullptr, dpi);
        }, require);
    progpu::native::tests::verify_exact_line_winding(
        [&](const auto& stream, const progpu_native_scene_header& header, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(false, stream, header.generation, 1U, header.scene_id,
                1U, header.command_count, nullptr, &metrics);
        }, require);
    progpu::native::tests::verify_path_fills(
        [&](const auto& stream, const progpu_native_scene_header& header, std::uint32_t draws,
            progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(false, stream, header.generation, 1U, header.scene_id,
                draws, header.command_count, nullptr, &metrics);
        }, require);
    progpu::native::direct2d::tests::verify_source_coverage_frames(
        [&](const auto& stream, const progpu_native_scene_header& header, float dpi,
            const progpu_native_scene_presentation& presentation, progpu_native_status expected) {
            return render_retained_scene(false, stream, header.generation, 1U, header.scene_id,
                1U, header.command_count, nullptr, nullptr, dpi, &presentation, expected);
        }, require);
    const auto unorm_mask_observation = progpu::native::tests::diagnose_unorm_mask_precision(
        reference_api, device, queue, sampler_readback, require, 112867.0F / 113984.0F);
    progpu::native::direct2d::tests::verify_prepared_glyph_coverage_pixels(
        [&](const auto& stream, const progpu_native_scene_header& header) {
            return render_retained_scene(false, stream, header.generation, 1U, header.scene_id, 1U, header.command_count);
        }, require, [&] {
            return unorm_mask_observation;
        });
    progpu::native::direct2d::tests::verify_filled_path_projection_pixels(
        [&](const auto& stream, const progpu_native_scene_header& header, float dpi,
            const progpu_native_scene_presentation& presentation) {
            return render_retained_scene(false, stream, header.generation, 1U, header.scene_id,
                1U, header.command_count, nullptr, nullptr, dpi, &presentation);
        }, require);
    progpu::native::direct2d::tests::verify_original_path_glyph_pixels(
        [&](const auto& stream, const progpu_native_scene_header& header, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(false, stream, header.generation, 1U, header.scene_id,
                1U, header.command_count, nullptr, &metrics);
        }, require);
    bool original_glyph_pixels_match = true;
    const auto require_original_glyph = [&](bool condition, const char* message) {
        if (std::strcmp(message, "prepared glyph matches every original Microsoft DrawGlyphRun pixel") == 0) {
            original_glyph_pixels_match = original_glyph_pixels_match && condition;
            return; // Report the complete original corpus, then fail below.
        }
        require(condition, message);
    };
    progpu::native::direct2d::tests::verify_prepared_glyph_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, 1U, header.scene_id, draws, header.command_count, nullptr, &metrics);
        }, require_original_glyph, unorm_mask_observation);
    progpu::native::direct2d::tests::verify_variable_glyph_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, 1U, header.scene_id, draws, header.command_count, nullptr, &metrics);
        }, require_original_glyph);
    progpu::native::direct2d::tests::verify_cff_glyph_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, 1U, header.scene_id, draws, header.command_count, nullptr, &metrics);
        }, require_original_glyph);
    progpu::native::direct2d::tests::verify_sideways_glyph_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, 1U, header.scene_id, draws, header.command_count, nullptr, &metrics);
        }, require_original_glyph);
    progpu::native::direct2d::tests::verify_variable_sideways_glyph_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, 1U, header.scene_id, draws, header.command_count, nullptr, &metrics);
        }, require_original_glyph);
    progpu::native::direct2d::tests::verify_cff_contour_origin_pixels(
        [&](bool reference, const auto& stream, const progpu_native_scene_header& header,
            std::uint32_t draws, progpu_native_scene_frame_metrics& metrics) {
            return render_retained_scene(reference, stream, header.generation, 1U, header.scene_id, draws, header.command_count, nullptr, &metrics);
        }, require_original_glyph);
    require(original_glyph_pixels_match, "complete original Microsoft glyph corpus must match every pixel");
    report_retained_cost();
    report_phase("retained glyph frames complete");
    for (auto* picture_engine : picture_engines) progpu_native_engine_destroy(picture_engine);
    progpu::native::direct2d::tests::verify_owned_bitmap_scene_copy_pixels(d2d_factory.get(),
        [&](d2d::scene_render_target_native* scene, std::uint32_t draws,
            std::uint32_t commands, std::uint64_t submissions) {
            auto* canvas = retained_canvases.acquire(64U, 64U);
            require(canvas != nullptr, "owned bitmap Dawn canvas creation");
            std::uintptr_t handle{};
            require(api.acquire(provider, canvas, &handle) == WEBSCENE_GPU_STATUS_SUCCESS && handle != 0U,
                "owned bitmap Dawn texture acquisition");
            auto texture = reinterpret_cast<WGPUTexture>(handle);
            WGPUTextureViewDescriptor descriptor = WGPU_TEXTURE_VIEW_DESCRIPTOR_INIT;
            auto view = resolve<WGPUProcTextureCreateView>(api, provider, "wgpuTextureCreateView")(texture, &descriptor);
            require(view != nullptr, "owned bitmap Dawn texture view");
            std::vector<std::byte> scratch(static_cast<std::size_t>(scene->GetRequiredSceneSize()));
            const d2d::scene_render_options options{reinterpret_cast<std::uintptr_t>(view), PROGPU_NATIVE_SCENE_FRAME_NONE};
            progpu_native_scene_metrics update{};
            update.struct_size = sizeof(update);
            progpu_native_scene_frame_metrics metrics{};
            metrics.struct_size = sizeof(metrics);
            d2d::scene_submission_diagnostics diagnostics{};
            require(d2d::render_scene_target(scene, engine, options, scratch, &update, &metrics, &diagnostics) ==
                PROGPU_NATIVE_STATUS_SUCCESS && update.draw_count == draws && metrics.command_count == commands &&
                metrics.submission_count == submissions, "owned bitmap Dawn scene submission");
            resolve<WGPUProcTextureViewRelease>(api, provider, "wgpuTextureViewRelease")(view);
            resolve<WGPUProcTextureRelease>(api, provider, "wgpuTextureRelease")(texture);
            webscene_gpu_external_texture presented{};
            presented.struct_size = sizeof(presented);
            require(api.present(provider, canvas, &presented) == WEBSCENE_GPU_STATUS_SUCCESS &&
                presented.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
                (presented.flags & WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
                "owned bitmap Dawn presentation completion");
            auto surface = reinterpret_cast<IOSurfaceRef>(presented.shared_handle);
            require(surface != nullptr && IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) == kIOReturnSuccess,
                "owned bitmap Dawn readback lock");
            const auto* data = static_cast<const std::uint8_t*>(IOSurfaceGetBaseAddress(surface));
            const auto stride = IOSurfaceGetBytesPerRow(surface);
            require(data != nullptr && IOSurfaceGetWidth(surface) == 64U && IOSurfaceGetHeight(surface) == 64U &&
                stride >= 256U, "owned bitmap Dawn readback extent");
            std::vector<std::uint8_t> pixels(64U * 256U);
            for (std::size_t y = 0U; y < 64U; ++y) {
                for (std::size_t x = 0U; x < 64U; ++x) {
                    const auto* bgra = data + y * stride + x * 4U;
                    auto* rgba = pixels.data() + (y * 64U + x) * 4U;
                    rgba[0] = bgra[2]; rgba[1] = bgra[1]; rgba[2] = bgra[0]; rgba[3] = bgra[3];
                }
            }
            require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) == kIOReturnSuccess,
                "owned bitmap Dawn readback unlock");
            api.release_external(provider, &presented);
            return pixels;
        }, require);
    progpu::native::tests::verify_path_pixel_mapping(
        [&](bool clip, const auto& stream, float dpi, std::uint32_t extent, progpu_native_scene_frame_metrics& metrics) {
            auto* pixel_canvas = retained_canvases.acquire(extent, extent);
            require(pixel_canvas != nullptr, "pixel mapping canvas creation failed");
            std::uintptr_t handle{};
            require(api.acquire(provider, pixel_canvas, &handle) == WEBSCENE_GPU_STATUS_SUCCESS && handle != 0U,
                "pixel mapping texture acquisition failed");
            auto pixel_texture = reinterpret_cast<WGPUTexture>(handle);
            WGPUTextureViewDescriptor descriptor = WGPU_TEXTURE_VIEW_DESCRIPTOR_INIT;
            auto pixel_view = resolve<WGPUProcTextureCreateView>(api, provider,
                "wgpuTextureCreateView")(pixel_texture, &descriptor);
            require(pixel_view != nullptr, "pixel mapping view creation failed");
            progpu_native_scene_metrics update{};
            update.struct_size = sizeof(update);
            require(progpu_native_engine_update_scene(engine, stream.data(), stream.size(), &update) ==
                    PROGPU_NATIVE_STATUS_SUCCESS && update.draw_count == 2U,
                "pixel mapping Dawn snapshot failed");
            progpu_native_scene_frame frame{};
            frame.struct_size = sizeof(frame);
            frame.width = frame.height = extent;
            frame.dpi_scale = dpi;
            frame.target_view = reinterpret_cast<std::uintptr_t>(pixel_view);
            frame.clear_color = {0, 0, 0, 1};
            frame.scene_id = clip ? 0x9482U : 0x9481U;
            frame.generation = 1U;
            metrics.struct_size = sizeof(metrics);
            require(progpu_native_engine_render_scene(engine, &frame, &metrics) ==
                    PROGPU_NATIVE_STATUS_SUCCESS && metrics.command_count == 2U && metrics.submission_count == 1U,
                "pixel mapping Dawn render failed");
            resolve<WGPUProcTextureViewRelease>(api, provider, "wgpuTextureViewRelease")(pixel_view);
            resolve<WGPUProcTextureRelease>(api, provider, "wgpuTextureRelease")(pixel_texture);
            webscene_gpu_external_texture presented{};
            presented.struct_size = sizeof(presented);
            require(api.present(provider, pixel_canvas, &presented) == WEBSCENE_GPU_STATUS_SUCCESS &&
                presented.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
                (presented.flags & WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
                "pixel mapping Dawn GPU completion failed");
            auto surface = reinterpret_cast<IOSurfaceRef>(presented.shared_handle);
            require(surface != nullptr && IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
                kIOReturnSuccess, "pixel mapping IOSurface lock failed");
            const auto* data = static_cast<const std::uint8_t*>(IOSurfaceGetBaseAddress(surface));
            const auto stride = IOSurfaceGetBytesPerRow(surface);
            require(data != nullptr && IOSurfaceGetWidth(surface) == extent &&
                IOSurfaceGetHeight(surface) == extent && stride >= extent * 4U, "pixel mapping IOSurface storage is invalid");
            std::vector<std::uint8_t> pixels(extent * extent * 4U);
            for (std::size_t row = 0; row < extent; ++row) {
                for (std::size_t x = 0; x < extent; ++x) {
                    const auto* bgra = data + row * stride + x * 4U;
                    auto* rgba = pixels.data() + (row * extent + x) * 4U;
                    rgba[0] = bgra[2]; rgba[1] = bgra[1]; rgba[2] = bgra[0]; rgba[3] = bgra[3];
                }
            }
            require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) == kIOReturnSuccess,
                "pixel mapping IOSurface unlock failed");
            api.release_external(provider, &presented);
            return pixels;
        }, require);
    progpu::native::direct2d::tests::verify_clipped_clear(
        [&](d2d::scene_render_target_native* target) {
            auto pixels = render_retained_fixture(api, provider, canvas_configuration, engine,
                [&](progpu_native_engine* retained_engine, std::uintptr_t view) {
                    std::vector<std::byte> scratch(static_cast<std::size_t>(target->GetRequiredSceneSize()));
                    progpu_native_scene_metrics update{};
                    update.struct_size = sizeof(update);
                    progpu_native_scene_frame_metrics metrics{};
                    metrics.struct_size = sizeof(metrics);
                    d2d::scene_submission_diagnostics diagnostics{};
                    require(d2d::render_scene_target(target, retained_engine, {view, 0U}, scratch,
                            &update, &metrics, &diagnostics) == PROGPU_NATIVE_STATUS_SUCCESS &&
                        diagnostics.stage == d2d::scene_submission_stage::none && update.draw_count == 3U &&
                        metrics.command_count == 9U && metrics.submission_count == 1U,
                        "clipped Clear Dawn submission changed structure or submission count");
                });
            // IOSurface is BGRA; the common physical reference is RGBA.
            for (std::size_t i = 0U; i < pixels.size(); i += 4U) std::swap(pixels[i], pixels[i + 2U]);
            return pixels;
        }, require);
    progpu::native::direct2d::tests::verify_layer_background(
        [&](d2d::scene_render_target_native* target, bool cleared) {
            auto pixels = render_retained_fixture(api, provider, canvas_configuration, engine,
                [&](progpu_native_engine* retained_engine, std::uintptr_t view) {
                    std::vector<std::byte> scratch(static_cast<std::size_t>(target->GetRequiredSceneSize()));
                    progpu_native_scene_metrics update{};
                    update.struct_size = sizeof(update);
                    progpu_native_scene_frame_metrics metrics{};
                    metrics.struct_size = sizeof(metrics);
                    d2d::scene_submission_diagnostics diagnostics{};
                    require(d2d::render_scene_target(target, retained_engine, {view, 0U}, scratch,
                            &update, &metrics, &diagnostics) == PROGPU_NATIVE_STATUS_SUCCESS &&
                        diagnostics.stage == d2d::scene_submission_stage::none && update.draw_count == (cleared ? 3U : 2U) &&
                        metrics.command_count == (cleared ? 7U : 4U) && metrics.submission_count == 1U,
                        "background layer Dawn submission changed structure or submission count");
                });
            for (std::size_t i = 0U; i < pixels.size(); i += 4U) std::swap(pixels[i], pixels[i + 2U]);
            return pixels;
        }, require);
    progpu::native::direct2d::tests::verify_antialiased_clear(
        [&](d2d::scene_render_target_native* target, const auto& value) {
            namespace fixture = progpu::native::direct2d::tests;
            auto pixels = render_retained_fixture(api, provider, canvas_configuration, engine,
                [&](progpu_native_engine* retained_engine, std::uintptr_t view) {
                    std::vector<std::byte> scratch(static_cast<std::size_t>(target->GetRequiredSceneSize()));
                    progpu_native_scene_metrics update{};
                    update.struct_size = sizeof(update);
                    progpu_native_scene_frame_metrics metrics{};
                    metrics.struct_size = sizeof(metrics);
                    d2d::scene_submission_diagnostics diagnostics{};
                    require(d2d::render_scene_target(target, retained_engine, {view, 0U}, scratch,
                            &update, &metrics, &diagnostics) == PROGPU_NATIVE_STATUS_SUCCESS &&
                        diagnostics.stage == d2d::scene_submission_stage::none &&
                        update.draw_count == 3U + fixture::aa_clear_count(value) &&
                        metrics.command_count == fixture::aa_clear_wire_count(value) && metrics.submission_count == 1U &&
                        metrics.draw_call_count == fixture::aa_clear_draw_calls(value) &&
                        metrics.uniform_upload_bytes >= 16U * fixture::aa_clear_count(value),
                        "AA Clear Dawn lost ordered draws, uniforms, commands or submissions");
                });
            for (std::size_t i = 0U; i < pixels.size(); i += 4U) std::swap(pixels[i], pixels[i + 2U]);
            return pixels;
        }, require);
    progpu::native::direct2d::tests::verify_transparent_layer_clear(
        [&](d2d::scene_render_target_native* target, std::uint32_t variant) {
            auto pixels = render_retained_fixture(api, provider, canvas_configuration, engine,
                [&](progpu_native_engine* retained_engine, std::uintptr_t view) {
                    std::vector<std::byte> scratch(static_cast<std::size_t>(target->GetRequiredSceneSize()));
                    progpu_native_scene_metrics update{};
                    update.struct_size = sizeof(update);
                    progpu_native_scene_frame_metrics metrics{};
                    metrics.struct_size = sizeof(metrics);
                    d2d::scene_submission_diagnostics diagnostics{};
                    require(d2d::render_scene_target(target, retained_engine, {view, 0U}, scratch,
                            &update, &metrics, &diagnostics) == PROGPU_NATIVE_STATUS_SUCCESS &&
                        diagnostics.stage == d2d::scene_submission_stage::none && update.draw_count == 3U &&
                        metrics.command_count == ((variant & 16U) != 0U ? 9U : 7U) && metrics.submission_count == 1U,
                        "transparent layer Clear Dawn submission changed commands or submissions");
                });
            for (std::size_t i = 0U; i < pixels.size(); i += 4U) std::swap(pixels[i], pixels[i + 2U]);
            return pixels;
        }, require);
    std::array<progpu_native_engine*, 2U> glyph_engines{};
    for (auto& glyph_engine : glyph_engines) {
        require(progpu_native_dawn_engine_create(&engine_options, &glyph_engine) ==
                PROGPU_NATIVE_STATUS_SUCCESS && glyph_engine != nullptr,
            "glyph-sharing Dawn engine creation failed");
    }
    progpu::native::tests::verify_semantic_glyph_sharing(
        [&](bool reference, const auto& stream, std::uint64_t generation,
            float dpi, progpu_native_scene_frame_metrics& metrics) {
            auto* glyph_engine = glyph_engines[reference ? 1U : 0U];
            auto* glyph_canvas = retained_canvases.acquire(64U, 64U);
            require(glyph_canvas != nullptr, "glyph-sharing canvas creation failed");
            std::uintptr_t glyph_texture_handle{};
            require(api.acquire(provider, glyph_canvas, &glyph_texture_handle) ==
                    WEBSCENE_GPU_STATUS_SUCCESS && glyph_texture_handle != 0U,
                "glyph-sharing texture acquisition failed");
            auto glyph_texture = reinterpret_cast<WGPUTexture>(glyph_texture_handle);
            WGPUTextureViewDescriptor glyph_view_descriptor = WGPU_TEXTURE_VIEW_DESCRIPTOR_INIT;
            auto glyph_view = resolve<WGPUProcTextureCreateView>(api, provider,
                "wgpuTextureCreateView")(glyph_texture, &glyph_view_descriptor);
            require(glyph_view != nullptr, "glyph-sharing target view creation failed");
            progpu_native_scene_metrics update{};
            update.struct_size = sizeof(update);
            require(progpu_native_engine_update_scene(glyph_engine, stream.data(),
                    stream.size(), &update) == PROGPU_NATIVE_STATUS_SUCCESS &&
                update.draw_count == 4U, "glyph-sharing Dawn snapshot failed");
            progpu_native_scene_frame frame{};
            frame.struct_size = sizeof(frame);
            frame.width = 64U;
            frame.height = 64U;
            frame.dpi_scale = dpi;
            frame.target_view = reinterpret_cast<std::uintptr_t>(glyph_view);
            frame.clear_color = {0.0F, 0.0F, 0.0F, 1.0F};
            frame.scene_id = reference ? 0x9472U : 0x9471U;
            frame.generation = generation;
            metrics.struct_size = sizeof(metrics);
            require(progpu_native_engine_render_scene(glyph_engine, &frame, &metrics) ==
                    PROGPU_NATIVE_STATUS_SUCCESS && metrics.command_count == 6U &&
                metrics.submission_count == 1U, "glyph-sharing Dawn render failed");
            resolve<WGPUProcTextureViewRelease>(api, provider, "wgpuTextureViewRelease")(glyph_view);
            resolve<WGPUProcTextureRelease>(api, provider, "wgpuTextureRelease")(glyph_texture);
            webscene_gpu_external_texture presented{};
            presented.struct_size = sizeof(presented);
            require(api.present(provider, glyph_canvas, &presented) == WEBSCENE_GPU_STATUS_SUCCESS &&
                presented.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
                (presented.flags & WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
                "glyph-sharing Dawn GPU completion failed");
            auto surface = reinterpret_cast<IOSurfaceRef>(presented.shared_handle);
            require(surface != nullptr && IOSurfaceLock(surface, kIOSurfaceLockReadOnly, nullptr) ==
                kIOReturnSuccess, "glyph-sharing IOSurface lock failed");
            const auto* data = static_cast<const std::uint8_t*>(IOSurfaceGetBaseAddress(surface));
            const auto stride = IOSurfaceGetBytesPerRow(surface);
            require(data != nullptr && IOSurfaceGetWidth(surface) == 64U &&
                IOSurfaceGetHeight(surface) == 64U && stride >= 256U,
                "glyph-sharing IOSurface storage is invalid");
            std::vector<std::uint8_t> pixels(64U * 256U);
            for (std::size_t row = 0U; row < 64U; ++row)
                std::memcpy(pixels.data() + row * 256U, data + row * stride, 256U);
            require(IOSurfaceUnlock(surface, kIOSurfaceLockReadOnly, nullptr) == kIOReturnSuccess,
                "glyph-sharing IOSurface unlock failed");
            api.release_external(provider, &presented);
            return pixels;
        }, require);
    for (auto* glyph_engine : glyph_engines) progpu_native_engine_destroy(glyph_engine);
    retained_canvases.clear();
#if defined(PROGPU_NATIVE_FONT_HINTING)
    std::array<progpu_native_engine*, 2U> hinted_engines{};
    for (auto& hinted_engine : hinted_engines) {
        require(progpu_native_dawn_engine_create(&engine_options, &hinted_engine) ==
            PROGPU_NATIVE_STATUS_SUCCESS && hinted_engine != nullptr, "hinted real Dawn engine creation failed");
    }
    progpu::native::tests::verify_hinted_glyph_rendering(
        [&](bool reference, float, auto draw) {
            return render_retained_fixture(api, provider, canvas_configuration,
                hinted_engines[reference ? 1U : 0U], draw);
        }, require);
    for (auto* hinted_engine : hinted_engines) progpu_native_engine_destroy(hinted_engine);
    hinted_engines.fill(nullptr);
    for (auto& hinted_engine : hinted_engines) {
        require(progpu_native_dawn_engine_create(&engine_options, &hinted_engine) ==
            PROGPU_NATIVE_STATUS_SUCCESS && hinted_engine != nullptr, "hinted paragraph real Dawn engine creation failed");
    }
    progpu::native::tests::verify_hinted_paragraph_glyph_rendering(
        [&](bool reference, float, auto draw) {
            return render_retained_fixture(api, provider, canvas_configuration,
                hinted_engines[reference ? 1U : 0U], draw);
        }, require);
    for (auto* hinted_engine : hinted_engines) progpu_native_engine_destroy(hinted_engine);
#endif
    webscene_gpu_canvas* canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr, "canvas creation failed");

    std::uintptr_t texture_handle{};
    require(api.acquire(provider, canvas, &texture_handle) ==
        WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "canvas texture acquisition failed");
    auto texture = reinterpret_cast<WGPUTexture>(texture_handle);
    WGPUTextureViewDescriptor view_descriptor =
        WGPU_TEXTURE_VIEW_DESCRIPTOR_INIT;
    WGPUTextureView view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr, "target view creation failed");

    auto renderable_scene = create_renderable_semantic_scene_stream(3U);
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        renderable_scene.data(),
        renderable_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.draw_count == 10U &&
        scene_metrics.resource_count == 12U,
        "renderable semantic scene update failed");
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        renderable_scene.data(),
        renderable_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        (scene_metrics.flags &
            PROGPU_NATIVE_SCENE_METRICS_SNAPSHOT_REUSED) != 0U,
        "renderable semantic snapshot was not retained");
    progpu_native_scene_frame semantic_frame{};
    semantic_frame.struct_size = sizeof(semantic_frame);
    semantic_frame.width = 64U;
    semantic_frame.height = 48U;
    semantic_frame.dpi_scale = 1.0F;
    semantic_frame.target_view = reinterpret_cast<std::uintptr_t>(view);
    semantic_frame.clear_color = {0.02F, 0.03F, 0.04F, 1.0F};
    semantic_frame.scene_id = 91U;
    semantic_frame.generation = 3U;
    progpu_native_scene_frame_metrics semantic_metrics{};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    const auto semantic_status = progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics);
    // Both glyph commands reference resource 2 and the two path resources share
    // identical content deduplicated by path_atlas_cache, so this fixture needs
    // one path tile and one glyph tile (20 padded rows x 256-byte row stride).
    constexpr std::uint64_t mixed_coverage_bytes = 2U * 256U * 20U;
    if (semantic_status != PROGPU_NATIVE_STATUS_SUCCESS ||
        semantic_metrics.command_count != 12U ||
        semantic_metrics.draw_call_count != 9U ||
        semantic_metrics.family_switch_count != 8U ||
        semantic_metrics.submission_count != 1U ||
        semantic_metrics.coverage_staging_bytes != mixed_coverage_bytes ||
        semantic_metrics.payload_hash == 0U) {
        std::array<char, 512U> semantic_error{};
        progpu_native_engine_get_last_error(
            engine, semantic_error.data(), semantic_error.size());
        std::fprintf(stderr,
            "semantic status=%u commands=%u draws=%u families=%u "
            "submissions=%llu coverage=%llu hash=%llu error=%s\n",
            static_cast<unsigned>(semantic_status),
            semantic_metrics.command_count,
            semantic_metrics.draw_call_count,
            semantic_metrics.family_switch_count,
            static_cast<unsigned long long>(
                semantic_metrics.submission_count),
            static_cast<unsigned long long>(
                semantic_metrics.coverage_staging_bytes),
            static_cast<unsigned long long>(semantic_metrics.payload_hash),
            semantic_error.data());
    }
    require(semantic_status == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 12U &&
        semantic_metrics.draw_call_count == 9U &&
        semantic_metrics.family_switch_count == 8U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.coverage_staging_bytes == mixed_coverage_bytes &&
        semantic_metrics.text_style_upload_bytes ==
            3U * sizeof(progpu_native_scene_text_style) &&
        semantic_metrics.payload_hash != 0U,
        "mixed semantic scene rendering failed");
    const std::uint64_t semantic_payload_hash =
        semantic_metrics.payload_hash;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 12U &&
        semantic_metrics.draw_call_count == 9U &&
        semantic_metrics.family_switch_count == 8U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.coverage_staging_bytes == 0U &&
        semantic_metrics.text_style_upload_bytes == 0U &&
        semantic_metrics.payload_hash == semantic_payload_hash,
        "stable mixed semantic scene replay rebuilt retained resources");
    require(semantic_metrics.cpu_total_nanoseconds == 0U &&
        semantic_metrics.cpu_preflight_nanoseconds == 0U &&
        semantic_metrics.cpu_resource_nanoseconds == 0U &&
        semantic_metrics.cpu_encode_nanoseconds == 0U &&
        semantic_metrics.cpu_flush_nanoseconds == 0U &&
        semantic_metrics.cpu_finalize_nanoseconds == 0U,
        "default semantic scene replay unexpectedly captured CPU stages");

    auto measured_frame = semantic_frame;
    measured_frame.flags = PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES;
    semantic_metrics = {};
    semantic_metrics.struct_size = 104U; // Last published pre-stage ABI.
    semantic_metrics.cpu_preflight_nanoseconds = 0xA5A5A5A5U;
    require(progpu_native_engine_render_scene(engine, &measured_frame,
            &semantic_metrics) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        semantic_metrics.cpu_preflight_nanoseconds == 0xA5A5A5A5U,
        "CPU stage capture accepted or overwrote incomplete frame metrics");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(engine, &measured_frame,
            &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.payload_hash == semantic_payload_hash &&
        semantic_metrics.cpu_total_nanoseconds != 0U,
        "opt-in owner-thread semantic CPU stage capture failed");
    const std::uint64_t measured_stage_sum =
        semantic_metrics.cpu_preflight_nanoseconds +
        semantic_metrics.cpu_resource_nanoseconds +
        semantic_metrics.cpu_encode_nanoseconds +
        semantic_metrics.cpu_flush_nanoseconds +
        semantic_metrics.cpu_finalize_nanoseconds;
    require(semantic_metrics.cpu_total_nanoseconds >= measured_stage_sum &&
        semantic_metrics.cpu_total_nanoseconds - measured_stage_sum <= 5U,
        "semantic CPU stage intervals did not cover the measured render call");

    auto mapped_frame = semantic_frame;
    mapped_frame.flags = PROGPU_NATIVE_SCENE_FRAME_PRESENTATION;
    mapped_frame.presentation = {sizeof(mapped_frame.presentation), 0U, 0U,
        mapped_frame.width, mapped_frame.height, mapped_frame.dpi_scale, mapped_frame.dpi_scale, 0U};
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(engine, &mapped_frame, &semantic_metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS && semantic_metrics.submission_count == 1U &&
            semantic_metrics.vertex_upload_bytes == 0U,
        "explicit legacy-equivalent presentation changed retained replay");
    webscene_gpu_canvas* mapped_canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(mapped_canvas != nullptr,
        "semantic presentation canvas creation failed");
    std::uintptr_t mapped_texture_handle = 0U;
    require(api.acquire(provider, mapped_canvas, &mapped_texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && mapped_texture_handle != 0U,
        "semantic presentation canvas acquisition failed");
    auto mapped_texture =
        reinterpret_cast<WGPUTexture>(mapped_texture_handle);
    WGPUTextureView mapped_view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        mapped_texture, &view_descriptor);
    require(mapped_view != nullptr,
        "semantic presentation target view creation failed");
    mapped_frame.target_view = reinterpret_cast<std::uintptr_t>(mapped_view);
    mapped_frame.presentation = {sizeof(mapped_frame.presentation), 8U, 4U,
        48U, 40U, 0.75F, 1.25F, 0U};
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(engine, &mapped_frame, &semantic_metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS && semantic_metrics.submission_count == 1U &&
            semantic_metrics.payload_hash == semantic_payload_hash,
        "independent-axis viewport presentation did not preserve scene identity");
    const auto mapped_payload_hash = semantic_metrics.payload_hash;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(engine, &mapped_frame, &semantic_metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS && semantic_metrics.submission_count == 1U &&
            semantic_metrics.payload_hash == mapped_payload_hash &&
            semantic_metrics.vertex_upload_bytes == 0U &&
            semantic_metrics.index_upload_bytes == 0U &&
            semantic_metrics.texture_upload_bytes == 0U &&
            semantic_metrics.coverage_staging_bytes == 0U &&
            semantic_metrics.text_style_upload_bytes == 0U,
        "stable independent-axis viewport replay rebuilt retained resources");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(mapped_view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(mapped_texture);
    webscene_gpu_external_texture mapped_external{};
    mapped_external.struct_size = sizeof(mapped_external);
    require(api.present(provider, mapped_canvas, &mapped_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
            mapped_external.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
            (mapped_external.flags &
                WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic presentation canvas presentation failed");
    verify_semantic_presentation_scene(
        reinterpret_cast<IOSurfaceRef>(mapped_external.shared_handle));
    api.release_external(provider, &mapped_external);
    api.destroy_canvas(provider, mapped_canvas);
    mapped_frame.struct_size = 80U;
    require(progpu_native_engine_render_scene(engine, &mapped_frame, &semantic_metrics) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && semantic_metrics.submission_count == 0U,
        "truncated presentation suffix was accepted");

    auto invalid_damage_frame = semantic_frame;
    invalid_damage_frame.flags = PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT;
    invalid_damage_frame.damage_width = 8.0F;
    invalid_damage_frame.damage_height = 8.0F;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &invalid_damage_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        semantic_metrics.submission_count == 0U,
        "semantic damage replay accepted a non-preserved target");
    invalid_damage_frame.struct_size = 80U;
    require(progpu_native_engine_render_scene(engine, &invalid_damage_frame, &semantic_metrics) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT && semantic_metrics.submission_count == 0U,
        "previous damage-capable frame layout lost its flags after suffix extension");

    auto legacy_semantic_frame = semantic_frame;
    legacy_semantic_frame.struct_size = offsetof(
        progpu_native_scene_frame,
        flags);
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &legacy_semantic_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.submission_count == 1U,
        "legacy semantic frame ABI no longer performs full replay");

    auto collapsed_stroke_scene = create_collapsed_stroke_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        collapsed_stroke_scene.data(),
        collapsed_stroke_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.draw_count == 1U,
        "collapsed-stroke semantic scene update failed");
    semantic_frame.scene_id = 797U;
    semantic_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    const auto collapsed_stroke_status = progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics);
    if (collapsed_stroke_status != PROGPU_NATIVE_STATUS_SUCCESS ||
        semantic_metrics.vertex_upload_bytes != 0U ||
        semantic_metrics.index_upload_bytes != 0U) {
        std::array<char, 512U> collapsed_stroke_error{};
        progpu_native_engine_get_last_error(
            engine,
            collapsed_stroke_error.data(),
            collapsed_stroke_error.size());
        std::fprintf(stderr,
            "collapsed stroke status=%u vertex=%llu index=%llu error=%s\n",
            static_cast<unsigned>(collapsed_stroke_status),
            static_cast<unsigned long long>(
                semantic_metrics.vertex_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.index_upload_bytes),
            collapsed_stroke_error.data());
    }
    require(collapsed_stroke_status == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U,
        "collapsed semantic stroke did not render as an empty draw");

    auto hit_test_scene = create_gpu_hit_test_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        hit_test_scene.data(),
        hit_test_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "packaged Dawn GPU hit-test scene update failed");
    progpu_native_hit_test_query hit_query{};
    progpu_native_scene_hit_test_index hit_index_info{};
    std::uint8_t has_hit_index = 0U, hit_index_uploaded = 0U;
    require(progpu_native_engine_get_hit_test_index(
        engine, &hit_index_info, &has_hit_index, &hit_index_uploaded) == PROGPU_NATIVE_STATUS_SUCCESS &&
        has_hit_index == 1U && hit_index_uploaded == 0U &&
        hit_index_info.primitive_count == 1U && hit_index_info.node_count == 1U,
        "Dawn native hit-index metadata was absent or uploaded during inspection");
    hit_query.point = {8.0F, 8.0F};
    hit_query.region_max = hit_query.point;
    hit_query.flags = 1U;
    std::uint64_t hit_token = 0U;
    require(progpu_native_engine_begin_hit_test(
        engine,
        &hit_query,
        &hit_token) == PROGPU_NATIVE_STATUS_SUCCESS && hit_token != 0U,
        "packaged Dawn GPU hit-test submission failed");
    std::array<progpu_native_hit_test_result, 1U> hit_results{};
    progpu_native_hit_test_result hit_summary{};
    std::uint32_t hit_count = 0U;
    std::uint8_t hit_complete = 0U;
    const auto hit_deadline = std::chrono::steady_clock::now() +
        std::chrono::seconds(15);
    while (hit_complete == 0U &&
           std::chrono::steady_clock::now() < hit_deadline) {
        require(progpu_native_engine_poll_hit_test(
            engine,
            hit_token,
            hit_results.data(),
            hit_results.size(),
            &hit_count,
            &hit_summary,
            &hit_complete) == PROGPU_NATIVE_STATUS_SUCCESS,
            "packaged Dawn GPU hit-test polling failed");
        if (hit_complete == 0U) {
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        }
    }
    require(hit_complete != 0U && hit_summary.hit == 1U &&
        hit_summary.candidate_count == 1U &&
        hit_summary.nodes_visited == 1U &&
        hit_summary.precise_tests == 1U && hit_count == 1U &&
        hit_results[0U].hit != 0U && hit_results[0U].id == 796 &&
        hit_results[0U].primitive_index == 0U,
        "packaged Dawn GPU hit-test result diverged");

    const auto polled_hit = hit_results[0U];
    require(progpu_native_engine_get_hit_test_index(
        engine, &hit_index_info, &has_hit_index, &hit_index_uploaded) == PROGPU_NATIVE_STATUS_SUCCESS &&
        has_hit_index == 1U && hit_index_uploaded == 1U,
        "Dawn native hit-index metadata lost uploaded residency");
    const auto polled_summary = hit_summary;
    for (std::uint32_t repetition = 0U; repetition < 16U; ++repetition) {
        require(progpu_native_engine_begin_hit_test(
            engine, &hit_query, &hit_token) == PROGPU_NATIVE_STATUS_SUCCESS,
            "Dawn wait comparison could not begin its query");
        require(progpu_native_engine_wait_hit_test(
            engine, hit_token, hit_results.data(), hit_results.size(),
            &hit_count, &hit_summary) == PROGPU_NATIVE_STATUS_SUCCESS,
            "Dawn map-future hit-test wait failed");
        require(hit_count == 1U &&
            std::memcmp(&hit_results[0U], &polled_hit, sizeof(polled_hit)) == 0 &&
            std::memcmp(&hit_summary, &polled_summary, sizeof(polled_summary)) == 0,
            "Dawn waited query differs from polling or recycled stale callback state");
        require(progpu_native_engine_wait_hit_test(
            engine, hit_token, nullptr, 0U, &hit_count, &hit_summary) ==
                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            "Dawn waited request was not retired");
    }

    for (const std::uint32_t participation : std::array<std::uint32_t, 3U>{
            0U, PROGPU_NATIVE_HIT_TEST_POINT_ONLY, PROGPU_NATIVE_HIT_TEST_REGION_ONLY}) {
        auto selected = create_gpu_hit_test_scene_stream(participation);
        require(progpu_native_engine_update_scene(engine, selected.data(), selected.size(),
            &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS, "Dawn query-participation update failed");
        for (const std::uint32_t query_mode : std::array<std::uint32_t, 4U>{
                0U, 1U, PROGPU_NATIVE_HIT_TEST_BOUNDS_REGION | 1U,
                PROGPU_NATIVE_HIT_TEST_BOUNDS_REGION | PROGPU_NATIVE_HIT_TEST_ELLIPSE_REGION | 1U}) {
            hit_query.point = {8.0F, 8.0F};
            hit_query.region_max = {10.0F, 10.0F};
            hit_query.flags = query_mode;
            const bool region = (query_mode & PROGPU_NATIVE_HIT_TEST_BOUNDS_REGION) != 0U;
            const bool expected = region ? participation != PROGPU_NATIVE_HIT_TEST_POINT_ONLY
                : participation != PROGPU_NATIVE_HIT_TEST_REGION_ONLY;
            require(progpu_native_engine_begin_hit_test(engine, &hit_query, &hit_token) == PROGPU_NATIVE_STATUS_SUCCESS &&
                progpu_native_engine_wait_hit_test(engine, hit_token, hit_results.data(), hit_results.size(),
                    &hit_count, &hit_summary) == PROGPU_NATIVE_STATUS_SUCCESS,
                "Dawn query-participation completion failed");
            const bool list_query = (query_mode & PROGPU_NATIVE_HIT_TEST_RESULT_CAPACITY_MASK) != 0U;
            // List summaries carry counters; only a zero-list summary carries
            // the topmost owner. Read ordered owners from the returned list.
            const bool owner_matches = !expected || (list_query
                ? hit_count == 1U && hit_results[0U].id == 796 && hit_results[0U].primitive_index == 0U
                : hit_summary.id == 796 && hit_summary.primitive_index == 0U);
            const bool participation_matches = hit_summary.hit == (expected ? 1U : 0U) &&
                hit_count == (expected && list_query ? 1U : 0U) && owner_matches;
            if (!participation_matches) {
                std::fprintf(stderr, "Dawn participation=%u query=%u expected=%u summary-hit=%u summary-id=%d count=%u result-id=%d\n",
                    participation, query_mode, expected ? 1U : 0U, hit_summary.hit,
                    hit_summary.id, hit_count, hit_count == 0U ? -1 : hit_results[0U].id);
            }
            require(participation_matches, "Dawn point/region participation diverged");
        }
    }

    auto patch_scene = create_semantic_image_patch_scene_stream(64U, 48U);
    require(!patch_scene.empty(),
        "native image patch fixture build failed");
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        patch_scene.data(),
        patch_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 1U &&
        scene_metrics.resource_count == 1U &&
        scene_metrics.draw_count == 1U,
        "native image patch scene update failed");
    semantic_frame.scene_id = 95U;
    semantic_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 1U &&
        semantic_metrics.draw_call_count == 1U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes ==
            18U * 56U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes <= 16U,
        "native image patch batch did not render as one GPU draw");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U,
        "stable native image patch replay rebuilt retained resources");
    require(progpu_native_engine_wait_prewarm(engine) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "native prewarm wait failed before device-loss check");
    require(progpu_native_engine_mark_device_lost(engine) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "native device-loss notification failed");
    require(progpu_native_engine_mark_device_lost(engine) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "native device-loss notification was not idempotent");
    require(progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_DEVICE_LOST,
        "lost native engine did not fail closed");
    auto loss_updated_scene = renderable_scene;
    progpu_native_scene_header loss_updated_header{};
    std::memcpy(
        &loss_updated_header,
        loss_updated_scene.data(),
        sizeof(loss_updated_header));
    loss_updated_header.scene_id = 191U;
    loss_updated_header.generation = 1U;
    std::memcpy(
        loss_updated_scene.data(),
        &loss_updated_header,
        sizeof(loss_updated_header));
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        loss_updated_scene.data(),
        loss_updated_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "CPU-only scene replacement after device loss failed");
    semantic_frame.scene_id = 191U;
    semantic_frame.generation = 1U;
    progpu_native_engine* replacement_engine{};
    require(progpu_native_dawn_engine_recreate(
        engine,
        &engine_options,
        &replacement_engine) == PROGPU_NATIVE_STATUS_SUCCESS &&
        replacement_engine != nullptr,
        "native Dawn engine recreation failed");
    progpu_native_engine_destroy(engine);
    engine = replacement_engine;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    const auto replacement_render_status = progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics);
    const auto replacement_render_valid =
        replacement_render_status == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.payload_hash != 0U &&
        semantic_metrics.payload_hash != semantic_payload_hash &&
        semantic_metrics.vertex_upload_bytes != 0U &&
        semantic_metrics.text_style_upload_bytes ==
            3U * sizeof(progpu_native_scene_text_style);
    if (!replacement_render_valid) {
        std::fprintf(stderr,
            "replacement render status=%u hash=%llu previous=%llu "
            "vertex=%llu index=%llu texture=%llu uniform=%llu "
            "text-style=%llu\n",
            static_cast<unsigned>(replacement_render_status),
            static_cast<unsigned long long>(semantic_metrics.payload_hash),
            static_cast<unsigned long long>(semantic_payload_hash),
            static_cast<unsigned long long>(semantic_metrics.vertex_upload_bytes),
            static_cast<unsigned long long>(semantic_metrics.index_upload_bytes),
            static_cast<unsigned long long>(semantic_metrics.texture_upload_bytes),
            static_cast<unsigned long long>(semantic_metrics.uniform_upload_bytes),
            static_cast<unsigned long long>(semantic_metrics.text_style_upload_bytes));
    }
    require(replacement_render_valid,
        "replacement Dawn engine did not rebuild retained GPU state");
    const std::uint64_t replacement_payload_hash =
        semantic_metrics.payload_hash;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    const auto stable_recovery_status = progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics);
    const auto stable_recovery_reused =
        stable_recovery_status == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.payload_hash == replacement_payload_hash &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U &&
        semantic_metrics.text_style_upload_bytes == 0U;
    if (!stable_recovery_reused) {
        std::fprintf(stderr,
            "stable recovery status=%u hash=%llu expected=%llu vertex=%llu "
            "index=%llu texture=%llu uniform=%llu text-style=%llu\n",
            static_cast<unsigned>(stable_recovery_status),
            static_cast<unsigned long long>(semantic_metrics.payload_hash),
            static_cast<unsigned long long>(replacement_payload_hash),
            static_cast<unsigned long long>(
                semantic_metrics.vertex_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.index_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.texture_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.uniform_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.text_style_upload_bytes));
    }
    require(stable_recovery_reused,
        "stable Dawn replay after device recovery rebuilt resources");
    std::uint64_t semantic_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &semantic_submission) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_submission != 0U,
        "semantic scene submission token unavailable");

    auto color_glyph_scene = create_semantic_color_glyph_scene_stream(
        semantic_frame.width,
        semantic_frame.height);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        color_glyph_scene.data(),
        color_glyph_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "retained color-glyph scene update failed");
    semantic_frame.scene_id = 97U;
    semantic_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 3U &&
        semantic_metrics.color_glyph_upload_bytes == 16U,
        "retained color-glyph WebGPU render failed");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.color_glyph_upload_bytes == 0U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.coverage_staging_bytes == 0U,
        "stable retained color-glyph replay rebuilt GPU resources");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture color_external{};
    color_external.struct_size = sizeof(color_external);
    require(api.present(provider, canvas, &color_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        color_external.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (color_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "color-glyph scene presentation failed");
    verify_semantic_color_glyph_scene(
        reinterpret_cast<IOSurfaceRef>(color_external.shared_handle),
        "progpu-native-semantic-color-glyph.ppm");
    api.release_external(provider, &color_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr,
        "semantic restore canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic restore texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr, "semantic restore target view creation failed");
    semantic_frame.target_view = reinterpret_cast<std::uintptr_t>(view);

    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        renderable_scene.data(),
        renderable_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "mixed semantic scene restore after color-glyph test failed");
    semantic_frame.scene_id = 91U;
    semantic_frame.generation = 3U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &semantic_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "mixed semantic scene rerender after color-glyph test failed");
    require(progpu_native_engine_get_last_submission(
        engine,
        &semantic_submission) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_submission != 0U,
        "semantic restore submission token unavailable");

    auto damage_frame = semantic_frame;
    damage_frame.flags = PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET |
        PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT;
    damage_frame.damage_x = 0.0F;
    damage_frame.damage_y = 0.0F;
    damage_frame.damage_width = 32.0F;
    damage_frame.damage_height = 16.0F;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &damage_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U,
        "flat semantic damage replay rebuilt retained GPU resources");
    require(progpu_native_engine_get_last_submission(
        engine,
        &semantic_submission) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_submission != 0U,
        "semantic damage replay submission token unavailable");

    auto invalid_style_scene = create_renderable_semantic_scene_stream(4U);
    progpu_native_scene_header invalid_style_header{};
    std::memcpy(
        &invalid_style_header,
        invalid_style_scene.data(),
        sizeof(invalid_style_header));
    progpu_native_scene_resource invalid_style_resource{};
    std::memcpy(
        &invalid_style_resource,
        invalid_style_scene.data() + invalid_style_header.resource_offset +
            10U * invalid_style_header.resource_stride,
        sizeof(invalid_style_resource));
    progpu_native_scene_text_style invalid_style{};
    std::memcpy(
        &invalid_style,
        invalid_style_scene.data() + invalid_style_resource.payload_offset,
        sizeof(invalid_style));
    invalid_style.color.a = std::numeric_limits<float>::quiet_NaN();
    std::memcpy(
        invalid_style_scene.data() + invalid_style_resource.payload_offset,
        &invalid_style,
        sizeof(invalid_style));
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        invalid_style_scene.data(),
        invalid_style_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        scene_metrics.validation_error ==
            PROGPU_NATIVE_SCENE_VALIDATION_VALUE,
        "non-finite retained text style was accepted");
    auto invalid_value_scene = create_renderable_semantic_scene_stream(4U);
    progpu_native_scene_header invalid_header{};
    std::memcpy(
        &invalid_header,
        invalid_value_scene.data(),
        sizeof(invalid_header));
    progpu_native_scene_command invalid_image_command{};
    std::memcpy(
        &invalid_image_command,
        invalid_value_scene.data() + invalid_header.command_offset +
            3U * invalid_header.command_stride,
        sizeof(invalid_image_command));
    progpu_native_scene_image_draw invalid_image{};
    std::memcpy(
        &invalid_image,
        invalid_value_scene.data() + invalid_image_command.payload_offset,
        sizeof(invalid_image));
    invalid_image.opacity = std::numeric_limits<float>::quiet_NaN();
    std::memcpy(
        invalid_value_scene.data() + invalid_image_command.payload_offset,
        &invalid_image,
        sizeof(invalid_image));
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        invalid_value_scene.data(),
        invalid_value_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "structurally valid semantic value-preflight scene was rejected");
    progpu_native_scene_frame invalid_frame = semantic_frame;
    invalid_frame.generation = 4U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &invalid_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        semantic_metrics.submission_count == 0U,
        "semantic value preflight did not fail before submission");
    std::uint64_t submission_after_invalid{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &submission_after_invalid) == PROGPU_NATIVE_STATUS_SUCCESS &&
        submission_after_invalid == semantic_submission,
        "failed semantic value preflight mutated the submission timeline");
    std::uint8_t semantic_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        semantic_submission,
        1U,
        &semantic_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_complete != 0U,
        "mixed semantic scene did not reach GPU completion");

    auto over_budget_scene = create_over_budget_semantic_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        over_budget_scene.data(),
        over_budget_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "structurally valid over-budget semantic scene was rejected early");
    progpu_native_scene_frame over_budget_frame = semantic_frame;
    over_budget_frame.scene_id = 92U;
    over_budget_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &over_budget_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_OUT_OF_MEMORY &&
        semantic_metrics.submission_count == 0U,
        "semantic compilation budget did not fail before submission");
    std::uint64_t submission_after_budget_failure{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &submission_after_budget_failure) == PROGPU_NATIVE_STATUS_SUCCESS &&
        submission_after_budget_failure == semantic_submission,
        "semantic compilation budget failure mutated the submission timeline");

    auto layer_scene = create_semantic_layer_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        layer_scene.data(),
        layer_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 2U &&
        scene_metrics.draw_count == 0U &&
        scene_metrics.maximum_stack_depth == 1U &&
        scene_metrics.payload_bytes == sizeof(progpu_native_scene_layer),
        "typed semantic layer descriptor update failed");
    progpu_native_scene_frame layer_frame = semantic_frame;
    layer_frame.scene_id = 93U;
    layer_frame.generation = 1U;
    layer_frame.width = 65536U;
    layer_frame.height = 65536U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &layer_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_OUT_OF_MEMORY &&
        semantic_metrics.submission_count == 0U,
        "semantic layer pixel budget did not fail before submission");
    layer_frame.width = std::numeric_limits<std::uint32_t>::max();
    layer_frame.height = std::numeric_limits<std::uint32_t>::max();
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &layer_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_OUT_OF_MEMORY &&
        semantic_metrics.submission_count == 0U,
        "semantic layer pixel-budget arithmetic did not fail closed");
    std::uint64_t submission_after_layer_failure{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &submission_after_layer_failure) == PROGPU_NATIVE_STATUS_SUCCESS &&
        submission_after_layer_failure == semantic_submission,
        "semantic layer preflight mutated the submission timeline");

    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture semantic_external{};
    semantic_external.struct_size = sizeof(semantic_external);
    require(api.present(provider, canvas, &semantic_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        semantic_external.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (semantic_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic scene presentation failed");
    verify_semantic_scene(
        reinterpret_cast<IOSurfaceRef>(semantic_external.shared_handle),
        "progpu-native-semantic-scene.ppm");
    api.release_external(provider, &semantic_external);
    api.destroy_canvas(provider, canvas);

    // Repeated clipped slices of a large 3320x2060 (~6.9 MB) filled path
    // (100 slices = ~690 MB naive > 256 MiB) must deduplicate in preflight and
    // render with a single path tile, both for distinct resources with
    // identical bytes and for a shared path resource.
    {
        auto* clipped_canvas = api.create_canvas(
            provider, &canvas_configuration, 64U, 48U);
        require(clipped_canvas != nullptr, "clipped path canvas creation failed");
        std::uintptr_t clipped_tex_handle = 0U;
        require(api.acquire(provider, clipped_canvas, &clipped_tex_handle) ==
                WEBSCENE_GPU_STATUS_SUCCESS && clipped_tex_handle != 0U,
            "clipped path canvas texture acquisition failed");
        auto* clipped_tex = reinterpret_cast<WGPUTexture>(clipped_tex_handle);
        auto* clipped_view = resolve<WGPUProcTextureCreateView>(
            api, provider, "wgpuTextureCreateView")(
            clipped_tex, &view_descriptor);
        require(clipped_view != nullptr, "clipped path target view creation failed");
        for (int mode = 0; mode < 2; ++mode) {
            progpu::native::semantic_scene_builder clipped_builder(
                static_cast<std::uint64_t>(920 + mode), 1U);
            std::uint32_t clipped_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
            require(clipped_builder.add_solid_brush(
                {0.92F, 0.94F, 0.96F, 1.0F}, 1.0F, clipped_brush),
                "clipped path test brush");
            const auto mk_line = [](float x0, float y0, float x1, float y1) {
                return progpu_native_path_segment{
                    {x0, y0}, {x1, y1}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U};
            };
            const std::array<progpu_native_path_segment, 4U> clipped_segs{{
                mk_line(0.0F, 0.0F, 1660.0F, 0.0F),
                mk_line(1660.0F, 0.0F, 1660.0F, 1030.0F),
                mk_line(1660.0F, 1030.0F, 0.0F, 1030.0F),
                mk_line(0.0F, 1030.0F, 0.0F, 0.0F),
            }};
            const progpu_native_scene_path_fill clipped_path{
                0U, clipped_segs.size(), 0U, 0U, 0.0F, 0.0F, 1660.0F, 1030.0F,
                {1.0F, 1.0F, 1.0F, 1.0F}, {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F},
                PROGPU_NATIVE_FILL_RULE_NON_ZERO, 4U};
            const progpu_native_image_rect clipped_bounds{0.0F, 0.0F, 3320.0F, 2060.0F};
            std::uint32_t shared_path_res = PROGPU_NATIVE_SCENE_NO_INDEX;
            for (std::uint32_t s = 0U; s < 100U; ++s) {
                progpu_native_scene_state slice_state{};
                slice_state.struct_size = sizeof(slice_state);
                slice_state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
                slice_state.opacity = 1.0F;
                slice_state.clip_rect = {0.0F, static_cast<float>(s) * 0.4F, 64.0F, 0.4F};
                slice_state.transform = {2.0F, 0.0F, 0.0F, 2.0F, 0.0F, 0.0F};
                slice_state.mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
                slice_state.guideline_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
                std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
                require(clipped_builder.add_state(slice_state, state_index),
                    "clipped path slice state");
                if (mode == 1 && shared_path_res != PROGPU_NATIVE_SCENE_NO_INDEX) {
                    require(clipped_builder.draw_path_resource(
                        shared_path_res, {&clipped_brush, 1U}, clipped_bounds, state_index),
                        "clipped shared path draw");
                } else {
                    require(clipped_builder.draw_paths(
                        {&clipped_path, 1U}, clipped_segs, {&clipped_brush, 1U},
                        clipped_bounds, state_index),
                        "clipped distinct path draw");
                    if (mode == 1) {
                        require(clipped_builder.last_path_resource(shared_path_res),
                            "clipped shared path resource");
                    }
                }
            }
            std::vector<std::byte> clipped_stream;
            require(clipped_builder.build(clipped_stream), "clipped path stream build");
            scene_metrics = {};
            scene_metrics.struct_size = sizeof(scene_metrics);
            require(progpu_native_engine_update_scene(
                engine, clipped_stream.data(), clipped_stream.size(),
                &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "clipped repeated path scene update failed");
            progpu_native_scene_frame clipped_frame = semantic_frame;
            clipped_frame.target_view = reinterpret_cast<std::uintptr_t>(clipped_view);
            clipped_frame.scene_id = static_cast<std::uint64_t>(920 + mode);
            clipped_frame.generation = 1U;
            semantic_metrics = {};
            semantic_metrics.struct_size = sizeof(semantic_metrics);
            require(progpu_native_engine_render_scene(
                engine, &clipped_frame, &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
                "100 clipped slices of a 3320x2060 path exceeded preflight coverage budget");
            constexpr std::uint64_t single_large_tile_bytes =
                static_cast<std::uint64_t>((3328U + 255U) & ~255U) * 2068U;
            require(semantic_metrics.coverage_staging_bytes <= single_large_tile_bytes,
                "clipped repeated path staged more than a single atlas tile");
            std::uint64_t clipped_sub = 0U;
            require(progpu_native_engine_get_last_submission(
                engine, &clipped_sub) == PROGPU_NATIVE_STATUS_SUCCESS,
                "could not read submission after clipped repeated path render");
            std::uint8_t clipped_done{};
            require(progpu_native_engine_poll_submission(
                engine, clipped_sub, 1U, &clipped_done) == PROGPU_NATIVE_STATUS_SUCCESS &&
                clipped_done != 0U,
                "clipped repeated path render did not complete");
        }
        resolve<WGPUProcTextureViewRelease>(
            api, provider, "wgpuTextureViewRelease")(clipped_view);
        resolve<WGPUProcTextureRelease>(
            api, provider, "wgpuTextureRelease")(clipped_tex);
        webscene_gpu_external_texture clipped_external{};
        clipped_external.struct_size = sizeof(clipped_external);
        require(api.present(provider, clipped_canvas, &clipped_external) ==
                WEBSCENE_GPU_STATUS_SUCCESS,
            "clipped repeated path presentation failed");
        api.release_external(provider, &clipped_external);
        api.destroy_canvas(provider, clipped_canvas);
    }

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr, "semantic layer canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic layer canvas texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr, "semantic layer target view creation failed");

    auto opacity_layer_scene =
        create_semantic_opacity_layer_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        opacity_layer_scene.data(),
        opacity_layer_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 13U &&
        scene_metrics.draw_count == 5U &&
        scene_metrics.maximum_stack_depth == 2U,
        "nested semantic opacity-layer update failed");
    progpu_native_scene_frame opacity_layer_frame = semantic_frame;
    opacity_layer_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    opacity_layer_frame.scene_id = 94U;
    opacity_layer_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &opacity_layer_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 13U &&
        semantic_metrics.draw_call_count == 8U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes != 0U,
        "nested semantic opacity-layer rendering failed");
    progpu_native_layer_metrics semantic_layer_metrics{};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.texture_width == 28U &&
        semantic_layer_metrics.texture_height == 16U &&
        semantic_layer_metrics.allocation_count >= 2U &&
        semantic_layer_metrics.content_pass_count == 3U &&
        semantic_layer_metrics.composite_pass_count == 3U &&
        semantic_layer_metrics.cache_hit == 0U &&
        semantic_layer_metrics.texture_bytes == 2816U &&
        semantic_layer_metrics.vertex_upload_bytes != 0U,
        "semantic opacity-layer allocation metrics are incorrect");
    const std::uint32_t semantic_layer_allocation_count =
        semantic_layer_metrics.allocation_count;
    const std::uint64_t opacity_layer_payload_hash =
        semantic_metrics.payload_hash;
    {
        const progpu_native_rect interleaved_rectangle{
            2.0F,
            2.0F,
            8.0F,
            8.0F,
            {0.2F, 0.4F, 0.8F, 1.0F}};
        progpu_native_draw_state interleaved_state{};
        interleaved_state.struct_size = sizeof(interleaved_state);
        interleaved_state.opacity = 1.0F;
        interleaved_state.group_opacity = 0.5F;
        interleaved_state.group_revision = 77U;
        interleaved_state.group_blend_mode =
            PROGPU_NATIVE_BLEND_SRC_OVER;
        progpu_native_frame interleaved_frame{};
        interleaved_frame.struct_size = sizeof(interleaved_frame);
        interleaved_frame.width = 32U;
        interleaved_frame.height = 24U;
        interleaved_frame.dpi_scale = 1.0F;
        interleaved_frame.target_view =
            reinterpret_cast<std::uintptr_t>(view);
        interleaved_frame.clear_color = semantic_frame.clear_color;
        interleaved_frame.rects = &interleaved_rectangle;
        interleaved_frame.rect_count = 1U;
        interleaved_frame.draw_state = &interleaved_state;
        progpu_native_frame_metrics interleaved_metrics{};
        interleaved_metrics.struct_size = sizeof(interleaved_metrics);
        require(progpu_native_engine_render(
            engine,
            &interleaved_frame,
            &interleaved_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
            interleaved_metrics.draw_call_count == 1U,
            "interleaved frame-group render failed");
    }
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    const auto interleaved_rebuild_status = progpu_native_engine_render_scene(
        engine,
        &opacity_layer_frame,
        &semantic_metrics);
    const auto interleaved_rebuild_valid =
        interleaved_rebuild_status == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 13U &&
        semantic_metrics.draw_call_count == 8U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes != 0U &&
        semantic_metrics.coverage_staging_bytes == 0U &&
        semantic_metrics.payload_hash == opacity_layer_payload_hash;
    if (!interleaved_rebuild_valid) {
        std::fprintf(stderr,
            "interleaved rebuild status=%u commands=%u draws=%u "
            "submissions=%llu vertex=%llu index=%llu texture=%llu "
            "uniform=%llu coverage=%llu hash=%llu expected=%llu\n",
            static_cast<unsigned>(interleaved_rebuild_status),
            semantic_metrics.command_count,
            semantic_metrics.draw_call_count,
            static_cast<unsigned long long>(semantic_metrics.submission_count),
            static_cast<unsigned long long>(
                semantic_metrics.vertex_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.index_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.texture_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.uniform_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.coverage_staging_bytes),
            static_cast<unsigned long long>(semantic_metrics.payload_hash),
            static_cast<unsigned long long>(opacity_layer_payload_hash));
    }
    require(interleaved_rebuild_valid,
        "interleaved semantic opacity-layer rebuild did not restore state");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.allocation_count ==
            semantic_layer_allocation_count &&
        semantic_layer_metrics.content_pass_count == 3U &&
        semantic_layer_metrics.composite_pass_count == 3U &&
        semantic_layer_metrics.cache_hit == 0U &&
        semantic_layer_metrics.texture_bytes == 2816U &&
        semantic_layer_metrics.vertex_upload_bytes == 0U &&
        semantic_layer_metrics.uniform_upload_bytes != 0U,
        "interleaved semantic opacity-layer metrics are incorrect");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &opacity_layer_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 13U &&
        semantic_metrics.draw_call_count == 8U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U &&
        semantic_metrics.coverage_staging_bytes == 0U &&
        semantic_metrics.payload_hash == opacity_layer_payload_hash,
        "stable semantic opacity-layer replay rebuilt retained resources");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.allocation_count ==
            semantic_layer_allocation_count &&
        semantic_layer_metrics.content_pass_count == 3U &&
        semantic_layer_metrics.composite_pass_count == 3U &&
        semantic_layer_metrics.cache_hit == 1U &&
        semantic_layer_metrics.texture_bytes == 2816U &&
        semantic_layer_metrics.vertex_upload_bytes == 0U &&
        semantic_layer_metrics.uniform_upload_bytes == 0U,
        "stable semantic opacity-layer metrics did not report retained reuse");
    std::uint64_t opacity_layer_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &opacity_layer_submission) == PROGPU_NATIVE_STATUS_SUCCESS &&
        opacity_layer_submission > semantic_submission,
        "semantic opacity-layer submission token unavailable");
    std::uint8_t opacity_layer_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        opacity_layer_submission,
        1U,
        &opacity_layer_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        opacity_layer_complete != 0U,
        "semantic opacity-layer scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture opacity_layer_external{};
    opacity_layer_external.struct_size = sizeof(opacity_layer_external);
    require(api.present(provider, canvas, &opacity_layer_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        opacity_layer_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (opacity_layer_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic opacity-layer presentation failed");
    verify_semantic_layer_scene(
        reinterpret_cast<IOSurfaceRef>(
            opacity_layer_external.shared_handle),
        "progpu-native-semantic-layers.ppm");
    api.release_external(provider, &opacity_layer_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr,
        "semantic advanced-blend canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic advanced-blend canvas texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic advanced-blend target view creation failed");

    auto advanced_blend_scene =
        create_semantic_advanced_blend_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        advanced_blend_scene.data(),
        advanced_blend_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 4U &&
        scene_metrics.resource_count == 2U &&
        scene_metrics.draw_count == 2U &&
        scene_metrics.maximum_stack_depth == 1U,
        "semantic advanced-blend scene update failed");
    progpu_native_scene_frame advanced_blend_frame = semantic_frame;
    advanced_blend_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    advanced_blend_frame.scene_id = 97U;
    advanced_blend_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &advanced_blend_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 6U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes != 0U,
        "semantic destination-aware blend rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.content_pass_count == 1U &&
        semantic_layer_metrics.composite_pass_count == 1U &&
        semantic_layer_metrics.cache_hit == 0U,
        "semantic destination-aware blend metrics are incorrect");
    std::uint64_t advanced_blend_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &advanced_blend_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic advanced-blend submission token unavailable");
    std::uint8_t advanced_blend_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        advanced_blend_submission,
        1U,
        &advanced_blend_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        advanced_blend_complete != 0U,
        "semantic advanced-blend scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture advanced_blend_external{};
    advanced_blend_external.struct_size =
        sizeof(advanced_blend_external);
    require(api.present(provider, canvas, &advanced_blend_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        advanced_blend_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (advanced_blend_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic advanced-blend presentation failed");
    verify_semantic_advanced_blend_scene(
        reinterpret_cast<IOSurfaceRef>(
            advanced_blend_external.shared_handle),
        "progpu-native-semantic-advanced-blend.ppm");
    api.release_external(provider, &advanced_blend_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr,
        "semantic backdrop canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic backdrop canvas texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic backdrop target view creation failed");

    auto backdrop_scene = create_semantic_backdrop_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        backdrop_scene.data(),
        backdrop_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 6U &&
        scene_metrics.resource_count == 4U &&
        scene_metrics.draw_count == 2U &&
        scene_metrics.maximum_stack_depth == 1U,
        "semantic backdrop scene update failed");
    progpu_native_scene_frame backdrop_frame = semantic_frame;
    backdrop_frame.target_view = reinterpret_cast<std::uintptr_t>(view);
    backdrop_frame.scene_id = 98U;
    backdrop_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &backdrop_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 6U &&
        semantic_metrics.draw_call_count == 6U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes != 0U &&
        semantic_metrics.uniform_upload_bytes != 0U &&
        semantic_metrics.brush_upload_bytes ==
            4U * sizeof(progpu_native_scene_brush) &&
        semantic_metrics.gradient_stop_upload_bytes ==
            3U * sizeof(progpu_native_scene_gradient_stop),
        "semantic backdrop rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.texture_width == 32U &&
        semantic_layer_metrics.texture_height == 32U &&
        semantic_layer_metrics.content_pass_count == 2U &&
        semantic_layer_metrics.composite_pass_count == 2U &&
        semantic_layer_metrics.effect_count == 1U &&
        semantic_layer_metrics.effect_pass_count == 2U &&
        semantic_layer_metrics.effect_cache_hit == 0U &&
        semantic_layer_metrics.texture_bytes == 16384U &&
        semantic_layer_metrics.effect_texture_bytes == 12288U,
        "semantic backdrop layer metrics are incorrect");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &backdrop_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 6U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U &&
        semantic_metrics.coverage_staging_bytes == 0U &&
        semantic_metrics.brush_upload_bytes == 0U &&
        semantic_metrics.gradient_stop_upload_bytes == 0U,
        "stable semantic backdrop replay rebuilt retained resources");
    struct legacy_scene_frame_metrics_v3 {
        std::uint32_t struct_size;
        std::uint32_t command_count;
        std::uint32_t draw_call_count;
        std::uint32_t family_switch_count;
        std::uint64_t submission_count;
        std::uint64_t vertex_upload_bytes;
        std::uint64_t index_upload_bytes;
        std::uint64_t texture_upload_bytes;
        std::uint64_t uniform_upload_bytes;
        std::uint64_t coverage_staging_bytes;
        std::uint64_t payload_hash;
    };
    static_assert(sizeof(legacy_scene_frame_metrics_v3) == 72U);
    struct legacy_scene_frame_metrics_guard {
        legacy_scene_frame_metrics_v3 metrics{};
        std::uint64_t canary{0XABCD'0123'4567'89EFULL};
    } legacy_metrics{};
    legacy_metrics.metrics.struct_size =
        sizeof(legacy_scene_frame_metrics_v3);
    require(progpu_native_engine_render_scene(
        engine,
        &backdrop_frame,
        reinterpret_cast<progpu_native_scene_frame_metrics*>(
            &legacy_metrics.metrics)) == PROGPU_NATIVE_STATUS_SUCCESS &&
        legacy_metrics.metrics.command_count == 6U &&
        legacy_metrics.metrics.draw_call_count == 6U &&
        legacy_metrics.metrics.submission_count == 1U &&
        legacy_metrics.metrics.vertex_upload_bytes == 0U &&
        legacy_metrics.metrics.index_upload_bytes == 0U &&
        legacy_metrics.metrics.texture_upload_bytes == 0U &&
        legacy_metrics.metrics.uniform_upload_bytes == 0U &&
        legacy_metrics.metrics.coverage_staging_bytes == 0U &&
        legacy_metrics.metrics.payload_hash != 0U &&
        legacy_metrics.canary == 0XABCD'0123'4567'89EFULL,
        "legacy semantic frame metrics ABI was overwritten");
    struct legacy_scene_frame_metrics_v4 {
        legacy_scene_frame_metrics_v3 base{};
        std::uint64_t brush_upload_bytes{};
        std::uint64_t gradient_stop_upload_bytes{};
    };
    static_assert(sizeof(legacy_scene_frame_metrics_v4) == 88U);
    struct legacy_scene_frame_metrics_v4_guard {
        legacy_scene_frame_metrics_v4 metrics{};
        std::uint64_t canary{0X1020'3040'5060'7080ULL};
    } legacy_v4_metrics{};
    legacy_v4_metrics.metrics.base.struct_size =
        sizeof(legacy_scene_frame_metrics_v4);
    require(progpu_native_engine_render_scene(
        engine,
        &backdrop_frame,
        reinterpret_cast<progpu_native_scene_frame_metrics*>(
            &legacy_v4_metrics.metrics)) == PROGPU_NATIVE_STATUS_SUCCESS &&
        legacy_v4_metrics.metrics.base.command_count == 6U &&
        legacy_v4_metrics.metrics.base.draw_call_count == 6U &&
        legacy_v4_metrics.metrics.base.submission_count == 1U &&
        legacy_v4_metrics.metrics.brush_upload_bytes == 0U &&
        legacy_v4_metrics.metrics.gradient_stop_upload_bytes == 0U &&
        legacy_v4_metrics.canary == 0X1020'3040'5060'7080ULL,
        "pre-text-style semantic frame metrics ABI was overwritten");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.cache_hit == 1U &&
        semantic_layer_metrics.effect_pass_count == 2U &&
        semantic_layer_metrics.effect_cache_hit == 0U,
        "stable semantic backdrop replay cached parent-dependent pixels");
    std::uint64_t backdrop_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &backdrop_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic backdrop submission token unavailable");
    std::uint8_t backdrop_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        backdrop_submission,
        1U,
        &backdrop_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        backdrop_complete != 0U,
        "semantic backdrop scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture backdrop_external{};
    backdrop_external.struct_size = sizeof(backdrop_external);
    require(api.present(provider, canvas, &backdrop_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        backdrop_external.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (backdrop_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic backdrop presentation failed");
    verify_semantic_backdrop_scene(
        reinterpret_cast<IOSurfaceRef>(backdrop_external.shared_handle),
        "progpu-native-semantic-backdrop.ppm");
    api.release_external(provider, &backdrop_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr,
        "semantic masked layer canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic masked layer canvas texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic masked layer target view creation failed");

    auto masked_layer_scene =
        create_semantic_masked_layer_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        masked_layer_scene.data(),
        masked_layer_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 5U &&
        scene_metrics.resource_count == 2U &&
        scene_metrics.draw_count == 1U &&
        scene_metrics.maximum_stack_depth == 2U,
        "semantic masked layer update failed");
    progpu_native_scene_frame masked_layer_frame = semantic_frame;
    masked_layer_frame.target_view = reinterpret_cast<std::uintptr_t>(view);
    masked_layer_frame.scene_id = 95U;
    masked_layer_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &masked_layer_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 5U &&
        semantic_metrics.draw_call_count == 3U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.uniform_upload_bytes != 0U,
        "semantic masked layer rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.texture_width == 40U &&
        semantic_layer_metrics.texture_height == 32U &&
        semantic_layer_metrics.content_pass_count == 2U &&
        semantic_layer_metrics.composite_pass_count == 2U &&
        semantic_layer_metrics.cache_hit == 0U &&
        semantic_layer_metrics.texture_bytes == 8192U &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_ROUNDED_RECTANGLE &&
        semantic_layer_metrics.mask_uniform_upload_bytes ==
            24U * sizeof(float),
        "semantic masked layer metrics are incorrect");
    const std::uint32_t masked_layer_allocation_count =
        semantic_layer_metrics.allocation_count;
    const std::uint32_t masked_bind_group_generation =
        semantic_layer_metrics.mask_bind_group_generation;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &masked_layer_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U &&
        semantic_metrics.coverage_staging_bytes == 0U,
        "stable semantic masked layer replay rebuilt retained resources");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.allocation_count ==
            masked_layer_allocation_count &&
        semantic_layer_metrics.cache_hit == 1U &&
        semantic_layer_metrics.mask_bind_group_generation ==
            masked_bind_group_generation &&
        semantic_layer_metrics.mask_uniform_upload_bytes == 0U &&
        semantic_layer_metrics.uniform_upload_bytes == 0U,
        "stable semantic masked layer metrics did not retain resources");
    std::uint64_t masked_layer_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &masked_layer_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic masked layer submission token unavailable");
    std::uint8_t masked_layer_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        masked_layer_submission,
        1U,
        &masked_layer_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        masked_layer_complete != 0U,
        "semantic masked layer scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture masked_layer_external{};
    masked_layer_external.struct_size = sizeof(masked_layer_external);
    require(api.present(provider, canvas, &masked_layer_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        masked_layer_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (masked_layer_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic masked layer presentation failed");
    verify_semantic_masked_layer_scene(
        reinterpret_cast<IOSurfaceRef>(
            masked_layer_external.shared_handle),
        "progpu-native-semantic-masked-layer.ppm");
    api.release_external(provider, &masked_layer_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr,
        "semantic state-mask canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic state-mask texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic state-mask target view creation failed");
    auto state_mask_scene =
        create_semantic_state_mask_scene_stream(64U, 48U);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        state_mask_scene.data(),
        state_mask_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 3U &&
        scene_metrics.resource_count == 3U &&
        scene_metrics.draw_count == 1U,
        "semantic state-mask scene update failed");
    progpu_native_scene_frame state_mask_frame = semantic_frame;
    state_mask_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    state_mask_frame.scene_id = 102U;
    state_mask_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &state_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 3U &&
        semantic_metrics.draw_call_count == 1U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        (semantic_metrics.uniform_upload_bytes >= 24U * sizeof(float) ||
            semantic_metrics.vertex_upload_bytes != 0U),
        "semantic state-mask rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_ROUNDED_RECTANGLE &&
        semantic_layer_metrics.content_pass_count == 0U &&
        semantic_layer_metrics.composite_pass_count == 0U &&
        semantic_layer_metrics.texture_bytes == 0U &&
        (semantic_layer_metrics.mask_uniform_upload_bytes ==
                4U * 24U * sizeof(float) ||
            semantic_layer_metrics.mask_uniform_upload_bytes == 0U),
        "semantic state-mask metrics are incorrect");
    const std::uint32_t state_mask_bind_group_generation =
        semantic_layer_metrics.mask_bind_group_generation;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &state_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U,
        "stable semantic state-mask replay rebuilt retained resources");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.cache_hit == 1U &&
        semantic_layer_metrics.mask_bind_group_generation ==
            state_mask_bind_group_generation &&
        semantic_layer_metrics.mask_uniform_upload_bytes == 0U,
        "stable semantic state-mask metrics did not retain resources");
    std::uint64_t state_mask_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &state_mask_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic state-mask submission token unavailable");
    std::uint8_t state_mask_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        state_mask_submission,
        1U,
        &state_mask_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        state_mask_complete != 0U,
        "semantic state-mask scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture state_mask_external{};
    state_mask_external.struct_size = sizeof(state_mask_external);
    require(api.present(provider, canvas, &state_mask_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        state_mask_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (state_mask_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic state-mask presentation failed");
    verify_semantic_state_mask_scene(
        reinterpret_cast<IOSurfaceRef>(
            state_mask_external.shared_handle),
        "progpu-native-semantic-state-mask.ppm");
    api.release_external(provider, &state_mask_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr,
        "semantic state-mask media canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic state-mask media texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic state-mask media target view creation failed");
    auto state_mask_media_scene =
        create_semantic_state_mask_media_scene_stream(64U, 48U);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        state_mask_media_scene.data(),
        state_mask_media_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 2U &&
        scene_metrics.resource_count == 4U &&
        scene_metrics.draw_count == 2U,
        "semantic state-mask media scene update failed");
    progpu_native_scene_frame state_mask_media_frame = semantic_frame;
    state_mask_media_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    state_mask_media_frame.scene_id = 103U;
    state_mask_media_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &state_mask_media_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 2U &&
        semantic_metrics.draw_call_count == 2U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.texture_upload_bytes == 96U &&
        semantic_metrics.color_glyph_upload_bytes == 16U &&
        semantic_metrics.uniform_upload_bytes >= 24U * sizeof(float),
        "semantic state-mask media rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_TEXTURE &&
        semantic_layer_metrics.content_pass_count == 0U &&
        semantic_layer_metrics.composite_pass_count == 0U &&
        semantic_layer_metrics.mask_uniform_upload_bytes ==
            24U * sizeof(float),
        "semantic state-mask media metrics are incorrect");
    const std::uint32_t state_mask_media_bind_group_generation =
        semantic_layer_metrics.mask_bind_group_generation;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &state_mask_media_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U &&
        semantic_metrics.color_glyph_upload_bytes == 0U,
        "stable semantic state-mask media replay rebuilt resources");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.cache_hit == 1U &&
        semantic_layer_metrics.mask_bind_group_generation ==
            state_mask_media_bind_group_generation &&
        semantic_layer_metrics.mask_uniform_upload_bytes == 0U,
        "stable semantic state-mask media metrics did not retain resources");
    std::uint64_t state_mask_media_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &state_mask_media_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic state-mask media submission token unavailable");
    std::uint8_t state_mask_media_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        state_mask_media_submission,
        1U,
        &state_mask_media_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        state_mask_media_complete != 0U,
        "semantic state-mask media scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture state_mask_media_external{};
    state_mask_media_external.struct_size =
        sizeof(state_mask_media_external);
    require(api.present(provider, canvas, &state_mask_media_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        state_mask_media_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (state_mask_media_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic state-mask media presentation failed");
    verify_semantic_state_mask_media_scene(
        reinterpret_cast<IOSurfaceRef>(
            state_mask_media_external.shared_handle),
        "progpu-native-semantic-state-mask-media.ppm");
    api.release_external(provider, &state_mask_media_external);

    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic mask-chain media texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic mask-chain media target view creation failed");
    auto mask_chain_media_scene =
        create_semantic_state_mask_chain_media_scene_stream(64U, 48U);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        mask_chain_media_scene.data(),
        mask_chain_media_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 2U &&
        scene_metrics.resource_count == 4U &&
        scene_metrics.draw_count == 2U,
        "semantic mask-chain media scene update failed");
    state_mask_media_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    state_mask_media_frame.scene_id = 104U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    const auto mask_chain_media_render_status =
        progpu_native_engine_render_scene(
        engine,
        &state_mask_media_frame,
        &semantic_metrics);
    if (mask_chain_media_render_status != PROGPU_NATIVE_STATUS_SUCCESS ||
        semantic_metrics.command_count != 2U ||
        semantic_metrics.draw_call_count != 2U ||
        semantic_metrics.submission_count != 1U ||
        semantic_metrics.texture_upload_bytes > 32U ||
        semantic_metrics.color_glyph_upload_bytes != 16U ||
        semantic_metrics.uniform_upload_bytes <
            4U * 24U * sizeof(float)) {
        std::fprintf(
            stderr,
            "mask-chain-media status=%u commands=%u draws=%u submits=%llu "
            "texture=%llu glyph=%llu uniforms=%llu\n",
            static_cast<unsigned>(mask_chain_media_render_status),
            semantic_metrics.command_count,
            semantic_metrics.draw_call_count,
            static_cast<unsigned long long>(
                semantic_metrics.submission_count),
            static_cast<unsigned long long>(
                semantic_metrics.texture_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.color_glyph_upload_bytes),
            static_cast<unsigned long long>(
                semantic_metrics.uniform_upload_bytes));
    }
    require(mask_chain_media_render_status == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 2U &&
        semantic_metrics.draw_call_count == 2U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.texture_upload_bytes <= 32U &&
        semantic_metrics.color_glyph_upload_bytes == 16U &&
        semantic_metrics.uniform_upload_bytes >=
            4U * 24U * sizeof(float),
        "semantic mask-chain media rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_ROUNDED_RECTANGLE &&
        semantic_layer_metrics.content_pass_count == 0U &&
        semantic_layer_metrics.composite_pass_count == 0U &&
        semantic_layer_metrics.mask_uniform_upload_bytes ==
            4U * 24U * sizeof(float),
        "semantic mask-chain media metrics are incorrect");
    const std::uint32_t mask_chain_media_bind_group_generation =
        semantic_layer_metrics.mask_bind_group_generation;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &state_mask_media_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U &&
        semantic_metrics.color_glyph_upload_bytes == 0U,
        "stable semantic mask-chain media replay rebuilt resources");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.cache_hit == 1U &&
        semantic_layer_metrics.mask_bind_group_generation ==
            mask_chain_media_bind_group_generation &&
        semantic_layer_metrics.mask_uniform_upload_bytes == 0U,
        "stable semantic mask-chain media metrics did not retain resources");
    std::uint64_t mask_chain_media_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &mask_chain_media_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic mask-chain media submission token unavailable");
    std::uint8_t mask_chain_media_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        mask_chain_media_submission,
        1U,
        &mask_chain_media_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        mask_chain_media_complete != 0U,
        "semantic mask-chain media scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    state_mask_media_external = {};
    state_mask_media_external.struct_size =
        sizeof(state_mask_media_external);
    require(api.present(provider, canvas, &state_mask_media_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        state_mask_media_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (state_mask_media_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic mask-chain media presentation failed");
    verify_semantic_state_mask_media_scene(
        reinterpret_cast<IOSurfaceRef>(
            state_mask_media_external.shared_handle),
        "progpu-native-semantic-state-mask-chain-media.ppm");
    api.release_external(provider, &state_mask_media_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr,
        "semantic coverage-mask canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic coverage-mask texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic coverage-mask target view creation failed");
    auto coverage_mask_scene =
        create_semantic_coverage_mask_scene_stream(64U, 48U);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        coverage_mask_scene.data(),
        coverage_mask_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 3U &&
        scene_metrics.resource_count == 2U &&
        scene_metrics.draw_count == 1U,
        "semantic coverage-mask scene update failed");
    progpu_native_scene_frame coverage_mask_frame = semantic_frame;
    coverage_mask_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    coverage_mask_frame.scene_id = 100U;
    coverage_mask_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &coverage_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 3U &&
        semantic_metrics.draw_call_count == 2U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.texture_upload_bytes == 64U &&
        semantic_metrics.uniform_upload_bytes >= 24U * sizeof(float),
        "semantic coverage-mask rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_TEXTURE &&
        semantic_layer_metrics.mask_uniform_upload_bytes ==
            24U * sizeof(float),
        "semantic coverage-mask metrics are incorrect");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &coverage_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U,
        "stable semantic coverage-mask replay rebuilt resources");
    std::uint64_t coverage_mask_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &coverage_mask_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic coverage-mask submission token unavailable");
    std::uint8_t coverage_mask_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        coverage_mask_submission,
        1U,
        &coverage_mask_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        coverage_mask_complete != 0U,
        "semantic coverage-mask scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture coverage_mask_external{};
    coverage_mask_external.struct_size = sizeof(coverage_mask_external);
    require(api.present(provider, canvas, &coverage_mask_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        coverage_mask_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (coverage_mask_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic coverage-mask presentation failed");
    verify_semantic_coverage_mask_scene(
        reinterpret_cast<IOSurfaceRef>(
            coverage_mask_external.shared_handle));
    api.release_external(provider, &coverage_mask_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr,
        "semantic brush-mask canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic brush-mask texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic brush-mask target view creation failed");
    auto brush_mask_scene =
        create_semantic_composite_geometry_mask_scene_stream(64U, 48U);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        brush_mask_scene.data(),
        brush_mask_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 3U &&
        scene_metrics.resource_count == 2U &&
        scene_metrics.draw_count == 1U,
        "semantic brush-mask scene update failed");
    progpu_native_scene_frame brush_mask_frame = semantic_frame;
    brush_mask_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    brush_mask_frame.scene_id = 107U;
    brush_mask_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    const auto brush_mask_status = progpu_native_engine_render_scene(
        engine,
        &brush_mask_frame,
        &semantic_metrics);
    require(brush_mask_status == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 3U &&
        semantic_metrics.draw_call_count == 2U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes >= 24U * sizeof(float),
        "semantic GPU-generated brush-mask rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_TEXTURE &&
        semantic_layer_metrics.mask_uniform_upload_bytes >=
            24U * sizeof(float),
        "semantic GPU composite-mask metrics are incorrect");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &brush_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U,
        "stable semantic GPU brush-mask replay rebuilt resources");
    std::uint64_t brush_mask_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &brush_mask_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic brush-mask submission token unavailable");
    std::uint8_t brush_mask_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        brush_mask_submission,
        1U,
        &brush_mask_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        brush_mask_complete != 0U,
        "semantic brush-mask scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture brush_mask_external{};
    brush_mask_external.struct_size = sizeof(brush_mask_external);
    require(api.present(provider, canvas, &brush_mask_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        brush_mask_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (brush_mask_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic brush-mask presentation failed");
    verify_semantic_brush_mask_scene(
        reinterpret_cast<IOSurfaceRef>(
            brush_mask_external.shared_handle),
        "progpu-native-semantic-brush-mask.ppm");
    api.release_external(provider, &brush_mask_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr,
        "semantic picture-mask canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic picture-mask texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic picture-mask target view creation failed");
    auto picture_mask_scene =
        create_semantic_picture_mask_scene_stream(64U, 48U);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        picture_mask_scene.data(),
        picture_mask_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 3U &&
        scene_metrics.resource_count == 2U &&
        scene_metrics.draw_count == 1U,
        "semantic picture-mask scene update failed");
    progpu_native_scene_frame picture_mask_frame = semantic_frame;
    picture_mask_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    picture_mask_frame.scene_id = 108U;
    picture_mask_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &picture_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 3U &&
        semantic_metrics.draw_call_count == 2U &&
        semantic_metrics.submission_count == 2U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes >=
            28U * sizeof(float),
        "semantic retained picture-mask rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_TEXTURE &&
        semantic_layer_metrics.mask_uniform_upload_bytes >=
            28U * sizeof(float),
        "semantic retained picture-mask metrics are incorrect");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &picture_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U,
        "stable semantic retained picture-mask replay rebuilt resources");
    auto* changed_picture_header =
        reinterpret_cast<progpu_native_scene_header*>(picture_mask_scene.data());
    auto* changed_picture_commands =
        reinterpret_cast<progpu_native_scene_command*>(
            picture_mask_scene.data() + changed_picture_header->command_offset);
    auto* changed_picture_layer = reinterpret_cast<progpu_native_scene_layer*>(
        picture_mask_scene.data() + changed_picture_commands[0].payload_offset);
    changed_picture_header->generation = 2U;
    ++changed_picture_layer->composite_revision;
    picture_mask_frame.generation = 2U;
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        picture_mask_scene.data(),
        picture_mask_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "changed-parent picture-mask scene update failed");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &picture_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.texture_upload_bytes == 0U,
        "changed-parent picture-mask replay rerasterized unchanged child "
        "content");
    std::uint64_t picture_mask_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &picture_mask_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic picture-mask submission token unavailable");
    std::uint8_t picture_mask_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        picture_mask_submission,
        1U,
        &picture_mask_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        picture_mask_complete != 0U,
        "semantic picture-mask scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture picture_mask_external{};
    picture_mask_external.struct_size = sizeof(picture_mask_external);
    require(api.present(provider, canvas, &picture_mask_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        picture_mask_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (picture_mask_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic picture-mask presentation failed");
    verify_semantic_picture_mask_scene(
        reinterpret_cast<IOSurfaceRef>(
            picture_mask_external.shared_handle),
        "progpu-native-semantic-picture-mask.ppm");
    api.release_external(provider, &picture_mask_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 640U, 360U);
    require(canvas != nullptr,
        "semantic vector-mask canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic vector-mask texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic vector-mask target view creation failed");
    auto vector_mask_scene = create_native_vector_mask_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        vector_mask_scene.data(),
        vector_mask_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 3U &&
        scene_metrics.resource_count == 4U &&
        scene_metrics.draw_count == 1U,
        "semantic vector-mask scene update failed");
    progpu_native_scene_frame vector_mask_frame = semantic_frame;
    vector_mask_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    vector_mask_frame.scene_id = 794U;
    vector_mask_frame.generation = 1U;
    vector_mask_frame.width = 640U;
    vector_mask_frame.height = 360U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &vector_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 3U &&
        semantic_metrics.draw_call_count == 1U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes >= 24U * sizeof(float),
        "semantic vector-mask rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_TEXTURE &&
        semantic_layer_metrics.mask_uniform_upload_bytes ==
            24U * sizeof(float),
        "semantic vector-mask metrics are incorrect");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &vector_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U,
        "stable semantic vector-mask replay rebuilt resources");
    std::uint64_t vector_mask_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &vector_mask_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic vector-mask submission token unavailable");
    std::uint8_t vector_mask_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        vector_mask_submission,
        1U,
        &vector_mask_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        vector_mask_complete != 0U,
        "semantic vector-mask scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture vector_mask_external{};
    vector_mask_external.struct_size = sizeof(vector_mask_external);
    require(api.present(provider, canvas, &vector_mask_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        vector_mask_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (vector_mask_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic vector-mask presentation failed");
    verify_semantic_vector_mask_scene(
        reinterpret_cast<IOSurfaceRef>(
            vector_mask_external.shared_handle));
    api.release_external(provider, &vector_mask_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr,
        "semantic mask/effect canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "semantic mask/effect canvas texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "semantic mask/effect target view creation failed");

    auto mask_effect_scene =
        create_semantic_masked_effect_layer_scene_stream();
    auto oversized_effect_scene = mask_effect_scene;
    progpu_native_scene_header oversized_header{};
    std::memcpy(
        &oversized_header,
        oversized_effect_scene.data(),
        sizeof(oversized_header));
    oversized_header.scene_id = 97U;
    std::memcpy(
        oversized_effect_scene.data(),
        &oversized_header,
        sizeof(oversized_header));
    progpu_native_scene_resource oversized_effect_resource{};
    std::memcpy(
        &oversized_effect_resource,
        oversized_effect_scene.data() + oversized_header.resource_offset +
            3U * oversized_header.resource_stride,
        sizeof(oversized_effect_resource));
    progpu_native_group_effect oversized_effect{};
    std::memcpy(
        &oversized_effect,
        oversized_effect_scene.data() +
            oversized_effect_resource.auxiliary_offset,
        sizeof(oversized_effect));
    oversized_effect.sigma_x = 50.0F;
    std::memcpy(
        oversized_effect_scene.data() +
            oversized_effect_resource.auxiliary_offset,
        &oversized_effect,
        sizeof(oversized_effect));
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        oversized_effect_scene.data(),
        oversized_effect_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic oversized physical effect update failed");
    std::uint64_t submission_before_oversized_effect{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &submission_before_oversized_effect) ==
            PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic oversized effect preflight token unavailable");
    progpu_native_scene_frame oversized_effect_frame = semantic_frame;
    oversized_effect_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    oversized_effect_frame.scene_id = 97U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &oversized_effect_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        semantic_metrics.submission_count == 0U,
        "semantic oversized physical effect was not rejected before submission");
    std::uint64_t submission_after_oversized_effect{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &submission_after_oversized_effect) ==
            PROGPU_NATIVE_STATUS_SUCCESS &&
        submission_after_oversized_effect ==
            submission_before_oversized_effect,
        "semantic oversized physical effect changed the submission timeline");

    auto root_effect_scene =
        create_semantic_root_effect_layer_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        root_effect_scene.data(),
        root_effect_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 3U &&
        scene_metrics.draw_count == 1U &&
        scene_metrics.maximum_stack_depth == 1U,
        "semantic root effect update failed");
    progpu_native_scene_frame root_effect_frame = semantic_frame;
    root_effect_frame.target_view = reinterpret_cast<std::uintptr_t>(view);
    root_effect_frame.scene_id = 98U;
    root_effect_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &root_effect_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 2U &&
        semantic_metrics.submission_count == 1U,
        "semantic root effect first render failed");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &root_effect_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 1U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U &&
        semantic_metrics.coverage_staging_bytes == 0U,
        "semantic root effect stable cache replay failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.cache_hit == 1U &&
        semantic_layer_metrics.content_pass_count == 0U &&
        semantic_layer_metrics.composite_pass_count == 1U &&
        semantic_layer_metrics.effect_cache_hit == 1U &&
        semantic_layer_metrics.effect_pass_count == 0U,
        "semantic root effect stable metrics are incorrect");

    auto retained_cache_scene =
        create_semantic_retained_cache_scene_stream(
            1U,
            1U,
            0.4F,
            0.7F);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        retained_cache_scene.data(),
        retained_cache_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 4U &&
        scene_metrics.resource_count == 2U &&
        scene_metrics.draw_count == 2U,
        "semantic retained cache update failed");
    progpu_native_scene_frame retained_cache_frame = semantic_frame;
    retained_cache_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    retained_cache_frame.scene_id = 1093U;
    retained_cache_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &retained_cache_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 3U,
        "semantic retained cache first render failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.content_pass_count == 1U &&
        semantic_layer_metrics.composite_pass_count == 1U,
        "semantic retained cache first render metrics are incorrect");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &retained_cache_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 2U,
        "semantic retained cache stable replay failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.content_pass_count == 0U &&
        semantic_layer_metrics.composite_pass_count == 1U,
        "semantic retained cache stable replay redrew content");

    retained_cache_scene = create_semantic_retained_cache_scene_stream(
        2U,
        1U,
        0.9F,
        0.7F);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        retained_cache_scene.data(),
        retained_cache_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic retained cache sibling update failed");
    retained_cache_frame.generation = 2U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &retained_cache_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 2U,
        "semantic retained cache sibling replay failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.content_pass_count == 0U,
        "unrelated sibling invalidated semantic retained cache content");

    retained_cache_scene = create_semantic_retained_cache_scene_stream(
        3U,
        2U,
        0.9F,
        0.9F);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        retained_cache_scene.data(),
        retained_cache_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic retained cache content update failed");
    retained_cache_frame.generation = 3U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &retained_cache_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 3U,
        "semantic retained cache content replay failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.content_pass_count == 1U,
        "changed semantic retained cache content was not redrawn");

    auto local_cache_scene =
        create_semantic_local_retained_cache_scene_stream(
            1U, 1U, 20.0F, 1.0F);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        local_cache_scene.data(),
        local_cache_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 5U &&
        scene_metrics.resource_count == 3U &&
        scene_metrics.draw_count == 1U,
        "semantic local retained cache update failed");
    progpu_native_scene_frame local_cache_frame = semantic_frame;
    local_cache_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    local_cache_frame.scene_id = 1094U;
    local_cache_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &local_cache_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 2U,
        "semantic local retained cache first render failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.texture_width == 24U &&
        semantic_layer_metrics.texture_height == 18U &&
        semantic_layer_metrics.content_pass_count == 1U &&
        semantic_layer_metrics.composite_pass_count == 1U,
        "semantic local retained cache first metrics are incorrect");

    local_cache_scene = create_semantic_local_retained_cache_scene_stream(
        2U, 1U, 32.0F, 1.0F);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        local_cache_scene.data(),
        local_cache_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic local retained cache composite update failed");
    local_cache_frame.generation = 2U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &local_cache_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 1U,
        "semantic local retained cache composite replay failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.content_pass_count == 0U &&
        semantic_layer_metrics.composite_pass_count == 1U,
        "semantic local retained cache outer placement redrew content");

    local_cache_scene = create_semantic_local_retained_cache_scene_stream(
        3U, 2U, 32.0F, 0.5F);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        local_cache_scene.data(),
        local_cache_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic local retained cache raster-scale update failed");
    local_cache_frame.generation = 3U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &local_cache_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 2U,
        "semantic local retained cache raster-scale replay failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.texture_width == 12U &&
        semantic_layer_metrics.texture_height == 9U &&
        semantic_layer_metrics.content_pass_count == 1U,
        "semantic local retained cache raster-scale metrics are incorrect");

    local_cache_scene = create_semantic_local_retained_cache_scene_stream(
        4U, 2U, 32.0F, 0.5F, true);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        local_cache_scene.data(),
        local_cache_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic local retained cache composite-clip update failed");
    local_cache_frame.generation = 4U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &local_cache_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 1U,
        "semantic local retained cache clipped composite replay failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.content_pass_count == 0U &&
        semantic_layer_metrics.composite_pass_count == 1U,
        "semantic local retained cache composite clip redrew content");

    local_cache_scene = create_semantic_local_retained_cache_scene_stream(
        5U, 2U, 32.0F, 0.5F, true, true);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        local_cache_scene.data(),
        local_cache_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic local retained cache nearest update failed");
    local_cache_frame.generation = 5U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &local_cache_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 1U,
        "semantic local retained cache nearest replay failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.content_pass_count == 0U &&
        semantic_layer_metrics.composite_pass_count == 1U,
        "semantic local retained cache nearest sampling redrew content");

    local_cache_scene = create_semantic_local_retained_cache_scene_stream(
        6U, 2U, 32.0F, 0.5F, true, false, true);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        local_cache_scene.data(),
        local_cache_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic local retained cache Fant update failed");
    local_cache_frame.generation = 6U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &local_cache_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 1U,
        "semantic local retained cache Fant replay failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.content_pass_count == 0U &&
        semantic_layer_metrics.composite_pass_count == 1U,
        "semantic local retained cache Fant sampling redrew content");

    auto local_cache_mask_scene =
        create_semantic_local_retained_cache_brush_mask_scene_stream(
            1U, 1U, 1.0F);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        local_cache_mask_scene.data(),
        local_cache_mask_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic local retained cache brush-mask update failed");
    progpu_native_scene_frame local_cache_mask_frame = semantic_frame;
    local_cache_mask_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    local_cache_mask_frame.scene_id = 1095U;
    local_cache_mask_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &local_cache_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic local retained cache brush-mask first render failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_TEXTURE &&
        semantic_layer_metrics.content_pass_count == 1U &&
        semantic_layer_metrics.composite_pass_count == 1U,
        "semantic local retained cache brush-mask metrics are incorrect");

    local_cache_mask_scene =
        create_semantic_local_retained_cache_brush_mask_scene_stream(
            2U, 1U, 0.5F);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        local_cache_mask_scene.data(),
        local_cache_mask_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic local retained cache brush-mask opacity update failed");
    local_cache_mask_frame.generation = 2U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &local_cache_mask_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic local retained cache brush-mask opacity replay failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_TEXTURE &&
        semantic_layer_metrics.content_pass_count == 0U &&
        semantic_layer_metrics.composite_pass_count == 1U,
        "semantic local retained cache brush-mask update redrew content");

    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        mask_effect_scene.data(),
        mask_effect_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 6U &&
        scene_metrics.resource_count == 4U &&
        scene_metrics.draw_count == 2U &&
        scene_metrics.maximum_stack_depth == 2U,
        "semantic mask/effect update failed");
    progpu_native_scene_frame mask_effect_frame = semantic_frame;
    mask_effect_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    mask_effect_frame.scene_id = 96U;
    mask_effect_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &mask_effect_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 6U &&
        semantic_metrics.draw_call_count == 4U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.uniform_upload_bytes >= 1280U,
        "semantic mask/effect rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.texture_width == 48U &&
        semantic_layer_metrics.texture_height == 40U &&
        semantic_layer_metrics.content_pass_count == 2U &&
        semantic_layer_metrics.composite_pass_count == 2U &&
        semantic_layer_metrics.cache_hit == 0U &&
        semantic_layer_metrics.texture_bytes == 10752U &&
        semantic_layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_ROUNDED_RECTANGLE &&
        semantic_layer_metrics.effect_kind ==
            PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW &&
        semantic_layer_metrics.effect_revision == 91U &&
        semantic_layer_metrics.effect_chain_revision == 91U &&
        semantic_layer_metrics.effect_count == 2U &&
        semantic_layer_metrics.effect_pass_count == 5U &&
        semantic_layer_metrics.effect_texture_bytes == 9216U &&
        semantic_layer_metrics.effect_uniform_upload_bytes == 1280U,
        "semantic mask/effect metrics are incorrect");
    const std::uint32_t mask_effect_allocation_count =
        semantic_layer_metrics.effect_allocation_count;
    const std::uint32_t mask_effect_texture_generation =
        semantic_layer_metrics.effect_texture_generation;
    const std::uint32_t mask_effect_bind_group_generation =
        semantic_layer_metrics.mask_bind_group_generation;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    const auto stable_mask_effect_status = progpu_native_engine_render_scene(
        engine,
        &mask_effect_frame,
        &semantic_metrics);
    if (stable_mask_effect_status != PROGPU_NATIVE_STATUS_SUCCESS ||
        semantic_metrics.draw_call_count != 3U ||
        semantic_metrics.submission_count != 1U ||
        semantic_metrics.vertex_upload_bytes != 0U ||
        semantic_metrics.index_upload_bytes != 0U ||
        semantic_metrics.texture_upload_bytes != 0U ||
        semantic_metrics.uniform_upload_bytes != 0U ||
        semantic_metrics.coverage_staging_bytes != 0U) {
        std::fprintf(
            stderr,
            "stable mask/effect status=%u draws=%u submissions=%llu "
            "vertex=%llu index=%llu texture=%llu uniform=%llu coverage=%llu\n",
            static_cast<unsigned>(stable_mask_effect_status),
            semantic_metrics.draw_call_count,
            static_cast<unsigned long long>(semantic_metrics.submission_count),
            static_cast<unsigned long long>(semantic_metrics.vertex_upload_bytes),
            static_cast<unsigned long long>(semantic_metrics.index_upload_bytes),
            static_cast<unsigned long long>(semantic_metrics.texture_upload_bytes),
            static_cast<unsigned long long>(semantic_metrics.uniform_upload_bytes),
            static_cast<unsigned long long>(semantic_metrics.coverage_staging_bytes));
    }
    require(stable_mask_effect_status == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.draw_call_count == 3U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U &&
        semantic_metrics.coverage_staging_bytes == 0U,
        "stable semantic mask/effect replay rebuilt retained resources");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.cache_hit == 1U &&
        semantic_layer_metrics.content_pass_count == 1U &&
        semantic_layer_metrics.composite_pass_count == 2U &&
        semantic_layer_metrics.effect_cache_hit == 1U &&
        semantic_layer_metrics.effect_pass_count == 0U &&
        semantic_layer_metrics.effect_allocation_count ==
            mask_effect_allocation_count &&
        semantic_layer_metrics.effect_texture_generation ==
            mask_effect_texture_generation &&
        semantic_layer_metrics.mask_bind_group_generation ==
            mask_effect_bind_group_generation &&
        semantic_layer_metrics.mask_uniform_upload_bytes == 0U &&
        semantic_layer_metrics.effect_uniform_upload_bytes == 0U &&
        semantic_layer_metrics.uniform_upload_bytes == 0U,
        "stable semantic mask/effect output was not retained");
    std::uint64_t mask_effect_submission{};
    require(progpu_native_engine_get_last_submission(
        engine,
        &mask_effect_submission) == PROGPU_NATIVE_STATUS_SUCCESS,
        "semantic mask/effect submission token unavailable");
    std::uint8_t mask_effect_complete{};
    require(progpu_native_engine_poll_submission(
        engine,
        mask_effect_submission,
        1U,
        &mask_effect_complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        mask_effect_complete != 0U,
        "semantic mask/effect scene did not reach GPU completion");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture mask_effect_external{};
    mask_effect_external.struct_size = sizeof(mask_effect_external);
    require(api.present(provider, canvas, &mask_effect_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        mask_effect_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (mask_effect_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "semantic mask/effect presentation failed");
    verify_semantic_masked_effect_layer_scene(
        reinterpret_cast<IOSurfaceRef>(
            mask_effect_external.shared_handle),
        "progpu-native-semantic-mask-effects.ppm");
    api.release_external(provider, &mask_effect_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 128U, 96U);
    require(canvas != nullptr,
        "DPI-2 semantic layer canvas creation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "DPI-2 semantic layer canvas texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr,
        "DPI-2 semantic layer target view creation failed");

    auto dpi2_opacity_layer_scene =
        create_semantic_opacity_layer_scene_stream(2U, 2.0F);
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        dpi2_opacity_layer_scene.data(),
        dpi2_opacity_layer_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.command_count == 13U &&
        scene_metrics.draw_count == 5U &&
        scene_metrics.maximum_stack_depth == 2U,
        "DPI-2 bounded semantic layer update failed");
    progpu_native_scene_frame dpi2_layer_frame = opacity_layer_frame;
    dpi2_layer_frame.width = 128U;
    dpi2_layer_frame.height = 96U;
    dpi2_layer_frame.dpi_scale = 2.0F;
    dpi2_layer_frame.target_view =
        reinterpret_cast<std::uintptr_t>(view);
    dpi2_layer_frame.generation = 2U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &dpi2_layer_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 13U &&
        semantic_metrics.draw_call_count == 8U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes != 0U &&
        semantic_metrics.uniform_upload_bytes != 0U,
        "DPI-2 bounded semantic layer rendering failed");
    semantic_layer_metrics = {};
    semantic_layer_metrics.struct_size = sizeof(semantic_layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine,
        &semantic_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_layer_metrics.texture_width == 56U &&
        semantic_layer_metrics.texture_height == 32U &&
        semantic_layer_metrics.texture_bytes == 11264U &&
        semantic_layer_metrics.content_pass_count == 3U &&
        semantic_layer_metrics.composite_pass_count == 3U &&
        semantic_layer_metrics.cache_hit == 0U,
        "DPI-2 bounded semantic layer metrics are incorrect");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &dpi2_layer_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 13U &&
        semantic_metrics.draw_call_count == 8U &&
        semantic_metrics.submission_count == 1U &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.uniform_upload_bytes == 0U &&
        semantic_metrics.coverage_staging_bytes == 0U,
        "stable DPI-2 bounded semantic layer replay rebuilt resources");
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture dpi2_layer_external{};
    dpi2_layer_external.struct_size = sizeof(dpi2_layer_external);
    require(api.present(provider, canvas, &dpi2_layer_external) ==
            WEBSCENE_GPU_STATUS_SUCCESS &&
        dpi2_layer_external.handle_kind ==
            WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (dpi2_layer_external.flags &
            WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "DPI-2 bounded semantic layer presentation failed");
    verify_semantic_layer_scene(
        reinterpret_cast<IOSurfaceRef>(
            dpi2_layer_external.shared_handle),
        "progpu-native-semantic-layers-2x.ppm",
        2U);
    api.release_external(provider, &dpi2_layer_external);
    api.destroy_canvas(provider, canvas);

    canvas = api.create_canvas(
        provider, &canvas_configuration, 64U, 48U);
    require(canvas != nullptr, "baseline canvas recreation failed");
    texture_handle = 0U;
    require(api.acquire(provider, canvas, &texture_handle) ==
            WEBSCENE_GPU_STATUS_SUCCESS && texture_handle != 0U,
        "baseline canvas texture acquisition failed");
    texture = reinterpret_cast<WGPUTexture>(texture_handle);
    view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        texture, &view_descriptor);
    require(view != nullptr, "baseline target view creation failed");

    WGPUTextureDescriptor mask_texture_descriptor =
        WGPU_TEXTURE_DESCRIPTOR_INIT;
    mask_texture_descriptor.label = {
        "ProGPU common mask provider test",
        WGPU_STRLEN};
    mask_texture_descriptor.usage = WGPUTextureUsage_TextureBinding |
        WGPUTextureUsage_CopyDst;
    mask_texture_descriptor.dimension = WGPUTextureDimension_2D;
    mask_texture_descriptor.size = {1U, 1U, 1U};
    mask_texture_descriptor.format = WGPUTextureFormat_R8Unorm;
    mask_texture_descriptor.mipLevelCount = 1U;
    mask_texture_descriptor.sampleCount = 1U;
    WGPUTexture mask_texture = resolve<WGPUProcDeviceCreateTexture>(
        api, provider, "wgpuDeviceCreateTexture")(
        device, &mask_texture_descriptor);
    require(mask_texture != nullptr, "mask texture creation failed");
    WGPUTextureView mask_view = resolve<WGPUProcTextureCreateView>(
        api, provider, "wgpuTextureCreateView")(
        mask_texture, &view_descriptor);
    require(mask_view != nullptr, "mask view creation failed");
    const std::uint8_t opaque_mask = 255U;
    WGPUTexelCopyTextureInfo mask_destination =
        WGPU_TEXEL_COPY_TEXTURE_INFO_INIT;
    mask_destination.texture = mask_texture;
    mask_destination.aspect = WGPUTextureAspect_All;
    WGPUTexelCopyBufferLayout mask_layout =
        WGPU_TEXEL_COPY_BUFFER_LAYOUT_INIT;
    mask_layout.bytesPerRow = 1U;
    mask_layout.rowsPerImage = 1U;
    const WGPUExtent3D mask_extent{1U, 1U, 1U};
    resolve<WGPUProcQueueWriteTexture>(
        api, provider, "wgpuQueueWriteTexture")(
        queue,
        &mask_destination,
        &opaque_mask,
        sizeof(opaque_mask),
        &mask_layout,
        &mask_extent);

    const progpu_native_rect rectangles[]{
        {4.0F, 4.0F, 32.0F, 24.0F,
            {0.92F, 0.18F, 0.08F, 1.0F}},
        {4.0F, 4.0F, 32.0F, 24.0F,
            {0.92F, 0.18F, 0.08F, 1.0F}}
    };
    progpu_native_draw_state draw_state{};
    draw_state.struct_size = sizeof(draw_state);
    draw_state.flags = PROGPU_NATIVE_DRAW_STATE_CLIP_RECT;
    draw_state.opacity = 0.5F;
    draw_state.clip_rect = {10.25F, 8.25F, 10.5F, 10.5F};
    draw_state.group_opacity = 1.0F;
    draw_state.group_blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    progpu_native_frame frame{
        sizeof(progpu_native_frame),
        64U,
        48U,
        1.5F,
        reinterpret_cast<std::uintptr_t>(view),
        {0.05F, 0.10F, 0.22F, 1.0F},
        rectangles,
        1U,
        &draw_state
    };
    progpu_native_frame_metrics metrics{};
    metrics.struct_size = sizeof(metrics);
    draw_state.flags = 1U << 31U;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "unknown draw-state feature did not fail closed");
    draw_state.flags = PROGPU_NATIVE_DRAW_STATE_CLIP_RECT;
    draw_state.struct_size = offsetof(
        progpu_native_draw_state,
        group_opacity);
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 1U,
        "legacy ABI-v3 draw-state prefix failed");
    draw_state.struct_size = offsetof(
        progpu_native_draw_state,
        group_mask);
    draw_state.group_opacity = 0.75F;
    draw_state.group_revision = 3U;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "40-byte ABI-v3 group draw-state prefix failed");
    draw_state.struct_size = offsetof(
        progpu_native_draw_state,
        group_effect);
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "48-byte ABI-v3 mask draw-state prefix failed");
    draw_state.struct_size = sizeof(draw_state);
    draw_state.group_revision = 0U;
    draw_state.group_opacity = 1.1F;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "out-of-range group opacity did not fail closed");
    draw_state.group_opacity = 1.0F;
    draw_state.group_blend_mode = PROGPU_NATIVE_BLEND_MODULATE + 1U;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "unknown group blend mode did not fail closed");
    draw_state.group_blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    draw_state.clip_rect = {10.0F, 8.0F, 0.0F, 10.0F};
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U,
        "empty draw-state clip did not skip the draw");
    draw_state.clip_rect = {10.25F, 8.25F, 10.5F, 10.5F};
    frame.struct_size = offsetof(progpu_native_frame, draw_state);
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 1U,
        "legacy ABI v3 frame prefix failed");
    frame.struct_size = sizeof(frame);
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 1U,
        "ProGPU clipped-opacity render failed");
    draw_state.opacity = 1.0F;
    draw_state.group_opacity = 0.25F;
    draw_state.group_revision = 7U;
    frame.rect_count = 2U;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 1U,
        "ProGPU group-opacity content render failed");
    progpu_native_layer_metrics layer_metrics{};
    layer_metrics.struct_size = sizeof(layer_metrics);
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 1U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 0U &&
        layer_metrics.allocation_count == 2U,
        "group layer content metrics are invalid");
    progpu_native_layer_metrics legacy_layer_metrics{};
    legacy_layer_metrics.struct_size = 56U;
    require(progpu_native_engine_get_layer_metrics(
        engine, &legacy_layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        legacy_layer_metrics.struct_size ==
            sizeof(progpu_native_layer_metrics) &&
        legacy_layer_metrics.content_pass_count == 1U,
        "legacy layer-metrics prefix failed");
    draw_state.group_opacity = 0.5F;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U &&
        metrics.vertex_upload_bytes == 0U,
        "retained group replay did not skip family compilation and upload");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 1U &&
        layer_metrics.allocation_count == 2U &&
        layer_metrics.vertex_upload_bytes == 224U,
        "retained group replay metrics are invalid");

    progpu_native_group_mask group_mask{};
    group_mask.struct_size = sizeof(group_mask);
    group_mask.kind = 0xFFFFFFFFU;
    draw_state.group_mask = &group_mask;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "unknown group-mask kind did not fail closed");
    group_mask = {};
    group_mask.struct_size = sizeof(group_mask);
    group_mask.kind = PROGPU_NATIVE_GROUP_MASK_TEXTURE;
    group_mask.external_view = frame.target_view;
    group_mask.width = 1U;
    group_mask.height = 1U;
    group_mask.texture_format = PROGPU_NATIVE_MASK_TEXTURE_R8_UNORM;
    group_mask.revision = 1U;
    group_mask.destination_rect = {10.0F, 8.0F, 11.0F, 11.0F};
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "target/group-mask alias did not fail closed");
    group_mask = {};
    group_mask.struct_size = sizeof(group_mask);
    group_mask.kind = PROGPU_NATIVE_GROUP_MASK_TEXTURE;
    group_mask.external_view = reinterpret_cast<std::uintptr_t>(mask_view);
    group_mask.width = 1U;
    group_mask.height = 1U;
    group_mask.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    group_mask.texture_format = PROGPU_NATIVE_MASK_TEXTURE_R8_UNORM;
    group_mask.revision = 1U;
    group_mask.destination_rect = {10.0F, 8.0F, 11.0F, 11.0F};
    draw_state.group_mask = &group_mask;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U,
        "retained texture group-mask replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 1U &&
        layer_metrics.uniform_upload_bytes == 96U &&
        layer_metrics.mask_kind == PROGPU_NATIVE_GROUP_MASK_TEXTURE &&
        layer_metrics.mask_revision == 1U &&
        layer_metrics.mask_bind_group_cache_hit == 0U &&
        layer_metrics.mask_uniform_upload_bytes == 96U,
        "texture group-mask metrics are invalid");

    group_mask = {};
    group_mask.struct_size = sizeof(group_mask);
    group_mask.kind = PROGPU_NATIVE_GROUP_MASK_ROUNDED_RECTANGLE;
    group_mask.bounds = {10.0F, 8.0F, 11.0F, 11.0F};
    group_mask.transform = {1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};
    group_mask.corner_radii_x[0] = 2.0F;
    group_mask.corner_radii_x[1] = 2.0F;
    group_mask.corner_radii_x[2] = 2.0F;
    group_mask.corner_radii_x[3] = 2.0F;
    group_mask.corner_radii_y[0] = 2.0F;
    group_mask.corner_radii_y[1] = 2.0F;
    group_mask.corner_radii_y[2] = 2.0F;
    group_mask.corner_radii_y[3] = 2.0F;
    group_mask.opacity = 1.0F;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U,
        "retained analytic group-mask replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 1U &&
        layer_metrics.uniform_upload_bytes == 96U &&
        layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_ROUNDED_RECTANGLE &&
        layer_metrics.mask_bind_group_cache_hit == 1U &&
        layer_metrics.mask_uniform_upload_bytes == 96U,
        "analytic group-mask metrics are invalid");
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U,
        "unchanged analytic group-mask replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 1U &&
        layer_metrics.mask_bind_group_cache_hit == 1U &&
        layer_metrics.mask_uniform_upload_bytes == 0U &&
        layer_metrics.uniform_upload_bytes == 0U,
        "unchanged analytic group-mask replay uploaded state");

    progpu_native_group_mask legacy_group_mask = group_mask;
    legacy_group_mask.struct_size = 144U;
    draw_state.group_mask = &legacy_group_mask;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "legacy common-mask descriptor prefix failed");

    const progpu_native_path_segment clip_segments[]{
        {{0.0F, 0.0F}, {20.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        {{20.0F, 0.0F}, {20.0F, 20.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        {{20.0F, 20.0F}, {0.0F, 20.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        {{0.0F, 20.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}
    };
    const progpu_native_clip_path clip_paths[]{
        {0U, 4U, 0U, 0U, 0.0F, 0.0F, 20.0F, 20.0F,
            {1.0F, 0.15F, -0.1F, 1.0F, 10.0F, 8.0F},
            PROGPU_NATIVE_FILL_RULE_NON_ZERO, 8U,
            PROGPU_NATIVE_CLIP_INTERSECT, 0U},
        {0U, 4U, 0U, 0U, 0.0F, 0.0F, 20.0F, 20.0F,
            {0.4F, -0.1F, 0.15F, 0.35F, 16.0F, 12.0F},
            PROGPU_NATIVE_FILL_RULE_EVEN_ODD, 8U,
            PROGPU_NATIVE_CLIP_DIFFERENCE, 0U}
    };
    const progpu_native_clip_chain clip_chain{
        sizeof(progpu_native_clip_chain),
        0U,
        clip_paths,
        2U,
        clip_segments,
        4U,
        nullptr,
        0U
    };
    group_mask = {};
    group_mask.struct_size = sizeof(group_mask);
    group_mask.kind = PROGPU_NATIVE_GROUP_MASK_VECTOR_CLIP_CHAIN;
    group_mask.revision = 1U;
    group_mask.clip_chain = &clip_chain;
    draw_state.group_mask = &group_mask;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "retained vector clip-chain render failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 1U &&
        layer_metrics.mask_kind ==
            PROGPU_NATIVE_GROUP_MASK_VECTOR_CLIP_CHAIN &&
        layer_metrics.clip_path_count == 2U &&
        layer_metrics.clip_rasterized_path_count > 0U &&
        layer_metrics.clip_pass_count == 5U &&
        layer_metrics.clip_cache_hit == 0U &&
        layer_metrics.clip_path_upload_bytes > 0U &&
        layer_metrics.clip_coverage_staging_bytes > 0U,
        "changed vector clip-chain metrics are invalid");
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "unchanged vector clip-chain replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 1U &&
        layer_metrics.clip_path_count == 2U &&
        layer_metrics.clip_rasterized_path_count == 0U &&
        layer_metrics.clip_pass_count == 0U &&
        layer_metrics.clip_cache_hit == 1U &&
        layer_metrics.clip_path_upload_bytes == 0U &&
        layer_metrics.clip_coverage_staging_bytes == 0U,
        "unchanged vector clip-chain replay rebuilt coverage");

    progpu_native_group_effect group_effect{};
    group_effect.struct_size = sizeof(group_effect);
    group_effect.kind = 0xFFFFFFFFU;
    draw_state.group_effect = &group_effect;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "unknown group-effect kind did not fail closed");
    group_effect = {};
    group_effect.struct_size = sizeof(group_effect);
    group_effect.kind = PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR;
    group_effect.revision = 1U;
    group_effect.sigma_x = 32.0F;
    group_effect.sigma_y = 2.0F;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "out-of-range physical Gaussian sigma did not fail closed");
    group_effect.sigma_x = 2.0F;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U,
        "retained Gaussian group-effect replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 1U &&
        layer_metrics.effect_kind ==
            PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR &&
        layer_metrics.effect_revision == 1U &&
        layer_metrics.effect_pass_count == 2U &&
        layer_metrics.effect_cache_hit == 0U &&
        layer_metrics.effect_uniform_upload_bytes == 32U &&
        layer_metrics.effect_texture_bytes == 64U * 48U * 8U,
        "changed Gaussian group-effect metrics are invalid");
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U,
        "unchanged Gaussian group-effect replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 1U &&
        layer_metrics.effect_pass_count == 0U &&
        layer_metrics.effect_cache_hit == 1U &&
        layer_metrics.effect_uniform_upload_bytes == 0U &&
        layer_metrics.effect_texture_bytes == 64U * 48U * 8U,
        "unchanged Gaussian group-effect replay dispatched work");
    group_effect.revision = 2U;
    group_effect.sigma_x = 3.0F;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U,
        "changed Gaussian group-effect replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.effect_pass_count == 2U &&
        layer_metrics.effect_cache_hit == 0U &&
        layer_metrics.effect_uniform_upload_bytes == 16U,
        "changed Gaussian group-effect replay did not reuse content");
    group_effect.kind = PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW;
    group_effect.revision = 3U;
    group_effect.sigma_x = 2.0F;
    group_effect.sigma_y = 1.25F;
    group_effect.offset_x = 3.5F;
    group_effect.offset_y = -1.25F;
    group_effect.color_r = 0.1F;
    group_effect.color_g = 0.2F;
    group_effect.color_b = 0.3F;
    group_effect.color_a = 1.5F;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "out-of-range drop-shadow color did not fail closed");
    group_effect.color_a = 0.75F;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U,
        "retained drop-shadow group-effect replay failed");
    const auto drop_shadow_metrics_status =
        progpu_native_engine_get_layer_metrics(engine, &layer_metrics);
    const bool drop_shadow_metrics_valid =
        drop_shadow_metrics_status == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 1U &&
        layer_metrics.effect_kind ==
            PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW &&
        layer_metrics.effect_revision == 3U &&
        layer_metrics.effect_pass_count == 3U &&
        layer_metrics.effect_cache_hit == 0U &&
        layer_metrics.effect_uniform_upload_bytes == 64U &&
        layer_metrics.effect_texture_bytes == 64U * 48U * 8U;
    if (!drop_shadow_metrics_valid) {
        std::fprintf(
            stderr,
            "drop-shadow metrics status=%u content=%u composite=%u "
            "cache=%u kind=%u revision=%llu passes=%u effect-cache=%u "
            "uniform-bytes=%llu texture-bytes=%llu\n",
            static_cast<unsigned>(drop_shadow_metrics_status),
            layer_metrics.content_pass_count,
            layer_metrics.composite_pass_count,
            layer_metrics.cache_hit,
            layer_metrics.effect_kind,
            static_cast<unsigned long long>(layer_metrics.effect_revision),
            layer_metrics.effect_pass_count,
            layer_metrics.effect_cache_hit,
            static_cast<unsigned long long>(
                layer_metrics.effect_uniform_upload_bytes),
            static_cast<unsigned long long>(
                layer_metrics.effect_texture_bytes));
    }
    require(drop_shadow_metrics_valid,
        "changed drop-shadow group-effect metrics are invalid");
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U,
        "unchanged drop-shadow group-effect replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.effect_pass_count == 0U &&
        layer_metrics.effect_cache_hit == 1U &&
        layer_metrics.effect_uniform_upload_bytes == 0U,
        "unchanged drop-shadow group-effect replay dispatched work");
    group_effect.kind = PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "same-revision group-effect kind transition failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.effect_kind ==
            PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR &&
        layer_metrics.effect_pass_count == 2U &&
        layer_metrics.effect_cache_hit == 0U,
        "same-revision group-effect kind transition reused stale output");
    draw_state.group_effect = nullptr;

    std::array<progpu_native_group_effect, 2U> effect_nodes{};
    effect_nodes[0].struct_size = sizeof(progpu_native_group_effect);
    effect_nodes[0].kind = PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR;
    effect_nodes[0].revision = 4U;
    effect_nodes[0].sigma_x = 1.5F;
    effect_nodes[0].sigma_y = 1.5F;
    effect_nodes[1].struct_size = sizeof(progpu_native_group_effect);
    effect_nodes[1].kind = PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW;
    effect_nodes[1].revision = 5U;
    effect_nodes[1].sigma_x = 2.0F;
    effect_nodes[1].sigma_y = 2.0F;
    effect_nodes[1].offset_x = 2.5F;
    effect_nodes[1].offset_y = 1.25F;
    effect_nodes[1].color_r = 0.2F;
    effect_nodes[1].color_g = 0.1F;
    effect_nodes[1].color_b = 0.4F;
    effect_nodes[1].color_a = 0.6F;
    progpu_native_group_effect_chain effect_chain{};
    effect_chain.struct_size = sizeof(effect_chain);
    effect_chain.revision = 9U;
    effect_chain.effects = effect_nodes.data();
    draw_state.group_effect_chain = &effect_chain;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "empty group-effect chain did not fail closed");
    effect_chain.effect_count = effect_nodes.size();
    effect_chain.reserved = 1U;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "reserved group-effect chain state did not fail closed");
    effect_chain.reserved = 0U;
    draw_state.group_effect = &group_effect;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
        "simultaneous single and chained effects did not fail closed");
    draw_state.group_effect = nullptr;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS && metrics.draw_call_count == 0U,
        "bounded retained group-effect chain replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.composite_pass_count == 1U &&
        layer_metrics.cache_hit == 1U &&
        layer_metrics.effect_kind ==
            PROGPU_NATIVE_GROUP_EFFECT_DROP_SHADOW &&
        layer_metrics.effect_revision == 9U &&
        layer_metrics.effect_count == 2U &&
        layer_metrics.effect_chain_revision == 9U &&
        layer_metrics.effect_pass_count == 5U &&
        layer_metrics.effect_cache_hit == 0U &&
        layer_metrics.effect_uniform_upload_bytes == 96U &&
        layer_metrics.effect_texture_bytes == 64U * 48U * 12U &&
        layer_metrics.effect_texture_generation != 0U &&
        layer_metrics.effect_allocation_count != 0U,
        "changed group-effect chain metrics are invalid");
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "unchanged group-effect chain replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.effect_count == 2U &&
        layer_metrics.effect_pass_count == 0U &&
        layer_metrics.effect_cache_hit == 1U &&
        layer_metrics.effect_uniform_upload_bytes == 0U,
        "unchanged group-effect chain dispatched work");
    effect_chain.revision = 10U;
    effect_nodes[1].revision = 6U;
    effect_nodes[1].offset_x = 4.0F;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "changed group-effect chain replay failed");
    require(progpu_native_engine_get_layer_metrics(
        engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        layer_metrics.content_pass_count == 0U &&
        layer_metrics.effect_pass_count == 5U &&
        layer_metrics.effect_cache_hit == 0U &&
        layer_metrics.effect_uniform_upload_bytes == 32U,
        "changed group-effect chain did not reuse content and uniforms");
    draw_state.group_effect_chain = nullptr;
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "post-effect retained group replay failed");
    draw_state.group_mask = nullptr;
    draw_state.flags = 0U;
    draw_state.clip_rect = {};
    for (std::uint32_t blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
         blend_mode <= PROGPU_NATIVE_BLEND_MODULATE;
         ++blend_mode) {
        draw_state.group_blend_mode = blend_mode;
        require(progpu_native_engine_render(engine, &frame, &metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS,
            "group blend-mode replay failed");
        require(progpu_native_engine_get_layer_metrics(
            engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
            layer_metrics.content_pass_count == 0U &&
            layer_metrics.composite_pass_count == 1U &&
            layer_metrics.cache_hit == 1U &&
            layer_metrics.blend_mode == blend_mode &&
            layer_metrics.blend_source_pass_count <= 1U,
            "group blend-mode metrics are invalid");
        require(progpu_native_engine_render(engine, &frame, &metrics) ==
            PROGPU_NATIVE_STATUS_SUCCESS,
            "stable group blend-mode replay failed");
        require(progpu_native_engine_get_layer_metrics(
            engine, &layer_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
            layer_metrics.content_pass_count == 0U &&
            layer_metrics.composite_pass_count == 1U &&
            layer_metrics.cache_hit == 1U &&
            layer_metrics.blend_mode == blend_mode &&
            layer_metrics.blend_source_pass_count == 0U &&
            layer_metrics.blend_pipeline_cache_hit == 1U,
            "stable group blend-mode replay rebuilt retained state");
        if (blend_mode == PROGPU_NATIVE_BLEND_MULTIPLY) {
            require(
                layer_metrics.blend_source_texture_generation != 0U &&
                layer_metrics.blend_source_allocation_count != 0U &&
                layer_metrics.blend_source_texture_bytes == 64U * 48U * 4U,
                "advanced group blend did not expose bounded scratch metrics");
        }
    }
    draw_state.group_blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    draw_state.group_mask = &group_mask;
    draw_state.flags = PROGPU_NATIVE_DRAW_STATE_CLIP_RECT;
    draw_state.clip_rect = {10.25F, 8.25F, 10.5F, 10.5F};
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "post-blend baseline replay failed");
    verify_direct_image_sampler_contract(engine, view);
    const auto native_3d_scene = create_native_3d_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        native_3d_scene.data(),
        native_3d_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "native retained 3D scene update failed");
    progpu_native_scene_frame native_3d_frame{};
    native_3d_frame.struct_size = sizeof(native_3d_frame);
    native_3d_frame.width = 64U;
    native_3d_frame.height = 48U;
    native_3d_frame.dpi_scale = 1.0F;
    native_3d_frame.target_view = reinterpret_cast<std::uintptr_t>(view);
    native_3d_frame.clear_color = {0.01F, 0.02F, 0.04F, 1.0F};
    native_3d_frame.scene_id = 793U;
    native_3d_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &native_3d_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 2U &&
        semantic_metrics.draw_call_count == 2U &&
        semantic_metrics.vertex_upload_bytes != 0U,
        "native retained 3D GPU execution failed");
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &native_3d_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 2U &&
        semantic_metrics.draw_call_count == 2U &&
        semantic_metrics.vertex_upload_bytes == 0U,
        "native retained 3D stable replay reuploaded its edge page");

    const auto reused_glyph_scene = create_reused_glyph_resource_scene_stream();
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        reused_glyph_scene.data(),
        reused_glyph_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        scene_metrics.draw_count == 3U &&
        scene_metrics.resource_count == 1U,
        "reused-glyph scene update failed");
    auto reused_glyph_frame = native_3d_frame;
    reused_glyph_frame.scene_id = 798U;
    reused_glyph_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
        engine,
        &reused_glyph_frame,
        &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 3U &&
        semantic_metrics.draw_call_count != 0U &&
        semantic_metrics.draw_call_count <= 3U &&
        semantic_metrics.vertex_upload_bytes != 0U &&
        semantic_metrics.coverage_staging_bytes != 0U,
        "reused-glyph scene initial rendering failed");
    const std::uint64_t reused_glyph_payload_hash =
        semantic_metrics.payload_hash;
    const std::uint32_t reused_glyph_draw_calls =
        semantic_metrics.draw_call_count;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
            engine,
            &reused_glyph_frame,
            &semantic_metrics) == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic_metrics.command_count == 3U &&
        semantic_metrics.draw_call_count == reused_glyph_draw_calls &&
        semantic_metrics.vertex_upload_bytes == 0U &&
        semantic_metrics.index_upload_bytes == 0U &&
        semantic_metrics.texture_upload_bytes == 0U &&
        semantic_metrics.coverage_staging_bytes == 0U &&
        semantic_metrics.brush_upload_bytes == 0U &&
        semantic_metrics.gradient_stop_upload_bytes == 0U &&
        semantic_metrics.text_style_upload_bytes == 0U &&
        semantic_metrics.color_glyph_upload_bytes == 0U &&
        semantic_metrics.payload_hash == reused_glyph_payload_hash,
        "stable reused-glyph scene replay rebuilt retained resources");

    auto malformed_positioned_scene =
        create_reused_glyph_resource_scene_stream(799U, 1U);
    progpu_native_scene_header malformed_positioned_header{};
    std::memcpy(
        &malformed_positioned_header,
        malformed_positioned_scene.data(),
        sizeof(malformed_positioned_header));
    require(malformed_positioned_header.command_count == 3U &&
        malformed_positioned_header.command_stride >=
            sizeof(progpu_native_scene_command),
        "malformed-positioned fixture command table is invalid");
    progpu_native_scene_command second_glyph_command{};
    const std::size_t second_glyph_command_offset =
        malformed_positioned_header.command_offset +
        malformed_positioned_header.command_stride;
    std::memcpy(
        &second_glyph_command,
        malformed_positioned_scene.data() + second_glyph_command_offset,
        sizeof(second_glyph_command));
    require(second_glyph_command.payload_size ==
        sizeof(progpu_native_positioned_glyph),
        "malformed-positioned fixture payload layout changed");
    progpu_native_positioned_glyph malformed_positioned_glyph{};
    std::memcpy(
        &malformed_positioned_glyph,
        malformed_positioned_scene.data() +
            second_glyph_command.payload_offset,
        sizeof(malformed_positioned_glyph));
    require(malformed_positioned_glyph.outline_index == 0U,
        "malformed-positioned fixture outline index changed");
    malformed_positioned_glyph.outline_index = 1U;
    std::memcpy(
        malformed_positioned_scene.data() +
            second_glyph_command.payload_offset,
        &malformed_positioned_glyph,
        sizeof(malformed_positioned_glyph));
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        malformed_positioned_scene.data(),
        malformed_positioned_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "malformed-positioned scene update failed before render validation");
    auto malformed_positioned_frame = native_3d_frame;
    malformed_positioned_frame.scene_id = 799U;
    malformed_positioned_frame.generation = 1U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
            engine,
            &malformed_positioned_frame,
            &semantic_metrics) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        semantic_metrics.submission_count == 0U,
        "shared glyph resource skipped second positioned-payload validation");

    auto distinct_glyph_scene =
        create_distinct_glyph_resource_scene_stream();
    progpu_native_scene_header distinct_glyph_header{};
    std::memcpy(
        &distinct_glyph_header,
        distinct_glyph_scene.data(),
        sizeof(distinct_glyph_header));
    require(distinct_glyph_header.resource_count == 2U &&
        distinct_glyph_header.resource_stride >=
            sizeof(progpu_native_scene_resource),
        "distinct-glyph fixture resource table is invalid");
    std::array<progpu_native_scene_resource, 2U> distinct_glyph_resources{};
    for (std::uint32_t index = 0U;
         index < distinct_glyph_resources.size();
         ++index) {
        const std::size_t resource_offset =
            distinct_glyph_header.resource_offset +
            index * distinct_glyph_header.resource_stride;
        std::memcpy(
            &distinct_glyph_resources[index],
            distinct_glyph_scene.data() + resource_offset,
            sizeof(distinct_glyph_resources[index]));
    }
    require(distinct_glyph_resources[0].resource_id !=
            distinct_glyph_resources[1].resource_id &&
        distinct_glyph_resources[0].generation !=
            distinct_glyph_resources[1].generation,
        "distinct-glyph fixture identities or generations were reused");
    progpu_native_scene_glyph_outline malformed_distinct_outline{};
    std::memcpy(
        &malformed_distinct_outline,
        distinct_glyph_scene.data() +
            distinct_glyph_resources[1].payload_offset,
        sizeof(malformed_distinct_outline));
    malformed_distinct_outline.segment_count =
        distinct_glyph_resources[1].auxiliary_size /
            sizeof(progpu_native_path_segment) +
        1U;
    std::memcpy(
        distinct_glyph_scene.data() +
            distinct_glyph_resources[1].payload_offset,
        &malformed_distinct_outline,
        sizeof(malformed_distinct_outline));
    scene_metrics = {};
    scene_metrics.struct_size = sizeof(scene_metrics);
    require(progpu_native_engine_update_scene(
        engine,
        distinct_glyph_scene.data(),
        distinct_glyph_scene.size(),
        &scene_metrics) == PROGPU_NATIVE_STATUS_SUCCESS,
        "distinct malformed glyph scene update failed before render validation");
    auto distinct_glyph_frame = native_3d_frame;
    distinct_glyph_frame.scene_id = 800U;
    distinct_glyph_frame.generation = 2U;
    semantic_metrics = {};
    semantic_metrics.struct_size = sizeof(semantic_metrics);
    require(progpu_native_engine_render_scene(
            engine,
            &distinct_glyph_frame,
            &semantic_metrics) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT &&
        semantic_metrics.submission_count == 0U,
        "distinct glyph resource reused another resource validation result");
    require(progpu_native_engine_render(engine, &frame, &metrics) ==
        PROGPU_NATIVE_STATUS_SUCCESS,
        "post-3D capture baseline replay failed");
    std::uint64_t submission{};
    require(progpu_native_engine_get_last_submission(engine, &submission) ==
        PROGPU_NATIVE_STATUS_SUCCESS && submission != 0U,
        "submission token unavailable");
    std::uint8_t complete{};
    require(progpu_native_engine_poll_submission(
        engine, submission, 1U, &complete) == PROGPU_NATIVE_STATUS_SUCCESS &&
        complete != 0U, "ProGPU submission did not complete");

    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(texture);
    webscene_gpu_external_texture external{};
    external.struct_size = sizeof(external);
    require(api.present(provider, canvas, &external) ==
        WEBSCENE_GPU_STATUS_SUCCESS &&
        external.handle_kind == WEBSCENE_GPU_HANDLE_IOSURFACE &&
        (external.flags & WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE) != 0U,
        "provider presentation failed");

    verify_and_capture(
        reinterpret_cast<IOSurfaceRef>(external.shared_handle),
        argc == 3 ? argv[2] : nullptr);
    require(api.retain_external(provider, &external) ==
        WEBSCENE_GPU_STATUS_SUCCESS,
        "external texture retain failed");
    api.release_external(provider, &external);
    api.release_external(provider, &external);

    progpu_native_engine_destroy(engine);
    resolve<WGPUProcTextureViewRelease>(
        api, provider, "wgpuTextureViewRelease")(mask_view);
    resolve<WGPUProcTextureRelease>(
        api, provider, "wgpuTextureRelease")(mask_texture);
    api.destroy_canvas(provider, canvas);
    resolve<WGPUProcQueueRelease>(api, provider, "wgpuQueueRelease")(queue);
    resolve<WGPUProcDeviceRelease>(api, provider, "wgpuDeviceRelease")(device);
    api.destroy(provider);
    require(dlclose(module) == 0, "provider unload failed");
    std::printf(
        "ProGPU rendered through WebScene provider '%s' on '%s': "
        "draws=%u submission=%llu capture=%s\n",
        provider_info.name,
        provider_info.adapter,
        metrics.draw_call_count,
        static_cast<unsigned long long>(submission),
        argc == 3 ? argv[2] : "disabled");
    return 0;
}
