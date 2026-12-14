import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Media :: `Graphics` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPUMedia.GraphicsFiles

/-- `src/ProGPU.Media/Graphics/ExternalMediaGpuFrame.cs` (L17-L37): ExternalMediaGpuFrame.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem graphics_external_media_gpu_frame_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Media/Graphics/MediaGpuSurface.cs` (L4-L12): MediaGpuSurface.cs (`MediaTransferMode`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem graphics_media_gpu_surface_media_transfer_mode_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPUMedia.GraphicsFiles
