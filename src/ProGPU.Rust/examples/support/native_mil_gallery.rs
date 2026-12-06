//! Shared original-MIL scene for the winit and browser WebGPU galleries.
use progpu::{
    font::ManagedFont,
    hit_query::HitResult,
    image::{GpuImage, ImageAlpha, ImageDraw, ImageSampling},
    native_scene::{
        engine_gpu::{
            NativeHitQueryResult, NativeRenderAttachment, NativeSceneRenderMetrics,
            NativeSceneRenderer, NativeSceneRendererOptions,
        },
        engine_resources::NativeExternalImages,
        execution::{NativeSceneFrame, NativeTargetFormat},
        mil::{
            HIT_TEST_INDEX, MilBitmapMetadata, MilChannel, MilCommand, MilSceneBuild,
            MilSceneBuildRequest, MilSceneMetrics,
        },
        wire::{self, constants::*},
    },
    scene::Scene,
};
use std::error::Error;

type Result<T> = std::result::Result<T, Box<dyn Error>>;
type Rect = [f64; 4];
type Point = [f64; 2];
type Rgba = [f32; 4];

const LOGICAL_SIZE: [f64; 2] = [960.0, 640.0];
const BITMAP_SIZE: [u32; 2] = [48, 32];
const SCENE_ID: u64 = 0x5255_5354_4d49_4c01;
const RESOURCE_SCOPE: u64 = 0x4d49_4c47_414c_0001;

/// Authored pick in the filled vector contour, in original logical coordinates.
pub const PICK_POINT: [f32; 2] = [214.0, 303.0];
pub const PATH_OWNER: i32 = PATH_VISUAL as i32;

pub struct NativeMilGallery {
    source: MilSceneBuild,
    renderer: NativeSceneRenderer,
    attachment: NativeRenderAttachment,
    external: NativeExternalImages,
    frame: NativeSceneFrame,
    presentation: Scene,
    metrics: NativeSceneRenderMetrics,
    cold_metrics: Option<NativeSceneRenderMetrics>,
}

