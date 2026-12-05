//! Neutral arrangement of interacting contours and normalized operands.
use super::boundary::{Boundary, PARAMETER_TOLERANCE, Parameters, parameters};
use super::polygon::{self, EdgeCandidates, Relation, Segment, cross, direction, dot};
use super::{Combination, E, FillRule, Point, append, delta};

#[derive(Clone, Copy)]
pub(super) struct Input<'a> {
    pub(super) points: &'a [Point],
    pub(super) contribution: i8,
    pub(super) second_operand: bool,
}

struct Prepared<'a> {
    input: Input<'a>,
    candidates: EdgeCandidates,
    parameters: Vec<Parameters>,
    scale: f64,
    interior_left: bool,
}

pub(super) struct Arrangement<'a> {
    contours: Vec<Prepared<'a>>,
    scale: f64,
}

impl<'a> Arrangement<'a> {
    pub(super) fn new(inputs: impl ExactSizeIterator<Item = Input<'a>>) -> Result<Self, E> {
        if inputs.len() < 2 {
            return Err(E::InvalidArgument);
        }
        let mut contours = Vec::new();
        contours
            .try_reserve_exact(inputs.len())
            .map_err(|_| E::OutOfMemory)?;
        let mut scale = 1.0f64;
        for input in inputs {
            let area = polygon::area(input.points);
            if !area.is_finite() || area == 0.0 {
                return Err(E::InvalidArgument);
            }
            let contour_scale = polygon::scale(input.points);
            contours.push(Prepared {
                input,
                candidates: EdgeCandidates::new(input.points)?,
                parameters: parameters(input.points.len())?,
                scale: contour_scale,
                interior_left: area > 0.0,
            });
            scale = scale.max(contour_scale);
        }
        for i in 0..contours.len() {
            for j in i + 1..contours.len() {
                let (earlier, later) = contours.split_at_mut(j);
                populate_pair(&mut earlier[i], &mut later[0])?;
            }
        }
        for contour in &mut contours {
            for parameters in &mut contour.parameters {
                parameters.sort();
            }
        }
        Ok(Self { contours, scale })
    }

    pub(super) fn contours(
        &self,
        fill: FillRule,
        combination: Option<(Combination, bool)>,
    ) -> Result<Vec<Vec<Point>>, E> {
        let mut boundary = Boundary::default();
        let mut budget = 0;
        for (index, contour) in self.contours.iter().enumerate() {
            for (edge_index, edge) in polygon::edges(contour.input.points) {
                for (first, last) in contour.parameters[edge_index].pairs() {
                    let start = polygon::interpolate(edge, first);
                    let end = polygon::interpolate(edge, last);
                    if polygon::same(start, end, polygon::tolerance(self.scale, start)) {
                        continue;
                    }
                    let segment = [start, end];
                    let midpoint = polygon::interpolate(edge, (first + last) * 0.5);
                    let [left, right] = self.sides(index, segment, midpoint)?;
                    let (left, right) = if let Some((mode, reverse)) = combination {
                        (
                            mode.inside(left.operands, reverse),
                            mode.inside(right.operands, reverse),
                        )
                    } else {
                        (
                            fill.inside(left.alternate, left.winding),
                            fill.inside(right.alternate, right.winding),
                        )
                    };
                    if left != right {
                        let edge = if left { segment } else { [end, start] };
                        boundary.append(edge, self.scale, &mut budget)?;
                    }
                }
            }
        }
        boundary.trace(self.scale)
    }

    pub(super) fn operand_empty(&self, mode: Combination, reverse: bool) -> Result<bool, E> {
        self.contours(FillRule::EvenOdd, Some((mode, reverse)))
            .map(|contours| contours.is_empty())
    }

    fn sides(&self, source: usize, edge: Segment, midpoint: Point) -> Result<[Sample; 2], E> {
        let mut side = [Sample::default(); 2];
        for (index, contour) in self.contours.iter().enumerate() {
            let [inside_left, inside_right] = if index == source {
                [contour.interior_left, !contour.interior_left]
            } else {
                other_sides(contour, edge, midpoint)?
            };
            for (sample, inside) in side.iter_mut().zip([inside_left, inside_right]) {
                if inside {
                    sample.alternate = !sample.alternate;
                    sample.winding += i64::from(contour.input.contribution);
                    let operand = usize::from(contour.input.second_operand);
                    sample.operands[operand] = !sample.operands[operand];
                }
            }
        }
        Ok(side)
    }
}

