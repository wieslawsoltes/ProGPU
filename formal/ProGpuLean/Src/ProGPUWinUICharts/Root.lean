import ProGpuLean.Core.Models.WinUIFrameworkAndCharts

/-!
  # ProGpuLean.Src.ProGPUWinUICharts.Root
-/

namespace ProGpuLean.Src.ProGPUWinUICharts.Root
open ProGpuLean.Core.Models.WinUIFrameworkAndCharts

/-- Exact rational linear scale (scaled integer coordinates):
    `scale(x) = rMin + (x - dMin) * (rMax - rMin) / (dMax - dMin)` satisfies exact endpoints! -/
theorem charts_linear_scale_endpoints (dMin dMax rMin rMax : Int) (hDom : dMin ≠ dMax) :
    let dSpan := dMax - dMin
    let rSpan := rMax - rMin
    rMin + ((dMin - dMin) * rSpan) / dSpan = rMin ∧
    rMin + ((dMax - dMin) * rSpan) / dSpan = rMax := by
  have hNe : dMax - dMin ≠ 0 := by omega
  constructor
  · simp
  · rw [Int.mul_ediv_cancel_left _ hNe]; omega

/-- Fixed `ChartControl.SetZoomRange` (`ChartControl.cs:227-234`, in integer basis points `0..=10000`, min span `200 = 2.0%`):
    clamps safely without throwing `ArgumentException` even when `end < 200` or `start > 9800`! -/
def safeZoomRange (s e : Int) : Int × Int :=
  let s0 := clampInt s 0 9800
  let e0 := clampInt e (s0 + 200) 10000
  (s0, e0)

theorem charts_safe_zoom_range_invariant (s e : Int) :
    let (zs, ze) := safeZoomRange s e
    0 ≤ zs ∧ zs + 200 ≤ ze ∧ ze ≤ 10000 := by
  unfold safeZoomRange clampInt
  omega

/-- `DpiSnapper` quarter-pixel grid snapping (modeled as rounding to nearest multiple of `1` in quarter-pixel integer units):
    already-snapped values are exact fixed points (`idempotent`). -/
def snapToGrid (v step : Int) : Int :=
  if step ≤ 0 then v else ((v + step / 2) / step) * step

theorem charts_dpi_snapper_idempotent (k step : Int) (hStep : 0 < step) :
    snapToGrid (k * step) step = k * step := by
  unfold snapToGrid
  have hNot : ¬(step ≤ 0) := by omega
  simp only [hNot, ↓reduceIte]
  have hAdd : k * step + step / 2 = step / 2 + step * k := by
    rw [Int.mul_comm k step, Int.add_comm]
  rw [hAdd, Int.add_mul_ediv_left _ _ (by omega : step ≠ 0)]
  have hHalf : (step / 2) / step = 0 := Int.ediv_eq_zero_of_lt (by omega) (by omega)
  rw [hHalf, Int.zero_add]

end ProGpuLean.Src.ProGPUWinUICharts.Root
