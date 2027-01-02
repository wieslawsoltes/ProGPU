use progpu_native::{NativeEffectGraph, NativeExternalTextureLease, NativeSpatialIndex, SpatialMarqueeMode, SpatialMarqueeShape};
use progpu_native_sys::effect_graph::{
    PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA8_UNORM, PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CONTENT,
    PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL, progpu_native_effect_graph_desc,
    progpu_native_effect_graph_input_binding, progpu_native_effect_graph_pass_desc,
};
use progpu_native_sys::external_texture::{
    PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_LIMITED, PROGPU_NATIVE_EXTERNAL_FORMAT_NV12,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW, progpu_native_external_texture_desc,
};
use progpu_native_sys::spatial_index::{
    PROGPU_NATIVE_SPATIAL_ENTITY_RECT, progpu_native_spatial_entity,
};

#[test]
fn native_spatial_index_links_and_queries_across_c_abi() {
    let mut index = NativeSpatialIndex::new(64, 32).expect("spatial index creates");
    let entities = [
        progpu_native_spatial_entity {
            min_x: 0.0,
            min_y: 0.0,
            max_x: 100.0,
            max_y: 100.0,
            entity_id: 10,
            owner_id: 1,
            z_order: 1,
            kind_flags: PROGPU_NATIVE_SPATIAL_ENTITY_RECT,
        },
        progpu_native_spatial_entity {
            min_x: 20.0,
            min_y: 20.0,
            max_x: 80.0,
            max_y: 80.0,
            entity_id: 20,
            owner_id: 2,
            z_order: 5,
            kind_flags: PROGPU_NATIVE_SPATIAL_ENTITY_RECT,
        },
    ];
    index.upload_entities(&entities, &[], &[]).expect("upload succeeds");
    index.build_or_refit(false, true).expect("build succeeds");

    let (hits, total) = index.query_point(50.0, 50.0, 0.0, 0, None, 4).expect("point query succeeds");
    assert_eq!(total, 2);
    assert_eq!(hits[0].entity_id, 20);
    assert_eq!(hits[1].entity_id, 10);

    let (win_hits, win_total) = index
        .query_marquee(10.0, 10.0, 90.0, 90.0, SpatialMarqueeMode::Window, SpatialMarqueeShape::Rect, 0, None, 8)
        .expect("marquee window succeeds");
    assert_eq!(win_total, 1);
    assert_eq!(win_hits[0].entity_id, 20);

    let (_cross_hits, cross_total) = index
        .query_marquee(10.0, 10.0, 90.0, 90.0, SpatialMarqueeMode::Crossing, SpatialMarqueeShape::Rect, 0, None, 8)
        .expect("marquee crossing succeeds");
    assert_eq!(cross_total, 2);
}

#[test]
fn native_effect_graph_and_external_texture_validate_across_c_abi() {
    let wgsl = b"@vertex fn vs_main(@builtin(vertex_index) i: u32) -> @builtin(position) vec4<f32> { return vec4<f32>(0.0); } @fragment fn fs_main() -> @location(0) vec4<f32> { return vec4<f32>(1.0); }\0";
    let mut pass = progpu_native_effect_graph_pass_desc {
        uniform_size: 16,
        wgsl: wgsl.as_ptr().cast(),
        wgsl_size: wgsl.len() - 1,
        input_count: 1,
        output_slot: PROGPU_NATIVE_EFFECT_GRAPH_OUTPUT_FINAL,
        target_format: PROGPU_NATIVE_EFFECT_GRAPH_FORMAT_RGBA8_UNORM,
        ..Default::default()
    };
    pass.inputs[0] = progpu_native_effect_graph_input_binding {
        source_kind: PROGPU_NATIVE_EFFECT_GRAPH_INPUT_CONTENT,
        slot_index: 0,
    };
    let graph_desc = progpu_native_effect_graph_desc {
        pass_count: 1,
        intermediate_slot_count: 0,
        structural_hash: 0x1234_5678,
        passes: &pass,
        ..Default::default()
    };
    NativeEffectGraph::validate_desc(&graph_desc).expect("valid effect graph desc passes C ABI validation");

    let ext_desc = progpu_native_external_texture_desc {
        handle_kind: PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW,
        pixel_format: PROGPU_NATIVE_EXTERNAL_FORMAT_NV12,
        color_space: PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_LIMITED,
        width: 1920,
        height: 1080,
        resource_id: 42,
        generation: 1,
        primary_handle: 0x1000,
        secondary_handle: 0x2000,
        ..Default::default()
    };
    NativeExternalTextureLease::validate_desc(&ext_desc)
        .expect("valid NV12 external texture desc passes C ABI validation");
}
