//! Strict original-face vertical metrics and separate CFF origin policies.
use super::*;
use crate::{font::SfntFace, path::Segment};

pub(super) const OUTLINE_TAGS: [[u8; 4]; 4] = [*b"glyf", *b"loca", *b"CFF ", *b"CFF2"];

/// Provenance of a vertical glyph origin.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum Direct2dVerticalOriginKind {
    /// The source admits no vertical origin for this glyph.
    #[default]
    Unavailable,
    /// Origin derived from the TrueType glyph bounds and signed bearing.
    TrueTypeBounds,
    /// Origin selected from the original CFF vertical-origin table.
    CffVorg,
    /// Origin derived from the exact CFF contour bounds.
    CffContour,
    /// Origin derived from the original DirectWrite CFF control-point policy.
    CffDirectWriteControls,
}

/// Original vertical metrics and integer origin of one font glyph.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Direct2dVerticalGlyphMetrics {
    /// Original vertical advance, in font design units.
    pub advance_height: u16,
    /// Original signed top side bearing, in font design units.
    pub top_side_bearing: i16,
    /// Upper vertical origin, when the origin is present.
    pub top_origin: i32,
    /// Lower vertical origin, when the origin is present.
    pub bottom_origin: i32,
    /// Indicates whether the origin fields are available.
    pub has_origin: bool,
    /// Original source used to select the origin.
    pub origin_kind: Direct2dVerticalOriginKind,
}

/// Vertical metrics with outline-derived origin coordinates where available.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Direct2dVerticalOutlineMetrics {
    /// Upper vertical origin in font design units.
    pub top_origin: f64,
    /// Lower vertical origin in font design units.
    pub bottom_origin: f64,
    /// Original vertical advance in font design units.
    pub advance_height: u16,
    /// Original signed top side bearing in font design units.
    pub top_side_bearing: i16,
    /// Indicates whether the outline origin fields are available.
    pub has_origin: bool,
    /// Source policy used to select the outline origin.
    pub origin_kind: Direct2dVerticalOriginKind,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) enum Family {
    TrueType,
    Cff1,
    Cff2,
}

pub(super) fn family(tags: [bool; 4], source_type: u32) -> Direct2dResult<Family> {
    let [glyf, loca, cff1, cff2] = tags;
    let count = u32::from(glyf || loca) + u32::from(cff1) + u32::from(cff2);
    if count == 0 {
        return Err(D::NotImplemented);
    }
    if count != 1 || glyf != loca || (source_type == 0 && glyf) || (source_type == 1 && !glyf) {
        return Err(D::InvalidArgument);
    }
    Ok(if glyf {
        Family::TrueType
    } else if cff1 {
        Family::Cff1
    } else {
        Family::Cff2
    })
}

#[derive(Clone, Copy, Debug)]
pub(super) struct RawTable {
    count: u32,
    offset: usize,
    length: usize,
}

impl RawTable {
    pub(super) fn present(self) -> bool {
        self.count != 0
    }

    fn extent(self, data: &[u8]) -> Option<&[u8]> {
        data.get(self.offset..self.offset.checked_add(self.length)?)
    }

    pub(super) fn strict(self, data: &[u8]) -> Direct2dResult<Option<&[u8]>> {
        match self.count {
            0 => Ok(None),
            1 => self.extent(data).map(Some).ok_or(D::InvalidArgument),
            _ => Err(D::InvalidArgument),
        }
    }
}

pub(super) fn records(face: &SfntFace) -> impl Iterator<Item = ([u8; 4], RawTable)> + '_ {
    let directory = face.face_offset() as usize + 12;
    let end = directory + usize::from(face.table_count()) * 16;
    face.data()[directory..end].chunks_exact(16).map(|record| {
        (
            record[..4].try_into().expect("fixed directory record"),
            RawTable {
                count: 1,
                offset: u32_at(record, 8) as usize,
                length: u32_at(record, 12) as usize,
            },
        )
    })
}

pub(super) fn tables<const N: usize>(face: &SfntFace, tags: [[u8; 4]; N]) -> [RawTable; N] {
    let mut result = [RawTable {
        count: 0,
        offset: 0,
        length: 0,
    }; N];
    for (tag, mut table) in records(face) {
        if let Some(index) = tags.iter().position(|v| *v == tag) {
            table.count += result[index].count;
            result[index] = table;
        }
    }
    result
}

fn u16_at(data: &[u8], offset: usize) -> u16 {
    u16::from_be_bytes([data[offset], data[offset + 1]])
}

fn i16_at(data: &[u8], offset: usize) -> i16 {
    u16_at(data, offset) as i16
}

pub(super) fn u32_at(data: &[u8], offset: usize) -> u32 {
    u32::from(u16_at(data, offset)) << 16 | u32::from(u16_at(data, offset + 2))
}

/// The selected source's original vhea/vmtx generation. It can hold a successful
/// absence result independently of horizontal preparation or any VVAR instance.
#[derive(Debug)]
pub struct Direct2dRetainedVerticalMetrics {
    source: Arc<Direct2dOriginalFont>,
    face: SfntFace,
    vmtx: Option<RawTable>,
    vorg: Option<RawTable>,
    metric_count: u16,
    family: Family,
}

