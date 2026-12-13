/-!
# Deep WGSL Compute Kernel Proofs (`src/ProGPU.Backend/Shaders/*.wgsl`)

Behavioral proofs for:
1. `PathSignedWindingCoverage.wgsl`: sample-grid clamp `[1, 8]` (no divide-by-zero),
   2-word 64-bit popcount coverage quantization into `[0, 255]`, and 4-lane `u32` packing bijection.
2. `RayTracingComputeBvh.wgsl`: PCG hash state transition, ray-AABB slab intersection soundness,
   and material/flag constant disjointness.
-/

namespace ProGpuLean.Src.ProGPU.Backend.ComputeKernelsDeep

/-- `clamp(uniforms.sampleGrid, 1u, 8u)` in `PathSignedWindingCoverage.wgsl:30`. -/
def clampSampleGrid (g : Nat) : Nat := max 1 (min 8 g)

/-- Count the lower `k` bits of `w`. -/
def popcountN : Nat → Nat → Nat
  | 0, _ => 0
  | k + 1, w => (w % 2) + popcountN k (w / 2)

/-- Exact 32-bit `countOneBits(w)` for `w : u32`. -/
def popcount32 (w : Nat) : Nat := popcountN 32 w

/-- Exact integer coverage quantization matching `min(255, round(covered / g^2 * 255))`. -/
def signedWindingCoverageByte (w0 w1 sampleGrid : Nat) : Nat :=
  let g := clampSampleGrid sampleGrid
  let denom := g * g
  let covered := popcount32 w0 + popcount32 w1
  min 255 ((covered * 255 + denom / 2) / denom)

/-- Pack 4 R8Unorm coverage bytes into one `u32` storage word (`lane * 8u`). -/
def pack4CoverageBytes (c0 c1 c2 c3 : Nat) : Nat :=
  (c0 % 256) + (c1 % 256) * 256 + (c2 % 256) * 65536 + (c3 % 256) * 16777216

/-- Exact `pcg_hash` state update (`old * 747796405 + 2891336453 mod 2^32`) in `RayTracingComputeBvh.wgsl:81`. -/
def pcgNextState (old : Nat) : Nat := (old * 747796405 + 2891336453) % 4294967296

/-- Exact `pcg_hash` 32-bit output word before multiplying by `1 / 2^32`. -/
def pcgOutputWord (state : Nat) : Nat :=
  let s := state % 4294967296
  let shift := (s / 268435456) + 4
  let shifted := s / (2 ^ shift)
  let xored := Nat.xor shifted s
  let word := (xored * 277803737) % 4294967296
  Nat.xor (word / 4194304) word % 4294967296

/-- Integer-scaled ray-AABB slab hit decision (`RayTracingComputeBvh.wgsl:114-119`). -/
def aabbSlabHit (tNear tFar rayEps tMax : Int) : Option Int :=
  let n := max tNear rayEps
  let f := min tFar tMax
  if n ≤ f then some n else none

theorem popcountN_le (k w : Nat) : popcountN k w ≤ k := by
  induction k generalizing w with
  | zero => simp [popcountN]
  | succ k ih =>
    simp only [popcountN]
    have h1 : w % 2 ≤ 1 := by omega
    have h2 := ih (w / 2)
    omega

theorem path_signed_winding_sample_grid_nonzero_and_bounded (g : Nat) :
    1 ≤ clampSampleGrid g ∧ clampSampleGrid g ≤ 8 ∧
    1 ≤ clampSampleGrid g * clampSampleGrid g ∧
    clampSampleGrid g * clampSampleGrid g ≤ 64 := by
  unfold clampSampleGrid
  have hlo : 1 ≤ max 1 (min 8 g) := by omega
  have hhi : max 1 (min 8 g) ≤ 8 := by omega
  refine ⟨hlo, hhi, ?_, ?_⟩
  · exact Nat.mul_le_mul hlo hlo
  · exact Nat.mul_le_mul hhi hhi

theorem path_signed_winding_coverage_and_pack_bijection (w0 w1 g c0 c1 c2 c3 : Nat)
    (h0 : c0 < 256) (h1 : c1 < 256) (h2 : c2 < 256) (h3 : c3 < 256) :
    popcount32 w0 + popcount32 w1 ≤ 64 ∧
    signedWindingCoverageByte w0 w1 g ≤ 255 ∧
    pack4CoverageBytes c0 c1 c2 c3 % 256 = c0 ∧
    (pack4CoverageBytes c0 c1 c2 c3 / 256) % 256 = c1 ∧
    (pack4CoverageBytes c0 c1 c2 c3 / 65536) % 256 = c2 ∧
    (pack4CoverageBytes c0 c1 c2 c3 / 16777216) % 256 = c3 := by
  have hp0 : popcount32 w0 ≤ 32 := popcountN_le 32 w0
  have hp1 : popcount32 w1 ≤ 32 := popcountN_le 32 w1
  unfold signedWindingCoverageByte pack4CoverageBytes
  refine ⟨by omega, Nat.min_le_left _ _, ?_, ?_, ?_, ?_⟩ <;> omega

theorem ray_tracing_pcg_and_slab_sound (s : Nat) (tNear tFar rayEps tMax hitT : Int)
    (hHit : aabbSlabHit tNear tFar rayEps tMax = some hitT) :
    pcgNextState s < 4294967296 ∧
    pcgOutputWord (pcgNextState s) < 4294967296 ∧
    rayEps ≤ hitT ∧ hitT ≤ tMax := by
  have h1 : pcgNextState s < 4294967296 := Nat.mod_lt _ (by decide)
  have h2 : pcgOutputWord (pcgNextState s) < 4294967296 := Nat.mod_lt _ (by decide)
  unfold aabbSlabHit at hHit
  dsimp only at hHit
  split at hHit
  · rename_i hle
    injection hHit with hEq
    subst hEq
    refine ⟨h1, h2, by omega, by omega⟩
  · cases hHit

theorem ray_tracing_flags_pairwise_disjoint :
    Nat.land 1 2 = 0 ∧ Nat.land 1 4 = 0 ∧ Nat.land 1 8 = 0 ∧
    Nat.land 2 4 = 0 ∧ Nat.land 2 8 = 0 ∧ Nat.land 4 8 = 0 ∧
    pcgNextState 0 = 2891336453 := by
  decide

end ProGpuLean.Src.ProGPU.Backend.ComputeKernelsDeep
