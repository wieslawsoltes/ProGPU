//! Original convex glyph mesh and general physical source-path preparation.
use super::{
    prepare::{fill_geometry, geometry_error, wire_point},
    *,
};
use crate::{
    native_geometry::{
        NativeFillMode, NativeGeometryCaptureError, NativeGeometryRect, NativePathSimplification,
        NativeRecordedPath, NativeSimplifiedGeometrySink,
    },
    native_scene::{
        direct2d::{drawing::WHITE, wire_transform},
        semantic::source_draw::valid_source_coverage_frame,
        wire::{self, constants::*},
    },
};
use std::{
    cmp::{Ordering, Reverse},
    collections::{BTreeMap, BinaryHeap},
};

const MAXIMUM_VERTICES: usize = 1 << 20;
const PHYSICAL_LIMIT: f32 = 16_384.0;

/// Convex glyph coverage meshes prepared in the captured target frame.
#[derive(Clone, Debug)]
pub struct Direct2dPreparedGlyphCoverage {
    /// Ordered mesh records indexing the prepared vertices.
    pub meshes: Vec<wire::VertexMesh>,
    /// Coverage vertices in the frozen source frame referenced by the meshes.
    pub vertices: Vec<wire::MeshVertex>,
    /// Destination draw bounds enclosing the prepared coverage.
    pub bounds: wire::ImageRect,
    /// Physical source frame used by the coverage shader.
    pub frame: wire::SourceCoverageFrame,
}

/// General glyph coverage path prepared in its captured physical frame.
#[derive(Clone, Debug)]
pub struct Direct2dPreparedPathCoverage {
    /// Physical source path edges in producer order.
    pub segments: Vec<wire::PathSegment>,
    /// Winding path fill referencing the prepared edges.
    pub path: wire::PathFill,
    /// Physical source frame used for the path coverage draw.
    pub frame: wire::SourceCoverageFrame,
}

#[derive(Clone, Copy, Debug, Default)]
struct Bounds {
    left: f32,
    top: f32,
    right: f32,
    bottom: f32,
}

impl From<NativeGeometryRect> for Bounds {
    fn from(v: NativeGeometryRect) -> Self {
        Self {
            left: v.left,
            top: v.top,
            right: v.right,
            bottom: v.bottom,
        }
    }
}

impl Bounds {
    fn new([x, y]: [f32; 2]) -> Self {
        Self {
            left: x,
            top: y,
            right: x,
            bottom: y,
        }
    }

    fn include(&mut self, [x, y]: [f32; 2]) {
        self.left = self.left.min(x);
        self.top = self.top.min(y);
        self.right = self.right.max(x);
        self.bottom = self.bottom.max(y);
    }

    fn rectangle(self) -> wire::ImageRect {
        wire::ImageRect {
            x: self.left,
            y: self.top,
            width: self.right - self.left,
            height: self.bottom - self.top,
        }
    }
}

struct Contour {
    path: NativeRecordedPath,
    hull: Bounds,
    target_bounds: Bounds,
}

// This wrapper uses numeric equality, preserving the sweep's signed-zero ties.
// Bounds already have finite components from original geometry admission.
#[derive(Clone, Copy, PartialEq)]
struct Finite(f32);

impl Eq for Finite {}

impl PartialOrd for Finite {
    fn partial_cmp(&self, other: &Self) -> Option<Ordering> {
        Some(self.cmp(other))
    }
}

impl Ord for Finite {
    fn cmp(&self, other: &Self) -> Ordering {
        self.0.partial_cmp(&other.0).expect("finite contour bounds")
    }
}

