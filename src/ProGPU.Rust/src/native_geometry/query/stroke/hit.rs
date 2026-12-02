//! Neutral source stroke membership at the actual local point.
use super::{Cap, E, Join, Line, Point, Polyline, Style, dash, flatten};

fn cross(a: Point, b: Point, c: Point) -> f64 {
    let [x, y] = flatten::delta(b, a);
    let [u, v] = flatten::delta(c, a);
    x * v - y * u
}

fn triangle(point: Point, a: Point, b: Point, c: Point) -> bool {
    let values = [cross(a, b, point), cross(b, c, point), cross(c, a, point)];
    !(values.iter().any(|&v| v < 0.0) && values.iter().any(|&v| v > 0.0))
}

fn body(mut lines: impl Iterator<Item = Line>, point: Point, half: f32) -> bool {
    use wide::{CmpGe, CmpGt, CmpLe, f32x4 as V};
    let radius_sq = V::splat(half * half);
    loop {
        let mut start_x = [0.0; 4];
        let mut start_y = [0.0; 4];
        let mut delta_x = [0.0; 4];
        let mut delta_y = [0.0; 4];
        let mut count = 0;
        for (index, line) in lines.by_ref().take(4).enumerate() {
            start_x[index] = line.start.x;
            start_y[index] = line.start.y;
            delta_x[index] = line.end.x - line.start.x;
            delta_y[index] = line.end.y - line.start.y;
            count += 1;
        }
        if count == 0 {
            return false;
        }
        let dx = V::new(delta_x);
        let dy = V::new(delta_y);
        let px = V::splat(point.x) - V::new(start_x);
        let py = V::splat(point.y) - V::new(start_y);
        let len = dx * dx + dy * dy;
        let projection = px * dx + py * dy;
        let cross = dx * py - dy * px;
        let contained = len.cmp_gt(V::ZERO)
            & projection.cmp_ge(V::ZERO)
            & projection.cmp_le(len)
            & (cross * cross).cmp_le(radius_sq * len);
        if contained.any() {
            return true;
        }
    }
}

fn cap(endpoint: Point, adjacent: Point, point: Point, half: f64, cap: Cap) -> bool {
    if cap == Cap::Flat {
        return false;
    }
    let [dx, dy] = flatten::delta(endpoint, adjacent);
    let length = dx.hypot(dy);
    if length == 0.0 {
        return false;
    }
    let [x, y] = flatten::delta(point, endpoint);
    let [ux, uy] = [dx / length, dy / length];
    match cap {
        Cap::Round => x * x + y * y <= half * half,
        Cap::Square => {
            let longitudinal = x * ux + y * uy;
            let lateral = -x * uy + y * ux;
            longitudinal >= 0.0 && longitudinal <= half && lateral.abs() <= half
        }
        Cap::Triangle => {
            let x = f64::from(endpoint.x);
            let y = f64::from(endpoint.y);
            triangle(
                point,
                Point {
                    x: (x - uy * half) as f32,
                    y: (y + ux * half) as f32,
                },
                Point {
                    x: (x + uy * half) as f32,
                    y: (y - ux * half) as f32,
                },
                Point {
                    x: (x + ux * half) as f32,
                    y: (y + uy * half) as f32,
                },
            )
        }
        Cap::Flat => false,
    }
}

pub(super) fn clipped_miter(
    vertex: Point,
    miter: Point,
    offset: Point,
    miter_length: f64,
    clip_distance: f64,
) -> Option<Point> {
    let [mx, my] = flatten::delta(miter, vertex);
    let [ox, oy] = flatten::delta(offset, vertex);
    let projection = ox * (mx / miter_length) + oy * (my / miter_length);
    let denominator = miter_length - projection;
    if denominator <= 0.0 {
        return None;
    }
    let amount = (clip_distance - projection) / denominator;
    if !amount.is_finite() || !(0.0..=1.0).contains(&amount) {
        return None;
    }
    Some(Point {
        x: (f64::from(offset.x) + f64::from(miter.x - offset.x) * amount) as f32,
        y: (f64::from(offset.y) + f64::from(miter.y - offset.y) * amount) as f32,
    })
}

