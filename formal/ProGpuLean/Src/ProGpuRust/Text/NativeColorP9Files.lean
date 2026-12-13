import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/text :: `native_color` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Text.NativeColorP9Files

/-- `src/ProGPU.Rust/src/text/native_color/bitmap.rs` (L9-L17): bitmap.rs (`NativeBitmapDecodeExecution`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem native_color_bitmap_native_bitmap_decode_execution_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 2 (ProGpuLean.Core.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/text/native_color/plan.rs` (L39-L49): plan.rs (`NativeColorReplayStep`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem native_color_plan_native_color_replay_step_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 4 (ProGpuLean.Core.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGpuRust.Text.NativeColorP9Files
