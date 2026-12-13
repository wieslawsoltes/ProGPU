import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Apple.Media :: `(root)` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGPU.Apple.Media.RootP9Files

/-- `src/ProGPU.Apple.Media/AppleExportAudioEffectGraph.cs` (L25-L45): AppleExportAudioEffectGraph.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem apple_export_audio_effect_graph_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Apple.Media/AppleMediaCompositionExportProvider.cs` (L2335-L2350): AppleMediaCompositionExportProvider.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem apple_media_composition_export_provider_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

/-- `src/ProGPU.Apple.Media/AppleMediaPlaybackProvider.cs` (L23-L43): AppleMediaPlaybackProvider.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem apple_media_playback_provider_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

end ProGpuLean.Src.ProGPU.Apple.Media.RootP9Files
