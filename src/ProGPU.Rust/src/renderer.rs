//! Retained wgpu execution of ProGPU's canonical vector and path shaders.
//!
//! CPU geometry is prepared once, uploaded once and retained by an immutable
//! scene. Frames submit ordered vector/text/image ranges without re-upload.
//! wgpu retains encoded dependencies through submission; dropping this renderer
//! never explicitly destroys a buffer still referenced by a submitted frame.

pub use crate::path::managed_atlas::PathAtlasResidency;
use crate::{
    Error,
    geometry::{Mesh, VectorVertex},
    path::{CoverageAtlas, ExecutionPreference, PathRasterizer, managed_atlas},
    scene::{AtlasLayout, CompiledScene, DrawRange, PathFrame, Scene},
    shaders,
    vector::{GpuBrush, GpuGradientStop, MaterialPage, MaterialTable, PathCompilationCache},
};
use bytemuck::{Pod, Zeroable};
use std::sync::Arc;
use wgpu::util::DeviceExt;
mod backdrop;
mod hatch;
mod three_d;
pub use backdrop::BackdropMetrics;
pub use hatch::HatchMetrics;
pub use three_d::ThreeDMetrics;
mod advanced;
mod blend;
mod uniform_backdrop;
pub use advanced::AdvancedBlendMetrics;
pub use uniform_backdrop::{
    PreparedUniformBackdrop, UniformBackdropEngine, UniformBackdropMetrics, UniformBackdropUniforms,
};
mod axis_clip;
pub use axis_clip::{AxisClipMetrics, AxisClipPass, AxisClipReplayMetrics, PreparedAxisClip};
mod visual;
pub use visual::{PreparedVisual, VisualMetrics, VisualRenderOptions};
mod cached_picture;
mod capture;
pub use cached_picture::{CachedPictureMetrics, CachedPictureRaster};
mod owned_shader;
mod source_capture;
pub use owned_shader::{
    OwnedShaderMetrics, OwnedShaderTargetFrame, ShaderEffectPreparationContext,
};
pub use source_capture::{CacheSamplerRaster, CaptureSourceIdentity, CapturedSourceScene};
pub(crate) mod clear;
mod color_filter;
pub use clear::{RenderSubmission, ReplayMetrics, TargetClearRequest};
pub use color_filter::ColorFilterMetrics;
mod groups;
pub use groups::RetainedAaMetrics;
use groups::{GroupTarget, PreparedGroup, PreparedGroups};
mod custom_grid;
mod image;
mod image_effect;
mod mesh3d;
mod series;
mod static_dxf;
pub use series::{GpuSeriesBuffer, SeriesMetrics};
pub use static_dxf::StaticDxfFrameMetrics;
mod image_filter;
mod image_ownership;
pub use image_effect::ImageEffectMetrics;
pub use image_filter::ImageFilterMetrics;
mod layer;
pub use layer::LayerMetrics;
use layer::RenderFrame;
mod bounded_mask;
mod layout;
mod mask;
mod materialized_mask;
pub use materialized_mask::{CapturedMask, MaskBrushFrame};
mod managed_shader;
mod shader_effect;
pub(crate) mod shader_toy;
mod text;
pub use capture::CapturedScene;

/// Physical target dimensions and scalar logical-to-physical DPI.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Frame {
    /// Physical width in pixels.
    pub width: u32,
    /// Physical height in pixels.
    pub height: u32,
    /// Positive finite DPI ratio.
    pub dpi_scale: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct Uniforms {
    projection: [f32; 16],
    mvp: [f32; 16],
    view: [f32; 16],
    canvas_size: [f32; 2],
    dpi_scale: f32,
    pad0: f32,
    render_origin: [f32; 2],
    pad1: [f32; 2],
}
const _: () = assert!(size_of::<Uniforms>() == 224);

impl Frame {
    fn uniforms(self, max_dimension: u32) -> Result<Uniforms, Error> {
        if self.width == 0
            || self.height == 0
            || self.width > max_dimension
            || self.height > max_dimension
            || !self.dpi_scale.is_finite()
            || self.dpi_scale <= 0.0
        {
            return Err(Error::InvalidInput);
        }
        let width = self.width as f32 / self.dpi_scale;
        let height = self.height as f32 / self.dpi_scale;
        let identity = [
            1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0,
        ];
        let mut projection = identity;
        projection[0] = 2.0 / width;
        projection[5] = -2.0 / height;
        projection[10] = -1.0;
        projection[12] = -1.0;
        projection[13] = 1.0;
        if !width.is_finite() || !height.is_finite() || !projection.iter().all(|v| v.is_finite()) {
            return Err(Error::InvalidInput);
        }
        Ok(Uniforms {
            projection,
            mvp: identity,
            view: identity,
            canvas_size: [width, height],
            dpi_scale: self.dpi_scale,
            pad0: 0.0,
            render_origin: [0.0; 2],
            pad1: [-(self.width as f32), -(self.height as f32)],
        })
    }
}

/// Upload counters for one immutable scene generation.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct UploadMetrics {
    /// Original vertex, index and extension boundary payload bytes uploaded once at preparation.
    pub geometry_bytes: u64,
    /// Frame uniform bytes uploaded once at preparation (excludes path compute).
    pub uniform_bytes: u64,
    /// Actual brush/auxiliary bytes uploaded for this immutable generation,
    /// including a required empty-record binding placeholder when applicable.
    pub material_bytes: u64,
    /// Actual registered brush records, excluding the legacy shared placeholder.
    pub material_brushes: u32,
    /// Actual auxiliary records, excluding an empty binding placeholder.
    pub material_records: u32,
    /// Ordered vector/text draw count (zero for empty scenes).
    pub draws: u32,
    /// Distinct path masks rasterized when this generation was prepared.
    pub rasterized_paths: u32,
    /// Owned R8 atlas bytes; zero for analytic-only generations.
    pub atlas_bytes: u64,
    /// Actual path coverage staging allocation for this preparation.
    pub atlas_staging_bytes: u64,
    /// Actual 96-byte glyph instances retained by this scene.
    pub glyph_instances: u32,
    /// Actual text style storage uploaded, including its required placeholder.
    pub text_style_bytes: u64,
    /// Actual outline, raster uniform, color bitmap and retained static text
    /// buffer upload bytes during preparation.
    pub glyph_upload_bytes: u64,
    /// Actual submitted glyph coverage requests during preparation.
    pub rasterized_glyphs: u64,
    /// Shared grayscale and color atlas residency, counted once per scene.
    pub glyph_atlas_bytes: u64,
    /// Original strided pixel payload supplied to actual image uploads.
    pub image_upload_bytes: u64,
    /// Distinct actual image texture storage, including generated mip levels.
    pub image_texture_bytes: u64,
    /// Actual GPU mip-generation render passes during preparation.
    pub image_mip_passes: u32,
    /// Original strided red/RGBA payload uploaded for retained coverage masks.
    pub mask_upload_bytes: u64,
    /// Distinct actual red/RGBA mask texture bytes referenced by this scene.
    pub mask_texture_bytes: u64,
    /// Immutable mask/chain bind groups uploaded for this scene.
    pub mask_bindings: u32,
}

/// GPU resources for a frozen scene and physical frame.
pub struct PreparedScene {
    device: wgpu::Device,
    final_target_paths: bool,
    _compile_only_owners: Vec<Arc<crate::picture_archive::ArchiveGeometryDraw>>,
    hatches: Option<hatch::PreparedHatches>,
    three_d: Option<three_d::PreparedThreeD>,
    frame_buffer: wgpu::Buffer,
    material_buffers: (wgpu::Buffer, wgpu::Buffer),
    _native_atlas_leases: Vec<Arc<crate::text::native_atlas::NativeAtlasPlan>>,
    _native_design_leases: Vec<Arc<crate::text::native_design_geometry::NativeDesignVectorPlan>>,
    owner: Arc<()>,
    vertices: wgpu::Buffer,
    indices: wgpu::Buffer,
    bindings: wgpu::BindGroup,
    atlas: wgpu::BindGroup,
    draws: Vec<DrawRange>,
    text: Option<text::PreparedText>,
    images: Option<image::PreparedImages>,
    image_source_owners: Option<Arc<image_ownership::ImageSourceOwners>>,
    masks: Option<mask::PreparedMasks>,
    frame: Frame,
    origin: [u32; 2],
    render_frame: RenderFrame,
    layers: LayerMetrics,
    groups: PreparedGroups,
    image_effects: Option<image_effect::PreparedImageEffects>,
    series: Option<series::PreparedSeries>,
    static_dxf: Option<static_dxf::PreparedStaticDxfDraws>,
    mesh3d_sources: Vec<Arc<crate::mesh3d::PreparedMesh3D>>,
    custom_grid: Option<custom_grid::PreparedCustomGrid>,
    color_filters: Option<color_filter::PreparedColorFilteredImages>,
    image_filters: Option<image_filter::PreparedImageFilteredImages>,
    shaders: Option<shader_effect::PreparedShaders>,
    managed_shaders: Option<managed_shader::PreparedManagedShaders>,
    shader_toys: Option<shader_toy::PreparedShaderToys>,
    owned_shaders: owned_shader::PreparedOwnedShaders,
    cached_pictures: cached_picture::PreparedCachedPictures,
    owned_shader_frame: u64,
    advanced: Option<advanced::PreparedAdvanced>,
    backdrops: Option<backdrop::PreparedBackdrops>,
    clears: Option<clear::PreparedClears>,
    metrics: UploadMetrics,
}

