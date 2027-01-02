//! Live `wgpu` 31 GPU-driven multi-pass renderer for [`CadViewportScene`].
//!
//! Executes the exact same 6 canonical WGSL shader modules as the C#/.NET
//! `CadViewport3DExtensionPipeline`:
//! - `CadHiZBuild.wgsl` (compute depth copy + MSAA resolve + max-depth Hi-Z mip pyramid)
//! - `CadCullCompute.wgsl` (compute frustum, section-plane, and Hi-Z occlusion culling + indirect draw compaction)
//! - `CadPbrSurface.wgsl` (opaque PBR, depth-only prepass, stencil-parity solid section caps, and WBOIT accumulation)
//! - `CadOitComposite.wgsl` (Weighted Blended OIT single-sample & 4× MSAA fullscreen resolve)
//! - `CadWireframe.wgsl` (indexed storage-pulled anti-aliased barycentric wireframe)
//! - `CadEdgeHighlight.wgsl` (instanced CAD feature edges: visible, occluded dashed, selection halo)

use super::{
    CadAlphaMode, CadCullingMode, CadEdgeDisplayFlags, CadInstanceFlags, CadLightData,
    CadLightKind, CadSectionPlaneFlags, CadTextureImage, CadTransparencyMode, CadViewportScene,
    GpuCadBatchDrawInfoAligned, GpuCadCullStats, GpuCadDrawIndexedIndirect, GpuCadDrawIndirect,
    GpuCadFeatureEdge, GpuCadHiZLevelParamsAligned, GpuCadInstance, GpuCadMeshBatch,
    GpuCadPbrMaterial, GpuCadVertex, GpuCadViewportUniforms, extract_frustum_planes, mat4_identity,
    mat4_invert, mat4_mul, mat4_transpose, transform_aabb,
};
use crate::{Error, shaders};
use std::collections::HashMap;
use std::f32::consts::{PI, TAU};
use std::mem::size_of;
use std::sync::Arc;

const TEXTURE_TILE_SIZE: u32 = 256;
const TEXTURE_MIP_LEVELS: u32 = 9; // 256 -> 128 -> 64 -> 32 -> 16 -> 8 -> 4 -> 2 -> 1
const TEXTURE_ARRAY_LAYERS: u32 = 128;
const MAX_HIZ_MIPS: u32 = 12;
const UNIFORM_ALIGN: u32 = 256;

/// Frame execution report returned by [`CadViewport3DEngine::render_into_view`].
#[derive(Clone, Copy, Debug, Default)]
pub struct CadFrameReport {
    /// Width of the rendered frame in pixels.
    pub width: u32,
    /// Height of the rendered frame in pixels.
    pub height: u32,
    /// Effective MSAA sample count (`1` or `4`).
    pub sample_count: u32,
    /// Number of indirect draw commands submitted during this frame.
    pub indirect_draw_count: u32,
    /// Whether the Hi-Z occlusion culling stage was active.
    pub used_hiz_occlusion: bool,
    /// Whether the Weighted Blended OIT dual-MRT + composite pass ran.
    pub used_oit: bool,
    /// Whether stencil-parity solid section capping ran.
    pub used_section_cap: bool,
}

/// Rendered RGBA8 frame buffer and GPU culling counters returned by [`CadViewport3DEngine::render`].
#[derive(Clone, Debug)]
pub struct CadRenderOutput {
    /// Width of the rendered image in pixels.
    pub width: u32,
    /// Height of the rendered image in pixels.
    pub height: u32,
    /// Tightly packed RGBA8 pixel data (`width * height * 4` bytes).
    pub rgba: Vec<u8>,
    /// GPU-computed culling counters read back from `CadCullCompute.wgsl`.
    pub cull_stats: GpuCadCullStats,
    /// Number of indirect draw commands submitted during this frame.
    pub indirect_draw_count: u32,
    /// Whether the Hi-Z occlusion culling stage was active.
    pub used_hiz_occlusion: bool,
    /// Whether the Weighted Blended OIT dual-MRT + composite pass ran.
    pub used_oit: bool,
    /// Whether stencil-parity solid section capping ran.
    pub used_section_cap: bool,
}

impl CadRenderOutput {
    /// Samples the `[r, g, b, a]` byte tuple at pixel `(x, y)`.
    pub fn pixel(&self, x: u32, y: u32) -> [u8; 4] {
        let idx = ((y * self.width + x) * 4) as usize;
        [
            self.rgba[idx],
            self.rgba[idx + 1],
            self.rgba[idx + 2],
            self.rgba[idx + 3],
        ]
    }
}

struct CompiledBatch {
    mesh_index: usize,
    double_sided: bool,
    transparent_oit: bool,
    cast_section_cap: bool,
    first_index: u32,
    index_count: u32,
    base_vertex: i32,
    edge_offset: u32,
    edge_count: u32,
    first_visible_slot: u32,
    instance_capacity: u32,
}

struct CadPipelineSet {
    depth_only_cull_pipe: wgpu::RenderPipeline,
    depth_only_double_pipe: wgpu::RenderPipeline,
    opaque_cull_pipe: wgpu::RenderPipeline,
    opaque_double_pipe: wgpu::RenderPipeline,
    section_stencil_pipe: wgpu::RenderPipeline,
    section_cap_pipe: wgpu::RenderPipeline,
    oit_accum_cull_pipe: wgpu::RenderPipeline,
    oit_accum_double_pipe: wgpu::RenderPipeline,
    oit_composite_pipe: wgpu::RenderPipeline,
    alpha_blend_pipe: wgpu::RenderPipeline,
    wireframe_pipe: wgpu::RenderPipeline,
    edge_visible_pipe: wgpu::RenderPipeline,
    edge_occluded_pipe: wgpu::RenderPipeline,
    edge_highlight_xray_pipe: wgpu::RenderPipeline,
    edge_highlight_depth_pipe: wgpu::RenderPipeline,
}

/// GPU-driven Engineering CAD 3D & Scientific Viewport renderer backed by `wgpu` 31.
pub struct CadViewport3DEngine {
    device: Arc<wgpu::Device>,
    queue: Arc<wgpu::Queue>,

    pbr_mod: wgpu::ShaderModule,
    oit_mod: wgpu::ShaderModule,
    wire_mod: wgpu::ShaderModule,
    edge_mod: wgpu::ShaderModule,

    hiz_dst_bgl: wgpu::BindGroupLayout,
    hiz_src_depth_bgl: wgpu::BindGroupLayout,
    hiz_src_depth_msaa_bgl: wgpu::BindGroupLayout,
    hiz_src_mip_bgl: wgpu::BindGroupLayout,
    cull_bgl: wgpu::BindGroupLayout,
    surface_scene_bgl: wgpu::BindGroupLayout,
    batch_dyn_bgl: wgpu::BindGroupLayout,
    oit_comp_single_bgl: wgpu::BindGroupLayout,
    oit_comp_msaa_bgl: wgpu::BindGroupLayout,
    wireframe_bgl: wgpu::BindGroupLayout,
    edge_bgl: wgpu::BindGroupLayout,

    surface_pl: wgpu::PipelineLayout,
    oit_comp_single_pl: wgpu::PipelineLayout,
    oit_comp_msaa_pl: wgpu::PipelineLayout,
    wire_pl: wgpu::PipelineLayout,
    edge_pl: wgpu::PipelineLayout,

    hiz_copy_depth_pipe: wgpu::ComputePipeline,
    hiz_copy_depth_msaa_pipe: wgpu::ComputePipeline,
    hiz_downsample_pipe: wgpu::ComputePipeline,
    cull_reset_pipe: wgpu::ComputePipeline,
    cull_instances_pipe: wgpu::ComputePipeline,

    pipeline_sets: HashMap<(u32, wgpu::TextureFormat), CadPipelineSet>,

    tex_array: wgpu::Texture,
    tex_array_bg: wgpu::BindGroup,

    hiz_tex: Option<wgpu::Texture>,
    hiz_full_view: Option<wgpu::TextureView>,
    hiz_mip_views: Vec<wgpu::TextureView>,
    hiz_width: u32,
    hiz_height: u32,
    hiz_mip_count: u32,
    has_valid_hiz: bool,
}

