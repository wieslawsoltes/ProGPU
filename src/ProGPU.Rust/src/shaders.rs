//! Canonical backend compositions and original ProGPU.Compute effect resources.
//! Composition happens at compile time, with no runtime decoding or allocation.

macro_rules! shader {
    ($file:literal) => {
        include_str!(concat!("../../ProGPU.Backend/Shaders/", $file, ".wgsl"))
    };
}

macro_rules! native_shader {
    ($file:literal) => {
        include_str!(concat!("../../ProGPU.Native/Shaders/", $file, ".wgsl"))
    };
}

/// Vector primitives and materials, including specialized solid entry points.
pub const VECTOR: &str = concat!(
    shader!("PathAtlasSampling"),
    "\n",
    shader!("RegisteredMaterialCommon"),
    "\n",
    shader!("GlyphCoverageTransfer"),
    "\n",
    shader!("Vector")
);
/// Analytic path rasterization and signed/Boolean coverage.
pub const PATH: &str = concat!(
    shader!("PathRasterizerCommon"),
    "\n",
    shader!("PathRasterizer")
);
/// Grayscale glyph rasterization.
pub const GLYPH: &str = shader!("GlyphRasterizer");
/// Binary glyph rasterization with unchanged dropout and continuation visits.
pub const BINARY_GLYPH: &str = shader!("BinaryGlyphRasterizer");
/// Original explicit independent RGB box coverage; ordinary glyph policy is unchanged.
pub const GLYPH_RGB_RASTER: &str = concat!(
    shader!("GlyphRasterizer"),
    "\n",
    shader!("GlyphRgbRasterizer")
);
/// Original ordered RGB contribution rounding with the shared source mask helpers.
pub const GLYPH_RGB_COMPOSITE: &str = concat!(
    shader!("TextMaskCommon"),
    "\n",
    shader!("GlyphRgbComposite")
);
/// Positioned text rendering.
pub const TEXT: &str = concat!(
    shader!("TextGlyphGeometryCommon"),
    "\n",
    shader!("TextMaskCommon"),
    "\n",
    shader!("TextGlyphCoverageCommon"),
    "\n",
    shader!("GlyphCoverageTransfer"),
    "\n",
    shader!("Text")
);
/// Original static-DXF analytic retained glyph storage and curve coverage.
pub const RETAINED_GLYPH: &str = concat!(
    shader!("GlyphCoverageTransfer"),
    "\n",
    include_str!("../../ProGPU.Scene/Shaders/RetainedGlyph.wgsl")
);
/// Original direct per-occurrence physical glyph material and image paint.
pub const HINTED_GLYPH_PAINT: &str = concat!(
    shader!("RegisteredMaterialCommon"),
    "\n",
    shader!("TextGlyphGeometryCommon"),
    "\n",
    shader!("TextMaskCommon"),
    "\n",
    shader!("TextGlyphCoverageCommon"),
    "\n",
    shader!("TextureImageSamplingCommon"),
    "\n",
    shader!("GlyphCoverageTransfer"),
    "\n",
    shader!("HintedGlyphPaint")
);
/// Image rendering and reconstruction.
pub const TEXTURE: &str = concat!(
    shader!("SampledMaskCommon"),
    "\n",
    shader!("TextureImageSamplingCommon"),
    "\n",
    shader!("Texture")
);
/// Original destination-aware advanced blend, raster operation and AA composition shader.
pub const ADVANCED_BLEND: &str = shader!("AdvancedBlend");
/// Original actual-target storage replacement, independent of paint/masks.
pub const TARGET_CLEAR: &str = shader!("TargetClear");
/// Original linear previous-level mip generation, without CPU resampling.
pub const MIP_GENERATOR: &str = shader!("MipGenerator");
/// Original horizontal Gaussian/box group-effect kernel.
pub const BLUR_HORIZONTAL: &str =
    include_str!("../../ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl");
/// Original vertical Gaussian/box group-effect kernel.
pub const BLUR_VERTICAL: &str =
    include_str!("../../ProGPU.Compute/Shaders/GaussianBlurVertical.wgsl");
/// Original premultiplied source-over-shadow composition kernel.
pub const DROP_SHADOW: &str =
    include_str!("../../ProGPU.Compute/Shaders/GroupDropShadowCompose.wgsl");
