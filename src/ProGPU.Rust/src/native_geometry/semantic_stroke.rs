//! Native ordered path-stroke primitive compiler.
use super::{ARC, Affine2d, CUBIC, E, LINE, PathSegment, Point, QUADRATIC, append, finite};
use crate::native_scene::wire::{Color, GeometryPrimitive, constants::*};

mod curve_dash;
mod retained;
pub use retained::NativeRetainedStroke;

use curve_dash::{arc_angles, arc_axes, subtract};

const WHITE: Color = Color {
    r: 1.0,
    g: 1.0,
    b: 1.0,
    a: 1.0,
};

/// Style and frame of an original retained path-stroke primitive run.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeSemanticStrokeStyle {
    /// Maps source centerline coordinates into the destination draw frame.
    pub transform: Affine2d,
    /// Pen width in the source coordinate frame.
    pub thickness: f32,
    /// Limit for the selected miter join policy.
    pub miter_limit: f32,
    /// Offset into the dash sequence in source pen units.
    pub dash_offset: f64,
    /// Cap used at the original start of an open figure.
    pub start_cap: u32,
    /// Cap used at the original end of an open figure.
    pub end_cap: u32,
    /// Cap used on interior dash boundaries and stroke gaps.
    pub dash_cap: u32,
    /// Source line join selection.
    pub line_join: u32,
    /// Source primitive flags carried to the admitted stroke records.
    pub primitive_flags: u32,
    /// Select clipped miter geometry at the miter limit for the supported miter join.
    pub clip_miter_at_limit: bool,
    /// Apply the original source WPF join and reversal policy.
    pub wpf_join_semantics: bool,
}

/// Compile one ordered retained stroke run. Each entry in smooth_joins
/// describes the outgoing join from its segment, including a closed seam.
pub fn compile_semantic_stroke(
    segments: &[PathSegment],
    smooth_joins: &[u8],
    closed: bool,
    dash_intervals: &[f64],
    style: NativeSemanticStrokeStyle,
) -> Result<Vec<GeometryPrimitive>, E> {
    let mut output = Vec::new();
    let mut compiler = Compiler::default();
    compiler.append(
        segments,
        smooth_joins,
        closed,
        dash_intervals,
        style,
        &mut output,
    )?;
    Ok(output)
}

#[derive(Default)]
pub(crate) struct Compiler {
    dashes: curve_dash::Buffer,
}

impl Compiler {
    pub(crate) fn append(
        &mut self,
        segments: &[PathSegment],
        joins: &[u8],
        closed: bool,
        dash_intervals: &[f64],
        style: NativeSemanticStrokeStyle,
        output: &mut Vec<GeometryPrimitive>,
    ) -> Result<(), E> {
        validate(segments, joins, style)?;
        let first = output.len();
        let result = self.compile(segments, joins, closed, dash_intervals, style, output);
        if result.is_err() {
            output.truncate(first);
        }
        result
    }

