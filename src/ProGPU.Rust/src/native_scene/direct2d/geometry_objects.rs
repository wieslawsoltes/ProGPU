//! Factory-owned portable paths, transformed sources and geometry groups.
use super::{drawing::geometry_error, *};
use crate::native_geometry::{
    NativeDirect2dGeometry, NativeEndpointArc, NativeFillMode, NativeGeometryRect, NativePathEdge,
    NativePathGeometrySink, NativePathRecorder, NativePathRecordingError, NativeRecordedPath,
    NativeSimplifiedGeometrySink,
};
use std::sync::OnceLock;

const SOURCE_CHAIN_LIMIT: usize = 64;

/// An original factory path that opens once and publishes on a successful close.
#[derive(Clone, Debug)]
pub struct Direct2dPathGeometry {
    factory: Direct2dFactory,
    phase: Arc<Mutex<PathPhase>>,
}

#[derive(Debug)]
enum PathPhase {
    Fresh,
    Open,
    Failed,
    Closed(Direct2dGeometry),
}

impl Direct2dPathGeometry {
    /// Borrow the factory associated with this path geometry.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    /// The exclusive sink retains this same path even after the caller
    /// releases its geometry handle.
    pub fn open(&self) -> Direct2dResult<Direct2dPathSink> {
        let mut phase = locked(&self.phase)?;
        if !matches!(*phase, PathPhase::Fresh) {
            return Err(D::WrongState);
        }
        let sink = Direct2dPathSink {
            owner: self.clone(),
            writer: Some(NativePathRecorder::new()),
        };
        *phase = PathPhase::Open;
        Ok(sink)
    }

    /// A clone of the actual completed source for native geometry queries,
    /// paint and layer masks.
    pub fn snapshot(&self) -> Direct2dResult<Direct2dGeometry> {
        match &*locked(&self.phase)? {
            PathPhase::Closed(geometry) => Ok(geometry.clone()),
            _ => Err(D::WrongState),
        }
    }

    /// Return the number of segments in the published path.
    pub fn segment_count(&self) -> Direct2dResult<u32> {
        self.with_recorded(NativeRecordedPath::segment_count)
    }

    /// Return the number of figures in the published path.
    pub fn figure_count(&self) -> Direct2dResult<u32> {
        let count = self.with_recorded(|path| path.geometry().figure_count())?;
        u32::try_from(count).map_err(|_| D::OutOfMemory)
    }

    /// Stream original flags, figures and raw endpoint arcs outside the
    /// owner lock. The receiving sink retains its own close operation.
    pub fn stream_into(&self, sink: &mut impl NativePathGeometrySink) -> Direct2dResult<()> {
        self.with_recorded(|path| path.stream_into(sink))
    }

    fn with_recorded<T>(&self, action: impl FnOnce(&NativeRecordedPath) -> T) -> Direct2dResult<T> {
        let shape = self.snapshot()?;
        let path = shape.geometry().as_recorded_path().ok_or(D::Failure)?;
        Ok(action(path))
    }
}

/// One exclusive original path writer. Drop retires an unfinished recording.
pub struct Direct2dPathSink {
    owner: Direct2dPathGeometry,
    writer: Option<NativePathRecorder>,
}

impl Direct2dPathSink {
    /// Set the fill mode for the path being recorded.
    pub fn set_fill_mode(&mut self, mode: NativeFillMode) -> Direct2dResult<()> {
        self.write(|writer| writer.set_fill_mode(mode))
    }

    /// Set the original source flags for subsequent edges.
    pub fn set_segment_flags(&mut self, flags: u32) -> Direct2dResult<()> {
        self.write(|writer| writer.set_segment_flags(flags))
    }

    /// Begin a figure with a source start point and fill selection.
    pub fn begin_figure(&mut self, start: wire::Point, filled: bool) -> Direct2dResult<()> {
        self.write(|writer| writer.begin_figure(start, filled))
    }

    /// Append source path edges in their supplied order.
    pub fn add_edges(&mut self, edges: &[NativePathEdge]) -> Direct2dResult<()> {
        self.write(|writer| writer.add_edges(edges))
    }

    /// End the figure with the supplied closure selection.
    pub fn end_figure(&mut self, closed: bool) -> Direct2dResult<()> {
        self.write(|writer| writer.end_figure(closed))
    }