impl NativeMilGallery {
    pub fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        size: [u32; 2],
        dpi: f32,
    ) -> Result<Self> {
        Self::new_with_font(device, queue, size, dpi, None)
    }

    pub fn new_with_font(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        size: [u32; 2],
        dpi: f32,
        font: Option<&ManagedFont>,
    ) -> Result<Self> {
        if size.contains(&0) || !dpi.is_finite() || dpi <= 0.0 {
            return Err(progpu::Error::InvalidInput.into());
        }
        let physical = LOGICAL_SIZE.map(|value| (value * f64::from(dpi)).ceil());
        let limit = f64::from(device.limits().max_texture_dimension_2d);
        if physical
            .into_iter()
            .any(|extent| extent < 1.0 || extent > limit)
        {
            return Err(progpu::Error::Capacity.into());
        }
        let target_size = physical.map(|value| value as u32);
        let source = build_mil_scene(target_size, dpi, font)?;
        let format = NativeTargetFormat::Rgba8Unorm;
        let texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("Native MIL gallery attachment"),
            size: wgpu::Extent3d {
                width: target_size[0],
                height: target_size[1],
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: format.texture_format(),
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT
                | wgpu::TextureUsages::TEXTURE_BINDING
                | wgpu::TextureUsages::COPY_SRC
                | wgpu::TextureUsages::COPY_DST,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let attachment = NativeRenderAttachment::from_texture(device, &texture, None)?;
        let image = GpuImage::from_texture(device, &texture, ImageAlpha::Premultiplied)?;
        let viewport = size.map(|value| value as f32 / dpi);
        let logical = LOGICAL_SIZE.map(|value| value as f32);
        let scale = (viewport[0] / logical[0]).min(viewport[1] / logical[1]);
        let [width, height] = logical.map(|value| value * scale);
        let mut draw = ImageDraw::new(
            image,
            [
                (viewport[0] - width) * 0.5,
                (viewport[1] - height) * 0.5,
                width,
                height,
            ],
        );
        draw.sampling = ImageSampling::Linear;
        let mut presentation = Scene::default();
        presentation.draw_image(draw)?;
        let external = source.bind_external_images(device, &[])?;
        Ok(Self {
            source,
            renderer: NativeSceneRenderer::new(
                device,
                queue,
                format,
                NativeSceneRendererOptions::default(),
            )?,
            attachment,
            external,
            frame: NativeSceneFrame::new(target_size, dpi),
            presentation,
            metrics: Default::default(),
            cold_metrics: None,
        })
    }

    pub fn presentation(&self) -> &Scene {
        &self.presentation
    }

    pub fn target_size(&self) -> [u32; 2] {
        self.attachment.size()
    }

    pub fn metrics(&self) -> NativeSceneRenderMetrics {
        self.metrics
    }

    pub fn cold_metrics(&self) -> Option<NativeSceneRenderMetrics> {
        self.cold_metrics
    }

    pub fn scene_metrics(&self) -> MilSceneMetrics {
        self.source.metrics
    }

    pub async fn render(&mut self) -> Result<()> {
        self.metrics = self
            .source
            .render(
                &mut self.renderer,
                self.frame,
                RESOURCE_SCOPE,
                self.attachment.clone(),
                self.external.clone(),
            )
            .await?;
        self.cold_metrics.get_or_insert(self.metrics);
        Ok(())
    }

    pub async fn begin_hit_test(&mut self, xy: [f32; 2], capacity: u32) -> Result<u64> {
        if capacity > HIT_TEST_MAX_RESULT_COUNT {
            return Err(progpu::Error::InvalidInput.into());
        }
        let [x, y] = xy;
        let point = wire::Point { x, y };
        Ok(self
            .renderer
            .begin_hit_test(wire::HitTestQuery {
                point,
                region_max: point,
                flags: capacity,
                ..Default::default()
            })
            .await?)
    }

    #[cfg(target_arch = "wasm32")]
    pub fn poll_hit_test(
        &mut self,
        token: u64,
        results: &mut [HitResult],
    ) -> Result<Option<NativeHitQueryResult>> {
        Ok(self.renderer.poll_hit_test(token, results)?)
    }

    #[cfg(not(target_arch = "wasm32"))]
    pub fn wait_hit_test(
        &mut self,
        token: u64,
        results: &mut [HitResult],
    ) -> Result<NativeHitQueryResult> {
        Ok(self.renderer.wait_hit_test(token, results)?)
    }
}

// Source resource type IDs are the original WPF MIL channel IDs.
const TYPE_DROP_SHADOW: u32 = 37;
const TYPE_VISUAL: u32 = 39;
const TYPE_RENDER_DATA: u32 = 43;
const TYPE_GENERIC_TARGET: u32 = 47;
const TYPE_RECTANGLE_GEOMETRY: u32 = 69;
const TYPE_PATH: u32 = 73;
const TYPE_SOLID_BRUSH: u32 = 75;
const TYPE_LINEAR_GRADIENT: u32 = 77;
const TYPE_IMAGE_BRUSH: u32 = 80;
const TYPE_DASH: u32 = 84;
const TYPE_PEN: u32 = 85;
const TYPE_GEOMETRY_DRAWING: u32 = 87;
const TYPE_BITMAP_CACHE: u32 = 94;
const TYPE_BITMAP: u32 = 95;

