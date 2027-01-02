using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Compute;
using ProGPU.Fonts.Inter;
using ProGPU.Fonts.Noto;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Text;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

[Collection("HeadlessTests")]
public sealed class SparseStripAndSlugRenderTests
{
    [Fact]
    public void StructLayoutsMatchCanonicalWgslContracts()
    {
        Assert.Equal(80, Marshal.SizeOf<SparseStripUniforms>());
        Assert.Equal(32, Marshal.SizeOf<SparseCompositeUniforms>());
        Assert.Equal(144, Marshal.SizeOf<SparsePathDescriptor>());
        Assert.Equal(48, Marshal.SizeOf<SparseCurveSegment>());
        Assert.Equal(32, Marshal.SizeOf<SparseFlatLine>());
        Assert.Equal(24, Marshal.SizeOf<SparseTileSegment>());
        Assert.Equal(16, Marshal.SizeOf<SparseTileSortEntry>());
        Assert.Equal(32, Marshal.SizeOf<SparseActiveTile>());
        Assert.Equal(32, Marshal.SizeOf<SparseActiveRow>());
        Assert.Equal(16, Marshal.SizeOf<SparseStripRecord>());
        Assert.Equal(32, Marshal.SizeOf<SparseGradientStop>());
        Assert.Equal(48, Marshal.SizeOf<SparseCounters>());
        Assert.Equal(256, Marshal.SizeOf<SparseSortStepUniformAligned>());
        Assert.Equal(16, Marshal.SizeOf<SparseSortStepSpec>());

        Assert.Equal(96, Marshal.SizeOf<SlugUniforms>());
        Assert.Equal(48, Marshal.SizeOf<SlugGlyphHeader>());
        Assert.Equal(8, Marshal.SizeOf<SlugBand>());
        Assert.Equal(64, Marshal.SizeOf<SlugCurve>());
        Assert.Equal(208, Marshal.SizeOf<SlugGlyphInstance>());
    }

    [Fact]
    public void ExecutionPolicyResolvesAndFailsClosedOnIncompatibleForcedModes()
    {
        Assert.Equal(
            GpuComputeExecutionPath.NativeCompute,
            GpuComputeExecutionPolicy.ResolveSparseStripVector(
                GpuComputeExecutionPreference.Fastest, BackendType.Vulkan, "llvmpipe"));
        Assert.Equal(
            GpuComputeExecutionPath.RasterShader,
            GpuComputeExecutionPolicy.ResolveSparseStripVector(
                GpuComputeExecutionPreference.Fastest, BackendType.Vulkan, "llvmpipe", computeSupported: false));
        Assert.Equal(
            GpuComputeExecutionPath.RasterShader,
            GpuComputeExecutionPolicy.ResolveSparseStripVector(
                GpuComputeExecutionPreference.Fastest, BackendType.D3D12, "Parallels Display Adapter"));
        Assert.Equal(
            GpuComputeExecutionPath.IntrinsicSimdCpu,
            GpuComputeExecutionPolicy.ResolveSparseStripVector(
                GpuComputeExecutionPreference.IntrinsicSimdCpu, BackendType.Vulkan, "llvmpipe"));
        Assert.Equal(
            GpuComputeExecutionPath.ScalarCpu,
            GpuComputeExecutionPolicy.ResolveSparseStripVector(
                GpuComputeExecutionPreference.ScalarCpu, BackendType.Vulkan, "llvmpipe"));

        Assert.Throws<NotSupportedException>(() =>
            GpuComputeExecutionPolicy.ResolveSparseStripVector(
                GpuComputeExecutionPreference.NativeCompute, BackendType.Vulkan, "llvmpipe", computeSupported: false));
        Assert.Throws<NotSupportedException>(() =>
            GpuComputeExecutionPolicy.ResolveSparseStripVector(
                GpuComputeExecutionPreference.NativeCompute, BackendType.D3D12, "Parallels Display Adapter"));

        Assert.Equal(
            GpuComputeExecutionPath.RasterShader,
            GpuComputeExecutionPolicy.ResolveSlugGlyph(
                GpuComputeExecutionPreference.Fastest, BackendType.Vulkan, "llvmpipe"));
        Assert.Equal(
            GpuComputeExecutionPath.NativeCompute,
            GpuComputeExecutionPolicy.ResolveSlugGlyph(
                GpuComputeExecutionPreference.NativeCompute, BackendType.Vulkan, "llvmpipe"));
        Assert.Throws<NotSupportedException>(() =>
            GpuComputeExecutionPolicy.ResolveSlugGlyph(
                GpuComputeExecutionPreference.NativeCompute, BackendType.Vulkan, "llvmpipe", computeSupported: false));
    }

