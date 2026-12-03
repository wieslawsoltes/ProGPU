//! One call per frame: a stream written in Rust and submitted renders what the same stream
//! updated and rendered renders.

#[allow(dead_code)]
#[path = "../../progpu-native-sys/tests/common/mod.rs"]
mod common;

use progpu_native::{submit_scene_stream, SceneWriter};
use progpu_native_sys::progpu::*;
use progpu_native_sys::scene_builder::progpu_native_scene_builder_identity_transform;
use std::ffi::c_void;

const SIZE: u32 = 64;
const SCENE: u64 = 4681;
const NO_INDEX: u32 = PROGPU_NATIVE_SCENE_NO_INDEX as u32;

fn stream(generation: u64) -> Vec<u8> {
    let mut writer = SceneWriter::new(SCENE, generation).unwrap();
    let brush = writer.add_solid_brush(progpu_native_color { r: 0.9, g: 0.3, b: 0.1, a: 1.0 }, 1.0).unwrap();
    for index in 0..6u32 {
        let primitive = progpu_native_analytic_primitive {
            kind: if index % 2 == 0 { PROGPU_NATIVE_PRIMITIVE_RECTANGLE } else { PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE } as u32,
            flags: 0,
            x: (index * 10 + 1) as f32,
            y: (index * 7 + 2) as f32,
            width: 9.0,
            height: 9.0,
            corner_radius: 2.0,
            stroke_thickness: 0.0,
            color: progpu_native_color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 },
            // SAFETY: a plain function of the C ABI.
            transform: unsafe { progpu_native_scene_builder_identity_transform() },
        };
        let bounds = progpu_native_image_rect { x: primitive.x, y: primitive.y, width: 9.0, height: 9.0 };
        writer.draw_analytic(&[primitive], &[brush], bounds, NO_INDEX).unwrap();
    }
    writer.build().unwrap().to_vec()
}

fn frame(view: usize) -> progpu_native_scene_frame {
    // SAFETY: an all-zero frame is a valid start.
    let mut frame: progpu_native_scene_frame = unsafe { std::mem::zeroed() };
    frame.struct_size = std::mem::size_of::<progpu_native_scene_frame>() as u32;
    frame.width = SIZE;
    frame.height = SIZE;
    frame.dpi_scale = 1.0;
    frame.target_view = view;
    frame.clear_color = progpu_native_color { r: 0.0, g: 0.0, b: 0.0, a: 1.0 };
    frame.scene_id = SCENE;
    frame.generation = 1;
    frame
}

#[test]
fn a_submitted_stream_renders_what_its_update_and_render_render() {
    let bytes = stream(1);
    let Some(reference) = common::Gpu::new() else { return };
    let (reference_texture, reference_view) = reference.target(SIZE, SIZE);
    // SAFETY: the calls of the C ABI with the handles of the device, on the owner thread.
    let expected = unsafe {
        let mut scene_metrics: progpu_native_scene_metrics = std::mem::zeroed();
        scene_metrics.struct_size = std::mem::size_of::<progpu_native_scene_metrics>() as u32;
        let status =
            progpu_native_engine_update_scene(reference.engine, bytes.as_ptr() as *const c_void, bytes.len(), &mut scene_metrics);
        assert_eq!(PROGPU_NATIVE_STATUS_SUCCESS, status);
        let mut metrics: progpu_native_scene_frame_metrics = std::mem::zeroed();
        metrics.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_render_scene(reference.engine, &frame(reference_view as usize), &mut metrics)
        );
        reference.read_rgba8(reference_texture, SIZE, SIZE)
    };

    let Some(gpu) = common::Gpu::new() else { return };
    let (texture, view) = gpu.target(SIZE, SIZE);
    let mut target = frame(view as usize);
    // The stream names its scene and generation; the frame's are not read.
    target.scene_id = 1;
    target.generation = 7;
    // SAFETY: the engine and the view are alive on this thread.
    unsafe {
        let metrics = submit_scene_stream(gpu.engine, &target, &bytes).unwrap();
        assert!(metrics.draw_call_count > 0);
        assert_eq!(expected, gpu.read_rgba8(texture, SIZE, SIZE));
        submit_scene_stream(gpu.engine, &target, &bytes).unwrap();
        assert_eq!(expected, gpu.read_rgba8(texture, SIZE, SIZE), "the same stream again");
        assert!(submit_scene_stream(gpu.engine, &target, &bytes[..8]).is_err(), "a stream without its header");
    }
}
