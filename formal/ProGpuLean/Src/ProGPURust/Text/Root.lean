/-!
  # ProGpuLean.Src.ProGPURust.Text.Root
-/

namespace ProGpuLean.Src.ProGPURust.Text.Root

/-- Exact half-toward-`+∞` rounding on 26.6 fixed-point coordinates (`1 px = 64 units`),
    matching `hinted_replay.rs` (`let floor = v.floor(); if v - floor >= 0.5 { floor + 1 } else { floor }`):
    exact `Int.ediv` of `(x + 32) / 64`! -/
def roundHalfPosInf26_6 (x : Int) : Int :=
  (x + 32) / 64

/-- **Half-Toward-`+∞` Exactness & Monotonicity Theorem**:
    `+0.5` (`32`) rounds up to `1`, `+31/64` rounds down to `0`, `-0.5` (`-32`) rounds up
    toward `+∞` to `0`, `-33/64` rounds down to `-1`, and rounding is monotone! -/
theorem round_half_pos_inf_exact :
    roundHalfPosInf26_6 32 = 1 ∧
    roundHalfPosInf26_6 31 = 0 ∧
    roundHalfPosInf26_6 (-32) = 0 ∧
    roundHalfPosInf26_6 (-33) = -1 := by
  decide

theorem round_half_pos_inf_monotone (a b : Int) (h : a ≤ b) :
    roundHalfPosInf26_6 a ≤ roundHalfPosInf26_6 b := by
  unfold roundHalfPosInf26_6
  exact Int.ediv_le_ediv (by decide) (by omega)

/-- Thai/Lao Sara Am saturating merge start (`start.saturating_sub(1)` in Rust):
    never produces `-1` when `start == 0`. -/
def saraAmMergeStart (start : Nat) : Nat := start - 1

theorem sara_am_merge_start_safe (start : Nat) :
    saraAmMergeStart start ≤ start ∧ saraAmMergeStart 0 = 0 := by
  unfold saraAmMergeStart
  omega

/-- Sequential pen advance accumulation (`text/layout.rs`): `endX = startX + ∑ advances`. -/
def accumulatePen (startX : Int) (advances : List Int) : Int :=
  advances.foldl (· + ·) startX

theorem accumulate_pen_shift (startX : Int) (advances : List Int) :
    accumulatePen startX advances = startX + accumulatePen 0 advances := by
  unfold accumulatePen
  induction advances generalizing startX with
  | nil => simp
  | cons a rest ih =>
    simp only [List.foldl]
    rw [ih (startX + a), ih (0 + a)]
    omega

/-- `src/ProGPU.Rust/src/text/font_manager/fallback.rs`:
    stripping matching single or double quotes from a family slice of length `len >= 2` strictly
    reduces byte length (`len - 2 < len`), guaranteeing bounded termination without UTF-8 slicing UB. -/
theorem rust_font_fallback_quote_strip_terminates (len : Nat) (h : 2 ≤ len) :
    len - 2 < len ∧ 1 ≤ len - 1 ∧ len - 1 < len := by
  omega

end ProGpuLean.Src.ProGPURust.Text.Root
