/-!
  # ProGpuLean.Src.ProGPUAppleMedia.Root
-/

namespace ProGpuLean.Src.ProGPUAppleMedia.Root

-- 3. src/ProGPU.Apple.Media (`AppleAudioEffectGraph.cs:L772-795`)
def appleAudioTapValid (sampleRate ch : Nat) : Bool :=
  (8000 ≤ sampleRate && sampleRate ≤ 768000) && (1 ≤ ch && ch ≤ 64)

theorem apple_audio_tap_frame_stride_bounded (sr ch : Nat)
    (h : appleAudioTapValid sr ch = true) :
    4 ≤ ch * 4 ∧ ch * 4 ≤ 256 := by
  unfold appleAudioTapValid at h
  simp only [Bool.and_eq_true, decide_eq_true_eq] at h
  omega

end ProGpuLean.Src.ProGPUAppleMedia.Root
