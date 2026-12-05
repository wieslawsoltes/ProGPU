//! Pixel draw-bounds calculation and 16x16 cell level-grid for cross-family span batching.
//!
//! Direct Rust port of `progpu_native_semantic_draw_bounds.hpp`:
//! computes exact target pixel bounds for analytic, solid-box, stroke, glyph, and image draws,
//! and assigns each draw its lowest valid depth level so non-overlapping draws of the same
//! pipeline family can be batched together across alternating UI card elements.

use crate::geometry::VectorVertex;

/// Target pixel bounds `[x0, x1) x [y0, y1)`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(crate) struct PixelBounds {
    pub x0: i32,
    pub y0: i32,
    pub x1: i32,
    pub y1: i32,
}

impl PixelBounds {
    #[inline]
    pub fn overlaps(self, other: Self) -> bool {
        self.x0 < other.x1 && other.x0 < self.x1 && self.y0 < other.y1 && other.y0 < self.y1
    }

    #[inline]
    pub fn from_dip_rect(
        min_x: f32,
        min_y: f32,
        max_x: f32,
        max_y: f32,
        dpi_scale: f32,
    ) -> Option<Self> {
        if dpi_scale <= 0.0
            || !dpi_scale.is_finite()
            || !min_x.is_finite()
            || !min_y.is_finite()
            || !max_x.is_finite()
            || !max_y.is_finite()
            || min_x > max_x
            || min_y > max_y
        {
            return None;
        }
        const MARGIN: f64 = 1.0 / 16.0;
        const LIMIT: f64 = 1_073_741_824.0;
        let scale = f64::from(dpi_scale);
        let clamp = |v: f64| v.clamp(-LIMIT, LIMIT) as i32;
        Some(Self {
            x0: clamp((f64::from(min_x) * scale - MARGIN).floor()),
            y0: clamp((f64::from(min_y) * scale - MARGIN).floor()),
            x1: clamp((f64::from(max_x) * scale + MARGIN).ceil()),
            y1: clamp((f64::from(max_y) * scale + MARGIN).ceil()),
        })
    }
}

/// Accumulates logical DIP coordinates and converts to `PixelBounds`.
#[derive(Clone, Copy, Debug)]
pub(crate) struct BoundsAccumulator {
    min_x: f32,
    min_y: f32,
    max_x: f32,
    max_y: f32,
    finite: bool,
}

impl Default for BoundsAccumulator {
    fn default() -> Self {
        Self {
            min_x: f32::INFINITY,
            min_y: f32::INFINITY,
            max_x: f32::NEG_INFINITY,
            max_y: f32::NEG_INFINITY,
            finite: true,
        }
    }
}

impl BoundsAccumulator {
    #[inline]
    pub fn add(&mut self, x: f32, y: f32) {
        if !x.is_finite() || !y.is_finite() {
            self.finite = false;
            return;
        }
        self.min_x = self.min_x.min(x);
        self.min_y = self.min_y.min(y);
        self.max_x = self.max_x.max(x);
        self.max_y = self.max_y.max(y);
    }

    #[inline]
    pub fn pixels(self, dpi_scale: f32) -> Option<PixelBounds> {
        if !self.finite {
            return None;
        }
        PixelBounds::from_dip_rect(self.min_x, self.min_y, self.max_x, self.max_y, dpi_scale)
    }
}

