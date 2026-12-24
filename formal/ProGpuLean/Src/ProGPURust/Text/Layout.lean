/-!
  # ProGpuLean.Src.ProGPURust.Text.Layout
-/

namespace ProGpuLean.Src.ProGPURust.Text.Layout

theorem find_grapheme_err_index_no_underflow (len i : Nat)
    (_hlen : 2 ≤ len) (hi1 : 1 ≤ i) (hi2 : i < len) :
    (i - 1) + 1 < len ∧ 1 ≤ i := by
  omega

end ProGpuLean.Src.ProGPURust.Text.Layout
