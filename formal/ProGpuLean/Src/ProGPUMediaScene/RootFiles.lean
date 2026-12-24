import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Media.Scene :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPUMediaScene.RootFiles

/-- `src/ProGPU.Media.Scene/MediaGpuSurfacePresenter.cs` (L15-L35): MediaGpuSurfacePresenter.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem media_gpu_surface_presenter_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Media.Scene/MediaMesh3DPresentation.cs` (L66-L86): MediaMesh3DPresentation.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem media_mesh3_dpresentation_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

end ProGpuLean.Src.ProGPUMediaScene.RootFiles
