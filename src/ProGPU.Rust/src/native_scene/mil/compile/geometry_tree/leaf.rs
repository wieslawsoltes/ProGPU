//! Original fixed and retained fill leaves in their actual composed geometry frame.
use super::*;
use crate::native_scene::mil::path_geometry::{
    MilPathGeometry, fill_segment_bounds, transform_fill_arc,
};

#[derive(Clone, Copy)]
pub(super) enum Source<'a> {
    Group(Group<'a>),
    Combined(Combined),
    Path(&'a MilPathGeometry),
    Fixed(MilCommandView<'a>),
}

#[derive(Clone, Copy)]
pub(super) struct Group<'a> {
    pub(super) transform: u32,
    pub(super) fill_rule: u32,
    children: &'a [u8],
}

impl Group<'_> {
    pub(super) fn children(self) -> impl ExactSizeIterator<Item = u32> {
        self.children
            .chunks_exact(4)
            .map(|value| u32::from_le_bytes([value[0], value[1], value[2], value[3]]))
    }
}

#[derive(Clone, Copy)]
pub(super) struct Combined {
    pub(super) transform: u32,
    pub(super) mode: u32,
    pub(super) operands: [u32; 2],
}

pub(super) fn source(graph: &ResourceGraph, handle: u32) -> Result<Source<'_>> {
    let kind = graph
        .resources
        .get(&handle)
        .ok_or(MilStatus::InvalidHandle)?
        .kind;
    if kind == TYPE_PATH_GEOMETRY {
        return Ok(Source::Path(graph.path_geometry(handle)?.as_ref()));
    }
    let view = graph.typed_record(handle, is_geometry)?.view();
    match view.kind {
        MilCommand::GeometryGroup => Ok(Source::Group(Group {
            transform: view.word(8)?,
            fill_rule: if view.word(12)? == 0 {
                FILL_RULE_EVEN_ODD
            } else {
                FILL_RULE_NON_ZERO
            },
            children: &view.packet[view.kind.fixed_header_size()..],
        })),
        MilCommand::CombinedGeometry => Ok(Source::Combined(Combined {
            transform: view.word(8)?,
            mode: view.word(12)?,
            operands: [view.word(16)?, view.word(20)?],
        })),
        MilCommand::LineGeometry | MilCommand::RectangleGeometry | MilCommand::EllipseGeometry => {
            Ok(Source::Fixed(view))
        }
        _ => Err(MilStatus::UnsupportedCommand),
    }
}

#[derive(Clone, Copy)]
pub(super) enum Fixed {
    Line {
        points: [[f64; 2]; 2],
        transform: u32,
    },
    Rectangle {
        rectangle: [f64; 4],
        radii: [f64; 2],
        transform: u32,
    },
    Ellipse {
        center: [f64; 2],
        radii: [f64; 2],
        transform: u32,
    },
}

impl Fixed {
    pub(super) fn resolve(graph: &ResourceGraph, view: MilCommandView<'_>) -> Result<Self> {
        use MilCommand::*;
        let value = match view.kind {
            LineGeometry => {
                let first = graph.animated_point(view.doubles(8)?, view.word(44)?)?;
                let second = graph.animated_point(view.doubles(24)?, view.word(48)?)?;
                if !finite_f32(&first) || !finite_f32(&second) {
                    return Err(MilStatus::InvalidGraph);
                }
                Self::Line {
                    points: [first, second],
                    transform: view.word(40)?,
                }
            }
            RectangleGeometry => {
                let radii = [
                    graph.animated_double(view.double(8)?, view.word(60)?)?,
                    graph.animated_double(view.double(16)?, view.word(64)?)?,
                ];
                let rectangle = graph.animated_rect(view.doubles(24)?, view.word(68)?)?;
                if !finite_f32(&rectangle)
                    || rectangle[2] < 0.0
                    || rectangle[3] < 0.0
                    || !valid_radii(radii)
                {
                    return Err(MilStatus::InvalidGraph);
                }
                Self::Rectangle {
                    rectangle,
                    radii,
                    transform: view.word(56)?,
                }
            }
            EllipseGeometry => {
                let radii = [
                    graph.animated_double(view.double(8)?, view.word(44)?)?,
                    graph.animated_double(view.double(16)?, view.word(48)?)?,
                ];
                let center = graph.animated_point(view.doubles(24)?, view.word(52)?)?;
                if !finite_f32(&center) || !valid_radii(radii) {
                    return Err(MilStatus::InvalidGraph);
                }
                Self::Ellipse {
                    center,
                    radii,
                    transform: view.word(40)?,
                }
            }
            _ => return Err(MilStatus::UnsupportedCommand),
        };
        Ok(value)
    }

