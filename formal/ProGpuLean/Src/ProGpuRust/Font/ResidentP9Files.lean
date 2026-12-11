import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/font :: `resident` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Font.ResidentP9Files

/-- `src/ProGPU.Rust/src/font/resident/source.rs` (L10-L17): source.rs (`Source`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem resident_source_source_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGpuRust.Font.ResidentP9Files
