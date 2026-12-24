//! Original neutral polyline dash walk and actual seam/run ownership.
use super::{E, Line, Point, Polyline, Style, append, finite};
use std::ops::Range;

const EPSILON: f32 = 0.0001;

pub(super) fn effective_count(intervals: &[f32]) -> usize {
    intervals.len() * if intervals.len() & 1 == 0 { 1 } else { 2 }
}

struct Pattern<'a> {
    intervals: &'a [f32],
    count: usize,
    index: usize,
    distance: f32,
    width: f32,
}
impl<'a> Pattern<'a> {
    fn new(style: &Style<'a>) -> Result<Self, E> {
        let mut pattern = Self {
            intervals: style.dashes,
            count: effective_count(style.dashes),
            index: 0,
            distance: 0.0,
            width: style.width,
        };
        let mut length = 0.0;
        for index in 0..pattern.count {
            let interval = pattern.interval(index);
            if !interval.is_finite() || interval <= EPSILON || length > f32::MAX - interval {
                return Err(E::InvalidArgument);
            }
            length += interval;
        }
        let offset = f64::from(style.offset) * f64::from(style.width);
        pattern.distance = offset as f32 % length;
        if !pattern.distance.is_finite() {
            return Err(E::InvalidArgument);
        }
        if pattern.distance < 0.0 {
            pattern.distance += length;
        }
        while pattern.distance >= pattern.interval(pattern.index) {
            pattern.distance -= pattern.interval(pattern.index);
            pattern.index = (pattern.index + 1) % pattern.count;
        }
        Ok(pattern)
    }

    fn interval(&self, index: usize) -> f32 {
        let width = f64::from(self.width);
        let value = (f64::from(self.intervals[index % self.intervals.len()]) * width) as f32;
        if value <= EPSILON {
            (EPSILON * 2.0).max(self.width * 0.001)
        } else {
            value
        }
    }

    fn visible(&self) -> bool {
        self.index & 1 == 0
    }

    fn advance(&mut self, step: f32, remaining: f32) -> bool {
        let ends = step >= remaining - EPSILON;
        if ends {
            self.distance = 0.0;
            self.index = (self.index + 1) % self.count;
        } else {
            self.distance += step;
        }
        ends
    }
}

#[derive(Clone)]
pub(super) struct Run {
    segments: Range<usize>,
    flag_offset: usize,
    pub(super) closed: bool,
    pub(super) source_start: bool,
    pub(super) source_end: bool,
    pub(super) closing_round: bool,
}

#[derive(Default)]
pub(super) struct Runs {
    pub(super) segments: Vec<Line>,
    pub(super) runs: Vec<Run>,
    round: Vec<bool>,
    pub(super) terminal: bool,
}
impl Runs {
    pub(super) fn new(polyline: &Polyline, style: &Style<'_>) -> Result<Self, E> {
        let mut pattern = Pattern::new(style)?;
        let starts_visible = pattern.visible();
        let mut buffer = Self::default();
        let mut active = None;
        for (index, line) in polyline.edges().enumerate() {
            let total = line.length();
            if !total.is_finite() {
                return Err(E::InvalidArgument);
            }
            if total <= EPSILON {
                continue;
            }
            let mut traveled = 0.0;
            let mut stalled = 0;
            while traveled < total - EPSILON {
                let remaining = pattern.interval(pattern.index) - pattern.distance;
                let step = remaining.min(total - traveled);
                let visible = pattern.visible();
                let next = traveled + step;
                if visible && step > EPSILON {
                    let piece = subsegment(line, traveled, next, total)?;
                    let round = traveled <= EPSILON && index != 0 && polyline.round[index];
                    buffer.append_piece(&mut active, piece, round)?;
                } else if !visible {
                    active = None;
                }
                if pattern.advance(step, remaining) && visible {
                    active = None;
                }
                stalled = if next == traveled { stalled + 1 } else { 0 };
                // At the float position's resolution, every interval in the
                // pattern can be too short to advance without producing a piece.
                if stalled > pattern.count {
                    return Err(E::InvalidArgument);
                }
                traveled = next;
            }
        }
        buffer.terminal = !polyline.closed && pattern.visible() && pattern.distance <= EPSILON;
        if buffer.runs.is_empty() {
            return Ok(buffer);
        }
        let first = &buffer.runs[0];
        let last = &buffer.runs[buffer.runs.len() - 1];
        let source_start = polyline.points[0];
        let source_end = if polyline.closed {
            source_start
        } else {
            polyline.points[polyline.points.len() - 1]
        };
        let ends_visible = if pattern.visible() {
            pattern.distance > EPSILON
        } else {
            pattern.distance <= EPSILON
        };
        let start =
            starts_visible && near(buffer.segments[first.segments.start].start, source_start);
        let end = ends_visible && near(buffer.segments[last.segments.end - 1].end, source_end);
        if !polyline.closed {
            buffer.runs[0].source_start = start;
            buffer.runs.last_mut().expect("one dash run").source_end = end;
        } else if start && end {
            if buffer.runs.len() == 1 {
                buffer.runs[0].closed = true;
                buffer.runs[0].closing_round = polyline.round[0];
            } else {
                buffer.merge_seam(polyline.round[0])?;
            }
        }
        Ok(buffer)
    }

