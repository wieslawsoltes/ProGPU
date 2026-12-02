//! CPU-neutral filled outlines, boolean operations and whole-coverage relations.
use super::{
    Affine2d, E, GeometryQueryFigure, NativeGeometryPath, PathSegment, Point, World, append,
    flatten,
};
use crate::native_geometry::{GEOMETRY_LIMIT, NativeRecordedPath};
use crate::native_scene::wire::constants::{
    FILL_RULE_EVEN_ODD, FILL_RULE_NON_ZERO, GEOMETRY_RELATION_CONTAINS, GEOMETRY_RELATION_DISJOINT,
    GEOMETRY_RELATION_IS_CONTAINED, GEOMETRY_RELATION_OVERLAP,
};

mod boundary;
mod interacting;
mod self_crossing;
mod tessellation;

use super::polygon::{self, EdgeCandidates, Relation};
use flatten::delta;
use interacting::{Arrangement, Input};
use self_crossing::Crossings;

#[derive(Clone, Copy, PartialEq, Eq)]
enum FillRule {
    Nonzero,
    EvenOdd,
}
impl FillRule {
    fn new(raw: u32) -> Result<Self, E> {
        match raw {
            FILL_RULE_NON_ZERO => Ok(Self::Nonzero),
            FILL_RULE_EVEN_ODD => Ok(Self::EvenOdd),
            _ => Err(E::InvalidArgument),
        }
    }

    fn inside(self, alternate: bool, winding: i64) -> bool {
        match self {
            Self::EvenOdd => alternate,
            Self::Nonzero => winding != 0,
        }
    }
}

#[derive(Clone, Copy)]
pub(super) enum Combination {
    Union,
    Intersect,
    Xor,
    Exclude,
}
impl Combination {
    pub(super) fn new(raw: u32) -> Result<Self, E> {
        match raw {
            0 => Ok(Self::Union),
            1 => Ok(Self::Intersect),
            2 => Ok(Self::Xor),
            3 => Ok(Self::Exclude),
            _ => Err(E::InvalidArgument),
        }
    }

    pub(super) fn inside(self, [a, b]: [bool; 2], reverse: bool) -> bool {
        let (a, b) = if reverse { (b, a) } else { (a, b) };
        match self {
            Self::Union => a || b,
            Self::Intersect => a && b,
            Self::Xor => a != b,
            Self::Exclude => a && !b,
        }
    }
}

/// Relationship of the first filled geometry to the second.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum NativeGeometryRelation {
    /// Empty coverage in either operand, or no shared area or boundary.
    Disjoint = GEOMETRY_RELATION_DISJOINT,
    /// Every point of the first operand is in the second, including equality.
    IsContained = GEOMETRY_RELATION_IS_CONTAINED,
    /// The first operand contains the second operand.
    Contains = GEOMETRY_RELATION_CONTAINS,
    /// The normalized boundaries touch or the filled areas overlap.
    Overlap = GEOMETRY_RELATION_OVERLAP,
}

/// Owned even-odd polygon contours in their original emission order.
#[derive(Clone, Debug)]
pub struct NativeGeometryOutline {
    points: Vec<Point>,
    offsets: Vec<u32>,
}
impl NativeGeometryOutline {
    fn new(contours: Vec<Vec<Point>>) -> Result<Self, E> {
        if contours.len() >= u32::MAX as usize {
            return Err(E::OutOfMemory);
        }
        let mut offsets = Vec::new();
        offsets
            .try_reserve_exact(contours.len() + 1)
            .map_err(|_| E::OutOfMemory)?;
        offsets.push(0);
        let mut total = 0u32;
        for contour in &contours {
            let count = u32::try_from(contour.len()).map_err(|_| E::OutOfMemory)?;
            total = total.checked_add(count).ok_or(E::OutOfMemory)?;
            offsets.push(total);
        }
        let mut points = Vec::new();
        points
            .try_reserve_exact(total as usize)
            .map_err(|_| E::OutOfMemory)?;
        for contour in contours {
            points.extend_from_slice(&contour);
        }
        Ok(Self { points, offsets })
    }

    /// Borrow the immutable point inventory. Each contour closes implicitly.
    pub fn points(&self) -> &[Point] {
        &self.points
    }

    /// Borrow the original point offsets. Empty coverage retains a single zero.
    pub fn contour_offsets(&self) -> &[u32] {
        &self.offsets
    }

    /// Iterate over the complete ordered contour spans.
    pub fn contours(&self) -> impl ExactSizeIterator<Item = &[Point]> + '_ {
        self.offsets
            .windows(2)
            .map(|offset| &self.points[offset[0] as usize..offset[1] as usize])
    }

    /// Original fill rule of normalized and combined outlines.
    pub const fn fill_rule(&self) -> u32 {
        FILL_RULE_EVEN_ODD
    }
}

