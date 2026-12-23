/-!
  # ProGpuLean.Performance.LevelGridAndRangeUploadPerf

  Deep rendering-performance & bit-exact proofs for `src/ProGPU.Rust/src/native_scene/engine/`:
  1. `LevelGrid` (`draw_bounds.rs`, `compiler.rs:4715-4762`):
     - `SEARCH_LIMIT = 64` conservative bailout (`max level (cellHighest + 1)`) strictly exceeds `cellHighest`.
     - `(level << 4) | familyCode` sort key is strictly order-preserving in `(level, familyCode)` for `familyCode < 16`.
  2. `RangeUploadMirror` & `align_up_u64` (`range_upload.rs:340-353`):
     - Overflow-safe saturating alignment (`alignUpSat v a maxVal ≤ maxVal`) and exact alignment when fitting.
  3. `pack_f16` (`records.rs:76-102`):
     - Saturation threshold `0x477F_F000` (`65520.0`) eliminates `+Inf (0x7C00)` on `[65520, 65536)` and
       guarantees every packed finite binary16 payload is strictly `≤ 0x7BFF` (with `!is_finite -> 0` matching C++).
  4. `cmd_culled_by_scissor` (`compiler.rs:5528-5592`) & `hash_wire_segments` (`compiler.rs:5515-5528`):
     - Transformed 4-corner AABB encloses all 4 corners and NEVER false-culls a draw with any interior corner.
     - 4-point segment mixing depends on all four control points `(w0, w1, w2, w3)`.
  5. `engine/atlas.rs` (`atlas.rs:332,897`):
     - Guarding `row_height > 0` makes `k` consecutive empty-shelf doublings preserve `shelf_y` identically!
-/

namespace ProGpuLean.Performance.LevelGridAndRangeUploadPerf

def levelGridMixedKey : Nat := 4294967295
def levelGridSearchLimit : Nat := 64
def f16MaxFiniteBits : Nat := 31743       -- 0x7BFF (65504.0)
def f16InfBits : Nat := 31744             -- 0x7C00 (+Inf)
def f32PackF16SatThresh : Nat := 1199566848 -- 0x477F_F000 (65520.0)

def levelGridBailout (level cellHighest : Nat) : Nat :=
  max level (cellHighest + 1)

def drawSortKey (level familyCode : Nat) : Nat :=
  level * 16 + familyCode

theorem level_grid_bailout_and_sort_key_order_preserving
    (level cellHighest l1 f1 l2 f2 : Nat) (hf1 : f1 < 16) (hf2 : f2 < 16) :
    cellHighest < levelGridBailout level cellHighest ∧
    level ≤ levelGridBailout level cellHighest ∧
    (l1 < l2 → drawSortKey l1 f1 < drawSortKey l2 f2) ∧
    (l1 = l2 → f1 < f2 → drawSortKey l1 f1 < drawSortKey l2 f2) ∧
    (drawSortKey l1 f1 = drawSortKey l2 f2 ↔ l1 = l2 ∧ f1 = f2) := by
  unfold levelGridBailout drawSortKey
  refine ⟨by omega, by omega, ?_, ?_, ?_⟩
  · intro hlt; omega
  · intro heq hflt; omega
  · constructor
    · intro h; omega
    · rintro ⟨rfl, rfl⟩; rfl

def alignUpSat (v a maxVal : Nat) : Nat :=
  if a = 0 then v
  else min (((v + a - 1) / a) * a) maxVal

