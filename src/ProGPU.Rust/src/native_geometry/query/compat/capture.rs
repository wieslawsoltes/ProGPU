//! Original Direct2D command-scene fill and centerline capture.
use super::{
    Affine2d, E, NativeDirect2dGeometry, NativeFillMode, NativeGeometryRect,
    NativePathSimplification, NativeRecordedPath, NativeSimplifiedGeometrySink, NativeStrokeStyle,
    Point, World, finite,
};
use crate::native_geometry::{
    CUBIC, LINE, NativeGeometryError, PathSegment, append, query::bounds::Bounds,
};
use std::ops::Range;

const FILL_LIMIT: usize = 1 << 20;
const STROKE_FIGURE_LIMIT: usize = 1 << 20;
const STROKE_SEGMENT_LIMIT: usize = 1 << 24;
const SOURCE_TOLERANCE: f32 = 0.25;

/// Capture failures preserve the source capacity decision independently of
/// allocation and geometry failures.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
pub enum NativeGeometryCaptureError {
    /// The complete source capture exceeds the retained geometry budget.
    #[error("native draw geometry capacity exceeded")]
    Capacity,
    /// The original geometry producer rejected the operation.
    #[error(transparent)]
    Geometry(#[from] NativeGeometryError),
}

use NativeGeometryCaptureError as C;

type CaptureResult<T> = Result<T, C>;

/// Immutable geometry records captured for a retained fill or geometry mask.
#[derive(Clone, Debug)]
pub struct NativeCapturedFill {
    segments: Vec<PathSegment>,
    fill: NativeFillMode,
}

impl NativeCapturedFill {
    /// Borrow the canonical filled contour segments in source order.
    pub fn segments(&self) -> &[PathSegment] {
        &self.segments
    }

    /// Transfer the captured segment storage to the caller.
    pub fn into_segments(self) -> Vec<PathSegment> {
        self.segments
    }

    /// The native scene wire fill rule for these segments.
    pub fn fill_rule(&self) -> u32 {
        self.fill.fill_rule()
    }
}

/// Actual source geometry figure boundary in the captured stroke stream.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeCapturedStrokeFigure {
    /// The original anchor, including move-only figures.
    pub start: Point,
    /// The first segment in the complete captured inventory.
    pub first_segment: u32,
    /// The number of explicit segments before the closing edge.
    pub segment_count: u32,
    /// Original force-unstroked and force-round flag bits at figure end.
    pub closing_flags: u8,
    /// Whether the source figure carried a closed end.
    pub closed: bool,
}

impl NativeCapturedStrokeFigure {
    fn range(self) -> Range<usize> {
        let start = self.first_segment as usize;
        start..start + self.segment_count as usize
    }
}

/// Ordered geometry stream before source gaps and closing edges become runs.
#[derive(Clone, Debug)]
pub struct NativeCapturedStroke {
    segments: Vec<PathSegment>,
    flags: Vec<u8>,
    figures: Vec<NativeCapturedStrokeFigure>,
}

impl NativeCapturedStroke {
    /// Borrow the actual captured centerline segments.
    pub fn segments(&self) -> &[PathSegment] {
        &self.segments
    }

    /// Original force-unstroked and force-round flag bits for every segment.
    pub fn segment_flags(&self) -> &[u8] {
        &self.flags
    }

    /// Borrow source figures with their original anchors and closing flags.
    pub fn figures(&self) -> &[NativeCapturedStrokeFigure] {
        &self.figures
    }

    /// Source centerline bounds use every nonempty figure, including hollow
    /// figures, unstroked segments and the original cubic extrema.
    pub fn centerline_bounds(&self, transform: Option<Affine2d>) -> Result<NativeGeometryRect, E> {
        let world = World::new(transform)?;
        let mut bounds = Bounds::new();
        for figure in &self.figures {
            if figure.segment_count == 0 {
                continue;
            }
            let mut start = world.point(figure.start)?;
            bounds.include(start);
            for edge in &self.segments[figure.range()] {
                if edge.kind == CUBIC {
                    let end = world.point(edge.p3)?;
                    bounds.include_cubic(start, world.point(edge.p1)?, world.point(edge.p2)?, end);
                    start = end;
                } else {
                    start = world.point(edge.p1)?;
                    bounds.include(start);
                }
            }
        }
        Ok(bounds.edges().unwrap_or_default().into())
    }

