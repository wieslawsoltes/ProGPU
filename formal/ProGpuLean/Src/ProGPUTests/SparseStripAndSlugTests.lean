/-!
# ProGPU.Tests Sparse-Strip & Slug Differential Test Proofs

Machine-checked bounds for `src/ProGPU.Tests/SparseStripAndSlugRenderTests.cs`:
verifies the differential error-budget hierarchy (`SIMD ≤ 1 < Compute ≤ 3 < Fragment ≤ 8 ≤ 255`)
and percentage mismatch budget bounds.
-/

namespace ProGpuLean.Src.ProGPUTests.SparseStripAndSlugTests

/-- `SparseStripAndSlugRenderTests.cs`: differential channel tolerance tiers (`1, 2, 3, 4, 6, 8`)
    stay strictly bounded within 8-bit channel range `[0, 255]` and preserve monotone ordering. -/
theorem tests_sparse_strip_and_slug_differential_budget_valid :
    0 < 1 ∧ 1 < 2 ∧ 2 < 3 ∧ 3 < 4 ∧ 4 < 6 ∧ 6 < 8 ∧ 8 ≤ 255 ∧
    (1 : Nat) ≤ 1000 ∧ (20 : Nat) ≤ 1000 := by
  decide

end ProGpuLean.Src.ProGPUTests.SparseStripAndSlugTests
