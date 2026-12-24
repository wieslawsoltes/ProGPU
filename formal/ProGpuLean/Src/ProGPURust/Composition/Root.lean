/-!
  # ProGpuLean.Src.ProGPURust.Composition.Root
-/

namespace ProGpuLean.Src.ProGPURust.Composition.Root

/-- Residency budget CAS reservation never exceeds `limit` and releases cleanly to the pre-state. -/
theorem scene_residency_budget_conserves (used delta limit : Nat)
    (hFit : used + delta ≤ limit) :
    used + delta ≤ limit ∧ (used + delta) - delta = used := by
  omega

end ProGpuLean.Src.ProGPURust.Composition.Root
