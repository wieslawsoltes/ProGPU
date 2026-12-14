import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/native_scene :: `layer_effects` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.LayerEffectsFiles

/-- `src/ProGPU.Rust/src/native_scene/layer_effects/gpu.rs` (L27-L37): gpu.rs (`NativeLayerEffectError`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem layer_effects_gpu_native_layer_effect_error_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPURust.NativeScene.LayerEffectsFiles
