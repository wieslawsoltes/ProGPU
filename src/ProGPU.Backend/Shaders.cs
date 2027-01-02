namespace ProGPU.Backend;

public static class Shaders
{
    public static readonly string SharedWgpuMathCode = ShaderResource.Load(typeof(Shaders), "SharedWgpuMath.wgsl");

    public static readonly string VectorShader = string.Concat(
        ShaderResource.Load(typeof(Shaders), "PathAtlasSampling.wgsl"),
        "\n",
        ShaderResource.Load(typeof(Shaders), "RegisteredMaterialCommon.wgsl"),
        "\n",
        ShaderResource.Load(typeof(Shaders), "GlyphCoverageTransfer.wgsl"), "\n",
        ShaderResource.Load(typeof(Shaders), "Vector.wgsl"));

    public static readonly string TextShader = string.Concat(
        ShaderResource.Load(typeof(Shaders), "TextGlyphGeometryCommon.wgsl"), "\n",
        ShaderResource.Load(typeof(Shaders), "TextMaskCommon.wgsl"), "\n",
        ShaderResource.Load(typeof(Shaders), "TextGlyphCoverageCommon.wgsl"), "\n",
        ShaderResource.Load(typeof(Shaders), "GlyphCoverageTransfer.wgsl"), "\n",
        ShaderResource.Load(typeof(Shaders), "Text.wgsl"));

    public static readonly string TextureShader = string.Concat(
        ShaderResource.Load(typeof(Shaders), "SampledMaskCommon.wgsl"),
        "\n",
        ShaderResource.Load(typeof(Shaders), "TextureImageSamplingCommon.wgsl"),
        "\n",
        ShaderResource.Load(typeof(Shaders), "Texture.wgsl"));

    public static string HintedGlyphPaintShader => HintedGlyphPaintSource.Value;

    // Do not concatenate the optional paint program during ordinary shader
    // startup. The CLR initializes this owned holder once, on actual demand.
    private static class HintedGlyphPaintSource
    {
        static HintedGlyphPaintSource() { }

        internal static readonly string Value = string.Concat(
            ShaderResource.Load(typeof(Shaders), "RegisteredMaterialCommon.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "TextGlyphGeometryCommon.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "TextMaskCommon.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "TextGlyphCoverageCommon.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "TextureImageSamplingCommon.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "GlyphCoverageTransfer.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "HintedGlyphPaint.wgsl"));
    }

    public static readonly string GlyphRasterizerShader = ShaderResource.Load(typeof(Shaders), "GlyphRasterizer.wgsl");
    public static readonly string BinaryGlyphRasterizerShader = ShaderResource.Load(typeof(Shaders), "BinaryGlyphRasterizer.wgsl");

    // These shared programs do not select RGB text for ordinary managed draws.
    // The optional source path must prove its full raster/opaque-target contract.
    public static string GlyphRgbRasterizerShader => RgbGlyphSource.Rasterizer;

    public static string GlyphRgbCompositeShader => RgbGlyphSource.Composite;

    private static class RgbGlyphSource
    {
        static RgbGlyphSource() { }

