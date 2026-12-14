/-!
  # ProGpuLean.Src.ProGPUWinUICharts.Components
-/

namespace ProGpuLean.Src.ProGPUWinUICharts.Components

def tooltipHeight (n : Nat) : Nat := 35 + n * 18

theorem tooltip_card_height_mono_and_vertical_clamp_safe (n : Nat) (ty plotTop plotBottom : Int)
    (hn : 1 ≤ n) (htop : plotTop ≤ ty) (hfit : (tooltipHeight n : Int) ≤ plotBottom - plotTop) :
    let h : Int := tooltipHeight n
    let ty' := if ty + h > plotBottom then plotBottom - h else ty
    53 ≤ tooltipHeight n ∧ ty' + h ≤ plotBottom ∧ plotTop ≤ ty' := by
  unfold tooltipHeight at hfit ⊢
  dsimp
  split <;> omega

end ProGpuLean.Src.ProGPUWinUICharts.Components
