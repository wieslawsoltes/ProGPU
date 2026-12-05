//! Typed source visuals, attachments and same-channel ownership.
use super::*;

#[derive(Clone, Debug)]
pub(super) struct Visual {
    pub offset: [f64; 2],
    pub opacity: f64,
    pub transform: u32,
    pub effect: u32,
    pub cache: u32,
    pub clip: u32,
    pub content: u32,
    pub mask: u32,
    pub scroll_clip: [f64; 4],
    pub scroll_enabled: bool,
    pub options: VisualOptions,
    pub guidelines: [Arc<[f64]>; 2],
    pub source_bounds: VisualBounds,
    pub children: Vec<u32>,
}
#[derive(Clone, Copy, Debug, Default)]
pub(super) enum VisualBounds {
    #[default]
    Unspecified,
    Empty,
    Extent([f64; 4]),
}
#[derive(Clone, Copy, Debug, Default)]
pub(super) struct VisualOptions {
    pub flags: u32,
    pub edge_mode: u32,
    pub bitmap_scaling: u32,
    pub clear_type: u32,
    pub text_rendering: u32,
    pub text_hinting: u32,
}

impl Default for Visual {
    fn default() -> Self {
        Self {
            offset: [0.0; 2],
            opacity: 1.0,
            transform: 0,
            effect: 0,
            cache: 0,
            clip: 0,
            content: 0,
            mask: 0,
            scroll_clip: [0.0; 4],
            scroll_enabled: false,
            options: Default::default(),
            guidelines: Default::default(),
            source_bounds: Default::default(),
            children: Vec::new(),
        }
    }
}
impl Visual {
    pub fn references(&self, handle: u32) -> bool {
        [
            self.transform,
            self.effect,
            self.cache,
            self.clip,
            self.content,
            self.mask,
        ]
        .contains(&handle)
            || self.children.contains(&handle)
    }
}

/// Read-only snapshot of one initialized original MIL Visual.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct MilVisualSnapshot {
    /// Typed handle of the queried visual.
    pub handle: u32,
    /// Original visual X and Y offset in logical coordinates.
    pub offset: [f64; 2],
    /// The visual's own opacity before ancestor composition.
    pub opacity: f64,
    /// Original content handle, or zero for an empty visual.
    pub content: u32,
    /// Number of children in source traversal order.
    pub child_count: u32,
}

/// Original source visibility used by visual traversal and hit capture.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum MilVisualVisibility {
    /// Visit and render the visual when its other source properties admit paint.
    #[default]
    Visible = 0,
    /// Hide visual paint under the original source visibility policy.
    Hidden = 1,
    /// Omit the visual under the original collapsed policy.
    Collapsed = 2,
}

/// Ordered point-only interaction sideband. Empty sources own their original
/// visual even though their point coverage has zero extent.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct MilPointHitRectangle {
    /// Handle of the visual owning this source input override.
    pub handle: u32,
    /// Whether the source explicitly supplies an empty hit rectangle.
    pub is_empty: bool,
    /// Exact logical X, Y, width and height for the point-hit override.
    pub rectangle: [f64; 4],
}

/// Original window-backed target metadata captured in the MIL channel.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct MilWindowTargetState {
    /// Whether the resource describes a window surface.
    pub has_window_surface: bool,
    /// Original window surface width and height in pixels.
    pub dimensions: [u32; 2],
    /// Original per-axis physical DPI scale.
    pub dpi: [f64; 2],
    /// Original platform DPI-awareness context value.
    pub dpi_awareness_context: i32,
    /// Whether DPI is applied after parent processing.
    pub dpi_after_parent: bool,
    /// Original window rectangle as left, top, right and bottom.
    pub rectangle: [i32; 4],
    /// Original native window layer type.
    pub layer_type: u32,
    /// Original transparency mode flags.
    pub transparency_mode: u32,
    /// Constant target opacity supplied by the window policy.
    pub constant_alpha: f32,
    /// Original color key for the selected transparency policy.
    pub color_key: wire::Color,
    /// Source cookie associated with the rendering-disable request.
    pub disable_cookie: u32,
    /// Whether the source suppresses layered window behavior.
    pub suppress_layered: bool,
    /// Whether rendering to this window target is enabled.
    pub rendering_enabled: bool,
    /// Whether the source window is a child.
    pub child: bool,
    /// Whether the source window uses right-to-left layout.
    pub rtl: bool,
    /// Whether the source selected GDI blit presentation.
    pub gdi_blit: bool,
}
impl Default for MilWindowTargetState {
    fn default() -> Self {
        Self {
            has_window_surface: false,
            dimensions: [0; 2],
            dpi: [1.0; 2],
            dpi_awareness_context: 0,
            dpi_after_parent: false,
            rectangle: [0; 4],
            layer_type: 0,
            transparency_mode: 0,
            constant_alpha: 1.0,
            color_key: Default::default(),
            disable_cookie: 0,
            suppress_layered: false,
            rendering_enabled: true,
            child: false,
            rtl: false,
            gdi_blit: false,
        }
    }
}
#[derive(Clone, Copy, Debug, Default)]
pub(super) struct Target {
    pub root: u32,
    pub clear: wire::Color,
    pub flags: u32,
    pub window: MilWindowTargetState,
}
/// Frozen typed render target and its selected root visual.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct MilTargetSnapshot {
    /// Handle of the target selected for this snapshot.
    pub handle: u32,
    /// Root visual handle, or zero before a root is assigned.
    pub root: u32,
    /// Original target clear color.
    pub clear: wire::Color,
    /// Original target flags.
    pub flags: u32,
    /// Retained window metadata for the target.
    pub window: MilWindowTargetState,
}

