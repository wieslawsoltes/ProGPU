//! Original MIL gradient ownership, animated brush frames and stop processing.
use super::{compile::Affine, resources::Record, *};
use crate::native_scene::wire::constants::*;
use std::cmp::Ordering;

const TYPE_LINEAR_GRADIENT: u32 = 77;
const TYPE_RADIAL_GRADIENT: u32 = 78;
const SOURCE_STOP_BYTES: usize = 24;

struct Gradient<'a> {
    view: MilCommandView<'a>,
    radial: bool,
    opacity: f64,
    first: [f64; 2],
    second: [f64; 2],
    radii: [f64; 2],
    opacity_animation: u32,
    transform: u32,
    relative_transform: u32,
    interpolation: u32,
    mapping: u32,
    spread: u32,
    point_animations: [u32; 2],
    radius_animations: [u32; 2],
    stop_count: usize,
}

impl Gradient<'_> {
    fn read(view: MilCommandView<'_>) -> Result<Gradient<'_>> {
        let radial = view.kind == MilCommand::RadialGradientBrush;
        let header = view.kind.fixed_header_size();
        let common = if radial { 64 } else { 48 };
        let stop_bytes = view.word(common + 24)? as usize;
        if !stop_bytes.is_multiple_of(SOURCE_STOP_BYTES)
            || view.packet.len().checked_sub(header) != Some(stop_bytes)
        {
            return Err(MilStatus::MalformedBatch);
        }
        Ok(Gradient {
            view,
            radial,
            opacity: view.double(8)?,
            first: view.doubles(16)?,
            second: view.doubles(if radial { 48 } else { 32 })?,
            radii: if radial { view.doubles(32)? } else { [0.0; 2] },
            opacity_animation: view.word(common)?,
            transform: view.word(common + 4)?,
            relative_transform: view.word(common + 8)?,
            interpolation: view.word(common + 12)?,
            mapping: view.word(common + 16)?,
            spread: view.word(common + 20)?,
            point_animations: [
                view.word(common + 28)?,
                view.word(if radial { 104 } else { 80 })?,
            ],
            radius_animations: if radial {
                [view.word(96)?, view.word(100)?]
            } else {
                [0; 2]
            },
            stop_count: stop_bytes / SOURCE_STOP_BYTES,
        })
    }

    fn read_stop(&self, index: usize) -> Result<(f64, [f32; 4])> {
        let offset = self.view.kind.fixed_header_size() + index * SOURCE_STOP_BYTES;
        Ok((self.view.double(offset)?, self.view.floats(offset + 8)?))
    }
}

impl ResourceGraph {
    pub(super) fn apply_gradient(&mut self, view: MilCommandView<'_>) -> Result<bool> {
        let kind = match view.kind {
            MilCommand::LinearGradientBrush => TYPE_LINEAR_GRADIENT,
            MilCommand::RadialGradientBrush => TYPE_RADIAL_GRADIENT,
            _ => return Ok(false),
        };
        let handle = view.word(4)?;
        let source = Gradient::read(view)?;
        self.require(handle, kind)?;
        if !(0.0..=1.0).contains(&source.opacity)
            || !finite_f32(&source.first)
            || !finite_f32(&source.second)
            || !finite_f32(&source.radii)
            || source.interpolation > 1
            || source.mapping > 1
            || source.spread > SCENE_GRADIENT_REPEAT
        {
            return Err(MilStatus::MalformedBatch);
        }
        let mut dependencies = Vec::new();
        dependencies
            .try_reserve(7)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        for dependency in [source.transform, source.relative_transform] {
            self.require_optional(dependency, is_transform)?;
            if dependency != 0 {
                dependencies.push(dependency);
            }
        }
        for (dependency, kind) in [
            (source.opacity_animation, TYPE_DOUBLE),
            (source.point_animations[0], TYPE_POINT),
            (source.point_animations[1], TYPE_POINT),
            (source.radius_animations[0], TYPE_DOUBLE),
            (source.radius_animations[1], TYPE_DOUBLE),
        ] {
            self.require_optional(dependency, |candidate| candidate == kind)?;
            if dependency != 0 {
                dependencies.push(dependency);
            }
        }
        for index in 0..source.stop_count {
            let (position, color) = source.read_stop(index)?;
            if !finite_f32(&[position]) || !color.into_iter().all(f32::is_finite) {
                return Err(MilStatus::MalformedBatch);
            }
        }
        self.update(
            handle,
            Body::Record(Record {
                kind: view.kind,
                bytes: owned(view.packet)?,
                dependencies: dependencies.into(),
            }),
        )?;
        Ok(true)
    }

