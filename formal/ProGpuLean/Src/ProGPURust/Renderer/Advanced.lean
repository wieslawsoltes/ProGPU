/-!
  # ProGpuLean.Src.ProGPURust.Renderer.Advanced
-/

namespace ProGpuLean.Src.ProGPURust.Renderer.Advanced

theorem scissor_clamped_pixel_bounds_contained (x0 x1 clipX clipW : Nat) :
    let left := max x0 clipX
    let right := min x1 (clipX + clipW)
    let width := right - left
    clipX ≤ left ∧ width ≤ clipW ∧ (left ≤ right → left + width = right ∧ right ≤ clipX + clipW) := by
  dsimp
  omega

end ProGpuLean.Src.ProGPURust.Renderer.Advanced