impl CadViewport3DEngine {
    /// Creates a new [`CadViewport3DEngine`] and compiles all 6 canonical WGSL shaders on `device`.
    pub fn new(device: Arc<wgpu::Device>, queue: Arc<wgpu::Queue>) -> Result<Self, Error> {
        let hiz_mod = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("CadHiZBuild.wgsl"),
            source: wgpu::ShaderSource::Wgsl(shaders::CAD_HIZ_BUILD.into()),
        });
        let cull_mod = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("CadCullCompute.wgsl"),
            source: wgpu::ShaderSource::Wgsl(shaders::CAD_CULL_COMPUTE.into()),
        });
        let pbr_mod = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("CadPbrSurface.wgsl"),
            source: wgpu::ShaderSource::Wgsl(shaders::CAD_PBR_SURFACE.into()),
        });
        let oit_mod = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("CadOitComposite.wgsl"),
            source: wgpu::ShaderSource::Wgsl(shaders::CAD_OIT_COMPOSITE.into()),
        });
        let wire_mod = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("CadWireframe.wgsl"),
            source: wgpu::ShaderSource::Wgsl(shaders::CAD_WIREFRAME.into()),
        });
        let edge_mod = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("CadEdgeHighlight.wgsl"),
            source: wgpu::ShaderSource::Wgsl(shaders::CAD_EDGE_HIGHLIGHT.into()),
        });

        let hiz_dst_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("CAD Hi-Z Dst BGL"),
            entries: &[
                bgl_uniform(0, wgpu::ShaderStages::COMPUTE, true),
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::StorageTexture {
                        access: wgpu::StorageTextureAccess::WriteOnly,
                        format: wgpu::TextureFormat::R32Float,
                        view_dimension: wgpu::TextureViewDimension::D2,
                    },
                    count: None,
                },
            ],
        });

        let hiz_src_depth_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("CAD Hi-Z Src Depth BGL"),
            entries: &[wgpu::BindGroupLayoutEntry {
                binding: 0,
                visibility: wgpu::ShaderStages::COMPUTE,
                ty: wgpu::BindingType::Texture {
                    sample_type: wgpu::TextureSampleType::Depth,
                    view_dimension: wgpu::TextureViewDimension::D2,
                    multisampled: false,
                },
                count: None,
            }],
        });

        let hiz_src_depth_msaa_bgl =
            device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("CAD Hi-Z Src Depth MSAA BGL"),
                entries: &[wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Depth,
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: true,
                    },
                    count: None,
                }],
            });

        let hiz_src_mip_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("CAD Hi-Z Src Mip BGL"),
            entries: &[wgpu::BindGroupLayoutEntry {
                binding: 2,
                visibility: wgpu::ShaderStages::COMPUTE,
                ty: wgpu::BindingType::Texture {
                    sample_type: wgpu::TextureSampleType::Float { filterable: false },
                    view_dimension: wgpu::TextureViewDimension::D2,
                    multisampled: false,
                },
                count: None,
            }],
        });

        let cull_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("CAD Cull Compute BGL"),
            entries: &[
                bgl_uniform(0, wgpu::ShaderStages::COMPUTE, false),
                bgl_storage(1, wgpu::ShaderStages::COMPUTE, true),
                bgl_storage(2, wgpu::ShaderStages::COMPUTE, true),
                bgl_storage(3, wgpu::ShaderStages::COMPUTE, false),
                bgl_storage(4, wgpu::ShaderStages::COMPUTE, false),
                bgl_storage(5, wgpu::ShaderStages::COMPUTE, false),
                bgl_storage(6, wgpu::ShaderStages::COMPUTE, false),
                bgl_storage(7, wgpu::ShaderStages::COMPUTE, false),
                wgpu::BindGroupLayoutEntry {
                    binding: 8,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: false },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
            ],
        });

        let vf = wgpu::ShaderStages::VERTEX_FRAGMENT;
        let surface_scene_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("CAD Surface Scene BGL"),
            entries: &[
                bgl_uniform(0, vf, false),
                bgl_storage(1, vf, true),
                bgl_storage(2, vf, true),
                bgl_storage(3, vf, true),
                bgl_storage(4, vf, true),
            ],
        });

        let surface_tex_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("CAD Surface Texture Array BGL"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2Array,
                        multisampled: false,
                    },
                    count: None,
                },
            ],
        });

        let batch_dyn_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("CAD Dynamic Batch BGL"),
            entries: &[bgl_uniform(0, vf, true)],
        });

        let oit_comp_single_bgl =
            device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("CAD OIT Composite Single BGL"),
                entries: &[
                    wgpu::BindGroupLayoutEntry {
                        binding: 0,
                        visibility: wgpu::ShaderStages::FRAGMENT,
                        ty: wgpu::BindingType::Texture {
                            sample_type: wgpu::TextureSampleType::Float { filterable: true },
                            view_dimension: wgpu::TextureViewDimension::D2,
                            multisampled: false,
                        },
                        count: None,
                    },
                    wgpu::BindGroupLayoutEntry {
                        binding: 1,
                        visibility: wgpu::ShaderStages::FRAGMENT,
                        ty: wgpu::BindingType::Texture {
                            sample_type: wgpu::TextureSampleType::Float { filterable: true },
                            view_dimension: wgpu::TextureViewDimension::D2,
                            multisampled: false,
                        },
                        count: None,
                    },
                ],
            });

        let oit_comp_msaa_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("CAD OIT Composite MSAA BGL"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 2,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: false },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: true,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 3,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: false },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: true,
                    },
                    count: None,
                },
            ],
        });

        let wireframe_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("CAD Wireframe BGL"),
            entries: &[
                bgl_uniform(0, vf, false),
                bgl_storage(1, vf, true),
                bgl_storage(2, vf, true),
                bgl_storage(3, wgpu::ShaderStages::VERTEX, true),
                bgl_storage(4, wgpu::ShaderStages::VERTEX, true),
            ],
        });

        let edge_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("CAD Feature Edge BGL"),
            entries: &[
                bgl_uniform(0, vf, false),
                bgl_storage(1, vf, true),
                bgl_storage(2, vf, true),
                bgl_storage(3, wgpu::ShaderStages::VERTEX, true),
            ],
        });

        let hiz_copy_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("CAD Hi-Z Copy PL"),
            bind_group_layouts: &[Some(&hiz_dst_bgl), Some(&hiz_src_depth_bgl)],
            immediate_size: 0,
        });
        let hiz_copy_depth_pipe =
            device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some("CAD Hi-Z Copy Depth"),
                layout: Some(&hiz_copy_pl),
                module: &hiz_mod,
                entry_point: Some("cs_hiz_copy_depth"),
                compilation_options: Default::default(),
                cache: None,
            });

        let hiz_copy_msaa_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("CAD Hi-Z Copy MSAA PL"),
            bind_group_layouts: &[Some(&hiz_dst_bgl), Some(&hiz_src_depth_msaa_bgl)],
            immediate_size: 0,
        });
        let hiz_copy_depth_msaa_pipe =
            device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some("CAD Hi-Z Copy Depth MSAA"),
                layout: Some(&hiz_copy_msaa_pl),
                module: &hiz_mod,
                entry_point: Some("cs_hiz_copy_depth_msaa"),
                compilation_options: Default::default(),
                cache: None,
            });

        let hiz_down_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("CAD Hi-Z Downsample PL"),
            bind_group_layouts: &[Some(&hiz_dst_bgl), Some(&hiz_src_mip_bgl)],
            immediate_size: 0,
        });
        let hiz_downsample_pipe =
            device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some("CAD Hi-Z Downsample"),
                layout: Some(&hiz_down_pl),
                module: &hiz_mod,
                entry_point: Some("cs_hiz_downsample"),
                compilation_options: Default::default(),
                cache: None,
            });

        let cull_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("CAD Cull PL"),
            bind_group_layouts: &[Some(&cull_bgl)],
            immediate_size: 0,
        });
        let cull_reset_pipe = device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
            label: Some("CAD Cull Reset"),
            layout: Some(&cull_pl),
            module: &cull_mod,
            entry_point: Some("cs_reset_indirect"),
            compilation_options: Default::default(),
            cache: None,
        });
        let cull_instances_pipe =
            device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some("CAD Cull Instances"),
                layout: Some(&cull_pl),
                module: &cull_mod,
                entry_point: Some("cs_cull_instances"),
                compilation_options: Default::default(),
                cache: None,
            });

        let surface_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("CAD Surface PL"),
            bind_group_layouts: &[
                Some(&surface_scene_bgl),
                Some(&surface_tex_bgl),
                Some(&batch_dyn_bgl),
            ],
            immediate_size: 0,
        });
        let oit_comp_single_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("CAD WBOIT Composite Single PL"),
            bind_group_layouts: &[Some(&oit_comp_single_bgl)],
            immediate_size: 0,
        });
        let oit_comp_msaa_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("CAD WBOIT Composite MSAA PL"),
            bind_group_layouts: &[Some(&oit_comp_msaa_bgl)],
            immediate_size: 0,
        });
        let wire_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("CAD Wireframe PL"),
            bind_group_layouts: &[Some(&wireframe_bgl), Some(&batch_dyn_bgl)],
            immediate_size: 0,
        });
        let edge_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("CAD Edge PL"),
            bind_group_layouts: &[Some(&edge_bgl), Some(&batch_dyn_bgl)],
            immediate_size: 0,
        });

        let tex_array = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("CAD Bindless PBR Texture Array"),
            size: wgpu::Extent3d {
                width: TEXTURE_TILE_SIZE,
                height: TEXTURE_TILE_SIZE,
                depth_or_array_layers: TEXTURE_ARRAY_LAYERS,
            },
            mip_level_count: TEXTURE_MIP_LEVELS,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        write_solid_layer(&queue, &tex_array, 0, [255, 255, 255, 255]);
        write_solid_layer(&queue, &tex_array, 1, [128, 128, 255, 255]);

        let tex_array_view = tex_array.create_view(&wgpu::TextureViewDescriptor {
            dimension: Some(wgpu::TextureViewDimension::D2Array),
            array_layer_count: Some(TEXTURE_ARRAY_LAYERS),
            mip_level_count: Some(TEXTURE_MIP_LEVELS),
            ..Default::default()
        });
        let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("CAD Bindless PBR Sampler"),
            address_mode_u: wgpu::AddressMode::Repeat,
            address_mode_v: wgpu::AddressMode::Repeat,
            address_mode_w: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            mipmap_filter: wgpu::MipmapFilterMode::Linear,
            ..Default::default()
        });
        let tex_array_bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("CAD Surface Texture Array BG"),
            layout: &surface_tex_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::Sampler(&sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::TextureView(&tex_array_view),
                },
            ],
        });

        let mut engine = Self {
            device,
            queue,
            pbr_mod,
            oit_mod,
            wire_mod,
            edge_mod,
            hiz_dst_bgl,
            hiz_src_depth_bgl,
            hiz_src_depth_msaa_bgl,
            hiz_src_mip_bgl,
            cull_bgl,
            surface_scene_bgl,
            batch_dyn_bgl,
            oit_comp_single_bgl,
            oit_comp_msaa_bgl,
            wireframe_bgl,
            edge_bgl,
            surface_pl,
            oit_comp_single_pl,
            oit_comp_msaa_pl,
            wire_pl,
            edge_pl,
            hiz_copy_depth_pipe,
            hiz_copy_depth_msaa_pipe,
            hiz_downsample_pipe,
            cull_reset_pipe,
            cull_instances_pipe,
            pipeline_sets: HashMap::new(),
            tex_array,
            tex_array_bg,
            hiz_tex: None,
            hiz_full_view: None,
            hiz_mip_views: Vec::new(),
            hiz_width: 0,
            hiz_height: 0,
            hiz_mip_count: 0,
            has_valid_hiz: false,
        };
        engine.ensure_pipeline_set(1, wgpu::TextureFormat::Rgba8Unorm);
        Ok(engine)
    }

    /// Resets cached temporal Hi-Z depth state.
    pub fn reset_temporal_hiz(&mut self) {
        self.has_valid_hiz = false;
    }

    /// Renders `scene` directly into a caller-supplied `target_view` (such as a live swapchain
    /// surface texture view) without performing any CPU pixel or counter readback.
    pub fn render_into_view(
        &mut self,
        scene: &CadViewportScene,
        target_view: &wgpu::TextureView,
        target_format: wgpu::TextureFormat,
    ) -> Result<CadFrameReport, Error> {
        let (encoder, report, _stats_readback) =
            self.encode_scene(scene, target_view, target_format, false);
        self.queue.submit([encoder.finish()]);
        Ok(report)
    }

    /// Renders `scene` through the full multi-pass GPU-driven Engineering CAD pipeline and reads
    /// back the RGBA8 pixels and GPU culling telemetry counters.
    pub fn render(&mut self, scene: &CadViewportScene) -> Result<CadRenderOutput, Error> {
        let width = scene.width.max(1);
        let height = scene.height.max(1);
        let color_tex = self.device.create_texture(&wgpu::TextureDescriptor {
            label: Some("CAD Color Target"),
            size: wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::COPY_SRC,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let color_view = color_tex.create_view(&wgpu::TextureViewDescriptor::default());

        let (mut encoder, report, cull_stats_readback_buf) =
            self.encode_scene(scene, &color_view, wgpu::TextureFormat::Rgba8Unorm, true);

        // Readback RGBA8 color target
        let row_bytes = width * 4;
        let pitch = row_bytes.div_ceil(256) * 256;
        let pixel_readback_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("CAD Color Readback"),
            size: u64::from(pitch) * u64::from(height),
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });
        encoder.copy_texture_to_buffer(
            color_tex.as_image_copy(),
            wgpu::TexelCopyBufferInfo {
                buffer: &pixel_readback_buf,
                layout: wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(pitch),
                    rows_per_image: Some(height),
                },
            },
            color_tex.size(),
        );

        self.queue.submit([encoder.finish()]);

        let rgba = read_buffer_rows(&self.device, &pixel_readback_buf, width, height, pitch);
        let cull_stats: GpuCadCullStats = if let Some(ref stats_buf) = cull_stats_readback_buf {
            let stats_bytes = read_buffer_bytes(&self.device, stats_buf);
            if stats_bytes.len() == size_of::<GpuCadCullStats>() {
                *bytemuck::from_bytes(&stats_bytes)
            } else {
                GpuCadCullStats::default()
            }
        } else {
            GpuCadCullStats::default()
        };

        Ok(CadRenderOutput {
            width: report.width,
            height: report.height,
            rgba,
            cull_stats,
            indirect_draw_count: report.indirect_draw_count,
            used_hiz_occlusion: report.used_hiz_occlusion,
            used_oit: report.used_oit,
            used_section_cap: report.used_section_cap,
        })
    }

    fn ensure_pipeline_set(&mut self, sample_count: u32, color_format: wgpu::TextureFormat) {
        let key = (sample_count, color_format);
        if self.pipeline_sets.contains_key(&key) {
            return;
        }
        let set = build_pipeline_set(
            &self.device,
            &self.pbr_mod,
            &self.oit_mod,
            &self.wire_mod,
            &self.edge_mod,
            &self.surface_pl,
            &self.oit_comp_single_pl,
            &self.oit_comp_msaa_pl,
            &self.wire_pl,
            &self.edge_pl,
            sample_count,
            color_format,
        );
        self.pipeline_sets.insert(key, set);
    }

    fn encode_scene(
        &mut self,
        scene: &CadViewportScene,
        target_view: &wgpu::TextureView,
        target_format: wgpu::TextureFormat,
        record_stats_readback: bool,
    ) -> (wgpu::CommandEncoder, CadFrameReport, Option<wgpu::Buffer>) {
        let width = scene.width.max(1);
        let height = scene.height.max(1);
        let sample_count = if scene.sample_count == 4 { 4u32 } else { 1u32 };
        self.ensure_hiz_pyramid(width, height);
        self.ensure_pipeline_set(sample_count, target_format);

        // 1. Upload bindless textures (layers 2..127) with full box-filtered mipmap chains
        let mut tex_layers = Vec::with_capacity(scene.textures.len());
        for (i, tex) in scene.textures.iter().enumerate() {
            let layer = (2 + i) as u32;
            if layer < TEXTURE_ARRAY_LAYERS {
                upload_resampled_layer(&self.queue, &self.tex_array, layer, tex);
                tex_layers.push((layer as i32, tex.is_srgb));
            } else {
                tex_layers.push((0, tex.is_srgb));
            }
        }
        let map_tex = |opt: Option<usize>| -> i32 {
            opt.and_then(|idx| tex_layers.get(idx).map(|(l, _)| *l))
                .unwrap_or(-1)
        };

        // 2. Pack mega vertex, index, and feature edge buffers
        let mut mega_verts = Vec::<GpuCadVertex>::new();
        let mut mega_indices = Vec::<u32>::new();
        let mut mega_edges = Vec::<GpuCadFeatureEdge>::new();
        let mut mesh_v_off = Vec::with_capacity(scene.meshes.len());
        let mut mesh_i_off = Vec::with_capacity(scene.meshes.len());
        let mut mesh_e_off = Vec::with_capacity(scene.meshes.len());

        for mesh in &scene.meshes {
            mesh_v_off.push(mega_verts.len() as i32);
            mesh_i_off.push(mega_indices.len() as u32);
            mesh_e_off.push(mega_edges.len() as u32);
            mega_verts.extend_from_slice(&mesh.vertices);
            mega_indices.extend_from_slice(&mesh.indices);
            mega_edges.extend_from_slice(&mesh.feature_edges);
        }
        if mega_verts.is_empty() {
            mega_verts.push(GpuCadVertex::default());
        }
        if mega_indices.is_empty() {
            mega_indices.push(0);
        }
        if mega_edges.is_empty() {
            mega_edges.push(GpuCadFeatureEdge::default());
        }

        // 3. Pack bindless PBR material table matching CadPbrMaterial WGSL byte-for-byte
        let mut gpu_materials = Vec::with_capacity(scene.materials.len().max(1));
        let mut mat_double_sided = Vec::with_capacity(scene.materials.len().max(1));
        let mut mat_transparent = Vec::with_capacity(scene.materials.len().max(1));

        for mat in &scene.materials {
            let transmission = mat.transmission_factor.clamp(0.0, 1.0);
            let mut base_color = mat.base_color_factor;
            let mut alpha_mode = mat.alpha_mode;
            let double_sided = mat.double_sided || transmission > 0.001;
            if transmission > 0.001 {
                base_color[3] = (base_color[3] * (1.0 - transmission * 0.92)).clamp(0.06, 1.0);
                alpha_mode = CadAlphaMode::Blend;
            }

            let mut mflags = 0i32;
            if double_sided {
                mflags |= 1;
            }
            if mat.unlit {
                mflags |= 2;
            }
            if mat
                .base_color_texture
                .and_then(|i| tex_layers.get(i))
                .map(|(_, srgb)| *srgb)
                .unwrap_or(false)
            {
                mflags |= 4;
            }
            // Pack signed 16-bit occlusion UV rotation into upper 16 bits of material flags.
            let wrapped_occ = (mat.occlusion_uv.rotation + PI).rem_euclid(TAU) - PI;
            let packed_occ = (wrapped_occ * (32767.0 / PI))
                .round()
                .clamp(f32::from(i16::MIN), f32::from(i16::MAX))
                as i16;
            mflags |= i32::from(packed_occ) << 16;

            let uv_sets = (mat.base_color_uv.tex_coord & 1)
                | ((mat.metallic_roughness_uv.tex_coord & 1) << 2)
                | ((mat.normal_uv.tex_coord & 1) << 4)
                | ((mat.occlusion_uv.tex_coord & 1) << 6)
                | ((mat.emissive_uv.tex_coord & 1) << 8);

            gpu_materials.push(GpuCadPbrMaterial {
                base_color_factor: base_color,
                emissive_factor_strength: [
                    mat.emissive_factor[0],
                    mat.emissive_factor[1],
                    mat.emissive_factor[2],
                    mat.emissive_strength.max(0.0),
                ],
                pbr_params: [
                    mat.metallic_factor.clamp(0.0, 1.0),
                    mat.roughness_factor.clamp(0.04, 1.0),
                    mat.normal_scale,
                    mat.occlusion_strength.clamp(0.0, 1.0),
                ],
                extra_params: [
                    mat.alpha_cutoff.clamp(0.0, 1.0),
                    mat.ior.clamp(1.0, 3.0),
                    mat.clearcoat_factor.clamp(0.0, 1.0),
                    mat.clearcoat_roughness.clamp(0.04, 1.0),
                ],
                texture_layers0: [
                    map_tex(mat.base_color_texture),
                    map_tex(mat.metallic_roughness_texture),
                    map_tex(mat.normal_texture),
                    map_tex(mat.occlusion_texture),
                ],
                texture_layers1: [
                    map_tex(mat.emissive_texture),
                    alpha_mode as i32,
                    mflags,
                    uv_sets as i32,
                ],
                base_color_uv_transform: [
                    mat.base_color_uv.offset[0],
                    mat.base_color_uv.offset[1],
                    mat.base_color_uv.scale[0],
                    mat.base_color_uv.scale[1],
                ],
                mr_uv_transform: [
                    mat.metallic_roughness_uv.offset[0],
                    mat.metallic_roughness_uv.offset[1],
                    mat.metallic_roughness_uv.scale[0],
                    mat.metallic_roughness_uv.scale[1],
                ],
                normal_uv_transform: [
                    mat.normal_uv.offset[0],
                    mat.normal_uv.offset[1],
                    mat.normal_uv.scale[0],
                    mat.normal_uv.scale[1],
                ],
                occlusion_uv_transform: [
                    mat.occlusion_uv.offset[0],
                    mat.occlusion_uv.offset[1],
                    mat.occlusion_uv.scale[0],
                    mat.occlusion_uv.scale[1],
                ],
                emissive_uv_transform: [
                    mat.emissive_uv.offset[0],
                    mat.emissive_uv.offset[1],
                    mat.emissive_uv.scale[0],
                    mat.emissive_uv.scale[1],
                ],
                uv_rotations: [
                    mat.base_color_uv.rotation,
                    mat.metallic_roughness_uv.rotation,
                    mat.normal_uv.rotation,
                    mat.emissive_uv.rotation,
                ],
            });
            mat_double_sided.push(double_sided);
            mat_transparent.push(mat.is_transparent());
        }
        if gpu_materials.is_empty() {
            gpu_materials.push(GpuCadPbrMaterial {
                base_color_factor: [0.8, 0.8, 0.8, 1.0],
                pbr_params: [0.0, 0.5, 1.0, 1.0],
                extra_params: [0.5, 1.5, 0.0, 0.1],
                texture_layers0: [-1; 4],
                texture_layers1: [-1, 0, 0, 0],
                base_color_uv_transform: [0.0, 0.0, 1.0, 1.0],
                mr_uv_transform: [0.0, 0.0, 1.0, 1.0],
                normal_uv_transform: [0.0, 0.0, 1.0, 1.0],
                occlusion_uv_transform: [0.0, 0.0, 1.0, 1.0],
                emissive_uv_transform: [0.0, 0.0, 1.0, 1.0],
                uv_rotations: [0.0; 4],
                ..Default::default()
            });
            mat_double_sided.push(false);
            mat_transparent.push(false);
        }

        // 4. Pack lights (up to 16)
        let mut gpu_lights = Vec::new();
        if scene.lights.is_empty() {
            gpu_lights.push(
                CadLightData {
                    kind: CadLightKind::Ambient,
                    color: [1.0, 1.0, 1.0, 1.0],
                    intensity: 0.25,
                    physical_falloff: false,
                    position: [0.0; 3],
                    direction: [0.0, -1.0, 0.0],
                    range: f32::MAX,
                    constant_attenuation: 1.0,
                    linear_attenuation: 0.0,
                    quadratic_attenuation: 0.0,
                    inner_cone_cosine: 0.0,
                    outer_cone_cosine: 0.0,
                }
                .to_gpu(),
            );
            gpu_lights.push(
                CadLightData {
                    kind: CadLightKind::Directional,
                    color: [1.0, 0.98, 0.95, 1.0],
                    intensity: 2.2,
                    physical_falloff: false,
                    position: [0.0; 3],
                    direction: [-0.5, -1.0, 0.5],
                    range: f32::MAX,
                    constant_attenuation: 1.0,
                    linear_attenuation: 0.0,
                    quadratic_attenuation: 0.0,
                    inner_cone_cosine: 0.0,
                    outer_cone_cosine: 0.0,
                }
                .to_gpu(),
            );
        } else {
            for l in scene.lights.iter().take(16) {
                gpu_lights.push(l.to_gpu());
            }
        }

        // 5. Group instances into batches (with exact back-to-front depth sorting under SortedAlpha)
        let any_backface_hatch = scene.clipping_planes.iter().take(8).any(|p| {
            p.flags.contains(CadSectionPlaneFlags::ENABLED)
                && p.flags.contains(CadSectionPlaneFlags::BACKFACE_HATCH)
        });
        let sort_transparent = scene.transparency_mode == CadTransparencyMode::SortedAlpha;

        let mut ordered_indices: Vec<usize> = (0..scene.instances.len()).collect();
        if sort_transparent && ordered_indices.len() > 1 && !scene.meshes.is_empty() {
            let depths: Vec<f32> = scene
                .instances
                .iter()
                .map(|inst| {
                    let mesh_idx = inst.mesh_index.min(scene.meshes.len() - 1);
                    let mesh = &scene.meshes[mesh_idx];
                    let lc = [
                        (mesh.local_bounds_min[0] + mesh.local_bounds_max[0]) * 0.5,
                        (mesh.local_bounds_min[1] + mesh.local_bounds_max[1]) * 0.5,
                        (mesh.local_bounds_min[2] + mesh.local_bounds_max[2]) * 0.5,
                    ];
                    let m = inst.model;
                    let wx = lc[0] * m[0][0] + lc[1] * m[1][0] + lc[2] * m[2][0] + m[3][0];
                    let wy = lc[0] * m[0][1] + lc[1] * m[1][1] + lc[2] * m[2][1] + m[3][1];
                    let wz = lc[0] * m[0][2] + lc[1] * m[1][2] + lc[2] * m[2][2] + m[3][2];
                    let v = scene.view;
                    wx * v[0][2] + wy * v[1][2] + wz * v[2][2] + v[3][2]
                })
                .collect();
            ordered_indices.sort_by(|&a, &b| depths[a].total_cmp(&depths[b]));
        }

        let mut batches: Vec<CompiledBatch> = Vec::new();
        let mut batch_lookup: HashMap<(usize, bool, bool), usize> = HashMap::new();
        let mut gpu_instances = Vec::with_capacity(scene.instances.len().max(1));

        let mut has_opaque = false;
        let mut has_transparent = false;
        let mut has_occluders = false;
        let mut has_highlighted = false;
        let mut scene_min = [f32::INFINITY; 3];
        let mut scene_max = [f32::NEG_INFINITY; 3];

        for &orig_idx in &ordered_indices {
            if scene.meshes.is_empty() {
                break;
            }
            let inst = &scene.instances[orig_idx];
            let mesh_idx = inst.mesh_index.min(scene.meshes.len() - 1);
            let mat_idx = inst.material_index.min(gpu_materials.len() - 1);
            let mesh = &scene.meshes[mesh_idx];

            let is_transparent = mat_transparent[mat_idx]
                || inst.flags.contains(CadInstanceFlags::TRANSPARENT_OIT)
                || inst.tint_color[3] < 0.999;
            let is_double_sided = mesh.double_sided
                || mat_double_sided[mat_idx]
                || is_transparent
                || (any_backface_hatch && !inst.flags.contains(CadInstanceFlags::CLIP_EXEMPT));

            let batch_idx = if sort_transparent && is_transparent {
                // Keep each SortedAlpha transparent instance in its own depth-ordered batch so
                // parallel GPU compute compaction never permutes back-to-front blending order.
                let idx = batches.len();
                batches.push(CompiledBatch {
                    mesh_index: mesh_idx,
                    double_sided: is_double_sided,
                    transparent_oit: true,
                    cast_section_cap: mesh.cast_section_cap,
                    first_index: mesh_i_off[mesh_idx],
                    index_count: mesh.indices.len() as u32,
                    base_vertex: mesh_v_off[mesh_idx],
                    edge_offset: mesh_e_off[mesh_idx],
                    edge_count: mesh.feature_edges.len() as u32,
                    first_visible_slot: 0,
                    instance_capacity: 0,
                });
                idx
            } else {
                let key = (mesh_idx, is_double_sided, is_transparent);
                if let Some(&idx) = batch_lookup.get(&key) {
                    idx
                } else {
                    let idx = batches.len();
                    batch_lookup.insert(key, idx);
                    batches.push(CompiledBatch {
                        mesh_index: mesh_idx,
                        double_sided: is_double_sided,
                        transparent_oit: is_transparent,
                        cast_section_cap: mesh.cast_section_cap,
                        first_index: mesh_i_off[mesh_idx],
                        index_count: mesh.indices.len() as u32,
                        base_vertex: mesh_v_off[mesh_idx],
                        edge_offset: mesh_e_off[mesh_idx],
                        edge_count: mesh.feature_edges.len() as u32,
                        first_visible_slot: 0,
                        instance_capacity: 0,
                    });
                    idx
                }
            };

            batches[batch_idx].instance_capacity += 1;
            if is_transparent {
                has_transparent = true;
            } else {
                has_opaque = true;
            }
            if inst.flags.contains(CadInstanceFlags::OCCLUDER) {
                has_occluders = true;
            }
            if inst.flags.contains(CadInstanceFlags::SELECTED)
                || inst.flags.contains(CadInstanceFlags::HOVERED)
            {
                has_highlighted = true;
            }

            let (w_min, w_max) =
                transform_aabb(mesh.local_bounds_min, mesh.local_bounds_max, inst.model);
            let w_center = [
                (w_min[0] + w_max[0]) * 0.5,
                (w_min[1] + w_max[1]) * 0.5,
                (w_min[2] + w_max[2]) * 0.5,
            ];
            let w_extent = [
                (w_max[0] - w_min[0]) * 0.5,
                (w_max[1] - w_min[1]) * 0.5,
                (w_max[2] - w_min[2]) * 0.5,
            ];
            let w_radius =
                (w_extent[0] * w_extent[0] + w_extent[1] * w_extent[1] + w_extent[2] * w_extent[2])
                    .sqrt();

            for k in 0..3 {
                scene_min[k] = scene_min[k].min(w_min[k]);
                scene_max[k] = scene_max[k].max(w_max[k]);
            }

            let normal_transform = mat4_invert(inst.model)
                .map(mat4_transpose)
                .unwrap_or_else(mat4_identity);

            let mut eff_flags = inst.flags;
            if is_transparent {
                eff_flags = eff_flags | CadInstanceFlags::TRANSPARENT_OIT;
            }

            gpu_instances.push(GpuCadInstance {
                model_transform: inst.model,
                normal_transform,
                world_bounds_center_radius: [w_center[0], w_center[1], w_center[2], w_radius],
                world_bounds_extent: [w_extent[0], w_extent[1], w_extent[2], 1.0],
                tint_color: inst.tint_color,
                highlight_color: [
                    inst.highlight_color[0],
                    inst.highlight_color[1],
                    inst.highlight_color[2],
                    1.0,
                ],
                mesh_batch_index: batch_idx as u32,
                material_index: mat_idx as u32,
                flags: eff_flags.0,
                object_id: inst.object_id,
                clip_plane_mask: inst.clip_plane_mask,
                scalar_min: inst.scalar_min,
                scalar_max: inst.scalar_max,
                highlight_intensity: inst.highlight_intensity,
            });
        }

        let (scene_center, scene_radius) = if scene_min[0].is_finite() && scene_max[0].is_finite() {
            let c = [
                (scene_min[0] + scene_max[0]) * 0.5,
                (scene_min[1] + scene_max[1]) * 0.5,
                (scene_min[2] + scene_max[2]) * 0.5,
            ];
            let dx = scene_max[0] - scene_min[0];
            let dy = scene_max[1] - scene_min[1];
            let dz = scene_max[2] - scene_min[2];
            let r = ((dx * dx + dy * dy + dz * dz).sqrt() * 0.75).max(2.0);
            (c, r)
        } else {
            ([0.0; 3], 10.0)
        };

        let instance_count = scene.instances.len() as u32;
        if gpu_instances.is_empty() {
            gpu_instances.push(GpuCadInstance::default());
        }
        if batches.is_empty() {
            batches.push(CompiledBatch {
                mesh_index: 0,
                double_sided: false,
                transparent_oit: false,
                cast_section_cap: false,
                first_index: 0,
                index_count: 0,
                base_vertex: 0,
                edge_offset: 0,
                edge_count: 0,
                first_visible_slot: 0,
                instance_capacity: 1,
            });
        }

        let batch_count = batches.len();
        let verts_per_edge = if scene.edge_highlight_style.jitter_amount > 0.0 {
            18u32
        } else {
            6u32
        };

        let mut slot_cursor = 0u32;
        let mut gpu_batches = Vec::with_capacity(batch_count);
        let mut gpu_batch_draws = Vec::with_capacity(batch_count);
        let mut initial_indexed = Vec::with_capacity(batch_count);
        let mut initial_wire = Vec::with_capacity(batch_count);
        let mut initial_edge = Vec::with_capacity(batch_count);

        for (b, batch) in batches.iter_mut().enumerate() {
            batch.first_visible_slot = slot_cursor;
            slot_cursor += batch.instance_capacity;

            let (lmin, lmax, lrad) = if batch.mesh_index < scene.meshes.len() {
                let m = &scene.meshes[batch.mesh_index];
                (
                    m.local_bounds_min,
                    m.local_bounds_max,
                    m.local_bounding_radius,
                )
            } else {
                ([0.0; 3], [0.0; 3], 0.0)
            };

            let mut bflags = 0u32;
            if batch.transparent_oit {
                bflags |= 1;
            }
            if batch.double_sided {
                bflags |= 2;
            }
            if batch.edge_count > 0 {
                bflags |= 4;
            }
            if batch.cast_section_cap {
                bflags |= 8;
            }

            gpu_batches.push(GpuCadMeshBatch {
                first_index: batch.first_index,
                index_count: batch.index_count,
                base_vertex: batch.base_vertex,
                edge_offset: batch.edge_offset,
                edge_count: batch.edge_count,
                first_visible_slot: batch.first_visible_slot,
                instance_capacity: batch.instance_capacity,
                flags: bflags,
                local_bounds_min: [lmin[0], lmin[1], lmin[2], lrad],
                local_bounds_max: [lmax[0], lmax[1], lmax[2], 0.0],
            });
            gpu_batch_draws.push(GpuCadBatchDrawInfoAligned {
                batch_index: b as u32,
                first_visible_slot: batch.first_visible_slot,
                first_index: batch.first_index,
                base_vertex: batch.base_vertex,
                edge_offset: batch.edge_offset,
                edge_verts_per_edge: verts_per_edge,
                ..Default::default()
            });
            initial_indexed.push(GpuCadDrawIndexedIndirect {
                index_count: batch.index_count,
                instance_count: 0,
                first_index: batch.first_index,
                base_vertex: batch.base_vertex,
                first_instance: 0,
            });
            initial_wire.push(GpuCadDrawIndirect {
                vertex_count: batch.index_count,
                instance_count: 0,
                first_vertex: 0,
                first_instance: 0,
            });
            initial_edge.push(GpuCadDrawIndirect {
                vertex_count: batch.edge_count * verts_per_edge,
                instance_count: 0,
                first_vertex: 0,
                first_instance: 0,
            });
        }
        let total_visible_slots = slot_cursor.max(1);

        // 6. Build uniforms matching CadViewportUniforms WGSL byte-for-byte
        let vp = mat4_mul(scene.view, scene.projection);
        let inv_vp = mat4_invert(vp).unwrap_or_else(mat4_identity);
        let inv_view = mat4_invert(scene.view).unwrap_or_else(mat4_identity);
        let cam_pos = [inv_view[3][0], inv_view[3][1], inv_view[3][2]];
        let cam_fwd = super::normalize3(
            [-scene.view[0][2], -scene.view[1][2], -scene.view[2][2]],
            [0.0, 0.0, -1.0],
        );

        let use_single_frame_prepass = scene
            .culling_mode
            .contains(CadCullingMode::SINGLE_FRAME_DEPTH_PREPASS)
            && scene.culling_mode.contains(CadCullingMode::HIZ_OCCLUSION)
            && has_occluders;

        let use_hiz = scene.culling_mode.contains(CadCullingMode::HIZ_OCCLUSION)
            && (self.has_valid_hiz || use_single_frame_prepass);

        let mut base_cull_flags = 0u32;
        if scene.culling_mode.contains(CadCullingMode::FRUSTUM) {
            base_cull_flags |= 1;
        }
        if use_hiz {
            base_cull_flags |= 2;
        }
        if scene.culling_mode.contains(CadCullingMode::SECTION_BOUNDS)
            && !scene.clipping_planes.is_empty()
        {
            base_cull_flags |= 4;
        }

        let use_oit =
            has_transparent && scene.transparency_mode == CadTransparencyMode::WeightedBlendedOit;

        let mut render_flags = 0u32;
        if scene.scientific_options.tonemap_aces {
            render_flags |= 1;
        }
        if use_oit {
            render_flags |= 2;
        }
        if scene.wireframe_style.enabled {
            render_flags |= 4;
        }
        if scene.is_orthographic {
            render_flags |= 8;
        }

        let mut gpu_clips = [super::GpuCadClippingPlane::default(); 8];
        let mut stencil_cap_planes = Vec::new();
        for (i, cp) in scene.clipping_planes.iter().take(8).enumerate() {
            gpu_clips[i] = cp.to_gpu();
            if cp.flags.contains(CadSectionPlaneFlags::ENABLED)
                && cp.flags.contains(CadSectionPlaneFlags::STENCIL_CAP)
            {
                stencil_cap_planes.push(i as u32);
            }
        }

        let sci = &scene.scientific_options;
        let wf = &scene.wireframe_style;
        let ed = &scene.edge_highlight_style;
        let draft_dir = super::normalize3(sci.draft_pull_direction, [0.0, 1.0, 0.0]);

        let main_uniforms = GpuCadViewportUniforms {
            projection: scene.projection,
            view: scene.view,
            view_projection: vp,
            inverse_view_projection: inv_vp,
            camera_position_near: [cam_pos[0], cam_pos[1], cam_pos[2], scene.near_plane],
            camera_forward_far: [cam_fwd[0], cam_fwd[1], cam_fwd[2], scene.far_plane],
            viewport_params: [
                width as f32,
                height as f32,
                1.0 / width as f32,
                1.0 / height as f32,
            ],
            hiz_params: [
                if use_hiz { self.hiz_width as f32 } else { 0.0 },
                if use_hiz { self.hiz_height as f32 } else { 0.0 },
                if use_hiz {
                    self.hiz_mip_count as f32
                } else {
                    0.0
                },
                sci.hiz_depth_bias,
            ],
            cull_instance_count: instance_count,
            cull_batch_count: batch_count as u32,
            cull_flags: base_cull_flags,
            active_clip_plane_count: scene.clipping_planes.len().min(8) as u32,
            visualization_mode: scene.visualization_mode as u32,
            colormap: sci.colormap as u32,
            light_count: gpu_lights.len() as u32,
            render_flags,
            ambient_and_env: [
                sci.sky_color[0],
                sci.sky_color[1],
                sci.sky_color[2],
                sci.ibl_intensity,
            ],
            ground_and_exposure: [
                sci.ground_color[0],
                sci.ground_color[1],
                sci.ground_color[2],
                sci.exposure,
            ],
            wireframe_color: wf.color,
            wireframe_params: [
                wf.line_width,
                wf.depth_bias,
                wf.opacity,
                wf.highlight_width_multiplier,
            ],
            edge_visible_color: ed.visible_color,
            edge_occluded_color: ed.occluded_color,
            edge_options0: [
                ed.width,
                ed.crease_angle_degrees.to_radians().cos(),
                ed.occluded_dash_length,
                ed.occluded_gap_length,
            ],
            edge_options1: [
                ed.display.0 as f32,
                ed.extension_length,
                ed.jitter_amount,
                ed.highlight_width_multiplier,
            ],
            scientific_params: [
                sci.isoline_count,
                sci.isoline_width,
                sci.zebra_stripe_frequency,
                sci.draft_minimum_angle_degrees.to_radians(),
            ],
            draft_pull_direction: [
                draft_dir[0],
                draft_dir[1],
                draft_dir[2],
                sci.oit_depth_weight_scale,
            ],
            frustum_planes: extract_frustum_planes(vp),
            clip_planes: gpu_clips,
            section_cap_params: [
                stencil_cap_planes.first().copied().unwrap_or(0) as f32,
                scene_radius * 2.0,
                sci.section_rim_width,
                sci.section_rim_intensity,
            ],
            section_cap_origin: [scene_center[0], scene_center[1], scene_center[2], 0.0],
        };

        // 7. Create per-frame GPU buffers
        let vertex_buf = create_buf_init(
            &self.device,
            "CAD Mega Vertices",
            bytemuck::cast_slice(&mega_verts),
            wgpu::BufferUsages::VERTEX | wgpu::BufferUsages::STORAGE,
        );
        let index_buf = create_buf_init(
            &self.device,
            "CAD Mega Indices",
            bytemuck::cast_slice(&mega_indices),
            wgpu::BufferUsages::INDEX | wgpu::BufferUsages::STORAGE,
        );
        let edge_buf = create_buf_init(
            &self.device,
            "CAD Mega Edges",
            bytemuck::cast_slice(&mega_edges),
            wgpu::BufferUsages::STORAGE,
        );
        let material_buf = create_buf_init(
            &self.device,
            "CAD Materials",
            bytemuck::cast_slice(&gpu_materials),
            wgpu::BufferUsages::STORAGE,
        );
        let light_buf = create_buf_init(
            &self.device,
            "CAD Lights",
            bytemuck::cast_slice(&gpu_lights),
            wgpu::BufferUsages::STORAGE,
        );
        let batch_buf = create_buf_init(
            &self.device,
            "CAD Batches",
            bytemuck::cast_slice(&gpu_batches),
            wgpu::BufferUsages::STORAGE,
        );
        let instance_buf = create_buf_init(
            &self.device,
            "CAD Instances",
            bytemuck::cast_slice(&gpu_instances),
            wgpu::BufferUsages::STORAGE,
        );
        let batch_draw_buf = create_buf_init(
            &self.device,
            "CAD BatchDrawInfo",
            bytemuck::cast_slice(&gpu_batch_draws),
            wgpu::BufferUsages::UNIFORM,
        );
        let indexed_indirect_buf = create_buf_init(
            &self.device,
            "CAD Indexed Indirect",
            bytemuck::cast_slice(&initial_indexed),
            wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::INDIRECT,
        );
        let wireframe_indirect_buf = create_buf_init(
            &self.device,
            "CAD Wireframe Indirect",
            bytemuck::cast_slice(&initial_wire),
            wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::INDIRECT,
        );
        let edge_indirect_buf = create_buf_init(
            &self.device,
            "CAD Edge Indirect",
            bytemuck::cast_slice(&initial_edge),
            wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::INDIRECT,
        );

        let uniform_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("CAD Viewport Uniforms"),
            size: size_of::<GpuCadViewportUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let visible_ids_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("CAD Visible Instance IDs"),
            size: (total_visible_slots as usize * size_of::<u32>()) as u64,
            usage: wgpu::BufferUsages::STORAGE,
            mapped_at_creation: false,
        });
        let cull_stats_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("CAD Cull Stats"),
            size: size_of::<GpuCadCullStats>() as u64,
            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_SRC,
            mapped_at_creation: false,
        });
        let cull_stats_readback_buf = if record_stats_readback {
            Some(self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("CAD Cull Stats Readback"),
                size: size_of::<GpuCadCullStats>() as u64,
                usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
                mapped_at_creation: false,
            }))
        } else {
            None
        };

        // 8. Transient MSAA color, depth-stencil, and WBOIT targets
        let msaa_color_view = if sample_count == 4 {
            let msaa_tex = self.device.create_texture(&wgpu::TextureDescriptor {
                label: Some("CAD MSAA Color Target"),
                size: wgpu::Extent3d {
                    width,
                    height,
                    depth_or_array_layers: 1,
                },
                mip_level_count: 1,
                sample_count,
                dimension: wgpu::TextureDimension::D2,
                format: target_format,
                usage: wgpu::TextureUsages::RENDER_ATTACHMENT,
                view_formats: &[],
                texture_binding_view_dimension: None,
            });
            Some(msaa_tex.create_view(&wgpu::TextureViewDescriptor::default()))
        } else {
            None
        };

        let depth_tex = self.device.create_texture(&wgpu::TextureDescriptor {
            label: Some("CAD DepthStencil Target"),
            size: wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Depth24PlusStencil8,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::TEXTURE_BINDING,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let depth_full_view = depth_tex.create_view(&wgpu::TextureViewDescriptor::default());
        let depth_only_view = depth_tex.create_view(&wgpu::TextureViewDescriptor {
            aspect: wgpu::TextureAspect::DepthOnly,
            ..Default::default()
        });

        let (oit_accum_view, oit_reveal_view, oit_comp_bg) = if use_oit {
            let accum = self.device.create_texture(&wgpu::TextureDescriptor {
                label: Some("CAD WBOIT Accum"),
                size: wgpu::Extent3d {
                    width,
                    height,
                    depth_or_array_layers: 1,
                },
                mip_level_count: 1,
                sample_count,
                dimension: wgpu::TextureDimension::D2,
                format: wgpu::TextureFormat::Rgba16Float,
                usage: wgpu::TextureUsages::RENDER_ATTACHMENT
                    | wgpu::TextureUsages::TEXTURE_BINDING,
                view_formats: &[],
                texture_binding_view_dimension: None,
            });
            let reveal = self.device.create_texture(&wgpu::TextureDescriptor {
                label: Some("CAD WBOIT Reveal"),
                size: wgpu::Extent3d {
                    width,
                    height,
                    depth_or_array_layers: 1,
                },
                mip_level_count: 1,
                sample_count,
                dimension: wgpu::TextureDimension::D2,
                format: wgpu::TextureFormat::R16Float,
                usage: wgpu::TextureUsages::RENDER_ATTACHMENT
                    | wgpu::TextureUsages::TEXTURE_BINDING,
                view_formats: &[],
                texture_binding_view_dimension: None,
            });
            let av = accum.create_view(&wgpu::TextureViewDescriptor::default());
            let rv = reveal.create_view(&wgpu::TextureViewDescriptor::default());
            let bg = if sample_count == 4 {
                self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("CAD OIT Composite MSAA BG"),
                    layout: &self.oit_comp_msaa_bgl,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 2,
                            resource: wgpu::BindingResource::TextureView(&av),
                        },
                        wgpu::BindGroupEntry {
                            binding: 3,
                            resource: wgpu::BindingResource::TextureView(&rv),
                        },
                    ],
                })
            } else {
                self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("CAD OIT Composite Single BG"),
                    layout: &self.oit_comp_single_bgl,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(&av),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::TextureView(&rv),
                        },
                    ],
                })
            };
            (Some(av), Some(rv), Some(bg))
        } else {
            (None, None, None)
        };

        // 9. Bind groups
        let hiz_full_view = self.hiz_full_view.as_ref().unwrap();
        let cull_bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("CAD Cull BG"),
            layout: &self.cull_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: uniform_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: instance_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: batch_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: indexed_indirect_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 4,
                    resource: wireframe_indirect_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 5,
                    resource: edge_indirect_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 6,
                    resource: visible_ids_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 7,
                    resource: cull_stats_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 8,
                    resource: wgpu::BindingResource::TextureView(hiz_full_view),
                },
            ],
        });

        let surface_scene_bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("CAD Surface Scene BG"),
            layout: &self.surface_scene_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: uniform_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: instance_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: visible_ids_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: material_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 4,
                    resource: light_buf.as_entire_binding(),
                },
            ],
        });

        let batch_dyn_bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("CAD Batch Dyn BG"),
            layout: &self.batch_dyn_bgl,
            entries: &[wgpu::BindGroupEntry {
                binding: 0,
                resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                    buffer: &batch_draw_buf,
                    offset: 0,
                    size: std::num::NonZeroU64::new(32),
                }),
            }],
        });

        let wireframe_bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("CAD Wireframe BG"),
            layout: &self.wireframe_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: uniform_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: instance_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: visible_ids_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: vertex_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 4,
                    resource: index_buf.as_entire_binding(),
                },
            ],
        });

        let edge_bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("CAD Feature Edge BG"),
            layout: &self.edge_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: uniform_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: instance_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: visible_ids_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: edge_buf.as_entire_binding(),
                },
            ],
        });

        // Uniform staging slots: [prepass?, main, cap_0..cap_k]
        let mut uniform_slots = Vec::<GpuCadViewportUniforms>::new();
        let prepass_slot = if use_single_frame_prepass {
            let mut u = main_uniforms;
            u.cull_flags = (base_cull_flags & !2) | 8; // disable Hi-Z, enable OCCLUDERS_ONLY
            u.hiz_params = [0.0; 4];
            let idx = uniform_slots.len();
            uniform_slots.push(u);
            Some(idx)
        } else {
            None
        };
        let main_slot = uniform_slots.len();
        uniform_slots.push(main_uniforms);
        let mut cap_slots = Vec::with_capacity(stencil_cap_planes.len());
        for &plane_idx in &stencil_cap_planes {
            let mut u = main_uniforms;
            u.section_cap_params[0] = plane_idx as f32;
            cap_slots.push(uniform_slots.len());
            uniform_slots.push(u);
        }
        let uniform_staging_buf = create_buf_init(
            &self.device,
            "CAD Uniform Staging",
            bytemuck::cast_slice(&uniform_slots),
            wgpu::BufferUsages::COPY_SRC,
        );

        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("CAD Viewport3D Encoder"),
            });
        let u_size = size_of::<GpuCadViewportUniforms>() as u64;
        let mut indirect_draws = 0u32;

        let pipes = self
            .pipeline_sets
            .get(&(sample_count, target_format))
            .expect("pipeline set ensured");

        let make_color_att = |load: wgpu::LoadOp<wgpu::Color>,
                              resolve_now: bool|
         -> wgpu::RenderPassColorAttachment<'_> {
            match msaa_color_view.as_ref() {
                Some(mv) => wgpu::RenderPassColorAttachment {
                    view: mv,
                    depth_slice: None,
                    resolve_target: if resolve_now { Some(target_view) } else { None },
                    ops: wgpu::Operations {
                        load,
                        store: wgpu::StoreOp::Store,
                    },
                },
                None => wgpu::RenderPassColorAttachment {
                    view: target_view,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load,
                        store: wgpu::StoreOp::Store,
                    },
                },
            }
        };

        // Pass 0 (Optional): Single-frame occluder depth prepass + Hi-Z pyramid
        if let Some(pslot) = prepass_slot {
            encoder.copy_buffer_to_buffer(
                &uniform_staging_buf,
                pslot as u64 * u_size,
                &uniform_buf,
                0,
                u_size,
            );
            self.encode_cull_pass(&mut encoder, &cull_bg, batch_count as u32, instance_count);
            {
                let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("CAD Occluder Depth Prepass"),
                    color_attachments: &[],
                    depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                        view: &depth_full_view,
                        depth_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Clear(1.0),
                            store: wgpu::StoreOp::Store,
                        }),
                        stencil_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Clear(0),
                            store: wgpu::StoreOp::Store,
                        }),
                    }),
                    ..Default::default()
                });
                rpass.set_bind_group(0, &surface_scene_bg, &[]);
                rpass.set_bind_group(1, &self.tex_array_bg, &[]);
                rpass.set_vertex_buffer(0, vertex_buf.slice(..));
                rpass.set_index_buffer(index_buf.slice(..), wgpu::IndexFormat::Uint32);
                for (b, batch) in batches.iter().enumerate() {
                    if batch.transparent_oit || batch.index_count == 0 {
                        continue;
                    }
                    rpass.set_pipeline(if batch.double_sided {
                        &pipes.depth_only_double_pipe
                    } else {
                        &pipes.depth_only_cull_pipe
                    });
                    rpass.set_bind_group(2, &batch_dyn_bg, &[b as u32 * UNIFORM_ALIGN]);
                    rpass.draw_indexed_indirect(
                        &indexed_indirect_buf,
                        (b * size_of::<GpuCadDrawIndexedIndirect>()) as u64,
                    );
                    indirect_draws += 1;
                }
            }
            self.encode_hiz_build(&mut encoder, &depth_only_view, width, height, sample_count);
            self.has_valid_hiz = true;
        }

        // Pass 1: Main GPU compute culling + indirect compaction
        encoder.copy_buffer_to_buffer(
            &uniform_staging_buf,
            main_slot as u64 * u_size,
            &uniform_buf,
            0,
            u_size,
        );
        self.encode_cull_pass(&mut encoder, &cull_bg, batch_count as u32, instance_count);
        if let Some(ref stats_rb) = cull_stats_readback_buf {
            encoder.copy_buffer_to_buffer(
                &cull_stats_buf,
                0,
                stats_rb,
                0,
                size_of::<GpuCadCullStats>() as u64,
            );
        }

        let pipes = self
            .pipeline_sets
            .get(&(sample_count, target_format))
            .expect("pipeline set ensured");

        let has_cap_work = has_opaque && !cap_slots.is_empty();
        let has_sorted_alpha = has_transparent && !use_oit;
        let draw_wire = scene.wireframe_style.enabled;
        let draw_edges = scene.edge_highlight_style.display != CadEdgeDisplayFlags::NONE;
        let has_overlays = draw_wire || draw_edges;
        let overlay_on_msaa = has_overlays && (sample_count == 4 || !use_oit);

        let resolve_on_main = !has_cap_work && !has_sorted_alpha && !overlay_on_msaa;

        // Pass 2: Main opaque PBR surface pass (indirect instanced)
        {
            let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("CAD Main Opaque Pass"),
                color_attachments: &[Some(make_color_att(
                    wgpu::LoadOp::Clear(wgpu::Color {
                        r: f64::from(scene.clear_color[0]),
                        g: f64::from(scene.clear_color[1]),
                        b: f64::from(scene.clear_color[2]),
                        a: f64::from(scene.clear_color[3]),
                    }),
                    resolve_on_main,
                ))],
                depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                    view: &depth_full_view,
                    depth_ops: Some(wgpu::Operations {
                        load: wgpu::LoadOp::Clear(1.0),
                        store: wgpu::StoreOp::Store,
                    }),
                    stencil_ops: Some(wgpu::Operations {
                        load: wgpu::LoadOp::Clear(0),
                        store: wgpu::StoreOp::Store,
                    }),
                }),
                ..Default::default()
            });
            if has_opaque {
                rpass.set_bind_group(0, &surface_scene_bg, &[]);
                rpass.set_bind_group(1, &self.tex_array_bg, &[]);
                rpass.set_vertex_buffer(0, vertex_buf.slice(..));
                rpass.set_index_buffer(index_buf.slice(..), wgpu::IndexFormat::Uint32);
                for (b, batch) in batches.iter().enumerate() {
                    if batch.transparent_oit || batch.index_count == 0 {
                        continue;
                    }
                    rpass.set_pipeline(if batch.double_sided {
                        &pipes.opaque_double_pipe
                    } else {
                        &pipes.opaque_cull_pipe
                    });
                    rpass.set_bind_group(2, &batch_dyn_bg, &[b as u32 * UNIFORM_ALIGN]);
                    rpass.draw_indexed_indirect(
                        &indexed_indirect_buf,
                        (b * size_of::<GpuCadDrawIndexedIndirect>()) as u64,
                    );
                    indirect_draws += 1;
                }
            }
        }

        // Pass 3 (Optional): Analytic stencil-parity solid section capping
        if has_cap_work {
            for (c_idx, &cslot) in cap_slots.iter().enumerate() {
                encoder.copy_buffer_to_buffer(
                    &uniform_staging_buf,
                    cslot as u64 * u_size,
                    &uniform_buf,
                    0,
                    u_size,
                );
                let is_last_cap = c_idx + 1 == cap_slots.len();
                let resolve_here = is_last_cap && !has_sorted_alpha && !overlay_on_msaa;
                let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("CAD Section Stencil Cap Pass"),
                    color_attachments: &[Some(make_color_att(wgpu::LoadOp::Load, resolve_here))],
                    depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                        view: &depth_full_view,
                        depth_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        }),
                        stencil_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Clear(0),
                            store: wgpu::StoreOp::Store,
                        }),
                    }),
                    ..Default::default()
                });
                rpass.set_pipeline(&pipes.section_stencil_pipe);
                rpass.set_bind_group(0, &surface_scene_bg, &[]);
                rpass.set_bind_group(1, &self.tex_array_bg, &[]);
                rpass.set_vertex_buffer(0, vertex_buf.slice(..));
                rpass.set_index_buffer(index_buf.slice(..), wgpu::IndexFormat::Uint32);
                for (b, batch) in batches.iter().enumerate() {
                    if batch.transparent_oit || !batch.cast_section_cap || batch.index_count == 0 {
                        continue;
                    }
                    rpass.set_bind_group(2, &batch_dyn_bg, &[b as u32 * UNIFORM_ALIGN]);
                    rpass.draw_indexed_indirect(
                        &indexed_indirect_buf,
                        (b * size_of::<GpuCadDrawIndexedIndirect>()) as u64,
                    );
                    indirect_draws += 1;
                }
                rpass.set_pipeline(&pipes.section_cap_pipe);
                rpass.set_stencil_reference(0);
                rpass.set_bind_group(2, &batch_dyn_bg, &[0]);
                rpass.draw(0..6, 0..1);
            }
            encoder.copy_buffer_to_buffer(
                &uniform_staging_buf,
                main_slot as u64 * u_size,
                &uniform_buf,
                0,
                u_size,
            );
        }

        // Pass 4a (Optional): Depth-sorted alpha-blended transparency
        if has_sorted_alpha {
            let resolve_here = !overlay_on_msaa;
            let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("CAD Sorted Alpha Pass"),
                color_attachments: &[Some(make_color_att(wgpu::LoadOp::Load, resolve_here))],
                depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                    view: &depth_full_view,
                    depth_ops: Some(wgpu::Operations {
                        load: wgpu::LoadOp::Load,
                        store: wgpu::StoreOp::Store,
                    }),
                    stencil_ops: Some(wgpu::Operations {
                        load: wgpu::LoadOp::Load,
                        store: wgpu::StoreOp::Store,
                    }),
                }),
                ..Default::default()
            });
            rpass.set_pipeline(&pipes.alpha_blend_pipe);
            rpass.set_bind_group(0, &surface_scene_bg, &[]);
            rpass.set_bind_group(1, &self.tex_array_bg, &[]);
            rpass.set_vertex_buffer(0, vertex_buf.slice(..));
            rpass.set_index_buffer(index_buf.slice(..), wgpu::IndexFormat::Uint32);
            for (b, batch) in batches.iter().enumerate() {
                if !batch.transparent_oit || batch.index_count == 0 {
                    continue;
                }
                rpass.set_bind_group(2, &batch_dyn_bg, &[b as u32 * UNIFORM_ALIGN]);
                rpass.draw_indexed_indirect(
                    &indexed_indirect_buf,
                    (b * size_of::<GpuCadDrawIndexedIndirect>()) as u64,
                );
                indirect_draws += 1;
            }
        }

        // Helper closure to record wireframe + feature edge passes
        let encode_overlays = |rpass: &mut wgpu::RenderPass<'_>, indirect_draws: &mut u32| {
            if draw_wire {
                rpass.set_pipeline(&pipes.wireframe_pipe);
                rpass.set_bind_group(0, &wireframe_bg, &[]);
                for (b, batch) in batches.iter().enumerate() {
                    if batch.index_count == 0 {
                        continue;
                    }
                    rpass.set_bind_group(1, &batch_dyn_bg, &[b as u32 * UNIFORM_ALIGN]);
                    rpass.draw_indirect(
                        &wireframe_indirect_buf,
                        (b * size_of::<GpuCadDrawIndirect>()) as u64,
                    );
                    *indirect_draws += 1;
                }
            }

            if draw_edges {
                rpass.set_bind_group(0, &edge_bg, &[]);
                if scene
                    .edge_highlight_style
                    .display
                    .contains(CadEdgeDisplayFlags::OCCLUDED)
                {
                    rpass.set_pipeline(&pipes.edge_occluded_pipe);
                    for (b, batch) in batches.iter().enumerate() {
                        if batch.edge_count == 0 {
                            continue;
                        }
                        rpass.set_bind_group(1, &batch_dyn_bg, &[b as u32 * UNIFORM_ALIGN]);
                        rpass.draw_indirect(
                            &edge_indirect_buf,
                            (b * size_of::<GpuCadDrawIndirect>()) as u64,
                        );
                        *indirect_draws += 1;
                    }
                }

                rpass.set_pipeline(&pipes.edge_visible_pipe);
                for (b, batch) in batches.iter().enumerate() {
                    if batch.edge_count == 0 {
                        continue;
                    }
                    rpass.set_bind_group(1, &batch_dyn_bg, &[b as u32 * UNIFORM_ALIGN]);
                    rpass.draw_indirect(
                        &edge_indirect_buf,
                        (b * size_of::<GpuCadDrawIndirect>()) as u64,
                    );
                    *indirect_draws += 1;
                }

                if has_highlighted
                    && scene
                        .edge_highlight_style
                        .display
                        .contains(CadEdgeDisplayFlags::SELECTION_HIGHLIGHT)
                {
                    rpass.set_pipeline(if scene.edge_highlight_style.highlight_xray {
                        &pipes.edge_highlight_xray_pipe
                    } else {
                        &pipes.edge_highlight_depth_pipe
                    });
                    for (b, batch) in batches.iter().enumerate() {
                        if batch.edge_count == 0 {
                            continue;
                        }
                        rpass.set_bind_group(1, &batch_dyn_bg, &[b as u32 * UNIFORM_ALIGN]);
                        rpass.draw_indirect(
                            &edge_indirect_buf,
                            (b * size_of::<GpuCadDrawIndirect>()) as u64,
                        );
                        *indirect_draws += 1;
                    }
                }
            }
        };

        // Pass 4b: Wireframe & Feature Edge overlay on MSAA (or single-sample without WBOIT)
        if overlay_on_msaa {
            let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("CAD Wireframe & Feature Edge Pass"),
                color_attachments: &[Some(make_color_att(wgpu::LoadOp::Load, true))],
                depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                    view: &depth_full_view,
                    depth_ops: Some(wgpu::Operations {
                        load: wgpu::LoadOp::Load,
                        store: wgpu::StoreOp::Store,
                    }),
                    stencil_ops: Some(wgpu::Operations {
                        load: wgpu::LoadOp::Load,
                        store: wgpu::StoreOp::Store,
                    }),
                }),
                ..Default::default()
            });
            encode_overlays(&mut rpass, &mut indirect_draws);
        }

        // Pass 5 (Optional): Weighted Blended OIT dual-MRT + fullscreen resolve (single or 4× MSAA)
        if use_oit {
            {
                let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("CAD WBOIT Accum Pass"),
                    color_attachments: &[
                        Some(wgpu::RenderPassColorAttachment {
                            view: oit_accum_view.as_ref().unwrap(),
                            depth_slice: None,
                            resolve_target: None,
                            ops: wgpu::Operations {
                                load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                                store: wgpu::StoreOp::Store,
                            },
                        }),
                        Some(wgpu::RenderPassColorAttachment {
                            view: oit_reveal_view.as_ref().unwrap(),
                            depth_slice: None,
                            resolve_target: None,
                            ops: wgpu::Operations {
                                load: wgpu::LoadOp::Clear(wgpu::Color::WHITE),
                                store: wgpu::StoreOp::Store,
                            },
                        }),
                    ],
                    depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                        view: &depth_full_view,
                        depth_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        }),
                        stencil_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        }),
                    }),
                    ..Default::default()
                });
                rpass.set_bind_group(0, &surface_scene_bg, &[]);
                rpass.set_bind_group(1, &self.tex_array_bg, &[]);
                rpass.set_vertex_buffer(0, vertex_buf.slice(..));
                rpass.set_index_buffer(index_buf.slice(..), wgpu::IndexFormat::Uint32);
                for (b, batch) in batches.iter().enumerate() {
                    if !batch.transparent_oit || batch.index_count == 0 {
                        continue;
                    }
                    rpass.set_pipeline(if batch.double_sided {
                        &pipes.oit_accum_double_pipe
                    } else {
                        &pipes.oit_accum_cull_pipe
                    });
                    rpass.set_bind_group(2, &batch_dyn_bg, &[b as u32 * UNIFORM_ALIGN]);
                    rpass.draw_indexed_indirect(
                        &indexed_indirect_buf,
                        (b * size_of::<GpuCadDrawIndexedIndirect>()) as u64,
                    );
                    indirect_draws += 1;
                }
            }
            {
                let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("CAD WBOIT Composite Pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: target_view,
                        depth_slice: None,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: None,
                    ..Default::default()
                });
                rpass.set_pipeline(&pipes.oit_composite_pipe);
                rpass.set_bind_group(0, oit_comp_bg.as_ref().unwrap(), &[]);
                rpass.draw(0..3, 0..1);
            }

            // Single-sample wireframe/edge overlays draw cleanly over WBOIT resolved color
            if has_overlays && !overlay_on_msaa {
                let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("CAD Post-OIT Overlay Pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: target_view,
                        depth_slice: None,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                        view: &depth_full_view,
                        depth_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        }),
                        stencil_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        }),
                    }),
                    ..Default::default()
                });
                encode_overlays(&mut rpass, &mut indirect_draws);
            }
        }

        // Pass 6: Post-frame Hi-Z update
        if scene.culling_mode.contains(CadCullingMode::HIZ_OCCLUSION) {
            self.encode_hiz_build(&mut encoder, &depth_only_view, width, height, sample_count);
            self.has_valid_hiz = true;
        }

        let report = CadFrameReport {
            width,
            height,
            sample_count,
            indirect_draw_count: indirect_draws,
            used_hiz_occlusion: use_hiz,
            used_oit: use_oit,
            used_section_cap: has_cap_work,
        };
        (encoder, report, cull_stats_readback_buf)
    }

    fn encode_cull_pass(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        cull_bg: &wgpu::BindGroup,
        batch_count: u32,
        instance_count: u32,
    ) {
        let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
            label: Some("CAD Compute Culling"),
            timestamp_writes: None,
        });
        cpass.set_bind_group(0, cull_bg, &[]);
        cpass.set_pipeline(&self.cull_reset_pipe);
        cpass.dispatch_workgroups(batch_count.div_ceil(64).max(1), 1, 1);

        if instance_count > 0 {
            cpass.set_pipeline(&self.cull_instances_pipe);
            cpass.dispatch_workgroups(instance_count.div_ceil(64).max(1), 1, 1);
        }
    }

    fn ensure_hiz_pyramid(&mut self, width: u32, height: u32) {
        let mip_count = (1 + (width.max(height)).ilog2()).min(MAX_HIZ_MIPS);
        if self.hiz_tex.is_some()
            && self.hiz_width == width
            && self.hiz_height == height
            && self.hiz_mip_count == mip_count
        {
            return;
        }
        let tex = self.device.create_texture(&wgpu::TextureDescriptor {
            label: Some("CAD Hi-Z Pyramid"),
            size: wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
            mip_level_count: mip_count,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::R32Float,
            usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::STORAGE_BINDING,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let full_view = tex.create_view(&wgpu::TextureViewDescriptor {
            base_mip_level: 0,
            mip_level_count: Some(mip_count),
            ..Default::default()
        });
        let mut mips = Vec::with_capacity(mip_count as usize);
        for m in 0..mip_count {
            mips.push(tex.create_view(&wgpu::TextureViewDescriptor {
                base_mip_level: m,
                mip_level_count: Some(1),
                ..Default::default()
            }));
        }
        self.hiz_tex = Some(tex);
        self.hiz_full_view = Some(full_view);
        self.hiz_mip_views = mips;
        self.hiz_width = width;
        self.hiz_height = height;
        self.hiz_mip_count = mip_count;
        self.has_valid_hiz = false;
    }

    fn encode_hiz_build(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        depth_only_view: &wgpu::TextureView,
        depth_w: u32,
        depth_h: u32,
        sample_count: u32,
    ) {
        let mut params_slots = Vec::with_capacity(self.hiz_mip_count as usize);
        let mut prev_w = depth_w;
        let mut prev_h = depth_h;
        for m in 0..self.hiz_mip_count {
            let dst_w = (self.hiz_width >> m).max(1);
            let dst_h = (self.hiz_height >> m).max(1);
            params_slots.push(GpuCadHiZLevelParamsAligned {
                src_width: prev_w,
                src_height: prev_h,
                dst_width: dst_w,
                dst_height: dst_h,
                sample_count: if m == 0 { sample_count } else { 1 },
                ..Default::default()
            });
            prev_w = dst_w;
            prev_h = dst_h;
        }
        let params_buf = create_buf_init(
            &self.device,
            "CAD Hi-Z Level Params",
            bytemuck::cast_slice(&params_slots),
            wgpu::BufferUsages::UNIFORM,
        );

        for m in 0..self.hiz_mip_count {
            let dst_bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("CAD Hi-Z Dst BG"),
                layout: &self.hiz_dst_bgl,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                            buffer: &params_buf,
                            offset: 0,
                            size: std::num::NonZeroU64::new(32),
                        }),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(
                            &self.hiz_mip_views[m as usize],
                        ),
                    },
                ],
            });
            let (src_bg, pipe) = if m == 0 {
                if sample_count == 4 {
                    let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("CAD Hi-Z Src Depth MSAA BG"),
                        layout: &self.hiz_src_depth_msaa_bgl,
                        entries: &[wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::TextureView(depth_only_view),
                        }],
                    });
                    (bg, &self.hiz_copy_depth_msaa_pipe)
                } else {
                    let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                        label: Some("CAD Hi-Z Src Depth BG"),
                        layout: &self.hiz_src_depth_bgl,
                        entries: &[wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(depth_only_view),
                        }],
                    });
                    (bg, &self.hiz_copy_depth_pipe)
                }
            } else {
                let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("CAD Hi-Z Src Mip BG"),
                    layout: &self.hiz_src_mip_bgl,
                    entries: &[wgpu::BindGroupEntry {
                        binding: 2,
                        resource: wgpu::BindingResource::TextureView(
                            &self.hiz_mip_views[(m - 1) as usize],
                        ),
                    }],
                });
                (bg, &self.hiz_downsample_pipe)
            };

            let dst_w = params_slots[m as usize].dst_width;
            let dst_h = params_slots[m as usize].dst_height;
            let mut cpass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("CAD Hi-Z Mip Pass"),
                timestamp_writes: None,
            });
            cpass.set_pipeline(pipe);
            cpass.set_bind_group(0, &dst_bg, &[m * UNIFORM_ALIGN]);
            cpass.set_bind_group(1, &src_bg, &[]);
            cpass.dispatch_workgroups(dst_w.div_ceil(8), dst_h.div_ceil(8), 1);
        }
    }
}

