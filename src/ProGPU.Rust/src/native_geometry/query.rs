//! Neutral recorded path query admission and bounds.
use super::{
    ARC, Affine2d, CUBIC, E, GeometryQueryFigure, ImageRect, LINE, PathSegment, Point, QUADRATIC,
    append, finite, validate_figures,
};
use std::ops::Range;

mod arc;
mod arrangement;
mod bounds;
mod fill;
mod flatten;
mod polygon;
mod record_sink;
mod stroke;
use arc::EndpointArc;
pub use arrangement::{
    NativeGeometryOutline, NativeGeometryRelation, geometry_combine, geometry_compare_fill,
};
use bounds::{Bounds, World};
pub use fill::geometry_fill_contains;
pub use stroke::{
    GeometryQueryPen, GeometryStrokeQueryResult, NativeWidenedPath, geometry_stroke_query,
    geometry_widen,
};

#[derive(Clone, Copy, Debug)]
struct Edge {
    end: Point,
    curve: EdgeKind,
    flags: u8,
}

#[derive(Clone, Copy, Debug)]
enum EdgeKind {
    Line,
    Quadratic(Point),
    Cubic([Point; 2]),
    Arc(EndpointArc),
}

#[derive(Clone, Debug)]
struct Figure {
    start: Point,
    edges: Range<usize>,
    flags: u32,
}

/// Owned neutral geometry built from a complete canonical query partition.
///
/// Input metadata is copied into its actual recorded path format. Canonical
/// arcs follow the source recorder's endpoint-arc lowering for this API.
/// Rational segments remain a path-measure capability.
#[derive(Clone, Debug, Default)]
pub struct NativeGeometryPath {
    figures: Vec<Figure>,
    edges: Vec<Edge>,
}
impl NativeGeometryPath {
    /// Record every figure and incoming edge flag without retaining caller arrays.
    pub fn new(
        figures: &[GeometryQueryFigure],
        segments: &[PathSegment],
        segment_flags: &[u8],
    ) -> Result<Self, E> {
        validate_figures(figures, segments.len())?;
        if segment_flags.len() != segments.len() {
            return Err(E::InvalidArgument);
        }
        let mut path = Self::default();
        path.figures
            .try_reserve_exact(figures.len())
            .map_err(|_| E::OutOfMemory)?;
        path.edges
            .try_reserve_exact(segments.len())
            .map_err(|_| E::OutOfMemory)?;
        for &figure in figures {
            let first = path.edges.len();
            let mut end = figure.start;
            for at in figure.segment_range() {
                let segment = segments[at];
                let flags = segment_flags[at];
                if flags > 3 || end != segment.p0 {
                    return Err(E::InvalidArgument);
                }
                end = path.record_segment(segment, flags, true)?;
            }
            if figure.flags & GeometryQueryFigure::CLOSED != 0
                && figure.segment_count != 0
                && end != figure.start
            {
                return Err(E::InvalidArgument);
            }
            path.figures.push(Figure {
                start: figure.start,
                edges: first..path.edges.len(),
                flags: figure.flags,
            });
        }
        Ok(path)
    }

    fn record_segment(
        &mut self,
        segment: PathSegment,
        flags: u8,
        arc_smooth: bool,
    ) -> Result<Point, E> {
        let (end, curve) = match segment.kind {
            LINE if finite(segment.p1) => (segment.p1, EdgeKind::Line),
            QUADRATIC if finite(segment.p1) && finite(segment.p2) => {
                (segment.p2, EdgeKind::Quadratic(segment.p1))
            }
            CUBIC if finite(segment.p1) && finite(segment.p2) && finite(segment.p3) => {
                (segment.p3, EdgeKind::Cubic([segment.p1, segment.p2]))
            }
            ARC => {
                let (first, second) = EndpointArc::record(segment)?;
                append(
                    &mut self.edges,
                    Edge {
                        end: first.end,
                        curve: EdgeKind::Arc(first),
                        flags,
                    },
                )?;
                if let Some(second) = second {
                    append(
                        &mut self.edges,
                        Edge {
                            end: second.end,
                            curve: EdgeKind::Arc(second),
                            flags: flags | if arc_smooth { 2 } else { 0 },
                        },
                    )?;
                }
                return Ok(segment.p1);
            }
            _ => return Err(E::InvalidArgument),
        };
        append(&mut self.edges, Edge { end, curve, flags })?;
        Ok(end)
    }

