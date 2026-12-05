//! Original native exclusion bands, anchors and floating paragraph flow. Double
//! row prefixes and actual fragment frames stay separate from source-width policy.
use super::*;
mod band;
mod intervals;
mod metrics;
mod writer;
pub use band::{native_fit_exclusion_band_into, native_layout_exclusion_band_into};
pub use intervals::{
    native_place_text_anchor, native_place_text_floater, native_resolve_anchor_width,
    native_resolve_text_intervals_into,
};
pub use metrics::native_measure_fragment_lines;
pub use writer::{native_layout_excluded_into, native_layout_floating_into};
const LIMIT: usize = 1 << 20;
/// Original logical rectangle used by exclusion and anchor placement.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeExclusionRectangle {
    /// Left edge in the receiving logical frame.
    pub left: f32,
    /// Top edge in the receiving logical frame.
    pub top: f32,
    /// Right edge in the receiving logical frame.
    pub right: f32,
    /// Bottom edge in the receiving logical frame.
    pub bottom: f32,
}
/// One available or blocked logical horizontal interval.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeLineInterval {
    /// Logical left edge.
    pub left: f32,
    /// Logical right edge.
    pub right: f32,
}
/// Fitted logical glyph range and the interval that receives it.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeLineFragment {
    /// First source glyph assigned to the fragment.
    pub glyph_start: u32,
    /// Number of source glyph occurrences assigned to the fragment.
    pub glyph_count: u32,
    /// Logical left edge of the interval.
    pub left: f32,
    /// Available logical width of the interval.
    pub width: f32,
    /// Original measured text width within the interval.
    pub content_width: f32,
}
/// Horizontal alignment of a source anchor or floating item.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum NativeAnchorAlignment {
    /// Align to the physical left edge.
    #[default]
    Left,
    /// Center within the receiving interval.
    Center,
    /// Align to the physical right edge.
    Right,
}
/// Original width selection for an anchored content frame.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum NativeAnchorWidthMode {
    /// Limit outer width to the specified available width.
    #[default]
    Fixed,
    /// Use the available width after insets.
    Fill,
    /// Limit content width to the measured width when present.
    FitContent,
}
/// Original resolved content size and outer size including insets.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeAnchorWidth {
    /// Resolved logical width available to content.
    pub content_width: f32,
    /// Resolved logical width including insets.
    pub outer_width: f32,
    /// Whether the original fit-content result requires remeasurement.
    pub requires_remeasure: bool,
}
/// Original outcome of fitting and measuring one exclusion band.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum NativeExclusionBandStatus {
    /// The band produced positioned fragments.
    Placed,
    /// The measured height requires refitting the band before publication.
    RefitHeight,
    /// No eligible interval could consume the next glyph.
    #[default]
    Blocked,
    /// The entire input glyph inventory is consumed.
    Complete,
}
/// Original result and continuation coordinates from one exclusion band.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeExclusionBandResult {
    /// State of this band attempt.
    pub status: NativeExclusionBandStatus,
    /// First source glyph still available to the following band.
    pub next_glyph: u32,
    /// Number of glyphs written by this band.
    pub glyph_count: u32,
    /// Number of measured fragments written by this band.
    pub fragment_count: u32,
    /// Logical top of this band.
    pub top: f32,
    /// Measured logical baseline.
    pub baseline: f32,
    /// Measured logical height.
    pub height: f32,
    /// Next logical vertical candidate for a blocked-band retry.
    pub next_y: f32,
}
/// Original receiving frame for one positioned fragment.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeFragmentPlacement {
    /// Physical row shared by fragments on the same line.
    pub row_index: u32,
    /// Logical left edge of the original interval.
    pub left: f32,
    /// Logical top retaining the original double row prefix.
    pub top: f64,
    /// Available logical interval width.
    pub width: f32,
}
/// Published glyph, fragment, and row accounting for exclusion flow.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeExclusionFlowResult {
    /// Number of positioned glyph occurrences.
    pub glyph_count: u32,
    /// Number of positioned line fragments.
    pub fragment_count: u32,
    /// Number of original physical rows.
    pub row_count: u32,
    /// First glyph available for continuation.
    pub next_glyph: u32,
    /// Number of original band attempts.
    pub attempts: u32,
    /// Logical flowed height from original double row measures.
    pub height: f64,
    /// Maximum logical content width reported by the writer.
    pub content_width: f32,
}
/// Original floating item event in logical glyph order.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeFloatingItem {
    /// Original logical glyph boundary associated with the float.
    pub glyph_index: u32,
    /// Logical width of the float.
    pub width: f32,
    /// Logical height of the float.
    pub height: f32,
    /// Original horizontal alignment.
    pub alignment: NativeAnchorAlignment,
}
/// Original resolved receiving placement of one floating item.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeFloatingPlacement {
    /// Original row at which the float event was processed.
    pub source_row: u32,
    /// Logical bounds of the resolved float.
    pub bounds: NativeExclusionRectangle,
}
/// Complete original accounting for text and floating item flow.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeFloatingFlowResult {
    /// Original positioned text flow result.
    pub text: NativeExclusionFlowResult,
    /// Number of original floating items placed.
    pub float_count: u32,
    /// Combined logical height of text and floats.
    pub height: f64,
    /// Combined logical content width of text and floats.
    pub content_width: f32,
}
/// Original caller-owned E / E+1 / G scratch. Safe mutable borrows establish
/// write disjointness; source arrays remain independent immutable inputs.
pub struct NativeExclusionScratch<'a> {
    /// One projected interval slot for each original obstacle.
    pub obstacles: &'a mut [NativeLineInterval],
    /// Available interval scratch, including the independent final interval.
    pub intervals: &'a mut [NativeLineInterval],
    /// Original fragment fitting scratch sized for the glyph inventory.
    pub fragments: &'a mut [NativeLineFragment],
    /// Independent scratch for original glyph placement and bidi ordering.
    pub layout: NativeLayoutScratch<'a>,
}
/// Independent caller-owned destinations for positioned fragment output.
pub struct NativeFragmentOutput<'a> {
    /// Destination for the complete positioned glyph inventory.
    pub glyphs: &'a mut [NativePositionedTextGlyph],
    /// Destination for one line record per positioned fragment.
    pub lines: &'a mut [NativePositionedTextLine],
    /// Destination for original placement frames in fragment order.
    pub placements: &'a mut [NativeFragmentPlacement],
}
fn min(a: f32, b: f32) -> f32 {
    if b < a { b } else { a }
}
fn valid_rectangle(r: NativeExclusionRectangle) -> bool {
    [r.left, r.top, r.right, r.bottom]
        .into_iter()
        .all(f32::is_finite)
        && r.left <= r.right
        && r.top <= r.bottom
}