impl ResourceGraph {
    pub(super) fn visual(&self, handle: u32) -> Result<&Arc<Visual>> {
        match self.resources.get(&handle).map(|r| &r.body) {
            Some(Body::Visual(visual)) => Ok(visual),
            _ => Err(MilStatus::InvalidHandle),
        }
    }
    pub(super) fn target(&self, handle: u32) -> Result<Target> {
        match self.resources.get(&handle).map(|r| &r.body) {
            Some(Body::Target(target)) => Ok(*target),
            _ => Err(MilStatus::InvalidHandle),
        }
    }
    fn edit_visual(
        &mut self,
        handle: u32,
        update: impl FnOnce(&mut Visual) -> Result<()>,
    ) -> Result<()> {
        let resource = self
            .resources
            .get_mut(&handle)
            .ok_or(MilStatus::InvalidHandle)?;
        let Body::Visual(visual) = &mut resource.body else {
            return Err(MilStatus::InvalidHandle);
        };
        update(Arc::make_mut(visual))?;
        resource.generation = resource.generation.saturating_add(1);
        Ok(())
    }

    fn visual_reaches(&self, start: u32, target: u32) -> Result<bool> {
        let mut pending = vec![start];
        while let Some(handle) = pending.pop() {
            if handle == target {
                return Ok(true);
            }
            let children = &self.visual(handle)?.children;
            pending
                .try_reserve(children.len())
                .map_err(|_| MilStatus::CapacityExceeded)?;
            pending.extend(children);
        }
        Ok(false)
    }

