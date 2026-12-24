/-!
  # ProGpuLean.Src.ProGPURust.Image.Surface
-/

namespace ProGpuLean.Src.ProGPURust.Image.Surface

def surfPremul (c a : Nat) : Nat := (c * a + 127) / 255
def surfUnpremul (c a : Nat) : Nat := if a == 0 then 0 else min 255 ((c * 255 + a / 2) / a)

theorem surface_premul_unpremul_u8_bounds_and_endpoints (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    surfPremul c a ≤ a ∧ surfPremul c a ≤ c ∧
    surfPremul c 0 = 0 ∧ surfPremul c 255 = c ∧
    surfUnpremul c 0 = 0 ∧ surfUnpremul c 255 = c ∧ surfUnpremul c a ≤ 255 := by
  unfold surfPremul surfUnpremul
  have h1 : c * a + 127 < (a + 1) * 255 :=
    Nat.lt_of_le_of_lt (Nat.add_le_add_right (Nat.mul_le_mul_right a hc) 127) (by omega)
  have h2 : c * a + 127 < (c + 1) * 255 :=
    Nat.lt_of_le_of_lt (Nat.add_le_add_right (Nat.mul_le_mul_left c ha) 127) (by omega)
  have hd1 : (c * a + 127) / 255 ≤ a := Nat.le_of_lt_succ (Nat.div_lt_of_lt_mul (by omega))
  have hd2 : (c * a + 127) / 255 ≤ c := Nat.le_of_lt_succ (Nat.div_lt_of_lt_mul (by omega))
  refine ⟨hd1, hd2, by omega, by omega, by simp, by simp; omega, ?_⟩
  split <;> omega

end ProGpuLean.Src.ProGPURust.Image.Surface
