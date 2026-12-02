//! Owned Direct2D-compatible path queries and producer-order sinks.
mod capture;
mod curved;
mod point_description;
mod rectangle;
mod rectangle_boolean;
mod shape;
pub use capture::{
    NativeCapturedFill, NativeCapturedStroke, NativeCapturedStrokeFigure, NativeCapturedStrokeRun,
    NativeCapturedStrokeRuns, NativeGeometryCaptureError,
};
pub use point_description::NativePathPointDescription;
pub use shape::NativeDirect2dGeometry;

use super::{
    Affine2d, E, EdgeKind, GeometryQueryFigure, NativeGeometryPath, Point, World, arrangement,
    finite, flatten, stroke,
};
use crate::native_geometry::{
    GeometryQueryPen, NativeEndpointArc, NativeFillMode, NativeGeometryRelation, NativePathEdge,
    NativePathRecorder, NativePathRecordingError, NativeRecordedPath,
};

/// The four source bounds edges, before conversion to origin and size.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeGeometryRect {
    /// The minimum X edge in the selected coordinate frame.
    pub left: f32,
    /// The minimum Y edge in the selected coordinate frame.
    pub top: f32,
    /// The maximum X edge in the selected coordinate frame.
    pub right: f32,
    /// The maximum Y edge in the selected coordinate frame.
    pub bottom: f32,
}

impl NativeGeometryRect {
    /// Construct source rectangle edges for a geometry operation.
    pub const fn new(left: f32, top: f32, right: f32, bottom: f32) -> Self {
        Self {
            left,
            top,
            right,
            bottom,
        }
    }
}

impl From<[f32; 4]> for NativeGeometryRect {
    fn from([left, top, right, bottom]: [f32; 4]) -> Self {
        Self::new(left, top, right, bottom)
    }
}

/// Geometry stream with the original simplified sink call boundaries.
pub trait NativeSimplifiedGeometrySink {
    /// Select the source fill mode before the first figure.
    fn set_fill_mode(&mut self, fill: NativeFillMode);
    /// Original force-unstroked and force-round flag bits.
    fn set_segment_flags(&mut self, flags: u32);
    /// Begin a figure at its exact starting point and select its fill participation.
    fn begin_figure(&mut self, start: Point, filled: bool);
    /// Append straight edges in order using the preceding endpoint.
    fn add_lines(&mut self, points: &[Point]);
    /// Each cubic holds two controls and its endpoint.
    fn add_cubics(&mut self, curves: &[[Point; 3]]);
    /// End the figure with the original open or closed flag.
    fn end_figure(&mut self, closed: bool);
}

/// Path stream that retains original line, quadratic, cubic and arc kinds.
pub trait NativePathGeometrySink: NativeSimplifiedGeometrySink {
    /// Append one straight edge ending at this point.
    fn add_line(&mut self, point: Point) {
        self.add_lines(&[point]);
    }
    /// Append one cubic edge with two ordered controls.
    fn add_cubic(&mut self, controls: [Point; 2], end: Point) {
        self.add_cubics(&[[controls[0], controls[1], end]]);
    }
    /// Append the original quadratic control and endpoint.
    fn add_quadratic(&mut self, control: Point, end: Point);
    /// Append the original endpoint arc, retaining its raw parameters.
    fn add_arc(&mut self, arc: NativeEndpointArc);
}

impl NativeSimplifiedGeometrySink for NativePathRecorder {
    fn set_fill_mode(&mut self, fill: NativeFillMode) {
        let _ = NativePathRecorder::set_fill_mode(self, fill);
    }

    fn set_segment_flags(&mut self, flags: u32) {
        let _ = NativePathRecorder::set_segment_flags(self, flags);
    }

    fn begin_figure(&mut self, start: Point, filled: bool) {
        let _ = NativePathRecorder::begin_figure(self, start, filled);
    }

    fn add_lines(&mut self, points: &[Point]) {
        for &point in points {
            if self.add_edges(&[NativePathEdge::Line(point)]).is_err() {
                break;
            }
        }
    }

    fn add_cubics(&mut self, curves: &[[Point; 3]]) {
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
        let _ = NativePathRecorder::end_figure(self, closed);
    }
}

impl NativePathGeometrySink for NativePathRecorder {
    fn add_quadratic(&mut self, control: Point, end: Point) {
        let _ = self.add_edges(&[NativePathEdge::Quadratic { control, end }]);
    }

    fn add_arc(&mut self, arc: NativeEndpointArc) {
        let _ = self.add_edges(&[NativePathEdge::Arc(arc)]);
    }
}

/// Original Direct2D path simplification mode.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativePathSimplification {
    /// Preserve straight and cubic edges, lowering endpoint arcs to cubics.
    CubicsAndLines,
    /// Flatten the admitted curves into line segments at the selected tolerance.
    Lines,
}

