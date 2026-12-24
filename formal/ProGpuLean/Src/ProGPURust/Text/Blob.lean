/-!
  # ProGpuLean.Src.ProGPURust.Text.Blob
-/

namespace ProGpuLean.Src.ProGPURust.Text.Blob

/-- Closed intercept band check (`text_blob/intercepts.rs`): includes endpoints `lower` and `upper`
    so equal-edge strips (`lower == upper`) detect boundary edges cleanly. -/
def closedBandContains (y lower upper : Int) : Bool :=
  lower ≤ y && y ≤ upper

theorem closed_band_equal_edge_detects_boundary (y : Int) :
    closedBandContains y y y = true := by
  unfold closedBandContains
  simp

end ProGpuLean.Src.ProGPURust.Text.Blob
