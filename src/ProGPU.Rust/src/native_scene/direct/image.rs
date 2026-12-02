//! Original direct image descriptors and retained vertex/upload decisions.
use super::*;
use crate::{geometry::VectorVertex, mask::MaskUniforms};
mod packet;
pub use packet::{NativeDirectImagePacket, NativeDirectImageUpload};

/// Original direct image descriptor prefix available to the caller.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeDirectImagePrefix {
    /// Legacy image placement and original sampling flags.
    Legacy,
    /// Complete original image sampler descriptor, including cubic and anisotropy.
    FullSampler,
}

/// Actual source-mask owner and the original independent raw metadata. An absent
/// owner requires the complete zero descriptor; it is not an empty mask image.
#[derive(Clone, Debug)]
pub struct NativeDirectImageMask<T> {
    /// Actual optional sampled coverage texture.
    pub texture: Option<T>,
    /// Physical width and height of the mask texture.
    pub size: [u32; 2],
    /// Original logical destination rectangle for the mask.
    pub destination: wire::ImageRect,
    /// Immutable source revision used by mask reuse.
    pub revision: u32,
    /// Original mask sampling flags.
    pub sampling: u32,
}
impl<T> Default for NativeDirectImageMask<T> {
    fn default() -> Self {
        Self {
            texture: None,
            size: [0; 2],
            destination: wire::ImageRect::default(),
            revision: 0,
            sampling: 0,
        }
    }
}
impl<T> NativeDirectImageMask<T> {
    fn validate(&self) -> bool {
        if self.texture.is_some() {
            self.size.into_iter().all(|v| (1..=16384).contains(&v))
                && self.revision != 0
                && self.sampling <= IMAGE_SAMPLING_LINEAR
                && positive_rect(self.destination)
        } else {
            self.size == [0; 2]
                && self.revision == 0
                && self.sampling == 0
                && [
                    self.destination.x,
                    self.destination.y,
                    self.destination.width,
                    self.destination.height,
                ]
                .into_iter()
                .all(|v| v == 0.0)
        }
    }
    /// Original physical mask mapping. The caller first admits the descriptor;
    /// no generic affine inversion or intermediate rounding changes these rows.
    pub fn uniforms(&self, dpi_scale: f32) -> Result<Option<MaskUniforms>, Error> {
        if !self.validate() || !dpi_scale.is_finite() || dpi_scale <= 0.0 {
            return Err(Error::InvalidInput);
        }
        Ok(self.texture.as_ref().map(|_| MaskUniforms {
            coordinate0: [
                self.destination.x * dpi_scale,
                self.destination.y * dpi_scale,
                0.0,
                0.0,
            ],
            coordinate1: [
                1.0 / (self.destination.width * dpi_scale),
                1.0 / (self.destination.height * dpi_scale),
                0.0,
                0.0,
            ],
            bounds: [0.0; 4],
            radii_x: [0.0; 4],
            radii_y: [0.0; 4],
            options: [1.0, 1.0, 0.0, 0.0],
        }))
    }
}

