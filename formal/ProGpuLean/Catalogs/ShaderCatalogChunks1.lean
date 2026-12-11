import ProGpuLean.Catalogs.ShaderCatalogTypes

namespace ProGpuLean.Shaders

def shaderChunk0 : List ShaderCatalogEntry := [
  ⟨"eng/fixtures/drawing-extension-package-consumer/Shaders/Consumer.wgsl", false, .scene3dRtEffects, 0, 0, 2, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Android.Media/Shaders/AndroidHardwareBufferBlitFragment.glsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.browserMediaComposition_premul_valid"⟩,
  ⟨"src/ProGPU.Android.Media/Shaders/AndroidHardwareBufferBlitVertex.glsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.browserMediaComposition_premul_valid"⟩,
  ⟨"src/ProGPU.Android.Media/Shaders/AndroidMediaCompositionFragment.glsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.browserMediaComposition_premul_valid"⟩,
  ⟨"src/ProGPU.Android.Media/Shaders/AndroidMediaCompositionVertex.glsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.browserMediaComposition_premul_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/AdvancedBlend.wgsl", false, .blendColor, 0, 0, 2, "ProGpuLean.Shaders.rop3_standard_opcodes_exact"⟩,
  ⟨"src/ProGPU.Backend/Shaders/BinaryGlyphRasterizer.wgsl", false, .textGlyph, 0, 256, 2, "ProGpuLean.Shaders.binaryGlyph_dual_load_covers_512"⟩,
  ⟨"src/ProGPU.Backend/Shaders/ChartLine.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Shaders.chartScatter_fixed_smoothstep_always_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/ChartScatter.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Shaders.chartScatter_fixed_smoothstep_always_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/ClipCompose.wgsl", false, .vectorPath, 1, 0, 5, "ProGpuLean.Shaders.clipComposeWord_roundtrip"⟩,
  ⟨"src/ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl", false, .textGlyph, 0, 0, 0, "ProGpuLean.Text.rgbTransfer_no_underflow"⟩,
  ⟨"src/ProGPU.Backend/Shaders/GlyphRasterizer.wgsl", false, .textGlyph, 0, 256, 3, "ProGpuLean.Shaders.glyph8x8Quantize_monotone"⟩,
  ⟨"src/ProGPU.Backend/Shaders/GlyphRgbComposite.wgsl", false, .textGlyph, 0, 0, 10, "ProGpuLean.Shaders.rgbSubpixelBlend_bounded"⟩,
  ⟨"src/ProGPU.Backend/Shaders/GlyphRgbRasterizer.wgsl", false, .textGlyph, 0, 256, 2, "ProGpuLean.Shaders.glyphRgbFir5_preserves_constant"⟩,
  ⟨"src/ProGPU.Backend/Shaders/GroupBlend.wgsl", false, .blendColor, 0, 0, 2, "ProGpuLean.Shaders.unpremultiplyClamped_in_unit"⟩
]

def shaderChunk1 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Backend/Shaders/HintedGlyphPaint.wgsl", false, .textGlyph, 3, 0, 10, "ProGpuLean.Shaders.text_fs_main_chain_fixed_uniform"⟩,
  ⟨"src/ProGPU.Backend/Shaders/LayerEffects.wgsl", false, .effectsFilters, 0, 0, 7, "ProGpuLean.Shaders.layerEffect_clamped_lights_in_bounds"⟩,
  ⟨"src/ProGPU.Backend/Shaders/MipGenerator.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Shaders.mipTargetSize_pos"⟩,
  ⟨"src/ProGPU.Backend/Shaders/Nv12GpuProcessor.wgsl", false, .textureMediaCharts, 0, 0, 6, "ProGpuLean.Shaders.bt709_luma_weights_sum_unity"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathAtlasSampling.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Shaders.clipComposeAlpha_bounded"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathOpGeometry.wgsl", false, .vectorPath, 0, 64, 1, "ProGpuLean.Shaders.fillRules_orientation_invariant"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathOpRecordFinalizer.wgsl", false, .vectorPath, 0, 1, 1, "ProGpuLean.Shaders.evenOdd_implies_nonZero"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathRasterizer.wgsl", false, .vectorPath, 0, 256, 11, "ProGpuLean.Shaders.halfPlaneCross_no_i32_overflow"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathRasterizerCommon.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Shaders.halfPlaneCross_no_i32_overflow"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathSignedWindingCoverage.wgsl", false, .vectorPath, 0, 256, 1, "ProGpuLean.Shaders.fillRules_orientation_invariant"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathSignedWindingEvaluate.wgsl", false, .vectorPath, 0, 256, 1, "ProGpuLean.Shaders.fillRules_orientation_invariant"⟩,
  ⟨"src/ProGPU.Backend/Shaders/PathSignedWindingLeaf.wgsl", false, .vectorPath, 0, 256, 1, "ProGpuLean.Shaders.halfPlaneCross_no_i32_overflow"⟩,
  ⟨"src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl", false, .scene3dRtEffects, 0, 64, 1, "ProGpuLean.Shaders.rtSafeDir_fixed_nonzero_and_sign_preserving"⟩,
  ⟨"src/ProGPU.Backend/Shaders/RayTracingPipeline.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Shaders.slabIntersect_sound"⟩,
  ⟨"src/ProGPU.Backend/Shaders/RayTracingPipelineReorder.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Shaders.slabIntersect_sound"⟩
]

