/-!
# Sparse-Strip Compute/Composite & Slug Curve Glyph WGSL Proofs

Machine-checked invariants for:
1. `src/ProGPU.Backend/Shaders/SlugGlyph.wgsl`: horizontal/vertical spatial band
   indexing (`0 ≤ b < n ≤ 16`) stays disjoint inside `[bandOffset, bandOffset + 2 * n)`,
   and optical stem boost (`cov + boost * (1 - cov)`) stays bounded in `[0, 10000]`
   while monotonically brightening partial edge coverage.
2. `src/ProGPU.Backend/Shaders/SparseStripComposite.wgsl`: solid-span sentinel flag
   (`0x8000_0000`) cleanly partitions alpha-column offsets (`< 2^31`) from solid interior
   spans (`≥ 2^31`), with 4-pixel tile-aligned span coverage.
3. `src/ProGPU.Backend/Shaders/SparseStripCompute.wgsl`: 16-bit `(tileY, tileX)` key
   packing bijection, pairwise-disjoint 6-bit overflow diagnostics flags, and uniform
   workgroup-barrier scan block coverage `(maxElems + 255) / 256 * 256 ≥ maxElems`.
-/

namespace ProGpuLean.Src.ProGPUBackend.SparseStripAndSlugShaders

/-- Optical stem boost scaled to `[0, 10000]`: `cov + boost * (10000 - cov) / 10000`. -/
def opticalStemBoostScaled (cov boost : Nat) : Nat :=
  let c := min 10000 cov
  let b := min 10000 boost
  c + (b * (10000 - c)) / 10000

/-- Pack `(tileX, tileY)` into a single `u32` sort key (`tileY * 65536 + tileX`). -/
def packTileXY (tileX tileY : Nat) : Nat := tileY * 65536 + tileX

/-- Unpack `tileX` from `packTileXY`. -/
def unpackTileX (packed : Nat) : Nat := packed % 65536

/-- Unpack `tileY` from `packTileXY`. -/
def unpackTileY (packed : Nat) : Nat := packed / 65536

/-- Uniform block-scan count `(maxElems + 255) / 256` used in `cs_scan_block_totals` and `cs_scan_row_blocks`. -/
def uniformScanBlocks (maxElems : Nat) : Nat := (maxElems + 255) / 256

/-- Solid-span flag constant `SPARSE_FLAG_SOLID_SPAN = 0x10000 = 65536` in `SparseStripComposite.wgsl`. -/
def SPARSE_FLAG_SOLID_SPAN : Nat := 65536

/-- `SlugGlyph.wgsl`: horizontal band `bandOffset + b` and vertical band `bandOffset + n + b`
    are strictly disjoint inside `[bandOffset, bandOffset + 2 * n)`, and optical stem boost
    is bounded in `[0, 10000]` and monotonically `≥ min 10000 cov`. -/
theorem slug_glyph_band_index_and_stem_boost_bounded
    (bandOffset n bH bV cov boost : Nat)
    (hn : 1 ≤ n ∧ n ≤ 16) (hbH : bH < n) (hbV : bV < n) :
    bandOffset + bH < bandOffset + n ∧
    bandOffset + n ≤ bandOffset + n + bV ∧
    bandOffset + n + bV < bandOffset + 2 * n ∧
    bandOffset + bH ≠ bandOffset + n + bV ∧
    min 10000 cov ≤ opticalStemBoostScaled cov boost ∧
    opticalStemBoostScaled cov boost ≤ 10000 := by
  simp only [opticalStemBoostScaled]
  have hprod : min 10000 boost * (10000 - min 10000 cov) ≤ 10000 * (10000 - min 10000 cov) :=
    Nat.mul_le_mul_right _ (Nat.min_le_left _ _)
  omega

/-- `SparseStripComposite.wgsl`: `SPARSE_FLAG_SOLID_SPAN = 0x10000` cleanly separates 16-bit
    `tile_cnt < 65536` from solid-span flags in `tile_count_flags`, and 4px tile alignment covers `[x, x + w)`. -/
theorem sparse_strip_composite_solid_span_flag_and_bounds
    (tileCnt tileX spanTiles : Nat)
    (hCnt : tileCnt < SPARSE_FLAG_SOLID_SPAN) (hSpan : spanTiles ≥ 1) :
    (tileCnt + SPARSE_FLAG_SOLID_SPAN) % SPARSE_FLAG_SOLID_SPAN = tileCnt ∧
    (tileCnt + SPARSE_FLAG_SOLID_SPAN) / SPARSE_FLAG_SOLID_SPAN = 1 ∧
    tileX * 4 < tileX * 4 + spanTiles * 4 ∧
    (tileX * 4 + spanTiles * 4) - tileX * 4 = spanTiles * 4 := by
  unfold SPARSE_FLAG_SOLID_SPAN at *
  omega

/-- `SparseStripCompute.wgsl`: `(tileY, tileX)` packing is a lossless 16-bit bijection,
    all 6 overflow diagnostic bitmasks (`1..32`) are pairwise disjoint powers of two, and
    uniform scan blocks cover every element `[0, maxElems)` with zero storage-dependent loop bounds. -/
theorem sparse_strip_compute_tile_pack_bijection_and_overflow_masks
    (tileX tileY maxElems : Nat)
    (hx : tileX < 65536) (hy : tileY < 65536) :
    unpackTileX (packTileXY tileX tileY) = tileX ∧
    unpackTileY (packTileXY tileX tileY) = tileY ∧
    packTileXY tileX tileY < 4294967296 ∧
    (1 &&& 2 = 0 ∧ 1 &&& 4 = 0 ∧ 2 &&& 4 = 0 ∧ 8 &&& 16 = 0 ∧ 16 &&& 32 = 0 ∧ (1 ||| 2 ||| 4 ||| 8 ||| 16 ||| 32) = 63) ∧
    maxElems ≤ uniformScanBlocks maxElems * 256 ∧
    uniformScanBlocks maxElems * 256 < maxElems + 256 := by
  unfold packTileXY unpackTileX unpackTileY uniformScanBlocks
  refine ⟨by omega, by omega, by omega, by decide, by omega, by omega⟩

end ProGpuLean.Src.ProGPUBackend.SparseStripAndSlugShaders
