//! Neutral simple-ring admission and inset validation.
use super::{E, Outline, Point, Polyline, append, flatten};

use crate::native_geometry::query::polygon;

fn simple(points: &[Point]) -> bool {
    let n = points.len();
    for first in 0..n {
        let end = (first + 1) % n;
        for second in first + 1..n {
            let other_end = (second + 1) % n;
            if end != second
                && other_end != first
                && polygon::intersects(
                    [points[first], points[end]],
                    [points[second], points[other_end]],
                )
            {
                return false;
            }
        }
    }
    true
}

pub(super) fn convex(points: &[Point]) -> bool {
    if points.len() < 3 {
        return false;
    }
    let n = points.len();
    let mut direction = 0.0;
    for i in 0..n {
        let turn = polygon::triangle([points[(i + n - 1) % n], points[i]], points[(i + 1) % n]);
        if turn == 0.0 {
            return false;
        }
        if direction == 0.0 {
            direction = turn;
        } else if (direction < 0.0) != (turn < 0.0) {
            return false;
        }
    }
    true
}

pub(super) fn orient_closed(polyline: &mut Polyline) -> bool {
    let value = polygon::area(&polyline.points);
    if !value.is_finite() || value == 0.0 {
        return false;
    }
    if value < 0.0 {
        polyline.points.reverse();
        polyline.round.reverse();
    }
    simple(&polyline.points)
}

pub(super) fn preserves_edges(source: &[Point], inset: &[Point]) -> bool {
    if source.len() < 3 || source.len() != inset.len() {
        return false;
    }
    let n = source.len();
    (0..n).all(|i| {
        let next = (i + 1) % n;
        let [a, b] = flatten::delta(source[next], source[i]);
        let [c, d] = flatten::delta(inset[next], inset[i]);
        a * c + b * d > 0.0
    })
}

pub(super) fn flattened(outline: &Outline, tolerance_sq: f64) -> Result<Vec<Point>, E> {
    let mut points = Vec::new();
    append(&mut points, outline.start)?;
    let mut current = outline.start;
    for edge in &outline.edges {
        let mut line = |_, end| polygon::push_point(&mut points, end);
        if let Some([a, b]) = edge.cubic {
            flatten::flatten_cubic([current, a, b, edge.end], tolerance_sq, 0.0, 0, &mut line)?;
        } else {
            line(current, edge.end)?;
        }
        current = edge.end;
    }
    if normalize_simple(&mut points) {
        Ok(points)
    } else {
        Err(E::Unsupported)
    }
}

pub(super) fn normalize_simple(points: &mut Vec<Point>) -> bool {
    polygon::drop_closure(points);
    points.dedup();
    if points.len() < 3 {
        return false;
    }
    let area = polygon::area(points);
    if !area.is_finite() || area == 0.0 {
        return false;
    }
    if area < 0.0 {
        points.reverse();
    }
    simple(points)
}

pub(super) fn collapsed(points: &[Point], width: f32) -> bool {
    let mut min = [f32::MAX; 2];
    let mut max = [-f32::MAX; 2];
    for point in points {
        let p = [point.x, point.y];
        for i in 0..2 {
            if p[i] < min[i] {
                min[i] = p[i];
            }
            if max[i] < p[i] {
                max[i] = p[i];
            }
        }
    }
    (0..2).any(|axis| f64::from(width) >= f64::from(max[axis]) - f64::from(min[axis]))
}