#[allow(clippy::too_many_arguments)]
fn build_pipeline_set(
    device: &wgpu::Device,
    pbr_mod: &wgpu::ShaderModule,
    oit_mod: &wgpu::ShaderModule,
    wire_mod: &wgpu::ShaderModule,
    edge_mod: &wgpu::ShaderModule,
    surface_pl: &wgpu::PipelineLayout,
    oit_comp_single_pl: &wgpu::PipelineLayout,
    oit_comp_msaa_pl: &wgpu::PipelineLayout,
    wire_pl: &wgpu::PipelineLayout,
    edge_pl: &wgpu::PipelineLayout,
    sample_count: u32,
    color_format: wgpu::TextureFormat,
) -> CadPipelineSet {
    let multisample = wgpu::MultisampleState {
        count: sample_count,
        mask: !0,
        alpha_to_coverage_enabled: false,
    };
    let vertex_attrs = wgpu::vertex_attr_array![
        0 => Float32x4,
        1 => Float32x4,
        2 => Float32x4,
        3 => Float32x4,
        4 => Float32x4,
    ];
    let vbuf_layout = wgpu::VertexBufferLayout {
        array_stride: size_of::<GpuCadVertex>() as u64,
        step_mode: wgpu::VertexStepMode::Vertex,
        attributes: &vertex_attrs,
    };

    let make_depth_only = |cull: Option<wgpu::Face>| {
        device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("CAD Depth Prepass"),
            layout: Some(surface_pl),
            vertex: wgpu::VertexState {
                module: pbr_mod,
                entry_point: Some("vs_cad_main"),
                compilation_options: Default::default(),
                buffers: &[Some(vbuf_layout.clone())],
            },
            primitive: wgpu::PrimitiveState {
                cull_mode: cull,
                ..Default::default()
            },
            depth_stencil: Some(wgpu::DepthStencilState {
                format: wgpu::TextureFormat::Depth24PlusStencil8,
                depth_write_enabled: Some(true),
                depth_compare: Some(wgpu::CompareFunction::LessEqual),
                stencil: wgpu::StencilState::default(),
                bias: wgpu::DepthBiasState::default(),
            }),
            multisample,
            fragment: Some(wgpu::FragmentState {
                module: pbr_mod,
                entry_point: Some("fs_cad_depth_only"),
                compilation_options: Default::default(),
                targets: &[],
            }),
            multiview_mask: None,
            cache: None,
        })
    };
    let depth_only_cull_pipe = make_depth_only(Some(wgpu::Face::Back));
    let depth_only_double_pipe = make_depth_only(None);

    let make_opaque = |cull: Option<wgpu::Face>| {
        device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("CAD Opaque PBR"),
            layout: Some(surface_pl),
            vertex: wgpu::VertexState {
                module: pbr_mod,
                entry_point: Some("vs_cad_main"),
                compilation_options: Default::default(),
                buffers: &[Some(vbuf_layout.clone())],
            },
            primitive: wgpu::PrimitiveState {
                cull_mode: cull,
                ..Default::default()
            },
            depth_stencil: Some(wgpu::DepthStencilState {
                format: wgpu::TextureFormat::Depth24PlusStencil8,
                depth_write_enabled: Some(true),
                depth_compare: Some(wgpu::CompareFunction::LessEqual),
                stencil: wgpu::StencilState::default(),
                bias: wgpu::DepthBiasState::default(),
            }),
            multisample,
            fragment: Some(wgpu::FragmentState {
                module: pbr_mod,
                entry_point: Some("fs_cad_opaque"),
                compilation_options: Default::default(),
                targets: &[Some(wgpu::ColorTargetState {
                    format: color_format,
                    blend: Some(wgpu::BlendState::REPLACE),
                    write_mask: wgpu::ColorWrites::ALL,
                })],
            }),
            multiview_mask: None,
            cache: None,
        })
    };
    let opaque_cull_pipe = make_opaque(Some(wgpu::Face::Back));
    let opaque_double_pipe = make_opaque(None);

    let section_stencil_pipe = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
        label: Some("CAD Section Stencil Parity"),
        layout: Some(surface_pl),
        vertex: wgpu::VertexState {
            module: pbr_mod,
            entry_point: Some("vs_cad_main"),
            compilation_options: Default::default(),
            buffers: &[Some(vbuf_layout.clone())],
        },
        primitive: wgpu::PrimitiveState {
            cull_mode: None,
            ..Default::default()
        },
        depth_stencil: Some(wgpu::DepthStencilState {
            format: wgpu::TextureFormat::Depth24PlusStencil8,
            depth_write_enabled: Some(false),
            depth_compare: Some(wgpu::CompareFunction::Always),
            stencil: wgpu::StencilState {
                front: wgpu::StencilFaceState {
                    compare: wgpu::CompareFunction::Always,
                    fail_op: wgpu::StencilOperation::Keep,
                    depth_fail_op: wgpu::StencilOperation::Keep,
                    pass_op: wgpu::StencilOperation::IncrementWrap,
                },
                back: wgpu::StencilFaceState {
                    compare: wgpu::CompareFunction::Always,
                    fail_op: wgpu::StencilOperation::Keep,
                    depth_fail_op: wgpu::StencilOperation::Keep,
                    pass_op: wgpu::StencilOperation::DecrementWrap,
                },
                read_mask: 0xFF,
                write_mask: 0xFF,
            },
            bias: wgpu::DepthBiasState::default(),
        }),
        multisample,
        fragment: Some(wgpu::FragmentState {
            module: pbr_mod,
            entry_point: Some("fs_cad_section_stencil"),
            compilation_options: Default::default(),
            targets: &[Some(wgpu::ColorTargetState {
                format: color_format,
                blend: None,
                write_mask: wgpu::ColorWrites::empty(),
            })],
        }),
        multiview_mask: None,
        cache: None,
    });

    let section_cap_pipe = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
        label: Some("CAD Section Solid Cap"),
        layout: Some(surface_pl),
        vertex: wgpu::VertexState {
            module: pbr_mod,
            entry_point: Some("vs_cad_section_cap"),
            compilation_options: Default::default(),
            buffers: &[],
        },
        primitive: wgpu::PrimitiveState {
            cull_mode: None,
            ..Default::default()
        },
        depth_stencil: Some(wgpu::DepthStencilState {
            format: wgpu::TextureFormat::Depth24PlusStencil8,
            depth_write_enabled: Some(true),
            depth_compare: Some(wgpu::CompareFunction::LessEqual),
            stencil: wgpu::StencilState {
                front: wgpu::StencilFaceState {
                    compare: wgpu::CompareFunction::NotEqual,
                    fail_op: wgpu::StencilOperation::Zero,
                    depth_fail_op: wgpu::StencilOperation::Zero,
                    pass_op: wgpu::StencilOperation::Zero,
                },
                back: wgpu::StencilFaceState {
                    compare: wgpu::CompareFunction::NotEqual,
                    fail_op: wgpu::StencilOperation::Zero,
                    depth_fail_op: wgpu::StencilOperation::Zero,
                    pass_op: wgpu::StencilOperation::Zero,
                },
                read_mask: 0xFF,
                write_mask: 0xFF,
            },
            bias: wgpu::DepthBiasState::default(),
        }),
        multisample,
        fragment: Some(wgpu::FragmentState {
            module: pbr_mod,
            entry_point: Some("fs_cad_section_cap"),
            compilation_options: Default::default(),
            targets: &[Some(wgpu::ColorTargetState {
                format: color_format,
                blend: Some(wgpu::BlendState::ALPHA_BLENDING),
                write_mask: wgpu::ColorWrites::ALL,
            })],
        }),
        multiview_mask: None,
        cache: None,
    });

    let oit_accum_blend = wgpu::BlendState {
        color: wgpu::BlendComponent {
            src_factor: wgpu::BlendFactor::One,
            dst_factor: wgpu::BlendFactor::One,
            operation: wgpu::BlendOperation::Add,
        },
        alpha: wgpu::BlendComponent {
            src_factor: wgpu::BlendFactor::One,
            dst_factor: wgpu::BlendFactor::One,
            operation: wgpu::BlendOperation::Add,
        },
    };
    let oit_reveal_blend = wgpu::BlendState {
        color: wgpu::BlendComponent {
            src_factor: wgpu::BlendFactor::Zero,
            dst_factor: wgpu::BlendFactor::OneMinusSrc,
            operation: wgpu::BlendOperation::Add,
        },
        alpha: wgpu::BlendComponent {
            src_factor: wgpu::BlendFactor::Zero,
            dst_factor: wgpu::BlendFactor::OneMinusSrcAlpha,
            operation: wgpu::BlendOperation::Add,
        },
    };
    let make_oit_accum = |cull: Option<wgpu::Face>| {
        device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("CAD WBOIT Accum"),
            layout: Some(surface_pl),
            vertex: wgpu::VertexState {
                module: pbr_mod,
                entry_point: Some("vs_cad_main"),
                compilation_options: Default::default(),
                buffers: &[Some(vbuf_layout.clone())],
            },
            primitive: wgpu::PrimitiveState {
                cull_mode: cull,
                ..Default::default()
            },
            depth_stencil: Some(wgpu::DepthStencilState {
                format: wgpu::TextureFormat::Depth24PlusStencil8,
                depth_write_enabled: Some(false),
                depth_compare: Some(wgpu::CompareFunction::LessEqual),
                stencil: wgpu::StencilState::default(),
                bias: wgpu::DepthBiasState::default(),
            }),
            multisample,
            fragment: Some(wgpu::FragmentState {
                module: pbr_mod,
                entry_point: Some("fs_cad_oit_accum"),
                compilation_options: Default::default(),
                targets: &[
                    Some(wgpu::ColorTargetState {
                        format: wgpu::TextureFormat::Rgba16Float,
                        blend: Some(oit_accum_blend),
                        write_mask: wgpu::ColorWrites::ALL,
                    }),
                    Some(wgpu::ColorTargetState {
                        format: wgpu::TextureFormat::R16Float,
                        blend: Some(oit_reveal_blend),
                        write_mask: wgpu::ColorWrites::RED,
                    }),
                ],
            }),
            multiview_mask: None,
            cache: None,
        })
    };
    let oit_accum_cull_pipe = make_oit_accum(Some(wgpu::Face::Back));
    let oit_accum_double_pipe = make_oit_accum(None);

    let oit_composite_pipe = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
        label: Some(if sample_count == 4 {
            "CAD WBOIT Composite MSAA"
        } else {
            "CAD WBOIT Composite Single"
        }),
        layout: Some(if sample_count == 4 {
            oit_comp_msaa_pl
        } else {
            oit_comp_single_pl
        }),
        vertex: wgpu::VertexState {
            module: oit_mod,
            entry_point: Some("vs_oit_fullscreen"),
            compilation_options: Default::default(),
            buffers: &[],
        },
        primitive: wgpu::PrimitiveState::default(),
        depth_stencil: None,
        multisample: wgpu::MultisampleState::default(),
        fragment: Some(wgpu::FragmentState {
            module: oit_mod,
            entry_point: Some(if sample_count == 4 {
                "fs_oit_composite_msaa"
            } else {
                "fs_oit_composite"
            }),
            compilation_options: Default::default(),
            targets: &[Some(wgpu::ColorTargetState {
                format: color_format,
                blend: Some(wgpu::BlendState::ALPHA_BLENDING),
                write_mask: wgpu::ColorWrites::ALL,
            })],
        }),
        multiview_mask: None,
        cache: None,
    });

    let alpha_blend_pipe = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
        label: Some("CAD Sorted Alpha Surface"),
        layout: Some(surface_pl),
        vertex: wgpu::VertexState {
            module: pbr_mod,
            entry_point: Some("vs_cad_main"),
            compilation_options: Default::default(),
            buffers: &[Some(vbuf_layout)],
        },
        primitive: wgpu::PrimitiveState {
            cull_mode: None,
            ..Default::default()
        },
        depth_stencil: Some(wgpu::DepthStencilState {
            format: wgpu::TextureFormat::Depth24PlusStencil8,
            depth_write_enabled: Some(false),
            depth_compare: Some(wgpu::CompareFunction::LessEqual),
            stencil: wgpu::StencilState::default(),
            bias: wgpu::DepthBiasState::default(),
        }),
        multisample,
        fragment: Some(wgpu::FragmentState {
            module: pbr_mod,
            entry_point: Some("fs_cad_opaque"),
            compilation_options: Default::default(),
            targets: &[Some(wgpu::ColorTargetState {
                format: color_format,
                blend: Some(wgpu::BlendState::ALPHA_BLENDING),
                write_mask: wgpu::ColorWrites::ALL,
            })],
        }),
        multiview_mask: None,
        cache: None,
    });

    let wireframe_pipe = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
        label: Some("CAD Wireframe"),
        layout: Some(wire_pl),
        vertex: wgpu::VertexState {
            module: wire_mod,
            entry_point: Some("vs_cad_wireframe"),
            compilation_options: Default::default(),
            buffers: &[],
        },
        primitive: wgpu::PrimitiveState {
            cull_mode: None,
            ..Default::default()
        },
        depth_stencil: Some(wgpu::DepthStencilState {
            format: wgpu::TextureFormat::Depth24PlusStencil8,
            depth_write_enabled: Some(false),
            depth_compare: Some(wgpu::CompareFunction::LessEqual),
            stencil: wgpu::StencilState::default(),
            bias: wgpu::DepthBiasState::default(),
        }),
        multisample,
        fragment: Some(wgpu::FragmentState {
            module: wire_mod,
            entry_point: Some("fs_cad_wireframe"),
            compilation_options: Default::default(),
            targets: &[Some(wgpu::ColorTargetState {
                format: color_format,
                blend: Some(wgpu::BlendState::ALPHA_BLENDING),
                write_mask: wgpu::ColorWrites::ALL,
            })],
        }),
        multiview_mask: None,
        cache: None,
    });

    let make_edge = |vs: &str, fs: &str, compare: wgpu::CompareFunction| {
        device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("CAD Feature Edge"),
            layout: Some(edge_pl),
            vertex: wgpu::VertexState {
                module: edge_mod,
                entry_point: Some(vs),
                compilation_options: Default::default(),
                buffers: &[],
            },
            primitive: wgpu::PrimitiveState {
                cull_mode: None,
                ..Default::default()
            },
            depth_stencil: Some(wgpu::DepthStencilState {
                format: wgpu::TextureFormat::Depth24PlusStencil8,
                depth_write_enabled: Some(false),
                depth_compare: Some(compare),
                stencil: wgpu::StencilState::default(),
                bias: wgpu::DepthBiasState::default(),
            }),
            multisample,
            fragment: Some(wgpu::FragmentState {
                module: edge_mod,
                entry_point: Some(fs),
                compilation_options: Default::default(),
                targets: &[Some(wgpu::ColorTargetState {
                    format: color_format,
                    blend: Some(wgpu::BlendState::ALPHA_BLENDING),
                    write_mask: wgpu::ColorWrites::ALL,
                })],
            }),
            multiview_mask: None,
            cache: None,
        })
    };
    let edge_visible_pipe = make_edge(
        "vs_cad_edge",
        "fs_cad_edge_visible",
        wgpu::CompareFunction::LessEqual,
    );
    let edge_occluded_pipe = make_edge(
        "vs_cad_edge",
        "fs_cad_edge_occluded",
        wgpu::CompareFunction::Greater,
    );
    let edge_highlight_xray_pipe = make_edge(
        "vs_cad_edge_highlight",
        "fs_cad_edge_highlight",
        wgpu::CompareFunction::Always,
    );
    let edge_highlight_depth_pipe = make_edge(
        "vs_cad_edge_highlight",
        "fs_cad_edge_highlight",
        wgpu::CompareFunction::LessEqual,
    );

    CadPipelineSet {
        depth_only_cull_pipe,
        depth_only_double_pipe,
        opaque_cull_pipe,
        opaque_double_pipe,
        section_stencil_pipe,
        section_cap_pipe,
        oit_accum_cull_pipe,
        oit_accum_double_pipe,
        oit_composite_pipe,
        alpha_blend_pipe,
        wireframe_pipe,
        edge_visible_pipe,
        edge_occluded_pipe,
        edge_highlight_xray_pipe,
        edge_highlight_depth_pipe,
    }
}