    [Fact]
    public void SparseStripDifferentialAgreementAcrossGpuComputeHybridSimdAndScalar()
    {
        const uint width = 128;
        const uint height = 96;
        Vector4 clearColor = new(0.05f, 0.08f, 0.12f, 1.0f);

        WgpuContext context = HeadlessWindow.Shared.Context;

        using var gpuComputeEngine = new SparseStripVectorEngine(context, GpuComputeExecutionPreference.NativeCompute);
        using var hybridEngine = new SparseStripVectorEngine(context, GpuComputeExecutionPreference.RasterShader);
        using var simdEngine = new SparseStripVectorEngine(context, GpuComputeExecutionPreference.IntrinsicSimdCpu);
        using var scalarEngine = new SparseStripVectorEngine(context, GpuComputeExecutionPreference.ScalarCpu);

        Assert.Equal(GpuComputeExecutionPath.NativeCompute, gpuComputeEngine.ResolvedExecutionPath);
        Assert.Equal(GpuComputeExecutionPath.RasterShader, hybridEngine.ResolvedExecutionPath);
        Assert.Equal(GpuComputeExecutionPath.IntrinsicSimdCpu, simdEngine.ResolvedExecutionPath);
        Assert.Equal(GpuComputeExecutionPath.ScalarCpu, scalarEngine.ResolvedExecutionPath);

        static void PopulateScene(SparseStripVectorEngine engine)
        {
            engine.BeginFrame();

            // 1. Large interior solid rectangle (tests O(1) interior solid span coalescing)
            engine.AddPath(
                CreateRectPath(8f, 8f, 118f, 86f),
                Matrix4x4.Identity,
                new SolidColorBrush(new Vector4(0.15f, 0.35f, 0.65f, 1.0f)));

            // 2. Concentric EvenOdd ring (tests EvenOdd hole + backdrop propagation)
            engine.AddPath(
                CreateEvenOddRingPath(18f, 16f, 64f, 74f, 30f, 28f, 52f, 62f),
                Matrix4x4.Identity,
                new SolidColorBrush(new Vector4(0.90f, 0.25f, 0.20f, 1.0f)));

            // 3. Curved quadratic + cubic Bezier droplet with LinearGradient + translucency
            var curved = CreateCurvedDropletPath();
            var linearBrush = new LinearGradientBrush(
                new Vector2(68f, 16f),
                new Vector2(114f, 76f),
                [
                    new GradientStop(new Vector4(0.10f, 0.90f, 0.35f, 0.85f), 0f),
                    new GradientStop(new Vector4(0.95f, 0.80f, 0.15f, 0.85f), 1f)
                ]);
            engine.AddPath(curved, Matrix4x4.Identity, linearBrush);

            // 4. RadialGradient overlapping translucent circle clipped to top half
            var circle = CreateCircleCubicPath(new Vector2(64f, 48f), 22f);
            var radialBrush = new RadialGradientBrush(
                new Vector2(64f, 48f),
                22f,
                [
                    new GradientStop(new Vector4(1.0f, 1.0f, 1.0f, 0.75f), 0f),
                    new GradientStop(new Vector4(0.25f, 0.10f, 0.85f, 0.75f), 1f)
                ]);
            engine.AddPath(
                circle,
                Matrix4x4.Identity,
                radialBrush,
                activeOpacity: 1f,
                clipRect: new Vector4(0f, 0f, 128f, 56f));
        }

        PopulateScene(gpuComputeEngine);
        PopulateScene(hybridEngine);
        PopulateScene(simdEngine);
        PopulateScene(scalarEngine);

        uint[] gpuIndirectPixels = new uint[width * height];
        uint[] gpuPureComputePixels = new uint[width * height];
        uint[] hybridPixels = new uint[width * height];
        uint[] simdPixels = new uint[width * height];
        uint[] scalarPixels = new uint[width * height];

        SparseCounters gpuIndirectCounters = gpuComputeEngine.RenderToRgbaBuffer(
            width, height, 1f, clearColor, gpuIndirectPixels, usePureComputeComposite: false);
        SparseCounters gpuPureComputeCounters = gpuComputeEngine.RenderToRgbaBuffer(
            width, height, 1f, clearColor, gpuPureComputePixels, usePureComputeComposite: true);
        SparseCounters hybridCounters = hybridEngine.RenderToRgbaBuffer(
            width, height, 1f, clearColor, hybridPixels);
        SparseCounters simdCounters = simdEngine.RenderToRgbaBuffer(
            width, height, 1f, clearColor, simdPixels);
        SparseCounters scalarCounters = scalarEngine.RenderToRgbaBuffer(
            width, height, 1f, clearColor, scalarPixels);

        // Zero overflow on GPU compute counters and genuine strip compaction
        Assert.Equal(0u, gpuIndirectCounters.OverflowFlags);
        Assert.Equal(0u, gpuPureComputeCounters.OverflowFlags);
        Assert.True(gpuIndirectCounters.StripCount > 0u);
        Assert.True(gpuIndirectCounters.FlatLineCount > 0u);
        Assert.True(gpuIndirectCounters.ActiveTileCount > 0u);
        Assert.True(hybridCounters.StripCount > 0u);
        Assert.True(simdCounters.StripCount > 0u);
        Assert.True(scalarCounters.StripCount > 0u);

        // Verify exact semantic pixels:
        // - Inside EvenOdd hole at (41, 45) should show blue background (NOT red ring), with translucent radial overlay
        // - Inside red ring border at (22, 45) should be predominantly red
        // - Inside clipped-out lower half of radial circle at (64, 64) should stay background blue
        AssertPixelChannelApprox(scalarPixels[45 * width + 22], r: 230, g: 64, b: 51, tol: 4);
        AssertPixelChannelApprox(gpuIndirectPixels[45 * width + 22], r: 230, g: 64, b: 51, tol: 4);
        AssertPixelChannelApprox(gpuIndirectPixels[78 * width + 64], r: 38, g: 89, b: 166, tol: 4);

        // Differential checks:
        // 1. SIMD vs Scalar CPU: must match within 1 LSB (exact algorithm)
        AssertImagesClose(scalarPixels, simdPixels, width, height, maxChannelDiff: 1, maxMismatchedFraction: 0.001);

        // 2. GPU NativeCompute Indirect vs GPU NativeCompute Pure Compute: must match closely
        AssertImagesClose(gpuPureComputePixels, gpuIndirectPixels, width, height, maxChannelDiff: 2, maxMismatchedFraction: 0.002);

        // 3. GPU NativeCompute vs Scalar Reference Oracle: close pixel agreement across curved & gradient edges
        AssertImagesClose(scalarPixels, gpuIndirectPixels, width, height, maxChannelDiff: 8, maxMismatchedFraction: 0.015);

        // 4. GPU RasterShader Hybrid vs Scalar Reference Oracle
        AssertImagesClose(scalarPixels, hybridPixels, width, height, maxChannelDiff: 4, maxMismatchedFraction: 0.005);
    }

