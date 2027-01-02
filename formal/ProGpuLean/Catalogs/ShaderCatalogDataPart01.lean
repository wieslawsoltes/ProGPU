import ProGpuLean.Catalogs.ShaderCatalogTypes

namespace ProGpuLean.Catalogs.ShaderCatalogDataPart01
open ProGpuLean.Catalogs.ShaderCatalogTypes

def shaderChunk0 : List ShaderCatalogEntry := [
  ⟨"eng/fixtures/drawing-extension-package-consumer/Shaders/Consumer.wgsl", false, .scene3dRtEffects, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Android.Media/Shaders/AndroidHardwareBufferBlitFragment.glsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUBrowser.RootPart01.browser_media_composition_premul_valid"⟩,
  ⟨"src/ProGPU.Android.Media/Shaders/AndroidHardwareBufferBlitVertex.glsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUBrowser.RootPart01.browser_media_composition_premul_valid"⟩,
  ⟨"src/ProGPU.Android.Media/Shaders/AndroidMediaCompositionFragment.glsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUBrowser.RootPart01.browser_media_composition_premul_valid"⟩,
  ⟨"src/ProGPU.Android.Media/Shaders/AndroidMediaCompositionVertex.glsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUBrowser.RootPart01.browser_media_composition_premul_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/AdvancedBlend.wgsl", false, .blendColor, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.rop3_standard_opcodes_exact"⟩,
  ⟨"src/ProGPU.Backend/Shaders/BinaryGlyphRasterizer.wgsl", false, .textGlyph, 0, 256, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart02.binary_glyph_dual_load_covers_512"⟩,
  ⟨"src/ProGPU.Backend/Shaders/ChartLine.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.chart_scatter_fixed_smoothstep_always_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/ChartScatter.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.chart_scatter_fixed_smoothstep_always_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/ClipCompose.wgsl", false, .vectorPath, 1, 0, 5, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.clip_compose_word_roundtrip"⟩,
  ⟨"src/ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl", false, .textGlyph, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.rgb_transfer_no_underflow"⟩,
  ⟨"src/ProGPU.Backend/Shaders/GlyphRasterizer.wgsl", false, .textGlyph, 0, 256, 5, "ProGpuLean.Src.ProGPUBackend.ShadersPart02.glyph8x8_quantize_monotone"⟩,
  ⟨"src/ProGPU.Backend/Shaders/GlyphRgbComposite.wgsl", false, .textGlyph, 0, 0, 10, "ProGpuLean.Src.ProGPUBackend.ShadersPart02.rgb_subpixel_blend_bounded"⟩,
  ⟨"src/ProGPU.Backend/Shaders/GlyphRgbRasterizer.wgsl", false, .textGlyph, 0, 256, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.glyph_rgb_fir5_preserves_constant"⟩,
  ⟨"src/ProGPU.Backend/Shaders/GroupBlend.wgsl", false, .blendColor, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.unpremultiply_clamped_in_unit"⟩
]

def shaderChunk1 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Backend/Shaders/HintedGlyphPaint.wgsl", false, .textGlyph, 3, 0, 10, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.text_fs_main_chain_fixed_uniform"⟩,
  ⟨"src/ProGPU.Backend/Shaders/LayerEffects.wgsl", false, .effectsFilters, 0, 0, 7, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.layer_effect_clamped_lights_in_bounds"⟩,
  ⟨"src/ProGPU.Backend/Shaders/MipGenerator.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.mip_target_size_pos"⟩,
  ⟨"src/ProGPU.Backend/Shaders/Nv12GpuProcessor.wgsl", false, .textureMediaCharts, 0, 0, 6, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.bt709_luma_weights_sum_unity"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathAtlasSampling.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.clip_compose_alpha_bounded"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathOpGeometry.wgsl", false, .vectorPath, 0, 64, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.fill_rules_orientation_invariant"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathOpRecordFinalizer.wgsl", false, .vectorPath, 0, 1, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.even_odd_implies_non_zero"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathRasterizer.wgsl", false, .vectorPath, 0, 256, 11, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.half_plane_cross_no_i32_overflow"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathRasterizerCommon.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.half_plane_cross_no_i32_overflow"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathSignedWindingCoverage.wgsl", false, .vectorPath, 0, 256, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.fill_rules_orientation_invariant"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathSignedWindingEvaluate.wgsl", false, .vectorPath, 0, 256, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.fill_rules_orientation_invariant"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathSignedWindingLeaf.wgsl", false, .vectorPath, 0, 256, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.half_plane_cross_no_i32_overflow"⟩,
  ⟨"src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl", false, .scene3dRtEffects, 0, 64, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart02.rt_safe_dir_fixed_nonzero_and_sign_preserving"⟩,
  ⟨"src/ProGPU.Backend/Shaders/RayTracingPipeline.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart02.slab_intersect_sound"⟩,
  ⟨"src/ProGPU.Backend/Shaders/RayTracingPipelineReorder.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart02.slab_intersect_sound"⟩
]

