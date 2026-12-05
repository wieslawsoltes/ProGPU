//! DrawGlyphRun straight from the original provider's outline sink.
use super::{
    glyph_target::{GlyphCapture, glyph_antialias},
    text::{Direct2dCapturedOutlineRun, validate_rendering_parameters},
    *,
};
use crate::native_geometry::NativeDirect2dGeometry;

impl Direct2dRenderTarget {
    /// Capture the exact source face's original outline with the caller's
    /// already-positioned glyphs. Measuring mode remains source draw metadata.
    pub fn draw_glyph_run(
        &self,
        run: Direct2dGlyphRun<'_>,
        baseline: [f32; 2],
        brush: &Direct2dBrush,
        _measuring: Direct2dMeasuringMode,
    ) -> Direct2dResult<()> {
        let Some((capture, run)) = begin(self, run, baseline)? else {
            return Ok(());
        };
        let draw = capture_outline(self, &capture, &run).and_then(|shape| {
            if !brush.factory().same(&self.factory) {
                return Err(D::WrongFactory);
            }
            drawing::capture_geometry(&shape, capture.target.transform)
        });
        capture.publish(|recorder, target| {
            let Some(geometry) = draw? else {
                return Ok(());
            };
            let paint = brush
                .realize(&self.factory, target.transform, false)?
                .append(&mut recorder.builder)?;
            recorder.append_filled_geometry(
                geometry,
                paint,
                NO_INDEX,
                target.transform,
                glyph_antialias(target),
            )
        })
    }

    /// Use the same provider outline and the ordinary bitmap brush geometry.
    pub fn draw_glyph_run_with_bitmap_brush(
        &self,
        run: Direct2dGlyphRun<'_>,
        baseline: [f32; 2],
        brush: &Direct2dBitmapBrush,
        _measuring: Direct2dMeasuringMode,
    ) -> Direct2dResult<()> {
        let Some((capture, run)) = begin(self, run, baseline)? else {
            return Ok(());
        };
        let draw = capture_outline(self, &capture, &run).and_then(|shape| {
            let Some(geometry) = drawing::capture_geometry(&shape, capture.target.transform)?
            else {
                return Ok(None);
            };
            Ok(Some((geometry, brush.capture(self)?)))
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

fn begin<'a>(
    owner: &'a Direct2dRenderTarget,
    run: Direct2dGlyphRun<'_>,
    baseline: [f32; 2],
) -> Direct2dResult<Option<(GlyphCapture<'a>, Direct2dCapturedOutlineRun)>> {
    let mut frozen = None;
    let capture = GlyphCapture::begin(owner, baseline, false, || {
        let run = Direct2dCapturedOutlineRun::capture(run)?;
        let have_glyphs = !run.is_empty();
        frozen = Some(run);
        Ok(have_glyphs)
    })?;
    Ok(capture.zip(frozen))
}

fn capture_outline(
    owner: &Direct2dRenderTarget,
    capture: &GlyphCapture<'_>,
    run: &Direct2dCapturedOutlineRun,
) -> Direct2dResult<NativeDirect2dGeometry> {
    validate_rendering_parameters(capture.rendering.as_ref())?;
    if let Some(error) = locked(&owner.recorder)?.failure {
        return Err(error);
    }
    let path = NativeDirect2dGeometry::from_path(run.outline()?);
    let [x, y] = capture.target.baseline;
    let baseline = wire_transform(Affine([1.0, 0.0, 0.0, 1.0, x, y]));
    NativeDirect2dGeometry::transformed(path, baseline).map_err(drawing::geometry_error)
}
