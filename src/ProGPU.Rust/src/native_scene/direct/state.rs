use super::*;

/// The original append-only field boundaries, represented without raw pointers
/// or dependence on the host pointer width. Later fields remain unselected.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, PartialOrd, Ord)]
pub enum NativeDirectStatePrefix {
    /// Original descriptor prefix with source opacity and clip.
    Legacy,
    /// Original group opacity and revision fields are available.
    Group,
    /// Original group mask fields are available.
    Mask,
    /// Original single effect fields are available.
    Effect,
    /// Original effect-chain fields are available.
    EffectChain,
    /// Original group blend-mode field is available.
    BlendMode,
    /// All current original direct-state fields are available.
    #[default]
    Current,
}

/// Owned direct-frame input. `opacity` affects source geometry; group opacity
/// applies once to the resulting group. Neither value substitutes for the other.
#[derive(Clone, Debug)]
pub struct NativeDirectDrawState<T> {
    /// Original prefix proving which optional fields have been supplied.
    pub prefix: NativeDirectStatePrefix,
    /// Original direct draw state flags.
    pub flags: u32,
    /// Original direct draw opacity.
    pub opacity: f32,
    /// Reserved original state field. Must be zero.
    pub reserved: u32,
    /// Original logical source clip rectangle.
    pub clip_rect: wire::ImageRect,
    /// Original isolated group opacity.
    pub group_opacity: f32,
    /// Original group content revision.
    pub group_revision: u32,
    /// Original optional group coverage mask.
    pub group_mask: Option<Arc<NativeDirectMask<T>>>,
    /// Original optional single built-in group effect.
    pub group_effect: Option<wire::GroupEffect>,
    /// Original optional ordered built-in effect chain.
    pub group_effect_chain: Option<Arc<NativeDirectEffectChain>>,
    /// Original native group blend selection.
    pub group_blend_mode: u32,
    /// Reserved original blend field. Must be zero when present.
    pub reserved2: u32,
}
impl<T> Default for NativeDirectDrawState<T> {
    fn default() -> Self {
        Self {
            prefix: NativeDirectStatePrefix::Current,
            flags: 0,
            opacity: 1.0,
            reserved: 0,
            clip_rect: wire::ImageRect::default(),
            group_opacity: 1.0,
            group_revision: 0,
            group_mask: None,
            group_effect: None,
            group_effect_chain: None,
            group_blend_mode: BLEND_SRC_OVER,
            reserved2: 0,
        }
    }
}

/// An atomic resolution result. A selected empty clip retains `Some([0; 4])`
/// and `has_drawable_clip == false`, independently of the no-clip default.
#[derive(Clone, Debug)]
pub struct NativeResolvedDirectState<T> {
    /// Admitted original direct draw opacity.
    pub opacity: f32,
    /// Admitted original group opacity.
    pub group_opacity: f32,
    /// Original revision selected for retained group output.
    pub group_revision: u32,
    /// Admitted native group blend mode.
    pub group_blend_mode: u32,
    /// Optional exact physical clip as X, Y, width and height.
    pub clip: Option<[u32; 4]>,
    /// Whether original clip admission leaves drawable target pixels.
    pub has_drawable_clip: bool,
    /// Exact selected original group mask and source owner.
    pub group_mask: Option<NativeDirectMask<T>>,
    /// Original ordered built-in group effect inventory.
    pub effects: Arc<[wire::GroupEffect]>,
    /// Original revision identifying the selected effect chain.
    pub effect_chain_revision: u32,
}
impl<T> Default for NativeResolvedDirectState<T> {
    fn default() -> Self {
        Self {
            opacity: 1.0,
            group_opacity: 1.0,
            group_revision: 0,
            group_blend_mode: BLEND_SRC_OVER,
            clip: None,
            has_drawable_clip: true,
            group_mask: None,
            effects: Arc::from([]),
            effect_chain_revision: 0,
        }
    }
}
impl<T> NativeResolvedDirectState<T> {
    /// Borrow the first selected built-in group effect, when present.
    pub fn group_effect(&self) -> Option<&wire::GroupEffect> {
        self.effects.last()
    }
}

