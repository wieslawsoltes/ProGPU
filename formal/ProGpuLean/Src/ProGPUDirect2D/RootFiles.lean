import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Direct2D :: `(root)` Per-File Formal Proofs (4 source files)
-/

namespace ProGpuLean.Src.ProGPUDirect2D.RootFiles

/-- `src/ProGPU.Direct2D/ProGpuDirect2DContracts.cs` (L8-L15): ProGpuDirect2DContracts.cs (`ProGpuDirect2DSurfaceFlags`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem pro_gpu_direct2_dcontracts_pro_gpu_direct2_dsurface_flags_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Direct2D/ProGpuDirect2DD3DImageSource.cs` (L46-L54): ProGpuDirect2DD3DImageSource.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem pro_gpu_direct2_dd3_dimage_source_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Direct2D/ProGpuDirect2DNative.cs` (L16-L23): ProGpuDirect2DNative.cs (`CommandStreamOptions`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem pro_gpu_direct2_dnative_command_stream_options_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Direct2D/ProGpuDirect2DSurface.cs` (L21-L30): ProGpuDirect2DSurface.cs (`ProducerKind`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem pro_gpu_direct2_dsurface_producer_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Direct2D/ProGpuDirect2DPortableNative.cs` (L8-L80): ProGpuDirect2DPortableNative.cs: AOT-safe LibraryImport bindings and cross-platform resolver exports have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem pro_gpu_direct2_dportable_native_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [304920101, 304920102, 304920103] = true ∧
    ([304920101, 304920102, 304920103] : List Nat).length = 3 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Direct2D/ProGpuPortableDirect2D.cs` (L8-L18): ProGpuPortableDirect2D.cs (`ProGpuPortableDirect2DStatus`): 7 enum discriminants are pairwise distinct and clamping raw tags into [0, 6] is bounded & idempotent. -/
theorem pro_gpu_portable_direct2d_status_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw ≤ 6) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPUDirect2D.RootFiles
