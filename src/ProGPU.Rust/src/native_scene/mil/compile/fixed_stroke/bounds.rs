//! Original solid fixed-geometry material bounds in the source precision.
use super::{
    contours::{Cubic, Vertex},
    *,
};

const DEFAULT_TOLERANCE: f64 = 0.25;
const MIN_TANGENT: f64 = 0.000001;
const JOIN_EPSILON: f64 = 0.0001;

pub(super) fn solid(
    shape: Shape,
    intrinsic: Affine,
    world: Affine,
    pen: MilPathPen<'_>,
) -> Result<Option<wire::ImageRect>> {
    let mut support = Support::new(world, pen.thickness * 0.5);
    match shape {
        Shape::Ellipse(center, radii) => {
            support.include_smooth_contour(
                &contours::ellipse_bounds_cubics(center, radii)?,
                &[],
                intrinsic,
            )?;
        }
        Shape::Rectangle(rect @ [x, y, w, h], radii) if rounded(radii) => {
            let [rx, ry] = contours::clamp_radii([(x + w) - x, (y + h) - y], radii);
            if rx <= 0.0 || ry <= 0.0 {
                return Err(UNSUPPORTED);
            }
            support.include_smooth_contour(
                &contours::rounded_cubics(rect, [rx, ry]),
                &[false, true, false, true, false, true, false, true],
                intrinsic,
            )?;
        }
        Shape::Rectangle(rect, _) => support.include_rectangle(rect, intrinsic, pen)?,
    }
    let bounds = support.finish()?;
    if bounds.width <= 0.0 || bounds.height <= 0.0 {
        return Err(UNSUPPORTED);
    }
    Ok(Some(bounds))
}

struct Support {
    world: Affine,
    radius: f64,
    min: Vertex,
    max: Vertex,
}

impl Support {
    fn new(world: Affine, radius: f64) -> Self {
        Self {
            world,
            radius,
            min: [f64::INFINITY; 2],
            max: [f64::NEG_INFINITY; 2],
        }
    }

    fn finish(self) -> Result<wire::ImageRect> {
        let [x, y] = self.min;
        let [width, height] = subtract(self.max, self.min);
        if !finite_f32(&[x, y, width, height]) || width <= 0.0 || height <= 0.0 {
            return Err(UNSUPPORTED);
        }
        Ok(wire::ImageRect {
            x: x as f32,
            y: y as f32,
            width: width as f32,
            height: height as f32,
        })
    }

    fn include_mapped(&mut self, value: Vertex) -> Result<()> {
        if !finite(&value) {
            return Err(UNSUPPORTED);
        }
        for (axis, coordinate) in value.into_iter().enumerate() {
            if coordinate < self.min[axis] {
                self.min[axis] = coordinate;
            }
            if coordinate > self.max[axis] {
                self.max[axis] = coordinate;
            }
        }
        Ok(())
    }

    fn include(&mut self, value: Vertex) -> Result<()> {
        self.include_mapped(self.world.map(value))
    }

    fn include_offsets(&mut self, at: Vertex, direction: Vertex) -> Result<()> {
        let [x, y] = direction;
        let offset = [-y * self.radius, x * self.radius];
        self.include(subtract(at, offset))?;
        self.include(add(at, offset))
    }

    fn include_cubic(&mut self, cubic: Cubic) -> Result<()> {
        let curve = map_cubic(cubic, self.world)?;
        self.include_mapped(curve[0])?;
        self.include_mapped(curve[3])?;
        let mut include_parameter = |t: f64| {
            if t <= 0.0 || t >= 1.0 {
                return Ok(());
            }
            let inverse = 1.0 - t;
            self.include_mapped(std::array::from_fn(|axis| {
                inverse * inverse * inverse * curve[0][axis]
                    + 3.0 * inverse * inverse * t * curve[1][axis]
                    + 3.0 * inverse * t * t * curve[2][axis]
                    + t * t * t * curve[3][axis]
            }))
        };
        for axis in 0..2 {
            let [p0, p1, p2, p3] = curve.map(|point| point[axis]);
            let quadratic = 3.0 * (-p0 + 3.0 * p1 - 3.0 * p2 + p3);
            let linear = 6.0 * (p0 - 2.0 * p1 + p2);
            let constant = 3.0 * (p1 - p0);
            if quadratic == 0.0 {
                if linear != 0.0 {
                    include_parameter(-constant / linear)?;
                }
            } else {
                let discriminant = linear * linear - 4.0 * quadratic * constant;
                if discriminant < 0.0 {
                    continue;
                }
                let root = discriminant.sqrt();
                let denominator = 2.0 * quadratic;
                include_parameter((-linear - root) / denominator)?;
                include_parameter((-linear + root) / denominator)?;
            }
        }
        Ok(())
    }

