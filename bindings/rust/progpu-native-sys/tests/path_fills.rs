//! Filled paths through the scene builder (`draw_paths`, a sample grid of 4, the brush on the
//! path), on a device of the linked wgpu-native with the engine's procedures resolved at run time:
//! the configuration of a host that resolves the procedures of its own WebGPU.
//!
//! The coverage pass of a path keeps lists and sums of the tile it evaluates in workgroup memory.
//! This WebGPU does not clear workgroup memory before a dispatch, so whatever an earlier dispatch
//! left there is what a pass reads unless it clears it itself. A path is drawn here after another
//! path has filled the same memory, and every pixel the path covers whole or misses whole is
//! checked: bands of half coverage across the box of a path, or a tile left out, fail them.

mod common;

use progpu_native_sys::progpu::*;
use progpu_native_sys::scene_builder::*;
use std::ffi::c_void;

const WHITE: [u8; 4] = [255, 255, 255, 255];
const BLACK: [u8; 4] = [0, 0, 0, 255];

fn point(x: f32, y: f32) -> progpu_native_point {
    progpu_native_point { x, y }
}

fn rect(x: f32, y: f32, width: f32, height: f32) -> progpu_native_image_rect {
    progpu_native_image_rect { x, y, width, height }
}

fn segment(kind: u32, points: [(f32, f32); 4]) -> progpu_native_path_segment {
    progpu_native_path_segment {
        p0: point(points[0].0, points[0].1),
        p1: point(points[1].0, points[1].1),
        p2: point(points[2].0, points[2].1),
        p3: point(points[3].0, points[3].1),
        kind,
        pad0: 0,
        pad1: 0,
        pad2: 0,
    }
}

fn line(from: (f32, f32), to: (f32, f32)) -> progpu_native_path_segment {
    segment(PROGPU_NATIVE_PATH_SEGMENT_LINE as u32, [from, to, (0.0, 0.0), (0.0, 0.0)])
}

/// A straight quadratic (its control point halfway): a segment of the kind of a glyph outline.
fn straight_quadratic(from: (f32, f32), to: (f32, f32)) -> progpu_native_path_segment {
    let control = ((from.0 + to.0) * 0.5, (from.1 + to.1) * 0.5);
    segment(PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC as u32, [from, control, to, (0.0, 0.0)])
}

fn cubic(from: (f32, f32), first: (f32, f32), second: (f32, f32), to: (f32, f32)) -> progpu_native_path_segment {
    segment(PROGPU_NATIVE_PATH_SEGMENT_CUBIC as u32, [from, first, second, to])
}

/// The closed outline of a polygon, as lines.
fn polygon(points: &[(f32, f32)]) -> Vec<progpu_native_path_segment> {
    (0..points.len()).map(|index| line(points[index], points[(index + 1) % points.len()])).collect()
}

/// An ellipse as four cubics.
fn ellipse(center: (f32, f32), radius: (f32, f32)) -> Vec<progpu_native_path_segment> {
    const K: f32 = 0.552_284_8;
    let (cx, cy) = center;
    let (rx, ry) = radius;
    let (kx, ky) = (rx * K, ry * K);
    vec![
        cubic((cx + rx, cy), (cx + rx, cy + ky), (cx + kx, cy + ry), (cx, cy + ry)),
        cubic((cx, cy + ry), (cx - kx, cy + ry), (cx - rx, cy + ky), (cx - rx, cy)),
        cubic((cx - rx, cy), (cx - rx, cy - ky), (cx - kx, cy - ry), (cx, cy - ry)),
        cubic((cx, cy - ry), (cx + kx, cy - ry), (cx + rx, cy - ky), (cx + rx, cy)),
    ]
}

/// One path of a draw: its segments, its box and its brush.
struct Fill {
    segments: Vec<progpu_native_path_segment>,
    bounds: (f32, f32, f32, f32),
    brush: u32,
}

