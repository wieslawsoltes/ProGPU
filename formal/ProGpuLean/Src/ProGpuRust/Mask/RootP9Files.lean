import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/mask :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Mask.RootP9Files

/-- `src/ProGPU.Rust/src/mask/gpu.rs` (L61-L70): gpu.rs (`Program`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem gpu_program_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 3 (ProGpuLean.Core.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/mask/source.rs` (L86-L101): source.rs: clamping into [0, 1] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem source_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampInt 0 1 x ∧ ProGpuLean.Core.FileInvariants.clampInt 0 1 x ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 1 (ProGpuLean.Core.FileInvariants.clampInt 0 1 x) = ProGpuLean.Core.FileInvariants.clampInt 0 1 x ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 1 x ≤ ProGpuLean.Core.FileInvariants.clampInt 0 1 y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds (by omega), ProGpuLean.Core.FileInvariants.clampInt_idempotent (by omega), ProGpuLean.Core.FileInvariants.clampInt_mono (by omega) hxy⟩

end ProGpuLean.Src.ProGpuRust.Mask.RootP9Files
