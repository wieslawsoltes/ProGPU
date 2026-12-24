/-!
  # ProGpuLean.Src.ProGPUNative.Browser.Host
-/

namespace ProGpuLean.Src.ProGPUNative.Browser.Host

def clampDpi100 (s : Nat) : Nat := min 400 (max 100 s)

theorem browser_window_host_dpi_clamp_and_reconfig_idem (w h s : Nat) :
    1 ≤ max 1 w ∧ 1 ≤ max 1 h ∧
    100 ≤ clampDpi100 s ∧ clampDpi100 s ≤ 400 ∧
    clampDpi100 (clampDpi100 s) = clampDpi100 s := by
  unfold clampDpi100
  omega

end ProGpuLean.Src.ProGPUNative.Browser.Host
