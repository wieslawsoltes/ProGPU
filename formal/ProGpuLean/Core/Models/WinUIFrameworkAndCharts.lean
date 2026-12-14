/-!
  # ProGpuLean.Core.Models.WinUIFrameworkAndCharts
-/

namespace ProGpuLean.Core.Models.WinUIFrameworkAndCharts

/-- `RangeBase` clamping preserves `minVal ≤ clamped ≤ maxVal` whenever `minVal ≤ maxVal`. -/
def clampInt (v lo hi : Int) : Int := max lo (min v hi)

end ProGpuLean.Core.Models.WinUIFrameworkAndCharts
