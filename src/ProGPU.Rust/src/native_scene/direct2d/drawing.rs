use super::*;
use crate::native_geometry::{
    NativeDirect2dGeometry, NativeGeometryCaptureError, NativeGeometryError, NativeGeometryRect,
    NativeRecordedPath, NativeRetainedStroke, NativeStrokeProperties, NativeStrokeStyle,
};

pub(super) const WHITE: wire::Color = wire::Color {
    r: 1.0,
    g: 1.0,
    b: 1.0,
    a: 1.0,
};

/// Immutable geometry in a Direct2D factory's resource domain.
#[derive(Clone, Debug)]
pub struct Direct2dGeometry {
    factory: Direct2dFactory,
    geometry: NativeDirect2dGeometry,
}

impl Direct2dGeometry {
    /// Borrow the original typed geometry.
    pub fn geometry(&self) -> &NativeDirect2dGeometry {
        &self.geometry
    }

    /// Borrow the factory that owns the geometry's resource domain.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }
}

impl Direct2dFactory {
    /// Attach a typed native geometry to this factory's resource domain.
    pub fn own_geometry(&self, geometry: NativeDirect2dGeometry) -> Direct2dGeometry {
        Direct2dGeometry {
            factory: self.clone(),
            geometry,
        }
    }

    /// Create an owned pen style and copy its custom dash intervals.
    pub fn create_stroke_style(
        &self,
        properties: NativeStrokeProperties,
        custom_dashes: &[f32],
    ) -> Direct2dResult<Direct2dStrokeStyle> {
        let style = NativeStrokeStyle::new(properties, custom_dashes).map_err(geometry_error)?;
        Ok(Direct2dStrokeStyle {
            factory: self.clone(),
            style: Arc::new(style),
        })
    }
}

/// Owned stroke style and dash sequence in a Direct2D factory's resource domain.
#[derive(Clone, Debug)]
pub struct Direct2dStrokeStyle {
    factory: Direct2dFactory,
    style: Arc<NativeStrokeStyle>,
}

impl Direct2dStrokeStyle {
    /// Borrow the underlying native stroke properties and dash values.
    pub fn style(&self) -> &NativeStrokeStyle {
        &self.style
    }

    /// Borrow the factory that owns the stroke style's resource domain.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }
}

pub(super) fn from_geometry_rect(rectangle: NativeGeometryRect) -> Direct2dRect {
    Direct2dRect::new(
        rectangle.left,
        rectangle.top,
        rectangle.right,
        rectangle.bottom,
    )
}

pub(super) fn geometry_rect(rectangle: Direct2dRect) -> NativeGeometryRect {
    NativeGeometryRect::new(
        rectangle.left,
        rectangle.top,
        rectangle.right,
        rectangle.bottom,
    )
}

pub(super) fn geometry_error(error: NativeGeometryError) -> Direct2dError {
    match error {
        NativeGeometryError::InvalidArgument => D::InvalidArgument,
        NativeGeometryError::Unsupported => D::NotImplemented,
        NativeGeometryError::OutOfMemory => D::OutOfMemory,
        NativeGeometryError::InternalError | NativeGeometryError::InsufficientBuffer { .. } => {
            D::Failure
        }
    }
}

pub(super) fn capture_error(error: NativeGeometryCaptureError) -> Direct2dError {
    match error {
        NativeGeometryCaptureError::Capacity => D::Failure,
        NativeGeometryCaptureError::Geometry(error) => geometry_error(error),
    }
}

pub(super) struct CapturedGeometry {
    pub segments: Vec<wire::PathSegment>,
    pub target: wire::ImageRect,
    pub local_edges: Direct2dRect,
    target_edges: Direct2dRect,
    fill_rule: u32,
}

impl CapturedGeometry {
    pub fn clip_path(&self, transform: Affine, antialias: Direct2dAntialiasMode) -> wire::ClipPath {
        let local = self.local_edges;
        wire::ClipPath {
            segment_count: self.segments.len() as u64,
            min_x: local.left,
            min_y: local.top,
            max_x: local.right,
            max_y: local.bottom,
            transform: wire_transform(transform),
            fill_rule: self.fill_rule,
            sample_grid: sample_grid(antialias),
            operation: CLIP_INTERSECT,
            ..Default::default()
        }
    }

