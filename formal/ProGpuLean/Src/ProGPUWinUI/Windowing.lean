/-!
  # ProGpuLean.Src.ProGPUWinUI.Windowing
-/

namespace ProGpuLean.Src.ProGPUWinUI.Windowing

def U64_MAX : Nat := 18446744073709551615
def U32_MAX : Nat := 4294967295

def satSquareSum (a b : Nat) : Nat :=
  if a > U32_MAX || b > U32_MAX then U64_MAX
  else if U64_MAX - a * a < b * b then U64_MAX
  else a * a + b * b

theorem display_area_saturating_square_sum_exact_and_comm (a b : Nat) :
    satSquareSum a b = min (a * a + b * b) U64_MAX ∧
    satSquareSum a b = satSquareSum b a := by
  have hmain : ∀ x y : Nat, satSquareSum x y = min (x * x + y * y) U64_MAX := by
    intro x y
    unfold satSquareSum U64_MAX U32_MAX
    split
    · rename_i hbig
      simp only [Bool.or_eq_true, decide_eq_true_eq] at hbig
      have hsq : 18446744073709551615 ≤ x * x + y * y := by
        rcases hbig with hx | hy
        · have hx1 : 4294967296 * 4294967296 ≤ x * x := Nat.mul_le_mul (by omega) (by omega)
          omega
        · have hy1 : 4294967296 * 4294967296 ≤ y * y := Nat.mul_le_mul (by omega) (by omega)
          omega
      omega
    · rename_i hsmall
      simp only [Bool.or_eq_true, decide_eq_true_eq, not_or, Nat.not_lt] at hsmall
      have hxa : x * x ≤ 4294967295 * 4294967295 := Nat.mul_le_mul hsmall.1 hsmall.1
      split <;> omega
  refine ⟨hmain a b, ?_⟩
  rw [hmain a b, hmain b a, Nat.add_comm]

end ProGpuLean.Src.ProGPUWinUI.Windowing
