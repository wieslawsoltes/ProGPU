import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/font :: `layout` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Font.LayoutP9Files2

/-- `src/ProGPU.Rust/src/font/layout/table.rs` (L94-L109): table.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem layout_table_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

end ProGpuLean.Src.ProGpuRust.Font.LayoutP9Files2