fn bounds_of(segments: &[progpu_native_path_segment]) -> (f32, f32, f32, f32) {
    let mut bounds = (f32::MAX, f32::MAX, f32::MIN, f32::MIN);
    for segment in segments {
        let count = match segment.kind {
            kind if kind == PROGPU_NATIVE_PATH_SEGMENT_LINE as u32 => 2,
            kind if kind == PROGPU_NATIVE_PATH_SEGMENT_QUADRATIC as u32 => 3,
            _ => 4,
        };
        for point in [segment.p0, segment.p1, segment.p2, segment.p3].iter().take(count) {
            bounds = (bounds.0.min(point.x), bounds.1.min(point.y), bounds.2.max(point.x), bounds.3.max(point.y));
        }
    }
    bounds
}

/// A path drawn as the backend of a host draws one: one `draw_paths` of one path with its brush,
/// an identity path transform, the transform and the clips in the state.
unsafe fn draw_path(builder: *mut progpu_native_scene_builder, fill: &Fill, state: u32) {
    let (min_x, min_y, max_x, max_y) = fill.bounds;
    let path = progpu_native_scene_path_fill {
        segment_offset: 0,
        segment_count: fill.segments.len() as u64,
        boolean_node_offset: 0,
        boolean_node_count: 0,
        min_x,
        min_y,
        max_x,
        max_y,
        color: progpu_native_color { r: 0.0, g: 0.0, b: 0.0, a: 1.0 },
        transform: progpu_native_scene_builder_identity_transform(),
        fill_rule: PROGPU_NATIVE_FILL_RULE_NON_ZERO as u32,
        sample_grid: 4,
    };
    assert_eq!(
        1,
        progpu_native_scene_builder_draw_paths(
            builder,
            &path,
            1,
            fill.segments.as_ptr(),
            fill.segments.len(),
            &fill.brush,
            1,
            rect(min_x, min_y, max_x - min_x, max_y - min_y),
            state,
        ),
        "draw_paths: error {}",
        progpu_native_scene_builder_last_error(builder)
    );
}

unsafe fn solid(builder: *mut progpu_native_scene_builder, r: f32, g: f32, b: f32) -> u32 {
    let mut brush = 0u32;
    assert_eq!(1, progpu_native_scene_builder_add_solid_brush(builder, progpu_native_color { r, g, b, a: 1.0 }, 1.0, &mut brush));
    brush
}

/// A state of the identity transform, with a mask when one is given.
unsafe fn state(builder: *mut progpu_native_scene_builder, mask: Option<u32>) -> u32 {
    let mut state = progpu_native_scene_builder_identity_state();
    state.opacity = 1.0;
    if let Some(mask) = mask {
        state.flags |= PROGPU_NATIVE_SCENE_STATE_MASK as u32;
        state.mask_resource_index = mask;
    }
    let mut index = 0u32;
    assert_eq!(1, progpu_native_scene_builder_add_state(builder, &state, &mut index));
    index
}

/// Builds the scene `record` writes on a white target, sends it and renders it once.
unsafe fn render(gpu: &common::Gpu, scene_id: u64, width: u32, height: u32, record: impl FnOnce(*mut progpu_native_scene_builder)) -> Vec<u8> {
    let builder = progpu_native_scene_builder_create(scene_id, 1);
    assert!(!builder.is_null());
    assert_eq!(1, progpu_native_scene_builder_clear_target(builder, progpu_native_color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 }));
    record(builder);
    let size = progpu_native_scene_builder_required_stream_size(builder);
    let mut stream = vec![0u8; size];
    let mut written = 0usize;
    assert_eq!(1, progpu_native_scene_builder_build_into(builder, stream.as_mut_ptr() as *mut c_void, stream.len(), &mut written));
    progpu_native_scene_builder_destroy(builder);

    let mut metrics: progpu_native_scene_metrics = std::mem::zeroed();
    metrics.struct_size = std::mem::size_of::<progpu_native_scene_metrics>() as u32;
    let status = progpu_native_engine_update_scene(gpu.engine, stream.as_ptr() as *const c_void, stream.len(), &mut metrics);
    assert_eq!(PROGPU_NATIVE_STATUS_SUCCESS, status, "update_scene: validation error {}", metrics.validation_error);

    let (texture, view) = gpu.target(width, height);
    let mut frame: progpu_native_scene_frame = std::mem::zeroed();
    frame.struct_size = std::mem::size_of::<progpu_native_scene_frame>() as u32;
    frame.width = width;
    frame.height = height;
    frame.dpi_scale = 1.0;
    frame.target_view = view as usize;
    frame.clear_color = progpu_native_color { r: 1.0, g: 1.0, b: 1.0, a: 1.0 };
    frame.scene_id = scene_id;
    frame.generation = 1;
    let mut frame_metrics: progpu_native_scene_frame_metrics = std::mem::zeroed();
    frame_metrics.struct_size = std::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
    assert_eq!(PROGPU_NATIVE_STATUS_SUCCESS, progpu_native_engine_render_scene(gpu.engine, &frame, &mut frame_metrics), "render_scene");
    gpu.read_rgba8(texture, width, height)
}

