//! Original SKTypeface facade over the actual immutable managed font instance.
//! Factories never invent a system default or replace a missing platform source.
use super::canvas_font::{CanvasFont, CanvasFontError, TextEncoding};
use crate::font::{FontError, ManagedFont, Tag, normalize_managed_sfnt_container};
use std::{
    io::{Cursor, Read},
    path::Path,
    sync::{Arc, Mutex, OnceLock},
};
mod style;
mod tables;
mod variations;
pub use style::{FontSlant, FontStyle, FontStyleRequest, FontWeight, FontWidth};
pub use variations::{
    FontArguments, FontPaletteOverride, FontVariationAxis, FontVariationCoordinate,
};

/// Factory and selected-source errors. Malformed supported fonts use `None` in
/// nullable factories; direct container APIs retain their typed unsupported error.
#[derive(Debug, thiserror::Error)]
pub enum TypefaceError {
    /// Selected font or container operation failed.
    #[error(transparent)]
    Font(#[from] FontError),
    /// The source file or stream could not be read.
    #[error(transparent)]
    Io(#[from] std::io::Error),
    /// Text mapping or glyph processing failed.
    #[error(transparent)]
    Text(#[from] CanvasFontError),
    /// Source storage or a requested range could not be admitted.
    #[error(transparent)]
    Storage(#[from] crate::font::FontStorageError),
    /// The selected catalog has no default face.
    #[error("no default font is available from the selected catalog")]
    NoDefaultFont,
    /// An argument falls outside the facade's accepted range.
    #[error("invalid font facade argument")]
    InvalidArgument,
}
/// Result of a typeface operation.
pub type TypefaceResult<T> = Result<T, TypefaceError>;
/// Independent original constructor metadata. Requested fields remain optional
/// individually; intrinsic selected-font properties fill only absent fields.
#[derive(Clone, Debug, Default)]
pub struct TypefaceOptions {
    /// Public family name reported by the facade.
    pub family: Arc<str>,
    /// Bold flag supplied by the constructor.
    pub bold: bool,
    /// Italic flag supplied by the constructor.
    pub italic: bool,
    /// Explicit weight to report in place of intrinsic metadata.
    pub requested_weight: Option<i32>,
    /// Explicit width class to report in place of intrinsic metadata.
    pub requested_width: Option<i32>,
    /// Explicit slant to report in place of intrinsic metadata.
    pub requested_slant: Option<FontSlant>,
    /// Whether this facade exposes empty glyph and table inventories.
    pub empty: bool,
}
#[derive(Debug)]
struct State {
    font: ManagedFont,
    family: Arc<str>,
    bold: bool,
    italic: bool,
    requested_weight: Option<i32>,
    requested_width: Option<i32>,
    requested_slant: Option<FontSlant>,
    empty: bool,
    tables: OnceLock<Arc<[Tag]>>,
    variation: Mutex<Option<(Arc<[FontVariationCoordinate]>, ManagedFont)>>,
}
/// Cloneable immutable face identity. Cloning this handle retains the same
/// facade; variation/palette cloning selects a new immutable source instance.
#[derive(Clone, Debug)]
pub struct Typeface(Arc<State>);
impl Typeface {
    /// Retain the supplied font instance and use its intrinsic family name.
    pub fn from_managed(font: ManagedFont) -> Self {
        let family = font.metadata().family.clone();
        Self::create(font, family, false, false, None, false)
    }
    /// Retain a backing font and expose the empty glyph, table and family inventories.
    pub fn empty(backing: ManagedFont) -> Self {
        Self::create(backing, Arc::from(""), false, false, None, true)
    }
    pub(crate) fn create(
        font: ManagedFont,
        family: Arc<str>,
        bold: bool,
        italic: bool,
        requested: Option<FontStyle>,
        empty: bool,
    ) -> Self {
        Self::with_options(
            font,
            TypefaceOptions {
                family,
                bold,
                italic,
                empty,
                requested_weight: requested.map(|s| s.weight),
                requested_width: requested.map(|s| s.width),
                requested_slant: requested.map(|s| s.slant),
            },
        )
    }
    /// Retain a font with the supplied independent facade metadata.
    pub fn with_options(font: ManagedFont, options: TypefaceOptions) -> Self {
        Self(Arc::new(State {
            font,
            family: options.family,
            bold: options.bold,
            italic: options.italic,
            requested_weight: options.requested_weight,
            requested_width: options.requested_width,
            requested_slant: options.requested_slant,
            empty: options.empty,
            tables: OnceLock::new(),
            variation: Mutex::new(None),
        }))
    }
    /// Read the original facade metadata, including individually unspecified style values.
    pub fn options(&self) -> TypefaceOptions {
        TypefaceOptions {
            family: self.0.family.clone(),
            bold: self.0.bold,
            italic: self.0.italic,
            requested_weight: self.0.requested_weight,
            requested_width: self.0.requested_width,
            requested_slant: self.0.requested_slant,
            empty: self.0.empty,
        }
    }
    /// Retain a font and report the requested style with derived bold and italic flags.
    pub fn with_requested_style(font: ManagedFont, style: FontStyle) -> Self {
        let family = font.metadata().family.clone();
        Self::create(
            font,
            family,
            style.weight >= 600,
            style.slant != FontSlant::Upright,
            Some(style),
            false,
        )
    }
    /// Test whether both handles retain the same facade allocation.
    pub fn same_owner(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.0, &other.0)
    }
    /// Borrow the exact immutable backing font instance.
    pub fn font(&self) -> &ManagedFont {
        &self.0.font
    }
    /// Family name exposed by this facade.
    pub fn family_name(&self) -> &str {
        &self.0.family
    }
    /// Whether the facade represents an empty glyph and table inventory.
    pub fn is_empty(&self) -> bool {
        self.0.empty
    }
    /// Bold flag captured by the facade constructor.
    pub fn is_bold(&self) -> bool {
        self.0.bold
    }
    /// Italic flag captured by the facade constructor.
    pub fn is_italic(&self) -> bool {
        self.0.italic
    }
    /// Requested weight or the intrinsic weight class, defaulting to 400 when absent.
    pub fn font_weight(&self) -> i32 {
        self.0.requested_weight.unwrap_or_else(|| {
            let value = self.font().metadata().weight_class;
            if value == 0 { 400 } else { i32::from(value) }
        })
    }
    /// Requested width or the intrinsic width class, defaulting to 5 when absent.
    pub fn font_width(&self) -> i32 {
        self.0.requested_width.unwrap_or_else(|| {
            let value = self.font().metadata().width_class;
            if value == 0 { 5 } else { i32::from(value) }
        })
    }
    /// Requested slant or the italic/upright result from the facade and font flags.
    pub fn font_slant(&self) -> FontSlant {
        self.0.requested_slant.unwrap_or_else(|| {
            if self.0.italic || self.font().metadata().italic {
                FontSlant::Italic
            } else {
                FontSlant::Upright
            }
        })
    }
    /// Report the effective style with the width class limited to 1 through 9.
    pub fn font_style(&self) -> FontStyle {
        FontStyle::new(
            self.font_weight(),
            self.font_width().clamp(1, 9),
            self.font_slant(),
        )
    }
    /// Design units per em of the selected face, or zero for an empty typeface.
    pub fn units_per_em(&self) -> u16 {
        if self.is_empty() {
            0
        } else {
            self.font().metadata().units_per_em
        }
    }
    /// Glyph count of the selected face, or zero for an empty typeface.
    pub fn glyph_count(&self) -> u16 {
        if self.is_empty() {
            0
        } else {
            self.font().metadata().glyph_count
        }
    }
    /// Whether the nonempty selected face declares fixed-pitch metrics.
    pub fn is_fixed_pitch(&self) -> bool {
        !self.is_empty() && self.font().metadata().fixed_pitch
    }
    /// Selected face's PostScript name, or an empty string for an empty typeface.
    pub fn postscript_name(&self) -> &str {
        if self.is_empty() {
            ""
        } else {
            &self.font().metadata().postscript_name
        }
    }
    /// Create a sized canvas font retaining the selected instance or the empty policy.
    pub fn to_font(&self, size: f32) -> CanvasFont {
        if self.is_empty() {
            CanvasFont::empty(size)
        } else {
            CanvasFont::new(self.font().clone(), size)
        }
    }
    /// Create a sized canvas font with explicit horizontal scale and skew.
    pub fn to_font_scaled(&self, size: f32, scale_x: f32, skew_x: f32) -> CanvasFont {
        let mut font = self.to_font(size);
        font.scale_x = scale_x;
        font.skew_x = skew_x;
        font
    }
    /// Look up the nominal glyph for one Unicode scalar, with zero for a missing mapping.
    pub fn glyph(&self, codepoint: i32) -> TypefaceResult<u16> {
        Ok(self.to_font(12.0).glyph(codepoint)?)
    }
    /// Map the Unicode scalars of a UTF-8 string to nominal glyphs.
    pub fn glyphs(&self, text: &str) -> TypefaceResult<Vec<u16>> {
        Ok(self.to_font(12.0).glyphs(text)?)
    }
    /// Map valid scalar values and fill the remaining exact-length output with zero.
    pub fn glyphs_from_codepoints(&self, codepoints: &[i32]) -> TypefaceResult<Vec<u16>> {
        Ok(self.to_font(12.0).glyphs_from_codepoints(codepoints)?)
    }
    /// Map an encoded text or glyph-ID inventory, producing an empty vector for malformed Unicode.
    pub fn encoded_glyphs(&self, bytes: &[u8], encoding: TextEncoding) -> TypefaceResult<Vec<u16>> {
        Ok(self.to_font(12.0).encoded_glyphs(bytes, encoding)?)
    }
    /// Write nominal glyphs into the used prefix after checking the required output length.
    pub fn write_encoded_glyphs(
        &self,
        bytes: &[u8],
        encoding: TextEncoding,
        output: &mut [u16],
    ) -> TypefaceResult<usize> {
        Ok(self
            .to_font(12.0)
            .write_encoded_glyphs(bytes, encoding, output)?)
    }
    /// Count encoded elements, returning zero for malformed Unicode input.
    pub fn count_glyphs(&self, bytes: &[u8], encoding: TextEncoding) -> usize {
        self.to_font(12.0).count_glyphs(bytes, encoding)
    }
    /// Test whether a Unicode scalar maps to a nonzero nominal glyph.
    pub fn contains_glyph(&self, codepoint: i32) -> TypefaceResult<bool> {
        Ok(self.to_font(12.0).contains_glyph(codepoint)?)
    }
    /// Test nonzero coverage of every encoded element, with empty and malformed Unicode vacuously covered.
    pub fn contains_encoded_glyphs(
        &self,
        bytes: &[u8],
        encoding: TextEncoding,
    ) -> TypefaceResult<bool> {
        Ok(self
            .to_font(12.0)
            .contains_encoded_glyphs(bytes, encoding)?)
    }
    /// Test nonzero nominal coverage of each input scalar, including invalid values as missing.
    pub fn contains_codepoints(&self, codepoints: &[i32]) -> TypefaceResult<bool> {
        Ok(self.to_font(12.0).contains_codepoints(codepoints)?)
    }
    /// Report legacy pair-adjustment support for this facade, which always returns false.
    pub const fn has_kerning_pair_adjustments(&self) -> bool {
        false
    }
    /// Return the legacy zero-filled adjustment array, one slot per input glyph.
    pub fn kerning_pair_adjustments(&self, glyphs: &[u16]) -> Vec<i32> {
        vec![0; glyphs.len()]
    }
    /// Zero the adjacent-pair output prefix and return false for legacy pair-adjustment support.
    pub fn write_kerning_pair_adjustments(
        &self,
        glyphs: &[u16],
        output: &mut [i32],
    ) -> TypefaceResult<bool> {
        let count = glyphs.len().saturating_sub(1);
        let prefix = output
            .get_mut(..count)
            .ok_or(TypefaceError::InvalidArgument)?;
        prefix.fill(0);
        Ok(false)
    }
    /// Copy complete source bytes, retaining the selected collection index.
    pub fn open_stream(&self) -> Option<(Cursor<Arc<[u8]>>, u32)> {
        (!self.is_empty()).then(|| {
            (
                Cursor::new(Arc::from(self.font().source().data())),
                self.font().source().face_index(),
            )
        })
    }
    /// Owned data factory. All collection directories are admitted by ManagedFont.
    pub fn from_data(data: impl Into<Arc<[u8]>>, face_index: i32) -> TypefaceResult<Option<Self>> {
        let Ok(index) = u32::try_from(face_index) else {
            return Ok(None);
        };
        let data = match normalize_managed_sfnt_container(data.into()) {
            Ok(data) => data,
            Err(error @ FontError::Capacity) => {
                return Err(error.into());
            }
            Err(_) => return Ok(None),
        };
        match ManagedFont::new(data, index) {
            Ok(font) => Ok(Some(Self::from_managed(font))),
            Err(error @ FontError::Capacity) => Err(error.into()),
            Err(_) => Ok(None),
        }
    }
    /// Safe immutable embedded/shared lease factory with the same nullable
    /// malformed-font policy as the owned byte factory.
    pub fn from_storage(
        data: crate::font::FontData,
        face_index: i32,
    ) -> TypefaceResult<Option<Self>> {
        let Ok(index) = u32::try_from(face_index) else {
            return Ok(None);
        };
        match ManagedFont::from_storage(data, index) {
            Ok(font) => Ok(Some(Self::from_managed(font))),
            Err(error @ FontError::Capacity) => Err(error.into()),
            Err(_) => Ok(None),
        }
    }
    /// Select a collection face from process-lifetime embedded bytes.
    pub fn from_embedded(data: &'static [u8], face_index: i32) -> TypefaceResult<Option<Self>> {
        Self::from_storage(crate::font::FontData::embedded(data), face_index)
    }
    /// Check the requested embedded byte range before selecting its collection face.
    pub fn from_embedded_slice(
        data: crate::font::FontData,
        offset: i32,
        length: i32,
        face_index: i32,
    ) -> TypefaceResult<Option<Self>> {
        Self::from_storage(data.embedded_slice(offset, length)?, face_index)
    }
    /// Read the remaining stream into owned bytes without taking ownership of
    /// the caller's reader. IO errors remain distinct from invalid font data.
    pub fn from_reader(reader: &mut impl Read, face_index: i32) -> TypefaceResult<Option<Self>> {
        let mut bytes = Vec::new();
        reader.read_to_end(&mut bytes)?;
        Self::from_data(bytes, face_index)
    }
    /// Read a file into owned font data and select the specified collection face.
    /// A missing file in an existing directory yields an empty result.
    pub fn from_file(path: impl AsRef<Path>, face_index: i32) -> TypefaceResult<Option<Self>> {
        let path = path.as_ref();
        let mut file = match std::fs::File::open(path) {
            Ok(file) => file,
            Err(error)
                if error.kind() == std::io::ErrorKind::NotFound
                    && path
                        .parent()
                        .filter(|parent| !parent.as_os_str().is_empty())
                        .unwrap_or_else(|| Path::new("."))
                        .is_dir() =>
            {
                return Ok(None);
            }
            Err(error) if error.kind() == std::io::ErrorKind::InvalidInput => return Ok(None),
            Err(error) => return Err(error.into()),
        };
        Self::from_reader(&mut file, face_index)
    }
}