def shaderChunk2 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Backend/Shaders/RayTracingQuery.wgsl", false, .scene3dRtEffects, 0, 64, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart02.slab_intersect_sound"⟩,
  ⟨"src/ProGPU.Backend/Shaders/RayTracingQueryVertexReturn.wgsl", false, .scene3dRtEffects, 0, 64, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart02.slab_intersect_sound"⟩,
  ⟨"src/ProGPU.Backend/Shaders/RegisteredMaterialCommon.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.gdi_hatch_coord_lt8"⟩,
  ⟨"src/ProGPU.Backend/Shaders/SampledMaskCommon.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.clip_compose_alpha_bounded"⟩,
  ⟨"src/ProGPU.Backend/Shaders/SharedWgpuMath.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Src.ProGPUScene.Shaders.retained_glyph_branched_cbrt_always_safe"⟩,
  ⟨"src/ProGPU.Backend/Shaders/SlugGlyph.wgsl", false, .textGlyph, 0, 64, 3, "ProGpuLean.Src.ProGPUBackend.SparseStripAndSlugShaders.slug_glyph_band_index_and_stem_boost_bounded"⟩,
  ⟨"src/ProGPU.Backend/Shaders/SparseStripComposite.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.SparseStripAndSlugShaders.sparse_strip_composite_solid_span_flag_and_bounds"⟩,
  ⟨"src/ProGPU.Backend/Shaders/SparseStripCompute.wgsl", false, .vectorPath, 1, 256, 17, "ProGpuLean.Src.ProGPUBackend.SparseStripAndSlugShaders.sparse_strip_compute_tile_pack_bijection_and_overflow_masks"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TargetClear.wgsl", false, .blendColor, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/Text.wgsl", false, .textGlyph, 1, 0, 8, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.text_fs_main_chain_fixed_uniform"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl", false, .textGlyph, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.rgb_transfer_no_underflow"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextGlyphGeometryCommon.wgsl", false, .textGlyph, 0, 0, 0, "ProGpuLean.Src.ProGPURust.Text.Paint.flags_codec_guarded_always_safe"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextMaskCommon.wgsl", false, .textGlyph, 2, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.clip_compose_alpha_bounded"⟩,
  ⟨"src/ProGPU.Backend/Shaders/Texture.wgsl", false, .textureMediaCharts, 3, 0, 18, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.catmull_rom_partition_of_unity"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextureBlitter.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextureGaussianBlur.wgsl", false, .effectsFilters, 0, 0, 2, "ProGpuLean.Src.ProGPUCompute.ShadersPart03.box_blur_avg_preserves_premul"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextureGaussianBlurUnfilterable.wgsl", false, .effectsFilters, 0, 0, 2, "ProGpuLean.Src.ProGPUCompute.ShadersPart03.box_blur_avg_preserves_premul"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl", false, .textureMediaCharts, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.catmull_rom_partition_of_unity"⟩
]

def shaderChunk3 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Backend/Shaders/TextureLayerCompositor.wgsl", false, .blendColor, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/Vector.wgsl", false, .vectorPath, 2, 0, 25, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.gradient_spread_in_unit"⟩,
  ⟨"src/ProGPU.Browser/Shaders/BrowserMediaComposition.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Src.ProGPUBrowser.RootPart01.browser_media_composition_premul_valid"⟩,
  ⟨"src/ProGPU.Browser/Shaders/BrowserSmoke.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Src.ProGPUBrowser.RootPart01.browser_media_composition_premul_valid"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ArithmeticComposite.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart01.arithmetic_composite_enforces_premul"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ColorTable.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart02.color_table_index_in_bounds"⟩,
  ⟨"src/ProGPU.Compute/Shaders/CombinedBlurHorizontal.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart03.box_blur_avg_preserves_premul"⟩,
  ⟨"src/ProGPU.Compute/Shaders/CombinedBlurVertical.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart03.box_blur_avg_preserves_premul"⟩,
  ⟨"src/ProGPU.Compute/Shaders/DisplacementMap.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart02.disp_offset_neutral"⟩,
  ⟨"src/ProGPU.Compute/Shaders/DropShadow.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart02.drop_shadow_fixed_always_positive"⟩,
  ⟨"src/ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart01.gaussian_blur_recurrence_exact"⟩,
  ⟨"src/ProGPU.Compute/Shaders/GaussianBlurVertical.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart01.gaussian_blur_recurrence_exact"⟩,
  ⟨"src/ProGPU.Compute/Shaders/GroupDropShadowCompose.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart01.pd_src_over_valid"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ImageBlend.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart01.pd_src_over_valid"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ImageLighting.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart03.image_lighting_fixed_always_safe"⟩
]

end ProGpuLean.Catalogs.ShaderCatalogDataPart01
