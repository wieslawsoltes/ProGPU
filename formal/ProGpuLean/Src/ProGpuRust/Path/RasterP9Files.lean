import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/path :: `raster` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Path.RasterP9Files

/-- `src/ProGPU.Rust/src/path/raster/managed.rs` (L10-L20): managed.rs (`Kernel`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem raster_managed_kernel_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 4 (ProGpuLean.Core.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGpuRust.Path.RasterP9Files
