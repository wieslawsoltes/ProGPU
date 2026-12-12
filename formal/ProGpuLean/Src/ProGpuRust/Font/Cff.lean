/-!
  # ProGpuLean.Src.ProGpuRust.Font.Cff
-/

namespace ProGpuLean.Font.Cff

theorem cff_fdselect_upper_bound_index_safe (ranges low : Nat)
    (_hr : 1 ≤ ranges) (hlo1 : 1 ≤ low) (hlo2 : low ≤ ranges) :
    low - 1 < ranges ∧ (low - 1) + 1 = low := by
  omega

end ProGpuLean.Font.Cff
