//! Ordered composition strokes using the original geometry-before-pen frames.
use super::super::{
    paint::{Pen, Shape},
    tile_masks::{StrokeInventory, line_path},
};
use super::{
    leaf::{self, Combined, Fixed, Source},
    outline,
    program::admit_depth,
    *,
};
use crate::native_scene::mil::{
    TYPE_SOLID_BRUSH,
    path_geometry::{MilPathGeometry, MilPathStrokeContour, transformed_line_stroke_bounds},
};

const WHITE: wire::Color = wire::Color {
    r: 1.0,
    g: 1.0,
    b: 1.0,
    a: 1.0,
};

struct Entry<'a> {
    body: Body<'a>,
    intrinsic: Affine,
}

#[cfg_attr(
    target_pointer_width = "64",
    expect(
        clippy::large_enum_variant,
        reason = "The stroke inventory owns each Boolean outline inside its existing fallible allocation"
    )
)]
enum Body<'a> {
    Path(&'a MilPathGeometry),
    BooleanOutline(MilPathGeometry),
    Fixed(Shape),
    Line([[f64; 2]; 2]),
}

impl Compiler<'_> {
    pub(in crate::native_scene::mil::compile) fn geometry_source_bounds(
        &self,
        handle: u32,
        world: Affine,
    ) -> Result<Option<wire::ImageRect>> {
        if handle == 0 || zero_area(world) {
            return Ok(None);
        }
        let source = leaf::source(self.graph, handle)?;
        let composite = match source {
            Source::Group(group) => {
                if singleton_leaf(self.graph, handle)? {
                    None
                } else {
                    Some(group.transform)
                }
            }
            Source::Combined(combined) => Some(combined.transform),
            _ => None,
        };
        if let Some(transform) = composite {
            let world = composed(self.graph, transform, world)?;
            if zero_area(world) {
                return Ok(None);
            }
            return outline_bounds(self.graph, handle, world);
        }
        let mut segments = Vec::new();
        let mut nodes = Vec::new();
        let leaf = Program {
            graph: self.graph,
            segments: &mut segments,
            nodes: &mut nodes,
            per_point_guidelines: false,
        }
        .shallow(handle, world, 1)?;
        narrow_bounds(leaf.bounds)
    }

    pub(in crate::native_scene::mil::compile) fn geometry_stroke_bounds(
        &self,
        handle: u32,
        pen_handle: u32,
        world: Affine,
    ) -> Result<Option<wire::ImageRect>> {
        if handle == 0 || pen_handle == 0 {
            return Ok(None);
        }
        let Some(pen) = self.pen(pen_handle)? else {
            return Ok(None);
        };
        let mut strokes = Vec::new();
        let frame = WalkFrame {
            world,
            dpi: 1.0,
            guidelines: false,
        };
        collect(
            self.graph,
            handle,
            Affine::default(),
            frame,
            1,
            &mut strokes,
        )?;
        let mut bounds = None;
        for stroke in strokes {
            let next = self.entry_bounds(&stroke, world, &pen)?;
            include_rect(&mut bounds, next);
        }
        narrow_bounds(bounds)
    }

    pub(super) fn stroke_geometry_tree(
        &mut self,
        handle: u32,
        pen: &Pen,
        scope: Scope,
    ) -> Result<()> {
        let dpi = self.dpi[0].max(self.dpi[1]);
        if let Source::Combined(combined) = leaf::source(self.graph, handle)? {
            return self.stroke_combined(handle, combined, pen, scope, dpi);
        }
        let mut strokes = Vec::new();
        let frame = WalkFrame {
            world: scope.transform,
            dpi,
            guidelines: scope.per_point_guidelines,
        };
        collect(
            self.graph,
            handle,
            Affine::default(),
            frame,
            1,
            &mut strokes,
        )?;
        if strokes.is_empty() {
            return Ok(());
        }
        let spatial = self
            .graph
            .resources
            .get(&pen.brush)
            .ok_or(MilStatus::InvalidHandle)?
            .kind
            != TYPE_SOLID_BRUSH;
        let sampled = self.is_sampled_brush(pen.brush);
        let mut bounds = None;
        if spatial {
            for entry in &strokes {
                include_rect(
                    &mut bounds,
                    self.entry_bounds(entry, Affine::default(), pen)?,
                );
            }
        }
        let brush_bounds = if spatial {
            let Some(bounds) = bounds else {
                return Ok(());
            };
            bounds.rect()
        } else {
            [0.0; 4]
        };
        if sampled {
            let (_, world) = self.sampled_pen_frame(scope, scope.transform)?;
            let mut inventory = StrokeInventory::default();
            for entry in &strokes {
                self.collect_sampled_entry(entry, scope, world, pen, &mut inventory)?;
            }
            return self.paint_sampled_pen(
                pen.brush,
                brush_bounds,
                scope.transform,
                scope,
                inventory.coverage(),
            );
        }
        let brush = self.material_brush(pen.brush, brush_bounds, scope.transform)?;
        for entry in strokes {
            self.append_entry(entry, brush, pen, scope)?;
        }
        Ok(())
    }

    fn stroke_combined(
        &mut self,
        handle: u32,
        combined: Combined,
        pen: &Pen,
        scope: Scope,
        dpi: f64,
    ) -> Result<()> {
        let world = composed(self.graph, combined.transform, scope.transform)?;
        if zero_area(world) {
            return Ok(());
        }
        if scope.per_point_guidelines {
            return Err(MilStatus::UnsupportedCommand);
        }
        let outline = outline_path(self.graph, handle, outline::tolerance(world, dpi)?)?;
        let style = pen.path_pen();
        let [left, top, right, bottom] = outline.bounds();
        let expansion = pen.thickness * 0.5 * pen.miter_limit.max(1.0);
        let bounds = [
            left - expansion,
            top - expansion,
            right - left + expansion * 2.0,
            bottom - top + expansion * 2.0,
        ];
        if self.is_sampled_brush(pen.brush) {
            return self.paint_sampled_path_pen(
                pen.brush,
                bounds,
                (Affine::default(), world),
                scope,
                &outline,
                style,
            );
        }
        let draws = outline.stroke_draws(Affine::default().0, world.0, style, scope.aliased)?;
        if draws.is_empty() {
            return Ok(());
        }
        let brush = self.material_brush(pen.brush, bounds, world)?;
        let adjusted = world != scope.transform;
        if adjusted {
            self.save_scope(
                Scope {
                    transform: world,
                    ..scope
                },
                Default::default(),
            )?;
        }
        for draw in draws {
            draw.append(&mut self.builder, brush)?;
        }
        if adjusted {
            self.builder.restore().map_err(builder_error)?;
        }
        Ok(())
    }

    fn entry_bounds(
        &self,
        entry: &Entry<'_>,
        world: Affine,
        pen: &Pen,
    ) -> Result<Option<wire::ImageRect>> {
        let style = pen.path_pen();
        match &entry.body {
            Body::Path(path) => path.stroke_bounds(entry.intrinsic.0, world.0, style),
            Body::BooleanOutline(path) => path.stroke_bounds(entry.intrinsic.0, world.0, style),
            Body::Fixed(shape) => self.fixed_stroke_bounds(*shape, entry.intrinsic, world, pen),
            Body::Line(points) => {
                let [start, end] = points.map(|point| entry.intrinsic.map(point));
                if !finite_f32(&start) || !finite_f32(&end) {
                    return Err(MilStatus::InvalidGraph);
                }
                if pen.intervals.is_empty() {
                    return transformed_line_stroke_bounds(
                        start,
                        end,
                        pen.thickness,
                        [pen.start, pen.end],
                        world.0,
                    )
                    .map(Some);
                }
                line_path([start, end])?.stroke_bounds(Affine::default().0, world.0, style)
            }
        }
    }

    fn collect_sampled_entry(
        &self,
        entry: &Entry<'_>,
        scope: Scope,
        world: Affine,
        pen: &Pen,
        output: &mut StrokeInventory,
    ) -> Result<()> {
        let style = pen.path_pen();
        let primitives = match &entry.body {
            Body::Path(path) => {
                path.stroke_mask_primitives(entry.intrinsic.0, world.0, style, scope.aliased)?
            }
            Body::BooleanOutline(path) => {
                path.stroke_mask_primitives(entry.intrinsic.0, world.0, style, scope.aliased)?
            }
            Body::Fixed(shape) => {
                return self.collect_sampled_fixed_stroke(
                    *shape,
                    entry.intrinsic,
                    scope,
                    pen,
                    output,
                );
            }
            Body::Line(points) => {
                let points = points.map(|point| entry.intrinsic.map(point));
                line_path(points)?.stroke_mask_primitives(
                    Affine::default().0,
                    world.0,
                    style,
                    scope.aliased,
                )?
            }
        };
        output.append_primitives(&primitives)
    }

    fn append_entry(
        &mut self,
        entry: Entry<'_>,
        brush: u32,
        pen: &Pen,
        scope: Scope,
    ) -> Result<()> {
        match entry.body {
            Body::Path(path) => self.append_stroke_path(path, entry.intrinsic, brush, pen, scope),
            Body::BooleanOutline(path) => {
                self.append_stroke_path(&path, entry.intrinsic, brush, pen, scope)
            }
            Body::Fixed(shape) => {
                self.paint_prepared_fixed_stroke(shape, entry.intrinsic, scope, pen, Some(brush))
            }
            Body::Line(points) => {
                self.append_source_line(points, entry.intrinsic, brush, pen, scope)
            }
        }
    }

    fn append_stroke_path(
        &mut self,
        path: &MilPathGeometry,
        intrinsic: Affine,
        brush: u32,
        pen: &Pen,
        scope: Scope,
    ) -> Result<()> {
        let style = pen.path_pen();
        let draws = if scope.per_point_guidelines {
            path.stroke_draws_with_guidelines(
                intrinsic.0,
                scope.transform.0,
                style,
                scope.aliased,
                self.dpi,
            )?
        } else {
            path.stroke_draws(intrinsic.0, scope.transform.0, style, scope.aliased)?
        };
        for draw in draws {
            draw.append(&mut self.builder, brush)?;
        }
        Ok(())
    }

    fn append_source_line(
        &mut self,
        points: [[f64; 2]; 2],
        intrinsic: Affine,
        brush: u32,
        pen: &Pen,
        scope: Scope,
    ) -> Result<()> {
        let [start, end] = points.map(|point| intrinsic.map(point));
        if !finite_f32(&start) || !finite_f32(&end) {
            return Err(MilStatus::InvalidGraph);
        }
        if narrow(start) == narrow(end) || !pen.intervals.is_empty() || scope.per_point_guidelines {
            return self.append_stroke_path(
                &line_path([start, end])?,
                Affine::default(),
                brush,
                pen,
                scope,
            );
        }
        let bounds = transformed_line_stroke_bounds(
            start,
            end,
            pen.thickness,
            [pen.start, pen.end],
            scope.transform.0,
        )?;
        let primitive = wire::GeometryPrimitive {
            kind: GEOMETRY_LINE,
            flags: (if scope.aliased {
                PRIMITIVE_FLAG_EDGE_ALIASED
            } else {
                0
            }) | (pen.start << PRIMITIVE_START_CAP_SHIFT)
                | (pen.end << PRIMITIVE_END_CAP_SHIFT),
            p0: narrow(start),
            p1: narrow(end),
            stroke_thickness: pen.thickness as f32,
            color: WHITE,
            transform: NativeSceneBuilder::identity_transform(),
            ..Default::default()
        };
        self.builder
            .draw_geometry(&[primitive], &[brush], bounds, SCENE_NO_INDEX)
            .map_err(builder_error)
    }
}

