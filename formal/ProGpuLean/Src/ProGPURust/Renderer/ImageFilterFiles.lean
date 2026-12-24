import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/renderer :: `image_filter` Per-File Formal Proofs (4 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Renderer.ImageFilterFiles

/-- `src/ProGPU.Rust/src/renderer/image_filter/capture.rs` (L131-L146): capture.rs: clamping into [1, 16] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem image_filter_capture_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (1 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 x ≤ 16) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 (ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 16 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/renderer/image_filter/format.rs` (L12-L32): format.rs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem image_filter_format_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Rust/src/renderer/image_filter/preflight.rs` (L5-L20): preflight.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem image_filter_preflight_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Rust/src/renderer/image_filter/source.rs` (L669-L684): source.rs: clamping into [0, 1] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem image_filter_source_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 1 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

end ProGpuLean.Src.ProGPURust.Renderer.ImageFilterFiles