/// Native stroke-style properties, independent of the width of an operation.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeStrokeProperties {
    /// The cap at the first source endpoint.
    pub start_cap: u32,
    /// The cap at the last source endpoint.
    pub end_cap: u32,
    /// The cap used at an interior dash boundary.
    pub dash_cap: u32,
    /// The source miter, bevel, round or miter-or-bevel join selector.
    pub line_join: u32,
    /// The miter limit in multiples of the half width.
    pub miter_limit: f32,
    /// Solid, Dash, Dot, DashDot, DashDotDot or Custom in source order.
    pub dash_style: u32,
    /// The signed start phase in the original dash units.
    pub dash_offset: f32,
    /// Original Normal, Fixed or Hairline selector.
    pub transform_type: u32,
}

impl Default for NativeStrokeProperties {
    fn default() -> Self {
        Self {
            start_cap: 0,
            end_cap: 0,
            dash_cap: 0,
            line_join: 0,
            miter_limit: 10.0,
            dash_style: 0,
            dash_offset: 0.0,
            transform_type: 0,
        }
    }
}

/// Immutable source stroke style, including the original custom values.
#[derive(Clone, Debug)]
pub struct NativeStrokeStyle {
    properties: NativeStrokeProperties,
    dashes: Vec<f32>,
}

impl NativeStrokeStyle {
    /// Validate and own the properties and any custom dash inventory.
    pub fn new(properties: NativeStrokeProperties, dashes: &[f32]) -> Result<Self, E> {
        if properties.start_cap > 3
            || properties.end_cap > 3
            || properties.dash_cap > 3
            || properties.line_join > 3
            || properties.dash_style > 5
            || properties.transform_type > 2
            || !properties.miter_limit.is_finite()
            || properties.miter_limit <= 0.0
            || !properties.dash_offset.is_finite()
            || ((properties.dash_style == 5) != !dashes.is_empty())
            || dashes.len() > u32::MAX as usize
        {
            return Err(E::InvalidArgument);
        }
        stroke::validate_intervals(dashes)?;
        let mut owned = Vec::new();
        owned
            .try_reserve_exact(dashes.len())
            .map_err(|_| E::OutOfMemory)?;
        owned.extend_from_slice(dashes);
        Ok(Self {
            properties,
            dashes: owned,
        })
    }

    /// Return the original immutable stroke-style values.
    pub fn properties(&self) -> NativeStrokeProperties {
        self.properties
    }

    /// Borrow the original custom intervals. Built-in styles keep this slice empty.
    pub fn custom_dashes(&self) -> &[f32] {
        &self.dashes
    }

    /// Original dash intervals in source thickness units.
    pub fn dash_intervals(&self) -> &[f32] {
        match self.properties.dash_style {
            1 => &[2.0, 2.0],
            2 => &[0.0, 2.0],
            3 => &[2.0, 2.0, 0.0, 2.0],
            4 => &[2.0, 2.0, 0.0, 2.0, 0.0, 2.0],
            5 => self.custom_dashes(),
            _ => &[],
        }
    }

    pub(super) fn query_values(style: Option<&Self>, width: f32) -> (GeometryQueryPen, &[f32]) {
        let p = style.map_or_else(NativeStrokeProperties::default, Self::properties);
        let dashes = style.map_or(&[] as &[f32], Self::dash_intervals);
        (
            GeometryQueryPen {
                thickness: width,
                miter_limit: p.miter_limit,
                dash_offset: p.dash_offset,
                start_cap: p.start_cap,
                end_cap: p.end_cap,
                dash_cap: p.dash_cap,
                line_join: p.line_join,
            },
            dashes,
        )
    }
}

impl NativeRecordedPath {
    /// Stream the original immutable recording, including raw endpoint arcs.
    pub fn stream_into(&self, sink: &mut impl NativePathGeometrySink) {
        let path = self.geometry();
        sink.set_fill_mode(self.fill_mode());
        let mut flags = None;
        for figure in &path.figures {
            sink.begin_figure(figure.start, filled(figure.flags));
            for edge in &path.edges[figure.edges.clone()] {
                update_flags(sink, &mut flags, edge.flags);
                match edge.curve {
                    EdgeKind::Line => sink.add_line(edge.end),
                    EdgeKind::Quadratic(control) => sink.add_quadratic(control, edge.end),
                    EdgeKind::Cubic(controls) => sink.add_cubic(controls, edge.end),
                    EdgeKind::Arc(arc) => sink.add_arc(arc.source()),
                }
            }
            sink.end_figure(closed(figure.flags));
        }
    }