impl PreparedScene {
    fn draw_count(&self) -> Result<u32, Error> {
        let mut drawable = true;
        let mut count = 0u32;
        let mut blend = crate::scene::LayerBlend::SrcOver;
        for draw in &self.draws {
            if let DrawRange::State(index) = draw {
                let state = self
                    .masks
                    .as_ref()
                    .and_then(|m| m.states.get(*index))
                    .ok_or(Error::ResourceDomain)?;
                drawable = state.scissor[2] != 0 && state.scissor[3] != 0;
                blend = state.blend;
            } else if drawable
                && !matches!(draw, DrawRange::Advanced(_))
                && (!matches!(draw, DrawRange::HintedText(_, _, Some(_))) || blend.is_fixed())
            {
                let draws = if let DrawRange::Axis(i) = draw {
                    let child = self.groups.children.get(*i).ok_or(Error::ResourceDomain)?;
                    child
                        .scene
                        .metrics
                        .draws
                        .checked_add(child.clip.metrics().resolve_draws)
                        .ok_or(Error::Capacity)?
                } else if let DrawRange::StaticDxf(index) = draw {
                    self.static_dxf
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw_count(*index)?
                } else if let DrawRange::Series(index) = draw {
                    self.series
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw_count(*index)?
                } else if let DrawRange::BackdropMaterial(index) = draw {
                    let backdrops = self.backdrops.as_ref().ok_or(Error::ResourceDomain)?;
                    if backdrops.is_host(*index) {
                        0
                    } else {
                        backdrops.draw_count(*index)?
                    }
                } else if let DrawRange::ManagedShaderEffect(index) = draw {
                    self.managed_shaders
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw_count(*index)?
                } else if let DrawRange::ShaderToy(index) = draw {
                    self.shader_toys
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw_count(*index)?
                } else {
                    1
                };
                count = count.checked_add(draws).ok_or(Error::Capacity)?;
            }
        }
        if self.advanced.is_none() && self.groups.root.as_ref().is_some_and(|r| !r.fixed) {
            count = count.checked_add(1).ok_or(Error::Capacity)?;
        }
        let filters = self.color_filter_metrics();
        let image_filters = self.image_filter_metrics();
        let image_filter_draws =
            u32::try_from(image_filters.replay_draws).map_err(|_| Error::Capacity)?;
        count
            .checked_add(self.image_effect_metrics().blur_passes)
            .and_then(|v| v.checked_add(self.advanced_blend_metrics().render_passes))
            .and_then(|v| v.checked_add(filters.render_passes))
            .and_then(|v| v.checked_add(filters.compute_passes))
            .and_then(|v| v.checked_add(filters.mip_passes))
            .and_then(|v| v.checked_add(image_filter_draws))
            .ok_or(Error::Capacity)
    }
    /// Physical frame used when preparing this scene.
    pub fn frame(&self) -> Frame {
        self.frame
    }
    /// Actual isolated subtree preparation, excluding this root scene.
    pub fn layer_metrics(&self) -> LayerMetrics {
        self.layers
    }
    /// Actual destination-aware blend resources and per-replay passes.
    pub fn advanced_blend_metrics(&self) -> AdvancedBlendMetrics {
        self.advanced
            .as_ref()
            .map_or_else(AdvancedBlendMetrics::default, |a| a.metrics)
    }
    /// Actual preparation payload counts; target-storage Clear has separately
    /// reported per-replay uploads through `replay_metrics()`.
    pub fn metrics(&self) -> UploadMetrics {
        self.metrics
    }
}

/// A single-device vector/text/image renderer with immutable prepared generations.
pub struct Renderer {
    hatch: Option<hatch::HatchPipeline>,
    three_d: three_d::ThreeDState,
    owner: Arc<()>,
    device: wgpu::Device,
    queue: wgpu::Queue,
    pipeline: wgpu::RenderPipeline,
    draw_blends: blend::DrawBlendPipelines,
    format: wgpu::TextureFormat,
    brush: wgpu::Buffer,
    stops: wgpu::Buffer,
    atlas: wgpu::BindGroup,
    path_rasterizer: Option<PathRasterizer>,
    path_atlas: managed_atlas::ManagedPathAtlas,
    path_compiler: Arc<PathCompilationCache>,
    signed_winding_policy: crate::path::SignedWindingPolicy,
    materials: MaterialTable,
    text: Option<text::TextState>,
    text_tree_active: bool,
    text_options: crate::text::glyph::GlyphAtlasOptions,
    images: Option<image::ImageState>,
    image_effects: Option<image_effect::ImageEffectState>,
    series: Option<series::SeriesState>,
    static_dxf_engine: Option<crate::picture_archive::StaticDxfEngine>,
    mesh3d: Option<crate::mesh3d::Mesh3DEngine>,
    mesh3d_frame: Option<u64>,
    mesh3d_plans: mesh3d::Mesh3DPlans,
    custom_grid: Option<wgpu::RenderPipeline>,
    color_filters: Option<color_filter::ColorFilterState>,
    image_filters: Option<image_filter::ImageFilterState>,
    shader_engine: Option<crate::shader_effect::ShaderEffectEngine>,
    managed_shader_engine: Option<crate::shader_effect::ManagedShaderEngine>,
    shader_toys: Option<shader_toy::ShaderToyState>,
    owned_shaders: owned_shader::OwnedShaderState,
    cached_pictures: cached_picture::CachedPictureState,
    visuals: visual::VisualState,
    preparation_mask_depth: std::rc::Rc<std::cell::Cell<u16>>,
    owned_shader_completed: std::sync::atomic::AtomicU64,
    masks: Option<mask::MaskState>,
    materialized_masks: Option<materialized_mask::MaterialMaskState>,
    effects: Option<crate::effects::EffectEngine>,
    advanced: Option<advanced::AdvancedState>,
    backdrop_state: backdrop::BackdropState,
    axis_clip: Option<axis_clip::AxisClipState>,
    clear: Option<clear::ClearPipeline>,
    image_sampling: Option<crate::image::ImageSamplingPath>,
    group_copy: Option<wgpu::RenderPipeline>,
    image_preference: crate::image::ImageSamplingPreference,
}

