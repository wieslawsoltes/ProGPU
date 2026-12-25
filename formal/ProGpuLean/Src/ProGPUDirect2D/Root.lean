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

/-- Portable Direct2D 1.1 scene build status: 0=Success, 3=WrongState, 5=InsufficientBuffer. -/
def portableSceneBuildStatus (required capacity : Nat) : Nat :=
  if required = 0 then 3
  else if capacity < required then 5
  else 0

theorem portable_direct2d_scene_buffer_admission_sound (required capacity : Nat) :
    (portableSceneBuildStatus required capacity = 0 ↔ 0 < required ∧ required ≤ capacity) ∧
    (portableSceneBuildStatus required capacity = 5 ↔ 0 < required ∧ capacity < required) ∧
    (portableSceneBuildStatus required capacity = 3 ↔ required = 0) := by
  unfold portableSceneBuildStatus
  by_cases h1 : required = 0
  · simp [h1]
  · by_cases h2 : capacity < required
    · simp [h1, h2]; omega
    · simp [h1, h2]; omega

end ProGpuLean.Src.ProGPUDirect2D.Root
