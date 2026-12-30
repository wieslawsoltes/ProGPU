//! End-to-end Metal/WebGPU integration tests for the synchronous high-performance `NativeEngine`
//! and `NativeLayerEffects`, covering fast UI pipelines, contiguous inline analytic clip chains,
//! tiled paths + `NativePathScatter`, `PRESERVE_TARGET` (#511), `AdvancedBlend`, level-ordered
//! span batching (#513), `set_present_copy`, and warm-frame counters.

#![cfg(feature = "gpu")]

use progpu::native_scene::{
    engine::{
        LayerColorMatrixParams, LayerEffectTarget, NativeEngine, NativeEngineFrame,
        NativeLayerEffects,
    },
    wire::{self, WireRecord, constants::*},
};

struct GpuFixture {
    device: wgpu::Device,
    queue: wgpu::Queue,
}

impl GpuFixture {
    fn new() -> Self {
        let instance = wgpu::Instance::default();
        let adapter = pollster::block_on(instance.request_adapter(&wgpu::RequestAdapterOptions {
            power_preference: wgpu::PowerPreference::HighPerformance,
            compatible_surface: None,
            force_fallback_adapter: false,
            apply_limit_buckets: false,
        }))
        .expect("GPU adapter required for native_engine tests");
        let (device, queue) = pollster::block_on(adapter.request_device(&wgpu::DeviceDescriptor {
            label: Some("ProGPU native_engine test device"),
            required_features: wgpu::Features::empty(),
            required_limits: wgpu::Limits::default().using_resolution(adapter.limits()),
            ..Default::default()
        }))
        .expect("GPU device creation failed");
        Self { device, queue }
    }

    fn make_target(&self, width: u32, height: u32) -> (wgpu::Texture, wgpu::TextureView) {
        let texture = self.device.create_texture(&wgpu::TextureDescriptor {
            label: Some("native_engine test target"),
            size: wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT
                | wgpu::TextureUsages::TEXTURE_BINDING
                | wgpu::TextureUsages::COPY_SRC
                | wgpu::TextureUsages::COPY_DST,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let view = texture.create_view(&Default::default());
        (texture, view)
    }

    fn read_pixels(&self, texture: &wgpu::Texture) -> Vec<u8> {
        let row_bytes = texture.width() * 4;
        let pitch = row_bytes.div_ceil(256) * 256;
        let buffer = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("native_engine readback"),
            size: u64::from(pitch) * u64::from(texture.height()),
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });
        let mut encoder = self.device.create_command_encoder(&Default::default());
        encoder.copy_texture_to_buffer(
            texture.as_image_copy(),
            wgpu::TexelCopyBufferInfo {
                buffer: &buffer,
                layout: wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(pitch),
                    rows_per_image: Some(texture.height()),
                },
            },
            texture.size(),
        );
        self.queue.submit([encoder.finish()]);
        let (tx, rx) = std::sync::mpsc::channel();
        buffer.slice(..).map_async(wgpu::MapMode::Read, move |r| {
            let _ = tx.send(r);
        });
        self.device
            .poll(wgpu::PollType::Wait {
                submission_index: None,
                timeout: Some(std::time::Duration::from_secs(20)),
            })
            .unwrap();
        rx.recv().unwrap().unwrap();
        let bytes = buffer
            .slice(..)
            .get_mapped_range()
            .unwrap()
            .chunks_exact(pitch as usize)
            .flat_map(|row| row[..row_bytes as usize].iter().copied())
            .collect();
        buffer.unmap();
        bytes
    }
}

fn pixel(bytes: &[u8], width: u32, x: u32, y: u32) -> [u8; 4] {
    let idx = ((y * width + x) * 4) as usize;
    [bytes[idx], bytes[idx + 1], bytes[idx + 2], bytes[idx + 3]]
}

fn make_frame(width: u32, height: u32) -> NativeEngineFrame {
    NativeEngineFrame {
        width,
        height,
        dpi_scale: 1.0,
        ..Default::default()
    }
}

/// Minimal PGS1 binary stream builder for tests.
struct TestStreamBuilder {
    scene_id: u64,
    flags: u32,
    resources: Vec<wire::Resource>,
    commands: Vec<wire::Command>,
    arena: Vec<u8>,
}

impl TestStreamBuilder {
    fn new(scene_id: u64) -> Self {
        Self {
            scene_id,
            flags: 0,
            resources: Vec::new(),
            commands: Vec::new(),
            arena: Vec::new(),
        }
    }

    fn alloc(&mut self, bytes: &[u8]) -> (u32, u32) {
        let aligned = (self.arena.len() + 7) & !7;
        self.arena.resize(aligned, 0);
        let offset = self.arena.len() as u32;
        self.arena.extend_from_slice(bytes);
        (offset, bytes.len() as u32)
    }

    fn push_resource(
        &mut self,
        kind: u32,
        flags: u32,
        resource_id: u64,
        payload: &[u8],
        aux: &[u8],
    ) -> u32 {
        let (po, ps) = if payload.is_empty() {
            (0, 0)
        } else {
            self.alloc(payload)
        };
        let (ao, asz) = if aux.is_empty() {
            (0, 0)
        } else {
            self.alloc(aux)
        };
        let idx = self.resources.len() as u32;
        self.resources.push(wire::Resource {
            struct_size: wire::Resource::WIRE_SIZE as u32,
            kind,
            flags,
            payload_offset: po,
            payload_size: ps,
            auxiliary_offset: ao,
            auxiliary_size: asz,
            resource_id,
            ..Default::default()
        });
        idx
    }

    fn push_cmd(&mut self, kind: u32, flags: u32, res: u32, state: u32, payload: &[u8]) {
        let (po, ps) = if payload.is_empty() {
            (0, 0)
        } else {
            self.alloc(payload)
        };
        self.commands.push(wire::Command {
            struct_size: wire::Command::WIRE_SIZE as u32,
            kind,
            flags,
            resource_index: res,
            state_index: state,
            payload_offset: po,
            payload_size: ps,
            ..Default::default()
        });
    }

    fn finish(self) -> Vec<u8> {
        let res_off = wire::Header::WIRE_SIZE;
        let cmd_off = res_off + self.resources.len() * wire::Resource::WIRE_SIZE;
        let arena_off = (cmd_off + self.commands.len() * wire::Command::WIRE_SIZE + 7) & !7;
        let total = arena_off + self.arena.len();
        let mut out = vec![0u8; total];
        let header = wire::Header {
            magic: SCENE_STREAM_MAGIC,
            stream_version: SCENE_STREAM_VERSION,
            struct_size: wire::Header::WIRE_SIZE as u32,
            total_size: total as u32,
            endian_marker: SCENE_STREAM_ENDIAN_MARKER,
            flags: self.flags,
            scene_id: self.scene_id,
            resource_count: self.resources.len() as u32,
            command_count: self.commands.len() as u32,
            resource_stride: wire::Resource::WIRE_SIZE as u32,
            command_stride: wire::Command::WIRE_SIZE as u32,
            resource_offset: res_off as u32,
            command_offset: cmd_off as u32,
            arena_offset: arena_off as u32,
            arena_size: self.arena.len() as u32,
            ..Default::default()
        };
        let _ = header.write_into(&mut out[0..]);
        let base = arena_off as u32;
        for (i, r) in self.resources.iter().enumerate() {
            let mut rec = *r;
            if rec.payload_size != 0 {
                rec.payload_offset += base;
            }
            if rec.auxiliary_size != 0 {
                rec.auxiliary_offset += base;
            }
            let _ = rec.write_into(&mut out[res_off + i * wire::Resource::WIRE_SIZE..]);
        }
        for (i, c) in self.commands.iter().enumerate() {
            let mut rec = *c;
            if rec.payload_size != 0 {
                rec.payload_offset += base;
            }
            let _ = rec.write_into(&mut out[cmd_off + i * wire::Command::WIRE_SIZE..]);
        }
        out[arena_off..].copy_from_slice(&self.arena);
        out
    }
}

fn to_bytes<T: WireRecord>(record: &T) -> Vec<u8> {
    let mut b = vec![0u8; T::WIRE_SIZE];
    let _ = record.write_into(&mut b);
    b
}

fn identity_affine() -> wire::Affine2d {
    wire::Affine2d {
        m11: 1.0,
        m12: 0.0,
        m21: 0.0,
        m22: 1.0,
        m31: 0.0,
        m32: 0.0,
    }
}

#[allow(clippy::too_many_arguments)]
fn make_rect_prim(
    x: f32,
    y: f32,
    w: f32,
    h: f32,
    r: f32,
    g: f32,
    b: f32,
    a: f32,
) -> wire::AnalyticPrimitive {
    wire::AnalyticPrimitive {
        kind: PRIMITIVE_RECTANGLE,
        flags: 0,
        x,
        y,
        width: w,
        height: h,
        corner_radius: 0.0,
        stroke_thickness: 0.0,
        color: wire::Color { r, g, b, a },
        transform: identity_affine(),
    }
}