    fn include_rectangle(
        &mut self,
        rect: [f64; 4],
        intrinsic: Affine,
        pen: MilPathPen<'_>,
    ) -> Result<()> {
        let vertices = contours::rectangle_vertices(rect).map(|p| intrinsic.map(p));
        if !vertices.iter().all(|p| finite(p)) {
            return Err(UNSUPPORTED);
        }
        let mut directions = [[0.0; 2]; 4];
        for (index, direction) in directions.iter_mut().enumerate() {
            *direction = normalise(subtract(vertices[(index + 1) % 4], vertices[index]), 0.0)?;
        }
        for (index, &direction) in directions.iter().enumerate() {
            self.include_offsets(vertices[index], direction)?;
            self.include_offsets(vertices[(index + 1) % 4], direction)?;
        }
        let limit = pen.miter_limit.max(1.0);
        let threshold = refinement_threshold(self.radius);
        for (index, &vertex) in vertices.iter().enumerate() {
            let incoming = directions[(index + 3) % 4];
            let outgoing = directions[index];
            match pen.line_join {
                STROKE_JOIN_MITER => self.include_miter(vertex, incoming, outgoing, limit)?,
                STROKE_JOIN_ROUND => {
                    self.include_round(vertex, incoming, outgoing, threshold, false)?
                }
                STROKE_JOIN_BEVEL => (),
                _ => return Err(UNSUPPORTED),
            }
        }
        Ok(())
    }

    fn include_miter(
        &mut self,
        center: Vertex,
        incoming: Vertex,
        outgoing: Vertex,
        limit: f64,
    ) -> Result<()> {
        let turn = cross(incoming, outgoing);
        if !turn.is_finite() || turn.abs() <= JOIN_EPSILON {
            return Err(UNSUPPORTED);
        }
        let (previous, next) = outer_points(center, incoming, outgoing, turn, self.radius);
        let distance = cross(subtract(next, previous), outgoing) / turn;
        let miter = add(previous, multiply(incoming, distance));
        if !finite(&miter) {
            return Err(UNSUPPORTED);
        }
        if length(subtract(miter, center)) <= self.radius * limit + JOIN_EPSILON {
            return self.include(miter);
        }
        let dot = dot(incoming, outgoing);
        let denominator = self.radius * ((1.0 - dot) * 0.5).max(0.0).sqrt();
        let numerator = self.radius * ((1.0 + dot) * 0.5).max(0.0).sqrt();
        if !denominator.is_finite() || denominator <= JOIN_EPSILON {
            return Err(UNSUPPORTED);
        }
        let ratio = ((limit * self.radius - numerator) / denominator).max(0.0);
        let first = multiply(multiply(incoming, self.radius), ratio);
        let second = multiply(multiply(outgoing, self.radius), ratio);
        self.include(add(previous, first))?;
        self.include(subtract(next, second))
    }

    fn include_round(
        &mut self,
        center: Vertex,
        incoming: Vertex,
        outgoing: Vertex,
        threshold: f64,
        smooth: bool,
    ) -> Result<()> {
        let turn = cross(incoming, outgoing);
        let direction_dot = dot(incoming, outgoing);
        if !turn.is_finite() || !direction_dot.is_finite() || turn.abs() <= JOIN_EPSILON {
            return if smooth && direction_dot > 0.0 {
                Ok(())
            } else {
                Err(UNSUPPORTED)
            };
        }
        let radius = self.radius;
        let (start, end) = outer_points(center, incoming, outgoing, turn, radius);
        if direction_dot > threshold {
            return if smooth { self.include(end) } else { Ok(()) };
        }
        if direction_dot >= 0.0 {
            let distance = bezier_distance(radius, direction_dot * radius * radius);
            let first = multiply(multiply(incoming, radius), distance);
            let second = multiply(multiply(outgoing, radius), distance);
            return self.include_cubic([start, add(start, first), subtract(end, second), end]);
        }
        let mid_tangent = normalise(add(incoming, outgoing), JOIN_EPSILON)?;
        let mid_offset = normalise(
            subtract(add(start, end), multiply(center, 2.0)),
            JOIN_EPSILON,
        )?;
        let middle = add(center, multiply(mid_offset, radius));
        let distance = bezier_distance(radius, dot(outgoing, mid_tangent).abs() * radius * radius);
        let first = multiply(multiply(incoming, radius), distance);
        let second = multiply(multiply(outgoing, radius), distance);
        let mid = multiply(multiply(mid_tangent, radius), distance);
        self.include_cubic([start, add(start, first), subtract(middle, mid), middle])?;
        self.include_cubic([middle, add(middle, mid), subtract(end, second), end])
    }

