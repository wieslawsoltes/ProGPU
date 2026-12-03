//! The CPU time of a frame of 10,000 mixed commands (layers, rectangles, rounded rectangles and
//! glyph runs), written two ways:
//!
//! - per call: one C ABI call per command into the engine's scene builder, then the update and the
//!   render of the scene;
//! - written in Rust with `SceneWriter`, then submitted with `submit_scene_stream`: one call.
//!
//! ```text
//! frame_submit [frames]
//! ```
//!
//! Every frame is a new generation of the scene, as a host that redraws everything would write it.
//! It prints the median and the 90th percentile of the time to write and to hand over a frame.

#[path = "../../progpu-native-sys/tests/common/mod.rs"]
#[allow(dead_code)]
mod common;

use progpu_native::{submit_scene_stream, SceneWriter};
use progpu_native_sys::progpu::*;
use progpu_native_sys::scene_builder::*;
use std::ffi::c_void;
use std::time::Instant;

const SIZE: u32 = 512;
const SCENE: u64 = 468;
const NO_INDEX: u32 = PROGPU_NATIVE_SCENE_NO_INDEX as u32;
const GROUPS: u32 = 1000;

fn point(x: f32, y: f32) -> progpu_native_point {
    progpu_native_point { x, y }
}

fn square() -> [progpu_native_path_segment; 4] {
    let line = |from: (f32, f32), to: (f32, f32)| progpu_native_path_segment {
        p0: point(from.0, from.1),
        p1: point(to.0, to.1),
        p2: point(0.0, 0.0),
        p3: point(0.0, 0.0),
        kind: PROGPU_NATIVE_PATH_SEGMENT_LINE as u32,
        pad0: 0,
        pad1: 0,
        pad2: 0,
    };
    [line((0.0, 0.0), (6.0, 0.0)), line((6.0, 0.0), (6.0, 6.0)), line((6.0, 6.0), (0.0, 6.0)), line((0.0, 6.0), (0.0, 0.0))]
}

fn outline() -> progpu_native_scene_glyph_outline {
    progpu_native_scene_glyph_outline {
        segment_offset: 0,
        segment_count: 4,
        min_x: 0.0,
        min_y: 0.0,
        max_x: 6.0,
        max_y: 6.0,
        raster_scale: 1.0,
        subpixel_x: 0.0,
    }
}

fn glyph(x: f32, y: f32) -> progpu_native_positioned_glyph {
    progpu_native_positioned_glyph {
        outline_index: 0,
        reserved: 0,
        position: point(x, y),
        basis_x: point(1.0, 0.0),
        basis_y: point(0.0, 1.0),
        color: progpu_native_color { r: 0.1, g: 0.1, b: 0.1, a: 1.0 },
        atlas_to_logical_scale: 1.0,
        bold_offset: 0.0,
        italic_skew: 0.0,
        reserved2: 0.0,
    }
}

fn layer(bounds: progpu_native_image_rect) -> progpu_native_scene_layer {
    progpu_native_scene_layer {
        struct_size: std::mem::size_of::<progpu_native_scene_layer>() as u32,
        flags: PROGPU_NATIVE_SCENE_LAYER_BOUNDS as u32,
        bounds,
        opacity: 0.9,
        blend_mode: PROGPU_NATIVE_BLEND_SRC_OVER as u32,
        mask_resource_index: NO_INDEX,
        effect_resource_index: NO_INDEX,
        content_revision: 0,
        composite_revision: 0,
        reserved0: 0,
        reserved1: 0,
    }
}

fn shape(kind: u32, x: f32, y: f32) -> progpu_native_analytic_primitive {
    progpu_native_analytic_primitive {
        kind,
        flags: 0,
        x,
        y,
        width: 9.0,
        height: 9.0,
        corner_radius: if kind == PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE as u32 { 2.0 } else { 0.0 },
        stroke_thickness: 0.0,
        color: progpu_native_color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 },
        // SAFETY: a plain function of the C ABI.
        transform: unsafe { progpu_native_scene_builder_identity_transform() },
    }
}

/// What a frame draws: 1,000 groups of a layer, six shapes and two glyph runs.
trait Target {
    fn begin(&mut self, generation: u64);
    fn brush(&mut self, color: progpu_native_color) -> u32;
    fn outlines(&mut self, outlines: &[progpu_native_scene_glyph_outline], segments: &[progpu_native_path_segment]) -> u32;
    fn push_layer(&mut self, layer: &progpu_native_scene_layer);
    fn pop_layer(&mut self);
    fn shape(&mut self, primitive: &progpu_native_analytic_primitive, brush: u32);
    fn glyphs(&mut self, resource: u32, glyphs: &[progpu_native_positioned_glyph], bounds: progpu_native_image_rect);
}

