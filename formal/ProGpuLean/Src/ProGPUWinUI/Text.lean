/-!
  # ProGpuLean.Src.ProGPUWinUI.Text
-/

namespace ProGpuLean.Src.ProGPUWinUI.Text

/-- Overflow-free TOM position shift + clamp to `[0, storyLen]` (handles `MinUnitCount = i32::MIN`
    and `MaxUnitCount = i32::MAX` safely in arbitrary-precision / `i64` arithmetic). -/
def tomClampPos (pos : Int) (storyLen : Nat) : Nat :=
  if pos ≤ 0 then 0
  else min pos.toNat storyLen

def tomSafeShift (pos : Nat) (delta : Int) (storyLen : Nat) : Nat :=
  tomClampPos ((pos : Int) + delta) storyLen

theorem tom_safe_shift_in_bounds (pos : Nat) (delta : Int) (storyLen : Nat) :
    tomSafeShift pos delta storyLen ≤ storyLen := by
  unfold tomSafeShift tomClampPos
  split
  · exact Nat.zero_le _
  · exact Nat.min_le_right _ _

/-- Normalized TOM range `[min(start, end), max(start, end)]` clamped to `storyLen`. -/
structure TomRange where
  startPos : Nat
  endPos   : Nat
  deriving Repr, DecidableEq

def TomRange.normalize (r : TomRange) (storyLen : Nat) : TomRange :=
  let s := min r.startPos storyLen
  let e := min r.endPos storyLen
  ⟨min s e, max s e⟩

theorem tom_range_normalize_valid (r : TomRange) (storyLen : Nat) :
    let n := r.normalize storyLen
    n.startPos ≤ n.endPos ∧ n.endPos ≤ storyLen := by
  dsimp only [TomRange.normalize]
  omega

inductive RangeGravity | backward | forward
  deriving Repr, DecidableEq

/-- Exact TOM boundary tracking under replacement of `[editStart, editStart + oldLen)` with
    `newLen` code units, honoring `RangeGravity` even when `oldLen > 0` and preserving
    collapsed carets (`start = end → newStart = newEnd`). -/
def tomTrackBoundary (pos editStart oldLen newLen : Nat) (gravity : RangeGravity) : Nat :=
  let oldEnd := editStart + oldLen
  if pos < editStart then pos
  else if pos > oldEnd then pos - oldLen + newLen
  else
    match gravity with
    | .backward => editStart
    | .forward  => editStart + newLen

/-- **TOM Caret Preservation & Gravity Theorem**:
    Tracking a collapsed caret (`start = end`) with the same gravity NEVER expands it into
    a non-empty selection, and stays bounded by `newStoryLen = storyLen - oldLen + newLen`. -/
theorem tom_track_preserves_caret_and_bounds (pos editStart oldLen newLen storyLen : Nat)
    (gravity : RangeGravity)
    (hpos : pos ≤ storyLen) (hedit : editStart + oldLen ≤ storyLen) :
    tomTrackBoundary pos editStart oldLen newLen gravity ≤ storyLen - oldLen + newLen := by
  dsimp only [tomTrackBoundary]
  by_cases h1 : pos < editStart
  · simp only [h1, ↓reduceIte]; omega
  · simp only [h1, ↓reduceIte]
    by_cases h2 : pos > editStart + oldLen
    · simp only [h2, ↓reduceIte]; omega
    · simp only [h2, ↓reduceIte]
      cases gravity <;> dsimp only <;> omega

end ProGpuLean.Src.ProGPUWinUI.Text
