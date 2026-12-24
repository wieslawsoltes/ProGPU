/-!
  # ProGpuLean.Src.ProGPUNative.Text.Bidi
-/

namespace ProGpuLean.Src.ProGPUNative.Text.Bidi

/-- Subrange reversal used by UAX #9 Rule L2 (`lo ≤ hi ≤ xs.length`). -/
def reverseRange {α : Type} (xs : List α) (lo hi : Nat) : List α :=
  xs.take lo ++ ((xs.drop lo).take (hi - lo)).reverse ++ xs.drop hi

theorem reverse_range_length {α : Type} (xs : List α) (lo hi : Nat)
    (hle : lo ≤ hi) (hhi : hi ≤ xs.length) :
    (reverseRange xs lo hi).length = xs.length := by
  unfold reverseRange
  simp only [List.length_append, List.length_take, List.length_reverse, List.length_drop]
  omega

end ProGpuLean.Src.ProGPUNative.Text.Bidi
