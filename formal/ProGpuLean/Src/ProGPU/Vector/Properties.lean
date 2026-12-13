/-!
  # ProGpuLean.Src.ProGPU.Vector.Properties
-/

namespace ProGpuLean.ManagedVector.Properties

def vectorFriends : List String := ["ProGPU.Scene", "SkiaSharp", "ProGPU.Scene.Native"]

theorem vector_assembly_internals_visible_to_3_friends :
    vectorFriends.length = 3 ∧ vectorFriends.Nodup ∧ ("ProGPU.Scene.Native" ∈ vectorFriends) := by
  decide

end ProGpuLean.ManagedVector.Properties