    /// Simplify into the original sink shape, preserving fill, flags and figures.
    pub fn simplify_into(
        &self,
        option: NativePathSimplification,
        tolerance: f32,
        world: Option<Affine2d>,
        sink: &mut impl NativeSimplifiedGeometrySink,
    ) -> Result<(), E> {
        let tolerance = tolerance_sq(tolerance)?;
        let world = World::new(world)?;
        let mut flags = None;
        let path = self.geometry();
        sink.set_fill_mode(self.fill_mode());
        for figure in &path.figures {
            let start = world.point(figure.start)?;
            sink.begin_figure(start, filled(figure.flags));
            match option {
                NativePathSimplification::Lines => {
                    flatten::visit_figure(path, figure, world, tolerance, 0.0, false, |edge| {
                        update_flags(sink, &mut flags, edge.flags);
                        sink.add_lines(&[edge.end]);
                        Ok(())
                    })?;
                }
                NativePathSimplification::CubicsAndLines => {
                    flatten::visit_curves(path, figure, world, start, false, |piece| {
                        let edge = piece.endpoints;
                        update_flags(sink, &mut flags, edge.flags);
                        if let Some([a, b]) = piece.controls {
                            sink.add_cubics(&[[a, b, edge.end]]);
                        } else {
                            sink.add_lines(&[edge.end]);
                        }
                        Ok(())
                    })?;
                }
            }
            sink.end_figure(closed(figure.flags));
        }
        Ok(())
    }

