/-!
  # ProGpuLean.Src.ProGPURust.Image.NativeCodec
-/

namespace ProGpuLean.Src.ProGPURust.Image.NativeCodec

/-- GIF89a LZW initial state: `clear = 2^minSize`, `end = clear + 1`, `width = minSize + 1`, `next = clear + 2`.
    Invariant `next < 2^width` is STRICTLY required so `next == (1 << width)` fires to widen codes!
    For `minSize = 1`: `clear = 2, width = 2, next = 4 = 2^2` (VIOLATION — freezes width at 2 forever!). -/
def gifLzwInitOk (minCodeSize : Nat) : Bool :=
  let clear := 2 ^ minCodeSize
  let width := minCodeSize + 1
  let nextCode := clear + 2
  2 ≤ minCodeSize && minCodeSize ≤ 8 && nextCode < 2 ^ width

/-- Every GIF89a `minCodeSize ∈ [2, 8]` satisfies `nextCode < 2^width`; `minCodeSize = 1` violates it! -/
theorem gif_lzw_min_code_size_invariant :
    (∀ m, 2 ≤ m → m ≤ 8 → 2 ^ m + 2 < 2 ^ (m + 1)) ∧
    ¬(2 ^ 1 + 2 < 2 ^ (1 + 1)) := by
  constructor
  · intro m h2 h8
    have hpow : 2 ^ (m + 1) = 2 ^ m + 2 ^ m := by
      rw [Nat.pow_succ]; omega
    have hge4 : 4 ≤ 2 ^ m := by
      have : 2 ^ 2 ≤ 2 ^ m := Nat.pow_le_pow_right (by decide) h2
      exact this
    omega
  · decide

end ProGpuLean.Src.ProGPURust.Image.NativeCodec
