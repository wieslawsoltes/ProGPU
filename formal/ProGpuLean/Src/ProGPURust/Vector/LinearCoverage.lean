/-!
  # ProGpuLean.Src.ProGPURust.Vector.LinearCoverage
-/

namespace ProGpuLean.Src.ProGPURust.Vector.LinearCoverage

theorem cubic_bezier_deriv_coeffs_exact_endpoints (a b c d : Int) :
    let q := 3 * (-a + 3 * b - 3 * c + d)
    let l := 6 * (a - 2 * b + c)
    let k := 3 * (b - a)
    k = 3 * (b - a) ∧ q + l + k = 3 * (d - c) := by
  dsimp
  omega

end ProGpuLean.Src.ProGPURust.Vector.LinearCoverage
