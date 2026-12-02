//! Original hinted-paint view/sampler selection; actual external owners survive
//! consumer submission. Nested picture textures are never inferred here.
use super::*;
use crate::native_scene::engine_gpu::{GpuMemoryOwner, NativeGpuMemoryInventory};
use crate::native_scene::engine_resources::{
    NativeExternalImages, NativeImageTexture, native_image_sampler,
};
/// Exact retained GPU texture, sampler and original per-draw glyph paint binding.
#[derive(Clone, Debug)]
pub struct NativeGlyphPaintTextureBinding {
    /// Original native glyph paint source kind.
    pub kind: u32,
    /// Actual texture selected by this original glyph paint.
    pub image: NativeImageTexture,
    /// Actual sampler selected by the original glyph paint.
    pub sampler: wgpu::Sampler,
    /// GPU group binding the selected texture, sampler and paint record.
    pub binding: wgpu::BindGroup,
}
/// Prepared paint bindings for one exact native glyph generation.
pub struct NativeGlyphPaintBindings {
    page: Arc<PreparedNativeGlyphPage>,
    external: NativeExternalImages,
    bindings: Arc<[wgpu::BindGroup]>,
    textures: Arc<[NativeGlyphPaintTextureBinding]>,
    layout: wgpu::BindGroupLayout,
}
impl NativeGlyphPaintBindings {
    /// The family cache has retained exact paint records, layout and external
    /// views. Rebinding never reruns a source producer or invents a texture.
    pub(crate) fn rebind(
        &self,
        page: Arc<PreparedNativeGlyphPage>,
        external: NativeExternalImages,
    ) -> Self {
        Self {
            page,
            external,
            bindings: self.bindings.clone(),
            textures: self.textures.clone(),
            layout: self.layout.clone(),
        }
    }
    /// Check actual glyph paint limits and selected external source metadata.
    pub fn preflight(
        device: &wgpu::Device,
        page: &PreparedNativeGlyphPage,
        external: &NativeExternalImages,
        sentinel: &NativeImageTexture,
    ) -> Result<(), Error> {
        if page.device() != device {
            return Err(Error::ResourceDomain);
        }
        Self::preflight_source(device, page.page(), external, sentinel)
    }
    /// Complete paint admission before the glyph atlas or any bind group is created.
    pub fn preflight_source(
        device: &wgpu::Device,
        page: &NativeGlyphRasterPage,
        external: &NativeExternalImages,
        sentinel: &NativeImageTexture,
    ) -> Result<(), Error> {
        if sentinel.device() != device {
            return Err(Error::ResourceDomain);
        }
        Self::preflight_metadata(device, page, external)
    }
    /// Whole original external-paint inventory, independent of the engine's
    /// one-texel sentinel allocation. Used by aggregate page preflight.
    pub fn preflight_metadata(
        device: &wgpu::Device,
        page: &NativeGlyphRasterPage,
        external: &NativeExternalImages,
    ) -> Result<(), Error> {
        let source = page.source();
        if external.device() != device || source.external_images() != external.metadata() {
            return Err(Error::ResourceDomain);
        }
        if source.paints().is_empty() {
            return Ok(());
        }
        let limits = device.limits();
        let required = source.paints().len() as u64 * 96;
        if limits.max_bind_groups < 4
            || limits.max_storage_buffers_per_shader_stage < 3
            || limits.max_vertex_attributes < 9
            || limits.max_vertex_buffer_array_stride < 96
            || limits.max_sampled_textures_per_shader_stage < 4
            || limits.max_samplers_per_shader_stage < 3
            || limits.max_texture_dimension_2d == 0
        {
            return Err(Error::UnsupportedExecution);
        }
        if required > limits.max_storage_buffer_binding_size
            || required > limits.max_buffer_size
            || source.materials().brushes().len() as u64 * 256
                > limits.max_storage_buffer_binding_size
            || source.materials().gradient_stops().len() as u64 * 32
                > limits.max_storage_buffer_binding_size
        {
            return Err(Error::Capacity);
        }
        for (paint, resource) in source.paints().iter().zip(source.paint_resources()) {
            if paint.kind == SCENE_GLYPH_PAINT_TEXTURE {
                let binding = external
                    .find(
                        resource.resource_id,
                        resource.generation,
                        NativeImageRole::Primary,
                    )
                    .ok_or(Error::InvalidInput)?;
                if binding
                    .image
                    .size()
                    .into_iter()
                    .any(|n| n == 0 || n > limits.max_texture_dimension_2d)
                {
                    return Err(Error::Capacity);
                }
            }
        }
        Ok(())
    }
    /// Prepare immutable paint bindings and retain their actual texture sources.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "The prepared glyph paint page exposes shared binding identities to the retained replay owner"
        )
    )]
    pub async fn prepare(
        device: &wgpu::Device,
        page: Arc<PreparedNativeGlyphPage>,
        external: &NativeExternalImages,
        texture_layout: &wgpu::BindGroupLayout,
        sentinel: &NativeImageTexture,
        sentinel_sampler: &wgpu::Sampler,
    ) -> Result<Arc<Self>, Error> {
        Self::preflight(device, &page, external, sentinel)?;
        let source = page.page().source();
        let mut bindings = allocate(source.paints().len())?;
        let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
        for (paint, resource) in source.paints().iter().zip(source.paint_resources()) {
            let (image, sampler) = if paint.kind == SCENE_GLYPH_PAINT_TEXTURE {
                let image = external
                    .find(
                        resource.resource_id,
                        resource.generation,
                        NativeImageRole::Primary,
                    )
                    .ok_or(Error::InvalidInput)?
                    .image
                    .clone();
                let mode = (paint.flags & SCENE_GLYPH_PAINT_SAMPLING_MASK) >> 8;
                let sampling = if mode == 0 {
                    IMAGE_SAMPLING_LINEAR
                } else if mode == 1 {
                    IMAGE_SAMPLING_NEAREST
                } else {
                    mode
                };
                let flags = (paint.sampling[2] as u32) << SCENE_IMAGE_ADDRESS_U_SHIFT
                    | (paint.sampling[3] as u32) << SCENE_IMAGE_ADDRESS_V_SHIFT;
                let sampler = native_image_sampler(
                    device,
                    &wire::ImageDraw {
                        sampling,
                        max_anisotropy: 1,
                        flags,
                        ..Default::default()
                    },
                )?;
                (image, sampler)
            } else {
                (sentinel.clone(), sentinel_sampler.clone())
            };
            let binding = device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU native original glyph paint texture"),
                layout: texture_layout,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::Sampler(&sampler),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(image.view()),
                    },
                ],
            });
            bindings.push(NativeGlyphPaintTextureBinding {
                kind: paint.kind,
                image,
                sampler,
                binding,
            });
        }
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        let mut groups = allocate(bindings.len())?;
        for binding in &bindings {
            groups.push(binding.binding.clone());
        }
        Ok(Arc::new(Self {
            page,
            external: external.clone(),
            bindings: groups.into(),
            textures: bindings.into(),
            layout: texture_layout.clone(),
        }))
    }
    /// Borrow the exact GPU glyph page consumed by these paints.
    pub fn page(&self) -> &Arc<PreparedNativeGlyphPage> {
        &self.page
    }
    /// Borrow the actual owning WebGPU device.
    pub fn device(&self) -> &wgpu::Device {
        self.page.device()
    }
    /// Borrow prepared glyph paint bind groups in original order.
    pub fn bindings(&self) -> &[wgpu::BindGroup] {
        &self.bindings
    }
    /// Borrow actual image and sampler owners selected by these paints.
    pub fn textures(&self) -> &[NativeGlyphPaintTextureBinding] {
        &self.textures
    }
    /// Borrow the actual glyph paint layout used for preparation.
    pub fn layout(&self) -> &wgpu::BindGroupLayout {
        &self.layout
    }
    /// Exact complete source bindings, including actual selected view identities.
    pub fn external_images(&self) -> &NativeExternalImages {
        &self.external
    }
    /// Retain all original glyph paint owners through queue completion.
    pub fn retain_submitted(self: &Arc<Self>, queue: &wgpu::Queue) {
        let owner = self.clone();
        crate::submission::retain_submitted(queue, owner);
    }
}

impl GpuMemoryOwner for NativeGlyphPaintBindings {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.external.visit_gpu_memory(inventory)?;
        for texture in self.textures.iter() {
            if texture.kind == SCENE_GLYPH_PAINT_TEXTURE {
                inventory.borrowed_view(texture.image.view())?;
            } else {
                inventory.texture(texture.image.texture())?;
            }
        }
        Ok(())
    }
}
