//! Parameter inventories and native directed-boundary tracing.
use super::polygon::{self, Segment, cross, direction, dot};
use super::{E, Point, append};
use std::f64::consts::TAU;

pub(super) const PARAMETER_TOLERANCE: f64 = 1.0e-10;
pub(super) const BOUNDARY_LIMIT: usize = 1 << 20;

#[derive(Default)]
pub(super) struct Parameters(Vec<f64>);
impl Parameters {
    pub(super) fn add(&mut self, parameter: f64) -> Result<(), E> {
        let value = parameter.clamp(0.0, 1.0);
        if value > PARAMETER_TOLERANCE
            && (value - 1.0).abs() > PARAMETER_TOLERANCE
            && !self
                .0
                .iter()
                .any(|p| (p - value).abs() <= PARAMETER_TOLERANCE)
        {
            append(&mut self.0, value)?;
        }
        Ok(())
    }

    pub(super) fn sort(&mut self) {
        self.0.sort_unstable_by(f64::total_cmp);
    }

    pub(super) fn pairs(&self) -> impl Iterator<Item = (f64, f64)> + '_ {
        let starts = std::iter::once(0.0).chain(self.0.iter().copied());
        let ends = self.0.iter().copied().chain(std::iter::once(1.0));
        starts
            .zip(ends)
            .filter(|(start, end)| end - start > PARAMETER_TOLERANCE)
    }
}

pub(super) fn parameters(count: usize) -> Result<Vec<Parameters>, E> {
    let mut result = Vec::new();
    result
        .try_reserve_exact(count)
        .map_err(|_| E::OutOfMemory)?;
    result.resize_with(count, Parameters::default);
    Ok(result)
}

#[derive(Clone, Copy)]
struct DirectedEdge {
    segment: Segment,
    used: bool,
}

#[derive(Default)]
pub(super) struct Boundary {
    edges: Vec<DirectedEdge>,
}
impl Boundary {
    pub(super) fn append(
        &mut self,
        segment: Segment,
        scale: f64,
        budget: &mut usize,
    ) -> Result<(), E> {
        let tolerance = polygon::tolerance(scale, segment[0]);
        if self.edges.iter().any(|edge| {
            polygon::same(edge.segment[0], segment[0], tolerance)
                && polygon::same(edge.segment[1], segment[1], tolerance)
        }) {
            return Ok(());
        }
        if *budget == BOUNDARY_LIMIT {
            return Err(E::OutOfMemory);
        }
        append(
            &mut self.edges,
            DirectedEdge {
                segment,
                used: false,
            },
        )?;
        *budget += 1;
        Ok(())
    }

    pub(super) fn trace(mut self, scale: f64) -> Result<Vec<Vec<Point>>, E> {
        let mut contours = Vec::new();
        for first in 0..self.edges.len() {
            if self.edges[first].used {
                continue;
            }
            let start = self.edges[first].segment[0];
            let tolerance = polygon::tolerance(scale, start);
            let mut points = Vec::new();
            append(&mut points, start)?;
            let mut index = first;
            loop {
                self.edges[index].used = true;
                let segment = self.edges[index].segment;
                if polygon::same(segment[1], start, tolerance) {
                    break;
                }
                if points.len() == BOUNDARY_LIMIT {
                    return Err(E::Unsupported);
                }
                append(&mut points, segment[1])?;
                index = self.next(segment, tolerance).ok_or(E::Unsupported)?;
            }
            if points.len() < 3 {
                return Err(E::Unsupported);
            }
            append(&mut contours, points)?;
        }
        Ok(contours)
    }

    fn next(&self, edge: Segment, tolerance: f64) -> Option<usize> {
        let mut best = f64::INFINITY;
        let mut next = None;
        let incoming = direction(edge);
        for (index, candidate) in self.edges.iter().enumerate() {
            if candidate.used || !polygon::same(candidate.segment[0], edge[1], tolerance) {
                continue;
            }
            let outgoing = direction(candidate.segment);
            let mut angle = cross(incoming, outgoing).atan2(dot(incoming, outgoing));
            if angle <= 0.0 {
                angle += TAU;
            }
            if angle < best {
                next = Some(index);
                best = angle;
            }
        }
        next
    }
}
