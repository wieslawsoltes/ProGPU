//! Portable rectangular comparison and bounded orthogonal and affine Boolean sinks.
use super::rectangle;
use super::{
    E, NativeFillMode, NativeGeometryRect, NativeGeometryRelation, NativeSimplifiedGeometrySink,
    Point, flatten,
};
use crate::native_geometry::query::{arrangement::Combination, polygon};
use polygon::{Relation, Segment};
use std::f64::consts::TAU;

pub(super) fn compare(first: [Point; 4], second: [Point; 4]) -> Result<NativeGeometryRelation, E> {
    let a = polygon::area(&first);
    let b = polygon::area(&second);
    if a == 0.0 || b == 0.0 {
        return Err(E::Unsupported);
    }
    let contains = |rectangle: &[Point; 4], orientation: f64, point: Point| {
        polygon::edges(rectangle).all(|(_, edge)| {
            let cross = polygon::triangle(edge, point);
            !((orientation > 0.0 && cross < 0.0) || (orientation < 0.0 && cross > 0.0))
        })
    };
    if first.into_iter().all(|point| contains(&second, b, point)) {
        return Ok(NativeGeometryRelation::IsContained);
    }
    if second.into_iter().all(|point| contains(&first, a, point)) {
        return Ok(NativeGeometryRelation::Contains);
    }
    for axes in [&first, &second] {
        for (_, edge) in polygon::edges(axes) {
            let [x, y] = polygon::direction(edge);
            let ranges = [&first, &second].map(|points| {
                let mut projection = points
                    .iter()
                    .map(|p| f64::from(p.x) * -y + f64::from(p.y) * x);
                let first = projection.next().expect("rectangle projection");
                projection.fold([first; 2], |[min, max], value| {
                    [min.min(value), max.max(value)]
                })
            });
            if ranges[0][1] < ranges[1][0] || ranges[1][1] < ranges[0][0] {
                return Ok(NativeGeometryRelation::Disjoint);
            }
        }
    }
    Ok(NativeGeometryRelation::Overlap)
}

pub(super) fn orthogonal(
    first: NativeGeometryRect,
    second: NativeGeometryRect,
    mode: Combination,
    sink: &mut impl NativeSimplifiedGeometrySink,
) -> Result<(), E> {
    if !rectangle::positive(first) || !rectangle::positive(second) {
        return Err(E::Unsupported);
    }
    let (x_values, x_count) = sorted_axis([first.left, first.right, second.left, second.right]);
    let (y_values, y_count) = sorted_axis([first.top, first.bottom, second.top, second.bottom]);
    let width = x_count - 1;
    let height = y_count - 1;
    let mut selected = [[false; 3]; 3];
    for y in 0..height {
        let cy = (f64::from(y_values[y]) + f64::from(y_values[y + 1])) * 0.5;
        for x in 0..width {
            let cx = (f64::from(x_values[x]) + f64::from(x_values[x + 1])) * 0.5;
            let inside = |r: NativeGeometryRect| {
                cx > f64::from(r.left)
                    && cx < f64::from(r.right)
                    && cy > f64::from(r.top)
                    && cy < f64::from(r.bottom)
            };
            selected[y][x] = mode.inside([inside(first), inside(second)], false);
        }
    }
    let (labels, count) = label_cells(selected, width, height);
    sink.set_fill_mode(NativeFillMode::Alternate);
    sink.set_segment_flags(1);
    for label in 0..count {
        let mut edges = [GridEdge::default(); 36];
        let length = grid_boundary(&labels, label, width, height, &mut edges);
        let edges = &mut edges[..length];
        for index in 0..edges.len() {
            if edges[index].used {
                continue;
            }
            let mut contour = [[0; 2]; 36];
            let length = trace_grid(edges, index, &mut contour)?;
            let grid = &contour[..length];
            let mut points = [Point::default(); 36];
            let mut count = 0;
            for (index, &[x, y]) in grid.iter().enumerate() {
                let previous = grid[(index + grid.len() - 1) % grid.len()];
                let next = grid[(index + 1) % grid.len()];
                let vertical = previous[0] == x && x == next[0];
                let horizontal = previous[1] == y && y == next[1];
                if !vertical && !horizontal {
                    points[count] = Point {
                        x: x_values[x],
                        y: y_values[y],
                    };
                    count += 1;
                }
            }
            if count < 4 {
                return Err(E::InternalError);
            }
            emit(&points[..count], sink);
        }
    }
    Ok(())
}

