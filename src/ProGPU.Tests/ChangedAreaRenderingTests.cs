using System;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed unsafe class ChangedAreaRenderingTests
{
    [Fact]
    public void RequestSurfaceCopiesPolicyMatchesSupportedBackends()
    {
        Assert.True(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.SilkNative, BackendType.Metal));
        Assert.True(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.SilkNative, BackendType.Vulkan));
        Assert.True(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.SilkNative, BackendType.D3D12));

        Assert.False(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.SilkNative, BackendType.OpenGL));
        Assert.False(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.SilkNative, BackendType.OpenGles));
        Assert.False(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.SilkNative, BackendType.D3D11));
        Assert.False(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.SilkNative, BackendType.Undefined));
        Assert.False(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.BrowserWebGpu, BackendType.Undefined));
        Assert.False(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.DawnNative, BackendType.Metal));
        Assert.False(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.DawnNative, BackendType.Vulkan));
        Assert.False(WgpuContext.CanConfigureSurfaceCopyDst(WgpuBackendKind.DawnNative, BackendType.D3D12));
    }

    [Fact]
    public void HeadlessContextRequestSurfaceCopiesMatchesActiveBackend()
    {
        using var window = new HeadlessWindow(64, 64);
        bool expected = WgpuContext.CanConfigureSurfaceCopyDst(
            window.Context.BackendKind,
            window.Context.AdapterBackendType);
        Assert.Equal(expected, window.Context.RequestSurfaceCopies());
        Assert.Equal(expected, window.Context.SurfaceCopiesEnabled);
    }

    [Fact]
    public void TileGridAndUnionMathAreBoundedAndExact()
    {
        Assert.Equal((1, 1), Compositor.ComputeChangedAreaTileGrid(1, 1));
        Assert.Equal((1, 1), Compositor.ComputeChangedAreaTileGrid(32, 32));
        Assert.Equal((2, 2), Compositor.ComputeChangedAreaTileGrid(33, 33));
        Assert.Equal((4, 3), Compositor.ComputeChangedAreaTileGrid(100, 70));

        ulong[] prev = new ulong[12];
        ulong[] curr = new ulong[12];

        // Identical tiles -> no change.
        Assert.False(Compositor.TryComputeChangedAreaUnion(
            prev, curr, 4, 3, 0, 0, 100, 70, 1f,
            out _, out _, out _, out _, out _, out _));

        // Single right-edge tile (tx=3, ty=2) clamps cleanly to 100x70.
        curr[2 * 4 + 3] = 42UL;
        Assert.True(Compositor.TryComputeChangedAreaUnion(
            prev, curr, 4, 3, 10, 20, 100, 70, 2f,
            out Rect logical, out uint px, out uint py, out uint pw, out uint ph, out bool full));
        Assert.False(full);
        Assert.Equal(10u + 96u, px);
        Assert.Equal(20u + 64u, py);
        Assert.Equal(4u, pw);
        Assert.Equal(6u, ph);
        Assert.Equal(48f, logical.X);
        Assert.Equal(32f, logical.Y);
        Assert.Equal(2f, logical.Width);
        Assert.Equal(3f, logical.Height);

        // Opposite corners differ -> covers full viewport.
        curr[0] = 99UL;
        Assert.True(Compositor.TryComputeChangedAreaUnion(
            prev, curr, 4, 3, 0, 0, 100, 70, 1f,
            out Rect fullLogical, out uint fx, out uint fy, out uint fw, out uint fh, out bool isFull));
        Assert.True(isFull);
        Assert.Equal(0u, fx);
        Assert.Equal(0u, fy);
        Assert.Equal(100u, fw);
        Assert.Equal(70u, fh);
        Assert.Equal(new Rect(0f, 0f, 100f, 70f), fullLogical);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(4u)]
    public void DrawChangedAreaOnlyMatchesFullFramePixelsAcrossCaretToggleMoveAndUnchangedFrames(uint sampleCount)
    {
        const uint width = 160;
        const uint height = 128;

        var options = CompositorOptions.Default with { PrimarySampleCount = sampleCount };
        using var window = new HeadlessWindow(width, height, options);
        window.Compositor.ClearColor = new Vector4(0.1f, 0.15f, 0.25f, 1f);
        window.Compositor.DrawChangedAreaOnly = true;

        using var retainedTarget = new GpuTexture(
            window.Context,
            width,
            height,
            window.Compositor.RenderFormat,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc,
            "Changed-area retained target");
        using var referenceTarget = new GpuTexture(
            window.Context,
            width,
            height,
            window.Compositor.RenderFormat,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc,
            "Changed-area reference target");
        using var referenceCompositor = new Compositor(
            window.Context,
            window.Compositor.RenderFormat,
            options)
        {
            ClearColor = window.Compositor.ClearColor,
            DrawChangedAreaOnly = false
        };

        Visual BuildScene(Rect? caretRect)
        {
            var root = new DrawingVisual { Size = new Vector2(width, height) };
            root.Context.DrawRectangle(
                new SolidColorBrush(new Vector4(0.8f, 0.2f, 0.2f, 1f)),
                null,
                new Rect(8f, 8f, 44f, 40f));
            root.Context.DrawRectangle(
                new SolidColorBrush(new Vector4(0.2f, 0.7f, 0.3f, 1f)),
                null,
                new Rect(100f, 72f, 48f, 44f));
            if (caretRect.HasValue)
            {
                root.Context.DrawRectangle(
                    new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                    null,
                    caretRect.Value);
            }
            return root;
        }

        // Frame 1: first frame draws full surface.
        var caretA = new Rect(70f, 16f, 2f, 16f);
        var scene1 = BuildScene(caretA);
        window.Compositor.RenderScene(scene1, width, height, retainedTarget.ViewPtr);
        Assert.Equal(new Rect(0f, 0f, width, height), window.Compositor.LastChangedArea);

        referenceCompositor.RenderScene(scene1, width, height, referenceTarget.ViewPtr);
        Assert.Equal(referenceTarget.ReadPixels(), retainedTarget.ReadPixels());

        // Frame 2: caret blinks OFF -> only tiles around caretA are redrawn, pixels stay exact.
        var scene2 = BuildScene(null);
        window.Compositor.RenderScene(scene2, width, height, retainedTarget.ViewPtr);
        Rect changed2 = window.Compositor.LastChangedArea;
        Assert.True(changed2.Width > 0f && changed2.Height > 0f);
        Assert.True(changed2.Width * changed2.Height < width * height * 0.25f,
            $"Expected small changed rect for caret blink, got {changed2}.");

        referenceCompositor.RenderScene(scene2, width, height, referenceTarget.ViewPtr);
        Assert.Equal(referenceTarget.ReadPixels(), retainedTarget.ReadPixels());

        // Frame 3: caret appears at new location -> only new caret tiles redrawn, pixels stay exact.
        var caretB = new Rect(74f, 40f, 2f, 16f);
        var scene3 = BuildScene(caretB);
        window.Compositor.RenderScene(scene3, width, height, retainedTarget.ViewPtr);
        Rect changed3 = window.Compositor.LastChangedArea;
        Assert.True(changed3.Width > 0f && changed3.Height > 0f);
        Assert.True(changed3.Width * changed3.Height < width * height * 0.25f,
            $"Expected small changed rect for caret appear, got {changed3}.");

        referenceCompositor.RenderScene(scene3, width, height, referenceTarget.ViewPtr);
        Assert.Equal(referenceTarget.ReadPixels(), retainedTarget.ReadPixels());

        // Frame 4: identical scene -> empty changed area, pixels unchanged.
        var scene4 = BuildScene(caretB);
        window.Compositor.RenderScene(scene4, width, height, retainedTarget.ViewPtr);
        Assert.Equal(0f, window.Compositor.LastChangedArea.Width);
        Assert.Equal(0f, window.Compositor.LastChangedArea.Height);
        Assert.Equal(referenceTarget.ReadPixels(), retainedTarget.ReadPixels());
    }

    [Fact]
    public void DrawChangedAreaOnlyFallsBackToFullFrameOnResizeInvalidationAndDestinationBlend()
    {
        using var window = new HeadlessWindow(128, 96);
        window.Compositor.ClearColor = new Vector4(0.05f, 0.05f, 0.08f, 1f);
        window.Compositor.DrawChangedAreaOnly = true;

        using var target1 = new GpuTexture(
            window.Context,
            128,
            96,
            window.Compositor.RenderFormat,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc,
            "Changed-area fallback target 1");
        using var target2 = new GpuTexture(
            window.Context,
            160,
            96,
            window.Compositor.RenderFormat,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc,
            "Changed-area fallback target 2");

        var visual = new DrawingVisual { Size = new Vector2(128f, 96f) };
        visual.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(0.9f, 0.4f, 0.1f, 1f)),
            null,
            new Rect(10f, 10f, 20f, 20f));

        // Frame 1 establishes history.
        window.Compositor.RenderScene(visual, 128, 96, target1.ViewPtr);
        Assert.Equal(new Rect(0f, 0f, 128f, 96f), window.Compositor.LastChangedArea);

        // Invalidation forces full redraw even for an identical frame.
        window.Compositor.InvalidateChangedArea();
        window.Compositor.RenderScene(visual, 128, 96, target1.ViewPtr);
        Assert.Equal(new Rect(0f, 0f, 128f, 96f), window.Compositor.LastChangedArea);

        // Resize / target change forces full redraw.
        window.Compositor.RenderScene(visual, 160, 96, target2.ViewPtr);
        Assert.Equal(new Rect(0f, 0f, 160f, 96f), window.Compositor.LastChangedArea);

        // Destination-sampling blend mode fails closed to full redraw.
        var blendVisual = new DrawingVisual { Size = new Vector2(160f, 96f) };
        blendVisual.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(0.2f, 0.4f, 0.8f, 1f)),
            null,
            new Rect(0f, 0f, 160f, 96f));
        blendVisual.Context.PushBlendMode(GpuBlendMode.Multiply);
        blendVisual.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(0.8f, 0.8f, 0.2f, 1f)),
            null,
            new Rect(40f, 20f, 24f, 24f));
        blendVisual.Context.PopBlendMode();

        window.Compositor.RenderScene(blendVisual, 160, 96, target2.ViewPtr);
        Assert.Equal(new Rect(0f, 0f, 160f, 96f), window.Compositor.LastChangedArea);
        // Because destination-sampling invalidated tile history, the following frame
        // also redraws in full before partial tracking resumes.
        window.Compositor.RenderScene(visual, 160, 96, target2.ViewPtr);
        Assert.Equal(new Rect(0f, 0f, 160f, 96f), window.Compositor.LastChangedArea);
        window.Compositor.RenderScene(visual, 160, 96, target2.ViewPtr);
        Assert.Equal(0f, window.Compositor.LastChangedArea.Width);
        Assert.Equal(0f, window.Compositor.LastChangedArea.Height);
    }

    [Fact]
    public void DrawChangedAreaOnlyInvalidatesHistoryWhenFrameFailsBeforeSubmission()
    {
        using var window = new HeadlessWindow(96, 96);
        window.Compositor.ClearColor = new Vector4(0.1f, 0.1f, 0.1f, 1f);
        window.Compositor.DrawChangedAreaOnly = true;

        using var target = new GpuTexture(
            window.Context,
            96,
            96,
            window.Compositor.RenderFormat,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc,
            "Changed-area failure target");

        var visual = new DrawingVisual { Size = new Vector2(96f, 96f) };
        visual.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(0.3f, 0.6f, 0.9f, 1f)),
            null,
            new Rect(8f, 8f, 20f, 20f));

        // Frame 1 succeeds and establishes history.
        window.Compositor.RenderScene(visual, 96, 96, target.ViewPtr);
        Assert.Equal(new Rect(0f, 0f, 96f, 96f), window.Compositor.LastChangedArea);

        // Frame 2 throws during PreRender before submission -> must invalidate history.
        Action<uint, uint> failingHandler = (_, _) => throw new InvalidOperationException("simulated pre-submit failure");
        window.Compositor.PreRender += failingHandler;
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                window.Compositor.RenderScene(visual, 96, 96, target.ViewPtr));
        }
        finally
        {
            window.Compositor.PreRender -= failingHandler;
        }

        // Frame 3 with identical visual MUST draw the full frame because Frame 2 failed.
        window.Compositor.RenderScene(visual, 96, 96, target.ViewPtr);
        Assert.Equal(new Rect(0f, 0f, 96f, 96f), window.Compositor.LastChangedArea);
    }
}
