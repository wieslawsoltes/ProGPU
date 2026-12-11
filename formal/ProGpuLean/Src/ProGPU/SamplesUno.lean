/-!
  # ProGpuLean.Src.ProGPU.SamplesUno
-/

namespace ProGpuLean.DirectManaged

-- 24. src/ProGPU.Samples.Uno (`MainPage.xaml.cs:L59-78`)
def clampFrameDeltaMs (deltaMs : Nat) : Nat :=
  if deltaMs > 100 then 16 else deltaMs

theorem samples_uno_frame_delta_bounded (deltaMs : Nat) :
    clampFrameDeltaMs deltaMs ≤ 100 := by
  unfold clampFrameDeltaMs
  split <;> omega

end ProGpuLean.DirectManaged