impl Renderer {
    /// Compile the canonical vector pipeline for a single-sample target format.
    ///
    /// Device and queue must come from the same wgpu device request. This
    /// constructor does not allocate text, path-compute or effect pipelines.
    pub async fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        format: wgpu::TextureFormat,
    ) -> Result<Self, Error> {
        Self::new_with_pipeline_cache(device, queue, format, None).await
    }

    /// Compile the canonical vector pipeline for a single-sample target format using an optional
    /// `wgpu::PipelineCache` for faster startup on drivers that support binary pipeline caching.
    pub async fn new_with_pipeline_cache(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        format: wgpu::TextureFormat,
        cache: Option<&wgpu::PipelineCache>,
    ) -> Result<Self, Error> {
        if !matches!(
            format,
            wgpu::TextureFormat::Rgba8Unorm
                | wgpu::TextureFormat::Bgra8Unorm
                | wgpu::TextureFormat::Rgba8UnormSrgb
                | wgpu::TextureFormat::Bgra8UnormSrgb
                | wgpu::TextureFormat::Rgba16Float
        ) {
            return Err(Error::InvalidInput);
        }
        let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
        let module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("ProGPU canonical Vector.wgsl"),
            source: wgpu::ShaderSource::Wgsl(shaders::VECTOR.into()),
        });
        let attributes = wgpu::vertex_attr_array![0 => Float32x2, 1 => Float32x4, 2 => Float32x2,
            3 => Float32, 4 => Float32x2, 5 => Float32, 6 => Float32, 7 => Float32];
        let pipeline_layout = layout::pipeline(device, layout::Family::Vector, None);
        let pipeline = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("ProGPU analytic vector"),
            layout: Some(&pipeline_layout),
            vertex: wgpu::VertexState {
                module: &module,
                entry_point: Some("vs_main"),
                compilation_options: Default::default(),
                buffers: &[Some(wgpu::VertexBufferLayout {
                    array_stride: size_of::<VectorVertex>() as u64,
                    step_mode: wgpu::VertexStepMode::Vertex,
                    attributes: &attributes,
                })],
            },
            primitive: wgpu::PrimitiveState::default(),
            depth_stencil: None,
            multisample: wgpu::MultisampleState::default(),
            fragment: Some(wgpu::FragmentState {
                module: &module,
                entry_point: Some("fs_main_unmasked"),
                compilation_options: Default::default(),
                targets: &[Some(wgpu::ColorTargetState {
                    format,
                    blend: Some(wgpu::BlendState::ALPHA_BLENDING),
                    write_mask: wgpu::ColorWrites::ALL,
                })],
            }),
            multiview_mask: None,
            cache,
        });
        // Check pipeline compilation before asking for its inferred layouts.
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
        let mut brush_bytes = [0u8; 256];
        brush_bytes[4..8].copy_from_slice(&1.0f32.to_ne_bytes());
        let brush = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("ProGPU default solid brush"),
            contents: &brush_bytes,
            usage: wgpu::BufferUsages::STORAGE,
        });
        let stops = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("ProGPU empty gradient stops"),
            contents: &[0; 32],
            usage: wgpu::BufferUsages::STORAGE,
        });
        // The shared general entry requires an atlas binding, even for analytic
        // shapes. Its one-texel placeholder never substitutes a missing path.
        let texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("ProGPU analytic placeholder"),
            size: wgpu::Extent3d {
                width: 1,
                height: 1,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::R8Unorm,
            usage: wgpu::TextureUsages::TEXTURE_BINDING,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let view = texture.create_view(&Default::default());
        let sampler = device.create_sampler(&wgpu::SamplerDescriptor::default());
        let atlas = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU analytic atlas binding"),
            layout: &pipeline.get_bind_group_layout(1),
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::Sampler(&sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::TextureView(&view),
                },
            ],
        });
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        Ok(Self {
            hatch: None,
            three_d: three_d::ThreeDState::default(),
            owner: Arc::new(()),
            device: device.clone(),
            queue: queue.clone(),
            pipeline,
            draw_blends: Default::default(),
            format,
            brush,
            stops,
            atlas,
            path_rasterizer: None,
            path_atlas: managed_atlas::ManagedPathAtlas::new(device),
            path_compiler: Arc::default(),
            signed_winding_policy: Default::default(),
            materials: MaterialTable::default(),
            text: None,
            text_tree_active: false,
            text_options: Default::default(),
            images: None,
            image_effects: None,
            series: None,
            static_dxf_engine: None,
            mesh3d: None,
            mesh3d_frame: None,
            mesh3d_plans: Default::default(),
            custom_grid: None,
            color_filters: None,
            image_filters: None,
            shader_engine: None,
            managed_shader_engine: None,
            shader_toys: None,
            owned_shaders: Default::default(),
            cached_pictures: Default::default(),
            visuals: Default::default(),
            preparation_mask_depth: Default::default(),
            owned_shader_completed: Default::default(),
            masks: None,
            materialized_masks: None,
            effects: None,
            advanced: None,
            backdrop_state: Default::default(),
            axis_clip: None,
            clear: None,
            image_sampling: None,
            group_copy: None,
            image_preference: Default::default(),
        })
    }

    /// Freeze and upload geometry for a physical target. On failure no scene is
    /// published. All byte/index/device limits are checked before allocation.
    pub fn prepare(&self, mesh: &Mesh, frame: Frame) -> Result<PreparedScene, Error> {
        if mesh
            .vertices()
            .iter()
            .any(|v| matches!(v.shape_type, 4.0 | 1004.0))
        {
            return Err(Error::InvalidInput);
        }
        self.prepare_geometry(mesh, frame.into(), None, None)
    }

    /// Select original inline/staged signed-path execution for future scene preparation.
    /// Existing prepared scenes retain their original atlas generations.
    pub fn set_signed_winding_policy(&mut self, policy: crate::path::SignedWindingPolicy) {
        self.signed_winding_policy = policy;
        if let Some(rasterizer) = &mut self.path_rasterizer {
            rasterizer.set_signed_winding_policy(policy);
        }
    }
    /// Whether the optional path compute pipeline has been initialized.
    pub fn path_pipeline_is_initialized(&self) -> bool {
        self.path_rasterizer
            .as_ref()
            .is_some_and(PathRasterizer::has_pipeline)
    }

    /// Configure the maximum dimension of the managed path coverage atlas.
    /// A size change starts a fresh residency generation; prepared scenes keep
    /// their exact original texture, geometry and sampling coordinates.
    pub fn configure_path_atlas(&mut self, maximum_dimension: u32) -> Result<(), Error> {
        self.path_atlas.configure(maximum_dimension)
    }

    /// Completed coverage allocations on the actual device owned by this renderer.
    pub fn path_atlas_residency(&self) -> PathAtlasResidency {
        self.path_atlas.residency()
    }

    /// Share a bounded CPU compiler with canvas and retained input preparation.
    pub fn set_path_compilation_cache(&mut self, compiler: Arc<PathCompilationCache>) {
        self.path_compiler = compiler;
    }

    /// Create a new managed GPU generation on a replacement device and queue.
    /// Retained CPU scenes can be prepared again on the returned renderer.
    /// Previous prepared scenes and external GPU sources belong to the old device.
    pub async fn recreate_for_device(
        &self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        adapter: &wgpu::AdapterInfo,
    ) -> Result<Self, Error> {
        if device == &self.device {
            return Err(Error::ResourceDomain);
        }
        let mut replacement = Self::new(device, queue, self.format).await?;
        let maximum = self
            .path_atlas
            .maximum()
            .min(device.limits().max_texture_dimension_2d);
        if maximum > 4 {
            replacement.configure_path_atlas(maximum)?;
        }
        replacement.configure_text_atlas(self.text_options)?;
        replacement.set_signed_winding_policy(self.signed_winding_policy);
        replacement.set_path_compilation_cache(self.path_compiler.clone());
        if self.image_sampling.is_some() {
            replacement.configure_image_sampling(self.image_preference, adapter)?;
        }
        if self.effects.is_some() {
            replacement.configure_effects(ExecutionPreference::NativeCompute)?;
        }
        if self.color_filters.is_some() {
            replacement.configure_color_filters(ExecutionPreference::NativeCompute)?;
        }
        if self.image_filters.is_some() {
            replacement.configure_image_filters(ExecutionPreference::NativeCompute)?;
        }
        Ok(replacement)
    }

    fn compile_managed_scene(
        &mut self,
        scene: &Scene,
        frame: RenderFrame,
    ) -> Result<(CompiledScene, Option<managed_atlas::Plan>), Error> {
        let mut plan = None;
        let atlas = &self.path_atlas;
        let policy = self.signed_winding_policy;
        let frame_number = self.owned_shaders.frame_number();
        let compiled = scene.compile_for_target_with_atlas(
            frame.dpi_scale,
            &mut self.materials,
            self.image_sampling
                .unwrap_or(crate::image::ImageSamplingPath::NativeSampler),
            frame.mask_depth != 0,
            PathFrame::Managed,
            &mut |paths| {
                if paths.is_empty() {
                    return AtlasLayout::new([]);
                }
                let (layout, candidate) = atlas.plan(paths, policy, frame_number)?;
                plan = Some(candidate);
                Ok(layout)
            },
        )?;
        Ok((compiled, plan))
    }

    /// Compile and prepare an ordered mixed scene at the actual target frame.
    /// Path compute is initialized only when the scene contains path commands.
    pub async fn prepare_scene(
        &mut self,
        scene: &Scene,
        frame: Frame,
    ) -> Result<PreparedScene, Error> {
        self.prepare_target_scene(scene, RenderFrame::from(frame))
            .await
    }

    /// Prepare an explicit offscreen target before any source path raster
    /// decision. Original sharp path specialization remains atlas-based here.
    pub async fn prepare_capture_scene(
        &mut self,
        scene: &Scene,
        frame: Frame,
    ) -> Result<PreparedScene, Error> {
        let mut target = RenderFrame::from(frame);
        target.mask_depth = self
            .preparation_mask_depth
            .get()
            .checked_add(1)
            .ok_or(Error::Capacity)?;
        self.prepare_target_scene(scene, target).await
    }

    async fn prepare_target_scene(
        &mut self,
        scene: &Scene,
        target: RenderFrame,
    ) -> Result<PreparedScene, Error> {
        let transaction = owned_shader::OwnedShaderFrame::begin(self)?;
        let result = transaction
            .renderer
            .prepare_target_scene_inner(scene, target)
            .await?;
        transaction.commit()?;
        Ok(result)
    }
    async fn prepare_target_scene_inner(
        &mut self,
        scene: &Scene,
        target: RenderFrame,
    ) -> Result<PreparedScene, Error> {
        let _target_depth = self.enter_target_depth(target);
        self.preflight_owned_shaders(scene, target)?;
        self.preflight_backdrops(scene, target)?;
        target.uniforms(self.device.limits().max_texture_dimension_2d)?;
        self.preflight_shaders(scene, target)?;
        self.preflight_managed_shaders(scene, target)?;
        self.preflight_shader_toys(scene, target)?;
        if scene.layer_depth() != 0 {
            self.preflight_layers(scene, target)?;
        } else {
            let (static_bytes, static_passes) = self.preflight_static_dxf(scene, target)?;
            let (mesh_bytes, mesh_passes) = self.preflight_mesh3d(scene)?;
            let (effect_bytes, effect_passes) = self.preflight_image_effects(scene)?;
            let (filter_bytes, filter_passes) = self.preflight_color_filters(scene)?;
            let (image_filter_bytes, image_filter_passes) = self.preflight_image_filters(scene)?;
            let (cached_bytes, cached_passes) = self.preflight_cached_pictures(scene, target)?;
            let (states, changes) = scene.compile_states(target.dpi_scale)?;
            self.validate_mask_states(&states)?;
            let (mask_bytes, mask_passes) =
                self.mask_resource_cost(scene, &states, &changes, target)?;
            if static_bytes
                + mesh_bytes
                + effect_bytes
                + mask_bytes
                + filter_bytes
                + image_filter_bytes
                + cached_bytes
                > 512 * 1024 * 1024
                || static_passes
                    + mesh_passes
                    + effect_passes
                    + mask_passes
                    + filter_passes
                    + image_filter_passes
                    + cached_passes
                    > 16384
            {
                return Err(Error::Capacity);
            }
        }
        let mut transaction =
            text::TreePreparation::new(self, scene.has_axis_clips() && scene.has_tree_text());
        transaction.start();
        let mut prepared = transaction
            .renderer
            .prepare_layer_tree(scene, target, None, None)
            .await?;
        transaction.finish(&mut prepared).await?;
        Ok(prepared)
    }

    async fn prepare_flat_scene(
        &mut self,
        scene: &Scene,
        frame: RenderFrame,
        groups: PreparedGroups,
    ) -> Result<PreparedScene, Error> {
        let (resolved, mesh3d) = self.prepare_mesh3d_scene(scene).await?;
        let scene = resolved.as_ref();
        let mut prepared = if scene.has_text() {
            let (states, _) = scene.compile_states(frame.dpi_scale)?;
            self.validate_mask_states(&states)?;
            self.prepare_text_scene(scene, frame, groups).await?
        } else {
            let (compiled, atlas) = self.compile_managed_scene(scene, frame)?;
            self.prepare_compiled_geometry(&compiled, frame, groups, atlas)
                .await?
        };
        prepared.attach_mesh3d(mesh3d)?;
        Ok(prepared)
    }

    /// Upload a CPU-compiled immutable generation. Exact DPI must match the
    /// compilation; changing paint or geometry requires a new generation.
    /// Paths are deduplicated and populated in one atlas/compute submission,
    /// then mixed with analytic commands in one painter-ordered indexed draw.
    pub async fn prepare_compiled(
        &mut self,
        compiled: &CompiledScene,
        frame: Frame,
    ) -> Result<PreparedScene, Error> {
        if !compiled.glyphs.is_empty() {
            return Err(Error::ResourceDomain);
        }
        self.prepare_compiled_geometry(compiled, frame.into(), PreparedGroups::default(), None)
            .await
    }

    async fn prepare_compiled_geometry(
        &mut self,
        compiled: &CompiledScene,
        frame: RenderFrame,
        groups: PreparedGroups,
        atlas: Option<managed_atlas::Plan>,
    ) -> Result<PreparedScene, Error> {
        let frame = RenderFrame {
            camera: compiled.camera,
            ..frame
        };
        if compiled.final_target_paths && frame.mask_depth != 0 {
            return Err(Error::ResourceDomain);
        }
        if compiled.dpi_scale().to_bits() != frame.dpi_scale.to_bits() {
            return Err(Error::InvalidInput);
        }
        self.validate_geometry(&compiled.mesh, frame)?;
        self.validate_masks(compiled)?;
        self.validate_hatches(compiled)?;
        self.validate_three_d(compiled)?;
        self.validate_shaders(compiled, frame)?;
        self.validate_managed_shaders(compiled, frame)?;
        self.validate_shader_toys(compiled, frame)?;
        self.validate_backdrops(compiled, frame)?;
        let (static_bytes, static_passes) = self.validate_static_dxf(compiled, frame)?;
        let (mask_bytes, mask_passes) = self.compiled_mask_cost(compiled, frame)?;
        let (effect_bytes, effect_passes) = self.validate_image_effects(compiled)?;
        let (filter_bytes, filter_passes) = self.validate_color_filters(compiled)?;
        let (image_filter_bytes, image_filter_passes) = self.validate_image_filters(compiled)?;
        if static_bytes + mask_bytes + effect_bytes + filter_bytes + image_filter_bytes
            > 512 * 1024 * 1024
            || static_passes + mask_passes + effect_passes + filter_passes + image_filter_passes
                > 16384
        {
            return Err(Error::Capacity);
        }
        self.validate_materials(&compiled.mesh, Some(compiled.materials()))?;
        if compiled.atlas_size() > self.device.limits().max_texture_dimension_2d {
            return Err(Error::Capacity);
        }
        let mut prepared = if compiled.rasters.is_empty() {
            self.prepare_geometry(&compiled.mesh, frame, None, Some(compiled.materials()))?
        } else {
            if self.path_rasterizer.is_none() {
                let mut rasterizer = if atlas.is_some() {
                    PathRasterizer::new_managed(&self.device, &self.queue).await?
                } else {
                    PathRasterizer::new(&self.device, &self.queue, ExecutionPreference::Automatic)
                        .await?
                };
                rasterizer.set_signed_winding_policy(self.signed_winding_policy);
                self.path_rasterizer = Some(rasterizer);
            }
            let rasterizer = self
                .path_rasterizer
                .as_mut()
                .ok_or(Error::UnsupportedExecution)?;
            let atlas = if let Some(plan) = atlas {
                self.path_atlas
                    .realize(rasterizer, &compiled.rasters, &compiled.layout, plan)
                    .await?
            } else {
                let requests: Vec<_> = compiled
                    .rasters
                    .iter()
                    .map(|raster| (&raster.path, raster.request))
                    .collect();
                rasterizer.prepare_programs(&requests).await?;
                rasterizer.rasterize_atlas(&requests)?
            };
            self.prepare_geometry(
                &compiled.mesh,
                frame,
                Some(&atlas),
                Some(compiled.materials()),
            )?
        };
        prepared
            ._native_atlas_leases
            .try_reserve_exact(compiled.native_atlas_leases.len())
            .map_err(|_| Error::Capacity)?;
        prepared
            ._native_atlas_leases
            .extend(compiled.native_atlas_leases.iter().cloned());
        prepared
            ._native_design_leases
            .try_reserve_exact(compiled.native_design_leases.len())
            .map_err(|_| Error::Capacity)?;
        prepared
            ._native_design_leases
            .extend(compiled.native_design_leases.iter().cloned());
        prepared
            ._compile_only_owners
            .try_reserve_exact(compiled.compile_only_owners.len())
            .map_err(|_| Error::Capacity)?;
        prepared
            ._compile_only_owners
            .extend(compiled.compile_only_owners.iter().cloned());
        prepared.image_source_owners = Some(image_ownership::ImageSourceOwners::capture(compiled));
        prepared.groups = groups;
        self.prepare_images(compiled, frame, &mut prepared).await?;
        self.prepare_hatches(compiled, &mut prepared).await?;
        self.prepare_three_d(compiled, frame, &mut prepared).await?;
        self.prepare_masks(compiled, frame, &mut prepared).await?;
        self.prepare_static_dxf(compiled, frame, &mut prepared)
            .await?;
        self.prepare_draw_blends(compiled, &prepared).await?;
        self.prepare_clears(compiled, &mut prepared).await?;
        self.prepare_series(compiled, frame, &mut prepared).await?;
        self.prepare_custom_grid(compiled, &mut prepared).await?;
        self.prepare_image_effects(compiled, frame, &mut prepared)
            .await?;
        self.prepare_shaders(compiled, frame, &mut prepared).await?;
        self.prepare_managed_shaders(compiled, frame, &mut prepared)
            .await?;
        self.prepare_shader_toys(compiled, frame, &mut prepared)
            .await?;
        self.prepare_color_filters(compiled, frame, &mut prepared)
            .await?;
        self.prepare_image_filters(compiled, frame, &mut prepared)
            .await?;
        self.prepare_backdrops(compiled, frame, &mut prepared)
            .await?;
        self.prepare_advanced(compiled, frame, &mut prepared)
            .await?;
        self.finish_groups(&mut prepared).await?;
        prepared.draws = compiled.draws.clone();
        prepared.final_target_paths = compiled.final_target_paths;
        prepared.metrics.draws = prepared.draw_count()?;
        Ok(prepared)
    }

    fn validate_materials(&self, mesh: &Mesh, page: Option<&MaterialPage>) -> Result<(), Error> {
        let count = page.map_or(0, |p| p.brushes().len()).max(1);
        if mesh.vertices().iter().any(|v| {
            !v.brush_index.is_finite()
                || v.brush_index < 0.0
                || v.brush_index.fract() != 0.0
                || v.brush_index >= count as f32
        }) {
            return Err(Error::InvalidInput);
        }
        if let Some(page) = page {
            let limits = self.device.limits();
            let brush_bytes = page
                .brushes()
                .len()
                .max(1)
                .checked_mul(size_of::<GpuBrush>())
                .ok_or(Error::Capacity)? as u64;
            let record_bytes = page
                .records()
                .len()
                .max(1)
                .checked_mul(size_of::<GpuGradientStop>())
                .ok_or(Error::Capacity)? as u64;
            if [brush_bytes, record_bytes].into_iter().any(|size| {
                size > limits.max_buffer_size || size > limits.max_storage_buffer_binding_size
            }) {
                return Err(Error::Capacity);
            }
        }
        Ok(())
    }

    fn validate_geometry(&self, mesh: &Mesh, frame: RenderFrame) -> Result<Uniforms, Error> {
        let limits = self.device.limits();
        let uniforms = frame.uniforms(limits.max_texture_dimension_2d)?;
        u32::try_from(mesh.indices().len()).map_err(|_| Error::Capacity)?;
        if std::mem::size_of_val(mesh.vertices()) as u64 > limits.max_buffer_size
            || std::mem::size_of_val(mesh.indices()) as u64 > limits.max_buffer_size
        {
            return Err(Error::Capacity);
        }
        // Native geometry preserves finite-input overflow. Reject that at the
        // GPU publication boundary, without changing original geometry bits.
        if mesh.vertices().iter().any(|v| {
            bytemuck::cast_slice::<_, f32>(std::slice::from_ref(v))
                .iter()
                .any(|f| !f.is_finite())
        }) {
            return Err(Error::InvalidInput);
        }
        Ok(uniforms)
    }

    fn prepare_geometry(
        &self,
        mesh: &Mesh,
        frame: RenderFrame,
        coverage: Option<&CoverageAtlas>,
        materials: Option<&MaterialPage>,
    ) -> Result<PreparedScene, Error> {
        let uniforms = self.validate_geometry(mesh, frame)?;
        self.validate_materials(mesh, materials)?;
        if coverage.is_some_and(|atlas| atlas.device != self.device) {
            return Err(Error::ResourceDomain);
        }
        let index_count = u32::try_from(mesh.indices().len()).map_err(|_| Error::Capacity)?;
        let vertices = bytemuck::cast_slice(mesh.vertices());
        let indices = bytemuck::cast_slice(mesh.indices());
        let atlas = if let Some(coverage) = coverage {
            let view = coverage.texture().create_view(&Default::default());
            let sampler = self.device.create_sampler(&wgpu::SamplerDescriptor {
                label: Some("ProGPU path atlas sampler"),
                min_filter: wgpu::FilterMode::Linear,
                mag_filter: wgpu::FilterMode::Linear,
                ..Default::default()
            });
            self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU retained path atlas binding"),
                layout: &self.pipeline.get_bind_group_layout(1),
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::Sampler(&sampler),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(&view),
                    },
                ],
            })
        } else {
            self.atlas.clone()
        };
        let buffer = |label, contents: &[u8], usage| {
            self.device
                .create_buffer_init(&wgpu::util::BufferInitDescriptor {
                    label: Some(label),
                    contents: if contents.is_empty() {
                        &[0; 4]
                    } else {
                        contents
                    },
                    usage,
                })
        };
        let vertex_buffer = buffer(
            "ProGPU retained vertices",
            vertices,
            wgpu::BufferUsages::VERTEX,
        );
        let index_buffer = buffer(
            "ProGPU retained indices",
            indices,
            wgpu::BufferUsages::INDEX,
        );
        let uniform_buffer = buffer(
            "ProGPU immutable frame",
            bytemuck::bytes_of(&uniforms),
            wgpu::BufferUsages::UNIFORM,
        );
        let material_buffers = materials
            .filter(|page| !page.brushes().is_empty())
            .map(|page| {
                let brushes = buffer(
                    "ProGPU retained material brushes",
                    bytemuck::cast_slice(page.brushes()),
                    wgpu::BufferUsages::STORAGE,
                );
                let records = buffer(
                    "ProGPU retained material auxiliary records",
                    if page.records().is_empty() {
                        &[0; 32]
                    } else {
                        bytemuck::cast_slice(page.records())
                    },
                    wgpu::BufferUsages::STORAGE,
                );
                (brushes, records)
            });
        let (brushes, records) = material_buffers
            .as_ref()
            .map_or((&self.brush, &self.stops), |(brushes, records)| {
                (brushes, records)
            });
        let bindings = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU immutable scene bindings"),
            layout: &self.pipeline.get_bind_group_layout(0),
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: uniform_buffer.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: brushes.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: records.as_entire_binding(),
                },
            ],
        });
        Ok(PreparedScene {
            device: self.device.clone(),
            final_target_paths: false,
            _compile_only_owners: Vec::new(),
            hatches: None,
            three_d: None,
            frame_buffer: uniform_buffer,
            material_buffers: (brushes.clone(), records.clone()),
            _native_design_leases: Vec::new(),
            _native_atlas_leases: Vec::new(),
            owner: self.owner.clone(),
            vertices: vertex_buffer,
            indices: index_buffer,
            bindings,
            atlas,
            draws: if index_count == 0 {
                Vec::new()
            } else {
                vec![DrawRange::Vector(0..index_count)]
            },
            text: None,
            images: None,
            image_source_owners: None,
            masks: None,
            frame: frame.frame,
            origin: frame.origin,
            render_frame: frame,
            layers: LayerMetrics::default(),
            groups: PreparedGroups::default(),
            image_effects: None,
            series: None,
            static_dxf: None,
            mesh3d_sources: Vec::new(),
            custom_grid: None,
            color_filters: None,
            image_filters: None,
            shaders: None,
            managed_shaders: None,
            shader_toys: None,
            owned_shaders: Default::default(),
            cached_pictures: Default::default(),
            owned_shader_frame: self.owned_shaders.frame_number(),
            advanced: None,
            backdrops: None,
            clears: None,
            metrics: UploadMetrics {
                geometry_bytes: (vertices.len() + indices.len()) as u64,
                uniform_bytes: size_of::<Uniforms>() as u64,
                material_bytes: material_buffers
                    .as_ref()
                    .map_or(0, |(brushes, records)| brushes.size() + records.size()),
                material_brushes: materials.map_or(0, |p| p.brushes().len() as u32),
                material_records: materials.map_or(0, |p| p.records().len() as u32),
                draws: u32::from(index_count != 0),
                rasterized_paths: coverage.map_or(0, CoverageAtlas::rasterized_tiles),
                atlas_bytes: coverage.map_or(0, |a| {
                    u64::from(a.texture().width()) * u64::from(a.texture().height())
                }),
                atlas_staging_bytes: coverage.map_or(0, CoverageAtlas::staging_bytes),
                ..Default::default()
            },
        })
    }

    /// Render one frozen scene in painter order, without CPU readback. Explicit
    /// target-storage Clear retains its original 16-byte upload per occurrence.
    ///
    /// The caller supplies a same-device, single-sample view with the configured
    /// format and the prepared physical extent. wgpu validates target compatibility.
    pub fn render(
        &self,
        scene: &PreparedScene,
        target: &wgpu::TextureView,
        clear: wgpu::Color,
    ) -> Result<Option<wgpu::SubmissionIndex>, Error> {
        Ok(self
            .render_with_metrics(scene, target, clear)?
            .submission_index)
    }

    /// Submit one retained frame and return actual encoded draw/upload counts.
    pub fn render_with_metrics(
        &self,
        scene: &PreparedScene,
        target: &wgpu::TextureView,
        clear: wgpu::Color,
    ) -> Result<RenderSubmission, Error> {
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU frame"),
            });
        let metrics = self.encode_with_metrics(&mut encoder, scene, target, clear)?;
        let submission_index = self.queue.submit([encoder.finish()]);
        scene.retain_submitted_images(&self.queue);
        self.submitted_owned_shader_frame(scene);
        Ok(RenderSubmission {
            submission_index,
            metrics,
        })
    }

    /// Encode an ordered scene into a caller-owned same-device encoder. The
    /// target must match the scene's actual frame and renderer format. This
    /// allows capture, effects and composition to share one submission.
    pub fn encode(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        scene: &PreparedScene,
        target: &wgpu::TextureView,
        clear: wgpu::Color,
    ) -> Result<(), Error> {
        self.encode_with_metrics(encoder, scene, target, clear)
            .map(|_| ())
    }

    /// Encode the complete immutable scene and report its actual command work.
    /// Counts describe encoded commands, not GPU completion or pixel qualification.
    pub fn encode_with_metrics(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        scene: &PreparedScene,
        target: &wgpu::TextureView,
        clear: wgpu::Color,
    ) -> Result<ReplayMetrics, Error> {
        if scene.fixed_target() || !Arc::ptr_eq(&self.owner, &scene.owner) {
            return Err(Error::ResourceDomain);
        }
        if !self.is_scene_current(scene) {
            return Err(Error::ResourceDomain);
        }
        if ![clear.r, clear.g, clear.b, clear.a]
            .iter()
            .all(|v| v.is_finite())
        {
            return Err(Error::InvalidInput);
        }
        let mut mesh_blurs = crate::mesh3d::EncodedMesh3DBlurs::default();
        scene.encode_mesh3d_sources(encoder, &mut mesh_blurs)?;
        if let Some(filters) = &scene.color_filters {
            filters.encode_sources(encoder)?;
        }
        if let Some(filters) = &scene.image_filters {
            filters.encode_sources(self, encoder)?;
        }
        if let Some(effects) = &scene.image_effects {
            effects.encode_sources(encoder);
        }
        if let Some(advanced) = &scene.advanced {
            self.encode_advanced(
                encoder,
                scene,
                advanced,
                target,
                wgpu::LoadOp::Clear(clear),
                &mut mesh_blurs,
            )?;
        } else {
            let actual = scene.groups.root.as_ref().map_or(target, |r| &r.view);
            self.encode_span(
                encoder,
                scene,
                actual,
                wgpu::LoadOp::Clear(clear),
                0..scene.draws.len(),
                None,
                &mut mesh_blurs,
            )?;
            if let Some(root) = &scene.groups.root {
                root.copy(encoder, target)?;
            }
        }
        let mut metrics = scene.replay_metrics();
        metrics.draws = metrics
            .draws
            .checked_sub(mesh_blurs.skipped())
            .ok_or(Error::Capacity)?;
        Ok(metrics)
    }

    /// Replay into actual existing target storage without clearing it. This is
    /// the source-paint boundary for initialized AA groups. Destination-aware
    /// scenes first copy those exact bytes to their owned root, then preserve
    /// existing painter order. Target must be same-device and alpha-preserving.
    pub fn encode_loaded(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        scene: &PreparedScene,
        target: &wgpu::Texture,
    ) -> Result<ReplayMetrics, Error> {
        self.encode_loaded_inner(encoder, scene, target, &mut Default::default())
    }

    fn encode_loaded_inner(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        scene: &PreparedScene,
        target: &wgpu::Texture,
        mesh_blurs: &mut crate::mesh3d::EncodedMesh3DBlurs,
    ) -> Result<ReplayMetrics, Error> {
        if !self.is_scene_current(scene) {
            return Err(Error::ResourceDomain);
        }
        if target.dimension() != wgpu::TextureDimension::D2
            || target.depth_or_array_layers() != 1
            || target.sample_count() != 1
            || target.format() != self.format
            || [target.width(), target.height()] != [scene.frame.width, scene.frame.height]
            || !target
                .usage()
                .contains(wgpu::TextureUsages::RENDER_ATTACHMENT)
            || (scene.advanced.is_some() && !target.usage().contains(wgpu::TextureUsages::COPY_SRC))
        {
            return Err(Error::InvalidInput);
        }
        if let Some(root) = &scene.groups.root
            && root.fixed
            && root.image.texture() != target
        {
            return Err(Error::ResourceDomain);
        }
        // Deferred AA children already own this exact attachment view. Keep
        // replay free of per-child view creation; public loaded targets retain
        // their separate caller-owned texture boundary.
        let caller_view = (!scene.fixed_target()).then(|| {
            target.create_view(&wgpu::TextureViewDescriptor {
                mip_level_count: Some(1),
                ..Default::default()
            })
        });
        let view = caller_view
            .as_ref()
            .or_else(|| scene.groups.root.as_ref().map(|r| &r.view))
            .ok_or(Error::ResourceDomain)?;
        let copy_target = scene
            .advanced
            .as_ref()
            .map(|a| &a.root_texture)
            .or_else(|| scene.groups.root.as_ref().map(|r| r.image.texture()));
        let copy = copy_target.filter(|t| *t != target);
        if let Some(copy) = copy {
            if !target.usage().contains(wgpu::TextureUsages::COPY_SRC) {
                return Err(Error::InvalidInput);
            }
            encoder.copy_texture_to_texture(
                target.as_image_copy(),
                copy.as_image_copy(),
                wgpu::Extent3d {
                    width: scene.frame.width,
                    height: scene.frame.height,
                    depth_or_array_layers: 1,
                },
            );
        }
        let skipped = mesh_blurs.skipped();
        scene.encode_mesh3d_sources(encoder, mesh_blurs)?;
        if let Some(filters) = &scene.color_filters {
            filters.encode_sources(encoder)?;
        }
        if let Some(filters) = &scene.image_filters {
            filters.encode_sources(self, encoder)?;
        }
        if let Some(effects) = &scene.image_effects {
            effects.encode_sources(encoder);
        }
        if let Some(advanced) = &scene.advanced {
            self.encode_advanced(
                encoder,
                scene,
                advanced,
                view,
                wgpu::LoadOp::Load,
                mesh_blurs,
            )?;
        } else {
            let actual = scene.groups.root.as_ref().map_or(view, |r| &r.view);
            self.encode_span(
                encoder,
                scene,
                actual,
                wgpu::LoadOp::Load,
                0..scene.draws.len(),
                None,
                mesh_blurs,
            )?;
            if let Some(root) = &scene.groups.root
                && !root.fixed
            {
                root.copy(encoder, view)?;
            }
        }
        let mut metrics = scene.replay_metrics();
        metrics.draws = metrics
            .draws
            .checked_sub(mesh_blurs.skipped() - skipped)
            .ok_or(Error::Capacity)?;
        if copy.is_some() {
            metrics.texture_copy_bytes +=
                u64::from(scene.frame.width) * u64::from(scene.frame.height) * 4;
        }
        Ok(metrics)
    }

    #[allow(clippy::too_many_arguments)] // One immutable painter span and its original attachment/scope state.
    fn encode_draw_span(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        scene: &PreparedScene,
        target: &wgpu::TextureView,
        load: wgpu::LoadOp<wgpu::Color>,
        range: std::ops::Range<usize>,
        initial_state: Option<usize>,
    ) -> Result<(), Error> {
        {
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("ProGPU ordered scene pass"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: target,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load,
                        store: wgpu::StoreOp::Store,
                    },
                })],
                ..Default::default()
            });
            let mut draw_state = initial_state
                .map(|index| {
                    scene
                        .masks
                        .as_ref()
                        .and_then(|m| m.states.get(index))
                        .ok_or(Error::ResourceDomain)
                })
                .transpose()?;
            for draw in &scene.draws[range] {
                if let DrawRange::State(index) = draw {
                    draw_state = Some(
                        scene
                            .masks
                            .as_ref()
                            .ok_or(Error::ResourceDomain)?
                            .states
                            .get(*index)
                            .ok_or(Error::ResourceDomain)?,
                    );
                    continue;
                }
                // Live advanced draws are separate ordered passes. Entries left
                // inside a span were proven disjoint from their actual scissor.
                if matches!(
                    draw,
                    DrawRange::Advanced(_) | DrawRange::Clear(_) | DrawRange::Axis(_)
                ) {
                    continue;
                }
                if let Some(state) = draw_state {
                    let [x, y, width, height] = state.scissor;
                    if width == 0 || height == 0 {
                        continue;
                    }
                    pass.set_scissor_rect(x, y, width, height);
                } else {
                    // Shader quad clipping belongs to that one draw. Restore
                    // the parent rectangle before the next unscoped command.
                    pass.set_scissor_rect(0, 0, scene.frame.width, scene.frame.height);
                }
                if let DrawRange::ThreeDLine(range) | DrawRange::ThreeDAcis(range) = draw {
                    scene.three_d.as_ref().ok_or(Error::ResourceDomain)?.draw(
                        &mut pass,
                        scene,
                        range.clone(),
                        matches!(draw, DrawRange::ThreeDAcis(_)),
                    )?;
                    continue;
                }
                if let DrawRange::Hatch(range) = draw {
                    scene.hatches.as_ref().ok_or(Error::ResourceDomain)?.draw(
                        &mut pass,
                        scene,
                        range.clone(),
                    );
                    continue;
                }
                if let DrawRange::BackdropMaterial(index) = draw {
                    scene
                        .backdrops
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw(&mut pass, *index, None)?;
                    continue;
                }
                if let DrawRange::ShaderEffect(index) = draw {
                    scene.shaders.as_ref().ok_or(Error::ResourceDomain)?.draw(
                        &mut pass,
                        *index,
                        draw_state.map(|s| s.scissor),
                    )?;
                    continue;
                }
                if let DrawRange::ManagedShaderEffect(index) = draw {
                    scene
                        .managed_shaders
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw(&mut pass, *index, draw_state.map(|s| s.scissor))?;
                    continue;
                }
                if let DrawRange::ShaderToy(index) = draw {
                    scene
                        .shader_toys
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw(&mut pass, &scene.vertices, &scene.indices, *index)?;
                    continue;
                }
                if let DrawRange::CustomGrid(range) = draw {
                    scene
                        .custom_grid
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw(&mut pass, scene, range.clone());
                    continue;
                }
                if let DrawRange::StaticDxf(index) = draw {
                    scene
                        .static_dxf
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw(&mut pass, *index)?;
                    continue;
                }
                if let DrawRange::Series(index) = draw {
                    scene
                        .series
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw(&mut pass, *index)?;
                    continue;
                }
                if let DrawRange::ImageEffect(index) = draw {
                    scene
                        .image_effects
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw(&mut pass, *index)?;
                    continue;
                }
                let masked = draw_state.and_then(|state| state.binding.as_ref());
                let blend =
                    draw_state.map_or(crate::scene::LayerBlend::SrcOver, |state| state.blend);
                if let DrawRange::ImageColor(range, binding, matrix) = draw {
                    scene
                        .images
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw_color(&mut pass, range.clone(), *binding, *matrix, masked)?;
                    continue;
                }
                if let DrawRange::ImageFilteredImage(index) = draw {
                    scene
                        .image_filters
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw(&mut pass, *index, masked)?;
                    continue;
                }
                if let DrawRange::ColorFilteredImage(index) = draw {
                    scene
                        .color_filters
                        .as_ref()
                        .ok_or(Error::ResourceDomain)?
                        .draw(&mut pass, *index, masked)?;
                    continue;
                }
                if let DrawRange::HintedText(range, vertex_count, binding) = draw {
                    if binding.is_some() && !blend.is_fixed() {
                        // Nonempty sources are consumed at this exact painter
                        // position by the destination executor; empty sources skip.
                        continue;
                    }
                    let state = self.text.as_ref().ok_or(Error::ResourceDomain)?;
                    let text = scene.text.as_ref().ok_or(Error::ResourceDomain)?;
                    let texture = binding
                        .map(|index| {
                            scene
                                .images
                                .as_ref()
                                .and_then(|images| images.bindings.get(index))
                                .ok_or(Error::ResourceDomain)
                        })
                        .transpose()?;
                    let source_premultiplied = binding
                        .map(|index| {
                            scene
                                .images
                                .as_ref()
                                .ok_or(Error::ResourceDomain)?
                                .source_premultiplied(index)
                        })
                        .transpose()?
                        .unwrap_or(false);
                    state.hinted.as_ref().ok_or(Error::ResourceDomain)?.draw(
                        &mut pass,
                        text,
                        range.clone(),
                        *vertex_count,
                        masked,
                        texture,
                        self.draw_blends.get(
                            blend::Family::Hinted,
                            blend,
                            masked.is_some(),
                            source_premultiplied,
                        )?,
                        None,
                        source_premultiplied,
                    )?;
                    continue;
                }
                let masked_pipeline = if masked.is_some() {
                    let index = match draw {
                        DrawRange::Vector(_) => 0,
                        DrawRange::Text(_) => 1,
                        DrawRange::Image(..) | DrawRange::Advanced(_) => 2,
                        _ => unreachable!(),
                    };
                    Some(
                        scene
                            .masks
                            .as_ref()
                            .and_then(|m| m.pipelines[index].as_ref())
                            .ok_or(Error::ResourceDomain)?,
                    )
                } else {
                    None
                };
                match draw {
                    DrawRange::State(_)
                    | DrawRange::Hatch(_)
                    | DrawRange::ThreeDLine(_)
                    | DrawRange::ThreeDAcis(_)
                    | DrawRange::HintedText(..)
                    | DrawRange::CustomGrid(_)
                    | DrawRange::StaticDxf(_)
                    | DrawRange::Series(_)
                    | DrawRange::ImageEffect(_)
                    | DrawRange::ShaderEffect(_)
                    | DrawRange::ManagedShaderEffect(_)
                    | DrawRange::ShaderToy(_)
                    | DrawRange::ImageColor(..)
                    | DrawRange::ColorFilteredImage(_)
                    | DrawRange::ImageFilteredImage(_) => unreachable!(),
                    DrawRange::Advanced(_)
                    | DrawRange::Clear(_)
                    | DrawRange::Axis(_)
                    | DrawRange::BackdropMaterial(_) => {
                        unreachable!()
                    }
                    DrawRange::Vector(range) => {
                        pass.set_pipeline(
                            self.draw_blends
                                .get(blend::Family::Vector, blend, masked.is_some(), false)?
                                .unwrap_or_else(|| masked_pipeline.unwrap_or(&self.pipeline)),
                        );
                        pass.set_bind_group(0, &scene.bindings, &[]);
                        pass.set_bind_group(1, &scene.atlas, &[]);
                        if let Some(mask) = masked {
                            pass.set_bind_group(2, mask, &[]);
                        }
                        pass.set_vertex_buffer(0, scene.vertices.slice(..));
                        pass.set_index_buffer(scene.indices.slice(..), wgpu::IndexFormat::Uint32);
                        pass.draw_indexed(range.clone(), 0, 0..1);
                    }
                    DrawRange::Text(range) => {
                        let state = self.text.as_ref().ok_or(Error::ResourceDomain)?;
                        let text = scene.text.as_ref().ok_or(Error::ResourceDomain)?;
                        pass.set_pipeline(
                            self.draw_blends
                                .get(blend::Family::Text, blend, masked.is_some(), false)?
                                .unwrap_or_else(|| masked_pipeline.unwrap_or(&state.pipeline)),
                        );
                        pass.set_bind_group(0, &text.bindings, &[]);
                        pass.set_bind_group(1, &text.atlas, &[]);
                        if let Some(mask) = masked {
                            pass.set_bind_group(2, mask, &[]);
                        }
                        pass.set_vertex_buffer(0, text.instances.slice(..));
                        pass.draw(0..6, range.clone());
                    }
                    DrawRange::Image(range, binding, blend) => {
                        let images = scene.images.as_ref().ok_or(Error::ResourceDomain)?;
                        let binding = images.bindings.get(*binding).ok_or(Error::ResourceDomain)?;
                        let pipeline = if *blend == crate::scene::LayerBlend::SrcOver {
                            masked_pipeline.unwrap_or(&images.pipeline)
                        } else {
                            images
                                .composites
                                .get(&(*blend, masked.is_some()))
                                .ok_or(Error::ResourceDomain)?
                        };
                        pass.set_pipeline(pipeline);
                        pass.set_bind_group(0, &images.uniforms, &[]);
                        pass.set_bind_group(1, binding, &[]);
                        if let Some(mask) = masked {
                            pass.set_bind_group(2, mask, &[]);
                        }
                        pass.set_vertex_buffer(0, images.vertices.slice(..));
                        pass.set_index_buffer(images.indices.slice(..), wgpu::IndexFormat::Uint32);
                        pass.draw_indexed(range.clone(), 0, 0..1);
                    }
                }
            }
        }
        Ok(())
    }
}

