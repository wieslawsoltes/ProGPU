import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/renderer :: `visual` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Renderer.VisualFiles

/-- `src/ProGPU.Rust/src/renderer/visual/compute.rs` (L142-L157): compute.rs: clamping into [0, 128] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem visual_compute_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 x ≤ 128) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 128 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/renderer/visual/shader.rs` (L123-L138): shader.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem visual_shader_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

end ProGpuLean.Src.ProGPURust.Renderer.VisualFiles