    pub(super) fn transform(self) -> u32 {
        match self {
            Self::Line { transform, .. }
            | Self::Rectangle { transform, .. }
            | Self::Ellipse { transform, .. } => transform,
        }
    }

    fn fill(self, transform: Affine, out: &mut Vec<wire::PathSegment>) -> Result<()> {
        match self {
            Self::Line { .. } => Ok(()),
            Self::Rectangle {
                rectangle, radii, ..
            } => {
                let mut geometry = FixedContour {
                    segments: out,
                    transform,
                };
                geometry.rectangle(rectangle, radii)
            }
            Self::Ellipse { center, radii, .. } => {
                if radii[0] == 0.0 || radii[1] == 0.0 {
                    return Ok(());
                }
                let mut geometry = FixedContour {
                    segments: out,
                    transform,
                };
                geometry.ellipse(center, radii)
            }
        }
    }
}

pub(super) fn append(
    graph: &ResourceGraph,
    source: Source<'_>,
    parent: Affine,
    per_point_guidelines: bool,
    segments: &mut Vec<wire::PathSegment>,
) -> Result<Leaf> {
    let start = segments.len();
    let mut result = Leaf::new(start, FILL_RULE_NON_ZERO);
    match source {
        Source::Path(path) => {
            if !path.has_fill() {
                return Ok(result);
            }
            let source = path.fill_segments(per_point_guidelines)?;
            let transform = composed(graph, path.transform_handle(), parent)?;
            if zero_area(transform) {
                return Ok(result);
            }
            reserve(segments, source.len())?;
            if transform == Affine::default() {
                segments.extend_from_slice(source);
            } else {
                for &segment in source {
                    segments.push(transform_segment(segment, transform)?);
                }
            }
            result.fill_rule = path.fill_rule();
            result.bounds = fill_segment_bounds(&segments[start..]).map(Bounds::from_rect);
            if result.bounds.is_none() {
                segments.truncate(start);
            }
        }
        Source::Fixed(view) => {
            let fixed = Fixed::resolve(graph, view)?;
            if matches!(fixed, Fixed::Line { .. }) {
                return Ok(result);
            }
            let transform = composed(graph, fixed.transform(), parent)?;
            if zero_area(transform) {
                return Ok(result);
            }
            fixed.fill(transform, segments)?;
            // Fixed shapes and retained curves share the actual curve-extrema frame.
            if segments.len() > start {
                result.bounds = Some(
                    fill_segment_bounds(&segments[start..])
                        .map(Bounds::from_rect)
                        .ok_or(MilStatus::InvalidGraph)?,
                );
            }
        }
        _ => return Err(MilStatus::UnsupportedCommand),
    }
    result.segment_count = segments.len() - start;
    Ok(result)
}

pub(super) fn append_rectangle(
    rectangle: [f64; 4],
    transform: Affine,
    segments: &mut Vec<wire::PathSegment>,
) -> Result<Leaf> {
    let start = segments.len();
    let mut result = Leaf::new(start, FILL_RULE_NON_ZERO);
    if rectangle[2] <= 0.0 || rectangle[3] <= 0.0 || zero_area(transform) {
        return Ok(result);
    }
    let mut geometry = FixedContour {
        segments,
        transform,
    };
    geometry.rectangle(rectangle, [0.0; 2])?;
    result.bounds = Some(
        fill_segment_bounds(&segments[start..])
            .map(Bounds::from_rect)
            .ok_or(MilStatus::InvalidGraph)?,
    );
    result.segment_count = segments.len() - start;
    Ok(result)
}

fn valid_radii(radii: [f64; 2]) -> bool {
    finite_f32(&radii) && radii.into_iter().all(|radius| radius >= 0.0)
}

fn transform_segment(
    mut segment: wire::PathSegment,
    transform: Affine,
) -> Result<wire::PathSegment> {
    if segment.kind == PATH_SEGMENT_ARC {
        return transform_fill_arc(segment, transform.0).ok_or(MilStatus::UnsupportedCommand);
    }
    segment.p0 = mapped(segment.p0, transform)?;
    segment.p1 = mapped(segment.p1, transform)?;
    if matches!(segment.kind, PATH_SEGMENT_QUADRATIC | PATH_SEGMENT_CUBIC) {
        segment.p2 = mapped(segment.p2, transform)?;
    }
    if segment.kind == PATH_SEGMENT_CUBIC {
        segment.p3 = mapped(segment.p3, transform)?;
    }
    Ok(segment)
}

