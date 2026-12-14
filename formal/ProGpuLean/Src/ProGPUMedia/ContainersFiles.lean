import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Media :: `Containers` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUMedia.ContainersFiles

/-- `src/ProGPU.Media/Containers/MediaFileMetadata.cs` (L8-L28): MediaFileMetadata.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem containers_media_file_metadata_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

end ProGpuLean.Src.ProGPUMedia.ContainersFiles