fn sorted_axis(mut coordinates: [f32; 4]) -> ([f32; 4], usize) {
    coordinates.sort_by(|a, b| a.partial_cmp(b).expect("finite rectangle coordinates"));
    let mut count = 1;
    for index in 1..coordinates.len() {
        let value = coordinates[index];
        if coordinates[count - 1] != value {
            coordinates[count] = value;
            count += 1;
        }
    }
    (coordinates, count)
}

fn label_cells(selected: [[bool; 3]; 3], width: usize, height: usize) -> ([[u8; 3]; 3], u8) {
    let mut labels = [[u8::MAX; 3]; 3];
    let mut count = 0;
    for y in 0..height {
        for x in 0..width {
            if !selected[y][x] || labels[y][x] != u8::MAX {
                continue;
            }
            let mut queue = [[0; 2]; 9];
            queue[0] = [x, y];
            labels[y][x] = count;
            let mut first = 0;
            let mut last = 1;
            while first < last {
                let [x, y] = queue[first];
                first += 1;
                for [dx, dy] in [[-1, 0], [1, 0], [0, -1], [0, 1]] {
                    let nx = x as isize + dx;
                    let ny = y as isize + dy;
                    if nx < 0 || nx >= width as isize || ny < 0 || ny >= height as isize {
                        continue;
                    }
                    let (nx, ny) = (nx as usize, ny as usize);
                    if selected[ny][nx] && labels[ny][nx] == u8::MAX {
                        labels[ny][nx] = count;
                        queue[last] = [nx, ny];
                        last += 1;
                    }
                }
            }
            count += 1;
        }
    }
    (labels, count)
}

#[derive(Clone, Copy, Default)]
struct GridEdge {
    points: [[usize; 2]; 2],
    used: bool,
}

fn grid_boundary(
    labels: &[[u8; 3]; 3],
    label: u8,
    width: usize,
    height: usize,
    edges: &mut [GridEdge; 36],
) -> usize {
    let mut count = 0;
    let mut append = |a, b| {
        edges[count] = GridEdge {
            points: [a, b],
            used: false,
        };
        count += 1;
    };
    for y in 0..height {
        for x in 0..width {
            if labels[y][x] != label {
                continue;
            }
            let a = [x, y];
            let b = [x + 1, y];
            let c = [x + 1, y + 1];
            let d = [x, y + 1];
            if y == 0 || labels[y - 1][x] != label {
                append(a, b);
            }
            if x + 1 == width || labels[y][x + 1] != label {
                append(b, c);
            }
            if y + 1 == height || labels[y + 1][x] != label {
                append(c, d);
            }
            if x == 0 || labels[y][x - 1] != label {
                append(d, a);
            }
        }
    }
    count
}

fn trace_grid(
    edges: &mut [GridEdge],
    index: usize,
    vertices: &mut [[usize; 2]; 36],
) -> Result<usize, E> {
    let first = edges[index].points[0];
    vertices[0] = first;
    let mut count = 1;
    let mut current = index;
    loop {
        edges[current].used = true;
        let end = edges[current].points[1];
        if end == first {
            return Ok(count);
        }
        let vertex = vertices.get_mut(count).ok_or(E::InternalError)?;
        *vertex = end;
        count += 1;
        current = edges
            .iter()
            .position(|edge| !edge.used && edge.points[0] == end)
            .ok_or(E::InternalError)?;
    }
}

fn emit(points: &[Point], sink: &mut impl NativeSimplifiedGeometrySink) {
    sink.begin_figure(points[0], true);
    sink.add_lines(&points[1..]);
    sink.add_lines(&points[..1]);
    sink.end_figure(true);
}

const PARAMETER_TOLERANCE: f64 = 1.0e-10;

#[derive(Clone, Copy)]
struct Parameters {
    values: [f64; 8],
    count: usize,
}

impl Parameters {
    const ENDPOINTS: Self = Self {
        values: [0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0],
        count: 2,
    };

