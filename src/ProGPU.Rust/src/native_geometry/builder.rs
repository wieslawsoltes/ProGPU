//! The original neutral recording state and canonical path imports.
use super::{
    Affine2d, E, GEOMETRY_LIMIT, GeometryQueryFigure, NativeGeometryPath, PathSegment, Point,
    finite,
};
use crate::native_scene::wire::constants::{FILL_RULE_EVEN_ODD, FILL_RULE_NON_ZERO};
use std::sync::Arc;

/// Initial fill mode of an owned neutral recording.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum NativeFillMode {
    /// Alternate parity across the filled contours.
    #[default]
    Alternate,
    /// Nonzero winding across the filled contours.
    Winding,
}
impl NativeFillMode {
    pub(super) fn fill_rule(self) -> u32 {
        match self {
            Self::Alternate => FILL_RULE_EVEN_ODD,
            Self::Winding => FILL_RULE_NON_ZERO,
        }
    }
}

/// Original endpoint arc, retained before the native query converts it to
/// cubics. Zero radii have the original line-equivalent interpretation.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeEndpointArc {
    /// The endpoint relative to the preceding position on the figure.
    pub end: Point,
    /// The original endpoint-arc radii. Zero admits the line-equivalent route.
    pub radii: [f32; 2],
    /// Ellipse-axis rotation in degrees.
    pub rotation_degrees: f32,
    /// Whether the arc follows the clockwise sweep.
    pub clockwise: bool,
    /// Whether the request selects the large arc.
    pub large: bool,
}

/// Segment input relative to the preceding position on the active figure.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum NativePathEdge {
    /// A straight edge ending at the supplied point.
    Line(Point),
    /// A quadratic edge with one control and an endpoint.
    Quadratic {
        /// Control point of the quadratic Bézier.
        control: Point,
        /// Endpoint of the edge.
        end: Point,
    },
    /// A cubic edge with two ordered controls and an endpoint.
    Cubic {
        /// Bézier controls in source order.
        controls: [Point; 2],
        /// Endpoint of the edge.
        end: Point,
    },
    /// An endpoint arc with the original radius, sweep and size selection.
    Arc(NativeEndpointArc),
}

/// The first failed operation on the open native path recorder.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
pub enum NativePathRecordingError {
    /// The operation cannot run in the current figure state.
    #[error("wrong native path recording state")]
    WrongState,
    /// Original geometry or capacity admission failed.
    #[error(transparent)]
    Geometry(#[from] E),
}
use NativePathRecordingError as RecordingError;

/// The original open path recorder. Exclusive access keeps the mutable sink
/// private until `finish`. A failed batch latches its first error.
#[derive(Default)]
pub struct NativePathRecorder {
    path: NativeGeometryPath,
    fill: NativeFillMode,
    flags: u8,
    figure_open: bool,
    count: u32,
    failure: Option<RecordingError>,
}
impl NativePathRecorder {
    /// There is no figure and the default fill mode is Alternate.
    pub fn new() -> Self {
        Self::default()
    }

    /// Select the fill rule while the recorder has no figures.
    pub fn set_fill_mode(&mut self, mode: NativeFillMode) -> Result<(), RecordingError> {
        self.advance(|this| {
            if this.figure_open || this.path.figure_count() != 0 {
                return Err(RecordingError::WrongState);
            }
            this.fill = mode;
            Ok(())
        })
    }

    /// Select the raw native force-unstroked and force-round flag bits for
    /// following segments. Bit 0 suppresses stroke and bit 1 selects Round.
    pub fn set_segment_flags(&mut self, flags: u32) -> Result<(), RecordingError> {
        self.advance(|this| {
            if flags & !3 != 0 {
                return Err(E::InvalidArgument.into());
            }
            this.flags = flags as u8;
            Ok(())
        })
    }

    /// Start a filled or hollow figure at its exact source point.
    pub fn begin_figure(&mut self, start: Point, filled: bool) -> Result<(), RecordingError> {
        self.advance(|this| {
            if this.figure_open {
                return Err(RecordingError::WrongState);
            }
            this.path.begin_recorded(start, filled)?;
            this.figure_open = true;
            Ok(())
        })
    }

    /// Append ordered source records using the current segment flags. An
    /// earlier record in a batch can be written before a later rejection.
    pub fn add_edges(&mut self, edges: &[NativePathEdge]) -> Result<(), RecordingError> {
        self.advance(|this| {
            if !this.figure_open {
                return Err(RecordingError::WrongState);
            }
            for &edge in edges {
                let count = this.count.checked_add(1).ok_or(E::OutOfMemory)?;
                // Query records store a positive stroked bit. Recorder flags
                // store the independent native force-unstroked bit.
                this.path.append_recorded(edge, this.flags ^ 1)?;
                this.count = count;
            }
            Ok(())
        })
    }

