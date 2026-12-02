//! Ordinary retained MIL drawing packets and nested drawing owners.
use super::*;

const WHITE: wire::Color = wire::Color {
    r: 1.0,
    g: 1.0,
    b: 1.0,
    a: 1.0,
};
const MAX_SCOPE: usize = SCENE_MAX_STACK_DEPTH as usize;

#[derive(Clone, Copy)]
pub(super) enum Shape {
    Rectangle([f64; 4], [f64; 2]),
    Ellipse([f64; 2], [f64; 2]),
}
impl Shape {
    pub(super) fn rectangle(self) -> [f64; 4] {
        match self {
            Self::Rectangle(rect, _) => rect,
            Self::Ellipse([x, y], [rx, ry]) => [x - rx, y - ry, rx * 2.0, ry * 2.0],
        }
    }
}

impl Compiler<'_> {
    pub(super) fn append_render_data(
        &mut self,
        data: &[u8],
        owner: Option<(u32, &Arc<[u8]>)>,
        mut current: Scope,
    ) -> Result<()> {
        use MilCommand::*;
        let mut reader = MilBatchReader::new(data);
        let mut stack: Vec<(Scope, bool)> = Vec::new();
        while let Some(view) = reader.next_command()? {
            resources::visit_render_dependencies(view, |_| Ok(()))?;
            let pushes = matches!(
                view.kind,
                PushClip
                    | PushOpacityMask
                    | PushOpacity
                    | PushOpacityAnimate
                    | PushTransform
                    | PushGuidelineSet
                    | PushEffect
                    | PushGuidelineY1
                    | PushGuidelineY2
            );
            if pushes {
                if stack.len() >= MAX_SCOPE {
                    return Err(MilStatus::InvalidGraph);
                }
                stack
                    .try_reserve(1)
                    .map_err(|_| MilStatus::CapacityExceeded)?;
            }
            match view.kind {
                PushOpacity | PushOpacityAnimate => {
                    let opacity = view.double(4)?;
                    if !(0.0..=1.0).contains(&opacity) {
                        return Err(MilStatus::MalformedBatch);
                    }
                    let opacity = if view.kind == PushOpacityAnimate {
                        check_padding(view, 16)?;
                        self.graph.animated_double(opacity, view.word(12)?)?
                    } else {
                        opacity
                    };
                    self.push_opacity(None, admit_opacity(opacity)?, None, false)?;
                    stack.push((current, true));
                }
                PushOpacityMask => {
                    check_padding(view, 24)?;
                    let bounds = view.floats::<4>(4)?.map(f64::from);
                    let handle = view.word(20)?;
                    if handle == 0
                        || !finite(&bounds)
                        || bounds[2] < bounds[0]
                        || bounds[3] < bounds[1]
                    {
                        return Err(MilStatus::MalformedBatch);
                    }
                    let [x, y, r, b] = bounds;
                    let local = [x, y, r - x, b - y];
                    let bounds = current.transform.bounds(local)?;
                    let (alpha, mask) = if self.is_spatial_brush(handle) {
                        (
                            1.0,
                            Some(self.spatial_opacity_mask(handle, local, current, None, None)?),
                        )
                    } else {
                        (self.uniform_mask(handle)?, None)
                    };
                    self.push_opacity(Some(bounds), alpha, mask, true)?;
                    stack.push((current, true));
                }
                PushTransform | PushClip | PushGuidelineSet | PushEffect => {
                    let mut next = current;
                    if view.kind != PushEffect {
                        check_padding(view, 8)?;
                        let handle = view.word(4)?;
                        match view.kind {
                            PushTransform => {
                                next.transform =
                                    self.graph.transform(handle)?.compose(current.transform)
                            }
                            PushClip if handle != 0 => self.clip_geometry(&mut next, handle)?,
                            PushClip => return Err(MilStatus::MalformedBatch),
                            PushGuidelineSet => self.guideline_resource(&mut next, handle)?,
                            _ => unreachable!("checked scope command"),
                        }
                    }
                    self.save_scope(next, Default::default())?;
                    stack.push((current, false));
                    current = next;
                }
                PushGuidelineY1 | PushGuidelineY2 => {
                    let mut next = current;
                    guidelines::apply_compact(
                        &mut self.builder,
                        self.guideline_frame.as_mut(),
                        &mut next,
                        owner,
                        view,
                    )?;
                    self.save_scope(next, Default::default())?;
                    stack.push((current, false));
                    current = next;
                }
                Pop => {
                    let (saved, layer) = stack.pop().ok_or(MilStatus::InvalidGraph)?;
                    if layer {
                        self.builder.pop_layer().map_err(builder_error)?;
                    } else {
                        self.builder.restore().map_err(builder_error)?;
                    }
                    current = saved;
                }
                DrawLine | DrawLineAnimate => {
                    let mut a = view.doubles(4)?;
                    let mut b = view.doubles(20)?;
                    let pen = view.word(36)?;
                    if !finite_f32(&a) || !finite_f32(&b) {
                        return Err(MilStatus::MalformedBatch);
                    }
                    if view.kind == DrawLineAnimate {
                        check_padding(view, 48)?;
                        a = self.graph.animated_point(a, view.word(40)?)?;
                        b = self.graph.animated_point(b, view.word(44)?)?;
                    } else {
                        check_padding(view, 40)?;
                    }
                    self.line(a, b, pen, current)?;
                }
                DrawRectangle
                | DrawRectangleAnimate
                | DrawRoundedRectangle
                | DrawRoundedRectangleAnimate
                | DrawEllipse
                | DrawEllipseAnimate => {
                    let (shape, brush, pen) = self.shape_command(view)?;
                    self.paint_shape(shape, Affine::default(), brush, pen, current, false)?;
                }
                DrawGeometry => {
                    check_padding(view, 16)?;
                    self.geometry(view.word(12)?, view.word(4)?, view.word(8)?, current)?;
                }
                DrawGlyphRun => {
                    self.paint_glyph_run(MilGlyphRunDrawing::from_draw(view)?, current)?
                }
                DrawImage | DrawImageAnimate | DrawVideo | DrawVideoAnimate => {
                    self.paint_image_packet(view, current, 0)?;
                }
                DrawDrawing => {
                    check_padding(view, 8)?;
                    let handle = view.word(4)?;
                    if handle == 0 {
                        return Err(MilStatus::MalformedBatch);
                    }
                    self.drawing(handle, current, 0)?;
                }
                _ => return Err(MilStatus::UnsupportedCommand),
            }
        }
        if stack.is_empty() {
            Ok(())
        } else {
            Err(MilStatus::InvalidGraph)
        }
    }

    fn push_opacity(
        &mut self,
        bounds: Option<wire::ImageRect>,
        alpha: f64,
        mask: Option<u32>,
        source_mask: bool,
    ) -> Result<()> {
        let layer = wire::Layer {
            flags: if alpha != 1.0 || mask.is_some() {
                SCENE_LAYER_FORCE_ISOLATION
            } else {
                0
            } | if bounds.is_some() {
                SCENE_LAYER_BOUNDS
            } else {
                0
            },
            opacity: alpha as f32,
            bounds: bounds.unwrap_or_default(),
            blend_mode: BLEND_SRC_OVER,
            mask_resource_index: mask.unwrap_or(SCENE_NO_INDEX),
            effect_resource_index: SCENE_NO_INDEX,
            ..Default::default()
        };
        let input = match (self.hit_owners, source_mask) {
            (false, _) => NativeSceneLayerHitTestMode::Unspecified,
            (true, false) => NativeSceneLayerHitTestMode::SourceOpacity,
            (true, true) => NativeSceneLayerHitTestMode::SourceOpacityMask,
        };
        self.builder
            .push_layer_with_source(layer, input, None)
            .map_err(builder_error)
    }

    fn guideline_resource(&mut self, scope: &mut Scope, handle: u32) -> Result<()> {
        guidelines::apply_resource(
            self.graph,
            &mut self.builder,
            self.guideline_frame.as_mut(),
            scope,
            handle,
            false,
        )
    }

    fn brush(&mut self, handle: u32) -> Result<u32> {
        if let Some(&existing) = self.brushes.get(&handle) {
            return Ok(existing);
        }
        let (rgba, opacity) = self.graph.solid_brush(handle)?;
        self.brushes
            .try_reserve(1)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        let index = self
            .builder
            .add_solid_brush(rgba, opacity as f32)
            .map_err(builder_error)?;
        self.brushes.insert(handle, index);
        Ok(index)
    }

    pub(super) fn material_brush(
        &mut self,
        handle: u32,
        bounds: [f64; 4],
        effective: Affine,
    ) -> Result<u32> {
        let record = self.graph.typed_record(handle, is_brush)?;
        if matches!(
            record.kind,
            MilCommand::LinearGradientBrush | MilCommand::RadialGradientBrush
        ) {
            let (brush, stops) = self.graph.gradient_brush(handle, bounds, effective.0)?;
            return self.builder.add_brush(brush, &stops).map_err(builder_error);
        }
        self.brush(handle)
    }

    fn paint_glyph_run(&mut self, source: MilGlyphRunDrawing, mut scope: Scope) -> Result<()> {
        if source.glyph_run == 0 {
            return Ok(());
        }
        let run = self.graph.glyph_run(source.glyph_run);
        let mut glyph_scope = glyphs::GlyphScope {
            transform: scope.transform.0,
            dpi: self.dpi,
            text_rendering: scope.text_rendering,
            text_hinting: scope.text_hinting,
            preserve_baseline: false,
            has_guidelines: scope.guidelines.is_some(),
            clear_type_enabled: scope.clear_type,
            subpixel_text_disabled: scope.subpixel_text_disabled,
        };
        if let Ok(run) = &run {
            run.admit_hinted_scope(glyph_scope)?;
        }
        if source.foreground_brush == 0 {
            return Ok(());
        }
        let run = run?;
        if self.dpi[0] != self.dpi[1] {
            return Err(MilStatus::UnsupportedCommand);
        }
        let saved =
            guidelines::glyph_baseline(&mut self.builder, &mut scope, run.origin(), self.dpi)?;
        if saved {
            glyph_scope.preserve_baseline = true;
            self.save_scope(scope, Default::default())?;
        }
        let brush = self.graph.typed_record(source.foreground_brush, is_brush)?;
        match brush.kind {
            MilCommand::SolidColorBrush => {
                let (color, opacity) = self.graph.solid_brush(source.foreground_brush)?;
                self.glyphs.append(
                    &mut self.builder,
                    run,
                    source.glyph_run,
                    glyph_scope,
                    color,
                    opacity,
                )?;
            }
            MilCommand::LinearGradientBrush | MilCommand::RadialGradientBrush => {
                self.paint_spatial_glyphs(source, run, scope, glyph_scope, false)?;
            }
            _ if self.is_sampled_brush(source.foreground_brush) => {
                self.paint_spatial_glyphs(source, run, scope, glyph_scope, true)?;
            }
            _ => return Err(MilStatus::UnsupportedCommand),
        }
        if saved {
            self.builder.restore().map_err(builder_error)?;
        }
        Ok(())
    }

    fn paint_spatial_glyphs(
        &mut self,
        source: MilGlyphRunDrawing,
        run: &MilGlyphRun,
        mut scope: Scope,
        mut glyph_scope: glyphs::GlyphScope,
        sampled: bool,
    ) -> Result<()> {
        let isolated = scope.guidelines.is_some();
        let mut material_transform = scope.transform;
        guidelines::uniform_tile(
            &self.builder,
            &mut scope,
            &mut material_transform,
            self.has_request.then_some(self.dpi),
        )?;
        glyph_scope.transform = scope.transform.0;
        glyph_scope.has_guidelines = false;
        let Some(layer) = glyphs::prepare_spatial_glyph_mask(
            &mut self.builder,
            run,
            source.glyph_run,
            glyph_scope,
            material_transform.0,
        )?
        else {
            return Ok(());
        };
        if sampled {
            if isolated {
                self.save_scope(scope, Default::default())?;
            }
            self.builder.push_layer(layer).map_err(builder_error)?;
            self.paint_tile_source(
                source.foreground_brush,
                run.bounds(),
                material_transform,
                scope,
                None,
            )?;
            self.builder.pop_layer().map_err(builder_error)?;
            if isolated {
                self.builder.restore().map_err(builder_error)?;
            }
            return Ok(());
        }
        let brush =
            self.material_brush(source.foreground_brush, run.bounds(), material_transform)?;
        scope.transform = Affine::default();
        self.save_scope(scope, Default::default())?;
        self.builder.push_layer(layer).map_err(builder_error)?;
        let bounds = layer.bounds;
        let primitive = wire::AnalyticPrimitive {
            kind: PRIMITIVE_RECTANGLE,
            flags: PRIMITIVE_FLAG_EDGE_ALIASED,
            x: bounds.x,
            y: bounds.y,
            width: bounds.width,
            height: bounds.height,
            color: WHITE,
            transform: NativeSceneBuilder::identity_transform(),
            ..Default::default()
        };
        self.builder
            .draw_analytic(&[primitive], &[brush], bounds, SCENE_NO_INDEX)
            .map_err(builder_error)?;
        self.builder.pop_layer().map_err(builder_error)?;
        self.builder.restore().map_err(builder_error)
    }

    fn shape_command(&self, view: MilCommandView<'_>) -> Result<(Shape, u32, u32)> {
        use MilCommand::*;
        let mut initial: [f64; 4] = view.doubles(4)?;
        if !finite_f32(&initial) {
            return Err(MilStatus::MalformedBatch);
        }
        let (shape, brush, pen) = match view.kind {
            DrawRectangle | DrawRectangleAnimate => {
                if view.kind == DrawRectangleAnimate {
                    check_padding(view, 48)?;
                    initial = self.graph.animated_rect(initial, view.word(44)?)?;
                }
                (
                    Shape::Rectangle(initial, [0.0; 2]),
                    view.word(36)?,
                    view.word(40)?,
                )
            }
            DrawRoundedRectangle | DrawRoundedRectangleAnimate => {
                let mut radii: [f64; 2] = view.doubles(36)?;
                if !finite(&radii) {
                    return Err(MilStatus::MalformedBatch);
                }
                if view.kind == DrawRoundedRectangleAnimate {
                    check_padding(view, 72)?;
                    initial = self.graph.animated_rect(initial, view.word(60)?)?;
                    radii[0] = self.graph.animated_double(radii[0], view.word(64)?)?;
                    radii[1] = self.graph.animated_double(radii[1], view.word(68)?)?;
                }
                if !finite(&radii) || initial[2] < 0.0 || initial[3] < 0.0 {
                    return Err(MilStatus::MalformedBatch);
                }
                radii = [
                    radii[0].clamp(0.0, initial[2] * 0.5),
                    radii[1].clamp(0.0, initial[3] * 0.5),
                ];
                (
                    Shape::Rectangle(initial, radii),
                    view.word(52)?,
                    view.word(56)?,
                )
            }
            DrawEllipse | DrawEllipseAnimate => {
                let [x, y, rx, ry] = initial;
                let (mut center, mut radii) = ([x, y], [rx, ry]);
                if view.kind == DrawEllipseAnimate {
                    check_padding(view, 56)?;
                    center = self.graph.animated_point(center, view.word(44)?)?;
                    radii[0] = self.graph.animated_double(radii[0], view.word(48)?)?;
                    radii[1] = self.graph.animated_double(radii[1], view.word(52)?)?;
                }
                if !finite_f32(&center) || !finite_f32(&radii) || radii.into_iter().any(|r| r < 0.0)
                {
                    return Err(MilStatus::MalformedBatch);
                }
                (
                    Shape::Ellipse(center, radii),
                    view.word(36)?,
                    view.word(40)?,
                )
            }
            _ => return Err(MilStatus::UnsupportedCommand),
        };
        rect(shape.rectangle())?;
        Ok((shape, brush, pen))
    }

    pub(super) fn fixed_rectangle(
        &self,
        view: MilCommandView<'_>,
    ) -> Result<([f64; 4], [f64; 2], Affine)> {
        let rectangle = self
            .graph
            .animated_rect(view.doubles(24)?, view.word(68)?)?;
        rect(rectangle)?;
        let rx = self
            .graph
            .animated_double(view.double(8)?, view.word(60)?)?;
        let ry = self
            .graph
            .animated_double(view.double(16)?, view.word(64)?)?;
        if !finite_f32(&[rx, ry]) || rx < 0.0 || ry < 0.0 {
            return Err(MilStatus::InvalidGraph);
        }
        Ok((
            rectangle,
            [rx.min(rectangle[2] * 0.5), ry.min(rectangle[3] * 0.5)],
            self.graph.transform(view.word(56)?)?,
        ))
    }

    fn geometry(&mut self, handle: u32, brush: u32, pen: u32, scope: Scope) -> Result<()> {
        if brush == 0 && pen == 0 || handle == 0 {
            return Ok(());
        }
        let resource = self
            .graph
            .resources
            .get(&handle)
            .ok_or(MilStatus::InvalidHandle)?;
        if resource.kind == TYPE_PATH_GEOMETRY {
            let path = self.graph.path_geometry(handle)?.clone();
            return self.paint_path_geometry(&path, brush, pen, scope);
        }
        if matches!(resource.kind, TYPE_GEOMETRY_GROUP | TYPE_COMBINED_GEOMETRY) {
            return self.paint_geometry_tree(handle, brush, pen, scope);
        }
        let source = self.graph.typed_record(handle, is_geometry)?.clone();
        let view = source.view();
        match view.kind {
            MilCommand::LineGeometry => {
                if pen == 0 {
                    return Ok(());
                }
                let x = self
                    .graph
                    .animated_point(view.doubles(8)?, view.word(44)?)?;
                let y = self
                    .graph
                    .animated_point(view.doubles(24)?, view.word(48)?)?;
                let local = self.graph.transform(view.word(40)?)?;
                self.line(local.map(x), local.map(y), pen, scope)
            }
            MilCommand::RectangleGeometry => {
                let (rect, radii, local) = self.fixed_rectangle(view)?;
                self.paint_shape(
                    Shape::Rectangle(rect, radii),
                    local,
                    brush,
                    pen,
                    scope,
                    true,
                )
            }
            MilCommand::EllipseGeometry => {
                let center = self
                    .graph
                    .animated_point(view.doubles(24)?, view.word(52)?)?;
                let radii = [
                    self.graph
                        .animated_double(view.double(8)?, view.word(44)?)?,
                    self.graph
                        .animated_double(view.double(16)?, view.word(48)?)?,
                ];
                if radii.into_iter().any(|r| r < 0.0) {
                    return Err(MilStatus::InvalidGraph);
                }
                let local = self.graph.transform(view.word(40)?)?;
                self.paint_shape(
                    Shape::Ellipse(center, radii),
                    local,
                    brush,
                    pen,
                    scope,
                    true,
                )
            }
            _ => Err(MilStatus::UnsupportedCommand),
        }
    }

    fn paint_path_geometry(
        &mut self,
        path: &path_geometry::MilPathGeometry,
        brush: u32,
        pen_handle: u32,
        scope: Scope,
    ) -> Result<()> {
        let intrinsic = self.graph.transform(path.transform_handle())?;
        let effective = intrinsic.compose(scope.transform);
        if brush != 0 {
            self.graph.typed_record(brush, is_brush)?;
            if let Some(fill) = path.fill(
                scope.per_point_guidelines,
                intrinsic.0,
                effective.0,
                scope.aliased,
            )? {
                let area = images::rect_doubles(fill.local_bounds);
                if self.is_sampled_brush(brush) {
                    self.paint_sampled_path(
                        brush,
                        area,
                        effective,
                        scope,
                        fill.segments,
                        &[],
                        fill.path.fill_rule,
                    )?;
                } else {
                    let brush = self.material_brush(brush, area, effective)?;
                    fill.append(&mut self.builder, brush)?;
                }
            }
        }
        if pen_handle == 0 {
            return Ok(());
        }
        let Some(pen) = self.pen(pen_handle)? else {
            return Ok(());
        };
        if self.is_sampled_brush(pen.brush) {
            if let Some(bounds) =
                path.stroke_bounds(intrinsic.0, Affine::default().0, pen.path_pen())?
            {
                self.paint_sampled_path_pen(
                    pen.brush,
                    images::rect_doubles(bounds),
                    intrinsic,
                    scope.transform,
                    scope,
                    path,
                    pen.path_pen(),
                )?;
            }
            return Ok(());
        }
        let draws = if scope.per_point_guidelines {
            path.stroke_draws_with_guidelines(
                intrinsic.0,
                scope.transform.0,
                pen.path_pen(),
                scope.aliased,
                self.dpi,
            )?
        } else {
            path.stroke_draws(
                intrinsic.0,
                scope.transform.0,
                pen.path_pen(),
                scope.aliased,
            )?
        };
        if draws.is_empty() {
            return Ok(());
        }
        let brush = if self
            .graph
            .resources
            .get(&pen.brush)
            .is_some_and(|resource| resource.kind == TYPE_SOLID_BRUSH)
        {
            self.brush(pen.brush)?
        } else {
            let Some(bounds) =
                path.stroke_bounds(intrinsic.0, Affine::default().0, pen.path_pen())?
            else {
                return Ok(());
            };
            self.material_brush(pen.brush, images::rect_doubles(bounds), scope.transform)?
        };
        for draw in draws {
            draw.append(&mut self.builder, brush)?;
        }
        Ok(())
    }

    pub(super) fn drawing(&mut self, handle: u32, scope: Scope, depth: usize) -> Result<()> {
        if handle == 0 {
            return Ok(());
        }
        if depth >= MAX_VISUAL_DEPTH || self.active_drawings.contains(&handle) {
            return Err(MilStatus::InvalidGraph);
        }
        self.active_drawings
            .try_reserve(1)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        self.active_drawings.insert(handle);
        let source = self
            .graph
            .typed_record(handle, |kind| {
                (TYPE_GEOMETRY_DRAWING..=TYPE_DRAWING_GROUP).contains(&kind)
            })?
            .clone();
        let view = source.view();
        let result = match view.kind {
            MilCommand::GeometryDrawing => {
                self.geometry(view.word(16)?, view.word(8)?, view.word(12)?, scope)
            }
            MilCommand::GlyphRunDrawing => {
                self.paint_glyph_run(MilGlyphRunDrawing::from_drawing(view)?, scope)
            }
            MilCommand::ImageDrawing | MilCommand::VideoDrawing => {
                self.paint_image_packet(view, scope, depth)
            }
            MilCommand::DrawingGroup => self.drawing_group(handle, view, scope, depth),
            _ => Err(MilStatus::UnsupportedCommand),
        };
        self.active_drawings.remove(&handle);
        result
    }

    fn drawing_group(
        &mut self,
        handle: u32,
        view: MilCommandView<'_>,
        mut scope: Scope,
        depth: usize,
    ) -> Result<()> {
        let brush = view.word(28)?;
        let spatial = self.is_spatial_brush(brush);
        let alpha = if spatial {
            1.0
        } else {
            self.uniform_mask(brush)?
        };
        let opacity = admit_opacity(
            self.graph
                .animated_double(view.double(8)?, view.word(24)?)?
                * alpha,
        )?;
        scope.transform = self
            .graph
            .transform(view.word(32)?)?
            .compose(scope.transform);
        scope.aliased |= view.word(40)? != 0;
        scope.clear_type |= view.word(48)? != 0;
        match view.word(44)? {
            0 => {}
            2 => scope.sampling = IMAGE_SAMPLING_FANT,
            3 => scope.sampling = IMAGE_SAMPLING_NEAREST,
            _ => scope.sampling = IMAGE_SAMPLING_LINEAR,
        }
        if view.word(36)? != 0 {
            self.guideline_resource(&mut scope, view.word(36)?)?;
        }
        self.clip_geometry(&mut scope, view.word(20)?)?;
        let isolation = opacity != 1.0 || spatial;
        if isolation {
            let bounds = self.graph.drawing_group_bounds.get(&handle).copied();
            let mask = if spatial {
                self.spatial_opacity_mask(
                    brush,
                    bounds.ok_or(MilStatus::UnsupportedCommand)?,
                    scope,
                    None,
                    None,
                )?
            } else {
                SCENE_NO_INDEX
            };
            let layer = wire::Layer {
                flags: SCENE_LAYER_FORCE_ISOLATION
                    | if bounds.is_some() {
                        SCENE_LAYER_BOUNDS
                    } else {
                        0
                    },
                bounds: bounds
                    .map(|r| scope.transform.bounds(r))
                    .transpose()?
                    .unwrap_or_default(),
                opacity: opacity as f32,
                blend_mode: BLEND_SRC_OVER,
                mask_resource_index: mask,
                effect_resource_index: SCENE_NO_INDEX,
                ..Default::default()
            };
            self.builder.push_layer(layer).map_err(builder_error)?;
        }
        self.save_scope(scope, Default::default())?;
        for offset in (view.kind.fixed_header_size()..view.packet.len()).step_by(4) {
            self.drawing(view.word(offset)?, scope, depth + 1)?;
        }
        self.builder.restore().map_err(builder_error)?;
        if isolation {
            self.builder.pop_layer().map_err(builder_error)?;
        }
        Ok(())
    }

    pub(super) fn paint_shape(
        &mut self,
        shape: Shape,
        local: Affine,
        brush: u32,
        pen: u32,
        scope: Scope,
        geometry_resource: bool,
    ) -> Result<()> {
        if brush != 0 {
            self.graph.typed_record(brush, is_brush)?;
        }
        if pen != 0 {
            self.graph.record(pen, TYPE_PEN)?;
        }
        if brush == 0 && pen == 0 || scope.transform.collapsed() {
            return Ok(());
        }
        let rectangle = shape.rectangle();
        let local_rect = rect(rectangle)?;
        let effective = local.compose(scope.transform);
        let bounds = effective.bounds(rectangle)?;
        let filled =
            brush != 0 && !effective.collapsed() && rectangle[2] > 0.0 && rectangle[3] > 0.0;
        if filled && self.is_sampled_brush(brush) {
            self.paint_sampled_fixed_fill(brush, shape, rectangle, effective, scope)?;
        } else if filled && scope.per_point_guidelines {
            self.paint_guideline_fixed_fill(shape, local, brush, scope)?;
        } else if filled {
            let brush = self.material_brush(brush, rectangle, effective)?;
            let transform = local.wire()?;
            match shape {
                Shape::Rectangle(_, [rx, ry]) if rx > 0.0 && ry > 0.0 && rx != ry => {
                    let path = rounded_path(rectangle, [rx, ry]);
                    let record = wire::PathFill {
                        segment_count: path.len() as u64,
                        min_x: local_rect.x,
                        min_y: local_rect.y,
                        max_x: (rectangle[0] + rectangle[2]) as f32,
                        max_y: (rectangle[1] + rectangle[3]) as f32,
                        transform,
                        color: WHITE,
                        fill_rule: FILL_RULE_NON_ZERO,
                        sample_grid: if scope.aliased { 1 } else { 8 },
                        ..Default::default()
                    };
                    self.builder
                        .draw_paths(&[record], &path, &[brush], bounds, SCENE_NO_INDEX, &[])
                        .map_err(builder_error)?;
                }
                _ => {
                    let (kind, radius) = match shape {
                        Shape::Ellipse(..) => (PRIMITIVE_ELLIPSE, 0.0),
                        Shape::Rectangle(_, [rx, ry]) if rx > 0.0 && ry > 0.0 => {
                            (PRIMITIVE_ROUNDED_RECTANGLE, rx as f32)
                        }
                        _ => (PRIMITIVE_RECTANGLE, 0.0),
                    };
                    let primitive = wire::AnalyticPrimitive {
                        kind,
                        flags: if scope.aliased {
                            PRIMITIVE_FLAG_EDGE_ALIASED
                        } else {
                            0
                        },
                        x: local_rect.x,
                        y: local_rect.y,
                        width: local_rect.width,
                        height: local_rect.height,
                        corner_radius: radius,
                        color: WHITE,
                        transform,
                        ..Default::default()
                    };
                    self.builder
                        .draw_analytic(&[primitive], &[brush], bounds, SCENE_NO_INDEX)
                        .map_err(builder_error)?;
                }
            }
        }
        if pen != 0 {
            self.paint_fixed_stroke(shape, local, pen, scope, geometry_resource)?;
        }
        match shape {
            Shape::Ellipse(..) => self.metrics.ellipse_count += 1,
            Shape::Rectangle(_, [rx, ry]) if rx > 0.0 && ry > 0.0 => {
                self.metrics.rounded_rectangle_count += 1
            }
            _ => self.metrics.rectangle_count += 1,
        }
        Ok(())
    }

    pub(super) fn pen(&self, handle: u32) -> Result<Option<Pen>> {
        let view = self.graph.record(handle, TYPE_PEN)?.view();
        let brush = view.word(24)?;
        let thickness = self
            .graph
            .animated_double(view.double(8)?, view.word(28)?)?;
        let miter_limit = view.double(16)?;
        if !finite_f32(&[thickness, miter_limit]) || thickness < 0.0 {
            return Err(MilStatus::InvalidGraph);
        }
        if brush == 0 || thickness == 0.0 {
            return Ok(None);
        }
        let dash = view.word(48)?;
        let mut intervals = Vec::new();
        let mut offset = 0.0;
        if dash != 0 {
            let style = self.graph.record(dash, TYPE_DASH_STYLE)?.view();
            offset = self
                .graph
                .animated_double(style.double(8)?, style.word(16)?)?;
            if !finite_f32(&[offset]) {
                return Err(MilStatus::InvalidGraph);
            }
            let start = style.kind.fixed_header_size();
            intervals
                .try_reserve_exact((style.packet.len() - start) / 8)
                .map_err(|_| MilStatus::CapacityExceeded)?;
            for position in (start..style.packet.len()).step_by(8) {
                intervals.push(style.double(position)?);
            }
        }
        Ok(Some(Pen {
            brush,
            thickness,
            miter_limit,
            dash: dash != 0,
            intervals,
            offset,
            start: view.word(32)?,
            end: view.word(36)?,
            dash_cap: view.word(40)?,
            join: view.word(44)?,
        }))
    }

    fn line(&mut self, a: [f64; 2], b: [f64; 2], handle: u32, scope: Scope) -> Result<()> {
        if handle == 0 {
            return Ok(());
        }
        let Some(pen) = self.pen(handle)? else {
            return Ok(());
        };
        if scope.transform.collapsed() {
            return Ok(());
        }
        if !finite_f32(&a) || !finite_f32(&b) {
            return Err(MilStatus::InvalidGraph);
        }
        if a == b {
            return self.degenerate_line(a, pen, scope);
        }
        let bounds = line_stroke_bounds(a, b, &pen)?;
        if self.is_sampled_brush(pen.brush) {
            self.paint_sampled_line_pen(pen.brush, bounds, [a, b], scope, pen.path_pen())?;
            self.metrics.line_count += 1;
            return Ok(());
        }
        if scope.per_point_guidelines {
            self.paint_guideline_line(a, b, &pen, scope, bounds)?;
            self.metrics.line_count += 1;
            return Ok(());
        }
        let brush = self.material_brush(pen.brush, bounds, scope.transform)?;
        let transformed = scope.transform.bounds(bounds)?;
        let transform = NativeSceneBuilder::identity_transform();
        if pen.dash {
            let stroke = wire::Stroke {
                struct_size: wire::Stroke::WIRE_SIZE as u32,
                kind: SCENE_STROKE_POLYLINE,
                flags: POLYLINE_FLAG_WPF_JOIN_SEMANTICS
                    | if scope.aliased {
                        POLYLINE_FLAG_EDGE_ALIASED
                    } else {
                        0
                    },
                point_count: 2,
                dash_interval_count: pen.intervals.len() as u64,
                color: WHITE,
                transform,
                stroke_thickness: pen.thickness as f32,
                miter_limit: pen.miter_limit.max(1.0) as f32,
                dash_offset: pen.offset,
                start_cap: pen.start,
                end_cap: pen.end,
                line_join: pen.join,
                dash_cap: pen.dash_cap,
                ..Default::default()
            };
            self.builder
                .draw_strokes(
                    &[stroke],
                    &[point(a), point(b)],
                    &pen.intervals,
                    &[brush],
                    transformed,
                    SCENE_NO_INDEX,
                )
                .map_err(builder_error)?;
        } else {
            let primitive = wire::GeometryPrimitive {
                kind: GEOMETRY_LINE,
                flags: (if scope.aliased {
                    PRIMITIVE_FLAG_EDGE_ALIASED
                } else {
                    0
                }) | (pen.start << PRIMITIVE_START_CAP_SHIFT)
                    | (pen.end << PRIMITIVE_END_CAP_SHIFT),
                p0: point(a),
                p1: point(b),
                stroke_thickness: pen.thickness as f32,
                color: WHITE,
                transform,
                ..Default::default()
            };
            self.builder
                .draw_geometry(&[primitive], &[brush], transformed, SCENE_NO_INDEX)
                .map_err(builder_error)?;
        }
        self.metrics.line_count += 1;
        Ok(())
    }

    fn degenerate_line(&mut self, [x, y]: [f64; 2], pen: Pen, scope: Scope) -> Result<()> {
        if pen.start == STROKE_CAP_FLAT && pen.end == STROKE_CAP_FLAT {
            return Ok(());
        }
        let half = pen.thickness * 0.5;
        let left = x - if pen.start == STROKE_CAP_FLAT {
            0.0
        } else {
            half
        };
        let right = x + if pen.end == STROKE_CAP_FLAT {
            0.0
        } else {
            half
        };
        let bounds = [left, y - half, right - left, pen.thickness];
        if bounds[2] <= 0.0 || bounds[3] <= 0.0 || !finite_f32(&bounds) {
            return Err(MilStatus::InvalidGraph);
        }
        if self.is_sampled_brush(pen.brush) {
            self.paint_sampled_line_pen(pen.brush, bounds, [[x, y]; 2], scope, pen.path_pen())?;
            self.metrics.line_count += 1;
            return Ok(());
        }
        let brush = self.material_brush(pen.brush, bounds, scope.transform)?;
        if !degenerate_dash_visible(&pen.intervals, pen.offset)? {
            return Ok(());
        }
        let mut primitives = [wire::GeometryPrimitive::default(); 2];
        let mut count = 0;
        for (start, cap) in [(true, pen.start), (false, pen.end)] {
            if cap == STROKE_CAP_FLAT {
                continue;
            }
            primitives[count] = wire::GeometryPrimitive {
                kind: GEOMETRY_PATH_CAP,
                flags: (if scope.aliased {
                    PRIMITIVE_FLAG_EDGE_ALIASED
                } else {
                    0
                }) | (cap << PRIMITIVE_START_CAP_SHIFT),
                p0: point([x, y]),
                p1: point([1.0, 0.0]),
                p2: point([if start { 1.0 } else { 0.0 }, 0.0]),
                stroke_thickness: pen.thickness as f32,
                color: WHITE,
                transform: NativeSceneBuilder::identity_transform(),
                ..Default::default()
            };
            count += 1;
        }
        self.builder
            .draw_geometry(
                &primitives[..count],
                &[brush; 2][..count],
                scope.transform.bounds(bounds)?,
                SCENE_NO_INDEX,
            )
            .map_err(builder_error)?;
        self.metrics.line_count += 1;
        Ok(())
    }
}

