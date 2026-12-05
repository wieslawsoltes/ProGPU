//! Shared device-level shader module and pipeline cache with lazy split WGSL modules,
//! pipeline record persistence, background prewarming, and frame counters.

use super::records::*;
use crate::{geometry::VectorVertex, native_scene::wire::constants::*, shaders};
use std::{
    collections::HashMap,
    num::NonZeroU64,
    sync::{Arc, Mutex},
    time::Instant,
};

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
    BinaryGlyphRaster,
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
                uniform_entry(2, f, size_of::<GpuMaskSamplingUniforms>() as u64),
            ],
        });
        let mask_chain_binding =
            device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("ProGPU analytic mask chain"),
                entries: &[
                    sampler_entry(0, f),
                    tex_entry(1, f, true),
                    uniform_entry(2, f, size_of::<GpuMaskSamplingUniforms>() as u64),
                    uniform_entry(3, f, size_of::<GpuMaskChainUniforms>() as u64),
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
                uniform_entry(0, c, size_of::<GpuGlyphUniforms>() as u64),
                storage_ro(1, c, size_of::<GpuGlyphRecord>() as u64),
                storage_ro(2, c, size_of::<GpuSegment>() as u64),
                storage_rw(3, c, 4),
            ],
        });
        let glyph_compute_pipeline = pl("ProGPU glyph compute", &[Some(&glyph_compute)]);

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
            blur_compute,
            blur_compute_pipeline,
            drop_shadow_compute,
            drop_shadow_compute_pipeline,
        }
    }
}

struct SharedPipelineInner {
    shaders: HashMap<ShaderKey, Arc<wgpu::ShaderModule>>,
    render_pipelines: HashMap<PipelineKey, wgpu::RenderPipeline>,
    compute_pipelines: HashMap<PipelineKey, wgpu::ComputePipeline>,
    used_keys: Vec<PipelineKey>,
    prewarm_status: NativePrewarmStatus,
}

/// Device-wide shared shader module and pipeline cache, safe to share across multi-band workers
/// and RGBA8/BGRA8 engines on the same `wgpu::Device`.
pub struct SharedPipelineCache {
    device: wgpu::Device,
    pub(crate) layouts: EngineLayouts,
    inner: Mutex<SharedPipelineInner>,
}

impl SharedPipelineCache {
    /// Creates a new shared pipeline store for `device`.
    #[allow(clippy::arc_with_non_send_sync)]
    pub fn new(device: &wgpu::Device) -> Arc<Self> {
        Arc::new(Self {
            device: device.clone(),
            layouts: EngineLayouts::new(device),
            inner: Mutex::new(SharedPipelineInner {
                shaders: HashMap::new(),
                render_pipelines: HashMap::new(),
                compute_pipelines: HashMap::new(),
                used_keys: Vec::new(),
                prewarm_status: NativePrewarmStatus::default(),
            }),
        })
    }

    /// Prewarms the common fast UI pipeline set for `format` synchronously or from a worker.
    pub fn prewarm_common(&self, format: wgpu::TextureFormat) -> NativePrewarmStatus {
        let start = Instant::now();
        let keys = [
            PipelineKey::SolidBoxAlpha(format),
            PipelineKey::SolidBoxOpaque(format),
            PipelineKey::Stroke(format),
            PipelineKey::MonotoneArea(format),
            PipelineKey::TextUpright(format),
            PipelineKey::TextClip(format),
            PipelineKey::TextureRetainedUnmasked(format),
            PipelineKey::TextureRetainedClip(format),
            PipelineKey::VectorUnmasked(format),
            PipelineKey::PathScatter,
            PipelineKey::PathTiledLinear,
            PipelineKey::PathTiledSingle,
            PipelineKey::GlyphRaster,
        ];
        let mut made = 0u64;
        let mut skipped = 0u64;
        let mut dummy = NativeFrameCounters::default();
        for key in keys {
            let existed = {
                let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
                g.render_pipelines.contains_key(&key) || g.compute_pipelines.contains_key(&key)
            };
            if existed {
                skipped += 1;
            } else {
                if is_compute_key(key) {
                    let _ = self.get_compute(key, &mut dummy);
                } else {
                    let _ = self.get_render(key, &mut dummy);
                }
                made += 1;
            }
        }
        let status = NativePrewarmStatus {
            running: false,
            queued: keys.len() as u64,
            made,
            skipped,
            nanoseconds: start.elapsed().as_nanos() as u64,
        };
        if let Ok(mut g) = self.inner.lock() {
            g.prewarm_status = status;
        }
        status
    }

    /// Returns the status of the last prewarm pass.
    pub fn prewarm_status(&self) -> NativePrewarmStatus {
        self.inner
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .prewarm_status
    }

    fn get_shader(
        &self,
        key: ShaderKey,
        counters: &mut NativeFrameCounters,
    ) -> Arc<wgpu::ShaderModule> {
        {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if let Some(m) = g.shaders.get(&key) {
                return m.clone();
            }
        }
        let (label, source) = shader_source(key);
        let t0 = Instant::now();
        let module = Arc::new(
            self.device
                .create_shader_module(wgpu::ShaderModuleDescriptor {
                    label: Some(label),
                    source: wgpu::ShaderSource::Wgsl(source.into()),
                }),
        );
        let elapsed = t0.elapsed().as_nanos() as u64;
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        if let Some(existing) = g.shaders.get(&key) {
            return existing.clone();
        }
        g.shaders.insert(key, module.clone());
        counters.shader_modules_created += 1;
        counters.shader_modules_total += 1;
        counters.shader_module_create_nanoseconds += elapsed;
        module
    }

