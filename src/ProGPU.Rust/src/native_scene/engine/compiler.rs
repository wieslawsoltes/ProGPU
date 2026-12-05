//! Single-pass zero-allocation-after-warmup scene compiler with fast split pipelines,
//! inline analytic clip chains, monotone sparkline envelope thinning, 3x3 perspective layers,
//! and level-ordered cross-family span batching.

use super::{
    atlas::{AtlasTile, GlyphAtlas, GlyphAtlasKey, PathAtlas, ImageTextureCache, build_texture_bind_group},
    draw_bounds::{BoundsAccumulator, LevelGrid, PixelBounds, analytic_bounds},
    pipelines::{NativeFrameCounters, SharedPipelineCache, needs_advanced_blend},
    records::*,
    stream::BorrowedStream,
};
use crate::{
    Error,
    geometry::VectorVertex,
    native_scene::{
        NativeGlyphOutlineRegistry,
        wire::{self, constants::*},
    },
};
use bytemuck::Zeroable;
use std::collections::HashMap;

const AA_PADDING_PX: f32 = 1.5;

/// Physical pixel scissor rectangle.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(crate) struct ScissorRect {
    pub x: u32,
    pub y: u32,
    pub width: u32,
    pub height: u32,
}

impl ScissorRect {
    #[inline]
    pub fn intersect(self, other: Self) -> Option<Self> {
        let x0 = self.x.max(other.x);
        let y0 = self.y.max(other.y);
        let x1 = self.x.saturating_add(self.width).min(other.x.saturating_add(other.width));
        let y1 = self.y.saturating_add(self.height).min(other.y.saturating_add(other.height));
        if x1 > x0 && y1 > y0 {
            Some(Self {
                x: x0,
                y: y0,
                width: x1 - x0,
                height: y1 - y0,
            })
        } else {
            None
        }
    }
}

/// External image binding supplied by the host for one scene.
#[derive(Clone)]
pub struct NativeExternalImageView {
    /// Scene resource ID matching `wire::Resource::resource_id`.
    pub resource_id: u64,
    /// Texture view on the same `wgpu::Device`.
    pub view: wgpu::TextureView,
    /// Texture width in pixels.
    pub width: u32,
    /// Texture height in pixels.
    pub height: u32,
}

/// Draw family codes packed into `(level << 3) | family` for level-ordered sorting (PR #513).
#[repr(u8)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum DrawFamily {
    SolidBoxOpaque = 0,
    SolidBoxAlpha = 1,
    Stroke = 2,
    UprightGlyph = 3,
    ClipGlyph = 4,
    AnalyticGeneral = 5,
    Path = 6,
    Image = 7,
}

/// Single recorded draw within a flat span (before level sorting & merging).
#[derive(Clone)]
pub(crate) enum SpanDraw {
    SolidBox {
        first: u32,
        count: u32,
        opaque: bool,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
    },
    Stroke {
        first: u32,
        count: u32,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
    },
    UprightGlyph {
        first: u32,
        count: u32,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
    },
    ClipGlyph {
        first: u32,
        count: u32,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
    },
    AnalyticGeneral {
        first_index: u32,
        index_count: u32,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
    },
    Path {
        first_index: u32,
        index_count: u32,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
    },
    Image {
        first_index: u32,
        index_count: u32,
        bind_group: wgpu::BindGroup,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
        premultiplied: bool,
    },
}

/// High-level execution op emitted in painter order across layer boundaries.
pub(crate) enum CompiledOp {
    ClearTarget {
        color: [f32; 4],
    },
    /// Level-sorted, merged draw span targeting the currently active attachment.
    Span {
        draws_start: usize,
        draws_end: usize,
    },
    PushLayer {
        slot: usize,
        width: u32,
        height: u32,
        origin_x: f32,
        origin_y: f32,
        ignore_alpha: bool,
        init_from_background: bool,
    },
    PopLayer {
        slot: usize,
        origin_x: f32,
        origin_y: f32,
        width: u32,
        height: u32,
        blend_mode: u32,
        first_vertex: u32,
        vertex_count: u32,
        custom_triangles: bool,
        scissor: ScissorRect,
        blur_sigma: Option<(f32, f32)>,
        drop_shadow: Option<(f32, f32, f32, [f32; 4])>,
    },
}

/// Final merged draw call ready for GPU pass encoding.
#[derive(Clone)]
pub(crate) enum EncodedDraw {
    SolidBox {
        first: u32,
        count: u32,
        opaque: bool,
        scissor: ScissorRect,
    },
    Stroke {
        first: u32,
        count: u32,
        scissor: ScissorRect,
    },
    UprightGlyph {
        first: u32,
        count: u32,
        scissor: ScissorRect,
    },
    ClipGlyph {
        first: u32,
        count: u32,
        scissor: ScissorRect,
    },
    AnalyticGeneral {
        first_index: u32,
        index_count: u32,
        scissor: ScissorRect,
    },
    Path {
        first_index: u32,
        index_count: u32,
        scissor: ScissorRect,
    },
    Image {
        first_index: u32,
        index_count: u32,
        bind_group: wgpu::BindGroup,
        scissor: ScissorRect,
        premultiplied: bool,
    },
}

#[derive(Clone, Copy)]
struct StateEntry {
    transform: wire::Affine2d,
    opacity: f32,
    scissor: ScissorRect,
    inline_clips: [u32; 4],
    inline_clip_count: u8,
}

#[derive(Clone, Copy)]
struct ActiveLayer {
    slot: usize,
    layer: wire::Layer,
    origin_x: f32,
    origin_y: f32,
    width: u32,
    height: u32,
    saved_state_depth: usize,
    parent_scissor: ScissorRect,
    perspective_res: u32,
    composite_state_res: u32,
}

/// Reusable scratch storage kept inside `NativeEngine` across frames (zero per-frame reallocs).
pub(crate) struct CompilerScratch {
    // Compiled GPU arrays (source order)
    pub brush_bytes: Vec<u8>,
    pub stop_bytes: Vec<u8>,
    pub text_styles: Vec<GpuTextStyle>,
    pub text_style_transfers: Vec<u32>,
    pub inline_clips: Vec<GpuMaskSamplingUniforms>,
    pub solid_boxes: Vec<GpuSolidBoxInstance>,
    pub strokes: Vec<GpuStrokeInstance>,
    pub upright_glyphs: Vec<GpuUprightGlyphInstance>,
    pub clip_glyphs: Vec<GpuGlyphInstance>,
    pub vector_vertices: Vec<VectorVertex>,
    pub vector_indices: Vec<u32>,
    pub path_vertices: Vec<VectorVertex>,
    pub path_indices: Vec<u32>,
    pub image_vertices: Vec<VectorVertex>,
    pub image_indices: Vec<u32>,
    pub layer_vertices: Vec<VectorVertex>,

    // Gathered / level-batched GPU arrays (uploaded when reordering gathers disjoint runs)
    pub batched_solid_boxes: Vec<GpuSolidBoxInstance>,
    pub batched_strokes: Vec<GpuStrokeInstance>,
    pub batched_upright_glyphs: Vec<GpuUprightGlyphInstance>,
    pub batched_clip_glyphs: Vec<GpuGlyphInstance>,
    pub batched_vector_indices: Vec<u32>,
    pub batched_path_indices: Vec<u32>,

    // Span batching & sorting scratch
    pending_span: Vec<SpanDraw>,
    sorted_order: Vec<(u64, usize)>,
    level_grid: LevelGrid,
    pub encoded_draws: Vec<EncodedDraw>,
    pub ops: Vec<CompiledOp>,

    // Brush/style lookup caches
    brush_table_map: HashMap<(u32, u32, u32), u32>,
    unit_brush_remap: Vec<u32>,
    unit_brush_res: u32,
    style_table_map: HashMap<(u32, u32), u32>,
    inline_clip_dedup: HashMap<[u32; 24], u32>,
    inline_clip_chain_dedup: HashMap<([u32; 4], u8), u32>,

    // Stacks & scratch
    state_stack: Vec<StateEntry>,
    layer_stack: Vec<ActiveLayer>,
    stroke_envelope_pts: Vec<[f32; 2]>,
    pub max_layer_slots: usize,
    pub uses_destination_sampling: bool,
    pub has_inline_clips: bool,
    pub used_reordered_solid_boxes: bool,
    pub used_reordered_strokes: bool,
    pub used_reordered_upright_glyphs: bool,
    pub used_reordered_clip_glyphs: bool,
    pub used_reordered_vector_indices: bool,
    pub used_reordered_path_indices: bool,
}

impl Default for CompilerScratch {
    fn default() -> Self {
        Self {
            brush_bytes: Vec::with_capacity(64 * 256),
            stop_bytes: Vec::with_capacity(64 * 32),
            text_styles: Vec::with_capacity(128),
            text_style_transfers: Vec::with_capacity(128),
            inline_clips: Vec::with_capacity(64),
            solid_boxes: Vec::with_capacity(2048),
            strokes: Vec::with_capacity(1024),
            upright_glyphs: Vec::with_capacity(4096),
            clip_glyphs: Vec::with_capacity(512),
            vector_vertices: Vec::with_capacity(2048),
            vector_indices: Vec::with_capacity(3072),
            path_vertices: Vec::with_capacity(1024),
            path_indices: Vec::with_capacity(1536),
            image_vertices: Vec::with_capacity(256),
            image_indices: Vec::with_capacity(384),
            layer_vertices: Vec::with_capacity(128),
            batched_solid_boxes: Vec::new(),
            batched_strokes: Vec::new(),
            batched_upright_glyphs: Vec::new(),
            batched_clip_glyphs: Vec::new(),
            batched_vector_indices: Vec::new(),
            batched_path_indices: Vec::new(),
            pending_span: Vec::with_capacity(512),
            sorted_order: Vec::with_capacity(512),
            level_grid: LevelGrid::default(),
            encoded_draws: Vec::with_capacity(512),
            ops: Vec::with_capacity(64),
            brush_table_map: HashMap::with_capacity(256),
            unit_brush_remap: Vec::with_capacity(256),
            unit_brush_res: SCENE_NO_INDEX,
            style_table_map: HashMap::with_capacity(64),
            inline_clip_dedup: HashMap::with_capacity(64),
            inline_clip_chain_dedup: HashMap::with_capacity(32),
            state_stack: Vec::with_capacity(64),
            layer_stack: Vec::with_capacity(16),
            stroke_envelope_pts: Vec::with_capacity(256),
            max_layer_slots: 0,
            uses_destination_sampling: false,
            has_inline_clips: false,
            used_reordered_solid_boxes: false,
            used_reordered_strokes: false,
            used_reordered_upright_glyphs: false,
            used_reordered_clip_glyphs: false,
            used_reordered_vector_indices: false,
            used_reordered_path_indices: false,
        }
    }
}

