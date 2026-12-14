/-!
  # ProGpuLean.Src.ProGPURust.NativeGeometry.SemanticStroke
-/

namespace ProGpuLean.Src.ProGPURust.NativeGeometry.SemanticStroke

def dashEvenCount (n : Nat) : Nat := n * (if n % 2 == 0 then 1 else 2)

theorem dash_even_expansion_strictly_alternates_parity (n i : Nat) (hn : 0 < n) :
    let c := dashEvenCount n
    0 < c ∧ c % 2 = 0 ∧ ((i + 1) % c) % 2 ≠ i % 2 := by
  unfold dashEvenCount
  by_cases hp : n % 2 = 0
  · simp only [hp, beq_self_eq_true, ↓reduceIte, Nat.mul_one]
    have h2 : 2 ∣ n := Nat.dvd_of_mod_eq_zero hp
    rcases h2 with ⟨k, rfl⟩
    refine ⟨by omega, ?_, ?_⟩
    · simp [Nat.mul_mod_right]
    · have hm : ((i + 1) % (2 * k)) % 2 = (i + 1) % 2 := Nat.mod_mul_right_mod (i + 1) 2 k
      rw [hm]; omega
  · have hpF : (n % 2 == 0) = false := by simp [hp]
    simp only [hpF, Bool.false_eq_true, ↓reduceIte]
    refine ⟨by omega, ?_, ?_⟩
    · simp [Nat.mul_mod_left]
    · have hm : ((i + 1) % (n * 2)) % 2 = (i + 1) % 2 := Nat.mod_mul_left_mod (i + 1) n 2
      rw [hm]; omega

end ProGpuLean.Src.ProGPURust.NativeGeometry.SemanticStroke