    fn path_fill(
        &self,
        transform: Affine,
        bounds: Direct2dRect,
        antialias: Direct2dAntialiasMode,
    ) -> wire::PathFill {
        wire::PathFill {
            segment_count: self.segments.len() as u64,
            min_x: bounds.left,
            min_y: bounds.top,
            max_x: bounds.right,
            max_y: bounds.bottom,
            color: WHITE,
            transform: wire_transform(transform),
            fill_rule: self.fill_rule,
            sample_grid: sample_grid(antialias),
            ..Default::default()
        }
    }

    fn project(&mut self, transform: Affine) -> Direct2dResult<()> {
        for segment in &mut self.segments {
            segment.p0 = transform_point(transform, segment.p0)?;
            segment.p1 = transform_point(transform, segment.p1)?;
            if segment.kind >= PATH_SEGMENT_QUADRATIC {
                segment.p2 = transform_point(transform, segment.p2)?;
            }
            if segment.kind == PATH_SEGMENT_CUBIC {
                segment.p3 = transform_point(transform, segment.p3)?;
            }
        }
        Ok(())
    }
}

pub(super) fn capture_geometry(
    geometry: &NativeDirect2dGeometry,
    transform: Affine,
) -> Direct2dResult<Option<CapturedGeometry>> {
    let source = geometry.capture_fill().map_err(capture_error)?;
    if source.segments().is_empty() {
        return Ok(None);
    }
    let local_edges = from_geometry_rect(geometry.get_bounds(None).map_err(geometry_error)?);
    let target_edges = from_geometry_rect(
        geometry
            .get_bounds(Some(wire_transform(transform)))
            .map_err(geometry_error)?,
    );
    let target = target_edges.bounds()?;
    if layers::empty(local_edges.bounds()?) || layers::empty(target) {
        return Ok(None);
    }
    let fill_rule = source.fill_rule();
    Ok(Some(CapturedGeometry {
        segments: source.into_segments(),
        target,
        local_edges,
        target_edges,
        fill_rule,
    }))
}

fn transform_point(transform: Affine, point: wire::Point) -> Direct2dResult<wire::Point> {
    let [x, y] = transform.transform_point([point.x, point.y]);
    let result = wire::Point { x, y };
    brush::point_is_finite(result)
        .then_some(result)
        .ok_or(D::InvalidArgument)
}

fn sample_grid(antialias: Direct2dAntialiasMode) -> u32 {
    if antialias == Direct2dAntialiasMode::Aliased {
        1
    } else {
        8
    }
}

