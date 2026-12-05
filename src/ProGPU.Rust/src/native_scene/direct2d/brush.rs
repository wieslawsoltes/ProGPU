use super::*;

/// Opacity and coordinate transform shared by the material brush types.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Direct2dBrushProperties {
    /// Opacity applied when this brush is captured for a draw.
    pub opacity: f32,
    /// Maps brush coordinates to the source drawing frame.
    pub transform: Affine,
}

impl Default for Direct2dBrushProperties {
    fn default() -> Self {
        Self {
            opacity: 1.0,
            transform: Affine::IDENTITY,
        }
    }
}

impl Direct2dBrushProperties {
    fn valid(self) -> bool {
        valid_opacity(self.opacity) && finite_transform(self.transform)
    }
}

/// Policy for samples outside a gradient or bitmap brush domain.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dExtendMode {
    /// Extend the nearest boundary color.
    #[default]
    Clamp = 0,
    /// Repeat the brush domain on each axis.
    Wrap = 1,
    /// Repeat with the direction reversed on alternating tiles.
    Mirror = 2,
}

/// Color interpolation space for a gradient stop collection.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dGamma {
    /// Interpolate in the gamma 2.2 color space.
    #[default]
    Gamma2_2 = 0,
    /// Interpolate in linear light.
    Gamma1_0 = 1,
}

/// One source entry in a gradient stop collection.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Direct2dGradientStop {
    /// Position on the gradient parameter axis.
    pub position: f32,
    /// Straight color at this position.
    pub color: wire::Color,
}

/// Immutable gradient stop collection with its original ordering and sampling policy.
#[derive(Clone, Debug)]
pub struct Direct2dGradientStops {
    factory: Direct2dFactory,
    original: Arc<[Direct2dGradientStop]>,
    sorted: Arc<[wire::GradientStop]>,
    gamma: Direct2dGamma,
    extend: Direct2dExtendMode,
}

impl Direct2dGradientStops {
    /// Borrow the original stops in provider order.
    pub fn stops(&self) -> &[Direct2dGradientStop] {
        &self.original
    }

    /// Return the gradient color interpolation space.
    pub fn gamma(&self) -> Direct2dGamma {
        self.gamma
    }

    /// Return the sampling policy beyond the gradient domain.
    pub fn extend_mode(&self) -> Direct2dExtendMode {
        self.extend
    }
}

#[derive(Clone, Debug)]
enum Paint {
    Solid(wire::Color),
    Linear {
        start: wire::Point,
        end: wire::Point,
        stops: Direct2dGradientStops,
    },
    Radial {
        center: wire::Point,
        origin_offset: wire::Point,
        radii: [f32; 2],
        stops: Direct2dGradientStops,
    },
}

#[derive(Clone, Debug)]
struct BrushState {
    properties: Direct2dBrushProperties,
    paint: Paint,
}

/// Mutable brush owner. Recording takes one coherent immutable snapshot.
#[derive(Clone, Debug)]
pub struct Direct2dBrush {
    factory: Direct2dFactory,
    state: Arc<Mutex<BrushState>>,
}

impl Direct2dRenderTarget {
    /// Create a solid-color brush in this target's resource domain.
    pub fn create_solid_color_brush(
        &self,
        color: wire::Color,
        properties: Direct2dBrushProperties,
    ) -> Direct2dResult<Direct2dBrush> {
        self.factory.create_solid_color_brush(color, properties)
    }

    /// Copy a gradient stop collection and preserve the order of coincident stops.
    pub fn create_gradient_stops(
        &self,
        stops: &[Direct2dGradientStop],
        gamma: Direct2dGamma,
        extend: Direct2dExtendMode,
    ) -> Direct2dResult<Direct2dGradientStops> {
        if stops.is_empty()
            || stops.len() > SCENE_MAX_GRADIENT_STOPS as usize
            || stops
                .iter()
                .any(|stop| !stop.position.is_finite() || !finite_color(stop.color))
        {
            return Err(D::InvalidArgument);
        }
        let mut original = Vec::new();
        original
            .try_reserve_exact(stops.len())
            .map_err(|_| D::OutOfMemory)?;
        original.extend_from_slice(stops);
        let mut sorted = Vec::new();
        sorted
            .try_reserve_exact(stops.len())
            .map_err(|_| D::OutOfMemory)?;
        sorted.extend(stops.iter().map(|stop| wire::GradientStop {
            color: stop.color,
            offset: stop.position,
            ..Default::default()
        }));
        // All offsets are finite. Equal offsets, including signed zero, keep
        // their original order so the two sides of hard stops remain distinct.
        sorted.sort_by(|a, b| {
            a.offset
                .partial_cmp(&b.offset)
                .expect("finite stop offsets")
        });
        Ok(Direct2dGradientStops {
            factory: self.factory.clone(),
            original: original.into(),
            sorted: sorted.into(),
            gamma,
            extend,
        })
    }

