/-!
  # ProGpuLean.Src.ProGPUNativeBenchmarks.Root
-/

namespace ProGpuLean.Src.ProGPUNativeBenchmarks.Root

-- 16. src/ProGPU.Native.Benchmarks (`Pcm16SimdBenchmark.cs:L144-166`)
theorem benchmarks_stereo_interleave_disjoint_in_bounds (frame n : Nat) (h : frame < n) :
    frame * 2 < 2 * n ∧ frame * 2 + 1 < 2 * n ∧ frame * 2 ≠ frame * 2 + 1 := by
  omega

end ProGpuLean.Src.ProGPUNativeBenchmarks.Root