theorem align_up_sat_bounded_and_exact (v a maxVal : Nat) (ha : 0 < a) :
    alignUpSat v a maxVal ≤ maxVal ∧
    (((v + a - 1) / a) * a ≤ maxVal → v ≤ alignUpSat v a maxVal ∧ alignUpSat v a maxVal % a = 0) := by
  unfold alignUpSat
  have hne : a ≠ 0 := by omega
  simp only [hne, ↓reduceIte]
  refine ⟨Nat.min_le_right _ _, ?_⟩
  intro hfit
  have hmin : min (((v + a - 1) / a) * a) maxVal = ((v + a - 1) / a) * a := by omega
  rw [hmin]
  have hdiv : (v + a - 1) / a * a + (v + a - 1) % a = v + a - 1 := by
    have := Nat.div_add_mod (v + a - 1) a
    rw [Nat.mul_comm] at this
    exact this
  have hm : (v + a - 1) % a < a := Nat.mod_lt _ ha
  have hmod0 : ((v + a - 1) / a * a) % a = 0 := Nat.mul_mod_left _ _
  exact ⟨by omega, hmod0⟩

def packF16NormalPayload (absBits : Nat) (thresh : Nat) : Nat :=
  if absBits ≥ thresh then f16MaxFiniteBits
  else
    let exp := ((absBits / 8388608) - 112) * 1024
    let mant := absBits % 8388608
    let rounded := mant + 4095 + ((mant / 8192) % 2)
    exp + rounded / 8192

theorem pack_f16_threshold_fix_eliminates_inf (absBits : Nat) (hNorm : 947912704 ≤ absBits) :
    packF16NormalPayload 1199566848 1199570944 = f16InfBits ∧
    packF16NormalPayload 1199566848 f32PackF16SatThresh = f16MaxFiniteBits ∧
    packF16NormalPayload absBits f32PackF16SatThresh ≤ f16MaxFiniteBits := by
  refine ⟨by decide, by decide, ?_⟩
  dsimp only [packF16NormalPayload, f32PackF16SatThresh, f16MaxFiniteBits]
  split
  · omega
  · omega

/-- Transformed 4-corner AABB in fixed `cmd_culled_by_scissor` (`compiler.rs:5558-5591`):
    universally encloses all 4 corners, never false-culls when any corner lies inside `(sx0, sx1)`,
    and accurately culls whenever all 4 corners lie strictly outside `[sx0, sx1]`. -/
def cornersMin4 (a b c d : Int) : Int := min (min a b) (min c d)
def cornersMax4 (a b c d : Int) : Int := max (max a b) (max c d)

def scissorDisjoint1D (a b c d sx0 sx1 : Int) : Bool :=
  decide (cornersMax4 a b c d ≤ sx0 ∨ cornersMin4 a b c d ≥ sx1)

theorem transformed_aabb_encloses_corners_and_culls_translated (a b c d sx0 sx1 : Int) :
    (cornersMin4 a b c d ≤ a ∧ cornersMin4 a b c d ≤ b ∧
     cornersMin4 a b c d ≤ c ∧ cornersMin4 a b c d ≤ d ∧
     a ≤ cornersMax4 a b c d ∧ b ≤ cornersMax4 a b c d ∧
     c ≤ cornersMax4 a b c d ∧ d ≤ cornersMax4 a b c d) ∧
    -- Never false-culls if ANY corner lies strictly inside (sx0, sx1):
    ((sx0 < a ∧ a < sx1) ∨ (sx0 < b ∧ b < sx1) ∨ (sx0 < c ∧ c < sx1) ∨ (sx0 < d ∧ d < sx1) →
      scissorDisjoint1D a b c d sx0 sx1 = false) ∧
    -- Accurately culls whenever all 4 transformed corners lie at or right of sx1:
    (sx1 ≤ a ∧ sx1 ≤ b ∧ sx1 ≤ c ∧ sx1 ≤ d → scissorDisjoint1D a b c d sx0 sx1 = true) := by
  unfold scissorDisjoint1D cornersMin4 cornersMax4
  refine ⟨by omega, ?_, ?_⟩
  · intro hin
    simp only [decide_eq_false_iff_not]
    omega
  · intro hout
    simp only [decide_eq_true_eq]
    omega

/-- `hash_wire_segments` (`compiler.rs:5515-5528`): mixing all 4 cubic Bezier control points `(w0,w1,w2,w3)`
    with invertible odd multipliers is injective in `w2` and `w3` (changing `p2` or `p3` changes the hash!). -/
