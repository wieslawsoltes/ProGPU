//! Neutral source stroke-query preparation and analytic membership.
use super::{
    Affine2d, E, GeometryQueryFigure, ImageRect, NativeGeometryPath, PathSegment, Point, World,
    append, finite, flatten,
};
use crate::native_geometry::GEOMETRY_LIMIT;

mod dash;
mod hit;
mod legacy_bounds;
mod outline;
pub use outline::{NativeWidenedPath, geometry_widen};

/// Original neutral geometric stroke pen and cap/join values.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct GeometryQueryPen {
    /// Finite nonnegative source width, before the world transform.
    pub thickness: f32,
    /// Original miter ratio, at least one.
    pub miter_limit: f32,
    /// Signed offset in source thickness units.
    pub dash_offset: f32,
    /// Original flat/square/round/triangle cap value.
    pub start_cap: u32,
    /// Original flat/square/round/triangle cap value.
    pub end_cap: u32,
    /// Original cap value for interior dash and gap boundaries.
    pub dash_cap: u32,
    /// Original miter/bevel/round/miter-or-bevel join value.
    pub line_join: u32,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Cap {
    Flat,
    Square,
    Round,
    Triangle,
}
impl Cap {
    fn new(raw: u32) -> Result<Self, E> {
        Ok(match raw {
            0 => Self::Flat,
            1 => Self::Square,
            2 => Self::Round,
            3 => Self::Triangle,
            _ => return Err(E::InvalidArgument),
        })
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Join {
    Miter,
    Bevel,
    Round,
    MiterOrBevel,
}
impl Join {
    fn new(raw: u32) -> Result<Self, E> {
        Ok(match raw {
            0 => Self::Miter,
            1 => Self::Bevel,
            2 => Self::Round,
            3 => Self::MiterOrBevel,
            _ => return Err(E::InvalidArgument),
        })
    }
    fn resolved(self, round: bool) -> Self {
        if round { Self::Round } else { self }
    }
}

struct Style<'a> {
    width: f32,
    miter: f64,
    offset: f32,
    start: Cap,
    end: Cap,
    dash_cap: Cap,
    join: Join,
    dashes: &'a [f32],
}
impl<'a> Style<'a> {
    fn validate_transport(pen: GeometryQueryPen, dashes: &[f32], tolerance: f32) -> Result<(), E> {
        if !pen.thickness.is_finite()
            || pen.thickness < 0.0
            || !pen.miter_limit.is_finite()
            || pen.miter_limit < 1.0
            || !pen.dash_offset.is_finite()
            || !tolerance.is_finite()
            || tolerance <= 0.0
            || dashes.len() > GEOMETRY_LIMIT
            || pen.start_cap > 3
            || pen.end_cap > 3
            || pen.dash_cap > 3
            || pen.line_join > 3
        {
            return Err(E::InvalidArgument);
        }
        Ok(())
    }

    fn new(pen: GeometryQueryPen, dashes: &'a [f32], tolerance: f32) -> Result<Self, E> {
        Self::validate_transport(pen, dashes, tolerance)?;
        let start = Cap::new(pen.start_cap)?;
        let end = Cap::new(pen.end_cap)?;
        let dash_cap = Cap::new(pen.dash_cap)?;
        let join = Join::new(pen.line_join)?;
        validate_intervals(dashes)?;
        Ok(Self {
            width: pen.thickness,
            miter: f64::from(pen.miter_limit),
            offset: pen.dash_offset,
            start,
            end,
            dash_cap,
            join,
            dashes,
        })
    }

    fn caps(&self, polyline: &Polyline) -> [Cap; 2] {
        [
            if polyline.source_start || polyline.closed {
                self.start
            } else {
                self.dash_cap
            },
            if polyline.source_end || polyline.closed {
                self.end
            } else {
                self.dash_cap
            },
        ]
    }

