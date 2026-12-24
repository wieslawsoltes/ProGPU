/-!
  # ProGpuLean.Src.ProGPURust.Text.NativeFontProvider
-/

namespace ProGpuLean.Src.ProGPURust.Text.NativeFontProvider

/-- OT-SVG `<use>` global expansion budget step: decrementing a finite budget `b > 0` strictly
    decreases total remaining expansions, preventing `2^64` binary-DAG exponential blowup. -/
def svgConsumeExpansion (budget : Nat) : Option Nat :=
  match budget with
  | 0 => none
  | b + 1 => some b

theorem svg_use_budget_strict_descent (budget rem : Nat)
    (h : svgConsumeExpansion budget = some rem) :
    rem < budget := by
  cases budget with
  | zero => simp [svgConsumeExpansion] at h
  | succ b =>
    simp [svgConsumeExpansion] at h
    omega

/-- OT-SVG 80/128-bit decimal-to-f32 shift bounds (`native_font_provider/svg/number/extended.rs`):
    whenever `precision ≤ bits ≤ precision + 64`, `shift = bits - precision ∈ [0, 64]`, so
    neither `64 - shift` underflows nor `(shift - 1)` shifts by `≥ 64` when `shift > 0`. -/
theorem svg_extended_decimal_shift_safe (bits precision : Nat)
    (hlo : precision ≤ bits) (hhi : bits ≤ precision + 64) :
    let shift := bits - precision
    shift ≤ 64 ∧ (0 < shift → shift - 1 < 64) := by
  omega

end ProGpuLean.Src.ProGPURust.Text.NativeFontProvider