fn mapped(point: wire::Point, transform: Affine) -> Result<wire::Point> {
    map_point([point.x.into(), point.y.into()], transform)
}

fn map_point(point: [f64; 2], transform: Affine) -> Result<wire::Point> {
    let [x, y] = transform.map(point);
    if !finite_f32(&[x, y]) {
        return Err(MilStatus::InvalidGraph);
    }
    Ok(wire::Point {
        x: x as f32,
        y: y as f32,
    })
}

fn point([x, y]: [f64; 2]) -> wire::Point {
    wire::Point {
        x: x as f32,
        y: y as f32,
    }
}

struct FixedContour<'a> {
    segments: &'a mut Vec<wire::PathSegment>,
    transform: Affine,
}

impl FixedContour<'_> {
    fn line(&mut self, from: [f64; 2], to: [f64; 2]) -> Result<()> {
        self.segments.push(wire::PathSegment {
            kind: PATH_SEGMENT_LINE,
            p0: map_point(from, self.transform)?,
            p1: map_point(to, self.transform)?,
            ..Default::default()
        });
        Ok(())
    }

    fn arc(
        &mut self,
        from: [f64; 2],
        to: [f64; 2],
        center: [f64; 2],
        radii: [f64; 2],
        angle: f32,
    ) -> Result<()> {
        let source = wire::PathSegment {
            kind: PATH_SEGMENT_ARC,
            p0: point(from),
            p1: point(to),
            p2: point(center),
            p3: point(radii),
            pad0: angle.to_bits(),
            pad1: (std::f32::consts::PI * 0.5).to_bits(),
            ..Default::default()
        };
        let mapped = transform_fill_arc(source, self.transform.0).ok_or(MilStatus::InvalidGraph)?;
        self.segments.push(mapped);
        Ok(())
    }

    fn ellipse(&mut self, [x, y]: [f64; 2], [rx, ry]: [f64; 2]) -> Result<()> {
        use std::f32::consts::{FRAC_PI_2, PI};
        reserve(self.segments, 4)?;
        let [left, right, top, bottom] = [x - rx, x + rx, y - ry, y + ry];
        let center = [x, y];
        let radii = [rx, ry];
        self.arc([right, y], [x, bottom], center, radii, 0.0)?;
        self.arc([x, bottom], [left, y], center, radii, FRAC_PI_2)?;
        self.arc([left, y], [x, top], center, radii, PI)?;
        self.arc([x, top], [right, y], center, radii, PI + FRAC_PI_2)
    }

    fn rectangle(
        &mut self,
        [left, top, width, height]: [f64; 4],
        [rx, ry]: [f64; 2],
    ) -> Result<()> {
        use std::f32::consts::{FRAC_PI_2, PI};
        let (right, bottom) = (left + width, top + height);
        let [rx, ry] = [rx.min(width * 0.5), ry.min(height * 0.5)];
        if rx == 0.0 || ry == 0.0 {
            reserve(self.segments, 4)?;
            self.line([left, top], [right, top])?;
            self.line([right, top], [right, bottom])?;
            self.line([right, bottom], [left, bottom])?;
            return self.line([left, bottom], [left, top]);
        }
        reserve(self.segments, 8)?;
        let [inner_left, inner_right, inner_top, inner_bottom] =
            [left + rx, right - rx, top + ry, bottom - ry];
        let radii = [rx, ry];
        self.arc(
            [left, inner_top],
            [inner_left, top],
            [inner_left, inner_top],
            radii,
            PI,
        )?;
        self.line([inner_left, top], [inner_right, top])?;
        self.arc(
            [inner_right, top],
            [right, inner_top],
            [inner_right, inner_top],
            radii,
            PI + FRAC_PI_2,
        )?;
        self.line([right, inner_top], [right, inner_bottom])?;
        self.arc(
            [right, inner_bottom],
            [inner_right, bottom],
            [inner_right, inner_bottom],
            radii,
            0.0,
        )?;
        self.line([inner_right, bottom], [inner_left, bottom])?;
        self.arc(
            [inner_left, bottom],
            [left, inner_bottom],
            [inner_left, inner_bottom],
            radii,
            FRAC_PI_2,
        )?;
        self.line([left, inner_bottom], [left, inner_top])
    }
}
