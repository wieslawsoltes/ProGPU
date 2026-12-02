//! Original retained MIL scene publication and visual traversal.
use super::{
    visuals::{Visual, VisualBounds},
    *,
};
use crate::native_scene::{
    NativeSceneBuildError, NativeSceneHitTestOpacityMode, NativeSceneLayerHitTestMode,
    NativeSceneSaveOptions, wire::constants::*,
};
use std::collections::HashSet;

mod cache;
mod captures;
mod drawing_bounds;
mod filter_effects;
mod fixed_stroke;
mod geometry_tree;
mod guideline_shapes;
mod guidelines;
mod images;
mod paint;
mod shader;
mod shape_replay;
mod tile_masks;
mod tiles;

/// Select the original VisualBrush capture scope for the scene build.
pub const VISUAL_BRUSH: u32 = 1;
/// Request the original retained source-geometry hit-test index.
pub const HIT_TEST_INDEX: u32 = 2;

/// Inputs for one coherent retained scene build and guideline update.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct MilSceneBuildRequest {
    /// Scene-build mode. Accepts zero, `VISUAL_BRUSH` or `HIT_TEST_INDEX`.
    pub flags: u32,
    /// Handle of the actual selected render target.
    pub target: u32,
    /// Nonzero source identity written into the native scene header.
    pub scene_id: u64,
    /// Nonzero source generation written into the native scene header.
    pub generation: u64,
    /// Physical pixels per logical unit on the X and Y axes.
    pub dpi_scale: [f64; 2],
    /// Original monotonic timestamp used by dynamic guideline evaluation.
    pub monotonic_time_nanoseconds: u64,
    /// Nonzero request identity. Reuse requires the exact same request.
    pub request_serial: u64,
}
impl Default for MilSceneBuildRequest {
    fn default() -> Self {
        Self {
            flags: 0,
            target: 0,
            scene_id: 0,
            generation: 0,
            dpi_scale: [1.0; 2],
            monotonic_time_nanoseconds: 0,
            request_serial: 0,
        }
    }
}
impl MilSceneBuildRequest {
    fn validate(self) -> Result<()> {
        if self.flags > HIT_TEST_INDEX
            || self.target == 0
            || self.scene_id == 0
            || self.generation == 0
            || self.request_serial == 0
            || !self
                .dpi_scale
                .into_iter()
                .all(|dpi| dpi.is_finite() && dpi > 0.0 && dpi <= 65_536.0)
        {
            return Err(MilStatus::InvalidArgument);
        }
        Ok(())
    }
}

/// Source lowering counts for one compiled MIL scene.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct MilSceneMetrics {
    /// Number of visited source visuals.
    pub visual_count: u32,
    /// Source rectangles counted during lowering.
    pub rectangle_count: u32,
    /// Source ellipses counted during lowering.
    pub ellipse_count: u32,
    /// Source rounded rectangles counted during lowering.
    pub rounded_rectangle_count: u32,
    /// Source lines counted during lowering.
    pub line_count: u32,
    /// Number of brushes published in the scene inventory.
    pub brush_count: u32,
    /// Deepest visited visual scope.
    pub maximum_visual_depth: u32,
    /// Size of the complete native scene stream in bytes.
    pub stream_bytes: u64,
}

/// Owned native scene generation and the target metadata selected for it.
#[derive(Clone, Debug)]
pub struct MilSceneBuild {
    /// Admitted native scene and its immutable retained source packet.
    pub scene: Arc<NativeScene>,
    /// Snapshot of the target and root selected by the build.
    pub target: MilTargetSnapshot,
    /// Source lowering counts for the frozen generation.
    pub metrics: MilSceneMetrics,
    /// Request serial used to produce this scene, or zero for a legacy build.
    pub request_serial: u64,
    /// Whether the original guideline runtime requests a later cycle.
    pub needs_more_cycles: bool,
    /// Next monotonic guideline deadline in nanoseconds.
    pub next_due_time_nanoseconds: u64,
    external_images: Arc<[MilExternalImageRequirement]>,
}
impl MilSceneBuild {
    /// Borrow the complete original-format native scene stream.
    pub fn bytes(&self) -> &[u8] {
        self.scene.envelope().bytes()
    }
    /// External sources in the binding order declared by this frozen scene.
    pub fn external_images(&self) -> &[MilExternalImageRequirement] {
        &self.external_images
    }