fn disjoint(contours: &[Contour], bounds: impl Fn(&Contour) -> Bounds) -> Direct2dResult<bool> {
    let n = contours.len();
    let mut order = reserved(n)?;
    order.extend(0..n);
    order.sort_unstable_by_key(|&i| Finite(bounds(&contours[i]).left));
    let mut vertical = BTreeMap::<(Finite, usize), f32>::new();
    let mut right_edges = BinaryHeap::<Reverse<(Finite, usize)>>::new();
    right_edges.try_reserve(n).map_err(|_| D::OutOfMemory)?;
    for index in order {
        let area = bounds(&contours[index]);
        while let Some(&Reverse((right, retired))) = right_edges.peek() {
            if right.0 > area.left {
                break;
            }
            right_edges.pop();
            vertical.remove(&(Finite(bounds(&contours[retired]).top), retired));
        }
        if area.right <= area.left || area.bottom <= area.top {
            continue;
        }
        let low = (Finite(area.top), 0);
        if vertical
            .range(low..)
            .next()
            .is_some_and(|(key, _)| key.0.0 < area.bottom)
            || vertical
                .range(..low)
                .next_back()
                .is_some_and(|(_, &bottom)| bottom > area.top)
        {
            return Ok(false);
        }
        vertical.insert((Finite(area.top), index), area.bottom);
        right_edges.push(Reverse((Finite(area.right), index)));
    }
    Ok(true)
}

#[derive(Default)]
struct ContourSink {
    points: Vec<[f32; 2]>,
    begun: bool,
    closed: bool,
    status: Option<D>,
}

impl ContourSink {
    fn append(&mut self, p: wire::Point) {
        if self.status.is_some() {
            return;
        }
        let p = [p.x, p.y];
        if !finite(p) {
            self.status = Some(D::InvalidArgument);
        } else if self.points.len() == MAXIMUM_VERTICES || self.points.try_reserve(1).is_err() {
            self.status = Some(D::OutOfMemory);
        } else {
            self.points.push(p);
        }
    }

    fn finish(self) -> Direct2dResult<Vec<[f32; 2]>> {
        if let Some(error) = self.status {
            Err(error)
        } else if self.begun && self.closed {
            Ok(self.points)
        } else {
            Err(D::InvalidArgument)
        }
    }
}

impl NativeSimplifiedGeometrySink for ContourSink {
    fn set_fill_mode(&mut self, _: NativeFillMode) {}
    fn set_segment_flags(&mut self, _: u32) {}

    fn begin_figure(&mut self, start: wire::Point, filled: bool) {
        if self.begun || !filled {
            self.status = Some(D::InvalidArgument);
        } else {
            self.begun = true;
            self.append(start);
        }
    }

    fn add_lines(&mut self, points: &[wire::Point]) {
        if !self.begun || self.closed {
            self.status = Some(D::InvalidArgument);
        } else {
            for &point in points {
                if self.status.is_some() {
                    break;
                }
                self.append(point);
            }
        }
    }

    fn add_cubics(&mut self, _: &[[wire::Point; 3]]) {
        self.status = Some(D::InvalidArgument);
    }

    fn end_figure(&mut self, closed: bool) {
        if !self.begun || self.closed || !closed {
            self.status = Some(D::InvalidArgument);
        }
        self.closed = true;
    }
}

fn source_frame(target: &Direct2dGlyphTarget) -> wire::SourceCoverageFrame {
    wire::SourceCoverageFrame {
        struct_size: wire::SourceCoverageFrame::WIRE_SIZE as u32,
        version: 1,
        dpi_scale_x: target.dpi[0] / 96.0,
        dpi_scale_y: target.dpi[1] / 96.0,
        pixel_width: target.pixels[0],
        pixel_height: target.pixels[1],
        flags: 0,
        reserved: 0,
    }
}

fn determinant(transform: Affine) -> f64 {
    let [a, b, c, d, _, _] = transform.0.map(f64::from);
    a * d - b * c
}

