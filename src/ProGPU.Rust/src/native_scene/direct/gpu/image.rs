//! Actual direct-image texture, sampler, vertex and source-mask ownership.
use super::*;
use crate::native_scene::{
    direct::image::{NativeDirectImagePacket, NativeDirectImageSource},
    engine_resources::native_image_sampler,
};

/// Direct image preparation, source generation and actual rendering work.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeDirectImageRenderMetrics {
    /// Original direct rendering and group composition metrics.
    pub rendering: NativeDirectRenderMetrics,
    /// Actual texture generation selected by the direct image draw.
    pub texture_generation: u32,
    /// Original admitted image payload hash.
    pub payload_hash: u64,
}

#[derive(Clone, Debug)]
struct ImageMask {
    source: NativeImageTexture,
    declared_size: [u32; 2],
    uniforms: [u8; 96],
    buffer: wgpu::Buffer,
    nearest: wgpu::Sampler,
    linear: wgpu::Sampler,
    bindings: [wgpu::BindGroup; 2],
}
#[derive(Debug)]
pub(super) struct PreparedDirectImage {
    packet: GpuOwner<NativeDirectImagePacket<NativeImageTexture>>,
    pipeline: wgpu::RenderPipeline,
    texture: NativeImageTexture,
    sampler: wgpu::Sampler,
    texture_binding: wgpu::BindGroup,
    vertex: wgpu::Buffer,
    index: wgpu::Buffer,
    mask: Option<ImageMask>,
    texture_generation: u32,
    vertex_upload: u64,
    index_upload: u64,
    texture_upload: u64,
    mask_uniform_upload: u64,
    allocation_bytes: u64,
}
impl NativeDirectRenderer {
    /// Render the selected original direct image on the actual attachment.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "Prepared images enter the same type-erased draw lease used through native submission completion"
        )
    )]
    pub async fn render_image(
        &mut self,
        source: Arc<NativeDirectImageSource<NativeImageTexture>>,
        frame: NativeDirectFrame,
        state: &NativeGpuDirectDrawState,
        target: NativeRenderAttachment,
    ) -> Result<NativeDirectImageRenderMetrics, Error> {
        source.validate(frame)?;
        let mut prepared = self.prepare_frame(frame, state, target, 6).await?;
        if prepared.content_cache_hit() {
            return Ok(NativeDirectImageRenderMetrics {
                rendering: self.submit_frame(prepared, None, None)?,
                ..Default::default()
            });
        }
        let packet = GpuOwner::new(NativeDirectImagePacket::compile(
            source,
            frame,
            prepared.state().opacity,
            u64::from(self.engine_flags),
            self.image.as_ref().map(|p| p.packet.as_ref()),
        )?);
        self.prepare_content_frame(&mut prepared).await?;
        let image = Arc::new(
            PreparedDirectImage::prepare(
                self.pipelines.as_mut().ok_or(Error::ResourceDomain)?,
                packet,
                self.image.as_deref(),
            )
            .await?,
        );
        prepared.metrics.vertex_count = 4;
        prepared.metrics.index_count = 6;
        prepared.metrics.frame.payload_hash = image.packet.payload_hash();
        prepared.metrics.frame.vertex_upload_bytes = image.vertex_upload;
        prepared.metrics.frame.index_upload_bytes = image.index_upload;
        prepared.metrics.frame.texture_upload_bytes = image.texture_upload;
        prepared.metrics.frame.uniform_upload_bytes += image.mask_uniform_upload;
        prepared.metrics.texture_allocations += u64::from(image.allocation_bytes != 0);
        prepared.metrics.texture_bytes += image.allocation_bytes;
        let content = image.content(prepared.bindings()?);
        let result = NativeDirectImageRenderMetrics {
            rendering: self.submit_frame_with_uploads(prepared, Some(content), None, |queue| {
                image.write(queue);
            })?,
            texture_generation: image.texture_generation,
            payload_hash: image.packet.payload_hash(),
        };
        self.image = Some(image);
        Ok(result)
    }
}
impl PreparedDirectImage {
    async fn prepare(
        pipelines: &mut NativePipelineCache,
        packet: GpuOwner<NativeDirectImagePacket<NativeImageTexture>>,
        previous: Option<&Self>,
    ) -> Result<Self, Error> {
        let device = pipelines.device().clone();
        let source = packet.source();
        if source.is_external()
            && source
                .external_source
                .as_ref()
                .is_none_or(|s| s.device() != &device)
            || source
                .mask
                .texture
                .as_ref()
                .is_some_and(|s| s.device() != &device)
        {
            return Err(Error::ResourceDomain);
        }
        if source
            .image_size
            .into_iter()
            .any(|n| n > device.limits().max_texture_dimension_2d)
        {
            return Err(Error::Capacity);
        }
        let upload = packet.upload_plan(previous.map(|p| p.packet.source().as_ref()), |a, b| {
            a.same_view(b)
        })?;
        let pipeline = pipelines
            .prepare(if source.mask.texture.is_some() {
                NativeRenderPipeline::StraightMaskedImage
            } else {
                NativeRenderPipeline::Image(NativeMaskMode::None)
            })
            .await?
            .0;
        let layouts = pipelines.layouts();
        let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
        let mut allocation_bytes = 0;
        let texture = if source.is_external() {
            source.external_source.clone().ok_or(Error::InvalidInput)?
        } else if !upload.replace {
            previous.ok_or(Error::ResourceDomain)?.texture.clone()
        } else {
            let texture = device.create_texture(&wgpu::TextureDescriptor {
                label: Some("Native direct RGBA image"),
                size: wgpu::Extent3d {
                    width: source.image_size[0],
                    height: source.image_size[1],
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
            allocation_bytes =
                u64::from(source.image_size[0]) * u64::from(source.image_size[1]) * 4;
            NativeImageTexture::from_view(
                &device,
                &texture,
                &texture.create_view(&Default::default()),
                source.image_size,
                None,
            )?
        };
        let sampler_hit = previous.filter(|p| {
            p.packet.source().sampling == source.sampling
                && p.packet.sampler().max_anisotropy == packet.sampler().max_anisotropy
        });
        let sampler = if let Some(p) = sampler_hit {
            p.sampler.clone()
        } else {
            native_image_sampler(
                &device,
                &wire::ImageDraw {
                    sampling: source.sampling,
                    max_anisotropy: u32::from(packet.sampler().max_anisotropy),
                    ..Default::default()
                },
            )?
        };
        let texture_binding = if let Some(p) = sampler_hit.filter(|p| p.texture.same_view(&texture))
        {
            p.texture_binding.clone()
        } else {
            image_binding(&device, &layouts.image.texture, &sampler, &texture, None)
        };
        let vertex_hit =
            previous.filter(|p| Arc::ptr_eq(p.packet.vertices_owner(), packet.vertices_owner()));
        let vertex = previous.map(|p| p.vertex.clone()).unwrap_or_else(|| {
            device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("Native direct fixed image vertices"),
                size: 224,
                usage: wgpu::BufferUsages::VERTEX | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            })
        });
        let index = if let Some(p) = previous {
            p.index.clone()
        } else {
            buffer(
                &device,
                "Native direct image indices",
                bytemuck::cast_slice(&NativeDirectImagePacket::<NativeImageTexture>::INDICES),
                wgpu::BufferUsages::INDEX,
            )
        };
        let (mask, mask_uniform_upload) = if let Some(texture) = &source.mask.texture {
            let record = source
                .mask
                .uniforms(packet.frame().dpi_scale)?
                .ok_or(Error::InvalidInput)?;
            let bytes = mask_bytes(record);
            let old = previous.and_then(|p| p.mask.as_ref());
            let same_uniform = old.filter(|p| p.uniforms == bytes);
            let uniform_buffer = old.map(|p| p.buffer.clone()).unwrap_or_else(|| {
                storage::uniform_buffer(&device, "Native direct fixed image mask", 96)
            });
            let (nearest, linear) = if let Some(old) = old {
                (old.nearest.clone(), old.linear.clone())
            } else {
                (
                    native_image_sampler(
                        &device,
                        &wire::ImageDraw {
                            sampling: IMAGE_SAMPLING_NEAREST,
                            ..Default::default()
                        },
                    )?,
                    native_image_sampler(
                        &device,
                        &wire::ImageDraw {
                            sampling: IMAGE_SAMPLING_LINEAR,
                            ..Default::default()
                        },
                    )?,
                )
            };
            let bindings = if let Some(old) =
                old.filter(|p| p.source.same_view(texture) && p.declared_size == source.mask.size)
            {
                old.bindings.clone()
            } else {
                [
                    image_binding(
                        &device,
                        &layouts.image.mask,
                        &nearest,
                        texture,
                        Some(&uniform_buffer),
                    ),
                    image_binding(
                        &device,
                        &layouts.image.mask,
                        &linear,
                        texture,
                        Some(&uniform_buffer),
                    ),
                ]
            };
            (
                Some(ImageMask {
                    source: texture.clone(),
                    declared_size: source.mask.size,
                    uniforms: bytes,
                    buffer: uniform_buffer,
                    nearest,
                    linear,
                    bindings,
                }),
                if same_uniform.is_some() { 0 } else { 96 },
            )
        } else {
            (previous.and_then(|p| p.mask.clone()), 0)
        };
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        let texture_generation = previous
            .map_or(0, |p| p.texture_generation)
            .wrapping_add(u32::from(upload.upload));
        Ok(Self {
            packet,
            pipeline,
            texture,
            sampler,
            texture_binding,
            vertex,
            index,
            mask,
            texture_generation,
            vertex_upload: if vertex_hit.is_some() { 0 } else { 224 },
            index_upload: if previous.is_some() { 0 } else { 24 },
            texture_upload: upload.upload_bytes,
            mask_uniform_upload,
            allocation_bytes,
        })
    }
    fn write(&self, queue: &wgpu::Queue) {
        if self.vertex_upload != 0 {
            queue.write_buffer(
                &self.vertex,
                0,
                bytemuck::cast_slice(self.packet.vertices()),
            );
        }
        if self.mask_uniform_upload != 0 {
            let mask = self
                .mask
                .as_ref()
                .expect("admitted mask upload has an actual binding");
            queue.write_buffer(&mask.buffer, 0, &mask.uniforms);
        }
        if self.texture_upload != 0 {
            let source = self.packet.source();
            let pixels = &source
                .pixels
                .as_ref()
                .expect("upload admission requires pixels")[..self.texture_upload as usize];
            queue.write_texture(
                wgpu::TexelCopyTextureInfo {
                    texture: self.texture.texture(),
                    mip_level: 0,
                    origin: wgpu::Origin3d::ZERO,
                    aspect: wgpu::TextureAspect::All,
                },
                pixels,
                wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(source.row_bytes),
                    rows_per_image: Some(source.image_size[1]),
                },
                wgpu::Extent3d {
                    width: source.image_size[0],
                    height: source.image_size[1],
                    depth_or_array_layers: 1,
                },
            );
        }
    }
    fn content(self: &Arc<Self>, frame: &FrameBindings) -> PreparedDirectContent {
        let mut bindings = vec![(0, frame.frame.clone()), (1, self.texture_binding.clone())];
        if let Some(mask) = self
            .mask
            .as_ref()
            .filter(|_| self.packet.source().mask.texture.is_some())
        {
            bindings.push((
                2,
                mask.bindings
                    [usize::from(self.packet.source().mask.sampling == IMAGE_SAMPLING_LINEAR)]
                .clone(),
            ));
        }
        let draw = u32::from(self.packet.source().opacity != 0.0);
        PreparedDirectContent {
            pipeline: self.pipeline.clone(),
            viewport: None,
            bindings,
            vertices: vec![(0, self.vertex.clone(), 224)],
            index: Some((self.index.clone(), 24)),
            draw: DirectDraw::Indexed {
                indices: 0..6,
                base_vertex: 0,
                instances: 0..draw,
            },
            draw_count: draw,
            owners: vec![self.clone()],
        }
    }
}
fn buffer(
    device: &wgpu::Device,
    label: &str,
    bytes: &[u8],
    usage: wgpu::BufferUsages,
) -> wgpu::Buffer {
    device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
        label: Some(label),
        contents: bytes,
        usage,
    })
}
fn image_binding(
    device: &wgpu::Device,
    layout: &wgpu::BindGroupLayout,
    sampler: &wgpu::Sampler,
    source: &NativeImageTexture,
    uniform: Option<&wgpu::Buffer>,
) -> wgpu::BindGroup {
    let mut entries = vec![
        wgpu::BindGroupEntry {
            binding: 0,
            resource: wgpu::BindingResource::Sampler(sampler),
        },
        wgpu::BindGroupEntry {
            binding: 1,
            resource: wgpu::BindingResource::TextureView(source.view()),
        },
    ];
    if let Some(buffer) = uniform {
        entries.push(wgpu::BindGroupEntry {
            binding: 2,
            resource: buffer.as_entire_binding(),
        });
    }
    device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("Native direct image binding"),
        layout,
        entries: &entries,
    })
}
fn mask_bytes(record: crate::mask::MaskUniforms) -> [u8; 96] {
    let mut bytes = [0; 96];
    for (span, value) in bytes.chunks_exact_mut(4).zip(
        record
            .coordinate0
            .into_iter()
            .chain(record.coordinate1)
            .chain(record.bounds)
            .chain(record.radii_x)
            .chain(record.radii_y)
            .chain(record.options),
    ) {
        span.copy_from_slice(&value.to_le_bytes());
    }
    bytes
}

impl GpuMemoryOwner for PreparedDirectImage {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.buffer(&self.vertex)?;
        inventory.buffer(&self.index)?;
        if self.packet.source().is_external() {
            inventory.borrowed_view(self.texture.view())?;
        } else {
            inventory.texture(self.texture.texture())?;
        }
        if let Some(mask) = &self.mask {
            inventory.buffer(&mask.buffer)?;
            inventory.borrowed_view(mask.source.view())?;
        }
        Ok(())
    }
}
