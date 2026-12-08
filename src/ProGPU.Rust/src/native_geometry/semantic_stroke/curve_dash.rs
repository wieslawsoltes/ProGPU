//! Native curve-distance tables, analytic splits and ordered dash runs.
use super::{
    ARC, Affine2d, CUBIC, E, LINE, PathSegment, Point, QUADRATIC, append, finite, segment_end,
};
use std::ops::Range;

const EPSILON: f32 = 0.0001;
const BEZIER_COUNT: usize = 32;
const MAX_ARC_COUNT: usize = 64;

#[derive(Clone, Copy)]
struct Pattern<'a> {
    source: &'a [f64],
    count: usize,
    index: usize,
    distance: f32,
    thickness: f32,
}

impl<'a> Pattern<'a> {
    fn new(source: &'a [f64], offset: f64, thickness: f32) -> Result<Self, E> {
        if source.is_empty()
            || source.len() > usize::MAX / 2
            || !offset.is_finite()
            || !thickness.is_finite()
            || thickness <= 0.0
        {
            return Err(E::InvalidArgument);
        }
        let count = source.len() * if source.len() & 1 == 0 { 1 } else { 2 };
        let mut pattern = Self {
            source,
            count,
            index: 0,
            distance: 0.0,
            thickness,
        };
        let mut length = 0.0;
        for index in 0..count {
            let interval = pattern.interval(index)?;
            if length > f32::MAX - interval {
                return Err(E::InvalidArgument);
            }
            length += interval;
        }
        let offset = offset * f64::from(thickness);
        if !offset.is_finite() || !length.is_finite() || length <= EPSILON {
            return Err(E::InvalidArgument);
        }
        pattern.distance = offset as f32 % length;
        if !pattern.distance.is_finite() {
            return Err(E::InvalidArgument);
        }
        if pattern.distance < 0.0 {
            pattern.distance += length;
        }
        loop {
            let interval = pattern.interval(pattern.index)?;
            if pattern.distance < interval {
                break;
            }
            pattern.distance -= interval;
            pattern.index = (pattern.index + 1) % count;
        }
        Ok(pattern)
    }

    fn interval(self, index: usize) -> Result<f32, E> {
        let value = self.source[index % self.source.len()] * f64::from(self.thickness);
        if !value.is_finite() || value < 0.0 {
            return Err(E::InvalidArgument);
        }
        let value = value as f32;
        let interval = if value <= EPSILON {
            (EPSILON * 2.0).max(self.thickness * 0.001)
        } else {
            value
        };
        if !interval.is_finite() || interval <= EPSILON {
            return Err(E::InvalidArgument);
        }
        Ok(interval)
    }