    fn include_smooth_contour(
        &mut self,
        source: &[Cubic],
        lines: &[bool],
        intrinsic: Affine,
    ) -> Result<()> {
        let [a, b, c, d, _, _] = self.world.0;
        let xx = a * a + b * b;
        let xy = a * c + b * d;
        let yy = c * c + d * d;
        let maximum = (xx + yy) * 0.5 + ((xx - yy) * 0.5).hypot(xy);
        let radius = self.radius * maximum.sqrt();
        if !radius.is_finite() || radius <= 0.0 {
            return Err(UNSUPPORTED);
        }
        let mut walk = SmoothContour {
            threshold: refinement_threshold(radius),
            previous: None,
            support: self,
        };
        for (index, &source) in source.iter().enumerate() {
            let curve = map_cubic(source, intrinsic)?;
            if lines.get(index).copied().unwrap_or(false) {
                walk.line(curve[0], curve[3])?;
            } else {
                walk.curve(curve)?;
            }
        }
        Ok(())
    }
}

struct SmoothContour<'a> {
    threshold: f64,
    previous: Option<(Vertex, Vertex)>,
    support: &'a mut Support,
}

impl SmoothContour<'_> {
    fn point(&mut self, at: Vertex, tangent: Vertex, last: bool) -> Result<()> {
        let direction = normalise(tangent, MIN_TANGENT)?;
        if let Some((previous, before)) = self.previous {
            let continuation = dot(before, direction);
            if !continuation.is_finite() {
                return Err(UNSUPPORTED);
            }
            if continuation < self.threshold {
                let chord = normalise(subtract(at, previous), MIN_TANGENT)?;
                self.support
                    .include_round(previous, before, chord, self.threshold, true)?;
                self.support.include_offsets(at, chord)?;
                self.support
                    .include_round(at, chord, direction, self.threshold, true)?;
                if last {
                    self.support.include_offsets(at, direction)?;
                }
            } else {
                self.support.include_offsets(at, direction)?;
            }
        } else {
            self.support.include_offsets(at, direction)?;
        }
        self.previous = Some((at, direction));
        Ok(())
    }

    fn line(&mut self, start: Vertex, end: Vertex) -> Result<()> {
        let tangent = subtract(end, start);
        if tangent == [0.0; 2] {
            return Ok(());
        }
        let direction = normalise(tangent, MIN_TANGENT)?;
        let before = if let Some((_, before)) = self.previous {
            before
        } else {
            self.support.include_offsets(start, direction)?;
            direction
        };
        self.support.include_offsets(end, before)?;
        self.previous = Some((end, before));
        Ok(())
    }

    fn curve(&mut self, curve: Cubic) -> Result<()> {
        const FLATTENED: f64 = DEFAULT_TOLERANCE * 6.0;
        const QUARTER: f64 = FLATTENED * 0.25;
        const TWICE_MINIMUM_STEP: f64 = 0.001;
        let mut e = Differences::new(curve);
        let mut flat = Differences::new(map_cubic(curve, self.support.world)?);
        let mut remaining = 1u32;
        let mut step = 1.0;
        while (approx_norm(flat.second) > FLATTENED || approx_norm(flat.before) > FLATTENED)
            && step > TWICE_MINIMUM_STEP
        {
            e.halve();
            flat.halve();
            remaining *= 2;
            step *= 0.5;
        }
        self.point(curve[0], subtract(curve[1], curve[0]), false)?;
        let mut location = curve[0];
        while remaining > 1 {
            location = add(location, e.delta);
            e.forward();
            flat.forward();
            let tangent = subtract(
                subtract(multiply(e.delta, 6.0), e.second),
                multiply(e.before, 2.0),
            );
            self.point(location, tangent, false)?;
            remaining -= 1;
            if approx_norm(flat.second) > FLATTENED && step > TWICE_MINIMUM_STEP {
                e.halve();
                flat.halve();
                remaining *= 2;
                step *= 0.5;
                continue;
            }
            while remaining.is_multiple_of(2) {
                let flat_candidate = flat.next_second();
                if approx_norm(flat.before) > QUARTER || approx_norm(flat_candidate) > QUARTER {
                    break;
                }
                e.double(e.next_second());
                flat.double(flat_candidate);
                remaining /= 2;
                step *= 2.0;
            }
        }
        self.point(curve[3], subtract(curve[3], curve[2]), true)
    }
}

