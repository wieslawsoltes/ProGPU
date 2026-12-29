//! Shared device-level shader module and pipeline cache with lazy split WGSL modules,
//! pipeline record persistence, background prewarming, and frame counters.

use super::records::*;
use crate::{geometry::VectorVertex, native_scene::wire::constants::*, shaders};
use std::{
    collections::{HashMap, HashSet},
    num::NonZeroU64,
    sync::{
        Arc, Condvar, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    time::Instant,
};

/// Optional host-supplied shader module factory (e.g., AOT or disk-cached passthrough modules).
/// Returning `None` falls back to standard WGSL compilation on `device`.
pub type ShaderModuleFactory =
    Arc<dyn Fn(&wgpu::Device, &str, &str) -> Option<wgpu::ShaderModule> + Send + Sync>;

/// Shader execution stage requested from a [`StageShaderModuleFactory`].
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum ShaderStageKind {
    /// Vertex stage (`vs_*`).
    Vertex,
    /// Fragment stage (`fs_*`).
    Fragment,
    /// Compute stage (`cs_*` / `main`).
    Compute,
}

/// Identifies which fixed `ProGPU.Rust` [`wgpu::PipelineLayout`] a shader stage is compiled for.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum EnginePipelineLayoutKind {
    /// Fast instanced UI layout (`[fast_uniform]`).
    Fast,
    /// Inline-clipped text layout (`[text_clip_uniform, text_atlas]`).
    TextClip,
    /// Lean solid rect layout (`[frame_only]`).
    VectorSolidRect,
    /// Lean solid/gradient box family layout (`[vector_uniform]`).
    VectorSolidBoxFamily,
    /// General unmasked vector layout (`[vector_uniform, texture_binding]`).
    VectorUnmasked,
    /// Masked vector layout (`[vector_uniform, texture_binding, mask_binding]`).
    VectorMasked,
    /// Chained-mask vector layout (`[vector_uniform, texture_binding, mask_chain_binding]`).
    VectorChain,
    /// Unmasked legacy text layout (`[text_uniform, text_atlas]`).
    TextUnmasked,
    /// Masked legacy text layout (`[text_uniform, text_atlas, mask_binding]`).
    TextMasked,
    /// Chained-mask legacy text layout (`[text_uniform, text_atlas, mask_chain_binding]`).
    TextChain,
    /// Unmasked image layout (`[frame_only, texture_binding]`).
    TextureUnmasked,
    /// Inline-clipped retained image layout (`[fast_uniform, texture_binding]`).
    TextureClip,
    /// Masked image layout (`[frame_only, texture_binding, mask_binding]`).
    TextureMasked,
    /// Chained-mask image layout (`[frame_only, texture_binding, mask_chain_binding]`).
    TextureChain,
    /// Target clear layout (`[target_clear]`).
    TargetClear,
    /// Group blend layout (`[group_blend]`).
    GroupBlend,
    /// Advanced destination-aware blend layout (`[advanced_blend]`).
    AdvancedBlend,
    /// Path scatter layout (`[path_scatter]`).
    PathScatter,
    /// Tiled path raster compute layout (`[path_compute]`).
    PathCompute,
    /// Grayscale glyph raster compute layout (`[glyph_compute]`).
    GlyphCompute,
    /// Binary glyph scan compute layout (`[binary_glyph_compute]`).
    BinaryGlyphCompute,
    /// Gaussian blur compute layout (`[blur_compute]`).
    BlurCompute,
    /// Drop shadow compose compute layout (`[drop_shadow_compute]`).
    DropShadowCompute,
}

impl EnginePipelineLayoutKind {
    /// Returns the exact per-group [`wgpu::BindGroupLayoutEntry`] lists matching `EngineLayouts`.
    ///
    /// Downstream DX12 DXBC passthrough compilers use this to construct the exact deterministic
    /// `naga::back::hlsl::Options` register binding map matching `wgpu-hal` DX12 root signatures.
    #[must_use]
    pub fn bind_group_entries(self) -> Vec<Vec<wgpu::BindGroupLayoutEntry>> {
        let uniform_entry = |binding, vis, min_size: u64| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Uniform,
                has_dynamic_offset: false,
                min_binding_size: NonZeroU64::new(min_size),
            },
            count: None,
        };
        let uniform_entry_dynamic = |binding, vis, min_size: u64| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Uniform,
                has_dynamic_offset: true,
                min_binding_size: NonZeroU64::new(min_size),
            },
            count: None,
        };
        let storage_ro = |binding, vis, min_size: u64| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Storage { read_only: true },
                has_dynamic_offset: false,
                min_binding_size: NonZeroU64::new(min_size),
            },
            count: None,
        };
        let storage_rw = |binding, vis, min_size: u64| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Storage { read_only: false },
                has_dynamic_offset: false,
                min_binding_size: NonZeroU64::new(min_size),
            },
            count: None,
        };
        let sampler_entry = |binding, vis| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
            count: None,
        };
        let tex_entry = |binding, vis, filterable| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Texture {
                sample_type: wgpu::TextureSampleType::Float { filterable },
                view_dimension: wgpu::TextureViewDimension::D2,
                multisampled: false,
            },
            count: None,
        };
        let vf = wgpu::ShaderStages::VERTEX_FRAGMENT;
        let f = wgpu::ShaderStages::FRAGMENT;
        let v = wgpu::ShaderStages::VERTEX;
        let c = wgpu::ShaderStages::COMPUTE;

        let fast_uniform = || {
            vec![
                uniform_entry(0, vf, size_of::<GpuUniforms>() as u64),
                storage_ro(1, f, size_of::<GpuMaskSamplingUniforms>() as u64),
            ]
        };
        let text_clip_uniform = || {
            vec![
                uniform_entry(0, vf, size_of::<GpuUniforms>() as u64),
                storage_ro(1, v, size_of::<GpuTextStyle>() as u64),
                storage_ro(2, f, size_of::<GpuMaskSamplingUniforms>() as u64),
            ]
        };
        let text_atlas = || {
            vec![
                sampler_entry(0, f),
                tex_entry(1, f, true),
                tex_entry(2, f, true),
            ]
        };
        let frame_only = || vec![uniform_entry(0, vf, size_of::<GpuUniforms>() as u64)];
        let vector_uniform = || {
            vec![
                uniform_entry(0, vf, size_of::<GpuUniforms>() as u64),
                storage_ro(1, vf, 256),
                storage_ro(2, f, 32),
            ]
        };
        let texture_binding = || vec![sampler_entry(0, f), tex_entry(1, f, true)];
        let mask_binding = || {
            vec![
                sampler_entry(0, f),
                tex_entry(1, f, true),
                uniform_entry_dynamic(2, f, size_of::<GpuMaskSamplingUniforms>() as u64),
            ]
        };
        let mask_chain_binding = || {
            vec![
                sampler_entry(0, f),
                tex_entry(1, f, true),
                uniform_entry_dynamic(2, f, size_of::<GpuMaskSamplingUniforms>() as u64),
                uniform_entry_dynamic(3, f, size_of::<GpuMaskChainUniforms>() as u64),
            ]
        };
        let text_uniform = || {
            vec![
                uniform_entry(0, vf, size_of::<GpuUniforms>() as u64),
                storage_ro(1, v, size_of::<GpuTextStyle>() as u64),
            ]
        };

        match self {
            Self::Fast => vec![fast_uniform()],
            Self::TextClip => vec![text_clip_uniform(), text_atlas()],
            Self::VectorSolidRect => vec![frame_only()],
            Self::VectorSolidBoxFamily => vec![vector_uniform()],
            Self::VectorUnmasked => vec![vector_uniform(), texture_binding()],
            Self::VectorMasked => vec![vector_uniform(), texture_binding(), mask_binding()],
            Self::VectorChain => vec![vector_uniform(), texture_binding(), mask_chain_binding()],
            Self::TextUnmasked => vec![text_uniform(), text_atlas()],
            Self::TextMasked => vec![text_uniform(), text_atlas(), mask_binding()],
            Self::TextChain => vec![text_uniform(), text_atlas(), mask_chain_binding()],
            Self::TextureUnmasked => vec![frame_only(), texture_binding()],
            Self::TextureClip => vec![fast_uniform(), texture_binding()],
            Self::TextureMasked => vec![frame_only(), texture_binding(), mask_binding()],
            Self::TextureChain => vec![frame_only(), texture_binding(), mask_chain_binding()],
            Self::TargetClear => vec![vec![uniform_entry(0, f, 16)]],
            Self::GroupBlend => vec![vec![
                tex_entry(0, f, false),
                uniform_entry(1, f, size_of::<GpuGroupBlendUniforms>() as u64),
            ]],
            Self::AdvancedBlend => vec![vec![
                tex_entry(0, f, false),
                tex_entry(1, f, false),
                tex_entry(2, f, false),
                uniform_entry(3, f, size_of::<GpuAdvancedBlendUniforms>() as u64),
            ]],
            Self::PathScatter => vec![vec![
                storage_ro(0, f, 4),
                storage_ro(1, vf, size_of::<GpuScatterRaster>() as u64),
            ]],
            Self::PathCompute => vec![vec![
                storage_ro(0, c, size_of::<GpuPathUniforms>() as u64),
                storage_ro(1, c, size_of::<GpuPathRecord>() as u64),
                storage_ro(2, c, size_of::<GpuSegment>() as u64),
                storage_rw(3, c, 4),
                storage_ro(4, c, 40),
            ]],
            Self::GlyphCompute => vec![vec![
                uniform_entry_dynamic(0, c, size_of::<GpuGlyphUniforms>() as u64),
                storage_ro(1, c, size_of::<GpuGlyphRecord>() as u64),
                storage_ro(2, c, size_of::<GpuSegment>() as u64),
                storage_rw(3, c, 4),
            ]],
            Self::BinaryGlyphCompute => vec![vec![
                uniform_entry_dynamic(0, c, size_of::<GpuGlyphUniforms>() as u64),
                storage_ro(1, c, size_of::<GpuGlyphRecord>() as u64),
                storage_ro(2, c, size_of::<GpuSegment>() as u64),
                storage_rw(3, c, 4),
                storage_rw(4, c, 4),
            ]],
            Self::BlurCompute => vec![vec![
                tex_entry(0, c, false),
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: c,
                    ty: wgpu::BindingType::StorageTexture {
                        access: wgpu::StorageTextureAccess::WriteOnly,
                        format: wgpu::TextureFormat::Rgba8Unorm,
                        view_dimension: wgpu::TextureViewDimension::D2,
                    },
                    count: None,
                },
                uniform_entry(2, c, size_of::<GpuGaussianBlurParams>() as u64),
            ]],
            Self::DropShadowCompute => vec![vec![
                tex_entry(0, c, false),
                tex_entry(1, c, false),
                wgpu::BindGroupLayoutEntry {
                    binding: 2,
                    visibility: c,
                    ty: wgpu::BindingType::StorageTexture {
                        access: wgpu::StorageTextureAccess::WriteOnly,
                        format: wgpu::TextureFormat::Rgba8Unorm,
                        view_dimension: wgpu::TextureViewDimension::D2,
                    },
                    count: None,
                },
                uniform_entry(3, c, size_of::<GpuDropShadowParams>() as u64),
            ]],
        }
    }

    /// Stable numeric identifier for cache keys and AOT shader tables.
    #[must_use]
    pub const fn id(self) -> u16 {
        match self {
            Self::Fast => 1,
            Self::TextClip => 2,
            Self::VectorSolidRect => 3,
            Self::VectorSolidBoxFamily => 4,
            Self::VectorUnmasked => 5,
            Self::VectorMasked => 6,
            Self::VectorChain => 7,
            Self::TextUnmasked => 8,
            Self::TextMasked => 9,
            Self::TextChain => 10,
            Self::TextureUnmasked => 11,
            Self::TextureClip => 12,
            Self::TextureMasked => 13,
            Self::TextureChain => 14,
            Self::TargetClear => 15,
            Self::GroupBlend => 16,
            Self::AdvancedBlend => 17,
            Self::PathScatter => 18,
            Self::PathCompute => 19,
            Self::GlyphCompute => 20,
            Self::BinaryGlyphCompute => 21,
            Self::BlurCompute => 22,
            Self::DropShadowCompute => 23,
        }
    }
}

/// Metadata passed to a [`StageShaderModuleFactory`] when building a single pipeline stage.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub struct StageShaderRequest<'a> {
    /// Human-readable shader module label.
    pub label: &'a str,
    /// Canonical WGSL shader source.
    pub wgsl_source: &'a str,
    /// Pipeline stage being compiled.
    pub stage: ShaderStageKind,
    /// Entry point name within `wgsl_source`.
    pub entry_point: &'a str,
    /// Paired fragment entry point name when compiling a vertex stage (needed by Naga HLSL
    /// vertex-to-fragment I/O matching), or `None` for fragment and compute stages.
    pub fragment_entry_point: Option<&'a str>,
    /// Pipeline layout that this stage will be bound against.
    pub layout_kind: EnginePipelineLayoutKind,
    /// Whether workgroup memory zero-initialization is enabled for this stage.
    pub zero_initialize_workgroup_memory: bool,
}

/// Optional host-supplied per-stage shader module factory (e.g., DX12 SM 5.1 DXBC passthrough
/// disk cache or AOT table). Returning `None` falls back to standard WGSL compilation.
pub type StageShaderModuleFactory =
    Arc<dyn Fn(&wgpu::Device, &StageShaderRequest<'_>) -> Option<wgpu::ShaderModule> + Send + Sync>;

/// Decoded header metadata of a `PGPR` pipeline record.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativePipelineRecordInfo {
    /// Hash of all embedded engine WGSL shader sources and key layout version.
    pub build: u64,
    /// Hash of the device limits identifying the GPU adapter/driver.
    pub adapter: u64,
    /// Encoded `wgpu::TextureFormat` discriminant of the target surface.
    pub target_format: u32,
    /// Number of serialized pipeline keys in the record.
    pub key_count: u32,
}

