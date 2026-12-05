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

mod atlas;
mod compiler;
mod draw_bounds;
pub mod layer_effects_gpu;
mod pipelines;
mod range_upload;
mod records;
mod stream;

pub use compiler::NativeExternalImageView;
pub use layer_effects_gpu::{
    LAYER_EFFECT_MAX_KERNEL_SIDE, LAYER_EFFECT_MAX_LIGHTS, LAYER_EFFECT_MAX_PROGRAM_IMAGES,
    LayerColorMatrixParams, LayerCompositeParams, LayerConvolutionParams, LayerEffectTarget,
    LayerFactorMultiplyParams, LayerLightParams, LayerLightingParams, LayerMaterialNoiseParams,
    NativeLayerEffectProgram, NativeLayerEffects,
};
pub use pipelines::{NativeFrameCounters, NativePrewarmStatus, SharedPipelineCache};
pub use stream::{NativeGroupDeltaMetrics, NativeGroupInfo};

use atlas::{GlyphAtlas, ImageTextureCache, PathAtlas, build_texture_bind_group};
use compiler::{CompiledOp, CompilerScratch, EncodedDraw, ScissorRect};
use pipelines::{PipelineKey, needs_advanced_blend};
use range_upload::GrowBuffer;
use records::*;
use stream::{BorrowedStream, GroupTree};

use crate::{
    Error,
    native_scene::{
        NativeGlyphOutlineRegistry,
        execution::validate_engine_flags,
        wire::{self, constants::*},
    },
};
use std::{
    collections::HashMap,
    sync::Arc,
    thread::{self, ThreadId},
    time::Instant,
};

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
        }
    }
}

#[derive(Clone, Copy)]
enum SpanTarget {
    Root,
    LayerSlot(usize),
    GroupPage(usize),
}

struct LayerSlot {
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
        if self.tex_width == w && self.tex_height == h {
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
        self.texture = texture;
        self.view = view;
        self.tex_width = w;
        self.tex_height = h;
        self.scratch_tex = None;
        self.scratch_view = None;
        self.scratch_tex2 = None;
        self.scratch_view2 = None;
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
        if w <= self.tex_width && h <= self.tex_height {
            return false;
        }
        let new_w = self.tex_width.max(w);
        let new_h = self.tex_height.max(h);
        let (texture, view) = create_layer_texture(device, format, new_w, new_h, "ProGPU layer target");
        self.sample_bg = build_texture_bind_group(
            device,
            &pipelines.layouts.texture_binding,
            sampler,
            &view,
            "ProGPU layer sample bg",
        );
        self.texture = texture;
        self.view = view;
        self.tex_width = new_w;
        self.tex_height = new_h;
        self.scratch_tex = None;
        self.scratch_view = None;
        self.scratch_tex2 = None;
        self.scratch_view2 = None;
        true
    }

