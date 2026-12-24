/-!
  # ProGpuLean.Src.ProGPUWindowsMedia.Root
-/

namespace ProGpuLean.Src.ProGPUWindowsMedia.Root

-- 31. src/ProGPU.Windows.Media (`WindowsGpuVideoEffectPlan.cs:L13-52`)
def winMediaIsIdentity (colorIdentity : Bool) (blur : Nat) : Bool :=
  colorIdentity && (blur == 0)

def winMediaHasSpatial (blur : Nat) : Bool := decide (0 < blur)

theorem windows_media_effect_plan_identity_iff (colorId : Bool) (blur : Nat) :
    (winMediaIsIdentity colorId blur = true ↔ colorId = true ∧ blur = 0) ∧
    (winMediaHasSpatial blur = true ↔ 0 < blur) := by
  unfold winMediaIsIdentity winMediaHasSpatial
  simp

end ProGpuLean.Src.ProGPUWindowsMedia.Root