fn pixel(pixels: &[u8], width: u32, x: u32, y: u32) -> [u8; 4] {
    let index = ((y * width + x) * 4) as usize;
    [pixels[index], pixels[index + 1], pixels[index + 2], pixels[index + 3]]
}

/// The triangle (10,80)-(50,10)-(90,80): each pixel whose square lies wholly inside is black, and
/// each whose square lies wholly outside is white. A pixel within reach of an edge is not checked.
fn check_triangle(pixels: &[u8], width: u32, height: u32, what: &str) {
    let corners = [(10.0f32, 80.0f32), (50.0, 10.0), (90.0, 80.0)];
    let centroid = (50.0f32, 170.0f32 / 3.0);
    // The signed distance of a point to each edge, positive on the side of the centroid.
    let distances = |x: f32, y: f32| {
        let mut values = [0.0f32; 3];
        for (index, value) in values.iter_mut().enumerate() {
            let (a, b) = (corners[index], corners[(index + 1) % 3]);
            let (dx, dy) = (b.0 - a.0, b.1 - a.1);
            let length = (dx * dx + dy * dy).sqrt();
            let side = |px: f32, py: f32| (dx * (py - a.1) - dy * (px - a.0)) / length;
            let sign = side(centroid.0, centroid.1).signum();
            *value = side(x, y) * sign;
        }
        values
    };
    let mut wrong = Vec::new();
    for y in 0..height {
        for x in 0..width {
            let distance = distances(x as f32 + 0.5, y as f32 + 0.5);
            let expected = if distance.iter().all(|&value| value > 0.75) {
                BLACK
            } else if distance.iter().any(|&value| value < -0.75) {
                WHITE
            } else {
                continue;
            };
            let actual = pixel(pixels, width, x, y);
            if actual != expected {
                wrong.push((x, y, actual));
            }
        }
    }
    assert!(wrong.is_empty(), "{what}: {} pixels wrong, the first {:?}", wrong.len(), &wrong[..wrong.len().min(8)]);
}

fn triangle() -> Vec<progpu_native_path_segment> {
    polygon(&[(10.0, 80.0), (50.0, 10.0), (90.0, 80.0)])
}

/// The triangle alone, black on white.
#[test]
fn a_filled_triangle_covers_its_rows_and_nothing_beside_them() {
    let Some(gpu) = common::Gpu::new() else { return };
    // SAFETY: the calls of the C ABIs with the handles of the device.
    unsafe {
        for round in 0..3u64 {
            let pixels = render(&gpu, 0x5a10 + round, 96, 96, |builder| {
                let brush = solid(builder, 0.0, 0.0, 0.0);
                let state = state(builder, None);
                let segments = triangle();
                draw_path(builder, &Fill { bounds: bounds_of(&segments), segments, brush }, state);
            });
            check_triangle(&pixels, 96, 96, &format!("the triangle, frame {round}"));
        }
    }
}

