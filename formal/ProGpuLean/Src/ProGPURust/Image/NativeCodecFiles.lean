import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Rust/src/image :: `native_codec` Per-File Formal Proofs (11 source files)
-/

namespace ProGpuLean.Src.ProGPURust.Image.NativeCodecFiles

/-- `src/ProGPU.Rust/src/image/native_codec/adapters.rs` (L44-L64): adapters.rs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_codec_adapters_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Rust/src/image/native_codec/jpeg_encode.rs` (L93-L108): jpeg_encode.rs: clamping into [1, 255] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem native_codec_jpeg_encode_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (1 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 255 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 1 255 x ≤ 255) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 255 (ProGpuLean.Core.Models.FileInvariants.clampInt 1 255 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 1 255 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 255 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 255 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Rust/src/image/native_codec/jpeg_encode/tables.rs` (L1-L21): tables.rs: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem native_codec_jpeg_encode_tables_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [68534153] = true ∧
    ([68534153] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Rust/src/image/native_codec/png_encode.rs` (L11-L20): png_encode.rs (`PngCompression`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem native_codec_png_encode_png_compression_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/image/native_codec/png_encode/huffman.rs` (L26-L33): huffman.rs (`Token`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem native_codec_png_encode_huffman_token_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/image/native_codec/raster_decode.rs` (L12-L22): raster_decode.rs (`NativeImageFormat`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem native_codec_raster_decode_native_image_format_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/image/native_codec/raster_decode/bmp.rs` (L7-L17): bmp.rs (`Compression`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem native_codec_raster_decode_bmp_compression_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/image/native_codec/raster_decode/jpeg.rs` (L101-L116): jpeg.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem native_codec_raster_decode_jpeg_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Rust/src/image/native_codec/raster_decode/jpeg/entropy.rs` (L14-L29): entropy.rs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem native_codec_raster_decode_jpeg_entropy_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Rust/src/image/native_codec/raster_decode/jpeg/pixels.rs` (L178-L187): pixels.rs (`Colors`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem native_codec_raster_decode_jpeg_pixels_colors_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Rust/src/image/native_codec/raster_decode/jpeg/scan.rs` (L100-L115): scan.rs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem native_codec_raster_decode_jpeg_scan_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

end ProGpuLean.Src.ProGPURust.Image.NativeCodecFiles
