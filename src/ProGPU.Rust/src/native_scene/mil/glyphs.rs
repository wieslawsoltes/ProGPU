//! Original MIL glyph-run packets and owned design/hinted font bindings.
use super::*;
use crate::{
    font::{FontData, SfntFace},
    text::{hinting::NATIVE_HINTED_NO_OUTLINE, native_paragraph::NativeParagraphGeometry},
};

mod replay;
pub(super) use replay::{GlyphSceneCache, GlyphScope, prepare_spatial_glyph_mask};

const SIDEWAYS: u16 = 0x0001;
const HAS_OFFSETS: u16 = 0x0010;
const MAXIMUM_FONT_BYTES: usize = 256 * 1024 * 1024;

#[derive(Clone, Debug)]
struct FontBinding {
    face: SfntFace,
    style_simulations: u32,
}

#[derive(Clone, Debug)]
struct HintedBinding {
    source: Arc<NativeParagraphGeometry>,
    positioned_indices: Arc<[u32]>,
}

/// Original positioned MIL glyph-run record. Its process-local font pointer is
/// ignored at packet ingestion. Explicit sideband bindings own the font data.
#[derive(Clone, Debug)]
pub struct MilGlyphRun {
    flags: u16,
    origin: [f32; 2],
    em_size: f32,
    bounds: [f64; 4],
    bidi_level: u16,
    measuring_method: u16,
    glyph_indices: Arc<[u16]>,
    advances: Arc<[f32]>,
    offsets: Option<Arc<[[f32; 2]]>>,
    font: Option<FontBinding>,
    hinted: Option<HintedBinding>,
}

impl MilGlyphRun {
    /// Original placement flags, including sideways and offset-array admission.
    pub fn flags(&self) -> u16 {
        self.flags
    }

    /// Original baseline origin in logical coordinates.
    pub fn origin(&self) -> [f32; 2] {
        self.origin
    }

    /// Original logical em size used by the source GlyphRun.
    pub fn em_size(&self) -> f32 {
        self.em_size
    }

    /// Authored glyph-run bounds as X, Y, width and height in logical units.
    pub fn bounds(&self) -> [f64; 4] {
        self.bounds
    }

    /// Original bidirectional embedding level.
    pub fn bidi_level(&self) -> u16 {
        self.bidi_level
    }

    /// Original native measuring-method value.
    pub fn measuring_method(&self) -> u16 {
        self.measuring_method
    }

    /// Font glyph indices in their original positioned order.
    pub fn indices(&self) -> &[u16] {
        &self.glyph_indices
    }

    /// Original logical advances in source glyph order.
    pub fn advances(&self) -> &[f32] {
        &self.advances
    }

    /// Optional per-glyph advance and ascender offsets in source order.
    pub fn offsets(&self) -> Option<&[[f32; 2]]> {
        self.offsets.as_deref()
    }

    /// Borrow the selected font face owned by this run, if present.
    pub fn font(&self) -> Option<&SfntFace> {
        self.font.as_ref().map(|font| &font.face)
    }

    /// Original font simulation flags from the selected font binding.
    pub fn style_simulations(&self) -> Option<u32> {
        self.font.as_ref().map(|font| font.style_simulations)
    }

    /// Borrow the captured hinted source generation and its selected occurrence indices.
    pub fn hinted_source(&self) -> Option<(&Arc<NativeParagraphGeometry>, &[u32])> {
        self.hinted
            .as_ref()
            .map(|value| (&value.source, value.positioned_indices.as_ref()))
    }

