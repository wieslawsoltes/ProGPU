using System;
using System.Linq;
using System.Numerics;
using Microsoft.UI.Xaml;
using ProGPU.Backend;
using ProGPU.Backend.Dawn;
using ProGPU.Fonts.Inter;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class LayerRenderTests
{
    [Fact]
    public unsafe void DawnReplaysCompiledRenderBundle()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        using var dawn = DawnGpuContext.CreateMetalPresentation();
        using var compositor = new Compositor(
            dawn.Context,
            TextureFormat.Rgba8Unorm,
            CompositorOptions.Default with
            {
                EnableGpuHitTesting = false,
                PrimarySampleCount = 1
            });
        using var target = new GpuTexture(
            dawn.Context,
            64,
            64,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Dawn retained bundle test target");
        var visual = new SceneCacheVisual();
        visual.Measure(new Vector2(64f, 64f));
        visual.Arrange(new Rect(0f, 0f, 64f, 64f));

        compositor.RenderScene(visual, 64, 64, target.ViewPtr);

        Assert.True(compositor.Metrics.RenderBundleRecorded);
        Assert.False(compositor.Metrics.RenderBundleCacheHit);

        compositor.RenderScene(visual, 64, 64, target.ViewPtr);

        Assert.True(compositor.Metrics.SceneCacheHit);
        Assert.False(compositor.Metrics.RenderBundleRecorded);
        Assert.True(compositor.Metrics.RenderBundleCacheHit);
        AssertRed(ReadPixel(target.ReadPixels(), 64, 20, 20));
    }

    [Fact]
    public void UnchangedSceneReusesCompiledGpuBuffers()
    {
        using var window = new HeadlessWindow(64, 64);
        var visual = new SceneCacheVisual();
        window.Content = visual;

        try
        {
            window.Render();
            Assert.False(window.Compositor.Metrics.SceneCacheHit);
            Assert.True(window.Compositor.Metrics.RenderBundleRecorded);
            Assert.False(window.Compositor.Metrics.RenderBundleCacheHit);
            Assert.Equal(
                window.Compositor.Metrics.DrawCallsCount,
                window.Compositor.Metrics.RenderBundleDrawCallCount);

            window.Render();

            Assert.True(window.Compositor.Metrics.SceneCacheHit);
            Assert.False(window.Compositor.Metrics.RenderBundleRecorded);
            Assert.True(window.Compositor.Metrics.RenderBundleCacheHit);
            Assert.Equal(1, visual.RenderCount);
            AssertRed(ReadPixel(window.ReadPixels(), window.Width, 20, 20));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void CompiledRenderBundleCanBeDisabledWithoutDisablingSceneCache()
    {
        var options = CompositorOptions.Default with
        {
            EnableCompiledRenderBundles = false,
            PrimarySampleCount = 1
        };
        using var window = new HeadlessWindow(64, 64, options);
        window.Content = new SceneCacheVisual();

        window.Render();
        window.Render();

        Assert.True(window.Compositor.Metrics.SceneCacheHit);
        Assert.False(window.Compositor.Metrics.RenderBundleRecorded);
        Assert.False(window.Compositor.Metrics.RenderBundleCacheHit);
        Assert.Equal(0, window.Compositor.Metrics.RenderBundleDrawCallCount);
        AssertRed(ReadPixel(window.ReadPixels(), window.Width, 20, 20));
    }

    [Fact]
    public void PlacementOnlyRecompileReusesRetainedVisualCommands()
    {
        using var window = new HeadlessWindow(64, 64);
        var visual = new PlacementCommandVisual();
        window.Content = visual;

        try
        {
            window.Render();
            RgbaPixel background = ReadPixel(window.ReadPixels(), window.Width, 40, 40);

            visual.Offset = new Vector2(12f, 0f);
            window.Render();

            Assert.False(window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal(1, visual.RenderCount);
            byte[] pixels = window.ReadPixels();
            AssertColorNear(background, ReadPixel(pixels, window.Width, 8, 10), tolerance: 1);
            AssertRed(ReadPixel(pixels, window.Width, 20, 10));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void IncrementalPagesRecompileChangedOwnedVisualOnly()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1
        };
        using var window = new HeadlessWindow(64, 64, options);
        var first = new OwnedPageVisual(
            new Vector4(1f, 0f, 0f, 1f),
            new Vector2(4f, 4f));
        var second = new OwnedPageVisual(
            new Vector4(0f, 1f, 0f, 1f),
            new Vector2(36f, 4f));
        var host = new IncrementalPageHost(first, second);
        window.Content = host;

        try
        {
            window.Render();
            Assert.Equal(2, window.Compositor.Metrics.IncrementalScenePageCount);

            first.Transform = Matrix4x4.CreateTranslation(8f, 8f, 0f);
            window.Render();

            Assert.False(window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageHits);
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageCompilations);
            Assert.Equal(3, window.Compositor.Metrics.IncrementalScenePageCount);
            byte[] pixels = window.ReadPixels();
            AssertRed(ReadPixel(pixels, window.Width, 12, 12));
            AssertGreen(ReadPixel(pixels, window.Width, 40, 8));

            first.Invalidate();
            window.Render();

            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageHits);
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageCompilations);
            Assert.Equal(2, window.Compositor.Metrics.IncrementalScenePageCount);
            Assert.True(
                window.Compositor.Metrics.IncrementalScenePageReusedArrays > 0);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void IncrementalPagesDropPagesOfVisualsTheLastCompileDidNotReach()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1
        };
        using var window = new HeadlessWindow(64, 64, options);
        var kept = new OwnedPageVisual(
            new Vector4(1f, 0f, 0f, 1f),
            new Vector2(4f, 4f));
        var removed = new OwnedPageVisual(
            new Vector4(0f, 1f, 0f, 1f),
            new Vector2(36f, 4f));
        var host = new IncrementalPageHost(kept, removed);
        window.Content = host;

        try
        {
            window.Render();
            Assert.Equal(2, window.Compositor.Metrics.IncrementalScenePageCount);

            // The removed visual's page was still used by the previous full compile.
            host.RemoveChild(removed);
            kept.Invalidate();
            window.Render();
            Assert.Equal(2, window.Compositor.Metrics.IncrementalScenePageCount);

            // Now the previous full compile did not reach it: only the kept visual's page stays.
            kept.Invalidate();
            window.Render();
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageCount);
            byte[] pixels = window.ReadPixels();
            AssertRed(ReadPixel(pixels, window.Width, 12, 12));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void IncrementalPagesDoNotKeepARefusedVisualOfAReplacedBranchAlive()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1
        };
        using var window = new HeadlessWindow(64, 64, options);
        var kept = new OwnedPageVisual(
            new Vector4(1f, 0f, 0f, 1f),
            new Vector2(4f, 4f));
        var host = new IncrementalPageHost(kept);
        window.Content = host;

        try
        {
            // The host replaces the branch; the refused visual below it keeps its parent.
            WeakReference refused = RenderAndReplaceRefusedBranch(window, host);
            for (int frame = 0; frame < 3; frame++)
            {
                kept.Invalidate();
                window.Render();
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(refused.IsAlive);
        }
        finally
        {
            window.Content = null;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference RenderAndReplaceRefusedBranch(HeadlessWindow window, IncrementalPageHost host)
    {
        var refused = new RefusedPageVisual();
        var branch = new IncrementalPageHost(refused);
        host.AddChild(branch);
        window.Render();
        host.RemoveChild(branch);
        Assert.Same(branch, refused.Parent);
        return new WeakReference(refused);
    }

    [Fact]
    public void IncrementalPagesMergeCompatibleRetainedTextureDraws()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1
        };
        using var window = new HeadlessWindow(64, 32, options);
        using var texture = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Incremental texture page batch input",
            alphaMode: GpuTextureAlphaMode.Straight);
        texture.WritePixels<byte>([33, 211, 97, 255]);
        var first = new OwnedTexturePageVisual(texture, new Vector2(0f, 0f));
        var second = new OwnedTexturePageVisual(texture, new Vector2(20f, 0f));
        window.Content = new IncrementalPageHost(first, second);

        try
        {
            window.Render();
            Assert.Equal(2, window.Compositor.Metrics.IncrementalScenePageCount);
            Assert.Equal(1, window.Compositor.TextureDrawCallCount);

            first.Transform = Matrix4x4.CreateTranslation(4f, 0f, 0f);
            window.Render();

            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageHits);
            Assert.Equal(1, window.Compositor.TextureDrawCallCount);
            byte[] pixels = window.ReadPixels();
            Assert.Equal(
                new RgbaPixel(33, 211, 97, 255),
                ReadPixel(pixels, window.Width, 8, 8));
            Assert.Equal(
                new RgbaPixel(33, 211, 97, 255),
                ReadPixel(pixels, window.Width, 28, 8));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void IncrementalPagesReuseExactPresentationVariants()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1
        };
        using var window = new HeadlessWindow(64, 64, options);
        var visual = new PresentationOwnedPageVisual(
            new Vector4(1f, 0f, 0f, 1f),
            new Vector2(4f, 4f));
        window.Content = new IncrementalPageHost(visual);

        var grayscale = new IncrementalRenderPresentationState(
            RenderCommandPresentationDependencies.TextRendering,
            default,
            TextRenderingMode.Grayscale,
            default);
        var aliased = grayscale with
        {
            TextRenderingMode = TextRenderingMode.Aliased
        };

        try
        {
            visual.SetPresentationState(grayscale);
            window.Render();
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageCount);

            visual.SetPresentationState(aliased);
            window.Render();
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageCompilations);
            Assert.Equal(2, window.Compositor.Metrics.IncrementalScenePageCount);

            visual.SetPresentationState(grayscale);
            window.Render();
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageHits);
            Assert.Equal(0, window.Compositor.Metrics.IncrementalScenePageCompilations);
            Assert.Equal(2, window.Compositor.Metrics.IncrementalScenePageCount);

            visual.SetPresentationState(aliased);
            window.Render();
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageHits);
            Assert.Equal(0, window.Compositor.Metrics.IncrementalScenePageCompilations);
            Assert.Equal(2, window.Compositor.Metrics.IncrementalScenePageCount);
            AssertRed(ReadPixel(window.ReadPixels(), window.Width, 8, 8));

            visual.Invalidate();
            window.Render();
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageCompilations);
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageCount);
            Assert.True(
                window.Compositor.Metrics.IncrementalScenePageReusedArrays > 0);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void IncrementalPagesBackOffFromContinuouslyChangingPlacement()
    {
        var options = CompositorOptions.Default with
        {
            EnableCompiledSceneCache = false,
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            MaximumIncrementalScenePageVariantsPerVisual = 2,
            IncrementalScenePageVolatilityCooldownFrames = 4
        };
        using var window = new HeadlessWindow(64, 64, options);
        var visual = new OwnedPageVisual(
            new Vector4(1f, 0f, 0f, 1f),
            new Vector2(4f, 4f));
        var host = new IncrementalPageHost(visual);
        window.Content = host;

        try
        {
            window.Render();
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageCount);

            visual.Transform = Matrix4x4.CreateTranslation(8f, 4f, 0f);
            window.Render();
            Assert.Equal(2, window.Compositor.Metrics.IncrementalScenePageCount);

            visual.Transform = Matrix4x4.CreateTranslation(12f, 4f, 0f);
            window.Render();
            Assert.Equal(0, window.Compositor.Metrics.IncrementalScenePageCount);
            Assert.Equal(
                "Composition state is volatile",
                window.Compositor.Metrics.IncrementalScenePageRejectReason);
            Assert.Equal(0, window.Compositor.Metrics.IncrementalScenePageCompilations);

            for (int frame = 0; frame < 3; frame++)
            {
                host.Invalidate();
                window.Render();
                Assert.Equal(
                    0,
                    window.Compositor.Metrics.IncrementalScenePageCompilations);
            }

            host.Invalidate();
            window.Render();
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageCompilations);
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageCount);

            host.Invalidate();
            window.Render();
            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageHits);
            Assert.Equal(0, window.Compositor.Metrics.IncrementalScenePageCompilations);
            AssertRed(ReadPixel(window.ReadPixels(), window.Width, 16, 8));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void VolatileCommandProducerBypassesIncrementalPageCache()
    {
        var options = CompositorOptions.Default with
        {
            EnableCompiledSceneCache = false,
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1
        };
        using var window = new HeadlessWindow(64, 64, options);
        var visual = new VolatileOwnedPageVisual(
            new Vector4(1f, 0f, 0f, 1f),
            new Vector2(4f, 4f));
        window.Content = visual;

        try
        {
            window.Render();

            Assert.Equal(0, window.Compositor.Metrics.IncrementalScenePageCount);
            Assert.Equal(
                "Command producer is volatile",
                window.Compositor.Metrics.IncrementalScenePageRejectReason);
            Assert.Equal(
                0,
                window.Compositor.Metrics.IncrementalScenePageCompilations);
            AssertRed(ReadPixel(window.ReadPixels(), window.Width, 8, 8));

            visual.Invalidate();
            window.Render();

            Assert.Equal(0, window.Compositor.Metrics.IncrementalScenePageCount);
            Assert.Equal(
                0,
                window.Compositor.Metrics.IncrementalScenePageCompilations);
            AssertRed(ReadPixel(window.ReadPixels(), window.Width, 8, 8));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void IncrementalPagesBackOffWhenGlobalCacheSaturates()
    {
        var options = CompositorOptions.Default with
        {
            EnableCompiledSceneCache = false,
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            MaximumIncrementalScenePages = 2,
            IncrementalScenePageVolatilityCooldownFrames = 4
        };
        using var window = new HeadlessWindow(64, 64, options);
        var host = new IncrementalPageHost(
            new OwnedPageVisual(
                new Vector4(1f, 0f, 0f, 1f),
                new Vector2(4f, 4f)),
            new OwnedPageVisual(
                new Vector4(0f, 1f, 0f, 1f),
                new Vector2(24f, 4f)),
            new OwnedPageVisual(
                new Vector4(0f, 0f, 1f, 1f),
                new Vector2(44f, 4f)));
        window.Content = host;

        try
        {
            window.Render();

            Assert.Equal(0, window.Compositor.Metrics.IncrementalScenePageCount);
            Assert.Equal(
                "Incremental page cache is saturated",
                window.Compositor.Metrics.IncrementalScenePageRejectReason);
            byte[] pixels = window.ReadPixels();
            AssertRed(ReadPixel(pixels, window.Width, 8, 8));
            AssertGreen(ReadPixel(pixels, window.Width, 28, 8));

            host.Invalidate();
            window.Render();
            Assert.Equal(0, window.Compositor.Metrics.IncrementalScenePageCount);
            Assert.Equal(0, window.Compositor.Metrics.IncrementalScenePageCompilations);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void IncrementalPagesUploadOnlyChangedGpuBufferPages()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1
        };
        using var window = new HeadlessWindow(64, 64, options);
        var pages = new OwnedPageVisual[32];
        for (int index = 0; index < pages.Length; index++)
        {
            pages[index] = new OwnedPageVisual(
                new Vector4(1f, 0f, 0f, 1f),
                new Vector2(index % 8 * 8f, index / 8 * 8f));
        }

        window.Content = new IncrementalPageHost(pages);

        try
        {
            window.Render();
            long initialUploadBytes =
                window.Compositor.Metrics.IncrementalSceneUploadBytes;
            Assert.True(initialUploadBytes > 4096);

            pages[16].Transform *=
                Matrix4x4.CreateTranslation(1f, 1f, 0f);
            window.Render();

            CompositorMetrics metrics = window.Compositor.Metrics;
            Assert.Equal(31, metrics.IncrementalScenePageHits);
            Assert.Equal(1, metrics.IncrementalScenePageCompilations);
            Assert.True(metrics.IncrementalSceneUploadBytes > 0);
            Assert.True(
                metrics.IncrementalSceneUploadBytes < initialUploadBytes,
                $"Expected a partial upload below {initialUploadBytes} bytes, " +
                $"but uploaded {metrics.IncrementalSceneUploadBytes} bytes.");
            Assert.Equal(1, metrics.SceneUploadBatchCount);
            Assert.Equal(
                metrics.IncrementalSceneUploadPageWrites,
                metrics.SceneUploadCopyCount);
            Assert.True(
                metrics.SceneUploadArenaBytes >= 2UL * 4096UL,
                "Native scene uploads should retain a bounded two-slot " +
                "mapped ring instead of allocating queue staging per write.");

            window.Render();

            metrics = window.Compositor.Metrics;
            Assert.Equal(0, metrics.IncrementalSceneUploadBytes);
            Assert.Equal(0, metrics.SceneUploadCopyCount);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void IncrementalTextPageReplayRetainsGlyphsDuringLaterAtlasChurn()
    {
        var options = CompositorOptions.Default with
        {
            EnableCompiledSceneCache = false,
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            GlyphAtlasSize = 96,
            InitialGlyphAtlasSize = 96
        };
        using var window = new HeadlessWindow(512, 256, options);
        var retainedLabel = new OwnedTextPageVisual(
            "A",
            new Vector2(8f, 48f));
        var atlasChurn = new OwnedTextPageVisual(
            "BCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!@#$%^&*()",
            new Vector2(64f, 48f),
            lineLength: 12);
        var host = new IncrementalPageHost(retainedLabel, atlasChurn)
        {
            Width = 512f,
            Height = 256f,
            GeometryClip = PrimitivePathGeometry.CreateRectangle(
                0f,
                0f,
                512f,
                256f)
        };
        window.Content = host;

        try
        {
            window.Render();
            byte[] firstLabel = CopyPixelRegion(
                window.ReadPixels(),
                window.Width,
                x: 0,
                y: 0,
                width: 64,
                height: 64);

            atlasChurn.SetText(
                "abcdefghijklmnopqrstuvwxyz[]{}<>?/\\|`~:;,_+-=",
                lineLength: 12);
            window.Render();

            Assert.Equal(1, window.Compositor.Metrics.IncrementalScenePageHits);
            Assert.True(window.Compositor.Metrics.GlyphLastBatchNewGlyphCount > 0);
            Assert.Equal(
                firstLabel,
                CopyPixelRegion(
                    window.ReadPixels(),
                    window.Width,
                    x: 0,
                    y: 0,
                    width: 64,
                    height: 64));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void RetainedPicturesReuseNestedImmutablePagesDuringRootMutation()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            MaximumRetainedCompositionPictures = 128
        };
        using var window = new HeadlessWindow(64, 32, options);
        using var visual = new RetainedPictureMutationVisual();
        window.Content = visual;

        try
        {
            window.Render();

            visual.Advance();
            window.Render();
            Assert.InRange(
                window.Compositor.Metrics
                    .RetainedCompositionPictureCompilations,
                29,
                30);

            visual.Advance();
            window.Render();
            Assert.InRange(
                window.Compositor.Metrics.RetainedCompositionPictureHits,
                29,
                30);
            Assert.Equal(
                2,
                window.Compositor.Metrics
                    .RetainedCompositionPictureCompilations);

            visual.Advance();
            window.Render();
            CompositorMetrics metrics = window.Compositor.Metrics;
            Assert.InRange(
                metrics.RetainedCompositionPictureHits,
                30,
                31);
            Assert.Equal(0, metrics.RetainedCompositionPictureCompilations);
            Assert.InRange(
                metrics.RetainedCompositionPictureCount,
                31,
                32);
            Assert.Equal(2, metrics.DrawCallsCount);

            byte[] pixels = window.ReadPixels();
            AssertGreen(ReadPixel(pixels, window.Width, 4, 4));
            AssertRed(ReadPixel(pixels, window.Width, 28, 4));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void RetainedPictureEligibilityIsPrecomputedForSupportedStream()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1
        };
        using var window = new HeadlessWindow(64, 32, options);
        using var visual = new RetainedPicturePlacementVisual(
            includeEmbeddedVisual: false);
        window.Content = visual;

        try
        {
            Assert.True(visual.SupportsRetainedCompositionPicture);
            window.Render();

            visual.Offset = new Vector2(4f, 0f);
            window.Render();

            CompositorMetrics metrics = window.Compositor.Metrics;
            Assert.Equal(1, metrics.RetainedCompositionPictureCompilations);
            AssertGreen(ReadPixel(window.ReadPixels(), window.Width, 8, 8));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void RetainedPictureEligibilityIsPrecomputedForRejectedStream()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1
        };
        using var window = new HeadlessWindow(64, 32, options);
        using var visual = new RetainedPicturePlacementVisual(
            includeEmbeddedVisual: true);
        window.Content = visual;

        try
        {
            Assert.False(visual.SupportsRetainedCompositionPicture);
            window.Render();

            visual.Offset = new Vector2(4f, 0f);
            window.Render();

            CompositorMetrics metrics = window.Compositor.Metrics;
            Assert.Equal(0, metrics.RetainedCompositionPictureCompilations);
            AssertGreen(ReadPixel(window.ReadPixels(), window.Width, 8, 8));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void RetainedPictureEligibilityRejectsGpuTransformStreamAndClone()
    {
        using var picture = new GpuPicture(
            [
                new RenderCommand
                {
                    Type = RenderCommandType.DrawRect,
                    UseGpuTransforms = true
                }
            ],
            [],
            [],
            [],
            []);
        using GpuPicture clone = picture.Clone();

        Assert.False(picture.SupportsRetainedCompositionPicture);
        Assert.False(clone.SupportsRetainedCompositionPicture);
    }

    [Fact]
    public void EmptyOwnedCommandCacheSkipsLookupAndStillRendersChildren()
    {
        using var window = new HeadlessWindow(64, 64);
        var child = new EmbeddedColorVisual();
        var host = new EmptyOwnedCommandCacheHost(child);
        window.Content = host;

        try
        {
            window.Render();

            Assert.Equal(0, host.CommandCacheLookupCount);
            AssertRed(ReadPixel(window.ReadPixels(), window.Width, 12, 12));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void VisualInvalidationRecompilesSceneAndUpdatesPixels()
    {
        using var window = new HeadlessWindow(64, 64);
        var visual = new SceneCacheVisual();
        window.Content = visual;

        try
        {
            window.Render();
            window.Render();
            Assert.True(window.Compositor.Metrics.SceneCacheHit);

            visual.SetColor(new Vector4(0f, 1f, 0f, 1f));
            window.Render();

            Assert.False(window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal("Root version changed", window.Compositor.Metrics.SceneCacheMissReason);
            Assert.Equal(2, visual.RenderCount);
            AssertGreen(ReadPixel(window.ReadPixels(), window.Width, 20, 20));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void EmbeddedRetainedVisualInvalidationRecompilesOnlyThroughTypedDependency()
    {
        using var window = new HeadlessWindow(64, 64);
        var embedded = new EmbeddedColorVisual();
        var host = new EmbeddedVisualHost(embedded);
        window.Content = host;

        try
        {
            window.Render();
            AssertRed(ReadPixel(window.ReadPixels(), window.Width, 20, 20));

            window.Render();
            Assert.True(window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal(1, embedded.RenderCount);

            embedded.SetColor(new Vector4(0f, 1f, 0f, 1f));
            window.Render();

            Assert.False(window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal("Embedded visual changed", window.Compositor.Metrics.SceneCacheMissReason);
            Assert.Equal(2, embedded.RenderCount);
            AssertGreen(ReadPixel(window.ReadPixels(), window.Width, 20, 20));

            window.Render();
            Assert.True(window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal(2, embedded.RenderCount);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void DrawingContextRetainsVisualIdentityAndPlacementTransform()
    {
        var embedded = new Visual();
        var context = new DrawingContext();
        var transform = Matrix4x4.CreateTranslation(12f, 7f, 0f);

        context.DrawVisual(embedded, transform);

        var command = Assert.Single(context.Commands);
        Assert.Equal(RenderCommandType.DrawVisual, command.Type);
        Assert.Same(embedded, command.Visual);
        Assert.Equal(transform, command.Transform);
    }

    [Fact]
    public void EmbeddedCachedLayerRetainsTextureAcrossDirtyFrames()
    {
        using var window = new HeadlessWindow(64, 64);
        var embedded = new ScaledCachedLayerVisual();
        embedded.Measure(new Vector2(20f, 10f));
        embedded.Arrange(new Rect(0f, 0f, 20f, 10f));
        var host = new EmbeddedVisualHost(embedded);
        window.Content = host;

        window.Render();

        GpuTexture layer = Assert.IsType<GpuTexture>(
            embedded.LayerTexture);
        Assert.False(layer.IsDisposed);
        ulong textureId = layer.Id;
        Assert.True(window.Compositor.Metrics.LayerTextureBytes > 0);
        Assert.Equal(
            1,
            window.Compositor.Metrics.PersistentTextureBindGroupCount);

        embedded.Opacity = 0.75f;
        window.Render();

        Assert.Same(layer, embedded.LayerTexture);
        Assert.Equal(textureId, embedded.LayerTexture!.Id);
        Assert.False(layer.IsDisposed);
        Assert.True(window.Compositor.Metrics.LayerTextureBytes > 0);
        Assert.Equal(
            1,
            window.Compositor.Metrics.PersistentTextureBindGroupCount);
    }

    [Fact]
    public void ResizeInvalidatesCompiledSceneTarget()
    {
        using var window = new HeadlessWindow(64, 64);
        var visual = new SceneCacheVisual();
        window.Content = visual;

        try
        {
            window.Render();
            window.Render();
            Assert.True(window.Compositor.Metrics.SceneCacheHit);

            window.Resize(80, 64);
            window.Render();

            Assert.False(window.Compositor.Metrics.SceneCacheHit);
            Assert.True(window.Compositor.Metrics.RenderBundleRecorded);
            Assert.False(window.Compositor.Metrics.RenderBundleCacheHit);
            Assert.Equal(2, visual.RenderCount);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void MutableDrawingVisualDisablesCompiledSceneReuse()
    {
        using var window = new HeadlessWindow(64, 64);
        window.Content = new DrawingVisualHost();

        try
        {
            window.Render();
            window.Render();

            Assert.False(window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal("Drawing visuals active", window.Compositor.Metrics.SceneCacheMissReason);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void EmptyDrawingVisualAllowsCompiledSceneReuse()
    {
        using var window = new HeadlessWindow(64, 64);
        window.Content = new EmptyDrawingVisualHost();

        try
        {
            window.Render();
            window.Render();

            Assert.True(window.Compositor.Metrics.SceneCacheHit);
            Assert.Null(window.Compositor.Metrics.SceneCacheMissReason);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void CachedLayerCompositeIncludesVisualLocalTransform()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(160, 100);
        window.Content = new LayerHostVisual();

        try
        {
            window.Render();

            var pixels = window.ReadPixels();
            var background = ReadPixel(pixels, window.Width, x: 10, y: 10);
            var rotatedOnly = ReadPixel(pixels, window.Width, x: 100, y: 25);
            var unrotatedOnly = ReadPixel(pixels, window.Width, x: 85, y: 40);

            AssertRed(rotatedOnly);
            AssertColorNear(background, unrotatedOnly, tolerance: 12);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void CachedLayerRenderScaleControlsTextureResolution()
    {
        using var window = new HeadlessWindow(64, 64);
        var visual = new ScaledCachedLayerVisual
        {
            LayerCacheRenderScale = 2f
        };
        window.Content = visual;

        try
        {
            window.Render();
            Assert.NotNull(visual.LayerTexture);
            Assert.Equal(40u, visual.LayerTexture!.Width);
            Assert.Equal(20u, visual.LayerTexture.Height);
            AssertRed(ReadPixel(window.ReadPixels(), window.Width, 10, 5));

            visual.LayerCacheRenderScale = 0.5f;
            window.Render();
            Assert.Equal(10u, visual.LayerTexture!.Width);
            Assert.Equal(5u, visual.LayerTexture.Height);
            AssertRed(ReadPixel(window.ReadPixels(), window.Width, 10, 5));

            visual.LayerCacheRenderScale = 0f;
            window.Render();
            Assert.Null(visual.LayerTexture);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void CachedLayerCompositeAppliesVisualOpacityAndClip()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(100, 60);
        window.Content = new VisualCompositeScopeHost(new ClippedOpacityLayerVisual());

        try
        {
            window.Render();

            var pixels = window.ReadPixels();
            var visible = ReadPixel(pixels, window.Width, x: 25, y: 25);
            var clipped = ReadPixel(pixels, window.Width, x: 65, y: 25);

            AssertHalfRed(visible);
            AssertBlack(clipped);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void VisualCompositeScopeAppliesRetainedOpacityMask()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(100, 60);
        window.Content = new VisualCompositeScopeHost(new OpacityMaskedVisual());

        try
        {
            window.Render();

            var pixels = window.ReadPixels();
            var visible = ReadPixel(pixels, window.Width, x: 25, y: 25);
            var masked = ReadPixel(pixels, window.Width, x: 65, y: 25);

            AssertRed(visible);
            AssertBlack(masked);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void CachedLayerCompositeAppliesRetainedOpacityMask()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(100, 60);
        window.Content = new VisualCompositeScopeHost(new CachedOpacityMaskedVisual());

        try
        {
            window.Render();

            var pixels = window.ReadPixels();
            var visible = ReadPixel(pixels, window.Width, x: 25, y: 25);
            var masked = ReadPixel(pixels, window.Width, x: 65, y: 25);

            AssertRed(visible);
            AssertBlack(masked);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void VisualCompositeScopeAppliesRetainedPictureOpacityMask()
    {
        var recorder = new GpuPictureRecorder();
        var maskContext = recorder.BeginRecording(
            new Rect(0f, 0f, 80f, 50f));
        maskContext.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            null,
            new Rect(0f, 0f, 40f, 50f));
        using var picture = recorder.EndRecording();

        var window = HeadlessWindow.Shared;
        window.Resize(100, 60);
        window.Content = new VisualCompositeScopeHost(
            new PictureOpacityMaskedVisual(picture));

        try
        {
            window.Render();

            var pixels = window.ReadPixels();
            AssertRed(ReadPixel(pixels, window.Width, x: 25, y: 25));
            AssertBlack(ReadPixel(pixels, window.Width, x: 65, y: 25));
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void CachedLayerHitTestCachePreservesLayerAndDescendantOwners()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(100, 60);
        window.Content = new VisualCompositeScopeHost(new HitTestCachedLayerVisual());

        try
        {
            window.Render();
            window.Render();

            var index = window.Compositor.LastHitTestIndex;
            Assert.NotNull(index);
            var ownerPrimitives = index!.Primitives.Where(primitive => primitive.Id == 991).ToArray();
            var primitive = Assert.Single(ownerPrimitives);
            Assert.Equal(GpuHitTestPrimitiveKind.RectangleFill, primitive.Kind);
            Assert.Equal(new Vector2(10f, 5f), primitive.BoundsMin);
            Assert.Equal(new Vector2(90f, 55f), primitive.BoundsMax);

            var childPrimitive = Assert.Single(index.Primitives, primitive => primitive.Id == 993);
            Assert.Equal(GpuHitTestPrimitiveKind.RectangleFill, childPrimitive.Kind);
            Assert.Equal(new Vector2(20f, 15f), childPrimitive.BoundsMin);
            Assert.Equal(new Vector2(50f, 35f), childPrimitive.BoundsMax);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void PicturePlaybackContributesSubcommandsToHitTestCache()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(100, 60);
        window.Content = new PictureHitTestVisual();

        try
        {
            window.Render();

            var index = window.Compositor.LastHitTestIndex;
            Assert.NotNull(index);
            var primitive = Assert.Single(index!.Primitives, primitive => primitive.Id == 992);
            Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
            Assert.Equal(new Vector2(0f, 0f), primitive.BoundsMin);
            Assert.Equal(new Vector2(12f, 12f), primitive.BoundsMax);
        }
        finally
        {
            window.Content = null;
        }
    }

    private static RgbaPixel ReadPixel(byte[] pixels, uint width, int x, int y)
    {
        var index = ((y * (int)width) + x) * 4;
        return new RgbaPixel(
            pixels[index + 0],
            pixels[index + 1],
            pixels[index + 2],
            pixels[index + 3]);
    }

    private static byte[] CopyPixelRegion(
        byte[] pixels,
        uint sourceWidth,
        int x,
        int y,
        int width,
        int height)
    {
        var result = new byte[checked(width * height * 4)];
        int sourceStride = checked((int)sourceWidth * 4);
        int destinationStride = checked(width * 4);
        for (int row = 0; row < height; row++)
        {
            Array.Copy(
                pixels,
                checked((y + row) * sourceStride + x * 4),
                result,
                row * destinationStride,
                destinationStride);
        }
        return result;
    }

    private static void AssertRed(RgbaPixel pixel)
    {
        Assert.True(pixel.R >= 220, $"Expected cached layer to render red, found {pixel}.");
        Assert.True(pixel.G <= 35, $"Expected cached layer green channel to stay low, found {pixel}.");
        Assert.True(pixel.B <= 35, $"Expected cached layer blue channel to stay low, found {pixel}.");
        Assert.Equal(255, pixel.A);
    }

    private static void AssertHalfRed(RgbaPixel pixel)
    {
        Assert.InRange(pixel.R, 115, 140);
        Assert.InRange(pixel.G, 0, 12);
        Assert.InRange(pixel.B, 0, 12);
        Assert.Equal(255, pixel.A);
    }

    private static void AssertGreen(RgbaPixel pixel)
    {
        Assert.True(pixel.G >= 220, $"Expected scene to render green, found {pixel}.");
        Assert.True(pixel.R <= 35, $"Expected scene red channel to stay low, found {pixel}.");
        Assert.True(pixel.B <= 35, $"Expected scene blue channel to stay low, found {pixel}.");
        Assert.Equal(255, pixel.A);
    }

    private static void AssertBlack(RgbaPixel pixel)
    {
        Assert.InRange(pixel.R, 0, 12);
        Assert.InRange(pixel.G, 0, 12);
        Assert.InRange(pixel.B, 0, 12);
        Assert.Equal(255, pixel.A);
    }

    private static void AssertColorNear(RgbaPixel expected, RgbaPixel actual, int tolerance)
    {
        Assert.InRange(Math.Abs(expected.R - actual.R), 0, tolerance);
        Assert.InRange(Math.Abs(expected.G - actual.G), 0, tolerance);
        Assert.InRange(Math.Abs(expected.B - actual.B), 0, tolerance);
        Assert.InRange(Math.Abs(expected.A - actual.A), 0, tolerance);
    }

    private readonly record struct RgbaPixel(byte R, byte G, byte B, byte A);

    private sealed class SceneCacheVisual : FrameworkElement
    {
        private readonly SolidColorBrush _brush = new(new Vector4(1f, 0f, 0f, 1f));

        public int RenderCount { get; private set; }

        public SceneCacheVisual()
        {
            Width = 64f;
            Height = 64f;
        }

        public void SetColor(Vector4 color)
        {
            _brush.Color = color;
            Invalidate();
        }

        public override void OnRender(DrawingContext context)
        {
            RenderCount++;
            context.DrawRectangle(_brush, null, new Rect(0f, 0f, 64f, 64f));
        }
    }

    private sealed class PlacementCommandVisual : FrameworkElement
    {
        private readonly SolidColorBrush _brush = new(new Vector4(1f, 0f, 0f, 1f));

        public int RenderCount { get; private set; }

        public PlacementCommandVisual()
        {
            Width = 64f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            RenderCount++;
            context.DrawRectangle(_brush, null, new Rect(4f, 4f, 16f, 16f));
        }
    }

    private sealed class DrawingVisualHost : FrameworkElement
    {
        public DrawingVisualHost()
        {
            Width = 64f;
            Height = 64f;
            var drawing = new DrawingVisual { Size = new Vector2(64f, 64f) };
            drawing.Context.DrawRectangle(
                new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                null,
                new Rect(0f, 0f, 64f, 64f));
            AddChild(drawing);
        }
    }

    private sealed class EmptyDrawingVisualHost : FrameworkElement
    {
        public EmptyDrawingVisualHost()
        {
            Width = 64f;
            Height = 64f;
            AddChild(new DrawingVisual { Size = new Vector2(64f, 64f) });
        }
    }

    private sealed class IncrementalPageHost : FrameworkElement
    {
        public IncrementalPageHost(params Visual[] children)
        {
            Width = 64f;
            Height = 64f;
            foreach (Visual child in children)
            {
                AddChild(child);
            }
        }
    }

    private sealed class RetainedPictureMutationVisual : FrameworkElement,
        IDisposable
    {
        private readonly GpuPicture[] _normal = new GpuPicture[32];
        private readonly GpuPicture[] _changed = new GpuPicture[32];
        private GpuPicture _root;
        private int _changedIndex;

        public RetainedPictureMutationVisual()
        {
            Width = 64f;
            Height = 32f;
            for (int index = 0; index < _normal.Length; index++)
            {
                _normal[index] = CreateCellPicture(
                    index,
                    new Vector4(0f, 1f, 0f, 1f));
                _changed[index] = CreateCellPicture(
                    index,
                    new Vector4(1f, 0f, 0f, 1f));
            }
            _root = CreateRootPicture();
        }

        public void Advance()
        {
            _changedIndex = (_changedIndex + 1) % _normal.Length;
            GpuPicture previous = _root;
            _root = CreateRootPicture();
            Invalidate();
            previous.Dispose();
        }

        public override void OnRender(DrawingContext context) =>
            context.DrawPicture(_root);

        public void Dispose()
        {
            _root.Dispose();
            foreach (GpuPicture picture in _normal)
            {
                picture.Dispose();
            }
            foreach (GpuPicture picture in _changed)
            {
                picture.Dispose();
            }
        }

        private static GpuPicture CreateCellPicture(
            int index,
            Vector4 color)
        {
            var recorder = new GpuPictureRecorder();
            DrawingContext context = recorder.BeginRecording(
                new Rect(0f, 0f, 64f, 32f));
            context.DrawRectangle(
                new SolidColorBrush(color),
                null,
                new Rect(index % 8 * 8f, index / 8 * 8f, 4f, 4f));
            context.DrawRectangle(
                new SolidColorBrush(color),
                null,
                new Rect(index % 8 * 8f + 4f, index / 8 * 8f, 4f, 4f));
            context.DrawRectangle(
                new SolidColorBrush(color),
                null,
                new Rect(index % 8 * 8f, index / 8 * 8f + 4f, 4f, 4f));
            context.DrawRectangle(
                new SolidColorBrush(color),
                null,
                new Rect(index % 8 * 8f + 4f, index / 8 * 8f + 4f, 4f, 4f));
            return recorder.EndRecording();
        }

        private GpuPicture CreateRootPicture()
        {
            var recorder = new GpuPictureRecorder();
            DrawingContext context = recorder.BeginRecording(
                new Rect(0f, 0f, 64f, 32f));
            for (int index = 0; index < _normal.Length; index++)
            {
                context.DrawPicture(
                    index == _changedIndex
                        ? _changed[index]
                        : _normal[index]);
            }
            return recorder.EndRecording();
        }
    }

    private sealed class RetainedPicturePlacementVisual : FrameworkElement,
        IDisposable
    {
        private readonly GpuPicture _picture;
        private readonly EmbeddedColorVisual? _embedded;

        public RetainedPicturePlacementVisual(bool includeEmbeddedVisual)
        {
            Width = 64f;
            Height = 32f;
            var recorder = new GpuPictureRecorder();
            DrawingContext context = recorder.BeginRecording(
                new Rect(0f, 0f, 64f, 32f));
            var green = new SolidColorBrush(
                new Vector4(0f, 1f, 0f, 1f));
            context.DrawRectangle(
                green,
                null,
                new Rect(0f, 0f, 8f, 8f));
            context.DrawRectangle(
                green,
                null,
                new Rect(8f, 0f, 8f, 8f));
            context.DrawRectangle(
                green,
                null,
                new Rect(0f, 8f, 8f, 8f));
            if (includeEmbeddedVisual)
            {
                _embedded = new EmbeddedColorVisual();
                context.DrawVisual(
                    _embedded,
                    Matrix4x4.CreateTranslation(24f, 0f, 0f));
            }
            else
            {
                context.DrawRectangle(
                    green,
                    null,
                    new Rect(8f, 8f, 8f, 8f));
            }
            _picture = recorder.EndRecording();
        }

        public override void OnRender(DrawingContext context) =>
            context.DrawPicture(_picture);

        public bool SupportsRetainedCompositionPicture =>
            _picture.SupportsRetainedCompositionPicture;

        public void Dispose() => _picture.Dispose();
    }

    private sealed class OwnedPageVisual : FrameworkElement,
        IIncrementalRenderCommandCache
    {
        private readonly DrawingContext _commands = new();

        public OwnedPageVisual(Vector4 color, Vector2 offset)
        {
            Width = 20f;
            Height = 20f;
            Transform = Matrix4x4.CreateTranslation(
                offset.X,
                offset.Y,
                0f);
            _commands.DrawRectangle(
                new SolidColorBrush(color),
                null,
                new Rect(0f, 0f, 20f, 20f));
        }

        public DrawingContext GetOrUpdateRenderCommandCache() => _commands;
    }

    // Its commands cannot be held by a page, so the compositor notes that it refused this content.
    private sealed class RefusedPageVisual : FrameworkElement,
        IIncrementalRenderCommandCache
    {
        private readonly DrawingContext _commands = new();

        public RefusedPageVisual()
        {
            Width = 20f;
            Height = 20f;
            Transform = Matrix4x4.CreateTranslation(36f, 4f, 0f);
            var clip = new PathGeometry();
            var figure = new PathFigure(new Vector2(0f, 0f)) { IsClosed = true };
            figure.Segments.Add(new LineSegment(new Vector2(20f, 0f)));
            figure.Segments.Add(new LineSegment(new Vector2(0f, 20f)));
            clip.Figures.Add(figure);
            _commands.PushGeometryClip(clip);
            _commands.DrawRectangle(
                new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)),
                null,
                new Rect(0f, 0f, 20f, 20f));
            _commands.PopGeometryClip();
        }

        public DrawingContext GetOrUpdateRenderCommandCache() => _commands;
    }

    private sealed class OwnedTexturePageVisual : FrameworkElement,
        IIncrementalRenderCommandCache
    {
        private readonly DrawingContext _commands = new();

        public OwnedTexturePageVisual(GpuTexture texture, Vector2 offset)
        {
            Width = 16f;
            Height = 16f;
            Transform = Matrix4x4.CreateTranslation(offset.X, offset.Y, 0f);
            _commands.DrawTexture(texture, new Rect(0f, 0f, 16f, 16f));
        }

        public DrawingContext GetOrUpdateRenderCommandCache() => _commands;
    }

    private sealed class OwnedTextPageVisual : FrameworkElement,
        IIncrementalRenderCommandCache
    {
        private readonly DrawingContext _commands = new();
        private readonly float _textY;

        public OwnedTextPageVisual(
            string text,
            Vector2 offset,
            int lineLength = int.MaxValue)
        {
            Width = 448f;
            Height = 256f;
            _textY = offset.Y;
            Transform = Matrix4x4.CreateTranslation(
                offset.X,
                0f,
                0f);
            RecordText(text, lineLength);
        }

        public void SetText(string text, int lineLength)
        {
            _commands.Clear();
            RecordText(text, lineLength);
            Invalidate();
        }

        private void RecordText(string text, int lineLength)
        {
            var brush = new SolidColorBrush(Vector4.One);
            int start = 0;
            int line = 0;
            while (start < text.Length)
            {
                int count = Math.Min(lineLength, text.Length - start);
                _commands.DrawText(
                    text.Substring(start, count),
                    InterFontFamily.Regular,
                    36f,
                    brush,
                    new Vector2(0f, _textY + line * 40f));
                start += count;
                line++;
            }
        }

        public DrawingContext GetOrUpdateRenderCommandCache() => _commands;
    }

    private sealed class PresentationOwnedPageVisual : FrameworkElement,
        IIncrementalRenderCommandCache
    {
        private readonly DrawingContext _commands = new();
        private IncrementalRenderPresentationState _presentationState;

        public PresentationOwnedPageVisual(Vector4 color, Vector2 offset)
        {
            Width = 20f;
            Height = 20f;
            Transform = Matrix4x4.CreateTranslation(
                offset.X,
                offset.Y,
                0f);
            _commands.DrawRectangle(
                new SolidColorBrush(color),
                null,
                new Rect(0f, 0f, 20f, 20f));
        }

        IncrementalRenderPresentationState
            IIncrementalRenderCommandCache.IncrementalPresentationState =>
                _presentationState;

        public DrawingContext GetOrUpdateRenderCommandCache() => _commands;

        public void SetPresentationState(
            in IncrementalRenderPresentationState presentationState)
        {
            if (_presentationState == presentationState)
                return;

            _presentationState = presentationState;
            InvalidateVisualState();
        }
    }

    private sealed class VolatileOwnedPageVisual : FrameworkElement,
        IIncrementalRenderCommandCache
    {
        private readonly DrawingContext _commands = new();

        public VolatileOwnedPageVisual(Vector4 color, Vector2 offset)
        {
            Width = 20f;
            Height = 20f;
            Transform = Matrix4x4.CreateTranslation(
                offset.X,
                offset.Y,
                0f);
            _commands.DrawRectangle(
                new SolidColorBrush(color),
                null,
                new Rect(0f, 0f, 20f, 20f));
        }

        bool IIncrementalRenderCommandCache.CanCacheIncrementalPage => false;

        public DrawingContext GetOrUpdateRenderCommandCache() => _commands;
    }

    private sealed class EmbeddedVisualHost : FrameworkElement, IOwnedRenderCommandCache
    {
        private readonly DrawingContext _commands = new();

        public EmbeddedVisualHost(Visual embedded)
        {
            Width = 64f;
            Height = 64f;
            _commands.DrawVisual(embedded, Matrix4x4.CreateTranslation(8f, 8f, 0f));
        }

        public DrawingContext GetOrUpdateRenderCommandCache() => _commands;
    }

    private sealed class EmptyOwnedCommandCacheHost : FrameworkElement, IOwnedRenderCommandCache
    {
        private readonly DrawingContext _commands = new();

        public EmptyOwnedCommandCacheHost(Visual child)
        {
            Width = 64f;
            Height = 64f;
            AddChild(child);
        }

        public int CommandCacheLookupCount { get; private set; }

        bool IOwnedRenderCommandCache.HasRenderCommands => false;

        public DrawingContext GetOrUpdateRenderCommandCache()
        {
            CommandCacheLookupCount++;
            return _commands;
        }
    }

    private sealed class EmbeddedColorVisual : Visual
    {
        private Vector4 _color = new(1f, 0f, 0f, 1f);

        public EmbeddedColorVisual()
        {
            Size = new Vector2(24f, 24f);
        }

        public int RenderCount { get; private set; }

        public void SetColor(Vector4 color)
        {
            _color = color;
            Invalidate();
        }

        public override void OnRender(DrawingContext context)
        {
            RenderCount++;
            context.DrawRectangle(
                new SolidColorBrush(_color),
                null,
                new Rect(0f, 0f, 24f, 24f));
        }
    }

    private sealed class VisualCompositeScopeHost : FrameworkElement
    {
        private readonly FrameworkElement _child;
        private readonly SolidColorBrush _background = new(new Vector4(0f, 0f, 0f, 1f));

        public VisualCompositeScopeHost(FrameworkElement child)
        {
            _child = child;
            Width = 100f;
            Height = 60f;
            AddChild(_child);
        }

        protected override Vector2 MeasureOverride(Vector2 availableSize)
        {
            _child.Measure(new Vector2(80f, 50f));
            return availableSize;
        }

        protected override void ArrangeOverride(Rect arrangeRect)
        {
            _child.Arrange(new Rect(10f, 5f, 80f, 50f));
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(_background, null, new Rect(0f, 0f, 100f, 60f));
        }
    }

    private sealed class LayerHostVisual : FrameworkElement
    {
        private readonly RotatedCachedLayerVisual _layer = new();

        public LayerHostVisual()
        {
            Width = 160f;
            Height = 100f;
            AddChild(_layer);
        }

        protected override Vector2 MeasureOverride(Vector2 availableSize)
        {
            _layer.Measure(new Vector2(40f, 20f));
            return availableSize;
        }

        protected override void ArrangeOverride(Rect arrangeRect)
        {
            _layer.Arrange(new Rect(80f, 30f, 40f, 20f));
        }
    }

    private sealed class RotatedCachedLayerVisual : FrameworkElement
    {
        public RotatedCachedLayerVisual()
        {
            Width = 40f;
            Height = 20f;
            Rotation = MathF.PI * 0.5f;
            CacheAsLayer = true;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(
                new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                null,
                new Rect(0f, 0f, 40f, 20f));
        }
    }

    private sealed class ScaledCachedLayerVisual : FrameworkElement
    {
        private readonly SolidColorBrush _red =
            new(new Vector4(1f, 0f, 0f, 1f));

        public ScaledCachedLayerVisual()
        {
            Width = 20f;
            Height = 10f;
            CacheAsLayer = true;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(
                _red,
                null,
                new Rect(0f, 0f, 20f, 10f));
        }
    }

    private sealed class ClippedOpacityLayerVisual : FrameworkElement
    {
        private readonly SolidColorBrush _red = new(new Vector4(1f, 0f, 0f, 1f));

        public ClippedOpacityLayerVisual()
        {
            Width = 80f;
            Height = 50f;
            CacheAsLayer = true;
            Opacity = 0.5f;
            ClipBounds = new Rect(0f, 0f, 40f, 50f);
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(_red, null, new Rect(0f, 0f, 80f, 50f));
        }
    }

    private class OpacityMaskedVisual : FrameworkElement
    {
        private readonly SolidColorBrush _red = new(new Vector4(1f, 0f, 0f, 1f));

        public OpacityMaskedVisual()
        {
            Width = 80f;
            Height = 50f;
            OpacityMask = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f));
            OpacityMaskBounds = new Rect(0f, 0f, 40f, 50f);
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(_red, null, new Rect(0f, 0f, 80f, 50f));
        }
    }

    private sealed class CachedOpacityMaskedVisual : OpacityMaskedVisual
    {
        public CachedOpacityMaskedVisual()
        {
            CacheAsLayer = true;
        }
    }

    private sealed class PictureOpacityMaskedVisual : FrameworkElement
    {
        private readonly SolidColorBrush _red =
            new(new Vector4(1f, 0f, 0f, 1f));

        public PictureOpacityMaskedVisual(GpuPicture picture)
        {
            Width = 80f;
            Height = 50f;
            OpacityMaskPicture = picture;
            OpacityMaskBounds = new Rect(0f, 0f, 80f, 50f);
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(
                _red,
                null,
                new Rect(0f, 0f, 80f, 50f));
        }
    }

    private sealed class HitTestCachedLayerVisual : FrameworkElement
    {
        private readonly SolidColorBrush _red = new(new Vector4(1f, 0f, 0f, 1f));
        private readonly FrameworkElement _child;

        public HitTestCachedLayerVisual()
        {
            Width = 80f;
            Height = 50f;
            CacheAsLayer = true;
            HitTestId = 991;

            _child = new FrameworkElement
            {
                Width = 30f,
                Height = 20f,
                HitTestId = 993
            };
            AddChild(_child);
        }

        protected override Vector2 MeasureOverride(Vector2 availableSize)
        {
            _child.Measure(new Vector2(30f, 20f));
            return availableSize;
        }

        protected override void ArrangeOverride(Rect arrangeRect)
        {
            _child.Arrange(new Rect(10f, 10f, 30f, 20f));
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(_red, null, new Rect(0f, 0f, 80f, 50f));
        }
    }

    private sealed class PictureHitTestVisual : FrameworkElement
    {
        private readonly GpuPicture _picture;

        public PictureHitTestVisual()
        {
            Width = 100f;
            Height = 60f;

            _picture = new GpuPicture(
                [
                    new RenderCommand
                    {
                        Type = RenderCommandType.PushClip,
                        Rect = new Rect(0f, 0f, 12f, 12f)
                    },
                    new RenderCommand
                    {
                        Type = RenderCommandType.DrawPolyline,
                        HitTestId = 992,
                        Pen = new Pen(new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)), 2f),
                        PointBufferOffset = 0,
                        PointBufferCount = 3
                    },
                    new RenderCommand
                    {
                        Type = RenderCommandType.PopClip
                    }
                ],
                [
                    new Vector2(0f, 0f),
                    new Vector2(20f, 0f),
                    new Vector2(20f, 20f)
                ],
                [],
                [],
                []);
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawPicture(_picture);
        }
    }
}
