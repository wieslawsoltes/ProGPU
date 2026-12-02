//! Frozen MIL PathGeometry packets and the original retained stroke preparation.
use super::{MilCommand, MilCommandView, MilStatus, Result};
use crate::native_scene::{
    NativeSceneBuilder,
    execution::budget::NativeResidencyBudget,
    wire::{self, Affine2d, ImageRect, PathSegment, Point, constants::*},
};
use std::sync::Arc;

mod arc;
mod bounds;
mod decode;
mod stroke;

pub(super) use stroke::{
    MilPathPen, MilPathStrokeDraw, point_stroke_draw, transformed_line_stroke_bounds,
};

const MAX_PATH_RECORDS: usize = 1 << 20;
const IDENTITY: [f64; 6] = [1.0, 0.0, 0.0, 1.0, 0.0, 0.0];
const WHITE: wire::Color = wire::Color {
    r: 1.0,
    g: 1.0,
    b: 1.0,
    a: 1.0,
};
const MALFORMED: MilStatus = MilStatus::MalformedBatch;
const CAPACITY: MilStatus = MilStatus::CapacityExceeded;

pub(super) struct MilPathPacket<'a> {
    pub handle: u32,
    pub transform_handle: u32,
    fill_rule: u32,
    figures: &'a [u8],
}

impl<'a> MilPathPacket<'a> {
    pub fn read(view: MilCommandView<'a>) -> Result<Self> {
        if view.kind != MilCommand::PathGeometry || view.packet.len() < 20 {
            return Err(MALFORMED);
        }
        let count = view.word(16)? as usize;
        let figures = &view.packet[20..];
        if figures.len() != count {
            return Err(MALFORMED);
        }
        Ok(Self {
            handle: view.word(4)?,
            transform_handle: view.word(8)?,
            fill_rule: view.word(12)?,
            figures,
        })
    }

    pub fn decode(self) -> Result<Arc<MilPathGeometry>> {
        decode::decode(self, None)
    }

    pub fn decode_with_budget(
        self,
        budget: &Arc<NativeResidencyBudget>,
    ) -> Result<Arc<MilPathGeometry>> {
        decode::decode(self, Some(stroke::Cache::new(budget.clone())))
    }
}

/// One decoded immutable resource. Insertion into a channel still owns typed
/// dependency validation and the resource's publication generation.
#[derive(Debug)]
pub(super) struct MilPathGeometry {
    transform_handle: u32,
    native_fill_rule: u32,
    bounds: [f64; 4],
    segments: Vec<PathSegment>,
    per_point_segments: Vec<PathSegment>,
    per_point_supported: bool,
    contours: Vec<StrokeContour>,
    cache: Option<stroke::Cache>,
}

#[derive(Debug)]
pub(super) struct MilPathStrokeContour {
    points: Vec<Point>,
    segments: Vec<PathSegment>,
    smooth_joins: Vec<u8>,
    closed: bool,
    start_uses_dash_cap: bool,
    end_uses_dash_cap: bool,
}

type StrokeContour = MilPathStrokeContour;

impl MilPathGeometry {
    pub fn transform_handle(&self) -> u32 {
        self.transform_handle
    }

    /// Original path-header edges when selected, otherwise decoded point bounds.
    pub fn bounds(&self) -> [f64; 4] {
        self.bounds
    }

    pub fn fill_rule(&self) -> u32 {
        self.native_fill_rule
    }

    pub fn has_fill(&self) -> bool {
        !self.segments.is_empty()
    }

    pub fn supports_per_point_guidelines(&self) -> bool {
        self.per_point_supported
    }

    pub fn fill_segments(&self, per_point_guidelines: bool) -> Result<&[PathSegment]> {
        if self.segments.is_empty() {
            return Ok(&self.segments);
        }
        if per_point_guidelines {
            if !self.per_point_supported {
                return Err(MilStatus::UnsupportedCommand);
            }
            if !self.per_point_segments.is_empty() {
                return Ok(&self.per_point_segments);
            }
        }
        Ok(&self.segments)
    }