impl CompilerScratch {
    pub fn reset(&mut self) {
        self.brush_bytes.clear();
        self.stop_bytes.clear();
        self.text_styles.clear();
        self.text_style_transfers.clear();
        self.inline_clips.clear();
        self.solid_boxes.clear();
        self.strokes.clear();
        self.upright_glyphs.clear();
        self.clip_glyphs.clear();
        self.vector_vertices.clear();
        self.vector_indices.clear();
        self.path_vertices.clear();
        self.path_indices.clear();
        self.image_vertices.clear();
        self.image_indices.clear();
        self.layer_vertices.clear();
        self.batched_solid_boxes.clear();
        self.batched_strokes.clear();
        self.batched_upright_glyphs.clear();
        self.batched_clip_glyphs.clear();
        self.batched_vector_indices.clear();
        self.batched_path_indices.clear();
        self.pending_span.clear();
        self.sorted_order.clear();
        self.encoded_draws.clear();
        self.ops.clear();
        self.brush_table_map.clear();
        self.unit_brush_remap.clear();
        self.unit_brush_res = SCENE_NO_INDEX;
        self.style_table_map.clear();
        self.inline_clip_dedup.clear();
        self.inline_clip_chain_dedup.clear();
        self.state_stack.clear();
        self.layer_stack.clear();
        self.max_layer_slots = 0;
        self.uses_destination_sampling = false;
        self.has_inline_clips = false;
        self.used_reordered_solid_boxes = false;
        self.used_reordered_strokes = false;
        self.used_reordered_upright_glyphs = false;
        self.used_reordered_clip_glyphs = false;
        self.used_reordered_vector_indices = false;
        self.used_reordered_path_indices = false;

        // Sentinel brush 0 & gradient stop 0 & text style 0 & dummy clip 0.
        let mut sentinel_brush = wire::Brush {
            kind: SCENE_BRUSH_SOLID,
            opacity: 1.0,
            ..Default::default()
        };
        sentinel_brush.coordinate_transform0[0] = 1.0;
        sentinel_brush.coordinate_transform1[1] = 1.0;
        let off = self.brush_bytes.len();
        self.brush_bytes.resize(off + wire::Brush::WIRE_SIZE, 0);
        let _ = sentinel_brush.write_into(&mut self.brush_bytes[off..]);
        let soff = self.stop_bytes.len();
        self.stop_bytes.resize(soff + wire::GradientStop::WIRE_SIZE, 0);
        let _ = wire::GradientStop::default().write_into(&mut self.stop_bytes[soff..]);
        self.text_styles.push(GpuTextStyle {
            color: [1.0, 1.0, 1.0, 1.0],
            text_rendering_mode: SCENE_TEXT_GRAYSCALE,
            pad0: 0,
            pad1: 0,
            pad2: 0,
        });
        self.text_style_transfers.push(0);
        self.inline_clips.push(GpuMaskSamplingUniforms::default());
    }

    pub fn trim(&mut self) {
        *self = Self::default();
    }

    #[allow(clippy::too_many_arguments)]
    pub fn compile(
        &mut self,
        stream: BorrowedStream<'_>,
        width: u32,
        height: u32,
        dpi_scale: f32,
        damage_rect: Option<ScissorRect>,
        frame_index: u64,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        glyph_atlas: &mut GlyphAtlas,
        path_atlas: &mut PathAtlas,
        image_cache: &mut ImageTextureCache,
        outline_registry: &NativeGlyphOutlineRegistry,
        external_images: &[NativeExternalImageView],
        counters: &mut NativeFrameCounters,
    ) -> Result<(), Error> {
        self.reset();
        let root_scissor = damage_rect
            .and_then(|d| {
                ScissorRect {
                    x: 0,
                    y: 0,
                    width,
                    height,
                }
                .intersect(d)
            })
            .unwrap_or(ScissorRect {
                x: 0,
                y: 0,
                width,
                height,
            });
        let identity = wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 0.0,
            m32: 0.0,
        };
        self.state_stack.push(StateEntry {
            transform: identity,
            opacity: 1.0,
            scissor: root_scissor,
            inline_clips: [0; 4],
            inline_clip_count: 0,
        });

