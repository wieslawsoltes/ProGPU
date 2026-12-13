import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsPhase8B3MediaAudioVideo : List LawEntry := [
  { theoremName := "ProGpuLean.Media.Playback.timed_cue_half_open_and_bsearch_halves"
    subsystem   := "Media"
    sourceFile  := "src/ProGPU.Media/Playback/MediaTimedCueTimeline.cs"
    sourceLines := "L278-L337"
    summary     := "MediaTimedCueTimeline rejects zero-duration cues and binary search midpoint low+((high-low)>>1) strictly halves [low, high)." },
  { theoremName := "ProGpuLean.Media.Editing.aac_timeline_clip_duration_partition_conserved"
    subsystem   := "Media"
    sourceFile  := "src/ProGPU.Media/Editing/IsoBmffPreciseAacTimelinePlanner.cs"
    sourceLines := "L137-L150"
    summary     := "ISO-BMFF precise AAC timeline planner partitions clipDuration into non-negative leading + audible + trailing == clipDuration." },
  { theoremName := "ProGpuLean.Media.Graphics.planar_420_chroma_ceil_dim_bounds"
    subsystem   := "Media"
    sourceFile  := "src/ProGPU.Media/Graphics/ExternalPlanarMediaGpuFrame.cs"
    sourceLines := "L32-L50"
    summary     := "4:2:0 planar chroma ceiling dimensions (dim+1)/2 satisfy dim <= 2*chroma <= dim+1 and 1 <= chroma <= dim for dim >= 1." },
  { theoremName := "ProGpuLean.Media.Containers.isobmff_try_read_box_containment_and_progress"
    subsystem   := "Media"
    sourceFile  := "src/ProGPU.Media/Containers/IsoBmffDemuxer.cs"
    sourceLines := "L847-L899"
    summary     := "ISO-BMFF TryReadBox framing guard ensures position+8 <= payloadStart <= boxEnd <= parentEnd with strict >= 8B progress." },
  { theoremName := "ProGpuLean.Media.Effects.media_color_transform_identity_fixes_rgb"
    subsystem   := "Media"
    sourceFile  := "src/ProGPU.Media/Effects/MediaVideoGraphEffects.cs"
    sourceLines := "L30-L85"
    summary     := "MediaVideoColorTransform identity 3x4 affine color transform fixes every straight RGB triple identically." },
  { theoremName := "ProGpuLean.Media.Diagnostics.media_diagnostics_empty_baseline_zeroed"
    subsystem   := "Media"
    sourceFile  := "src/ProGPU.Media/Diagnostics/MediaPlaybackDiagnostics.cs"
    sourceLines := "L5-L27"
    summary     := "MediaPlaybackDiagnosticsSnapshot.Empty initializes all frame counters, queue depths, and latency to zero with HardwareDecoded=false." },
  { theoremName := "ProGpuLean.Media.Extensibility.media_provider_comparer_strict_total_fifo"
    subsystem   := "Media"
    sourceFile  := "src/ProGPU.Media/Extensibility/MediaProviderRegistry.cs"
    sourceLines := "L87-L112"
    summary     := "MediaProviderRegistry EntryComparer descending-priority + ascending-sequence order is irreflexive, transitive, and FIFO on ties." },
  { theoremName := "ProGpuLean.AndroidMedia.Shaders.android_media_fragment_preserves_alpha_and_identity"
    subsystem   := "Android Media Shaders"
    sourceFile  := "src/ProGPU.Android.Media/Shaders/AndroidMediaCompositionFragment.glsl"
    sourceLines := "L20-L39"
    summary     := "AndroidMediaCompositionFragment preserves sampled.a unconditionally across every 3x4 RGB color transform and fixes RGB on identity." }
]

end ProGpuLean.Registry