    /// Materialize drawable runs in the source traversal order.
    pub fn runs(&self) -> Result<NativeCapturedStrokeRuns, E> {
        let capacity = self
            .segments
            .len()
            .checked_add(self.figures.len())
            .ok_or(E::OutOfMemory)?;
        let mut output = NativeCapturedStrokeRuns::default();
        output
            .segments
            .try_reserve_exact(capacity)
            .map_err(|_| E::OutOfMemory)?;
        output
            .smooth_joins
            .try_reserve_exact(capacity)
            .map_err(|_| E::OutOfMemory)?;
        output
            .runs
            .try_reserve_exact(self.figures.len())
            .map_err(|_| E::OutOfMemory)?;
        for &figure in &self.figures {
            if figure.segment_count == 0 {
                continue;
            }
            let segments = &self.segments[figure.range()];
            let flags = &self.flags[figure.range()];
            let last = segment_end(segments[segments.len() - 1]);
            let close = figure.closed && last != figure.start;
            let count = segments.len() + usize::from(close);
            let edge_flags =
                |index: usize| flags.get(index).copied().unwrap_or(figure.closing_flags);
            let stroked = |index: usize| edge_flags(index) & 1 == 0;
            let first_gap = (0..count).find(|&index| !stroked(index));
            let mut append_run =
                |start: usize, len: usize, closed: bool, cap: [bool; 2]| -> Result<(), E> {
                    if len == 0 {
                        return Ok(());
                    }
                    let first_segment = output.segments.len();
                    let first_smooth_join = output.smooth_joins.len();
                    for index in 0..len {
                        let edge = (start + index) % count;
                        let segment = segments
                            .get(edge)
                            .copied()
                            .unwrap_or_else(|| line(last, figure.start));
                        output.segments.push(segment);
                    }
                    for index in 0..len {
                        let smooth = if index + 1 < len {
                            edge_flags((start + index + 1) % count) & 2 != 0
                        } else {
                            closed && edge_flags(start % count) & 2 != 0
                        };
                        output.smooth_joins.push(u8::from(smooth));
                    }
                    append(
                        &mut output.runs,
                        NativeCapturedStrokeRun {
                            first_segment: first_segment as u32,
                            segment_count: len as u32,
                            first_smooth_join: first_smooth_join as u32,
                            closed,
                            start_uses_dash_cap: cap[0],
                            end_uses_dash_cap: cap[1],
                        },
                    )
                };
            let Some(gap) = first_gap else {
                append_run(0, count, figure.closed, [false; 2])?;
                continue;
            };
            let traversal = if figure.closed { (gap + 1) % count } else { 0 };
            let mut index = 0;
            while index < count {
                while index < count && !stroked((traversal + index) % count) {
                    index += 1;
                }
                let start = index;
                while index < count && stroked((traversal + index) % count) {
                    index += 1;
                }
                append_run(
                    traversal + start,
                    index - start,
                    false,
                    [figure.closed || start != 0, figure.closed || index != count],
                )?;
            }
        }
        Ok(output)
    }
}

/// One drawable source stroke run, with its outgoing smooth-join inventory.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NativeCapturedStrokeRun {
    /// Offset of the first centerline record for this run.
    pub first_segment: u32,
    /// Number of contiguous records in the run.
    pub segment_count: u32,
    /// Offset of the first outgoing join flag for the run.
    pub first_smooth_join: u32,
    /// Whether this uninterrupted run owns the original closing join.
    pub closed: bool,
    /// Whether a source stroke gap selects the dash cap at the start.
    pub start_uses_dash_cap: bool,
    /// Whether a source stroke gap selects the dash cap at the end.
    pub end_uses_dash_cap: bool,
}

