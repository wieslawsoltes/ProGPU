/-!
  # ProGpuLean.Src.ProGPURust.Font.Composite
-/

namespace ProGpuLean.Src.ProGPURust.Font.Composite

def compositePublishOk (pts reqPts segs reqSegs : Nat) : Bool :=
  (pts == reqPts) && (segs == reqSegs)

theorem composite_variation_phantom_capacity_and_topology (pts reqPts segs reqSegs : Nat) :
    pts < pts + 4 ∧
    (compositePublishOk pts reqPts segs reqSegs = true ↔ pts = reqPts ∧ segs = reqSegs) := by
  unfold compositePublishOk
  simp

end ProGpuLean.Src.ProGPURust.Font.Composite