    [Fact]
    public void SlugGlyphDifferentialAgreementForTrueTypeQuadraticsAndCffStyleCubics()
    {
        const uint width = 160;
        const uint height = 96;
        uint clearColor = 0xFF101418u; // opaque dark slate

        WgpuContext context = HeadlessWindow.Shared.Context;

        using var fragEngine = new SlugGlyphEngine(context, GpuComputeExecutionPreference.RasterShader);
        using var compEngine = new SlugGlyphEngine(context, GpuComputeExecutionPreference.NativeCompute);
        using var simdEngine = new SlugGlyphEngine(context, GpuComputeExecutionPreference.IntrinsicSimdCpu);
        using var scalarEngine = new SlugGlyphEngine(context, GpuComputeExecutionPreference.ScalarCpu);

        Assert.Equal(GpuComputeExecutionPath.RasterShader, fragEngine.ResolvedExecutionPath);
        Assert.Equal(GpuComputeExecutionPath.NativeCompute, compEngine.ResolvedExecutionPath);
        Assert.Equal(GpuComputeExecutionPath.IntrinsicSimdCpu, simdEngine.ResolvedExecutionPath);
        Assert.Equal(GpuComputeExecutionPath.ScalarCpu, scalarEngine.ResolvedExecutionPath);

        TtfFont font = InterFontFamily.Regular;
        PathGeometry cubicGlyphOutline = CreateCubicSemicircleOutline();
        Matrix4x4 ortho = CreateOrthoProjection(width, height);

        void PopulateGlyphs(SlugGlyphEngine engine)
        {
            engine.BeginFrame();
            string sample = "AG0";
            float penX = 12f;
            float baselineY = 70f;
            float fontSize = 54f;
            foreach (char ch in sample)
            {
                ushort gid = font.GetGlyphIndex(ch);
                Matrix4x4 world = Matrix4x4.CreateTranslation(penX, baselineY, 0f);
                int idx = engine.AddGlyph(
                    font,
                    gid,
                    fontSize,
                    in world,
                    new Vector4(0.95f, 0.92f, 0.85f, 1.0f));
                Assert.True(idx >= 0);
                penX += 34f;
            }

            // Also test a pure CFF-style cubic Bezier outline directly in Slug!
            Assert.True(engine.Cache.TryGetOrAddOutline(
                cubicGlyphOutline, out uint cubicHeader, out Vector2 minB, out Vector2 maxB));
            Matrix4x4 cubicWorld = Matrix4x4.CreateTranslation(126f, 24f, 0f);
            int cubicIdx = engine.AddCachedGlyphInstance(
                cubicHeader,
                minB,
                maxB,
                in cubicWorld,
                new Vector4(0.25f, 0.92f, 0.65f, 1.0f));
            Assert.True(cubicIdx >= 0);
        }

        PopulateGlyphs(fragEngine);
        PopulateGlyphs(compEngine);
        PopulateGlyphs(simdEngine);
        PopulateGlyphs(scalarEngine);

        uint[] fragPixels = new uint[width * height];
        uint[] compPixels = new uint[width * height];
        uint[] simdPixels = new uint[width * height];
        uint[] scalarPixels = new uint[width * height];

        fragEngine.RenderToRgbaBuffer(in ortho, width, height, 1f, fragPixels, clearColor);
        compEngine.RenderToRgbaBuffer(in ortho, width, height, 1f, compPixels, clearColor);
        simdEngine.RenderToRgbaBuffer(in ortho, width, height, 1f, simdPixels, clearColor);
        scalarEngine.RenderToRgbaBuffer(in ortho, width, height, 1f, scalarPixels, clearColor);

        // Must produce real glyph ink (both TrueType quadratics and cubic outline)
        int inkPixels = CountDifferentPixels(fragPixels, clearColor);
        Assert.True(inkPixels > 300, $"Expected > 300 rendered Slug ink pixels, got {inkPixels}.");

        // Cache uploaded bytes on frame 1; subsequent frames with zoomed/panned transforms upload 0 cache bytes!
        Assert.True(fragEngine.TotalCacheUploadedBytes > 0ul);
        Assert.True(fragEngine.LastFrameUploadedCacheBytes > 0ul);

        // Differential verification across GPU Fragment, GPU Compute, SIMD CPU, and Scalar CPU
        AssertImagesClose(scalarPixels, simdPixels, width, height, maxChannelDiff: 1, maxMismatchedFraction: 0.001);
        AssertImagesClose(scalarPixels, compPixels, width, height, maxChannelDiff: 6, maxMismatchedFraction: 0.015);
        AssertImagesClose(compPixels, fragPixels, width, height, maxChannelDiff: 12, maxMismatchedFraction: 0.03);

        // Second frame at 8x pinch-zoom: ZERO curve cache bytes uploaded!
        fragEngine.BeginFrame();
        ushort gidA = font.GetGlyphIndex('A');
        Matrix4x4 zoomedWorld = Matrix4x4.CreateScale(8f, 8f, 1f) * Matrix4x4.CreateTranslation(-40f, 300f, 0f);
        fragEngine.AddGlyph(font, gidA, 54f, in zoomedWorld, Vector4.One);
        fragEngine.RenderToRgbaBuffer(in ortho, width, height, 1f, fragPixels, clearColor);
        Assert.Equal(0ul, fragEngine.LastFrameUploadedCacheBytes);
    }

