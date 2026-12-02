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
mod prepare;

pub use coverage::*;
pub use font::*;
pub use metrics::*;
pub use prepare::*;

const MAXIMUM_GLYPHS: usize = 1 << 20;
const MAXIMUM_SEGMENTS: usize = 1 << 20;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum Direct2dMeasuringMode {
    #[default]
    Natural = 0,
    GdiClassic = 1,
    GdiNatural = 2,
}

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dGlyphOffset {
    pub advance_offset: f32,
    pub ascender_offset: f32,
}

/// The original selected source and positioned arrays. Optional arrays retain
/// their source presence through capture. Empty runs have no array storage.
#[derive(Clone, Copy)]
pub struct Direct2dGlyphRun<'a> {
    pub face: &'a Arc<dyn Direct2dSourceFontFace>,
    pub em_size: f32,
    pub indices: &'a [u16],
    pub advances: Option<&'a [f32]>,
    pub offsets: Option<&'a [Direct2dGlyphOffset]>,
    pub sideways: i32,
    pub bidi_level: u32,
}

/// Snapshot acquired from the actual render target before source capture.
#[derive(Clone, Debug)]
pub struct Direct2dGlyphTarget {
    pub identity: Arc<()>,
    pub generation: u64,
    pub transform: Affine,
    pub baseline: [f32; 2],
    pub pixels: [u32; 2],
    pub dpi: [f32; 2],
    pub format: Direct2dPixelFormat,
    pub antialias: Direct2dTextAntialiasMode,
    pub tags: [u64; 2],
    pub units: Direct2dUnitMode,
    pub blend: Direct2dPrimitiveBlend,
}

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
    pub fn capture(
        font: Arc<Direct2dOriginalFont>,
        run: Direct2dGlyphRun<'_>,
        measuring: Direct2dMeasuringMode,
        text: Option<Direct2dTextRenderingParameters>,
        target: Direct2dGlyphTarget,
    ) -> Direct2dResult<Arc<Self>> {
        let count = run.indices.len();
        if !Arc::ptr_eq(font.face(), run.face)
            || !run.em_size.is_finite()
            || run.em_size <= 0.0
            || count > MAXIMUM_GLYPHS
            || target.generation == 0
            || target.pixels.contains(&0)
            || target.dpi.iter().any(|v| !v.is_finite() || *v <= 0.0)
            || !finite(target.baseline)
            || target.transform.0.iter().any(|v| !v.is_finite())
            || run
                .indices
                .iter()
                .any(|&v| v >= font.metadata().glyph_count)
            || run.advances.is_some_and(|values| {
                values.len() != count || values.iter().any(|v| !v.is_finite())
            })
            || run.offsets.is_some_and(|values| {
                values.len() != count
                    || values
                        .iter()
                        .any(|v| !finite([v.advance_offset, v.ascender_offset]))
            })
            || text.as_ref().is_some_and(|v| {
                !v.gamma.is_finite()
                    || v.gamma <= 0.0
                    || !v.enhanced_contrast.is_finite()
                    || v.enhanced_contrast < 0.0
                    || !(0.0..=1.0).contains(&v.cleartype_level)
                    || v.pixel_geometry > 2
                    || v.rendering_mode > 6
            })
        {
            return Err(D::InvalidArgument);
        }
        Ok(Arc::new(Self {
            font,
            indices: copy(run.indices)?,
            advances: run.advances.filter(|_| count != 0).map(copy).transpose()?,
            offsets: run.offsets.filter(|_| count != 0).map(copy).transpose()?,
            em_size: run.em_size,
            sideways: run.sideways,
            bidi_level: run.bidi_level,
            measuring,
            rendering: text,
            target,
        }))
    }

    pub fn font(&self) -> &Arc<Direct2dOriginalFont> {
        &self.font
    }
    pub fn indices(&self) -> &[u16] {
        &self.indices
    }
    pub fn advances(&self) -> Option<&[f32]> {
        self.advances.as_deref()
    }
    pub fn offsets(&self) -> Option<&[Direct2dGlyphOffset]> {
        self.offsets.as_deref()
    }
    pub fn em_size(&self) -> f32 {
        self.em_size
    }
    pub fn sideways(&self) -> i32 {
        self.sideways
    }
    pub fn bidi_level(&self) -> u32 {
        self.bidi_level
    }
    pub fn measuring(&self) -> Direct2dMeasuringMode {
        self.measuring
    }
    pub fn rendering(&self) -> Option<&Direct2dTextRenderingParameters> {
        self.rendering.as_ref()
    }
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
