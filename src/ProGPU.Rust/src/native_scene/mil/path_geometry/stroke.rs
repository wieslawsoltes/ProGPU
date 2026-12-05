//! Retained MIL stroke preparation, drawing and ownership of transformed spines.
use super::*;
use crate::native_geometry::{
    NativeGeometryCaptureError, NativeGeometryError, NativeGeometryRect, NativeRecordedPath,
    NativeSemanticStrokeStyle, NativeStrokeCompiler, NativeStrokeProperties, NativeStrokeStyle,
    compact_constants, has_stroke_tangent, mixed_constants,
};
use crate::native_scene::{execution::budget::NativeResidencyReservation, semantic::values};
use std::mem::size_of;
use std::sync::Mutex;

mod material;
pub(in crate::native_scene::mil) use material::transformed_line_stroke_bounds;

const IDENTITY_WIRE: Affine2d = Affine2d {
    m11: 1.0,
    m12: 0.0,
    m21: 0.0,
    m22: 1.0,
    m31: 0.0,
    m32: 0.0,
};
const UNSUPPORTED: MilStatus = MilStatus::UnsupportedCommand;
const INVALID: MilStatus = MilStatus::InvalidGraph;
const MAX_ENTRY_BYTES: usize = 64 * 1024;

/// Original WPF MIL pen values used with already captured geometry and dashes.
#[derive(Clone, Copy, Debug)]
pub(in crate::native_scene::mil) struct MilPathPen<'a> {
    pub thickness: f64,
    pub miter_limit: f64,
    pub dash_offset: f64,
    pub start_cap: u32,
    pub end_cap: u32,
    pub dash_cap: u32,
    pub line_join: u32,
    pub dash_intervals: &'a [f64],
}

impl MilPathPen<'_> {
    fn validate(self) -> Result<()> {
        if !finite_f32(self.thickness)
            || self.thickness < 0.0
            || !finite_f32(self.miter_limit)
            || self.miter_limit < 0.0
            || !finite_f32(self.dash_offset)
            || self.start_cap > STROKE_CAP_TRIANGLE
            || self.end_cap > STROKE_CAP_TRIANGLE
            || self.dash_cap > STROKE_CAP_TRIANGLE
            || self.line_join > STROKE_JOIN_ROUND
            || !self
                .dash_intervals
                .iter()
                .all(|&value| value.is_finite() && value >= 0.0)
        {
            return Err(UNSUPPORTED);
        }
        Ok(())
    }

    fn caps(self, contour: &StrokeContour, stationary: bool) -> [u32; 2] {
        if stationary && contour.closed {
            return [STROKE_CAP_ROUND; 2];
        }
        [
            if contour.start_uses_dash_cap {
                self.dash_cap
            } else {
                self.start_cap
            },
            if contour.end_uses_dash_cap {
                self.dash_cap
            } else {
                self.end_cap
            },
        ]
    }

    fn primitive_style(
        self,
        contour: &StrokeContour,
        transform: Affine2d,
        aliased: bool,
    ) -> NativeSemanticStrokeStyle {
        let [start_cap, end_cap] = self.caps(contour, false);
        NativeSemanticStrokeStyle {
            transform,
            thickness: self.thickness as f32,
            miter_limit: self.miter_limit.max(1.0) as f32,
            dash_offset: self.dash_offset,
            start_cap,
            end_cap,
            dash_cap: self.dash_cap,
            line_join: self.line_join,
            primitive_flags: if aliased {
                PRIMITIVE_FLAG_EDGE_ALIASED
            } else {
                0
            },
            clip_miter_at_limit: false,
            wpf_join_semantics: true,
        }
    }

    fn neutral_style(self, contour: &StrokeContour, dashes: &[f32]) -> Result<NativeStrokeStyle> {
        let [start_cap, end_cap] = self.caps(contour, false);
        NativeStrokeStyle::new(
            NativeStrokeProperties {
                start_cap,
                end_cap,
                dash_cap: self.dash_cap,
                line_join: self.line_join,
                miter_limit: self.miter_limit.max(1.0) as f32,
                dash_style: if dashes.is_empty() { 0 } else { 5 },
                dash_offset: self.dash_offset as f32,
                transform_type: 0,
            },
            dashes,
        )
        .map_err(geometry_error)
    }

    fn neutral_dashes(self) -> Result<Vec<f32>> {
        let mut dashes = reserve(self.dash_intervals.len())?;
        dashes.extend(self.dash_intervals.iter().map(|&value| value as f32));
        Ok(dashes)
    }

    fn degenerate_visible(self, caps: [u32; 2]) -> Result<bool> {
        if caps == [STROKE_CAP_FLAT; 2] {
            return Ok(false);
        }
        let intervals = self.dash_intervals;
        let Some(&first) = intervals.first() else {
            return Ok(true);
        };
        let count = if intervals.len().is_multiple_of(2) {
            intervals.len()
        } else {
            intervals.len().checked_mul(2).ok_or(UNSUPPORTED)?
        };
        let mut length = 0.0;
        for value in intervals.iter().copied().cycle().take(count) {
            if length > f64::MAX - value {
                return Err(UNSUPPORTED);
            }
            length += value;
        }
        if !length.is_finite() || length <= 0.0 {
            return Err(UNSUPPORTED);
        }
        let mut offset = self.dash_offset % length;
        if offset < 0.0 {
            offset += length;
        }
        let (mut index, mut end) = (0, first);
        while index + 1 < count && end < offset {
            index += 1;
            end += intervals[index % intervals.len()];
        }
        Ok(index.is_multiple_of(2))
    }
}

