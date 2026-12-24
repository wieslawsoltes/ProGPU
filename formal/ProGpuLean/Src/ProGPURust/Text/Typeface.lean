/-!
  # ProGpuLean.Src.ProGPURust.Text.Typeface
-/

namespace ProGpuLean.Src.ProGPURust.Text.Typeface

def normStylePair (w wd : Nat) : Nat × Nat :=
  if w == 0 && wd == 0 then (400, 5)
  else (min 1000 (max 1 w), min 9 (max 1 wd))

theorem font_style_request_normalized_idempotent (w wd : Nat) :
    let (w', wd') := normStylePair w wd
    1 ≤ w' ∧ w' ≤ 1000 ∧ 1 ≤ wd' ∧ wd' ≤ 9 ∧ normStylePair w' wd' = (w', wd') := by
  unfold normStylePair
  by_cases h0 : w = 0 ∧ wd = 0
  · rcases h0 with ⟨rfl, rfl⟩; decide
  · have hf : (w == 0 && wd == 0) = false := by
      cases w <;> cases wd <;> simp_all
    simp only [hf, Bool.false_eq_true, ↓reduceIte]
    have h1 : 1 ≤ min 1000 (max 1 w) := by omega
    have h2 : min 1000 (max 1 w) ≤ 1000 := by omega
    have h3 : 1 ≤ min 9 (max 1 wd) := by omega
    have h4 : min 9 (max 1 wd) ≤ 9 := by omega
    refine ⟨h1, h2, h3, h4, ?_⟩
    have hne : (min 1000 (max 1 w) == 0 && min 9 (max 1 wd) == 0) = false := by
      have : (min 1000 (max 1 w) == 0) = false := beq_false_of_ne (by omega)
      simp [this]
    simp only [hne, Bool.false_eq_true, ↓reduceIte]
    ext <;> omega

end ProGpuLean.Src.ProGPURust.Text.Typeface
