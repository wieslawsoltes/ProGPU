//! Direct2D retained stroke packet selection and source widening fallback.
use super::{
    Affine2d, Compiler, E, NativeSemanticStrokeStyle, Point, WHITE, segment_end, validate_transform,
};
use crate::native_geometry::{
    ImageRect, NativeCapturedFill, NativeCapturedStrokeRun, NativeCapturedStrokeRuns,
    NativeDirect2dGeometry, NativeGeometryCaptureError, NativeGeometryRect, NativeStrokeProperties,
    NativeStrokeStyle, PathSegment,
};
use crate::native_scene::wire::{GeometryPrimitive, Stroke, constants::*};

use NativeGeometryCaptureError as C;

/// Complete shape stroke payload, ready for one retained draw publication.
#[derive(Clone, Debug)]
pub enum NativeRetainedStroke {
    /// The original source records a successful draw with empty geometry.
    Empty,
    /// All runs admit the shared native polyline batch.
    Polylines {
        /// Ordered retained polyline descriptors.
        strokes: Vec<Stroke>,
        /// Centerline point storage indexed by the polyline descriptors.
        points: Vec<Point>,
        /// Original dash values shared by the polyline descriptors.
        dash_intervals: Vec<f64>,
        /// Destination draw bounds for the polyline inventory.
        bounds: ImageRect,
    },
    /// At least one run needs analytic body, cap or join primitives.
    Primitives {
        /// Ordered analytic body, cap, and join primitives.
        primitives: Vec<GeometryPrimitive>,
        /// Destination draw bounds enclosing the emitted primitives.
        bounds: ImageRect,
    },
    /// The portable source geometry produced an owned target-space widened fill.
    WidenedFill {
        /// Winding fill retained for the widened outline.
        fill: NativeCapturedFill,
        /// Destination draw bounds for the widened fill.
        bounds: ImageRect,
        /// Exact destination rectangle edges used for brush and raster framing.
        edges: NativeGeometryRect,
    },
}

impl NativeDirect2dGeometry {
    /// Compile the original DrawGeometry payload for the actual target frame.
    pub fn compile_retained_stroke(
        &self,
        width: f32,
        stroke_style: Option<&NativeStrokeStyle>,
        world: Affine2d,
        dpi: [f32; 2],
        aliased: bool,
    ) -> Result<NativeRetainedStroke, C> {
        self.compile_retained_stroke_for_paint(width, stroke_style, world, dpi, aliased, false)
    }

    /// Bitmap paint realizes runs through the original analytic geometry mask.
    pub fn compile_retained_stroke_mask(
        &self,
        width: f32,
        stroke_style: Option<&NativeStrokeStyle>,
        world: Affine2d,
        dpi: [f32; 2],
        aliased: bool,
    ) -> Result<NativeRetainedStroke, C> {
        self.compile_retained_stroke_for_paint(width, stroke_style, world, dpi, aliased, true)
    }

    fn compile_retained_stroke_for_paint(
        &self,
        width: f32,
        stroke_style: Option<&NativeStrokeStyle>,
        world: Affine2d,
        dpi: [f32; 2],
        aliased: bool,
        geometry_mask: bool,
    ) -> Result<NativeRetainedStroke, C> {
        if !width.is_finite() || width < 0.0 {
            return Err(E::InvalidArgument.into());
        }
        validate_transform(world)?;
        let properties = stroke_style.map_or_else(
            NativeStrokeProperties::default,
            NativeStrokeStyle::properties,
        );
        let source_intervals =
            stroke_style.map_or(&[] as &[f32], NativeStrokeStyle::dash_intervals);
        if properties.dash_style == 5 && source_intervals.len() > 1 << 20 {
            return Err(E::InvalidArgument.into());
        }
        let mut dash_intervals = Vec::new();
        dash_intervals
            .try_reserve_exact(source_intervals.len())
            .map_err(|_| E::OutOfMemory)?;
        dash_intervals.extend(source_intervals.iter().copied().map(f64::from));
        let hairline = properties.transform_type == 2;
        if width == 0.0 && !hairline {
            return Ok(NativeRetainedStroke::Empty);
        }
        let mut dash_offset = f64::from(properties.dash_offset);
        if hairline {
            if !dpi[0].is_finite() || dpi[0] <= 0.0 || dpi[0] != dpi[1] {
                return Err(E::Unsupported.into());
            }
            if !dash_intervals.is_empty() && dpi[0] != 96.0 {
                scale_hairline_dashes(&mut dash_intervals, &mut dash_offset, dpi[0]);
            }
        }

        let plan = Plan {
            width,
            properties,
            world,
            dpi,
            aliased,
            dash_intervals,
            dash_offset,
            geometry_mask,
        };
        match plan.semantic(self) {
            Err(C::Geometry(E::Unsupported)) if !hairline => {
                let fill = self.capture_widened_fill(width, stroke_style, world)?;
                if fill.segments().is_empty() {
                    return Ok(NativeRetainedStroke::Empty);
                }
                let edges = self.get_widened_bounds(width, stroke_style, 0.25, Some(world))?;
                let bounds = rect(edges)?;
                Ok(NativeRetainedStroke::WidenedFill {
                    fill,
                    bounds,
                    edges,
                })
            }
            other => other,
        }
    }
}

