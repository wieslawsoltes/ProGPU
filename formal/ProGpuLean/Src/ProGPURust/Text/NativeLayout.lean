import ProGpuLean.Core.Models.TextModel
import ProGpuLean.Src.ProGPURust.Text.UnicodePart01

/-!
  # ProGpuLean.Src.ProGPURust.Text.NativeLayout
-/

namespace ProGpuLean.Src.ProGPURust.Text.NativeLayout
open ProGpuLean.Core.Models.TextModel
open ProGpuLean.Src.ProGPURust.Text.UnicodePart01

/-- Exact required glyph capacity for `native_layout_requirements`:
    when trimming is enabled, reserve `+ 1` slot for the synthetic ellipsis glyph
    (`glyph_index = u32::MAX`) so single-oversized-cluster lines never overflow `output.glyphs`. -/
def layoutGlyphCapacity (glyphCount : Nat) (trimmingEnabled : Bool) : Nat :=
  glyphCount + (if trimmingEnabled then 1 else 0)

theorem layout_ellipsis_fits_capacity (glyphCount visibleEnd : Nat)
    (hvis : visibleEnd ≤ glyphCount) :
    visibleEnd + 1 ≤ layoutGlyphCapacity glyphCount true := by
  simp only [layoutGlyphCapacity, ↓reduceIte]
  omega

theorem layout_untrimmed_fits_capacity (glyphCount visibleEnd : Nat)
    (hvis : visibleEnd ≤ glyphCount) :
    visibleEnd ≤ layoutGlyphCapacity glyphCount false := by
  simp only [layoutGlyphCapacity, Bool.false_eq_true, ↓reduceIte]
  omega

structure FlowInterval where
  lo : Int
  hi : Int
  deriving Repr, DecidableEq

/-- Subtract an obstacle `[ox0, ox1]` from a valid flow interval `[lo, hi]`. -/
def subtractObstacle (iv : FlowInterval) (ox0 ox1 : Int) : List FlowInterval :=
  if ox1 ≤ iv.lo || iv.hi ≤ ox0 then [iv]
  else
    let left  := if iv.lo < ox0 then [⟨iv.lo, ox0⟩] else []
    let right := if ox1 < iv.hi then [⟨ox1, iv.hi⟩] else []
    left ++ right

/-- **Exclusion Flow Obstacle Disjointness & Containment Theorem**:
    Every sub-interval produced by `subtractObstacle` is non-empty (`lo < hi`), contained
    inside the original interval `[iv.lo, iv.hi]`, and disjoint from the obstacle `(ox0, ox1)`. -/
theorem flow_obstacle_subtract_valid (iv : FlowInterval) (ox0 ox1 : Int)
    (hiv : iv.lo < iv.hi) (_hox : ox0 ≤ ox1) :
    ∀ sub ∈ subtractObstacle iv ox0 ox1,
      sub.lo < sub.hi ∧ iv.lo ≤ sub.lo ∧ sub.hi ≤ iv.hi ∧ (sub.hi ≤ ox0 ∨ ox1 ≤ sub.lo) := by
  unfold subtractObstacle
  by_cases hdisj : (ox1 ≤ iv.lo || iv.hi ≤ ox0) = true
  · simp only [hdisj, ↓reduceIte, List.mem_singleton]
    intro sub hsub
    subst hsub
    simp only [Bool.or_eq_true, decide_eq_true_eq] at hdisj
    exact ⟨hiv, Int.le_refl _, Int.le_refl _, by omega⟩
  · simp only [hdisj, Bool.false_eq_true, ↓reduceIte]
    intro sub hsub
    rw [List.mem_append] at hsub
    simp only [Bool.or_eq_true, decide_eq_true_eq, not_or] at hdisj
    rcases hdisj with ⟨hno1, hno2⟩
    rcases hsub with hl | hr
    · split at hl
      · simp only [List.mem_singleton] at hl
        subst hl
        dsimp only
        exact ⟨by omega, Int.le_refl _, by omega, Or.inl (Int.le_refl _)⟩
      · simp at hl
    · split at hr
      · simp only [List.mem_singleton] at hr
        subst hr
        dsimp only
        exact ⟨by omega, by omega, Int.le_refl _, Or.inr (Int.le_refl _)⟩
      · simp at hr

