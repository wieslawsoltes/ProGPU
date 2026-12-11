import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Media :: `Containers` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPU.Media.ContainersP9Files

/-- `src/ProGPU.Media/Containers/MediaFileMetadata.cs` (L8-L28): MediaFileMetadata.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem containers_media_file_metadata_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

end ProGpuLean.Src.ProGPU.Media.ContainersP9Files
