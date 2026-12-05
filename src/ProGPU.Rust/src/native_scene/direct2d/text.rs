//! Original DirectWrite source acquisition and owned Direct2D outline replay.
use super::{
    Direct2dError as D, Direct2dPixelFormat, Direct2dPrimitiveBlend, Direct2dResult,
    Direct2dTextAntialiasMode, Direct2dTextRenderingParameters, Direct2dUnitMode,
};
use crate::{font::FontError, geometry::Affine};
use std::sync::Arc;

mod cff_source;
mod coverage;
mod font;
mod metrics;
mod ordinary;
mod prepare;

pub use coverage::*;
pub use font::*;
pub use metrics::*;
pub(super) use ordinary::{Direct2dCapturedOutlineRun, validate_rendering_parameters};
pub use ordinary::{Direct2dSourceOutlineGlyphs, Direct2dSourceOutlineSink};
pub use prepare::*;

const MAXIMUM_GLYPHS: usize = 1 << 20;
const MAXIMUM_SEGMENTS: usize = 1 << 20;

/// Source measuring policy carried with a positioned glyph run.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dMeasuringMode {
    /// Use the source's natural measuring policy.
    #[default]
    Natural = 0,
    /// Use the source's GDI Classic measuring policy.
    GdiClassic = 1,
    /// Use the source's GDI Natural measuring policy.
    GdiNatural = 2,
}

/// Source offset from a glyph's nominal position.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dGlyphOffset {
    /// Offset along the run's advance direction.
    pub advance_offset: f32,
    /// Offset along the ascender direction.
    pub ascender_offset: f32,
}

/// The original selected source and positioned arrays. Optional arrays retain
/// their source presence through capture. Empty runs have no array storage.
#[derive(Clone, Copy)]
pub struct Direct2dGlyphRun<'a> {
    /// Exact provider face selected by the source run.
    pub face: &'a Arc<dyn Direct2dSourceFontFace>,
    /// Size of one em in source drawing units.
    pub em_size: f32,
    /// Source glyph indices in drawing order.
    pub indices: &'a [u16],
    /// Original explicit advances, when supplied.
    pub advances: Option<&'a [f32]>,
    /// Original explicit glyph offsets, when supplied.
    pub offsets: Option<&'a [Direct2dGlyphOffset]>,
    /// Original integer selector for sideways glyph orientation.
    pub sideways: i32,
    /// Resolved bidirectional level of the source run.
    pub bidi_level: u32,
}

/// Snapshot acquired from the actual render target before source capture.
#[derive(Clone, Debug)]
pub struct Direct2dGlyphTarget {
    /// Identity of the actual recording target.
    pub identity: Arc<()>,
    /// Target recording generation selected at capture.
    pub generation: u64,
    /// Drawing transform selected before the provider callback.
    pub transform: Affine,
    /// Baseline origin in target drawing units.
    pub baseline: [f32; 2],
    /// Width and height of the actual target in pixels.
    pub pixels: [u32; 2],
    /// Horizontal and vertical resolution of the actual target.
    pub dpi: [f32; 2],
    /// Pixel format of the actual target attachment.
    pub format: Direct2dPixelFormat,
    /// Original text coverage selection.
    pub antialias: Direct2dTextAntialiasMode,
    /// Application error tags at capture.
    pub tags: [u64; 2],
    /// Coordinate units selected at capture.
    pub units: Direct2dUnitMode,
    /// Primitive blending selected at capture.
    pub blend: Direct2dPrimitiveBlend,
}

/// Immutable provider font, glyph arrays, and target frame captured for replay.
#[derive(Debug)]
pub struct Direct2dOriginalGlyphRequest {
    font: Arc<Direct2dOriginalFont>,
    indices: Vec<u16>,
    advances: Option<Vec<f32>>,
    offsets: Option<Vec<Direct2dGlyphOffset>>,
    em_size: f32,
    sideways: i32,
    bidi_level: u32,
    measuring: Direct2dMeasuringMode,
    rendering: Option<Direct2dTextRenderingParameters>,
    target: Direct2dGlyphTarget,
}

impl Direct2dOriginalGlyphRequest {
    /// Validate and copy the supplied source arrays and target state into an immutable request.
    pub fn capture(
        font: Arc<Direct2dOriginalFont>,
        run: Direct2dGlyphRun<'_>,
        measuring: Direct2dMeasuringMode,
        text: Option<Direct2dTextRenderingParameters>,
        target: Direct2dGlyphTarget,
    ) -> Direct2dResult<Arc<Self>> {
        if !Arc::ptr_eq(font.face(), run.face)
            || !run.em_size.is_finite()
            || run.em_size <= 0.0
            || target.generation == 0
            || target.pixels.contains(&0)
            || target.dpi.iter().any(|v| !v.is_finite() || *v <= 0.0)
            || !finite(target.baseline)
            || target.transform.0.iter().any(|v| !v.is_finite())
        {
            return Err(D::InvalidArgument);
        }
        let ordinary::CapturedPositions {
            indices,
            advances,
            offsets,
        } = ordinary::CapturedPositions::new(run)?;
        if indices.iter().any(|&v| v >= font.metadata().glyph_count) {
            return Err(D::InvalidArgument);
        }
        validate_rendering_parameters(text.as_ref())?;
        Ok(Arc::new(Self {
            font,
            indices,
            advances,
            offsets,
            em_size: run.em_size,
            sideways: run.sideways,
            bidi_level: run.bidi_level,
            measuring,
            rendering: text,
            target,
        }))
    }

    /// Borrow the selected original font retained by this request.
    pub fn font(&self) -> &Arc<Direct2dOriginalFont> {
        &self.font
    }
    /// Borrow the original glyph indices in source order.
    pub fn indices(&self) -> &[u16] {
        &self.indices
    }
    /// Borrow the original explicit advances, if present.
    pub fn advances(&self) -> Option<&[f32]> {
        self.advances.as_deref()
    }
    /// Borrow the original explicit offsets, if present.
    pub fn offsets(&self) -> Option<&[Direct2dGlyphOffset]> {
        self.offsets.as_deref()
    }
    /// Return the glyph run's original em size.
    pub fn em_size(&self) -> f32 {
        self.em_size
    }
    /// Return the original sideways orientation selector.
    pub fn sideways(&self) -> i32 {
        self.sideways
    }
    /// Return the original resolved bidirectional level.
    pub fn bidi_level(&self) -> u32 {
        self.bidi_level
    }
    /// Return the original measuring policy.
    pub fn measuring(&self) -> Direct2dMeasuringMode {
        self.measuring
    }
    /// Borrow the text rendering parameters selected at capture.
    pub fn rendering(&self) -> Option<&Direct2dTextRenderingParameters> {
        self.rendering.as_ref()
    }
    /// Borrow the captured frame of the actual render target.
    pub fn target(&self) -> &Direct2dGlyphTarget {
        &self.target
    }
}

fn reserved<T>(count: usize) -> Direct2dResult<Vec<T>> {
    let mut items = Vec::new();
    items.try_reserve_exact(count).map_err(|_| D::OutOfMemory)?;
    Ok(items)
}

fn copy<T: Copy>(values: &[T]) -> Direct2dResult<Vec<T>> {
    let mut output = reserved(values.len())?;
    output.extend_from_slice(values);
    Ok(output)
}

fn finite(point: [f32; 2]) -> bool {
    point.into_iter().all(f32::is_finite)
}

fn font_error(error: FontError) -> D {
    match error {
        FontError::Capacity => D::OutOfMemory,
        _ => D::InvalidArgument,
    }
}
