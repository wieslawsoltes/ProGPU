/-!
  # ProGpuLean.Src.ProGPURust.Font.ManagedVariations
-/

namespace ProGpuLean.Src.ProGPURust.Font.ManagedVariations

def dsimBytes (packed : Nat) : Nat := ((packed &&& 0x30) >>> 4) + 1
def dsimBits (packed : Nat) : Nat := (packed &&& 15) + 1

theorem delta_index_map_header_width_and_clamp_bounds (packed idx len : Nat) (hlen : 1 ≤ len) :
    1 ≤ dsimBytes packed ∧ dsimBytes packed ≤ 4 ∧
    1 ≤ dsimBits packed ∧ dsimBits packed ≤ 16 ∧
    min idx (len - 1) < len := by
  unfold dsimBytes dsimBits
  have hb1 : ((packed &&& 0x30) >>> 4) ≤ 3 := by
    have h1 : (packed &&& 0x30) ≤ 48 := Nat.and_le_right
    rw [Nat.shiftRight_eq_div_pow]
    omega
  have hb2 : (packed &&& 15) ≤ 15 := Nat.and_le_right
  omega

end ProGpuLean.Src.ProGPURust.Font.ManagedVariations