    fn add(&mut self, value: f64) -> Result<(), E> {
        let value = value.clamp(0.0, 1.0);
        if self.values[..self.count]
            .iter()
            .any(|entry| (entry - value).abs() <= PARAMETER_TOLERANCE)
        {
            return Ok(());
        }
        *self.values.get_mut(self.count).ok_or(E::Unsupported)? = value;
        self.count += 1;
        Ok(())
    }

    fn sorted(&mut self) -> &[f64] {
        let values = &mut self.values[..self.count];
        values.sort_unstable_by(f64::total_cmp);
        values
    }
}

#[derive(Clone, Copy, Default)]
struct DirectedEdge {
    segment: Segment,
    used: bool,
}

pub(super) fn affine(
    mut first: [Point; 4],
    mut second: [Point; 4],
    mode: Combination,
    sink: &mut impl NativeSimplifiedGeometrySink,
) -> Result<(), E> {
    if polygon::area(&first) == 0.0 || polygon::area(&second) == 0.0 {
        return Err(E::Unsupported);
    }
    for points in [&mut first, &mut second] {
        if polygon::area(points) < 0.0 {
            points.reverse();
        }
    }
    let mut first_params = [Parameters::ENDPOINTS; 4];
    let mut second_params = [Parameters::ENDPOINTS; 4];
    for (a_index, a) in polygon::edges(&first) {
        for (b_index, b) in polygon::edges(&second) {
            intersect(
                a,
                b,
                &mut first_params[a_index],
                &mut second_params[b_index],
            )?;
        }
    }

    let scale = polygon::scale(&first).max(polygon::scale(&second));
    let mut edges = [DirectedEdge::default(); 64];
    let mut count = 0;
    for (operand, (source, other, params)) in [
        (&first, &second, &mut first_params),
        (&second, &first, &mut second_params),
    ]
    .into_iter()
    .enumerate()
    {
        let other_scale = polygon::scale(other);
        for (index, edge) in polygon::edges(source) {
            for pair in params[index].sorted().windows(2) {
                let start = pair[0];
                let end = pair[1];
                if end - start <= PARAMETER_TOLERANCE {
                    continue;
                }
                let start_point = polygon::interpolate(edge, start);
                let end_point = polygon::interpolate(edge, end);
                let midpoint = polygon::interpolate(edge, (start + end) * 0.5);
                let [other_left, other_right] =
                    classify_sides(other, [start_point, end_point], midpoint, other_scale)?;
                let on_left = mode.inside([true, other_left], operand != 0);
                let on_right = mode.inside([false, other_right], operand != 0);
                if on_left != on_right {
                    let pair = if on_left {
                        [start_point, end_point]
                    } else {
                        [end_point, start_point]
                    };
                    append_edge(&mut edges, &mut count, pair, scale)?;
                }
            }
        }
    }

    let mut contours = [[Point::default(); 64]; 8];
    let mut lengths = [0; 8];
    let mut used = 0;
    let edges = &mut edges[..count];
    for index in 0..edges.len() {
        if edges[index].used {
            continue;
        }
        let out = contours.get_mut(used).ok_or(E::Unsupported)?;
        lengths[used] = trace_affine(edges, index, scale, out)?;
        used += 1;
    }
    sink.set_fill_mode(NativeFillMode::Alternate);
    sink.set_segment_flags(1);
    for (points, &length) in contours[..used].iter().zip(&lengths) {
        emit(&points[..length], sink);
    }
    Ok(())
}

fn tolerance(scale: f64, point: Point) -> f64 {
    32.0 * f64::from(f32::EPSILON) * scale.max(polygon::anchor_scale(point))
}

