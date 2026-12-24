/-!
  # ProGpuLean.Src.ProGPURust.Vector.StrokePaint
-/

namespace ProGpuLean.Src.ProGPURust.Vector.StrokePaint

theorem bezier_ribbon_tessellation_indices_lt_50 (i : Nat) (hi : i < 24) :
    2 * i < 50 ∧ 2 * i + 1 < 50 ∧ 2 * i + 2 < 50 ∧ 2 * i + 3 < 50 := by
  omega

end ProGpuLean.Src.ProGPURust.Vector.StrokePaint