#[derive(Clone, Copy)]
struct WalkFrame {
    world: Affine,
    dpi: f64,
    guidelines: bool,
}

fn collect<'a>(
    graph: &'a ResourceGraph,
    handle: u32,
    parent: Affine,
    frame: WalkFrame,
    depth: usize,
    output: &mut Vec<Entry<'a>>,
) -> Result<()> {
    admit_depth(depth)?;
    if handle == 0 {
        return Ok(());
    }
    let (body, intrinsic) = match leaf::source(graph, handle)? {
        Source::Group(group) => {
            let transform = composed(graph, group.transform, parent)?;
            for child in group.children() {
                collect(graph, child, transform, frame, depth + 1, output)?;
            }
            return Ok(());
        }
        Source::Combined(combined) => {
            if frame.guidelines {
                return Err(MilStatus::UnsupportedCommand);
            }
            let intrinsic = composed(graph, combined.transform, parent)?;
            let tolerance = outline::tolerance(intrinsic.compose(frame.world), frame.dpi)?;
            (
                Body::BooleanOutline(outline_path(graph, handle, tolerance)?),
                intrinsic,
            )
        }
        Source::Path(path) => {
            if frame.guidelines && !path.supports_per_point_guidelines() {
                return Err(MilStatus::UnsupportedCommand);
            }
            (
                Body::Path(path),
                composed(graph, path.transform_handle(), parent)?,
            )
        }
        Source::Fixed(view) => {
            let fixed = Fixed::resolve(graph, view)?;
            let intrinsic = composed(graph, fixed.transform(), parent)?;
            let body = match fixed {
                Fixed::Line { points, .. } => Body::Line(points),
                Fixed::Rectangle {
                    rectangle, radii, ..
                } => Body::Fixed(Shape::Rectangle(rectangle, radii)),
                Fixed::Ellipse { center, radii, .. } => Body::Fixed(Shape::Ellipse(center, radii)),
            };
            (body, intrinsic)
        }
    };
    reserve(output, 1)?;
    output.push(Entry { body, intrinsic });
    Ok(())
}