    /// Create a linear gradient defined by its source start and end points.
    pub fn create_linear_gradient_brush(
        &self,
        start: wire::Point,
        end: wire::Point,
        stops: &Direct2dGradientStops,
        properties: Direct2dBrushProperties,
    ) -> Direct2dResult<Direct2dBrush> {
        if !point_is_finite(start) || !point_is_finite(end) || !properties.valid() {
            return Err(D::InvalidArgument);
        }
        if !stops.factory.same(&self.factory) {
            return Err(D::WrongFactory);
        }
        Ok(Direct2dBrush::new(
            self.factory.clone(),
            properties,
            Paint::Linear {
                start,
                end,
                stops: stops.clone(),
            },
        ))
    }

    /// Create a radial gradient defined by its center, focal offset, and axis radii.
    pub fn create_radial_gradient_brush(
        &self,
        center: wire::Point,
        origin_offset: wire::Point,
        radii: [f32; 2],
        stops: &Direct2dGradientStops,
        properties: Direct2dBrushProperties,
    ) -> Direct2dResult<Direct2dBrush> {
        if !valid_radial(center, origin_offset, radii) || !properties.valid() {
            return Err(D::InvalidArgument);
        }
        if !stops.factory.same(&self.factory) {
            return Err(D::WrongFactory);
        }
        Ok(Direct2dBrush::new(
            self.factory.clone(),
            properties,
            Paint::Radial {
                center,
                origin_offset,
                radii,
                stops: stops.clone(),
            },
        ))
    }
}

impl Direct2dFactory {
    /// Create a solid-color brush in this factory's resource domain.
    pub fn create_solid_color_brush(
        &self,
        color: wire::Color,
        properties: Direct2dBrushProperties,
    ) -> Direct2dResult<Direct2dBrush> {
        if !finite_color(color) || !properties.valid() {
            return Err(D::InvalidArgument);
        }
        Ok(Direct2dBrush::new(
            self.clone(),
            properties,
            Paint::Solid(color),
        ))
    }
}

impl Direct2dBrush {
    fn new(factory: Direct2dFactory, properties: Direct2dBrushProperties, paint: Paint) -> Self {
        Self {
            factory,
            state: Arc::new(Mutex::new(BrushState { properties, paint })),
        }
    }

    /// Borrow the factory that owns this brush's resource domain.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    /// Return the current brush opacity and transform.
    pub fn properties(&self) -> Direct2dResult<Direct2dBrushProperties> {
        Ok(locked(&self.state)?.properties)
    }

    /// Replace the opacity and transform used by subsequent snapshots.
    pub fn set_properties(&self, properties: Direct2dBrushProperties) -> Direct2dResult<()> {
        if !properties.valid() {
            return Err(D::InvalidArgument);
        }
        locked(&self.state)?.properties = properties;
        Ok(())
    }

    /// Replace the color of a solid brush.
    pub fn set_color(&self, color: wire::Color) -> Direct2dResult<()> {
        if !finite_color(color) {
            return Err(D::InvalidArgument);
        }
        let mut state = locked(&self.state)?;
        let Paint::Solid(selection) = &mut state.paint else {
            return Err(D::WrongState);
        };
        *selection = color;
        Ok(())
    }

    /// Replace the source endpoints of a linear gradient brush.
    pub fn set_linear_points(
        &self,
        start_point: wire::Point,
        end_point: wire::Point,
    ) -> Direct2dResult<()> {
        if !point_is_finite(start_point) || !point_is_finite(end_point) {
            return Err(D::InvalidArgument);
        }
        let mut state = locked(&self.state)?;
        let Paint::Linear { start, end, .. } = &mut state.paint else {
            return Err(D::WrongState);
        };
        *start = start_point;
        *end = end_point;
        Ok(())
    }

    /// Replace the center, focal offset, and radii of a radial gradient brush.
    pub fn set_radial_geometry(
        &self,
        point: wire::Point,
        offset: wire::Point,
        radius: [f32; 2],
    ) -> Direct2dResult<()> {
        if !valid_radial(point, offset, radius) {
            return Err(D::InvalidArgument);
        }
        let mut state = locked(&self.state)?;
        let Paint::Radial {
            center,
            origin_offset,
            radii,
            ..
        } = &mut state.paint
        else {
            return Err(D::WrongState);
        };
        *center = point;
        *origin_offset = offset;
        *radii = radius;
        Ok(())
    }