    /// The first recorder failure owns the close result. Only a complete
    /// immutable path is published to the original geometry handle.
    pub fn close(&mut self) -> Direct2dResult<()> {
        let writer = self.writer.take().ok_or(D::WrongState)?;
        let result = writer.finish().map_err(recording_error);
        let mut phase = locked(&self.owner.phase)?;
        match result {
            Ok(path) => {
                *phase = PathPhase::Closed(
                    self.owner
                        .factory
                        .own_geometry(NativeDirect2dGeometry::from_path(path)),
                );
                Ok(())
            }
            Err(error) => {
                *phase = PathPhase::Failed;
                Err(error)
            }
        }
    }

    fn write(
        &mut self,
        action: impl FnOnce(&mut NativePathRecorder) -> Result<(), NativePathRecordingError>,
    ) -> Direct2dResult<()> {
        action(self.writer.as_mut().ok_or(D::WrongState)?).map_err(recording_error)
    }
}

impl Drop for Direct2dPathSink {
    fn drop(&mut self) {
        if self.writer.is_some() {
            let mut phase = self
                .owner
                .phase
                .lock()
                .unwrap_or_else(std::sync::PoisonError::into_inner);
            *phase = PathPhase::Failed;
        }
    }
}

impl NativeSimplifiedGeometrySink for Direct2dPathSink {
    fn set_fill_mode(&mut self, mode: NativeFillMode) {
        let _ = Direct2dPathSink::set_fill_mode(self, mode);
    }

    fn set_segment_flags(&mut self, flags: u32) {
        let _ = Direct2dPathSink::set_segment_flags(self, flags);
    }

    fn begin_figure(&mut self, start: wire::Point, filled: bool) {
        let _ = Direct2dPathSink::begin_figure(self, start, filled);
    }

    fn add_lines(&mut self, points: &[wire::Point]) {
        if points.is_empty() {
            let _ = self.add_edges(&[]);
        }
        for &point in points {
            if self.add_edges(&[NativePathEdge::Line(point)]).is_err() {
                break;
            }
        }
    }

    fn add_cubics(&mut self, curves: &[[wire::Point; 3]]) {
        if curves.is_empty() {
            let _ = self.add_edges(&[]);
        }
        for &[a, b, end] in curves {
            if self
                .add_edges(&[NativePathEdge::Cubic {
                    controls: [a, b],
                    end,
                }])
                .is_err()
            {
                break;
            }
        }
    }

    fn end_figure(&mut self, closed: bool) {
        let _ = Direct2dPathSink::end_figure(self, closed);
    }
}

impl NativePathGeometrySink for Direct2dPathSink {
    fn add_quadratic(&mut self, control: wire::Point, end: wire::Point) {
        let _ = self.add_edges(&[NativePathEdge::Quadratic { control, end }]);
    }

    fn add_arc(&mut self, arc: NativeEndpointArc) {
        let _ = self.add_edges(&[NativePathEdge::Arc(arc)]);
    }
}

/// A retained factory geometry, including the original live path and
/// transformed source edges. Drawing resolves the exact closed generation.
#[derive(Clone, Debug)]
pub struct Direct2dGeometrySource {
    factory: Direct2dFactory,
    object: Arc<GeometryObject>,
}

#[derive(Debug)]
enum GeometryObject {
    Shape(Direct2dGeometry),
    Path(Direct2dPathGeometry),
    Transformed {
        source: Direct2dGeometrySource,
        transform: Affine,
        snapshot: OnceLock<Direct2dGeometry>,
    },
    Group {
        fill: NativeFillMode,
        sources: Vec<Direct2dGeometrySource>,
        snapshot: Direct2dGeometry,
    },
}

impl From<Direct2dGeometry> for Direct2dGeometrySource {
    fn from(geometry: Direct2dGeometry) -> Self {
        Self {
            factory: geometry.factory().clone(),
            object: Arc::new(GeometryObject::Shape(geometry)),
        }
    }
}
impl From<&Direct2dGeometry> for Direct2dGeometrySource {
    fn from(geometry: &Direct2dGeometry) -> Self {
        geometry.clone().into()
    }
}
impl From<Direct2dPathGeometry> for Direct2dGeometrySource {
    fn from(path: Direct2dPathGeometry) -> Self {
        Self {
            factory: path.factory().clone(),
            object: Arc::new(GeometryObject::Path(path)),
        }
    }
}
impl From<&Direct2dPathGeometry> for Direct2dGeometrySource {
    fn from(path: &Direct2dPathGeometry) -> Self {
        path.clone().into()
    }
}
impl From<&Direct2dGeometrySource> for Direct2dGeometrySource {
    fn from(source: &Direct2dGeometrySource) -> Self {
        source.clone()
    }
}

impl Direct2dGeometrySource {
    /// Borrow the factory associated with this geometry object.
    pub fn factory(&self) -> &Direct2dFactory {
        &self.factory
    }

