/-!
  # ProGpuLean.Src.ProGPUBrowser.Assets
-/

namespace ProGpuLean.Src.ProGPUBrowser.Assets

def canvasDim (raw : Nat) : Nat := max 1 raw
def canvasResizeChanged (oldW oldH newW newH : Nat) : Bool := (oldW != newW) || (oldH != newH)

theorem browser_physical_canvas_dims_pos_and_resize_idem (w h : Nat) :
    1 ≤ canvasDim w ∧ 1 ≤ canvasDim h ∧
    canvasResizeChanged (canvasDim w) (canvasDim h) (canvasDim w) (canvasDim h) = false := by
  unfold canvasDim canvasResizeChanged
  refine ⟨by omega, by omega, by simp⟩

end ProGpuLean.Src.ProGPUBrowser.Assets