/// Original pairwise segment splitting/classification for Boolean reconstruction.
pub const PATH_OPERATION: &str = shader!("PathOpGeometry");
/// Original separate ordered output-record finalizer.
pub const PATH_OPERATION_FINALIZER: &str = shader!("PathOpRecordFinalizer");
/// Original fused RGB/YUV, color matrix, spherical image effect.
pub const IMAGE_EFFECT: &str = include_str!("../../ProGPU.Scene/Shaders/ImageEffect.wgsl");
/// Original paired-tap filterable image Gaussian kernel.
pub const IMAGE_BLUR: &str = shader!("TextureGaussianBlur");
/// Original integer-load unfilterable planar Gaussian kernel.
pub const IMAGE_BLUR_UNFILTERABLE: &str = shader!("TextureGaussianBlurUnfilterable");
/// Original path-atlas transfer and raw/sampled retained-mask composition.
pub const CLIP_COMPOSE: &str = concat!(
    shader!("PathAtlasSampling"),
    "\n",
    shader!("SampledMaskCommon"),
    "\n",
    shader!("ClipCompose")
);
/// Original staged signed-winding leaf supersamples.
pub const PATH_SIGNED_LEAF: &str = concat!(
    shader!("PathRasterizerCommon"),
    "\n",
    shader!("PathSignedWindingLeaf")
);
/// Original staged signed-row postfix evaluation.
pub const PATH_SIGNED_ROWS: &str = shader!("PathSignedWindingEvaluate");
/// Original staged signed coverage packing.
pub const PATH_SIGNED_PACK: &str = shader!("PathSignedWindingCoverage");
/// Original uniform-backdrop group blending.
pub const GROUP_BLEND: &str = shader!("GroupBlend");
/// Original separately submitted pixel-layer effects.
pub const LAYER_EFFECTS: &str = shader!("LayerEffects");
/// Original legacy bytecode-effect wrapper; validated body is inserted at preparation.
pub const WPF_BYTECODE_EFFECT: &str =
    include_str!("../../ProGPU.Scene/Shaders/WpfBytecodeEffect.wgsl");
/// Original final-device sample wrapper, with an independent complete input lattice.
pub const WPF_BYTECODE_SAMPLE_EFFECT: &str =
    include_str!("../../ProGPU.Scene/Shaders/WpfBytecodeSampleEffect.wgsl");
/// Original affine final-device sample wrapper, retaining both cross terms.
pub const WPF_BYTECODE_AFFINE_EFFECT: &str =
    include_str!("../../ProGPU.Scene/Shaders/WpfBytecodeAffineEffect.wgsl");
/// Canonical managed WGSL effect vertex/header template.
pub const WPF_EFFECT_HEADER: &str = include_str!("../../ProGPU.Scene/Shaders/WpfEffectHeader.wgsl");
/// Canonical managed optional mask declarations.
pub const WPF_EFFECT_MASK_DECLARATIONS: &str =
    include_str!("../../ProGPU.Scene/Shaders/WpfEffectMaskDeclarations.wgsl");
/// Canonical managed sampled and analytic mask helper.
pub const WPF_EFFECT_MASK_HELPER: &str =
    include_str!("../../ProGPU.Scene/Shaders/WpfEffectMaskHelper.wgsl");
/// Canonical managed no-mask helper.
pub const WPF_EFFECT_NO_MASK_HELPER: &str =
    include_str!("../../ProGPU.Scene/Shaders/WpfEffectNoMaskHelper.wgsl");
/// Canonical original pass-through WGSL effect body.
pub const WPF_EFFECT_PASS_THROUGH: &str =
    include_str!("../../ProGPU.Scene/Shaders/WpfEffectPassThrough.wgsl");
/// Canonical managed straight-alpha fragment wrapper.
pub const WPF_EFFECT_STRAIGHT_WRAPPER: &str =
    include_str!("../../ProGPU.Scene/Shaders/WpfEffectStraightWrapper.wgsl");
/// Canonical managed premultiplied-alpha fragment wrapper.
pub const WPF_EFFECT_PREMULTIPLIED_WRAPPER: &str =
    include_str!("../../ProGPU.Scene/Shaders/WpfEffectPremultipliedWrapper.wgsl");
/// Canonical managed straight-to-premultiplied fragment wrapper.
pub const WPF_EFFECT_STRAIGHT_TO_PREMULTIPLIED_WRAPPER: &str =
    include_str!("../../ProGPU.Scene/Shaders/WpfEffectStraightToPremultipliedWrapper.wgsl");
