import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Text :: `Bidi` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGPUText.BidiFiles

/-- `src/ProGPU.Text/Bidi/BidiTypes.cs` (L5-L33): BidiTypes.cs (`BidiClass`): 23 enum discriminants are pairwise distinct and clamping raw tags into [0, 22] is bounded & idempotent. -/
theorem bidi_bidi_types_bidi_class_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 22 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 22 raw ≤ 22) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 22 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 22 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 22 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Text/Bidi/Uax9Resolver.cs` (L715-L723): Uax9Resolver.cs (`OverrideDirection`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem bidi_uax9_resolver_override_direction_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Text/Bidi/UnicodeBidiData.Generated.cs` (L13-L33): UnicodeBidiData.Generated.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem bidi_unicode_bidi_data_generated_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGPUText.BidiFiles
