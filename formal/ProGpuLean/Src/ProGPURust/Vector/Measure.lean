/-!
  # ProGpuLean.Src.ProGPURust.Vector.Measure
-/

namespace ProGpuLean.Src.ProGPURust.Vector.Measure

theorem de_casteljau_midpoint_equals_bernstein (p0 p1 p2 p3 : Int) :
    let qMid := (p0 + p1) + (p1 + p2)
    let cMid := ((p0 + p1) + (p1 + p2)) + ((p1 + p2) + (p2 + p3))
    qMid = p0 + 2 * p1 + p2 ∧ cMid = p0 + 3 * p1 + 3 * p2 + p3 := by
  dsimp
  omega

end ProGpuLean.Src.ProGPURust.Vector.Measure