/// Canonical managed backdrop material, including original mask and host coverage.
pub const BACKDROP_MATERIAL: &str =
    include_str!("../../ProGPU.Scene/Shaders/BackdropMaterial.wgsl");

/// Original analytic retained hatch winding and registered-material shader.
pub const HATCH: &str = include_str!("../../ProGPU.Scene/Shaders/Hatch.wgsl");
/// Original dedicated source line and ACIS shader modules.
pub const LINE_3D: &str = include_str!("../../ProGPU.Scene/Shaders/Line3D.wgsl");
/// Original native scene 3D storage, camera, material and light execution.
pub const NATIVE_3D: &str = include_str!("../../ProGPU.Scene/Shaders/Native3D.wgsl");
/// Original ACIS solid and edge shader.
pub const ACIS_SOLID: &str = include_str!("../../ProGPU.Scene/Shaders/AcisSolid.wgsl");

/// Compact 64-byte instanced solid rectangle and rounded-box shader with inline analytic clips.
pub const NATIVE_SOLID_BOX: &str = concat!(
    native_shader!("NativeAnalyticClipCommon"),
    "\n",
    native_shader!("NativeSolidBox")
);
/// Compact 32-byte instanced GPU-expanded analytic stroke shader with inline analytic clips.
pub const NATIVE_STROKE: &str = concat!(
    native_shader!("NativeAnalyticClipCommon"),
    "\n",
    native_shader!("NativeStroke")
);
/// Compact 48-byte instanced analytical monotone-X area trapezoid shader with inline analytic clips.
pub const NATIVE_MONOTONE_AREA: &str = concat!(
    native_shader!("NativeAnalyticClipCommon"),
    "\n",
    native_shader!("NativeMonotoneArea")
);
/// Positioned glyph shader with inline storage-buffer analytic clipping.
pub const NATIVE_TEXT_CLIP: &str = concat!(
    shader!("TextGlyphGeometryCommon"),
    "\n",
    shader!("GlyphCoverageTransfer"),
    "\n",
    native_shader!("NativeAnalyticClipCommon"),
    "\n",
    shader!("TextGlyphCoverageCommon"),
    "\n",
    native_shader!("NativeTextClip")
);
/// Compact 32-byte upright instanced glyph shader with inline analytic clipping.
pub const NATIVE_TEXT_UPRIGHT: &str = concat!(
    shader!("GlyphCoverageTransfer"),
    "\n",
    native_shader!("NativeAnalyticClipCommon"),
    "\n",
    shader!("TextGlyphCoverageCommon"),
    "\n",
    native_shader!("TextUpright")
);
/// Lean split native solid-rectangle vector shader.
pub const NATIVE_VECTOR_SOLID_RECT: &str = native_shader!("NativeVectorSolidRect");
/// Lean split native solid-box family vector shader (unmasked solid box & opaque fill).
pub const NATIVE_VECTOR_SOLID_BOX_FAMILY: &str = native_shader!("NativeVectorSolidBoxFamily");
/// Lean split native gradient-box vector shader (unmasked/masked/chained solid/linear/radial/conical/sweep boxes).
pub const NATIVE_VECTOR_GRADIENT_BOX: &str = native_shader!("NativeVectorGradientBox");
/// Lean split native solid-color path-atlas vector shader (unmasked/masked/chained solid paths).
pub const NATIVE_VECTOR_SOLID_PATH: &str = native_shader!("NativeVectorSolidPath");
/// Lean split native unmasked retained texture shader.
pub const NATIVE_TEXTURE_RETAINED_UNMASKED: &str = concat!(
    shader!("TextureImageSamplingCommon"),
    "\n",
    native_shader!("NativeTextureRetainedUnmasked")
);
/// Inline-clipped retained image shader sharing the frame-wide analytic clip storage buffer.
pub const NATIVE_TEXTURE_RETAINED_CLIP: &str = concat!(
    shader!("TextureImageSamplingCommon"),
    "\n",
    native_shader!("NativeAnalyticClipCommon"),
    "\n",
    native_shader!("NativeTextureRetainedClip")
);
/// Single-draw instanced path raster scatter into the R8 path atlas.
pub const NATIVE_PATH_SCATTER: &str = native_shader!("NativePathScatter");
/// Split native layer effect: color matrix.
pub const NATIVE_LAYER_EFFECT_COLOR_MATRIX: &str = concat!(
    native_shader!("NativeLayerEffectCommon"),
    "\n",
    native_shader!("NativeLayerEffectColorMatrix")
);
/// Split native layer effect: separable/2D convolution.
pub const NATIVE_LAYER_EFFECT_CONVOLUTION: &str = concat!(
    native_shader!("NativeLayerEffectCommon"),
    "\n",
    native_shader!("NativeLayerEffectConvolution")
);
/// Split native layer effect: blend / arithmetic / mask-invert composite.
pub const NATIVE_LAYER_EFFECT_COMPOSITE: &str = concat!(
    native_shader!("NativeLayerEffectCommon"),
    "\n",
    native_shader!("NativeLayerEffectComposite")
);
/// Split native layer effect: point and spot lighting (up to 8 lights).
pub const NATIVE_LAYER_EFFECT_LIGHTING: &str = concat!(
    native_shader!("NativeLayerEffectCommon"),
    "\n",
    native_shader!("NativeLayerEffectLighting")
);
/// Split native layer effect: factor multiply.
pub const NATIVE_LAYER_EFFECT_FACTOR_MULTIPLY: &str = concat!(
    native_shader!("NativeLayerEffectCommon"),
    "\n",
    native_shader!("NativeLayerEffectFactorMultiply")
);
/// Split native layer effect: procedural material noise tile.
pub const NATIVE_LAYER_EFFECT_MATERIAL_NOISE: &str = concat!(
    native_shader!("NativeLayerEffectCommon"),
    "\n",
    native_shader!("NativeLayerEffectMaterialNoise")
);
/// HDR UI compositing (scRGB RGBA16_FLOAT, HDR10 ST.2084 PQ BT.2020, pre/post-tonemap).
pub const NATIVE_HDR_COMPOSITE: &str = native_shader!("NativeHdrComposite");
/// AMD FSR 4.1.2 / Lite reactive-mask pass from UI alpha channel.
pub const NATIVE_FSR_REACTIVE_MASK: &str = native_shader!("NativeFsrReactiveMask");
/// Accessibility color-vision Daltonization and Simulation post-process pass.
pub const NATIVE_COLOR_VISION_POST_PROCESS: &str = native_shader!("NativeColorVisionPostProcess");
/// Zero-copy NV12 & P010 HDR10 dual-plane hardware video surface sampling shader.
pub const NATIVE_VIDEO_YUV_SURFACE: &str = native_shader!("NativeVideoYuvSurface");

