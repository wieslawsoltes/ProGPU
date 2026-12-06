//! Six actual direct native entry points, presented by the ordinary host.
//! Authored inputs are a sample, not a source-font or pixel qualification fixture.
use progpu::{
    font::ManagedFont,
    image::{GpuImage, ImageAlpha, ImageDraw, ImageSampling},
    native_scene::{
        direct::{
            image::{NativeDirectImagePrefix, NativeDirectImageSource},
            *,
        },
        engine_gpu::NativeRenderAttachment,
        engine_resources::NativeImageTexture,
        execution::NativeTargetFormat,
        wire::{self, constants::*},
    },
    scene::Scene,
};
use std::{error::Error, sync::Arc};
type Result<T> = std::result::Result<T, Box<dyn Error>>;
const PANEL: [f32; 2] = [296.0, 260.0];
const NAMES: [&str; 6] = [
    "solid / group opacity",
    "analytic / rounded mask",
    "geometry / shadow",
    "paths / retained atlas",
    "glyphs / owned outlines",
    "image / screen blend",
];
const ACCENTS: [[f32; 4]; 6] = [
    [0.15, 0.8, 1.0, 1.0],
    [0.6, 0.9, 0.4, 1.0],
    [1.0, 0.62, 0.2, 1.0],
    [0.7, 0.48, 1.0, 1.0],
    [1.0, 0.4, 0.55, 1.0],
    [0.2, 0.85, 0.7, 1.0],
];
#[derive(Clone, Copy, Debug, Default)]
pub struct FamilyMetrics {
    pub draws: u32,
    pub submissions: u64,
    pub vertex_upload_bytes: u64,
    pub index_upload_bytes: u64,
    pub texture_upload_bytes: u64,
    pub uniform_upload_bytes: u64,
    pub brush_upload_bytes: u64,
    pub resource_upload_bytes: u64,
    pub texture_bytes: u64,
    pub texture_allocations: u64,
    pub render_passes: u32,
    pub path_compute_passes: u64,
    pub rasters: u32,
    pub content_cache_hit: bool,
    pub compiled_cache_hit: bool,
}
#[derive(Clone, Copy, Debug, Default)]
pub struct GalleryMetrics {
    pub families: [FamilyMetrics; 6],
}
impl GalleryMetrics {
    pub fn total(&self) -> FamilyMetrics {
        let mut total = FamilyMetrics::default();
        for m in self.families {
            total.draws += m.draws;
            total.submissions += m.submissions;
            total.vertex_upload_bytes += m.vertex_upload_bytes;
            total.index_upload_bytes += m.index_upload_bytes;
            total.texture_upload_bytes += m.texture_upload_bytes;
            total.uniform_upload_bytes += m.uniform_upload_bytes;
            total.brush_upload_bytes += m.brush_upload_bytes;
            total.resource_upload_bytes += m.resource_upload_bytes;
            total.texture_bytes += m.texture_bytes;
            total.texture_allocations += m.texture_allocations;
            total.render_passes += m.render_passes;
            total.path_compute_passes += m.path_compute_passes;
            total.rasters += m.rasters;
        }
        total
    }
    pub fn cache_hits(&self) -> usize {
        self.families
            .iter()
            .filter(|m| m.content_cache_hit || m.compiled_cache_hit)
            .count()
    }
}
enum Source {
    Vector(NativeDirectVectorSource),
    Path(Arc<NativeDirectPathInput>),
    Glyph(Arc<NativeDirectGlyphInput>),
    Image(Arc<NativeDirectImageSource<NativeImageTexture>>),
}
struct Cell {
    renderer: NativeDirectRenderer,
    source: Source,
    state: NativeGpuDirectDrawState,
    target: NativeRenderAttachment,
    frame: NativeDirectFrame,
    submissions: u64,
}
pub struct NativeDirectGallery {
    cells: Vec<Cell>,
    presentation: Scene,
    font: Option<ManagedFont>,
    metrics: GalleryMetrics,
    cold: Option<GalleryMetrics>,
    panel_size: [u32; 2],
}
impl NativeDirectGallery {
    pub fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        size: [u32; 2],
        dpi: f32,
        font: Option<ManagedFont>,
    ) -> Result<Self> {
        if size.contains(&0) || !dpi.is_finite() || dpi <= 0.0 {
            return Err(progpu::Error::InvalidInput.into());
        }
        let physical = PANEL.map(|n| (f64::from(n) * f64::from(dpi)).ceil());
        if physical
            .into_iter()
            .any(|n| n < 1.0 || n > f64::from(device.limits().max_texture_dimension_2d))
        {
            return Err(progpu::Error::Capacity.into());
        }
        let panel_size = physical.map(|n| n as u32);
        let mut cells = Vec::with_capacity(6);
        let mut presentation = Scene::default();
        let scale = (size[0] as f32 / dpi / 960.0).min(size[1] as f32 / dpi / 640.0);
        let origin = [
            (size[0] as f32 / dpi - 960.0 * scale) * 0.5,
            (size[1] as f32 / dpi - 640.0 * scale) * 0.5,
        ];
        for (index, label) in NAMES.into_iter().enumerate() {
            let texture = device.create_texture(&wgpu::TextureDescriptor {
                label: Some(label),
                size: wgpu::Extent3d {
                    width: panel_size[0],
                    height: panel_size[1],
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
            let target = NativeRenderAttachment::from_texture(device, &texture, None)?;
            let image = GpuImage::from_texture(device, &texture, ImageAlpha::Premultiplied)?;
            let mut draw = ImageDraw::new(
                image,
                [
                    origin[0] + (24.0 + (index % 3) as f32 * 308.0) * scale,
                    origin[1] + (36.0 + (index / 3) as f32 * 296.0) * scale,
                    PANEL[0] * scale,
                    PANEL[1] * scale,
                ],
            );
            draw.sampling = ImageSampling::Linear;
            presentation.draw_image(draw)?;
            let frame = NativeDirectFrame {
                size: panel_size,
                dpi_scale: dpi,
                clear_color: color([0.045, 0.06, 0.095, 1.0]),
            };
            let (source, state) = source(index, frame, font.as_ref())?;
            cells.push(Cell {
                renderer: NativeDirectRenderer::new(
                    device,
                    queue,
                    NativeTargetFormat::Rgba8Unorm,
                    0,
                )?,
                source,
                state,
                target,
                frame,
                submissions: 0,
            });
        }
        Ok(Self {
            cells,
            presentation,
            font,
            metrics: Default::default(),
            cold: None,
            panel_size,
        })
    }
    pub fn presentation(&self) -> &Scene {
        &self.presentation
    }
    pub fn panel_size(&self) -> [u32; 2] {
        self.panel_size
    }
    pub fn has_font(&self) -> bool {
        self.font.is_some()
    }
    pub fn metrics(&self) -> GalleryMetrics {
        self.metrics
    }
    pub fn cold_metrics(&self) -> Option<GalleryMetrics> {
        self.cold
    }
    pub fn family_names() -> [&'static str; 6] {
        NAMES
    }
    pub async fn render(&mut self) -> Result<()> {
        let mut metrics = GalleryMetrics::default();
        for (index, cell) in self.cells.iter_mut().enumerate() {
            let mut extra = FamilyMetrics::default();
            let common = match &cell.source {
                Source::Vector(v) => {
                    cell.renderer
                        .render_vector(v.clone(), cell.frame, &cell.state, cell.target.clone())
                        .await?
                }
                Source::Path(v) => {
                    let m = cell
                        .renderer
                        .render_paths(v.clone(), &cell.state, cell.target.clone())
                        .await?;
                    extra.path_compute_passes = m.compute_passes;
                    extra.rasters = m.rasterized_path_count;
                    extra.resource_upload_bytes = m.path_upload_bytes;
                    extra.compiled_cache_hit = m.compiled_payload_hit;
                    m.rendering
                }
                Source::Glyph(v) => {
                    let m = cell
                        .renderer
                        .render_glyphs(v.clone(), &cell.state, cell.target.clone())
                        .await?;
                    extra.rasters = m.rasterized_glyph_count;
                    extra.resource_upload_bytes = m.outline_upload_bytes;
                    extra.compiled_cache_hit = m.compiled_payload_hit || m.raster_payload_hit;
                    m.rendering
                }
                Source::Image(v) => {
                    cell.renderer
                        .render_image(v.clone(), cell.frame, &cell.state, cell.target.clone())
                        .await?
                        .rendering
                }
            };
            let f = common.frame;
            extra.draws = f.draw_call_count;
            extra.submissions = f.submission_count.wrapping_sub(cell.submissions);
            cell.submissions = f.submission_count;
            extra.vertex_upload_bytes = f.vertex_upload_bytes;
            extra.index_upload_bytes = f.index_upload_bytes;
            extra.texture_upload_bytes = f.texture_upload_bytes;
            extra.uniform_upload_bytes = f.uniform_upload_bytes;
            extra.brush_upload_bytes = f.brush_upload_bytes;
            extra.texture_bytes = common.texture_bytes;
            extra.texture_allocations = common.texture_allocations;
            extra.render_passes = common.render_passes;
            extra.content_cache_hit = common.content_cache_hit;
            metrics.families[index] = extra;
        }
        self.metrics = metrics;
        self.cold.get_or_insert(metrics);
        Ok(())
    }
}
fn color(c: [f32; 4]) -> wire::Color {
    wire::Color {
        r: c[0],
        g: c[1],
        b: c[2],
        a: c[3],
    }
}
fn point(x: f32, y: f32) -> wire::Point {
    wire::Point { x, y }
}
fn rect(x: f32, y: f32, width: f32, height: f32) -> wire::ImageRect {
    wire::ImageRect {
        x,
        y,
        width,
        height,
    }
}
fn identity() -> wire::Affine2d {
    wire::Affine2d {
        m11: 1.0,
        m22: 1.0,
        ..Default::default()
    }
}
fn line(a: [f32; 2], b: [f32; 2]) -> wire::PathSegment {
    wire::PathSegment {
        p0: point(a[0], a[1]),
        p1: point(b[0], b[1]),
        kind: PATH_SEGMENT_LINE,
        ..Default::default()
    }
}
fn source(
    index: usize,
    frame: NativeDirectFrame,
    font: Option<&ManagedFont>,
) -> Result<(Source, NativeGpuDirectDrawState)> {
    let mut state = NativeGpuDirectDrawState::default();
    let accent = ACCENTS[index];
    let source = match index {
        0 => {
            state.group_revision = 1;
            state.group_opacity = 0.82;
            let values = (0..7)
                .map(|i| NativeDirectRect {
                    x: 22.0 + i as f32 * 27.0,
                    y: 26.0 + i as f32 * 20.0,
                    width: 102.0,
                    height: 65.0,
                    color: color([accent[0], 0.35 + i as f32 * 0.07, accent[2], 0.75]),
                })
                .collect::<Vec<_>>();
            Source::Vector(NativeDirectVectorSource::Solid(values.into()))
        }
        1 => {
            state.group_revision = 2;
            #[cfg_attr(
                target_arch = "wasm32",
                expect(
                    clippy::arc_with_non_send_sync,
                    reason = "the direct group uses its public retained mask resource across frames"
                )
            )]
            let mask = Arc::new(NativeDirectMask {
                prefix: NativeDirectMaskPrefix::Legacy,
                kind: GROUP_MASK_ROUNDED_RECTANGLE,
                flags: 0,
                reserved: 0,
                texture: None,
                width: 0,
                height: 0,
                sampling: 0,
                texture_format: 0,
                revision: 0,
                reserved2: 0,
                destination_rect: Default::default(),
                bounds: rect(22.0, 22.0, 252.0, 216.0),
                transform: identity(),
                corner_radii_x: [50.0, 18.0, 50.0, 18.0],
                corner_radii_y: [50.0, 18.0, 50.0, 18.0],
                opacity: 0.9,
                reserved3: 0,
                clip_chain: None,
            });
            state.group_mask = Some(mask);
            let values = (0..9)
                .map(|i| wire::AnalyticPrimitive {
                    kind: (i % 3) as u32,
                    x: 10.0 + (i % 3) as f32 * 93.0,
                    y: 18.0 + (i / 3) as f32 * 81.0,
                    width: 96.0,
                    height: 76.0,
                    corner_radius: 17.0,
                    stroke_thickness: if i % 2 == 0 { 0.0 } else { 5.0 },
                    color: color(accent),
                    transform: identity(),
                    ..Default::default()
                })
                .collect::<Vec<_>>();
            Source::Vector(NativeDirectVectorSource::Analytic(values.into()))
        }
        2 => {
            state.group_revision = 3;
            state.group_effect = Some(wire::GroupEffect {
                struct_size: wire::GroupEffect::WIRE_SIZE as u32,
                kind: GROUP_EFFECT_DROP_SHADOW,
                revision: 1,
                sigma_x: 2.0,
                sigma_y: 2.0,
                offset_x: 5.0,
                offset_y: 7.0,
                color_r: 0.01,
                color_g: 0.01,
                color_b: 0.02,
                color_a: 0.8,
                ..Default::default()
            });
            let geometry = NativeDirectGeometry {
                primitives: Arc::from([
                    wire::GeometryPrimitive {
                        kind: GEOMETRY_TRIANGLE,
                        p0: point(38.0, 28.0),
                        p1: point(120.0, 40.0),
                        p2: point(65.0, 114.0),
                        color: color(accent),
                        transform: identity(),
                        ..Default::default()
                    },
                    wire::GeometryPrimitive {
                        kind: GEOMETRY_CUBIC_BEZIER,
                        p0: point(130.0, 105.0),
                        p1: point(145.0, -5.0),
                        p2: point(250.0, 160.0),
                        p3: point(268.0, 32.0),
                        color: color([0.9, 0.4, 0.5, 1.0]),
                        transform: identity(),
                        stroke_thickness: 8.0,
                        ..Default::default()
                    },
                ]),
                points: Arc::from([
                    point(28.0, 210.0),
                    point(78.0, 142.0),
                    point(132.0, 208.0),
                    point(191.0, 136.0),
                    point(268.0, 212.0),
                ]),
                polylines: Arc::from([NativeDirectPolyline {
                    point_offset: 0,
                    point_count: 5,
                    color: color(accent),
                    transform: identity(),
                    stroke_thickness: 7.0,
                    miter_limit: 4.0,
                    flags: (STROKE_JOIN_ROUND << POLYLINE_JOIN_SHIFT)
                        | (STROKE_CAP_ROUND << POLYLINE_START_CAP_SHIFT)
                        | (STROKE_CAP_ROUND << POLYLINE_END_CAP_SHIFT),
                    dash_style: 1,
                }]),
                doubles: Arc::from([2.0, 1.1]),
                dash_styles: Arc::from([NativeDirectDashStyle {
                    interval_offset: 0,
                    interval_count: 2,
                    offset: 0.0,
                    cap: STROKE_CAP_ROUND,
                    reserved: 0,
                }]),
                flags: GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD | GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH,
                content_revision: 1,
                ..Default::default()
            };
            Source::Vector(NativeDirectVectorSource::Geometry(Arc::new(geometry)))
        }
        3 => Source::Path(Arc::new(path_input(frame))),
        4 => Source::Glyph(Arc::new(glyph_input(frame, font)?)),
        _ => {
            state.group_revision = 6;
            state.group_opacity = 0.9;
            state.group_blend_mode = BLEND_SCREEN;
            let mut pixels = Vec::with_capacity(64 * 64 * 4);
            for y in 0..64 {
                for x in 0..64 {
                    let bright = ((x / 8 + y / 8) & 1) == 0;
                    pixels.extend_from_slice(&[
                        if bright { 35 } else { 220 },
                        (70 + y * 2) as u8,
                        (70 + x * 2) as u8,
                        255,
                    ]);
                }
            }
            #[cfg_attr(
                target_arch = "wasm32",
                expect(
                    clippy::arc_with_non_send_sync,
                    reason = "the direct image panel reuses the same public source generation across frames"
                )
            )]
            let image = Arc::new(NativeDirectImageSource {
                prefix: NativeDirectImagePrefix::FullSampler,
                pixels: Some(pixels.into()),
                image_size: [64, 64],
                row_bytes: 256,
                sampling: IMAGE_SAMPLING_LINEAR,
                image_revision: 1,
                content_revision: 1,
                source_rect: rect(0.0, 0.0, 64.0, 64.0),
                destination_rect: rect(34.0, 30.0, 228.0, 200.0),
                transform: identity(),
                opacity: 1.0,
                reserved: 0,
                external_source: None,
                source_flags: 0,
                reserved2: 0,
                mask: Default::default(),
                cubic_b: 0.0,
                cubic_c: 0.5,
                max_anisotropy: 1,
                reserved3: 0,
            });
            Source::Image(image)
        }
    };
    Ok((source, state))
}
fn path_input(frame: NativeDirectFrame) -> NativeDirectPathInput {
    let segments = Arc::from([
        wire::PathSegment {
            p0: point(0.0, 40.0),
            p1: point(25.0, -25.0),
            p2: point(72.0, -25.0),
            p3: point(96.0, 40.0),
            kind: PATH_SEGMENT_CUBIC,
            ..Default::default()
        },
        line([96.0, 40.0], [48.0, 105.0]),
        line([48.0, 105.0], [0.0, 40.0]),
    ]);
    let paths = (0..3)
        .map(|i| wire::PathFill {
            segment_offset: 0,
            segment_count: 3,
            min_x: 0.0,
            min_y: -25.0,
            max_x: 96.0,
            max_y: 105.0,
            color: color([0.55 + i as f32 * 0.12, 0.35, 0.95, 0.82]),
            transform: wire::Affine2d {
                m11: 1.0,
                m22: 1.0,
                m31: 16.0 + i as f32 * 84.0,
                m32: 68.0 + (i % 2) as f32 * 46.0,
                ..Default::default()
            },
            sample_grid: 4,
            fill_rule: FILL_RULE_NON_ZERO,
            ..Default::default()
        })
        .collect::<Vec<_>>();
    NativeDirectPathInput {
        frame,
        paths: paths.into(),
        segments,
        boolean_nodes: Arc::from([]),
        flags: GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD | GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH,
        content_revision: 1,
        prefix: NativeDirectPathPrefix::BooleanPrograms,
    }
}
fn glyph_input(
    frame: NativeDirectFrame,
    font: Option<&ManagedFont>,
) -> Result<NativeDirectGlyphInput> {
    let mut segments = Vec::new();
    let mut outlines = Vec::new();
    let mut glyphs = Vec::new();
    if let Some(font) = font {
        let em = 44.0;
        let scale = em / f32::from(font.metadata().units_per_em);
        for (row, text) in ["Rust", "WebGPU"].into_iter().enumerate() {
            let mut x = 24.0;
            for ch in text.chars() {
                let glyph = font.glyph_index(ch as u32)?;
                if let Some(source) = font.glyph_outline(glyph)?
                    && let Some(b) = source.bounds().filter(|b| b[2] > b[0] && b[3] > b[1])
                {
                    let start = segments.len();
                    for figure in source.figures() {
                        let mut last = figure.start;
                        for segment in &figure.segments {
                            let p = segment.points.map(|p| point(p[0], p[1]));
                            segments.push(wire::PathSegment {
                                p0: p[0],
                                p1: p[1],
                                p2: p[2],
                                p3: p[3],
                                kind: segment.kind,
                                ..Default::default()
                            });
                            last = segment.points[segment.kind as usize + 1];
                        }
                        if last != figure.start {
                            segments.push(line(last, figure.start));
                        }
                    }
                    if segments.len() != start {
                        let index = outlines.len() as u32;
                        outlines.push(wire::GlyphOutline {
                            segment_offset: start as u64,
                            segment_count: (segments.len() - start) as u64,
                            min_x: b[0],
                            min_y: b[1],
                            max_x: b[2],
                            max_y: b[3],
                            raster_scale: scale * frame.dpi_scale,
                            subpixel_x: 0.0,
                        });
                        glyphs.push(positioned(
                            index,
                            x,
                            94.0 + row as f32 * 86.0,
                            frame.dpi_scale,
                            ACCENTS[4],
                        ));
                    }
                }
                x += font.advance_width(glyph, em)?;
            }
        }
    } else {
        // Authored raw outline/positions only; no glyph IDs, font or shaping run.
        segments.extend([
            line([0.0, 0.0], [22.0, 64.0]),
            line([22.0, 64.0], [44.0, 0.0]),
            line([44.0, 0.0], [0.0, 0.0]),
            line([16.0, 18.0], [28.0, 18.0]),
            line([28.0, 18.0], [22.0, 38.0]),
            line([22.0, 38.0], [16.0, 18.0]),
        ]);
        outlines.push(wire::GlyphOutline {
            segment_offset: 0,
            segment_count: 6,
            min_x: 0.0,
            min_y: 0.0,
            max_x: 44.0,
            max_y: 64.0,
            raster_scale: frame.dpi_scale,
            subpixel_x: 0.0,
        });
        for row in 0..2 {
            for column in 0..4 {
                glyphs.push(positioned(
                    0,
                    30.0 + column as f32 * 61.0,
                    100.0 + row as f32 * 114.0,
                    frame.dpi_scale,
                    [
                        0.95,
                        0.3 + column as f32 * 0.13,
                        0.5 + row as f32 * 0.2,
                        1.0,
                    ],
                ));
            }
        }
    }
    Ok(NativeDirectGlyphInput {
        frame,
        outlines: outlines.into(),
        segments: segments.into(),
        glyphs: glyphs.into(),
        flags: GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD | GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH,
        content_revision: 1,
        prefix: NativeDirectGlyphPrefix::DrawState,
    })
}
fn positioned(index: u32, x: f32, y: f32, dpi: f32, c: [f32; 4]) -> wire::PositionedGlyph {
    wire::PositionedGlyph {
        outline_index: index,
        position: point(x, y),
        basis_x: point(1.0, 0.0),
        basis_y: point(0.0, 1.0),
        color: color(c),
        atlas_to_logical_scale: 1.0 / dpi,
        ..Default::default()
    }
}
