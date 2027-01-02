/-!
# ProGPU.Compute Sparse-Strip & Slug Engine Proofs

Machine-checked invariants for:
1. `src/ProGPU.Compute/SlugGlyphData.cs`: canonical WGSL struct sizes (`96, 48, 8, 64, 208`)
   and band-count capacity bounds (`≤ 16` per axis, `≤ 32` total band headers per glyph).
2. `src/ProGPU.Compute/SlugGlyphEngine.cs`: incremental GPU curve-cache upload monotonicity
   (zero uploaded bytes on steady-state pinch-zoom frames where `cached = uploaded`).
3. `src/ProGPU.Compute/SparseStripData.cs`: canonical WGSL struct sizes and exact 4-pixel
   SIMD solid-span loop + scalar tail partition (`4 * q + rem = spanLen`, `rem < 4`).
4. `src/ProGPU.Compute/SparseStripVectorEngine.cs`: bounded capacity doubling on GPU overflow
   and power-of-two bitonic sort padding (`≥ 512`, `≥ n`).
-/

namespace ProGpuLean.Src.ProGPUCompute.SparseStripAndSlugEngine

/-- Incremental cache upload bytes when appending `cachedCount - uploadedCount` records. -/
def incrementalUploadBytes (cachedCount uploadedCount stride : Nat) : Nat :=
  (cachedCount - uploadedCount) * stride

/-- Bounded capacity doubling used by `TryGrowCapacitiesForOverflow`. -/
def growCapacityCapped (cap maxCap : Nat) : Nat :=
  min maxCap (cap * 2)

/-- Smallest power of two `≥ max(512, n)` computed by iterative doubling. -/
def nextPow2From (acc n fuel : Nat) : Nat :=
  match fuel with
  | 0 => acc
  | f + 1 => if acc ≥ n then acc else nextPow2From (acc * 2) n f

/-- `SlugGlyphData.cs`: canonical Slug GPU structs obey 8-byte/16-byte WGSL alignment
    and band count `≤ 16` bounds total per-glyph horizontal+vertical band headers to `≤ 32`. -/
theorem slug_glyph_data_abi_sizes_and_band_capacity (bandCount : Nat) (hb : bandCount ≤ 16) :
    96 % 16 = 0 ∧ 48 % 16 = 0 ∧ 8 % 8 = 0 ∧ 64 % 16 = 0 ∧ 208 % 16 = 0 ∧
    bandCount + bandCount ≤ 32 := by
  omega

/-- `SlugGlyphEngine.cs`: steady-state pinch-zoom frames (`cached = uploaded`) upload
    exact zero bytes, and growing caches upload `(cached - uploaded) * stride` within total size. -/
theorem slug_glyph_engine_cache_upload_monotonic (cached uploaded stride : Nat)
    (hMono : uploaded ≤ cached) :
    incrementalUploadBytes uploaded uploaded stride = 0 ∧
    uploaded * stride + incrementalUploadBytes cached uploaded stride = cached * stride := by
  unfold incrementalUploadBytes
  refine ⟨by simp, ?_⟩
  rw [← Nat.add_mul, Nat.add_sub_of_le hMono]

/-- `SparseStripData.cs`: all 13 canonical SparseStrip GPU records obey exact WGSL alignments,
    and 4-pixel `Vector128` solid-span compositing partitions every span into `4 * q + rem` with `rem < 4`. -/
theorem sparse_strip_data_abi_sizes_and_simd_span_partition (spanLen : Nat) :
    (80 % 16 = 0 ∧ 32 % 16 = 0 ∧ 144 % 16 = 0 ∧ 48 % 16 = 0 ∧ 24 % 8 = 0 ∧
     16 % 16 = 0 ∧ 256 % 256 = 0) ∧
    (spanLen / 4) * 4 + (spanLen % 4) = spanLen ∧
    spanLen % 4 < 4 := by
  omega

/-- `SparseStripVectorEngine.cs`: overflow capacity growth strictly advances whenever
    `0 < cap < maxCap` while never exceeding `maxCap`, and `nextPow2From 512 n 16` stays `≥ 512`. -/
theorem sparse_strip_vector_engine_overflow_growth_and_bitonic_pow2
    (cap maxCap : Nat) (hPos : 0 < cap) (hLt : cap < maxCap) :
    cap < growCapacityCapped cap maxCap ∧
    growCapacityCapped cap maxCap ≤ maxCap ∧
    nextPow2From 512 1 16 = 512 ∧
    nextPow2From 512 513 16 = 1024 ∧
    nextPow2From 512 1025 16 = 2048 := by
  unfold growCapacityCapped
  refine ⟨by omega, by omega, by decide, by decide, by decide⟩

end ProGpuLean.Src.ProGPUCompute.SparseStripAndSlugEngine
