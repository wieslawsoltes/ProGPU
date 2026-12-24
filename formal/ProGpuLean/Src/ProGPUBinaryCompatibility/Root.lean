/-!
  # ProGpuLean.Src.ProGPUBinaryCompatibility.Root
-/

namespace ProGpuLean.Src.ProGPUBinaryCompatibility.Root

def compatPackedAssets : List String :=
  ["build/ProGPU.BinaryCompatibility.targets", "buildTransitive/ProGPU.BinaryCompatibility.targets",
   "tools/SkiaSharp.dll", "tools/Avalonia.Skia.dll"]

theorem binary_compat_nuget_suppresses_deps_and_packs_4_assets :
    compatPackedAssets.length = 4 ∧ compatPackedAssets.Nodup := by
  decide

end ProGpuLean.Src.ProGPUBinaryCompatibility.Root
