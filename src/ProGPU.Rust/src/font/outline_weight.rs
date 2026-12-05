//! Original native per-side outline weight in the source font's Y-up domain.
use super::FontError;
use crate::native_scene::wire::{
    PathSegment, Point,
    constants::{PATH_SEGMENT_CUBIC, PATH_SEGMENT_LINE, PATH_SEGMENT_QUADRATIC},
};

/// Growth in outline units for edges facing each side. Negative values move
/// edges inward. Independent sides preserve the original shift of the outline.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct OutlineGrowth {
    /// Growth of the left-facing edges in source outline units.
    pub left: f32,
    /// Growth of the bottom-facing edges in source outline units.
    pub bottom: f32,
    /// Growth of the right-facing edges in source outline units.
    pub right: f32,
    /// Growth of the top-facing edges in source outline units.
    pub top: f32,
}

/// Grow the contours of one glyph by the selected box for nonzero filling.
///
/// Discontinuous source endpoints begin a new contour. The sign of the whole
/// outline's control polygon determines the outward normal for every contour.
/// `Ok(None)` preserves the source as the result when growth is absent, source
/// kinds or growth values are unadmitted, or no usable outline is produced.
pub fn embolden_outline(
    source: &[PathSegment],
    growth: OutlineGrowth,
) -> Result<Option<Vec<PathSegment>>, FontError> {
    let sides = [growth.left, growth.bottom, growth.right, growth.top];
    if source.is_empty()
        || !sides.into_iter().all(f32::is_finite)
        || sides.into_iter().all(|side| side == 0.0)
        || source
            .iter()
            .any(|segment| control_count(segment.kind) == 0)
    {
        return Ok(None);
    }
    let area = signed_area(source);
    if area == 0.0 || !area.is_finite() {
        return Ok(None);
    }
    let side = if area > 0.0 { 1.0 } else { -1.0 };
    let mut pieces = Vec::new();
    let mut destination = Vec::new();
    let reserve = source
        .len()
        .checked_add(source.len() / 2)
        .and_then(|n| n.checked_add(8))
        .ok_or(FontError::Capacity)?;
    destination
        .try_reserve_exact(reserve)
        .map_err(|_| FontError::Capacity)?;
    let mut start = 0;
    while start < source.len() {
        let mut end = start + 1;
        while end < source.len() && end_of(&source[end - 1]) == source[end].p0 {
            end += 1;
        }
        embolden_contour(
            &source[start..end],
            side,
            growth,
            &mut pieces,
            &mut destination,
        )?;
        start = end;
    }
    Ok((!destination.is_empty()).then_some(destination))
}

#[derive(Clone, Copy, Default)]
struct Point64 {
    x: f64,
    y: f64,
}
impl Point64 {
    fn add(self, other: Self) -> Self {
        Self {
            x: self.x + other.x,
            y: self.y + other.y,
        }
    }
    fn subtract(self, other: Self) -> Self {
        Self {
            x: self.x - other.x,
            y: self.y - other.y,
        }
    }
    fn lerp(self, other: Self, t: f64) -> Self {
        Self {
            x: self.x + (other.x - self.x) * t,
            y: self.y + (other.y - self.y) * t,
        }
    }
    fn to_point(self) -> Point {
        Point {
            x: self.x as f32,
            y: self.y as f32,
        }
    }
}
impl From<Point> for Point64 {
    fn from(value: Point) -> Self {
        Self {
            x: f64::from(value.x),
            y: f64::from(value.y),
        }
    }
}
impl OutlineGrowth {
    fn corner(self, [x, y]: [i32; 2]) -> Point64 {
        Point64 {
            x: match x.cmp(&0) {
                std::cmp::Ordering::Greater => f64::from(self.right),
                std::cmp::Ordering::Less => -f64::from(self.left),
                std::cmp::Ordering::Equal => 0.0,
            },
            y: match y.cmp(&0) {
                std::cmp::Ordering::Greater => f64::from(self.top),
                std::cmp::Ordering::Less => -f64::from(self.bottom),
                std::cmp::Ordering::Equal => 0.0,
            },
        }
    }
}
fn control_count(kind: u32) -> usize {
    match kind {
        PATH_SEGMENT_LINE => 2,
        PATH_SEGMENT_QUADRATIC => 3,
        PATH_SEGMENT_CUBIC => 4,
        _ => 0,
    }
}
fn control_points(segment: &PathSegment) -> [Point; 4] {
    [segment.p0, segment.p1, segment.p2, segment.p3]
}
fn end_of(segment: &PathSegment) -> Point {
    control_points(segment)[control_count(segment.kind) - 1]
}
fn signed_area(source: &[PathSegment]) -> f64 {
    let mut area = 0.0;
    for segment in source {
        let controls = control_points(segment).map(Point64::from);
        for pair in controls[..control_count(segment.kind)].windows(2) {
            area += pair[0].x * pair[1].y - pair[1].x * pair[0].y;
        }
    }
    area * 0.5
}
fn sign(value: f64) -> i32 {
    i32::from(value > 0.0) - i32::from(value < 0.0)
}

