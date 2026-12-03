//! Verifies zero-copy borrowed scene rendering (`progpu_native_engine_render_scene_borrowed`),
//! `progpu_native_engine_trim_memory`, and 2 KB page-hash range uploads for buffers > 64 KB.

mod common;

use progpu_native_sys::progpu::*;
use progpu_native_sys::scene_builder::*;
use std::ffi::c_void;

const WIDTH: u32 = 128;
const HEIGHT: u32 = 96;

fn color_of(index: usize) -> progpu_native_color {
    progpu_native_color {
        r: (index % 7) as f32 / 6.0,
        g: (index % 5) as f32 / 4.0,
        b: (index % 3) as f32 / 2.0,
        a: 1.0,
    }
}

unsafe fn build_rect_scene(
    scene_id: u64,
    generation: u64,
    count: usize,
    changed: Option<usize>,
) -> Vec<u8> {
    let builder = progpu_native_scene_builder_create(scene_id, generation);
    assert!(!builder.is_null());
    let state = progpu_native_scene_builder_identity_state();
    let mut state_index = 0;
    assert_ne!(0, progpu_native_scene_builder_add_state(builder, &state, &mut state_index));
    let white = progpu_native_color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 };
    for index in 0..count {
        let (x, y) = ((index % 32) as f32 * 4.0, ((index / 32) % 24) as f32 * 4.0);
        let color = if changed == Some(index) { white } else { color_of(index) };
        let mut brush = 0;
        assert_ne!(0, progpu_native_scene_builder_add_solid_brush(builder, color, 1.0, &mut brush));
        let primitive = progpu_native_analytic_primitive {
            kind: PROGPU_NATIVE_PRIMITIVE_RECTANGLE as u32,
            flags: 0,
            x,
            y,
            width: 3.0,
            height: 3.0,
            corner_radius: 0.0,
            stroke_thickness: 0.0,
            color: progpu_native_color { r: 0.0, g: 0.0, b: 0.0, a: 1.0 },
            transform: progpu_native_scene_builder_identity_transform(),
        };
        let bounds = progpu_native_image_rect { x, y, width: 3.0, height: 3.0 };
        assert_ne!(
            0,
            progpu_native_scene_builder_draw_analytic(
                builder,
                &primitive,
                1,
                &brush,
                1,
                bounds,
                state_index,
            )
        );
    }
    let mut stream = vec![0u8; progpu_native_scene_builder_required_stream_size(builder)];
    let mut written = 0;
    assert_ne!(
        0,
        progpu_native_scene_builder_build_into(
            builder,
            stream.as_mut_ptr() as *mut c_void,
            stream.len(),
            &mut written,
        )
    );
    stream.truncate(written);
    progpu_native_scene_builder_destroy(builder);
    stream
}

unsafe fn make_frame(view: usize, scene_id: u64, generation: u64) -> progpu_native_scene_frame {
    let mut frame: progpu_native_scene_frame = std::mem::zeroed();
    frame.struct_size = std::mem::size_of::<progpu_native_scene_frame>() as u32;
    frame.width = WIDTH;
    frame.height = HEIGHT;
    frame.dpi_scale = 1.0;
    frame.target_view = view;
    frame.clear_color = progpu_native_color { r: 0.0, g: 0.0, b: 0.0, a: 1.0 };
    frame.scene_id = scene_id;
    frame.generation = generation;
    frame
}

