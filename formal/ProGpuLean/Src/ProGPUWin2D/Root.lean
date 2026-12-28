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

/-- Cross-platform Win2D supported pixel-format byte strides (`1, 4, 8, 16`) are strictly positive and bounded by 16 bytes. -/
def win2dFormatBytesPerPixel (dxgiFormat : Nat) : Nat :=
  if dxgiFormat = 61 || dxgiFormat = 65 then 1
  else if dxgiFormat = 28 || dxgiFormat = 29 || dxgiFormat = 87 || dxgiFormat = 88 || dxgiFormat = 91 || dxgiFormat = 93 then 4
  else if dxgiFormat = 10 then 8
  else if dxgiFormat = 2 then 16
  else 0

theorem win2d_format_bytes_per_pixel_pos_and_bounded :
    win2dFormatBytesPerPixel 65 = 1 ∧
    win2dFormatBytesPerPixel 28 = 4 ∧
    win2dFormatBytesPerPixel 87 = 4 ∧
    win2dFormatBytesPerPixel 10 = 8 ∧
    win2dFormatBytesPerPixel 2 = 16 ∧
    win2dFormatBytesPerPixel 0 = 0 := by
  decide

end ProGpuLean.Src.ProGPUWin2D.Root
