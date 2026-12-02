use super::*;
use crate::native_geometry::NativeDirect2dGeometry;
use layers::Scope;

pub(super) struct GlyphCapture<'a> {
    owner: &'a Direct2dRenderTarget,
    serial: u64,
    pub target: Direct2dGlyphTarget,
    pub rendering: Option<Direct2dTextRenderingParameters>,
    source_coverage: bool,
}

impl Drop for GlyphCapture<'_> {
    fn drop(&mut self) {
        let mut recorder = self
            .owner
            .recorder
            .lock()
            .unwrap_or_else(|error| error.into_inner());
        if recorder.glyph_serial == self.serial {
            recorder.glyph_capture = None;
            recorder.glyph_prepared = false;
        }
    }
}

enum PreparedDraw {
    Empty,
    Mesh(Direct2dPreparedGlyphCoverage),
    Path {
        coverage: Direct2dPreparedPathCoverage,
        bounds: wire::ImageRect,
    },
    Geometry(drawing::CapturedGeometry),
}

impl Direct2dRenderTarget {
    /// Record the original selected font and positioned run into this target
    /// generation. Font realization executes outside the recorder lock.
    pub fn draw_original_glyph_run(
        &self,
        font: &Direct2dPreparedFont,
        run: Direct2dGlyphRun<'_>,
        baseline: [f32; 2],
        brush: &Direct2dBrush,
        measuring: Direct2dMeasuringMode,
    ) -> Direct2dResult<()> {
        let Some(capture) =
            GlyphCapture::begin(self, baseline, true, || validate_original_run(font, run))?
        else {
            return Ok(());
        };
        let draw = capture.prepare(font, run, measuring, false);
        capture.publish(|recorder, target| {
            recorder.append_glyph_draw(draw?, brush, &self.factory, target)
        })
    }

    /// Replay the same positioned source through a realized bitmap brush.
    pub fn draw_original_glyph_run_with_bitmap_brush(
        &self,
        font: &Direct2dPreparedFont,
        run: Direct2dGlyphRun<'_>,
        baseline: [f32; 2],
        brush: &Direct2dBitmapBrush,
        measuring: Direct2dMeasuringMode,
    ) -> Direct2dResult<()> {
        let Some(capture) =
            GlyphCapture::begin(self, baseline, true, || validate_original_run(font, run))?
        else {
            return Ok(());
        };
        let draw = capture
            .prepare(font, run, measuring, true)
            .and_then(|draw| match draw {
                PreparedDraw::Empty => Ok(None),
                PreparedDraw::Geometry(geometry) => Ok(Some((geometry, brush.capture(self)?))),
                _ => Err(D::Failure),
            });
        capture.publish(|recorder, target| {
            let Some((geometry, paint)) = draw? else {
                return Ok(());
            };
            let path = geometry.clip_path(target.transform, glyph_antialias(target));
            let mask = recorder
                .builder
                .add_vector_clip_mask(&[path], &geometry.segments, &[], 1.0, false)
                .map_err(builder_error)?;
            recorder.append_bitmap_brush_draw(&paint, geometry.local_edges, mask)
        })
    }
}

fn validate_original_run(
    font: &Direct2dPreparedFont,
    run: Direct2dGlyphRun<'_>,
) -> Direct2dResult<bool> {
    if !run.em_size.is_finite()
        || run.em_size <= 0.0
        || !Arc::ptr_eq(font.source().face(), run.face)
        || run.indices.len() > (1 << 20)
        || run.advances.is_some_and(|values| {
            values.len() != run.indices.len() || values.iter().any(|value| !value.is_finite())
        })
        || run.offsets.is_some_and(|values| {
            values.len() != run.indices.len()
                || values.iter().any(|value| {
                    !value.advance_offset.is_finite() || !value.ascender_offset.is_finite()
                })
        })
    {
        return Err(D::InvalidArgument);
    }
    Ok(!run.indices.is_empty())
}

impl<'a> GlyphCapture<'a> {
    pub(super) fn begin(
        owner: &'a Direct2dRenderTarget,
        baseline: [f32; 2],
        prepared: bool,
        validate: impl FnOnce() -> Direct2dResult<bool>,
    ) -> Direct2dResult<Option<Self>> {
        let mut recorder = locked(&owner.recorder)?;
        recorder.can_draw()?;
        if !baseline.into_iter().all(f32::is_finite) {
            return recorder.latch(D::InvalidArgument);
        }
        if !validate().or_else(|error| recorder.latch(error))? {
            return Ok(None);
        }
        let serial = recorder
            .glyph_serial
            .checked_add(1)
            .ok_or(D::OutOfMemory)
            .or_else(|error| recorder.latch(error))?;
        let state = recorder.state.description;
        let source_coverage = prepared && recorder.source_coverage_scope();
        recorder.glyph_serial = serial;
        recorder.glyph_capture = Some(serial);
        recorder.glyph_prepared = prepared;
        Ok(Some(Self {
            owner,
            serial,
            target: Direct2dGlyphTarget {
                identity: owner.identity.clone(),
                generation: recorder.builder.generation(),
                transform: state.transform,
                baseline,
                pixels: recorder.pixel_size,
                dpi: recorder.dpi,
                format: recorder.pixel_format,
                antialias: state.text_antialias,
                tags: state.tags,
                units: Direct2dUnitMode::Dips,
                blend: Direct2dPrimitiveBlend::SourceOver,
            },
            rendering: recorder.state.text.as_deref().cloned(),
            source_coverage,
        }))
    }

