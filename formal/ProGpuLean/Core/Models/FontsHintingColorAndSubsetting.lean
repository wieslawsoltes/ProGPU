/-!
  # ProGpuLean.Core.Models.FontsHintingColorAndSubsetting
-/

namespace ProGpuLean.Core.Models.FontsHintingColorAndSubsetting

def F2DOT14_MIN : Int := -16384

def F2DOT14_MAX : Int :=  16384

/-- Clamp normalized variation coordinate / `avar` mapped output to `F2Dot14` `[-1.0, +1.0]`. -/
def clampF2Dot14 (v : Int) : Int :=
  max F2DOT14_MIN (min F2DOT14_MAX v)

end ProGpuLean.Core.Models.FontsHintingColorAndSubsetting
