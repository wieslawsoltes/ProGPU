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

#[test]
fn perspective_layer_projects_trapezoid_and_clips_behind_camera() {
    let Some(gpu) = common::Gpu::new() else { return };
    let (texture, view) = gpu.target(SIZE, SIZE);
    let identity = unsafe { progpu_native_scene_builder_identity_transform() };

    let render_with_matrix = |generation: u64, m: [f32; 9]| -> Vec<u8> {
        let mut writer = SceneWriter::new(SCENE + 1, generation).unwrap();
        let red = writer.add_solid_brush(progpu_native_color { r: 1.0, g: 0.0, b: 0.0, a: 1.0 }, 1.0).unwrap();
        let blue = writer.add_solid_brush(progpu_native_color { r: 0.0, g: 0.0, b: 1.0, a: 1.0 }, 1.0).unwrap();
        let persp = progpu_native_scene_perspective_composite {
            struct_size: std::mem::size_of::<progpu_native_scene_perspective_composite>() as u32,
            sampling: PROGPU_NATIVE_IMAGE_SAMPLING_LINEAR as u32,
            flags: 0,
            reserved: 0,
            m11: m[0],
            m12: m[1],
            m13: m[2],
            m21: m[3],
            m22: m[4],
            m23: m[5],
            m31: m[6],
            m32: m[7],
            m33: m[8],
            reserved0: 0,
        };
        let persp_res = writer.add_perspective_composite(&persp).unwrap();
        let layer = progpu_native_scene_layer {
            struct_size: std::mem::size_of::<progpu_native_scene_layer>() as u32,
            flags: (PROGPU_NATIVE_SCENE_LAYER_BOUNDS | PROGPU_NATIVE_SCENE_LAYER_PERSPECTIVE) as u32,
            bounds: progpu_native_image_rect { x: 0.0, y: 0.0, width: 40.0, height: 40.0 },
            opacity: 1.0,
            blend_mode: PROGPU_NATIVE_BLEND_SRC_OVER as u32,
            mask_resource_index: NO_INDEX,
            effect_resource_index: NO_INDEX,
            content_revision: 0,
            composite_revision: 0,
            reserved0: 0,
            reserved1: persp_res,
        };
        writer.push_layer(&layer).unwrap();
        // Left half red [0..20], right half blue [20..40].
        let rect = |x: f32, w: f32| progpu_native_analytic_primitive {
            kind: PROGPU_NATIVE_PRIMITIVE_RECTANGLE as u32,
            flags: 0,
            x,
            y: 0.0,
            width: w,
            height: 40.0,
            corner_radius: 0.0,
            stroke_thickness: 0.0,
            color: progpu_native_color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 },
            transform: identity,
        };
        writer
            .draw_analytic(
                &[rect(0.0, 20.0)],
                &[red],
                progpu_native_image_rect { x: 0.0, y: 0.0, width: 20.0, height: 40.0 },
                NO_INDEX,
            )
            .unwrap();
        writer
            .draw_analytic(
                &[rect(20.0, 20.0)],
                &[blue],
                progpu_native_image_rect { x: 20.0, y: 0.0, width: 20.0, height: 40.0 },
                NO_INDEX,
            )
            .unwrap();
        writer.pop_layer().unwrap();
        let bytes = writer.build().unwrap().to_vec();
        let target = frame(view as usize);
        unsafe {
            submit_scene_stream(gpu.engine, &target, &bytes).unwrap();
            gpu.read_rgba8(texture, SIZE, SIZE)
        }
    };

    // Map local [0..40]x[0..40] with strong perspective tilt along X:
    // At x=0: w=1.0 -> y in [12, 52] (height 40)
    // At x=40: w=2.0 -> (x', y') = (12+40, 32 +/- 20) / 2 -> x=32.. wait:
    // Keep x linear at w: X(0)=12, X(40)=52; Y(x,0)=12*(w-1)+...
    // Simpler: center at (20,20) -> screen (32,32), tilt around Y so left edge (x=0) has w=0.8 (taller),
    // right edge (x=40) has w=1.6 (shorter):
    //   tx = (x - 20) + 32 * w
    //   ty = (y - 20) + 32 * w
    //   w  = 0.8 + 0.02 * x
    // Row-major columns:
    //   m13 = 0.02, m23 = 0, m33 = 0.8
    //   m11 = 1 + 32*0.02 = 1.64, m21 = 0, m31 = -20 + 32*0.8 = 5.6
    //   m12 = 32*0.02 = 0.64,     m22 = 1, m32 = -20 + 32*0.8 = 5.6
    let pixels = render_with_matrix(1, [1.64, 0.64, 0.02, 0.0, 1.0, 0.0, 5.6, 5.6, 0.8]);
    let px = |x: u32, y: u32| {
        let i = ((y * SIZE + x) * 4) as usize;
        [pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]]
    };
    // At x=0 (left edge), screen X = (0 + 32*0.8)/0.8 - 20/0.8 = 7, Y spans [7, 57].
    // At x=40 (right edge), screen X = 32 + 20/1.6 = 44.5, Y spans [19.5, 44.5].
    // At x=20 (red/blue boundary!), w = 1.2, screen X = 32!
    // Notice screen midpoint of [7, 44.5] is 25.75, while projective midpoint (x=20) is at X=32!
    // Check foreshortening: at X=10 (left/tall), Y=12 is inside (red); at X=42 (right/short), Y=12 is outside (black).
    let left_top = px(10, 12);
    assert!(left_top[0] > 200 && left_top[2] < 30, "expected red at tall left edge (10,12), got {left_top:?}");
    let right_top_outside = px(42, 12);
    assert!(right_top_outside[0] < 10 && right_top_outside[2] < 10, "expected background outside tapered right edge (42,12), got {right_top_outside:?}");
    // Perspective-correct midpoint check: X=28 is RIGHT of affine midpoint (25.75) yet LEFT of projective midpoint (32) -> MUST be red!
    let persp_mid = px(28, 32);
    assert!(persp_mid[0] > 200 && persp_mid[2] < 30, "expected red at projective-left X=28 (proving projectiveQ), got {persp_mid:?}");
    // X=38 is right of projective midpoint (32) -> MUST be blue!
    let right_mid = px(38, 32);
    assert!(right_mid[2] > 200 && right_mid[0] < 30, "expected blue at right half (38,32), got {right_mid:?}");

    // Behind-camera (w < 0 everywhere) draws nothing (stays black).
    let behind = render_with_matrix(2, [1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, -1.0]);
    assert!(
        behind.chunks_exact(4).all(|p| p[0] == 0 && p[1] == 0 && p[2] == 0),
        "behind-camera perspective layer must draw nothing"
    );
}