    fn compile(
        &mut self,
        segments: &[PathSegment],
        joins: &[u8],
        closed: bool,
        dash_intervals: &[f64],
        style: NativeSemanticStrokeStyle,
        output: &mut Vec<GeometryPrimitive>,
    ) -> Result<(), E> {
        let (mut segment_storage, mut join_storage) = (Vec::new(), Vec::new());
        let (segments, joins) = if mixed_constants(segments) {
            segment_storage
                .try_reserve_exact(segments.len())
                .map_err(|_| E::OutOfMemory)?;
            join_storage
                .try_reserve_exact(joins.len())
                .map_err(|_| E::OutOfMemory)?;
            segment_storage.extend_from_slice(segments);
            join_storage.extend_from_slice(joins);
            let count = compact_constants(&mut segment_storage, &mut join_storage, closed)?;
            (&segment_storage[..count], &join_storage[..count])
        } else {
            (segments, joins)
        };
        if dash_intervals.is_empty() {
            return append_run(
                segments,
                &joins[..joins.len() - 1],
                closed,
                joins[joins.len() - 1] != 0,
                [style.start_cap, style.end_cap],
                style,
                output,
            );
        }
        let hairline = style.primitive_flags & PRIMITIVE_FLAG_HAIRLINE != 0;
        let fixed = style.primitive_flags & PRIMITIVE_FLAG_FIXED_DEVICE_STROKE != 0;
        self.dashes.build(
            segments,
            joins,
            closed,
            dash_intervals,
            style.dash_offset,
            if hairline { 1.0 } else { style.thickness },
            (hairline || fixed).then_some(style.transform),
        )?;
        for run in &self.dashes.runs {
            let (segments, joins) = self.dashes.of(run);
            let caps = [
                if run.source_start {
                    style.start_cap
                } else {
                    style.dash_cap
                },
                if run.source_end {
                    style.end_cap
                } else {
                    style.dash_cap
                },
            ];
            append_run(
                segments,
                joins,
                run.closed,
                run.closing_smooth_join,
                caps,
                style,
                output,
            )?;
        }
        if self.dashes.terminal {
            let segment = segments[segments.len() - 1];
            let end = segment_end(segment);
            let direction = tangent(segment, false).ok_or(E::InvalidArgument)?;
            let start_cap = PathSegment {
                p0: end,
                p1: Point {
                    x: end.x + direction.x,
                    y: end.y + direction.y,
                },
                kind: LINE,
                ..PathSegment::default()
            };
            let end_cap = PathSegment {
                p0: subtract(end, direction),
                p1: end,
                kind: LINE,
                ..PathSegment::default()
            };
            append_cap(start_cap, style.dash_cap, true, style, output)?;
            append_cap(end_cap, style.end_cap, false, style, output)?;
        }
        Ok(())
    }
}

fn validate(
    segments: &[PathSegment],
    joins: &[u8],
    style: NativeSemanticStrokeStyle,
) -> Result<(), E> {
    const ALLOWED: u32 =
        PRIMITIVE_FLAG_EDGE_ALIASED | PRIMITIVE_FLAG_HAIRLINE | PRIMITIVE_FLAG_FIXED_DEVICE_STROKE;
    let hairline = style.primitive_flags & PRIMITIVE_FLAG_HAIRLINE != 0;
    let fixed = style.primitive_flags & PRIMITIVE_FLAG_FIXED_DEVICE_STROKE != 0;
    if segments.is_empty()
        || joins.len() != segments.len()
        || !style.thickness.is_finite()
        || hairline && style.thickness != 0.0
        || !hairline && style.thickness <= 0.0
        || !style.miter_limit.is_finite()
        || style.miter_limit < 1.0
        || !style.dash_offset.is_finite()
        || style.start_cap > STROKE_CAP_TRIANGLE
        || style.end_cap > STROKE_CAP_TRIANGLE
        || style.dash_cap > STROKE_CAP_TRIANGLE
        || style.line_join > STROKE_JOIN_MITER_OR_BEVEL
        || style.clip_miter_at_limit && style.line_join != STROKE_JOIN_MITER
        || style.wpf_join_semantics && (style.line_join > STROKE_JOIN_ROUND || hairline || fixed)
        || style.primitive_flags & !ALLOWED != 0
        || hairline && fixed
    {
        return Err(E::InvalidArgument);
    }
    validate_transform(style.transform)?;
    Ok(())
}

pub(super) fn segment_end(segment: PathSegment) -> Point {
    match segment.kind {
        QUADRATIC => segment.p2,
        CUBIC => segment.p3,
        _ => segment.p1,
    }
}

fn constant(segment: PathSegment) -> bool {
    use wide::{CmpEq, f32x4 as V};
    if !finite(segment.p0) || !matches!(segment.kind, LINE | QUADRATIC | CUBIC) {
        return false;
    }
    let second = if segment.kind == LINE {
        segment.p1
    } else {
        segment.p2
    };
    let encoded = V::new([segment.p1.x, segment.p1.y, second.x, second.y]);
    let anchor = V::new([segment.p0.x, segment.p0.y, segment.p0.x, segment.p0.y]);
    encoded.cmp_eq(anchor).all() && (segment.kind != CUBIC || segment.p3 == segment.p0)
}

