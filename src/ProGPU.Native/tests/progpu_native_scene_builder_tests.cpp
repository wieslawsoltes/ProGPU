#include "progpu_native_scene_builder_tests.hpp"

#include "progpu_native_geometry_base.hpp"
#include "progpu_native_scene.hpp"
#include "progpu_native_scene_builder.hpp"
#include "progpu_native_scene_builder_capacity.hpp"
#include "progpu_native_semantic_identity.hpp"
#include "progpu_native_semantic_state.hpp"
#include "progpu_native_semantic_validation.hpp"
#include "progpu_native_vertex_mesh.hpp"

#include <array>
#include <cstring>
#include <cmath>
#include <limits>
#include <vector>

namespace progpu::native::tests {
static_assert(sizeof(progpu_native_scene_picture_image) == 48U);
static_assert(sizeof(progpu_native_scene_presentation) == 32U);
static_assert(sizeof(scene_full_image_copy) == 8U + sizeof(progpu_native_scene_image_draw) +
    sizeof(progpu_native_scene_image_color_matrix) + sizeof(progpu_native_scene_picture_image));
namespace {

template<class T>
struct append_test_allocator {
    using value_type = T;
    inline static std::size_t allocations = 0U;
    inline static std::size_t limit = 16384U;
    inline static bool reject = false;
    append_test_allocator() = default;
    template<class U> append_test_allocator(const append_test_allocator<U>&) {}
    T* allocate(std::size_t count) {
        if (reject) throw std::bad_alloc();
        ++allocations;
        return std::allocator<T>{}.allocate(count);
    }
    void deallocate(T* pointer, std::size_t count) noexcept {
        std::allocator<T>{}.deallocate(pointer, count);
    }
    std::size_t max_size() const noexcept { return limit; }
    bool operator==(const append_test_allocator&) const noexcept = default;
};

template<typename T>
T read(const std::vector<std::byte>& bytes, std::uint32_t offset) noexcept {
    T value{};
    std::memcpy(&value, bytes.data() + offset, sizeof(value));
    return value;
}

progpu_native_scene_layer isolation_test_layer(bool forced = false) noexcept {
    progpu_native_scene_layer layer{};
    layer.struct_size = sizeof(layer);
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        (forced ? static_cast<std::uint32_t>(PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION) : 0U);
    layer.bounds = {0.0F, 0.0F, 64.0F, 64.0F};
    layer.opacity = 1.0F;
    layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    layer.mask_resource_index = layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    layer.content_revision = 37U;
    layer.composite_revision = 53U;
    return layer;
}

bool draw_isolation_test(semantic_scene_builder& builder) {
    const progpu_native_analytic_primitive rectangle{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 0U, 4.0F, 6.0F, 8.0F, 10.0F,
        0.0F, 0.0F, {1.0F, 0.0F, 0.0F, 1.0F},
        semantic_scene_builder::identity_transform()};
    return builder.draw_analytic({&rectangle, 1U}, {}, {4.0F, 6.0F, 8.0F, 10.0F});
}

bool equal_closed_isolation_builders(semantic_scene_builder& actual, semantic_scene_builder& expected) {
    std::vector<std::byte> actual_bytes, expected_bytes;
    return actual.build(actual_bytes) && expected.build(expected_bytes) && actual_bytes == expected_bytes &&
        scene::validate(actual_bytes.data(), actual_bytes.size()).status == PROGPU_NATIVE_STATUS_SUCCESS;
}

} // namespace

bool semantic_scene_builder_vertex_mesh_is_owned_and_atomic() {
    semantic_scene_builder builder(0xD2D75U, 17U);
    std::uint32_t brush = 0U, state_index = 0U;
    auto state = semantic_scene_builder::identity_state();
    state.opacity = .5F;
    if (!builder.add_solid_brush({.2F, .4F, .8F, 1.F}, 1.F, brush) ||
        !builder.add_state(state, state_index)) return false;
    std::array<progpu_native_scene_mesh_vertex, 3U> vertices{{
        {{2, 3}, {5, 7}, {1, 1, 1, 0}},
        {{11, 3}, {17, 7}, {1, 1, 1, 1}},
        {{2, 13}, {5, 19}, {1, 1, 1, .5F}}}};
    std::array<std::uint16_t, 3U> indices{2, 0, 1};
    progpu_native_scene_vertex_mesh mesh{};
    mesh.struct_size = sizeof(mesh);
    mesh.flags = PROGPU_NATIVE_VERTEX_MESH_EDGE_ALIASED;
    mesh.color_blend_mode = 5U; // Existing mesh source-in, not layer blend numbering.
    mesh.vertex_count = 3U; mesh.index_count = 3U;
    mesh.transform = semantic_scene_builder::identity_transform();
    mesh.transform.m31 = 4.F;
    const auto original_vertices = vertices;
    const auto original_indices = indices;
    const auto original_mesh = mesh;
    const auto original_brush = brush;
    if (!builder.draw_vertex_meshes({&mesh, 1U}, vertices, indices, {&brush, 1U},
        {6, 3, 9, 10}, state_index)) return false;
    vertices = {}; indices = {}; mesh = {}; brush = 999U;
    std::vector<std::byte> bytes;
    if (!builder.build(bytes)) return false;
    const auto validated = scene::validate(bytes.data(), bytes.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS || validated.draw_count != 1U ||
        validated.header.command_count != 1U) return false;
    const auto command = read<progpu_native_scene_command>(bytes, validated.header.command_offset);
    const auto resource = read<progpu_native_scene_resource>(bytes,
        validated.header.resource_offset + command.resource_index * sizeof(progpu_native_scene_resource));
    const auto brushes = read<progpu_native_scene_draw_brushes>(bytes, command.payload_offset);
    if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_VERTEX_MESH || command.state_index != state_index ||
        command.bounds_x != 6 || command.bounds_height != 10 || resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_VERTEX_MESH ||
        resource.generation != 17U || resource.payload_size != sizeof(original_mesh) ||
        resource.auxiliary_size != sizeof(original_vertices) + sizeof(original_indices) || brushes.brush_count != 1U ||
        read<std::uint32_t>(bytes, command.payload_offset + sizeof(brushes)) != original_brush ||
        std::memcmp(bytes.data() + resource.payload_offset, &original_mesh, sizeof(original_mesh)) != 0 ||
        std::memcmp(bytes.data() + resource.auxiliary_offset, original_vertices.data(), sizeof(original_vertices)) != 0 ||
        std::memcmp(bytes.data() + resource.auxiliary_offset + sizeof(original_vertices),
            original_indices.data(), sizeof(original_indices)) != 0) return false;
    for (unsigned invalid = 0U; invalid < 7U; ++invalid) {
        mesh = original_mesh; vertices = original_vertices; indices = original_indices; brush = original_brush;
        switch (invalid) {
            case 0: mesh.vertex_offset = 1U; break;
            case 1: mesh.index_count = 2U; break;
            case 2: indices[1] = 3U; break;
            case 3: vertices[2].position.x = std::numeric_limits<float>::infinity(); break;
            case 4: vertices[2].texture_coordinate.y = std::numeric_limits<float>::quiet_NaN(); break;
            case 5: mesh.reserved[1] = 1U; break;
            default: brush = 999U; break;
        }
        if (builder.draw_vertex_meshes({&mesh, 1U}, vertices, indices, {&brush, 1U},
                {6, 3, 9, 10}, state_index)) return false;
        std::vector<std::byte> after;
        if (!builder.build(after) || after != bytes) return false;
    }
    return true;
}

bool semantic_scene_builder_source_coverage_is_owned_and_atomic() {
    static_assert(sizeof(progpu_native_scene_source_coverage_frame) == 32U);
    semantic_scene_builder builder(0xD2D230U, 1U);
    std::uint32_t brush{};
    if (!builder.add_solid_brush({1, 0, 0, .5F}, .75F, brush)) return false;
    progpu_native_scene_source_coverage_frame frame{sizeof(frame), 1U, 2.F, 1.25F, 64U, 64U, 0U, 0U};
    std::array<progpu_native_scene_mesh_vertex, 3U> vertices{{
        {{2, 5}, {1, 4}, {1, 1, 1, 1}}, {{10, 5}, {5, 4}, {1, 1, 1, 0}}, {{2, 15}, {1, 12}, {1, 1, 1, 0}}}};
    progpu_native_scene_vertex_mesh mesh{};
    mesh.struct_size = sizeof(mesh); mesh.flags = PROGPU_NATIVE_VERTEX_MESH_EDGE_ALIASED;
    mesh.vertex_count = 3U; mesh.color_blend_mode = 5U; mesh.transform = builder.identity_transform();
    const auto original_frame = frame;
    const auto original_vertices = vertices;
    const auto original_mesh = mesh;
    if (!builder.draw_source_coverage({&mesh, 1U}, vertices, {&brush, 1U}, {1, 4, 4, 8}, frame)) return false;
    frame = {}; vertices = {}; mesh = {};
    std::vector<std::byte> bytes;
    if (!builder.build(bytes)) return false;
    const auto valid = scene::validate(bytes.data(), bytes.size());
    if (valid.status != PROGPU_NATIVE_STATUS_SUCCESS || valid.draw_count != 1U) return false;
    const auto command = read<progpu_native_scene_command>(bytes, valid.header.command_offset);
    const auto resource = read<progpu_native_scene_resource>(bytes,
        valid.header.resource_offset + command.resource_index * valid.header.resource_stride);
    const auto frame_offset = command.payload_offset + command.payload_size - sizeof(frame);
    if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_COVERAGE ||
        command.payload_size != sizeof(progpu_native_scene_draw_brushes) + sizeof(brush) + sizeof(frame) ||
        std::memcmp(bytes.data() + frame_offset, &original_frame, sizeof(frame)) != 0 ||
        std::memcmp(bytes.data() + resource.auxiliary_offset, original_vertices.data(), sizeof(vertices)) != 0) return false;
    std::vector<std::byte> unaligned(1U);
    unaligned.insert(unaligned.end(), bytes.begin(), bytes.end());
    if (scene::validate(unaligned.data() + 1U, bytes.size()).status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    for (unsigned variant = 0U; variant < 16U; ++variant) {
        frame = original_frame; vertices = original_vertices; mesh = original_mesh;
        switch (variant) {
            case 0: frame.struct_size -= 4U; break;
            case 1: frame.version = 2U; break;
            case 2: frame.dpi_scale_x = 0; break;
            case 3: frame.dpi_scale_y = std::numeric_limits<float>::infinity(); break;
            case 4: frame.pixel_width = 0; break;
            case 5: frame.pixel_height = 16385U; break;
            case 6: frame.flags = 1U; break;
            case 7: frame.reserved = 1U; break;
            case 8: vertices[0].color.a = .5F; break;
            case 9: vertices[0].texture_coordinate.x += 1.F; break;
            case 10: vertices[0].position.x = -1.F; vertices[0].texture_coordinate.x = -.5F; break;
            case 11: mesh.transform.m31 = 1.F; break;
            case 12: mesh.flags = 0U; break;
            case 13: mesh.color_blend_mode = 3U; break;
            case 14: mesh.index_count = 3U; break;
            default: mesh.topology = PROGPU_NATIVE_VERTEX_MESH_TRIANGLE_STRIP; break;
        }
        if (builder.draw_source_coverage({&mesh, 1U}, vertices, {&brush, 1U}, {1, 4, 4, 8}, frame)) return false;
        std::vector<std::byte> after;
        if (!builder.build(after) || after != bytes) return false;
        auto corrupt = bytes;
        std::memcpy(corrupt.data() + frame_offset, &frame, sizeof(frame));
        std::memcpy(corrupt.data() + resource.auxiliary_offset, vertices.data(), sizeof(vertices));
        std::memcpy(corrupt.data() + resource.payload_offset, &mesh, sizeof(mesh));
        if (scene::validate(corrupt.data(), corrupt.size()).status == PROGPU_NATIVE_STATUS_SUCCESS) return false;
    }
    // Frame metadata participates in retained identity even when geometry bytes
    // are identical. A cached page cannot carry a prior target's admission.
    auto changed = bytes;
    frame = original_frame; ++frame.pixel_width;
    std::memcpy(changed.data() + frame_offset, &frame, sizeof(frame));
    if (scene::validate(changed.data(), changed.size()).status != PROGPU_NATIVE_STATUS_SUCCESS ||
        semantic::compute_content_hashes(bytes.data(), valid.header, 1U).analytic ==
        semantic::compute_content_hashes(changed.data(), valid.header, 1U).analytic) return false;
    // Explicit SIMD packing is compared with scalar source-coordinate addition.
    for (const auto offset : std::array<progpu_native_point, 3>{{{0, 0}, {11, -3}, {-1, 24}}}) {
        std::vector<vector_vertex> packed; std::vector<std::uint32_t> indices;
        append_source_coverage(original_mesh, original_vertices.data(), offset.x, offset.y, .5F, 7.F, packed, indices);
        if (packed.size() != 3U || indices.size() != 3U) return false;
        for (std::size_t k = 0U; k < 3U; ++k) {
            const auto& v = packed[k]; const auto& source = original_vertices[k];
            if (v.position[0] != source.position.x + offset.x || v.position[1] != source.position.y + offset.y ||
                v.texture_coordinate[0] != source.texture_coordinate.x || v.texture_coordinate[1] != source.texture_coordinate.y ||
                v.corner_radius != 1.F || v.stroke_thickness != .5F || v.brush_index != 7.F || v.shape_type != 1026.F ||
                indices[k] != k) return false;
        }
    }
    return true;
}


bool semantic_scene_builder_source_paths_are_owned_and_atomic() {
    semantic_scene_builder builder(0xD2D237U,1U);std::uint32_t brush{};
    if(!builder.add_solid_brush({1,0,0,1},1,brush))return false;
    progpu_native_scene_source_coverage_frame frame{sizeof(frame),1U,2.F,1.25F,64U,64U,0U,0U};
    std::array<progpu_native_path_segment,3> segments{{
        {{2,5},{10,5},{},{},0U,0U,0U,0U},{{10,5},{2,15},{},{},0U,0U,0U,0U},{{2,15},{2,5},{},{},0U,0U,0U,0U}}};
    progpu_native_scene_path_fill path{0U,3U,0U,0U,2,5,10,15,{1,1,1,1},builder.identity_transform(),0U,8U};
    const auto original_frame=frame;const auto original_path=path;const auto original_segments=segments;
    if(!builder.draw_source_paths({&path,1U},segments,{&brush,1U},{1,4,4,8},frame))return false;
    path={};frame={};segments={};std::vector<std::byte> bytes;
    if(!builder.build(bytes))return false;
    const auto valid=scene::validate(bytes.data(),bytes.size());if(valid.status!=PROGPU_NATIVE_STATUS_SUCCESS)return false;
    const auto command=read<progpu_native_scene_command>(bytes,valid.header.command_offset);
    const auto resource=read<progpu_native_scene_resource>(bytes,valid.header.resource_offset+command.resource_index*valid.header.resource_stride);
    const auto frame_offset=command.payload_offset+command.payload_size-sizeof(frame);
    if(command.kind!=PROGPU_NATIVE_SCENE_COMMAND_DRAW_SOURCE_PATH||
        std::memcmp(bytes.data()+frame_offset,&original_frame,sizeof(frame))||
        std::memcmp(bytes.data()+resource.auxiliary_offset,original_segments.data(),sizeof(segments)))return false;
    std::vector<std::byte> unaligned(1U);
    unaligned.insert(unaligned.end(),bytes.begin(),bytes.end());
    if(scene::validate(unaligned.data()+1U,bytes.size()).status!=PROGPU_NATIVE_STATUS_SUCCESS)return false;
    for(unsigned variant=0;variant<19;++variant){
        frame=original_frame;path=original_path;segments=original_segments;
        switch(variant){
            case 0:frame.struct_size-=4;break;case 1:frame.version=2;break;case 2:frame.dpi_scale_x=0;break;
            case 3:frame.dpi_scale_y=std::numeric_limits<float>::infinity();break;case 4:frame.pixel_width=0;break;
            case 5:frame.pixel_height=16385;break;case 6:frame.flags=1;break;case 7:frame.reserved=1;break;
            case 8:path.sample_grid=1;break;case 9:path.transform.m31=1;break;case 10:path.color.a=.5F;break;
            case 11:path.boolean_node_offset=1;break;case 12:path.segment_offset=1;break;
            case 13:segments[0].p0.x+=.03125F;break;case 14:segments[0].kind=PROGPU_NATIVE_PATH_SEGMENT_CUBIC;break;
            case 15:segments[0].pad1=1;break;case 16:segments[0].p1.x+=.0625F;break;
            case 17:segments[2].p1.y+=.0625F;break;default:path.min_x=3;break;
        }
        if(builder.draw_source_paths({&path,1U},segments,{&brush,1U},{1,4,4,8},frame))return false;
        std::vector<std::byte> after;if(!builder.build(after)||after!=bytes)return false;
        auto corrupt=bytes;std::memcpy(corrupt.data()+frame_offset,&frame,sizeof(frame));
        std::memcpy(corrupt.data()+resource.payload_offset,&path,sizeof(path));std::memcpy(corrupt.data()+resource.auxiliary_offset,segments.data(),sizeof(segments));
        if(scene::validate(corrupt.data(),corrupt.size()).status==PROGPU_NATIVE_STATUS_SUCCESS)return false;
    }
    auto changed=bytes;frame=original_frame;++frame.pixel_width;std::memcpy(changed.data()+frame_offset,&frame,sizeof(frame));
    return scene::validate(changed.data(),changed.size()).status==PROGPU_NATIVE_STATUS_SUCCESS&&
        semantic::compute_content_hashes(bytes.data(),valid.header,1U).path!=semantic::compute_content_hashes(changed.data(),valid.header,1U).path;
}

bool semantic_scene_builder_target_clear_is_owned_and_atomic() {
    static_assert(PROGPU_NATIVE_SCENE_COMMAND_CLEAR_TARGET == 5U);
    semantic_scene_builder builder(0x96D0U, 1U);
    progpu_native_color color{2.0F, -.5F, -0.0F, .25F};
    const auto original = color;
    if (!builder.clear_target(color)) return false;
    color = {};
    std::vector<std::byte> bytes;
    if (!builder.build(bytes)) return false;
    const auto validated = scene::validate(bytes.data(), bytes.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS || validated.draw_count != 1U ||
        validated.header.command_count != 1U || validated.header.resource_count != 0U) return false;
    const auto command = read<progpu_native_scene_command>(bytes, validated.header.command_offset);
    if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_CLEAR_TARGET ||
        command.resource_index != PROGPU_NATIVE_SCENE_NO_INDEX || command.state_index != PROGPU_NATIVE_SCENE_NO_INDEX ||
        command.payload_size != sizeof(original) || std::memcmp(bytes.data() + command.payload_offset, &original, sizeof(original)) != 0)
        return false;
    for (unsigned variant = 0U; variant < 11U; ++variant) {
        auto invalid = bytes;
        auto changed = command;
        auto value = original;
        switch (variant) {
            case 0U: changed.payload_size -= 4U; break;
            case 1U: changed.resource_index = 0U; break;
            case 2U: changed.bounds_width = 1.0F; break;
            case 3U: changed.flags |= PROGPU_NATIVE_SCENE_GLYPH_STYLED; break;
            case 4U: value.a = -.25F; break;
            case 5U: value.a = 1.25F; break;
            case 6U: value.r = std::numeric_limits<float>::infinity(); break;
            case 7U: value.g = std::numeric_limits<float>::quiet_NaN(); break;
            case 8U: value.b = -std::numeric_limits<float>::infinity(); break;
            case 9U: value.a = std::numeric_limits<float>::quiet_NaN(); break;
            default: changed.kind = 6U; break;
        }
        std::memcpy(invalid.data() + validated.header.command_offset, &changed, sizeof(changed));
        std::memcpy(invalid.data() + command.payload_offset, &value, sizeof(value));
        if (scene::validate(invalid.data(), invalid.size()).status == PROGPU_NATIVE_STATUS_SUCCESS) return false;
        if (variant >= 4U && variant <= 9U) {
            if (builder.clear_target(value)) return false;
            std::vector<std::byte> after;
            if (!builder.build(after) || after != bytes) return false;
        }
    }
    // A clear-only child is real owned picture content, not an empty scene or
    // a single-image flattening candidate. The source bytes survive mutation.
    semantic_scene_builder outer(0x96D1U, 1U);
    progpu_native_scene_picture_image picture{};
    picture.struct_size = sizeof(picture); picture.width = picture.height = 8U; picture.dpi_scale = 1.0F;
    std::uint32_t picture_index{};
    if (!outer.add_picture_image(picture, bytes, picture_index)) return false;
    const auto original_bytes = bytes;
    bytes.assign(bytes.size(), std::byte{0xA5});
    if (!outer.build(bytes)) return false;
    const auto outer_validation = scene::validate(bytes.data(), bytes.size());
    if (outer_validation.status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    const auto resource = read<progpu_native_scene_resource>(bytes, outer_validation.header.resource_offset);
    return resource.auxiliary_size == original_bytes.size() &&
        std::memcmp(bytes.data() + resource.auxiliary_offset, original_bytes.data(), original_bytes.size()) == 0;
}

bool semantic_scene_builder_target_clear_preserves_input_owners() {
    semantic_scene_builder builder(0x96D2U, 1U);
    if (!builder.set_hit_test_owner(17) || !draw_isolation_test(builder) ||
        !builder.clear_target({0, 0, 0, 0}) || !builder.set_hit_test_owner(29) ||
        !draw_isolation_test(builder)) return false;
    std::uint32_t index{};
    if (!builder.add_recorded_hit_test_index(index)) return false;
    std::vector<std::byte> bytes;
    if (!builder.build(bytes)) return false;
    const auto validation = scene::validate(bytes.data(), bytes.size());
    if (validation.status != PROGPU_NATIVE_STATUS_SUCCESS || validation.draw_count != 3U) return false;
    const auto resource = read<progpu_native_scene_resource>(bytes,
        validation.header.resource_offset + index * validation.header.resource_stride);
    const auto page = read<progpu_native_scene_hit_test_index>(bytes, resource.payload_offset);
    if (page.primitive_count != 2U) return false;
    const auto first = read<progpu_native_hit_test_primitive>(bytes, resource.auxiliary_offset + page.primitive_offset);
    const auto second = read<progpu_native_hit_test_primitive>(bytes,
        resource.auxiliary_offset + page.primitive_offset + sizeof(first));
    return first.id == 17 && second.id == 29 && first.z_index == 0 && second.z_index == 1;
}