const TARGET: u32 = 1;
const ROOT: u32 = 10;
const PATH_VISUAL: u32 = 11;
const IMAGE_VISUAL: u32 = 12;
const EFFECT_VISUAL: u32 = 13;
const BOARD_DATA: u32 = 20;
const PATH_DATA: u32 = 21;
const IMAGE_DATA: u32 = 22;
const EFFECT_DATA: u32 = 23;
const PANEL: u32 = 40;
const DIVIDER: u32 = 41;
const INK: u32 = 42;
const MINT: u32 = 43;
const VIOLET: u32 = 44;
const GOLD: u32 = 45;
const WATER: u32 = 46;
const HEAT: u32 = 47;
const IMAGE_BRUSH: u32 = 48;
const BITMAP: u32 = 60;
const SHORE: u32 = 61;
const SHORE_DRAWING: u32 = 62;
const SHADOW: u32 = 63;
const CACHE: u32 = 64;
const DASH: u32 = 65;
const OUTLINE_PEN: u32 = 66;
const DASH_PEN: u32 = 67;
const GUIDE_PEN: u32 = 68;
const EFFECT_CLIP: u32 = 69;
const GLYPH_BASE: u32 = 90;

fn build_mil_scene(size: [u32; 2], dpi: f32, font: Option<&ManagedFont>) -> Result<MilSceneBuild> {
    use MilCommand::*;
    let mut packets = Batch::default();
    packets.create(TARGET, TYPE_GENERIC_TARGET);
    packets.fixed(GenericTargetCreate, |packet| {
        packet.word(4, TARGET);
        packet.word(24, size[0]);
        packet.word(28, size[1]);
    });
    packets.fixed(TargetSetClearColor, |packet| {
        packet.word(4, TARGET);
        packet.floats(8, [0.026, 0.039, 0.068, 1.0]);
    });
    for visual in [ROOT, PATH_VISUAL, IMAGE_VISUAL, EFFECT_VISUAL] {
        packets.create(visual, TYPE_VISUAL);
        packets.fixed(VisualCreate, |packet| packet.word(4, visual));
    }
    packets.reference(TargetSetRoot, TARGET, ROOT);
    packets.visual_offset(PATH_VISUAL, [56.0, 149.0]);
    packets.visual_offset(EFFECT_VISUAL, [521.0, 447.0]);
    for (index, child) in [PATH_VISUAL, IMAGE_VISUAL, EFFECT_VISUAL]
        .into_iter()
        .enumerate()
    {
        packets.fixed(VisualInsertChildAt, |packet| {
            packet.word(4, ROOT);
            packet.word(8, child);
            packet.word(12, index as u32);
        });
    }

    for (handle, color) in [
        (PANEL, [0.049, 0.076, 0.128, 1.0]),
        (DIVIDER, [0.13, 0.195, 0.27, 1.0]),
        (INK, [0.82, 0.91, 1.0, 1.0]),
        (MINT, [0.17, 0.88, 0.71, 1.0]),
        (VIOLET, [0.35, 0.25, 0.83, 1.0]),
        (GOLD, [0.98, 0.54, 0.2, 1.0]),
    ] {
        packets.solid(handle, color);
    }
    packets.gradient(
        WATER,
        [0.05, 0.02],
        [0.95, 0.93],
        &[
            (0.0, [0.018, 0.66, 0.53, 1.0]),
            (0.54, [0.043, 0.31, 0.66, 1.0]),
            (1.0, [0.19, 0.12, 0.49, 1.0]),
        ],
    );
    packets.gradient(
        HEAT,
        [0.0, 0.2],
        [1.0, 0.8],
        &[
            (0.0, [0.77, 0.21, 0.31, 1.0]),
            (0.55, [0.92, 0.39, 0.22, 1.0]),
            (1.0, [0.98, 0.68, 0.31, 1.0]),
        ],
    );
    packets.create(BITMAP, TYPE_BITMAP);
    packets.fixed(BitmapSource, |packet| packet.word(4, BITMAP));
    packets.create(IMAGE_BRUSH, TYPE_IMAGE_BRUSH);
    packets.fixed(ImageBrush, |packet| {
        packet.word(4, IMAGE_BRUSH);
        packet.double(8, 1.0);
        packet.doubles(16, [749.0, 188.0, 48.0, 38.0]);
        packet.doubles(48, [0.0, 0.0, 1.0, 1.0]);
        packet.word(112, 1); // Relative source viewbox.
        packet.word(124, 1); // Fill the viewport.
        packet.word(128, 4); // Repeat the source tile.
        packet.word(144, BITMAP);
    });

    packets.create(DASH, TYPE_DASH);
    let mut dashes = Vec::new();
    for interval in [3.0_f64, 2.0] {
        dashes.extend_from_slice(&interval.to_le_bytes());
    }
    packets.packet(DashStyle, &dashes, |packet| {
        packet.word(4, DASH);
        packet.double(8, 0.25);
        packet.word(20, dashes.len() as u32);
    });
    packets.pen(OUTLINE_PEN, MINT, 2.8, 0);
    packets.pen(DASH_PEN, GOLD, 2.5, DASH);
    packets.pen(GUIDE_PEN, DIVIDER, 1.0, 0);

    packets.create(SHORE, TYPE_PATH);
    let geometry = shore_geometry();
    packets.packet(PathGeometry, &geometry, |packet| {
        packet.word(4, SHORE);
        packet.word(12, 0); // Alternate fill with the actual inner figure.
        packet.word(16, geometry.len() as u32);
    });
    packets.create(SHORE_DRAWING, TYPE_GEOMETRY_DRAWING);
    packets.fixed(GeometryDrawing, |packet| {
        packet.word(4, SHORE_DRAWING);
        packet.word(8, WATER);
        packet.word(12, OUTLINE_PEN);
        packet.word(16, SHORE);
    });

    packets.create(SHADOW, TYPE_DROP_SHADOW);
    packets.fixed(DropShadowEffect, |packet| {
        packet.word(4, SHADOW);
        packet.double(8, 17.0);
        packet.floats(16, [0.87, 0.18, 0.47, 1.0]);
        packet.double(32, 315.0);
        packet.double(40, 0.8);
        packet.double(48, 15.0);
    });
    packets.create(CACHE, TYPE_BITMAP_CACHE);
    packets.fixed(BitmapCache, |packet| {
        packet.word(4, CACHE);
        packet.double(8, 1.0);
        packet.word(20, 1);
    });
    packets.reference(VisualSetEffect, EFFECT_VISUAL, SHADOW);
    packets.reference(VisualSetCacheMode, EFFECT_VISUAL, CACHE);
    packets.create(EFFECT_CLIP, TYPE_RECTANGLE_GEOMETRY);
    packets.fixed(RectangleGeometry, |packet| {
        packet.word(4, EFFECT_CLIP);
        packet.doubles(24, [-11.0, 10.0, 378.0, 131.0]);
    });
    packets.reference(VisualSetClip, EFFECT_VISUAL, EFFECT_CLIP);

    let mut board = Batch::default();
    board.rounded([32.0, 124.0, 430.0, 484.0], 24.0, PANEL);
    board.rounded([484.0, 124.0, 444.0, 230.0], 24.0, PANEL);
    board.rounded([484.0, 378.0, 444.0, 230.0], 24.0, PANEL);
    board.ellipse([56.0, 61.0], [22.0, 22.0], VIOLET);
    board.rounded([44.0, 56.0, 24.0, 10.0], 5.0, MINT);
    board.rectangle([32.0, 100.0, 896.0, 1.0], DIVIDER);
    board.rectangle([56.0, 184.0, 382.0, 1.0], DIVIDER);
    board.rectangle([508.0, 168.0, 396.0, 1.0], DIVIDER);
    board.rectangle([508.0, 421.0, 396.0, 1.0], DIVIDER);
    if let Some(font) = font {
        for (index, (text, origin, em, brush)) in [
            ("ProGPU / MIL", [94.0, 68.0], 33.0, INK),
            ("RETAINED PATH", [56.0, 163.0], 16.0, MINT),
            ("COPIED IMAGE AND TILE", [508.0, 154.0], 16.0, MINT),
            ("BITMAP CACHE AND SHADOW", [508.0, 407.0], 16.0, MINT),
        ]
        .into_iter()
        .enumerate()
        {
            let handle = GLYPH_BASE + index as u32;
            packets.glyph_run(handle, font, text, origin, em)?;
            board.fixed(DrawGlyphRun, |packet| {
                packet.word(4, brush);
                packet.word(8, handle);
            });
        }
    } else {
        for (x, y, width, brush) in [
            (94.0, 57.0, 150.0, INK),
            (56.0, 153.0, 83.0, MINT),
            (508.0, 145.0, 104.0, MINT),
            (508.0, 398.0, 126.0, MINT),
        ] {
            board.rounded([x, y, width, 7.0], 3.5, brush);
        }
    }
    packets.render_data(ROOT, BOARD_DATA, board);

    let mut paths = Batch::default();
    for y in [84.0, 160.0, 236.0, 312.0, 388.0] {
        paths.line([0.0, y], [382.0, y], GUIDE_PEN);
    }
    paths.fixed(DrawDrawing, |packet| packet.word(4, SHORE_DRAWING));
    paths.line([34.0, 405.0], [319.0, 364.0], DASH_PEN);
    paths.ellipse([34.0, 405.0], [7.0, 7.0], GOLD);
    paths.ellipse([319.0, 364.0], [7.0, 7.0], GOLD);
    paths.ellipse([342.0, 121.0], [26.0, 26.0], VIOLET);
    paths.ellipse([348.0, 115.0], [7.0, 7.0], INK);
    packets.render_data(PATH_VISUAL, PATH_DATA, paths);

    let mut images = Batch::default();
    images.fixed(DrawImage, |packet| {
        packet.doubles(4, [508.0, 188.0, 220.0, 134.0]);
        packet.word(36, BITMAP);
    });
    images.rectangle([749.0, 188.0, 155.0, 134.0], IMAGE_BRUSH);
    packets.render_data(IMAGE_VISUAL, IMAGE_DATA, images);

    let mut effects = Batch::default();
    effects.rounded([0.0, 28.0, 352.0, 83.0], 35.0, HEAT);
    effects.rounded([23.0, 48.0, 276.0, 26.0], 13.0, PANEL);
    effects.ellipse([248.0, 61.0], [13.0, 13.0], MINT);
    effects.ellipse([278.0, 61.0], [5.0, 5.0], INK);
    effects.ellipse([317.0, 70.0], [16.0, 16.0], GOLD);
    packets.render_data(EFFECT_VISUAL, EFFECT_DATA, effects);

    let mut channel = MilChannel::new();
    channel
        .apply(&packets.0)
        .map_err(|error| format!("MIL packet admission failed ({error})"))?;
    channel
        .set_visual_cache_bounds(EFFECT_VISUAL, [0.0, 28.0, 352.0, 83.0])
        .map_err(|error| format!("MIL visual bounds attachment failed ({error})"))?;
    channel
        .set_bitmap_source_rgba8(
            BITMAP,
            MilBitmapMetadata {
                size: BITMAP_SIZE,
                dpi: [96.0; 2],
                row_bytes: BITMAP_SIZE[0] * 4,
            },
            &bitmap_pixels(),
        )
        .map_err(|error| format!("MIL bitmap source attachment failed ({error})"))?;
    if let Some(font) = font {
        let face = font.source();
        for handle in GLYPH_BASE..GLYPH_BASE + 4 {
            channel
                .set_glyph_run_font_sfnt(handle, face.face_index(), 0, face.data())
                .map_err(|error| {
                    format!("MIL glyph source {handle} attachment failed ({error})")
                })?;
        }
    }
    Ok(channel
        .build_scene(MilSceneBuildRequest {
            flags: HIT_TEST_INDEX,
            target: TARGET,
            scene_id: SCENE_ID,
            generation: 1,
            dpi_scale: [f64::from(dpi); 2],
            request_serial: 1,
            ..Default::default()
        })
        .map_err(|error| format!("MIL scene compilation failed at DPI scale {dpi} ({error})"))?)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn authored_mil_scene_admits_browser_dpi_scales() {
        for dpi in [1.0, 2.0] {
            let size = LOGICAL_SIZE.map(|extent| (extent * f64::from(dpi)) as u32);
            let scene = build_mil_scene(size, dpi, None)
                .unwrap_or_else(|error| panic!("DPI scale {dpi} failed ({error})"));
            assert_eq!(scene.metrics.visual_count, 4);
            assert_eq!(scene.metrics.stream_bytes, scene.bytes().len() as u64);
        }
    }
}

