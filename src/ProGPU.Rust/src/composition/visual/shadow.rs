//! Independent source alpha for the original retained drop-shadow effect.
use super::*;

/// Original WinUI shadow source selection. Default's content inheritance is an
/// explicit owner contract, not inferred from source pixels or receiving bounds.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum CompositionDropShadowSourcePolicy {
    /// Use the original default source selection with its explicit owner contract.
    #[default]
    Default,
    /// Inherit opacity from the visual content.
    InheritFromVisualContent,
}

/// Original WinUI drop-shadow properties. The Z offset remains in the source
/// descriptor; the scene effect consumes the original X/Y components.
#[derive(Clone, Debug, PartialEq)]
pub struct CompositionDropShadowProperties {
    /// Nonnegative Gaussian radius applied independently to both axes.
    pub blur_radius: f32,
    /// Original straight RGBA bytes.
    pub color: [u8; 4],
    /// Original retained mask brush.
    pub mask: Option<CompositionBrush>,
    /// Original finite three-axis source offset.
    pub offset: [f32; 3],
    /// Original multiplicative shadow opacity in [0, 1].
    pub opacity: f32,
    /// Explicit inherited-content selection.
    pub source_policy: CompositionDropShadowSourcePolicy,
}

impl Default for CompositionDropShadowProperties {
    fn default() -> Self {
        Self {
            blur_radius: 9.0,
            color: [0, 0, 0, 255],
            mask: None,
            offset: [0.0; 3],
            opacity: 1.0,
            source_policy: CompositionDropShadowSourcePolicy::Default,
        }
    }
}

pub(super) struct ShadowState {
    domain: Rc<Domain>,
    value: CompositionDropShadowProperties,
    revision: i64,
    disposed: bool,
    owners: Vec<Weak<RefCell<Node>>>,
}

/// Shared composition shadow identity, with weak visual-owner subscriptions.
#[derive(Clone)]
pub struct CompositionShadow(pub(super) Rc<RefCell<ShadowState>>);

impl PartialEq for CompositionShadow {
    fn eq(&self, other: &Self) -> bool {
        Rc::ptr_eq(&self.0, &other.0)
    }
}

impl Eq for CompositionShadow {}

impl std::fmt::Debug for CompositionShadow {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        let state = self.0.borrow();
        f.debug_struct("CompositionShadow")
            .field("identity", &Rc::as_ptr(&self.0))
            .field("revision", &state.revision)
            .field("disposed", &state.disposed)
            .finish()
    }
}

impl CompositionShadow {
    /// Actual mutable shadow revision. Frozen visual snapshots retain the
    /// complete effect and mask owner from the selected generation.
    pub fn revision(&self) -> i64 {
        self.0.borrow().revision
    }

    /// Whether this original resource has been explicitly disposed.
    pub fn is_disposed(&self) -> bool {
        self.0.borrow().disposed
    }

    /// Detach the original mask binding and every live owner of this shadow.
    pub fn dispose(&self) {
        let (mask, owners) = {
            let mut state = self.0.borrow_mut();
            if state.disposed {
                return;
            }
            state.disposed = true;
            increment(&mut state.revision);
            (state.value.mask.take(), std::mem::take(&mut state.owners))
        };
        if let Some(mask) = mask {
            mask.remove_owner(&self.subscriber());
        }
        for owner in owners.into_iter().rev().filter_map(|owner| owner.upgrade()) {
            let removed = {
                let mut node = owner.borrow_mut();
                if matches!(&node.effect, Some(EffectBinding::Shadow(binding)) if binding.shadow == *self)
                {
                    node.effect = None;
                    true
                } else {
                    false
                }
            };
            if removed {
                Visual(owner).invalidate();
            }
        }
    }

    fn subscriber(&self) -> Subscriber {
        Subscriber::Shadow(Rc::downgrade(&self.0))
    }

    pub(super) fn invalidate(&self) {
        let owners = {
            let mut state = self.0.borrow_mut();
            if state.disposed {
                return;
            }
            increment(&mut state.revision);
            state.owners.retain(|owner| owner.strong_count() != 0);
            state
                .owners
                .iter()
                .rev()
                .filter_map(|owner| owner.upgrade())
                .collect::<Vec<_>>()
        };
        for owner in owners {
            Visual(owner).invalidate();
        }
    }

    fn ensure_domain(&self, domain: &Rc<Domain>) -> Result<(), Error> {
        let state = self.0.borrow();
        if state.disposed || !Rc::ptr_eq(domain, &state.domain) {
            return Err(Error::ResourceDomain);
        }
        Ok(())
    }

    fn add_owner(&self, owner: Weak<RefCell<Node>>) {
        let mut state = self.0.borrow_mut();
        state.owners.retain(|owner| owner.strong_count() != 0);
        if !state.owners.iter().any(|existing| existing.ptr_eq(&owner)) {
            state.owners.push(owner);
        }
    }

    fn remove_owner(&self, owner: &Weak<RefCell<Node>>) {
        self.0
            .borrow_mut()
            .owners
            .retain(|existing| existing.strong_count() != 0 && !existing.ptr_eq(owner));
    }
}