    fn from_packet(view: MilCommandView<'_>, existing_kind: Option<u32>) -> Result<Self> {
        let header = MilCommand::GlyphRunCreate.fixed_header_size();
        if view.kind != MilCommand::GlyphRunCreate || view.packet.len() < header {
            return Err(MilStatus::MalformedBatch);
        }
        let _ignored_process_font = view.long(8)?;
        let flags = half(view.packet, 16)?;
        let origin = view.floats(20)?;
        let em_size = view.float(28)?;
        let bounds = view.doubles(32)?;
        let count = usize::from(half(view.packet, 64)?);
        let bidi_level = half(view.packet, 68)?;
        let measuring_method = half(view.packet, 72)?;
        if count == 0
            || flags & !(SIDEWAYS | HAS_OFFSETS) != 0
            || !finite_point(origin)
            || !em_size.is_finite()
            || em_size <= 0.0
            || !bounds.into_iter().all(fits_f32)
            || bounds[2] < 0.0
            || bounds[3] < 0.0
            || measuring_method > 2
        {
            return Err(MilStatus::MalformedBatch);
        }
        let index_end = header + count * 2;
        let advance_end = index_end + count * 4;
        let with_offsets = flags & HAS_OFFSETS != 0;
        let end = advance_end + if with_offsets { count * 8 } else { 0 };
        let padded = (end + 3) & !3;
        if view.packet.len() != padded || view.packet[end..padded].iter().any(|&v| v != 0) {
            return Err(MilStatus::MalformedBatch);
        }
        if existing_kind.is_some_and(|kind| kind != TYPE_GLYPH_RUN) {
            return Err(MilStatus::ResourceTypeMismatch);
        }

        let mut glyph_indices = reserved(count)?;
        let mut advances = reserved(count)?;
        let mut offsets = if with_offsets {
            Some(reserved(count)?)
        } else {
            None
        };
        for index in 0..count {
            glyph_indices.push(half(view.packet, header + index * 2)?);
            let advance = view.float(index_end + index * 4)?;
            if !advance.is_finite() {
                return Err(MilStatus::MalformedBatch);
            }
            advances.push(advance);
            if let Some(offsets) = &mut offsets {
                let offset = view.floats(advance_end + index * 8)?;
                if !finite_point(offset) {
                    return Err(MilStatus::MalformedBatch);
                }
                offsets.push(offset);
            }
        }
        Ok(Self {
            flags,
            origin,
            em_size,
            bounds,
            bidi_level,
            measuring_method,
            glyph_indices: glyph_indices.into(),
            advances: advances.into(),
            offsets: offsets.map(Arc::from),
            font: None,
            hinted: None,
        })
    }

    fn position(&self, index: usize, cursor: f32) -> [f32; 2] {
        let [dx, dy] = self.offsets.as_ref().map_or([0.0; 2], |v| v[index]);
        [self.origin[0] + cursor + dx, self.origin[1] + 0.0 + dy]
    }
}

/// Actual source dependencies of a typed GlyphRunDrawing resource or operation.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct MilGlyphRunDrawing {
    /// Typed GlyphRun handle containing the positioned glyph inventory.
    pub glyph_run: u32,
    /// Source foreground brush handle for the entire glyph run.
    pub foreground_brush: u32,
}

impl MilGlyphRunDrawing {
    pub(super) fn from_drawing(view: MilCommandView<'_>) -> Result<Self> {
        if view.kind != MilCommand::GlyphRunDrawing {
            return Err(MilStatus::ResourceTypeMismatch);
        }
        let view = view.exact()?;
        Ok(Self {
            glyph_run: view.word(8)?,
            foreground_brush: view.word(12)?,
        })
    }

    pub(super) fn from_draw(view: MilCommandView<'_>) -> Result<Self> {
        if view.kind != MilCommand::DrawGlyphRun {
            return Err(MilStatus::MalformedBatch);
        }
        let view = view.exact()?;
        Ok(Self {
            glyph_run: view.word(8)?,
            foreground_brush: view.word(4)?,
        })
    }
}

