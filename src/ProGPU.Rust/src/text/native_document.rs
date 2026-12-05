//! Original native document block/table flow over actual formatted paragraphs.
//! Source formatting, block placement and explicit pagination remain separate.
use super::{native_layout::*, native_paragraph::*};
use std::sync::Arc;
use wide::{CmpGe, CmpLe, f64x2};
mod anchors;
mod arrange;
mod owned;
mod paginate;
mod rows;
pub use anchors::*;
pub use owned::*;
pub use paginate::*;
/// Parent index for a block at the root of the preorder forest.
pub const NATIVE_DOCUMENT_ROOT: u32 = u32::MAX;
const LIMIT: usize = 1 << 20;
const ROOT: u32 = NATIVE_DOCUMENT_ROOT;
/// Failure to admit, allocate or place one complete document operation.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
pub enum NativeDocumentError {
    /// Source records do not satisfy the document contract.
    #[error("invalid native document input")]
    InvalidArgument,
    /// A caller-provided output has too few entries.
    #[error("insufficient native document output capacity")]
    InsufficientCapacity,
    /// Allocation of private working storage failed.
    #[error("native document allocation failed")]
    ResourceExhausted,
    /// The original constraints leave no legal placement.
    #[error("native document placement does not fit the original constraints")]
    Unsupported,
}
type Result<T> = std::result::Result<T, NativeDocumentError>;
/// One block in the source preorder forest and its range of formatted lines.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDocumentBlock {
    /// Source parent block index or the root sentinel.
    pub parent_index: u32,
    /// Exclusive block index of the complete subtree.
    pub subtree_end: u32,
    /// Start of the block's range in the document line inventory.
    pub line_start: u32,
    /// Length of the block's range in the document line inventory.
    pub line_count: u32,
    /// Original left, top, right, bottom source margins, in double DIPs.
    pub margins: [f64; 4],
    /// Resolved padding plus border, independent of margins.
    pub insets: [f64; 4],
}
/// Document-relative content rectangle inside the source margins and insets.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDocumentBox {
    /// Left content edge in DIPs.
    pub x: f64,
    /// Top content edge in DIPs.
    pub y: f64,
    /// Allocated content width in DIPs.
    pub width: f64,
    /// Measured content height in DIPs.
    pub height: f64,
}
/// Formatted dimensions for an existing source line.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDocumentLine {
    /// Measured line width in DIPs.
    pub width: f64,
    /// Measured line height in DIPs.
    pub height: f64,
}
/// A paragraph-local or document-relative line origin, according to its containing record.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDocumentPosition {
    /// Horizontal coordinate in DIPs.
    pub x: f64,
    /// Vertical coordinate in DIPs.
    pub y: f64,
}
/// Already measured object content for a source block.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDocumentObject {
    /// Source block that owns the object.
    pub block_index: u32,
    /// Measured object width in DIPs.
    pub width: f64,
    /// Measured object height in DIPs.
    pub height: f64,
}
/// Source row and its range in the shared table track inventory.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDocumentRow {
    /// Source block representing the row.
    pub block_index: u32,
    /// First track index in the shared column array.
    pub column_start: u32,
    /// Number of column tracks used by the row.
    pub column_count: u32,
    /// Spacing between cells in DIPs.
    pub cell_spacing: f64,
}
/// Source cell occupying a contiguous span of a row's tracks.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeDocumentCell {
    /// Source block representing the cell.
    pub block_index: u32,
    /// Index in the document row inventory.
    pub row_index: u32,
    /// First track relative to the owning row.
    pub column_start: u32,
    /// Number of spanned column tracks.
    pub column_count: u32,
}
/// Extent of an already formatted paragraph with caller-resolved line origins.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDocumentPositionedParagraph {
    /// Source leaf block owning the paragraph's line range.
    pub block_index: u32,
    /// Measured paragraph width in DIPs.
    pub width: f64,
    /// Measured paragraph height in DIPs.
    pub height: f64,
}
/// Counts and aggregate extents of one completed arrangement.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDocumentResult {
    /// Number of written document boxes.
    pub block_count: u32,
    /// Number of written positioned line origins.
    pub line_count: u32,
    /// Rightmost allocated or painted extent in DIPs.
    pub width: f64,
    /// Total arranged height, including the final root margin.
    pub height: f64,
    /// Actual content right extent, independent of ordinary allocated box widths.
    pub content_width: f64,
}
/// Original preorder forest and optional fixed shared table tracks.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeDocumentStructure<'a> {
    /// Source block records in preorder.
    pub blocks: &'a [NativeDocumentBlock],
    /// Table row records with absolute column slices.
    pub rows: &'a [NativeDocumentRow],
    /// Shared fixed column widths in DIPs.
    pub columns: &'a [f64],
    /// Table cell records and their row-relative spans.
    pub cells: &'a [NativeDocumentCell],
}
/// Borrowed record inventory for arranging already formatted document content.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeDocumentInput<'a> {
    /// Source forest and fixed table tracks.
    pub structure: NativeDocumentStructure<'a>,
    /// Root-level available width in DIPs.
    pub width: f64,
    /// Measured lines indexed by the source block ranges.
    pub lines: &'a [NativeDocumentLine],
    /// Measured block objects ordered by increasing block index.
    pub objects: &'a [NativeDocumentObject],
    /// Already positioned paragraphs ordered by increasing block index.
    pub paragraphs: &'a [NativeDocumentPositionedParagraph],
    /// Paragraph-local origins indexed by document line when paragraphs are supplied.
    pub local_positions: &'a [NativeDocumentPosition],
}
impl NativeDocumentStructure<'_> {
    /// Resolve widths before formatting. Line ranges are deliberately ignored,
    /// as in the original first pass; all writes publish only after tree admission.
    pub fn resolve_widths_into(self, width: f64, output: &mut [NativeDocumentBox]) -> Result<()> {
        self.admit(width)?;
        if output.len() < self.blocks.len() {
            return Err(NativeDocumentError::InsufficientCapacity);
        }
        let mut candidate = filled(self.blocks.len(), NativeDocumentBox::default())?;
        let rows = rows::Rows::new(self)?;
        arrange::widths(self, width, &rows, &mut candidate)?;
        output[..candidate.len()].copy_from_slice(&candidate);
        Ok(())
    }
    fn admit(self, width: f64) -> Result<()> {
        if [
            self.blocks.len(),
            self.rows.len(),
            self.columns.len(),
            self.cells.len(),
        ]
        .into_iter()
        .any(|n| n > LIMIT)
            || !width.is_finite()
            || width < 0.0
        {
            return invalid();
        }
        Ok(())
    }
}
impl NativeDocumentInput<'_> {
    /// Complete original block/line/object/table/positioned-paragraph arrangement.
    /// Both arrays and the returned result remain unpublished on every failure.
    pub fn arrange_into(
        self,
        boxes: &mut [NativeDocumentBox],
        positions: &mut [NativeDocumentPosition],
    ) -> Result<NativeDocumentResult> {
        self.admit()?;
        if boxes.len() < self.structure.blocks.len() || positions.len() < self.lines.len() {
            return Err(NativeDocumentError::InsufficientCapacity);
        }
        let (candidate, placed, result) = arrange::arrange(self)?;
        boxes[..candidate.len()].copy_from_slice(&candidate);
        positions[..placed.len()].copy_from_slice(&placed);
        Ok(result)
    }
    fn admit(self) -> Result<()> {
        self.structure.admit(self.width)?;
        if [
            self.lines.len(),
            self.objects.len(),
            self.paragraphs.len(),
            self.local_positions.len(),
        ]
        .into_iter()
        .any(|n| n > LIMIT)
            || self.local_positions.len()
                != if self.paragraphs.is_empty() {
                    0
                } else {
                    self.lines.len()
                }
        {
            return invalid();
        }
        Ok(())
    }
}
fn invalid<T>() -> Result<T> {
    Err(NativeDocumentError::InvalidArgument)
}
fn pair(a: f64, b: f64) -> bool {
    let v = f64x2::from([a, b]);
    (v.cmp_ge(f64x2::splat(0.0)) & v.cmp_le(f64x2::splat(f64::MAX)))
        .to_array()
        .into_iter()
        .all(|v| v.to_bits() != 0)
}
fn max(a: f64, b: f64) -> f64 {
    if a < b { b } else { a }
}
fn reserve<T>(n: usize) -> Result<Vec<T>> {
    let mut v = Vec::new();
    v.try_reserve_exact(n)
        .map_err(|_| NativeDocumentError::ResourceExhausted)?;
    Ok(v)
}
fn filled<T: Clone>(n: usize, value: T) -> Result<Vec<T>> {
    let mut v = reserve(n)?;
    v.resize(n, value);
    Ok(v)
}
fn copy<T: Clone>(v: &[T]) -> Result<Vec<T>> {
    let mut result = reserve(v.len())?;
    result.extend_from_slice(v);
    Ok(result)
}