    /// End the current figure. Closed figures contribute a public closing
    /// segment even if the last explicit endpoint already equals the start.
    pub fn end_figure(&mut self, closed: bool) -> Result<(), RecordingError> {
        self.advance(|this| {
            if !this.figure_open {
                return Err(RecordingError::WrongState);
            }
            this.count = this
                .count
                .checked_add(u32::from(closed))
                .ok_or(E::OutOfMemory)?;
            this.path.close_recorded(closed);
            this.figure_open = false;
            Ok(())
        })
    }

    /// Publish the complete immutable path after a successful close.
    pub fn finish(self) -> Result<NativeRecordedPath, RecordingError> {
        if let Some(error) = self.failure {
            return Err(error);
        }
        if self.figure_open {
            return Err(RecordingError::WrongState);
        }
        Ok(NativeRecordedPath {
            path: Arc::new(self.path),
            fill: self.fill,
            public_count: self.count,
        })
    }

    fn advance(
        &mut self,
        operation: impl FnOnce(&mut Self) -> Result<(), RecordingError>,
    ) -> Result<(), RecordingError> {
        if let Some(error) = self.failure {
            return Err(error);
        }
        let result = operation(self);
        if let Err(error) = result {
            self.failure = Some(error);
        }
        result
    }
}

/// Closed native path, including the actual figure inventory, stored arc
/// parameters, fill mode and closing-segment accounting.
#[derive(Clone, Debug)]
pub struct NativeRecordedPath {
    path: Arc<NativeGeometryPath>,
    fill: NativeFillMode,
    public_count: u32,
}
impl NativeRecordedPath {
    /// Import canonical filled segments. Original endpoint discontinuities
    /// and exact closes delimit figures. Large center arcs split in the source
    /// float frame before they are stored as neutral endpoint arcs.
    pub fn from_fill(segments: &[PathSegment], fill: NativeFillMode) -> Result<Self, E> {
        Self::from_geometry(NativeGeometryPath::record_fill(segments)?, fill)
    }

    /// Import a continuous canonical hollow contour for stroke queries.
    /// `smooth_joins` describes the outgoing join at every original segment.
    pub fn from_stroke(
        segments: &[PathSegment],
        smooth_joins: &[u8],
        closed: bool,
    ) -> Result<Self, E> {
        if segments.len() > GEOMETRY_LIMIT || smooth_joins.len() != segments.len() {
            return Err(E::InvalidArgument);
        }
        let mut path = NativeGeometryPath::default();
        if let Some(first) = segments.first() {
            let mut end = first.p0;
            path.begin_recorded(end, false)?;
            for (index, &segment) in segments.iter().enumerate() {
                if !finite(segment.p0) || segment.p0 != end {
                    return Err(E::InvalidArgument);
                }
                let previous = index
                    .checked_sub(1)
                    .or_else(|| closed.then_some(segments.len() - 1));
                let round = previous.is_some_and(|p| smooth_joins[p] != 0);
                end = path.append_recorded_wire(segment, 1 | (u8::from(round) << 1))?;
            }
            path.close_recorded(closed);
        }
        Self::from_geometry(path, NativeFillMode::Winding)
    }

    /// Preserve the complete explicit query partition and its edge flags.
    pub fn from_query(
        figures: &[GeometryQueryFigure],
        segments: &[PathSegment],
        flags: &[u8],
    ) -> Result<Self, E> {
        Self::from_geometry(
            NativeGeometryPath::new(figures, segments, flags)?,
            NativeFillMode::Winding,
        )
    }

    fn from_geometry(path: NativeGeometryPath, fill: NativeFillMode) -> Result<Self, E> {
        let public_count = path.public_segment_count()?;
        Ok(Self {
            path: Arc::new(path),
            fill,
            public_count,
        })
    }

    /// Borrow the actual geometry used by native bounds, fill and stroke APIs.
    pub fn geometry(&self) -> &NativeGeometryPath {
        &self.path
    }
    /// Fill mode captured when the path began recording.
    pub fn fill_mode(&self) -> NativeFillMode {
        self.fill
    }
    /// Original public count, including one segment per closed figure.
    pub fn segment_count(&self) -> u32 {
        self.public_count
    }
    /// Count of explicit records in the closed path.
    pub fn explicit_segment_count(&self) -> usize {
        self.path.recorded_segment_count()
    }
    /// Query the closed path with its original fill rule.
    pub fn fill_contains(
        &self,
        point: Point,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<bool, E> {
        self.path
            .fill_contains(self.fill.fill_rule(), point, tolerance, world)
    }

    /// Tessellate this generation with its original captured fill mode.
    pub fn tessellate(
        &self,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<Vec<[Point; 3]>, E> {
        self.path
            .tessellate(self.fill.fill_rule(), tolerance, world)
    }

    /// Copy the native triangle prefix and report the full count on a short
    /// destination.
    pub fn tessellate_into(
        &self,
        tolerance: f32,
        world: Option<Affine2d>,
        destination: &mut [[Point; 3]],
    ) -> Result<usize, E> {
        self.path
            .tessellate_into(self.fill.fill_rule(), tolerance, world, destination)
    }
}