/// Actual admitted color-target storage, independent of R8 coverage and the
/// original fixed RGBA8 compute-filter outputs. Overflow rejects before allocation.
fn target_texture_bytes(format: wgpu::TextureFormat, size: [u32; 2]) -> Result<u64, Error> {
    let texel = match format {
        wgpu::TextureFormat::Rgba16Float => 8,
        wgpu::TextureFormat::Rgba8Unorm
        | wgpu::TextureFormat::Bgra8Unorm
        | wgpu::TextureFormat::Rgba8UnormSrgb
        | wgpu::TextureFormat::Bgra8UnormSrgb => 4,
        _ => return Err(Error::UnsupportedExecution),
    };
    u64::from(size[0])
        .checked_mul(u64::from(size[1]))
        .and_then(|v| v.checked_mul(texel))
        .ok_or(Error::Capacity)
}

/// Pending Khronos Vulkan `VkDriverId` for Google VROOOM.
pub const GOOGLE_VROOOM_DRIVER_ID: u32 = 39;

/// Google PCI/Khronos vendor ID reported by VROOOM.
pub const GOOGLE_VROOOM_VENDOR_ID: u32 = 0x1AE0;

/// Conformance version currently reported by VROOOM 0.1.0 per Vulkan Section 4.1.
pub const GOOGLE_VROOOM_CONFORMANCE_VERSION: &str = "0.0.0.0";