#[test]
#[ignore = "requires an actual GPU device"]
fn solid_box_inline_clips_level_batching_and_warm_counters() {
    let gpu = GpuFixture::new();
    let mut engine =
        NativeEngine::new(&gpu.device, &gpu.queue, wgpu::TextureFormat::Rgba8Unorm, 0).unwrap();
    let prewarm = engine.prewarm();
    assert!(prewarm.made > 0);

    let mut b = TestStreamBuilder::new(1);

    // Disjoint opaque red box at (10, 10, 30, 30) and green box at (50, 10, 30, 30)
    let r1 = b.push_resource(
        SCENE_RESOURCE_ANALYTIC_BATCH,
        0,
        10,
        &to_bytes(&make_rect_prim(10.0, 10.0, 30.0, 30.0, 1.0, 0.0, 0.0, 1.0)),
        &[],
    );
    let r2 = b.push_resource(
        SCENE_RESOURCE_ANALYTIC_BATCH,
        0,
        11,
        &to_bytes(&make_rect_prim(50.0, 10.0, 30.0, 30.0, 0.0, 1.0, 0.0, 1.0)),
        &[],
    );

    // Horizontal blue stroke at y=60 from x=10..90
    let stroke = wire::Stroke {
        struct_size: wire::Stroke::WIRE_SIZE as u32,
        kind: 0,
        flags: 0,
        point_offset: 0,
        point_count: 2,
        color: wire::Color {
            r: 0.0,
            g: 0.0,
            b: 1.0,
            a: 1.0,
        },
        transform: identity_affine(),
        stroke_thickness: 4.0,
        miter_limit: 4.0,
        ..Default::default()
    };
    let mut stroke_pts = Vec::new();
    stroke_pts.extend_from_slice(&to_bytes(&wire::Point { x: 10.0, y: 60.0 }));
    stroke_pts.extend_from_slice(&to_bytes(&wire::Point { x: 90.0, y: 60.0 }));
    let s1 = b.push_resource(
        SCENE_RESOURCE_STROKE_BATCH,
        0,
        12,
        &to_bytes(&stroke),
        &stroke_pts,
    );

    // Two nested rounded clip masks: outer (10..90, 70..120), inner (30..70, 75..115)
    let mask_outer = b.push_resource(
        SCENE_RESOURCE_LAYER_MASK,
        0,
        20,
        &to_bytes(&wire::LayerMask {
            kind: SCENE_LAYER_MASK_ROUNDED_RECTANGLE,
            flags: 0,
            opacity: 1.0,
            bounds: wire::ImageRect {
                x: 10.0,
                y: 70.0,
                width: 80.0,
                height: 50.0,
            },
            corner_radii_x: [4.0; 4],
            corner_radii_y: [4.0; 4],
            transform: identity_affine(),
            ..Default::default()
        }),
        &[],
    );
    let mask_inner = b.push_resource(
        SCENE_RESOURCE_LAYER_MASK,
        0,
        21,
        &to_bytes(&wire::LayerMask {
            kind: SCENE_LAYER_MASK_ROUNDED_RECTANGLE,
            flags: 0,
            opacity: 1.0,
            bounds: wire::ImageRect {
                x: 30.0,
                y: 75.0,
                width: 40.0,
                height: 40.0,
            },
            corner_radii_x: [4.0; 4],
            corner_radii_y: [4.0; 4],
            transform: identity_affine(),
            ..Default::default()
        }),
        &[],
    );
    let st_outer = b.push_resource(
        SCENE_RESOURCE_STATE,
        0,
        22,
        &to_bytes(&wire::State {
            flags: SCENE_STATE_MASK,
            opacity: 1.0,
            transform: identity_affine(),
            mask_resource_index: mask_outer,
            ..Default::default()
        }),
        &[],
    );
    let st_inner = b.push_resource(
        SCENE_RESOURCE_STATE,
        0,
        23,
        &to_bytes(&wire::State {
            flags: SCENE_STATE_MASK,
            opacity: 1.0,
            transform: identity_affine(),
            mask_resource_index: mask_inner,
            ..Default::default()
        }),
        &[],
    );
    let r_clipped = b.push_resource(
        SCENE_RESOURCE_ANALYTIC_BATCH,
        0,
        24,
        &to_bytes(&make_rect_prim(0.0, 70.0, 128.0, 58.0, 1.0, 1.0, 0.0, 1.0)),
        &[],
    );

    b.push_cmd(SCENE_COMMAND_DRAW_ANALYTIC, 0, r1, SCENE_NO_INDEX, &[]);
    b.push_cmd(SCENE_COMMAND_DRAW_STROKE_BATCH, 0, s1, SCENE_NO_INDEX, &[]);
    b.push_cmd(SCENE_COMMAND_DRAW_ANALYTIC, 0, r2, SCENE_NO_INDEX, &[]);
    b.push_cmd(SCENE_COMMAND_SAVE, 0, SCENE_NO_INDEX, st_outer, &[]);
    b.push_cmd(SCENE_COMMAND_SAVE, 0, SCENE_NO_INDEX, st_inner, &[]);
    b.push_cmd(
        SCENE_COMMAND_DRAW_ANALYTIC,
        0,
        r_clipped,
        SCENE_NO_INDEX,
        &[],
    );
    b.push_cmd(
        SCENE_COMMAND_RESTORE,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &[],
    );
    b.push_cmd(
        SCENE_COMMAND_RESTORE,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &[],
    );

    let stream = b.finish();
    let (target, view) = gpu.make_target(128, 128);
    let frame = make_frame(128, 128);

    // Frame 1 (cold buffers)
    engine
        .render_scene_borrowed(&frame, &stream, &view, Some(&target))
        .unwrap();
    let c1 = engine.read_frame_counters();
    assert_eq!(c1.submit_count, 1);
    assert_eq!(
        c1.render_pipelines_created, 0,
        "prewarmed pipelines should not rebuild"
    );
    assert!(
        c1.draw_call_count <= 3,
        "expected level-batched <= 3 draws, got {}",
        c1.draw_call_count
    );

    // Frame 2 (identical stream -> RangeUploadMirror should upload ONLY root uniforms!)
    engine
        .render_scene_borrowed(&frame, &stream, &view, Some(&target))
        .unwrap();
    let c2 = engine.read_frame_counters();
    assert_eq!(c2.render_pipelines_created, 0);
    assert_eq!(
        c2.buffer_write_count, 1,
        "identical warm frame should write only uniforms"
    );

    let px = gpu.read_pixels(&target);
    assert_eq!(pixel(&px, 128, 25, 25), [255, 0, 0, 255], "red opaque rect");
    assert_eq!(
        pixel(&px, 128, 65, 25),
        [0, 255, 0, 255],
        "green opaque rect"
    );
    assert_eq!(pixel(&px, 128, 50, 60), [0, 0, 255, 255], "blue stroke");
    assert_eq!(
        pixel(&px, 128, 50, 95),
        [255, 255, 0, 255],
        "inside both clips"
    );
    assert_eq!(
        pixel(&px, 128, 15, 95),
        [0, 0, 0, 0],
        "outside inner nested clip"
    );
}

#[test]
#[ignore = "requires an actual GPU device"]
fn tiled_paths_scatter_preserve_target_and_advanced_blend() {
    let gpu = GpuFixture::new();
    let mut engine =
        NativeEngine::new(&gpu.device, &gpu.queue, wgpu::TextureFormat::Rgba8Unorm, 0).unwrap();
    let (target, view) = gpu.make_target(128, 128);

    // Frame 1: fill entire canvas solid green (0, 255, 0, 255)
    let mut bg = TestStreamBuilder::new(10);
    let r_bg = bg.push_resource(
        SCENE_RESOURCE_ANALYTIC_BATCH,
        0,
        1,
        &to_bytes(&make_rect_prim(0.0, 0.0, 128.0, 128.0, 0.0, 1.0, 0.0, 1.0)),
        &[],
    );
    bg.push_cmd(SCENE_COMMAND_DRAW_ANALYTIC, 0, r_bg, SCENE_NO_INDEX, &[]);
    let bg_stream = bg.finish();
    engine
        .render_scene_borrowed(&make_frame(128, 128), &bg_stream, &view, Some(&target))
        .unwrap();

    // Frame 2: PRESERVE_TARGET = true + AdvancedBlend Multiply layer (PR #511)
    // Plus 10 distinct filled square paths (>= 8 triggers NativePathScatter!)
    let mut fg = TestStreamBuilder::new(11);

    let layer_red = wire::Layer {
        flags: SCENE_LAYER_BOUNDS,
        blend_mode: BLEND_MULTIPLY,
        opacity: 1.0,
        bounds: wire::ImageRect {
            x: 64.0,
            y: 16.0,
            width: 32.0,
            height: 32.0,
        },
        effect_resource_index: SCENE_NO_INDEX,
        mask_resource_index: SCENE_NO_INDEX,
        ..Default::default()
    };
    let r_red = fg.push_resource(
        SCENE_RESOURCE_ANALYTIC_BATCH,
        0,
        2,
        &to_bytes(&make_rect_prim(64.0, 16.0, 32.0, 32.0, 1.0, 0.0, 0.0, 1.0)),
        &[],
    );
    fg.push_cmd(
        SCENE_COMMAND_PUSH_LAYER,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &to_bytes(&layer_red),
    );
    fg.push_cmd(SCENE_COMMAND_DRAW_ANALYTIC, 0, r_red, SCENE_NO_INDEX, &[]);
    fg.push_cmd(
        SCENE_COMMAND_POP_LAYER,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &[],
    );

    // 10 distinct square paths at y=80..92 to trigger tiled compute + NativePathScatter!
    let mut path_payload = Vec::new();
    let mut path_aux = Vec::new();
    for i in 0..10u32 {
        let x0 = (4 + i * 12) as f32;
        let y0 = 80.0;
        let x1 = x0 + 8.0 + (i as f32 * 0.1);
        let y1 = 92.0;
        let seg_offset = (path_aux.len() / wire::PathSegment::WIRE_SIZE) as u64;
        let segs = [
            wire::PathSegment {
                p0: wire::Point { x: x0, y: y0 },
                p1: wire::Point { x: x1, y: y0 },
                kind: 0,
                ..Default::default()
            },
            wire::PathSegment {
                p0: wire::Point { x: x1, y: y0 },
                p1: wire::Point { x: x1, y: y1 },
                kind: 0,
                ..Default::default()
            },
            wire::PathSegment {
                p0: wire::Point { x: x1, y: y1 },
                p1: wire::Point { x: x0, y: y1 },
                kind: 0,
                ..Default::default()
            },
            wire::PathSegment {
                p0: wire::Point { x: x0, y: y1 },
                p1: wire::Point { x: x0, y: y0 },
                kind: 0,
                ..Default::default()
            },
        ];
        for s in &segs {
            path_aux.extend_from_slice(&to_bytes(s));
        }
        let pf = wire::PathFill {
            segment_offset: seg_offset,
            segment_count: 4,
            boolean_node_offset: 0,
            boolean_node_count: 0,
            min_x: x0,
            min_y: y0,
            max_x: x1,
            max_y: y1,
            color: wire::Color {
                r: 0.0,
                g: 0.0,
                b: 1.0,
                a: 1.0,
            },
            transform: identity_affine(),
            fill_rule: 0,
            sample_grid: 0,
        };
        path_payload.extend_from_slice(&to_bytes(&pf));
    }
    let pres = fg.push_resource(SCENE_RESOURCE_PATH_BATCH, 0, 100, &path_payload, &path_aux);
    fg.push_cmd(SCENE_COMMAND_DRAW_PATH, 0, pres, SCENE_NO_INDEX, &[]);

    let fg_stream = fg.finish();
    let mut frame2 = make_frame(128, 128);
    frame2.preserve_target = true;

    let (present_tex, _) = gpu.make_target(128, 128);
    engine.set_present_copy(target.clone(), present_tex.clone());
    engine
        .render_scene_borrowed(&frame2, &fg_stream, &view, Some(&target))
        .unwrap();

    let px = gpu.read_pixels(&present_tex);
    assert_eq!(
        pixel(&px, 128, 10, 10),
        [0, 255, 0, 255],
        "PRESERVE_TARGET green survived"
    );
    assert_eq!(
        pixel(&px, 128, 80, 32),
        [0, 0, 0, 255],
        "AdvancedBlend Multiply red*green == black"
    );
    assert_eq!(
        pixel(&px, 128, 68, 86),
        [0, 0, 255, 255],
        "tiled path + NativePathScatter blue"
    );
}

