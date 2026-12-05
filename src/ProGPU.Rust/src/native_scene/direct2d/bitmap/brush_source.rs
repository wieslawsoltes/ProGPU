use super::*;
use crate::native_geometry::NativeDirect2dGeometry;
use crate::native_scene::NativeSceneCompositeMask;

/// Sampling properties of a retained bitmap brush.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Direct2dBitmapBrushProperties {
    /// Horizontal and vertical extend modes.
    pub extend: [Direct2dExtendMode; 2],
    /// Texel interpolation for painting with this brush.
    pub interpolation: Direct2dBitmapInterpolation,
}

#[derive(Clone, Debug)]
struct BitmapBrushState {
    bitmap: Option<Direct2dBitmap>,
    image: Direct2dBitmapBrushProperties,
    brush: Direct2dBrushProperties,
}

/// Owned bitmap brush that snapshots its source and brush properties per draw.
#[derive(Clone, Debug)]
pub struct Direct2dBitmapBrush {
    factory: Direct2dFactory,
    state: Arc<Mutex<BitmapBrushState>>,
}

pub(in crate::native_scene::direct2d) struct BitmapPaint {
    image: Direct2dBitmapBrushProperties,
    brush: Direct2dBrushProperties,
    snapshot: Snapshot,
}

/// Accepted source shapes for a bitmap-brush fill.
#[derive(Clone, Copy, Debug)]
pub enum Direct2dBitmapBrushShape<'a> {
    /// Rectangle with the original source edges.
    Rectangle(Direct2dRect),
    /// Rounded rectangle with separate horizontal and vertical radii.
    RoundedRectangle {
        /// Unrounded source rectangle edges.
        rectangle: Direct2dRect,
        /// Horizontal and vertical corner radii.
        radii: [f32; 2],
    },
    /// Ellipse specified by center and axis radii.
    Ellipse {
        /// Center in source coordinates.
        center: wire::Point,
        /// Horizontal and vertical radii.
        radii: [f32; 2],
    },
    /// Retained geometry supplied by reference.
    Geometry(&'a Direct2dGeometry),
}

