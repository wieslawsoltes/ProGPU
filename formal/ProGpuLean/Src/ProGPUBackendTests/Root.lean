/-!
  # ProGpuLean.Src.ProGPUBackendTests.Root
-/

namespace ProGpuLean.Src.ProGPUBackendTests.Root

-- 10. src/ProGPU.Backend.Tests (`PortableWindowFrameInsetsTests.cs:L30-60`)
def frameInsetsValid (l t r b : Int) : Bool :=
  decide (0 ≤ l) && decide (0 ≤ t) && decide (0 ≤ r) && decide (0 ≤ b)

theorem backend_tests_frame_insets_valid_nonneg_sums (l t r b : Int)
    (h : frameInsetsValid l t r b = true) :
    0 ≤ l + r ∧ 0 ≤ t + b := by
  unfold frameInsetsValid at h
  simp only [Bool.and_eq_true, decide_eq_true_eq] at h
  omega

end ProGpuLean.Src.ProGPUBackendTests.Root
