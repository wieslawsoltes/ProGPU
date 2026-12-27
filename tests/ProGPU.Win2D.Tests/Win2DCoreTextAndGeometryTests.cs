using System.IO;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.DirectX;
using Windows.Graphics.Effects;
using Windows.Graphics.Imaging;
using Windows.UI;
using Windows.UI.Text;
using Xunit;
using Colors = Microsoft.UI.Colors;

namespace ProGPU.Win2D.Tests;

public sealed class Win2DCoreTextAndGeometryTests
{
    [Fact]
    public void WinRtRectEffectsAndFontTypesMatchCrossPlatformContracts()
    {
        Rect empty = Rect.Empty;
        Assert.True(empty.IsEmpty);
        Assert.Equal(double.NegativeInfinity, empty.Right);
        Assert.Equal(double.NegativeInfinity, empty.Bottom);

        var a = new Rect(10, 20, 30, 40);
        var b = new Rect(25, 30, 30, 50);
        Assert.False(a.IsEmpty);
        Assert.Equal(10, a.Left);
        Assert.Equal(20, a.Top);
        Assert.Equal(40, a.Right);
        Assert.Equal(60, a.Bottom);
        Assert.True(a.Contains(new Point(20, 30)));
        Assert.False(a.Contains(new Point(50, 30)));

        Rect inter = a.Intersect(b);
        Assert.Equal(new Rect(25, 30, 15, 30), inter);
        Rect union = a.Union(b);
        Assert.Equal(new Rect(10, 20, 45, 60), union);

        // Win2D interface hierarchy contracts
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(ICanvasImage)));
        Assert.True(typeof(IGraphicsEffectSource).IsAssignableFrom(typeof(ICanvasImage)));
        Assert.True(typeof(IGeometrySource2D).IsAssignableFrom(typeof(CanvasGeometry)));
        Assert.False(typeof(ICanvasResourceCreatorWithDpi).IsAssignableFrom(typeof(CanvasCommandList)));

        // Shared Windows.UI.Text value types work seamlessly across ProGPU.WinRT, ProGPU.WinUI, and ProGPU.Win2D
        var weight = new FontWeight { Weight = 700 };
        Assert.Equal((ushort)700, weight.Weight);
        Assert.Equal(FontStyle.Italic, (FontStyle)2);
        Assert.Equal(FontStretch.Normal, (FontStretch)5);
    }

    [Fact]
    public void CanvasDeviceSupportsSoftwareModeDeviceLostAndFormatQueries()
    {
        using var device = new CanvasDevice(forceSoftwareRenderer: true);
        Assert.True(device.ForceSoftwareRenderer);
        Assert.True(device.LowPower);
        Assert.True(device.IsPixelFormatSupported(DirectXPixelFormat.B8G8R8A8UIntNormalized));
        Assert.True(device.IsPixelFormatSupported(DirectXPixelFormat.R8G8B8A8UIntNormalized));
        Assert.True(device.IsPixelFormatSupported(DirectXPixelFormat.R16G16B16A16Float));
        Assert.False(device.IsPixelFormatSupported(DirectXPixelFormat.Unknown));
        Assert.True(device.IsBufferPrecisionSupported(CanvasBufferPrecision.Precision16Float));

        device.MaximumCacheSize = 64UL * 1024UL * 1024UL;
        Assert.Equal(64UL * 1024UL * 1024UL, device.MaximumCacheSize);
        device.Trim();

        Assert.True(device.IsDeviceLost(unchecked((int)0x887A0005))); // DXGI_ERROR_DEVICE_REMOVED
        Assert.False(device.IsDeviceLost(0));

        bool lostRaised = false;
        device.DeviceLost += (sender, _) =>
        {
            Assert.Same(device, sender);
            lostRaised = true;
        };
        device.RaiseDeviceLost();
        Assert.True(lostRaised);
        Assert.True(device.IsDeviceLost(0));
    }

    [Fact]
    public async Task CanvasBitmapSupportsMultiFormatSubRectSoftwareBitmapAndPngBmpRoundTrip()
    {
        using var device = new CanvasDevice();
        Color[] colors =
        [
            Color.FromArgb(255, 255, 0, 0),
            Color.FromArgb(255, 0, 255, 0),
            Color.FromArgb(255, 0, 0, 255),
            Color.FromArgb(255, 255, 255, 0)
        ];

        using CanvasBitmap bgra = CanvasBitmap.CreateFromColors(device, colors, 2, 2);
        Color[] readBack = bgra.GetPixelColors();
        Assert.Equal(colors, readBack);

        Color[] subColors = bgra.GetPixelColors(1, 0, 1, 2);
        Assert.Equal([colors[1], colors[3]], subColors);

        // Multi-format RGBA8 bitmap
        byte[] rgbaBytes = [255, 10, 20, 255, 30, 40, 50, 255];
        using CanvasBitmap rgba = CanvasBitmap.CreateFromBytes(
            device,
            rgbaBytes,
            2,
            1,
            DirectXPixelFormat.R8G8B8A8UIntNormalized,
            96f,
            CanvasAlphaMode.Straight);
        Color[] rgbaColors = rgba.GetPixelColors();
        Assert.Equal(Color.FromArgb(255, 255, 10, 20), rgbaColors[0]);
        Assert.Equal(Color.FromArgb(255, 30, 40, 50), rgbaColors[1]);

        // SoftwareBitmap creation
        using var sw = new SoftwareBitmap(BitmapPixelFormat.Bgra8, 2, 1, BitmapAlphaMode.Premultiplied);
        sw.CopyFromBuffer([0, 0, 255, 255, 0, 255, 0, 255]);
        using CanvasBitmap fromSw = CanvasBitmap.CreateFromSoftwareBitmap(device, sw);
        Color[] fromSwColors = fromSw.GetPixelColors();
        Assert.Equal(Color.FromArgb(255, 255, 0, 0), fromSwColors[0]);
        Assert.Equal(Color.FromArgb(255, 0, 255, 0), fromSwColors[1]);

        // PNG round-trip via SaveAsync + LoadAsync
        using (var pngStream = new MemoryStream())
        {
            await bgra.SaveAsync(pngStream, CanvasBitmapFileFormat.Png);
            pngStream.Position = 0;
            using CanvasBitmap loadedPng = await CanvasBitmap.LoadAsync(device, pngStream);
            Assert.Equal(2U, loadedPng.SizeInPixels.Width);
            Assert.Equal(2U, loadedPng.SizeInPixels.Height);
            Assert.Equal(colors, loadedPng.GetPixelColors());
        }

        // BMP round-trip via SaveAsync + LoadAsync
        using (var bmpStream = new MemoryStream())
        {
            await bgra.SaveAsync(bmpStream, CanvasBitmapFileFormat.Bmp);
            bmpStream.Position = 0;
            using CanvasBitmap loadedBmp = await CanvasBitmap.LoadAsync(device, bmpStream);
            Assert.Equal(colors, loadedBmp.GetPixelColors());
        }
    }

    [Fact]
    public void RenderTargetReadGuardCommandListClearAndZeroStrokeWidthWork()
    {
        using var device = new CanvasDevice();
        using var target = new CanvasRenderTarget(device, 32, 32, 96);

        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            // Active-session read guard must throw while session is open
            Assert.Throws<InvalidOperationException>(() => target.GetPixelBytes());
            Assert.Throws<InvalidOperationException>(() => target.GetPixelColors());

            ds.Clear(new Vector4(0f, 0f, 0f, 1f));
            ds.Antialiasing = CanvasAntialiasing.Antialiased;
            ds.TextAntialiasing = CanvasTextAntialiasing.Grayscale;
            ds.Blend = CanvasBlend.SourceOver;
            ds.Units = CanvasUnits.Dips;
            ds.EffectBufferPrecision = CanvasBufferPrecision.Precision16Float;
            ds.EffectTileSize = new SizeInt32(512, 512);

            // Zero stroke width is a valid no-op in Win2D
            ds.DrawLine(0, 0, 10, 10, Colors.Red, 0f);
            ds.DrawRectangle(2, 2, 10, 10, Colors.Green, 0f);
            ds.DrawRoundedRectangle(2, 2, 10, 10, 2, 2, Colors.Blue, 0f);
            ds.DrawEllipse(16, 16, 8, 8, Colors.White, 0f);
            using var rectGeom = CanvasGeometry.CreateRectangle(device, 0, 0, 10, 10);
            ds.DrawGeometry(rectGeom, Colors.Yellow, 0f);

            using var strokeStyle = new CanvasStrokeStyle { DashStyle = CanvasDashStyle.Dash };
            ds.DrawLine(2, 2, 28, 2, Colors.Red, 2f, strokeStyle);
            ds.DrawRectangle(4, 4, 24, 24, Colors.Green, 1f, strokeStyle);
            ds.DrawRoundedRectangle(6, 6, 20, 20, 3, 3, Colors.Blue, 1f, strokeStyle);
            ds.DrawEllipse(16, 16, 10, 6, Colors.Yellow, 1f, strokeStyle);
            ds.DrawCircle(16, 16, 8, Colors.White, 1f, strokeStyle);
        }

        // After session closes, GetPixelBytes succeeds
        byte[] pixels = target.GetPixelBytes();
        Assert.Equal(32 * 32 * 4, pixels.Length);

        // CommandList supports Clear and works inside CanvasImageBrush
        using var cl = new CanvasCommandList(device);
        using (CanvasDrawingSession clSession = cl.CreateDrawingSession())
        {
            clSession.Clear(Colors.Navy);
            clSession.FillRectangle(0, 0, 16, 16, Colors.Orange);
        }
        using var clBrush = new CanvasImageBrush(device, cl)
        {
            Interpolation = CanvasImageInterpolation.HighQualityCubic
        };
        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.FillRectangle(0, 0, 32, 32, clBrush);
            ds.DrawImage(cl, new Rect(0, 0, 16, 16), new Rect(0, 0, 16, 16), 0.75f, CanvasImageInterpolation.Anisotropic);
        }
        Assert.Equal(32 * 32 * 4, target.GetPixelBytes().Length);
    }

    [Fact]
    public void CanvasGeometryAnalyticOperationsCachedGeometryAndGradientMeshWork()
    {
        using var device = new CanvasDevice();
        using CanvasGeometry outer = CanvasGeometry.CreateRectangle(device, 0, 0, 100, 50);
        using CanvasGeometry inner = CanvasGeometry.CreateRectangle(device, 20, 10, 30, 20);
        using CanvasGeometry disjoint = CanvasGeometry.CreateRectangle(device, 200, 200, 10, 10);
        using CanvasGeometry overlapping = CanvasGeometry.CreateRectangle(device, 80, 10, 40, 30);

        Assert.Equal(new Rect(0, 0, 100, 50), outer.ComputeBounds());
        Assert.InRange(outer.ComputeArea(), 4999f, 5001f);
        Assert.InRange(outer.ComputePathLength(), 299.5f, 300.5f);

        Vector2 pt = outer.ComputePointOnPath(50f, out Vector2 tangent);
        Assert.InRange(pt.X, 49.5f, 50.5f);
        Assert.InRange(pt.Y, -0.5f, 0.5f);
        Assert.InRange(tangent.Length(), 0.99f, 1.01f);

        Assert.True(outer.FillContainsPoint(new Vector2(50, 25)));
        Assert.False(outer.FillContainsPoint(new Vector2(150, 25)));
        Assert.True(outer.StrokeContainsPoint(new Vector2(0, 25), 4f));
        Assert.False(outer.StrokeContainsPoint(new Vector2(50, 25), 4f));

        Assert.Equal(CanvasGeometryRelation.Contains, outer.CompareWith(inner));
        Assert.Equal(CanvasGeometryRelation.Contained, inner.CompareWith(outer));
        Assert.Equal(CanvasGeometryRelation.Disjoint, outer.CompareWith(disjoint));
        Assert.Equal(CanvasGeometryRelation.Overlap, outer.CompareWith(overlapping));

        // Tessellate, Simplify, Outline, Stroke, SendPathTo
        CanvasTriangleVertices[] tris = outer.Tessellate();
        Assert.Equal(2, tris.Length);

        using CanvasGeometry simplified = outer.Simplify(CanvasGeometrySimplification.Lines);
        Assert.InRange(simplified.ComputeArea(), 4999f, 5001f);

        using CanvasGeometry outlined = outer.Outline();
        Assert.InRange(outlined.ComputeArea(), 4999f, 5001f);

        using CanvasGeometry stroked = outer.Stroke(4f);
        Rect strokeBounds = outer.ComputeStrokeBounds(4f);
        Assert.True(strokeBounds.Width >= 103.5);
        Assert.True(stroked.ComputeBounds().Width >= 103.5);

        using var receiver = new CanvasPathBuilder(device);
        outer.SendPathTo(receiver);
        using CanvasGeometry roundTripped = CanvasGeometry.CreatePath(receiver);
        Assert.InRange(roundTripped.ComputeArea(), 4999f, 5001f);

        // Full-circle AddArc precision check (no precision trap at MathF.Tau - 1e-6f)
        using var arcBuilder = new CanvasPathBuilder(device);
        arcBuilder.BeginFigure(new Vector2(30, 10));
        arcBuilder.AddArc(new Vector2(10, 10), 20, 20, 0f, MathF.Tau - 1e-6f);
        arcBuilder.EndFigure(CanvasFigureLoop.Closed);
        using CanvasGeometry circleGeom = CanvasGeometry.CreatePath(arcBuilder);
        Assert.InRange(circleGeom.ComputeArea(), MathF.PI * 400f * 0.95f, MathF.PI * 400f * 1.05f);

        // Combined geometry can be grouped without throwing
        using CanvasGeometry union = outer.CombineWith(overlapping, Matrix3x2.Identity, CanvasGeometryCombine.Union);
        using CanvasGeometry group = CanvasGeometry.CreateGroup(device, [union, disjoint]);
        Assert.False(group.ComputeBounds().IsEmpty);

        // CachedGeometry & GradientMesh rendering on real GPU target
        using CanvasCachedGeometry cachedFill = CanvasCachedGeometry.CreateFill(outer);
        using CanvasCachedGeometry cachedStroke = CanvasCachedGeometry.CreateStroke(inner, 2f);
        CanvasGradientMeshPatch patch = CanvasGradientMesh.CreateCoonsPatch(
            [
                new(0, 0), new(10, 0), new(20, 0), new(30, 0),
                new(30, 10), new(30, 20), new(30, 30),
                new(20, 30), new(10, 30), new(0, 30),
                new(0, 20), new(0, 10)
            ],
            [Colors.Red, Colors.Green, Colors.Blue, Colors.Yellow],
            [
                CanvasGradientMeshPatchEdge.Antialiased,
                CanvasGradientMeshPatchEdge.Antialiased,
                CanvasGradientMeshPatchEdge.Antialiased,
                CanvasGradientMeshPatchEdge.Antialiased
            ]);
        using var mesh = new CanvasGradientMesh(device, [patch]);
        Assert.Equal(new Rect(0, 0, 30, 30), mesh.GetBounds(device));

        using var target = new CanvasRenderTarget(device, 64, 64, 96);
        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.Clear(Colors.Black);
            ds.DrawCachedGeometry(cachedFill, Colors.Cyan);
            ds.DrawCachedGeometry(cachedStroke, Colors.Magenta);
            ds.DrawGradientMesh(mesh, 4, 4);
        }
        Assert.Equal(64 * 64 * 4, target.GetPixelBytes().Length);
    }

    [Fact]
    public void CanvasTextStackLayoutHitTestingFontSetAnalyzerAndOutlineGeometryWork()
    {
        using var device = new CanvasDevice();
        using CanvasFontSet fontSet = CanvasFontSet.GetSystemFontSet();
        Assert.True(fontSet.Fonts.Count >= 4);
        CanvasFontFace regular = fontSet.Fonts[0];
        Assert.True(regular.Ascent > 0f);
        Assert.True(regular.HasCharacter('A'));
        int[] glyphIds = regular.GetGlyphIndices(['A', 'B']);
        Assert.True(glyphIds[0] > 0 && glyphIds[1] > 0);
        CanvasGlyphMetrics[] glyphMetrics = regular.GetGlyphMetrics(glyphIds, isSideways: false);
        Assert.Equal(2, glyphMetrics.Length);
        Assert.True(glyphMetrics[0].AdvanceWidth > 0f);

        using var format = new CanvasTextFormat
        {
            FontFamily = "Inter",
            FontSize = 18f,
            FontWeight = new FontWeight { Weight = 600 },
            FontStyle = FontStyle.Normal,
            HorizontalAlignment = CanvasHorizontalAlignment.Left,
            VerticalAlignment = CanvasVerticalAlignment.Top,
            WordWrapping = CanvasWordWrapping.Wrap
        };
        using var layout = new CanvasTextLayout(device, "Hello cross-platform Win2D text layout!", format, 120f, 200f);
        layout.SetUnderline(0, 5, true);
        layout.SetStrikethrough(6, 5, true);
        layout.SetColor(0, 5, Colors.Red);

        Assert.True(layout.LineCount >= 2);
        Assert.True(layout.LayoutBounds.Width > 0d);
        Assert.True(layout.LayoutBounds.Height > 0d);
        Assert.Equal(layout.LineCount, layout.LineMetrics.Length);
        Assert.Equal(layout.Text.Length, layout.ClusterMetrics.Length);

        Vector2 caret0 = layout.GetCaretPosition(0, trailingSideOfCharacter: false);
        Vector2 caret1 = layout.GetCaretPosition(1, trailingSideOfCharacter: false);
        Assert.True(caret1.X > caret0.X);

        bool hit = layout.HitTest(caret0.X + 2f, caret0.Y + 4f, out CanvasTextLayoutRegion region);
        Assert.True(hit);
        Assert.Equal(0, region.CharacterIndex);

        CanvasTextLayoutRegion[] regions = layout.GetCharacterRegions(0, 5);
        Assert.NotEmpty(regions);

        var recorder = new RecordingTextRenderer();
        layout.DrawToTextRenderer(recorder, 4f, 6f);
        Assert.True(recorder.GlyphRunCount > 0);
        Assert.True(recorder.UnderlineCount > 0);
        Assert.True(recorder.StrikethroughCount > 0);

        // Text-to-Geometry glyph outlines
        using CanvasGeometry textGeometry = CanvasGeometry.CreateText(layout);
        Assert.False(textGeometry.ComputeBounds().IsEmpty);

        // TextAnalyzer
        using var analyzer = new CanvasTextAnalyzer("Hello world", CanvasTextDirection.LeftToRightThenTopToBottom);
        var scripts = analyzer.GetScript();
        Assert.Single(scripts);
        Assert.Single(analyzer.GetBidi());
        Assert.Equal(11, analyzer.GetBreakpoints().Length);
        CanvasGlyph[] shaped = analyzer.GetGlyphs(
            new CanvasCharacterRange { CharacterIndex = 0, CharacterCount = 5 },
            regular,
            16f,
            false,
            false,
            scripts[0].Value);
        Assert.Equal(5, shaped.Length);

        // Render text layout & glyph run to GPU render target
        using var target = new CanvasRenderTarget(device, 160, 120, 96);
        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.Clear(Colors.White);
            ds.DrawTextLayout(layout, 4, 4, Colors.Black);
            ds.DrawText("Quick label", new Rect(4, 90, 150, 24), Colors.Blue, format);
            ds.DrawGlyphRun(new Vector2(4, 85), regular, 16f, shaped, false, 0, Colors.Green);
        }
        Assert.Equal(160 * 120 * 4, target.GetPixelBytes().Length);
    }

    private sealed class RecordingTextRenderer : ICanvasTextRenderer
    {
        public int GlyphRunCount { get; private set; }
        public int UnderlineCount { get; private set; }
        public int StrikethroughCount { get; private set; }
        public float Dpi => 96f;
        public bool PixelSnappingDisabled => false;
        public Matrix3x2 Transform => Matrix3x2.Identity;

        public void DrawGlyphRun(
            Vector2 point, CanvasFontFace fontFace, float fontSize, CanvasGlyph[] glyphs,
            bool isSideways, uint bidiLevel, object? brush, CanvasTextMeasuringMode measuringMode,
            string localeName, string textString, int[] clusterMapIndices, uint characterIndex,
            CanvasGlyphOrientation glyphOrientation) => GlyphRunCount++;

        public void DrawStrikethrough(
            Vector2 point, float strikethroughWidth, float strikethroughThickness, float strikethroughOffset,
            CanvasTextDirection textDirection, object? brush, CanvasTextMeasuringMode textMeasuringMode,
            string localeName, CanvasGlyphOrientation glyphOrientation) => StrikethroughCount++;

        public void DrawUnderline(
            Vector2 point, float underlineWidth, float underlineThickness, float underlineOffset,
            float runHeight, CanvasTextDirection textDirection, object? brush,
            CanvasTextMeasuringMode textMeasuringMode, string localeName,
            CanvasGlyphOrientation glyphOrientation) => UnderlineCount++;

        public void DrawInlineObject(
            Vector2 point, ICanvasTextInlineObject inlineObject, bool isSideways,
            bool isRightToLeft, object? brush, CanvasGlyphOrientation glyphOrientation)
        {
        }
    }
}
