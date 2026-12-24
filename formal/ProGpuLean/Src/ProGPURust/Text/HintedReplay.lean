/-!
  # ProGpuLean.Src.ProGPURust.Text.HintedReplay
-/

namespace ProGpuLean.Src.ProGPURust.Text.HintedReplay

def packReplayFlag (base : Int) (enc : Nat) : Int := base + 16 * (enc : Int)

theorem hinted_replay_shader_flag_packing_injective (b1 b2 : Int) (e1 e2 : Nat)
    (hb1 : -2 ≤ b1 ∧ b1 ≤ 1) (hb2 : -2 ≤ b2 ∧ b2 ≤ 1)
    (heq : packReplayFlag b1 e1 = packReplayFlag b2 e2) :
    b1 = b2 ∧ e1 = e2 := by
  unfold packReplayFlag at heq
  omega

end ProGpuLean.Src.ProGPURust.Text.HintedReplay
