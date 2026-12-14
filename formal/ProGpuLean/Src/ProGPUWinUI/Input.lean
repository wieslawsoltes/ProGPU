/-!
  # ProGpuLean.Src.ProGPUWinUI.Input
-/

namespace ProGpuLean.Src.ProGPUWinUI.Input

def decelerate (v amt : Int) : Int :=
  if v ≥ 0 then (if v ≤ amt then 0 else v - amt)
  else (if -v ≤ amt then 0 else v + amt)

theorem gesture_inertia_decelerate_never_overshoots_zero (v amt : Int) (hamt : 0 ≤ amt) :
    decelerate 0 amt = 0 ∧
    (0 ≤ v → 0 ≤ decelerate v amt ∧ decelerate v amt ≤ v) ∧
    (v ≤ 0 → v ≤ decelerate v amt ∧ decelerate v amt ≤ 0) := by
  unfold decelerate
  refine ⟨?_, ?_, ?_⟩
  · have h0 : (0 : Int) ≥ 0 := by omega
    simp [h0, hamt]
  · intro hv; split <;> try split <;> omega
  · intro hv; split <;> try split <;> omega

end ProGpuLean.Src.ProGPUWinUI.Input
