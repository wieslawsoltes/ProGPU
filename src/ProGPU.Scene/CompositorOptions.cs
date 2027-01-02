using ProGPU.Vector;
using ProGPU.Text;

namespace ProGPU.Scene;

public sealed record CompositorOptions
{
    public static CompositorOptions Default { get; } = new();

    public uint GlyphAtlasSize { get; init; } = 2048;

    public uint InitialGlyphAtlasSize { get; init; } = GlyphAtlas.DefaultInitialAtlasSize;

    public uint ColorGlyphAtlasSize { get; init; } = GlyphAtlas.DefaultColorAtlasSize;

    public uint InitialColorGlyphAtlasSize { get; init; } =
        GlyphAtlas.DefaultInitialColorAtlasSize;

    public uint GlyphUniformStagingBytes { get; init; } =
        GlyphAtlas.DefaultUniformRingBufferSize;

    public uint GlyphCoverageStagingBytes { get; init; } = GlyphAtlas.DefaultCoverageRingBufferSize;

    public uint PathAtlasSize { get; init; } = 4096;

    public long PathAtlasCpuCacheBudgetBytes { get; init; } =
        PathAtlas.DefaultCompiledPathCacheBudgetBytes;

    public uint InitialVertexCount { get; init; } = 16384;

    public uint InitialIndexCount { get; init; } = 24576;

    public uint InitialBrushCount { get; init; } = 64;

    public uint InitialTextStyleCount { get; init; } = 16;

    public uint InitialGradientStopCount { get; init; } = 512;

    public bool EnableGpuHitTesting { get; init; } = true;

    /// <summary>
    /// When <see cref="EnableGpuHitTesting"/> is enabled, defers CPU hit-test
    /// primitive collection and GPU hit-test index upload until a hit-test query
    /// or <see cref="Compositor.LastHitTestIndex"/> /
    /// <see cref="Compositor.LastHitTestDeviceIndex"/> access actually occurs.
    /// Keeps animation-only frames free of hit-test index overhead and allows
    /// damage culling and incremental scene pages to run at full speed.
    /// </summary>
    public bool DeferGpuHitTestIndexToQuery { get; init; }

    public bool EnableCompiledSceneCache { get; init; } = true;

    /// <summary>
    /// Records eligible cached scenes into a WebGPU render bundle so retained
    /// frames replay one encoded command stream instead of re-encoding every
    /// draw call. Providers without render-bundle support use the ordinary
    /// render-pass path.
    /// </summary>
    public bool EnableCompiledRenderBundles { get; init; } = true;

    /// <summary>
    /// Reuses immutable local command compilation pages when another visual in
    /// the retained tree changes. Unsupported composition scopes fail closed to
    /// ordinary compilation.
    /// </summary>
    public bool EnableIncrementalScenePages { get; init; } = true;

    /// <summary>
    /// Bounds CPU-resident incremental compilation pages per compositor.
    /// </summary>
    public int MaximumIncrementalScenePages { get; init; } = 512;

    /// <summary>
    /// Bounds cached placement variants for one retained visual. A visual that
    /// exceeds this limit is treated as composition-volatile for a bounded
    /// cooldown instead of allocating a new page for every animation sample.
    /// </summary>
    public int MaximumIncrementalScenePageVariantsPerVisual { get; init; } = 2;

    /// <summary>
    /// Number of compositor frames before a composition-volatile visual may
    /// attempt to cache a stable placement again.
    /// </summary>
    public int IncrementalScenePageVolatilityCooldownFrames { get; init; } = 600;

    /// <summary>
    /// Reuses compiled pages for immutable pictures nested inside a changing
    /// parent recording. Admission starts on the second observation so
    /// one-shot pictures do not occupy the bounded cache.
    /// </summary>
    public bool EnableRetainedCompositionPictures { get; init; } = true;

    /// <summary>
    /// Bounds CPU-resident compiled pages for retained immutable pictures.
    /// </summary>
    public int MaximumRetainedCompositionPictures { get; init; } = 4096;

    /// <summary>
    /// Minimum immutable command count required before a picture is admitted.
    /// Tiny analytic pictures are cheaper to compile than to hash and append
    /// from a retained page.
    /// </summary>
    public int MinimumRetainedCompositionPictureCommands { get; init; } = 4;

    /// <summary>
    /// Removes retained picture pages that have not been replayed for this
    /// many compositor frames.
    /// </summary>
    public int RetainedCompositionPictureRetentionFrames { get; init; } = 120;

    /// <summary>
    /// Bounds inactive R8 mask textures retained for reuse. Active masks are
    /// never dropped; surplus returned textures are released after submission.
    /// </summary>
    public int MaximumPooledMaskTextures { get; init; } = 128;

    /// <summary>
    /// Automatically promotes settled translating container subtrees into a
    /// bounded-VRAM GPU texture cache so translating cards and scrolling items
    /// replay as a single textured quad without changing visual output.
    /// </summary>
    public bool EnableAutoLayerCache { get; init; } = true;

    /// <summary>
    /// Maximum GPU texture memory budget in bytes retained by the automatic
    /// translating-subtree layer cache.
    /// </summary>
    public long AutoLayerCacheBudgetBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>
    /// Consecutive content-stable frames required before a translating or
    /// high-complexity static subtree qualifies for automatic layer caching.
    /// </summary>
    public int AutoLayerCacheMinStableFrames { get; init; } = 4;

    /// <summary>
    /// Number of compositor frames an unused automatic cached layer is kept
    /// before eviction.
    /// </summary>
    public int AutoLayerCacheIdleEvictFrames { get; init; } = 120;

