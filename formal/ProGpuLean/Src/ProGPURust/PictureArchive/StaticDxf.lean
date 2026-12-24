/-!
  # ProGpuLean.Src.ProGPURust.PictureArchive.StaticDxf
-/

namespace ProGpuLean.Src.ProGPURust.PictureArchive.StaticDxf

def dxfClipInter (x0 w0 x1 w1 : Int) : Int × Int :=
  let lo := max x0 x1
  let hi := min (x0 + w0) (x1 + w1)
  (lo, max 0 (hi - lo))

theorem static_dxf_clip_intersect_nonneg_and_idempotent (x0 w0 x1 w1 : Int)
    (hw0 : 0 ≤ w0) (_hw1 : 0 ≤ w1) :
    let (lx, lw) := dxfClipInter x0 w0 x1 w1
    0 ≤ lw ∧ x0 ≤ lx ∧ x1 ≤ lx ∧
    (0 < lw → lx + lw ≤ x0 + w0 ∧ lx + lw ≤ x1 + w1) ∧
    dxfClipInter x0 w0 x0 w0 = (x0, w0) := by
  unfold dxfClipInter
  refine ⟨by omega, by omega, by omega, by omega, ?_⟩
  ext <;> simp <;> omega

end ProGpuLean.Src.ProGPURust.PictureArchive.StaticDxf
