/-!
  # ProGpuLean.Src.ProGPURust.Canvas.Root
-/

namespace ProGpuLean.Src.ProGPURust.Canvas.Root

/-- Fixed `canvas/clip.rs::axis` predicate requires zero perspective terms (`m6 = 0 ∧ m7 = 0 ∧ m8 = 1`)
    in addition to zero shear (`m1 = 0 ∧ m3 = 0`). -/
def canvasMatrixIsAxisAligned (m1 m3 m6 m7 m8 : Int) : Bool :=
  m1 == 0 && m3 == 0 && m6 == 0 && m7 == 0 && m8 == 1

theorem canvas_axis_clip_rejects_perspective (m1 m3 m6 m7 m8 : Int)
    (hPersp : m6 ≠ 0 ∨ m7 ≠ 0 ∨ m8 ≠ 1) :
    canvasMatrixIsAxisAligned m1 m3 m6 m7 m8 = false := by
  unfold canvasMatrixIsAxisAligned
  rcases hPersp with h | h | h <;> simp [h]

end ProGpuLean.Src.ProGPURust.Canvas.Root
