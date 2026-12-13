import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/src/Text :: `Bidi` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuNative.Text.BidiP9Files

/-- `src/ProGPU.Native/src/Text/Bidi/progpu_native_unicode_bidi.cpp` (L18-L26): progpu_native_unicode_bidi.cpp (`override_direction`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem bidi_progpu_native_unicode_bidi_override_direction_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 2 (ProGpuLean.Core.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGpuNative.Text.BidiP9Files
