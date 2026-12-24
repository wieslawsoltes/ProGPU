/-!
  # ProGpuLean.Src.ProGPURust.Vector.PathBuilder
-/

namespace ProGpuLean.Src.ProGPURust.Vector.PathBuilder

theorem path_builder_copy_points_and_verb_mask_bounds (maximum dstLen srcLen : Nat) :
    let count := min (min maximum dstLen) srcLen
    count ≤ maximum ∧ count ≤ dstLen ∧ count ≤ srcLen ∧
    (1 ||| 2 ||| 4 ||| 8) = 15 ∧ 15 < 16 := by
  dsimp
  omega

end ProGpuLean.Src.ProGPURust.Vector.PathBuilder
