import ProGpuLean.Catalogs.ShaderCatalogTypes

namespace ProGpuLean.Shaders

def shaderChunk4 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Compute/Shaders/Magnifier.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.catmullRom_partition_of_unity"⟩,
  ⟨"src/ProGPU.Compute/Shaders/MatrixConvolution.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.tileAddress_in_bounds"⟩,
  ⟨"src/ProGPU.Compute/Shaders/Morphology.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.morphDilate_valid"⟩,
  ⟨"src/ProGPU.Compute/Shaders/NonlinearColorFilter.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Shaders.unpremultiplyClamped_in_unit"⟩,
  ⟨"src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl", false, .textGlyph, 0, 64, 18, "ProGpuLean.Shaders.minstdSchrage_exact"⟩,
  ⟨"src/ProGPU.Compute/Shaders/OverdrawColorFilter.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Shaders.overdrawBucket_in_palette"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ShadowBlurHorizontal.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.shadowPack_roundtrip"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ShadowBlurVertical.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Shaders.shadowPack_roundtrip"⟩,
  ⟨"src/ProGPU.Compute/Shaders/Wavefront.wgsl", false, .vectorPath, 0, 256, 3, "ProGpuLean.Shaders.segLenSq_zero_iff"⟩,
  ⟨"src/ProGPU.DirectX/ProGpuDirectXHlslTranslator.cs", true, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/BatchedTexturePixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/BatchedTextureVertex.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/HeightTextureContourPixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/InstancedSpriteVertex.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/LinePixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩
]

def shaderChunk5 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.DirectX/Shaders/LineVertex.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/SciChart3DPixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/SciChart3DVertex.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/ShapedHeatmapPixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/TexturePixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/TextureVertex.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Shaders.dxNativeBinding_injective"⟩,
  ⟨"src/ProGPU.Native/Shaders/HitTestReadback.wgsl", false, .vectorPath, 0, 64, 1, "ProGpuLean.Shaders.hitTestReadback_bounds"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeAnalyticClipCommon.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Shaders.clipRange_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectColorMatrix.wgsl", false, .blendColor, 0, 0, 1, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectCommon.wgsl", false, .blendColor, 0, 0, 1, "ProGpuLean.Shaders.unpremultiplyClamped_in_unit"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectComposite.wgsl", false, .blendColor, 0, 0, 1, "ProGpuLean.Shaders.arithmeticComposite_enforces_premul"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectConvolution.wgsl", false, .effectsFilters, 0, 0, 1, "ProGpuLean.Shaders.convBlockIndex_344_in_bounds"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectFactorMultiply.wgsl", false, .blendColor, 0, 0, 1, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectLighting.wgsl", false, .effectsFilters, 0, 0, 1, "ProGpuLean.Shaders.layerEffect_clamped_lights_in_bounds"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectMaterialNoise.wgsl", false, .effectsFilters, 0, 0, 1, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩
]

def shaderChunk6 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Native/Shaders/NativeMonotoneArea.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Shaders.intervalOverlapCov_le_min"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativePathScatter.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Shaders.scatter_byte_bijection"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeSolidBox.wgsl", false, .vectorPath, 0, 0, 3, "ProGpuLean.Core.solidBoxClipFlags_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeStroke.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Core.strokeCapsFlags_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeTextClip.wgsl", false, .textGlyph, 1, 0, 3, "ProGpuLean.Shaders.clipRange_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeTextureRetainedClip.wgsl", false, .textureMediaCharts, 1, 0, 2, "ProGpuLean.Shaders.clipRange_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeTextureRetainedUnmasked.wgsl", false, .textureMediaCharts, 1, 0, 2, "ProGpuLean.Shaders.projectiveQ_fixed_exact"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeUiBatch.wgsl", false, .vectorPath, 1, 0, 2, "ProGpuLean.Src.ProGpuNative.Shaders.NativeUiBatch.native_ui_batch_abi_layout_and_clip_flags_partition"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeVectorSolidBoxFamily.wgsl", false, .vectorPath, 0, 0, 3, "ProGpuLean.Core.solidBoxClipFlags_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeVectorSolidRect.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Shaders.clipRange_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/TextUpright.wgsl", false, .textGlyph, 1, 0, 2, "ProGpuLean.Core.uprightStyle_roundtrip"⟩,
  ⟨"src/ProGPU.Rust/src/renderer/bounded_mask/pipeline.rs", true, .vectorPath, 0, 0, 3, "ProGpuLean.Shaders.r8unorm_dstAlpha_breaks_all_6_modes"⟩,
  ⟨"src/ProGPU.Samples/Shaders/CosmicWaves.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Shaders.cosmicWaves_smoothstep_bug_and_fix"⟩,
  ⟨"src/ProGPU.Samples/Shaders/RaymarchedTorus.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Shaders.raymarch_bounded_steps"⟩,
  ⟨"src/ProGPU.Scene/Shaders/AcisSolid.wgsl", false, .scene3dRtEffects, 0, 0, 2, "ProGpuLean.Shaders.mesh3d_dash_divisor_pos"⟩,
  ⟨"src/ProGPU.Scene/Shaders/BackdropMaterial.wgsl", false, .effectsFilters, 3, 0, 2, "ProGpuLean.Shaders.backdropMaterial_13tap_weights_unity"⟩
]

