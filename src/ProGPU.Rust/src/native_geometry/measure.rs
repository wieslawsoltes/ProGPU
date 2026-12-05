//! Immutable neutral path measure over the original double sample model.
use super::{E, GeometryQueryFigure, PathSegment, Point, append, validate_figures};
use std::ops::Range;

mod curve;
mod sampler;
use curve::{Curve, Vec2};
use sampler::Sampler;

/// Public state of one positive-length contour.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeMeasuredContour {
    /// Original narrow length of the accumulated double-precision chords.
    pub length: f32,
    /// Whether the contour is closed by the source or by force-close.
    pub closed: bool,
}

#[derive(Clone, Copy, Debug)]
struct Sample {
    distance: f64,
    t: f64,
    segment: usize,
}

#[derive(Clone, Debug)]
struct Contour {
    samples: Range<usize>,
    length: f64,
    closed: bool,
}

/// Owned native path-measure generation with analytic sampling and slicing.
///
/// Each positive-length figure is a contour. Six canonical kinds are retained.
/// Unlike the managed raw-verb measure, this API uses adaptive double chord
/// subdivision, permits infinite query distances, and emits exact curve pieces.
#[derive(Debug, Default)]
pub struct NativePathMeasure {
    contours: Vec<Contour>,
    segments: Vec<PathSegment>,
    samples: Vec<Sample>,
}
impl NativePathMeasure {
    /// Admit the complete figure partition and measure its original curves.
    pub fn new(
        figures: &[GeometryQueryFigure],
        segments: &[PathSegment],
        force_closed: bool,
        resolution_scale: f32,
    ) -> Result<Self, E> {
        if !resolution_scale.is_finite() || resolution_scale <= 0.0 {
            return Err(E::InvalidArgument);
        }
        validate_figures(figures, segments.len())?;
        if segments.iter().any(|&segment| !curve::valid(segment)) {
            return Err(E::InvalidArgument);
        }
        let tolerance = 0.5 / f64::from(resolution_scale);
        let mut result = Self::default();
        result
            .segments
            .try_reserve_exact(segments.len() + figures.len())
            .map_err(|_| E::OutOfMemory)?;
        result
            .contours
            .try_reserve_exact(figures.len().min(segments.len()))
            .map_err(|_| E::OutOfMemory)?;

        for &figure in figures {
            let first_segment = result.segments.len();
            let first_sample = result.samples.len();
            let closed = force_closed || figure.flags & GeometryQueryFigure::CLOSED != 0;
            let mut last = figure.start;
            let mut sampler = Sampler::new(&mut result.samples, tolerance);
            for &segment in &segments[figure.segment_range()] {
                let decoded = Curve::new(segment);
                if sampler.sample(&decoded, result.segments.len())? {
                    // Only segments with a positive chord enter the published
                    // measure inventory. This is the original slicing order.
                    result.segments.push(segment);
                }
                last = decoded.end().point();
            }
            if closed && last != figure.start {
                let closing = curve::line(last, figure.start);
                if sampler.sample(&Curve::new(closing), result.segments.len())? {
                    result.segments.push(closing);
                }
            }
            let length = sampler.distance;
            let last_sample = result.samples.len();
            if first_sample < last_sample && length.is_finite() && length > 0.0 {
                append(
                    &mut result.contours,
                    Contour {
                        samples: first_sample..last_sample,
                        length,
                        closed,
                    },
                )?;
            } else {
                result.samples.truncate(first_sample);
                result.segments.truncate(first_segment);
            }
        }
        Ok(result)
    }

    /// Build and publish a new measure only after the whole input succeeds.
    pub fn replace(
        &mut self,
        figures: &[GeometryQueryFigure],
        segments: &[PathSegment],
        force_closed: bool,
        resolution_scale: f32,
    ) -> Result<(), E> {
        *self = Self::new(figures, segments, force_closed, resolution_scale)?;
        Ok(())
    }

    /// Number of positive-length contours, in original figure order.
    pub fn contour_count(&self) -> u32 {
        self.contours.len() as u32
    }

    /// Query the length and closure state of a selected contour.
    pub fn contour(&self, index: u32) -> Result<NativeMeasuredContour, E> {
        let contour = self
            .contours
            .get(index as usize)
            .ok_or(E::InvalidArgument)?;
        Ok(NativeMeasuredContour {
            length: contour.length as f32,
            closed: contour.closed,
        })
    }

    /// Query position and unit tangent after pinning distance to the contour.
    /// A zero derivative produces a zero tangent.
    pub fn position_tangent(&self, contour: u32, distance: f32) -> Result<(Point, Point), E> {
        let (curve, t) = self.position_at(contour, distance)?;
        let direction = curve.direction(t);
        let norm = direction.norm();
        let unit = if norm > 0.0 && norm.is_finite() {
            (direction * (1.0 / norm)).point()
        } else {
            Point::default()
        };
        Ok((curve.evaluate(t).point(), unit))
    }

