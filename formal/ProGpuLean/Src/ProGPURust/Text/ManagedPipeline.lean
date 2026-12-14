/-!
  # ProGpuLean.Src.ProGPURust.Text.ManagedPipeline
-/

namespace ProGpuLean.Src.ProGPURust.Text.ManagedPipeline

def clusterStepOk (forward : Bool) (a b : Nat) : Bool :=
  if a == b then true else decide (a < b) == forward

theorem managed_pipeline_cluster_monotonicity_reverse (a b : Nat) :
    (clusterStepOk true a b = true ↔ a ≤ b) ∧
    (clusterStepOk false a b = true ↔ b ≤ a) ∧
    clusterStepOk true a b = clusterStepOk false b a := by
  unfold clusterStepOk
  refine ⟨?_, ?_, ?_⟩
  · split <;> simp_all <;> omega
  · split <;> simp_all <;> omega
  · by_cases h : a = b
    · subst h; simp
    · have h1 : (a == b) = false := beq_false_of_ne h
      have h2 : (b == a) = false := beq_false_of_ne (Ne.symm h)
      simp only [h1, h2, ↓reduceIte]
      by_cases hlt : a < b
      · have hgt : ¬ (b < a) := by omega
        simp [hlt, hgt]
      · have hgt : b < a := by omega
        simp [hlt, hgt]

end ProGpuLean.Src.ProGPURust.Text.ManagedPipeline
