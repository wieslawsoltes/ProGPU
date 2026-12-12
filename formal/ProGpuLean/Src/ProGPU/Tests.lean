/-!
  # ProGpuLean.Src.ProGPU.Tests
-/

namespace ProGpuLean.Shaders

/-- `BinaryGlyphVisitTrace.wgsl`: per-workgroup trace stride is `2 + 256 * 143 = 36610` words;
    each lane records at most `70` visits (`2` words each = `140` words + `3` header words = `143`). -/
def TRACE_LANE_WORDS : Nat := 143

def TRACE_MAX_VISITS : Nat := 70

theorem binaryGlyphVisitTrace_lane_bounds (visit : Nat) (h : visit < TRACE_MAX_VISITS) :
    3 + visit * 2 + 1 < TRACE_LANE_WORDS := by
  unfold TRACE_MAX_VISITS TRACE_LANE_WORDS at *; omega

end ProGpuLean.Shaders