#[test]
#[ignore = "requires an actual GPU device"]
fn layer_effects_color_matrix_invert() {
    let gpu = GpuFixture::new();
    let mut fx = NativeLayerEffects::new(&gpu.device, &gpu.queue);
    let (src_tex, src_view) = gpu.make_target(16, 16);
    let (dst_tex, dst_view) = gpu.make_target(16, 16);

    let mut red = vec![0u8; 16 * 16 * 4];
    for p in red.chunks_exact_mut(4) {
        p.copy_from_slice(&[255, 0, 0, 255]);
    }
    gpu.queue.write_texture(
        src_tex.as_image_copy(),
        &red,
        wgpu::TexelCopyBufferLayout {
            offset: 0,
            bytes_per_row: Some(16 * 4),
            rows_per_image: Some(16),
        },
        src_tex.size(),
    );

    let params = LayerColorMatrixParams {
        premultiplied_input: true,
        rows: [
            [-1.0, 0.0, 0.0, 0.0],
            [0.0, -1.0, 0.0, 0.0],
            [0.0, 0.0, -1.0, 0.0],
            [0.0, 0.0, 0.0, 1.0],
            [1.0, 1.0, 1.0, 0.0],
        ],
    };
    let target = LayerEffectTarget {
        width: 16,
        height: 16,
        first_view: Some(&src_view),
        second_view: None,
        output_view: &dst_view,
    };
    fx.color_matrix(&target, &params).unwrap();

    let px = gpu.read_pixels(&dst_tex);
    assert_eq!(
        pixel(&px, 16, 8, 8),
        [0, 255, 255, 255],
        "color matrix inverted red to cyan"
    );
}

#[test]
#[ignore = "requires an actual GPU device"]
fn text_upright_keyed_outlines_perspective_layer_and_group_delta() {
    let gpu = GpuFixture::new();
    let mut engine =
        NativeEngine::new(&gpu.device, &gpu.queue, wgpu::TextureFormat::Rgba8Unorm, 0).unwrap();

    // Register a simple solid square glyph outline (0..10, -10..0) under face=42, glyph=7.
    let segs = [
        wire::PathSegment {
            p0: wire::Point { x: 0.0, y: 0.0 },
            p1: wire::Point { x: 10.0, y: 0.0 },
            kind: 0,
            ..Default::default()
        },
        wire::PathSegment {
            p0: wire::Point { x: 10.0, y: 0.0 },
            p1: wire::Point { x: 10.0, y: 10.0 },
            kind: 0,
            ..Default::default()
        },
        wire::PathSegment {
            p0: wire::Point { x: 10.0, y: 10.0 },
            p1: wire::Point { x: 0.0, y: 10.0 },
            kind: 0,
            ..Default::default()
        },
        wire::PathSegment {
            p0: wire::Point { x: 0.0, y: 10.0 },
            p1: wire::Point { x: 0.0, y: 0.0 },
            kind: 0,
            ..Default::default()
        },
    ];
    let outline = wire::RegisteredGlyphOutline {
        key: wire::GlyphOutlineKey {
            face: 42,
            glyph: 7,
            variant: 0,
        },
        segment_offset: 0,
        segment_count: 4,
        min_x: 0.0,
        min_y: 0.0,
        max_x: 10.0,
        max_y: 10.0,
    };
    engine.register_glyph_outlines(&[outline], &segs).unwrap();

    let mut b = TestStreamBuilder::new(20);
    let style_res = b.push_resource(
        SCENE_RESOURCE_TEXT_STYLE_TABLE,
        0,
        1,
        &to_bytes(&wire::TextStyle {
            color: wire::Color {
                r: 1.0,
                g: 1.0,
                b: 1.0,
                a: 1.0,
            },
            text_rendering_mode: SCENE_TEXT_GRAYSCALE,
            ..Default::default()
        }),
        &[],
    );
    let glyph_key = wire::GlyphKey {
        outline: wire::GlyphOutlineKey {
            face: 42,
            glyph: 7,
            variant: 0,
        },
        raster_scale: 1.0,
        subpixel_x: 0.0,
    };
    let glyph_res = b.push_resource(
        SCENE_RESOURCE_GLYPH_RUN,
        SCENE_GLYPH_OUTLINE_KEYS,
        2,
        &to_bytes(&glyph_key),
        &[],
    );
    let mut glyph_cmd_payload = to_bytes(&wire::GlyphDraw {
        glyph_count: 1,
        style_resource_index: style_res,
        style_index: 0,
        ..Default::default()
    });
    glyph_cmd_payload.extend_from_slice(&to_bytes(&wire::PositionedGlyph {
        outline_index: 0,
        position: wire::Point { x: 20.0, y: 20.0 },
        basis_x: wire::Point { x: 1.0, y: 0.0 },
        basis_y: wire::Point { x: 0.0, y: 1.0 },
        color: wire::Color {
            r: 1.0,
            g: 1.0,
            b: 1.0,
            a: 1.0,
        },
        atlas_to_logical_scale: 1.0,
        bold_offset: 0.0,
        italic_skew: 0.0,
        ..Default::default()
    }));
    b.push_cmd(
        SCENE_COMMAND_DRAW_GLYPH_RUN,
        SCENE_GLYPH_STYLED,
        glyph_res,
        SCENE_NO_INDEX,
        &glyph_cmd_payload,
    );

    // Perspective composite layer (PR #512): identity 3x3 homography translated to (60, 20), 32x32 magenta box
    let persp = wire::PerspectiveComposite {
        struct_size: wire::PerspectiveComposite::WIRE_SIZE as u32,
        flags: 0,
        sampling: 0,
        reserved: 0,
        m11: 1.0,
        m12: 0.0,
        m13: 0.0,
        m21: 0.0,
        m22: 1.0,
        m23: 0.0,
        m31: 60.0,
        m32: 20.0,
        m33: 1.0,
        reserved0: 0,
    };
    let persp_res = b.push_resource(
        SCENE_RESOURCE_PERSPECTIVE_COMPOSITE,
        0,
        3,
        &to_bytes(&persp),
        &[],
    );
    let persp_layer = wire::Layer {
        flags: SCENE_LAYER_BOUNDS | SCENE_LAYER_PERSPECTIVE,
        blend_mode: BLEND_SRC_OVER,
        opacity: 1.0,
        bounds: wire::ImageRect {
            x: 0.0,
            y: 0.0,
            width: 32.0,
            height: 32.0,
        },
        effect_resource_index: SCENE_NO_INDEX,
        mask_resource_index: SCENE_NO_INDEX,
        reserved1: persp_res,
        ..Default::default()
    };
    let r_mag = b.push_resource(
        SCENE_RESOURCE_ANALYTIC_BATCH,
        0,
        4,
        &to_bytes(&make_rect_prim(0.0, 0.0, 32.0, 32.0, 1.0, 0.0, 1.0, 1.0)),
        &[],
    );
    b.push_cmd(
        SCENE_COMMAND_PUSH_LAYER,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &to_bytes(&persp_layer),
    );
    b.push_cmd(SCENE_COMMAND_DRAW_ANALYTIC, 0, r_mag, SCENE_NO_INDEX, &[]);
    b.push_cmd(
        SCENE_COMMAND_POP_LAYER,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &[],
    );

    let stream = b.finish();
    let (target, view) = gpu.make_target(128, 128);
    engine
        .render_scene_borrowed(&make_frame(128, 128), &stream, &view, Some(&target))
        .unwrap();

    let px = gpu.read_pixels(&target);
    // Font coordinates are Y-up: glyph [0..10] above baseline y=20 renders at screen y=10..20.
    let gp = pixel(&px, 128, 25, 15);
    assert!(
        gp[0] > 200 && gp[1] > 200 && gp[2] > 200 && gp[3] > 200,
        "keyed upright glyph should render white at (25, 15), got {gp:?}"
    );
    assert_eq!(
        pixel(&px, 128, 76, 36),
        [255, 0, 255, 255],
        "perspective layer magenta at (76, 36)"
    );

    // Retained group-delta tree smoke test
    let mut gd = TestStreamBuilder::new(99);
    gd.flags = SCENE_FLAG_GROUP_DELTA;
    let grecord = wire::GroupRecord {
        struct_size: wire::GroupRecord::WIRE_SIZE as u32,
        group_id: 1,
        parent_id: 0,
        index: GROUP_APPEND,
        ..Default::default()
    };
    gd.push_cmd(
        SCENE_COMMAND_GROUP_ADD,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &to_bytes(&grecord),
    );
    let delta_bytes = gd.finish();
    let metrics = engine.apply_group_delta(&delta_bytes).unwrap();
    assert_eq!(metrics.record_count, 1);
    assert_eq!(metrics.group_count, 1);
    assert!(engine.get_group(99, 1).is_some());

    engine.release_glyph_face(42).unwrap();
    engine.trim_memory();
}

