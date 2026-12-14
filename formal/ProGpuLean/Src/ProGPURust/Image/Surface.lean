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
  have h1 : c * a + 127 < (a + 1) * 255 := by
    have : c * a ≤ 255 * a := Nat.mul_le_mul_right a hc
    omega
  have h2 : c * a + 127 < (c + 1) * 255 := by
    have : c * a ≤ c * 255 := Nat.mul_le_mul_left c ha
    omega
  refine ⟨by omega, by omega, by omega, by omega, by simp, by simp; omega, ?_⟩
  split <;> omega

end ProGpuLean.Src.ProGPURust.Image.Surface