    fn visible(self) -> bool {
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

struct LengthTable {
    cumulative: [f32; MAX_ARC_COUNT + 1],
    count: usize,
    total: f32,
}

impl LengthTable {
    fn new(segment: PathSegment, transform: Option<Affine2d>) -> Result<Self, E> {
        if !finite(segment.p0) || !finite(segment_end(segment)) {
            return Err(E::InvalidArgument);
        }
        let count = match segment.kind {
            LINE => 1,
            QUADRATIC if finite(segment.p1) => BEZIER_COUNT,
            CUBIC if finite(segment.p1) && finite(segment.p2) => BEZIER_COUNT,
            ARC if finite(segment.p2) && finite(segment.p3) => {
                let [start, sweep, rotation] = arc_angles(segment);
                if ![start, sweep, rotation].into_iter().all(f32::is_finite) {
                    return Err(E::InvalidArgument);
                }
                let maximum_angle = std::f32::consts::PI / 64.0;
                let requested = (sweep.abs() / maximum_angle).ceil();
                if !requested.is_finite() {
                    return Err(E::InvalidArgument);
                }
                requested.clamp(1.0, MAX_ARC_COUNT as f32) as usize
            }
            _ => return Err(E::InvalidArgument),
        };
        let mut output = Self {
            cumulative: [0.0; MAX_ARC_COUNT + 1],
            count,
            total: 0.0,
        };
        let mut previous = metric(segment.p0, transform);
        for index in 1..=count {
            let t = index as f32 / count as f32;
            let source = match segment.kind {
                LINE => segment.p1,
                QUADRATIC => evaluate_quadratic(segment, t),
                CUBIC => evaluate_cubic(segment, t),
                ARC if index == count => segment.p1,
                ARC => evaluate_arc(segment, t),
                _ => unreachable!("admitted curve kind"),
            };
            let current = metric(source, transform);
            let d = subtract(current, previous);
            output.total += d.x.hypot(d.y);
            output.cumulative[index] = output.total;
            previous = current;
        }
        if !output.total.is_finite() {
            return Err(E::InvalidArgument);
        }
        Ok(output)
    }

    fn parameter(&self, distance: f32) -> f32 {
        if distance <= 0.0 {
            return 0.0;
        }
        if distance >= self.total {
            return 1.0;
        }
        for index in 1..=self.count {
            let end = self.cumulative[index];
            if distance > end {
                continue;
            }
            let start = self.cumulative[index - 1];
            let length = end - start;
            let local = if length > EPSILON {
                (distance - start) / length
            } else {
                0.0
            };
            return ((index - 1) as f32 + local) / self.count as f32;
        }
        1.0
    }
}

#[derive(Clone)]
pub(super) struct Run {
    segments: Range<usize>,
    join_offset: usize,
    pub(super) closed: bool,
    pub(super) source_start: bool,
    pub(super) source_end: bool,
    pub(super) closing_smooth_join: bool,
}

#[derive(Default)]
pub(super) struct Buffer {
    pub(super) runs: Vec<Run>,
    segments: Vec<PathSegment>,
    smooth_joins: Vec<u8>,
    pub(super) terminal: bool,
}

impl Buffer {
    #[expect(
        clippy::too_many_arguments,
        reason = "the original curve dash walk takes independent contour flags and metric-frame inputs"
    )]
    pub(super) fn build(
        &mut self,
        segments: &[PathSegment],
        joins: &[u8],
        closed: bool,
        intervals: &[f64],
        offset: f64,
        thickness: f32,
        metric_transform: Option<Affine2d>,
    ) -> Result<(), E> {
        self.runs.clear();
        self.segments.clear();
        self.smooth_joins.clear();
        self.terminal = false;
        if segments.is_empty() || segments.len() != joins.len() {
            return Err(E::InvalidArgument);
        }
        let mut pattern = Pattern::new(intervals, offset, thickness)?;
        let starts_visible = pattern.visible();
        let mut active = None;
        for (index, &segment) in segments.iter().enumerate() {
            let table = LengthTable::new(segment, metric_transform)?;
            if table.total <= EPSILON {
                continue;
            }
            let mut traveled = 0.0;
            let mut stalled = 0;
            while traveled < table.total - EPSILON {
                let interval = pattern.interval(pattern.index)?;
                let remaining = interval - pattern.distance;
                let step = remaining.min(table.total - traveled);
                let next = traveled + step;
                let visible = pattern.visible();
                if visible && step > EPSILON {
                    let piece =
                        subsegment(segment, table.parameter(traveled), table.parameter(next))?;
                    let smooth = traveled <= EPSILON && index != 0 && joins[index - 1] != 0;
                    self.append(&mut active, piece, smooth)?;
                } else if !visible {
                    active = None;
                }
                if pattern.advance(step, remaining) && visible {
                    active = None;
                }
                stalled = if next == traveled { stalled + 1 } else { 0 };
                if stalled > pattern.count {
                    // A complete pattern cycle can be smaller than the ULP of
                    // this source position. The next cycle has the same state.
                    return Err(E::InvalidArgument);
                }
                traveled = next;
            }
        }
        self.terminal = !closed && pattern.visible() && pattern.distance <= EPSILON;
        if self.runs.is_empty() {
            return Ok(());
        }
        let start = segments[0].p0;
        let end = segment_end(segments[segments.len() - 1]);
        let ends_visible = if pattern.visible() {
            pattern.distance > EPSILON
        } else {
            pattern.distance <= EPSILON
        };
        let first = &self.runs[0];
        let last = &self.runs[self.runs.len() - 1];
        let starts = starts_visible && near(self.segments[first.segments.start].p0, start);
        let ends = ends_visible && near(segment_end(self.segments[last.segments.end - 1]), end);
        if !closed {
            self.runs[0].source_start = starts;
            self.runs.last_mut().expect("dash has a run").source_end = ends;
        } else if starts && ends {
            let seam = joins[joins.len() - 1] != 0;
            if self.runs.len() == 1 {
                self.runs[0].closed = true;
                self.runs[0].closing_smooth_join = seam;
            } else {
                self.merge(seam)?;
            }
        }
        Ok(())
    }

