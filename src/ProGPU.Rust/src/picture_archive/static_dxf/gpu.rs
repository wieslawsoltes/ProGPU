//! Shared static geometry/coverage uploads and original ordered target execution.
use super::*;
use crate::{
    image::ImageSampling,
    path::{CoverageAtlas, ExecutionPath, ExecutionPreference, PathRasterizer},
    renderer::shader_toy::{PreparedShaderToys, ShaderToyState},
    scene::LayerBlend,
    shader_effect::ManagedShaderMask,
    vector::{GpuBrush, GpuGradientStop},
};
use bytemuck::{Pod, Zeroable};
use std::{collections::HashMap, sync::Weak};
use wgpu::util::DeviceExt;
mod pipeline;
mod text;
use pipeline::Pipeline;

/// Actual static target. The mask is an already-resolved original target-local
/// record/texture owner; this boundary performs no mask-source callbacks.
#[derive(Clone, Debug)]
pub struct StaticDxfTarget {
    /// Actual physical and logical target frame of this replay.
    pub frame: super::super::StaticHatchTarget,
    /// Blend mode applied by admitted vector and text draws.
    pub blend: LayerBlend,
    /// Already-resolved target-local mask and its actual texture owner.
    pub mask: Option<Arc<ManagedShaderMask>>,
}
impl StaticDxfTarget {
    /// Validate the target and confirm that any mask belongs to its exact frame and device.
    pub fn validate(&self, device: &wgpu::Device) -> Result<(), Error> {
        self.frame.validate(device)?;
        if let Some(mask) = &self.mask {
            if mask.target().size != self.frame.size || mask.target().origin != [0; 2] {
                return Err(Error::ResourceDomain);
            }
            if let Some(image) = mask.image()
                && image.device() != device
            {
                return Err(Error::ResourceDomain);
            }
        }
        Ok(())
    }
    fn uniforms(&self) -> Uniforms {
        let model = self.frame.model_to_screen();
        Uniforms {
            projection: self.frame.projection.0,
            mvp: model.0,
            view: Matrix4::IDENTITY.0,
            canvas_size: self.frame.canvas_size,
            dpi: self.frame.dpi_scale,
            padding: 0.0,
            origin: [0.0; 2],
            scales: model.stroke_scales().unwrap_or([0.0; 2]),
        }
    }
}
#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct Uniforms {
    projection: [[f32; 4]; 4],
    mvp: [[f32; 4]; 4],
    view: [[f32; 4]; 4],
    canvas_size: [f32; 2],
    dpi: f32,
    padding: f32,
    origin: [f32; 2],
    scales: [f32; 2],
}
const _: () = assert!(size_of::<Uniforms>() == 224);