bool semantic_scene_builder_rgb_transport_is_owned_and_atomic() {
    semantic_scene_builder builder(0x9680U, 1U);
    const std::array segments{
        progpu_native_path_segment{{0, 0}, {4, 0}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{{4, 0}, {4, 4}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{{4, 4}, {0, 4}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{{0, 4}, {0, 0}, {}, {}, PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const progpu_native_scene_glyph_outline outline{0U, 4U, 0, 0, 4, 4, 1, 0};
    std::uint32_t resource{};
    if (!builder.add_glyph_outlines(std::span(&outline, 1U), segments, resource)) return false;
    const progpu_native_scene_rgb_glyph_draw descriptor{sizeof(descriptor), 2U,
        PROGPU_NATIVE_RGB_GLYPH_FULL_PIXEL_BOX_8X8, 1U, 1, 0, 1, 1.25F, 0U, 0U};
    std::array tiles{
        progpu_native_scene_rgb_glyph_tile{0U, 8U, 8U, 0U, -1, -5, 1, 0.25F, 3, 5, {1, 0, 0, 1}},
        progpu_native_scene_rgb_glyph_tile{0U, 8U, 8U, 0U, -2, -5, 1.25F, 0.75F, 9, 7, {0, 0, 1, 0.5F}}};
    const auto original_tiles = tiles;
    std::vector<std::byte> empty;
    if (!builder.build(empty)) return false;
    for (unsigned variant = 0U; variant < 16U; ++variant) {
        auto bad = descriptor;
        auto bad_tiles = tiles;
        switch (variant) {
            case 0U: bad.struct_size--; break;
            case 1U: bad.glyph_count--; break;
            case 2U: bad.filter_model = 3U; break;
            case 3U: bad.pixel_geometry = 3U; break;
            case 4U: bad.gamma = 2.2F; break;
            case 5U: bad.enhanced_contrast = 0.5F; break;
            case 6U: bad.cleartype_level = 0.5F; break;
            case 7U: bad.dpi_scale = 0; break;
            case 8U: bad.reserved1 = 1U; break;
            case 9U: bad_tiles[1].outline_index = 1U; break;
            case 10U: bad_tiles[1].reserved = 1U; break;
            case 11U: bad_tiles[1].width = 4097U; break;
            case 12U: bad_tiles[1].target_x = -4097; break;
            case 13U: bad_tiles[1].foreground.a = std::numeric_limits<float>::quiet_NaN(); break;
            case 14U: bad_tiles[1].scale = std::numeric_limits<float>::denorm_min(); break;
            case 15U: bad_tiles[1].x_start = std::numeric_limits<float>::infinity(); break;
        }
        if (builder.draw_rgb_glyph_run(resource, bad, bad_tiles, {0, 0, 32, 32}) ||
            builder.last_error() != scene_build_error::invalid_argument) return false;
        std::vector<std::byte> unchanged;
        if (!builder.build(unchanged) || unchanged != empty) return false;
    }
    if (!builder.draw_rgb_glyph_run(resource, descriptor, tiles, {0, 0, 32, 32})) return false;
    tiles[0].foreground = {0, 1, 0, 0};
    tiles[1].target_x = 100;
    std::vector<std::byte> stream;
    if (!builder.build(stream)) return false;
    const auto valid = scene::validate(stream.data(), stream.size());
    if (valid.status != PROGPU_NATIVE_STATUS_SUCCESS || valid.draw_count != 1U) return false;
    const auto command = read<progpu_native_scene_command>(stream, valid.header.command_offset);
    if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_RGB_GLYPH_RUN ||
        command.flags != PROGPU_NATIVE_SCENE_RECORD_REQUIRED ||
        command.payload_size != sizeof(descriptor) + sizeof(original_tiles) ||
        std::memcmp(stream.data() + command.payload_offset, &descriptor, sizeof(descriptor)) != 0 ||
        std::memcmp(stream.data() + command.payload_offset + sizeof(descriptor),
            original_tiles.data(), sizeof(original_tiles)) != 0) return false;
    const auto original_hash = semantic::compute_content_hashes(stream.data(), valid.header).glyph;
    for (unsigned variant = 0U; variant < 6U; ++variant) {
        auto corrupt = stream;
        auto bad = descriptor;
        auto bad_tile = original_tiles[1];
        if (variant == 0U) bad.coverage_transfer = 1U;
        if (variant == 1U) bad.gamma = std::numeric_limits<float>::quiet_NaN();
        if (variant == 2U) bad.glyph_count = 65537U;
        if (variant == 3U) bad_tile.outline_index = 1U;
        if (variant == 4U) bad_tile.scale = 0.0F;
        if (variant == 5U) bad_tile.foreground.r = 1.001F;
        std::memcpy(corrupt.data() + command.payload_offset, &bad, sizeof(bad));
        std::memcpy(corrupt.data() + command.payload_offset + sizeof(bad) + sizeof(bad_tile), &bad_tile, sizeof(bad_tile));
        if (scene::validate(corrupt.data(), corrupt.size()).status == PROGPU_NATIVE_STATUS_SUCCESS) return false;
    }
    auto changed = stream;
    auto moved = original_tiles[1];
    moved.target_x++;
    std::memcpy(changed.data() + command.payload_offset + sizeof(descriptor) + sizeof(moved), &moved, sizeof(moved));
    return scene::validate(changed.data(), changed.size()).status == PROGPU_NATIVE_STATUS_SUCCESS &&
        semantic::compute_content_hashes(changed.data(), valid.header).glyph != original_hash;
}

bool semantic_scene_builder_axis_clip_area_is_explicit_and_atomic() {
    const progpu_native_image_rect bounds{2.25F, 3.75F, 10.5F, 11.25F};
    const semantic::scissor target{3U, 5U, 64U, 64U, true};
    const progpu_native_scene_presentation presentation{sizeof(presentation), 7U, 11U, 40U, 42U, 1.25F, 1.5F, 0U};
    std::array<float, 4U> physical{};
    if (!semantic::try_resolve_semantic_axis_clip_pixel_bounds(bounds, target, presentation, physical) ||
        physical != std::array<float, 4U>{6.8125F, 11.625F, 19.9375F, 28.5F}) return false;
    for (unsigned defect = 0U; defect < 5U; ++defect) {
        auto invalid_bounds = bounds;
        auto invalid_presentation = presentation;
        if (defect == 0U) invalid_presentation.dpi_scale_x = 0.0F;
        if (defect == 1U) invalid_presentation.dpi_scale_y = std::numeric_limits<float>::quiet_NaN();
        if (defect == 2U) invalid_bounds.width = -1.0F;
        if (defect == 3U) invalid_bounds.y = std::numeric_limits<float>::infinity();
        if (defect == 4U) invalid_bounds.x = invalid_bounds.width = std::numeric_limits<float>::max();
        const auto retained = physical;
        if (semantic::try_resolve_semantic_axis_clip_pixel_bounds(invalid_bounds, target, invalid_presentation, physical) ||
            physical != retained) return false;
    }
    semantic_scene_builder builder(0x9643U, 1U);
    std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_axis_aligned_clip_mask({2.25F, 3.75F, 10.5F, 11.25F}, index) || index != 0U) return false;
    std::vector<std::byte> before;
    if (!builder.build(before)) return false;
    const auto header = read<progpu_native_scene_header>(before, 0U);
    const auto resource = read<progpu_native_scene_resource>(before, header.resource_offset);
    const auto mask = read<progpu_native_scene_layer_mask>(before, resource.payload_offset);
    if (mask.flags != PROGPU_NATIVE_SCENE_LAYER_MASK_AXIS_CLIP_AREA ||
        mask.opacity != 1.0F || mask.transform.m11 != 1.0F || mask.transform.m22 != 1.0F ||
        scene::validate(before.data(), before.size()).status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    for (unsigned defect = 0U; defect < 8U; ++defect) {
        auto invalid = mask;
        if (defect == 0U) invalid.flags = 2U;
        if (defect == 1U) invalid.transform.m31 = 1.0F;
        if (defect == 2U) invalid.transform.m11 = 2.0F;
        if (defect == 3U) invalid.transform.m12 = 0.25F;
        if (defect == 4U) invalid.corner_radii_x[0] = 1.0F;
        if (defect == 5U) invalid.corner_radii_y[3] = 1.0F;
        if (defect == 6U) invalid.opacity = 0.5F;
        if (defect == 7U) invalid.bounds.width = std::numeric_limits<float>::quiet_NaN();
        auto corrupt = before;
        std::memcpy(corrupt.data() + resource.payload_offset, &invalid, sizeof(invalid));
        if (scene::validate(corrupt.data(), corrupt.size()).status == PROGPU_NATIVE_STATUS_SUCCESS) return false;
        // Ordinary builder header normalization is unchanged; the seven
        // actual new coverage-contract failures must still be atomic.
        if (defect != 0U) {
            std::uint32_t rejected = 42U;
            if (builder.add_rounded_rectangle_mask(invalid, rejected) || rejected != PROGPU_NATIVE_SCENE_NO_INDEX)
                return false;
            std::vector<std::byte> after;
            if (!builder.build(after) || before != after) return false;
        }
    }
    const std::array masks{mask, mask};
    if (!builder.add_analytic_mask_chain(masks, index) || index != 1U) return false;
    std::vector<std::byte> bytes;
    if (!builder.build(bytes) || scene::validate(bytes.data(), bytes.size()).status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    const auto result = read<progpu_native_scene_header>(bytes, 0U);
    const auto chain_resource = read<progpu_native_scene_resource>(bytes, result.resource_offset + result.resource_stride);
    const auto chain = read<progpu_native_scene_layer_mask_chain>(bytes, chain_resource.payload_offset);
    if (chain.masks[0].flags != mask.flags || chain.masks[1].flags != mask.flags) return false;
    // Existing ordinary rounded/translated/translucent masks retain flags zero.
    auto ordinary = mask;
    ordinary.flags = 0U;
    ordinary.transform.m31 = 1.0F;
    ordinary.opacity = 0.5F;
    ordinary.corner_radii_x[0] = ordinary.corner_radii_y[0] = 1.0F;
    return builder.add_rounded_rectangle_mask(ordinary, index) && builder.build(bytes) &&
        scene::validate(bytes.data(), bytes.size()).status == PROGPU_NATIVE_STATUS_SUCCESS;
}

bool semantic_scene_builder_clear_prepares_exact_aa_owner_chain() {
    const auto push_clip = [](semantic_scene_builder& builder, bool background) {
        progpu_native_scene_layer_mask mask{};
        mask.bounds = {2.25F, 3.75F, 30.5F, 40.25F};
        mask.transform = semantic_scene_builder::identity_transform();
        mask.opacity = 1.0F;
        std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!builder.add_rounded_rectangle_mask(mask, index)) return false;
        auto layer = isolation_test_layer();
        layer.bounds = mask.bounds;
        layer.content_revision = layer.composite_revision = 0U;
        layer.mask_resource_index = index;
        if (background) layer.flags |= PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND;
        return builder.push_layer(layer);
    };
    for (const bool owner : {false, true}) {
        for (const std::uint32_t clips : {0U, 1U, 3U}) {
            if (!owner && clips == 0U) continue;
            semantic_scene_builder actual(0x9640U, 1U), expected(0x9640U, 1U);
            // An outer AA clip must not become background-initialized across
            // an ordinary owner: Clear changes only that owner's storage.
            if (!push_clip(actual, false) || !push_clip(expected, !owner) ||
                !actual.save() || !expected.save()) return false;
            if (owner && (!actual.push_layer(isolation_test_layer()) ||
                !expected.push_layer(isolation_test_layer(true)))) return false;
            for (std::uint32_t i = 0U; i < clips; ++i)
                if (!push_clip(actual, false) || !push_clip(expected, true) ||
                    !actual.save() || !expected.save()) return false;
            const auto count = clips + (owner ? 0U : 1U);
            for (std::uint32_t repeat = 0U; repeat < 3U; ++repeat)
                if (!actual.prepare_antialiased_clear_layers(count, owner)) return false;
            for (auto* builder : {&actual, &expected}) {
                if (!draw_isolation_test(*builder)) return false;
                for (std::uint32_t i = 0U; i < clips; ++i)
                    if (!builder->restore() || !builder->pop_layer()) return false;
                if (owner && !builder->pop_layer()) return false;
                if (!builder->restore() || !builder->pop_layer()) return false;
            }
            if (!equal_closed_isolation_builders(actual, expected)) return false;
        }
    }
    return true;
}

bool semantic_scene_builder_clear_rejects_nonclip_chain_atomically() {
    for (std::uint32_t defect = 0U; defect < 8U; ++defect) {
        semantic_scene_builder actual(0x9641U, 2U), expected(0x9641U, 2U);
        for (auto* builder : {&actual, &expected}) {
            for (std::uint32_t i = 0U; i < 2U; ++i) {
                progpu_native_scene_layer_mask mask{};
                mask.bounds = {2.25F, 3.75F, 30.5F, 40.25F};
                mask.transform = semantic_scene_builder::identity_transform();
                mask.opacity = 1.0F;
                if (i == 0U && defect == 0U) mask.corner_radii_x[0] = 0.5F;
                if (i == 0U && defect == 1U) mask.opacity = 0.5F;
                if (i == 0U && defect == 3U) mask.transform.m31 = 1.0F;
                std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
                if (!builder->add_rounded_rectangle_mask(mask, index)) return false;
                auto layer = isolation_test_layer();
                layer.bounds = mask.bounds;
                layer.content_revision = layer.composite_revision = 0U;
                layer.mask_resource_index = index;
                if (i == 0U && defect == 2U) layer.bounds.width += 1.0F;
                if (i == 0U && defect == 4U) layer.opacity = 0.5F;
                if (i == 0U && defect == 5U) layer.blend_mode = PROGPU_NATIVE_BLEND_SRC;
                if (i == 0U && defect == 6U) layer.flags |= PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
                if (i == 0U && defect == 7U) layer.content_revision = 1U;
                if (!builder->push_layer(layer) || !builder->save()) return false;
            }
        }
        if (actual.prepare_antialiased_clear_layers(2U, false) ||
            actual.last_error() != scene_build_error::invalid_argument) return false;
        for (auto* builder : {&actual, &expected}) {
            if (!draw_isolation_test(*builder) || !builder->restore() || !builder->pop_layer() ||
                !builder->restore() || !builder->pop_layer()) return false;
        }
        if (!equal_closed_isolation_builders(actual, expected)) return false;
    }
    return true;
}

bool semantic_scene_builder_clear_counts_open_and_historical_children() {
    for (const std::uint32_t ancestors : {0U, 2U}) {
        for (const bool at_limit : {false, true}) {
            const auto children = PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS - ancestors - (at_limit ? 0U : 1U);
            for (const std::uint32_t open_clips : {1U, children}) {
                semantic_scene_builder actual(0x9642U, 3U), expected(0x9642U, 3U);
                for (std::uint32_t i = 0U; i < ancestors; ++i)
                    if (!actual.push_layer(isolation_test_layer(true)) ||
                        !expected.push_layer(isolation_test_layer(true))) return false;
                if (!actual.push_layer(isolation_test_layer()) ||
                    !expected.push_layer(isolation_test_layer(!at_limit))) return false;
                // A closed child can exhaust the historical depth even when
                // the AA scopes currently open below that owner are shallow.
                for (auto* builder : {&actual, &expected}) {
                    for (std::uint32_t i = 0U; i < children; ++i)
                        if (!builder->push_layer(isolation_test_layer(true))) return false;
                    if (!draw_isolation_test(*builder)) return false;
                    for (std::uint32_t i = 0U; i < children; ++i)
                        if (!builder->pop_layer()) return false;
                    for (std::uint32_t i = 0U; i < open_clips; ++i) {
                        progpu_native_scene_layer_mask mask{};
                        mask.bounds = {1.25F, 2.25F, 30.0F, 30.0F};
                        mask.transform = semantic_scene_builder::identity_transform();
                        mask.opacity = 1.0F;
                        std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
                        if (!builder->add_rounded_rectangle_mask(mask, index)) return false;
                        auto layer = isolation_test_layer();
                        layer.bounds = mask.bounds;
                        layer.content_revision = layer.composite_revision = 0U;
                        layer.mask_resource_index = index;
                        if (builder == &expected && !at_limit)
                            layer.flags |= PROGPU_NATIVE_SCENE_LAYER_INITIALIZE_FROM_BACKGROUND;
                        if (!builder->push_layer(layer) || !builder->save()) return false;
                    }
                }
                if (at_limit) {
                    if (actual.prepare_antialiased_clear_layers(open_clips, true) ||
                        actual.last_error() != scene_build_error::capacity_exceeded) return false;
                } else if (!actual.prepare_antialiased_clear_layers(open_clips, true) ||
                    !actual.prepare_antialiased_clear_layers(open_clips, true)) return false;
                for (auto* builder : {&actual, &expected}) {
                    if (!draw_isolation_test(*builder)) return false;
                    for (std::uint32_t i = 0U; i < open_clips; ++i)
                        if (!builder->restore() || !builder->pop_layer()) return false;
                    if (!builder->pop_layer()) return false;
                    for (std::uint32_t i = 0U; i < ancestors; ++i)
                        if (!builder->pop_layer()) return false;
                }
                if (!equal_closed_isolation_builders(actual, expected)) return false;
            }
        }
    }
    return true;
}

bool semantic_scene_builder_isolation_rejects_missing_layer_atomically() {
    for (const std::uint32_t saves : {0U, 1U, 3U}) {
        semantic_scene_builder actual(0x9600U, 1U), expected(0x9600U, 1U);
        for (std::uint32_t i = 0U; i < saves; ++i)
            if (!actual.save() || !expected.save()) return false;
        if (actual.isolate_current_layer() || actual.last_error() != scene_build_error::unbalanced_stack)
            return false;
        if (!draw_isolation_test(actual) || !draw_isolation_test(expected)) return false;
        for (std::uint32_t i = 0U; i < saves; ++i)
            if (!actual.restore() || !expected.restore()) return false;
        if (!equal_closed_isolation_builders(actual, expected)) return false;
    }
    return true;
}

bool semantic_scene_builder_isolation_promotes_nearest_layer() {
    for (const std::uint32_t saves : {0U, 1U, 3U}) {
        semantic_scene_builder actual(0x9601U, 2U), expected(0x9601U, 2U);
        auto inner = isolation_test_layer();
        inner.bounds = {2.0F, 3.0F, 32.0F, 40.0F};
        inner.content_revision = 71U;
        auto isolated = inner;
        isolated.flags |= PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
        if (!actual.push_layer(isolation_test_layer()) || !expected.push_layer(isolation_test_layer()) ||
            !actual.push_layer(inner) || !expected.push_layer(isolated) ||
            !draw_isolation_test(actual) || !draw_isolation_test(expected)) return false;
        for (std::uint32_t i = 0U; i < saves; ++i)
            if (!actual.save() || !expected.save()) return false;
        // Promotion edits the nearest layer's original command, even with SAVE
        // frames above it. Repeated calls neither append commands nor add depth.
        for (std::uint32_t repeat = 0U; repeat < 3U; ++repeat)
            if (!actual.isolate_current_layer() || actual.last_error() != scene_build_error::none) return false;
        if (!draw_isolation_test(actual) || !draw_isolation_test(expected)) return false;
        for (std::uint32_t i = 0U; i < saves; ++i)
            if (!actual.restore() || !expected.restore()) return false;
        if (!actual.pop_layer() || !expected.pop_layer() ||
            !actual.pop_layer() || !expected.pop_layer() ||
            !equal_closed_isolation_builders(actual, expected)) return false;
        std::vector<std::byte> bytes;
        if (!actual.build(bytes)) return false;
        const auto header = read<progpu_native_scene_header>(bytes, 0U);
        const auto outer_command = read<progpu_native_scene_command>(bytes, header.command_offset);
        const auto inner_command = read<progpu_native_scene_command>(bytes, header.command_offset + header.command_stride);
        const auto outer_layer = read<progpu_native_scene_layer>(bytes, outer_command.payload_offset);
        const auto inner_layer = read<progpu_native_scene_layer>(bytes, inner_command.payload_offset);
        if (scene::layer_requires_materialization(outer_layer) ||
            !scene::layer_requires_materialization(inner_layer) || inner_layer.flags != isolated.flags)
            return false;
    }
    return true;
}

bool semantic_scene_builder_isolation_preserves_materialized_layers() {
    for (std::uint32_t kind = 0U; kind < 3U; ++kind) {
        semantic_scene_builder actual(0x9602U, 3U), expected(0x9602U, 3U);
        auto layer = isolation_test_layer(kind == 0U);
        if (kind == 1U) layer.opacity = 0.5F;
        if (kind == 2U) layer.blend_mode = PROGPU_NATIVE_BLEND_SRC;
        if (!scene::layer_requires_materialization(layer) ||
            !actual.push_layer(layer) || !expected.push_layer(layer) ||
            !actual.save() || !expected.save() ||
            !actual.isolate_current_layer() || !actual.isolate_current_layer() ||
            !draw_isolation_test(actual) || !draw_isolation_test(expected) ||
            !actual.restore() || !expected.restore() ||
            !actual.pop_layer() || !expected.pop_layer() ||
            !equal_closed_isolation_builders(actual, expected)) return false;
    }
    return true;
}

bool semantic_scene_builder_isolation_preserves_ordinary_elision() {
    semantic_scene_builder builder(0x9603U, 4U);
    const auto ordinary = isolation_test_layer();
    constexpr std::uint32_t ordinary_depth = PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS + 1U;
    static_assert(ordinary_depth + PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS <= PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH);
    // More than the materialized limit remains legal for ordinary no-Clear
    // layers; they must not consume the depth needed by genuinely isolated ones.
    for (std::uint32_t i = 0U; i < ordinary_depth; ++i)
        if (!builder.push_layer(ordinary)) return false;
    for (std::uint32_t i = 0U; i < PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS; ++i)
        if (!builder.push_layer(isolation_test_layer(true))) return false;
    if (!draw_isolation_test(builder)) return false;
    for (std::uint32_t i = 0U; i < ordinary_depth + PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS; ++i)
        if (!builder.pop_layer()) return false;
    std::vector<std::byte> bytes;
    if (!builder.build(bytes) || scene::validate(bytes.data(), bytes.size()).status != PROGPU_NATIVE_STATUS_SUCCESS)
        return false;
    const auto header = read<progpu_native_scene_header>(bytes, 0U);
    for (std::uint32_t i = 0U; i < ordinary_depth; ++i) {
        const auto command = read<progpu_native_scene_command>(bytes, header.command_offset + i * header.command_stride);
        const auto layer = read<progpu_native_scene_layer>(bytes, command.payload_offset);
        if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER || layer.flags != ordinary.flags ||
            scene::layer_requires_materialization(layer)) return false;
    }
    return true;
}

bool semantic_scene_builder_isolation_tracks_depth_across_pop_and_reset() {
    semantic_scene_builder actual(0x9604U, 5U), expected(0x9604U, 5U);
    // Every sibling promotion must return its depth on pop, including promotion
    // underneath a SAVE and idempotent promotion while that SAVE stays open.
    for (std::uint32_t i = 0U; i < PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS + 2U; ++i) {
        if (!actual.push_layer(isolation_test_layer()) || !expected.push_layer(isolation_test_layer(true)) ||
            !actual.save() || !expected.save() ||
            !actual.isolate_current_layer() || !actual.isolate_current_layer() ||
            !draw_isolation_test(actual) || !draw_isolation_test(expected) ||
            !actual.restore() || !expected.restore() ||
            !actual.pop_layer() || !expected.pop_layer()) return false;
    }
    if (!equal_closed_isolation_builders(actual, expected)) return false;
    // Reset while an isolated layer and SAVE are open, not just after a fully
    // balanced stream; all scope indices and materialized depth must be cleared.
    if (!actual.push_layer(isolation_test_layer()) || !actual.isolate_current_layer() ||
        !actual.save() || !actual.reset(0x9604U, 6U) || !expected.reset(0x9604U, 6U)) return false;
    if (actual.isolate_current_layer() || actual.last_error() != scene_build_error::unbalanced_stack) return false;
    for (std::uint32_t i = 0U; i < PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS; ++i)
        if (!actual.push_layer(isolation_test_layer()) || !actual.isolate_current_layer() ||
            !actual.isolate_current_layer() || !expected.push_layer(isolation_test_layer(true))) return false;
    if (actual.push_layer(isolation_test_layer(true)) || actual.last_error() != scene_build_error::capacity_exceeded)
        return false;
    if (!draw_isolation_test(actual) || !draw_isolation_test(expected)) return false;
    for (std::uint32_t i = 0U; i < PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS; ++i)
        if (!actual.pop_layer() || !expected.pop_layer()) return false;
    if (!actual.push_layer(isolation_test_layer()) || !actual.isolate_current_layer() ||
        !expected.push_layer(isolation_test_layer(true)) ||
        !actual.pop_layer() || !expected.pop_layer()) return false;
    return equal_closed_isolation_builders(actual, expected);
}

bool semantic_scene_builder_isolation_rejects_historical_depth_atomically() {
    for (const std::uint32_t ancestors : {0U, 3U}) {
        for (const bool at_limit : {false, true}) {
            semantic_scene_builder actual(0x9605U, 7U), expected(0x9605U, 7U);
            const auto children = PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS - ancestors - (at_limit ? 0U : 1U);
            for (std::uint32_t i = 0U; i < ancestors; ++i)
                if (!actual.push_layer(isolation_test_layer(true)) || !expected.push_layer(isolation_test_layer(true)))
                    return false;
            if (!actual.push_layer(isolation_test_layer()) ||
                !expected.push_layer(isolation_test_layer(!at_limit))) return false;
            // The child's peak is historical, not live when parent promotion is
            // requested. A surrounding SAVE must not hide that earlier peak.
            for (auto* builder : {&actual, &expected}) {
                if (!builder->save()) return false;
                for (std::uint32_t i = 0U; i < children; ++i)
                    if (!builder->push_layer(isolation_test_layer(true))) return false;
                if (!draw_isolation_test(*builder)) return false;
                for (std::uint32_t i = 0U; i < children; ++i)
                    if (!builder->pop_layer()) return false;
            }
            if (at_limit) {
                if (actual.isolate_current_layer() || actual.last_error() != scene_build_error::capacity_exceeded)
                    return false;
            } else if (!actual.isolate_current_layer() || !actual.isolate_current_layer()) return false;
            // Repeat a full allowed child peak before closing. A rejected
            // promotion must not have consumed live depth or changed the stack.
            for (auto* builder : {&actual, &expected}) {
                for (std::uint32_t i = 0U; i < children; ++i)
                    if (!builder->push_layer(isolation_test_layer(true))) return false;
                if (!draw_isolation_test(*builder)) return false;
                for (std::uint32_t i = 0U; i < children; ++i)
                    if (!builder->pop_layer()) return false;
                if (!builder->restore() || !builder->pop_layer()) return false;
                for (std::uint32_t i = 0U; i < ancestors; ++i)
                    if (!builder->pop_layer()) return false;
            }
            if (!equal_closed_isolation_builders(actual, expected)) return false;
        }
    }
    return true;
}

static bool copies_outside_clips_atomically(bool retained_source, bool pixel_centers) {
    const std::array pixels{std::byte{0}, std::byte{0}, std::byte{255}, std::byte{255}};
    progpu_native_scene_image_draw image{};
    image.image_width = image.image_height = 1U; image.row_bytes = 4U;
    image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    image.source_rect = image.destination_rect = {0, 0, 1, 1};
    image.transform = semantic_scene_builder::identity_transform();
    image.opacity = 1.0F; image.max_anisotropy = 1U;
    const auto copy = [&](semantic_scene_builder& destination, const auto& draw, bool scoped = true) {
        if (!retained_source) return scoped
            ? destination.copy_image_from_memory_outside_clips(draw, 0U, pixels)
            : destination.copy_image_from_memory(draw, 0U, pixels);
        semantic_scene_builder source(0x95B0U);
        std::uint32_t index{};
        if (!source.add_rgba8_image(1U, 1U, 4U, pixels, index)) return false;
        return scoped ? destination.copy_image_from_builder_outside_clips(std::move(source), index, draw)
            : destination.copy_image_from_builder(std::move(source), index, draw);
    };
    const auto prepare = [&](semantic_scene_builder& builder, unsigned int kind) {
        if (kind == 5U && !builder.set_hit_test_owner(42)) return false;
        auto clip = semantic_scene_builder::identity_state();
        clip.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
        if (pixel_centers) clip.flags |= PROGPU_NATIVE_SCENE_STATE_CLIP_PIXEL_CENTERS;
        clip.clip_rect = {8, 8, 16, 16};
        std::uint32_t index{};
        if (!builder.add_state(clip, index) || !builder.save(index)) return false;
        clip.clip_rect = {12, 10, 8, 8};
        if (kind == 1U) clip.transform.m31 = 2.0F;
        if (kind == 2U) clip.opacity = 0.5F;
        return builder.add_state(clip, index) && builder.save(index, nullptr, false, kind == 3U, false, kind == 4U);
    };
    const auto finish = [](semantic_scene_builder& builder, std::vector<std::byte>& bytes) {
        return builder.restore() && builder.restore() && builder.build(bytes) &&
            scene::validate(bytes.data(), bytes.size()).status == PROGPU_NATIVE_STATUS_SUCCESS;
    };
    for (unsigned int kind = 0U; kind < 6U; ++kind) {
        semantic_scene_builder actual(0x95A0U, 1U), expected(0x95A0U, 1U);
        if (!prepare(actual, kind) || !prepare(expected, kind)) return false;
        auto rejected = image;
        // Fail after scope suspension/upload/layer append, not only preflight.
        if (kind == 0U) rejected.flags = PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX;
        if (copy(actual, rejected)) return false;
        std::vector<std::byte> original, after;
        if (!finish(expected, original) || !finish(actual, after) || after != original) return false;
    }
    semantic_scene_builder builder(0x95A1U, 1U);
    if (!prepare(builder, 0U) || copy(builder, image, false) || !copy(builder, image)) return false;
    std::uint32_t image_index{};
    if (!builder.add_rgba8_image(1U, 1U, 4U, pixels, image_index) ||
        !builder.draw_image(image_index, image, image.destination_rect)) return false;
    std::vector<std::byte> bytes;
    if (!finish(builder, bytes)) return false;
    const auto header = read<progpu_native_scene_header>(bytes, 0U);
    semantic::semantic_state_cursor cursor(bytes.data(), header);
    std::uint32_t draws = 0U;
    for (std::uint32_t i = 0U; i < header.command_count; ++i) {
        const auto command = read<progpu_native_scene_command>(bytes,
            header.command_offset + i * header.command_stride);
        const auto state = cursor.advance(command);
        if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE) continue;
        if (draws == 0U && (state.flags & PROGPU_NATIVE_SCENE_STATE_CLIP_RECT) != 0U) return false;
        if (draws == 1U && ((state.flags & PROGPU_NATIVE_SCENE_STATE_CLIP_RECT) == 0U ||
            ((state.flags & PROGPU_NATIVE_SCENE_STATE_CLIP_PIXEL_CENTERS) != 0U) != pixel_centers ||
            state.clip_rect.x != 12.0F || state.clip_rect.y != 10.0F ||
            state.clip_rect.width != 8.0F || state.clip_rect.height != 8.0F)) return false;
        ++draws;
    }
    if (draws != 2U) return false;
    semantic_scene_builder layered(0x95A2U, 1U), untouched(0x95A2U, 1U);
    progpu_native_scene_layer layer{};
    layer.opacity = 0.5F; layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    layer.mask_resource_index = layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!layered.push_layer(layer) || !untouched.push_layer(layer) ||
        copy(layered, image) ||
        !layered.pop_layer() || !untouched.pop_layer()) return false;
    std::vector<std::byte> before, after;
    return layered.build(after) && untouched.build(before) && before == after;
}

bool semantic_scene_builder_copies_outside_clips_atomically() {
    return copies_outside_clips_atomically(false, false) &&
        copies_outside_clips_atomically(false, true);
}

bool semantic_scene_builder_moves_sources_outside_clips_atomically() {
    return copies_outside_clips_atomically(true, false) &&
        copies_outside_clips_atomically(true, true);
}

bool semantic_scene_builder_append_capacity_is_amortized_and_atomic() {
    using allocator = append_test_allocator<std::uint32_t>;
    using scene_builder_detail::reserve_append;
    allocator::allocations = 0U;
    allocator::limit = 16384U;
    allocator::reject = false;
    {
        std::vector<std::uint32_t, allocator> values;
        reserve_append(values, 0U);
        if (allocator::allocations != 0U) return false;
        for (std::uint32_t index = 0U; index != 4097U; ++index) {
            reserve_append(values, 1U);
            values.push_back(index);
            if (values.capacity() < values.size() ||
                values.capacity() > std::max<std::size_t>(8U, values.size() * 2U))
                return false;
        }
        if (allocator::allocations > 11U) return false;
        for (std::uint32_t index = 0U; index != values.size(); ++index)
            if (values[index] != index) return false;
        const auto capacity = values.capacity();
        allocator::reject = true;
        try {
            reserve_append(values, capacity);
            return false;
        } catch (const std::bad_alloc&) {}
        allocator::reject = false;
        if (values.size() != 4097U || values.capacity() != capacity ||
            values.back() != 4096U) return false;
        try {
            reserve_append(values, std::numeric_limits<std::size_t>::max());
            return false;
        } catch (const std::length_error&) {}
        if (values.size() != 4097U || values.capacity() != capacity) return false;
        // Bulk preflight and subsequent append must not allocate twice.
        reserve_append(values, 6000U);
        const auto allocations = allocator::allocations;
        values.insert(values.end(), 6000U, 7U);
        if (values.size() != 10097U || allocator::allocations != allocations)
            return false;
    }
    allocator::limit = 31U;
    {
        std::vector<std::uint32_t, allocator> values;
        for (std::uint32_t index = 0U; index != allocator::limit; ++index) {
            reserve_append(values, 1U);
            values.push_back(index);
        }
        if (values.capacity() != allocator::limit) return false;
        try {
            reserve_append(values, 1U);
            return false;
        } catch (const std::length_error&) {}
        if (values.size() != 31U || values.back() != 30U) return false;
    }
    allocator::limit = 16384U;

    // Capacity hints and retained capacity after reset cannot change the wire
    // stream, including IDs, source state, payloads or hashes.
    semantic_scene_builder incremental(719U, 2U), preallocated(719U, 2U);
    if (!preallocated.reserve(3072U, 1024U, 0U)) return false;
    const progpu_native_analytic_primitive rectangle{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 0U, 1.0F, 2.0F, 3.0F, 4.0F,
        0.0F, 0.0F, {0.2F, 0.4F, 0.6F, 1.0F},
        semantic_scene_builder::identity_transform()};
    std::vector<std::byte> expected;
    for (auto* builder : {&preallocated, &incremental, &incremental}) {
        if (!builder->reset(719U, 2U)) return false;
        for (std::uint32_t index = 0U; index != 1024U; ++index) {
            if (!builder->save() ||
                !builder->draw_analytic({&rectangle, 1U}, {}, {1.0F, 2.0F, 3.0F, 4.0F}) ||
                !builder->restore()) return false;
        }
        std::vector<std::byte> before, after;
        scene_build_metrics metrics{};
        if (!builder->build(before, &metrics) || metrics.command_count != 3072U ||
            builder->draw_analytic({}, {}, {1.0F, 2.0F, 3.0F, 4.0F}) ||
            !builder->build(after) || before != after) return false;
        if (expected.empty()) expected = before;
        else if (before != expected) return false;
    }
    return true;
}

bool semantic_scene_builder_is_deterministic_and_valid() {
    semantic_scene_builder builder(701U, 4U);
    if (!builder.reserve(6U, 6U, 3072U)) {
        return false;
    }
    std::uint32_t blue = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t amber = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t duplicate_blue = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_solid_brush(
            {0.1F, 0.3F, 0.9F, 1.0F}, 1.0F, blue) ||
        !builder.add_solid_brush(
            {1.0F, 0.5F, 0.1F, 1.0F}, 0.75F, amber) ||
        !builder.add_solid_brush(
            {0.1F, 0.3F, 0.9F, 1.0F}, 1.0F, duplicate_blue) ||
        blue != duplicate_blue || blue == amber) {
        return false;
    }

    auto state = semantic_scene_builder::identity_state();
    state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
    state.transform = {1.0F, 0.0F, 0.0F, 1.0F, 4.0F, 6.0F};
    state.opacity = 0.8F;
    state.clip_rect = {8.0F, 10.0F, 80.0F, 60.0F};
    std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_state(state, state_index) || !builder.save(state_index)) {
        return false;
    }

    const auto identity = semantic_scene_builder::identity_transform();
    const std::array primitives{
        progpu_native_analytic_primitive{
            PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
            0U,
            10.0F,
            12.0F,
            32.0F,
            24.0F,
            0.0F,
            0.0F,
            {1.0F, 1.0F, 1.0F, 1.0F},
            identity},
        progpu_native_analytic_primitive{
            PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE,
            0U,
            48.0F,
            18.0F,
            40.0F,
            30.0F,
            6.0F,
            0.0F,
            {1.0F, 1.0F, 1.0F, 1.0F},
            identity}};
    const std::array brush_indices{blue, amber};
    if (!builder.draw_analytic(
            primitives,
            brush_indices,
            {10.0F, 12.0F, 78.0F, 36.0F})) {
        return false;
    }
    progpu_native_geometry_primitive line{};
    line.kind = PROGPU_NATIVE_GEOMETRY_LINE;
    line.p0 = {12.0F, 54.0F};
    line.p1 = {86.0F, 54.0F};
    line.stroke_thickness = 3.0F;
    line.color = {1.0F, 1.0F, 1.0F, 1.0F};
    line.transform = identity;
    if (!builder.draw_geometry(
            std::span<const progpu_native_geometry_primitive>(&line, 1U),
            std::span<const std::uint32_t>(&amber, 1U),
            {10.0F, 50.0F, 80.0F, 8.0F})) {
        return false;
    }
    const std::array stroke_points{
        progpu_native_point{12.0F, 64.0F},
        progpu_native_point{48.0F, 76.0F},
        progpu_native_point{86.0F, 62.0F}};
    const std::array stroke_doubles{2.0, 1.0};
    progpu_native_scene_stroke stroke{};
    stroke.struct_size = sizeof(stroke);
    stroke.kind = PROGPU_NATIVE_SCENE_STROKE_POLYLINE;
    stroke.point_count = stroke_points.size();
    stroke.dash_interval_count = stroke_doubles.size();
    stroke.color = {1.0F, 1.0F, 1.0F, 1.0F};
    stroke.transform = identity;
    stroke.stroke_thickness = 3.0F;
    stroke.miter_limit = 10.0F;
    stroke.start_cap = PROGPU_NATIVE_STROKE_CAP_ROUND;
    stroke.end_cap = PROGPU_NATIVE_STROKE_CAP_ROUND;
    stroke.line_join = PROGPU_NATIVE_STROKE_JOIN_ROUND;
    stroke.dash_cap = PROGPU_NATIVE_STROKE_CAP_SQUARE;
    if (!builder.draw_strokes(
            std::span<const progpu_native_scene_stroke>(&stroke, 1U),
            stroke_points,
            stroke_doubles,
            std::span<const std::uint32_t>(&blue, 1U),
            {10.0F, 60.0F, 80.0F, 20.0F})) {
        return false;
    }
    const std::array path_segments{
        progpu_native_path_segment{
            {20.0F, 20.0F}, {40.0F, 20.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {40.0F, 20.0F}, {30.0F, 42.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {30.0F, 42.0F}, {20.0F, 20.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {27.0F, 25.0F}, {33.0F, 25.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {33.0F, 25.0F}, {30.0F, 34.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {30.0F, 34.0F}, {27.0F, 25.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const std::array path_boolean_nodes{
        progpu_native_scene_path_boolean_node{
            0U, 3U, 20.0F, 20.0F, 40.0F, 42.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            3U, 3U, 27.0F, 25.0F, 33.0F, 34.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_LEAF, 0U, 0U},
        progpu_native_scene_path_boolean_node{
            0U, 0U, 0.0F, 0.0F, 0.0F, 0.0F,
            PROGPU_NATIVE_FILL_RULE_NON_ZERO,
            PROGPU_NATIVE_PATH_BOOLEAN_DIFFERENCE, 0U, 0U}};
    const progpu_native_scene_path_fill path{
        0U,
        path_segments.size(),
        0U,
        path_boolean_nodes.size(),
        20.0F,
        20.0F,
        40.0F,
        42.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity,
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        4U};
    if (!builder.draw_paths(
            std::span<const progpu_native_scene_path_fill>(&path, 1U),
            path_segments,
            std::span<const std::uint32_t>(&amber, 1U),
            {18.0F, 18.0F, 24.0F, 26.0F},
            PROGPU_NATIVE_SCENE_NO_INDEX,
            path_boolean_nodes) ||
        !builder.restore()) {
        return false;
    }

    std::vector<std::byte> first;
    std::vector<std::byte> second;
    scene_build_metrics metrics{};
    if (!builder.build(first, &metrics) || !builder.build(second) ||
        first != second || metrics.command_count != 6U ||
        metrics.resource_count != 6U || metrics.brush_count != 2U ||
        metrics.maximum_stack_depth != 1U || metrics.arena_bytes == 0U) {
        return false;
    }
    const std::size_t required_size = builder.required_stream_size();
    std::vector<std::byte> caller_owned(
        required_size,
        std::byte{0xA5U});
    std::size_t bytes_written = 0U;
    scene_build_metrics caller_metrics{};
    if (required_size != first.size() ||
        !builder.build_into(caller_owned, bytes_written, &caller_metrics) ||
        bytes_written != required_size || caller_owned != first ||
        caller_metrics.stream_bytes != metrics.stream_bytes ||
        caller_metrics.arena_bytes != metrics.arena_bytes) {
        return false;
    }
    std::size_t rejected_bytes = 1U;
    if (builder.build_into(
            std::span<std::byte>{
            caller_owned.data(), caller_owned.size() - 1U},
            rejected_bytes) ||
        rejected_bytes != 0U ||
        caller_owned != first ||
        builder.last_error() != scene_build_error::capacity_exceeded) {
        return false;
    }

    const auto validated = scene::validate(
        caller_owned.data(),
        bytes_written);
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validated.header.scene_id != 701U ||
        validated.header.generation != 4U ||
        validated.draw_count != 4U ||
        validated.maximum_stack_depth != 1U) {
        return false;
    }

    const auto brush_resource = read<progpu_native_scene_resource>(
        first,
        validated.header.resource_offset);
    const auto state_resource = read<progpu_native_scene_resource>(
        first,
        validated.header.resource_offset +
            sizeof(progpu_native_scene_resource));
    const auto analytic_resource = read<progpu_native_scene_resource>(
        first,
        validated.header.resource_offset +
            2U * sizeof(progpu_native_scene_resource));
    const auto geometry_resource = read<progpu_native_scene_resource>(
        first,
        validated.header.resource_offset +
            3U * sizeof(progpu_native_scene_resource));
    const auto stroke_resource = read<progpu_native_scene_resource>(
        first,
        validated.header.resource_offset +
            4U * sizeof(progpu_native_scene_resource));
    const auto path_resource = read<progpu_native_scene_resource>(
        first,
        validated.header.resource_offset +
            5U * sizeof(progpu_native_scene_resource));
    return brush_resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE &&
        brush_resource.payload_size ==
            2U * sizeof(progpu_native_scene_brush) &&
        state_resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_STATE &&
        analytic_resource.kind ==
            PROGPU_NATIVE_SCENE_RESOURCE_ANALYTIC_BATCH &&
        analytic_resource.payload_size == sizeof(primitives) &&
        geometry_resource.kind ==
            PROGPU_NATIVE_SCENE_RESOURCE_GEOMETRY_BATCH &&
        geometry_resource.payload_size == sizeof(line) &&
        stroke_resource.kind ==
            PROGPU_NATIVE_SCENE_RESOURCE_STROKE_BATCH &&
        stroke_resource.payload_size == sizeof(stroke) &&
        stroke_resource.auxiliary_size ==
            sizeof(stroke_points) + sizeof(stroke_doubles) &&
        path_resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_PATH_BATCH &&
        path_resource.payload_size == sizeof(path) &&
        path_resource.auxiliary_size ==
            sizeof(path_segments) + sizeof(path_boolean_nodes);
}

bool semantic_scene_builder_bounds_composite_only_guidelines() {
    // Unbounded static coordinates survive scene validation, but never NaN or
    // nonfinite coordinates in explicit dynamic-offset resources.
    {
        semantic_scene_builder unbounded(10799U, 1U);
        const double infinity = std::numeric_limits<double>::infinity();
        const std::array anchors{-infinity, 2.25, infinity};
        const std::array offsets{0.0, -0.25, 0.0};
        std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!unbounded.add_guideline_set({}, anchors, index, false, true)) return false;
        float displacement = 1.0F;
        if (!unbounded.try_glyph_guideline_offset(index, 2.25F, 1.0F, displacement) ||
            displacement != -0.25F) return false;
        std::vector<std::byte> bytes;
        if (!unbounded.build(bytes)) return false;
        const auto result = scene::validate(bytes.data(), bytes.size());
        if (result.status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
        const auto record = read<progpu_native_scene_resource>(bytes, result.header.resource_offset);
        const double nan = std::numeric_limits<double>::quiet_NaN();
        std::memcpy(bytes.data() + record.payload_offset + sizeof(progpu_native_scene_guideline_set),
            &nan, sizeof(nan));
        if (scene::validate(bytes.data(), bytes.size()).status == PROGPU_NATIVE_STATUS_SUCCESS ||
            unbounded.add_guideline_set_with_offsets({}, anchors, {}, offsets, index, false, true) ||
            unbounded.add_guideline_set({}, std::array{nan}, index)) return false;
    }
    semantic_scene_builder builder(702U, 1U);
    if (!builder.reserve(2U, 2U, 512U)) {
        return false;
    }
    const std::array guidelines_x{2.25, 18.75};
    const std::array guidelines_y{3.5};
    std::uint32_t guideline_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (builder.add_guideline_set(
            guidelines_x,
            guidelines_y,
            guideline_index) ||
        !builder.add_guideline_set(
            guidelines_x,
            guidelines_y,
            guideline_index,
            true)) {
        return false;
    }
    auto state = semantic_scene_builder::identity_state();
    state.flags = PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET;
    state.guideline_resource_index = guideline_index;
    std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_state(state, state_index) || builder.save(state_index)) {
        return false;
    }
    progpu_native_scene_layer layer{};
    layer.struct_size = sizeof(layer);
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT |
        PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE;
    layer.bounds = {0.0F, 0.0F, 24.0F, 18.0F};
    layer.opacity = 1.0F;
    layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    layer.mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    layer.content_revision = 1U;
    layer.composite_revision = 1U;
    layer.reserved0 = state_index;
    if (!builder.push_layer(layer) || !builder.pop_layer()) {
        return false;
    }
    std::vector<std::byte> stream;
    if (!builder.build(stream)) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }
    const auto guideline_resource = read<progpu_native_scene_resource>(
        stream,
        validated.header.resource_offset + guideline_index *
            validated.header.resource_stride);
    const auto header = read<progpu_native_scene_guideline_set>(
        stream, guideline_resource.payload_offset);
    if (header.flags != PROGPU_NATIVE_SCENE_GUIDELINE_COMPOSITE_ONLY ||
        header.guideline_x_count != 2U ||
        header.guideline_y_count != 1U ||
        read<double>(stream, guideline_resource.payload_offset +
            sizeof(header)) != 2.25 ||
        read<double>(stream, guideline_resource.payload_offset +
            sizeof(header) + sizeof(double)) != 18.75) {
        return false;
    }

    const auto near = [](float actual, float expected) { return std::abs(actual - expected) < 0.0001F; };
    const semantic::semantic_state_cursor cursor(stream.data(), validated.header, 1.0F);
    progpu_native_affine_2d inverse{};
    bool visible = false;
    if (!cursor.try_composite_rectangle_inverse(state, {2.25F, 3.5F, 16.5F, 10.0F}, inverse, visible) ||
        !visible || !near(inverse.m11, 16.5F / 17.0F) || inverse.m22 != 1.0F ||
        !near(2.0F * inverse.m11 + inverse.m31, 2.25F) ||
        !near(19.0F * inverse.m11 + inverse.m31, 18.75F) ||
        !near(4.0F * inverse.m22 + inverse.m32, 3.5F) ||
        !near(14.0F * inverse.m22 + inverse.m32, 13.5F)) return false;
    const auto unchanged_inverse = inverse;
    if (cursor.try_composite_rectangle_inverse(state,
            {std::numeric_limits<float>::infinity(), 0.0F, 1.0F, 1.0F}, inverse, visible) ||
        std::memcmp(&inverse, &unchanged_inverse, sizeof(inverse)) != 0 || !visible) return false;
    for (const float dpi : {1.5F, 2.625F, 3.0F}) {
        const semantic::semantic_state_cursor scaled_cursor(stream.data(), validated.header, dpi);
        if (!scaled_cursor.try_composite_rectangle_inverse(state,
                {2.25F, 3.5F, 16.5F, 10.0F}, inverse, visible) || !visible) return false;
        float left = 2.25F, top = 3.5F, right = 18.75F, bottom = 13.5F;
        scaled_cursor.snap_composite_point(state, left, top);
        scaled_cursor.snap_composite_point(state, right, bottom);
        if (!near(left * inverse.m11 + inverse.m31, 2.25F) ||
            !near(right * inverse.m11 + inverse.m31, 18.75F) ||
            !near(top * inverse.m22 + inverse.m32, 3.5F) ||
            !near(bottom * inverse.m22 + inverse.m32, 13.5F)) return false;
    }
    semantic_scene_builder collapsed(710U, 1U);
    const std::array tiny{0.1, 0.4};
    std::uint32_t collapsed_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!collapsed.add_guideline_set(tiny, tiny, collapsed_index, true)) return false;
    std::vector<std::byte> collapsed_stream;
    if (!collapsed.build(collapsed_stream)) return false;
    const auto collapsed_header = read<progpu_native_scene_header>(collapsed_stream, 0U);
    const semantic::semantic_state_cursor collapsed_cursor(collapsed_stream.data(), collapsed_header, 1.0F);
    auto collapsed_state = state;
    collapsed_state.guideline_resource_index = collapsed_index;
    if (!collapsed_cursor.try_composite_rectangle_inverse(collapsed_state,
            {0.1F, 0.1F, 0.3F, 0.3F}, inverse, visible) || visible) return false;

    semantic_scene_builder per_point(703U, 1U);
    if (!per_point.reserve(2U, 2U, 512U)) {
        return false;
    }
    std::uint32_t per_point_guideline_index =
        PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!per_point.add_guideline_set(
            guidelines_x,
            guidelines_y,
            per_point_guideline_index,
            false,
            true)) {
        return false;
    }
    auto per_point_state = semantic_scene_builder::identity_state();
    per_point_state.flags = PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET;
    per_point_state.guideline_resource_index = per_point_guideline_index;
    std::uint32_t per_point_state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!per_point.add_state(per_point_state, per_point_state_index) ||
        !per_point.save(per_point_state_index) || !per_point.restore()) {
        return false;
    }
    std::vector<std::byte> per_point_stream;
    if (!per_point.build(per_point_stream)) {
        return false;
    }
    const auto per_point_validated = scene::validate(
        per_point_stream.data(), per_point_stream.size());
    if (per_point_validated.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }
    const auto per_point_resource = read<progpu_native_scene_resource>(
        per_point_stream,
        per_point_validated.header.resource_offset +
            per_point_guideline_index *
                per_point_validated.header.resource_stride);
    const auto per_point_header = read<progpu_native_scene_guideline_set>(
        per_point_stream, per_point_resource.payload_offset);
    if (per_point_header.flags !=
        PROGPU_NATIVE_SCENE_GUIDELINE_PER_POINT) {
        return false;
    }

    semantic_scene_builder explicit_builder(704U, 1U);
    const std::array explicit_guidelines_x{2.25};
    const std::array explicit_guidelines_y{3.5};
    const std::array explicit_offsets_x{0.125};
    const std::array explicit_offsets_y{-0.25};
    std::uint32_t explicit_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!explicit_builder.add_guideline_set_with_offsets(
            explicit_guidelines_x,
            explicit_guidelines_y,
            explicit_offsets_x,
            explicit_offsets_y,
            explicit_index)) {
        return false;
    }
    auto explicit_state = semantic_scene_builder::identity_state();
    explicit_state.flags = PROGPU_NATIVE_SCENE_STATE_GUIDELINE_SET;
    explicit_state.guideline_resource_index = explicit_index;
    std::uint32_t explicit_state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!explicit_builder.add_state(explicit_state, explicit_state_index) ||
        !explicit_builder.save(explicit_state_index) ||
        !explicit_builder.restore()) {
        return false;
    }
    progpu_native_point displacement{10.0F, 20.0F};
    if (!explicit_builder.try_uniform_guideline_translation(explicit_index, 2.0F, displacement) ||
        displacement.x != 0.0625F || displacement.y != -0.125F) return false;
    const auto unchanged = displacement;
    float glyph_offset = 7.0F;
    if (!explicit_builder.try_glyph_guideline_offset(explicit_index, 100.0F, 2.0F, glyph_offset) ||
        glyph_offset != -0.25F) return false;
    if (explicit_builder.try_glyph_guideline_offset(explicit_state_index, 0.0F, 1.0F, glyph_offset) ||
        explicit_builder.try_glyph_guideline_offset(explicit_index, 0.0F, 0.0F, glyph_offset) ||
        glyph_offset != -0.25F) return false;
    semantic_scene_builder text_guidelines(710U, 1U);
    std::uint32_t text_index{};
    const std::array text_x{1.25, 19.75};
    const std::array text_y{2.25, 20.75};
    if (!text_guidelines.add_guideline_set(text_x, text_y, text_index, false, true)) return false;
    for (const float origin : {-10.0F, 2.25F, 11.5F, 11.75F, 30.0F}) {
        const float expected = origin <= 11.5F ? -0.25F : 0.25F;
        if (!text_guidelines.try_glyph_guideline_offset(text_index, origin, 1.0F, glyph_offset) ||
            glyph_offset != expected) return false;
    }
    if (!text_guidelines.try_glyph_guideline_offset(text_index, 30.0F, 2.0F, glyph_offset) ||
        glyph_offset != 0.5F) return false;
    if (!text_guidelines.add_guideline_set(text_x, {}, text_index, false, true) ||
        !text_guidelines.try_glyph_guideline_offset(text_index, 30.0F, 1.0F, glyph_offset) ||
        glyph_offset != 0.0F) return false;
    if (per_point.try_uniform_guideline_translation(per_point_guideline_index, 1.0F, displacement) ||
        builder.try_uniform_guideline_translation(guideline_index, 1.0F, displacement) ||
        explicit_builder.try_uniform_guideline_translation(explicit_state_index, 1.0F, displacement) ||
        explicit_builder.try_uniform_guideline_translation(explicit_index, 0.0F, displacement) ||
        displacement.x != unchanged.x || displacement.y != unchanged.y) return false;
    semantic_scene_builder single(709U, 1U);
    const std::array half_negative{-1.5};
    const std::array quarter{2.25};
    std::uint32_t single_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!single.add_guideline_set(half_negative, quarter, single_index) ||
        !single.try_uniform_guideline_translation(single_index, 1.0F, displacement) ||
        displacement.x != 0.5F || displacement.y != -0.25F) return false;
    std::vector<std::byte> explicit_stream;
    if (!explicit_builder.build(explicit_stream)) {
        return false;
    }
    const auto explicit_validated = scene::validate(
        explicit_stream.data(), explicit_stream.size());
    if (explicit_validated.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }
    const semantic::semantic_state_cursor explicit_cursor(explicit_stream.data(), explicit_validated.header, 2.0F);
    if (!explicit_cursor.try_composite_rectangle_inverse(explicit_state,
            {2.0F, 3.0F, 10.0F, 8.0F}, inverse, visible) || !visible ||
        inverse.m11 != 1.0F || inverse.m22 != 1.0F ||
        inverse.m31 != -0.0625F || inverse.m32 != 0.125F) return false;
    const auto explicit_resource = read<progpu_native_scene_resource>(
        explicit_stream,
        explicit_validated.header.resource_offset + explicit_index *
            explicit_validated.header.resource_stride);
    const auto explicit_header = read<progpu_native_scene_guideline_set>(
        explicit_stream, explicit_resource.payload_offset);
    if (explicit_header.flags !=
            PROGPU_NATIVE_SCENE_GUIDELINE_EXPLICIT_OFFSETS ||
        explicit_resource.payload_size != sizeof(explicit_header) +
            4U * sizeof(double) ||
        read<double>(
            explicit_stream,
            explicit_resource.payload_offset + sizeof(explicit_header) +
                2U * sizeof(double)) != 0.125) {
        return false;
    }

    // Typed copies preserve composite/per-point flags and explicit dynamic
    // offsets, while owning destination metadata and independent storage.
    const std::array sources{&builder, &per_point, &explicit_builder};
    const std::array source_indices{guideline_index, per_point_guideline_index, explicit_index};
    for (std::size_t index = 0U; index < sources.size(); ++index) {
        std::vector<std::byte> source_bytes;
        semantic_scene_builder destination(706U, 9U);
        std::uint32_t copied = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!sources[index]->build(source_bytes) ||
            !destination.copy_guideline_set_from(*sources[index], source_indices[index], copied)) return false;
        std::uint32_t duplicate = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!destination.copy_guideline_set_from(destination, copied, duplicate) || duplicate == copied) return false;
        std::vector<std::byte> target_bytes;
        if (!destination.build(target_bytes)) return false;
        const auto source_header = read<progpu_native_scene_header>(source_bytes, 0U);
        const auto target_header = read<progpu_native_scene_header>(target_bytes, 0U);
        const auto original = read<progpu_native_scene_resource>(source_bytes,
            source_header.resource_offset + source_indices[index] * source_header.resource_stride);
        for (const auto target_index : {copied, duplicate}) {
            const auto target = read<progpu_native_scene_resource>(target_bytes,
                target_header.resource_offset + target_index * target_header.resource_stride);
            if (target.kind != PROGPU_NATIVE_SCENE_RESOURCE_GUIDELINE_SET || target.generation != 9U ||
                target.resource_id != target_index + 1U || target.payload_size != original.payload_size ||
                std::memcmp(target_bytes.data() + target.payload_offset,
                    source_bytes.data() + original.payload_offset, original.payload_size) != 0) return false;
        }
        std::uint32_t invalid_index = 0U;
        if (destination.copy_guideline_set_from(explicit_builder, explicit_state_index, invalid_index) ||
            invalid_index != PROGPU_NATIVE_SCENE_NO_INDEX ||
            destination.copy_guideline_set_from(destination, PROGPU_NATIVE_SCENE_NO_INDEX, invalid_index)) return false;
        std::vector<std::byte> after_failure;
        if (!destination.build(after_failure) || after_failure != target_bytes) return false;
        semantic_scene_builder owned(707U, 1U);
        if (!owned.copy_guideline_set_from(destination, copied, duplicate) ||
            !destination.reset(708U, 1U)) return false;
        std::vector<std::byte> after_source_reset;
        if (!owned.build(after_source_reset)) return false;
        const auto owned_header = read<progpu_native_scene_header>(after_source_reset, 0U);
        const auto owned_resource = read<progpu_native_scene_resource>(after_source_reset, owned_header.resource_offset);
        if (std::memcmp(after_source_reset.data() + owned_resource.payload_offset,
                source_bytes.data() + original.payload_offset, original.payload_size) != 0) return false;
    }

    semantic_scene_builder invalid(705U, 1U);
    const std::array unsorted{2.0, 1.0};
    return !invalid.add_guideline_set(
            unsorted, std::span<const double>{}, guideline_index, true) &&
        !invalid.add_guideline_set(
            guidelines_x,
            guidelines_y,
            guideline_index,
            true,
            true) &&
        !invalid.add_guideline_set_with_offsets(
            explicit_guidelines_x,
            explicit_guidelines_y,
            std::span<const double>{},
            explicit_offsets_y,
            guideline_index);
}

