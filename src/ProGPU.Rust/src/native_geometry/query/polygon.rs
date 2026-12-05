//! Original neutral polygon arithmetic and ordered four-lane edge candidates.
use super::{E, Point, append, flatten::delta};
use wide::{CmpGe, CmpLe, f32x4};

pub(super) type Segment = [Point; 2];

pub(super) fn edges(points: &[Point]) -> impl Iterator<Item = (usize, Segment)> + '_ {
    let count = points.len();
    points
        .iter()
        .enumerate()
        .map(move |(index, &start)| (index, [start, points[(index + 1) % count]]))
}

pub(super) fn area(points: &[Point]) -> f64 {
    let mut result = 0.0;
    for (_, [a, b]) in edges(points) {
        result += f64::from(a.x) * f64::from(b.y) - f64::from(b.x) * f64::from(a.y);
    }
    result
}

pub(super) fn dot([ax, ay]: [f64; 2], [bx, by]: [f64; 2]) -> f64 {
    ax * bx + ay * by
}

pub(super) fn cross([ax, ay]: [f64; 2], [bx, by]: [f64; 2]) -> f64 {
    ax * by - ay * bx
}

pub(super) fn triangle([start, end]: Segment, point: Point) -> f64 {
    cross(delta(end, start), delta(point, start))
}

pub(super) fn direction([start, end]: Segment) -> [f64; 2] {
    delta(end, start)
}

pub(super) fn intersects(a: Segment, b: Segment) -> bool {
    let opposite = |x, y| (x > 0.0 && y < 0.0) || (x < 0.0 && y > 0.0);
    opposite(triangle(a, b[0]), triangle(a, b[1])) && opposite(triangle(b, a[0]), triangle(b, a[1]))
}

pub(super) fn on_closed_segment(segment: Segment, point: Point) -> bool {
    if triangle(segment, point) != 0.0 {
        return false;
    }
    let d = direction(segment);
    let projection = dot(delta(point, segment[0]), d);
    projection >= 0.0 && projection <= dot(d, d)
}

pub(super) fn collinear_overlap(first: Segment, second: Segment, axis: usize) -> f64 {
    let endpoints = |[a, b]: Segment| {
        if axis == 0 {
            [f64::from(a.x), f64::from(b.x)]
        } else {
            [f64::from(a.y), f64::from(b.y)]
        }
    };
    let [a, b] = endpoints(first);
    let [c, d] = endpoints(second);
    a.max(b).min(c.max(d)) - a.min(b).max(c.min(d))
}

pub(super) fn axis(direction: [f64; 2]) -> usize {
    usize::from(direction[0].abs() < direction[1].abs())
}

pub(super) fn coordinate(point: Point, axis: usize) -> f64 {
    f64::from(if axis == 0 { point.x } else { point.y })
}

pub(super) fn interpolate([start, end]: Segment, parameter: f64) -> Point {
    let [x, y] = delta(end, start);
    Point {
        x: (f64::from(start.x) + x * parameter) as f32,
        y: (f64::from(start.y) + y * parameter) as f32,
    }
}

pub(super) fn same(a: Point, b: Point, tolerance: f64) -> bool {
    let [x, y] = delta(a, b);
    x.abs() <= tolerance && y.abs() <= tolerance
}

pub(super) fn anchor_scale(point: Point) -> f64 {
    f64::from(point.x).abs().max(f64::from(point.y).abs())
}

pub(super) fn scale(points: &[Point]) -> f64 {
    points.iter().copied().map(anchor_scale).fold(1.0, f64::max)
}

pub(super) fn tolerance(scale: f64, point: Point) -> f64 {
    64.0 * f64::from(f32::EPSILON) * scale.max(anchor_scale(point))
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) enum Relation {
    Outside,
    Boundary,
    Inside,
}

pub(super) fn classify(points: &[Point], point: Point, scale: f64) -> Relation {
    let tolerance = tolerance(scale, point);
    for (_, edge) in edges(points) {
        let [dx, dy] = direction(edge);
        let length = dx.hypot(dy);
        let limit = tolerance * 1.0f64.max(length);
        if triangle(edge, point).abs() <= limit {
            let projection = dot(delta(point, edge[0]), [dx, dy]);
            if projection >= -limit && projection <= dx * dx + dy * dy + limit {
                return Relation::Boundary;
            }
        }
    }

    let mut inside = false;
    for index in 0..points.len() {
        let start = points[(index + points.len() - 1) % points.len()];
        let end = points[index];
        if horizontal_crossing([start, end], point.y).is_some_and(|x| x > f64::from(point.x)) {
            inside = !inside;
        }
    }
    if inside {
        Relation::Inside
    } else {
        Relation::Outside
    }
}

pub(super) fn horizontal_crossing([start, end]: Segment, y: f32) -> Option<f64> {
    if (start.y > y) == (end.y > y) {
        return None;
    }
    let [dx, dy] = delta(end, start);
    Some(f64::from(start.x) + (f64::from(y) - f64::from(start.y)) * dx / dy)
}

pub(super) fn drop_closure(points: &mut Vec<Point>) {
    while points.len() > 1 && points.first() == points.last() {
        let _ = points.pop();
    }
}

