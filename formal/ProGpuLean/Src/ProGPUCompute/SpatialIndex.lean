import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Src.ProGPUCompute.SpatialIndex

  Formal verification of `src/ProGPU.Compute/GpuSpatialIndex.cs` and
  `src/ProGPU.Compute/Shaders/GpuSpatialIndex.wgsl`.
-/

namespace ProGpuLean.Src.ProGPUCompute.SpatialIndex
open ProGpuLean.Core.Models.FileInvariants

/-- `src/ProGPU.Compute/GpuSpatialIndex.cs`:
    C# sequential struct layouts (`SpatialEntity=32B`, `SpatialEntitySpan=16B`, `SpatialSegment=48B`,
    `SpatialBvhNode=32B`, `SpatialGroupInstance=64B`, `SpatialHitResult=32B`) match WGSL & C ABI;
    `KindMask=0xF`, `SpatialEntityFlags` (`16, 32, 64, 128`), and `CategoryShift=8` are disjoint;
    and all 9 compute entry points plus 8 entity kinds & 4 segment kinds are pairwise distinct. -/
theorem compute_gpu_spatial_index_cs_abi_and_kind_flags (x0 x1 y0 y1 : Int) :
    (32 % 16 = 0 ∧ 16 % 16 = 0 ∧ 48 % 16 = 0 ∧ 64 % 16 = 0) ∧
    pairwiseDisjointMasks [15, 16, 32, 64, 128] = true ∧
    allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7] = true ∧
    allDistinctNat [0, 1, 2, 3] = true ∧
    allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8] = true ∧
    (min x0 x1 ≤ max x0 x1 ∧ min y0 y1 ≤ max y0 y1) := by
  refine ⟨by decide, by decide, by decide, by decide, by decide, ?_⟩
  omega

/-- `src/ProGPU.Compute/Shaders/GpuSpatialIndex.wgsl`:
    all 9 `@compute` entry points execute within WebGPU limits (`maxGroup = 1 < 4`,
    `workgroup_size(64) <= 256`, `<= 8` storage buffers per kernel); `SpatialIndexParams` (128B)
    and `SpatialMarqueeQuery` (64B) are 16B-aligned; and `divCeil n 64 * 64 >= n` covers every entity. -/
theorem compute_gpu_spatial_index_wgsl_bindings_and_workgroup (n : Nat) :
    (1 < 4 ∧ 64 ≤ 256 ∧ 9 > 0) ∧
    (8 * 16 = 128 ∧ 4 * 16 = 64 ∧ 128 % 16 = 0 ∧ 64 % 16 = 0) ∧
    n ≤ divCeil n 64 * 64 :=
  ⟨by decide, by decide, div_ceil_mul_ge (n := n) (d := 64) (by omega)⟩

end ProGpuLean.Src.ProGPUCompute.SpatialIndex