/// Computes target pixel bounds for an indexed analytic/path draw.
/// Returns `None` if any vertex uses a vertex-expanded shape kind that moves outside its vertices.
pub(crate) fn analytic_bounds(
    vertices: &[VectorVertex],
    indices: &[u32],
    first: u32,
    count: u32,
    dpi_scale: f32,
) -> Option<PixelBounds> {
    if !dpi_scale.is_finite() || dpi_scale <= 0.0 || count == 0 {
        return None;
    }
    let start = first as usize;
    let end = start.checked_add(count as usize)?;
    let slice = indices.get(start..end)?;
    let mut acc = BoundsAccumulator::default();
    for &idx in slice {
        let v = vertices.get(idx as usize)?;
        let mut encoded = v.shape_type;
        if !encoded.is_finite() {
            return None;
        }
        if encoded >= 1000.0 {
            encoded -= 1000.0;
        }
        if encoded >= 195.0 {
            encoded -= 200.0;
        } else if encoded >= 95.0 {
            encoded -= 100.0;
        }
        let rounded = encoded.round();
        if rounded < 0.0 {
            return None;
        }
        match rounded as u32 {
            3 | 5 | 6 | 8 | 12 | 19 | 20 | 22 | 23 | 26 | 27 => return None,
            _ => {}
        }
        acc.add(v.position[0], v.position[1]);
    }
    acc.pixels(dpi_scale)
}

const CELL_SHIFT: i32 = 5; // 32x32 pixel cells (PR #517: 4x fewer cell reads/writes)
const MIXED_KEY: u32 = u32::MAX;
const SEARCH_LIMIT: u32 = 64;
const LARGE_CELL_THRESHOLD: u64 = 64;

#[derive(Clone, Copy, Default)]
struct CellHeader {
    stamp: u32,
    highest: u32,
    highest_key: u32,
    head: i32,
}

#[derive(Clone, Copy)]
struct GridEntry {
    bounds: PixelBounds,
    level: u32,
    key: u32,
    next: i32,
}

/// Stamp-cleared 16x16 pixel spatial grid that computes level-based draw order with zero per-frame
/// allocations once warmed up.
#[derive(Default)]
pub(crate) struct LevelGrid {
    columns: i32,
    rows: i32,
    stamp: u32,
    cells: Vec<CellHeader>,
    entries: Vec<GridEntry>,
    large_entries: Vec<GridEntry>,
    large_max_level: u32,
    placed: bool,
    highest_level: u32,
    has_barrier: bool,
    barrier_level: u32,
    barrier_key: u32,
}

impl LevelGrid {
    pub fn reset(&mut self, width: u32, height: u32) {
        let cols = Self::cell_count(width);
        let rows = Self::cell_count(height);
        let total = (cols as usize) * (rows as usize);
        if cols != self.columns || rows != self.rows || self.cells.len() != total {
            self.columns = cols;
            self.rows = rows;
            self.cells.clear();
            self.cells.resize(total, CellHeader::default());
            self.stamp = 1;
        } else {
            self.stamp = self.stamp.wrapping_add(1);
            if self.stamp == 0 {
                for c in &mut self.cells {
                    c.stamp = 0;
                }
                self.stamp = 1;
            }
        }
        self.entries.clear();
        self.large_entries.clear();
        self.large_max_level = 0;
        self.placed = false;
        self.highest_level = 0;
        self.has_barrier = false;
        self.barrier_level = 0;
        self.barrier_key = 0;
    }

    /// Computes the lowest valid level for a draw with `key` and optional `bounds`.
    pub fn level_of(&self, bounds: Option<PixelBounds>, key: u32) -> u32 {
        let mut level = 0u32;
        if self.has_barrier {
            level = self.barrier_level + u32::from(self.barrier_key != key);
        }
        let Some(bounds) = bounds else {
            return level.max(if self.placed {
                self.highest_level + 1
            } else {
                0
            });
        };
        if !self.large_entries.is_empty() && self.large_max_level >= level {
            for large in &self.large_entries {
                let candidate = large.level + u32::from(large.key != key);
                if candidate > level && large.bounds.overlaps(bounds) {
                    level = candidate;
                }
            }
        }
        let range = self.cell_range(bounds);
        let stamp = self.stamp;
        let cols = self.columns as usize;
        for row in range.y0..=range.y1 {
            let row_base = (row as usize) * cols;
            for col in range.x0..=range.x1 {
                let cell = self.cells[row_base + col as usize];
                if cell.stamp != stamp {
                    continue;
                }
                if cell.highest < level || (cell.highest == level && cell.highest_key == key) {
                    continue;
                }
                let mut searched = 0u32;
                let mut idx = cell.head;
                while idx >= 0 {
                    let entry = self.entries[idx as usize];
                    idx = entry.next;
                    searched += 1;
                    if searched > SEARCH_LIMIT {
                        level = level.max(cell.highest + 1);
                        break;
                    }
                    let candidate = entry.level + u32::from(entry.key != key);
                    if candidate > level && entry.bounds.overlaps(bounds) {
                        level = candidate;
                        if level > cell.highest {
                            break;
                        }
                    }
                }
            }
        }
        level
    }

