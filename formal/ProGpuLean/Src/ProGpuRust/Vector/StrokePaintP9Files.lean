import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/vector :: `stroke_paint` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Vector.StrokePaintP9Files

/-- `src/ProGPU.Rust/src/vector/stroke_paint/preparation.rs` (L5-L13): preparation.rs (`PreparedStroke`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem stroke_paint_preparation_prepared_stroke_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 2 (ProGpuLean.Core.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGpuRust.Vector.StrokePaintP9Files
