/-!
  # ProGpuLean.Src.ProGPURust.Text.HintedSource
-/

namespace ProGpuLean.Src.ProGPURust.Text.HintedSource

def lineSpanStepValid (start count covered fitted : Nat) : Bool :=
  (start == covered) && (1 ≤ count) && (count ≤ fitted - covered)

theorem hinted_source_line_span_partition_exact (start count covered fitted : Nat)
    (hcov : covered ≤ fitted) (hv : lineSpanStepValid start count covered fitted = true) :
    start = covered ∧ covered < covered + count ∧ covered + count ≤ fitted := by
  unfold lineSpanStepValid at hv
  simp only [Bool.and_eq_true, beq_iff_eq, decide_eq_true_eq] at hv
  omega

end ProGpuLean.Src.ProGPURust.Text.HintedSource