/// Telemetry prefix used to mark software-rendered presentation paths.
pub const SOFTWARE_TELEMETRY_PREFIX: &str = "[Software:";

/// Controls how CPU software Vulkan/WebGPU drivers participate in adapter selection.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum SoftwareDriverPreference {
    /// Rank hardware GPUs strictly above CPU software adapters; prefer VROOOM then Lavapipe among CPU adapters.
    #[default]
    Auto,
    /// Prefer or require Google VROOOM when selecting a software CPU adapter.
    PreferVrooom,
    /// Prefer or require Mesa Lavapipe / llvmpipe when selecting a software CPU adapter.
    PreferLavapipe,
    /// Reject all CPU software adapters.
    DisallowSoftware,
}

/// Identifies the concrete software Vulkan/WebGPU driver for a CPU adapter.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum SoftwareDriverKind {
    /// Hardware or non-CPU adapter.
    None,
    /// Google VROOOM software Vulkan 1.4 ICD.
    GoogleVrooom,
    /// Mesa Lavapipe / llvmpipe software driver.
    MesaLavapipe,
    /// Microsoft WARP software rasterizer.
    MicrosoftWarp,
    /// Google SwiftShader software rasterizer.
    SwiftShader,
    /// Any other CPU software adapter.
    OtherSoftware,
}

