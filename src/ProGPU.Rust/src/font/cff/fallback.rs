//! Managed TtfFont compatibility with the pinned OpenFontSharp 1.0.0 CFF1 reader.
//! NuGet source commit 056120b3629610219a7f93ab8b280ef5045849fd.
use super::{FontError, Index, IndexLayout, SfntFace, Span, Tag, bytes, type2};
use crate::font::{FontStorageKind, ManagedOutlineFigure};
use std::collections::HashSet;

mod charstring;
mod replay;

const LAST_STANDARD_SID: u16 = 390;
// Subroutine expansion is proportional to actual interpreted steps, including
// programs whose call graph repeats work without yielding drawing instructions.
const MAX_EXPANDED_STEPS: usize = 256 * 1024 * 1024;

fn expansion_budget(size: usize) -> usize {
    size.saturating_mul(16).clamp(65536, MAX_EXPANDED_STEPS)
}

#[derive(Debug)]
pub(crate) struct ManagedCffFallback {
    source: SfntFace,
    table: Span,
    charstrings: IndexLayout,
    global: IndexLayout,
    glyphs: Vec<Local>,
}

#[derive(Debug)]
struct Local {
    index: IndexLayout,
    bias: i32,
}

impl ManagedCffFallback {
    pub(crate) fn load(source: &SfntFace) -> Result<Option<Self>, FontError> {
        if source.table(Tag::new(*b"CFF ")).is_none() {
            return Ok(None);
        }
        let standalone =
            if source.face_offset() == 0 && source.storage().kind() == FontStorageKind::Owned {
                None
            } else {
                Some(SfntFace::new(source.standalone_font()?, 0)?)
            };
        let source = standalone.as_ref().unwrap_or(source);
        match Self::read(source) {
            Ok(face) => Ok(Some(face)),
            Err(FontError::Capacity) => Err(FontError::Capacity),
            Err(_) => Ok(None),
        }
    }

    fn read(source: &SfntFace) -> Result<Self, FontError> {
        validate_sfnt(source)?;
        let (_, table) = source
            .table_span(Tag::new(*b"CFF "))
            .ok_or(FontError::InvalidFace)?;
        let cff = table.get(source.data());
        if cff.len() < 4 || cff[0] != 1 {
            return Err(FontError::InvalidFace);
        }
        // The released reader starts immediately after all four header bytes.
        let mut at = 4;
        if Index::read_legacy(cff, &mut at)?.len() != 1 {
            return Err(FontError::InvalidFace);
        }
        let tops = Index::read_legacy(cff, &mut at)?;
        if tops.len() != 1 {
            return Err(FontError::InvalidFace);
        }
        let strings = Index::read_legacy(cff, &mut at)?;
        let top = Top::read(tops.get(0)?, !strings.is_empty())?;
        let global = Index::read_legacy(cff, &mut at)?;
        let mut selection = (top.select != 0)
            .then(|| Selection::new(cff, top.select))
            .transpose()?;
        let private = dictionaries(cff, top.dictionaries)?;
        let default_local = local_subrs(cff, top.private)?;
        let mut at = top.charstrings;
        let charstrings = Index::read_legacy(cff, &mut at)?;
        if charstrings.is_empty() {
            return Err(FontError::InvalidFace);
        }
        let count = charstrings.len() as usize;
        let mut glyphs = Vec::new();
        glyphs
            .try_reserve_exact(count)
            .map_err(|_| FontError::Capacity)?;
        let mut budget = expansion_budget(cff.len());
        let mut scratch = Vec::new();
        for glyph in 0..charstrings.len() {
            let selected = match &mut selection {
                Some(selection) => {
                    let index = selection.select(glyph as u16)?;
                    *private.get(index).ok_or(FontError::InvalidFace)?
                }
                None => default_local,
            };
            let local = if default_local.is_empty() {
                selected
            } else {
                default_local
            };
            let local_bias = if selected.is_empty() {
                0
            } else {
                charstring::bias(selected)
            };
            // The upstream reader compiles the entire glyph inventory before
            // publishing a typeface. Keep that admission, then retain only the
            // immutable program offsets and the chosen local subroutine index.
            scratch = charstring::compile(
                charstrings.get(glyph)?,
                global,
                local,
                local_bias,
                &mut budget,
                scratch,
            )?;
            glyphs.push(Local {
                index: local.layout,
                bias: local_bias,
            });
        }
        validate_charset(cff, top.charset, count - 1, !strings.is_empty())?;
        Ok(Self {
            source: source.clone(),
            table,
            charstrings: charstrings.layout,
            global: global.layout,
            glyphs,
        })
    }

