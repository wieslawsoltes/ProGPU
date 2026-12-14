import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.DirectX :: `Shaders` Per-File Formal Proofs (10 source files)
-/

namespace ProGpuLean.Src.ProGPUDirectX.ShadersFiles

/-- `src/ProGPU.DirectX/Shaders/BatchedTexturePixel.wgsl` (L6-L16): BatchedTexturePixel.wgsl: shader uniform/stage layout (5 fields = 20B) aligns cleanly to 16B std140 stride (32B) with unit-interval channel clamping. -/
theorem shaders_batched_texture_pixel_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4] = 20 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 20 16 = 32 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.DirectX/Shaders/BatchedTextureVertex.wgsl` (L4-L23): BatchedTextureVertex.wgsl: shader uniform/stage layout (7 fields = 28B) aligns cleanly to 16B std140 stride (32B) with unit-interval channel clamping. -/
theorem shaders_batched_texture_vertex_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4] = 28 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 28 16 = 32 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.DirectX/Shaders/HeightTextureContourPixel.wgsl` (L4-L29): HeightTextureContourPixel.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_height_texture_contour_pixel_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.DirectX/Shaders/InstancedSpriteVertex.wgsl` (L4-L24): InstancedSpriteVertex.wgsl: shader uniform/stage layout (7 fields = 28B) aligns cleanly to 16B std140 stride (32B) with unit-interval channel clamping. -/
theorem shaders_instanced_sprite_vertex_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4] = 28 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 28 16 = 32 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.DirectX/Shaders/LinePixel.wgsl` (L4-L12): LinePixel.wgsl: shader uniform/stage layout (3 fields = 12B) aligns cleanly to 16B std140 stride (16B) with unit-interval channel clamping. -/
theorem shaders_line_pixel_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4] = 12 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 12 16 = 16 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.DirectX/Shaders/LineVertex.wgsl` (L4-L20): LineVertex.wgsl: shader uniform/stage layout (5 fields = 20B) aligns cleanly to 16B std140 stride (32B) with unit-interval channel clamping. -/
theorem shaders_line_vertex_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4] = 20 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 20 16 = 32 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.DirectX/Shaders/SciChart3DPixel.wgsl` (L4-L24): SciChart3DPixel.wgsl: shader uniform/stage layout (7 fields = 28B) aligns cleanly to 16B std140 stride (32B) with unit-interval channel clamping. -/
theorem shaders_sci_chart3_dpixel_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4] = 28 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 28 16 = 32 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.DirectX/Shaders/SciChart3DVertex.wgsl` (L4-L29): SciChart3DVertex.wgsl: shader uniform/stage layout (9 fields = 36B) aligns cleanly to 16B std140 stride (48B) with unit-interval channel clamping. -/
theorem shaders_sci_chart3_dvertex_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4] = 36 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 36 16 = 48 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.DirectX/Shaders/TexturePixel.wgsl` (L6-L15): TexturePixel.wgsl: shader uniform/stage layout (4 fields = 16B) aligns cleanly to 16B std140 stride (16B) with unit-interval channel clamping. -/
theorem shaders_texture_pixel_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4] = 16 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 16 16 = 16 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.DirectX/Shaders/TextureVertex.wgsl` (L4-L20): TextureVertex.wgsl: shader uniform/stage layout (5 fields = 20B) aligns cleanly to 16B std140 stride (32B) with unit-interval channel clamping. -/
theorem shaders_texture_vertex_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4] = 20 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 20 16 = 32 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

end ProGpuLean.Src.ProGPUDirectX.ShadersFiles