#[test]
fn borrowed_scene_and_trim_memory_match_reference_and_release_memory() {
    let Some(reference) = common::Gpu::new() else { return };
    let Some(borrowed) = common::Gpu::new() else { return };
    unsafe {
        // 1500 solid boxes = 96 KB (> 64 KB exact mirror limit), exercising 2 KB page-hash mode.
        let stream1 = build_rect_scene(91, 1, 1500, None);
        let stream2 = build_rect_scene(91, 2, 1500, Some(777));

        let (ref_tex, ref_view) = reference.target(WIDTH, HEIGHT);
        let mut sm: progpu_native_scene_metrics = std::mem::zeroed();
        sm.struct_size = std::mem::size_of::<progpu_native_scene_metrics>() as u32;
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_update_scene(
                reference.engine,
                stream1.as_ptr() as *const c_void,
                stream1.len(),
                &mut sm,
            )
        );
        let ref_frame = make_frame(ref_view as usize, 91, 1);
        let mut ref_fm: progpu_native_scene_frame_metrics = std::mem::zeroed();
        ref_fm.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_render_scene(reference.engine, &ref_frame, &mut ref_fm)
        );
        let expected1 = reference.read_rgba8(ref_tex, WIDTH, HEIGHT);

        // Render via borrowed stream: bit-identical pixels, zero retained snapshot.
        let (bor_tex, bor_view) = borrowed.target(WIDTH, HEIGHT);
        let bor_frame1 = make_frame(bor_view as usize, 91, 1);
        let mut bor_fm1: progpu_native_scene_frame_metrics = std::mem::zeroed();
        bor_fm1.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_render_scene_borrowed(
                borrowed.engine,
                &bor_frame1,
                stream1.as_ptr() as *const c_void,
                stream1.len(),
                &mut sm,
                &mut bor_fm1,
            )
        );
        let actual1 = borrowed.read_rgba8(bor_tex, WIDTH, HEIGHT);
        assert_eq!(actual1, expected1, "borrowed scene pixels must match reference");
        let full_upload = bor_fm1.vertex_upload_bytes;
        assert!(full_upload >= 1500 * 64);

        // Plain render_scene after borrowed must safely fail (no retained dangling snapshot).
        let mut stale_fm: progpu_native_scene_frame_metrics = std::mem::zeroed();
        stale_fm.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
        assert_eq!(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            progpu_native_engine_render_scene(borrowed.engine, &bor_frame1, &mut stale_fm)
        );

        // Second frame with 1 changed rectangle exercises 2 KB page-hash upload delta.
        let bor_frame2 = make_frame(bor_view as usize, 91, 2);
        let mut bor_fm2: progpu_native_scene_frame_metrics = std::mem::zeroed();
        bor_fm2.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_render_scene_borrowed(
                borrowed.engine,
                &bor_frame2,
                stream2.as_ptr() as *const c_void,
                stream2.len(),
                &mut sm,
                &mut bor_fm2,
            )
        );
        assert!(
            bor_fm2.vertex_upload_bytes > 0 && bor_fm2.vertex_upload_bytes <= full_upload / 16,
            "2 KB page-hash upload wrote {} of {} bytes for 1 changed rect",
            bor_fm2.vertex_upload_bytes,
            full_upload,
        );

        // Verify reference frame 2 pixels match borrowed frame 2 pixels.
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_update_scene(
                reference.engine,
                stream2.as_ptr() as *const c_void,
                stream2.len(),
                &mut sm,
            )
        );
        let ref_frame2 = make_frame(ref_view as usize, 91, 2);
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_render_scene(reference.engine, &ref_frame2, &mut ref_fm)
        );
        let expected2 = reference.read_rgba8(ref_tex, WIDTH, HEIGHT);
        let actual2 = borrowed.read_rgba8(bor_tex, WIDTH, HEIGHT);
        assert_eq!(actual2, expected2, "page-hash updated borrowed frame must match reference");

        // Trim memory on reference engine and verify GPU buffer memory drops and reuse succeeds.
        let mut before: progpu_native_gpu_memory_snapshot = std::mem::zeroed();
        before.struct_size = std::mem::size_of::<progpu_native_gpu_memory_snapshot>() as u32;
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_get_gpu_memory_snapshot(reference.engine, &mut before)
        );
        assert!(before.owned_buffer_bytes >= 1500 * 64);

        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_trim_memory(reference.engine)
        );

        let mut after: progpu_native_gpu_memory_snapshot = std::mem::zeroed();
        after.struct_size = std::mem::size_of::<progpu_native_gpu_memory_snapshot>() as u32;
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_get_gpu_memory_snapshot(reference.engine, &mut after)
        );
        assert!(
            after.owned_buffer_bytes < before.owned_buffer_bytes,
            "trim_memory should release per-scene GPU buffers: before={} after={}",
            before.owned_buffer_bytes,
            after.owned_buffer_bytes,
        );

        // Reuse trimmed engine cleanly.
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_render_scene_borrowed(
                reference.engine,
                &ref_frame2,
                stream2.as_ptr() as *const c_void,
                stream2.len(),
                &mut sm,
                &mut ref_fm,
            )
        );
        let reused = reference.read_rgba8(ref_tex, WIDTH, HEIGHT);
        assert_eq!(reused, expected2, "trimmed engine must render cleanly on reuse");
    }
}