fn bitmap_pixels() -> Vec<u8> {
    let [width, height] = BITMAP_SIZE;
    let mut pixels = Vec::with_capacity((width * height * 4) as usize);
    let palette = [
        [16, 29, 55, 255],
        [30, 82, 108, 255],
        [32, 166, 157, 255],
        [119, 213, 174, 255],
        [252, 175, 103, 255],
        [214, 87, 117, 255],
    ];
    for y in 0..height {
        for x in 0..width {
            let band = (x + 2 * y + x / 7) % 29;
            let index = match band {
                0..=4 => 0,
                5..=8 => 1,
                9..=16 => 2,
                17..=20 => 3,
                21..=25 => 4,
                _ => 5,
            };
            pixels.extend_from_slice(&palette[index]);
        }
    }
    pixels
}

#[derive(Default)]
struct Batch(Vec<u8>);

impl Batch {
    fn fixed(&mut self, kind: MilCommand, write: impl FnOnce(&mut Packet<'_>)) {
        self.packet(kind, &[], write);
    }

    fn packet(&mut self, kind: MilCommand, tail: &[u8], write: impl FnOnce(&mut Packet<'_>)) {
        let start = self.0.len();
        let size = 4 + kind.fixed_header_size() + tail.len();
        debug_assert_eq!(size % 4, 0);
        let length = u32::try_from(size).expect("sample MIL packet fits its length word");
        self.0.extend_from_slice(&length.to_le_bytes());
        self.0.resize(start + 4 + kind.fixed_header_size(), 0);
        let mut packet = Packet(&mut self.0[start + 4..]);
        packet.word(0, kind as u32);
        write(&mut packet);
        self.0.extend_from_slice(tail);
    }

    fn create(&mut self, handle: u32, kind: u32) {
        self.fixed(MilCommand::ChannelCreateResource, |packet| {
            packet.word(4, handle);
            packet.word(8, kind);
        });
    }

    fn reference(&mut self, kind: MilCommand, handle: u32, referenced: u32) {
        self.fixed(kind, |packet| {
            packet.word(4, handle);
            packet.word(8, referenced);
        });
    }

    fn visual_offset(&mut self, visual: u32, offset: Point) {
        self.fixed(MilCommand::VisualSetOffset, |packet| {
            packet.word(4, visual);
            packet.doubles(8, offset);
        });
    }

    fn solid(&mut self, handle: u32, color: Rgba) {
        self.create(handle, TYPE_SOLID_BRUSH);
        self.fixed(MilCommand::SolidColorBrush, |packet| {
            packet.word(4, handle);
            packet.double(8, 1.0);
            packet.floats(16, color);
        });
    }

    fn gradient(&mut self, handle: u32, start: Point, end: Point, stops: &[(f64, Rgba)]) {
        self.create(handle, TYPE_LINEAR_GRADIENT);
        let mut bytes = vec![0; stops.len() * 24];
        for (i, &(position, color)) in stops.iter().enumerate() {
            let mut stop = Packet(&mut bytes[i * 24..(i + 1) * 24]);
            stop.double(0, position);
            stop.floats(8, color);
        }
        self.packet(MilCommand::LinearGradientBrush, &bytes, |packet| {
            packet.word(4, handle);
            packet.double(8, 1.0);
            packet.doubles(16, start);
            packet.doubles(32, end);
            packet.word(64, 1); // Relative brush mapping.
            packet.word(72, bytes.len() as u32);
        });
    }

    fn pen(&mut self, handle: u32, brush: u32, width: f64, dash: u32) {
        self.create(handle, TYPE_PEN);
        self.fixed(MilCommand::Pen, |packet| {
            packet.word(4, handle);
            packet.double(8, width);
            packet.double(16, 4.0);
            packet.word(24, brush);
            for offset in [32, 36, 40] {
                packet.word(offset, STROKE_CAP_ROUND);
            }
            packet.word(44, STROKE_JOIN_ROUND);
            packet.word(48, dash);
        });
    }

    fn render_data(&mut self, visual: u32, handle: u32, draws: Batch) {
        self.create(handle, TYPE_RENDER_DATA);
        self.packet(MilCommand::RenderData, &draws.0, |packet| {
            packet.word(4, handle);
            packet.word(8, draws.0.len() as u32);
        });
        self.reference(MilCommand::VisualSetContent, visual, handle);
    }

    fn rectangle(&mut self, rect: Rect, brush: u32) {
        self.fixed(MilCommand::DrawRectangle, |packet| {
            packet.doubles(4, rect);
            packet.word(36, brush);
        });
    }

    fn rounded(&mut self, rect: Rect, radius: f64, brush: u32) {
        self.fixed(MilCommand::DrawRoundedRectangle, |packet| {
            packet.doubles(4, rect);
            packet.doubles(36, [radius; 2]);
            packet.word(52, brush);
        });
    }

    fn ellipse(&mut self, center: Point, radii: Point, brush: u32) {
        self.fixed(MilCommand::DrawEllipse, |packet| {
            packet.doubles(4, center);
            packet.doubles(20, radii);
            packet.word(36, brush);
        });
    }

    fn line(&mut self, start: Point, end: Point, pen: u32) {
        self.fixed(MilCommand::DrawLine, |packet| {
            packet.doubles(4, start);
            packet.doubles(20, end);
            packet.word(36, pen);
        });
    }

    fn glyph_run(
        &mut self,
        handle: u32,
        font: &ManagedFont,
        text: &str,
        origin: [f32; 2],
        em: f32,
    ) -> Result<()> {
        let count = text.chars().count();
        let mut glyphs = Vec::with_capacity(count);
        let mut advances = Vec::with_capacity(count);
        let mut cursor = 0.0_f32;
        let scale = em / f32::from(font.metadata().units_per_em);
        let mut edges = [
            f32::INFINITY,
            f32::INFINITY,
            f32::NEG_INFINITY,
            f32::NEG_INFINITY,
        ];
        for ch in text.chars() {
            let glyph = font.glyph_index(ch as u32)?;
            let advance = font.advance_width(glyph, em)?;
            glyphs.push(glyph);
            advances.push(advance);
            if let Some(outline) = font.glyph_outline(glyph)?
                && let Some([l, t, r, b]) = outline.bounds()
            {
                edges[0] = edges[0].min(origin[0] + cursor + l * scale);
                edges[1] = edges[1].min(origin[1] + t * scale);
                edges[2] = edges[2].max(origin[0] + cursor + r * scale);
                edges[3] = edges[3].max(origin[1] + b * scale);
            }
            cursor += advance;
        }
        let bounds = if edges.into_iter().all(f32::is_finite) {
            [edges[0], edges[1], edges[2] - edges[0], edges[3] - edges[1]].map(f64::from)
        } else {
            [0.0; 4]
        };
        let mut tail = Vec::with_capacity((count * 6 + 3) & !3);
        for glyph in glyphs {
            tail.extend_from_slice(&glyph.to_le_bytes());
        }
        for advance in advances {
            tail.extend_from_slice(&advance.to_le_bytes());
        }
        tail.resize((tail.len() + 3) & !3, 0);
        self.packet(MilCommand::GlyphRunCreate, &tail, |packet| {
            packet.word(4, handle);
            packet.floats(20, origin);
            packet.floats(28, [em]);
            packet.doubles(32, bounds);
            packet.half(64, count as u16);
        });
        Ok(())
    }
}

struct Packet<'a>(&'a mut [u8]);

impl Packet<'_> {
    fn half(&mut self, offset: usize, value: u16) {
        self.0[offset..offset + 2].copy_from_slice(&value.to_le_bytes());
    }