    fn point_caps(&self, polyline: &Polyline) -> Option<[Cap; 2]> {
        // Point strokes use the source's unscaled, inclusive phase test.
        let visible = if self.dashes.is_empty() {
            true
        } else {
            let count = dash::effective_count(self.dashes);
            let mut length = 0.0;
            for index in 0..count {
                length += f64::from(self.dashes[index % self.dashes.len()]);
            }
            let mut offset = f64::from(self.offset) % length;
            if offset < 0.0 {
                offset += length;
            }
            let mut index = 0;
            let mut boundary = f64::from(self.dashes[0]);
            while index + 1 < count && boundary < offset {
                index += 1;
                boundary += f64::from(self.dashes[index % self.dashes.len()]);
            }
            index & 1 == 0
        };
        visible.then(|| {
            if polyline.closed {
                [Cap::Round; 2]
            } else {
                self.caps(polyline)
            }
        })
    }

    fn half_width(&self) -> f64 {
        f64::from(self.width) * 0.5
    }
}

pub(super) fn validate_intervals(dashes: &[f32]) -> Result<(), E> {
    use wide::{CmpGe, CmpGt, CmpLe, f32x4 as V};
    let mut positive = false;
    let mut chunks = dashes.chunks_exact(4);
    for chunk in &mut chunks {
        let v = V::new(chunk.try_into().expect("four dash intervals"));
        if !(v.cmp_ge(V::ZERO) & v.cmp_le(V::splat(f32::MAX))).all() {
            return Err(E::InvalidArgument);
        }
        positive |= v.cmp_gt(V::ZERO).any();
    }
    for &value in chunks.remainder() {
        if !value.is_finite() || value < 0.0 {
            return Err(E::InvalidArgument);
        }
        positive |= value > 0.0;
    }
    if !dashes.is_empty() && !positive {
        return Err(E::InvalidArgument);
    }
    Ok(())
}

#[derive(Clone, Copy)]
struct Line {
    start: Point,
    end: Point,
}
impl Line {
    fn length(self) -> f32 {
        (self.end.x - self.start.x).hypot(self.end.y - self.start.y)
    }
}

struct Polyline {
    points: Vec<Point>,
    round: Vec<bool>,
    closed: bool,
    source_start: bool,
    source_end: bool,
}
impl Polyline {
    fn new(start: Point, closed: bool, source_start: bool) -> Result<Self, E> {
        let mut points = Vec::new();
        let mut round = Vec::new();
        append(&mut points, start)?;
        append(&mut round, false)?;
        Ok(Self {
            points,
            round,
            closed,
            source_start,
            source_end: false,
        })
    }

    fn edges(&self) -> impl Iterator<Item = Line> + '_ {
        let count = if self.closed {
            self.points.len()
        } else {
            self.points.len().saturating_sub(1)
        };
        (0..count).map(|index| Line {
            start: self.points[index],
            end: self.points[(index + 1) % self.points.len()],
        })
    }
}

fn append_polylines(
    edges: &[flatten::FlatEdge],
    closed: bool,
    polylines: &mut Vec<Polyline>,
) -> Result<(), E> {
    if edges.is_empty() {
        return Ok(());
    }
    let gap = edges.iter().rposition(|edge| edge.flags & 1 == 0);
    let at = if closed {
        gap.map_or(0, |index| (index + 1) % edges.len())
    } else {
        0
    };
    let mut current: Option<Polyline> = None;
    let mut previous = None;
    for offset in 0..edges.len() {
        let index = (at + offset) % edges.len();
        let edge = edges[index];
        if edge.flags & 1 == 0 {
            if let Some(run) = current.take() {
                append(polylines, run)?;
            }
            previous = None;
            continue;
        }
        if current.is_none() {
            current = Some(Polyline::new(
                edge.start,
                closed && gap.is_none(),
                !closed && index == 0,
            )?);
        }
        let run = current.as_mut().expect("stroke run began");
        if run.points.last() != Some(&edge.start) {
            return Err(E::Unsupported);
        }
        let incoming = run.closed || run.points.len() > 1;
        if incoming && (previous == Some(edge.segment) || edge.flags & 2 != 0) {
            *run.round.last_mut().expect("run flag count") = true;
        }
        if edge.start != edge.end {
            append(&mut run.points, edge.end)?;
            append(&mut run.round, false)?;
        }
        run.source_end = !closed && index + 1 == edges.len();
        previous = Some(edge.segment);
    }
    if let Some(mut run) = current {
        if run.closed {
            while run.points.len() > 1 && run.points.first() == run.points.last() {
                let _ = run.points.pop();
                let ending_round = run.round.pop().expect("closed join inventory");
                run.round[0] |= ending_round;
            }
        }
        append(polylines, run)?;
    }
    Ok(())
}

