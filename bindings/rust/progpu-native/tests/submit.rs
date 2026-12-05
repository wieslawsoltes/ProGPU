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

fn square_glyph_outline(size: f32) -> (progpu_native_scene_glyph_outline, [progpu_native_path_segment; 4]) {
    let pt = |x: f32, y: f32| progpu_native_point { x, y };
    let line = |a: progpu_native_point, b: progpu_native_point| progpu_native_path_segment {
        p0: a,
        p1: b,
        p2: pt(0.0, 0.0),
        p3: pt(0.0, 0.0),
        kind: PROGPU_NATIVE_PATH_SEGMENT_LINE as u32,
        pad0: 0,
        pad1: 0,
        pad2: 0,
    };
    let p00 = pt(0.0, 0.0);
    let p10 = pt(size, 0.0);
    let p11 = pt(size, size);
    let p01 = pt(0.0, size);
    let outline = progpu_native_scene_glyph_outline {
        segment_offset: 0,
        segment_count: 4,
        min_x: 0.0,
        min_y: 0.0,
        max_x: size,
        max_y: size,
        raster_scale: 1.0,
        subpixel_x: 0.0,
    };
    (outline, [line(p00, p10), line(p10, p11), line(p11, p01), line(p01, p00)])
}

#[test]
fn compact_glyph_run_renders_identically_to_full_styled_glyph_run() {
    let Some(gpu) = common::Gpu::new() else { return };
    let (outline, segments) = square_glyph_outline(10.0);
    let style = progpu_native_scene_text_style {
        color: progpu_native_color { r: 0.2, g: 0.85, b: 0.4, a: 1.0 },
        text_rendering_mode: PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE as u32,
        coverage_transfer: 0,
        reserved1: 0,
        reserved2: 0,
    };
    let bounds = progpu_native_image_rect { x: 4.0, y: 8.0, width: 40.0, height: 14.0 };
    // Glyph outlines are Y-up (TrueType convention), so a [0..10]x[0..10] outline at y=20 paints y in [10..20].
    let positions = [(4.0f32, 20.0f32), (18.0, 20.0), (32.0, 20.0)];

    // Full 64-byte positioned glyph stream.
    let mut full_writer = SceneWriter::new(SCENE + 10, 1).unwrap();
    let full_res = full_writer.add_glyph_outlines(&[outline], &segments).unwrap();
    let full_style = full_writer.add_text_style(&style).unwrap();
    let full_glyphs: Vec<progpu_native_positioned_glyph> = positions
        .iter()
        .map(|&(x, y)| progpu_native_positioned_glyph {
            outline_index: 0,
            reserved: 0,
            position: progpu_native_point { x, y },
            basis_x: progpu_native_point { x: 1.0, y: 0.0 },
            basis_y: progpu_native_point { x: 0.0, y: 1.0 },
            color: style.color,
            atlas_to_logical_scale: 1.0,
            bold_offset: 0.0,
            italic_skew: 0.0,
            reserved2: 0.0,
        })
        .collect();
    full_writer.draw_glyph_run(full_res, &full_glyphs, bounds, NO_INDEX, full_style).unwrap();
    let full_bytes = full_writer.build().unwrap().to_vec();

    // Compact 12-byte glyph stream.
    let mut compact_writer = SceneWriter::new(SCENE + 11, 1).unwrap();
    let compact_res = compact_writer.add_glyph_outlines(&[outline], &segments).unwrap();
    let compact_style = compact_writer.add_text_style(&style).unwrap();
    let compact_glyphs: Vec<progpu_native_compact_glyph> =
        positions.iter().map(|&(x, y)| progpu_native_compact_glyph { outline_index: 0, x, y }).collect();
    // Invalid scale / unstyled rejected by SceneWriter.
    assert!(compact_writer.draw_compact_glyph_run(compact_res, &compact_glyphs, 0.0, bounds, NO_INDEX, compact_style).is_err());
    assert!(compact_writer.draw_compact_glyph_run(compact_res, &compact_glyphs, 1.0, bounds, NO_INDEX, NO_INDEX).is_err());
    compact_writer.draw_compact_glyph_run(compact_res, &compact_glyphs, 1.0, bounds, NO_INDEX, compact_style).unwrap();
    let compact_bytes = compact_writer.build().unwrap().to_vec();
    assert!(compact_bytes.len() < full_bytes.len(), "compact stream must be smaller than full stream");

    let (t_full, v_full) = gpu.target(SIZE, SIZE);
    let (t_compact, v_compact) = gpu.target(SIZE, SIZE);
    let (px_full, px_compact) = unsafe {
        submit_scene_stream(gpu.engine, &frame(v_full as usize), &full_bytes).unwrap();
        let a = gpu.read_rgba8(t_full, SIZE, SIZE);
        submit_scene_stream(gpu.engine, &frame(v_compact as usize), &compact_bytes).unwrap();
        let b = gpu.read_rgba8(t_compact, SIZE, SIZE);
        (a, b)
    };
    assert_eq!(px_full, px_compact, "compact glyph run must render identically to full styled glyph run");
    // Verify the glyph actually painted green pixels inside the first square [4..14, 10..20] at (9, 15).
    let i = ((15 * SIZE + 9) * 4) as usize;
    assert!(px_compact[i + 1] > 180, "expected green glyph pixel at (9,15), got {:?}", &px_compact[i..i + 4]);
}

