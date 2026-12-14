/-!
  # ProGpuLean.Core.Models.ShapingAndScripts
-/

namespace ProGpuLean.Core.Models.ShapingAndScripts

def GLYPH_HANGUL_BASE        : Nat := 268435456     -- 2^28

/-- Pack public flags (`< 8`), internal bits below bit 28 (`< 2^28`), and 2-bit Hangul Jamo
    feature (`< 4`) at bit 28 (`0x30000000`), fixing the `0x1800` vs `0x30000000` mismatch. -/
def packHangulFlags (low28 : Nat) (hangulFeat : Nat) : Nat :=
  low28 + hangulFeat * GLYPH_HANGUL_BASE

def clearHangulFlags (flags : Nat) : Nat :=
  flags % GLYPH_HANGUL_BASE

/-- Non-decreasing list predicate for logical cluster monotonicity. -/
def IsMonotoneClusters : List Nat → Prop
  | [] => True
  | [_] => True
  | a :: b :: rest => a ≤ b ∧ IsMonotoneClusters (b :: rest)

end ProGpuLean.Core.Models.ShapingAndScripts