impl MilPathStrokeContour {
    /// Import an existing typed stroke spine, including an explicit closing edge.
    /// Each flag describes the outgoing join at that segment's end.
    pub(in crate::native_scene::mil) fn new(
        segments: Vec<PathSegment>,
        smooth_joins: Vec<u8>,
        closed: bool,
        start_uses_dash_cap: bool,
        end_uses_dash_cap: bool,
    ) -> Result<Self> {
        if segments.len() > MAX_PATH_RECORDS {
            return Err(CAPACITY);
        }
        let Some(first) = segments.first() else {
            return Err(INVALID);
        };
        if segments.len() != smooth_joins.len()
            || smooth_joins.iter().any(|&value| value > 1)
            || segments
                .windows(2)
                .any(|pair| segment_end(pair[0]) != pair[1].p0)
            || closed && segment_end(segments[segments.len() - 1]) != first.p0
            || segments
                .iter()
                .any(|segment| segment.kind > PATH_SEGMENT_ARC || !values::segment(segment, true))
        {
            return Err(INVALID);
        }
        let points = contour_points(&segments, closed)?;
        Ok(Self {
            points,
            segments,
            smooth_joins,
            closed,
            start_uses_dash_cap,
            end_uses_dash_cap,
        })
    }

    /// Record the source's native polyline or widened guideline transcript in
    /// its existing post-pen frame, preserving any repeated original points.
    #[expect(
        clippy::too_many_arguments,
        reason = "paint preserves separate command bounds, local placement, and optional source guideline frame"
    )]
    pub(in crate::native_scene::mil) fn append_in_frame(
        &self,
        builder: &mut NativeSceneBuilder,
        brush: u32,
        pen: MilPathPen<'_>,
        local: Affine2d,
        bounds: ImageRect,
        aliased: bool,
        guideline_frame: Option<([f64; 6], [f64; 2])>,
    ) -> Result<()> {
        pen.validate()?;
        if let Some((world, dpi)) = guideline_frame {
            let tolerance = tolerance(world, dpi[0].max(dpi[1]))?;
            let dashes = pen.neutral_dashes()?;
            if let Some(body) = guideline_outline(self, pen, aliased, tolerance, &dashes, local)? {
                MilPathStrokeDraw { bounds, body }.append(builder, brush)?;
            }
        } else {
            let stroke = polyline_record(self, pen, aliased, local);
            builder
                .draw_strokes(
                    &[stroke],
                    &self.points,
                    pen.dash_intervals,
                    &[brush],
                    bounds,
                    SCENE_NO_INDEX,
                )
                .map_err(builder_error)?;
        }
        Ok(())
    }
}

