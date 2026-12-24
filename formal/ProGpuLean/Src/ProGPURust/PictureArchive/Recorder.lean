/-!
  # ProGpuLean.Src.ProGPURust.PictureArchive.Recorder
-/

namespace ProGpuLean.Src.ProGPURust.PictureArchive.Recorder

def matRectCmdCount (intercepted hasPen : Bool) : Nat :=
  (if intercepted then 1 else 0) + (if !intercepted || hasPen then 1 else 0)

theorem recorder_material_rect_cmd_count_in_1_or_2 (intercepted hasPen : Bool) :
    (matRectCmdCount intercepted hasPen = 1 ∨ matRectCmdCount intercepted hasPen = 2) ∧
    (matRectCmdCount intercepted hasPen = 2 ↔ intercepted = true ∧ hasPen = true) := by
  cases intercepted <;> cases hasPen <;> decide

end ProGpuLean.Src.ProGPURust.PictureArchive.Recorder