    /// Inserts a draw at `(bounds, level, key)` into the spatial grid.
    pub fn add(&mut self, bounds: Option<PixelBounds>, level: u32, key: u32) {
        self.highest_level = if self.placed {
            self.highest_level.max(level)
        } else {
            level
        };
        self.placed = true;
        let Some(bounds) = bounds else {
            self.has_barrier = true;
            self.barrier_level = level;
            self.barrier_key = key;
            return;
        };
        let range = self.cell_range(bounds);
        let touched = ((range.x1 - range.x0 + 1) as u64) * ((range.y1 - range.y0 + 1) as u64);
        if touched > LARGE_CELL_THRESHOLD && self.large_entries.len() < 64 {
            self.large_entries.push(GridEntry {
                bounds,
                level,
                key,
                next: -1,
            });
            if level + 1 > self.large_max_level {
                self.large_max_level = level + 1;
            }
            return;
        }
        let stamp = self.stamp;
        let cols = self.columns as usize;
        for row in range.y0..=range.y1 {
            let row_base = (row as usize) * cols;
            for col in range.x0..=range.x1 {
                let cell = &mut self.cells[row_base + col as usize];
                if cell.stamp != stamp {
                    cell.stamp = stamp;
                    cell.highest = level;
                    cell.highest_key = key;
                    cell.head = -1;
                } else if level > cell.highest {
                    cell.highest = level;
                    cell.highest_key = key;
                } else if level == cell.highest && cell.highest_key != key {
                    cell.highest_key = MIXED_KEY;
                }
                let next = cell.head;
                cell.head = self.entries.len() as i32;
                self.entries.push(GridEntry {
                    bounds,
                    level,
                    key,
                    next,
                });
            }
        }
    }

    #[inline]
    fn cell_count(extent: u32) -> i32 {
        let pixels = extent.max(1) as i32;
        ((pixels - 1) >> CELL_SHIFT) + 1
    }

    #[inline]
    fn cell_range(&self, bounds: PixelBounds) -> PixelBounds {
        let max_col = (self.columns - 1).max(0);
        let max_row = (self.rows - 1).max(0);
        PixelBounds {
            x0: (bounds.x0 >> CELL_SHIFT).clamp(0, max_col),
            y0: (bounds.y0 >> CELL_SHIFT).clamp(0, max_row),
            x1: ((bounds.x1.saturating_sub(1)) >> CELL_SHIFT).clamp(0, max_col),
            y1: ((bounds.y1.saturating_sub(1)) >> CELL_SHIFT).clamp(0, max_row),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn disjoint_alternating_families_stay_at_level_zero() {
        let mut grid = LevelGrid::default();
        grid.reset(1024, 1024);
        let a = PixelBounds {
            x0: 0,
            y0: 0,
            x1: 100,
            y1: 100,
        };
        let b = PixelBounds {
            x0: 200,
            y0: 0,
            x1: 300,
            y1: 100,
        };
        assert_eq!(grid.level_of(Some(a), 1), 0);
        grid.add(Some(a), 0, 1);
        assert_eq!(grid.level_of(Some(b), 2), 0);
        grid.add(Some(b), 0, 2);
        // Overlapping family 2 over family 1 bumps to level 1.
        assert_eq!(grid.level_of(Some(a), 2), 1);
    }
}
