//! Actual target texture/view ownership used by ordered native execution.
use super::*;
use crate::native_scene::{
    engine_resources::{NativeImageTextureOwner, layers::NativeLayerTexture},
    execution::NativeTargetFormat,
};
#[derive(Debug)]
struct Attachment {
    device: wgpu::Device,
    texture: wgpu::Texture,
    view: wgpu::TextureView,
    owned_capture: bool,
    _producer: Option<Arc<dyn NativeImageTextureOwner>>,
}
/// A retained base-level color attachment. A surface lease or external producer
/// may be retained alongside its actual wgpu texture. No destructor destroys,
/// polls, submits or releases a borrowed producer's texture.
#[derive(Clone, Debug)]
pub struct NativeRenderAttachment(GpuOwner<Attachment>);
impl NativeRenderAttachment {
    /// Wrap the exact texture and view for the selected renderer device.
    pub fn from_texture(
        device: &wgpu::Device,
        texture: &wgpu::Texture,
        producer: Option<Arc<dyn NativeImageTextureOwner>>,
    ) -> Result<Self, Error> {
        Self::create(device, texture, producer, false)
    }
    pub(crate) fn from_capture(
        device: &wgpu::Device,
        texture: &wgpu::Texture,
        producer: Arc<dyn NativeImageTextureOwner>,
    ) -> Result<Self, Error> {
        Self::create(device, texture, Some(producer), true)
    }
    fn create(
        device: &wgpu::Device,
        texture: &wgpu::Texture,
        producer: Option<Arc<dyn NativeImageTextureOwner>>,
        owned_capture: bool,
    ) -> Result<Self, Error> {
        admit(texture)?;
        let view = texture.create_view(&wgpu::TextureViewDescriptor {
            label: Some("Native actual base-level render attachment"),
            mip_level_count: Some(1),
            array_layer_count: Some(1),
            ..Default::default()
        });
        Ok(Self(GpuOwner::new(Attachment {
            device: device.clone(),
            texture: texture.clone(),
            view,
            owned_capture,
            _producer: producer,
        })))
    }
    /// Bind an actual existing allocated layer texture as a render attachment.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "The attachment keeps the actual layer residency lease in the producer type shared with external attachments"
        )
    )]
    pub fn from_layer(layer: &NativeLayerTexture) -> Result<Self, Error> {
        admit(layer.texture())?;
        Ok(Self(GpuOwner::new(Attachment {
            device: layer.device().clone(),
            texture: layer.texture().clone(),
            view: layer.view().clone(),
            owned_capture: false,
            _producer: Some(Arc::new(layer.clone())),
        })))
    }
    /// Borrow the actual device owning this attachment.
    pub fn device(&self) -> &wgpu::Device {
        &self.0.device
    }
    /// Borrow the exact render texture retained by this attachment.
    pub fn texture(&self) -> &wgpu::Texture {
        &self.0.texture
    }
    /// Borrow the exact view selected for rendering.
    pub fn view(&self) -> &wgpu::TextureView {
        &self.0.view
    }
    /// Width and height of the actual attachment in pixels.
    pub fn size(&self) -> [u32; 2] {
        [self.0.texture.width(), self.0.texture.height()]
    }
    /// Return the native format of this actual WebGPU attachment.
    pub fn format(&self) -> NativeTargetFormat {
        match self.0.texture.format() {
            wgpu::TextureFormat::Rgba8Unorm => NativeTargetFormat::Rgba8Unorm,
            wgpu::TextureFormat::Bgra8Unorm => NativeTargetFormat::Bgra8Unorm,
            wgpu::TextureFormat::Rgba8UnormSrgb => NativeTargetFormat::Rgba8UnormSrgb,
            wgpu::TextureFormat::Bgra8UnormSrgb => NativeTargetFormat::Bgra8UnormSrgb,
            wgpu::TextureFormat::R8Unorm => NativeTargetFormat::R8Unorm,
            _ => unreachable!("admitted native target format"),
        }
    }
    /// Retain this attachment until the queue finishes its submitted commands.
    pub fn retain_submitted(&self, queue: &wgpu::Queue) {
        let owner = self.clone();
        crate::submission::retain_submitted(queue, owner);
    }
}
impl GpuMemoryOwner for NativeRenderAttachment {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        if self.0.owned_capture {
            inventory.texture(self.texture())?;
        }
        Ok(())
    }
}
fn admit(texture: &wgpu::Texture) -> Result<(), Error> {
    if texture.width() == 0
        || texture.height() == 0
        || texture.dimension() != wgpu::TextureDimension::D2
        || texture.depth_or_array_layers() != 1
        || texture.sample_count() != 1
        || !texture
            .usage()
            .contains(wgpu::TextureUsages::RENDER_ATTACHMENT)
        || !matches!(
            texture.format(),
            wgpu::TextureFormat::Rgba8Unorm
                | wgpu::TextureFormat::Bgra8Unorm
                | wgpu::TextureFormat::Rgba8UnormSrgb
                | wgpu::TextureFormat::Bgra8UnormSrgb
                | wgpu::TextureFormat::R8Unorm
        )
    {
        return Err(Error::InvalidInput);
    }
    Ok(())
}