        let cmd_count = stream.command_count();
        for cmd_idx in 0..cmd_count {
            let cmd = stream.command(cmd_idx).ok_or(Error::InvalidInput)?;
            match cmd.kind {
                SCENE_COMMAND_CLEAR_TARGET => {
                    self.flush_span(width, height);
                    if let Some(payload) = stream.command_payload(cmd)
                        && let Some(c) = wire::Color::read(payload)
                    {
                        self.ops.push(CompiledOp::ClearTarget {
                            color: [c.r, c.g, c.b, c.a],
                        });
                    }
                }
                SCENE_COMMAND_SAVE => {
                    let parent = *self.state_stack.last().ok_or(Error::InvalidInput)?;
                    let next = self.apply_state_resource(
                        stream,
                        cmd.state_index,
                        parent,
                        dpi_scale,
                        width,
                        height,
                    )?;
                    self.state_stack.push(next);
                }
                SCENE_COMMAND_RESTORE => {
                    if self.state_stack.len() <= 1 {
                        return Err(Error::InvalidInput);
                    }
                    self.state_stack.pop();
                }
                SCENE_COMMAND_PUSH_LAYER => {
                    self.flush_span(width, height);
                    let payload = stream.command_payload(cmd).ok_or(Error::InvalidInput)?;
                    let layer = wire::Layer::read(payload).ok_or(Error::InvalidInput)?;
                    let parent_state = *self.state_stack.last().ok_or(Error::InvalidInput)?;
                    let slot = self.layer_stack.len();
                    self.max_layer_slots = self.max_layer_slots.max(slot + 1);
                    let perspective = (layer.flags & SCENE_LAYER_PERSPECTIVE) != 0;
                    let init_bg = (layer.flags & SCENE_LAYER_INITIALIZE_FROM_BACKGROUND) != 0;
                    if needs_advanced_blend(layer.blend_mode) || init_bg {
                        self.uses_destination_sampling = true;
                    }
                    let (lw, lh, ox, oy) = if perspective {
                        let pw = (layer.bounds.width * dpi_scale).ceil().clamp(1.0, 16384.0) as u32;
                        let ph = (layer.bounds.height * dpi_scale).ceil().clamp(1.0, 16384.0) as u32;
                        (pw, ph, 0.0f32, 0.0f32)
                    } else if (layer.flags & SCENE_LAYER_BOUNDS) != 0
                        && layer.bounds.width > 0.0
                        && layer.bounds.height > 0.0
                    {
                        let x0 = (layer.bounds.x * dpi_scale).floor().max(0.0);
                        let y0 = (layer.bounds.y * dpi_scale).floor().max(0.0);
                        let x1 = ((layer.bounds.x + layer.bounds.width) * dpi_scale)
                            .ceil()
                            .min(width as f32);
                        let y1 = ((layer.bounds.y + layer.bounds.height) * dpi_scale)
                            .ceil()
                            .min(height as f32);
                        let pw = ((x1 - x0).max(1.0) as u32).min(width.max(1));
                        let ph = ((y1 - y0).max(1.0) as u32).min(height.max(1));
                        (pw, ph, x0, y0)
                    } else {
                        (width.max(1), height.max(1), 0.0, 0.0)
                    };

                    let saved_state_depth = self.state_stack.len();
                    let layer_scissor = ScissorRect {
                        x: 0,
                        y: 0,
                        width: lw,
                        height: lh,
                    };
                    let mut child_transform = parent_state.transform;
                    if !perspective {
                        child_transform.m31 -= ox / dpi_scale;
                        child_transform.m32 -= oy / dpi_scale;
                    } else {
                        child_transform = identity;
                    }
                    self.state_stack.push(StateEntry {
                        transform: child_transform,
                        opacity: 1.0,
                        scissor: layer_scissor,
                        inline_clips: [0; 4],
                        inline_clip_count: 0,
                    });
                    self.layer_stack.push(ActiveLayer {
                        slot,
                        layer,
                        origin_x: ox,
                        origin_y: oy,
                        width: lw,
                        height: lh,
                        saved_state_depth,
                        parent_scissor: parent_state.scissor,
                        perspective_res: if perspective {
                            layer.reserved1
                        } else {
                            SCENE_NO_INDEX
                        },
                        composite_state_res: if (layer.flags & SCENE_LAYER_COMPOSITE_STATE) != 0 {
                            layer.reserved0
                        } else {
                            SCENE_NO_INDEX
                        },
                    });
                    self.ops.push(CompiledOp::PushLayer {
                        slot,
                        width: lw,
                        height: lh,
                        origin_x: ox,
                        origin_y: oy,
                        ignore_alpha: (layer.flags & SCENE_LAYER_IGNORE_ALPHA) != 0,
                        init_from_background: init_bg,
                    });
                }
                SCENE_COMMAND_POP_LAYER => {
                    let active = self.layer_stack.pop().ok_or(Error::InvalidInput)?;
                    self.flush_span(active.width, active.height);
                    self.state_stack.truncate(active.saved_state_depth);
                    let parent_state = *self.state_stack.last().ok_or(Error::InvalidInput)?;
                    let composite_scissor = if active.composite_state_res != SCENE_NO_INDEX {
                        self.apply_state_resource(
                            stream,
                            active.composite_state_res,
                            parent_state,
                            dpi_scale,
                            width,
                            height,
                        )?
                        .scissor
                    } else {
                        active.parent_scissor
                    };

                    // Extract group effects (blur / drop shadow) if present.
                    let mut blur_sigma = None;
                    let mut drop_shadow = None;
                    if active.layer.effect_resource_index != SCENE_NO_INDEX
                        && let Some(eres) = stream.resource(active.layer.effect_resource_index)
                        && let Some(epay) = stream.resource_payload(eres)
                        && let Some(chain) = wire::EffectChain::read(epay)
                        && let Some(aux) = stream.resource_auxiliary(eres)
                    {
                        for ei in 0..chain.effect_count as usize {
                            if let Some(eff) =
                                wire::GroupEffect::read(&aux[ei * wire::GroupEffect::WIRE_SIZE..])
                            {
                                if eff.kind == GROUP_EFFECT_GAUSSIAN_BLUR {
                                    blur_sigma = Some((eff.sigma_x, eff.sigma_y));
                                } else if eff.kind == GROUP_EFFECT_DROP_SHADOW {
                                    drop_shadow = Some((
                                        eff.sigma_x,
                                        eff.offset_x,
                                        eff.offset_y,
                                        [eff.color_r, eff.color_g, eff.color_b, eff.color_a],
                                    ));
                                }
                            }
                        }
                    }

                    let opacity = (active.layer.opacity * parent_state.opacity).clamp(0.0, 1.0);
                    let first_vertex = self.layer_vertices.len() as u32;
                    let (vertex_count, custom_triangles) = if active.perspective_res != SCENE_NO_INDEX
                    {
                        let pres = stream
                            .resource(active.perspective_res)
                            .ok_or(Error::InvalidInput)?;
                        let ppay = stream.resource_payload(pres).ok_or(Error::InvalidInput)?;
                        let persp = wire::PerspectiveComposite::read(ppay).ok_or(Error::InvalidInput)?;
                        let mut tris = [VectorVertex::zeroed(); 9];
                        let n = write_perspective_layer_triangles(
                            &mut tris,
                            active.layer.bounds.width,
                            active.layer.bounds.height,
                            dpi_scale,
                            active.width,
                            active.height,
                            &persp,
                            opacity,
                        );
                        self.layer_vertices.extend_from_slice(&tris[..n]);
                        (n as u32, true)
                    } else {
                        let x0 = active.origin_x / dpi_scale;
                        let y0 = active.origin_y / dpi_scale;
                        let x1 = (active.origin_x + active.width as f32) / dpi_scale;
                        let y1 = (active.origin_y + active.height as f32) / dpi_scale;
                        let quad = make_layer_quad(x0, y0, x1, y1, opacity);
                        self.layer_vertices.extend_from_slice(&quad);
                        (4, false)
                    };

                    self.ops.push(CompiledOp::PopLayer {
                        slot: active.slot,
                        origin_x: active.origin_x,
                        origin_y: active.origin_y,
                        width: active.width,
                        height: active.height,
                        blend_mode: active.layer.blend_mode,
                        first_vertex,
                        vertex_count,
                        custom_triangles,
                        scissor: composite_scissor,
                        blur_sigma,
                        drop_shadow,
                    });
                }
                SCENE_COMMAND_DRAW_ANALYTIC => {
                    let state = self.resolve_draw_state(stream, cmd.state_index, dpi_scale, width, height)?;
                    if state.scissor.width == 0 || state.scissor.height == 0 || state.opacity <= 0.0 {
                        continue;
                    }
                    self.compile_analytic_draw(stream, cmd, state, dpi_scale)?;
                }
                SCENE_COMMAND_DRAW_STROKE_BATCH => {
                    let state = self.resolve_draw_state(stream, cmd.state_index, dpi_scale, width, height)?;
                    if state.scissor.width == 0 || state.scissor.height == 0 || state.opacity <= 0.0 {
                        continue;
                    }
                    self.compile_stroke_draw(stream, cmd, state, dpi_scale)?;
                }
                SCENE_COMMAND_DRAW_PATH => {
                    let state = self.resolve_draw_state(stream, cmd.state_index, dpi_scale, width, height)?;
                    if state.scissor.width == 0 || state.scissor.height == 0 || state.opacity <= 0.0 {
                        continue;
                    }
                    self.compile_path_draw(
                        stream, cmd, state, dpi_scale, device, encoder, pipelines, path_atlas,
                    )?;
                }
                SCENE_COMMAND_DRAW_GLYPH_RUN => {
                    let state = self.resolve_draw_state(stream, cmd.state_index, dpi_scale, width, height)?;
                    if state.scissor.width == 0 || state.scissor.height == 0 || state.opacity <= 0.0 {
                        continue;
                    }
                    self.compile_glyph_draw(
                        stream,
                        cmd,
                        state,
                        dpi_scale,
                        device,
                        encoder,
                        pipelines,
                        glyph_atlas,
                        outline_registry,
                    )?;
                }
                SCENE_COMMAND_DRAW_IMAGE => {
                    let state = self.resolve_draw_state(stream, cmd.state_index, dpi_scale, width, height)?;
                    if state.scissor.width == 0 || state.scissor.height == 0 || state.opacity <= 0.0 {
                        continue;
                    }
                    self.compile_image_draw(
                        stream,
                        cmd,
                        state,
                        dpi_scale,
                        frame_index,
                        device,
                        queue,
                        pipelines,
                        image_cache,
                        external_images,
                        counters,
                    )?;
                }
                _ => {
                    // Other optional/specialized commands can be handled cleanly without crashing.
                }
            }
        }
        self.flush_span(width, height);
        Ok(())
    }

    fn resolve_draw_state(
        &mut self,
        stream: BorrowedStream<'_>,
        state_index: u32,
        dpi_scale: f32,
        width: u32,
        height: u32,
    ) -> Result<StateEntry, Error> {
        let base = *self.state_stack.last().ok_or(Error::InvalidInput)?;
        if state_index == SCENE_NO_INDEX {
            return Ok(base);
        }
        self.apply_state_resource(stream, state_index, base, dpi_scale, width, height)
    }

    fn apply_state_resource(
        &mut self,
        stream: BorrowedStream<'_>,
        state_index: u32,
        parent: StateEntry,
        dpi_scale: f32,
        width: u32,
        height: u32,
    ) -> Result<StateEntry, Error> {
        if state_index == SCENE_NO_INDEX {
            return Ok(parent);
        }
        let res = stream.resource(state_index).ok_or(Error::InvalidInput)?;
        let payload = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
        let st = wire::State::read(payload).ok_or(Error::InvalidInput)?;
        let transform = mul_affine(st.transform, parent.transform);
        let opacity = (parent.opacity * st.opacity).clamp(0.0, 1.0);
        let mut scissor = parent.scissor;
        if (st.flags & SCENE_STATE_CLIP_RECT) != 0 {
            let clip_px = transform_clip_rect(st.clip_rect, parent.transform, dpi_scale, width, height);
            scissor = scissor.intersect(clip_px).unwrap_or_default();
        }
        let mut inline_clips = parent.inline_clips;
        let mut inline_clip_count = parent.inline_clip_count;
        if (st.flags & SCENE_STATE_MASK) != 0
            && st.mask_resource_index != SCENE_NO_INDEX
            && let Some(mres) = stream.resource(st.mask_resource_index)
            && let Some(mpay) = stream.resource_payload(mres)
            && let Some(mask) = wire::LayerMask::read(mpay)
        {
                if mask.kind == SCENE_LAYER_MASK_ROUNDED_RECTANGLE {
                    let clip_u = build_inline_clip_uniform(mask, parent.transform, dpi_scale);
                    if (inline_clip_count as usize) < 4 {
                        let idx = self.intern_inline_clip(clip_u);
                        inline_clips[inline_clip_count as usize] = idx;
                        inline_clip_count += 1;
                    }
                } else if mask.kind == SCENE_LAYER_MASK_ANALYTIC_CHAIN
                    && let Some(chain) = wire::LayerMaskChain::read(mpay)
                {
                    let count = (chain.mask_count as usize).min(4);
                    for m in &chain.masks[..count] {
                        if (inline_clip_count as usize) < 4 {
                            let clip_u = build_inline_clip_uniform(*m, parent.transform, dpi_scale);
                            let idx = self.intern_inline_clip(clip_u);
                            inline_clips[inline_clip_count as usize] = idx;
                            inline_clip_count += 1;
                        }
                    }
                }
        }
        Ok(StateEntry {
            transform,
            opacity,
            scissor,
            inline_clips,
            inline_clip_count,
        })
    }

    fn intern_inline_clip(&mut self, u: GpuMaskSamplingUniforms) -> u32 {
        self.has_inline_clips = true;
        let words: [u32; 24] = bytemuck::cast(u);
        if let Some(&existing) = self.inline_clip_dedup.get(&words) {
            return existing;
        }
        let idx = self.inline_clips.len() as u32;
        self.inline_clips.push(u);
        self.inline_clip_dedup.insert(words, idx);
        idx
    }

    #[inline]
    fn pack_inline_clips(&mut self, state: &StateEntry) -> u32 {
        let count = state.inline_clip_count;
        if count == 0 {
            return 0;
        }
        if count == 1 {
            return (state.inline_clips[0] & 0x00FF_FFFF) | (1u32 << 24);
        }
        // Matches NativeAnalyticClipCommon.wgsl: reads analyticClips[base + i] consecutively!
        // Intern a contiguous slice of `count` clips so nested/reused clips stay contiguous.
        let key = (state.inline_clips, count);
        if let Some(&packed) = self.inline_clip_chain_dedup.get(&key) {
            return packed;
        }
        let base = self.inline_clips.len() as u32;
        for i in 0..usize::from(count) {
            let idx = state.inline_clips[i] as usize;
            let entry = self.inline_clips[idx];
            self.inline_clips.push(entry);
        }
        let packed = (base & 0x00FF_FFFF) | ((u32::from(count) & 0x7) << 24);
        self.inline_clip_chain_dedup.insert(key, packed);
        packed
    }

    fn resolve_brush(
        &mut self,
        stream: BorrowedStream<'_>,
        brush_res_idx: u32,
        local_idx: u32,
        state_opacity: f32,
    ) -> Result<(u32, wire::Brush), Error> {
        let res = stream.resource(brush_res_idx).ok_or(Error::InvalidInput)?;
        let payload = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
        let off = (local_idx as usize)
            .checked_mul(wire::Brush::WIRE_SIZE)
            .ok_or(Error::InvalidInput)?;
        let mut brush = wire::Brush::read(payload.get(off..).ok_or(Error::InvalidInput)?)
            .ok_or(Error::InvalidInput)?;

        // Fast direct-indexed unit-opacity brush remap table (PR #513)!
        if state_opacity == 1.0
            && self.unit_brush_res == brush_res_idx
            && let Some(&packed) = self.unit_brush_remap.get(local_idx as usize)
            && packed != 0
        {
            return Ok((packed, brush));
        }
        let key = (brush_res_idx, local_idx, state_opacity.to_bits());
        if let Some(&packed) = self.brush_table_map.get(&key) {
            brush.opacity *= state_opacity;
            return Ok((packed, brush));
        }

        brush.opacity *= state_opacity;
        let stop_count = brush.stop_count;
        if stop_count > 0
            && brush.kind != SCENE_BRUSH_SOLID
            && let Some(aux) = stream.resource_auxiliary(res)
        {
            let packed_stop_off = (self.stop_bytes.len() / wire::GradientStop::WIRE_SIZE) as u32;
            for s in 0..stop_count as usize {
                let soff = (brush.stop_offset as usize + s) * wire::GradientStop::WIRE_SIZE;
                if let Some(slice) = aux.get(soff..soff + wire::GradientStop::WIRE_SIZE) {
                    self.stop_bytes.extend_from_slice(slice);
                }
            }
            brush.stop_offset = packed_stop_off;
        }
        let packed_idx = (self.brush_bytes.len() / wire::Brush::WIRE_SIZE) as u32;
        let off = self.brush_bytes.len();
        self.brush_bytes.resize(off + wire::Brush::WIRE_SIZE, 0);
        let _ = brush.write_into(&mut self.brush_bytes[off..]);
        self.brush_table_map.insert(key, packed_idx);
        if state_opacity == 1.0 {
            if self.unit_brush_res != brush_res_idx {
                self.unit_brush_res = brush_res_idx;
                self.unit_brush_remap.clear();
            }
            if self.unit_brush_remap.len() <= local_idx as usize {
                self.unit_brush_remap.resize(local_idx as usize + 1, 0);
            }
            self.unit_brush_remap[local_idx as usize] = packed_idx;
        }
        Ok((packed_idx, brush))
    }

    fn resolve_text_style(
        &mut self,
        stream: BorrowedStream<'_>,
        style_res_idx: u32,
        local_idx: u32,
        state_opacity: f32,
    ) -> Result<(u32, u32), Error> {
        let key = (style_res_idx, local_idx);
        if state_opacity == 1.0
            && let Some(&packed) = self.style_table_map.get(&key)
        {
            return Ok((packed, self.text_style_transfers[packed as usize]));
        }
        let res = stream.resource(style_res_idx).ok_or(Error::InvalidInput)?;
        let payload = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
        let off = (local_idx as usize) * wire::TextStyle::WIRE_SIZE;
        let st = wire::TextStyle::read(payload.get(off..).ok_or(Error::InvalidInput)?)
            .ok_or(Error::InvalidInput)?;
        let packed = self.text_styles.len() as u32;
        self.text_styles.push(GpuTextStyle {
            color: [
                st.color.r,
                st.color.g,
                st.color.b,
                st.color.a * state_opacity,
            ],
            text_rendering_mode: st.text_rendering_mode,
            pad0: 0,
            pad1: 0,
            pad2: 0,
        });
        self.text_style_transfers.push(st.coverage_transfer);
        if state_opacity == 1.0 {
            self.style_table_map.insert(key, packed);
        }
        Ok((packed, st.coverage_transfer))
    }

    fn compile_analytic_draw(
        &mut self,
        stream: BorrowedStream<'_>,
        cmd: wire::Command,
        state: StateEntry,
        dpi_scale: f32,
    ) -> Result<(), Error> {
        let res = stream.resource(cmd.resource_index).ok_or(Error::InvalidInput)?;
        let payload = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
        let prim_count = payload.len() / wire::AnalyticPrimitive::WIRE_SIZE;
        if prim_count == 0 {
            return Ok(());
        }
        let brush_payload = stream.command_payload(cmd).unwrap_or(&[]);
        let draw_brushes = if brush_payload.len() >= wire::DrawBrushes::WIRE_SIZE {
            wire::DrawBrushes::read(brush_payload)
        } else {
            None
        };

        // Check if every primitive in this draw qualifies for the 64-byte NativeSolidBox fast path!
        let mut all_fast_box = true;
        let mut all_opaque_rect = state.inline_clip_count == 0;
        for i in 0..prim_count {
            let p = wire::AnalyticPrimitive::read(&payload[i * wire::AnalyticPrimitive::WIRE_SIZE..])
                .ok_or(Error::InvalidInput)?;
            if p.kind != PRIMITIVE_RECTANGLE
                && p.kind != PRIMITIVE_ROUNDED_RECTANGLE
                && p.kind != PRIMITIVE_ELLIPSE
            {
                all_fast_box = false;
                all_opaque_rect = false;
                break;
            }
            let (is_solid, alpha) = if let Some(db) = draw_brushes {
                let b_off = wire::DrawBrushes::WIRE_SIZE + i * 4;
                if let Some(b_slice) = brush_payload.get(b_off..b_off + 4) {
                    let local_b = u32::from_le_bytes([b_slice[0], b_slice[1], b_slice[2], b_slice[3]]);
                    let (_, br) = self.resolve_brush(stream, db.brush_resource_index, local_b, state.opacity)?;
                    (br.kind == SCENE_BRUSH_SOLID, br.colors[0].a * br.opacity)
                } else {
                    (true, p.color.a * state.opacity)
                }
            } else {
                (true, p.color.a * state.opacity)
            };
            if !is_solid {
                all_fast_box = false;
                all_opaque_rect = false;
                break;
            }
            if p.kind != PRIMITIVE_RECTANGLE || p.stroke_thickness > 0.0 || alpha < 1.0 - 1.0 / 510.0
            {
                all_opaque_rect = false;
            } else {
                let t = mul_affine(p.transform, state.transform);
                if t.m12 != 0.0 || t.m21 != 0.0 || t.m11 <= 0.0 || t.m22 <= 0.0 {
                    all_opaque_rect = false;
                } else {
                    let l = (p.x * t.m11 + t.m31) * dpi_scale;
                    let top = (p.y * t.m22 + t.m32) * dpi_scale;
                    let r = ((p.x + p.width) * t.m11 + t.m31) * dpi_scale;
                    let b = ((p.y + p.height) * t.m22 + t.m32) * dpi_scale;
                    if (l - l.round()).abs() > 1e-3
                        || (top - top.round()).abs() > 1e-3
                        || (r - r.round()).abs() > 1e-3
                        || (b - b.round()).abs() > 1e-3
                    {
                        all_opaque_rect = false;
                    }
                }
            }
        }

        if all_fast_box {
            let clip_packed = self.pack_inline_clips(&state);
            let first = self.solid_boxes.len() as u32;
            let mut acc = BoundsAccumulator::default();
            for i in 0..prim_count {
                let p = wire::AnalyticPrimitive::read(
                    &payload[i * wire::AnalyticPrimitive::WIRE_SIZE..],
                )
                .ok_or(Error::InvalidInput)?;
                let t = mul_affine(p.transform, state.transform);
                let color = if let Some(db) = draw_brushes {
                    let b_off = wire::DrawBrushes::WIRE_SIZE + i * 4;
                    let local_b = u32::from_le_bytes([
                        brush_payload[b_off],
                        brush_payload[b_off + 1],
                        brush_payload[b_off + 2],
                        brush_payload[b_off + 3],
                    ]);
                    let (_, br) =
                        self.resolve_brush(stream, db.brush_resource_index, local_b, state.opacity)?;
                    [
                        br.colors[0].r,
                        br.colors[0].g,
                        br.colors[0].b,
                        br.colors[0].a * br.opacity,
                    ]
                } else {
                    [p.color.r, p.color.g, p.color.b, p.color.a * state.opacity]
                };

                let hw = p.width * 0.5;
                let hh = p.height * 0.5;
                let lx = p.x + hw;
                let ly = p.y + hh;
                let cx = t.m11 * lx + t.m21 * ly + t.m31;
                let cy = t.m12 * lx + t.m22 * ly + t.m32;

                if all_opaque_rect {
                    let left = (p.x * t.m11 + t.m31).min((p.x + p.width) * t.m11 + t.m31);
                    let right = (p.x * t.m11 + t.m31).max((p.x + p.width) * t.m11 + t.m31);
                    let top = (p.y * t.m22 + t.m32).min((p.y + p.height) * t.m22 + t.m32);
                    let bottom = (p.y * t.m22 + t.m32).max((p.y + p.height) * t.m22 + t.m32);
                    acc.add(left, top);
                    acc.add(right, bottom);
                    self.solid_boxes.push(GpuSolidBoxInstance {
                        center_half: [
                            0.5 * (left + right),
                            0.5 * (top + bottom),
                            0.5 * (right - left),
                            0.5 * (bottom - top),
                        ],
                        axes: [1.0, 0.0, 0.0, 1.0],
                        color,
                        params: [0.0, 0.0, 0.0],
                        clip_flags: 0,
                    });
                } else {
                    let min_scale = min_singular_scale(t).max(1.0e-4);
                    let pad = p.stroke_thickness * 0.5 + AA_PADDING_PX / min_scale;
                    let is_ellipse = p.kind == PRIMITIVE_ELLIPSE;
                    let cr = if p.kind == PRIMITIVE_ROUNDED_RECTANGLE {
                        p.corner_radius.clamp(0.0, hw.min(hh))
                    } else {
                        0.0
                    };
                    let aliased = (p.flags & PRIMITIVE_FLAG_EDGE_ALIASED) != 0;
                    let mut flags = clip_packed;
                    if aliased {
                        flags |= 0x1000_0000;
                    }
                    if is_ellipse {
                        flags |= 0x4000_0000;
                    }
                    let ex = hw + pad;
                    let ey = hh + pad;
                    let span_x = ex * t.m11.abs() + ey * t.m21.abs();
                    let span_y = ex * t.m12.abs() + ey * t.m22.abs();
                    acc.add(cx - span_x, cy - span_y);
                    acc.add(cx + span_x, cy + span_y);
                    self.solid_boxes.push(GpuSolidBoxInstance {
                        center_half: [cx, cy, hw, hh],
                        axes: [t.m11, t.m12, t.m21, t.m22],
                        color,
                        params: [cr, p.stroke_thickness, pad],
                        clip_flags: flags,
                    });
                }
            }
            let count = (self.solid_boxes.len() as u32) - first;
            if count > 0 {
                self.pending_span.push(SpanDraw::SolidBox {
                    first,
                    count,
                    opaque: all_opaque_rect,
                    scissor: state.scissor,
                    bounds: acc.pixels(dpi_scale),
                });
            }
            return Ok(());
        }

        // General Vector.wgsl path (gradients, shadows, etc.)
        let first_index = self.vector_indices.len() as u32;
        for i in 0..prim_count {
            let p = wire::AnalyticPrimitive::read(&payload[i * wire::AnalyticPrimitive::WIRE_SIZE..])
                .ok_or(Error::InvalidInput)?;
            let t = mul_affine(p.transform, state.transform);
            let (brush_index, color) = if let Some(db) = draw_brushes {
                let b_off = wire::DrawBrushes::WIRE_SIZE + i * 4;
                let local_b = u32::from_le_bytes([
                    brush_payload[b_off],
                    brush_payload[b_off + 1],
                    brush_payload[b_off + 2],
                    brush_payload[b_off + 3],
                ]);
                let (packed, br) =
                    self.resolve_brush(stream, db.brush_resource_index, local_b, state.opacity)?;
                (
                    packed as f32,
                    [
                        br.colors[0].r,
                        br.colors[0].g,
                        br.colors[0].b,
                        br.colors[0].a * br.opacity,
                    ],
                )
            } else {
                (0.0, [p.color.r, p.color.g, p.color.b, p.color.a * state.opacity])
            };
            emit_general_analytic_quad(
                &mut self.vector_vertices,
                &mut self.vector_indices,
                p,
                t,
                brush_index,
                color,
            );
        }
        let index_count = (self.vector_indices.len() as u32) - first_index;
        if index_count > 0 {
            let bounds = analytic_bounds(
                &self.vector_vertices,
                &self.vector_indices,
                first_index,
                index_count,
                dpi_scale,
            );
            self.pending_span.push(SpanDraw::AnalyticGeneral {
                first_index,
                index_count,
                scissor: state.scissor,
                bounds,
            });
        }
        Ok(())
    }

    fn compile_stroke_draw(
        &mut self,
        stream: BorrowedStream<'_>,
        cmd: wire::Command,
        state: StateEntry,
        dpi_scale: f32,
    ) -> Result<(), Error> {
        let res = stream.resource(cmd.resource_index).ok_or(Error::InvalidInput)?;
        let payload = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
        let aux = stream.resource_auxiliary(res).ok_or(Error::InvalidInput)?;
        let stroke_count = payload.len() / wire::Stroke::WIRE_SIZE;
        if stroke_count == 0 {
            return Ok(());
        }
        let brush_payload = stream.command_payload(cmd).unwrap_or(&[]);
        let draw_brushes = if brush_payload.len() >= wire::DrawBrushes::WIRE_SIZE {
            wire::DrawBrushes::read(brush_payload)
        } else {
            None
        };
        let clip_packed = self.pack_inline_clips(&state);
        let first = self.strokes.len() as u32;
        let mut acc = BoundsAccumulator::default();
        let aa_pad = 0.75 / dpi_scale.max(1.0);

        for i in 0..stroke_count {
            let st = wire::Stroke::read(&payload[i * wire::Stroke::WIRE_SIZE..])
                .ok_or(Error::InvalidInput)?;
            let n = st.point_count as usize;
            if n < 2 {
                continue;
            }
            let t = mul_affine(st.transform, state.transform);
            let scale = min_singular_scale(t).max(1.0e-4);
            let half_w = (st.stroke_thickness * 0.5) * scale;
            let pad = half_w + aa_pad;
            let color_rgba8 = if let Some(db) = draw_brushes {
                let b_off = wire::DrawBrushes::WIRE_SIZE + i * 4;
                if let Some(b_slice) = brush_payload.get(b_off..b_off + 4) {
                    let local_b =
                        u32::from_le_bytes([b_slice[0], b_slice[1], b_slice[2], b_slice[3]]);
                    let (_, br) =
                        self.resolve_brush(stream, db.brush_resource_index, local_b, state.opacity)?;
                    pack_rgba8(br.colors[0].r, br.colors[0].g, br.colors[0].b, br.colors[0].a * br.opacity)
                } else {
                    pack_rgba8(st.color.r, st.color.g, st.color.b, st.color.a * state.opacity)
                }
            } else {
                pack_rgba8(st.color.r, st.color.g, st.color.b, st.color.a * state.opacity)
            };

            let sc = map_stroke_cap(st.start_cap);
            let ec = map_stroke_cap(st.end_cap);
            let closed = (st.flags & POLYLINE_FLAG_CLOSED) != 0;
            let seg_count = if closed { n } else { n - 1 };
            let pt_base = (st.point_offset as usize) * wire::Point::WIRE_SIZE;

            let read_pt = |idx: usize| -> Option<[f32; 2]> {
                let off = pt_base + idx * wire::Point::WIRE_SIZE;
                let pt = wire::Point::read(aux.get(off..)?)?;
                Some([
                    t.m11 * pt.x + t.m21 * pt.y + t.m31,
                    t.m12 * pt.x + t.m22 * pt.y + t.m32,
                ])
            };

            // Monotone X sparkline envelope thinning when point density exceeds pixel bins!
            let mut emitted_envelope = false;
            if !closed
                && n >= 32
                && t.m12 == 0.0
                && t.m21 == 0.0
                && t.m11 > 0.0
                && let (Some(p_first), Some(p_last)) = (read_pt(0), read_pt(n - 1))
            {
                    let span_px = (p_last[0] - p_first[0]) * dpi_scale;
                    if span_px > 4.0 && (n as f32) > span_px * 2.5 {
                        self.stroke_envelope_pts.clear();
                        let bin_scale = dpi_scale;
                        let mut monotone = true;
                        let mut prev_x = p_first[0];
                        let mut cur_bin = (p_first[0] * bin_scale).floor() as i32;
                        let mut min_y = p_first[1];
                        let mut max_y = p_first[1];
                        let mut min_x = p_first[0];
                        let mut max_x = p_first[0];
                        let mut min_idx = 0usize;
                        let mut max_idx = 0usize;
                        self.stroke_envelope_pts.push(p_first);
                        for pi in 1..n {
                            let Some([px, py]) = read_pt(pi) else {
                                monotone = false;
                                break;
                            };
                            if px < prev_x {
                                monotone = false;
                                break;
                            }
                            prev_x = px;
                            let bin = (px * bin_scale).floor() as i32;
                            if bin != cur_bin {
                                if min_idx <= max_idx {
                                    self.stroke_envelope_pts.push([min_x, min_y]);
                                    if max_idx != min_idx {
                                        self.stroke_envelope_pts.push([max_x, max_y]);
                                    }
                                } else {
                                    self.stroke_envelope_pts.push([max_x, max_y]);
                                    self.stroke_envelope_pts.push([min_x, min_y]);
                                }
                                cur_bin = bin;
                                min_y = py;
                                max_y = py;
                                min_x = px;
                                max_x = px;
                                min_idx = pi;
                                max_idx = pi;
                            } else {
                                if py < min_y {
                                    min_y = py;
                                    min_x = px;
                                    min_idx = pi;
                                }
                                if py > max_y {
                                    max_y = py;
                                    max_x = px;
                                    max_idx = pi;
                                }
                            }
                        }
                        if monotone {
                            self.stroke_envelope_pts.push(p_last);
                            let out_segs = self.stroke_envelope_pts.len().saturating_sub(1);
                            for s in 0..out_segs {
                                let a = self.stroke_envelope_pts[s];
                                let b = self.stroke_envelope_pts[s + 1];
                                let seg_sc = if s == 0 { sc } else { 2 };
                                let seg_ec = if s + 1 == out_segs { ec } else { 2 };
                                self.strokes.push(GpuStrokeInstance {
                                    endpoints: [a[0], a[1], b[0], b[1]],
                                    color_rgba8,
                                    half_width: half_w,
                                    caps_flags: seg_sc | (seg_ec << 2),
                                    clip_packed,
                                });
                                acc.add(a[0].min(b[0]) - pad, a[1].min(b[1]) - pad);
                                acc.add(a[0].max(b[0]) + pad, a[1].max(b[1]) + pad);
                            }
                            emitted_envelope = true;
                        }
                    }
            }

            if !emitted_envelope {
                let Some(mut prev) = read_pt(0) else {
                    continue;
                };
                let first_pt = prev;
                for s in 0..seg_count {
                    let next = if s + 1 < n {
                        match read_pt(s + 1) {
                            Some(pt) => pt,
                            None => break,
                        }
                    } else {
                        first_pt
                    };
                    let seg_sc = if !closed && s == 0 { sc } else { 2 };
                    let seg_ec = if !closed && s + 1 == seg_count { ec } else { 2 };
                    self.strokes.push(GpuStrokeInstance {
                        endpoints: [prev[0], prev[1], next[0], next[1]],
                        color_rgba8,
                        half_width: half_w,
                        caps_flags: seg_sc | (seg_ec << 2),
                        clip_packed,
                    });
                    acc.add(prev[0].min(next[0]) - pad, prev[1].min(next[1]) - pad);
                    acc.add(prev[0].max(next[0]) + pad, prev[1].max(next[1]) + pad);
                    prev = next;
                }
            }
        }
        let count = (self.strokes.len() as u32) - first;
        if count > 0 {
            self.pending_span.push(SpanDraw::Stroke {
                first,
                count,
                scissor: state.scissor,
                bounds: acc.pixels(dpi_scale),
            });
        }
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn compile_path_draw(
        &mut self,
        stream: BorrowedStream<'_>,
        cmd: wire::Command,
        state: StateEntry,
        dpi_scale: f32,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        path_atlas: &mut PathAtlas,
    ) -> Result<(), Error> {
        let res = stream.resource(cmd.resource_index).ok_or(Error::InvalidInput)?;
        let payload = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
        let aux = stream.resource_auxiliary(res).ok_or(Error::InvalidInput)?;
        let path_count = payload.len() / wire::PathFill::WIRE_SIZE;
        if path_count == 0 {
            return Ok(());
        }
        let brush_payload = stream.command_payload(cmd).unwrap_or(&[]);
        let draw_brushes = if brush_payload.len() >= wire::DrawBrushes::WIRE_SIZE {
            wire::DrawBrushes::read(brush_payload)
        } else {
            None
        };
        let first_index = self.path_indices.len() as u32;
        let mut seg_scratch = Vec::new();
        for i in 0..path_count {
            let pf = wire::PathFill::read(&payload[i * wire::PathFill::WIRE_SIZE..])
                .ok_or(Error::InvalidInput)?;
            let seg_count = pf.segment_count as usize;
            if seg_count == 0 {
                continue;
            }
            seg_scratch.clear();
            seg_scratch.reserve(seg_count);
            for s in 0..seg_count {
                let off = (pf.segment_offset as usize + s) * wire::PathSegment::WIRE_SIZE;
                if let Some(seg) = aux.get(off..).and_then(wire::PathSegment::read) {
                    seg_scratch.push(seg);
                }
            }
            let t = mul_affine(pf.transform, state.transform);
            let scale = min_singular_scale(t).max(1.0e-4) * dpi_scale;
            let tile = path_atlas.resolve_or_queue(
                device,
                encoder,
                pipelines,
                &seg_scratch,
                [pf.min_x, pf.min_y, pf.max_x, pf.max_y],
                pf.fill_rule,
                scale,
                scale,
                0.0,
                0.0,
                if pf.sample_grid == 0 {
                    8
                } else {
                    pf.sample_grid.clamp(1, 8)
                },
            );
            if tile.width == 0 || tile.height == 0 {
                continue;
            }
            let (brush_index, color) = if let Some(db) = draw_brushes {
                let b_off = wire::DrawBrushes::WIRE_SIZE + i * 4;
                let local_b = u32::from_le_bytes([
                    brush_payload[b_off],
                    brush_payload[b_off + 1],
                    brush_payload[b_off + 2],
                    brush_payload[b_off + 3],
                ]);
                let (packed, br) =
                    self.resolve_brush(stream, db.brush_resource_index, local_b, state.opacity)?;
                (
                    packed as f32,
                    [
                        br.colors[0].r,
                        br.colors[0].g,
                        br.colors[0].b,
                        br.colors[0].a * br.opacity,
                    ],
                )
            } else {
                (
                    0.0,
                    [
                        pf.color.r,
                        pf.color.g,
                        pf.color.b,
                        pf.color.a * state.opacity,
                    ],
                )
            };
            emit_path_atlas_quad(
                &mut self.path_vertices,
                &mut self.path_indices,
                tile,
                path_atlas.size(),
                scale,
                t,
                brush_index,
                color,
            );
        }
        let index_count = (self.path_indices.len() as u32) - first_index;
        if index_count > 0 {
            let bounds = analytic_bounds(
                &self.path_vertices,
                &self.path_indices,
                first_index,
                index_count,
                dpi_scale,
            );
            self.pending_span.push(SpanDraw::Path {
                first_index,
                index_count,
                scissor: state.scissor,
                bounds,
            });
        }
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn compile_glyph_draw(
        &mut self,
        stream: BorrowedStream<'_>,
        cmd: wire::Command,
        state: StateEntry,
        dpi_scale: f32,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        glyph_atlas: &mut GlyphAtlas,
        outline_registry: &NativeGlyphOutlineRegistry,
    ) -> Result<(), Error> {
        let res = stream.resource(cmd.resource_index).ok_or(Error::InvalidInput)?;
        let res_payload = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
        let res_aux = stream.resource_auxiliary(res).ok_or(Error::InvalidInput)?;
        let cmd_payload = stream.command_payload(cmd).ok_or(Error::InvalidInput)?;
        let gdraw = wire::GlyphDraw::read(cmd_payload).ok_or(Error::InvalidInput)?;
        let count = gdraw.glyph_count as usize;
        if count == 0 {
            return Ok(());
        }
        let keyed = (res.flags & SCENE_GLYPH_OUTLINE_KEYS) != 0;
        let has_style = gdraw.style_resource_index != SCENE_NO_INDEX;
        let (style_idx, transfer) = if has_style {
            self.resolve_text_style(
                stream,
                gdraw.style_resource_index,
                gdraw.style_index,
                state.opacity,
            )?
        } else {
            (0, 0)
        };
        let text_mode = self.text_styles[style_idx as usize].text_rendering_mode;
        let binary = text_mode == SCENE_TEXT_ALIASED;
        let clip_packed = self.pack_inline_clips(&state);
        let glyphs_off = wire::GlyphDraw::WIRE_SIZE;
        let inv_dpi = 1.0 / dpi_scale.max(1.0e-6);

        // Check if this glyph run qualifies for compact 32-byte upright instanced TextUpright.wgsl!
        let upright_transform = state.transform.m11 == 1.0
            && state.transform.m12 == 0.0
            && state.transform.m21 == 0.0
            && state.transform.m22 == 1.0;

        let mut all_upright = has_style
            && upright_transform
            && text_mode != SCENE_TEXT_CLEARTYPE
            && transfer <= 255
            && style_idx <= 0xFFFFF;
        if all_upright {
            for i in 0..count {
                let off = glyphs_off + i * wire::PositionedGlyph::WIRE_SIZE;
                let g = wire::PositionedGlyph::read(
                    cmd_payload.get(off..).ok_or(Error::InvalidInput)?,
                )
                .ok_or(Error::InvalidInput)?;
                if g.basis_x.x != 1.0
                    || g.basis_x.y != 0.0
                    || g.basis_y.x != 0.0
                    || g.basis_y.y != 1.0
                    || g.atlas_to_logical_scale != 1.0
                    || g.bold_offset != 0.0
                    || g.italic_skew != 0.0
                {
                    all_upright = false;
                    break;
                }
            }
        }

        let mut seg_scratch = Vec::new();
        let resolve_tile = |outline_index: u32,
                            glyph_atlas: &mut GlyphAtlas,
                            encoder: &mut wgpu::CommandEncoder,
                            seg_scratch: &mut Vec<wire::PathSegment>|
         -> Option<AtlasTile> {
            if keyed {
                let koff = (outline_index as usize) * wire::GlyphKey::WIRE_SIZE;
                let gk = wire::GlyphKey::read(res_payload.get(koff..)?)?;
                let key = GlyphAtlasKey {
                    face_id: gk.outline.face,
                    glyph_id: gk.outline.glyph,
                    scale_bits: gk.raster_scale.to_bits(),
                    phase_x_bits: gk.subpixel_x.to_bits(),
                    binary,
                    content_hash: u64::from(gk.outline.variant),
                };
                if let Some(entry) = outline_registry.lookup(gk.outline) {
                    let tile = glyph_atlas.resolve_or_queue(
                        device,
                        encoder,
                        pipelines,
                        key,
                        entry.bounds,
                        &entry.segments,
                        gk.raster_scale,
                        gk.subpixel_x,
                        binary,
                    );
                    Some(tile)
                } else {
                    None
                }
            } else {
                let ooff = (outline_index as usize) * wire::GlyphOutline::WIRE_SIZE;
                let go = wire::GlyphOutline::read(res_payload.get(ooff..)?)?;
                seg_scratch.clear();
                for s in 0..go.segment_count as usize {
                    let soff = (go.segment_offset as usize + s) * wire::PathSegment::WIRE_SIZE;
                    if let Some(seg) = res_aux.get(soff..).and_then(wire::PathSegment::read) {
                        seg_scratch.push(seg);
                    }
                }
                let content_hash = hash_wire_segments(seg_scratch);
                let key = GlyphAtlasKey {
                    face_id: 0,
                    glyph_id: outline_index,
                    scale_bits: go.raster_scale.to_bits(),
                    phase_x_bits: go.subpixel_x.to_bits(),
                    binary,
                    content_hash,
                };
                let tile = glyph_atlas.resolve_or_queue(
                    device,
                    encoder,
                    pipelines,
                    key,
                    [go.min_x, go.min_y, go.max_x, go.max_y],
                    seg_scratch,
                    go.raster_scale,
                    go.subpixel_x,
                    binary,
                );
                Some(tile)
            }
        };

        if all_upright {
            let first = self.upright_glyphs.len() as u32;
            let mut acc = BoundsAccumulator::default();
            let style_packed = style_idx | ((transfer & 0xFF) << 20);
            for i in 0..count {
                let off = glyphs_off + i * wire::PositionedGlyph::WIRE_SIZE;
                let g = wire::PositionedGlyph::read(&cmd_payload[off..]).ok_or(Error::InvalidInput)?;
                let Some(tile) = resolve_tile(g.outline_index, glyph_atlas, encoder, &mut seg_scratch) else {
                    continue;
                };
                if tile.width == 0 || tile.height == 0 {
                    continue;
                }
                let px = g.position.x + state.transform.m31 + tile.x_start * inv_dpi;
                let py = g.position.y + state.transform.m32 + tile.y_start * inv_dpi;
                let w = tile.width as f32 * inv_dpi;
                let h = tile.height as f32 * inv_dpi;
                acc.add(px, py);
                acc.add(px + w, py + h);
                self.upright_glyphs.push(GpuUprightGlyphInstance {
                    pos_xy: [px, py],
                    atlas_xy: (tile.atlas_x & 0xFFFF) | ((tile.atlas_y & 0xFFFF) << 16),
                    atlas_wh: (tile.width & 0xFFFF) | ((tile.height & 0xFFFF) << 16),
                    style_packed,
                    color_rgba8: 0,
                    clip_packed,
                    flags: 0,
                });
            }
            let emitted = (self.upright_glyphs.len() as u32) - first;
            if emitted > 0 {
                self.pending_span.push(SpanDraw::UprightGlyph {
                    first,
                    count: emitted,
                    scissor: state.scissor,
                    bounds: acc.pixels(dpi_scale),
                });
            }
            return Ok(());
        }

        // General 96-byte NativeTextClip.wgsl path
        let first = self.clip_glyphs.len() as u32;
        let mut acc = BoundsAccumulator::default();
        for i in 0..count {
            let off = glyphs_off + i * wire::PositionedGlyph::WIRE_SIZE;
            let g = wire::PositionedGlyph::read(&cmd_payload[off..]).ok_or(Error::InvalidInput)?;
            let Some(tile) = resolve_tile(g.outline_index, glyph_atlas, encoder, &mut seg_scratch) else {
                continue;
            };
            if tile.width == 0 || tile.height == 0 {
                continue;
            }
            let t = state.transform;
            let px = t.m11 * g.position.x + t.m21 * g.position.y + t.m31;
            let py = t.m12 * g.position.x + t.m22 * g.position.y + t.m32;
            let bx = [
                t.m11 * g.basis_x.x + t.m21 * g.basis_x.y,
                t.m12 * g.basis_x.x + t.m22 * g.basis_x.y,
            ];
            let by = [
                t.m11 * g.basis_y.x + t.m21 * g.basis_y.y,
                t.m12 * g.basis_y.x + t.m22 * g.basis_y.y,
            ];
            let bear_x = tile.x_start;
            let bear_y = tile.y_start;
            let w_px = tile.width as f32;
            let h_px = tile.height as f32;
            let lx0 = (bear_x * inv_dpi) * g.atlas_to_logical_scale + g.bold_offset;
            let ly0 = (bear_y * inv_dpi) * g.atlas_to_logical_scale;
            let lx1 = lx0 + (w_px * inv_dpi) * g.atlas_to_logical_scale;
            let ly1 = ly0 + (h_px * inv_dpi) * g.atlas_to_logical_scale;
            for [cx, cy] in [
                [lx0 - ly0 * g.italic_skew, ly0],
                [lx1 - ly0 * g.italic_skew, ly0],
                [lx1 - ly1 * g.italic_skew, ly1],
                [lx0 - ly1 * g.italic_skew, ly1],
            ] {
                acc.add(px + cx * bx[0] + cy * by[0], py + cx * bx[1] + cy * by[1]);
            }
            let base_flags = if !has_style && binary { -1.0 } else { 0.0 };
            let flags = ((transfer & 0xFF) as f32) * 16.0 + base_flags;
            self.clip_glyphs.push(GpuGlyphInstance {
                snapped_logical_position: [px, py],
                basis_x: bx,
                basis_y: by,
                bear_size: [bear_x, bear_y, w_px, h_px],
                texture_coordinates: [
                    tile.atlas_x as f32,
                    tile.atlas_y as f32,
                    (tile.atlas_x + tile.width) as f32,
                    (tile.atlas_y + tile.height) as f32,
                ],
                color: [g.color.r, g.color.g, g.color.b, g.color.a * state.opacity],
                scale_bold_italic_flags: [g.atlas_to_logical_scale, g.bold_offset, g.italic_skew, flags],
                brush_index: if has_style { style_idx as f32 } else { -1.0 },
                clip_packed,
            });
        }
        let emitted = (self.clip_glyphs.len() as u32) - first;
        if emitted > 0 {
            self.pending_span.push(SpanDraw::ClipGlyph {
                first,
                count: emitted,
                scissor: state.scissor,
                bounds: acc.pixels(dpi_scale),
            });
        }
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn compile_image_draw(
        &mut self,
        stream: BorrowedStream<'_>,
        cmd: wire::Command,
        state: StateEntry,
        dpi_scale: f32,
        frame_index: u64,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        pipelines: &SharedPipelineCache,
        image_cache: &mut ImageTextureCache,
        external_images: &[NativeExternalImageView],
        counters: &mut NativeFrameCounters,
    ) -> Result<(), Error> {
        let res = stream.resource(cmd.resource_index).ok_or(Error::InvalidInput)?;
        let cmd_payload = stream.command_payload(cmd).ok_or(Error::InvalidInput)?;
        let img = wire::ImageDraw::read(cmd_payload).ok_or(Error::InvalidInput)?;
        let nearest = img.sampling == IMAGE_SAMPLING_NEAREST;

        let (bind_group, tex_w, tex_h) = if (res.flags & SCENE_EXTERNAL_IMAGE) != 0 {
            let ext = external_images
                .binary_search_by_key(&res.resource_id, |e| e.resource_id)
                .ok()
                .map(|i| &external_images[i])
                .or_else(|| external_images.iter().find(|e| e.resource_id == res.resource_id))
                .ok_or(Error::InvalidInput)?;
            let sampler = if nearest {
                image_cache.nearest_sampler()
            } else {
                image_cache.linear_sampler()
            };
            let bg = build_texture_bind_group(
                device,
                &pipelines.layouts.texture_binding,
                sampler,
                &ext.view,
                "ProGPU external image bg",
            );
            (bg, ext.width.max(1), ext.height.max(1))
        } else {
            let pixels = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
            let fmt = if (res.flags & SCENE_IMAGE_BGRA8) != 0 {
                wgpu::TextureFormat::Bgra8Unorm
            } else {
                wgpu::TextureFormat::Rgba8Unorm
            };
            let bg = image_cache.get_or_upload(
                device,
                queue,
                pipelines,
                frame_index,
                img.image_width.max(1),
                img.image_height.max(1),
                img.row_bytes.max(img.image_width * 4),
                fmt,
                pixels,
                nearest,
                counters,
            );
            (bg, img.image_width.max(1), img.image_height.max(1))
        };

        let t = mul_affine(img.transform, state.transform);
        let opacity = (img.opacity * state.opacity).clamp(0.0, 1.0);
        let u0 = img.source_rect.x / tex_w as f32;
        let v0 = img.source_rect.y / tex_h as f32;
        let u1 = (img.source_rect.x + img.source_rect.width) / tex_w as f32;
        let v1 = (img.source_rect.y + img.source_rect.height) / tex_h as f32;
        let dx0 = img.destination_rect.x;
        let dy0 = img.destination_rect.y;
        let dx1 = dx0 + img.destination_rect.width;
        let dy1 = dy0 + img.destination_rect.height;
        let corners = [[dx0, dy0], [dx1, dy0], [dx1, dy1], [dx0, dy1]];
        let uvs = [[u0, v0], [u1, v0], [u1, v1], [u0, v1]];
        let base = self.image_vertices.len() as u32;
        let first_index = self.image_indices.len() as u32;
        let mut acc = BoundsAccumulator::default();
        for k in 0..4 {
            let px = t.m11 * corners[k][0] + t.m21 * corners[k][1] + t.m31;
            let py = t.m12 * corners[k][0] + t.m22 * corners[k][1] + t.m32;
            acc.add(px, py);
            self.image_vertices.push(VectorVertex {
                position: [px, py],
                color: [opacity, 1.0, 0.0, opacity],
                texture_coordinate: uvs[k],
                brush_index: 0.0,
                shape_size: [0.0, 0.0],
                corner_radius: 0.0,
                stroke_thickness: 1.0,
                shape_type: 1.0,
            });
        }
        self.image_indices
            .extend_from_slice(&[base, base + 1, base + 2, base, base + 2, base + 3]);
        self.pending_span.push(SpanDraw::Image {
            first_index,
            index_count: 6,
            bind_group,
            scissor: state.scissor,
            bounds: acc.pixels(dpi_scale),
            premultiplied: (img.flags & SCENE_IMAGE_SOURCE_PREMULTIPLIED) != 0,
        });
        Ok(())
    }

    /// Level-ordered cross-family span batching (PR #513 + `docs/native/large-frames.md`).
    /// Assigns each draw its lowest valid depth level using `LevelGrid`, sorts by
    /// `(level << 3) | family`, gathers disjoint runs of the same family/scissor into
    /// contiguous GPU buffer slices, and emits minimal merged `EncodedDraw` calls.
    fn flush_span(&mut self, width: u32, height: u32) {
        if self.pending_span.is_empty() {
            return;
        }
        let draws_start = self.encoded_draws.len();

        // Fast path for tiny spans (<= 2 draws): no spatial grid needed.
        if self.pending_span.len() <= 2 {
            for draw in self.pending_span.drain(..) {
                let enc = match draw {
                    SpanDraw::SolidBox { first, count, opaque, scissor, .. } => {
                        EncodedDraw::SolidBox { first, count, opaque, scissor }
                    }
                    SpanDraw::Stroke { first, count, scissor, .. } => {
                        EncodedDraw::Stroke { first, count, scissor }
                    }
                    SpanDraw::UprightGlyph { first, count, scissor, .. } => {
                        EncodedDraw::UprightGlyph { first, count, scissor }
                    }
                    SpanDraw::ClipGlyph { first, count, scissor, .. } => {
                        EncodedDraw::ClipGlyph { first, count, scissor }
                    }
                    SpanDraw::AnalyticGeneral { first_index, index_count, scissor, .. } => {
                        EncodedDraw::AnalyticGeneral { first_index, index_count, scissor }
                    }
                    SpanDraw::Path { first_index, index_count, scissor, .. } => {
                        EncodedDraw::Path { first_index, index_count, scissor }
                    }
                    SpanDraw::Image { first_index, index_count, bind_group, scissor, premultiplied, .. } => {
                        EncodedDraw::Image { first_index, index_count, bind_group, scissor, premultiplied }
                    }
                };
                self.encoded_draws.push(enc);
            }
            let draws_end = self.encoded_draws.len();
            self.ops.push(CompiledOp::Span { draws_start, draws_end });
            return;
        }

        self.level_grid.reset(width, height);
        self.sorted_order.clear();
        self.sorted_order.reserve(self.pending_span.len());
        let mut any_reordered = false;
        let mut prev_sort_key = 0u64;

        for (i, draw) in self.pending_span.iter().enumerate() {
            let (family, bounds) = match draw {
                SpanDraw::SolidBox { opaque: true, bounds, .. } => (DrawFamily::SolidBoxOpaque, *bounds),
                SpanDraw::SolidBox { opaque: false, bounds, .. } => (DrawFamily::SolidBoxAlpha, *bounds),
                SpanDraw::Stroke { bounds, .. } => (DrawFamily::Stroke, *bounds),
                SpanDraw::UprightGlyph { bounds, .. } => (DrawFamily::UprightGlyph, *bounds),
                SpanDraw::ClipGlyph { bounds, .. } => (DrawFamily::ClipGlyph, *bounds),
                SpanDraw::AnalyticGeneral { bounds, .. } => (DrawFamily::AnalyticGeneral, *bounds),
                SpanDraw::Path { bounds, .. } => (DrawFamily::Path, *bounds),
                SpanDraw::Image { bounds, .. } => (DrawFamily::Image, *bounds),
            };
            let key = family as u32;
            let level = self.level_grid.level_of(bounds, key);
            self.level_grid.add(bounds, level, key);
            // Pack (level << 3) | family ahead of draw index (PR #513)!
            let sort_key = (u64::from(level) << 3) | u64::from(family as u8);
            if i > 0 && sort_key < prev_sort_key {
                any_reordered = true;
            }
            prev_sort_key = sort_key;
            self.sorted_order.push((sort_key, i));
        }

        if any_reordered {
            self.sorted_order.sort_by_key(|&(k, _)| k);
        }

        // Gather into contiguous batched buffers & merge adjacent same-family + same-scissor draws!
        for k in 0..self.sorted_order.len() {
            let (_, idx) = self.sorted_order[k];
            match &self.pending_span[idx] {
                SpanDraw::SolidBox { first, count, opaque, scissor, .. } => {
                    let first = *first;
                    let count = *count;
                    let opaque = *opaque;
                    let scissor = *scissor;
                    let dst_first = if any_reordered {
                        self.used_reordered_solid_boxes = true;
                        let out = self.batched_solid_boxes.len() as u32;
                        self.batched_solid_boxes
                            .extend_from_slice(&self.solid_boxes[first as usize..(first + count) as usize]);
                        out
                    } else {
                        first
                    };
                    if let Some(EncodedDraw::SolidBox {
                        first: rf,
                        count: rc,
                        opaque: ro,
                        scissor: rs,
                    }) = self.encoded_draws.last_mut()
                        && *ro == opaque
                        && *rs == scissor
                        && *rf + *rc == dst_first
                    {
                        *rc += count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::SolidBox {
                            first: dst_first,
                            count,
                            opaque,
                            scissor,
                        });
                    }
                }
                SpanDraw::Stroke { first, count, scissor, .. } => {
                    let first = *first;
                    let count = *count;
                    let scissor = *scissor;
                    let dst_first = if any_reordered {
                        self.used_reordered_strokes = true;
                        let out = self.batched_strokes.len() as u32;
                        self.batched_strokes
                            .extend_from_slice(&self.strokes[first as usize..(first + count) as usize]);
                        out
                    } else {
                        first
                    };
                    if let Some(EncodedDraw::Stroke {
                        first: rf,
                        count: rc,
                        scissor: rs,
                    }) = self.encoded_draws.last_mut()
                        && *rs == scissor
                        && *rf + *rc == dst_first
                    {
                        *rc += count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::Stroke {
                            first: dst_first,
                            count,
                            scissor,
                        });
                    }
                }
                SpanDraw::UprightGlyph { first, count, scissor, .. } => {
                    let first = *first;
                    let count = *count;
                    let scissor = *scissor;
                    let dst_first = if any_reordered {
                        self.used_reordered_upright_glyphs = true;
                        let out = self.batched_upright_glyphs.len() as u32;
                        self.batched_upright_glyphs.extend_from_slice(
                            &self.upright_glyphs[first as usize..(first + count) as usize],
                        );
                        out
                    } else {
                        first
                    };
                    if let Some(EncodedDraw::UprightGlyph {
                        first: rf,
                        count: rc,
                        scissor: rs,
                    }) = self.encoded_draws.last_mut()
                        && *rs == scissor
                        && *rf + *rc == dst_first
                    {
                        *rc += count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::UprightGlyph {
                            first: dst_first,
                            count,
                            scissor,
                        });
                    }
                }
                SpanDraw::ClipGlyph { first, count, scissor, .. } => {
                    let first = *first;
                    let count = *count;
                    let scissor = *scissor;
                    let dst_first = if any_reordered {
                        self.used_reordered_clip_glyphs = true;
                        let out = self.batched_clip_glyphs.len() as u32;
                        self.batched_clip_glyphs.extend_from_slice(
                            &self.clip_glyphs[first as usize..(first + count) as usize],
                        );
                        out
                    } else {
                        first
                    };
                    if let Some(EncodedDraw::ClipGlyph {
                        first: rf,
                        count: rc,
                        scissor: rs,
                    }) = self.encoded_draws.last_mut()
                        && *rs == scissor
                        && *rf + *rc == dst_first
                    {
                        *rc += count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::ClipGlyph {
                            first: dst_first,
                            count,
                            scissor,
                        });
                    }
                }
                SpanDraw::AnalyticGeneral { first_index, index_count, scissor, .. } => {
                    let first_index = *first_index;
                    let index_count = *index_count;
                    let scissor = *scissor;
                    let dst_first = if any_reordered {
                        self.used_reordered_vector_indices = true;
                        let out = self.batched_vector_indices.len() as u32;
                        self.batched_vector_indices.extend_from_slice(
                            &self.vector_indices[first_index as usize..(first_index + index_count) as usize],
                        );
                        out
                    } else {
                        first_index
                    };
                    if let Some(EncodedDraw::AnalyticGeneral {
                        first_index: rf,
                        index_count: rc,
                        scissor: rs,
                    }) = self.encoded_draws.last_mut()
                        && *rs == scissor
                        && *rf + *rc == dst_first
                    {
                        *rc += index_count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::AnalyticGeneral {
                            first_index: dst_first,
                            index_count,
                            scissor,
                        });
                    }
                }
                SpanDraw::Path { first_index, index_count, scissor, .. } => {
                    let first_index = *first_index;
                    let index_count = *index_count;
                    let scissor = *scissor;
                    let dst_first = if any_reordered {
                        self.used_reordered_path_indices = true;
                        let out = self.batched_path_indices.len() as u32;
                        self.batched_path_indices.extend_from_slice(
                            &self.path_indices[first_index as usize..(first_index + index_count) as usize],
                        );
                        out
                    } else {
                        first_index
                    };
                    if let Some(EncodedDraw::Path {
                        first_index: rf,
                        index_count: rc,
                        scissor: rs,
                    }) = self.encoded_draws.last_mut()
                        && *rs == scissor
                        && *rf + *rc == dst_first
                    {
                        *rc += index_count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::Path {
                            first_index: dst_first,
                            index_count,
                            scissor,
                        });
                    }
                }
                SpanDraw::Image {
                    first_index,
                    index_count,
                    bind_group,
                    scissor,
                    premultiplied,
                    ..
                } => {
                    self.encoded_draws.push(EncodedDraw::Image {
                        first_index: *first_index,
                        index_count: *index_count,
                        bind_group: bind_group.clone(),
                        scissor: *scissor,
                        premultiplied: *premultiplied,
                    });
                }
            }
        }
        self.pending_span.clear();
        let draws_end = self.encoded_draws.len();
        if draws_end > draws_start {
            self.ops.push(CompiledOp::Span { draws_start, draws_end });
        }
    }
}

