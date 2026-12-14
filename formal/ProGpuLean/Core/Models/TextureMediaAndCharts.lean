/-!
  # ProGpuLean.Core.Models.TextureMediaAndCharts
-/

namespace ProGpuLean.Core.Models.TextureMediaAndCharts

/-- WGSL `smoothstep(low, high, x)` requires strictly `low < high`.
    BUGGY `smoothstep(0, fw, d)` is UB whenever `fw = 0` (`0 < 0` is false)!
    FIXED `smoothstep(0, max(fw, 1), d)` (in scaled units `1e-6`) ALWAYS satisfies `0 < high`! -/
def smoothstepWellDefined (low high : Int) : Bool := low < high

end ProGpuLean.Core.Models.TextureMediaAndCharts
