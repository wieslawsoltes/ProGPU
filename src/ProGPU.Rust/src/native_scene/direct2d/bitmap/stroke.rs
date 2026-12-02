use super::*;
use crate::native_geometry::{NativeDirect2dGeometry, NativeRecordedPath, NativeRetainedStroke};

/// Accepted source centerlines for a bitmap-brush stroke.
#[derive(Clone, Copy, Debug)]
pub enum Direct2dBitmapStroke<'a> {
    /// Directed line segment in source coordinates.
    Line {
        /// Original start point, which owns the start cap.
        start: wire::Point,
        /// Original end point, which owns the end cap.
        end: wire::Point,
    },
    /// Rectangle with the original source edges.
    Rectangle(Direct2dRect),
    /// Ellipse specified by center and axis radii.
    Ellipse {
        /// Center in source coordinates.
        center: wire::Point,
        /// Horizontal and vertical radii.
        radii: [f32; 2],
    },
    /// Rounded rectangle with separate horizontal and vertical radii.
    RoundedRectangle {
        /// Unrounded source rectangle edges.
        rectangle: Direct2dRect,
        /// Horizontal and vertical corner radii.
        radii: [f32; 2],
    },
    /// Retained geometry supplied by reference.
    Geometry(&'a Direct2dGeometry),
}

impl Direct2dRenderTarget {
    /// Stroke a supported source shape using the current bitmap brush snapshot.
    pub fn stroke_bitmap_brush(
        &self,
        shape: Direct2dBitmapStroke<'_>,
        width: f32,
        brush: &Direct2dBitmapBrush,
        style: Option<&Direct2dStrokeStyle>,
    ) -> Direct2dResult<()> {
        self.draw_from_source(
            || {
                if !width.is_finite() || width < 0.0 {
                    return Err(D::InvalidArgument);
                }
                if style.is_some_and(|style| !style.factory().same(&self.factory)) {
                    return Err(D::WrongFactory);
                }
                if let Direct2dBitmapStroke::Geometry(shape) = shape {
                    if !shape.factory().same(&self.factory) {
                        return Err(D::WrongFactory);
                    }
                }
                brush.capture(self)
            },
            |recorder, paint| recorder.bitmap_stroke(shape, width, style, &paint),
        )
    }
}

