/-!
  # ProGpuLean.Src.ProGPUWin2D.Root
-/

namespace ProGpuLean.Src.ProGPUWin2D.Root

def win2dMaxBitmapPixels : Nat := 16384

def int32Max : Int := 2147483647

def int32Min : Int := -2147483648

/-- Fixes `CanvasContracts.cs:208`: rejecting `rounded ≥ 2^31` prevents `2147483648.0f` from
    wrapping to `int.MinValue` when cast to `int32`! -/
def win2dFitsInt32 (rounded : Int) : Bool :=
  int32Min ≤ rounded && rounded ≤ int32Max

theorem win2d_dips_rejects_two_pow_31 :
    win2dFitsInt32 2147483648 = false ∧ win2dFitsInt32 2147483647 = true ∧ win2dFitsInt32 (-2147483648) = true := by
  decide

end ProGpuLean.Src.ProGPUWin2D.Root
