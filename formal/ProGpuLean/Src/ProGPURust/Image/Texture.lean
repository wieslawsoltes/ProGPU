/-!
  # ProGpuLean.Src.ProGPURust.Image.Texture
-/

namespace ProGpuLean.Src.ProGPURust.Image.Texture

def readbackPitch (w : Nat) : Nat := ((w * 4 + 255) / 256) * 256

theorem texture_readback_pitch_256_aligned_and_covers_rows (w h : Nat) :
    readbackPitch w % 256 = 0 ∧
    w * 4 ≤ readbackPitch w ∧
    readbackPitch w < w * 4 + 256 ∧
    w * 4 * h ≤ readbackPitch w * h := by
  unfold readbackPitch
  refine ⟨by omega, by omega, by omega, Nat.mul_le_mul_right h (by omega)⟩

end ProGpuLean.Src.ProGPURust.Image.Texture