/// Actual compilation, residency, and target preparation counters for static DXF.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct StaticDxfMetrics {
    /// Number of original retained source commands.
    pub source_commands: u32,
    /// Count of encoded vector draw ranges.
    pub vector_draws: u32,
    /// Count of encoded hatch draw ranges.
    pub hatch_draws: u32,
    /// Count of encoded dedicated ACIS draw ranges.
    pub acis_draws: u32,
    /// Count of dedicated Line3D ranges replayed from the live vector stream.
    pub line_3d_draws: u32,
    /// Dedicated ShaderToy draws using the receiving compositor's vector stream.
    pub shader_toy_draws: u32,
    /// Count of encoded glyph-atlas text ranges.
    pub text_draws: u32,
    /// Count of encoded retained analytic glyph draw ranges.
    pub retained_glyph_draws: u32,
    /// Bytes uploaded for static text and retained glyph buffers.
    pub text_upload_bytes: u64,
    /// Bytes attributed to retained glyph-atlas textures.
    pub glyph_texture_bytes: u64,
    /// Number of original path raster requests.
    pub path_rasters: u32,
    /// Bytes uploaded for static vertices and indices.
    pub geometry_upload_bytes: u64,
    /// Bytes uploaded for static material buffers.
    pub material_upload_bytes: u64,
    /// Bytes uploaded for static hatch boundary buffers.
    pub boundary_upload_bytes: u64,
    /// Bytes uploaded for static ACIS record and edge buffers.
    pub acis_upload_bytes: u64,
    /// Bytes uploaded for destination frame uniforms.
    pub uniform_upload_bytes: u64,
    /// Bytes uploaded for target-local mask uniforms.
    pub mask_uniform_upload_bytes: u64,
    /// Resident bytes attributed to the immutable static generation.
    pub static_resident_bytes: u64,
    /// Bytes attributed to retained path coverage textures.
    pub coverage_texture_bytes: u64,
    /// Count of reuses of an existing uploaded generation.
    pub generation_cache_hits: u32,
}
impl StaticDxfMetrics {
    /// Sum the actual draw range counts across the retained rendering families.
    pub fn draw_count(self) -> u64 {
        u64::from(self.vector_draws)
            + u64::from(self.hatch_draws)
            + u64::from(self.acis_draws)
            + u64::from(self.line_3d_draws)
            + u64::from(self.shader_toy_draws)
            + u64::from(self.text_draws)
            + u64::from(self.retained_glyph_draws)
    }
    fn source(source: &StaticDxfBuffer) -> Self {
        Self {
            source_commands: source.source().commands.len() as u32,
            vector_draws: source
                .batches()
                .iter()
                .filter(|b| b.kind == StaticDxfBatchKind::Vector && !b.indices.is_empty())
                .count() as u32,
            hatch_draws: source
                .batches()
                .iter()
                .filter(|b| b.kind == StaticDxfBatchKind::Hatch && !b.indices.is_empty())
                .count() as u32,
            acis_draws: source
                .batches()
                .iter()
                .filter(|b| b.kind == StaticDxfBatchKind::Acis && !b.indices.is_empty())
                .count() as u32,
            line_3d_draws: source
                .batches()
                .iter()
                .filter(|b| b.kind == StaticDxfBatchKind::Line3D && !b.indices.is_empty())
                .count() as u32,
            shader_toy_draws: source.selected_shader_toys() as u32,
            path_rasters: source.path_raster_count() as u32,
            text_draws: source
                .batches()
                .iter()
                .filter(|b| b.kind == StaticDxfBatchKind::Text && !b.indices.is_empty())
                .count() as u32,
            retained_glyph_draws: u32::from(!source.retained_glyphs().is_empty()),
            glyph_texture_bytes: text::texture_bytes(source),
            ..Default::default()
        }
    }
}
struct Uploaded {
    device: wgpu::Device,
    source: StaticDxfBuffer,
    vertices: wgpu::Buffer,
    indices: wgpu::Buffer,
    brushes: wgpu::Buffer,
    stops: wgpu::Buffer,
    hatch_records: Option<wgpu::Buffer>,
    hatch_segments: Option<wgpu::Buffer>,
    acis: Option<[wgpu::Buffer; 2]>,
    coverage: Option<CoverageAtlas>,
    resident: u64,
    text: Option<text::UploadedText>,
}
/// Retained static vector/material/boundary/coverage generation shared by targets.
#[derive(Clone)]
pub struct UploadedStaticDxf {
    resources: Arc<Uploaded>,
    metrics: StaticDxfMetrics,
}
impl UploadedStaticDxf {
    /// Borrow the source generation retained by this upload.
    pub fn source(&self) -> &StaticDxfBuffer {
        &self.resources.source
    }
    /// Borrow the device owning this uploaded generation.
    pub fn device(&self) -> &wgpu::Device {
        &self.resources.device
    }
    /// Return this upload's actual residency and work metrics.
    pub fn metrics(&self) -> StaticDxfMetrics {
        self.metrics
    }
}
struct VectorBindings {
    frame: wgpu::BindGroup,
    coverage: wgpu::BindGroup,
    mask: Option<wgpu::BindGroup>,
}

/// Actual receiving vector stream selected by live-buffer source extensions.
#[derive(Clone, Copy)]
pub(crate) struct LiveVectorFrame<'a> {
    pub(crate) vertices: &'a wgpu::Buffer,
    pub(crate) indices: &'a wgpu::Buffer,
    pub(crate) uniform: &'a wgpu::Buffer,
    pub(crate) index_count: usize,
}

struct PreparedLine3D {
    pipeline: Arc<Pipeline>,
    binding: wgpu::BindGroup,
    vertices: wgpu::Buffer,
    indices: wgpu::Buffer,
}

struct PreparedStaticShaderToys {
    draws: PreparedShaderToys,
    vertices: wgpu::Buffer,
    indices: wgpu::Buffer,
}