impl Direct2dPreparedGlyphRun {
    /// Prepare actual disjoint convex coverage with original physical positions.
    /// A valid but unadmitted contour returns the general winding route.
    pub fn prepare_coverage(&self) -> Direct2dResult<Option<Direct2dPreparedGlyphCoverage>> {
        let original = self.request();
        let target = original.target();
        let aliased = target.antialias == Direct2dTextAntialiasMode::Aliased;
        if !aliased && target.antialias != Direct2dTextAntialiasMode::Grayscale {
            return Ok(None);
        }
        if self.occurrences().len() != original.indices().len() {
            return Err(D::InvalidArgument);
        }
        let frame = source_frame(target);
        let dpi = [frame.dpi_scale_x, frame.dpi_scale_y];
        if !finite(dpi) || dpi.into_iter().any(|v| v <= 0.0) {
            return Err(D::InvalidArgument);
        }
        let [a, b, c, d, tx, ty] = target.transform.0;
        let physical = Affine([
            a * dpi[0],
            b * dpi[1],
            c * dpi[0],
            d * dpi[1],
            tx * dpi[0],
            ty * dpi[1],
        ]);
        if physical.0.iter().any(|v| !v.is_finite()) || determinant(physical) == 0.0 {
            return Ok(None);
        }
        let [m11, m12, m21, m22, _, _] = physical.0;
        let a = m11 * m11 + m12 * m12;
        let b = m21 * m21 + m22 * m22;
        let c = m11 * m21 + m12 * m22;
        let extent =
            original.em_size() * ((a + b + ((a - b) * (a - b) + 4.0 * c * c).sqrt()) * 0.5).sqrt();
        if !extent.is_finite() || extent <= 0.0 {
            return Ok(None);
        }
        let mut canonical = 75.0f32;
        while canonical < extent {
            canonical *= 2.0;
            if !canonical.is_finite() {
                return Ok(None);
            }
        }
        while canonical * 0.5 >= extent {
            canonical *= 0.5;
        }
        let ratio = original.em_size() / canonical;
        let unit = ratio * 0.125;
        let tolerance = ratio * 0.25;
        if !ratio.is_finite() || unit <= 0.0 || tolerance <= 0.0 {
            return Ok(None);
        }

        let source = self.segments();
        let mut contours = Vec::new();
        let mut next = 0;
        for occurrence in self.occurrences() {
            let count = occurrence.segment_count as usize;
            if occurrence.first_segment as usize != next || count > source.len() - next {
                return Err(D::InvalidArgument);
            }
            let stop = next + count;
            while next < stop {
                let first = next;
                let start = source[first].points[0];
                let mut previous = start;
                let mut hull = Bounds::new(start);
                loop {
                    let segment = &source[next];
                    if segment.kind > 2 || segment.points[0] != previous {
                        return Ok(None);
                    }
                    let end = segment.kind as usize + 1;
                    for &p in &segment.points[1..=end] {
                        hull.include(p);
                    }
                    previous = segment.points[end];
                    next += 1;
                    if next == stop || previous == start {
                        break;
                    }
                }
                if previous != start {
                    return Ok(None);
                }
                let path = fill_geometry(&source[first..next])?;
                let target_bounds = path
                    .get_bounds(Some(wire_transform(physical)))
                    .map_err(geometry_error)?
                    .into();
                contours.try_reserve(1).map_err(|_| D::OutOfMemory)?;
                contours.push(Contour {
                    path,
                    hull,
                    target_bounds,
                });
            }
        }
        if next != source.len() {
            return Err(D::InvalidArgument);
        }
        if !disjoint(&contours, |v| v.target_bounds)?
            && (!aliased || !disjoint(&contours, |v| v.hull)?)
        {
            return Ok(None);
        }

        let mut candidate = Direct2dPreparedGlyphCoverage {
            meshes: reserved(contours.len())?,
            vertices: Vec::new(),
            bounds: wire::ImageRect::default(),
            frame,
        };
        for contour in contours {
            let mut sink = ContourSink::default();
            contour
                .path
                .simplify_into(NativePathSimplification::Lines, tolerance, None, &mut sink)
                .map_err(geometry_error)?;
            let mut points = sink.finish()?;
            for p in &mut points {
                let Some(value) = quantize(*p, [contour.hull.left, contour.hull.top], unit) else {
                    return Ok(None);
                };
                *p = value;
            }
            points.dedup();
            if points.len() > 1 && points.first() == points.last() {
                points.pop();
            }
            let Some(direction) = convex_direction(&points) else {
                return Ok(None);
            };
            if !mesh(&mut candidate, &points, direction, aliased, physical, dpi)? {
                return Ok(None);
            }
        }
        let mut bounds = candidate
            .vertices
            .first()
            .map_or_else(Bounds::default, |v| {
                Bounds::new([v.texture_coordinate.x, v.texture_coordinate.y])
            });
        for vertex in &candidate.vertices {
            bounds.include([vertex.texture_coordinate.x, vertex.texture_coordinate.y]);
        }
        candidate.bounds = bounds.rectangle();
        if !finite([candidate.bounds.width, candidate.bounds.height]) {
            return Ok(None);
        }
        Ok(Some(candidate))
    }

