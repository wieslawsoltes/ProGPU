//! Native scene glyph resources and original MIL preprocessing/placement.
use super::{super::compile::Affine, *};
use crate::{
    native_scene::{
        NO_INDEX, NativeSceneSaveOptions,
        wire::{WireRecord, constants::*},
    },
    path::Segment,
};

const WHITE: wire::Color = wire::Color {
    r: 1.0,
    g: 1.0,
    b: 1.0,
    a: 1.0,
};

#[derive(Clone, Copy)]
pub(in crate::native_scene::mil) struct GlyphScope {
    pub transform: [f64; 6],
    pub dpi: [f64; 2],
    pub text_rendering: u32,
    pub text_hinting: u32,
    pub preserve_baseline: bool,
    pub has_guidelines: bool,
    pub clear_type_enabled: bool,
    pub subpixel_text_disabled: bool,
}

impl MilGlyphRun {
    /// Validate the actual prepared physical source before any mask or
    /// guideline command can publish from the selected generation.
    pub(in crate::native_scene::mil) fn admit_hinted_scope(&self, scope: GlyphScope) -> Result<()> {
        if let Some(binding) = &self.hinted {
            let [a, b, c, d, x, y] = scope.transform;
            if scope.dpi[0] != scope.dpi[1]
                || scope.dpi[0] as f32 != binding.source.dpi_scale()
                || [a, b, c, d] != [1.0, 0.0, 0.0, 1.0]
                || !x.is_finite()
                || !y.is_finite()
                || scope.has_guidelines
                || binding.positioned_indices.len() != self.glyph_indices.len()
            {
                return Err(MilStatus::UnsupportedCommand);
            }
        }
        Ok(())
    }
}

/// Material paint consumes this isolated white coverage over the real run
/// extent. Caller resolves any uniform source guideline before calling.
pub(in crate::native_scene::mil) fn prepare_spatial_glyph_mask(
    parent: &mut NativeSceneBuilder,
    run: &MilGlyphRun,
    handle: u32,
    mut scope: GlyphScope,
    material_transform: [f64; 6],
) -> Result<Option<wire::Layer>> {
    run.admit_hinted_scope(scope)?;
    if scope.dpi[0] != scope.dpi[1] {
        return Err(MilStatus::UnsupportedCommand);
    }
    let [a, b, c, d, _, _] = scope.transform;
    if a * d - b * c == 0.0 {
        return Ok(None);
    }
    if run.bounds[2] <= 0.0 || run.bounds[3] <= 0.0 {
        return Err(MilStatus::UnsupportedCommand);
    }
    let bounds = Affine(material_transform).bounds(run.bounds)?;
    if !scope.transform.into_iter().all(fits_f32) {
        return Err(MilStatus::InvalidGraph);
    }
    let [m11, m12, m21, m22, m31, m32] = scope.transform.map(|v| v as f32);
    let transform = wire::Affine2d {
        m11,
        m12,
        m21,
        m22,
        m31,
        m32,
    };
    let mut scene = NativeSceneBuilder::new(parent.scene_id(), parent.generation())
        .map_err(|_| MilStatus::InvalidGraph)?;
    let state = scene
        .add_state(wire::State {
            transform,
            ..NativeSceneBuilder::identity_state()
        })
        .map_err(|_| MilStatus::InvalidGraph)?;
    scene
        .save(state, NativeSceneSaveOptions::default())
        .map_err(|_| MilStatus::InvalidGraph)?;
    scope.subpixel_text_disabled = true;
    if scope.text_rendering != 1 {
        scope.text_rendering = 2;
    }
    GlyphSceneCache::default().append(&mut scene, run, handle, scope, WHITE, 1.0)?;
    scene.restore().map_err(|_| MilStatus::InvalidGraph)?;
    let (scene, _) = scene.build().map_err(|_| MilStatus::InvalidGraph)?;
    let mask = parent
        .add_picture_mask(
            wire::LayerPictureMask {
                bounds,
                transform: NativeSceneBuilder::identity_transform(),
                opacity: 1.0,
                ..Default::default()
            },
            &scene,
        )
        .map_err(|_| MilStatus::InvalidGraph)?;
    Ok(Some(wire::Layer {
        struct_size: wire::Layer::WIRE_SIZE as u32,
        flags: SCENE_LAYER_FORCE_ISOLATION | SCENE_LAYER_BOUNDS,
        bounds,
        opacity: 1.0,
        blend_mode: BLEND_SRC_OVER,
        mask_resource_index: mask,
        effect_resource_index: NO_INDEX,
        ..Default::default()
    }))
}

