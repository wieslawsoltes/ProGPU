import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Media :: `Effects` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUMedia.EffectsFiles

/-- `src/ProGPU.Media/Effects/MediaEffectRegistry.cs` (L4-L11): MediaEffectRegistry.cs (`MediaEffectKind`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem effects_media_effect_registry_media_effect_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPUMedia.EffectsFiles