impl Direct2dRenderTarget {
    /// Fill a rectangle with the current brush snapshot.
    pub fn fill_rectangle(
        &self,
        rectangle: Direct2dRect,
        brush: &Direct2dBrush,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| recorder.rectangle(rectangle, None, brush, &self.factory))
    }

    /// Stroke a rectangle using the default pen style.
    pub fn draw_rectangle(
        &self,
        rectangle: Direct2dRect,
        width: f32,
        brush: &Direct2dBrush,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| recorder.rectangle(rectangle, Some(width), brush, &self.factory))
    }

    /// Stroke a rectangle using the selected pen style.
    pub fn draw_rectangle_styled(
        &self,
        rectangle: Direct2dRect,
        width: f32,
        brush: &Direct2dBrush,
        style: &Direct2dStrokeStyle,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            let shape = NativeDirect2dGeometry::rectangle(geometry_rect(rectangle))
                .map_err(geometry_error)?;
            recorder.stroke_geometry(&shape, width, brush, Some(style), &self.factory)
        })
    }

    /// Fill a rounded rectangle with the supplied axis radii.
    pub fn fill_rounded_rectangle(
        &self,
        rectangle: Direct2dRect,
        radii: [f32; 2],
        brush: &Direct2dBrush,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            if radii.into_iter().any(|r| !r.is_finite() || r < 0.0) {
                return Err(D::InvalidArgument);
            }
            if radii[0] != radii[1] {
                let shape =
                    NativeDirect2dGeometry::rounded_rectangle(geometry_rect(rectangle), radii)
                        .map_err(geometry_error)?;
                return recorder.fill_geometry(&shape, brush, None, &self.factory);
            }
            let bounds = rectangle.bounds()?;
            recorder.analytic(
                PRIMITIVE_ROUNDED_RECTANGLE,
                bounds,
                rectangle,
                radii[0],
                0.0,
                brush,
                &self.factory,
            )
        })
    }

    /// Fill an ellipse with the current brush snapshot.
    pub fn fill_ellipse(
        &self,
        center: wire::Point,
        radii: [f32; 2],
        brush: &Direct2dBrush,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| recorder.ellipse(center, radii, None, brush, &self.factory))
    }

    /// Stroke a rounded rectangle using the selected pen style.
    pub fn draw_rounded_rectangle(
        &self,
        rectangle: Direct2dRect,
        radii: [f32; 2],
        width: f32,
        brush: &Direct2dBrush,
        style: Option<&Direct2dStrokeStyle>,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            if radii.into_iter().any(|r| !r.is_finite() || r < 0.0) {
                return Err(D::InvalidArgument);
            }
            if style.is_some() || radii[0] != radii[1] {
                let shape =
                    NativeDirect2dGeometry::rounded_rectangle(geometry_rect(rectangle), radii)
                        .map_err(geometry_error)?;
                return recorder.stroke_geometry(&shape, width, brush, style, &self.factory);
            }
            if !width.is_finite() || width <= 0.0 {
                return Err(D::InvalidArgument);
            }
            recorder.analytic(
                PRIMITIVE_ROUNDED_RECTANGLE,
                rectangle.bounds()?,
                rectangle,
                radii[0],
                width,
                brush,
                &self.factory,
            )
        })
    }

    /// Stroke an ellipse using the default pen style.
    pub fn draw_ellipse(
        &self,
        center: wire::Point,
        radii: [f32; 2],
        width: f32,
        brush: &Direct2dBrush,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| recorder.ellipse(center, radii, Some(width), brush, &self.factory))
    }

    /// Stroke an ellipse using the selected pen style.
    pub fn draw_ellipse_styled(
        &self,
        center: wire::Point,
        radii: [f32; 2],
        width: f32,
        brush: &Direct2dBrush,
        style: &Direct2dStrokeStyle,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            let shape = NativeDirect2dGeometry::ellipse(center, radii).map_err(geometry_error)?;
            recorder.stroke_geometry(&shape, width, brush, Some(style), &self.factory)
        })
    }

    /// Stroke a directed line using the default pen style.
    pub fn draw_line(
        &self,
        start: wire::Point,
        end: wire::Point,
        width: f32,
        brush: &Direct2dBrush,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            if !brush::point_is_finite(start)
                || !brush::point_is_finite(end)
                || !width.is_finite()
                || width < 0.0
            {
                return Err(D::InvalidArgument);
            }
            let count = recorder.next_draw_count()?;
            if width != 0.0 {
                let transform = recorder.state.description.transform;
                let paint = brush
                    .realize(&self.factory, transform, false)?
                    .append(&mut recorder.builder)?;
                let radius = width * 0.5;
                let bounds = Direct2dRect::new(
                    start.x.min(end.x) - radius,
                    start.y.min(end.y) - radius,
                    start.x.max(end.x) + radius,
                    start.y.max(end.y) + radius,
                )
                .transformed(transform)?;
                let primitive = wire::GeometryPrimitive {
                    kind: GEOMETRY_LINE,
                    flags: recorder.primitive_flags(),
                    p0: start,
                    p1: end,
                    stroke_thickness: width,
                    color: WHITE,
                    transform: wire_transform(transform),
                    ..Default::default()
                };
                recorder
                    .builder
                    .draw_geometry(&[primitive], &[paint], bounds, NO_INDEX)
                    .map_err(builder_error)?;
            }
            recorder.draw_count = count;
            Ok(())
        })
    }

    /// Fill a retained geometry using the current brush snapshot.
    pub fn fill_geometry(
        &self,
        geometry: &Direct2dGeometry,
        brush: &Direct2dBrush,
        opacity_brush: Option<&Direct2dBrush>,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            if !geometry.factory.same(&self.factory) {
                return Err(D::WrongFactory);
            }
            recorder.fill_geometry(&geometry.geometry, brush, opacity_brush, &self.factory)
        })
    }

    /// Stroke a directed line using the selected pen style.
    pub fn draw_line_styled(
        &self,
        start: wire::Point,
        end: wire::Point,
        width: f32,
        brush: &Direct2dBrush,
        style: &Direct2dStrokeStyle,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            let line = wire::PathSegment {
                p0: start,
                p1: end,
                kind: PATH_SEGMENT_LINE,
                ..Default::default()
            };
            let path =
                NativeRecordedPath::from_stroke(&[line], &[0], false).map_err(geometry_error)?;
            let shape = NativeDirect2dGeometry::from_path(path);
            recorder.stroke_geometry(&shape, width, brush, Some(style), &self.factory)
        })
    }

    /// Stroke a retained geometry using the selected pen style.
    pub fn draw_geometry(
        &self,
        geometry: &Direct2dGeometry,
        width: f32,
        brush: &Direct2dBrush,
        style: Option<&Direct2dStrokeStyle>,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            if !geometry.factory.same(&self.factory) {
                return Err(D::WrongFactory);
            }
            recorder.stroke_geometry(&geometry.geometry, width, brush, style, &self.factory)
        })
    }
}

