//! Cached original design outlines and exact DirectWrite positioned replay.
use super::{cff_source::*, metrics::*, *};
use crate::{
    font::{HorizontalMetricsInstance, SfntFace, Tag, VerticalMetricsInstance, cff, gvar},
    native_geometry::{NativeFillMode, NativeGeometryError, NativeRecordedPath},
    native_scene::wire,
    path::Segment,
};
use std::collections::HashMap;
use std::sync::Mutex;

const MAXIMUM_POINTS: usize = 1 << 20;

/// Reference from one original glyph occurrence to its prepared outline segments.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Direct2dPreparedGlyphOccurrence {
    /// Starting index in the prepared run's segment inventory.
    pub first_segment: u32,
    /// Number of segments for this occurrence, including zero for an inkless glyph.
    pub segment_count: u32,
}

/// Original immutable request and its ordered prepared outline inventory.
#[derive(Debug)]
pub struct Direct2dPreparedGlyphRun {
    request: Arc<Direct2dOriginalGlyphRequest>,
    segments: Vec<Segment>,
    occurrences: Vec<Direct2dPreparedGlyphOccurrence>,
}

impl Direct2dPreparedGlyphRun {
    /// Borrow the original request retained by this prepared generation.
    pub fn request(&self) -> &Arc<Direct2dOriginalGlyphRequest> {
        &self.request
    }

    /// Borrow the prepared outline segments in source occurrence order.
    pub fn segments(&self) -> &[Segment] {
        &self.segments
    }

    /// Borrow all source occurrence descriptors, including inkless glyph slots.
    pub fn occurrences(&self) -> &[Direct2dPreparedGlyphOccurrence] {
        &self.occurrences
    }

    /// The original baseline-local winding geometry. Target drawing applies
    /// its own captured transform, clip and layer scopes exactly once.
    pub fn fill_geometry(&self) -> Direct2dResult<NativeRecordedPath> {
        fill_geometry(&self.segments)
    }
}

#[derive(Debug)]
enum OutlineFamily {
    TrueType,
    Cff1 {
        face: cff::Font,
        matrices: Vec<CffSourceMatrix>,
    },
    Cff2(cff::Font2),
}

#[derive(Debug)]
struct DecodedGlyph {
    segments: Vec<Segment>,
    horizontal_advance: f32,
    horizontal_origin: f32,
    varied_y_max: Option<f32>,
}

#[derive(Clone, Copy, Debug)]
struct VerticalGlyph {
    advance_height: f32,
    top_origin: f32,
}

#[derive(Debug)]
struct VerticalState {
    source: Arc<Direct2dRetainedVerticalMetrics>,
    variation: VerticalMetricsInstance,
    glyphs: HashMap<u16, VerticalGlyph>,
}

#[derive(Debug, Default)]
struct GlyphCache {
    glyphs: HashMap<u16, Arc<DecodedGlyph>>,
    segments: usize,
    vertical: Option<VerticalState>,
}

/// One original selected face and its bounded original design-outline cache.
#[derive(Debug)]
pub struct Direct2dPreparedFont {
    source: Arc<Direct2dOriginalFont>,
    face: SfntFace,
    outlines: OutlineFamily,
    units_per_em: u16,
    horizontal_metric_count: u16,
    normalized: Vec<i16>,
    variation: Option<HorizontalMetricsInstance>,
    cache: Mutex<GlyphCache>,
}