impl MilPathGeometry {
    /// Apply the same preparation to immediate and fixed typed MIL contours.
    pub(in crate::native_scene::mil) fn from_stroke_contours(
        contours: Vec<MilPathStrokeContour>,
    ) -> Result<Self> {
        let mut edges = bounds::Edges::new();
        for contour in &contours {
            let rect = bounds::segments(&contour.segments, false).ok_or(INVALID)?;
            edges.include_edges(rect_edges(rect));
        }
        Ok(Self {
            transform_handle: 0,
            native_fill_rule: FILL_RULE_NON_ZERO,
            bounds: edges.values().unwrap_or([0.0; 4]),
            segments: Vec::new(),
            per_point_segments: Vec::new(),
            per_point_supported: true,
            contours,
            cache: None,
        })
    }

    pub(in crate::native_scene::mil) fn stroke_draws(
        &self,
        intrinsic: [f64; 6],
        world: [f64; 6],
        pen: MilPathPen<'_>,
        aliased: bool,
    ) -> Result<Vec<MilPathStrokeDraw>> {
        self.lower_strokes(intrinsic, world, IDENTITY_WIRE, pen, aliased, None)
    }

    /// The original per-point path widens before the retained guideline
    /// executor snaps actual outline controls in the current target frame.
    pub(in crate::native_scene::mil) fn stroke_draws_with_guidelines(
        &self,
        intrinsic: [f64; 6],
        world: [f64; 6],
        pen: MilPathPen<'_>,
        aliased: bool,
        dpi: [f64; 2],
    ) -> Result<Vec<MilPathStrokeDraw>> {
        self.lower_strokes(
            intrinsic,
            world,
            IDENTITY_WIRE,
            pen,
            aliased,
            Some(dpi[0].max(dpi[1])),
        )
    }

    /// Path strokes whose positive source shape already owns a post-pen
    /// placement. The current world contributes only to command culling.
    pub(in crate::native_scene::mil) fn stroke_draws_placed(
        &self,
        local: [f64; 6],
        world: [f64; 6],
        pen: MilPathPen<'_>,
        aliased: bool,
    ) -> Result<Vec<MilPathStrokeDraw>> {
        let transform = native_transform(local).ok_or(INVALID)?;
        self.lower_strokes(IDENTITY, world, transform, pen, aliased, None)
    }