impl Recorder {
    pub(super) fn primitive_flags(&self) -> u32 {
        if self.state.description.antialias == Direct2dAntialiasMode::Aliased {
            PRIMITIVE_FLAG_EDGE_ALIASED
        } else {
            0
        }
    }

    fn rectangle(
        &mut self,
        rectangle: Direct2dRect,
        width: Option<f32>,
        brush: &Direct2dBrush,
        factory: &Direct2dFactory,
    ) -> Direct2dResult<()> {
        let bounds = rectangle.bounds()?;
        let stroke = width.unwrap_or(0.0);
        if !stroke.is_finite() || stroke < 0.0 {
            return Err(D::InvalidArgument);
        }
        if width == Some(0.0) {
            self.draw_count = self.next_draw_count()?;
            return Ok(());
        }
        self.analytic(
            PRIMITIVE_RECTANGLE,
            bounds,
            rectangle,
            0.0,
            stroke,
            brush,
            factory,
        )
    }

    fn ellipse(
        &mut self,
        center: wire::Point,
        radii: [f32; 2],
        width: Option<f32>,
        brush: &Direct2dBrush,
        factory: &Direct2dFactory,
    ) -> Direct2dResult<()> {
        let stroke = width.unwrap_or(0.0);
        if !brush::point_is_finite(center)
            || radii.into_iter().any(|r| !r.is_finite() || r < 0.0)
            || !stroke.is_finite()
            || stroke < 0.0
            || width == Some(0.0)
        {
            return Err(D::InvalidArgument);
        }
        let bounds = wire::ImageRect {
            x: center.x - radii[0],
            y: center.y - radii[1],
            width: radii[0] * 2.0,
            height: radii[1] * 2.0,
        };
        let local = Direct2dRect::new(
            bounds.x,
            bounds.y,
            bounds.x + bounds.width,
            bounds.y + bounds.height,
        );
        self.analytic(
            PRIMITIVE_ELLIPSE,
            bounds,
            local,
            0.0,
            stroke,
            brush,
            factory,
        )
    }

    #[allow(clippy::too_many_arguments)]
    fn analytic(
        &mut self,
        kind: u32,
        bounds: wire::ImageRect,
        local: Direct2dRect,
        corner_radius: f32,
        stroke: f32,
        brush: &Direct2dBrush,
        factory: &Direct2dFactory,
    ) -> Direct2dResult<()> {
        let count = self.next_draw_count()?;
        let state = self.state.description;
        let paint = brush
            .realize(factory, state.transform, true)?
            .append(&mut self.builder)?;
        let radius = stroke * 0.5;
        let target = Direct2dRect::new(
            local.left - radius,
            local.top - radius,
            local.right + radius,
            local.bottom + radius,
        )
        .transformed(state.transform)?;
        let primitive = wire::AnalyticPrimitive {
            kind,
            flags: self.primitive_flags(),
            x: bounds.x,
            y: bounds.y,
            width: bounds.width,
            height: bounds.height,
            corner_radius,
            stroke_thickness: stroke,
            color: WHITE,
            transform: wire_transform(state.transform),
        };
        self.builder
            .draw_analytic(&[primitive], &[paint], target, NO_INDEX)
            .map_err(builder_error)?;
        self.draw_count = count;
        Ok(())
    }

    pub(super) fn fill_geometry(
        &mut self,
        shape: &NativeDirect2dGeometry,
        brush: &Direct2dBrush,
        opacity_brush: Option<&Direct2dBrush>,
        factory: &Direct2dFactory,
    ) -> Direct2dResult<()> {
        if !brush.factory().same(factory) {
            return Err(D::WrongFactory);
        }
        let state = self.state.description;
        let Some(geometry) = capture_geometry(shape, state.transform)? else {
            return Ok(());
        };
        let paint = brush
            .realize(factory, state.transform, false)?
            .append(&mut self.builder)?;
        let state_index = if let Some(brush) = opacity_brush {
            let Some(mask) = brush.opacity_mask(factory, geometry.local_edges, state.transform)?
            else {
                return Ok(());
            };
            let mask = self
                .builder
                .add_brush_mask(mask.mask, &mask.paint.stops)
                .map_err(builder_error)?;
            mask_state(&mut self.builder, mask)?
        } else {
            NO_INDEX
        };
        self.append_filled_geometry(
            geometry,
            paint,
            state_index,
            state.transform,
            state.antialias,
        )
    }

