//! High-performance synchronous pure-Rust ProGPU native engine (`NativeEngine`).
//!
//! Direct port of the C++ `ProGPU.Native` v2 / Round 2-4 / PR #511-#515 architecture:
//! - Zero per-frame GPU buffer allocations on warm frames (persistent `GrowBuffer` + `RangeUploadMirror`)
//! - Shared device-level lazy split WGSL pipeline cache (`SharedPipelineCache` + `prewarm`)
//! - 64-byte instanced `NativeSolidBox.wgsl` (`fs_main` + blend-disabled `fs_opaque`)
//! - 32-byte instanced `NativeStroke.wgsl` with monotone sparkline envelope thinning
//! - 32-byte compact `TextUpright.wgsl` & `NativeTextClip.wgsl` with inline 0..4 analytic clips
//! - Tiled `PathRasterizer.wgsl` compute (`cs_tiled_*`) + `NativePathScatter.wgsl` + `PathAtlasCache`
//! - Content-keyed inline image texture & bind group cache (2-frame TTL) + `NativeTextureRetainedUnmasked.wgsl`
//! - Level-ordered cross-family span batching (`LevelGrid` + `(level << 3) | family` sort)
//! - 3x3 projective perspective layers (PR #512), `PRESERVE_TARGET` root slot seeding (PR #511),
//!   `DAMAGE_RECT` band rendering, `set_present_copy` encoder fusion, retained group-tree deltas,
//!   and GPU `NativeLayerEffects` (`NativeLayerEffect*.wgsl`).

pub mod asd;
mod atlas;
mod compiler;
mod draw_bounds;
pub mod hdr;
pub mod layer_effects_gpu;
mod pipelines;
mod range_upload;
mod records;
pub mod rhi;
mod stream;
pub mod video;

pub use asd::{
    ASD_SCHEMA_VERSION, ASD_SODB_MAGIC, AcoShaderAudit, CLOSED_PSO_FAMILY_COUNT, COOKED_PACK_MAGIC,
    CookedShaderFormat, DX12_PIPELINE_LIB_MAGIC, SodbPsoEntry, audit_wgsl_for_aco,
    decode_asd_archive, encode_asd_archive, enumerate_closed_pso_matrix,
};
pub use compiler::NativeExternalImageView;
pub use hdr::{
    ColorVisionMode, ColorVisionOptions, FsrUpscaleMode, HdrColorSpace, HdrCompositeMode,
    HdrOptions, UpscaleOptions, apply_color_vision_rgb, bt709_to_bt2020, linear_nits_to_st2084_pq,
    scrgb_from_srgb_nits, srgb_to_linear,
};
pub use layer_effects_gpu::{
    LAYER_EFFECT_MAX_KERNEL_SIDE, LAYER_EFFECT_MAX_LIGHTS, LAYER_EFFECT_MAX_PROGRAM_IMAGES,
    LayerColorMatrixParams, LayerCompositeParams, LayerConvolutionParams, LayerEffectTarget,
    LayerFactorMultiplyParams, LayerLightParams, LayerLightingParams, LayerMaterialNoiseParams,
    NativeLayerEffectProgram, NativeLayerEffects,
};
pub use pipelines::{
    EnginePipelineLayoutKind, NativeFrameCounters, NativePipelineRecordInfo, NativePrewarmStatus,
    ShaderModuleFactory, ShaderStageKind, SharedPipelineCache, StageShaderModuleFactory,
    StageShaderRequest,
};
pub use rhi::{
    ExternalCommandBackend, FrameAllocStats, MemoryBudgetOptions, ProfilerBackend,
    ProfilerMarkerEvent, RHI_DEFAULT_RING_BYTES_PER_FRAME, RHI_MAX_FRAMES_IN_FLIGHT,
    RHI_MIN_UPLOAD_ALIGNMENT, ResourceBarrierTracker, RingSlice, TrackedBarrier, UploadRingArena,
};
pub use stream::{NativeGroupDeltaMetrics, NativeGroupInfo};
pub use video::{
    VideoColorMatrix, VideoPixelFormat, VideoSurfaceDescriptor, VideoTransferFunction,
    st2084_pq_to_linear_nits, ycbcr_to_rgb,
};

use atlas::{GlyphAtlas, ImageTextureCache, PathAtlas, build_texture_bind_group};
use compiler::{CompiledLayerEffect, CompiledOp, CompilerScratch, EncodedDraw, ScissorRect};
use pipelines::{PipelineKey, needs_advanced_blend};
use range_upload::GrowBuffer;
use records::*;
use stream::{BorrowedStream, GroupTree};

#[cfg(test)]
pub(crate) use range_upload::{align_up_u64, align_up_usize};
#[cfg(test)]
pub(crate) use records::pack_f16;

use crate::{
    Error,
    native_scene::{
        NativeGlyphOutlineRegistry,
        execution::validate_engine_flags,
        frame_profiler,
        wire::{self, constants::*},
    },
};
use std::{
    collections::HashMap,
    sync::Arc,
    thread::{self, ThreadId},
    time::Instant,
};

fn alloc_render_pass_ts(
    enabled: bool,
    pass_count: usize,
    profiler: Option<&mut frame_profiler::GpuTimestampProfiler>,
) -> (u32, u32, Option<wgpu::RenderPassTimestampWrites<'_>>) {
    if enabled
        && pass_count < frame_profiler::PGFC_MAX_PASSES as usize
        && let Some(tp) = profiler
        && let Some((b, e, w)) = tp.render_pass_timestamp_writes()
    {
        return (b, e, Some(w));
    }
    (
        frame_profiler::PGFC_NO_TIMESTAMP_SLOT,
        frame_profiler::PGFC_NO_TIMESTAMP_SLOT,
        None,
    )
}

fn alloc_compute_pass_ts(
    enabled: bool,
    pass_count: usize,
    profiler: Option<&mut frame_profiler::GpuTimestampProfiler>,
) -> (u32, u32, Option<wgpu::ComputePassTimestampWrites<'_>>) {
    if enabled
        && pass_count < frame_profiler::PGFC_MAX_PASSES as usize
        && let Some(tp) = profiler
        && let Some((b, e, w)) = tp.compute_pass_timestamp_writes()
    {
        return (b, e, Some(w));
    }
    (
        frame_profiler::PGFC_NO_TIMESTAMP_SLOT,
        frame_profiler::PGFC_NO_TIMESTAMP_SLOT,
        None,
    )
}

macro_rules! profile_render_ts {
    ($engine:expr) => {
        alloc_render_pass_ts(
            $engine.frame_capture_enabled,
            $engine.frame_capture_passes.len(),
            $engine.timestamp_profiler.as_mut(),
        )
    };
}

macro_rules! profile_compute_ts {
    ($engine:expr) => {
        alloc_compute_pass_ts(
            $engine.frame_capture_enabled,
            $engine.frame_capture_passes.len(),
            $engine.timestamp_profiler.as_mut(),
        )
    };
}

/// Frame submission parameters matching `progpu_native_scene_frame`.
#[derive(Clone, Copy, Debug)]
pub struct NativeEngineFrame {
    /// Target width in physical pixels.
    pub width: u32,
    /// Target height in physical pixels.
    pub height: u32,
    /// Display DPI scale factor (`> 0.0`).
    pub dpi_scale: f32,
    /// Clear color used when `preserve_target` is false.
    pub clear_color: [f32; 4],
    /// Preserve existing target contents (`PROGPU_NATIVE_SCENE_FRAME_PRESERVE_TARGET`).
    pub preserve_target: bool,
    /// Optional physical pixel damage/band rectangle (`PROGPU_NATIVE_SCENE_FRAME_DAMAGE_RECT`).
    pub damage_rect: Option<[u32; 4]>,
    /// Caller already spatially pre-culled the stream to `damage_rect`
    /// (`PROGPU_NATIVE_SCENE_FRAME_BAND_PRECULLED`). Keeps exact hardware band
    /// scissors while skipping redundant per-command bounding-box culling.
    /// Requires `damage_rect.is_some()`.
    pub band_preculled: bool,
}

impl Default for NativeEngineFrame {
    fn default() -> Self {
        Self {
            width: 1,
            height: 1,
            dpi_scale: 1.0,
            clear_color: [0.0, 0.0, 0.0, 0.0],
            preserve_target: false,
            damage_rect: None,
            band_preculled: false,
        }
    }
}

/// One horizontal physical-row strip `[y0, y1)` produced by [`compute_band_splits`].
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NativeBandRange {
    /// Zero-based index of this band from the top of the target.
    pub band_index: usize,
    /// Inclusive top physical row of the band.
    pub y0: u32,
    /// Exclusive bottom physical row of the band (`y1 > y0`).
    pub y1: u32,
}

/// Borrowed descriptor for one pre-culled horizontal render band `[y0, y1)`.
#[derive(Clone, Copy, Debug)]
pub struct NativeSceneBand<'a> {
    /// Inclusive top physical row of the band.
    pub y0: u32,
    /// Exclusive bottom physical row of the band (`y1 > y0`).
    pub y1: u32,
    /// Caller-owned PGS1 scene stream containing only commands intersecting `[y0, y1)`.
    pub stream: &'a [u8],
}

/// Computes monotonic horizontal band split edges covering `[0, height]` with
/// `splits[0] == 0` and `*splits.last() == height`. Interior splits align to
/// `align` while guaranteeing every band has at least `min_band_height` rows.
pub fn compute_band_splits(
    height: u32,
    requested_bands: usize,
    align: u32,
    min_band_height: u32,
) -> Vec<u32> {
    if height == 0 {
        return vec![0, 0];
    }
    let safe_min = min_band_height.max(1);
    let max_bands = (height / safe_min).max(1) as usize;
    let bands = requested_bands.max(1).min(max_bands);
    if bands <= 1 {
        return vec![0, height];
    }
    let safe_align = align.max(1);
    let mut splits = Vec::with_capacity(bands + 1);
    splits.push(0);
    for i in 1..bands {
        let raw = ((height as u64 * i as u64) / bands as u64) as u32;
        let aligned = (raw / safe_align) * safe_align;
        let min_y = splits[i - 1] + safe_min;
        let remaining = ((bands - i) as u32).saturating_mul(safe_min);
        let max_y = height.saturating_sub(remaining).max(min_y);
        splits.push(aligned.clamp(min_y, max_y));
    }
    splits.push(height);
    splits
}

/// Filters horizontal band splits against an optional dirty row span `[dy0, dy1)`.
pub fn active_bands_for_dirty_rows(
    splits: &[u32],
    dirty_rows: Option<(i32, i32)>,
) -> Vec<NativeBandRange> {
    if splits.len() < 2 {
        return Vec::new();
    }
    let mut active = Vec::with_capacity(splits.len() - 1);
    for (band_index, pair) in splits.windows(2).enumerate() {
        let (y0, y1) = (pair[0], pair[1]);
        if y1 <= y0 {
            continue;
        }
        if let Some((dy0, dy1)) = dirty_rows
            && ((y1 as i64) <= (dy0 as i64) || (y0 as i64) >= (dy1 as i64))
        {
            continue;
        }
        active.push(NativeBandRange { band_index, y0, y1 });
    }
    active
}

#[derive(Clone, Copy)]
enum SpanTarget {
    Root,
    LayerSlot(usize),
    GroupPage(usize),
    MaskSlot,
}

struct LayerSlot {
    format: wgpu::TextureFormat,
    width: u32,
    height: u32,
    tex_width: u32,
    tex_height: u32,
    last_uniform_key: (u32, u32, u32),
    texture: wgpu::Texture,
    view: wgpu::TextureView,
    sample_bg: wgpu::BindGroup,
    uniform_buf: wgpu::Buffer,
    frame_only_bg: wgpu::BindGroup,
    fast_bg: Option<wgpu::BindGroup>,
    fast_clip_gen: u64,
    text_clip_bg: Option<wgpu::BindGroup>,
    text_style_gen: u64,
    text_clip_gen: u64,
    vector_bg: Option<wgpu::BindGroup>,
    vector_brush_gen: u64,
    vector_stop_gen: u64,
    scratch_tex: Option<wgpu::Texture>,
    scratch_view: Option<wgpu::TextureView>,
    scratch_tex2: Option<wgpu::Texture>,
    scratch_view2: Option<wgpu::TextureView>,
    scratch_src_tex: Option<wgpu::Texture>,
    scratch_src_view: Option<wgpu::TextureView>,
}

impl LayerSlot {
    fn new(
        device: &wgpu::Device,
        pipelines: &SharedPipelineCache,
        sampler: &wgpu::Sampler,
        format: wgpu::TextureFormat,
        width: u32,
        height: u32,
    ) -> Self {
        let w = width.max(1);
        let h = height.max(1);
        let (texture, view) = create_layer_texture(device, format, w, h, "ProGPU layer target");
        let sample_bg = build_texture_bind_group(
            device,
            &pipelines.layouts.texture_binding,
            sampler,
            &view,
            "ProGPU layer sample bg",
        );
        let uniform_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU layer uniforms"),
            size: size_of::<GpuUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let frame_only_bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU layer frame bg"),
            layout: &pipelines.layouts.frame_only,
            entries: &[wgpu::BindGroupEntry {
                binding: 0,
                resource: uniform_buf.as_entire_binding(),
            }],
        });
        Self {
            format,
            width: w,
            height: h,
            tex_width: w,
            tex_height: h,
            last_uniform_key: (0, 0, 0),
            texture,
            view,
            sample_bg,
            uniform_buf,
            frame_only_bg,
            fast_bg: None,
            fast_clip_gen: u64::MAX,
            text_clip_bg: None,
            text_style_gen: u64::MAX,
            text_clip_gen: u64::MAX,
            vector_bg: None,
            vector_brush_gen: u64::MAX,
            vector_stop_gen: u64::MAX,
            scratch_tex: None,
            scratch_view: None,
            scratch_tex2: None,
            scratch_view2: None,
            scratch_src_tex: None,
            scratch_src_view: None,
        }
    }

    /// Exact texture resize (used for persistent group pages, root dest slot, and effect layers).
    /// Returns `true` if a new GPU texture was allocated.
    fn ensure_size(
        &mut self,
        device: &wgpu::Device,
        pipelines: &SharedPipelineCache,
        sampler: &wgpu::Sampler,
        format: wgpu::TextureFormat,
        width: u32,
        height: u32,
    ) -> bool {
        let w = width.max(1);
        let h = height.max(1);
        self.width = w;
        self.height = h;
        if self.format == format && self.tex_width == w && self.tex_height == h {
            return false;
        }
        let (texture, view) = create_layer_texture(device, format, w, h, "ProGPU layer target");
        self.sample_bg = build_texture_bind_group(
            device,
            &pipelines.layouts.texture_binding,
            sampler,
            &view,
            "ProGPU layer sample bg",
        );
        self.format = format;
        self.texture = texture;
        self.view = view;
        self.tex_width = w;
        self.tex_height = h;
        self.scratch_tex = None;
        self.scratch_view = None;
        self.scratch_tex2 = None;
        self.scratch_view2 = None;
        self.scratch_src_tex = None;
        self.scratch_src_view = None;
        true
    }

    /// Grow-only high-water-mark resize (zero per-layer reallocation when layer sizes vary!).
    /// Returns `true` if a new GPU texture was allocated.
    fn ensure_capacity(
        &mut self,
        device: &wgpu::Device,
        pipelines: &SharedPipelineCache,
        sampler: &wgpu::Sampler,
        format: wgpu::TextureFormat,
        width: u32,
        height: u32,
    ) -> bool {
        let w = width.max(1);
        let h = height.max(1);
        self.width = w;
        self.height = h;
        if self.format == format && w <= self.tex_width && h <= self.tex_height {
            return false;
        }
        let new_w = if self.format == format {
            self.tex_width.max(w)
        } else {
            w
        };
        let new_h = if self.format == format {
            self.tex_height.max(h)
        } else {
            h
        };
        let (texture, view) =
            create_layer_texture(device, format, new_w, new_h, "ProGPU layer target");
        self.sample_bg = build_texture_bind_group(
            device,
            &pipelines.layouts.texture_binding,
            sampler,
            &view,
            "ProGPU layer sample bg",
        );
        self.format = format;
        self.texture = texture;
        self.view = view;
        self.tex_width = new_w;
        self.tex_height = new_h;
        self.scratch_tex = None;
        self.scratch_view = None;
        self.scratch_tex2 = None;
        self.scratch_view2 = None;
        self.scratch_src_tex = None;
        self.scratch_src_view = None;
        true
    }

    fn ensure_effect_scratch(&mut self, device: &wgpu::Device) {
        let req_w = self.width.max(1);
        let req_h = self.height.max(1);
        let need_src_crop = self.tex_width != req_w || self.tex_height != req_h;
        let main_ok = self.scratch_tex.as_ref().is_some_and(|t| {
            let ext = t.size();
            ext.width == req_w && ext.height == req_h
        });
        if !main_ok {
            let make = |label| {
                let t = device.create_texture(&wgpu::TextureDescriptor {
                    label: Some(label),
                    size: wgpu::Extent3d {
                        width: req_w,
                        height: req_h,
                        depth_or_array_layers: 1,
                    },
                    mip_level_count: 1,
                    sample_count: 1,
                    dimension: wgpu::TextureDimension::D2,
                    format: wgpu::TextureFormat::Rgba8Unorm,
                    usage: wgpu::TextureUsages::TEXTURE_BINDING
                        | wgpu::TextureUsages::STORAGE_BINDING
                        | wgpu::TextureUsages::COPY_SRC
                        | wgpu::TextureUsages::COPY_DST,
                    view_formats: &[],
                    texture_binding_view_dimension: None,
                });
                let v = t.create_view(&Default::default());
                (t, v)
            };
            let (t1, v1) = make("ProGPU effect scratch 1");
            let (t2, v2) = make("ProGPU effect scratch 2");
            self.scratch_tex = Some(t1);
            self.scratch_view = Some(v1);
            self.scratch_tex2 = Some(t2);
            self.scratch_view2 = Some(v2);
        }
        if need_src_crop {
            let src_ok = self.scratch_src_tex.as_ref().is_some_and(|t| {
                let ext = t.size();
                ext.width == req_w && ext.height == req_h
            });
            if !src_ok {
                let t = device.create_texture(&wgpu::TextureDescriptor {
                    label: Some("ProGPU effect scratch src"),
                    size: wgpu::Extent3d {
                        width: req_w,
                        height: req_h,
                        depth_or_array_layers: 1,
                    },
                    mip_level_count: 1,
                    sample_count: 1,
                    dimension: wgpu::TextureDimension::D2,
                    format: wgpu::TextureFormat::Rgba8Unorm,
                    usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
                    view_formats: &[],
                    texture_binding_view_dimension: None,
                });
                let v = t.create_view(&Default::default());
                self.scratch_src_tex = Some(t);
                self.scratch_src_view = Some(v);
            }
        }
    }
}

/// Dynamic-offset uniform binding for a single analytic mask or 2..4 mask chain.
#[derive(Clone, Copy)]
enum MaskBinding {
    Single(u32),
    Chain(u32, u32),
}

/// High-performance synchronous pure-Rust ProGPU engine for one `wgpu::TextureFormat`.
pub struct NativeEngine {
    device: wgpu::Device,
    queue: wgpu::Queue,
    format: wgpu::TextureFormat,
    _engine_flags: u64,
    owner_thread: ThreadId,
    pipelines: Arc<SharedPipelineCache>,
    /// Thread-local cache of resolved render pipelines so hot span encoding never acquires
    /// `SharedPipelineCache`'s global mutex after initial warm-up.
    local_render_pipelines: HashMap<PipelineKey, wgpu::RenderPipeline>,
    glyph_outlines: NativeGlyphOutlineRegistry,

    // Persistent atlases and caches
    glyph_atlas: GlyphAtlas,
    path_atlas: PathAtlas,
    image_cache: ImageTextureCache,
    _sentinel_texture: wgpu::Texture,
    _sentinel_view: wgpu::TextureView,
    sentinel_sampler: wgpu::Sampler,
    sentinel_tex_bg: wgpu::BindGroup,

    // Persistent grow-only GPU buffers with dirty-range partial uploads
    root_uniform_buf: wgpu::Buffer,
    last_root_uniforms: Option<[u8; size_of::<GpuUniforms>()]>,
    root_frame_bg: wgpu::BindGroup,
    mask_uniform_align: usize,
    mask_uniform_buf: GrowBuffer,
    mask_uniform_bytes: Vec<u8>,
    mask_single_bg: Option<wgpu::BindGroup>,
    mask_chain_bg: Option<wgpu::BindGroup>,
    mask_bg_gen: u64,
    span_mask_bindings: Vec<Option<MaskBinding>>,
    brush_buf: GrowBuffer,
    stop_buf: GrowBuffer,
    style_buf: GrowBuffer,
    inline_clip_buf: GrowBuffer,
    solid_box_buf: GrowBuffer,
    stroke_buf: GrowBuffer,
    monotone_area_buf: GrowBuffer,
    upright_glyph_buf: GrowBuffer,
    clip_glyph_buf: GrowBuffer,
    vector_vertex_buf: GrowBuffer,
    vector_index_buf: GrowBuffer,
    path_vertex_buf: GrowBuffer,
    path_index_buf: GrowBuffer,
    image_vertex_buf: GrowBuffer,
    image_index_buf: GrowBuffer,
    layer_vertex_buf: GrowBuffer,
    layer_uniform_staging_buf: GrowBuffer,
    layer_index_buf: wgpu::Buffer,

    // Cached root bind groups (invalidated only when buffer generations advance)
    root_fast_bg: Option<wgpu::BindGroup>,
    root_fast_clip_gen: u64,
    root_text_clip_bg: Option<wgpu::BindGroup>,
    root_text_style_gen: u64,
    root_text_clip_gen: u64,
    root_vector_bg: Option<wgpu::BindGroup>,
    root_vector_brush_gen: u64,
    root_vector_stop_gen: u64,

    // Pooled layer slots, pre-rendered group pages & root destination-sampling backing slot (PR #511)
    layer_slots: Vec<LayerSlot>,
    group_page_slots: Vec<LayerSlot>,
    mask_slot: Option<LayerSlot>,
    root_dest_slot: Option<LayerSlot>,
    dest_snapshot_slot: Option<LayerSlot>,

    // Retained scene state, external images, group tree, and present copy fusion
    retained_scenes: HashMap<u64, Vec<u8>>,
    active_scene_id: u64,
    external_images: Vec<NativeExternalImageView>,
    group_trees: HashMap<u64, GroupTree>,
    pending_present_copy: Option<(wgpu::Texture, wgpu::Texture)>,

    // Reusable compiler scratch & telemetry
    scratch: CompilerScratch,
    counters: NativeFrameCounters,
    last_published_counters: NativeFrameCounters,
    last_layer_metrics: wire::LayerMetrics,
    last_scene_metrics: wire::Metrics,
    last_frame_metrics: wire::FrameMetrics,

    // Deterministic frame capture, WebGPU timestamp profiler & overdraw heatmap state
    timestamp_profiler: Option<frame_profiler::GpuTimestampProfiler>,
    overdraw_pipeline: Option<frame_profiler::GpuOverdrawHeatmapPipeline>,
    frame_capture_enabled: bool,
    frame_capture_budget: frame_profiler::FrameMemoryBudgetPolicy,
    frame_capture_text_proof_digest: u64,
    frame_capture_geometry_proof_digest: u64,
    frame_capture_peak_gpu_bytes: u64,
    frame_capture_passes: Vec<frame_profiler::FramePassRecord>,
    last_captured_stream: Vec<u8>,
    last_frame_capture: Option<frame_profiler::FrameGraphCapture>,
}