bool semantic_scene_builder_records_final_composite_clip() {
    semantic_scene_builder builder(704U, 1U);
    auto clip_state = semantic_scene_builder::identity_state();
    clip_state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
    clip_state.clip_rect = {6.0F, 8.0F, 20.0F, 14.0F};
    std::uint32_t clip_state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_state(clip_state, clip_state_index)) {
        return false;
    }
    progpu_native_scene_layer layer{};
    layer.struct_size = sizeof(layer);
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION |
        PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE;
    layer.opacity = 1.0F;
    layer.blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    layer.mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    layer.reserved0 = clip_state_index;
    if (!builder.push_layer(layer) || !builder.pop_layer()) {
        return false;
    }
    std::vector<std::byte> stream;
    if (!builder.build(stream) ||
        scene::validate(stream.data(), stream.size()).status !=
            PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }

    semantic_scene_builder transformed(705U, 1U);
    auto transformed_state = clip_state;
    transformed_state.transform.m31 = 1.0F;
    std::uint32_t transformed_state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!transformed.add_state(
            transformed_state, transformed_state_index)) {
        return false;
    }
    layer.reserved0 = transformed_state_index;
    if (transformed.push_layer(layer)) {
        return false;
    }

    semantic_scene_builder nonmaterialized(706U, 1U);
    if (!nonmaterialized.add_state(clip_state, clip_state_index)) {
        return false;
    }
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE;
    layer.reserved0 = clip_state_index;
    return !nonmaterialized.push_layer(layer);
}

bool semantic_scene_builder_preserves_shared_path_segments() {
    const std::array segments{
        progpu_native_path_segment{
            {0.0F, 0.0F}, {12.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {12.0F, 0.0F}, {6.0F, 12.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {6.0F, 12.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    auto first = progpu_native_scene_path_fill{};
    first.segment_count = segments.size();
    first.min_x = 0.0F;
    first.min_y = 0.0F;
    first.max_x = 12.0F;
    first.max_y = 12.0F;
    first.color = {1.0F, 1.0F, 1.0F, 1.0F};
    first.transform = semantic_scene_builder::identity_transform();
    first.fill_rule = PROGPU_NATIVE_FILL_RULE_NON_ZERO;
    first.sample_grid = 4U;
    auto second = first;
    second.transform.m31 = 18.0F;
    const std::array paths{first, second};

    semantic_scene_builder builder(702U, 1U);
    if (!builder.reserve(1U, 1U, 1024U) ||
        !builder.draw_paths(
            paths,
            segments,
            {},
            {0.0F, 0.0F, 30.0F, 12.0F})) {
        return false;
    }
    std::vector<std::byte> stream;
    if (!builder.build(stream)) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validated.header.resource_count != 1U || validated.draw_count != 1U) {
        return false;
    }
    const auto resource = read<progpu_native_scene_resource>(
        stream, validated.header.resource_offset);
    const auto stored_first = read<progpu_native_scene_path_fill>(
        stream, resource.payload_offset);
    const auto stored_second = read<progpu_native_scene_path_fill>(
        stream, resource.payload_offset + sizeof(stored_first));
    return resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_PATH_BATCH &&
        resource.payload_size == sizeof(paths) &&
        resource.auxiliary_size == sizeof(segments) &&
        stored_first.segment_offset == 0U &&
        stored_second.segment_offset == 0U &&
        stored_first.segment_count == segments.size() &&
        stored_second.segment_count == segments.size();
}

bool semantic_scene_builder_records_general_brushes() {
    semantic_scene_builder builder(710U, 2U);
    progpu_native_scene_brush linear{};
    linear.type = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT;
    linear.opacity = 0.8F;
    linear.start_point = {0.0F, 0.0F};
    linear.end_point = {100.0F, 0.0F};
    linear.stop_count = 3U;
    linear.coordinate_transform0[0] = 1.0F;
    linear.coordinate_transform1[1] = 1.0F;
    const std::array stops{
        progpu_native_scene_gradient_stop{
            {1.0F, 0.0F, 0.0F, 1.0F}, 0.0F, 0U, 0U, 0U},
        progpu_native_scene_gradient_stop{
            {0.0F, 1.0F, 0.0F, 0.75F}, 0.4F, 0U, 0U, 0U},
        progpu_native_scene_gradient_stop{
            {0.0F, 0.0F, 1.0F, 1.0F}, 1.0F, 0U, 0U, 0U}};
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_brush(linear, stops, brush) || brush != 0U) {
        return false;
    }
    std::uint32_t solid = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_solid_brush(
            {1.0F, 0.0F, 0.0F, 1.0F}, 0.8F, solid) ||
        solid == brush) {
        return false;
    }
    const progpu_native_analytic_primitive primitive{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        0.0F,
        0.0F,
        100.0F,
        20.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        semantic_scene_builder::identity_transform()};
    if (!builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(&primitive, 1U),
            std::span<const std::uint32_t>(&brush, 1U),
            {0.0F, 0.0F, 100.0F, 20.0F})) {
        return false;
    }
    std::vector<std::byte> stream;
    if (!builder.build(stream)) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validated.header.resource_count != 2U) {
        return false;
    }
    const auto resource = read<progpu_native_scene_resource>(
        stream, validated.header.resource_offset);
    const auto stored_linear = read<progpu_native_scene_brush>(
        stream, resource.payload_offset);
    const auto stored_stop = read<progpu_native_scene_gradient_stop>(
        stream, resource.auxiliary_offset + sizeof(stops[0U]));
    if (resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE ||
        resource.payload_size != 2U * sizeof(progpu_native_scene_brush) ||
        resource.auxiliary_size != stops.size() * sizeof(stops[0U]) ||
        stored_linear.stop_offset != 0U ||
        stored_stop.offset != 0.4F || stored_stop.color.g != 1.0F) {
        return false;
    }

    semantic_scene_builder invalid(711U, 1U);
    auto unsorted = stops;
    unsorted[1U].offset = -1.0F;
    unsorted[2U].offset = -2.0F;
    return !invalid.add_brush(linear, unsorted, brush) &&
        invalid.last_error() == scene_build_error::invalid_argument;
}

