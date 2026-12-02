//! Native offset sides, clipped miters, and independent float/double frames.
use super::{
    Cap, E, Join, Line, Outline, Point, append, flatten, hit,
    pieces::{offset, unit},
};

#[derive(Clone, Copy)]
pub(super) struct LineFrame {
    pub(super) unit: [f64; 2],
    pub(super) normal: [f64; 2],
}
impl LineFrame {
    fn new(line: Line, radius: f64) -> Result<Self, E> {
        let [x, y] = unit(line.end, line.start)?;
        Ok(Self {
            unit: [x, y],
            normal: [-y * radius, x * radius],
        })
    }
}

pub(super) fn frames(lines: &[Line], radius: f64) -> Result<Vec<LineFrame>, E> {
    let mut frames = Vec::new();
    frames
        .try_reserve_exact(lines.len())
        .map_err(|_| E::OutOfMemory)?;
    let mut paired = lines.chunks_exact(2);
    if cfg!(any(
        target_arch = "aarch64",
        target_arch = "x86_64",
        all(target_arch = "x86", target_feature = "sse2")
    )) {
        use wide::f64x2 as V;
        for pair in &mut paired {
            let a = flatten::delta(pair[0].end, pair[0].start);
            let b = flatten::delta(pair[1].end, pair[1].start);
            let dx = V::new([a[0], b[0]]);
            let dy = V::new([a[1], b[1]]);
            let length = (dx * dx + dy * dy).sqrt();
            if length.to_array().into_iter().any(|length| length <= 0.0) {
                return Err(E::Unsupported);
            }
            let x = dx / length;
            let y = dy / length;
            let normal_x = (y * V::splat(-radius)).to_array();
            let normal_y = (x * V::splat(radius)).to_array();
            let x = x.to_array();
            let y = y.to_array();
            for index in 0..2 {
                frames.push(LineFrame {
                    unit: [x[index], y[index]],
                    normal: [normal_x[index], normal_y[index]],
                });
            }
        }
        for &line in paired.remainder() {
            frames.push(LineFrame::new(line, radius)?);
        }
    } else {
        for &line in lines {
            frames.push(LineFrame::new(line, radius)?);
        }
    }
    Ok(frames)
}

#[derive(Clone, Copy)]
struct SidePoint {
    point: Point,
    round_center: Option<Point>,
}

#[derive(Default)]
pub(super) struct Side {
    points: Vec<SidePoint>,
}
impl Side {
    fn append(&mut self, point: Point, round_center: Option<Point>) -> Result<(), E> {
        if self.points.last().is_none_or(|last| last.point != point) {
            append(
                &mut self.points,
                SidePoint {
                    point,
                    round_center,
                },
            )?;
        }
        Ok(())
    }