    pub(crate) fn outline(
        &self,
        glyph: u16,
    ) -> Result<Option<Vec<ManagedOutlineFigure>>, FontError> {
        let Some(local) = self.glyphs.get(usize::from(glyph)) else {
            return Ok(None);
        };
        let bytes = self.table.get(self.source.data());
        let mut budget = expansion_budget(bytes.len());
        let program = charstring::compile(
            self.charstrings.view(bytes).get(u32::from(glyph))?,
            self.global.view(bytes),
            local.index.view(bytes),
            local.bias,
            &mut budget,
            Vec::new(),
        )?;
        replay::outline(&program)
    }
}

fn validate_sfnt(source: &SfntFace) -> Result<(), FontError> {
    // The full legacy typeface begins by inserting the original directory into
    // a dictionary. The standalone rebuild already removes valid duplicates.
    let mut tags = HashSet::new();
    tags.try_reserve(usize::from(source.table_count()))
        .map_err(|_| FontError::Capacity)?;
    for index in 0..usize::from(source.table_count()) {
        let tag = bytes::u32(source.data(), source.directory + 16 * index)
            .ok_or(FontError::InvalidFace)?;
        if !tags.insert(tag) {
            return Err(FontError::InvalidFace);
        }
    }
    let table = |tag, minimum| {
        source
            .table(Tag::new(tag))
            .map(|table| table.bytes)
            .filter(|data| data.len() >= minimum)
            .ok_or(FontError::InvalidFace)
    };
    table(*b"head", 54)?;
    let hhea = table(*b"hhea", 36)?;
    let maxp = table(*b"maxp", 6)?;
    let os2 = table(*b"OS/2", 2)?;
    let os2_size = match bytes::u16(os2, 0) {
        Some(0) => 78,
        Some(1) => 86,
        Some(2..=4) => 96,
        Some(5) => 100,
        _ => return Err(FontError::InvalidFace),
    };
    if os2.len() < os2_size
        || source.table(Tag::new(*b"glyf")).is_some()
        || table(*b"cmap", 4).is_err()
    {
        return Err(FontError::InvalidFace);
    }
    let glyphs = usize::from(bytes::u16(maxp, 4).ok_or(FontError::InvalidFace)?);
    let metrics = usize::from(bytes::u16(hhea, 34).ok_or(FontError::InvalidFace)?);
    let mapped_space = source.glyph_index(u32::from(b' ')).unwrap_or_default();
    if let Some(hmtx) = source.table(Tag::new(*b"hmtx")) {
        if metrics == 0
            || metrics > glyphs
            || hmtx.bytes.len() < 4 * metrics + 2 * (glyphs - metrics)
            || usize::from(mapped_space) >= glyphs && mapped_space != 0
        {
            return Err(FontError::InvalidFace);
        }
    } else if mapped_space != 0 {
        return Err(FontError::InvalidFace);
    }
    Ok(())
}

#[derive(Default)]
struct Top {
    charstrings: usize,
    charset: usize,
    select: usize,
    dictionaries: usize,
    private: [usize; 2],
}

impl Top {
    fn read(data: &[u8], custom_strings: bool) -> Result<Self, FontError> {
        let mut top = Self::default();
        dictionary(data, |op, operands| {
            match op {
                0..=4 | 0xc00 => validate_sid(first(operands)?, custom_strings)?,
                5 if operands.len() < 4 => return Err(FontError::InvalidFace),
                15 => top.charset = first(operands)?,
                16 | 0xc03 | 0xc04 | 0xc1f | 0xc22 if operands.is_empty() => {
                    return Err(FontError::InvalidFace);
                }
                17 => top.charstrings = first(operands)?,
                18 => top.private = private_range(operands)?,
                0xc1e => {
                    for &sid in operands.get(..3).ok_or(FontError::InvalidFace)? {
                        validate_sid(unsigned(sid)?, custom_strings)?;
                    }
                }
                0xc24 => top.dictionaries = first(operands)?,
                0xc25 => top.select = first(operands)?,
                _ => {}
            }
            Ok(())
        })?;
        Ok(top)
    }
}

fn private_range(values: &[f64]) -> Result<[usize; 2], FontError> {
    let &[size, offset, ..] = values else {
        return Err(FontError::InvalidFace);
    };
    Ok([unsigned(size)?, unsigned(offset)?])
}

