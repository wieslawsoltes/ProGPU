/-!
  # ProGpuLean.Src.ProGPUNative.Text.Interop
-/

namespace ProGpuLean.Src.ProGPUNative.Text.Interop

def rangesOverlap (b1 l1 b2 l2 : Nat) : Bool :=
  if l1 == 0 || l2 == 0 then false
  else decide (b1 < b2 + l2) && decide (b2 < b1 + l1)

theorem owned_output_range_overlaps_symmetric_and_exact (b1 l1 b2 l2 : Nat) :
    rangesOverlap b1 l1 b2 l2 = rangesOverlap b2 l2 b1 l1 ∧
    rangesOverlap b1 0 b2 l2 = false ∧
    (rangesOverlap b1 l1 b2 l2 = true ↔ (0 < l1 ∧ 0 < l2 ∧ b1 < b2 + l2 ∧ b2 < b1 + l1)) := by
  unfold rangesOverlap
  refine ⟨?_, by simp, ?_⟩
  · by_cases h1 : l1 = 0 <;> by_cases h2 : l2 = 0 <;> simp [h1, h2, Bool.and_comm]
  · by_cases h1 : l1 = 0 <;> by_cases h2 : l2 = 0 <;> simp [h1, h2] <;> omega

end ProGpuLean.Src.ProGPUNative.Text.Interop