    fn lower_strokes(
        &self,
        intrinsic: [f64; 6],
        world: [f64; 6],
        local: Affine2d,
        pen: MilPathPen<'_>,
        aliased: bool,
        guideline_dpi: Option<f64>,
    ) -> Result<Vec<MilPathStrokeDraw>> {
        if self.contours.is_empty() || pen.thickness == 0.0 {
            return Ok(Vec::new());
        }
        pen.validate()?;
        let expansion = pen.thickness * 0.5 * pen.miter_limit.max(1.0);
        if !finite_f32(expansion) || native_transform(world).is_none() {
            return Err(INVALID);
        }
        let prepared = self.prepare_spine(intrinsic)?;
        let contours = prepared.contours();
        let mut compiler = NativeStrokeCompiler::default();
        let mut draws = reserve(contours.len())?;
        let guidelines = guideline_dpi
            .map(|dpi| -> Result<_> { Ok((tolerance(world, dpi)?, pen.neutral_dashes()?)) })
            .transpose()?;
        for contour in contours {
            let Some(&anchor) = contour.points.first() else {
                continue;
            };
            if !has_length(contour) {
                let caps = pen.caps(contour, true);
                if let Some(draw) = point_stroke_draw(anchor, local, world, pen, caps, aliased)? {
                    draws.push(draw);
                }
                continue;
            }
            let spine = bounds::segments(&contour.segments, false).ok_or(INVALID)?;
            let [left, top, right, bottom] = rect_edges(spine);
            let command_bounds = bounds::transform64(
                [
                    left - expansion,
                    top - expansion,
                    right - left + expansion * 2.0,
                    bottom - top + expansion * 2.0,
                ],
                world,
            )
            .ok_or(INVALID)?;
            let body = if let Some((tolerance, dashes)) = &guidelines {
                let Some(body) =
                    guideline_outline(contour, pen, aliased, *tolerance, dashes, local)?
                else {
                    continue;
                };
                body
            } else if contour
                .segments
                .iter()
                .any(|segment| segment.kind != PATH_SEGMENT_LINE)
                || contour.smooth_joins.iter().any(|&flag| flag != 0)
                || mixed_constants(&contour.segments)
            {
                let mut primitives = Vec::new();
                compiler
                    .append(
                        &contour.segments,
                        &contour.smooth_joins,
                        contour.closed,
                        pen.dash_intervals,
                        pen.primitive_style(contour, local, aliased),
                        &mut primitives,
                    )
                    .map_err(geometry_error)?;
                if primitives.is_empty() {
                    continue;
                }
                DrawBody::Primitives(primitives)
            } else {
                polyline(contour, pen, aliased, local)?
            };
            draws.push(MilPathStrokeDraw {
                bounds: command_bounds,
                body,
            });
        }
        Ok(draws)
    }

    /// Measure an existing filled outer contour after applying its actual
    /// affine mapping, including the original affine arc preparation.
    pub(in crate::native_scene::mil) fn transformed_spine_bounds(
        &self,
        intrinsic: [f64; 6],
    ) -> Result<Option<ImageRect>> {
        let mut extent = bounds::Edges::new();
        let prepared = self.prepare_spine(intrinsic)?;
        for contour in prepared.contours() {
            let rect = bounds::segments(&contour.segments, false).ok_or(INVALID)?;
            extent.include_edges(rect_edges(rect));
        }
        if extent.values().is_none() {
            return Ok(None);
        }
        extent.rect(false).map(Some).ok_or(INVALID)
    }

    /// Ordered geometry shared by a sampled-pen mask and its retained hit
    /// owners. The caller supplies the complete uniformly snapped world frame.
    pub(in crate::native_scene::mil) fn stroke_mask_primitives(
        &self,
        intrinsic: [f64; 6],
        world: [f64; 6],
        pen: MilPathPen<'_>,
        aliased: bool,
    ) -> Result<Vec<wire::GeometryPrimitive>> {
        if self.contours.is_empty() || pen.thickness == 0.0 || bounds::zero_area(world) {
            return Ok(Vec::new());
        }
        pen.validate()?;
        let transform = native_transform(world).ok_or(INVALID)?;
        let prepared = self.prepare_spine(intrinsic)?;
        let mut compiler = NativeStrokeCompiler::default();
        let mut primitives = Vec::new();
        for contour in prepared.contours() {
            let Some(&anchor) = contour.points.first() else {
                continue;
            };
            if has_stroke_tangent(&contour.segments) {
                compiler
                    .append(
                        &contour.segments,
                        &contour.smooth_joins,
                        contour.closed,
                        pen.dash_intervals,
                        pen.primitive_style(contour, transform, aliased),
                        &mut primitives,
                    )
                    .map_err(geometry_error)?;
            } else {
                let caps = pen.caps(contour, true);
                if pen.degenerate_visible(caps)? {
                    degenerate_bounds(anchor, caps, pen, world)?;
                    append_degenerate_primitives(
                        &mut primitives,
                        anchor,
                        caps,
                        pen,
                        transform,
                        aliased,
                    )?;
                }
            }
        }
        Ok(primitives)
    }