/// Named modules available for validation. Inclusion does not qualify host replay.
pub const MODULES: &[(&str, &str)] = &[
    ("native_3d", NATIVE_3D),
    ("native_solid_box", NATIVE_SOLID_BOX),
    ("native_stroke", NATIVE_STROKE),
    ("native_monotone_area", NATIVE_MONOTONE_AREA),
    ("native_text_clip", NATIVE_TEXT_CLIP),
    ("native_text_upright", NATIVE_TEXT_UPRIGHT),
    ("native_vector_solid_rect", NATIVE_VECTOR_SOLID_RECT),
    (
        "native_vector_solid_box_family",
        NATIVE_VECTOR_SOLID_BOX_FAMILY,
    ),
    ("native_vector_gradient_box", NATIVE_VECTOR_GRADIENT_BOX),
    ("native_vector_solid_path", NATIVE_VECTOR_SOLID_PATH),
    (
        "native_texture_retained_unmasked",
        NATIVE_TEXTURE_RETAINED_UNMASKED,
    ),
    ("native_texture_retained_clip", NATIVE_TEXTURE_RETAINED_CLIP),
    ("native_path_scatter", NATIVE_PATH_SCATTER),
    (
        "native_layer_effect_color_matrix",
        NATIVE_LAYER_EFFECT_COLOR_MATRIX,
    ),
    (
        "native_layer_effect_convolution",
        NATIVE_LAYER_EFFECT_CONVOLUTION,
    ),
    (
        "native_layer_effect_composite",
        NATIVE_LAYER_EFFECT_COMPOSITE,
    ),
    ("native_layer_effect_lighting", NATIVE_LAYER_EFFECT_LIGHTING),
    (
        "native_layer_effect_factor_multiply",
        NATIVE_LAYER_EFFECT_FACTOR_MULTIPLY,
    ),
    (
        "native_layer_effect_material_noise",
        NATIVE_LAYER_EFFECT_MATERIAL_NOISE,
    ),
    ("native_hdr_composite", NATIVE_HDR_COMPOSITE),
    ("native_fsr_reactive_mask", NATIVE_FSR_REACTIVE_MASK),
    (
        "native_color_vision_post_process",
        NATIVE_COLOR_VISION_POST_PROCESS,
    ),
    ("native_video_yuv_surface", NATIVE_VIDEO_YUV_SURFACE),
    ("mesh3d_solid", MESH_3D_SOLID),
    ("mesh3d_wireframe", MESH_3D_WIREFRAME),
    ("mesh3d_edges", MESH_3D_EDGES),
    ("cad_hiz_build", CAD_HIZ_BUILD),
    ("cad_cull_compute", CAD_CULL_COMPUTE),
    ("cad_pbr_surface", CAD_PBR_SURFACE),
    ("cad_oit_composite", CAD_OIT_COMPOSITE),
    ("cad_wireframe", CAD_WIREFRAME),
    ("cad_edge_highlight", CAD_EDGE_HIGHLIGHT),
    ("hatch", HATCH),
    ("line_3d", LINE_3D),
    ("acis_solid", ACIS_SOLID),
    ("backdrop_material", BACKDROP_MATERIAL),
    ("group_blend", GROUP_BLEND),
    ("layer_effects", LAYER_EFFECTS),
    ("path_signed_leaf", PATH_SIGNED_LEAF),
    ("path_signed_rows", PATH_SIGNED_ROWS),
    ("path_signed_pack", PATH_SIGNED_PACK),
    ("clip_compose", CLIP_COMPOSE),
    ("image_effect", IMAGE_EFFECT),
    ("image_blur", IMAGE_BLUR),
    ("image_blur_unfilterable", IMAGE_BLUR_UNFILTERABLE),
    ("vector", VECTOR),
    ("path", PATH),
    ("glyph", GLYPH),
    ("binary_glyph", BINARY_GLYPH),
    ("glyph_rgb_raster", GLYPH_RGB_RASTER),
    ("glyph_rgb_composite", GLYPH_RGB_COMPOSITE),
    ("text", TEXT),
    ("texture", TEXTURE),
    ("mip_generator", MIP_GENERATOR),
    ("advanced_blend", ADVANCED_BLEND),
    ("target_clear", TARGET_CLEAR),
    ("blur_horizontal", BLUR_HORIZONTAL),
    ("blur_vertical", BLUR_VERTICAL),
    ("drop_shadow", DROP_SHADOW),
    ("path_operation", PATH_OPERATION),
    ("path_operation_finalizer", PATH_OPERATION_FINALIZER),
    ("ray_tracing_compute_bvh", RAY_TRACING_COMPUTE_BVH),
];

