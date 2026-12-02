//! DirectWrite source admission and per-dictionary matrices for retained CFF.
use super::{metrics::*, *};
use crate::font::{SfntFace, cff};

pub(super) fn validate_cff_directory(face: &SfntFace, cff2: bool) -> Direct2dResult<()> {
    let at = face.face_offset() as usize;
    if face.data().get(at..at + 4) != Some(b"OTTO".as_slice()) {
        return Err(D::InvalidArgument);
    }
    let tags = [*b"CFF ", *b"CFF2", *b"fvar", *b"avar", *b"HVAR"];
    let mut seen = 0u32;
    for (tag, table) in records(face) {
        table.strict(face.data())?;
        if [*b"glyf", *b"loca", *b"gvar"].contains(&tag) {
            return Err(D::InvalidArgument);
        }
        if let Some(selected) = tags.iter().position(|v| *v == tag) {
            let bit = 1 << selected;
            if seen & bit != 0 {
                return Err(D::InvalidArgument);
            }
            seen |= bit;
        }
    }
    if seen & 3 != (if cff2 { 2 } else { 1 }) {
        return Err(D::InvalidArgument);
    }
    Ok(())
}

#[derive(Clone, Copy, Debug, Default)]
struct Dictionary {
    matrix: cff::OutlineTransform,
    has_matrix: bool,
    cid: bool,
}

#[derive(Clone, Copy, Debug)]
pub(super) struct CffSourceMatrix {
    pub transform: cff::OutlineTransform,
    pub emits_contours: bool,
}

fn translation_is_zero(value: f64) -> bool {
    let scaled = (value as f32).abs() * 65_536.0;
    scaled + 0.5 < 1.0
}

fn read_dictionary(bytes: &[u8]) -> Direct2dResult<Dictionary> {
    let mut dictionary = Dictionary::default();
    let mut operands = [0.0; 48];
    let (mut cursor, mut count, mut seen) = (0, 0, 0);
    while cursor < bytes.len() {
        let value = bytes[cursor];
        cursor += 1;
        if value >= 28 && value != 31 && value != 255 {
            let number = cff::read_number(bytes, &mut cursor, value).ok_or(D::InvalidArgument)?;
            if count == operands.len() || !number.is_finite() {
                return Err(D::InvalidArgument);
            }
            operands[count] = number;
            count += 1;
            continue;
        }
        let operation = if value == 12 {
            let second = *bytes.get(cursor).ok_or(D::InvalidArgument)?;
            cursor += 1;
            0x0c00 | u16::from(second)
        } else {
            u16::from(value)
        };
        let bit = match operation {
            0x0c07 => {
                if count != 6 {
                    return Err(D::InvalidArgument);
                }
                dictionary.matrix = cff::OutlineTransform(operands[..6].try_into().unwrap());
                dictionary.has_matrix = true;
                1
            }
            0x0c05 | 0x0c06 | 0x0c21 => {
                if count != 1 {
                    return Err(D::InvalidArgument);
                }
                let expected = if operation == 0x0c06 { 2.0 } else { 0.0 };
                if operands[0] != expected {
                    return Err(D::NotImplemented);
                }
                match operation {
                    0x0c05 => 2,
                    0x0c06 => 4,
                    _ => 8,
                }
            }
            0x0c14 | 0x0c15 | 0x0c17 => return Err(D::NotImplemented),
            0x0c1e => {
                if count != 3 {
                    return Err(D::InvalidArgument);
                }
                dictionary.cid = true;
                16
            }
            17 | 18 | 0x0c24 | 0x0c25 => {
                if count != if operation == 18 { 2 } else { 1 }
                    || operands[..count]
                        .iter()
                        .any(|&v| v < 0.0 || v > f64::from(i32::MAX) || v.trunc() != v)
                {
                    return Err(D::InvalidArgument);
                }
                match operation {
                    17 => 32,
                    18 => 64,
                    0x0c24 => 128,
                    _ => 256,
                }
            }
            0..=5
            | 13..=16
            | 0x0c00..=0x0c04
            | 0x0c08
            | 0x0c16
            | 0x0c1f
            | 0x0c20
            | 0x0c22
            | 0x0c23
            | 0x0c26 => 0,
            _ => return Err(D::NotImplemented),
        };
        if seen & bit != 0 {
            return Err(D::InvalidArgument);
        }
        seen |= bit;
        count = 0;
    }
    if count != 0 {
        return Err(D::InvalidArgument);
    }
    Ok(dictionary)
}

fn compose(local: [f64; 6], top: [f64; 6], scale: f64) -> [f64; 6] {
    let [a, b, c, d, x, y] = local;
    let [m11, m12, m21, m22, tx, ty] = top;
    [
        (a * m11 + b * m21) * scale,
        (a * m12 + b * m22) * scale,
        (c * m11 + d * m21) * scale,
        (c * m12 + d * m22) * scale,
        ((x * m11 + y * m21) + tx) * scale,
        ((x * m12 + y * m22) + ty) * scale,
    ]
}

pub(super) fn prepare_cff_matrices(
    font: &cff::Font,
    units_per_em: u16,
) -> Direct2dResult<Vec<CffSourceMatrix>> {
    let data = font.data();
    if data.len() < 4 || data[1] != 0 {
        return Err(D::InvalidArgument);
    }
    let mut cursor = usize::from(data[2]);
    let names = cff::Index::read(data, &mut cursor).map_err(font_error)?;
    let tops = cff::Index::read(data, &mut cursor).map_err(font_error)?;
    if names.len() != 1 || tops.len() != 1 {
        return Err(D::InvalidArgument);
    }
    let mut top = read_dictionary(tops.get(0).map_err(font_error)?)?;
    let dictionaries = font.font_dictionaries();
    if top.cid == dictionaries.is_empty() {
        return Err(D::InvalidArgument);
    }
    if !top.has_matrix {
        top.matrix = cff::OutlineTransform([0.001, 0.0, 0.0, 0.001, 0.0, 0.0]);
    }
    let count = dictionaries.len().max(1);
    let mut matrices = reserved::<CffSourceMatrix>(count as usize)?;
    for index in 0..count {
        let local = if dictionaries.is_empty() {
            Dictionary::default()
        } else {
            read_dictionary(dictionaries.get(index).map_err(font_error)?)?
        };
        if local.cid {
            return Err(D::InvalidArgument);
        }
        let matrix = compose(local.matrix.0, top.matrix.0, f64::from(units_per_em));
        if matrix.iter().any(|v| !v.is_finite()) {
            return Err(D::InvalidArgument);
        }
        let emits_contours = top.matrix.0[4..]
            .iter()
            .chain(&local.matrix.0[4..])
            .all(|&v| translation_is_zero(v))
            && matrices.first().is_none_or(|first| first.emits_contours);
        matrices.push(CffSourceMatrix {
            transform: cff::OutlineTransform(matrix),
            emits_contours,
        });
    }
    Ok(matrices)
}