#[derive(Clone, Copy, Default)]
struct Sample {
    alternate: bool,
    winding: i64,
    operands: [bool; 2],
}

fn populate_pair(first: &mut Prepared<'_>, second: &mut Prepared<'_>) -> Result<(), E> {
    for (first_index, left) in polygon::edges(first.input.points) {
        let left_direction = direction(left);
        for second_index in second.candidates.overlapping(left) {
            let right = polygon::at(second.input.points, second_index);
            let right_direction = direction(right);
            let offset = delta(right[0], left[0]);
            let denominator = cross(left_direction, right_direction);
            let first_parameters = &mut first.parameters[first_index];
            let second_parameters = &mut second.parameters[second_index];
            if denominator == 0.0 {
                if cross(offset, left_direction) == 0.0 {
                    add_collinear(
                        left,
                        right,
                        left_direction,
                        first_parameters,
                        second_parameters,
                    )?;
                }
            } else {
                let a = cross(offset, right_direction) / denominator;
                let b = cross(offset, left_direction) / denominator;
                let range = -PARAMETER_TOLERANCE..=1.0 + PARAMETER_TOLERANCE;
                if range.contains(&a) && range.contains(&b) {
                    first_parameters.add(a)?;
                    second_parameters.add(b)?;
                }
            }
        }
    }
    Ok(())
}

fn add_collinear(
    first: Segment,
    second: Segment,
    direction: [f64; 2],
    first_parameters: &mut Parameters,
    second_parameters: &mut Parameters,
) -> Result<(), E> {
    let axis = polygon::axis(direction);
    if polygon::collinear_overlap(first, second, axis) <= 0.0 {
        return Ok(());
    }
    let [a, b] = first.map(|point| polygon::coordinate(point, axis));
    let [c, d] = second.map(|point| polygon::coordinate(point, axis));
    let range = -PARAMETER_TOLERANCE..=1.0 + PARAMETER_TOLERANCE;
    for parameter in [(c - a) / (b - a), (d - a) / (b - a)] {
        if range.contains(&parameter) {
            first_parameters.add(parameter)?;
        }
    }
    for parameter in [(a - c) / (d - c), (b - c) / (d - c)] {
        if range.contains(&parameter) {
            second_parameters.add(parameter)?;
        }
    }
    Ok(())
}

fn other_sides(contour: &Prepared<'_>, source: Segment, midpoint: Point) -> Result<[bool; 2], E> {
    let points = contour.input.points;
    let relation = polygon::classify(points, midpoint, contour.scale);
    if relation != Relation::Boundary {
        return Ok([relation == Relation::Inside; 2]);
    }
    let source_direction = direction(source);
    let tolerance = polygon::tolerance(contour.scale, midpoint);
    for (_, edge) in polygon::edges(points) {
        let [x, y] = direction(edge);
        let limit = tolerance * 1.0f64.max(x.hypot(y));
        if polygon::triangle(edge, midpoint).abs() > limit {
            continue;
        }
        let projection = dot(delta(midpoint, edge[0]), [x, y]);
        if projection < -limit || projection > x * x + y * y + limit {
            continue;
        }
        let direction_dot = dot(source_direction, [x, y]);
        if direction_dot != 0.0 {
            let left = direction_dot > 0.0;
            return Ok([left, !left]);
        }
    }
    Err(E::Unsupported)
}

pub(super) fn operand_inputs<'a>(
    first: &'a [Vec<Point>],
    second: &'a [Vec<Point>],
) -> Result<Vec<Input<'a>>, E> {
    let mut inputs = Vec::new();
    inputs
        .try_reserve_exact(first.len() + second.len())
        .map_err(|_| E::OutOfMemory)?;
    for (contours, operand) in [(first, false), (second, true)] {
        for points in contours {
            append(
                &mut inputs,
                Input {
                    points,
                    contribution: 1,
                    second_operand: operand,
                },
            )?;
        }
    }
    Ok(inputs)
}