impl Direct2dPreparedFont {
    /// Validate the selected original face and prepare its reusable outline state.
    pub fn new(source: Arc<Direct2dOriginalFont>) -> Direct2dResult<Arc<Self>> {
        let face = source.selected_sfnt()?;
        let glyph_count = source.metadata().glyph_count;
        let units_per_em = face
            .header_metrics()
            .filter(|value| value.units_per_em != 0)
            .ok_or(D::InvalidArgument)?
            .units_per_em;
        let count = face
            .horizontal_header_metrics()
            .filter(|h| (1..=glyph_count).contains(&h.number_of_horizontal_metrics))
            .ok_or(D::InvalidArgument)?
            .number_of_horizontal_metrics;
        let hmtx = face.table(Tag::new(*b"hmtx")).ok_or(D::InvalidArgument)?;
        if hmtx.bytes.len() < usize::from(count) * 4 + usize::from(glyph_count - count) * 2 {
            return Err(D::InvalidArgument);
        }

        let family = family(
            OUTLINE_TAGS.map(|tag| face.table(Tag::new(tag)).is_some()),
            source.metadata().face_type,
        )?;
        let outlines = if family == Family::TrueType {
            OutlineFamily::TrueType
        } else {
            let fvar = face.table(Tag::new(*b"fvar"));
            let hvar = face.table(Tag::new(*b"HVAR"));
            let avar = face.table(Tag::new(*b"avar"));
            if (fvar.is_none() && (hvar.is_some() || avar.is_some()))
                || hvar.is_some_and(|h| h.bytes.len() < 20 || u32_at(h.bytes, 4) == 0)
            {
                return Err(D::InvalidArgument);
            }
            validate_cff_directory(&face, family == Family::Cff2)?;
            let maxp = face.table(Tag::new(*b"maxp")).ok_or(D::InvalidArgument)?;
            if maxp.bytes.len() != 6 || u32_at(maxp.bytes, 0) != 0x0000_5000 {
                return Err(D::InvalidArgument);
            }
            if family == Family::Cff1 {
                if source.has_variations() || fvar.is_some() {
                    return Err(D::NotImplemented);
                }
                let font = face.cff1(glyph_count).map_err(font_error)?;
                let matrices = prepare_cff_matrices(&font, units_per_em)?;
                OutlineFamily::Cff1 {
                    face: font,
                    matrices,
                }
            } else {
                let font = face.cff2(glyph_count).map_err(font_error)?;
                if font.top_dictionary().font_matrix_scale != 1.0 / f64::from(units_per_em) {
                    return Err(D::NotImplemented);
                }
                OutlineFamily::Cff2(font)
            }
        };
        let normalized = normalized_coordinates(&face, &source)?;
        let variation = if normalized.is_empty() {
            None
        } else {
            face.horizontal_advance_variation_region_count(&normalized)
                .map_err(font_error)?;
            Some(
                face.prepare_horizontal_metrics_variation(&normalized)
                    .map_err(font_error)?,
            )
        };
        Ok(Arc::new(Self {
            source,
            face,
            outlines,
            units_per_em,
            horizontal_metric_count: count,
            normalized,
            variation,
            cache: Mutex::default(),
        }))
    }

    /// Borrow the original font generation held by this prepared face.
    pub fn source(&self) -> &Arc<Direct2dOriginalFont> {
        &self.source
    }

    /// Return the number of currently retained prepared glyph cache entries.
    pub fn cached_glyph_count(&self) -> Direct2dResult<usize> {
        Ok(self.cache.lock().map_err(|_| D::Failure)?.glyphs.len())
    }