fn polylines(
    path: &NativeGeometryPath,
    tolerance: f32,
    radius: f64,
    compact: bool,
) -> Result<Vec<Polyline>, E> {
    let identity = World::new(None)?;
    let sq = f64::from(tolerance) * f64::from(tolerance);
    let mut edges = Vec::new();
    edges
        .try_reserve_exact(path.edges.len() * 2 + path.figures.len())
        .map_err(|_| E::OutOfMemory)?;
    let mut offsets = Vec::new();
    if compact {
        offsets
            .try_reserve_exact(path.figures.len())
            .map_err(|_| E::OutOfMemory)?;
    }
    for figure in &path.figures {
        let closed = figure.flags & GeometryQueryFigure::CLOSED != 0;
        flatten::visit_figure(path, figure, identity, sq, radius, closed, |edge| {
            append(&mut edges, edge)
        })?;
        if compact {
            offsets.push(edges.len());
        }
    }
    let mut polylines = Vec::new();
    let mut start = 0;
    for (figure, end) in path.figures.iter().zip(offsets) {
        let closed = figure.flags & GeometryQueryFigure::CLOSED != 0;
        append_polylines(&edges[start..end], closed, &mut polylines)?;
        start = end;
    }
    Ok(polylines)
}

impl NativeGeometryPath {
    /// Native stroke membership. World transforms follow local stroke expansion;
    /// a singular inverse is independently reported as unsupported.
    pub fn stroke_contains(
        &self,
        pen: GeometryQueryPen,
        dashes: &[f32],
        point: Point,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<bool, E> {
        let style = Style::new(pen, dashes, tolerance)?;
        if !finite(point) {
            return Err(E::InvalidArgument);
        }
        let local = World::new(world)?.inverse(point)?;
        self.stroke_contains_local(&style, local, tolerance)
    }

    pub(super) fn stroke_contains_compat(
        &self,
        pen: GeometryQueryPen,
        dashes: &[f32],
        point: Point,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<bool, E> {
        let style = Style::new(pen, dashes, tolerance)?;
        let local = if world.is_some() {
            World::new(world)?.inverse(point)?
        } else {
            point
        };
        self.stroke_contains_local(&style, local, tolerance)
    }

    fn stroke_contains_local(
        &self,
        style: &Style<'_>,
        local: Point,
        tolerance: f32,
    ) -> Result<bool, E> {
        let half = style.width * 0.5;
        let polylines = polylines(self, tolerance, style.half_width(), half != 0.0)?;
        for polyline in &polylines {
            let hit = if polyline.points.len() == 1 {
                style.point_caps(polyline).is_some_and(|caps| {
                    hit::point(polyline.points[0], local, f64::from(half), caps)
                })
            } else if style.dashes.is_empty() {
                hit::solid(polyline, style, local, half)
            } else {
                hit::dashed(polyline, style, local)?
            };
            if hit {
                return Ok(true);
            }
        }
        Ok(false)
    }
}

/// Neutral stroke result selected by whether the request contains a point.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum GeometryStrokeQueryResult {
    /// Bounds of actual emitted coverage, empty when the stroke emitted nothing.
    Bounds(Option<ImageRect>),
    /// Whether the selected point is inside source stroke coverage.
    Contains(bool),
}

/// Query stroke bounds or point membership over the complete query transport.
#[expect(
    clippy::too_many_arguments,
    reason = "the public query maps the original independent transport arrays and query parameters"
)]
pub fn geometry_stroke_query(
    figures: &[GeometryQueryFigure],
    segments: &[PathSegment],
    flags: &[u8],
    pen: GeometryQueryPen,
    dashes: &[f32],
    world: Option<Affine2d>,
    point: Option<Point>,
    tolerance: f32,
) -> Result<GeometryStrokeQueryResult, E> {
    Style::validate_transport(pen, dashes, tolerance)?;
    let path = NativeGeometryPath::new(figures, segments, flags)?;
    match point {
        Some(point) => path
            .stroke_contains(pen, dashes, point, tolerance, world)
            .map(GeometryStrokeQueryResult::Contains),
        None => path
            .stroke_bounds(pen, dashes, tolerance, world)
            .map(GeometryStrokeQueryResult::Bounds),
    }
}