struct Prepared {
    device: wgpu::Device,
    uploaded: Arc<Uploaded>,
    target: StaticDxfTarget,
    _uniform: wgpu::Buffer,
    _mask_uniform: Option<wgpu::Buffer>,
    vector: Option<(Arc<Pipeline>, VectorBindings)>,
    hatch: Option<(Arc<Pipeline>, wgpu::BindGroup)>,
    acis: Option<(Arc<Pipeline>, wgpu::BindGroup)>,
    line_3d: Option<PreparedLine3D>,
    shader_toys: Option<PreparedStaticShaderToys>,
    metrics: StaticDxfMetrics,
    text: Option<text::PreparedText>,
}
/// Frozen target camera, blend, mask and pipeline ownership. No mutation or
/// callbacks occur while the caller's actual render pass is being encoded.
#[derive(Clone)]
pub struct PreparedStaticDxf(Arc<Prepared>);
impl PreparedStaticDxf {
    /// Borrow the immutable compiled source prepared for this target.
    pub fn source(&self) -> &StaticDxfBuffer {
        &self.0.uploaded.source
    }
    /// Borrow the frozen physical target, blend, and mask parameters.
    pub fn target(&self) -> &StaticDxfTarget {
        &self.0.target
    }
    /// Return the captured metrics for this prepared target.
    pub fn metrics(&self) -> StaticDxfMetrics {
        self.0.metrics
    }
    /// Encode the admitted original ranges in order using the supplied physical scissor.
    pub fn draw(
        &self,
        pass: &mut wgpu::RenderPass<'_>,
        scissor: Option<[u32; 4]>,
    ) -> Result<u32, Error> {
        if let Some([x, y, w, h]) = scissor {
            if x.checked_add(w)
                .is_none_or(|v| v > self.0.target.frame.size[0])
                || y.checked_add(h)
                    .is_none_or(|v| v > self.0.target.frame.size[1])
            {
                return Err(Error::InvalidInput);
            }
            if w == 0 || h == 0 {
                return Ok(0);
            }
            pass.set_scissor_rect(x, y, w, h);
        }
        let resources = &self.0.uploaded;
        pass.set_vertex_buffer(0, resources.vertices.slice(..));
        pass.set_index_buffer(resources.indices.slice(..), wgpu::IndexFormat::Uint32);
        let mut family = None;
        let mut draws = 0;
        for batch in self.source().batches() {
            if batch.indices.is_empty() {
                continue;
            }
            if let StaticDxfBatchKind::ShaderToy(index) = batch.kind {
                if let Some(toys) = &self.0.shader_toys
                    && toys
                        .draws
                        .draw(pass, &toys.vertices, &toys.indices, index)?
                {
                    family = Some(batch.kind);
                    draws += 1;
                }
                continue;
            }
            if batch.kind == StaticDxfBatchKind::Text {
                self.0
                    .text
                    .as_ref()
                    .ok_or(Error::ResourceDomain)?
                    .draw_atlas(
                        pass,
                        resources.text.as_ref().ok_or(Error::ResourceDomain)?,
                        batch.indices.clone(),
                    )?;
                family = Some(batch.kind);
                draws += 1;
                continue;
            }
            if family != Some(batch.kind) {
                let (vertices, indices) = if batch.kind == StaticDxfBatchKind::Line3D {
                    let line = self.0.line_3d.as_ref().ok_or(Error::ResourceDomain)?;
                    (&line.vertices, &line.indices)
                } else {
                    (&resources.vertices, &resources.indices)
                };
                pass.set_vertex_buffer(0, vertices.slice(..));
                pass.set_index_buffer(indices.slice(..), wgpu::IndexFormat::Uint32);
                match batch.kind {
                    StaticDxfBatchKind::Vector => {
                        let (pipeline, bindings) =
                            self.0.vector.as_ref().ok_or(Error::ResourceDomain)?;
                        pass.set_pipeline(&pipeline.pipeline);
                        pass.set_bind_group(0, &bindings.frame, &[]);
                        pass.set_bind_group(1, &bindings.coverage, &[]);
                        if let Some(mask) = &bindings.mask {
                            pass.set_bind_group(2, mask, &[]);
                        }
                    }
                    StaticDxfBatchKind::Hatch => {
                        let (pipeline, binding) =
                            self.0.hatch.as_ref().ok_or(Error::ResourceDomain)?;
                        pass.set_pipeline(&pipeline.pipeline);
                        pass.set_bind_group(0, binding, &[]);
                    }
                    StaticDxfBatchKind::Acis => {
                        let (pipeline, binding) =
                            self.0.acis.as_ref().ok_or(Error::ResourceDomain)?;
                        pass.set_pipeline(&pipeline.pipeline);
                        pass.set_bind_group(0, binding, &[]);
                    }
                    StaticDxfBatchKind::Line3D => {
                        let line = self.0.line_3d.as_ref().ok_or(Error::ResourceDomain)?;
                        pass.set_pipeline(&line.pipeline.pipeline);
                        pass.set_bind_group(0, &line.binding, &[]);
                    }
                    StaticDxfBatchKind::Text | StaticDxfBatchKind::ShaderToy(_) => {
                        return Err(Error::ResourceDomain);
                    }
                }
                family = Some(batch.kind);
            }
            pass.draw_indexed(batch.indices.clone(), 0, 0..1);
            draws += 1;
        }
        let count = u32::try_from(self.source().retained_glyphs().instances().len())
            .map_err(|_| Error::Capacity)?;
        if count != 0
            && self
                .0
                .text
                .as_ref()
                .ok_or(Error::ResourceDomain)?
                .draw_retained(pass, count)?
        {
            draws += 1;
        }
        Ok(draws)
    }
    /// Retain the actual static, target, and mask resources through queue completion.
    pub fn retain_submitted(&self, queue: &wgpu::Queue) {
        crate::submission::retain_submitted_local(&self.0.device, queue, self.clone());
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
enum PipelineKind {
    Vector,
    Hatch,
    Acis,
    Line3D,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
struct PipelineKey {
    format: wgpu::TextureFormat,
    samples: u32,
    kind: PipelineKind,
    blend: LayerBlend,
    masked: bool,
}
/// Actual device-domain static preparation. Coverage is computed once per
/// uploaded generation by the existing original path/Boolean GPU evaluator.
pub struct StaticDxfEngine {
    device: wgpu::Device,
    queue: wgpu::Queue,
    uploads: HashMap<usize, Weak<Uploaded>>,
    pipelines: HashMap<PipelineKey, Arc<Pipeline>>,
    rasterizer: Option<PathRasterizer>,
    white: wgpu::Texture,
    sampler: wgpu::Sampler,
    text: text::TextEngine,
    shader_toys: Option<ShaderToyState>,
}
impl StaticDxfEngine {
    /// Create a lazily prepared static DXF engine for the supplied device and queue.
    pub fn new(device: &wgpu::Device, queue: &wgpu::Queue) -> Result<Self, Error> {
        Self::new_with_preference(device, queue, ExecutionPreference::Automatic)
    }
    /// Create an engine after admitting the requested execution path preference.
    pub fn new_with_preference(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        preference: ExecutionPreference,
    ) -> Result<Self, Error> {
        if !matches!(
            preference,
            ExecutionPreference::Automatic | ExecutionPreference::GpuShader
        ) {
            return Err(Error::UnsupportedExecution);
        }
        let white = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("ProGPU static DXF empty atlas"),
            size: wgpu::Extent3d {
                width: 1,
                height: 1,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::R8Unorm,
            usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        queue.write_texture(
            white.as_image_copy(),
            &[255],
            wgpu::TexelCopyBufferLayout {
                offset: 0,
                bytes_per_row: Some(1),
                rows_per_image: Some(1),
            },
            white.size(),
        );
        let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("ProGPU original static coverage sampler"),
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            ..Default::default()
        });
        Ok(Self {
            device: device.clone(),
            queue: queue.clone(),
            uploads: HashMap::new(),
            pipelines: HashMap::new(),
            rasterizer: None,
            white,
            sampler,
            text: text::TextEngine::default(),
            shader_toys: None,
        })
    }
    /// Borrow the device owning this static renderer.
    pub fn device(&self) -> &wgpu::Device {
        &self.device
    }
    /// Return the selected execution path for static drawing.
    pub fn execution_path(&self) -> ExecutionPath {
        ExecutionPath::GpuShader
    }
    /// Return the initialized path coverage route, when coverage work was requested.
    pub fn coverage_execution_path(&self) -> Option<ExecutionPath> {
        self.rasterizer
            .as_ref()
            .map(|_| ExecutionPath::NativeCompute)
    }
    /// Discard cache entries whose uploaded generation has no remaining owner.
    pub fn retire_unused_generations(&mut self) {
        self.uploads.retain(|_, v| v.strong_count() > 0);
    }
    /// Check the entire static inventory against device limits and return its resident byte
    /// cost.
    pub fn preflight_upload(device: &wgpu::Device, source: &StaticDxfBuffer) -> Result<u64, Error> {
        let text_bytes = text::preflight(device, source)?;
        let compiled = &source.0.compiled;
        let storage = [
            bytes::<GpuBrush>(source.materials().brushes().len().max(1))?,
            bytes::<GpuGradientStop>(source.materials().records().len().max(1))?,
            bytes::<super::super::GpuHatchRecord>(compiled.hatches.records.len())?,
            bytes::<super::super::GpuHatchSegment>(compiled.hatches.segments.len())?,
            size_of_val(compiled.three_d.records.as_slice()) as u64,
            size_of_val(compiled.three_d.edges.as_slice()) as u64,
        ];
        let geometry = [
            bytes::<crate::geometry::VectorVertex>(source.mesh().vertices().len())?.max(4),
            bytes::<u32>(source.mesh().indices().len())?.max(4),
        ];
        let limits = device.limits();
        if storage
            .iter()
            .any(|v| *v > limits.max_storage_buffer_binding_size)
            || storage
                .iter()
                .chain(&geometry)
                .any(|v| *v > limits.max_buffer_size)
            || source.atlas_size() > limits.max_texture_dimension_2d
        {
            return Err(Error::Capacity);
        }
        compiled.three_d.validate_acis()?;
        let atlas = u64::from(source.atlas_size()).pow(2);
        let total = storage.iter().chain(&geometry).try_fold(
            atlas.checked_add(text_bytes).ok_or(Error::Capacity)?,
            |sum, v| sum.checked_add(*v).ok_or(Error::Capacity),
        )?;
        if total > 512 * 1024 * 1024 {
            return Err(Error::Capacity);
        }
        Ok(total)
    }
    /// Upload and, when needed, submit original coverage compute before return.
    /// No target draw is submitted. Cancellation never publishes partial owners.
    pub async fn upload(&mut self, source: &StaticDxfBuffer) -> Result<UploadedStaticDxf, Error> {
        let resident = Self::preflight_upload(&self.device, source)?;
        let identity = Arc::as_ptr(&source.0) as usize;
        if let Some(resources) = self.uploads.get(&identity).and_then(Weak::upgrade) {
            return Ok(UploadedStaticDxf {
                resources,
                metrics: StaticDxfMetrics {
                    static_resident_bytes: resident,
                    coverage_texture_bytes: u64::from(source.atlas_size()).pow(2),
                    generation_cache_hits: 1,
                    ..StaticDxfMetrics::source(source)
                },
            });
        }
        self.retire_unused_generations();
        self.uploads.try_reserve(1).map_err(|_| Error::Capacity)?;
        let compiled = &source.0.compiled;
        let coverage = if compiled.rasters.is_empty() {
            None
        } else {
            if self.rasterizer.is_none() {
                self.rasterizer = Some(
                    PathRasterizer::new(&self.device, &self.queue, ExecutionPreference::Automatic)
                        .await?,
                );
            }
            let mut requests = Vec::new();
            requests
                .try_reserve_exact(compiled.rasters.len())
                .map_err(|_| Error::Capacity)?;
            requests.extend(
                compiled
                    .rasters
                    .iter()
                    .map(|raster| (&raster.path, raster.request)),
            );
            let rasterizer = self.rasterizer.as_mut().ok_or(Error::ResourceDomain)?;
            rasterizer.prepare_programs(&requests).await?;
            Some(rasterizer.rasterize_atlas(&requests)?)
        };
        let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
        let vertices = buffer_bytes(
            &self.device,
            "ProGPU static DXF vertices",
            bytemuck::cast_slice(source.mesh().vertices()),
            wgpu::BufferUsages::VERTEX,
        );
        let indices = buffer_bytes(
            &self.device,
            "ProGPU static DXF indices",
            bytemuck::cast_slice(source.mesh().indices()),
            wgpu::BufferUsages::INDEX,
        );
        let brushes = buffer(
            &self.device,
            "ProGPU static DXF brushes",
            source.materials().brushes(),
            wgpu::BufferUsages::STORAGE,
        );
        let stops = buffer(
            &self.device,
            "ProGPU static DXF auxiliary records",
            source.materials().records(),
            wgpu::BufferUsages::STORAGE,
        );
        let hatch_records = (!compiled.hatches.records.is_empty()).then(|| {
            buffer(
                &self.device,
                "ProGPU mixed static Hatch records",
                &compiled.hatches.records,
                wgpu::BufferUsages::STORAGE,
            )
        });
        let hatch_segments = (!compiled.hatches.records.is_empty()).then(|| {
            buffer(
                &self.device,
                "ProGPU mixed static Hatch boundaries",
                &compiled.hatches.segments,
                wgpu::BufferUsages::STORAGE,
            )
        });
        let acis = (!compiled.three_d.records.is_empty()).then(|| {
            [
                buffer(
                    &self.device,
                    "ProGPU immutable static ACIS records",
                    &compiled.three_d.records,
                    wgpu::BufferUsages::STORAGE,
                ),
                buffer(
                    &self.device,
                    "ProGPU immutable static ACIS edges",
                    &compiled.three_d.edges,
                    wgpu::BufferUsages::STORAGE,
                ),
            ]
        });
        let text = text::upload(&self.device, source);
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        let metrics = StaticDxfMetrics {
            geometry_upload_bytes: vertices.size() + indices.size(),
            material_upload_bytes: brushes.size() + stops.size(),
            boundary_upload_bytes: hatch_records.as_ref().map_or(0, |v| v.size())
                + hatch_segments.as_ref().map_or(0, |v| v.size()),
            acis_upload_bytes: acis
                .as_ref()
                .map_or(0, |[records, edges]| records.size() + edges.size()),
            static_resident_bytes: resident,
            coverage_texture_bytes: u64::from(source.atlas_size()).pow(2),
            text_upload_bytes: text.as_ref().map_or(0, |v| v.bytes()),
            ..StaticDxfMetrics::source(source)
        };
        #[expect(
            clippy::arc_with_non_send_sync,
            reason = "the uploaded generation shares exact ownership with the weak cache and later queue submissions"
        )]
        let resources = Arc::new(Uploaded {
            device: self.device.clone(),
            source: source.clone(),
            vertices,
            indices,
            brushes,
            stops,
            hatch_records,
            hatch_segments,
            acis,
            coverage,
            resident,
            text,
        });
        self.uploads.insert(identity, Arc::downgrade(&resources));
        Ok(UploadedStaticDxf { resources, metrics })
    }
    async fn pipeline(
        &mut self,
        target: &StaticDxfTarget,
        kind: PipelineKind,
    ) -> Result<Arc<Pipeline>, Error> {
        let vector = kind == PipelineKind::Vector;
        let key = PipelineKey {
            format: target.frame.format,
            samples: target.frame.sample_count,
            kind,
            blend: if vector {
                target.blend.managed_vector_effective_mode()
            } else {
                LayerBlend::SrcOver
            },
            masked: vector && target.mask.is_some(),
        };
        if let Some(value) = self.pipelines.get(&key) {
            return Ok(value.clone());
        }
        self.pipelines.try_reserve(1).map_err(|_| Error::Capacity)?;
        let value = Arc::new(Pipeline::new(&self.device, key).await?);
        self.pipelines.insert(key, value.clone());
        Ok(value)
    }
    /// Prepare the uploaded original ranges for the actual target and independent
    /// mask. Live-buffer extensions require preparation through the compositor.
    pub async fn prepare(
        &mut self,
        uploaded: &UploadedStaticDxf,
        target: StaticDxfTarget,
    ) -> Result<PreparedStaticDxf, Error> {
        self.prepare_live(uploaded, target, None).await
    }

