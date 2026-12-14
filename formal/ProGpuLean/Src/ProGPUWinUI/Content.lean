/-!
  # ProGpuLean.Src.ProGPUWinUI.Content
-/

namespace ProGpuLean.Src.ProGPUWinUI.Content

theorem content_transform_bounds_encloses_all_4_corners (x0 x1 x2 x3 : Int) :
    let lo := min (min x0 x1) (min x2 x3)
    let hi := max (max x0 x1) (max x2 x3)
    0 ≤ hi - lo ∧ lo ≤ x0 ∧ x0 ≤ hi ∧ lo ≤ x1 ∧ x1 ≤ hi ∧ lo ≤ x2 ∧ x2 ≤ hi ∧ lo ≤ x3 ∧ x3 ≤ hi := by
  dsimp
  omega

end ProGpuLean.Src.ProGPUWinUI.Content
