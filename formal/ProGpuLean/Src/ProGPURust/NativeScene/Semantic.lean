/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.Semantic
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.Semantic

def semanticCoverageValid (structSize w h rowBytes size : Nat) : Bool :=
  (structSize == 80) && (1 ≤ w && w ≤ 16384) && (1 ≤ h && h ≤ 16384) &&
  (w ≤ rowBytes) && (size == rowBytes * (h - 1) + w)

theorem semantic_coverage_mask_admission_bounds (structSize w h rowBytes size : Nat)
    (hv : semanticCoverageValid structSize w h rowBytes size = true) :
    structSize % 16 = 0 ∧ w * h ≤ size ∧ size ≤ rowBytes * h := by
  unfold semanticCoverageValid at hv
  simp only [Bool.and_eq_true, beq_iff_eq, decide_eq_true_eq] at hv
  rcases hv with ⟨⟨⟨⟨hss, hw1, hw2⟩, hh1, hh2⟩, hrb⟩, hsz⟩
  have h1 : w * (h - 1) ≤ rowBytes * (h - 1) := Nat.mul_le_mul_right _ hrb
  have h2 : w * h = w * (h - 1) + w := by
    cases h with
    | zero => omega
    | succ k => simp [Nat.mul_succ]
  have h3 : rowBytes * h = rowBytes * (h - 1) + rowBytes := by
    cases h with
    | zero => omega
    | succ k => simp [Nat.mul_succ]
  omega

end ProGpuLean.Src.ProGPURust.NativeScene.Semantic