/// The triangle after paths that leave sums and lists of their tiles in workgroup memory: a
/// white path over the whole target (a backdrop in every row of its tiles), and white polylines
/// with many segments (full row lists), then the triangle.
#[test]
fn a_filled_triangle_after_other_paths_covers_its_rows_and_nothing_beside_them() {
    let Some(gpu) = common::Gpu::new() else { return };
    // SAFETY: the calls of the C ABIs with the handles of the device.
    unsafe {
        for round in 0..3u64 {
            let pixels = render(&gpu, 0x5a20 + round, 192, 96, |builder| {
                let white = solid(builder, 1.0, 1.0, 1.0);
                let black = solid(builder, 0.0, 0.0, 0.0);
                let state = state(builder, None);
                let cover = polygon(&[(-20.0, -20.0), (230.0, -20.0), (230.0, 120.0), (-20.0, 120.0)]);
                draw_path(builder, &Fill { bounds: bounds_of(&cover), segments: cover, brush: white }, state);
                let zigzag: Vec<(f32, f32)> =
                    (0..96).map(|index| (2.0 + index as f32 * 2.0, if index % 2 == 0 { 2.0 } else { 94.0 })).collect();
                let zigzag = polygon(&zigzag);
                draw_path(builder, &Fill { bounds: bounds_of(&zigzag), segments: zigzag, brush: white }, state);
                let segments = triangle();
                draw_path(builder, &Fill { bounds: bounds_of(&segments), segments, brush: black }, state);
            });
            check_triangle(&pixels, 192, 96, &format!("the triangle after other paths, frame {round}"));
            for y in [12, 30, 60, 85] {
                for x in [100, 140, 188] {
                    assert_eq!(WHITE, pixel(&pixels, 192, x, y), "right of the triangle at ({x}, {y}), frame {round}");
                }
            }
        }
    }
}

/// A path that covers the target under a square turned by 45 degrees about the middle of the
/// target (one analytic mask in the state): the path fills the diamond and nothing else.
#[test]
fn a_path_under_a_turned_clip_fills_the_diamond() {
    let Some(gpu) = common::Gpu::new() else { return };
    let (sin, cos) = std::f32::consts::FRAC_PI_4.sin_cos();
    // SAFETY: the calls of the C ABIs with the handles of the device.
    unsafe {
        for round in 0..3u64 {
            let pixels = render(&gpu, 0x5a30 + round, 96, 96, |builder| {
                let green = solid(builder, 0.0, 160.0 / 255.0, 0.0);
                let mask = progpu_native_scene_layer_mask {
                    struct_size: std::mem::size_of::<progpu_native_scene_layer_mask>() as u32,
                    kind: PROGPU_NATIVE_SCENE_LAYER_MASK_ROUNDED_RECTANGLE as u32,
                    flags: 0,
                    reserved: 0,
                    bounds: rect(28.0, 28.0, 40.0, 40.0),
                    transform: progpu_native_affine_2d {
                        m11: cos,
                        m12: sin,
                        m21: -sin,
                        m22: cos,
                        m31: 48.0 - 48.0 * cos + 48.0 * sin,
                        m32: 48.0 - 48.0 * sin - 48.0 * cos,
                    },
                    corner_radii_x: [0.0; 4],
                    corner_radii_y: [0.0; 4],
                    opacity: 1.0,
                    reserved0: 0,
                    reserved1: 0,
                    reserved2: 0,
                };
                let mut mask_index = 0u32;
                assert_eq!(1, progpu_native_scene_builder_add_rounded_rectangle_mask(builder, &mask, &mut mask_index));
                let state = state(builder, Some(mask_index));
                let segments = ellipse((48.0, 48.0), (88.0, 88.0));
                draw_path(builder, &Fill { bounds: bounds_of(&segments), segments, brush: green }, state);
            });
            let green = [0, 160, 0, 255];
            let at = |x, y| pixel(&pixels, 96, x, y);
            assert_eq!(green, at(48, 48), "the middle of the diamond, frame {round}");
            assert_eq!(green, at(48, 24), "under the top corner of the diamond, frame {round}");
            assert_eq!(green, at(70, 48), "before the right corner of the diamond, frame {round}");
            assert_eq!(green, at(26, 48), "after the left corner of the diamond, frame {round}");
            assert_eq!(WHITE, at(30, 30), "in the square that was not turned, outside the diamond, frame {round}");
            assert_eq!(WHITE, at(66, 66), "in the square that was not turned, outside the diamond, frame {round}");
            assert_eq!(WHITE, at(48, 16), "above the diamond, frame {round}");
            assert_eq!(WHITE, at(4, 4), "far outside, frame {round}");
        }
    }
}