impl Direct2dRetainedVerticalMetrics {
    /// Validate and retain the original vertical table inventory of the selected face.
    pub fn new(source: Arc<Direct2dOriginalFont>) -> Direct2dResult<Arc<Self>> {
        let face = source.selected_sfnt()?;
        let glyph_count = source.metadata().glyph_count;
        if glyph_count == 0 {
            return Err(D::InvalidArgument);
        }
        let tags = tables(
            &face,
            [
                *b"glyf", *b"loca", *b"CFF ", *b"CFF2", *b"vhea", *b"vmtx", *b"VORG",
            ],
        );
        let [glyf, loca, cff1, cff2, vhea, vmtx, vorg] = tags;
        let family = family(
            [
                glyf.present(),
                loca.present(),
                cff1.present(),
                cff2.present(),
            ],
            source.metadata().face_type,
        )?;
        let data = face.data();
        for table in &tags[..6] {
            table.strict(data)?;
        }
        let metric_count = match (vhea.strict(data)?, vmtx.strict(data)?) {
            (Some(header), Some(metrics)) => {
                if header.len() < 36 {
                    return Err(D::InvalidArgument);
                }
                let version = u32_at(header, 0);
                if !matches!(version, 0x0001_0000 | 0x0001_1000)
                    || (version == 0x0001_0000 && i16_at(header, 8) != 0)
                    || (24..=32).step_by(2).any(|at| u16_at(header, at) != 0)
                {
                    return Err(D::InvalidArgument);
                }
                let count = u16_at(header, 34);
                if count == 0
                    || count > glyph_count
                    || metrics.len() < usize::from(count) * 4 + usize::from(glyph_count - count) * 2
                {
                    return Err(D::InvalidArgument);
                }
                count
            }
            (None, None) => 0,
            _ => return Err(D::InvalidArgument),
        };
        let mut selected_vorg = None;
        if family != Family::TrueType
            && let Some(data) = vorg.strict(data)?
        {
            if data.len() < 8 || u32_at(data, 0) != 0x0001_0000 {
                return Err(D::InvalidArgument);
            }
            let count = usize::from(u16_at(data, 6));
            let records = data.get(8..8 + count * 4).ok_or(D::InvalidArgument)?;
            let mut previous = None;
            for record in records.chunks_exact(4) {
                let glyph = u16_at(record, 0);
                if glyph >= glyph_count || previous.is_some_and(|last| glyph <= last) {
                    return Err(D::InvalidArgument);
                }
                previous = Some(glyph);
            }
            selected_vorg = Some(vorg);
        }
        Ok(Arc::new(Self {
            source,
            face,
            vmtx: vmtx.present().then_some(vmtx),
            vorg: selected_vorg,
            metric_count,
            family,
        }))
    }

    /// Borrow the exact original font generation used for these metrics.
    pub fn source(&self) -> &Arc<Direct2dOriginalFont> {
        &self.source
    }

    /// Report whether the face supplies original vertical metrics.
    pub fn has_metrics(&self) -> bool {
        self.vmtx.is_some()
    }

    /// Read the base metrics and any table-proven origin of the selected glyph.
    pub fn read_base(&self, glyph: u16) -> Direct2dResult<Direct2dVerticalGlyphMetrics> {
        if glyph >= self.source.metadata().glyph_count {
            return Err(D::InvalidArgument);
        }
        let metrics = self
            .vmtx
            .and_then(|vmtx| vmtx.extent(self.face.data()))
            .ok_or(D::NotImplemented)?;
        let count = self.metric_count;
        let advance = usize::from(glyph.min(count - 1)) * 4;
        let bearing = if glyph < count {
            advance + 2
        } else {
            usize::from(count) * 4 + usize::from(glyph - count) * 2
        };
        let mut result = Direct2dVerticalGlyphMetrics {
            advance_height: u16_at(metrics, advance),
            top_side_bearing: i16_at(metrics, bearing),
            ..Default::default()
        };
        if self.family == Family::TrueType {
            let original = self.face.glyph_data(glyph).ok_or(D::InvalidArgument)?;
            if !original.bytes.is_empty() {
                let [min_x, min_y, max_x, max_y] = original.bounds;
                if min_y > max_y || min_x > max_x {
                    return Err(D::InvalidArgument);
                }
                result.top_origin = i32::from(max_y) + i32::from(result.top_side_bearing);
                result.has_origin = true;
                result.origin_kind = Direct2dVerticalOriginKind::TrueTypeBounds;
            }
        } else if let Some(vorg) = self.vorg.and_then(|table| table.extent(self.face.data())) {
            let count = usize::from(u16_at(vorg, 6));
            let mut top = i16_at(vorg, 4);
            let (mut low, mut high) = (0, count);
            while low < high {
                let middle = low + (high - low) / 2;
                let offset = 8 + middle * 4;
                match u16_at(vorg, offset).cmp(&glyph) {
                    std::cmp::Ordering::Less => low = middle + 1,
                    std::cmp::Ordering::Greater => high = middle,
                    std::cmp::Ordering::Equal => {
                        top = i16_at(vorg, offset + 2);
                        break;
                    }
                }
            }
            result.top_origin = i32::from(top);
            result.has_origin = true;
            result.origin_kind = Direct2dVerticalOriginKind::CffVorg;
        }
        if result.has_origin {
            result.bottom_origin = result.top_origin - i32::from(result.advance_height);
        }
        Ok(result)
    }

