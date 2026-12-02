//! Original native retained horizontal hinted paragraphs. Explicit style fonts,
//! grapheme fallback selection and source number substitution retain independent
//! policies; every run is executed by the native device shaper and actual provider.
//! This is the raw float measured route. Source-double/ideal-unit fitting is a
//! separate producer contract and is never silently narrowed into this API.
use super::{
    ShapingGlyph,
    native_layout::*,
    native_pipeline::*,
    unicode::{
        self, ScriptRun, UnicodeError, UnicodeScalar,
        bidi::{BidiLevel, BidiWorkspace},
        grapheme::{GraphemeCluster, GraphemePolicy},
        line_break::{LineBreakClass, LineBreakKind, LineBreakPolicy},
    },
};
use crate::font::{FontError, SfntFace, Tag, layout::GposDirection};
use std::{ops::Range, sync::Arc};
mod design;
pub use design::*;
mod fallback;
mod fragment_interaction;
pub use fragment_interaction::*;
mod geometry;
mod source;
pub use source::*;
mod interaction;
pub use geometry::*;
mod prepare;
pub use fallback::{NativeFallbackCandidate, NativeFallbackRun, native_itemize_font_fallback};
pub use interaction::{
    NativeCaretStop, NativeClusterBox, NativeParagraphInteraction, NativeTextHit,
    NativeTextRectangle,
};

