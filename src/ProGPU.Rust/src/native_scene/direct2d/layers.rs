use super::*;
use crate::native_scene::{NativeSceneCompositeMask, NativeSceneSaveOptions};
use bitmap::BitmapPaint;

/// Source initialization policy for a retained layer.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Direct2dLayerOptions {
    /// Use the ordinary transparent layer initialization.
    #[default]
    Default,
    /// Request original ClearType initialization, which returns `NotImplemented` on the
    /// portable target.
    InitializeForClearType,
    /// Original Options1 bits: initialize-from-background and ignore-alpha.
    Version1(u32),
}

/// Bounds, masks, and composite policy captured by a layer push.
#[derive(Clone, Copy, Debug)]
pub struct Direct2dLayerParameters<'a> {
    /// Source content bounds in the current drawing frame.
    pub bounds: Direct2dRect,
    /// Optional retained geometry used as the layer mask.
    pub geometric_mask: Option<&'a Direct2dGeometry>,
    /// Coverage policy for the geometric mask.
    pub mask_antialias: Direct2dAntialiasMode,
    /// Additional transform applied to the geometric mask.
    pub mask_transform: Affine,
    /// Opacity applied to the layer at composition.
    pub opacity: f32,
    /// Optional brush that contributes alpha to the layer.
    pub opacity_brush: Option<&'a Direct2dBrush>,
    /// Source initialization policy for this push.
    pub options: Direct2dLayerOptions,
}

impl Default for Direct2dLayerParameters<'_> {
    fn default() -> Self {
        Self {
            bounds: Direct2dRect::FULL_TARGET,
            geometric_mask: None,
            mask_antialias: Direct2dAntialiasMode::PerPrimitive,
            mask_transform: Affine::IDENTITY,
            opacity: 1.0,
            opacity_brush: None,
            options: Direct2dLayerOptions::Default,
        }
    }
}

#[derive(Debug)]
struct LayerState {
    size: [f32; 2],
    active: bool,
}

/// Reusable layer owner with one active use at a time.
#[derive(Clone, Debug)]
pub struct Direct2dLayer {
    factory: Direct2dFactory,
    state: Arc<Mutex<LayerState>>,
}

#[derive(Debug)]
pub(super) struct LayerLease(Arc<Mutex<LayerState>>);

impl Drop for LayerLease {
    fn drop(&mut self) {
        self.0
            .lock()
            .unwrap_or_else(|error| error.into_inner())
            .active = false;
    }
}

impl Direct2dLayer {
    /// Return the current logical size reserved by this layer.
    pub fn size(&self) -> Direct2dResult<[f32; 2]> {
        Ok(locked(&self.state)?.size)
    }

    fn acquire(&self, size: [f32; 2]) -> Direct2dResult<LayerLease> {
        if size
            .into_iter()
            .any(|value| !value.is_finite() || value < 0.0)
        {
            return Err(D::InvalidArgument);
        }
        let mut state = locked(&self.state)?;
        if state.active {
            return Err(D::WrongState);
        }
        state.size = std::array::from_fn(|axis| state.size[axis].max(size[axis]));
        state.active = true;
        Ok(LayerLease(self.state.clone()))
    }
}

#[derive(Debug)]
pub(super) enum Scope {
    Clip {
        antialiased: bool,
        bounds: wire::ImageRect,
        binary: Option<wire::ImageRect>,
    },
    Layer {
        bounds: wire::ImageRect,
        initialization: u32,
        source_coverage: bool,
        _owner: Option<LayerLease>,
    },
}

impl Direct2dRenderTarget {
    /// Create a reusable layer with an optional initial logical size.
    pub fn create_layer(&self, size: Option<[f32; 2]>) -> Direct2dResult<Direct2dLayer> {
        let size = size.unwrap_or_default();
        if size
            .into_iter()
            .any(|value| !value.is_finite() || value < 0.0)
        {
            return Err(D::InvalidArgument);
        }
        Ok(Direct2dLayer {
            factory: self.factory.clone(),
            state: Arc::new(Mutex::new(LayerState {
                size,
                active: false,
            })),
        })
    }

