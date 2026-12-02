//! Filled canonical contours and the neutral CPU winding/edge boundary rule.
use super::{
    E, Figure, GeometryQueryFigure, NativeGeometryPath, PathSegment, Point, World, append, finite,
    flatten,
};
use crate::native_geometry::GEOMETRY_LIMIT;
use crate::native_scene::wire::{
    Affine2d,
    constants::{FILL_RULE_EVEN_ODD, FILL_RULE_NON_ZERO},
};

impl NativeGeometryPath {
    pub(in crate::native_geometry) fn record_fill(segments: &[PathSegment]) -> Result<Self, E> {
        if segments.len() > GEOMETRY_LIMIT {
            return Err(E::InvalidArgument);
        }
        let mut path = Self::default();
        path.edges
            .try_reserve_exact(segments.len())
            .map_err(|_| E::OutOfMemory)?;
        let mut open: Option<Figure> = None;
        let mut previous = Point::default();
        for &segment in segments {
            if !finite(segment.p0) {
                return Err(E::InvalidArgument);
            }
            if open.is_none() || previous != segment.p0 {
                if let Some(mut figure) = open.take() {
                    figure.edges.end = path.edges.len();
                    append(&mut path.figures, figure)?;
                }
                let index = path.edges.len();
                open = Some(Figure {
                    start: segment.p0,
                    edges: index..index,
                    flags: GeometryQueryFigure::FILLED | GeometryQueryFigure::CLOSED,
                });
            }
            previous = path.record_segment(segment, 1, false)?;
            if open.as_ref().is_some_and(|figure| previous == figure.start) {
                let mut figure = open.take().expect("open filled contour");
                figure.edges.end = path.edges.len();
                append(&mut path.figures, figure)?;
            }
        }
        if let Some(mut figure) = open {
            figure.edges.end = path.edges.len();
            append(&mut path.figures, figure)?;
        }
        Ok(path)
    }

    /// Synchronous point containment over filled figures with implicit closure
    /// and the original absolute boundary tolerance.
    pub fn fill_contains(
        &self,
        fill_rule: u32,
        point: Point,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<bool, E> {
        validate(fill_rule, point, tolerance)?;
        let world = World::new(world)?;
        let tolerance_sq = f64::from(tolerance) * f64::from(tolerance);
        let mut winding = 0i64;
        let mut boundary = false;
        for figure in &self.figures {
            let filled = figure.flags & GeometryQueryFigure::FILLED != 0;
            let close = filled || figure.flags & GeometryQueryFigure::CLOSED != 0;
            // Keep visiting later curves after a boundary hit. The source first
            // validates the whole transformed path before publishing membership.
            flatten::visit_figure(self, figure, world, tolerance_sq, 0.0, close, |edge| {
                if filled && !boundary {
                    let (projection, length, cross, distance) =
                        metrics(edge.start, edge.end, point);
                    let distance_sq = if length == 0.0 {
                        distance
                    } else {
                        cross * cross / length
                    };
                    if projection >= 0.0 && projection <= length && distance_sq <= tolerance_sq {
                        boundary = true;
                    } else if edge.start.y <= point.y && edge.end.y > point.y && cross > 0.0 {
                        winding += 1;
                    } else if edge.start.y > point.y && edge.end.y <= point.y && cross < 0.0 {
                        winding -= 1;
                    }
                }
                Ok(())
            })?;
        }
        Ok(boundary
            || if fill_rule == FILL_RULE_EVEN_ODD {
                winding & 1 != 0
            } else {
                winding != 0
            })
    }
}

fn validate(fill_rule: u32, point: Point, tolerance: f32) -> Result<(), E> {
    if !matches!(fill_rule, FILL_RULE_NON_ZERO | FILL_RULE_EVEN_ODD)
        || !finite(point)
        || !tolerance.is_finite()
        || tolerance <= 0.0
    {
        return Err(E::InvalidArgument);
    }
    Ok(())
}

/// Test the neutral native fill of canonical segments. Discontinuities begin
/// new contours and complete filled contours close implicitly.
pub fn geometry_fill_contains(
    segments: &[PathSegment],
    fill_rule: u32,
    point: Point,
    tolerance: f32,
) -> Result<bool, E> {
    validate(fill_rule, point, tolerance)?;
    NativeGeometryPath::record_fill(segments)?.fill_contains(fill_rule, point, tolerance, None)
}

fn metrics(start: Point, end: Point, point: Point) -> (f64, f64, f64, f64) {
    use wide::f64x2 as V;
    let d = V::new(flatten::delta(end, start));
    let p = V::new(flatten::delta(point, start));
    let [px, py] = p.to_array();
    let [project_x, project_y] = (d * p).to_array();
    let [length_x, length_y] = (d * d).to_array();
    let [cross_x, cross_y] = (d * V::new([py, px])).to_array();
    let [distance_x, distance_y] = (p * p).to_array();
    (
        project_x + project_y,
        length_x + length_y,
        cross_x - cross_y,
        distance_x + distance_y,
    )
}
