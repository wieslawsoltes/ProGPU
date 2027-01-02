using FerroUI.Host.Interop;
using ProGPU.Rendering.Abstractions;
using ProGPU.Rendering.FerroUI;
using ProGPU.Windowing.Abstractions;
using ProGPU.Windowing.FerroUI;
using Xunit;
using Xunit.Abstractions;

namespace ProGPU.FerroUI.Tests;

/// <summary>
/// Live native end-to-end tests exercising <c>libferroui_host_capi</c> through
/// <see cref="FerroWindowingPlatform"/> and <see cref="FerroRenderBackend"/>.
/// Gracefully passes with a clear diagnostic note when the native shared library
/// is not staged (e.g. managed-only CI runners), and runs full pixel/hit-test/animation
/// verification when <c>FERROUI_HOST_LIB_PATH</c> is set or the native library is adjacent.
/// </summary>
public sealed class LiveNativeFerroHostTests
{
    private readonly ITestOutputHelper _output;

    public LiveNativeFerroHostTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private bool RequireNativeLibrary()
    {
        if (FerroHostLibraryLoader.IsAvailable)
        {
            _output.WriteLine($"Loaded native ferroui_host_capi from: {FerroHostLibraryLoader.LoadedLibraryPath} (caps={FerroHostLibraryLoader.Capabilities})");
            return true;
        }

        _output.WriteLine(
            $"[SKIPPED-LIVE-NATIVE] libferroui_host_capi not present ({FerroHostLibraryLoader.LastLoadError ?? "not found"}). " +
            $"Set {FerroHostLibraryLoader.EnvVarPath} to run live native end-to-end assertions.");
        return false;
    }

    [Fact]
    public void LiveNative_HeadlessEventLoopWindowUserEventAndSurfaceHandle()
    {
        if (!RequireNativeLibrary())
        {
            return;
        }

        using IProGpuEventLoop loop = FerroWindowingPlatform.Instance.CreateEventLoop(ProGpuWindowBackendKind.Headless);
        var options = ProGpuWindowOptions.Default with
        {
            Title = "ProGPU FerroUI Headless E2E",
            Width = 320f,
            Height = 240f,
            Visible = true,
        };

        using IProGpuWindow window = loop.CreateWindow(in options);
        Assert.NotEqual(0UL, window.WindowId);
        window.Show();
        window.SetTitle("ProGPU FerroUI Updated");
        window.SetSize(400f, 300f);

        ProGpuWindowMetrics metrics = window.GetMetrics();
        Assert.True(metrics.LogicalWidth > 0f);
        Assert.True(metrics.LogicalHeight > 0f);

        ProGpuSurfaceHandle surface = window.GetSurfaceHandle();
        Assert.True(surface.IsValid);
        Assert.Equal(ProGpuSurfaceKind.Headless, surface.Kind);

        const ulong expectedTag = 0x5052_4F47_5055_0001UL;
        const ulong expectedPayload = 0xDEAD_BEEF_CAFE_1234UL;
        loop.PostUserEvent(expectedTag, expectedPayload);

        var events = new ProGpuInputEvent[32];
        int count = loop.PumpEvents(timeoutMs: 0u, events);
        bool foundUserEvent = false;
        for (int i = 0; i < count; i++)
        {
            if (events[i].Kind == ProGpuEventKind.UserEvent &&
                events[i].UserTag == expectedTag &&
                events[i].UserPayload == expectedPayload)
            {
                foundUserEvent = true;
                break;
            }
        }
        Assert.True(foundUserEvent, "Expected posted user event to round-trip through the native 'FHE1' event ring.");

        loop.Clipboard.SetText("ProGPU+FerroUI");
        Assert.Equal("ProGPU+FerroUI", loop.Clipboard.GetText());
    }