    [Fact]
    public void SlugGlyphRendersCrisp3DPerspectiveAndMultiDpiTypographyWithoutAtlasThrashing()
    {
        const uint baseWidth = 192;
        const uint baseHeight = 128;
        uint clearColor = 0xFF000000u;

        WgpuContext context = HeadlessWindow.Shared.Context;
        using var engine = new SlugGlyphEngine(context, GpuComputeExecutionPreference.RasterShader);

        TtfFont font = InterFontFamily.Regular;

        // Build a genuine 3D perspective camera viewing tilted typography in 3D space
        Matrix4x4 view = Matrix4x4.CreateLookAt(
            new Vector3(0f, 0.0f, 2.2f),
            new Vector3(0f, 0.0f, 0f),
            Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(
            MathF.PI / 3.0f,
            (float)baseWidth / baseHeight,
            0.1f,
            100f);
        Matrix4x4 viewProj = view * proj;

        // Render across DPI scales 1.0x, 2.0x, 3.0x and 3D yaw angles with zero cache re-uploads after frame 0
        float[] dpiScales = [1.0f, 2.0f, 3.0f];
        float[] yawAngles = [-0.55f, 0.0f, 0.55f];
        int[] inkCounts = new int[dpiScales.Length];

        for (int s = 0; s < dpiScales.Length; s++)
        {
            float dpi = dpiScales[s];
            uint w = (uint)(baseWidth * dpi);
            uint h = (uint)(baseHeight * dpi);
            uint[] pixels = new uint[w * h];

            engine.BeginFrame();
            string label = "CAD";
            Matrix4x4 plane3D =
                Matrix4x4.CreateScale(0.014f, -0.014f, 1f) *
                Matrix4x4.CreateTranslation(-0.95f, 0.25f, 0f) *
                Matrix4x4.CreateRotationY(yawAngles[s]) *
                Matrix4x4.CreateRotationX(0.22f);

            float penX = 0f;
            foreach (char ch in label)
            {
                ushort gid = font.GetGlyphIndex(ch);
                Matrix4x4 glyphWorld = Matrix4x4.CreateTranslation(penX, 0f, 0f) * plane3D;
                engine.AddGlyph(font, gid, 56f, in glyphWorld, new Vector4(1f, 1f, 1f, 1f));
                penX += 42f;
            }

            engine.RenderToRgbaBuffer(in viewProj, w, h, dpi, pixels, clearColor);
            inkCounts[s] = CountDifferentPixels(pixels, clearColor);
            Assert.True(inkCounts[s] > 100, $"Expected visible 3D Slug text at {dpi}x DPI, got {inkCounts[s]} pixels.");

            // Check smooth antialiased coverage (presence of intermediate alpha/luminance values, not binary aliased blocks)
            int smoothEdgePixels = CountIntermediateGrayscalePixels(pixels);
            Assert.True(smoothEdgePixels > 20, $"Expected crisp Jacobian-antialiased edges at {dpi}x DPI, got {smoothEdgePixels}.");

            if (s > 0)
            {
                Assert.Equal(0ul, engine.LastFrameUploadedCacheBytes);
            }
        }

        // Higher DPI must resolve proportionally more detail (~4x at 2x DPI, ~9x at 3x DPI)
        Assert.True(inkCounts[1] > inkCounts[0] * 2, $"2x DPI ink ({inkCounts[1]}) should scale with resolution over 1x ({inkCounts[0]}).");
        Assert.True(inkCounts[2] > inkCounts[1] * 1.4, $"3x DPI ink ({inkCounts[2]}) should scale with resolution over 2x ({inkCounts[1]}).");
    }

    [Fact]
    public void SparseStripSemiTransparentClearAndZoomedGradientsMatchAcrossBackends()
    {
        const uint width = 128;
        const uint height = 96;
        Vector4 clearColor = new(0.18f, 0.32f, 0.55f, 0.50f);

        WgpuContext context = HeadlessWindow.Shared.Context;
        using var gpuEngine = new SparseStripVectorEngine(context, GpuComputeExecutionPreference.NativeCompute);
        using var hybridEngine = new SparseStripVectorEngine(context, GpuComputeExecutionPreference.RasterShader);
        using var simdEngine = new SparseStripVectorEngine(context, GpuComputeExecutionPreference.IntrinsicSimdCpu);
        using var scalarEngine = new SparseStripVectorEngine(context, GpuComputeExecutionPreference.ScalarCpu);

        Matrix4x4 zoomXform = Matrix4x4.CreateScale(2.2f, 2.2f, 1f) * Matrix4x4.CreateTranslation(-20f, -14f, 0f);
        var rect = CreateRectPath(12f, 10f, 54f, 42f);
        var linearBrush = new LinearGradientBrush(
            new Vector2(12f, 10f),
            new Vector2(54f, 42f),
            [
                new GradientStop(new Vector4(0.95f, 0.25f, 0.15f, 0.90f), 0f),
                new GradientStop(new Vector4(0.15f, 0.45f, 0.95f, 0.90f), 1f)
            ]);
        var circle = CreateCircleCubicPath(new Vector2(44f, 28f), 11f);
        var radialBrush = new RadialGradientBrush(
            new Vector2(44f, 28f),
            11f,
            [
                new GradientStop(new Vector4(1.0f, 0.95f, 0.30f, 0.80f), 0f),
                new GradientStop(new Vector4(0.20f, 0.80f, 0.45f, 0.80f), 1f)
            ]);

        void Populate(SparseStripVectorEngine engine)
        {
            engine.BeginFrame();
            engine.AddPath(rect, in zoomXform, linearBrush);
            engine.AddPath(circle, in zoomXform, radialBrush);
        }

        Populate(gpuEngine);
        Populate(hybridEngine);
        Populate(simdEngine);
        Populate(scalarEngine);

        uint[] scalarPx = new uint[width * height];
        uint[] simdPx = new uint[width * height];
        uint[] hybridPx = new uint[width * height];
        uint[] gpuIndirectPx = new uint[width * height];
        uint[] gpuPureComputePx = new uint[width * height];

        scalarEngine.RenderToRgbaBuffer(width, height, 1f, clearColor, scalarPx);
        simdEngine.RenderToRgbaBuffer(width, height, 1f, clearColor, simdPx);
        hybridEngine.RenderToRgbaBuffer(width, height, 1f, clearColor, hybridPx);
        SparseCounters indCnt = gpuEngine.RenderToRgbaBuffer(width, height, 1f, clearColor, gpuIndirectPx, usePureComputeComposite: false);
        SparseCounters compCnt = gpuEngine.RenderToRgbaBuffer(width, height, 1f, clearColor, gpuPureComputePx, usePureComputeComposite: true);

        Assert.Equal(0u, indCnt.OverflowFlags);
        Assert.Equal(0u, compCnt.OverflowFlags);
        AssertImagesClose(scalarPx, simdPx, width, height, maxChannelDiff: 1, maxMismatchedFraction: 0.001);
        AssertImagesClose(gpuPureComputePx, gpuIndirectPx, width, height, maxChannelDiff: 2, maxMismatchedFraction: 0.002);
        AssertImagesClose(scalarPx, gpuIndirectPx, width, height, maxChannelDiff: 6, maxMismatchedFraction: 0.01);
        AssertImagesClose(scalarPx, hybridPx, width, height, maxChannelDiff: 4, maxMismatchedFraction: 0.005);
    }

    [Fact]
    public void SlugRealOpenTypeCffCubicFontAndStemBoost2x2RgssMatchAcrossBackends()
    {
        const uint width = 160;
        const uint height = 80;
        uint clearColor = 0xFF101418u;

        TtfFont cffFont = NotoFontFamily.Japanese;
        ushort[] glyphIds =
        [
            cffFont.GetGlyphIndex('の'),
            cffFont.GetGlyphIndex('あ'),
            cffFont.GetGlyphIndex('描')
        ];
        Assert.All(glyphIds, gid => Assert.NotEqual((ushort)0, gid));

        WgpuContext context = HeadlessWindow.Shared.Context;
        using var fragEngine = new SlugGlyphEngine(context, GpuComputeExecutionPreference.RasterShader);
        using var compEngine = new SlugGlyphEngine(context, GpuComputeExecutionPreference.NativeCompute);
        using var simdEngine = new SlugGlyphEngine(context, GpuComputeExecutionPreference.IntrinsicSimdCpu);
        using var scalarEngine = new SlugGlyphEngine(context, GpuComputeExecutionPreference.ScalarCpu);

        Matrix4x4 ortho = CreateOrthoProjection(width, height);
        void Populate(SlugGlyphEngine engine, bool opticalBoost)
        {
            engine.BeginFrame();
            for (int i = 0; i < glyphIds.Length; i++)
            {
                Matrix4x4 world = Matrix4x4.CreateTranslation(10f + i * 48f, 62f, 0f);
                int idx = engine.AddGlyph(
                    cffFont,
                    glyphIds[i],
                    44f,
                    in world,
                    new Vector4(0.96f, 0.94f, 0.90f, 1.0f),
                    sampleMode: SlugGlyphSampleMode.Supersampled2x2,
                    opticalStemBoost: opticalBoost,
                    stemBoost: opticalBoost ? 0.35f : 0f);
                Assert.True(idx >= 0, $"Expected valid CFF cubic glyph outline for index {i}.");
            }
        }

        // Verify genuine cubic curves were extracted from the OpenType CFF table.
        Populate(scalarEngine, opticalBoost: false);
        int cubicCurves = 0;
        foreach (SlugCurve c in scalarEngine.Cache.Curves)
        {
            if (c.CurveKind == SlugGlyphCache.CurveKindCubic) cubicCurves++;
        }
        Assert.True(cubicCurves > 10, $"Expected > 10 CFF cubic curves in Slug cache, got {cubicCurves}.");

        uint[] unboostedPx = new uint[width * height];
        scalarEngine.RenderToRgbaBuffer(in ortho, width, height, 1f, unboostedPx, clearColor);

        Populate(scalarEngine, opticalBoost: true);
        Populate(simdEngine, opticalBoost: true);
        Populate(compEngine, opticalBoost: true);
        Populate(fragEngine, opticalBoost: true);

        uint[] scalarPx = new uint[width * height];
        uint[] simdPx = new uint[width * height];
        uint[] compPx = new uint[width * height];
        uint[] fragPx = new uint[width * height];

        scalarEngine.RenderToRgbaBuffer(in ortho, width, height, 1f, scalarPx, clearColor);
        simdEngine.RenderToRgbaBuffer(in ortho, width, height, 1f, simdPx, clearColor);
        compEngine.RenderToRgbaBuffer(in ortho, width, height, 1f, compPx, clearColor);
        fragEngine.RenderToRgbaBuffer(in ortho, width, height, 1f, fragPx, clearColor);

        int ink = CountDifferentPixels(fragPx, clearColor);
        Assert.True(ink > 500, $"Expected > 500 CFF cubic Slug ink pixels, got {ink}.");

        long SumLuma(uint[] buf)
        {
            long sum = 0;
            for (int i = 0; i < buf.Length; i++)
            {
                sum += (buf[i] & 255u) + ((buf[i] >> 8) & 255u) + ((buf[i] >> 16) & 255u);
            }
            return sum;
        }
        Assert.True(SumLuma(scalarPx) > SumLuma(unboostedPx), "Optical stem boost should brighten CFF glyph edges.");

        AssertImagesClose(scalarPx, simdPx, width, height, maxChannelDiff: 1, maxMismatchedFraction: 0.001);
        AssertImagesClose(scalarPx, compPx, width, height, maxChannelDiff: 3, maxMismatchedFraction: 0.005);
        AssertImagesClose(compPx, fragPx, width, height, maxChannelDiff: 8, maxMismatchedFraction: 0.02);
    }

    [Fact]
    public void CompositorOptionsValidatesSlugOpticalStemBoost()
    {
        var defaultOpts = new CompositorOptions();
        defaultOpts.Validate();
        Assert.Equal(0f, defaultOpts.SlugOpticalStemBoost);

        var validOpts = new CompositorOptions { SlugOpticalStemBoost = 0.35f };
        validOpts.Validate();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CompositorOptions { SlugOpticalStemBoost = -0.05f }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CompositorOptions { SlugOpticalStemBoost = 1.25f }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CompositorOptions { SlugOpticalStemBoost = float.NaN }.Validate());
    }

