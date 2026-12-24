/-!
  # ProGpuLean.Src.ProGPURust.Image.ColorFilter
-/

namespace ProGpuLean.Src.ProGPURust.Image.ColorFilter

def planMaxStepsValid (m : Nat) : Bool := decide (1 ≤ m) && decide (m ≤ 4294967295)
def lerpIdx (a b out : Nat) : Nat := if a == b then a else out

theorem color_filter_plan_dag_step_bounds_and_lerp_idem (m a out : Nat)
    (hm : planMaxStepsValid m = true) :
    1 ≤ m ∧ m ≤ 4294967295 ∧ lerpIdx a a out = a := by
  unfold planMaxStepsValid lerpIdx at *
  simp only [Bool.and_eq_true, decide_eq_true_eq] at hm
  exact ⟨hm.1, hm.2, by simp⟩

end ProGpuLean.Src.ProGPURust.Image.ColorFilter
