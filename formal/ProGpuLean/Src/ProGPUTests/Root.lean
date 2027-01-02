/-!
  # ProGpuLean.Src.ProGPUTests.Root
-/

namespace ProGpuLean.Src.ProGPUTests.Root

/-- `BinaryGlyphVisitTrace.wgsl`: per-workgroup trace stride is `2 + 256 * 143 = 36610` words;
    each lane records at most `70` visits (`2` words each = `140` words + `3` header words = `143`). -/
def TRACE_LANE_WORDS : Nat := 143

def TRACE_MAX_VISITS : Nat := 70

theorem binary_glyph_visit_trace_lane_bounds (visit : Nat) (h : visit < TRACE_MAX_VISITS) :
    3 + visit * 2 + 1 < TRACE_LANE_WORDS := by
  unfold TRACE_MAX_VISITS TRACE_LANE_WORDS at *; omega

theorem retained_compositor_optimization_pixel_tolerance_bounded (diff tol : Nat)
    (h : diff ≤ tol) (ht : tol ≤ 3) : diff ≤ 3 := by
  omega

/-- `src/ProGPU.Tests/NativeRhiInteropContractTests.cs`: `MemoryBudgetOptions` (32 B) and
    `FrameAllocStats` (56 B) C/C# sequential ABI struct sizes are 8-byte aligned. -/
theorem native_rhi_interop_contract_struct_sizes :
    4 + 4 + 8 + 8 + 8 = 32 ∧
    4 + 4 + 8 + 8 + 8 + 8 + 8 + 4 + 4 = 56 ∧
    8 ∣ 32 ∧ 8 ∣ 56 := by
  decide

/-- `src/ProGPU.Tests/MediaComputeTimelineTests.cs`: RGBA8 pixel buffer byte length `w * h * 4`
    is 4-byte aligned and sample pixel offset `(y * w + x) * 4 + 3 < w * h * 4` for all `x < w, y < h`. -/
theorem media_compute_timeline_tests_rational_and_rgba_stride (w h x y : Nat)
    (hx : x < w) (hy : y < h) :
    4 ∣ (w * h * 4) ∧ (y * w + x) * 4 + 3 < w * h * 4 := by
  constructor
  · exact Nat.dvd_mul_left 4 (w * h)
  · have h1 : y * w + x < h * w := by
      have hy' : y ≤ h - 1 := Nat.le_sub_one_of_lt hy
      have hm : y * w ≤ (h - 1) * w := Nat.mul_le_mul_right w hy'
      have hpos : 0 < h := Nat.lt_of_le_of_lt (Nat.zero_le _) hy
      have hprod : (h - 1) * w + w = h * w := by
        rw [← Nat.add_one_mul]
        rw [Nat.sub_add_cancel hpos]
      omega
    have hcomm : h * w = w * h := Nat.mul_comm h w
    omega

end ProGpuLean.Src.ProGPUTests.Root