fn first(values: &[f64]) -> Result<usize, FontError> {
    unsigned(*values.first().ok_or(FontError::InvalidFace)?)
}

fn unsigned(value: f64) -> Result<usize, FontError> {
    if !(0.0..=f64::from(i32::MAX)).contains(&value.trunc()) {
        return Err(FontError::InvalidFace);
    }
    Ok(value as usize)
}

fn validate_sid(sid: usize, custom_strings: bool) -> Result<(), FontError> {
    if !custom_strings && sid > usize::from(LAST_STANDARD_SID) {
        return Err(FontError::InvalidFace);
    }
    Ok(())
}

fn local_subrs(cff: &[u8], [size, offset]: [usize; 2]) -> Result<Index<'_>, FontError> {
    if size == 0 {
        return Ok(Index::default());
    }
    let data = bytes::bytes(cff, offset, size).ok_or(FontError::InvalidFace)?;
    let mut subrs = Index::default();
    dictionary(data, |op, values| {
        if op == 19 {
            let mut start = offset
                .checked_add(first(values)?)
                .ok_or(FontError::InvalidFace)?;
            subrs = Index::read_legacy(cff, &mut start)?;
        } else if matches!(op, 20 | 21) && values.is_empty() {
            return Err(FontError::InvalidFace);
        }
        Ok(())
    })?;
    Ok(subrs)
}

fn dictionaries(cff: &[u8], mut at: usize) -> Result<Vec<Index<'_>>, FontError> {
    let mut result = Vec::new();
    if at == 0 {
        return Ok(result);
    }
    let dicts = Index::read_legacy(cff, &mut at)?;
    if dicts.is_empty() {
        return Err(FontError::InvalidFace);
    }
    result
        .try_reserve_exact(dicts.len() as usize)
        .map_err(|_| FontError::Capacity)?;
    for i in 0..dicts.len() {
        let mut range = [0; 2];
        dictionary(dicts.get(i)?, |op, values| {
            match op {
                18 => range = private_range(values)?,
                0xc26 if !values.is_empty() => {}
                _ => return Err(FontError::InvalidFace),
            }
            Ok(())
        })?;
        result.push(local_subrs(cff, range)?);
    }
    Ok(result)
}

struct Selection<'a> {
    ranges: &'a [u8],
    current: usize,
}

impl<'a> Selection<'a> {
    fn new(cff: &'a [u8], at: usize) -> Result<Self, FontError> {
        if cff.get(at) != Some(&3) {
            return Err(FontError::InvalidFace);
        }
        let n = usize::from(bytes::u16(cff, at + 1).ok_or(FontError::InvalidFace)?);
        if n == 0 {
            return Err(FontError::InvalidFace);
        }
        Ok(Self {
            ranges: bytes::bytes(cff, at + 3, n * 3 + 2).ok_or(FontError::InvalidFace)?,
            current: 0,
        })
    }

    fn selected(&self, glyph: u16) -> Option<usize> {
        let entry = self.current;
        let first = bytes::u16(self.ranges, entry)?;
        let end = bytes::u16(self.ranges, entry + 3)?;
        (first..end)
            .contains(&glyph)
            .then(|| usize::from(self.ranges[entry + 2]))
    }

    fn select(&mut self, glyph: u16) -> Result<usize, FontError> {
        if let Some(dictionary) = self.selected(glyph) {
            return Ok(dictionary);
        }
        self.current += 3;
        self.selected(glyph).ok_or(FontError::InvalidFace)
    }
}

fn validate_charset(
    cff: &[u8],
    mut at: usize,
    mut remaining: usize,
    custom_strings: bool,
) -> Result<(), FontError> {
    let format = *cff.get(at).ok_or(FontError::InvalidFace)?;
    if format > 2 {
        return Err(FontError::InvalidFace);
    }
    at += 1;
    while remaining > 0 {
        let sid = bytes::u16(cff, at).ok_or(FontError::InvalidFace)?;
        at += 2;
        let count = match format {
            0 => 1,
            1 => {
                let count = *cff.get(at).ok_or(FontError::InvalidFace)?;
                at += 1;
                usize::from(count) + 1
            }
            _ => {
                let count = bytes::u16(cff, at).ok_or(FontError::InvalidFace)?;
                at += 2;
                usize::from(count) + 1
            }
        };
        remaining = remaining.checked_sub(count).ok_or(FontError::InvalidFace)?;
        validate_sid(usize::from(sid) + count - 1, custom_strings)?;
    }
    // That reader consumes the actual byte immediately after the charset.
    // Encoding formats 0 and 1 additionally consume the next count byte.
    let encoding = *cff.get(at).ok_or(FontError::InvalidFace)?;
    if encoding <= 1 && cff.get(at + 1).is_none() {
        return Err(FontError::InvalidFace);
    }
    Ok(())
}

