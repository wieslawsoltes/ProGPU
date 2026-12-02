//! Neutral hole bridges and ordered ear clipping.
use super::{Affine2d, E, FillRule, NativeGeometryPath, Point, World, append, outline, polygon};
use polygon::{Relation, Segment};

impl NativeGeometryPath {
    /// Tessellate the filled geometry after applying the world transform.
    ///
    /// The result retains original triangle emission order and includes holes
    /// resolved through the native outline and bridge rules.
    pub fn tessellate(
        &self,
        fill_rule: u32,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<Vec<[Point; 3]>, E> {
        let fill = FillRule::new(fill_rule)?;
        let contours = outline(self, fill, tolerance, World::new(world)?)?;
        tessellate(&contours)
    }

    /// Copy the native triangle prefix into caller storage. A short slice
    /// reports the full required count after writing the available prefix.
    pub fn tessellate_into(
        &self,
        fill_rule: u32,
        tolerance: f32,
        world: Option<Affine2d>,
        destination: &mut [[Point; 3]],
    ) -> Result<usize, E> {
        let triangles = self.tessellate(fill_rule, tolerance, world)?;
        let required = triangles.len();
        let count = required.min(destination.len());
        destination[..count].copy_from_slice(&triangles[..count]);
        if count < required {
            return Err(E::InsufficientBuffer { required });
        }
        Ok(required)
    }
}

fn tessellate(contours: &[Vec<Point>]) -> Result<Vec<[Point; 3]>, E> {
    let count = contours.len();
    let mut areas = Vec::new();
    let mut scales = Vec::new();
    let mut holes: Vec<Vec<usize>> = Vec::new();
    let mut right_edges = Vec::new();
    areas.try_reserve_exact(count).map_err(|_| E::OutOfMemory)?;
    scales
        .try_reserve_exact(count)
        .map_err(|_| E::OutOfMemory)?;
    holes.try_reserve_exact(count).map_err(|_| E::OutOfMemory)?;
    right_edges
        .try_reserve_exact(count)
        .map_err(|_| E::OutOfMemory)?;
    holes.resize_with(count, Vec::new);
    for points in contours {
        let area = polygon::area(points);
        if !area.is_finite() || area == 0.0 {
            return Err(E::Unsupported);
        }
        areas.push(area);
        scales.push(polygon::scale(points));
        right_edges.push(points.iter().map(|p| p.x).fold(f32::NEG_INFINITY, f32::max));
    }

    for (hole, &area) in areas.iter().enumerate() {
        if area > 0.0 {
            continue;
        }
        let mut owner_area = f64::INFINITY;
        let mut owner = None;
        for (outer, &area) in areas.iter().enumerate() {
            if area > 0.0
                && area < owner_area
                && polygon::classify(&contours[outer], contours[hole][0], scales[outer])
                    == Relation::Inside
            {
                owner = Some(outer);
                owner_area = area;
            }
        }
        append(&mut holes[owner.ok_or(E::Unsupported)?], hole)?;
    }

    let mut triangles = Vec::new();
    for (index, points) in contours.iter().enumerate() {
        if areas[index] <= 0.0 {
            continue;
        }
        let mut outer = Vec::new();
        outer
            .try_reserve_exact(points.len())
            .map_err(|_| E::OutOfMemory)?;
        outer.extend_from_slice(points);
        holes[index].sort_unstable_by(|&a, &b| {
            right_edges[b]
                .partial_cmp(&right_edges[a])
                .expect("finite contour")
        });
        for &hole in &holes[index] {
            bridge(&mut outer, &contours[hole], scales[hole])?;
        }
        clip(outer, &mut triangles)?;
    }
    if triangles.len() > u32::MAX as usize {
        return Err(E::OutOfMemory);
    }
    Ok(triangles)
}

fn bridge(outer: &mut Vec<Point>, hole: &[Point], hole_scale: f64) -> Result<(), E> {
    if outer.len() < 3 || hole.len() < 3 {
        return Err(E::InvalidArgument);
    }
    let mut anchor = 0;
    for (index, point) in hole.iter().enumerate().skip(1) {
        let best = hole[anchor];
        if point.x > best.x || (point.x == best.x && point.y < best.y) {
            anchor = index;
        }
    }
    let start = hole[anchor];
    let mut nearest = f64::INFINITY;
    let mut nearest_edge = None;
    for (index, edge) in polygon::edges(outer) {
        if let Some(x) = polygon::horizontal_crossing(edge, start.y) {
            if x >= f64::from(start.x) && x < nearest {
                nearest = x;
                nearest_edge = Some(index);
            }
        }
    }
    let edge = nearest_edge.ok_or(E::Unsupported)?;
    let next = (edge + 1) % outer.len();
    let end = Point {
        x: nearest as f32,
        y: start.y,
    };
    let tolerance =
        polygon::tolerance(polygon::scale(outer), end).max(polygon::tolerance(hole_scale, start));
    let bridge = if polygon::same(end, outer[edge], tolerance) {
        edge
    } else {
        if !polygon::same(end, outer[next], tolerance) {
            outer.try_reserve(1).map_err(|_| E::OutOfMemory)?;
            outer.insert(next, end);
        }
        next
    };
    if polygon::same(start, outer[bridge], tolerance) {
        return Err(E::Unsupported);
    }
    let mut merged = Vec::new();
    merged
        .try_reserve_exact(outer.len() + hole.len() + 2)
        .map_err(|_| E::OutOfMemory)?;
    merged.extend_from_slice(&outer[..=bridge]);
    merged.extend_from_slice(&hole[anchor..]);
    merged.extend_from_slice(&hole[..anchor]);
    merged.push(start);
    merged.push(outer[bridge]);
    merged.extend_from_slice(&outer[bridge + 1..]);
    *outer = merged;
    Ok(())
}

fn clip(mut points: Vec<Point>, triangles: &mut Vec<[Point; 3]>) -> Result<(), E> {
    points.dedup();
    if points.len() > 1 && points.first() == points.last() {
        let _ = points.pop();
    }
    while points.len() >= 3 {
        let collinear = (0..points.len()).find(|&index| {
            let [a, b, c] = neighborhood(&points, index);
            polygon::triangle([a, b], c) == 0.0
        });
        let Some(index) = collinear else {
            break;
        };
        points.remove(index);
    }
    let area = polygon::area(&points);
    if points.len() < 3 || area == 0.0 {
        return Ok(());
    }

    let mut remaining = Vec::new();
    remaining
        .try_reserve_exact(points.len())
        .map_err(|_| E::OutOfMemory)?;
    remaining.extend(0..points.len());
    triangles
        .try_reserve(points.len() - 2)
        .map_err(|_| E::OutOfMemory)?;

    let ccw = area > 0.0;
    while remaining.len() > 3 {
        let (index, ear) = next_ear(&points, &remaining, ccw).ok_or(E::Unsupported)?;
        triangles.push(ear);
        remaining.remove(index);
    }
    triangles.push([
        points[remaining[0]],
        points[remaining[1]],
        points[remaining[2]],
    ]);
    Ok(())
}

fn next_ear(
    points: &[Point],
    remaining: &[usize],
    counter_clockwise: bool,
) -> Option<(usize, [Point; 3])> {
    for index in 0..remaining.len() {
        let [a, b, c] = neighborhood(remaining, index).map(|p| points[p]);
        let turn = polygon::triangle([a, b], c);
        let convex = if counter_clockwise {
            turn > 0.0
        } else {
            turn < 0.0
        };
        if !convex {
            continue;
        }
        let ear = [a, b, c];
        let has_vertex = remaining.iter().any(|&candidate| {
            let point = points[candidate];
            !ear.contains(&point) && inside(point, [[a, b], [b, c], [c, a]], counter_clockwise)
        });
        if !has_vertex {
            return Some((index, ear));
        }
    }
    None
}

fn neighborhood<T: Copy>(values: &[T], index: usize) -> [T; 3] {
    let n = values.len();
    [
        values[(index + n - 1) % n],
        values[index],
        values[(index + 1) % n],
    ]
}

fn inside(point: Point, edges: [Segment; 3], counter_clockwise: bool) -> bool {
    edges.into_iter().all(|edge| {
        let turn = polygon::triangle(edge, point);
        if counter_clockwise {
            turn >= 0.0
        } else {
            turn <= 0.0
        }
    })
}