#[derive(Default)]
pub(in crate::native_scene::mil) struct GlyphSceneCache {
    resources: HashMap<(u32, u32), SceneGlyphResource>,
}

struct SceneGlyphResource {
    resource_index: Option<u32>,
    first_outline: HashMap<u16, u32>,
}

impl GlyphSceneCache {
    /// Append the actual retained source and preserve the original target-size
    /// cache key, original local positions and source ink hit bounds.
    pub(in crate::native_scene::mil) fn append(
        &mut self,
        builder: &mut NativeSceneBuilder,
        run: &MilGlyphRun,
        handle: u32,
        scope: GlyphScope,
        mut color: wire::Color,
        opacity: f64,
    ) -> Result<()> {
        if scope.dpi[0] != scope.dpi[1] || run.flags & SIDEWAYS != 0 {
            return Err(MilStatus::UnsupportedCommand);
        }
        let font = run.font.as_ref().ok_or(MilStatus::InvalidHandle)?;
        let dpi = scope.dpi[0] as f32;
        let scale = affine_scale(scope.transform).ok_or(MilStatus::InvalidGraph)?;
        if !dpi.is_finite() || dpi <= 0.0 {
            return Err(MilStatus::InvalidGraph);
        }
        run.admit_hinted_scope(scope)?;
        let hinted = run.hinted.as_ref();
        let raster_size = if hinted.is_some() {
            1.0
        } else {
            (run.em_size * dpi * scale).clamp(4.0, 128.0)
        };
        let key = (handle, raster_size.to_bits());
        if !self.resources.contains_key(&key) {
            self.resources
                .try_reserve(1)
                .map_err(|_| MilStatus::CapacityExceeded)?;
            let resource = if let Some(hinted) = hinted {
                prepare_hinted(builder, hinted)?
            } else {
                prepare_design(builder, run, &font.face, raster_size)?
            };
            self.resources.insert(key, resource);
        }
        let resource = &self.resources[&key];
        let Some(resource_index) = resource.resource_index else {
            return Ok(());
        };

        let bold = font.style_simulations & 1 != 0;
        let italic = font.style_simulations & 2 != 0;
        let passes = if bold { 2 } else { 1 };
        let mut glyphs = reserved(run.glyph_indices.len() * passes)?;
        let mut cursor = 0.0;
        for (index, &glyph) in run.glyph_indices.iter().enumerate() {
            let source = run.position(index, cursor);
            if let Some(hinted) = hinted {
                let occurrence = hinted.positioned_indices[index] as usize;
                let outline = hinted.source.records().positioned_outline_indices[occurrence];
                if outline != NATIVE_HINTED_NO_OUTLINE {
                    if !finite_point(project(source, scope.transform)) {
                        return Err(MilStatus::InvalidGraph);
                    }
                    glyphs.push(positioned(outline, source, 1.0, 0.0, 0.0));
                }
            } else {
                let (phase, position) = place(source, scope, raster_size, dpi);
                if let Some(&first) = resource.first_outline.get(&glyph) {
                    for pass in 0..passes {
                        glyphs.push(positioned(
                            first + phase,
                            position,
                            run.em_size * dpi / raster_size,
                            pass as f32 * run.em_size * 0.035,
                            if italic { 0.22 } else { 0.0 },
                        ));
                    }
                }
            }
            cursor += run.advances[index];
        }
        if glyphs.is_empty() {
            return Ok(());
        }
        color.a *= opacity as f32;
        let rendering = if scope.text_rendering == 1 {
            SCENE_TEXT_ALIASED
        } else if !scope.subpixel_text_disabled
            && (scope.text_rendering == 3
                || (scope.text_rendering == 0 && scope.clear_type_enabled))
        {
            SCENE_TEXT_CLEARTYPE
        } else {
            SCENE_TEXT_GRAYSCALE
        };
        let style = builder
            .add_text_style(&wire::TextStyle {
                color,
                text_rendering_mode: rendering,
                ..Default::default()
            })
            .map_err(|_| MilStatus::InvalidGraph)?;
        let world = Affine(scope.transform);
        let mut bounds = world.bounds(run.bounds)?;
        if bounds.width == 0.0 || bounds.height == 0.0 {
            let em = run.em_size;
            let fallback_width = f64::from(em).max(f64::from(cursor).abs() + f64::from(em) * 2.0);
            bounds = world.bounds([
                f64::from(run.origin[0] - em),
                f64::from(run.origin[1] - em * 2.0),
                fallback_width,
                f64::from(em * 3.0),
            ])?;
        }
        let [x, y, width, height] = run.bounds.map(|value| value as f32);
        let local = wire::ImageRect {
            x,
            y,
            width,
            height,
        };
        builder
            .draw_glyph_run(
                resource_index,
                &glyphs,
                bounds,
                NO_INDEX,
                style,
                Some(local),
            )
            .map_err(|_| MilStatus::InvalidGraph)
    }
}