    [Fact]
    public void LiveNative_RetainedVisualTreeRenderReadPixelsHitTestAndAnimation()
    {
        if (!RequireNativeLibrary())
        {
            return;
        }

        using IProGpuCompositorBackend compositor = FerroRenderBackend.Instance.CreateCompositor(ProGpuRenderBackendKind.Headless);
        using IProGpuRenderTarget target = compositor.CreateOffscreenTarget(128u, 128u, scale: 1f);
        using IProGpuSceneEncoder encoder = compositor.CreateSceneEncoder();

        const uint rootId = 1u;
        const uint rectVisualId = 2u;
        const ulong rectTag = 0x4242_1337UL;

        encoder.SetClearColor(ProGpuRgbaColor.FromRgba(10, 20, 30, 255));
        encoder.CreateVisual(rootId, ProGpuVisualKind.Container);
        encoder.CreateVisual(rectVisualId, ProGpuVisualKind.DrawList);
        encoder.SetRoot(rootId);
        encoder.SetBounds(rootId, 0f, 0f, 128f, 128f);
        encoder.SetHitTestVisible(rootId, false);
        encoder.AddChild(rootId, rectVisualId, zIndex: 1);
        encoder.SetBounds(rectVisualId, 16f, 16f, 64f, 64f);
        encoder.SetTag(rectVisualId, rectTag);
        encoder.SetHitTestVisible(rectVisualId, true);
        encoder.BeginDrawList(rectVisualId);
        encoder.DrawRect(0f, 0f, 64f, 64f, fillRgba8: ProGpuRgbaColor.FromRgba(255, 0, 0, 255));
        encoder.EndDrawList();

        compositor.SubmitScene(target, encoder);
        ProGpuFrameStats stats = compositor.RenderFrame(target, timestampSec: 0.0);
        Assert.True(stats.VisualsRendered >= 1u);

        // Verify RGBA pixel inside the red rect at (32, 32)
        byte[] rgba = target.ReadPixelsRgba(out uint w, out uint h, out uint stride);
        Assert.Equal(128u, w);
        Assert.Equal(128u, h);
        Assert.True(stride >= 128u * 4u);
        int centerOffset = (int)(32u * stride + 32u * 4u);
        Assert.Equal(255, rgba[centerOffset + 0]); // R
        Assert.Equal(0, rgba[centerOffset + 1]);   // G
        Assert.Equal(0, rgba[centerOffset + 2]);   // B
        Assert.Equal(255, rgba[centerOffset + 3]); // A

        // Verify PNG encoding header
        byte[] png = target.EncodePng();
        Assert.True(png.Length > 8);
        Assert.Equal(0x89, png[0]);
        Assert.Equal((byte)'P', png[1]);
        Assert.Equal((byte)'N', png[2]);
        Assert.Equal((byte)'G', png[3]);

        // Verify native front-to-back hit-testing
        Span<ProGpuHitTestResult> hits = stackalloc ProGpuHitTestResult[8];
        int hitCount = target.HitTestPoint(32f, 32f, hits);
        Assert.True(hitCount >= 1);
        Assert.Equal(rectVisualId, hits[0].VisualId);
        Assert.Equal(rectTag, hits[0].UserTag);
        Assert.InRange(hits[0].LocalX, 15.5f, 16.5f);
        Assert.InRange(hits[0].LocalY, 15.5f, 16.5f);

        int missCount = target.HitTestPoint(120f, 120f, hits);
        Assert.Equal(0, missCount);

        // Verify scalar & spring animations
        compositor.StartScalarAnimation(target, rectVisualId, ProGpuAnimProperty.Opacity, 1f, 0.25f, 0.5, ProGpuEasingKind.EaseOutCubic);
        ProGpuFrameStats animStats = compositor.RenderFrame(target, timestampSec: 0.25);
        Assert.True(animStats.ActiveAnimations >= 1u);
        compositor.StopAnimation(target, rectVisualId, ProGpuAnimProperty.All);

        compositor.StartSpringAnimation(target, rectVisualId, ProGpuAnimProperty.TranslateX, 0f, 20f, 0f, 180f, 18f, 1f);
        _ = compositor.RenderFrame(target, timestampSec: 0.30);
        compositor.StopAnimation(target, rectVisualId, ProGpuAnimProperty.All);

        // Verify native geometry, bitmap, and text measurement helpers
        ReadOnlySpan<ProGpuPathVerb> verbs = [ProGpuPathVerb.MoveTo, ProGpuPathVerb.LineTo, ProGpuPathVerb.LineTo, ProGpuPathVerb.Close];
        ReadOnlySpan<float> coords = [0f, 0f, 50f, 0f, 25f, 50f];
        using IProGpuGeometry geom = compositor.CreatePathGeometry(verbs, coords, ProGpuFillRule.NonZero);
        Assert.True(geom.HitTest(25f, 15f));
        ProGpuRectF bounds = geom.GetBounds();
        Assert.True(bounds.Width > 0f && bounds.Height > 0f);

        byte[] bmpPixels = new byte[4 * 4 * 4];
        Array.Fill(bmpPixels, (byte)255);
        using IProGpuBitmap bmp = compositor.CreateBitmapRgba(4u, 4u, 16u, bmpPixels);
        Assert.Equal(4u, bmp.Width);
        Assert.Equal(4u, bmp.Height);

        ProGpuTextMetrics tm = compositor.MeasureText("ProGPU", 16f);
        Assert.True(tm.Width > 0f && tm.Height > 0f);
        using IProGpuGlyphRun run = compositor.CreateGlyphRun("ProGPU", 16f);
        Assert.NotEqual(0UL, run.NativeHandle);

        // Verify additive scene opcodes & hierarchical group compositing through IProGpuSceneEncoder
        encoder.Reset();
        encoder.CreateVisual(10u, ProGpuVisualKind.Container);
        encoder.CreateVisual(11u, ProGpuVisualKind.SolidColor);
        encoder.CreateVisual(12u, ProGpuVisualKind.SolidColor);
        encoder.SetBounds(10u, 80f, 0f, 48f, 48f);
        encoder.SetOpacity(10u, 0.5f);
        encoder.SetBounds(11u, 0f, 0f, 40f, 40f);
        encoder.SetSolidColor(11u, ProGpuRgbaColor.FromRgba(0, 255, 0, 255));
        encoder.SetBounds(12u, 8f, 8f, 32f, 32f);
        encoder.SetSolidColor(12u, ProGpuRgbaColor.FromRgba(0, 0, 255, 255));
        encoder.AddChild(rootId, 10u, zIndex: 2);
        encoder.AddChild(10u, 11u, zIndex: 0);
        encoder.AddChild(10u, 12u, zIndex: 1);

        encoder.CreateVisual(20u, ProGpuVisualKind.DrawList);
        encoder.SetBounds(20u, 0f, 80f, 128f, 48f);
        encoder.AddChild(rootId, 20u, zIndex: 3);
        encoder.BeginDrawList(20u);
        ReadOnlySpan<ProGpuGradientStop> gradStops =
        [
            new ProGpuGradientStop(0f, ProGpuRgbaColor.FromRgba(255, 255, 0, 255)),
            new ProGpuGradientStop(1f, ProGpuRgbaColor.FromRgba(255, 0, 128, 255)),
        ];
        encoder.DrawRadialGradientRect(4f, 4f, 40f, 40f, 4f, 4f, 24f, 24f, 24f, 24f, 20f, 20f, gradStops);
        encoder.DrawRoundedRectExt(50f, 4f, 40f, 40f, 2f, 6f, 10f, 4f,
            fillRgba8: ProGpuRgbaColor.FromRgba(180, 60, 220, 255),
            strokeRgba8: ProGpuRgbaColor.White,
            strokeWidth: 2f,
            cap: ProGpuLineCap.Round,
            join: ProGpuLineJoin.Round);
        encoder.DrawStrokeGeometryExtHandle(geom.NativeHandle, ProGpuRgbaColor.White, 2f, ProGpuLineCap.Round, ProGpuLineJoin.Bevel, 4f, 0f, [4f, 2f]);
        encoder.EndDrawList();

        compositor.SubmitScene(target, encoder);
        _ = compositor.RenderFrame(target, timestampSec: 0.5);
        byte[] rgba2 = target.ReadPixelsRgba(out _, out _, out uint stride2);
        // Inside overlap of green (11) & blue (12) in 50% opacity group (10) at (100, 20):
        // green is occluded inside group before 50% blend over clear color (10, 20, 30) -> G ~= 10, B ~= 142
        int groupOffset = (int)(20u * stride2 + 100u * 4u);
        Assert.InRange(rgba2[groupOffset + 1], 0, 25);
        Assert.InRange(rgba2[groupOffset + 2], 110, 180);

        // Verify v1.4 additive capabilities, inline path + inline clip, batch updates, compiled DisplayList,
        // and in-place sub-rect RGBA bitmap mutation when running against a v1.4 native library.
        if (compositor is FerroCompositorBackend ferroBackend
            && encoder is FerroSceneEncoder ferroEncoder
            && ferroBackend.SupportsBitmapUpdate
            && ferroBackend.SupportsDisplayLists)
        {
            byte[] bmpBuf = new byte[16 * 16 * 4];
            for (int i = 0; i < bmpBuf.Length; i += 4)
            {
                bmpBuf[i] = 240; bmpBuf[i + 1] = 20; bmpBuf[i + 2] = 20; bmpBuf[i + 3] = 255;
            }
            using IProGpuBitmap liveBmp = ferroBackend.CreateBitmapRgba(16u, 16u, 16u * 4u, bmpBuf);
            using var dlWriter = new FerroSceneWriter(512);
            dlWriter.DrawRect(0f, 0f, 16f, 16f, fillRgba8: FerroHostColor.FromRgba(0, 0, 200, 255));
            dlWriter.DrawRect(1f, 1f, 14f, 14f, fillRgba8: FerroHostColor.FromRgba(0, 100, 200, 255));
            dlWriter.DrawBitmap(liveBmp.NativeHandle, 0f, 0f, 16f, 16f, 0f, 0f, 16f, 16f, 1f);
            using FerroDisplayList dl = ferroBackend.CreateDisplayListFromRing(dlWriter.GetWrittenSpan());

            ferroEncoder.Reset();
            ferroEncoder.CreateVisual(30u, ProGpuVisualKind.DrawList);
            ferroEncoder.UpdateVisualBatch(
                30u,
                FerroHostVisualUpdateMask.Bounds | FerroHostVisualUpdateMask.DisplayList | FerroHostVisualUpdateMask.Visible,
                x: 0f, y: 0f, width: 16f, height: 16f, visible: true, displayListHandle: dl.Handle);
            ferroEncoder.CreateVisual(31u, ProGpuVisualKind.DrawList);
            ferroEncoder.SetBounds(31u, 20f, 0f, 32f, 16f);
            ferroEncoder.BeginDrawList(31u);
            ReadOnlySpan<ProGpuPathVerb> boxVerbs = [ProGpuPathVerb.MoveTo, ProGpuPathVerb.LineTo, ProGpuPathVerb.LineTo, ProGpuPathVerb.LineTo, ProGpuPathVerb.Close];
            ReadOnlySpan<float> clipCoords = [0f, 0f, 10f, 0f, 10f, 16f, 0f, 16f];
            ferroEncoder.PushClipPathInline(boxVerbs, clipCoords, ProGpuFillRule.NonZero);
            ferroEncoder.DrawRect(0f, 0f, 32f, 16f, fillRgba8: ProGpuRgbaColor.FromRgba(20, 240, 30, 255));
            ferroEncoder.Pop(1u);
            ferroEncoder.EndDrawList();
            ferroEncoder.SetChildren(rootId, [new FerroHostChildOrder(30u, 1), new FerroHostChildOrder(31u, 2)]);

            _ = ferroBackend.SubmitAndRenderScene(target, ferroEncoder, timestampSec: 0.6);
            byte[] v14Frame1 = target.ReadPixelsRgba(out _, out _, out uint s1);
            int pBmp = (int)(8u * s1 + 8u * 4u);
            Assert.True(v14Frame1[pBmp] > 200 && v14Frame1[pBmp + 1] < 60, "Expected red DisplayList bitmap pixel.");
            int pGreenIn = (int)(8u * s1 + 25u * 4u);
            Assert.True(v14Frame1[pGreenIn + 1] > 200, "Expected inline-clipped green pixel inside clip.");
            int pGreenOut = (int)(8u * s1 + 40u * 4u);
            Assert.True(v14Frame1[pGreenOut + 1] < 60, "Expected inline-clipped pixel outside clip to remain clear.");

            // Sub-rect in-place bitmap update turns center 8x8 white without re-submitting scene!
            byte[] whitePatch = new byte[8 * 8 * 4];
            Array.Fill(whitePatch, (byte)255);
            Assert.True(ferroBackend.TryUpdateBitmapRgba(liveBmp, 4u, 4u, 8u, 8u, 8u * 4u, whitePatch));
            _ = ferroBackend.RenderFrame(target, timestampSec: 0.65);
            byte[] v14Frame2 = target.ReadPixelsRgba(out _, out _, out uint s2);
            int pBmp2 = (int)(8u * s2 + 8u * 4u);
            Assert.True(v14Frame2[pBmp2] > 230 && v14Frame2[pBmp2 + 1] > 230 && v14Frame2[pBmp2 + 2] > 230,
                "Expected sub-rect bitmap_update_rgba to auto-repaint DisplayList center white.");
        }
    }
}