    /// Prepare all source occurrences before publishing either the run or any
    /// new cache entries. No font callbacks occur during this operation.
    pub fn prepare(
        &self,
        request: Arc<Direct2dOriginalGlyphRequest>,
    ) -> Direct2dResult<Arc<Direct2dPreparedGlyphRun>> {
        if !Arc::ptr_eq(&request.font, &self.source) {
            return Err(D::InvalidArgument);
        }
        let sideways = request.sideways != 0;
        let right_to_left = request.bidi_level & 1 != 0;
        if request
            .rendering
            .as_ref()
            .is_none_or(|v| v.rendering_mode != 6)
            || request.measuring != Direct2dMeasuringMode::Natural
            || (sideways && right_to_left)
        {
            return Err(D::NotImplemented);
        }

        let scale = request.em_size / f32::from(self.units_per_em);
        if !scale.is_finite() || scale <= 0.0 {
            return Err(D::InvalidArgument);
        }
        let mut cache = self.cache.lock().map_err(|_| D::Failure)?;
        let mut new_vertical = None;
        let vertical = if sideways {
            if cache.vertical.is_none() {
                new_vertical = Some(self.prepare_vertical_state()?);
            }
            cache.vertical.as_ref().or(new_vertical.as_ref())
        } else {
            None
        };
        if vertical.is_some_and(|v| !v.source.has_metrics()) {
            return Err(D::NotImplemented);
        }

        let mut additions = HashMap::new();
        let mut vertical_additions = HashMap::new();
        let mut decoded_occurrences = reserved(request.indices.len())?;
        let (mut added_segments, mut output_segments) = (0, 0);
        for &glyph in &request.indices {
            let decoded = if let Some(decoded) = cache.glyphs.get(&glyph).or(additions.get(&glyph))
            {
                Arc::clone(decoded)
            } else {
                let remaining = MAXIMUM_SEGMENTS - cache.segments - added_segments;
                let decoded = Arc::new(self.decode(glyph, remaining)?);
                added_segments += decoded.segments.len();
                insert(&mut additions, glyph, decoded.clone())?;
                decoded
            };
            if decoded.segments.len() > MAXIMUM_SEGMENTS - output_segments {
                return Err(D::OutOfMemory);
            }
            output_segments += decoded.segments.len();
            let metrics = if let Some(vertical) = vertical {
                let metrics = if let Some(metrics) = vertical
                    .glyphs
                    .get(&glyph)
                    .or(vertical_additions.get(&glyph))
                {
                    *metrics
                } else {
                    let metrics = self.resolve_vertical(vertical, &decoded, glyph)?;
                    insert(&mut vertical_additions, glyph, metrics)?;
                    metrics
                };
                Some(metrics)
            } else {
                None
            };
            decoded_occurrences.push((decoded, metrics));
        }

        let mut segments = reserved(output_segments)?;
        let mut occurrences = reserved(request.indices.len())?;
        let mut pen = 0.0;
        for (index, (decoded, vertical)) in decoded_occurrences.iter().enumerate() {
            let design_advance = vertical.map_or(decoded.horizontal_advance, |v| v.advance_height);
            let advance = request
                .advances
                .as_ref()
                .map_or_else(|| design_advance * scale, |values| values[index]);
            let next_pen = pen + advance;
            let offset = request
                .offsets
                .as_ref()
                .map_or_else(Default::default, |v| v[index]);
            let glyph_pen = if right_to_left {
                -pen - design_advance * scale
            } else {
                pen
            };
            let advance_offset = if right_to_left {
                -offset.advance_offset
            } else {
                offset.advance_offset
            };
            let origin = [
                request.target.baseline[0] + glyph_pen + advance_offset,
                request.target.baseline[1] - offset.ascender_offset,
            ];
            if !next_pen.is_finite() || !finite(origin) {
                return Err(D::InvalidArgument);
            }
            let start = segments.len();
            let design_origin = if let Some(vertical) = vertical {
                [
                    decoded.horizontal_origin + decoded.horizontal_advance * 0.5,
                    vertical.top_origin,
                ]
            } else {
                [decoded.horizontal_origin, 0.0]
            };
            for &segment in &decoded.segments {
                segments.push(place_segment(
                    segment,
                    scale,
                    origin,
                    design_origin,
                    sideways,
                )?);
            }
            occurrences.push(Direct2dPreparedGlyphOccurrence {
                first_segment: start as u32,
                segment_count: (segments.len() - start) as u32,
            });
            pen = next_pen;
        }
        let prepared = Arc::new(Direct2dPreparedGlyphRun {
            request,
            segments,
            occurrences,
        });
        cache
            .glyphs
            .try_reserve(additions.len())
            .map_err(|_| D::OutOfMemory)?;
        if let Some(vertical) = cache.vertical.as_mut().or(new_vertical.as_mut())
            && sideways
        {
            vertical
                .glyphs
                .try_reserve(vertical_additions.len())
                .map_err(|_| D::OutOfMemory)?;
            vertical.glyphs.extend(vertical_additions);
        }
        cache.glyphs.extend(additions);
        cache.segments += added_segments;
        if new_vertical.is_some() {
            cache.vertical = new_vertical;
        }
        Ok(prepared)
    }

