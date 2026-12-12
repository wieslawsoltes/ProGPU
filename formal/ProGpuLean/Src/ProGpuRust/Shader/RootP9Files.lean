import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/shader :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Shader.RootP9Files

/-- `src/ProGPU.Rust/src/shader/brush.rs` (L74-L77): brush.rs: clamping into [0, 255] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem brush_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampInt 0 255 x ∧ ProGpuLean.Core.FileInvariants.clampInt 0 255 x ≤ 255) ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 255 (ProGpuLean.Core.FileInvariants.clampInt 0 255 x) = ProGpuLean.Core.FileInvariants.clampInt 0 255 x ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 255 x ≤ ProGpuLean.Core.FileInvariants.clampInt 0 255 y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds (by omega), ProGpuLean.Core.FileInvariants.clampInt_idempotent (by omega), ProGpuLean.Core.FileInvariants.clampInt_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/shader/gpu.rs` (L83-L103): gpu.rs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem gpu_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGpuRust.Shader.RootP9Files
