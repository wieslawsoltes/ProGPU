//! Original native TrueType/gvar/CFF1/CFF2 route selection and owned decoding.
use super::*;
use crate::font::{GlyphOutline, VariedGlyphOutline, cff};
/// Original font decoder selected for a native design outline.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeDesignOutlineKind {
    /// Static TrueType glyf outline.
    TrueType,
    /// TrueType outline varied with the selected gvar coordinates.
    VariedTrueType,
    /// Native CFF1 charstring outline.
    Cff1,
    /// Native CFF2 charstring outline at the selected coordinates.
    Cff2,
}
#[derive(Debug)]
enum Owner {
    TrueType(GlyphOutline),
    Varied(VariedGlyphOutline),
    Cff1(cff::Outline),
    Cff2(cff::Outline2),
}
/// Canonical outline in design units with the actual retained font and instance.
#[derive(Debug)]
pub struct NativeDesignOutline {
    font: SfntFace,
    glyph: u16,
    coordinates: Vec<i16>,
    owner: Owner,
}
impl NativeDesignOutline {
    /// Decode the original selected native outline without constructing shaping
    /// metadata. COLR layers use this same font/instance-owned producer.
    pub fn new(font: SfntFace, glyph: u16, coordinates: &[i16]) -> Result<Self> {
        let count = font.glyph_count().ok_or(FontError::InvalidFace)?;
        if glyph >= count {
            return Err(FontError::InvalidGlyph.into());
        }
        let owner = if font.table(Tag::new(*b"glyf")).is_some()
            && font.table(Tag::new(*b"loca")).is_some()
        {
            if coordinates.iter().any(|&c| c != 0) && font.table(Tag::new(*b"gvar")).is_some() {
                Owner::Varied(font.varied_glyph_outline(glyph, coordinates)?)
            } else {
                Owner::TrueType(font.glyph_outline(glyph)?)
            }
        } else if font.table(Tag::new(*b"CFF ")).is_some() {
            Owner::Cff1(font.cff1(count)?.outline(u32::from(glyph))?)
        } else if font.table(Tag::new(*b"CFF2")).is_some() {
            Owner::Cff2(font.cff2(count)?.outline(u32::from(glyph), coordinates)?)
        } else {
            return Err(FontError::UnsupportedOutline.into());
        };
        let mut frozen = reserved(coordinates.len())?;
        frozen.extend_from_slice(coordinates);
        let result = Self {
            font,
            glyph,
            coordinates: frozen,
            owner,
        };
        for segment in result.segments() {
            if segment.kind > 2 {
                return Err(FontError::InvalidGlyph.into());
            }
            segment.validate()?;
        }
        Ok(result)
    }
    /// Borrow the actual selected face for this outline.
    pub fn font(&self) -> &SfntFace {
        &self.font
    }
    /// Original glyph identifier within the face.
    pub fn glyph_id(&self) -> u16 {
        self.glyph
    }
    /// Borrow the original normalized variation coordinates.
    pub fn normalized_coordinates(&self) -> &[i16] {
        &self.coordinates
    }
    /// Identify the actual decoder and outline generation.
    pub fn kind(&self) -> NativeDesignOutlineKind {
        match self.owner {
            Owner::TrueType(_) => NativeDesignOutlineKind::TrueType,
            Owner::Varied(_) => NativeDesignOutlineKind::VariedTrueType,
            Owner::Cff1(_) => NativeDesignOutlineKind::Cff1,
            Owner::Cff2(_) => NativeDesignOutlineKind::Cff2,
        }
    }
    /// Borrow the native segments in their original design frame.
    pub fn segments(&self) -> &[Segment] {
        match &self.owner {
            Owner::TrueType(v) => v.segments(),
            Owner::Varied(v) => v.segments(),
            Owner::Cff1(v) => v.segments(),
            Owner::Cff2(v) => v.segments(),
        }
    }
    /// Whether this selected outline contains any drawable segments.
    pub fn has_ink(&self) -> bool {
        !self.segments().is_empty()
    }
    /// Copy the complete segment inventory after validating caller capacity.
    pub fn copy_segments_into(&self, output: &mut [Segment]) -> Result<usize> {
        let source = self.segments();
        if output.len() < source.len() {
            return Err(FontError::Capacity.into());
        }
        output[..source.len()].copy_from_slice(source);
        Ok(source.len())
    }
}
