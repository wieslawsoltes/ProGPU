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

unsafe fn build_banded_rect_scene(
    scene_id: u64,
    generation: u64,
    y_filter: Option<(u32, u32)>,
) -> Vec<u8> {
    let builder = progpu_native_scene_builder_create(scene_id, generation);
    assert!(!builder.is_null());
    let state = progpu_native_scene_builder_identity_state();
    let mut state_index = 0;
    assert_ne!(0, progpu_native_scene_builder_add_state(builder, &state, &mut state_index));
    // Opaque black background straddling all bands (verifies band scissor clipping on full-frame draws).
    let mut bg_brush = 0;
    assert_ne!(
        0,
        progpu_native_scene_builder_add_solid_brush(
            builder,
            progpu_native_color { r: 0.0, g: 0.0, b: 0.0, a: 1.0 },
            1.0,
            &mut bg_brush,
        )
    );
    let bg_prim = progpu_native_analytic_primitive {
        kind: PROGPU_NATIVE_PRIMITIVE_RECTANGLE as u32,
        flags: 0,
        x: 0.0,
        y: 0.0,
        width: WIDTH as f32,
        height: HEIGHT as f32,
        corner_radius: 0.0,
        stroke_thickness: 0.0,
        color: progpu_native_color { r: 0.0, g: 0.0, b: 0.0, a: 1.0 },
        transform: progpu_native_scene_builder_identity_transform(),
    };
    assert_ne!(
        0,
        progpu_native_scene_builder_draw_analytic(
            builder,
            &bg_prim,
            1,
            &bg_brush,
            1,
            progpu_native_image_rect { x: 0.0, y: 0.0, width: WIDTH as f32, height: HEIGHT as f32 },
            state_index,
        )
    );
    // Include rectangles scattered across all rows plus tall strips straddling every band split.
    for index in 0..96usize {
        let x = ((index % 16) as f32) * 8.0;
        let y = ((index / 16) as f32) * 15.0 + 1.0;
        let h = if index % 5 == 0 { 18.0 } else { 9.0 };
        if let Some((y0, y1)) = y_filter {
            if y + h <= y0 as f32 || y >= y1 as f32 {
                continue;
            }
        }
        let mut brush = 0;
        assert_ne!(0, progpu_native_scene_builder_add_solid_brush(builder, color_of(index), 1.0, &mut brush));
        let primitive = progpu_native_analytic_primitive {
            kind: PROGPU_NATIVE_PRIMITIVE_RECTANGLE as u32,
            flags: 0,
            x,
            y,
            width: 7.0,
            height: h,
            corner_radius: 0.0,
            stroke_thickness: 0.0,
            color: progpu_native_color { r: 0.0, g: 0.0, b: 0.0, a: 1.0 },
            transform: progpu_native_scene_builder_identity_transform(),
        };
        let bounds = progpu_native_image_rect { x, y, width: 7.0, height: h };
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

#[test]
fn per_band_preculled_and_render_scene_bands_match_whole_frame_pixels() {
    let Some(gpu) = common::Gpu::new() else { return };
    unsafe {
        let full_stream = build_banded_rect_scene(101, 1, None);
        let (ref_tex, ref_view) = gpu.target(WIDTH, HEIGHT);
        let mut sm: progpu_native_scene_metrics = std::mem::zeroed();
        sm.struct_size = std::mem::size_of::<progpu_native_scene_metrics>() as u32;
        let mut fm: progpu_native_scene_frame_metrics = std::mem::zeroed();
        fm.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;

        // Fail-closed: BAND_PRECULLED without DAMAGE_RECT must be rejected.
        let mut bad_frame = make_frame(ref_view as usize, 101, 1);
        bad_frame.flags = PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED as u32;
        assert_eq!(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            progpu_native_engine_render_scene_borrowed(
                gpu.engine,
                &bad_frame,
                full_stream.as_ptr() as *const c_void,
                full_stream.len(),
                &mut sm,
                &mut fm,
            )
        );

        // Render whole-frame reference.
        let ref_frame = make_frame(ref_view as usize, 101, 1);
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_render_scene_borrowed(
                gpu.engine,
                &ref_frame,
                full_stream.as_ptr() as *const c_void,
                full_stream.len(),
                &mut sm,
                &mut fm,
            )
        );
        let expected = gpu.read_rgba8(ref_tex, WIDTH, HEIGHT);

        // Build 4 pre-culled band streams covering [0, 96).
        let splits: [(u32, u32); 4] = [(0, 24), (24, 48), (48, 72), (72, 96)];
        let band_streams: Vec<Vec<u8>> = splits
            .iter()
            .enumerate()
            .map(|(i, &(y0, y1))| build_banded_rect_scene(200 + i as u64, 1, Some((y0, y1))))
            .collect();
        for stream in &band_streams {
            assert!(
                stream.len() < full_stream.len(),
                "pre-culled band stream ({} B) should be strictly smaller than whole frame ({} B)",
                stream.len(),
                full_stream.len()
            );
        }

        // Test A: render each band via render_scene_borrowed with PRESERVE_TARGET | DAMAGE_RECT | BAND_PRECULLED.
        let (ind_tex, ind_view) = gpu.target(WIDTH, HEIGHT);
        for (i, &(y0, y1)) in splits.iter().enumerate() {
            let mut bframe = make_frame(ind_view as usize, 200 + i as u64, 1);
            bframe.flags = (PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET
                | PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT
                | PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED) as u32;
            bframe.damage_x = 0.0;
            bframe.damage_y = y0 as f32;
            bframe.damage_width = WIDTH as f32;
            bframe.damage_height = (y1 - y0) as f32;
            assert_eq!(
                PROGPU_NATIVE_STATUS_SUCCESS,
                progpu_native_engine_render_scene_borrowed(
                    gpu.engine,
                    &bframe,
                    band_streams[i].as_ptr() as *const c_void,
                    band_streams[i].len(),
                    &mut sm,
                    &mut fm,
                )
            );
        }
        let actual_individual = gpu.read_rgba8(ind_tex, WIDTH, HEIGHT);
        assert_eq!(
            actual_individual, expected,
            "per-band pre-culled borrowed frames must match whole-frame pixels bit-for-bit"
        );

        // Test B: render all 4 bands via progpu_native_engine_render_scene_bands_borrowed.
        let (batch_tex, batch_view) = gpu.target(WIDTH, HEIGHT);
        let descriptors: Vec<progpu_native_scene_band> = splits
            .iter()
            .enumerate()
            .map(|(i, &(y0, y1))| progpu_native_scene_band {
                struct_size: std::mem::size_of::<progpu_native_scene_band>() as u32,
                flags: 0,
                y0,
                y1,
                stream: band_streams[i].as_ptr() as *const c_void,
                stream_size: band_streams[i].len(),
                scene_id: 200 + i as u64,
                generation: 1,
            })
            .collect();

        // Invalid descriptor check must fail closed before rendering.
        let mut bad_desc = descriptors.clone();
        bad_desc[2].y1 = bad_desc[2].y0;
        let batch_frame = make_frame(batch_view as usize, 200, 1);
        assert_eq!(
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT,
            progpu_native_engine_render_scene_bands_borrowed(
                gpu.engine,
                &batch_frame,
                bad_desc.as_ptr(),
                bad_desc.len(),
                &mut sm,
                &mut fm,
            )
        );

        let mut batch_fm: progpu_native_scene_frame_metrics = std::mem::zeroed();
        batch_fm.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
        assert_eq!(
            PROGPU_NATIVE_STATUS_SUCCESS,
            progpu_native_engine_render_scene_bands_borrowed(
                gpu.engine,
                &batch_frame,
                descriptors.as_ptr(),
                descriptors.len(),
                &mut sm,
                &mut batch_fm,
            )
        );
        assert!(batch_fm.draw_call_count > 0);
        let actual_batch = gpu.read_rgba8(batch_tex, WIDTH, HEIGHT);
        assert_eq!(
            actual_batch, expected,
            "render_scene_bands_borrowed must match whole-frame pixels bit-for-bit"
        );
    }
}
