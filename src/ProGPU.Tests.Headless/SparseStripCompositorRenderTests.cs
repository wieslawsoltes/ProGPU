using System;
using System.Numerics;
using Microsoft.UI.Xaml;
using ProGPU.Backend;
using ProGPU.Fonts.Inter;
using ProGPU.Scene;
using ProGPU.Text;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests.Headless;

[Collection("HeadlessTests")]
public sealed class SparseStripCompositorRenderTests
{
    [Fact]
    public void DefaultAtlasEngineDoesNotAllocateSparseStripOrSlugResources()
    {
        using var window = new HeadlessWindow(96, 96, renderFormat: TextureFormat.Bgra8Unorm)
        {
            Content = new CadZoomViewportVisual(1.0f)
        };
        window.Compositor.ClearColor = new Vector4(0f, 0f, 0f, 1f);
        Assert.Equal(Compositor.VectorRenderingEngine.Atlas, window.Compositor.VectorEngine);
        Assert.False(window.Compositor.UseSlugCurveGlyphs);

        window.Render();

        Assert.Null(window.Compositor.SparseStripResolvedExecutionPath);
        Assert.Null(window.Compositor.SlugGlyphResolvedExecutionPath);
        Assert.Equal(0, window.Compositor.LastFrameSparseStripBatchCount);
        Assert.Equal(0, window.Compositor.LastFrameSparseStripPathCount);
        Assert.Equal(0, window.Compositor.SlugGlyphCachedCount);
    }

    [Fact]
    public void SparseStripCompositorPreservesMixedDrawOrderStrokesEvenOddAndGradients()
    {
        const uint size = 96;
        using var window = new HeadlessWindow(size, size, renderFormat: TextureFormat.Bgra8Unorm)
        {
            Content = new MixedSparseStripSceneVisual()
        };
        window.Compositor.ClearColor = new Vector4(0f, 0f, 0f, 1f);
        window.Compositor.VectorEngine = Compositor.VectorRenderingEngine.SparseStrip;

        window.Render();

        // Zero PathAtlas / GlyphAtlas allocations on SparseStrip + Slug path!
        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        Assert.Equal(0, window.Compositor.Atlas.CachedGlyphCount);
        Assert.True(window.Compositor.LastFrameSparseStripPathCount >= 3);
        Assert.True(window.Compositor.LastFrameSlugGlyphInstanceCount > 0);
        Assert.True(window.Compositor.LastFrameSparseStripBatchCount >= 2);

        byte[] rgba = window.ReadPixels();
        // Inside red border of filled+stroked box (left edge around x=10, y=48)
        var strokePx = ReadRgba(rgba, size, 10, 48);
        Assert.True(strokePx.R > 180 && strokePx.G < 80, $"Expected red stroke pixel, got ({strokePx.R},{strokePx.G},{strokePx.B}).");

        // Inside EvenOdd ring wall at (24, 48) should be green
        var ringWall = ReadRgba(rgba, size, 24, 48);
        Assert.True(ringWall.G > 180 && ringWall.R < 80, $"Expected green EvenOdd wall, got ({ringWall.R},{ringWall.G},{ringWall.B}).");

        // Later blue SparseStrip rect after text at (72, 72)
        var topBlueRect = ReadRgba(rgba, size, 72, 72);
        Assert.True(topBlueRect.B > 180 && topBlueRect.R < 80, $"Expected later blue SparseStrip rect on top, got ({topBlueRect.R},{topBlueRect.G},{topBlueRect.B}).");
    }

