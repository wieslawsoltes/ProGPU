use super::*;

/// Complete immutable ordered input; the revision belongs to the whole chain.
#[derive(Clone, Debug)]
pub struct NativeDirectEffectChain {
    /// Original ordered built-in effect inventory.
    pub effects: Arc<[wire::GroupEffect]>,
    /// Source revision participating in the retained effect identity.
    pub revision: u32,
    /// Reserved original field. Must be zero.
    pub reserved: u32,
}
impl NativeDirectEffectChain {
    pub(super) fn resolve(&self, dpi_scale: f32) -> Result<Arc<[wire::GroupEffect]>, Error> {
        if self.effects.is_empty()
            || self.effects.len() > MAX_GROUP_EFFECTS as usize
            || self.revision == 0
            || self.reserved != 0
        {
            return Err(Error::InvalidInput);
        }
        let mut effects = Vec::new();
        effects
            .try_reserve_exact(self.effects.len())
            .map_err(|_| Error::Capacity)?;
        for effect in self.effects.iter() {
            effects.push(resolve_direct_effect(*effect, dpi_scale)?);
        }
        Ok(effects.into())
    }
}

/// Original 32-byte Gaussian/box prefix and full 56-byte shadow admission.
/// Copy only the selected original prefix into zeroed storage, including a
/// caller's partial trailing scalar, then publish the complete resolved size.
pub fn resolve_direct_effect(
    effect: wire::GroupEffect,
    dpi_scale: f32,
) -> Result<wire::GroupEffect, Error> {
    if !dpi_scale.is_finite()
        || dpi_scale <= 0.0
        || effect.struct_size < 32
        || !matches!(
            effect.kind,
            GROUP_EFFECT_GAUSSIAN_BLUR | GROUP_EFFECT_DROP_SHADOW | GROUP_EFFECT_BOX_BLUR
        )
        || effect.flags != 0
        || effect.revision == 0
        || effect.reserved != 0
        || effect.reserved2 != 0
        || !effect.sigma_x.is_finite()
        || !effect.sigma_y.is_finite()
        || effect.sigma_x < 0.0
        || effect.sigma_y < 0.0
    {
        return Err(Error::InvalidInput);
    }
    if matches!(
        effect.kind,
        GROUP_EFFECT_GAUSSIAN_BLUR | GROUP_EFFECT_BOX_BLUR
    ) && (effect.sigma_x <= 0.01 || effect.sigma_y <= 0.01)
    {
        return Err(Error::InvalidInput);
    }
    if effect.kind == GROUP_EFFECT_DROP_SHADOW
        && (effect.struct_size < wire::GroupEffect::WIRE_SIZE as u32
            || !effect.offset_x.is_finite()
            || !effect.offset_y.is_finite()
            || [
                effect.color_r,
                effect.color_g,
                effect.color_b,
                effect.color_a,
            ]
            .into_iter()
            .any(|v| !v.is_finite() || !(0.0..=1.0).contains(&v)))
    {
        return Err(Error::InvalidInput);
    }
    let maximum = if effect.kind == GROUP_EFFECT_BOX_BLUR {
        128.0
    } else {
        128.0 / 3.0
    };
    if effect.sigma_x * dpi_scale > maximum || effect.sigma_y * dpi_scale > maximum {
        return Err(Error::InvalidInput);
    }
    let mut original = [0u8; wire::GroupEffect::WIRE_SIZE];
    effect
        .write_into(&mut original)
        .map_err(|_| Error::InvalidInput)?;
    let mut copied = [0u8; wire::GroupEffect::WIRE_SIZE];
    let count = (effect.struct_size as usize).min(copied.len());
    copied[..count].copy_from_slice(&original[..count]);
    let mut resolved = wire::GroupEffect::read(&copied).ok_or(Error::InvalidInput)?;
    resolved.struct_size = wire::GroupEffect::WIRE_SIZE as u32;
    Ok(resolved)
}