    fn prepare(
        &self,
        font: &Direct2dPreparedFont,
        run: Direct2dGlyphRun<'_>,
        measuring: Direct2dMeasuringMode,
        bitmap_brush: bool,
    ) -> Direct2dResult<PreparedDraw> {
        let request = Direct2dOriginalGlyphRequest::capture(
            font.source().clone(),
            run,
            measuring,
            self.rendering.clone(),
            self.target.clone(),
        )?;
        if let Some(error) = locked(&self.owner.recorder)?.failure {
            return Err(error);
        }
        let prepared = font.prepare(request)?;
        if prepared.segments().is_empty() {
            return Ok(PreparedDraw::Empty);
        }
        if self.source_coverage {
            if let Some(coverage) = prepared.prepare_coverage()? {
                if !bitmap_brush && valid_coverage_mesh(&coverage, self.target.pixels) {
                    return Ok(PreparedDraw::Mesh(coverage));
                }
            }
        }
        let geometry = NativeDirect2dGeometry::from_path(prepared.fill_geometry()?);
        let Some(geometry) = drawing::capture_geometry(&geometry, self.target.transform)? else {
            return Ok(PreparedDraw::Empty);
        };
        if self.source_coverage
            && !bitmap_brush
            && self.target.antialias == Direct2dTextAntialiasMode::Grayscale
        {
            if let Some(coverage) = prepared.prepare_path_coverage()? {
                return Ok(PreparedDraw::Path {
                    coverage,
                    bounds: geometry.target,
                });
            }
        }
        Ok(PreparedDraw::Geometry(geometry))
    }

    pub(super) fn publish(
        self,
        operation: impl FnOnce(&mut Recorder, &Direct2dGlyphTarget) -> Direct2dResult<()>,
    ) -> Direct2dResult<()> {
        let mut recorder = locked(&self.owner.recorder)?;
        if recorder.glyph_capture != Some(self.serial)
            || recorder.builder.generation() != self.target.generation
            || !Arc::ptr_eq(&self.owner.identity, &self.target.identity)
        {
            return Err(D::WrongState);
        }
        recorder.glyph_capture = None;
        recorder.can_draw()?;
        operation(&mut recorder, &self.target).or_else(|error| recorder.latch(error))
    }
}

impl Recorder {
    fn source_coverage_scope(&self) -> bool {
        self.scopes.iter().all(|scope| match scope {
            Scope::Clip { antialiased, .. } => !antialiased,
            Scope::Layer {
                bounds,
                source_coverage,
                ..
            } => {
                *source_coverage
                    && bounds.x <= 0.0
                    && bounds.y <= 0.0
                    && (f64::from(bounds.x) + f64::from(bounds.width)) * f64::from(self.dpi[0])
                        / 96.0
                        >= f64::from(self.pixel_size[0])
                    && (f64::from(bounds.y) + f64::from(bounds.height)) * f64::from(self.dpi[1])
                        / 96.0
                        >= f64::from(self.pixel_size[1])
            }
        })
    }

    fn append_glyph_draw(
        &mut self,
        draw: PreparedDraw,
        brush: &Direct2dBrush,
        factory: &Direct2dFactory,
        target: &Direct2dGlyphTarget,
    ) -> Direct2dResult<()> {
        if matches!(draw, PreparedDraw::Empty) {
            return Ok(());
        }
        let count = self.next_draw_count()?;
        let paint = brush
            .realize(factory, target.transform, false)?
            .append(&mut self.builder)?;
        match draw {
            PreparedDraw::Empty => return Ok(()),
            PreparedDraw::Mesh(coverage) => {
                let mut brushes = Vec::new();
                brushes
                    .try_reserve_exact(coverage.meshes.len())
                    .map_err(|_| D::OutOfMemory)?;
                brushes.resize(coverage.meshes.len(), paint);
                self.builder
                    .draw_source_coverage(
                        &coverage.meshes,
                        &coverage.vertices,
                        &brushes,
                        coverage.bounds,
                        &coverage.frame,
                        NO_INDEX,
                    )
                    .map_err(builder_error)?;
            }
            PreparedDraw::Path { coverage, bounds } => {
                self.builder
                    .draw_source_paths(
                        &[coverage.path],
                        &coverage.segments,
                        &[paint],
                        bounds,
                        &coverage.frame,
                        NO_INDEX,
                    )
                    .map_err(builder_error)?;
            }
            PreparedDraw::Geometry(geometry) => {
                return self.append_filled_geometry(
                    geometry,
                    paint,
                    NO_INDEX,
                    target.transform,
                    glyph_antialias(target),
                );
            }
        }
        self.draw_count = count;
        Ok(())
    }
}

fn valid_coverage_mesh(coverage: &Direct2dPreparedGlyphCoverage, size: [u32; 2]) -> bool {
    valid_image_size(size)
        && !coverage.meshes.is_empty()
        && coverage.vertices.iter().all(|vertex| {
            vertex.position.x >= 0.0
                && vertex.position.x <= size[0] as f32
                && vertex.position.y >= 0.0
                && vertex.position.y <= size[1] as f32
        })
}

pub(super) fn glyph_antialias(target: &Direct2dGlyphTarget) -> Direct2dAntialiasMode {
    if target.antialias == Direct2dTextAntialiasMode::Aliased {
        Direct2dAntialiasMode::Aliased
    } else {
        Direct2dAntialiasMode::PerPrimitive
    }
}
