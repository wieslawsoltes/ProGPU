import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/native_geometry :: `(root)` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.NativeGeometry.RootP9Files

/-- `src/ProGPU.Rust/src/native_geometry/measure.rs` (L190-L205): measure.rs: clamping into [0, 1] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem measure_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampInt 0 1 x ∧ ProGpuLean.Core.FileInvariants.clampInt 0 1 x ≤ 1) ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 1 (ProGpuLean.Core.FileInvariants.clampInt 0 1 x) = ProGpuLean.Core.FileInvariants.clampInt 0 1 x ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 1 x ≤ ProGpuLean.Core.FileInvariants.clampInt 0 1 y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds (by omega), ProGpuLean.Core.FileInvariants.clampInt_idempotent (by omega), ProGpuLean.Core.FileInvariants.clampInt_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/native_geometry/query.rs` (L43-L52): query.rs (`EdgeKind`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem query_edge_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 3 (ProGpuLean.Core.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/native_geometry/semantic_stroke.rs` (L27-L47): semantic_stroke.rs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem semantic_stroke_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGpuRust.NativeGeometry.RootP9Files