pub(crate) fn mixed_constants(segments: &[PathSegment]) -> bool {
    let mut stationary = false;
    let mut moving = false;
    for &segment in segments {
        if constant(segment) {
            stationary = true;
        } else {
            moving = true;
        }
        if stationary && moving {
            return true;
        }
    }
    false
}

pub(crate) fn compact_constants(
    segments: &mut [PathSegment],
    joins: &mut [u8],
    closed: bool,
) -> Result<usize, E> {
    if segments.windows(2).any(|s| segment_end(s[0]) != s[1].p0)
        || closed && segment_end(segments[segments.len() - 1]) != segments[0].p0
    {
        return Err(E::InvalidArgument);
    }
    let mut count = 0;
    let mut leading = 0;
    for index in 0..segments.len() {
        let segment = segments[index];
        let join = joins[index];
        if constant(segment) {
            if count == 0 {
                leading |= join;
            } else {
                joins[count - 1] |= join;
            }
        } else {
            segments[count] = segment;
            joins[count] = join;
            count += 1;
        }
    }
    let count = count.max(1);
    if closed {
        joins[count - 1] |= leading;
    }
    Ok(count)
}

pub(crate) fn has_stroke_tangent(segments: &[PathSegment]) -> bool {
    segments
        .iter()
        .any(|&segment| tangent(segment, true).is_some() || tangent(segment, false).is_some())
}

fn tangent(segment: PathSegment, at_start: bool) -> Option<Point> {
    let nonzero = |p: &Point| p.x != 0.0 || p.y != 0.0;
    let PathSegment { p0, p1, p2, p3, .. } = segment;
    match segment.kind {
        LINE => Some(subtract(p1, p0)).filter(nonzero),
        QUADRATIC => {
            let near = if at_start {
                subtract(p1, p0)
            } else {
                subtract(p2, p1)
            };
            Some(near)
                .filter(nonzero)
                .or_else(|| Some(subtract(p2, p0)).filter(nonzero))
        }
        CUBIC => {
            let candidates = if at_start {
                [subtract(p1, p0), subtract(p2, p0), subtract(p3, p0)]
            } else {
                [subtract(p3, p2), subtract(p3, p1), subtract(p3, p0)]
            };
            candidates.into_iter().find(nonzero)
        }
        ARC => {
            let [start, sweep, _] = arc_angles(segment);
            let theta = start + if at_start { 0.0 } else { sweep };
            let direction = if sweep < 0.0 { -1.0 } else { 1.0 };
            let [u, v] = arc_axes(segment);
            Some(Point {
                x: direction * (-u.x * theta.sin() + v.x * theta.cos()),
                y: direction * (-u.y * theta.sin() + v.y * theta.cos()),
            })
            .filter(nonzero)
        }
        _ => None,
    }
}

fn base(style: NativeSemanticStrokeStyle) -> GeometryPrimitive {
    GeometryPrimitive {
        flags: style.primitive_flags,
        stroke_thickness: style.thickness,
        color: WHITE,
        transform: style.transform,
        ..GeometryPrimitive::default()
    }
}

fn body(segment: PathSegment, style: NativeSemanticStrokeStyle) -> Result<GeometryPrimitive, E> {
    let zero = Point::default();
    let (kind, [p0, p1, p2, p3]) = match segment.kind {
        LINE => (GEOMETRY_LINE, [segment.p0, segment.p1, zero, zero]),
        QUADRATIC => (
            GEOMETRY_QUADRATIC_BEZIER,
            [segment.p0, segment.p1, segment.p2, zero],
        ),
        CUBIC => (
            GEOMETRY_CUBIC_BEZIER,
            [segment.p0, segment.p1, segment.p2, segment.p3],
        ),
        ARC => {
            let [u, v] = arc_axes(segment);
            let [start, sweep, _] = arc_angles(segment);
            (
                GEOMETRY_ARC,
                [segment.p2, u, v, Point { x: start, y: sweep }],
            )
        }
        _ => return Err(E::InvalidArgument),
    };
    Ok(GeometryPrimitive {
        kind,
        p0,
        p1,
        p2,
        p3,
        ..base(style)
    })
}

