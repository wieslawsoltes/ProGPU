//! Neutral self-intersection splitting and signed winding-layer boundaries.
use super::boundary::{BOUNDARY_LIMIT, Boundary, PARAMETER_TOLERANCE, Parameters, parameters};
use super::polygon::{self, EdgeCandidates, Segment, cross, direction};
use super::{E, FillRule, Point, append, delta};

pub(super) enum Crossings {
    None,
    Single {
        first: usize,
        second: usize,
        point: Point,
    },
    Multiple,
}

pub(super) fn crossings(source: &[Point], candidates: &EdgeCandidates) -> Result<Crossings, E> {
    let mut crossing = Crossings::None;
    for (first, edge) in polygon::edges(source) {
        for second in later_nonadjacent(source, candidates, first, edge) {
            let other = polygon::at(source, second);
            if polygon::intersects(edge, other) {
                if !matches!(crossing, Crossings::None) {
                    return Ok(Crossings::Multiple);
                }
                let a = direction(edge);
                let b = direction(other);
                let t = cross(delta(other[0], edge[0]), b) / cross(a, b);
                let point = super::super::arc::narrow([
                    f64::from(edge[0].x) + t * a[0],
                    f64::from(edge[0].y) + t * a[1],
                ])?;
                crossing = Crossings::Single {
                    first,
                    second,
                    point,
                };
            }
        }
    }
    Ok(crossing)
}

fn later_nonadjacent<'a>(
    source: &[Point],
    candidates: &'a EdgeCandidates,
    index: usize,
    edge: Segment,
) -> impl Iterator<Item = usize> + 'a {
    let count = source.len();
    candidates.overlapping(edge).filter(move |&candidate| {
        candidate > index && (index + 1) % count != candidate && (candidate + 1) % count != index
    })
}

pub(super) fn normalize(
    source: &[Point],
    candidates: &EdgeCandidates,
    fill: FillRule,
) -> Result<Vec<(Vec<Point>, i8)>, E> {
    let scale = polygon::scale(source);
    let params = split_parameters(source, candidates, scale)?;
    let (classified, positive_max, negative_max) = classify_edges(source, &params, scale)?;
    let mut output = Vec::new();
    let mut budget = 0;
    match fill {
        FillRule::EvenOdd => trace_layer(
            &classified,
            scale,
            1,
            |sample| sample.alternate,
            &mut budget,
            &mut output,
        )?,
        FillRule::Nonzero => {
            for level in 1..=positive_max {
                trace_layer(
                    &classified,
                    scale,
                    1,
                    |sample| sample.winding >= level,
                    &mut budget,
                    &mut output,
                )?;
            }
            for level in 1..=negative_max {
                trace_layer(
                    &classified,
                    scale,
                    -1,
                    |sample| sample.winding <= -level,
                    &mut budget,
                    &mut output,
                )?;
            }
        }
    }
    if output.is_empty() {
        return Err(E::Unsupported);
    }
    Ok(output)
}

fn split_parameters(
    source: &[Point],
    candidates: &EdgeCandidates,
    scale: f64,
) -> Result<Vec<Parameters>, E> {
    if source.len() < 4 {
        return Err(E::InvalidArgument);
    }
    let mut params = parameters(source.len())?;
    let mut crossings = Vec::new();
    for (first, edge) in polygon::edges(source) {
        for second in later_nonadjacent(source, candidates, first, edge) {
            let other = polygon::at(source, second);
            if !polygon::intersects(edge, other) {
                if edge
                    .into_iter()
                    .any(|point| polygon::on_closed_segment(other, point))
                    || other
                        .into_iter()
                        .any(|point| polygon::on_closed_segment(edge, point))
                {
                    return Err(E::Unsupported);
                }
                continue;
            }

            let a = direction(edge);
            let b = direction(other);
            let offset = delta(other[0], edge[0]);
            let denominator = cross(a, b);
            if denominator == 0.0 {
                return Err(E::Unsupported);
            }
            let t = cross(offset, b) / denominator;
            let u = cross(offset, a) / denominator;
            if t <= PARAMETER_TOLERANCE
                || t >= 1.0 - PARAMETER_TOLERANCE
                || u <= PARAMETER_TOLERANCE
                || u >= 1.0 - PARAMETER_TOLERANCE
            {
                return Err(E::Unsupported);
            }
            let point = polygon::interpolate(edge, t);
            let tolerance = polygon::tolerance(scale, point);
            if crossings
                .iter()
                .any(|&p| polygon::same(p, point, tolerance))
            {
                return Err(E::Unsupported);
            }
            append(&mut crossings, point)?;
            params[first].add(t)?;
            params[second].add(u)?;
        }
    }
    if crossings.is_empty() {
        return Err(E::Unsupported);
    }
    for p in &mut params {
        p.sort();
    }
    Ok(params)
}