fn bgl_uniform(
    binding: u32,
    visibility: wgpu::ShaderStages,
    has_dynamic_offset: bool,
) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility,
        ty: wgpu::BindingType::Buffer {
            ty: wgpu::BufferBindingType::Uniform,
            has_dynamic_offset,
            min_binding_size: None,
        },
        count: None,
    }
}

fn bgl_storage(
    binding: u32,
    visibility: wgpu::ShaderStages,
    read_only: bool,
) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility,
        ty: wgpu::BindingType::Buffer {
            ty: wgpu::BufferBindingType::Storage { read_only },
            has_dynamic_offset: false,
            min_binding_size: None,
        },
        count: None,
    }
}

fn create_buf_init(
    device: &wgpu::Device,
    label: &str,
    data: &[u8],
    usage: wgpu::BufferUsages,
) -> wgpu::Buffer {
    let size = (data.len().max(16) as u64).div_ceil(4) * 4;
    let buf = device.create_buffer(&wgpu::BufferDescriptor {
        label: Some(label),
        size,
        usage,
        mapped_at_creation: true,
    });
    {
        let mut view = buf.slice(..).get_mapped_range_mut().unwrap();
        if data.len() == size as usize {
            view.copy_from_slice(data);
        } else {
            let mut padded = vec![0u8; size as usize];
            padded[..data.len()].copy_from_slice(data);
            view.copy_from_slice(&padded);
        }
    }
    buf.unmap();
    buf
}

