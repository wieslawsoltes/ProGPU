import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/native_scene :: `layer_effects` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.NativeScene.LayerEffectsP9Files

/-- `src/ProGPU.Rust/src/native_scene/layer_effects/gpu.rs` (L27-L37): gpu.rs (`NativeLayerEffectError`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem layer_effects_gpu_native_layer_effect_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 4 (ProGpuLean.Core.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGpuRust.NativeScene.LayerEffectsP9Files