impl NativeEngine {
    /// Creates a new `NativeEngine` with its own `SharedPipelineCache`.
    pub fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        format: wgpu::TextureFormat,
        engine_flags: u64,
    ) -> Result<Self, Error> {
        let shared = SharedPipelineCache::new(device);
        Self::new_shared(device, queue, format, engine_flags, shared)
    }

    /// Creates a new `NativeEngine` sharing `pipelines` with sibling engines on the same device
    /// (e.g., macOS multi-band workers or RGBA8 + BGRA8 engines).
    pub fn new_shared(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        format: wgpu::TextureFormat,
        engine_flags: u64,
        pipelines: Arc<SharedPipelineCache>,
    ) -> Result<Self, Error> {
        validate_engine_flags(engine_flags)?;
        let initial_atlas = if (engine_flags & u64::from(ENGINE_MEMORY_PROFILE_BROWSER)) != 0 {
            512
        } else {
            1024
        };
        let glyph_atlas = GlyphAtlas::new(initial_atlas);
        let path_atlas = PathAtlas::new(initial_atlas);
        let image_cache = ImageTextureCache::new(device);

        let sentinel_texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("ProGPU sentinel texture"),
            size: wgpu::Extent3d {
                width: 1,
                height: 1,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let sentinel_view = sentinel_texture.create_view(&Default::default());
        let sentinel_sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("ProGPU sentinel sampler"),
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            ..Default::default()
        });
        let sentinel_tex_bg = build_texture_bind_group(
            device,
            &pipelines.layouts.texture_binding,
            &sentinel_sampler,
            &sentinel_view,
            "ProGPU sentinel tex bg",
        );

        let root_uniform_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU root uniforms"),
            size: size_of::<GpuUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let root_frame_bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU root frame bg"),
            layout: &pipelines.layouts.frame_only,
            entries: &[wgpu::BindGroupEntry {
                binding: 0,
                resource: root_uniform_buf.as_entire_binding(),
            }],
        });

        let layer_index_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU layer quad indices"),
            size: 24,
            usage: wgpu::BufferUsages::INDEX,
            mapped_at_creation: true,
        });
        if let Ok(mut mapped) = layer_index_buf.slice(..).get_mapped_range_mut() {
            mapped.copy_from_slice(bytemuck::cast_slice(&[0u32, 1, 2, 0, 2, 3]));
        }
        layer_index_buf.unmap();

        let small = (engine_flags & u64::from(ENGINE_MEMORY_PROFILE_BROWSER)) != 0;
        let v_init = if small { 16 * 1024 } else { 64 * 1024 };
        let i_init = if small { 4 * 1024 } else { 16 * 1024 };
        let mask_uniform_align =
            device.limits().min_uniform_buffer_offset_alignment.max(256) as usize;

        Ok(Self {
            device: device.clone(),
            queue: queue.clone(),
            format,
            _engine_flags: engine_flags,
            owner_thread: thread::current().id(),
            pipelines,
            local_render_pipelines: HashMap::with_capacity(32),
            glyph_outlines: NativeGlyphOutlineRegistry::new(),
            glyph_atlas,
            path_atlas,
            image_cache,
            _sentinel_texture: sentinel_texture,
            _sentinel_view: sentinel_view,
            sentinel_sampler,
            sentinel_tex_bg,
            root_uniform_buf,
            last_root_uniforms: None,
            root_frame_bg,
            mask_uniform_align,
            mask_uniform_buf: GrowBuffer::new(
                "ProGPU mask uniforms",
                wgpu::BufferUsages::UNIFORM,
                16 * 1024,
            ),
            mask_uniform_bytes: Vec::new(),
            mask_single_bg: None,
            mask_chain_bg: None,
            mask_bg_gen: u64::MAX,
            span_mask_bindings: Vec::new(),
            brush_buf: GrowBuffer::new("ProGPU brushes", wgpu::BufferUsages::STORAGE, 16 * 1024),
            stop_buf: GrowBuffer::new("ProGPU stops", wgpu::BufferUsages::STORAGE, 4 * 1024),
            style_buf: GrowBuffer::new("ProGPU text styles", wgpu::BufferUsages::STORAGE, 4 * 1024),
            inline_clip_buf: GrowBuffer::new(
                "ProGPU inline clips",
                wgpu::BufferUsages::STORAGE,
                4 * 1024,
            ),
            solid_box_buf: GrowBuffer::new(
                "ProGPU solid boxes",
                wgpu::BufferUsages::VERTEX,
                v_init,
            ),
            stroke_buf: GrowBuffer::new("ProGPU strokes", wgpu::BufferUsages::VERTEX, v_init),
            monotone_area_buf: GrowBuffer::new(
                "ProGPU monotone areas",
                wgpu::BufferUsages::VERTEX,
                v_init,
            ),
            upright_glyph_buf: GrowBuffer::new(
                "ProGPU upright glyphs",
                wgpu::BufferUsages::VERTEX,
                v_init,
            ),
            clip_glyph_buf: GrowBuffer::new(
                "ProGPU clip glyphs",
                wgpu::BufferUsages::VERTEX,
                v_init,
            ),
            vector_vertex_buf: GrowBuffer::new(
                "ProGPU vector verts",
                wgpu::BufferUsages::VERTEX,
                v_init,
            ),
            vector_index_buf: GrowBuffer::new(
                "ProGPU vector idx",
                wgpu::BufferUsages::INDEX,
                i_init,
            ),
            path_vertex_buf: GrowBuffer::new(
                "ProGPU path verts",
                wgpu::BufferUsages::VERTEX,
                v_init,
            ),
            path_index_buf: GrowBuffer::new("ProGPU path idx", wgpu::BufferUsages::INDEX, i_init),
            image_vertex_buf: GrowBuffer::new(
                "ProGPU image verts",
                wgpu::BufferUsages::VERTEX,
                i_init,
            ),
            image_index_buf: GrowBuffer::new(
                "ProGPU image idx",
                wgpu::BufferUsages::INDEX,
                4 * 1024,
            ),
            layer_vertex_buf: GrowBuffer::new(
                "ProGPU layer verts",
                wgpu::BufferUsages::VERTEX,
                4 * 1024,
            ),
            layer_uniform_staging_buf: GrowBuffer::new(
                "ProGPU layer uniform staging",
                wgpu::BufferUsages::COPY_SRC,
                4 * 1024,
            ),
            layer_index_buf,
            root_fast_bg: None,
            root_fast_clip_gen: u64::MAX,
            root_text_clip_bg: None,
            root_text_style_gen: u64::MAX,
            root_text_clip_gen: u64::MAX,
            root_vector_bg: None,
            root_vector_brush_gen: u64::MAX,
            root_vector_stop_gen: u64::MAX,
            layer_slots: Vec::new(),
            group_page_slots: Vec::new(),
            mask_slot: None,
            root_dest_slot: None,
            dest_snapshot_slot: None,
            retained_scenes: HashMap::new(),
            active_scene_id: 0,
            external_images: Vec::new(),
            group_trees: HashMap::new(),
            pending_present_copy: None,
            scratch: CompilerScratch::default(),
            counters: NativeFrameCounters::default(),
            last_published_counters: NativeFrameCounters::default(),
            last_layer_metrics: wire::LayerMetrics::default(),
            last_scene_metrics: wire::Metrics::default(),
            last_frame_metrics: wire::FrameMetrics::default(),
            timestamp_profiler: None,
            overdraw_pipeline: None,
            frame_capture_enabled: false,
            frame_capture_budget: frame_profiler::FrameMemoryBudgetPolicy::default(),
            frame_capture_text_proof_digest: 0,
            frame_capture_geometry_proof_digest: 0,
            frame_capture_peak_gpu_bytes: 0,
            frame_capture_passes: Vec::new(),
            last_captured_stream: Vec::new(),
            last_frame_capture: None,
        })
    }

    /// Borrows the shared pipeline cache so sibling engines share compiled shaders and pipelines.
    pub fn shared_pipelines(&self) -> Arc<SharedPipelineCache> {
        self.pipelines.clone()
    }

    /// Borrows the engine's `wgpu::Device`.
    pub fn device(&self) -> &wgpu::Device {
        &self.device
    }

    /// Borrows the engine's `wgpu::Queue`.
    pub fn queue(&self) -> &wgpu::Queue {
        &self.queue
    }

    /// Returns the color target format this engine was created for.
    pub fn target_format(&self) -> wgpu::TextureFormat {
        self.format
    }

    /// Adopts the calling thread as owner (for cross-thread compositor handoff under lock).
    pub fn adopt_owner_thread(&mut self) {
        self.owner_thread = thread::current().id();
    }

    /// Registers keyed glyph outlines for `PROGPU_NATIVE_SCENE_GLYPH_OUTLINE_KEYS` runs.
    pub fn register_glyph_outlines(
        &mut self,
        outlines: &[wire::RegisteredGlyphOutline],
        segments: &[wire::PathSegment],
    ) -> Result<(), Error> {
        self.glyph_outlines
            .register(outlines, segments)
            .map_err(|_| Error::InvalidInput)
    }

    /// Releases all registered outlines for `face_id`.
    pub fn release_glyph_face(&mut self, face_id: u64) -> Result<(), Error> {
        self.glyph_outlines
            .release_face(face_id)
            .map_err(|_| Error::InvalidInput)
    }

    /// Binds external same-device texture views for the next render call.
    pub fn bind_external_images(&mut self, bindings: Vec<NativeExternalImageView>) {
        self.external_images = bindings;
        self.external_images.sort_by_key(|b| b.resource_id);
    }

    /// Installs a retained copy of `stream` keyed by its header `scene_id`.
    pub fn update_scene(&mut self, stream: &[u8]) -> Result<(), Error> {
        let parsed = BorrowedStream::parse(stream)?;
        let id = parsed.header().scene_id;
        let entry = self.retained_scenes.entry(id).or_default();
        entry.clear();
        entry.extend_from_slice(stream);
        self.active_scene_id = id;
        Ok(())
    }

    /// Releases a retained scene snapshot and its group tree.
    pub fn release_scene(&mut self, scene_id: u64) {
        self.retained_scenes.remove(&scene_id);
        self.group_trees.remove(&scene_id);
    }

    /// Applies an atomic `PROGPU_NATIVE_SCENE_FLAG_GROUP_DELTA` update to a retained group tree.
    pub fn apply_group_delta(&mut self, delta: &[u8]) -> Result<NativeGroupDeltaMetrics, Error> {
        let parsed = BorrowedStream::parse(delta)?;
        let scene_id = parsed.header().scene_id;
        let tree = self.group_trees.entry(scene_id).or_default();
        let metrics = tree.apply_delta(parsed)?;
        self.active_scene_id = scene_id;
        Ok(metrics)
    }

    /// Queries metadata for a single group in a retained scene tree.
    pub fn get_group(&self, scene_id: u64, group_id: u64) -> Option<NativeGroupInfo> {
        self.group_trees.get(&scene_id)?.info(group_id)
    }

    /// Schedules a full-frame texture-to-texture copy fused onto the end of the next render
    /// command encoder (single `queue.submit` for render + present copy!).
    pub fn set_present_copy(&mut self, source: wgpu::Texture, destination: wgpu::Texture) {
        self.pending_present_copy = Some((source, destination));
    }

    /// Clears any queued present copy (e.g. if rendering fails before submission).
    pub fn clear_present_copy(&mut self) {
        self.pending_present_copy = None;
    }

    /// Enables or disables deterministic `PGFC` v1 frame capture, WebGPU timestamp queries,
    /// overdraw heatmap capture, and memory budget enforcement on subsequent frames.
    pub fn set_frame_capture_enabled(
        &mut self,
        enabled: bool,
        budget: frame_profiler::FrameMemoryBudgetPolicy,
    ) -> Result<(), frame_profiler::FrameCaptureError> {
        if !budget.is_valid() {
            return Err(frame_profiler::FrameCaptureError::InvalidBudgetPolicy);
        }
        self.frame_capture_enabled = enabled;
        self.frame_capture_budget = budget;
        if enabled {
            if self.timestamp_profiler.is_none() {
                self.timestamp_profiler =
                    Some(frame_profiler::GpuTimestampProfiler::new(&self.device, 256));
            }
        } else {
            self.timestamp_profiler = None;
            self.frame_capture_passes.clear();
            self.last_captured_stream.clear();
        }
        Ok(())
    }

    /// Sets the verified Lean 4 text-stack and geometry-stack proof digests stamped into
    /// subsequent `PGFC` v1 frame capture trailers for mathematically grounded CI gating.
    pub fn set_formal_proof_digests(&mut self, text_proof_digest: u64, geometry_proof_digest: u64) {
        self.frame_capture_text_proof_digest = text_proof_digest;
        self.frame_capture_geometry_proof_digest = geometry_proof_digest;
    }

    /// Returns `true` when the engine's `wgpu::Device` supports WebGPU `TIMESTAMP_QUERY`.
    #[must_use]
    pub fn supports_timestamp_queries(&self) -> bool {
        self.device
            .features()
            .contains(wgpu::Features::TIMESTAMP_QUERY)
    }

    /// Returns the most recently finalized `PGFC` v1 [`frame_profiler::FrameGraphCapture`], if any.
    #[must_use]
    pub fn last_frame_capture(&self) -> Option<&frame_profiler::FrameGraphCapture> {
        self.last_frame_capture.as_ref()
    }

    /// Serializes the most recently captured frame into a canonical `PGFC` v1 binary archive.
    pub fn export_last_frame_capture_pgfc(
        &self,
    ) -> Result<Vec<u8>, frame_profiler::FrameCaptureError> {
        let Some(capture) = self.last_frame_capture.as_ref() else {
            return Err(frame_profiler::FrameCaptureError::Truncated);
        };
        frame_profiler::encode_pgfc(capture)
    }

    #[allow(clippy::too_many_arguments)]
    fn record_profiled_pass(
        &mut self,
        kind: frame_profiler::FramePassKind,
        label: &str,
        draw_calls: u32,
        dispatch_calls: u32,
        primitive_count: u32,
        begin_timestamp_slot: u32,
        end_timestamp_slot: u32,
        encode_start: Option<Instant>,
    ) {
        if !self.frame_capture_enabled
            || self.frame_capture_passes.len() >= frame_profiler::PGFC_MAX_PASSES as usize
        {
            return;
        }
        let pass_index = self.frame_capture_passes.len() as u32;
        let cpu_encode_ns = encode_start.map_or(0, |t| {
            t.elapsed().as_nanos().min(u128::from(u64::MAX)) as u64
        });
        self.frame_capture_passes
            .push(frame_profiler::FramePassRecord {
                pass_index,
                kind,
                parent_pass_index: frame_profiler::PGFC_NO_PARENT_PASS,
                draw_calls,
                dispatch_calls,
                primitive_count,
                begin_timestamp_slot,
                end_timestamp_slot,
                gpu_begin_ticks: 0,
                gpu_end_ticks: 0,
                gpu_duration_ns: 0,
                cpu_encode_ns,
                label: label.to_string(),
            });
    }

    /// Extracts physical-pixel draw bounding boxes from the last compiled frame for overdraw
    /// heatmap accumulation (`FrameOverdrawAccumulate.wgsl` and CPU reference).
    #[must_use]
    pub fn collect_last_frame_overdraw_boxes(
        &self,
        width: u32,
        height: u32,
        dpi_scale: f32,
    ) -> Vec<frame_profiler::FrameOverdrawBox> {
        let mut boxes = Vec::new();
        if width == 0 || height == 0 {
            return boxes;
        }
        let scale = if dpi_scale.is_finite() && dpi_scale > 0.0 {
            dpi_scale
        } else {
            1.0
        };
        let inv_scale = 1.0 / scale;
        let push_rect = |out: &mut Vec<frame_profiler::FrameOverdrawBox>,
                         x0: f32,
                         y0: f32,
                         x1: f32,
                         y1: f32| {
            if !x0.is_finite() || !y0.is_finite() || !x1.is_finite() || !y1.is_finite() {
                return;
            }
            let min_x = x0.floor().clamp(0.0, width as f32) as u32;
            let min_y = y0.floor().clamp(0.0, height as f32) as u32;
            let max_x = x1.ceil().clamp(0.0, width as f32) as u32;
            let max_y = y1.ceil().clamp(0.0, height as f32) as u32;
            if max_x > min_x && max_y > min_y {
                out.push(frame_profiler::FrameOverdrawBox {
                    min_x,
                    min_y,
                    max_x,
                    max_y,
                    weight: 1,
                    pass_index: 0,
                    flags: 1,
                    reserved: 0,
                });
            }
        };
        let push_clipped = |out: &mut Vec<frame_profiler::FrameOverdrawBox>,
                            x0: f32,
                            y0: f32,
                            x1: f32,
                            y1: f32,
                            scissor: ScissorRect| {
            if !x0.is_finite() || !y0.is_finite() || !x1.is_finite() || !y1.is_finite() {
                return;
            }
            let sx0 = scissor.x.min(width);
            let sy0 = scissor.y.min(height);
            let sx1 = scissor.x.saturating_add(scissor.width).min(width);
            let sy1 = scissor.y.saturating_add(scissor.height).min(height);
            if sx1 <= sx0 || sy1 <= sy0 {
                return;
            }
            let min_x = (x0.floor().clamp(0.0, width as f32) as u32).max(sx0);
            let min_y = (y0.floor().clamp(0.0, height as f32) as u32).max(sy0);
            let max_x = (x1.ceil().clamp(0.0, width as f32) as u32).min(sx1);
            let max_y = (y1.ceil().clamp(0.0, height as f32) as u32).min(sy1);
            if max_x > min_x && max_y > min_y {
                out.push(frame_profiler::FrameOverdrawBox {
                    min_x,
                    min_y,
                    max_x,
                    max_y,
                    weight: 1,
                    pass_index: 0,
                    flags: 1,
                    reserved: 0,
                });
            }
        };

        for b in &self.scratch.batched_solid_boxes {
            let pad = unpack_f16((b.params_packed >> 16) as u16).abs();
            let hw = b.center_half[2].abs() + pad;
            let hy = b.center_half[3].abs() + pad;
            let ex = hw * b.axes[0].abs() + hy * b.axes[2].abs();
            let ey = hw * b.axes[1].abs() + hy * b.axes[3].abs();
            let cx = b.center_half[0];
            let cy = b.center_half[1];
            push_rect(
                &mut boxes,
                (cx - ex) * scale,
                (cy - ey) * scale,
                (cx + ex) * scale,
                (cy + ey) * scale,
            );
        }
        for s in &self.scratch.batched_strokes {
            let hw = (s.half_width.abs() + 1.0) * scale;
            let x0 = s.endpoints[0].min(s.endpoints[2]) * scale - hw;
            let y0 = s.endpoints[1].min(s.endpoints[3]) * scale - hw;
            let x1 = s.endpoints[0].max(s.endpoints[2]) * scale + hw;
            let y1 = s.endpoints[1].max(s.endpoints[3]) * scale + hw;
            push_rect(&mut boxes, x0, y0, x1, y1);
        }
        for m in &self.scratch.batched_monotone_areas {
            let x0 = m.top_segment[0].min(m.top_segment[2]) * scale;
            let x1 = m.top_segment[0].max(m.top_segment[2]) * scale;
            let base_y = m.grad_plane[3];
            let y0 = m.top_segment[1].min(m.top_segment[3]).min(base_y) * scale;
            let y1 = m.top_segment[1].max(m.top_segment[3]).max(base_y) * scale;
            push_rect(&mut boxes, x0, y0, x1, y1);
        }
        for g in &self.scratch.batched_upright_glyphs {
            let w_px = (g.atlas_wh & 0xFFFF) as f32;
            let h_px = ((g.atlas_wh >> 16) & 0xFFFF) as f32;
            let x0 = g.pos_xy[0] * scale;
            let y0 = g.pos_xy[1] * scale;
            push_rect(&mut boxes, x0, y0, x0 + w_px, y0 + h_px);
        }
        for g in &self.scratch.batched_clip_glyphs {
            let scale_ratio =
                if g.scale_bold_italic_flags[0].is_finite() && g.scale_bold_italic_flags[0] > 0.0 {
                    g.scale_bold_italic_flags[0]
                } else {
                    1.0
                };
            let bold_offset = if g.scale_bold_italic_flags[1].is_finite() {
                g.scale_bold_italic_flags[1]
            } else {
                0.0
            };
            let italic_skew = if g.scale_bold_italic_flags[2].is_finite() {
                g.scale_bold_italic_flags[2]
            } else {
                0.0
            };
            let lx0 = g.bear_size[0] * inv_scale * scale_ratio + bold_offset;
            let ly0 = g.bear_size[1] * inv_scale * scale_ratio;
            let lx1 = lx0 + g.bear_size[2] * inv_scale * scale_ratio;
            let ly1 = ly0 + g.bear_size[3] * inv_scale * scale_ratio;
            let corners = [
                [lx0 - ly0 * italic_skew, ly0],
                [lx1 - ly0 * italic_skew, ly0],
                [lx1 - ly1 * italic_skew, ly1],
                [lx0 - ly1 * italic_skew, ly1],
            ];
            let mut min_x = f32::INFINITY;
            let mut min_y = f32::INFINITY;
            let mut max_x = f32::NEG_INFINITY;
            let mut max_y = f32::NEG_INFINITY;
            for [cx, cy] in corners {
                let px =
                    (g.snapped_logical_position[0] + cx * g.basis_x[0] + cy * g.basis_y[0]) * scale;
                let py =
                    (g.snapped_logical_position[1] + cx * g.basis_x[1] + cy * g.basis_y[1]) * scale;
                min_x = min_x.min(px);
                min_y = min_y.min(py);
                max_x = max_x.max(px);
                max_y = max_y.max(py);
            }
            push_rect(&mut boxes, min_x, min_y, max_x, max_y);
        }
        let indexed_bounds = |indices: &[u32],
                              vertices: &[crate::geometry::VectorVertex],
                              first_index: u32,
                              index_count: u32|
         -> Option<(f32, f32, f32, f32)> {
            let start = first_index as usize;
            let end = start
                .saturating_add(index_count as usize)
                .min(indices.len());
            if start >= end {
                return None;
            }
            let mut min_x = f32::INFINITY;
            let mut min_y = f32::INFINITY;
            let mut max_x = f32::NEG_INFINITY;
            let mut max_y = f32::NEG_INFINITY;
            for &vi in &indices[start..end] {
                if let Some(v) = vertices.get(vi as usize)
                    && v.position[0].is_finite()
                    && v.position[1].is_finite()
                {
                    min_x = min_x.min(v.position[0] * scale);
                    min_y = min_y.min(v.position[1] * scale);
                    max_x = max_x.max(v.position[0] * scale);
                    max_y = max_y.max(v.position[1] * scale);
                }
            }
            (min_x.is_finite() && min_y.is_finite() && max_x > min_x && max_y > min_y)
                .then_some((min_x, min_y, max_x, max_y))
        };
        for draw in &self.scratch.encoded_draws {
            match *draw {
                EncodedDraw::AnalyticGeneral {
                    first_index,
                    index_count,
                    scissor,
                    ..
                } => {
                    if let Some((x0, y0, x1, y1)) = indexed_bounds(
                        &self.scratch.batched_vector_indices,
                        &self.scratch.vector_vertices,
                        first_index,
                        index_count,
                    ) {
                        push_clipped(&mut boxes, x0, y0, x1, y1, scissor);
                    }
                }
                EncodedDraw::Path {
                    first_index,
                    index_count,
                    scissor,
                    ..
                } => {
                    if let Some((x0, y0, x1, y1)) = indexed_bounds(
                        &self.scratch.batched_path_indices,
                        &self.scratch.path_vertices,
                        first_index,
                        index_count,
                    ) {
                        push_clipped(&mut boxes, x0, y0, x1, y1, scissor);
                    }
                }
                EncodedDraw::Image {
                    first_index,
                    index_count,
                    scissor,
                    ..
                }
                | EncodedDraw::GroupPageComposite {
                    first_index,
                    index_count,
                    scissor,
                    ..
                } => {
                    if let Some((x0, y0, x1, y1)) = indexed_bounds(
                        &self.scratch.batched_image_indices,
                        &self.scratch.image_vertices,
                        first_index,
                        index_count,
                    ) {
                        push_clipped(&mut boxes, x0, y0, x1, y1, scissor);
                    }
                }
                _ => {}
            }
        }
        for op in &self.scratch.ops {
            if let CompiledOp::PopLayer {
                first_vertex,
                vertex_count,
                scissor,
                ..
            } = *op
                && vertex_count > 0
            {
                let start = first_vertex as usize;
                let end = start
                    .saturating_add(vertex_count as usize)
                    .min(self.scratch.layer_vertices.len());
                if start < end {
                    let mut min_x = f32::INFINITY;
                    let mut min_y = f32::INFINITY;
                    let mut max_x = f32::NEG_INFINITY;
                    let mut max_y = f32::NEG_INFINITY;
                    for v in &self.scratch.layer_vertices[start..end] {
                        if v.position[0].is_finite() && v.position[1].is_finite() {
                            min_x = min_x.min(v.position[0] * scale);
                            min_y = min_y.min(v.position[1] * scale);
                            max_x = max_x.max(v.position[0] * scale);
                            max_y = max_y.max(v.position[1] * scale);
                        }
                    }
                    if min_x.is_finite() && min_y.is_finite() && max_x > min_x && max_y > min_y {
                        push_clipped(&mut boxes, min_x, min_y, max_x, max_y, scissor);
                    }
                }
            }
        }
        boxes
    }

    /// Dispatches the canonical `FrameOverdrawAccumulate.wgsl` compute shader on the GPU,
    /// writes the overdraw heatmap to `target_view` (must be `Rgba8Unorm` with `STORAGE_BINDING`),
    /// and returns the atomic GPU summary.
    pub fn render_overdraw_heatmap_gpu(
        &mut self,
        width: u32,
        height: u32,
        boxes: &[frame_profiler::FrameOverdrawBox],
        target_view: &wgpu::TextureView,
        colorize: bool,
    ) -> frame_profiler::FrameOverdrawSummaryRaw {
        if width == 0 || height == 0 {
            return frame_profiler::FrameOverdrawSummaryRaw::default();
        }
        let pipeline = self
            .overdraw_pipeline
            .get_or_insert_with(|| frame_profiler::GpuOverdrawHeatmapPipeline::new(&self.device));
        let summary_size = size_of::<frame_profiler::FrameOverdrawSummaryRaw>() as u64;
        let summary_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU FrameOverdraw Summary"),
            size: summary_size,
            usage: wgpu::BufferUsages::STORAGE
                | wgpu::BufferUsages::COPY_SRC
                | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let readback_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU FrameOverdraw Summary Readback"),
            size: summary_size,
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU Overdraw Heatmap Encoder"),
            });
        pipeline.encode(
            &self.device,
            &mut encoder,
            target_view,
            width,
            height,
            boxes,
            colorize,
            None,
            &summary_buf,
            None,
        );
        encoder.copy_buffer_to_buffer(&summary_buf, 0, &readback_buf, 0, summary_size);
        self.queue.submit([encoder.finish()]);

        #[cfg(target_arch = "wasm32")]
        {
            let _ = readback_buf;
            frame_profiler::FrameOverdrawSummaryRaw::default()
        }
        #[cfg(not(target_arch = "wasm32"))]
        {
            let slice = readback_buf.slice(..);
            let (tx, rx) = std::sync::mpsc::channel();
            slice.map_async(wgpu::MapMode::Read, move |res| {
                let _ = tx.send(res);
            });
            let _ = self.device.poll(wgpu::PollType::Wait {
                submission_index: None,
                timeout: Some(std::time::Duration::from_secs(5)),
            });
            match rx.recv_timeout(std::time::Duration::from_secs(5)) {
                Ok(Ok(())) => {
                    let out = if let Ok(mapped) = slice.get_mapped_range() {
                        *bytemuck::from_bytes(&mapped)
                    } else {
                        frame_profiler::FrameOverdrawSummaryRaw::default()
                    };
                    readback_buf.unmap();
                    out
                }
                _ => frame_profiler::FrameOverdrawSummaryRaw::default(),
            }
        }
    }

    /// Executes the two-pass overdraw pipeline on GPU: mode-0 raw count accumulation via
    /// `FrameOverdrawAccumulate.wgsl` into `raw_count_view` followed by `OverdrawColorFilter.wgsl`
    /// colorization into `target_view`.
    pub fn render_overdraw_heatmap_via_color_filter_gpu(
        &mut self,
        width: u32,
        height: u32,
        boxes: &[frame_profiler::FrameOverdrawBox],
        raw_count_view: &wgpu::TextureView,
        target_view: &wgpu::TextureView,
        palette: Option<[[f32; 4]; 6]>,
    ) -> frame_profiler::FrameOverdrawSummaryRaw {
        if width == 0 || height == 0 {
            return frame_profiler::FrameOverdrawSummaryRaw::default();
        }
        let pipeline = self
            .overdraw_pipeline
            .get_or_insert_with(|| frame_profiler::GpuOverdrawHeatmapPipeline::new(&self.device));
        let summary_size = size_of::<frame_profiler::FrameOverdrawSummaryRaw>() as u64;
        let summary_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU FrameOverdraw ColorFilter Summary"),
            size: summary_size,
            usage: wgpu::BufferUsages::STORAGE
                | wgpu::BufferUsages::COPY_SRC
                | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let readback_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU FrameOverdraw ColorFilter Readback"),
            size: summary_size,
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU Overdraw ColorFilter Pipeline Encoder"),
            });
        pipeline.encode(
            &self.device,
            &mut encoder,
            raw_count_view,
            width,
            height,
            boxes,
            false,
            palette.as_ref(),
            &summary_buf,
            None,
        );
        pipeline.encode_colorize_from_raw(
            &self.device,
            &mut encoder,
            raw_count_view,
            target_view,
            width,
            height,
            palette.as_ref(),
            None,
        );
        encoder.copy_buffer_to_buffer(&summary_buf, 0, &readback_buf, 0, summary_size);
        self.queue.submit([encoder.finish()]);

        #[cfg(target_arch = "wasm32")]
        {
            let _ = readback_buf;
            frame_profiler::FrameOverdrawSummaryRaw::default()
        }
        #[cfg(not(target_arch = "wasm32"))]
        {
            let slice = readback_buf.slice(..);
            let (tx, rx) = std::sync::mpsc::channel();
            slice.map_async(wgpu::MapMode::Read, move |res| {
                let _ = tx.send(res);
            });
            let _ = self.device.poll(wgpu::PollType::Wait {
                submission_index: None,
                timeout: Some(std::time::Duration::from_secs(5)),
            });
            match rx.recv_timeout(std::time::Duration::from_secs(5)) {
                Ok(Ok(())) => {
                    let out = if let Ok(mapped) = slice.get_mapped_range() {
                        *bytemuck::from_bytes(&mapped)
                    } else {
                        frame_profiler::FrameOverdrawSummaryRaw::default()
                    };
                    readback_buf.unmap();
                    out
                }
                _ => frame_profiler::FrameOverdrawSummaryRaw::default(),
            }
        }
    }

    /// Replays a serialized `PGFC` v1 archive directly through this `NativeEngine` and verifies
    /// command-stream determinism, pass-graph topology, overdraw, framebuffer hash, memory budgets,
    /// and Lean 4 formal-proof attestations.
    pub fn replay_frame_capture_pgfc(
        &mut self,
        archive: &[u8],
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
        budget: frame_profiler::FrameMemoryBudgetPolicy,
        require_formal_attestation: bool,
    ) -> Result<frame_profiler::FrameReplayVerificationReport, Error> {
        let baseline = frame_profiler::decode_pgfc(archive).map_err(|_| Error::InvalidInput)?;
        if baseline.command_stream.is_empty() || !budget.is_valid() {
            return Err(Error::InvalidInput);
        }
        let prev_enabled = self.frame_capture_enabled;
        let prev_budget = self.frame_capture_budget;
        let had_ts = self.timestamp_profiler.is_some();
        self.frame_capture_enabled = true;
        self.frame_capture_budget = budget;
        self.last_frame_capture = None;
        if self.timestamp_profiler.is_none() {
            self.timestamp_profiler =
                Some(frame_profiler::GpuTimestampProfiler::new(&self.device, 256));
        }

        let frame = NativeEngineFrame {
            width: baseline.viewport_width.max(1),
            height: baseline.viewport_height.max(1),
            dpi_scale: if baseline.dpi_scale.is_finite() && baseline.dpi_scale > 0.0 {
                baseline.dpi_scale
            } else {
                1.0
            },
            clear_color: [0.0, 0.0, 0.0, 0.0],
            preserve_target: false,
            damage_rect: None,
            band_preculled: false,
        };
        let render_res = self.render_scene_borrowed(
            &frame,
            &baseline.command_stream,
            target_view,
            target_texture,
        );
        self.frame_capture_enabled = prev_enabled;
        self.frame_capture_budget = prev_budget;
        if !prev_enabled && !had_ts {
            self.timestamp_profiler = None;
        }
        render_res?;

        let replay = self
            .last_frame_capture
            .as_ref()
            .ok_or(Error::InvalidInput)?;
        Ok(frame_profiler::verify_deterministic_replay(
            &baseline,
            replay,
            budget,
            require_formal_attestation,
        ))
    }

    fn compute_texture_framebuffer_hash(&self, texture: &wgpu::Texture) -> u64 {
        #[cfg(target_arch = "wasm32")]
        {
            let _ = texture;
            0
        }
        #[cfg(not(target_arch = "wasm32"))]
        {
            if !texture.usage().contains(wgpu::TextureUsages::COPY_SRC) {
                return 0;
            }
            let fmt = texture.format();
            if !matches!(
                fmt,
                wgpu::TextureFormat::Rgba8Unorm
                    | wgpu::TextureFormat::Rgba8UnormSrgb
                    | wgpu::TextureFormat::Bgra8Unorm
                    | wgpu::TextureFormat::Bgra8UnormSrgb
            ) {
                return 0;
            }
            let ext = texture.size();
            let width = ext.width;
            let height = ext.height;
            if width == 0 || height == 0 {
                return 0;
            }
            let Some(row_bytes) = u64::from(width).checked_mul(4) else {
                return 0;
            };
            let padded_row_bytes = (row_bytes + 255) & !255;
            let Some(total_bytes) = padded_row_bytes.checked_mul(u64::from(height)) else {
                return 0;
            };
            if total_bytes == 0 || total_bytes > 256 * 1024 * 1024 {
                return 0;
            }
            let readback = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("ProGPU FrameCapture Framebuffer Readback"),
                size: total_bytes,
                usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
                mapped_at_creation: false,
            });
            let mut encoder = self
                .device
                .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                    label: Some("ProGPU FrameCapture Framebuffer Readback Encoder"),
                });
            encoder.copy_texture_to_buffer(
                wgpu::TexelCopyTextureInfo {
                    texture,
                    mip_level: 0,
                    origin: wgpu::Origin3d::ZERO,
                    aspect: wgpu::TextureAspect::All,
                },
                wgpu::TexelCopyBufferInfo {
                    buffer: &readback,
                    layout: wgpu::TexelCopyBufferLayout {
                        offset: 0,
                        bytes_per_row: Some(padded_row_bytes as u32),
                        rows_per_image: Some(height),
                    },
                },
                wgpu::Extent3d {
                    width,
                    height,
                    depth_or_array_layers: 1,
                },
            );
            self.queue.submit([encoder.finish()]);

            let slice = readback.slice(..);
            let (tx, rx) = std::sync::mpsc::channel();
            slice.map_async(wgpu::MapMode::Read, move |res| {
                let _ = tx.send(res);
            });
            let _ = self.device.poll(wgpu::PollType::Wait {
                submission_index: None,
                timeout: Some(std::time::Duration::from_secs(5)),
            });
            match rx.recv_timeout(std::time::Duration::from_secs(5)) {
                Ok(Ok(())) => {
                    let hash = if let Ok(mapped) = slice.get_mapped_range() {
                        let mut h = frame_profiler::FNV1A_OFFSET_BASIS;
                        let stride = padded_row_bytes as usize;
                        let unpadded = row_bytes as usize;
                        for y in 0..(height as usize) {
                            let row = &mapped[y * stride..y * stride + unpadded];
                            h = frame_profiler::compute_fnv1a64(row, h);
                        }
                        if h == 0 { 1 } else { h }
                    } else {
                        0
                    };
                    readback.unmap();
                    hash
                }
                _ => 0,
            }
        }
    }

    fn owned_gpu_memory_snapshot(&self) -> (u64, u64, u32, u32) {
        let grow_bufs: [&GrowBuffer; 17] = [
            &self.mask_uniform_buf,
            &self.brush_buf,
            &self.stop_buf,
            &self.style_buf,
            &self.inline_clip_buf,
            &self.solid_box_buf,
            &self.stroke_buf,
            &self.monotone_area_buf,
            &self.upright_glyph_buf,
            &self.clip_glyph_buf,
            &self.vector_vertex_buf,
            &self.vector_index_buf,
            &self.path_vertex_buf,
            &self.path_index_buf,
            &self.image_vertex_buf,
            &self.image_index_buf,
            &self.layer_vertex_buf,
        ];
        let mut buf_bytes = (size_of::<GpuUniforms>() as u64) + 24;
        let mut buf_count = 2u32;
        for gb in grow_bufs {
            let cap = gb.capacity();
            if cap > 0 {
                buf_bytes = buf_bytes.saturating_add(cap);
                buf_count = buf_count.saturating_add(1);
            }
        }
        let stage_cap = self.layer_uniform_staging_buf.capacity();
        if stage_cap > 0 {
            buf_bytes = buf_bytes.saturating_add(stage_cap);
            buf_count = buf_count.saturating_add(1);
        }

        let mut tex_bytes = 4u64; // 1x1 sentinel RGBA8
        let mut tex_count = 1u32;

        // Include persistent glyph atlas, path atlas, and inline image texture cache.
        for (ab, at, abc, atc) in [
            self.glyph_atlas.owned_gpu_memory_bytes(),
            self.path_atlas.owned_gpu_memory_bytes(),
            self.image_cache.owned_gpu_memory_bytes(),
        ] {
            buf_bytes = buf_bytes.saturating_add(ab);
            tex_bytes = tex_bytes.saturating_add(at);
            buf_count = buf_count.saturating_add(abc);
            tex_count = tex_count.saturating_add(atc);
        }

        // Include profiler timestamp resolve + readback buffers when allocated.
        if let Some(tp) = self.timestamp_profiler.as_ref() {
            let ts_bytes = tp.owned_buffer_bytes();
            if ts_bytes > 0 {
                buf_bytes = buf_bytes.saturating_add(ts_bytes);
                buf_count = buf_count.saturating_add(2);
            }
        }

        let mut add_slot = |slot: &LayerSlot| {
            let bpp = texture_format_bpp(slot.format);
            let bytes = u64::from(slot.tex_width)
                .saturating_mul(u64::from(slot.tex_height))
                .saturating_mul(bpp);
            tex_bytes = tex_bytes.saturating_add(bytes);
            tex_count = tex_count.saturating_add(1);
            for scratch in [&slot.scratch_tex, &slot.scratch_tex2, &slot.scratch_src_tex] {
                if let Some(t) = scratch.as_ref() {
                    let ext = t.size();
                    let sbpp = texture_format_bpp(t.format());
                    tex_bytes = tex_bytes.saturating_add(
                        u64::from(ext.width)
                            .saturating_mul(u64::from(ext.height))
                            .saturating_mul(sbpp),
                    );
                    tex_count = tex_count.saturating_add(1);
                }
            }
            buf_bytes = buf_bytes.saturating_add(size_of::<GpuUniforms>() as u64);
            buf_count = buf_count.saturating_add(1);
        };
        for slot in &self.layer_slots {
            add_slot(slot);
        }
        for slot in &self.group_page_slots {
            add_slot(slot);
        }
        if let Some(slot) = self.mask_slot.as_ref() {
            add_slot(slot);
        }
        if let Some(slot) = self.root_dest_slot.as_ref() {
            add_slot(slot);
        }
        if let Some(slot) = self.dest_snapshot_slot.as_ref() {
            add_slot(slot);
        }
        (buf_bytes, tex_bytes, buf_count, tex_count)
    }

    fn finalize_frame_capture(
        &mut self,
        frame: &NativeEngineFrame,
        frame_index: u64,
        has_timestamps: bool,
        framebuffer_hash: u64,
    ) {
        let boxes =
            self.collect_last_frame_overdraw_boxes(frame.width, frame.height, frame.dpi_scale);
        let (od_w, od_h, od_grid) = if !boxes.is_empty()
            && u64::from(frame.width) * u64::from(frame.height)
                <= u64::from(frame_profiler::PGFC_MAX_OVERDRAW_PIXELS)
        {
            match frame_profiler::rasterize_overdraw_grid(frame.width, frame.height, &boxes) {
                Ok(g) => (frame.width, frame.height, g),
                Err(_) => (0, 0, Vec::new()),
            }
        } else {
            (0, 0, Vec::new())
        };
        let od_stats = frame_profiler::summarize_overdraw_grid(od_w, od_h, &od_grid);
        let (buf_bytes, tex_bytes, buf_count, tex_count) = self.owned_gpu_memory_snapshot();
        let total_owned = buf_bytes.saturating_add(tex_bytes);
        self.frame_capture_peak_gpu_bytes = self.frame_capture_peak_gpu_bytes.max(total_owned);
        let total_gpu_ns = self
            .frame_capture_passes
            .iter()
            .fold(0u64, |acc, p| acc.saturating_add(p.gpu_duration_ns));
        let period_ns = self.queue.get_timestamp_period();
        let staging_bytes = self
            .counters
            .buffer_upload_bytes
            .saturating_add(self.counters.texture_upload_bytes);
        let mem = frame_profiler::evaluate_memory_budget(
            self.frame_capture_budget,
            buf_bytes,
            tex_bytes,
            staging_bytes,
            self.frame_capture_peak_gpu_bytes,
            buf_count,
            tex_count,
            total_gpu_ns,
            od_stats,
            period_ns,
        )
        .unwrap_or(frame_profiler::FrameMemoryBudgetRecord {
            max_gpu_bytes: self.frame_capture_budget.max_gpu_bytes,
            max_staging_bytes: self.frame_capture_budget.max_staging_bytes,
            suspend_target_bytes: self.frame_capture_budget.suspend_target_bytes,
            owned_buffer_bytes: buf_bytes,
            owned_texture_bytes: tex_bytes,
            staging_upload_bytes: staging_bytes,
            peak_gpu_bytes: self.frame_capture_peak_gpu_bytes,
            owned_buffer_count: buf_count,
            owned_texture_count: tex_count,
            budget_flags: 0,
            utilization_bps: 0,
            timestamp_period_ns: period_ns,
        });

        let mut flags = 0u32;
        if has_timestamps {
            flags |= frame_profiler::FRAME_CAPTURE_FLAG_HAS_TIMESTAMPS;
        }
        if !od_grid.is_empty() {
            flags |= frame_profiler::FRAME_CAPTURE_FLAG_HAS_OVERDRAW;
        }
        if !self.last_captured_stream.is_empty() {
            flags |= frame_profiler::FRAME_CAPTURE_FLAG_HAS_COMMAND_STREAM;
        }
        if framebuffer_hash != 0 {
            flags |= frame_profiler::FRAME_CAPTURE_FLAG_HAS_FRAMEBUFFER_HASH;
        }
        if self.frame_capture_text_proof_digest != 0
            && self.frame_capture_geometry_proof_digest != 0
        {
            flags |= frame_profiler::FRAME_CAPTURE_FLAG_HAS_FORMAL_ATTESTATION;
        }

        let mut gate_flags = 0u32;
        if mem.is_within_budget() {
            gate_flags |= frame_profiler::REPLAY_GATE_FLAG_MEMORY_BUDGET_PASSED;
        }
        if self.frame_capture_text_proof_digest != 0 {
            gate_flags |= frame_profiler::REPLAY_GATE_FLAG_TEXT_PROOF_ATTESTED;
        }
        if self.frame_capture_geometry_proof_digest != 0 {
            gate_flags |= frame_profiler::REPLAY_GATE_FLAG_GEOMETRY_PROOF_ATTESTED;
        }

        let target_format = match self.format {
            wgpu::TextureFormat::Bgra8Unorm => 27u32,
            wgpu::TextureFormat::Rgba8Unorm => 22u32,
            _ => 0u32,
        };
        let mut draft = frame_profiler::FrameGraphCapture {
            frame_index,
            viewport_width: frame.width,
            viewport_height: frame.height,
            dpi_scale: frame.dpi_scale,
            target_format,
            flags,
            passes: self.frame_capture_passes.clone(),
            memory_budget: mem,
            command_stream: self.last_captured_stream.clone(),
            overdraw_width: od_w,
            overdraw_height: od_h,
            overdraw_grid: od_grid,
            trailer: frame_profiler::FrameDeterminismTrailer {
                command_stream_hash: 0,
                pass_graph_hash: 0,
                overdraw_hash: 0,
                framebuffer_hash,
                text_proof_digest: self.frame_capture_text_proof_digest,
                geometry_proof_digest: self.frame_capture_geometry_proof_digest,
                gate_flags,
                archive_checksum: 0,
            },
        };
        frame_profiler::finalize_capture_trailer(&mut draft);
        if let Ok(encoded) = frame_profiler::encode_pgfc(&draft)
            && encoded.len() >= 8
        {
            let tail = &encoded[encoded.len() - 8..];
            draft.trailer.archive_checksum = u64::from_le_bytes([
                tail[0], tail[1], tail[2], tail[3], tail[4], tail[5], tail[6], tail[7],
            ]);
            self.last_frame_capture = Some(draft);
        }
    }

    /// Prewarms the requested pipeline record (if loaded) or the common fast UI pipeline set
    /// for this engine's target format synchronously.
    pub fn prewarm(&self) -> NativePrewarmStatus {
        self.pipelines.prewarm_common(self.format)
    }

    /// Starts asynchronous background pipeline prewarming on a dedicated worker thread
    /// (matching C++ `progpu_native_prewarm`). Returns `false` if a prewarm is already running.
    pub fn start_prewarm(&self) -> bool {
        self.pipelines.start_prewarm(self.format)
    }

    /// Starts asynchronous background pipeline prewarming across `workers` bounded threads
    /// (clamped to `1..=4`). Returns `false` if a prewarm is already running.
    pub fn start_prewarm_with_workers(&self, workers: usize) -> bool {
        self.pipelines
            .start_prewarm_with_workers(self.format, workers)
    }

    /// Blocks until any in-flight background prewarm pass finishes.
    pub fn wait_prewarm(&self) {
        self.pipelines.wait_prewarm();
    }

    /// Returns the status of the last or currently running pipeline prewarm pass.
    pub fn prewarm_status(&self) -> NativePrewarmStatus {
        self.pipelines.prewarm_status()
    }

    /// Serializes the pipelines used by this engine's shared cache for its target format
    /// into a `PGPR` pipeline record (matching C++ `progpu_native_write_pipeline_record`).
    pub fn write_pipeline_record(&self) -> Vec<u8> {
        self.pipelines.write_pipeline_record(self.format)
    }

    /// Validates and loads a `PGPR` pipeline record for the next prewarm pass
    /// (matching C++ `progpu_native_read_pipeline_record`). Returns accepted key count.
    pub fn read_pipeline_record(&self, bytes: &[u8]) -> usize {
        self.pipelines.read_pipeline_record(bytes, self.format)
    }

    /// Returns telemetry counters for the last published frame.
    pub fn read_frame_counters(&self) -> NativeFrameCounters {
        self.last_published_counters
    }

    /// Returns layer metrics for the last frame.
    pub fn layer_metrics(&self) -> wire::LayerMetrics {
        self.last_layer_metrics
    }

    /// Returns scene metrics for the last submitted/rendered scene.
    pub fn last_scene_metrics(&self) -> wire::Metrics {
        self.last_scene_metrics
    }

    /// Returns frame metrics for the last rendered frame.
    pub fn last_frame_metrics(&self) -> wire::FrameMetrics {
        self.last_frame_metrics
    }

    /// Releases temporary CPU/GPU staging buffers and retained scene snapshots while keeping
    /// device pipelines and atlases warm.
    pub fn trim_memory(&mut self) {
        self.retained_scenes.clear();
        self.image_cache.clear();
        self.glyph_atlas.trim_staging();
        self.path_atlas.trim_staging();
        self.solid_box_buf.trim();
        self.stroke_buf.trim();
        self.monotone_area_buf.trim();
        self.upright_glyph_buf.trim();
        self.clip_glyph_buf.trim();
        self.vector_vertex_buf.trim();
        self.vector_index_buf.trim();
        self.path_vertex_buf.trim();
        self.path_index_buf.trim();
        self.image_vertex_buf.trim();
        self.image_index_buf.trim();
        self.layer_vertex_buf.trim();
        self.layer_slots.clear();
        self.group_page_slots.clear();
        self.mask_slot = None;
        self.root_dest_slot = None;
        self.dest_snapshot_slot = None;
        self.scratch.trim();
        self.root_fast_bg = None;
        self.root_text_clip_bg = None;
        self.root_vector_bg = None;
        if !self.frame_capture_enabled {
            self.timestamp_profiler = None;
            self.overdraw_pipeline = None;
            self.frame_capture_passes.clear();
            self.frame_capture_passes.shrink_to_fit();
            self.last_captured_stream.clear();
            self.last_captured_stream.shrink_to_fit();
            self.last_frame_capture = None;
        }
    }

    /// Renders the currently active retained scene (or group tree) to `target_view`.
    pub fn render_scene(
        &mut self,
        frame: &NativeEngineFrame,
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
    ) -> Result<(), Error> {
        self.render_scene_by_id(self.active_scene_id, frame, target_view, target_texture)
    }

    /// Renders a specific retained scene or group tree identified by `scene_id` to `target_view`.
    pub fn render_scene_by_id(
        &mut self,
        scene_id: u64,
        frame: &NativeEngineFrame,
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
    ) -> Result<(), Error> {
        if let Some(tree) = self.group_trees.get(&scene_id).cloned() {
            return self.render_group_tree(scene_id, &tree, frame, target_view, target_texture);
        }
        let Some(bytes) = self.retained_scenes.get(&scene_id).cloned() else {
            return Err(Error::InvalidInput);
        };
        self.render_scene_borrowed(frame, &bytes, target_view, target_texture)
    }

    /// One-call update + render (`progpu_native_engine_submit_scene_stream`).
    pub fn submit_scene_stream(
        &mut self,
        frame: &NativeEngineFrame,
        stream: &[u8],
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
    ) -> Result<(), Error> {
        let parsed = BorrowedStream::parse(stream)?;
        if parsed.is_group_delta() {
            let _ = self.apply_group_delta(stream)?;
            let scene_id = parsed.header().scene_id;
            return self.render_scene_by_id(scene_id, frame, target_view, target_texture);
        }
        self.render_scene_borrowed(frame, stream, target_view, target_texture)
    }

    /// Zero-copy multi-band borrowed scene render (`progpu_native_engine_render_scene_bands_borrowed`).
    /// Atomically validates and parses every band descriptor ONCE before rendering any band, then
    /// renders each pre-culled horizontal strip with exact hardware band scissors.
    pub fn render_scene_bands_borrowed(
        &mut self,
        frame: &NativeEngineFrame,
        bands: &[NativeSceneBand<'_>],
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
    ) -> Result<(), Error> {
        if frame.width == 0
            || frame.height == 0
            || !frame.dpi_scale.is_finite()
            || frame.dpi_scale <= 0.0
        {
            return Err(Error::InvalidInput);
        }
        let mut parsed_bands = Vec::with_capacity(bands.len());
        for band in bands {
            if band.y0 >= band.y1 || band.y1 > frame.height || band.stream.is_empty() {
                return Err(Error::InvalidInput);
            }
            parsed_bands.push((
                band.y0,
                band.y1,
                band.stream.len(),
                BorrowedStream::parse(band.stream)?,
            ));
        }
        if self.frame_capture_enabled {
            self.last_captured_stream.clear();
        }
        for (y0, y1, stream_len, parsed) in parsed_bands {
            let band_frame = NativeEngineFrame {
                width: frame.width,
                height: frame.height,
                dpi_scale: frame.dpi_scale,
                clear_color: frame.clear_color,
                preserve_target: true,
                damage_rect: Some([0, y0, frame.width, y1 - y0]),
                band_preculled: true,
            };
            self.render_scene_parsed_borrowed(
                &band_frame,
                parsed,
                stream_len,
                target_view,
                target_texture,
            )?;
        }
        Ok(())
    }

    /// Zero-copy borrowed scene render (`progpu_native_engine_render_scene_borrowed`).
    /// Never copies or retains the input stream bytes.
    pub fn render_scene_borrowed(
        &mut self,
        frame: &NativeEngineFrame,
        stream: &[u8],
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
    ) -> Result<(), Error> {
        if frame.width == 0
            || frame.height == 0
            || !frame.dpi_scale.is_finite()
            || frame.dpi_scale <= 0.0
            || (frame.band_preculled && frame.damage_rect.is_none())
        {
            return Err(Error::InvalidInput);
        }
        let parsed = BorrowedStream::parse(stream)?;
        if self.frame_capture_enabled {
            self.last_captured_stream.clear();
            self.last_captured_stream.extend_from_slice(stream);
        }
        self.render_scene_parsed_borrowed(frame, parsed, stream.len(), target_view, target_texture)
    }

    fn render_scene_parsed_borrowed(
        &mut self,
        frame: &NativeEngineFrame,
        parsed: BorrowedStream<'_>,
        stream_len: usize,
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
    ) -> Result<(), Error> {
        let header = parsed.header();
        let frame_start = Instant::now();
        let next_frame_index = self.last_published_counters.frame_index + 1;
        self.counters = NativeFrameCounters {
            frame_index: next_frame_index,
            render_pipelines_total: self.last_published_counters.render_pipelines_total,
            compute_pipelines_total: self.last_published_counters.compute_pipelines_total,
            shader_modules_total: self.last_published_counters.shader_modules_total,
            ..Default::default()
        };

        let damage = frame.damage_rect.map(|[x, y, w, h]| ScissorRect {
            x,
            y,
            width: w,
            height: h,
        });

        self.glyph_atlas.begin_frame();
        self.path_atlas.begin_frame();

        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU native frame encoder"),
            });

        let compile_start = Instant::now();
        self.scratch.compile(
            parsed,
            frame.width,
            frame.height,
            frame.dpi_scale,
            damage,
            frame.band_preculled,
            next_frame_index,
            &self.device,
            &self.queue,
            &mut encoder,
            &self.pipelines,
            &mut self.glyph_atlas,
            &mut self.path_atlas,
            &mut self.image_cache,
            &self.glyph_outlines,
            &self.external_images,
            &mut self.counters,
        )?;
        let compile_ns = compile_start.elapsed().as_nanos() as u64;

        self.last_scene_metrics = wire::Metrics {
            struct_size: wire::Metrics::WIRE_SIZE as u32,
            flags: 0,
            command_count: header.command_count,
            resource_count: header.resource_count,
            draw_count: self.scratch.encoded_draws.len() as u32,
            maximum_stack_depth: self.scratch.max_layer_slots as u32,
            validation_error: 0,
            error_offset: 0,
            scene_id: header.scene_id,
            generation: header.generation,
            snapshot_bytes: stream_len as u64,
            payload_bytes: header.arena_size as u64,
        };

        self.execute_compiled_frame(
            frame,
            target_view,
            target_texture,
            encoder,
            frame_start,
            compile_ns,
            next_frame_index,
            header.command_count,
        );
        Ok(())
    }

    fn render_group_tree(
        &mut self,
        scene_id: u64,
        tree: &GroupTree,
        frame: &NativeEngineFrame,
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
    ) -> Result<(), Error> {
        if frame.width == 0
            || frame.height == 0
            || !frame.dpi_scale.is_finite()
            || frame.dpi_scale <= 0.0
            || (frame.band_preculled && frame.damage_rect.is_none())
        {
            return Err(Error::InvalidInput);
        }
        if self.frame_capture_enabled {
            self.last_captured_stream.clear();
        }
        let frame_start = Instant::now();
        let next_frame_index = self.last_published_counters.frame_index + 1;
        self.counters = NativeFrameCounters {
            frame_index: next_frame_index,
            render_pipelines_total: self.last_published_counters.render_pipelines_total,
            compute_pipelines_total: self.last_published_counters.compute_pipelines_total,
            shader_modules_total: self.last_published_counters.shader_modules_total,
            ..Default::default()
        };

        let damage = frame.damage_rect.map(|[x, y, w, h]| ScissorRect {
            x,
            y,
            width: w,
            height: h,
        });

        self.glyph_atlas.begin_frame();
        self.path_atlas.begin_frame();

        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU native group-tree encoder"),
            });

        let compile_start = Instant::now();
        self.scratch.compile_group_tree(
            tree,
            frame.width,
            frame.height,
            frame.dpi_scale,
            damage,
            next_frame_index,
            &self.device,
            &self.queue,
            &mut encoder,
            &self.pipelines,
            &mut self.glyph_atlas,
            &mut self.path_atlas,
            &mut self.image_cache,
            &self.glyph_outlines,
            &self.external_images,
            &mut self.counters,
        )?;
        let compile_ns = compile_start.elapsed().as_nanos() as u64;

        let group_count = tree.nodes.len() as u32;
        self.last_scene_metrics = wire::Metrics {
            struct_size: wire::Metrics::WIRE_SIZE as u32,
            flags: 0,
            command_count: group_count,
            resource_count: 0,
            draw_count: self.scratch.encoded_draws.len() as u32,
            maximum_stack_depth: self.scratch.max_layer_slots as u32,
            validation_error: 0,
            error_offset: 0,
            scene_id,
            generation: next_frame_index,
            snapshot_bytes: 0,
            payload_bytes: 0,
        };

        self.execute_compiled_frame(
            frame,
            target_view,
            target_texture,
            encoder,
            frame_start,
            compile_ns,
            next_frame_index,
            group_count,
        );
        Ok(())
    }

    #[allow(clippy::too_many_arguments)]
    fn execute_compiled_frame(
        &mut self,
        frame: &NativeEngineFrame,
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
        mut encoder: wgpu::CommandEncoder,
        frame_start: Instant,
        compile_ns: u64,
        next_frame_index: u64,
        command_count: u32,
    ) {
        let resource_start = Instant::now();
        if self.frame_capture_enabled {
            if let Some(tp) = self.timestamp_profiler.as_mut() {
                tp.begin_frame();
            }
            self.frame_capture_passes.clear();
        }
        // Flush newly missed glyph & path compute rasters BEFORE the render passes!
        {
            let ts_opt = if self.frame_capture_enabled {
                self.timestamp_profiler.as_mut()
            } else {
                None
            };
            let log_opt = self
                .frame_capture_enabled
                .then_some(&mut self.frame_capture_passes);
            self.glyph_atlas.flush(
                &self.device,
                &self.queue,
                &mut encoder,
                &self.pipelines,
                &mut self.counters,
                ts_opt,
                log_opt,
            );
        }
        {
            let ts_opt = if self.frame_capture_enabled {
                self.timestamp_profiler.as_mut()
            } else {
                None
            };
            let log_opt = self
                .frame_capture_enabled
                .then_some(&mut self.frame_capture_passes);
            self.path_atlas.flush(
                &self.device,
                &self.queue,
                &mut encoder,
                &self.pipelines,
                &mut self.counters,
                ts_opt,
                log_opt,
            );
        }

        // Upload frame uniforms only when dimensions or DPI changed, avoiding a per-frame StagingBuffer.
        let root_u =
            GpuUniforms::ortho(frame.width, frame.height, frame.dpi_scale, [0.0, 0.0], true);
        let root_bytes = bytemuck::bytes_of(&root_u);
        if self.last_root_uniforms.as_ref().map(|b| b.as_slice()) != Some(root_bytes) {
            self.queue
                .write_buffer(&self.root_uniform_buf, 0, root_bytes);
            let mut saved = [0u8; size_of::<GpuUniforms>()];
            saved.copy_from_slice(root_bytes);
            self.last_root_uniforms = Some(saved);
            self.counters.buffer_upload_bytes += size_of::<GpuUniforms>() as u64;
            self.counters.buffer_write_count += 1;
        }
        self.mask_uniform_bytes.clear();

        self.last_layer_metrics = wire::LayerMetrics::default();

        // Prepare persistent pre-rendered group pages (`GROUPS_BEFORE_ROOT_PASS`).
        let page_count = self.scratch.group_page_count;
        if page_count > 0 {
            let pw = self.scratch.group_page_width.max(1);
            let ph = self.scratch.group_page_height.max(1);
            let dpi_bits = frame.dpi_scale.to_bits();
            while self.group_page_slots.len() < page_count {
                self.group_page_slots.push(LayerSlot::new(
                    &self.device,
                    &self.pipelines,
                    &self.sentinel_sampler,
                    self.format,
                    pw,
                    ph,
                ));
                self.last_layer_metrics.allocation_count += 1;
            }
            for p in 0..page_count {
                let slot = &mut self.group_page_slots[p];
                if slot.ensure_size(
                    &self.device,
                    &self.pipelines,
                    &self.sentinel_sampler,
                    self.format,
                    pw,
                    ph,
                ) {
                    self.last_layer_metrics.allocation_count += 1;
                }
                if slot.last_uniform_key != (pw, ph, dpi_bits) {
                    let u = GpuUniforms::ortho(pw, ph, frame.dpi_scale, [0.0, 0.0], true);
                    self.queue
                        .write_buffer(&slot.uniform_buf, 0, bytemuck::bytes_of(&u));
                    self.counters.buffer_upload_bytes += size_of::<GpuUniforms>() as u64;
                    self.counters.buffer_write_count += 1;
                    slot.last_uniform_key = (pw, ph, dpi_bits);
                }
            }
        }

        // Prepare dedicated layer slots (ALWAYS Rgba8Unorm so compute blur/drop-shadow work on BGRA Metal too!).
        let mut max_mask_w = 0u32;
        let mut max_mask_h = 0u32;
        for op in &self.scratch.ops {
            if let CompiledOp::ApplyLayerMaskSpan { width, height, .. } = *op {
                max_mask_w = max_mask_w.max(width);
                max_mask_h = max_mask_h.max(height);
            }
        }
        if self.scratch.max_layer_slots > 0 {
            while self.layer_slots.len() < self.scratch.max_layer_slots {
                self.layer_slots.push(LayerSlot::new(
                    &self.device,
                    &self.pipelines,
                    &self.sentinel_sampler,
                    wgpu::TextureFormat::Rgba8Unorm,
                    64,
                    64,
                ));
                self.last_layer_metrics.allocation_count += 1;
            }
            // Pass 1: grow each slot to the high-water mark of every PushLayer targeting it
            // this frame (never shrink a shared slot for an effect layer, which would make
            // earlier non-effect layers on the same slot exceed the backing texture size!).
            for op in &self.scratch.ops {
                if let CompiledOp::PushLayer {
                    slot,
                    width,
                    height,
                    ..
                } = *op
                    && self.layer_slots[slot].ensure_capacity(
                        &self.device,
                        &self.pipelines,
                        &self.sentinel_sampler,
                        wgpu::TextureFormat::Rgba8Unorm,
                        width,
                        height,
                    )
                {
                    self.last_layer_metrics.allocation_count += 1;
                }
            }
            // Pass 2: finalize layer uniforms and UV scales against each slot's backing texture size.
            for op in &self.scratch.ops {
                match *op {
                    CompiledOp::PushLayer {
                        slot, uniform_idx, ..
                    } => {
                        let tw = self.layer_slots[slot].tex_width;
                        let th = self.layer_slots[slot].tex_height;
                        self.scratch.layer_uniforms[uniform_idx as usize] =
                            GpuUniforms::ortho(tw, th, frame.dpi_scale, [0.0, 0.0], true);
                    }
                    CompiledOp::PopLayer {
                        slot,
                        width,
                        height,
                        first_vertex,
                        vertex_count,
                        ..
                    } => {
                        let tw = self.layer_slots[slot].tex_width;
                        let th = self.layer_slots[slot].tex_height;
                        if (tw != width || th != height) && vertex_count > 0 {
                            let su = (width as f32) / (tw as f32);
                            let sv = (height as f32) / (th as f32);
                            let start = first_vertex as usize;
                            let end = start + vertex_count as usize;
                            for v in &mut self.scratch.layer_vertices[start..end] {
                                v.texture_coordinate[0] *= su;
                                v.texture_coordinate[1] *= sv;
                            }
                        }
                    }
                    _ => {}
                }
            }
        }
        if max_mask_w > 0 && max_mask_h > 0 {
            let slot = self.mask_slot.get_or_insert_with(|| {
                LayerSlot::new(
                    &self.device,
                    &self.pipelines,
                    &self.sentinel_sampler,
                    wgpu::TextureFormat::Rgba8Unorm,
                    max_mask_w,
                    max_mask_h,
                )
            });
            slot.ensure_capacity(
                &self.device,
                &self.pipelines,
                &self.sentinel_sampler,
                wgpu::TextureFormat::Rgba8Unorm,
                max_mask_w,
                max_mask_h,
            );
            let tw = slot.tex_width;
            let th = slot.tex_height;
            for op in &self.scratch.ops {
                if let CompiledOp::ApplyLayerMaskSpan { uniform_idx, .. } = *op {
                    self.scratch.layer_uniforms[uniform_idx as usize] =
                        GpuUniforms::ortho(tw, th, frame.dpi_scale, [0.0, 0.0], true);
                }
            }
        }

        self.upload_compiled_buffers();
        self.ensure_root_bind_groups();
        for p in 0..page_count {
            self.ensure_group_page_bind_groups(p);
        }
        for s in 0..self.scratch.max_layer_slots {
            self.ensure_layer_bind_groups(s);
        }
        if let Some(mask_slot) = self.mask_slot.as_mut() {
            Self::ensure_slot_bind_groups(
                &self.device,
                &self.pipelines,
                &self.inline_clip_buf,
                &self.style_buf,
                &self.brush_buf,
                &self.stop_buf,
                mask_slot,
            );
        }
        let resource_ns = resource_start.elapsed().as_nanos() as u64;

        let encode_start = Instant::now();
        // PR #511: When destination sampling is active on root, render into `root_dest_slot`
        // and seed it from `target_texture` when `preserve_target` is set!
        let can_copy_target = target_texture.is_some_and(|t| {
            let u = t.usage();
            u.contains(wgpu::TextureUsages::COPY_DST)
                && (!frame.preserve_target || u.contains(wgpu::TextureUsages::COPY_SRC))
        });
        let dest_sampling = self.scratch.uses_destination_sampling && can_copy_target;
        if dest_sampling {
            let slot = self.root_dest_slot.get_or_insert_with(|| {
                LayerSlot::new(
                    &self.device,
                    &self.pipelines,
                    &self.sentinel_sampler,
                    self.format,
                    frame.width,
                    frame.height,
                )
            });
            slot.ensure_size(
                &self.device,
                &self.pipelines,
                &self.sentinel_sampler,
                self.format,
                frame.width,
                frame.height,
            );
            if frame.preserve_target
                && let Some(src_tex) = target_texture
            {
                encoder.copy_texture_to_texture(
                    wgpu::TexelCopyTextureInfo {
                        texture: src_tex,
                        mip_level: 0,
                        origin: wgpu::Origin3d::ZERO,
                        aspect: wgpu::TextureAspect::All,
                    },
                    wgpu::TexelCopyTextureInfo {
                        texture: &slot.texture,
                        mip_level: 0,
                        origin: wgpu::Origin3d::ZERO,
                        aspect: wgpu::TextureAspect::All,
                    },
                    wgpu::Extent3d {
                        width: frame.width,
                        height: frame.height,
                        depth_or_array_layers: 1,
                    },
                );
            }
        }

        self.encode_ops(frame, target_view, dest_sampling, &mut encoder);

        // If destination sampling used root_dest_slot, copy final result back to target_texture.
        if dest_sampling && let (Some(slot), Some(dst_tex)) = (&self.root_dest_slot, target_texture)
        {
            let copy_start = self.frame_capture_enabled.then(Instant::now);
            encoder.copy_texture_to_texture(
                wgpu::TexelCopyTextureInfo {
                    texture: &slot.texture,
                    mip_level: 0,
                    origin: wgpu::Origin3d::ZERO,
                    aspect: wgpu::TextureAspect::All,
                },
                wgpu::TexelCopyTextureInfo {
                    texture: dst_tex,
                    mip_level: 0,
                    origin: wgpu::Origin3d::ZERO,
                    aspect: wgpu::TextureAspect::All,
                },
                wgpu::Extent3d {
                    width: frame.width,
                    height: frame.height,
                    depth_or_array_layers: 1,
                },
            );
            self.record_profiled_pass(
                frame_profiler::FramePassKind::Copy,
                "ProGPU::DestSamplingCopyPass",
                0,
                0,
                frame.width.saturating_mul(frame.height),
                frame_profiler::PGFC_NO_TIMESTAMP_SLOT,
                frame_profiler::PGFC_NO_TIMESTAMP_SLOT,
                copy_start,
            );
        }

        // Fuse pending present copy onto the same encoder (eliminates a second queue.submit!).
        if let Some((src_tex, dst_tex)) = self.pending_present_copy.take() {
            let ext = src_tex.size();
            let dst_ext = dst_tex.size();
            let cw = ext.width.min(dst_ext.width);
            let ch = ext.height.min(dst_ext.height);
            if cw > 0 && ch > 0 {
                let present_start = self.frame_capture_enabled.then(Instant::now);
                encoder.copy_texture_to_texture(
                    wgpu::TexelCopyTextureInfo {
                        texture: &src_tex,
                        mip_level: 0,
                        origin: wgpu::Origin3d::ZERO,
                        aspect: wgpu::TextureAspect::All,
                    },
                    wgpu::TexelCopyTextureInfo {
                        texture: &dst_tex,
                        mip_level: 0,
                        origin: wgpu::Origin3d::ZERO,
                        aspect: wgpu::TextureAspect::All,
                    },
                    wgpu::Extent3d {
                        width: cw,
                        height: ch,
                        depth_or_array_layers: 1,
                    },
                );
                self.record_profiled_pass(
                    frame_profiler::FramePassKind::Present,
                    "ProGPU::PresentCopyPass",
                    0,
                    0,
                    cw.saturating_mul(ch),
                    frame_profiler::PGFC_NO_TIMESTAMP_SLOT,
                    frame_profiler::PGFC_NO_TIMESTAMP_SLOT,
                    present_start,
                );
            }
        }
        let encode_ns = encode_start.elapsed().as_nanos() as u64;
        if self.frame_capture_enabled
            && let Some(tp) = self.timestamp_profiler.as_mut()
        {
            tp.resolve_into_encoder(&mut encoder);
        }

        let submit_start = Instant::now();
        self.queue.submit([encoder.finish()]);
        let finalize_ns = submit_start.elapsed().as_nanos() as u64;
        self.counters.submit_count += 1;
        let total_ns = frame_start.elapsed().as_nanos() as u64;
        self.counters.encode_nanoseconds = total_ns;
        if self.frame_capture_enabled {
            let has_timestamps = if let Some(tp) = self.timestamp_profiler.as_mut() {
                tp.readback_into_passes(&self.device, &self.queue, &mut self.frame_capture_passes)
            } else {
                false
            };
            let framebuffer_hash = target_texture
                .map(|tex| self.compute_texture_framebuffer_hash(tex))
                .unwrap_or(0);
            self.finalize_frame_capture(frame, next_frame_index, has_timestamps, framebuffer_hash);
        }

        let (pages, evictions, growths) = self.glyph_atlas.stats();
        self.counters.glyph_atlas_pages = pages;
        self.counters.glyph_atlas_evictions = evictions;
        self.counters.glyph_atlas_growths = growths;
        self.last_published_counters = self.counters;
        self.last_frame_metrics = wire::FrameMetrics {
            struct_size: wire::FrameMetrics::WIRE_SIZE as u32,
            command_count,
            draw_call_count: self.counters.draw_call_count as u32,
            family_switch_count: 0,
            submission_count: self.counters.submit_count,
            vertex_upload_bytes: self.counters.buffer_upload_bytes,
            index_upload_bytes: 0,
            texture_upload_bytes: self.counters.texture_upload_bytes,
            uniform_upload_bytes: size_of::<GpuUniforms>() as u64,
            coverage_staging_bytes: u64::from(self.glyph_atlas.last_staging_bytes())
                + u64::from(self.path_atlas.last_staging_bytes()),
            payload_hash: 0,
            brush_upload_bytes: self.scratch.brush_bytes.len() as u64,
            gradient_stop_upload_bytes: self.scratch.stop_bytes.len() as u64,
            text_style_upload_bytes: (self.scratch.text_styles.len() * size_of::<GpuTextStyle>())
                as u64,
            color_glyph_upload_bytes: 0,
            cpu_preflight_nanoseconds: compile_ns,
            cpu_resource_nanoseconds: resource_ns,
            cpu_encode_nanoseconds: encode_ns,
            cpu_flush_nanoseconds: 0,
            cpu_finalize_nanoseconds: finalize_ns,
            cpu_total_nanoseconds: total_ns,
        };
        self.image_cache.evict_stale(next_frame_index);
    }

    fn upload_compiled_buffers(&mut self) {
        let mut add = |(_realloc, bytes, calls): (bool, u64, u64)| {
            self.counters.buffer_upload_bytes += bytes;
            self.counters.buffer_write_count += calls;
        };

        // Upload only buffers that actually have data (skip unused buffers on simple scenes!).
        if !self.scratch.batched_solid_boxes.is_empty() {
            add(self.solid_box_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.batched_solid_boxes),
            ));
        }
        if !self.scratch.batched_strokes.is_empty() {
            add(self.stroke_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.batched_strokes),
            ));
        }
        if !self.scratch.batched_monotone_areas.is_empty() {
            add(self.monotone_area_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.batched_monotone_areas),
            ));
        }
        if !self.scratch.batched_upright_glyphs.is_empty() {
            add(self.upright_glyph_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.batched_upright_glyphs),
            ));
        }
        if !self.scratch.batched_clip_glyphs.is_empty() {
            add(self.clip_glyph_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.batched_clip_glyphs),
            ));
        }
        if !self.scratch.batched_upright_glyphs.is_empty()
            || !self.scratch.batched_clip_glyphs.is_empty()
        {
            add(self.style_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.text_styles),
            ));
        }
        if !self.scratch.batched_solid_boxes.is_empty()
            || !self.scratch.batched_strokes.is_empty()
            || !self.scratch.batched_monotone_areas.is_empty()
            || !self.scratch.batched_upright_glyphs.is_empty()
            || !self.scratch.batched_clip_glyphs.is_empty()
            || self.scratch.has_inline_clips
        {
            add(self.inline_clip_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.inline_clips),
            ));
        }
        if !self.scratch.batched_vector_indices.is_empty() {
            add(self.vector_vertex_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.vector_vertices),
            ));
            add(self.vector_index_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.batched_vector_indices),
            ));
        }
        if !self.scratch.batched_path_indices.is_empty() {
            add(self.path_vertex_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.path_vertices),
            ));
            add(self.path_index_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.batched_path_indices),
            ));
        }
        if !self.scratch.batched_vector_indices.is_empty()
            || !self.scratch.batched_path_indices.is_empty()
        {
            add(self
                .brush_buf
                .upload(&self.device, &self.queue, &self.scratch.brush_bytes));
            add(self
                .stop_buf
                .upload(&self.device, &self.queue, &self.scratch.stop_bytes));
        }
        if !self.scratch.batched_image_indices.is_empty() {
            add(self.image_vertex_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.image_vertices),
            ));
            add(self.image_index_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.batched_image_indices),
            ));
        }
        if !self.scratch.layer_vertices.is_empty() {
            add(self.layer_vertex_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.layer_vertices),
            ));
        }
        if !self.scratch.layer_uniforms.is_empty() {
            add(self.layer_uniform_staging_buf.upload(
                &self.device,
                &self.queue,
                bytemuck::cast_slice(&self.scratch.layer_uniforms),
            ));
        }
    }

    fn ensure_root_bind_groups(&mut self) {
        if let Some(clip_buf) = self.inline_clip_buf.buffer() {
            let cg = self.inline_clip_buf.generation();
            if self.root_fast_bg.is_none() || self.root_fast_clip_gen != cg {
                self.root_fast_bg =
                    Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("ProGPU root fast bg"),
                        layout: &self.pipelines.layouts.fast_uniform,
                        entries: &[
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: self.root_uniform_buf.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: clip_buf.as_entire_binding(),
                            },
                        ],
                    }));
                self.root_fast_clip_gen = cg;
            }
            if let Some(style_buf) = self.style_buf.buffer() {
                let sg = self.style_buf.generation();
                if self.root_text_clip_bg.is_none()
                    || self.root_text_style_gen != sg
                    || self.root_text_clip_gen != cg
                {
                    self.root_text_clip_bg =
                        Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                            label: Some("ProGPU root text clip bg"),
                            layout: &self.pipelines.layouts.text_clip_uniform,
                            entries: &[
                                wgpu::BindGroupEntry {
                                    binding: 0,
                                    resource: self.root_uniform_buf.as_entire_binding(),
                                },
                                wgpu::BindGroupEntry {
                                    binding: 1,
                                    resource: style_buf.as_entire_binding(),
                                },
                                wgpu::BindGroupEntry {
                                    binding: 2,
                                    resource: clip_buf.as_entire_binding(),
                                },
                            ],
                        }));
                    self.root_text_style_gen = sg;
                    self.root_text_clip_gen = cg;
                }
            }
        }
        if let (Some(brush_buf), Some(stop_buf)) = (self.brush_buf.buffer(), self.stop_buf.buffer())
        {
            let bg_gen = self.brush_buf.generation();
            let sg_gen = self.stop_buf.generation();
            if self.root_vector_bg.is_none()
                || self.root_vector_brush_gen != bg_gen
                || self.root_vector_stop_gen != sg_gen
            {
                self.root_vector_bg =
                    Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("ProGPU root vector bg"),
                        layout: &self.pipelines.layouts.vector_uniform,
                        entries: &[
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: self.root_uniform_buf.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: brush_buf.as_entire_binding(),
                            },
                            wgpu::BindGroupEntry {
                                binding: 2,
                                resource: stop_buf.as_entire_binding(),
                            },
                        ],
                    }));
                self.root_vector_brush_gen = bg_gen;
                self.root_vector_stop_gen = sg_gen;
            }
        }
    }

    fn encode_ops(
        &mut self,
        frame: &NativeEngineFrame,
        external_target_view: &wgpu::TextureView,
        dest_sampling: bool,
        encoder: &mut wgpu::CommandEncoder,
    ) {
        let mut root_cleared = frame.preserve_target;
        let mut active_layers: Vec<usize> = Vec::new();
        let mut layer_cleared = vec![false; self.layer_slots.len()];
        let clear_color = wgpu::Color {
            r: f64::from(frame.clear_color[0]),
            g: f64::from(frame.clear_color[1]),
            b: f64::from(frame.clear_color[2]),
            a: f64::from(frame.clear_color[3]),
        };

        // 1. Pre-render planned group pages deepest-first (`GROUPS_BEFORE_ROOT_PASS`) BEFORE root pass!
        let page_count = self.scratch.group_page_count;
        for page in (0..page_count).rev() {
            let (draws_start, draws_end) = self.scratch.group_page_spans[page];
            if draws_end > draws_start {
                self.encode_span_pass(
                    SpanTarget::GroupPage(page),
                    wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                    draws_start,
                    draws_end,
                    frame,
                    external_target_view,
                    dest_sampling,
                    encoder,
                );
                self.last_layer_metrics.content_pass_count += 1;
            }
        }

        let op_count = self.scratch.ops.len();
        if op_count == 0 && !root_cleared {
            let encode_start = self.frame_capture_enabled.then(Instant::now);
            let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
            {
                let root_view = if dest_sampling {
                    &self.root_dest_slot.as_ref().expect("root_dest_slot").view
                } else {
                    external_target_view
                };
                let _pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("ProGPU clear-only root pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: root_view,
                        depth_slice: None,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Clear(clear_color),
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    timestamp_writes: ts_w,
                    ..Default::default()
                });
                self.counters.render_pass_count += 1;
            }
            self.record_profiled_pass(
                frame_profiler::FramePassKind::Render,
                "ProGPU::ClearRootPass",
                0,
                0,
                0,
                ts_b,
                ts_e,
                encode_start,
            );
            return;
        }

        for op_idx in 0..op_count {
            match self.scratch.ops[op_idx] {
                CompiledOp::ClearTarget { color } => {
                    let target_slot = active_layers.last().copied();
                    let encode_start = self.frame_capture_enabled.then(Instant::now);
                    let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
                    {
                        let view = match target_slot {
                            Some(s) => &self.layer_slots[s].view,
                            None => {
                                if dest_sampling {
                                    &self.root_dest_slot.as_ref().expect("root_dest_slot").view
                                } else {
                                    external_target_view
                                }
                            }
                        };
                        let _pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                            label: Some("ProGPU clear target pass"),
                            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                                view,
                                depth_slice: None,
                                resolve_target: None,
                                ops: wgpu::Operations {
                                    load: wgpu::LoadOp::Clear(wgpu::Color {
                                        r: f64::from(color[0]),
                                        g: f64::from(color[1]),
                                        b: f64::from(color[2]),
                                        a: f64::from(color[3]),
                                    }),
                                    store: wgpu::StoreOp::Store,
                                },
                            })],
                            timestamp_writes: ts_w,
                            ..Default::default()
                        });
                        self.counters.render_pass_count += 1;
                    }
                    self.record_profiled_pass(
                        frame_profiler::FramePassKind::Render,
                        "ProGPU::ClearTargetPass",
                        0,
                        0,
                        0,
                        ts_b,
                        ts_e,
                        encode_start,
                    );
                    match target_slot {
                        Some(s) => layer_cleared[s] = true,
                        None => root_cleared = true,
                    }
                }
                CompiledOp::PushLayer {
                    slot,
                    uniform_idx,
                    width,
                    height,
                    rel_origin_x,
                    rel_origin_y,
                    ignore_alpha,
                    init_from_background,
                    ..
                } => {
                    self.layer_slots[slot].width = width;
                    self.layer_slots[slot].height = height;
                    if let Some(staging) = self.layer_uniform_staging_buf.buffer() {
                        let byte_off = u64::from(uniform_idx) * (size_of::<GpuUniforms>() as u64);
                        encoder.copy_buffer_to_buffer(
                            staging,
                            byte_off,
                            &self.layer_slots[slot].uniform_buf,
                            0,
                            size_of::<GpuUniforms>() as u64,
                        );
                    }
                    if init_from_background {
                        let parent_slot = active_layers.last().copied();
                        // Ensure parent target is initialized before sampling from it!
                        match parent_slot {
                            Some(ps) if !layer_cleared[ps] => {
                                let encode_start = self.frame_capture_enabled.then(Instant::now);
                                let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
                                {
                                    let _clr =
                                        encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                                            label: Some("ProGPU init-bg parent pre-clear"),
                                            color_attachments: &[Some(
                                                wgpu::RenderPassColorAttachment {
                                                    view: &self.layer_slots[ps].view,
                                                    depth_slice: None,
                                                    resolve_target: None,
                                                    ops: wgpu::Operations {
                                                        load: wgpu::LoadOp::Clear(
                                                            wgpu::Color::TRANSPARENT,
                                                        ),
                                                        store: wgpu::StoreOp::Store,
                                                    },
                                                },
                                            )],
                                            timestamp_writes: ts_w,
                                            ..Default::default()
                                        });
                                    self.counters.render_pass_count += 1;
                                }
                                self.record_profiled_pass(
                                    frame_profiler::FramePassKind::Render,
                                    "ProGPU::InitBgParentPreClearPass",
                                    0,
                                    0,
                                    0,
                                    ts_b,
                                    ts_e,
                                    encode_start,
                                );
                                layer_cleared[ps] = true;
                            }
                            None if !root_cleared => {
                                if self.root_dest_slot.is_some() {
                                    let encode_start =
                                        self.frame_capture_enabled.then(Instant::now);
                                    let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
                                    {
                                        let root_slot =
                                            self.root_dest_slot.as_ref().expect("root_dest_slot");
                                        let _clr = encoder.begin_render_pass(
                                            &wgpu::RenderPassDescriptor {
                                                label: Some("ProGPU init-bg root pre-clear"),
                                                color_attachments: &[Some(
                                                    wgpu::RenderPassColorAttachment {
                                                        view: &root_slot.view,
                                                        depth_slice: None,
                                                        resolve_target: None,
                                                        ops: wgpu::Operations {
                                                            load: wgpu::LoadOp::Clear(clear_color),
                                                            store: wgpu::StoreOp::Store,
                                                        },
                                                    },
                                                )],
                                                timestamp_writes: ts_w,
                                                ..Default::default()
                                            },
                                        );
                                        self.counters.render_pass_count += 1;
                                    }
                                    self.record_profiled_pass(
                                        frame_profiler::FramePassKind::Render,
                                        "ProGPU::InitBgRootPreClearPass",
                                        0,
                                        0,
                                        0,
                                        ts_b,
                                        ts_e,
                                        encode_start,
                                    );
                                    root_cleared = true;
                                }
                            }
                            _ => {}
                        }
                        let sx = rel_origin_x.max(0.0).floor() as u32;
                        let sy = rel_origin_y.max(0.0).floor() as u32;
                        match parent_slot {
                            Some(ps) => {
                                // Both parent and child layer_slots are Rgba8Unorm: direct texture copy!
                                let src_w = self.layer_slots[ps].tex_width;
                                let src_h = self.layer_slots[ps].tex_height;
                                let csx = sx.min(src_w.saturating_sub(1));
                                let csy = sy.min(src_h.saturating_sub(1));
                                let cw = width.min(src_w.saturating_sub(csx));
                                let ch = height.min(src_h.saturating_sub(csy));
                                if cw > 0 && ch > 0 {
                                    encoder.copy_texture_to_texture(
                                        wgpu::TexelCopyTextureInfo {
                                            texture: &self.layer_slots[ps].texture,
                                            mip_level: 0,
                                            origin: wgpu::Origin3d {
                                                x: csx,
                                                y: csy,
                                                z: 0,
                                            },
                                            aspect: wgpu::TextureAspect::All,
                                        },
                                        wgpu::TexelCopyTextureInfo {
                                            texture: &self.layer_slots[slot].texture,
                                            mip_level: 0,
                                            origin: wgpu::Origin3d::ZERO,
                                            aspect: wgpu::TextureAspect::All,
                                        },
                                        wgpu::Extent3d {
                                            width: cw,
                                            height: ch,
                                            depth_or_array_layers: 1,
                                        },
                                    );
                                }
                            }
                            None => {
                                if self.root_dest_slot.is_some() {
                                    if self.format == wgpu::TextureFormat::Rgba8Unorm {
                                        let root =
                                            self.root_dest_slot.as_ref().expect("root_dest_slot");
                                        let src_w = root.tex_width;
                                        let src_h = root.tex_height;
                                        let csx = sx.min(src_w.saturating_sub(1));
                                        let csy = sy.min(src_h.saturating_sub(1));
                                        let cw = width.min(src_w.saturating_sub(csx));
                                        let ch = height.min(src_h.saturating_sub(csy));
                                        if cw > 0 && ch > 0 {
                                            encoder.copy_texture_to_texture(
                                                wgpu::TexelCopyTextureInfo {
                                                    texture: &root.texture,
                                                    mip_level: 0,
                                                    origin: wgpu::Origin3d {
                                                        x: csx,
                                                        y: csy,
                                                        z: 0,
                                                    },
                                                    aspect: wgpu::TextureAspect::All,
                                                },
                                                wgpu::TexelCopyTextureInfo {
                                                    texture: &self.layer_slots[slot].texture,
                                                    mip_level: 0,
                                                    origin: wgpu::Origin3d::ZERO,
                                                    aspect: wgpu::TextureAspect::All,
                                                },
                                                wgpu::Extent3d {
                                                    width: cw,
                                                    height: ch,
                                                    depth_or_array_layers: 1,
                                                },
                                            );
                                        }
                                    } else {
                                        // Cross-format blit (e.g. BGRA8 root_dest_slot -> RGBA8 layer_slot).
                                        self.blit_root_dest_to_layer_slot(
                                            slot,
                                            sx,
                                            sy,
                                            width,
                                            height,
                                            frame.dpi_scale,
                                            encoder,
                                        );
                                    }
                                }
                            }
                        }
                        layer_cleared[slot] = true;
                    } else {
                        layer_cleared[slot] = false;
                        if ignore_alpha {
                            let encode_start = self.frame_capture_enabled.then(Instant::now);
                            let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
                            {
                                let _p = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                                    label: Some("ProGPU opaque layer clear"),
                                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                                        view: &self.layer_slots[slot].view,
                                        depth_slice: None,
                                        resolve_target: None,
                                        ops: wgpu::Operations {
                                            load: wgpu::LoadOp::Clear(wgpu::Color::BLACK),
                                            store: wgpu::StoreOp::Store,
                                        },
                                    })],
                                    timestamp_writes: ts_w,
                                    ..Default::default()
                                });
                                self.counters.render_pass_count += 1;
                            }
                            self.record_profiled_pass(
                                frame_profiler::FramePassKind::Render,
                                "ProGPU::OpaqueLayerClearPass",
                                0,
                                0,
                                0,
                                ts_b,
                                ts_e,
                                encode_start,
                            );
                            layer_cleared[slot] = true;
                        }
                    }
                    active_layers.push(slot);
                }
                CompiledOp::ApplyLayerMaskSpan {
                    slot,
                    width,
                    height,
                    uniform_idx,
                    draws_start,
                    draws_end,
                    blend_mode,
                } => {
                    if !layer_cleared[slot] {
                        let encode_start = self.frame_capture_enabled.then(Instant::now);
                        let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
                        {
                            let _clr = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                                label: Some("ProGPU layer pre-mask clear"),
                                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                                    view: &self.layer_slots[slot].view,
                                    depth_slice: None,
                                    resolve_target: None,
                                    ops: wgpu::Operations {
                                        load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                                        store: wgpu::StoreOp::Store,
                                    },
                                })],
                                timestamp_writes: ts_w,
                                ..Default::default()
                            });
                            self.counters.render_pass_count += 1;
                        }
                        self.record_profiled_pass(
                            frame_profiler::FramePassKind::Mask,
                            "ProGPU::LayerPreMaskClearPass",
                            0,
                            0,
                            0,
                            ts_b,
                            ts_e,
                            encode_start,
                        );
                        layer_cleared[slot] = true;
                    }
                    if let Some(mask_slot) = self.mask_slot.as_mut() {
                        mask_slot.width = width;
                        mask_slot.height = height;
                        if let Some(staging) = self.layer_uniform_staging_buf.buffer() {
                            let byte_off =
                                u64::from(uniform_idx) * (size_of::<GpuUniforms>() as u64);
                            encoder.copy_buffer_to_buffer(
                                staging,
                                byte_off,
                                &mask_slot.uniform_buf,
                                0,
                                size_of::<GpuUniforms>() as u64,
                            );
                        }
                        self.encode_span_pass(
                            SpanTarget::MaskSlot,
                            wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                            draws_start,
                            draws_end,
                            frame,
                            external_target_view,
                            dest_sampling,
                            encoder,
                        );
                        self.composite_mask_slot_onto_layer(
                            slot,
                            width,
                            height,
                            frame.dpi_scale,
                            blend_mode,
                            encoder,
                        );
                    }
                }
                CompiledOp::PopLayer {
                    slot,
                    rel_origin_x,
                    rel_origin_y,
                    width: layer_w,
                    height: layer_h,
                    opacity,
                    blend_mode,
                    first_vertex,
                    vertex_count,
                    custom_triangles,
                    scissor,
                    mask_clips,
                    mask_clip_count,
                    effects_start,
                    effects_end,
                    ..
                } => {
                    active_layers.pop();
                    let has_effects = effects_end > effects_start;
                    if !layer_cleared[slot] {
                        if blend_mode == BLEND_SRC_OVER && !has_effects {
                            continue;
                        }
                        let encode_start = self.frame_capture_enabled.then(Instant::now);
                        let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
                        {
                            let _clr = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                                label: Some("ProGPU empty layer clear"),
                                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                                    view: &self.layer_slots[slot].view,
                                    depth_slice: None,
                                    resolve_target: None,
                                    ops: wgpu::Operations {
                                        load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                                        store: wgpu::StoreOp::Store,
                                    },
                                })],
                                timestamp_writes: ts_w,
                                ..Default::default()
                            });
                            self.counters.render_pass_count += 1;
                        }
                        self.record_profiled_pass(
                            frame_profiler::FramePassKind::Render,
                            "ProGPU::EmptyLayerClearPass",
                            0,
                            0,
                            0,
                            ts_b,
                            ts_e,
                            encode_start,
                        );
                        layer_cleared[slot] = true;
                    }
                    // Apply ordered compute group effect chain (GaussianBlur, BoxBlur, DropShadow) on Rgba8Unorm slot.
                    for eff_idx in effects_start..effects_end {
                        match self.scratch.layer_effects[eff_idx] {
                            CompiledLayerEffect::GaussianBlur { sigma_x, sigma_y } => {
                                self.apply_layer_blur(
                                    slot,
                                    sigma_x * frame.dpi_scale,
                                    sigma_y * frame.dpi_scale,
                                    0,
                                    encoder,
                                );
                            }
                            CompiledLayerEffect::BoxBlur { sigma_x, sigma_y } => {
                                self.apply_layer_blur(
                                    slot,
                                    sigma_x * frame.dpi_scale,
                                    sigma_y * frame.dpi_scale,
                                    1,
                                    encoder,
                                );
                            }
                            CompiledLayerEffect::DropShadow {
                                sigma_x,
                                sigma_y,
                                offset_x,
                                offset_y,
                                color,
                            } => {
                                self.apply_layer_drop_shadow(
                                    slot,
                                    sigma_x * frame.dpi_scale,
                                    sigma_y * frame.dpi_scale,
                                    offset_x * frame.dpi_scale,
                                    offset_y * frame.dpi_scale,
                                    color,
                                    encoder,
                                );
                            }
                        }
                    }

                    let parent_slot = active_layers.last().copied();
                    let parent_format = if parent_slot.is_some() {
                        wgpu::TextureFormat::Rgba8Unorm
                    } else {
                        self.format
                    };
                    let load = match parent_slot {
                        Some(ps) => {
                            if layer_cleared[ps] {
                                wgpu::LoadOp::Load
                            } else {
                                layer_cleared[ps] = true;
                                wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT)
                            }
                        }
                        None => {
                            if root_cleared {
                                wgpu::LoadOp::Load
                            } else {
                                root_cleared = true;
                                wgpu::LoadOp::Clear(clear_color)
                            }
                        }
                    };

                    if vertex_count == 0 {
                        continue;
                    }

                    // Destination-aware AdvancedBlend.wgsl path (Multiply, Screen, Overlay, etc.)
                    if needs_advanced_blend(blend_mode) && !custom_triangles {
                        let (parent_w, parent_h, can_snapshot) = match parent_slot {
                            Some(ps) => (
                                self.layer_slots[ps].width,
                                self.layer_slots[ps].height,
                                true,
                            ),
                            None => (frame.width, frame.height, dest_sampling),
                        };
                        if can_snapshot && parent_w > 0 && parent_h > 0 {
                            // If opacity < 1.0, scale the source layer alpha in-place via mask_slot first!
                            if opacity < 1.0 {
                                self.scale_layer_opacity_in_place(
                                    slot,
                                    layer_w,
                                    layer_h,
                                    opacity,
                                    frame.dpi_scale,
                                    encoder,
                                );
                            }
                            let snap = self.dest_snapshot_slot.get_or_insert_with(|| {
                                LayerSlot::new(
                                    &self.device,
                                    &self.pipelines,
                                    &self.sentinel_sampler,
                                    parent_format,
                                    parent_w,
                                    parent_h,
                                )
                            });
                            snap.ensure_size(
                                &self.device,
                                &self.pipelines,
                                &self.sentinel_sampler,
                                parent_format,
                                parent_w,
                                parent_h,
                            );
                            // Ensure parent is initialized if not yet cleared before copying snapshot.
                            if matches!(load, wgpu::LoadOp::Clear(_)) {
                                let encode_start = self.frame_capture_enabled.then(Instant::now);
                                let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
                                {
                                    let pview = match parent_slot {
                                        Some(ps) => &self.layer_slots[ps].view,
                                        None => {
                                            &self
                                                .root_dest_slot
                                                .as_ref()
                                                .expect("root_dest_slot")
                                                .view
                                        }
                                    };
                                    let _clr =
                                        encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                                            label: Some("ProGPU advanced-blend pre-clear"),
                                            color_attachments: &[Some(
                                                wgpu::RenderPassColorAttachment {
                                                    view: pview,
                                                    depth_slice: None,
                                                    resolve_target: None,
                                                    ops: wgpu::Operations {
                                                        load,
                                                        store: wgpu::StoreOp::Store,
                                                    },
                                                },
                                            )],
                                            timestamp_writes: ts_w,
                                            ..Default::default()
                                        });
                                    self.counters.render_pass_count += 1;
                                }
                                self.record_profiled_pass(
                                    frame_profiler::FramePassKind::Render,
                                    "ProGPU::AdvancedBlendPreClearPass",
                                    0,
                                    0,
                                    0,
                                    ts_b,
                                    ts_e,
                                    encode_start,
                                );
                            }
                            let parent_tex = match parent_slot {
                                Some(ps) => &self.layer_slots[ps].texture,
                                None => {
                                    &self
                                        .root_dest_slot
                                        .as_ref()
                                        .expect("root_dest_slot")
                                        .texture
                                }
                            };
                            let snap = self
                                .dest_snapshot_slot
                                .as_ref()
                                .expect("dest_snapshot_slot");
                            encoder.copy_texture_to_texture(
                                wgpu::TexelCopyTextureInfo {
                                    texture: parent_tex,
                                    mip_level: 0,
                                    origin: wgpu::Origin3d::ZERO,
                                    aspect: wgpu::TextureAspect::All,
                                },
                                wgpu::TexelCopyTextureInfo {
                                    texture: &snap.texture,
                                    mip_level: 0,
                                    origin: wgpu::Origin3d::ZERO,
                                    aspect: wgpu::TextureAspect::All,
                                },
                                wgpu::Extent3d {
                                    width: parent_w,
                                    height: parent_h,
                                    depth_or_array_layers: 1,
                                },
                            );

                            let u = GpuAdvancedBlendUniforms {
                                source_origin: [rel_origin_x, rel_origin_y],
                                source_extent: [layer_w as f32, layer_h as f32],
                                blend_mode,
                                operation_kind: 0,
                                ..Default::default()
                            };
                            let u_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
                                label: Some("ProGPU advanced blend params"),
                                size: size_of::<GpuAdvancedBlendUniforms>() as u64,
                                usage: wgpu::BufferUsages::UNIFORM,
                                mapped_at_creation: true,
                            });
                            u_buf
                                .slice(..)
                                .get_mapped_range_mut()
                                .expect("mapped advanced blend uniform buffer")
                                .copy_from_slice(bytemuck::bytes_of(&u));
                            u_buf.unmap();

                            let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                                label: Some("ProGPU advanced blend bg"),
                                layout: &self.pipelines.layouts.advanced_blend,
                                entries: &[
                                    wgpu::BindGroupEntry {
                                        binding: 0,
                                        resource: wgpu::BindingResource::TextureView(&snap.view),
                                    },
                                    wgpu::BindGroupEntry {
                                        binding: 1,
                                        resource: wgpu::BindingResource::TextureView(
                                            &self.layer_slots[slot].view,
                                        ),
                                    },
                                    wgpu::BindGroupEntry {
                                        binding: 2,
                                        resource: wgpu::BindingResource::TextureView(
                                            &self._sentinel_view,
                                        ),
                                    },
                                    wgpu::BindGroupEntry {
                                        binding: 3,
                                        resource: u_buf.as_entire_binding(),
                                    },
                                ],
                            });
                            let pipe = self.pipelines.get_render(
                                PipelineKey::AdvancedBlend(parent_format),
                                &mut self.counters,
                            );
                            let sx = scissor.x.min(parent_w);
                            let sy = scissor.y.min(parent_h);
                            let sw = scissor.width.min(parent_w.saturating_sub(sx));
                            let sh = scissor.height.min(parent_h.saturating_sub(sy));
                            if sw > 0 && sh > 0 {
                                let encode_start = self.frame_capture_enabled.then(Instant::now);
                                let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
                                {
                                    let pview = match parent_slot {
                                        Some(ps) => &self.layer_slots[ps].view,
                                        None => {
                                            &self
                                                .root_dest_slot
                                                .as_ref()
                                                .expect("root_dest_slot")
                                                .view
                                        }
                                    };
                                    let mut pass =
                                        encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                                            label: Some("ProGPU advanced blend pass"),
                                            color_attachments: &[Some(
                                                wgpu::RenderPassColorAttachment {
                                                    view: pview,
                                                    depth_slice: None,
                                                    resolve_target: None,
                                                    ops: wgpu::Operations {
                                                        load: wgpu::LoadOp::Load,
                                                        store: wgpu::StoreOp::Store,
                                                    },
                                                },
                                            )],
                                            timestamp_writes: ts_w,
                                            ..Default::default()
                                        });
                                    self.counters.render_pass_count += 1;
                                    pass.set_scissor_rect(sx, sy, sw, sh);
                                    pass.set_pipeline(&pipe);
                                    pass.set_bind_group(0, &bg, &[]);
                                    pass.draw(0..3, 0..1);
                                    self.counters.draw_call_count += 1;
                                }
                                self.record_profiled_pass(
                                    frame_profiler::FramePassKind::Render,
                                    "ProGPU::AdvancedBlendPass",
                                    1,
                                    0,
                                    1,
                                    ts_b,
                                    ts_e,
                                    encode_start,
                                );
                            }
                            continue;
                        }
                    }

                    let mask_prev = self.mask_uniform_bytes.len();
                    let mask_binding = self.stage_mask_binding(mask_clips, mask_clip_count);
                    if mask_binding.is_some() {
                        self.flush_mask_uniforms(mask_prev);
                    }
                    let effective_mask_count = if mask_binding.is_some() {
                        mask_clip_count
                    } else {
                        0
                    };

                    let pipe = if needs_advanced_blend(blend_mode) {
                        match effective_mask_count {
                            0 => self.pipelines.get_render(
                                PipelineKey::TexturePremulUnmasked(parent_format),
                                &mut self.counters,
                            ),
                            1 => self.pipelines.get_render(
                                PipelineKey::TexturePremulMasked(parent_format),
                                &mut self.counters,
                            ),
                            _ => self.pipelines.get_render(
                                PipelineKey::TexturePremulChain(parent_format),
                                &mut self.counters,
                            ),
                        }
                    } else if custom_triangles {
                        match effective_mask_count {
                            0 => self.pipelines.get_render(
                                PipelineKey::TexturePerspectiveUnmasked(parent_format),
                                &mut self.counters,
                            ),
                            1 => self.pipelines.get_render(
                                PipelineKey::TexturePerspectiveMasked(parent_format),
                                &mut self.counters,
                            ),
                            _ => self.pipelines.get_render(
                                PipelineKey::TexturePremulChain(parent_format),
                                &mut self.counters,
                            ),
                        }
                    } else if effective_mask_count >= 2 {
                        self.pipelines.get_render(
                            PipelineKey::GroupBlendChain {
                                format: parent_format,
                                blend_mode,
                            },
                            &mut self.counters,
                        )
                    } else {
                        self.pipelines.get_render(
                            PipelineKey::GroupBlend {
                                format: parent_format,
                                blend_mode,
                                masked: effective_mask_count == 1,
                            },
                            &mut self.counters,
                        )
                    };
                    if self.layer_vertex_buf.buffer().is_none() {
                        continue;
                    }
                    let encode_start = self.frame_capture_enabled.then(Instant::now);
                    let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
                    let mut drew = false;
                    {
                        let (parent_view, parent_frame_bg, parent_w, parent_h) = match parent_slot {
                            Some(ps) => (
                                &self.layer_slots[ps].view,
                                &self.layer_slots[ps].frame_only_bg,
                                self.layer_slots[ps].width,
                                self.layer_slots[ps].height,
                            ),
                            None => (
                                if dest_sampling {
                                    &self.root_dest_slot.as_ref().expect("root_dest_slot").view
                                } else {
                                    external_target_view
                                },
                                &self.root_frame_bg,
                                frame.width,
                                frame.height,
                            ),
                        };
                        let lvb = self.layer_vertex_buf.buffer().expect("layer_vertex_buf");
                        let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                            label: Some("ProGPU layer composite pass"),
                            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                                view: parent_view,
                                depth_slice: None,
                                resolve_target: None,
                                ops: wgpu::Operations {
                                    load,
                                    store: wgpu::StoreOp::Store,
                                },
                            })],
                            timestamp_writes: ts_w,
                            ..Default::default()
                        });
                        self.counters.render_pass_count += 1;
                        let sx = scissor.x.min(parent_w);
                        let sy = scissor.y.min(parent_h);
                        let sw = scissor.width.min(parent_w.saturating_sub(sx));
                        let sh = scissor.height.min(parent_h.saturating_sub(sy));
                        if sw > 0 && sh > 0 {
                            pass.set_scissor_rect(sx, sy, sw, sh);
                            pass.set_pipeline(&pipe);
                            pass.set_bind_group(0, parent_frame_bg, &[]);
                            pass.set_bind_group(1, &self.layer_slots[slot].sample_bg, &[]);
                            if let Some(mb) = mask_binding {
                                bind_mask(
                                    &mut pass,
                                    2,
                                    mb,
                                    self.mask_single_bg.as_ref(),
                                    self.mask_chain_bg.as_ref(),
                                );
                            }
                            let v_off = u64::from(first_vertex)
                                * (size_of::<crate::geometry::VectorVertex>() as u64);
                            let v_bytes = u64::from(vertex_count)
                                * (size_of::<crate::geometry::VectorVertex>() as u64);
                            pass.set_vertex_buffer(0, lvb.slice(v_off..v_off + v_bytes));
                            if custom_triangles {
                                pass.draw(0..vertex_count, 0..1);
                            } else {
                                pass.set_index_buffer(
                                    self.layer_index_buf.slice(..),
                                    wgpu::IndexFormat::Uint32,
                                );
                                pass.draw_indexed(0..6, 0, 0..1);
                            }
                            self.counters.draw_call_count += 1;
                            drew = true;
                        }
                    }
                    self.record_profiled_pass(
                        frame_profiler::FramePassKind::Render,
                        "ProGPU::LayerCompositePass",
                        u32::from(drew),
                        0,
                        if drew {
                            if custom_triangles {
                                vertex_count / 3
                            } else {
                                2
                            }
                        } else {
                            0
                        },
                        ts_b,
                        ts_e,
                        encode_start,
                    );
                }
                CompiledOp::Span {
                    draws_start,
                    draws_end,
                } => {
                    let target_slot = active_layers.last().copied();
                    let load = match target_slot {
                        Some(s) => {
                            self.last_layer_metrics.content_pass_count += 1;
                            if layer_cleared[s] {
                                wgpu::LoadOp::Load
                            } else {
                                layer_cleared[s] = true;
                                wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT)
                            }
                        }
                        None => {
                            if root_cleared {
                                wgpu::LoadOp::Load
                            } else {
                                root_cleared = true;
                                wgpu::LoadOp::Clear(clear_color)
                            }
                        }
                    };
                    let target = match target_slot {
                        Some(s) => SpanTarget::LayerSlot(s),
                        None => SpanTarget::Root,
                    };
                    self.encode_span_pass(
                        target,
                        load,
                        draws_start,
                        draws_end,
                        frame,
                        external_target_view,
                        dest_sampling,
                        encoder,
                    );
                }
            }
        }
    }

    #[inline]
    fn get_render_pipeline(&mut self, key: PipelineKey) -> wgpu::RenderPipeline {
        if let Some(p) = self.local_render_pipelines.get(&key) {
            return p.clone();
        }
        let p = self.pipelines.get_render(key, &mut self.counters);
        self.local_render_pipelines.insert(key, p.clone());
        p
    }

    #[allow(clippy::too_many_arguments)]
    fn encode_span_pass(
        &mut self,
        target: SpanTarget,
        load: wgpu::LoadOp<wgpu::Color>,
        draws_start: usize,
        draws_end: usize,
        frame: &NativeEngineFrame,
        external_target_view: &wgpu::TextureView,
        dest_sampling: bool,
        encoder: &mut wgpu::CommandEncoder,
    ) {
        let pass_format = match target {
            SpanTarget::LayerSlot(_) | SpanTarget::MaskSlot => wgpu::TextureFormat::Rgba8Unorm,
            SpanTarget::Root | SpanTarget::GroupPage(_) => self.format,
        };

        // Pre-fetch only pipelines actually needed by this span (zero Mutex locks after warmup
        // and zero eager compilation of unused pipelines).
        let p_stroke = (!self.scratch.batched_strokes.is_empty())
            .then(|| self.get_render_pipeline(PipelineKey::Stroke(pass_format)));
        let p_monotone_area = (!self.scratch.batched_monotone_areas.is_empty())
            .then(|| self.get_render_pipeline(PipelineKey::MonotoneArea(pass_format)));
        let p_upright = (!self.scratch.batched_upright_glyphs.is_empty())
            .then(|| self.get_render_pipeline(PipelineKey::TextUpright(pass_format)));
        let p_clip_glyph = (!self.scratch.batched_clip_glyphs.is_empty())
            .then(|| self.get_render_pipeline(PipelineKey::TextClip(pass_format)));

        // Check exactly which Solid / Vector / Texture pipelines this span actually needs so unused
        // pipelines (especially monolithic Vector.wgsl / Texture.wgsl) are never eagerly compiled.
        let mut need_solid_opaque = false;
        let mut need_solid_alpha = false;
        let mut need_vec_unmasked = false;
        let mut need_vec_gradient_box = false;
        let mut need_vec_gradient_box_masked = false;
        let mut need_vec_gradient_box_chain = false;
        let mut need_vec_solid_path = false;
        let mut need_vec_solid_path_masked = false;
        let mut need_vec_solid_path_chain = false;
        let mut need_vec_masked = false;
        let mut need_vec_chain = false;
        let mut need_tex_ret = false;
        let mut need_tex_premul = false;
        let mut need_tex_inline_clip = false;
        let mut need_tex_masked = false;
        let mut need_tex_chain = false;
        self.span_mask_bindings.clear();
        for draw in &self.scratch.encoded_draws[draws_start..draws_end] {
            match draw {
                EncodedDraw::SolidBox { opaque, .. } => {
                    if *opaque {
                        need_solid_opaque = true;
                    } else {
                        need_solid_alpha = true;
                    }
                }
                EncodedDraw::AnalyticGeneral {
                    inline_clip_count,
                    gradient_box_eligible,
                    ..
                } => {
                    if *gradient_box_eligible {
                        if *inline_clip_count == 1 {
                            need_vec_gradient_box_masked = true;
                        } else if *inline_clip_count >= 2 {
                            need_vec_gradient_box_chain = true;
                        } else {
                            need_vec_gradient_box = true;
                        }
                    } else if *inline_clip_count == 1 {
                        need_vec_masked = true;
                    } else if *inline_clip_count >= 2 {
                        need_vec_chain = true;
                    } else {
                        need_vec_unmasked = true;
                    }
                }
                EncodedDraw::Path {
                    inline_clip_count,
                    solid_only,
                    ..
                } => {
                    if *solid_only {
                        if *inline_clip_count == 1 {
                            need_vec_solid_path_masked = true;
                        } else if *inline_clip_count >= 2 {
                            need_vec_solid_path_chain = true;
                        } else {
                            need_vec_solid_path = true;
                        }
                    } else if *inline_clip_count == 1 {
                        need_vec_masked = true;
                    } else if *inline_clip_count >= 2 {
                        need_vec_chain = true;
                    } else {
                        need_vec_unmasked = true;
                    }
                }
                EncodedDraw::Image {
                    uses_inline_clip: true,
                    ..
                } => {
                    need_tex_inline_clip = true;
                }
                EncodedDraw::Image {
                    uses_inline_clip: false,
                    premultiplied,
                    inline_clip_count,
                    ..
                } => {
                    if *inline_clip_count == 1 {
                        need_tex_masked = true;
                    } else if *inline_clip_count >= 2 {
                        need_tex_chain = true;
                    } else if *premultiplied {
                        need_tex_premul = true;
                    } else {
                        need_tex_ret = true;
                    }
                }
                EncodedDraw::GroupPageComposite {
                    inline_clip_count, ..
                } => {
                    if *inline_clip_count == 1 {
                        need_tex_masked = true;
                    } else if *inline_clip_count >= 2 {
                        need_tex_chain = true;
                    } else {
                        need_tex_premul = true;
                    }
                }
                _ => {}
            }
        }
        if need_vec_masked
            || need_vec_chain
            || need_vec_gradient_box_masked
            || need_vec_gradient_box_chain
            || need_vec_solid_path_masked
            || need_vec_solid_path_chain
            || need_tex_masked
            || need_tex_chain
        {
            let mask_prev = self.mask_uniform_bytes.len();
            self.span_mask_bindings.reserve(draws_end - draws_start);
            for draw_idx in draws_start..draws_end {
                let mb = match &self.scratch.encoded_draws[draw_idx] {
                    EncodedDraw::AnalyticGeneral {
                        inline_clips,
                        inline_clip_count,
                        ..
                    }
                    | EncodedDraw::Path {
                        inline_clips,
                        inline_clip_count,
                        ..
                    }
                    | EncodedDraw::Image {
                        uses_inline_clip: false,
                        inline_clips,
                        inline_clip_count,
                        ..
                    }
                    | EncodedDraw::GroupPageComposite {
                        inline_clips,
                        inline_clip_count,
                        ..
                    } if *inline_clip_count > 0 => {
                        let clips = *inline_clips;
                        let count = *inline_clip_count;
                        self.stage_mask_binding(clips, count)
                    }
                    _ => None,
                };
                self.span_mask_bindings.push(mb);
            }
            self.flush_mask_uniforms(mask_prev);
        }

        let p_solid_opaque = need_solid_opaque
            .then(|| self.get_render_pipeline(PipelineKey::SolidBoxOpaque(pass_format)));
        let p_solid_alpha = need_solid_alpha
            .then(|| self.get_render_pipeline(PipelineKey::SolidBoxAlpha(pass_format)));
        let p_vector = need_vec_unmasked
            .then(|| self.get_render_pipeline(PipelineKey::VectorUnmasked(pass_format)));
        let p_vector_gradient_box = need_vec_gradient_box
            .then(|| self.get_render_pipeline(PipelineKey::VectorGradientBox(pass_format)));
        let p_vector_gradient_box_masked = need_vec_gradient_box_masked
            .then(|| self.get_render_pipeline(PipelineKey::VectorGradientBoxMasked(pass_format)));
        let p_vector_gradient_box_chain = need_vec_gradient_box_chain
            .then(|| self.get_render_pipeline(PipelineKey::VectorGradientBoxChain(pass_format)));
        let p_vector_solid_path = need_vec_solid_path
            .then(|| self.get_render_pipeline(PipelineKey::VectorSolidPathUnmasked(pass_format)));
        let p_vector_solid_path_masked = need_vec_solid_path_masked
            .then(|| self.get_render_pipeline(PipelineKey::VectorSolidPathMasked(pass_format)));
        let p_vector_solid_path_chain = need_vec_solid_path_chain
            .then(|| self.get_render_pipeline(PipelineKey::VectorSolidPathChain(pass_format)));
        let p_vector_masked = need_vec_masked
            .then(|| self.get_render_pipeline(PipelineKey::VectorMasked(pass_format)));
        let p_vector_chain =
            need_vec_chain.then(|| self.get_render_pipeline(PipelineKey::VectorChain(pass_format)));
        let p_image_ret = need_tex_ret
            .then(|| self.get_render_pipeline(PipelineKey::TextureRetainedUnmasked(pass_format)));
        let p_image_inline_clip = need_tex_inline_clip
            .then(|| self.get_render_pipeline(PipelineKey::TextureRetainedClip(pass_format)));
        let p_image_premul = need_tex_premul
            .then(|| self.get_render_pipeline(PipelineKey::TexturePremulUnmasked(pass_format)));
        let p_image_masked = need_tex_masked
            .then(|| self.get_render_pipeline(PipelineKey::TexturePremulMasked(pass_format)));
        let p_image_chain = need_tex_chain
            .then(|| self.get_render_pipeline(PipelineKey::TexturePremulChain(pass_format)));

        let pass_label = match target {
            SpanTarget::GroupPage(_) => "ProGPU::GroupPagePrePass",
            SpanTarget::LayerSlot(_) => "ProGPU::LayerSpanPass",
            SpanTarget::MaskSlot => "ProGPU::LayerMaskSpanPass",
            SpanTarget::Root => "ProGPU::RootSpanPass",
        };
        let pass_kind = match target {
            SpanTarget::MaskSlot => frame_profiler::FramePassKind::Mask,
            _ => frame_profiler::FramePassKind::Render,
        };
        let pass_encode_start = self.frame_capture_enabled.then(Instant::now);
        let draws_before = self.counters.draw_call_count;
        let (ts_begin_slot, ts_end_slot, ts_writes) = profile_render_ts!(self);

        let (view, target_w, target_h, fast_bg, text_bg, vec_bg, frame_bg) = match target {
            SpanTarget::Root => (
                if dest_sampling {
                    &self.root_dest_slot.as_ref().expect("root_dest_slot").view
                } else {
                    external_target_view
                },
                frame.width,
                frame.height,
                self.root_fast_bg.as_ref(),
                self.root_text_clip_bg.as_ref(),
                self.root_vector_bg.as_ref(),
                &self.root_frame_bg,
            ),
            SpanTarget::LayerSlot(s) => (
                &self.layer_slots[s].view,
                self.layer_slots[s].width.min(self.layer_slots[s].tex_width),
                self.layer_slots[s]
                    .height
                    .min(self.layer_slots[s].tex_height),
                self.layer_slots[s].fast_bg.as_ref(),
                self.layer_slots[s].text_clip_bg.as_ref(),
                self.layer_slots[s].vector_bg.as_ref(),
                &self.layer_slots[s].frame_only_bg,
            ),
            SpanTarget::GroupPage(p) => (
                &self.group_page_slots[p].view,
                self.group_page_slots[p]
                    .width
                    .min(self.group_page_slots[p].tex_width),
                self.group_page_slots[p]
                    .height
                    .min(self.group_page_slots[p].tex_height),
                self.group_page_slots[p].fast_bg.as_ref(),
                self.group_page_slots[p].text_clip_bg.as_ref(),
                self.group_page_slots[p].vector_bg.as_ref(),
                &self.group_page_slots[p].frame_only_bg,
            ),
            SpanTarget::MaskSlot => {
                let ms = self.mask_slot.as_ref().expect("mask_slot");
                (
                    &ms.view,
                    ms.width.min(ms.tex_width),
                    ms.height.min(ms.tex_height),
                    ms.fast_bg.as_ref(),
                    ms.text_clip_bg.as_ref(),
                    ms.vector_bg.as_ref(),
                    &ms.frame_only_bg,
                )
            }
        };

        let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
            label: Some(pass_label),
            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                view,
                depth_slice: None,
                resolve_target: None,
                ops: wgpu::Operations {
                    load,
                    store: wgpu::StoreOp::Store,
                },
            })],
            timestamp_writes: ts_writes,
            ..Default::default()
        });
        self.counters.render_pass_count += 1;

        let mut last_scissor: Option<ScissorRect> = None;
        let mut last_family: u8 = u8::MAX;
        let mut last_atlas_page: u16 = u16::MAX;

        for (local_i, draw) in self.scratch.encoded_draws[draws_start..draws_end]
            .iter()
            .enumerate()
        {
            let scissor = match draw {
                EncodedDraw::SolidBox { scissor, .. }
                | EncodedDraw::Stroke { scissor, .. }
                | EncodedDraw::MonotoneArea { scissor, .. }
                | EncodedDraw::UprightGlyph { scissor, .. }
                | EncodedDraw::ClipGlyph { scissor, .. }
                | EncodedDraw::AnalyticGeneral { scissor, .. }
                | EncodedDraw::Path { scissor, .. }
                | EncodedDraw::Image { scissor, .. }
                | EncodedDraw::GroupPageComposite { scissor, .. } => *scissor,
            };
            let sx = scissor.x.min(target_w);
            let sy = scissor.y.min(target_h);
            let sw = scissor.width.min(target_w.saturating_sub(sx));
            let sh = scissor.height.min(target_h.saturating_sub(sy));
            if sw == 0 || sh == 0 {
                continue;
            }
            let clamped = ScissorRect {
                x: sx,
                y: sy,
                width: sw,
                height: sh,
            };
            if last_scissor != Some(clamped) {
                pass.set_scissor_rect(sx, sy, sw, sh);
                last_scissor = Some(clamped);
            }

            let mask_binding = self.span_mask_bindings.get(local_i).copied().flatten();

            match draw {
                EncodedDraw::SolidBox {
                    first,
                    count,
                    opaque,
                    ..
                } => {
                    let fam = if *opaque { 0 } else { 1 };
                    let pipe = if *opaque {
                        p_solid_opaque.as_ref()
                    } else {
                        p_solid_alpha.as_ref()
                    };
                    if let (Some(pipe), Some(bg), Some(vb)) =
                        (pipe, fast_bg, self.solid_box_buf.buffer())
                    {
                        if last_family != fam {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            pass.set_vertex_buffer(0, vb.slice(..));
                            last_family = fam;
                        }
                        pass.draw(0..6, *first..(*first + *count));
                        self.counters.draw_call_count += 1;
                    }
                }
                EncodedDraw::Stroke { first, count, .. } => {
                    if let (Some(pipe), Some(bg), Some(vb)) =
                        (&p_stroke, fast_bg, self.stroke_buf.buffer())
                    {
                        if last_family != 2 {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            pass.set_vertex_buffer(0, vb.slice(..));
                            last_family = 2;
                        }
                        pass.draw(0..6, *first..(*first + *count));
                        self.counters.draw_call_count += 1;
                    }
                }
                EncodedDraw::MonotoneArea { first, count, .. } => {
                    if let (Some(pipe), Some(bg), Some(vb)) =
                        (&p_monotone_area, fast_bg, self.monotone_area_buf.buffer())
                    {
                        if last_family != 7 {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            pass.set_vertex_buffer(0, vb.slice(..));
                            last_family = 7;
                        }
                        pass.draw(0..6, *first..(*first + *count));
                        self.counters.draw_call_count += 1;
                    }
                }
                EncodedDraw::UprightGlyph {
                    first,
                    count,
                    atlas_page,
                    ..
                } => {
                    if let (Some(pipe), Some(bg), Some(atlas_bg), Some(vb)) = (
                        &p_upright,
                        text_bg,
                        self.glyph_atlas.bind_group_for_page(*atlas_page),
                        self.upright_glyph_buf.buffer(),
                    ) {
                        if last_family != 3 || last_atlas_page != *atlas_page {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            pass.set_bind_group(1, atlas_bg, &[]);
                            pass.set_vertex_buffer(0, vb.slice(..));
                            last_family = 3;
                            last_atlas_page = *atlas_page;
                        }
                        pass.draw(0..6, *first..(*first + *count));
                        self.counters.draw_call_count += 1;
                    }
                }
                EncodedDraw::ClipGlyph {
                    first,
                    count,
                    atlas_page,
                    ..
                } => {
                    if let (Some(pipe), Some(bg), Some(atlas_bg), Some(vb)) = (
                        &p_clip_glyph,
                        text_bg,
                        self.glyph_atlas.bind_group_for_page(*atlas_page),
                        self.clip_glyph_buf.buffer(),
                    ) {
                        if last_family != 4 || last_atlas_page != *atlas_page {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            pass.set_bind_group(1, atlas_bg, &[]);
                            pass.set_vertex_buffer(0, vb.slice(..));
                            last_family = 4;
                            last_atlas_page = *atlas_page;
                        }
                        pass.draw(0..6, *first..(*first + *count));
                        self.counters.draw_call_count += 1;
                    }
                }
                EncodedDraw::AnalyticGeneral {
                    first_index,
                    index_count,
                    inline_clip_count,
                    gradient_box_eligible,
                    ..
                } => {
                    let (pipe, use_mask, is_unmasked_grad_box) =
                        match (*inline_clip_count, mask_binding, *gradient_box_eligible) {
                            (1, Some(_), true) => {
                                (p_vector_gradient_box_masked.as_ref(), true, false)
                            }
                            (2.., Some(_), true) => {
                                (p_vector_gradient_box_chain.as_ref(), true, false)
                            }
                            (_, _, true) => (p_vector_gradient_box.as_ref(), false, true),
                            (1, Some(_), false) => (p_vector_masked.as_ref(), true, false),
                            (2.., Some(_), false) => (p_vector_chain.as_ref(), true, false),
                            _ => (p_vector.as_ref(), false, false),
                        };
                    if let (Some(pipe), Some(bg), Some(vb), Some(ib)) = (
                        pipe,
                        vec_bg,
                        self.vector_vertex_buf.buffer(),
                        self.vector_index_buf.buffer(),
                    ) {
                        let target_family = if is_unmasked_grad_box { 15 } else { 5 };
                        if use_mask || last_family != target_family {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            if !is_unmasked_grad_box {
                                pass.set_bind_group(1, &self.sentinel_tex_bg, &[]);
                            }
                            if let Some(mb) = mask_binding.filter(|_| use_mask) {
                                bind_mask(
                                    &mut pass,
                                    2,
                                    mb,
                                    self.mask_single_bg.as_ref(),
                                    self.mask_chain_bg.as_ref(),
                                );
                            }
                            pass.set_vertex_buffer(0, vb.slice(..));
                            pass.set_index_buffer(ib.slice(..), wgpu::IndexFormat::Uint32);
                            last_family = if use_mask { u8::MAX } else { target_family };
                        }
                        pass.draw_indexed(*first_index..(*first_index + *index_count), 0, 0..1);
                        self.counters.draw_call_count += 1;
                    }
                }
                EncodedDraw::Path {
                    first_index,
                    index_count,
                    atlas_page,
                    inline_clip_count,
                    solid_only,
                    ..
                } => {
                    let (pipe, use_mask, target_family) =
                        match (*inline_clip_count, mask_binding, *solid_only) {
                            (1, Some(_), true) => (p_vector_solid_path_masked.as_ref(), true, 16),
                            (2.., Some(_), true) => (p_vector_solid_path_chain.as_ref(), true, 16),
                            (_, _, true) => (p_vector_solid_path.as_ref(), false, 16),
                            (1, Some(_), false) => (p_vector_masked.as_ref(), true, 6),
                            (2.., Some(_), false) => (p_vector_chain.as_ref(), true, 6),
                            _ => (p_vector.as_ref(), false, 6),
                        };
                    if let (Some(pipe), Some(bg), Some(atlas_bg), Some(vb), Some(ib)) = (
                        pipe,
                        vec_bg,
                        self.path_atlas.bind_group_for_page(*atlas_page),
                        self.path_vertex_buf.buffer(),
                        self.path_index_buf.buffer(),
                    ) {
                        if use_mask
                            || last_family != target_family
                            || last_atlas_page != *atlas_page
                        {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            pass.set_bind_group(1, atlas_bg, &[]);
                            if let Some(mb) = mask_binding.filter(|_| use_mask) {
                                bind_mask(
                                    &mut pass,
                                    2,
                                    mb,
                                    self.mask_single_bg.as_ref(),
                                    self.mask_chain_bg.as_ref(),
                                );
                            }
                            pass.set_vertex_buffer(0, vb.slice(..));
                            pass.set_index_buffer(ib.slice(..), wgpu::IndexFormat::Uint32);
                            last_family = if use_mask { u8::MAX } else { target_family };
                            last_atlas_page = *atlas_page;
                        }
                        pass.draw_indexed(*first_index..(*first_index + *index_count), 0, 0..1);
                        self.counters.draw_call_count += 1;
                    }
                }
                EncodedDraw::Image {
                    first_index,
                    index_count,
                    bind_group,
                    premultiplied,
                    uses_inline_clip,
                    inline_clip_count,
                    ..
                } => {
                    if *uses_inline_clip {
                        if let (Some(pipe), Some(bg), Some(vb), Some(ib)) = (
                            p_image_inline_clip.as_ref(),
                            fast_bg,
                            self.image_vertex_buf.buffer(),
                            self.image_index_buf.buffer(),
                        ) {
                            if last_family != 14 {
                                pass.set_pipeline(pipe);
                                pass.set_bind_group(0, bg, &[]);
                                pass.set_vertex_buffer(0, vb.slice(..));
                                pass.set_index_buffer(ib.slice(..), wgpu::IndexFormat::Uint32);
                                last_family = 14;
                            }
                            pass.set_bind_group(1, bind_group, &[]);
                            pass.draw_indexed(*first_index..(*first_index + *index_count), 0, 0..1);
                            self.counters.draw_call_count += 1;
                        }
                    } else {
                        let (pipe, use_mask) = match (*inline_clip_count, mask_binding) {
                            (1, Some(_)) => (p_image_masked.as_ref(), true),
                            (2.., Some(_)) => (p_image_chain.as_ref(), true),
                            _ if *premultiplied => (p_image_premul.as_ref(), false),
                            _ => (p_image_ret.as_ref(), false),
                        };
                        if let (Some(pipe), Some(vb), Some(ib)) = (
                            pipe,
                            self.image_vertex_buf.buffer(),
                            self.image_index_buf.buffer(),
                        ) {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, frame_bg, &[]);
                            pass.set_bind_group(1, bind_group, &[]);
                            if let Some(mb) = mask_binding.filter(|_| use_mask) {
                                bind_mask(
                                    &mut pass,
                                    2,
                                    mb,
                                    self.mask_single_bg.as_ref(),
                                    self.mask_chain_bg.as_ref(),
                                );
                            }
                            pass.set_vertex_buffer(0, vb.slice(..));
                            pass.set_index_buffer(ib.slice(..), wgpu::IndexFormat::Uint32);
                            pass.draw_indexed(*first_index..(*first_index + *index_count), 0, 0..1);
                            self.counters.draw_call_count += 1;
                            last_family = u8::MAX;
                        }
                    }
                }
                EncodedDraw::GroupPageComposite {
                    page,
                    first_index,
                    index_count,
                    inline_clip_count,
                    ..
                } => {
                    let (pipe, use_mask) = match (*inline_clip_count, mask_binding) {
                        (1, Some(_)) => (p_image_masked.as_ref(), true),
                        (2.., Some(_)) => (p_image_chain.as_ref(), true),
                        _ => (p_image_premul.as_ref(), false),
                    };
                    let fam = 8 + *page;
                    if let (Some(pipe), Some(vb), Some(ib)) = (
                        pipe,
                        self.image_vertex_buf.buffer(),
                        self.image_index_buf.buffer(),
                    ) {
                        if use_mask || last_family != fam {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, frame_bg, &[]);
                            pass.set_bind_group(
                                1,
                                &self.group_page_slots[*page as usize].sample_bg,
                                &[],
                            );
                            if let Some(mb) = mask_binding.filter(|_| use_mask) {
                                bind_mask(
                                    &mut pass,
                                    2,
                                    mb,
                                    self.mask_single_bg.as_ref(),
                                    self.mask_chain_bg.as_ref(),
                                );
                            }
                            pass.set_vertex_buffer(0, vb.slice(..));
                            pass.set_index_buffer(ib.slice(..), wgpu::IndexFormat::Uint32);
                            last_family = if use_mask { u8::MAX } else { fam };
                        }
                        pass.draw_indexed(*first_index..(*first_index + *index_count), 0, 0..1);
                        self.counters.draw_call_count += 1;
                        self.last_layer_metrics.composite_pass_count += 1;
                    }
                }
            }
        }
        drop(pass);
        if pass_encode_start.is_some() {
            let draw_calls = self
                .counters
                .draw_call_count
                .saturating_sub(draws_before)
                .min(u64::from(u32::MAX)) as u32;
            let primitive_count =
                draws_end.saturating_sub(draws_start).min(u32::MAX as usize) as u32;
            self.record_profiled_pass(
                pass_kind,
                pass_label,
                draw_calls,
                0,
                primitive_count,
                ts_begin_slot,
                ts_end_slot,
                pass_encode_start,
            );
        }
    }

    fn ensure_layer_bind_groups(&mut self, slot_idx: usize) {
        Self::ensure_slot_bind_groups(
            &self.device,
            &self.pipelines,
            &self.inline_clip_buf,
            &self.style_buf,
            &self.brush_buf,
            &self.stop_buf,
            &mut self.layer_slots[slot_idx],
        );
    }

    fn ensure_group_page_bind_groups(&mut self, page_idx: usize) {
        Self::ensure_slot_bind_groups(
            &self.device,
            &self.pipelines,
            &self.inline_clip_buf,
            &self.style_buf,
            &self.brush_buf,
            &self.stop_buf,
            &mut self.group_page_slots[page_idx],
        );
    }

    fn ensure_slot_bind_groups(
        device: &wgpu::Device,
        pipelines: &SharedPipelineCache,
        inline_clip_buf: &GrowBuffer,
        style_buf: &GrowBuffer,
        brush_buf: &GrowBuffer,
        stop_buf: &GrowBuffer,
        slot: &mut LayerSlot,
    ) {
        if let Some(clip_buf) = inline_clip_buf.buffer() {
            let cg = inline_clip_buf.generation();
            if slot.fast_bg.is_none() || slot.fast_clip_gen != cg {
                slot.fast_bg = Some(device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU layer fast bg"),
                    layout: &pipelines.layouts.fast_uniform,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: slot.uniform_buf.as_entire_binding(),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: clip_buf.as_entire_binding(),
                        },
                    ],
                }));
                slot.fast_clip_gen = cg;
            }
            if let Some(style_b) = style_buf.buffer() {
                let sg = style_buf.generation();
                if slot.text_clip_bg.is_none()
                    || slot.text_style_gen != sg
                    || slot.text_clip_gen != cg
                {
                    slot.text_clip_bg =
                        Some(device.create_bind_group(&wgpu::BindGroupDescriptor {
                            label: Some("ProGPU layer text bg"),
                            layout: &pipelines.layouts.text_clip_uniform,
                            entries: &[
                                wgpu::BindGroupEntry {
                                    binding: 0,
                                    resource: slot.uniform_buf.as_entire_binding(),
                                },
                                wgpu::BindGroupEntry {
                                    binding: 1,
                                    resource: style_b.as_entire_binding(),
                                },
                                wgpu::BindGroupEntry {
                                    binding: 2,
                                    resource: clip_buf.as_entire_binding(),
                                },
                            ],
                        }));
                    slot.text_style_gen = sg;
                    slot.text_clip_gen = cg;
                }
            }
        }
        if let (Some(brush_b), Some(stop_b)) = (brush_buf.buffer(), stop_buf.buffer()) {
            let bg = brush_buf.generation();
            let sg = stop_buf.generation();
            if slot.vector_bg.is_none() || slot.vector_brush_gen != bg || slot.vector_stop_gen != sg
            {
                slot.vector_bg = Some(device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU layer vector bg"),
                    layout: &pipelines.layouts.vector_uniform,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: slot.uniform_buf.as_entire_binding(),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: brush_b.as_entire_binding(),
                        },
                        wgpu::BindGroupEntry {
                            binding: 2,
                            resource: stop_b.as_entire_binding(),
                        },
                    ],
                }));
                slot.vector_brush_gen = bg;
                slot.vector_stop_gen = sg;
            }
        }
    }

    fn stage_mask_binding(&mut self, clips: [u32; 4], count: u8) -> Option<MaskBinding> {
        let count = (count as usize).min(4);
        if count == 0 {
            return None;
        }
        let first = *self.scratch.inline_clips.get(clips[0] as usize)?;
        let align = self.mask_uniform_align;
        let off0 = self.mask_uniform_bytes.len();
        let stride0 = size_of::<GpuMaskSamplingUniforms>().div_ceil(align) * align;
        self.mask_uniform_bytes.resize(off0 + stride0, 0);
        self.mask_uniform_bytes[off0..off0 + size_of::<GpuMaskSamplingUniforms>()]
            .copy_from_slice(bytemuck::bytes_of(&first));

        if count == 1 {
            return Some(MaskBinding::Single(off0 as u32));
        }

        let mut chain = GpuMaskChainUniforms::default();
        for (dst, &clip_idx) in chain.masks.iter_mut().zip(clips[1..count].iter()) {
            if let Some(m) = self.scratch.inline_clips.get(clip_idx as usize) {
                *dst = *m;
            }
        }
        let off1 = self.mask_uniform_bytes.len();
        let stride1 = size_of::<GpuMaskChainUniforms>().div_ceil(align) * align;
        self.mask_uniform_bytes.resize(off1 + stride1, 0);
        self.mask_uniform_bytes[off1..off1 + size_of::<GpuMaskChainUniforms>()]
            .copy_from_slice(bytemuck::bytes_of(&chain));
        Some(MaskBinding::Chain(off0 as u32, off1 as u32))
    }

    fn flush_mask_uniforms(&mut self, prev_len: usize) {
        let total = self.mask_uniform_bytes.len();
        if total <= prev_len {
            return;
        }
        let grew = self.mask_uniform_buf.ensure(&self.device, total as u64);
        let buf = self.mask_uniform_buf.buffer().expect("mask_uniform_buf");
        if grew || self.mask_bg_gen != self.mask_uniform_buf.generation() {
            self.queue.write_buffer(buf, 0, &self.mask_uniform_bytes);
            self.counters.buffer_upload_bytes += total as u64;
            self.counters.buffer_write_count += 1;
            self.mask_single_bg = Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU single mask dynamic bg"),
                layout: &self.pipelines.layouts.mask_binding,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::Sampler(&self.sentinel_sampler),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(&self._sentinel_view),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                            buffer: buf,
                            offset: 0,
                            size: std::num::NonZeroU64::new(
                                size_of::<GpuMaskSamplingUniforms>() as u64
                            ),
                        }),
                    },
                ],
            }));
            self.mask_chain_bg = Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU chain mask dynamic bg"),
                layout: &self.pipelines.layouts.mask_chain_binding,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::Sampler(&self.sentinel_sampler),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(&self._sentinel_view),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                            buffer: buf,
                            offset: 0,
                            size: std::num::NonZeroU64::new(
                                size_of::<GpuMaskSamplingUniforms>() as u64
                            ),
                        }),
                    },
                    wgpu::BindGroupEntry {
                        binding: 3,
                        resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                            buffer: buf,
                            offset: 0,
                            size: std::num::NonZeroU64::new(
                                size_of::<GpuMaskChainUniforms>() as u64
                            ),
                        }),
                    },
                ],
            }));
            self.mask_bg_gen = self.mask_uniform_buf.generation();
        } else {
            let slice = &self.mask_uniform_bytes[prev_len..total];
            self.queue.write_buffer(buf, prev_len as u64, slice);
            self.counters.buffer_upload_bytes += slice.len() as u64;
            self.counters.buffer_write_count += 1;
        }
    }
}

