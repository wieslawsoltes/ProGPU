use super::*;

/// A safe owned version of the original raw clip inventory. This admission is
/// intentionally the source header/count gate; the raster producer separately
/// validates every original range, Boolean node and segment before GPU mutation.
#[derive(Clone, Debug)]
pub struct NativeDirectClipChain {
    pub flags: u32,
    pub paths: Arc<[wire::ClipPath]>,
    pub segments: Arc<[wire::PathSegment]>,
    pub boolean_nodes: Arc<[wire::PathBooleanNode]>,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeDirectMaskPrefix {
    Legacy,
    ClipChain,
}
/// The raw source fields remain independent. Unused fields are not sanitized
/// into an admitted kind, and a selected texture retains its real owner.
#[derive(Clone, Debug)]
pub struct NativeDirectMask<T> {
    pub prefix: NativeDirectMaskPrefix,
    pub kind: u32,
    pub flags: u32,
    pub reserved: u32,
    pub texture: Option<T>,
    pub width: u32,
    pub height: u32,
    pub sampling: u32,
    pub texture_format: u32,
    pub revision: u32,
    pub reserved2: u32,
    pub destination_rect: wire::ImageRect,
    pub bounds: wire::ImageRect,
    pub transform: wire::Affine2d,
    pub corner_radii_x: [f32; 4],
    pub corner_radii_y: [f32; 4],
    pub opacity: f32,
    pub reserved3: u32,
    pub clip_chain: Option<Arc<NativeDirectClipChain>>,
}
impl<T: Clone> NativeDirectMask<T> {
    pub(super) fn resolve(&self, is_target: &impl Fn(&T) -> bool) -> Result<Self, Error> {
        if self.flags != 0 || self.reserved != 0 || self.reserved2 != 0 || self.reserved3 != 0 {
            return Err(Error::InvalidInput);
        }
        let mut resolved = self.clone();
        if self.prefix == NativeDirectMaskPrefix::Legacy {
            resolved.clip_chain = None;
        }
        if resolved.kind == GROUP_MASK_TEXTURE {
            if resolved.texture.as_ref().is_none_or(is_target)
                || !(1..=16384).contains(&resolved.width)
                || !(1..=16384).contains(&resolved.height)
                || resolved.sampling > IMAGE_SAMPLING_LINEAR
                || !(MASK_TEXTURE_R8_UNORM..=MASK_TEXTURE_BGRA8_UNORM)
                    .contains(&resolved.texture_format)
                || resolved.revision == 0
                || !positive_rect(resolved.destination_rect)
                || resolved.clip_chain.is_some()
            {
                return Err(Error::InvalidInput);
            }
            return Ok(resolved);
        }
        if resolved.kind == GROUP_MASK_VECTOR_CLIP_CHAIN {
            let chain = resolved.clip_chain.as_ref().ok_or(Error::InvalidInput)?;
            if self.prefix != NativeDirectMaskPrefix::ClipChain
                || resolved.texture.is_some()
                || resolved.width != 0
                || resolved.height != 0
                || resolved.texture_format != 0
                || resolved.revision == 0
                || chain.flags & !CLIP_CHAIN_STAGED_SIGNED_WINDING != 0
                || chain.paths.is_empty()
                || chain.paths.len() > (1 << 16)
                || chain.segments.is_empty()
                || chain.segments.len() > (1 << 24)
                || chain.boolean_nodes.len() > (1 << 22)
            {
                return Err(Error::InvalidInput);
            }
            return Ok(resolved);
        }
        let t = resolved.transform;
        if resolved.kind != GROUP_MASK_ROUNDED_RECTANGLE
            || resolved.texture.is_some()
            || resolved.width != 0
            || resolved.height != 0
            || resolved.texture_format != 0
            || resolved.revision != 0
            || resolved.clip_chain.is_some()
            || !positive_rect(resolved.bounds)
            || [t.m11, t.m12, t.m21, t.m22, t.m31, t.m32]
                .into_iter()
                .any(|v| !v.is_finite())
            || resolved
                .corner_radii_x
                .into_iter()
                .chain(resolved.corner_radii_y)
                .any(|v| !v.is_finite() || v < 0.0)
            || !resolved.opacity.is_finite()
            || !(0.0..=1.0).contains(&resolved.opacity)
        {
            return Err(Error::InvalidInput);
        }
        let determinant = f64::from(t.m11) * f64::from(t.m22) - f64::from(t.m12) * f64::from(t.m21);
        if !determinant.is_finite() || determinant.abs() <= 0.000001 {
            return Err(Error::InvalidInput);
        }
        let x = resolved.corner_radii_x;
        let y = resolved.corner_radii_y;
        let mut scale = 1.0f32;
        for (available, requested) in [
            (resolved.bounds.width, x[0] + x[1]),
            (resolved.bounds.width, x[3] + x[2]),
            (resolved.bounds.height, y[0] + y[3]),
            (resolved.bounds.height, y[1] + y[2]),
        ] {
            if requested > 0.0 {
                let next = available / requested;
                if next < scale {
                    scale = next;
                }
            }
        }
        scale = scale.clamp(0.0, 1.0);
        for index in 0..4 {
            resolved.corner_radii_x[index] *= scale;
            resolved.corner_radii_y[index] *= scale;
        }
        Ok(resolved)
    }
}
