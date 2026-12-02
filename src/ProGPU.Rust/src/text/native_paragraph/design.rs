//! Original generic unhinted paragraph core, separate from device/source paragraphs.
use super::*;
mod flow;
mod prepare;
pub use flow::*;
/// Original explicit styled selection; empty inventory selects native fallback.
#[derive(Clone, Debug)]
pub struct NativeDesignStyle {
    /// First source scalar covered by this style.
    pub scalar_start: u32,
    /// Number of consecutive covered scalars.
    pub scalar_count: u32,
    /// Selected font in the paragraph inventory.
    pub font_index: u32,
    /// Conversion from design units to the source logical frame.
    pub scale: f32,
    /// Original OpenType feature overrides for this style.
    pub features: Vec<NativeFeature>,
    /// Original language tag used for shaping.
    pub language: Tag,
    /// Original number-symbol settings for this interval.
    pub number_substitution: NativeNumberSubstitution,
}
/// Original inline-object slot. Objects are retained items, never shaped glyphs.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeInlineObject {
    /// Source scalar identifying the object occurrence.
    pub scalar_index: u32,
    /// Logical inline measure.
    pub width: f32,
    /// Logical extent above the baseline.
    pub ascent: f32,
    /// Logical extent below the baseline.
    pub descent: f32,
}
/// Retained original inline objects and style metrics used by the line writer.
#[derive(Clone, Debug, Default)]
pub struct NativeInlineFlow {
    /// Original vertical text metrics in style order.
    pub style_metrics: Vec<NativeTextItemMetrics>,
    /// Inline object descriptors keyed by their source scalar slots.
    pub objects: Vec<NativeInlineObject>,
}
/// Layout and continuation policy for an unhinted design paragraph.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeDesignOptions {
    /// Original line-fitting, alignment, and trimming options.
    pub layout: NativeTextLayoutOptions,
    /// Original tab stops and reference frame.
    pub tabs: NativeTextTabs,
    /// Optional continuation at a complete source cluster boundary.
    pub continuation_start: Option<i32>,
    /// Whether to measure intrinsic widths on the retained source.
    pub measure_intrinsic_widths: bool,
}
impl Default for NativeDesignOptions {
    fn default() -> Self {
        Self {
            layout: NativeTextLayoutOptions::default(),
            tabs: NativeTextTabs::default(),
            continuation_start: None,
            measure_intrinsic_widths: false,
        }
    }
}
/// Actual design-run ownership or the original explicit nonfont item.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeDesignOccurrence {
    /// An actual shaped glyph from one retained design run.
    Glyph {
        /// Slot of the retained source run.
        run_index: u32,
        /// Original occurrence within the run's glyph output.
        run_glyph_index: u32,
    },
    /// Original tab represented as an independent layout item.
    Tab {
        /// Source scalar slot of the tab.
        scalar_index: u32,
        /// Font slot associated with the tab's original style.
        font_index: u32,
    },
    /// Original inline object represented as an independent layout item.
    InlineObject {
        /// Slot in the retained inline object inventory.
        object_index: u32,
    },
}
/// Actual unhinted shaping generation and its source partition.
#[derive(Debug)]
pub struct NativeDesignRun {
    /// Original owned shaping output for this run.
    pub generation: Arc<NativeRun>,
    /// Range of original scalar slots consumed by the run.
    pub scalar_range: Range<u32>,
    /// Range in the retained logical glyph order.
    pub logical_range: Range<u32>,
    /// Index of the original source font.
    pub font_index: u32,
    /// Explicit source style index when the paragraph supplied styles.
    pub style_index: Option<u32>,
    /// Source embedding level resolved before visual permutation.
    pub bidi_level: i8,
    /// Original style scale applied to the design glyphs.
    pub scale: f32,
}
/// Complete original paragraph generation. Reflow does not discard hidden runs,
/// resolve fonts again or fabricate a shaping owner for tabs, objects or ellipsis.
#[derive(Debug)]
pub struct NativeDesignSource {
    source: Vec<UnicodeScalar>,
    input: Vec<UnicodeScalar>,
    fonts: Vec<SfntFace>,
    styles: Vec<NativeDesignStyle>,
    shaping: NativeParagraphShaping,
    inline: Option<NativeInlineFlow>,
    tab_flow: bool,
    paragraph_level: i8,
    source_digit_bidi: bool,
    scalar_levels: Vec<BidiLevel>,
    scripts: Vec<ScriptRun>,
    graphemes: Vec<GraphemeCluster>,
    fallback: Vec<NativeFallbackRun>,
    line_classes: Vec<LineBreakClass>,
    scalar_breaks: Vec<LineBreakKind>,
    runs: Vec<NativeDesignRun>,
    logical: Vec<ShapingGlyph>,
    levels: Vec<i8>,
    font_indices: Vec<u32>,
    scales: Vec<f32>,
    owners: Vec<NativeDesignOccurrence>,
    breaks: Vec<LineBreakKind>,
    metrics: Vec<NativeTextItemMetrics>,
}
impl NativeDesignSource {
    /// Borrow original decoded scalars and their exact source spans.
    pub fn source(&self) -> &[UnicodeScalar] {
        &self.source
    }
    /// Borrow source scalars after any original number substitution.
    pub fn admitted_source(&self) -> &[UnicodeScalar] {
        &self.input
    }
    /// Borrow the entire source font inventory.
    pub fn fonts(&self) -> &[SfntFace] {
        &self.fonts
    }
    /// Borrow the original ordered explicit style intervals.
    pub fn styles(&self) -> &[NativeDesignStyle] {
        &self.styles
    }
    /// Borrow frozen shaping settings shared by reflow.
    pub fn shaping(&self) -> &NativeParagraphShaping {
        &self.shaping
    }
    /// Borrow explicit original inline object and style-metric records when present.
    pub fn inline_flow(&self) -> Option<&NativeInlineFlow> {
        self.inline.as_ref()
    }
    /// Base embedding level of the resolved paragraph.
    pub fn paragraph_level(&self) -> i8 {
        self.paragraph_level
    }
    /// Whether original digit classes were used in bidi resolution.
    pub fn preserves_source_digit_bidi(&self) -> bool {
        self.source_digit_bidi
    }
    /// Resolved bidi levels in source scalar order.
    pub fn scalar_levels(&self) -> &[BidiLevel] {
        &self.scalar_levels
    }
    /// Borrow the resolved source script partition.
    pub fn script_runs(&self) -> &[ScriptRun] {
        &self.scripts
    }
    /// Borrow the complete original grapheme inventory.
    pub fn graphemes(&self) -> &[GraphemeCluster] {
        &self.graphemes
    }
    /// Borrow the source runs and their selected font fallback slots.
    pub fn fallback_runs(&self) -> &[NativeFallbackRun] {
        &self.fallback
    }
    /// Line-break classes in original scalar order.
    pub fn line_break_classes(&self) -> &[LineBreakClass] {
        &self.line_classes
    }
    /// Resolved break opportunities in source scalar order.
    pub fn scalar_breaks(&self) -> &[LineBreakKind] {
        &self.scalar_breaks
    }
    /// Borrow the complete original design run inventory.
    pub fn runs(&self) -> &[NativeDesignRun] {
        &self.runs
    }
    /// Borrow logical layout items before visual permutation or trimming.
    pub fn logical_glyphs(&self) -> &[ShapingGlyph] {
        &self.logical
    }
    /// Original resolved levels in logical layout item order.
    pub fn logical_bidi_levels(&self) -> &[i8] {
        &self.levels
    }
    /// Original font slots in logical layout item order.
    pub fn logical_font_indices(&self) -> &[u32] {
        &self.font_indices
    }
    /// Source design scale for each logical item.
    pub fn glyph_scales(&self) -> &[f32] {
        &self.scales
    }
    /// Original shaping or nonfont owner for each logical item.
    pub fn logical_owners(&self) -> &[NativeDesignOccurrence] {
        &self.owners
    }
    /// Break opportunities following logical item slots.
    pub fn breaks_after(&self) -> &[LineBreakKind] {
        &self.breaks
    }
    /// Original vertical metrics in logical item order.
    pub fn item_metrics(&self) -> &[NativeTextItemMetrics] {
        &self.metrics
    }
    /// Whether original tabs are resolved incrementally during line placement.
    pub fn uses_incremental_tabs(&self) -> bool {
        self.tab_flow
    }
}
/// Width-specific design placement retaining its complete original source.
#[derive(Debug)]
pub struct NativeDesignParagraph {
    source: Arc<NativeDesignSource>,
    options: NativeDesignOptions,
    glyphs: Vec<NativeParagraphPositionedRecord>,
    lines: Vec<NativePositionedTextLine>,
    owners: Vec<Option<NativeDesignOccurrence>>,
    metrics: NativeTextLayoutMetrics,
    intrinsic: Option<NativeTextIntrinsicWidths>,
}
impl NativeDesignParagraph {
    /// Native font-to-positioned paragraph orchestration with original styled or
    /// fallback selection, full context, tabs, inline objects and trimming policy.
    pub fn shape(
        fonts: &[SfntFace],
        input: &[UnicodeScalar],
        styles: &[NativeDesignStyle],
        shaping: NativeShapeRequest<'_>,
        options: NativeDesignOptions,
        inline: Option<&NativeInlineFlow>,
    ) -> Result<Arc<Self>, NativeParagraphError> {
        prepare::validate(fonts, input, styles, shaping, options, inline)?;
        let source = Arc::new(prepare::build(
            fonts, input, styles, shaping, options, inline,
        )?);
        Self::place(source, options)
    }
    fn place(
        source: Arc<NativeDesignSource>,
        mut options: NativeDesignOptions,
    ) -> Result<Arc<Self>, NativeParagraphError> {
        let stage = NativeParagraphStage::Layout;
        prepare::options(options, source.source.len(), source.inline.is_some())?;
        if (options.tabs.interval > 0.0) != source.tab_flow {
            return Err(invalid(stage));
        }
        if source.input.is_empty() {
            let intrinsic = options
                .measure_intrinsic_widths
                .then(NativeTextIntrinsicWidths::default);
            return Ok(Arc::new(Self {
                source,
                options,
                glyphs: Vec::new(),
                lines: Vec::new(),
                owners: Vec::new(),
                metrics: NativeTextLayoutMetrics::default(),
                intrinsic,
            }));
        }
        options.layout.direction = if source.paragraph_level == 1 {
            GposDirection::RightToLeft
        } else {
            GposDirection::LeftToRight
        };
        let start = if let Some(input) = options.continuation_start {
            let i = source.logical.partition_point(|g| g.cluster < input);
            if source.logical.get(i).is_none_or(|g| g.cluster != input) {
                return Err(invalid(NativeParagraphStage::ClusterMap));
            }
            i
        } else {
            0
        };
        let all_scales = if source.styles.is_empty() {
            &[][..]
        } else {
            &source.scales[..]
        };
        let intrinsic = if options.measure_intrinsic_widths {
            Some(
                native_measure_intrinsic_widths(
                    &source.input,
                    &source.logical,
                    &source.breaks,
                    all_scales,
                    options.layout,
                    options.tabs,
                )
                .map_err(|e| error(stage, e))?,
            )
        } else {
            None
        };
        let scales = if source.styles.is_empty() {
            &[][..]
        } else {
            &source.scales[start..]
        };
        let glyphs = &source.logical[start..];
        let needed = native_layout_requirements(
            glyphs,
            &source.breaks[start..],
            scales,
            options.layout,
            options.tabs,
        )
        .map_err(|e| error(stage, e))?;
        let mut positions = filled(needed.glyph_capacity, NativePositionedTextGlyph::default())
            .map_err(|e| error(stage, e))?;
        let mut lines = filled(needed.line_capacity, NativePositionedTextLine::default())
            .map_err(|e| error(stage, e))?;
        let mut groups = filled(needed.glyph_capacity, NativeVisualClusterGroup::default())
            .map_err(|e| error(stage, e))?;
        let mut indices = filled(needed.glyph_capacity, 0u32).map_err(|e| error(stage, e))?;
        let mut advances = filled(
            if options.tabs.interval > 0.0 {
                needed.glyph_capacity
            } else {
                0
            },
            0f32,
        )
        .map_err(|e| error(stage, e))?;
        let mut justification = if options.layout.alignment == NativeTextAlignment::Justify {
            filled(source.logical.len(), NativeTextJustification::Content)
                .map_err(|e| error(stage, e))?
        } else {
            Vec::new()
        };
        if options.layout.alignment == NativeTextAlignment::Justify {
            native_classify_justification_into(&source.input, &source.logical, &mut justification)
                .map_err(|e| error(NativeParagraphStage::ClusterMap, e))?;
        }
        let count = native_layout_measured_into(
            NativeMeasuredInput {
                glyphs,
                breaks: &source.breaks[start..],
                levels: &source.levels[start..],
                scales,
                paragraph_level: source.paragraph_level,
                options: options.layout,
                tabs: options.tabs,
                justification: if options.layout.alignment == NativeTextAlignment::Justify {
                    &justification[start..]
                } else {
                    &[]
                },
                item_metrics: if source.inline.is_some() {
                    &source.metrics[start..]
                } else {
                    &[]
                },
                continues: false,
            },
            NativeLayoutScratch {
                visual_groups: &mut groups,
                visual_indices: &mut indices,
                tab_advances: &mut advances,
            },
            NativeMeasuredOutput {
                glyphs: &mut positions,
                lines: &mut lines,
                retained: None,
            },
        )
        .map_err(|e| error(stage, e))?;
        positions.truncate(count[0]);
        lines.truncate(count[1]);
        let metrics = native_measure_text_lines(
            &lines,
            options.layout.maximum_width,
            source.inline.is_some(),
        )
        .map_err(|e| error(stage, e))?;
        let mut output = reserved(positions.len()).map_err(|e| error(stage, e))?;
        let mut owners = reserved(positions.len()).map_err(|e| error(stage, e))?;
        for mut g in positions {
            let font = if g.glyph_index == u32::MAX {
                owners.push(None);
                0
            } else {
                g.glyph_index += start as u32;
                let i = g.glyph_index as usize;
                owners.push(Some(source.owners[i]));
                source.font_indices[i]
            };
            output.push(NativeParagraphPositionedRecord {
                glyph_index: g.glyph_index,
                glyph_id: g.glyph_id,
                font_index: font,
                cluster: g.cluster,
                x: g.position[0],
                y: g.position[1],
                advance_x: g.advance[0],
                advance_y: g.advance[1],
            });
        }
        Ok(Arc::new(Self {
            source,
            options,
            glyphs: output,
            lines,
            owners,
            metrics,
            intrinsic,
        }))
    }
    /// Place another actual full-paragraph cluster suffix using retained native
    /// source/run owners. Original ordinary layout and collapse admission apply.
    /// Switching incremental tabs on/off requires a new shape generation because
    /// it changes native run partitioning. Positive tab grids may change freely.
    pub fn reflow(&self, options: NativeDesignOptions) -> Result<Arc<Self>, NativeParagraphError> {
        Self::place(self.source.clone(), options)
    }
    /// Borrow the complete source generation shared by reflowed placements.
    pub fn source(&self) -> &Arc<NativeDesignSource> {
        &self.source
    }
    /// Original layout and continuation options used by this placement.
    pub fn options(&self) -> NativeDesignOptions {
        self.options
    }
    /// Borrow positioned layout items in visual line order.
    pub fn glyphs(&self) -> &[NativeParagraphPositionedRecord] {
        &self.glyphs
    }
    /// Borrow the original positioned lines and glyph ranges.
    pub fn lines(&self) -> &[NativePositionedTextLine] {
        &self.lines
    }
    /// Original owners in placed order. Inserted trimming records may omit one.
    pub fn owners(&self) -> &[Option<NativeDesignOccurrence>] {
        &self.owners
    }
    /// Aggregate metrics produced for this position set.
    pub fn metrics(&self) -> NativeTextLayoutMetrics {
        self.metrics
    }
    /// Intrinsic widths when requested by the layout options.
    pub fn intrinsic_widths(&self) -> Option<NativeTextIntrinsicWidths> {
        self.intrinsic
    }
    /// Whole-capacity preflight preserves atomic outputs and unused tails.
    pub fn copy_into(
        &self,
        glyphs: &mut [NativeParagraphPositionedRecord],
        lines: &mut [NativePositionedTextLine],
        owners: &mut [Option<NativeDesignOccurrence>],
    ) -> Result<[usize; 2], FontError> {
        if glyphs.len() < self.glyphs.len()
            || lines.len() < self.lines.len()
            || owners.len() < self.owners.len()
        {
            return Err(FontError::Capacity);
        }
        glyphs[..self.glyphs.len()].copy_from_slice(&self.glyphs);
        lines[..self.lines.len()].copy_from_slice(&self.lines);
        owners[..self.owners.len()].copy_from_slice(&self.owners);
        Ok([self.glyphs.len(), self.lines.len()])
    }
}
