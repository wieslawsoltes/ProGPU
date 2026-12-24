/-!
  # ProGpuLean.Src.ProGPUWinUI.Navigation
-/

namespace ProGpuLean.Src.ProGPUWinUI.Navigation

def navModeCodes : List Nat := [0, 1, 2, 3]
def navCacheModeCodes : List Nat := [0, 1, 2]

theorem navigation_modes_dense_distinct_discriminants :
    navModeCodes.Nodup ∧ navModeCodes.length = 4 ∧
    navCacheModeCodes.Nodup ∧ navCacheModeCodes.length = 3 := by
  decide

end ProGpuLean.Src.ProGPUWinUI.Navigation