#[test]
#[ignore = "requires an actual GPU device"]
fn compact_glyphs_monotone_area_and_inline_clipped_image() {
    let gpu = GpuFixture::new();
    let mut engine =
        NativeEngine::new(&gpu.device, &gpu.queue, wgpu::TextureFormat::Rgba8Unorm, 0).unwrap();

    // Register a simple 10x10 square glyph outline under face=77, glyph=3.
    let segs = [
        wire::PathSegment {
            p0: wire::Point { x: 0.0, y: 0.0 },
            p1: wire::Point { x: 10.0, y: 0.0 },
            kind: 0,
            ..Default::default()
        },
        wire::PathSegment {
            p0: wire::Point { x: 10.0, y: 0.0 },
            p1: wire::Point { x: 10.0, y: 10.0 },
            kind: 0,
            ..Default::default()
        },
        wire::PathSegment {
            p0: wire::Point { x: 10.0, y: 10.0 },
            p1: wire::Point { x: 0.0, y: 10.0 },
            kind: 0,
            ..Default::default()
        },
        wire::PathSegment {
            p0: wire::Point { x: 0.0, y: 10.0 },
            p1: wire::Point { x: 0.0, y: 0.0 },
            kind: 0,
            ..Default::default()
        },
    ];
    let outline = wire::RegisteredGlyphOutline {
        key: wire::GlyphOutlineKey {
            face: 77,
            glyph: 3,
            variant: 0,
        },
        segment_offset: 0,
        segment_count: 4,
        min_x: 0.0,
        min_y: 0.0,
        max_x: 10.0,
        max_y: 10.0,
    };
    engine.register_glyph_outlines(&[outline], &segs).unwrap();

    let mut b = TestStreamBuilder::new(21);
    // 1. Compact 12-byte glyph run (PR #516)
    let style_res = b.push_resource(
        SCENE_RESOURCE_TEXT_STYLE_TABLE,
        0,
        1,
        &to_bytes(&wire::TextStyle {
            color: wire::Color {
                r: 1.0,
                g: 1.0,
                b: 1.0,
                a: 1.0,
            },
            text_rendering_mode: SCENE_TEXT_GRAYSCALE,
            ..Default::default()
        }),
        &[],
    );
    let glyph_key = wire::GlyphKey {
        outline: wire::GlyphOutlineKey {
            face: 77,
            glyph: 3,
            variant: 0,
        },
        raster_scale: 1.0,
        subpixel_x: 0.0,
    };
    let glyph_res = b.push_resource(
        SCENE_RESOURCE_GLYPH_RUN,
        SCENE_GLYPH_OUTLINE_KEYS,
        2,
        &to_bytes(&glyph_key),
        &[],
    );
    let mut compact_payload = to_bytes(&wire::GlyphDraw {
        struct_size: wire::GlyphDraw::WIRE_SIZE as u32,
        glyph_count: 1,
        style_resource_index: style_res,
        style_index: 0,
        reserved0: 1.0f32.to_bits(),
        reserved1: 0,
    });
    compact_payload.extend_from_slice(&to_bytes(&wire::CompactGlyph {
        outline_index: 0,
        x: 10.0,
        y: 20.0,
    }));
    b.push_cmd(
        SCENE_COMMAND_DRAW_GLYPH_RUN,
        SCENE_GLYPH_STYLED | SCENE_GLYPH_COMPACT,
        glyph_res,
        SCENE_NO_INDEX,
        &compact_payload,
    );

    // 2. Monotone-X linear area chart (6 segments -> triggers PR #517 NativeMonotoneArea.wgsl)
    let area_pts = [
        wire::Point { x: 10.0, y: 110.0 },
        wire::Point { x: 10.0, y: 80.0 },
        wire::Point { x: 25.0, y: 70.0 },
        wire::Point { x: 40.0, y: 60.0 },
        wire::Point { x: 55.0, y: 85.0 },
        wire::Point { x: 55.0, y: 110.0 },
    ];
    let mut area_segs = Vec::new();
    for i in 0..area_pts.len() {
        let p0 = area_pts[i];
        let p1 = area_pts[(i + 1) % area_pts.len()];
        area_segs.extend_from_slice(&to_bytes(&wire::PathSegment {
            p0,
            p1,
            kind: 0,
            ..Default::default()
        }));
    }
    let area_fill = wire::PathFill {
        segment_offset: 0,
        segment_count: area_pts.len() as u64,
        min_x: 10.0,
        min_y: 60.0,
        max_x: 55.0,
        max_y: 110.0,
        fill_rule: 0,
        sample_grid: 8,
        color: wire::Color {
            r: 0.0,
            g: 1.0,
            b: 0.0,
            a: 1.0,
        },
        transform: wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 0.0,
            m32: 0.0,
        },
        ..Default::default()
    };
    let area_res = b.push_resource(
        SCENE_RESOURCE_PATH_BATCH,
        0,
        3,
        &to_bytes(&area_fill),
        &area_segs,
    );
    b.push_cmd(SCENE_COMMAND_DRAW_PATH, 0, area_res, SCENE_NO_INDEX, &[]);

    // 3. Retained image clipped by circular rounded-rect inline clip (PR #517 NativeTextureRetainedClip.wgsl)
    let mut img_pixels = Vec::with_capacity(32 * 32 * 4);
    for _ in 0..(32 * 32) {
        img_pixels.extend_from_slice(&[0, 0, 255, 255]);
    }
    let img_res = b.push_resource(SCENE_RESOURCE_IMAGE, 0, 4, &img_pixels, &[]);
    let clip_mask = wire::LayerMask {
        struct_size: wire::LayerMask::WIRE_SIZE as u32,
        kind: SCENE_LAYER_MASK_ROUNDED_RECTANGLE,
        flags: 0,
        opacity: 1.0,
        bounds: wire::ImageRect {
            x: 64.0,
            y: 64.0,
            width: 32.0,
            height: 32.0,
        },
        corner_radii_x: [16.0; 4],
        corner_radii_y: [16.0; 4],
        transform: wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 0.0,
            m32: 0.0,
        },
        ..Default::default()
    };
    let clip_mask_res =
        b.push_resource(SCENE_RESOURCE_LAYER_MASK, 0, 5, &to_bytes(&clip_mask), &[]);
    let clip_state = wire::State {
        struct_size: wire::State::WIRE_SIZE as u32,
        flags: SCENE_STATE_MASK,
        opacity: 1.0,
        transform: wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 0.0,
            m32: 0.0,
        },
        mask_resource_index: clip_mask_res,
        guideline_resource_index: SCENE_NO_INDEX,
        ..Default::default()
    };
    let clip_state_res = b.push_resource(SCENE_RESOURCE_STATE, 0, 6, &to_bytes(&clip_state), &[]);
    let img_draw = wire::ImageDraw {
        struct_size: wire::ImageDraw::WIRE_SIZE as u32,
        source_rect: wire::ImageRect {
            x: 0.0,
            y: 0.0,
            width: 32.0,
            height: 32.0,
        },
        destination_rect: wire::ImageRect {
            x: 64.0,
            y: 64.0,
            width: 32.0,
            height: 32.0,
        },
        transform: wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 0.0,
            m32: 0.0,
        },
        opacity: 1.0,
        sampling: IMAGE_SAMPLING_LINEAR,
        flags: 0,
        image_width: 32,
        image_height: 32,
        row_bytes: 32 * 4,
        ..Default::default()
    };
    b.push_cmd(SCENE_COMMAND_SAVE, 0, SCENE_NO_INDEX, clip_state_res, &[]);
    b.push_cmd(
        SCENE_COMMAND_DRAW_IMAGE,
        0,
        img_res,
        SCENE_NO_INDEX,
        &to_bytes(&img_draw),
    );
    b.push_cmd(
        SCENE_COMMAND_RESTORE,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &[],
    );

    let stream = b.finish();
    let (target, view) = gpu.make_target(128, 128);
    engine
        .render_scene_borrowed(&make_frame(128, 128), &stream, &view, Some(&target))
        .unwrap();

    let px = gpu.read_pixels(&target);
    // 1. Compact glyph white at (15, 15)
    let gp = pixel(&px, 128, 15, 15);
    assert!(
        gp[0] > 200 && gp[1] > 200 && gp[2] > 200 && gp[3] > 200,
        "compact glyph should render white at (15, 15), got {gp:?}"
    );
    // 2. Monotone area green inside (35, 95) and transparent above slope (35, 55)
    assert_eq!(
        pixel(&px, 128, 35, 95),
        [0, 255, 0, 255],
        "monotone area interior should be green"
    );
    assert_eq!(
        pixel(&px, 128, 35, 55),
        [0, 0, 0, 0],
        "above monotone area should be transparent"
    );
    // 3. Circular inline-clipped image blue at center (80, 80) and transparent at corner (65, 65)
    assert_eq!(
        pixel(&px, 128, 80, 80),
        [0, 0, 255, 255],
        "circular clipped image center should be blue"
    );
    assert_eq!(
        pixel(&px, 128, 65, 65),
        [0, 0, 0, 0],
        "circular clipped image corner should be clipped out"
    );
}