#[inline]
fn mul_affine(local: wire::Affine2d, parent: wire::Affine2d) -> wire::Affine2d {
    wire::Affine2d {
        m11: local.m11 * parent.m11 + local.m12 * parent.m21,
        m12: local.m11 * parent.m12 + local.m12 * parent.m22,
        m21: local.m21 * parent.m11 + local.m22 * parent.m21,
        m22: local.m21 * parent.m12 + local.m22 * parent.m22,
        m31: local.m31 * parent.m11 + local.m32 * parent.m21 + parent.m31,
        m32: local.m31 * parent.m12 + local.m32 * parent.m22 + parent.m32,
    }
}

#[inline]
fn invert_affine(a: wire::Affine2d) -> Option<wire::Affine2d> {
    let det = f64::from(a.m11) * f64::from(a.m22) - f64::from(a.m12) * f64::from(a.m21);
    if !det.is_finite() || det.abs() <= 1.0e-12 {
        return None;
    }
    let inv = 1.0 / det;
    let m11 = (f64::from(a.m22) * inv) as f32;
    let m12 = (-f64::from(a.m12) * inv) as f32;
    let m21 = (-f64::from(a.m21) * inv) as f32;
    let m22 = (f64::from(a.m11) * inv) as f32;
    let m31 = -(a.m31 * m11 + a.m32 * m21);
    let m32 = -(a.m31 * m12 + a.m32 * m22);
    Some(wire::Affine2d {
        m11,
        m12,
        m21,
        m22,
        m31,
        m32,
    })
}

