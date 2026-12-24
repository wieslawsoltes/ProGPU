/-!
  # ProGpuLean.Src.ProGPUTextShaping.Root
-/

namespace ProGpuLean.Src.ProGPUTextShaping.Root

-- 27. src/ProGPU.Text.Shaping (`ShapingBuffer.cs:L12-70`)
def shapingGrowCap (cur req maxCap : Nat) : Nat :=
  min maxCap (max req (max 32 (cur * 2)))

theorem text_shaping_buffer_growth_bounded (cur req maxCap : Nat) (hreq : req ≤ maxCap) :
    req ≤ shapingGrowCap cur req maxCap ∧ shapingGrowCap cur req maxCap ≤ maxCap := by
  unfold shapingGrowCap
  omega

end ProGpuLean.Src.ProGPUTextShaping.Root