impl<T: Clone> NativeDirectDrawState<T> {
    /// Resolve in the original field order, before any renderer mutation. The
    /// target predicate must compare the actual selected texture view identity.
    pub fn resolve(
        &self,
        target_size: [u32; 2],
        dpi_scale: f32,
        is_target: impl Fn(&T) -> bool,
    ) -> Result<NativeResolvedDirectState<T>, Error> {
        if target_size.contains(&0) || !dpi_scale.is_finite() || dpi_scale <= 0.0 {
            return Err(Error::InvalidInput);
        }
        if self.flags & !DRAW_STATE_CLIP_RECT != 0
            || self.reserved != 0
            || !self.opacity.is_finite()
            || !(0.0..=1.0).contains(&self.opacity)
        {
            return Err(Error::InvalidInput);
        }
        let mut resolved = NativeResolvedDirectState {
            opacity: self.opacity,
            ..Default::default()
        };
        if self.prefix >= NativeDirectStatePrefix::Group {
            if !self.group_opacity.is_finite() || !(0.0..=1.0).contains(&self.group_opacity) {
                return Err(Error::InvalidInput);
            }
            resolved.group_opacity = self.group_opacity;
            resolved.group_revision = self.group_revision;
        }
        if self.prefix >= NativeDirectStatePrefix::Mask {
            if let Some(mask) = &self.group_mask {
                resolved.group_mask = Some(mask.resolve(&is_target)?);
            }
        }
        if self.prefix >= NativeDirectStatePrefix::Effect {
            if let Some(effect) = self.group_effect {
                let effect = resolve_direct_effect(effect, dpi_scale)?;
                resolved.effect_chain_revision = effect.revision;
                resolved.effects = Arc::from([effect]);
            }
        }
        if self.prefix >= NativeDirectStatePrefix::EffectChain {
            if let Some(chain) = &self.group_effect_chain {
                if !resolved.effects.is_empty() {
                    return Err(Error::InvalidInput);
                }
                resolved.effects = chain.resolve(dpi_scale)?;
                resolved.effect_chain_revision = chain.revision;
            }
        }
        if self.prefix >= NativeDirectStatePrefix::BlendMode {
            if self.group_blend_mode > BLEND_MODULATE {
                return Err(Error::InvalidInput);
            }
            resolved.group_blend_mode = self.group_blend_mode;
        }
        if self.prefix >= NativeDirectStatePrefix::Current && self.reserved2 != 0 {
            return Err(Error::InvalidInput);
        }
        let clip = self.clip_rect;
        if self.flags & DRAW_STATE_CLIP_RECT == 0 {
            if [clip.x, clip.y, clip.width, clip.height]
                .into_iter()
                .any(|v| v != 0.0)
            {
                return Err(Error::InvalidInput);
            }
            return Ok(resolved);
        }
        if !finite_rect(clip) || clip.width < 0.0 || clip.height < 0.0 {
            return Err(Error::InvalidInput);
        }
        resolved.clip = Some([0; 4]);
        let width = target_size[0] as f32;
        let height = target_size[1] as f32;
        let left = snap((clip.x * dpi_scale).clamp(0.0, width));
        let top = snap((clip.y * dpi_scale).clamp(0.0, height));
        let right = snap(((clip.x + clip.width) * dpi_scale).clamp(0.0, width));
        let bottom = snap(((clip.y + clip.height) * dpi_scale).clamp(0.0, height));
        if right <= left || bottom <= top {
            resolved.has_drawable_clip = false;
            return Ok(resolved);
        }
        let x = left.floor() as u32;
        let y = top.floor() as u32;
        resolved.clip = Some([x, y, right.ceil() as u32 - x, bottom.ceil() as u32 - y]);
        Ok(resolved)
    }
}

fn snap(value: f32) -> f32 {
    let rounded = value.round();
    if (value - rounded).abs() < 0.0001 {
        rounded
    } else {
        value
    }
}
