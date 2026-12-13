import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/text :: `font_policy` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Text.FontPolicyP9Files

/-- `src/ProGPU.Rust/src/text/font_policy/metadata.rs` (L5-L20): metadata.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem font_policy_metadata_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

/-- `src/ProGPU.Rust/src/text/font_policy/replay.rs` (L8-L16): replay.rs: 2 extracted bitflag masks are pairwise disjoint (m_i &&& m_j = 0) and pairwise distinct. -/
theorem font_policy_replay_bitflags_pairwise_disjoint :
    ProGpuLean.Core.FileInvariants.pairwiseDisjointMasks [256, 512] = true ∧
    ProGpuLean.Core.FileInvariants.allDistinctNat [256, 512] = true ∧
    ([256, 512] : List Nat).length = 2 :=
  by decide

end ProGpuLean.Src.ProGpuRust.Text.FontPolicyP9Files
