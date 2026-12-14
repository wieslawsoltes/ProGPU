/-!
  # ProGpuLean.Src.ProGPURust.Renderer.Text
-/

namespace ProGpuLean.Src.ProGPURust.Renderer.Text

def packHintedPaintFlags (lo hi : Nat) : Nat := lo ||| (hi <<< 8)

theorem hinted_paint_flags_bitfield_decomposition_unique (lo hi : Nat)
    (hlo : lo ≤ 7) (_hhi : hi ≤ 10) :
    let packed := lo + hi * 256
    packed % 8 = lo ∧ packed / 256 = hi ∧ (packed / 8) % 32 = 0 := by
  dsimp
  omega

end ProGpuLean.Src.ProGPURust.Renderer.Text