def shaderChunk2 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Backend/Shaders/RayTracingQuery.wgsl", false, .scene3dRtEffects, 0, 64, 1, "ProGpuLean.Shaders.slabIntersect_sound"⟩,
  ⟨"src/ProGPU.Backend/Shaders/RayTracingQueryVertexReturn.wgsl", false, .scene3dRtEffects, 0, 64, 1, "ProGpuLean.Shaders.slabIntersect_sound"⟩,
  ⟨"src/ProGPU.Backend/Shaders/RegisteredMaterialCommon.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Shaders.gdiHatchCoord_lt8"⟩,
  ⟨"src/ProGPU.Backend/Shaders/SampledMaskCommon.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Shaders.clipComposeAlpha_bounded"⟩,
  ⟨"src/ProGPU.Backend/Shaders/SharedWgpuMath.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Shaders.retainedGlyph_branched_cbrt_always_safe"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TargetClear.wgsl", false, .blendColor, 0, 0, 2, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/Text.wgsl", false, .textGlyph, 1, 0, 8, "ProGpuLean.Shaders.text_fs_main_chain_fixed_uniform"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl", false, .textGlyph, 0, 0, 0, "ProGpuLean.Text.rgbTransfer_no_underflow"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextGlyphGeometryCommon.wgsl", false, .textGlyph, 0, 0, 0, "ProGpuLean.Text.flags_codec_guarded_always_safe"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextMaskCommon.wgsl", false, .textGlyph, 2, 0, 0, "ProGpuLean.Shaders.clipComposeAlpha_bounded"⟩,
  ⟨"src/ProGPU.Backend/Shaders/Texture.wgsl", false, .textureMediaCharts, 3, 0, 18, "ProGpuLean.Shaders.catmullRom_partition_of_unity"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextureBlitter.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextureGaussianBlur.wgsl", false, .effectsFilters, 0, 0, 2, "ProGpuLean.Shaders.boxBlur_avg_preserves_premul"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextureGaussianBlurUnfilterable.wgsl", false, .effectsFilters, 0, 0, 2, "ProGpuLean.Shaders.boxBlur_avg_preserves_premul"⟩,
  ⟨"src/ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl", false, .textureMediaCharts, 0, 0, 0, "ProGpuLean.Shaders.catmullRom_partition_of_unity"⟩
]

def shaderChunk3 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Backend/Shaders/TextureLayerCompositor.wgsl", false, .blendColor, 0, 0, 2, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Backend/Shaders/Vector.wgsl", false, .vectorPath, 2, 0, 25, "ProGpuLean.Shaders.gradientSpread_in_unit"⟩,
  ⟨"src/ProGPU.Browser/Shaders/BrowserMediaComposition.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Shaders.browserMediaComposition_premul_valid"⟩,
  ⟨"src/ProGPU.Browser/Shaders/BrowserSmoke.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Shaders.browserMediaComposition_premul_valid"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ArithmeticComposite.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Shaders.arithmeticComposite_enforces_premul"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ColorTable.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Shaders.colorTableIndex_in_bounds"⟩,
  ⟨"src/ProGPU.Compute/Shaders/CombinedBlurHorizontal.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.boxBlur_avg_preserves_premul"⟩,
  ⟨"src/ProGPU.Compute/Shaders/CombinedBlurVertical.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.boxBlur_avg_preserves_premul"⟩,
  ⟨"src/ProGPU.Compute/Shaders/DisplacementMap.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.dispOffset_neutral"⟩,
  ⟨"src/ProGPU.Compute/Shaders/DropShadow.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.dropShadow_fixed_always_positive"⟩,
  ⟨"src/ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.gaussianBlur_recurrence_exact"⟩,
  ⟨"src/ProGPU.Compute/Shaders/GaussianBlurVertical.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.gaussianBlur_recurrence_exact"⟩,
  ⟨"src/ProGPU.Compute/Shaders/GroupDropShadowCompose.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.pdSrcOver_valid"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ImageBlend.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Shaders.pdSrcOver_valid"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ImageLighting.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.imageLighting_fixed_always_safe"⟩
]

end ProGpuLean.Shaders