bool semantic_scene_builder_records_native_svg_layers() {
    constexpr std::string_view xml =
        "<svg><defs><linearGradient id='g'><stop offset='0' "
        "stop-color='red'/><stop offset='1' stop-color='blue'/>"
        "</linearGradient></defs><g id='glyph3' transform='translate(2 3)'>"
        "<path d='M0 0L8 0L0 8Z' fill='url(#g)'/>"
        "<rect x='10' y='0' width='5' height='6' fill='#0f0'/></g></svg>";
    text::svg_glyph_requirements requirements{};
    if (!text::try_get_svg_glyph_requirements(
            xml, 3U, 1000U, requirements) ||
        requirements.layer_count != 2U ||
        requirements.brush_count != 2U) {
        return false;
    }
    std::vector<text::svg_glyph_layer> layers(requirements.layer_count);
    std::vector<progpu_native_path_segment> segments(
        requirements.segment_count);
    std::vector<progpu_native_scene_brush> brushes(
        requirements.brush_count);
    std::vector<progpu_native_scene_gradient_stop> stops(
        requirements.gradient_stop_count);
    if (!text::try_decode_svg_glyph(
            xml, 3U, 1000U, layers, segments, brushes, stops,
            requirements)) {
        return false;
    }

    semantic_scene_builder builder(712U, 1U);
    std::vector<std::uint32_t> registered;
    registered.reserve(brushes.size());
    for (const auto& brush : brushes) {
        if (brush.stop_offset > stops.size() ||
            brush.stop_count > stops.size() - brush.stop_offset) {
            return false;
        }
        std::uint32_t index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!builder.add_brush(
                brush,
                std::span<const progpu_native_scene_gradient_stop>{stops}
                    .subspan(brush.stop_offset, brush.stop_count),
                index)) {
            return false;
        }
        registered.push_back(index);
    }

    std::vector<progpu_native_scene_path_fill> paths;
    std::vector<std::uint32_t> path_brushes;
    paths.reserve(layers.size());
    path_brushes.reserve(layers.size());
    for (const auto& layer : layers) {
        if (layer.brush_index >= registered.size()) {
            return false;
        }
        progpu_native_scene_path_fill path{};
        path.segment_offset = layer.segment_offset;
        path.segment_count = layer.segment_count;
        path.min_x = layer.minimum_x;
        path.min_y = layer.minimum_y;
        path.max_x = layer.maximum_x;
        path.max_y = layer.maximum_y;
        path.color = {1.0F, 1.0F, 1.0F, 1.0F};
        path.transform = layer.transform;
        path.fill_rule = layer.fill_rule;
        path.sample_grid = 8U;
        paths.push_back(path);
        path_brushes.push_back(registered[layer.brush_index]);
    }
    if (!builder.draw_paths(
            paths, segments, path_brushes, {0.0F, 0.0F, 20.0F, 12.0F})) {
        return false;
    }
    std::vector<std::byte> stream;
    if (!builder.build(stream)) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    return validated.status == PROGPU_NATIVE_STATUS_SUCCESS &&
        validated.header.command_count == 1U &&
        validated.header.resource_count == 2U;
}

bool semantic_scene_builder_rejects_invalid_state() {
    semantic_scene_builder builder(702U, 1U);
    auto state = semantic_scene_builder::identity_state();
    state.opacity = 2.0F;
    std::uint32_t index = 0U;
    if (builder.add_state(state, index) ||
        builder.last_error() != scene_build_error::invalid_argument ||
        builder.restore() ||
        builder.last_error() != scene_build_error::unbalanced_stack) {
        return false;
    }
    state.opacity = 1.0F;
    if (!builder.add_state(state, index) || !builder.save(index)) {
        return false;
    }
    std::vector<std::byte> stream{std::byte{0x5a}};
    if (builder.build(stream) ||
        builder.last_error() != scene_build_error::unbalanced_stack ||
        stream != std::vector<std::byte>{std::byte{0x5a}}) return false;

    semantic_scene_builder binary_builder(702U, 2U);
    std::vector<std::byte> before;
    if (!binary_builder.build(before)) return false;
    state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_PIXEL_CENTERS;
    if (binary_builder.add_state(state, index) ||
        index != PROGPU_NATIVE_SCENE_NO_INDEX ||
        !binary_builder.build(stream) || stream != before) return false;
    state.flags |= PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
    state.clip_rect = {1.25F, 2.5F, 8.0F, 4.0F};
    if (!binary_builder.add_state(state, index) ||
        !binary_builder.build(stream) ||
        scene::validate(stream.data(), stream.size()).status != PROGPU_NATIVE_STATUS_SUCCESS)
        return false;
    const auto header = read<progpu_native_scene_header>(stream, 0U);
    const auto resource = read<progpu_native_scene_resource>(stream, header.resource_offset);
    // The raw reader also rejects a required pixel-center flag without a clip,
    // even when the otherwise canonical rectangle is empty.
    state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_PIXEL_CENTERS;
    state.clip_rect = {};
    std::memcpy(stream.data() + resource.payload_offset, &state, sizeof(state));
    return scene::validate(stream.data(), stream.size()).status != PROGPU_NATIVE_STATUS_SUCCESS;
}

bool semantic_scene_builder_reuses_retained_images() {
    semantic_scene_builder builder(703U, 2U);
    constexpr std::array<std::byte, 16U> pixels{
        std::byte{0xff}, std::byte{0x00}, std::byte{0x00}, std::byte{0xff},
        std::byte{0x00}, std::byte{0xff}, std::byte{0x00}, std::byte{0xff},
        std::byte{0x00}, std::byte{0x00}, std::byte{0xff}, std::byte{0xff},
        std::byte{0xff}, std::byte{0xff}, std::byte{0xff}, std::byte{0xff}};
    std::uint32_t image_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_rgba8_image(2U, 2U, 8U, pixels, image_index)) {
        return false;
    }
    progpu_native_scene_image_draw image{};
    image.image_width = 2U;
    image.image_height = 2U;
    image.row_bytes = 8U;
    image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    image.source_rect = {0.0F, 0.0F, 2.0F, 2.0F};
    image.destination_rect = {8.0F, 10.0F, 32.0F, 32.0F};
    image.transform = semantic_scene_builder::identity_transform();
    image.opacity = 1.0F;
    const progpu_native_scene_image_effect effect{
        {}, {}, {}, {}, {},
        {0.0F, 1.0F, 1.0F, 0.0F},
        {0.0F, 0.0F, 0.0F, 1.0F},
        {2.0F, 2.0F, 0.0F, 0.0F},
        {}, {}, {}, {}, {}, {}, {}, {}, {}, {},
        sizeof(progpu_native_scene_image_effect), 0U, 0U, 0U};
    image.flags = PROGPU_NATIVE_SCENE_IMAGE_EFFECT;
    if (!builder.draw_image(
            image_index,
            image,
            {8.0F, 10.0F, 32.0F, 32.0F},
            PROGPU_NATIVE_SCENE_NO_INDEX,
            nullptr,
            nullptr,
            &effect)) {
        return false;
    }
    image.flags = PROGPU_NATIVE_SCENE_IMAGE_COLOR_MATRIX;
    image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_CUBIC;
    image.destination_rect = {48.0F, 10.0F, 32.0F, 32.0F};
    const progpu_native_scene_image_sampling_options sampling{
        sizeof(progpu_native_scene_image_sampling_options),
        0U,
        1.0F / 3.0F,
        1.0F / 3.0F};
    const progpu_native_scene_image_color_matrix matrix{
        sizeof(progpu_native_scene_image_color_matrix),
        0U,
        {1.0F, 0.0F, 0.0F, 0.0F},
        {0.0F, 1.0F, 0.0F, 0.0F},
        {0.0F, 0.0F, 1.0F, 0.0F},
        {0.0F, 0.0F, 0.0F, 1.0F},
        {0.0F, 0.0F, 0.0F, 0.0F},
        {0U, 0U}};
    if (!builder.draw_image(
            image_index,
            image,
            {48.0F, 10.0F, 32.0F, 32.0F},
            PROGPU_NATIVE_SCENE_NO_INDEX,
            &sampling,
            &matrix)) {
        return false;
    }

    std::vector<std::byte> stream;
    scene_build_metrics metrics{};
    if (!builder.build(stream, &metrics) || metrics.command_count != 2U ||
        metrics.resource_count != 1U) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validated.draw_count != 2U) {
        return false;
    }
    const auto resource = read<progpu_native_scene_resource>(
        stream,
        validated.header.resource_offset);
    const auto first_command = read<progpu_native_scene_command>(
        stream,
        validated.header.command_offset);
    const auto second_command = read<progpu_native_scene_command>(
        stream,
        validated.header.command_offset +
            sizeof(progpu_native_scene_command));
    if (resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_IMAGE ||
        resource.payload_size != pixels.size() ||
        first_command.resource_index != 0U ||
        second_command.resource_index != 0U ||
        first_command.payload_size != sizeof(progpu_native_scene_image_draw) +
            sizeof(progpu_native_scene_image_effect) ||
        second_command.payload_size != sizeof(progpu_native_scene_image_draw) +
            sizeof(progpu_native_scene_image_sampling_options) +
            sizeof(progpu_native_scene_image_color_matrix)) {
        return false;
    }

    semantic_scene_builder bgra_builder(7031U, 1U);
    std::uint32_t bgra_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!bgra_builder.add_bgra8_image(
            2U, 2U, 8U, pixels, bgra_index) ||
        bgra_builder.update_rgba8_image(
            bgra_index, 2U, 2U, 8U, pixels, 2U) ||
        bgra_builder.last_error() != scene_build_error::invalid_argument ||
        !bgra_builder.update_bgra8_image(
            bgra_index, 2U, 2U, 8U, pixels, 2U) ||
        !bgra_builder.draw_image(
            bgra_index,
            image,
            {8.0F, 10.0F, 32.0F, 32.0F},
            PROGPU_NATIVE_SCENE_NO_INDEX,
            &sampling,
            &matrix)) {
        return false;
    }
    std::vector<std::byte> bgra_stream;
    if (!bgra_builder.build(bgra_stream)) {
        return false;
    }
    const auto bgra_validation =
        scene::validate(bgra_stream.data(), bgra_stream.size());
    if (bgra_validation.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }
    const auto bgra_resource = read<progpu_native_scene_resource>(
        bgra_stream, bgra_validation.header.resource_offset);
    if (bgra_resource.flags != (PROGPU_NATIVE_SCENE_RECORD_REQUIRED |
            PROGPU_NATIVE_SCENE_IMAGE_BGRA8) ||
        bgra_resource.payload_size != pixels.size()) {
        return false;
    }

    semantic_scene_builder r8_builder(7032U, 1U);
    const std::array<std::byte, 5U> r8_pixels{
        std::byte{0}, std::byte{64}, std::byte{0xee}, std::byte{128}, std::byte{255}};
    std::uint32_t r8_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    auto r8_image = image;
    r8_image.row_bytes = 3U;
    if (!r8_builder.add_r8_image(2U, 2U, 3U, r8_pixels, r8_index) ||
        !r8_builder.draw_image(r8_index, r8_image, {0.0F, 0.0F, 2.0F, 2.0F},
            PROGPU_NATIVE_SCENE_NO_INDEX, &sampling, &matrix)) return false;
    std::vector<std::byte> r8_stream;
    if (!r8_builder.build(r8_stream)) return false;
    const auto r8_validation = scene::validate(r8_stream.data(), r8_stream.size());
    if (r8_validation.status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    auto r8_resource = read<progpu_native_scene_resource>(r8_stream, r8_validation.header.resource_offset);
    if (r8_resource.flags != (PROGPU_NATIVE_SCENE_RECORD_REQUIRED | PROGPU_NATIVE_SCENE_IMAGE_R8) ||
        r8_resource.payload_size != r8_pixels.size() ||
        std::memcmp(r8_stream.data() + r8_resource.payload_offset, r8_pixels.data(), r8_pixels.size()) != 0) return false;
    r8_resource.flags |= PROGPU_NATIVE_SCENE_IMAGE_BGRA8;
    std::memcpy(r8_stream.data() + r8_validation.header.resource_offset, &r8_resource, sizeof(r8_resource));
    if (scene::validate(r8_stream.data(), r8_stream.size()).status == PROGPU_NATIVE_STATUS_SUCCESS ||
        r8_builder.add_r8_image(2U, 2U, 1U, r8_pixels, r8_index) ||
        r8_builder.add_r8_image(2U, 2U, 3U, std::span<const std::byte>(r8_pixels).first(4U), r8_index)) return false;

    semantic_scene_builder pictures(7033U, 1U);
    progpu_native_scene_picture_image picture{};
    picture.struct_size = sizeof(picture);
    picture.width = picture.height = 2U;
    picture.dpi_scale = 1.25F;
    picture.clear_color = {0.25F, 0.5F, 1.0F, 0.75F};
    std::uint32_t picture_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    auto source_scene = bgra_stream;
    auto picture_draw = image;
    picture_draw.flags |= PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED;
    if (!pictures.add_picture_image(picture, source_scene, picture_index) ||
        !pictures.draw_image(picture_index, picture_draw, picture_draw.destination_rect,
            PROGPU_NATIVE_SCENE_NO_INDEX, &sampling, &matrix)) return false;
    source_scene[0] = std::byte{0}; // Builder owns the original nested stream.
    std::vector<std::byte> picture_stream;
    if (!pictures.build(picture_stream)) return false;
    const auto picture_validation = scene::validate(picture_stream.data(), picture_stream.size());
    if (picture_validation.status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    const auto picture_resource = read<progpu_native_scene_resource>(
        picture_stream, picture_validation.header.resource_offset);
    const auto captured_picture = read<progpu_native_scene_picture_image>(picture_stream, picture_resource.payload_offset);
    if (picture_resource.flags != (PROGPU_NATIVE_SCENE_RECORD_REQUIRED | PROGPU_NATIVE_SCENE_IMAGE_PICTURE) ||
        picture_resource.payload_size != sizeof(picture) ||
        picture_resource.auxiliary_size != bgra_stream.size() ||
        std::memcmp(picture_stream.data() + picture_resource.auxiliary_offset,
            bgra_stream.data(), bgra_stream.size()) != 0 ||
        captured_picture.dpi_scale != 1.25F || captured_picture.clear_color.a != 0.75F) return false;
    for (const auto incompatible : {PROGPU_NATIVE_SCENE_IMAGE_R8,
            PROGPU_NATIVE_SCENE_IMAGE_BGRA8, PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE}) {
        auto corrupt = picture_stream;
        auto corrupt_resource = picture_resource;
        corrupt_resource.flags |= incompatible;
        std::memcpy(corrupt.data() + picture_validation.header.resource_offset,
            &corrupt_resource, sizeof(corrupt_resource));
        if (scene::validate(corrupt.data(), corrupt.size()).status == PROGPU_NATIVE_STATUS_SUCCESS) return false;
    }
    auto corrupt_nested = picture_stream;
    corrupt_nested[picture_resource.auxiliary_offset] = std::byte{0};
    if (scene::validate(corrupt_nested.data(), corrupt_nested.size()).status == PROGPU_NATIVE_STATUS_SUCCESS) return false;
    picture_draw.row_bytes = 12U;
    if (pictures.draw_image(picture_index, picture_draw, picture_draw.destination_rect,
            PROGPU_NATIVE_SCENE_NO_INDEX, &sampling, &matrix)) return false;
    picture_draw.row_bytes = 8U;
    picture_draw.flags &= ~PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED;
    if (pictures.draw_image(picture_index, picture_draw, picture_draw.destination_rect,
            PROGPU_NATIVE_SCENE_NO_INDEX, &sampling, &matrix)) return false;
    for (unsigned int invalid_case = 0U; invalid_case < 5U; ++invalid_case) {
        auto bad = picture;
        if (invalid_case == 0U) bad.width = 0U;
        if (invalid_case == 1U) bad.dpi_scale = std::numeric_limits<float>::infinity();
        if (invalid_case == 2U) bad.reserved[2] = 1U;
        if (invalid_case == 3U) bad.clear_color.a = -1.0F;
        if (invalid_case == 4U) bad.flags = 1U;
        if (pictures.add_picture_image(bad, bgra_stream, picture_index)) return false;
    }
    // The optional presentation owns original float axes, never a ratio derived
    // from rounded logical bounds. Uniform payload remains exactly 48 bytes.
    auto axis_picture = picture;
    axis_picture.flags = PROGPU_NATIVE_SCENE_PICTURE_IMAGE_PRESENTATION;
    const progpu_native_scene_presentation axes{sizeof(axes), 0U, 0U, 2U, 2U,
        std::nextafter(1.25F, 2.0F), std::nextafter(1.5F, 2.0F), 0U};
    semantic_scene_builder axis_builder(7034U, 1U);
    std::uint32_t axis_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!axis_builder.add_picture_image(axis_picture, &axes, bgra_stream, axis_index)) return false;
    std::vector<std::byte> axis_stream;
    if (!axis_builder.build(axis_stream)) return false;
    const auto axis_validation = scene::validate(axis_stream.data(), axis_stream.size());
    if (axis_validation.status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    const auto axis_resource = read<progpu_native_scene_resource>(axis_stream, axis_validation.header.resource_offset);
    if (axis_resource.payload_size != sizeof(axis_picture) + sizeof(axes)) return false;
    auto captured_axes = read<progpu_native_scene_presentation>(axis_stream,
        axis_resource.payload_offset + sizeof(axis_picture));
    if (std::memcmp(&captured_axes, &axes, sizeof(axes)) != 0) return false;
    for (unsigned int invalid_case = 0U; invalid_case < 17U; ++invalid_case) {
        auto corrupt = axis_stream;
        auto bad_picture = axis_picture;
        auto bad_axes = axes;
        auto bad_resource = axis_resource;
        if (invalid_case == 0U) bad_picture.flags |= 2U;
        if (invalid_case == 1U) bad_picture.struct_size += 4U;
        if (invalid_case == 2U) bad_picture.flags = 0U; // Unselected trailing suffix.
        if (invalid_case == 3U) bad_resource.payload_size = sizeof(axis_picture);
        if (invalid_case == 4U) --bad_resource.payload_size;
        if (invalid_case == 5U) ++bad_resource.payload_size;
        if (invalid_case == 6U) --bad_axes.struct_size;
        if (invalid_case == 7U) bad_axes.viewport_x = 1U;
        if (invalid_case == 8U) bad_axes.viewport_y = 1U;
        if (invalid_case == 9U) ++bad_axes.viewport_width;
        if (invalid_case == 10U) ++bad_axes.viewport_height;
        if (invalid_case == 11U) bad_axes.reserved = 1U;
        if (invalid_case == 12U) bad_axes.dpi_scale_x = 0.0F;
        if (invalid_case == 13U) bad_axes.dpi_scale_y = std::numeric_limits<float>::quiet_NaN();
        if (invalid_case == 14U) bad_axes.dpi_scale_y = std::numeric_limits<float>::infinity();
        if (invalid_case == 15U) bad_axes.dpi_scale_x = std::numeric_limits<float>::denorm_min();
        if (invalid_case == 16U) bad_axes.dpi_scale_y = -1.0F;
        std::memcpy(corrupt.data() + axis_validation.header.resource_offset, &bad_resource, sizeof(bad_resource));
        std::memcpy(corrupt.data() + axis_resource.payload_offset, &bad_picture, sizeof(bad_picture));
        std::memcpy(corrupt.data() + axis_resource.payload_offset + sizeof(bad_picture), &bad_axes, sizeof(bad_axes));
        auto untouched_picture = picture;
        auto untouched_axes = axes;
        if (scene::validate(corrupt.data(), corrupt.size()).status == PROGPU_NATIVE_STATUS_SUCCESS ||
            semantic::read_semantic_picture_image(corrupt.data() + bad_resource.payload_offset,
                bad_resource.payload_size, untouched_picture, untouched_axes) ||
            std::memcmp(&untouched_picture, &picture, sizeof(picture)) != 0 ||
            std::memcmp(&untouched_axes, &axes, sizeof(axes)) != 0) return false;
    }
    const auto before_axis_size = axis_builder.required_stream_size();
    if (axis_builder.add_picture_image(axis_picture, bgra_stream, axis_index) ||
        axis_index != PROGPU_NATIVE_SCENE_NO_INDEX ||
        axis_builder.add_picture_image(picture, &axes, bgra_stream, axis_index) ||
        axis_builder.required_stream_size() != before_axis_size) return false;
    // Copy/import and full-copy flattening own the complete suffix too.
    semantic_scene_builder imported_axis(7035U, 1U);
    if (!imported_axis.copy_image_resource_from(axis_builder, 0U, axis_index)) return false;
    auto exact_draw = image;
    exact_draw.flags = PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED;
    exact_draw.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    // Full-copy flattening requires the explicit canonical nearest sampler;
    // the generic image above intentionally retains the default-zero spelling.
    exact_draw.max_anisotropy = 1U;
    exact_draw.row_bytes = 8U;
    exact_draw.destination_rect = exact_draw.source_rect = {0.0F, 0.0F, 2.0F, 2.0F};
    exact_draw.transform = semantic_scene_builder::identity_transform();
    exact_draw.opacity = 1.0F;
    semantic_scene_builder full_axis(7036U, 1U);
    scene_full_image_copy full_copy{};
    progpu_native_scene_presentation full_presentation{};
    if (!full_axis.copy_image_from_builder(std::move(imported_axis), axis_index, exact_draw) ||
        !full_axis.try_get_full_image_copy(exact_draw.destination_rect, 2U, 2U, full_copy, full_presentation) ||
        std::memcmp(&full_presentation, &axes, sizeof(axes)) != 0 ||
        full_copy.picture.flags != axis_picture.flags ||
        full_axis.try_get_full_image_copy(exact_draw.destination_rect, 2U, 2U, full_copy) ||
        full_copy.resource_index != PROGPU_NATIVE_SCENE_NO_INDEX) return false;
    auto deep_scene = bgra_stream;
    for (unsigned int depth = 0U; depth <= PROGPU_NATIVE_SCENE_MAX_PICTURE_MASK_DEPTH; ++depth) {
        semantic_scene_builder nested(7040U + depth, 1U);
        if (!nested.add_picture_image(picture, deep_scene, picture_index) || !nested.build(deep_scene)) return false;
    }
    if (scene::validate(deep_scene.data(), deep_scene.size()).status == PROGPU_NATIVE_STATUS_SUCCESS) return false;

    semantic_scene_builder invalid(704U, 1U);
    std::uint32_t invalid_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (invalid.add_rgba8_image(
            2U,
            2U,
            8U,
            std::span<const std::byte>(pixels).first(15U),
            invalid_index) ||
        invalid.last_error() != scene_build_error::invalid_argument) {
        return false;
    }
    if (!invalid.add_rgba8_image(2U, 2U, 8U, pixels, invalid_index)) {
        return false;
    }
    image.image_width = 3U;
    return !invalid.draw_image(
            invalid_index,
            image,
            {0.0F, 0.0F, 10.0F, 10.0F},
            PROGPU_NATIVE_SCENE_NO_INDEX,
            &sampling,
            &matrix) &&
        invalid.last_error() == scene_build_error::invalid_argument;
}

bool semantic_scene_builder_records_image_patch_batches() {
    semantic_scene_builder builder(714U, 1U);
    std::uint32_t image_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_external_image(64U, 32U, image_index)) {
        return false;
    }
    progpu_native_scene_image_draw image{};
    image.flags = PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED |
        PROGPU_NATIVE_SCENE_IMAGE_SNAP_TO_PIXELS;
    image.image_width = 64U;
    image.image_height = 32U;
    image.row_bytes = 256U;
    image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
    image.source_rect = {0.0F, 0.0F, 64.0F, 32.0F};
    image.destination_rect = {1.0F, 1.0F, 1.0F, 1.0F};
    image.transform = semantic_scene_builder::identity_transform();
    image.opacity = 0.75F;
    std::array<progpu_native_scene_image_patch, 3U> patches{};
    for (auto& patch : patches) {
        patch.struct_size = sizeof(patch);
        patch.source_rect = {0.0F, 0.0F, 16.0F, 16.0F};
        patch.destination_rect = {4.0F, 6.0F, 32.0F, 24.0F};
        patch.transform = semantic_scene_builder::identity_transform();
    }
    patches[0].kind = PROGPU_NATIVE_SCENE_IMAGE_PATCH_TEXTURE;
    patches[1].kind = PROGPU_NATIVE_SCENE_IMAGE_PATCH_FIXED_COLOR;
    patches[1].source_rect = {};
    patches[1].color[0] = 1.0F;
    patches[1].color[3] = 0.5F;
    patches[2].kind = PROGPU_NATIVE_SCENE_IMAGE_PATCH_ATLAS_COLOR;
    patches[2].color_blend_mode = 24U;
    patches[2].transform = {1.0F, 0.0F, 0.0F, 1.0F, 8.0F, 3.0F};
    patches[2].color[0] = 0.25F;
    patches[2].color[1] = 0.5F;
    patches[2].color[2] = 0.75F;
    patches[2].color[3] = 1.0F;
    if (!builder.draw_image_patches(
            image_index,
            image,
            patches,
            {4.0F, 6.0F, 72.0F, 48.0F})) {
        return false;
    }

    std::vector<std::byte> stream;
    scene_build_metrics metrics{};
    if (!builder.build(stream, &metrics) || metrics.command_count != 1U ||
        metrics.resource_count != 1U) {
        return false;
    }
    const auto validation = scene::validate(stream.data(), stream.size());
    if (validation.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validation.draw_count != 1U) {
        return false;
    }
    const auto command = read<progpu_native_scene_command>(
        stream, validation.header.command_offset);
    const auto retained_image = read<progpu_native_scene_image_draw>(
        stream, command.payload_offset);
    const auto batch = read<progpu_native_scene_image_patch_batch>(
        stream, command.payload_offset + sizeof(retained_image));
    const auto atlas_patch = read<progpu_native_scene_image_patch>(
        stream,
        command.payload_offset + sizeof(retained_image) + sizeof(batch) +
            2U * sizeof(progpu_native_scene_image_patch));
    if (command.payload_size != sizeof(retained_image) + sizeof(batch) +
            sizeof(patches) ||
        (retained_image.flags & PROGPU_NATIVE_SCENE_IMAGE_PATCH_BATCH) == 0U ||
        batch.struct_size != sizeof(batch) || batch.patch_count != 3U ||
        atlas_patch.kind != PROGPU_NATIVE_SCENE_IMAGE_PATCH_ATLAS_COLOR ||
        atlas_patch.color_blend_mode != 24U ||
        atlas_patch.transform.m31 != 8.0F) {
        return false;
    }

    semantic_scene_builder invalid(715U, 1U);
    if (!invalid.add_external_image(64U, 32U, image_index)) {
        return false;
    }
    image.flags |= PROGPU_NATIVE_SCENE_IMAGE_PATCH_BATCH;
    return !invalid.draw_image(
            image_index, image, {4.0F, 6.0F, 72.0F, 48.0F}) &&
        invalid.last_error() == scene_build_error::invalid_argument;
}

bool semantic_scene_builder_batches_compatible_image_draws() {
    semantic_scene_builder builder(716U, 1U);
    std::uint32_t image_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_external_image(64U, 32U, image_index)) {
        return false;
    }
    progpu_native_scene_image_draw image{};
    image.flags = PROGPU_NATIVE_SCENE_IMAGE_SOURCE_PREMULTIPLIED;
    image.image_width = 64U;
    image.image_height = 32U;
    image.row_bytes = 256U;
    image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
    image.source_rect = {0.0F, 0.0F, 16.0F, 16.0F};
    image.destination_rect = {0.0F, 0.0F, 16.0F, 16.0F};
    image.transform = semantic_scene_builder::identity_transform();
    image.opacity = 0.75F;
    if (!builder.draw_image(
            image_index, image, {0.0F, 0.0F, 16.0F, 16.0F})) {
        return false;
    }
    image.destination_rect.x = 16.0F;
    if (!builder.draw_image(
            image_index, image, {16.0F, 0.0F, 16.0F, 16.0F})) {
        return false;
    }
    image.destination_rect.x = 32.0F;
    if (!builder.draw_image(
            image_index, image, {32.0F, 0.0F, 16.0F, 16.0F})) {
        return false;
    }

    std::vector<std::byte> stream;
    scene_build_metrics metrics{};
    if (!builder.build(stream, &metrics) || metrics.command_count != 1U) {
        return false;
    }
    const auto validation = scene::validate(stream.data(), stream.size());
    if (validation.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validation.draw_count != 1U) {
        return false;
    }
    const auto command = read<progpu_native_scene_command>(
        stream, validation.header.command_offset);
    const auto retained_image = read<progpu_native_scene_image_draw>(
        stream, command.payload_offset);
    const auto batch = read<progpu_native_scene_image_patch_batch>(
        stream, command.payload_offset + sizeof(retained_image));
    const auto third_patch = read<progpu_native_scene_image_patch>(
        stream,
        command.payload_offset + sizeof(retained_image) + sizeof(batch) +
            2U * sizeof(progpu_native_scene_image_patch));
    if ((retained_image.flags &
            PROGPU_NATIVE_SCENE_IMAGE_PATCH_BATCH) == 0U ||
        batch.patch_count != 3U ||
        third_patch.destination_rect.x != 32.0F ||
        command.bounds_x != 0.0F || command.bounds_y != 0.0F ||
        command.bounds_width != 48.0F || command.bounds_height != 16.0F) {
        return false;
    }

    semantic_scene_builder boundaries(717U, 1U);
    std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    auto state = semantic_scene_builder::identity_state();
    if (!boundaries.add_external_image(64U, 32U, image_index) ||
        !boundaries.add_state(state, state_index)) {
        return false;
    }
    image.destination_rect.x = 0.0F;
    if (!boundaries.draw_image(
            image_index, image, {0.0F, 0.0F, 16.0F, 16.0F})) {
        return false;
    }
    image.destination_rect.x = 16.0F;
    if (!boundaries.draw_image(
            image_index,
            image,
            {16.0F, 0.0F, 16.0F, 16.0F},
            state_index)) {
        return false;
    }
    image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    image.destination_rect.x = 32.0F;
    if (!boundaries.draw_image(
            image_index,
            image,
            {32.0F, 0.0F, 16.0F, 16.0F},
            state_index)) {
        return false;
    }
    scene_build_metrics boundary_metrics{};
    return boundaries.build(stream, &boundary_metrics) &&
        boundary_metrics.command_count == 3U;
}