#[test]
#[ignore = "requires an actual GPU device"]
fn async_prewarm_pipeline_record_lazy_atlases_and_shader_factory() {
    use progpu::native_scene::engine::SharedPipelineCache;
    use std::sync::{
        Arc,
        atomic::{AtomicUsize, Ordering},
    };

    let gpu = GpuFixture::new();
    let format = wgpu::TextureFormat::Rgba8Unorm;
    let shared = SharedPipelineCache::new(&gpu.device);
    let factory_calls = Arc::new(AtomicUsize::new(0));
    let factory_calls_clone = Arc::clone(&factory_calls);
    shared.set_shader_module_factory(Some(Arc::new(move |_device, _label, _source| {
        factory_calls_clone.fetch_add(1, Ordering::Relaxed);
        None
    })));

    let mut engine = NativeEngine::new_shared(&gpu.device, &gpu.queue, format, 0, shared).unwrap();

    // 1. Solid-only frame must keep GlyphAtlas lazy (0 pages allocated).
    let mut b = TestStreamBuilder::new(31);
    let r1 = b.push_resource(
        SCENE_RESOURCE_ANALYTIC_BATCH,
        0,
        10,
        &to_bytes(&make_rect_prim(8.0, 8.0, 32.0, 32.0, 0.2, 0.6, 0.9, 1.0)),
        &[],
    );
    b.push_cmd(SCENE_COMMAND_DRAW_ANALYTIC, 0, r1, SCENE_NO_INDEX, &[]);
    let stream = b.finish();
    let (target, view) = gpu.make_target(64, 64);
    engine
        .render_scene_borrowed(&make_frame(64, 64), &stream, &view, Some(&target))
        .unwrap();
    let counters = engine.read_frame_counters();
    assert_eq!(
        counters.glyph_atlas_pages, 0,
        "solid-only scene should not eagerly allocate the glyph atlas"
    );
    assert!(
        factory_calls.load(Ordering::Relaxed) >= 1,
        "shader module factory hook should be consulted on shader compilation"
    );

    // 2. Write PGPR pipeline record and inspect/validate it.
    let record = engine.write_pipeline_record();
    let info = SharedPipelineCache::inspect_pipeline_record(&record)
        .expect("written PGPR pipeline record should decode");
    assert_eq!(info.build, SharedPipelineCache::build_identity());
    assert_eq!(
        info.adapter,
        SharedPipelineCache::adapter_identity(&gpu.device)
    );
    assert!(info.key_count >= 1, "record should contain used pipelines");

    // Wrong format or truncated record must be rejected cleanly.
    let other_cache = SharedPipelineCache::new(&gpu.device);
    assert_eq!(
        other_cache.read_pipeline_record(&record, wgpu::TextureFormat::Bgra8Unorm),
        0,
        "mismatched target format record must yield 0 accepted keys"
    );
    assert_eq!(
        other_cache.read_pipeline_record(&record[..8], format),
        0,
        "truncated record must yield 0 accepted keys"
    );

    // 3. Load valid record into a fresh SharedPipelineCache and run async background prewarm.
    let accepted = other_cache.read_pipeline_record(&record, format);
    assert_eq!(accepted as u32, info.key_count);
    assert!(
        other_cache.start_prewarm(format),
        "async background prewarm should start"
    );
    other_cache.wait_prewarm();
    let status = other_cache.prewarm_status();
    assert!(!status.running);
    assert_eq!(status.queued, u64::from(info.key_count));
    assert_eq!(status.made, u64::from(info.key_count));
    assert_eq!(status.skipped, 0);

    // Second prewarm pass on same keys skips all already-cached pipelines.
    assert!(other_cache.start_prewarm(format));
    other_cache.wait_prewarm();
    let status2 = other_cache.prewarm_status();
    assert!(!status2.running);
    assert_eq!(status2.made, 0);
    assert_eq!(status2.skipped, u64::from(info.key_count));
}

#[test]
#[ignore = "requires an actual GPU device"]
fn shared_layer_slot_large_layer_then_smaller_effect_layer_renders_cleanly() {
    // Regression test for ProGPU#569 (D1): a wide non-effect layer followed by a smaller
    // GaussianBlur effect layer sharing slot 0 in the same frame previously shrank slot 0's
    // backing texture down to the smaller effect layer, triggering a wgpu set_scissor_rect panic.
    let gpu = GpuFixture::new();
    let mut engine =
        NativeEngine::new(&gpu.device, &gpu.queue, wgpu::TextureFormat::Rgba8Unorm, 0).unwrap();

    let mut b = TestStreamBuilder::new(569);

    // Layer 1 (slot 0, wide non-effect layer: 240 x 40, opacity 0.9 forces layer materialization)
    let wide_layer = wire::Layer {
        flags: SCENE_LAYER_BOUNDS,
        blend_mode: BLEND_SRC_OVER,
        opacity: 0.9,
        bounds: wire::ImageRect {
            x: 8.0,
            y: 8.0,
            width: 240.0,
            height: 40.0,
        },
        effect_resource_index: SCENE_NO_INDEX,
        mask_resource_index: SCENE_NO_INDEX,
        ..Default::default()
    };
    let r_wide = b.push_resource(
        SCENE_RESOURCE_ANALYTIC_BATCH,
        0,
        1,
        &to_bytes(&make_rect_prim(8.0, 8.0, 240.0, 40.0, 0.0, 0.0, 1.0, 1.0)),
        &[],
    );
    b.push_cmd(
        SCENE_COMMAND_PUSH_LAYER,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &to_bytes(&wide_layer),
    );
    b.push_cmd(SCENE_COMMAND_DRAW_ANALYTIC, 0, r_wide, SCENE_NO_INDEX, &[]);
    b.push_cmd(
        SCENE_COMMAND_POP_LAYER,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &[],
    );

    // Layer 2 (reuses slot 0, smaller GaussianBlur effect layer: 64 x 64)
    let eff_chain = wire::EffectChain {
        struct_size: wire::EffectChain::WIRE_SIZE as u32,
        effect_count: 1,
        ..Default::default()
    };
    let eff = wire::GroupEffect {
        kind: GROUP_EFFECT_GAUSSIAN_BLUR,
        flags: 0,
        sigma_x: 2.0,
        sigma_y: 2.0,
        ..Default::default()
    };
    let eff_res = b.push_resource(
        SCENE_RESOURCE_EFFECT_CHAIN,
        0,
        2,
        &to_bytes(&eff_chain),
        &to_bytes(&eff),
    );
    let small_effect_layer = wire::Layer {
        flags: SCENE_LAYER_BOUNDS,
        blend_mode: BLEND_SRC_OVER,
        opacity: 1.0,
        bounds: wire::ImageRect {
            x: 16.0,
            y: 64.0,
            width: 64.0,
            height: 64.0,
        },
        effect_resource_index: eff_res,
        mask_resource_index: SCENE_NO_INDEX,
        ..Default::default()
    };
    let r_small = b.push_resource(
        SCENE_RESOURCE_ANALYTIC_BATCH,
        0,
        3,
        &to_bytes(&make_rect_prim(24.0, 72.0, 48.0, 48.0, 1.0, 0.0, 0.0, 1.0)),
        &[],
    );
    b.push_cmd(
        SCENE_COMMAND_PUSH_LAYER,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &to_bytes(&small_effect_layer),
    );
    b.push_cmd(SCENE_COMMAND_DRAW_ANALYTIC, 0, r_small, SCENE_NO_INDEX, &[]);
    b.push_cmd(
        SCENE_COMMAND_POP_LAYER,
        0,
        SCENE_NO_INDEX,
        SCENE_NO_INDEX,
        &[],
    );

    let stream = b.finish();
    let (target, view) = gpu.make_target(256, 160);
    engine
        .render_scene_borrowed(&make_frame(256, 160), &stream, &view, Some(&target))
        .unwrap();

    let px = gpu.read_pixels(&target);
    // Right half of the wide non-effect layer (x=200 > 64) must be blue and intact!
    let wide_px = pixel(&px, 256, 200, 28);
    assert!(
        wide_px[2] > 200 && wide_px[0] < 10 && wide_px[3] > 200,
        "wide layer right half should render blue, got {wide_px:?}"
    );
    // Center of the smaller blurred effect layer must be red and intact!
    let blur_px = pixel(&px, 256, 48, 96);
    assert!(
        blur_px[0] > 200 && blur_px[2] < 10 && blur_px[3] > 200,
        "smaller blurred effect layer center should render red, got {blur_px:?}"
    );
}

