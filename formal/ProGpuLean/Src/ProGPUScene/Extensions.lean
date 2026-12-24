/-!
  # ProGpuLean.Src.ProGPUScene.Extensions
-/

namespace ProGpuLean.Src.ProGPUScene.Extensions

def pooledNextLen (cap : Nat) : Nat := max 1 cap

theorem pooled_removal_buffer_doubling_fits_next (cap count : Nat)
    (hfull : count = pooledNextLen cap) :
    1 ≤ pooledNextLen cap ∧ count + 1 ≤ pooledNextLen cap * 2 := by
  unfold pooledNextLen at *
  omega

end ProGpuLean.Src.ProGPUScene.Extensions