impl NativeGeometryPath {
    /// Normalize transformed filled figures to the neutral even-odd outline.
    pub fn fill_outline(
        &self,
        fill_rule: u32,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<NativeGeometryOutline, E> {
        let fill = FillRule::new(fill_rule)?;
        NativeGeometryOutline::new(outline(self, fill, tolerance, World::new(world)?)?)
    }

    /// Measure the signed normalized outline in the requested world coordinates.
    pub fn fill_area(
        &self,
        fill_rule: u32,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<f32, E> {
        let fill = FillRule::new(fill_rule)?;
        let contours = outline(self, fill, tolerance, World::new(world)?)?;
        let mut twice_area = 0.0;
        for points in contours {
            twice_area += polygon::area(&points);
        }
        let area = twice_area.abs() * 0.5;
        if !area.is_finite() || area > f64::from(f32::MAX) {
            return Err(E::InvalidArgument);
        }
        Ok(area as f32)
    }
}

/// Combine two filled canonical paths in the same coordinate system.
///
/// Modes use original MIL values (union=0, intersect=1, xor=2 and exclude=3).
pub fn geometry_combine(
    first: &[PathSegment],
    first_fill: u32,
    second: &[PathSegment],
    second_fill: u32,
    mode: u32,
    tolerance: f32,
) -> Result<NativeGeometryOutline, E> {
    let mode = Combination::new(mode)?;
    let [first, second] = operands(first, first_fill, second, second_fill, tolerance)?;
    NativeGeometryOutline::new(collect(combine_contours(first, second, mode)?)?)
}

pub(super) fn combine_contours(
    first: Vec<Vec<Point>>,
    second: Vec<Vec<Point>>,
    mode: Combination,
) -> Result<Vec<Vec<Point>>, E> {
    if first.is_empty() || second.is_empty() {
        Ok(match mode {
            Combination::Union | Combination::Xor => {
                if first.is_empty() {
                    second
                } else {
                    first
                }
            }
            Combination::Intersect => Vec::new(),
            Combination::Exclude => first,
        })
    } else {
        let inputs = interacting::operand_inputs(&first, &second)?;
        let arrangement = Arrangement::new(inputs.into_iter())?;
        arrangement.contours(FillRule::EvenOdd, Some((mode, false)))
    }
}

/// Compare the complete normalized filled coverage of two canonical paths.
pub fn geometry_compare_fill(
    first: &[PathSegment],
    first_fill: u32,
    second: &[PathSegment],
    second_fill: u32,
    tolerance: f32,
) -> Result<NativeGeometryRelation, E> {
    let [first, second] = operands(first, first_fill, second, second_fill, tolerance)?;
    if first.is_empty() || second.is_empty() {
        return Ok(NativeGeometryRelation::Disjoint);
    }
    compare_contours(&first, &second)
}

pub(super) fn compare_contours(
    first: &[Vec<Point>],
    second: &[Vec<Point>],
) -> Result<NativeGeometryRelation, E> {
    let inputs = interacting::operand_inputs(first, second)?;
    let arrangement = Arrangement::new(inputs.into_iter())?;
    let first_minus_second_empty = arrangement.operand_empty(Combination::Exclude, false)?;
    let second_minus_first_empty = arrangement.operand_empty(Combination::Exclude, true)?;
    if first_minus_second_empty {
        return Ok(NativeGeometryRelation::IsContained);
    }
    if second_minus_first_empty {
        return Ok(NativeGeometryRelation::Contains);
    }
    if polygon::boundaries_contact(first, second)?
        || !arrangement.operand_empty(Combination::Intersect, false)?
    {
        return Ok(NativeGeometryRelation::Overlap);
    }
    Ok(NativeGeometryRelation::Disjoint)
}

pub(super) fn outline_recorded(
    path: &NativeRecordedPath,
    tolerance: f32,
    world: Option<Affine2d>,
) -> Result<Vec<Vec<Point>>, E> {
    outline_raw(
        path.geometry(),
        FillRule::new(path.fill_mode().fill_rule())?,
        tolerance,
        World::new(world)?,
    )
}

pub(super) fn combine_recorded(
    first: &NativeRecordedPath,
    second: &NativeRecordedPath,
    mode: u32,
    tolerance: f32,
    second_transform: Option<Affine2d>,
) -> Result<Vec<Vec<Point>>, E> {
    let mode = Combination::new(mode)?;
    let [first, second] = recorded_operands(first, second, tolerance, second_transform)?;
    combine_contours(first, second, mode)
}

pub(super) fn compare_recorded(
    first: &NativeRecordedPath,
    second: &NativeRecordedPath,
    tolerance: f32,
    second_transform: Option<Affine2d>,
) -> Result<NativeGeometryRelation, E> {
    let [first, second] = recorded_operands(first, second, tolerance, second_transform)?;
    if first.is_empty() || second.is_empty() {
        return Err(E::Unsupported);
    }
    compare_contours(&first, &second)
}

fn recorded_operands(
    first: &NativeRecordedPath,
    second: &NativeRecordedPath,
    tolerance: f32,
    second_transform: Option<Affine2d>,
) -> Result<[Vec<Vec<Point>>; 2], E> {
    let world = World::new(second_transform)?;
    Ok([
        outline(
            first.geometry(),
            FillRule::new(first.fill_mode().fill_rule())?,
            tolerance,
            World::new(None)?,
        )?,
        outline(
            second.geometry(),
            FillRule::new(second.fill_mode().fill_rule())?,
            tolerance,
            world,
        )?,
    ])
}

fn operands(
    first: &[PathSegment],
    first_fill: u32,
    second: &[PathSegment],
    second_fill: u32,
    tolerance: f32,
) -> Result<[Vec<Vec<Point>>; 2], E> {
    if first.len() > GEOMETRY_LIMIT || second.len() > GEOMETRY_LIMIT {
        return Err(E::InvalidArgument);
    }
    validate_tolerance(tolerance)?;
    let first_fill = FillRule::new(first_fill)?;
    let second_fill = FillRule::new(second_fill)?;
    let first = NativeGeometryPath::record_fill(first)?;
    let second = NativeGeometryPath::record_fill(second)?;
    let world = World::new(None)?;
    Ok([
        outline(&first, first_fill, tolerance, world)?,
        outline(&second, second_fill, tolerance, world)?,
    ])
}

fn validate_tolerance(tolerance: f32) -> Result<(), E> {
    if !tolerance.is_finite() || tolerance <= 0.0 {
        return Err(E::InvalidArgument);
    }
    Ok(())
}

#[derive(Debug)]
struct Contour {
    points: Vec<Point>,
    contribution: i8,
    scale: f64,
}

fn outline(
    path: &NativeGeometryPath,
    fill: FillRule,
    tolerance: f32,
    world: World,
) -> Result<Vec<Vec<Point>>, E> {
    collect(outline_raw(path, fill, tolerance, world)?)
}

fn outline_raw(
    path: &NativeGeometryPath,
    fill: FillRule,
    tolerance: f32,
    world: World,
) -> Result<Vec<Vec<Point>>, E> {
    validate_tolerance(tolerance)?;
    let source = flatten_figures(path, world, tolerance)?;
    let mut contours = Vec::new();
    contours
        .try_reserve(source.len() + 1)
        .map_err(|_| E::OutOfMemory)?;
    let mut layered = false;
    for mut points in source {
        polygon::drop_closure(&mut points);
        points.dedup();
        if points.len() < 3 {
            continue;
        }
        let candidates = EdgeCandidates::new(&points)?;
        match self_crossing::crossings(&points, &candidates)? {
            Crossings::None => append_contour(&mut contours, points, 0)?,
            Crossings::Single {
                first,
                second,
                point,
            } => {
                let left = lobe(point, &points[first + 1..=second], &[])?;
                let right = lobe(point, &points[second + 1..], &points[..=first])?;
                append_contour(&mut contours, left, 0)?;
                append_contour(&mut contours, right, 0)?;
            }
            Crossings::Multiple => {
                let resolved = self_crossing::normalize(&points, &candidates, fill)?;
                layered = fill == FillRule::Nonzero;
                for (points, contribution) in resolved {
                    append_contour(&mut contours, points, contribution)?;
                }
            }
        }
    }
    if layered || has_interaction(&mut contours)? {
        let inputs = contours.iter().map(|contour| Input {
            points: &contour.points,
            contribution: contour.contribution,
            second_operand: false,
        });
        Arrangement::new(inputs)?.contours(fill, None)
    } else {
        remove_nested(&mut contours, fill);
        let mut normalized = Vec::new();
        normalized
            .try_reserve_exact(contours.len())
            .map_err(|_| E::OutOfMemory)?;
        normalized.extend(contours.into_iter().map(|c| c.points));
        Ok(normalized)
    }
}

fn flatten_figures(
    path: &NativeGeometryPath,
    world: World,
    tolerance: f32,
) -> Result<Vec<Vec<Point>>, E> {
    let tolerance_sq = f64::from(tolerance) * f64::from(tolerance);
    let mut result = Vec::new();
    result
        .try_reserve_exact(path.figures.len())
        .map_err(|_| E::OutOfMemory)?;
    let mut discontinuity = false;
    for figure in &path.figures {
        let filled = figure.flags & GeometryQueryFigure::FILLED != 0;
        let close = filled || figure.flags & GeometryQueryFigure::CLOSED != 0;
        let mut points = Vec::new();
        flatten::visit_figure(path, figure, world, tolerance_sq, 0.0, close, |edge| {
            if filled && edge.start != edge.end {
                if points.is_empty() {
                    append(&mut points, edge.start)?;
                } else if points.last() != Some(&edge.start) {
                    discontinuity = true;
                }
                polygon::push_point(&mut points, edge.end)?;
            }
            Ok(())
        })?;
        result.push(points);
    }
    if discontinuity {
        return Err(E::Unsupported);
    }
    Ok(result)
}

fn append_contour(
    contours: &mut Vec<Contour>,
    mut points: Vec<Point>,
    contribution: i8,
) -> Result<(), E> {
    let value = polygon::area(&points);
    if !value.is_finite() {
        return Err(E::InvalidArgument);
    }
    if value == 0.0 {
        return Ok(());
    }
    let orientation = if value < 0.0 { -1 } else { 1 };
    if orientation < 0 {
        points.reverse();
    }
    let contribution = if contribution == 0 {
        orientation
    } else {
        contribution
    };
    let scale = polygon::scale(&points);
    append(
        contours,
        Contour {
            points,
            contribution,
            scale,
        },
    )
}

fn lobe(point: Point, first: &[Point], second: &[Point]) -> Result<Vec<Point>, E> {
    let mut points = Vec::new();
    points
        .try_reserve_exact(first.len() + second.len() + 1)
        .map_err(|_| E::OutOfMemory)?;
    points.push(point);
    points.extend_from_slice(first);
    points.extend_from_slice(second);
    Ok(points)
}

fn has_interaction(contours: &mut [Contour]) -> Result<bool, E> {
    for index in 0..contours.len() {
        for other in index + 1..contours.len() {
            let (before, after) = contours.split_at_mut(other);
            let first = &mut before[index];
            let second = &mut after[0];
            let intersects = polygon::edges(&first.points).any(|(_, edge)| {
                let axis = polygon::axis(polygon::direction(edge));
                polygon::edges(&second.points).any(|(_, other)| {
                    polygon::intersects(edge, other)
                        || (polygon::triangle(edge, other[0]) == 0.0
                            && polygon::triangle(edge, other[1]) == 0.0
                            && polygon::collinear_overlap(edge, other, axis) > 0.0)
                })
            });
            if intersects || transfer_contacts(first, second)? || transfer_contacts(second, first)?
            {
                return Ok(true);
            }
        }
    }
    Ok(false)
}

fn transfer_contacts(source: &Contour, target: &mut Contour) -> Result<bool, E> {
    for (index, &point) in source.points.iter().enumerate() {
        if polygon::classify(&target.points, point, target.scale) != Relation::Boundary {
            continue;
        }
        let count = source.points.len();
        let previous = source.points[(index + count - 1) % count];
        let next = source.points[(index + 1) % count];
        if polygon::classify(&target.points, previous, target.scale) == Relation::Inside
            || polygon::classify(&target.points, next, target.scale) == Relation::Inside
        {
            return Ok(true);
        }
        polygon::insert_contact(&mut target.points, point)?;
        target.scale = target.scale.max(polygon::anchor_scale(point));
    }
    Ok(false)
}

fn remove_nested(contours: &mut Vec<Contour>, fill: FillRule) {
    for current in 0..contours.len() {
        let point = contours[current].points[0];
        let mut alternate = false;
        let mut winding = 0;
        for (index, candidate) in contours.iter().enumerate() {
            if index != current
                && polygon::classify(&candidate.points, point, candidate.scale) == Relation::Inside
            {
                alternate = !alternate;
                winding += i64::from(candidate.contribution);
            }
        }
        let contour = &mut contours[current];
        if fill == FillRule::EvenOdd {
            if alternate {
                contour.points.reverse();
            }
        } else {
            let inside = winding + i64::from(contour.contribution);
            if (winding != 0) == (inside != 0) {
                contour.points.clear();
            } else if winding != 0 {
                contour.points.reverse();
            }
        }
    }
    contours.retain(|c| !c.points.is_empty());
}

pub(super) fn collect(mut contours: Vec<Vec<Point>>) -> Result<Vec<Vec<Point>>, E> {
    for contour in &mut contours {
        if contour.len().saturating_sub(1) > u32::MAX as usize {
            return Err(E::OutOfMemory);
        }
        contour.dedup();
        polygon::drop_closure(contour);
        if contour.len() < 3 || contour.iter().copied().any(|point| !super::finite(point)) {
            return Err(E::InvalidArgument);
        }
    }
    Ok(contours)
}