    fn decode(&self, glyph: u16, remaining: usize) -> Direct2dResult<DecodedGlyph> {
        let base = self
            .face
            .horizontal_glyph_metrics(glyph)
            .ok_or(D::InvalidArgument)?;
        let mut result = DecodedGlyph {
            segments: Vec::new(),
            horizontal_advance: f32::from(base.advance_width),
            horizontal_origin: 0.0,
            varied_y_max: None,
        };
        result.segments = match &self.outlines {
            OutlineFamily::TrueType => {
                let required = self.face.expanded_requirements(glyph).map_err(font_error)?;
                if required.path_segment_count as usize > remaining
                    || required.point_count as usize > MAXIMUM_POINTS
                    || required.simple_point_scratch_count as usize > MAXIMUM_POINTS
                {
                    return Err(D::OutOfMemory);
                }
                let original = self.face.glyph_data(glyph).ok_or(D::InvalidArgument)?;
                if !original.bytes.is_empty() {
                    result.horizontal_origin =
                        (i32::from(original.bounds[0]) - i32::from(base.left_side_bearing)) as f32;
                }
                if let Some(variation) = &self.variation {
                    let outline = self
                        .face
                        .varied_glyph_outline(glyph, &self.normalized)
                        .map_err(font_error)?;
                    let (minimum_x, maximum_y) = varied_bounds(outline.points())?;
                    result.varied_y_max = maximum_y;
                    let items = self.phantom_items(glyph)?;
                    let [left, right] =
                        gvar::horizontal_phantom_deltas(&self.face, glyph, &self.normalized, items)
                            .map_err(font_error)?;
                    result.horizontal_advance += right - left;
                    if variation.advance().uses_hvar() {
                        let advance_glyph = glyph.min(self.horizontal_metric_count - 1);
                        result.horizontal_advance = variation
                            .advance()
                            .design_advance_width_hvar(advance_glyph)
                            .map_err(font_error)?;
                    }
                    if !original.bytes.is_empty() {
                        result.horizontal_origin += left;
                        if let Some(delta) = variation
                            .left_side_bearing_variation(glyph)
                            .map_err(font_error)?
                        {
                            let minimum_x = minimum_x.ok_or(D::InvalidArgument)?;
                            result.horizontal_origin =
                                minimum_x - (f32::from(base.left_side_bearing) + delta);
                        }
                    }
                    copy(outline.segments())?
                } else {
                    let outline = self.face.glyph_outline(glyph).map_err(font_error)?;
                    copy(outline.segments())?
                }
            }
            OutlineFamily::Cff1 { face, matrices } => {
                let source_glyph = u32::from(glyph);
                let dictionary = face
                    .fd_select()
                    .map(|view| view.dictionary(source_glyph))
                    .transpose()
                    .map_err(font_error)?
                    .unwrap_or(0);
                let matrix = matrices
                    .get(dictionary as usize)
                    .ok_or(D::InvalidArgument)?;
                let mut transform = matrix.transform;
                transform.0[4] = 0.0;
                transform.0[5] = 0.0;
                let segments = face
                    .decode_segments(source_glyph, Some(transform), remaining)
                    .map_err(font_error)?;
                if matrix.emits_contours {
                    segments
                } else {
                    Vec::new()
                }
            }
            OutlineFamily::Cff2(face) => {
                let segments = face
                    .decode_segments(u32::from(glyph), &self.normalized, remaining)
                    .map_err(font_error)?;
                if let Some(variation) = &self.variation
                    && variation.advance().uses_hvar()
                {
                    result.horizontal_advance = variation
                        .advance()
                        .design_advance_width_hvar(glyph)
                        .map_err(font_error)?;
                }
                segments
            }
        };
        if !finite([result.horizontal_advance, result.horizontal_origin]) {
            return Err(D::InvalidArgument);
        }
        Ok(result)
    }

    fn phantom_items(&self, glyph: u16) -> Direct2dResult<u32> {
        let items = self
            .face
            .glyph_variation_item_count(glyph)
            .map_err(font_error)?;
        if items as usize > MAXIMUM_POINTS {
            return Err(D::OutOfMemory);
        }
        if let Some(gvar) = self.face.gvar().map_err(font_error)? {
            let (_, coordinates) = gvar.tuple_requirements(glyph).map_err(font_error)?;
            if coordinates as usize > MAXIMUM_POINTS {
                return Err(D::OutOfMemory);
            }
        }
        Ok(items)
    }

