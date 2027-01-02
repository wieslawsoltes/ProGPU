//! Single-pass zero-allocation-after-warmup scene compiler with fast split pipelines,
//! inline analytic clip chains, monotone sparkline envelope thinning, 3x3 perspective layers,
//! and level-ordered cross-family span batching.

use super::{
    atlas::{
        AtlasTile, FastHashMap, GlyphAtlas, GlyphAtlasKey, ImageTextureCache, PathAtlas,
        build_texture_bind_group,
    },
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

const AA_PADDING_PX: f32 = 1.5;

/// Maximum number of pre-rendered group pages (`GROUPS_BEFORE_ROOT_PASS`, matching C++).
pub(crate) const MAX_GROUP_PAGES: usize = 4;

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
        let x1 = self
            .x
            .saturating_add(self.width)
            .min(other.x.saturating_add(other.width));
        let y1 = self
            .y
            .saturating_add(self.height)
            .min(other.y.saturating_add(other.height));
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

/// Draw family codes packed into `(level << 4) | family` for level-ordered sorting (PR #513/#517).
#[repr(u8)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum DrawFamily {
    SolidBoxOpaque = 0,
    SolidBoxAlpha = 1,
    Stroke = 2,
    MonotoneArea = 3,
    UprightGlyph = 4,
    ClipGlyph = 5,
    AnalyticGeneral = 6,
    Path = 7,
    Image = 8,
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
    MonotoneArea {
        first: u32,
        count: u32,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
    },
    UprightGlyph {
        first: u32,
        count: u32,
        atlas_page: u16,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
    },
    ClipGlyph {
        first: u32,
        count: u32,
        atlas_page: u16,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
    },
    AnalyticGeneral {
        first_index: u32,
        index_count: u32,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
        inline_clips: [u32; 4],
        inline_clip_count: u8,
        gradient_box_eligible: bool,
    },
    Path {
        first_index: u32,
        index_count: u32,
        atlas_page: u16,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
        inline_clips: [u32; 4],
        inline_clip_count: u8,
        solid_only: bool,
    },
    Image {
        first_index: u32,
        index_count: u32,
        bind_group: wgpu::BindGroup,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
        premultiplied: bool,
        uses_inline_clip: bool,
        inline_clips: [u32; 4],
        inline_clip_count: u8,
    },
    GroupPageComposite {
        page: u8,
        first_index: u32,
        index_count: u32,
        scissor: ScissorRect,
        bounds: Option<PixelBounds>,
        inline_clips: [u32; 4],
        inline_clip_count: u8,
    },
}

/// Ordered GPU effect applied to a materialized layer before compositing.
#[derive(Clone, Copy, Debug)]
pub(crate) enum CompiledLayerEffect {
    GaussianBlur {
        sigma_x: f32,
        sigma_y: f32,
    },
    BoxBlur {
        sigma_x: f32,
        sigma_y: f32,
    },
    DropShadow {
        sigma_x: f32,
        sigma_y: f32,
        offset_x: f32,
        offset_y: f32,
        color: [f32; 4],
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
        uniform_idx: u32,
        width: u32,
        height: u32,
        rel_origin_x: f32,
        rel_origin_y: f32,
        ignore_alpha: bool,
        init_from_background: bool,
        has_effect: bool,
    },
    /// Renders a vector/brush layer mask span into a temporary mask texture and composites
    /// it onto `layer_slots[slot]` with `blend_mode` (`BLEND_DST_IN` or `BLEND_DST_OUT`).
    ApplyLayerMaskSpan {
        slot: usize,
        width: u32,
        height: u32,
        uniform_idx: u32,
        draws_start: usize,
        draws_end: usize,
        blend_mode: u32,
    },
    PopLayer {
        slot: usize,
        rel_origin_x: f32,
        rel_origin_y: f32,
        width: u32,
        height: u32,
        opacity: f32,
        blend_mode: u32,
        first_vertex: u32,
        vertex_count: u32,
        custom_triangles: bool,
        scissor: ScissorRect,
        mask_clips: [u32; 4],
        mask_clip_count: u8,
        effects_start: usize,
        effects_end: usize,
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
    MonotoneArea {
        first: u32,
        count: u32,
        scissor: ScissorRect,
    },
    UprightGlyph {
        first: u32,
        count: u32,
        atlas_page: u16,
        scissor: ScissorRect,
    },
    ClipGlyph {
        first: u32,
        count: u32,
        atlas_page: u16,
        scissor: ScissorRect,
    },
    AnalyticGeneral {
        first_index: u32,
        index_count: u32,
        scissor: ScissorRect,
        inline_clips: [u32; 4],
        inline_clip_count: u8,
        gradient_box_eligible: bool,
    },
    Path {
        first_index: u32,
        index_count: u32,
        atlas_page: u16,
        scissor: ScissorRect,
        inline_clips: [u32; 4],
        inline_clip_count: u8,
        solid_only: bool,
    },
    Image {
        first_index: u32,
        index_count: u32,
        bind_group: wgpu::BindGroup,
        scissor: ScissorRect,
        premultiplied: bool,
        uses_inline_clip: bool,
        inline_clips: [u32; 4],
        inline_clip_count: u8,
    },
    GroupPageComposite {
        page: u8,
        first_index: u32,
        index_count: u32,
        scissor: ScissorRect,
        inline_clips: [u32; 4],
        inline_clip_count: u8,
    },
}

#[derive(Clone, Copy)]
struct StateEntry {
    transform: wire::Affine2d,
    opacity: f32,
    scissor: ScissorRect,
    inline_clips: [u32; 4],
    inline_clip_count: u8,
    mask_res: u32,
}

#[derive(Clone, Copy)]
enum ActiveLayerKind {
    PassThrough,
    GroupPage {
        page: usize,
        lx0: u32,
        ly0: u32,
        lw: u32,
        lh: u32,
        parent_group_page: Option<usize>,
    },
    DedicatedSlot {
        slot: usize,
        origin_x: f32,
        origin_y: f32,
        rel_origin_x: f32,
        rel_origin_y: f32,
        width: u32,
        height: u32,
        perspective_res: u32,
        push_op_idx: usize,
    },
}

#[derive(Clone, Copy)]
struct ActiveLayer {
    kind: ActiveLayerKind,
    layer: wire::Layer,
    saved_state_depth: usize,
    parent_scissor: ScissorRect,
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
    pub monotone_areas: Vec<GpuMonotoneAreaInstance>,
    pub upright_glyphs: Vec<GpuUprightGlyphInstance>,
    pub clip_glyphs: Vec<GpuGlyphInstance>,
    pub vector_vertices: Vec<VectorVertex>,
    pub vector_indices: Vec<u32>,
    pub path_vertices: Vec<VectorVertex>,
    pub path_indices: Vec<u32>,
    pub image_vertices: Vec<VectorVertex>,
    pub image_indices: Vec<u32>,
    pub layer_vertices: Vec<VectorVertex>,
    pub layer_uniforms: Vec<GpuUniforms>,
    pub layer_effects: Vec<CompiledLayerEffect>,

    // Gathered / level-batched GPU arrays (always populated across all spans)
    pub batched_solid_boxes: Vec<GpuSolidBoxInstance>,
    pub batched_strokes: Vec<GpuStrokeInstance>,
    pub batched_monotone_areas: Vec<GpuMonotoneAreaInstance>,
    pub batched_upright_glyphs: Vec<GpuUprightGlyphInstance>,
    pub batched_clip_glyphs: Vec<GpuGlyphInstance>,
    pub batched_vector_indices: Vec<u32>,
    pub batched_path_indices: Vec<u32>,
    pub batched_image_indices: Vec<u32>,

    // Pre-rendered group-page plan & spans (`GROUPS_BEFORE_ROOT_PASS`)
    pub group_page_count: usize,
    pub group_page_origin_x: u32,
    pub group_page_origin_y: u32,
    pub group_page_width: u32,
    pub group_page_height: u32,
    pub group_page_spans: [(usize, usize); MAX_GROUP_PAGES],
    group_page_pending: [Vec<SpanDraw>; MAX_GROUP_PAGES],
    group_plan_pages: Vec<u8>,
    active_group_page: Option<usize>,

    // Span batching & sorting scratch
    pending_span: Vec<SpanDraw>,
    sorted_order: Vec<(u64, usize)>,
    level_grid: LevelGrid,
    pub encoded_draws: Vec<EncodedDraw>,
    pub ops: Vec<CompiledOp>,

    // Brush/style/glyph lookup caches
    brush_table_map: FastHashMap<(u32, u32, u32), u32>,
    unit_brush_remap: Vec<u32>,
    unit_brush_res: u32,
    style_table_map: FastHashMap<(u32, u32, u32), u32>,
    inline_clip_dedup: FastHashMap<[u32; 24], u32>,
    inline_clip_chain_dedup: FastHashMap<([u32; 4], u8), u32>,
    glyph_key_tile_res: u32,
    glyph_key_tile_binary: bool,
    glyph_key_tile_cache: Vec<Option<Option<AtlasTile>>>,
    seg_scratch: Vec<wire::PathSegment>,

    // Stacks & scratch
    state_stack: Vec<StateEntry>,
    layer_stack: Vec<ActiveLayer>,
    dedicated_layer_depth: usize,
    stroke_envelope_pts: Vec<[f32; 2]>,
    monotone_poly_scratch: Vec<[f32; 2]>,
    monotone_chain_scratch: Vec<[f32; 2]>,
    pub max_layer_slots: usize,
    pub uses_destination_sampling: bool,
    pub has_inline_clips: bool,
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
            monotone_areas: Vec::with_capacity(512),
            upright_glyphs: Vec::with_capacity(4096),
            clip_glyphs: Vec::with_capacity(512),
            vector_vertices: Vec::with_capacity(2048),
            vector_indices: Vec::with_capacity(3072),
            path_vertices: Vec::with_capacity(1024),
            path_indices: Vec::with_capacity(1536),
            image_vertices: Vec::with_capacity(256),
            image_indices: Vec::with_capacity(384),
            layer_vertices: Vec::with_capacity(128),
            layer_uniforms: Vec::with_capacity(16),
            layer_effects: Vec::with_capacity(16),
            batched_solid_boxes: Vec::with_capacity(2048),
            batched_strokes: Vec::with_capacity(1024),
            batched_monotone_areas: Vec::with_capacity(512),
            batched_upright_glyphs: Vec::with_capacity(4096),
            batched_clip_glyphs: Vec::with_capacity(512),
            batched_vector_indices: Vec::with_capacity(3072),
            batched_path_indices: Vec::with_capacity(1536),
            batched_image_indices: Vec::with_capacity(384),
            group_page_count: 0,
            group_page_origin_x: 0,
            group_page_origin_y: 0,
            group_page_width: 0,
            group_page_height: 0,
            group_page_spans: [(0, 0); MAX_GROUP_PAGES],
            group_page_pending: std::array::from_fn(|_| Vec::new()),
            group_plan_pages: Vec::new(),
            active_group_page: None,
            pending_span: Vec::with_capacity(512),
            sorted_order: Vec::with_capacity(512),
            level_grid: LevelGrid::default(),
            encoded_draws: Vec::with_capacity(512),
            ops: Vec::with_capacity(64),
            brush_table_map: FastHashMap::with_capacity_and_hasher(256, Default::default()),
            unit_brush_remap: Vec::with_capacity(256),
            unit_brush_res: SCENE_NO_INDEX,
            style_table_map: FastHashMap::with_capacity_and_hasher(64, Default::default()),
            inline_clip_dedup: FastHashMap::with_capacity_and_hasher(64, Default::default()),
            inline_clip_chain_dedup: FastHashMap::with_capacity_and_hasher(32, Default::default()),
            glyph_key_tile_res: SCENE_NO_INDEX,
            glyph_key_tile_binary: false,
            glyph_key_tile_cache: Vec::with_capacity(256),
            seg_scratch: Vec::with_capacity(64),
            state_stack: Vec::with_capacity(64),
            layer_stack: Vec::with_capacity(16),
            dedicated_layer_depth: 0,
            stroke_envelope_pts: Vec::with_capacity(256),
            monotone_poly_scratch: Vec::with_capacity(128),
            monotone_chain_scratch: Vec::with_capacity(128),
            max_layer_slots: 0,
            uses_destination_sampling: false,
            has_inline_clips: false,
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
        self.monotone_areas.clear();
        self.upright_glyphs.clear();
        self.clip_glyphs.clear();
        self.vector_vertices.clear();
        self.vector_indices.clear();
        self.path_vertices.clear();
        self.path_indices.clear();
        self.image_vertices.clear();
        self.image_indices.clear();
        self.layer_vertices.clear();
        self.layer_uniforms.clear();
        self.layer_effects.clear();
        self.batched_solid_boxes.clear();
        self.batched_strokes.clear();
        self.batched_monotone_areas.clear();
        self.batched_upright_glyphs.clear();
        self.batched_clip_glyphs.clear();
        self.batched_vector_indices.clear();
        self.batched_path_indices.clear();
        self.batched_image_indices.clear();
        self.group_page_count = 0;
        self.group_page_origin_x = 0;
        self.group_page_origin_y = 0;
        self.group_page_width = 0;
        self.group_page_height = 0;
        self.group_page_spans = [(0, 0); MAX_GROUP_PAGES];
        for v in &mut self.group_page_pending {
            v.clear();
        }
        self.group_plan_pages.clear();
        self.active_group_page = None;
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
        self.glyph_key_tile_res = SCENE_NO_INDEX;
        self.glyph_key_tile_cache.clear();
        self.state_stack.clear();
        self.layer_stack.clear();
        self.dedicated_layer_depth = 0;
        self.max_layer_slots = 0;
        self.uses_destination_sampling = false;
        self.has_inline_clips = false;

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
        self.stop_bytes
            .resize(soff + wire::GradientStop::WIRE_SIZE, 0);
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

    #[inline]
    fn push_span_draw(&mut self, draw: SpanDraw) {
        if let Some(page) = self.active_group_page {
            self.group_page_pending[page].push(draw);
        } else {
            self.pending_span.push(draw);
        }
    }

    #[inline]
    fn current_dedicated_origin(&self) -> (f32, f32) {
        for active in self.layer_stack.iter().rev() {
            if let ActiveLayerKind::DedicatedSlot {
                origin_x, origin_y, ..
            } = active.kind
            {
                return (origin_x, origin_y);
            }
        }
        (0.0, 0.0)
    }

    #[inline]
    fn current_target_extent(&self, root_w: u32, root_h: u32) -> (u32, u32) {
        if self.active_group_page.is_some() {
            return (self.group_page_width, self.group_page_height);
        }
        for active in self.layer_stack.iter().rev() {
            if let ActiveLayerKind::DedicatedSlot { width, height, .. } = active.kind {
                return (width, height);
            }
        }
        (root_w, root_h)
    }

    fn shift_inline_clip_for_origin(&mut self, clip_idx: u32, ox: f32, oy: f32) -> u32 {
        if clip_idx == 0 || (ox == 0.0 && oy == 0.0) {
            return clip_idx;
        }
        let mut u = self.inline_clips[clip_idx as usize];
        u.coordinate0[2] += u.coordinate0[0] * ox + u.coordinate0[1] * oy;
        u.coordinate1[2] += u.coordinate1[0] * ox + u.coordinate1[1] * oy;
        let key: [u32; 24] = bytemuck::cast(u);
        if let Some(&existing) = self.inline_clip_dedup.get(&key) {
            return existing;
        }
        let next_idx = self.inline_clips.len() as u32;
        self.inline_clips.push(u);
        self.inline_clip_dedup.insert(key, next_idx);
        next_idx
    }

    /// Plans pre-rendered group pages (`GROUPS_BEFORE_ROOT_PASS`, matching C++
    /// `build_group_page_plan`) so non-overlapping plain opacity/isolation layers render
    /// in 1-4 pre-passes instead of breaking the root render pass on every layer.
    fn plan_group_pages(
        &mut self,
        stream: BorrowedStream<'_>,
        root_scissor: ScissorRect,
        dpi_scale: f32,
    ) {
        let cmd_count = stream.command_count();
        let mut push_count = 0usize;
        for i in 0..cmd_count {
            if let Some(cmd) = stream.command(i)
                && cmd.kind == SCENE_COMMAND_PUSH_LAYER
            {
                push_count += 1;
            }
        }
        if push_count == 0 || root_scissor.width == 0 || root_scissor.height == 0 {
            return;
        }

        #[derive(Clone, Copy)]
        struct PlanNode {
            push_ordinal: usize,
            rect: ScissorRect,
            parent: isize,
            root: isize,
            page: usize,
            pure: bool,
        }

        let mut nodes: Vec<PlanNode> = Vec::with_capacity(push_count);
        let mut scope_node: Vec<Option<usize>> = Vec::with_capacity(32);
        let mut open_nodes: Vec<usize> = Vec::with_capacity(16);
        let mut push_ordinal = 0usize;

        for i in 0..cmd_count {
            let Some(cmd) = stream.command(i) else {
                break;
            };
            match cmd.kind {
                SCENE_COMMAND_PUSH_LAYER => {
                    let ord = push_ordinal;
                    push_ordinal += 1;
                    let layer = stream
                        .command_payload(cmd)
                        .and_then(wire::Layer::read)
                        .unwrap_or_default();
                    if !layer_requires_materialization(&layer) {
                        scope_node.push(None);
                        continue;
                    }
                    let parent_idx = open_nodes.last().copied();
                    let parent_rect = parent_idx.map(|pi| nodes[pi].rect).unwrap_or(root_scissor);
                    let rect = if (layer.flags & SCENE_LAYER_BOUNDS) != 0
                        && layer.bounds.width > 0.0
                        && layer.bounds.height > 0.0
                    {
                        let x0 = (layer.bounds.x * dpi_scale).floor().max(0.0) as u32;
                        let y0 = (layer.bounds.y * dpi_scale).floor().max(0.0) as u32;
                        let x1 = ((layer.bounds.x + layer.bounds.width) * dpi_scale)
                            .ceil()
                            .max(0.0) as u32;
                        let y1 = ((layer.bounds.y + layer.bounds.height) * dpi_scale)
                            .ceil()
                            .max(0.0) as u32;
                        ScissorRect {
                            x: x0,
                            y: y0,
                            width: x1.saturating_sub(x0),
                            height: y1.saturating_sub(y0),
                        }
                        .intersect(parent_rect)
                        .unwrap_or_default()
                    } else {
                        parent_rect
                    };
                    let parent_pure = parent_idx.map(|pi| nodes[pi].pure).unwrap_or(true);
                    let pure = parent_pure
                        && is_plain_group_page_layer(&layer)
                        && rect.width > 0
                        && rect.height > 0;
                    let node_idx = nodes.len();
                    nodes.push(PlanNode {
                        push_ordinal: ord,
                        rect,
                        parent: parent_idx.map(|pi| pi as isize).unwrap_or(-1),
                        root: -1,
                        page: 0,
                        pure,
                    });
                    scope_node.push(Some(node_idx));
                    open_nodes.push(node_idx);
                }
                SCENE_COMMAND_POP_LAYER => {
                    if let Some(Some(node_idx)) = scope_node.pop() {
                        open_nodes.pop();
                        let closed = nodes[node_idx];
                        if !closed.pure && closed.parent >= 0 {
                            nodes[closed.parent as usize].pure = false;
                        }
                    }
                }
                kind => {
                    if let Some(&open_idx) = open_nodes.last() {
                        if !is_plain_group_page_command(kind) {
                            nodes[open_idx].pure = false;
                        } else if cmd.state_index != SCENE_NO_INDEX
                            && let Some(sres) = stream.resource(cmd.state_index)
                            && let Some(spay) = stream.resource_payload(sres)
                            && let Some(st) = wire::State::read(spay)
                            && (st.flags & SCENE_STATE_MASK) != 0
                            && st.mask_resource_index != SCENE_NO_INDEX
                            && let Some(mres) = stream.resource(st.mask_resource_index)
                            && let Some(mpay) = stream.resource_payload(mres)
                            && mpay.len() >= 8
                        {
                            let mkind = u32::from_le_bytes([mpay[4], mpay[5], mpay[6], mpay[7]]);
                            if mkind != SCENE_LAYER_MASK_ROUNDED_RECTANGLE
                                && mkind != SCENE_LAYER_MASK_ANALYTIC_CHAIN
                            {
                                nodes[open_idx].pure = false;
                            }
                        }
                    }
                }
            }
        }

        if nodes.is_empty() {
            return;
        }

        // Assign non-overlapping pure layers (and pure nested subtrees) to pages 0..MAX_GROUP_PAGES.
        let mut page_rects: [Vec<ScissorRect>; MAX_GROUP_PAGES] =
            std::array::from_fn(|_| Vec::new());
        let mut failed = vec![false; nodes.len()];
        for idx in 0..nodes.len() {
            if !nodes[idx].pure {
                continue;
            }
            let parent = nodes[idx].parent;
            let nested = parent >= 0 && nodes[parent as usize].pure;
            let root = if nested {
                nodes[parent as usize].root
            } else {
                idx as isize
            };
            nodes[idx].root = root;
            if failed[root as usize] {
                continue;
            }
            let min_page = if nested {
                nodes[parent as usize].page + 1
            } else {
                0
            };
            let rect = nodes[idx].rect;
            let mut placed = false;
            for (p, rects) in page_rects.iter_mut().enumerate().skip(min_page) {
                let overlaps = rects.iter().any(|r| {
                    rect.x < r.x + r.width
                        && r.x < rect.x + rect.width
                        && rect.y < r.y + r.height
                        && r.y < rect.y + rect.height
                });
                if !overlaps {
                    rects.push(rect);
                    nodes[idx].page = p;
                    placed = true;
                    break;
                }
            }
            if !placed {
                failed[root as usize] = true;
            }
        }

        self.group_plan_pages.clear();
        self.group_plan_pages.resize(push_count, 0);
        let mut page_count = 0usize;
        for node in &nodes {
            if node.pure && node.root >= 0 && !failed[node.root as usize] {
                self.group_plan_pages[node.push_ordinal] = (node.page + 1) as u8;
                page_count = page_count.max(node.page + 1);
            }
        }
        if page_count > 0 {
            self.group_page_count = page_count;
            self.group_page_origin_x = root_scissor.x;
            self.group_page_origin_y = root_scissor.y;
            self.group_page_width = root_scissor.width.max(1);
            self.group_page_height = root_scissor.height.max(1);
        }
    }

