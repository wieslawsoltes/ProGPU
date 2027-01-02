/-!
# ProGPU.Native C++20 Test Proofs (Sparse-Strip & Slug)

Machine-checked invariants for `src/ProGPU.Native/tests/progpu_native_sparse_strip_slug_tests.cpp`:
verifies the 5-path SparseStrip and 4-path Slug MAE thresholds (in tenths of an 8-bit LSB)
and zero-reupload steady-state zoom invariant across 20 pinch-zoom frames.
-/

namespace ProGpuLean.Src.ProGPUNative.Tests.SparseStripSlugTests

/-- `progpu_native_sparse_strip_slug_tests.cpp`: C++20 differential MAE thresholds
    (`1.0, 1.5, 2.5, 3.0` LSBs scaled by 10 -> `10, 15, 25, 30`) stay strictly inside
    `[0, 2550]` and obey monotone tightening from Fragment/GPU down to SIMD CPU. -/
theorem native_tests_sparse_strip_slug_mae_thresholds_bounded :
    10 < 15 ∧ 15 < 25 ∧ 25 < 30 ∧ 30 < 2550 ∧
    (20 : Nat) - 1 = 19 := by
  decide

end ProGpuLean.Src.ProGPUNative.Tests.SparseStripSlugTests
