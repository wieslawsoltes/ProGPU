/-!
  # ProGpuLean.Src.ProGPURust.Font.ItemVariation
-/

namespace ProGpuLean.Src.ProGPURust.Font.ItemVariation

theorem vvar_delta_index_map_bitfield_split_roundtrip (packed bits : Nat) (_hb : 1 ≤ bits ∧ bits ≤ 16) :
    let outer := packed / (2 ^ bits)
    let inner := packed % (2 ^ bits)
    inner < 2 ^ bits ∧ outer * (2 ^ bits) + inner = packed := by
  dsimp
  have hpos : 0 < 2 ^ bits := Nat.pow_pos (by omega)
  exact ⟨Nat.mod_lt _ hpos, by rw [Nat.mul_comm]; exact Nat.div_add_mod packed (2 ^ bits)⟩

end ProGpuLean.Src.ProGPURust.Font.ItemVariation