#[test]
fn hybrid_upright_and_rotated_glyph_runs_render_together() {
    let Some(gpu) = common::Gpu::new() else { return };
    let (outline, segments) = square_glyph_outline(10.0);
    let green = progpu_native_scene_text_style {
        color: progpu_native_color { r: 0.1, g: 0.9, b: 0.2, a: 1.0 },
        text_rendering_mode: PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE as u32,
        coverage_transfer: 0,
        reserved1: 0,
        reserved2: 0,
    };
    let red = progpu_native_scene_text_style {
        color: progpu_native_color { r: 0.95, g: 0.15, b: 0.1, a: 1.0 },
        text_rendering_mode: PROGPU_NATIVE_SCENE_TEXT_GRAYSCALE as u32,
        coverage_transfer: 0,
        reserved1: 0,
        reserved2: 0,
    };

    let build_scene = |generation: u64| -> Vec<u8> {
        let mut writer = SceneWriter::new(SCENE + 12, generation).unwrap();
        let res = writer.add_glyph_outlines(&[outline], &segments).unwrap();
        let s_green = writer.add_text_style(&green).unwrap();
        let s_red = writer.add_text_style(&red).unwrap();

        // Upright compact glyph run (>= 64 glyphs so steady-state hybrid 32B+96B split engages).
        // First glyph at (6, 20) -> covers x in [6..16], y in [10..20].
        let mut upright_glyphs = Vec::with_capacity(64);
        for idx in 0..64u32 {
            upright_glyphs.push(progpu_native_compact_glyph {
                outline_index: 0,
                x: 6.0 + (idx % 4) as f32 * 0.25,
                y: 20.0,
            });
        }
        writer
            .draw_compact_glyph_run(
                res,
                &upright_glyphs,
                1.0,
                progpu_native_image_rect { x: 6.0, y: 10.0, width: 12.0, height: 10.0 },
                NO_INDEX,
                s_green,
            )
            .unwrap();

        // Rotated 90-degree glyph at (40, 36): local x in [0..10], y in [-10..0],
        // basis_x=(0,1), basis_y=(-1,0) -> screen x in [40..50], y in [36..46].
        let rotated = progpu_native_positioned_glyph {
            outline_index: 0,
            reserved: 0,
            position: progpu_native_point { x: 40.0, y: 36.0 },
            basis_x: progpu_native_point { x: 0.0, y: 1.0 },
            basis_y: progpu_native_point { x: -1.0, y: 0.0 },
            color: red.color,
            atlas_to_logical_scale: 1.0,
            bold_offset: 0.0,
            italic_skew: 0.0,
            reserved2: 0.0,
        };
        writer
            .draw_glyph_run(
                res,
                &[rotated],
                progpu_native_image_rect { x: 38.0, y: 34.0, width: 14.0, height: 14.0 },
                NO_INDEX,
                s_red,
            )
            .unwrap();

        writer.build().unwrap().to_vec()
    };

    let (texture, view) = gpu.target(SIZE, SIZE);
    // Submit two generations so generation 2 exercises the steady-state hybrid
    // direct-upright (32B) + rotated (96B) path once native_text_upright_pipeline is warm.
    let bytes2 = build_scene(2);
    let pixels = unsafe {
        let bytes1 = build_scene(1);
        submit_scene_stream(gpu.engine, &frame(view as usize), &bytes1).unwrap();
        submit_scene_stream(gpu.engine, &frame(view as usize), &bytes2).unwrap();
        gpu.read_rgba8(texture, SIZE, SIZE)
    };
    let px = |x: u32, y: u32| {
        let i = ((y * SIZE + x) * 4) as usize;
        [pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]]
    };
    let g = px(11, 15);
    let r = px(45, 41);
    assert!(g[1] > 180 && g[0] < 60, "expected upright green glyph at (11,15), got {g:?}");
    assert!(r[0] > 180 && r[1] < 60, "expected rotated red glyph at (45,41), got {r:?}");

    // Re-rendering the same stream into a resized target rebuilds semantic_glyph_page
    // and must keep uses_upright_fast / first_instance consistent.
    let resized = SIZE + 16;
    let (texture_r, view_r) = gpu.target(resized, resized);
    let mut frame_r = frame(view_r as usize);
    frame_r.width = resized;
    frame_r.height = resized;
    let pixels_r = unsafe {
        submit_scene_stream(gpu.engine, &frame_r, &bytes2).unwrap();
        gpu.read_rgba8(texture_r, resized, resized)
    };
    let px_r = |x: u32, y: u32| {
        let i = ((y * resized + x) * 4) as usize;
        [pixels_r[i], pixels_r[i + 1], pixels_r[i + 2], pixels_r[i + 3]]
    };
    let gr = px_r(11, 15);
    let rr = px_r(45, 41);
    assert!(gr[1] > 180 && gr[0] < 60, "expected resized upright green glyph at (11,15), got {gr:?}");
    assert!(rr[0] > 180 && rr[1] < 60, "expected resized rotated red glyph at (45,41), got {rr:?}");
}