    #[allow(clippy::too_many_arguments)]
    pub fn compile(
        &mut self,
        stream: BorrowedStream<'_>,
        width: u32,
        height: u32,
        dpi_scale: f32,
        damage_rect: Option<ScissorRect>,
        band_preculled: bool,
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
        let full_root = ScissorRect {
            x: 0,
            y: 0,
            width,
            height,
        };
        let root_scissor = match damage_rect {
            Some(d) => full_root.intersect(d).unwrap_or_default(),
            None => full_root,
        };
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
            mask_res: SCENE_NO_INDEX,
        });

        self.plan_group_pages(stream, root_scissor, dpi_scale);

        self.compile_stream_commands(
            stream,
            width,
            height,
            dpi_scale,
            damage_rect,
            band_preculled,
            frame_index,
            device,
            queue,
            encoder,
            pipelines,
            glyph_atlas,
            path_atlas,
            image_cache,
            outline_registry,
            external_images,
            counters,
        )?;

        let (final_tw, final_th) = self.current_target_extent(width, height);
        self.flush_span(final_tw, final_th);

        // Flush pre-rendered group page spans (each becomes 1 level-sorted, merged pre-pass!).
        let page_count = self.group_page_count;
        let pw = self.group_page_width;
        let ph = self.group_page_height;
        for p in 0..page_count {
            if !self.group_page_pending[p].is_empty() {
                let mut draws = std::mem::take(&mut self.group_page_pending[p]);
                let range = self.flush_span_slice(&mut draws, pw, ph);
                self.group_page_spans[p] = range;
                draws.clear();
                self.group_page_pending[p] = draws;
            }
        }
        Ok(())
    }

    /// Compiles an entire retained `GroupTree` in hierarchy order, honoring each node's
    /// `transform`, `clip`, and isolated `opacity` properties in a single pass/submit!
    #[allow(clippy::too_many_arguments)]
    pub fn compile_group_tree(
        &mut self,
        tree: &super::stream::GroupTree,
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
        let full_root = ScissorRect {
            x: 0,
            y: 0,
            width,
            height,
        };
        let root_scissor = match damage_rect {
            Some(d) => full_root.intersect(d).unwrap_or_default(),
            None => full_root,
        };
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
            mask_res: SCENE_NO_INDEX,
        });

        for &root_id in &tree.root_children {
            self.compile_group_node(
                tree,
                root_id,
                width,
                height,
                dpi_scale,
                damage_rect,
                frame_index,
                device,
                queue,
                encoder,
                pipelines,
                glyph_atlas,
                path_atlas,
                image_cache,
                outline_registry,
                external_images,
                counters,
            )?;
        }

        let (final_tw, final_th) = self.current_target_extent(width, height);
        self.flush_span(final_tw, final_th);
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn compile_group_node(
        &mut self,
        tree: &super::stream::GroupTree,
        group_id: u64,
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
        let Some(node) = tree.nodes.get(&group_id) else {
            return Ok(());
        };
        let props = node.properties;
        let opacity = if (props.mask & GROUP_PROPERTY_OPACITY) != 0 {
            props.opacity.clamp(0.0, 1.0)
        } else {
            1.0
        };
        if opacity <= 0.0 {
            return Ok(());
        }

        let saved_state_depth = self.state_stack.len();
        let parent_state = *self.state_stack.last().ok_or(Error::InvalidInput)?;
        let (target_w, target_h) = self.current_target_extent(width, height);

        let mut next_state = parent_state;
        if (props.mask & GROUP_PROPERTY_TRANSFORM) != 0 {
            next_state.transform = mul_affine(props.transform, parent_state.transform);
        }
        if (props.mask & GROUP_PROPERTY_CLIP) != 0 && props.clip_kind != GROUP_CLIP_NONE {
            let clip_rect = props.clip_rect;
            let clip_px = transform_clip_rect(
                clip_rect,
                next_state.transform,
                dpi_scale,
                target_w,
                target_h,
            );
            next_state.scissor = next_state.scissor.intersect(clip_px).unwrap_or_default();
            let axis_aligned = next_state.transform.m12 == 0.0 && next_state.transform.m21 == 0.0;
            let need_inline = props.clip_kind == GROUP_CLIP_ROUNDED_RECTANGLE || !axis_aligned;
            if need_inline && (next_state.inline_clip_count as usize) < 4 {
                let (rx, ry) = if props.clip_kind == GROUP_CLIP_ROUNDED_RECTANGLE {
                    (props.clip_radius_x.max(0.0), props.clip_radius_y.max(0.0))
                } else {
                    (0.0, 0.0)
                };
                let mask = wire::LayerMask {
                    struct_size: wire::LayerMask::WIRE_SIZE as u32,
                    kind: SCENE_LAYER_MASK_ROUNDED_RECTANGLE,
                    flags: 0,
                    reserved: 0,
                    bounds: clip_rect,
                    transform: wire::Affine2d {
                        m11: 1.0,
                        m12: 0.0,
                        m21: 0.0,
                        m22: 1.0,
                        m31: 0.0,
                        m32: 0.0,
                    },
                    corner_radii_x: [rx; 4],
                    corner_radii_y: [ry; 4],
                    opacity: 1.0,
                    reserved0: 0,
                    reserved1: 0,
                    reserved2: 0,
                };
                let clip_u = build_inline_clip_uniform(mask, next_state.transform, dpi_scale);
                let idx = self.intern_inline_clip(clip_u);
                next_state.inline_clips[next_state.inline_clip_count as usize] = idx;
                next_state.inline_clip_count += 1;
            }
        }
        if next_state.scissor.width == 0 || next_state.scissor.height == 0 {
            return Ok(());
        }

        // Isolate group opacity in a dedicated layer slot if opacity < 1.0!
        let isolated = if opacity < 1.0 {
            self.flush_span(target_w, target_h);
            let slot = self.dedicated_layer_depth;
            self.dedicated_layer_depth += 1;
            self.max_layer_slots = self.max_layer_slots.max(self.dedicated_layer_depth);
            let lw = next_state.scissor.width.max(1);
            let lh = next_state.scissor.height.max(1);
            let ox_px = next_state.scissor.x as f32;
            let oy_px = next_state.scissor.y as f32;
            let (parent_ox, parent_oy) = self.current_dedicated_origin();
            let uniform_idx = self.layer_uniforms.len() as u32;
            self.layer_uniforms
                .push(GpuUniforms::ortho(lw, lh, dpi_scale, [0.0, 0.0], true));
            let push_op_idx = self.ops.len();
            self.ops.push(CompiledOp::PushLayer {
                slot,
                uniform_idx,
                width: lw,
                height: lh,
                rel_origin_x: ox_px,
                rel_origin_y: oy_px,
                ignore_alpha: false,
                init_from_background: false,
                has_effect: false,
            });
            let inv_dpi = 1.0 / dpi_scale.max(1.0e-4);
            // Shift child coordinates into the isolated slot's origin and shift inline clips!
            let mut slot_state = next_state;
            slot_state.transform.m31 -= ox_px * inv_dpi;
            slot_state.transform.m32 -= oy_px * inv_dpi;
            slot_state.scissor = ScissorRect {
                x: 0,
                y: 0,
                width: lw,
                height: lh,
            };
            slot_state.inline_clips = [0; 4];
            slot_state.inline_clip_count = 0;
            self.layer_stack.push(ActiveLayer {
                kind: ActiveLayerKind::DedicatedSlot {
                    slot,
                    width: lw,
                    height: lh,
                    origin_x: parent_ox + ox_px,
                    origin_y: parent_oy + oy_px,
                    rel_origin_x: ox_px,
                    rel_origin_y: oy_px,
                    perspective_res: SCENE_NO_INDEX,
                    push_op_idx,
                },
                layer: wire::Layer::default(),
                saved_state_depth,
                parent_scissor: next_state.scissor,
                composite_state_res: SCENE_NO_INDEX,
            });
            self.state_stack.push(slot_state);
            Some((
                slot,
                lw,
                lh,
                parent_ox + ox_px,
                parent_oy + oy_px,
                ox_px,
                oy_px,
                next_state.scissor,
                next_state.inline_clips,
                next_state.inline_clip_count,
            ))
        } else {
            self.state_stack.push(next_state);
            None
        };

        if !node.content.is_empty() {
            self.brush_table_map.clear();
            self.style_table_map.clear();
            self.unit_brush_res = SCENE_NO_INDEX;
            self.unit_brush_remap.clear();
            self.glyph_key_tile_res = SCENE_NO_INDEX;
            self.glyph_key_tile_cache.clear();
            let parsed = BorrowedStream::parse(&node.content)?;
            let frag_state_depth = self.state_stack.len();
            let frag_layer_depth = self.layer_stack.len();
            self.compile_stream_commands(
                parsed,
                width,
                height,
                dpi_scale,
                damage_rect,
                false,
                frame_index,
                device,
                queue,
                encoder,
                pipelines,
                glyph_atlas,
                path_atlas,
                image_cache,
                outline_registry,
                external_images,
                counters,
            )?;
            self.state_stack.truncate(frag_state_depth);
            self.layer_stack.truncate(frag_layer_depth);
        }

        for &child_id in &node.children {
            self.compile_group_node(
                tree,
                child_id,
                width,
                height,
                dpi_scale,
                damage_rect,
                frame_index,
                device,
                queue,
                encoder,
                pipelines,
                glyph_atlas,
                path_atlas,
                image_cache,
                outline_registry,
                external_images,
                counters,
            )?;
        }

        if let Some((
            slot,
            lw,
            lh,
            _origin_x,
            _origin_y,
            rel_origin_x,
            rel_origin_y,
            comp_scissor,
            mask_clips,
            mask_clip_count,
        )) = isolated
        {
            self.flush_span(lw, lh);
            self.layer_stack.pop();
            self.dedicated_layer_depth = self.dedicated_layer_depth.saturating_sub(1);
            let inv_dpi = 1.0 / dpi_scale.max(1.0e-4);
            let x0 = rel_origin_x * inv_dpi;
            let y0 = rel_origin_y * inv_dpi;
            let x1 = (rel_origin_x + lw as f32) * inv_dpi;
            let y1 = (rel_origin_y + lh as f32) * inv_dpi;
            let first_vertex = self.layer_vertices.len() as u32;
            self.layer_vertices
                .extend_from_slice(&make_layer_quad(x0, y0, x1, y1, opacity));
            self.ops.push(CompiledOp::PopLayer {
                slot,
                rel_origin_x,
                rel_origin_y,
                width: lw,
                height: lh,
                opacity,
                blend_mode: BLEND_SRC_OVER,
                first_vertex,
                vertex_count: 4,
                custom_triangles: false,
                scissor: comp_scissor,
                mask_clips,
                mask_clip_count,
                effects_start: 0,
                effects_end: 0,
            });
        }

        self.state_stack.truncate(saved_state_depth);
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn compile_stream_commands(
        &mut self,
        stream: BorrowedStream<'_>,
        width: u32,
        height: u32,
        dpi_scale: f32,
        damage_rect: Option<ScissorRect>,
        band_preculled: bool,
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
        let identity = wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: 0.0,
            m32: 0.0,
        };
        // Hardware scissor clamping is already enforced via `root_scissor = full_root.intersect(damage_rect)`.
        // When `band_preculled` is set, skip redundant per-command bounding-box culling checks.
        let band_cull_active = damage_rect.is_some() && !band_preculled;
        let cmd_count = stream.command_count();
        let mut skipped_layer_depth: u32 = 0;
        let mut push_layer_ordinal: usize = 0;
        for cmd_idx in 0..cmd_count {
            let cmd = stream.command(cmd_idx).ok_or(Error::InvalidInput)?;
            if skipped_layer_depth > 0 {
                match cmd.kind {
                    SCENE_COMMAND_PUSH_LAYER => {
                        push_layer_ordinal += 1;
                        skipped_layer_depth += 1;
                    }
                    SCENE_COMMAND_POP_LAYER => skipped_layer_depth -= 1,
                    _ => {}
                }
                continue;
            }
            match cmd.kind {
                SCENE_COMMAND_CLEAR_TARGET => {
                    let (target_w, target_h) = self.current_target_extent(width, height);
                    self.flush_span(target_w, target_h);
                    if let Some(payload) = stream.command_payload(cmd)
                        && let Some(c) = wire::Color::read(payload)
                    {
                        let state = self.resolve_draw_state(
                            stream,
                            cmd.state_index,
                            dpi_scale,
                            target_w,
                            target_h,
                        )?;
                        let premul = [c.r * c.a, c.g * c.a, c.b * c.a, c.a];
                        let full_target = state.scissor.x == 0
                            && state.scissor.y == 0
                            && state.scissor.width >= target_w
                            && state.scissor.height >= target_h
                            && state.inline_clip_count == 0;
                        if full_target {
                            self.ops.push(CompiledOp::ClearTarget { color: premul });
                        } else if state.scissor.width > 0 && state.scissor.height > 0 {
                            let inv_dpi = 1.0 / dpi_scale.max(1.0e-6);
                            let hw = (state.scissor.width as f32) * 0.5 * inv_dpi;
                            let hh = (state.scissor.height as f32) * 0.5 * inv_dpi;
                            let cx = (state.scissor.x as f32) * inv_dpi + hw;
                            let cy = (state.scissor.y as f32) * inv_dpi + hh;
                            let clip_packed = self.pack_inline_clips(&state);
                            let first = self.solid_boxes.len() as u32;
                            self.solid_boxes.push(GpuSolidBoxInstance {
                                center_half: [cx, cy, hw, hh],
                                axes: [1.0, 0.0, 0.0, 1.0],
                                color: premul,
                                radii_packed: [0, 0],
                                params_packed: 0,
                                clip_flags: clip_packed,
                            });
                            let bounds = Some(PixelBounds {
                                x0: state.scissor.x as i32,
                                y0: state.scissor.y as i32,
                                x1: (state.scissor.x + state.scissor.width) as i32,
                                y1: (state.scissor.y + state.scissor.height) as i32,
                            });
                            self.push_span_draw(SpanDraw::SolidBox {
                                first,
                                count: 1,
                                opaque: state.inline_clip_count == 0,
                                scissor: state.scissor,
                                bounds,
                            });
                            self.flush_span(target_w, target_h);
                        }
                    }
                }
                SCENE_COMMAND_SAVE => {
                    let parent = *self.state_stack.last().ok_or(Error::InvalidInput)?;
                    let (target_w, target_h) = self.current_target_extent(width, height);
                    let next = self.apply_state_resource(
                        stream,
                        cmd.state_index,
                        parent,
                        dpi_scale,
                        target_w,
                        target_h,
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
                    let ord = push_layer_ordinal;
                    push_layer_ordinal += 1;
                    let payload = stream.command_payload(cmd).ok_or(Error::InvalidInput)?;
                    let layer = wire::Layer::read(payload).ok_or(Error::InvalidInput)?;
                    let parent_state = *self.state_stack.last().ok_or(Error::InvalidInput)?;
                    let saved_state_depth = self.state_stack.len();

                    // Non-materialized pass-through layer: no offscreen pass needed!
                    if !layer_requires_materialization(&layer) {
                        let mut next_scissor = parent_state.scissor;
                        if (layer.flags & SCENE_LAYER_BOUNDS) != 0
                            && layer.bounds.width > 0.0
                            && layer.bounds.height > 0.0
                        {
                            let (off_x, off_y) = if self.active_group_page.is_some() {
                                (
                                    self.group_page_origin_x as f32,
                                    self.group_page_origin_y as f32,
                                )
                            } else {
                                (0.0, 0.0)
                            };
                            let (tw, th) = self.current_target_extent(width, height);
                            let x0 = ((layer.bounds.x * dpi_scale).floor() - off_x)
                                .clamp(0.0, tw as f32) as u32;
                            let y0 = ((layer.bounds.y * dpi_scale).floor() - off_y)
                                .clamp(0.0, th as f32) as u32;
                            let x1 = (((layer.bounds.x + layer.bounds.width) * dpi_scale).ceil()
                                - off_x)
                                .clamp(0.0, tw as f32) as u32;
                            let y1 = (((layer.bounds.y + layer.bounds.height) * dpi_scale).ceil()
                                - off_y)
                                .clamp(0.0, th as f32) as u32;
                            next_scissor = next_scissor
                                .intersect(ScissorRect {
                                    x: x0,
                                    y: y0,
                                    width: x1.saturating_sub(x0),
                                    height: y1.saturating_sub(y0),
                                })
                                .unwrap_or_default();
                        }
                        self.state_stack.push(StateEntry {
                            scissor: next_scissor,
                            ..parent_state
                        });
                        self.layer_stack.push(ActiveLayer {
                            kind: ActiveLayerKind::PassThrough,
                            layer,
                            saved_state_depth,
                            parent_scissor: parent_state.scissor,
                            composite_state_res: SCENE_NO_INDEX,
                        });
                        continue;
                    }

                    // Fast path: pre-rendered group page (`GROUPS_BEFORE_ROOT_PASS`)!
                    let planned_page = self.group_plan_pages.get(ord).copied().unwrap_or(0);
                    if planned_page != 0 {
                        let page = (planned_page - 1) as usize;
                        let page_ox = self.group_page_origin_x;
                        let page_oy = self.group_page_origin_y;
                        let page_w = self.group_page_width;
                        let page_h = self.group_page_height;
                        let parent_group_page = self.active_group_page;

                        let parent_root_rect = if parent_group_page.is_some() {
                            ScissorRect {
                                x: parent_state.scissor.x.saturating_add(page_ox),
                                y: parent_state.scissor.y.saturating_add(page_oy),
                                width: parent_state.scissor.width,
                                height: parent_state.scissor.height,
                            }
                        } else {
                            parent_state.scissor
                        };
                        let layer_root_rect = if (layer.flags & SCENE_LAYER_BOUNDS) != 0
                            && layer.bounds.width > 0.0
                            && layer.bounds.height > 0.0
                        {
                            let x0 = (layer.bounds.x * dpi_scale).floor().max(0.0) as u32;
                            let y0 = (layer.bounds.y * dpi_scale).floor().max(0.0) as u32;
                            let x1 = ((layer.bounds.x + layer.bounds.width) * dpi_scale)
                                .ceil()
                                .max(0.0) as u32;
                            let y1 = ((layer.bounds.y + layer.bounds.height) * dpi_scale)
                                .ceil()
                                .max(0.0) as u32;
                            ScissorRect {
                                x: x0,
                                y: y0,
                                width: x1.saturating_sub(x0),
                                height: y1.saturating_sub(y0),
                            }
                            .intersect(parent_root_rect)
                            .unwrap_or_default()
                        } else {
                            parent_root_rect
                        };
                        let page_bounds_root = ScissorRect {
                            x: page_ox,
                            y: page_oy,
                            width: page_w,
                            height: page_h,
                        };
                        let clipped = layer_root_rect
                            .intersect(page_bounds_root)
                            .unwrap_or_default();
                        if clipped.width == 0 || clipped.height == 0 {
                            skipped_layer_depth = 1;
                            continue;
                        }
                        let mut child_transform = parent_state.transform;
                        let mut child_inline_clips = parent_state.inline_clips;
                        let child_inline_clip_count = parent_state.inline_clip_count;
                        if parent_group_page.is_none() {
                            child_transform.m31 -= (page_ox as f32) / dpi_scale;
                            child_transform.m32 -= (page_oy as f32) / dpi_scale;
                            if child_inline_clip_count > 0 && (page_ox != 0 || page_oy != 0) {
                                for clip in child_inline_clips
                                    .iter_mut()
                                    .take(child_inline_clip_count as usize)
                                {
                                    *clip = self.shift_inline_clip_for_origin(
                                        *clip,
                                        page_ox as f32,
                                        page_oy as f32,
                                    );
                                }
                            }
                        }
                        let page_local_scissor = ScissorRect {
                            x: clipped.x - page_ox,
                            y: clipped.y - page_oy,
                            width: clipped.width,
                            height: clipped.height,
                        };
                        self.state_stack.push(StateEntry {
                            transform: child_transform,
                            opacity: 1.0,
                            scissor: page_local_scissor,
                            inline_clips: child_inline_clips,
                            inline_clip_count: child_inline_clip_count,
                            mask_res: SCENE_NO_INDEX,
                        });
                        self.layer_stack.push(ActiveLayer {
                            kind: ActiveLayerKind::GroupPage {
                                page,
                                lx0: clipped.x,
                                ly0: clipped.y,
                                lw: clipped.width,
                                lh: clipped.height,
                                parent_group_page,
                            },
                            layer,
                            saved_state_depth,
                            parent_scissor: parent_state.scissor,
                            composite_state_res: if (layer.flags & SCENE_LAYER_COMPOSITE_STATE) != 0
                            {
                                layer.reserved0
                            } else {
                                SCENE_NO_INDEX
                            },
                        });
                        self.active_group_page = Some(page);
                        continue;
                    }

                    // Dedicated offscreen LayerSlot path (effects, perspective, advanced blend,
                    // init_from_background, ignore_alpha, or >MAX_GROUP_PAGES overlap).
                    let perspective = (layer.flags & SCENE_LAYER_PERSPECTIVE) != 0;
                    let init_bg = (layer.flags & SCENE_LAYER_INITIALIZE_FROM_BACKGROUND) != 0;
                    let has_effect = layer.effect_resource_index != SCENE_NO_INDEX;
                    if let Some(dmg) = damage_rect
                        && self.dedicated_layer_depth == 0
                        && !perspective
                        && !init_bg
                        && !has_effect
                        && (layer.flags & SCENE_LAYER_BOUNDS) != 0
                        && layer.bounds.width > 0.0
                        && layer.bounds.height > 0.0
                    {
                        let lx0 = (layer.bounds.x * dpi_scale).floor();
                        let ly0 = (layer.bounds.y * dpi_scale).floor();
                        let lx1 = ((layer.bounds.x + layer.bounds.width) * dpi_scale).ceil();
                        let ly1 = ((layer.bounds.y + layer.bounds.height) * dpi_scale).ceil();
                        if lx1 <= dmg.x as f32
                            || lx0 >= (dmg.x + dmg.width) as f32
                            || ly1 <= dmg.y as f32
                            || ly0 >= (dmg.y + dmg.height) as f32
                        {
                            skipped_layer_depth = 1;
                            continue;
                        }
                    }
                    let (cur_tw, cur_th) = self.current_target_extent(width, height);
                    self.flush_span(cur_tw, cur_th);
                    let slot = self.dedicated_layer_depth;
                    self.dedicated_layer_depth += 1;
                    self.max_layer_slots = self.max_layer_slots.max(self.dedicated_layer_depth);
                    if slot == 0 && (needs_advanced_blend(layer.blend_mode) || init_bg) {
                        self.uses_destination_sampling = true;
                    }
                    let (lw, lh, ox, oy) = if perspective {
                        let pw = (layer.bounds.width * dpi_scale).ceil().clamp(1.0, 16384.0) as u32;
                        let ph =
                            (layer.bounds.height * dpi_scale).ceil().clamp(1.0, 16384.0) as u32;
                        (pw, ph, 0.0f32, 0.0f32)
                    } else if (layer.flags & SCENE_LAYER_BOUNDS) != 0
                        && layer.bounds.width > 0.0
                        && layer.bounds.height > 0.0
                    {
                        let mut x0 = (layer.bounds.x * dpi_scale).floor().max(0.0);
                        let mut y0 = (layer.bounds.y * dpi_scale).floor().max(0.0);
                        let mut x1 = ((layer.bounds.x + layer.bounds.width) * dpi_scale)
                            .ceil()
                            .min(width as f32);
                        let mut y1 = ((layer.bounds.y + layer.bounds.height) * dpi_scale)
                            .ceil()
                            .min(height as f32);
                        if let Some(dmg) = damage_rect
                            && slot == 0
                            && !init_bg
                            && !has_effect
                        {
                            x0 = x0.max(dmg.x as f32);
                            y0 = y0.max(dmg.y as f32);
                            x1 = x1.min((dmg.x + dmg.width) as f32);
                            y1 = y1.min((dmg.y + dmg.height) as f32);
                        }
                        if x1 <= x0 || y1 <= y0 {
                            self.dedicated_layer_depth -= 1;
                            skipped_layer_depth = 1;
                            continue;
                        }
                        let pw = ((x1 - x0).max(1.0) as u32).min(width.max(1));
                        let ph = ((y1 - y0).max(1.0) as u32).min(height.max(1));
                        (pw, ph, x0, y0)
                    } else if let Some(dmg) = damage_rect
                        && slot == 0
                        && !init_bg
                        && !has_effect
                    {
                        (
                            dmg.width.max(1),
                            dmg.height.max(1),
                            dmg.x as f32,
                            dmg.y as f32,
                        )
                    } else {
                        (width.max(1), height.max(1), 0.0, 0.0)
                    };

                    let (parent_ox, parent_oy) = self.current_dedicated_origin();
                    let rel_ox = if perspective { 0.0 } else { ox - parent_ox };
                    let rel_oy = if perspective { 0.0 } else { oy - parent_oy };
                    let layer_scissor = ScissorRect {
                        x: 0,
                        y: 0,
                        width: lw,
                        height: lh,
                    };
                    let mut child_transform = parent_state.transform;
                    if !perspective {
                        child_transform.m31 -= rel_ox / dpi_scale;
                        child_transform.m32 -= rel_oy / dpi_scale;
                    } else {
                        child_transform = identity;
                    }
                    self.state_stack.push(StateEntry {
                        transform: child_transform,
                        opacity: 1.0,
                        scissor: layer_scissor,
                        inline_clips: [0; 4],
                        inline_clip_count: 0,
                        mask_res: SCENE_NO_INDEX,
                    });
                    let uniform_idx = self.layer_uniforms.len() as u32;
                    self.layer_uniforms.push(GpuUniforms::ortho(
                        lw,
                        lh,
                        dpi_scale,
                        [0.0, 0.0],
                        true,
                    ));
                    let push_op_idx = self.ops.len();
                    self.layer_stack.push(ActiveLayer {
                        kind: ActiveLayerKind::DedicatedSlot {
                            slot,
                            origin_x: ox,
                            origin_y: oy,
                            rel_origin_x: rel_ox,
                            rel_origin_y: rel_oy,
                            width: lw,
                            height: lh,
                            perspective_res: if perspective {
                                layer.reserved1
                            } else {
                                SCENE_NO_INDEX
                            },
                            push_op_idx,
                        },
                        layer,
                        saved_state_depth,
                        parent_scissor: parent_state.scissor,
                        composite_state_res: if (layer.flags & SCENE_LAYER_COMPOSITE_STATE) != 0 {
                            layer.reserved0
                        } else {
                            SCENE_NO_INDEX
                        },
                    });
                    self.ops.push(CompiledOp::PushLayer {
                        slot,
                        uniform_idx,
                        width: lw,
                        height: lh,
                        rel_origin_x: rel_ox,
                        rel_origin_y: rel_oy,
                        ignore_alpha: (layer.flags & SCENE_LAYER_IGNORE_ALPHA) != 0,
                        init_from_background: init_bg,
                        has_effect,
                    });
                }
                SCENE_COMMAND_POP_LAYER => {
                    let active = self.layer_stack.pop().ok_or(Error::InvalidInput)?;
                    match active.kind {
                        ActiveLayerKind::PassThrough => {
                            self.state_stack.truncate(active.saved_state_depth);
                        }
                        ActiveLayerKind::GroupPage {
                            page,
                            lx0,
                            ly0,
                            lw,
                            lh,
                            parent_group_page,
                        } => {
                            self.state_stack.truncate(active.saved_state_depth);
                            self.active_group_page = parent_group_page;
                            let parent_state =
                                *self.state_stack.last().ok_or(Error::InvalidInput)?;
                            let (parent_tw, parent_th) = self.current_target_extent(width, height);
                            let composite_state = if active.composite_state_res != SCENE_NO_INDEX {
                                self.apply_state_resource(
                                    stream,
                                    active.composite_state_res,
                                    parent_state,
                                    dpi_scale,
                                    parent_tw,
                                    parent_th,
                                )?
                            } else {
                                StateEntry {
                                    scissor: active.parent_scissor,
                                    ..parent_state
                                }
                            };
                            let composite_scissor = composite_state.scissor;
                            let opacity =
                                (active.layer.opacity * composite_state.opacity).clamp(0.0, 1.0);
                            if opacity > 0.0
                                && composite_scissor.width > 0
                                && composite_scissor.height > 0
                            {
                                let page_ox = self.group_page_origin_x as f32;
                                let page_oy = self.group_page_origin_y as f32;
                                let inv_pw = 1.0 / (self.group_page_width as f32);
                                let inv_ph = 1.0 / (self.group_page_height as f32);
                                let (dst_ox, dst_oy) = if parent_group_page.is_some() {
                                    (page_ox, page_oy)
                                } else {
                                    (0.0, 0.0)
                                };
                                let inv_dpi = 1.0 / dpi_scale;
                                let x0 = (lx0 as f32 - dst_ox) * inv_dpi;
                                let y0 = (ly0 as f32 - dst_oy) * inv_dpi;
                                let x1 = ((lx0 + lw) as f32 - dst_ox) * inv_dpi;
                                let y1 = ((ly0 + lh) as f32 - dst_oy) * inv_dpi;
                                let u0 = (lx0 as f32 - page_ox) * inv_pw;
                                let v0 = (ly0 as f32 - page_oy) * inv_ph;
                                let u1 = ((lx0 + lw) as f32 - page_ox) * inv_pw;
                                let v1 = ((ly0 + lh) as f32 - page_oy) * inv_ph;
                                let base = self.image_vertices.len() as u32;
                                let first_index = self.image_indices.len() as u32;
                                let make_v = |x, y, u, v| VectorVertex {
                                    position: [x, y],
                                    color: [opacity, 1.0, 0.0, opacity],
                                    texture_coordinate: [u, v],
                                    brush_index: 0.0,
                                    shape_size: [0.0, 0.0],
                                    corner_radius: 0.0,
                                    stroke_thickness: 0.0,
                                    shape_type: 1.0,
                                };
                                self.image_vertices.extend_from_slice(&[
                                    make_v(x0, y0, u0, v0),
                                    make_v(x1, y0, u1, v0),
                                    make_v(x1, y1, u1, v1),
                                    make_v(x0, y1, u0, v1),
                                ]);
                                self.image_indices.extend_from_slice(&[
                                    base,
                                    base + 1,
                                    base + 2,
                                    base,
                                    base + 2,
                                    base + 3,
                                ]);
                                let bx0 = (lx0 as f32 - dst_ox) as i32;
                                let by0 = (ly0 as f32 - dst_oy) as i32;
                                let bounds = Some(PixelBounds {
                                    x0: bx0,
                                    y0: by0,
                                    x1: bx0 + lw as i32,
                                    y1: by0 + lh as i32,
                                });
                                self.push_span_draw(SpanDraw::GroupPageComposite {
                                    page: page as u8,
                                    first_index,
                                    index_count: 6,
                                    scissor: composite_scissor,
                                    bounds,
                                    inline_clips: [0; 4],
                                    inline_clip_count: 0,
                                });
                            }
                        }
                        ActiveLayerKind::DedicatedSlot {
                            slot,
                            origin_x,
                            origin_y,
                            rel_origin_x,
                            rel_origin_y,
                            width: active_w,
                            height: active_h,
                            perspective_res,
                            push_op_idx,
                        } => {
                            self.dedicated_layer_depth =
                                self.dedicated_layer_depth.saturating_sub(1);
                            self.flush_span(active_w, active_h);
                            self.state_stack.truncate(active.saved_state_depth);
                            let parent_state =
                                *self.state_stack.last().ok_or(Error::InvalidInput)?;
                            let (parent_tw, parent_th) = self.current_target_extent(width, height);
                            let (parent_ox, parent_oy) = self.current_dedicated_origin();
                            let composite_state = if active.composite_state_res != SCENE_NO_INDEX {
                                self.apply_state_resource(
                                    stream,
                                    active.composite_state_res,
                                    parent_state,
                                    dpi_scale,
                                    parent_tw,
                                    parent_th,
                                )?
                            } else {
                                StateEntry {
                                    scissor: active.parent_scissor,
                                    ..parent_state
                                }
                            };
                            let composite_scissor = composite_state.scissor;

                            // Apply layer mask resource (vector clip chain, brush mask, or analytic mask).
                            let mut mask_clips = composite_state.inline_clips;
                            let mut mask_clip_count = composite_state.inline_clip_count;
                            if active.layer.mask_resource_index != SCENE_NO_INDEX {
                                self.compile_layer_mask(
                                    stream,
                                    active.layer.mask_resource_index,
                                    slot,
                                    active_w,
                                    active_h,
                                    origin_x,
                                    origin_y,
                                    parent_ox,
                                    parent_oy,
                                    dpi_scale,
                                    device,
                                    encoder,
                                    pipelines,
                                    path_atlas,
                                    &mut mask_clips,
                                    &mut mask_clip_count,
                                )?;
                            }

                            // Extract ordered group effect chain (Gaussian blur / Box blur / Drop shadow).
                            let effects_start = self.layer_effects.len();
                            if active.layer.effect_resource_index != SCENE_NO_INDEX
                                && let Some(eres) =
                                    stream.resource(active.layer.effect_resource_index)
                                && let Some(epay) = stream.resource_payload(eres)
                                && let Some(chain) = wire::EffectChain::read(epay)
                                && let Some(aux) = stream.resource_auxiliary(eres)
                            {
                                for ei in 0..chain.effect_count as usize {
                                    let Some(off) = ei.checked_mul(wire::GroupEffect::WIRE_SIZE)
                                    else {
                                        break;
                                    };
                                    let Some(slice) = aux.get(off..) else {
                                        break;
                                    };
                                    if let Some(eff) = wire::GroupEffect::read(slice) {
                                        match eff.kind {
                                            GROUP_EFFECT_GAUSSIAN_BLUR => {
                                                self.layer_effects.push(
                                                    CompiledLayerEffect::GaussianBlur {
                                                        sigma_x: eff.sigma_x,
                                                        sigma_y: eff.sigma_y,
                                                    },
                                                );
                                            }
                                            GROUP_EFFECT_BOX_BLUR => {
                                                self.layer_effects.push(
                                                    CompiledLayerEffect::BoxBlur {
                                                        sigma_x: eff.sigma_x,
                                                        sigma_y: eff.sigma_y,
                                                    },
                                                );
                                            }
                                            GROUP_EFFECT_DROP_SHADOW => {
                                                self.layer_effects.push(
                                                    CompiledLayerEffect::DropShadow {
                                                        sigma_x: eff.sigma_x,
                                                        sigma_y: eff.sigma_y,
                                                        offset_x: eff.offset_x,
                                                        offset_y: eff.offset_y,
                                                        color: [
                                                            eff.color_r,
                                                            eff.color_g,
                                                            eff.color_b,
                                                            eff.color_a,
                                                        ],
                                                    },
                                                );
                                            }
                                            _ => {}
                                        }
                                    }
                                }
                            }
                            let effects_end = self.layer_effects.len();
                            if effects_end > effects_start
                                && let CompiledOp::PushLayer { has_effect, .. } =
                                    &mut self.ops[push_op_idx]
                            {
                                *has_effect = true;
                            }

                            let opacity =
                                (active.layer.opacity * composite_state.opacity).clamp(0.0, 1.0);
                            let first_vertex = self.layer_vertices.len() as u32;
                            let (vertex_count, custom_triangles) =
                                if perspective_res != SCENE_NO_INDEX {
                                    let pres = stream
                                        .resource(perspective_res)
                                        .ok_or(Error::InvalidInput)?;
                                    let ppay =
                                        stream.resource_payload(pres).ok_or(Error::InvalidInput)?;
                                    let persp = wire::PerspectiveComposite::read(ppay)
                                        .ok_or(Error::InvalidInput)?;
                                    let mut tris = [VectorVertex::zeroed(); 9];
                                    let n = write_perspective_layer_triangles(
                                        &mut tris,
                                        active.layer.bounds.width,
                                        active.layer.bounds.height,
                                        dpi_scale,
                                        active_w,
                                        active_h,
                                        &persp,
                                        opacity,
                                    );
                                    self.layer_vertices.extend_from_slice(&tris[..n]);
                                    (n as u32, true)
                                } else {
                                    let x0 = rel_origin_x / dpi_scale;
                                    let y0 = rel_origin_y / dpi_scale;
                                    let x1 = (rel_origin_x + active_w as f32) / dpi_scale;
                                    let y1 = (rel_origin_y + active_h as f32) / dpi_scale;
                                    let quad = make_layer_quad(x0, y0, x1, y1, opacity);
                                    self.layer_vertices.extend_from_slice(&quad);
                                    (4, false)
                                };

                            self.ops.push(CompiledOp::PopLayer {
                                slot,
                                rel_origin_x,
                                rel_origin_y,
                                width: active_w,
                                height: active_h,
                                opacity,
                                blend_mode: active.layer.blend_mode,
                                first_vertex,
                                vertex_count,
                                custom_triangles,
                                scissor: composite_scissor,
                                mask_clips,
                                mask_clip_count,
                                effects_start,
                                effects_end,
                            });
                        }
                    }
                }
                SCENE_COMMAND_DRAW_ANALYTIC => {
                    let (target_w, target_h) = self.current_target_extent(width, height);
                    let state = self.resolve_draw_state(
                        stream,
                        cmd.state_index,
                        dpi_scale,
                        target_w,
                        target_h,
                    )?;
                    if state.scissor.width == 0
                        || state.scissor.height == 0
                        || state.opacity <= 0.0
                        || (band_cull_active && cmd_culled_by_scissor(cmd, &state, dpi_scale))
                    {
                        continue;
                    }
                    let mask_slot =
                        self.begin_state_mask_layer(&state, target_w, target_h, dpi_scale);
                    self.compile_analytic_draw(stream, cmd, state, dpi_scale, band_cull_active)?;
                    if let Some(slot) = mask_slot {
                        self.end_state_mask_layer(
                            stream, &state, slot, target_w, target_h, dpi_scale, device, encoder,
                            pipelines, path_atlas,
                        )?;
                    }
                }
                SCENE_COMMAND_DRAW_STROKE_BATCH => {
                    let (target_w, target_h) = self.current_target_extent(width, height);
                    let state = self.resolve_draw_state(
                        stream,
                        cmd.state_index,
                        dpi_scale,
                        target_w,
                        target_h,
                    )?;
                    if state.scissor.width == 0
                        || state.scissor.height == 0
                        || state.opacity <= 0.0
                        || (band_cull_active && cmd_culled_by_scissor(cmd, &state, dpi_scale))
                    {
                        continue;
                    }
                    let mask_slot =
                        self.begin_state_mask_layer(&state, target_w, target_h, dpi_scale);
                    self.compile_stroke_draw(stream, cmd, state, dpi_scale, band_cull_active)?;
                    if let Some(slot) = mask_slot {
                        self.end_state_mask_layer(
                            stream, &state, slot, target_w, target_h, dpi_scale, device, encoder,
                            pipelines, path_atlas,
                        )?;
                    }
                }
                SCENE_COMMAND_DRAW_PATH => {
                    let (target_w, target_h) = self.current_target_extent(width, height);
                    let state = self.resolve_draw_state(
                        stream,
                        cmd.state_index,
                        dpi_scale,
                        target_w,
                        target_h,
                    )?;
                    if state.scissor.width == 0
                        || state.scissor.height == 0
                        || state.opacity <= 0.0
                        || (band_cull_active && cmd_culled_by_scissor(cmd, &state, dpi_scale))
                    {
                        continue;
                    }
                    let mask_slot =
                        self.begin_state_mask_layer(&state, target_w, target_h, dpi_scale);
                    self.compile_path_draw(
                        stream,
                        cmd,
                        state,
                        dpi_scale,
                        band_cull_active,
                        device,
                        encoder,
                        pipelines,
                        path_atlas,
                    )?;
                    if let Some(slot) = mask_slot {
                        self.end_state_mask_layer(
                            stream, &state, slot, target_w, target_h, dpi_scale, device, encoder,
                            pipelines, path_atlas,
                        )?;
                    }
                }
                SCENE_COMMAND_DRAW_GLYPH_RUN => {
                    let (target_w, target_h) = self.current_target_extent(width, height);
                    let state = self.resolve_draw_state(
                        stream,
                        cmd.state_index,
                        dpi_scale,
                        target_w,
                        target_h,
                    )?;
                    if state.scissor.width == 0
                        || state.scissor.height == 0
                        || state.opacity <= 0.0
                        || (band_cull_active && cmd_culled_by_scissor(cmd, &state, dpi_scale))
                    {
                        continue;
                    }
                    let mask_slot =
                        self.begin_state_mask_layer(&state, target_w, target_h, dpi_scale);
                    self.compile_glyph_draw(
                        stream,
                        cmd,
                        state,
                        dpi_scale,
                        frame_index,
                        band_cull_active,
                        device,
                        queue,
                        encoder,
                        pipelines,
                        glyph_atlas,
                        image_cache,
                        outline_registry,
                        counters,
                    )?;
                    if let Some(slot) = mask_slot {
                        self.end_state_mask_layer(
                            stream, &state, slot, target_w, target_h, dpi_scale, device, encoder,
                            pipelines, path_atlas,
                        )?;
                    }
                }
                SCENE_COMMAND_DRAW_RGB_GLYPH_RUN => {
                    let (target_w, target_h) = self.current_target_extent(width, height);
                    let state = self.resolve_draw_state(
                        stream,
                        cmd.state_index,
                        dpi_scale,
                        target_w,
                        target_h,
                    )?;
                    if state.scissor.width == 0
                        || state.scissor.height == 0
                        || state.opacity <= 0.0
                        || (band_cull_active && cmd_culled_by_scissor(cmd, &state, dpi_scale))
                    {
                        continue;
                    }
                    let mask_slot =
                        self.begin_state_mask_layer(&state, target_w, target_h, dpi_scale);
                    self.compile_rgb_glyph_draw(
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
                    if let Some(slot) = mask_slot {
                        self.end_state_mask_layer(
                            stream, &state, slot, target_w, target_h, dpi_scale, device, encoder,
                            pipelines, path_atlas,
                        )?;
                    }
                }
                SCENE_COMMAND_DRAW_IMAGE => {
                    let (target_w, target_h) = self.current_target_extent(width, height);
                    let state = self.resolve_draw_state(
                        stream,
                        cmd.state_index,
                        dpi_scale,
                        target_w,
                        target_h,
                    )?;
                    if state.scissor.width == 0
                        || state.scissor.height == 0
                        || state.opacity <= 0.0
                        || (band_cull_active && cmd_culled_by_scissor(cmd, &state, dpi_scale))
                    {
                        continue;
                    }
                    let mask_slot =
                        self.begin_state_mask_layer(&state, target_w, target_h, dpi_scale);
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
                    if let Some(slot) = mask_slot {
                        self.end_state_mask_layer(
                            stream, &state, slot, target_w, target_h, dpi_scale, device, encoder,
                            pipelines, path_atlas,
                        )?;
                    }
                }
                _ => {
                    // Other optional/specialized commands can be handled cleanly without crashing.
                }
            }
        }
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
            let clip_px =
                transform_clip_rect(st.clip_rect, parent.transform, dpi_scale, width, height);
            scissor = scissor.intersect(clip_px).unwrap_or_default();
        }
        let mut inline_clips = parent.inline_clips;
        let mut inline_clip_count = parent.inline_clip_count;
        let mut mask_res = parent.mask_res;
        if (st.flags & SCENE_STATE_MASK) != 0
            && st.mask_resource_index != SCENE_NO_INDEX
            && let Some(mres) = stream.resource(st.mask_resource_index)
            && let Some(mpay) = stream.resource_payload(mres)
            && mpay.len() >= 8
        {
            let kind = u32::from_le_bytes([mpay[4], mpay[5], mpay[6], mpay[7]]);
            match kind {
                SCENE_LAYER_MASK_ROUNDED_RECTANGLE => {
                    if let Some(mask) = wire::LayerMask::read(mpay) {
                        let clip_u = build_inline_clip_uniform(mask, parent.transform, dpi_scale);
                        if (inline_clip_count as usize) < 4 {
                            let idx = self.intern_inline_clip(clip_u);
                            inline_clips[inline_clip_count as usize] = idx;
                            inline_clip_count += 1;
                        }
                    }
                }
                SCENE_LAYER_MASK_ANALYTIC_CHAIN => {
                    if let Some(chain) = wire::LayerMaskChain::read(mpay) {
                        let count = (chain.mask_count as usize).min(4);
                        for m in &chain.masks[..count] {
                            if (inline_clip_count as usize) < 4 {
                                let clip_u =
                                    build_inline_clip_uniform(*m, parent.transform, dpi_scale);
                                let idx = self.intern_inline_clip(clip_u);
                                inline_clips[inline_clip_count as usize] = idx;
                                inline_clip_count += 1;
                            }
                        }
                    }
                }
                SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN | SCENE_LAYER_MASK_BRUSH => {
                    mask_res = st.mask_resource_index;
                }
                _ => {}
            }
        }
        Ok(StateEntry {
            transform,
            opacity,
            scissor,
            inline_clips,
            inline_clip_count,
            mask_res,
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
        if brush.kind == SCENE_BRUSH_PERLIN_NOISE {
            // Perlin noise stores octave count in `stop_count` and optional 512-entry lookup table in aux.
            let table_len = if brush.color_interpolation_mode != 0 {
                SCENE_PERLIN_TABLE_RECORDS as usize
            } else {
                0
            };
            if table_len > 0
                && let Some(aux) = stream.resource_auxiliary(res)
            {
                let packed_stop_off =
                    (self.stop_bytes.len() / wire::GradientStop::WIRE_SIZE) as u32;
                let byte_off =
                    (brush.stop_offset as usize).saturating_mul(wire::GradientStop::WIRE_SIZE);
                let byte_len = table_len.saturating_mul(wire::GradientStop::WIRE_SIZE);
                if let Some(slice) = aux.get(byte_off..byte_off + byte_len) {
                    self.stop_bytes.extend_from_slice(slice);
                }
                brush.stop_offset = packed_stop_off;
            }
        } else if brush.kind != SCENE_BRUSH_SOLID && brush.kind != SCENE_BRUSH_TILE_PATTERN {
            // Tile pattern stores its 64-bit 8x8 hatch bitmask in stop_offset/stop_count — never overwrite it!
            let stop_count = brush.stop_count;
            if stop_count > 0
                && let Some(aux) = stream.resource_auxiliary(res)
            {
                let packed_stop_off =
                    (self.stop_bytes.len() / wire::GradientStop::WIRE_SIZE) as u32;
                for s in 0..stop_count as usize {
                    let soff = (brush.stop_offset as usize + s) * wire::GradientStop::WIRE_SIZE;
                    if let Some(slice) = aux.get(soff..soff + wire::GradientStop::WIRE_SIZE) {
                        self.stop_bytes.extend_from_slice(slice);
                    }
                }
                brush.stop_offset = packed_stop_off;
            }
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
        let key = (style_res_idx, local_idx, state_opacity.to_bits());
        if let Some(&packed) = self.style_table_map.get(&key) {
            return Ok((packed, self.text_style_transfers[packed as usize]));
        }
        let res = stream.resource(style_res_idx).ok_or(Error::InvalidInput)?;
        let payload = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
        let off = (local_idx as usize)
            .checked_mul(wire::TextStyle::WIRE_SIZE)
            .ok_or(Error::InvalidInput)?;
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
        self.style_table_map.insert(key, packed);
        Ok((packed, st.coverage_transfer))
    }

    /// Compiles a layer's `mask_resource_index` (analytic rounded-rect/chain, vector clip chain,
    /// or brush opacity mask) into either analytic `mask_clips` or `ApplyLayerMaskSpan` ops.
    fn begin_state_mask_layer(
        &mut self,
        state: &StateEntry,
        target_w: u32,
        target_h: u32,
        dpi_scale: f32,
    ) -> Option<usize> {
        if state.mask_res == SCENE_NO_INDEX || self.active_group_page.is_some() {
            return None;
        }
        self.flush_span(target_w, target_h);
        let slot = self.dedicated_layer_depth;
        self.dedicated_layer_depth += 1;
        self.max_layer_slots = self.max_layer_slots.max(self.dedicated_layer_depth);
        let uniform_idx = self.layer_uniforms.len() as u32;
        self.layer_uniforms.push(GpuUniforms::ortho(
            target_w,
            target_h,
            dpi_scale,
            [0.0, 0.0],
            true,
        ));
        self.ops.push(CompiledOp::PushLayer {
            slot,
            uniform_idx,
            width: target_w,
            height: target_h,
            rel_origin_x: 0.0,
            rel_origin_y: 0.0,
            ignore_alpha: false,
            init_from_background: false,
            has_effect: false,
        });
        Some(slot)
    }

    #[allow(clippy::too_many_arguments)]
    fn end_state_mask_layer(
        &mut self,
        stream: BorrowedStream<'_>,
        state: &StateEntry,
        slot: usize,
        target_w: u32,
        target_h: u32,
        dpi_scale: f32,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        path_atlas: &mut PathAtlas,
    ) -> Result<(), Error> {
        self.flush_span(target_w, target_h);
        self.dedicated_layer_depth = self.dedicated_layer_depth.saturating_sub(1);
        let (ox, oy) = self.current_dedicated_origin();
        let mut mask_clips = [0u32; 4];
        let mut mask_clip_count = 0u8;
        self.compile_layer_mask(
            stream,
            state.mask_res,
            slot,
            target_w,
            target_h,
            ox,
            oy,
            ox,
            oy,
            dpi_scale,
            device,
            encoder,
            pipelines,
            path_atlas,
            &mut mask_clips,
            &mut mask_clip_count,
        )?;
        let inv_dpi = 1.0 / dpi_scale.max(1.0e-6);
        let first_vertex = self.layer_vertices.len() as u32;
        let quad = make_layer_quad(
            0.0,
            0.0,
            (target_w as f32) * inv_dpi,
            (target_h as f32) * inv_dpi,
            1.0,
        );
        self.layer_vertices.extend_from_slice(&quad);
        self.ops.push(CompiledOp::PopLayer {
            slot,
            rel_origin_x: 0.0,
            rel_origin_y: 0.0,
            width: target_w,
            height: target_h,
            opacity: 1.0,
            blend_mode: BLEND_SRC_OVER,
            first_vertex,
            vertex_count: 4,
            custom_triangles: false,
            scissor: state.scissor,
            mask_clips,
            mask_clip_count,
            effects_start: 0,
            effects_end: 0,
        });
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn compile_layer_mask(
        &mut self,
        stream: BorrowedStream<'_>,
        mask_res_idx: u32,
        slot: usize,
        layer_w: u32,
        layer_h: u32,
        origin_x: f32,
        origin_y: f32,
        parent_ox: f32,
        parent_oy: f32,
        dpi_scale: f32,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        path_atlas: &mut PathAtlas,
        out_clips: &mut [u32; 4],
        out_clip_count: &mut u8,
    ) -> Result<(), Error> {
        let Some(mres) = stream.resource(mask_res_idx) else {
            return Ok(());
        };
        let Some(mpay) = stream.resource_payload(mres) else {
            return Ok(());
        };
        if mpay.len() < 8 {
            return Ok(());
        }
        let kind = u32::from_le_bytes([mpay[4], mpay[5], mpay[6], mpay[7]]);
        let identity = wire::Affine2d {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: -parent_ox / dpi_scale,
            m32: -parent_oy / dpi_scale,
        };
        match kind {
            SCENE_LAYER_MASK_ROUNDED_RECTANGLE => {
                if let Some(lm) = wire::LayerMask::read(mpay) {
                    let clip_u = build_inline_clip_uniform(lm, identity, dpi_scale);
                    let idx = self.intern_inline_clip(clip_u);
                    if (*out_clip_count as usize) < 4 {
                        out_clips[*out_clip_count as usize] = idx;
                        *out_clip_count += 1;
                    }
                }
            }
            SCENE_LAYER_MASK_ANALYTIC_CHAIN => {
                if let Some(chain) = wire::LayerMaskChain::read(mpay) {
                    for mi in 0..(chain.mask_count as usize).min(4) {
                        let clip_u =
                            build_inline_clip_uniform(chain.masks[mi], identity, dpi_scale);
                        let idx = self.intern_inline_clip(clip_u);
                        if (*out_clip_count as usize) < 4 {
                            out_clips[*out_clip_count as usize] = idx;
                            *out_clip_count += 1;
                        }
                    }
                }
            }
            SCENE_LAYER_MASK_VECTOR_CLIP_CHAIN => {
                let Some(vm) = wire::LayerVectorMask::read(mpay) else {
                    return Ok(());
                };
                let Some(aux) = stream.resource_auxiliary(mres) else {
                    return Ok(());
                };
                let path_count = vm.path_count as usize;
                let seg_base = path_count.saturating_mul(wire::ClipPath::WIRE_SIZE);
                let mask_opacity = vm.opacity.clamp(0.0, 1.0);
                let layer_scissor = ScissorRect {
                    x: 0,
                    y: 0,
                    width: layer_w,
                    height: layer_h,
                };
                let mask_uniform_idx = self.layer_uniforms.len() as u32;
                self.layer_uniforms.push(GpuUniforms::ortho(
                    layer_w,
                    layer_h,
                    dpi_scale,
                    [0.0, 0.0],
                    true,
                ));
                let shift_x = -origin_x / dpi_scale;
                let shift_y = -origin_y / dpi_scale;

                for pi in 0..path_count {
                    let p_off = pi * wire::ClipPath::WIRE_SIZE;
                    let Some(cp) = aux.get(p_off..).and_then(wire::ClipPath::read) else {
                        break;
                    };
                    let seg_count = cp.segment_count as usize;
                    if seg_count == 0 {
                        continue;
                    }
                    self.seg_scratch.clear();
                    self.seg_scratch.reserve(seg_count);
                    for s in 0..seg_count {
                        let soff = seg_base.saturating_add(
                            (cp.segment_offset as usize + s)
                                .saturating_mul(wire::PathSegment::WIRE_SIZE),
                        );
                        if let Some(seg) = aux.get(soff..).and_then(wire::PathSegment::read) {
                            self.seg_scratch.push(seg);
                        }
                    }
                    let mut t = cp.transform;
                    t.m31 += shift_x;
                    t.m32 += shift_y;
                    let scale = min_singular_scale(t).max(1.0e-4) * dpi_scale;
                    let tile = path_atlas.resolve_or_queue(
                        device,
                        encoder,
                        pipelines,
                        &self.seg_scratch,
                        [cp.min_x, cp.min_y, cp.max_x, cp.max_y],
                        cp.fill_rule,
                        scale,
                        scale,
                        0.0,
                        0.0,
                        if cp.sample_grid == 0 {
                            8
                        } else {
                            cp.sample_grid.clamp(1, 8)
                        },
                    );
                    let first_index = self.path_indices.len() as u32;
                    if tile.width > 0 && tile.height > 0 {
                        emit_path_atlas_quad(
                            &mut self.path_vertices,
                            &mut self.path_indices,
                            tile,
                            path_atlas.size(),
                            scale,
                            t,
                            0.0,
                            [1.0, 1.0, 1.0, mask_opacity],
                        );
                    }
                    let index_count = (self.path_indices.len() as u32) - first_index;
                    let mut mask_draws = Vec::new();
                    if index_count > 0 {
                        mask_draws.push(SpanDraw::Path {
                            first_index,
                            index_count,
                            atlas_page: tile.page,
                            scissor: layer_scissor,
                            bounds: None,
                            inline_clips: [0; 4],
                            inline_clip_count: 0,
                            solid_only: true,
                        });
                    }
                    let (draws_start, draws_end) =
                        self.flush_span_slice(&mut mask_draws, layer_w, layer_h);
                    let blend_mode = if cp.operation == CLIP_DIFFERENCE {
                        BLEND_DST_OUT
                    } else {
                        BLEND_DST_IN
                    };
                    self.ops.push(CompiledOp::ApplyLayerMaskSpan {
                        slot,
                        width: layer_w,
                        height: layer_h,
                        uniform_idx: mask_uniform_idx,
                        draws_start,
                        draws_end,
                        blend_mode,
                    });
                }
            }
            SCENE_LAYER_MASK_BRUSH => {
                let Some(bm) = wire::LayerBrushMask::read(mpay) else {
                    return Ok(());
                };
                let mut brush = bm.brush;
                brush.opacity *= bm.opacity.clamp(0.0, 1.0);
                if brush.kind != SCENE_BRUSH_SOLID
                    && brush.kind != SCENE_BRUSH_TILE_PATTERN
                    && bm.gradient_stop_count > 0
                    && let Some(aux) = stream.resource_auxiliary(mres)
                {
                    let packed_stop_off =
                        (self.stop_bytes.len() / wire::GradientStop::WIRE_SIZE) as u32;
                    for s in 0..bm.gradient_stop_count as usize {
                        let soff = s * wire::GradientStop::WIRE_SIZE;
                        if let Some(slice) = aux.get(soff..soff + wire::GradientStop::WIRE_SIZE) {
                            self.stop_bytes.extend_from_slice(slice);
                        }
                    }
                    brush.stop_offset = packed_stop_off;
                    brush.stop_count = bm.gradient_stop_count;
                }
                let packed_idx = (self.brush_bytes.len() / wire::Brush::WIRE_SIZE) as u32;
                let boff = self.brush_bytes.len();
                self.brush_bytes.resize(boff + wire::Brush::WIRE_SIZE, 0);
                let _ = brush.write_into(&mut self.brush_bytes[boff..]);

                // Brush-mask pass evaluates the brush in target logical coordinates, clipped to
                // `(bm.bounds, bm.transform)`.
                let inv_dpi = 1.0 / dpi_scale.max(1.0e-6);
                let target_shift = wire::Affine2d {
                    m11: 1.0,
                    m12: 0.0,
                    m21: 0.0,
                    m22: 1.0,
                    m31: -origin_x * inv_dpi,
                    m32: -origin_y * inv_dpi,
                };
                let p = wire::AnalyticPrimitive {
                    kind: PRIMITIVE_RECTANGLE,
                    x: origin_x * inv_dpi,
                    y: origin_y * inv_dpi,
                    width: (layer_w as f32) * inv_dpi,
                    height: (layer_h as f32) * inv_dpi,
                    ..Default::default()
                };
                let first_index = self.vector_indices.len() as u32;
                let color = if brush.kind == SCENE_BRUSH_SOLID {
                    [
                        brush.colors[0].r,
                        brush.colors[0].g,
                        brush.colors[0].b,
                        brush.colors[0].a,
                    ]
                } else {
                    [p.x + p.width * 0.5, p.y + p.height * 0.5, 0.0, 1.0]
                };
                emit_general_analytic_quad(
                    &mut self.vector_vertices,
                    &mut self.vector_indices,
                    p,
                    target_shift,
                    packed_idx as f32,
                    color,
                );
                let index_count = (self.vector_indices.len() as u32) - first_index;
                let clip_mask = wire::LayerMask {
                    struct_size: wire::LayerMask::WIRE_SIZE as u32,
                    kind: SCENE_LAYER_MASK_ROUNDED_RECTANGLE,
                    flags: 0,
                    bounds: bm.bounds,
                    transform: bm.transform,
                    corner_radii_x: [0.0; 4],
                    corner_radii_y: [0.0; 4],
                    opacity: 1.0,
                    ..Default::default()
                };
                let clip_u = build_inline_clip_uniform(clip_mask, target_shift, dpi_scale);
                let clip_idx = self.intern_inline_clip(clip_u);
                let layer_scissor = ScissorRect {
                    x: 0,
                    y: 0,
                    width: layer_w,
                    height: layer_h,
                };
                let mut mask_draws = vec![SpanDraw::AnalyticGeneral {
                    first_index,
                    index_count,
                    scissor: layer_scissor,
                    bounds: None,
                    inline_clips: [clip_idx, 0, 0, 0],
                    inline_clip_count: 1,
                    gradient_box_eligible: false,
                }];
                let (draws_start, draws_end) =
                    self.flush_span_slice(&mut mask_draws, layer_w, layer_h);
                let mask_uniform_idx = self.layer_uniforms.len() as u32;
                self.layer_uniforms.push(GpuUniforms::ortho(
                    layer_w,
                    layer_h,
                    dpi_scale,
                    [0.0, 0.0],
                    true,
                ));
                self.ops.push(CompiledOp::ApplyLayerMaskSpan {
                    slot,
                    width: layer_w,
                    height: layer_h,
                    uniform_idx: mask_uniform_idx,
                    draws_start,
                    draws_end,
                    blend_mode: BLEND_DST_IN,
                });
            }
            _ => {}
        }
        Ok(())
    }

    fn compile_analytic_draw(
        &mut self,
        stream: BorrowedStream<'_>,
        cmd: wire::Command,
        state: StateEntry,
        dpi_scale: f32,
        cull_to_scissor: bool,
    ) -> Result<(), Error> {
        let res = stream
            .resource(cmd.resource_index)
            .ok_or(Error::InvalidInput)?;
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

        // Speculative single-pass emit into the 64-byte NativeSolidBox fast path (truncating on
        // the rare fallback to general vector draws) so wire records and brushes are decoded once.
        let clip_packed = self.pack_inline_clips(&state);
        let first = self.solid_boxes.len() as u32;
        let mut all_fast_box = true;
        let mut all_opaque_rect = state.inline_clip_count == 0;
        let mut acc = BoundsAccumulator::default();
        for i in 0..prim_count {
            let p =
                wire::AnalyticPrimitive::read(&payload[i * wire::AnalyticPrimitive::WIRE_SIZE..])
                    .ok_or(Error::InvalidInput)?;
            if p.kind != PRIMITIVE_RECTANGLE
                && p.kind != PRIMITIVE_ROUNDED_RECTANGLE
                && p.kind != PRIMITIVE_ELLIPSE
            {
                all_fast_box = false;
                break;
            }
            let (is_solid, color) = if let Some(db) = draw_brushes {
                let b_off = wire::DrawBrushes::WIRE_SIZE + i * 4;
                if let Some(b_slice) = brush_payload.get(b_off..b_off + 4) {
                    let local_b =
                        u32::from_le_bytes([b_slice[0], b_slice[1], b_slice[2], b_slice[3]]);
                    let (_, br) = self.resolve_brush(
                        stream,
                        db.brush_resource_index,
                        local_b,
                        state.opacity,
                    )?;
                    (
                        br.kind == SCENE_BRUSH_SOLID,
                        [
                            br.colors[0].r,
                            br.colors[0].g,
                            br.colors[0].b,
                            br.colors[0].a * br.opacity,
                        ],
                    )
                } else {
                    (
                        true,
                        [p.color.r, p.color.g, p.color.b, p.color.a * state.opacity],
                    )
                }
            } else {
                (
                    true,
                    [p.color.r, p.color.g, p.color.b, p.color.a * state.opacity],
                )
            };
            if !is_solid {
                all_fast_box = false;
                break;
            }

            let t = mul_affine(p.transform, state.transform);
            let mut is_opaque_axis_rect = false;
            if all_opaque_rect {
                if p.kind != PRIMITIVE_RECTANGLE
                    || p.stroke_thickness > 0.0
                    || !p.x.is_finite()
                    || !p.y.is_finite()
                    || !p.width.is_finite()
                    || !p.height.is_finite()
                    || p.width < 0.0
                    || p.height < 0.0
                    || color[3] < 1.0 - 1.0 / 510.0
                    || t.m12 != 0.0
                    || t.m21 != 0.0
                    || t.m11 <= 0.0
                    || t.m22 <= 0.0
                {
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
                    } else {
                        is_opaque_axis_rect = true;
                    }
                }
            }

            let hw = p.width * 0.5;
            let hh = p.height * 0.5;
            let lx = p.x + hw;
            let ly = p.y + hh;
            let cx = t.m11 * lx + t.m21 * ly + t.m31;
            let cy = t.m12 * lx + t.m22 * ly + t.m32;

            let min_scale = min_singular_scale(t).max(1.0e-4);
            let pad = if is_opaque_axis_rect {
                0.0
            } else {
                p.stroke_thickness * 0.5 + AA_PADDING_PX / min_scale
            };
            let is_ellipse = p.kind == PRIMITIVE_ELLIPSE;
            // ProGPU-Lean: corner_radius_safe_clamp — guard max bound >= 0 so malformed negative/NaN streams never panic.
            let cr = if p.kind == PRIMITIVE_ROUNDED_RECTANGLE {
                let max_r = hw.min(hh).max(0.0);
                if p.corner_radius.is_finite() && max_r.is_finite() {
                    p.corner_radius.clamp(0.0, max_r)
                } else {
                    0.0
                }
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
            if cull_to_scissor
                && (((cx + span_x) * dpi_scale) <= state.scissor.x as f32
                    || ((cx - span_x) * dpi_scale)
                        >= (state.scissor.x + state.scissor.width) as f32
                    || ((cy + span_y) * dpi_scale) <= state.scissor.y as f32
                    || ((cy - span_y) * dpi_scale)
                        >= (state.scissor.y + state.scissor.height) as f32)
            {
                continue;
            }
            acc.add(cx - span_x, cy - span_y);
            acc.add(cx + span_x, cy + span_y);
            let r_packed = pack_2x16_float(cr, cr);
            self.solid_boxes.push(GpuSolidBoxInstance {
                center_half: [cx, cy, hw, hh],
                axes: [t.m11, t.m12, t.m21, t.m22],
                color,
                radii_packed: [r_packed, r_packed],
                params_packed: pack_2x16_float(p.stroke_thickness, pad),
                clip_flags: flags,
            });
        }

        if all_fast_box {
            if !all_opaque_rect && state.inline_clip_count == 0 {
                // Any earlier primitive emitted with `pad == 0.0` before `all_opaque_rect` turned
                // false needs AA padding when rendered through the blended pipeline.
                for inst in &mut self.solid_boxes[first as usize..] {
                    if inst.params_packed == 0
                        && inst.radii_packed[0] == 0
                        && inst.radii_packed[1] == 0
                    {
                        let min_scale = (inst.axes[0].abs().min(inst.axes[3].abs())).max(1.0e-4);
                        inst.params_packed = pack_2x16_float(0.0, AA_PADDING_PX / min_scale);
                    }
                }
            }
            let count = (self.solid_boxes.len() as u32) - first;
            if count > 0 {
                self.push_span_draw(SpanDraw::SolidBox {
                    first,
                    count,
                    opaque: all_opaque_rect,
                    scissor: state.scissor,
                    bounds: acc.pixels(dpi_scale),
                });
            }
            return Ok(());
        }
        self.solid_boxes.truncate(first as usize);

        // General Vector.wgsl / lean NativeVectorGradientBox.wgsl (unmasked, masked, or chain)
        let first_index = self.vector_indices.len() as u32;
        let mut all_gradient_box = true;
        for i in 0..prim_count {
            let p =
                wire::AnalyticPrimitive::read(&payload[i * wire::AnalyticPrimitive::WIRE_SIZE..])
                    .ok_or(Error::InvalidInput)?;
            let t = mul_affine(p.transform, state.transform);
            if cull_to_scissor {
                let hw = p.width * 0.5;
                let hh = p.height * 0.5;
                let min_scale = min_singular_scale(t).max(1.0e-4);
                let pad = if p.kind == PRIMITIVE_SHADOW {
                    p.stroke_thickness.max(0.0) * 3.0 + AA_PADDING_PX / min_scale
                } else {
                    p.stroke_thickness * 0.5 + AA_PADDING_PX / min_scale
                };
                let lx = p.x + hw;
                let ly = p.y + hh;
                let cx = t.m11 * lx + t.m21 * ly + t.m31;
                let cy = t.m12 * lx + t.m22 * ly + t.m32;
                let ex = hw + pad;
                let ey = hh + pad;
                let span_x = ex * t.m11.abs() + ey * t.m21.abs();
                let span_y = ex * t.m12.abs() + ey * t.m22.abs();
                if ((cx + span_x) * dpi_scale) <= state.scissor.x as f32
                    || ((cx - span_x) * dpi_scale) >= (state.scissor.x + state.scissor.width) as f32
                    || ((cy + span_y) * dpi_scale) <= state.scissor.y as f32
                    || ((cy - span_y) * dpi_scale)
                        >= (state.scissor.y + state.scissor.height) as f32
                {
                    continue;
                }
            }
            let (brush_index, color, brush_kind) = if let Some(db) = draw_brushes
                && let Some(b_slice) = brush_payload.get(
                    wire::DrawBrushes::WIRE_SIZE + i * 4..wire::DrawBrushes::WIRE_SIZE + i * 4 + 4,
                ) {
                let local_b = u32::from_le_bytes([b_slice[0], b_slice[1], b_slice[2], b_slice[3]]);
                let (packed, br) =
                    self.resolve_brush(stream, db.brush_resource_index, local_b, state.opacity)?;
                // For solid brushes (`brushType == 0`) with `useBrushSolidColor == false`
                // (Rect, Ellipse, RoundedRect, Shadow), Vector.wgsl uses `input.color` as the
                // solid color and multiplies alpha by `brush.opacity` (which already includes
                // `br.opacity * state.opacity`). For non-solid brushes (gradients, hatches, etc.),
                // `input.color.xy` carries the primitive center so `evalCoord = color.xy + texCoord`.
                let color = if br.kind == SCENE_BRUSH_SOLID {
                    [
                        br.colors[0].r,
                        br.colors[0].g,
                        br.colors[0].b,
                        br.colors[0].a,
                    ]
                } else {
                    [p.x + p.width * 0.5, p.y + p.height * 0.5, 0.0, 1.0]
                };
                (packed as f32, color, br.kind)
            } else {
                (
                    0.0,
                    [p.color.r, p.color.g, p.color.b, p.color.a * state.opacity],
                    SCENE_BRUSH_SOLID,
                )
            };
            let is_gradient_box_prim = (p.kind == PRIMITIVE_RECTANGLE
                || p.kind == PRIMITIVE_ROUNDED_RECTANGLE)
                && p.stroke_thickness == 0.0
                && matches!(
                    brush_kind,
                    SCENE_BRUSH_SOLID
                        | SCENE_BRUSH_LINEAR_GRADIENT
                        | SCENE_BRUSH_RADIAL_GRADIENT
                        | SCENE_BRUSH_TWO_POINT_CONICAL_GRADIENT
                        | SCENE_BRUSH_SWEEP_GRADIENT
                );
            if !is_gradient_box_prim {
                all_gradient_box = false;
            }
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
            self.push_span_draw(SpanDraw::AnalyticGeneral {
                first_index,
                index_count,
                scissor: state.scissor,
                bounds,
                inline_clips: state.inline_clips,
                inline_clip_count: state.inline_clip_count,
                gradient_box_eligible: all_gradient_box,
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
        cull_to_scissor: bool,
    ) -> Result<(), Error> {
        let res = stream
            .resource(cmd.resource_index)
            .ok_or(Error::InvalidInput)?;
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
        let aa_pad = 0.75 / dpi_scale.max(1.0);

        let mut fast_first = self.strokes.len() as u32;
        let mut fast_acc = BoundsAccumulator::default();
        let mut gen_first = self.vector_indices.len() as u32;
        let mut decoded_aux: Option<(Vec<wire::Point>, Vec<f64>)> = None;

        let flush_fast = |this: &mut Self, first: &mut u32, acc: &mut BoundsAccumulator| {
            let count = (this.strokes.len() as u32) - *first;
            if count > 0 {
                this.push_span_draw(SpanDraw::Stroke {
                    first: *first,
                    count,
                    scissor: state.scissor,
                    bounds: acc.pixels(dpi_scale),
                });
            }
            *first = this.strokes.len() as u32;
            *acc = BoundsAccumulator::default();
        };

        let flush_general = |this: &mut Self, first_index: &mut u32| {
            let index_count = (this.vector_indices.len() as u32) - *first_index;
            if index_count > 0 {
                let bounds = analytic_bounds(
                    &this.vector_vertices,
                    &this.vector_indices,
                    *first_index,
                    index_count,
                    dpi_scale,
                );
                this.push_span_draw(SpanDraw::AnalyticGeneral {
                    first_index: *first_index,
                    index_count,
                    scissor: state.scissor,
                    bounds,
                    inline_clips: state.inline_clips,
                    inline_clip_count: state.inline_clip_count,
                    gradient_box_eligible: false,
                });
            }
            *first_index = this.vector_indices.len() as u32;
        };

        for i in 0..stroke_count {
            let st = wire::Stroke::read(&payload[i * wire::Stroke::WIRE_SIZE..])
                .ok_or(Error::InvalidInput)?;
            let n = st.point_count as usize;
            if n < 2 {
                continue;
            }
            let t = mul_affine(st.transform, state.transform);
            let resolved_brush = if let Some(db) = draw_brushes
                && let Some(b_slice) = brush_payload.get(
                    wire::DrawBrushes::WIRE_SIZE + i * 4..wire::DrawBrushes::WIRE_SIZE + i * 4 + 4,
                ) {
                let local_b = u32::from_le_bytes([b_slice[0], b_slice[1], b_slice[2], b_slice[3]]);
                Some(self.resolve_brush(
                    stream,
                    db.brush_resource_index,
                    local_b,
                    state.opacity,
                )?)
            } else {
                None
            };
            let closed = (st.flags & POLYLINE_FLAG_CLOSED) != 0;
            let is_solid = resolved_brush
                .as_ref()
                .is_none_or(|(_, br)| br.kind == SCENE_BRUSH_SOLID);
            let special_flags = POLYLINE_FLAG_HAIRLINE
                | POLYLINE_FLAG_FIXED_DEVICE_STROKE
                | POLYLINE_FLAG_WPF_JOIN_SEMANTICS
                | POLYLINE_FLAG_CLIP_MITER_AT_LIMIT;
            let use_fast = st.kind == SCENE_STROKE_POLYLINE
                && st.dash_interval_count == 0
                && is_solid
                && (st.flags & special_flags) == 0
                && !crate::native_scene::engine_resources::vector::is_affine_stroke(t)
                && (st.line_join == STROKE_JOIN_ROUND || (!closed && n <= 2));

            if !use_fast {
                flush_fast(self, &mut fast_first, &mut fast_acc);
                let (points, doubles) = match decoded_aux.as_ref() {
                    Some(pair) => pair,
                    None => {
                        let mut all_strokes = Vec::with_capacity(stroke_count);
                        for k in 0..stroke_count {
                            all_strokes.push(
                                wire::Stroke::read(&payload[k * wire::Stroke::WIRE_SIZE..])
                                    .ok_or(Error::InvalidInput)?,
                            );
                        }
                        let (pc, _) = crate::native_scene::semantic::stroke::layout(
                            &all_strokes,
                            aux.len(),
                        )
                        .ok_or(Error::InvalidInput)?;
                        let split = pc
                            .checked_mul(wire::Point::WIRE_SIZE)
                            .ok_or(Error::Capacity)?;
                        let mut pts = Vec::with_capacity(pc);
                        for k in 0..pc {
                            pts.push(
                                wire::Point::read(&aux[k * wire::Point::WIRE_SIZE..])
                                    .ok_or(Error::InvalidInput)?,
                            );
                        }
                        let dbytes = &aux[split..];
                        let dc = dbytes.len() / 8;
                        let mut dbls = Vec::with_capacity(dc);
                        for k in 0..dc {
                            let val = f64::from_le_bytes(
                                dbytes[k * 8..k * 8 + 8]
                                    .try_into()
                                    .map_err(|_| Error::InvalidInput)?,
                            );
                            if !val.is_finite() {
                                return Err(Error::InvalidInput);
                            }
                            dbls.push(val);
                        }
                        decoded_aux.insert((pts, dbls))
                    }
                };
                let mut world_st = st;
                world_st.transform = t;
                let brush_idx = if let Some((packed, br)) = resolved_brush {
                    if br.kind == SCENE_BRUSH_SOLID {
                        world_st.color = br.colors[0];
                    }
                    packed as f32
                } else {
                    // Vector.wgsl evaluates stroke shapes (`useBrushSolidColor = true`) from
                    // `brushes[brushIndex]`, so synthesize a solid brush for unbrushed strokes.
                    world_st.color.a *= state.opacity;
                    let mut solid = wire::Brush {
                        kind: SCENE_BRUSH_SOLID,
                        opacity: 1.0,
                        ..Default::default()
                    };
                    solid.colors[0] = world_st.color;
                    solid.coordinate_transform0[0] = 1.0;
                    solid.coordinate_transform1[1] = 1.0;
                    let packed = (self.brush_bytes.len() / wire::Brush::WIRE_SIZE) as u32;
                    let off = self.brush_bytes.len();
                    self.brush_bytes.resize(off + wire::Brush::WIRE_SIZE, 0);
                    let _ = solid.write_into(&mut self.brush_bytes[off..]);
                    packed as f32
                };
                crate::native_scene::engine_resources::vector::append_stroke(
                    &world_st,
                    points,
                    doubles,
                    brush_idx,
                    &mut self.vector_vertices,
                    &mut self.vector_indices,
                )?;
                continue;
            }

            flush_general(self, &mut gen_first);
            let scale = min_singular_scale(t).max(1.0e-4);
            let half_w = (st.stroke_thickness * 0.5) * scale;
            let pad = half_w + aa_pad;
            let color_rgba8 = if let Some((_, br)) = resolved_brush {
                pack_rgba8(
                    br.colors[0].r,
                    br.colors[0].g,
                    br.colors[0].b,
                    br.colors[0].a * br.opacity,
                )
            } else {
                pack_rgba8(
                    st.color.r,
                    st.color.g,
                    st.color.b,
                    st.color.a * state.opacity,
                )
            };

            let sc = map_stroke_cap(st.start_cap);
            let ec = map_stroke_cap(st.end_cap);
            let aliased_flag = if (st.flags & POLYLINE_FLAG_EDGE_ALIASED) != 0 {
                16u32
            } else {
                0u32
            };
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
                        let sx0 = state.scissor.x as f32;
                        let sy0 = state.scissor.y as f32;
                        let sx1 = (state.scissor.x + state.scissor.width) as f32;
                        let sy1 = (state.scissor.y + state.scissor.height) as f32;
                        for s in 0..out_segs {
                            let a = self.stroke_envelope_pts[s];
                            let b = self.stroke_envelope_pts[s + 1];
                            let min_x = a[0].min(b[0]) - pad;
                            let max_x = a[0].max(b[0]) + pad;
                            let min_y = a[1].min(b[1]) - pad;
                            let max_y = a[1].max(b[1]) + pad;
                            if cull_to_scissor
                                && (max_x * dpi_scale <= sx0
                                    || min_x * dpi_scale >= sx1
                                    || max_y * dpi_scale <= sy0
                                    || min_y * dpi_scale >= sy1)
                            {
                                continue;
                            }
                            let seg_sc = if s == 0 { sc } else { 2 };
                            let seg_ec = if s + 1 == out_segs { ec } else { 2 };
                            self.strokes.push(GpuStrokeInstance {
                                endpoints: [a[0], a[1], b[0], b[1]],
                                color_rgba8,
                                half_width: half_w,
                                caps_flags: seg_sc | (seg_ec << 2) | aliased_flag,
                                clip_packed,
                            });
                            fast_acc.add(min_x, min_y);
                            fast_acc.add(max_x, max_y);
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
                let sx0 = state.scissor.x as f32;
                let sy0 = state.scissor.y as f32;
                let sx1 = (state.scissor.x + state.scissor.width) as f32;
                let sy1 = (state.scissor.y + state.scissor.height) as f32;
                for s in 0..seg_count {
                    let next = if s + 1 < n {
                        match read_pt(s + 1) {
                            Some(pt) => pt,
                            None => break,
                        }
                    } else {
                        first_pt
                    };
                    let min_x = prev[0].min(next[0]) - pad;
                    let max_x = prev[0].max(next[0]) + pad;
                    let min_y = prev[1].min(next[1]) - pad;
                    let max_y = prev[1].max(next[1]) + pad;
                    if !cull_to_scissor
                        || !(max_x * dpi_scale <= sx0
                            || min_x * dpi_scale >= sx1
                            || max_y * dpi_scale <= sy0
                            || min_y * dpi_scale >= sy1)
                    {
                        let seg_sc = if !closed && s == 0 { sc } else { 2 };
                        let seg_ec = if !closed && s + 1 == seg_count { ec } else { 2 };
                        self.strokes.push(GpuStrokeInstance {
                            endpoints: [prev[0], prev[1], next[0], next[1]],
                            color_rgba8,
                            half_width: half_w,
                            caps_flags: seg_sc | (seg_ec << 2) | aliased_flag,
                            clip_packed,
                        });
                        fast_acc.add(min_x, min_y);
                        fast_acc.add(max_x, max_y);
                    }
                    prev = next;
                }
            }
        }
        flush_fast(self, &mut fast_first, &mut fast_acc);
        flush_general(self, &mut gen_first);
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn compile_path_draw(
        &mut self,
        stream: BorrowedStream<'_>,
        cmd: wire::Command,
        state: StateEntry,
        dpi_scale: f32,
        cull_to_scissor: bool,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        path_atlas: &mut PathAtlas,
    ) -> Result<(), Error> {
        let res = stream
            .resource(cmd.resource_index)
            .ok_or(Error::InvalidInput)?;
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

        // PR #517 Analytical GPU monotone-area fast path: bypass compute path rasterization
        // and atlas staging for closed monotone-X linear area polygons (e.g. sparklines).
        if path_count == 1 {
            let pf = wire::PathFill::read(payload).ok_or(Error::InvalidInput)?;
            let seg_count = pf.segment_count as usize;
            if pf.boolean_node_count == 0
                && (5..=4096).contains(&seg_count)
                && self.try_compile_monotone_area_path(
                    stream,
                    pf,
                    aux,
                    draw_brushes,
                    brush_payload,
                    state,
                    dpi_scale,
                    cull_to_scissor,
                )
            {
                return Ok(());
            }
        }

        let mut batch_first_index = self.path_indices.len() as u32;
        let mut batch_page: Option<u16> = None;
        let mut batch_solid_only: Option<bool> = None;
        let sx0 = state.scissor.x as f32;
        let sy0 = state.scissor.y as f32;
        let sx1 = (state.scissor.x + state.scissor.width) as f32;
        let sy1 = (state.scissor.y + state.scissor.height) as f32;
        for i in 0..path_count {
            let pf = wire::PathFill::read(&payload[i * wire::PathFill::WIRE_SIZE..])
                .ok_or(Error::InvalidInput)?;
            let seg_count = pf.segment_count as usize;
            if seg_count == 0 {
                continue;
            }
            let t = mul_affine(pf.transform, state.transform);
            if cull_to_scissor && pf.max_x >= pf.min_x && pf.max_y >= pf.min_y {
                let corners = [
                    [pf.min_x, pf.min_y],
                    [pf.max_x, pf.min_y],
                    [pf.max_x, pf.max_y],
                    [pf.min_x, pf.max_y],
                ];
                let mut bx0 = f32::INFINITY;
                let mut by0 = f32::INFINITY;
                let mut bx1 = f32::NEG_INFINITY;
                let mut by1 = f32::NEG_INFINITY;
                for [cx, cy] in corners {
                    let px = (t.m11 * cx + t.m21 * cy + t.m31) * dpi_scale;
                    let py = (t.m12 * cx + t.m22 * cy + t.m32) * dpi_scale;
                    bx0 = bx0.min(px);
                    by0 = by0.min(py);
                    bx1 = bx1.max(px);
                    by1 = by1.max(py);
                }
                if bx1 + 2.0 <= sx0 || bx0 - 2.0 >= sx1 || by1 + 2.0 <= sy0 || by0 - 2.0 >= sy1 {
                    continue;
                }
            }
            self.seg_scratch.clear();
            self.seg_scratch.reserve(seg_count);
            for s in 0..seg_count {
                let off = (pf.segment_offset as usize + s) * wire::PathSegment::WIRE_SIZE;
                if let Some(seg) = aux.get(off..).and_then(wire::PathSegment::read) {
                    self.seg_scratch.push(seg);
                }
            }
            let scale = min_singular_scale(t).max(1.0e-4) * dpi_scale;
            let tile = path_atlas.resolve_or_queue(
                device,
                encoder,
                pipelines,
                &self.seg_scratch,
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
            let (brush_index, color, is_solid) = if let Some(db) = draw_brushes
                && let Some(b_slice) = brush_payload.get(
                    wire::DrawBrushes::WIRE_SIZE + i * 4..wire::DrawBrushes::WIRE_SIZE + i * 4 + 4,
                ) {
                let local_b = u32::from_le_bytes([b_slice[0], b_slice[1], b_slice[2], b_slice[3]]);
                let (packed, br) =
                    self.resolve_brush(stream, db.brush_resource_index, local_b, state.opacity)?;
                let is_solid = br.kind == SCENE_BRUSH_SOLID;
                let color = if is_solid {
                    [
                        br.colors[0].r,
                        br.colors[0].g,
                        br.colors[0].b,
                        br.colors[0].a,
                    ]
                } else {
                    [1.0, 1.0, 1.0, 1.0]
                };
                (packed as f32, color, is_solid)
            } else {
                (
                    0.0,
                    [
                        pf.color.r,
                        pf.color.g,
                        pf.color.b,
                        pf.color.a * state.opacity,
                    ],
                    true,
                )
            };
            if let Some(prev_page) = batch_page
                && (prev_page != tile.page || batch_solid_only != Some(is_solid))
            {
                let index_count = (self.path_indices.len() as u32) - batch_first_index;
                if index_count > 0 {
                    let bounds = analytic_bounds(
                        &self.path_vertices,
                        &self.path_indices,
                        batch_first_index,
                        index_count,
                        dpi_scale,
                    );
                    self.push_span_draw(SpanDraw::Path {
                        first_index: batch_first_index,
                        index_count,
                        atlas_page: prev_page,
                        scissor: state.scissor,
                        bounds,
                        inline_clips: state.inline_clips,
                        inline_clip_count: state.inline_clip_count,
                        solid_only: batch_solid_only.unwrap_or(false),
                    });
                }
                batch_first_index = self.path_indices.len() as u32;
            }
            batch_page = Some(tile.page);
            batch_solid_only = Some(is_solid);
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
        let index_count = (self.path_indices.len() as u32) - batch_first_index;
        if index_count > 0 {
            let bounds = analytic_bounds(
                &self.path_vertices,
                &self.path_indices,
                batch_first_index,
                index_count,
                dpi_scale,
            );
            self.push_span_draw(SpanDraw::Path {
                first_index: batch_first_index,
                index_count,
                atlas_page: batch_page.unwrap_or(0),
                scissor: state.scissor,
                bounds,
                inline_clips: state.inline_clips,
                inline_clip_count: state.inline_clip_count,
                solid_only: batch_solid_only.unwrap_or(false),
            });
        }
        Ok(())
    }

    /// PR #517 analytical 48-byte GPU-instanced monotone-X area fill compiler.
    /// Matches C++ `try_compile_monotone_area_path` (`ProGPU#517` + `bc43e08e0`).
    #[allow(clippy::too_many_arguments)]
    fn try_compile_monotone_area_path(
        &mut self,
        stream: BorrowedStream<'_>,
        pf: wire::PathFill,
        aux: &[u8],
        draw_brushes: Option<wire::DrawBrushes>,
        brush_payload: &[u8],
        state: StateEntry,
        dpi_scale: f32,
        cull_to_scissor: bool,
    ) -> bool {
        let seg_count = pf.segment_count as usize;
        if !(5..=4096).contains(&seg_count) || pf.boolean_node_count != 0 {
            return false;
        }
        let t = mul_affine(pf.transform, state.transform);
        if t.m12 != 0.0
            || t.m21 != 0.0
            || t.m11 <= 0.0
            || t.m22 <= 0.0
            || !t.m11.is_finite()
            || !t.m22.is_finite()
            || !t.m31.is_finite()
            || !t.m32.is_finite()
        {
            return false;
        }

        // Resolve brush: solid OR 2-stop Pad sRGB linear gradient.
        let (color0_rgba8, color1_rgba8, grad_kx, grad_ky, grad_kc) = if let Some(db) = draw_brushes
            && let Some(b_slice) =
                brush_payload.get(wire::DrawBrushes::WIRE_SIZE..wire::DrawBrushes::WIRE_SIZE + 4)
        {
            let local_b = u32::from_le_bytes([b_slice[0], b_slice[1], b_slice[2], b_slice[3]]);
            let Some(bres) = stream.resource(db.brush_resource_index) else {
                return false;
            };
            let Some(bpay) = stream.resource_payload(bres) else {
                return false;
            };
            let Some(boff) = (local_b as usize).checked_mul(wire::Brush::WIRE_SIZE) else {
                return false;
            };
            let Some(br) = bpay.get(boff..).and_then(wire::Brush::read) else {
                return false;
            };
            if br.kind == SCENE_BRUSH_SOLID {
                let c = br.colors[0];
                let packed = pack_rgba8(c.r, c.g, c.b, c.a * br.opacity * state.opacity);
                (packed, packed, 0.0f32, 0.0f32, 0.0f32)
            } else if br.kind == SCENE_BRUSH_LINEAR_GRADIENT
                && br.stop_count == 2
                && (br.spread_method & 0x3FFF_FFFF) == 0
                && br.color_interpolation_mode == 0
            {
                let Some(baux) = stream.resource_auxiliary(bres) else {
                    return false;
                };
                let off0 = (br.stop_offset as usize).saturating_mul(wire::GradientStop::WIRE_SIZE);
                let off1 = off0.saturating_add(wire::GradientStop::WIRE_SIZE);
                let (Some(s0), Some(s1)) = (
                    baux.get(off0..).and_then(wire::GradientStop::read),
                    baux.get(off1..).and_then(wire::GradientStop::read),
                ) else {
                    return false;
                };
                let gv_x = br.end_point.x - br.start_point.x;
                let gv_y = br.end_point.y - br.start_point.y;
                let len_sq = gv_x * gv_x + gv_y * gv_y;
                let d_off = s1.offset - s0.offset;
                if len_sq <= 0.0001 || d_off <= 0.0001 {
                    return false;
                }
                let scale = 1.0 / (len_sq * d_off);
                let inv_m11 = 1.0 / t.m11;
                let inv_m22 = 1.0 / t.m22;
                let [c0x, c0y, c0z, _] = br.coordinate_transform0;
                let [c1x, c1y, c1z, _] = br.coordinate_transform1;
                let b_xx = c0x * inv_m11;
                let b_xy = c0y * inv_m22;
                let b_xc = c0z - b_xx * t.m31 - b_xy * t.m32;
                let b_yx = c1x * inv_m11;
                let b_yy = c1y * inv_m22;
                let b_yc = c1z - b_yx * t.m31 - b_yy * t.m32;
                let kx = (b_xx * gv_x + b_yx * gv_y) * scale;
                let ky = (b_xy * gv_x + b_yy * gv_y) * scale;
                let kc = (((b_xc - br.start_point.x) * gv_x + (b_yc - br.start_point.y) * gv_y)
                    / len_sq
                    - s0.offset)
                    / d_off;
                let op = br.opacity * state.opacity;
                let c0 = pack_rgba8(s0.color.r, s0.color.g, s0.color.b, s0.color.a * op);
                let c1 = pack_rgba8(s1.color.r, s1.color.g, s1.color.b, s1.color.a * op);
                (c0, c1, kx, ky, kc)
            } else {
                return false;
            }
        } else {
            let c = pf.color;
            let packed = pack_rgba8(c.r, c.g, c.b, c.a * state.opacity);
            (packed, packed, 0.0f32, 0.0f32, 0.0f32)
        };

        // Extract single closed linear polygon loop in world DIP coordinates.
        self.monotone_poly_scratch.clear();
        self.monotone_poly_scratch.reserve(seg_count);
        const EPS: f32 = 1.0e-3;
        let mut expected_start = [0.0f32; 2];
        let mut has_loop = false;
        for s in 0..seg_count {
            let off = (pf.segment_offset as usize + s) * wire::PathSegment::WIRE_SIZE;
            let Some(seg) = aux.get(off..).and_then(wire::PathSegment::read) else {
                return false;
            };
            if seg.kind != PATH_SEGMENT_LINE {
                return false;
            }
            let p0x = t.m11 * seg.p0.x + t.m31;
            let p0y = t.m22 * seg.p0.y + t.m32;
            let p1x = t.m11 * seg.p1.x + t.m31;
            let p1y = t.m22 * seg.p1.y + t.m32;
            if !p0x.is_finite() || !p0y.is_finite() || !p1x.is_finite() || !p1y.is_finite() {
                return false;
            }
            if (p1x - p0x).abs() <= 1.0e-5 && (p1y - p0y).abs() <= 1.0e-5 {
                continue;
            }
            if !has_loop {
                expected_start = [p1x, p1y];
                self.monotone_poly_scratch.push([p0x, p0y]);
                has_loop = true;
            } else {
                if (p0x - expected_start[0]).abs() > EPS || (p0y - expected_start[1]).abs() > EPS {
                    return false;
                }
                self.monotone_poly_scratch.push([p0x, p0y]);
                expected_start = [p1x, p1y];
            }
        }
        let n = self.monotone_poly_scratch.len();
        if !has_loop
            || n < 3
            || (expected_start[0] - self.monotone_poly_scratch[0][0]).abs() > EPS
            || (expected_start[1] - self.monotone_poly_scratch[0][1]).abs() > EPS
        {
            return false;
        }

        let mut min_x = self.monotone_poly_scratch[0][0];
        let mut max_x = min_x;
        let mut min_y = self.monotone_poly_scratch[0][1];
        let mut max_y = min_y;
        for &[px, py] in &self.monotone_poly_scratch {
            min_x = min_x.min(px);
            max_x = max_x.max(px);
            min_y = min_y.min(py);
            max_y = max_y.max(py);
        }
        let span_x = max_x - min_x;
        if span_x <= EPS {
            return false;
        }

        // Scissor cull fast exit.
        if cull_to_scissor {
            let sx0 = state.scissor.x as f32;
            let sy0 = state.scissor.y as f32;
            let sx1 = (state.scissor.x + state.scissor.width) as f32;
            let sy1 = (state.scissor.y + state.scissor.height) as f32;
            if max_x * dpi_scale + 1.0 <= sx0
                || min_x * dpi_scale - 1.0 >= sx1
                || max_y * dpi_scale + 1.0 <= sy0
                || min_y * dpi_scale - 1.0 >= sy1
            {
                return true;
            }
        }

        let mut base_edge = n;
        for i in 0..n {
            let a = self.monotone_poly_scratch[i];
            let b = self.monotone_poly_scratch[(i + 1) % n];
            if (a[1] - b[1]).abs() <= EPS && ((b[0] - a[0]).abs() - span_x).abs() <= EPS {
                base_edge = i;
                break;
            }
        }
        if base_edge == n {
            return false;
        }
        let base_a = self.monotone_poly_scratch[base_edge];
        let base_b = self.monotone_poly_scratch[(base_edge + 1) % n];
        let base_y = 0.5 * (base_a[1] + base_b[1]);

        self.monotone_chain_scratch.clear();
        self.monotone_chain_scratch.reserve(n);
        for k in 0..n {
            self.monotone_chain_scratch
                .push(self.monotone_poly_scratch[(base_edge + 1 + k) % n]);
        }
        if self.monotone_chain_scratch[0][0] > self.monotone_chain_scratch[n - 1][0] {
            self.monotone_chain_scratch.reverse();
        }

        let mut c_begin = 0usize;
        let mut c_end = self.monotone_chain_scratch.len();
        while c_begin + 1 < c_end
            && (self.monotone_chain_scratch[c_begin][0] - min_x).abs() <= EPS
            && (self.monotone_chain_scratch[c_begin + 1][0] - min_x).abs() <= EPS
        {
            c_begin += 1;
        }
        while c_end > c_begin + 1
            && (self.monotone_chain_scratch[c_end - 1][0] - max_x).abs() <= EPS
            && (self.monotone_chain_scratch[c_end - 2][0] - max_x).abs() <= EPS
        {
            c_end -= 1;
        }
        if c_end - c_begin < 2
            || (self.monotone_chain_scratch[c_begin][0] - min_x).abs() > EPS
            || (self.monotone_chain_scratch[c_end - 1][0] - max_x).abs() > EPS
        {
            return false;
        }

        let mut has_above = false;
        let mut has_below = false;
        for i in c_begin..c_end {
            if i > c_begin
                && self.monotone_chain_scratch[i][0] < self.monotone_chain_scratch[i - 1][0] - EPS
            {
                return false;
            }
            let dy = self.monotone_chain_scratch[i][1] - base_y;
            if dy < -EPS {
                has_above = true;
            } else if dy > EPS {
                has_below = true;
            }
        }
        if has_above && has_below {
            return false;
        }
        let top_below_base = has_below;
        let clip_packed = self.pack_inline_clips(&state);
        let first_inst = self.monotone_areas.len() as u32;
        let base_flags = (if top_below_base { 4u32 } else { 0u32 })
            | (if pf.sample_grid == 1 { 8u32 } else { 0u32 });
        for i in c_begin..(c_end - 1) {
            let [x0, y0] = self.monotone_chain_scratch[i];
            let [x1, y1] = self.monotone_chain_scratch[i + 1];
            if x1 - x0 <= 1.0e-5 {
                continue;
            }
            self.monotone_areas.push(GpuMonotoneAreaInstance {
                top_segment: [x0, y0, x1, y1],
                grad_plane: [grad_kx, grad_ky, grad_kc, base_y],
                color0_rgba8,
                color1_rgba8,
                flags: base_flags,
                clip_packed,
            });
        }
        let inst_count = (self.monotone_areas.len() as u32) - first_inst;
        if inst_count > 0 {
            self.monotone_areas[first_inst as usize].flags |= 1;
            self.monotone_areas[(first_inst + inst_count - 1) as usize].flags |= 2;
            let pad = 1.0 / dpi_scale.max(1.0);
            let bounds = PixelBounds::from_dip_rect(
                min_x - pad,
                min_y - pad,
                max_x + pad,
                max_y + pad,
                dpi_scale,
            );
            self.push_span_draw(SpanDraw::MonotoneArea {
                first: first_inst,
                count: inst_count,
                scissor: state.scissor,
                bounds,
            });
        }
        true
    }

    #[allow(clippy::too_many_arguments)]
    fn compile_glyph_draw(
        &mut self,
        stream: BorrowedStream<'_>,
        cmd: wire::Command,
        state: StateEntry,
        dpi_scale: f32,
        frame_index: u64,
        cull_to_scissor: bool,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        encoder: &mut wgpu::CommandEncoder,
        pipelines: &SharedPipelineCache,
        glyph_atlas: &mut GlyphAtlas,
        image_cache: &mut ImageTextureCache,
        outline_registry: &NativeGlyphOutlineRegistry,
        counters: &mut NativeFrameCounters,
    ) -> Result<(), Error> {
        let res = stream
            .resource(cmd.resource_index)
            .ok_or(Error::InvalidInput)?;
        let res_payload = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
        let res_aux = stream.resource_auxiliary(res).unwrap_or(&[]);
        let cmd_payload = stream.command_payload(cmd).ok_or(Error::InvalidInput)?;

        let styled = (cmd.flags & SCENE_GLYPH_STYLED) != 0;
        let compact = styled && (cmd.flags & SCENE_GLYPH_COMPACT) != 0;
        let (count, glyphs_off, has_style, style_idx, transfer, compact_scale) = if styled {
            let gdraw = wire::GlyphDraw::read(cmd_payload).ok_or(Error::InvalidInput)?;
            let count = gdraw.glyph_count as usize;
            if count == 0 {
                return Ok(());
            }
            let compact_scale = if compact {
                f32::from_bits(gdraw.reserved0)
            } else {
                1.0
            };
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
            (
                count,
                wire::GlyphDraw::WIRE_SIZE,
                has_style,
                style_idx,
                transfer,
                compact_scale,
            )
        } else {
            let count = cmd_payload.len() / wire::PositionedGlyph::WIRE_SIZE;
            if count == 0 {
                return Ok(());
            }
            (count, 0usize, false, 0u32, 0u32, 1.0f32)
        };

        let inv_dpi = 1.0 / dpi_scale.max(1.0e-6);

        // Color glyph bitmap resource (COLR/sbix/CBDT RGBA8 bitmaps).
        if (res.flags & SCENE_COLOR_GLYPH_BITMAPS) != 0 {
            let t = state.transform;
            for i in 0..count {
                let off = glyphs_off + i * wire::PositionedGlyph::WIRE_SIZE;
                let g =
                    wire::PositionedGlyph::read(cmd_payload.get(off..).ok_or(Error::InvalidInput)?)
                        .ok_or(Error::InvalidInput)?;
                let boff = (g.outline_index as usize)
                    .checked_mul(wire::ColorGlyphBitmap::WIRE_SIZE)
                    .ok_or(Error::InvalidInput)?;
                let Some(cb) = res_payload
                    .get(boff..)
                    .and_then(wire::ColorGlyphBitmap::read)
                else {
                    continue;
                };
                if cb.width == 0 || cb.height == 0 {
                    continue;
                }
                let px_off = cb.pixel_offset as usize;
                let row_bytes = cb.row_bytes.max(cb.width.saturating_mul(4));
                let byte_len = (cb.height as usize)
                    .saturating_sub(1)
                    .saturating_mul(row_bytes as usize)
                    .saturating_add((cb.width as usize).saturating_mul(4));
                let Some(pixels) = res_aux.get(px_off..px_off.saturating_add(byte_len)) else {
                    continue;
                };
                let bg = image_cache.get_or_upload(
                    device,
                    queue,
                    pipelines,
                    frame_index,
                    cb.width,
                    cb.height,
                    row_bytes,
                    wgpu::TextureFormat::Rgba8Unorm,
                    pixels,
                    false,
                    counters,
                );
                let opacity = (g.color.a * state.opacity).clamp(0.0, 1.0);
                let rw = if cb.render_width > 0.0 {
                    cb.render_width
                } else {
                    cb.width as f32 * inv_dpi
                };
                let rh = if cb.render_height > 0.0 {
                    cb.render_height
                } else {
                    cb.height as f32 * inv_dpi
                };
                let gx0 = g.position.x + cb.bear_x * g.atlas_to_logical_scale;
                let gy0 = g.position.y + cb.bear_y * g.atlas_to_logical_scale;
                let gx1 = gx0 + rw * g.atlas_to_logical_scale;
                let gy1 = gy0 + rh * g.atlas_to_logical_scale;
                let corners = [[gx0, gy0], [gx1, gy0], [gx1, gy1], [gx0, gy1]];
                let uvs = [[0.0, 0.0], [1.0, 0.0], [1.0, 1.0], [0.0, 1.0]];
                let base = self.image_vertices.len() as u32;
                let first_index = self.image_indices.len() as u32;
                let mut acc = BoundsAccumulator::default();
                let uses_inline_clip = state.inline_clip_count > 0;
                let shape_type = if uses_inline_clip {
                    f32::from_bits(self.pack_inline_clips(&state))
                } else {
                    1.0
                };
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
                        stroke_thickness: 0.0,
                        shape_type,
                    });
                }
                self.image_indices.extend_from_slice(&[
                    base,
                    base + 1,
                    base + 2,
                    base,
                    base + 2,
                    base + 3,
                ]);
                self.push_span_draw(SpanDraw::Image {
                    first_index,
                    index_count: 6,
                    bind_group: bg,
                    scissor: state.scissor,
                    bounds: acc.pixels(dpi_scale),
                    premultiplied: true,
                    uses_inline_clip,
                    inline_clips: state.inline_clips,
                    inline_clip_count: state.inline_clip_count,
                });
            }
            return Ok(());
        }

        let keyed = (res.flags & SCENE_GLYPH_OUTLINE_KEYS) != 0;
        let text_mode = self.text_styles[style_idx as usize].text_rendering_mode;
        // Ordinary SCENE_TEXT_ALIASED uses regular GlyphRasterizer.wgsl and thresholds in
        // TextGlyphCoverageCommon.wgsl (matching C++ `progpu_native_glyph_execution.cpp:1141`).
        let binary = false;
        let clip_packed = self.pack_inline_clips(&state);

        // Prepare direct-indexed per-frame tile cache for keyed glyph resources (1 array read per glyph!).
        if keyed
            && (self.glyph_key_tile_res != cmd.resource_index
                || self.glyph_key_tile_binary != binary)
        {
            self.glyph_key_tile_res = cmd.resource_index;
            self.glyph_key_tile_binary = binary;
            self.glyph_key_tile_cache.clear();
            let key_count = res_payload.len() / wire::GlyphKey::WIRE_SIZE;
            self.glyph_key_tile_cache.resize(key_count, None);
        }

        // Check if this glyph run qualifies for compact 32-byte upright instanced TextUpright.wgsl!
        let upright_transform = state.transform.m11 == 1.0
            && state.transform.m12 == 0.0
            && state.transform.m21 == 0.0
            && state.transform.m22 == 1.0;

        let can_upright = has_style
            && upright_transform
            && text_mode != SCENE_TEXT_CLEARTYPE
            && transfer <= 255
            && style_idx <= 0xFFFFF;

        let glyph_key_cache = &mut self.glyph_key_tile_cache;
        let seg_scratch = &mut self.seg_scratch;
        let mut resolve_tile = |outline_index: u32,
                                glyph_atlas: &mut GlyphAtlas,
                                encoder: &mut wgpu::CommandEncoder|
         -> Option<AtlasTile> {
            if keyed {
                let idx = outline_index as usize;
                if let Some(cached) = glyph_key_cache.get(idx).and_then(|c| *c) {
                    return cached;
                }
                let koff = idx * wire::GlyphKey::WIRE_SIZE;
                let gk = wire::GlyphKey::read(res_payload.get(koff..)?)?;
                let key = GlyphAtlasKey {
                    face_id: gk.outline.face,
                    glyph_id: gk.outline.glyph,
                    scale_bits: gk.raster_scale.to_bits(),
                    phase_x_bits: gk.subpixel_x.to_bits(),
                    binary,
                    content_hash: u64::from(gk.outline.variant),
                };
                // Check persistent GPU atlas FIRST (avoids outline_registry HashMap lookup on warm hits!).
                let resolved = if let Some(tile) = glyph_atlas.get(&key) {
                    Some(tile)
                } else if let Some(entry) = outline_registry.lookup(gk.outline) {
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
                };
                if let Some(slot) = glyph_key_cache.get_mut(idx) {
                    *slot = Some(resolved);
                }
                resolved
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

        let sc_x0 = state.scissor.x as f32;
        let sc_y0 = state.scissor.y as f32;
        let sc_x1 = (state.scissor.x + state.scissor.width) as f32;
        let sc_y1 = (state.scissor.y + state.scissor.height) as f32;

        // Speculative single-pass upright emit (no double scan of PositionedGlyph / CompactGlyph!).
        if can_upright && (!compact || compact_scale == 1.0) {
            let first_all = self.upright_glyphs.len() as u32;
            let mut chunk_first = first_all;
            let mut chunk_page: Option<u16> = None;
            let mut completed_chunks: Vec<(u32, u32, u16, Option<PixelBounds>)> = Vec::new();
            let mut acc = BoundsAccumulator::default();
            let style_packed = style_idx | ((transfer & 0xFF) << 20);
            let mut fell_back = false;
            for i in 0..count {
                let (outline_index, pos_x, pos_y) = if compact {
                    let off = glyphs_off + i * wire::CompactGlyph::WIRE_SIZE;
                    let cg = wire::CompactGlyph::read(
                        cmd_payload.get(off..).ok_or(Error::InvalidInput)?,
                    )
                    .ok_or(Error::InvalidInput)?;
                    (cg.outline_index, cg.x, cg.y)
                } else {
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
                        fell_back = true;
                        break;
                    }
                    (g.outline_index, g.position.x, g.position.y)
                };
                // ProGPU-Lean: glyph_precull_exact_vs_256_witness — exact outline-bounds pre-resolve
                // scissor reject (avoids both distant band rasterization and false culling of >256px glyphs).
                if cull_to_scissor {
                    let gx = (pos_x + state.transform.m31) * dpi_scale;
                    let gy = (pos_y + state.transform.m32) * dpi_scale;
                    let exact_bounds = if keyed {
                        let koff = (outline_index as usize) * wire::GlyphKey::WIRE_SIZE;
                        res_payload
                            .get(koff..)
                            .and_then(wire::GlyphKey::read)
                            .and_then(|gk| {
                                outline_registry.lookup(gk.outline).map(|entry| {
                                    let s = gk.raster_scale;
                                    let pad = 4.0f32;
                                    (
                                        (entry.bounds[0] * s + gk.subpixel_x).floor() - pad,
                                        (-entry.bounds[3] * s).floor() - pad,
                                        (entry.bounds[2] * s + gk.subpixel_x).ceil() + pad,
                                        (-entry.bounds[1] * s).ceil() + pad,
                                    )
                                })
                            })
                    } else {
                        let ooff = (outline_index as usize) * wire::GlyphOutline::WIRE_SIZE;
                        res_payload
                            .get(ooff..)
                            .and_then(wire::GlyphOutline::read)
                            .map(|go| {
                                let s = go.raster_scale;
                                let pad = 4.0f32;
                                (
                                    (go.min_x * s + go.subpixel_x).floor() - pad,
                                    (-go.max_y * s).floor() - pad,
                                    (go.max_x * s + go.subpixel_x).ceil() + pad,
                                    (-go.min_y * s).ceil() + pad,
                                )
                            })
                    };
                    if let Some((bx0, by0, bx1, by1)) = exact_bounds
                        && bx0.is_finite()
                        && by0.is_finite()
                        && bx1.is_finite()
                        && by1.is_finite()
                        && (gx + bx1 <= sc_x0
                            || gx + bx0 >= sc_x1
                            || gy + by1 <= sc_y0
                            || gy + by0 >= sc_y1)
                    {
                        continue;
                    }
                }
                let Some(tile) = resolve_tile(outline_index, glyph_atlas, encoder) else {
                    continue;
                };
                if tile.width == 0 || tile.height == 0 {
                    continue;
                }
                let px = pos_x + state.transform.m31 + tile.x_start * inv_dpi;
                let py = pos_y + state.transform.m32 + tile.y_start * inv_dpi;
                let w = tile.width as f32 * inv_dpi;
                let h = tile.height as f32 * inv_dpi;
                if cull_to_scissor
                    && ((px + w) * dpi_scale <= sc_x0
                        || px * dpi_scale >= sc_x1
                        || (py + h) * dpi_scale <= sc_y0
                        || py * dpi_scale >= sc_y1)
                {
                    continue;
                }
                if let Some(prev_page) = chunk_page
                    && prev_page != tile.page
                {
                    let emitted = (self.upright_glyphs.len() as u32) - chunk_first;
                    if emitted > 0 {
                        completed_chunks.push((
                            chunk_first,
                            emitted,
                            prev_page,
                            acc.pixels(dpi_scale),
                        ));
                    }
                    chunk_first = self.upright_glyphs.len() as u32;
                    acc = BoundsAccumulator::default();
                }
                chunk_page = Some(tile.page);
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
            if !fell_back {
                for (c_first, c_count, c_page, c_bounds) in completed_chunks {
                    self.push_span_draw(SpanDraw::UprightGlyph {
                        first: c_first,
                        count: c_count,
                        atlas_page: c_page,
                        scissor: state.scissor,
                        bounds: c_bounds,
                    });
                }
                let emitted = (self.upright_glyphs.len() as u32) - chunk_first;
                if emitted > 0 {
                    self.push_span_draw(SpanDraw::UprightGlyph {
                        first: chunk_first,
                        count: emitted,
                        atlas_page: chunk_page.unwrap_or(0),
                        scissor: state.scissor,
                        bounds: acc.pixels(dpi_scale),
                    });
                }
                return Ok(());
            }
            self.upright_glyphs.truncate(first_all as usize);
        }

        // General 96-byte NativeTextClip.wgsl path
        let mut batch_first = self.clip_glyphs.len() as u32;
        let mut batch_page: Option<u16> = None;
        let mut completed_clip_chunks: Vec<(u32, u32, u16, Option<PixelBounds>)> = Vec::new();
        let mut acc = BoundsAccumulator::default();
        for i in 0..count {
            let g = if compact {
                let off = glyphs_off + i * wire::CompactGlyph::WIRE_SIZE;
                let cg =
                    wire::CompactGlyph::read(cmd_payload.get(off..).ok_or(Error::InvalidInput)?)
                        .ok_or(Error::InvalidInput)?;
                wire::PositionedGlyph {
                    outline_index: cg.outline_index,
                    reserved: 0,
                    position: wire::Point { x: cg.x, y: cg.y },
                    basis_x: wire::Point { x: 1.0, y: 0.0 },
                    basis_y: wire::Point { x: 0.0, y: 1.0 },
                    color: wire::Color {
                        r: 1.0,
                        g: 1.0,
                        b: 1.0,
                        a: 1.0,
                    },
                    atlas_to_logical_scale: compact_scale,
                    bold_offset: 0.0,
                    italic_skew: 0.0,
                    reserved2: 0.0,
                }
            } else {
                let off = glyphs_off + i * wire::PositionedGlyph::WIRE_SIZE;
                wire::PositionedGlyph::read(cmd_payload.get(off..).ok_or(Error::InvalidInput)?)
                    .ok_or(Error::InvalidInput)?
            };
            let Some(tile) = resolve_tile(g.outline_index, glyph_atlas, encoder) else {
                continue;
            };
            if tile.width == 0 || tile.height == 0 {
                continue;
            }
            if let Some(prev_page) = batch_page
                && prev_page != tile.page
            {
                let emitted = (self.clip_glyphs.len() as u32) - batch_first;
                if emitted > 0 {
                    completed_clip_chunks.push((
                        batch_first,
                        emitted,
                        prev_page,
                        acc.pixels(dpi_scale),
                    ));
                }
                batch_first = self.clip_glyphs.len() as u32;
                acc = BoundsAccumulator::default();
            }
            batch_page = Some(tile.page);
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
                scale_bold_italic_flags: [
                    g.atlas_to_logical_scale,
                    g.bold_offset,
                    g.italic_skew,
                    flags,
                ],
                brush_index: if has_style { style_idx as f32 } else { -1.0 },
                clip_packed,
            });
        }
        for (c_first, c_count, c_page, c_bounds) in completed_clip_chunks {
            self.push_span_draw(SpanDraw::ClipGlyph {
                first: c_first,
                count: c_count,
                atlas_page: c_page,
                scissor: state.scissor,
                bounds: c_bounds,
            });
        }
        let emitted = (self.clip_glyphs.len() as u32) - batch_first;
        if emitted > 0 {
            self.push_span_draw(SpanDraw::ClipGlyph {
                first: batch_first,
                count: emitted,
                atlas_page: batch_page.unwrap_or(0),
                scissor: state.scissor,
                bounds: acc.pixels(dpi_scale),
            });
        }
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn compile_rgb_glyph_draw(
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
        let res = stream
            .resource(cmd.resource_index)
            .ok_or(Error::InvalidInput)?;
        let res_payload = stream.resource_payload(res).ok_or(Error::InvalidInput)?;
        let res_aux = stream.resource_auxiliary(res).unwrap_or(&[]);
        let cmd_payload = stream.command_payload(cmd).ok_or(Error::InvalidInput)?;
        let rgb = wire::RgbGlyphDraw::read(cmd_payload).ok_or(Error::InvalidInput)?;
        let count = rgb.glyph_count as usize;
        if count == 0 {
            return Ok(());
        }
        let tiles_off = wire::RgbGlyphDraw::WIRE_SIZE;
        let needed = tiles_off.saturating_add(count.saturating_mul(wire::RgbGlyphTile::WIRE_SIZE));
        if cmd_payload.len() < needed {
            return Err(Error::InvalidInput);
        }

        let inv_dpi = if rgb.dpi_scale.is_finite() && rgb.dpi_scale > 0.0 {
            1.0 / rgb.dpi_scale
        } else {
            1.0 / dpi_scale.max(1.0e-4)
        };
        let clip_packed = self.pack_inline_clips(&state);
        let transfer = rgb.coverage_transfer;
        let uses_keys = (res.flags & SCENE_GLYPH_OUTLINE_KEYS) != 0;
        let mut seg_scratch = Vec::new();
        let mut batch_first = self.clip_glyphs.len() as u32;
        let mut batch_page: Option<u16> = None;
        let mut acc = BoundsAccumulator::default();

        for i in 0..count {
            let off = tiles_off + i * wire::RgbGlyphTile::WIRE_SIZE;
            let gt = wire::RgbGlyphTile::read(cmd_payload.get(off..).ok_or(Error::InvalidInput)?)
                .ok_or(Error::InvalidInput)?;
            let tile = if uses_keys {
                let koff = (gt.outline_index as usize) * wire::GlyphKey::WIRE_SIZE;
                let Some(gk) = res_payload.get(koff..).and_then(wire::GlyphKey::read) else {
                    continue;
                };
                let Some(entry) = outline_registry.lookup(gk.outline) else {
                    continue;
                };
                let scale = if gt.scale.is_finite() && gt.scale > 0.0 {
                    gt.scale
                } else {
                    gk.raster_scale
                };
                let sub_x = if gt.subpixel_x.is_finite() {
                    gt.subpixel_x
                } else {
                    gk.subpixel_x
                };
                let key = GlyphAtlasKey {
                    face_id: gk.outline.face,
                    glyph_id: gk.outline.glyph,
                    scale_bits: scale.to_bits(),
                    phase_x_bits: sub_x.to_bits(),
                    binary: false,
                    content_hash: u64::from(gk.outline.variant),
                };
                glyph_atlas.resolve_or_queue(
                    device,
                    encoder,
                    pipelines,
                    key,
                    entry.bounds,
                    &entry.segments,
                    scale,
                    sub_x,
                    false,
                )
            } else {
                let ooff = (gt.outline_index as usize) * wire::GlyphOutline::WIRE_SIZE;
                let Some(go) = res_payload.get(ooff..).and_then(wire::GlyphOutline::read) else {
                    continue;
                };
                seg_scratch.clear();
                for s in 0..go.segment_count as usize {
                    let soff = (go.segment_offset as usize + s) * wire::PathSegment::WIRE_SIZE;
                    if let Some(seg) = res_aux.get(soff..).and_then(wire::PathSegment::read) {
                        seg_scratch.push(seg);
                    }
                }
                let scale = if gt.scale.is_finite() && gt.scale > 0.0 {
                    gt.scale
                } else {
                    go.raster_scale
                };
                let sub_x = if gt.subpixel_x.is_finite() {
                    gt.subpixel_x
                } else {
                    go.subpixel_x
                };
                let content_hash = hash_wire_segments(&seg_scratch);
                let key = GlyphAtlasKey {
                    face_id: 0,
                    glyph_id: gt.outline_index,
                    scale_bits: scale.to_bits(),
                    phase_x_bits: sub_x.to_bits(),
                    binary: false,
                    content_hash,
                };
                glyph_atlas.resolve_or_queue(
                    device,
                    encoder,
                    pipelines,
                    key,
                    [go.min_x, go.min_y, go.max_x, go.max_y],
                    &seg_scratch,
                    scale,
                    sub_x,
                    false,
                )
            };
            if tile.width == 0 || tile.height == 0 {
                continue;
            }
            if let Some(prev_page) = batch_page
                && prev_page != tile.page
            {
                let emitted = (self.clip_glyphs.len() as u32) - batch_first;
                if emitted > 0 {
                    self.push_span_draw(SpanDraw::ClipGlyph {
                        first: batch_first,
                        count: emitted,
                        atlas_page: prev_page,
                        scissor: state.scissor,
                        bounds: acc.pixels(dpi_scale),
                    });
                }
                batch_first = self.clip_glyphs.len() as u32;
                acc = BoundsAccumulator::default();
            }
            batch_page = Some(tile.page);
            let pos_x = (gt.target_x as f32 - gt.x_start) * inv_dpi;
            let pos_y = (gt.target_y as f32 - gt.y_start) * inv_dpi;
            let t = state.transform;
            let px = t.m11 * pos_x + t.m21 * pos_y + t.m31;
            let py = t.m12 * pos_x + t.m22 * pos_y + t.m32;
            let bx = [t.m11, t.m12];
            let by = [t.m21, t.m22];
            let bear_x = tile.x_start;
            let bear_y = tile.y_start;
            let w_px = tile.width as f32;
            let h_px = tile.height as f32;
            let lx0 = bear_x * inv_dpi;
            let ly0 = bear_y * inv_dpi;
            let lx1 = lx0 + w_px * inv_dpi;
            let ly1 = ly0 + h_px * inv_dpi;
            for [cx, cy] in [[lx0, ly0], [lx1, ly0], [lx1, ly1], [lx0, ly1]] {
                acc.add(px + cx * bx[0] + cy * by[0], py + cx * bx[1] + cy * by[1]);
            }
            let flags = ((transfer & 0xFF) as f32) * 16.0;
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
                color: [
                    gt.foreground.r,
                    gt.foreground.g,
                    gt.foreground.b,
                    gt.foreground.a * state.opacity,
                ],
                scale_bold_italic_flags: [1.0, 0.0, 0.0, flags],
                brush_index: -1.0,
                clip_packed,
            });
        }
        let emitted = (self.clip_glyphs.len() as u32) - batch_first;
        if emitted > 0 {
            self.push_span_draw(SpanDraw::ClipGlyph {
                first: batch_first,
                count: emitted,
                atlas_page: batch_page.unwrap_or(0),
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
        let res = stream
            .resource(cmd.resource_index)
            .ok_or(Error::InvalidInput)?;
        let cmd_payload = stream.command_payload(cmd).ok_or(Error::InvalidInput)?;
        let img = wire::ImageDraw::read(cmd_payload).ok_or(Error::InvalidInput)?;
        let nearest = img.sampling == IMAGE_SAMPLING_NEAREST;

        let (bind_group, tex_w, tex_h) = if (res.flags & SCENE_EXTERNAL_IMAGE) != 0 {
            let ext = external_images
                .binary_search_by_key(&res.resource_id, |e| e.resource_id)
                .ok()
                .map(|i| &external_images[i])
                .or_else(|| {
                    external_images
                        .iter()
                        .find(|e| e.resource_id == res.resource_id)
                })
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
            let (fmt, bpp) = if (res.flags & SCENE_IMAGE_R8) != 0 {
                (wgpu::TextureFormat::R8Unorm, 1u32)
            } else if (res.flags & SCENE_IMAGE_BGRA8) != 0 {
                (wgpu::TextureFormat::Bgra8Unorm, 4u32)
            } else {
                (wgpu::TextureFormat::Rgba8Unorm, 4u32)
            };
            let img_w = img.image_width.max(1);
            let img_h = img.image_height.max(1);
            let min_row_bytes = img_w.saturating_mul(bpp);
            let bg = image_cache.get_or_upload(
                device,
                queue,
                pipelines,
                frame_index,
                img_w,
                img_h,
                img.row_bytes.max(min_row_bytes),
                fmt,
                pixels,
                nearest,
                counters,
            );
            (bg, img_w, img_h)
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
        let premultiplied = (img.flags & SCENE_IMAGE_SOURCE_PREMULTIPLIED) != 0;
        let ignore_alpha = (img.flags & SCENE_IMAGE_SOURCE_ALPHA_IGNORE) != 0;
        let addr_u =
            ((img.flags & SCENE_IMAGE_ADDRESS_U_MASK) >> SCENE_IMAGE_ADDRESS_U_SHIFT) as f32;
        let addr_v =
            ((img.flags & SCENE_IMAGE_ADDRESS_V_MASK) >> SCENE_IMAGE_ADDRESS_V_SHIFT) as f32;
        let ignore_flag = if ignore_alpha { -1.0 } else { 0.0 };
        let v_color = if premultiplied {
            [opacity, 1.0, ignore_flag, opacity]
        } else {
            [1.0, 0.0, ignore_flag, opacity]
        };
        let uses_inline_clip = state.inline_clip_count > 0;
        let shape_type = if uses_inline_clip {
            f32::from_bits(self.pack_inline_clips(&state))
        } else {
            1.0
        };
        let mut acc = BoundsAccumulator::default();
        for k in 0..4 {
            let px = t.m11 * corners[k][0] + t.m21 * corners[k][1] + t.m31;
            let py = t.m12 * corners[k][0] + t.m22 * corners[k][1] + t.m32;
            acc.add(px, py);
            self.image_vertices.push(VectorVertex {
                position: [px, py],
                color: v_color,
                texture_coordinate: uvs[k],
                brush_index: 0.0,
                shape_size: [0.0, 0.0],
                corner_radius: addr_u,
                stroke_thickness: addr_v,
                shape_type,
            });
        }
        self.image_indices
            .extend_from_slice(&[base, base + 1, base + 2, base, base + 2, base + 3]);
        self.push_span_draw(SpanDraw::Image {
            first_index,
            index_count: 6,
            bind_group,
            scissor: state.scissor,
            bounds: acc.pixels(dpi_scale),
            premultiplied,
            uses_inline_clip,
            inline_clips: state.inline_clips,
            inline_clip_count: state.inline_clip_count,
        });
        Ok(())
    }

    /// Level-ordered cross-family span batching (PR #513 + `docs/native/large-frames.md`).
    fn flush_span(&mut self, width: u32, height: u32) {
        if self.pending_span.is_empty() {
            return;
        }
        let mut draws = std::mem::take(&mut self.pending_span);
        let (draws_start, draws_end) = self.flush_span_slice(&mut draws, width, height);
        draws.clear();
        self.pending_span = draws;
        if draws_end > draws_start {
            self.ops.push(CompiledOp::Span {
                draws_start,
                draws_end,
            });
        }
    }

    /// Assigns each draw its lowest valid depth level using `LevelGrid`, sorts by
    /// `(level << 4) | family`, gathers disjoint runs of the same family/scissor into
    /// contiguous batched GPU arrays, and emits minimal merged `EncodedDraw` calls.
    fn flush_span_slice(
        &mut self,
        span: &mut [SpanDraw],
        width: u32,
        height: u32,
    ) -> (usize, usize) {
        let draws_start = self.encoded_draws.len();
        if span.is_empty() {
            return (draws_start, draws_start);
        }

        self.sorted_order.clear();
        self.sorted_order.reserve(span.len());

        if span.len() <= 2 {
            for i in 0..span.len() {
                self.sorted_order.push((i as u64, i));
            }
        } else {
            self.level_grid.reset(width, height);
            let mut any_reordered = false;
            let mut prev_sort_key = 0u64;

            for (i, draw) in span.iter().enumerate() {
                let (family_code, bounds) = match draw {
                    SpanDraw::SolidBox {
                        opaque: true,
                        bounds,
                        ..
                    } => (DrawFamily::SolidBoxOpaque as u32, *bounds),
                    SpanDraw::SolidBox {
                        opaque: false,
                        bounds,
                        ..
                    } => (DrawFamily::SolidBoxAlpha as u32, *bounds),
                    SpanDraw::Stroke { bounds, .. } => (DrawFamily::Stroke as u32, *bounds),
                    SpanDraw::MonotoneArea { bounds, .. } => {
                        (DrawFamily::MonotoneArea as u32, *bounds)
                    }
                    SpanDraw::UprightGlyph { bounds, .. } => {
                        (DrawFamily::UprightGlyph as u32, *bounds)
                    }
                    SpanDraw::ClipGlyph { bounds, .. } => (DrawFamily::ClipGlyph as u32, *bounds),
                    SpanDraw::AnalyticGeneral { bounds, .. } => {
                        (DrawFamily::AnalyticGeneral as u32, *bounds)
                    }
                    SpanDraw::Path { bounds, .. } => (DrawFamily::Path as u32, *bounds),
                    SpanDraw::Image { bounds, .. } => (DrawFamily::Image as u32, *bounds),
                    SpanDraw::GroupPageComposite { page, bounds, .. } => {
                        (9 + u32::from(*page), *bounds)
                    }
                };
                let level = self.level_grid.level_of(bounds, family_code);
                self.level_grid.add(bounds, level, family_code);
                // Pack (level << 4) | family_code ahead of draw index (PR #513)!
                let sort_key = (u64::from(level) << 4) | u64::from(family_code);
                if i > 0 && sort_key < prev_sort_key {
                    any_reordered = true;
                }
                prev_sort_key = sort_key;
                self.sorted_order.push((sort_key, i));
            }

            if any_reordered {
                self.sorted_order.sort_by_key(|&(k, _)| k);
            }
        }

        // Gather into contiguous batched buffers & merge adjacent same-family + same-scissor draws
        // strictly within the current span (`self.encoded_draws.len() > draws_start`)!
        for k in 0..self.sorted_order.len() {
            let (_, idx) = self.sorted_order[k];
            let can_merge = self.encoded_draws.len() > draws_start;
            match &span[idx] {
                SpanDraw::SolidBox {
                    first,
                    count,
                    opaque,
                    scissor,
                    ..
                } => {
                    let first = *first;
                    let count = *count;
                    let opaque = *opaque;
                    let scissor = *scissor;
                    let dst_first = self.batched_solid_boxes.len() as u32;
                    self.batched_solid_boxes.extend_from_slice(
                        &self.solid_boxes[first as usize..(first + count) as usize],
                    );
                    if can_merge
                        && let Some(EncodedDraw::SolidBox {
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
                SpanDraw::Stroke {
                    first,
                    count,
                    scissor,
                    ..
                } => {
                    let first = *first;
                    let count = *count;
                    let scissor = *scissor;
                    let dst_first = self.batched_strokes.len() as u32;
                    self.batched_strokes
                        .extend_from_slice(&self.strokes[first as usize..(first + count) as usize]);
                    if can_merge
                        && let Some(EncodedDraw::Stroke {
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
                SpanDraw::MonotoneArea {
                    first,
                    count,
                    scissor,
                    ..
                } => {
                    let first = *first;
                    let count = *count;
                    let scissor = *scissor;
                    let dst_first = self.batched_monotone_areas.len() as u32;
                    self.batched_monotone_areas.extend_from_slice(
                        &self.monotone_areas[first as usize..(first + count) as usize],
                    );
                    if can_merge
                        && let Some(EncodedDraw::MonotoneArea {
                            first: rf,
                            count: rc,
                            scissor: rs,
                        }) = self.encoded_draws.last_mut()
                        && *rs == scissor
                        && *rf + *rc == dst_first
                    {
                        *rc += count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::MonotoneArea {
                            first: dst_first,
                            count,
                            scissor,
                        });
                    }
                }
                SpanDraw::UprightGlyph {
                    first,
                    count,
                    atlas_page,
                    scissor,
                    ..
                } => {
                    let first = *first;
                    let count = *count;
                    let atlas_page = *atlas_page;
                    let scissor = *scissor;
                    let dst_first = self.batched_upright_glyphs.len() as u32;
                    self.batched_upright_glyphs.extend_from_slice(
                        &self.upright_glyphs[first as usize..(first + count) as usize],
                    );
                    if can_merge
                        && let Some(EncodedDraw::UprightGlyph {
                            first: rf,
                            count: rc,
                            atlas_page: rp,
                            scissor: rs,
                        }) = self.encoded_draws.last_mut()
                        && *rp == atlas_page
                        && *rs == scissor
                        && *rf + *rc == dst_first
                    {
                        *rc += count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::UprightGlyph {
                            first: dst_first,
                            count,
                            atlas_page,
                            scissor,
                        });
                    }
                }
                SpanDraw::ClipGlyph {
                    first,
                    count,
                    atlas_page,
                    scissor,
                    ..
                } => {
                    let first = *first;
                    let count = *count;
                    let atlas_page = *atlas_page;
                    let scissor = *scissor;
                    let dst_first = self.batched_clip_glyphs.len() as u32;
                    self.batched_clip_glyphs.extend_from_slice(
                        &self.clip_glyphs[first as usize..(first + count) as usize],
                    );
                    if can_merge
                        && let Some(EncodedDraw::ClipGlyph {
                            first: rf,
                            count: rc,
                            atlas_page: rp,
                            scissor: rs,
                        }) = self.encoded_draws.last_mut()
                        && *rp == atlas_page
                        && *rs == scissor
                        && *rf + *rc == dst_first
                    {
                        *rc += count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::ClipGlyph {
                            first: dst_first,
                            count,
                            atlas_page,
                            scissor,
                        });
                    }
                }
                SpanDraw::AnalyticGeneral {
                    first_index,
                    index_count,
                    scissor,
                    inline_clips,
                    inline_clip_count,
                    gradient_box_eligible,
                    ..
                } => {
                    let first_index = *first_index;
                    let index_count = *index_count;
                    let scissor = *scissor;
                    let inline_clips = *inline_clips;
                    let inline_clip_count = *inline_clip_count;
                    let gradient_box_eligible = *gradient_box_eligible;
                    let dst_first = self.batched_vector_indices.len() as u32;
                    self.batched_vector_indices.extend_from_slice(
                        &self.vector_indices
                            [first_index as usize..(first_index + index_count) as usize],
                    );
                    if can_merge
                        && let Some(EncodedDraw::AnalyticGeneral {
                            first_index: rf,
                            index_count: rc,
                            scissor: rs,
                            inline_clips: rcl,
                            inline_clip_count: rcc,
                            gradient_box_eligible: rgb,
                        }) = self.encoded_draws.last_mut()
                        && *rs == scissor
                        && *rcc == inline_clip_count
                        && *rcl == inline_clips
                        && *rgb == gradient_box_eligible
                        && *rf + *rc == dst_first
                    {
                        *rc += index_count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::AnalyticGeneral {
                            first_index: dst_first,
                            index_count,
                            scissor,
                            inline_clips,
                            inline_clip_count,
                            gradient_box_eligible,
                        });
                    }
                }
                SpanDraw::Path {
                    first_index,
                    index_count,
                    atlas_page,
                    scissor,
                    inline_clips,
                    inline_clip_count,
                    solid_only,
                    ..
                } => {
                    let first_index = *first_index;
                    let index_count = *index_count;
                    let atlas_page = *atlas_page;
                    let scissor = *scissor;
                    let inline_clips = *inline_clips;
                    let inline_clip_count = *inline_clip_count;
                    let solid_only = *solid_only;
                    let dst_first = self.batched_path_indices.len() as u32;
                    self.batched_path_indices.extend_from_slice(
                        &self.path_indices
                            [first_index as usize..(first_index + index_count) as usize],
                    );
                    if can_merge
                        && let Some(EncodedDraw::Path {
                            first_index: rf,
                            index_count: rc,
                            atlas_page: rp,
                            scissor: rs,
                            inline_clips: rcl,
                            inline_clip_count: rcc,
                            solid_only: rso,
                        }) = self.encoded_draws.last_mut()
                        && *rp == atlas_page
                        && *rs == scissor
                        && *rcc == inline_clip_count
                        && *rcl == inline_clips
                        && *rso == solid_only
                        && *rf + *rc == dst_first
                    {
                        *rc += index_count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::Path {
                            first_index: dst_first,
                            index_count,
                            atlas_page,
                            scissor,
                            inline_clips,
                            inline_clip_count,
                            solid_only,
                        });
                    }
                }
                SpanDraw::Image {
                    first_index,
                    index_count,
                    bind_group,
                    scissor,
                    premultiplied,
                    uses_inline_clip,
                    inline_clips,
                    inline_clip_count,
                    ..
                } => {
                    let dst_first = self.batched_image_indices.len() as u32;
                    self.batched_image_indices.extend_from_slice(
                        &self.image_indices
                            [*first_index as usize..(*first_index + *index_count) as usize],
                    );
                    self.encoded_draws.push(EncodedDraw::Image {
                        first_index: dst_first,
                        index_count: *index_count,
                        bind_group: bind_group.clone(),
                        scissor: *scissor,
                        premultiplied: *premultiplied,
                        uses_inline_clip: *uses_inline_clip,
                        inline_clips: *inline_clips,
                        inline_clip_count: *inline_clip_count,
                    });
                }
                SpanDraw::GroupPageComposite {
                    page,
                    first_index,
                    index_count,
                    scissor,
                    inline_clips,
                    inline_clip_count,
                    ..
                } => {
                    let page = *page;
                    let first_index = *first_index;
                    let index_count = *index_count;
                    let scissor = *scissor;
                    let inline_clips = *inline_clips;
                    let inline_clip_count = *inline_clip_count;
                    let dst_first = self.batched_image_indices.len() as u32;
                    self.batched_image_indices.extend_from_slice(
                        &self.image_indices
                            [first_index as usize..(first_index + index_count) as usize],
                    );
                    if can_merge
                        && let Some(EncodedDraw::GroupPageComposite {
                            page: rp,
                            first_index: rf,
                            index_count: rc,
                            scissor: rs,
                            inline_clips: rcl,
                            inline_clip_count: rcc,
                        }) = self.encoded_draws.last_mut()
                        && *rp == page
                        && *rs == scissor
                        && *rcc == inline_clip_count
                        && *rcl == inline_clips
                        && *rf + *rc == dst_first
                    {
                        *rc += index_count;
                    } else {
                        self.encoded_draws.push(EncodedDraw::GroupPageComposite {
                            page,
                            first_index: dst_first,
                            index_count,
                            scissor,
                            inline_clips,
                            inline_clip_count,
                        });
                    }
                }
            }
        }
        (draws_start, self.encoded_draws.len())
    }
}

#[inline]
fn layer_requires_materialization(layer: &wire::Layer) -> bool {
    const MATERIALIZING_FLAGS: u32 = SCENE_LAYER_BACKDROP
        | SCENE_LAYER_FORCE_ISOLATION
        | SCENE_LAYER_CACHE_CONTENT
        | SCENE_LAYER_INITIALIZE_FROM_BACKGROUND
        | SCENE_LAYER_IGNORE_ALPHA
        | SCENE_LAYER_PERSPECTIVE;
    (layer.flags & MATERIALIZING_FLAGS) != 0
        || layer.opacity != 1.0
        || layer.blend_mode != BLEND_SRC_OVER
        || layer.mask_resource_index != SCENE_NO_INDEX
        || layer.effect_resource_index != SCENE_NO_INDEX
}

#[inline]
fn is_plain_group_page_layer(layer: &wire::Layer) -> bool {
    const PLAIN_FLAGS: u32 = SCENE_LAYER_BOUNDS | SCENE_LAYER_FORCE_ISOLATION;
    (layer.flags & !PLAIN_FLAGS) == 0
        && layer.blend_mode == BLEND_SRC_OVER
        && layer.mask_resource_index == SCENE_NO_INDEX
        && layer.effect_resource_index == SCENE_NO_INDEX
}

#[inline]
fn is_plain_group_page_command(kind: u32) -> bool {
    matches!(
        kind,
        SCENE_COMMAND_SAVE
            | SCENE_COMMAND_RESTORE
            | SCENE_COMMAND_DRAW_ANALYTIC
            | SCENE_COMMAND_DRAW_PATH
            | SCENE_COMMAND_DRAW_GLYPH_RUN
            | SCENE_COMMAND_DRAW_IMAGE
            | SCENE_COMMAND_DRAW_GEOMETRY
            | SCENE_COMMAND_DRAW_STROKE_BATCH
            | SCENE_COMMAND_DRAW_POINT_BATCH
            | SCENE_COMMAND_DRAW_VERTEX_MESH
    )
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
            if axis_area { 5.0 } else { 2.0 },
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
        PRIMITIVE_SHADOW => 28.0f32,
        _ => 0.0f32,
    };
    let shape_type = if (p.flags & PRIMITIVE_FLAG_EDGE_ALIASED) != 0 {
        shape_type_base + 1000.0
    } else {
        shape_type_base
    };
    let corner_radius = if p.kind == PRIMITIVE_ROUNDED_RECTANGLE || p.kind == PRIMITIVE_SHADOW {
        let max_r = hw.min(hh).max(0.0);
        if p.corner_radius.is_finite() && max_r.is_finite() {
            p.corner_radius.clamp(0.0, max_r)
        } else {
            0.0
        }
    } else {
        p.corner_radius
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
            corner_radius,
            stroke_thickness: p.stroke_thickness,
            shape_type,
        });
    }
    indices.extend_from_slice(&[base, base + 1, base + 2, base, base + 2, base + 3]);
}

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
            shape_size: [corners[k][0], corners[k][1]],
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
        stroke_thickness: 0.0,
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
            stroke_thickness: 0.0,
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
        let w0 = u64::from(s.p0.x.to_bits()) | (u64::from(s.p0.y.to_bits()) << 32);
        let w1 = u64::from(s.p1.x.to_bits()) | (u64::from(s.p1.y.to_bits()) << 32);
        let w2 = u64::from(s.p2.x.to_bits()) | (u64::from(s.p2.y.to_bits()) << 32);
        let w3 = u64::from(s.p3.x.to_bits()) | (u64::from(s.p3.y.to_bits()) << 32);
        h = (h ^ w0 ^ u64::from(s.kind)).wrapping_mul(0xBF58_476D_1CE4_E5B9u64);
        h = (h ^ w1).wrapping_mul(0x94D0_49BB_1331_11EBu64);
        h = (h ^ w2).wrapping_mul(0xBF58_476D_1CE4_E5B9u64);
        h = (h ^ w3).wrapping_mul(0x94D0_49BB_1331_11EBu64);
    }
    h ^ (segments.len() as u64)
}

/// Conservative O(1) band/damage-rect culling matching C++ `draw_culled_by_band`
/// (`progpu_native_semantic_render_execution.cpp:990-1075`).
#[inline]
fn cmd_culled_by_scissor(cmd: wire::Command, state: &StateEntry, dpi_scale: f32) -> bool {
    if !(cmd.bounds_width > 0.0
        && cmd.bounds_height > 0.0
        && cmd.bounds_x.is_finite()
        && cmd.bounds_y.is_finite()
        && cmd.bounds_width.is_finite()
        && cmd.bounds_height.is_finite())
    {
        return false;
    }
    let lx0 = cmd.bounds_x;
    let ly0 = cmd.bounds_y;
    let lx1 = lx0 + cmd.bounds_width;
    let ly1 = ly0 + cmd.bounds_height;
    let mut min_x = lx0;
    let mut max_x = lx1;
    let mut min_y = ly0;
    let mut max_y = ly1;
    let t = state.transform;
    let identity_xform = t.m11 == 1.0
        && t.m12 == 0.0
        && t.m21 == 0.0
        && t.m22 == 1.0
        && t.m31 == 0.0
        && t.m32 == 0.0;
    if !identity_xform {
        let cx = [
            lx0 * t.m11 + ly0 * t.m21 + t.m31,
            lx1 * t.m11 + ly0 * t.m21 + t.m31,
            lx0 * t.m11 + ly1 * t.m21 + t.m31,
            lx1 * t.m11 + ly1 * t.m21 + t.m31,
        ];
        let cy = [
            lx0 * t.m12 + ly0 * t.m22 + t.m32,
            lx1 * t.m12 + ly0 * t.m22 + t.m32,
            lx0 * t.m12 + ly1 * t.m22 + t.m32,
            lx1 * t.m12 + ly1 * t.m22 + t.m32,
        ];
        min_x = cx[0];
        max_x = cx[0];
        min_y = cy[0];
        max_y = cy[0];
        for i in 1..4 {
            min_x = min_x.min(cx[i]);
            max_x = max_x.max(cx[i]);
            min_y = min_y.min(cy[i]);
            max_y = max_y.max(cy[i]);
        }
    }
    const MARGIN: f32 = 8.0;
    let px0 = min_x * dpi_scale - MARGIN;
    let py0 = min_y * dpi_scale - MARGIN;
    let px1 = max_x * dpi_scale + MARGIN;
    let py1 = max_y * dpi_scale + MARGIN;
    let sx0 = state.scissor.x as f32;
    let sy0 = state.scissor.y as f32;
    let sx1 = state.scissor.x.saturating_add(state.scissor.width) as f32;
    let sy1 = state.scissor.y.saturating_add(state.scissor.height) as f32;
    px1 <= sx0 || px0 >= sx1 || py1 <= sy0 || py0 >= sy1
}

#[cfg(test)]
mod compiler_regression_tests {
    use super::*;

    #[test]
    fn hash_wire_segments_depends_on_cubic_control_points_p2_p3() {
        let s1 = wire::PathSegment {
            kind: 3,
            p0: wire::Point { x: 0.0, y: 0.0 },
            p1: wire::Point { x: 10.0, y: 0.0 },
            p2: wire::Point { x: 20.0, y: 30.0 },
            p3: wire::Point { x: 40.0, y: 50.0 },
            ..Default::default()
        };

        let mut s2 = s1;
        s2.p2.x = 25.0;
        let mut s3 = s1;
        s3.p3.y = 55.0;

        let h1 = hash_wire_segments(&[s1]);
        let h2 = hash_wire_segments(&[s2]);
        let h3 = hash_wire_segments(&[s3]);
        assert_ne!(h1, h2, "hash_wire_segments must include p2");
        assert_ne!(h1, h3, "hash_wire_segments must include p3");
    }

    #[test]
    fn cmd_culled_by_scissor_culls_translated_offscreen_and_saturates_scissor() {
        let cmd = wire::Command {
            bounds_x: 10.0,
            bounds_y: 10.0,
            bounds_width: 20.0,
            bounds_height: 20.0,
            ..Default::default()
        };

        // Translated far off-screen to the right: previously failed to cull because
        // min_x/max_x were initialized from untransformed local bounds [10, 30].
        let translated_offscreen = StateEntry {
            transform: wire::Affine2d {
                m11: 1.0,
                m12: 0.0,
                m21: 0.0,
                m22: 1.0,
                m31: 500.0,
                m32: 0.0,
            },
            opacity: 1.0,
            scissor: ScissorRect {
                x: 0,
                y: 0,
                width: 100,
                height: 100,
            },
            inline_clips: [0; 4],
            inline_clip_count: 0,
            mask_res: 0,
        };
        assert!(cmd_culled_by_scissor(cmd, &translated_offscreen, 1.0));

        // Scissor with x + width > u32::MAX must saturate instead of wrapping below px0.
        let saturated_scissor = StateEntry {
            transform: wire::Affine2d {
                m11: 1.0,
                m12: 0.0,
                m21: 0.0,
                m22: 1.0,
                m31: 0.0,
                m32: 0.0,
            },
            opacity: 1.0,
            scissor: ScissorRect {
                x: 5,
                y: 5,
                width: u32::MAX,
                height: u32::MAX,
            },
            inline_clips: [0; 4],
            inline_clip_count: 0,
            mask_res: 0,
        };
        assert!(!cmd_culled_by_scissor(cmd, &saturated_scissor, 1.0));
    }
}
