//! Owned portable Direct2D geometry objects and original dispatch.
use super::curved::{Ellipse, RoundedRectangle};
use super::{
    Affine2d, E, NativeFillMode, NativeGeometryRect, NativeGeometryRelation, NativePathRecorder,
    NativePathRecordingError, NativePathSimplification, NativeRecordedPath,
    NativeSimplifiedGeometrySink, NativeStrokeStyle, Point, World, arrangement, finite,
    replay_contours, tolerance_sq,
};
use super::{rectangle, rectangle_boolean};
use crate::native_geometry::query::polygon;
use std::sync::Arc;

const DEFAULT_TOLERANCE: f32 = 0.25;

#[derive(Debug)]
enum Geometry {
    Path(NativeRecordedPath),
    Rectangle(NativeGeometryRect),
    Ellipse(Ellipse, NativeRecordedPath),
    Rounded(RoundedRectangle, NativeRecordedPath),
    Group {
        fill: NativeFillMode,
        sources: Vec<NativeDirect2dGeometry>,
        path: NativeRecordedPath,
    },
    Transformed {
        source: NativeDirect2dGeometry,
        intrinsic: Affine2d,
    },
}

/// Shared immutable portable Direct2D geometry and its source ownership.
#[derive(Clone, Debug)]
pub struct NativeDirect2dGeometry(Arc<Geometry>);

impl NativeDirect2dGeometry {
    /// Retain the immutable native path generation.
    pub fn from_path(path: NativeRecordedPath) -> Self {
        Self(Arc::new(Geometry::Path(path)))
    }

    /// Retain the original ordered rectangle edges.
    pub fn rectangle(rectangle: NativeGeometryRect) -> Result<Self, E> {
        if !rectangle::valid(rectangle) {
            return Err(E::InvalidArgument);
        }
        Ok(Self(Arc::new(Geometry::Rectangle(rectangle))))
    }

    /// Record the source ellipse's four original cubic quarters.
    pub fn ellipse(center: Point, radii: [f32; 2]) -> Result<Self, E> {
        let ellipse = Ellipse { center, radii };
        let path = ellipse.path()?;
        Ok(Self(Arc::new(Geometry::Ellipse(ellipse, path))))
    }

    /// Record the original rounded rectangle, retaining its raw radii.
    pub fn rounded_rectangle(rect: NativeGeometryRect, radii: [f32; 2]) -> Result<Self, E> {
        let value = RoundedRectangle { rect, radii };
        let path = value.path()?;
        Ok(Self(Arc::new(Geometry::Rounded(value, path))))
    }

    /// Retain a source and original intrinsic transform as one geometry.
    pub fn transformed(source: Self, intrinsic: Affine2d) -> Result<Self, E> {
        World::new(Some(intrinsic))?;
        Ok(Self(Arc::new(Geometry::Transformed { source, intrinsic })))
    }

    /// Collect child figures and flags into a path with the selected group fill.
    pub fn group(fill: NativeFillMode, sources: &[Self]) -> Result<Self, E> {
        if sources.len() > u32::MAX as usize {
            return Err(E::InvalidArgument);
        }
        for source in sources {
            if !source.group_source_supported() {
                return Err(E::Unsupported);
            }
        }
        let mut owned = Vec::new();
        owned
            .try_reserve_exact(sources.len())
            .map_err(|_| E::OutOfMemory)?;
        owned.extend_from_slice(sources);
        let mut path = NativePathRecorder::new();
        path.set_fill_mode(fill).map_err(geometry_error)?;
        for source in &owned {
            let mut sink = GroupSink(&mut path);
            source.simplify_into(
                NativePathSimplification::CubicsAndLines,
                DEFAULT_TOLERANCE,
                None,
                &mut sink,
            )?;
        }
        let path = path.finish().map_err(geometry_error)?;
        Ok(Self(Arc::new(Geometry::Group {
            fill,
            sources: owned,
            path,
        })))
    }

    /// Inspect the source edges when this object is a rectangle.
    pub fn rectangle_source(&self) -> Option<NativeGeometryRect> {
        match self.0.as_ref() {
            Geometry::Rectangle(rect) => Some(*rect),
            _ => None,
        }
    }

    /// Inspect the center and radii when this object is an ellipse.
    pub fn ellipse_source(&self) -> Option<(Point, [f32; 2])> {
        match self.0.as_ref() {
            Geometry::Ellipse(value, _) => Some((value.center, value.radii)),
            _ => None,
        }
    }

