//! Direct2D GetWidenedBounds support points, in their original emission order.
use super::{
    Affine2d, Cap, E, GeometryQueryPen, Join, Line, NativeGeometryPath, Point, Polyline, Style,
    World, append, dash, flatten, hit, polylines,
};
use crate::native_geometry::query::bounds::Bounds;

impl NativeGeometryPath {
    pub(in crate::native_geometry::query) fn widened_bounds_compat(
        &self,
        pen: GeometryQueryPen,
        dashes: &[f32],
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<Bounds, E> {
        let style = Style::new(pen, dashes, tolerance)?;
        let transform = World::new(world)?;
        let polylines = polylines(self, tolerance, style.half_width(), true)?;
        let mut bounds = Bounds::new();
        for polyline in &polylines {
            let other = if polyline.points.len() == 1 {
                if let Some(caps) = style.point_caps(polyline) {
                    if style.width != 0.0 && caps != [Cap::Flat; 2] {
                        super::outline::point_bounds(
                            polyline.points[0],
                            style.half_width(),
                            caps,
                            world.map(|_| transform),
                        )?
                    } else {
                        continue;
                    }
                } else {
                    continue;
                }
            } else if style.dashes.is_empty() || style.width == 0.0 {
                solid(polyline, &style, transform)?
            } else {
                dashed(polyline, &style, transform)?
            };
            bounds.unite(other);
        }
        Ok(bounds)
    }
}

fn solid(polyline: &Polyline, style: &Style<'_>, world: World) -> Result<Bounds, E> {
    let source = &polyline.points;
    let count = source.len();
    let closed = polyline.closed;
    let half = style.half_width();
    let reserve = count
        .checked_mul(6)
        .and_then(|n| n.checked_add(8))
        .ok_or(E::OutOfMemory)?;
    let mut support = Vec::new();
    support
        .try_reserve_exact(reserve)
        .map_err(|_| E::OutOfMemory)?;
    for line in polyline.edges() {
        segment_points(line, half, &mut support)?;
    }
    let joins = if closed { 0..count } else { 1..count - 1 };
    for index in joins {
        let previous = source[(index + count - 1) % count];
        let vertex = source[index];
        let next = source[(index + 1) % count];
        join_points(
            previous,
            vertex,
            next,
            style,
            polyline.round[index],
            world,
            &mut support,
        )?;
    }
    if !closed {
        let [start, end] = style.caps(polyline);
        cap_points(
            source[0],
            source[1],
            half,
            start,
            world,
            &mut support,
            false,
            false,
        )?;
        cap_points(
            source[count - 1],
            source[count - 2],
            half,
            end,
            world,
            &mut support,
            false,
            false,
        )?;
    }
    Bounds::from_points(&support, world)
}

fn dashed(polyline: &Polyline, style: &Style<'_>, world: World) -> Result<Bounds, E> {
    let runs = dash::Runs::new(polyline, style)?;
    let reserve = runs.segments.len().checked_mul(8).ok_or(E::OutOfMemory)?;
    let mut support = Vec::new();
    support
        .try_reserve_exact(reserve.max(polyline.points.len()))
        .map_err(|_| E::OutOfMemory)?;
    support.extend_from_slice(&polyline.points);
    let half = style.half_width();
    let [start_cap, end_cap] = style.caps(polyline);
    for run in &runs.runs {
        let (lines, joins) = runs.of(run);
        if lines.is_empty() {
            return Err(E::InvalidArgument);
        }
        for &line in lines {
            segment_points(line, half, &mut support)?;
        }
        for (pair, &round) in lines.windows(2).zip(joins) {
            join_points(
                pair[0].start,
                pair[0].end,
                pair[1].end,
                style,
                round,
                world,
                &mut support,
            )?;
        }
        let first = lines[0];
        let last = lines[lines.len() - 1];
        if run.closed {
            join_points(
                last.start,
                last.end,
                first.end,
                style,
                run.closing_round,
                world,
                &mut support,
            )?;
        } else {
            let a = if run.source_start {
                start_cap
            } else {
                style.dash_cap
            };
            let b = if run.source_end {
                end_cap
            } else {
                style.dash_cap
            };
            cap_points(
                first.start,
                first.end,
                half,
                a,
                world,
                &mut support,
                false,
                false,
            )?;
            cap_points(
                last.end,
                last.start,
                half,
                b,
                world,
                &mut support,
                false,
                false,
            )?;
        }
    }
    if !polyline.closed && runs.terminal {
        let [adjacent, end] = hit::last_pair(&polyline.points);
        cap_points(
            end,
            adjacent,
            half,
            style.dash_cap,
            world,
            &mut support,
            true,
            true,
        )?;
        cap_points(
            end,
            adjacent,
            half,
            end_cap,
            world,
            &mut support,
            false,
            true,
        )?;
    }
    Bounds::from_points(&support, world)
}

fn segment_points(line: Line, radius: f64, output: &mut Vec<Point>) -> Result<(), E> {
    let [dx, dy] = flatten::delta(line.end, line.start);
    let length = dx.hypot(dy);
    if length == 0.0 {
        return Err(E::Unsupported);
    }
    let nx = -dy / length * radius;
    let ny = dx / length * radius;
    for point in [line.start, line.end] {
        push_offset(output, point, nx, ny)?;
        push_difference(output, point, nx, ny)?;
    }
    Ok(())
}

#[expect(
    clippy::too_many_arguments,
    reason = "the directed cap query tracks independent base and traversal conditions"
)]
fn cap_points(
    endpoint: Point,
    adjacent: Point,
    radius: f64,
    cap: Cap,
    world: World,
    points: &mut Vec<Point>,
    reverse: bool,
    base: bool,
) -> Result<(), E> {
    if cap == Cap::Flat {
        return Ok(());
    }
    let sign = if reverse { -1.0 } else { 1.0 };
    let [dx, dy] = flatten::delta(endpoint, adjacent).map(|d| d * sign);
    let length = if cap != Cap::Round || base {
        dx.hypot(dy)
    } else {
        0.0
    };
    if base && length != 0.0 {
        let nx = -dy * radius / length;
        let ny = dx * radius / length;
        push_offset(points, endpoint, nx, ny)?;
        push_difference(points, endpoint, nx, ny)?;
    }
    if cap == Cap::Round {
        return round_points(endpoint, radius, world, points, |x, y| {
            x * dx + y * dy >= 0.0
        });
    }
    if length == 0.0 {
        return Ok(());
    }
    let x = dx / length;
    let y = dy / length;
    let extension = Point {
        x: (f64::from(endpoint.x) + x * radius) as f32,
        y: (f64::from(endpoint.y) + y * radius) as f32,
    };
    if cap == Cap::Triangle {
        return append(points, extension);
    }
    append(
        points,
        Point {
            x: (f64::from(extension.x) - y * radius) as f32,
            y: (f64::from(extension.y) + x * radius) as f32,
        },
    )?;
    append(
        points,
        Point {
            x: (f64::from(extension.x) + y * radius) as f32,
            y: (f64::from(extension.y) - x * radius) as f32,
        },
    )
}

