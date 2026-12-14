/-!
  # ProGpuLean.Src.ProGPURust.Canvas.Prepare
-/

namespace ProGpuLean.Src.ProGPURust.Canvas.Prepare

def preflightAdmit (depth count cmds : Nat) : Bool :=
  decide (depth < 256) && decide (count + cmds ≤ 1048576)

theorem canvas_picture_preflight_depth256_and_cmd_cap (depth count cmds : Nat)
    (h : preflightAdmit depth count cmds = true) :
    256 - (depth + 1) < 256 - depth ∧ count + cmds ≤ 1048576 := by
  unfold preflightAdmit at h
  simp only [Bool.and_eq_true, decide_eq_true_eq] at h
  omega

end ProGpuLean.Src.ProGPURust.Canvas.Prepare
