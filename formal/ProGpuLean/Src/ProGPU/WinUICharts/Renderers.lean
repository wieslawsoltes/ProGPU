/-!
  # ProGpuLean.Src.ProGPU.WinUICharts.Renderers
-/

namespace ProGpuLean.WinUICharts.Renderers

theorem candlestick_body_height_ge_1_and_ordered (oY cY : Int) :
    let top := min oY cY
    let bottom := max oY cY
    let h := max 1 (bottom - top)
    top ≤ bottom ∧ 1 ≤ h ∧ bottom - top ≤ h := by
  dsimp
  omega

end ProGpuLean.WinUICharts.Renderers
