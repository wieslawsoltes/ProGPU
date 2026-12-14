/-!
  # ProGpuLean.Src.ProGPUNative.Scene.Builder
-/

namespace ProGpuLean.Src.ProGPUNative.Scene.Builder

def builderTargetCapacity (current size additional maximum : Nat) : Nat :=
  let required := size + additional
  let doubled := if current > maximum / 2 then maximum else current * 2
  max required (max (min 8 maximum) doubled)

theorem scene_builder_geometric_growth_safe (current size additional maximum : Nat)
    (hc : current ≤ maximum) (hs : size ≤ maximum) (ha : additional ≤ maximum - size) :
    size + additional ≤ builderTargetCapacity current size additional maximum ∧
    builderTargetCapacity current size additional maximum ≤ maximum ∧
    current ≤ builderTargetCapacity current size additional maximum := by
  unfold builderTargetCapacity
  dsimp
  split <;> omega

end ProGpuLean.Src.ProGPUNative.Scene.Builder