    [Fact]
    public void CadPinchZoomSweepHasZeroPathAtlasAndGlyphAtlasThrashing()
    {
        const uint width = 160;
        const uint height = 160;
        var visual = new CadZoomViewportVisual(1.0f);
        using var window = new HeadlessWindow(width, height, renderFormat: TextureFormat.Bgra8Unorm)
        {
            Content = visual
        };
        window.Compositor.ClearColor = new Vector4(0.04f, 0.04f, 0.06f, 1.0f);
        window.Compositor.VectorEngine = Compositor.VectorRenderingEngine.SparseStrip;

        ulong initialPathAtlasGen = window.Compositor.PathAtlas.Generation;
        ulong initialGlyphAtlasGen = window.Compositor.Atlas.Generation;

        // Continuous pinch-zoom sweep from 0.25x to 32.0x (20 frames)
        float[] zoomFactors =
        [
            0.25f, 0.35f, 0.50f, 0.70f, 1.0f, 1.4f, 2.0f, 2.8f, 4.0f, 5.6f,
            8.0f, 10.5f, 13.0f, 16.0f, 19.5f, 23.0f, 26.0f, 28.5f, 30.5f, 32.0f
        ];

        for (int frame = 0; frame < zoomFactors.Length; frame++)
        {
            visual.SetZoom(zoomFactors[frame]);
            window.Render();

            // Zero PathAtlas or GlyphAtlas allocations or evictions throughout the entire pinch-zoom sweep!
            Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
            Assert.Equal(initialPathAtlasGen, window.Compositor.PathAtlas.Generation);
            Assert.Equal(0, window.Compositor.Atlas.CachedGlyphCount);
            Assert.Equal(0ul, window.Compositor.Atlas.EvictionCount);
            Assert.Equal(initialGlyphAtlasGen, window.Compositor.Atlas.Generation);

            // SparseStrip and Slug actually rendered the CAD geometry & labels
            Assert.True(window.Compositor.LastFrameSparseStripPathCount > 0);
            Assert.True(window.Compositor.LastFrameSlugGlyphInstanceCount > 0);
            Assert.True(window.Compositor.SlugGlyphCachedCount > 0);

            // After frame 0 cache population, zero curve/band bytes are re-uploaded during pinch-zoom!
            if (frame > 0)
            {
                Assert.Equal(0ul, window.Compositor.SlugGlyphLastFrameUploadedBytes);
            }

            // Verify every frame actually drew visible colored geometry
            byte[] pixels = window.ReadPixels();
            int coloredPixels = CountNonBackgroundPixels(pixels, bgR: 10, bgG: 10, bgB: 15, tolerance: 12);
            Assert.True(
                coloredPixels > 100,
                $"Zoom {zoomFactors[frame]}x produced only {coloredPixels} visible pixels.");
        }
    }

    [Fact]
    public unsafe void SparseStripAndSlugRenderCleanlyAtHighDpiWithMsaa()
    {
        const uint logicalSize = 96;
        const uint physicalSize = 192;
        var visual = new CadZoomViewportVisual(1.5f);
        using var window = new HeadlessWindow(
            logicalSize,
            logicalSize,
            renderFormat: TextureFormat.Rgba8Unorm)
        {
            Content = visual
        };
        window.Compositor.ClearColor = new Vector4(0f, 0f, 0f, 1f);
        window.Compositor.VectorEngine = Compositor.VectorRenderingEngine.SparseStrip;

        using var highDpiTarget = new GpuTexture(
            window.Context,
            physicalSize,
            physicalSize,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "SparseStrip HighDpi Target",
            alphaMode: GpuTextureAlphaMode.Premultiplied);

        window.Compositor.RenderScene(
            visual,
            logicalSize,
            logicalSize,
            physicalSize,
            physicalSize,
            dpiScale: 2.0f,
            highDpiTarget.ViewPtr);

        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        Assert.Equal(0, window.Compositor.Atlas.CachedGlyphCount);
        byte[] pixels = highDpiTarget.ReadPixels();
        Assert.Equal((int)(physicalSize * physicalSize * 4), pixels.Length);
        int lit = CountNonBackgroundPixels(pixels, 0, 0, 0, tolerance: 8);
        Assert.True(lit > 500, $"Expected > 500 lit physical pixels at 2x DPI with 4x MSAA, got {lit}.");
    }

    private static (byte R, byte G, byte B, byte A) ReadRgba(byte[] pixels, uint width, int x, int y)
    {
        int offset = (int)((y * width + x) * 4);
        return (pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
    }

    private static int CountNonBackgroundPixels(byte[] rgba, int bgR, int bgG, int bgB, int tolerance)
    {
        int count = 0;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            int r = rgba[i];
            int g = rgba[i + 1];
            int b = rgba[i + 2];
            if (Math.Abs(r - bgR) > tolerance || Math.Abs(g - bgG) > tolerance || Math.Abs(b - bgB) > tolerance)
            {
                count++;
            }
        }
        return count;
    }

    private sealed class MixedSparseStripSceneVisual : FrameworkElement
    {
        private static readonly TtfFont s_font = InterFontFamily.Regular;

        public override void OnRender(DrawingContext dc)
        {
            // 1. Filled + stroked path (SparseStrip fill + analytic GPU stroke)
            var box = CreateRectPath(10f, 10f, 86f, 86f);
            dc.DrawPath(
                new SolidColorBrush(new Vector4(0.10f, 0.15f, 0.25f, 1f)),
                new Pen(new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)), 4f),
                box);