    pub(super) fn of(&self, run: &Run) -> (&[Line], &[bool]) {
        (
            &self.segments[run.segments.clone()],
            &self.round[run.flag_offset..run.flag_offset + run.segments.len() - 1],
        )
    }

    fn append_piece(
        &mut self,
        active: &mut Option<usize>,
        mut line: Line,
        round: bool,
    ) -> Result<(), E> {
        if let Some(at) = *active {
            let run = &mut self.runs[at];
            let finish = self.segments.last().expect("run owns a piece").end;
            if near(finish, line.start) {
                line.start = finish;
                append(&mut self.round, round)?;
                append(&mut self.segments, line)?;
                run.segments.end += 1;
                return Ok(());
            }
        }
        let start = self.segments.len();
        append(&mut self.segments, line)?;
        *active = Some(self.runs.len());
        append(
            &mut self.runs,
            Run {
                segments: start..start + 1,
                flag_offset: self.round.len(),
                closed: false,
                source_start: false,
                source_end: false,
                closing_round: false,
            },
        )
    }

    fn merge_seam(&mut self, round: bool) -> Result<(), E> {
        let first = self.runs.remove(0);
        let count = first.segments.len();
        for index in first.segments {
            let start = self.segments.last().expect("seam has an end").end;
            let end = self.segments[index].end;
            append(&mut self.segments, Line { start, end })?;
        }
        append(&mut self.round, round)?;
        for index in first.flag_offset..first.flag_offset + count - 1 {
            let value = self.round[index];
            append(&mut self.round, value)?;
        }
        self.runs
            .last_mut()
            .expect("seam target exists")
            .segments
            .end += count;
        Ok(())
    }
}

fn near(a: Point, b: Point) -> bool {
    let x = a.x - b.x;
    let y = a.y - b.y;
    x * x + y * y <= EPSILON * EPSILON
}

fn subsegment(line: Line, start: f32, end: f32, total: f32) -> Result<Line, E> {
    let parameter = |d: f32| {
        if d <= 0.0 {
            0.0
        } else if d >= total {
            1.0
        } else {
            d / total
        }
    };
    let from = parameter(start);
    let to = parameter(end);
    // No parameter-space epsilon: a resolved zero-length dash is a few thousandths of a unit
    // long, which on a long segment is under any fixed parameter span. The caller already
    // requires the dash to be longer than EPSILON in space.
    if to <= from {
        return Err(E::InvalidArgument);
    }
    let evaluate = |t| Point {
        x: line.start.x + (line.end.x - line.start.x) * t,
        y: line.start.y + (line.end.y - line.start.y) * t,
    };
    let start = if from <= EPSILON {
        line.start
    } else {
        evaluate(from)
    };
    let end = if to >= 1.0 - EPSILON {
        line.end
    } else {
        evaluate(to)
    };
    if !finite(start) || !finite(end) || near(start, end) {
        return Err(E::InvalidArgument);
    }
    Ok(Line { start, end })
}