fn outline_path(graph: &ResourceGraph, handle: u32, tolerance: f32) -> Result<MilPathGeometry> {
    let outline = outline::resolve(graph, handle, tolerance)?;
    let mut contours = Vec::new();
    reserve(&mut contours, outline.contours().len())?;
    for points in outline.contours() {
        if points.len() < 3 {
            return Err(MilStatus::InvalidGraph);
        }
        let mut segments = Vec::new();
        let mut smooth = Vec::new();
        reserve(&mut segments, points.len())?;
        reserve(&mut smooth, points.len())?;
        smooth.resize(points.len(), 0);
        for (&start, &end) in points.iter().zip(points.iter().cycle().skip(1)) {
            segments.push(line_segment(start, end));
        }
        contours.push(MilPathStrokeContour::new(
            segments, smooth, true, false, false,
        )?);
    }
    MilPathGeometry::from_stroke_contours(contours)
}

fn line_segment(p0: wire::Point, p1: wire::Point) -> wire::PathSegment {
    wire::PathSegment {
        p0,
        p1,
        kind: PATH_SEGMENT_LINE,
        ..Default::default()
    }
}

fn narrow([x, y]: [f64; 2]) -> wire::Point {
    wire::Point {
        x: x as f32,
        y: y as f32,
    }
}

