/-!
  # ProGpuLean.Src.ProGPUText.Properties
-/

namespace ProGpuLean.Src.ProGPUText.Properties

def textFriends : List String :=
  ["ProGPU.Tests", "ProGPU.Scene", "ProGPU.WinUI", "ProGPU.A.Rendering",
   "UnicodeBidiConformance", "ProGPU.Scene.Native", "ProGPU.Native.Benchmarks"]

theorem text_assembly_internals_visible_to_7_friends :
    textFriends.length = 7 ∧ textFriends.Nodup ∧ ("UnicodeBidiConformance" ∈ textFriends) := by
  decide

end ProGpuLean.Src.ProGPUText.Properties