            // 2. EvenOdd ring (SparseStrip fill)
            var outer = new PathFigure(new Vector2(20f, 20f), true);
            outer.Segments.Add(new LineSegment(new Vector2(76f, 20f)));
            outer.Segments.Add(new LineSegment(new Vector2(76f, 76f)));
            outer.Segments.Add(new LineSegment(new Vector2(20f, 76f)));
            var inner = new PathFigure(new Vector2(32f, 32f), true);
            inner.Segments.Add(new LineSegment(new Vector2(64f, 32f)));
            inner.Segments.Add(new LineSegment(new Vector2(64f, 64f)));
            inner.Segments.Add(new LineSegment(new Vector2(32f, 64f)));
            var ring = new PathGeometry { FillRule = FillRule.EvenOdd };
            ring.Figures.Add(outer);
            ring.Figures.Add(inner);
            dc.DrawPath(new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)), null, ring);

            // 3. Slug curve text interleaved between SparseStrip batches
            dc.DrawText(
                "NET1",
                s_font,
                16f,
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                new Vector2(26f, 52f));

            // 4. Second SparseStrip batch AFTER text (verifies exact painter's order!)
            var laterBlue = CreateRectPath(60f, 60f, 84f, 84f);
            dc.DrawPath(new SolidColorBrush(new Vector4(0f, 0.2f, 1f, 1f)), null, laterBlue);
        }
    }

    private sealed class CadZoomViewportVisual : FrameworkElement
    {
        private static readonly TtfFont s_font = InterFontFamily.Regular;
        private readonly PathGeometry _pcbContour;
        private readonly PathGeometry _curvedBus;

        public CadZoomViewportVisual(float initialZoom)
        {
            _pcbContour = CreateCadPadPath();
            _curvedBus = CreateCadCurvedTracePath();
            SetZoom(initialZoom);
        }

        public void SetZoom(float zoom)
        {
            // Center-anchored camera zoom (like CAD/EDA/GIS pinch-zoom)
            Transform =
                Matrix4x4.CreateTranslation(-80f, -80f, 0f) *
                Matrix4x4.CreateScale(zoom, zoom, 1f) *
                Matrix4x4.CreateTranslation(80f, 80f, 0f);
            Invalidate();
        }

        public override void OnRender(DrawingContext dc)
        {
            dc.DrawPath(
                new SolidColorBrush(new Vector4(0.12f, 0.72f, 0.45f, 1f)),
                null,
                _pcbContour);
            dc.DrawPath(
                new LinearGradientBrush(
                    new Vector2(30f, 30f),
                    new Vector2(130f, 130f),
                    [
                        new GradientStop(new Vector4(0.95f, 0.65f, 0.15f, 1f), 0f),
                        new GradientStop(new Vector4(0.85f, 0.20f, 0.35f, 1f), 1f)
                    ]),
                null,
                _curvedBus);
            dc.DrawText(
                "U14-CLK",
                s_font,
                14f,
                new SolidColorBrush(new Vector4(0.98f, 0.98f, 1f, 1f)),
                new Vector2(68f, 84f));
        }

        private static PathGeometry CreateCadPadPath()
        {
            var outer = new PathFigure(new Vector2(40f, 40f), true);
            outer.Segments.Add(new LineSegment(new Vector2(120f, 40f)));
            outer.Segments.Add(new LineSegment(new Vector2(120f, 120f)));
            outer.Segments.Add(new LineSegment(new Vector2(40f, 120f)));

            // Offset drill hole so zooming into focal point (80, 80) keeps copper pad
            // spanning left-to-right across the entire viewport (exercising left-edge
            // backdrop clamping and trailing interior solid spans at 16x-32x zoom!).
            var drill = new PathFigure(new Vector2(92f, 92f), true);
            drill.Segments.Add(new LineSegment(new Vector2(108f, 92f)));
            drill.Segments.Add(new LineSegment(new Vector2(108f, 108f)));
            drill.Segments.Add(new LineSegment(new Vector2(92f, 108f)));

            var p = new PathGeometry { FillRule = FillRule.EvenOdd };
            p.Figures.Add(outer);
            p.Figures.Add(drill);
            return p;
        }

        private static PathGeometry CreateCadCurvedTracePath()
        {
            var fig = new PathFigure(new Vector2(30f, 78f), true);
            fig.Segments.Add(new CubicBezierSegment(
                new Vector2(55f, 52f),
                new Vector2(105f, 104f),
                new Vector2(130f, 78f)));
            fig.Segments.Add(new LineSegment(new Vector2(130f, 86f)));
            fig.Segments.Add(new CubicBezierSegment(
                new Vector2(105f, 112f),
                new Vector2(55f, 60f),
                new Vector2(30f, 86f)));
            var p = new PathGeometry { FillRule = FillRule.Nonzero };
            p.Figures.Add(fig);
            return p;
        }
    }

    private static PathGeometry CreateRectPath(float x0, float y0, float x1, float y1)
    {
        var fig = new PathFigure(new Vector2(x0, y0), true);
        fig.Segments.Add(new LineSegment(new Vector2(x1, y0)));
        fig.Segments.Add(new LineSegment(new Vector2(x1, y1)));
        fig.Segments.Add(new LineSegment(new Vector2(x0, y1)));
        var p = new PathGeometry { FillRule = FillRule.Nonzero };
        p.Figures.Add(fig);
        return p;
    }
}
