//! The first frame of a scene of 1,600 rounded rectangles, with and without the prewarm of the
//! pipelines (docs/native/pipelines.md):
//!
//! ```text
//! prewarm_first_frame none <record>        the first frame, and writes the record
//! prewarm_first_frame record <record> [ms] reads the record, prewarms, and after [ms] of other
//!                                          start-up work draws the first frame
//! prewarm_first_frame common - [ms]        prewarms the common set, without a record
//! ```
//!
//! It prints the time of the device and engine, of the first frame, and from the start to the end
//! of the first frame.

#[path = "../tests/common/mod.rs"]
mod common;

use progpu_native_sys::counters::frame_counters;
use progpu_native_sys::pipelines::{pipeline_record, prewarm, set_pipeline_record, wait_prewarm};
use progpu_native_sys::progpu::*;
use progpu_native_sys::scene_builder::*;
use std::ffi::c_void;
use std::time::{Duration, Instant};

const SIZE: u32 = 512;
const SCENE: u64 = 4660;

unsafe fn scene() -> Vec<u8> {
    let builder = progpu_native_scene_builder_create(SCENE, 1);
    let state = progpu_native_scene_builder_identity_state();
    let mut state_index = 0;
    assert_ne!(0, progpu_native_scene_builder_add_state(builder, &state, &mut state_index));
    let mut brush = 0;
    let color = progpu_native_color { r: 0.2, g: 0.5, b: 0.8, a: 1.0 };
    assert_ne!(0, progpu_native_scene_builder_add_solid_brush(builder, color, 1.0, &mut brush));
    for index in 0..1600u32 {
        let (x, y) = ((index % 40) as f32 * 12.0, (index / 40) as f32 * 12.0);
        let primitive = progpu_native_analytic_primitive {
            kind: PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE as u32,
            flags: 0,
            x,
            y,
            width: 10.0,
            height: 10.0,
            corner_radius: 2.0,
            stroke_thickness: 0.0,
            color: progpu_native_color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 },
            transform: progpu_native_scene_builder_identity_transform(),
        };
        let bounds = progpu_native_image_rect { x, y, width: 10.0, height: 10.0 };
        assert_ne!(0, progpu_native_scene_builder_draw_analytic(builder, &primitive, 1, &brush, 1, bounds, state_index));
    }
    let mut stream = vec![0u8; progpu_native_scene_builder_required_stream_size(builder)];
    let mut written = 0;
    assert_ne!(0, progpu_native_scene_builder_build_into(builder, stream.as_mut_ptr() as *mut c_void, stream.len(), &mut written));
    stream.truncate(written);
    progpu_native_scene_builder_destroy(builder);
    stream
}

fn main() {
    let arguments: Vec<String> = std::env::args().collect();
    let mode = arguments.get(1).map(String::as_str).unwrap_or("none");
    let record_path = arguments.get(2).cloned().unwrap_or_default();
    let gap = arguments.get(3).and_then(|value| value.parse::<u64>().ok()).unwrap_or(0);
    let start = Instant::now();
    let gpu = common::Gpu::new().expect("a WebGPU adapter");
    let created = start.elapsed();
    // SAFETY: the calls of the C ABIs with the handles of the device, on the owner thread.
    unsafe {
        if mode == "record" {
            let record = std::fs::read(&record_path).expect("the record");
            set_pipeline_record(gpu.engine, &record).expect("the record is read");
        }
        if mode == "record" || mode == "common" {
            prewarm(gpu.engine).expect("the prewarm starts");
        }
        // Other start-up work of the host, such as opening its window.
        std::thread::sleep(Duration::from_millis(gap));
        let (_texture, view) = gpu.target(SIZE, SIZE);
        let stream = scene();
        let frame_start = Instant::now();
        let mut scene_metrics: progpu_native_scene_metrics = std::mem::zeroed();
        scene_metrics.struct_size = std::mem::size_of::<progpu_native_scene_metrics>() as u32;
        let status = progpu_native_engine_update_scene(gpu.engine, stream.as_ptr() as *const c_void, stream.len(), &mut scene_metrics);
        assert_eq!(PROGPU_NATIVE_STATUS_SUCCESS, status);
        let mut frame: progpu_native_scene_frame = std::mem::zeroed();
        frame.struct_size = std::mem::size_of::<progpu_native_scene_frame>() as u32;
        frame.width = SIZE;
        frame.height = SIZE;
        frame.dpi_scale = 1.0;
        frame.target_view = view as usize;
        frame.clear_color = progpu_native_color { r: 0.0, g: 0.0, b: 0.0, a: 1.0 };
        frame.scene_id = SCENE;
        frame.generation = 1;
        let mut metrics: progpu_native_scene_frame_metrics = std::mem::zeroed();
        metrics.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
        assert_eq!(PROGPU_NATIVE_STATUS_SUCCESS, progpu_native_engine_render_scene(gpu.engine, &frame, &mut metrics));
        let first = frame_start.elapsed();
        let total = start.elapsed();
        let counters = frame_counters(gpu.engine).unwrap();
        println!(
            "create {:.2} first {:.2} ttff {:.2} pipelines {} waits {} waited {:.2}",
            created.as_secs_f64() * 1e3,
            first.as_secs_f64() * 1e3,
            total.as_secs_f64() * 1e3,
            counters.render_pipelines_created,
            counters.prewarm_waits,
            counters.prewarm_wait_nanoseconds as f64 / 1e6
        );
        // A host runs on after its first frame: the prewarm finishes.
        wait_prewarm(gpu.engine).unwrap();
        if mode == "none" && !record_path.is_empty() {
            std::fs::write(&record_path, pipeline_record(gpu.engine).unwrap()).expect("the record is written");
        }
    }
}
