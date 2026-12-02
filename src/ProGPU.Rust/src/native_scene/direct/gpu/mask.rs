//! Original common group mask records and selected view bindings.
use super::*;
use crate::mask::MaskUniforms;
use crate::native_scene::engine_resources::masks::NativeDirectClipCapture;
use bytemuck::Zeroable;

const UNIFORM_BYTES: usize = 96;

pub(super) struct ClipCache {
    revision: u32,
    size: [u32; 2],
    dpi: f32,
    capture: GpuOwner<NativeDirectClipCapture>,
}

struct Common {
    buffer: wgpu::Buffer,
    dummy: NativeImageTexture,
    samplers: [wgpu::Sampler; 2],
    analytic: wgpu::BindGroup,
}

struct Sampled {
    source: NativeImageTexture,
    nearest: wgpu::BindGroup,
    linear: wgpu::BindGroup,
}

#[derive(Clone)]
struct ClipBindings {
    views: [wgpu::TextureView; 2],
    bindings: [wgpu::BindGroup; 2],
    generation: u32,
}

#[derive(Default)]
pub(super) struct GroupMaskCache {
    common: Option<GpuOwner<Common>>,
    sampled: Option<GpuOwner<Sampled>>,
    clip: Option<GpuOwner<ClipBindings>>,
    uniform: Option<[u8; UNIFORM_BYTES]>,
    generation: u32,
}

pub(super) struct PreparedGroupMask {
    common: GpuOwner<Common>,
    sampled: Option<GpuOwner<Sampled>>,
    clip: Option<GpuOwner<ClipBindings>>,
    pub binding: wgpu::BindGroup,
    source: Option<MaskOwner>,
    uniform: [u8; UNIFORM_BYTES],
    dirty: bool,
    generation: u32,
}

enum MaskOwner {
    Sampled(NativeImageTexture),
    Clip(GpuOwner<NativeDirectClipCapture>),
}

impl PreparedGroupMask {
    pub fn write(&self, queue: &wgpu::Queue) {
        if self.dirty {
            queue.write_buffer(&self.common.buffer, 0, &self.uniform);
        }
    }
}

impl GroupMaskCache {
    pub fn commit(&mut self, mask: &PreparedGroupMask) {
        self.common = Some(mask.common.clone());
        if let Some(sampled) = &mask.sampled {
            self.sampled = Some(sampled.clone());
        }
        if let Some(clip) = &mask.clip {
            self.clip = Some(clip.clone());
        }
        self.uniform = Some(mask.uniform);
        self.generation = mask.generation;
    }
}