/// Owned source geometry runs and their immutable segment and join arrays.
#[derive(Clone, Debug, Default)]
pub struct NativeCapturedStrokeRuns {
    segments: Vec<PathSegment>,
    smooth_joins: Vec<u8>,
    runs: Vec<NativeCapturedStrokeRun>,
}

impl NativeCapturedStrokeRuns {
    /// Borrow the contiguous run segments in replay order.
    pub fn segments(&self) -> &[PathSegment] {
        &self.segments
    }

    /// Borrow the outgoing smooth-join flags paired with the segments.
    pub fn smooth_joins(&self) -> &[u8] {
        &self.smooth_joins
    }

    /// Borrow the ordered source runs and their respective ranges.
    pub fn runs(&self) -> &[NativeCapturedStrokeRun] {
        &self.runs
    }

    /// Original whole-inventory polyline admission for a stroke join value.
    pub fn can_batch_polylines(&self, line_join: u32) -> bool {
        self.runs.iter().all(|run| {
            let count = run.segment_count as usize;
            let segment = run.first_segment as usize;
            let join = run.first_smooth_join as usize;
            (!run.closed || count >= 2)
                && self.segments[segment..segment + count]
                    .iter()
                    .all(|edge| edge.kind == LINE)
                && (line_join == 2
                    || self.smooth_joins[join..join + count]
                        .iter()
                        .all(|&flag| flag == 0))
        })
    }
}

