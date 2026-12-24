/-!
  # ProGpuLean.Src.ProGPUWinRT.RootPart02
-/

namespace ProGpuLean.Src.ProGPUWinRT.RootPart02

def winrtMarkers : List String := ["IObjectReference", "DerivedComposed"]

theorem winrt_projection_marker_vocabulary_distinct :
    winrtMarkers.length = 2 ∧ winrtMarkers.Nodup := by
  decide

end ProGpuLean.Src.ProGPUWinRT.RootPart02