    /// Query the position without calculating a tangent.
    pub fn position(&self, contour: u32, distance: f32) -> Result<Point, E> {
        let (curve, t) = self.position_at(contour, distance)?;
        Ok(curve.evaluate(t).point())
    }

    fn position_at(&self, contour: u32, distance: f32) -> Result<(Curve, f64), E> {
        if distance.is_nan() {
            return Err(E::InvalidArgument);
        }
        let contour = self
            .contours
            .get(contour as usize)
            .ok_or(E::InvalidArgument)?;
        let location = self.locate(contour, f64::from(distance).clamp(0.0, contour.length));
        Ok((Curve::new(self.segments[location.segment]), location.t))
    }

    fn locate(&self, contour: &Contour, distance: f64) -> Location {
        let samples = &self.samples[contour.samples.clone()];
        let at = samples
            .partition_point(|sample| sample.distance < distance)
            .min(samples.len() - 1);
        let found = samples[at];
        let last = at.checked_sub(1).map(|i| samples[i]);
        let start = last.map_or(0.0, |sample| sample.distance);
        let t0 = last
            .filter(|sample| sample.segment == found.segment)
            .map_or(0.0, |sample| sample.t);
        let span = found.distance - start;
        let amount = if span > 0.0 {
            (distance - start) / span
        } else {
            0.0
        };
        Location {
            segment: found.segment,
            t: (t0 + (found.t - t0) * amount).clamp(0.0, 1.0),
        }
    }

    fn pieces(&self, index: u32, start: f32, stop: f32) -> Result<Pieces, E> {
        let contour = self
            .contours
            .get(index as usize)
            .ok_or(E::InvalidArgument)?;
        if start.is_nan() || stop.is_nan() {
            return Ok(Pieces::default());
        }
        let start = if start < 0.0 { 0.0 } else { f64::from(start) };
        let stop = if contour.length < f64::from(stop) {
            contour.length
        } else {
            f64::from(stop)
        };
        if start > stop {
            return Ok(Pieces::default());
        }
        let first = self.locate(contour, start);
        let last = self.locate(contour, stop);
        let mut pieces = Pieces::default();
        if first.segment == last.segment {
            if first.t < last.t {
                pieces.leading = Some(curve::slice(self.segments[first.segment], first.t, last.t));
            }
        } else {
            if first.t < 1.0 {
                pieces.leading = Some(curve::slice(self.segments[first.segment], first.t, 1.0));
            }
            pieces.middle = first.segment + 1..last.segment;
            if last.t > 0.0 {
                pieces.trailing = Some(curve::slice(self.segments[last.segment], 0.0, last.t));
            }
        }
        if pieces.count() == 0 {
            // The source evaluates the position through its f32 query boundary.
            let point = self.position(index, start as f32)?;
            pieces.leading = Some(curve::line(point, point));
        }
        Ok(pieces)
    }

    /// Copy the exact pieces between pinned distances. With no destination,
    /// return the required count. A short destination is never partially written.
    pub fn copy_segment(
        &self,
        contour: u32,
        start: f32,
        stop: f32,
        output: Option<&mut [PathSegment]>,
    ) -> Result<usize, E> {
        let pieces = self.pieces(contour, start, stop)?;
        let count = pieces.count();
        if let Some(output) = output {
            let output = output
                .get_mut(..count)
                .ok_or(E::InsufficientBuffer { required: count })?;
            for (dst, src) in output.iter_mut().zip(pieces.iter(&self.segments)) {
                *dst = src;
            }
        }
        Ok(count)
    }

    /// Own the exact original analytic segment pieces. Empty numeric ranges
    /// return a point line or no segments according to the native query rules.
    pub fn segment(&self, contour: u32, start: f32, stop: f32) -> Result<Vec<PathSegment>, E> {
        let pieces = self.pieces(contour, start, stop)?;
        let mut output = Vec::new();
        output
            .try_reserve_exact(pieces.count())
            .map_err(|_| E::OutOfMemory)?;
        output.extend(pieces.iter(&self.segments));
        Ok(output)
    }
}

struct Location {
    segment: usize,
    t: f64,
}

#[derive(Default)]
struct Pieces {
    leading: Option<PathSegment>,
    middle: Range<usize>,
    trailing: Option<PathSegment>,
}
impl Pieces {
    fn count(&self) -> usize {
        usize::from(self.leading.is_some())
            + self.middle.len()
            + usize::from(self.trailing.is_some())
    }

    fn iter<'a>(&'a self, segments: &'a [PathSegment]) -> impl Iterator<Item = PathSegment> + 'a {
        self.leading
            .into_iter()
            .chain(segments[self.middle.clone()].iter().copied())
            .chain(self.trailing)
    }
}