    /// Push a target-space clip derived from the transformed source rectangle.
    pub fn push_axis_aligned_clip(
        &self,
        rectangle: Direct2dRect,
        antialias: Direct2dAntialiasMode,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| recorder.push_clip(rectangle, antialias))
    }

    /// Close the most recent axis-aligned clip scope.
    pub fn pop_axis_aligned_clip(&self) -> Direct2dResult<()> {
        self.draw(|recorder| {
            let Some(Scope::Clip { antialiased, .. }) = recorder.scopes.last() else {
                return Err(D::WrongState);
            };
            if *antialiased {
                recorder.builder.pop_layer()
            } else {
                recorder.builder.restore()
            }
            .map_err(builder_error)?;
            recorder.scopes.pop();
            Ok(())
        })
    }

    /// Push a layer with the supplied masks and composite policy.
    pub fn push_layer(
        &self,
        parameters: Direct2dLayerParameters<'_>,
        layer: Option<&Direct2dLayer>,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| recorder.push_source_layer(parameters, layer, &self.factory, None))
    }

    /// Push a layer whose opacity additionally comes from a sampled bitmap brush.
    pub fn push_layer_with_bitmap_opacity(
        &self,
        parameters: Direct2dLayerParameters<'_>,
        layer: Option<&Direct2dLayer>,
        brush: &Direct2dBitmapBrush,
    ) -> Direct2dResult<()> {
        self.draw_from_source(
            || {
                if parameters.opacity_brush.is_some() {
                    return Err(D::InvalidArgument);
                }
                brush.capture(self)
            },
            |recorder, paint| {
                recorder.push_source_layer(parameters, layer, &self.factory, Some(&paint))
            },
        )
    }

    /// Close the most recent layer and record its composition into the parent.
    pub fn pop_layer(&self) -> Direct2dResult<()> {
        self.draw(|recorder| {
            if !matches!(recorder.scopes.last(), Some(Scope::Layer { .. })) {
                return Err(D::WrongState);
            }
            recorder.builder.pop_layer().map_err(builder_error)?;
            recorder.scopes.pop();
            Ok(())
        })
    }

    /// Record a target-storage clear in the current clip and layer scope.
    pub fn clear(&self, color: Option<wire::Color>) -> Direct2dResult<()> {
        self.draw(|recorder| recorder.clear(color.unwrap_or_default()))
    }
}

impl Recorder {
    fn last_clip(&self) -> Option<(wire::ImageRect, Option<wire::ImageRect>)> {
        self.scopes.iter().rev().find_map(|scope| match scope {
            Scope::Clip { bounds, binary, .. } => Some((*bounds, *binary)),
            Scope::Layer { .. } => None,
        })
    }

    pub(super) fn reserve_scope(&mut self) -> Direct2dResult<()> {
        if self.scopes.len() >= super::super::MAX_STACK_DEPTH as usize {
            return Err(D::OutOfMemory);
        }
        self.scopes.try_reserve(1).map_err(|_| D::OutOfMemory)
    }

    fn push_clip(
        &mut self,
        rectangle: Direct2dRect,
        antialias: Direct2dAntialiasMode,
    ) -> Direct2dResult<()> {
        if !rectangle.valid() {
            return Err(D::InvalidArgument);
        }
        self.reserve_scope()?;
        let original = rectangle.transformed(self.state.description.transform)?;
        let ancestor = self.last_clip();
        let bounds = ancestor.map_or(original, |(bounds, _)| intersect(bounds, original));
        let inherited_binary = ancestor.and_then(|(_, binary)| binary);
        let antialiased = antialias == Direct2dAntialiasMode::PerPrimitive;
        let binary = if antialiased {
            let mask = self
                .builder
                .add_axis_aligned_clip_mask(original)
                .map_err(builder_error)?;
            self.builder
                .push_layer(layer_record(Some(original), 1.0, BLEND_SRC_OVER, mask, 0))
                .map_err(builder_error)?;
            inherited_binary
        } else {
            let binary = inherited_binary.map_or(original, |bounds| intersect(bounds, original));
            let mut state = NativeSceneBuilder::identity_state();
            state.flags = SCENE_STATE_CLIP_RECT | SCENE_STATE_CLIP_PIXEL_CENTERS;
            state.clip_rect = binary;
            let index = self.builder.add_state(state).map_err(builder_error)?;
            self.builder
                .save(index, NativeSceneSaveOptions::default())
                .map_err(builder_error)?;
            Some(binary)
        };
        self.scopes.push(Scope::Clip {
            antialiased,
            bounds,
            binary,
        });
        Ok(())
    }

