/-!
  # ProGpuLean.Src.ProGPUWinUI.Composition
-/

namespace ProGpuLean.Src.ProGPUWinUI.Composition

theorem inset_clip_bounds_nonneg_and_inside_visual (w h l t r b : Int)
    (_hl : 0 ≤ l) (_ht : 0 ≤ t) (hr : 0 ≤ r) (hb : 0 ≤ b) (hlr : l + r ≤ w) (htb : t + b ≤ h) :
    let cw := max 0 (w - l - r)
    let ch := max 0 (h - t - b)
    0 ≤ cw ∧ 0 ≤ ch ∧ l + cw ≤ w ∧ t + ch ≤ h := by
  dsimp
  omega

end ProGpuLean.Src.ProGPUWinUI.Composition