    fn prepare_spine(&self, intrinsic: [f64; 6]) -> Result<Spine<'_>> {
        if intrinsic == IDENTITY
            && !self
                .contours
                .iter()
                .any(|contour| mixed_constants(&contour.segments))
        {
            return Ok(Spine::Borrowed(&self.contours));
        }
        let key = intrinsic.map(f64::to_bits);
        if let Some(cache) = &self.cache
            && let Some(hit) = cache.get(key)
        {
            return Ok(Spine::Cached(hit));
        }
        let mut transformed = reserve(self.contours.len())?;
        for original in &self.contours {
            transformed.push(transform_contour(original, intrinsic)?);
        }
        Ok(match &self.cache {
            Some(cache) => cache.publish(key, transformed),
            None => Spine::Owned(transformed),
        })
    }
}

pub(in crate::native_scene::mil) struct MilPathStrokeDraw {
    pub bounds: ImageRect,
    body: DrawBody,
}

enum DrawBody {
    Polyline {
        stroke: wire::Stroke,
        points: Vec<Point>,
        dashes: Vec<f64>,
    },
    Primitives(Vec<wire::GeometryPrimitive>),
    Outline {
        path: wire::PathFill,
        segments: Vec<PathSegment>,
    },
}

impl MilPathStrokeDraw {
    pub fn append(&self, builder: &mut NativeSceneBuilder, brush_index: u32) -> Result<()> {
        match &self.body {
            DrawBody::Polyline {
                stroke,
                points,
                dashes,
            } => builder.draw_strokes(
                &[*stroke],
                points,
                dashes,
                &[brush_index],
                self.bounds,
                SCENE_NO_INDEX,
            ),
            DrawBody::Primitives(primitives) => {
                let mut brushes = reserve(primitives.len())?;
                brushes.resize(primitives.len(), brush_index);
                builder.draw_geometry(primitives, &brushes, self.bounds, SCENE_NO_INDEX)
            }
            DrawBody::Outline { path, segments } => builder.draw_paths(
                &[*path],
                segments,
                &[brush_index],
                self.bounds,
                SCENE_NO_INDEX,
                &[],
            ),
        }
        .map_err(builder_error)
    }
}

fn polyline(
    contour: &StrokeContour,
    pen: MilPathPen<'_>,
    aliased: bool,
    local: Affine2d,
) -> Result<DrawBody> {
    let stroke = polyline_record(contour, pen, aliased, local);
    let mut points = reserve(contour.points.len())?;
    points.extend_from_slice(&contour.points);
    let mut dashes = reserve(pen.dash_intervals.len())?;
    dashes.extend_from_slice(pen.dash_intervals);
    Ok(DrawBody::Polyline {
        stroke,
        points,
        dashes,
    })
}

fn polyline_record(
    contour: &StrokeContour,
    pen: MilPathPen<'_>,
    aliased: bool,
    transform: Affine2d,
) -> wire::Stroke {
    let [start_cap, end_cap] = pen.caps(contour, false);
    let mut flags = POLYLINE_FLAG_WPF_JOIN_SEMANTICS;
    if aliased {
        flags |= POLYLINE_FLAG_EDGE_ALIASED;
    }
    if contour.closed {
        flags |= POLYLINE_FLAG_CLOSED;
    }
    wire::Stroke {
        struct_size: wire::Stroke::WIRE_SIZE as u32,
        kind: SCENE_STROKE_POLYLINE,
        flags,
        point_count: contour.points.len() as u64,
        dash_interval_count: pen.dash_intervals.len() as u64,
        color: WHITE,
        transform,
        stroke_thickness: pen.thickness as f32,
        miter_limit: pen.miter_limit.max(1.0) as f32,
        dash_offset: pen.dash_offset,
        start_cap,
        end_cap,
        dash_cap: pen.dash_cap,
        line_join: pen.line_join,
        ..Default::default()
    }
}

