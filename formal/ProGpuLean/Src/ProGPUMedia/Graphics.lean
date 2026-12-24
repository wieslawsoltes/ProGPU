/-!
  # ProGpuLean.Src.ProGPUMedia.Graphics
-/

namespace ProGpuLean.Src.ProGPUMedia.Graphics

def chroma420 (dim : Nat) : Nat := (dim + 1) / 2

theorem planar_420_chroma_ceil_dim_bounds (w h : Nat) (hw : 1 ≤ w) (hh : 1 ≤ h) :
    w ≤ 2 * chroma420 w ∧ 2 * chroma420 w ≤ w + 1 ∧ 1 ≤ chroma420 w ∧ chroma420 w ≤ w ∧
    h ≤ 2 * chroma420 h ∧ 2 * chroma420 h ≤ h + 1 ∧ 1 ≤ chroma420 h ∧ chroma420 h ≤ h := by
  unfold chroma420
  omega

end ProGpuLean.Src.ProGPUMedia.Graphics