    pub(super) fn of(&self, run: &Run) -> (&[PathSegment], &[u8]) {
        let count = run.segments.len();
        (
            &self.segments[run.segments.clone()],
            &self.smooth_joins[run.join_offset..run.join_offset + count - 1],
        )
    }

    fn append(
        &mut self,
        active: &mut Option<usize>,
        mut segment: PathSegment,
        smooth: bool,
    ) -> Result<(), E> {
        if let Some(index) = *active {
            let run = &mut self.runs[index];
            let previous = segment_end(*self.segments.last().expect("dash run owns segment"));
            if run.segments.end == self.segments.len()
                && run.join_offset + run.segments.len() - 1 == self.smooth_joins.len()
                && near(previous, segment.p0)
            {
                segment.p0 = previous;
                append(&mut self.smooth_joins, u8::from(smooth))?;
                append(&mut self.segments, segment)?;
                run.segments.end += 1;
                return Ok(());
            }
        }
        let start = self.segments.len();
        append(&mut self.segments, segment)?;
        *active = Some(self.runs.len());
        append(
            &mut self.runs,
            Run {
                segments: start..start + 1,
                join_offset: self.smooth_joins.len(),
                closed: false,
                source_start: false,
                source_end: false,
                closing_smooth_join: false,
            },
        )
    }

    fn merge(&mut self, seam: bool) -> Result<(), E> {
        let first = self.runs[0].clone();
        let count = first.segments.len();
        self.segments
            .try_reserve(count)
            .map_err(|_| E::OutOfMemory)?;
        self.smooth_joins
            .try_reserve(count)
            .map_err(|_| E::OutOfMemory)?;
        for index in first.segments {
            let mut segment = self.segments[index];
            segment.p0 = segment_end(*self.segments.last().expect("dash closed seam"));
            self.segments.push(segment);
        }
        self.smooth_joins.push(u8::from(seam));
        for index in first.join_offset..first.join_offset + count - 1 {
            let flag = self.smooth_joins[index];
            self.smooth_joins.push(flag);
        }
        self.runs
            .last_mut()
            .expect("dash has a closing run")
            .segments
            .end += count;
        self.runs.remove(0);
        Ok(())
    }
}

pub(super) fn subtract(a: Point, b: Point) -> Point {
    Point {
        x: a.x - b.x,
        y: a.y - b.y,
    }
}

pub(super) fn arc_angles(segment: PathSegment) -> [f32; 3] {
    [segment.pad0, segment.pad1, segment.pad2].map(f32::from_bits)
}

pub(super) fn arc_axes(segment: PathSegment) -> [Point; 2] {
    let rotation = f32::from_bits(segment.pad2);
    let cosine = rotation.cos();
    let sine = rotation.sin();
    [
        Point {
            x: segment.p3.x * cosine,
            y: segment.p3.x * sine,
        },
        Point {
            x: -segment.p3.y * sine,
            y: segment.p3.y * cosine,
        },
    ]
}

fn metric(p: Point, transform: Option<Affine2d>) -> Point {
    if let Some(m) = transform {
        Point {
            x: p.x * m.m11 + p.y * m.m21,
            y: p.x * m.m12 + p.y * m.m22,
        }
    } else {
        p
    }
}

fn near(a: Point, b: Point) -> bool {
    let Point { x, y } = subtract(a, b);
    x * x + y * y <= EPSILON * EPSILON
}

fn evaluate_quadratic(segment: PathSegment, t: f32) -> Point {
    let s = 1.0 - t;
    let coordinate = |a, b, c| s * s * a + 2.0 * s * t * b + t * t * c;
    let PathSegment { p0, p1, p2, .. } = segment;
    Point {
        x: coordinate(p0.x, p1.x, p2.x),
        y: coordinate(p0.y, p1.y, p2.y),
    }
}

