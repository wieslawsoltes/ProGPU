use super::*;
use drawing::WHITE;
use std::sync::Weak;

/// Triangle with three vertices in source order.
pub type Direct2dTriangle = [wire::Point; 3];

#[derive(Debug)]
enum MeshState {
    New,
    Open,
    Closed(Arc<[Direct2dTriangle]>),
}

/// Owned mesh whose triangle inventory is published by a tessellation sink.
#[derive(Clone, Debug)]
pub struct Direct2dMesh {
    factory: Direct2dFactory,
    target: Weak<Mutex<Recorder>>,
    state: Arc<Mutex<MeshState>>,
}

/// One source-ordered publication into the mesh. Dropping an open sink leaves
/// that mesh uncommitted.
pub struct Direct2dTessellationSink {
    mesh: Option<Direct2dMesh>,
    triangles: Vec<Direct2dTriangle>,
    failure: Option<Direct2dError>,
}

impl Direct2dMesh {
    /// Open the uninitialized mesh for recording a triangle inventory.
    pub fn open(&self) -> Direct2dResult<Direct2dTessellationSink> {
        let mut state = locked(&self.state)?;
        if !matches!(*state, MeshState::New) {
            return Err(D::WrongState);
        }
        *state = MeshState::Open;
        Ok(Direct2dTessellationSink {
            mesh: Some(self.clone()),
            triangles: Vec::new(),
            failure: None,
        })
    }

    fn triangles(&self, target: &Direct2dRenderTarget) -> Direct2dResult<Arc<[Direct2dTriangle]>> {
        if !self.factory.same(&target.factory)
            || !Weak::ptr_eq(&self.target, &Arc::downgrade(&target.recorder))
        {
            return Err(D::WrongFactory);
        }
        let state = locked(&self.state)?;
        let MeshState::Closed(triangles) = &*state else {
            return Err(D::WrongState);
        };
        Ok(triangles.clone())
    }
}

impl Direct2dTessellationSink {
    /// Append triangles to the unpublished mesh inventory.
    pub fn add_triangles(&mut self, triangles: &[Direct2dTriangle]) -> Direct2dResult<()> {
        if self.mesh.is_none() {
            return Err(D::WrongState);
        }
        if let Some(error) = self.failure {
            return Err(error);
        }
        let status = if self.triangles.len().saturating_add(triangles.len()) > u32::MAX as usize
            || triangles
                .iter()
                .flatten()
                .copied()
                .any(|point| !brush::point_is_finite(point))
        {
            Err(D::InvalidArgument)
        } else {
            self.triangles
                .try_reserve(triangles.len())
                .map_err(|_| D::OutOfMemory)
        };
        if let Err(error) = status {
            self.failure = Some(error);
            return Err(error);
        }
        self.triangles.extend_from_slice(triangles);
        Ok(())
    }

    /// Close the sink and publish the completed triangle inventory.
    pub fn close(&mut self) -> Direct2dResult<()> {
        let mesh = self.mesh.take().ok_or(D::WrongState)?;
        let mut state = locked(&mesh.state)?;
        if !matches!(*state, MeshState::Open) {
            return Err(D::WrongState);
        }
        let triangles = std::mem::take(&mut self.triangles);
        if let Some(error) = self.failure {
            *state = MeshState::Closed(Arc::from([]));
            return Err(error);
        }
        *state = MeshState::Closed(triangles.into());
        Ok(())
    }
}

impl Direct2dRenderTarget {
    /// Create an empty mesh in this target's resource domain.
    pub fn create_mesh(&self) -> Direct2dMesh {
        Direct2dMesh {
            factory: self.factory.clone(),
            target: Arc::downgrade(&self.recorder),
            state: Arc::new(Mutex::new(MeshState::New)),
        }
    }