bool semantic_scene_builder_serializes_external_images_pointer_free() {
    semantic_scene_builder builder(713U, 4U);
    std::uint32_t image_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_scene_image_draw image{};
    image.image_width = 64U;
    image.image_height = 32U;
    image.row_bytes = 256U;
    image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
    image.source_rect = {0.0F, 0.0F, 64.0F, 32.0F};
    image.destination_rect = {4.0F, 6.0F, 128.0F, 64.0F};
    image.transform = semantic_scene_builder::identity_transform();
    image.opacity = 1.0F;
    std::vector<std::byte> stream;
    if (!builder.add_external_image(64U, 32U, image_index) ||
        !builder.draw_image(
            image_index, image, {4.0F, 6.0F, 128.0F, 64.0F}) ||
        !builder.build(stream)) {
        return false;
    }
    const auto validation = scene::validate(stream.data(), stream.size());
    if (validation.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }
    const auto resource = read<progpu_native_scene_resource>(
        stream, validation.header.resource_offset);
    return resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_IMAGE &&
        resource.flags == (PROGPU_NATIVE_SCENE_RECORD_REQUIRED |
            PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE) &&
        resource.payload_size == 0U && resource.auxiliary_size == 0U;
}

bool semantic_scene_builder_updates_retained_images_transactionally() {
    semantic_scene_builder builder(704U, 1U);
    constexpr std::array<std::byte, 16U> first_pixels{
        std::byte{0xff}, std::byte{0x00}, std::byte{0x00}, std::byte{0xff},
        std::byte{0x00}, std::byte{0xff}, std::byte{0x00}, std::byte{0xff},
        std::byte{0x00}, std::byte{0x00}, std::byte{0xff}, std::byte{0xff},
        std::byte{0xff}, std::byte{0xff}, std::byte{0xff}, std::byte{0xff}};
    constexpr std::array<std::byte, 16U> second_pixels{
        std::byte{0xff}, std::byte{0xff}, std::byte{0x00}, std::byte{0xff},
        std::byte{0x00}, std::byte{0xff}, std::byte{0xff}, std::byte{0xff},
        std::byte{0xff}, std::byte{0x00}, std::byte{0xff}, std::byte{0xff},
        std::byte{0x20}, std::byte{0x40}, std::byte{0x80}, std::byte{0xff}};
    std::uint32_t image_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_rgba8_image(
            2U, 2U, 8U, first_pixels, image_index) ||
        !builder.set_resource_identity(image_index, 100U, 1U)) {
        return false;
    }
    progpu_native_scene_image_draw image{};
    image.image_width = 2U;
    image.image_height = 2U;
    image.row_bytes = 8U;
    image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    image.source_rect = {0.0F, 0.0F, 2.0F, 2.0F};
    image.destination_rect = {0.0F, 0.0F, 20.0F, 20.0F};
    image.transform = semantic_scene_builder::identity_transform();
    image.opacity = 1.0F;
    std::vector<std::byte> first;
    if (!builder.draw_image(
            image_index, image, {0.0F, 0.0F, 20.0F, 20.0F}) ||
        !builder.build(first) || !builder.advance_generation(2U) ||
        builder.advance_generation(2U) ||
        builder.last_error() != scene_build_error::invalid_argument ||
        builder.update_rgba8_image(
            image_index, 3U, 2U, 8U, second_pixels, 2U) ||
        builder.last_error() != scene_build_error::invalid_argument ||
        !builder.update_rgba8_image(
            image_index, 2U, 2U, 8U, second_pixels, 2U)) {
        return false;
    }
    std::vector<std::byte> second;
    if (!builder.build(second)) {
        return false;
    }
    const auto first_validation = scene::validate(first.data(), first.size());
    const auto second_validation =
        scene::validate(second.data(), second.size());
    if (first_validation.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        second_validation.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        first_validation.header.generation != 1U ||
        second_validation.header.generation != 2U) {
        return false;
    }
    const auto first_resource = read<progpu_native_scene_resource>(
        first,
        first_validation.header.resource_offset);
    const auto second_resource = read<progpu_native_scene_resource>(
        second,
        second_validation.header.resource_offset);
    return first_resource.resource_id == second_resource.resource_id &&
        first_resource.generation == 1U &&
        second_resource.generation == 2U &&
        std::memcmp(
            second.data() + second_resource.payload_offset,
            second_pixels.data(),
            second_pixels.size()) == 0;
}

