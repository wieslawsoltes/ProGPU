/-!
  # ProGpuLean.Src.ProGPU.WinRT.WinRT
-/

namespace ProGpuLean.WinRT.Projection

def winrtMarkers : List String := ["IObjectReference", "DerivedComposed"]

theorem winrt_projection_marker_vocabulary_distinct :
    winrtMarkers.length = 2 ∧ winrtMarkers.Nodup := by
  decide

end ProGpuLean.WinRT.Projection