    /// Bind one actual selected view per declared source handle in channel order.
    #[cfg(feature = "gpu")]
    pub fn bind_external_images(
        &self,
        device: &wgpu::Device,
        images: &[(
            u32,
            crate::native_scene::engine_resources::NativeImageTexture,
        )],
    ) -> std::result::Result<
        crate::native_scene::engine_resources::NativeExternalImages,
        crate::Error,
    > {
        use crate::native_scene::engine_resources::{
            NativeExternalImageBinding, NativeExternalImages,
        };
        if self.external_images.len() != images.len() {
            return Err(crate::Error::InvalidInput);
        }
        let mut bindings = Vec::new();
        bindings
            .try_reserve_exact(images.len())
            .map_err(|_| crate::Error::Capacity)?;
        for (requirement, (handle, image)) in self.external_images.iter().zip(images) {
            if requirement.handle != *handle {
                return Err(crate::Error::InvalidInput);
            }
            bindings.push(NativeExternalImageBinding {
                info: requirement.image,
                image: image.clone(),
            });
        }
        NativeExternalImages::new(device, bindings)
    }
    /// Capacity is checked before any caller-owned bytes are changed.
    pub fn copy_into(&self, output: &mut [u8]) -> Result<usize> {
        let bytes = self.bytes();
        output
            .get_mut(..bytes.len())
            .ok_or(MilStatus::CapacityExceeded)?
            .copy_from_slice(bytes);
        Ok(bytes.len())
    }

    /// Submit the exact owned channel scene and the source target's clear color
    /// into a caller-selected actual native attachment.
    #[cfg(feature = "gpu")]
    pub async fn render(
        &self,
        renderer: &mut crate::native_scene::engine_gpu::NativeSceneRenderer,
        mut frame: crate::native_scene::execution::NativeSceneFrame,
        resource_scope: u64,
        target: crate::native_scene::engine_gpu::NativeRenderAttachment,
        external: crate::native_scene::engine_resources::NativeExternalImages,
    ) -> std::result::Result<crate::native_scene::engine_gpu::NativeSceneRenderMetrics, crate::Error>
    {
        if !self
            .external_images
            .iter()
            .map(|requirement| requirement.image)
            .eq(external.metadata().iter().copied())
        {
            return Err(crate::Error::InvalidInput);
        }
        let header = self.scene.envelope().header();
        frame.scene_id = header.scene_id;
        frame.generation = header.generation;
        frame.clear_color = self.target.clear;
        renderer
            .render(self.scene.clone(), frame, resource_scope, target, external)
            .await
    }
}

pub(super) struct BuildCache {
    request: MilSceneBuildRequest,
    output: MilSceneBuild,
}
impl MilChannel {
    /// Compile the selected target and commit guideline state after successful lowering.
    pub fn build_scene(&mut self, request: MilSceneBuildRequest) -> Result<MilSceneBuild> {
        request.validate()?;
        if let Some(cache) = &self.build_cache {
            if cache.request.request_serial == request.request_serial {
                return if cache.request == request {
                    Ok(cache.output.clone())
                } else {
                    Err(MilStatus::InvalidArgument)
                };
            }
        }
        let frame = super::guidelines::GuidelineFrame::new(
            self.guideline_runtime.candidate()?,
            request.dpi_scale,
            request.monotonic_time_nanoseconds,
            request.flags & VISUAL_BRUSH != 0,
        );
        let (output, frame) = self.compile_scene(request, Some(frame))?;
        self.guideline_runtime = frame.expect("requested guideline frame").runtime;
        self.build_cache = Some(BuildCache {
            request,
            output: output.clone(),
        });
        Ok(output)
    }

    /// Compile a legacy DPI-one scene without advancing the guideline runtime.
    pub fn build_scene_legacy(
        &self,
        target: u32,
        scene_id: u64,
        generation: u64,
    ) -> Result<MilSceneBuild> {
        if scene_id == 0 || generation == 0 {
            return Err(MilStatus::InvalidArgument);
        }
        let (output, _) = self.compile_scene(
            MilSceneBuildRequest {
                target,
                scene_id,
                generation,
                ..Default::default()
            },
            None,
        )?;
        Ok(output)
    }