#[inline]
fn bind_mask<'p>(
    pass: &mut wgpu::RenderPass<'p>,
    group: u32,
    binding: MaskBinding,
    single_bg: Option<&'p wgpu::BindGroup>,
    chain_bg: Option<&'p wgpu::BindGroup>,
) {
    match binding {
        MaskBinding::Single(off0) => {
            if let Some(bg) = single_bg {
                pass.set_bind_group(group, bg, &[off0]);
            }
        }
        MaskBinding::Chain(off0, off1) => {
            if let Some(bg) = chain_bg {
                pass.set_bind_group(group, bg, &[off0, off1]);
            }
        }
    }
}

impl NativeEngine {
    #[allow(clippy::too_many_arguments)]
    fn blit_root_dest_to_layer_slot(
        &mut self,
        slot_idx: usize,
        sx: u32,
        sy: u32,
        width: u32,
        height: u32,
        dpi_scale: f32,
        encoder: &mut wgpu::CommandEncoder,
    ) {
        let Some(root) = &self.root_dest_slot else {
            return;
        };
        let inv_dpi = 1.0 / dpi_scale.max(1.0e-4);
        let rw = root.tex_width.max(1) as f32;
        let rh = root.tex_height.max(1) as f32;
        let u0 = sx as f32 / rw;
        let v0 = sy as f32 / rh;
        let u1 = (sx + width) as f32 / rw;
        let v1 = (sy + height) as f32 / rh;
        let x1 = width as f32 * inv_dpi;
        let y1 = height as f32 * inv_dpi;
        let make = |x, y, u, v| crate::geometry::VectorVertex {
            position: [x, y],
            color: [1.0, 1.0, 0.0, 1.0],
            texture_coordinate: [u, v],
            brush_index: 0.0,
            shape_size: [0.0, 0.0],
            corner_radius: 0.0,
            stroke_thickness: 0.0,
            shape_type: 1.0,
        };
        let verts = [
            make(0.0, 0.0, u0, v0),
            make(x1, 0.0, u1, v0),
            make(x1, y1, u1, v1),
            make(0.0, y1, u0, v1),
        ];
        let vb = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU init-bg blit verts"),
            size: size_of_val(&verts) as u64,
            usage: wgpu::BufferUsages::VERTEX,
            mapped_at_creation: true,
        });
        vb.slice(..)
            .get_mapped_range_mut()
            .expect("mapped init-bg blit verts")
            .copy_from_slice(bytemuck::cast_slice(&verts));
        vb.unmap();

        let pipe = self.pipelines.get_render(
            PipelineKey::GroupBlend {
                format: wgpu::TextureFormat::Rgba8Unorm,
                blend_mode: BLEND_SRC,
                masked: false,
            },
            &mut self.counters,
        );
        let encode_start = self.frame_capture_enabled.then(Instant::now);
        let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
        {
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("ProGPU init-bg format blit"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &self.layer_slots[slot_idx].view,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                timestamp_writes: ts_w,
                ..Default::default()
            });
            self.counters.render_pass_count += 1;
            pass.set_scissor_rect(0, 0, width, height);
            pass.set_pipeline(&pipe);
            pass.set_bind_group(0, &self.layer_slots[slot_idx].frame_only_bg, &[]);
            pass.set_bind_group(1, &root.sample_bg, &[]);
            pass.set_vertex_buffer(0, vb.slice(..));
            pass.set_index_buffer(self.layer_index_buf.slice(..), wgpu::IndexFormat::Uint32);
            pass.draw_indexed(0..6, 0, 0..1);
            self.counters.draw_call_count += 1;
        }
        self.record_profiled_pass(
            frame_profiler::FramePassKind::Render,
            "ProGPU::InitBgFormatBlitPass",
            1,
            0,
            2,
            ts_b,
            ts_e,
            encode_start,
        );
    }

    fn composite_mask_slot_onto_layer(
        &mut self,
        slot_idx: usize,
        width: u32,
        height: u32,
        dpi_scale: f32,
        blend_mode: u32,
        encoder: &mut wgpu::CommandEncoder,
    ) {
        let Some(mask_slot) = &self.mask_slot else {
            return;
        };
        let inv_dpi = 1.0 / dpi_scale.max(1.0e-4);
        let x1 = width as f32 * inv_dpi;
        let y1 = height as f32 * inv_dpi;
        let u1 = width as f32 / mask_slot.tex_width.max(1) as f32;
        let v1 = height as f32 / mask_slot.tex_height.max(1) as f32;
        let make = |x, y, u, v| crate::geometry::VectorVertex {
            position: [x, y],
            color: [1.0, 1.0, 0.0, 1.0],
            texture_coordinate: [u, v],
            brush_index: 0.0,
            shape_size: [0.0, 0.0],
            corner_radius: 0.0,
            stroke_thickness: 0.0,
            shape_type: 1.0,
        };
        let verts = [
            make(0.0, 0.0, 0.0, 0.0),
            make(x1, 0.0, u1, 0.0),
            make(x1, y1, u1, v1),
            make(0.0, y1, 0.0, v1),
        ];
        let vb = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU mask composite verts"),
            size: size_of_val(&verts) as u64,
            usage: wgpu::BufferUsages::VERTEX,
            mapped_at_creation: true,
        });
        vb.slice(..)
            .get_mapped_range_mut()
            .expect("mapped mask composite verts")
            .copy_from_slice(bytemuck::cast_slice(&verts));
        vb.unmap();

        let pipe = self.pipelines.get_render(
            PipelineKey::GroupBlend {
                format: wgpu::TextureFormat::Rgba8Unorm,
                blend_mode,
                masked: false,
            },
            &mut self.counters,
        );
        let encode_start = self.frame_capture_enabled.then(Instant::now);
        let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
        {
            let mask_slot = self.mask_slot.as_ref().expect("mask_slot");
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("ProGPU layer mask composite"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &self.layer_slots[slot_idx].view,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Load,
                        store: wgpu::StoreOp::Store,
                    },
                })],
                timestamp_writes: ts_w,
                ..Default::default()
            });
            self.counters.render_pass_count += 1;
            pass.set_scissor_rect(0, 0, width, height);
            pass.set_pipeline(&pipe);
            pass.set_bind_group(0, &self.layer_slots[slot_idx].frame_only_bg, &[]);
            pass.set_bind_group(1, &mask_slot.sample_bg, &[]);
            pass.set_vertex_buffer(0, vb.slice(..));
            pass.set_index_buffer(self.layer_index_buf.slice(..), wgpu::IndexFormat::Uint32);
            pass.draw_indexed(0..6, 0, 0..1);
            self.counters.draw_call_count += 1;
        }
        self.record_profiled_pass(
            frame_profiler::FramePassKind::Mask,
            "ProGPU::LayerMaskCompositePass",
            1,
            0,
            2,
            ts_b,
            ts_e,
            encode_start,
        );
    }

    fn scale_layer_opacity_in_place(
        &mut self,
        slot_idx: usize,
        width: u32,
        height: u32,
        opacity: f32,
        dpi_scale: f32,
        encoder: &mut wgpu::CommandEncoder,
    ) {
        let opacity = opacity.clamp(0.0, 1.0);
        let temp = self.mask_slot.get_or_insert_with(|| {
            LayerSlot::new(
                &self.device,
                &self.pipelines,
                &self.sentinel_sampler,
                wgpu::TextureFormat::Rgba8Unorm,
                width,
                height,
            )
        });
        temp.ensure_capacity(
            &self.device,
            &self.pipelines,
            &self.sentinel_sampler,
            wgpu::TextureFormat::Rgba8Unorm,
            width,
            height,
        );
        let tw = temp.tex_width;
        let th = temp.tex_height;
        let u = GpuUniforms::ortho(tw, th, dpi_scale, [0.0, 0.0], true);
        let u_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU opacity scale uniform"),
            size: size_of::<GpuUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM,
            mapped_at_creation: true,
        });
        u_buf
            .slice(..)
            .get_mapped_range_mut()
            .expect("mapped opacity uniform")
            .copy_from_slice(bytemuck::bytes_of(&u));
        u_buf.unmap();
        let frame_bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU opacity frame bg"),
            layout: &self.pipelines.layouts.frame_only,
            entries: &[wgpu::BindGroupEntry {
                binding: 0,
                resource: u_buf.as_entire_binding(),
            }],
        });

        let inv_dpi = 1.0 / dpi_scale.max(1.0e-4);
        let x1 = width as f32 * inv_dpi;
        let y1 = height as f32 * inv_dpi;
        let src_tw = self.layer_slots[slot_idx].tex_width.max(1) as f32;
        let src_th = self.layer_slots[slot_idx].tex_height.max(1) as f32;
        let u1 = width as f32 / src_tw;
        let v1 = height as f32 / src_th;
        let make = |x, y, u_c, v_c| crate::geometry::VectorVertex {
            position: [x, y],
            color: [opacity, 1.0, 0.0, opacity],
            texture_coordinate: [u_c, v_c],
            brush_index: 0.0,
            shape_size: [0.0, 0.0],
            corner_radius: 0.0,
            stroke_thickness: 0.0,
            shape_type: 1.0,
        };
        let verts = [
            make(0.0, 0.0, 0.0, 0.0),
            make(x1, 0.0, u1, 0.0),
            make(x1, y1, u1, v1),
            make(0.0, y1, 0.0, v1),
        ];
        let vb = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU opacity scale verts"),
            size: size_of_val(&verts) as u64,
            usage: wgpu::BufferUsages::VERTEX,
            mapped_at_creation: true,
        });
        vb.slice(..)
            .get_mapped_range_mut()
            .expect("mapped opacity verts")
            .copy_from_slice(bytemuck::cast_slice(&verts));
        vb.unmap();

        let pipe = self.pipelines.get_render(
            PipelineKey::GroupBlend {
                format: wgpu::TextureFormat::Rgba8Unorm,
                blend_mode: BLEND_SRC,
                masked: false,
            },
            &mut self.counters,
        );
        let encode_start = self.frame_capture_enabled.then(Instant::now);
        let (ts_b, ts_e, ts_w) = profile_render_ts!(self);
        {
            let temp = self.mask_slot.as_ref().expect("mask_slot");
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("ProGPU advanced-blend opacity scale"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &temp.view,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                timestamp_writes: ts_w,
                ..Default::default()
            });
            self.counters.render_pass_count += 1;
            pass.set_scissor_rect(0, 0, width, height);
            pass.set_pipeline(&pipe);
            pass.set_bind_group(0, &frame_bg, &[]);
            pass.set_bind_group(1, &self.layer_slots[slot_idx].sample_bg, &[]);
            pass.set_vertex_buffer(0, vb.slice(..));
            pass.set_index_buffer(self.layer_index_buf.slice(..), wgpu::IndexFormat::Uint32);
            pass.draw_indexed(0..6, 0, 0..1);
            self.counters.draw_call_count += 1;
        }
        self.record_profiled_pass(
            frame_profiler::FramePassKind::Render,
            "ProGPU::AdvancedBlendOpacityScalePass",
            1,
            0,
            2,
            ts_b,
            ts_e,
            encode_start,
        );
        let temp = self.mask_slot.as_ref().expect("mask_slot");
        encoder.copy_texture_to_texture(
            temp.texture.as_image_copy(),
            self.layer_slots[slot_idx].texture.as_image_copy(),
            wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
        );
    }

    fn make_blur_uniform(&self, sigma: f32, kernel_type: u32) -> wgpu::Buffer {
        let radius = if kernel_type == 1 {
            (sigma.ceil() as u32).clamp(1, 128)
        } else {
            ((sigma * 3.0).ceil() as u32).clamp(1, 128)
        };
        let params = GpuGaussianBlurParams {
            sigma,
            radius,
            kernel_type,
            padding1: 0,
        };
        let buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU blur params"),
            size: size_of::<GpuGaussianBlurParams>() as u64,
            usage: wgpu::BufferUsages::UNIFORM,
            mapped_at_creation: true,
        });
        buf.slice(..)
            .get_mapped_range_mut()
            .expect("mapped blur params")
            .copy_from_slice(bytemuck::bytes_of(&params));
        buf.unmap();
        buf
    }

    fn apply_layer_blur(
        &mut self,
        slot_idx: usize,
        sigma_x: f32,
        sigma_y: f32,
        kernel_type: u32,
        encoder: &mut wgpu::CommandEncoder,
    ) {
        let do_x = sigma_x.is_finite() && sigma_x > 0.0;
        let do_y = sigma_y.is_finite() && sigma_y > 0.0;
        if !do_x && !do_y {
            return;
        }
        self.layer_slots[slot_idx].ensure_effect_scratch(&self.device);
        let w = self.layer_slots[slot_idx]
            .width
            .min(self.layer_slots[slot_idx].tex_width);
        let h = self.layer_slots[slot_idx]
            .height
            .min(self.layer_slots[slot_idx].tex_height);
        let exact_size =
            self.layer_slots[slot_idx].tex_width == w && self.layer_slots[slot_idx].tex_height == h;
        if !exact_size && let Some(src_tex) = &self.layer_slots[slot_idx].scratch_src_tex {
            encoder.copy_texture_to_texture(
                self.layer_slots[slot_idx].texture.as_image_copy(),
                src_tex.as_image_copy(),
                wgpu::Extent3d {
                    width: w,
                    height: h,
                    depth_or_array_layers: 1,
                },
            );
        }
        let h_pipe = if do_x {
            Some(
                self.pipelines
                    .get_compute(PipelineKey::BlurHorizontal, &mut self.counters),
            )
        } else {
            None
        };
        let v_pipe = if do_y {
            Some(
                self.pipelines
                    .get_compute(PipelineKey::BlurVertical, &mut self.counters),
            )
        } else {
            None
        };
        let u_x = do_x.then(|| self.make_blur_uniform(sigma_x, kernel_type));
        let u_y = do_y.then(|| self.make_blur_uniform(sigma_y, kernel_type));
        let encode_start = self.frame_capture_enabled.then(Instant::now);
        let (ts_b, ts_e, ts_w) = profile_compute_ts!(self);
        let wg_x = w.div_ceil(16);
        let wg_y = h.div_ceil(16);
        let wg_total = wg_x.saturating_mul(wg_y);
        let (use_t2, dispatches, pass_label) = {
            let slot = &self.layer_slots[slot_idx];
            let src_view = if exact_size {
                &slot.view
            } else {
                slot.scratch_src_view.as_ref().unwrap_or(&slot.view)
            };
            let (Some(v1), Some(v2), Some(_t1), Some(_t2)) = (
                &slot.scratch_view,
                &slot.scratch_view2,
                &slot.scratch_tex,
                &slot.scratch_tex2,
            ) else {
                return;
            };

            match (h_pipe, u_x, v_pipe, u_y) {
                (Some(hp), Some(ux), Some(vp), Some(uy)) => {
                    let bg_h = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("ProGPU blur h"),
                        layout: &self.pipelines.layouts.blur_compute,
                        entries: &[
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: wgpu::BindingResource::TextureView(src_view),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: wgpu::BindingResource::TextureView(v1),
                            },
                            wgpu::BindGroupEntry {
                                binding: 2,
                                resource: ux.as_entire_binding(),
                            },
                        ],
                    });
                    let bg_v = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("ProGPU blur v"),
                        layout: &self.pipelines.layouts.blur_compute,
                        entries: &[
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: wgpu::BindingResource::TextureView(v1),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: wgpu::BindingResource::TextureView(v2),
                            },
                            wgpu::BindGroupEntry {
                                binding: 2,
                                resource: uy.as_entire_binding(),
                            },
                        ],
                    });
                    let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                        label: Some("ProGPU blur compute"),
                        timestamp_writes: ts_w,
                    });
                    cpass.set_pipeline(&hp);
                    cpass.set_bind_group(0, &bg_h, &[]);
                    cpass.dispatch_workgroups(wg_x, wg_y, 1);
                    cpass.set_pipeline(&vp);
                    cpass.set_bind_group(0, &bg_v, &[]);
                    cpass.dispatch_workgroups(wg_x, wg_y, 1);
                    self.counters.compute_pass_count += 1;
                    self.counters.dispatch_count += 2;
                    (true, 2u32, "ProGPU::LayerBlurComputePass")
                }
                (Some(hp), Some(ux), None, _) => {
                    let bg_h = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("ProGPU blur h only"),
                        layout: &self.pipelines.layouts.blur_compute,
                        entries: &[
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: wgpu::BindingResource::TextureView(src_view),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: wgpu::BindingResource::TextureView(v1),
                            },
                            wgpu::BindGroupEntry {
                                binding: 2,
                                resource: ux.as_entire_binding(),
                            },
                        ],
                    });
                    let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                        label: Some("ProGPU blur h compute"),
                        timestamp_writes: ts_w,
                    });
                    cpass.set_pipeline(&hp);
                    cpass.set_bind_group(0, &bg_h, &[]);
                    cpass.dispatch_workgroups(wg_x, wg_y, 1);
                    self.counters.compute_pass_count += 1;
                    self.counters.dispatch_count += 1;
                    (false, 1u32, "ProGPU::LayerBlurHComputePass")
                }
                (None, _, Some(vp), Some(uy)) => {
                    let bg_v = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("ProGPU blur v only"),
                        layout: &self.pipelines.layouts.blur_compute,
                        entries: &[
                            wgpu::BindGroupEntry {
                                binding: 0,
                                resource: wgpu::BindingResource::TextureView(src_view),
                            },
                            wgpu::BindGroupEntry {
                                binding: 1,
                                resource: wgpu::BindingResource::TextureView(v2),
                            },
                            wgpu::BindGroupEntry {
                                binding: 2,
                                resource: uy.as_entire_binding(),
                            },
                        ],
                    });
                    let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                        label: Some("ProGPU blur v compute"),
                        timestamp_writes: ts_w,
                    });
                    cpass.set_pipeline(&vp);
                    cpass.set_bind_group(0, &bg_v, &[]);
                    cpass.dispatch_workgroups(wg_x, wg_y, 1);
                    self.counters.compute_pass_count += 1;
                    self.counters.dispatch_count += 1;
                    (true, 1u32, "ProGPU::LayerBlurVComputePass")
                }
                _ => return,
            }
        };
        self.record_profiled_pass(
            frame_profiler::FramePassKind::Compute,
            pass_label,
            0,
            dispatches,
            wg_total.saturating_mul(dispatches),
            ts_b,
            ts_e,
            encode_start,
        );
        let slot = &self.layer_slots[slot_idx];
        let result_tex = if use_t2 {
            slot.scratch_tex2.as_ref().expect("scratch_tex2")
        } else {
            slot.scratch_tex.as_ref().expect("scratch_tex")
        };
        encoder.copy_texture_to_texture(
            result_tex.as_image_copy(),
            slot.texture.as_image_copy(),
            wgpu::Extent3d {
                width: w,
                height: h,
                depth_or_array_layers: 1,
            },
        );
    }

    #[allow(clippy::too_many_arguments)]
    fn apply_layer_drop_shadow(
        &mut self,
        slot_idx: usize,
        sigma_x: f32,
        sigma_y: f32,
        offset_x: f32,
        offset_y: f32,
        color: [f32; 4],
        encoder: &mut wgpu::CommandEncoder,
    ) {
        self.layer_slots[slot_idx].ensure_effect_scratch(&self.device);
        let w = self.layer_slots[slot_idx]
            .width
            .min(self.layer_slots[slot_idx].tex_width);
        let h = self.layer_slots[slot_idx]
            .height
            .min(self.layer_slots[slot_idx].tex_height);
        let exact_size =
            self.layer_slots[slot_idx].tex_width == w && self.layer_slots[slot_idx].tex_height == h;
        if !exact_size && let Some(src_tex) = &self.layer_slots[slot_idx].scratch_src_tex {
            encoder.copy_texture_to_texture(
                self.layer_slots[slot_idx].texture.as_image_copy(),
                src_tex.as_image_copy(),
                wgpu::Extent3d {
                    width: w,
                    height: h,
                    depth_or_array_layers: 1,
                },
            );
        }
        let do_x = sigma_x.is_finite() && sigma_x > 0.0;
        let do_y = sigma_y.is_finite() && sigma_y > 0.0;
        let wg_x = w.div_ceil(16);
        let wg_y = h.div_ceil(16);
        let wg_total = wg_x.saturating_mul(wg_y);

        // Produce blurred shadow alpha into scratch_view2 (t2).
        if do_x && do_y {
            let u_x = self.make_blur_uniform(sigma_x, 0);
            let u_y = self.make_blur_uniform(sigma_y, 0);
            let h_pipe = self
                .pipelines
                .get_compute(PipelineKey::BlurHorizontal, &mut self.counters);
            let v_pipe = self
                .pipelines
                .get_compute(PipelineKey::BlurVertical, &mut self.counters);
            let encode_start = self.frame_capture_enabled.then(Instant::now);
            let (ts_b, ts_e, ts_w) = profile_compute_ts!(self);
            {
                let slot = &self.layer_slots[slot_idx];
                let src_view = if exact_size {
                    &slot.view
                } else {
                    slot.scratch_src_view.as_ref().unwrap_or(&slot.view)
                };
                let (Some(v1), Some(v2)) = (&slot.scratch_view, &slot.scratch_view2) else {
                    return;
                };
                let bg_h = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU shadow blur h"),
                    layout: &self.pipelines.layouts.blur_compute,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(src_view),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::TextureView(v1),
                        },
                        wgpu::BindGroupEntry {
                            binding: 2,
                            resource: u_x.as_entire_binding(),
                        },
                    ],
                });
                let bg_v = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU shadow blur v"),
                    layout: &self.pipelines.layouts.blur_compute,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(v1),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::TextureView(v2),
                        },
                        wgpu::BindGroupEntry {
                            binding: 2,
                            resource: u_y.as_entire_binding(),
                        },
                    ],
                });
                let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                    label: Some("ProGPU shadow blur"),
                    timestamp_writes: ts_w,
                });
                cpass.set_pipeline(&h_pipe);
                cpass.set_bind_group(0, &bg_h, &[]);
                cpass.dispatch_workgroups(wg_x, wg_y, 1);
                cpass.set_pipeline(&v_pipe);
                cpass.set_bind_group(0, &bg_v, &[]);
                cpass.dispatch_workgroups(wg_x, wg_y, 1);
                self.counters.compute_pass_count += 1;
                self.counters.dispatch_count += 2;
            }
            self.record_profiled_pass(
                frame_profiler::FramePassKind::Compute,
                "ProGPU::DropShadowBlurComputePass",
                0,
                2,
                wg_total.saturating_mul(2),
                ts_b,
                ts_e,
                encode_start,
            );
        } else if do_x {
            let u_x = self.make_blur_uniform(sigma_x, 0);
            let h_pipe = self
                .pipelines
                .get_compute(PipelineKey::BlurHorizontal, &mut self.counters);
            let encode_start = self.frame_capture_enabled.then(Instant::now);
            let (ts_b, ts_e, ts_w) = profile_compute_ts!(self);
            {
                let slot = &self.layer_slots[slot_idx];
                let src_view = if exact_size {
                    &slot.view
                } else {
                    slot.scratch_src_view.as_ref().unwrap_or(&slot.view)
                };
                let Some(v2) = &slot.scratch_view2 else {
                    return;
                };
                let bg_h = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU shadow blur h"),
                    layout: &self.pipelines.layouts.blur_compute,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(src_view),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::TextureView(v2),
                        },
                        wgpu::BindGroupEntry {
                            binding: 2,
                            resource: u_x.as_entire_binding(),
                        },
                    ],
                });
                let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                    label: Some("ProGPU shadow blur h"),
                    timestamp_writes: ts_w,
                });
                cpass.set_pipeline(&h_pipe);
                cpass.set_bind_group(0, &bg_h, &[]);
                cpass.dispatch_workgroups(wg_x, wg_y, 1);
                self.counters.compute_pass_count += 1;
                self.counters.dispatch_count += 1;
            }
            self.record_profiled_pass(
                frame_profiler::FramePassKind::Compute,
                "ProGPU::DropShadowBlurHComputePass",
                0,
                1,
                wg_total,
                ts_b,
                ts_e,
                encode_start,
            );
        } else if do_y {
            let u_y = self.make_blur_uniform(sigma_y, 0);
            let v_pipe = self
                .pipelines
                .get_compute(PipelineKey::BlurVertical, &mut self.counters);
            let encode_start = self.frame_capture_enabled.then(Instant::now);
            let (ts_b, ts_e, ts_w) = profile_compute_ts!(self);
            {
                let slot = &self.layer_slots[slot_idx];
                let src_view = if exact_size {
                    &slot.view
                } else {
                    slot.scratch_src_view.as_ref().unwrap_or(&slot.view)
                };
                let Some(v2) = &slot.scratch_view2 else {
                    return;
                };
                let bg_v = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU shadow blur v"),
                    layout: &self.pipelines.layouts.blur_compute,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(src_view),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::TextureView(v2),
                        },
                        wgpu::BindGroupEntry {
                            binding: 2,
                            resource: u_y.as_entire_binding(),
                        },
                    ],
                });
                let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                    label: Some("ProGPU shadow blur v"),
                    timestamp_writes: ts_w,
                });
                cpass.set_pipeline(&v_pipe);
                cpass.set_bind_group(0, &bg_v, &[]);
                cpass.dispatch_workgroups(wg_x, wg_y, 1);
                self.counters.compute_pass_count += 1;
                self.counters.dispatch_count += 1;
            }
            self.record_profiled_pass(
                frame_profiler::FramePassKind::Compute,
                "ProGPU::DropShadowBlurVComputePass",
                0,
                1,
                wg_total,
                ts_b,
                ts_e,
                encode_start,
            );
        } else {
            let slot = &self.layer_slots[slot_idx];
            if let Some(t2) = &slot.scratch_tex2 {
                encoder.copy_texture_to_texture(
                    slot.texture.as_image_copy(),
                    t2.as_image_copy(),
                    wgpu::Extent3d {
                        width: w,
                        height: h,
                        depth_or_array_layers: 1,
                    },
                );
            }
        }
        let s_params = GpuDropShadowParams {
            offset: [offset_x, offset_y],
            padding: [0.0, 0.0],
            color,
        };
        let shadow_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU drop shadow params"),
            size: size_of::<GpuDropShadowParams>() as u64,
            usage: wgpu::BufferUsages::UNIFORM,
            mapped_at_creation: true,
        });
        shadow_buf
            .slice(..)
            .get_mapped_range_mut()
            .expect("mapped drop shadow params")
            .copy_from_slice(bytemuck::bytes_of(&s_params));
        shadow_buf.unmap();

        let ds_pipe = self
            .pipelines
            .get_compute(PipelineKey::DropShadowCompose, &mut self.counters);
        let encode_start = self.frame_capture_enabled.then(Instant::now);
        let (ts_b, ts_e, ts_w) = profile_compute_ts!(self);
        {
            let slot = &self.layer_slots[slot_idx];
            let src_view = if exact_size {
                &slot.view
            } else {
                slot.scratch_src_view.as_ref().unwrap_or(&slot.view)
            };
            let (Some(v1), Some(v2), Some(_t1)) =
                (&slot.scratch_view, &slot.scratch_view2, &slot.scratch_tex)
            else {
                return;
            };
            let bg_ds = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU drop shadow compose"),
                layout: &self.pipelines.layouts.drop_shadow_compute,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::TextureView(src_view),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(v2),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: wgpu::BindingResource::TextureView(v1),
                    },
                    wgpu::BindGroupEntry {
                        binding: 3,
                        resource: shadow_buf.as_entire_binding(),
                    },
                ],
            });
            let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("ProGPU drop shadow compose"),
                timestamp_writes: ts_w,
            });
            cpass.set_pipeline(&ds_pipe);
            cpass.set_bind_group(0, &bg_ds, &[]);
            cpass.dispatch_workgroups(wg_x, wg_y, 1);
            self.counters.compute_pass_count += 1;
            self.counters.dispatch_count += 1;
        }
        self.record_profiled_pass(
            frame_profiler::FramePassKind::Compute,
            "ProGPU::DropShadowComposeComputePass",
            0,
            1,
            wg_total,
            ts_b,
            ts_e,
            encode_start,
        );
        let slot = &self.layer_slots[slot_idx];
        let t1 = slot.scratch_tex.as_ref().expect("scratch_tex");
        encoder.copy_texture_to_texture(
            t1.as_image_copy(),
            slot.texture.as_image_copy(),
            wgpu::Extent3d {
                width: w,
                height: h,
                depth_or_array_layers: 1,
            },
        );
    }
}