fn write_frame(target: &mut impl Target, generation: u64) {
    target.begin(generation);
    let brush = target.brush(progpu_native_color { r: 0.2, g: 0.5, b: 0.8, a: 1.0 });
    let segments = square();
    let resource = target.outlines(&[outline()], &segments);
    let shift = (generation % 2) as f32;
    for group in 0..GROUPS {
        let (x, y) = ((group % 25) as f32 * 20.0 + shift, (group / 25) as f32 * 12.0);
        let bounds = progpu_native_image_rect { x, y, width: 20.0, height: 12.0 };
        target.push_layer(&layer(bounds));
        for index in 0..6u32 {
            let kind = if index % 2 == 0 { PROGPU_NATIVE_PRIMITIVE_RECTANGLE } else { PROGPU_NATIVE_PRIMITIVE_ROUNDED_RECTANGLE };
            target.shape(&shape(kind as u32, x + index as f32 * 2.0, y), brush);
        }
        for run in 0..2u32 {
            let glyphs = [glyph(x + run as f32 * 8.0, y + 8.0), glyph(x + run as f32 * 8.0 + 4.0, y + 8.0)];
            target.glyphs(resource, &glyphs, bounds);
        }
        target.pop_layer();
    }
}

struct PerCall(*mut progpu_native_scene_builder);

impl Target for PerCall {
    fn begin(&mut self, generation: u64) {
        // SAFETY: the builder is alive.
        assert_eq!(1, unsafe { progpu_native_scene_builder_reset(self.0, SCENE, generation) });
    }
    fn brush(&mut self, color: progpu_native_color) -> u32 {
        let mut index = 0;
        // SAFETY: the builder and the index are alive.
        assert_eq!(1, unsafe { progpu_native_scene_builder_add_solid_brush(self.0, color, 1.0, &mut index) });
        index
    }
    fn outlines(&mut self, outlines: &[progpu_native_scene_glyph_outline], segments: &[progpu_native_path_segment]) -> u32 {
        let mut index = 0;
        // SAFETY: the spans outlive the call.
        let ok = unsafe {
            progpu_native_scene_builder_add_glyph_outlines(
                self.0, outlines.as_ptr(), outlines.len(), segments.as_ptr(), segments.len(), &mut index)
        };
        assert_eq!(1, ok);
        index
    }
    fn push_layer(&mut self, layer: &progpu_native_scene_layer) {
        // SAFETY: the record outlives the call.
        assert_eq!(1, unsafe { progpu_native_scene_builder_push_layer(self.0, layer) });
    }
    fn pop_layer(&mut self) {
        // SAFETY: the builder is alive.
        assert_eq!(1, unsafe { progpu_native_scene_builder_pop_layer(self.0) });
    }
    fn shape(&mut self, primitive: &progpu_native_analytic_primitive, brush: u32) {
        let bounds = progpu_native_image_rect { x: primitive.x, y: primitive.y, width: primitive.width, height: primitive.height };
        // SAFETY: the records outlive the call.
        assert_eq!(1, unsafe { progpu_native_scene_builder_draw_analytic(self.0, primitive, 1, &brush, 1, bounds, NO_INDEX) });
    }
    fn glyphs(&mut self, resource: u32, glyphs: &[progpu_native_positioned_glyph], bounds: progpu_native_image_rect) {
        // SAFETY: the span outlives the call.
        let ok = unsafe {
            progpu_native_scene_builder_draw_glyph_run(self.0, resource, glyphs.as_ptr(), glyphs.len(), bounds, NO_INDEX, NO_INDEX)
        };
        assert_eq!(1, ok);
    }
}

impl Target for SceneWriter {
    fn begin(&mut self, generation: u64) {
        self.reset(SCENE, generation).unwrap();
    }
    fn brush(&mut self, color: progpu_native_color) -> u32 {
        self.add_solid_brush(color, 1.0).unwrap()
    }
    fn outlines(&mut self, outlines: &[progpu_native_scene_glyph_outline], segments: &[progpu_native_path_segment]) -> u32 {
        self.add_glyph_outlines(outlines, segments).unwrap()
    }
    fn push_layer(&mut self, layer: &progpu_native_scene_layer) {
        SceneWriter::push_layer(self, layer).unwrap();
    }
    fn pop_layer(&mut self) {
        SceneWriter::pop_layer(self).unwrap();
    }
    fn shape(&mut self, primitive: &progpu_native_analytic_primitive, brush: u32) {
        let bounds = progpu_native_image_rect { x: primitive.x, y: primitive.y, width: primitive.width, height: primitive.height };
        self.draw_analytic(std::slice::from_ref(primitive), &[brush], bounds, NO_INDEX).unwrap();
    }
    fn glyphs(&mut self, resource: u32, glyphs: &[progpu_native_positioned_glyph], bounds: progpu_native_image_rect) {
        self.draw_glyph_run(resource, glyphs, bounds, NO_INDEX, NO_INDEX).unwrap();
    }
}