/-- Exact positive tab-stop advance to the next multiple of `interval > 0`. -/
def tabAdvance (pos interval : Nat) : Nat :=
  interval - (pos % interval)

/-- **Tab Stop Strict Progress & Grid Alignment Theorem**:
    For every `interval > 0`, `tabAdvance pos interval` is strictly positive (`∈ [1, interval]`),
    `pos + tabAdvance > pos`, and lands on an exact multiple of `interval`. -/
theorem tab_advance_strict_progress_and_aligned (pos interval : Nat) (h : 0 < interval) :
    let adv := tabAdvance pos interval
    0 < adv ∧ adv ≤ interval ∧ pos < pos + adv ∧ (pos + adv) % interval = 0 := by
  unfold tabAdvance
  have hmod : pos % interval < interval := Nat.mod_lt pos h
  refine ⟨by omega, by omega, by omega, ?_⟩
  have hdiv := Nat.div_add_mod pos interval
  have hsum : pos + (interval - pos % interval) = interval * (pos / interval + 1) := by
    rw [Nat.mul_add, Nat.mul_one]
    omega
  rw [hsum, Nat.mul_mod_right]

/-- A tab's advance from `pos` with stops every `interval`, where a position within `slack` before a
    stop counts as standing on that stop: the tab then goes on to the stop after it. -/
def tabAdvanceFromStop (pos interval slack : Nat) : Nat :=
  let distance := interval - (pos % interval)
  if distance ≤ slack then distance + interval else distance

/-- **Tab On A Stop Reaches The Next Stop**: `advance` in `native_layout/scan.rs` treats a line that ends within
    the rounding slack before a tab stop as standing on it. For every `interval > slack`, the tab is wider
    than the slack (never a sliver that fails the progress check), at most one interval plus the slack, and
    ends on an exact multiple of `interval`. -/
theorem tab_advance_near_stop_reaches_next_stop (pos interval slack : Nat)
    (h : 0 < interval) (hslack : slack < interval) :
    slack < tabAdvanceFromStop pos interval slack ∧
    tabAdvanceFromStop pos interval slack ≤ interval + slack ∧
    (pos + tabAdvanceFromStop pos interval slack) % interval = 0 := by
  have hmod : pos % interval < interval := Nat.mod_lt pos h
  have hdiv := Nat.div_add_mod pos interval
  have hstop : (pos + (interval - pos % interval)) % interval = 0 := by
    have hsum : pos + (interval - pos % interval) = interval * (pos / interval + 1) := by
      rw [Nat.mul_add, Nat.mul_one]
      omega
    rw [hsum, Nat.mul_mod_right]
  unfold tabAdvanceFromStop
  by_cases hnear : interval - pos % interval ≤ slack
  · simp only [hnear, ite_true]
    refine ⟨by omega, by omega, ?_⟩
    rw [← Nat.add_assoc, Nat.add_mod_right]
    exact hstop
  · simp only [hnear, ite_false]
    exact ⟨by omega, by omega, hstop⟩

/-- Valid visual-order BiDi level predicate (`0..=126`). -/
def bidiVisualLevelValid (level : Nat) : Bool :=
  level ≤ BIDI_MAX_RESOLVED_LEVEL

/-- Every UAX #9 implicit resolved level from an explicit level `≤ 125` is accepted by
    `bidiVisualLevelValid` (`≤ 126`). -/
theorem bidi_visual_order_accepts_resolved_level (level add : Nat) (h : level ≤ BIDI_MAX_DEPTH) :
    bidiVisualLevelValid (bidiResolveImplicit level add) = true := by
  have hb := (bidi_implicit_no_i8_overflow level add h).1
  unfold bidiVisualLevelValid BIDI_MAX_RESOLVED_LEVEL
  simp [hb]

end ProGpuLean.Src.ProGPURust.Text.NativeLayout