/// Brush used to derive alpha coverage for a bitmap-brush fill.
#[derive(Clone, Copy, Debug)]
pub enum Direct2dOpacityBrush<'a> {
    /// Alpha from a solid or gradient material brush.
    Material(&'a Direct2dBrush),
    /// Alpha sampled from a retained bitmap brush.
    Bitmap(&'a Direct2dBitmapBrush),
}

enum OpacityPaint<'a> {
    Material(&'a Direct2dBrush),
    Bitmap(Box<BitmapPaint>),
}

impl Direct2dBitmapBrush {
    /// Return the bitmap currently selected by the brush.
    pub fn bitmap(&self) -> Direct2dResult<Option<Direct2dBitmap>> {
        Ok(locked(&self.state)?.bitmap.clone())
    }

    /// Select the bitmap used by subsequent brush snapshots.
    pub fn set_bitmap(&self, bitmap: Option<&Direct2dBitmap>) -> Direct2dResult<()> {
        if bitmap.is_some_and(|bitmap| !bitmap.factory.same(&self.factory)) {
            return Err(D::WrongFactory);
        }
        locked(&self.state)?.bitmap = bitmap.cloned();
        Ok(())
    }

    /// Replace the bitmap sampling properties used by subsequent snapshots.
    pub fn set_properties(
        &self,
        image: Direct2dBitmapBrushProperties,
        brush: Direct2dBrushProperties,
    ) -> Direct2dResult<()> {
        if !valid_opacity(brush.opacity) || !finite_transform(brush.transform) {
            return Err(D::InvalidArgument);
        }
        let mut state = locked(&self.state)?;
        state.image = image;
        state.brush = brush;
        Ok(())
    }

    pub(in crate::native_scene::direct2d) fn capture(
        &self,
        target: &Direct2dRenderTarget,
    ) -> Direct2dResult<BitmapPaint> {
        if !self.factory.same(&target.factory) {
            return Err(D::WrongFactory);
        }
        let state = locked(&self.state)?.clone();
        let bitmap = state.bitmap.ok_or(D::InvalidArgument)?;
        if bitmap.storage.is_target(target) {
            return Err(D::WrongState);
        }
        Ok(BitmapPaint {
            image: state.image,
            brush: state.brush,
            snapshot: bitmap.snapshot()?,
        })
    }
}

impl Direct2dRenderTarget {
    /// Create an owned bitmap brush attached to this factory's resource domain.
    pub fn create_bitmap_brush(
        &self,
        bitmap: Option<&Direct2dBitmap>,
        image: Direct2dBitmapBrushProperties,
        brush: Direct2dBrushProperties,
    ) -> Direct2dResult<Direct2dBitmapBrush> {
        if !valid_opacity(brush.opacity) || !finite_transform(brush.transform) {
            return Err(D::InvalidArgument);
        }
        if bitmap.is_some_and(|bitmap| !bitmap.factory.same(&self.factory)) {
            return Err(D::WrongFactory);
        }
        Ok(Direct2dBitmapBrush {
            factory: self.factory.clone(),
            state: Arc::new(Mutex::new(BitmapBrushState {
                bitmap: bitmap.cloned(),
                image,
                brush,
            })),
        })
    }

    /// Fill a source shape with a selected bitmap generation using its exact
    /// address modes and retained geometry mask.
    pub fn fill_bitmap_brush(
        &self,
        brush: &Direct2dBitmapBrush,
        shape: Direct2dBitmapBrushShape<'_>,
    ) -> Direct2dResult<()> {
        self.draw_from_source(
            || brush.capture(self),
            |recorder, paint| recorder.bitmap_brush_draw(&self.factory, &paint, shape),
        )
    }

    /// Fill retained geometry with a material brush and sampled bitmap opacity.
    pub fn fill_geometry_with_bitmap_opacity(
        &self,
        geometry: &Direct2dGeometry,
        brush: &Direct2dBrush,
        opacity: &Direct2dBitmapBrush,
    ) -> Direct2dResult<()> {
        self.draw_from_source(
            || opacity.capture(self),
            |recorder, opacity| {
                if !geometry.factory().same(&self.factory) || !brush.factory().same(&self.factory) {
                    return Err(D::WrongFactory);
                }
                let state = recorder.state.description;
                let Some(geometry) =
                    drawing::capture_geometry(geometry.geometry(), state.transform)?
                else {
                    return Ok(());
                };
                let paint = brush
                    .realize(&self.factory, state.transform, false)?
                    .append(&mut recorder.builder)?;
                let Some(mask) = opacity.add_opacity_mask(
                    &mut recorder.builder,
                    geometry.local_edges,
                    state.transform,
                    &[],
                    &[],
                )?
                else {
                    return Ok(());
                };
                let state_index = drawing::mask_state(&mut recorder.builder, mask)?;
                recorder.append_filled_geometry(
                    geometry,
                    paint,
                    state_index,
                    state.transform,
                    state.antialias,
                )
            },
        )
    }

    /// Fill retained geometry with a bitmap brush and optional opacity brush.
    pub fn fill_geometry_with_bitmap_brush(
        &self,
        geometry: &Direct2dGeometry,
        brush: &Direct2dBitmapBrush,
        opacity: Option<Direct2dOpacityBrush<'_>>,
    ) -> Direct2dResult<()> {
        self.draw_from_source(
            || {
                if !geometry.factory().same(&self.factory) {
                    return Err(D::WrongFactory);
                }
                let brush = brush.capture(self)?;
                let opacity = match opacity {
                    Some(Direct2dOpacityBrush::Material(brush)) => {
                        Some(OpacityPaint::Material(brush))
                    }
                    Some(Direct2dOpacityBrush::Bitmap(bitmap)) => {
                        Some(OpacityPaint::Bitmap(Box::new(bitmap.capture(self)?)))
                    }
                    None => None,
                };
                Ok((brush, opacity))
            },
            |recorder, (paint, opacity)| {
                let state = recorder.state.description;
                let Some(geometry) =
                    drawing::capture_geometry(geometry.geometry(), state.transform)?
                else {
                    return Ok(());
                };
                let path = geometry.clip_path(state.transform, state.antialias);
                let mask = match opacity {
                    Some(OpacityPaint::Bitmap(bitmap)) => bitmap.add_opacity_mask(
                        &mut recorder.builder,
                        geometry.local_edges,
                        state.transform,
                        &[path],
                        &geometry.segments,
                    )?,
                    Some(OpacityPaint::Material(brush)) => {
                        let native = brush.opacity_mask(
                            &self.factory,
                            geometry.local_edges,
                            state.transform,
                        )?;
                        if let Some(native) = native {
                            Some(
                                recorder
                                    .builder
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
                                    .map_err(builder_error)?,
                            )
                        } else {
                            None
                        }
                    }
                    None => Some(
                        recorder
                            .builder
                            .add_vector_clip_mask(&[path], &geometry.segments, &[], 1.0, false)
                            .map_err(builder_error)?,
                    ),
                };
                if let Some(mask) = mask {
                    recorder.append_bitmap_brush_draw(&paint, geometry.local_edges, mask)?;
                }
                Ok(())
            },
        )
    }
}

impl Recorder {
    fn bitmap_brush_draw(
        &mut self,
        factory: &Direct2dFactory,
        paint: &BitmapPaint,
        shape: Direct2dBitmapBrushShape<'_>,
    ) -> Direct2dResult<()> {
        let mode = self.state.description.antialias;
        let transform = self.state.description.transform;
        let mask = match shape {
            Direct2dBitmapBrushShape::Rectangle(local) => {
                let bounds = local.bounds()?;
                let primitive = wire::GeometryPrimitive {
                    kind: GEOMETRY_QUADRILATERAL,
                    flags: if mode == Direct2dAntialiasMode::Aliased {
                        PRIMITIVE_FLAG_EDGE_ALIASED
                    } else {
                        0
                    },
                    p0: wire::Point {
                        x: local.left,
                        y: local.top,
                    },
                    p1: wire::Point {
                        x: local.right,
                        y: local.top,
                    },
                    p2: wire::Point {
                        x: local.right,
                        y: local.bottom,
                    },
                    p3: wire::Point {
                        x: local.left,
                        y: local.bottom,
                    },
                    color: drawing::WHITE,
                    transform: wire_transform(transform),
                    ..Default::default()
                };
                let descriptor = wire::LayerGeometryMask {
                    bounds,
                    transform: wire_transform(transform),
                    opacity: 1.0,
                    brush: white_brush(),
                    ..Default::default()
                };
                Some((
                    local,
                    self.builder
                        .add_geometry_mask(descriptor, &[primitive], &[])
                        .map_err(builder_error)?,
                ))
            }
            Direct2dBitmapBrushShape::RoundedRectangle { rectangle, radii }
                if radii[0] != radii[1] =>
            {
                let shape = NativeDirect2dGeometry::rounded_rectangle(
                    drawing::geometry_rect(rectangle),
                    radii,
                )
                .map_err(drawing::geometry_error)?;
                self.bitmap_geometry_mask(&shape)?
            }
            Direct2dBitmapBrushShape::RoundedRectangle { rectangle, radii } => {
                Some((rectangle, self.bitmap_analytic_mask(rectangle, radii)?))
            }
            Direct2dBitmapBrushShape::Ellipse {
                center,
                radii: [x, y],
            } => {
                if !super::super::brush::point_is_finite(center) {
                    return Err(D::InvalidArgument);
                }
                let rectangle = Direct2dRect::new(
                    center.x - x,
                    center.y - y,
                    (center.x - x) + x * 2.0,
                    (center.y - y) + y * 2.0,
                );
                Some((rectangle, self.bitmap_analytic_mask(rectangle, [x, y])?))
            }
            Direct2dBitmapBrushShape::Geometry(geometry) => {
                if !geometry.factory().same(factory) {
                    return Err(D::WrongFactory);
                }
                self.bitmap_geometry_mask(geometry.geometry())?
            }
        };
        let Some((local, mask)) = mask else {
            return Ok(());
        };
        self.append_bitmap_brush_draw(paint, local, mask)
    }

    pub(in crate::native_scene::direct2d) fn append_bitmap_brush_draw(
        &mut self,
        paint: &BitmapPaint,
        local: Direct2dRect,
        mask: u32,
    ) -> Direct2dResult<()> {
        let count = self.next_draw_count()?;
        let world = self.state.description.transform;
        let resource = self.bitmap_resource(&paint.snapshot)?;
        paint.append(&mut self.builder, resource, local, world, mask)?;
        self.draw_count = count;
        Ok(())
    }
}

impl BitmapPaint {
    pub(in crate::native_scene::direct2d) fn add_opacity_mask(
        &self,
        builder: &mut NativeSceneBuilder,
        local: Direct2dRect,
        world: Affine,
        paths: &[wire::ClipPath],
        segments: &[wire::PathSegment],
    ) -> Direct2dResult<Option<u32>> {
        if layers::empty(local.bounds()?) {
            return Ok(None);
        }
        let mut nested = NativeSceneBuilder::new(builder.scene_id(), builder.generation())
            .map_err(builder_error)?;
        let resource = self.snapshot.append(&mut nested)?;
        self.append(&mut nested, resource, local, world, NO_INDEX)?;
        let (bytes, _) = nested.build().map_err(builder_error)?;
        let mask = wire::LayerPictureMask {
            struct_size: wire::LayerPictureMask::WIRE_SIZE as u32,
            kind: SCENE_LAYER_MASK_PICTURE,
            stream_size: bytes.len() as u32,
            bounds: local.transformed(world)?,
            transform: NativeSceneBuilder::identity_transform(),
            opacity: 1.0,
            ..Default::default()
        };
        let result = if paths.is_empty() {
            builder.add_picture_mask(mask, &bytes)
        } else {
            builder.add_composite_mask(NativeSceneCompositeMask {
                brush_masks: &[],
                geometry_masks: &[],
                geometry_primitives: &[],
                picture_masks: std::slice::from_ref(&mask),
                picture_streams: &bytes,
                paths,
                segments,
                boolean_nodes: &[],
                gradient_stops: &[],
                opacity: 1.0,
            })
        }
        .map_err(builder_error)?;
        Ok(Some(result))
    }

    fn append(
        &self,
        builder: &mut NativeSceneBuilder,
        resource: u32,
        local: Direct2dRect,
        world: Affine,
        mask: u32,
    ) -> Direct2dResult<()> {
        let snapshot = &self.snapshot;
        let inverse = layers::inverse_transform(self.brush.transform).ok_or(D::InvalidArgument)?;
        let image_bounds = brush_bounds(local, inverse)?;
        let transform = layers::compose_transform(self.brush.transform, world);
        if !finite_transform(transform) {
            return Err(D::InvalidArgument);
        }
        let properties = snapshot.descriptor.properties;
        let [x, y] = properties.dpi.map(|value| value / 96.0);
        let source = wire::ImageRect {
            x: image_bounds.x * x,
            y: image_bounds.y * y,
            width: image_bounds.width * x,
            height: image_bounds.height * y,
        };
        let mut image = copy_draw(
            snapshot.descriptor.pixel_size,
            snapshot.row_bytes,
            source,
            image_bounds,
            properties.format,
            snapshot.picture(),
        );
        image.flags |= SCENE_IMAGE_EXTENDED_SOURCE_RECT
            | address(self.image.extend[0]) << SCENE_IMAGE_ADDRESS_U_SHIFT
            | address(self.image.extend[1]) << SCENE_IMAGE_ADDRESS_V_SHIFT;
        image.transform = wire_transform(transform);
        image.sampling = self.image.interpolation.sampling();
        image.opacity = self.brush.opacity;
        let bounds = local.transformed(world)?;
        let mut state = NativeSceneBuilder::identity_state();
        state.flags = if mask == NO_INDEX {
            0
        } else {
            SCENE_STATE_MASK
        };
        state.mask_resource_index = mask;
        let state = builder.add_state(state).map_err(builder_error)?;
        let matrix = alpha_matrix(properties.format, snapshot.picture());
        builder
            .draw_image(
                resource,
                image,
                bounds,
                state,
                NativeSceneImageOptions {
                    color_matrix: matrix.as_ref(),
                    ..Default::default()
                },
            )
            .map_err(builder_error)
    }
}

impl Recorder {
    fn bitmap_geometry_mask(
        &mut self,
        shape: &NativeDirect2dGeometry,
    ) -> Direct2dResult<Option<(Direct2dRect, u32)>> {
        let state = self.state.description;
        let Some(capture) = drawing::capture_geometry(shape, state.transform)? else {
            return Ok(None);
        };
        let path = capture.clip_path(state.transform, state.antialias);
        let mask = self
            .builder
            .add_vector_clip_mask(&[path], &capture.segments, &[], 1.0, false)
            .map_err(builder_error)?;
        Ok(Some((capture.local_edges, mask)))
    }

    fn bitmap_analytic_mask(
        &mut self,
        local: Direct2dRect,
        radii: [f32; 2],
    ) -> Direct2dResult<u32> {
        if radii
            .into_iter()
            .any(|radius| !radius.is_finite() || radius < 0.0)
        {
            return Err(D::InvalidArgument);
        }
        self.builder
            .add_rounded_rectangle_mask(wire::LayerMask {
                bounds: local.bounds()?,
                transform: wire_transform(self.state.description.transform),
                corner_radii_x: [radii[0]; 4],
                corner_radii_y: [radii[1]; 4],
                opacity: 1.0,
                ..Default::default()
            })
            .map_err(builder_error)
    }
}

pub(super) fn white_brush() -> wire::Brush {
    let mut brush = wire::Brush {
        kind: SCENE_BRUSH_SOLID,
        opacity: 1.0,
        ..Default::default()
    };
    brush.colors[0] = drawing::WHITE;
    brush
}

fn address(mode: Direct2dExtendMode) -> u32 {
    match mode {
        Direct2dExtendMode::Clamp => IMAGE_ADDRESS_CLAMP,
        Direct2dExtendMode::Wrap => IMAGE_ADDRESS_REPEAT,
        Direct2dExtendMode::Mirror => IMAGE_ADDRESS_MIRROR_REPEAT,
    }
}

fn brush_bounds(local: Direct2dRect, inverse: Affine) -> Direct2dResult<wire::ImageRect> {
    let corners = [
        [local.left, local.top],
        [local.right, local.top],
        [local.right, local.bottom],
        [local.left, local.bottom],
    ]
    .map(|point| inverse.transform_point(point));
    if corners
        .into_iter()
        .flatten()
        .any(|value| !value.is_finite())
    {
        return Err(D::InvalidArgument);
    }
    let [x, y] = corners[0];
    let mut bounds = Direct2dRect::new(x, y, x, y);
    for [x, y] in corners.into_iter().skip(1) {
        bounds.left = bounds.left.min(x);
        bounds.top = bounds.top.min(y);
        bounds.right = bounds.right.max(x);
        bounds.bottom = bounds.bottom.max(y);
    }
    bounds.bounds()
}