#[derive(Clone, Copy)]
struct EdgeBounds {
    min_x: f32,
    min_y: f32,
    max_x: f32,
    max_y: f32,
}
impl EdgeBounds {
    const EMPTY: Self = Self {
        min_x: f32::INFINITY,
        min_y: f32::INFINITY,
        max_x: f32::NEG_INFINITY,
        max_y: f32::NEG_INFINITY,
    };

    fn new([a, b]: Segment) -> Self {
        Self {
            min_x: a.x.min(b.x),
            min_y: a.y.min(b.y),
            max_x: a.x.max(b.x),
            max_y: a.y.max(b.y),
        }
    }
}

struct EdgeBlock {
    min_x: f32x4,
    min_y: f32x4,
    max_x: f32x4,
    max_y: f32x4,
}
impl EdgeBlock {
    fn new(bounds: [EdgeBounds; 4]) -> Self {
        Self {
            min_x: f32x4::new(bounds.map(|v| v.min_x)),
            min_y: f32x4::new(bounds.map(|v| v.min_y)),
            max_x: f32x4::new(bounds.map(|v| v.max_x)),
            max_y: f32x4::new(bounds.map(|v| v.max_y)),
        }
    }

    fn overlap_mask(&self, bounds: EdgeBounds) -> u32 {
        (self.min_x.cmp_le(f32x4::splat(bounds.max_x))
            & self.max_x.cmp_ge(f32x4::splat(bounds.min_x))
            & self.min_y.cmp_le(f32x4::splat(bounds.max_y))
            & self.max_y.cmp_ge(f32x4::splat(bounds.min_y)))
        .move_mask() as u32
    }
}

pub(super) struct EdgeCandidates {
    blocks: Vec<EdgeBlock>,
}

impl EdgeCandidates {
    pub(super) fn new(contour: &[Point]) -> Result<Self, E> {
        let mut blocks = Vec::new();
        blocks
            .try_reserve_exact(contour.len().div_ceil(4))
            .map_err(|_| E::OutOfMemory)?;
        let mut bounds = [EdgeBounds::EMPTY; 4];
        for (index, edge) in edges(contour) {
            let lane = index % 4;
            bounds[lane] = EdgeBounds::new(edge);
            if lane == 3 {
                blocks.push(EdgeBlock::new(bounds));
                bounds = [EdgeBounds::EMPTY; 4];
            }
        }
        if !contour.len().is_multiple_of(4) {
            blocks.push(EdgeBlock::new(bounds));
        }
        Ok(Self { blocks })
    }

    pub(super) fn overlapping(&self, segment: Segment) -> impl Iterator<Item = usize> + '_ {
        let bounds = EdgeBounds::new(segment);
        self.blocks
            .iter()
            .enumerate()
            .flat_map(move |(block, value)| {
                let mut mask = value.overlap_mask(bounds);
                std::iter::from_fn(move || {
                    if mask == 0 {
                        return None;
                    }
                    let lane = mask.trailing_zeros() as usize;
                    mask &= mask - 1;
                    Some(block * 4 + lane)
                })
            })
    }
}

pub(super) fn at(points: &[Point], index: usize) -> Segment {
    [points[index], points[(index + 1) % points.len()]]
}

pub(super) fn insert_contact(points: &mut Vec<Point>, point: Point) -> Result<(), E> {
    if points.contains(&point) {
        return Ok(());
    }
    let insertion = edges(points).find_map(|(index, edge)| {
        if triangle(edge, point) != 0.0 {
            return None;
        }
        let d = direction(edge);
        let projection = dot(delta(point, edge[0]), d);
        (projection > 0.0 && projection < dot(d, d)).then_some(index + 1)
    });
    let index = insertion.ok_or(E::Unsupported)?;
    points.try_reserve(1).map_err(|_| E::OutOfMemory)?;
    points.insert(index, point);
    Ok(())
}

pub(super) fn boundaries_contact(first: &[Vec<Point>], second: &[Vec<Point>]) -> Result<bool, E> {
    let on_edge = |point: Point, edge: Segment, tolerance: f64| {
        let [x, y] = direction(edge);
        let length = x.hypot(y);
        let limit = tolerance * 1.0f64.max(length);
        if length == 0.0 || triangle(edge, point).abs() > limit {
            return false;
        }
        let projection = dot(delta(point, edge[0]), [x, y]);
        projection >= -limit && projection <= length * length + limit
    };
    for a in first {
        let a_scale = scale(a);
        for b in second {
            let candidates = EdgeCandidates::new(b)?;
            let b_scale = scale(b);
            for (_, edge) in edges(a) {
                for candidate in candidates.overlapping(edge) {
                    let other = at(b, candidate);
                    let tolerance = tolerance(a_scale, edge[0]).max(tolerance(b_scale, other[0]));
                    if intersects(edge, other)
                        || edge
                            .into_iter()
                            .any(|point| on_edge(point, other, tolerance))
                        || other
                            .into_iter()
                            .any(|point| on_edge(point, edge, tolerance))
                    {
                        return Ok(true);
                    }
                }
            }
        }
    }
    Ok(false)
}

pub(super) fn push_point(points: &mut Vec<Point>, point: Point) -> Result<(), E> {
    if points.last() != Some(&point) {
        append(points, point)?;
    }
    Ok(())
}
