/-!
  # ProGpuLean.Src.ProGPURust.Text.NativeFontCatalog
-/

namespace ProGpuLean.Src.ProGPURust.Text.NativeFontCatalog

def fontMatchDist (sameSlant : Bool) (w1 w2 wd1 wd2 : Nat) : Nat :=
  (if sameSlant then 0 else 10000) +
  (if wd1 ≤ wd2 then wd2 - wd1 else wd1 - wd2) * 1000 +
  (if w1 ≤ w2 then w2 - w1 else w1 - w2)

theorem font_catalog_lex_distance_zero_iff_exact (sameSlant : Bool) (w1 w2 wd1 wd2 : Nat) :
    fontMatchDist sameSlant w1 w2 wd1 wd2 = 0 ↔ sameSlant = true ∧ wd1 = wd2 ∧ w1 = w2 := by
  unfold fontMatchDist
  cases sameSlant
  · simp only [Bool.false_eq_true, ↓reduceIte, false_and, iff_false]
    omega
  · simp only [↓reduceIte, Nat.zero_add, true_and]
    split <;> split <;> omega

end ProGpuLean.Src.ProGPURust.Text.NativeFontCatalog