def shaderChunk7 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Scene/Shaders/CustomGrid.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/GpuLineSeries.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Shaders.chartScatter_fixed_smoothstep_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/GpuScatterSeries.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Shaders.chartScatter_fixed_smoothstep_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Hatch.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Shaders.gdiHatchCoord_lt8"⟩,
  ⟨"src/ProGPU.Scene/Shaders/ImageEffect.wgsl", false, .effectsFilters, 3, 0, 3, "ProGpuLean.Shaders.unpremultiplyClamped_in_unit"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Line3D.wgsl", false, .scene3dRtEffects, 0, 0, 2, "ProGpuLean.Shaders.native3d_shading_mode_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Mesh3DEdges.wgsl", false, .scene3dRtEffects, 0, 0, 3, "ProGpuLean.Shaders.mesh3d_dash_divisor_pos"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Mesh3DSolid.wgsl", false, .scene3dRtEffects, 1, 0, 3, "ProGpuLean.Shaders.specular_zero_on_backface"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Mesh3DWireframe.wgsl", false, .scene3dRtEffects, 0, 0, 2, "ProGpuLean.Shaders.specular_zero_on_backface"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Native3D.wgsl", false, .scene3dRtEffects, 1, 0, 7, "ProGpuLean.Shaders.native3d_shading_mode_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/RetainedGlyph.wgsl", false, .textGlyph, 1, 0, 2, "ProGpuLean.Shaders.retainedGlyph_branched_cbrt_always_safe"⟩,
  ⟨"src/ProGPU.Scene/Shaders/ShaderToyHeader.wgsl", false, .scene3dRtEffects, 2, 0, 1, "ProGpuLean.Shaders.clipComposeAlpha_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/ShaderToyPremultipliedWrapper.wgsl", false, .scene3dRtEffects, 0, 0, 1, "ProGpuLean.Shaders.wrapperPremul_fixed_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/ShaderToyStraightWrapper.wgsl", false, .scene3dRtEffects, 0, 0, 1, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfBytecodeAffineEffect.wgsl", false, .scene3dRtEffects, 1, 0, 3, "ProGpuLean.Shaders.wpf_sample_clamp_valid_iff"⟩
]

def shaderChunk8 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Scene/Shaders/WpfBytecodeEffect.wgsl", false, .scene3dRtEffects, 0, 0, 2, "ProGpuLean.Shaders.wpf_constant_index_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfBytecodeSampleEffect.wgsl", false, .scene3dRtEffects, 1, 0, 3, "ProGpuLean.Shaders.wpf_sample_clamp_valid_iff"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectHeader.wgsl", false, .scene3dRtEffects, 1, 0, 1, "ProGpuLean.Shaders.wpf_constant_index_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectMaskDeclarations.wgsl", false, .scene3dRtEffects, 3, 0, 0, "ProGpuLean.Shaders.clipComposeAlpha_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectMaskHelper.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Shaders.clipComposeAlpha_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectNoMaskHelper.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Shaders.clipComposeAlpha_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectPassThrough.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectPremultipliedWrapper.wgsl", false, .scene3dRtEffects, 0, 0, 1, "ProGpuLean.Shaders.wrapperPremul_fixed_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectStraightToPremultipliedWrapper.wgsl", false, .scene3dRtEffects, 0, 0, 1, "ProGpuLean.Shaders.wpfStraightToPremul_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectStraightWrapper.wgsl", false, .scene3dRtEffects, 0, 0, 1, "ProGpuLean.Shaders.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Tests/Shaders/BinaryGlyphVisitTrace.wgsl", false, .scene3dRtEffects, 0, 256, 1, "ProGpuLean.Shaders.binaryGlyphVisitTrace_lane_bounds"⟩,
  ⟨"src/ProGPU.Tests/Shaders/HitGeometryLanes.wgsl", false, .scene3dRtEffects, 0, 1, 2, "ProGpuLean.Shaders.hitTestReadback_bounds"⟩,
  ⟨"src/ProGPU.Tests/TestData/RasterCrossingReference/Glyph.wgsl", false, .scene3dRtEffects, 0, 256, 3, "ProGpuLean.Shaders.glyph8x8Quantize_monotone"⟩,
  ⟨"src/ProGPU.Tests/TestData/RasterCrossingReference/Path.wgsl", false, .scene3dRtEffects, 0, 256, 7, "ProGpuLean.Shaders.halfPlaneCross_no_i32_overflow"⟩,
  ⟨"src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl", false, .vectorPath, 0, 64, 36, "ProGpuLean.Shaders.gpuHitTesting_ellipses_may_intersect_false_negative"⟩
]

end ProGpuLean.Shaders