#[inline]
fn min_singular_scale(a: wire::Affine2d) -> f32 {
    let m11 = f64::from(a.m11);
    let m12 = f64::from(a.m12);
    let m21 = f64::from(a.m21);
    let m22 = f64::from(a.m22);
    let sum = m11 * m11 + m12 * m12 + m21 * m21 + m22 * m22;
    let det = m11 * m22 - m12 * m21;
    let disc = (sum * sum - 4.0 * det * det).max(0.0).sqrt();
    (((sum - disc) * 0.5).max(0.0).sqrt()) as f32
}

fn transform_clip_rect(
    rect: wire::ImageRect,
    t: wire::Affine2d,
    dpi_scale: f32,
    width: u32,
    height: u32,
) -> ScissorRect {
    let corners = [
        [rect.x, rect.y],
        [rect.x + rect.width, rect.y],
        [rect.x + rect.width, rect.y + rect.height],
        [rect.x, rect.y + rect.height],
    ];
    let mut min_x = f32::INFINITY;
    let mut min_y = f32::INFINITY;
    let mut max_x = f32::NEG_INFINITY;
    let mut max_y = f32::NEG_INFINITY;
    for [x, y] in corners {
        let px = (t.m11 * x + t.m21 * y + t.m31) * dpi_scale;
        let py = (t.m12 * x + t.m22 * y + t.m32) * dpi_scale;
        min_x = min_x.min(px);
        min_y = min_y.min(py);
        max_x = max_x.max(px);
        max_y = max_y.max(py);
    }
    let x0 = min_x.floor().clamp(0.0, width as f32) as u32;
    let y0 = min_y.floor().clamp(0.0, height as f32) as u32;
    let x1 = max_x.ceil().clamp(0.0, width as f32) as u32;
    let y1 = max_y.ceil().clamp(0.0, height as f32) as u32;
    ScissorRect {
        x: x0,
        y: y0,
        width: x1.saturating_sub(x0),
        height: y1.saturating_sub(y0),
    }
}