    fn word(&mut self, offset: usize, value: u32) {
        self.0[offset..offset + 4].copy_from_slice(&value.to_le_bytes());
    }

    fn double(&mut self, offset: usize, value: f64) {
        self.0[offset..offset + 8].copy_from_slice(&value.to_le_bytes());
    }

    fn doubles<const N: usize>(&mut self, offset: usize, values: [f64; N]) {
        for (index, value) in values.into_iter().enumerate() {
            self.double(offset + index * 8, value);
        }
    }

    fn floats<const N: usize>(&mut self, offset: usize, values: [f32; N]) {
        for (index, value) in values.into_iter().enumerate() {
            self.word(offset + index * 4, value.to_bits());
        }
    }
}

enum Edge {
    Cubic([Point; 3]),
    Arc {
        end: Point,
        radii: Point,
        rotation: f64,
    },
}

fn shore_geometry() -> Vec<u8> {
    let mut geometry = vec![0; 48];
    let shore = figure(
        0,
        [42.0, 252.0],
        &[
            Edge::Cubic([[19.0, 183.0], [89.0, 154.0], [135.0, 127.0]]),
            Edge::Cubic([[181.0, 97.0], [226.0, 77.0], [275.0, 117.0]]),
            Edge::Cubic([[287.0, 135.0], [309.0, 169.0], [327.0, 216.0]]),
            Edge::Cubic([[370.0, 317.0], [246.0, 328.0], [192.0, 294.0]]),
            Edge::Cubic([[148.0, 266.0], [81.0, 323.0], [42.0, 252.0]]),
        ],
    );
    // MIL source input admits filled arcs and closed cubic strokes. A stroked
    // partial arc is outside the original source hit-test contract.
    let lake = figure(
        shore.len() as u32,
        [123.0, 223.0],
        &[
            Edge::Arc {
                end: [235.0, 206.0],
                radii: [57.0, 26.0],
                rotation: -11.0,
            },
            Edge::Arc {
                end: [123.0, 223.0],
                radii: [57.0, 26.0],
                rotation: -11.0,
            },
        ],
    );
    geometry.extend_from_slice(&shore);
    geometry.extend_from_slice(&lake);
    let size = geometry.len() as u32;
    let mut header = Packet(&mut geometry[..48]);
    header.word(0, size);
    header.word(40, 2);
    geometry
}

