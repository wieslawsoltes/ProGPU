/-!
  # ProGpuLean.Src.ProGPUMedia.Audio
-/

namespace ProGpuLean.Src.ProGPUMedia.Audio

def microsecondsPerSecond : Nat := 1000000

/-- Overflow-safe split timestamp calculation (`MediaPcmTimelineMath.cs:58-81`):
    `(f / sr) * 10^6 + ((f % sr) * 10^6) / sr = (f * 10^6) / sr` for all `f : Nat, sr > 0`! -/
def splitFrameTimestampUs (frames sampleRate : Nat) : Nat :=
  (frames / sampleRate) * microsecondsPerSecond + ((frames % sampleRate) * microsecondsPerSecond) / sampleRate

theorem media_split_timestamp_exact (frames sampleRate : Nat) (hSr : sampleRate > 0) :
    splitFrameTimestampUs frames sampleRate = (frames * microsecondsPerSecond) / sampleRate := by
  unfold splitFrameTimestampUs
  have hDivMod : sampleRate * (frames / sampleRate) + frames % sampleRate = frames :=
    Nat.div_add_mod frames sampleRate
  have hMul : frames * microsecondsPerSecond =
      (frames % sampleRate) * microsecondsPerSecond + ((frames / sampleRate) * microsecondsPerSecond) * sampleRate := by
    calc frames * microsecondsPerSecond
        = (sampleRate * (frames / sampleRate) + frames % sampleRate) * microsecondsPerSecond := by rw [hDivMod]
      _ = sampleRate * (frames / sampleRate) * microsecondsPerSecond + (frames % sampleRate) * microsecondsPerSecond := by rw [Nat.add_mul]
      _ = (frames % sampleRate) * microsecondsPerSecond + sampleRate * ((frames / sampleRate) * microsecondsPerSecond) := by
            rw [Nat.add_comm, Nat.mul_assoc]
      _ = (frames % sampleRate) * microsecondsPerSecond + ((frames / sampleRate) * microsecondsPerSecond) * sampleRate := by
            rw [Nat.mul_comm sampleRate]
  rw [hMul, Nat.add_mul_div_right _ _ hSr, Nat.add_comm]

/-- Boundary frame offset clamped to `maxFrames` (`MediaPcmTimelineMath.cs:17-56`). -/
def boundaryFrameOffset (deltaUs sampleRate maxFrames : Nat) : Nat :=
  if sampleRate = 0 ∨ deltaUs = 0 then 0
  else min maxFrames ((deltaUs * sampleRate + microsecondsPerSecond - 1) / microsecondsPerSecond)

theorem media_boundary_frame_bounded (deltaUs sampleRate maxFrames : Nat) :
    boundaryFrameOffset deltaUs sampleRate maxFrames ≤ maxFrames := by
  unfold boundaryFrameOffset
  split <;> omega

/-- Branchless Q15 SIMD truncation-toward-zero (`MediaPcm16WideAccumulator.cs:231-249`):
    for all `s ∈ [-32768, 32767]` and `lvl ∈ [0, 65536]`, `p = s * lvl` stays within `Int32`
    (`[-2^31, 2^31 - 1]`) and `truncDiv(p, 32768)` is exact without overflow! -/
theorem media_pcm16_q15_no_int32_overflow (s lvl : Int)
    (hs1 : -32768 ≤ s) (hs2 : s ≤ 32767) (hl1 : 0 ≤ lvl) (hl2 : lvl ≤ 65536) :
    -2147483648 ≤ s * lvl ∧ s * lvl ≤ 2147483647 := by
  constructor
  · have h1 : (-32768 : Int) * lvl ≤ s * lvl := Int.mul_le_mul_of_nonneg_right hs1 hl1
    have h2 : (-32768 : Int) * 65536 ≤ (-32768 : Int) * lvl := by omega
    omega
  · have h1 : s * lvl ≤ (32767 : Int) * lvl := Int.mul_le_mul_of_nonneg_right hs2 hl1
    have h2 : (32767 : Int) * lvl ≤ (32767 : Int) * 65536 := by omega
    omega

end ProGpuLean.Src.ProGPUMedia.Audio