pub(super) struct Pen {
    pub brush: u32,
    pub thickness: f64,
    pub miter_limit: f64,
    pub dash: bool,
    pub intervals: Vec<f64>,
    pub offset: f64,
    pub start: u32,
    pub end: u32,
    pub dash_cap: u32,
    pub join: u32,
}

impl Pen {
    pub(super) fn path_pen(&self) -> path_geometry::MilPathPen<'_> {
        path_geometry::MilPathPen {
            thickness: self.thickness,
            miter_limit: self.miter_limit,
            dash_offset: self.offset,
            start_cap: self.start,
            end_cap: self.end,
            dash_cap: self.dash_cap,
            line_join: self.join,
            dash_intervals: &self.intervals,
        }
    }
}

fn degenerate_dash_visible(intervals: &[f64], mut offset: f64) -> Result<bool> {
    if intervals.is_empty() {
        return Ok(true);
    }
    let count = if intervals.len() & 1 == 0 {
        intervals.len()
    } else {
        intervals
            .len()
            .checked_mul(2)
            .ok_or(MilStatus::UnsupportedCommand)?
    };
    let mut length = 0.0;
    for index in 0..count {
        let interval = intervals[index % intervals.len()];
        if length > f64::MAX - interval {
            return Err(MilStatus::UnsupportedCommand);
        }
        length += interval;
    }
    if !length.is_finite() || length <= 0.0 {
        return Err(MilStatus::UnsupportedCommand);
    }
    offset %= length;
    if !offset.is_finite() {
        return Err(MilStatus::UnsupportedCommand);
    }
    if offset < 0.0 {
        offset += length;
    }
    let mut index = 0;
    let mut end = intervals[0];
    while index + 1 < count && end < offset {
        index += 1;
        end += intervals[index % intervals.len()];
    }
    Ok(index & 1 == 0)
}
fn line_stroke_bounds(a: [f64; 2], b: [f64; 2], pen: &Pen) -> Result<[f64; 4]> {
    let [dx, dy] = [b[0] - a[0], b[1] - a[1]];
    let length = dx.hypot(dy);
    if !length.is_finite() || length <= 0.0 {
        return Err(MilStatus::InvalidGraph);
    }
    let half = pen.thickness * 0.5;
    let [ux, uy] = [dx / length, dy / length];
    let [nx, ny] = [-uy * half, ux * half];
    let [mut left, mut top, mut right, mut bottom] = [
        f64::INFINITY,
        f64::INFINITY,
        f64::NEG_INFINITY,
        f64::NEG_INFINITY,
    ];
    let mut include = |x: f64, y: f64| {
        if x < left {
            left = x;
        }
        if y < top {
            top = y;
        }
        if x > right {
            right = x;
        }
        if y > bottom {
            bottom = y;
        }
    };
    for [x, y] in [a, b] {
        include(x - nx, y - ny);
        include(x + nx, y + ny);
    }
    for ([x, y], out, cap) in [(a, -1.0, pen.start), (b, 1.0, pen.end)] {
        match cap {
            STROKE_CAP_ROUND => {
                include(x - half, y - half);
                include(x + half, y + half);
            }
            STROKE_CAP_SQUARE => {
                let [x, y] = [x + out * ux * half, y + out * uy * half];
                include(x - nx, y - ny);
                include(x + nx, y + ny);
            }
            STROKE_CAP_TRIANGLE => include(x + out * ux * half, y + out * uy * half),
            _ => {}
        }
    }
    let bounds = [left, top, right - left, bottom - top];
    if !finite_f32(&bounds) || bounds[2] < 0.0 || bounds[3] < 0.0 {
        return Err(MilStatus::InvalidGraph);
    }
    Ok(bounds)
}

