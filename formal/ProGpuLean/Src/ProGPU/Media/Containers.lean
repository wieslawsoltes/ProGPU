/-!
  # ProGpuLean.Src.ProGPU.Media.Containers
-/

namespace ProGpuLean.Media.Containers

theorem isobmff_try_read_box_containment_and_progress (pos parentEnd hdr size : Nat)
    (hrem : 8 ≤ parentEnd - pos) (hhdr : hdr = 8 ∨ hdr = 16)
    (hs1 : hdr ≤ size) (hs2 : size ≤ parentEnd - pos) :
    pos + 8 ≤ pos + hdr ∧ pos + hdr ≤ pos + size ∧ pos + size ≤ parentEnd ∧ pos < pos + size := by
  omega

end ProGpuLean.Media.Containers
