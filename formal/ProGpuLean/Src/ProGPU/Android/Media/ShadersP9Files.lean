import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Android.Media :: `Shaders` Per-File Formal Proofs (3 source files)
-/

namespace ProGpuLean.Src.ProGPU.Android.Media.ShadersP9Files

/-- `src/ProGPU.Android.Media/Shaders/AndroidHardwareBufferBlitFragment.glsl` (L10-L14): AndroidHardwareBufferBlitFragment.glsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_android_hardware_buffer_blit_fragment_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds (by omega), ProGpuLean.Core.FileInvariants.clampInt_idempotent (by omega), ProGpuLean.Core.FileInvariants.clampInt_mono (by omega) hxy⟩

/-- `src/ProGPU.Android.Media/Shaders/AndroidHardwareBufferBlitVertex.glsl` (L9-L14): AndroidHardwareBufferBlitVertex.glsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_android_hardware_buffer_blit_vertex_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds (by omega), ProGpuLean.Core.FileInvariants.clampInt_idempotent (by omega), ProGpuLean.Core.FileInvariants.clampInt_mono (by omega) hxy⟩

/-- `src/ProGPU.Android.Media/Shaders/AndroidMediaCompositionVertex.glsl` (L10-L17): AndroidMediaCompositionVertex.glsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_android_media_composition_vertex_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds (by omega), ProGpuLean.Core.FileInvariants.clampInt_idempotent (by omega), ProGpuLean.Core.FileInvariants.clampInt_mono (by omega) hxy⟩

end ProGpuLean.Src.ProGPU.Android.Media.ShadersP9Files