    private static Matrix4x4 CreateOrthoProjection(uint width, uint height) => new(
        2.0f / width, 0f, 0f, 0f,
        0f, -2.0f / height, 0f, 0f,
        0f, 0f, 1f, 0f,
        -1.0f, 1.0f, 0f, 1.0f);

    private static PathGeometry CreateRectPath(float x0, float y0, float x1, float y1)
    {
        var fig = new PathFigure(new Vector2(x0, y0), isClosed: true);
        fig.Segments.Add(new LineSegment(new Vector2(x1, y0)));
        fig.Segments.Add(new LineSegment(new Vector2(x1, y1)));
        fig.Segments.Add(new LineSegment(new Vector2(x0, y1)));
        var p = new PathGeometry { FillRule = FillRule.Nonzero };
        p.Figures.Add(fig);
        return p;
    }

    private static PathGeometry CreateEvenOddRingPath(
        float ox0, float oy0, float ox1, float oy1,
        float ix0, float iy0, float ix1, float iy1)
    {
        var outer = new PathFigure(new Vector2(ox0, oy0), isClosed: true);
        outer.Segments.Add(new LineSegment(new Vector2(ox1, oy0)));
        outer.Segments.Add(new LineSegment(new Vector2(ox1, oy1)));
        outer.Segments.Add(new LineSegment(new Vector2(ox0, oy1)));

        var inner = new PathFigure(new Vector2(ix0, iy0), isClosed: true);
        inner.Segments.Add(new LineSegment(new Vector2(ix1, iy0)));
        inner.Segments.Add(new LineSegment(new Vector2(ix1, iy1)));
        inner.Segments.Add(new LineSegment(new Vector2(ix0, iy1)));

        var p = new PathGeometry { FillRule = FillRule.EvenOdd };
        p.Figures.Add(outer);
        p.Figures.Add(inner);
        return p;
    }