fn dictionary(
    data: &[u8],
    mut consume: impl FnMut(u16, &[f64]) -> Result<(), FontError>,
) -> Result<(), FontError> {
    let mut operands = [0.0; 4];
    let mut count = 0;
    let mut at = 0;
    while let Some(&first) = data.get(at) {
        at += 1;
        match first {
            0..=21 => {
                let op = if first == 12 {
                    let escaped = *data.get(at).ok_or(FontError::InvalidFace)?;
                    at += 1;
                    if !matches!(escaped, 0..=14 | 17..=23 | 30..=38) {
                        return Err(FontError::InvalidFace);
                    }
                    0xc00 | u16::from(escaped)
                } else {
                    u16::from(first)
                };
                consume(op, &operands[..count])?;
                count = 0;
            }
            28..=30 | 32..=254 => {
                let value = if first == 30 {
                    real(data, &mut at)?
                } else {
                    super::read_number(data, &mut at, first).ok_or(FontError::InvalidFace)?
                };
                if let Some(slot) = operands.get_mut(count) {
                    *slot = value;
                    count += 1;
                }
            }
            _ => return Err(FontError::InvalidFace),
        }
    }
    if count != 0 {
        return Err(FontError::InvalidFace);
    }
    Ok(())
}

fn real(data: &[u8], at: &mut usize) -> Result<f64, FontError> {
    let mut text = String::new();
    let mut missing_exponent = false;
    loop {
        let pair = *data.get(*at).ok_or(FontError::InvalidFace)?;
        *at += 1;
        for nibble in [pair >> 4, pair & 15] {
            text.try_reserve(2).map_err(|_| FontError::Capacity)?;
            match nibble {
                0..=9 => {
                    text.push(char::from(b'0' + nibble));
                    missing_exponent = false;
                }
                10 => text.push('.'),
                11 | 12 => {
                    text.push_str(if nibble == 11 { "E" } else { "E-" });
                    missing_exponent = true;
                }
                13 => {}
                14 => text.push('-'),
                _ => {
                    if missing_exponent {
                        text.push('0');
                    }
                    if text.is_empty() {
                        return Ok(0.0);
                    }
                    let parsed = if let Some(value) = text.strip_suffix('-') {
                        value.parse::<f64>().map(|value| -value)
                    } else {
                        text.parse()
                    };
                    return parsed.map_err(|_| FontError::InvalidFace);
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::font::cff::ManagedCff;

    #[test]
    #[ignore = "uses the repository-owned original Noto CFF source"]
    fn original_noto_faces_match_the_managed_primary_outline() {
        let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("src/ProGPU.Fonts.Noto/Fonts/NotoSansCJKjp-Regular.otf");
        let face = SfntFace::new(std::fs::read(path).unwrap(), 0).unwrap();
        let fallback = ManagedCffFallback::load(&face).unwrap().unwrap();
        let primary = ManagedCff::new(face.clone(), 0).unwrap();
        // Same glyph controls as the original ProGPU NotoFontFamilyTests.
        for character in ['A', '日', 'か', 'ナ'] {
            let glyph = face.glyph_index(u32::from(character)).unwrap();
            let legacy = fallback.outline(glyph).unwrap().unwrap();
            let current = primary.outline(glyph).unwrap().unwrap();
            assert_eq!(legacy.len(), current.len(), "glyph {glyph}");
            for (legacy, current) in legacy.iter().zip(current.iter()) {
                assert_eq!(
                    legacy.start.map(f32::to_bits),
                    current.start.map(f32::to_bits),
                    "glyph {glyph}",
                );
                assert_eq!(
                    legacy.segments.len(),
                    current.segments.len(),
                    "glyph {glyph}"
                );
                for (legacy, current) in legacy.segments.iter().zip(current.segments.iter()) {
                    assert_eq!(legacy.kind, current.kind, "glyph {glyph}");
                    assert_eq!(
                        legacy.points.map(|point| point.map(f32::to_bits)),
                        current.points.map(|point| point.map(f32::to_bits)),
                        "glyph {glyph}",
                    );
                }
            }
        }
    }
}
