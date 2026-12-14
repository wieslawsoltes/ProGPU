/-!
  # ProGpuLean.Src.ProGPUWinRT.RootPart01
-/

namespace ProGpuLean.Src.ProGPUWinRT.RootPart01

-- 29. src/ProGPU.WinRT (`SoftwareBitmap.cs:L40-106`)
def softwareBitmapValid (isKnownFmt : Bool) (w h : Int) : Bool :=
  isKnownFmt && decide (0 < w) && decide (0 < h)

def disposeBitmap (_isDisposed : Bool) : Bool := true

theorem winrt_software_bitmap_valid_and_monotone_dispose (known disp : Bool) (w h : Int) :
    (softwareBitmapValid known w h = true ↔ known = true ∧ 0 < w ∧ 0 < h) ∧
    disposeBitmap disp = true := by
  unfold softwareBitmapValid disposeBitmap
  simp [and_assoc]

end ProGpuLean.Src.ProGPUWinRT.RootPart01
