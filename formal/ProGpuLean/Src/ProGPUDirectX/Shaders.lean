/-!
  # ProGpuLean.Src.ProGPUDirectX.Shaders
-/

namespace ProGpuLean.Src.ProGPUDirectX.Shaders

theorem heatmap_clamped_height_index_in_bounds (w h x y : Nat) (hw : 1 ≤ w) (hh : 1 ≤ h) :
    let cx := min x (w - 1)
    let cy := min y (h - 1)
    cy * w + cx < w * h := by
  dsimp
  have hcx : min x (w - 1) < w := by omega
  have hcy : min y (h - 1) + 1 ≤ h := by omega
  have hmul : (min y (h - 1) + 1) * w ≤ h * w := Nat.mul_le_mul_right w hcy
  have hsucc : (min y (h - 1) + 1) * w = min y (h - 1) * w + w := Nat.succ_mul _ _
  have hcomm : h * w = w * h := Nat.mul_comm h w
  omega

end ProGpuLean.Src.ProGPUDirectX.Shaders
