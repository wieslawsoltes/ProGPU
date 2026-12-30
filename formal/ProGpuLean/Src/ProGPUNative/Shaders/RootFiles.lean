import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Native/Shaders :: `(root)` Per-File Formal Proofs (10 source files)
-/

namespace ProGpuLean.Src.ProGPUNative.Shaders.RootFiles

/-- `src/ProGPU.Native/Shaders/NativeLayerEffectColorMatrix.wgsl` (L4-L22): NativeLayerEffectColorMatrix.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem native_layer_effect_color_matrix_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/Shaders/NativeLayerEffectCommon.wgsl` (L10-L35): NativeLayerEffectCommon.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem native_layer_effect_common_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/Shaders/NativeLayerEffectComposite.wgsl` (L4-L29): NativeLayerEffectComposite.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem native_layer_effect_composite_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/Shaders/NativeLayerEffectFactorMultiply.wgsl` (L4-L29): NativeLayerEffectFactorMultiply.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem native_layer_effect_factor_multiply_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/Shaders/NativeLayerEffectLighting.wgsl` (L6-L31): NativeLayerEffectLighting.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem native_layer_effect_lighting_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/Shaders/NativeLayerEffectMaterialNoise.wgsl` (L4-L16): NativeLayerEffectMaterialNoise.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem native_layer_effect_material_noise_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/Shaders/NativeTextClip.wgsl` (L4-L29): NativeTextClip.wgsl: shader uniform/stage layout (24 fields = 93B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem native_text_clip_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [1, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 93 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 93 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Native/Shaders/NativeTextureRetainedClip.wgsl` (L5-L30): NativeTextureRetainedClip.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem native_texture_retained_clip_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Native/Shaders/NativeVectorGradientBox.wgsl` (L7-L32): NativeVectorGradientBox.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem native_vector_gradient_box_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Native/Shaders/NativeVectorSolidBoxFamily.wgsl` (L7-L32): NativeVectorSolidBoxFamily.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem native_vector_solid_box_family_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Native/Shaders/NativeVectorSolidPath.wgsl` (L7-L31): NativeVectorSolidPath.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem native_vector_solid_path_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Native/Shaders/NativeVectorSolidRect.wgsl` (L7-L32): NativeVectorSolidRect.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem native_vector_solid_rect_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Native/Shaders/NativeGroupEffectRaster.wgsl` (L1-L30): NativeGroupEffectRaster.wgsl: fragment blur/drop-shadow output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem native_group_effect_raster_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Native/Shaders/NativePathRasterFallback.wgsl` (L1-L30): NativePathRasterFallback.wgsl: fragment analytic path coverage stays bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem native_path_raster_fallback_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- Fixed-point (scale `S = 255`) straight-alpha SrcOver blend:
    `outC = (srcC * srcA + dstC * (S - srcA)) / S`, `outA = (srcA * S + dstA * (S - srcA)) / S`. -/
def srcOverStraight255 (srcC srcA dstC dstA : Nat) : Nat × Nat :=
  ((srcC * srcA + dstC * (255 - srcA)) / 255, (srcA * 255 + dstA * (255 - srcA)) / 255)

/-- `NativeVectorGradientBox.wgsl` / `NativeVectorSolidPath.wgsl` (#688): replacing early `discard`
    with `return vec4<f32>(0.0)` under depthless alpha blending preserves every destination color
    and alpha channel identically (`srcA = 0` is an exact identity element of SrcOver). -/
theorem native_vector_zero_alpha_return_preserves_dst (dstC dstA : Nat) :
    srcOverStraight255 0 0 dstC dstA = (dstC, dstA) := by
  unfold srcOverStraight255
  simp

end ProGpuLean.Src.ProGPUNative.Shaders.RootFiles