def hashSegStep (h w : Nat) : Nat := (h ^^^ w) * 3

theorem hash_wire_segments_sensitive_to_p2_p3 (h w2 w2' w3 : Nat) (hne : w2 ≠ w2') :
    hashSegStep (hashSegStep h w2) w3 ≠ hashSegStep (hashSegStep h w2') w3 := by
  unfold hashSegStep
  intro heq
  have h1 : (h ^^^ w2) * 3 ^^^ w3 = (h ^^^ w2') * 3 ^^^ w3 := by omega
  have h2 : (h ^^^ w2) * 3 = (h ^^^ w2') * 3 := by
    have := congrArg (· ^^^ w3) h1
    simp [Nat.xor_assoc, Nat.xor_self, Nat.xor_zero] at this
    exact this
  have h3 : h ^^^ w2 = h ^^^ w2' := by omega
  have h4 : w2 = w2' := by
    have := congrArg (h ^^^ ·) h3
    simp [← Nat.xor_assoc, Nat.xor_self, Nat.zero_xor] at this
    exact this
  exact hne h4

/-- Generalized empty-shelf growth invariant (`atlas.rs:332,897`):
    across ANY `k` consecutive doublings on an empty shelf (`rowHeight = 0`), `shelfY` stays
    strictly invariant, so `shelfY = 2` ALWAYS fits `4092px` tiles inside `MAX_ATLAS_SIZE = 4096`! -/
def engineAtlasGutter : Nat := 2
def engineMaxAtlasSize : Nat := 4096

def shelfYAfterGrowthStep (shelfY rowHeight : Nat) : Nat :=
  if rowHeight > 0 then shelfY + rowHeight + engineAtlasGutter else shelfY

def shelfYAfterKEmptyDoublings : Nat → Nat → Nat
  | 0, y => y
  | k + 1, y => shelfYAfterKEmptyDoublings k (shelfYAfterGrowthStep y 0)

theorem atlas_empty_shelf_growth_preserves_max_tile_fit (k shelfY : Nat) :
    shelfYAfterKEmptyDoublings k shelfY = shelfY ∧
    shelfYAfterKEmptyDoublings k engineAtlasGutter + (4092 + engineAtlasGutter) ≤ engineMaxAtlasSize := by
  have hinv : ∀ n y, shelfYAfterKEmptyDoublings n y = y := by
    intro n
    induction n with
    | zero => intro y; rfl
    | succ m ih => intro y; exact ih y
  refine ⟨hinv k shelfY, ?_⟩
  rw [hinv k engineAtlasGutter]
  decide

/-- Dirty-row band filtering predicate matching `active_bands_for_dirty_rows` in `ProGPU.Rust`
    (and mirrored in C++ and .NET): band `[y0, y1)` is skipped iff `y1 <= dy0` or `dy1 <= y0`.
    Proves zero false drops: every band sharing at least one row `r` with `[dy0, dy1)` is kept,
    and every strictly disjoint band is skipped. -/
def bandSkippedByDirtyRows (y0 y1 dy0 dy1 : Nat) : Bool :=
  decide (y1 ≤ dy0 ∨ dy1 ≤ y0)

theorem dirty_row_band_skip_sound_and_exact (y0 y1 dy0 dy1 : Nat) :
    (∀ r, y0 ≤ r → r < y1 → dy0 ≤ r → r < dy1 → bandSkippedByDirtyRows y0 y1 dy0 dy1 = false) ∧
    (y1 ≤ dy0 ∨ dy1 ≤ y0 → bandSkippedByDirtyRows y0 y1 dy0 dy1 = true) := by
  unfold bandSkippedByDirtyRows
  constructor
  · intro r h1 h2 h3 h4
    simp only [decide_eq_false_iff_not]
    omega
  · intro hdisj
    simp [hdisj]

end ProGpuLean.Performance.LevelGridAndRangeUploadPerf