#[derive(Clone, Copy, Default, PartialEq, Eq)]
struct Sample {
    alternate: bool,
    winding: i64,
}

struct ClassifiedEdge {
    edge: Segment,
    side: [Sample; 2],
}

fn sample(source: &[Point], point: Point) -> Sample {
    let mut sample = Sample::default();
    for (_, edge) in polygon::edges(source) {
        let [start, end] = edge;
        let up = start.y <= point.y && end.y > point.y;
        let down = start.y > point.y && end.y <= point.y;
        if up || down {
            let cross = polygon::triangle(edge, point);
            if (up && cross > 0.0) || (down && cross < 0.0) {
                sample.winding += if up { 1 } else { -1 };
                sample.alternate = !sample.alternate;
            }
        }
    }
    sample
}

fn classify_edges(
    source: &[Point],
    params: &[Parameters],
    scale: f64,
) -> Result<(Vec<ClassifiedEdge>, i64, i64), E> {
    let mut result = Vec::new();
    let mut positive_max = 0;
    let mut negative_max = 0;
    for (index, edge) in polygon::edges(source) {
        for (first, last) in params[index].pairs() {
            let start = polygon::interpolate(edge, first);
            let end = polygon::interpolate(edge, last);
            let midpoint = polygon::interpolate(edge, (first + last) * 0.5);
            let [dx, dy] = delta(end, start);
            let length = dx.hypot(dy);
            if length == 0.0 {
                continue;
            }
            let probe = (length * 0.125)
                .min((polygon::tolerance(scale, midpoint) * 8.0).max(length * 1.0e-6));
            if probe <= 0.0 {
                return Err(E::Unsupported);
            }
            let nx = -dy / length * probe;
            let ny = dx / length * probe;
            let x = f64::from(midpoint.x);
            let y = f64::from(midpoint.y);
            let left = Point {
                x: (x + nx) as f32,
                y: (y + ny) as f32,
            };
            let right = Point {
                x: (x - nx) as f32,
                y: (y - ny) as f32,
            };
            let left = sample(source, left);
            let right = sample(source, right);
            if left == right {
                continue;
            }
            if result.len() == BOUNDARY_LIMIT {
                return Err(E::OutOfMemory);
            }
            append(
                &mut result,
                ClassifiedEdge {
                    edge: [start, end],
                    side: [left, right],
                },
            )?;
            positive_max = positive_max.max(left.winding.max(right.winding));
            negative_max = negative_max.max(-left.winding.min(right.winding));
        }
    }
    Ok((result, positive_max, negative_max))
}

fn trace_layer(
    edges: &[ClassifiedEdge],
    scale: f64,
    contribution: i8,
    inside: impl Fn(Sample) -> bool,
    budget: &mut usize,
    output: &mut Vec<(Vec<Point>, i8)>,
) -> Result<(), E> {
    let mut boundary = Boundary::default();
    for edge in edges {
        let [left, right] = edge.side.map(&inside);
        if left != right {
            let [start, end] = edge.edge;
            boundary.append(
                if left { [start, end] } else { [end, start] },
                scale,
                budget,
            )?;
        }
    }
    for points in boundary.trace(scale)? {
        let area = polygon::area(&points);
        if !area.is_finite() || area == 0.0 {
            return Err(E::Unsupported);
        }
        let orientation = if area < 0.0 { -1 } else { 1 };
        append(output, (points, contribution * orientation))?;
    }
    Ok(())
}
