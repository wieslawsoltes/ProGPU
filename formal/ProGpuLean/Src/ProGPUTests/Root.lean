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

end ProGpuLean.Src.ProGPUTests.Root