    pub fn fill(
        &self,
        per_point_guidelines: bool,
        local: [f64; 6],
        effective: [f64; 6],
        aliased: bool,
    ) -> Result<Option<MilPathFill<'_>>> {
        let segments = self.fill_segments(per_point_guidelines)?;
        if bounds::zero_area(effective) {
            return Ok(None);
        }
        let Some(local_bounds) = bounds::segments(segments, true) else {
            return Ok(None);
        };
        let bounds = bounds::transform(local_bounds, effective).ok_or(MilStatus::InvalidGraph)?;
        let transform = native_transform(local).ok_or(MilStatus::InvalidGraph)?;
        Ok(Some(MilPathFill {
            segments,
            local_bounds,
            bounds,
            path: wire::PathFill {
                segment_count: segments.len() as u64,
                min_x: local_bounds.x,
                min_y: local_bounds.y,
                max_x: local_bounds.x + local_bounds.width,
                max_y: local_bounds.y + local_bounds.height,
                transform,
                color: WHITE,
                fill_rule: self.native_fill_rule,
                sample_grid: if aliased { 1 } else { 8 },
                ..Default::default()
            },
        }))
    }
}

pub(super) fn transform_fill_arc(segment: PathSegment, matrix: [f64; 6]) -> Option<PathSegment> {
    arc::transformed(segment, matrix)
}

pub(super) fn fill_segment_bounds(segments: &[PathSegment]) -> Option<ImageRect> {
    bounds::segments(segments, true)
}

pub(super) struct MilPathFill<'a> {
    pub segments: &'a [PathSegment],
    pub path: wire::PathFill,
    pub local_bounds: ImageRect,
    pub bounds: ImageRect,
}

impl MilPathFill<'_> {
    pub fn append(&self, builder: &mut NativeSceneBuilder, brush_index: u32) -> Result<()> {
        builder
            .draw_paths(
                &[self.path],
                self.segments,
                &[brush_index],
                self.bounds,
                SCENE_NO_INDEX,
                &[],
            )
            .map_err(builder_error)
    }
}

fn finite_f32(value: f64) -> bool {
    value.is_finite() && value.abs() <= f64::from(f32::MAX)
}

fn native_transform(values: [f64; 6]) -> Option<Affine2d> {
    if !values.into_iter().all(finite_f32) {
        return None;
    }
    let [m11, m12, m21, m22, m31, m32] = values.map(|value| value as f32);
    Some(Affine2d {
        m11,
        m12,
        m21,
        m22,
        m31,
        m32,
    })
}

fn append<T>(destination: &mut Vec<T>, value: T) -> Result<()> {
    destination.try_reserve(1).map_err(|_| CAPACITY)?;
    destination.push(value);
    Ok(())
}

fn extend<T: Copy>(destination: &mut Vec<T>, source: &[T]) -> Result<()> {
    destination
        .try_reserve(source.len())
        .map_err(|_| CAPACITY)?;
    destination.extend_from_slice(source);
    Ok(())
}

fn reserve<T>(count: usize) -> Result<Vec<T>> {
    let mut result = Vec::new();
    result.try_reserve_exact(count).map_err(|_| CAPACITY)?;
    Ok(result)
}

fn segment_end(segment: PathSegment) -> Point {
    match segment.kind {
        PATH_SEGMENT_QUADRATIC => segment.p2,
        PATH_SEGMENT_CUBIC => segment.p3,
        _ => segment.p1,
    }
}

fn line(p0: Point, p1: Point) -> PathSegment {
    PathSegment {
        p0,
        p1,
        kind: PATH_SEGMENT_LINE,
        ..Default::default()
    }
}

fn builder_error(error: crate::native_scene::NativeSceneBuildError) -> MilStatus {
    use crate::native_scene::NativeSceneBuildError as B;
    match error {
        B::OutOfMemory | B::CapacityExceeded => CAPACITY,
        _ => MilStatus::InvalidGraph,
    }
}