#[test]
fn inlined_group_page_layer_composites_preserve_blend_and_z_order() {
    let Some(gpu) = common::Gpu::new() else { return };
    let identity = unsafe { progpu_native_scene_builder_identity_transform() };

    let mut writer = SceneWriter::new(SCENE + 13, 1).unwrap();
    let bg_blue = writer.add_solid_brush(progpu_native_color { r: 0.0, g: 0.0, b: 1.0, a: 1.0 }, 1.0).unwrap();
    let layer_red = writer.add_solid_brush(progpu_native_color { r: 1.0, g: 0.0, b: 0.0, a: 1.0 }, 1.0).unwrap();
    let top_green = writer.add_solid_brush(progpu_native_color { r: 0.0, g: 1.0, b: 0.0, a: 1.0 }, 1.0).unwrap();

    let rect = |x: f32, y: f32, w: f32, h: f32| progpu_native_analytic_primitive {
        kind: PROGPU_NATIVE_PRIMITIVE_RECTANGLE as u32,
        flags: 0,
        x,
        y,
        width: w,
        height: h,
        corner_radius: 0.0,
        stroke_thickness: 0.0,
        color: progpu_native_color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 },
        transform: identity,
    };

    // Root background blue across [0..64, 0..64].
    writer
        .draw_analytic(
            &[rect(0.0, 0.0, 64.0, 64.0)],
            &[bg_blue],
            progpu_native_image_rect { x: 0.0, y: 0.0, width: 64.0, height: 64.0 },
            NO_INDEX,
        )
        .unwrap();

    // Two translucent bounded layers (eligible for group_page & root-span composite inlining).
    for offset in [4.0f32, 34.0f32] {
        let bounds = progpu_native_image_rect { x: offset, y: 8.0, width: 22.0, height: 22.0 };
        let layer = progpu_native_scene_layer {
            struct_size: std::mem::size_of::<progpu_native_scene_layer>() as u32,
            flags: PROGPU_NATIVE_SCENE_LAYER_BOUNDS as u32,
            bounds,
            opacity: 0.5,
            blend_mode: PROGPU_NATIVE_BLEND_SRC_OVER as u32,
            mask_resource_index: NO_INDEX,
            effect_resource_index: NO_INDEX,
            content_revision: 0,
            composite_revision: 0,
            reserved0: 0,
            reserved1: NO_INDEX,
        };
        writer.push_layer(&layer).unwrap();
        writer.draw_analytic(&[rect(offset, 8.0, 22.0, 22.0)], &[layer_red], bounds, NO_INDEX).unwrap();
        writer.pop_layer().unwrap();
    }

    // Root foreground green overlapping part of the first layer at [14..26, 14..26].
    writer
        .draw_analytic(
            &[rect(14.0, 14.0, 12.0, 12.0)],
            &[top_green],
            progpu_native_image_rect { x: 14.0, y: 14.0, width: 12.0, height: 12.0 },
            NO_INDEX,
        )
        .unwrap();

    let bytes = writer.build().unwrap().to_vec();
    let (texture, view) = gpu.target(SIZE, SIZE);
    let pixels = unsafe {
        submit_scene_stream(gpu.engine, &frame(view as usize), &bytes).unwrap();
        gpu.read_rgba8(texture, SIZE, SIZE)
    };
    let px = |x: u32, y: u32| {
        let i = ((y * SIZE + x) * 4) as usize;
        [pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]]
    };
    // Outside layers: pure blue.
    let bg = px(2, 2);
    assert!(bg[2] > 240 && bg[0] < 10 && bg[1] < 10, "expected blue bg at (2,2), got {bg:?}");
    // Inside first layer (not covered by green): 50% red over blue -> purple (r~128, b~128).
    let blended1 = px(8, 12);
    assert!(
        blended1[0] > 95 && blended1[0] < 165 && blended1[2] > 95 && blended1[2] < 165 && blended1[1] < 15,
        "expected 50% red over blue at (8,12), got {blended1:?}"
    );
    // Inside second layer: also 50% red over blue.
    let blended2 = px(44, 16);
    assert!(
        blended2[0] > 95 && blended2[0] < 165 && blended2[2] > 95 && blended2[2] < 165 && blended2[1] < 15,
        "expected 50% red over blue at (44,16), got {blended2:?}"
    );
    // Where top green overlaps first layer: MUST be green on top (proves z-order preserved!).
    let fg = px(18, 18);
    assert!(fg[1] > 240 && fg[0] < 10 && fg[2] < 10, "expected top green over layer at (18,18), got {fg:?}");
}