    /// Inspect the source edges and radii when this object is a rounded rectangle.
    pub fn rounded_rectangle_source(&self) -> Option<(NativeGeometryRect, [f32; 2])> {
        match self.0.as_ref() {
            Geometry::Rounded(value, _) => Some((value.rect, value.radii)),
            _ => None,
        }
    }

    /// Borrow the original child and intrinsic transform of a transformed geometry.
    pub fn transform_source(&self) -> Option<(&Self, Affine2d)> {
        match self.0.as_ref() {
            Geometry::Transformed { source, intrinsic } => Some((source, *intrinsic)),
            _ => None,
        }
    }

    /// Borrow the children in source order along with the group fill rule.
    pub fn group_sources(&self) -> Option<(NativeFillMode, &[Self])> {
        match self.0.as_ref() {
            Geometry::Group { fill, sources, .. } => Some((*fill, sources)),
            _ => None,
        }
    }

    /// Borrow the actual recording for path-backed geometry.
    pub fn as_recorded_path(&self) -> Option<&NativeRecordedPath> {
        self.0.as_ref().recorded_path()
    }

    /// Obtain the original recording or its cubics-and-lines geometry materialization.
    pub fn to_recorded_path(&self) -> Result<NativeRecordedPath, E> {
        if let Some(path) = self.as_recorded_path() {
            return Ok(path.clone());
        }
        self.simplify(
            NativePathSimplification::CubicsAndLines,
            DEFAULT_TOLERANCE,
            None,
        )
        .map_err(geometry_error)
    }

    /// Return the geometry bounds after the optional caller transform.
    pub fn get_bounds(&self, world: Option<Affine2d>) -> Result<NativeGeometryRect, E> {
        let (geometry, world) = self.resolve(world)?;
        match geometry {
            Geometry::Rectangle(rect) => rectangle::bounds(*rect, world),
            _ => geometry.path().get_bounds(world),
        }
    }

