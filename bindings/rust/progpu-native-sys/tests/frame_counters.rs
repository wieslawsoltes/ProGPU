//! The frame counters: a frame counts what it created, uploaded and encoded, and the same scene
//! rendered again creates no pipeline and writes no texture.

mod common;

use progpu_native_sys::counters::frame_counters;
use progpu_native_sys::progpu::*;
use progpu_native_sys::scene_builder::*;
use progpu_native_sys::webgpu::WGPUTextureView;
use std::ffi::c_void;

const SIZE: u32 = 128;
const SCENE: u64 = 463;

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
fn an_unchanged_frame_creates_no_pipeline_and_writes_no_texture() {
    let Some(gpu) = common::Gpu::new() else { return };
    // SAFETY: the calls of the C ABIs with the handles of the device, on the owner thread.
    unsafe {
        let before = frame_counters(gpu.engine).expect("the counters of a new engine");
        assert_eq!(0, before.frame_index, "no frame is published before the first render");
        assert_eq!(0, before.render_pipelines_total, "creating the engine waits for no pipeline: {before:?}");
        assert_eq!(0, before.shader_modules_total, "creating the engine compiles no shader module eagerly: {before:?}");

        let (_texture, view) = gpu.target(SIZE, SIZE);
        render(&gpu, view, 1, true);
        let first = frame_counters(gpu.engine).unwrap();
        assert_eq!(1, first.frame_index);
        assert!(first.render_pass_count > 0, "{first:?}");
        assert!(first.draw_call_count > 0, "{first:?}");
        assert!(first.submit_count > 0, "{first:?}");
        assert!(first.buffer_upload_bytes > 0 && first.buffer_write_count > 0, "{first:?}");
        assert!(first.encode_nanoseconds > 0, "{first:?}");
        assert!(first.render_pipelines_total >= before.render_pipelines_total);

        render(&gpu, view, 1, false);
        let second = frame_counters(gpu.engine).unwrap();
        assert_eq!(2, second.frame_index);
        assert_eq!(0, second.render_pipelines_created, "{second:?}");
        assert_eq!(0, second.compute_pipelines_created, "{second:?}");
        assert_eq!(0, second.shader_modules_created, "{second:?}");
        assert_eq!(0, second.pipeline_create_nanoseconds, "{second:?}");
        assert_eq!(0, second.texture_upload_bytes, "{second:?}");
        assert_eq!(0, second.glyphs_rasterized, "{second:?}");
        assert!(second.buffer_upload_bytes < first.buffer_upload_bytes, "{first:?} {second:?}");
        assert_eq!(first.render_pipelines_total, second.render_pipelines_total);
        assert_eq!(0, second.groups_reencoded);

        let again = frame_counters(gpu.engine).unwrap();
        assert_eq!(second.frame_index, again.frame_index, "reading resets nothing");
        assert_eq!(second.buffer_upload_bytes, again.buffer_upload_bytes);
    }
}

#[test]
fn a_short_structure_is_refused() {
    let Some(gpu) = common::Gpu::new() else { return };
    // SAFETY: the calls of the C ABI with the engine of the device.
    unsafe {
        let mut short: progpu_native_frame_counters = std::mem::zeroed();
        short.struct_size = 8;
        assert_eq!(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            progpu_native_engine_read_frame_counters(gpu.engine, &mut short)
        );
    }
}
