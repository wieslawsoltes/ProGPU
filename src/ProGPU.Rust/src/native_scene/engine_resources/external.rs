//! Actual device-bound image views and exact ordered native sideband identity.
use super::*;
use crate::native_scene::engine_gpu::{GpuMemoryOwner, GpuOwner, NativeGpuMemoryInventory};
/// An owned source lease retained alongside actual external texture handles.
#[cfg(not(target_arch = "wasm32"))]
pub trait NativeImageTextureOwner: std::fmt::Debug + Send + Sync {}
#[cfg(not(target_arch = "wasm32"))]
impl<T: std::fmt::Debug + Send + Sync> NativeImageTextureOwner for T {}
/// A browser-local source lease retained alongside its actual external texture.
#[cfg(target_arch = "wasm32")]
pub trait NativeImageTextureOwner: std::fmt::Debug {}
#[cfg(target_arch = "wasm32")]
impl<T: std::fmt::Debug> NativeImageTextureOwner for T {}
#[derive(Debug)]
struct TextureStorage {
    device: wgpu::Device,
    texture: wgpu::Texture,
    view: wgpu::TextureView,
    size: [u32; 2],
    _producer: Option<Arc<dyn NativeImageTextureOwner>>,
}
/// Retains the actual selected view, including nondefault mip views and planar
/// formats. Declared view extent is source metadata; no view is reconstructed.
#[derive(Clone, Debug)]
pub struct NativeImageTexture(GpuOwner<TextureStorage>);
impl NativeImageTexture {
    /// Retain one admitted actual texture view and its optional source owner.
    pub fn from_view(
        device: &wgpu::Device,
        texture: &wgpu::Texture,
        view: &wgpu::TextureView,
        size: [u32; 2],
        producer: Option<Arc<dyn NativeImageTextureOwner>>,
    ) -> Result<Self, Error> {
        if size.into_iter().any(|n| !(1..=16384).contains(&n))
            || texture.dimension() != wgpu::TextureDimension::D2
            || texture.sample_count() != 1
            || !texture
                .usage()
                .contains(wgpu::TextureUsages::TEXTURE_BINDING)
        {
            return Err(Error::InvalidInput);
        }
        Ok(Self(GpuOwner::new(TextureStorage {
            device: device.clone(),
            texture: texture.clone(),
            view: view.clone(),
            size,
            _producer: producer,
        })))
    }
    /// Retain the texture and producer of an admitted GPU image.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "The retained image needs the same shared producer lease type as a selected external view"
        )
    )]
    pub fn from_image(image: &crate::image::GpuImage) -> Result<Self, Error> {
        Self::from_view(
            image.device(),
            image.texture(),
            &image.texture().create_view(&Default::default()),
            image.size(),
            Some(Arc::new(image.clone())),
        )
    }
    /// Borrow the actual owning WebGPU device.
    pub fn device(&self) -> &wgpu::Device {
        &self.0.device
    }
    /// Borrow the actual source texture backing this view.
    pub fn texture(&self) -> &wgpu::Texture {
        &self.0.texture
    }
    /// Borrow the exact view selected for sampling.
    pub fn view(&self) -> &wgpu::TextureView {
        &self.0.view
    }
    /// Return the selected physical texture view dimensions.
    pub fn size(&self) -> [u32; 2] {
        self.0.size
    }
    /// Compare the actual view and device identities for reuse.
    pub fn same_view(&self, other: &Self) -> bool {
        self.0.view == other.0.view
    }
    pub(crate) fn owner_identity(&self) -> usize {
        GpuOwner::as_ptr(&self.0) as usize
    }
    /// Retain source release owners and actual handles through completion of all
    /// work submitted before this call, independently of prepared-page lifetime.
    pub fn retain_submitted(&self, queue: &wgpu::Queue) {
        let owner = self.0.clone();
        crate::submission::retain_submitted(queue, owner);
    }
}
/// One original external image declaration and its actual view owner.
#[derive(Clone, Debug)]
pub struct NativeExternalImageBinding {
    /// Exact resource identity, generation, role and physical dimensions.
    pub info: NativeExternalImageInfo,
    /// Actual device-owned texture view and its source lease.
    pub image: NativeImageTexture,
}
/// Ordered original external image bindings admitted for one actual device.
#[derive(Clone, Debug)]
pub struct NativeExternalImages {
    device: wgpu::Device,
    bindings: Arc<[NativeExternalImageBinding]>,
    info: Arc<[NativeExternalImageInfo]>,
}
impl NativeExternalImages {
    /// Admit the complete ordered external binding table on this device.
    pub fn new(
        device: &wgpu::Device,
        bindings: Vec<NativeExternalImageBinding>,
    ) -> Result<Self, Error> {
        let mut info = allocate(bindings.len())?;
        for b in &bindings {
            if b.image.device() != device || b.info.size != b.image.size() {
                return Err(Error::ResourceDomain);
            }
            info.push(b.info);
        }
        if !external_info_valid(&info) {
            return Err(Error::InvalidInput);
        }
        Ok(Self {
            device: device.clone(),
            bindings: bindings.into(),
            info: info.into(),
        })
    }
    /// Borrow the device owning all admitted views.
    pub fn device(&self) -> &wgpu::Device {
        &self.device
    }
    /// Borrow the original ordered source declarations and actual view owners.
    pub fn bindings(&self) -> &[NativeExternalImageBinding] {
        &self.bindings
    }
    /// Borrow the device-independent declaration inventory for scene preflight.
    pub fn metadata(&self) -> &[NativeExternalImageInfo] {
        &self.info
    }
    /// Look up the exact resource identity, generation and role.
    pub fn find(
        &self,
        id: u64,
        generation: u64,
        role: NativeImageRole,
    ) -> Option<&NativeExternalImageBinding> {
        self.bindings
            .get(external_slot(&self.info, id, generation, role)?)
    }
    /// Original binding update identity includes every actual view and extent.
    /// A changed table invalidates image, glyph-paint and 3D execution caches.
    pub fn same_bindings(&self, other: &Self) -> bool {
        self.device == other.device
            && self.info == other.info
            && self
                .bindings
                .iter()
                .zip(other.bindings.iter())
                .all(|(a, b)| a.image.same_view(&b.image))
    }
    /// Retain these actual views and source leases through queue completion.
    pub fn retain_submitted(&self, queue: &wgpu::Queue) {
        let owner = self.clone();
        crate::submission::retain_submitted(queue, owner);
    }
}

impl GpuMemoryOwner for NativeExternalImages {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        for binding in self.bindings.iter() {
            inventory.borrowed_view(binding.image.view())?;
        }
        Ok(())
    }
}
