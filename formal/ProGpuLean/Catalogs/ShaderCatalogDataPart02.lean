import ProGpuLean.Catalogs.ShaderCatalogTypes

namespace ProGpuLean.Catalogs.ShaderCatalogDataPart02
open ProGpuLean.Catalogs.ShaderCatalogTypes

def shaderChunk4 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Compute/Shaders/Magnifier.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.catmull_rom_partition_of_unity"⟩,
  ⟨"src/ProGPU.Compute/Shaders/MatrixConvolution.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart02.tile_address_in_bounds"⟩,
  ⟨"src/ProGPU.Compute/Shaders/Morphology.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart02.morph_dilate_valid"⟩,
  ⟨"src/ProGPU.Compute/Shaders/NonlinearColorFilter.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.unpremultiply_clamped_in_unit"⟩,
  ⟨"src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl", false, .textGlyph, 0, 64, 18, "ProGpuLean.Src.ProGPUCompute.ShadersPart03.minstd_schrage_exact"⟩,
  ⟨"src/ProGPU.Compute/Shaders/OverdrawColorFilter.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart02.overdraw_bucket_in_palette"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ShadowBlurHorizontal.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart01.shadow_pack_roundtrip"⟩,
  ⟨"src/ProGPU.Compute/Shaders/ShadowBlurVertical.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart01.shadow_pack_roundtrip"⟩,
  ⟨"src/ProGPU.Compute/Shaders/Wavefront.wgsl", false, .vectorPath, 0, 256, 3, "ProGpuLean.Src.ProGPUCompute.ShadersPart03.seg_len_sq_zero_iff"⟩,
  ⟨"src/ProGPU.DirectX/ProGpuDirectXHlslTranslator.cs", true, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/BatchedTexturePixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/BatchedTextureVertex.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/HeightTextureContourPixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/InstancedSpriteVertex.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/LinePixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩
]

def shaderChunk5 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.DirectX/Shaders/LineVertex.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/SciChart3DPixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/SciChart3DVertex.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/ShapedHeatmapPixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/TexturePixel.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.DirectX/Shaders/TextureVertex.wgsl", false, .textureMediaCharts, 0, 0, 1, "ProGpuLean.Src.ProGPUDirectX.Root.dx_native_binding_injective"⟩,
  ⟨"src/ProGPU.Media.Editing/Shaders/MediaCompositeBlend.wgsl", false, .blendColor, 0, 256, 3, "ProGpuLean.Src.ProGPUMediaEditing.ShadersFiles.shaders_media_composite_blend_channel_clamp_bounds"⟩,
  ⟨"src/ProGPU.Media.Editing/Shaders/MediaLutGrade.wgsl", false, .blendColor, 0, 256, 1, "ProGpuLean.Src.ProGPUMediaEditing.Shaders.media_compute_shaders_std140_and_workgroup_bounds"⟩,
  ⟨"src/ProGPU.Media.Editing/Shaders/MediaOpticalFlowDownsample.wgsl", false, .effectsFilters, 0, 256, 2, "ProGpuLean.Src.ProGPUMediaEditing.ShadersFiles.shaders_media_optical_flow_downsample_channel_clamp_bounds"⟩,
  ⟨"src/ProGPU.Media.Editing/Shaders/MediaOpticalFlowEstimate.wgsl", false, .effectsFilters, 0, 64, 1, "ProGpuLean.Src.ProGPUMediaEditing.Shaders.media_optical_flow_search_and_smooth_bounds"⟩,
  ⟨"src/ProGPU.Media.Editing/Shaders/MediaOpticalFlowSmooth.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUMediaEditing.ShadersFiles.shaders_media_optical_flow_smooth_channel_clamp_bounds"⟩,
  ⟨"src/ProGPU.Media.Editing/Shaders/MediaOpticalFlowWarp.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUMediaEditing.ShadersFiles.shaders_media_optical_flow_warp_channel_clamp_bounds"⟩,
  ⟨"src/ProGPU.Media.Editing/Shaders/MediaSeparableBlur.wgsl", false, .effectsFilters, 0, 256, 1, "ProGpuLean.Src.ProGPUMediaEditing.Shaders.media_separable_blur_tap_count_bounded"⟩,
  ⟨"src/ProGPU.Media.Editing/Shaders/MediaVectorOverlayComposite.wgsl", false, .vectorPath, 0, 256, 1, "ProGpuLean.Src.ProGPUMediaEditing.ShadersFiles.shaders_media_vector_overlay_composite_channel_clamp_bounds"⟩,
  ⟨"src/ProGPU.Native/Shaders/HitTestReadback.wgsl", false, .vectorPath, 0, 64, 1, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart02.hit_test_readback_bounds"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeAnalyticClipCommon.wgsl", false, .vectorPath, 0, 0, 0, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart02.clip_range_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeColorVisionPostProcess.wgsl", false, .blendColor, 0, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart01.color_vision_matrix_rows_and_dalton_clamped"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeFsrReactiveMask.wgsl", false, .effectsFilters, 0, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart01.fsr_reactive_mask_clamped_and_hudless_skip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeGroupEffectRaster.wgsl", false, .effectsFilters, 0, 0, 4, "ProGpuLean.Src.ProGPUCompute.ShadersPart01.gaussian_blur_recurrence_exact"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeHdrComposite.wgsl", false, .blendColor, 0, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart01.hdr_composite_paper_white_and_pq_bounds"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectColorMatrix.wgsl", false, .blendColor, 0, 0, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectCommon.wgsl", false, .blendColor, 0, 0, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.unpremultiply_clamped_in_unit"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectComposite.wgsl", false, .blendColor, 0, 0, 1, "ProGpuLean.Src.ProGPUCompute.ShadersPart01.arithmetic_composite_enforces_premul"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectConvolution.wgsl", false, .effectsFilters, 0, 0, 1, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart01.conv_block_index_344_in_bounds"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectFactorMultiply.wgsl", false, .blendColor, 0, 0, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectLighting.wgsl", false, .effectsFilters, 0, 0, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.layer_effect_clamped_lights_in_bounds"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeLayerEffectMaterialNoise.wgsl", false, .effectsFilters, 0, 0, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩
]

