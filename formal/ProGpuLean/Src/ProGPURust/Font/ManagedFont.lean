/-!
  # ProGpuLean.Src.ProGPURust.Font.ManagedFont
-/

namespace ProGpuLean.Src.ProGPURust.Font.ManagedFont

theorem vorg_table_count_guard_implies_record_in_bounds (len count mid : Nat)
    (hlen : 8 ≤ len) (hcnt : count ≤ (len - 8) / 4) (hmid : mid < count) :
    8 + mid * 4 + 4 ≤ len := by
  omega

end ProGpuLean.Src.ProGPURust.Font.ManagedFont