impl NativeDirectRenderer {
    pub(super) async fn group_mask(
        &mut self,
        source: &NativeDirectMask<NativeImageTexture>,
        frame: NativeDirectFrame,
        metrics: &mut NativeDirectRenderMetrics,
    ) -> Result<PreparedGroupMask, Error> {
        let pipelines = self.pipelines.as_ref().ok_or(Error::ResourceDomain)?;
        let mut generation = self.group_masks.generation;
        let existed = self.group_masks.common.is_some();
        let common = if let Some(old) = &self.group_masks.common {
            old.clone()
        } else {
            let device = &self.device;
            let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
            let common = GpuOwner::new(Common::new(pipelines)?);
            if let Some(error) = scope.pop().await {
                return Err(error.into());
            }
            generation = generation.wrapping_add(1);
            metrics.texture_bytes += 1;
            metrics.texture_allocations += 1;
            common
        };
        let mut uniforms = MaskUniforms::zeroed();
        let mut replaced = false;
        let mut sampled = None;
        let mut clip = None;
        let mut retained_source = None;
        let binding = match source.kind {
            GROUP_MASK_TEXTURE => {
                let image = source.texture.as_ref().ok_or(Error::InvalidInput)?;
                let format = match source.texture_format {
                    MASK_TEXTURE_R8_UNORM => wgpu::TextureFormat::R8Unorm,
                    MASK_TEXTURE_RGBA8_UNORM => wgpu::TextureFormat::Rgba8Unorm,
                    MASK_TEXTURE_BGRA8_UNORM => wgpu::TextureFormat::Bgra8Unorm,
                    _ => return Err(Error::InvalidInput),
                };
                if image.device() != &self.device
                    || image.view().texture() != image.texture()
                    || image.size() != [source.width, source.height]
                    || image.texture().format() != format
                {
                    return Err(Error::ResourceDomain);
                }
                let actual = if let Some(old) =
                    self.group_masks.sampled.as_ref().filter(|old| {
                        old.source.same_view(image) && old.source.size() == image.size()
                    }) {
                    old.clone()
                } else {
                    let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
                    let [nearest, linear] = common.samplers.each_ref().map(|sampler| {
                        mask_binding(pipelines, &common.buffer, sampler, image.view())
                    });
                    if let Some(error) = scope.pop().await {
                        return Err(error.into());
                    }
                    replaced = true;
                    generation = generation.wrapping_add(1);
                    GpuOwner::new(Sampled {
                        source: image.clone(),
                        nearest,
                        linear,
                    })
                };
                uniforms.coordinate0[0] = source.destination_rect.x * frame.dpi_scale;
                uniforms.coordinate0[1] = source.destination_rect.y * frame.dpi_scale;
                uniforms.coordinate1[0] = 1.0 / (source.destination_rect.width * frame.dpi_scale);
                uniforms.coordinate1[1] = 1.0 / (source.destination_rect.height * frame.dpi_scale);
                uniforms.options = [1.0, 1.0, 0.0, 0.0];
                let binding = if source.sampling == IMAGE_SAMPLING_NEAREST {
                    actual.nearest.clone()
                } else {
                    actual.linear.clone()
                };
                retained_source = Some(MaskOwner::Sampled(image.clone()));
                sampled = Some(actual);
                binding
            }
            GROUP_MASK_VECTOR_CLIP_CHAIN => {
                let chain = source.clip_chain.as_ref().ok_or(Error::InvalidInput)?;
                metrics.layer.clip_path_count = chain.paths.len() as u32;
                let capture = if let Some(cached) = self.clip.as_ref().filter(|c| {
                    c.revision == source.revision
                        && c.size == frame.size
                        && c.dpi == frame.dpi_scale
                }) {
                    metrics.mask.texture_bytes += cached.capture.metrics.texture_bytes;
                    metrics.layer.clip_texture_bytes = cached.capture.metrics.texture_bytes;
                    metrics.mask.clip_cache_hits += 1;
                    metrics.layer.clip_cache_hit = 1;
                    cached.capture.clone()
                } else {
                    let capture = GpuOwner::new(
                        self.masks
                            .prepare_direct_clip(chain.clone(), frame.size, frame.dpi_scale)
                            .await?,
                    );
                    let work = capture.metrics;
                    metrics.mask.add(work)?;
                    metrics.layer.clip_rasterized_path_count = work.path_rasters;
                    metrics.layer.clip_pass_count = work.compute_passes + work.render_passes;
                    metrics.layer.clip_path_upload_bytes =
                        work.geometry_upload_bytes + work.uniform_upload_bytes;
                    metrics.layer.clip_coverage_staging_bytes = work.coverage_staging_bytes;
                    metrics.layer.clip_texture_bytes = work.texture_bytes;
                    self.submissions = self.submissions.wrapping_add(work.submission_count);
                    self.clip = Some(ClipCache {
                        revision: source.revision,
                        size: frame.size,
                        dpi: frame.dpi_scale,
                        capture: capture.clone(),
                    });
                    replaced = true;
                    capture
                };

                uniforms.coordinate1[0] = 1.0 / frame.size[0] as f32;
                uniforms.coordinate1[1] = 1.0 / frame.size[1] as f32;
                uniforms.options = [1.0, 1.0, 0.0, 0.0];
                let actual = if let Some(old) = self.group_masks.clip.as_ref().filter(|old| {
                    old.generation == capture.binding_generation && old.views == capture.views
                }) {
                    old.clone()
                } else {
                    let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
                    let bindings = capture.views.each_ref().map(|view| {
                        mask_binding(pipelines, &common.buffer, &common.samplers[1], view)
                    });
                    if let Some(error) = scope.pop().await {
                        return Err(error.into());
                    }
                    replaced = true;
                    generation = generation.wrapping_add(1);
                    GpuOwner::new(ClipBindings {
                        views: capture.views.clone(),
                        bindings,
                        generation: capture.binding_generation,
                    })
                };
                let slot = capture
                    .views
                    .iter()
                    .position(|v| v == capture.texture.view())
                    .ok_or(Error::ResourceDomain)?;
                let binding = actual.bindings[slot].clone();
                clip = Some(actual);
                retained_source = Some(MaskOwner::Clip(capture));
                binding
            }
            GROUP_MASK_ROUNDED_RECTANGLE => {
                uniforms = rounded_uniforms(source, frame.dpi_scale)?;
                common.analytic.clone()
            }
            _ => return Err(Error::InvalidInput),
        };
        let uniform = mask_bytes(uniforms);
        let dirty = self.group_masks.uniform != Some(uniform);
        let upload = u64::from(dirty) * UNIFORM_BYTES as u64;
        metrics.group_uniform_upload_bytes += upload;
        metrics.layer.mask_uniform_upload_bytes = upload;
        metrics.layer.mask_kind = source.kind;
        metrics.layer.mask_revision = source.revision;
        metrics.layer.mask_bind_group_generation = generation;
        metrics.layer.mask_bind_group_cache_hit = u32::from(existed && !replaced);
        Ok(PreparedGroupMask {
            common,
            sampled,
            clip,
            binding,
            source: retained_source,
            uniform,
            dirty,
            generation,
        })
    }
}

