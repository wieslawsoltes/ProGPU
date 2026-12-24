import ProGpuLean.Core.Models.ShapingAndScripts

/-!
  # ProGpuLean.Src.ProGPUNative.Text.Shaping
-/

namespace ProGpuLean.Src.ProGPUNative.Text.Shaping
open ProGpuLean.Core.Models.ShapingAndScripts

def GLYPH_LIG_COMP_SHIFT     : Nat := 11            -- bits [11..19): 0x0007F800

def GLYPH_HANGUL_SHIFT       : Nat := 28            -- bits [28..30): 0x30000000

def unpackHangulFeat (flags : Nat) : Nat :=
  (flags / GLYPH_HANGUL_BASE) % 4

/-- **Hangul Flag Bit-Disjointness & Lossless Clear Theorem**:
    Storing the 2-bit Hangul feature (`ljmo=1, vjmo=2, tjmo=3`) at bit 28 (`0x30000000`)
    unpacks losslessly, fits in `u32`, never collides with bits `[0..28)` (including public
    flags `0..=7` and `fallback_ligature_component` `0x0007F800`), and clearing restores
    exact low bits. -/
theorem hangul_flags_disjoint_and_roundtrip (low28 hangulFeat : Nat)
    (hlow : low28 < GLYPH_HANGUL_BASE) (hfeat : hangulFeat < 4) :
    let w := packHangulFlags low28 hangulFeat
    unpackHangulFeat w = hangulFeat ∧
    clearHangulFlags w = low28 ∧
    w < 4294967296 := by
  unfold packHangulFlags unpackHangulFeat clearHangulFlags GLYPH_HANGUL_BASE at *
  omega

/-- Exact `BottomToTop` cursive advance adjustment matching `OpenTypeShaping.wgsl`:
    `advanceY = entryY + currentOffsetY`. -/
def gposCursiveBottomToTopAdvanceY (entryY currentOffsetY : Int) : Int :=
  entryY + currentOffsetY

theorem gpos_cursive_btt_includes_offset (entryY currentOffsetY : Int) :
    gposCursiveBottomToTopAdvanceY entryY currentOffsetY - currentOffsetY = entryY := by
  unfold gposCursiveBottomToTopAdvanceY
  omega

end ProGpuLean.Src.ProGPUNative.Text.Shaping
