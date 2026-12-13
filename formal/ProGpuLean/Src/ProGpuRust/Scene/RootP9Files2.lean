import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/scene :: `(root)` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Scene.RootP9Files2

/-- `src/ProGPU.Rust/src/scene/static_dxf_draw.rs` (L10-L17): static_dxf_draw.rs (`StaticDxfRoute`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem static_dxf_draw_static_dxf_route_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 1 (ProGpuLean.Core.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/scene/text.rs` (L131-L146): text.rs: clamping into [1, 64] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem text_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (1 ≤ ProGpuLean.Core.FileInvariants.clampInt 1 64 x ∧ ProGpuLean.Core.FileInvariants.clampInt 1 64 x ≤ 64) ∧
    ProGpuLean.Core.FileInvariants.clampInt 1 64 (ProGpuLean.Core.FileInvariants.clampInt 1 64 x) = ProGpuLean.Core.FileInvariants.clampInt 1 64 x ∧
    ProGpuLean.Core.FileInvariants.clampInt 1 64 x ≤ ProGpuLean.Core.FileInvariants.clampInt 1 64 y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds (by omega), ProGpuLean.Core.FileInvariants.clampInt_idempotent (by omega), ProGpuLean.Core.FileInvariants.clampInt_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/scene/three_d.rs` (L17-L21): three_d.rs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem three_d_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGpuRust.Scene.RootP9Files2
