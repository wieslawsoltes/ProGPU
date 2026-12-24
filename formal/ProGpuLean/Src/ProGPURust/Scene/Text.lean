/-!
  # ProGpuLean.Src.ProGPURust.Scene.Text
-/

namespace ProGpuLean.Src.ProGPURust.Scene.Text

def forceMvpBase (b : Int) : Int :=
  if b == -1 then -2
  else if b == 0 then 1
  else if b == 2 then 3
  else b

def forceMvpPacked (bucket color : Nat) (base : Int) : Int :=
  (bucket * 16 + color * 8 : Nat) + forceMvpBase base

theorem late_camera_force_use_mvp_idempotent_and_preserves_bucket (b : Int) :
    forceMvpBase (forceMvpBase b) = forceMvpBase b ∧
    (b = -2 ∨ b = -1 ∨ b = 0 ∨ b = 1 ∨ b = 2 ∨ b = 3 →
      forceMvpBase b = -2 ∨ forceMvpBase b = 1 ∨ forceMvpBase b = 3) := by
  constructor
  · unfold forceMvpBase
    by_cases h1 : b = -1
    · subst h1; decide
    · by_cases h2 : b = 0
      · subst h2; decide
      · by_cases h3 : b = 2
        · subst h3; decide
        · have f1 : (b == -1) = false := beq_false_of_ne h1
          have f2 : (b == 0) = false := beq_false_of_ne h2
          have f3 : (b == 2) = false := beq_false_of_ne h3
          simp [f1, f2, f3]
  · intro hb; rcases hb with rfl | rfl | rfl | rfl | rfl | rfl <;> decide

end ProGpuLean.Src.ProGPURust.Scene.Text
