/-!
  # ProGpuLean.Src.ProGPURust.Vector.Region
-/

namespace ProGpuLean.Src.ProGPURust.Vector.Region

theorem region_scanline_simd4_step_bounds_and_progress (x right : Int) (hlt : x < right) :
    let step := min (right - x) 4
    1 ≤ step ∧ step ≤ 4 ∧ x + step ≤ right ∧ right - (x + step) < right - x := by
  dsimp
  omega

end ProGpuLean.Src.ProGPURust.Vector.Region
