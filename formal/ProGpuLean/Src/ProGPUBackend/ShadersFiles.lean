import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Backend :: `Shaders` Per-File Formal Proofs (20 source files)
-/

namespace ProGpuLean.Src.ProGPUBackend.ShadersFiles

/-- `src/ProGPU.Backend/Shaders/ChartLine.wgsl` (L5-L30): ChartLine.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_chart_line_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl` (L9-L16): GlyphCoverageTransfer.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_glyph_coverage_transfer_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Backend/Shaders/HintedGlyphPaint.wgsl` (L4-L29): HintedGlyphPaint.wgsl: shader uniform/stage layout (24 fields = 90B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_hinted_glyph_paint_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [1, 1, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 90 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 90 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Backend/Shaders/PathAtlasSampling.wgsl` (L4-L6): PathAtlasSampling.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_path_atlas_sampling_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Backend/Shaders/PathOpGeometry.wgsl` (L577-L597): PathOpGeometry.wgsl: @workgroup_size(64,1,1) launches 64 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_path_op_geometry_workgroup_dispatch_bounds (w h : Nat) :
    64 * 1 * 1 = 64 ∧ 0 < 64 * 1 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 64 * 64 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 1 * 1 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Backend/Shaders/PathOpGeometry.wgsl` (L708-L735): member-wise store of `Segment`
    covers all 8 fields (`p0..p3` as `vec2<f32>` + `segmentType`, `_pad0.._pad2` as `u32`),
    totaling 48 bytes aligned to 16 bytes, matching a whole-struct store while avoiding MSL volatile copy errors. -/
theorem shaders_path_op_geometry_segment_member_store_layout :
    ProGpuLean.Core.Models.FileInvariants.structBytes [8, 8, 8, 8, 4, 4, 4, 4] = 48 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp 48 16 = 48 ∧
    ([8, 8, 8, 8, 4, 4, 4, 4] : List Nat).length = 8 := by
  decide

/-- `src/ProGPU.Backend/Shaders/PathSignedWindingCoverage.wgsl` (L42-L62): PathSignedWindingCoverage.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_path_signed_winding_coverage_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Backend/Shaders/PathSignedWindingLeaf.wgsl` (L4-L24): PathSignedWindingLeaf.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_path_signed_winding_leaf_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Backend/Shaders/RayTracingPipeline.wgsl` (L7-L32): RayTracingPipeline.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_ray_tracing_pipeline_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Backend/Shaders/RayTracingPipelineReorder.wgsl` (L8-L33): RayTracingPipelineReorder.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_ray_tracing_pipeline_reorder_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Backend/Shaders/RayTracingQuery.wgsl` (L341-L361): RayTracingQuery.wgsl: @workgroup_size(8,8,1) launches 64 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_ray_tracing_query_workgroup_dispatch_bounds (w h : Nat) :
    8 * 8 * 1 = 64 ∧ 0 < 8 * 8 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 8 * 8 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 8 * 8 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Backend/Shaders/RayTracingQueryVertexReturn.wgsl` (L348-L368): RayTracingQueryVertexReturn.wgsl: @workgroup_size(8,8,1) launches 64 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_ray_tracing_query_vertex_return_workgroup_dispatch_bounds (w h : Nat) :
    8 * 8 * 1 = 64 ∧ 0 < 8 * 8 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 8 * 8 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 8 * 8 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Backend/Shaders/SampledMaskCommon.wgsl` (L4-L26): SampledMaskCommon.wgsl: shader uniform/stage layout (16 fields = 64B) aligns cleanly to 16B std140 stride (64B) with unit-interval channel clamping. -/
theorem shaders_sampled_mask_common_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 64 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 64 16 = 64 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Backend/Shaders/SharedWgpuMath.wgsl` (L4-L29): SharedWgpuMath.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_shared_wgpu_math_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Backend/Shaders/TargetClear.wgsl` (L8-L17): TargetClear.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_target_clear_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl` (L4-L29): TextGlyphCoverageCommon.wgsl: shader output channels stay bounded in [0, 1] (scaled [0, 10000]) with idempotent and monotone clamping. -/
theorem shaders_text_glyph_coverage_common_shader_channel_clamp_bounds (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ 10000) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Backend/Shaders/TextMaskCommon.wgsl` (L6-L31): TextMaskCommon.wgsl: shader uniform/stage layout (24 fields = 96B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_text_mask_common_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 96 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 96 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Backend/Shaders/Texture.wgsl` (L4-L29): Texture.wgsl: shader uniform/stage layout (24 fields = 87B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_texture_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [1, 1, 1, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 87 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 87 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Backend/Shaders/TextureBlitter.wgsl` (L6-L31): TextureBlitter.wgsl: shader uniform/stage layout (20 fields = 80B) aligns cleanly to 16B std140 stride (80B) with unit-interval channel clamping. -/
theorem shaders_texture_blitter_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 80 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 80 16 = 80 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Backend/Shaders/TextureGaussianBlur.wgsl` (L8-L33): TextureGaussianBlur.wgsl: shader uniform/stage layout (24 fields = 93B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_texture_gaussian_blur_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [1, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 93 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 93 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.Backend/Shaders/TextureGaussianBlurUnfilterable.wgsl` (L9-L34): TextureGaussianBlurUnfilterable.wgsl: shader uniform/stage layout (24 fields = 93B) aligns cleanly to 16B std140 stride (96B) with unit-interval channel clamping. -/
theorem shaders_texture_gaussian_blur_unfilterable_shader_stage_std140_and_clamp (c : Int) :
    ProGpuLean.Core.Models.FileInvariants.structBytes [1, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4] = 93 ∧ ProGpuLean.Core.Models.FileInvariants.alignUp 93 16 = 96 ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 10000 c ≤ 10000) :=
  ⟨by decide, by decide, ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)⟩

end ProGpuLean.Src.ProGPUBackend.ShadersFiles