/// Adapter discovery and software-driver policy mirrored across Rust, C++20, and C#.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct AdapterSelectionPolicy {
    /// Requested wgpu backend mask (`Backends::all()` for automatic discovery).
    pub backends: wgpu::Backends,
    /// When true, restricts adapter selection strictly to `wgpu::DeviceType::Cpu`.
    pub force_fallback_adapter: bool,
    /// Software CPU driver preference (`Auto`, `PreferVrooom`, `PreferLavapipe`, or `DisallowSoftware`).
    pub software_driver: SoftwareDriverPreference,
}

impl Default for AdapterSelectionPolicy {
    fn default() -> Self {
        Self {
            backends: wgpu::Backends::all(),
            force_fallback_adapter: false,
            software_driver: SoftwareDriverPreference::Auto,
        }
    }
}

/// Diagnostics for a selected WebGPU adapter, including software telemetry and hardware-qualification status.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct AdapterSelectionDiagnostics {
    /// Adapter device name reported by `wgpu`.
    pub name: String,
    /// Backend API (`Vulkan`, `Metal`, `Dx12`, `Gl`, etc.).
    pub backend: wgpu::Backend,
    /// Physical device class (`DiscreteGpu`, `IntegratedGpu`, `VirtualGpu`, `Cpu`, `Other`).
    pub device_type: wgpu::DeviceType,
    /// Driver name reported by `wgpu`.
    pub driver: String,
    /// Driver info string reported by `wgpu`.
    pub driver_info: String,
    /// PCI / Khronos vendor ID.
    pub vendor: u32,
    /// PCI / driver device ID.
    pub device: u32,
    /// Identified software driver family (`None` for hardware adapters).
    pub software_driver: SoftwareDriverKind,
    /// Explicit software telemetry tag (`""` for hardware adapters).
    pub software_telemetry_tag: String,
    /// True only for non-CPU adapters without software telemetry tags.
    pub hardware_qualified: bool,
}