#[test]
#[ignore = "requires an actual GPU device"]
fn path_atlas_mid_frame_overflow_preserves_earlier_page_tiles() {
    // Regression test for ProGPU#569 (D2): overflowing PathAtlas past MAX_ATLAS_SIZE (4096)
    // mid-frame must archive the prior page so earlier path draws keep sampling valid coverage
    // instead of being overwritten by post-overflow tiles.
    let gpu = GpuFixture::new();
    let mut engine =
        NativeEngine::new(&gpu.device, &gpu.queue, wgpu::TextureFormat::Rgba8Unorm, 0).unwrap();

    let mut b = TestStreamBuilder::new(570);
    let mut path_payload = Vec::new();
    let mut path_aux = Vec::new();

    let mut push_rect_path =
        |x0: f32, y0: f32, x1: f32, y1: f32, transform: wire::Affine2d, color: wire::Color| {
            let seg_offset = (path_aux.len() / wire::PathSegment::WIRE_SIZE) as u64;
            let segs = [
                wire::PathSegment {
                    p0: wire::Point { x: x0, y: y0 },
                    p1: wire::Point { x: x1, y: y0 },
                    kind: 0,
                    ..Default::default()
                },
                wire::PathSegment {
                    p0: wire::Point { x: x1, y: y0 },
                    p1: wire::Point { x: x1, y: y1 },
                    kind: 0,
                    ..Default::default()
                },
                wire::PathSegment {
                    p0: wire::Point { x: x1, y: y1 },
                    p1: wire::Point { x: x0, y: y1 },
                    kind: 0,
                    ..Default::default()
                },
                wire::PathSegment {
                    p0: wire::Point { x: x0, y: y1 },
                    p1: wire::Point { x: x0, y: y0 },
                    kind: 0,
                    ..Default::default()
                },
            ];
            for s in &segs {
                path_aux.extend_from_slice(&to_bytes(s));
            }
            let pf = wire::PathFill {
                segment_offset: seg_offset,
                segment_count: 4,
                boolean_node_offset: 0,
                boolean_node_count: 0,
                min_x: x0,
                min_y: y0,
                max_x: x1,
                max_y: y1,
                color,
                transform,
                fill_rule: 0,
                sample_grid: 4,
            };
            path_payload.extend_from_slice(&to_bytes(&pf));
        };

    // 1. Early small red path on page 0 at (8..24, 8..24).
    push_rect_path(
        8.0,
        8.0,
        24.0,
        24.0,
        identity_affine(),
        wire::Color {
            r: 1.0,
            g: 0.0,
            b: 0.0,
            a: 1.0,
        },
    );

    // 2. Five large distinct tiles (~3000 x 1000 each -> 5 rows > 4096 height) to force a
    // mid-frame PathAtlas overflow past 4096x4096, positioned off to the right of (8..24, 8..24).
    for i in 0..5u32 {
        let w = 2800.0 + (i as f32) * 10.0;
        let h = 1000.0 + (i as f32) * 10.0;
        let t = wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 40.0,
            m32: 40.0,
        };
        push_rect_path(
            0.0,
            0.0,
            w,
            h,
            t,
            wire::Color {
                r: 0.0,
                g: 1.0,
                b: 0.0,
                a: 1.0,
            },
        );
    }

    // 3. Final post-overflow blue path on page 1 at (8..24, 40..56).
    push_rect_path(
        8.0,
        40.0,
        24.0,
        56.0,
        identity_affine(),
        wire::Color {
            r: 0.0,
            g: 0.0,
            b: 1.0,
            a: 1.0,
        },
    );

    let pres = b.push_resource(SCENE_RESOURCE_PATH_BATCH, 0, 200, &path_payload, &path_aux);
    b.push_cmd(SCENE_COMMAND_DRAW_PATH, 0, pres, SCENE_NO_INDEX, &[]);
    let stream = b.finish();

    let (target, view) = gpu.make_target(128, 128);
    engine
        .render_scene_borrowed(&make_frame(128, 128), &stream, &view, Some(&target))
        .unwrap();

    let px = gpu.read_pixels(&target);
    assert_eq!(
        pixel(&px, 128, 16, 16),
        [255, 0, 0, 255],
        "page-0 red path emitted before PathAtlas overflow must stay intact"
    );
    assert_eq!(
        pixel(&px, 128, 16, 48),
        [0, 0, 255, 255],
        "page-1 blue path emitted after PathAtlas overflow must render intact"
    );
    assert_eq!(
        pixel(&px, 128, 16, 32),
        [0, 0, 0, 0],
        "gap between page-0 and page-1 paths must stay transparent (no bleed)"
    );
}

#[test]
#[ignore = "requires an actual GPU device"]
fn per_band_preculled_and_render_scene_bands_match_whole_frame_pixels() {
    use progpu::native_scene::{
        NativeBandSceneRecorder, NativeSceneBuilder, engine::NativeSceneBand,
    };

    let gpu = GpuFixture::new();
    let mut engine =
        NativeEngine::new(&gpu.device, &gpu.queue, wgpu::TextureFormat::Rgba8Unorm, 0).unwrap();

    let (w, h) = (128u32, 128u32);
    let draw_rects = |b: &mut NativeSceneBuilder, filter: Option<(u32, u32)>| {
        for idx in 0..96usize {
            let x = ((idx % 16) as f32) * 8.0;
            let y = ((idx / 16) as f32) * 20.0 + 1.0;
            let rh = if idx % 5 == 0 { 22.0 } else { 11.0 };
            if let Some((y0, y1)) = filter
                && (y + rh <= y0 as f32 || y >= y1 as f32)
            {
                continue;
            }
            let prim = wire::AnalyticPrimitive {
                kind: PRIMITIVE_RECTANGLE,
                x,
                y,
                width: 7.0,
                height: rh,
                color: wire::Color {
                    r: (idx % 7) as f32 / 6.0,
                    g: (idx % 5) as f32 / 4.0,
                    b: (idx % 3) as f32 / 2.0,
                    a: 1.0,
                },
                transform: identity_affine(),
                ..Default::default()
            };
            b.draw_analytic(
                &[prim],
                &[],
                wire::ImageRect {
                    x,
                    y,
                    width: 7.0,
                    height: rh,
                },
                SCENE_NO_INDEX,
            )
            .unwrap();
        }
    };

    let mut full_builder = NativeSceneBuilder::new(700, 1).unwrap();
    draw_rects(&mut full_builder, None);
    let full_stream = full_builder.build().unwrap().0;

    let (ref_tex, ref_view) = gpu.make_target(w, h);
    // Fail-closed: band_preculled without damage_rect must return an error.
    let mut bad_frame = make_frame(w, h);
    bad_frame.band_preculled = true;
    assert!(
        engine
            .render_scene_borrowed(&bad_frame, &full_stream, &ref_view, Some(&ref_tex))
            .is_err(),
        "band_preculled without damage_rect must fail closed"
    );

    // Whole-frame reference.
    engine
        .render_scene_borrowed(&make_frame(w, h), &full_stream, &ref_view, Some(&ref_tex))
        .unwrap();
    let expected = gpu.read_pixels(&ref_tex);

    // Record 4 pre-culled bands via NativeBandSceneRecorder (32px min height so 128 splits into 4).
    let mut recorder = NativeBandSceneRecorder::new(710);
    let recorded = recorder
        .record_in_bands(h, 4, 1, None, 16, 32, |_idx, y0, y1, b| {
            draw_rects(b, Some((y0, y1)));
            Ok(())
        })
        .unwrap();
    assert_eq!(recorded.len(), 4);
    for band in recorded {
        assert!(
            band.stream.len() < full_stream.len(),
            "band stream ({} B) should be smaller than whole-frame stream ({} B)",
            band.stream.len(),
            full_stream.len()
        );
    }

    // Test A: render each band individually with band_preculled = true.
    let (ind_tex, ind_view) = gpu.make_target(w, h);
    for (i, band) in recorded.iter().enumerate() {
        let frame = NativeEngineFrame {
            width: w,
            height: h,
            dpi_scale: 1.0,
            preserve_target: i > 0,
            damage_rect: Some([0, band.y0, w, band.y1 - band.y0]),
            band_preculled: true,
            ..Default::default()
        };
        engine
            .render_scene_borrowed(&frame, &band.stream, &ind_view, Some(&ind_tex))
            .unwrap();
    }
    let actual_ind = gpu.read_pixels(&ind_tex);
    assert_eq!(
        actual_ind, expected,
        "individual pre-culled bands must match whole-frame pixels bit-for-bit"
    );

    // Test B: render all bands in one call via render_scene_bands_borrowed.
    let (batch_tex, batch_view) = gpu.make_target(w, h);
    let band_refs: Vec<NativeSceneBand<'_>> = recorded
        .iter()
        .map(|b| NativeSceneBand {
            y0: b.y0,
            y1: b.y1,
            stream: &b.stream,
        })
        .collect();
    engine
        .render_scene_bands_borrowed(&make_frame(w, h), &band_refs, &batch_view, Some(&batch_tex))
        .unwrap();
    let actual_batch = gpu.read_pixels(&batch_tex);
    assert_eq!(
        actual_batch, expected,
        "render_scene_bands_borrowed must match whole-frame pixels bit-for-bit"
    );
}

