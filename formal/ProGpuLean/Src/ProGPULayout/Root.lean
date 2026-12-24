/-!
  # ProGpuLean.Src.ProGPULayout.Root
-/

namespace ProGpuLean.Src.ProGPULayout.Root

/-- `GridPanel` safe star allocation guard (`LayoutContainers.cs`): `totalWeight = 0` yields `0` instead of `0/0 = NaN`! -/
def safeStarShare (remaining weight totalWeight : Nat) : Nat :=
  if totalWeight = 0 then 0 else (remaining * weight) / totalWeight

theorem layout_grid_zero_star_safe (remaining weight : Nat) :
    safeStarShare remaining weight 0 = 0 ∧
    (∀ tw, tw > 0 → weight ≤ tw → safeStarShare remaining weight tw ≤ remaining) := by
  refine ⟨rfl, ?_⟩
  intro tw htw hle
  unfold safeStarShare
  simp only [show ¬(tw = 0) by omega, ↓reduceIte]
  have h1 : remaining * weight ≤ remaining * tw := Nat.mul_le_mul_left remaining hle
  exact Nat.div_le_of_le_mul (by rw [Nat.mul_comm tw remaining]; exact h1)

end ProGpuLean.Src.ProGPULayout.Root