fn build_inline_clip_uniform(
    mask: wire::LayerMask,
    parent_transform: wire::Affine2d,
    dpi_scale: f32,
) -> GpuMaskSamplingUniforms {
    let combined = mul_affine(mask.transform, parent_transform);
    let phys_to_local = invert_affine(wire::Affine2d {
        m11: combined.m11 * dpi_scale,
        m12: combined.m12 * dpi_scale,
        m21: combined.m21 * dpi_scale,
        m22: combined.m22 * dpi_scale,
        m31: combined.m31 * dpi_scale,
        m32: combined.m32 * dpi_scale,
    })
    .unwrap_or(wire::Affine2d {
        m11: 1.0 / dpi_scale,
        m12: 0.0,
        m21: 0.0,
        m22: 1.0 / dpi_scale,
        m31: 0.0,
        m32: 0.0,
    });
    let axis_area = (mask.flags & SCENE_LAYER_MASK_AXIS_CLIP_AREA) != 0;
    GpuMaskSamplingUniforms {
        coordinate0: [phys_to_local.m11, phys_to_local.m21, phys_to_local.m31, 0.0],
        coordinate1: [phys_to_local.m12, phys_to_local.m22, phys_to_local.m32, 0.0],
        bounds: [
            mask.bounds.x,
            mask.bounds.y,
            mask.bounds.x + mask.bounds.width,
            mask.bounds.y + mask.bounds.height,
        ],
        corner_radii_x: mask.corner_radii_x,
        corner_radii_y: mask.corner_radii_y,
        options: [
            if axis_area { 2.0 } else { 1.0 },
            mask.opacity.clamp(0.0, 1.0),
            0.0,
            0.0,
        ],
    }
}

