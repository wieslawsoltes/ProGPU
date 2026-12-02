//! Original fixed-shape arcs, WPF cubic controls and collapsed contour order.
use super::*;
use std::f32::consts::{FRAC_PI_2, PI, TAU};

pub(super) const ARC_AS_BEZIER: f64 = 0.5522847498307933984;
pub(super) type Vertex = [f64; 2];
pub(super) type Cubic = [Vertex; 4];

pub(super) fn path(segments: Vec<wire::PathSegment>, smooth: bool) -> Result<MilPathGeometry> {
    MilPathGeometry::from_stroke_contours(items([contour(segments, smooth)?])?)
}

pub(super) fn contour(
    segments: Vec<wire::PathSegment>,
    smooth: bool,
) -> Result<MilPathStrokeContour> {
    let count = segments.len();
    let mut joins = Vec::new();
    joins.try_reserve_exact(count).map_err(|_| CAPACITY)?;
    joins.resize(count, u8::from(smooth));
    MilPathStrokeContour::new(segments, joins, true, false, false)
}

pub(super) fn rectangle_vertices([x, y, w, h]: [f64; 4]) -> [Vertex; 4] {
    [[x, y], [x + w, y], [x + w, y + h], [x, y + h]]
}

pub(super) fn lines<const N: usize>(vertices: [Vertex; N]) -> Result<Vec<wire::PathSegment>> {
    items(std::array::from_fn::<_, N, _>(|index| {
        line(vertices[index], vertices[(index + 1) % N])
    }))
}

pub(super) fn line(a: Vertex, b: Vertex) -> wire::PathSegment {
    wire::PathSegment {
        p0: point(a),
        p1: point(b),
        kind: PATH_SEGMENT_LINE,
        ..Default::default()
    }
}

pub(super) fn ellipse_arc([x, y]: Vertex, [rx, ry]: Vertex) -> wire::PathSegment {
    let first = [x + rx, y];
    arc(first, first, [x, y], [rx, ry], 0.0, TAU)
}

pub(super) fn ellipse_quarters([x, y]: Vertex, [rx, ry]: Vertex) -> [wire::PathSegment; 4] {
    let points = [[x + rx, y], [x, y + ry], [x - rx, y], [x, y - ry]];
    let angles = [0.0, FRAC_PI_2, PI, PI + FRAC_PI_2];
    std::array::from_fn(|index| {
        arc(
            points[index],
            points[(index + 1) % 4],
            [x, y],
            [rx, ry],
            angles[index],
            FRAC_PI_2,
        )
    })
}

pub(super) fn arc(
    first: Vertex,
    last: Vertex,
    center: Vertex,
    radii: Vertex,
    start: f32,
    sweep: f32,
) -> wire::PathSegment {
    wire::PathSegment {
        p0: point(first),
        p1: point(last),
        p2: point(center),
        p3: point(radii),
        kind: PATH_SEGMENT_ARC,
        pad0: start.to_bits(),
        pad1: sweep.to_bits(),
        ..Default::default()
    }
}

pub(super) fn arc_rectangle(
    [x, y, w, h]: [f64; 4],
    radii: Vertex,
) -> Result<Vec<wire::PathSegment>> {
    let right = x + w;
    let bottom = y + h;
    let radii = clamp_radii([right - x, bottom - y], radii);
    arc_rectangle_edges([x, y, right, bottom], radii)
}

pub(super) fn arc_rectangle_edges(
    [x, y, right, bottom]: [f64; 4],
    [rx, ry]: Vertex,
) -> Result<Vec<wire::PathSegment>> {
    if rx == 0.0 || ry == 0.0 {
        return lines([[x, y], [right, y], [right, bottom], [x, bottom]]);
    }
    let points = [
        [x, y + ry],
        [x + rx, y],
        [right - rx, y],
        [right, y + ry],
        [right, bottom - ry],
        [right - rx, bottom],
        [x + rx, bottom],
        [x, bottom - ry],
    ];
    let centers = [
        [x + rx, y + ry],
        [right - rx, y + ry],
        [right - rx, bottom - ry],
        [x + rx, bottom - ry],
    ];
    let angles = [PI, PI + FRAC_PI_2, 0.0, FRAC_PI_2];
    items(std::array::from_fn::<_, 8, _>(|index| {
        let start = points[index];
        let end = points[(index + 1) % points.len()];
        if index % 2 == 0 {
            arc(
                start,
                end,
                centers[index / 2],
                [rx, ry],
                angles[index / 2],
                FRAC_PI_2,
            )
        } else {
            line(start, end)
        }
    }))
}

/// The source WPF rectangle transcript uses source double radii and corners
/// before narrowing every individual control and endpoint.
pub(super) fn wpf_rectangle(rect: [f64; 4], radii: Vertex) -> Result<Vec<wire::PathSegment>> {
    let [_, _, w, h] = rect;
    let [rx, ry] = clamp_radii([w, h], radii);
    if rx == 0.0 || ry == 0.0 {
        return lines(rectangle_vertices(rect));
    }
    let curves = rounded_cubics(rect, [rx, ry]);
    items(std::array::from_fn::<_, 8, _>(|index| {
        let [a, b, c, d] = curves[index];
        if index % 2 == 0 {
            wire::PathSegment {
                p0: point(a),
                p1: point(b),
                p2: point(c),
                p3: point(d),
                kind: PATH_SEGMENT_CUBIC,
                ..Default::default()
            }
        } else {
            line(a, d)
        }
    }))
}