impl ResourceGraph {
    pub(super) fn glyph_run(&self, handle: u32) -> Result<&Arc<MilGlyphRun>> {
        match &self.require(handle, TYPE_GLYPH_RUN)?.body {
            Body::GlyphRun(run) => Ok(run),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    pub(super) fn apply_glyph_run_create(
        &mut self,
        view: MilCommandView<'_>,
        metrics: &mut MilBatchMetrics,
    ) -> Result<()> {
        let handle = view.word(4)?;
        if handle == 0 {
            return Err(MilStatus::MalformedBatch);
        }
        let previous = self.resources.get(&handle);
        let mut run = MilGlyphRun::from_packet(view, previous.map(|value| value.kind))?;
        if let Some(resource) = previous {
            if let Body::GlyphRun(previous) = &resource.body {
                run.font = previous.font.clone();
            }
            self.update(handle, Body::GlyphRun(Arc::new(run)))?;
        } else {
            self.resources
                .try_reserve(1)
                .map_err(|_| MilStatus::CapacityExceeded)?;
            self.resources.insert(
                handle,
                Resource {
                    kind: TYPE_GLYPH_RUN,
                    generation: 1,
                    body: Body::GlyphRun(Arc::new(run)),
                },
            );
            metrics.created_resource_count += 1;
        }
        metrics.updated_resource_count += 1;
        Ok(())
    }
}

impl MilChannel {
    /// Borrow the current immutable GlyphRun generation.
    pub fn glyph_run(&self, handle: u32) -> Result<&Arc<MilGlyphRun>> {
        self.graph.glyph_run(handle)
    }

    /// Read the retained drawing's GlyphRun and foreground brush handles.
    pub fn glyph_run_drawing(&self, handle: u32) -> Result<MilGlyphRunDrawing> {
        let record = self.graph.record(handle, TYPE_GLYPH_RUN_DRAWING)?;
        MilGlyphRunDrawing::from_drawing(record.view())
    }

    /// The original SFNT sideband owns the selected complete font. Byte-equal
    /// channel bindings share storage and each binding retains its own face.
    pub fn set_glyph_run_font_sfnt(
        &mut self,
        handle: u32,
        face_index: u32,
        style_simulations: u32,
        font_data: &[u8],
    ) -> Result<()> {
        let mut run = (**self.graph.glyph_run(handle)?).clone();
        if font_data.is_empty()
            || font_data.len() > MAXIMUM_FONT_BYTES
            || face_index > u32::from(u16::MAX)
            || style_simulations & !3 != 0
        {
            return Err(MilStatus::InvalidArgument);
        }
        let shared = self.graph.resources.values().find_map(|resource| {
            let Body::GlyphRun(run) = &resource.body else {
                return None;
            };
            let face = run.font()?;
            (face.data() == font_data).then(|| face.storage().clone())
        });
        let storage = match shared {
            Some(data) => data,
            None => {
                let mut bytes = reserved(font_data.len())?;
                bytes.extend_from_slice(font_data);
                FontData::shared(Arc::new(bytes))
            }
        };
        let face =
            SfntFace::from_storage(storage, face_index).map_err(|_| MilStatus::InvalidArgument)?;
        run.font = Some(FontBinding {
            face,
            style_simulations,
        });
        run.hinted = None;
        self.graph.update(handle, Body::GlyphRun(Arc::new(run)))?;
        self.build_cache = None;
        Ok(())
    }

    /// Retain explicit original hinted paragraph geometry after all positioned
    /// slots and the source font/bounds agree with the existing glyph run.
    #[expect(
        clippy::too_many_arguments,
        reason = "The public glyph binding preserves independent original occurrence, face, DPI and placement metadata"
    )]
    pub fn set_glyph_run_hinted_source(
        &mut self,
        handle: u32,
        source: Arc<NativeParagraphGeometry>,
        positioned_indices: &[u32],
        font_index: u32,
        dpi: f32,
        logical_origin: [f32; 2],
        basis: wire::Affine2d,
    ) -> Result<()> {
        let mut run = (**self.graph.glyph_run(handle)?).clone();
        if positioned_indices.is_empty()
            || positioned_indices.len() > usize::from(u16::MAX)
            || !dpi.is_finite()
            || dpi <= 0.0
            || dpi != source.dpi_scale()
            || !finite_point(logical_origin)
        {
            return Err(MilStatus::InvalidArgument);
        }
        if basis != NativeSceneBuilder::identity_transform()
            || run.style_simulations().is_some_and(|value| value != 0)
            || run.flags & SIDEWAYS != 0
        {
            return Err(MilStatus::UnsupportedCommand);
        }
        let records = source.records();
        let face = run.font().ok_or(MilStatus::InvalidArgument)?;
        let font = records
            .font_sources
            .get(font_index as usize)
            .ok_or(MilStatus::InvalidArgument)?;
        let start = font.byte_offset as usize;
        let end = start
            .checked_add(font.byte_count as usize)
            .ok_or(MilStatus::InvalidArgument)?;
        if positioned_indices.len() != run.glyph_indices.len()
            || records.positioned_outline_indices.len() != records.positioned_glyphs.len()
            || records.positioned_owners.len() != records.positioned_glyphs.len()
            || font.face_index != face.face_index()
            || records.font_bytes.get(start..end) != Some(face.data())
        {
            return Err(MilStatus::InvalidArgument);
        }
        let [x, y, width, height] = run.bounds;
        let (right, bottom) = (x + width, y + height);
        if !fits_f32(right) || !fits_f32(bottom) {
            return Err(MilStatus::InvalidArgument);
        }
        let mut cursor = 0.0;
        for (index, &selected) in positioned_indices.iter().enumerate() {
            let selected = selected as usize;
            let position = records
                .positioned_glyphs
                .get(selected)
                .ok_or(MilStatus::InvalidArgument)?;
            let owner = records.positioned_owners[selected];
            let original = records
                .runs
                .get(owner.run_index as usize)
                .ok_or(MilStatus::InvalidArgument)?;
            let units_per_em = records
                .font_sources
                .get(original.font_index as usize)
                .ok_or(MilStatus::InvalidArgument)?
                .units_per_em;
            let [dx, dy] = run.offsets.as_ref().map_or([0.0; 2], |v| v[index]);
            let source_x = position.x + logical_origin[0];
            let source_y = position.y + logical_origin[1];
            let next_cursor = cursor + run.advances[index];
            if position.font_index != font_index
                || units_per_em == 0
                || original.source_scale != run.em_size / units_per_em as f32
                || position.glyph_id != u32::from(run.glyph_indices[index])
                || run.origin[0] + cursor + dx != source_x
                || run.origin[1] + dy != source_y
                || !next_cursor.is_finite()
            {
                return Err(MilStatus::InvalidArgument);
            }
            let outline = records.positioned_outline_indices[selected];
            if outline != NATIVE_HINTED_NO_OUTLINE {
                let [min_x, min_y, max_x, max_y] = source
                    .outlines()
                    .get(outline as usize)
                    .ok_or(MilStatus::InvalidArgument)?
                    .bounds;
                let ink = [
                    source_x + min_x / dpi,
                    source_y - max_y / dpi,
                    source_x + max_x / dpi,
                    source_y - min_y / dpi,
                ];
                if !ink.into_iter().all(f32::is_finite)
                    || f64::from(ink[0]) < x
                    || f64::from(ink[2]) > right
                    || f64::from(ink[1]) < y
                    || f64::from(ink[3]) > bottom
                {
                    return Err(MilStatus::InvalidArgument);
                }
            }
            cursor = next_cursor;
        }
        let mut indices = reserved(positioned_indices.len())?;
        indices.extend_from_slice(positioned_indices);
        run.hinted = Some(HintedBinding {
            source,
            positioned_indices: indices.into(),
        });
        self.graph.update(handle, Body::GlyphRun(Arc::new(run)))?;
        self.build_cache = None;
        Ok(())
    }
}

fn half(data: &[u8], at: usize) -> Result<u16> {
    let bytes = data.get(at..at + 2).ok_or(MilStatus::MalformedBatch)?;
    Ok(u16::from_le_bytes([bytes[0], bytes[1]]))
}

fn reserved<T>(count: usize) -> Result<Vec<T>> {
    let mut values = Vec::new();
    values
        .try_reserve_exact(count)
        .map_err(|_| MilStatus::CapacityExceeded)?;
    Ok(values)
}

fn fits_f32(value: f64) -> bool {
    (-f64::from(f32::MAX)..=f64::from(f32::MAX)).contains(&value)
}

fn finite_point(point: [f32; 2]) -> bool {
    point.into_iter().all(f32::is_finite)
}