    pub(super) fn push_source_layer(
        &mut self,
        parameters: Direct2dLayerParameters<'_>,
        layer: Option<&Direct2dLayer>,
        factory: &Direct2dFactory,
        bitmap: Option<&BitmapPaint>,
    ) -> Direct2dResult<()> {
        if !parameters.bounds.valid()
            || !finite_transform(parameters.mask_transform)
            || !valid_opacity(parameters.opacity)
        {
            return Err(D::InvalidArgument);
        }
        let initialization = match parameters.options {
            Direct2dLayerOptions::Default => 0,
            Direct2dLayerOptions::InitializeForClearType => return Err(D::NotImplemented),
            Direct2dLayerOptions::Version1(value) if value & !3 != 0 => {
                return Err(D::InvalidArgument);
            }
            Direct2dLayerOptions::Version1(value) => {
                let background = if value & 1 != 0 {
                    SCENE_LAYER_INITIALIZE_FROM_BACKGROUND
                } else {
                    0
                };
                let opaque = if value & 2 != 0 {
                    SCENE_LAYER_IGNORE_ALPHA
                } else {
                    0
                };
                background | opaque
            }
        };
        let draw_transform = self.state.description.transform;
        let full = parameters.bounds == Direct2dRect::FULL_TARGET;
        let mut bounds = if full {
            None
        } else {
            Some(parameters.bounds.transformed(draw_transform)?)
        };
        let mut opacity_bounds = parameters.bounds;
        if parameters.opacity_brush.is_some() || bitmap.is_some() {
            if full {
                let size = std::array::from_fn(|axis| {
                    f64::from(self.pixel_size[axis]) * 96.0 / f64::from(self.dpi[axis])
                });
                opacity_bounds = inverse_bounds(draw_transform, [0.0, 0.0], size)?;
            } else if draw_transform.0[1] != 0.0 || draw_transform.0[2] != 0.0 {
                let bounds = bounds.ok_or(D::Failure)?;
                opacity_bounds = if empty(bounds) {
                    Direct2dRect::default()
                } else {
                    inverse_bounds(
                        draw_transform,
                        [bounds.x.into(), bounds.y.into()],
                        [bounds.width.into(), bounds.height.into()],
                    )?
                };
            }
        }
        self.reserve_scope()?;
        if layer.is_some_and(|layer| !layer.factory.same(factory)) {
            return Err(D::WrongFactory);
        }
        let mask = if let Some(geometry) = parameters.geometric_mask {
            if !geometry.factory().same(factory) {
                return Err(D::WrongFactory);
            }
            let transform = compose_transform(parameters.mask_transform, draw_transform);
            match drawing::capture_geometry(geometry.geometry(), transform)? {
                Some(geometry) => {
                    let path = geometry.clip_path(transform, parameters.mask_antialias);
                    bounds =
                        Some(bounds.map_or(geometry.target, |old| intersect(old, geometry.target)));
                    if let Some(bitmap) = bitmap {
                        if let Some(mask) = bitmap.add_opacity_mask(
                            &mut self.builder,
                            opacity_bounds,
                            draw_transform,
                            &[path],
                            &geometry.segments,
                        )? {
                            mask
                        } else {
                            bounds = Some(Default::default());
                            NO_INDEX
                        }
                    } else if let Some(brush) = parameters.opacity_brush {
                        let native = brush.opacity_mask(factory, opacity_bounds, draw_transform)?;
                        if let Some(native) = native {
                            self.builder
                                .add_composite_mask(NativeSceneCompositeMask {
                                    brush_masks: std::slice::from_ref(&native.mask),
                                    geometry_masks: &[],
                                    geometry_primitives: &[],
                                    picture_masks: &[],
                                    picture_streams: &[],
                                    paths: std::slice::from_ref(&path),
                                    segments: &geometry.segments,
                                    boolean_nodes: &[],
                                    gradient_stops: &native.paint.stops,
                                    opacity: 1.0,
                                })
                                .map_err(builder_error)?
                        } else {
                            bounds = Some(Default::default());
                            NO_INDEX
                        }
                    } else {
                        self.builder
                            .add_vector_clip_mask(&[path], &geometry.segments, &[], 1.0, false)
                            .map_err(builder_error)?
                    }
                }
                None => {
                    bounds = Some(Default::default());
                    NO_INDEX
                }
            }
        } else if let Some(bitmap) = bitmap {
            if let Some(mask) = bitmap.add_opacity_mask(
                &mut self.builder,
                opacity_bounds,
                draw_transform,
                &[],
                &[],
            )? {
                mask
            } else {
                bounds = Some(Default::default());
                NO_INDEX
            }
        } else if let Some(brush) = parameters.opacity_brush {
            if let Some(native) = brush.opacity_mask(factory, opacity_bounds, draw_transform)? {
                self.builder
                    .add_brush_mask(native.mask, &native.paint.stops)
                    .map_err(builder_error)?
            } else {
                bounds = Some(Default::default());
                NO_INDEX
            }
        } else {
            NO_INDEX
        };
        let target_bounds = match bounds {
            Some(bounds) => bounds,
            None => Direct2dRect::from_size(self.logical_size()).bounds()?,
        };
        let owner = layer
            .map(|layer| layer.acquire([target_bounds.width, target_bounds.height]))
            .transpose()?;
        self.builder
            .push_layer(layer_record(
                bounds,
                parameters.opacity,
                BLEND_SRC_OVER,
                mask,
                initialization | SCENE_LAYER_LINEAR_BYTE_OPACITY,
            ))
            .map_err(builder_error)?;
        self.scopes.push(Scope::Layer {
            bounds: target_bounds,
            initialization,
            source_coverage: mask == NO_INDEX && initialization == 0,
            _owner: owner,
        });
        Ok(())
    }

