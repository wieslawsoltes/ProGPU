//! Actual native design-unit outlines and explicit vector replay. This composes
//! original native font decoders with original vector-glyph painting, without
//! constructing a managed shaping run or a hinted capture/provider identity.
use crate::{
    Error,
    font::{FontError, SfntFace, Tag},
    path::{Path, Segment},
    text::{native_layout::NativeVerticalText, native_paragraph::*},
};
use std::{collections::HashMap, sync::Arc};
mod outline;
mod paint;
pub(crate) use paint::mapped as map_native_design_outline;
mod source;
pub use outline::{NativeDesignOutline, NativeDesignOutlineKind};
pub use paint::{
    NativeDesignPaint, NativeDesignVectorDraw, NativeDesignVectorPainter, NativeDesignVectorPath,
    NativeDesignVectorPlan,
};
/// Actual positioned source owner for an immutable design geometry generation.
#[derive(Clone, Debug)]
pub enum NativeDesignGeometrySource {
    /// One complete positioned unhinted paragraph.
    Paragraph(Arc<NativeDesignParagraph>),
    /// Original retained line fragments and their placements.
    Fragments(Arc<NativeFragmentParagraph>),
    /// Original vertically positioned source.
    Vertical(Arc<NativeVerticalText>),
}
/// Source ownership of a selected placed item.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeDesignPlacementOwner {
    /// Actual logical run glyph, tab, or inline object from a paragraph.
    Paragraph(NativeDesignOccurrence),
    /// An original trimming ellipsis produced by the line writer.
    Ellipsis,
    /// Original occurrence from a vertical source run.
    Vertical {
        /// Glyph occurrence index in the retained vertical run.
        run_glyph_index: u32,
    },
}
/// Actual source style and original independent geometry scale. Em size remains
/// caller-supplied paint metadata; it is never recovered by a lossy multiply.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeDesignGeometryStyle {
    /// Index into the original source font inventory.
    pub font_index: u32,
    /// Original explicit source style slot when one was selected.
    pub source_style_index: Option<u32>,
    /// Original logical scale per design unit.
    pub scale: f32,
    /// Units per em from the actual selected source face.
    pub units_per_em: u16,
}
/// Complete original placed inventory, including tabs, objects and no-ink glyphs.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeDesignGeometrySlot {
    /// Original position in the complete visual glyph inventory.
    pub positioned_index: u32,
    /// Original logical glyph or layout item index.
    pub source_glyph_index: u32,
    /// Actual glyph identifier from the source font.
    pub glyph_id: u32,
    /// Actual source font inventory slot.
    pub font_index: u32,
    /// Index in the retained geometry style array, when applicable.
    pub style_index: Option<u32>,
    /// Index in the retained outline array, when an outline was selected.
    pub outline_index: Option<u32>,
    /// Original cluster start in input units.
    pub cluster: i32,
    /// Logical X and Y coordinates in the original positioned frame.
    pub position: [f32; 2],
    /// Original logical horizontal and vertical advances.
    pub advance: [f32; 2],
    /// Original glyph or nonfont layout owner.
    pub owner: NativeDesignPlacementOwner,
}
/// Full native source ownership. Outlines are immutable canonical design records;
/// prepared replay paths own this generation, while this owner contains no Path.
#[derive(Debug)]
pub struct NativeDesignGeometry {
    source: NativeDesignGeometrySource,
    styles: Vec<NativeDesignGeometryStyle>,
    outlines: Vec<Arc<NativeDesignOutline>>,
    slots: Vec<NativeDesignGeometrySlot>,
    glyph_sources: Vec<Option<Arc<NativeDesignGlyphSource>>>,
}
/// Actual selected font, glyph and normalized instance coordinates, retained
/// independently of whether that glyph has monochrome outline tables.
#[derive(Clone, Debug)]
pub struct NativeDesignGlyphSource {
    font: SfntFace,
    glyph: u16,
    coordinates: Arc<[i16]>,
}
impl NativeDesignGlyphSource {
    /// Retain an actual already-selected glyph/instance without inventing a
    /// shaping occurrence or requiring monochrome outline tables.
    pub fn new(font: SfntFace, glyph: u16, coordinates: &[i16]) -> Result<Arc<Self>> {
        if glyph >= font.glyph_count().ok_or(FontError::InvalidFace)? {
            return Err(FontError::InvalidGlyph.into());
        }
        let mut frozen = reserved(coordinates.len())?;
        frozen.extend_from_slice(coordinates);
        Ok(Arc::new(Self {
            font,
            glyph,
            coordinates: frozen.into(),
        }))
    }
    /// Borrow the actual selected face and its storage lease.
    pub fn font(&self) -> &SfntFace {
        &self.font
    }
    /// Original glyph index in the retained face.
    pub fn glyph(&self) -> u16 {
        self.glyph
    }
    /// Borrow the retained normalized variation coordinates in signed 2.14 units.
    pub fn normalized_coordinates(&self) -> &[i16] {
        &self.coordinates
    }
}
/// Failure while selecting or preparing native design geometry.
#[derive(Debug, thiserror::Error)]
pub enum NativeDesignGeometryError {
    /// Source font or glyph decoding failed.
    #[error(transparent)]
    Font(#[from] FontError),
    /// The retained path, mapping, or paint failed drawing admission.
    #[error(transparent)]
    Drawing(#[from] Error),
}
type Result<T> = std::result::Result<T, NativeDesignGeometryError>;
fn reserved<T>(n: usize) -> Result<Vec<T>> {
    let mut result = Vec::new();
    result
        .try_reserve_exact(n)
        .map_err(|_| FontError::Capacity)?;
    Ok(result)
}
impl NativeDesignGeometry {
    /// Compile actual native monochrome vector outlines once. Original color
    /// bitmap/layer presentation and atlas placement are separate source routes.
    pub fn new(source: NativeDesignGeometrySource) -> Result<Arc<Self>> {
        source::build(source, false)
    }
    /// Capture actual source slots for color-first replay. Fonts without any
    /// native outline table keep an explicit missing outline; they are never
    /// represented by a fabricated empty TrueType glyph. The color resolver
    /// must provide actual layers/pixels before such a slot can render.
    pub fn new_for_color(source: NativeDesignGeometrySource) -> Result<Arc<Self>> {
        source::build(source, true)
    }
    /// Borrow the actual font-backed glyph source for a positioned slot.
    pub fn glyph_source(&self, slot: u32) -> Option<&Arc<NativeDesignGlyphSource>> {
        self.glyph_sources.get(slot as usize)?.as_ref()
    }
    /// Borrow the complete original positioned source owner.
    pub fn source(&self) -> &NativeDesignGeometrySource {
        &self.source
    }
    /// Borrow source styles indexed by the placed geometry.
    pub fn styles(&self) -> &[NativeDesignGeometryStyle] {
        &self.styles
    }
    /// Borrow canonical native design outlines and their actual font owners.
    pub fn outlines(&self) -> &[Arc<NativeDesignOutline>] {
        &self.outlines
    }
    /// Borrow all original placed slots in their retained order.
    pub fn slots(&self) -> &[NativeDesignGeometrySlot] {
        &self.slots
    }
    /// Metadata-free copies retain complete actual placement records; no font
    /// execution, shaping or topology reconstruction occurs during copying.
    pub fn copy_slots_into(&self, output: &mut [NativeDesignGeometrySlot]) -> Result<usize> {
        if output.len() < self.slots.len() {
            return Err(FontError::Capacity.into());
        }
        output[..self.slots.len()].copy_from_slice(&self.slots);
        Ok(self.slots.len())
    }
}
