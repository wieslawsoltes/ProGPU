/-!
  # ProGpuLean.Src.ProGPUFontsInter.Root
-/

namespace ProGpuLean.Src.ProGPUFontsInter.Root

-- 12. src/ProGPU.Fonts.Inter (`InterFontFamily.cs:L108-126`)
def interWeightNorm (w : Int) : Int := max 1 (min 1000 w)

def interFaceDistance (candW reqW : Int) (slantMatch : Bool) : Nat :=
  Int.natAbs (candW - interWeightNorm reqW) + if slantMatch then 0 else 10000

theorem fonts_inter_slant_match_strictly_dominates_weight
    (wMatch wMismatch reqW : Int)
    (h1 : 100 ≤ wMatch ∧ wMatch ≤ 900)
    (h2 : 100 ≤ wMismatch ∧ wMismatch ≤ 900) :
    interFaceDistance wMatch reqW true < interFaceDistance wMismatch reqW false := by
  unfold interFaceDistance interWeightNorm
  simp only [Bool.false_eq_true, ↓reduceIte, Nat.add_zero]
  omega

end ProGpuLean.Src.ProGPUFontsInter.Root
