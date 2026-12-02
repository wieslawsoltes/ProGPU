//! Left-first adaptive chord samples in native double precision.
use super::{Curve, E, Sample, Vec2, append};
use crate::native_geometry::{CUBIC, LINE, QUADRATIC, RATIONAL_CUBIC};

const MIN_SPAN: f64 = 1.0 / 1_048_576.0;

pub(super) struct Sampler<'a> {
    samples: &'a mut Vec<Sample>,
    tolerance: f64,
    pub(super) distance: f64,
    segment: usize,
}
impl<'a> Sampler<'a> {
    pub(super) fn new(samples: &'a mut Vec<Sample>, tolerance: f64) -> Self {
        Self {
            samples,
            tolerance,
            distance: 0.0,
            segment: 0,
        }
    }

    pub(super) fn sample(&mut self, curve: &Curve, segment: usize) -> Result<bool, E> {
        self.segment = segment;
        let count = self.samples.len();
        let [p0, p1, p2, _] = curve.points;
        match curve.kind {
            LINE => self.chord(p0, p1, 1.0)?,
            QUADRATIC => self.quadratic([p0, p1, p2], 0.0, 1.0)?,
            CUBIC => self.cubic(curve.points, 0.0, 1.0)?,
            _ => self.evaluated(curve, 0.0, p0, 1.0, curve.end())?,
        }
        Ok(self.samples.len() > count)
    }

    fn chord(&mut self, from: Vec2, to: Vec2, t: f64) -> Result<(), E> {
        let next = self.distance + (to - from).norm();
        if next > self.distance {
            if self.samples.len() >= u32::MAX as usize {
                return Err(E::OutOfMemory);
            }
            append(
                self.samples,
                Sample {
                    distance: next,
                    t,
                    segment: self.segment,
                },
            )?;
        }
        self.distance = next;
        Ok(())
    }

    fn quadratic(&mut self, points: [Vec2; 3], t0: f64, t1: f64) -> Result<(), E> {
        let [p0, p1, p2] = points;
        let deviation = p1 * 0.5 - (p0 + p2) * 0.25;
        if t1 - t0 >= MIN_SPAN && deviation.x.abs().max(deviation.y.abs()) > self.tolerance {
            let from = p0.midpoint(p1);
            let to = p1.midpoint(p2);
            let middle = from.midpoint(to);
            let half = (t0 + t1) * 0.5;
            self.quadratic([p0, from, middle], t0, half)?;
            self.quadratic([middle, to, p2], half, t1)
        } else {
            self.chord(p0, p2, t1)
        }
    }

    fn cubic(&mut self, points: [Vec2; 4], t0: f64, t1: f64) -> Result<(), E> {
        let [p0, p1, p2, p3] = points;
        if t1 - t0 >= MIN_SPAN
            && (self.exceeds(p1, p0.lerp(p3, 1.0 / 3.0))
                || self.exceeds(p2, p0.lerp(p3, 2.0 / 3.0)))
        {
            let p01 = p0.midpoint(p1);
            let p12 = p1.midpoint(p2);
            let p23 = p2.midpoint(p3);
            let p012 = p01.midpoint(p12);
            let p123 = p12.midpoint(p23);
            let middle = p012.midpoint(p123);
            let half = (t0 + t1) * 0.5;
            self.cubic([p0, p01, p012, middle], t0, half)?;
            self.cubic([middle, p123, p23, p3], half, t1)
        } else {
            self.chord(p0, p3, t1)
        }
    }

    fn evaluated(
        &mut self,
        curve: &Curve,
        t0: f64,
        from: Vec2,
        t1: f64,
        to: Vec2,
    ) -> Result<(), E> {
        let half = (t0 + t1) * 0.5;
        let middle = curve.evaluate(half);
        let mut curvy = self.exceeds(middle, from.midpoint(to));
        let span = t1 - t0;
        if !curvy && curve.kind == RATIONAL_CUBIC {
            curvy = self.exceeds(curve.evaluate(t0 + span / 3.0), from.lerp(to, 1.0 / 3.0))
                || self.exceeds(
                    curve.evaluate(t0 + span * 2.0 / 3.0),
                    from.lerp(to, 2.0 / 3.0),
                );
        }
        if span >= MIN_SPAN && curvy {
            self.evaluated(curve, t0, from, half, middle)?;
            self.evaluated(curve, half, middle, t1, to)
        } else {
            self.chord(from, to, t1)
        }
    }

    fn exceeds(&self, point: Vec2, reference: Vec2) -> bool {
        let delta = point - reference;
        delta.x.abs().max(delta.y.abs()) > self.tolerance
    }
}