impl Common {
    fn new(pipelines: &NativePipelineCache) -> Result<Self, Error> {
        let device = pipelines.device();
        let buffer = storage::uniform_buffer(
            device,
            "Native direct common mask parameters",
            UNIFORM_BYTES as u64,
        );
        let dummy = texture(
            device,
            [1, 1],
            wgpu::TextureFormat::R8Unorm,
            wgpu::TextureUsages::empty(),
        )?;
        let samplers = [wgpu::FilterMode::Nearest, wgpu::FilterMode::Linear].map(|filter| {
            device.create_sampler(&wgpu::SamplerDescriptor {
                mag_filter: filter,
                min_filter: filter,
                lod_max_clamp: 0.0,
                ..Default::default()
            })
        });
        let analytic = mask_binding(pipelines, &buffer, &samplers[1], dummy.view());
        Ok(Self {
            buffer,
            dummy,
            samplers,
            analytic,
        })
    }
}

impl GpuMemoryOwner for Common {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.texture(self.dummy.texture())?;
        inventory.buffer(&self.buffer)
    }
}

impl GpuMemoryOwner for Sampled {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.borrowed_view(self.source.view())
    }
}

impl GpuMemoryOwner for ClipBindings {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        for view in &self.views {
            inventory.texture(view.texture())?;
        }
        Ok(())
    }
}

impl GpuMemoryOwner for GroupMaskCache {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.common.visit_gpu_memory(inventory)?;
        self.sampled.visit_gpu_memory(inventory)?;
        self.clip.visit_gpu_memory(inventory)
    }
}

impl GpuMemoryOwner for PreparedGroupMask {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.common.visit_gpu_memory(inventory)?;
        self.sampled.visit_gpu_memory(inventory)?;
        self.clip.visit_gpu_memory(inventory)?;
        match &self.source {
            Some(MaskOwner::Sampled(image)) => inventory.borrowed_view(image.view()),
            Some(MaskOwner::Clip(capture)) => capture.visit_gpu_memory(inventory),
            None => Ok(()),
        }
    }
}

fn mask_binding(
    pipelines: &NativePipelineCache,
    uniform: &wgpu::Buffer,
    sampler: &wgpu::Sampler,
    view: &wgpu::TextureView,
) -> wgpu::BindGroup {
    bind(
        pipelines.device(),
        &pipelines.layouts().image.mask,
        &[
            wgpu::BindGroupEntry {
                binding: 0,
                resource: wgpu::BindingResource::Sampler(sampler),
            },
            wgpu::BindGroupEntry {
                binding: 1,
                resource: wgpu::BindingResource::TextureView(view),
            },
            entry(2, uniform),
        ],
    )
}

fn rounded_uniforms(
    mask: &NativeDirectMask<NativeImageTexture>,
    dpi: f32,
) -> Result<MaskUniforms, Error> {
    let t = mask.transform;
    let [a, b, c, d, x, y] =
        [t.m11, t.m12, t.m21, t.m22, t.m31, t.m32].map(|v| f64::from(v) * f64::from(dpi));
    let det = a * d - b * c;
    if !det.is_finite() || det.abs() <= 0.000001 {
        return Err(Error::InvalidInput);
    }
    let inv = 1.0 / det;
    let values = [
        d * inv,
        -b * inv,
        -c * inv,
        a * inv,
        (c * y - d * x) * inv,
        (b * x - a * y) * inv,
    ];
    if values
        .into_iter()
        .any(|value| !value.is_finite() || value.abs() > f64::from(f32::MAX))
    {
        return Err(Error::InvalidInput);
    }
    let [a, b, c, d, x, y] = values.map(|v| v as f32);
    let r = mask.bounds;
    Ok(MaskUniforms {
        coordinate0: [a, c, x, 0.0],
        coordinate1: [b, d, y, 0.0],
        bounds: [r.x, r.y, r.x + r.width, r.y + r.height],
        radii_x: mask.corner_radii_x,
        radii_y: mask.corner_radii_y,
        options: [2.0, mask.opacity, 0.0, 0.0],
    })
}

fn mask_bytes(uniforms: MaskUniforms) -> [u8; UNIFORM_BYTES] {
    let mut bytes = [0; UNIFORM_BYTES];
    for (out, value) in bytes.chunks_exact_mut(4).zip(
        uniforms
            .coordinate0
            .into_iter()
            .chain(uniforms.coordinate1)
            .chain(uniforms.bounds)
            .chain(uniforms.radii_x)
            .chain(uniforms.radii_y)
            .chain(uniforms.options),
    ) {
        out.copy_from_slice(&value.to_le_bytes());
    }
    bytes
}

impl GpuMemoryOwner for ClipCache {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.capture.visit_gpu_memory(inventory)
    }
}