bool semantic_scene_builder_records_styled_glyph_runs() {
    semantic_scene_builder builder(705U, 6U);
    const std::array segments{
        progpu_native_path_segment{
            {0.0F, 0.0F}, {16.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {16.0F, 0.0F}, {16.0F, 20.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {16.0F, 20.0F}, {0.0F, 20.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {0.0F, 20.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const progpu_native_scene_glyph_outline outline{
        0U,
        segments.size(),
        0.0F,
        0.0F,
        16.0F,
        20.0F,
        1.0F,
        0.25F};
    std::uint32_t glyph_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_glyph_outlines(
            std::span<const progpu_native_scene_glyph_outline>(&outline, 1U),
            segments,
            glyph_resource)) {
        return false;
    }
    const progpu_native_scene_text_style style{
        {0.9F, 0.8F, 0.2F, 1.0F},
        PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE,
        0U,
        0U,
        0U};
    const progpu_native_scene_text_style alternate_style{
        {0.2F, 0.6F, 0.9F, 1.0F},
        PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE,
        0U,
        0U,
        0U};
    std::uint32_t style_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t duplicate_style = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t alternate_style_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_text_style(style, style_index) ||
        !builder.add_text_style(style, duplicate_style) ||
        !builder.add_text_style(alternate_style, alternate_style_index) ||
        style_index != duplicate_style ||
        style_index == alternate_style_index) {
        return false;
    }
    const std::array glyphs{
        progpu_native_positioned_glyph{
            0U,
            0U,
            {24.0F, 32.0F},
            {1.0F, 0.0F},
            {0.0F, 1.0F},
            {1.0F, 1.0F, 1.0F, 1.0F},
            1.0F,
            0.0F,
            0.0F,
            0.0F},
        progpu_native_positioned_glyph{
            0U,
            0U,
            {48.0F, 32.0F},
            {1.0F, 0.0F},
            {0.0F, 1.0F},
            {1.0F, 1.0F, 1.0F, 1.0F},
            1.0F,
            0.5F,
            0.1F,
            0.0F}};
    if (!builder.draw_glyph_run(
            glyph_resource,
            glyphs,
            {24.0F, 32.0F, 40.0F, 20.0F},
            PROGPU_NATIVE_SCENE_NO_INDEX,
            style_index)) {
        return false;
    }
    std::vector<std::byte> stream;
    scene_build_metrics metrics{};
    if (!builder.build(stream, &metrics) || metrics.command_count != 1U ||
        metrics.resource_count != 2U || metrics.text_style_count != 2U) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validated.draw_count != 1U) {
        return false;
    }
    const auto glyph_record = read<progpu_native_scene_resource>(
        stream,
        validated.header.resource_offset);
    const auto style_record = read<progpu_native_scene_resource>(
        stream,
        validated.header.resource_offset +
            sizeof(progpu_native_scene_resource));
    const auto command = read<progpu_native_scene_command>(
        stream,
        validated.header.command_offset);
    if (!(glyph_record.kind == PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN &&
        glyph_record.payload_size == sizeof(outline) &&
        glyph_record.auxiliary_size == sizeof(segments) &&
        style_record.kind ==
            PROGPU_NATIVE_SCENE_RESOURCE_TEXT_STYLE_TABLE &&
        style_record.payload_size == sizeof(style) * 2U &&
        (command.flags & PROGPU_NATIVE_SCENE_GLYPH_STYLED) != 0U &&
        command.payload_size == sizeof(progpu_native_scene_glyph_draw) +
            sizeof(glyphs))) {
        return false;
    }

    const auto original_hashes = semantic::compute_content_hashes(
        stream.data(), validated.header);
    auto style_changed = stream;
    auto changed_style = style_record;
    ++changed_style.generation;
    std::memcpy(
        style_changed.data() + validated.header.resource_offset +
            validated.header.resource_stride,
        &changed_style,
        sizeof(changed_style));
    const auto changed_hashes = semantic::compute_content_hashes(
        style_changed.data(), validated.header);
    if (!(changed_hashes.text_style != original_hashes.text_style &&
        changed_hashes.glyph != original_hashes.glyph)) {
        return false;
    }

    auto glyph_position_changed = stream;
    auto positioned_glyph = read<progpu_native_positioned_glyph>(
        glyph_position_changed,
        command.payload_offset + sizeof(progpu_native_scene_glyph_draw));
    positioned_glyph.position.x += 3.0F;
    std::memcpy(
        glyph_position_changed.data() + command.payload_offset +
            sizeof(progpu_native_scene_glyph_draw),
        &positioned_glyph,
        sizeof(positioned_glyph));
    const auto positioned_hashes = semantic::compute_content_hashes(
        glyph_position_changed.data(), validated.header);
    if (!(positioned_hashes.text_style == original_hashes.text_style &&
        positioned_hashes.glyph != original_hashes.glyph)) {
        return false;
    }

    auto style_mapping_changed = stream;
    auto glyph_draw = read<progpu_native_scene_glyph_draw>(
        style_mapping_changed, command.payload_offset);
    glyph_draw.style_index = alternate_style_index;
    std::memcpy(
        style_mapping_changed.data() + command.payload_offset,
        &glyph_draw,
        sizeof(glyph_draw));
    const auto mapping_hashes = semantic::compute_content_hashes(
        style_mapping_changed.data(), validated.header);
    return mapping_hashes.text_style != original_hashes.text_style &&
        mapping_hashes.glyph != original_hashes.glyph;
}

bool semantic_mapped_layers_preserve_bounded_copy_contract() {
    progpu_native_scene_layer layer{};
    layer.struct_size = sizeof(layer);
    layer.mask_resource_index = layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS | PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    layer.bounds = {1, 2, 5, 4};
    for (const auto opaque : {false, true}) {
        layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS | PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION |
            (opaque ? static_cast<std::uint32_t>(PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA) : 0U);
        for (const auto blend : {PROGPU_NATIVE_BLEND_SRC, PROGPU_NATIVE_BLEND_SRC_OVER}) {
            layer.blend_mode = blend;
            for (const float opacity : {0.0F, 0.5F, 1.0F}) {
                layer.opacity = opacity;
                if (semantic::supports_mapped_semantic_layer(layer) !=
                    (!opaque || blend == PROGPU_NATIVE_BLEND_SRC_OVER)) return false;
            }
        }
    }
    layer.flags &= ~PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA;
    const auto original = layer;
    for (const auto flag : std::array<std::uint32_t, 7U>{PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT,
            PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE, PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE,
            PROGPU_NATIVE_SCENE_LAYER_BACKDROP, PROGPU_NATIVE_SCENE_LAYER_CACHE_SHARED,
            PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE, 0x80000000U}) {
        layer = original;
        layer.flags |= static_cast<std::uint32_t>(flag);
        if (semantic::supports_mapped_semantic_layer(layer)) return false;
        layer.flags |= PROGPU_NATIVE_SCENE_LAYER_IGNORE_ALPHA;
        if (semantic::supports_mapped_semantic_layer(layer)) return false;
    }
    layer = original;
    layer.mask_resource_index = 0U;
    if (semantic::supports_mapped_semantic_layer(layer)) return false;
    layer = original;
    layer.effect_resource_index = 0U;
    if (semantic::supports_mapped_semantic_layer(layer)) return false;
    layer = original;
    layer.blend_mode = PROGPU_NATIVE_BLEND_MULTIPLY;
    if (semantic::supports_mapped_semantic_layer(layer)) return false;

    semantic_scene_builder builder(0x94B9U, 1U);
    layer = original;
    if (!builder.push_layer(layer)) return false;
    layer.blend_mode = PROGPU_NATIVE_BLEND_SRC;
    layer.bounds = {2, 3, 2, 2};
    if (!builder.push_layer(layer) || !builder.pop_layer() || !builder.pop_layer()) return false;
    std::vector<std::byte> stream;
    if (!builder.build(stream)) return false;
    const auto header = read<progpu_native_scene_header>(stream, 0U);
    const progpu_native_scene_presentation presentation{sizeof(presentation), 3U, 5U, 24U, 24U, 2.0F, 3.0F, 0U};
    semantic::semantic_layer_target_cursor cursor(stream.data(), 32U, 32U, presentation);
    constexpr std::array<semantic::scissor, 4U> expected{{
        {5U, 11U, 10U, 12U, true}, {7U, 14U, 4U, 6U, true},
        {5U, 11U, 10U, 12U, true}, {0U, 0U, 32U, 32U, true}}};
    if (header.command_count != expected.size()) return false;
    for (std::uint32_t index = 0U; index < expected.size(); ++index) {
        const auto command = read<progpu_native_scene_command>(stream, header.command_offset + index * header.command_stride);
        const auto actual = cursor.advance(command);
        const auto& want = expected[index];
        if (actual.x != want.x || actual.y != want.y || actual.width != want.width ||
            actual.height != want.height || actual.drawable != want.drawable) return false;
        const auto current_presentation = cursor.current_presentation();
        if (std::memcmp(&current_presentation, &presentation, sizeof(presentation)) != 0) return false;
    }
    return true;
}

bool semantic_linear_byte_opacity_is_explicit_and_atomic() {
    auto layer = semantic::semantic_default_layer();
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_LINEAR_BYTE_OPACITY;
    layer.opacity = 0.5F;
    semantic_scene_builder builder(0x94F8U, 1U);
    std::vector<std::byte> before;
    if (!semantic::is_valid_semantic_layer(layer) ||
        !semantic::supports_mapped_semantic_layer(layer) ||
        !builder.push_layer(layer) || !builder.pop_layer() || !builder.build(before)) return false;
    const auto header = read<progpu_native_scene_header>(before, 0U);
    const auto command = read<progpu_native_scene_command>(before, header.command_offset);
    const auto retained = read<progpu_native_scene_layer>(before, command.payload_offset);
    if (retained.flags != layer.flags || retained.opacity != layer.opacity ||
        scene::validate(before.data(), before.size()).status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    for (unsigned defect = 0U; defect < 8U; ++defect) {
        auto invalid = layer;
        if (defect == 0U) invalid.blend_mode = PROGPU_NATIVE_BLEND_SRC;
        if (defect == 1U) invalid.flags |= PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT;
        if (defect == 2U) invalid.flags |= PROGPU_NATIVE_SCENE_LAYER_BACKDROP;
        if (defect == 3U) invalid.flags |= PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE;
        if (defect == 4U) invalid.effect_resource_index = 0U;
        if (defect == 5U) invalid.content_revision = 1U;
        if (defect == 6U) invalid.composite_revision = 1U;
        if (defect == 7U) invalid.flags |= 0x80000000U;
        auto corrupt = before;
        std::memcpy(corrupt.data() + command.payload_offset, &invalid, sizeof(invalid));
        if (semantic::is_valid_semantic_layer(invalid) || builder.push_layer(invalid) ||
            scene::validate(corrupt.data(), corrupt.size()).status == PROGPU_NATIVE_STATUS_SUCCESS) return false;
        std::vector<std::byte> after;
        if (!builder.build(after) || after != before) return false;
    }
    return true;
}

bool semantic_perspective_layer_is_explicit_and_atomic() {
    static_assert(sizeof(progpu_native_scene_perspective_composite) == 56U);
    progpu_native_scene_perspective_composite perspective{};
    perspective.struct_size = sizeof(perspective);
    perspective.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
    perspective.m11 = 0.8F;
    perspective.m12 = 0.0F;
    perspective.m13 = 0.002F;
    perspective.m21 = 0.0F;
    perspective.m22 = 1.0F;
    perspective.m23 = 0.0F;
    perspective.m31 = 10.0F;
    perspective.m32 = 20.0F;
    perspective.m33 = 1.0F;
    if (!semantic::is_valid_semantic_perspective_composite(perspective)) return false;

    semantic_scene_builder builder(0x94FAU, 1U);
    std::uint32_t persp_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_perspective_composite(perspective, persp_index) ||
        persp_index == PROGPU_NATIVE_SCENE_NO_INDEX) {
        return false;
    }
    auto clip_state = semantic_scene_builder::identity_state();
    clip_state.flags = PROGPU_NATIVE_SCENE_STATE_CLIP_RECT;
    clip_state.clip_rect = {0.0F, 0.0F, 128.0F, 128.0F};
    std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_state(clip_state, state_index)) return false;

    std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_solid_brush({1.0F, 0.0F, 0.0F, 1.0F}, 1.0F, brush_index)) return false;
    progpu_native_analytic_primitive prim{};
    prim.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
    prim.width = 10.0F;
    prim.height = 10.0F;
    prim.color = {1.0F, 1.0F, 1.0F, 1.0F};
    prim.transform = semantic_scene_builder::identity_transform();

    auto layer = semantic::semantic_default_layer();
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE |
        PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE;
    layer.bounds = {0.0F, 0.0F, 64.0F, 48.0F};
    layer.reserved0 = state_index;
    layer.reserved1 = persp_index;
    std::vector<std::byte> before;
    if (!semantic::is_valid_semantic_layer(layer) ||
        !scene::layer_requires_materialization(layer) ||
        semantic::supports_mapped_semantic_layer(layer) ||
        !builder.push_layer(layer) ||
        !builder.draw_analytic({&prim, 1U}, {&brush_index, 1U}, {0.0F, 0.0F, 10.0F, 10.0F}) ||
        !builder.pop_layer() || !builder.build(before)) {
        return false;
    }
    const auto validated = scene::validate(before.data(), before.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    const auto hashes_before = semantic::compute_content_hashes(before.data(), validated.header);

    // Local-domain target cursor allocates zero-origin local extent.
    const progpu_native_scene_presentation presentation{
        sizeof(presentation), 4U, 6U, 200U, 160U, 2.0F, 2.0F, 0U};
    semantic::semantic_layer_target_cursor cursor(before.data(), 256U, 256U, presentation);
    const auto push_cmd = read<progpu_native_scene_command>(before, validated.header.command_offset);
    const auto local_extent = cursor.advance(push_cmd);
    if (local_extent.x != 0U || local_extent.y != 0U ||
        local_extent.width != 128U || local_extent.height != 96U || !local_extent.drawable) {
        return false;
    }

    // Mutating perspective matrix changes content hash.
    auto changed_perspective = perspective;
    changed_perspective.m13 = 0.004F;
    semantic_scene_builder changed_builder(0x94FAU, 2U);
    std::uint32_t changed_persp = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t changed_state = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t changed_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!changed_builder.add_perspective_composite(changed_perspective, changed_persp) ||
        !changed_builder.add_state(clip_state, changed_state) ||
        !changed_builder.add_solid_brush({1.0F, 0.0F, 0.0F, 1.0F}, 1.0F, changed_brush)) {
        return false;
    }
    auto changed_layer = layer;
    changed_layer.reserved0 = changed_state;
    changed_layer.reserved1 = changed_persp;
    std::vector<std::byte> changed_stream;
    if (!changed_builder.push_layer(changed_layer) ||
        !changed_builder.draw_analytic({&prim, 1U}, {&changed_brush, 1U}, {0.0F, 0.0F, 10.0F, 10.0F}) ||
        !changed_builder.pop_layer() ||
        !changed_builder.build(changed_stream)) {
        return false;
    }
    const auto changed_val = scene::validate(changed_stream.data(), changed_stream.size());
    if (changed_val.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        semantic::compute_content_hashes(changed_stream.data(), changed_val.header).analytic ==
            hashes_before.analytic) {
        return false;
    }

    // Invalid perspective composite resources are rejected atomically.
    for (unsigned defect = 0U; defect < 5U; ++defect) {
        auto bad = perspective;
        if (defect == 0U) bad.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_CUBIC;
        if (defect == 1U) bad.flags = 1U;
        if (defect == 2U) bad.reserved = 1U;
        if (defect == 3U) bad.reserved0 = 1U;
        if (defect == 4U) bad.m13 = std::numeric_limits<float>::quiet_NaN();
        std::uint32_t bad_index = 0U;
        if (semantic::is_valid_semantic_perspective_composite(bad) ||
            builder.add_perspective_composite(bad, bad_index)) {
            return false;
        }
    }

    // Invalid perspective layer descriptors are rejected atomically.
    for (unsigned defect = 0U; defect < 9U; ++defect) {
        auto bad = layer;
        if (defect == 0U) bad.flags &= ~PROGPU_NATIVE_SCENE_LAYER_BOUNDS;
        if (defect == 1U) bad.bounds.x = 1.0F;
        if (defect == 2U) bad.bounds.width = 0.0F;
        if (defect == 3U) bad.blend_mode = PROGPU_NATIVE_BLEND_MULTIPLY;
        if (defect == 4U) bad.flags |= PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT;
        if (defect == 5U) bad.flags |= PROGPU_NATIVE_SCENE_LAYER_BACKDROP;
        if (defect == 6U) bad.content_revision = 1U;
        if (defect == 7U) bad.reserved1 = state_index; // wrong resource kind
        if (defect == 8U) bad.reserved1 = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (builder.push_layer(bad)) return false;
        std::vector<std::byte> after;
        if (!builder.build(after) || after != before) return false;
    }

    // Geometry helper: full quad (6 verts), clipped pentagon (9 verts), clipped triangle (3 verts),
    // behind-camera (0 verts), and scale invariance.
    std::array<vector_vertex, 9U> tris{};
    std::uint32_t count = 0U;
    if (!try_write_perspective_layer_triangles(tris, count, 100.0F, 100.0F, 1.0F, 1.0F,
            100U, 100U, 128U, 128U, perspective, 1.0F, false, -32.0F) ||
        count != 6U) {
        return false;
    }
    auto scaled = perspective;
    scaled.m11 *= 2.0F; scaled.m12 *= 2.0F; scaled.m13 *= 2.0F;
    scaled.m21 *= 2.0F; scaled.m22 *= 2.0F; scaled.m23 *= 2.0F;
    scaled.m31 *= 2.0F; scaled.m32 *= 2.0F; scaled.m33 *= 2.0F;
    std::array<vector_vertex, 9U> scaled_tris{};
    std::uint32_t scaled_count = 0U;
    if (!try_write_perspective_layer_triangles(scaled_tris, scaled_count, 100.0F, 100.0F, 1.0F, 1.0F,
            100U, 100U, 128U, 128U, scaled, 1.0F, false, -32.0F) ||
        scaled_count != 6U) {
        return false;
    }
    for (std::uint32_t i = 0U; i < 6U; ++i) {
        if (std::abs(tris[i].position[0] - scaled_tris[i].position[0]) > 1e-4F ||
            std::abs(tris[i].position[1] - scaled_tris[i].position[1]) > 1e-4F ||
            std::abs(tris[i].shape_type - scaled_tris[i].shape_type) > 1e-4F) {
            return false;
        }
    }
    // 1 corner behind camera: w(0,0)=1, w(100,0)=0.2, w(0,100)=0.2, w(100,100)=-0.6 -> pentagon (9 verts).
    auto pent = perspective;
    pent.m13 = -0.008F; pent.m23 = -0.008F; pent.m33 = 1.0F;
    if (!try_write_perspective_layer_triangles(tris, count, 100.0F, 100.0F, 1.0F, 1.0F,
            100U, 100U, 128U, 128U, pent, 1.0F, false, -32.0F) ||
        count != 9U) {
        return false;
    }
    // 3 corners behind camera: w(0,0)=1, others <= -0.5 -> triangle (3 verts).
    auto tri = perspective;
    tri.m13 = -0.015F; tri.m23 = -0.015F; tri.m33 = 1.0F;
    if (!try_write_perspective_layer_triangles(tris, count, 100.0F, 100.0F, 1.0F, 1.0F,
            100U, 100U, 128U, 128U, tri, 1.0F, false, -32.0F) ||
        count != 3U) {
        return false;
    }
    // All corners behind camera: w < 0 everywhere -> 0 verts.
    auto behind = perspective;
    behind.m13 = 0.0F; behind.m23 = 0.0F; behind.m33 = -1.0F;
    if (!try_write_perspective_layer_triangles(tris, count, 100.0F, 100.0F, 1.0F, 1.0F,
            100U, 100U, 128U, 128U, behind, 1.0F, false, -32.0F) ||
        count != 0U) {
        return false;
    }
    return true;
}

bool semantic_aliased_composite_bounds_preserve_pixel_centers() {
    auto layer = semantic::semantic_default_layer();
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS | PROGPU_NATIVE_SCENE_LAYER_ALIASED_COMPOSITE_BOUNDS;
    layer.bounds = {12.75F, 14.75F, 11.0F, 11.0F};
    layer.blend_mode = PROGPU_NATIVE_BLEND_SRC;
    if (!semantic::is_valid_semantic_layer(layer) || !semantic::supports_mapped_semantic_layer(layer)) return false;
    semantic_scene_builder builder(0x94F7U, 1U);
    std::vector<std::byte> bytes;
    if (!builder.push_layer(layer) || !builder.pop_layer() || !builder.build(bytes)) return false;
    const auto validated = scene::validate(bytes.data(), bytes.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    const auto command = read<progpu_native_scene_command>(bytes, validated.header.command_offset);
    const auto retained = read<progpu_native_scene_layer>(bytes, command.payload_offset);
    if (std::memcmp(&retained, &layer, sizeof(layer)) != 0) return false;
    const auto rejects = [&](const progpu_native_scene_layer& invalid, bool check_builder = true) {
        if (semantic::is_valid_semantic_layer(invalid) || semantic::supports_mapped_semantic_layer(invalid)) return false;
        auto changed = bytes;
        std::memcpy(changed.data() + command.payload_offset, &invalid, sizeof(invalid));
        if (scene::validate(changed.data(), changed.size()).status == PROGPU_NATIVE_STATUS_SUCCESS) return false;
        // Builder normalizes its reserved fields, while the raw wire validator
        // must reject them. Other rejected calls may not alter earlier bytes.
        if (check_builder && builder.push_layer(invalid)) return false;
        std::vector<std::byte> after;
        return builder.build(after) && after == bytes;
    };
    for (const auto flag : std::array<std::uint32_t, 10U>{PROGPU_NATIVE_SCENE_LAYER_BACKDROP,
            PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION, PROGPU_NATIVE_SCENE_LAYER_CACHE_CONTENT,
            PROGPU_NATIVE_SCENE_LAYER_CACHE_LOCAL_SPACE, PROGPU_NATIVE_SCENE_LAYER_CACHE_NEAREST,
            PROGPU_NATIVE_SCENE_LAYER_CACHE_FANT, PROGPU_NATIVE_SCENE_LAYER_COMPOSITE_STATE,
            PROGPU_NATIVE_SCENE_LAYER_CACHE_TILE, PROGPU_NATIVE_SCENE_LAYER_CACHE_SHARED, 0x80000000U}) {
        auto invalid = layer;
        invalid.flags |= flag;
        if (!rejects(invalid)) return false;
    }
    auto invalid = layer;
    invalid.flags &= ~PROGPU_NATIVE_SCENE_LAYER_BOUNDS;
    if (!rejects(invalid)) return false;
    for (const auto blend : {PROGPU_NATIVE_BLEND_SRC_OVER, PROGPU_NATIVE_BLEND_CLEAR, PROGPU_NATIVE_BLEND_MULTIPLY}) {
        invalid = layer; invalid.blend_mode = blend;
        if (!rejects(invalid)) return false;
    }
    for (const auto opacity : {0.0F, 0.5F}) {
        invalid = layer; invalid.opacity = opacity;
        if (!rejects(invalid)) return false;
    }
    invalid = layer; invalid.mask_resource_index = 0U;
    if (!rejects(invalid)) return false;
    invalid = layer; invalid.effect_resource_index = 0U;
    if (!rejects(invalid)) return false;
    invalid = layer; invalid.content_revision = 1U;
    if (!rejects(invalid)) return false;
    invalid = layer; invalid.composite_revision = 1U;
    if (!rejects(invalid)) return false;
    invalid = layer; invalid.reserved0 = 1U;
    if (!rejects(invalid, false)) return false;
    invalid = layer; invalid.reserved1 = 1U;
    if (!rejects(invalid, false)) return false;

    const progpu_native_scene_presentation unit{sizeof(unit), 0U, 0U, 64U, 64U, 1.0F, 1.0F, 0U};
    const semantic::scissor full{0U, 0U, 64U, 64U, true};
    const auto equal = [](const semantic::scissor& actual, const semantic::scissor& expected) {
        return actual.x == expected.x && actual.y == expected.y && actual.width == expected.width &&
            actual.height == expected.height && actual.drawable == expected.drawable;
    };
    const auto covers = [&](progpu_native_image_rect bounds, semantic::scissor expected) {
        return equal(semantic::resolve_semantic_aliased_composite_scissor(bounds, full, unit), expected);
    };
    // Allocation remains outward rounded. The new final scissor alone excludes
    // the transparent border that previously erased the prior red pixel.
    if (!equal(semantic::resolve_semantic_layer_scissor(layer, 64U, 64U, unit), {12U, 14U, 12U, 12U, true}) ||
        !covers(layer.bounds, {13U, 15U, 11U, 11U, true}) ||
        !covers({12, 14, 12, 12}, {12U, 14U, 12U, 12U, true}) ||
        !covers({0.5F, 0.5F, 1, 1}, {0U, 0U, 1U, 1U, true}) ||
        !covers({-2.75F, -1.25F, 4, 3}, {0U, 0U, 1U, 2U, true}) ||
        !covers({0.75F, 0.75F, 0.125F, 0.125F}, {0U, 0U, 0U, 0U, false}) ||
        !covers({64.5F, 2, 3, 3}, {0U, 0U, 0U, 0U, false})) return false;
    const float below = std::nextafter(0.5F, 0.0F), above = std::nextafter(0.5F, 1.0F);
    if (!covers({below, below, 0.25F, 0.25F}, {0U, 0U, 1U, 1U, true}) ||
        !covers({above, above, 0.25F, 0.25F}, {0U, 0U, 0U, 0U, false}) ||
        !covers({0, 0, below, below}, {0U, 0U, 0U, 0U, false}) ||
        !covers({0, 0, above, above}, {0U, 0U, 1U, 1U, true})) return false;
    const progpu_native_scene_presentation mapped{sizeof(mapped), 3U, 5U, 24U, 24U, 2.0F, 3.0F, 0U};
    const semantic::scissor nested{5U, 9U, 7U, 8U, true};
    return equal(semantic::resolve_semantic_aliased_composite_scissor({1.375F, 2.25F, 5, 4}, nested, mapped),
        {1U, 3U, 6U, 5U, true}) &&
        equal(semantic::resolve_semantic_aliased_composite_scissor({-100, -100, 200, 200}, full, mapped),
            {3U, 5U, 24U, 24U, true});
}

bool semantic_scene_content_hashes_preserve_scene_ownership() {
    semantic_scene_builder white(0x9490U, 1U), red(0x91F0U, 1U);
    const auto record = [](semantic_scene_builder& builder, progpu_native_color color) {
        std::uint32_t brush{};
        progpu_native_analytic_primitive rectangle{};
        rectangle.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
        rectangle.width = rectangle.height = 8.0F;
        rectangle.color = {1, 1, 1, 1};
        rectangle.transform = semantic_scene_builder::identity_transform();
        return builder.add_solid_brush(color, 1.0F, brush) &&
            builder.draw_analytic({&rectangle, 1U}, {&brush, 1U}, {0, 0, 8, 8});
    };
    std::vector<std::byte> white_bytes, red_bytes, next_bytes;
    if (!record(white, {1, 1, 1, 1}) || !record(red, {1, 0, 0, 0.5F}) ||
        !white.build(white_bytes) || !red.build(red_bytes)) return false;
    const auto white_header = read<progpu_native_scene_header>(white_bytes, 0U);
    const auto red_header = read<progpu_native_scene_header>(red_bytes, 0U);
    if (white_bytes.size() != red_bytes.size() || white_header.scene_id == red_header.scene_id ||
        white_header.generation != red_header.generation || white_header.resource_count != red_header.resource_count ||
        std::memcmp(white_bytes.data() + white_header.resource_offset, red_bytes.data() + red_header.resource_offset,
            red_header.resource_count * red_header.resource_stride) != 0 ||
        std::memcmp(white_bytes.data() + white_header.command_offset, red_bytes.data() + red_header.command_offset,
            red_header.command_count * red_header.command_stride) != 0) return false;
    const auto fields = [](const semantic::semantic_content_hashes& value) {
        return std::array{value.brush, value.text_style, value.analytic, value.path,
            value.glyph, value.image, value.three_d, value.hit_test};
    };
    const auto white_hashes = fields(semantic::compute_content_hashes(white_bytes.data(), white_header));
    const auto red_hashes = fields(semantic::compute_content_hashes(red_bytes.data(), red_header));
    for (std::size_t index = 0U; index < white_hashes.size(); ++index)
        if (white_hashes[index] == red_hashes[index]) return false;
    // Resource identity remains independent of the owner's frame generation.
    if (!red.advance_generation(2U) || !red.build(next_bytes)) return false;
    const auto next_header = read<progpu_native_scene_header>(next_bytes, 0U);
    if (fields(semantic::compute_content_hashes(next_bytes.data(), next_header)) != red_hashes ||
        fields(semantic::compute_content_hashes(red_bytes.data(), red_header)) != red_hashes) return false;
    if (semantic::picture_capture_changes_resource_scope(red_bytes.data(), red_header, red_bytes.data(), red_header) ||
        semantic::picture_capture_changes_resource_scope(red_bytes.data(), red_header, next_bytes.data(), next_header) ||
        !semantic::picture_capture_changes_resource_scope(white_bytes.data(), white_header, red_bytes.data(), red_header)) return false;
    // Changing payload bytes while retaining one owner's resource generation
    // is still an invalid public update, not a new cache identity shortcut.
    std::uint32_t error{};
    auto same_owner = white_header;
    same_owner.scene_id = red_header.scene_id;
    if (scene::generations_do_not_regress(red_bytes.data(), red_header, white_bytes.data(), same_owner, error) ||
        !semantic::picture_capture_changes_resource_scope(red_bytes.data(), red_header, white_bytes.data(), same_owner))
        return false;
    const auto scoped = fields(semantic::compute_content_hashes(white_bytes.data(), same_owner, 1U));
    for (std::size_t index = 0U; index < scoped.size(); ++index)
        if (scoped[index] == red_hashes[index]) return false;
    // Byte-identical warm replay in the private namespace retains every family.
    return scoped == fields(semantic::compute_content_hashes(white_bytes.data(), same_owner, 1U)) &&
        scoped != fields(semantic::compute_content_hashes(white_bytes.data(), same_owner, 2U));
}

bool semantic_scene_content_hashes_normalize_resource_ordinals() {
    const std::array segments{
        progpu_native_path_segment{
            {0.0F, 0.0F}, {12.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {12.0F, 0.0F}, {12.0F, 16.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {12.0F, 16.0F}, {0.0F, 16.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {0.0F, 16.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const progpu_native_scene_glyph_outline outline{
        0U,
        segments.size(),
        0.0F,
        0.0F,
        12.0F,
        16.0F,
        1.0F,
        0.0F};
    const progpu_native_scene_text_style style{
        {0.4F, 0.7F, 0.9F, 1.0F},
        PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE,
        0U,
        0U,
        0U};
    const progpu_native_positioned_glyph glyph{
        0U,
        0U,
        {20.0F, 24.0F},
        {1.0F, 0.0F},
        {0.0F, 1.0F},
        {1.0F, 1.0F, 1.0F, 1.0F},
        1.0F,
        0.0F,
        0.0F,
        0.0F};
    constexpr std::array<std::byte, 4U> pixel{
        std::byte{0x20},
        std::byte{0x40},
        std::byte{0x80},
        std::byte{0xff}};
    const auto build = [&](bool insert_unrelated_image,
                           std::vector<std::byte>& stream) {
        semantic_scene_builder builder(706U, 1U);
        if (insert_unrelated_image) {
            std::uint32_t image_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
            if (!builder.add_rgba8_image(
                    1U, 1U, 4U, pixel, image_resource) ||
                !builder.set_resource_identity(
                    image_resource, 5U, 1U)) {
                return false;
            }
        }
        std::uint32_t glyph_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
        std::uint32_t style_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!builder.add_glyph_outlines(
                std::span<const progpu_native_scene_glyph_outline>(
                    &outline, 1U),
                segments,
                glyph_resource) ||
            !builder.set_resource_identity(glyph_resource, 10U, 1U) ||
            !builder.add_text_style(style, style_index)) {
            return false;
        }
        const std::uint32_t style_resource = glyph_resource + 1U;
        return builder.set_resource_identity(style_resource, 20U, 1U) &&
            builder.draw_glyph_run(
                glyph_resource,
                std::span<const progpu_native_positioned_glyph>(&glyph, 1U),
                {20.0F, 24.0F, 12.0F, 16.0F},
                PROGPU_NATIVE_SCENE_NO_INDEX,
                style_index) &&
            builder.build(stream);
    };

    std::vector<std::byte> original;
    std::vector<std::byte> shifted;
    if (!build(false, original) || !build(true, shifted)) {
        return false;
    }
    const auto original_validation = scene::validate(
        original.data(), original.size());
    const auto shifted_validation = scene::validate(
        shifted.data(), shifted.size());
    if (original_validation.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        shifted_validation.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }
    const auto original_hashes = semantic::compute_content_hashes(
        original.data(), original_validation.header);
    const auto shifted_hashes = semantic::compute_content_hashes(
        shifted.data(), shifted_validation.header);
    if (!(original_hashes.text_style == shifted_hashes.text_style &&
        original_hashes.glyph == shifted_hashes.glyph &&
        original_hashes.image != shifted_hashes.image)) {
        return false;
    }

    const progpu_native_analytic_primitive primitive{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        4.0F,
        6.0F,
        18.0F,
        14.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        semantic_scene_builder::identity_transform()};
    const auto build_analytic = [&](bool insert_unrelated_image,
                                    std::vector<std::byte>& stream) {
        semantic_scene_builder builder(707U, 1U);
        const std::uint32_t shift = insert_unrelated_image ? 1U : 0U;
        if (insert_unrelated_image) {
            std::uint32_t image_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
            if (!builder.add_rgba8_image(
                    1U, 1U, 4U, pixel, image_resource) ||
                !builder.set_resource_identity(
                    image_resource, 5U, 1U)) {
                return false;
            }
        }
        std::uint32_t brush_index = PROGPU_NATIVE_SCENE_NO_INDEX;
        if (!builder.add_solid_brush(
                {0.3F, 0.6F, 0.8F, 1.0F},
                1.0F,
                brush_index) ||
            !builder.draw_analytic(
                std::span<const progpu_native_analytic_primitive>(
                    &primitive, 1U),
                std::span<const std::uint32_t>(&brush_index, 1U),
                {4.0F, 6.0F, 18.0F, 14.0F}) ||
            !builder.set_resource_identity(shift, 10U, 1U) ||
            !builder.set_resource_identity(shift + 1U, 20U, 1U)) {
            return false;
        }
        return builder.build(stream);
    };

    std::vector<std::byte> original_analytic;
    std::vector<std::byte> shifted_analytic;
    if (!build_analytic(false, original_analytic) ||
        !build_analytic(true, shifted_analytic)) {
        return false;
    }
    const auto original_analytic_validation = scene::validate(
        original_analytic.data(), original_analytic.size());
    const auto shifted_analytic_validation = scene::validate(
        shifted_analytic.data(), shifted_analytic.size());
    if (original_analytic_validation.status !=
            PROGPU_NATIVE_STATUS_SUCCESS ||
        shifted_analytic_validation.status !=
            PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }
    const auto original_analytic_hashes =
        semantic::compute_content_hashes(
            original_analytic.data(),
            original_analytic_validation.header);
    const auto shifted_analytic_hashes =
        semantic::compute_content_hashes(
            shifted_analytic.data(),
            shifted_analytic_validation.header);
    return original_analytic_hashes.brush ==
            shifted_analytic_hashes.brush &&
        original_analytic_hashes.analytic ==
            shifted_analytic_hashes.analytic &&
        original_analytic_hashes.image !=
            shifted_analytic_hashes.image;
}

bool semantic_scene_builder_shares_glyph_segments_across_raster_sizes() {
    semantic_scene_builder builder(709U, 1U);
    const std::array segments{
        progpu_native_path_segment{
            {0.0F, 0.0F}, {12.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {12.0F, 0.0F}, {12.0F, 18.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {12.0F, 18.0F}, {0.0F, 18.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {0.0F, 18.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const std::array outlines{
        progpu_native_scene_glyph_outline{
            0U, segments.size(), 0.0F, 0.0F, 12.0F, 18.0F,
            0.75F, 0.0F},
        progpu_native_scene_glyph_outline{
            0U, segments.size(), 0.0F, 0.0F, 12.0F, 18.0F,
            1.5F, 0.0F}};
    std::uint32_t resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_glyph_outlines(outlines, segments, resource_index) ||
        resource_index != 0U) {
        return false;
    }
    std::vector<std::byte> stream;
    if (!builder.build(stream)) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }
    const auto resource = read<progpu_native_scene_resource>(
        stream, validated.header.resource_offset);
    return resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN &&
        resource.payload_size == sizeof(outlines) &&
        resource.auxiliary_size == sizeof(segments);
}

bool semantic_scene_builder_records_keyed_glyph_runs() {
    semantic_scene_builder builder(713U, 3U);
    std::vector<std::byte> empty;
    if (!builder.build(empty)) return false;
    const std::array keys{
        progpu_native_scene_glyph_key{{41U, 7U, 0U}, 1.0F, 0.0F},
        progpu_native_scene_glyph_key{{41U, 9U, 2U}, 1.5F, 0.75F}};
    std::uint32_t resource = 77U;
    // A key table is not empty and every key is valid; a refused table leaves
    // the scene as it was.
    if (builder.add_glyph_keys({}, resource) ||
        builder.last_error() != scene_build_error::invalid_argument ||
        resource != PROGPU_NATIVE_SCENE_NO_INDEX) return false;
    for (unsigned variant = 0U; variant < 7U; ++variant) {
        auto bad = keys;
        switch (variant) {
            case 0U: bad[1].raster_scale = 0.0F; break;
            case 1U: bad[1].raster_scale = -1.0F; break;
            case 2U: bad[1].raster_scale = std::numeric_limits<float>::infinity(); break;
            case 3U: bad[1].raster_scale = std::numeric_limits<float>::quiet_NaN(); break;
            case 4U: bad[1].subpixel_x = 0.1F; break;
            case 5U: bad[1].subpixel_x = -0.0F; break;
            case 6U: bad[1].subpixel_x = 1.0F; break;
        }
        if (builder.add_glyph_keys(bad, resource) ||
            builder.last_error() != scene_build_error::invalid_argument) return false;
        std::vector<std::byte> unchanged;
        if (!builder.build(unchanged) || unchanged != empty) return false;
    }
    if (!builder.add_glyph_keys(keys, resource) || resource != 0U) return false;

    const auto glyph_at = [](std::uint32_t outline, float x) {
        return progpu_native_positioned_glyph{
            outline, 0U, {x, 32.0F}, {1.0F, 0.0F}, {0.0F, 1.0F},
            {1.0F, 1.0F, 1.0F, 1.0F}, 1.0F, 0.0F, 0.0F, 0.0F};
    };
    // A positioned glyph indexes the key table.
    const std::array outside{glyph_at(0U, 24.0F), glyph_at(2U, 48.0F)};
    if (builder.draw_glyph_run(resource, outside, {24.0F, 12.0F, 40.0F, 20.0F}) ||
        builder.last_error() != scene_build_error::invalid_argument) return false;
    // The RGB transport reads the outlines of its own resource.
    const progpu_native_scene_rgb_glyph_draw rgb{sizeof(rgb), 1U,
        PROGPU_NATIVE_RGB_GLYPH_FULL_PIXEL_BOX_8X8, 1U, 1, 0, 1, 1.0F, 0U, 0U};
    const std::array rgb_tiles{
        progpu_native_scene_rgb_glyph_tile{0U, 8U, 8U, 0U, -1, -5, 1, 0.0F, 3, 5, {1, 0, 0, 1}}};
    if (builder.draw_rgb_glyph_run(resource, rgb, rgb_tiles, {0, 0, 32, 32}) ||
        builder.last_error() != scene_build_error::invalid_argument) return false;
    const std::array glyphs{glyph_at(0U, 24.0F), glyph_at(1U, 48.0F), glyph_at(0U, 60.0F)};
    if (!builder.draw_glyph_run(resource, glyphs, {24.0F, 12.0F, 52.0F, 20.0F})) return false;

    std::vector<std::byte> stream;
    scene_build_metrics metrics{};
    if (!builder.build(stream, &metrics) || metrics.command_count != 1U ||
        metrics.resource_count != 1U) return false;
    const auto valid = scene::validate(stream.data(), stream.size());
    if (valid.status != PROGPU_NATIVE_STATUS_SUCCESS || valid.draw_count != 1U) return false;
    const auto record_offset = valid.header.resource_offset;
    const auto record = read<progpu_native_scene_resource>(stream, record_offset);
    if (record.kind != PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN ||
        record.flags != (PROGPU_NATIVE_SCENE_RECORD_REQUIRED |
            PROGPU_NATIVE_SCENE_GLYPH_OUTLINE_KEYS) ||
        record.payload_size != sizeof(keys) || record.auxiliary_size != 0U ||
        std::memcmp(stream.data() + record.payload_offset, keys.data(), sizeof(keys)) != 0) {
        return false;
    }
    const auto command = read<progpu_native_scene_command>(stream, valid.header.command_offset);
    if (command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN) return false;

    // The stream rules hold without the builder: a key table is whole keys and
    // nothing else, each key is valid, and it is not a color bitmap table.
    for (unsigned variant = 0U; variant < 7U; ++variant) {
        auto corrupt = stream;
        auto bad_record = record;
        auto bad_key = keys[1];
        switch (variant) {
            case 0U: bad_record.flags |= PROGPU_NATIVE_SCENE_COLOR_GLYPH_BITMAPS; break;
            case 1U: bad_record.payload_size -= 4U; break;
            case 2U: bad_record.payload_size = 0U; break;
            case 3U:
                bad_record.auxiliary_offset = record.payload_offset;
                bad_record.auxiliary_size = 8U;
                break;
            case 4U: bad_key.raster_scale = 0.0F; break;
            case 5U: bad_key.subpixel_x = -0.0F; break;
            case 6U: bad_key.subpixel_x = 0.3F; break;
        }
        std::memcpy(corrupt.data() + record_offset, &bad_record, sizeof(bad_record));
        std::memcpy(corrupt.data() + record.payload_offset + sizeof(bad_key),
            &bad_key, sizeof(bad_key));
        if (scene::validate(corrupt.data(), corrupt.size()).status ==
                PROGPU_NATIVE_STATUS_SUCCESS) return false;
    }
    // The flag belongs to glyph resources.
    {
        semantic_scene_builder other(714U, 1U);
        std::uint32_t mask = PROGPU_NATIVE_SCENE_NO_INDEX;
        std::vector<std::byte> mask_stream;
        if (!other.add_axis_aligned_clip_mask({0.0F, 0.0F, 8.0F, 8.0F}, mask) ||
            !other.build(mask_stream)) return false;
        const auto mask_valid = scene::validate(mask_stream.data(), mask_stream.size());
        if (mask_valid.status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
        auto mask_record = read<progpu_native_scene_resource>(
            mask_stream, mask_valid.header.resource_offset);
        mask_record.flags |= PROGPU_NATIVE_SCENE_GLYPH_OUTLINE_KEYS;
        std::memcpy(mask_stream.data() + mask_valid.header.resource_offset,
            &mask_record, sizeof(mask_record));
        if (scene::validate(mask_stream.data(), mask_stream.size()).status ==
                PROGPU_NATIVE_STATUS_SUCCESS) return false;
    }
    return true;
}

bool semantic_scene_builder_records_native_shaped_runs() {
    semantic_scene_builder builder(711U, 2U);
    const std::array segments{
        progpu_native_path_segment{
            {0.0F, 0.0F}, {8.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {8.0F, 0.0F}, {8.0F, 12.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {8.0F, 12.0F}, {0.0F, 12.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {0.0F, 12.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const progpu_native_scene_glyph_outline outline{
        0U, segments.size(), 0.0F, 0.0F, 8.0F, 12.0F, 1.0F, 0.0F};
    std::uint32_t glyph_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_glyph_outlines(
            std::span<const progpu_native_scene_glyph_outline>(&outline, 1U),
            segments,
            glyph_resource)) {
        return false;
    }

    const std::array shaped{
        text::shaping_glyph{5U, 0x41U, 0, text::shaping_glyph_flags::none,
            10, 0, 0, 0},
        text::shaping_glyph{7U, 0x42U, 1, text::shaping_glyph_flags::none,
            10, 0, 0, 0}};
    const std::array positioned{
        text::positioned_text_glyph{
            0U, 5U, 0, 12.0F, 20.0F, 10.0F, 0.0F},
        text::positioned_text_glyph{
            1U, 7U, 1, 22.0F, 20.0F, 10.0F, 0.0F}};
    std::array<progpu_native_positioned_glyph, 2U> conversion{};
    std::array<std::uint32_t, 8U> glyph_to_outline{};
    const shaped_text_scene_options options{
        {1.25F, 0.0F},
        {0.0F, 1.25F},
        {0.2F, 0.7F, 1.0F, 0.9F},
        0.8F,
        0.25F,
        0.1F};
    if (!builder.draw_shaped_text_run(
            glyph_resource,
            shaped,
            positioned,
            conversion,
            options,
            {10.0F, 8.0F, 24.0F, 16.0F},
            glyph_to_outline)) {
        return false;
    }
    if (conversion[0U].outline_index != 0U ||
        conversion[1U].outline_index != 0U ||
        conversion[0U].position.x != 12.0F ||
        conversion[1U].position.x != 22.0F ||
        conversion[0U].basis_x.x != 1.25F ||
        conversion[0U].color.a != 0.9F ||
        conversion[0U].atlas_to_logical_scale != 0.8F) {
        return false;
    }

    std::vector<std::byte> stream;
    if (!builder.build(stream)) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validated.draw_count != 1U) {
        return false;
    }
    const auto command = read<progpu_native_scene_command>(
        stream, validated.header.command_offset);
    const auto first = read<progpu_native_positioned_glyph>(
        stream, command.payload_offset);
    return command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN &&
        command.payload_size == sizeof(conversion) &&
        first.position.x == 12.0F && first.bold_offset == 0.25F;
}

bool semantic_scene_builder_records_color_bitmap_glyphs() {
    semantic_scene_builder builder(707U, 8U);
    constexpr std::array<std::byte, 32U> pixels{
        std::byte{0xff}, std::byte{0x20}, std::byte{0x40}, std::byte{0xff},
        std::byte{0x20}, std::byte{0xe0}, std::byte{0x80}, std::byte{0xff},
        std::byte{0x20}, std::byte{0xe0}, std::byte{0x80}, std::byte{0xff},
        std::byte{0xff}, std::byte{0x20}, std::byte{0x40}, std::byte{0xff},
        std::byte{0x20}, std::byte{0x40}, std::byte{0xff}, std::byte{0xff},
        std::byte{0xf0}, std::byte{0xc0}, std::byte{0x20}, std::byte{0xff},
        std::byte{0xf0}, std::byte{0xc0}, std::byte{0x20}, std::byte{0xff},
        std::byte{0x20}, std::byte{0x40}, std::byte{0xff}, std::byte{0xff}};
    const std::array bitmaps{
        progpu_native_scene_color_glyph_bitmap{
            0U, 2U, 2U, 8U, 0U,
            -1.0F, 2.0F, 18.0F, 20.0F, 0U, 0U},
        progpu_native_scene_color_glyph_bitmap{
            16U, 2U, 2U, 8U, 0U,
            1.0F, 1.0F, 16.0F, 18.0F, 0U, 0U}};
    std::uint32_t resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_color_glyph_bitmaps(
            bitmaps,
            pixels,
            resource_index)) {
        return false;
    }
    const std::array glyphs{
        progpu_native_positioned_glyph{
            0U, 0U, {20.0F, 30.0F}, {1.0F, 0.0F}, {0.0F, 1.0F},
            {1.0F, 1.0F, 1.0F, 1.0F}, 1.0F, 0.0F, 0.0F, 0.0F},
        progpu_native_positioned_glyph{
            1U, 0U, {44.0F, 30.0F}, {1.0F, 0.0F}, {0.0F, 1.0F},
            {1.0F, 1.0F, 1.0F, 0.75F}, 1.0F, 0.0F, 0.0F, 0.0F}};
    if (!builder.draw_glyph_run(
            resource_index,
            glyphs,
            {18.0F, 10.0F, 44.0F, 22.0F})) {
        return false;
    }
    std::vector<std::byte> stream;
    if (!builder.build(stream)) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validated.draw_count != 1U) {
        return false;
    }
    const auto resource = read<progpu_native_scene_resource>(
        stream,
        validated.header.resource_offset);
    const auto command = read<progpu_native_scene_command>(
        stream,
        validated.header.command_offset);
    auto invalid_bitmap = bitmaps[1U];
    invalid_bitmap.pixel_offset = pixels.size();
    semantic_scene_builder invalid(708U, 1U);
    std::uint32_t invalid_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    return resource.kind == PROGPU_NATIVE_SCENE_RESOURCE_GLYPH_RUN &&
        (resource.flags & PROGPU_NATIVE_SCENE_COLOR_GLYPH_BITMAPS) != 0U &&
        resource.payload_size == sizeof(bitmaps) &&
        resource.auxiliary_size == pixels.size() &&
        command.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_GLYPH_RUN &&
        command.payload_size == sizeof(glyphs) &&
        !invalid.add_color_glyph_bitmaps(
            std::span<const progpu_native_scene_color_glyph_bitmap>(
                &invalid_bitmap,
                1U),
            pixels,
            invalid_index) &&
        invalid.last_error() == scene_build_error::invalid_argument;
}

bool semantic_scene_builder_records_layers_masks_and_effects() {
    semantic_scene_builder builder(706U, 7U);
    if (!builder.reserve(3U, 9U, 4096U)) {
        return false;
    }
    const auto identity = semantic_scene_builder::identity_transform();
    progpu_native_scene_layer_mask left{};
    left.bounds = {4.0F, 4.0F, 56.0F, 48.0F};
    left.transform = identity;
    left.corner_radii_x[0] = 6.0F;
    left.corner_radii_x[1] = 6.0F;
    left.corner_radii_x[2] = 6.0F;
    left.corner_radii_x[3] = 6.0F;
    left.corner_radii_y[0] = 6.0F;
    left.corner_radii_y[1] = 6.0F;
    left.corner_radii_y[2] = 6.0F;
    left.corner_radii_y[3] = 6.0F;
    left.opacity = 1.0F;
    auto right = left;
    right.bounds = {20.0F, 8.0F, 56.0F, 48.0F};
    right.transform.m31 = 2.0F;

    std::uint32_t rounded_mask = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t coverage_mask = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t chain_mask = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t vector_mask = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t geometry_mask = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_rounded_rectangle_mask(left, rounded_mask)) {
        return false;
    }
    progpu_native_scene_layer_coverage_mask coverage{};
    coverage.width = 4U;
    coverage.height = 4U;
    coverage.row_bytes = 4U;
    coverage.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR;
    coverage.bounds = {0.0F, 0.0F, 4.0F, 4.0F};
    coverage.transform = {16.0F, 0.0F, 0.0F, 12.0F, 4.0F, 4.0F};
    coverage.opacity = 0.75F;
    const std::array<std::byte, 16U> coverage_bytes{
        std::byte{0x00}, std::byte{0x40}, std::byte{0x80}, std::byte{0xff},
        std::byte{0x40}, std::byte{0x80}, std::byte{0xff}, std::byte{0x80},
        std::byte{0x80}, std::byte{0xff}, std::byte{0x80}, std::byte{0x40},
        std::byte{0xff}, std::byte{0x80}, std::byte{0x40}, std::byte{0x00}};
    const std::array analytic_masks{left, right};
    const std::array vector_segments{
        progpu_native_path_segment{
            {4.0F, 4.0F}, {52.0F, 8.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {52.0F, 8.0F}, {28.0F, 48.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {28.0F, 48.0F}, {4.0F, 4.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    const progpu_native_scene_clip_path vector_path{
        0U,
        vector_segments.size(),
        0U,
        0U,
        4.0F,
        4.0F,
        52.0F,
        48.0F,
        identity,
        PROGPU_NATIVE_FILL_RULE_NON_ZERO,
        4U,
        PROGPU_NATIVE_CLIP_INTERSECT,
        0U};
    progpu_native_scene_layer_brush_mask composite_brush{};
    composite_brush.struct_size = sizeof(composite_brush);
    composite_brush.kind = PROGPU_NATIVE_SCENE_LAYER_MASK_BRUSH;
    composite_brush.bounds = {4.0F, 4.0F, 48.0F, 44.0F};
    composite_brush.transform = identity;
    composite_brush.opacity = 1.0F;
    composite_brush.brush.type = PROGPU_NATIVE_SCENE_BRUSH_SOLID;
    composite_brush.brush.opacity = 0.75F;
    composite_brush.brush.colors[0] = {1.0F, 1.0F, 1.0F, 0.5F};
    composite_brush.brush.coordinate_transform0[0] = 1.0F;
    composite_brush.brush.coordinate_transform1[1] = 1.0F;
    const progpu_native_geometry_primitive geometry_primitive{
        PROGPU_NATIVE_GEOMETRY_QUADRILATERAL,
        0U,
        {8.0F, 8.0F},
        {32.0F, 8.0F},
        {32.0F, 24.0F},
        {8.0F, 24.0F},
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        identity};
    progpu_native_scene_layer_geometry_mask geometry_mask_value{};
    geometry_mask_value.bounds = {8.0F, 8.0F, 24.0F, 16.0F};
    geometry_mask_value.transform = identity;
    geometry_mask_value.opacity = 1.0F;
    geometry_mask_value.brush.type = PROGPU_NATIVE_SCENE_BRUSH_SOLID;
    geometry_mask_value.brush.opacity = 1.0F;
    geometry_mask_value.brush.colors[0] = {1.0F, 1.0F, 1.0F, 1.0F};
    std::uint32_t composite_mask = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_coverage_mask(
            coverage,
            coverage_bytes,
            coverage_mask) ||
        !builder.add_analytic_mask_chain(analytic_masks, chain_mask) ||
        !builder.add_vector_clip_mask(
            std::span<const progpu_native_scene_clip_path>(&vector_path, 1U),
            vector_segments,
            1.0F,
            vector_mask) ||
        !builder.add_geometry_mask(
            geometry_mask_value,
            std::span<const progpu_native_geometry_primitive>(
                &geometry_primitive, 1U),
            {},
            geometry_mask) ||
        !builder.add_composite_mask(
            std::span<const progpu_native_scene_layer_brush_mask>(
                &composite_brush,
                1U),
            {},
            {},
            {},
            {},
            std::span<const progpu_native_scene_clip_path>(&vector_path, 1U),
            vector_segments,
            {},
            {},
            1.0F,
            composite_mask) ||
        rounded_mask == coverage_mask || coverage_mask == chain_mask ||
        chain_mask == vector_mask || vector_mask == geometry_mask ||
        geometry_mask == composite_mask) {
        return false;
    }

    progpu_native_group_effect blur{};
    blur.kind = PROGPU_NATIVE_GROUP_EFFECT_GAUSSIAN_BLUR;
    blur.revision = 31U;
    blur.sigma_x = 1.5F;
    blur.sigma_y = 2.0F;
    std::uint32_t effect_chain = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_effect_chain(
            std::span<const progpu_native_group_effect>(&blur, 1U),
            41U,
            effect_chain)) {
        return false;
    }

    auto state = semantic_scene_builder::identity_state();
    state.flags = PROGPU_NATIVE_SCENE_STATE_MASK;
    state.mask_resource_index = rounded_mask;
    std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_state(state, state_index)) {
        return false;
    }
    progpu_native_scene_layer layer{};
    layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    layer.bounds = {0.0F, 0.0F, 96.0F, 64.0F};
    layer.opacity = 0.85F;
    layer.blend_mode = PROGPU_NATIVE_BLEND_OVERLAY;
    layer.mask_resource_index = chain_mask;
    layer.effect_resource_index = effect_chain;
    layer.content_revision = 51U;
    layer.composite_revision = 52U;
    if (!builder.push_layer(layer) || builder.restore() ||
        builder.last_error() != scene_build_error::unbalanced_stack) {
        return false;
    }
    const progpu_native_analytic_primitive primitive{
        PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE,
        0U,
        8.0F,
        8.0F,
        72.0F,
        44.0F,
        8.0F,
        0.0F,
        {0.2F, 0.7F, 1.0F, 0.9F},
        identity};
    if (!builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &primitive,
                1U),
            {},
            {8.0F, 8.0F, 72.0F, 44.0F},
            state_index) ||
        !builder.pop_layer()) {
        return false;
    }

    std::vector<std::byte> first;
    std::vector<std::byte> second;
    scene_build_metrics metrics{};
    if (!builder.build(first, &metrics) || !builder.build(second) ||
        first != second || metrics.command_count != 3U ||
        metrics.resource_count != 9U ||
        metrics.maximum_stack_depth != 1U) {
        return false;
    }
    const auto validated = scene::validate(first.data(), first.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validated.draw_count != 1U || validated.maximum_stack_depth != 1U) {
        return false;
    }
    const auto resource_at = [&](std::uint32_t index) {
        return read<progpu_native_scene_resource>(
            first,
            validated.header.resource_offset +
                index * sizeof(progpu_native_scene_resource));
    };
    const auto rounded_record = resource_at(rounded_mask);
    const auto coverage_record = resource_at(coverage_mask);
    const auto chain_record = resource_at(chain_mask);
    const auto vector_record = resource_at(vector_mask);
    const auto geometry_record = resource_at(geometry_mask);
    const auto composite_record = resource_at(composite_mask);
    const auto effect_record = resource_at(effect_chain);
    const auto state_record = resource_at(state_index);
    const auto push = read<progpu_native_scene_command>(
        first,
        validated.header.command_offset);
    const auto draw = read<progpu_native_scene_command>(
        first,
        validated.header.command_offset +
            sizeof(progpu_native_scene_command));
    const auto pop = read<progpu_native_scene_command>(
        first,
        validated.header.command_offset +
            2U * sizeof(progpu_native_scene_command));
    return rounded_record.kind == PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK &&
        rounded_record.payload_size == sizeof(left) &&
        coverage_record.kind == PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK &&
        coverage_record.payload_size == sizeof(coverage) &&
        coverage_record.auxiliary_size == coverage_bytes.size() &&
        chain_record.kind == PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK &&
        chain_record.payload_size ==
            sizeof(progpu_native_scene_layer_mask_chain) &&
        vector_record.kind == PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK &&
        vector_record.payload_size ==
            sizeof(progpu_native_scene_layer_vector_mask) &&
        vector_record.auxiliary_size ==
            sizeof(vector_path) + sizeof(vector_segments) &&
        geometry_record.kind == PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK &&
        geometry_record.payload_size ==
            sizeof(progpu_native_scene_layer_geometry_mask) &&
        geometry_record.auxiliary_size == sizeof(geometry_primitive) &&
        composite_record.kind == PROGPU_NATIVE_SCENE_RESOURCE_LAYER_MASK &&
        composite_record.payload_size ==
            sizeof(progpu_native_scene_layer_composite_mask) &&
        composite_record.auxiliary_size == sizeof(composite_brush) +
            sizeof(vector_path) + sizeof(vector_segments) &&
        effect_record.kind == PROGPU_NATIVE_SCENE_RESOURCE_EFFECT_CHAIN &&
        effect_record.payload_size ==
            sizeof(progpu_native_scene_effect_chain) &&
        effect_record.auxiliary_size == sizeof(blur) &&
        state_record.kind == PROGPU_NATIVE_SCENE_RESOURCE_STATE &&
        push.kind == PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER &&
        push.payload_size == sizeof(layer) &&
        draw.kind == PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC &&
        draw.state_index == state_index &&
        pop.kind == PROGPU_NATIVE_SCENE_COMMAND_POP_LAYER;
}

bool semantic_scene_builder_preserves_stable_resource_identities() {
    semantic_scene_builder builder(709U, 12U);
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_solid_brush(
            {0.2F, 0.5F, 0.9F, 1.0F},
            1.0F,
            brush)) {
        return false;
    }
    auto state = semantic_scene_builder::identity_state();
    state.opacity = 0.8F;
    if (!builder.add_state(state, state_index)) {
        return false;
    }
    const progpu_native_analytic_primitive primitive{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        4.0F,
        6.0F,
        32.0F,
        20.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        semantic_scene_builder::identity_transform()};
    if (!builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &primitive,
                1U),
            std::span<const std::uint32_t>(&brush, 1U),
            {4.0F, 6.0F, 32.0F, 20.0F},
            state_index) ||
        !builder.set_resource_identity(0U, 100U, 7U) ||
        !builder.set_resource_identity(state_index, 200U, 4U) ||
        !builder.set_resource_identity(2U, 300U, 9U)) {
        return false;
    }
    std::vector<std::byte> stream;
    if (!builder.build(stream)) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validated.header.resource_count != 3U) {
        return false;
    }
    const auto first = read<progpu_native_scene_resource>(
        stream,
        validated.header.resource_offset);
    const auto second = read<progpu_native_scene_resource>(
        stream,
        validated.header.resource_offset + validated.header.resource_stride);
    const auto third = read<progpu_native_scene_resource>(
        stream,
        validated.header.resource_offset +
            2U * validated.header.resource_stride);
    std::vector<std::byte> unchanged{std::byte{0x5a}};
    return first.resource_id == 100U && first.generation == 7U &&
        second.resource_id == 200U && second.generation == 4U &&
        third.resource_id == 300U && third.generation == 9U &&
        builder.set_resource_identity(2U, 150U, 9U) &&
        !builder.build(unchanged) &&
        builder.last_error() == scene_build_error::invalid_state &&
        unchanged == std::vector<std::byte>{std::byte{0x5a}};
}

bool semantic_scene_builder_records_retained_3d_families() {
    progpu_native_matrix_4x4 identity{};
    identity.m11 = 1.0F;
    identity.m22 = 1.0F;
    identity.m33 = 1.0F;
    identity.m44 = 1.0F;
    progpu_native_scene_camera_3d camera{};
    camera.struct_size = sizeof(camera);
    camera.projection = identity;
    camera.view = identity;

    progpu_native_scene_line_3d line{};
    line.struct_size = sizeof(line);
    line.start = {-0.75F, -0.5F, 0.0F, 0.0F};
    line.end = {0.75F, 0.5F, 0.0F, 0.0F};
    line.color = {0.1F, 0.7F, 1.0F, 1.0F};
    line.thickness = 2.0F;
    line.opacity = 1.0F;
    line.transform = identity;

    const std::array vertices{
        progpu_native_scene_mesh_3d_vertex{
            {-0.5F, -0.5F, 0.0F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F},
            {0.0F, 1.0F},
            0U,
            0U},
        progpu_native_scene_mesh_3d_vertex{
            {0.5F, -0.5F, 0.0F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F},
            {1.0F, 1.0F},
            0U,
            0U},
        progpu_native_scene_mesh_3d_vertex{
            {0.0F, 0.5F, 0.0F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F},
            {0.5F, 0.0F},
            0U,
            0U},
        progpu_native_scene_mesh_3d_vertex{
            {-0.5F, -0.5F, 0.0F, 0.0F},
            {0.0F, 0.0F, 1.0F, 0.0F},
            {static_cast<float>(PROGPU_NATIVE_MESH_3D_EDGE_BOUNDARY), 0.0F},
            0U,
            0U},
        progpu_native_scene_mesh_3d_vertex{
            {0.5F, -0.5F, 0.0F, 0.0F},
            {0.0F, 0.0F, 0.0F, 0.0F},
            {0.0F, 0.0F},
            0U,
            0U}};
    constexpr std::array<std::uint32_t, 3U> indices{0U, 1U, 2U};
    std::array<progpu_native_scene_light_3d, 4U> lights{};
    lights[0].struct_size = sizeof(lights[0]);
    lights[0].kind = PROGPU_NATIVE_LIGHT_3D_AMBIENT;
    lights[0].color = {0.1F, 0.2F, 0.3F, 1.0F};
    lights[1].struct_size = sizeof(lights[1]);
    lights[1].kind = PROGPU_NATIVE_LIGHT_3D_DIRECTIONAL;
    lights[1].color = {1.0F, 0.8F, 0.6F, 1.0F};
    lights[1].direction_inner_cos = {0.0F, 0.0F, -1.0F, 0.0F};
    lights[2].struct_size = sizeof(lights[2]);
    lights[2].kind = PROGPU_NATIVE_LIGHT_3D_POINT;
    lights[2].color = {0.4F, 0.6F, 1.0F, 1.0F};
    lights[2].position_range = {1.0F, 2.0F, 3.0F, 100.0F};
    lights[2].attenuation_outer_cos = {1.0F, 0.1F, 0.01F, 0.0F};
    lights[3].struct_size = sizeof(lights[3]);
    lights[3].kind = PROGPU_NATIVE_LIGHT_3D_SPOT;
    lights[3].color = {1.0F, 0.4F, 0.2F, 1.0F};
    lights[3].position_range = {-1.0F, 2.0F, 4.0F, 80.0F};
    lights[3].direction_inner_cos = {0.0F, 0.0F, -1.0F, 0.9F};
    lights[3].attenuation_outer_cos = {1.0F, 0.0F, 0.0F, 0.7F};
    progpu_native_scene_mesh_3d mesh{};
    mesh.struct_size = sizeof(mesh);
    mesh.flags = PROGPU_NATIVE_MESH_3D_FRONT_FACE |
        PROGPU_NATIVE_MESH_3D_SPECULAR_MATERIAL;
    mesh.topology = PROGPU_NATIVE_MESH_3D_TRIANGLES;
    mesh.render_mode = PROGPU_NATIVE_MESH_3D_SOLID;
    mesh.vertex_count = 3U;
    mesh.index_count = static_cast<std::uint32_t>(indices.size());
    mesh.model_transform = identity;
    mesh.normal_transform = identity;
    mesh.color = {0.9F, 0.4F, 0.1F, 1.0F};
    mesh.light_direction = {0.0F, 0.0F, -1.0F, 1.0F};
    mesh.ambient_color = {1.0F, 1.0F, 1.0F, 0.2F};
    mesh.specular_color = {1.0F, 1.0F, 1.0F, 16.0F};
    mesh.material_ambient = {0.1F, 0.1F, 0.1F, 0.0F};
    mesh.opacity = 1.0F;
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
    edge_mesh.light_direction = {1.0F, 0.8660254F, 6.0F, 4.0F};
    edge_mesh.ambient_color = {0.4F, 0.4F, 0.4F, 0.7F};
    edge_mesh.specular_color = {2.0F, 1.5F, 0.0F, 0.0F};
    edge_mesh.material_ambient = {};

    semantic_scene_builder invalid_builder(711U, 3U);
    if (!invalid_builder.draw_lines_3d(
            std::span<const progpu_native_scene_line_3d>(&line, 1U),
            camera,
            {0.0F, 0.0F, 256.0F, 256.0F})) {
        return false;
    }
    auto invalid_mesh = mesh;
    invalid_mesh.flags = PROGPU_NATIVE_MESH_3D_MATERIAL_IMAGE;
    invalid_mesh.material_image_resource_index = 0U;
    if (invalid_builder.draw_meshes_3d(
            std::span<const progpu_native_scene_mesh_3d>(&invalid_mesh, 1U),
            vertices,
            indices,
            camera,
            {0.0F, 0.0F, 256.0F, 256.0F})) {
        return false;
    }
    auto invalid_edge_mesh = edge_mesh;
    invalid_edge_mesh.specular_color.x = 65.0F;
    if (invalid_builder.draw_meshes_3d(
            std::span<const progpu_native_scene_mesh_3d>(
                &invalid_edge_mesh, 1U),
            vertices,
            std::span<const std::uint32_t>{},
            camera,
            {0.0F, 0.0F, 256.0F, 256.0F})) {
        return false;
    }
    mesh.light_count = static_cast<std::uint32_t>(lights.size());

    const auto rejects_mesh = [&](const auto& candidate) {
        semantic_scene_builder invalid_builder(713U, 1U);
        return !invalid_builder.draw_meshes_3d(
            std::span<const progpu_native_scene_mesh_3d>(
                &candidate, 1U),
            vertices,
            indices,
            lights,
            camera,
            {0.0F, 0.0F, 256.0F, 256.0F});
    };
    auto invalid_face_mesh = mesh;
    invalid_face_mesh.flags = PROGPU_NATIVE_MESH_3D_FRONT_FACE |
        PROGPU_NATIVE_MESH_3D_BACK_FACE;
    auto invalid_directional_intensity = mesh;
    invalid_directional_intensity.light_direction.w = -0.01F;
    auto invalid_ambient_intensity = mesh;
    invalid_ambient_intensity.ambient_color.w = -0.01F;
    auto invalid_shininess = mesh;
    invalid_shininess.specular_color.w = 0.0F;
    if (!rejects_mesh(invalid_face_mesh) ||
        !rejects_mesh(invalid_directional_intensity) ||
        !rejects_mesh(invalid_ambient_intensity) ||
        !rejects_mesh(invalid_shininess)) {
        return false;
    }
    const auto rejects_lights = [&](const auto& candidates) {
        semantic_scene_builder invalid_builder(714U, 1U);
        return !invalid_builder.draw_meshes_3d(
            std::span<const progpu_native_scene_mesh_3d>(&mesh, 1U),
            vertices,
            indices,
            candidates,
            camera,
            {0.0F, 0.0F, 256.0F, 256.0F});
    };
    auto invalid_kind_lights = lights;
    invalid_kind_lights[3].kind = 99U;
    auto invalid_range_lights = lights;
    invalid_range_lights[2].position_range.w = 0.0F;
    auto invalid_attenuation_lights = lights;
    invalid_attenuation_lights[2].attenuation_outer_cos = {};
    auto invalid_cone_lights = lights;
    invalid_cone_lights[3].direction_inner_cos.w = 0.6F;
    if (!rejects_lights(invalid_kind_lights) ||
        !rejects_lights(invalid_range_lights) ||
        !rejects_lights(invalid_attenuation_lights) ||
        !rejects_lights(invalid_cone_lights)) {
        return false;
    }

    semantic_scene_builder builder(712U, 3U);
    if (!builder.draw_lines_3d(
            std::span<const progpu_native_scene_line_3d>(&line, 1U),
            camera,
            {0.0F, 0.0F, 256.0F, 256.0F})) {
        return false;
    }
    std::uint32_t material_image = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_external_image(64U, 32U, material_image) ||
        material_image != 1U) {
        return false;
    }
    mesh.flags = PROGPU_NATIVE_MESH_3D_MATERIAL_IMAGE |
        PROGPU_NATIVE_MESH_3D_FRONT_FACE |
        PROGPU_NATIVE_MESH_3D_SPECULAR_MATERIAL |
        (PROGPU_NATIVE_MESH_3D_CROP <<
            PROGPU_NATIVE_MESH_3D_TILING_SHIFT);
    mesh.material_image_resource_index = material_image;
    mesh.material_factors = 32768U | (16384U << 16U);
    const std::array meshes{mesh, edge_mesh};
    if (
        !builder.draw_meshes_3d(
            meshes,
            vertices,
            indices,
            lights,
            camera,
            {0.0F, 0.0F, 256.0F, 256.0F})) {
        return false;
    }
    std::vector<std::byte> stream;
    scene_build_metrics metrics{};
    if (!builder.build(stream, &metrics)) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        validated.header.resource_count != 3U ||
        validated.header.command_count != 2U ||
        metrics.command_count != 2U || metrics.resource_count != 3U) {
        return false;
    }
    const auto line_resource = read<progpu_native_scene_resource>(
        stream, validated.header.resource_offset);
    const auto mesh_resource = read<progpu_native_scene_resource>(
        stream,
        validated.header.resource_offset +
            2U * validated.header.resource_stride);
    const auto material_image_resource = read<progpu_native_scene_resource>(
        stream,
        validated.header.resource_offset + validated.header.resource_stride);
    const auto line_command = read<progpu_native_scene_command>(
        stream, validated.header.command_offset);
    const auto mesh_command = read<progpu_native_scene_command>(
        stream,
        validated.header.command_offset + validated.header.command_stride);
    const auto retained_mesh = read<progpu_native_scene_mesh_3d>(
        stream, mesh_resource.payload_offset);
    semantic_scene_builder edge_only_builder(713U, 1U);
    auto edge_only_mesh = edge_mesh;
    edge_only_mesh.vertex_offset = 0U;
    const auto edge_vertices = std::span(vertices).subspan(3U, 2U);
    const bool edge_only_valid = edge_only_builder.draw_meshes_3d(
            std::span<const progpu_native_scene_mesh_3d>(
                &edge_only_mesh, 1U),
            edge_vertices,
            std::span<const std::uint32_t>{},
            camera,
            {0.0F, 0.0F, 256.0F, 256.0F}) &&
        edge_only_builder.build(stream) &&
        scene::validate(stream.data(), stream.size()).status ==
            PROGPU_NATIVE_STATUS_SUCCESS;
    auto brush_mesh = mesh;
    brush_mesh.flags &= ~(static_cast<std::uint32_t>(
        PROGPU_NATIVE_MESH_3D_MATERIAL_IMAGE) |
        PROGPU_NATIVE_MESH_3D_TILING_MASK);
    brush_mesh.material_image_resource_index = 0U;
    brush_mesh.material_factors = 0U;
    progpu_native_scene_brush material{};
    material.type = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT;
    material.opacity = 0.75F;
    material.start_point = {0.0F, 0.0F};
    material.end_point = {1.0F, 0.0F};
    material.stop_count = 2U;
    material.coordinate_transform0[0] = 1.0F;
    material.coordinate_transform1[1] = 1.0F;
    const std::array<progpu_native_scene_gradient_stop, 2U> stops{{
        {{1.0F, 0.0F, 0.0F, 1.0F}, 0.0F, 0U, 0U, 0U},
        {{0.0F, 0.0F, 1.0F, 1.0F}, 1.0F, 0U, 0U, 0U}}};
    semantic_scene_builder material_builder(715U, 1U);
    if (!material_builder.draw_meshes_3d(
            std::span<const progpu_native_scene_mesh_3d>(&brush_mesh, 1U),
            vertices,
            indices,
            lights,
            std::span<const progpu_native_scene_brush>(&material, 1U),
            stops,
            camera,
            {0.0F, 0.0F, 256.0F, 256.0F}) ||
        !material_builder.set_resource_identity(0U, 10U, 1U) ||
        !material_builder.set_resource_identity(1U, 20U, 1U)) {
        return false;
    }
    std::vector<std::byte> material_stream;
    if (!material_builder.build(material_stream)) {
        return false;
    }
    const auto material_validation = scene::validate(
        material_stream.data(), material_stream.size());
    if (material_validation.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        material_validation.header.resource_count != 2U ||
        material_validation.header.command_count != 1U) {
        return false;
    }
    const auto material_command = read<progpu_native_scene_command>(
        material_stream, material_validation.header.command_offset);
    const auto material_map = read<
        progpu_native_scene_mesh_3d_materials>(
            material_stream,
            material_command.payload_offset + sizeof(camera));
    const auto retained_material_index = read<std::uint32_t>(
        material_stream,
        material_command.payload_offset + sizeof(camera) +
            sizeof(material_map));
    auto malformed_material_stream = material_stream;
    const std::uint32_t invalid_material_index = 1U;
    std::memcpy(
        malformed_material_stream.data() + material_command.payload_offset +
            sizeof(camera) + sizeof(material_map),
        &invalid_material_index,
        sizeof(invalid_material_index));
    const bool material_contract =
        material_command.payload_size == sizeof(camera) +
            sizeof(material_map) + sizeof(std::uint32_t) &&
        material_map.struct_size == sizeof(material_map) &&
        material_map.brush_resource_index == 0U &&
        material_map.brush_count == 1U && retained_material_index == 0U &&
        scene::validate(
            malformed_material_stream.data(),
            malformed_material_stream.size()).status ==
                PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;

    const auto build_material_variant = [&](bool insert_unrelated_state,
                                            std::uint64_t brush_generation,
                                            std::vector<std::byte>& output) {
        // Ordinal normalization compares resources within the same scene owner.
        // A distinct owner intentionally has a distinct compiled-family key.
        semantic_scene_builder variant(715U, 1U);
        const std::uint32_t resource_shift =
            insert_unrelated_state ? 1U : 0U;
        if (insert_unrelated_state) {
            std::uint32_t state_resource = PROGPU_NATIVE_SCENE_NO_INDEX;
            const auto state = semantic_scene_builder::identity_state();
            if (!variant.add_state(state, state_resource) ||
                state_resource != 0U ||
                !variant.set_resource_identity(0U, 5U, 1U)) {
                return false;
            }
        }
        if (!variant.draw_meshes_3d(
                std::span<const progpu_native_scene_mesh_3d>(&brush_mesh, 1U),
                vertices,
                indices,
                lights,
                std::span<const progpu_native_scene_brush>(&material, 1U),
                stops,
                camera,
                {0.0F, 0.0F, 256.0F, 256.0F}) ||
            !variant.set_resource_identity(
                resource_shift, 10U, brush_generation) ||
            !variant.set_resource_identity(
                resource_shift + 1U, 20U, 1U)) {
            return false;
        }
        return variant.build(output);
    };
    std::vector<std::byte> shifted_material_stream;
    std::vector<std::byte> changed_material_stream;
    if (!build_material_variant(true, 1U, shifted_material_stream) ||
        !build_material_variant(false, 2U, changed_material_stream)) {
        return false;
    }
    const auto shifted_material_validation = scene::validate(
        shifted_material_stream.data(), shifted_material_stream.size());
    const auto changed_material_validation = scene::validate(
        changed_material_stream.data(), changed_material_stream.size());
    if (shifted_material_validation.status != PROGPU_NATIVE_STATUS_SUCCESS ||
        changed_material_validation.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }
    const auto material_hashes = semantic::compute_content_hashes(
        material_stream.data(), material_validation.header);
    const auto shifted_material_hashes = semantic::compute_content_hashes(
        shifted_material_stream.data(), shifted_material_validation.header);
    const auto changed_material_hashes = semantic::compute_content_hashes(
        changed_material_stream.data(), changed_material_validation.header);
    auto other_owner_header = material_validation.header;
    other_owner_header.scene_id = 716U;
    const auto other_owner_hashes = semantic::compute_content_hashes(
        material_stream.data(), other_owner_header);
    const bool material_hash_contract =
        material_hashes.three_d == shifted_material_hashes.three_d &&
        material_hashes.three_d != changed_material_hashes.three_d &&
        material_hashes.three_d != other_owner_hashes.three_d;

    return material_contract && material_hash_contract &&
        line_resource.kind ==
            PROGPU_NATIVE_SCENE_RESOURCE_LINE_3D_BATCH &&
        line_resource.payload_size == sizeof(line) &&
        mesh_resource.kind ==
            PROGPU_NATIVE_SCENE_RESOURCE_MESH_3D_BATCH &&
        material_image_resource.kind ==
            PROGPU_NATIVE_SCENE_RESOURCE_IMAGE &&
        (material_image_resource.flags &
            PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE) != 0U &&
        mesh_resource.payload_size == sizeof(meshes) &&
        retained_mesh.flags == mesh.flags &&
        retained_mesh.light_count == lights.size() &&
        mesh_resource.auxiliary_size == sizeof(vertices) +
            sizeof(indices) + sizeof(lights) &&
        line_command.kind ==
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_LINE_3D_BATCH &&
        mesh_command.kind ==
            PROGPU_NATIVE_SCENE_COMMAND_DRAW_MESH_3D_BATCH &&
        line_command.payload_size == sizeof(camera) &&
        mesh_command.payload_size == sizeof(camera) &&
        edge_only_valid;
}

bool semantic_scene_content_hashes_isolate_image_updates() {
    // SIMD byte equality against a scalar oracle, including unaligned starts,
    // short tails and every possible mismatch position in representative spans.
    std::array<std::byte, 100U> equality_left{}, equality_right{};
    for (std::size_t i = 0U; i < equality_left.size(); ++i)
        equality_left[i] = equality_right[i] = static_cast<std::byte>(i);
    for (std::size_t alignment = 0U; alignment < 4U; ++alignment) {
        for (std::size_t size = 0U; size <= 80U; ++size) {
            auto left = std::span<const std::byte>(equality_left).subspan(alignment, size);
            auto right = std::span<const std::byte>(equality_right).subspan(alignment, size);
            if (!semantic::scene_bytes_equal(left, right)) return false;
            for (std::size_t mismatch = 0U; mismatch < size; ++mismatch) {
                equality_right[alignment + mismatch] ^= std::byte{0x80};
                bool scalar_equal = true;
                for (std::size_t i = 0U; i < size; ++i) scalar_equal &= left[i] == right[i];
                if (semantic::scene_bytes_equal(left, right) != scalar_equal) return false;
                equality_right[alignment + mismatch] ^= std::byte{0x80};
            }
        }
    }
    if (semantic::scene_bytes_equal(std::span<const std::byte>(equality_left).first(1U), {})) return false;

    semantic_scene_builder history(7099U, 1U);
    std::uint32_t history_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_analytic_primitive history_rectangle{};
    history_rectangle.kind = PROGPU_NATIVE_PRIMITIVE_RECTANGLE;
    history_rectangle.width = history_rectangle.height = 8.0F;
    history_rectangle.color = {1.0F, 1.0F, 1.0F, 1.0F};
    history_rectangle.transform = semantic_scene_builder::identity_transform();
    if (!history.add_solid_brush({1.0F, 0.0F, 0.0F, 0.5F}, 1.0F, history_brush) ||
        !history.draw_analytic({&history_rectangle, 1U}, {&history_brush, 1U}, {0.0F, 0.0F, 8.0F, 8.0F})) return false;
    std::vector<std::byte> old_history, new_history;
    if (!history.build(old_history) || !history.advance_generation(2U) ||
        !history.add_solid_brush({0.0F, 1.0F, 0.0F, 0.5F}, 1.0F, history_brush) ||
        !history.draw_analytic({&history_rectangle, 1U}, {&history_brush, 1U}, {0.0F, 0.0F, 8.0F, 8.0F}) ||
        !history.build(new_history)) return false;
    const auto old_header = read<progpu_native_scene_header>(old_history, 0U);
    const auto new_header = read<progpu_native_scene_header>(new_history, 0U);
    std::uint32_t first_new = 0U;
    if (!semantic::find_append_only_scene_suffix(old_history.data(), old_header, new_history.data(), new_header, first_new) ||
        first_new != 1U ||
        !semantic::find_append_only_scene_suffix(new_history.data(), new_header, new_history.data(), new_header, first_new) ||
        first_new != 2U) return false;
    auto suffix = new_history;
    auto suffix_header = new_header;
    suffix_header.command_offset += old_header.command_count * suffix_header.command_stride;
    suffix_header.command_count -= old_header.command_count;
    std::memcpy(suffix.data(), &suffix_header, sizeof(suffix_header));
    if (scene::validate(suffix.data(), suffix.size()).status != PROGPU_NATIVE_STATUS_SUCCESS) return false;
    auto changed_brush = new_history;
    const auto brush_resource = read<progpu_native_scene_resource>(changed_brush, new_header.resource_offset);
    auto previous_brush = read<progpu_native_scene_brush>(changed_brush, brush_resource.payload_offset);
    previous_brush.opacity = 0.25F;
    std::memcpy(changed_brush.data() + brush_resource.payload_offset, &previous_brush, sizeof(previous_brush));
    if (semantic::find_append_only_scene_suffix(old_history.data(), old_header, changed_brush.data(), new_header, first_new)) return false;
    auto changed_command = new_history;
    auto previous_command = read<progpu_native_scene_command>(changed_command, new_header.command_offset);
    previous_command.bounds_x += 1.0F;
    std::memcpy(changed_command.data() + new_header.command_offset, &previous_command, sizeof(previous_command));
    if (semantic::find_append_only_scene_suffix(old_history.data(), old_header, changed_command.data(), new_header, first_new) ||
        semantic::find_append_only_scene_suffix(new_history.data(), new_header, old_history.data(), old_header, first_new)) return false;

    semantic_scene_builder builder(710U, 1U);
    std::uint32_t brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t alternate_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_solid_brush(
            {0.2F, 0.5F, 0.9F, 1.0F}, 1.0F, brush) ||
        !builder.add_solid_brush(
            {0.9F, 0.4F, 0.1F, 1.0F}, 1.0F, alternate_brush) ||
        brush == alternate_brush) {
        return false;
    }
    const progpu_native_analytic_primitive primitive{
        PROGPU_NATIVE_PRIMITIVE_RECTANGLE,
        0U,
        0.0F,
        0.0F,
        20.0F,
        20.0F,
        0.0F,
        0.0F,
        {1.0F, 1.0F, 1.0F, 1.0F},
        semantic_scene_builder::identity_transform()};
    constexpr std::array<std::byte, 16U> first_pixels{
        std::byte{0xff}, std::byte{0x00}, std::byte{0x00}, std::byte{0xff},
        std::byte{0x00}, std::byte{0xff}, std::byte{0x00}, std::byte{0xff},
        std::byte{0x00}, std::byte{0x00}, std::byte{0xff}, std::byte{0xff},
        std::byte{0xff}, std::byte{0xff}, std::byte{0xff}, std::byte{0xff}};
    constexpr std::array<std::byte, 16U> second_pixels{
        std::byte{0xff}, std::byte{0xff}, std::byte{0x00}, std::byte{0xff},
        std::byte{0x00}, std::byte{0xff}, std::byte{0xff}, std::byte{0xff},
        std::byte{0xff}, std::byte{0x00}, std::byte{0xff}, std::byte{0xff},
        std::byte{0x20}, std::byte{0x40}, std::byte{0x80}, std::byte{0xff}};
    std::uint32_t image_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    progpu_native_scene_image_draw image{};
    image.image_width = 2U;
    image.image_height = 2U;
    image.row_bytes = 8U;
    image.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    image.source_rect = {0.0F, 0.0F, 2.0F, 2.0F};
    image.destination_rect = {24.0F, 0.0F, 20.0F, 20.0F};
    image.transform = semantic_scene_builder::identity_transform();
    image.opacity = 1.0F;
    if (!builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &primitive,
                1U),
            std::span<const std::uint32_t>(&brush, 1U),
            {0.0F, 0.0F, 20.0F, 20.0F}) ||
        !builder.add_rgba8_image(
            2U, 2U, 8U, first_pixels, image_index) ||
        !builder.draw_image(
            image_index, image, {24.0F, 0.0F, 20.0F, 20.0F})) {
        return false;
    }
    std::vector<std::byte> first;
    std::vector<std::byte> second;
    if (!builder.build(first) || !builder.advance_generation(2U) ||
        !builder.update_rgba8_image(
            image_index, 2U, 2U, 8U, second_pixels, 2U) ||
        !builder.build(second)) {
        return false;
    }
    const auto first_header = read<progpu_native_scene_header>(first, 0U);
    const auto second_header = read<progpu_native_scene_header>(second, 0U);
    if (semantic::find_append_only_scene_suffix(first.data(), first_header, second.data(), second_header, first_new)) return false;
    const auto first_hashes = semantic::compute_content_hashes(
        first.data(), first_header);
    const auto second_hashes = semantic::compute_content_hashes(
        second.data(), second_header);
    if (!(first_hashes.brush == second_hashes.brush &&
        first_hashes.text_style == second_hashes.text_style &&
        first_hashes.analytic == second_hashes.analytic &&
        first_hashes.path == second_hashes.path &&
        first_hashes.glyph == second_hashes.glyph &&
        first_hashes.image != second_hashes.image)) {
        return false;
    }

    semantic_scene_builder analytic_only_builder(710U, 1U);
    std::uint32_t analytic_only_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t analytic_only_alternate = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!analytic_only_builder.add_solid_brush(
            {0.2F, 0.5F, 0.9F, 1.0F},
            1.0F,
            analytic_only_brush) ||
        !analytic_only_builder.add_solid_brush(
            {0.9F, 0.4F, 0.1F, 1.0F},
            1.0F,
            analytic_only_alternate) ||
        !analytic_only_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &primitive, 1U),
            std::span<const std::uint32_t>(&analytic_only_brush, 1U),
            {0.0F, 0.0F, 20.0F, 20.0F})) {
        return false;
    }
    std::vector<std::byte> analytic_only;
    if (!analytic_only_builder.build(analytic_only)) {
        return false;
    }
    const auto analytic_only_header = read<progpu_native_scene_header>(
        analytic_only, 0U);
    const auto analytic_only_hashes = semantic::compute_content_hashes(
        analytic_only.data(), analytic_only_header);
    if (!(analytic_only_hashes.brush == first_hashes.brush &&
        analytic_only_hashes.analytic == first_hashes.analytic &&
        analytic_only_hashes.image != first_hashes.image)) {
        return false;
    }

    auto brush_changed = first;
    const auto brush_header = read<progpu_native_scene_header>(
        brush_changed, 0U);
    for (std::uint32_t index = 0U;
         index < brush_header.resource_count;
         ++index) {
        const auto offset = static_cast<std::uint32_t>(
            brush_header.resource_offset +
            index * brush_header.resource_stride);
        auto resource = read<progpu_native_scene_resource>(
            brush_changed, offset);
        if (resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_BRUSH_TABLE) {
            continue;
        }
        ++resource.generation;
        std::memcpy(
            brush_changed.data() + offset,
            &resource,
            sizeof(resource));
    }
    const auto brush_hashes = semantic::compute_content_hashes(
        brush_changed.data(), brush_header);
    if (!(brush_hashes.brush != first_hashes.brush &&
        brush_hashes.analytic != first_hashes.analytic &&
        brush_hashes.glyph == first_hashes.glyph)) {
        return false;
    }

    auto image_placement_changed = first;
    const auto image_command_offset = first_header.command_offset +
        first_header.command_stride;
    auto image_command = read<progpu_native_scene_command>(
        image_placement_changed, image_command_offset);
    if (image_command.kind != PROGPU_NATIVE_SCENE_COMMAND_DRAW_IMAGE) {
        return false;
    }
    image_command.bounds_x += 1.0F;
    std::memcpy(
        image_placement_changed.data() + image_command_offset,
        &image_command,
        sizeof(image_command));
    const auto image_placement_hashes = semantic::compute_content_hashes(
        image_placement_changed.data(), first_header);
    if (!(image_placement_hashes.image != first_hashes.image &&
        image_placement_hashes.analytic == first_hashes.analytic &&
        image_placement_hashes.brush == first_hashes.brush)) {
        return false;
    }

    auto analytic_placement_changed = first;
    auto analytic_command = read<progpu_native_scene_command>(
        analytic_placement_changed, first_header.command_offset);
    if (analytic_command.kind !=
        PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC) {
        return false;
    }
    analytic_command.bounds_y += 1.0F;
    std::memcpy(
        analytic_placement_changed.data() + first_header.command_offset,
        &analytic_command,
        sizeof(analytic_command));
    const auto analytic_placement_hashes = semantic::compute_content_hashes(
        analytic_placement_changed.data(), first_header);
    if (!(analytic_placement_hashes.analytic != first_hashes.analytic &&
        analytic_placement_hashes.image == first_hashes.image &&
        analytic_placement_hashes.brush == first_hashes.brush)) {
        return false;
    }

    auto analytic_command_id_changed = first;
    auto renumbered_analytic_command = read<progpu_native_scene_command>(
        analytic_command_id_changed, first_header.command_offset);
    renumbered_analytic_command.command_id += 100U;
    std::memcpy(
        analytic_command_id_changed.data() + first_header.command_offset,
        &renumbered_analytic_command,
        sizeof(renumbered_analytic_command));
    const auto analytic_command_id_hashes = semantic::compute_content_hashes(
        analytic_command_id_changed.data(), first_header);
    if (!(analytic_command_id_hashes.analytic == first_hashes.analytic &&
        analytic_command_id_hashes.brush == first_hashes.brush &&
        analytic_command_id_hashes.image == first_hashes.image)) {
        return false;
    }

    auto brush_mapping_changed = first;
    const auto analytic_draw = read<progpu_native_scene_draw_brushes>(
        brush_mapping_changed, analytic_command.payload_offset);
    if (analytic_draw.brush_count != 1U) {
        return false;
    }
    std::memcpy(
        brush_mapping_changed.data() + analytic_command.payload_offset +
            sizeof(analytic_draw),
        &alternate_brush,
        sizeof(alternate_brush));
    const auto brush_mapping_hashes = semantic::compute_content_hashes(
        brush_mapping_changed.data(), first_header);
    if (!(brush_mapping_hashes.brush != first_hashes.brush &&
        brush_mapping_hashes.analytic != first_hashes.analytic &&
        brush_mapping_hashes.image == first_hashes.image)) {
        return false;
    }

    semantic_scene_builder interleaved_builder(712U, 1U);
    std::uint32_t interleaved_analytic_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t interleaved_path_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    const std::array path_segments{
        progpu_native_path_segment{
            {0.0F, 0.0F}, {12.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {12.0F, 0.0F}, {12.0F, 12.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {12.0F, 12.0F}, {0.0F, 12.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U},
        progpu_native_path_segment{
            {0.0F, 12.0F}, {0.0F, 0.0F}, {}, {},
            PROGPU_NATIVE_PATH_SEGMENT_LINE, 0U, 0U, 0U}};
    auto path = progpu_native_scene_path_fill{};
    path.segment_count = path_segments.size();
    path.max_x = 12.0F;
    path.max_y = 12.0F;
    path.color = {1.0F, 1.0F, 1.0F, 1.0F};
    path.transform = semantic_scene_builder::identity_transform();
    path.fill_rule = PROGPU_NATIVE_FILL_RULE_NON_ZERO;
    path.sample_grid = 4U;
    if (!interleaved_builder.add_solid_brush(
            {0.2F, 0.5F, 0.9F, 1.0F},
            1.0F,
            interleaved_analytic_brush) ||
        !interleaved_builder.add_solid_brush(
            {0.9F, 0.4F, 0.1F, 1.0F},
            1.0F,
            interleaved_path_brush) ||
        !interleaved_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &primitive, 1U),
            std::span<const std::uint32_t>(
                &interleaved_analytic_brush, 1U),
            {0.0F, 0.0F, 20.0F, 20.0F}) ||
        !interleaved_builder.draw_paths(
            std::span<const progpu_native_scene_path_fill>(&path, 1U),
            path_segments,
            std::span<const std::uint32_t>(&interleaved_path_brush, 1U),
            {24.0F, 0.0F, 12.0F, 12.0F})) {
        return false;
    }
    std::vector<std::byte> interleaved;
    if (!interleaved_builder.build(interleaved)) {
        return false;
    }
    const auto interleaved_header = read<progpu_native_scene_header>(
        interleaved, 0U);
    const auto interleaved_hashes = semantic::compute_content_hashes(
        interleaved.data(), interleaved_header);
    auto reordered = interleaved;
    auto analytic_record = read<progpu_native_scene_command>(
        reordered, interleaved_header.command_offset);
    auto path_record = read<progpu_native_scene_command>(
        reordered,
        interleaved_header.command_offset + interleaved_header.command_stride);
    std::memcpy(
        reordered.data() + interleaved_header.command_offset,
        &path_record,
        sizeof(path_record));
    std::memcpy(
        reordered.data() + interleaved_header.command_offset +
            interleaved_header.command_stride,
        &analytic_record,
        sizeof(analytic_record));
    const auto reordered_hashes = semantic::compute_content_hashes(
        reordered.data(), interleaved_header);
    if (!(reordered_hashes.brush != interleaved_hashes.brush &&
        reordered_hashes.analytic != interleaved_hashes.analytic &&
        reordered_hashes.path != interleaved_hashes.path)) {
        return false;
    }

    semantic_scene_builder scoped_builder(711U, 1U);
    std::uint32_t scoped_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    auto first_state = semantic_scene_builder::identity_state();
    auto second_state = first_state;
    second_state.opacity = 0.5F;
    std::uint32_t first_state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t second_state_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!scoped_builder.add_solid_brush(
            {0.2F, 0.5F, 0.9F, 1.0F}, 1.0F, scoped_brush) ||
        !scoped_builder.add_state(first_state, first_state_index) ||
        !scoped_builder.add_state(second_state, second_state_index) ||
        !scoped_builder.save(first_state_index) ||
        !scoped_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &primitive, 1U),
            std::span<const std::uint32_t>(&scoped_brush, 1U),
            {0.0F, 0.0F, 20.0F, 20.0F}) ||
        !scoped_builder.restore()) {
        return false;
    }
    std::vector<std::byte> scoped;
    if (!scoped_builder.build(scoped)) {
        return false;
    }
    const auto scoped_header = read<progpu_native_scene_header>(scoped, 0U);
    const auto scoped_hashes = semantic::compute_content_hashes(
        scoped.data(), scoped_header);
    const auto active_save_command = read<progpu_native_scene_command>(
        scoped, scoped_header.command_offset);
    if (active_save_command.kind != PROGPU_NATIVE_SCENE_COMMAND_SAVE ||
        active_save_command.state_index == PROGPU_NATIVE_SCENE_NO_INDEX) {
        return false;
    }
    auto state_resource_changed = scoped;
    const auto active_state_offset = static_cast<std::uint32_t>(
        scoped_header.resource_offset +
        active_save_command.state_index * scoped_header.resource_stride);
    auto active_state_resource = read<progpu_native_scene_resource>(
        state_resource_changed, active_state_offset);
    if (active_state_resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_STATE) {
        return false;
    }
    ++active_state_resource.generation;
    std::memcpy(
        state_resource_changed.data() + active_state_offset,
        &active_state_resource,
        sizeof(active_state_resource));
    const auto state_resource_hashes = semantic::compute_content_hashes(
        state_resource_changed.data(), scoped_header);
    if (!(state_resource_hashes.brush != scoped_hashes.brush &&
        state_resource_hashes.text_style == scoped_hashes.text_style &&
        state_resource_hashes.analytic != scoped_hashes.analytic &&
        state_resource_hashes.path != scoped_hashes.path &&
        state_resource_hashes.glyph == scoped_hashes.glyph &&
        state_resource_hashes.image == scoped_hashes.image &&
        state_resource_hashes.three_d == scoped_hashes.three_d)) {
        return false;
    }

    auto draw_state_changed = scoped;
    auto analytic_draw_command = read<progpu_native_scene_command>(
        draw_state_changed,
        scoped_header.command_offset + scoped_header.command_stride);
    if (analytic_draw_command.kind !=
        PROGPU_NATIVE_SCENE_COMMAND_DRAW_ANALYTIC) {
        return false;
    }
    analytic_draw_command.state_index = second_state_index;
    std::memcpy(
        draw_state_changed.data() + scoped_header.command_offset +
            scoped_header.command_stride,
        &analytic_draw_command,
        sizeof(analytic_draw_command));
    const auto draw_state_hashes = semantic::compute_content_hashes(
        draw_state_changed.data(), scoped_header);
    if (!(draw_state_hashes.brush != scoped_hashes.brush &&
        draw_state_hashes.analytic != scoped_hashes.analytic)) {
        return false;
    }

    auto scope_changed = scoped;
    auto save_command = active_save_command;
    save_command.state_index = second_state_index;
    std::memcpy(
        scope_changed.data() + scoped_header.command_offset,
        &save_command,
        sizeof(save_command));
    const auto scope_hashes = semantic::compute_content_hashes(
        scope_changed.data(), scoped_header);
    if (!(scope_hashes.brush != scoped_hashes.brush &&
        scope_hashes.text_style == scoped_hashes.text_style &&
        scope_hashes.analytic != scoped_hashes.analytic &&
        scope_hashes.path != scoped_hashes.path &&
        scope_hashes.glyph == scoped_hashes.glyph &&
        scope_hashes.image == scoped_hashes.image &&
        scope_hashes.three_d == scoped_hashes.three_d)) {
        return false;
    }

    semantic_scene_builder image_layer_builder(713U, 1U);
    std::uint32_t image_layer_brush = PROGPU_NATIVE_SCENE_NO_INDEX;
    std::uint32_t image_layer_image = PROGPU_NATIVE_SCENE_NO_INDEX;
    constexpr std::array<std::byte, 16U> image_layer_pixels{
        std::byte{0xff}, std::byte{0x00}, std::byte{0x00}, std::byte{0xff},
        std::byte{0x00}, std::byte{0xff}, std::byte{0x00}, std::byte{0xff},
        std::byte{0x00}, std::byte{0x00}, std::byte{0xff}, std::byte{0xff},
        std::byte{0xff}, std::byte{0xff}, std::byte{0xff}, std::byte{0xff}};
    progpu_native_scene_layer image_layer{};
    image_layer.flags = PROGPU_NATIVE_SCENE_LAYER_BOUNDS |
        PROGPU_NATIVE_SCENE_LAYER_FORCE_ISOLATION;
    image_layer.bounds = {20.0F, 0.0F, 20.0F, 20.0F};
    image_layer.opacity = 1.0F;
    image_layer.mask_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    image_layer.effect_resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    image_layer.content_revision = 1U;
    progpu_native_scene_image_draw image_draw{};
    image_draw.image_width = 2U;
    image_draw.image_height = 2U;
    image_draw.row_bytes = 8U;
    image_draw.sampling = PROGPU_NATIVE_IMAGE_SAMPLING_NEAREST;
    image_draw.source_rect = {0.0F, 0.0F, 2.0F, 2.0F};
    image_draw.destination_rect = {20.0F, 0.0F, 20.0F, 20.0F};
    image_draw.transform = semantic_scene_builder::identity_transform();
    image_draw.opacity = 1.0F;
    if (!image_layer_builder.add_solid_brush(
            {0.2F, 0.5F, 0.9F, 1.0F}, 1.0F, image_layer_brush) ||
        !image_layer_builder.draw_analytic(
            std::span<const progpu_native_analytic_primitive>(
                &primitive, 1U),
            std::span<const std::uint32_t>(&image_layer_brush, 1U),
            {0.0F, 0.0F, 20.0F, 20.0F}) ||
        !image_layer_builder.add_rgba8_image(
            2U,
            2U,
            8U,
            image_layer_pixels,
            image_layer_image) ||
        !image_layer_builder.push_layer(image_layer) ||
        !image_layer_builder.draw_image(
            image_layer_image,
            image_draw,
            {20.0F, 0.0F, 20.0F, 20.0F}) ||
        !image_layer_builder.pop_layer()) {
        return false;
    }
    std::vector<std::byte> image_layer_stream;
    if (!image_layer_builder.build(image_layer_stream)) {
        return false;
    }
    const auto image_layer_header = read<progpu_native_scene_header>(
        image_layer_stream, 0U);
    const auto image_layer_hashes = semantic::compute_content_hashes(
        image_layer_stream.data(), image_layer_header);
    auto changed_image_layer_stream = image_layer_stream;
    auto image_layer_command = read<progpu_native_scene_command>(
        changed_image_layer_stream,
        image_layer_header.command_offset + image_layer_header.command_stride);
    if (image_layer_command.kind != PROGPU_NATIVE_SCENE_COMMAND_PUSH_LAYER) {
        return false;
    }
    auto changed_image_layer = read<progpu_native_scene_layer>(
        changed_image_layer_stream, image_layer_command.payload_offset);
    ++changed_image_layer.content_revision;
    std::memcpy(
        changed_image_layer_stream.data() + image_layer_command.payload_offset,
        &changed_image_layer,
        sizeof(changed_image_layer));
    const auto changed_image_layer_hashes =
        semantic::compute_content_hashes(
            changed_image_layer_stream.data(), image_layer_header);
    return changed_image_layer_hashes.image != image_layer_hashes.image &&
        changed_image_layer_hashes.brush == image_layer_hashes.brush &&
        changed_image_layer_hashes.text_style ==
            image_layer_hashes.text_style &&
        changed_image_layer_hashes.analytic == image_layer_hashes.analytic &&
        changed_image_layer_hashes.path == image_layer_hashes.path &&
        changed_image_layer_hashes.glyph == image_layer_hashes.glyph &&
        changed_image_layer_hashes.three_d == image_layer_hashes.three_d;
}

