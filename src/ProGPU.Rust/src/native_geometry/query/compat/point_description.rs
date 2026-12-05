//! PathGeometry1 point-and-segment query, with its original midpoint lane.
use super::{Affine2d, E, NativeRecordedPath, Point, World, closed, flatten, tolerance_sq};
use crate::native_geometry::append;

/// Point, unit tangent and public segment identity from a recorded path.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativePathPointDescription {
    /// The position at the requested distance in the selected query frame.
    pub point: Point,
    /// The unit tangent of the selected flattened edge.
    pub unit_tangent: Point,
    /// The original public segment index at the end of the selected interval.
    pub end_segment: u32,
    /// The index of the source figure containing that segment.
    pub end_figure: u32,
    /// Path distance through the end of the selected source segment.
    pub length_to_end_segment: f32,
}

#[derive(Clone, Copy)]
struct Edge {
    points: [Point; 2],
    segment: u32,
    figure: u32,
}

impl Edge {
    fn delta(self) -> [f64; 2] {
        flatten::delta(self.points[1], self.points[0])
    }

    fn length(self) -> f64 {
        let [x, y] = self.delta();
        x.hypot(y)
    }
}

impl NativeRecordedPath {
    /// Traverse the original public segment inventory starting at an inclusive
    /// segment index. The returned length includes earlier figures.
    pub fn compute_point_and_segment_at_length(
        &self,
        length: f32,
        start_segment: u32,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<NativePathPointDescription, E> {
        if !length.is_finite() || start_segment >= self.segment_count() {
            return Err(E::InvalidArgument);
        }
        let tolerance = tolerance_sq(tolerance)?;
        let world = World::new(world)?;
        let path = self.geometry();
        let mut edges = Vec::new();
        let reserve = path
            .edges
            .len()
            .checked_mul(2)
            .and_then(|n| n.checked_add(path.figures.len()))
            .ok_or(E::OutOfMemory)?;
        edges
            .try_reserve_exact(reserve)
            .map_err(|_| E::OutOfMemory)?;
        let mut public_base = 0u32;
        for (index, figure) in path.figures.iter().enumerate() {
            let figure_index = u32::try_from(index).map_err(|_| E::OutOfMemory)?;
            let start = world.point(figure.start)?;
            let end = flatten::visit_curves(path, figure, world, start, false, |piece| {
                let edge = piece.endpoints;
                let segment = public_base + edge.segment as u32;
                let mut emit = |first, last| {
                    append(
                        &mut edges,
                        Edge {
                            points: [first, last],
                            segment,
                            figure: figure_index,
                        },
                    )
                };
                if let Some([a, b]) = piece.controls {
                    subdivide([edge.start, a, b, edge.end], tolerance, 0, &mut emit)
                } else {
                    emit(edge.start, edge.end)
                }
            })?;
            public_base += figure.edges.len() as u32;
            if closed(figure.flags) {
                if end != start {
                    append(
                        &mut edges,
                        Edge {
                            points: [end, start],
                            segment: public_base,
                            figure: figure_index,
                        },
                    )?;
                }
                public_base += 1;
            }
        }

        let length = if length < 0.0 { 0.0 } else { length };
        let (point, unit_tangent, end) = select(&edges, start_segment, f64::from(length))?;
        let mut length_to_end = 0.0;
        for &candidate in &edges {
            let length = candidate.length();
            length_to_end += length;
            if candidate.segment > end.segment {
                // Keep the source's final add and subtract as two operations.
                length_to_end -= length;
                break;
            }
        }
        if !length_to_end.is_finite() || length_to_end > f64::from(f32::MAX) {
            return Err(E::InvalidArgument);
        }
        Ok(NativePathPointDescription {
            point,
            unit_tangent,
            end_segment: end.segment,
            end_figure: end.figure,
            length_to_end_segment: length_to_end as f32,
        })
    }
}

fn select(
    edges: &[Edge],
    start_segment: u32,
    mut remaining: f64,
) -> Result<(Point, Point, Edge), E> {
    let mut last = None;
    for &edge in edges {
        if edge.segment < start_segment {
            continue;
        }
        let [dx, dy] = edge.delta();
        let length = dx.hypot(dy);
        if length == 0.0 {
            continue;
        }
        let tangent = Point {
            x: (dx / length) as f32,
            y: (dy / length) as f32,
        };
        if remaining <= length {
            let ratio = remaining / length;
            let start = edge.points[0];
            let point = Point {
                x: (f64::from(start.x) + dx * ratio) as f32,
                y: (f64::from(start.y) + dy * ratio) as f32,
            };
            return Ok((point, tangent, edge));
        }
        remaining -= length;
        last = Some((edge.points[1], tangent, edge));
    }
    last.ok_or(E::InvalidArgument)
}

fn midpoint(a: Point, b: Point) -> Point {
    Point {
        x: (a.x + b.x) * 0.5,
        y: (a.y + b.y) * 0.5,
    }
}

fn subdivide(
    [start, a, b, end]: [Point; 4],
    tolerance: f64,
    depth: u8,
    emit: &mut impl FnMut(Point, Point) -> Result<(), E>,
) -> Result<(), E> {
    if depth == 20
        || (flatten::distance_to_line_sq(a, start, end) <= tolerance
            && flatten::distance_to_line_sq(b, start, end) <= tolerance)
    {
        return emit(start, end);
    }
    let p01 = midpoint(start, a);
    let p12 = midpoint(a, b);
    let p23 = midpoint(b, end);
    let p012 = midpoint(p01, p12);
    let p123 = midpoint(p12, p23);
    let middle = midpoint(p012, p123);
    subdivide([start, p01, p012, middle], tolerance, depth + 1, emit)?;
    subdivide([middle, p123, p23, end], tolerance, depth + 1, emit)
}