#[test]
fn ordinary_stage_requests_have_valid_bind_group_layouts() {
    use progpu::native_scene::engine::{EnginePipelineLayoutKind, SharedPipelineCache};
    use std::collections::HashSet;

    let requests = SharedPipelineCache::enumerate_ordinary_stage_requests();
    assert!(!requests.is_empty());
    let mut seen_ids = HashSet::new();
    for req in &requests {
        assert!(!req.wgsl_source.is_empty());
        assert!(!req.entry_point.is_empty());
        let groups = req.layout_kind.bind_group_entries();
        assert!(
            !groups.is_empty(),
            "layout {:?} must declare bind groups",
            req.layout_kind
        );
        seen_ids.insert(req.layout_kind.id());
    }
    assert!(seen_ids.contains(&EnginePipelineLayoutKind::VectorSolidBoxFamily.id()));
    assert!(seen_ids.contains(&EnginePipelineLayoutKind::GlyphCompute.id()));
}

#[test]
#[ignore = "requires an actual GPU device"]
fn gradient_box_uses_lean_shader_and_matches_vector_monolith() {
    use progpu::native_scene::{
        NativeSceneBuilder,
        engine::{ShaderStageKind, SharedPipelineCache, StageShaderModuleFactory},
    };
    use std::sync::{Arc, Mutex};

    let gpu = GpuFixture::new();
    let observed: Arc<Mutex<Vec<(String, ShaderStageKind, String)>>> =
        Arc::new(Mutex::new(Vec::new()));
    let observed_clone = Arc::clone(&observed);
    let factory: StageShaderModuleFactory = Arc::new(move |device, req| {
        observed_clone.lock().unwrap().push((
            req.label.to_string(),
            req.stage,
            req.entry_point.to_string(),
        ));
        Some(device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some(req.label),
            source: wgpu::ShaderSource::Wgsl(req.wgsl_source.into()),
        }))
    });

    let shared = SharedPipelineCache::new(&gpu.device);
    shared.set_stage_shader_module_factory(Some(factory));
    let mut engine = NativeEngine::new_shared(
        &gpu.device,
        &gpu.queue,
        wgpu::TextureFormat::Rgba8Unorm,
        0,
        shared,
    )
    .unwrap();

    // Test linear and radial gradients across rect and rounded rect.
    let mut builder = NativeSceneBuilder::new(901, 1).unwrap();
    let stops = [
        wire::GradientStop {
            color: wire::Color {
                r: 1.0,
                g: 0.1,
                b: 0.2,
                a: 1.0,
            },
            offset: 0.0,
            ..Default::default()
        },
        wire::GradientStop {
            color: wire::Color {
                r: 0.1,
                g: 0.3,
                b: 0.95,
                a: 1.0,
            },
            offset: 1.0,
            ..Default::default()
        },
    ];
    let linear_brush = wire::Brush {
        kind: wire::constants::SCENE_BRUSH_LINEAR_GRADIENT,
        opacity: 1.0,
        start_point: wire::Point { x: 0.0, y: 0.0 },
        end_point: wire::Point { x: 64.0, y: 0.0 },
        stop_count: 2,
        spread_method: 0,
        color_interpolation_mode: 0,
        stop_offset: 0,
        coordinate_transform0: [1.0, 0.0, 0.0, 0.0],
        coordinate_transform1: [0.0, 1.0, 0.0, 0.0],
        ..Default::default()
    };
    let radial_brush = wire::Brush {
        kind: wire::constants::SCENE_BRUSH_RADIAL_GRADIENT,
        opacity: 0.9,
        start_point: wire::Point { x: 96.0, y: 32.0 },
        center: wire::Point { x: 96.0, y: 32.0 },
        radius: 30.0,
        radius_y: 30.0,
        stop_count: 2,
        spread_method: 0,
        color_interpolation_mode: 1,
        stop_offset: 0,
        coordinate_transform0: [1.0, 0.0, 0.0, 0.0],
        coordinate_transform1: [0.0, 1.0, 0.0, 0.0],
        ..Default::default()
    };
    let b0 = builder.add_brush(linear_brush, &stops).unwrap();
    let b1 = builder.add_brush(radial_brush, &stops).unwrap();
    let prim_linear = wire::AnalyticPrimitive {
        kind: wire::constants::PRIMITIVE_RECTANGLE,
        x: 0.0,
        y: 0.0,
        width: 64.0,
        height: 64.0,
        transform: identity_affine(),
        ..Default::default()
    };
    let prim_radial = wire::AnalyticPrimitive {
        kind: wire::constants::PRIMITIVE_ROUNDED_RECTANGLE,
        x: 64.0,
        y: 0.0,
        width: 64.0,
        height: 64.0,
        corner_radius: 10.0,
        transform: identity_affine(),
        ..Default::default()
    };
    builder
        .draw_analytic(
            &[prim_linear, prim_radial],
            &[b0, b1],
            wire::ImageRect {
                x: 0.0,
                y: 0.0,
                width: 128.0,
                height: 64.0,
            },
            SCENE_NO_INDEX,
        )
        .unwrap();
    let stream = builder.build().unwrap().0;

    let (tex, view) = gpu.make_target(128, 64);
    engine
        .render_scene_borrowed(&make_frame(128, 64), &stream, &view, Some(&tex))
        .unwrap();
    let px = gpu.read_pixels(&tex);
    let left = pixel(&px, 128, 4, 32);
    let mid = pixel(&px, 128, 32, 32);
    let right = pixel(&px, 128, 60, 32);
    assert!(
        left[0] > 200 && left[2] < 80,
        "expected red left, got {left:?}"
    );
    assert!(
        mid[0] > 100 && mid[2] > 100,
        "expected blended center, got {mid:?}"
    );
    assert!(
        right[2] > 200 && right[0] < 80,
        "expected blue right, got {right:?}"
    );
    let rad_center = pixel(&px, 128, 96, 32);
    assert!(
        rad_center[0] > 180 && rad_center[2] < 90,
        "expected radial center red, got {rad_center:?}"
    );

    let seen = observed.lock().unwrap();
    assert!(
        seen.iter().any(|(lbl, st, ep)| {
            lbl.contains("NativeVectorGradientBox")
                && *st == ShaderStageKind::Fragment
                && ep == "fs_gradient_box_unmasked"
        }),
        "expected NativeVectorGradientBox fragment request, saw {seen:?}"
    );
    assert!(
        !seen.iter().any(|(lbl, _, _)| lbl == "ProGPU Vector.wgsl"),
        "lean gradient box must NOT compile monolithic Vector.wgsl, saw {seen:?}"
    );
}