    /// <summary>
    /// Evaluates single-primitive isotropic rounded-rectangle <see cref="DropShadowEffect"/>
    /// visuals analytically in the main vector pass (Evan Wallace closed-form Gaussian
    /// rounded-box integral) instead of allocating per-visual offscreen blur textures.
    /// </summary>
    public bool EnableAnalyticDropShadowFastPath { get; init; } = true;

    /// <summary>
    /// Elides redundant axis-aligned clip pushes when a visual's clip strictly
    /// contains the active clip or strictly encloses its conservative subtree bounds,
    /// preserving GPU draw-call batching without altering pixels.
    /// </summary>
    public bool EnableLazyClipElision { get; init; } = true;

    /// <summary>
    /// Enables multi-threaded horizontal band compilation for large pure-vector
    /// retained visual trees using a persistent spin-then-park worker pool and
    /// adaptive row-cost balancing. Unsupported scopes automatically fall back
    /// to canonical single-threaded compilation.
    /// </summary>
    public bool EnableParallelBanding { get; init; } = true;

    /// <summary>
    /// Minimum child/visual count heuristic before parallel horizontal band
    /// compilation is attempted on full-frame redraws.
    /// </summary>
    public int ParallelBandingMinVisuals { get; init; } = 256;

    public bool PrecompileBasePipelines { get; init; }

    public uint PrimarySampleCount { get; init; } = 4;

    /// <summary>
    /// Routes outline text rendering through GPU-evaluated Slug quadratic/cubic
    /// curve bands instead of rasterizing glyphs into <see cref="GlyphAtlas"/> or
    /// <see cref="PathAtlas"/>. Automatically active when
    /// <see cref="Compositor.VectorEngine"/> is set to
    /// <see cref="Compositor.VectorRenderingEngine.SparseStrip"/>, and can also be
    /// enabled independently with the default vector engine.
    /// </summary>
    public bool EnableSlugCurveGlyphs { get; init; }

    /// <summary>
    /// Execution policy preference for <see cref="ProGPU.Compute.SparseStripVectorEngine"/>
    /// and <see cref="ProGPU.Compute.SlugGlyphEngine"/> when active.
    /// </summary>
    public ProGPU.Backend.GpuComputeExecutionPreference SparseStripExecutionPreference { get; init; } =
        ProGPU.Backend.GpuComputeExecutionPreference.Fastest;

    /// <summary>
    /// Optional optical stem darkening blend factor in <c>[0, 1]</c> for Slug curve glyphs
    /// (default <c>0</c>, disabled for exact coverage parity; values around <c>0.2..0.4</c>
    /// improve legibility of thin stems at small sizes and grazing 3D angles).
    /// </summary>
    public float SlugOpticalStemBoost { get; init; }

    internal void Validate()
    {
        if (!float.IsFinite(SlugOpticalStemBoost) || SlugOpticalStemBoost < 0f || SlugOpticalStemBoost > 1f)
            throw new ArgumentOutOfRangeException(nameof(SlugOpticalStemBoost), "SlugOpticalStemBoost must be finite and in [0, 1].");
        if (GlyphAtlasSize == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(GlyphAtlasSize));
        }
        if (InitialGlyphAtlasSize <= 4)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialGlyphAtlasSize));
        }
        if (ColorGlyphAtlasSize <= 4)
        {
            throw new ArgumentOutOfRangeException(nameof(ColorGlyphAtlasSize));
        }
        if (InitialColorGlyphAtlasSize <= 4)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialColorGlyphAtlasSize));
        }
        if (GlyphUniformStagingBytes < 256 || GlyphUniformStagingBytes % 256 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(GlyphUniformStagingBytes));
        }
        if (GlyphCoverageStagingBytes < 256 || GlyphCoverageStagingBytes % 256 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(GlyphCoverageStagingBytes));
        }
        if (PathAtlasSize == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(PathAtlasSize));
        }
        if (PathAtlasCpuCacheBudgetBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(PathAtlasCpuCacheBudgetBytes));
        }
        if (InitialVertexCount == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialVertexCount));
        }
        if (InitialIndexCount == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialIndexCount));
        }
        if (InitialBrushCount == 0 || InitialBrushCount > Compositor.MaxBrushes)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialBrushCount));
        }
        if (InitialTextStyleCount == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialTextStyleCount));
        }
        if (InitialGradientStopCount == 0 ||
            InitialGradientStopCount > Compositor.MaxGradientStops)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialGradientStopCount));
        }
        if (PrimarySampleCount is not (1 or 4))
        {
            throw new ArgumentOutOfRangeException(nameof(PrimarySampleCount));
        }
        if (MaximumIncrementalScenePages <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaximumIncrementalScenePages));
        }
        if (MaximumIncrementalScenePageVariantsPerVisual <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaximumIncrementalScenePageVariantsPerVisual));
        }
        if (IncrementalScenePageVolatilityCooldownFrames <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(IncrementalScenePageVolatilityCooldownFrames));
        }
        if (MaximumRetainedCompositionPictures <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaximumRetainedCompositionPictures));
        }
        if (MinimumRetainedCompositionPictureCommands <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MinimumRetainedCompositionPictureCommands));
        }
        if (RetainedCompositionPictureRetentionFrames <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RetainedCompositionPictureRetentionFrames));
        }
        if (MaximumPooledMaskTextures <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaximumPooledMaskTextures));
        }
        if (AutoLayerCacheBudgetBytes < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(AutoLayerCacheBudgetBytes));
        }
        if (AutoLayerCacheMinStableFrames <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(AutoLayerCacheMinStableFrames));
        }
        if (AutoLayerCacheIdleEvictFrames <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(AutoLayerCacheIdleEvictFrames));
        }
        if (ParallelBandingMinVisuals <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ParallelBandingMinVisuals));
        }
    }
}
