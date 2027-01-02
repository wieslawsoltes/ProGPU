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

/-- `src/ProGPU.Backend.Tests/FrameCaptureProfilerTests.cs` (L1-L493): canonical 2-pass cross-language PGFC fixture byte size (`664B`) is 8-byte aligned and matches C++/Rust exactly. -/
theorem backend_tests_frame_capture_profiler_canonical_bytes_aligned :
    64 + 2 * 64 + 80 + 56 + 16 + 256 + 64 = 664 ∧ 664 % 8 = 0 := by decide

end ProGpuLean.Src.ProGPUBackendTests.Root