fn guideline_outline(
    contour: &StrokeContour,
    pen: MilPathPen<'_>,
    aliased: bool,
    tolerance: f32,
    dashes: &[f32],
    world: Affine2d,
) -> Result<Option<DrawBody>> {
    let original = recorded(contour)?;
    let style = pen.neutral_style(contour, dashes)?;
    let outline = original
        .capture_widened_fill(pen.thickness as f32, Some(&style), tolerance, Some(world))
        .map_err(|error| match error {
            NativeGeometryCaptureError::Capacity => CAPACITY,
            NativeGeometryCaptureError::Geometry(error) => geometry_error(error),
        })?;
    if outline.segments().is_empty() {
        return Ok(None);
    }
    let local = bounds::segments(outline.segments(), true).ok_or(UNSUPPORTED)?;
    let path = wire::PathFill {
        segment_count: outline.segments().len() as u64,
        min_x: local.x,
        min_y: local.y,
        max_x: local.x + local.width,
        max_y: local.y + local.height,
        transform: IDENTITY_WIRE,
        color: WHITE,
        fill_rule: outline.fill_rule(),
        sample_grid: if aliased { 1 } else { 8 },
        ..Default::default()
    };
    Ok(Some(DrawBody::Outline {
        path,
        segments: outline.into_segments(),
    }))
}

pub(in crate::native_scene::mil) fn point_stroke_draw(
    anchor: Point,
    local: Affine2d,
    world: [f64; 6],
    pen: MilPathPen<'_>,
    caps: [u32; 2],
    aliased: bool,
) -> Result<Option<MilPathStrokeDraw>> {
    if !pen.degenerate_visible(caps)? {
        return Ok(None);
    }
    let bounds = degenerate_bounds(anchor, caps, pen, world)?;
    let mut primitives = reserve(2)?;
    append_degenerate_primitives(&mut primitives, anchor, caps, pen, local, aliased)?;
    Ok(Some(MilPathStrokeDraw {
        bounds,
        body: DrawBody::Primitives(primitives),
    }))
}

fn degenerate_bounds(
    anchor: Point,
    caps: [u32; 2],
    pen: MilPathPen<'_>,
    world: [f64; 6],
) -> Result<ImageRect> {
    let [x, y] = bounds::xy(anchor);
    let half = pen.thickness * 0.5;
    let left = x - if caps[0] == STROKE_CAP_FLAT {
        0.0
    } else {
        half
    };
    let right = x + if caps[1] == STROKE_CAP_FLAT {
        0.0
    } else {
        half
    };
    let local = [left, y - half, right - left, pen.thickness];
    if !local.into_iter().all(finite_f32) || local[2] <= 0.0 || local[3] <= 0.0 {
        return Err(INVALID);
    }
    bounds::transform64(local, world).ok_or(INVALID)
}

fn append_degenerate_primitives(
    primitives: &mut Vec<wire::GeometryPrimitive>,
    anchor: Point,
    caps: [u32; 2],
    pen: MilPathPen<'_>,
    transform: Affine2d,
    aliased: bool,
) -> Result<()> {
    for (index, cap) in caps.into_iter().enumerate() {
        if cap == STROKE_CAP_FLAT {
            continue;
        }
        let edge_flag = if aliased {
            PRIMITIVE_FLAG_EDGE_ALIASED
        } else {
            0
        };
        append(
            primitives,
            wire::GeometryPrimitive {
                kind: GEOMETRY_PATH_CAP,
                flags: edge_flag | (cap << PRIMITIVE_START_CAP_SHIFT),
                p0: anchor,
                p1: Point { x: 1.0, y: 0.0 },
                p2: Point {
                    x: if index == 0 { 1.0 } else { 0.0 },
                    y: 0.0,
                },
                stroke_thickness: pen.thickness as f32,
                color: WHITE,
                transform,
                ..Default::default()
            },
        )?;
    }
    Ok(())
}

