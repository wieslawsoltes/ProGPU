use super::*;
#[cfg(not(target_arch = "wasm32"))]
pub(crate) trait DirectOwner: GpuMemoryOwner + Send + Sync {}
#[cfg(not(target_arch = "wasm32"))]
impl<T: GpuMemoryOwner + Send + Sync> DirectOwner for T {}
#[cfg(target_arch = "wasm32")]
pub(crate) trait DirectOwner: GpuMemoryOwner {}
#[cfg(target_arch = "wasm32")]
impl<T: GpuMemoryOwner> DirectOwner for T {}

#[derive(Clone)]
pub(crate) enum DirectDraw {
    Vertices {
        vertices: Range<u32>,
        instances: Range<u32>,
    },
    Indexed {
        indices: Range<u32>,
        base_vertex: i32,
        instances: Range<u32>,
    },
}
#[derive(Clone)]
pub(crate) struct PreparedDirectContent {
    pub pipeline: wgpu::RenderPipeline,
    pub bindings: Vec<(u32, wgpu::BindGroup)>,
    pub vertices: Vec<(u32, wgpu::Buffer, u64)>,
    pub index: Option<(wgpu::Buffer, u64)>,
    pub draw: DirectDraw,
    pub draw_count: u32,
    pub viewport: Option<[f32; 4]>,
    pub owners: Vec<Arc<dyn DirectOwner>>,
}
impl PreparedDirectContent {
    pub fn encode<'a>(&'a self, pass: &mut wgpu::RenderPass<'a>) {
        if self.draw_count == 0 {
            return;
        }
        if let Some([x, y, w, h]) = self.viewport {
            pass.set_viewport(x, y, w, h, 0.0, 1.0);
        }
        pass.set_pipeline(&self.pipeline);
        for (slot, binding) in &self.bindings {
            pass.set_bind_group(*slot, binding, &[]);
        }
        for (slot, buffer, length) in &self.vertices {
            pass.set_vertex_buffer(*slot, buffer.slice(..*length));
        }
        match &self.draw {
            DirectDraw::Vertices {
                vertices,
                instances,
            } => pass.draw(vertices.clone(), instances.clone()),
            DirectDraw::Indexed {
                indices,
                base_vertex,
                instances,
            } => {
                if let Some((index, length)) = &self.index {
                    pass.set_index_buffer(index.slice(..*length), wgpu::IndexFormat::Uint32);
                    pass.draw_indexed(indices.clone(), *base_vertex, instances.clone());
                }
            }
        }
    }
}
impl GpuMemoryOwner for PreparedDirectContent {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        for (_, buffer, _) in &self.vertices {
            inventory.buffer(buffer)?;
        }
        if let Some((index, _)) = &self.index {
            inventory.buffer(index)?;
        }
        self.owners.visit_gpu_memory(inventory)
    }
}
pub(crate) struct FrameBindings {
    bytes: [u8; 224],
    pub buffer: wgpu::Buffer,
    pub frame: wgpu::BindGroup,
    pub upload: u64,
}
impl FrameBindings {
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "Frame bindings are shared by the direct cache and its type-erased draw completion lease"
        )
    )]
    pub async fn prepare(
        pipelines: &NativePipelineCache,
        uniforms: NativeGpuUniforms,
        prior: Option<&Arc<Self>>,
    ) -> Result<Arc<Self>, Error> {
        let bytes = uniforms.to_bytes();
        if let Some(p) = prior {
            return Ok(Arc::new(Self {
                bytes,
                buffer: p.buffer.clone(),
                frame: p.frame.clone(),
                upload: if p.bytes == bytes { 0 } else { 224 },
            }));
        }
        let d = pipelines.device();
        let scope = d.push_error_scope(wgpu::ErrorFilter::Validation);
        let buffer = storage::uniform_buffer(d, "Native direct exact frame", 224);
        let frame = bind(d, &pipelines.layouts().frame, &[entry(0, &buffer)]);
        if let Some(e) = scope.pop().await {
            return Err(e.into());
        }
        Ok(Arc::new(Self {
            bytes,
            buffer,
            frame,
            upload: 224,
        }))
    }
    pub fn write(&self, queue: &wgpu::Queue) {
        if self.upload != 0 {
            queue.write_buffer(&self.buffer, 0, &self.bytes);
        }
    }
}
pub(super) struct DirectMaterial {
    pub(super) brush: wgpu::Buffer,
    pub(super) stops: wgpu::Buffer,
    pub(super) sentinel: NativeImageTexture,
    pub(super) atlas: wgpu::BindGroup,
    uniform: wgpu::Buffer,
    pub(super) binding: wgpu::BindGroup,
}
impl DirectMaterial {
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "The original material buffer lease is shared by direct draw storage and the staged cache"
        )
    )]
    pub(super) fn prepare(
        pipelines: &NativePipelineCache,
        queue: &wgpu::Queue,
        frame: &FrameBindings,
        previous: Option<&Arc<Self>>,
        brush_bytes: u64,
    ) -> Result<Arc<Self>, Error> {
        if let Some(old) =
            previous.filter(|old| old.brush.size() >= brush_bytes && old.uniform == frame.buffer)
        {
            return Ok(old.clone());
        }
        let device = pipelines.device();
        let brush = storage::brush_buffer(device, previous.map(|p| &p.brush), brush_bytes)?;
        let (stops, sentinel, atlas) = if let Some(p) = previous {
            (p.stops.clone(), p.sentinel.clone(), p.atlas.clone())
        } else {
            let stops = upload(
                device,
                "Native direct gradient sentinel",
                &[0; 32],
                wgpu::BufferUsages::STORAGE,
            );
            let sentinel = white(device, queue)?;
            let atlas =
                texture_binding(device, &pipelines.layouts().image.texture, &sentinel, true);
            (stops, sentinel, atlas)
        };
        let binding = bind(
            device,
            &pipelines.layouts().vector,
            &[entry(0, &frame.buffer), entry(1, &brush), entry(2, &stops)],
        );
        Ok(Arc::new(Self {
            brush,
            stops,
            sentinel,
            atlas,
            uniform: frame.buffer.clone(),
            binding,
        }))
    }
}
pub(super) struct PreparedVector {
    pub content: PreparedDirectContent,
    pub material: Option<Arc<DirectMaterial>>,
    packet: Arc<NativeDirectVectorPacket>,
    pub vertex_upload: u64,
    pub index_upload: u64,
    pub brush_upload: u64,
}
impl PreparedVector {
    pub async fn prepare(
        pipelines: &mut NativePipelineCache,
        queue: &wgpu::Queue,
        packet: Arc<NativeDirectVectorPacket>,
        frame: Arc<FrameBindings>,
        prior: Option<&Self>,
        previous_material: Option<&Arc<DirectMaterial>>,
        buffers: &mut storage::DrawBuffers,
    ) -> Result<Self, Error> {
        let solid = packet.family() == NativeDirectVectorFamily::Solid;
        let pipeline = pipelines
            .prepare(if solid {
                NativeRenderPipeline::SolidRectangle
            } else {
                NativeRenderPipeline::Vector(NativeMaskMode::None)
            })
            .await?
            .0;
        let d = pipelines.device();
        let vertices: &[u8] = bytemuck::cast_slice(packet.vertices());
        let indices: &[u8] = bytemuck::cast_slice(packet.indices());
        if [vertices.len(), indices.len(), packet.brush_bytes().len()]
            .into_iter()
            .any(|n| n as u64 > d.limits().max_buffer_size)
            || packet.brush_bytes().len() as u64 > d.limits().max_storage_buffer_binding_size
        {
            return Err(Error::Capacity);
        }
        let scope = d.push_error_scope(wgpu::ErrorFilter::Validation);
        let old = prior.filter(|p| packet.compiled_cache_hit() && packet.same_geometry(&p.packet));
        let (vb, ib) = buffers.prepare(
            d,
            vertices.len() as u64,
            packet.indexed().then_some(indices.len() as u64),
        )?;
        let mut bindings = vec![(0, frame.frame.clone())];
        let mut brush_upload = 0;
        let material = if solid {
            None
        } else {
            let bytes = packet.brush_bytes();
            let material = DirectMaterial::prepare(
                pipelines,
                queue,
                &frame,
                previous_material,
                bytes.len() as u64,
            )?;
            let same_brushes = prior.is_some_and(|p| {
                packet.same_materials(&p.packet)
                    && p.material
                        .as_ref()
                        .is_some_and(|m| Arc::ptr_eq(&material, m))
            });
            if bytes.is_empty() {
                brush_upload = if previous_material.is_none() { 256 } else { 0 };
            } else if !same_brushes {
                brush_upload = bytes.len() as u64;
            }
            bindings[0].1 = material.binding.clone();
            bindings.push((1, material.atlas.clone()));
            Some(material)
        };
        if let Some(e) = scope.pop().await {
            return Err(e.into());
        }
        let count = if packet.indexed() {
            packet.indices().len()
        } else {
            packet.vertices().len()
        } as u32;
        let draw = if packet.indexed() {
            DirectDraw::Indexed {
                indices: 0..count,
                base_vertex: 0,
                instances: 0..1,
            }
        } else {
            DirectDraw::Vertices {
                vertices: 0..count,
                instances: 0..1,
            }
        };
        let mut owners: Vec<Arc<dyn DirectOwner>> = vec![frame];
        if let Some(material) = &material {
            owners.push(material.clone());
        }
        let content = PreparedDirectContent {
            pipeline,
            bindings,
            vertices: vec![(0, vb, vertices.len() as u64)],
            index: ib.map(|b| (b, indices.len() as u64)),
            draw,
            draw_count: u32::from(count != 0),
            viewport: None,
            owners,
        };
        Ok(Self {
            content,
            material,
            vertex_upload: if old.is_some() {
                0
            } else {
                vertices.len() as u64
            },
            index_upload: if old.is_some() {
                0
            } else {
                indices.len() as u64
            },
            brush_upload,
            packet,
        })
    }
    pub(super) fn write(&self, queue: &wgpu::Queue) {
        if self.vertex_upload != 0 {
            queue.write_buffer(
                &self.content.vertices[0].1,
                0,
                bytemuck::cast_slice(self.packet.vertices()),
            );
        }
        if self.index_upload != 0 {
            let (index, _) = self
                .content
                .index
                .as_ref()
                .expect("indexed packet selected an index buffer");
            queue.write_buffer(index, 0, bytemuck::cast_slice(self.packet.indices()));
        }
        if self.brush_upload != 0 {
            let brush = &self
                .material
                .as_ref()
                .expect("brush upload selected a material")
                .brush;
            if self.packet.brush_bytes().is_empty() {
                let mut bytes = [0u8; 256];
                bytes[4..8].copy_from_slice(&1.0f32.to_le_bytes());
                queue.write_buffer(brush, 0, &bytes);
            } else {
                queue.write_buffer(brush, 0, self.packet.brush_bytes());
            }
        }
    }
}
pub(super) fn upload(
    d: &wgpu::Device,
    label: &str,
    bytes: &[u8],
    usage: wgpu::BufferUsages,
) -> wgpu::Buffer {
    if bytes.is_empty() {
        d.create_buffer(&wgpu::BufferDescriptor {
            label: Some(label),
            size: 4,
            usage,
            mapped_at_creation: false,
        })
    } else {
        d.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some(label),
            contents: bytes,
            usage,
        })
    }
}
pub(super) fn bind(
    d: &wgpu::Device,
    layout: &wgpu::BindGroupLayout,
    entries: &[wgpu::BindGroupEntry<'_>],
) -> wgpu::BindGroup {
    d.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("Native direct owned binding"),
        layout,
        entries,
    })
}
pub(super) fn entry(binding: u32, b: &wgpu::Buffer) -> wgpu::BindGroupEntry<'_> {
    wgpu::BindGroupEntry {
        binding,
        resource: b.as_entire_binding(),
    }
}
pub(super) fn texture(
    d: &wgpu::Device,
    size: [u32; 2],
    format: wgpu::TextureFormat,
    usage: wgpu::TextureUsages,
) -> Result<NativeImageTexture, Error> {
    let t = d.create_texture(&wgpu::TextureDescriptor {
        label: Some("Native direct pooled target"),
        size: wgpu::Extent3d {
            width: size[0],
            height: size[1],
            depth_or_array_layers: 1,
        },
        mip_level_count: 1,
        sample_count: 1,
        dimension: wgpu::TextureDimension::D2,
        format,
        usage: usage | wgpu::TextureUsages::TEXTURE_BINDING,
        view_formats: &[],
        texture_binding_view_dimension: None,
    });
    let view = t.create_view(&Default::default());
    NativeImageTexture::from_view(d, &t, &view, size, None)
}
pub(super) fn white(d: &wgpu::Device, q: &wgpu::Queue) -> Result<NativeImageTexture, Error> {
    let t = texture(
        d,
        [1, 1],
        wgpu::TextureFormat::R8Unorm,
        wgpu::TextureUsages::COPY_DST,
    )?;
    q.write_texture(
        wgpu::TexelCopyTextureInfo {
            texture: t.texture(),
            mip_level: 0,
            origin: wgpu::Origin3d::ZERO,
            aspect: wgpu::TextureAspect::All,
        },
        &[255],
        wgpu::TexelCopyBufferLayout {
            offset: 0,
            bytes_per_row: Some(1),
            rows_per_image: Some(1),
        },
        t.texture().size(),
    );
    Ok(t)
}
pub(super) fn texture_binding(
    d: &wgpu::Device,
    layout: &wgpu::BindGroupLayout,
    source: &NativeImageTexture,
    nearest: bool,
) -> wgpu::BindGroup {
    let filter = if nearest {
        wgpu::FilterMode::Nearest
    } else {
        wgpu::FilterMode::Linear
    };
    let sampler = d.create_sampler(&wgpu::SamplerDescriptor {
        mag_filter: filter,
        min_filter: filter,
        ..Default::default()
    });
    bind(
        d,
        layout,
        &[
            wgpu::BindGroupEntry {
                binding: 0,
                resource: wgpu::BindingResource::Sampler(&sampler),
            },
            wgpu::BindGroupEntry {
                binding: 1,
                resource: wgpu::BindingResource::TextureView(source.view()),
            },
        ],
    )
}

impl GpuMemoryOwner for FrameBindings {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.buffer(&self.buffer)
    }
}
impl GpuMemoryOwner for DirectMaterial {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.buffer(&self.uniform)?;
        inventory.buffer(&self.brush)?;
        inventory.buffer(&self.stops)?;
        inventory.texture(self.sentinel.texture())
    }
}
impl GpuMemoryOwner for PreparedVector {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.content.visit_gpu_memory(inventory)
    }
}
