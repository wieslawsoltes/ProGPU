/-!
  # ProGpuLean.Src.ProGPURust.Text.NativeColor
-/

namespace ProGpuLean.Src.ProGPURust.Text.NativeColor

def colorCacheNextLen (len : Nat) : Nat := (if len ≥ 4096 then 0 else len) + 1
def colorPhase128 (q : Nat) : Nat := if q ≥ 128 then 0 else q

theorem color_path_cache_cap_4096_and_phase_128 (len q : Nat) :
    colorCacheNextLen len ≤ 4096 ∧ colorPhase128 q < 128 := by
  unfold colorCacheNextLen colorPhase128
  constructor <;> split <;> omega

end ProGpuLean.Src.ProGPURust.Text.NativeColor