fn write_solid_layer(queue: &wgpu::Queue, tex: &wgpu::Texture, layer: u32, rgba: [u8; 4]) {
    let mut pixels = vec![0u8; (TEXTURE_TILE_SIZE * TEXTURE_TILE_SIZE * 4) as usize];
    for px in pixels.as_chunks_mut::<4>().0 {
        *px = rgba;
    }
    write_layer_with_mips(queue, tex, layer, &pixels);
}

fn upload_resampled_layer(
    queue: &wgpu::Queue,
    tex: &wgpu::Texture,
    layer: u32,
    img: &CadTextureImage,
) {
    if img.width == 0 || img.height == 0 || img.rgba.len() < (img.width * img.height * 4) as usize {
        return;
    }
    if img.width == TEXTURE_TILE_SIZE && img.height == TEXTURE_TILE_SIZE {
        write_layer_with_mips(queue, tex, layer, &img.rgba);
        return;
    }
    let mut dst = vec![0u8; (TEXTURE_TILE_SIZE * TEXTURE_TILE_SIZE * 4) as usize];
    let sw = img.width as f32;
    let sh = img.height as f32;
    for y in 0..TEXTURE_TILE_SIZE {
        let v = ((y as f32 + 0.5) / TEXTURE_TILE_SIZE as f32 * sh - 0.5).clamp(0.0, sh - 1.0);
        let y0 = v.floor() as u32;
        let y1 = (y0 + 1).min(img.height - 1);
        let fy = v - y0 as f32;
        for x in 0..TEXTURE_TILE_SIZE {
            let u = ((x as f32 + 0.5) / TEXTURE_TILE_SIZE as f32 * sw - 0.5).clamp(0.0, sw - 1.0);
            let x0 = u.floor() as u32;
            let x1 = (x0 + 1).min(img.width - 1);
            let fx = u - x0 as f32;

            let i00 = ((y0 * img.width + x0) * 4) as usize;
            let i10 = ((y0 * img.width + x1) * 4) as usize;
            let i01 = ((y1 * img.width + x0) * 4) as usize;
            let i11 = ((y1 * img.width + x1) * 4) as usize;
            let out = ((y * TEXTURE_TILE_SIZE + x) * 4) as usize;
            for c in 0..4 {
                let top = img.rgba[i00 + c] as f32 * (1.0 - fx) + img.rgba[i10 + c] as f32 * fx;
                let bot = img.rgba[i01 + c] as f32 * (1.0 - fx) + img.rgba[i11 + c] as f32 * fx;
                dst[out + c] = (top * (1.0 - fy) + bot * fy).round().clamp(0.0, 255.0) as u8;
            }
        }
    }
    write_layer_with_mips(queue, tex, layer, &dst);
}