struct Plan {
    width: f32,
    properties: NativeStrokeProperties,
    world: Affine2d,
    dpi: [f32; 2],
    aliased: bool,
    dash_intervals: Vec<f64>,
    dash_offset: f64,
    geometry_mask: bool,
}

impl Plan {
    fn semantic(&self, geometry: &NativeDirect2dGeometry) -> Result<NativeRetainedStroke, C> {
        let captured = match geometry.capture_stroke() {
            Ok(captured) => captured,
            Err(error @ (C::Capacity | C::Geometry(E::OutOfMemory))) => return Err(error),
            Err(_) => return Err(E::Unsupported.into()),
        };
        let runs = captured.runs()?;
        if runs.runs().is_empty() {
            return Ok(NativeRetainedStroke::Empty);
        }

        let normal = self.properties.transform_type == 0;
        let local = match captured.centerline_bounds((!normal).then_some(self.world)) {
            Ok(bounds) => bounds,
            Err(E::OutOfMemory) => return Err(E::OutOfMemory.into()),
            Err(_) => return Err(E::Unsupported.into()),
        };
        let miter_extent = self.properties.miter_limit.max(1.0);
        let bounds = self.bounds(local, miter_extent)?;
        if !self.geometry_mask && runs.can_batch_polylines(self.properties.line_join) {
            self.polylines(runs, bounds)
        } else {
            self.primitives(runs, bounds)
        }
    }

    fn bounds(&self, source: NativeGeometryRect, miter_extent: f32) -> Result<ImageRect, E> {
        let padding = self.width * 0.5 * miter_extent;
        let m = self.world;
        if self.properties.transform_type == 0 {
            let left = source.left - padding;
            let top = source.top - padding;
            let right = source.right + padding;
            let bottom = source.bottom + padding;
            let corners = [[left, top], [right, top], [right, bottom], [left, bottom]];
            let points = corners.map(|[x, y]| Point {
                x: x * m.m11 + y * m.m21 + m.m31,
                y: x * m.m12 + y * m.m22 + m.m32,
            });
            let mut bounds =
                NativeGeometryRect::new(points[0].x, points[0].y, points[0].x, points[0].y);
            for &point in &points[1..] {
                if point.x < bounds.left {
                    bounds.left = point.x;
                }
                if point.y < bounds.top {
                    bounds.top = point.y;
                }
                if bounds.right < point.x {
                    bounds.right = point.x;
                }
                if bounds.bottom < point.y {
                    bounds.bottom = point.y;
                }
            }
            return rect(bounds);
        }
        let [x, y] = if self.properties.transform_type == 2 {
            self.dpi.map(|dpi| (0.5 * miter_extent) * (96.0 / dpi))
        } else {
            [padding; 2]
        };
        validate_bounds(ImageRect {
            x: source.left - x,
            y: source.top - y,
            width: source.right - source.left + x * 2.0,
            height: source.bottom - source.top + y * 2.0,
        })
    }

    fn geometry_flags(&self) -> u32 {
        let antialias = if self.aliased {
            PRIMITIVE_FLAG_EDGE_ALIASED
        } else {
            0
        };
        antialias
            | match self.properties.transform_type {
                1 => PRIMITIVE_FLAG_FIXED_DEVICE_STROKE,
                2 => PRIMITIVE_FLAG_HAIRLINE,
                _ => 0,
            }
    }

    fn thickness(&self) -> f32 {
        if self.properties.transform_type == 2 {
            0.0
        } else {
            self.width
        }
    }

    fn caps(&self, run: NativeCapturedStrokeRun) -> [u32; 2] {
        let p = self.properties;
        [
            if run.start_uses_dash_cap {
                p.dash_cap
            } else {
                p.start_cap
            },
            if run.end_uses_dash_cap {
                p.dash_cap
            } else {
                p.end_cap
            },
        ]
    }