    pub(super) fn apply_visual(&mut self, source: MilCommandView<'_>) -> Result<()> {
        use MilCommand::*;
        let view = if source.kind == VisualSetGuidelineCollection {
            source
        } else {
            source.exact()?
        };
        let handle = view.word(4)?;
        if view.kind == VisualCreate {
            let resource = self
                .resources
                .get(&handle)
                .ok_or(MilStatus::InvalidHandle)?;
            if !is_visual(resource.kind) {
                return Err(MilStatus::ResourceTypeMismatch);
            }
            let value = match &resource.body {
                Body::Visual(old) => old.clone(),
                _ => Arc::new(Visual::default()),
            };
            return self.update(handle, Body::Visual(value));
        }
        self.visual(handle)?;
        match view.kind {
            VisualSetOffset => {
                let offset = view.doubles(8)?;
                if !finite(&offset) {
                    return Err(MilStatus::MalformedBatch);
                }
                self.edit_visual(handle, |visual| {
                    visual.offset = offset;
                    Ok(())
                })
            }
            VisualSetAlpha => {
                let opacity = view.double(8)?;
                if !(0.0..=1.0).contains(&opacity) {
                    return Err(MilStatus::MalformedBatch);
                }
                self.edit_visual(handle, |visual| {
                    visual.opacity = opacity;
                    Ok(())
                })
            }
            VisualSetTransform | VisualSetEffect | VisualSetCacheMode | VisualSetClip
            | VisualSetContent | VisualSetAlphaMask => {
                let dependency = view.word(8)?;
                self.require_optional(dependency, |kind| match view.kind {
                    VisualSetTransform => is_transform(kind),
                    VisualSetEffect => (36..=38).contains(&kind),
                    VisualSetCacheMode => kind == TYPE_BITMAP_CACHE,
                    VisualSetClip => is_geometry(kind),
                    VisualSetContent => kind == TYPE_RENDER_DATA,
                    VisualSetAlphaMask => is_brush(kind),
                    _ => unreachable!("visual dependency command"),
                })?;
                self.edit_visual(handle, |visual| {
                    let field = match view.kind {
                        VisualSetTransform => &mut visual.transform,
                        VisualSetEffect => &mut visual.effect,
                        VisualSetCacheMode => &mut visual.cache,
                        VisualSetClip => &mut visual.clip,
                        VisualSetContent => &mut visual.content,
                        VisualSetAlphaMask => &mut visual.mask,
                        _ => unreachable!("visual dependency command"),
                    };
                    *field = dependency;
                    Ok(())
                })
            }
            VisualSetRenderOptions => {
                let flags = view.word(8)?;
                let edge_mode = view.word(12)?;
                let compositing = view.word(16)?;
                let bitmap_scaling = view.word(20)?;
                let clear_type = view.word(24)?;
                let text_rendering = view.word(28)?;
                let text_hinting = view.word(32)?;
                if flags & !0x3f != 0
                    || edge_mode > 1
                    || bitmap_scaling > 3
                    || clear_type > 1
                    || text_rendering > 3
                    || text_hinting > 2
                {
                    return Err(MilStatus::MalformedBatch);
                }
                if flags & 4 != 0 {
                    return Err(MilStatus::UnsupportedCommand);
                }
                if compositing != 0
                    || (flags & 16 == 0 && text_rendering != 0)
                    || (flags & 32 == 0 && text_hinting != 0)
                {
                    return Err(MilStatus::MalformedBatch);
                }
                let options = VisualOptions {
                    flags,
                    edge_mode,
                    bitmap_scaling,
                    clear_type,
                    text_rendering,
                    text_hinting,
                };
                self.edit_visual(handle, |visual| {
                    visual.options = options;
                    Ok(())
                })
            }
            VisualSetGuidelineCollection => {
                let counts = [view.word(8)?, view.word(12)?];
                if counts.iter().any(|&count| count > u16::MAX as u32)
                    || view.packet.len()
                        != view.kind.fixed_header_size() + (counts[0] + counts[1]) as usize * 4
                {
                    return Err(MilStatus::MalformedBatch);
                }
                let mut offset = view.kind.fixed_header_size();
                let mut axes: [Arc<[f64]>; 2] = Default::default();
                for (axis, count) in axes.iter_mut().zip(counts) {
                    let mut values = Vec::new();
                    values
                        .try_reserve_exact(count as usize)
                        .map_err(|_| MilStatus::CapacityExceeded)?;
                    for _ in 0..count {
                        let value = view.float(offset)?;
                        if value.is_nan() {
                            return Err(MilStatus::MalformedBatch);
                        }
                        values.push(f64::from(value));
                        offset += 4;
                    }
                    values.sort_by(|a, b| a.partial_cmp(b).expect("guideline NaNs are rejected"));
                    *axis = values.into();
                }
                self.edit_visual(handle, |visual| {
                    visual.guidelines = axes;
                    Ok(())
                })
            }
            VisualSetScrollableAreaClip => {
                let clip = view.doubles(8)?;
                let enabled = view.word(40)?;
                if enabled > 1 || enabled != 0 && (!finite(&clip) || clip[2] < 0.0 || clip[3] < 0.0)
                {
                    return Err(MilStatus::MalformedBatch);
                }
                self.edit_visual(handle, |visual| {
                    visual.scroll_clip = clip;
                    visual.scroll_enabled = enabled != 0;
                    Ok(())
                })
            }
            VisualRemoveAllChildren => self.edit_visual(handle, |visual| {
                visual.children.clear();
                Ok(())
            }),
            VisualRemoveChild => {
                let child = view.word(8)?;
                self.visual(child)?;
                self.edit_visual(handle, |visual| {
                    let index = visual
                        .children
                        .iter()
                        .position(|&value| value == child)
                        .ok_or(MilStatus::InvalidGraph)?;
                    visual.children.remove(index);
                    Ok(())
                })
            }
            VisualInsertChildAt => {
                let child = view.word(8)?;
                let position = view.word(12)? as usize;
                self.visual(child)?;
                if handle == child {
                    return Err(MilStatus::InvalidHandle);
                }
                let destination = self.visual(handle)?;
                if position > destination.children.len()
                    || destination.children.contains(&child)
                    || self.visual_reaches(child, handle)?
                    || self.resources.iter().any(|(&owner, resource)| owner != handle
                        && matches!(&resource.body, Body::Visual(visual) if visual.children.contains(&child))) {
                    return Err(MilStatus::InvalidGraph);
                }
                self.edit_visual(handle, |visual| {
                    visual
                        .children
                        .try_reserve(1)
                        .map_err(|_| MilStatus::CapacityExceeded)?;
                    visual.children.insert(position, child);
                    Ok(())
                })
            }
            _ => Err(MilStatus::UnsupportedCommand),
        }
    }