fn evaluate_cubic(segment: PathSegment, t: f32) -> Point {
    let s = 1.0 - t;
    let coordinate =
        |a, b, c, d| s * s * s * a + 3.0 * s * s * t * b + 3.0 * s * t * t * c + t * t * t * d;
    let PathSegment { p0, p1, p2, p3, .. } = segment;
    Point {
        x: coordinate(p0.x, p1.x, p2.x, p3.x),
        y: coordinate(p0.y, p1.y, p2.y, p3.y),
    }
}

fn evaluate_arc(segment: PathSegment, t: f32) -> Point {
    let [start, sweep, _] = arc_angles(segment);
    let angle = start + sweep * t;
    let [u, v] = arc_axes(segment);
    Point {
        x: segment.p2.x + u.x * angle.cos() + v.x * angle.sin(),
        y: segment.p2.y + u.y * angle.cos() + v.y * angle.sin(),
    }
}

fn lerp(a: Point, b: Point, t: f32) -> Point {
    Point {
        x: a.x + (b.x - a.x) * t,
        y: a.y + (b.y - a.y) * t,
    }
}

fn split<const N: usize>(mut working: [Point; N], parameter: f32) -> ([Point; N], [Point; N]) {
    let mut left = working;
    let mut right = working;
    for depth in 1..N {
        for index in 0..N - depth {
            working[index] = lerp(working[index], working[index + 1], parameter);
        }
        left[depth] = working[0];
        right[N - 1 - depth] = working[N - 1 - depth];
    }
    (left, right)
}

fn subsegment(source: PathSegment, from: f32, to: f32) -> Result<PathSegment, E> {
    if !from.is_finite() || !to.is_finite() || to <= from {
        return Err(E::InvalidArgument);
    }
    let from = from.clamp(0.0, 1.0);
    let to = to.clamp(0.0, 1.0);
    // No parameter-space epsilon: a resolved zero-length dash is a few thousandths of a unit
    // long, which on a long segment is under any fixed parameter span. The caller already
    // requires the dash to be longer than EPSILON in space.
    if to <= from {
        return Err(E::InvalidArgument);
    }
    let mut result = source;
    match source.kind {
        LINE => {
            if from > EPSILON {
                result.p0 = lerp(source.p0, source.p1, from);
            }
            if to < 1.0 - EPSILON {
                result.p1 = lerp(source.p0, source.p1, to);
            }
        }
        QUADRATIC => {
            let (left, _) = split([source.p0, source.p1, source.p2], to);
            let [a, b, c] = if from <= EPSILON {
                left
            } else {
                split(left, from / to).1
            };
            result.p0 = a;
            result.p1 = b;
            result.p2 = c;
        }
        CUBIC => {
            let (left, _) = split([source.p0, source.p1, source.p2, source.p3], to);
            let [a, b, c, d] = if from <= EPSILON {
                left
            } else {
                split(left, from / to).1
            };
            result.p0 = a;
            result.p1 = b;
            result.p2 = c;
            result.p3 = d;
        }
        ARC => {
            let [start, sweep, _] = arc_angles(source);
            result.pad0 = (start + sweep * from).to_bits();
            result.pad1 = (sweep * (to - from)).to_bits();
            if from > EPSILON {
                result.p0 = evaluate_arc(source, from);
            }
            if to < 1.0 - EPSILON {
                result.p1 = evaluate_arc(source, to);
            }
        }
        _ => return Err(E::InvalidArgument),
    }
    if !finite(result.p0) || !finite(segment_end(result)) {
        return Err(E::InvalidArgument);
    }
    let usable = match result.kind {
        QUADRATIC => finite(result.p1) && (result.p1 != result.p0 || result.p2 != result.p0),
        CUBIC => {
            finite(result.p1)
                && finite(result.p2)
                && (result.p1 != result.p0 || result.p2 != result.p0 || result.p3 != result.p0)
        }
        ARC => {
            let sweep = f32::from_bits(result.pad1);
            sweep.is_finite() && sweep != 0.0
        }
        _ => !near(result.p0, result.p1),
    };
    if !usable {
        return Err(E::InvalidArgument);
    }
    Ok(result)
}
