/-!
  # ProGpuLean.Src.ProGPU.Scene.Root
-/

namespace ProGpuLean.Scene

/-- Exact binary32 integer range for `PathAtlasPixelMapping` (`|x| ≤ 2^23 = 8388608`). -/
def pathAtlasExactIntLimit : Nat := 8388608

theorem path_atlas_exact_f32_bound : pathAtlasExactIntLimit = 2 ^ 23 := by decide

end ProGpuLean.Scene
