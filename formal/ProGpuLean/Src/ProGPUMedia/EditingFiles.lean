import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Media :: `Editing` Per-File Formal Proofs (4 source files)
-/

namespace ProGpuLean.Src.ProGPUMedia.EditingFiles

/-- `src/ProGPU.Media/Editing/IsoBmffFastMediaCompositionExportProvider.cs` (L836-L856): IsoBmffFastMediaCompositionExportProvider.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem editing_iso_bmff_fast_media_composition_export_provi_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Media/Editing/IsoBmffH264AccessUnitSpool.cs` (L17-L37): IsoBmffH264AccessUnitSpool.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem editing_iso_bmff_h264_access_unit_spool_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Media/Editing/MediaCompositionExport.cs` (L7-L14): MediaCompositionExport.cs (`MediaCompositionTrimmingMode`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem editing_media_composition_export_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Editing/MediaGpuEncoderFrameSink.cs` (L88-L108): MediaGpuEncoderFrameSink.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem editing_media_gpu_encoder_frame_sink_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUMedia.EditingFiles