fn singleton_leaf(graph: &ResourceGraph, mut handle: u32) -> Result<bool> {
    for _ in 0..MAX_VISUAL_DEPTH {
        match leaf::source(graph, handle)? {
            Source::Group(group) => {
                let mut children = group.children();
                if children.len() != 1 {
                    return Ok(false);
                }
                handle = children.next().expect("single group child was validated");
            }
            Source::Combined(_) => return Ok(false),
            _ => return Ok(true),
        }
    }
    Err(MilStatus::InvalidGraph)
}

fn outline_bounds(
    graph: &ResourceGraph,
    handle: u32,
    world: Affine,
) -> Result<Option<wire::ImageRect>> {
    let outline = outline::resolve(graph, handle, outline::tolerance(world, 1.0)?)?;
    let matrix = world.wire()?;
    let mut bounds: Option<Bounds> = None;
    for point in outline.contours().flatten() {
        let x = point.x * matrix.m11 + point.y * matrix.m21 + matrix.m31;
        let y = point.x * matrix.m12 + point.y * matrix.m22 + matrix.m32;
        if !x.is_finite() || !y.is_finite() {
            return Err(MilStatus::UnsupportedCommand);
        }
        let next = Bounds([x, y, x, y].map(f64::from));
        bounds = Some(bounds.map_or(next, |old| old.union(next)));
    }
    narrow_bounds(bounds)
}

fn include_rect(bounds: &mut Option<Bounds>, area: Option<wire::ImageRect>) {
    if let Some(area) = area.filter(|area| area.width > 0.0 && area.height > 0.0) {
        let next = Bounds([
            area.x.into(),
            area.y.into(),
            f64::from(area.x) + f64::from(area.width),
            f64::from(area.y) + f64::from(area.height),
        ]);
        *bounds = Some(bounds.map_or(next, |old| old.union(next)));
    }
}

fn narrow_bounds(bounds: Option<Bounds>) -> Result<Option<wire::ImageRect>> {
    let Some(bounds) = bounds.filter(|bounds| bounds.has_area()) else {
        return Ok(None);
    };
    let area = bounds.rect();
    if !finite_f32(&area) {
        return Err(MilStatus::UnsupportedCommand);
    }
    Ok(Some(rect(area)?))
}
