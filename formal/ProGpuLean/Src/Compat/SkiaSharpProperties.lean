/-!
  # ProGpuLean.Src.Compat.SkiaSharpProperties
-/

namespace ProGpuLean.Compat.SkiaSharpProperties

theorem skiasharp_rsa1024_public_key_blob_160b :
    12 + (20 + 1024 / 8) = 160 ∧ 160 * 2 = 320 := by
  decide

end ProGpuLean.Compat.SkiaSharpProperties
