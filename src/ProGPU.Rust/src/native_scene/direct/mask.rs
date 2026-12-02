use super::*;

/// A safe owned version of the original raw clip inventory. This admission is
/// intentionally the source header/count gate; the raster producer separately
/// validates every original range, Boolean node and segment before GPU mutation.
#[derive(Clone, Debug)]
pub struct NativeDirectClipChain {
    /// Original native clip-chain flags.
    pub flags: u32,
    /// Original ordered vector clip path descriptors.
    pub paths: Arc<[wire::ClipPath]>,
    /// Original path geometry referenced by the clip chain.
    pub segments: Arc<[wire::PathSegment]>,
    /// Original Boolean path program nodes referenced by the clip chain.
    pub boolean_nodes: Arc<[wire::PathBooleanNode]>,
}
/// Original direct mask descriptor prefix provided by the caller.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeDirectMaskPrefix {
    /// Legacy direct mask with sampled or analytic original fields.
    Legacy,
    /// Complete mask descriptor including original clip-chain selection.
    ClipChain,
}
/// The raw source fields remain independent. Unused fields are not sanitized
/// into an admitted kind, and a selected texture retains its real owner.
#[derive(Clone, Debug)]
pub struct NativeDirectMask<T> {
    /// Original descriptor prefix proving the available mask fields.
    pub prefix: NativeDirectMaskPrefix,
    /// Original native group mask kind.
    pub kind: u32,
    /// Original mask interpretation flags.
    pub flags: u32,
    /// Reserved original mask word. Must be zero.
    pub reserved: u32,
    /// Actual selected sampled coverage texture, when present.
    pub texture: Option<T>,
    /// Physical mask texture width.
    pub width: u32,
    /// Physical mask texture height.
    pub height: u32,
    /// Original sampled mask filter selection.
    pub sampling: u32,
    /// Original mask texture pixel format code.
    pub texture_format: u32,
    /// Original mask content revision.
    pub revision: u32,
    /// Reserved original mask word. Must be zero.
    pub reserved2: u32,
    /// Original logical destination rectangle for sampled coverage.
    pub destination_rect: wire::ImageRect,
    /// Original logical source bounds for analytic coverage.
    pub bounds: wire::ImageRect,
    /// Original native mask transform.
    pub transform: wire::Affine2d,
    /// Original horizontal corner radii.
    pub corner_radii_x: [f32; 4],
    /// Original vertical corner radii.
    pub corner_radii_y: [f32; 4],
    /// Original mask opacity multiplier.
    pub opacity: f32,
    /// Reserved original mask word. Must be zero.
    pub reserved3: u32,
    /// Owned original vector clip coverage inventory, when selected.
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
