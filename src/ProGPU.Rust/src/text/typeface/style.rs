//! Original raw SKFontStyle values and separately normalized catalog requests.
use crate::font::ManagedFont;
use std::hash::{Hash, Hasher};

/// Original three distinct slants. Catalog matching groups italic and oblique;
/// style-set matching retains their distinction.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, PartialOrd, Ord, Hash)]
pub enum FontSlant {
    /// Upright face.
    #[default]
    Upright,
    /// Italic face.
    Italic,
    /// Oblique face.
    Oblique,
}
/// Original named weight values; raw styles may retain other integer values.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
#[repr(i32)]
pub enum FontWeight {
    /// Weight zero, used for an invisible face.
    Invisible = 0,
    /// Thin weight, 100.
    Thin = 100,
    /// Extra-light weight, 200.
    ExtraLight = 200,
    /// Light weight, 300.
    Light = 300,
    /// Regular weight, 400.
    Normal = 400,
    /// Medium weight, 500.
    Medium = 500,
    /// Semibold weight, 600.
    SemiBold = 600,
    /// Bold weight, 700.
    Bold = 700,
    /// Extra-bold weight, 800.
    ExtraBold = 800,
    /// Black weight, 900.
    Black = 900,
    /// Extra-black weight, 1000.
    ExtraBlack = 1000,
}
/// Original named width classes.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
#[repr(i32)]
pub enum FontWidth {
    /// Width class 1, the narrowest standard class.
    UltraCondensed = 1,
    /// Width class 2.
    ExtraCondensed = 2,
    /// Width class 3.
    Condensed = 3,
    /// Width class 4.
    SemiCondensed = 4,
    /// Standard width, class 5.
    Normal = 5,
    /// Width class 6.
    SemiExpanded = 6,
    /// Width class 7.
    Expanded = 7,
    /// Width class 8.
    ExtraExpanded = 8,
    /// Width class 9, the widest standard class.
    UltraExpanded = 9,
}
/// Immutable raw public style; construction does not silently normalize values.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub struct FontStyle {
    /// Raw weight value.
    pub weight: i32,
    /// Raw width class.
    pub width: i32,
    /// Face slant.
    pub slant: FontSlant,
}
impl FontStyle {
    /// Regular upright style at standard width.
    pub const NORMAL: Self = Self::new(400, 5, FontSlant::Upright);
    /// Bold upright style at standard width.
    pub const BOLD: Self = Self::new(700, 5, FontSlant::Upright);
    /// Regular italic style at standard width.
    pub const ITALIC: Self = Self::new(400, 5, FontSlant::Italic);
    /// Bold italic style at standard width.
    pub const BOLD_ITALIC: Self = Self::new(700, 5, FontSlant::Italic);
    /// Preserve the supplied raw weight, width and slant.
    pub const fn new(weight: i32, width: i32, slant: FontSlant) -> Self {
        Self {
            weight,
            width,
            slant,
        }
    }
    /// Form a catalog request with an unspecified optical size.
    pub fn request(self) -> FontStyleRequest {
        FontStyleRequest {
            weight: self.weight,
            width: self.width,
            slant: self.slant,
            optical_size: 0.0,
        }
    }
}
impl Default for FontStyle {
    fn default() -> Self {
        Self::NORMAL
    }
}
/// Original catalog request. Zero/default base selects normal at the matching
/// boundary; positive finite optical size selects the original opsz axis.
#[derive(Clone, Copy, Debug, Default)]
pub struct FontStyleRequest {
    /// Requested weight before matching normalization.
    pub weight: i32,
    /// Requested width class before matching normalization.
    pub width: i32,
    /// Requested face slant.
    pub slant: FontSlant,
    /// Positive optical size in axis units, or zero to leave the axis unselected.
    pub optical_size: f32,
}
impl FontStyleRequest {
    /// Regular upright request at standard width with no optical size selected.
    pub const NORMAL: Self = Self {
        weight: 400,
        width: 5,
        slant: FontSlant::Upright,
        optical_size: 0.0,
    };
    /// Resolve the default base style and constrain numeric values for catalog matching.
    pub fn normalized(self) -> Self {
        let unspecified = self.weight == 0 && self.width == 0 && self.slant == FontSlant::Upright;
        Self {
            weight: if unspecified {
                400
            } else {
                self.weight.clamp(1, 1000)
            },
            width: if unspecified {
                5
            } else {
                self.width.clamp(1, 9)
            },
            slant: self.slant,
            optical_size: if self.optical_size.is_finite() && self.optical_size > 0.0 {
                self.optical_size
            } else {
                0.0
            },
        }
    }
    /// Read intrinsic style and the selected instance's positive optical size, if present.
    pub fn from_font(font: &ManagedFont) -> Self {
        let m = font.metadata();
        let mut result = Self {
            weight: if m.weight_class == 0 {
                400
            } else {
                i32::from(m.weight_class)
            },
            width: if m.width_class == 0 {
                5
            } else {
                i32::from(m.width_class)
            },
            slant: if m.italic {
                FontSlant::Italic
            } else {
                FontSlant::Upright
            },
            optical_size: 0.0,
        };
        for setting in font.variation_settings() {
            if setting.tag.as_ref() == [111, 112, 115, 122]
                && setting.value.is_finite()
                && setting.value > 0.0
            {
                result.optical_size = setting.value;
                break;
            }
        }
        result
    }
    /// Copy the raw weight, width and slant into a style record.
    pub fn style(self) -> FontStyle {
        FontStyle::new(self.weight, self.width, self.slant)
    }
    pub(crate) fn distance(self, other: Self) -> i64 {
        let slant = if (self.slant == FontSlant::Upright) == (other.slant == FontSlant::Upright) {
            0
        } else {
            10_000
        };
        slant
            + (i64::from(self.width) - i64::from(other.width)).abs() * 1_000
            + (i64::from(self.weight) - i64::from(other.weight)).abs()
    }
}
pub(super) fn float_key(value: f32) -> u32 {
    if value == 0.0 {
        0
    } else if value.is_nan() {
        f32::NAN.to_bits()
    } else {
        value.to_bits()
    }
}
impl PartialEq for FontStyleRequest {
    fn eq(&self, other: &Self) -> bool {
        self.weight == other.weight
            && self.width == other.width
            && self.slant == other.slant
            && float_key(self.optical_size) == float_key(other.optical_size)
    }
}
impl Eq for FontStyleRequest {}
impl Hash for FontStyleRequest {
    fn hash<H: Hasher>(&self, state: &mut H) {
        self.weight.hash(state);
        self.width.hash(state);
        self.slant.hash(state);
        float_key(self.optical_size).hash(state);
    }
}