pub(super) fn rounded_cubics([x, y, w, h]: [f64; 4], [rx, ry]: Vertex) -> [Cubic; 8] {
    let right = x + w;
    let bottom = y + h;
    let bx = (1.0 - ARC_AS_BEZIER) * rx;
    let by = (1.0 - ARC_AS_BEZIER) * ry;
    let start = [x, y + ry];
    let top_left = [x + rx, y];
    let top_right = [right - rx, y];
    let right_start = [right, y + ry];
    let right_end = [right, bottom - ry];
    let bottom_right = [right - rx, bottom];
    let bottom_left = [x + rx, bottom];
    let left_end = [x, bottom - ry];
    [
        [start, [x, y + by], [x + bx, y], top_left],
        line_cubic(top_left, top_right),
        [top_right, [right - bx, y], [right, y + by], right_start],
        line_cubic(right_start, right_end),
        [
            right_end,
            [right, bottom - by],
            [right - bx, bottom],
            bottom_right,
        ],
        line_cubic(bottom_right, bottom_left),
        [bottom_left, [x + bx, bottom], [x, bottom - by], left_end],
        line_cubic(left_end, start),
    ]
}

fn line_cubic(start: Vertex, end: Vertex) -> Cubic {
    [
        start,
        std::array::from_fn(|axis| start[axis] + (end[axis] - start[axis]) / 3.0),
        std::array::from_fn(|axis| start[axis] + (end[axis] - start[axis]) * (2.0 / 3.0)),
        end,
    ]
}

pub(super) fn ellipse_bounds_cubics(center: Vertex, radii: Vertex) -> Result<[Cubic; 4]> {
    let [cx, cy] = center.map(|value| value as f32);
    let [rx, ry] = radii.map(|value| (value as f32).abs());
    if ![cx, cy, rx, ry].into_iter().all(f32::is_finite) || rx <= 0.0 || ry <= 0.0 {
        return Err(UNSUPPORTED);
    }
    let mx = (f64::from(rx) * ARC_AS_BEZIER) as f32;
    let my = (f64::from(ry) * ARC_AS_BEZIER) as f32;
    let [left, top, right, bottom] = [cx - rx, cy - ry, cx + rx, cy + ry];
    let curves = [
        [
            [right, cy],
            [right, cy + my],
            [cx + mx, bottom],
            [cx, bottom],
        ],
        [[cx, bottom], [cx - mx, bottom], [left, cy + my], [left, cy]],
        [[left, cy], [left, cy - my], [cx - mx, top], [cx, top]],
        [[cx, top], [cx + mx, top], [right, cy - my], [right, cy]],
    ];
    Ok(curves.map(|curve| curve.map(|coord| coord.map(f64::from))))
}

pub(super) fn degenerate_ellipse_vertices([x, y]: Vertex, [rx, ry]: Vertex) -> [Vertex; 4] {
    if rx == 0.0 {
        [[x, y], [x, y + ry], [x, y], [x, y - ry]]
    } else {
        [[x + rx, y], [x, y], [x - rx, y], [x, y]]
    }
}

pub(super) fn collapsed_rectangle_outline(
    [left, top, right, bottom]: [f64; 4],
    radii: Vertex,
    pen: MilPathPen<'_>,
) -> Result<Vec<wire::PathSegment>> {
    let width = right - left;
    let height = bottom - top;
    let half = pen.thickness * 0.5;
    let [rx, ry] = radii;
    if (rx > 0.0 && ry > 0.0) || pen.line_join == STROKE_JOIN_ROUND {
        let radii = clamp_radii([width, height], [rx + half, ry + half]);
        return arc_rectangle_edges([left, top, right, bottom], radii);
    }
    let offset = if pen.line_join == STROKE_JOIN_BEVEL {
        half
    } else {
        (2.0 - std::f64::consts::SQRT_2 * pen.miter_limit).clamp(0.0, 1.0) * half
    };
    let offset = offset.clamp(0.0, 0.5 * width.min(height));
    if offset == 0.0 {
        return lines([[left, top], [right, top], [right, bottom], [left, bottom]]);
    }
    lines([
        [left, top + offset],
        [left + offset, top],
        [right - offset, top],
        [right, top + offset],
        [right, bottom - offset],
        [right - offset, bottom],
        [left + offset, bottom],
        [left, bottom - offset],
    ])
}

pub(super) fn clamp_radii([width, height]: Vertex, [rx, ry]: Vertex) -> Vertex {
    [rx.clamp(0.0, width * 0.5), ry.clamp(0.0, height * 0.5)]
}

pub(super) fn point([x, y]: Vertex) -> wire::Point {
    wire::Point {
        x: x as f32,
        y: y as f32,
    }
}

pub(super) fn items<T, const N: usize>(items: [T; N]) -> Result<Vec<T>> {
    let mut storage = Vec::new();
    storage.try_reserve_exact(N).map_err(|_| CAPACITY)?;
    storage.extend(items);
    Ok(storage)
}