fn join(
    previous: Point,
    vertex: Point,
    next: Point,
    point: Point,
    half: f64,
    kind: Join,
    miter_limit: f64,
) -> bool {
    let [ix, iy] = flatten::delta(vertex, previous);
    let [ox, oy] = flatten::delta(next, vertex);
    let incoming_length = ix.hypot(iy);
    let outgoing_length = ox.hypot(oy);
    if incoming_length == 0.0 || outgoing_length == 0.0 {
        return false;
    }
    let [ix, iy] = [ix / incoming_length, iy / incoming_length];
    let [ox, oy] = [ox / outgoing_length, oy / outgoing_length];
    let denominator = ix * oy - iy * ox;
    let [px, py] = flatten::delta(point, vertex);
    if denominator.abs() <= 1.0e-6 {
        return kind == Join::Round
            && ix * ox + iy * oy < 0.0
            && px * ox + py * oy <= 0.0
            && px * px + py * py <= half * half;
    }
    let side = if denominator > 0.0 { -1.0 } else { 1.0 };
    let x = f64::from(vertex.x);
    let y = f64::from(vertex.y);
    let a = Point {
        x: (x - iy * half * side) as f32,
        y: (y + ix * half * side) as f32,
    };
    let b = Point {
        x: (x - oy * half * side) as f32,
        y: (y + ox * half * side) as f32,
    };
    if kind == Join::Round {
        if px * px + py * py > half * half {
            return false;
        }
        if px == 0.0 && py == 0.0 {
            return true;
        }
        let [ix, iy] = flatten::delta(a, vertex);
        let [ox, oy] = flatten::delta(b, vertex);
        let sweep = (ix * oy - iy * ox).atan2(ix * ox + iy * oy);
        let angle = (ix * py - iy * px).atan2(ix * px + iy * py);
        return if sweep >= 0.0 {
            angle >= -1.0e-6 && angle <= sweep + 1.0e-6
        } else {
            angle <= 1.0e-6 && angle >= sweep - 1.0e-6
        };
    }
    if triangle(point, vertex, a, b) {
        return true;
    }
    if kind == Join::Bevel {
        return false;
    }
    let [bx, by] = flatten::delta(b, a);
    let parameter = (bx * oy - by * ox) / denominator;
    let miter = Point {
        x: (f64::from(a.x) + ix * parameter) as f32,
        y: (f64::from(a.y) + iy * parameter) as f32,
    };
    let [mx, my] = flatten::delta(miter, vertex);
    let length = mx.hypot(my);
    let allowed = miter_limit * half;
    if length <= allowed {
        return triangle(point, a, miter, b);
    }
    if kind != Join::Miter || length == 0.0 {
        return false;
    }
    let Some(c) = clipped_miter(vertex, miter, a, length, allowed) else {
        return false;
    };
    let Some(d) = clipped_miter(vertex, miter, b, length, allowed) else {
        return false;
    };
    triangle(point, a, c, d) || triangle(point, a, d, b)
}

pub(super) fn point(anchor: Point, point: Point, half: f64, caps: [Cap; 2]) -> bool {
    let [x, y] = flatten::delta(point, anchor);
    if x.abs() > half || y.abs() > half {
        return false;
    }
    let point = Point {
        x: x as f32,
        y: y as f32,
    };
    let origin = Point::default();
    (point.x <= 0.0 && cap(origin, Point { x: 1.0, y: 0.0 }, point, half, caps[0]))
        || (point.x >= 0.0 && cap(origin, Point { x: -1.0, y: 0.0 }, point, half, caps[1]))
}

pub(super) fn solid(polyline: &Polyline, style: &Style<'_>, point: Point, half: f32) -> bool {
    if body(polyline.edges(), point, half) {
        return true;
    }
    let half = f64::from(half);
    let points = &polyline.points;
    let n = points.len();
    let closed = polyline.closed;
    let first = usize::from(!closed);
    let end = n - usize::from(!closed);
    for index in first..end {
        let prev = points[(index + n - 1) % n];
        let next = points[(index + 1) % n];
        if join(
            prev,
            points[index],
            next,
            point,
            half,
            style.join.resolved(polyline.round[index]),
            style.miter,
        ) {
            return true;
        }
    }
    let [start_cap, end_cap] = style.caps(polyline);
    !closed
        && (cap(points[0], points[1], point, half, start_cap)
            || cap(points[n - 1], points[n - 2], point, half, end_cap))
}

pub(super) fn dashed(polyline: &Polyline, style: &Style<'_>, point: Point) -> Result<bool, E> {
    let runs = dash::Runs::new(polyline, style)?;
    let half = style.half_width();
    if body(runs.segments.iter().copied(), point, half as f32) {
        return Ok(true);
    }
    let [start, end] = style.caps(polyline);
    for run in &runs.runs {
        let (segments, round) = runs.of(run);
        for (pair, &smooth) in segments.windows(2).zip(round) {
            if join(
                pair[0].start,
                pair[0].end,
                pair[1].end,
                point,
                half,
                style.join.resolved(smooth),
                style.miter,
            ) {
                return Ok(true);
            }
        }
        let first = segments[0];
        let last = segments[segments.len() - 1];
        if run.closed {
            if join(
                last.start,
                last.end,
                first.end,
                point,
                half,
                style.join.resolved(run.closing_round),
                style.miter,
            ) {
                return Ok(true);
            }
        } else {
            let start_cap = if run.source_start {
                start
            } else {
                style.dash_cap
            };
            let end_cap = if run.source_end { end } else { style.dash_cap };
            if cap(first.start, first.end, point, half, start_cap)
                || cap(last.end, last.start, point, half, end_cap)
            {
                return Ok(true);
            }
        }
    }
    if runs.terminal && style.dash_cap != Cap::Flat {
        let [a, b] = last_pair(&polyline.points);
        let opposite = Point {
            x: b.x + (b.x - a.x),
            y: b.y + (b.y - a.y),
        };
        if cap(b, opposite, point, half, style.dash_cap) || cap(b, a, point, half, end) {
            return Ok(true);
        }
    }
    Ok(false)
}

pub(super) fn last_pair(points: &[Point]) -> [Point; 2] {
    [points[points.len() - 2], points[points.len() - 1]]
}
