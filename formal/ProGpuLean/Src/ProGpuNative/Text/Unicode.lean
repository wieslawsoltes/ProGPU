/-!
  # ProGpuLean.Src.ProGpuNative.Text.Unicode
-/

namespace ProGpuLean.NativeText.Unicode

theorem unicode_pair_bsearch_midpoint_in_bounds (low high pairsLen : Nat)
    (hlt : low < high) (hhi : high ≤ pairsLen / 2) :
    let mid := low + (high - low) / 2
    low ≤ mid ∧ mid < high ∧ 2 * mid + 1 < pairsLen ∧
    (mid - low < high - low) ∧ (high - (mid + 1) < high - low) := by
  dsimp
  omega

end ProGpuLean.NativeText.Unicode
