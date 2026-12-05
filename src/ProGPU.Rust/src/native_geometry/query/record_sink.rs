//! Neutral recorder access to the actual query path's stored figures and edges.
use super::*;
use crate::native_geometry::NativePathEdge;

impl NativeGeometryPath {
    pub(in crate::native_geometry) fn recorded_segment_count(&self) -> usize {
        self.edges.len()
    }

    pub(in crate::native_geometry) fn public_segment_count(&self) -> Result<u32, E> {
        let closures = self
            .figures
            .iter()
            .filter(|f| f.flags & GeometryQueryFigure::CLOSED != 0)
            .count();
        self.edges
            .len()
            .checked_add(closures)
            .and_then(|n| u32::try_from(n).ok())
            .ok_or(E::OutOfMemory)
    }

    pub(in crate::native_geometry) fn begin_recorded(
        &mut self,
        start: Point,
        filled: bool,
    ) -> Result<(), E> {
        if !finite(start) {
            return Err(E::InvalidArgument);
        }
        if self.figures.len() == u32::MAX as usize {
            return Err(E::OutOfMemory);
        }
        let first = self.edges.len();
        append(
            &mut self.figures,
            Figure {
                start,
                edges: first..first,
                flags: if filled {
                    GeometryQueryFigure::FILLED
                } else {
                    0
                },
            },
        )
    }

    pub(in crate::native_geometry) fn append_recorded(
        &mut self,
        edge: NativePathEdge,
        flags: u8,
    ) -> Result<(), E> {
        let (end, curve) = match edge {
            NativePathEdge::Line(end) => (end, EdgeKind::Line),
            NativePathEdge::Quadratic { control, end } if finite(control) => {
                (end, EdgeKind::Quadratic(control))
            }
            NativePathEdge::Cubic { controls, end } if controls.into_iter().all(finite) => {
                (end, EdgeKind::Cubic(controls))
            }
            NativePathEdge::Arc(arc) => (arc.end, EdgeKind::Arc(EndpointArc::from_endpoint(arc)?)),
            _ => return Err(E::InvalidArgument),
        };
        if !finite(end) {
            return Err(E::InvalidArgument);
        }
        append(&mut self.edges, Edge { end, curve, flags })?;
        self.figures
            .last_mut()
            .expect("only an open figure accepts a segment")
            .edges
            .end = self.edges.len();
        Ok(())
    }

    pub(in crate::native_geometry) fn append_recorded_wire(
        &mut self,
        segment: PathSegment,
        flags: u8,
    ) -> Result<Point, E> {
        let end = self.record_segment(segment, flags, true)?;
        self.figures
            .last_mut()
            .expect("native import opened its figure")
            .edges
            .end = self.edges.len();
        Ok(end)
    }

    pub(in crate::native_geometry) fn close_recorded(&mut self, closed: bool) {
        if closed {
            self.figures
                .last_mut()
                .expect("only an open figure can end")
                .flags |= GeometryQueryFigure::CLOSED;
        }
    }
}
