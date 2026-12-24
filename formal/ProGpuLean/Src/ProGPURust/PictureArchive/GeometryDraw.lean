/-!
  # ProGpuLean.Src.ProGPURust.PictureArchive.GeometryDraw
-/

namespace ProGpuLean.Src.ProGPURust.PictureArchive.GeometryDraw

def clampSegCount (raw : Nat) : Nat := min 128 (max 8 raw)

theorem direct_rounded_segment_count_clamped_8_to_128 (raw : Nat) :
    8 ≤ clampSegCount raw ∧ clampSegCount raw ≤ 128 := by
  unfold clampSegCount
  omega

end ProGpuLean.Src.ProGPURust.PictureArchive.GeometryDraw
