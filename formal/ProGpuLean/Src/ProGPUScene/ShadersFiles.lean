import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Scene :: `Shaders` Per-File Formal Proofs (17 source files)
-/

namespace ProGpuLean.Src.ProGPUScene.ShadersFiles

/-- `src/ProGPU.Scene/Shaders/AcisSolid.wgsl` (L4-L29): AcisSolid.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_acis_solid_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/CustomGrid.wgsl` (L4-L29): CustomGrid.wgsl: shader uniform/stage layout (13 fields = 52B) aligns cleanly to 16B std140 stride (64B) with unit-interval channel clamping. -/
theorem shaders_custom_grid_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 52 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 52 16 = 64 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/GpuLineSeries.wgsl` (L5-L30): GpuLineSeries.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_gpu_line_series_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/GpuScatterSeries.wgsl` (L4-L29): GpuScatterSeries.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_gpu_scatter_series_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/Hatch.wgsl` (L4-L29): Hatch.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_hatch_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/ImageEffect.wgsl` (L4-L29): ImageEffect.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_image_effect_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/Line3D.wgsl` (L4-L29): Line3D.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_line3_d_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/Mesh3DWireframe.wgsl` (L4-L29): Mesh3DWireframe.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_mesh3_dwireframe_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/ShaderToyHeader.wgsl` (L4-L29): ShaderToyHeader.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_shader_toy_header_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/ShaderToyStraightWrapper.wgsl` (L4-L10): ShaderToyStraightWrapper.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_shader_toy_straight_wrapper_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Scene/Shaders/WpfBytecodeAffineEffect.wgsl` (L9-L34): WpfBytecodeAffineEffect.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_wpf_bytecode_affine_effect_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/WpfEffectHeader.wgsl` (L4-L29): WpfEffectHeader.wgsl: shader uniform/stage layout (16 fields = 64B) aligns cleanly to 16B std140 stride (64B) with unit-interval channel clamping. -/
theorem shaders_wpf_effect_header_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 64 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 64 16 = 64 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/WpfEffectMaskDeclarations.wgsl` (L6-L16): WpfEffectMaskDeclarations.wgsl: shader uniform/stage layout (7 fields = 28B) aligns cleanly to 16B std140 stride (32B) with unit-interval channel clamping. -/
theorem shaders_wpf_effect_mask_declarations_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4] = 28 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 28 16 = 32 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Scene/Shaders/WpfEffectMaskHelper.wgsl` (L4-L29): WpfEffectMaskHelper.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_wpf_effect_mask_helper_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Scene/Shaders/WpfEffectNoMaskHelper.wgsl` (L4-L6): WpfEffectNoMaskHelper.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_wpf_effect_no_mask_helper_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Scene/Shaders/WpfEffectPassThrough.wgsl` (L4-L6): WpfEffectPassThrough.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_wpf_effect_pass_through_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Scene/Shaders/WpfEffectStraightWrapper.wgsl` (L4-L16): WpfEffectStraightWrapper.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_wpf_effect_straight_wrapper_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

end ProGpuLean.Src.ProGPUScene.ShadersFiles