    /// Borrow the original child and intrinsic transform, when present.
    pub fn transformed_source(&self) -> Option<(&Self, Affine)> {
        match &*self.object {
            GeometryObject::Transformed {
                source, transform, ..
            } => Some((source, *transform)),
            _ => None,
        }
    }

    /// Borrow the original ordered group children and fill mode, when present.
    pub fn group_sources(&self) -> Option<(NativeFillMode, &[Self])> {
        match &*self.object {
            GeometryObject::Group { fill, sources, .. } => Some((*fill, sources)),
            _ => None,
        }
    }

    /// Copy the selected group source prefix in original order.
    pub fn copy_group_sources(&self, output: &mut [Option<Self>]) -> Direct2dResult<usize> {
        let (_, sources) = self.group_sources().ok_or(D::NoInterface)?;
        let count = output.len().min(sources.len());
        for (destination, source) in output.iter_mut().zip(sources) {
            *destination = Some(source.clone());
        }
        Ok(count)
    }

    /// Acquire immutable geometry for the current closed source generation.
    pub fn snapshot(&self) -> Direct2dResult<Direct2dGeometry> {
        // Deferred transforms may reference an unfinished path. Traverse the
        // actual chain and publish cached immutable wrappers only on success.
        let mut chain = Vec::new();
        let mut current = self;
        let mut geometry = loop {
            match &*current.object {
                GeometryObject::Shape(geometry)
                | GeometryObject::Group {
                    snapshot: geometry, ..
                } => break geometry.clone(),
                GeometryObject::Path(path) => break path.snapshot()?,
                GeometryObject::Transformed {
                    source,
                    transform,
                    snapshot,
                } => {
                    if let Some(geometry) = snapshot.get() {
                        break geometry.clone();
                    }
                    chain.try_reserve(1).map_err(|_| D::OutOfMemory)?;
                    chain.push((transform, snapshot));
                    current = source;
                }
            }
        };
        for (transform, snapshot) in chain.into_iter().rev() {
            geometry = if let Some(cached) = snapshot.get() {
                cached.clone()
            } else {
                let transformed = NativeDirect2dGeometry::transformed(
                    geometry.geometry().clone(),
                    wire_transform(*transform),
                )
                .map_err(geometry_error)?;
                let candidate = self.factory.own_geometry(transformed);
                snapshot.get_or_init(|| candidate).clone()
            };
        }
        Ok(geometry)
    }

    fn group_source_supported(&self) -> bool {
        let mut current = self;
        for depth in 0..SOURCE_CHAIN_LIMIT {
            match &*current.object {
                GeometryObject::Transformed { source, .. } => current = source,
                GeometryObject::Shape(geometry) => {
                    let mut native = geometry.geometry();
                    for _ in depth..SOURCE_CHAIN_LIMIT {
                        let Some((source, _)) = native.transform_source() else {
                            return true;
                        };
                        native = source;
                    }
                    return false;
                }
                GeometryObject::Path(_) | GeometryObject::Group { .. } => return true,
            }
        }
        false
    }
}

impl Direct2dFactory {
    /// Allocate an empty path geometry that can be opened for recording.
    pub fn create_path_geometry(&self) -> Direct2dPathGeometry {
        Direct2dPathGeometry {
            factory: self.clone(),
            phase: Arc::new(Mutex::new(PathPhase::Fresh)),
        }
    }

    /// Create an owned geometry from the original rectangle edges.
    pub fn create_rectangle_geometry(
        &self,
        rect: Direct2dRect,
    ) -> Direct2dResult<Direct2dGeometry> {
        let geometry =
            NativeDirect2dGeometry::rectangle(geometry_rect(rect)).map_err(geometry_error)?;
        Ok(self.own_geometry(geometry))
    }

    /// Create an owned rounded rectangle from its source edges and radii.
    pub fn create_rounded_rectangle_geometry(
        &self,
        rect: Direct2dRect,
        radii: [f32; 2],
    ) -> Direct2dResult<Direct2dGeometry> {
        let geometry = NativeDirect2dGeometry::rounded_rectangle(geometry_rect(rect), radii)
            .map_err(geometry_error)?;
        Ok(self.own_geometry(geometry))
    }

    /// Create an owned ellipse from its center and axis radii.
    pub fn create_ellipse_geometry(
        &self,
        center: wire::Point,
        radii: [f32; 2],
    ) -> Direct2dResult<Direct2dGeometry> {
        let geometry = NativeDirect2dGeometry::ellipse(center, radii).map_err(geometry_error)?;
        Ok(self.own_geometry(geometry))
    }

