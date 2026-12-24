/-!
  # ProGpuLean.Src.ProGPUIOS.Root
-/

namespace ProGpuLean.Src.ProGPUIOS.Root

-- 32. src/ProGPU.iOS (`IosIndirectScrollPolicy.cs:L9-21`)
def iosNormScroll (val : Int) (precise : Bool) : Int :=
  if precise || val == 0 then val else if val > 0 then 1 else -1

theorem ios_scroll_norm_unit_when_imprecise (val : Int) (hne : val ≠ 0) :
    Int.natAbs (iosNormScroll val false) = 1 ∧
    iosNormScroll val true = val := by
  unfold iosNormScroll
  have hbeq : (val == 0) = false := beq_false_of_ne hne
  simp only [Bool.false_or, hbeq, Bool.false_eq_true, ↓reduceIte, Bool.true_or]
  constructor
  · split <;> decide
  · trivial

end ProGpuLean.Src.ProGPUIOS.Root