fn intersect(
    a: Segment,
    b: Segment,
    first: &mut Parameters,
    second: &mut Parameters,
) -> Result<(), E> {
    let left = polygon::direction(a);
    let right = polygon::direction(b);
    let offset = flatten::delta(b[0], a[0]);
    let denominator = polygon::cross(left, right);
    let range = -PARAMETER_TOLERANCE..=1.0 + PARAMETER_TOLERANCE;
    if denominator == 0.0 {
        if polygon::cross(offset, left) != 0.0 {
            return Ok(());
        }
        let axis = polygon::axis(left);
        if polygon::collinear_overlap(a, b, axis) <= 0.0 {
            return Ok(());
        }
        let [a0, a1] = a.map(|p| polygon::coordinate(p, axis));
        let [b0, b1] = b.map(|p| polygon::coordinate(p, axis));
        for value in [(b0 - a0) / (a1 - a0), (b1 - a0) / (a1 - a0)] {
            if range.contains(&value) {
                first.add(value)?;
            }
        }
        for value in [(a0 - b0) / (b1 - b0), (a1 - b0) / (b1 - b0)] {
            if range.contains(&value) {
                second.add(value)?;
            }
        }
    } else {
        let left_parameter = polygon::cross(offset, right) / denominator;
        let right_parameter = polygon::cross(offset, left) / denominator;
        if range.contains(&left_parameter) && range.contains(&right_parameter) {
            first.add(left_parameter)?;
            second.add(right_parameter)?;
        }
    }
    Ok(())
}

fn classify(points: &[Point; 4], point: Point, coordinate_tolerance: f64) -> Relation {
    let mut boundary = false;
    for (_, edge) in polygon::edges(points) {
        let [x, y] = polygon::direction(edge);
        let limit = coordinate_tolerance * 1.0f64.max(x.hypot(y));
        let cross = polygon::triangle(edge, point);
        if cross < -limit {
            return Relation::Outside;
        }
        boundary |= cross.abs() <= limit;
    }
    if boundary {
        Relation::Boundary
    } else {
        Relation::Inside
    }
}

fn classify_sides(
    other: &[Point; 4],
    source: Segment,
    point: Point,
    scale: f64,
) -> Result<[bool; 2], E> {
    let coordinate_tolerance = tolerance(scale, point);
    let relation = classify(other, point, coordinate_tolerance);
    if relation != Relation::Boundary {
        return Ok([relation == Relation::Inside; 2]);
    }
    let direction = polygon::direction(source);
    for (_, edge) in polygon::edges(other) {
        let [x, y] = polygon::direction(edge);
        let limit = coordinate_tolerance * 1.0f64.max(x.hypot(y));
        if polygon::triangle(edge, point).abs() > limit {
            continue;
        }
        let projection = polygon::dot(flatten::delta(point, edge[0]), [x, y]);
        if projection < -limit || projection > x * x + y * y + limit {
            continue;
        }
        let side = polygon::dot(direction, [x, y]);
        if side != 0.0 {
            let left = side > 0.0;
            return Ok([left, !left]);
        }
    }
    Err(E::Unsupported)
}

fn append_edge(
    edges: &mut [DirectedEdge; 64],
    count: &mut usize,
    segment: Segment,
    scale: f64,
) -> Result<(), E> {
    let limit = tolerance(scale, segment[0]);
    if edges[..*count].iter().any(|edge| {
        polygon::same(edge.segment[0], segment[0], limit)
            && polygon::same(edge.segment[1], segment[1], limit)
    }) {
        return Ok(());
    }
    *edges.get_mut(*count).ok_or(E::Unsupported)? = DirectedEdge {
        segment,
        used: false,
    };
    *count += 1;
    Ok(())
}

fn trace_affine(
    edges: &mut [DirectedEdge],
    index: usize,
    scale: f64,
    points: &mut [Point; 64],
) -> Result<usize, E> {
    let first = edges[index].segment[0];
    let limit = tolerance(scale, first);
    points[0] = first;
    let mut count = 1;
    let mut current = index;
    loop {
        edges[current].used = true;
        let segment = edges[current].segment;
        if polygon::same(segment[1], first, limit) {
            break;
        }
        *points.get_mut(count).ok_or(E::InternalError)? = segment[1];
        count += 1;
        let incoming = polygon::direction(segment);
        let mut best = f64::INFINITY;
        let mut next = None;
        for (index, candidate) in edges.iter().enumerate() {
            if candidate.used || !polygon::same(candidate.segment[0], segment[1], limit) {
                continue;
            }
            let outgoing = polygon::direction(candidate.segment);
            let mut angle =
                polygon::cross(incoming, outgoing).atan2(polygon::dot(incoming, outgoing));
            if angle <= 0.0 {
                angle += TAU;
            }
            if angle < best {
                best = angle;
                next = Some(index);
            }
        }
        current = next.ok_or(E::InternalError)?;
    }
    if count < 3 {
        return Err(E::InternalError);
    }
    Ok(count)
}
