/-!
  # ProGpuLean.Src.SkiaSharp.Root
-/

namespace ProGpuLean.Src.SkiaSharp.Root

-- 33. src/SkiaSharp (`SKColor.cs:L109-157`)
def hexNibbleValid (a r g b : Int) : Bool :=
  decide (0 ≤ a) && decide (0 ≤ r) && decide (0 ≤ g) && decide (0 ≤ b)

def expandHexNibble (n : Nat) : Nat := n * 17

theorem skiasharp_hex_nibble_expand_exact_8bit (n : Nat) (h : n ≤ 15) :
    expandHexNibble n = n * 16 + n ∧ expandHexNibble n ≤ 255 := by
  unfold expandHexNibble
  omega

theorem skiasharp_nibble_sign_guard_iff (a r g b : Int) :
    hexNibbleValid a r g b = true ↔ 0 ≤ a ∧ 0 ≤ r ∧ 0 ≤ g ∧ 0 ≤ b := by
  unfold hexNibbleValid
  simp [and_assoc]

end ProGpuLean.Src.SkiaSharp.Root