impl Recorder {
    fn bitmap_stroke(
        &mut self,
        shape: Direct2dBitmapStroke<'_>,
        width: f32,
        style: Option<&Direct2dStrokeStyle>,
        paint: &BitmapPaint,
    ) -> Direct2dResult<()> {
        let world = self.state.description.transform;
        let primitive = wire::GeometryPrimitive {
            flags: self.primitive_flags(),
            stroke_thickness: width,
            transform: wire_transform(world),
            color: drawing::WHITE,
            ..Default::default()
        };
        let padding = width * 0.5;
        match shape {
            Direct2dBitmapStroke::Line { start, end } => {
                if !super::super::brush::point_is_finite(start)
                    || !super::super::brush::point_is_finite(end)
                {
                    return Err(D::InvalidArgument);
                }
                if style.is_some() {
                    let line = wire::PathSegment {
                        p0: start,
                        p1: end,
                        kind: PATH_SEGMENT_LINE,
                        ..Default::default()
                    };
                    let path = NativeRecordedPath::from_stroke(&[line], &[0], false)
                        .map_err(drawing::geometry_error)?;
                    return self.bitmap_stroke_geometry(
                        &NativeDirect2dGeometry::from_path(path),
                        width,
                        style,
                        paint,
                    );
                }
                if width == 0.0 {
                    self.draw_count = self.next_draw_count()?;
                    return Ok(());
                }
                let rect = Direct2dRect::new(
                    start.x.min(end.x),
                    start.y.min(end.y),
                    start.x.max(end.x),
                    start.y.max(end.y),
                );
                self.bitmap_primitives(
                    paint,
                    inflate(rect, padding),
                    &[line(start, end, primitive)],
                )
            }
            Direct2dBitmapStroke::Rectangle(rect) => {
                rect.bounds()?;
                if style.is_some() {
                    let shape = NativeDirect2dGeometry::rectangle(drawing::geometry_rect(rect))
                        .map_err(drawing::geometry_error)?;
                    return self.bitmap_stroke_geometry(&shape, width, style, paint);
                }
                if width == 0.0 {
                    self.draw_count = self.next_draw_count()?;
                    return Ok(());
                }
                let corners = [
                    point(rect.left, rect.top),
                    point(rect.right, rect.top),
                    point(rect.right, rect.bottom),
                    point(rect.left, rect.bottom),
                ];
                let lines = std::array::from_fn::<_, 4, _>(|index| {
                    line(corners[index], corners[(index + 1) & 3], primitive)
                });
                self.bitmap_primitives(paint, inflate(rect, padding), &lines)
            }
            Direct2dBitmapStroke::Ellipse { center, radii } => {
                valid_radii(radii)?;
                if !super::super::brush::point_is_finite(center) {
                    return Err(D::InvalidArgument);
                }
                if style.is_some() {
                    let shape = NativeDirect2dGeometry::ellipse(center, radii)
                        .map_err(drawing::geometry_error)?;
                    return self.bitmap_stroke_geometry(&shape, width, style, paint);
                }
                if width == 0.0 {
                    return Err(D::InvalidArgument);
                }
                let [x, y] = radii;
                let local = Direct2dRect::new(
                    center.x - x,
                    center.y - y,
                    (center.x - x) + x * 2.0,
                    (center.y - y) + y * 2.0,
                );
                self.bitmap_primitives(
                    paint,
                    inflate(local, padding),
                    &[arc(
                        center,
                        radii,
                        0.0,
                        std::f32::consts::PI * 2.0,
                        primitive,
                    )],
                )
            }
            Direct2dBitmapStroke::RoundedRectangle { rectangle, radii } => {
                valid_radii(radii)?;
                if style.is_some() || radii[0] != radii[1] {
                    let shape = NativeDirect2dGeometry::rounded_rectangle(
                        drawing::geometry_rect(rectangle),
                        radii,
                    )
                    .map_err(drawing::geometry_error)?;
                    return self.bitmap_stroke_geometry(&shape, width, style, paint);
                }
                if width == 0.0 {
                    return Err(D::InvalidArgument);
                }
                let bounds = rectangle.bounds()?;
                let [x, y] = [
                    radii[0].min(bounds.width * 0.5),
                    radii[1].min(bounds.height * 0.5),
                ];
                let Direct2dRect {
                    left,
                    top,
                    right,
                    bottom,
                } = rectangle;
                let sides = [
                    [point(left + x, top), point(right - x, top)],
                    [point(right, top + y), point(right, bottom - y)],
                    [point(right - x, bottom), point(left + x, bottom)],
                    [point(left, bottom - y), point(left, top + y)],
                ];
                let centers = [
                    point(right - x, top + y),
                    point(right - x, bottom - y),
                    point(left + x, bottom - y),
                    point(left + x, top + y),
                ];
                let quarter = std::f32::consts::PI * 0.5;
                let mut primitives = [wire::GeometryPrimitive::default(); 8];
                let mut count = 0;
                for [start, end] in sides {
                    if start != end {
                        primitives[count] = line(start, end, primitive);
                        count += 1;
                    }
                }
                if x > 0.0 && y > 0.0 {
                    for (center, start) in
                        centers
                            .into_iter()
                            .zip([-quarter, 0.0, quarter, std::f32::consts::PI])
                    {
                        primitives[count] = arc(center, [x, y], start, quarter, primitive);
                        count += 1;
                    }
                }
                self.bitmap_primitives(paint, inflate(rectangle, padding), &primitives[..count])
            }
            Direct2dBitmapStroke::Geometry(shape) => {
                self.bitmap_stroke_geometry(shape.geometry(), width, style, paint)
            }
        }
    }