/// The outlines of four letters H (straight quadratics, as the outlines of a font) filled as one
/// path with a linear gradient from red at the left of its box to blue at the right.
#[test]
fn outlines_filled_with_a_gradient_take_the_gradient_across_their_box() {
    let Some(gpu) = common::Gpu::new() else { return };
    const WIDTH: u32 = 128;
    const HEIGHT: u32 = 64;
    let mut segments = Vec::new();
    for letter in 0..4 {
        let left = 8.0 + letter as f32 * 28.0;
        let (top, bottom) = (20.0f32, 44.0f32);
        let outline = [
            (left, top),
            (left + 5.0, top),
            (left + 5.0, 30.0),
            (left + 15.0, 30.0),
            (left + 15.0, top),
            (left + 20.0, top),
            (left + 20.0, bottom),
            (left + 15.0, bottom),
            (left + 15.0, 34.0),
            (left + 5.0, 34.0),
            (left + 5.0, bottom),
            (left, bottom),
        ];
        for index in 0..outline.len() {
            segments.push(straight_quadratic(outline[index], outline[(index + 1) % outline.len()]));
        }
    }
    let bounds = bounds_of(&segments);
    // SAFETY: the calls of the C ABIs with the handles of the device.
    unsafe {
        for round in 0..3u64 {
            let pixels = render(&gpu, 0x5a40 + round, WIDTH, HEIGHT, |builder| {
                let mut brush: progpu_native_scene_brush = std::mem::zeroed();
                brush.type_ = PROGPU_NATIVE_SCENE_BRUSH_LINEAR_GRADIENT as u32;
                brush.opacity = 1.0;
                brush.spread_method = PROGPU_NATIVE_SCENE_GRADIENT_PAD as u32;
                brush.color_interpolation_mode = PROGPU_NATIVE_SCENE_GRADIENT_INTERPOLATE_SRGB as u32;
                brush.stop_count = 2;
                let red = progpu_native_color { r: 1.0, g: 0.0, b: 0.0, a: 1.0 };
                let blue = progpu_native_color { r: 0.0, g: 0.0, b: 1.0, a: 1.0 };
                brush.colors[0] = red;
                brush.colors[1] = blue;
                brush.offsets0 = [0.0, 1.0, 0.0, 0.0];
                let middle = (bounds.1 + bounds.3) * 0.5;
                brush.start_point = point(bounds.0, middle);
                brush.end_point = point(bounds.2, middle);
                brush.coordinate_transform0 = [1.0, 0.0, 0.0, 0.0];
                brush.coordinate_transform1 = [0.0, 1.0, 0.0, 0.0];
                let stops = [
                    progpu_native_scene_gradient_stop { color: red, offset: 0.0, reserved0: 0, reserved1: 0, reserved2: 0 },
                    progpu_native_scene_gradient_stop { color: blue, offset: 1.0, reserved0: 0, reserved1: 0, reserved2: 0 },
                ];
                let mut index = 0u32;
                assert_eq!(
                    1,
                    progpu_native_scene_builder_add_brush(builder, &brush, stops.as_ptr(), stops.len(), &mut index),
                    "add_brush: error {}",
                    progpu_native_scene_builder_last_error(builder)
                );
                let state = state(builder, None);
                draw_path(builder, &Fill { segments: segments.clone(), bounds, brush: index }, state);
            });
            let at = |x, y| pixel(&pixels, WIDTH, x, y);
            let (first, last) = (at(10, 26), at(110, 26));
            assert!(first[0] > 200 && first[2] < 60 && first[3] == 255, "the first stem, at the start of the gradient: {first:?}, frame {round}");
            assert!(last[2] > 200 && last[0] < 60 && last[3] == 255, "the last stem, at the end of the gradient: {last:?}, frame {round}");
            assert_eq!(WHITE, at(18, 26), "between the stems of the first letter, frame {round}");
            assert_eq!(WHITE, at(31, 32), "between the first two letters, frame {round}");
            let stems = (0..4).filter(|letter| at(10 + letter * 28, 40)[3] == 255 && at(10 + letter * 28, 40) != WHITE).count();
            assert_eq!(4, stems, "a stem of every letter is filled, frame {round}");
        }
    }
}