    fn clear(&mut self, mut color: wire::Color) -> Direct2dResult<()> {
        if !finite_color(color) {
            return Err(D::InvalidArgument);
        }
        let mut opaque = self.pixel_format.alpha == Direct2dAlphaMode::Ignore;
        if self.scopes.is_empty() {
            self.builder
                .reset(self.builder.scene_id(), self.builder.generation())
                .map_err(builder_error)?;
            self.bitmap_resources.clear();
            self.draw_count = 0;
            self.history_dpi_valid = true;
            if opaque {
                color.a = 1.0;
            }
            self.clear = Some(color);
            return Ok(());
        }
        let clip = self.last_clip().map(|(bounds, _)| bounds);
        let mut antialiased_count = 0u32;
        let mut owner = None;
        for scope in self.scopes.iter().rev() {
            match scope {
                Scope::Layer {
                    bounds,
                    initialization,
                    ..
                } => {
                    owner = Some(*bounds);
                    opaque = initialization & SCENE_LAYER_IGNORE_ALPHA != 0;
                    break;
                }
                Scope::Clip { antialiased, .. } => antialiased_count += u32::from(*antialiased),
            }
        }
        let bounds = match (owner, clip) {
            (Some(owner), Some(clip)) => intersect(owner, clip),
            (Some(owner), None) => owner,
            (None, clip) => clip.unwrap_or_default(),
        };
        if empty(bounds) {
            return Ok(());
        }
        let count = self.next_draw_count()?;
        if opaque {
            color.a = 1.0;
        }
        if self.scopes.iter().any(|scope| {
            matches!(
                scope,
                Scope::Clip {
                    antialiased: true,
                    ..
                }
            )
        }) {
            self.builder
                .prepare_antialiased_clear_layers(antialiased_count, owner.is_some())
                .map_err(builder_error)?;
            self.builder.clear_target(color).map_err(builder_error)?;
        } else {
            if owner.is_some() {
                self.builder
                    .isolate_current_layer()
                    .map_err(builder_error)?;
            }
            let brush = self
                .builder
                .add_solid_brush(color, 1.0)
                .map_err(builder_error)?;
            self.builder
                .push_layer(layer_record(
                    Some(bounds),
                    1.0,
                    BLEND_SRC,
                    NO_INDEX,
                    SCENE_LAYER_ALIASED_COMPOSITE_BOUNDS,
                ))
                .map_err(builder_error)?;
            let primitive = wire::AnalyticPrimitive {
                kind: PRIMITIVE_RECTANGLE,
                flags: PRIMITIVE_FLAG_EDGE_ALIASED,
                x: bounds.x,
                y: bounds.y,
                width: bounds.width,
                height: bounds.height,
                color: drawing::WHITE,
                transform: NativeSceneBuilder::identity_transform(),
                ..Default::default()
            };
            self.builder
                .draw_analytic(&[primitive], &[brush], bounds, NO_INDEX)
                .map_err(builder_error)?;
            self.builder.pop_layer().map_err(builder_error)?;
        }
        self.draw_count = count;
        Ok(())
    }
}

