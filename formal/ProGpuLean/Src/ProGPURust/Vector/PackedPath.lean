/-!
  # ProGpuLean.Src.ProGPURust.Vector.PackedPath
-/

namespace ProGpuLean.Src.ProGPURust.Vector.PackedPath

theorem packed_path_reduced_cubic_deriv_identity (v0 v1 v2 v3 : Int) :
    let a := -v0 + 3 * v1 - 3 * v2 + v3
    let b := 2 * (v0 - 2 * v1 + v2)
    let c := v1 - v0
    a + b + c = v3 - v2 := by
  dsimp
  omega

end ProGpuLean.Src.ProGPURust.Vector.PackedPath
