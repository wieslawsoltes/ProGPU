/-!
  # ProGpuLean.Src.ProGPURust.Text.NativeAtlas
-/

namespace ProGpuLean.Src.ProGPURust.Text.NativeAtlas

def normQuarterPhase (integer : Int) (rounded : Nat) : Int × Nat :=
  if rounded == 4 then (integer + 1, 0) else (integer, rounded)

theorem quarter_pixel_phase_carry_conserves_pos (integer : Int) (rounded : Nat) (hr : rounded ≤ 4) :
    let (i', p') := normQuarterPhase integer rounded
    p' < 4 ∧ 4 * i' + (p' : Int) = 4 * integer + (rounded : Int) := by
  unfold normQuarterPhase
  by_cases h4 : rounded = 4
  · subst h4; simp; omega
  · have hf : (rounded == 4) = false := beq_false_of_ne h4
    simp only [hf, Bool.false_eq_true, ↓reduceIte]
    exact ⟨by omega, trivial⟩

end ProGpuLean.Src.ProGPURust.Text.NativeAtlas