fn texture_format_bpp(format: wgpu::TextureFormat) -> u64 {
    match format {
        wgpu::TextureFormat::R8Unorm => 1,
        wgpu::TextureFormat::Rg8Unorm => 2,
        wgpu::TextureFormat::Rgba16Float => 8,
        wgpu::TextureFormat::Rgba32Float => 16,
        _ => 4,
    }
}

fn unpack_f16(bits: u16) -> f32 {
    let sign = u32::from(bits & 0x8000) << 16;
    let exp = (bits >> 10) & 0x1F;
    let mant = u32::from(bits & 0x03FF);
    if exp == 0 {
        if mant == 0 {
            f32::from_bits(sign)
        } else {
            let mut m = mant;
            let mut e = -14i32;
            while (m & 0x0400) == 0 {
                m <<= 1;
                e -= 1;
            }
            m &= 0x03FF;
            let f_exp = ((e + 127) as u32) << 23;
            f32::from_bits(sign | f_exp | (m << 13))
        }
    } else if exp == 31 {
        0.0
    } else {
        let f_exp = (u32::from(exp) + 112) << 23;
        f32::from_bits(sign | f_exp | (mant << 13))
    }
}

fn create_layer_texture(
    device: &wgpu::Device,
    format: wgpu::TextureFormat,
    width: u32,
    height: u32,
    label: &str,
) -> (wgpu::Texture, wgpu::TextureView) {
    let tex = device.create_texture(&wgpu::TextureDescriptor {
        label: Some(label),
        size: wgpu::Extent3d {
            width,
            height,
            depth_or_array_layers: 1,
        },
        mip_level_count: 1,
        sample_count: 1,
        dimension: wgpu::TextureDimension::D2,
        format,
        usage: wgpu::TextureUsages::RENDER_ATTACHMENT
            | wgpu::TextureUsages::TEXTURE_BINDING
            | wgpu::TextureUsages::COPY_SRC
            | wgpu::TextureUsages::COPY_DST,
        view_formats: &[],
        texture_binding_view_dimension: None,
    });
    let view = tex.create_view(&Default::default());
    (tex, view)
}