    pub(super) fn vertices(&self) -> impl ExactSizeIterator<Item = Point> + '_ {
        self.points.iter().map(|value| value.point)
    }

    #[expect(
        clippy::too_many_arguments,
        reason = "the source stroker supplies two original line frames and the independently selected outline side"
    )]
    pub(super) fn join(
        &mut self,
        vertex: Point,
        incoming: LineFrame,
        outgoing: LineFrame,
        side: f64,
        kind: Join,
        radius: f64,
        miter_limit: f64,
    ) -> Result<(), E> {
        let [ix, iy] = incoming.unit;
        let [ox, oy] = outgoing.unit;
        let cross = ix * oy - iy * ox;
        let a = offset(vertex, incoming.normal, side);
        let b = offset(vertex, outgoing.normal, side);
        if cross.abs() <= 1.0e-6 {
            return self.append(b, None);
        }
        let outside = cross * side < 0.0;
        if outside && matches!(kind, Join::Round | Join::Bevel) {
            self.append(a, None)?;
            return self.append(b, (kind == Join::Round).then_some(vertex));
        }
        let [x, y] = flatten::delta(b, a);
        let parameter = (x * oy - y * ox) / cross;
        let intersection = offset(a, incoming.unit, parameter);
        let [x, y] = flatten::delta(intersection, vertex);
        let length = x.hypot(y);
        let limit = miter_limit * radius;
        if outside && length > limit {
            if kind == Join::MiterOrBevel {
                self.append(a, None)?;
                return self.append(b, None);
            }
            if kind != Join::Miter || length == 0.0 {
                return Err(E::Unsupported);
            }
            self.append(
                hit::clipped_miter(vertex, intersection, a, length, limit).ok_or(E::Unsupported)?,
                None,
            )?;
            return self.append(
                hit::clipped_miter(vertex, intersection, b, length, limit).ok_or(E::Unsupported)?,
                None,
            );
        }
        self.append(intersection, None)
    }

    fn trace(&self, outline: &mut Outline, reverse: bool) -> Result<(), E> {
        if reverse {
            for pair in self.points.windows(2).rev() {
                if let Some(center) = pair[1].round_center {
                    outline.circular_arc(center, pair[0].point)?;
                } else {
                    outline.line(pair[0].point)?;
                }
            }
        } else {
            for point in self.points.iter().skip(1) {
                if let Some(center) = point.round_center {
                    outline.circular_arc(center, point.point)?;
                } else {
                    outline.line(point.point)?;
                }
            }
        }
        Ok(())
    }

    pub(super) fn trace_all(&self, outline: &mut Outline) -> Result<(), E> {
        for vertex in &self.points {
            if let Some(center) = vertex.round_center {
                outline.circular_arc(center, vertex.point)?;
            } else {
                outline.line(vertex.point)?;
            }
        }
        Ok(())
    }

    pub(super) fn closed_outline(&self) -> Result<Outline, E> {
        if self.points.len() < 3 {
            return Err(E::Unsupported);
        }
        let mut outline = Outline::new(self.points[0].point);
        self.trace(&mut outline, false)?;
        if outline.edges.len() < 2 {
            return Err(E::Unsupported);
        }
        Ok(outline)
    }

    fn open(
        lines: &[Line],
        round: &[bool],
        side: f64,
        style: &super::Style<'_>,
        caps: [Cap; 2],
    ) -> Result<Self, E> {
        let (&first, &last) = lines.first().zip(lines.last()).ok_or(E::InvalidArgument)?;
        if round.len() + 1 != lines.len() {
            return Err(E::InvalidArgument);
        }
        let radius = style.half_width();
        let mut result = Self::default();
        let first_frame = LineFrame::new(first, radius)?;
        let last_frame = LineFrame::new(last, radius)?;
        let start = if caps[0] == Cap::Square { radius } else { 0.0 };
        let end = if caps[1] == Cap::Square { radius } else { 0.0 };
        let endpoint = |p: Point, frame: LineFrame, extension: f64, subtract: bool| {
            let coord = [p.x, p.y];
            let out: [f32; 2] = std::array::from_fn(|i| {
                let base = f64::from(coord[i]) + frame.normal[i] * side;
                let tangent = frame.unit[i] * extension;
                (if subtract {
                    base - tangent
                } else {
                    base + tangent
                }) as f32
            });
            Point {
                x: out[0],
                y: out[1],
            }
        };
        result.append(endpoint(first.start, first_frame, start, true), None)?;
        let mut incoming = first_frame;
        for (pair, &round) in lines.windows(2).zip(round) {
            if pair[0].end != pair[1].start {
                return Err(E::Unsupported);
            }
            let outgoing = LineFrame::new(pair[1], radius)?;
            result.join(
                pair[0].end,
                incoming,
                outgoing,
                side,
                style.join.resolved(round),
                radius,
                style.miter,
            )?;
            incoming = outgoing;
        }
        result.append(endpoint(last.end, last_frame, end, false), None)?;
        Ok(result)
    }
}

pub(super) fn joined_open(
    lines: &[Line],
    round: &[bool],
    style: &super::Style<'_>,
    caps: [Cap; 2],
) -> Result<Outline, E> {
    let left = Side::open(lines, round, 1.0, style, caps)?;
    let right = Side::open(lines, round, -1.0, style, caps)?;
    let first = lines[0];
    let last = lines[lines.len() - 1];
    let radius = style.half_width();
    let left_start = left.points[0].point;
    let mut outline = Outline::new(left_start);
    left.trace(&mut outline, false)?;
    let right_end = right.points[right.points.len() - 1].point;
    if caps[1] == Cap::Triangle {
        outline.line(offset(last.end, unit(last.end, last.start)?, radius))?;
    }
    if caps[1] == Cap::Round {
        outline.round_cap(last.end, last.start, right_end, radius)?;
    } else {
        outline.line(right_end)?;
    }
    right.trace(&mut outline, true)?;
    if caps[0] == Cap::Triangle {
        let [dx, dy] = unit(first.end, first.start)?;
        outline.line(Point {
            x: (f64::from(first.start.x) - dx * radius) as f32,
            y: (f64::from(first.start.y) - dy * radius) as f32,
        })?;
    }
    if caps[0] == Cap::Round {
        outline.round_cap(first.start, first.end, left_start, radius)?;
    }
    if outline.edges.len() < 2 {
        return Err(E::Unsupported);
    }
    Ok(outline)
}
