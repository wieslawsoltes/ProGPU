/-!
  # ProGpuLean.Src.ProGPUWinUI.Shapes
-/

namespace ProGpuLean.Src.ProGPUWinUI.Shapes

theorem shape_stretch_uniform_le_uniform_to_fill (sizeX sizeY thick sx sy : Int) :
    0 ≤ max 0 (sizeX - thick) ∧ 0 ≤ max 0 (sizeY - thick) ∧
    min sx sy ≤ sx ∧ min sx sy ≤ sy ∧ min sx sy ≤ max sx sy := by
  omega

end ProGpuLean.Src.ProGPUWinUI.Shapes
