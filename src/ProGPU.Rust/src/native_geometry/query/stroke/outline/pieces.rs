//! Native widened figure transcript and its rounded cap/join cubic pieces.
use super::{Bounds, Cap, E, PathSegment, Point, World, append, finite, flatten};
use std::f64::consts::PI;

#[derive(Clone, Copy)]
pub(super) struct Edge {
    pub(super) end: Point,
    pub(super) cubic: Option<[Point; 2]>,
}

pub(super) struct Outline {
    pub(super) start: Point,
    pub(super) edges: Vec<Edge>,
}
impl Outline {
    pub(super) fn new(start: Point) -> Self {
        Self {
            start,
            edges: Vec::new(),
        }
    }

    fn current(&self) -> Point {
        self.edges.last().map_or(self.start, |edge| edge.end)
    }

    pub(super) fn line(&mut self, end: Point) -> Result<(), E> {
        if self.current() != end {
            append(&mut self.edges, Edge { end, cubic: None })?;
        }
        Ok(())
    }

    fn cubic(&mut self, [first, second, end]: [Point; 3]) -> Result<(), E> {
        append(
            &mut self.edges,
            Edge {
                end,
                cubic: Some([first, second]),
            },
        )
    }

    pub(super) fn round_cap(
        &mut self,
        endpoint: Point,
        adjacent: Point,
        destination: Point,
        half: f64,
    ) -> Result<(), E> {
        let start = self.current();
        let outward = unit(endpoint, adjacent)?;
        let side = unit(start, endpoint)?;
        let tip = offset(endpoint, outward, half);
        let control = half * 0.5522847498307934;
        self.cubic([
            offset(start, outward, control),
            offset(tip, side, control),
            tip,
        ])?;
        self.cubic([
            offset(tip, side, -control),
            offset(destination, outward, control),
            destination,
        ])
    }

    pub(super) fn circular_arc(&mut self, center: Point, destination: Point) -> Result<(), E> {
        let start = self.current();
        let [sx, sy] = flatten::delta(start, center);
        let [ex, ey] = flatten::delta(destination, center);
        let first = sx.hypot(sy);
        let last = ex.hypot(ey);
        if first == 0.0 || last == 0.0 {
            return Err(E::Unsupported);
        }
        let radius = (first + last) * 0.5;
        let angle = (sx * ey - sy * ex).atan2(sx * ex + sy * ey);
        if !angle.is_finite() || angle == 0.0 {
            return Err(E::Unsupported);
        }
        let count = (angle.abs() / (PI / 2.0)).ceil() as usize;
        if !(1..=2).contains(&count) {
            return Err(E::Unsupported);
        }
        let delta = angle / count as f64;
        let mut current_angle = sy.atan2(sx);
        let mut current = start;
        for index in 0..count {
            let next_angle = current_angle + delta;
            let next = if index + 1 == count {
                destination
            } else {
                offset(center, [next_angle.cos(), next_angle.sin()], radius)
            };
            let factor = 4.0 / 3.0 * (delta * 0.25).tan();
            let [ux, uy] = flatten::delta(current, center).map(|d| d / radius);
            let [vx, vy] = flatten::delta(next, center).map(|d| d / radius);
            self.cubic([
                Point {
                    x: (f64::from(current.x) - uy * radius * factor) as f32,
                    y: (f64::from(current.y) + ux * radius * factor) as f32,
                },
                Point {
                    x: (f64::from(next.x) + vy * radius * factor) as f32,
                    y: (f64::from(next.y) - vx * radius * factor) as f32,
                },
                next,
            ])?;
            current = next;
            current_angle = next_angle;
        }
        Ok(())
    }

    pub(super) fn reverse(&mut self) {
        if self.edges.is_empty() {
            return;
        }
        let previous_start = self.start;
        self.edges.reverse();
        self.start = self.edges[0].end;
        for index in 0..self.edges.len() {
            let next = self
                .edges
                .get(index + 1)
                .map_or(previous_start, |edge| edge.end);
            let edge = &mut self.edges[index];
            edge.end = next;
            if let Some(controls) = &mut edge.cubic {
                controls.swap(0, 1);
            }
        }
    }

    pub(super) fn positive(mut self, output: &mut Vec<Self>) -> Result<(), E> {
        if !finite(self.start) {
            return Err(E::InvalidArgument);
        }
        let mut area = 0.0;
        let mut previous = self.start;
        for edge in &self.edges {
            if !finite(edge.end)
                || edge
                    .cubic
                    .is_some_and(|controls| controls.into_iter().any(|pt| !finite(pt)))
            {
                return Err(E::InvalidArgument);
            }
            let [x, y] = flatten::delta(previous, self.start);
            let [u, v] = flatten::delta(edge.end, self.start);
            area += x * v - u * y;
            previous = edge.end;
        }
        if !area.is_finite() || area == 0.0 {
            return Err(E::Unsupported);
        }
        if area < 0.0 {
            self.reverse();
        }
        append(output, self)
    }