#[test]
#[ignore = "requires an actual GPU device"]
fn native_engine_solid_path_and_masked_gradient_box_avoid_vector_wgsl() {
    use progpu::native_scene::builder::NativeSceneSaveOptions;
    use progpu::native_scene::{
        NativeSceneBuilder,
        engine::{ShaderStageKind, SharedPipelineCache, StageShaderModuleFactory},
    };
    use std::sync::{Arc, Mutex};

    let gpu = GpuFixture::new();
    let shared = SharedPipelineCache::new(&gpu.device);
    let observed: Arc<Mutex<Vec<(String, ShaderStageKind, String)>>> =
        Arc::new(Mutex::new(Vec::new()));
    let obs_clone = Arc::clone(&observed);
    let factory: StageShaderModuleFactory = Arc::new(move |device, req| {
        obs_clone.lock().unwrap().push((
            req.label.to_string(),
            req.stage,
            req.entry_point.to_string(),
        ));
        Some(device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some(req.label),
            source: wgpu::ShaderSource::Wgsl(req.wgsl_source.into()),
        }))
    });
    shared.set_stage_shader_module_factory(Some(factory));
    let mut engine = NativeEngine::new_shared(
        &gpu.device,
        &gpu.queue,
        wgpu::TextureFormat::Rgba8Unorm,
        0,
        shared,
    )
    .unwrap();

    let mut builder = NativeSceneBuilder::new(902, 1).unwrap();
    // 1. Unmasked solid non-monotone C-shape path -> NativeVectorSolidPath unmasked
    let pts = [
        wire::Point { x: 8.0, y: 8.0 },
        wire::Point { x: 48.0, y: 8.0 },
        wire::Point { x: 48.0, y: 20.0 },
        wire::Point { x: 22.0, y: 20.0 },
        wire::Point { x: 22.0, y: 44.0 },
        wire::Point { x: 48.0, y: 44.0 },
        wire::Point { x: 48.0, y: 56.0 },
        wire::Point { x: 8.0, y: 56.0 },
    ];
    let mut segs = Vec::new();
    for i in 0..pts.len() {
        segs.push(wire::PathSegment {
            p0: pts[i],
            p1: pts[(i + 1) % pts.len()],
            kind: 0,
            ..Default::default()
        });
    }
    let pf = wire::PathFill {
        segment_offset: 0,
        segment_count: segs.len() as u64,
        min_x: 8.0,
        min_y: 8.0,
        max_x: 48.0,
        max_y: 56.0,
        fill_rule: 0,
        sample_grid: 8,
        color: wire::Color {
            r: 0.0,
            g: 1.0,
            b: 0.0,
            a: 1.0,
        },
        transform: identity_affine(),
        ..Default::default()
    };
    builder
        .draw_paths(
            &[pf],
            &segs,
            &[],
            wire::ImageRect {
                x: 8.0,
                y: 8.0,
                width: 40.0,
                height: 48.0,
            },
            SCENE_NO_INDEX,
            &[],
        )
        .unwrap();

    // 2. Masked solid path + masked gradient box inside rounded clip
    let mask_idx = builder
        .add_rounded_rectangle_mask(wire::LayerMask {
            kind: SCENE_LAYER_MASK_ROUNDED_RECTANGLE,
            flags: 0,
            opacity: 1.0,
            bounds: wire::ImageRect {
                x: 64.0,
                y: 8.0,
                width: 56.0,
                height: 48.0,
            },
            corner_radii_x: [8.0; 4],
            corner_radii_y: [8.0; 4],
            transform: identity_affine(),
            ..Default::default()
        })
        .unwrap();
    let state_idx = builder
        .add_state(wire::State {
            flags: SCENE_STATE_MASK,
            transform: identity_affine(),
            opacity: 1.0,
            mask_resource_index: mask_idx,
            ..Default::default()
        })
        .unwrap();
    builder
        .save(state_idx, NativeSceneSaveOptions::default())
        .unwrap();

    let stops = [
        wire::GradientStop {
            color: wire::Color {
                r: 1.0,
                g: 0.0,
                b: 0.0,
                a: 1.0,
            },
            offset: 0.0,
            ..Default::default()
        },
        wire::GradientStop {
            color: wire::Color {
                r: 0.0,
                g: 0.0,
                b: 1.0,
                a: 1.0,
            },
            offset: 1.0,
            ..Default::default()
        },
    ];
    let linear_brush = wire::Brush {
        kind: wire::constants::SCENE_BRUSH_LINEAR_GRADIENT,
        opacity: 1.0,
        start_point: wire::Point { x: 64.0, y: 8.0 },
        end_point: wire::Point { x: 120.0, y: 8.0 },
        stop_count: 2,
        spread_method: 0,
        coordinate_transform0: [1.0, 0.0, 0.0, 0.0],
        coordinate_transform1: [0.0, 1.0, 0.0, 0.0],
        ..Default::default()
    };
    let b_grad = builder.add_brush(linear_brush, &stops).unwrap();
    builder
        .draw_analytic(
            &[wire::AnalyticPrimitive {
                kind: wire::constants::PRIMITIVE_RECTANGLE,
                x: 60.0,
                y: 4.0,
                width: 64.0,
                height: 56.0,
                transform: identity_affine(),
                ..Default::default()
            }],
            &[b_grad],
            wire::ImageRect {
                x: 60.0,
                y: 4.0,
                width: 64.0,
                height: 56.0,
            },
            SCENE_NO_INDEX,
        )
        .unwrap();

    let pf2 = wire::PathFill {
        segment_offset: 0,
        segment_count: segs.len() as u64,
        min_x: 8.0,
        min_y: 8.0,
        max_x: 48.0,
        max_y: 56.0,
        fill_rule: 0,
        sample_grid: 8,
        color: wire::Color {
            r: 1.0,
            g: 1.0,
            b: 0.0,
            a: 1.0,
        },
        transform: wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 64.0,
            m32: 0.0,
        },
        ..Default::default()
    };
    builder
        .draw_paths(
            &[pf2],
            &segs,
            &[],
            wire::ImageRect {
                x: 72.0,
                y: 8.0,
                width: 40.0,
                height: 48.0,
            },
            SCENE_NO_INDEX,
            &[],
        )
        .unwrap();
    builder.restore().unwrap();

    let stream = builder.build().unwrap().0;
    let (tex, view) = gpu.make_target(128, 64);
    engine
        .render_scene_borrowed(&make_frame(128, 64), &stream, &view, Some(&tex))
        .unwrap();
    let px = gpu.read_pixels(&tex);
    // Unmasked green C-shape interior (16, 14) = green; cutout (36, 32) = transparent.
    let inside_l = pixel(&px, 128, 16, 14);
    let cutout_l = pixel(&px, 128, 36, 32);
    assert!(
        inside_l[1] > 200 && inside_l[0] < 40,
        "expected green path, got {inside_l:?}"
    );
    assert!(
        cutout_l[3] < 20,
        "expected cutout transparent, got {cutout_l:?}"
    );
    // Masked yellow path inside clip (80, 14) = yellow; outside rounded clip (61, 5) = transparent.
    let inside_masked_path = pixel(&px, 128, 80, 14);
    let outside_clip = pixel(&px, 128, 61, 5);
    assert!(
        inside_masked_path[0] > 200 && inside_masked_path[1] > 200 && inside_masked_path[2] < 40,
        "expected yellow masked path, got {inside_masked_path:?}"
    );
    assert!(
        outside_clip[3] < 20,
        "expected clipped outside transparent, got {outside_clip:?}"
    );
    // Masked gradient right side inside clip (112, 40) = bluish.
    let grad_right = pixel(&px, 128, 112, 40);
    assert!(
        grad_right[2] > 180 && grad_right[0] < 80,
        "expected blue gradient right, got {grad_right:?}"
    );

    let seen = observed.lock().unwrap();
    assert!(
        seen.iter()
            .any(|(lbl, st, ep)| lbl.contains("NativeVectorSolidPath")
                && *st == ShaderStageKind::Fragment
                && ep == "fs_solid_path_unmasked"),
        "expected fs_solid_path_unmasked, saw {seen:?}"
    );
    assert!(
        seen.iter()
            .any(|(lbl, st, ep)| lbl.contains("NativeVectorSolidPath")
                && *st == ShaderStageKind::Fragment
                && ep == "fs_solid_path_masked"),
        "expected fs_solid_path_masked, saw {seen:?}"
    );
    assert!(
        seen.iter()
            .any(|(lbl, st, ep)| lbl.contains("NativeVectorGradientBox")
                && *st == ShaderStageKind::Fragment
                && ep == "fs_gradient_box_masked"),
        "expected fs_gradient_box_masked, saw {seen:?}"
    );
    assert!(
        !seen.iter().any(|(lbl, _, _)| lbl == "ProGPU Vector.wgsl"),
        "solid paths and masked gradient boxes must NOT compile monolithic Vector.wgsl, saw {seen:?}"
    );
    assert!(
        !seen
            .iter()
            .any(|(lbl, _, _)| lbl.contains("NativeSolidBox")),
        "lazy SolidBox pipelines must not compile when span has zero solid boxes, saw {seen:?}"
    );
}

#[test]
#[ignore = "requires an actual GPU device"]
fn native_layer_effects_routes_through_stage_shader_factory_and_parallel_prewarm_works() {
    use progpu::native_scene::engine::{
        EnginePipelineLayoutKind, LayerColorMatrixParams, LayerEffectTarget, NativeLayerEffects,
        ShaderStageKind, SharedPipelineCache,
    };
    use std::sync::{Arc, Mutex};

    type StageRecord = (String, ShaderStageKind, String, EnginePipelineLayoutKind);
    let gpu = GpuFixture::new();
    let shared = SharedPipelineCache::new(&gpu.device);
    let observed: Arc<Mutex<Vec<StageRecord>>> = Arc::new(Mutex::new(Vec::new()));
    let obs_clone = Arc::clone(&observed);
    shared.set_stage_shader_module_factory(Some(Arc::new(move |_device, req| {
        obs_clone.lock().unwrap().push((
            req.label.to_string(),
            req.stage,
            req.entry_point.to_string(),
            req.layout_kind,
        ));
        None
    })));

    let mut fx = NativeLayerEffects::new_shared(&gpu.device, &gpu.queue, Arc::clone(&shared));
    let (_in_tex, in_view) = gpu.make_target(16, 16);
    let (_out_tex, out_view) = gpu.make_target(16, 16);
    fx.color_matrix(
        &LayerEffectTarget {
            width: 16,
            height: 16,
            first_view: Some(&in_view),
            second_view: None,
            output_view: &out_view,
        },
        &LayerColorMatrixParams {
            premultiplied_input: true,
            rows: [
                [1.0, 0.0, 0.0, 0.0],
                [0.0, 1.0, 0.0, 0.0],
                [0.0, 0.0, 1.0, 0.0],
                [0.0, 0.0, 0.0, 1.0],
                [0.0, 0.0, 0.0, 0.0],
            ],
        },
    )
    .unwrap();
    {
        let seen = observed.lock().unwrap();
        assert!(
            seen.iter().any(
                |(lbl, st, ep, lk)| lbl.contains("NativeLayerEffectColorMatrix")
                    && *st == ShaderStageKind::Vertex
                    && ep == "vs_layer_effect"
                    && *lk == EnginePipelineLayoutKind::LayerEffect
            ),
            "expected LayerEffect vertex stage request, saw {seen:?}"
        );
        assert!(
            seen.iter().any(
                |(lbl, st, ep, lk)| lbl.contains("NativeLayerEffectColorMatrix")
                    && *st == ShaderStageKind::Fragment
                    && ep == "fs_color_matrix"
                    && *lk == EnginePipelineLayoutKind::LayerEffect
            ),
            "expected LayerEffect fragment stage request, saw {seen:?}"
        );
    }

    assert!(shared.start_prewarm_with_workers(wgpu::TextureFormat::Rgba8Unorm, 3));
    shared.wait_prewarm();
    let status = shared.prewarm_status();
    assert!(!status.running);
    assert!(status.queued >= 30);
    assert_eq!(status.made + status.skipped, status.queued);
}
