/-!
  # ProGpuLean.Core.Models.PlacementAndCoverage
-/

namespace ProGpuLean.Core.Models.PlacementAndCoverage

inductive TextRenderingMode where
  | aliased
  | grayscale
  | clearType
  deriving Repr, DecidableEq

/-- Exact integer mirror of `placement::flags` (`placement.rs:225-255`) BEFORE guard:
    `flag = Aliased ? (mvp ? -2 : -1) : ClearType ? (mvp ? 3 : 2) : (mvp ? 1 : 0)`
    `raw = (color ? flag + 8 : flag) + 16 * transfer`. -/
def encodeFlagsRaw (mvp : Bool) (mode : TextRenderingMode) (color : Bool) (transfer : Nat) : Int :=
  let flag : Int := match mode with
    | .aliased   => if mvp then -2 else -1
    | .grayscale => if mvp then 1 else 0
    | .clearType => if mvp then 3 else 2
  (if color then flag + 8 else flag) + 16 * Int.ofNat transfer

structure DecodedFlags where
  mvp      : Bool
  mode     : TextRenderingMode
  color    : Bool
  transfer : Nat
  deriving Repr, DecidableEq

/-- Exact integer mirror of `TextGlyphGeometryCommon.wgsl:57-78` decoder:
    `coverageTransfer = floor(max(raw, 0) / 16)`
    `encoded = raw - coverageTransfer * 16`
    `colorGlyph = encoded > 5` (WGSL `> 5.5` on integers `↔ ≥ 6`)
    `modeFlag = colorGlyph ? encoded - 8 : encoded`
    `aliased = modeFlag < 0`, `clearType = modeFlag ≥ 2`, `mvp = (modeFlag == -2 || modeFlag == 1 || modeFlag == 3)`. -/
def decodeFlagsWgsl (raw : Int) : DecodedFlags :=
  let ct : Nat := if raw ≤ 0 then 0 else (raw.toNat) / 16
  let encoded : Int := raw - 16 * Int.ofNat ct
  let colorGlyph : Bool := decide (encoded ≥ 6)
  let mf : Int := if colorGlyph then encoded - 8 else encoded
  let mode : TextRenderingMode :=
    if mf < 0 then .aliased
    else if mf ≥ 2 then .clearType
    else .grayscale
  let mvp : Bool := mf == -2 || mf == 1 || mf == 3
  { mvp := mvp, mode := mode, color := colorGlyph, transfer := ct }

end ProGpuLean.Core.Models.PlacementAndCoverage