    /// Test whether the transformed fill includes the point at the requested tolerance.
    pub fn fill_contains(
        &self,
        point: Point,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<bool, E> {
        let (geometry, world) = self.resolve(world)?;
        match geometry {
            Geometry::Rectangle(rect) => rectangle::fill_contains(*rect, point, tolerance, world),
            Geometry::Ellipse(value, _) => value.fill_contains(point, tolerance, world),
            Geometry::Rounded(value, _) => value.fill_contains(point, tolerance, world),
            _ => geometry.path().fill_contains(point, tolerance, world),
        }
    }

    /// Measure the filled area under the requested transform and tolerance.
    pub fn compute_area(&self, tolerance: f32, world: Option<Affine2d>) -> Result<f32, E> {
        let (geometry, world) = self.resolve(world)?;
        match geometry {
            Geometry::Rectangle(rect) => rectangle::area(*rect, tolerance, world),
            _ => geometry.path().compute_area(tolerance, world),
        }
    }

    /// Measure the boundary length after the optional transform.
    pub fn compute_length(&self, tolerance: f32, world: Option<Affine2d>) -> Result<f32, E> {
        let (geometry, world) = self.resolve(world)?;
        match geometry {
            Geometry::Rectangle(rect) => rectangle::length(*rect, tolerance, world),
            _ => geometry.path().compute_length(tolerance, world),
        }
    }

    /// Find the position and unit tangent at the requested boundary length.
    pub fn compute_point_at_length(
        &self,
        length: f32,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<(Point, Point), E> {
        let (geometry, world) = self.resolve(world)?;
        match geometry {
            Geometry::Rectangle(rect) => {
                rectangle::point_at_length(*rect, length, tolerance, world)
            }
            _ => geometry
                .path()
                .compute_point_at_length(length, tolerance, world),
        }
    }

    /// Stream the simplified source edges and fill rule to the sink.
    pub fn simplify_into(
        &self,
        option: NativePathSimplification,
        tolerance: f32,
        world: Option<Affine2d>,
        sink: &mut impl NativeSimplifiedGeometrySink,
    ) -> Result<(), E> {
        let (geometry, world) = self.resolve(world)?;
        match geometry {
            Geometry::Rectangle(rect) => rectangle::simplify_into(*rect, tolerance, world, sink),
            _ => geometry
                .path()
                .simplify_into(option, tolerance, world, sink),
        }
    }

    /// Return a recorded path containing the simplified source edges.
    pub fn simplify(
        &self,
        option: NativePathSimplification,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<NativeRecordedPath, NativePathRecordingError> {
        let mut sink = NativePathRecorder::new();
        self.simplify_into(option, tolerance, world, &mut sink)?;
        sink.finish()
    }

    /// Stream the outline of the filled region to the simplified geometry sink.
    pub fn outline_into(
        &self,
        tolerance: f32,
        world: Option<Affine2d>,
        sink: &mut impl NativeSimplifiedGeometrySink,
    ) -> Result<(), E> {
        let (geometry, world) = self.resolve(world)?;
        match geometry {
            Geometry::Rectangle(rect) => rectangle::outline_into(*rect, tolerance, world, sink),
            _ => geometry.path().outline_into(tolerance, world, sink),
        }
    }

    /// Return a recorded path containing the outline of the filled region.
    pub fn outline(
        &self,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<NativeRecordedPath, NativePathRecordingError> {
        let mut sink = NativePathRecorder::new();
        self.outline_into(tolerance, world, &mut sink)?;
        sink.finish()
    }

    /// Produce triangles covering the transformed fill at the requested tolerance.
    pub fn tessellate(
        &self,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<Vec<[Point; 3]>, E> {
        let (geometry, world) = self.resolve(world)?;
        match geometry {
            Geometry::Rectangle(rect) => {
                let triangles = rectangle::tessellate(*rect, tolerance, world)?;
                let mut output = Vec::new();
                output
                    .try_reserve_exact(triangles.len())
                    .map_err(|_| E::OutOfMemory)?;
                output.extend(triangles);
                Ok(output)
            }
            _ => geometry.path().tessellate(tolerance, world),
        }
    }

    /// Stream the fill tessellation triangles to the sink in producer order.
    pub fn tessellate_into(
        &self,
        tolerance: f32,
        world: Option<Affine2d>,
        destination: &mut [[Point; 3]],
    ) -> Result<usize, E> {
        let (geometry, world) = self.resolve(world)?;
        match geometry {
            Geometry::Rectangle(rect) => {
                let triangles = rectangle::tessellate(*rect, tolerance, world)?;
                let count = triangles.len().min(destination.len());
                destination[..count].copy_from_slice(&triangles[..count]);
                if count < triangles.len() {
                    return Err(E::InsufficientBuffer {
                        required: triangles.len(),
                    });
                }
                Ok(count)
            }
            _ => geometry
                .path()
                .tessellate_into(tolerance, world, destination),
        }
    }

    /// Compute the bounds of the expanded pen in the optional world frame.
    pub fn get_widened_bounds(
        &self,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<NativeGeometryRect, E> {
        match self.stroke_geometry(width, style, tolerance, world)? {
            StrokeGeometry::Path(path) => path.get_widened_bounds(width, style, tolerance, world),
            StrokeGeometry::Lowered(path) => {
                path.get_widened_bounds(width, style, tolerance, world)
            }
            StrokeGeometry::Rectangle(rect, _) => {
                rectangle::widened_bounds(rect, width, style, tolerance, world)
            }
        }
    }

    /// Test whether the expanded pen covers a point in the optional world frame.
    pub fn stroke_contains_point(
        &self,
        point: Point,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<bool, E> {
        if !finite(point) {
            return Err(E::InvalidArgument);
        }
        match self.stroke_geometry(width, style, tolerance, world)? {
            StrokeGeometry::Path(path) => {
                path.stroke_contains_point(point, width, style, tolerance, world)
            }
            StrokeGeometry::Lowered(path) => {
                path.stroke_contains_point(point, width, style, tolerance, world)
            }
            StrokeGeometry::Rectangle(rect, _) => {
                rectangle::stroke_contains(rect, point, width, style, tolerance, world)
            }
        }
    }

    /// Stream the expanded pen outline to the sink at the requested tolerance.
    pub fn widen_into(
        &self,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        tolerance: f32,
        world: Option<Affine2d>,
        sink: &mut impl NativeSimplifiedGeometrySink,
    ) -> Result<(), E> {
        match self.stroke_geometry(width, style, tolerance, world)? {
            StrokeGeometry::Path(path) => path.widen_into(width, style, tolerance, world, sink),
            StrokeGeometry::Lowered(path) => path.widen_into(width, style, tolerance, world, sink),
            StrokeGeometry::Rectangle(rect, RectangleFrame::Direct) => {
                rectangle::widen_into(rect, width, style, tolerance, world, sink)
            }
            StrokeGeometry::Rectangle(rect, RectangleFrame::PositiveDiagonal)
                if style.is_none() =>
            {
                rectangle::widen_transformed_default(rect, width, tolerance, world, sink)
            }
            StrokeGeometry::Rectangle(_, _) => Err(E::Unsupported),
        }
    }

    /// Return the expanded pen outline as a recorded path.
    pub fn widen(
        &self,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<NativeRecordedPath, NativePathRecordingError> {
        let mut sink = NativePathRecorder::new();
        self.widen_into(width, style, tolerance, world, &mut sink)?;
        sink.finish()
    }

    /// Compare the filled region to a second geometry in its supplied frame.
    pub fn compare(
        &self,
        candidate: &Self,
        tolerance: f32,
        candidate_transform: Option<Affine2d>,
    ) -> Result<NativeGeometryRelation, E> {
        tolerance_sq(tolerance)?;
        World::new(candidate_transform)?;
        let path = match self.0.as_ref() {
            Geometry::Rectangle(rect) => {
                let first = rectangle::vertices(*rect, None)?;
                match compare_rectangles(first, candidate, candidate_transform) {
                    Err(E::Unsupported) => rectangle::stroke_path(rectangle::raw_vertices(*rect))?,
                    result => return result,
                }
            }
            Geometry::Transformed { source, intrinsic } => {
                let first = source.rectangle_vertices(Some(*intrinsic), 0)?;
                return compare_rectangles(first, candidate, candidate_transform);
            }
            other => other.path().clone(),
        };
        let first = self.collected_outline(Some(&path), tolerance, None)?;
        let second = candidate.collected_outline(None, tolerance, candidate_transform)?;
        if first.is_empty() || second.is_empty() {
            return Err(E::Unsupported);
        }
        arrangement::compare_contours(&first, &second)
    }

    /// Stream the requested Boolean combination of the two filled regions.
    pub fn combine_into(
        &self,
        candidate: &Self,
        mode: u32,
        tolerance: f32,
        candidate_transform: Option<Affine2d>,
        sink: &mut impl NativeSimplifiedGeometrySink,
    ) -> Result<(), E> {
        let mode = arrangement::Combination::new(mode)?;
        tolerance_sq(tolerance)?;
        World::new(candidate_transform)?;
        let path = match self.0.as_ref() {
            Geometry::Rectangle(rect) => {
                match try_rectangles(*rect, candidate, mode, candidate_transform, sink) {
                    Err(E::Unsupported) => {}
                    result => return result,
                }
                let first = rectangle::vertices(*rect, None)?;
                match combine_affine(first, candidate, mode, candidate_transform, sink) {
                    Err(E::Unsupported) => rectangle::stroke_path(rectangle::raw_vertices(*rect))?,
                    result => return result,
                }
            }
            Geometry::Transformed { source, intrinsic } => {
                match self.transformed_rectangle() {
                    Ok((rect, _)) => {
                        match try_rectangles(rect, candidate, mode, candidate_transform, sink) {
                            Err(E::Unsupported) => {}
                            result => return result,
                        }
                    }
                    Err(E::Unsupported) => {}
                    Err(error) => return Err(error),
                }
                let first = source.rectangle_vertices(Some(*intrinsic), 0)?;
                return combine_affine(first, candidate, mode, candidate_transform, sink);
            }
            other => other.path().clone(),
        };
        let first = self.collected_outline(Some(&path), tolerance, None)?;
        let second = candidate.collected_outline(None, tolerance, candidate_transform)?;
        let contours = arrangement::combine_contours(first, second, mode)?;
        replay_contours(contours.iter().map(Vec::as_slice), true, sink)
    }

    /// Return a recorded path for the requested Boolean combination.
    pub fn combine(
        &self,
        candidate: &Self,
        mode: u32,
        tolerance: f32,
        candidate_transform: Option<Affine2d>,
    ) -> Result<NativeRecordedPath, NativePathRecordingError> {
        let mut sink = NativePathRecorder::new();
        self.combine_into(candidate, mode, tolerance, candidate_transform, &mut sink)?;
        sink.finish()
    }

    fn collected_outline(
        &self,
        source_path: Option<&NativeRecordedPath>,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<Vec<Vec<Point>>, E> {
        if let Some(path) = source_path {
            return arrangement::collect(arrangement::outline_recorded(path, tolerance, world)?);
        }
        let (geometry, world) = self.resolve(world)?;
        match geometry {
            Geometry::Rectangle(rect) => {
                let vertices = rectangle::vertices(*rect, world)?;
                let mut contour = Vec::new();
                contour.try_reserve_exact(4).map_err(|_| E::OutOfMemory)?;
                contour.extend(vertices);
                let mut result = Vec::new();
                super::super::append(&mut result, contour)?;
                arrangement::collect(result)
            }
            other => arrangement::collect(arrangement::outline_recorded(
                other.path(),
                tolerance,
                world,
            )?),
        }
    }

    fn stroke_geometry(
        &self,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<StrokeGeometry<'_>, E> {
        rectangle::stroke_args(width, tolerance, world)?;
        match self.0.as_ref() {
            Geometry::Rectangle(rect) => {
                Ok(StrokeGeometry::Rectangle(*rect, RectangleFrame::Direct))
            }
            Geometry::Transformed { source, intrinsic } => {
                if rectangle::selects_path(width, style) {
                    match source.rectangle_vertices(Some(*intrinsic), 0) {
                        Ok(points) => {
                            if polygon::triangle([points[0], points[1]], points[3]) == 0.0 {
                                return Err(E::Unsupported);
                            }
                            return rectangle::stroke_path(points).map(StrokeGeometry::Lowered);
                        }
                        Err(E::Unsupported) => {}
                        Err(error) => return Err(error),
                    }
                }
                let (rect, frame) = self.transformed_rectangle()?;
                Ok(StrokeGeometry::Rectangle(rect, frame))
            }
            other => Ok(StrokeGeometry::Path(other.path())),
        }
    }

    fn transformed_rectangle(&self) -> Result<(NativeGeometryRect, RectangleFrame), E> {
        let (source, transform) = self.transform_source().ok_or(E::Unsupported)?;
        if !preserves_axes(transform) {
            return Err(E::Unsupported);
        }
        let source = source.rectangle_source().ok_or(E::Unsupported)?;
        let result = rectangle::bounds(source, Some(transform))?;
        let frame = if transform.m12 == 0.0
            && transform.m21 == 0.0
            && transform.m11 > 0.0
            && transform.m22 > 0.0
        {
            if !rectangle::positive(source) || !rectangle::positive(result) {
                return Err(E::Unsupported);
            }
            RectangleFrame::PositiveDiagonal
        } else {
            RectangleFrame::Other
        };
        Ok((result, frame))
    }

    fn axis_rectangle(
        &self,
        transform: Option<Affine2d>,
        depth: u8,
    ) -> Result<NativeGeometryRect, E> {
        if depth > 16 {
            return Err(E::Unsupported);
        }
        match self.0.as_ref() {
            Geometry::Rectangle(rect) if transform.is_none_or(preserves_axes) => {
                rectangle::bounds(*rect, transform)
            }
            Geometry::Transformed { source, intrinsic } => {
                source.axis_rectangle(Some(compose(*intrinsic, transform)?), depth + 1)
            }
            _ => Err(E::Unsupported),
        }
    }

    fn rectangle_vertices(&self, transform: Option<Affine2d>, depth: u8) -> Result<[Point; 4], E> {
        if depth > 16 {
            return Err(E::Unsupported);
        }
        match self.0.as_ref() {
            Geometry::Rectangle(rect) if rectangle::positive(*rect) => {
                rectangle::vertices(*rect, transform)
            }
            Geometry::Transformed { source, intrinsic } => {
                source.rectangle_vertices(Some(compose(*intrinsic, transform)?), depth + 1)
            }
            _ => Err(E::Unsupported),
        }
    }

    fn resolve(&self, mut world: Option<Affine2d>) -> Result<(&Geometry, Option<Affine2d>), E> {
        let mut value = self;
        while let Some((source, intrinsic)) = value.transform_source() {
            world = Some(compose(intrinsic, world)?);
            value = source;
        }
        Ok((value.0.as_ref(), world))
    }

    fn group_source_supported(&self) -> bool {
        let mut value = self;
        for _ in 0..64 {
            let Some((source, _)) = value.transform_source() else {
                return true;
            };
            value = source;
        }
        false
    }
}

impl Geometry {
    fn recorded_path(&self) -> Option<&NativeRecordedPath> {
        match self {
            Self::Path(path)
            | Self::Ellipse(_, path)
            | Self::Rounded(_, path)
            | Self::Group { path, .. } => Some(path),
            Self::Rectangle(_) | Self::Transformed { .. } => None,
        }
    }

    fn path(&self) -> &NativeRecordedPath {
        self.recorded_path().expect("path-backed geometry")
    }
}

#[derive(Clone, Copy)]
enum RectangleFrame {
    Direct,
    PositiveDiagonal,
    Other,
}

enum StrokeGeometry<'a> {
    Path(&'a NativeRecordedPath),
    Lowered(NativeRecordedPath),
    Rectangle(NativeGeometryRect, RectangleFrame),
}

fn compare_rectangles(
    first: [Point; 4],
    candidate: &NativeDirect2dGeometry,
    world: Option<Affine2d>,
) -> Result<NativeGeometryRelation, E> {
    rectangle_boolean::compare(first, candidate.rectangle_vertices(world, 0)?)
}

fn try_rectangles(
    first: NativeGeometryRect,
    candidate: &NativeDirect2dGeometry,
    mode: arrangement::Combination,
    world: Option<Affine2d>,
    sink: &mut impl NativeSimplifiedGeometrySink,
) -> Result<(), E> {
    if !rectangle::positive(first) {
        return Err(E::Unsupported);
    }
    let second = candidate.axis_rectangle(world, 0)?;
    rectangle_boolean::orthogonal(first, second, mode, sink)
}

fn combine_affine(
    first: [Point; 4],
    candidate: &NativeDirect2dGeometry,
    mode: arrangement::Combination,
    world: Option<Affine2d>,
    sink: &mut impl NativeSimplifiedGeometrySink,
) -> Result<(), E> {
    rectangle_boolean::affine(first, candidate.rectangle_vertices(world, 0)?, mode, sink)
}

fn preserves_axes(m: Affine2d) -> bool {
    (m.m12 == 0.0 && m.m21 == 0.0) || (m.m11 == 0.0 && m.m22 == 0.0)
}

fn compose(first: Affine2d, second: Option<Affine2d>) -> Result<Affine2d, E> {
    let second = World::new(second)?.matrix();
    let a = [
        first.m11, first.m12, first.m21, first.m22, first.m31, first.m32,
    ]
    .map(f64::from);
    let b = [
        second.m11, second.m12, second.m21, second.m22, second.m31, second.m32,
    ]
    .map(f64::from);
    let matrix = [
        a[0] * b[0] + a[1] * b[2],
        a[0] * b[1] + a[1] * b[3],
        a[2] * b[0] + a[3] * b[2],
        a[2] * b[1] + a[3] * b[3],
        a[4] * b[0] + a[5] * b[2] + b[4],
        a[4] * b[1] + a[5] * b[3] + b[5],
    ];
    let [m11, m12, m21, m22, m31, m32] = matrix.map(rectangle::narrow_number);
    Ok(Affine2d {
        m11: m11?,
        m12: m12?,
        m21: m21?,
        m22: m22?,
        m31: m31?,
        m32: m32?,
    })
}

pub(super) fn geometry_error(error: NativePathRecordingError) -> E {
    match error {
        NativePathRecordingError::WrongState => E::InternalError,
        NativePathRecordingError::Geometry(error) => error,
    }
}

struct GroupSink<'a>(&'a mut NativePathRecorder);

impl NativeSimplifiedGeometrySink for GroupSink<'_> {
    fn set_fill_mode(&mut self, _fill: NativeFillMode) {}
    fn set_segment_flags(&mut self, flags: u32) {
        NativeSimplifiedGeometrySink::set_segment_flags(self.0, flags);
    }
    fn begin_figure(&mut self, start: Point, filled: bool) {
        NativeSimplifiedGeometrySink::begin_figure(self.0, start, filled);
    }
    fn add_lines(&mut self, points: &[Point]) {
        self.0.add_lines(points);
    }
    fn add_cubics(&mut self, curves: &[[Point; 3]]) {
        self.0.add_cubics(curves);
    }
    fn end_figure(&mut self, closed: bool) {
        NativeSimplifiedGeometrySink::end_figure(self.0, closed);
    }
}
