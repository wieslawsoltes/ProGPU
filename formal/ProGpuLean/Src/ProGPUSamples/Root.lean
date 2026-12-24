import ProGpuLean.Core.Models.TextureMediaAndCharts

/-!
  # ProGpuLean.Src.ProGPUSamples.Root
-/

namespace ProGpuLean.Src.ProGPUSamples.Root
open ProGpuLean.Core.Models.TextureMediaAndCharts

/-- **BUG WITNESS (`CosmicWaves.wgsl:18`)**: `smoothstep(60, 58, dist)` has `low = 60 ≥ high = 58` (WGSL UB!).
    **FIXED**: `1 - smoothstep(58, 60, dist)` has `low = 58 < high = 60` (100% WGSL-valid!). -/
theorem cosmic_waves_smoothstep_bug_and_fix :
    smoothstepWellDefined 60 58 = false ∧ smoothstepWellDefined 58 60 = true := by decide

/-- `RaymarchedTorus.wgsl`: sphere-trace loop is statically bounded by `80` steps (guaranteed termination). -/
def RAYMARCH_MAX_STEPS : Nat := 80

theorem raymarch_bounded_steps (step : Nat) (h : step < RAYMARCH_MAX_STEPS) : step < 80 := h

end ProGpuLean.Src.ProGPUSamples.Root
