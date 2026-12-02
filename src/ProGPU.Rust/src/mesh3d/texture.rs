//! Actual source texture leases, independent of geometry and source wire data.
use super::*;
use crate::{
    image::{GpuImage, ImageAlpha},
    image_effect::ImageEffectTextureGeneration,
};

/// Keep actual external producer state alive through queue completion. Its Drop
/// is the source's once-only release point; no polling, destruction or callback
/// is performed by scene encoding. Browser owners need not be Send/Sync.
#[cfg(not(target_arch = "wasm32"))]
pub trait MeshTextureLeaseOwner: std::fmt::Debug + Send + Sync {}
#[cfg(not(target_arch = "wasm32"))]
impl<T: std::fmt::Debug + Send + Sync> MeshTextureLeaseOwner for T {}
/// Keep the original browser texture producer on its local executor through
/// GPU completion. Dropping the owner releases the actual retained source.
#[cfg(target_arch = "wasm32")]
pub trait MeshTextureLeaseOwner: std::fmt::Debug {}
#[cfg(target_arch = "wasm32")]
impl<T: std::fmt::Debug> MeshTextureLeaseOwner for T {}
/// Kind of original texture lease requested during material preparation.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum MeshTextureRequest {
    /// Acquire a single color texture generation.
    Rgb,
    /// Acquire the original luma and chroma plane pair.
    Planar,
}
/// Read-only physical source facts used before texture acquisition. A producer
/// may return unavailable metadata without pretending its source is empty.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct MeshTextureMetadata {
    /// Device that owns the actual source texture handles.
    pub device: wgpu::Device,
    /// Physical facts about the luma or single color texture.
    pub luma: MeshTexturePlaneMetadata,
    /// Physical facts about the chroma plane when the source supplies one.
    pub chroma: Option<MeshTexturePlaneMetadata>,
}
/// Physical dimensions and storage format of one source plane.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct MeshTexturePlaneMetadata {
    /// Width and height of this plane in texels.
    pub size: [u32; 2],
    /// Actual wgpu storage format of this source plane.
    pub format: wgpu::TextureFormat,
}
impl MeshTextureMetadata {
    pub(crate) fn from_lease(lease: &MeshTextureLease, planar: bool) -> Self {
        let plane = |texture: &wgpu::Texture| MeshTexturePlaneMetadata {
            size: [texture.width(), texture.height()],
            format: texture.format(),
        };
        Self {
            device: lease.device().clone(),
            luma: plane(lease.luma()),
            chroma: if planar {
                lease.chroma().map(plane)
            } else {
                None
            },
        }
    }
}
/// Original context-aware/planar acquisition seam. `None` is the original false
/// capability result and selects the canonical white material fallback.
/// Implementations bridge their actual context/generic/planar source contract;
/// no lease acquisition occurs during encoding.
pub trait MeshTextureSource: MeshTextureLeaseOwner {
    /// Report whether the source exposes an original planar acquisition route.
    fn supports_planar(&self) -> bool {
        false
    }
    /// Read-only admission facts; this must not acquire or mutate source textures.
    /// Unknown metadata is allowed for ordinary sampling. A potential live blur
    /// needs actual dimensions/formats before the renderer admits its allocations.
    fn metadata(
        &self,
        _device: &wgpu::Device,
        _request: MeshTextureRequest,
    ) -> Option<MeshTextureMetadata> {
        None
    }
    /// Acquire the actual source generation, or report its capability unavailable.
    fn acquire(
        &self,
        device: &wgpu::Device,
        request: MeshTextureRequest,
    ) -> Result<Option<MeshTextureLease>, Error>;
}
#[derive(Clone, Debug)]
struct Lease {
    device: wgpu::Device,
    luma: wgpu::Texture,
    chroma: Option<wgpu::Texture>,
    alpha: ImageAlpha,
    owner: Option<Arc<dyn MeshTextureLeaseOwner>>,
    generations: Option<(
        ImageEffectTextureGeneration,
        Option<ImageEffectTextureGeneration>,
    )>,
}
/// Immutable selected physical texture handles and their genuine producer owner.
#[derive(Clone, Debug)]
pub struct MeshTextureLease(Arc<Lease>);
impl MeshTextureLease {
    /// Retain an actual image and all its nested producer/release ownership.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "the browser lease shares the original image owner through the public Arc source contract"
        )
    )]
    pub fn from_image(image: GpuImage) -> Self {
        Self(Arc::new(Lease {
            device: image.device().clone(),
            luma: image.texture().clone(),
            chroma: None,
            alpha: image.alpha(),
            owner: Some(Arc::new(image)),
            generations: None,
        }))
    }
    /// Retain the original raw texture plane(s) together with a genuine producer
    /// lease. The supplied device must be their actual creating device; wgpu also
    /// independently enforces this when the selected handles are bound.
    pub fn owned(
        device: &wgpu::Device,
        luma: &wgpu::Texture,
        chroma: Option<&wgpu::Texture>,
        alpha: ImageAlpha,
        owner: Arc<dyn MeshTextureLeaseOwner>,
    ) -> Result<Self, Error> {
        Self::create(device, luma, chroma, alpha, Some(owner))
    }
    /// Explicit borrowed source: native handles are retained, but callers retain
    /// their external source and must not explicitly destroy textures in flight.
    pub fn borrowed(
        device: &wgpu::Device,
        luma: &wgpu::Texture,
        chroma: Option<&wgpu::Texture>,
        alpha: ImageAlpha,
    ) -> Result<Self, Error> {
        Self::create(device, luma, chroma, alpha, None)
    }
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "preserve exact lease identity and the external owner across implementations"
        )
    )]
    fn create(
        device: &wgpu::Device,
        luma: &wgpu::Texture,
        chroma: Option<&wgpu::Texture>,
        alpha: ImageAlpha,
        owner: Option<Arc<dyn MeshTextureLeaseOwner>>,
    ) -> Result<Self, Error> {
        let sampled = |texture: &wgpu::Texture| {
            texture.dimension() == wgpu::TextureDimension::D2
                && texture.depth_or_array_layers() == 1
                && texture.sample_count() == 1
                && texture
                    .usage()
                    .contains(wgpu::TextureUsages::TEXTURE_BINDING)
        };
        if !sampled(luma) || chroma.is_some_and(|texture| !sampled(texture)) {
            return Err(Error::InvalidInput);
        }
        Ok(Self(Arc::new(Lease {
            device: device.clone(),
            luma: luma.clone(),
            chroma: chroma.cloned(),
            alpha,
            owner,
            generations: None,
        })))
    }
    /// Borrow the device owning this selected generation.
    pub fn device(&self) -> &wgpu::Device {
        &self.0.device
    }
    /// Borrow the acquired luma or single color texture.
    pub fn luma(&self) -> &wgpu::Texture {
        &self.0.luma
    }
    /// Borrow the acquired chroma texture when this lease contains both planes.
    pub fn chroma(&self) -> Option<&wgpu::Texture> {
        self.0.chroma.as_ref()
    }
    /// Return the alpha representation of the acquired source.
    pub fn alpha(&self) -> ImageAlpha {
        self.0.alpha
    }
    /// Return the luma or single color texture dimensions in texels.
    pub fn size(&self) -> [u32; 2] {
        [self.0.luma.width(), self.0.luma.height()]
    }
    /// Return actual producer generations when the acquisition provides them.
    pub fn generations(
        &self,
    ) -> Option<(
        ImageEffectTextureGeneration,
        Option<ImageEffectTextureGeneration>,
    )> {
        self.0.generations
    }
    /// Retain actual content/view revisions. Missing metadata disables reuse; it
    /// never invents a stable source generation for mutable producer pixels.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "the new immutable lease retains the same browser producer generation"
        )
    )]
    pub fn with_generations(
        &self,
        luma: ImageEffectTextureGeneration,
        chroma: Option<ImageEffectTextureGeneration>,
    ) -> Result<Self, Error> {
        if self.0.chroma.is_some() != chroma.is_some() {
            return Err(Error::InvalidInput);
        }
        let mut value = (*self.0).clone();
        value.generations = Some((luma, chroma));
        Ok(Self(Arc::new(value)))
    }
    /// Called immediately after submitting all commands that sample this lease.
    /// Actual callback owners survive even if the prepared scene is then dropped.
    pub fn retain_submitted(&self, queue: &wgpu::Queue) {
        if let Some(owner) = self.0.owner.clone() {
            crate::submission::retain_submitted(queue, owner);
        }
    }
}
impl MeshTextureSource for MeshTextureLease {
    fn supports_planar(&self) -> bool {
        self.0.chroma.is_some()
    }
    fn metadata(
        &self,
        _device: &wgpu::Device,
        request: MeshTextureRequest,
    ) -> Option<MeshTextureMetadata> {
        Some(MeshTextureMetadata::from_lease(
            self,
            request == MeshTextureRequest::Planar,
        ))
    }
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "the selected plane lease keeps the same original browser owner"
        )
    )]
    fn acquire(
        &self,
        _device: &wgpu::Device,
        request: MeshTextureRequest,
    ) -> Result<Option<MeshTextureLease>, Error> {
        if request == MeshTextureRequest::Planar {
            return Ok(self.0.chroma.is_some().then(|| self.clone()));
        }
        if self.0.chroma.is_none() {
            return Ok(Some(self.clone()));
        }
        let mut value = (*self.0).clone();
        value.chroma = None;
        if let Some((luma, _)) = value.generations {
            value.generations = Some((luma, None));
        }
        Ok(Some(Self(Arc::new(value))))
    }
}
