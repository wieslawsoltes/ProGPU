import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsMediaAudioVideo : List LawEntry := [
  { theoremName := "ProGpuLean.Runtime.media_split_timestamp_exact"
    subsystem   := "Runtime/Media"
    sourceFile  := "src/ProGPU.Media/Audio/MediaPcmTimelineMath.cs"
    sourceLines := "L58-L81"
    summary     := "Overflow-safe split frame-to-microsecond formula equals exact floor(frames * 10^6 / sampleRate)." },
  { theoremName := "ProGpuLean.Runtime.media_boundary_frame_bounded"
    subsystem   := "Runtime/Media"
    sourceFile  := "src/ProGPU.Media/Audio/MediaPcmTimelineMath.cs"
    sourceLines := "L17-L56"
    summary     := "Media boundary frame offset calculation never exceeds maximumFrames." },
  { theoremName := "ProGpuLean.Runtime.media_pcm16_q15_no_int32_overflow"
    subsystem   := "Runtime/Media"
    sourceFile  := "src/ProGPU.Media/Audio/MediaPcm16WideAccumulator.cs"
    sourceLines := "L230-L250"
    summary     := "Q15 audio scaling s * lvl stays strictly within signed Int32 for all s in [-32768, 32767], lvl in [0, 65536]." },
  { theoremName := "ProGpuLean.Runtime.media_clip_trim_conservation"
    subsystem   := "Runtime/Media"
    sourceFile  := "src/ProGPU.Media.Editing/MediaEditing.cs"
    sourceLines := "L1-L90"
    summary     := "Media clip trimStart + trimmedDuration + trimEnd equals exact originalDuration." },
  { theoremName := "ProGpuLean.Runtime.media_splice_append_additive"
    subsystem   := "Runtime/Media"
    sourceFile  := "src/ProGPU.Media.Editing/MediaEditing.cs"
    sourceLines := "L1-L90"
    summary     := "Contiguous clip splice duration is additive under composition concatenation." },
  { theoremName := "ProGpuLean.DirectManaged.android_pcm16_mix_slice_in_bounds"
    subsystem   := "Media/Android"
    sourceFile  := "src/ProGPU.Android.Media/AndroidPcm16Mixer.cs"
    sourceLines := "L63-L104"
    summary     := "AndroidPcm16Mixer enforces channelCount in {1,2} and non-overflowing destination slice bounds." },
  { theoremName := "ProGpuLean.DirectManaged.apple_audio_tap_frame_stride_bounded"
    subsystem   := "Media/Apple"
    sourceFile  := "src/ProGPU.Apple.Media/AppleAudioEffectGraph.cs"
    sourceLines := "L772-L795"
    summary     := "AppleAudioTapFormat bounds channels to 1..=64 and per-frame byte stride to [4, 256]." },
  { theoremName := "ProGpuLean.DirectManaged.linux_media_annexb_expansion_bounded"
    subsystem   := "Media/Linux"
    sourceFile  := "src/ProGPU.Linux.Media/IsoBmffNalAccessUnitReader.cs"
    sourceLines := "L16-L74"
    summary     := "ISO-BMFF to Annex-B NAL expansion is bounded by 4x input size." },
  { theoremName := "ProGpuLean.DirectManaged.linux_media_largest_sample_quarter_cap"
    subsystem   := "Media/Linux"
    sourceFile  := "src/ProGPU.Linux.Media/IsoBmffNalAccessUnitReader.cs"
    sourceLines := "L62-L74"
    summary     := "largestSample <= MaximumAccessUnitBytes/4 guarantees 4x Annex-B output stays within 256 MiB." },
  { theoremName := "ProGpuLean.DirectManaged.media_scene_norm_rect_contained_in_unit"
    subsystem   := "Media/Scene"
    sourceFile  := "src/ProGPU.Media.Scene/MediaVideoPresentation.cs"
    sourceLines := "L466-L477"
    summary     := "ClampNormalizedRect guarantees positive extents contained inside [0, 1]^2." },
  { theoremName := "ProGpuLean.DirectManaged.windows_media_effect_plan_identity_iff"
    subsystem   := "Media/Windows"
    sourceFile  := "src/ProGPU.Windows.Media/WindowsGpuVideoEffectPlan.cs"
    sourceLines := "L13-L52"
    summary     := "WindowsGpuVideoEffectPlan.IsIdentity holds iff color transform is identity and blur == 0." }
]

end ProGpuLean.Registry