struct Piece {
    controls: [Point64; 4],
    count: usize,
    normal: [i32; 2],
    start: [i32; 2],
    end: [i32; 2],
}
impl Piece {
    fn first(&self) -> Point64 {
        self.controls[0]
    }
    fn last(&self) -> Point64 {
        self.controls[self.count - 1]
    }
    fn tangent(&self, at_end: bool) -> Point64 {
        if at_end {
            for control in self.controls[..self.count - 1].iter().rev() {
                let delta = self.last().subtract(*control);
                if delta.x != 0.0 || delta.y != 0.0 {
                    return delta;
                }
            }
        } else {
            for control in &self.controls[1..self.count] {
                let delta = control.subtract(self.first());
                if delta.x != 0.0 || delta.y != 0.0 {
                    return delta;
                }
            }
        }
        Point64::default()
    }
}

#[derive(Default)]
struct Turns {
    values: [f64; 4],
    len: usize,
}
impl Turns {
    fn push(&mut self, t: f64) {
        if t.is_finite() && t > 1e-6 && t < 1.0 - 1e-6 && self.len < self.values.len() {
            self.values[self.len] = t;
            self.len += 1;
        }
    }
    fn append_axis(&mut self, [c0, c1, c2, c3]: [f64; 4], count: usize) {
        if count == 3 {
            let denominator = c0 - 2.0 * c1 + c2;
            if denominator != 0.0 {
                self.push((c0 - c1) / denominator);
            }
            return;
        }
        if count != 4 {
            return;
        }
        let a = (c3 - c2) - 2.0 * (c2 - c1) + (c1 - c0);
        let b = 2.0 * ((c2 - c1) - (c1 - c0));
        let c = c1 - c0;
        if a == 0.0 {
            if b != 0.0 {
                self.push(-c / b);
            }
            return;
        }
        let discriminant = b * b - 4.0 * a * c;
        if discriminant <= 0.0 {
            return;
        }
        let root = discriminant.sqrt();
        let q = -0.5 * (b + if b < 0.0 { -root } else { root });
        self.push(q / a);
        if q != 0.0 {
            self.push(c / q);
        }
    }
    fn ordered(&mut self) -> &[f64] {
        for index in 1..self.len {
            let value = self.values[index];
            let mut slot = index;
            while slot > 0 && self.values[slot - 1] > value {
                self.values[slot] = self.values[slot - 1];
                slot -= 1;
            }
            self.values[slot] = value;
        }
        &self.values[..self.len]
    }
}

fn cut(controls: &mut [Point64; 4], count: usize, t: f64) -> [Point64; 4] {
    let [p0, p1, p2, p3] = *controls;
    let a = p0.lerp(p1, t);
    let b = p1.lerp(p2, t);
    if count == 3 {
        let middle = a.lerp(b, t);
        *controls = [middle, b, p2, Point64::default()];
        return [p0, a, middle, Point64::default()];
    }
    let c = p2.lerp(p3, t);
    let ab = a.lerp(b, t);
    let bc = b.lerp(c, t);
    let middle = ab.lerp(bc, t);
    *controls = [middle, bc, c, p3];
    [p0, a, ab, middle]
}
fn append_piece(
    pieces: &mut Vec<Piece>,
    controls: [Point64; 4],
    count: usize,
    side: f64,
) -> Result<(), FontError> {
    let delta = controls[count - 1].subtract(controls[0]);
    if delta.x == 0.0 && delta.y == 0.0 {
        return Ok(());
    }
    pieces.try_reserve(1).map_err(|_| FontError::Capacity)?;
    pieces.push(Piece {
        controls,
        count,
        normal: [sign(delta.y * side), sign(-delta.x * side)],
        start: [0; 2],
        end: [0; 2],
    });
    Ok(())
}
fn append_pieces(
    pieces: &mut Vec<Piece>,
    segment: &PathSegment,
    side: f64,
) -> Result<(), FontError> {
    let count = control_count(segment.kind);
    let mut controls = [Point64::default(); 4];
    for (out, point) in controls[..count].iter_mut().zip(control_points(segment)) {
        *out = point.into();
    }
    let mut turns = Turns::default();
    turns.append_axis(controls.map(|p| p.x), count);
    turns.append_axis(controls.map(|p| p.y), count);
    let mut done = 0.0;
    for &t in turns.ordered() {
        if t - done < 1e-6 {
            continue;
        }
        let head = cut(&mut controls, count, (t - done) / (1.0 - done));
        append_piece(pieces, head, count, side)?;
        done = t;
    }
    append_piece(pieces, controls, count, side)
}
fn resolve_ends(pieces: &mut [Piece]) {
    let mut before = [0; 2];
    for _ in 0..2 {
        for piece in pieces.iter_mut() {
            for (axis, previous) in before.iter_mut().enumerate() {
                if piece.normal[axis] != 0 {
                    *previous = piece.normal[axis];
                }
                piece.start[axis] = *previous;
            }
        }
    }
    let mut after = [0; 2];
    for _ in 0..2 {
        for piece in pieces.iter_mut().rev() {
            for (axis, next) in after.iter_mut().enumerate() {
                if piece.normal[axis] != 0 {
                    *next = piece.normal[axis];
                }
                piece.end[axis] = *next;
            }
        }
    }
}