fn has_length(contour: &StrokeContour) -> bool {
    if contour.points.windows(2).any(|p| p[0] != p[1]) {
        return true;
    }
    contour.segments.iter().any(|segment| match segment.kind {
        PATH_SEGMENT_QUADRATIC => segment.p1 != segment.p0 || segment.p2 != segment.p0,
        PATH_SEGMENT_CUBIC => {
            segment.p1 != segment.p0 || segment.p2 != segment.p0 || segment.p3 != segment.p0
        }
        PATH_SEGMENT_ARC => {
            segment.p3.x > 0.0 && segment.p3.y > 0.0 && f32::from_bits(segment.pad1) != 0.0
        }
        _ => false,
    })
}

fn transform_contour(original: &StrokeContour, transform: [f64; 6]) -> Result<StrokeContour> {
    let mut segments = reserve(original.segments.len())?;
    let mut smooth_joins = reserve(original.segments.len())?;
    let collapsed = bounds::zero_area(transform);
    let mut map_segment = |mut segment: PathSegment, smooth: u8| -> Result<()> {
        if segments.len() >= MAX_PATH_RECORDS {
            return Err(CAPACITY);
        }
        if segment.kind == PATH_SEGMENT_ARC {
            segment = arc::transformed(segment, transform).ok_or(UNSUPPORTED)?;
        } else {
            let point = |p| bounds::map_point(p, transform).ok_or(INVALID);
            segment.p0 = point(segment.p0)?;
            segment.p1 = point(segment.p1)?;
            match segment.kind {
                PATH_SEGMENT_LINE => (),
                PATH_SEGMENT_QUADRATIC => segment.p2 = point(segment.p2)?,
                PATH_SEGMENT_CUBIC => {
                    segment.p2 = point(segment.p2)?;
                    segment.p3 = point(segment.p3)?;
                }
                _ => return Err(UNSUPPORTED),
            }
        }
        append(&mut segments, segment)?;
        append(&mut smooth_joins, smooth)
    };
    for (&segment, &smooth) in original.segments.iter().zip(&original.smooth_joins) {
        if collapsed && segment.kind == PATH_SEGMENT_ARC {
            arc::collapsed_cubics(segment, |cubic, last| {
                map_segment(cubic, if last { smooth } else { 1 })
            })?;
        } else {
            map_segment(segment, smooth)?;
        }
    }
    if mixed_constants(&segments) {
        let count = compact_constants(&mut segments, &mut smooth_joins, original.closed)
            .map_err(|_| INVALID)?;
        segments.truncate(count);
        smooth_joins.truncate(count);
    }
    let points = if segments.is_empty() {
        let mut points = reserve(original.points.len())?;
        for &point in &original.points {
            points.push(bounds::map_point(point, transform).ok_or(INVALID)?);
        }
        points
    } else {
        bounds::segments(&segments, false).ok_or(INVALID)?;
        contour_points(&segments, original.closed)?
    };
    Ok(StrokeContour {
        points,
        segments,
        smooth_joins,
        closed: original.closed,
        start_uses_dash_cap: original.start_uses_dash_cap,
        end_uses_dash_cap: original.end_uses_dash_cap,
    })
}

fn contour_points(segments: &[PathSegment], closed: bool) -> Result<Vec<Point>> {
    let mut points = reserve(segments.len() + usize::from(!closed))?;
    points.push(segments[0].p0);
    let count = segments.len() - usize::from(closed);
    points.extend(segments[..count].iter().copied().map(segment_end));
    Ok(points)
}

fn rect_edges(rect: ImageRect) -> [f64; 4] {
    let [x, y, width, height] = [rect.x, rect.y, rect.width, rect.height].map(f64::from);
    [x, y, x + width, y + height]
}

fn geometry_rect_edges(rect: NativeGeometryRect) -> [f32; 4] {
    [rect.left, rect.top, rect.right, rect.bottom]
}

fn recorded(contour: &StrokeContour) -> Result<NativeRecordedPath> {
    NativeRecordedPath::from_stroke(&contour.segments, &contour.smooth_joins, contour.closed)
        .map_err(geometry_error)
}