    pub(super) fn include_bounds(&self, bounds: &mut Bounds) -> Result<(), E> {
        if self.edges.is_empty() {
            return Ok(());
        }
        let identity = World::new(None)?;
        bounds.include(self.start);
        let mut current = self.start;
        for edge in &self.edges {
            if let Some([a, b]) = edge.cubic {
                bounds.include_cubic(current, a, b, edge.end);
            } else {
                bounds.include(identity.point(edge.end)?);
            }
            current = edge.end;
        }
        Ok(())
    }

    pub(super) fn export(&self, output: &mut Vec<PathSegment>, identity: World) -> Result<(), E> {
        let start = identity.point(self.start)?;
        let mut current = start;
        for edge in &self.edges {
            let end = identity.point(edge.end)?;
            let segment = if let Some([first, second]) = edge.cubic {
                PathSegment {
                    p0: current,
                    p1: identity.point(first)?,
                    p2: identity.point(second)?,
                    p3: end,
                    kind: crate::native_geometry::CUBIC,
                    ..Default::default()
                }
            } else {
                PathSegment {
                    p0: current,
                    p1: end,
                    ..Default::default()
                }
            };
            append(output, segment)?;
            current = end;
        }
        if current != start {
            append(
                output,
                PathSegment {
                    p0: current,
                    p1: start,
                    ..Default::default()
                },
            )?;
        }
        Ok(())
    }

    pub(super) fn terminal(
        endpoint: Point,
        adjacent: Point,
        half: f64,
        cap: Cap,
        at_start: bool,
    ) -> Result<Self, E> {
        if cap == Cap::Flat {
            return Err(E::Unsupported);
        }
        let [ux, uy] = unit(endpoint, adjacent)?;
        let normal = [-uy * half, ux * half];
        let positive = offset(endpoint, normal, 1.0);
        let negative = subtract(endpoint, normal);
        let sign = if at_start { -1.0 } else { 1.0 };
        let tangent = [ux * half, uy * half];
        let mut outline = Self::new(positive);
        match cap {
            Cap::Round => {
                let opposite = Point {
                    x: endpoint.x + (endpoint.x - adjacent.x),
                    y: endpoint.y + (endpoint.y - adjacent.y),
                };
                outline.round_cap(
                    endpoint,
                    if at_start { opposite } else { adjacent },
                    negative,
                    half,
                )?;
            }
            Cap::Triangle => {
                outline.line(negative)?;
                outline.line(offset(endpoint, tangent, sign))?;
            }
            Cap::Square => {
                outline.line(negative)?;
                outline.line(offset(negative, tangent, sign))?;
                outline.line(offset(positive, tangent, sign))?;
            }
            Cap::Flat => unreachable!(),
        }
        Ok(outline)
    }
}

pub(super) fn transform(outlines: &mut [Outline], world: Option<World>) -> Result<(), E> {
    let Some(world) = world else {
        return Ok(());
    };
    let count = outlines
        .iter()
        .try_fold(0usize, |count, outline| {
            outline
                .edges
                .len()
                .checked_mul(3)
                .and_then(|n| n.checked_add(1))
                .and_then(|n| count.checked_add(n))
        })
        .ok_or(E::OutOfMemory)?;
    let mut points = Vec::new();
    points
        .try_reserve_exact(count)
        .map_err(|_| E::OutOfMemory)?;
    for outline in &*outlines {
        points.push(outline.start);
        for edge in &outline.edges {
            if let Some(controls) = edge.cubic {
                points.extend_from_slice(&controls);
            }
            points.push(edge.end);
        }
    }
    world.points(&mut points)?;
    let mut values = points.into_iter();
    for outline in outlines {
        outline.start = values.next().expect("outline start inventory");
        for edge in &mut outline.edges {
            if let Some(controls) = &mut edge.cubic {
                for point in controls {
                    *point = values.next().expect("outline control inventory");
                }
            }
            edge.end = values.next().expect("outline end inventory");
        }
    }
    Ok(())
}

pub(super) fn unit(end: Point, start: Point) -> Result<[f64; 2], E> {
    let [x, y] = flatten::delta(end, start);
    let length = x.hypot(y);
    if length == 0.0 {
        return Err(E::Unsupported);
    }
    Ok([x / length, y / length])
}

pub(super) fn offset(point: Point, [x, y]: [f64; 2], scale: f64) -> Point {
    Point {
        x: (f64::from(point.x) + x * scale) as f32,
        y: (f64::from(point.y) + y * scale) as f32,
    }
}

pub(super) fn subtract(point: Point, [x, y]: [f64; 2]) -> Point {
    Point {
        x: (f64::from(point.x) - x) as f32,
        y: (f64::from(point.y) - y) as f32,
    }
}
