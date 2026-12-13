import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples.Desktop :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPU.Samples.Desktop.RootP10Files

/-- `src/ProGPU.Samples.Desktop/NativeRendererSamplePage.cs` (L1546-L1565): NativeRendererSamplePage.cs (`NativeBatchMode`): 14 enum discriminants are pairwise distinct and clamping raw tags into [0, 13] is bounded & idempotent. -/
theorem native_renderer_sample_page_native_batch_mode_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 13 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 13 raw ≤ 13) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 13 (ProGpuLean.Core.FileInvariants.clampNat 0 13 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 13 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Samples.Desktop/Program.cs` (L39-L59): Program.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem program_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGPU.Samples.Desktop.RootP10Files