    fn compile_scene(
        &self,
        request: MilSceneBuildRequest,
        guideline_frame: Option<super::guidelines::GuidelineFrame>,
    ) -> Result<(MilSceneBuild, Option<super::guidelines::GuidelineFrame>)> {
        let target = self.target_snapshot(request.target)?;
        let mut compiler = Compiler {
            graph: &self.graph,
            builder: NativeSceneBuilder::new(request.scene_id, request.generation)
                .map_err(builder_error)?,
            brushes: HashMap::new(),
            images: HashMap::new(),
            geometry_clips: geometry_tree::ClipInventory::default(),
            glyphs: glyphs::GlyphSceneCache::default(),
            metrics: MilSceneMetrics::default(),
            active_visuals: HashSet::new(),
            active_drawings: HashSet::new(),
            hit_owners: request.flags & HIT_TEST_INDEX != 0,
            dpi: request.dpi_scale,
            has_request: request.request_serial != 0,
            guideline_frame,
            visual_brush_depth: usize::from(request.flags & VISUAL_BRUSH != 0),
            cache_brush_scope: 0,
            capture_depth: 0,
            sampled_capture_depth: 0,
        };
        let external_images = compiler.declare_external_images()?;
        if target.root != 0
            && (!target.window.has_window_surface || target.window.rendering_enabled)
        {
            let mut root = Scope::default();
            if request.request_serial != 0 && request.flags & VISUAL_BRUSH == 0 {
                root.source_history = effects::MilShaderTransformHistory::root(request.dpi_scale);
            }
            compiler.append_visual(target.root, root, 1)?;
        }
        if compiler.hit_owners {
            compiler
                .builder
                .add_recorded_hit_test_index(NativeSceneHitTestOpacityMode::SourceGeometry)
                .map_err(builder_error)?;
        }
        let (bytes, metrics) = compiler.builder.build().map_err(builder_error)?;
        compiler.metrics.brush_count = metrics.brush_count;
        compiler.metrics.stream_bytes = metrics.stream_bytes;
        let scene = Arc::new(NativeScene::new(bytes).map_err(|_| MilStatus::InvalidGraph)?);
        let next_due_time_nanoseconds = compiler.guideline_frame.as_ref().map_or(
            0,
            super::guidelines::GuidelineFrame::next_due_time_nanoseconds,
        );
        let needs_more_cycles = compiler
            .guideline_frame
            .as_ref()
            .is_some_and(|frame| frame.needs_more_cycles);
        Ok((
            MilSceneBuild {
                scene,
                target,
                metrics: compiler.metrics,
                request_serial: request.request_serial,
                needs_more_cycles,
                next_due_time_nanoseconds,
                external_images: external_images.into(),
            },
            compiler.guideline_frame,
        ))
    }
}