    /// Create a transformed geometry that retains the original child.
    pub fn create_transformed_geometry(
        &self,
        source: impl Into<Direct2dGeometrySource>,
        transform: Affine,
    ) -> Direct2dResult<Direct2dGeometrySource> {
        if !finite_transform(transform) {
            return Err(D::InvalidArgument);
        }
        let source = source.into();
        if !self.same(source.factory()) {
            return Err(D::WrongFactory);
        }
        Ok(Direct2dGeometrySource {
            factory: self.clone(),
            object: Arc::new(GeometryObject::Transformed {
                source,
                transform,
                snapshot: OnceLock::new(),
            }),
        })
    }

    /// Create a geometry group that owns the ordered children and fill selection.
    pub fn create_geometry_group(
        &self,
        fill: NativeFillMode,
        sources: &[Direct2dGeometrySource],
    ) -> Direct2dResult<Direct2dGeometrySource> {
        if sources.len() > u32::MAX as usize {
            return Err(D::InvalidArgument);
        }
        for source in sources {
            if !self.same(source.factory()) {
                return Err(D::WrongFactory);
            }
            if !source.group_source_supported() {
                return Err(D::NotImplemented);
            }
        }

        let mut native = Vec::new();
        native
            .try_reserve_exact(sources.len())
            .map_err(|_| D::OutOfMemory)?;
        for source in sources {
            native.push(source.snapshot()?.geometry().clone());
        }
        let geometry = NativeDirect2dGeometry::group(fill, &native).map_err(geometry_error)?;
        let mut retained = Vec::new();
        retained
            .try_reserve_exact(sources.len())
            .map_err(|_| D::OutOfMemory)?;
        retained.extend_from_slice(sources);
        Ok(Direct2dGeometrySource {
            factory: self.clone(),
            object: Arc::new(GeometryObject::Group {
                fill,
                sources: retained,
                snapshot: self.own_geometry(geometry),
            }),
        })
    }
}

impl Direct2dRenderTarget {
    /// Acquire and fill the source geometry using the current brush snapshot.
    pub fn fill_geometry_source(
        &self,
        source: &Direct2dGeometrySource,
        brush: &Direct2dBrush,
        opacity_brush: Option<&Direct2dBrush>,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            if !self.factory.same(source.factory()) || !self.factory.same(brush.factory()) {
                return Err(D::WrongFactory);
            }
            let geometry = source.snapshot()?;
            recorder.fill_geometry(geometry.geometry(), brush, opacity_brush, &self.factory)
        })
    }

    /// Acquire and stroke the source geometry using the selected pen style.
    pub fn draw_geometry_source(
        &self,
        source: &Direct2dGeometrySource,
        width: f32,
        brush: &Direct2dBrush,
        style: Option<&Direct2dStrokeStyle>,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            if !width.is_finite() || width < 0.0 {
                return Err(D::InvalidArgument);
            }
            if !self.factory.same(source.factory())
                || !self.factory.same(brush.factory())
                || style.is_some_and(|style| !self.factory.same(style.factory()))
            {
                return Err(D::WrongFactory);
            }
            let hairline =
                style.is_some_and(|style| style.style().properties().transform_type == 2);
            if width == 0.0 && !hairline {
                return Ok(());
            }
            if hairline && recorder.dpi[0] != recorder.dpi[1] {
                return Err(D::NotImplemented);
            }
            let geometry = source.snapshot()?;
            recorder.stroke_geometry(geometry.geometry(), width, brush, style, &self.factory)
        })
    }

    /// Use a live source as the geometric mask in the original layer frame.
    pub fn push_layer_with_geometry_source(
        &self,
        parameters: Direct2dLayerParameters<'_>,
        source: &Direct2dGeometrySource,
        layer: Option<&Direct2dLayer>,
    ) -> Direct2dResult<()> {
        self.draw(|recorder| {
            if parameters.geometric_mask.is_some() {
                return Err(D::InvalidArgument);
            }
            if !self.factory.same(source.factory()) {
                return Err(D::WrongFactory);
            }
            let geometry = source.snapshot()?;
            let parameters = Direct2dLayerParameters {
                geometric_mask: Some(&geometry),
                ..parameters
            };
            recorder.push_source_layer(parameters, layer, &self.factory, None)
        })
    }
}

fn geometry_rect(rectangle: Direct2dRect) -> NativeGeometryRect {
    NativeGeometryRect::new(
        rectangle.left,
        rectangle.top,
        rectangle.right,
        rectangle.bottom,
    )
}

fn recording_error(error: NativePathRecordingError) -> Direct2dError {
    match error {
        NativePathRecordingError::WrongState => D::WrongState,
        NativePathRecordingError::Geometry(error) => geometry_error(error),
    }
}