fn validate_transform(m: Affine2d) -> Result<(), E> {
    if [m.m11, m.m12, m.m21, m.m22, m.m31, m.m32]
        .into_iter()
        .all(f32::is_finite)
    {
        Ok(())
    } else {
        Err(E::InvalidArgument)
    }
}

fn append_cap(
    segment: PathSegment,
    cap: u32,
    at_start: bool,
    style: NativeSemanticStrokeStyle,
    output: &mut Vec<GeometryPrimitive>,
) -> Result<(), E> {
    if cap == STROKE_CAP_FLAT {
        return Ok(());
    }
    let direction = tangent(segment, at_start).ok_or(E::InvalidArgument)?;
    let primitive = GeometryPrimitive {
        kind: GEOMETRY_PATH_CAP,
        flags: style.primitive_flags | (cap << PRIMITIVE_START_CAP_SHIFT),
        p0: if at_start {
            segment.p0
        } else {
            segment_end(segment)
        },
        p1: direction,
        p2: Point {
            x: if at_start { 1.0 } else { 0.0 },
            y: 0.0,
        },
        ..base(style)
    };
    append(output, primitive)
}

fn append_join(
    incoming: PathSegment,
    outgoing: PathSegment,
    smooth: bool,
    style: NativeSemanticStrokeStyle,
    output: &mut Vec<GeometryPrimitive>,
) -> Result<(), E> {
    let point = segment_end(incoming);
    if point != outgoing.p0 {
        return Err(E::InvalidArgument);
    }
    let a = tangent(incoming, false).ok_or(E::InvalidArgument)?;
    let b = tangent(outgoing, true).ok_or(E::InvalidArgument)?;
    let join = if smooth {
        STROKE_JOIN_ROUND
    } else {
        style.line_join
    };
    let mut flags = style.primitive_flags | (join << PRIMITIVE_START_CAP_SHIFT);
    if !smooth && style.clip_miter_at_limit {
        flags |= PRIMITIVE_FLAG_CLIP_MITER_AT_LIMIT;
    }
    if style.wpf_join_semantics {
        flags |= PRIMITIVE_FLAG_WPF_JOIN_SEMANTICS;
    }
    append(
        output,
        GeometryPrimitive {
            kind: GEOMETRY_PATH_JOIN,
            flags,
            p0: point,
            p1: a,
            p2: b,
            p3: Point {
                x: style.miter_limit,
                y: 0.0,
            },
            ..base(style)
        },
    )
}

fn append_run(
    segments: &[PathSegment],
    joins: &[u8],
    closed: bool,
    closing_smooth: bool,
    [start_cap, end_cap]: [u32; 2],
    style: NativeSemanticStrokeStyle,
    output: &mut Vec<GeometryPrimitive>,
) -> Result<(), E> {
    if segments.is_empty() || joins.len() + 1 != segments.len() {
        return Err(E::InvalidArgument);
    }
    let first = segments[0];
    let last = segments[segments.len() - 1];
    if !closed {
        append_cap(first, start_cap, true, style, output)?;
    }
    for (index, &segment) in segments.iter().enumerate() {
        if index != 0 {
            append_join(
                segments[index - 1],
                segment,
                joins[index - 1] != 0,
                style,
                output,
            )?;
        }
        append(output, body(segment, style)?)?;
    }
    if closed {
        append_join(last, first, closing_smooth, style, output)
    } else {
        append_cap(last, end_cap, false, style, output)
    }
}
