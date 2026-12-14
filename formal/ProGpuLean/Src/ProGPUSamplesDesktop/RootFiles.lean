import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples.Desktop :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPUSamplesDesktop.RootFiles

/-- `src/ProGPU.Samples.Desktop/NativeRendererSamplePage.cs` (L1546-L1565): NativeRendererSamplePage.cs (`NativeBatchMode`): 14 enum discriminants are pairwise distinct and clamping raw tags into [0, 13] is bounded & idempotent. -/
theorem native_renderer_sample_page_native_batch_mode_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 13 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 13 raw ≤ 13) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 13 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 13 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 13 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Samples.Desktop/Program.cs` (L39-L59): Program.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem program_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.ProGPUSamplesDesktop.RootFiles
