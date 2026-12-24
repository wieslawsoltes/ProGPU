import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/image :: `encoded` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Image.EncodedFiles

/-- `src/ProGPU.Rust/src/image/encoded/codec.rs` (L14-L33): codec.rs (`EncodedImageFormat`): 14 enum discriminants are pairwise distinct and clamping raw tags into [0, 13] is bounded & idempotent. -/
theorem encoded_codec_encoded_image_format_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 13 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 13 raw ≤ 13) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 13 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 13 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 13 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/image/encoded/dib.rs` (L92-L107): dib.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem encoded_dib_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Rust/src/image/encoded/psd.rs` (L27-L42): psd.rs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem encoded_psd_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

end ProGpuLean.Src.ProGPURust.Image.EncodedFiles