#[cfg(test)]
mod band_tests {
    use super::*;
    use crate::native_scene::builder::NativeBandSceneRecorder;
    use crate::native_scene::wire;

    #[test]
    fn band_splits_are_monotone_aligned_and_cover_height() {
        let splits = compute_band_splits(900, 4, 16, 64);
        assert_eq!(splits.len(), 5);
        assert_eq!(splits[0], 0);
        assert_eq!(*splits.last().unwrap(), 900);
        for w in splits.windows(2) {
            assert!(w[0] < w[1]);
        }
        for &interior in &splits[1..splits.len() - 1] {
            assert_eq!(interior % 16, 0);
        }
        assert_eq!(compute_band_splits(0, 4, 16, 64), vec![0, 0]);
        assert!(active_bands_for_dirty_rows(&[0, 0], None).is_empty());
        assert_eq!(compute_band_splits(10, 4, 16, 64), vec![0, 10]);
    }

    #[test]
    fn dirty_rows_filter_only_intersecting_bands() {
        let splits = compute_band_splits(800, 4, 16, 64);
        assert_eq!(splits, vec![0, 192, 400, 592, 800]);
        let mid = active_bands_for_dirty_rows(&splits, Some((210, 390)));
        assert_eq!(
            mid,
            vec![NativeBandRange {
                band_index: 1,
                y0: 192,
                y1: 400
            }]
        );
        let edge = active_bands_for_dirty_rows(&splits, Some((399, 401)));
        assert_eq!(edge.len(), 2);
        assert_eq!(edge[0].band_index, 1);
        assert_eq!(edge[1].band_index, 2);
    }

