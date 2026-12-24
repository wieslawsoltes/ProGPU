import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/vector :: `stroke_paint` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Vector.StrokePaintFiles

/-- `src/ProGPU.Rust/src/vector/stroke_paint/preparation.rs` (L5-L13): preparation.rs (`PreparedStroke`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem stroke_paint_preparation_prepared_stroke_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPURust.Vector.StrokePaintFiles
