/-!
  # ProGpuLean.Core.Models.TextModel
-/

namespace ProGpuLean.Core.Models.TextModel

def BIDI_MAX_DEPTH         : Nat := 125

/-- UAX #9 Rule I1/I2 level increment (`bidi/resolve.rs`):
    even level + R/AN/EN adds `1` or `2`; odd level + L/EN/AN adds `1`.
    Under the single-paragraph precondition (`level ≤ 125`), resulting level is ALWAYS `≤ 126 < 127`,
    proving ZERO signed `i8` overflow! -/
def bidiResolveImplicit (level : Nat) (add : Nat) : Nat :=
  if level % 2 == 0 then level + min add 2
  else level + min add 1

/-- Maximum valid resolved UAX #9 BiDi level after rules I1/I2 (`MAX_DEPTH = 125` + `1` = `126`).
    Note: C++ `progpu_native_text_visual_order.cpp` and Rust `native_layout/visual.rs` previously
    rejected level `126`, violating `bidi_implicit_no_i8_overflow`. -/
def BIDI_MAX_RESOLVED_LEVEL : Nat := 126

end ProGpuLean.Core.Models.TextModel