        internal static readonly string Rasterizer = string.Concat(
            ShaderResource.Load(typeof(Shaders), "GlyphRasterizer.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "GlyphRgbRasterizer.wgsl"));

        internal static readonly string Composite = string.Concat(
            ShaderResource.Load(typeof(Shaders), "TextMaskCommon.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "GlyphRgbComposite.wgsl"));
    }

    public static readonly string PathRasterizerShader = string.Concat(
        ShaderResource.Load(typeof(Shaders), "PathRasterizerCommon.wgsl"),
        "\n",
        ShaderResource.Load(typeof(Shaders), "PathRasterizer.wgsl"));

    public static readonly string ChartLineShader = ShaderResource.Load(typeof(Shaders), "ChartLine.wgsl");

    public static readonly string ChartScatterShader = ShaderResource.Load(typeof(Shaders), "ChartScatter.wgsl");

    public static readonly string PathOpGeometryShader = ShaderResource.Load(typeof(Shaders), "PathOpGeometry.wgsl");

    public static readonly string PathOpRecordFinalizerShader = ShaderResource.Load(typeof(Shaders), "PathOpRecordFinalizer.wgsl");

    public static readonly string AdvancedBlendShader = ShaderResource.Load(typeof(Shaders), "AdvancedBlend.wgsl");

    // Canonical split/instanced fast-path shaders shared across C++, Rust, and C#.
    // Loaded lazily via owned static holders so ordinary startup cost stays minimal.
    public static string NativeSolidBoxShader => NativeFastShaders.SolidBox;
    public static string NativeStrokeShader => NativeFastShaders.Stroke;
    public static string NativeMonotoneAreaShader => NativeFastShaders.MonotoneArea;
    public static string NativeTextClipShader => NativeFastShaders.TextClip;
    public static string TextUprightShader => NativeFastShaders.TextUpright;
    public static string NativeVectorSolidRectShader => NativeFastShaders.VectorSolidRect;
    public static string NativeVectorSolidBoxFamilyShader => NativeFastShaders.VectorSolidBoxFamily;
    public static string NativeTextureRetainedUnmaskedShader => NativeFastShaders.TextureRetainedUnmasked;
    public static string NativeTextureRetainedClipShader => NativeFastShaders.TextureRetainedClip;
    public static string NativePathScatterShader => NativeFastShaders.PathScatter;
    public static string HitTestReadbackShader => NativeFastShaders.HitTestReadback;

    public static string NativeLayerEffectColorMatrixShader => NativeLayerEffectShaders.ColorMatrix;
    public static string NativeLayerEffectConvolutionShader => NativeLayerEffectShaders.Convolution;
    public static string NativeLayerEffectCompositeShader => NativeLayerEffectShaders.Composite;
    public static string NativeLayerEffectLightingShader => NativeLayerEffectShaders.Lighting;
    public static string NativeLayerEffectFactorMultiplyShader => NativeLayerEffectShaders.FactorMultiply;
    public static string NativeLayerEffectMaterialNoiseShader => NativeLayerEffectShaders.MaterialNoise;

    // Canonical ray tracing shaders shared verbatim with ProGPU.Rust (wgpu 31+).
    public static string RayTracingComputeBvhShader => RayTracingShaders.ComputeBvh;
    public static string RayTracingQueryShader => RayTracingShaders.RayQuery;
    public static string RayTracingQueryVertexReturnShader => RayTracingShaders.RayQueryVertexReturn;
    public static string RayTracingPipelineShader => RayTracingShaders.RayTracingPipeline;
    public static string RayTracingPipelineReorderShader => RayTracingShaders.RayTracingPipelineReorder;

    private static class RayTracingShaders
    {
        static RayTracingShaders() { }

        internal static readonly string ComputeBvh =
            ShaderResource.Load(typeof(Shaders), "RayTracingComputeBvh.wgsl");

        internal static readonly string RayQuery =
            ShaderResource.Load(typeof(Shaders), "RayTracingQuery.wgsl");

        internal static readonly string RayQueryVertexReturn =
            ShaderResource.Load(typeof(Shaders), "RayTracingQueryVertexReturn.wgsl");

        internal static readonly string RayTracingPipeline =
            ShaderResource.Load(typeof(Shaders), "RayTracingPipeline.wgsl");

        internal static readonly string RayTracingPipelineReorder =
            ShaderResource.Load(typeof(Shaders), "RayTracingPipelineReorder.wgsl");
    }

    private static class NativeFastShaders
    {
        static NativeFastShaders() { }

        private static readonly string AnalyticClipCommon =
            ShaderResource.Load(typeof(Shaders), "NativeAnalyticClipCommon.wgsl");

        internal static readonly string SolidBox = string.Concat(
            AnalyticClipCommon, "\n",
            ShaderResource.Load(typeof(Shaders), "NativeSolidBox.wgsl"));

        internal static readonly string Stroke = string.Concat(
            AnalyticClipCommon, "\n",
            ShaderResource.Load(typeof(Shaders), "NativeStroke.wgsl"));

        internal static readonly string MonotoneArea = string.Concat(
            AnalyticClipCommon, "\n",
            ShaderResource.Load(typeof(Shaders), "NativeMonotoneArea.wgsl"));

        internal static readonly string TextClip = string.Concat(
            ShaderResource.Load(typeof(Shaders), "TextGlyphGeometryCommon.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "GlyphCoverageTransfer.wgsl"), "\n",
            AnalyticClipCommon, "\n",
            ShaderResource.Load(typeof(Shaders), "TextGlyphCoverageCommon.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "NativeTextClip.wgsl"));

        internal static readonly string TextUpright = string.Concat(
            ShaderResource.Load(typeof(Shaders), "GlyphCoverageTransfer.wgsl"), "\n",
            AnalyticClipCommon, "\n",
            ShaderResource.Load(typeof(Shaders), "TextGlyphCoverageCommon.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "TextUpright.wgsl"));

        internal static readonly string VectorSolidRect =
            ShaderResource.Load(typeof(Shaders), "NativeVectorSolidRect.wgsl");

        internal static readonly string VectorSolidBoxFamily =
            ShaderResource.Load(typeof(Shaders), "NativeVectorSolidBoxFamily.wgsl");

        internal static readonly string TextureRetainedUnmasked = string.Concat(
            ShaderResource.Load(typeof(Shaders), "TextureImageSamplingCommon.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "NativeTextureRetainedUnmasked.wgsl"));

        internal static readonly string TextureRetainedClip = string.Concat(
            ShaderResource.Load(typeof(Shaders), "TextureImageSamplingCommon.wgsl"), "\n",
            AnalyticClipCommon, "\n",
            ShaderResource.Load(typeof(Shaders), "NativeTextureRetainedClip.wgsl"));

        internal static readonly string PathScatter =
            ShaderResource.Load(typeof(Shaders), "NativePathScatter.wgsl");

        internal static readonly string HitTestReadback =
            ShaderResource.Load(typeof(Shaders), "HitTestReadback.wgsl");
    }

    private static class NativeLayerEffectShaders
    {
        static NativeLayerEffectShaders() { }

        private static readonly string Common =
            ShaderResource.Load(typeof(Shaders), "NativeLayerEffectCommon.wgsl");

        internal static readonly string ColorMatrix = string.Concat(
            Common, "\n",
            ShaderResource.Load(typeof(Shaders), "NativeLayerEffectColorMatrix.wgsl"));

        internal static readonly string Convolution = string.Concat(
            Common, "\n",
            ShaderResource.Load(typeof(Shaders), "NativeLayerEffectConvolution.wgsl"));

        internal static readonly string Composite = string.Concat(
            Common, "\n",
            ShaderResource.Load(typeof(Shaders), "NativeLayerEffectComposite.wgsl"));

        internal static readonly string Lighting = string.Concat(
            Common, "\n",
            ShaderResource.Load(typeof(Shaders), "NativeLayerEffectLighting.wgsl"));

        internal static readonly string FactorMultiply = string.Concat(
            Common, "\n",
            ShaderResource.Load(typeof(Shaders), "NativeLayerEffectFactorMultiply.wgsl"));

        internal static readonly string MaterialNoise = string.Concat(
            Common, "\n",
            ShaderResource.Load(typeof(Shaders), "NativeLayerEffectMaterialNoise.wgsl"));
    }

    // Canonical GPU-driven Sparse-Strip vector & Slug curve-glyph shaders shared verbatim across C#, C++, and Rust.
    // Loaded lazily via owned static holders so default Atlas startup pays zero decoding cost.
    public static string SlugGlyphShader => SparseStripAndSlugShaders.SlugGlyph;
    public static string SparseStripComputeShader => SparseStripAndSlugShaders.SparseStripCompute;
    public static string SparseStripCompositeShader => SparseStripAndSlugShaders.SparseStripComposite;

    private static class SparseStripAndSlugShaders
    {
        static SparseStripAndSlugShaders() { }

        internal static readonly string SlugGlyph = string.Concat(
            ShaderResource.Load(typeof(Shaders), "GlyphCoverageTransfer.wgsl"), "\n",
            ShaderResource.Load(typeof(Shaders), "SlugGlyph.wgsl"));

        internal static readonly string SparseStripCompute =
            ShaderResource.Load(typeof(Shaders), "SparseStripCompute.wgsl");

        internal static readonly string SparseStripComposite =
            ShaderResource.Load(typeof(Shaders), "SparseStripComposite.wgsl");
    }

}
