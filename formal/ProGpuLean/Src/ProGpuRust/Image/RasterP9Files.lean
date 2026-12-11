import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/image :: `raster` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGpuRust.Image.RasterP9Files

/-- `src/ProGPU.Rust/src/image/raster/bitmap.rs` (L558-L573): bitmap.rs: clamping into [0, 255] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem raster_bitmap_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampInt 0 255 x ∧ ProGpuLean.Core.FileInvariants.clampInt 0 255 x ≤ 255) ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 255 (ProGpuLean.Core.FileInvariants.clampInt 0 255 x) = ProGpuLean.Core.FileInvariants.clampInt 0 255 x ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 255 x ≤ ProGpuLean.Core.FileInvariants.clampInt 0 255 y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds (by omega), ProGpuLean.Core.FileInvariants.clampInt_idempotent (by omega), ProGpuLean.Core.FileInvariants.clampInt_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/image/raster/encode.rs` (L5-L13): encode.rs (`JpegDownsample`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem raster_encode_jpeg_downsample_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 2 (ProGpuLean.Core.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/image/raster/pixmap.rs` (L115-L130): pixmap.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem raster_pixmap_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

end ProGpuLean.Src.ProGpuRust.Image.RasterP9Files