    pub(super) fn apply_target(&mut self, view: MilCommandView<'_>) -> Result<bool> {
        use MilCommand::*;
        let view = view.exact()?;
        let handle = view.word(4)?;
        let target = match view.kind {
            GenericTargetCreate => {
                let resource = self
                    .resources
                    .get(&handle)
                    .ok_or(MilStatus::InvalidHandle)?;
                if !is_target(resource.kind) {
                    return Err(MilStatus::ResourceTypeMismatch);
                }
                match &resource.body {
                    Body::Target(existing) => *existing,
                    _ => Target::default(),
                }
            }
            HwndTargetCreate => {
                self.require(handle, TYPE_HWND_RENDER_TARGET)?;
                if [view.long(8)?, view.long(16)?, view.long(24)?]
                    .into_iter()
                    .any(|v| v != 0)
                    || [view.word(60)?, view.word(64)?, view.word(68)?]
                        .into_iter()
                        .any(|v| v != 0)
                {
                    return Err(MilStatus::InvalidArgument);
                }
                let clear = view.floats(40)?;
                let dpi: [f64; 2] = view.doubles(76)?;
                if !clear.into_iter().all(f32::is_finite)
                    || !finite(&dpi)
                    || dpi.into_iter().any(|v| v <= 0.0)
                {
                    return Err(MilStatus::MalformedBatch);
                }
                Target {
                    clear: color(clear),
                    flags: view.word(56)?,
                    window: MilWindowTargetState {
                        has_window_surface: true,
                        dimensions: [view.word(32)?, view.word(36)?],
                        dpi,
                        dpi_awareness_context: view.signed(72)?,
                        ..Default::default()
                    },
                    ..Default::default()
                }
            }
            _ => {
                let mut target = self.target(handle)?;
                match view.kind {
                    TargetInvalidate => return Ok(true),
                    TargetSetRoot => {
                        let root = view.word(8)?;
                        if root != 0 {
                            self.visual(root)?;
                        }
                        target.root = root;
                    }
                    TargetSetFlags => target.flags = view.word(8)?,
                    TargetSetClearColor => {
                        let clear = view.floats(8)?;
                        if !clear.into_iter().all(f32::is_finite) {
                            return Err(MilStatus::MalformedBatch);
                        }
                        target.clear = color(clear);
                    }
                    HwndTargetSuppressLayered => {
                        self.require(handle, TYPE_HWND_RENDER_TARGET)?;
                        target.window.suppress_layered = boolean(view.word(8)?)?;
                    }
                    HwndTargetDpiChanged => {
                        self.require(handle, TYPE_HWND_RENDER_TARGET)?;
                        let dpi: [f64; 2] = view.doubles(8)?;
                        let after_parent = boolean(view.word(24)?)?;
                        if !finite(&dpi) || dpi.into_iter().any(|v| v <= 0.0) {
                            return Err(MilStatus::MalformedBatch);
                        }
                        target.window.dpi = dpi;
                        target.window.dpi_after_parent = after_parent;
                    }
                    TargetUpdateWindowSettings => {
                        self.require(handle, TYPE_HWND_RENDER_TARGET)?;
                        if !update_window(&mut target.window, view)? {
                            return Ok(false);
                        }
                    }
                    _ => return Err(MilStatus::UnsupportedCommand),
                }
                target
            }
        };
        self.update(handle, Body::Target(target))?;
        Ok(true)
    }
}

fn update_window(target: &mut MilWindowTargetState, view: MilCommandView<'_>) -> Result<bool> {
    let rectangle = [
        view.signed(8)?,
        view.signed(12)?,
        view.signed(16)?,
        view.signed(20)?,
    ];
    let layer = view.word(24)?;
    let mut transparency = view.word(28)?;
    let alpha = view.float(32)?;
    let child = boolean(view.word(36)?)?;
    let rtl = boolean(view.word(40)?)?;
    let enabled = boolean(view.word(44)?)?;
    let key = view.floats(48)?;
    let cookie = view.word(64)?;
    let gdi = boolean(view.word(68)?)?;
    if layer > 2
        || transparency & !7 != 0
        || !alpha.is_finite()
        || !key.into_iter().all(f32::is_finite)
    {
        return Err(MilStatus::MalformedBatch);
    }
    if child {
        target.rendering_enabled = true;
    } else if enabled {
        if target.disable_cookie != cookie {
            return Ok(false);
        }
        target.rendering_enabled = true;
    } else {
        target.disable_cookie = cookie;
        target.rendering_enabled = false;
    }
    if !child || layer == 2 {
        if layer == 0 {
            transparency = 0;
        }
        if layer == 1 {
            transparency &= !2;
        }
        target.layer_type = layer;
        target.transparency_mode = transparency;
        target.constant_alpha = alpha;
        target.color_key = color(key);
        target.rectangle = rectangle;
    }
    target.child = child;
    target.rtl = rtl;
    target.gdi_blit = gdi;
    Ok(true)
}