/// Hardware ray tracing WGSL extension modules that require optional WebGPU device features
/// (`EXPERIMENTAL_RAY_QUERY`, `EXPERIMENTAL_RAY_HIT_VERTEX_RETURN`,
/// `EXPERIMENTAL_RAY_TRACING_PIPELINES`, or `EXPERIMENTAL_RAY_TRACING_INVOCATION_REORDER`).
pub const RAY_TRACING_EXTENSION_MODULES: &[(&str, &str)] = &[
    ("ray_tracing_query", RAY_TRACING_QUERY),
    (
        "ray_tracing_query_vertex_return",
        RAY_TRACING_QUERY_VERTEX_RETURN,
    ),
    ("ray_tracing_pipeline", RAY_TRACING_PIPELINE),
    ("ray_tracing_pipeline_reorder", RAY_TRACING_PIPELINE_REORDER),
];

/// Portable WGSL compute SAH-BVH path tracer (Desktop + Browser WebGPU).
pub const RAY_TRACING_COMPUTE_BVH: &str = shader!("RayTracingComputeBvh");
/// Hardware inline ray-query path tracer (`enable wgpu_ray_query`, Metal / Vulkan / DX12).
pub const RAY_TRACING_QUERY: &str = shader!("RayTracingQuery");
/// Hardware inline ray-query path tracer with hit vertex return
/// (`enable wgpu_ray_query_vertex_return`, Vulkan `VK_KHR_ray_tracing_position_fetch`).
pub const RAY_TRACING_QUERY_VERTEX_RETURN: &str = shader!("RayTracingQueryVertexReturn");
/// Hardware ray tracing pipeline (`enable wgpu_ray_tracing_pipeline`, wgpu 31 PR #10144, Vulkan).
pub const RAY_TRACING_PIPELINE: &str = shader!("RayTracingPipeline");
/// Hardware ray tracing pipeline with Shader Execution Reordering
/// (`enable wgpu_ray_tracing_invocation_reorder`, Vulkan `VK_EXT_ray_tracing_invocation_reorder`).
pub const RAY_TRACING_PIPELINE_REORDER: &str = shader!("RayTracingPipelineReorder");