    #[test]
    fn band_scene_recorder_filters_commands_and_recycles_buffers() {
        let mut recorder = NativeBandSceneRecorder::new(500);
        let rects = [
            (10.0f32, 20.0f32),
            (110.0, 20.0),
            (210.0, 20.0),
            (310.0, 20.0),
            (88.0, 24.0),
        ];
        let bands = recorder
            .record_in_bands(400, 4, 1, None, 16, 64, |_idx, y0, y1, b| {
                for &(y, h) in &rects {
                    if y + h <= y0 as f32 || y >= y1 as f32 {
                        continue;
                    }
                    let prim = wire::AnalyticPrimitive {
                        kind: wire::constants::PRIMITIVE_RECTANGLE,
                        x: 8.0,
                        y,
                        width: 32.0,
                        height: h,
                        color: wire::Color {
                            r: 1.0,
                            g: 0.25,
                            b: 0.5,
                            a: 1.0,
                        },
                        transform: wire::Affine2d {
                            m11: 1.0,
                            m22: 1.0,
                            ..Default::default()
                        },
                        ..Default::default()
                    };
                    b.draw_analytic(
                        &[prim],
                        &[],
                        wire::ImageRect {
                            x: 8.0,
                            y,
                            width: 32.0,
                            height: h,
                        },
                        crate::native_scene::NO_INDEX,
                    )?;
                }
                Ok(())
            })
            .expect("record 4 bands");
        assert_eq!(bands.len(), 4);
        assert_eq!(
            bands
                .iter()
                .map(|b| b.metrics.command_count)
                .collect::<Vec<_>>(),
            vec![2, 2, 1, 1]
        );

        let dirty = recorder
            .record_in_bands(400, 4, 2, Some((220, 280)), 16, 64, |_idx, y0, _y1, b| {
                let prim = wire::AnalyticPrimitive {
                    kind: wire::constants::PRIMITIVE_RECTANGLE,
                    x: 8.0,
                    y: y0 as f32,
                    width: 32.0,
                    height: 16.0,
                    color: wire::Color {
                        r: 0.2,
                        g: 0.8,
                        b: 0.4,
                        a: 1.0,
                    },
                    transform: wire::Affine2d {
                        m11: 1.0,
                        m22: 1.0,
                        ..Default::default()
                    },
                    ..Default::default()
                };
                b.draw_analytic(
                    &[prim],
                    &[],
                    wire::ImageRect {
                        x: 8.0,
                        y: y0 as f32,
                        width: 32.0,
                        height: 16.0,
                    },
                    crate::native_scene::NO_INDEX,
                )
            })
            .expect("record dirty band");
        assert_eq!(dirty.len(), 1);
        assert!(dirty[0].y0 <= 220 && dirty[0].y1 >= 280);
    }
}