    /// Simplify into an independent owned recording.
    pub fn simplify(
        &self,
        option: NativePathSimplification,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<Self, NativePathRecordingError> {
        let mut sink = NativePathRecorder::new();
        self.simplify_into(option, tolerance, world, &mut sink)?;
        sink.finish()
    }

    /// Tight bounds in the Direct2D edge representation.
    pub fn get_bounds(&self, world: Option<Affine2d>) -> Result<NativeGeometryRect, E> {
        Ok(self
            .geometry()
            .bounds_in(World::new(world)?)?
            .edges()
            .unwrap_or_default()
            .into())
    }

    /// Compute the native flattened path length, including hollow figures.
    pub fn compute_length(&self, tolerance: f32, world: Option<Affine2d>) -> Result<f32, E> {
        let mut length = 0.0;
        visit_flattened(self.geometry(), tolerance, world, |edge| {
            let [x, y] = flatten::delta(edge.end, edge.start);
            length += x.hypot(y);
        })?;
        if !length.is_finite() || length > f64::from(f32::MAX) {
            return Err(E::InvalidArgument);
        }
        Ok(length as f32)
    }

    /// Point and unit tangent from the original flattened Direct2D traversal.
    pub fn compute_point_at_length(
        &self,
        length: f32,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<(Point, Point), E> {
        if !length.is_finite() || length < 0.0 {
            return Err(E::InvalidArgument);
        }
        let mut remaining = f64::from(length);
        let mut result = None;
        let mut last = None;
        visit_flattened(self.geometry(), tolerance, world, |edge| {
            if result.is_some() {
                return;
            }
            let [dx, dy] = flatten::delta(edge.end, edge.start);
            let edge_length = dx.hypot(dy);
            if edge_length == 0.0 {
                return;
            }
            let tangent = Point {
                x: (dx / edge_length) as f32,
                y: (dy / edge_length) as f32,
            };
            if remaining <= edge_length {
                let ratio = remaining / edge_length;
                let point = Point {
                    x: (f64::from(edge.start.x) + dx * ratio) as f32,
                    y: (f64::from(edge.start.y) + dy * ratio) as f32,
                };
                result = Some((point, tangent));
            } else {
                remaining -= edge_length;
                last = Some((edge.end, tangent));
            }
        })?;
        result.or(last).ok_or(E::InvalidArgument)
    }

    /// Replay the normalized filled outline, including explicit closure.
    pub fn outline_into(
        &self,
        tolerance: f32,
        world: Option<Affine2d>,
        sink: &mut impl NativeSimplifiedGeometrySink,
    ) -> Result<(), E> {
        let contours = arrangement::outline_recorded(self, tolerance, world)?;
        replay_contours(contours.iter().map(Vec::as_slice), false, sink)
    }

    /// Record the boundary of the filled area with the source fill rule.
    pub fn outline(
        &self,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<Self, NativePathRecordingError> {
        let mut sink = NativePathRecorder::new();
        self.outline_into(tolerance, world, &mut sink)?;
        sink.finish()
    }

    /// Combine actual filled outlines with the transform applied to the second path.
    pub fn combine_into(
        &self,
        candidate: &Self,
        mode: u32,
        tolerance: f32,
        candidate_transform: Option<Affine2d>,
        sink: &mut impl NativeSimplifiedGeometrySink,
    ) -> Result<(), E> {
        let output =
            arrangement::combine_recorded(self, candidate, mode, tolerance, candidate_transform)?;
        replay_contours(output.iter().map(Vec::as_slice), true, sink)
    }

    /// Record a Boolean combination in the first geometry's world frame.
    pub fn combine(
        &self,
        candidate: &Self,
        mode: u32,
        tolerance: f32,
        candidate_transform: Option<Affine2d>,
    ) -> Result<Self, NativePathRecordingError> {
        let mut sink = NativePathRecorder::new();
        self.combine_into(candidate, mode, tolerance, candidate_transform, &mut sink)?;
        sink.finish()
    }

    /// Compare closed paths using the Direct2D empty-coverage admission.
    pub fn compare(
        &self,
        candidate: &Self,
        tolerance: f32,
        candidate_transform: Option<Affine2d>,
    ) -> Result<NativeGeometryRelation, E> {
        arrangement::compare_recorded(self, candidate, tolerance, candidate_transform)
    }

    /// Measure the filled area after flattening in the supplied world transform.
    pub fn compute_area(&self, tolerance: f32, world: Option<Affine2d>) -> Result<f32, E> {
        self.geometry()
            .fill_area(self.fill_mode().fill_rule(), tolerance, world)
    }

    /// Test a point against the actual widened stroke for this style and frame.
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
        let (pen, dashes) = NativeStrokeStyle::query_values(style, width);
        self.geometry()
            .stroke_contains_compat(pen, dashes, point, tolerance, world)
    }

    /// Measure the widened stroke using the original Direct2D bounds policy.
    pub fn get_widened_bounds(
        &self,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<NativeGeometryRect, E> {
        let (pen, dashes) = NativeStrokeStyle::query_values(style, width);
        Ok(self
            .geometry()
            .widened_bounds_compat(pen, dashes, tolerance, world)?
            .edges()
            .unwrap_or_default()
            .into())
    }

    /// Replay the widened contour into a caller-owned simplified sink.
    pub fn widen_into(
        &self,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        tolerance: f32,
        world: Option<Affine2d>,
        sink: &mut impl NativeSimplifiedGeometrySink,
    ) -> Result<(), E> {
        let (pen, dashes) = NativeStrokeStyle::query_values(style, width);
        self.geometry()
            .widen_into_compat(pen, dashes, tolerance, world, style.is_none(), sink)
    }

    /// Record the widened contour as an independent immutable path.
    pub fn widen(
        &self,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<Self, NativePathRecordingError> {
        let mut sink = NativePathRecorder::new();
        self.widen_into(width, style, tolerance, world, &mut sink)?;
        sink.finish()
    }
}

pub(super) fn replay_contours<'a>(
    contours: impl IntoIterator<Item = &'a [Point]>,
    unstroked: bool,
    sink: &mut impl NativeSimplifiedGeometrySink,
) -> Result<(), E> {
    sink.set_fill_mode(NativeFillMode::Alternate);
    if unstroked {
        sink.set_segment_flags(1);
    }
    for points in contours {
        if points.len() - 1 > u32::MAX as usize {
            return Err(E::OutOfMemory);
        }
        sink.begin_figure(points[0], true);
        sink.add_lines(&points[1..]);
        sink.add_lines(&points[..1]);
        sink.end_figure(true);
    }
    Ok(())
}

fn visit_flattened(
    path: &NativeGeometryPath,
    tolerance: f32,
    world: Option<Affine2d>,
    mut visit: impl FnMut(flatten::FlatEdge),
) -> Result<(), E> {
    let square = tolerance_sq(tolerance)?;
    let world = World::new(world)?;
    for figure in &path.figures {
        flatten::visit_figure(
            path,
            figure,
            world,
            square,
            0.0,
            closed(figure.flags),
            |edge| {
                visit(edge);
                Ok(())
            },
        )?;
    }
    Ok(())
}

pub(super) fn tolerance_sq(tolerance: f32) -> Result<f64, E> {
    if !tolerance.is_finite() || tolerance <= 0.0 {
        return Err(E::InvalidArgument);
    }
    Ok(f64::from(tolerance) * f64::from(tolerance))
}

fn update_flags(sink: &mut impl NativeSimplifiedGeometrySink, last: &mut Option<u8>, flags: u8) {
    if *last != Some(flags) {
        sink.set_segment_flags(u32::from(flags ^ 1));
        *last = Some(flags);
    }
}

fn filled(flags: u32) -> bool {
    flags & GeometryQueryFigure::FILLED != 0
}

fn closed(flags: u32) -> bool {
    flags & GeometryQueryFigure::CLOSED != 0
}
