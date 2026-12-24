/-!
  # ProGpuLean.Src.ProGPURust.Renderer.ImageFilter
-/

namespace ProGpuLean.Src.ProGPURust.Renderer.ImageFilter

def divCeil16 (n : Nat) : Nat := (n + 15) / 16

theorem gaussian_div_ceil_16_workgroups_cover_exact (w h : Nat) :
    w ≤ divCeil16 w * 16 ∧ divCeil16 w * 16 < w + 16 ∧
    h ≤ divCeil16 h * 16 ∧ divCeil16 h * 16 < h + 16 := by
  unfold divCeil16
  omega

end ProGpuLean.Src.ProGPURust.Renderer.ImageFilter
