//! Neutral left-first float subdivision, with exact stroke tangent admission.
use super::{E, EdgeKind, Figure, NativeGeometryPath, Point, World, quadratic_as_cubic};

#[derive(Clone, Copy)]
pub(super) struct FlatEdge {
    pub(super) start: Point,
    pub(super) end: Point,
    pub(super) segment: usize,
    pub(super) flags: u8,
}

#[derive(Clone, Copy)]
pub(super) struct CurveEdge {
    pub(super) endpoints: FlatEdge,
    pub(super) controls: Option<[Point; 2]>,
}

pub(super) fn visit_figure(
    path: &NativeGeometryPath,
    figure: &Figure,
    world: World,
    tolerance_sq: f64,
    stroke_radius: f64,
    close: bool,
    mut emit: impl FnMut(FlatEdge) -> Result<(), E>,
) -> Result<(), E> {
    let start = world.point(figure.start)?;
    let end = visit_curves(path, figure, world, start, true, |edge| {
        let line = edge.endpoints;
        if let Some([a, b]) = edge.controls {
            let mut visit = |start, end| emit(FlatEdge { start, end, ..line });
            flatten_cubic(
                [line.start, a, b, line.end],
                tolerance_sq,
                stroke_radius,
                0,
                &mut visit,
            )
        } else {
            emit(line)
        }
    })?;
    if close && end != start {
        emit(FlatEdge {
            start: end,
            end: start,
            segment: figure.edges.len(),
            flags: 1,
        })?;
    }
    Ok(())
}

pub(super) fn visit_curves(
    path: &NativeGeometryPath,
    figure: &Figure,
    world: World,
    start: Point,
    keep_constant_arcs: bool,
    mut emit: impl FnMut(CurveEdge) -> Result<(), E>,
) -> Result<Point, E> {
    let mut source = figure.start;
    let mut current = start;
    for (segment, edge) in path.edges[figure.edges.clone()].iter().enumerate() {
        let target = world.point(edge.end)?;
        let mut piece = |start, end, controls| {
            emit(CurveEdge {
                endpoints: FlatEdge {
                    start,
                    end,
                    segment,
                    flags: edge.flags,
                },
                controls,
            })
        };
        match edge.curve {
            EdgeKind::Line => piece(current, target, None)?,
            EdgeKind::Quadratic(control) => {
                let [a, b] = quadratic_as_cubic(source, control, edge.end);
                piece(current, target, Some([world.point(a)?, world.point(b)?]))?;
            }
            EdgeKind::Cubic([a, b]) => {
                piece(current, target, Some([world.point(a)?, world.point(b)?]))?;
            }
            EdgeKind::Arc(arc) if arc.is_line() => piece(current, target, None)?,
            EdgeKind::Arc(arc) => {
                let cubics = arc.cubics(source)?;
                if keep_constant_arcs && cubics.is_empty() {
                    piece(current, target, None)?;
                }
                let mut from = current;
                for [a, b, end] in cubics.iter() {
                    let a = world.point(a)?;
                    let b = world.point(b)?;
                    let end = world.point(end)?;
                    piece(from, end, Some([a, b]))?;
                    from = end;
                }
            }
        }
        source = edge.end;
        current = target;
    }
    Ok(current)
}

pub(super) fn flatten_cubic(
    [start, a, b, end]: [Point; 4],
    tolerance_sq: f64,
    stroke_radius: f64,
    depth: u8,
    emit: &mut impl FnMut(Point, Point) -> Result<(), E>,
) -> Result<(), E> {
    let centerline_tolerance = if stroke_radius > 0.0 {
        tolerance_sq * 0.25
    } else {
        tolerance_sq
    };
    let flat = distance_to_line_sq(a, start, end) <= centerline_tolerance
        && distance_to_line_sq(b, start, end) <= centerline_tolerance
        && (stroke_radius == 0.0 || tangents_fit([start, a, b, end], stroke_radius, tolerance_sq));
    if flat || (depth == 20 && stroke_radius == 0.0) {
        return emit(start, end);
    }
    if depth == 20 {
        return Err(E::InvalidArgument);
    }
    let p01 = midpoint(start, a);
    let p12 = midpoint(a, b);
    let p23 = midpoint(b, end);
    let p012 = midpoint(p01, p12);
    let p123 = midpoint(p12, p23);
    let middle = midpoint(p012, p123);
    flatten_cubic(
        [start, p01, p012, middle],
        tolerance_sq,
        stroke_radius,
        depth + 1,
        emit,
    )?;
    flatten_cubic(
        [middle, p123, p23, end],
        tolerance_sq,
        stroke_radius,
        depth + 1,
        emit,
    )
}

fn midpoint(first: Point, last: Point) -> Point {
    Point {
        x: midpoint_scalar(first.x, last.x),
        y: midpoint_scalar(first.y, last.y),
    }
}

// Original std::midpoint branches, including underflow and first-add order.
fn midpoint_scalar(a: f32, b: f32) -> f32 {
    const HI: f32 = f32::MAX / 2.0;
    const LO: f32 = f32::MIN_POSITIVE * 2.0;
    let x = a.abs();
    let y = b.abs();
    if x <= HI && y <= HI {
        (a + b) / 2.0
    } else if x < LO {
        a + b / 2.0
    } else if y < LO {
        a / 2.0 + b
    } else {
        a / 2.0 + b / 2.0
    }
}

pub(super) fn distance_to_line_sq(p: Point, start: Point, end: Point) -> f64 {
    let [dx, dy] = delta(end, start);
    let [px, py] = delta(p, start);
    let length = dx * dx + dy * dy;
    if length == 0.0 {
        return px * px + py * py;
    }
    let cross = px * dy - py * dx;
    cross * cross / length
}

pub(super) fn delta(p: Point, origin: Point) -> [f64; 2] {
    [
        f64::from(p.x) - f64::from(origin.x),
        f64::from(p.y) - f64::from(origin.y),
    ]
}

fn tangents_fit(points: [Point; 4], radius: f64, tolerance_sq: f64) -> bool {
    let [start, a, b, end] = points;
    let [cx, cy] = delta(end, start);
    let chord_sq = cx * cx + cy * cy;
    if chord_sq == 0.0 {
        return start == a && start == b;
    }
    let normal_factor = 16.0 * radius * radius;
    let tolerance_factor = tolerance_sq * chord_sq;
    let lanes = [delta(a, start), delta(b, a), delta(end, b), [0.0; 2]];
    if cfg!(any(
        target_arch = "aarch64",
        target_arch = "x86_64",
        all(target_arch = "x86", target_feature = "sse2")
    )) {
        use wide::{CmpGe, CmpLe, f64x2 as V};
        for pair in lanes.chunks_exact(2) {
            let dx = V::new([pair[0][0], pair[1][0]]);
            let dy = V::new([pair[0][1], pair[1][1]]);
            let dot = dx * V::splat(cx) + dy * V::splat(cy);
            let cross = dx * V::splat(cy) - dy * V::splat(cx);
            let length = dx * dx + dy * dy;
            let good = dot.cmp_ge(V::ZERO)
                & (cross * cross * V::splat(normal_factor))
                    .cmp_le(length * V::splat(tolerance_factor));
            if !good.all() {
                return false;
            }
        }
        true
    } else {
        lanes[..3].iter().all(|&[dx, dy]| {
            let dot = dx * cx + dy * cy;
            let cross = dx * cy - dy * cx;
            dot >= 0.0 && normal_factor * cross * cross <= tolerance_factor * (dx * dx + dy * dy)
        })
    }
}