    /// CFF exact cubic/quadratic curve extrema in original design units.
    /// The caller supplies the selected glyph's own matrix-transformed contours.
    pub fn read_outline(
        &self,
        glyph: u16,
        contours: &[Segment],
    ) -> Direct2dResult<Direct2dVerticalOutlineMetrics> {
        self.read_outline_metrics(glyph, contours, false)
    }

    /// Original DirectWrite's distinct CFF control-point envelope policy.
    pub fn read_directwrite_outline(
        &self,
        glyph: u16,
        contours: &[Segment],
    ) -> Direct2dResult<Direct2dVerticalOutlineMetrics> {
        self.read_outline_metrics(glyph, contours, true)
    }

    fn read_outline_metrics(
        &self,
        glyph: u16,
        contours: &[Segment],
        directwrite_controls: bool,
    ) -> Direct2dResult<Direct2dVerticalOutlineMetrics> {
        if self.family == Family::TrueType {
            return Err(D::NotImplemented);
        }
        let base = self.read_base(glyph)?;
        let mut result = Direct2dVerticalOutlineMetrics {
            advance_height: base.advance_height,
            top_side_bearing: base.top_side_bearing,
            ..Default::default()
        };
        if base.has_origin {
            result.top_origin = f64::from(base.top_origin);
            result.bottom_origin = f64::from(base.bottom_origin);
            result.has_origin = true;
            result.origin_kind = base.origin_kind;
        } else if !contours.is_empty() {
            let mut top = f64::NEG_INFINITY;
            for segment in contours {
                include_contour_top(segment, &mut top, directwrite_controls)?;
            }
            result.top_origin = top + f64::from(base.top_side_bearing);
            result.bottom_origin = result.top_origin - f64::from(base.advance_height);
            if !result.top_origin.is_finite() || !result.bottom_origin.is_finite() {
                return Err(D::InvalidArgument);
            }
            result.has_origin = true;
            result.origin_kind = if directwrite_controls {
                Direct2dVerticalOriginKind::CffDirectWriteControls
            } else {
                Direct2dVerticalOriginKind::CffContour
            };
        }
        Ok(result)
    }
}

fn quadratic_value(p0: f64, p1: f64, p2: f64, t: f64) -> f64 {
    let left = (1.0 - t) * p0 + t * p1;
    let right = (1.0 - t) * p1 + t * p2;
    (1.0 - t) * left + t * right
}

fn cubic_value(p0: f64, p1: f64, p2: f64, p3: f64, t: f64) -> f64 {
    let left = quadratic_value(p0, p1, p2, t);
    let right = quadratic_value(p1, p2, p3, t);
    (1.0 - t) * left + t * right
}

fn include_contour_top(segment: &Segment, top: &mut f64, controls: bool) -> Direct2dResult<()> {
    if segment.kind > 2 {
        return Err(D::InvalidArgument);
    }
    let count = segment.kind as usize + 2;
    if segment.points[..count].iter().any(|&p| !finite(p)) {
        return Err(D::InvalidArgument);
    }
    let [p0, p1, p2, p3] = segment.points.map(|p| f64::from(p[1]));
    if controls {
        for p in &segment.points[..count] {
            *top = top.max(f64::from(p[1]));
        }
        return Ok(());
    }
    *top = top.max(p0.max(f64::from(segment.points[count - 1][1])));
    match segment.kind {
        0 => {}
        1 => {
            let first = p1 - p0;
            let second = p2 - p1;
            let denominator = first - second;
            if denominator != 0.0 {
                let t = first / denominator;
                if t > 0.0 && t < 1.0 {
                    *top = top.max(quadratic_value(p0, p1, p2, t));
                }
            }
        }
        _ => {
            let first = p1 - p0;
            let middle = p2 - p1;
            let last = p3 - p2;
            let a = first - 2.0 * middle + last;
            let b = 2.0 * (middle - first);
            let c = first;
            let mut include = |t| {
                if t > 0.0 && t < 1.0 {
                    *top = top.max(cubic_value(p0, p1, p2, p3, t));
                }
            };
            if a == 0.0 {
                if b != 0.0 {
                    include(-c / b);
                }
            } else {
                let discriminant = b * b - 4.0 * a * c;
                if discriminant == 0.0 {
                    include(-b / (2.0 * a));
                } else if discriminant > 0.0 {
                    let q = -0.5 * (b + discriminant.sqrt().copysign(b));
                    include(q / a);
                    if q != 0.0 {
                        include(c / q);
                    }
                }
            }
        }
    }
    Ok(())
}