/// Source adaptive forward differences. Geometry and flatness share each
/// subdivision decision while preserving their independent coordinate frames.
struct Differences {
    delta: Vertex,
    second: Vertex,
    before: Vertex,
}

impl Differences {
    fn new([a, b, c, d]: Cubic) -> Self {
        let second = |p, q, r| multiply(add(subtract(p, multiply(q, 2.0)), r), 6.0);
        Self {
            delta: subtract(d, a),
            second: second(b, c, d),
            before: second(a, b, c),
        }
    }

    fn next_second(&self) -> Vertex {
        subtract(multiply(self.second, 2.0), self.before)
    }

    fn forward(&mut self) {
        self.delta = add(self.delta, self.second);
        let next = self.next_second();
        self.before = self.second;
        self.second = next;
    }

    fn halve(&mut self) {
        self.second = multiply(add(self.second, self.before), 0.125);
        self.delta = multiply(subtract(self.delta, self.second), 0.5);
        self.before = multiply(self.before, 0.25);
    }

    fn double(&mut self, next_second: Vertex) {
        self.delta = add(multiply(self.delta, 2.0), self.second);
        self.before = multiply(self.before, 4.0);
        self.second = multiply(next_second, 4.0);
    }
}

fn outer_points(
    center: Vertex,
    incoming: Vertex,
    outgoing: Vertex,
    turn: f64,
    radius: f64,
) -> (Vertex, Vertex) {
    let sign = if turn > 0.0 { -1.0 } else { 1.0 };
    let point = |[x, y]: Vertex| [center[0] - y * sign * radius, center[1] + x * sign * radius];
    (point(incoming), point(outgoing))
}

fn refinement_threshold(radius: f64) -> f64 {
    if radius < DEFAULT_TOLERANCE {
        -2.0
    } else {
        let factor = 1.0 - DEFAULT_TOLERANCE / radius;
        2.0 * factor * factor - 1.0
    }
}

fn bezier_distance(radius: f64, dot: f64) -> f64 {
    let radius_squared = radius * radius;
    let a = (0.5 * (radius_squared + dot)).max(0.0);
    let denominator_squared = radius_squared - a;
    if denominator_squared <= 0.0 {
        return 0.0;
    }
    let denominator = denominator_squared.sqrt();
    let numerator = (4.0 / 3.0) * (radius - a.sqrt());
    if numerator <= denominator * MIN_TANGENT {
        0.0
    } else {
        numerator / denominator
    }
}

fn map_cubic(source: Cubic, transform: Affine) -> Result<Cubic> {
    let mapped = source.map(|point| transform.map(point));
    if !mapped.iter().all(|point| finite(point)) {
        return Err(UNSUPPORTED);
    }
    Ok(mapped)
}

fn normalise(value: Vertex, minimum: f64) -> Result<Vertex> {
    let length = length(value);
    if !length.is_finite() || length <= minimum {
        return Err(UNSUPPORTED);
    }
    Ok(value.map(|coordinate| coordinate / length))
}
fn length([x, y]: Vertex) -> f64 {
    x.hypot(y)
}
fn approx_norm([x, y]: Vertex) -> f64 {
    x.abs().max(y.abs())
}
fn add([a, b]: Vertex, [c, d]: Vertex) -> Vertex {
    [a + c, b + d]
}
fn subtract([a, b]: Vertex, [c, d]: Vertex) -> Vertex {
    [a - c, b - d]
}
fn multiply([x, y]: Vertex, scale: f64) -> Vertex {
    [x * scale, y * scale]
}
fn dot([a, b]: Vertex, [c, d]: Vertex) -> f64 {
    a * c + b * d
}
fn cross([a, b]: Vertex, [c, d]: Vertex) -> f64 {
    a * d - b * c
}