/// Per-frame and cumulative engine telemetry matching `progpu_native_frame_counters`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeFrameCounters {
    /// 1-based index of the last published frame (`0` before any frame).
    pub frame_index: u64,
    /// Render pipelines created during the last frame.
    pub render_pipelines_created: u64,
    /// Compute pipelines created during the last frame.
    pub compute_pipelines_created: u64,
    /// CPU nanoseconds spent creating pipelines during the last frame.
    pub pipeline_create_nanoseconds: u64,
    /// Shader modules created during the last frame.
    pub shader_modules_created: u64,
    /// CPU nanoseconds spent creating shader modules during the last frame.
    pub shader_module_create_nanoseconds: u64,
    /// Cumulative render pipelines created on this engine/cache.
    pub render_pipelines_total: u64,
    /// Cumulative compute pipelines created on this engine/cache.
    pub compute_pipelines_total: u64,
    /// Cumulative shader modules created on this engine/cache.
    pub shader_modules_total: u64,
    /// Bytes uploaded to GPU buffers during the last frame.
    pub buffer_upload_bytes: u64,
    /// Number of `queue.write_buffer` calls during the last frame.
    pub buffer_write_count: u64,
    /// Bytes uploaded to GPU textures during the last frame.
    pub texture_upload_bytes: u64,
    /// Number of `queue.write_texture` calls during the last frame.
    pub texture_write_count: u64,
    /// Number of render passes begun during the last frame.
    pub render_pass_count: u64,
    /// Number of compute passes begun during the last frame.
    pub compute_pass_count: u64,
    /// Number of draw calls encoded during the last frame.
    pub draw_call_count: u64,
    /// Number of compute dispatches encoded during the last frame.
    pub dispatch_count: u64,
    /// Number of `queue.submit` calls during the last frame.
    pub submit_count: u64,
    /// CPU nanoseconds spent encoding and submitting commands during the last frame.
    pub encode_nanoseconds: u64,
    /// Number of glyphs rasterized into the atlas during the last frame.
    pub glyphs_rasterized: u64,
    /// Number of glyph atlas pages currently held.
    pub glyph_atlas_pages: u64,
    /// Cumulative glyph atlas evictions/clears.
    pub glyph_atlas_evictions: u64,
    /// Cumulative glyph atlas growths.
    pub glyph_atlas_growths: u64,
    /// Number of times this thread waited on an in-flight shader or pipeline compilation
    /// (for example, a background prewarm worker compiling the same key).
    pub prewarm_waits: u64,
    /// CPU nanoseconds spent waiting on in-flight shader or pipeline compilations.
    pub prewarm_wait_nanoseconds: u64,
}

/// Status of background pipeline prewarming matching `progpu_native_prewarm_status`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativePrewarmStatus {
    /// Whether prewarming is currently in progress.
    pub running: bool,
    /// Number of pipeline keys queued for prewarming.
    pub queued: u64,
    /// Number of pipelines built by the prewarm pass.
    pub made: u64,
    /// Number of keys skipped (already cached or unsupported).
    pub skipped: u64,
    /// Elapsed nanoseconds of the last prewarm pass.
    pub nanoseconds: u64,
}

/// Pipeline key identifying any lazy-created render or compute pipeline.
#[allow(dead_code)]
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(crate) enum PipelineKey {
    // Fast split UI pipelines
    SolidBoxAlpha(wgpu::TextureFormat),
    SolidBoxOpaque(wgpu::TextureFormat),
    Stroke(wgpu::TextureFormat),
    MonotoneArea(wgpu::TextureFormat),
    TextUpright(wgpu::TextureFormat),
    TextClip(wgpu::TextureFormat),
    // Lean split Vector & Texture pipelines
    VectorSolidRect(wgpu::TextureFormat),
    VectorSolidBoxFamily(wgpu::TextureFormat),
    VectorGradientBox(wgpu::TextureFormat),
    VectorOpaqueFill(wgpu::TextureFormat),
    TextureRetainedUnmasked(wgpu::TextureFormat),
    TextureRetainedClip(wgpu::TextureFormat),
    // General Vector / Text / Texture pipelines
    VectorUnmasked(wgpu::TextureFormat),
    VectorMasked(wgpu::TextureFormat),
    VectorChain(wgpu::TextureFormat),
    TextUnmasked(wgpu::TextureFormat),
    TextMasked(wgpu::TextureFormat),
    TextChain(wgpu::TextureFormat),
    TextureUnmasked(wgpu::TextureFormat),
    TexturePremulUnmasked(wgpu::TextureFormat),
    TexturePremulMasked(wgpu::TextureFormat),
    TexturePremulChain(wgpu::TextureFormat),
    TextureStraightMasked(wgpu::TextureFormat),
    TexturePerspectiveUnmasked(wgpu::TextureFormat),
    TexturePerspectiveMasked(wgpu::TextureFormat),
    // Layer / Blend / Clear / Scatter pipelines
    TargetClear(wgpu::TextureFormat),
    GroupBlend {
        format: wgpu::TextureFormat,
        blend_mode: u32,
        masked: bool,
    },
    GroupBlendChain {
        format: wgpu::TextureFormat,
        blend_mode: u32,
    },
    AdvancedBlend(wgpu::TextureFormat),
    PathScatter,
    // Compute pipelines
    PathTiledSingle,
    PathTiledLinear,
    PathTiledCubic,
    GlyphRaster,
    BinaryGlyphHorizontal,
    BinaryGlyphVertical,
    BlurHorizontal,
    BlurVertical,
    DropShadowCompose,
}

#[allow(dead_code)]
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
enum ShaderKey {
    NativeSolidBox,
    NativeStroke,
    NativeMonotoneArea,
    NativeTextUpright,
    NativeTextClip,
    NativeVectorSolidRect,
    NativeVectorSolidBoxFamily,
    NativeVectorGradientBox,
    NativeTextureRetainedUnmasked,
    NativeTextureRetainedClip,
    NativePathScatter,
    Vector,
    Text,
    Texture,
    TargetClear,
    GroupBlend,
    AdvancedBlend,
    PathRaster,
    GlyphRaster,
    BinaryGlyphRaster,
    BlurHorizontal,
    BlurVertical,
    DropShadowCompose,
}

/// Immutable bind group layouts shared across all pipelines on a device.
#[allow(dead_code)]
pub(crate) struct EngineLayouts {
    pub fast_uniform: wgpu::BindGroupLayout,
    pub fast_pipeline: wgpu::PipelineLayout,
    pub text_clip_uniform: wgpu::BindGroupLayout,
    pub text_atlas: wgpu::BindGroupLayout,
    pub text_clip_pipeline: wgpu::PipelineLayout,
    pub frame_only: wgpu::BindGroupLayout,
    pub vector_uniform: wgpu::BindGroupLayout,
    pub texture_binding: wgpu::BindGroupLayout,
    pub mask_binding: wgpu::BindGroupLayout,
    pub mask_chain_binding: wgpu::BindGroupLayout,
    pub text_uniform: wgpu::BindGroupLayout,
    pub vector_solid_rect_pipeline: wgpu::PipelineLayout,
    pub vector_solid_box_family_pipeline: wgpu::PipelineLayout,
    pub vector_unmasked_pipeline: wgpu::PipelineLayout,
    pub vector_masked_pipeline: wgpu::PipelineLayout,
    pub vector_chain_pipeline: wgpu::PipelineLayout,
    pub text_unmasked_pipeline: wgpu::PipelineLayout,
    pub text_masked_pipeline: wgpu::PipelineLayout,
    pub text_chain_pipeline: wgpu::PipelineLayout,
    pub texture_unmasked_pipeline: wgpu::PipelineLayout,
    pub texture_clip_pipeline: wgpu::PipelineLayout,
    pub texture_masked_pipeline: wgpu::PipelineLayout,
    pub texture_chain_pipeline: wgpu::PipelineLayout,
    pub target_clear: wgpu::BindGroupLayout,
    pub target_clear_pipeline: wgpu::PipelineLayout,
    pub group_blend: wgpu::BindGroupLayout,
    pub group_blend_pipeline: wgpu::PipelineLayout,
    pub advanced_blend: wgpu::BindGroupLayout,
    pub advanced_blend_pipeline: wgpu::PipelineLayout,
    pub path_scatter: wgpu::BindGroupLayout,
    pub path_scatter_pipeline: wgpu::PipelineLayout,
    pub path_compute: wgpu::BindGroupLayout,
    pub path_compute_pipeline: wgpu::PipelineLayout,
    pub glyph_compute: wgpu::BindGroupLayout,
    pub glyph_compute_pipeline: wgpu::PipelineLayout,
    pub binary_glyph_compute: wgpu::BindGroupLayout,
    pub binary_glyph_compute_pipeline: wgpu::PipelineLayout,
    pub blur_compute: wgpu::BindGroupLayout,
    pub blur_compute_pipeline: wgpu::PipelineLayout,
    pub drop_shadow_compute: wgpu::BindGroupLayout,
    pub drop_shadow_compute_pipeline: wgpu::PipelineLayout,
}