    fn polylines(
        &self,
        runs: NativeCapturedStrokeRuns,
        bounds: ImageRect,
    ) -> Result<NativeRetainedStroke, C> {
        let p = self.properties;
        let mut strokes = Vec::new();
        let mut points = Vec::new();
        let mut dash_intervals = Vec::new();
        let run_count = runs.runs().len();
        let point_capacity = runs
            .segments()
            .len()
            .checked_add(run_count)
            .ok_or(C::Capacity)?;
        let interval_capacity = self
            .dash_intervals
            .len()
            .checked_mul(run_count)
            .ok_or(C::Capacity)?;
        strokes
            .try_reserve_exact(run_count)
            .map_err(|_| E::OutOfMemory)?;
        points
            .try_reserve_exact(point_capacity)
            .map_err(|_| E::OutOfMemory)?;
        dash_intervals
            .try_reserve_exact(interval_capacity)
            .map_err(|_| E::OutOfMemory)?;

        let flags = self.geometry_flags()
            | if p.line_join == STROKE_JOIN_MITER {
                POLYLINE_FLAG_CLIP_MITER_AT_LIMIT
            } else {
                0
            };
        for &run in runs.runs() {
            let segments = segments(&runs, run);
            let start_offset = points.len();
            let dash_offset = dash_intervals.len();
            let [start_cap, end_cap] = self.caps(run);
            points.push(segments[0].p0);
            let end_count = segments.len() - usize::from(run.closed);
            points.extend(segments[..end_count].iter().copied().map(segment_end));
            dash_intervals.extend_from_slice(&self.dash_intervals);
            strokes.push(Stroke {
                struct_size: Stroke::WIRE_SIZE as u32,
                kind: SCENE_STROKE_POLYLINE,
                flags: flags | if run.closed { POLYLINE_FLAG_CLOSED } else { 0 },
                point_offset: start_offset as u64,
                point_count: (points.len() - start_offset) as u64,
                dash_interval_offset: dash_offset as u64,
                dash_interval_count: self.dash_intervals.len() as u64,
                color: WHITE,
                transform: self.world,
                stroke_thickness: self.thickness(),
                miter_limit: p.miter_limit.max(1.0),
                dash_offset: self.dash_offset,
                start_cap,
                end_cap,
                line_join: p.line_join,
                dash_cap: p.dash_cap,
                ..Stroke::default()
            });
        }
        Ok(NativeRetainedStroke::Polylines {
            strokes,
            points,
            dash_intervals,
            bounds,
        })
    }

    fn primitives(
        &self,
        runs: NativeCapturedStrokeRuns,
        bounds: ImageRect,
    ) -> Result<NativeRetainedStroke, C> {
        let p = self.properties;
        let capacity = runs
            .segments()
            .len()
            .checked_mul(2)
            .and_then(|n| {
                runs.runs()
                    .len()
                    .checked_mul(2)
                    .and_then(|r| n.checked_add(r))
            })
            .ok_or(C::Capacity)?;
        let mut primitives = Vec::new();
        primitives
            .try_reserve_exact(capacity)
            .map_err(|_| E::OutOfMemory)?;
        let mut compiler = Compiler::default();
        for &run in runs.runs() {
            let start = run.first_smooth_join as usize;
            let joins = &runs.smooth_joins()[start..start + run.segment_count as usize];
            let [start_cap, end_cap] = self.caps(run);
            let style = NativeSemanticStrokeStyle {
                transform: self.world,
                thickness: self.thickness(),
                miter_limit: p.miter_limit.max(1.0),
                dash_offset: self.dash_offset,
                start_cap,
                end_cap,
                dash_cap: p.dash_cap,
                line_join: p.line_join,
                primitive_flags: self.geometry_flags(),
                clip_miter_at_limit: p.line_join == STROKE_JOIN_MITER,
                wpf_join_semantics: false,
            };
            compiler
                .append(
                    segments(&runs, run),
                    joins,
                    run.closed,
                    &self.dash_intervals,
                    style,
                    &mut primitives,
                )
                .map_err(|error| {
                    if error == E::OutOfMemory {
                        C::Capacity
                    } else {
                        E::Unsupported.into()
                    }
                })?;
        }
        if primitives.is_empty() {
            return Ok(NativeRetainedStroke::Empty);
        }
        Ok(NativeRetainedStroke::Primitives { primitives, bounds })
    }
}

fn segments(runs: &NativeCapturedStrokeRuns, run: NativeCapturedStrokeRun) -> &[PathSegment] {
    let start = run.first_segment as usize;
    &runs.segments()[start..start + run.segment_count as usize]
}

fn scale_hairline_dashes(intervals: &mut [f64], offset: &mut f64, dpi: f32) {
    use wide::f64x2 as V;
    let scale = 96.0 / f64::from(dpi);
    *offset *= scale;
    let mut chunks = intervals.chunks_exact_mut(2);
    for chunk in &mut chunks {
        let values = V::new([chunk[0], chunk[1]]) * V::splat(scale);
        chunk.copy_from_slice(&values.to_array());
    }
    for value in chunks.into_remainder() {
        *value *= scale;
    }
}

fn rect(edges: NativeGeometryRect) -> Result<ImageRect, E> {
    validate_bounds(ImageRect {
        x: edges.left,
        y: edges.top,
        width: edges.right - edges.left,
        height: edges.bottom - edges.top,
    })
}

fn validate_bounds(bounds: ImageRect) -> Result<ImageRect, E> {
    if [bounds.x, bounds.y, bounds.width, bounds.height]
        .into_iter()
        .all(f32::is_finite)
        && bounds.width >= 0.0
        && bounds.height >= 0.0
    {
        Ok(bounds)
    } else {
        Err(E::InvalidArgument)
    }
}
