//! Neutral native path queries over canonical segment records.

mod builder;
mod measure;
mod query;
mod semantic_stroke;
pub use crate::native_scene::wire::{Affine2d, ImageRect, PathSegment, Point};
pub use builder::{
    NativeEndpointArc, NativeFillMode, NativePathEdge, NativePathRecorder,
    NativePathRecordingError, NativeRecordedPath,
};
pub use measure::{NativeMeasuredContour, NativePathMeasure};
pub use query::{
    GeometryQueryPen, GeometryStrokeQueryResult, NativeCapturedFill, NativeCapturedStroke,
    NativeCapturedStrokeFigure, NativeCapturedStrokeRun, NativeCapturedStrokeRuns,
    NativeDirect2dGeometry, NativeGeometryCaptureError, NativeGeometryOutline, NativeGeometryPath,
    NativeGeometryRect, NativeGeometryRelation, NativePathGeometrySink, NativePathPointDescription,
    NativePathSimplification, NativeSimplifiedGeometrySink, NativeStrokeProperties,
    NativeStrokeStyle, NativeWidenedPath, geometry_bounds, geometry_combine, geometry_compare_fill,
    geometry_fill_contains, geometry_stroke_query, geometry_widen,
};

use crate::native_scene::wire::constants::{
    STATUS_INTERNAL_ERROR, STATUS_INVALID_ARGUMENT, STATUS_OUT_OF_MEMORY, STATUS_UNSUPPORTED,
};
pub(crate) use semantic_stroke::{
    Compiler as NativeStrokeCompiler, compact_constants, has_stroke_tangent, mixed_constants,
};
pub use semantic_stroke::{
    NativeRetainedStroke, NativeSemanticStrokeStyle, compile_semantic_stroke,
};
use std::ops::Range;

/// The source geometry-query figure record.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct GeometryQueryFigure {
    /// Original figure start, including move-only figures.
    pub start: Point,
    /// First source segment in the complete partition.
    pub first_segment: u32,
    /// Number of source segments in this figure.
    pub segment_count: u32,
    /// Original bit 0 (closed) and bit 1 (filled).
    pub flags: u32,
}
impl GeometryQueryFigure {
    /// Original closure flag.
    pub const CLOSED: u32 = 1;
    /// Original filled-versus-hollow flag.
    pub const FILLED: u32 = 2;

    fn segment_range(self) -> Range<usize> {
        let start = self.first_segment as usize;
        start..start + self.segment_count as usize
    }
}

/// Native geometry-query failures. Short outputs retain the complete required
/// count. Copy behavior is defined by each query.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
pub enum NativeGeometryError {
    /// A source record, geometry argument or query index is invalid.
    #[error("invalid native geometry argument")]
    InvalidArgument,
    /// The original producer cannot represent the requested geometry.
    #[error("unsupported native geometry")]
    Unsupported,
    /// Required storage cannot be allocated.
    #[error("native geometry storage capacity exceeded")]
    OutOfMemory,
    /// An admitted source operation could not complete its output topology.
    #[error("native geometry internal error")]
    InternalError,
    /// Caller output is too short for the complete result.
    #[error("native geometry output requires {required} elements")]
    InsufficientBuffer {
        /// Complete element count of the requested output.
        required: usize,
    },
}
impl NativeGeometryError {
    /// Original native status code.
    pub const fn status(self) -> u32 {
        match self {
            Self::InvalidArgument | Self::InsufficientBuffer { .. } => STATUS_INVALID_ARGUMENT,
            Self::Unsupported => STATUS_UNSUPPORTED,
            Self::OutOfMemory => STATUS_OUT_OF_MEMORY,
            Self::InternalError => STATUS_INTERNAL_ERROR,
        }
    }
}

use NativeGeometryError as E;

const GEOMETRY_LIMIT: usize = 1 << 20;
const LINE: u32 = 0;
const QUADRATIC: u32 = 1;
const CUBIC: u32 = 2;
const ARC: u32 = 3;
const RATIONAL_QUADRATIC: u32 = 4;
const RATIONAL_CUBIC: u32 = 5;

fn finite(point: Point) -> bool {
    point.x.is_finite() && point.y.is_finite()
}

fn validate_figures(figures: &[GeometryQueryFigure], count: usize) -> Result<(), E> {
    if figures.len() > GEOMETRY_LIMIT || count > GEOMETRY_LIMIT {
        return Err(E::InvalidArgument);
    }
    let mut next = 0;
    for figure in figures {
        let length = figure.segment_count as usize;
        if figure.first_segment as usize != next
            || length > count - next
            || figure.flags & !3 != 0
            || !finite(figure.start)
        {
            return Err(E::InvalidArgument);
        }
        next += length;
    }
    if next != count {
        return Err(E::InvalidArgument);
    }
    Ok(())
}

fn append<T>(destination: &mut Vec<T>, value: T) -> Result<(), E> {
    destination.try_reserve(1).map_err(|_| E::OutOfMemory)?;
    destination.push(value);
    Ok(())
}