    /// Generate the independently classified physical line path for grayscale.
    pub fn prepare_path_coverage(&self) -> Direct2dResult<Option<Direct2dPreparedPathCoverage>> {
        let target = self.request().target();
        if target.antialias != Direct2dTextAntialiasMode::Grayscale {
            return Ok(None);
        }
        let source = self
            .fill_geometry()?
            .capture_fill()
            .map_err(|error| match error {
                NativeGeometryCaptureError::Capacity => D::Failure,
                NativeGeometryCaptureError::Geometry(error) => geometry_error(error),
            })?;
        prepare_direct2d_source_path(
            source.segments(),
            target.transform,
            source_frame(target),
            source.fill_rule(),
        )
    }
}

fn quantize(p: [f32; 2], origin: [f32; 2], unit: f32) -> Option<[f32; 2]> {
    let delta = [(p[0] - origin[0]) / unit, (p[1] - origin[1]) / unit];
    if delta.iter().any(|v| !(0.0..=4_194_304.0).contains(v)) {
        return None;
    }
    let p = [
        origin[0] + delta[0].round() * unit,
        origin[1] + delta[1].round() * unit,
    ];
    finite(p).then_some(p)
}

fn convex_direction(points: &[[f32; 2]]) -> Option<f64> {
    let n = points.len();
    if n < 3 {
        return None;
    }
    let mut direction = 0.0;
    for i in 0..n {
        let [px, py] = points[i].map(f64::from);
        let [qx, qy] = points[(i + 1) % n].map(f64::from);
        let [rx, ry] = points[(i + 2) % n].map(f64::from);
        let cross = (qx - px) * (ry - qy) - (qy - py) * (rx - qx);
        if cross != 0.0 {
            if direction != 0.0 && (cross > 0.0) != (direction > 0.0) {
                return None;
            }
            direction = cross;
        }
    }
    if direction == 0.0 {
        return None;
    }
    let upper = |[x, y]: [f32; 2]| y > 0.0 || (y == 0.0 && x >= 0.0);
    let mut rotations = 0;
    for i in 0..n {
        let [px, py] = points[i];
        let [qx, qy] = points[(i + 1) % n];
        let [rx, ry] = points[(i + 2) % n];
        let first = [qx - px, qy - py];
        let second = [rx - qx, ry - qy];
        let [a, b] = first.map(f64::from);
        let [c, d] = second.map(f64::from);
        if a * d - b * c == 0.0 && a * c + b * d <= 0.0 {
            return None;
        }
        let crosses = if direction > 0.0 {
            !upper(first) && upper(second)
        } else {
            upper(first) && !upper(second)
        };
        rotations += usize::from(crosses);
    }
    (rotations == 1).then_some(direction)
}

