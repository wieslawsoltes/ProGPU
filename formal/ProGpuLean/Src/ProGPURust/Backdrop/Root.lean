/-!
  # ProGpuLean.Src.ProGPURust.Backdrop.Root
-/

namespace ProGpuLean.Src.ProGPURust.Backdrop.Root

-- 9. src/ProGPU.Rust/src/backdrop (`vertices.rs:L41-58`)
def backdropSafeExtent (v : Nat) : Nat := max 1 v

theorem rust_backdrop_extent_positive_and_subrect_in_unit (imgW x w : Nat)
    (hx : x + w ≤ backdropSafeExtent imgW) (hw : 0 < w) :
    1 ≤ backdropSafeExtent imgW ∧ x < x + w ∧ x + w ≤ backdropSafeExtent imgW := by
  unfold backdropSafeExtent at *
  omega

end ProGpuLean.Src.ProGPURust.Backdrop.Root
