/-!
  # ProGpuLean.Src.ProGPURust.Vector.PathEffect
-/

namespace ProGpuLean.Src.ProGPURust.Vector.PathEffect

theorem lattice_padded_range_encloses_and_span_exact (fl cl pad : Int)
    (_hord : fl ≤ cl) (hpad : 0 ≤ pad) :
    let first := fl - pad
    let last := cl + pad
    first ≤ fl ∧ cl ≤ last ∧ last - first = (cl - fl) + 2 * pad := by
  dsimp
  omega

end ProGpuLean.Src.ProGPURust.Vector.PathEffect