fn boolean(value: u32) -> Result<bool> {
    match value {
        0 => Ok(false),
        1 => Ok(true),
        _ => Err(MilStatus::MalformedBatch),
    }
}

impl MilChannel {
    /// Snapshot one visual's local state and original child count.
    pub fn visual_snapshot(&self, handle: u32) -> Result<MilVisualSnapshot> {
        let visual = self.graph.visual(handle)?;
        Ok(MilVisualSnapshot {
            handle,
            offset: visual.offset,
            opacity: visual.opacity,
            content: visual.content,
            child_count: visual.children.len() as u32,
        })
    }

    /// Snapshot the selected target's root, clear color and window state.
    pub fn target_snapshot(&self, handle: u32) -> Result<MilTargetSnapshot> {
        let target = self.graph.target(handle)?;
        Ok(MilTargetSnapshot {
            handle,
            root: target.root,
            clear: target.clear,
            flags: target.flags,
            window: target.window,
        })
    }

    /// Set a positive logical viewport for this visual's cache source.
    pub fn set_visual_cache_bounds(&mut self, handle: u32, rect: [f64; 4]) -> Result<()> {
        self.graph.visual(handle)?;
        if !finite_f32(&rect) || rect[2] <= 0.0 || rect[3] <= 0.0 {
            return Err(MilStatus::InvalidArgument);
        }
        self.graph.edit_visual(handle, |visual| {
            visual.source_bounds = VisualBounds::Extent(rect);
            Ok(())
        })?;
        self.build_cache = None;
        Ok(())
    }

    /// Mark the visual's cache source as proven empty.
    pub fn set_visual_source_empty_bounds(&mut self, handle: u32) -> Result<()> {
        self.graph.require(handle, TYPE_VISUAL)?;
        self.graph.edit_visual(handle, |visual| {
            visual.source_bounds = VisualBounds::Empty;
            Ok(())
        })?;
        self.build_cache = None;
        Ok(())
    }

    /// Replace explicit visual visibility metadata in strictly increasing handle order.
    pub fn set_visual_visibilities(
        &mut self,
        entries: &[(u32, MilVisualVisibility)],
    ) -> Result<()> {
        if entries.len() > self.graph.resources.len() {
            return Err(MilStatus::InvalidArgument);
        }
        let mut replacement = HashMap::new();
        replacement
            .try_reserve(entries.len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        let mut prior = 0;
        for &(handle, visibility) in entries {
            if handle <= prior {
                return Err(MilStatus::InvalidArgument);
            }
            self.graph.visual(handle)?;
            replacement.insert(handle, visibility);
            prior = handle;
        }
        self.graph.visibilities = replacement;
        self.build_cache = None;
        Ok(())
    }

    /// Replace point-hit overrides from a strictly increasing visual handle inventory.
    pub fn set_point_hit_rectangles(&mut self, entries: &[MilPointHitRectangle]) -> Result<()> {
        if entries.len() > self.graph.resources.len() {
            return Err(MilStatus::InvalidArgument);
        }
        let mut replacement = HashMap::new();
        replacement
            .try_reserve(entries.len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        let mut prior = 0;
        for &entry in entries {
            let [x, y, width, height] = entry.rectangle;
            if entry.handle <= prior
                || (entry.is_empty && entry.rectangle != [0.0; 4])
                || !finite_f32(&[x, y, width, height, x + width, y + height])
                || !(x as f32 + width as f32).is_finite()
                || !(y as f32 + height as f32).is_finite()
                || width < 0.0
                || height < 0.0
            {
                return Err(MilStatus::InvalidArgument);
            }
            self.graph.visual(entry.handle)?;
            replacement.insert(entry.handle, entry);
            prior = entry.handle;
        }
        self.graph.point_rectangles = replacement;
        self.build_cache = None;
        Ok(())
    }
}