def shaderChunk6 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Native/Shaders/NativeMonotoneArea.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart02.interval_overlap_cov_le_min"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativePathRasterFallback.wgsl", false, .vectorPath, 0, 0, 7, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.half_plane_cross_no_i32_overflow"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativePathScatter.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart02.scatter_byte_bijection"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeSolidBox.wgsl", false, .vectorPath, 0, 0, 3, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart01.solid_box_clip_flags_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeStroke.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart01.stroke_caps_flags_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeTextClip.wgsl", false, .textGlyph, 1, 0, 3, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart02.clip_range_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeTextureRetainedClip.wgsl", false, .textureMediaCharts, 1, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart02.clip_range_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeTextureRetainedUnmasked.wgsl", false, .textureMediaCharts, 1, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart02.projective_q_fixed_exact"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeUiBatch.wgsl", false, .vectorPath, 1, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.NativeUiBatch.native_ui_batch_abi_layout_and_clip_flags_partition"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeVectorGradientBox.wgsl", false, .vectorPath, 2, 0, 5, "ProGpuLean.Src.ProGPUNative.Shaders.RootFiles.native_vector_gradient_box_shader_stage_std140_and_clamp"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeVectorSolidBoxFamily.wgsl", false, .vectorPath, 0, 0, 3, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart01.solid_box_clip_flags_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeVectorSolidPath.wgsl", false, .vectorPath, 2, 0, 5, "ProGpuLean.Src.ProGPUNative.Shaders.RootFiles.native_vector_solid_path_shader_stage_std140_and_clamp"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeVectorSolidRect.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart02.clip_range_roundtrip"⟩,
  ⟨"src/ProGPU.Native/Shaders/NativeVideoYuvSurface.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart01.video_yuv_420_plane_bytes_and_range_bounds"⟩,
  ⟨"src/ProGPU.Native/Shaders/TextUpright.wgsl", false, .textGlyph, 1, 0, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart01.upright_style_roundtrip"⟩,
  ⟨"src/ProGPU.Rust/src/renderer/bounded_mask/pipeline.rs", true, .vectorPath, 0, 0, 3, "ProGpuLean.Src.ProGPURust.Renderer.RootPart01.r8unorm_dst_alpha_breaks_all_6_modes"⟩,
  ⟨"src/ProGPU.Samples/Shaders/CosmicWaves.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Src.ProGPUSamples.Root.cosmic_waves_smoothstep_bug_and_fix"⟩,
  ⟨"src/ProGPU.Samples/Shaders/RaymarchedTorus.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Src.ProGPUSamples.Root.raymarch_bounded_steps"⟩,
  ⟨"src/ProGPU.Scene/Shaders/AcisSolid.wgsl", false, .scene3dRtEffects, 0, 0, 2, "ProGpuLean.Src.ProGPUScene.Shaders.mesh3d_dash_divisor_pos"⟩,
  ⟨"src/ProGPU.Scene/Shaders/BackdropMaterial.wgsl", false, .effectsFilters, 3, 0, 2, "ProGpuLean.Src.ProGPUScene.Shaders.backdrop_material_13tap_weights_unity"⟩
]