fn figure(previous: u32, start: Point, edges: &[Edge]) -> Vec<u8> {
    const EDGE_BYTES: usize = 64;
    let size = 40 + edges.len() * EDGE_BYTES;
    let mut bytes = vec![0; size];
    let mut header = Packet(&mut bytes[..40]);
    header.word(0, previous);
    header.word(4, 0x0c); // Filled and closed.
    header.word(8, edges.len() as u32);
    header.word(12, size as u32);
    header.doubles(16, start);
    header.word(32, (size - EDGE_BYTES) as u32);
    for (index, edge) in edges.iter().enumerate() {
        let offset = 40 + index * EDGE_BYTES;
        let mut packet = Packet(&mut bytes[offset..offset + EDGE_BYTES]);
        packet.word(8, if index == 0 { 0 } else { EDGE_BYTES as u32 });
        match edge {
            Edge::Cubic(points) => {
                packet.word(0, 2);
                packet.word(4, 0x08); // Preserve the outgoing smooth join.
                for (i, point) in points.iter().copied().enumerate() {
                    packet.doubles(16 + i * 16, point);
                }
            }
            Edge::Arc {
                end,
                radii,
                rotation,
            } => {
                packet.word(0, 4);
                packet.word(4, 0x04); // Gap in the stroke, retained for fill.
                packet.doubles(16, *end);
                packet.doubles(32, *radii);
                packet.double(48, *rotation);
                packet.word(56, 1); // Clockwise sweep.
            }
        }
    }
    bytes
}