bool semantic_scene_builder_records_retained_hit_test_index() {
    semantic_scene_builder builder(711U, 1U);
    progpu_native_hit_test_primitive primitive{};
    primitive.bounds_min = {0.0F, 0.0F};
    primitive.bounds_max = {20.0F, 10.0F};
    primitive.data0 = {0.0F, 0.0F, 20.0F, 10.0F};
    primitive.inverse_transform0 = {1.0F, 0.0F, 0.0F, 0.0F};
    primitive.inverse_transform1 = {0.0F, 1.0F, 0.0F, 0.0F};
    primitive.kind = PROGPU_NATIVE_HIT_TEST_RECTANGLE_FILL;
    primitive.flags = PROGPU_NATIVE_HIT_TEST_VISIBLE |
        PROGPU_NATIVE_HIT_TEST_VISIBLE_TO_INPUT;
    primitive.id = 42;
    const progpu_native_hit_test_node node{
        {0.0F, 0.0F},
        {20.0F, 10.0F},
        0U,
        0U,
        0U,
        1U};
    constexpr std::uint32_t primitive_index = 0U;
    std::uint32_t resource_index = PROGPU_NATIVE_SCENE_NO_INDEX;
    if (!builder.add_hit_test_index(
            std::span<const progpu_native_hit_test_primitive>(
                &primitive, 1U),
            std::span<const progpu_native_hit_test_node>(&node, 1U),
            std::span<const std::uint32_t>(&primitive_index, 1U),
            {},
            resource_index) ||
        resource_index != 0U) {
        return false;
    }
    std::vector<std::byte> stream;
    if (!builder.build(stream)) {
        return false;
    }
    const auto validated = scene::validate(stream.data(), stream.size());
    if (validated.status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return false;
    }
    const auto resource = read<progpu_native_scene_resource>(
        stream, validated.header.resource_offset);
    auto page = read<progpu_native_scene_hit_test_index>(
        stream, resource.payload_offset);
    const auto hashes = semantic::compute_content_hashes(
        stream.data(), validated.header);
    if (resource.kind != PROGPU_NATIVE_SCENE_RESOURCE_HIT_TEST_INDEX ||
        page.struct_size != sizeof(page) || page.primitive_count != 1U ||
        page.node_count != 1U || page.primitive_index_count != 1U ||
        hashes.hit_test == 0U) {
        return false;
    }

    // Input participation changes the retained hit hash but not geometry/layout.
    for (const std::uint32_t participation : std::array<std::uint32_t, 4U>{
            PROGPU_NATIVE_HIT_TEST_POINT_ONLY, PROGPU_NATIVE_HIT_TEST_REGION_ONLY,
            PROGPU_NATIVE_HIT_TEST_POINT_ONLY | PROGPU_NATIVE_HIT_TEST_REGION_ONLY, 16U}) {
        auto selected = stream;
        auto flagged = primitive;
        flagged.flags |= participation;
        std::memcpy(selected.data() + resource.auxiliary_offset + page.primitive_offset,
            &flagged, sizeof(flagged));
        const bool valid = participation == PROGPU_NATIVE_HIT_TEST_POINT_ONLY ||
            participation == PROGPU_NATIVE_HIT_TEST_REGION_ONLY;
        const auto selection = scene::validate(selected.data(), selected.size());
        if ((selection.status == PROGPU_NATIVE_STATUS_SUCCESS) != valid) return false;
        semantic_scene_builder selected_builder(711U, 2U);
        if (selected_builder.add_hit_test_index({&flagged, 1U}, {&node, 1U},
                {&primitive_index, 1U}, {}, resource_index) != valid) return false;
        // Hashes consume stable resource id/generation pairs, not raw bytes.
        // Publish the changed resource at a new generation as the producer must.
        if (valid) {
            std::vector<std::byte> selected_stream;
            if (!selected_builder.build(selected_stream)) return false;
            const auto selected_validation = scene::validate(selected_stream.data(), selected_stream.size());
            if (selected_validation.status != PROGPU_NATIVE_STATUS_SUCCESS ||
                semantic::compute_content_hashes(selected_stream.data(), selected_validation.header).hit_test == hashes.hit_test)
                return false;
        }
    }
    auto malformed = stream;
    page.node_count = 0U;
    std::memcpy(
        malformed.data() + resource.payload_offset,
        &page,
        sizeof(page));
    return scene::validate(malformed.data(), malformed.size()).status ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
}

