/-!
  # ProGpuLean.Src.ProGPURust.Font.Resident
-/

namespace ProGpuLean.Src.ProGPURust.Font.Resident

def align4Res (x : Nat) : Nat := ((x + 3) / 4) * 4

theorem sfnt_search_range_identity_and_simd_checksum_comm (n power x a0 a1 a2 a3 : Nat)
    (hp : power ≤ n) (hp2 : n < 2 * power) :
    power * 16 + (n - power) * 16 = n * 16 ∧
    (n - power) * 16 < power * 16 ∧
    align4Res x % 4 = 0 ∧ x ≤ align4Res x ∧
    ((a0 + a2) + (a1 + a3)) % 4294967296 = (a0 + a1 + a2 + a3) % 4294967296 := by
  unfold align4Res
  refine ⟨by omega, by omega, by omega, by omega, ?_⟩
  have hsum : (a0 + a2) + (a1 + a3) = a0 + a1 + a2 + a3 := by omega
  rw [hsum]

end ProGpuLean.Src.ProGPURust.Font.Resident