impl AdapterSelectionDiagnostics {
    /// Builds adapter diagnostics from `wgpu::AdapterInfo`.
    #[must_use]
    pub fn from_adapter_info(info: &wgpu::AdapterInfo) -> Self {
        let software_driver = identify_software_driver(
            info.device_type,
            &info.name,
            &info.driver,
            &info.driver_info,
            0,
        );
        let software_telemetry_tag = format_software_telemetry_tag(
            info.device_type,
            &info.name,
            &info.driver,
            &info.driver_info,
            0,
        )
        .to_string();
        let hardware_qualified =
            is_hardware_qualification_admissible(&software_telemetry_tag, info.device_type);
        Self {
            name: info.name.clone(),
            backend: info.backend,
            device_type: info.device_type,
            driver: info.driver.clone(),
            driver_info: info.driver_info.clone(),
            vendor: info.vendor,
            device: info.device,
            software_driver,
            software_telemetry_tag,
            hardware_qualified,
        }
    }

    /// Formats an observed presentation path label with explicit software telemetry when on CPU.
    #[must_use]
    pub fn format_observed_presentation_path(&self, base_path: &str) -> String {
        format_observed_presentation_path(base_path, self.device_type, &self.software_telemetry_tag)
    }
}

/// Parses a backend string (`PROGPU_WGPU_BACKEND` / `WGPU_BACKEND`) into `wgpu::Backends`.
pub fn parse_wgpu_backends(value: Option<&str>) -> Result<wgpu::Backends, Error> {
    let Some(raw) = value.map(str::trim).filter(|s| !s.is_empty()) else {
        return Ok(wgpu::Backends::all());
    };
    match raw.to_ascii_lowercase().as_str() {
        "auto" | "automatic" | "all" => Ok(wgpu::Backends::all()),
        "vulkan" | "vk" => Ok(wgpu::Backends::VULKAN),
        "gl" | "gles" | "opengl" => Ok(wgpu::Backends::GL),
        "metal" | "mtl" => Ok(wgpu::Backends::METAL),
        "dx12" | "d3d12" => Ok(wgpu::Backends::DX12),
        _ => Err(Error::InvalidInput),
    }
}

/// Parses a software-driver preference string (`auto`, `vrooom`, `lavapipe`, `disallow`).
pub fn parse_software_driver_preference(
    value: Option<&str>,
) -> Result<SoftwareDriverPreference, Error> {
    let Some(raw) = value.map(str::trim).filter(|s| !s.is_empty()) else {
        return Ok(SoftwareDriverPreference::Auto);
    };
    match raw.to_ascii_lowercase().as_str() {
        "auto" | "automatic" => Ok(SoftwareDriverPreference::Auto),
        "vrooom" | "google-vrooom" | "google_vrooom" => Ok(SoftwareDriverPreference::PreferVrooom),
        "lavapipe" | "llvmpipe" | "mesa" | "mesa-lavapipe" => {
            Ok(SoftwareDriverPreference::PreferLavapipe)
        }
        "disallow" | "disallow-software" | "hardware-only" | "none" => {
            Ok(SoftwareDriverPreference::DisallowSoftware)
        }
        _ => Err(Error::InvalidInput),
    }
}

impl AdapterSelectionPolicy {
    /// Reads `PROGPU_WGPU_BACKEND` / `WGPU_BACKEND`, `PROGPU_SOFTWARE_ADAPTER`, and `PROGPU_SOFTWARE_DRIVER`.
    pub fn from_env() -> Result<Self, Error> {
        let backend_raw = std::env::var("PROGPU_WGPU_BACKEND")
            .ok()
            .filter(|s| !s.trim().is_empty())
            .or_else(|| std::env::var("WGPU_BACKEND").ok());
        let backends = parse_wgpu_backends(backend_raw.as_deref())?;

        let sw_adapter_raw = std::env::var("PROGPU_SOFTWARE_ADAPTER").ok();
        let sw_trimmed = sw_adapter_raw.as_deref().map(str::trim).unwrap_or("");
        let sw_lower = sw_trimmed.to_ascii_lowercase();
        let force_fallback_adapter = !sw_lower.is_empty()
            && !matches!(
                sw_lower.as_str(),
                "0" | "false"
                    | "auto"
                    | "automatic"
                    | "off"
                    | "disallow"
                    | "disallow-software"
                    | "hardware-only"
                    | "none"
            );

        let sw_driver_raw = std::env::var("PROGPU_SOFTWARE_DRIVER")
            .ok()
            .filter(|s| !s.trim().is_empty());
        let software_driver = if let Some(explicit) = sw_driver_raw.as_deref() {
            parse_software_driver_preference(Some(explicit))?
        } else if matches!(sw_lower.as_str(), "" | "0" | "false" | "1" | "true" | "off") {
            SoftwareDriverPreference::Auto
        } else {
            parse_software_driver_preference(Some(sw_trimmed))?
        };

        Ok(Self {
            backends,
            force_fallback_adapter,
            software_driver,
        })
    }

    /// Parses `--software-adapter`, `--software-adapter=<driver>`, and `--software-driver=<driver>` flags.
    pub fn apply_cli_args<'a, I>(&mut self, args: I) -> Result<(), Error>
    where
        I: IntoIterator<Item = &'a str>,
    {
        let mut iter = args.into_iter();
        while let Some(arg) = iter.next() {
            if arg.eq_ignore_ascii_case("--software-adapter") {
                self.force_fallback_adapter = true;
            } else if let Some(value) = arg
                .strip_prefix("--software-adapter=")
                .or_else(|| arg.strip_prefix("--SOFTWARE-ADAPTER="))
            {
                let pref = parse_software_driver_preference(Some(value))?;
                self.software_driver = pref;
                self.force_fallback_adapter = pref != SoftwareDriverPreference::DisallowSoftware;
            } else if let Some(value) = arg.strip_prefix("--software-driver=") {
                self.software_driver = parse_software_driver_preference(Some(value))?;
            } else if arg.eq_ignore_ascii_case("--software-driver")
                && let Some(next) = iter.next()
            {
                self.software_driver = parse_software_driver_preference(Some(next))?;
            }
        }
        Ok(())
    }

    /// Returns the `wgpu::InstanceFlags` required for this policy.
    /// When software drivers (including Google VROOOM `conformanceVersion = 0.0.0.0`) are
    /// permitted, enables `ALLOW_UNDERLYING_NONCOMPLIANT_ADAPTER` so `wgpu-hal` exposes
    /// VROOOM to the ranking policy while hardware GPUs still strictly outrank CPU adapters.
    #[must_use]
    pub const fn instance_flags(self) -> wgpu::InstanceFlags {
        match self.software_driver {
            SoftwareDriverPreference::DisallowSoftware => wgpu::InstanceFlags::empty(),
            SoftwareDriverPreference::Auto
            | SoftwareDriverPreference::PreferVrooom
            | SoftwareDriverPreference::PreferLavapipe => {
                wgpu::InstanceFlags::ALLOW_UNDERLYING_NONCOMPLIANT_ADAPTER
            }
        }
    }
}

/// Ranks `wgpu::DeviceType` so hardware GPUs strictly outrank `Cpu` during default discovery
/// (`DiscreteGpu=4 > IntegratedGpu=3 > VirtualGpu=2 > Other=1 > Cpu=0`).
#[must_use]
pub const fn rank_device_type(device_type: wgpu::DeviceType) -> i32 {
    match device_type {
        wgpu::DeviceType::DiscreteGpu => 4,
        wgpu::DeviceType::IntegratedGpu => 3,
        wgpu::DeviceType::VirtualGpu => 2,
        wgpu::DeviceType::Other => 1,
        wgpu::DeviceType::Cpu => 0,
    }
}

fn contains_ascii_ci(haystack: &str, needle: &str) -> bool {
    haystack
        .to_ascii_lowercase()
        .contains(&needle.to_ascii_lowercase())
}

/// Identifies the software Vulkan/WebGPU driver for a CPU adapter (`None` for hardware adapters).
#[must_use]
pub fn identify_software_driver(
    device_type: wgpu::DeviceType,
    name: &str,
    driver: &str,
    driver_info: &str,
    driver_id: u32,
) -> SoftwareDriverKind {
    if device_type != wgpu::DeviceType::Cpu {
        return SoftwareDriverKind::None;
    }
    if driver_id == GOOGLE_VROOOM_DRIVER_ID
        || contains_ascii_ci(name, "vrooom")
        || contains_ascii_ci(driver, "vrooom")
        || contains_ascii_ci(driver_info, "vrooom")
    {
        return SoftwareDriverKind::GoogleVrooom;
    }
    if contains_ascii_ci(name, "lavapipe")
        || contains_ascii_ci(name, "llvmpipe")
        || contains_ascii_ci(driver, "lavapipe")
        || contains_ascii_ci(driver, "llvmpipe")
        || contains_ascii_ci(driver_info, "lavapipe")
        || contains_ascii_ci(driver_info, "llvmpipe")
    {
        return SoftwareDriverKind::MesaLavapipe;
    }
    if contains_ascii_ci(name, "warp")
        || contains_ascii_ci(name, "microsoft basic render")
        || contains_ascii_ci(driver, "warp")
        || contains_ascii_ci(driver, "microsoft basic render")
        || contains_ascii_ci(driver_info, "warp")
        || contains_ascii_ci(driver_info, "microsoft basic render")
    {
        return SoftwareDriverKind::MicrosoftWarp;
    }
    if contains_ascii_ci(name, "swiftshader")
        || contains_ascii_ci(driver, "swiftshader")
        || contains_ascii_ci(driver_info, "swiftshader")
    {
        return SoftwareDriverKind::SwiftShader;
    }
    SoftwareDriverKind::OtherSoftware
}

