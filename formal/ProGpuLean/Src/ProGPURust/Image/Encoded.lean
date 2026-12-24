/-!
  # ProGpuLean.Src.ProGPURust.Image.Encoded
-/

namespace ProGpuLean.Src.ProGPURust.Image.Encoded

def rlePad2 (bytes : Nat) : Nat := ((bytes + 1) / 2) * 2
def flipRow (h y : Nat) : Nat := h - 1 - y

theorem rle_even_word_pad_and_bottom_up_flip_involution (bytes h y : Nat) (hy : y < h) :
    rlePad2 bytes % 2 = 0 ∧ bytes ≤ rlePad2 bytes ∧ rlePad2 bytes ≤ bytes + 1 ∧
    flipRow h y < h ∧ flipRow h (flipRow h y) = y := by
  unfold rlePad2 flipRow
  omega

end ProGpuLean.Src.ProGPURust.Image.Encoded