impl EngineLayouts {
    fn new(device: &wgpu::Device) -> Self {
        let uniform_entry = |binding, vis, min_size: u64| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Uniform,
                has_dynamic_offset: false,
                min_binding_size: NonZeroU64::new(min_size),
            },
            count: None,
        };
        let uniform_entry_dynamic = |binding, vis, min_size: u64| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Uniform,
                has_dynamic_offset: true,
                min_binding_size: NonZeroU64::new(min_size),
            },
            count: None,
        };
        let storage_ro = |binding, vis, min_size: u64| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Storage { read_only: true },
                has_dynamic_offset: false,
                min_binding_size: NonZeroU64::new(min_size),
            },
            count: None,
        };
        let storage_rw = |binding, vis, min_size: u64| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Storage { read_only: false },
                has_dynamic_offset: false,
                min_binding_size: NonZeroU64::new(min_size),
            },
            count: None,
        };
        let sampler_entry = |binding, vis| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
            count: None,
        };
        let tex_entry = |binding, vis, filterable| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: vis,
            ty: wgpu::BindingType::Texture {
                sample_type: wgpu::TextureSampleType::Float { filterable },
                view_dimension: wgpu::TextureViewDimension::D2,
                multisampled: false,
            },
            count: None,
        };
        let vf = wgpu::ShaderStages::VERTEX_FRAGMENT;
        let f = wgpu::ShaderStages::FRAGMENT;
        let v = wgpu::ShaderStages::VERTEX;
        let c = wgpu::ShaderStages::COMPUTE;

        let fast_uniform = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU fast uniform + inline clips"),
            entries: &[
                uniform_entry(0, vf, size_of::<GpuUniforms>() as u64),
                storage_ro(1, f, size_of::<GpuMaskSamplingUniforms>() as u64),
            ],
        });
        let fast_pipeline = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("ProGPU fast instanced pipeline layout"),
            bind_group_layouts: &[Some(&fast_uniform)],
            immediate_size: 0,
        });

        let text_clip_uniform = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU text clip uniform"),
            entries: &[
                uniform_entry(0, vf, size_of::<GpuUniforms>() as u64),
                storage_ro(1, v, size_of::<GpuTextStyle>() as u64),
                storage_ro(2, f, size_of::<GpuMaskSamplingUniforms>() as u64),
            ],
        });
        let text_atlas = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU text atlas layout"),
            entries: &[
                sampler_entry(0, f),
                tex_entry(1, f, true),
                tex_entry(2, f, true),
            ],
        });
        let text_clip_pipeline = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("ProGPU text clip pipeline layout"),
            bind_group_layouts: &[Some(&text_clip_uniform), Some(&text_atlas)],
            immediate_size: 0,
        });

        let frame_only = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU frame uniforms only"),
            entries: &[uniform_entry(0, vf, size_of::<GpuUniforms>() as u64)],
        });
        let vector_uniform = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU vector uniform + brushes + stops"),
            entries: &[
                uniform_entry(0, vf, size_of::<GpuUniforms>() as u64),
                storage_ro(1, vf, 256),
                storage_ro(2, f, 32),
            ],
        });
        let texture_binding = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU texture + sampler"),
            entries: &[sampler_entry(0, f), tex_entry(1, f, true)],
        });
        let mask_binding = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU sampled mask"),
            entries: &[
                sampler_entry(0, f),
                tex_entry(1, f, true),
                uniform_entry_dynamic(2, f, size_of::<GpuMaskSamplingUniforms>() as u64),
            ],
        });
        let mask_chain_binding =
            device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("ProGPU analytic mask chain"),
                entries: &[
                    sampler_entry(0, f),
                    tex_entry(1, f, true),
                    uniform_entry_dynamic(2, f, size_of::<GpuMaskSamplingUniforms>() as u64),
                    uniform_entry_dynamic(3, f, size_of::<GpuMaskChainUniforms>() as u64),
                ],
            });
        let text_uniform = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU text uniform + styles"),
            entries: &[
                uniform_entry(0, vf, size_of::<GpuUniforms>() as u64),
                storage_ro(1, v, size_of::<GpuTextStyle>() as u64),
            ],
        });

        let pl = |label, layouts: &[Option<&wgpu::BindGroupLayout>]| {
            device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some(label),
                bind_group_layouts: layouts,
                immediate_size: 0,
            })
        };

        let vector_solid_rect_pipeline = pl("ProGPU solid rect", &[Some(&frame_only)]);
        let vector_solid_box_family_pipeline =
            pl("ProGPU solid box family", &[Some(&vector_uniform)]);
        let vector_unmasked_pipeline = pl(
            "ProGPU vector unmasked",
            &[Some(&vector_uniform), Some(&texture_binding)],
        );
        let vector_masked_pipeline = pl(
            "ProGPU vector masked",
            &[
                Some(&vector_uniform),
                Some(&texture_binding),
                Some(&mask_binding),
            ],
        );
        let vector_chain_pipeline = pl(
            "ProGPU vector chain",
            &[
                Some(&vector_uniform),
                Some(&texture_binding),
                Some(&mask_chain_binding),
            ],
        );
        let text_unmasked_pipeline = pl(
            "ProGPU text unmasked",
            &[Some(&text_uniform), Some(&text_atlas)],
        );
        let text_masked_pipeline = pl(
            "ProGPU text masked",
            &[Some(&text_uniform), Some(&text_atlas), Some(&mask_binding)],
        );
        let text_chain_pipeline = pl(
            "ProGPU text chain",
            &[
                Some(&text_uniform),
                Some(&text_atlas),
                Some(&mask_chain_binding),
            ],
        );
        let texture_unmasked_pipeline = pl(
            "ProGPU texture unmasked",
            &[Some(&frame_only), Some(&texture_binding)],
        );
        let texture_clip_pipeline = pl(
            "ProGPU texture inline clipped",
            &[Some(&fast_uniform), Some(&texture_binding)],
        );
        let texture_masked_pipeline = pl(
            "ProGPU texture masked",
            &[
                Some(&frame_only),
                Some(&texture_binding),
                Some(&mask_binding),
            ],
        );
        let texture_chain_pipeline = pl(
            "ProGPU texture chain",
            &[
                Some(&frame_only),
                Some(&texture_binding),
                Some(&mask_chain_binding),
            ],
        );

        let target_clear = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU target clear"),
            entries: &[uniform_entry(0, f, 16)],
        });
        let target_clear_pipeline = pl("ProGPU target clear", &[Some(&target_clear)]);

        let group_blend = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU group blend"),
            entries: &[
                tex_entry(0, f, false),
                uniform_entry(1, f, size_of::<GpuGroupBlendUniforms>() as u64),
            ],
        });
        let group_blend_pipeline = pl("ProGPU group blend", &[Some(&group_blend)]);

        let advanced_blend = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU advanced blend"),
            entries: &[
                tex_entry(0, f, false),
                tex_entry(1, f, false),
                tex_entry(2, f, false),
                uniform_entry(3, f, size_of::<GpuAdvancedBlendUniforms>() as u64),
            ],
        });
        let advanced_blend_pipeline = pl("ProGPU advanced blend", &[Some(&advanced_blend)]);

        let path_scatter = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU path scatter"),
            entries: &[
                storage_ro(0, f, 4),
                storage_ro(1, vf, size_of::<GpuScatterRaster>() as u64),
            ],
        });
        let path_scatter_pipeline = pl("ProGPU path scatter", &[Some(&path_scatter)]);

        let path_compute = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU path compute"),
            entries: &[
                storage_ro(0, c, size_of::<GpuPathUniforms>() as u64),
                storage_ro(1, c, size_of::<GpuPathRecord>() as u64),
                storage_ro(2, c, size_of::<GpuSegment>() as u64),
                storage_rw(3, c, 4),
                storage_ro(4, c, 40),
            ],
        });
        let path_compute_pipeline = pl("ProGPU path compute", &[Some(&path_compute)]);

        let glyph_compute = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU glyph compute"),
            entries: &[
                uniform_entry_dynamic(0, c, size_of::<GpuGlyphUniforms>() as u64),
                storage_ro(1, c, size_of::<GpuGlyphRecord>() as u64),
                storage_ro(2, c, size_of::<GpuSegment>() as u64),
                storage_rw(3, c, 4),
            ],
        });
        let glyph_compute_pipeline = pl("ProGPU glyph compute", &[Some(&glyph_compute)]);

        let binary_glyph_compute =
            device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("ProGPU binary glyph compute"),
                entries: &[
                    uniform_entry_dynamic(0, c, size_of::<GpuGlyphUniforms>() as u64),
                    storage_ro(1, c, size_of::<GpuGlyphRecord>() as u64),
                    storage_ro(2, c, size_of::<GpuSegment>() as u64),
                    storage_rw(3, c, 4),
                    storage_rw(4, c, 4),
                ],
            });
        let binary_glyph_compute_pipeline = pl(
            "ProGPU binary glyph compute",
            &[Some(&binary_glyph_compute)],
        );

        let blur_compute = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU blur compute"),
            entries: &[
                tex_entry(0, c, false),
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: c,
                    ty: wgpu::BindingType::StorageTexture {
                        access: wgpu::StorageTextureAccess::WriteOnly,
                        format: wgpu::TextureFormat::Rgba8Unorm,
                        view_dimension: wgpu::TextureViewDimension::D2,
                    },
                    count: None,
                },
                uniform_entry(2, c, size_of::<GpuGaussianBlurParams>() as u64),
            ],
        });
        let blur_compute_pipeline = pl("ProGPU blur compute", &[Some(&blur_compute)]);

        let drop_shadow_compute =
            device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("ProGPU drop shadow compute"),
                entries: &[
                    tex_entry(0, c, false),
                    tex_entry(1, c, false),
                    wgpu::BindGroupLayoutEntry {
                        binding: 2,
                        visibility: c,
                        ty: wgpu::BindingType::StorageTexture {
                            access: wgpu::StorageTextureAccess::WriteOnly,
                            format: wgpu::TextureFormat::Rgba8Unorm,
                            view_dimension: wgpu::TextureViewDimension::D2,
                        },
                        count: None,
                    },
                    uniform_entry(3, c, size_of::<GpuDropShadowParams>() as u64),
                ],
            });
        let drop_shadow_compute_pipeline =
            pl("ProGPU drop shadow compute", &[Some(&drop_shadow_compute)]);

        Self {
            fast_uniform,
            fast_pipeline,
            text_clip_uniform,
            text_atlas,
            text_clip_pipeline,
            frame_only,
            vector_uniform,
            texture_binding,
            mask_binding,
            mask_chain_binding,
            text_uniform,
            vector_solid_rect_pipeline,
            vector_solid_box_family_pipeline,
            vector_unmasked_pipeline,
            vector_masked_pipeline,
            vector_chain_pipeline,
            text_unmasked_pipeline,
            text_masked_pipeline,
            text_chain_pipeline,
            texture_unmasked_pipeline,
            texture_clip_pipeline,
            texture_masked_pipeline,
            texture_chain_pipeline,
            target_clear,
            target_clear_pipeline,
            group_blend,
            group_blend_pipeline,
            advanced_blend,
            advanced_blend_pipeline,
            path_scatter,
            path_scatter_pipeline,
            path_compute,
            path_compute_pipeline,
            glyph_compute,
            glyph_compute_pipeline,
            binary_glyph_compute,
            binary_glyph_compute_pipeline,
            blur_compute,
            blur_compute_pipeline,
            drop_shadow_compute,
            drop_shadow_compute_pipeline,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
struct StageShaderKey {
    shader: ShaderKey,
    layout: EnginePipelineLayoutKind,
    stage: ShaderStageKind,
    entry_point: &'static str,
    fragment_entry_point: Option<&'static str>,
}

struct SharedPipelineInner {
    shaders: HashMap<ShaderKey, Arc<wgpu::ShaderModule>>,
    stage_shaders: HashMap<StageShaderKey, Arc<wgpu::ShaderModule>>,
    render_pipelines: HashMap<PipelineKey, wgpu::RenderPipeline>,
    compute_pipelines: HashMap<PipelineKey, wgpu::ComputePipeline>,
    in_flight_shaders: HashSet<ShaderKey>,
    in_flight_pipelines: HashSet<PipelineKey>,
    used_keys: Vec<PipelineKey>,
    requested_keys: Vec<PipelineKey>,
    prewarm_status: NativePrewarmStatus,
    pipeline_cache: Option<Arc<wgpu::PipelineCache>>,
    shader_module_factory: Option<ShaderModuleFactory>,
    stage_shader_module_factory: Option<StageShaderModuleFactory>,
}

/// Device-wide shared shader module and pipeline cache, safe to share across multi-band workers
/// and RGBA8/BGRA8 engines on the same `wgpu::Device`.
pub struct SharedPipelineCache {
    device: wgpu::Device,
    pub(crate) layouts: EngineLayouts,
    inner: Mutex<SharedPipelineInner>,
    changed: Condvar,
    stop: Arc<AtomicBool>,
    #[cfg(not(target_arch = "wasm32"))]
    worker: Mutex<Option<std::thread::JoinHandle<()>>>,
}

impl Drop for SharedPipelineCache {
    fn drop(&mut self) {
        self.stop_prewarm();
    }
}

/// Stack size for the background prewarm worker: WGSL validation and translation recurse deeply
/// in debug builds, matching C++ `device_pipeline_store::prewarm_stack_bytes`.
#[cfg(not(target_arch = "wasm32"))]
const PREWARM_STACK_BYTES: usize = 16 * 1024 * 1024;

const PIPELINE_RECORD_MAGIC: u32 = 0x5250_4750; // "PGPR"
const PIPELINE_RECORD_FORMAT_VERSION: u16 = 1;
const PIPELINE_KEY_LAYOUT_VERSION: u16 = 2; // Distinct from C++ layout 1 (Rust PipelineKey encoding)
const PIPELINE_RECORD_CAPACITY: usize = 4096;
const PIPELINE_RECORD_HEADER_BYTES: usize = 32;
const PIPELINE_RECORD_KEY_BYTES: usize = 24;

impl SharedPipelineCache {
    /// Creates a new shared pipeline store for `device`.
    #[allow(clippy::arc_with_non_send_sync)]
    pub fn new(device: &wgpu::Device) -> Arc<Self> {
        Self::with_pipeline_cache(device, None)
    }

    /// Creates a new shared pipeline store for `device` backed by an optional `wgpu::PipelineCache`.
    #[allow(clippy::arc_with_non_send_sync)]
    pub fn with_pipeline_cache(
        device: &wgpu::Device,
        pipeline_cache: Option<Arc<wgpu::PipelineCache>>,
    ) -> Arc<Self> {
        Arc::new(Self {
            device: device.clone(),
            layouts: EngineLayouts::new(device),
            inner: Mutex::new(SharedPipelineInner {
                shaders: HashMap::new(),
                stage_shaders: HashMap::new(),
                render_pipelines: HashMap::new(),
                compute_pipelines: HashMap::new(),
                in_flight_shaders: HashSet::new(),
                in_flight_pipelines: HashSet::new(),
                used_keys: Vec::new(),
                requested_keys: Vec::new(),
                prewarm_status: NativePrewarmStatus::default(),
                pipeline_cache,
                shader_module_factory: None,
                stage_shader_module_factory: None,
            }),
            changed: Condvar::new(),
            stop: Arc::new(AtomicBool::new(false)),
            #[cfg(not(target_arch = "wasm32"))]
            worker: Mutex::new(None),
        })
    }

    /// Attaches or replaces the optional `wgpu::PipelineCache` used when creating pipelines.
    pub fn set_pipeline_cache(&self, cache: Option<Arc<wgpu::PipelineCache>>) {
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        g.pipeline_cache = cache;
    }

    /// Returns the attached `wgpu::PipelineCache`, if any.
    pub fn pipeline_cache(&self) -> Option<Arc<wgpu::PipelineCache>> {
        self.inner
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .pipeline_cache
            .clone()
    }

    /// Attaches an optional host shader-module factory (e.g., AOT or disk-cached passthrough
    /// shader binaries). Returning `None` falls back to standard WGSL compilation.
    pub fn set_shader_module_factory(&self, factory: Option<ShaderModuleFactory>) {
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        g.shader_module_factory = factory;
    }

    /// Attaches an optional host per-stage shader-module factory (e.g., DX12 SM 5.1 DXBC
    /// passthrough disk cache or bundled AOT table). Returning `None` for any stage falls back
    /// to standard WGSL compilation.
    pub fn set_stage_shader_module_factory(&self, factory: Option<StageShaderModuleFactory>) {
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        g.stage_shader_module_factory = factory;
    }

    /// Enumerates the ordinary UI shader stages (vertex, fragment, and compute) used by common
    /// frames, for offline AOT DXBC/SPIR-V/MetalLib table generators.
    #[must_use]
    pub fn enumerate_ordinary_stage_requests() -> Vec<StageShaderRequest<'static>> {
        let mut out = Vec::new();
        let push_render = |out: &mut Vec<StageShaderRequest<'static>>,
                           shader: ShaderKey,
                           layout_kind: EnginePipelineLayoutKind,
                           vs: &'static str,
                           fs: &'static str| {
            let (label, wgsl_source) = shader_source(shader);
            out.push(StageShaderRequest {
                label,
                wgsl_source,
                stage: ShaderStageKind::Vertex,
                entry_point: vs,
                fragment_entry_point: Some(fs),
                layout_kind,
                zero_initialize_workgroup_memory: true,
            });
            out.push(StageShaderRequest {
                label,
                wgsl_source,
                stage: ShaderStageKind::Fragment,
                entry_point: fs,
                fragment_entry_point: None,
                layout_kind,
                zero_initialize_workgroup_memory: true,
            });
        };
        let push_compute = |out: &mut Vec<StageShaderRequest<'static>>,
                            shader: ShaderKey,
                            layout_kind: EnginePipelineLayoutKind,
                            entry_point: &'static str| {
            let (label, wgsl_source) = shader_source(shader);
            out.push(StageShaderRequest {
                label,
                wgsl_source,
                stage: ShaderStageKind::Compute,
                entry_point,
                fragment_entry_point: None,
                layout_kind,
                zero_initialize_workgroup_memory: false,
            });
        };
        push_render(
            &mut out,
            ShaderKey::NativeSolidBox,
            EnginePipelineLayoutKind::Fast,
            "vs_main",
            "fs_main",
        );
        push_render(
            &mut out,
            ShaderKey::NativeSolidBox,
            EnginePipelineLayoutKind::Fast,
            "vs_main",
            "fs_opaque",
        );
        push_render(
            &mut out,
            ShaderKey::NativeStroke,
            EnginePipelineLayoutKind::Fast,
            "vs_main",
            "fs_main",
        );
        push_render(
            &mut out,
            ShaderKey::NativeMonotoneArea,
            EnginePipelineLayoutKind::Fast,
            "vs_main",
            "fs_main",
        );
        push_render(
            &mut out,
            ShaderKey::NativeTextUpright,
            EnginePipelineLayoutKind::TextClip,
            "vs_main",
            "fs_main",
        );
        push_render(
            &mut out,
            ShaderKey::NativeTextClip,
            EnginePipelineLayoutKind::TextClip,
            "vs_main",
            "fs_main",
        );
        push_render(
            &mut out,
            ShaderKey::NativeVectorSolidRect,
            EnginePipelineLayoutKind::VectorSolidRect,
            "vs_solid_rect",
            "fs_solid_rect_main_unmasked",
        );
        push_render(
            &mut out,
            ShaderKey::NativeVectorSolidBoxFamily,
            EnginePipelineLayoutKind::VectorSolidBoxFamily,
            "vs_solid_box_family",
            "fs_solid_box_unmasked",
        );
        push_render(
            &mut out,
            ShaderKey::NativeVectorSolidBoxFamily,
            EnginePipelineLayoutKind::VectorSolidBoxFamily,
            "vs_solid_box_family",
            "fs_opaque_fill",
        );
        push_render(
            &mut out,
            ShaderKey::NativeVectorGradientBox,
            EnginePipelineLayoutKind::VectorSolidBoxFamily,
            "vs_gradient_box",
            "fs_gradient_box_unmasked",
        );
        push_render(
            &mut out,
            ShaderKey::NativeTextureRetainedUnmasked,
            EnginePipelineLayoutKind::TextureUnmasked,
            "vs_main",
            "fs_retained_image_unmasked",
        );
        push_render(
            &mut out,
            ShaderKey::NativeTextureRetainedClip,
            EnginePipelineLayoutKind::TextureClip,
            "vs_main",
            "fs_retained_image_inline_clipped",
        );
        push_render(
            &mut out,
            ShaderKey::TargetClear,
            EnginePipelineLayoutKind::TargetClear,
            "vs_target_clear",
            "fs_target_clear",
        );
        push_render(
            &mut out,
            ShaderKey::Texture,
            EnginePipelineLayoutKind::TextureUnmasked,
            "vs_main",
            "fs_retained_image_unmasked",
        );
        push_render(
            &mut out,
            ShaderKey::Texture,
            EnginePipelineLayoutKind::TextureMasked,
            "vs_main",
            "fs_retained_image",
        );
        push_render(
            &mut out,
            ShaderKey::Texture,
            EnginePipelineLayoutKind::TextureChain,
            "vs_main",
            "fs_retained_image_chain",
        );
        push_render(
            &mut out,
            ShaderKey::Vector,
            EnginePipelineLayoutKind::VectorUnmasked,
            "vs_main",
            "fs_main_unmasked",
        );
        push_render(
            &mut out,
            ShaderKey::Vector,
            EnginePipelineLayoutKind::VectorMasked,
            "vs_main",
            "fs_main",
        );
        push_render(
            &mut out,
            ShaderKey::Vector,
            EnginePipelineLayoutKind::VectorChain,
            "vs_main",
            "fs_main_chain",
        );
        push_render(
            &mut out,
            ShaderKey::AdvancedBlend,
            EnginePipelineLayoutKind::AdvancedBlend,
            "vs_main",
            "fs_main",
        );
        push_render(
            &mut out,
            ShaderKey::NativePathScatter,
            EnginePipelineLayoutKind::PathScatter,
            "vs_scatter",
            "fs_scatter",
        );
        push_compute(
            &mut out,
            ShaderKey::GlyphRaster,
            EnginePipelineLayoutKind::GlyphCompute,
            "cs_main",
        );
        push_compute(
            &mut out,
            ShaderKey::PathRaster,
            EnginePipelineLayoutKind::PathCompute,
            "cs_tiled_linear_path",
        );
        push_compute(
            &mut out,
            ShaderKey::PathRaster,
            EnginePipelineLayoutKind::PathCompute,
            "cs_tiled_cubic_path",
        );
        push_compute(
            &mut out,
            ShaderKey::PathRaster,
            EnginePipelineLayoutKind::PathCompute,
            "cs_tiled_single_path",
        );
        push_compute(
            &mut out,
            ShaderKey::BlurHorizontal,
            EnginePipelineLayoutKind::BlurCompute,
            "main",
        );
        push_compute(
            &mut out,
            ShaderKey::BlurVertical,
            EnginePipelineLayoutKind::BlurCompute,
            "main",
        );
        push_compute(
            &mut out,
            ShaderKey::DropShadowCompose,
            EnginePipelineLayoutKind::DropShadowCompute,
            "main",
        );
        out
    }

    /// Creates a shader module using the optional host factory or standard WGSL compilation.
    pub(crate) fn create_shader_module(&self, label: &str, source: &str) -> wgpu::ShaderModule {
        let factory = self
            .inner
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .shader_module_factory
            .clone();
        if let Some(factory) = factory
            && let Some(module) = factory(&self.device, label, source)
        {
            return module;
        }
        self.device
            .create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some(label),
                source: wgpu::ShaderSource::Wgsl(source.into()),
            })
    }

    /// Hot-first common UI pipeline key set for `format`, matching C++ `common_prewarm_keys()`.
    fn common_prewarm_keys(format: wgpu::TextureFormat) -> Vec<PipelineKey> {
        vec![
            PipelineKey::SolidBoxAlpha(format),
            PipelineKey::SolidBoxOpaque(format),
            PipelineKey::Stroke(format),
            PipelineKey::MonotoneArea(format),
            PipelineKey::TextUpright(format),
            PipelineKey::TextClip(format),
            PipelineKey::GlyphRaster,
            PipelineKey::VectorSolidRect(format),
            PipelineKey::VectorSolidBoxFamily(format),
            PipelineKey::VectorGradientBox(format),
            PipelineKey::TextureRetainedUnmasked(format),
            PipelineKey::TextureRetainedClip(format),
            PipelineKey::VectorUnmasked(format),
            PipelineKey::GroupBlend {
                format,
                blend_mode: BLEND_SRC_OVER,
                masked: false,
            },
            PipelineKey::GroupBlend {
                format,
                blend_mode: BLEND_SRC_OVER,
                masked: true,
            },
            PipelineKey::PathScatter,
            PipelineKey::PathTiledLinear,
            PipelineKey::PathTiledCubic,
            PipelineKey::PathTiledSingle,
            PipelineKey::TextMasked(format),
            PipelineKey::VectorMasked(format),
            PipelineKey::VectorChain(format),
            PipelineKey::TextChain(format),
            PipelineKey::TexturePremulChain(format),
            PipelineKey::BlurHorizontal,
            PipelineKey::BlurVertical,
            PipelineKey::DropShadowCompose,
            PipelineKey::AdvancedBlend(format),
        ]
    }

    fn resolve_prewarm_keys(&self, format: wgpu::TextureFormat) -> Vec<PipelineKey> {
        let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        if !g.requested_keys.is_empty() {
            g.requested_keys.clone()
        } else {
            Self::common_prewarm_keys(format)
        }
    }

    fn run_prewarm_keys(&self, keys: &[PipelineKey], check_stop: bool) -> NativePrewarmStatus {
        let start = Instant::now();
        let mut made = 0u64;
        let mut skipped = 0u64;
        let mut dummy = NativeFrameCounters::default();
        for &key in keys {
            if check_stop && self.stop.load(Ordering::Relaxed) {
                break;
            }
            let existed = {
                let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
                g.render_pipelines.contains_key(&key) || g.compute_pipelines.contains_key(&key)
            };
            if existed {
                skipped += 1;
            } else {
                if is_compute_key(key) {
                    let _ = self.get_compute_internal(key, &mut dummy, false);
                } else {
                    let _ = self.get_render_internal(key, &mut dummy, false);
                }
                made += 1;
            }
            if let Ok(mut g) = self.inner.lock() {
                g.prewarm_status.made = made;
                g.prewarm_status.skipped = skipped;
            }
        }
        NativePrewarmStatus {
            running: false,
            queued: keys.len() as u64,
            made,
            skipped,
            nanoseconds: start.elapsed().as_nanos() as u64,
        }
    }

    /// Prewarms the requested pipeline record (if loaded) or the common fast UI pipeline set
    /// for `format` synchronously on the calling thread.
    pub fn prewarm_common(&self, format: wgpu::TextureFormat) -> NativePrewarmStatus {
        let keys = self.resolve_prewarm_keys(format);
        {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.prewarm_status.running {
                return g.prewarm_status;
            }
            g.prewarm_status = NativePrewarmStatus {
                running: true,
                queued: keys.len() as u64,
                made: 0,
                skipped: 0,
                nanoseconds: 0,
            };
        }
        struct PrewarmGuard<'a> {
            cache: &'a SharedPipelineCache,
            armed: bool,
        }
        impl Drop for PrewarmGuard<'_> {
            fn drop(&mut self) {
                if self.armed {
                    let mut g = self.cache.inner.lock().unwrap_or_else(|e| e.into_inner());
                    g.prewarm_status.running = false;
                    self.cache.changed.notify_all();
                }
            }
        }
        let mut prewarm_guard = PrewarmGuard {
            cache: self,
            armed: true,
        };
        let status = self.run_prewarm_keys(&keys, false);
        {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            g.prewarm_status = status;
            prewarm_guard.armed = false;
            self.changed.notify_all();
        }
        status
    }

    /// Starts asynchronous background prewarming on a dedicated worker thread (matching C++
    /// `progpu_native_prewarm`), returning `false` if a prewarm is already running or if a
    /// background thread could not be spawned.
    ///
    /// On `wasm32` targets without threads, falls back to synchronous prewarming and returns `true`.
    #[cfg(not(target_arch = "wasm32"))]
    pub fn start_prewarm(self: &Arc<Self>, format: wgpu::TextureFormat) -> bool {
        let keys = self.resolve_prewarm_keys(format);
        let prev_handle = {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if g.prewarm_status.running {
                return false;
            }
            g.prewarm_status = NativePrewarmStatus {
                running: true,
                queued: keys.len() as u64,
                made: 0,
                skipped: 0,
                nanoseconds: 0,
            };
            self.stop.store(false, Ordering::Relaxed);
            self.worker.lock().unwrap_or_else(|e| e.into_inner()).take()
        };
        if let Some(handle) = prev_handle
            && handle.thread().id() != std::thread::current().id()
        {
            let _ = handle.join();
        }

        struct WeakPrewarmGuard {
            weak: std::sync::Weak<SharedPipelineCache>,
            armed: bool,
        }
        impl Drop for WeakPrewarmGuard {
            fn drop(&mut self) {
                if self.armed
                    && let Some(cache) = self.weak.upgrade()
                {
                    let mut g = cache.inner.lock().unwrap_or_else(|e| e.into_inner());
                    g.prewarm_status.running = false;
                    cache.changed.notify_all();
                }
            }
        }
        let weak = Arc::downgrade(self);
        let stop = Arc::clone(&self.stop);
        let spawned = std::thread::Builder::new()
            .name("progpu-prewarm".to_string())
            .stack_size(PREWARM_STACK_BYTES)
            .spawn(move || {
                let mut prewarm_guard = WeakPrewarmGuard {
                    weak: weak.clone(),
                    armed: true,
                };
                let start = Instant::now();
                let mut made = 0u64;
                let mut skipped = 0u64;
                let mut dummy = NativeFrameCounters::default();
                for &key in &keys {
                    if stop.load(Ordering::Relaxed) {
                        break;
                    }
                    let Some(cache) = weak.upgrade() else {
                        prewarm_guard.armed = false;
                        return;
                    };
                    let existed = {
                        let g = cache.inner.lock().unwrap_or_else(|e| e.into_inner());
                        g.render_pipelines.contains_key(&key)
                            || g.compute_pipelines.contains_key(&key)
                    };
                    if existed {
                        skipped += 1;
                    } else {
                        if is_compute_key(key) {
                            let _ = cache.get_compute_internal(key, &mut dummy, false);
                        } else {
                            let _ = cache.get_render_internal(key, &mut dummy, false);
                        }
                        made += 1;
                    }
                    if let Ok(mut g) = cache.inner.lock() {
                        g.prewarm_status.made = made;
                        g.prewarm_status.skipped = skipped;
                    }
                }
                if let Some(cache) = weak.upgrade() {
                    let mut g = cache.inner.lock().unwrap_or_else(|e| e.into_inner());
                    g.prewarm_status = NativePrewarmStatus {
                        running: false,
                        queued: keys.len() as u64,
                        made,
                        skipped,
                        nanoseconds: start.elapsed().as_nanos() as u64,
                    };
                    prewarm_guard.armed = false;
                    cache.changed.notify_all();
                } else {
                    prewarm_guard.armed = false;
                }
            });

        match spawned {
            Ok(handle) => {
                *self.worker.lock().unwrap_or_else(|e| e.into_inner()) = Some(handle);
                true
            }
            Err(_) => {
                let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
                g.prewarm_status.running = false;
                self.changed.notify_all();
                false
            }
        }
    }

    /// Starts prewarming on `wasm32` (runs synchronously because background threads are unavailable).
    #[cfg(target_arch = "wasm32")]
    pub fn start_prewarm(self: &Arc<Self>, format: wgpu::TextureFormat) -> bool {
        let _ = self.prewarm_common(format);
        true
    }

    /// Blocks until any in-flight background prewarm pass completes.
    pub fn wait_prewarm(&self) {
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        while g.prewarm_status.running {
            g = self.changed.wait(g).unwrap_or_else(|e| e.into_inner());
        }
    }

    /// Requests early termination of any running prewarm worker and joins it.
    pub fn stop_prewarm(&self) {
        self.stop.store(true, Ordering::Relaxed);
        #[cfg(not(target_arch = "wasm32"))]
        {
            let handle = self.worker.lock().unwrap_or_else(|e| e.into_inner()).take();
            if let Some(handle) = handle
                && handle.thread().id() != std::thread::current().id()
            {
                let _ = handle.join();
            }
        }
    }

    /// Returns the status of the last or currently running prewarm pass.
    pub fn prewarm_status(&self) -> NativePrewarmStatus {
        self.inner
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .prewarm_status
    }

    /// Computes a deterministic hash of all embedded Rust engine WGSL shader sources and the
    /// key layout version (matching C++ `pipeline_record::build_identity()`).
    pub fn build_identity() -> u64 {
        let sources: [&str; 29] = [
            shaders::NATIVE_SOLID_BOX,
            shaders::NATIVE_STROKE,
            shaders::NATIVE_MONOTONE_AREA,
            shaders::NATIVE_TEXT_UPRIGHT,
            shaders::NATIVE_TEXT_CLIP,
            shaders::NATIVE_VECTOR_SOLID_RECT,
            shaders::NATIVE_VECTOR_SOLID_BOX_FAMILY,
            shaders::NATIVE_VECTOR_GRADIENT_BOX,
            shaders::NATIVE_TEXTURE_RETAINED_UNMASKED,
            shaders::NATIVE_TEXTURE_RETAINED_CLIP,
            shaders::NATIVE_PATH_SCATTER,
            shaders::NATIVE_LAYER_EFFECT_COLOR_MATRIX,
            shaders::NATIVE_LAYER_EFFECT_CONVOLUTION,
            shaders::NATIVE_LAYER_EFFECT_COMPOSITE,
            shaders::NATIVE_LAYER_EFFECT_LIGHTING,
            shaders::NATIVE_LAYER_EFFECT_FACTOR_MULTIPLY,
            shaders::NATIVE_LAYER_EFFECT_MATERIAL_NOISE,
            shaders::VECTOR,
            shaders::TEXT,
            shaders::TEXTURE,
            shaders::TARGET_CLEAR,
            shaders::GROUP_BLEND,
            shaders::ADVANCED_BLEND,
            shaders::PATH,
            shaders::GLYPH,
            shaders::BINARY_GLYPH,
            shaders::BLUR_HORIZONTAL,
            shaders::BLUR_VERTICAL,
            shaders::DROP_SHADOW,
        ];
        let mut hash = fnv_mix_u64(
            0xCBF2_9CE4_8422_2325,
            u64::from(PIPELINE_KEY_LAYOUT_VERSION),
        );
        for src in sources {
            hash = fnv_mix_str(hash, src);
        }
        hash
    }

    /// Computes a deterministic hash of the device limits identifying the adapter/driver
    /// (matching C++ `pipeline_record::adapter_identity()`).
    pub fn adapter_identity(device: &wgpu::Device) -> u64 {
        let limits = device.limits();
        let values: [u64; 11] = [
            u64::from(limits.max_texture_dimension_2d),
            u64::from(limits.max_bind_groups),
            u64::from(limits.max_sampled_textures_per_shader_stage),
            u64::from(limits.max_storage_buffers_per_shader_stage),
            limits.max_uniform_buffer_binding_size,
            limits.max_storage_buffer_binding_size,
            u64::from(limits.min_uniform_buffer_offset_alignment),
            limits.max_buffer_size,
            u64::from(limits.max_compute_workgroup_storage_size),
            u64::from(limits.max_compute_invocations_per_workgroup),
            u64::from(limits.max_compute_workgroups_per_dimension),
        ];
        let mut hash = 0xCBF2_9CE4_8422_2325u64;
        for value in values {
            hash = fnv_mix_u64(hash, value);
        }
        hash
    }

    /// Serializes the pipelines used on this cache for `format` into a `PGPR` pipeline record.
    pub fn write_pipeline_record(&self, format: wgpu::TextureFormat) -> Vec<u8> {
        let keys: Vec<PipelineKey> = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            g.used_keys
                .iter()
                .copied()
                .filter(|k| key_matches_format(*k, format))
                .take(PIPELINE_RECORD_CAPACITY)
                .collect()
        };
        let mut out = Vec::with_capacity(
            PIPELINE_RECORD_HEADER_BYTES + keys.len() * PIPELINE_RECORD_KEY_BYTES,
        );
        out.extend_from_slice(&PIPELINE_RECORD_MAGIC.to_le_bytes());
        out.extend_from_slice(&PIPELINE_RECORD_FORMAT_VERSION.to_le_bytes());
        out.extend_from_slice(&PIPELINE_KEY_LAYOUT_VERSION.to_le_bytes());
        out.extend_from_slice(&Self::build_identity().to_le_bytes());
        out.extend_from_slice(&Self::adapter_identity(&self.device).to_le_bytes());
        out.extend_from_slice(&encode_texture_format(format).to_le_bytes());
        out.extend_from_slice(&(keys.len() as u32).to_le_bytes());
        for key in keys {
            out.extend_from_slice(&encode_pipeline_key(key));
        }
        out
    }

    /// Inspects the header of a `PGPR` pipeline record without applying it.
    pub fn inspect_pipeline_record(bytes: &[u8]) -> Option<NativePipelineRecordInfo> {
        if bytes.len() < PIPELINE_RECORD_HEADER_BYTES {
            return None;
        }
        let magic = u32::from_le_bytes(bytes[0..4].try_into().ok()?);
        let format_version = u16::from_le_bytes(bytes[4..6].try_into().ok()?);
        let key_layout_version = u16::from_le_bytes(bytes[6..8].try_into().ok()?);
        if magic != PIPELINE_RECORD_MAGIC
            || format_version != PIPELINE_RECORD_FORMAT_VERSION
            || key_layout_version != PIPELINE_KEY_LAYOUT_VERSION
        {
            return None;
        }
        let build = u64::from_le_bytes(bytes[8..16].try_into().ok()?);
        let adapter = u64::from_le_bytes(bytes[16..24].try_into().ok()?);
        let target_format = u32::from_le_bytes(bytes[24..28].try_into().ok()?);
        let key_count = u32::from_le_bytes(bytes[28..32].try_into().ok()?);
        let expected_len = PIPELINE_RECORD_HEADER_BYTES
            .checked_add((key_count as usize).checked_mul(PIPELINE_RECORD_KEY_BYTES)?)?;
        if (key_count as usize) > PIPELINE_RECORD_CAPACITY || bytes.len() != expected_len {
            return None;
        }
        Some(NativePipelineRecordInfo {
            build,
            adapter,
            target_format,
            key_count,
        })
    }

    /// Validates and loads a `PGPR` pipeline record for the next prewarm pass on `format`.
    /// Returns the number of accepted pipeline keys (`0` if the record belongs to another
    /// build, adapter, or target format, or is malformed).
    pub fn read_pipeline_record(&self, bytes: &[u8], format: wgpu::TextureFormat) -> usize {
        let Some(info) = Self::inspect_pipeline_record(bytes) else {
            return 0;
        };
        if info.build != Self::build_identity()
            || info.adapter != Self::adapter_identity(&self.device)
            || info.target_format != encode_texture_format(format)
        {
            return 0;
        }
        let mut keys = Vec::with_capacity(info.key_count as usize);
        let mut seen = HashSet::with_capacity(info.key_count as usize);
        for index in 0..(info.key_count as usize) {
            let start = PIPELINE_RECORD_HEADER_BYTES + index * PIPELINE_RECORD_KEY_BYTES;
            let slice: &[u8; PIPELINE_RECORD_KEY_BYTES] =
                match bytes[start..start + PIPELINE_RECORD_KEY_BYTES].try_into() {
                    Ok(arr) => arr,
                    Err(_) => continue,
                };
            if let Some(key) = decode_pipeline_key(slice)
                && seen.insert(key)
            {
                keys.push(key);
            }
        }
        let count = keys.len();
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        g.requested_keys = keys;
        count
    }

    fn get_shader(
        &self,
        key: ShaderKey,
        counters: &mut NativeFrameCounters,
    ) -> Arc<wgpu::ShaderModule> {
        {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            loop {
                if let Some(m) = g.shaders.get(&key) {
                    return m.clone();
                }
                if !g.in_flight_shaders.contains(&key) {
                    g.in_flight_shaders.insert(key);
                    break;
                }
                let wait_start = Instant::now();
                g = self.changed.wait(g).unwrap_or_else(|e| e.into_inner());
                counters.prewarm_waits += 1;
                counters.prewarm_wait_nanoseconds += wait_start.elapsed().as_nanos() as u64;
            }
        }
        struct InFlightShaderGuard<'a> {
            cache: &'a SharedPipelineCache,
            key: ShaderKey,
            armed: bool,
        }
        impl Drop for InFlightShaderGuard<'_> {
            fn drop(&mut self) {
                if self.armed {
                    let mut g = self.cache.inner.lock().unwrap_or_else(|e| e.into_inner());
                    g.in_flight_shaders.remove(&self.key);
                    self.cache.changed.notify_all();
                }
            }
        }
        let mut guard = InFlightShaderGuard {
            cache: self,
            key,
            armed: true,
        };
        let (label, source) = shader_source(key);
        let t0 = Instant::now();
        let module = Arc::new(self.create_shader_module(label, source));
        let elapsed = t0.elapsed().as_nanos() as u64;
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        g.in_flight_shaders.remove(&key);
        g.shaders.insert(key, module.clone());
        guard.armed = false;
        counters.shader_modules_created += 1;
        counters.shader_modules_total += 1;
        counters.shader_module_create_nanoseconds += elapsed;
        self.changed.notify_all();
        module
    }

    fn get_stage_shader(
        &self,
        stage_key: StageShaderKey,
        zero_initialize_workgroup_memory: bool,
        counters: &mut NativeFrameCounters,
    ) -> Arc<wgpu::ShaderModule> {
        let factory = {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if let Some(m) = g.stage_shaders.get(&stage_key) {
                return m.clone();
            }
            g.stage_shader_module_factory.clone()
        };
        if let Some(factory) = factory {
            let (label, wgsl_source) = shader_source(stage_key.shader);
            let request = StageShaderRequest {
                label,
                wgsl_source,
                stage: stage_key.stage,
                entry_point: stage_key.entry_point,
                fragment_entry_point: stage_key.fragment_entry_point,
                layout_kind: stage_key.layout,
                zero_initialize_workgroup_memory,
            };
            let t0 = Instant::now();
            if let Some(module) = factory(&self.device, &request) {
                let elapsed = t0.elapsed().as_nanos() as u64;
                let module = Arc::new(module);
                let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
                let cached = g
                    .stage_shaders
                    .entry(stage_key)
                    .or_insert_with(|| module.clone())
                    .clone();
                counters.shader_modules_created += 1;
                counters.shader_modules_total += 1;
                counters.shader_module_create_nanoseconds += elapsed;
                return cached;
            }
        }
        self.get_shader(stage_key.shader, counters)
    }

    pub(crate) fn get_render(
        &self,
        key: PipelineKey,
        counters: &mut NativeFrameCounters,
    ) -> wgpu::RenderPipeline {
        self.get_render_internal(key, counters, true)
    }

    fn get_render_internal(
        &self,
        key: PipelineKey,
        counters: &mut NativeFrameCounters,
        note_used: bool,
    ) -> wgpu::RenderPipeline {
        {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            loop {
                if let Some(p) = g.render_pipelines.get(&key).cloned() {
                    if note_used
                        && g.used_keys.len() < PIPELINE_RECORD_CAPACITY
                        && !g.used_keys.contains(&key)
                    {
                        g.used_keys.push(key);
                    }
                    return p;
                }
                if !g.in_flight_pipelines.contains(&key) {
                    g.in_flight_pipelines.insert(key);
                    break;
                }
                let wait_start = Instant::now();
                g = self.changed.wait(g).unwrap_or_else(|e| e.into_inner());
                counters.prewarm_waits += 1;
                counters.prewarm_wait_nanoseconds += wait_start.elapsed().as_nanos() as u64;
            }
        }
        struct InFlightPipelineGuard<'a> {
            cache: &'a SharedPipelineCache,
            key: PipelineKey,
            armed: bool,
        }
        impl Drop for InFlightPipelineGuard<'_> {
            fn drop(&mut self) {
                if self.armed {
                    let mut g = self.cache.inner.lock().unwrap_or_else(|e| e.into_inner());
                    g.in_flight_pipelines.remove(&self.key);
                    self.cache.changed.notify_all();
                }
            }
        }
        let mut guard = InFlightPipelineGuard {
            cache: self,
            key,
            armed: true,
        };
        let t0 = Instant::now();
        let pipeline = self.build_render_pipeline(key, counters);
        let elapsed = t0.elapsed().as_nanos() as u64;
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        g.in_flight_pipelines.remove(&key);
        g.render_pipelines.insert(key, pipeline.clone());
        guard.armed = false;
        if note_used && g.used_keys.len() < PIPELINE_RECORD_CAPACITY && !g.used_keys.contains(&key)
        {
            g.used_keys.push(key);
        }
        counters.render_pipelines_created += 1;
        counters.render_pipelines_total += 1;
        counters.pipeline_create_nanoseconds += elapsed;
        self.changed.notify_all();
        pipeline
    }

    pub(crate) fn get_compute(
        &self,
        key: PipelineKey,
        counters: &mut NativeFrameCounters,
    ) -> wgpu::ComputePipeline {
        self.get_compute_internal(key, counters, true)
    }

    fn get_compute_internal(
        &self,
        key: PipelineKey,
        counters: &mut NativeFrameCounters,
        note_used: bool,
    ) -> wgpu::ComputePipeline {
        {
            let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            loop {
                if let Some(p) = g.compute_pipelines.get(&key).cloned() {
                    if note_used
                        && g.used_keys.len() < PIPELINE_RECORD_CAPACITY
                        && !g.used_keys.contains(&key)
                    {
                        g.used_keys.push(key);
                    }
                    return p;
                }
                if !g.in_flight_pipelines.contains(&key) {
                    g.in_flight_pipelines.insert(key);
                    break;
                }
                let wait_start = Instant::now();
                g = self.changed.wait(g).unwrap_or_else(|e| e.into_inner());
                counters.prewarm_waits += 1;
                counters.prewarm_wait_nanoseconds += wait_start.elapsed().as_nanos() as u64;
            }
        }
        struct InFlightComputeGuard<'a> {
            cache: &'a SharedPipelineCache,
            key: PipelineKey,
            armed: bool,
        }
        impl Drop for InFlightComputeGuard<'_> {
            fn drop(&mut self) {
                if self.armed {
                    let mut g = self.cache.inner.lock().unwrap_or_else(|e| e.into_inner());
                    g.in_flight_pipelines.remove(&self.key);
                    self.cache.changed.notify_all();
                }
            }
        }
        let mut guard = InFlightComputeGuard {
            cache: self,
            key,
            armed: true,
        };
        let t0 = Instant::now();
        let pipeline = self.build_compute_pipeline(key, counters);
        let elapsed = t0.elapsed().as_nanos() as u64;
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        g.in_flight_pipelines.remove(&key);
        g.compute_pipelines.insert(key, pipeline.clone());
        guard.armed = false;
        if note_used && g.used_keys.len() < PIPELINE_RECORD_CAPACITY && !g.used_keys.contains(&key)
        {
            g.used_keys.push(key);
        }
        counters.compute_pipelines_created += 1;
        counters.compute_pipelines_total += 1;
        counters.pipeline_create_nanoseconds += elapsed;
        self.changed.notify_all();
        pipeline
    }

    fn build_compute_pipeline(
        &self,
        key: PipelineKey,
        counters: &mut NativeFrameCounters,
    ) -> wgpu::ComputePipeline {
        let (shader_key, layout_kind, layout, entry, label) = match key {
            PipelineKey::PathTiledSingle => (
                ShaderKey::PathRaster,
                EnginePipelineLayoutKind::PathCompute,
                &self.layouts.path_compute_pipeline,
                "cs_tiled_single_path",
                "ProGPU path tiled single",
            ),
            PipelineKey::PathTiledLinear => (
                ShaderKey::PathRaster,
                EnginePipelineLayoutKind::PathCompute,
                &self.layouts.path_compute_pipeline,
                "cs_tiled_linear_path",
                "ProGPU path tiled linear",
            ),
            PipelineKey::PathTiledCubic => (
                ShaderKey::PathRaster,
                EnginePipelineLayoutKind::PathCompute,
                &self.layouts.path_compute_pipeline,
                "cs_tiled_cubic_path",
                "ProGPU path tiled cubic",
            ),
            PipelineKey::GlyphRaster => (
                ShaderKey::GlyphRaster,
                EnginePipelineLayoutKind::GlyphCompute,
                &self.layouts.glyph_compute_pipeline,
                "cs_main",
                "ProGPU glyph raster",
            ),
            PipelineKey::BinaryGlyphHorizontal => (
                ShaderKey::BinaryGlyphRaster,
                EnginePipelineLayoutKind::BinaryGlyphCompute,
                &self.layouts.binary_glyph_compute_pipeline,
                "cs_binary_horizontal",
                "ProGPU binary glyph horizontal",
            ),
            PipelineKey::BinaryGlyphVertical => (
                ShaderKey::BinaryGlyphRaster,
                EnginePipelineLayoutKind::BinaryGlyphCompute,
                &self.layouts.binary_glyph_compute_pipeline,
                "cs_binary_vertical",
                "ProGPU binary glyph vertical",
            ),
            PipelineKey::BlurHorizontal => (
                ShaderKey::BlurHorizontal,
                EnginePipelineLayoutKind::BlurCompute,
                &self.layouts.blur_compute_pipeline,
                "main",
                "ProGPU blur horizontal",
            ),
            PipelineKey::BlurVertical => (
                ShaderKey::BlurVertical,
                EnginePipelineLayoutKind::BlurCompute,
                &self.layouts.blur_compute_pipeline,
                "main",
                "ProGPU blur vertical",
            ),
            PipelineKey::DropShadowCompose => (
                ShaderKey::DropShadowCompose,
                EnginePipelineLayoutKind::DropShadowCompute,
                &self.layouts.drop_shadow_compute_pipeline,
                "main",
                "ProGPU drop shadow compose",
            ),
            _ => unreachable!("non-compute key"),
        };
        let module = self.get_stage_shader(
            StageShaderKey {
                shader: shader_key,
                layout: layout_kind,
                stage: ShaderStageKind::Compute,
                entry_point: entry,
                fragment_entry_point: None,
            },
            false,
            counters,
        );
        let pipeline_cache = self.pipeline_cache();
        self.device
            .create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some(label),
                layout: Some(layout),
                module: &module,
                entry_point: Some(entry),
                // All internal ProGPU compute shaders explicitly initialize their workgroup memory
                // before reading (matching `wgpu-native`). Disabling naga's synthetic workgroup
                // zero-init loop avoids redundant barriers and works around MoltenVK/SPIRV-Cross
                // failing to declare `gl_WorkGroupSize` on Android Emulator `-gpu host`.
                compilation_options: wgpu::PipelineCompilationOptions {
                    zero_initialize_workgroup_memory: false,
                    ..Default::default()
                },
                cache: pipeline_cache.as_deref(),
            })
    }

    fn build_render_pipeline(
        &self,
        key: PipelineKey,
        counters: &mut NativeFrameCounters,
    ) -> wgpu::RenderPipeline {
        let alpha_blend = wgpu::BlendState {
            color: wgpu::BlendComponent {
                src_factor: wgpu::BlendFactor::SrcAlpha,
                dst_factor: wgpu::BlendFactor::OneMinusSrcAlpha,
                operation: wgpu::BlendOperation::Add,
            },
            alpha: wgpu::BlendComponent {
                src_factor: wgpu::BlendFactor::One,
                dst_factor: wgpu::BlendFactor::OneMinusSrcAlpha,
                operation: wgpu::BlendOperation::Add,
            },
        };
        let pipeline_cache = self.pipeline_cache();
        let premul_blend = wgpu::BlendState::PREMULTIPLIED_ALPHA_BLENDING;

        let vector_attrs = vector_vertex_attributes();
        let vector_buf_layout = wgpu::VertexBufferLayout {
            array_stride: size_of::<VectorVertex>() as u64,
            step_mode: wgpu::VertexStepMode::Vertex,
            attributes: &vector_attrs,
        };
        let vector_clip_attrs = vector_clip_vertex_attributes();
        let vector_clip_buf_layout = wgpu::VertexBufferLayout {
            array_stride: size_of::<VectorVertex>() as u64,
            step_mode: wgpu::VertexStepMode::Vertex,
            attributes: &vector_clip_attrs,
        };
        let monotone_area_attrs = [
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x4,
                offset: 0,
                shader_location: 0,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x4,
                offset: 16,
                shader_location: 1,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 32,
                shader_location: 2,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 36,
                shader_location: 3,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 40,
                shader_location: 4,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 44,
                shader_location: 5,
            },
        ];
        let monotone_area_layout = wgpu::VertexBufferLayout {
            array_stride: size_of::<GpuMonotoneAreaInstance>() as u64,
            step_mode: wgpu::VertexStepMode::Instance,
            attributes: &monotone_area_attrs,
        };
        let solid_box_attrs = [
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x4,
                offset: 0,
                shader_location: 0,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x4,
                offset: 16,
                shader_location: 1,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x4,
                offset: 32,
                shader_location: 2,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32x2,
                offset: 48,
                shader_location: 3,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 56,
                shader_location: 4,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 60,
                shader_location: 5,
            },
        ];
        let solid_box_layout = wgpu::VertexBufferLayout {
            array_stride: size_of::<GpuSolidBoxInstance>() as u64,
            step_mode: wgpu::VertexStepMode::Instance,
            attributes: &solid_box_attrs,
        };
        let stroke_attrs = [
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x4,
                offset: 0,
                shader_location: 0,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 16,
                shader_location: 1,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32,
                offset: 20,
                shader_location: 2,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 24,
                shader_location: 3,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 28,
                shader_location: 4,
            },
        ];
        let stroke_layout = wgpu::VertexBufferLayout {
            array_stride: size_of::<GpuStrokeInstance>() as u64,
            step_mode: wgpu::VertexStepMode::Instance,
            attributes: &stroke_attrs,
        };
        let upright_attrs = [
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x2,
                offset: 0,
                shader_location: 0,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 8,
                shader_location: 1,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 12,
                shader_location: 2,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 16,
                shader_location: 3,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 20,
                shader_location: 4,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 24,
                shader_location: 5,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 28,
                shader_location: 6,
            },
        ];
        let upright_layout = wgpu::VertexBufferLayout {
            array_stride: size_of::<GpuUprightGlyphInstance>() as u64,
            step_mode: wgpu::VertexStepMode::Instance,
            attributes: &upright_attrs,
        };
        let glyph_attrs = [
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x2,
                offset: 0,
                shader_location: 0,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x2,
                offset: 8,
                shader_location: 1,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x2,
                offset: 16,
                shader_location: 2,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x4,
                offset: 24,
                shader_location: 3,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x4,
                offset: 40,
                shader_location: 4,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x4,
                offset: 56,
                shader_location: 5,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x4,
                offset: 72,
                shader_location: 6,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32,
                offset: 88,
                shader_location: 7,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 92,
                shader_location: 8,
            },
        ];
        let glyph_clip_layout = wgpu::VertexBufferLayout {
            array_stride: size_of::<GpuGlyphInstance>() as u64,
            step_mode: wgpu::VertexStepMode::Instance,
            attributes: &glyph_attrs,
        };
        let glyph_legacy_layout = wgpu::VertexBufferLayout {
            array_stride: size_of::<GpuGlyphInstance>() as u64,
            step_mode: wgpu::VertexStepMode::Instance,
            attributes: &glyph_attrs[..8],
        };

        let mut make = |label: &str,
                        shader_key: ShaderKey,
                        layout_kind: EnginePipelineLayoutKind,
                        layout: &wgpu::PipelineLayout,
                        vs: &'static str,
                        fs: &'static str,
                        buffers: &[wgpu::VertexBufferLayout<'_>],
                        format: wgpu::TextureFormat,
                        blend: Option<wgpu::BlendState>| {
            let vs_module = self.get_stage_shader(
                StageShaderKey {
                    shader: shader_key,
                    layout: layout_kind,
                    stage: ShaderStageKind::Vertex,
                    entry_point: vs,
                    fragment_entry_point: Some(fs),
                },
                true,
                counters,
            );
            let fs_module = self.get_stage_shader(
                StageShaderKey {
                    shader: shader_key,
                    layout: layout_kind,
                    stage: ShaderStageKind::Fragment,
                    entry_point: fs,
                    fragment_entry_point: None,
                },
                true,
                counters,
            );
            let opt_buffers: [Option<wgpu::VertexBufferLayout<'_>>; 1] = match buffers.first() {
                Some(b) => [Some(b.clone())],
                None => [None],
            };
            let buf_slice = if buffers.is_empty() {
                &[][..]
            } else {
                &opt_buffers[..1]
            };
            self.device
                .create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                    label: Some(label),
                    layout: Some(layout),
                    vertex: wgpu::VertexState {
                        module: &vs_module,
                        entry_point: Some(vs),
                        compilation_options: Default::default(),
                        buffers: buf_slice,
                    },
                    primitive: wgpu::PrimitiveState {
                        topology: wgpu::PrimitiveTopology::TriangleList,
                        front_face: wgpu::FrontFace::Ccw,
                        cull_mode: None,
                        ..Default::default()
                    },
                    depth_stencil: None,
                    multisample: wgpu::MultisampleState::default(),
                    fragment: Some(wgpu::FragmentState {
                        module: &fs_module,
                        entry_point: Some(fs),
                        compilation_options: Default::default(),
                        targets: &[Some(wgpu::ColorTargetState {
                            format,
                            blend,
                            write_mask: wgpu::ColorWrites::ALL,
                        })],
                    }),
                    multiview_mask: None,
                    cache: pipeline_cache.as_deref(),
                })
        };

        match key {
            PipelineKey::SolidBoxAlpha(fmt) => make(
                "ProGPU solid box alpha",
                ShaderKey::NativeSolidBox,
                EnginePipelineLayoutKind::Fast,
                &self.layouts.fast_pipeline,
                "vs_main",
                "fs_main",
                &[solid_box_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::SolidBoxOpaque(fmt) => make(
                "ProGPU solid box opaque",
                ShaderKey::NativeSolidBox,
                EnginePipelineLayoutKind::Fast,
                &self.layouts.fast_pipeline,
                "vs_main",
                "fs_opaque",
                &[solid_box_layout],
                fmt,
                None,
            ),
            PipelineKey::Stroke(fmt) => make(
                "ProGPU stroke",
                ShaderKey::NativeStroke,
                EnginePipelineLayoutKind::Fast,
                &self.layouts.fast_pipeline,
                "vs_main",
                "fs_main",
                &[stroke_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::MonotoneArea(fmt) => make(
                "ProGPU monotone area",
                ShaderKey::NativeMonotoneArea,
                EnginePipelineLayoutKind::Fast,
                &self.layouts.fast_pipeline,
                "vs_main",
                "fs_main",
                &[monotone_area_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::TextUpright(fmt) => make(
                "ProGPU upright text",
                ShaderKey::NativeTextUpright,
                EnginePipelineLayoutKind::TextClip,
                &self.layouts.text_clip_pipeline,
                "vs_main",
                "fs_main",
                &[upright_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::TextClip(fmt) => make(
                "ProGPU clipped text",
                ShaderKey::NativeTextClip,
                EnginePipelineLayoutKind::TextClip,
                &self.layouts.text_clip_pipeline,
                "vs_main",
                "fs_main",
                &[glyph_clip_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::VectorSolidRect(fmt) => make(
                "ProGPU vector solid rect",
                ShaderKey::NativeVectorSolidRect,
                EnginePipelineLayoutKind::VectorSolidRect,
                &self.layouts.vector_solid_rect_pipeline,
                "vs_solid_rect",
                "fs_solid_rect_main_unmasked",
                &[vector_buf_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::VectorSolidBoxFamily(fmt) => make(
                "ProGPU vector solid box family",
                ShaderKey::NativeVectorSolidBoxFamily,
                EnginePipelineLayoutKind::VectorSolidBoxFamily,
                &self.layouts.vector_solid_box_family_pipeline,
                "vs_solid_box_family",
                "fs_solid_box_unmasked",
                &[vector_buf_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::VectorGradientBox(fmt) => make(
                "ProGPU vector gradient box",
                ShaderKey::NativeVectorGradientBox,
                EnginePipelineLayoutKind::VectorSolidBoxFamily,
                &self.layouts.vector_solid_box_family_pipeline,
                "vs_gradient_box",
                "fs_gradient_box_unmasked",
                &[vector_buf_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::VectorOpaqueFill(fmt) => make(
                "ProGPU vector opaque fill",
                ShaderKey::NativeVectorSolidBoxFamily,
                EnginePipelineLayoutKind::VectorSolidBoxFamily,
                &self.layouts.vector_solid_box_family_pipeline,
                "vs_solid_box_family",
                "fs_opaque_fill",
                &[vector_buf_layout],
                fmt,
                None,
            ),
            PipelineKey::TextureRetainedUnmasked(fmt) => make(
                "ProGPU texture retained unmasked",
                ShaderKey::NativeTextureRetainedUnmasked,
                EnginePipelineLayoutKind::TextureUnmasked,
                &self.layouts.texture_unmasked_pipeline,
                "vs_main",
                "fs_retained_image_unmasked",
                &[vector_buf_layout],
                fmt,
                Some(premul_blend),
            ),
            PipelineKey::TextureRetainedClip(fmt) => make(
                "ProGPU texture retained inline clipped",
                ShaderKey::NativeTextureRetainedClip,
                EnginePipelineLayoutKind::TextureClip,
                &self.layouts.texture_clip_pipeline,
                "vs_main",
                "fs_retained_image_inline_clipped",
                &[vector_clip_buf_layout],
                fmt,
                Some(premul_blend),
            ),
            PipelineKey::VectorUnmasked(fmt) => make(
                "ProGPU vector unmasked",
                ShaderKey::Vector,
                EnginePipelineLayoutKind::VectorUnmasked,
                &self.layouts.vector_unmasked_pipeline,
                "vs_main",
                "fs_main_unmasked",
                &[vector_buf_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::VectorMasked(fmt) => make(
                "ProGPU vector masked",
                ShaderKey::Vector,
                EnginePipelineLayoutKind::VectorMasked,
                &self.layouts.vector_masked_pipeline,
                "vs_main",
                "fs_main",
                &[vector_buf_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::VectorChain(fmt) => make(
                "ProGPU vector chain",
                ShaderKey::Vector,
                EnginePipelineLayoutKind::VectorChain,
                &self.layouts.vector_chain_pipeline,
                "vs_main",
                "fs_main_chain",
                &[vector_buf_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::TextUnmasked(fmt) => make(
                "ProGPU text unmasked",
                ShaderKey::Text,
                EnginePipelineLayoutKind::TextUnmasked,
                &self.layouts.text_unmasked_pipeline,
                "vs_main",
                "fs_main_unmasked",
                &[glyph_legacy_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::TextMasked(fmt) => make(
                "ProGPU text masked",
                ShaderKey::Text,
                EnginePipelineLayoutKind::TextMasked,
                &self.layouts.text_masked_pipeline,
                "vs_main",
                "fs_main",
                &[glyph_legacy_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::TextChain(fmt) => make(
                "ProGPU text chain",
                ShaderKey::Text,
                EnginePipelineLayoutKind::TextChain,
                &self.layouts.text_chain_pipeline,
                "vs_main",
                "fs_main_chain",
                &[glyph_legacy_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::TextureUnmasked(fmt) => make(
                "ProGPU texture unmasked",
                ShaderKey::Texture,
                EnginePipelineLayoutKind::TextureUnmasked,
                &self.layouts.texture_unmasked_pipeline,
                "vs_main",
                "fs_retained_image_unmasked",
                &[vector_buf_layout],
                fmt,
                Some(premul_blend),
            ),
            PipelineKey::TexturePremulUnmasked(fmt) => make(
                "ProGPU texture premul unmasked",
                ShaderKey::Texture,
                EnginePipelineLayoutKind::TextureUnmasked,
                &self.layouts.texture_unmasked_pipeline,
                "vs_main",
                "fs_retained_image_unmasked",
                &[vector_buf_layout],
                fmt,
                Some(premul_blend),
            ),
            PipelineKey::TexturePremulMasked(fmt) => make(
                "ProGPU texture premul masked",
                ShaderKey::Texture,
                EnginePipelineLayoutKind::TextureMasked,
                &self.layouts.texture_masked_pipeline,
                "vs_main",
                "fs_retained_image",
                &[vector_buf_layout],
                fmt,
                Some(premul_blend),
            ),
            PipelineKey::TexturePremulChain(fmt) => make(
                "ProGPU texture premul chain",
                ShaderKey::Texture,
                EnginePipelineLayoutKind::TextureChain,
                &self.layouts.texture_chain_pipeline,
                "vs_main",
                "fs_retained_image_chain",
                &[vector_buf_layout],
                fmt,
                Some(premul_blend),
            ),
            PipelineKey::TextureStraightMasked(fmt) => make(
                "ProGPU texture straight masked",
                ShaderKey::Texture,
                EnginePipelineLayoutKind::TextureMasked,
                &self.layouts.texture_masked_pipeline,
                "vs_main",
                "fs_retained_image",
                &[vector_buf_layout],
                fmt,
                Some(premul_blend),
            ),
            PipelineKey::TexturePerspectiveUnmasked(fmt) => make(
                "ProGPU texture perspective unmasked",
                ShaderKey::Texture,
                EnginePipelineLayoutKind::TextureUnmasked,
                &self.layouts.texture_unmasked_pipeline,
                "vs_main",
                "fs_retained_image_unmasked",
                &[vector_buf_layout],
                fmt,
                Some(premul_blend),
            ),
            PipelineKey::TexturePerspectiveMasked(fmt) => make(
                "ProGPU texture perspective masked",
                ShaderKey::Texture,
                EnginePipelineLayoutKind::TextureMasked,
                &self.layouts.texture_masked_pipeline,
                "vs_main",
                "fs_retained_image",
                &[vector_buf_layout],
                fmt,
                Some(premul_blend),
            ),
            PipelineKey::TargetClear(fmt) => make(
                "ProGPU target clear",
                ShaderKey::TargetClear,
                EnginePipelineLayoutKind::TargetClear,
                &self.layouts.target_clear_pipeline,
                "vs_target_clear",
                "fs_target_clear",
                &[],
                fmt,
                None,
            ),
            PipelineKey::GroupBlend {
                format,
                blend_mode,
                masked,
            } => {
                let blend = porter_duff_blend_state(blend_mode);
                let (layout_kind, layout, fs) = if masked {
                    (
                        EnginePipelineLayoutKind::TextureMasked,
                        &self.layouts.texture_masked_pipeline,
                        "fs_retained_image",
                    )
                } else {
                    (
                        EnginePipelineLayoutKind::TextureUnmasked,
                        &self.layouts.texture_unmasked_pipeline,
                        "fs_retained_image_unmasked",
                    )
                };
                make(
                    "ProGPU group blend",
                    ShaderKey::Texture,
                    layout_kind,
                    layout,
                    "vs_main",
                    fs,
                    &[vector_buf_layout],
                    format,
                    blend,
                )
            }
            PipelineKey::GroupBlendChain { format, blend_mode } => {
                let blend = porter_duff_blend_state(blend_mode);
                make(
                    "ProGPU group blend chain",
                    ShaderKey::Texture,
                    EnginePipelineLayoutKind::TextureChain,
                    &self.layouts.texture_chain_pipeline,
                    "vs_main",
                    "fs_retained_image_chain",
                    &[vector_buf_layout],
                    format,
                    blend,
                )
            }
            PipelineKey::AdvancedBlend(fmt) => make(
                "ProGPU advanced blend",
                ShaderKey::AdvancedBlend,
                EnginePipelineLayoutKind::AdvancedBlend,
                &self.layouts.advanced_blend_pipeline,
                "vs_main",
                "fs_main",
                &[],
                fmt,
                None,
            ),
            PipelineKey::PathScatter => make(
                "ProGPU path scatter",
                ShaderKey::NativePathScatter,
                EnginePipelineLayoutKind::PathScatter,
                &self.layouts.path_scatter_pipeline,
                "vs_scatter",
                "fs_scatter",
                &[],
                wgpu::TextureFormat::R8Unorm,
                None,
            ),
            _ => unreachable!("compute key passed to render builder"),
        }
    }
}

fn is_compute_key(key: PipelineKey) -> bool {
    matches!(
        key,
        PipelineKey::PathTiledSingle
            | PipelineKey::PathTiledLinear
            | PipelineKey::PathTiledCubic
            | PipelineKey::GlyphRaster
            | PipelineKey::BinaryGlyphHorizontal
            | PipelineKey::BinaryGlyphVertical
            | PipelineKey::BlurHorizontal
            | PipelineKey::BlurVertical
            | PipelineKey::DropShadowCompose
    )
}

fn shader_source(key: ShaderKey) -> (&'static str, &'static str) {
    match key {
        ShaderKey::NativeSolidBox => ("ProGPU NativeSolidBox.wgsl", shaders::NATIVE_SOLID_BOX),
        ShaderKey::NativeStroke => ("ProGPU NativeStroke.wgsl", shaders::NATIVE_STROKE),
        ShaderKey::NativeMonotoneArea => (
            "ProGPU NativeMonotoneArea.wgsl",
            shaders::NATIVE_MONOTONE_AREA,
        ),
        ShaderKey::NativeTextUpright => ("ProGPU TextUpright.wgsl", shaders::NATIVE_TEXT_UPRIGHT),
        ShaderKey::NativeTextClip => ("ProGPU NativeTextClip.wgsl", shaders::NATIVE_TEXT_CLIP),
        ShaderKey::NativeVectorSolidRect => (
            "ProGPU NativeVectorSolidRect.wgsl",
            shaders::NATIVE_VECTOR_SOLID_RECT,
        ),
        ShaderKey::NativeVectorSolidBoxFamily => (
            "ProGPU NativeVectorSolidBoxFamily.wgsl",
            shaders::NATIVE_VECTOR_SOLID_BOX_FAMILY,
        ),
        ShaderKey::NativeVectorGradientBox => (
            "ProGPU NativeVectorGradientBox.wgsl",
            shaders::NATIVE_VECTOR_GRADIENT_BOX,
        ),
        ShaderKey::NativeTextureRetainedUnmasked => (
            "ProGPU NativeTextureRetainedUnmasked.wgsl",
            shaders::NATIVE_TEXTURE_RETAINED_UNMASKED,
        ),
        ShaderKey::NativeTextureRetainedClip => (
            "ProGPU NativeTextureRetainedClip.wgsl",
            shaders::NATIVE_TEXTURE_RETAINED_CLIP,
        ),
        ShaderKey::NativePathScatter => (
            "ProGPU NativePathScatter.wgsl",
            shaders::NATIVE_PATH_SCATTER,
        ),
        ShaderKey::Vector => ("ProGPU Vector.wgsl", shaders::VECTOR),
        ShaderKey::Text => ("ProGPU Text.wgsl", shaders::TEXT),
        ShaderKey::Texture => ("ProGPU Texture.wgsl", shaders::TEXTURE),
        ShaderKey::TargetClear => ("ProGPU TargetClear.wgsl", shaders::TARGET_CLEAR),
        ShaderKey::GroupBlend => ("ProGPU GroupBlend.wgsl", shaders::GROUP_BLEND),
        ShaderKey::AdvancedBlend => ("ProGPU AdvancedBlend.wgsl", shaders::ADVANCED_BLEND),
        ShaderKey::PathRaster => ("ProGPU PathRasterizer.wgsl", shaders::PATH),
        ShaderKey::GlyphRaster => ("ProGPU GlyphRasterizer.wgsl", shaders::GLYPH),
        ShaderKey::BinaryGlyphRaster => {
            ("ProGPU BinaryGlyphRasterizer.wgsl", shaders::BINARY_GLYPH)
        }
        ShaderKey::BlurHorizontal => (
            "ProGPU GaussianBlurHorizontal.wgsl",
            shaders::BLUR_HORIZONTAL,
        ),
        ShaderKey::BlurVertical => ("ProGPU GaussianBlurVertical.wgsl", shaders::BLUR_VERTICAL),
        ShaderKey::DropShadowCompose => {
            ("ProGPU GroupDropShadowCompose.wgsl", shaders::DROP_SHADOW)
        }
    }
}

fn vector_vertex_attributes() -> [wgpu::VertexAttribute; 8] {
    [
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32x2,
            offset: 0,
            shader_location: 0,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32x4,
            offset: 8,
            shader_location: 1,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32x2,
            offset: 24,
            shader_location: 2,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32,
            offset: 32,
            shader_location: 3,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32x2,
            offset: 36,
            shader_location: 4,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32,
            offset: 44,
            shader_location: 5,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32,
            offset: 48,
            shader_location: 6,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32,
            offset: 52,
            shader_location: 7,
        },
    ]
}

fn vector_clip_vertex_attributes() -> [wgpu::VertexAttribute; 8] {
    [
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32x2,
            offset: 0,
            shader_location: 0,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32x4,
            offset: 8,
            shader_location: 1,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32x2,
            offset: 24,
            shader_location: 2,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32,
            offset: 32,
            shader_location: 3,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32x2,
            offset: 36,
            shader_location: 4,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32,
            offset: 44,
            shader_location: 5,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Float32,
            offset: 48,
            shader_location: 6,
        },
        wgpu::VertexAttribute {
            format: wgpu::VertexFormat::Uint32,
            offset: 52,
            shader_location: 7,
        },
    ]
}

/// Returns the hardware `BlendState` for fixed-function Porter-Duff blend modes.
/// Destination-aware modes (Multiply, Screen, Overlay, etc.) return `None` and use `AdvancedBlend`.
pub(crate) fn porter_duff_blend_state(blend_mode: u32) -> Option<wgpu::BlendState> {
    let c = |src, dst| wgpu::BlendComponent {
        src_factor: src,
        dst_factor: dst,
        operation: wgpu::BlendOperation::Add,
    };
    let same = |src, dst| {
        Some(wgpu::BlendState {
            color: c(src, dst),
            alpha: c(src, dst),
        })
    };
    match blend_mode {
        BLEND_SRC => Some(wgpu::BlendState::REPLACE),
        BLEND_DST => same(wgpu::BlendFactor::Zero, wgpu::BlendFactor::One),
        BLEND_SRC_OVER => Some(wgpu::BlendState::PREMULTIPLIED_ALPHA_BLENDING),
        BLEND_DST_OVER => same(wgpu::BlendFactor::OneMinusDstAlpha, wgpu::BlendFactor::One),
        BLEND_SRC_IN => same(wgpu::BlendFactor::DstAlpha, wgpu::BlendFactor::Zero),
        BLEND_DST_IN => same(wgpu::BlendFactor::Zero, wgpu::BlendFactor::SrcAlpha),
        BLEND_SRC_OUT => same(wgpu::BlendFactor::OneMinusDstAlpha, wgpu::BlendFactor::Zero),
        BLEND_DST_OUT => same(wgpu::BlendFactor::Zero, wgpu::BlendFactor::OneMinusSrcAlpha),
        BLEND_SRC_ATOP => same(
            wgpu::BlendFactor::DstAlpha,
            wgpu::BlendFactor::OneMinusSrcAlpha,
        ),
        BLEND_DST_ATOP => same(
            wgpu::BlendFactor::OneMinusDstAlpha,
            wgpu::BlendFactor::SrcAlpha,
        ),
        BLEND_XOR => same(
            wgpu::BlendFactor::OneMinusDstAlpha,
            wgpu::BlendFactor::OneMinusSrcAlpha,
        ),
        BLEND_PLUS => same(wgpu::BlendFactor::One, wgpu::BlendFactor::One),
        BLEND_CLEAR => same(wgpu::BlendFactor::Zero, wgpu::BlendFactor::Zero),
        BLEND_MODULATE => Some(wgpu::BlendState {
            color: c(wgpu::BlendFactor::Dst, wgpu::BlendFactor::Zero),
            alpha: c(wgpu::BlendFactor::DstAlpha, wgpu::BlendFactor::Zero),
        }),
        _ => None,
    }
}

/// Returns `true` if `blend_mode` requires destination sampling (`AdvancedBlend.wgsl`).
#[inline]
pub(crate) fn needs_advanced_blend(blend_mode: u32) -> bool {
    porter_duff_blend_state(blend_mode).is_none()
}

#[inline]
fn fnv_mix_u64(hash: u64, value: u64) -> u64 {
    hash ^ value
        .wrapping_add(0x9E37_79B9_7F4A_7C15)
        .wrapping_add(hash << 6)
        .wrapping_add(hash >> 2)
}

#[inline]
fn fnv_mix_str(mut hash: u64, text: &str) -> u64 {
    for &byte in text.as_bytes() {
        hash = (hash ^ u64::from(byte)).wrapping_mul(0x0100_0000_01B3);
    }
    fnv_mix_u64(hash, text.len() as u64)
}

fn encode_texture_format(format: wgpu::TextureFormat) -> u32 {
    match format {
        wgpu::TextureFormat::Rgba8Unorm => 1,
        wgpu::TextureFormat::Rgba8UnormSrgb => 2,
        wgpu::TextureFormat::Bgra8Unorm => 3,
        wgpu::TextureFormat::Bgra8UnormSrgb => 4,
        wgpu::TextureFormat::Rgba16Float => 5,
        wgpu::TextureFormat::R8Unorm => 6,
        _ => 0,
    }
}

fn decode_texture_format(code: u32) -> Option<wgpu::TextureFormat> {
    match code {
        1 => Some(wgpu::TextureFormat::Rgba8Unorm),
        2 => Some(wgpu::TextureFormat::Rgba8UnormSrgb),
        3 => Some(wgpu::TextureFormat::Bgra8Unorm),
        4 => Some(wgpu::TextureFormat::Bgra8UnormSrgb),
        5 => Some(wgpu::TextureFormat::Rgba16Float),
        6 => Some(wgpu::TextureFormat::R8Unorm),
        _ => None,
    }
}

fn key_matches_format(key: PipelineKey, format: wgpu::TextureFormat) -> bool {
    match key {
        PipelineKey::SolidBoxAlpha(f)
        | PipelineKey::SolidBoxOpaque(f)
        | PipelineKey::Stroke(f)
        | PipelineKey::MonotoneArea(f)
        | PipelineKey::TextUpright(f)
        | PipelineKey::TextClip(f)
        | PipelineKey::VectorSolidRect(f)
        | PipelineKey::VectorSolidBoxFamily(f)
        | PipelineKey::VectorGradientBox(f)
        | PipelineKey::VectorOpaqueFill(f)
        | PipelineKey::TextureRetainedUnmasked(f)
        | PipelineKey::TextureRetainedClip(f)
        | PipelineKey::VectorUnmasked(f)
        | PipelineKey::VectorMasked(f)
        | PipelineKey::VectorChain(f)
        | PipelineKey::TextUnmasked(f)
        | PipelineKey::TextMasked(f)
        | PipelineKey::TextChain(f)
        | PipelineKey::TextureUnmasked(f)
        | PipelineKey::TexturePremulUnmasked(f)
        | PipelineKey::TexturePremulMasked(f)
        | PipelineKey::TexturePremulChain(f)
        | PipelineKey::TextureStraightMasked(f)
        | PipelineKey::TexturePerspectiveUnmasked(f)
        | PipelineKey::TexturePerspectiveMasked(f)
        | PipelineKey::TargetClear(f)
        | PipelineKey::GroupBlend { format: f, .. }
        | PipelineKey::GroupBlendChain { format: f, .. }
        | PipelineKey::AdvancedBlend(f) => f == format,
        PipelineKey::PathScatter
        | PipelineKey::PathTiledSingle
        | PipelineKey::PathTiledLinear
        | PipelineKey::PathTiledCubic
        | PipelineKey::GlyphRaster
        | PipelineKey::BinaryGlyphHorizontal
        | PipelineKey::BinaryGlyphVertical
        | PipelineKey::BlurHorizontal
        | PipelineKey::BlurVertical
        | PipelineKey::DropShadowCompose => true,
    }
}

fn encode_pipeline_key(key: PipelineKey) -> [u8; PIPELINE_RECORD_KEY_BYTES] {
    let (tag, fmt, recipe): (u16, u32, u32) = match key {
        PipelineKey::SolidBoxAlpha(f) => (1, encode_texture_format(f), 0),
        PipelineKey::SolidBoxOpaque(f) => (2, encode_texture_format(f), 0),
        PipelineKey::Stroke(f) => (3, encode_texture_format(f), 0),
        PipelineKey::MonotoneArea(f) => (4, encode_texture_format(f), 0),
        PipelineKey::TextUpright(f) => (5, encode_texture_format(f), 0),
        PipelineKey::TextClip(f) => (6, encode_texture_format(f), 0),
        PipelineKey::VectorSolidRect(f) => (7, encode_texture_format(f), 0),
        PipelineKey::VectorSolidBoxFamily(f) => (8, encode_texture_format(f), 0),
        PipelineKey::VectorOpaqueFill(f) => (9, encode_texture_format(f), 0),
        PipelineKey::TextureRetainedUnmasked(f) => (10, encode_texture_format(f), 0),
        PipelineKey::TextureRetainedClip(f) => (11, encode_texture_format(f), 0),
        PipelineKey::VectorUnmasked(f) => (12, encode_texture_format(f), 0),
        PipelineKey::VectorMasked(f) => (13, encode_texture_format(f), 0),
        PipelineKey::VectorChain(f) => (14, encode_texture_format(f), 0),
        PipelineKey::TextUnmasked(f) => (15, encode_texture_format(f), 0),
        PipelineKey::TextMasked(f) => (16, encode_texture_format(f), 0),
        PipelineKey::TextChain(f) => (17, encode_texture_format(f), 0),
        PipelineKey::TextureUnmasked(f) => (18, encode_texture_format(f), 0),
        PipelineKey::TexturePremulUnmasked(f) => (19, encode_texture_format(f), 0),
        PipelineKey::TexturePremulMasked(f) => (20, encode_texture_format(f), 0),
        PipelineKey::TexturePremulChain(f) => (21, encode_texture_format(f), 0),
        PipelineKey::TextureStraightMasked(f) => (22, encode_texture_format(f), 0),
        PipelineKey::TexturePerspectiveUnmasked(f) => (23, encode_texture_format(f), 0),
        PipelineKey::TexturePerspectiveMasked(f) => (24, encode_texture_format(f), 0),
        PipelineKey::TargetClear(f) => (25, encode_texture_format(f), 0),
        PipelineKey::GroupBlend {
            format: f,
            blend_mode,
            masked,
        } => (
            26,
            encode_texture_format(f),
            (blend_mode & 0xFF) | if masked { 1 << 8 } else { 0 },
        ),
        PipelineKey::GroupBlendChain {
            format: f,
            blend_mode,
        } => (27, encode_texture_format(f), blend_mode & 0xFF),
        PipelineKey::AdvancedBlend(f) => (28, encode_texture_format(f), 0),
        PipelineKey::PathScatter => (29, 0, 0),
        PipelineKey::PathTiledSingle => (30, 0, 0),
        PipelineKey::PathTiledLinear => (31, 0, 0),
        PipelineKey::PathTiledCubic => (32, 0, 0),
        PipelineKey::GlyphRaster => (33, 0, 0),
        PipelineKey::BinaryGlyphHorizontal => (34, 0, 0),
        PipelineKey::BlurHorizontal => (35, 0, 0),
        PipelineKey::BlurVertical => (36, 0, 0),
        PipelineKey::DropShadowCompose => (37, 0, 0),
        PipelineKey::VectorGradientBox(f) => (38, encode_texture_format(f), 0),
        PipelineKey::BinaryGlyphVertical => (39, 0, 0),
    };
    let mut out = [0u8; PIPELINE_RECORD_KEY_BYTES];
    out[0..2].copy_from_slice(&tag.to_le_bytes());
    out[8..12].copy_from_slice(&fmt.to_le_bytes());
    out[12..16].copy_from_slice(&recipe.to_le_bytes());
    out
}

fn decode_pipeline_key(bytes: &[u8; PIPELINE_RECORD_KEY_BYTES]) -> Option<PipelineKey> {
    let tag = u16::from_le_bytes([bytes[0], bytes[1]]);
    let fmt_code = u32::from_le_bytes([bytes[8], bytes[9], bytes[10], bytes[11]]);
    let recipe = u32::from_le_bytes([bytes[12], bytes[13], bytes[14], bytes[15]]);
    let fmt = || decode_texture_format(fmt_code);
    match tag {
        1 => Some(PipelineKey::SolidBoxAlpha(fmt()?)),
        2 => Some(PipelineKey::SolidBoxOpaque(fmt()?)),
        3 => Some(PipelineKey::Stroke(fmt()?)),
        4 => Some(PipelineKey::MonotoneArea(fmt()?)),
        5 => Some(PipelineKey::TextUpright(fmt()?)),
        6 => Some(PipelineKey::TextClip(fmt()?)),
        7 => Some(PipelineKey::VectorSolidRect(fmt()?)),
        8 => Some(PipelineKey::VectorSolidBoxFamily(fmt()?)),
        9 => Some(PipelineKey::VectorOpaqueFill(fmt()?)),
        10 => Some(PipelineKey::TextureRetainedUnmasked(fmt()?)),
        11 => Some(PipelineKey::TextureRetainedClip(fmt()?)),
        12 => Some(PipelineKey::VectorUnmasked(fmt()?)),
        13 => Some(PipelineKey::VectorMasked(fmt()?)),
        14 => Some(PipelineKey::VectorChain(fmt()?)),
        15 => Some(PipelineKey::TextUnmasked(fmt()?)),
        16 => Some(PipelineKey::TextMasked(fmt()?)),
        17 => Some(PipelineKey::TextChain(fmt()?)),
        18 => Some(PipelineKey::TextureUnmasked(fmt()?)),
        19 => Some(PipelineKey::TexturePremulUnmasked(fmt()?)),
        20 => Some(PipelineKey::TexturePremulMasked(fmt()?)),
        21 => Some(PipelineKey::TexturePremulChain(fmt()?)),
        22 => Some(PipelineKey::TextureStraightMasked(fmt()?)),
        23 => Some(PipelineKey::TexturePerspectiveUnmasked(fmt()?)),
        24 => Some(PipelineKey::TexturePerspectiveMasked(fmt()?)),
        25 => Some(PipelineKey::TargetClear(fmt()?)),
        26 => Some(PipelineKey::GroupBlend {
            format: fmt()?,
            blend_mode: recipe & 0xFF,
            masked: (recipe & (1 << 8)) != 0,
        }),
        27 => Some(PipelineKey::GroupBlendChain {
            format: fmt()?,
            blend_mode: recipe & 0xFF,
        }),
        28 => Some(PipelineKey::AdvancedBlend(fmt()?)),
        29 => Some(PipelineKey::PathScatter),
        30 => Some(PipelineKey::PathTiledSingle),
        31 => Some(PipelineKey::PathTiledLinear),
        32 => Some(PipelineKey::PathTiledCubic),
        33 => Some(PipelineKey::GlyphRaster),
        34 => Some(PipelineKey::BinaryGlyphHorizontal),
        35 => Some(PipelineKey::BlurHorizontal),
        36 => Some(PipelineKey::BlurVertical),
        37 => Some(PipelineKey::DropShadowCompose),
        38 => Some(PipelineKey::VectorGradientBox(fmt()?)),
        39 => Some(PipelineKey::BinaryGlyphVertical),
        _ => None,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn pipeline_key_round_trips_gradient_box_and_binary_glyph_passes() {
        for key in [
            PipelineKey::VectorGradientBox(wgpu::TextureFormat::Rgba8Unorm),
            PipelineKey::VectorGradientBox(wgpu::TextureFormat::Bgra8Unorm),
            PipelineKey::BinaryGlyphHorizontal,
            PipelineKey::BinaryGlyphVertical,
        ] {
            let encoded = encode_pipeline_key(key);
            assert_eq!(decode_pipeline_key(&encoded), Some(key));
        }
    }

    #[test]
    #[ignore = "requires an actual GPU device"]
    fn all_compute_pipelines_including_binary_glyph_compile_without_error() {
        let instance = wgpu::Instance::new(wgpu::InstanceDescriptor::new_without_display_handle());
        let adapter = match pollster::block_on(
            instance.request_adapter(&wgpu::RequestAdapterOptions::default()),
        )
        .or_else(|_| {
            pollster::block_on(instance.request_adapter(&wgpu::RequestAdapterOptions {
                force_fallback_adapter: true,
                ..Default::default()
            }))
        }) {
            Ok(adapter) => adapter,
            Err(_) => return,
        };
        let (device, _queue) =
            pollster::block_on(adapter.request_device(&wgpu::DeviceDescriptor {
                required_limits: adapter.limits(),
                ..Default::default()
            }))
            .expect("device");
        let cache = SharedPipelineCache::new(&device);
        let mut counters = NativeFrameCounters::default();
        for key in [
            PipelineKey::PathTiledSingle,
            PipelineKey::PathTiledLinear,
            PipelineKey::PathTiledCubic,
            PipelineKey::GlyphRaster,
            PipelineKey::BinaryGlyphHorizontal,
            PipelineKey::BinaryGlyphVertical,
            PipelineKey::BlurHorizontal,
            PipelineKey::BlurVertical,
            PipelineKey::DropShadowCompose,
        ] {
            let _ = cache.get_compute(key, &mut counters);
        }
        assert_eq!(counters.compute_pipelines_total, 9);
    }
}