/// Scores an adapter candidate under `policy`. Returns `-1` when rejected.
/// Under non-forced discovery, every hardware adapter scores `>= 100` while every CPU adapter
/// scores `<= 40`, preventing `VK_ADD_DRIVER_FILES` from shadowing hardware GPUs.
#[must_use]
pub fn score_adapter_candidate(
    info: &wgpu::AdapterInfo,
    policy: AdapterSelectionPolicy,
    driver_id: u32,
) -> i32 {
    if policy.force_fallback_adapter {
        if policy.software_driver == SoftwareDriverPreference::DisallowSoftware
            || info.device_type != wgpu::DeviceType::Cpu
        {
            return -1;
        }
        let kind = identify_software_driver(
            info.device_type,
            &info.name,
            &info.driver,
            &info.driver_info,
            driver_id,
        );
        return match policy.software_driver {
            SoftwareDriverPreference::PreferVrooom => {
                if kind == SoftwareDriverKind::GoogleVrooom {
                    100
                } else {
                    -1
                }
            }
            SoftwareDriverPreference::PreferLavapipe => {
                if kind == SoftwareDriverKind::MesaLavapipe {
                    100
                } else {
                    -1
                }
            }
            _ => match kind {
                SoftwareDriverKind::GoogleVrooom => 60,
                SoftwareDriverKind::MesaLavapipe => 50,
                SoftwareDriverKind::MicrosoftWarp => 40,
                SoftwareDriverKind::SwiftShader => 30,
                _ => 20,
            },
        };
    }

    if info.device_type == wgpu::DeviceType::Cpu {
        if policy.software_driver == SoftwareDriverPreference::DisallowSoftware {
            return -1;
        }
        let kind = identify_software_driver(
            info.device_type,
            &info.name,
            &info.driver,
            &info.driver_info,
            driver_id,
        );
        return match policy.software_driver {
            SoftwareDriverPreference::PreferVrooom => {
                if kind == SoftwareDriverKind::GoogleVrooom {
                    40
                } else {
                    10
                }
            }
            SoftwareDriverPreference::PreferLavapipe => {
                if kind == SoftwareDriverKind::MesaLavapipe {
                    40
                } else {
                    10
                }
            }
            _ => match kind {
                SoftwareDriverKind::GoogleVrooom => 30,
                SoftwareDriverKind::MesaLavapipe => 25,
                SoftwareDriverKind::MicrosoftWarp => 20,
                SoftwareDriverKind::SwiftShader => 15,
                _ => 10,
            },
        };
    }

    rank_device_type(info.device_type) * 100
}

/// Formats the explicit software telemetry tag (`""` for non-CPU adapters).
#[must_use]
pub fn format_software_telemetry_tag(
    device_type: wgpu::DeviceType,
    name: &str,
    driver: &str,
    driver_info: &str,
    driver_id: u32,
) -> &'static str {
    if device_type != wgpu::DeviceType::Cpu {
        return "";
    }
    match identify_software_driver(device_type, name, driver, driver_info, driver_id) {
        SoftwareDriverKind::GoogleVrooom => "[Software: Google VROOOM CPU 0.0.0.0]",
        SoftwareDriverKind::MesaLavapipe => "[Software: Mesa Lavapipe CPU]",
        SoftwareDriverKind::MicrosoftWarp => "[Software: Microsoft WARP CPU]",
        SoftwareDriverKind::SwiftShader => "[Software: SwiftShader CPU]",
        SoftwareDriverKind::OtherSoftware | SoftwareDriverKind::None => "[Software: CPU]",
    }
}

/// Appends the explicit software telemetry tag to an observed presentation path label when on CPU.
#[must_use]
pub fn format_observed_presentation_path(
    base_path: &str,
    device_type: wgpu::DeviceType,
    telemetry_tag: &str,
) -> String {
    if device_type != wgpu::DeviceType::Cpu
        || telemetry_tag.is_empty()
        || base_path.contains(SOFTWARE_TELEMETRY_PREFIX)
    {
        return base_path.to_string();
    }
    if base_path.is_empty() {
        telemetry_tag.to_string()
    } else {
        format!("{base_path} {telemetry_tag}")
    }
}

/// Returns true only when the adapter and observed presentation path are admissible for
/// hardware-only qualification gates. Software adapters and `[Software:` labels are always rejected.
#[must_use]
pub fn is_hardware_qualification_admissible(
    observed_presentation_path: &str,
    device_type: wgpu::DeviceType,
) -> bool {
    device_type != wgpu::DeviceType::Cpu
        && !observed_presentation_path.contains(SOFTWARE_TELEMETRY_PREFIX)
}

/// Selects the highest-ranked `wgpu::Adapter` on `instance` satisfying `policy` using 100% safe `wgpu` APIs.
#[cfg(not(target_arch = "wasm32"))]
pub async fn select_adapter(
    instance: &wgpu::Instance,
    compatible_surface: Option<&wgpu::Surface<'_>>,
    policy: AdapterSelectionPolicy,
) -> Result<(wgpu::Adapter, AdapterSelectionDiagnostics), Error> {
    if policy.force_fallback_adapter
        && policy.software_driver == SoftwareDriverPreference::DisallowSoftware
    {
        return Err(Error::UnsupportedExecution);
    }

    let adapters = instance.enumerate_adapters(policy.backends).await;
    let mut best: Option<(i32, wgpu::Adapter, AdapterSelectionDiagnostics)> = None;
    for adapter in adapters {
        if let Some(surface) = compatible_surface
            && !adapter.is_surface_supported(surface)
        {
            continue;
        }
        let info = adapter.get_info();
        let score = score_adapter_candidate(&info, policy, 0);
        if score < 0 {
            continue;
        }
        let diag = AdapterSelectionDiagnostics::from_adapter_info(&info);
        if best
            .as_ref()
            .is_none_or(|(best_score, _, _)| score > *best_score)
        {
            best = Some((score, adapter, diag));
        }
    }

    best.map(|(_, adapter, diag)| (adapter, diag))
        .ok_or(Error::UnsupportedExecution)
}

/// Computes `wgpu::Limits` suitable for `ProGPU` rendering on `adapter` without exceeding
/// adapter-advertised ceilings (for example, Google VROOOM 0.1.0 exposes `max_color_attachments = 5`
/// and `max_storage_buffers_in_fragment_stage = 6` while `wgpu::Limits::default()` requests `8`).
#[must_use]
pub fn recommended_device_limits(adapter: &wgpu::Adapter) -> wgpu::Limits {
    adapter.limits()
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn physical_frame_preserves_projection_and_rejects_overflow() {
        let frame = Frame {
            width: 640,
            height: 480,
            dpi_scale: 2.0,
        };
        let u = frame.uniforms(8192).unwrap();
        assert_eq!(u.canvas_size, [320.0, 240.0]);
        assert_eq!(u.pad1, [-640.0, -480.0]);
        assert_eq!(u.projection[0], 2.0 / 320.0);
        for dpi_scale in [0.0, -1.0, f32::NAN, f32::INFINITY, f32::from_bits(1)] {
            assert!(Frame { dpi_scale, ..frame }.uniforms(8192).is_err());
        }
        assert!(Frame { width: 0, ..frame }.uniforms(8192).is_err());
        assert!(frame.uniforms(32).is_err());
    }

    #[test]
    fn hardware_adapters_strictly_outrank_cpu_under_default_discovery() {
        let make_info = |device_type, name: &str, driver: &str| wgpu::AdapterInfo {
            name: name.to_string(),
            vendor: 0,
            device: 0,
            device_type,
            device_pci_bus_id: String::new(),
            driver: driver.to_string(),
            driver_info: String::new(),
            backend: wgpu::Backend::Vulkan,
            subgroup_min_size: 4,
            subgroup_max_size: 64,
            transient_saves_memory: None,
            limit_bucket: None,
        };
        let discrete = make_info(wgpu::DeviceType::DiscreteGpu, "NVIDIA RTX", "NVIDIA");
        let integrated = make_info(wgpu::DeviceType::IntegratedGpu, "Intel Iris", "Intel");
        let virtual_gpu = make_info(wgpu::DeviceType::VirtualGpu, "VirtIO GPU", "Mesa");
        let vrooom = make_info(
            wgpu::DeviceType::Cpu,
            "VROOOM (Vulkan Rust Out-of-Order Machine, W=64)",
            "VROOOM",
        );
        let lavapipe = make_info(wgpu::DeviceType::Cpu, "llvmpipe", "llvmpipe");

        let default_policy = AdapterSelectionPolicy::default();
        assert!(
            score_adapter_candidate(&discrete, default_policy, 0)
                > score_adapter_candidate(&integrated, default_policy, 0)
        );
        assert!(
            score_adapter_candidate(&integrated, default_policy, 0)
                > score_adapter_candidate(&virtual_gpu, default_policy, 0)
        );
        assert!(
            score_adapter_candidate(&virtual_gpu, default_policy, 0)
                > score_adapter_candidate(&vrooom, default_policy, GOOGLE_VROOOM_DRIVER_ID)
        );
        assert!(
            score_adapter_candidate(&vrooom, default_policy, GOOGLE_VROOOM_DRIVER_ID)
                > score_adapter_candidate(&lavapipe, default_policy, 0)
        );

        let forced_vrooom = AdapterSelectionPolicy {
            backends: wgpu::Backends::VULKAN,
            force_fallback_adapter: true,
            software_driver: SoftwareDriverPreference::PreferVrooom,
        };
        assert_eq!(score_adapter_candidate(&discrete, forced_vrooom, 0), -1);
        assert_eq!(score_adapter_candidate(&lavapipe, forced_vrooom, 0), -1);
        assert_eq!(
            score_adapter_candidate(&vrooom, forced_vrooom, GOOGLE_VROOOM_DRIVER_ID),
            100
        );

        let vrooom_diag = AdapterSelectionDiagnostics::from_adapter_info(&vrooom);
        assert_eq!(
            vrooom_diag.software_driver,
            SoftwareDriverKind::GoogleVrooom
        );
        assert_eq!(
            vrooom_diag.software_telemetry_tag,
            "[Software: Google VROOOM CPU 0.0.0.0]"
        );
        assert!(!vrooom_diag.hardware_qualified);
        let path = vrooom_diag.format_observed_presentation_path("DawnVulkanXlib");
        assert_eq!(path, "DawnVulkanXlib [Software: Google VROOOM CPU 0.0.0.0]");
        assert!(!is_hardware_qualification_admissible(
            &path,
            wgpu::DeviceType::Cpu
        ));
        assert!(!is_hardware_qualification_admissible(
            &path,
            wgpu::DeviceType::DiscreteGpu
        ));
    }
}