fn geometry_error(error: NativeGeometryError) -> MilStatus {
    match error {
        NativeGeometryError::OutOfMemory => CAPACITY,
        _ => UNSUPPORTED,
    }
}

fn tolerance([a, b, c, d, _, _]: [f64; 6], dpi: f64) -> Result<f32> {
    let scale = a.hypot(b).hypot(c.hypot(d));
    let tolerance = (0.25 / (dpi * scale.max(1.0))) as f32;
    if !tolerance.is_finite() || tolerance <= 0.0 {
        return Err(UNSUPPORTED);
    }
    Ok(tolerance)
}

enum Spine<'a> {
    Borrowed(&'a [StrokeContour]),
    Owned(Vec<StrokeContour>),
    Cached(Arc<PreparedSpine>),
}
impl Spine<'_> {
    fn contours(&self) -> &[StrokeContour] {
        match self {
            Self::Borrowed(contours) => contours,
            Self::Owned(contours) => contours,
            Self::Cached(spine) => &spine.contours,
        }
    }
}

#[derive(Debug)]
struct PreparedSpine {
    contours: Vec<StrokeContour>,
    _reservation: NativeResidencyReservation,
}

#[derive(Debug)]
struct CacheEntry {
    key: [u64; 6],
    spine: Arc<PreparedSpine>,
}

#[derive(Debug, Default)]
struct CacheSlots {
    entries: [Option<CacheEntry>; 2],
    next: usize,
}

#[derive(Debug)]
pub(super) struct Cache {
    budget: Arc<NativeResidencyBudget>,
    slots: Mutex<CacheSlots>,
}

impl Cache {
    pub(super) fn new(budget: Arc<NativeResidencyBudget>) -> Self {
        Self {
            budget,
            slots: Mutex::new(CacheSlots::default()),
        }
    }

    fn get(&self, key: [u64; 6]) -> Option<Arc<PreparedSpine>> {
        let slots = self
            .slots
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        slots
            .entries
            .iter()
            .flatten()
            .find(|entry| entry.key == key)
            .map(|entry| entry.spine.clone())
    }

    fn publish<'a>(&self, key: [u64; 6], contours: Vec<StrokeContour>) -> Spine<'a> {
        let Some(bytes) = owned_bytes(&contours) else {
            return Spine::Owned(contours);
        };
        let reservation = self.budget.try_acquire(bytes).or_else(|| {
            let retired = {
                let mut slots = self
                    .slots
                    .lock()
                    .unwrap_or_else(std::sync::PoisonError::into_inner);
                let next = slots.next;
                slots.entries[next].take()
            };
            drop(retired);
            self.budget.try_acquire(bytes)
        });
        let Some(reservation) = reservation else {
            return Spine::Owned(contours);
        };
        let spine = Arc::new(PreparedSpine {
            contours,
            _reservation: reservation,
        });
        let retired = {
            let mut slots = self
                .slots
                .lock()
                .unwrap_or_else(std::sync::PoisonError::into_inner);
            let next = slots.next;
            slots.next = (next + 1) % slots.entries.len();
            slots.entries[next].replace(CacheEntry {
                key,
                spine: spine.clone(),
            })
        };
        drop(retired);
        Spine::Cached(spine)
    }
}

fn owned_bytes(contours: &Vec<StrokeContour>) -> Option<u64> {
    let mut bytes = size_of::<PreparedSpine>();
    let mut charge = |count: usize, element_size: usize| {
        let extra = count.checked_mul(element_size)?;
        bytes = bytes.checked_add(extra)?;
        (bytes <= MAX_ENTRY_BYTES).then_some(())
    };
    charge(contours.capacity(), size_of::<StrokeContour>())?;
    for contour in contours {
        charge(contour.points.capacity(), size_of::<Point>())?;
        charge(contour.segments.capacity(), size_of::<PathSegment>())?;
        charge(contour.smooth_joins.capacity(), size_of::<u8>())?;
    }
    Some(bytes as u64)
}
