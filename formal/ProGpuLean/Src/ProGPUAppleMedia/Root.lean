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

/-- `src/ProGPU.Apple.Media/AppleMediaCompositionExportProvider.cs`: legacy Apple AVFoundation
    export provider fails closed whenever `hasComputeGraph = true`. -/
theorem apple_legacy_media_export_rejects_compute_graph (baseOk hasComputeGraph : Bool) :
    hasComputeGraph = true → (baseOk && !hasComputeGraph) = false := by
  intro h
  simp [h]

end ProGpuLean.Src.ProGPUAppleMedia.Root
