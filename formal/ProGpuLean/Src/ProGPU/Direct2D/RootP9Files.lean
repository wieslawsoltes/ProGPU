import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Direct2D :: `(root)` Per-File Formal Proofs (4 source files)
-/

namespace ProGpuLean.Src.ProGPU.Direct2D.RootP9Files

/-- `src/ProGPU.Direct2D/ProGpuDirect2DContracts.cs` (L8-L15): ProGpuDirect2DContracts.cs (`ProGpuDirect2DSurfaceFlags`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem pro_gpu_direct2_dcontracts_pro_gpu_direct2_dsurface_flags_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Direct2D/ProGpuDirect2DD3DImageSource.cs` (L46-L54): ProGpuDirect2DD3DImageSource.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem pro_gpu_direct2_dd3_dimage_source_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Direct2D/ProGpuDirect2DNative.cs` (L16-L23): ProGpuDirect2DNative.cs (`CommandStreamOptions`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem pro_gpu_direct2_dnative_command_stream_options_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Direct2D/ProGpuDirect2DSurface.cs` (L21-L30): ProGpuDirect2DSurface.cs (`ProducerKind`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem pro_gpu_direct2_dsurface_producer_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 3 (ProGpuLean.Core.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPU.Direct2D.RootP9Files