    /// Fill the published mesh triangles using a material brush.
    pub fn fill_mesh(&self, mesh: &Direct2dMesh, brush: &Direct2dBrush) -> Direct2dResult<()> {
        self.draw(|recorder| {
            let state = recorder.state.description;
            if state.antialias != Direct2dAntialiasMode::Aliased {
                return Err(D::WrongState);
            }
            if !brush.factory().same(&self.factory) {
                return Err(D::WrongFactory);
            }
            let triangles = mesh.triangles(self)?;
            let Some(local) = mesh_bounds(&triangles)? else {
                return Ok(());
            };
            let count = recorder.next_draw_count()?;
            let transform = wire_transform(state.transform);
            let mut segments = Vec::new();
            let mut paths = Vec::new();
            let mut brushes = Vec::new();
            let segment_count = triangles.len().checked_mul(3).ok_or(D::OutOfMemory)?;
            segments
                .try_reserve_exact(segment_count)
                .map_err(|_| D::OutOfMemory)?;
            paths
                .try_reserve_exact(triangles.len())
                .map_err(|_| D::OutOfMemory)?;
            brushes
                .try_reserve_exact(triangles.len())
                .map_err(|_| D::OutOfMemory)?;
            for [a, b, c] in triangles.iter().copied() {
                paths.push(wire::PathFill {
                    segment_offset: segments.len() as u64,
                    segment_count: 3,
                    min_x: a.x.min(b.x).min(c.x),
                    min_y: a.y.min(b.y).min(c.y),
                    max_x: a.x.max(b.x).max(c.x),
                    max_y: a.y.max(b.y).max(c.y),
                    color: WHITE,
                    transform,
                    fill_rule: FILL_RULE_NON_ZERO,
                    sample_grid: 1,
                    ..Default::default()
                });
                for (p0, p1) in [(a, b), (b, c), (c, a)] {
                    segments.push(wire::PathSegment {
                        p0,
                        p1,
                        kind: PATH_SEGMENT_LINE,
                        ..Default::default()
                    });
                }
            }
            let paint = brush
                .realize(&self.factory, state.transform, false)?
                .append(&mut recorder.builder)?;
            brushes.resize(paths.len(), paint);
            recorder
                .builder
                .draw_paths(
                    &paths,
                    &segments,
                    &brushes,
                    local.transformed(state.transform)?,
                    NO_INDEX,
                    &[],
                )
                .map_err(builder_error)?;
            recorder.draw_count = count;
            Ok(())
        })
    }

    /// Fill the published mesh triangles using a sampled bitmap brush.
    pub fn fill_mesh_with_bitmap_brush(
        &self,
        mesh: &Direct2dMesh,
        brush: &Direct2dBitmapBrush,
    ) -> Direct2dResult<()> {
        self.draw_from_source(
            || {
                if self.drawing_state()?.antialias != Direct2dAntialiasMode::Aliased {
                    return Err(D::WrongState);
                }
                let triangles = mesh.triangles(self)?;
                let Some(local) = mesh_bounds(&triangles)? else {
                    return Ok(None);
                };
                Ok(Some((triangles, local, brush.capture(self)?)))
            },
            |recorder, capture| {
                let state = recorder.state.description;
                if state.antialias != Direct2dAntialiasMode::Aliased {
                    return Err(D::WrongState);
                }
                let Some((triangles, local, paint)) = capture else {
                    return Ok(());
                };
                let mut segments = Vec::new();
                let count = triangles.len().checked_mul(3).ok_or(D::OutOfMemory)?;
                segments
                    .try_reserve_exact(count)
                    .map_err(|_| D::OutOfMemory)?;
                for [a, b, c] in triangles.iter().copied() {
                    segments.extend([(a, b), (b, c), (c, a)].map(|(p0, p1)| wire::PathSegment {
                        p0,
                        p1,
                        kind: PATH_SEGMENT_LINE,
                        ..Default::default()
                    }));
                }
                let path = wire::ClipPath {
                    segment_count: segments.len() as u64,
                    min_x: local.left,
                    min_y: local.top,
                    max_x: local.right,
                    max_y: local.bottom,
                    transform: wire_transform(state.transform),
                    fill_rule: FILL_RULE_NON_ZERO,
                    sample_grid: 1,
                    operation: CLIP_INTERSECT,
                    ..Default::default()
                };
                let mask = recorder
                    .builder
                    .add_vector_clip_mask(&[path], &segments, &[], 1.0, false)
                    .map_err(builder_error)?;
                recorder.append_bitmap_brush_draw(&paint, local, mask)
            },
        )
    }
}

fn mesh_bounds(triangles: &[Direct2dTriangle]) -> Direct2dResult<Option<Direct2dRect>> {
    let Some(first) = triangles.first() else {
        return Ok(None);
    };
    let mut bounds = Direct2dRect::new(first[0].x, first[0].y, first[0].x, first[0].y);
    for &point in triangles.iter().flatten() {
        bounds.left = bounds.left.min(point.x);
        bounds.top = bounds.top.min(point.y);
        bounds.right = bounds.right.max(point.x);
        bounds.bottom = bounds.bottom.max(point.y);
    }
    Ok((!layers::empty(bounds.bounds()?)).then_some(bounds))
}
