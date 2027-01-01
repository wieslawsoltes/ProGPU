/-!
  # ProGpuLean.Src.ProGPUBinaryCompatibility.Root
-/

namespace ProGpuLean.Src.ProGPUBinaryCompatibility.Root

def compatPackedAssets : List String :=
  ["build/ProGPU.BinaryCompatibility.targets", "buildTransitive/ProGPU.BinaryCompatibility.targets",
   "tools/SkiaSharp.dll"]

theorem binary_compat_nuget_suppresses_deps_and_packs_3_assets :
    compatPackedAssets.length = 3 ∧ compatPackedAssets.Nodup ∧
    "tools/Avalonia.Skia.dll" ∉ compatPackedAssets := by
  decide

end ProGpuLean.Src.ProGPUBinaryCompatibility.Root
