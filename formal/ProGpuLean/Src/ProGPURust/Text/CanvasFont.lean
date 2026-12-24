/-!
  # ProGpuLean.Src.ProGPURust.Text.CanvasFont
-/

namespace ProGpuLean.Src.ProGPURust.Text.CanvasFont

def decodeSurrogatePair (hi lo : Nat) : Nat :=
  0x10000 + (hi - 0xD800) * 1024 + (lo - 0xDC00)

theorem canvas_font_utf16_surrogate_decode_bijection (hi lo : Nat)
    (hhi : 0xD800 ≤ hi ∧ hi ≤ 0xDBFF) (hlo : 0xDC00 ≤ lo ∧ lo ≤ 0xDFFF) :
    let cp := decodeSurrogatePair hi lo
    0x10000 ≤ cp ∧ cp ≤ 0x10FFFF ∧
    0xD800 + (cp - 0x10000) / 1024 = hi ∧
    0xDC00 + (cp - 0x10000) % 1024 = lo := by
  unfold decodeSurrogatePair
  omega

end ProGpuLean.Src.ProGPURust.Text.CanvasFont
