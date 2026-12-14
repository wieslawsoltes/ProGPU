/-!
  # ProGpuLean.Src.ProGPURust.PictureArchive.StaticHatch
-/

namespace ProGpuLean.Src.ProGPURust.PictureArchive.StaticHatch

def hatchBindingSizes : List Nat := [192, 256, 32, 48, 32]

theorem static_hatch_5_bindings_align16_sum_560 :
    hatchBindingSizes.length = 5 ∧
    hatchBindingSizes.foldl (· + ·) 0 = 560 ∧
    hatchBindingSizes.all (fun s => 0 < s && s % 16 == 0) = true := by
  decide

end ProGpuLean.Src.ProGPURust.PictureArchive.StaticHatch
