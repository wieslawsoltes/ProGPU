//! Owned native flat resource transport. Borrowed pointers/counts become typed
//! slices; fixed record payloads retain their original fields and reserved bytes.
use super::*;
/// One actual selected SFNT face in the packed font source inventory.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphFontSource {
    /// Offset in the complete resource's font bytes.
    pub byte_offset: u32,
    /// Length of the original font container.
    pub byte_count: u32,
    /// Selected zero-based collection face index.
    pub face_index: u32,
    /// Validated source units per em.
    pub units_per_em: u32,
}
/// Frozen original physical capture request for one paragraph style.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphDeviceStyle {
    /// Index into the resource's source font inventory.
    pub font_index: u32,
    /// Original source style scale.
    pub source_scale: f32,
    /// Logical text units represented by one physical pixel.
    pub logical_units_per_physical_pixel: f32,
    /// Requested horizontal pixels per em in 26.6 fixed point.
    pub x_pixels_per_em_26_6: u32,
    /// Requested vertical pixels per em in 26.6 fixed point.
    pub y_pixels_per_em_26_6: u32,
    /// Original numeric native hint interpreter policy.
    pub interpreter: u32,
    /// Original horizontal phase in 26.6 physical units.
    pub x_phase_26_6: u32,
    /// Original vertical phase in 26.6 physical units.
    pub y_phase_26_6: u32,
    /// First source coordinate in the packed user variation inventory.
    pub variation_start: u32,
    /// Number of original user coordinates in the request.
    pub variation_count: u32,
    /// Reserved zero word.
    pub reserved: u32,
}
/// Compact source style interval carried by a paragraph resource.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphStyleRecord {
    /// First scalar slot covered by this style.
    pub scalar_start: u32,
    /// Number of consecutive covered scalars.
    pub scalar_count: u32,
    /// Original selected source font index.
    pub font_index: u32,
    /// Original style scale.
    pub scale: f32,
    /// First feature in the shared resource feature inventory.
    pub feature_start: u32,
    /// Number of original style features.
    pub feature_count: u32,
    /// Original language tag as a native four-byte value.
    pub language: u32,
    /// Original digit substitution scalar and policy bits.
    pub digit_substitution: u32,
    /// Replacement percent scalar, or zero to keep the original.
    pub percent: u32,
    /// Replacement group separator scalar, or zero to keep the original.
    pub group_separator: u32,
    /// Replacement decimal separator scalar, or zero to keep the original.
    pub decimal_separator: u32,
}
/// Original source run with its logical partition and capture dimensions.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphRunRecord {
    /// First source scalar in the resolved run.
    pub scalar_start: u32,
    /// Number of source scalars belonging to the run.
    pub scalar_count: u32,
    /// First occurrence in the resource's logical glyph order.
    pub logical_start: u32,
    /// Number of original logical glyph occurrences.
    pub logical_count: u32,
    /// Actual selected source font index.
    pub font_index: u32,
    /// Actual original style index.
    pub style_index: u32,
    /// Original resolved bidi level.
    pub bidi_level: i32,
    /// Original scale carried by the run's source style.
    pub source_scale: f32,
    /// Logical text units represented by one device pixel.
    pub logical_units_per_physical_pixel: f32,
    /// Total captured source descriptors for this run.
    pub source_descriptor_count: u32,
}
/// Ranges owned by one original run in the flat geometry resource.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphRunSlice {
    /// Offset into the descriptor-to-outline mapping.
    pub source_start: u32,
    /// Number of captured source descriptor slots.
    pub source_count: u32,
    /// Offset into the run-occurrence-to-outline mapping.
    pub run_start: u32,
    /// Number of original run glyph occurrences.
    pub run_count: u32,
    /// First canonical outline owned by this run.
    pub outline_start: u32,
    /// Number of canonical outlines.
    pub outline_count: u32,
    /// First original segment in the combined resource.
    pub segment_start: u32,
    /// Number of segments across this run's outlines.
    pub segment_count: u32,
}
/// Actual run and descriptor associated with a canonical outline.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphOutlineOwner {
    /// Source run index.
    pub run_index: u32,
    /// Owning captured descriptor slot within the run.
    pub descriptor_index: u32,
}
/// Flat original paragraph glyph placement, with its source font slot.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphPositionedRecord {
    /// Occurrence index in the logical glyph inventory.
    pub glyph_index: u32,
    /// Actual glyph identifier from the selected font.
    pub glyph_id: u32,
    /// Source font inventory slot.
    pub font_index: u32,
    /// Original source cluster start in input units.
    pub cluster: i32,
    /// Positioned logical X coordinate.
    pub x: f32,
    /// Positioned logical Y coordinate.
    pub y: f32,
    /// Logical horizontal advance.
    pub advance_x: f32,
    /// Logical vertical advance.
    pub advance_y: f32,
}
impl NativeParagraphPositionedRecord {
    /// Convert the original placement to the layout writer's glyph descriptor.
    pub fn positioned(self) -> NativePositionedTextGlyph {
        NativePositionedTextGlyph {
            glyph_index: self.glyph_index,
            glyph_id: self.glyph_id,
            cluster: self.cluster,
            position: [self.x, self.y],
            advance: [self.advance_x, self.advance_y],
        }
    }
    pub(super) fn from_positioned(g: NativePositionedTextGlyph, font_index: u32) -> Self {
        Self {
            glyph_index: g.glyph_index,
            glyph_id: g.glyph_id,
            font_index,
            cluster: g.cluster,
            x: g.position[0],
            y: g.position[1],
            advance_x: g.advance[0],
            advance_y: g.advance[1],
        }
    }
}
/// Flat original line placement and fit flags.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphLineRecord {
    /// First visual glyph slot in the positioned output.
    pub glyph_start: u32,
    /// Number of glyphs belonging to the positioned line.
    pub glyph_count: u32,
    /// First original input unit in this line's source range.
    pub input_start: i32,
    /// Exclusive end of this line's source range.
    pub input_end: i32,
    /// Original measured line width.
    pub width: f32,
    /// Logical line baseline on Y.
    pub baseline_y: f32,
    /// Original logical line height.
    pub height: f32,
    /// One if the original line was clipped.
    pub clipped: u8,
    /// Original native line flags.
    pub flags: u8,
    /// First reserved zero byte.
    pub reserved0: u8,
    /// Second reserved zero byte.
    pub reserved1: u8,
}
impl NativeParagraphLineRecord {
    /// Convert the flat placement to the original typed line descriptor.
    pub fn positioned(self) -> NativePositionedTextLine {
        NativePositionedTextLine {
            glyph_start: self.glyph_start,
            glyph_count: self.glyph_count,
            input_start: self.input_start,
            input_end: self.input_end,
            width: self.width,
            baseline_y: self.baseline_y,
            height: self.height,
            clipped: self.clipped != 0,
            flags: self.flags,
        }
    }
    pub(super) fn from_positioned(l: NativePositionedTextLine) -> Self {
        Self {
            glyph_start: l.glyph_start,
            glyph_count: l.glyph_count,
            input_start: l.input_start,
            input_end: l.input_end,
            width: l.width,
            baseline_y: l.baseline_y,
            height: l.height,
            clipped: u8::from(l.clipped),
            flags: l.flags,
            reserved0: 0,
            reserved1: 0,
        }
    }
}
/// Original visual cluster bounds and source interval.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphBoxRecord {
    /// Cluster start in original input units.
    pub input_start: i32,
    /// Exclusive cluster end in original input units.
    pub input_end: i32,
    /// Index of the associated positioned line.
    pub line_index: u32,
    /// Original cluster embedding level.
    pub bidi_level: i8,
    /// Reserved zero bytes.
    pub reserved: [u8; 3],
    /// Logical left edge.
    pub x: f32,
    /// Logical top edge.
    pub y: f32,
    /// Logical horizontal extent.
    pub width: f32,
    /// Logical vertical extent.
    pub height: f32,
}
impl From<NativeClusterBox> for NativeParagraphBoxRecord {
    fn from(b: NativeClusterBox) -> Self {
        Self {
            input_start: b.input_start,
            input_end: b.input_end,
            line_index: b.line_index,
            bidi_level: b.bidi_level,
            reserved: [0; 3],
            x: b.bounds.x,
            y: b.bounds.y,
            width: b.bounds.width,
            height: b.bounds.height,
        }
    }
}
/// Original caret position, embedding level, and affinity.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphCaretRecord {
    /// Original input boundary in source units.
    pub input_position: i32,
    /// Index of the associated positioned line.
    pub line_index: u32,
    /// Logical caret X coordinate.
    pub x: f32,
    /// Logical caret Y coordinate.
    pub y: f32,
    /// Logical caret height.
    pub height: f32,
    /// Original caret embedding level.
    pub bidi_level: i8,
    /// One for an original trailing caret.
    pub trailing: u8,
    /// Reserved zero bytes.
    pub reserved: [u8; 2],
}
impl From<NativeCaretStop> for NativeParagraphCaretRecord {
    fn from(c: NativeCaretStop) -> Self {
        Self {
            input_position: c.input_position,
            line_index: c.line_index,
            x: c.position[0],
            y: c.position[1],
            height: c.height,
            bidi_level: c.bidi_level,
            trailing: u8::from(c.trailing),
            reserved: [0; 2],
        }
    }
}
/// Original positioned source occurrence; all indices survive selected views.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeParagraphOccurrence {
    /// Original slot in the complete positioned glyph inventory.
    pub positioned_index: u32,
    /// Source occurrence in the logical glyph inventory.
    pub logical_index: u32,
    /// Original resolved run index.
    pub run_index: u32,
    /// Original occurrence within the run's glyph output.
    pub run_glyph_index: u32,
    /// Actual captured descriptor index within the run.
    pub descriptor_index: u32,
    /// Original source font slot.
    pub font_index: u32,
    /// Original source style slot.
    pub style_index: u32,
    /// Canonical outline slot or the original no-outline sentinel.
    pub outline_index: u32,
    /// Actual glyph identifier from the selected font.
    pub glyph_id: u32,
    /// Original cluster start in input units.
    pub cluster: i32,
    /// Exclusive end of the source cluster.
    pub cluster_end: i32,
    /// Original resolved embedding level.
    pub bidi_level: i8,
    /// Positioned logical X and Y coordinates.
    pub position: [f32; 2],
    /// Original logical X and Y advances.
    pub advance: [f32; 2],
}
/// Optional original C++ producer counters, retained verbatim when supplied by
/// that producer. The Rust owner does not fabricate a C++ context/plan cache.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeParagraphProducerDiagnostics {
    /// Original number of shaping runs.
    pub shaping_run_count: u32,
    /// Original producer's retained shaping plan count.
    pub cached_plan_count: u32,
    /// Original count of shaping-plan builds.
    pub plan_build_count: u32,
    /// Original producer's reported scratch bytes.
    pub scratch_bytes_used: u64,
}
/// Pointer-free original raw resource metadata. Slice lengths replace readable
/// C pointer counts and typed enums replace invalid numeric discriminator values.
/// This is an owned transport, never proof of an actual hinted producer.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeParagraphResourceMetadata {
    /// Diagnostics supplied by an original native producer when available.
    pub native_diagnostics: Option<NativeParagraphProducerDiagnostics>,
    /// Exact captured physical pixels per logical unit.
    pub dpi_scale: f32,
    /// Original fixed-point projection policy.
    pub projection: NativeHintedProjection,
    /// Original physical outline coverage policy.
    pub coverage: NativeHintedCoverage,
    /// Whether original digit classes were retained through bidi resolution.
    pub source_digit_bidi: bool,
    /// Resolved base embedding level of the paragraph.
    pub paragraph_level: i8,
    /// Base direction supplied to the shaping producer.
    pub shaping_direction: GposDirection,
    /// Whether the original request zeroed mark advances.
    pub zero_mark_advances: bool,
    /// Original layout constraints and fitting options.
    pub layout: NativeTextLayoutOptions,
    /// Exact metrics produced for the retained positioned result.
    pub metrics: NativeTextLayoutMetrics,
}
/// Complete independent flat resource. Imports validate every inventory before
/// copying; no native paragraph, driver batch or provider identity is fabricated.
#[derive(Debug)]
pub struct NativeParagraphResource {
    /// Common captured frame, shaping policy, and layout metadata.
    pub metadata: NativeParagraphResourceMetadata,
    /// Selected font records indexing the packed container bytes.
    pub font_sources: Vec<NativeParagraphFontSource>,
    /// Complete original font containers, packed in source inventory order.
    pub font_bytes: Vec<u8>,
    /// Actual physical capture parameters for each source style.
    pub device_styles: Vec<NativeParagraphDeviceStyle>,
    /// Packed source variation requests in signed 16.16 units.
    pub variation_coordinates_16_16: Vec<i32>,
    /// Frozen paragraph normalization coordinates in signed 2.14 units.
    pub normalized_coordinates: Vec<i16>,
    /// Original decoded scalars and source spans.
    pub source_scalars: Vec<UnicodeScalar>,
    /// Scalars passed to shaping after source substitution.
    pub admitted_scalars: Vec<UnicodeScalar>,
    /// Original context immediately before the shaping range.
    pub pre_context: Vec<UnicodeScalar>,
    /// Original context immediately after the shaping range.
    pub post_context: Vec<UnicodeScalar>,
    /// Resolved bidi levels for the source scalars.
    pub scalar_levels: Vec<BidiLevel>,
    /// Ordered source style intervals and feature ranges.
    pub styles: Vec<NativeParagraphStyleRecord>,
    /// Original line metrics for the retained source styles.
    pub source_metrics: Vec<NativeTextItemMetrics>,
    /// Complete original resolved runs, including those omitted by fitting.
    pub runs: Vec<NativeParagraphRunRecord>,
    /// Actual shaped glyphs in logical order.
    pub logical_glyphs: Vec<ShapingGlyph>,
    /// Exact run and captured descriptor for each logical glyph.
    pub logical_owners: Vec<NativeParagraphGlyphOwner>,
    /// Exclusive input cluster endpoints in logical glyph order.
    pub logical_cluster_ends: Vec<i32>,
    /// Original resolved levels in logical glyph order.
    pub logical_bidi_levels: Vec<i8>,
    /// Advance conversion factors in logical glyph order.
    pub glyph_scales: Vec<f32>,
    /// Placed glyph occurrences in visual line order.
    pub positioned_glyphs: Vec<NativeParagraphPositionedRecord>,
    /// Exact run and captured descriptor for each positioned glyph.
    pub positioned_owners: Vec<NativeParagraphGlyphOwner>,
    /// Exclusive input cluster endpoints in positioned order.
    pub positioned_cluster_ends: Vec<i32>,
    /// Original resolved levels in positioned order.
    pub positioned_bidi_levels: Vec<i8>,
    /// Original measured and positioned line records.
    pub lines: Vec<NativeParagraphLineRecord>,
    /// Original horizontal line placement offsets.
    pub line_origins: Vec<f32>,
    /// Original layout cluster boxes for interaction.
    pub boxes: Vec<NativeParagraphBoxRecord>,
    /// Original logical caret positions and affinity.
    pub carets: Vec<NativeParagraphCaretRecord>,
    /// Packed original OpenType feature requests.
    pub features: Vec<NativeFeature>,
    /// Canonical captured outline descriptors.
    pub outlines: Vec<NativeHintedOutline>,
    /// Complete segment stream referenced by the outlines.
    pub segments: Vec<Segment>,
    /// Run ranges in the flat outline and mapping inventories.
    pub run_slices: Vec<NativeParagraphRunSlice>,
    /// Mapping from captured descriptor slots to canonical outlines.
    pub source_outline_indices: Vec<u32>,
    /// Mapping from original run occurrences to canonical outlines.
    pub run_outline_indices: Vec<u32>,
    /// Actual captured source descriptor for each canonical outline.
    pub outline_owners: Vec<NativeParagraphOutlineOwner>,
    /// Mapping from positioned glyph occurrences to canonical outlines.
    pub positioned_outline_indices: Vec<u32>,
}
/// Complete independently writable capacity inventory; safe borrows exclude all
/// source/output and output/output aliases, including unused tails.
pub struct NativeParagraphResourceBuffers<'a> {
    /// Destination for selected font records indexing the packed container bytes.
    pub font_sources: &'a mut [NativeParagraphFontSource],
    /// Destination for complete original font containers, packed in source inventory order.
    pub font_bytes: &'a mut [u8],
    /// Destination for actual physical capture parameters for each source style.
    pub device_styles: &'a mut [NativeParagraphDeviceStyle],
    /// Destination for packed source variation requests in signed 16.16 units.
    pub variation_coordinates_16_16: &'a mut [i32],
    /// Destination for frozen paragraph normalization coordinates in signed 2.14 units.
    pub normalized_coordinates: &'a mut [i16],
    /// Destination for original decoded scalars and source spans.
    pub source_scalars: &'a mut [UnicodeScalar],
    /// Destination for scalars passed to shaping after source substitution.
    pub admitted_scalars: &'a mut [UnicodeScalar],
    /// Destination for original context immediately before the shaping range.
    pub pre_context: &'a mut [UnicodeScalar],
    /// Destination for original context immediately after the shaping range.
    pub post_context: &'a mut [UnicodeScalar],
    /// Destination for resolved bidi levels for the source scalars.
    pub scalar_levels: &'a mut [BidiLevel],
    /// Destination for ordered source style intervals and feature ranges.
    pub styles: &'a mut [NativeParagraphStyleRecord],
    /// Destination for original line metrics for the retained source styles.
    pub source_metrics: &'a mut [NativeTextItemMetrics],
    /// Destination for complete original resolved runs, including those omitted by fitting.
    pub runs: &'a mut [NativeParagraphRunRecord],
    /// Destination for actual shaped glyphs in logical order.
    pub logical_glyphs: &'a mut [ShapingGlyph],
    /// Destination for exact run and captured descriptor for each logical glyph.
    pub logical_owners: &'a mut [NativeParagraphGlyphOwner],
    /// Destination for exclusive input cluster endpoints in logical glyph order.
    pub logical_cluster_ends: &'a mut [i32],
    /// Destination for original resolved levels in logical glyph order.
    pub logical_bidi_levels: &'a mut [i8],
    /// Destination for advance conversion factors in logical glyph order.
    pub glyph_scales: &'a mut [f32],
    /// Destination for placed glyph occurrences in visual line order.
    pub positioned_glyphs: &'a mut [NativeParagraphPositionedRecord],
    /// Destination for exact run and captured descriptor for each positioned glyph.
    pub positioned_owners: &'a mut [NativeParagraphGlyphOwner],
    /// Destination for exclusive input cluster endpoints in positioned order.
    pub positioned_cluster_ends: &'a mut [i32],
    /// Destination for original resolved levels in positioned order.
    pub positioned_bidi_levels: &'a mut [i8],
    /// Destination for original measured and positioned line records.
    pub lines: &'a mut [NativeParagraphLineRecord],
    /// Destination for original horizontal line placement offsets.
    pub line_origins: &'a mut [f32],
    /// Destination for original layout cluster boxes for interaction.
    pub boxes: &'a mut [NativeParagraphBoxRecord],
    /// Destination for original logical caret positions and affinity.
    pub carets: &'a mut [NativeParagraphCaretRecord],
    /// Destination for packed original OpenType feature requests.
    pub features: &'a mut [NativeFeature],
    /// Destination for canonical captured outline descriptors.
    pub outlines: &'a mut [NativeHintedOutline],
    /// Destination for complete segment stream referenced by the outlines.
    pub segments: &'a mut [Segment],
    /// Destination for run ranges in the flat outline and mapping inventories.
    pub run_slices: &'a mut [NativeParagraphRunSlice],
    /// Destination for mapping from captured descriptor slots to canonical outlines.
    pub source_outline_indices: &'a mut [u32],
    /// Destination for mapping from original run occurrences to canonical outlines.
    pub run_outline_indices: &'a mut [u32],
    /// Destination for actual captured source descriptor for each canonical outline.
    pub outline_owners: &'a mut [NativeParagraphOutlineOwner],
    /// Destination for mapping from positioned glyph occurrences to canonical outlines.
    pub positioned_outline_indices: &'a mut [u32],
}
impl NativeParagraphResource {
    pub(super) fn empty(metadata: NativeParagraphResourceMetadata) -> Self {
        Self {
            metadata,
            font_sources: Vec::new(),
            font_bytes: Vec::new(),
            device_styles: Vec::new(),
            variation_coordinates_16_16: Vec::new(),
            normalized_coordinates: Vec::new(),
            source_scalars: Vec::new(),
            admitted_scalars: Vec::new(),
            pre_context: Vec::new(),
            post_context: Vec::new(),
            scalar_levels: Vec::new(),
            styles: Vec::new(),
            source_metrics: Vec::new(),
            runs: Vec::new(),
            logical_glyphs: Vec::new(),
            logical_owners: Vec::new(),
            logical_cluster_ends: Vec::new(),
            logical_bidi_levels: Vec::new(),
            glyph_scales: Vec::new(),
            positioned_glyphs: Vec::new(),
            positioned_owners: Vec::new(),
            positioned_cluster_ends: Vec::new(),
            positioned_bidi_levels: Vec::new(),
            lines: Vec::new(),
            line_origins: Vec::new(),
            boxes: Vec::new(),
            carets: Vec::new(),
            features: Vec::new(),
            outlines: Vec::new(),
            segments: Vec::new(),
            run_slices: Vec::new(),
            source_outline_indices: Vec::new(),
            run_outline_indices: Vec::new(),
            outline_owners: Vec::new(),
            positioned_outline_indices: Vec::new(),
        }
    }
    /// Copy every complete original inventory and preserve all unused output tails.
    pub fn copy_into(
        &self,
        out: NativeParagraphResourceBuffers<'_>,
    ) -> Result<NativeParagraphResourceMetadata, NativeParagraphGeometryError> {
        self.preflight_copy(&out)?;
        out.font_sources[..self.font_sources.len()].copy_from_slice(&self.font_sources);
        out.font_bytes[..self.font_bytes.len()].copy_from_slice(&self.font_bytes);
        out.device_styles[..self.device_styles.len()].copy_from_slice(&self.device_styles);
        out.variation_coordinates_16_16[..self.variation_coordinates_16_16.len()]
            .copy_from_slice(&self.variation_coordinates_16_16);
        out.normalized_coordinates[..self.normalized_coordinates.len()]
            .copy_from_slice(&self.normalized_coordinates);
        out.source_scalars[..self.source_scalars.len()].copy_from_slice(&self.source_scalars);
        out.admitted_scalars[..self.admitted_scalars.len()].copy_from_slice(&self.admitted_scalars);
        out.pre_context[..self.pre_context.len()].copy_from_slice(&self.pre_context);
        out.post_context[..self.post_context.len()].copy_from_slice(&self.post_context);
        out.scalar_levels[..self.scalar_levels.len()].copy_from_slice(&self.scalar_levels);
        out.styles[..self.styles.len()].copy_from_slice(&self.styles);
        out.source_metrics[..self.source_metrics.len()].copy_from_slice(&self.source_metrics);
        out.runs[..self.runs.len()].copy_from_slice(&self.runs);
        out.logical_glyphs[..self.logical_glyphs.len()].copy_from_slice(&self.logical_glyphs);
        out.logical_owners[..self.logical_owners.len()].copy_from_slice(&self.logical_owners);
        out.logical_cluster_ends[..self.logical_cluster_ends.len()]
            .copy_from_slice(&self.logical_cluster_ends);
        out.logical_bidi_levels[..self.logical_bidi_levels.len()]
            .copy_from_slice(&self.logical_bidi_levels);
        out.glyph_scales[..self.glyph_scales.len()].copy_from_slice(&self.glyph_scales);
        out.positioned_glyphs[..self.positioned_glyphs.len()]
            .copy_from_slice(&self.positioned_glyphs);
        out.positioned_owners[..self.positioned_owners.len()]
            .copy_from_slice(&self.positioned_owners);
        out.positioned_cluster_ends[..self.positioned_cluster_ends.len()]
            .copy_from_slice(&self.positioned_cluster_ends);
        out.positioned_bidi_levels[..self.positioned_bidi_levels.len()]
            .copy_from_slice(&self.positioned_bidi_levels);
        out.lines[..self.lines.len()].copy_from_slice(&self.lines);
        out.line_origins[..self.line_origins.len()].copy_from_slice(&self.line_origins);
        out.boxes[..self.boxes.len()].copy_from_slice(&self.boxes);
        out.carets[..self.carets.len()].copy_from_slice(&self.carets);
        out.features[..self.features.len()].copy_from_slice(&self.features);
        out.outlines[..self.outlines.len()].copy_from_slice(&self.outlines);
        out.segments[..self.segments.len()].copy_from_slice(&self.segments);
        out.run_slices[..self.run_slices.len()].copy_from_slice(&self.run_slices);
        out.source_outline_indices[..self.source_outline_indices.len()]
            .copy_from_slice(&self.source_outline_indices);
        out.run_outline_indices[..self.run_outline_indices.len()]
            .copy_from_slice(&self.run_outline_indices);
        out.outline_owners[..self.outline_owners.len()].copy_from_slice(&self.outline_owners);
        out.positioned_outline_indices[..self.positioned_outline_indices.len()]
            .copy_from_slice(&self.positioned_outline_indices);
        Ok(self.metadata)
    }
    pub(crate) fn preflight_copy(
        &self,
        out: &NativeParagraphResourceBuffers<'_>,
    ) -> Result<(), NativeParagraphGeometryError> {
        if out.font_sources.len() < self.font_sources.len()
            || out.font_bytes.len() < self.font_bytes.len()
            || out.device_styles.len() < self.device_styles.len()
            || out.variation_coordinates_16_16.len() < self.variation_coordinates_16_16.len()
            || out.normalized_coordinates.len() < self.normalized_coordinates.len()
            || out.source_scalars.len() < self.source_scalars.len()
            || out.admitted_scalars.len() < self.admitted_scalars.len()
            || out.pre_context.len() < self.pre_context.len()
            || out.post_context.len() < self.post_context.len()
            || out.scalar_levels.len() < self.scalar_levels.len()
            || out.styles.len() < self.styles.len()
            || out.source_metrics.len() < self.source_metrics.len()
            || out.runs.len() < self.runs.len()
            || out.logical_glyphs.len() < self.logical_glyphs.len()
            || out.logical_owners.len() < self.logical_owners.len()
            || out.logical_cluster_ends.len() < self.logical_cluster_ends.len()
            || out.logical_bidi_levels.len() < self.logical_bidi_levels.len()
            || out.glyph_scales.len() < self.glyph_scales.len()
            || out.positioned_glyphs.len() < self.positioned_glyphs.len()
            || out.positioned_owners.len() < self.positioned_owners.len()
            || out.positioned_cluster_ends.len() < self.positioned_cluster_ends.len()
            || out.positioned_bidi_levels.len() < self.positioned_bidi_levels.len()
            || out.lines.len() < self.lines.len()
            || out.line_origins.len() < self.line_origins.len()
            || out.boxes.len() < self.boxes.len()
            || out.carets.len() < self.carets.len()
            || out.features.len() < self.features.len()
            || out.outlines.len() < self.outlines.len()
            || out.segments.len() < self.segments.len()
            || out.run_slices.len() < self.run_slices.len()
            || out.source_outline_indices.len() < self.source_outline_indices.len()
            || out.run_outline_indices.len() < self.run_outline_indices.len()
            || out.outline_owners.len() < self.outline_owners.len()
            || out.positioned_outline_indices.len() < self.positioned_outline_indices.len()
        {
            return Err(NativeParagraphGeometryError::InsufficientCapacity);
        }
        Ok(())
    }
    /// Retain independent copies, including exact original font bytes and no-ink slots.
    pub fn try_copy(&self) -> Result<Self, NativeParagraphGeometryError> {
        Ok(Self {
            metadata: self.metadata,
            font_sources: copy(&self.font_sources)?,
            font_bytes: copy(&self.font_bytes)?,
            device_styles: copy(&self.device_styles)?,
            variation_coordinates_16_16: copy(&self.variation_coordinates_16_16)?,
            normalized_coordinates: copy(&self.normalized_coordinates)?,
            source_scalars: copy(&self.source_scalars)?,
            admitted_scalars: copy(&self.admitted_scalars)?,
            pre_context: copy(&self.pre_context)?,
            post_context: copy(&self.post_context)?,
            scalar_levels: copy(&self.scalar_levels)?,
            styles: copy(&self.styles)?,
            source_metrics: copy(&self.source_metrics)?,
            runs: copy(&self.runs)?,
            logical_glyphs: copy(&self.logical_glyphs)?,
            logical_owners: copy(&self.logical_owners)?,
            logical_cluster_ends: copy(&self.logical_cluster_ends)?,
            logical_bidi_levels: copy(&self.logical_bidi_levels)?,
            glyph_scales: copy(&self.glyph_scales)?,
            positioned_glyphs: copy(&self.positioned_glyphs)?,
            positioned_owners: copy(&self.positioned_owners)?,
            positioned_cluster_ends: copy(&self.positioned_cluster_ends)?,
            positioned_bidi_levels: copy(&self.positioned_bidi_levels)?,
            lines: copy(&self.lines)?,
            line_origins: copy(&self.line_origins)?,
            boxes: copy(&self.boxes)?,
            carets: copy(&self.carets)?,
            features: copy(&self.features)?,
            outlines: copy(&self.outlines)?,
            segments: copy(&self.segments)?,
            run_slices: copy(&self.run_slices)?,
            source_outline_indices: copy(&self.source_outline_indices)?,
            run_outline_indices: copy(&self.run_outline_indices)?,
            outline_owners: copy(&self.outline_owners)?,
            positioned_outline_indices: copy(&self.positioned_outline_indices)?,
        })
    }
}