    pub(crate) fn get_render(
        &self,
        key: PipelineKey,
        counters: &mut NativeFrameCounters,
    ) -> wgpu::RenderPipeline {
        {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if let Some(p) = g.render_pipelines.get(&key) {
                return p.clone();
            }
        }
        let t0 = Instant::now();
        let pipeline = self.build_render_pipeline(key, counters);
        let elapsed = t0.elapsed().as_nanos() as u64;
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        if let Some(existing) = g.render_pipelines.get(&key) {
            return existing.clone();
        }
        g.render_pipelines.insert(key, pipeline.clone());
        g.used_keys.push(key);
        counters.render_pipelines_created += 1;
        counters.render_pipelines_total += 1;
        counters.pipeline_create_nanoseconds += elapsed;
        pipeline
    }

    pub(crate) fn get_compute(
        &self,
        key: PipelineKey,
        counters: &mut NativeFrameCounters,
    ) -> wgpu::ComputePipeline {
        {
            let g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
            if let Some(p) = g.compute_pipelines.get(&key) {
                return p.clone();
            }
        }
        let t0 = Instant::now();
        let pipeline = self.build_compute_pipeline(key, counters);
        let elapsed = t0.elapsed().as_nanos() as u64;
        let mut g = self.inner.lock().unwrap_or_else(|e| e.into_inner());
        if let Some(existing) = g.compute_pipelines.get(&key) {
            return existing.clone();
        }
        g.compute_pipelines.insert(key, pipeline.clone());
        g.used_keys.push(key);
        counters.compute_pipelines_created += 1;
        counters.compute_pipelines_total += 1;
        counters.pipeline_create_nanoseconds += elapsed;
        pipeline
    }

    fn build_compute_pipeline(
        &self,
        key: PipelineKey,
        counters: &mut NativeFrameCounters,
    ) -> wgpu::ComputePipeline {
        let (shader_key, layout, entry, label) = match key {
            PipelineKey::PathTiledSingle => (
                ShaderKey::PathRaster,
                &self.layouts.path_compute_pipeline,
                "cs_tiled_single_path",
                "ProGPU path tiled single",
            ),
            PipelineKey::PathTiledLinear => (
                ShaderKey::PathRaster,
                &self.layouts.path_compute_pipeline,
                "cs_tiled_linear_path",
                "ProGPU path tiled linear",
            ),
            PipelineKey::PathTiledCubic => (
                ShaderKey::PathRaster,
                &self.layouts.path_compute_pipeline,
                "cs_tiled_cubic_path",
                "ProGPU path tiled cubic",
            ),
            PipelineKey::GlyphRaster => (
                ShaderKey::GlyphRaster,
                &self.layouts.glyph_compute_pipeline,
                "cs_main",
                "ProGPU glyph raster",
            ),
            PipelineKey::BinaryGlyphRaster => (
                ShaderKey::BinaryGlyphRaster,
                &self.layouts.glyph_compute_pipeline,
                "cs_main",
                "ProGPU binary glyph raster",
            ),
            PipelineKey::BlurHorizontal => (
                ShaderKey::BlurHorizontal,
                &self.layouts.blur_compute_pipeline,
                "main",
                "ProGPU blur horizontal",
            ),
            PipelineKey::BlurVertical => (
                ShaderKey::BlurVertical,
                &self.layouts.blur_compute_pipeline,
                "main",
                "ProGPU blur vertical",
            ),
            PipelineKey::DropShadowCompose => (
                ShaderKey::DropShadowCompose,
                &self.layouts.drop_shadow_compute_pipeline,
                "main",
                "ProGPU drop shadow compose",
            ),
            _ => unreachable!("non-compute key"),
        };
        let module = self.get_shader(shader_key, counters);
        self.device
            .create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some(label),
                layout: Some(layout),
                module: &module,
                entry_point: Some(entry),
                compilation_options: Default::default(),
                cache: None,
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
                format: wgpu::VertexFormat::Float32x3,
                offset: 48,
                shader_location: 3,
            },
            wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Uint32,
                offset: 60,
                shader_location: 4,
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
                        layout: &wgpu::PipelineLayout,
                        vs: &str,
                        fs: &str,
                        buffers: &[wgpu::VertexBufferLayout<'_>],
                        format: wgpu::TextureFormat,
                        blend: Option<wgpu::BlendState>| {
            let module = self.get_shader(shader_key, counters);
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
                        module: &module,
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
                        module: &module,
                        entry_point: Some(fs),
                        compilation_options: Default::default(),
                        targets: &[Some(wgpu::ColorTargetState {
                            format,
                            blend,
                            write_mask: wgpu::ColorWrites::ALL,
                        })],
                    }),
                    multiview_mask: None,
                    cache: None,
                })
        };

        match key {
            PipelineKey::SolidBoxAlpha(fmt) => make(
                "ProGPU solid box alpha",
                ShaderKey::NativeSolidBox,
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
                &self.layouts.vector_solid_box_family_pipeline,
                "vs_solid_box_family",
                "fs_solid_box_unmasked",
                &[vector_buf_layout],
                fmt,
                Some(alpha_blend),
            ),
            PipelineKey::VectorOpaqueFill(fmt) => make(
                "ProGPU vector opaque fill",
                ShaderKey::NativeVectorSolidBoxFamily,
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
                let (layout, fs) = if masked {
                    (&self.layouts.texture_masked_pipeline, "fs_retained_image")
                } else {
                    (
                        &self.layouts.texture_unmasked_pipeline,
                        "fs_retained_image_unmasked",
                    )
                };
                make(
                    "ProGPU group blend",
                    ShaderKey::Texture,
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
            | PipelineKey::BinaryGlyphRaster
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
