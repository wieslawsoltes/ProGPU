import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/picture_archive :: `static_hatch` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.PictureArchive.StaticHatchP9Files

/-- `src/ProGPU.Rust/src/picture_archive/static_hatch/gpu.rs` (L222-L237): gpu.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem static_hatch_gpu_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

end ProGpuLean.Src.ProGpuRust.PictureArchive.StaticHatchP9Files