    pub(super) fn gradient_brush(
        &self,
        handle: u32,
        [x, y, width, height]: [f64; 4],
        transform: [f64; 6],
    ) -> Result<(wire::Brush, Vec<wire::GradientStop>)> {
        let record = self.typed_record(handle, |kind| {
            matches!(kind, TYPE_LINEAR_GRADIENT | TYPE_RADIAL_GRADIENT)
        })?;
        if width <= 0.0 || height <= 0.0 {
            return Err(MilStatus::UnsupportedCommand);
        }
        let source = Gradient::read(record.view())?;
        let opacity = self.animated_double(source.opacity, source.opacity_animation)?;
        if !(0.0..=1.0).contains(&opacity) {
            return Err(MilStatus::InvalidGraph);
        }
        let mut first = self.animated_point(source.first, source.point_animations[0])?;
        let mut second = self.animated_point(source.second, source.point_animations[1])?;
        let mut radii = source.radii;
        if source.radial {
            radii = [
                self.animated_double(radii[0], source.radius_animations[0])?,
                self.animated_double(radii[1], source.radius_animations[1])?,
            ];
        }
        if source.mapping == 1 {
            first = [x + first[0] * width, y + first[1] * height];
            second = [x + second[0] * width, y + second[1] * height];
            radii = [radii[0] * width, radii[1] * height];
        }
        if !finite_f32(&first)
            || !finite_f32(&second)
            || (source.radial
                && (!finite_f32(&radii) || radii[0] < 0.0 || radii[1] < 0.0 || radii == [0.0; 2]))
        {
            return Err(MilStatus::InvalidGraph);
        }
        let mut brush_transform = Affine::default();
        if source.relative_transform != 0 {
            let relative = self.transform(source.relative_transform)?;
            let to_relative =
                Affine([1.0 / width, 0.0, 0.0, 1.0 / height, -x / width, -y / height]);
            let from_relative = Affine([width, 0.0, 0.0, height, x, y]);
            brush_transform = to_relative.compose(relative).compose(from_relative);
        }
        if source.transform != 0 {
            brush_transform = brush_transform.compose(self.transform(source.transform)?);
        }
        let inverse_draw = Affine(transform)
            .inverse()
            .ok_or(MilStatus::UnsupportedCommand)?;
        let inverse_brush = brush_transform
            .inverse()
            .ok_or(MilStatus::UnsupportedCommand)?;
        let coordinates = inverse_draw.compose(inverse_brush).wire()?;
        let opacity = opacity as f32;
        if source.stop_count <= 1 {
            let mut brush = wire::Brush {
                kind: SCENE_BRUSH_SOLID,
                coordinate_transform0: [1.0, 0.0, 0.0, 0.0],
                coordinate_transform1: [0.0, 1.0, 0.0, 0.0],
                ..Default::default()
            };
            if source.stop_count == 1 {
                brush.opacity = opacity;
                brush.colors[0] = to_srgb(color(source.read_stop(0)?.1));
            }
            return Ok((brush, Vec::new()));
        }

        let mut working = Vec::new();
        working
            .try_reserve_exact(source.stop_count + 2)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        for index in 0..source.stop_count {
            let (position, rgba) = source.read_stop(index)?;
            let mut color = color(rgba);
            if source.interpolation == 1 {
                color = to_srgb(color);
            }
            working.push(Stop {
                position: position as f32,
                color,
                order: index as u32,
            });
        }
        // The original stable sort keeps producer order at signed-zero and
        // coincident coordinates. Retain the source ordinal in the scratch stop.
        working.sort_unstable_by(|a, b| {
            a.position
                .partial_cmp(&b.position)
                .unwrap_or(Ordering::Equal)
                .then(a.order.cmp(&b.order))
        });
        let (mut start_extend, mut end_extend) = normalize_stops(&mut working);
        let mut stops = Vec::new();
        stops
            .try_reserve_exact(working.len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        stops.extend(working.into_iter().map(|stop| wire::GradientStop {
            color: if source.interpolation == 0 {
                to_srgb(stop.color)
            } else {
                stop.color
            },
            offset: stop.position,
            ..Default::default()
        }));
        if source.interpolation == 0 {
            start_extend = to_srgb(start_extend);
            end_extend = to_srgb(end_extend);
        }
        let mut brush = wire::Brush {
            kind: if source.radial {
                SCENE_BRUSH_RADIAL_GRADIENT
            } else {
                SCENE_BRUSH_LINEAR_GRADIENT
            },
            opacity,
            start_point: point(if source.radial { second } else { first }),
            end_point: point(second),
            center: point(first),
            radius: radii[0] as f32,
            radius_y: radii[1] as f32,
            stop_count: u32::try_from(stops.len()).map_err(|_| MilStatus::CapacityExceeded)?,
            spread_method: source.spread,
            color_interpolation_mode: if source.interpolation == 0 {
                SCENE_GRADIENT_INTERPOLATE_SCRGB
            } else {
                SCENE_GRADIENT_INTERPOLATE_SRGB
            },
            coordinate_transform0: [coordinates.m11, coordinates.m21, coordinates.m31, 0.0],
            coordinate_transform1: [coordinates.m12, coordinates.m22, coordinates.m32, 0.0],
            ..Default::default()
        };
        if source.spread == SCENE_GRADIENT_PAD
            && (stops.first().is_some_and(|stop| stop.color != start_extend)
                || stops.last().is_some_and(|stop| stop.color != end_extend))
        {
            brush.spread_method |= SCENE_GRADIENT_PAD_OUTSIDE_COLORS;
            brush.colors[0] = start_extend;
            brush.colors[1] = end_extend;
        }
        Ok((brush, stops))
    }
}

#[derive(Clone, Copy)]
struct Stop {
    position: f32,
    color: wire::Color,
    order: u32,
}

impl Stop {
    fn edge(position: f32, color: wire::Color) -> Self {
        Self {
            position,
            color,
            order: 0,
        }
    }
}

fn coincide(left: f32, right: f32) -> bool {
    let divisor = if right == 0.0 { 1.0 } else { right };
    ((left - right) / divisor).abs() < 10.0 * f32::EPSILON
}

fn before(value: f32, boundary: f32) -> bool {
    value < boundary && !coincide(value, boundary)
}

fn color_at(left: Stop, right: Stop, position: f32) -> wire::Color {
    let factor = (position - left.position) / (right.position - left.position);
    let [a, b] = [left.color, right.color];
    wire::Color {
        r: a.r + (b.r - a.r) * factor,
        g: a.g + (b.g - a.g) * factor,
        b: a.b + (b.b - a.b) * factor,
        a: a.a + (b.a - a.a) * factor,
    }
}

fn normalize_stops(stops: &mut Vec<Stop>) -> (wire::Color, wire::Color) {
    // Keep the original in-place dependency chain. The first and last
    // coincident stops serve different roles for the interior and pad colors.
    let mut current = 0;
    let first = stops[0];
    let start_extend = if first.position < 0.0 || coincide(first.position, 0.0) {
        while current < stops.len() && before(stops[current].position, 0.0) {
            current += 1;
        }
        if current == stops.len() {
            let color = stops[current - 1].color;
            stops[0] = Stop::edge(0.0, color);
            color
        } else if coincide(stops[current].position, 0.0) {
            let color = stops[current].color;
            current += 1;
            while current < stops.len() && coincide(stops[current].position, 0.0) {
                current += 1;
            }
            stops[0] = Stop::edge(0.0, stops[current - 1].color);
            color
        } else {
            let color = color_at(stops[current - 1], stops[current], 0.0);
            stops[0] = Stop::edge(0.0, color);
            color
        }
    } else {
        stops.insert(0, Stop::edge(0.0, first.color));
        current = 1;
        first.color
    };

    let mut next = 1;
    while current < stops.len() && before(stops[current].position, 1.0) {
        let previous = stops[current - 1].position;
        if coincide(previous, stops[current].position) {
            let mut last = current;
            while last + 1 < stops.len()
                && before(stops[last + 1].position, 1.0)
                && coincide(previous, stops[last + 1].position)
            {
                last += 1;
            }
            stops[last].position = previous;
            current = last;
        }
        stops[next] = stops[current];
        next += 1;
        current += 1;
    }

    let (end, end_extend) = if current == stops.len() {
        let color = stops[current - 1].color;
        (color, color)
    } else if coincide(stops[current].position, 1.0) {
        let color = stops[current].color;
        current += 1;
        while current < stops.len() && coincide(stops[current].position, 1.0) {
            current += 1;
        }
        (color, stops[current - 1].color)
    } else {
        let color = color_at(stops[current - 1], stops[current], 1.0);
        (color, color)
    };
    stops.truncate(next);
    stops.push(Stop::edge(1.0, end));
    (start_extend, end_extend)
}

fn point([x, y]: [f64; 2]) -> wire::Point {
    wire::Point {
        x: x as f32,
        y: y as f32,
    }
}

fn to_srgb(color: wire::Color) -> wire::Color {
    let transfer = |value: f32| {
        if value <= 0.0 {
            0.0
        } else if value <= 0.0031308 {
            value * 12.92
        } else {
            1.055 * value.powf(1.0 / 2.4) - 0.055
        }
    };
    wire::Color {
        r: transfer(color.r),
        g: transfer(color.g),
        b: transfer(color.b),
        a: color.a,
    }
}
