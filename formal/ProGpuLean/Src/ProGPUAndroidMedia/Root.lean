/-!
  # ProGpuLean.Src.ProGPUAndroidMedia.Root
-/

namespace ProGpuLean.Src.ProGPUAndroidMedia.Root

-- 2. src/ProGPU.Android.Media (`AndroidPcm16Mixer.cs:L63-104`)
def androidPcmValidChannels (ch : Nat) : Bool := ch == 1 || ch == 2

theorem android_pcm16_mix_slice_in_bounds (ch dstFrameOff srcLen dstLen : Nat)
    (hch : androidPcmValidChannels ch = true)
    (hoff : dstFrameOff * ch ≤ dstLen)
    (hsrc : srcLen ≤ dstLen - dstFrameOff * ch) :
    1 ≤ ch ∧ ch ≤ 2 ∧ dstFrameOff * ch + srcLen ≤ dstLen := by
  unfold androidPcmValidChannels at hch
  simp only [Bool.or_eq_true, beq_iff_eq] at hch
  omega

/-- `src/ProGPU.Android.Media/AndroidMediaCodecCompositionExportProvider.cs` &
    `AndroidMediaCompositionThumbnailProvider.cs`: legacy Android providers fail closed
    whenever `hasComputeGraph = true`. -/
theorem android_legacy_media_providers_reject_compute_graph (baseOk hasComputeGraph : Bool) :
    hasComputeGraph = true → (baseOk && !hasComputeGraph) = false := by
  intro h
  simp [h]

end ProGpuLean.Src.ProGPUAndroidMedia.Root