/// Mutable WinUI drop shadow. Binding it to a sprite or layer uses that
/// visual's original default source policy.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct CompositionDropShadow(CompositionShadow);

impl CompositionDropShadow {
    /// Share the actual assignable base shadow identity.
    pub fn shadow(&self) -> CompositionShadow {
        self.0.clone()
    }

    /// Current source properties and the exact mask brush identity.
    pub fn properties(&self) -> CompositionDropShadowProperties {
        self.0.0.borrow().value.clone()
    }

    /// Atomically publish one complete validated WinUI property update.
    pub fn set_properties(&self, value: CompositionDropShadowProperties) -> Result<(), Error> {
        if !value.blur_radius.is_finite()
            || value.blur_radius < 0.0
            || !value.opacity.is_finite()
            || !(0.0..=1.0).contains(&value.opacity)
            || value.offset.iter().any(|component| !component.is_finite())
        {
            return Err(Error::InvalidInput);
        }
        let domain = self.0.0.borrow().domain.clone();
        self.0.ensure_domain(&domain)?;
        if let Some(mask) = &value.mask {
            mask.ensure_domain(&domain)?;
        }
        let new_mask = value.mask.clone();
        let old_mask = {
            let mut state = self.0.0.borrow_mut();
            if state.value == value {
                return Ok(());
            }
            std::mem::replace(&mut state.value, value).mask
        };
        if old_mask != new_mask {
            let subscriber = self.0.subscriber();
            if let Some(old_mask) = old_mask {
                old_mask.remove_owner(&subscriber);
            }
            if let Some(new_mask) = new_mask {
                new_mask.add_owner(subscriber);
            }
        }
        self.0.invalidate();
        Ok(())
    }
}

impl std::ops::Deref for CompositionDropShadow {
    type Target = CompositionShadow;

    fn deref(&self) -> &Self::Target {
        &self.0
    }
}

impl From<CompositionDropShadow> for CompositionShadow {
    fn from(value: CompositionDropShadow) -> Self {
        value.0
    }
}

impl VisualCompositor {
    /// Create a new WinUI drop-shadow owner with the original defaults.
    pub fn create_drop_shadow(&self) -> CompositionDropShadow {
        CompositionDropShadow(CompositionShadow(Rc::new(RefCell::new(ShadowState {
            domain: self.0.clone(),
            value: CompositionDropShadowProperties::default(),
            revision: 0,
            disposed: false,
            owners: Vec::new(),
        }))))
    }
}

#[derive(Clone)]
pub(super) enum EffectBinding {
    Effect(CompositionEffect),
    Shadow(ShadowBinding),
}

impl EffectBinding {
    pub fn shadow(shadow: CompositionShadow, inherits_content: bool) -> Self {
        Self::Shadow(ShadowBinding {
            shadow,
            inherits_content,
            lowered: Rc::default(),
        })
    }

    pub fn same(&self, other: &Self) -> bool {
        match (self, other) {
            (Self::Effect(a), Self::Effect(b)) => a == b,
            (Self::Shadow(a), Self::Shadow(b)) => {
                a.shadow == b.shadow && a.inherits_content == b.inherits_content
            }
            _ => false,
        }
    }

    pub fn ensure_domain(&self, domain: &Rc<Domain>) -> Result<(), Error> {
        match self {
            Self::Effect(effect) => effect.ensure_domain(domain),
            Self::Shadow(binding) => binding.shadow.ensure_domain(domain),
        }
    }

    pub fn add_owner(&self, owner: Weak<RefCell<Node>>) {
        match self {
            Self::Effect(effect) => effect.add_owner(Subscriber::Visual(owner)),
            Self::Shadow(binding) => binding.shadow.add_owner(owner),
        }
    }

    pub fn remove_owner(&self, owner: &Weak<RefCell<Node>>) {
        match self {
            Self::Effect(effect) => effect.remove_owner(&Subscriber::Visual(owner.clone())),
            Self::Shadow(binding) => binding.shadow.remove_owner(owner),
        }
    }

    pub fn resolve(&self, size: [f32; 2]) -> Result<(i64, CompositionEffectValue), Error> {
        match self {
            Self::Effect(effect) => Ok((effect.revision(), effect.value())),
            Self::Shadow(binding) => binding.resolve(size),
        }
    }
}

type LoweredShadow = (i64, [u32; 2], CompositionEffectValue);

#[derive(Clone)]
pub(super) struct ShadowBinding {
    pub shadow: CompositionShadow,
    inherits_content: bool,
    lowered: Rc<RefCell<Option<LoweredShadow>>>,
}