fn emit_general_analytic_quad(
    vertices: &mut Vec<VectorVertex>,
    indices: &mut Vec<u32>,
    p: wire::AnalyticPrimitive,
    t: wire::Affine2d,
    brush_index: f32,
    color: [f32; 4],
) {
    let hw = p.width * 0.5;
    let hh = p.height * 0.5;
    let min_scale = min_singular_scale(t).max(1.0e-4);
    let pad = if p.kind == PRIMITIVE_SHADOW {
        p.stroke_thickness.max(0.0) * 3.0 + AA_PADDING_PX / min_scale
    } else {
        p.stroke_thickness * 0.5 + AA_PADDING_PX / min_scale
    };
    let shape_type_base = match p.kind {
        PRIMITIVE_RECTANGLE => 0.0f32,
        PRIMITIVE_ELLIPSE => 1.0f32,
        PRIMITIVE_ROUNDED_RECTANGLE => 2.0f32,
        PRIMITIVE_SHADOW => 11.0f32,
        _ => 0.0f32,
    };
    let shape_type = if (p.flags & PRIMITIVE_FLAG_EDGE_ALIASED) != 0 {
        shape_type_base + 1000.0
    } else {
        shape_type_base
    };
    let cx = p.x + hw;
    let cy = p.y + hh;
    let ex = hw + pad;
    let ey = hh + pad;
    let local_corners = [[-ex, -ey], [ex, -ey], [ex, ey], [-ex, ey]];
    let base = vertices.len() as u32;
    for [lx, ly] in local_corners {
        let wx = cx + lx;
        let wy = cy + ly;
        let px = t.m11 * wx + t.m21 * wy + t.m31;
        let py = t.m12 * wx + t.m22 * wy + t.m32;
        vertices.push(VectorVertex {
            position: [px, py],
            color,
            texture_coordinate: [lx, ly],
            brush_index,
            shape_size: [p.width, p.height],
            corner_radius: p.corner_radius,
            stroke_thickness: p.stroke_thickness,
            shape_type,
        });
    }
    indices.extend_from_slice(&[base, base + 1, base + 2, base, base + 2, base + 3]);
}