    fn prepare_vertical_state(&self) -> Direct2dResult<VerticalState> {
        let source = Direct2dRetainedVerticalMetrics::new(self.source.clone())?;
        let variation = self
            .face
            .prepare_vertical_metrics_variation(&self.normalized)
            .map_err(font_error)?;
        if !self.normalized.is_empty() && matches!(self.outlines, OutlineFamily::TrueType) {
            let data = self.face.data();
            let [glyf, loca, gvar] = tables(&self.face, [*b"glyf", *b"loca", *b"gvar"]);
            if glyf.strict(data)?.is_none()
                || loca.strict(data)?.is_none()
                || self.normalized.len()
                    != usize::from(self.face.variation_axis_count().map_err(font_error)?)
                || self
                    .normalized
                    .iter()
                    .any(|v| !(-16384..=16384).contains(v))
            {
                return Err(D::InvalidArgument);
            }
            if let Some(gvar) = gvar.strict(data)? {
                validate_gvar(gvar)?;
            }
        }
        Ok(VerticalState {
            source,
            variation,
            glyphs: HashMap::new(),
        })
    }

    fn resolve_vertical(
        &self,
        vertical: &VerticalState,
        decoded: &DecodedGlyph,
        glyph: u16,
    ) -> Direct2dResult<VerticalGlyph> {
        let base = vertical.source.read_base(glyph)?;
        let mut advance_height = f32::from(base.advance_height);
        let mut top_origin = base.top_origin as f32;
        let mut has_origin = base.has_origin;
        if !has_origin && !matches!(self.outlines, OutlineFamily::TrueType) {
            let contour = vertical
                .source
                .read_directwrite_outline(glyph, &decoded.segments)?;
            top_origin = contour.top_origin as f32;
            has_origin = contour.has_origin;
        }
        let delta = vertical.variation.variation(glyph).map_err(font_error)?;
        match self.outlines {
            OutlineFamily::TrueType if !self.normalized.is_empty() => {
                let [top, bottom] = gvar::vertical_phantom_deltas(
                    &self.face,
                    glyph,
                    &self.normalized,
                    self.phantom_items(glyph)?,
                )
                .map_err(font_error)?;
                advance_height += if delta.uses_vvar {
                    delta.advance_height
                } else {
                    top - bottom
                };
                if has_origin {
                    if let Some(bearing) = delta.top_side_bearing {
                        let maximum = decoded.varied_y_max.ok_or(D::InvalidArgument)?;
                        top_origin = maximum + (f32::from(base.top_side_bearing) + bearing);
                    } else {
                        top_origin += top;
                    }
                }
            }
            OutlineFamily::Cff2(_) => {
                if delta.uses_vvar {
                    advance_height += delta.advance_height;
                }
                if delta.vertical_origin_y.is_some() && !base.has_origin {
                    return Err(D::InvalidArgument);
                }
            }
            _ => {}
        }
        if !finite([advance_height, top_origin]) {
            return Err(D::InvalidArgument);
        }
        if !decoded.segments.is_empty() && !has_origin {
            return Err(D::NotImplemented);
        }
        Ok(VerticalGlyph {
            advance_height,
            top_origin,
        })
    }
}

fn insert<T>(items: &mut HashMap<u16, T>, key: u16, value: T) -> Direct2dResult<()> {
    items.try_reserve(1).map_err(|_| D::OutOfMemory)?;
    items.insert(key, value);
    Ok(())
}