/// Original built-in chart-line coverage, independent of the extension variant.
pub const CHART_LINE: &str = shader!("ChartLine");
/// Original built-in chart-point coverage.
pub const CHART_SCATTER: &str = shader!("ChartScatter");
/// Original extension line coverage; no shader arithmetic is shared by rewriting.
pub const GPU_LINE_SERIES: &str = include_str!("../../ProGPU.Scene/Shaders/GpuLineSeries.wgsl");
/// Original extension scatter shader identity.
pub const GPU_SCATTER_SERIES: &str =
    include_str!("../../ProGPU.Scene/Shaders/GpuScatterSeries.wgsl");

/// Original point/rectangle/ellipse GPU input queries and ordered stages.
pub const HIT_TESTING: &str = include_str!("../../ProGPU.Vector/Shaders/GpuHitTesting.wgsl");
/// Original browser hit-query word packing for texture-based readback.
pub const HIT_TEST_READBACK: &str =
    include_str!("../../ProGPU.Native/Shaders/HitTestReadback.wgsl");

/// Original binding-free fullscreen procedural grid extension.
pub const CUSTOM_GRID: &str = include_str!("../../ProGPU.Scene/Shaders/CustomGrid.wgsl");

/// Original Mesh3D solid material and lighting program.
pub const MESH_3D_SOLID: &str = include_str!("../../ProGPU.Scene/Shaders/Mesh3DSolid.wgsl");
/// Original Mesh3D wireframe and solid-wireframe program.
pub const MESH_3D_WIREFRAME: &str = include_str!("../../ProGPU.Scene/Shaders/Mesh3DWireframe.wgsl");
/// Original Mesh3D visible and occluded edge program.
pub const MESH_3D_EDGES: &str = include_str!("../../ProGPU.Scene/Shaders/Mesh3DEdges.wgsl");
/// Engineering CAD 3D conservative Hi-Z depth pyramid compute shader.
pub const CAD_HIZ_BUILD: &str = include_str!("../../ProGPU.Scene/Shaders/CadHiZBuild.wgsl");
/// Engineering CAD 3D GPU indirect draw reset and frustum/section/Hi-Z occlusion culling compute shader.
pub const CAD_CULL_COMPUTE: &str = include_str!("../../ProGPU.Scene/Shaders/CadCullCompute.wgsl");
/// Engineering CAD 3D glTF 2.0 PBR, bindless texture array, analytic section clipping, scientific visualization, and WBOIT surface shader.
pub const CAD_PBR_SURFACE: &str = include_str!("../../ProGPU.Scene/Shaders/CadPbrSurface.wgsl");
/// Engineering CAD 3D Weighted Blended OIT fullscreen resolve shader.
pub const CAD_OIT_COMPOSITE: &str = include_str!("../../ProGPU.Scene/Shaders/CadOitComposite.wgsl");
/// Engineering CAD 3D storage-pulled anti-aliased barycentric wireframe overlay shader.
pub const CAD_WIREFRAME: &str = include_str!("../../ProGPU.Scene/Shaders/CadWireframe.wgsl");
/// Engineering CAD 3D GPU feature edge, occluded hidden-line, and selection/hover edge-highlight shader.
pub const CAD_EDGE_HIGHLIGHT: &str =
    include_str!("../../ProGPU.Scene/Shaders/CadEdgeHighlight.wgsl");
/// Original ShaderToy projection, inputs and opacity-mask evaluation.
pub const SHADER_TOY_HEADER: &str = include_str!("../../ProGPU.Scene/Shaders/ShaderToyHeader.wgsl");
/// Original straight-alpha ShaderToy fragment wrapper.
pub const SHADER_TOY_STRAIGHT: &str =
    include_str!("../../ProGPU.Scene/Shaders/ShaderToyStraightWrapper.wgsl");
/// Original premultiplied ShaderToy fragment wrapper.
pub const SHADER_TOY_PREMULTIPLIED: &str =
    include_str!("../../ProGPU.Scene/Shaders/ShaderToyPremultipliedWrapper.wgsl");