fn vertex(
    p: [f32; 2],
    direction: [f32; 2],
    coverage: f32,
    physical: Affine,
    dpi: [f32; 2],
) -> Option<wire::MeshVertex> {
    let [a, b, c, d, _, _] = physical.0;
    let [dx, dy] = direction;
    let mut p = physical.transform_point(p);
    if dx != 0.0 || dy != 0.0 {
        let projected = [dx * a + dy * c + 0.0, dx * b + dy * d + 0.0];
        let length = (projected[0] * projected[0] + projected[1] * projected[1]).sqrt();
        if !length.is_finite() || length == 0.0 {
            return None;
        }
        p[0] += projected[0] / length * 0.5;
        p[1] += projected[1] / length * 0.5;
    }
    let target = [p[0] / dpi[0], p[1] / dpi[1]];
    finite(target).then_some(wire::MeshVertex {
        position: wire_point(p),
        texture_coordinate: wire_point(target),
        color: wire::Color {
            a: coverage,
            ..WHITE
        },
    })
}

fn mesh(
    candidate: &mut Direct2dPreparedGlyphCoverage,
    points: &[[f32; 2]],
    direction: f64,
    aliased: bool,
    physical: Affine,
    dpi: [f32; 2],
) -> Direct2dResult<bool> {
    let n = points.len();
    let required = (n - 2) * 3 + if aliased { 0 } else { n * 9 };
    if required > MAXIMUM_VERTICES - candidate.vertices.len() {
        return Err(D::OutOfMemory);
    }
    let mut normals = reserved(if aliased { 0 } else { n })?;
    if !aliased {
        let sign = if direction > 0.0 { 1.0 } else { -1.0 };
        for i in 0..n {
            let [px, py] = points[i];
            let [qx, qy] = points[(i + 1) % n];
            let (dx, dy) = (qx - px, qy - py);
            let length = (dx * dx + dy * dy).sqrt();
            if !length.is_finite() || length == 0.0 {
                return Ok(false);
            }
            normals.push([dy / length * sign, -dx / length * sign]);
        }
    }
    let mut inner = reserved(n)?;
    let mut outer = reserved(if aliased { 0 } else { n })?;
    for (i, &p) in points.iter().enumerate() {
        if aliased {
            let Some(vertex) = vertex(p, [0.0; 2], 1.0, physical, dpi) else {
                return Ok(false);
            };
            inner.push(vertex);
        } else {
            let prev = normals[(i + n - 1) % n];
            let next = normals[i];
            let Some(inner_vertex) = vertex(
                p,
                [-prev[0] - next[0], -prev[1] - next[1]],
                1.0,
                physical,
                dpi,
            ) else {
                return Ok(false);
            };
            let Some(before) = vertex(p, prev, 0.0, physical, dpi) else {
                return Ok(false);
            };
            let Some(after) = vertex(p, next, 0.0, physical, dpi) else {
                return Ok(false);
            };
            inner.push(inner_vertex);
            outer.push([before, after]);
        }
    }
    if !aliased {
        let [a, b, c, d, _, _] = physical.0.map(f64::from);
        for i in 0..n {
            let j = (i + 1) % n;
            let dx = f64::from(points[j][0]) - f64::from(points[i][0]);
            let dy = f64::from(points[j][1]) - f64::from(points[i][1]);
            let x = dx * a + dy * c;
            let y = dx * b + dy * d;
            let ix = f64::from(inner[j].position.x) - f64::from(inner[i].position.x);
            let iy = f64::from(inner[j].position.y) - f64::from(inner[i].position.y);
            if ix * x + iy * y <= 0.0 {
                return Ok(false);
            }
        }
    }
    let start = candidate.vertices.len();
    let needed = start + required;
    if needed > candidate.vertices.capacity() {
        let capacity = needed.max(
            (candidate.vertices.capacity() * 2)
                .max(64)
                .min(MAXIMUM_VERTICES),
        );
        candidate
            .vertices
            .try_reserve_exact(capacity - start)
            .map_err(|_| D::OutOfMemory)?;
    }
    for i in 1..n - 1 {
        candidate
            .vertices
            .extend([inner[0], inner[i], inner[i + 1]]);
    }
    if !aliased {
        for i in 0..n {
            let j = (i + 1) % n;
            let [before, after] = outer[i];
            let [next_before, _] = outer[j];
            if direction < 0.0 {
                candidate.vertices.extend([
                    inner[i],
                    after,
                    next_before,
                    inner[i],
                    next_before,
                    inner[j],
                ]);
            } else {
                candidate.vertices.extend([
                    inner[i],
                    after,
                    inner[j],
                    after,
                    next_before,
                    inner[j],
                ]);
            }
            candidate.vertices.extend([inner[i], before, after]);
        }
    }
    candidate.meshes.push(wire::VertexMesh {
        struct_size: wire::VertexMesh::WIRE_SIZE as u32,
        flags: VERTEX_MESH_EDGE_ALIASED,
        topology: VERTEX_MESH_TRIANGLES,
        color_blend_mode: 5,
        vertex_offset: start as u32,
        vertex_count: required as u32,
        transform: wire_transform(Affine::IDENTITY),
        ..Default::default()
    });
    Ok(true)
}