pub(super) fn layer_record(
    bounds: Option<wire::ImageRect>,
    opacity: f32,
    blend_mode: u32,
    mask: u32,
    flags: u32,
) -> wire::Layer {
    wire::Layer {
        struct_size: wire::Layer::WIRE_SIZE as u32,
        flags: flags
            | if bounds.is_some() {
                SCENE_LAYER_BOUNDS
            } else {
                0
            },
        bounds: bounds.unwrap_or_default(),
        opacity,
        blend_mode,
        mask_resource_index: mask,
        effect_resource_index: NO_INDEX,
        ..Default::default()
    }
}

pub(super) fn empty(rect: wire::ImageRect) -> bool {
    rect.width == 0.0 || rect.height == 0.0
}

pub(super) fn intersect(a: wire::ImageRect, b: wire::ImageRect) -> wire::ImageRect {
    let x = a.x.max(b.x);
    let y = a.y.max(b.y);
    wire::ImageRect {
        x,
        y,
        width: ((a.x + a.width).min(b.x + b.width) - x).max(0.0),
        height: ((a.y + a.height).min(b.y + b.height) - y).max(0.0),
    }
}

pub(super) fn inverse_transform(transform: Affine) -> Option<Affine> {
    let [a, b, c, d, x, y] = transform.0.map(f64::from);
    let determinant = a * d - b * c;
    if determinant == 0.0 || !determinant.is_finite() {
        return None;
    }
    let inverse = determinant.recip();
    let values = [
        d * inverse,
        -b * inverse,
        -c * inverse,
        a * inverse,
        (c * y - x * d) * inverse,
        (x * b - a * y) * inverse,
    ];
    values
        .into_iter()
        .all(fits_float)
        .then(|| Affine(values.map(|value| value as f32)))
}

pub(super) fn compose_transform(first: Affine, second: Affine) -> Affine {
    let [a, b, c, d, x, y] = first.0;
    let [e, f, g, h, u, v] = second.0;
    Affine([
        a * e + b * g,
        a * f + b * h,
        c * e + d * g,
        c * f + d * h,
        x * e + y * g + u,
        x * f + y * h + v,
    ])
}

fn inverse_bounds(
    transform: Affine,
    [x, y]: [f64; 2],
    [width, height]: [f64; 2],
) -> Direct2dResult<Direct2dRect> {
    if ![x, y, width, height].into_iter().all(f64::is_finite) || width <= 0.0 || height <= 0.0 {
        return Err(D::NotImplemented);
    }
    let [a, b, c, d, u, v] = inverse_transform(transform)
        .ok_or(D::NotImplemented)?
        .0
        .map(f64::from);
    let [ox, oy] = if x == 0.0 && y == 0.0 {
        [u, v]
    } else {
        [x * a + y * c + u, x * b + y * d + v]
    };
    let [ux, uy, vx, vy] = [width * a, width * b, height * c, height * d];
    let corners = [
        [ox, oy],
        [ux + ox, uy + oy],
        [vx + ox, vy + oy],
        [ux + vx + ox, uy + vy + oy],
    ];
    let mut bounds = [
        f64::INFINITY,
        f64::INFINITY,
        f64::NEG_INFINITY,
        f64::NEG_INFINITY,
    ];
    for [px, py] in corners {
        if !px.is_finite() || !py.is_finite() {
            return Err(D::NotImplemented);
        }
        bounds = [
            bounds[0].min(px),
            bounds[1].min(py),
            bounds[2].max(px),
            bounds[3].max(py),
        ];
    }
    let [left, top, right, bottom] = bounds;
    if !bounds
        .into_iter()
        .chain([right - left, bottom - top])
        .all(fits_float)
    {
        return Err(D::NotImplemented);
    }
    let (left, top, right, bottom) = (
        outward(left, false),
        outward(top, false),
        outward(right, true),
        outward(bottom, true),
    );
    let width = outward(f64::from(right) - f64::from(left), true);
    let height = outward(f64::from(bottom) - f64::from(top), true);
    let result = Direct2dRect::new(left, top, left + width, top + height);
    result.bounds().map_err(|_| D::NotImplemented)?;
    Ok(result)
}

fn fits_float(value: f64) -> bool {
    value.is_finite() && value.abs() <= f64::from(f32::MAX)
}

fn outward(value: f64, upper: bool) -> f32 {
    let rounded = value as f32;
    if upper && f64::from(rounded) < value {
        rounded.next_up()
    } else if !upper && f64::from(rounded) > value {
        rounded.next_down()
    } else {
        rounded
    }
}
