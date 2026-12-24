/-!
  # ProGpuLean.Src.ProGPUDirect2D.Root
-/

namespace ProGpuLean.Src.ProGPUDirect2D.Root

-- 11. src/ProGPU.Direct2D (`ProGpuDirect2DSceneRecorder.cs:L12-18`)
def d2dRecorderTargetValid (w h dpiX dpiY : Int) : Bool :=
  decide (0 < w) && decide (0 < h) && decide (0 < dpiX) && decide (0 < dpiY)

theorem direct2d_recorder_target_positive_area (w h dpiX dpiY : Int)
    (hval : d2dRecorderTargetValid w h dpiX dpiY = true) :
    0 < w ∧ 0 < h ∧ 0 < dpiX ∧ 0 < dpiY := by
  unfold d2dRecorderTargetValid at hval
  simp only [Bool.and_eq_true, decide_eq_true_eq] at hval
  exact ⟨hval.1.1.1, hval.1.1.2, hval.1.2, hval.2⟩

end ProGpuLean.Src.ProGPUDirect2D.Root