fn builder_error(error: NativeSceneBuildError) -> MilStatus {
    match error {
        NativeSceneBuildError::OutOfMemory | NativeSceneBuildError::CapacityExceeded => {
            MilStatus::CapacityExceeded
        }
        NativeSceneBuildError::UnsupportedHitTest => MilStatus::UnsupportedCommand,
        _ => MilStatus::InvalidGraph,
    }
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub(super) struct Affine(pub(super) [f64; 6]);
impl Default for Affine {
    fn default() -> Self {
        Self([1.0, 0.0, 0.0, 1.0, 0.0, 0.0])
    }
}
impl Affine {
    fn translate(x: f64, y: f64) -> Self {
        Self([1.0, 0.0, 0.0, 1.0, x, y])
    }
    pub(super) fn compose(self, after: Self) -> Self {
        let [a, b, c, d, e, f] = self.0;
        let [m, n, o, p, q, r] = after.0;
        Self([
            a * m + b * o,
            a * n + b * p,
            c * m + d * o,
            c * n + d * p,
            e * m + f * o + q,
            e * n + f * p + r,
        ])
    }
    fn compose_wpf(self, after: Self) -> Self {
        let [a, b, c, d, e, f] = self.0.map(|v| v as f32);
        let [m, n, o, p, q, r] = after.0.map(|v| v as f32);
        Self(
            [
                a * m + b * o,
                a * n + b * p,
                c * m + d * o,
                c * n + d * p,
                e * m + f * o + q,
                e * n + f * p + r,
            ]
            .map(f64::from),
        )
    }
    pub(super) fn wire(self) -> Result<wire::Affine2d> {
        if !finite_f32(&self.0) {
            return Err(MilStatus::InvalidGraph);
        }
        let [m11, m12, m21, m22, m31, m32] = self.0.map(|v| v as f32);
        Ok(wire::Affine2d {
            m11,
            m12,
            m21,
            m22,
            m31,
            m32,
        })
    }
    fn quantized(self) -> Result<Self> {
        self.wire()?;
        Ok(Self(self.0.map(|v| f64::from(v as f32))))
    }
    pub(super) fn map(self, [x, y]: [f64; 2]) -> [f64; 2] {
        let [a, b, c, d, e, f] = self.0;
        [x * a + y * c + e, x * b + y * d + f]
    }
    pub(super) fn inverse(self) -> Option<Self> {
        let [a, b, c, d, x, y] = self.0;
        let determinant = a * d - b * c;
        if !determinant.is_finite() || determinant == 0.0 {
            return None;
        }
        let reciprocal = 1.0 / determinant;
        let result = [
            d * reciprocal,
            -b * reciprocal,
            -c * reciprocal,
            a * reciprocal,
            (c * y - x * d) * reciprocal,
            (x * b - a * y) * reciprocal,
        ];
        finite_f32(&result).then_some(Self(result))
    }
    fn axis_aligned(self) -> bool {
        let [a, b, c, d, ..] = self.0;
        (b == 0.0 && c == 0.0) || (a == 0.0 && d == 0.0)
    }
    fn collapsed(self) -> bool {
        let [a, b, c, d, ..] = self.0;
        a * d - b * c == 0.0
    }
    pub(super) fn bounds(self, [x, y, w, h]: [f64; 4]) -> Result<wire::ImageRect> {
        let points = [[x, y], [x + w, y], [x + w, y + h], [x, y + h]].map(|p| self.map(p));
        if points.iter().any(|point| !finite(point)) {
            return Err(MilStatus::InvalidGraph);
        }
        let [mut left, mut top] = points[0];
        let (mut right, mut bottom) = (left, top);
        for [x, y] in points {
            if x < left {
                left = x;
            }
            if x >= right {
                right = x;
            }
            if y < top {
                top = y;
            }
            if y >= bottom {
                bottom = y;
            }
        }
        rect([left, top, right - left, bottom - top]).map_err(|_| MilStatus::InvalidGraph)
    }
}

impl ResourceGraph {
    pub(super) fn transform(&self, handle: u32) -> Result<Affine> {
        self.transform_at(handle, &mut [0; MAX_VISUAL_DEPTH], 0)
    }
    fn transform_at(
        &self,
        handle: u32,
        stack: &mut [u32; MAX_VISUAL_DEPTH],
        depth: usize,
    ) -> Result<Affine> {
        use MilCommand::*;
        if handle == 0 {
            return Ok(Affine::default());
        }
        if depth == stack.len() || stack[..depth].contains(&handle) {
            return Err(MilStatus::InvalidGraph);
        }
        let record = self.typed_record(handle, is_transform)?;
        let view = record.view();
        if view.kind == TransformGroup {
            stack[depth] = handle;
            let mut matrix = Affine::default();
            for &child in record.dependencies.iter() {
                matrix = matrix.compose_wpf(self.transform_at(child, stack, depth + 1)?);
            }
            return Ok(matrix);
        }
        if view.kind == MatrixTransform {
            let animation = view.word(56)?;
            let raw = if animation == 0 {
                view.doubles(8)?
            } else {
                self.record(animation, TYPE_MATRIX)?.view().doubles(8)?
            };
            return Affine(raw).quantized();
        }
        let (count, animation_offset) = match view.kind {
            TranslateTransform => (2, 24),
            RotateTransform => (3, 32),
            ScaleTransform | SkewTransform => (4, 40),
            _ => return Err(MilStatus::InvalidGraph),
        };
        let mut values = [0.0; 4];
        for (i, value) in values[..count].iter_mut().enumerate() {
            *value = self.animated_double(
                view.double(8 + i * 8)?,
                view.word(animation_offset + i * 4)?,
            )?;
        }
        if !finite_f32(&values) {
            return Err(MilStatus::InvalidGraph);
        }
        let [first, second, cx, cy] = values.map(|v| v as f32);
        if view.kind == TranslateTransform {
            return Ok(Affine::translate(f64::from(first), f64::from(second)));
        }
        // This is the ordinary original WPF render transform evaluation. Raw
        // typed primitive values stay stored for separate source-shader proof.
        let radians = |degrees: f64| (degrees % 360.0) as f32 * std::f32::consts::PI / 180.0_f32;
        let (core, center) = match view.kind {
            ScaleTransform => ([first, 0.0, 0.0, second, 0.0, 0.0], [cx, cy]),
            SkewTransform => (
                [
                    1.0,
                    radians(values[1]).tan(),
                    radians(values[0]).tan(),
                    1.0,
                    0.0,
                    0.0,
                ],
                [cx, cy],
            ),
            RotateTransform => {
                let angle = radians(values[0]);
                let (sine, cosine) = (angle.sin(), angle.cos());
                ([cosine, sine, -sine, cosine, 0.0, 0.0], [second, cx])
            }
            _ => return Err(MilStatus::InvalidGraph),
        };
        let [x, y] = center.map(f64::from);
        Affine::translate(-x, -y)
            .compose_wpf(Affine(core.map(f64::from)))
            .compose_wpf(Affine::translate(x, y))
            .quantized()
    }
}

#[derive(Clone, Copy)]
struct Scope {
    transform: Affine,
    opacity: f64,
    clip: Option<wire::ImageRect>,
    geometry_clip: Option<geometry_tree::SourceClip>,
    source_history: Option<effects::MilShaderTransformHistory>,
    source_clip: source_transforms::MilShaderClipHistory,
    source_mask_proven: bool,
    guidelines: Option<u32>,
    per_point_guidelines: bool,
    aliased: bool,
    sampling: u32,
    clear_type: bool,
    subpixel_text_disabled: bool,
    text_rendering: u32,
    text_hinting: u32,
}
impl Default for Scope {
    fn default() -> Self {
        Self {
            transform: Default::default(),
            opacity: 1.0,
            clip: None,
            geometry_clip: None,
            source_history: None,
            source_clip: Default::default(),
            source_mask_proven: true,
            guidelines: None,
            per_point_guidelines: false,
            aliased: false,
            sampling: IMAGE_SAMPLING_LINEAR,
            clear_type: false,
            subpixel_text_disabled: false,
            text_rendering: 0,
            text_hinting: 0,
        }
    }
}

struct Compiler<'a> {
    graph: &'a ResourceGraph,
    builder: NativeSceneBuilder,
    brushes: HashMap<u32, u32>,
    images: HashMap<u32, u32>,
    geometry_clips: geometry_tree::ClipInventory,
    glyphs: glyphs::GlyphSceneCache,
    metrics: MilSceneMetrics,
    active_visuals: HashSet<u32>,
    active_drawings: HashSet<u32>,
    hit_owners: bool,
    dpi: [f64; 2],
    has_request: bool,
    guideline_frame: Option<super::guidelines::GuidelineFrame>,
    visual_brush_depth: usize,
    cache_brush_scope: u64,
    capture_depth: usize,
    sampled_capture_depth: usize,
}
impl Compiler<'_> {
    fn with_independent_clips<T>(
        &mut self,
        paint: impl FnOnce(&mut Self) -> Result<T>,
    ) -> Result<T> {
        let parent = std::mem::take(&mut self.geometry_clips);
        let result = paint(self);
        self.geometry_clips = parent;
        result
    }

    fn with_visual_brush<T>(&mut self, paint: impl FnOnce(&mut Self) -> Result<T>) -> Result<T> {
        if self.visual_brush_depth >= MAX_VISUAL_DEPTH {
            return Err(MilStatus::InvalidGraph);
        }
        self.visual_brush_depth += 1;
        let hit = std::mem::replace(&mut self.hit_owners, false);
        let previous = self
            .guideline_frame
            .as_mut()
            .map(|frame| frame.set_visual_brush(true));
        let result = paint(self);
        self.visual_brush_depth -= 1;
        self.hit_owners = hit;
        if let (Some(frame), Some(previous)) = (&mut self.guideline_frame, previous) {
            frame.set_visual_brush(previous);
        }
        result
    }

    fn append_visual(&mut self, handle: u32, parent: Scope, depth: usize) -> Result<()> {
        if self
            .graph
            .visibilities
            .get(&handle)
            .is_some_and(|&state| state != MilVisualVisibility::Visible)
        {
            return Ok(());
        }
        if depth == 0
            || depth > MAX_VISUAL_DEPTH
            || self.active_visuals.len() >= MAX_VISUAL_DEPTH
            || self.active_visuals.contains(&handle)
        {
            return Err(MilStatus::InvalidGraph);
        }
        self.active_visuals
            .try_reserve(1)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        self.active_visuals.insert(handle);
        let visual = self.graph.visual(handle)?.clone();
        let result = self.visual_content(handle, &visual, parent, depth);
        self.active_visuals.remove(&handle);
        result
    }

    fn visual_content(
        &mut self,
        handle: u32,
        visual: &Visual,
        parent: Scope,
        depth: usize,
    ) -> Result<()> {
        let mut scope = parent;
        let viewport = self.graph.resources[&handle].kind == TYPE_VIEWPORT_3D_VISUAL;
        if viewport && self.sampled_capture_depth != 0 {
            return Err(MilStatus::UnsupportedCommand);
        }
        let mut offset = visual.offset;
        if visual.scroll_enabled {
            if !scope.transform.axis_aligned() {
                return Err(MilStatus::UnsupportedCommand);
            }
            let bounds = scope.transform.bounds(visual.scroll_clip)?;
            let x = bounds.x.ceil();
            let y = bounds.y.ceil();
            let right = (bounds.x + bounds.width).floor();
            let bottom = (bounds.y + bounds.height).floor();
            scope.intersect(wire::ImageRect {
                x,
                y,
                width: (right - x).max(0.0),
                height: (bottom - y).max(0.0),
            });
            let world = scope
                .transform
                .map(offset.map(|value| f64::from(value as f32)));
            let pixel = world.map(|value| f64::from((value as f32).floor()));
            let inverse = scope.transform.inverse().ok_or(MilStatus::InvalidGraph)?;
            offset = inverse.map(pixel).map(|value| f64::from(value as f32));
        }
        scope.source_history = self.graph.source_shader_history(
            parent.source_history,
            visual.transform,
            offset,
            self.visual_brush_depth == 0 && !visual.scroll_enabled && visual.cache == 0,
        );
        if visual.scroll_enabled {
            scope.source_clip.invalidate();
        }
        let offset = Affine::translate(offset[0], offset[1]);
        scope.transform = self
            .graph
            .transform(visual.transform)?
            .compose(offset)
            .compose(parent.transform);
        if self.sampled_capture_depth != 0 && self.visual_brush_depth == 0 {
            let source = scope.source_history.ok_or(MilStatus::UnsupportedCommand)?;
            scope.transform = Affine(source.physical.map(f64::from));
        }
        scope.guidelines = None;
        scope.per_point_guidelines = false;
        guidelines::apply_static(
            &mut self.builder,
            &mut scope,
            [&visual.guidelines[0], &visual.guidelines[1]],
            visual.cache != 0,
        )?;
        let spatial = self.is_spatial_brush(visual.mask);
        let uniform = if spatial {
            1.0
        } else {
            self.uniform_mask(visual.mask)?
        };
        let local_opacity = visual.opacity * uniform;
        scope.opacity = admit_opacity(parent.opacity * local_opacity)?;
        scope.apply_visual_options(visual.options);
        self.visual_clip(&mut scope, visual.clip)?;
        self.record_visual_visit(depth);

        let spatial_mask = spatial.then_some(visual.mask);
        if self.graph.is_filter_effect(visual.effect) {
            let mask = if visual.cache == 0 {
                spatial_mask
                    .map(|brush| self.visual_spatial_mask(brush, visual, scope))
                    .transpose()?
            } else {
                None
            };
            let plan =
                self.plan_visual_filter(visual, scope, parent.opacity, visual.cache != 0, mask)?;
            self.save_scope(plan.content, Default::default())?;
            plan.push(&mut self.builder)?;
            self.with_independent_clips(|compiler| {
                compiler.paint_cached_visual(handle, visual, plan.content, depth, spatial_mask)
            })?;
            plan.pop(&mut self.builder)?;
            return self.builder.restore().map_err(builder_error);
        }
        if visual.effect != 0 {
            let plan = self.plan_visual_shader(handle, visual, scope, parent.opacity, depth)?;
            self.save_scope(plan.content, Default::default())?;
            plan.push(&mut self.builder)?;
            if !plan.detached {
                self.with_independent_clips(|compiler| {
                    compiler.paint_cached_visual(handle, visual, plan.content, depth, spatial_mask)
                })?;
            }
            plan.pop(&mut self.builder)?;
            return self.builder.restore().map_err(builder_error);
        }
        let composite = if visual.cache == 0 && (local_opacity != 1.0 || spatial) {
            match visual.source_bounds {
                VisualBounds::Extent(bounds) => Some((
                    scope.transform.bounds(bounds)?,
                    spatial_mask
                        .map(|brush| self.visual_spatial_mask(brush, visual, scope))
                        .transpose()?,
                )),
                _ if spatial => return Err(MilStatus::UnsupportedCommand),
                _ => None,
            }
        } else {
            None
        };
        if composite.is_some() {
            scope.opacity = parent.opacity;
        }
        let isolate_clip = viewport && scope.geometry_clip.is_some() && visual.cache == 0;
        let mut content = scope;
        if isolate_clip {
            content.clear_output_clip();
        }
        let mut outer = content;
        if visual.cache != 0 {
            outer.geometry_clip = None;
            if outer.per_point_guidelines || visual.guidelines.iter().any(|axis| axis.len() > 1) {
                outer.guidelines = None;
            }
        }
        self.save_scope(outer, Default::default())?;
        if let Some((bounds, mask)) = composite {
            self.isolate(bounds, local_opacity, mask)?;
        }
        if isolate_clip {
            let mut layer = wire::Layer {
                flags: SCENE_LAYER_FORCE_ISOLATION,
                opacity: 1.0,
                blend_mode: BLEND_SRC_OVER,
                effect_resource_index: SCENE_NO_INDEX,
                ..Default::default()
            };
            self.attach_output_clip(&mut layer, scope)?;
            self.builder.push_layer(layer).map_err(builder_error)?;
        }
        if isolate_clip {
            self.with_independent_clips(|compiler| {
                compiler.paint_cached_visual(handle, visual, content, depth, spatial_mask)
            })?;
        } else {
            self.paint_cached_visual(handle, visual, content, depth, spatial_mask)?;
        }
        if isolate_clip {
            self.builder.pop_layer().map_err(builder_error)?;
        }
        if composite.is_some() {
            self.builder.pop_layer().map_err(builder_error)?;
        }
        self.builder.restore().map_err(builder_error)
    }

    fn paint_cached_visual(
        &mut self,
        handle: u32,
        visual: &Visual,
        content: Scope,
        depth: usize,
        opacity_brush: Option<u32>,
    ) -> Result<()> {
        let cache = self.push_visual_cache(handle, visual, content, opacity_brush)?;
        if !cache.skip {
            if cache.pushed {
                self.with_independent_clips(|compiler| {
                    compiler.paint_visual_payload(handle, visual, cache.content, depth)
                })?;
            } else {
                self.paint_visual_payload(handle, visual, cache.content, depth)?;
            }
        }
        cache.restore(&mut self.builder)
    }

    fn visual_spatial_mask(&mut self, brush: u32, visual: &Visual, scope: Scope) -> Result<u32> {
        let VisualBounds::Extent(bounds) = visual.source_bounds else {
            return Err(MilStatus::UnsupportedCommand);
        };
        self.spatial_opacity_mask(brush, bounds, scope, None, None)
    }

    fn record_visual_visit(&mut self, depth: usize) {
        self.metrics.visual_count += 1;
        self.metrics.maximum_visual_depth = self.metrics.maximum_visual_depth.max(depth as u32);
    }

    fn paint_visual_payload(
        &mut self,
        handle: u32,
        visual: &Visual,
        scope: Scope,
        depth: usize,
    ) -> Result<()> {
        if self.hit_owners {
            self.builder
                .set_hit_test_owner(Some(i32::from_ne_bytes(handle.to_ne_bytes())))
                .map_err(builder_error)?;
        }
        let hit_scope = self.hit_owners && self.graph.point_rectangles.contains_key(&handle);
        if hit_scope {
            let entry = self.graph.point_rectangles[&handle];
            self.save_scope(
                scope,
                NativeSceneSaveOptions {
                    local_hit_rectangle: Some(rect(entry.rectangle)?),
                    point_only_rectangle: true,
                    empty_point_region: entry.is_empty,
                    ..Default::default()
                },
            )?;
        }
        if self.graph.resources[&handle].kind == TYPE_VIEWPORT_3D_VISUAL {
            self.graph.append_viewport3d_content(
                handle,
                scope.transform.0,
                scope.opacity,
                scope.clip,
                scope.guidelines.is_some() || scope.geometry_clip.is_some(),
                &mut self.builder,
            )?;
        }
        if visual.content != 0 {
            let graph = self.graph;
            if let Some(owner) = graph.render_data_owner(visual.content)? {
                self.append_render_data(owner, Some((visual.content, owner)), scope)?;
            }
        }
        if hit_scope {
            self.builder.restore().map_err(builder_error)?;
        }
        if self.hit_owners {
            self.builder
                .set_hit_test_owner(None)
                .map_err(builder_error)?;
        }
        for &child in &visual.children {
            self.append_visual(child, scope, depth + 1)?;
        }
        Ok(())
    }

    fn save_scope(&mut self, scope: Scope, source: NativeSceneSaveOptions) -> Result<()> {
        let state = self
            .builder
            .add_state(scope.wire()?)
            .map_err(builder_error)?;
        self.builder.save(state, source).map_err(builder_error)
    }

    fn isolate(&mut self, bounds: wire::ImageRect, opacity: f64, mask: Option<u32>) -> Result<()> {
        let layer = wire::Layer {
            flags: SCENE_LAYER_FORCE_ISOLATION
                | SCENE_LAYER_BOUNDS
                | SCENE_LAYER_LINEAR_BYTE_OPACITY,
            opacity: opacity as f32,
            blend_mode: BLEND_SRC_OVER,
            mask_resource_index: mask.unwrap_or(SCENE_NO_INDEX),
            effect_resource_index: SCENE_NO_INDEX,
            bounds,
            ..Default::default()
        };
        let input = match (self.hit_owners, mask.is_some()) {
            (true, true) => NativeSceneLayerHitTestMode::SourceOpacityMask,
            (true, false) => NativeSceneLayerHitTestMode::SourceOpacity,
            (false, _) => NativeSceneLayerHitTestMode::Unspecified,
        };
        self.builder
            .push_layer_with_source(layer, input, None)
            .map_err(builder_error)
    }

    fn uniform_mask(&self, handle: u32) -> Result<f64> {
        if handle == 0 {
            return Ok(1.0);
        }
        let (rgba, opacity) = self.graph.solid_brush(handle)?;
        admit_opacity(opacity * f64::from(rgba.a))
    }

    fn clip_geometry(&mut self, scope: &mut Scope, handle: u32) -> Result<()> {
        if handle == 0 {
            return Ok(());
        }
        if self
            .graph
            .resources
            .get(&handle)
            .is_some_and(|resource| resource.kind == TYPE_RECTANGLE_GEOMETRY)
        {
            let view = self.graph.record(handle, TYPE_RECTANGLE_GEOMETRY)?.view();
            let (rectangle, radii, matrix) = self.fixed_rectangle(view)?;
            let matrix = matrix.compose(scope.transform);
            if (radii[0] == 0.0 || radii[1] == 0.0) && matrix.axis_aligned() {
                scope.intersect(matrix.bounds(rectangle)?);
                return Ok(());
            }
        }
        let previous = scope.geometry_clip.map(|clip| clip.resource);
        self.clip_source_geometry(scope, handle)?;
        if scope.geometry_clip.map(|clip| clip.resource) != previous {
            scope.source_mask_proven = false;
        }
        Ok(())
    }

    fn visual_clip(&mut self, scope: &mut Scope, handle: u32) -> Result<()> {
        if handle == 0 {
            return Ok(());
        }
        let prior_mask = scope.geometry_clip.map(|clip| clip.resource);
        let prior_proof = scope.source_mask_proven;
        self.clip_geometry(scope, handle)?;
        if scope.geometry_clip.map(|clip| clip.resource) != prior_mask {
            scope.source_mask_proven = prior_proof
                && scope
                    .source_history
                    .is_some_and(|history| history.matches_world(scope.transform.0, self.dpi));
            return Ok(());
        }
        if self
            .graph
            .resources
            .get(&handle)
            .is_some_and(|entry| entry.kind == TYPE_RECTANGLE_GEOMETRY)
        {
            let view = self.graph.record(handle, TYPE_RECTANGLE_GEOMETRY)?.view();
            let (bounds, radii, matrix) = self.fixed_rectangle(view)?;
            if (radii[0] == 0.0 || radii[1] == 0.0)
                && matrix.compose(scope.transform).axis_aligned()
            {
                match self.graph.extend_source_shader_clip(
                    &mut scope.source_clip,
                    scope.source_history,
                    view.word(56)?,
                    bounds,
                ) {
                    Ok(()) => {}
                    Err(MilStatus::UnsupportedCommand) => scope.source_clip.invalidate(),
                    Err(error) => return Err(error),
                }
            }
        }
        Ok(())
    }
}