impl ShadowBinding {
    fn resolve(&self, size: [f32; 2]) -> Result<(i64, CompositionEffectValue), Error> {
        let revision = self.shadow.revision();
        let size_bits = size.map(f32::to_bits);
        if let Some((cached_revision, cached_size, value)) = self.lowered.borrow().as_ref()
            && *cached_revision == revision
            && *cached_size == size_bits
        {
            return Ok((revision, value.clone()));
        }
        let source = self.shadow.0.borrow().value.clone();
        let radii = [source.blur_radius; 2];
        let offset = [source.offset[0], source.offset[1]];
        let mut color = source.color.map(|component| f32::from(component) / 255.0);
        color[3] *= source.opacity;
        let effect = if let Some(source) = ShadowOpacitySource::from_composition_brush(
            source.mask.as_ref(),
            source.source_policy,
            self.inherits_content,
            [0.0, 0.0, size[0], size[1]],
        )? {
            CompositionEffectValue::DropShadowSource {
                radii,
                offset,
                color,
                draw_source: true,
                source,
            }
        } else {
            CompositionEffectValue::DropShadow {
                radii,
                offset,
                color,
                draw_source: true,
            }
        };
        *self.lowered.borrow_mut() = Some((revision, size_bits, effect.clone()));
        Ok((revision, effect))
    }
}

/// Immutable original opacity-mask producer. The effect owner's color capture
/// stays independent and is composited above the shadow when DrawSource is true.
#[derive(Clone, Debug)]
pub enum ShadowOpacitySource {
    /// A complete frozen original visual subtree. Its root transform and outer
    /// visual state are excluded during this separate source capture.
    Visual(Arc<VisualSnapshot>),
    /// Actual retained source commands, with the effect frame's source rebasing.
    Picture(Arc<Scene>),
    /// Original PrepareSceneBrush source and original receiving rectangle.
    Brush {
        /// Frozen brush which paints the source alpha.
        brush: Arc<CompositionBrushSnapshot>,
        /// Original receiving rectangle expressed as x, y, width, and height.
        bounds: [f32; 4],
    },
}
impl PartialEq for ShadowOpacitySource {
    fn eq(&self, other: &Self) -> bool {
        match (self, other) {
            (Self::Visual(a), Self::Visual(b)) => Arc::ptr_eq(a, b),
            (Self::Picture(a), Self::Picture(b)) => Arc::ptr_eq(a, b),
            (
                Self::Brush {
                    brush: a,
                    bounds: x,
                },
                Self::Brush {
                    brush: b,
                    bounds: y,
                },
            ) => Arc::ptr_eq(a, b) && x == y,
            _ => false,
        }
    }
}
impl ShadowOpacitySource {
    /// Freeze the original WinUI mask selection. None means inherited visual
    /// content; a null noninheriting mask produces the original opaque rectangle.
    /// A CompositionMaskBrush has no PrepareSceneBrush result on this path and
    /// therefore produces an empty mask while retaining its actual dependencies.
    #[expect(
        clippy::arc_with_non_send_sync,
        reason = "the public shadow source owner shares identity across visual and scene commands"
    )]
    pub fn from_composition_brush(
        mask: Option<&CompositionBrush>,
        policy: CompositionDropShadowSourcePolicy,
        default_inherits_content: bool,
        bounds: [f32; 4],
    ) -> Result<Option<Arc<Self>>, Error> {
        if bounds.iter().any(|v| !v.is_finite()) || bounds[2] < 0.0 || bounds[3] < 0.0 {
            return Err(Error::InvalidInput);
        }
        if mask.is_none()
            && (policy == CompositionDropShadowSourcePolicy::InheritFromVisualContent
                || default_inherits_content)
        {
            return Ok(None);
        }
        let brush = if let Some(mask) = mask {
            mask.resolve(bounds)?
        } else {
            CompositionBrushValue::Color([255; 4]).resolve(bounds)?
        };
        Ok(Some(Arc::new(Self::Brush {
            brush: Arc::new(brush),
            bounds,
        })))
    }
    #[expect(
        clippy::arc_with_non_send_sync,
        reason = "frozen scene generations can retain local cached-picture producers"
    )]
    pub(crate) fn recording(&self) -> Result<Option<Arc<Scene>>, Error> {
        match self {
            Self::Visual(_) => Ok(None),
            Self::Picture(scene) => Ok(Some(scene.clone())),
            Self::Brush { brush, bounds } => {
                if bounds.iter().any(|v| !v.is_finite()) || bounds[2] < 0.0 || bounds[3] < 0.0 {
                    return Err(Error::InvalidInput);
                }
                let mut scene = Scene::default();
                if bounds[2] > 0.0
                    && bounds[3] > 0.0
                    && !matches!(brush.as_ref(), CompositionBrushSnapshot::Mask { .. })
                {
                    brush.record(&mut scene, *bounds)?;
                }
                Ok(Some(Arc::new(scene)))
            }
        }
    }
    pub(crate) fn cacheable(&self) -> bool {
        match self {
            Self::Picture(scene) => scene.visual_page_cacheable(),
            Self::Brush { .. } => true,
            Self::Visual(visual) => {
                let mut cacheable = true;
                visual.visit_pages(&mut |v| {
                    cacheable &= v.page().can_cache_incremental_page()
                        && v.page().scene().visual_page_cacheable();
                });
                cacheable
            }
        }
    }
}
