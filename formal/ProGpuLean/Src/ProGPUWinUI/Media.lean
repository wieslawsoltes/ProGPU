/-!
  # ProGpuLean.Src.ProGPUWinUI.Media
-/

namespace ProGpuLean.Src.ProGPUWinUI.Media

theorem geometry_group_bounds_union_nonneg_and_encloses
    (x1 y1 w1 h1 x2 y2 w2 h2 : Int) (hw1 : 0 ≤ w1) (hh1 : 0 ≤ h1) (hw2 : 0 ≤ w2) (hh2 : 0 ≤ h2) :
    let minX := min x1 x2
    let minY := min y1 y2
    let maxX := max (x1 + w1) (x2 + w2)
    let maxY := max (y1 + h1) (y2 + h2)
    0 ≤ maxX - minX ∧ 0 ≤ maxY - minY ∧
    minX ≤ x1 ∧ x1 + w1 ≤ maxX ∧ minY ≤ y1 ∧ y1 + h1 ≤ maxY ∧
    minX ≤ x2 ∧ x2 + w2 ≤ maxX ∧ minY ≤ y2 ∧ y2 + h2 ≤ maxY := by
  dsimp
  omega

end ProGpuLean.Src.ProGPUWinUI.Media