    pub(crate) async fn prepare_live(
        &mut self,
        uploaded: &UploadedStaticDxf,
        target: StaticDxfTarget,
        live: Option<LiveVectorFrame<'_>>,
    ) -> Result<PreparedStaticDxf, Error> {
        if uploaded.device() != &self.device {
            return Err(Error::ResourceDomain);
        }
        target.validate(&self.device)?;
        let required = uploaded.source().live_vector_index_end();
        if required != 0 && live.is_none_or(|frame| required > frame.index_count) {
            return Err(Error::UnsupportedExecution);
        }
        let toy_count = uploaded.source().selected_shader_toys();
        if toy_count > 16384 || (toy_count != 0 && self.device.limits().max_bind_groups < 3) {
            return Err(Error::Capacity);
        }
        let shader_toys = if toy_count == 0 {
            None
        } else {
            let live = live.ok_or(Error::ResourceDomain)?;
            if self.shader_toys.is_none() {
                self.shader_toys = Some(ShaderToyState::for_static(&self.device, &self.queue)?);
            }
            let draws = self
                .shader_toys
                .as_mut()
                .ok_or(Error::ResourceDomain)?
                .prepare_static(
                    &self.device,
                    target.frame.format,
                    target.frame.sample_count,
                    live.uniform,
                    uploaded.source().shader_toys(),
                )
                .await?;
            Some(PreparedStaticShaderToys {
                draws,
                vertices: live.vertices.clone(),
                indices: live.indices.clone(),
            })
        };
        let has_vector = uploaded
            .source()
            .batches()
            .iter()
            .any(|b| b.kind == StaticDxfBatchKind::Vector && !b.indices.is_empty());
        let has_hatch = uploaded
            .source()
            .batches()
            .iter()
            .any(|b| b.kind == StaticDxfBatchKind::Hatch && !b.indices.is_empty());
        let has_line_3d = uploaded
            .source()
            .batches()
            .iter()
            .any(|b| b.kind == StaticDxfBatchKind::Line3D && !b.indices.is_empty());
        let resources = &uploaded.resources;
        let vector = if has_vector {
            Some(self.pipeline(&target, PipelineKind::Vector).await?)
        } else {
            None
        };
        let hatch = if has_hatch {
            Some(self.pipeline(&target, PipelineKind::Hatch).await?)
        } else {
            None
        };
        let acis = if resources.acis.is_some() {
            Some(self.pipeline(&target, PipelineKind::Acis).await?)
        } else {
            None
        };
        let line_3d = if has_line_3d {
            Some(self.pipeline(&target, PipelineKind::Line3D).await?)
        } else {
            None
        };
        let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
        let uniform = buffer(
            &self.device,
            "ProGPU frozen static DXF viewport",
            std::slice::from_ref(&target.uniforms()),
            wgpu::BufferUsages::UNIFORM,
        );
        let mask_uniform = target.mask.as_ref().filter(|_| has_vector).map(|m| {
            buffer(
                &self.device,
                "ProGPU static outer coverage mapping",
                std::slice::from_ref(m.uniforms()),
                wgpu::BufferUsages::UNIFORM,
            )
        });
        let vector = vector
            .map(|pipeline| -> Result<_, Error> {
                let frame = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU static vector frame"),
                    layout: &pipeline.frame,
                    entries: &[
                        entry(0, &uniform),
                        entry(1, &resources.brushes),
                        entry(2, &resources.stops),
                    ],
                });
                let view = resources
                    .coverage
                    .as_ref()
                    .map_or(&self.white, |v| v.texture())
                    .create_view(&Default::default());
                let coverage = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU static vector coverage"),
                    layout: pipeline.coverage.as_ref().ok_or(Error::ResourceDomain)?,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::Sampler(&self.sampler),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::TextureView(&view),
                        },
                    ],
                });
                let mask = target
                    .mask
                    .as_ref()
                    .zip(mask_uniform.as_ref())
                    .map(|(mask, mapping)| -> Result<_, Error> {
                        let view = mask
                            .image()
                            .map_or(&self.white, |v| v.texture())
                            .create_view(&Default::default());
                        let filter = if mask.sampling() == ImageSampling::Nearest {
                            wgpu::FilterMode::Nearest
                        } else {
                            wgpu::FilterMode::Linear
                        };
                        let sampler = self.device.create_sampler(&wgpu::SamplerDescriptor {
                            label: Some("ProGPU static outer mask sampler"),
                            mag_filter: filter,
                            min_filter: filter,
                            ..Default::default()
                        });
                        Ok(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                            label: Some("ProGPU static outer mask"),
                            layout: pipeline.mask.as_ref().ok_or(Error::ResourceDomain)?,
                            entries: &[
                                wgpu::BindGroupEntry {
                                    binding: 0,
                                    resource: wgpu::BindingResource::Sampler(&sampler),
                                },
                                wgpu::BindGroupEntry {
                                    binding: 1,
                                    resource: wgpu::BindingResource::TextureView(&view),
                                },
                                entry(2, mapping),
                            ],
                        }))
                    })
                    .transpose()?;
                Ok((
                    pipeline,
                    VectorBindings {
                        frame,
                        coverage,
                        mask,
                    },
                ))
            })
            .transpose()?;
        let hatch = if let Some(pipeline) = hatch {
            let records = resources
                .hatch_records
                .as_ref()
                .ok_or(Error::ResourceDomain)?;
            let segments = resources
                .hatch_segments
                .as_ref()
                .ok_or(Error::ResourceDomain)?;
            let binding = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU static Hatch frame"),
                layout: &pipeline.frame,
                entries: &[
                    extension_frame(&uniform),
                    entry(1, &resources.brushes),
                    entry(2, records),
                    entry(3, segments),
                    entry(4, &resources.stops),
                ],
            });
            Some((pipeline, binding))
        } else {
            None
        };
        let acis = if let Some(pipeline) = acis {
            let [records, edges] = resources.acis.as_ref().ok_or(Error::ResourceDomain)?;
            let binding = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU static ACIS frame and records"),
                layout: &pipeline.frame,
                entries: &[
                    extension_frame(&uniform),
                    entry(1, records),
                    entry(2, edges),
                ],
            });
            Some((pipeline, binding))
        } else {
            None
        };
        let line_3d = if let Some(pipeline) = line_3d {
            let live = live.ok_or(Error::ResourceDomain)?;
            Some(PreparedLine3D {
                binding: self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU original live Line3D frame"),
                    layout: &pipeline.frame,
                    entries: &[extension_frame(live.uniform)],
                }),
                pipeline,
                vertices: live.vertices.clone(),
                indices: live.indices.clone(),
            })
        } else {
            None
        };
        let text = if let Some(text) = &resources.text {
            Some(
                self.text
                    .prepare(
                        &self.device,
                        uploaded.source(),
                        text,
                        &target,
                        &uniform,
                        &self.white,
                        &self.sampler,
                    )
                    .await?,
            )
        } else {
            None
        };
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        let metrics = StaticDxfMetrics {
            uniform_upload_bytes: uniform.size() + 64 * toy_count as u64,
            mask_uniform_upload_bytes: mask_uniform.as_ref().map_or(0, |v| v.size())
                + text.as_ref().map_or(0, |v| v.mask_uniform_bytes()),
            static_resident_bytes: resources.resident,
            coverage_texture_bytes: u64::from(uploaded.source().atlas_size()).pow(2),
            ..StaticDxfMetrics::source(uploaded.source())
        };
        #[expect(
            clippy::arc_with_non_send_sync,
            reason = "the immutable prepared target shares the actual uploaded generation, including local source owners"
        )]
        let prepared = Arc::new(Prepared {
            device: self.device.clone(),
            uploaded: resources.clone(),
            target,
            _uniform: uniform,
            _mask_uniform: mask_uniform,
            vector,
            hatch,
            acis,
            line_3d,
            shader_toys,
            metrics,
            text,
        });
        Ok(PreparedStaticDxf(prepared))
    }
}
fn bytes<T>(count: usize) -> Result<u64, Error> {
    count
        .checked_mul(size_of::<T>())
        .and_then(|v| u64::try_from(v).ok())
        .ok_or(Error::Capacity)
}
fn buffer_bytes(
    device: &wgpu::Device,
    label: &str,
    data: &[u8],
    usage: wgpu::BufferUsages,
) -> wgpu::Buffer {
    device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
        label: Some(label),
        contents: if data.is_empty() { &[0; 4] } else { data },
        usage: usage | wgpu::BufferUsages::COPY_DST,
    })
}
fn buffer<T: Pod + Zeroable>(
    device: &wgpu::Device,
    label: &str,
    data: &[T],
    usage: wgpu::BufferUsages,
) -> wgpu::Buffer {
    let zero = T::zeroed();
    let data = if data.is_empty() {
        std::slice::from_ref(&zero)
    } else {
        data
    };
    buffer_bytes(device, label, bytemuck::cast_slice(data), usage)
}
fn entry(binding: u32, buffer: &wgpu::Buffer) -> wgpu::BindGroupEntry<'_> {
    wgpu::BindGroupEntry {
        binding,
        resource: buffer.as_entire_binding(),
    }
}

fn extension_frame(buffer: &wgpu::Buffer) -> wgpu::BindGroupEntry<'_> {
    wgpu::BindGroupEntry {
        binding: 0,
        resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
            buffer,
            offset: 0,
            size: std::num::NonZeroU64::new(192),
        }),
    }
}