fn frame(view: usize, generation: u64) -> progpu_native_scene_frame {
    // SAFETY: an all-zero frame is a valid start.
    let mut frame: progpu_native_scene_frame = unsafe { std::mem::zeroed() };
    frame.struct_size = std::mem::size_of::<progpu_native_scene_frame>() as u32;
    frame.width = SIZE;
    frame.height = SIZE;
    frame.dpi_scale = 1.0;
    frame.target_view = view;
    frame.clear_color = progpu_native_color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 };
    frame.scene_id = SCENE;
    frame.generation = generation;
    frame
}

fn summary(name: &str, mut samples: Vec<f64>) {
    samples.sort_by(f64::total_cmp);
    let at = |share: f64| samples[((samples.len() - 1) as f64 * share) as usize];
    println!("{name}: median {:.3} ms, p90 {:.3} ms", at(0.5), at(0.9));
}

fn main() {
    let frames: u64 = std::env::args().nth(1).and_then(|value| value.parse().ok()).unwrap_or(300);
    let gpu = common::Gpu::new().expect("a WebGPU adapter");
    let (_texture, view) = gpu.target(SIZE, SIZE);
    let view = view as usize;
    // SAFETY: the builder is destroyed at the end.
    let builder = unsafe { progpu_native_scene_builder_create(SCENE, 1) };
    let mut per_call = PerCall(builder);
    let mut writer = SceneWriter::new(SCENE, 1).unwrap();

    // The same frame written both ways is the same bytes.
    write_frame(&mut per_call, 1);
    write_frame(&mut writer, 1);
    // SAFETY: the buffer is as long as the builder asks.
    let expected = unsafe {
        let mut bytes = vec![0u8; progpu_native_scene_builder_required_stream_size(builder)];
        let mut written = 0;
        assert_eq!(1, progpu_native_scene_builder_build_into(builder, bytes.as_mut_ptr() as *mut c_void, bytes.len(), &mut written));
        bytes.truncate(written);
        bytes
    };
    assert_eq!(expected.as_slice(), writer.build().unwrap(), "the writer and the builder disagree");

    let mut generation = 1u64;
    let mut per_call_samples = Vec::new();
    let mut writer_samples = Vec::new();
    let mut per_call_write = Vec::new();
    let mut writer_write = Vec::new();
    // Alternate the two ways, frame by frame, on the same engine and device.
    for frame_number in 0..frames * 2 {
        generation += 1;
        let start = Instant::now();
        if frame_number % 2 == 0 {
            write_frame(&mut per_call, generation);
            // SAFETY: the builder, the buffers and the engine outlive the calls.
            unsafe {
                let mut bytes = vec![0u8; progpu_native_scene_builder_required_stream_size(builder)];
                let mut written = 0;
                assert_eq!(1, progpu_native_scene_builder_build_into(builder, bytes.as_mut_ptr() as *mut c_void, bytes.len(), &mut written));
                per_call_write.push(start.elapsed().as_secs_f64() * 1e3);
                let mut scene_metrics: progpu_native_scene_metrics = std::mem::zeroed();
                scene_metrics.struct_size = std::mem::size_of::<progpu_native_scene_metrics>() as u32;
                assert_eq!(
                    PROGPU_NATIVE_STATUS_SUCCESS,
                    progpu_native_engine_update_scene(gpu.engine, bytes.as_ptr() as *const c_void, written, &mut scene_metrics)
                );
                let mut metrics: progpu_native_scene_frame_metrics = std::mem::zeroed();
                metrics.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
                assert_eq!(PROGPU_NATIVE_STATUS_SUCCESS, progpu_native_engine_render_scene(gpu.engine, &frame(view, generation), &mut metrics));
            }
            per_call_samples.push(start.elapsed().as_secs_f64() * 1e3);
        } else {
            write_frame(&mut writer, generation);
            let stream = writer.build().unwrap();
            writer_write.push(start.elapsed().as_secs_f64() * 1e3);
            // SAFETY: the engine and the view are alive on this thread.
            unsafe { submit_scene_stream(gpu.engine, &frame(view, generation), stream).unwrap() };
            writer_samples.push(start.elapsed().as_secs_f64() * 1e3);
        }
        // Each frame starts with an idle GPU, so that its time is the CPU's, not a wait for the
        // frame before.
        // SAFETY: the device is alive.
        unsafe { progpu_native_sys::webgpu::wgpuDevicePoll(gpu.device, 1, std::ptr::null()) };
    }
    // The first frames compile pipelines: leave them out.
    summary("per call: writing the stream", per_call_write.split_off(10));
    summary("Rust writer: writing the stream", writer_write.split_off(10));
    summary("per call, then update and render: the frame", per_call_samples.split_off(10));
    summary("Rust writer, then one submit: the frame", writer_samples.split_off(10));
    // SAFETY: owned here.
    unsafe { progpu_native_scene_builder_destroy(builder) };
}
