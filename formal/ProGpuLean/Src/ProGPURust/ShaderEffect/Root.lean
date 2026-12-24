/-!
  # ProGpuLean.Src.ProGPURust.ShaderEffect.Root
-/

namespace ProGpuLean.Src.ProGPURust.ShaderEffect.Root

/-- D3D9 pixel shader bytecode register type decoding `((tok >>> 28) &&& 7) ||| ((tok >>> 8) &&& 24)`. -/
def d3d9RegType (tok : Nat) : Nat :=
  ((tok / 2 ^ 28) % 8) + ((tok / 2 ^ 11) % 4) * 8

theorem d3d9_reg_type_standard_vectors :
    d3d9RegType 0x80000000 = 0 ∧
    d3d9RegType 0xA0000000 = 2 ∧
    d3d9RegType 0xB0000000 = 3 ∧
    d3d9RegType 0x80000800 = 8 ∧
    d3d9RegType 0xA0000800 = 10 := by
  decide

/-- D3D9 bytecode length validation (`8 ≤ len ≤ 65536 ∧ len % 4 = 0`) implies at least 2 DWORD tokens. -/
theorem d3d9_bytecode_len_valid (len : Nat) (h1 : 8 ≤ len) (h2 : len ≤ 65536) (h3 : len % 4 = 0) :
    2 ≤ len / 4 ∧ len / 4 ≤ 16384 := by
  omega

end ProGpuLean.Src.ProGPURust.ShaderEffect.Root
