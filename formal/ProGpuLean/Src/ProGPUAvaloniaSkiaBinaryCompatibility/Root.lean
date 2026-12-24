/-!
  # ProGpuLean.Src.ProGPUAvaloniaSkiaBinaryCompatibility.Root
-/

namespace ProGpuLean.Src.ProGPUAvaloniaSkiaBinaryCompatibility.Root

-- 8. src/ProGPU.Avalonia.Skia.BinaryCompatibility (`TypeForwards.cs:L3-5`)
def skiaLeaseForwards : List String := [
  "Avalonia.Skia.ISkiaSharpApiLeaseFeature",
  "Avalonia.Skia.ISkiaSharpApiLease",
  "Avalonia.Skia.ISkiaSharpPlatformGraphicsApiLease"
]

theorem avalonia_skia_compat_forwards_complete_and_unique :
    skiaLeaseForwards.length = 3 ∧ skiaLeaseForwards.Pairwise (· ≠ ·) := by
  decide

end ProGpuLean.Src.ProGPUAvaloniaSkiaBinaryCompatibility.Root