fn normalized_coordinates(
    face: &SfntFace,
    source: &Direct2dOriginalFont,
) -> Direct2dResult<Vec<i16>> {
    let Some(fvar) = face.table(Tag::new(*b"fvar")) else {
        return if source.has_variations() {
            Err(D::InvalidArgument)
        } else {
            Ok(Vec::new())
        };
    };
    let source_axes = source.axis_values().ok_or(D::NotImplemented)?;
    if !source.has_variations() || fvar.bytes.len() < 16 || u32_at(fvar.bytes, 0) != 0x0001_0000 {
        return Err(D::InvalidArgument);
    }
    let source_order = face.variation_axes().map_err(font_error)?;
    let count = source_order.len();
    if count == 0 {
        return Err(D::InvalidArgument);
    }
    let mut captured = HashMap::new();
    captured
        .try_reserve(source_axes.len())
        .map_err(|_| D::OutOfMemory)?;
    for item in source_axes {
        if !item.value.is_finite()
            || captured
                .insert(item.tag.to_le_bytes(), item.value)
                .is_some()
        {
            return Err(D::InvalidArgument);
        }
    }
    let mut normalized = reserved(count)?;
    for (index, axis) in source_order.enumerate() {
        let coordinate = captured
            .remove(&axis.tag.0.to_be_bytes())
            .ok_or(D::InvalidArgument)?;
        normalized.push(
            face.normalize_variation_design_coordinate(index as u16, coordinate)
                .map_err(font_error)?,
        );
    }
    let standard = [*b"wght", *b"wdth", *b"ital", *b"slnt", *b"opsz"];
    if captured.keys().any(|tag| !standard.contains(tag)) {
        return Err(D::NotImplemented);
    }
    if let Some(table) = face.table(Tag::new(*b"gvar")) {
        validate_gvar(table.bytes)?;
        let header = face
            .gvar()
            .map_err(font_error)?
            .ok_or(D::InvalidArgument)?
            .header();
        if usize::from(header.axis_count) != count
            || header.glyph_count != source.metadata().glyph_count
        {
            return Err(D::InvalidArgument);
        }
    }
    Ok(normalized)
}

fn validate_gvar(bytes: &[u8]) -> Direct2dResult<()> {
    if bytes.len() < 20 || u32_at(bytes, 0) != 0x0001_0000 || bytes[14] != 0 || bytes[15] & !1 != 0
    {
        return Err(D::InvalidArgument);
    }
    Ok(())
}

fn varied_bounds(points: &[[f32; 2]]) -> Direct2dResult<(Option<f32>, Option<f32>)> {
    if points.is_empty() {
        return Ok((None, None));
    }
    let mut minimum_x = f32::INFINITY;
    let mut maximum_y = f32::NEG_INFINITY;
    for &[x, y] in points {
        if !finite([x, y]) {
            return Err(D::InvalidArgument);
        }
        if x < minimum_x {
            minimum_x = x;
        }
        if y > maximum_y {
            maximum_y = y;
        }
    }
    Ok((Some(minimum_x), Some(maximum_y)))
}

fn place_segment(
    mut segment: Segment,
    scale: f32,
    origin: [f32; 2],
    design_origin: [f32; 2],
    sideways: bool,
) -> Direct2dResult<Segment> {
    if segment.kind > 2 {
        return Err(D::InvalidArgument);
    }
    for (index, point) in segment.points[..segment.kind as usize + 2]
        .iter_mut()
        .enumerate()
    {
        let [x, y] = *point;
        *point = if sideways {
            if index < 2 {
                [
                    (y - design_origin[1]) * -scale + origin[0],
                    (x - design_origin[0]) * -scale + origin[1],
                ]
            } else {
                [
                    -(y - design_origin[1]) * scale + origin[0],
                    -(x - design_origin[0]) * scale + origin[1],
                ]
            }
        } else {
            let y = if index < 2 {
                (y - 0.0) * -scale
            } else {
                -y * scale
            };
            [(x - design_origin[0]) * scale + origin[0], y + origin[1]]
        };
        if !finite(*point) {
            return Err(D::InvalidArgument);
        }
    }
    Ok(segment)
}

pub(super) fn fill_geometry(source: &[Segment]) -> Direct2dResult<NativeRecordedPath> {
    let mut segments = reserved(source.len())?;
    segments.extend(source.iter().map(|value| {
        let [p0, p1, p2, p3] = value.points.map(wire_point);
        let [pad0, pad1, pad2] = value.parameters;
        wire::PathSegment {
            p0,
            p1,
            p2,
            p3,
            kind: value.kind,
            pad0,
            pad1,
            pad2,
        }
    }));
    NativeRecordedPath::from_fill(&segments, NativeFillMode::Winding).map_err(geometry_error)
}

pub(super) fn wire_point([x, y]: [f32; 2]) -> wire::Point {
    wire::Point { x, y }
}

pub(super) fn geometry_error(error: NativeGeometryError) -> D {
    match error {
        NativeGeometryError::OutOfMemory => D::OutOfMemory,
        NativeGeometryError::Unsupported => D::NotImplemented,
        NativeGeometryError::InternalError => D::Failure,
        _ => D::InvalidArgument,
    }
}
