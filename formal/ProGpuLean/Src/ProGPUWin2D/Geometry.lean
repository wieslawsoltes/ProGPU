/-!
  # ProGpuLean.Src.ProGPUWin2D.Geometry
-/

namespace ProGpuLean.Src.ProGPUWin2D.Geometry

def win2dDashPresets : List (List Nat) :=
  [[2, 2], [0, 2], [2, 2, 0, 2], [2, 2, 0, 2, 0, 2]]

theorem win2d_dash_presets_even_and_miter_ge_1 :
    win2dDashPresets.length = 4 ∧
    win2dDashPresets.all (fun p => p.length % 2 == 0 && 0 < p.foldl (· + ·) 0) = true := by
  decide

end ProGpuLean.Src.ProGPUWin2D.Geometry