/// Original general grayscale source coverage. The paint/clip scopes remain
/// owned by the consumer and the original source contours remain immutable.
pub fn prepare_direct2d_source_path(
    source: &[wire::PathSegment],
    transform: Affine,
    frame: wire::SourceCoverageFrame,
    fill_rule: u32,
) -> Direct2dResult<Option<Direct2dPreparedPathCoverage>> {
    if source.is_empty()
        || source.len() > MAXIMUM_SEGMENTS
        || fill_rule > 1
        || !valid_source_coverage_frame(&frame)
        || transform.0.iter().any(|v| !v.is_finite())
        || determinant(transform) == 0.0
    {
        return Ok(None);
    }
    let mut segments = reserved((source.len() * 4).min(MAXIMUM_SEGMENTS))?;
    let mut bounds = Bounds {
        left: PHYSICAL_LIMIT,
        top: PHYSICAL_LIMIT,
        right: -PHYSICAL_LIMIT,
        bottom: -PHYSICAL_LIMIT,
    };
    let mut append = |a: wire::Point, b: wire::Point| -> Direct2dResult<bool> {
        if segments.len() == MAXIMUM_SEGMENTS {
            return Ok(false);
        }
        segments.try_reserve(1).map_err(|_| D::OutOfMemory)?;
        segments.push(wire::PathSegment {
            p0: a,
            p1: b,
            kind: PATH_SEGMENT_LINE,
            ..Default::default()
        });
        bounds.include([a.x, a.y]);
        bounds.include([b.x, b.y]);
        Ok(true)
    };
    let mut open = false;
    let mut contour_start = wire::Point::default();
    let mut contour_end = wire::Point::default();
    for &segment in source {
        if !matches!(segment.kind, PATH_SEGMENT_LINE | PATH_SEGMENT_CUBIC)
            || segment.pad0 != 0
            || segment.pad1 != 0
            || segment.pad2 != 0
        {
            return Ok(None);
        }
        if !open {
            contour_start = segment.p0;
            open = true;
        } else if contour_end != segment.p0 {
            return Ok(None);
        }
        let line = segment.kind == PATH_SEGMENT_LINE;
        contour_end = if line { segment.p1 } else { segment.p3 };
        if contour_end == contour_start {
            open = false;
        }
        let Some(p0) = source_path_point(segment.p0, transform, &frame) else {
            return Ok(None);
        };
        let Some(p1) = source_path_point(segment.p1, transform, &frame) else {
            return Ok(None);
        };
        if line {
            if !append(p0, p1)? {
                return Ok(None);
            }
            continue;
        }
        let Some(p2) = source_path_point(segment.p2, transform, &frame) else {
            return Ok(None);
        };
        let Some(p3) = source_path_point(segment.p3, transform, &frame) else {
            return Ok(None);
        };
        let points = [p0, p1, p2, p3].map(|p| [f64::from(p.x), f64::from(p.y)]);
        let start = weighted_points(points, [6.0, -12.0, 6.0, 0.0]);
        let end = weighted_points(points, [0.0, 6.0, -12.0, 6.0]);
        let derivative = [start, end, [0.0; 2], [0.0; 2]];
        let fits = |t, h| {
            let a = weighted_points(derivative, [1.0 - t, t, 0.0, 0.0]);
            let b = weighted_points(derivative, [1.0 - t - h, t + h, 0.0, 0.0]);
            let maximum = a[0].abs().max(a[1].abs()).max(b[0].abs()).max(b[1].abs());
            maximum * h * h <= 1.5
        };
        let (mut t, mut h) = (0.0, 1.0);
        let mut previous = p0;
        while t < 1.0 {
            while 2.0 * h <= 1.0 - t && t % (2.0 * h) == 0.0 && fits(t, 2.0 * h) {
                h *= 2.0;
            }
            while h > 1.0 - t || !fits(t, h) {
                h *= 0.5;
                if h < 1.0 / 1_048_576.0 {
                    return Ok(None);
                }
            }
            t += h;
            let u = 1.0 - t;
            let next = weighted_points(
                points,
                [u * u * u, 3.0 * u * u * t, 3.0 * u * t * t, t * t * t],
            );
            let next =
                wire_point(next.map(|v| grid_zero(((v * 16.0 + 0.5).floor() * 0.0625) as f32)));
            if !append(previous, next)? {
                return Ok(None);
            }
            previous = next;
        }
    }
    if open
        || bounds.left >= bounds.right
        || bounds.top >= bounds.bottom
        || bounds.right.ceil() - bounds.left.floor() + 2.0 > 8192.0
        || bounds.bottom.ceil() - bounds.top.floor() + 2.0 > 8192.0
    {
        return Ok(None);
    }
    let path = wire::PathFill {
        segment_count: segments.len() as u64,
        min_x: bounds.left,
        min_y: bounds.top,
        max_x: bounds.right,
        max_y: bounds.bottom,
        color: WHITE,
        transform: wire_transform(Affine::IDENTITY),
        fill_rule,
        sample_grid: 8,
        ..Default::default()
    };
    Ok(Some(Direct2dPreparedPathCoverage {
        segments,
        path,
        frame,
    }))
}

fn source_path_point(
    p: wire::Point,
    transform: Affine,
    frame: &wire::SourceCoverageFrame,
) -> Option<wire::Point> {
    let [x, y] = transform.transform_point([p.x, p.y]);
    let physical = [x * frame.dpi_scale_x, y * frame.dpi_scale_y];
    if physical
        .iter()
        .any(|v| !v.is_finite() || v.abs() > PHYSICAL_LIMIT)
    {
        return None;
    }
    Some(wire_point(
        physical.map(|v| grid_zero((v * 16.0).ceil() * 0.0625)),
    ))
}

fn weighted_points(points: [[f64; 2]; 4], weights: [f64; 4]) -> [f64; 2] {
    let mut result = [0.0; 2];
    for (p, weight) in points.into_iter().zip(weights) {
        result[0] += p[0] * weight;
        result[1] += p[1] * weight;
    }
    result
}

// The original x86 path converts rounded grid integers through an integer
// register. ARM, WASM and the scalar branch preserve the signed FP zero.
fn grid_zero(value: f32) -> f32 {
    if cfg!(target_feature = "sse2") && value == 0.0 {
        0.0
    } else {
        value
    }
}
