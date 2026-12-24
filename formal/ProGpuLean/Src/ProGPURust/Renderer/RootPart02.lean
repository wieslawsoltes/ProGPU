/-!
  # ProGpuLean.Src.ProGPURust.Renderer.RootPart02
-/

namespace ProGpuLean.Src.ProGPURust.Renderer.RootPart02

def rendererBindGroupCount (hasMask hasColor : Bool) : Nat :=
  2 + (if hasMask then 1 else 0) + (if hasColor then 1 else 0)

theorem renderer_pipeline_bind_groups_within_wgpu_4 (hasMask hasColor : Bool) :
    2 ≤ rendererBindGroupCount hasMask hasColor ∧
    rendererBindGroupCount hasMask hasColor ≤ 4 ∧
    96 % 16 = 0 ∧ 288 % 16 = 0 := by
  cases hasMask <;> cases hasColor <;> decide

end ProGpuLean.Src.ProGPURust.Renderer.RootPart02