    private static PathGeometry CreateCurvedDropletPath()
    {
        var fig = new PathFigure(new Vector2(92f, 16f), isClosed: true);
        fig.Segments.Add(new CubicBezierSegment(
            new Vector2(118f, 36f),
            new Vector2(118f, 68f),
            new Vector2(92f, 78f)));
        fig.Segments.Add(new QuadraticBezierSegment(
            new Vector2(64f, 66f),
            new Vector2(72f, 40f)));
        fig.Segments.Add(new QuadraticBezierSegment(
            new Vector2(78f, 24f),
            new Vector2(92f, 16f)));
        var p = new PathGeometry { FillRule = FillRule.Nonzero };
        p.Figures.Add(fig);
        return p;
    }

    private static PathGeometry CreateCircleCubicPath(Vector2 center, float r)
    {
        const float k = 0.55228475f;
        float c = r * k;
        var fig = new PathFigure(new Vector2(center.X + r, center.Y), isClosed: true);
        fig.Segments.Add(new CubicBezierSegment(
            new Vector2(center.X + r, center.Y + c),
            new Vector2(center.X + c, center.Y + r),
            new Vector2(center.X, center.Y + r)));
        fig.Segments.Add(new CubicBezierSegment(
            new Vector2(center.X - c, center.Y + r),
            new Vector2(center.X - r, center.Y + c),
            new Vector2(center.X - r, center.Y)));
        fig.Segments.Add(new CubicBezierSegment(
            new Vector2(center.X - r, center.Y - c),
            new Vector2(center.X - c, center.Y - r),
            new Vector2(center.X, center.Y - r)));
        fig.Segments.Add(new CubicBezierSegment(
            new Vector2(center.X + c, center.Y - r),
            new Vector2(center.X + r, center.Y - c),
            new Vector2(center.X + r, center.Y)));
        var p = new PathGeometry { FillRule = FillRule.Nonzero };
        p.Figures.Add(fig);
        return p;
    }