fn append_line(output: &mut Vec<PathSegment>, from: Point64, to: Point64) {
    let (p0, p1) = (from.to_point(), to.to_point());
    if p0 != p1 {
        output.push(PathSegment {
            kind: PATH_SEGMENT_LINE,
            p0,
            p1,
            ..Default::default()
        });
    }
}
fn append_moved(output: &mut Vec<PathSegment>, piece: &Piece, growth: OutlineGrowth) {
    let start = growth.corner(piece.start);
    let end = growth.corner(piece.end);
    if piece.count == 2 || start.x != end.x || start.y != end.y {
        append_line(output, piece.first().add(start), piece.last().add(end));
        return;
    }
    let cubic = piece.count == 4;
    output.push(PathSegment {
        kind: if cubic {
            PATH_SEGMENT_CUBIC
        } else {
            PATH_SEGMENT_QUADRATIC
        },
        p0: piece.controls[0].add(start).to_point(),
        p1: piece.controls[1].add(start).to_point(),
        p2: piece.controls[2].add(start).to_point(),
        p3: if cubic {
            piece.controls[3].add(start).to_point()
        } else {
            Point::default()
        },
        ..Default::default()
    });
}
fn append_joint(output: &mut Vec<PathSegment>, from: &Piece, to: &Piece, growth: OutlineGrowth) {
    let joint = from.last();
    let a = joint.add(growth.corner(from.end));
    let b = joint.add(growth.corner(to.start));
    let [x, y] = from.end;
    if x != to.start[0] && y != to.start[1] && x != 0 && y != 0 {
        let incoming = from.tangent(true);
        let outgoing = to.tangent(false);
        let turn = incoming.x * outgoing.y - incoming.y * outgoing.x;
        let between = if turn >= 0.0 { [-y, x] } else { [y, -x] };
        let middle = joint.add(growth.corner(between));
        append_line(output, a, middle);
        append_line(output, middle, b);
    } else {
        append_line(output, a, b);
    }
}
fn embolden_contour(
    contour: &[PathSegment],
    side: f64,
    growth: OutlineGrowth,
    pieces: &mut Vec<Piece>,
    destination: &mut Vec<PathSegment>,
) -> Result<(), FontError> {
    pieces.clear();
    for segment in contour {
        append_pieces(pieces, segment, side)?;
    }
    if pieces.is_empty() {
        return Ok(());
    }
    resolve_ends(pieces);
    let closed = end_of(&contour[contour.len() - 1]) == contour[0].p0;
    let first = destination.len();
    for (index, piece) in pieces.iter().enumerate() {
        destination
            .try_reserve(3)
            .map_err(|_| FontError::Capacity)?;
        append_moved(destination, piece, growth);
        if let Some(next) = pieces
            .get(index + 1)
            .or_else(|| if closed { pieces.first() } else { None })
        {
            append_joint(destination, piece, next, growth);
        }
    }
    if closed && destination.len() > first {
        let p0 = destination[first].p0;
        let last = destination
            .last_mut()
            .expect("closed contour produced at least one segment");
        match last.kind {
            PATH_SEGMENT_LINE => last.p1 = p0,
            PATH_SEGMENT_QUADRATIC => last.p2 = p0,
            _ => last.p3 = p0,
        }
    }
    Ok(())
}