fn prepare_hinted(
    builder: &mut NativeSceneBuilder,
    binding: &HintedBinding,
) -> Result<SceneGlyphResource> {
    let source = &binding.source;
    let mut outlines = reserved(source.outlines().len())?;
    for outline in source.outlines() {
        let [min_x, min_y, max_x, max_y] = outline.bounds;
        outlines.push(wire::GlyphOutline {
            segment_offset: outline.segment_offset as u64,
            segment_count: outline.segment_count as u64,
            min_x,
            min_y,
            max_x,
            max_y,
            raster_scale: outline.raster_scale,
            subpixel_x: outline.subpixel_x,
        });
    }
    let mut segments = reserved(source.segments().len())?;
    segments.extend(source.segments().iter().map(wire_segment));
    Ok(SceneGlyphResource {
        resource_index: append_resource(builder, &outlines, &segments)?,
        first_outline: HashMap::new(),
    })
}

fn prepare_design(
    builder: &mut NativeSceneBuilder,
    run: &MilGlyphRun,
    face: &SfntFace,
    raster_size: f32,
) -> Result<SceneGlyphResource> {
    let metrics = face
        .header_metrics()
        .filter(|h| h.units_per_em != 0)
        .ok_or(MilStatus::InvalidGraph)?;
    let mut outlines = reserved(run.glyph_indices.len() * 4)?;
    let mut segments = Vec::new();
    let mut first_outline = HashMap::new();
    first_outline
        .try_reserve(run.glyph_indices.len())
        .map_err(|_| MilStatus::CapacityExceeded)?;
    for &glyph in run.indices() {
        if first_outline.contains_key(&glyph) {
            continue;
        }
        let original = face
            .glyph_data(glyph)
            .ok_or(MilStatus::UnsupportedCommand)?;
        if original.bytes.is_empty() {
            continue;
        }
        let requirements = face
            .expanded_requirements(glyph)
            .map_err(|_| MilStatus::UnsupportedCommand)?;
        if requirements.path_segment_count == 0 {
            continue;
        }
        let shape = face.glyph_outline(glyph).map_err(|error| match error {
            crate::font::FontError::Capacity => MilStatus::CapacityExceeded,
            _ => MilStatus::UnsupportedCommand,
        })?;
        let [min_x, min_y, max_x, max_y] = original.bounds.map(f32::from);
        if shape.points().len() != requirements.point_count as usize
            || shape.segments().len() != requirements.path_segment_count as usize
            || max_x <= min_x
            || max_y <= min_y
        {
            return Err(MilStatus::UnsupportedCommand);
        }
        let offset = segments.len() as u64;
        segments
            .try_reserve(shape.segments().len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        segments.extend(shape.segments().iter().map(wire_segment));
        first_outline.insert(glyph, outlines.len() as u32);
        for phase in 0..4 {
            outlines.push(wire::GlyphOutline {
                segment_offset: offset,
                segment_count: u64::from(requirements.path_segment_count),
                min_x,
                min_y,
                max_x,
                max_y,
                raster_scale: raster_size / f32::from(metrics.units_per_em),
                subpixel_x: phase as f32 * 0.25,
            });
        }
    }
    Ok(SceneGlyphResource {
        resource_index: append_resource(builder, &outlines, &segments)?,
        first_outline,
    })
}

fn append_resource(
    builder: &mut NativeSceneBuilder,
    outlines: &[wire::GlyphOutline],
    segments: &[wire::PathSegment],
) -> Result<Option<u32>> {
    if outlines.is_empty() {
        return Ok(None);
    }
    builder
        .add_glyph_outlines(outlines, segments)
        .map(Some)
        .map_err(|_| MilStatus::InvalidGraph)
}

fn positioned(
    outline: u32,
    position: [f32; 2],
    scale: f32,
    bold: f32,
    italic: f32,
) -> wire::PositionedGlyph {
    wire::PositionedGlyph {
        outline_index: outline,
        position: point(position),
        basis_x: point([1.0, 0.0]),
        basis_y: point([0.0, 1.0]),
        color: WHITE,
        atlas_to_logical_scale: scale,
        bold_offset: bold,
        italic_skew: italic,
        ..Default::default()
    }
}

fn wire_segment(segment: &Segment) -> wire::PathSegment {
    let [p0, p1, p2, p3] = segment.points.map(point);
    let [pad0, pad1, pad2] = segment.parameters;
    wire::PathSegment {
        p0,
        p1,
        p2,
        p3,
        kind: segment.kind,
        pad0,
        pad1,
        pad2,
    }
}

fn point([x, y]: [f32; 2]) -> wire::Point {
    wire::Point { x, y }
}

fn project(point: [f32; 2], transform: [f64; 6]) -> [f32; 2] {
    let [x, y] = point.map(f64::from);
    let [a, b, c, d, tx, ty] = transform;
    [(x * a + y * c + tx) as f32, (x * b + y * d + ty) as f32]
}

fn place(source: [f32; 2], scope: GlyphScope, raster_size: f32, dpi: f32) -> (u32, [f32; 2]) {
    let [a, b, c, d, x, y] = scope.transform;
    if scope.text_hinting == 2 || b.abs() > 0.0001 || c.abs() > 0.0001 || a < 0.0 || d < 0.0 {
        return (0, source);
    }
    let determinant = a * d - b * c;
    if !determinant.is_finite() || determinant == 0.0 {
        return (0, source);
    }
    let reciprocal = 1.0 / determinant;
    let inverse = [
        d * reciprocal,
        -b * reciprocal,
        -c * reciprocal,
        a * reciprocal,
        (c * y - x * d) * reciprocal,
        (x * b - a * y) * reciprocal,
    ];
    if !inverse.into_iter().all(fits_f32) {
        return (0, source);
    }
    let [mut x, mut y] = project(source, scope.transform).map(|value| value * dpi);
    let mut phase = 0;
    if raster_size <= 24.0 {
        let mut integer = f64::from(x).floor();
        phase = ((f64::from(x) - integer) * 4.0).round_ties_even() as u32;
        if phase == 4 {
            integer += 1.0;
            phase = 0;
        }
        x = integer as f32;
    } else {
        x = x.round_ties_even();
    }
    if !scope.preserve_baseline {
        y = y.round_ties_even();
    }
    (phase, project([x / dpi, y / dpi], inverse))
}

fn affine_scale([a, b, c, d, _, _]: [f64; 6]) -> Option<f32> {
    let xx = a * a + b * b;
    let xy = a * c + b * d;
    let yy = c * c + d * d;
    let difference = (xx - yy) * 0.5;
    let eigenvalue = (xx + yy) * 0.5 + difference.hypot(xy);
    if !eigenvalue.is_finite() || eigenvalue <= 0.0 {
        return None;
    }
    let scale = eigenvalue.sqrt();
    (fits_f32(scale) && scale > 0.0).then_some(scale as f32)
}
