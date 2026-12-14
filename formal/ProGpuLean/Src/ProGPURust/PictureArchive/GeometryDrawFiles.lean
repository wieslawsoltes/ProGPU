import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/picture_archive :: `geometry_draw` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPURust.PictureArchive.GeometryDrawFiles

/-- `src/ProGPU.Rust/src/picture_archive/geometry_draw/spline.rs` (L78-L93): spline.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem geometry_draw_spline_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

end ProGpuLean.Src.ProGPURust.PictureArchive.GeometryDrawFiles