#[allow(clippy::too_many_arguments)]
#[allow(clippy::too_many_arguments)]
fn emit_path_atlas_quad(
    vertices: &mut Vec<VectorVertex>,
    indices: &mut Vec<u32>,
    tile: AtlasTile,
    _atlas_size: u32,
    scale: f32,
    t: wire::Affine2d,
    brush_index: f32,
    color: [f32; 4],
) {
    // Vector.wgsl divides input.texCoord by textureDimensions(pathAtlasTexture), so pass texel coords!
    let u0 = tile.atlas_x as f32;
    let v0 = tile.atlas_y as f32;
    let u1 = (tile.atlas_x + tile.width) as f32;
    let v1 = (tile.atlas_y + tile.height) as f32;
    let lx0 = tile.x_start;
    let ly0 = tile.y_start;
    let lx1 = lx0 + tile.width as f32 / scale;
    let ly1 = ly0 + tile.height as f32 / scale;
    let corners = [[lx0, ly0], [lx1, ly0], [lx1, ly1], [lx0, ly1]];
    let uvs = [[u0, v0], [u1, v0], [u1, v1], [u0, v1]];
    let base = vertices.len() as u32;
    for k in 0..4 {
        let px = t.m11 * corners[k][0] + t.m21 * corners[k][1] + t.m31;
        let py = t.m12 * corners[k][0] + t.m22 * corners[k][1] + t.m32;
        vertices.push(VectorVertex {
            position: [px, py],
            color,
            texture_coordinate: uvs[k],
            brush_index,
            shape_size: [px, py],
            corner_radius: 1.0,
            stroke_thickness: 0.0,
            shape_type: 4.0, // Path atlas coverage shape type in Vector.wgsl
        });
    }
    indices.extend_from_slice(&[base, base + 1, base + 2, base, base + 2, base + 3]);
}

fn make_layer_quad(x0: f32, y0: f32, x1: f32, y1: f32, opacity: f32) -> [VectorVertex; 4] {
    let make = |x, y, u, v| VectorVertex {
        position: [x, y],
        color: [opacity, 1.0, 0.0, opacity],
        texture_coordinate: [u, v],
        brush_index: 0.0,
        shape_size: [0.0, 0.0],
        corner_radius: 0.0,
        stroke_thickness: 1.0,
        shape_type: 1.0,
    };
    [
        make(x0, y0, 0.0, 0.0),
        make(x1, y0, 1.0, 0.0),
        make(x1, y1, 1.0, 1.0),
        make(x0, y1, 0.0, 1.0),
    ]
}

/// Exact port of C++ `try_write_perspective_layer_triangles` (PR #512):
/// clips local layer quad `[0..w] x [0..h]` through 3x3 projective homography against
/// `w >= w_min`, encodes `Texture.wgsl` `projectiveQ = w_max / w` in `shape_type`, and
/// fan-triangulates into 0, 3, 6, or 9 vertices.
#[allow(clippy::too_many_arguments)]
fn write_perspective_layer_triangles(
    dst: &mut [VectorVertex; 9],
    local_width: f32,
    local_height: f32,
    dpi_scale: f32,
    page_width: u32,
    page_height: u32,
    p: &wire::PerspectiveComposite,
    opacity: f32,
) -> usize {
    if !local_width.is_finite()
        || !local_height.is_finite()
        || local_width <= 0.0
        || local_height <= 0.0
        || page_width == 0
        || page_height == 0
    {
        return 0;
    }
    let lx1 = f64::from(local_width);
    let ly1 = f64::from(local_height);
    let w_scale = f64::from(p.m33)
        .abs()
        .max(f64::from(p.m13).abs() * lx1)
        .max(f64::from(p.m23).abs() * ly1);
    if !w_scale.is_finite() || w_scale <= 0.0 {
        return 0;
    }
    let w_min = 1.0e-4 * w_scale;
    let u1 = (lx1 * f64::from(dpi_scale)) / f64::from(page_width);
    let v1 = (ly1 * f64::from(dpi_scale)) / f64::from(page_height);

    #[derive(Clone, Copy, Default)]
    struct HV {
        tx: f64,
        ty: f64,
        tw: f64,
        u: f64,
        v: f64,
    }
    let corner = |x: f64, y: f64, u: f64, v: f64| HV {
        tx: x * f64::from(p.m11) + y * f64::from(p.m21) + f64::from(p.m31),
        ty: x * f64::from(p.m12) + y * f64::from(p.m22) + f64::from(p.m32),
        tw: x * f64::from(p.m13) + y * f64::from(p.m23) + f64::from(p.m33),
        u,
        v,
    };
    let input = [
        corner(0.0, 0.0, 0.0, 0.0),
        corner(lx1, 0.0, u1, 0.0),
        corner(lx1, ly1, u1, v1),
        corner(0.0, ly1, 0.0, v1),
    ];
    let mut clipped = [HV::default(); 5];
    let mut clipped_count = 0usize;
    for i in 0..4 {
        let a = input[i];
        let b = input[(i + 1) % 4];
        let a_in = a.tw >= w_min;
        let b_in = b.tw >= w_min;
        if a_in && clipped_count < 5 {
            clipped[clipped_count] = a;
            clipped_count += 1;
        }
        if a_in != b_in && clipped_count < 5 {
            let denom = b.tw - a.tw;
            let t = if denom != 0.0 {
                ((w_min - a.tw) / denom).clamp(0.0, 1.0)
            } else {
                0.0
            };
            clipped[clipped_count] = HV {
                tx: a.tx + (b.tx - a.tx) * t,
                ty: a.ty + (b.ty - a.ty) * t,
                tw: w_min,
                u: a.u + (b.u - a.u) * t,
                v: a.v + (b.v - a.v) * t,
            };
            clipped_count += 1;
        }
    }
    if clipped_count < 3 {
        return 0;
    }
    let mut w_max = 0.0f64;
    for v in &clipped[..clipped_count] {
        w_max = w_max.max(v.tw);
    }
    let mut projected = [VectorVertex::zeroed(); 5];
    for i in 0..clipped_count {
        let s = clipped[i];
        let px = (s.tx / s.tw) as f32;
        let py = (s.ty / s.tw) as f32;
        let q = (w_max / s.tw) as f32;
        if !px.is_finite() || !py.is_finite() || !q.is_finite() || q <= 0.0 {
            return 0;
        }
        projected[i] = VectorVertex {
            position: [px, py],
            color: [opacity, 1.0, 0.0, opacity],
            texture_coordinate: [s.u as f32, s.v as f32],
            brush_index: 0.0,
            shape_size: [0.0, 0.0],
            corner_radius: 0.0,
            stroke_thickness: 1.0,
            shape_type: q,
        };
    }
    let mut out = 0usize;
    for i in 1..(clipped_count - 1) {
        dst[out] = projected[0];
        dst[out + 1] = projected[i];
        dst[out + 2] = projected[i + 1];
        out += 3;
    }
    out
}

#[inline]
fn map_stroke_cap(cap: u32) -> u32 {
    match cap {
        STROKE_CAP_SQUARE => 1,
        STROKE_CAP_ROUND => 2,
        _ => 0,
    }
}

fn hash_wire_segments(segments: &[wire::PathSegment]) -> u64 {
    let mut h = 0x9E37_79B9_7F4A_7C15u64;
    for s in segments {
        let w = u64::from(s.p0.x.to_bits())
            ^ (u64::from(s.p1.y.to_bits()) << 16)
            ^ u64::from(s.kind);
        h = (h ^ w).wrapping_mul(0xBF58_476D_1CE4_E5B9u64);
    }
    h ^ (segments.len() as u64)
}