fn join_points(
    previous: Point,
    vertex: Point,
    next: Point,
    style: &Style<'_>,
    round: bool,
    world: World,
    points: &mut Vec<Point>,
) -> Result<(), E> {
    let join = style.join.resolved(round);
    let radius = style.half_width();
    let [ix, iy] = flatten::delta(vertex, previous);
    let [ox, oy] = flatten::delta(next, vertex);
    if join == Join::Round {
        return round_points(vertex, radius, world, points, |x, y| {
            x * ix + y * iy >= 0.0 && x * ox + y * oy <= 0.0
        });
    }
    if join == Join::Bevel {
        return Ok(());
    }
    let incoming_length = ix.hypot(iy);
    let outgoing_length = ox.hypot(oy);
    if incoming_length == 0.0 || outgoing_length == 0.0 {
        return Ok(());
    }
    let [ix, iy] = [ix / incoming_length, iy / incoming_length];
    let [ox, oy] = [ox / outgoing_length, oy / outgoing_length];
    let denominator = ix * oy - iy * ox;
    if denominator.abs() <= 1.0e-6 {
        return Ok(());
    }
    let x = f64::from(vertex.x);
    let y = f64::from(vertex.y);
    for side in [-1.0, 1.0] {
        let a = Point {
            x: (x - iy * radius * side) as f32,
            y: (y + ix * radius * side) as f32,
        };
        let b = Point {
            x: (x - oy * radius * side) as f32,
            y: (y + ox * radius * side) as f32,
        };
        let [dx, dy] = flatten::delta(b, a);
        let parameter = (dx * oy - dy * ox) / denominator;
        let miter = Point {
            x: (f64::from(a.x) + ix * parameter) as f32,
            y: (f64::from(a.y) + iy * parameter) as f32,
        };
        let [mx, my] = flatten::delta(miter, vertex);
        let length = mx.hypot(my);
        let limit = style.miter * radius;
        if length <= limit {
            append(points, miter)?;
        } else if join == Join::Miter && length != 0.0 {
            for point in [a, b] {
                if let Some(point) = hit::clipped_miter(vertex, miter, point, length, limit) {
                    append(points, point)?;
                }
            }
        }
    }
    Ok(())
}

fn round_points(
    center: Point,
    radius: f64,
    world: World,
    points: &mut Vec<Point>,
    accepts: impl Fn(f64, f64) -> bool,
) -> Result<(), E> {
    let m = world.matrix();
    append(points, center)?;
    for [first, second] in [[m.m11, m.m21], [m.m12, m.m22]] {
        let [a, b] = [first, second].map(f64::from);
        let length = a.hypot(b);
        if length != 0.0 {
            let scale = radius / length;
            let x = a * scale;
            let y = b * scale;
            if accepts(x, y) {
                push_offset(points, center, x, y)?;
            }
            if accepts(-x, -y) {
                push_difference(points, center, x, y)?;
            }
        }
    }
    Ok(())
}

fn push_offset(output: &mut Vec<Point>, point: Point, x: f64, y: f64) -> Result<(), E> {
    append(
        output,
        Point {
            x: (f64::from(point.x) + x) as f32,
            y: (f64::from(point.y) + y) as f32,
        },
    )
}

fn push_difference(output: &mut Vec<Point>, point: Point, x: f64, y: f64) -> Result<(), E> {
    append(
        output,
        Point {
            x: (f64::from(point.x) - x) as f32,
            y: (f64::from(point.y) - y) as f32,
        },
    )
}