bool semantic_scene_builder_band_partitioning_and_recorder_are_sound() {
    const auto splits = compute_band_splits(900U, 4U);
    if (splits.size() != 5U || splits.front() != 0U || splits.back() != 900U) return false;
    for (std::size_t i = 0U; i + 1U < splits.size(); ++i) {
        if (splits[i] >= splits[i + 1U]) return false;
        if (i + 2U < splits.size() && (splits[i + 1U] % 16U) != 0U) return false;
    }
    const auto empty_splits = compute_band_splits(0U, 4U);
    if (empty_splits.size() != 2U || empty_splits[0] != 0U || empty_splits[1] != 0U) return false;
    if (!active_bands_for_dirty_rows(empty_splits).empty()) return false;

    const auto splits_800 = compute_band_splits(800U, 4U);
    const auto dirty_mid = active_bands_for_dirty_rows(splits_800, std::pair<std::int32_t, std::int32_t>{210, 390});
    if (dirty_mid.size() != 1U || dirty_mid[0].band_index != 1U ||
        dirty_mid[0].y0 != 192U || dirty_mid[0].y1 != 400U) return false;
    const auto dirty_edge = active_bands_for_dirty_rows(splits_800, std::pair<std::int32_t, std::int32_t>{399, 401});
    if (dirty_edge.size() != 2U || dirty_edge[0].band_index != 1U || dirty_edge[1].band_index != 2U) return false;

    // Validate BAND_PRECULLED fails closed when DAMAGE_RECT is absent.
    progpu_native_scene_frame flag_frame{};
    flag_frame.struct_size = sizeof(flag_frame);
    flag_frame.width = 400U;
    flag_frame.height = 400U;
    flag_frame.dpi_scale = 1.0F;
    flag_frame.flags = PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED;
    progpu_native_scene_presentation resolved{};
    if (semantic::try_resolve_scene_presentation(flag_frame, resolved)) return false;
    flag_frame.flags = PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT | PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED;
    if (!semantic::try_resolve_scene_presentation(flag_frame, resolved)) return false;

    band_scene_recorder recorder(800U);
    constexpr std::array<std::pair<float, float>, 5U> rects{{{10.F, 20.F}, {110.F, 20.F},
        {210.F, 20.F}, {310.F, 20.F}, {88.F, 24.F}}};
    const auto draw_filtered = [&](const scene_band_range& band, semantic_scene_builder& builder) -> bool {
        for (const auto& [y, h] : rects) {
            if (y + h <= static_cast<float>(band.y0) || y >= static_cast<float>(band.y1)) continue;
            const progpu_native_analytic_primitive prim{
                PROGPU_NATIVE_PRIMITIVE_RECTANGLE, 0U, 8.F, y, 32.F, h, 0.F, 0.F,
                {1.F, 0.25F, 0.5F, 1.F}, semantic_scene_builder::identity_transform()};
            if (!builder.draw_analytic({&prim, 1U}, {}, {8.F, y, 32.F, h})) return false;
        }
        return true;
    };
    if (!recorder.record_in_bands(400U, 4U, 1U, draw_filtered)) return false;
    const auto bands = recorder.bands();
    if (bands.size() != 4U || bands[0].y0 != 0U || bands[3].y1 != 400U) return false;
    constexpr std::array<std::uint32_t, 4U> expected_draws{2U, 2U, 1U, 1U};
    for (std::size_t i = 0U; i < 4U; ++i) {
        if (bands[i].scene_id != 800U + i || bands[i].generation != 1U) return false;
        const auto valid = scene::validate(bands[i].stream, bands[i].stream_size);
        if (valid.status != PROGPU_NATIVE_STATUS_SUCCESS || valid.draw_count != expected_draws[i]) return false;
    }

    // Dirty-row filter on frame 2 should recycle buffers and emit only the intersecting band.
    if (!recorder.record_in_bands(400U, 4U, 2U, draw_filtered, std::pair<std::int32_t, std::int32_t>{220, 280})) {
        return false;
    }
    const auto dirty_bands = recorder.bands();
    if (dirty_bands.size() != 1U || dirty_bands[0].generation != 2U ||
        dirty_bands[0].y0 > 220U || dirty_bands[0].y1 < 280U) return false;
    return scene::validate(dirty_bands[0].stream, dirty_bands[0].stream_size).status ==
        PROGPU_NATIVE_STATUS_SUCCESS;
}

} // namespace progpu::native::tests
