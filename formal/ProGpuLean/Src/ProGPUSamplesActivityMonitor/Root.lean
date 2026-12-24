/-!
  # ProGpuLean.Src.ProGPUSamplesActivityMonitor.Root
-/

namespace ProGpuLean.Src.ProGPUSamplesActivityMonitor.Root

-- 19. src/ProGPU.Samples.ActivityMonitor (`ActivityMetricFormatter.cs:L7-20`)
def siDecimals (suffix val : Nat) : Nat :=
  if suffix == 0 then 0 else if val ≥ 100 then 0 else if val ≥ 10 then 1 else 2

theorem activity_monitor_si_decimals_bounded (suffix val : Nat) :
    siDecimals suffix val ≤ 2 := by
  unfold siDecimals
  split
  · omega
  · split
    · omega
    · split <;> omega

end ProGpuLean.Src.ProGPUSamplesActivityMonitor.Root