def shaderChunk7 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Scene/Shaders/CustomGrid.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/GpuLineSeries.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.chart_scatter_fixed_smoothstep_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/GpuScatterSeries.wgsl", false, .textureMediaCharts, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.chart_scatter_fixed_smoothstep_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Hatch.wgsl", false, .vectorPath, 0, 0, 2, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.gdi_hatch_coord_lt8"⟩,
  ⟨"src/ProGPU.Scene/Shaders/ImageEffect.wgsl", false, .effectsFilters, 3, 0, 3, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.unpremultiply_clamped_in_unit"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Line3D.wgsl", false, .scene3dRtEffects, 0, 0, 2, "ProGpuLean.Src.ProGPUScene.Shaders.native3d_shading_mode_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Mesh3DEdges.wgsl", false, .scene3dRtEffects, 0, 0, 3, "ProGpuLean.Src.ProGPUScene.Shaders.mesh3d_dash_divisor_pos"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Mesh3DSolid.wgsl", false, .scene3dRtEffects, 1, 0, 3, "ProGpuLean.Src.ProGPUScene.Shaders.specular_zero_on_backface"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Mesh3DWireframe.wgsl", false, .scene3dRtEffects, 0, 0, 2, "ProGpuLean.Src.ProGPUScene.Shaders.specular_zero_on_backface"⟩,
  ⟨"src/ProGPU.Scene/Shaders/Native3D.wgsl", false, .scene3dRtEffects, 1, 0, 7, "ProGpuLean.Src.ProGPUScene.Shaders.native3d_shading_mode_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/RetainedGlyph.wgsl", false, .textGlyph, 1, 0, 2, "ProGpuLean.Src.ProGPUScene.Shaders.retained_glyph_branched_cbrt_always_safe"⟩,
  ⟨"src/ProGPU.Scene/Shaders/ShaderToyHeader.wgsl", false, .scene3dRtEffects, 2, 0, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.clip_compose_alpha_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/ShaderToyPremultipliedWrapper.wgsl", false, .scene3dRtEffects, 0, 0, 1, "ProGpuLean.Src.ProGPUScene.Shaders.wrapper_premul_fixed_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/ShaderToyStraightWrapper.wgsl", false, .scene3dRtEffects, 0, 0, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfBytecodeAffineEffect.wgsl", false, .scene3dRtEffects, 1, 0, 3, "ProGpuLean.Src.ProGPUScene.Shaders.wpf_sample_clamp_valid_iff"⟩
]

def shaderChunk8 : List ShaderCatalogEntry := [
  ⟨"src/ProGPU.Scene/Shaders/WpfBytecodeEffect.wgsl", false, .scene3dRtEffects, 0, 0, 2, "ProGpuLean.Src.ProGPUScene.Shaders.wpf_constant_index_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfBytecodeSampleEffect.wgsl", false, .scene3dRtEffects, 1, 0, 3, "ProGpuLean.Src.ProGPUScene.Shaders.wpf_sample_clamp_valid_iff"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectHeader.wgsl", false, .scene3dRtEffects, 1, 0, 1, "ProGpuLean.Src.ProGPUScene.Shaders.wpf_constant_index_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectMaskDeclarations.wgsl", false, .scene3dRtEffects, 3, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.clip_compose_alpha_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectMaskHelper.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.clip_compose_alpha_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectNoMaskHelper.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.clip_compose_alpha_bounded"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectPassThrough.wgsl", false, .scene3dRtEffects, 0, 0, 0, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectPremultipliedWrapper.wgsl", false, .scene3dRtEffects, 0, 0, 1, "ProGpuLean.Src.ProGPUScene.Shaders.wrapper_premul_fixed_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectStraightToPremultipliedWrapper.wgsl", false, .scene3dRtEffects, 0, 0, 1, "ProGpuLean.Src.ProGPUScene.Shaders.wpf_straight_to_premul_always_valid"⟩,
  ⟨"src/ProGPU.Scene/Shaders/WpfEffectStraightWrapper.wgsl", false, .scene3dRtEffects, 0, 0, 1, "ProGpuLean.Src.ProGPUBackend.ShadersPart01.clamped_premul_always_valid"⟩,
  ⟨"src/ProGPU.Tests/Shaders/BinaryGlyphVisitTrace.wgsl", false, .scene3dRtEffects, 0, 256, 1, "ProGpuLean.Src.ProGPUTests.Root.binary_glyph_visit_trace_lane_bounds"⟩,
  ⟨"src/ProGPU.Tests/Shaders/HitGeometryLanes.wgsl", false, .scene3dRtEffects, 0, 1, 2, "ProGpuLean.Src.ProGPUNative.Shaders.RootPart02.hit_test_readback_bounds"⟩,
  ⟨"src/ProGPU.Tests/TestData/RasterCrossingReference/Glyph.wgsl", false, .scene3dRtEffects, 0, 256, 3, "ProGpuLean.Src.ProGPUBackend.ShadersPart02.glyph8x8_quantize_monotone"⟩,
  ⟨"src/ProGPU.Tests/TestData/RasterCrossingReference/Path.wgsl", false, .scene3dRtEffects, 0, 256, 7, "ProGpuLean.Src.ProGPUBackend.ShadersPart03.half_plane_cross_no_i32_overflow"⟩,
  ⟨"src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl", false, .vectorPath, 0, 64, 36, "ProGpuLean.Src.ProGPUVector.Root.gpu_hit_testing_ellipses_may_intersect_false_negative"⟩
]

end ProGpuLean.Catalogs.ShaderCatalogDataPart02
