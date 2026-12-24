/-!
  # ProGpuLean.Src.ProGPURust.NativeGeometry.Measure
-/

namespace ProGpuLean.Src.ProGPURust.NativeGeometry.Measure

def splitCubicGeneric {α : Type} (lerp : α → α → α) (p0 p1 p2 p3 : α) : (α × α × α × α) × (α × α × α × α) :=
  let a := lerp p0 p1
  let b := lerp p1 p2
  let c := lerp p2 p3
  let e := lerp a b
  let f := lerp b c
  let mid := lerp e f
  ((p0, a, e, mid), (mid, f, c, p3))

theorem generic_cubic_split_preserves_endpoints_and_join {α : Type} (lerp : α → α → α) (p0 p1 p2 p3 : α) :
    let (left, right) := splitCubicGeneric lerp p0 p1 p2 p3
    left.1 = p0 ∧ right.2.2.2 = p3 ∧ left.2.2.2 = right.1 := by
  simp [splitCubicGeneric]

end ProGpuLean.Src.ProGPURust.NativeGeometry.Measure