    fn bitmap_stroke_geometry(
        &mut self,
        shape: &NativeDirect2dGeometry,
        width: f32,
        style: Option<&Direct2dStrokeStyle>,
        paint: &BitmapPaint,
    ) -> Direct2dResult<()> {
        let state = self.state.description;
        let style = style.map(Direct2dStrokeStyle::style);
        let aliased = state.antialias == Direct2dAntialiasMode::Aliased;
        let compiled = shape
            .compile_retained_stroke_mask(
                width,
                style,
                wire_transform(state.transform),
                self.dpi,
                aliased,
            )
            .map_err(drawing::capture_error)?;
        match compiled {
            NativeRetainedStroke::Empty => Ok(()),
            NativeRetainedStroke::Primitives { primitives, bounds } => {
                let properties = style.map_or_else(Default::default, |style| style.properties());
                let local = if properties.transform_type == 0 {
                    let edges = drawing::from_geometry_rect(
                        shape.get_bounds(None).map_err(drawing::geometry_error)?,
                    );
                    inflate(edges, width * 0.5 * properties.miter_limit.max(1.0))
                } else {
                    inverse_envelope(bounds, state.transform)?
                };
                self.bitmap_primitives(paint, local, &primitives)
            }
            NativeRetainedStroke::WidenedFill {
                fill,
                bounds,
                edges,
            } => {
                let local = inverse_envelope(bounds, state.transform)?;
                let clip = wire::ClipPath {
                    segment_count: fill.segments().len() as u64,
                    min_x: edges.left,
                    min_y: edges.top,
                    max_x: edges.right,
                    max_y: edges.bottom,
                    transform: NativeSceneBuilder::identity_transform(),
                    fill_rule: fill.fill_rule(),
                    sample_grid: if aliased { 1 } else { 8 },
                    operation: CLIP_INTERSECT,
                    ..Default::default()
                };
                let mask = self
                    .builder
                    .add_vector_clip_mask(&[clip], fill.segments(), &[], 1.0, false)
                    .map_err(builder_error)?;
                self.append_bitmap_brush_draw(paint, local, mask)
            }
            NativeRetainedStroke::Polylines { .. } => Err(D::Failure),
        }
    }

    fn bitmap_primitives(
        &mut self,
        paint: &BitmapPaint,
        local: Direct2dRect,
        primitives: &[wire::GeometryPrimitive],
    ) -> Direct2dResult<()> {
        if primitives.is_empty() {
            return Ok(());
        }
        let mask = wire::LayerGeometryMask {
            bounds: local.bounds()?,
            transform: wire_transform(self.state.description.transform),
            opacity: 1.0,
            brush: brush_source::white_brush(),
            ..Default::default()
        };
        let mask = self
            .builder
            .add_geometry_mask(mask, primitives, &[])
            .map_err(builder_error)?;
        self.append_bitmap_brush_draw(paint, local, mask)
    }
}

fn inverse_envelope(bounds: wire::ImageRect, world: Affine) -> Direct2dResult<Direct2dRect> {
    let inverse = layers::inverse_transform(world).ok_or(D::InvalidArgument)?;
    Direct2dRect::new(
        bounds.x,
        bounds.y,
        bounds.x + bounds.width,
        bounds.y + bounds.height,
    )
    .transformed_edges(inverse)
}

fn valid_radii(radii: [f32; 2]) -> Direct2dResult<()> {
    if radii.into_iter().any(|r| !r.is_finite() || r < 0.0) {
        return Err(D::InvalidArgument);
    }
    Ok(())
}

fn inflate(rect: Direct2dRect, width: f32) -> Direct2dRect {
    Direct2dRect::new(
        rect.left - width,
        rect.top - width,
        rect.right + width,
        rect.bottom + width,
    )
}

fn point(x: f32, y: f32) -> wire::Point {
    wire::Point { x, y }
}

fn line(
    p0: wire::Point,
    p1: wire::Point,
    primitive: wire::GeometryPrimitive,
) -> wire::GeometryPrimitive {
    wire::GeometryPrimitive {
        kind: GEOMETRY_LINE,
        p0,
        p1,
        ..primitive
    }
}

fn arc(
    center: wire::Point,
    [x, y]: [f32; 2],
    start: f32,
    sweep: f32,
    primitive: wire::GeometryPrimitive,
) -> wire::GeometryPrimitive {
    wire::GeometryPrimitive {
        kind: GEOMETRY_ARC,
        p0: center,
        p1: point(x, 0.0),
        p2: point(0.0, y),
        p3: point(start, sweep),
        ..primitive
    }
}
