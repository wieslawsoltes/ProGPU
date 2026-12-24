/-!
  # ProGpuLean.Src.ProGPURust.NativeGeometry.RootPart02
-/

namespace ProGpuLean.Src.ProGPURust.NativeGeometry.RootPart02

theorem segment_flags_xor1_involution_preserves_round_bit (flags : Nat) (hf : flags < 4) :
    (flags ^^^ 1) < 4 ∧ ((flags ^^^ 1) ^^^ 1) = flags ∧ ((flags ^^^ 1) &&& 2) = (flags &&& 2) := by
  have hcases : flags = 0 ∨ flags = 1 ∨ flags = 2 ∨ flags = 3 := by omega
  rcases hcases with rfl | rfl | rfl | rfl <;> decide

end ProGpuLean.Src.ProGPURust.NativeGeometry.RootPart02