impl NativeRecordedPath {
    pub(crate) fn capture_widened_fill(
        &self,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> CaptureResult<NativeCapturedFill> {
        capture_fill(|sink| self.widen_into(width, style, tolerance, world, sink))
    }

    pub(crate) fn widened_outline_bounds(
        &self,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<Option<[f32; 4]>, E> {
        let mut sink = WidenedBounds {
            whole: Bounds::new(),
            figure: Bounds::new(),
            current: Point::default(),
        };
        self.widen_into(width, style, tolerance, world, &mut sink)?;
        Ok(sink.whole.edges())
    }

    /// Capture the source's retained fill and explicit closing lines.
    pub fn capture_fill(&self) -> CaptureResult<NativeCapturedFill> {
        self.capture_fill_transformed(None)
    }

    /// Capture the source fill using the requested geometry transform.
    pub fn capture_fill_transformed(
        &self,
        transform: Option<Affine2d>,
    ) -> CaptureResult<NativeCapturedFill> {
        capture_fill(|sink| {
            self.simplify_into(
                NativePathSimplification::CubicsAndLines,
                SOURCE_TOLERANCE,
                transform,
                sink,
            )
        })
    }

    /// Capture the source geometry centerline and its raw stroke flags.
    pub fn capture_stroke(&self) -> CaptureResult<NativeCapturedStroke> {
        capture_stroke(|sink| {
            self.simplify_into(
                NativePathSimplification::CubicsAndLines,
                SOURCE_TOLERANCE,
                None,
                sink,
            )
        })
    }
}

/// A stateful bounds sink over the private closed/filled Widen transcript.
/// The first edge includes the anchor; move-only figures have no outline.
struct WidenedBounds {
    whole: Bounds,
    figure: Bounds,
    current: Point,
}

impl NativeSimplifiedGeometrySink for WidenedBounds {
    fn set_fill_mode(&mut self, _: NativeFillMode) {}
    fn set_segment_flags(&mut self, _: u32) {}

    fn begin_figure(&mut self, point: Point, _: bool) {
        self.current = point;
        self.figure = Bounds::new();
    }

    fn add_lines(&mut self, points: &[Point]) {
        for &point in points {
            self.figure.include(self.current);
            self.figure.include(point);
            self.current = point;
        }
    }

    fn add_cubics(&mut self, curves: &[[Point; 3]]) {
        for &[a, b, point] in curves {
            self.figure.include_cubic(self.current, a, b, point);
            self.current = point;
        }
    }

    fn end_figure(&mut self, _: bool) {
        let figure = std::mem::replace(&mut self.figure, Bounds::new());
        self.whole.unite(figure);
    }
}

impl NativeDirect2dGeometry {
    pub(in crate::native_geometry) fn capture_widened_fill(
        &self,
        width: f32,
        style: Option<&NativeStrokeStyle>,
        world: Affine2d,
    ) -> CaptureResult<NativeCapturedFill> {
        capture_fill(|sink| self.widen_into(width, style, SOURCE_TOLERANCE, Some(world), sink))
    }

    /// Capture the actual primitive or path fill in source coordinates.
    pub fn capture_fill(&self) -> CaptureResult<NativeCapturedFill> {
        self.capture_fill_transformed(None)
    }

    /// Capture the actual primitive or path fill using the geometry transform.
    pub fn capture_fill_transformed(
        &self,
        transform: Option<Affine2d>,
    ) -> CaptureResult<NativeCapturedFill> {
        capture_fill(|sink| {
            self.simplify_into(
                NativePathSimplification::CubicsAndLines,
                SOURCE_TOLERANCE,
                transform,
                sink,
            )
        })
    }

    /// Capture the actual primitive or path stroke geometry before widening.
    pub fn capture_stroke(&self) -> CaptureResult<NativeCapturedStroke> {
        capture_stroke(|sink| {
            self.simplify_into(
                NativePathSimplification::CubicsAndLines,
                SOURCE_TOLERANCE,
                None,
                sink,
            )
        })
    }
}

fn capture_fill(
    record: impl FnOnce(&mut CaptureSink) -> Result<(), E>,
) -> CaptureResult<NativeCapturedFill> {
    let sink = capture(false, record)?;
    Ok(NativeCapturedFill {
        segments: sink.segments,
        fill: sink.fill,
    })
}

fn capture_stroke(
    record: impl FnOnce(&mut CaptureSink) -> Result<(), E>,
) -> CaptureResult<NativeCapturedStroke> {
    let sink = capture(true, record)?;
    Ok(NativeCapturedStroke {
        segments: sink.segments,
        flags: sink.flags,
        figures: sink.figures,
    })
}

fn capture(
    stroke: bool,
    record: impl FnOnce(&mut CaptureSink) -> Result<(), E>,
) -> CaptureResult<CaptureSink> {
    let mut sink = CaptureSink {
        stroke,
        ..CaptureSink::default()
    };
    let operation = record(&mut sink);
    // Capacity has its own producer status even when a later source curve fails.
    if sink.capacity_exceeded {
        return Err(C::Capacity);
    }
    operation?;
    if let Some(error) = sink.failure {
        return Err(error);
    }
    if sink.figure.is_some() {
        return Err(E::InvalidArgument.into());
    }
    Ok(sink)
}

#[derive(Clone, Copy)]
struct Figure {
    start: Point,
    current: Point,
    first_segment: usize,
    filled: bool,
}

#[derive(Default)]
struct CaptureSink {
    stroke: bool,
    segments: Vec<PathSegment>,
    flags: Vec<u8>,
    figures: Vec<NativeCapturedStrokeFigure>,
    fill: NativeFillMode,
    current_flags: u8,
    figure: Option<Figure>,
    started: bool,
    capacity_exceeded: bool,
    failure: Option<C>,
}

impl NativeSimplifiedGeometrySink for CaptureSink {
    fn set_fill_mode(&mut self, fill: NativeFillMode) {
        if self.figure.is_some() || !self.stroke && self.started {
            self.fail(E::InvalidArgument.into());
        } else {
            self.fill = fill;
        }
    }

    fn set_segment_flags(&mut self, flags: u32) {
        if flags > 3 {
            self.fail(E::InvalidArgument.into());
        } else {
            self.current_flags = flags as u8;
        }
    }

    fn begin_figure(&mut self, start: Point, filled: bool) {
        if self.figure.is_some() || !finite(start) {
            self.fail(E::InvalidArgument.into());
            return;
        }
        if self.stroke
            && (self.figures.len() == STROKE_FIGURE_LIMIT
                || self.segments.len() == STROKE_SEGMENT_LIMIT)
        {
            self.fail(C::Capacity);
            return;
        }
        self.started = true;
        self.figure = Some(Figure {
            start,
            current: start,
            first_segment: self.segments.len(),
            filled,
        });
    }

    fn add_lines(&mut self, points: &[Point]) {
        self.add_edges(points, |p| finite(*p), |start, &end| line(start, end));
    }

    fn add_cubics(&mut self, curves: &[[Point; 3]]) {
        self.add_edges(
            curves,
            |points| points.iter().copied().all(finite),
            |start, &[a, b, end]| PathSegment {
                kind: CUBIC,
                p0: start,
                p1: a,
                p2: b,
                p3: end,
                ..PathSegment::default()
            },
        );
    }

    fn end_figure(&mut self, closed: bool) {
        let Some(figure) = self.figure.take() else {
            self.fail(E::InvalidArgument.into());
            return;
        };
        let result = if self.stroke {
            append(
                &mut self.figures,
                NativeCapturedStrokeFigure {
                    start: figure.start,
                    first_segment: figure.first_segment as u32,
                    segment_count: (self.segments.len() - figure.first_segment) as u32,
                    closing_flags: self.current_flags,
                    closed,
                },
            )
            .map_err(C::from)
        } else if figure.filled && closed && figure.start != figure.current {
            self.push_fill(line(figure.current, figure.start))
        } else {
            Ok(())
        };
        if let Err(error) = result {
            self.fail(error);
        }
    }
}

impl CaptureSink {
    fn add_edges<T>(
        &mut self,
        source: &[T],
        valid: impl Fn(&T) -> bool,
        encode: impl Fn(Point, &T) -> PathSegment,
    ) {
        let Some(mut figure) = self.figure else {
            self.fail(E::InvalidArgument.into());
            return;
        };
        if self.stroke {
            if source.len() > STROKE_SEGMENT_LIMIT - self.segments.len() {
                self.fail(C::Capacity);
                return;
            }
            if !source.iter().all(&valid) {
                self.fail(E::InvalidArgument.into());
                return;
            }
            if self.segments.try_reserve(source.len()).is_err()
                || self.flags.try_reserve(source.len()).is_err()
            {
                self.fail(E::OutOfMemory.into());
                return;
            }
        }
        for item in source {
            if !self.stroke && !valid(item) {
                self.fail(E::InvalidArgument.into());
                return;
            }
            let segment = encode(figure.current, item);
            if self.stroke {
                self.segments.push(segment);
                self.flags.push(self.current_flags);
            } else if figure.filled {
                if let Err(error) = self.push_fill(segment) {
                    self.fail(error);
                    return;
                }
            }
            figure.current = segment_end(segment);
        }
        self.figure = Some(figure);
    }

    fn push_fill(&mut self, segment: PathSegment) -> CaptureResult<()> {
        if self.segments.len() == FILL_LIMIT {
            return Err(C::Capacity);
        }
        append(&mut self.segments, segment)?;
        Ok(())
    }

    fn fail(&mut self, error: C) {
        self.capacity_exceeded |= error == C::Capacity;
        if self.failure.is_none() {
            self.failure = Some(error);
        }
    }
}

fn line(start: Point, end: Point) -> PathSegment {
    PathSegment {
        p0: start,
        p1: end,
        kind: LINE,
        ..PathSegment::default()
    }
}

fn segment_end(segment: PathSegment) -> Point {
    if segment.kind == CUBIC {
        segment.p3
    } else {
        segment.p1
    }
}
