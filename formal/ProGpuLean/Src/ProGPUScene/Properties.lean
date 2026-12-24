/-!
  # ProGpuLean.Src.ProGPUScene.Properties
-/

namespace ProGpuLean.Src.ProGPUScene.Properties

def sceneFriends : List String :=
  ["ProGPU.Tests", "SkiaSharp", "ProGPU.Scene.Native", "System.Drawing.Common"]

theorem scene_assembly_internals_visible_to_whitelist :
    sceneFriends.length = 4 ∧
    sceneFriends.Nodup ∧
    ("ProGPU.Scene.Native" ∈ sceneFriends) := by
  decide

end ProGpuLean.Src.ProGPUScene.Properties