    pub(super) fn append_filled_geometry(
        &mut self,
        mut geometry: CapturedGeometry,
        paint: u32,
        state_index: u32,
        world: Affine,
        antialias: Direct2dAntialiasMode,
    ) -> Direct2dResult<()> {
        let count = self.next_draw_count()?;
        let [a, b, c, d, _, _] = world.0.map(f64::from);
        let (transform, bounds) = if world != Affine::IDENTITY && a * d - b * c != 0.0 {
            geometry.project(world)?;
            (Affine::IDENTITY, geometry.target_edges)
        } else {
            (world, geometry.local_edges)
        };
        let path = geometry.path_fill(transform, bounds, antialias);
        self.builder
            .draw_paths(
                &[path],
                &geometry.segments,
                &[paint],
                geometry.target,
                state_index,
                &[],
            )
            .map_err(builder_error)?;
        self.draw_count = count;
        Ok(())
    }

    pub(super) fn stroke_geometry(
        &mut self,
        geometry: &NativeDirect2dGeometry,
        width: f32,
        brush: &Direct2dBrush,
        style: Option<&Direct2dStrokeStyle>,
        factory: &Direct2dFactory,
    ) -> Direct2dResult<()> {
        if !width.is_finite() || width < 0.0 {
            return Err(D::InvalidArgument);
        }
        if !brush.factory().same(factory) || style.is_some_and(|style| !style.factory.same(factory))
        {
            return Err(D::WrongFactory);
        }
        let state = self.state.description;
        let stroke = geometry
            .compile_retained_stroke(
                width,
                style.map(Direct2dStrokeStyle::style),
                wire_transform(state.transform),
                self.dpi,
                state.antialias == Direct2dAntialiasMode::Aliased,
            )
            .map_err(capture_error)?;
        if matches!(stroke, NativeRetainedStroke::Empty) {
            return Ok(());
        }
        let count = self.next_draw_count()?;
        let paint = brush
            .realize(factory, state.transform, false)?
            .append(&mut self.builder)?;
        match stroke {
            NativeRetainedStroke::Empty => return Ok(()),
            NativeRetainedStroke::Polylines {
                strokes,
                points,
                dash_intervals,
                bounds,
            } => {
                let brushes = repeated_brush(paint, strokes.len())?;
                self.builder
                    .draw_strokes(
                        &strokes,
                        &points,
                        &dash_intervals,
                        &brushes,
                        bounds,
                        NO_INDEX,
                    )
                    .map_err(builder_error)?;
            }
            NativeRetainedStroke::Primitives { primitives, bounds } => {
                let brushes = repeated_brush(paint, primitives.len())?;
                self.builder
                    .draw_geometry(&primitives, &brushes, bounds, NO_INDEX)
                    .map_err(builder_error)?;
            }
            NativeRetainedStroke::WidenedFill {
                fill,
                bounds,
                edges,
            } => {
                let path = wire::PathFill {
                    segment_count: fill.segments().len() as u64,
                    min_x: edges.left,
                    min_y: edges.top,
                    max_x: edges.right,
                    max_y: edges.bottom,
                    color: WHITE,
                    transform: NativeSceneBuilder::identity_transform(),
                    fill_rule: fill.fill_rule(),
                    sample_grid: sample_grid(state.antialias),
                    ..Default::default()
                };
                self.builder
                    .draw_paths(&[path], fill.segments(), &[paint], bounds, NO_INDEX, &[])
                    .map_err(builder_error)?;
            }
        }
        self.draw_count = count;
        Ok(())
    }
}

fn repeated_brush(paint: u32, length: usize) -> Direct2dResult<Vec<u32>> {
    let mut brushes = Vec::new();
    brushes
        .try_reserve_exact(length)
        .map_err(|_| D::OutOfMemory)?;
    brushes.resize(length, paint);
    Ok(brushes)
}

pub(super) fn mask_state(builder: &mut NativeSceneBuilder, mask: u32) -> Direct2dResult<u32> {
    let mut state = NativeSceneBuilder::identity_state();
    state.flags = SCENE_STATE_MASK;
    state.mask_resource_index = mask;
    builder.add_state(state).map_err(builder_error)
}