    /// The number of recorded figures, including emptied or hollow figures.
    pub fn figure_count(&self) -> usize {
        self.figures.len()
    }

    /// Original fill participation of a recorded figure.
    pub fn figure_is_filled(&self, index: usize) -> Option<bool> {
        self.figures
            .get(index)
            .map(|figure| figure.flags & GeometryQueryFigure::FILLED != 0)
    }

    /// Original closure of a recorded figure, independent of endpoint equality.
    pub fn figure_is_closed(&self, index: usize) -> Option<bool> {
        self.figures
            .get(index)
            .map(|figure| figure.flags & GeometryQueryFigure::CLOSED != 0)
    }

    /// Original recorded edge flags. Split arcs include their forced-round
    /// incoming flag on the recorder's second edge.
    pub fn figure_edge_flags(
        &self,
        index: usize,
    ) -> Option<impl ExactSizeIterator<Item = u8> + '_> {
        let figure = self.figures.get(index)?;
        Some(
            self.edges[figure.edges.clone()]
                .iter()
                .map(|edge| edge.flags),
        )
    }

    /// Tight native bounds after the world transform. Every figure contributes
    /// its start point, including hollow, move-only and unstroked geometry.
    pub fn bounds(&self, world: Option<Affine2d>) -> Result<Option<ImageRect>, E> {
        let world = World::new(world)?;
        let mut bounds = Bounds::new();
        for figure in &self.figures {
            let mut source = figure.start;
            let mut current = world.point(source)?;
            bounds.include(current);
            for edge in &self.edges[figure.edges.clone()] {
                let end = world.point(edge.end)?;
                match edge.curve {
                    EdgeKind::Line => bounds.include(end),
                    EdgeKind::Quadratic(control) => {
                        let [a, b] = quadratic_as_cubic(source, control, edge.end);
                        bounds.include_cubic(current, world.point(a)?, world.point(b)?, end);
                    }
                    EdgeKind::Cubic([a, b]) => {
                        bounds.include_cubic(current, world.point(a)?, world.point(b)?, end);
                    }
                    EdgeKind::Arc(arc) => {
                        let mut cubic_start = current;
                        let cubics = arc.cubics(source)?;
                        if cubics.is_empty() {
                            bounds.include(end);
                        }
                        for [a, b, end] in cubics.iter() {
                            let cubic_end = world.point(end)?;
                            bounds.include_cubic(
                                cubic_start,
                                world.point(a)?,
                                world.point(b)?,
                                cubic_end,
                            );
                            cubic_start = cubic_end;
                        }
                    }
                }
                source = edge.end;
                current = end;
            }
        }
        bounds.rect()
    }
}

/// A synchronous bounds query with the original canonical geometry transport.
pub fn geometry_bounds(
    figures: &[GeometryQueryFigure],
    segments: &[PathSegment],
    segment_flags: &[u8],
    world: Option<Affine2d>,
) -> Result<Option<ImageRect>, E> {
    NativeGeometryPath::new(figures, segments, segment_flags)?.bounds(world)
}

fn quadratic_as_cubic(start: Point, control: Point, end: Point) -> [Point; 2] {
    [start, end].map(|point| Point {
        x: point.x + (control.x - point.x) * (2.0 / 3.0),
        y: point.y + (control.y - point.y) * (2.0 / 3.0),
    })
}