/// Pointer-free direct image input. Caller revisions retain their original
/// meaning: repeated content/image revisions can reuse previous vertices/pixels.
/// Pixel availability is checked only when the actual texture needs uploading.
#[derive(Clone, Debug)]
pub struct NativeDirectImageSource<T> {
    /// Original descriptor prefix proving the available sampler and source fields.
    pub prefix: NativeDirectImagePrefix,
    /// Exact owned inline pixel bytes, when selected by the source flags.
    pub pixels: Option<Arc<[u8]>>,
    /// Physical width and height of the actual image source.
    pub image_size: [u32; 2],
    /// Original byte distance between adjacent source rows.
    pub row_bytes: u32,
    /// Original image filter and sampling flags.
    pub sampling: u32,
    /// Immutable pixel or external view source revision.
    pub image_revision: u32,
    /// Original draw-content revision for retained geometry and placement.
    pub content_revision: u32,
    /// Original source rectangle in image coordinates.
    pub source_rect: wire::ImageRect,
    /// Original destination rectangle in logical target coordinates.
    pub destination_rect: wire::ImageRect,
    /// Original draw transform applied to destination placement.
    pub transform: wire::Affine2d,
    /// Original straight draw opacity.
    pub opacity: f32,
    /// Reserved original source field. Must be zero.
    pub reserved: u32,
    /// Actual borrowed external source view owner, when selected.
    pub external_source: Option<T>,
    /// Original source ownership, format and alpha flags.
    pub source_flags: u32,
    /// Reserved original source field. Must be zero.
    pub reserved2: u32,
    /// Original independent image coverage mask.
    pub mask: NativeDirectImageMask<T>,
    /// Cubic sampler B coefficient for the full sampler prefix.
    pub cubic_b: f32,
    /// Cubic sampler C coefficient for the full sampler prefix.
    pub cubic_c: f32,
    /// Original requested maximum anisotropic sampling level.
    pub max_anisotropy: u32,
    /// Reserved full sampler field. Must be zero when present.
    pub reserved3: u32,
}
/// Actual admitted native sampler settings for a direct image.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeDirectImageSampler {
    /// Whether original magnification filtering is linear.
    pub mag_linear: bool,
    /// Whether original minification filtering is linear.
    pub min_linear: bool,
    /// Whether original mip filtering is linear.
    pub mip_linear: bool,
    /// Selected WebGPU anisotropic sampling level.
    pub max_anisotropy: u16,
    /// Original cubic B and C coefficients.
    pub cubic: [f32; 2],
}
impl<T> NativeDirectImageSource<T> {
    /// Report whether the original source flags select an actual external view.
    pub fn is_external(&self) -> bool {
        self.source_flags & IMAGE_SOURCE_EXTERNAL_VIEW != 0
    }
    /// Complete original descriptor admission, before draw-state/group work.
    pub fn validate(&self, frame: NativeDirectFrame) -> Result<NativeDirectImageSampler, Error> {
        frame.validate()?;
        let full = self.prefix == NativeDirectImagePrefix::FullSampler;
        let cubic = if full {
            [self.cubic_b, self.cubic_c]
        } else {
            [0.0, 0.5]
        };
        let anisotropy = if full { self.max_anisotropy } else { 1 };
        let options =
            crate::native_scene::semantic::values::image_sampler_options(self.sampling, anisotropy)
                .ok_or(Error::InvalidInput)?;
        let t = self.transform;
        if self
            .image_size
            .into_iter()
            .any(|v| !(1..=16384).contains(&v))
            || self.source_flags & !IMAGE_SOURCE_EXTERNAL_VIEW != 0
            || (!self.is_external() && self.row_bytes < self.image_size[0] * 4)
            || (self.is_external() && (self.external_source.is_none() || self.pixels.is_some()))
            || (self.sampling == IMAGE_SAMPLING_CUBIC
                && cubic.into_iter().any(|v| !v.is_finite() || v.abs() > 16.0))
            || !self.mask.validate()
            || self.image_revision == 0
            || self.content_revision == 0
            || !positive_rect(self.source_rect)
            || !positive_rect(self.destination_rect)
            || self.source_rect.x < 0.0
            || self.source_rect.y < 0.0
            || self.source_rect.x + self.source_rect.width > self.image_size[0] as f32
            || self.source_rect.y + self.source_rect.height > self.image_size[1] as f32
            || [t.m11, t.m12, t.m21, t.m22, t.m31, t.m32]
                .into_iter()
                .any(|v| !v.is_finite())
            || !self.opacity.is_finite()
            || !(0.0..=1.0).contains(&self.opacity)
            || self.reserved != 0
            || self.reserved2 != 0
            || (full && self.reserved3 != 0)
        {
            return Err(Error::InvalidInput);
        }
        Ok(NativeDirectImageSampler {
            mag_linear: options.mag_linear,
            min_linear: options.min_linear,
            mip_linear: options.mip_linear,
            max_anisotropy: options.max_anisotropy,
            cubic,
        })
    }
}
