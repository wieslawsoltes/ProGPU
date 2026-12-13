/-!
  # ProGpuLean.Core.Models.WinUIFrameworkAndCharts
-/

namespace ProGpuLean.WinUI

/-- `RangeBase` clamping preserves `minVal ≤ clamped ≤ maxVal` whenever `minVal ≤ maxVal`. -/
def clampInt (v lo hi : Int) : Int := max lo (min v hi)

end ProGpuLean.WinUI