fn write_layer_with_mips(queue: &wgpu::Queue, tex: &wgpu::Texture, layer: u32, level0: &[u8]) {
    let mut current = level0.to_vec();
    let mut dim = TEXTURE_TILE_SIZE;
    for mip in 0..TEXTURE_MIP_LEVELS {
        queue.write_texture(
            wgpu::TexelCopyTextureInfo {
                texture: tex,
                mip_level: mip,
                origin: wgpu::Origin3d {
                    x: 0,
                    y: 0,
                    z: layer,
                },
                aspect: wgpu::TextureAspect::All,
            },
            &current,
            wgpu::TexelCopyBufferLayout {
                offset: 0,
                bytes_per_row: Some(dim * 4),
                rows_per_image: Some(dim),
            },
            wgpu::Extent3d {
                width: dim,
                height: dim,
                depth_or_array_layers: 1,
            },
        );

        if mip + 1 >= TEXTURE_MIP_LEVELS || dim <= 1 {
            break;
        }
        let next_dim = (dim / 2).max(1);
        let mut next = vec![0u8; (next_dim * next_dim * 4) as usize];
        for y in 0..next_dim {
            let sy0 = y * 2;
            let sy1 = (sy0 + 1).min(dim - 1);
            for x in 0..next_dim {
                let sx0 = x * 2;
                let sx1 = (sx0 + 1).min(dim - 1);
                let i00 = ((sy0 * dim + sx0) * 4) as usize;
                let i10 = ((sy0 * dim + sx1) * 4) as usize;
                let i01 = ((sy1 * dim + sx0) * 4) as usize;
                let i11 = ((sy1 * dim + sx1) * 4) as usize;
                let dst = ((y * next_dim + x) * 4) as usize;
                for c in 0..4 {
                    let sum = u32::from(current[i00 + c])
                        + u32::from(current[i10 + c])
                        + u32::from(current[i01 + c])
                        + u32::from(current[i11 + c])
                        + 2;
                    next[dst + c] = (sum >> 2) as u8;
                }
            }
        }
        current = next;
        dim = next_dim;
    }
}

fn read_buffer_bytes(device: &wgpu::Device, buffer: &wgpu::Buffer) -> Vec<u8> {
    let (tx, rx) = std::sync::mpsc::channel();
    buffer.slice(..).map_async(wgpu::MapMode::Read, move |r| {
        let _ = tx.send(r);
    });
    let _ = device.poll(wgpu::PollType::Wait {
        submission_index: None,
        timeout: Some(std::time::Duration::from_secs(20)),
    });
    let _ = rx.recv_timeout(std::time::Duration::from_secs(20));
    let out = buffer
        .slice(..)
        .get_mapped_range()
        .map(|view| view.to_vec())
        .unwrap_or_default();
    buffer.unmap();
    out
}

fn read_buffer_rows(
    device: &wgpu::Device,
    buffer: &wgpu::Buffer,
    width: u32,
    height: u32,
    pitch: u32,
) -> Vec<u8> {
    let raw = read_buffer_bytes(device, buffer);
    let row_bytes = (width * 4) as usize;
    let mut out = Vec::with_capacity(row_bytes * height as usize);
    for row in raw.chunks_exact(pitch as usize).take(height as usize) {
        out.extend_from_slice(&row[..row_bytes]);
    }
    out
}
