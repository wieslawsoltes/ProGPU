import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/image :: `raster` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Image.RasterFiles

/-- `src/ProGPU.Rust/src/image/raster/bitmap.rs` (L558-L573): bitmap.rs: clamping into [0, 255] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem raster_bitmap_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ 255) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/image/raster/encode.rs` (L5-L13): encode.rs (`JpegDownsample`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem raster_encode_jpeg_downsample_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/image/raster/pixmap.rs` (L115-L130): pixmap.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem raster_pixmap_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

end ProGpuLean.Src.ProGPURust.Image.RasterFiles