    fn ensure_effect_scratch(&mut self, device: &wgpu::Device) {
        if self.scratch_tex.is_some() {
            return;
        }
        let make = |label| {
            let t = device.create_texture(&wgpu::TextureDescriptor {
                label: Some(label),
                size: wgpu::Extent3d {
                    width: self.width,
                    height: self.height,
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
}

/// High-performance synchronous pure-Rust ProGPU engine for one `wgpu::TextureFormat`.
pub struct NativeEngine {
    device: wgpu::Device,
    queue: wgpu::Queue,
    format: wgpu::TextureFormat,
    _engine_flags: u64,
    owner_thread: ThreadId,
    pipelines: Arc<SharedPipelineCache>,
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
    root_frame_bg: wgpu::BindGroup,
    brush_buf: GrowBuffer,
    stop_buf: GrowBuffer,
    style_buf: GrowBuffer,
    inline_clip_buf: GrowBuffer,
    solid_box_buf: GrowBuffer,
    stroke_buf: GrowBuffer,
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
    blur_uniform_buf: wgpu::Buffer,
    shadow_uniform_buf: wgpu::Buffer,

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
        let glyph_atlas = GlyphAtlas::new(device, &pipelines, initial_atlas);
        let path_atlas = PathAtlas::new(device, &pipelines, initial_atlas);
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
            usage: wgpu::BufferUsages::INDEX | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        queue.write_buffer(&layer_index_buf, 0, bytemuck::cast_slice(&[0u32, 1, 2, 0, 2, 3]));

        let blur_uniform_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU blur params"),
            size: size_of::<GpuGaussianBlurParams>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let shadow_uniform_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU drop shadow params"),
            size: size_of::<GpuDropShadowParams>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });

        let small = (engine_flags & u64::from(ENGINE_MEMORY_PROFILE_BROWSER)) != 0;
        let v_init = if small { 16 * 1024 } else { 64 * 1024 };
        let i_init = if small { 4 * 1024 } else { 16 * 1024 };

        Ok(Self {
            device: device.clone(),
            queue: queue.clone(),
            format,
            _engine_flags: engine_flags,
            owner_thread: thread::current().id(),
            pipelines,
            glyph_outlines: NativeGlyphOutlineRegistry::new(),
            glyph_atlas,
            path_atlas,
            image_cache,
            _sentinel_texture: sentinel_texture,
            _sentinel_view: sentinel_view,
            sentinel_sampler,
            sentinel_tex_bg,
            root_uniform_buf,
            root_frame_bg,
            brush_buf: GrowBuffer::new("ProGPU brushes", wgpu::BufferUsages::STORAGE, 16 * 1024),
            stop_buf: GrowBuffer::new("ProGPU stops", wgpu::BufferUsages::STORAGE, 4 * 1024),
            style_buf: GrowBuffer::new("ProGPU text styles", wgpu::BufferUsages::STORAGE, 4 * 1024),
            inline_clip_buf: GrowBuffer::new("ProGPU inline clips", wgpu::BufferUsages::STORAGE, 4 * 1024),
            solid_box_buf: GrowBuffer::new("ProGPU solid boxes", wgpu::BufferUsages::VERTEX, v_init),
            stroke_buf: GrowBuffer::new("ProGPU strokes", wgpu::BufferUsages::VERTEX, v_init),
            upright_glyph_buf: GrowBuffer::new("ProGPU upright glyphs", wgpu::BufferUsages::VERTEX, v_init),
            clip_glyph_buf: GrowBuffer::new("ProGPU clip glyphs", wgpu::BufferUsages::VERTEX, v_init),
            vector_vertex_buf: GrowBuffer::new("ProGPU vector verts", wgpu::BufferUsages::VERTEX, v_init),
            vector_index_buf: GrowBuffer::new("ProGPU vector idx", wgpu::BufferUsages::INDEX, i_init),
            path_vertex_buf: GrowBuffer::new("ProGPU path verts", wgpu::BufferUsages::VERTEX, v_init),
            path_index_buf: GrowBuffer::new("ProGPU path idx", wgpu::BufferUsages::INDEX, i_init),
            image_vertex_buf: GrowBuffer::new("ProGPU image verts", wgpu::BufferUsages::VERTEX, i_init),
            image_index_buf: GrowBuffer::new("ProGPU image idx", wgpu::BufferUsages::INDEX, 4 * 1024),
            layer_vertex_buf: GrowBuffer::new("ProGPU layer verts", wgpu::BufferUsages::VERTEX, 4 * 1024),
            layer_uniform_staging_buf: GrowBuffer::new(
                "ProGPU layer uniform staging",
                wgpu::BufferUsages::COPY_SRC,
                4 * 1024,
            ),
            layer_index_buf,
            blur_uniform_buf,
            shadow_uniform_buf,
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

    /// Prewarms the common fast UI pipeline set for this engine's target format.
    pub fn prewarm(&self) -> NativePrewarmStatus {
        self.pipelines.prewarm_common(self.format)
    }

    /// Returns the status of the last pipeline prewarm pass.
    pub fn prewarm_status(&self) -> NativePrewarmStatus {
        self.pipelines.prewarm_status()
    }

    /// Returns telemetry counters for the last published frame.
    pub fn read_frame_counters(&self) -> NativeFrameCounters {
        self.last_published_counters
    }

    /// Returns layer metrics for the last frame.
    pub fn layer_metrics(&self) -> wire::LayerMetrics {
        self.last_layer_metrics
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
        self.root_dest_slot = None;
        self.dest_snapshot_slot = None;
        self.scratch.trim();
        self.root_fast_bg = None;
        self.root_text_clip_bg = None;
        self.root_vector_bg = None;
    }

    /// Renders the currently installed retained scene to `target_view`.
    pub fn render_scene(
        &mut self,
        frame: &NativeEngineFrame,
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
    ) -> Result<(), Error> {
        let Some(bytes) = self.retained_scenes.get(&self.active_scene_id).cloned() else {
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
            // Render the retained group tree fragments in order.
            let scene_id = parsed.header().scene_id;
            let fragments = self.collect_group_fragments(scene_id);
            return self.render_fragments(frame, &fragments, target_view, target_texture);
        }
        self.render_scene_borrowed(frame, stream, target_view, target_texture)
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
        {
            return Err(Error::InvalidInput);
        }
        let parsed = BorrowedStream::parse(stream)?;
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

        self.scratch.compile(
            parsed,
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

        // Flush newly missed glyph & path compute rasters BEFORE the render passes!
        self.glyph_atlas.flush(
            &self.device,
            &self.queue,
            &mut encoder,
            &self.pipelines,
            &mut self.counters,
        );
        self.path_atlas.flush(
            &self.device,
            &self.queue,
            &mut encoder,
            &self.pipelines,
            &mut self.counters,
        );

        // Upload frame uniforms and prepare layer / group-page slots before uploading buffers.
        let root_u = GpuUniforms::ortho(frame.width, frame.height, frame.dpi_scale, [0.0, 0.0], true);
        self.queue
            .write_buffer(&self.root_uniform_buf, 0, bytemuck::bytes_of(&root_u));
        self.counters.buffer_upload_bytes += size_of::<GpuUniforms>() as u64;
        self.counters.buffer_write_count += 1;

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

        // Prepare dedicated layer slots (grow-only high-water-mark unless effect requires exact size).
        if self.scratch.max_layer_slots > 0 {
            while self.layer_slots.len() < self.scratch.max_layer_slots {
                self.layer_slots.push(LayerSlot::new(
                    &self.device,
                    &self.pipelines,
                    &self.sentinel_sampler,
                    self.format,
                    64,
                    64,
                ));
                self.last_layer_metrics.allocation_count += 1;
            }
            // Pass 1: size all slots to final frame dimensions (no mid-frame reallocs!).
            for op in &self.scratch.ops {
                if let CompiledOp::PushLayer {
                    slot,
                    width,
                    height,
                    has_effect,
                    ..
                } = *op
                {
                    let alloc = if has_effect {
                        self.layer_slots[slot].ensure_size(
                            &self.device,
                            &self.pipelines,
                            &self.sentinel_sampler,
                            self.format,
                            width,
                            height,
                        )
                    } else {
                        self.layer_slots[slot].ensure_capacity(
                            &self.device,
                            &self.pipelines,
                            &self.sentinel_sampler,
                            self.format,
                            width,
                            height,
                        )
                    };
                    if alloc {
                        self.last_layer_metrics.allocation_count += 1;
                    }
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

        self.upload_compiled_buffers();
        self.ensure_root_bind_groups();
        for p in 0..page_count {
            self.ensure_group_page_bind_groups(p);
        }
        for s in 0..self.scratch.max_layer_slots {
            self.ensure_layer_bind_groups(s);
        }

        // PR #511: When destination sampling is active on root, render into `root_dest_slot`
        // and seed it from `target_texture` when `preserve_target` is set!
        let dest_sampling = self.scratch.uses_destination_sampling && target_texture.is_some();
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
        if dest_sampling
            && let (Some(slot), Some(dst_tex)) = (&self.root_dest_slot, target_texture)
        {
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
        }

        // Fuse pending present copy onto the same encoder (eliminates a second queue.submit!).
        if let Some((src_tex, dst_tex)) = self.pending_present_copy.take() {
            let ext = src_tex.size();
            let dst_ext = dst_tex.size();
            let cw = ext.width.min(dst_ext.width);
            let ch = ext.height.min(dst_ext.height);
            if cw > 0 && ch > 0 {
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
            }
        }

        self.queue.submit([encoder.finish()]);
        self.counters.submit_count += 1;
        self.counters.encode_nanoseconds = frame_start.elapsed().as_nanos() as u64;

        let (pages, evictions, growths) = self.glyph_atlas.stats();
        self.counters.glyph_atlas_pages = pages;
        self.counters.glyph_atlas_evictions = evictions;
        self.counters.glyph_atlas_growths = growths;
        self.last_published_counters = self.counters;
        self.image_cache.evict_stale(next_frame_index);
        Ok(())
    }

    fn collect_group_fragments(&self, scene_id: u64) -> Vec<Vec<u8>> {
        let mut out = Vec::new();
        let Some(tree) = self.group_trees.get(&scene_id) else {
            return out;
        };
        let mut stack: Vec<u64> = tree.root_children.iter().rev().copied().collect();
        while let Some(id) = stack.pop() {
            if let Some(node) = tree.nodes.get(&id) {
                if !node.content.is_empty() {
                    out.push(node.content.clone());
                }
                for &child in node.children.iter().rev() {
                    stack.push(child);
                }
            }
        }
        out
    }

    fn render_fragments(
        &mut self,
        frame: &NativeEngineFrame,
        fragments: &[Vec<u8>],
        target_view: &wgpu::TextureView,
        target_texture: Option<&wgpu::Texture>,
    ) -> Result<(), Error> {
        let pending_copy = self.pending_present_copy.take();
        if fragments.is_empty() {
            let mut encoder = self
                .device
                .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                    label: Some("ProGPU empty group clear"),
                });
            if !frame.preserve_target {
                let _pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("ProGPU empty clear"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: target_view,
                        depth_slice: None,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Clear(wgpu::Color {
                                r: f64::from(frame.clear_color[0]),
                                g: f64::from(frame.clear_color[1]),
                                b: f64::from(frame.clear_color[2]),
                                a: f64::from(frame.clear_color[3]),
                            }),
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    ..Default::default()
                });
            }
            if let Some((src, dst)) = pending_copy {
                let cw = src.size().width.min(dst.size().width);
                let ch = src.size().height.min(dst.size().height);
                encoder.copy_texture_to_texture(
                    src.as_image_copy(),
                    dst.as_image_copy(),
                    wgpu::Extent3d {
                        width: cw,
                        height: ch,
                        depth_or_array_layers: 1,
                    },
                );
            }
            self.queue.submit([encoder.finish()]);
            return Ok(());
        }
        for (i, frag) in fragments.iter().enumerate() {
            let mut sub = *frame;
            if i > 0 {
                sub.preserve_target = true;
            }
            if i + 1 == fragments.len() {
                self.pending_present_copy = pending_copy.clone();
            }
            self.render_scene_borrowed(&sub, frag, target_view, target_texture)?;
        }
        Ok(())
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
            || !self.scratch.batched_upright_glyphs.is_empty()
            || !self.scratch.batched_clip_glyphs.is_empty()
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
                self.root_fast_bg = Some(self.device.create_bind_group(
                    &wgpu::BindGroupDescriptor {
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
                    },
                ));
                self.root_fast_clip_gen = cg;
            }
            if let Some(style_buf) = self.style_buf.buffer() {
                let sg = self.style_buf.generation();
                if self.root_text_clip_bg.is_none()
                    || self.root_text_style_gen != sg
                    || self.root_text_clip_gen != cg
                {
                    self.root_text_clip_bg = Some(self.device.create_bind_group(
                        &wgpu::BindGroupDescriptor {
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
                        },
                    ));
                    self.root_text_style_gen = sg;
                    self.root_text_clip_gen = cg;
                }
            }
        }
        if let (Some(brush_buf), Some(stop_buf)) =
            (self.brush_buf.buffer(), self.stop_buf.buffer())
        {
            let bg_gen = self.brush_buf.generation();
            let sg_gen = self.stop_buf.generation();
            if self.root_vector_bg.is_none()
                || self.root_vector_brush_gen != bg_gen
                || self.root_vector_stop_gen != sg_gen
            {
                self.root_vector_bg = Some(self.device.create_bind_group(
                    &wgpu::BindGroupDescriptor {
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
                    },
                ));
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
                ..Default::default()
            });
            self.counters.render_pass_count += 1;
            return;
        }

        for op_idx in 0..op_count {
            match self.scratch.ops[op_idx] {
                CompiledOp::ClearTarget { color } => {
                    let target_slot = active_layers.last().copied();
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
                        ..Default::default()
                    });
                    self.counters.render_pass_count += 1;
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
                    origin_x,
                    origin_y,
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
                        let parent_tex = match active_layers.last().copied() {
                            Some(ps) => Some(&self.layer_slots[ps].texture),
                            None => self.root_dest_slot.as_ref().map(|r| &r.texture),
                        };
                        if let Some(src_tex) = parent_tex {
                            let sx = (origin_x as u32).min(src_tex.size().width.saturating_sub(1));
                            let sy = (origin_y as u32).min(src_tex.size().height.saturating_sub(1));
                            let cw = width.min(src_tex.size().width.saturating_sub(sx));
                            let ch = height.min(src_tex.size().height.saturating_sub(sy));
                            if cw > 0 && ch > 0 {
                                encoder.copy_texture_to_texture(
                                    wgpu::TexelCopyTextureInfo {
                                        texture: src_tex,
                                        mip_level: 0,
                                        origin: wgpu::Origin3d { x: sx, y: sy, z: 0 },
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
                        layer_cleared[slot] = true;
                    } else {
                        layer_cleared[slot] = false;
                        if ignore_alpha {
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
                                ..Default::default()
                            });
                            self.counters.render_pass_count += 1;
                            layer_cleared[slot] = true;
                        }
                    }
                    active_layers.push(slot);
                }
                CompiledOp::PopLayer {
                    slot,
                    origin_x,
                    origin_y,
                    width: layer_w,
                    height: layer_h,
                    blend_mode,
                    first_vertex,
                    vertex_count,
                    custom_triangles,
                    scissor,
                    blur_sigma,
                    drop_shadow,
                } => {
                    active_layers.pop();
                    // Apply optional compute group effects (Gaussian blur / drop shadow) on slot.
                    if let Some((sx, sy)) = blur_sigma {
                        self.apply_layer_blur(slot, sx.max(sy), encoder);
                    }
                    if let Some((sigma, ox, oy, color)) = drop_shadow {
                        self.apply_layer_drop_shadow(slot, sigma, ox, oy, color, encoder);
                    }

                    let parent_slot = active_layers.last().copied();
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
                            Some(ps) => (self.layer_slots[ps].width, self.layer_slots[ps].height, true),
                            None => (frame.width, frame.height, dest_sampling),
                        };
                        if can_snapshot && parent_w > 0 && parent_h > 0 {
                            let snap = self.dest_snapshot_slot.get_or_insert_with(|| {
                                LayerSlot::new(
                                    &self.device,
                                    &self.pipelines,
                                    &self.sentinel_sampler,
                                    self.format,
                                    parent_w,
                                    parent_h,
                                )
                            });
                            snap.ensure_size(
                                &self.device,
                                &self.pipelines,
                                &self.sentinel_sampler,
                                self.format,
                                parent_w,
                                parent_h,
                            );
                            // Ensure parent is initialized if not yet cleared before copying snapshot.
                            if matches!(load, wgpu::LoadOp::Clear(_)) {
                                let pview = match parent_slot {
                                    Some(ps) => &self.layer_slots[ps].view,
                                    None => &self.root_dest_slot.as_ref().expect("root_dest_slot").view,
                                };
                                let _clr = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                                    label: Some("ProGPU advanced-blend pre-clear"),
                                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                                        view: pview,
                                        depth_slice: None,
                                        resolve_target: None,
                                        ops: wgpu::Operations {
                                            load,
                                            store: wgpu::StoreOp::Store,
                                        },
                                    })],
                                    ..Default::default()
                                });
                                self.counters.render_pass_count += 1;
                            }
                            let parent_tex = match parent_slot {
                                Some(ps) => &self.layer_slots[ps].texture,
                                None => &self.root_dest_slot.as_ref().expect("root_dest_slot").texture,
                            };
                            let snap = self.dest_snapshot_slot.as_ref().expect("dest_snapshot_slot");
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
                                source_origin: [origin_x, origin_y],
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
                                PipelineKey::AdvancedBlend(self.format),
                                &mut self.counters,
                            );
                            let pview = match parent_slot {
                                Some(ps) => &self.layer_slots[ps].view,
                                None => &self.root_dest_slot.as_ref().expect("root_dest_slot").view,
                            };
                            let sx = scissor.x.min(parent_w);
                            let sy = scissor.y.min(parent_h);
                            let sw = scissor.width.min(parent_w.saturating_sub(sx));
                            let sh = scissor.height.min(parent_h.saturating_sub(sy));
                            if sw > 0 && sh > 0 {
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
                                        ..Default::default()
                                    });
                                self.counters.render_pass_count += 1;
                                pass.set_scissor_rect(sx, sy, sw, sh);
                                pass.set_pipeline(&pipe);
                                pass.set_bind_group(0, &bg, &[]);
                                pass.draw(0..3, 0..1);
                                self.counters.draw_call_count += 1;
                            }
                            continue;
                        }
                    }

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

                    let pipe = if needs_advanced_blend(blend_mode) {
                        self.pipelines
                            .get_render(PipelineKey::TexturePremulUnmasked(self.format), &mut self.counters)
                    } else if custom_triangles {
                        self.pipelines.get_render(
                            PipelineKey::TexturePerspectiveUnmasked(self.format),
                            &mut self.counters,
                        )
                    } else {
                        self.pipelines.get_render(
                            PipelineKey::GroupBlend {
                                format: self.format,
                                blend_mode,
                                masked: false,
                            },
                            &mut self.counters,
                        )
                    };
                    let Some(lvb) = self.layer_vertex_buf.buffer() else {
                        continue;
                    };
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
                        ..Default::default()
                    });
                    self.counters.render_pass_count += 1;
                    let sx = scissor.x.min(parent_w);
                    let sy = scissor.y.min(parent_h);
                    let sw = scissor.width.min(parent_w.saturating_sub(sx));
                    let sh = scissor.height.min(parent_h.saturating_sub(sy));
                    if sw == 0 || sh == 0 {
                        continue;
                    }
                    pass.set_scissor_rect(sx, sy, sw, sh);
                    pass.set_pipeline(&pipe);
                    pass.set_bind_group(0, parent_frame_bg, &[]);
                    pass.set_bind_group(1, &self.layer_slots[slot].sample_bg, &[]);
                    let v_off = u64::from(first_vertex) * (size_of::<crate::geometry::VectorVertex>() as u64);
                    let v_bytes = u64::from(vertex_count) * (size_of::<crate::geometry::VectorVertex>() as u64);
                    pass.set_vertex_buffer(0, lvb.slice(v_off..v_off + v_bytes));
                    if custom_triangles {
                        pass.draw(0..vertex_count, 0..1);
                    } else {
                        pass.set_index_buffer(self.layer_index_buf.slice(..), wgpu::IndexFormat::Uint32);
                        pass.draw_indexed(0..6, 0, 0..1);
                    }
                    self.counters.draw_call_count += 1;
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
        // Pre-fetch needed pipelines before borrowing render pass so we avoid
        // redundant pipeline lookups inside the inner draw loop!
        let p_solid_opaque = self.pipelines.get_render(
            PipelineKey::SolidBoxOpaque(self.format),
            &mut self.counters,
        );
        let p_solid_alpha = self.pipelines.get_render(
            PipelineKey::SolidBoxAlpha(self.format),
            &mut self.counters,
        );
        let p_stroke = if !self.scratch.batched_strokes.is_empty() {
            Some(
                self.pipelines
                    .get_render(PipelineKey::Stroke(self.format), &mut self.counters),
            )
        } else {
            None
        };
        let p_upright = if !self.scratch.batched_upright_glyphs.is_empty() {
            Some(
                self.pipelines
                    .get_render(PipelineKey::TextUpright(self.format), &mut self.counters),
            )
        } else {
            None
        };
        let p_clip_glyph = if !self.scratch.batched_clip_glyphs.is_empty() {
            Some(
                self.pipelines
                    .get_render(PipelineKey::TextClip(self.format), &mut self.counters),
            )
        } else {
            None
        };
        let p_vector = if !self.scratch.batched_vector_indices.is_empty()
            || !self.scratch.batched_path_indices.is_empty()
        {
            Some(
                self.pipelines
                    .get_render(PipelineKey::VectorUnmasked(self.format), &mut self.counters),
            )
        } else {
            None
        };
        let p_image_ret = if !self.scratch.batched_image_indices.is_empty() {
            Some(self.pipelines.get_render(
                PipelineKey::TextureRetainedUnmasked(self.format),
                &mut self.counters,
            ))
        } else {
            None
        };
        let p_image_premul = if !self.scratch.batched_image_indices.is_empty() {
            Some(self.pipelines.get_render(
                PipelineKey::TexturePremulUnmasked(self.format),
                &mut self.counters,
            ))
        } else {
            None
        };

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
                self.layer_slots[s].width,
                self.layer_slots[s].height,
                self.layer_slots[s].fast_bg.as_ref(),
                self.layer_slots[s].text_clip_bg.as_ref(),
                self.layer_slots[s].vector_bg.as_ref(),
                &self.layer_slots[s].frame_only_bg,
            ),
            SpanTarget::GroupPage(p) => (
                &self.group_page_slots[p].view,
                self.group_page_slots[p].width,
                self.group_page_slots[p].height,
                self.group_page_slots[p].fast_bg.as_ref(),
                self.group_page_slots[p].text_clip_bg.as_ref(),
                self.group_page_slots[p].vector_bg.as_ref(),
                &self.group_page_slots[p].frame_only_bg,
            ),
        };

        let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
            label: Some(match target {
                SpanTarget::GroupPage(_) => "ProGPU group page pre-pass",
                SpanTarget::LayerSlot(_) => "ProGPU layer span pass",
                SpanTarget::Root => "ProGPU root span pass",
            }),
            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                view,
                depth_slice: None,
                resolve_target: None,
                ops: wgpu::Operations {
                    load,
                    store: wgpu::StoreOp::Store,
                },
            })],
            ..Default::default()
        });
        self.counters.render_pass_count += 1;

        let mut last_scissor: Option<ScissorRect> = None;
        let mut last_family: u8 = u8::MAX;

        for draw in &self.scratch.encoded_draws[draws_start..draws_end] {
            let scissor = match draw {
                EncodedDraw::SolidBox { scissor, .. }
                | EncodedDraw::Stroke { scissor, .. }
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

            match draw {
                EncodedDraw::SolidBox {
                    first,
                    count,
                    opaque,
                    ..
                } => {
                    let fam = if *opaque { 0 } else { 1 };
                    if let (Some(bg), Some(vb)) = (fast_bg, self.solid_box_buf.buffer()) {
                        if last_family != fam {
                            pass.set_pipeline(if *opaque {
                                &p_solid_opaque
                            } else {
                                &p_solid_alpha
                            });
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
                EncodedDraw::UprightGlyph { first, count, .. } => {
                    if let (Some(pipe), Some(bg), Some(vb)) =
                        (&p_upright, text_bg, self.upright_glyph_buf.buffer())
                    {
                        if last_family != 3 {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            pass.set_bind_group(1, self.glyph_atlas.bind_group(), &[]);
                            pass.set_vertex_buffer(0, vb.slice(..));
                            last_family = 3;
                        }
                        pass.draw(0..6, *first..(*first + *count));
                        self.counters.draw_call_count += 1;
                    }
                }
                EncodedDraw::ClipGlyph { first, count, .. } => {
                    if let (Some(pipe), Some(bg), Some(vb)) =
                        (&p_clip_glyph, text_bg, self.clip_glyph_buf.buffer())
                    {
                        if last_family != 4 {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            pass.set_bind_group(1, self.glyph_atlas.bind_group(), &[]);
                            pass.set_vertex_buffer(0, vb.slice(..));
                            last_family = 4;
                        }
                        pass.draw(0..6, *first..(*first + *count));
                        self.counters.draw_call_count += 1;
                    }
                }
                EncodedDraw::AnalyticGeneral {
                    first_index,
                    index_count,
                    ..
                } => {
                    if let (Some(pipe), Some(bg), Some(vb), Some(ib)) = (
                        &p_vector,
                        vec_bg,
                        self.vector_vertex_buf.buffer(),
                        self.vector_index_buf.buffer(),
                    ) {
                        if last_family != 5 {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            pass.set_bind_group(1, &self.sentinel_tex_bg, &[]);
                            pass.set_vertex_buffer(0, vb.slice(..));
                            pass.set_index_buffer(ib.slice(..), wgpu::IndexFormat::Uint32);
                            last_family = 5;
                        }
                        pass.draw_indexed(*first_index..(*first_index + *index_count), 0, 0..1);
                        self.counters.draw_call_count += 1;
                    }
                }
                EncodedDraw::Path {
                    first_index,
                    index_count,
                    ..
                } => {
                    if let (Some(pipe), Some(bg), Some(vb), Some(ib)) = (
                        &p_vector,
                        vec_bg,
                        self.path_vertex_buf.buffer(),
                        self.path_index_buf.buffer(),
                    ) {
                        if last_family != 6 {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, bg, &[]);
                            pass.set_bind_group(1, self.path_atlas.bind_group(), &[]);
                            pass.set_vertex_buffer(0, vb.slice(..));
                            pass.set_index_buffer(ib.slice(..), wgpu::IndexFormat::Uint32);
                            last_family = 6;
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
                    ..
                } => {
                    let pipe = if *premultiplied {
                        p_image_premul.as_ref()
                    } else {
                        p_image_ret.as_ref()
                    };
                    if let (Some(pipe), Some(vb), Some(ib)) =
                        (pipe, self.image_vertex_buf.buffer(), self.image_index_buf.buffer())
                    {
                        pass.set_pipeline(pipe);
                        pass.set_bind_group(0, frame_bg, &[]);
                        pass.set_bind_group(1, bind_group, &[]);
                        pass.set_vertex_buffer(0, vb.slice(..));
                        pass.set_index_buffer(ib.slice(..), wgpu::IndexFormat::Uint32);
                        pass.draw_indexed(*first_index..(*first_index + *index_count), 0, 0..1);
                        self.counters.draw_call_count += 1;
                        last_family = 7;
                    }
                }
                EncodedDraw::GroupPageComposite {
                    page,
                    first_index,
                    index_count,
                    ..
                } => {
                    let fam = 8 + *page;
                    if let (Some(pipe), Some(vb), Some(ib)) = (
                        p_image_premul.as_ref(),
                        self.image_vertex_buf.buffer(),
                        self.image_index_buf.buffer(),
                    ) {
                        if last_family != fam {
                            pass.set_pipeline(pipe);
                            pass.set_bind_group(0, frame_bg, &[]);
                            pass.set_bind_group(
                                1,
                                &self.group_page_slots[*page as usize].sample_bg,
                                &[],
                            );
                            pass.set_vertex_buffer(0, vb.slice(..));
                            pass.set_index_buffer(ib.slice(..), wgpu::IndexFormat::Uint32);
                            last_family = fam;
                        }
                        pass.draw_indexed(*first_index..(*first_index + *index_count), 0, 0..1);
                        self.counters.draw_call_count += 1;
                        self.last_layer_metrics.composite_pass_count += 1;
                    }
                }
            }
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
                    slot.text_clip_bg = Some(device.create_bind_group(
                        &wgpu::BindGroupDescriptor {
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
                        },
                    ));
                    slot.text_style_gen = sg;
                    slot.text_clip_gen = cg;
                }
            }
        }
        if let (Some(brush_b), Some(stop_b)) = (brush_buf.buffer(), stop_buf.buffer()) {
            let bg = brush_buf.generation();
            let sg = stop_buf.generation();
            if slot.vector_bg.is_none()
                || slot.vector_brush_gen != bg
                || slot.vector_stop_gen != sg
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

    fn apply_layer_blur(&mut self, slot_idx: usize, sigma: f32, encoder: &mut wgpu::CommandEncoder) {
        if !sigma.is_finite() || sigma <= 0.0 || self.format != wgpu::TextureFormat::Rgba8Unorm {
            return;
        }
        self.layer_slots[slot_idx].ensure_effect_scratch(&self.device);
        let w = self.layer_slots[slot_idx].width;
        let h = self.layer_slots[slot_idx].height;
        let radius = ((sigma * 3.0).ceil() as u32).clamp(1, 64);
        let params = GpuGaussianBlurParams {
            sigma,
            radius,
            kernel_type: 0,
            padding1: 0,
        };
        self.queue
            .write_buffer(&self.blur_uniform_buf, 0, bytemuck::bytes_of(&params));
        let h_pipe = self
            .pipelines
            .get_compute(PipelineKey::BlurHorizontal, &mut self.counters);
        let v_pipe = self
            .pipelines
            .get_compute(PipelineKey::BlurVertical, &mut self.counters);
        let slot = &self.layer_slots[slot_idx];
        let (Some(v1), Some(v2), Some(t2)) = (&slot.scratch_view, &slot.scratch_view2, &slot.scratch_tex2)
        else {
            return;
        };
        let bg_h = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU blur h"),
            layout: &self.pipelines.layouts.blur_compute,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(&slot.view),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::TextureView(v1),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: self.blur_uniform_buf.as_entire_binding(),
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
                    resource: self.blur_uniform_buf.as_entire_binding(),
                },
            ],
        });
        {
            let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("ProGPU blur compute"),
                timestamp_writes: None,
            });
            cpass.set_pipeline(&h_pipe);
            cpass.set_bind_group(0, &bg_h, &[]);
            cpass.dispatch_workgroups(w.div_ceil(16), h.div_ceil(16), 1);
            cpass.set_pipeline(&v_pipe);
            cpass.set_bind_group(0, &bg_v, &[]);
            cpass.dispatch_workgroups(w.div_ceil(16), h.div_ceil(16), 1);
            self.counters.compute_pass_count += 1;
            self.counters.dispatch_count += 2;
        }
        encoder.copy_texture_to_texture(
            t2.as_image_copy(),
            slot.texture.as_image_copy(),
            wgpu::Extent3d {
                width: w,
                height: h,
                depth_or_array_layers: 1,
            },
        );
    }

    fn apply_layer_drop_shadow(
        &mut self,
        slot_idx: usize,
        sigma: f32,
        offset_x: f32,
        offset_y: f32,
        color: [f32; 4],
        encoder: &mut wgpu::CommandEncoder,
    ) {
        if self.format != wgpu::TextureFormat::Rgba8Unorm {
            return;
        }
        self.layer_slots[slot_idx].ensure_effect_scratch(&self.device);
        let w = self.layer_slots[slot_idx].width;
        let h = self.layer_slots[slot_idx].height;
        // First blur alpha into scratch_view2 if sigma > 0, else copy source.
        if sigma > 0.0 {
            let radius = ((sigma * 3.0).ceil() as u32).clamp(1, 64);
            let params = GpuGaussianBlurParams {
                sigma,
                radius,
                kernel_type: 0,
                padding1: 0,
            };
            self.queue
                .write_buffer(&self.blur_uniform_buf, 0, bytemuck::bytes_of(&params));
            let h_pipe = self
                .pipelines
                .get_compute(PipelineKey::BlurHorizontal, &mut self.counters);
            let v_pipe = self
                .pipelines
                .get_compute(PipelineKey::BlurVertical, &mut self.counters);
            let slot = &self.layer_slots[slot_idx];
            let (Some(v1), Some(v2)) = (&slot.scratch_view, &slot.scratch_view2) else {
                return;
            };
            let bg_h = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU shadow blur h"),
                layout: &self.pipelines.layouts.blur_compute,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::TextureView(&slot.view),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(v1),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: self.blur_uniform_buf.as_entire_binding(),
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
                        resource: self.blur_uniform_buf.as_entire_binding(),
                    },
                ],
            });
            let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("ProGPU shadow blur"),
                timestamp_writes: None,
            });
            cpass.set_pipeline(&h_pipe);
            cpass.set_bind_group(0, &bg_h, &[]);
            cpass.dispatch_workgroups(w.div_ceil(16), h.div_ceil(16), 1);
            cpass.set_pipeline(&v_pipe);
            cpass.set_bind_group(0, &bg_v, &[]);
            cpass.dispatch_workgroups(w.div_ceil(16), h.div_ceil(16), 1);
            self.counters.compute_pass_count += 1;
            self.counters.dispatch_count += 2;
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
        self.queue
            .write_buffer(&self.shadow_uniform_buf, 0, bytemuck::bytes_of(&s_params));
        let ds_pipe = self
            .pipelines
            .get_compute(PipelineKey::DropShadowCompose, &mut self.counters);
        let slot = &self.layer_slots[slot_idx];
        let (Some(v1), Some(v2), Some(t1)) = (&slot.scratch_view, &slot.scratch_view2, &slot.scratch_tex)
        else {
            return;
        };
        let bg_ds = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU drop shadow compose"),
            layout: &self.pipelines.layouts.drop_shadow_compute,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(&slot.view),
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
                    resource: self.shadow_uniform_buf.as_entire_binding(),
                },
            ],
        });
        {
            let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("ProGPU drop shadow compose"),
                timestamp_writes: None,
            });
            cpass.set_pipeline(&ds_pipe);
            cpass.set_bind_group(0, &bg_ds, &[]);
            cpass.dispatch_workgroups(w.div_ceil(16), h.div_ceil(16), 1);
            self.counters.compute_pass_count += 1;
            self.counters.dispatch_count += 1;
        }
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
    });
    let view = tex.create_view(&Default::default());
    (tex, view)
}
