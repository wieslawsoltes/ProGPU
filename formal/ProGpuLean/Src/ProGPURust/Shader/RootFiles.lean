import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/shader :: `(root)` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Shader.RootFiles

/-- `src/ProGPU.Rust/src/shader/brush.rs` (L74-L77): brush.rs: clamping into [0, 255] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem brush_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ 255) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/shader/gpu.rs` (L83-L103): gpu.rs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem gpu_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGPURust.Shader.RootFiles