impl Scope {
    fn apply_visual_options(&mut self, options: visuals::VisualOptions) {
        if options.flags & 1 != 0 && options.bitmap_scaling != 0 {
            self.sampling = match options.bitmap_scaling {
                3 => IMAGE_SAMPLING_NEAREST,
                2 => IMAGE_SAMPLING_FANT,
                _ => IMAGE_SAMPLING_LINEAR,
            };
        }
        if options.flags & 2 != 0 {
            self.aliased = options.edge_mode != 0;
        }
        if options.flags & 8 != 0 {
            self.clear_type = options.clear_type != 0;
        }
        if options.flags & 16 != 0 {
            self.text_rendering = options.text_rendering;
        }
        if options.flags & 32 != 0 {
            self.text_hinting = options.text_hinting;
        }
    }

    fn clear_output_clip(&mut self) {
        self.clip = None;
        self.geometry_clip = None;
        self.source_clip = Default::default();
        self.source_mask_proven = true;
    }

    fn without_output_coverage(mut self) -> Self {
        self.opacity = 1.0;
        self.clear_output_clip();
        self.guidelines = None;
        self.per_point_guidelines = false;
        self
    }

    fn wire(self) -> Result<wire::State> {
        let mut state = NativeSceneBuilder::identity_state();
        state.transform = self.transform.wire()?;
        state.opacity = self.opacity as f32;
        if let Some(clip) = self.clip {
            state.flags |= SCENE_STATE_CLIP_RECT;
            state.clip_rect = clip;
        }
        if let Some(clip) = self.geometry_clip {
            state.flags |= SCENE_STATE_MASK;
            state.mask_resource_index = clip.resource;
        }
        if let Some(guidelines) = self.guidelines {
            state.flags |= SCENE_STATE_GUIDELINE_SET;
            state.guideline_resource_index = guidelines;
        }
        Ok(state)
    }
    fn intersect(&mut self, rect: wire::ImageRect) {
        self.clip = Some(if let Some(old) = self.clip {
            let max = |a, b| if a < b { b } else { a };
            let min = |a, b| if b < a { b } else { a };
            let x = max(old.x, rect.x);
            let y = max(old.y, rect.y);
            let right = min(old.x + old.width, rect.x + rect.width);
            let bottom = min(old.y + old.height, rect.y + rect.height);
            wire::ImageRect {
                x,
                y,
                width: (right - x).max(0.0),
                height: (bottom - y).max(0.0),
            }
        } else {
            rect
        });
    }
}
fn admit_opacity(opacity: f64) -> Result<f64> {
    if (0.0..=1.0).contains(&opacity) {
        Ok(opacity)
    } else {
        Err(MilStatus::InvalidGraph)
    }
}
fn rect([x, y, width, height]: [f64; 4]) -> Result<wire::ImageRect> {
    if !finite_f32(&[x, y, width, height]) || width < 0.0 || height < 0.0 {
        return Err(MilStatus::MalformedBatch);
    }
    Ok(wire::ImageRect {
        x: x as f32,
        y: y as f32,
        width: width as f32,
        height: height as f32,
    })
}

const FNV_OFFSET: u64 = 14_695_981_039_346_656_037;

fn hash_slice(hash: &mut u64, bytes: &[u8]) {
    for &byte in bytes {
        *hash = (*hash ^ u64::from(byte)).wrapping_mul(1_099_511_628_211);
    }
}

fn finish_hash(hash: u64) -> u64 {
    hash.max(1)
}