/// Original stage attached to a failed private paragraph candidate.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeParagraphStage {
    /// Styled-run shaping or actual device capture failed.
    Shaping,
    /// Paragraph or run-level bidirectional resolution failed.
    Bidi,
    /// Source line-break classification or fitting input failed.
    LineBreak,
    /// Logical glyphs could not be associated with complete source clusters.
    ClusterMap,
    /// Positioned lines or their metrics could not be produced.
    Layout,
    /// Retained selection, caret, or line interaction failed.
    Interaction,
}
/// Exact underlying native font, Unicode or actual-provider error.
#[derive(Debug, thiserror::Error)]
pub enum NativeParagraphCause {
    /// Native font or shaping error.
    #[error(transparent)]
    Font(#[from] FontError),
    /// Source Unicode segmentation or bidi error.
    #[error(transparent)]
    Unicode(#[from] UnicodeError),
    /// Failure reported by the selected hinted-device route.
    #[error(transparent)]
    Device(#[from] NativeDeviceError),
}
/// Failure does not publish a paragraph or replace an earlier retained view.
#[derive(Debug, thiserror::Error)]
#[error("native paragraph {stage:?}: {cause}")]
pub struct NativeParagraphError {
    /// Stage that rejected the unpublished candidate.
    pub stage: NativeParagraphStage,
    /// Actual failure reported by that stage.
    pub cause: NativeParagraphCause,
}
fn error(
    stage: NativeParagraphStage,
    cause: impl Into<NativeParagraphCause>,
) -> NativeParagraphError {
    NativeParagraphError {
        stage,
        cause: cause.into(),
    }
}
fn invalid(stage: NativeParagraphStage) -> NativeParagraphError {
    error(stage, FontError::InvalidArgument)
}
fn reserved<T>(n: usize) -> Result<Vec<T>, FontError> {
    let mut v = Vec::new();
    v.try_reserve_exact(n).map_err(|_| FontError::Capacity)?;
    Ok(v)
}
fn filled<T: Clone>(n: usize, value: T) -> Result<Vec<T>, FontError> {
    let mut v = reserved(n)?;
    v.resize(n, value);
    Ok(v)
}
fn copied<T: Clone>(v: &[T]) -> Result<Vec<T>, FontError> {
    let mut o = reserved(v.len())?;
    o.extend_from_slice(v);
    Ok(o)
}

/// Exact original number-symbol policy bits, independent of glyph/font metrics.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeNumberSubstitution {
    /// Low 21 bits identify the zero scalar; bit31 contextual, bit30 source bidi.
    pub digits: u32,
    /// Zero leaves the corresponding original ASCII symbol unchanged.
    pub percent: u32,
    /// Replacement scalar for the source grouping separator, or zero.
    pub group_separator: u32,
    /// Replacement scalar for the source decimal separator, or zero.
    pub decimal_separator: u32,
}
/// One complete native style, covering an exact contiguous scalar range.
#[derive(Clone, Debug)]
pub struct NativeParagraphStyle {
    /// First source scalar covered by this style.
    pub scalar_start: u32,
    /// Number of consecutive source scalars covered.
    pub scalar_count: u32,
    /// Index in the retained immutable font inventory; no per-glyph OS discovery.
    pub font_index: u32,
    /// Original style identity. Device advances use units_per_pixel / 64 instead.
    pub source_scale: f32,
    /// Original style-specific OpenType feature overrides.
    pub features: Vec<NativeFeature>,
    /// Style language tag used for shaping.
    pub language: Tag,
    /// Original number-symbol settings for this scalar interval.
    pub number_substitution: NativeNumberSubstitution,
    /// Actual frozen requested size, interpreter, phase and user coordinates.
    pub hinting: NativeHintedRequest,
    /// Actual logical scale of one captured physical pixel.
    pub logical_units_per_physical_pixel: f32,
    /// Original caller-resolved horizontal source line metrics.
    pub metrics: NativeTextItemMetrics,
}
/// Exact source run occurrence ownership, including repeated/no-ink descriptors.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeParagraphGlyphOwner {
    /// Index of the retained source run.
    pub run_index: u32,
    /// Occurrence index within that run's original glyph output.
    pub run_glyph_index: u32,
    /// Actual captured descriptor index, including repeated or empty outlines.
    pub descriptor_index: u32,
}
/// Native run partition and its complete actual captured generation.
#[derive(Debug)]
pub struct NativeParagraphRun {
    /// Immutable actual device generation for this run.
    pub generation: Arc<NativeDeviceRun>,
    /// Range of original scalar slots consumed by the run.
    pub scalar_range: Range<u32>,
    /// Range in the retained logical glyph order.
    pub logical_range: Range<u32>,
    /// Index of the run's source font.
    pub font_index: u32,
    /// Index of the run's original style interval.
    pub style_index: u32,
    /// Resolved source level retained before visual permutation.
    pub bidi_level: i8,
    /// Original scale carried by the selected style.
    pub source_scale: f32,
    /// Actual logical scale of one device pixel.
    pub logical_units_per_physical_pixel: f32,
}
/// Frozen shaping settings. Reflow shares this exact source, never a new request.
#[derive(Clone, Debug)]
pub struct NativeParagraphShaping {
    /// Original Unicode script request.
    pub unicode_script: Tag,
    /// Original OpenType language request.
    pub language: Tag,
    /// Base shaping direction.
    pub direction: GposDirection,
    /// Ordered paragraph-level OpenType feature requests.
    pub features: Vec<NativeFeature>,
    /// Selected normalized font coordinates in native signed 2.14 units.
    pub normalized_coordinates: Vec<i16>,
    /// Original alternate substitution selector.
    pub alternate_value: u32,
    /// Whether the original request zeroes mark advances.
    pub zero_mark_advances: bool,
    /// Original miss-glyph fallback bounds policy.
    pub fallback_bounds: NativeFallbackBounds,
    /// Clustering level selected for the native buffer.
    pub cluster_level: NativeClusterLevel,
    /// Original native shaping buffer flags.
    pub flags: NativeBufferFlags,
    /// Original normalization plan when supplied by the shaping request.
    pub normalization: Option<unicode::normalization::NormalizationPlan>,
    /// Frozen scalar context before the paragraph.
    pub pre_context: Vec<UnicodeScalar>,
    /// Frozen scalar context after the paragraph.
    pub post_context: Vec<UnicodeScalar>,
}
impl NativeParagraphShaping {
    fn capture(r: NativeShapeRequest<'_>) -> Result<Self, FontError> {
        Ok(Self {
            unicode_script: r.unicode_script,
            language: r.language,
            direction: r.direction,
            features: copied(r.features)?,
            normalized_coordinates: copied(r.normalized_coordinates)?,
            alternate_value: r.alternate_value,
            zero_mark_advances: r.zero_mark_advances,
            fallback_bounds: r.fallback_bounds,
            cluster_level: r.cluster_level,
            flags: r.flags,
            normalization: r.normalization.cloned(),
            pre_context: copied(r.pre_context)?,
            post_context: copied(r.post_context)?,
        })
    }
    fn request(&self) -> NativeShapeRequest<'_> {
        NativeShapeRequest {
            unicode_script: self.unicode_script,
            language: self.language,
            direction: self.direction,
            features: &self.features,
            normalized_coordinates: &self.normalized_coordinates,
            alternate_value: self.alternate_value,
            zero_mark_advances: self.zero_mark_advances,
            fallback_bounds: self.fallback_bounds,
            cluster_level: self.cluster_level,
            flags: self.flags,
            normalization: self.normalization.as_ref(),
            pre_context: &self.pre_context,
            post_context: &self.post_context,
        }
    }
}
/// Full source generation shared by every retained suffix. All arrays are private
/// and immutable after successful publication; accessors borrow exact records.
#[derive(Debug)]
pub struct NativeParagraphSource {
    source_policies: Option<Vec<NativeSourcePolicy>>,
    source: Vec<UnicodeScalar>,
    input: Vec<UnicodeScalar>,
    fonts: Vec<SfntFace>,
    styles: Vec<NativeParagraphStyle>,
    shaping: NativeParagraphShaping,
    paragraph_level: i8,
    source_digit_bidi: bool,
    scalar_levels: Vec<BidiLevel>,
    scripts: Vec<ScriptRun>,
    graphemes: Vec<GraphemeCluster>,
    fallback: Vec<NativeFallbackRun>,
    line_classes: Vec<LineBreakClass>,
    scalar_breaks: Vec<LineBreakKind>,
    runs: Vec<NativeParagraphRun>,
    logical: Vec<ShapingGlyph>,
    levels: Vec<i8>,
    font_indices: Vec<u32>,
    source_scales: Vec<f32>,
    scales: Vec<f32>,
    owners: Vec<NativeParagraphGlyphOwner>,
    breaks: Vec<LineBreakKind>,
    metrics: Vec<NativeTextItemMetrics>,
    ends: Vec<i32>,
    justification: Vec<NativeTextJustification>,
}
impl NativeParagraphSource {
    /// Borrow the explicit source policies when this is a source-specific generation.
    pub fn source_policies(&self) -> Option<&[NativeSourcePolicy]> {
        self.source_policies.as_deref()
    }
    /// Borrow original decoded scalars and their exact source spans.
    pub fn source(&self) -> &[UnicodeScalar] {
        &self.source
    }
    /// Borrow the effective scalar array after source number substitution.
    pub fn shaping_input(&self) -> &[UnicodeScalar] {
        &self.input
    }
    /// Borrow the complete immutable font inventory.
    pub fn fonts(&self) -> &[SfntFace] {
        &self.fonts
    }
    /// Borrow the original ordered scalar style intervals.
    pub fn styles(&self) -> &[NativeParagraphStyle] {
        &self.styles
    }
    /// Borrow frozen shaping settings shared by reflowed layouts.
    pub fn shaping(&self) -> &NativeParagraphShaping {
        &self.shaping
    }
    /// Base embedding level of the resolved paragraph.
    pub fn paragraph_level(&self) -> i8 {
        self.paragraph_level
    }
    /// Whether original digit classes were used during bidi resolution.
    pub fn preserves_source_digit_bidi(&self) -> bool {
        self.source_digit_bidi
    }
    /// Bidi levels in source scalar order.
    pub fn scalar_levels(&self) -> &[BidiLevel] {
        &self.scalar_levels
    }
    /// Borrow the original resolved script partition.
    pub fn script_runs(&self) -> &[ScriptRun] {
        &self.scripts
    }
    /// Borrow the complete source grapheme inventory.
    pub fn graphemes(&self) -> &[GraphemeCluster] {
        &self.graphemes
    }
    /// Borrow source runs with their selected font fallback slots.
    pub fn fallback_runs(&self) -> &[NativeFallbackRun] {
        &self.fallback
    }
    /// Line-break classes in source scalar order.
    pub fn line_break_classes(&self) -> &[LineBreakClass] {
        &self.line_classes
    }
    /// Resolved break opportunities in source scalar order.
    pub fn scalar_breaks(&self) -> &[LineBreakKind] {
        &self.scalar_breaks
    }
    /// Borrow actual captured runs, including those omitted by fitting.
    pub fn runs(&self) -> &[NativeParagraphRun] {
        &self.runs
    }
    /// Borrow shaped glyph occurrences before line-level visual permutation.
    pub fn logical_glyphs(&self) -> &[ShapingGlyph] {
        &self.logical
    }
    /// Original embedding levels in logical glyph order.
    pub fn logical_bidi_levels(&self) -> &[i8] {
        &self.levels
    }
    /// Font inventory slots in logical glyph order.
    pub fn logical_font_indices(&self) -> &[u32] {
        &self.font_indices
    }
    /// Original style scales in logical glyph order.
    pub fn logical_source_scales(&self) -> &[f32] {
        &self.source_scales
    }
    /// Device advance conversion factors in logical glyph order.
    pub fn glyph_scales(&self) -> &[f32] {
        &self.scales
    }
    /// Exact captured descriptor owners in logical glyph order.
    pub fn logical_owners(&self) -> &[NativeParagraphGlyphOwner] {
        &self.owners
    }
    /// Break opportunities after logical glyph slots.
    pub fn breaks_after(&self) -> &[LineBreakKind] {
        &self.breaks
    }
    /// Preserved original line metrics in logical glyph order.
    pub fn item_metrics(&self) -> &[NativeTextItemMetrics] {
        &self.metrics
    }
    /// Exclusive source cluster endpoints in logical glyph order.
    pub fn logical_cluster_ends(&self) -> &[i32] {
        &self.ends
    }
    /// Justification classifications in logical glyph order.
    pub fn justification_classes(&self) -> &[NativeTextJustification] {
        &self.justification
    }
}
/// Immutable positioned paragraph. A suffix shares the entire original source
/// and actual runs, including source occurrences omitted by maximum-lines fitting.
#[derive(Debug)]
pub struct NativeHintedParagraph {
    source: Arc<NativeParagraphSource>,
    options: NativeTextLayoutOptions,
    logical_start: usize,
    glyphs: Vec<NativePositionedTextGlyph>,
    lines: Vec<NativePositionedTextLine>,
    owners: Vec<NativeParagraphGlyphOwner>,
    levels: Vec<i8>,
    ends: Vec<i32>,
    origins: Vec<f32>,
    frames: Vec<NativeTextLineFrame>,
    metrics: NativeTextLayoutMetrics,
}
impl NativeHintedParagraph {
    /// Shape, capture, reorder and measure a complete styled native paragraph.
    /// All policy/source admission precedes actual font callbacks. The actual
    /// provider remains mandatory; failures retire the unpublished candidate.
    pub fn shape(
        fonts: &[SfntFace],
        input: &[UnicodeScalar],
        styles: &[NativeParagraphStyle],
        shaping: NativeShapeRequest<'_>,
        options: NativeTextLayoutOptions,
        projection: NativeHintedProjection,
        provider: &mut dyn NativeHintedProvider,
    ) -> Result<Arc<Self>, NativeParagraphError> {
        prepare::validate(fonts, input, styles, shaping, options)?;
        let source = prepare::build(fonts, input, styles, shaping, options, projection, provider)?;
        Self::place(Arc::new(source), 0, options)
    }
    fn place(
        source: Arc<NativeParagraphSource>,
        start: usize,
        mut options: NativeTextLayoutOptions,
    ) -> Result<Arc<Self>, NativeParagraphError> {
        let stage = NativeParagraphStage::Layout;
        options.direction = if source.paragraph_level == 0 {
            GposDirection::LeftToRight
        } else {
            GposDirection::RightToLeft
        };
        let logical = &source.logical[start..];
        let required = native_layout_requirements(
            logical,
            &source.breaks[start..],
            &source.scales[start..],
            options,
            NativeTextTabs::default(),
        )
        .map_err(|e| error(stage, e))?;
        let mut glyphs = filled(
            required.glyph_capacity,
            NativePositionedTextGlyph::default(),
        )
        .map_err(|e| error(stage, e))?;
        let mut lines = filled(required.line_capacity, NativePositionedTextLine::default())
            .map_err(|e| error(stage, e))?;
        let mut levels = filled(required.glyph_capacity, 0i8).map_err(|e| error(stage, e))?;
        let mut origins = filled(required.line_capacity, 0f32).map_err(|e| error(stage, e))?;
        let mut frames = filled(required.line_capacity, NativeTextLineFrame::default())
            .map_err(|e| error(stage, e))?;
        let mut groups = filled(logical.len(), NativeVisualClusterGroup::default())
            .map_err(|e| error(stage, e))?;
        let mut indices = filled(logical.len(), 0u32).map_err(|e| error(stage, e))?;
        let [ng, nl] = native_layout_measured_into(
            NativeMeasuredInput {
                glyphs: logical,
                breaks: &source.breaks[start..],
                levels: &source.levels[start..],
                scales: &source.scales[start..],
                paragraph_level: source.paragraph_level,
                options,
                tabs: NativeTextTabs::default(),
                justification: if source.justification.is_empty() {
                    &[]
                } else {
                    &source.justification[start..]
                },
                item_metrics: &source.metrics[start..],
                continues: false,
            },
            NativeLayoutScratch {
                visual_groups: &mut groups,
                visual_indices: &mut indices,
                tab_advances: &mut [],
            },
            NativeMeasuredOutput {
                glyphs: &mut glyphs,
                lines: &mut lines,
                retained: Some(NativeLayoutRetained {
                    bidi_levels: &mut levels,
                    line_origins: &mut origins,
                    line_frames: &mut frames,
                }),
            },
        )
        .map_err(|e| error(stage, e))?;
        glyphs.truncate(ng);
        levels.truncate(ng);
        lines.truncate(nl);
        origins.truncate(nl);
        frames.truncate(nl);
        let mut owners = reserved(ng).map_err(|e| error(stage, e))?;
        let mut ends = reserved(ng).map_err(|e| error(stage, e))?;
        for g in &mut glyphs {
            if g.glyph_index as usize >= logical.len() {
                return Err(invalid(stage));
            }
            g.glyph_index += start as u32;
            let index = g.glyph_index as usize;
            owners.push(source.owners[index]);
            ends.push(source.ends[index]);
        }
        let metrics = native_measure_text_lines(&lines, options.maximum_width, true)
            .map_err(|e| error(stage, e))?;
        Ok(Arc::new(Self {
            source,
            options,
            logical_start: start,
            glyphs,
            lines,
            owners,
            levels,
            ends,
            origins,
            frames,
            metrics,
        }))
    }
    /// Reuse the exact full paragraph generation at a proven original cluster.
    /// Nested continuation cannot move before its current first input position.
    /// No font callbacks, bidi resolution or shaping occur during reflow.
    pub fn reflow(
        &self,
        input_start: i32,
        maximum_width: f32,
    ) -> Result<Arc<Self>, NativeParagraphError> {
        let stage = NativeParagraphStage::Layout;
        if self.source.source_policies.is_some()
            || !maximum_width.is_finite()
            || maximum_width < 0.0
            || input_start < 0
            || self
                .lines
                .first()
                .is_none_or(|line| input_start < line.input_start)
        {
            return Err(invalid(stage));
        }
        let start = self
            .source
            .logical
            .partition_point(|g| g.cluster < input_start);
        if self
            .source
            .logical
            .get(start)
            .is_none_or(|g| g.cluster != input_start)
        {
            return Err(invalid(stage));
        }
        let mut options = self.options;
        options.maximum_width = maximum_width;
        let result = Self::place(self.source.clone(), start, options)?;
        if result
            .lines
            .first()
            .is_none_or(|l| l.input_start != input_start)
        {
            return Err(invalid(stage));
        }
        Ok(result)
    }
    /// Borrow the complete source generation, including for positioned suffixes.
    pub fn source(&self) -> &Arc<NativeParagraphSource> {
        &self.source
    }
    /// Layout options used to produce this immutable position set.
    pub fn options(&self) -> NativeTextLayoutOptions {
        self.options
    }
    /// First logical occurrence considered by this positioned view.
    pub fn logical_start(&self) -> usize {
        self.logical_start
    }
    /// Positioned glyphs in the original line writer's visual order.
    pub fn glyphs(&self) -> &[NativePositionedTextGlyph] {
        &self.glyphs
    }
    /// Positioned lines with their retained glyph ranges and metrics.
    pub fn lines(&self) -> &[NativePositionedTextLine] {
        &self.lines
    }
    /// Actual captured run and descriptor owners in positioned order.
    pub fn owners(&self) -> &[NativeParagraphGlyphOwner] {
        &self.owners
    }
    /// Resolved levels corresponding to the positioned glyph inventory.
    pub fn bidi_levels(&self) -> &[i8] {
        &self.levels
    }
    /// Exclusive source cluster endpoints in positioned order.
    pub fn cluster_ends(&self) -> &[i32] {
        &self.ends
    }
    /// Original horizontal placement offset of each positioned line.
    pub fn line_origins(&self) -> &[f32] {
        &self.origins
    }
    /// Complete retained frame for each positioned line.
    pub fn line_frames(&self) -> &[NativeTextLineFrame] {
        &self.frames
    }
    /// Aggregate metrics produced for this position set.
    pub fn metrics(&self) -> NativeTextLayoutMetrics {
        self.metrics
    }
    /// Complete independent copies, after preflighting every output capacity.
    /// The immutable owner is retained by `self`; unused caller tails survive.
    #[expect(
        clippy::too_many_arguments,
        reason = "The original paragraph copy preflights every caller-provided inventory independently"
    )]
    pub fn copy_into(
        &self,
        glyphs: &mut [NativePositionedTextGlyph],
        lines: &mut [NativePositionedTextLine],
        owners: &mut [NativeParagraphGlyphOwner],
        levels: &mut [i8],
        ends: &mut [i32],
        origins: &mut [f32],
        frames: &mut [NativeTextLineFrame],
    ) -> Result<(), FontError> {
        let n = self.glyphs.len();
        let l = self.lines.len();
        if glyphs.len() < n
            || owners.len() < n
            || levels.len() < n
            || ends.len() < n
            || lines.len() < l
            || origins.len() < l
            || frames.len() < l
        {
            return Err(FontError::Capacity);
        }
        glyphs[..n].copy_from_slice(&self.glyphs);
        lines[..l].copy_from_slice(&self.lines);
        owners[..n].copy_from_slice(&self.owners);
        levels[..n].copy_from_slice(&self.levels);
        ends[..n].copy_from_slice(&self.ends);
        origins[..l].copy_from_slice(&self.origins);
        frames[..l].copy_from_slice(&self.frames);
        Ok(())
    }
}