    pub(super) fn realize(
        &self,
        factory: &Direct2dFactory,
        draw_transform: Affine,
        analytic_local_coordinates: bool,
    ) -> Direct2dResult<BrushSnapshot> {
        if !self.factory.same(factory) {
            return Err(D::WrongFactory);
        }
        let state = locked(&self.state)?;
        let mut native = wire::Brush {
            opacity: state.properties.opacity,
            ..Default::default()
        };
        let stops = match &state.paint {
            Paint::Solid(color) => {
                native.kind = SCENE_BRUSH_SOLID;
                native.colors[0] = *color;
                native.coordinate_transform0[0] = 1.0;
                native.coordinate_transform1[1] = 1.0;
                return Ok(BrushSnapshot {
                    native,
                    stops: Arc::from([]),
                });
            }
            Paint::Linear { start, end, stops } => {
                native.kind = SCENE_BRUSH_LINEAR_GRADIENT;
                native.start_point = *start;
                native.end_point = *end;
                stops
            }
            Paint::Radial {
                center,
                origin_offset,
                radii,
                stops,
            } => {
                let origin = wire::Point {
                    x: center.x + origin_offset.x,
                    y: center.y + origin_offset.y,
                };
                if !point_is_finite(origin) {
                    return Err(D::InvalidArgument);
                }
                native.kind = SCENE_BRUSH_RADIAL_GRADIENT;
                native.center = *center;
                native.start_point = origin;
                native.radius = radii[0];
                native.radius_y = radii[1];
                stops
            }
        };
        let inverse_draw = layers::inverse_transform(draw_transform).ok_or(D::InvalidArgument)?;
        let inverse_brush =
            layers::inverse_transform(state.properties.transform).ok_or(D::InvalidArgument)?;
        let coordinates = if analytic_local_coordinates {
            inverse_brush
        } else {
            layers::compose_transform(inverse_draw, inverse_brush)
        };
        if !finite_transform(coordinates) {
            return Err(D::InvalidArgument);
        }
        let [a, b, c, d, x, y] = coordinates.0;
        native.coordinate_transform0 = [a, c, x, 0.0];
        native.coordinate_transform1 = [b, d, y, 0.0];
        native.stop_count = stops.sorted.len() as u32;
        native.spread_method = match stops.extend {
            Direct2dExtendMode::Clamp
                if stops.sorted[0].offset < 0.0
                    || stops.sorted[stops.sorted.len() - 1].offset > 1.0 =>
            {
                SCENE_GRADIENT_PAD_UNIT_INTERVAL
            }
            Direct2dExtendMode::Clamp => SCENE_GRADIENT_PAD,
            Direct2dExtendMode::Wrap => SCENE_GRADIENT_REPEAT,
            Direct2dExtendMode::Mirror => SCENE_GRADIENT_REFLECT,
        };
        native.color_interpolation_mode = stops.gamma as u32;
        for (index, stop) in stops.sorted.iter().take(8).enumerate() {
            native.colors[index] = stop.color;
            if index < 4 {
                native.offsets0[index] = stop.offset;
            } else {
                native.offsets1[index - 4] = stop.offset;
            }
        }
        Ok(BrushSnapshot {
            native,
            stops: stops.sorted.clone(),
        })
    }

    pub(super) fn opacity_mask(
        &self,
        factory: &Direct2dFactory,
        local_bounds: Direct2dRect,
        transform: Affine,
    ) -> Direct2dResult<Option<BrushMask>> {
        let bounds = local_bounds.bounds()?;
        if layers::empty(bounds) {
            return Ok(None);
        }
        let paint = self.realize(factory, transform, false)?;
        Ok(Some(BrushMask {
            mask: wire::LayerBrushMask {
                struct_size: wire::LayerBrushMask::WIRE_SIZE as u32,
                kind: SCENE_LAYER_MASK_BRUSH,
                bounds,
                transform: wire_transform(transform),
                opacity: 1.0,
                brush: paint.native,
                ..Default::default()
            },
            paint,
        }))
    }
}

pub(super) fn point_is_finite(p: wire::Point) -> bool {
    p.x.is_finite() && p.y.is_finite()
}

fn valid_radial(center: wire::Point, offset: wire::Point, radii: [f32; 2]) -> bool {
    point_is_finite(center)
        && point_is_finite(offset)
        && radii
            .into_iter()
            .all(|radius| radius.is_finite() && radius >= 0.0)
        && radii != [0.0; 2]
}

pub(super) struct BrushSnapshot {
    pub native: wire::Brush,
    pub stops: Arc<[wire::GradientStop]>,
}

impl BrushSnapshot {
    pub fn append(&self, builder: &mut NativeSceneBuilder) -> Direct2dResult<u32> {
        if self.native.kind == SCENE_BRUSH_SOLID {
            builder.add_solid_brush(self.native.colors[0], self.native.opacity)
        } else {
            builder.add_brush(self.native, &self.stops)
        }
        .map_err(builder_error)
    }
}

pub(super) struct BrushMask {
    pub mask: wire::LayerBrushMask,
    pub paint: BrushSnapshot,
}
