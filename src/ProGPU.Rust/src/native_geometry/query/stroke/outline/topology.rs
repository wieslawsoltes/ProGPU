//! Neutral simple-ring admission and inset validation.
use super::{E, Outline, Point, Polyline, append, flatten};

fn cross(a: Point, b: Point, c: Point) -> f64 {
    let [x, y] = flatten::delta(b, a);
    let [u, v] = flatten::delta(c, a);
    x * v - y * u
}

pub(super) fn area(points: &[Point]) -> f64 {
    let mut result = 0.0;
    for (index, current) in points.iter().enumerate() {
        let next = points[(index + 1) % points.len()];
        result +=
            f64::from(current.x) * f64::from(next.y) - f64::from(next.x) * f64::from(current.y);
    }
    result
}

fn proper_intersection(a: Point, b: Point, c: Point, d: Point) -> bool {
    let opposite = |x: f64, y: f64| (x > 0.0 && y < 0.0) || (x < 0.0 && y > 0.0);
    opposite(cross(a, b, c), cross(a, b, d)) && opposite(cross(c, d, a), cross(c, d, b))
}

fn simple(points: &[Point]) -> bool {
    let n = points.len();
    for first in 0..n {
        let end = (first + 1) % n;
        for second in first + 1..n {
            let other_end = (second + 1) % n;
            if end != second
                && other_end != first
                && proper_intersection(
                    points[first],
                    points[end],
                    points[second],
                    points[other_end],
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
        let turn = cross(points[(i + n - 1) % n], points[i], points[(i + 1) % n]);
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
    let value = area(&polyline.points);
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
        let mut line = |_, end| {
            if points.last() != Some(&end) {
                append(&mut points, end)?;
            }
            Ok(())
        };
        if let Some([a, b]) = edge.cubic {
            flatten::flatten_cubic([current, a, b, edge.end], tolerance_sq, 0.0, 0, &mut line)?;
        } else {
            line(current, edge.end)?;
        }
        current = edge.end;
    }
    while points.len() > 1 && points.first() == points.last() {
        let _ = points.pop();
    }
    points.dedup();
    if points.len() < 3 {
        return Err(E::Unsupported);
    }
    let area = area(&points);
    if !area.is_finite() || area == 0.0 {
        return Err(E::Unsupported);
    }
    if area < 0.0 {
        points.reverse();
    }
    if !simple(&points) {
        return Err(E::Unsupported);
    }
    Ok(points)
}

pub(super) fn covers(polygon: &[Point], point: Point) -> bool {
    let mut scale = 1.0f64
        .max(f64::from(point.x).abs())
        .max(f64::from(point.y).abs());
    for p in polygon {
        scale = scale.max(f64::from(p.x).abs()).max(f64::from(p.y).abs());
    }
    let coordinate_tolerance = 64.0 * f64::from(f32::EPSILON) * scale;
    let n = polygon.len();
    for i in 0..n {
        let start = polygon[i];
        let end = polygon[(i + 1) % n];
        let [x, y] = flatten::delta(end, start);
        let tolerance = coordinate_tolerance * 1.0f64.max(x.hypot(y));
        if cross(start, end, point).abs() <= tolerance {
            let [u, v] = flatten::delta(point, start);
            let projection = u * x + v * y;
            if projection >= -tolerance && projection <= x * x + y * y + tolerance {
                return true;
            }
        }
    }
    let mut inside = false;
    for i in 0..n {
        let start = polygon[(i + n - 1) % n];
        let end = polygon[i];
        if (start.y > point.y) != (end.y > point.y) {
            let [x, y] = flatten::delta(end, start);
            let crossing = f64::from(start.x) + (f64::from(point.y) - f64::from(start.y)) * x / y;
            if crossing > f64::from(point.x) {
                inside = !inside;
            }
        }
    }
    inside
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
