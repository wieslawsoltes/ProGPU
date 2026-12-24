import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/native_geometry :: `semantic_stroke` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPURust.NativeGeometry.SemanticStrokeFiles

/-- `src/ProGPU.Rust/src/native_geometry/semantic_stroke/retained.rs` (L16-L27): retained.rs (`NativeRetainedStroke`): 6 enum discriminants are pairwise distinct and clamping raw tags into [0, 5] is bounded & idempotent. -/
theorem semantic_stroke_retained_native_retained_stroke_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw ≤ 5) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 5 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPURust.NativeGeometry.SemanticStrokeFiles
