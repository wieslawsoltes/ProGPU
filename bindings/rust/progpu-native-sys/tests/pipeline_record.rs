//! The record of pipeline keys: what one engine used, another engine reads back; a record of
//! another build or a truncated one is ignored.

mod common;

use progpu_native_sys::pipelines::{pipeline_record, pipeline_record_info, set_pipeline_record};
use progpu_native_sys::progpu::*;
use progpu_native_sys::scene_builder::*;
use progpu_native_sys::webgpu::WGPUTextureView;
use std::ffi::c_void;

const SIZE: u32 = 128;
const SCENE: u64 = 465;

/// A scene of rectangles of one brush.
unsafe fn scene(generation: u64) -> Vec<u8> {
    let builder = progpu_native_scene_builder_create(SCENE, generation);
    let state = progpu_native_scene_builder_identity_state();
    let mut state_index = 0;
    assert_ne!(0, progpu_native_scene_builder_add_state(builder, &state, &mut state_index));
    let color = progpu_native_color { r: 0.2, g: 0.5, b: 0.8, a: 1.0 };
    let mut brush = 0;
    assert_ne!(0, progpu_native_scene_builder_add_solid_brush(builder, color, 1.0, &mut brush));
    for index in 0..64 {
        let (x, y) = ((index % 8) as f32 * 16.0, (index / 8) as f32 * 16.0);
        let primitive = progpu_native_analytic_primitive {
            kind: PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE as u32,
            flags: 0,
            x,
            y,
            width: 12.0,
            height: 12.0,
            corner_radius: 3.0,
            stroke_thickness: 0.0,
            color: progpu_native_color { r: 0.0, g: 0.0, b: 0.0, a: 1.0 },
            transform: progpu_native_scene_builder_identity_transform(),
        };
        let bounds = progpu_native_image_rect { x, y, width: 12.0, height: 12.0 };
        assert_ne!(0, progpu_native_scene_builder_draw_analytic(builder, &primitive, 1, &brush, 1, bounds, state_index));
    }
    let mut stream = vec![0u8; progpu_native_scene_builder_required_stream_size(builder)];
    let mut written = 0;
    assert_ne!(0, progpu_native_scene_builder_build_into(builder, stream.as_mut_ptr() as *mut c_void, stream.len(), &mut written));
    stream.truncate(written);
    progpu_native_scene_builder_destroy(builder);
    stream
}

unsafe fn render(gpu: &common::Gpu, view: WGPUTextureView, generation: u64, update: bool) {
    if update {
        let stream = scene(generation);
        let mut scene_metrics: progpu_native_scene_metrics = std::mem::zeroed();
        scene_metrics.struct_size = std::mem::size_of::<progpu_native_scene_metrics>() as u32;
        let status = progpu_native_engine_update_scene(gpu.engine, stream.as_ptr() as *const c_void, stream.len(), &mut scene_metrics);
        assert_eq!(PROGPU_NATIVE_STATUS_SUCCESS, status);
    }
    let mut frame: progpu_native_scene_frame = std::mem::zeroed();
    frame.struct_size = std::mem::size_of::<progpu_native_scene_frame>() as u32;
    frame.width = SIZE;
    frame.height = SIZE;
    frame.dpi_scale = 1.0;
    frame.target_view = view as usize;
    frame.clear_color = progpu_native_color { r: 0.0, g: 0.0, b: 0.0, a: 1.0 };
    frame.scene_id = SCENE;
    frame.generation = generation;
    let mut metrics: progpu_native_scene_frame_metrics = std::mem::zeroed();
    metrics.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
    assert_eq!(PROGPU_NATIVE_STATUS_SUCCESS, progpu_native_engine_render_scene(gpu.engine, &frame, &mut metrics));
}

#[test]
fn a_record_round_trips_and_foreign_records_are_ignored() {
    let Some(gpu) = common::Gpu::new() else { return };
    // SAFETY: the calls of the C ABIs with the handles of the devices, on the owner thread.
    unsafe {
        let (_texture, view) = gpu.target(SIZE, SIZE);
        render(&gpu, view, 1, true);
        let info = pipeline_record_info(gpu.engine).unwrap();
        assert!(info.used_keys >= 2, "{info:?}");
        assert_eq!(0, info.key_mismatches);
        let record = pipeline_record(gpu.engine).unwrap();
        assert_eq!(32 + 24 * info.used_keys as usize, record.len());

        let Some(next) = common::Gpu::new() else { return };
        set_pipeline_record(next.engine, &record).unwrap();
        assert_eq!(info.used_keys, pipeline_record_info(next.engine).unwrap().stored_keys);

        let mut foreign = record.clone();
        foreign[8] ^= 1;
        set_pipeline_record(next.engine, &foreign).unwrap();
        assert_eq!(0, pipeline_record_info(next.engine).unwrap().stored_keys, "another build");
        set_pipeline_record(next.engine, &record[..record.len() - 1]).unwrap();
        assert_eq!(0, pipeline_record_info(next.engine).unwrap().stored_keys, "a truncated record");
        set_pipeline_record(next.engine, &[]).unwrap();
        assert_eq!(0, pipeline_record_info(next.engine).unwrap().stored_keys, "an empty record");
    }
}