fn check_padding(view: MilCommandView<'_>, offset: usize) -> Result<()> {
    if view.word(offset)? == 0 {
        Ok(())
    } else {
        Err(MilStatus::MalformedBatch)
    }
}
fn point([x, y]: [f64; 2]) -> wire::Point {
    wire::Point {
        x: x as f32,
        y: y as f32,
    }
}
fn line_segment(a: [f64; 2], b: [f64; 2]) -> wire::PathSegment {
    wire::PathSegment {
        p0: point(a),
        p1: point(b),
        kind: PATH_SEGMENT_LINE,
        ..Default::default()
    }
}
fn arc_segment(
    a: [f64; 2],
    b: [f64; 2],
    center: [f64; 2],
    radii: [f64; 2],
    start: f32,
) -> wire::PathSegment {
    wire::PathSegment {
        p0: point(a),
        p1: point(b),
        p2: point(center),
        p3: point(radii),
        kind: PATH_SEGMENT_ARC,
        pad0: start.to_bits(),
        pad1: (std::f32::consts::PI * 0.5_f32).to_bits(),
        pad2: 0,
    }
}
fn rounded_path([left, top, w, h]: [f64; 4], [rx, ry]: [f64; 2]) -> [wire::PathSegment; 8] {
    let (right, bottom) = (left + w, top + h);
    let r = [
        rx.clamp(0.0, (right - left) * 0.5),
        ry.clamp(0.0, (bottom - top) * 0.5),
    ];
    let [rx, ry] = r;
    let pi = std::f32::consts::PI;
    let half = pi * 0.5;
    [
        arc_segment(
            [left, top + ry],
            [left + rx, top],
            [left + rx, top + ry],
            r,
            pi,
        ),
        line_segment([left + rx, top], [right - rx, top]),
        arc_segment(
            [right - rx, top],
            [right, top + ry],
            [right - rx, top + ry],
            r,
            pi + half,
        ),
        line_segment([right, top + ry], [right, bottom - ry]),
        arc_segment(
            [right, bottom - ry],
            [right - rx, bottom],
            [right - rx, bottom - ry],
            r,
            0.0,
        ),
        line_segment([right - rx, bottom], [left + rx, bottom]),
        arc_segment(
            [left + rx, bottom],
            [left, bottom - ry],
            [left + rx, bottom - ry],
            r,
            half,
        ),
        line_segment([left, bottom - ry], [left, top + ry]),
    ]
}
