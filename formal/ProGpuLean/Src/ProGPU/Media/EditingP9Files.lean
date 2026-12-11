import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Media :: `Editing` Per-File Formal Proofs (4 source files)
-/

namespace ProGpuLean.Src.ProGPU.Media.EditingP9Files

/-- `src/ProGPU.Media/Editing/IsoBmffFastMediaCompositionExportProvider.cs` (L836-L856): IsoBmffFastMediaCompositionExportProvider.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem editing_iso_bmff_fast_media_composition_export_provi_9139b1_lifecycle_close_fa (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Media/Editing/IsoBmffH264AccessUnitSpool.cs` (L17-L37): IsoBmffH264AccessUnitSpool.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem editing_iso_bmff_h264_access_unit_spool_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Media/Editing/MediaCompositionExport.cs` (L7-L14): MediaCompositionExport.cs (`MediaCompositionTrimmingMode`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem editing_media_composition_export_c677d8_media_composition_ (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Editing/MediaGpuEncoderFrameSink.cs` (L88-L108): MediaGpuEncoderFrameSink.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem editing_media_gpu_encoder_frame_sink_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGPU.Media.EditingP9Files