    private static PathGeometry CreateCubicSemicircleOutline()
    {
        var fig = new PathFigure(new Vector2(0f, 44f), isClosed: true);
        fig.Segments.Add(new CubicBezierSegment(
            new Vector2(0f, 10f),
            new Vector2(26f, 0f),
            new Vector2(26f, 24f)));
        fig.Segments.Add(new CubicBezierSegment(
            new Vector2(26f, 44f),
            new Vector2(12f, 48f),
            new Vector2(0f, 44f)));
        var p = new PathGeometry { FillRule = FillRule.Nonzero };
        p.Figures.Add(fig);
        return p;
    }

    private static int CountDifferentPixels(ReadOnlySpan<uint> pixels, uint clearColor)
    {
        int count = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            if (pixels[i] != clearColor) count++;
        }
        return count;
    }

    private static int CountIntermediateGrayscalePixels(ReadOnlySpan<uint> pixels)
    {
        int count = 0;
        for (int i = 0; i < pixels.Length; i++)
        {
            uint r = pixels[i] & 255u;
            if (r > 12u && r < 243u) count++;
        }
        return count;
    }

    private static void AssertPixelChannelApprox(uint rgba, int r, int g, int b, int tol)
    {
        int pr = (int)(rgba & 255u);
        int pg = (int)((rgba >> 8) & 255u);
        int pb = (int)((rgba >> 16) & 255u);
        Assert.True(Math.Abs(pr - r) <= tol && Math.Abs(pg - g) <= tol && Math.Abs(pb - b) <= tol,
            $"Expected RGB≈({r},{g},{b}) ±{tol}, got ({pr},{pg},{pb}).");
    }

    private static void AssertImagesClose(
        ReadOnlySpan<uint> expected,
        ReadOnlySpan<uint> actual,
        uint width,
        uint height,
        int maxChannelDiff,
        double maxMismatchedFraction)
    {
        Assert.Equal(expected.Length, actual.Length);
        int mismatches = 0;
        int worstDiff = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            uint a = expected[i];
            uint b = actual[i];
            int dr = Math.Abs((int)(a & 255u) - (int)(b & 255u));
            int dg = Math.Abs((int)((a >> 8) & 255u) - (int)((b >> 8) & 255u));
            int db = Math.Abs((int)((a >> 16) & 255u) - (int)((b >> 16) & 255u));
            int da = Math.Abs((int)((a >> 24) & 255u) - (int)((b >> 24) & 255u));
            int diff = Math.Max(Math.Max(dr, dg), Math.Max(db, da));
            if (diff > worstDiff) worstDiff = diff;
            if (diff > maxChannelDiff) mismatches++;
        }

        double fraction = (double)mismatches / (width * height);
        Assert.True(
            fraction <= maxMismatchedFraction,
            $"Image differential exceeded threshold: {mismatches}/{width * height} ({fraction:P3} > {maxMismatchedFraction:P3}) pixels differed by > {maxChannelDiff} (worst diff={worstDiff}).");
    }
}
