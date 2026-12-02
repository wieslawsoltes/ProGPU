//! Ordinary DirectWrite outline capture from the exact selected face callback.
use super::{prepare::geometry_error, *};
use crate::native_geometry::{
    NativeFillMode, NativePathRecorder, NativePathRecordingError, NativeRecordedPath,
    NativeSimplifiedGeometrySink, Point,
};

/// The original GetGlyphRunOutline arguments. The source receives the owned
/// array snapshot, the raw sideways value and the derived right-to-left bit.
#[derive(Clone, Copy, Debug)]
pub struct Direct2dSourceOutlineGlyphs<'a> {
    /// Source glyph em size in drawing units.
    pub em_size: f32,
    /// Source glyph indices in drawing order.
    pub indices: &'a [u16],
    /// Original explicit advances, when supplied.
    pub advances: Option<&'a [f32]>,
    /// Original explicit offsets, when supplied.
    pub offsets: Option<&'a [Direct2dGlyphOffset]>,
    /// Original integer selector for sideways orientation.
    pub sideways: i32,
    /// Direction derived from the parity of the original bidirectional level.
    pub right_to_left: bool,
}

/// Original simplified geometry sink, including the single close transition.
pub trait Direct2dSourceOutlineSink: NativeSimplifiedGeometrySink {
    /// Finish the outline transcript and publish the completed geometry.
    fn close(&mut self) -> Direct2dResult<()>;
}

pub(in crate::native_scene::direct2d) struct Direct2dCapturedOutlineRun {
    face: Arc<dyn Direct2dSourceFontFace>,
    positions: CapturedPositions,
    em_size: f32,
    sideways: i32,
    right_to_left: bool,
}

impl Direct2dCapturedOutlineRun {
    pub(in crate::native_scene::direct2d) fn capture(
        run: Direct2dGlyphRun<'_>,
    ) -> Direct2dResult<Self> {
        if !run.em_size.is_finite() || run.em_size <= 0.0 {
            return Err(D::InvalidArgument);
        }
        let positions = CapturedPositions::new(run)?;
        Ok(Self {
            face: run.face.clone(),
            positions,
            em_size: run.em_size,
            sideways: run.sideways,
            right_to_left: run.bidi_level & 1 != 0,
        })
    }

    pub(in crate::native_scene::direct2d) fn is_empty(&self) -> bool {
        self.positions.indices.is_empty()
    }

    pub(in crate::native_scene::direct2d) fn outline(&self) -> Direct2dResult<NativeRecordedPath> {
        let arguments = Direct2dSourceOutlineGlyphs {
            em_size: self.em_size,
            indices: &self.positions.indices,
            advances: self.positions.advances.as_deref(),
            offsets: self.positions.offsets.as_deref(),
            sideways: self.sideways,
            right_to_left: self.right_to_left,
        };
        let mut sink = OutlineSink {
            recorder: Some(NativePathRecorder::new()),
            path: None,
        };
        let native_result = self.face.glyph_run_outline(arguments, &mut sink);
        let close_result = sink.close();
        native_result.and(close_result)?;
        sink.path.ok_or(D::Failure)
    }
}

struct OutlineSink {
    recorder: Option<NativePathRecorder>,
    path: Option<NativeRecordedPath>,
}

impl NativeSimplifiedGeometrySink for OutlineSink {
    fn set_fill_mode(&mut self, fill: NativeFillMode) {
        if let Some(recorder) = &mut self.recorder {
            NativeSimplifiedGeometrySink::set_fill_mode(recorder, fill);
        }
    }

    fn set_segment_flags(&mut self, flags: u32) {
        if let Some(recorder) = &mut self.recorder {
            NativeSimplifiedGeometrySink::set_segment_flags(recorder, flags);
        }
    }

    fn begin_figure(&mut self, start: Point, filled: bool) {
        if let Some(recorder) = &mut self.recorder {
            NativeSimplifiedGeometrySink::begin_figure(recorder, start, filled);
        }
    }

    fn add_lines(&mut self, points: &[Point]) {
        if let Some(recorder) = &mut self.recorder {
            recorder.add_lines(points);
        }
    }

    fn add_cubics(&mut self, curves: &[[Point; 3]]) {
        if let Some(recorder) = &mut self.recorder {
            recorder.add_cubics(curves);
        }
    }

    fn end_figure(&mut self, closed: bool) {
        if let Some(recorder) = &mut self.recorder {
            NativeSimplifiedGeometrySink::end_figure(recorder, closed);
        }
    }
}

impl Direct2dSourceOutlineSink for OutlineSink {
    fn close(&mut self) -> Direct2dResult<()> {
        let recorder = self.recorder.take().ok_or(D::WrongState)?;
        self.path = Some(recorder.finish().map_err(|error| match error {
            NativePathRecordingError::WrongState => D::WrongState,
            NativePathRecordingError::Geometry(error) => geometry_error(error),
        })?);
        Ok(())
    }
}

pub(super) struct CapturedPositions {
    pub indices: Vec<u16>,
    pub advances: Option<Vec<f32>>,
    pub offsets: Option<Vec<Direct2dGlyphOffset>>,
}

impl CapturedPositions {
    pub(super) fn new(run: Direct2dGlyphRun<'_>) -> Direct2dResult<Self> {
        let count = run.indices.len();
        if count > MAXIMUM_GLYPHS
            || run.advances.is_some_and(|values| {
                values.len() != count || values.iter().any(|v| !v.is_finite())
            })
            || run.offsets.is_some_and(|values| {
                values.len() != count
                    || values
                        .iter()
                        .any(|v| !finite([v.advance_offset, v.ascender_offset]))
            })
        {
            return Err(D::InvalidArgument);
        }
        Ok(Self {
            indices: copy(run.indices)?,
            advances: run.advances.filter(|_| count != 0).map(copy).transpose()?,
            offsets: run.offsets.filter(|_| count != 0).map(copy).transpose()?,
        })
    }
}

/// Validate supplied rendering values without manufacturing defaults.
pub(in crate::native_scene::direct2d) fn validate_rendering_parameters(
    text: Option<&Direct2dTextRenderingParameters>,
) -> Direct2dResult<()> {
    if text.is_some_and(|v| {
        !v.gamma.is_finite()
            || v.gamma <= 0.0
            || !v.enhanced_contrast.is_finite()
            || v.enhanced_contrast < 0.0
            || !(0.0..=1.0).contains(&v.cleartype_level)
            || v.pixel_geometry > 2
            || v.rendering_mode > 6
    }) {
        return Err(D::InvalidArgument);
    }
    Ok(())
}
