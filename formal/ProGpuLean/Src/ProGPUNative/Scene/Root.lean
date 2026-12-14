/-!
  # ProGpuLean.Src.ProGPUNative.Scene.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Scene.Root

def pathBoolMaxInstructions : Nat := 63

/-- Bit-packed path boolean descriptor (`PROGRAM | SIGNED | WINDING | index`) is injective for `index ≤ 63`. -/
def packPathBoolFlags (isSigned isWinding : Bool) (idx : Nat) : Nat :=
  0x80000000 + (if isSigned then 0x40000000 else 0) + (if isWinding then 0x20000000 else 0) + idx

theorem path_bool_flag_pack_injective (s1 w1 s2 w2 : Bool) (i1 i2 : Nat)
    (hi1 : i1 ≤ pathBoolMaxInstructions) (hi2 : i2 ≤ pathBoolMaxInstructions)
    (heq : packPathBoolFlags s1 w1 i1 = packPathBoolFlags s2 w2 i2) :
    s1 = s2 ∧ w1 = w2 ∧ i1 = i2 := by
  unfold packPathBoolFlags pathBoolMaxInstructions at *
  cases s1 <;> cases w1 <;> cases s2 <;> cases w2 <;> simp at heq ⊢ <;> omega

end ProGpuLean.Src.ProGPUNative.Scene.Root
