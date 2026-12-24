/-!
  # ProGpuLean.Src.ProGPUAndroid.Root
-/

namespace ProGpuLean.Src.ProGPUAndroid.Root

-- 1. src/ProGPU.Android (`AndroidScrollDeltaPolicy.cs:L14-36`)
def androidNormDensity (density : Int) : Int := if density ≤ 0 then 1 else density

def androidIsPrecise (dx dy : Int) : Bool := (dx != 0) || (dy != 0)

theorem android_scroll_density_pos_and_precise_iff (d dx dy : Int) :
    0 < androidNormDensity d ∧ (androidIsPrecise dx dy = true ↔ dx ≠ 0 ∨ dy ≠ 0) := by
  unfold androidNormDensity androidIsPrecise
  constructor
  · split <;> omega
  · simp

end ProGpuLean.Src.ProGPUAndroid.Root
