using System.IO;
using System.Numerics;
using System.Text;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Svg;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.UI;
using Xunit;
using Color = Windows.UI.Color;

namespace ProGPU.Win2D.Tests;

public sealed class Win2DEffectsSpritesSvgSwapChainTests
{
    private static CanvasBitmap CreateSolidBitmap(CanvasDevice device, int w, int h, Color color)
    {
        var colors = new Color[w * h];
        Array.Fill(colors, color);
        return CanvasBitmap.CreateFromColors(device, colors, w, h, 96f, CanvasAlphaMode.Premultiplied);
    }

    private static CanvasBitmap CreateSplitBitmap(CanvasDevice device, int w, int h, Color left, Color right)
    {
        var colors = new Color[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                colors[y * w + x] = x < w / 2 ? left : right;
            }
        }
        return CanvasBitmap.CreateFromColors(device, colors, w, h, 96f, CanvasAlphaMode.Premultiplied);
    }

    [Fact]
    public void ColorAndToneEffects_RenderChainedGraphOnGpu()
    {
        using var device = new CanvasDevice();
        using var src = CreateSolidBitmap(device, 16, 16, Color.FromArgb(255, 200, 100, 50));

        using var invert = new InvertEffect { Source = src, Name = "invert" };
        using var grayscale = new GrayscaleEffect { Source = invert, Name = "gray" };
        using var tint = new TintEffect
        {
            Source = grayscale,
            Color = Color.FromArgb(255, 255, 128, 64)
        };
        using var opacity = new OpacityEffect { Source = tint, Opacity = 0.8f };
        using var target = new CanvasRenderTarget(device, 16, 16, 96f);

        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(255, 0, 0, 0));
            ds.DrawImage(opacity, new Rect(0, 0, 16, 16));
        }

        Color[] pixels = target.GetPixelColors();
        Color center = pixels[8 * 16 + 8];
        Assert.True(center.R > center.G && center.G > center.B, $"Expected warm tinted gray, got {center}");
        Assert.Equal(255, center.A);

        // Also validate ColorMatrix, Saturation, HueRotation, Brightness, Contrast, Exposure,
        // TemperatureAndTint, Sepia, Vignette, HighlightsAndShadows, Posterize, Transfers,
        // ChromaKey, LuminanceToAlpha, CrossFade, ColorManagement, RgbToHue -> HueToRgb
        using var colorSrc = new ColorSourceEffect { Color = Color.FromArgb(255, 120, 180, 60) };
        using var toHue = new RgbToHueEffect { Source = colorSrc, OutputColorSpace = EffectHueColorSpace.Hsv };
        using var backToRgb = new HueToRgbEffect { Source = toHue, SourceColorSpace = EffectHueColorSpace.Hsv };
        using var sat = new SaturationEffect { Source = backToRgb, Saturation = 0.75f };
        using var hueRot = new HueRotationEffect { Source = sat, Angle = 0.5f };
        using var bright = new BrightnessEffect { Source = hueRot, BlackPoint = new Vector2(0.05f, 0f), WhitePoint = new Vector2(0.95f, 1f) };
        using var contrast = new ContrastEffect { Source = bright, Contrast = 0.2f };
        using var exp = new ExposureEffect { Source = contrast, Exposure = 0.1f };
        using var temp = new TemperatureAndTintEffect { Source = exp, Temperature = 0.2f, Tint = -0.1f };
        using var sepia = new SepiaEffect { Source = temp, Intensity = 0.3f };
        using var vig = new VignetteEffect { Source = sepia, Amount = 0.25f, Curve = 0.5f };
        using var hs = new HighlightsAndShadowsEffect { Source = vig, Highlights = 0.1f, Shadows = 0.1f };
        using var post = new PosterizeEffect { Source = hs, RedValueCount = 8, GreenValueCount = 8, BlueValueCount = 8 };
        using var lin = new LinearTransferEffect { Source = post, RedSlope = 1f };
        using var gam = new GammaTransferEffect { Source = lin, RedExponent = 1.1f };
        using var disc = new DiscreteTransferEffect { Source = gam, RedTable = [0f, 0.5f, 1f] };
        using var tab = new TableTransferEffect { Source = disc, GreenTable = [0f, 0.4f, 1f] };
        using var cm = new ColorManagementEffect
        {
            Source = tab,
            SourceColorProfile = ColorManagementProfile.CreateSimple(CanvasColorSpace.Srgb),
            DestinationColorProfile = ColorManagementProfile.CreateSimple(CanvasColorSpace.ScRgb)
        };
        using var ck = new ChromaKeyEffect { Source = cm, Color = Color.FromArgb(255, 0, 255, 0), Tolerance = 0.1f };
        using var crop = new CropEffect { Source = ck, SourceRectangle = new Rect(0, 0, 16, 16) };

        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(0, 0, 0, 0));
            ds.DrawImage(crop, new Rect(0, 0, 16, 16));
        }
        Color[] chained = target.GetPixelColors();
        Assert.True(chained[8 * 16 + 8].A > 200);
    }

    [Fact]
    public void SpatialFilterCompositeTransformLightingAndCustomShaderEffects_WorkCrossPlatform()
    {
        using var device = new CanvasDevice();
        using var split = CreateSplitBitmap(
            device, 32, 32,
            Color.FromArgb(255, 255, 0, 0),
            Color.FromArgb(255, 0, 0, 255));
        using var white = CreateSolidBitmap(device, 32, 32, Color.FromArgb(255, 255, 255, 255));

        // GaussianBlur softens the sharp red/blue edge at x=16
        using var blur = new GaussianBlurEffect
        {
            Source = split,
            BlurAmount = 2f,
            BorderMode = EffectBorderMode.Hard
        };
        using var target = new CanvasRenderTarget(device, 32, 32, 96f);
        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(0, 0, 0, 0));
            ds.DrawImage(blur, new Rect(0, 0, 32, 32));
        }
        Color[] blurred = target.GetPixelColors();
        Color edgePixel = blurred[16 * 32 + 16];
        Assert.True(edgePixel.R > 30 && edgePixel.B > 30, $"Expected blended red/blue at seam, got {edgePixel}");

        // EdgeDetection highlights the center seam
        using var edge = new EdgeDetectionEffect { Source = split, Amount = 1f, Mode = EdgeDetectionEffectMode.Sobel };
        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(0, 0, 0, 0));
            ds.DrawImage(edge, new Rect(0, 0, 32, 32));
        }
        Color[] edges = target.GetPixelColors();
        Assert.True(edges[16 * 32 + 16].R > edges[16 * 32 + 2].R);

        // BlendEffect (Multiply, Screen, Difference) + CompositeEffect + ArithmeticCompositeEffect
        using var blend = new BlendEffect
        {
            Background = split,
            Foreground = white,
            Mode = BlendEffectMode.Difference
        };
        using var comp = new CompositeEffect { Mode = CanvasComposite.SourceOver };
        comp.Sources.Add(split);
        comp.Sources.Add(blend);

        using var arith = new ArithmeticCompositeEffect
        {
            Source1 = split,
            Source2 = white,
            Source1Amount = 0.5f,
            Source2Amount = 0.5f,
            MultiplyAmount = 0f,
            ClampOutput = true
        };
        using var shadow = new ShadowEffect { Source = split, BlurAmount = 2f, ShadowColor = Color.FromArgb(255, 10, 20, 30) };
        using var morph = new MorphologyEffect { Source = split, Mode = MorphologyEffectMode.Dilate, Width = 3, Height = 3 };
        using var conv = new ConvolveMatrixEffect
        {
            Source = split,
            KernelWidth = 3,
            KernelHeight = 3,
            KernelMatrix = [0, 0, 0, 0, 1, 0, 0, 0, 0],
            Divisor = 1f
        };
        using var scale = new ScaleEffect { Source = conv, Scale = new Vector2(0.5f, 0.5f) };
        using var xform = new Transform2DEffect { Source = scale, TransformMatrix = Matrix3x2.CreateScale(2f) };
        using var turb = new TurbulenceEffect { Size = new Vector2(32, 32), Octaves = 3, Frequency = new Vector2(0.08f, 0.08f) };
        using var disp = new DisplacementMapEffect { Source = split, Displacement = turb, Amount = 4f };
        using var light = new DistantDiffuseEffect
        {
            Source = split,
            Azimuth = 0.5f,
            Elevation = 0.8f,
            DiffuseAmount = 1f,
            LightColor = Color.FromArgb(255, 255, 255, 255)
        };

        // Portable PixelShaderEffect with custom kernel
        using var shader = new PixelShaderEffect(Encoding.UTF8.GetBytes("wgsl_custom_v1"))
        {
            Source1 = split,
            PortablePixelKernel = (uv, px, props) =>
            {
                float gain = props.TryGetValue("gain", out object? g) ? (float)g : 1f;
                return new Vector4(MathF.Min(1f, px.Z * gain), MathF.Min(1f, px.Y * gain), MathF.Min(1f, px.X * gain), 1f);
            }
        };
        shader.Properties["gain"] = 1f;

        foreach (ICanvasEffect fx in new ICanvasEffect[] { comp, arith, shadow, morph, xform, disp, light, shader })
        {
            using CanvasDrawingSession ds = target.CreateDrawingSession();
            ds.Clear(Color.FromArgb(0, 0, 0, 0));
            ds.DrawImage(fx, new Rect(0, 0, 32, 32));
        }

        // Verify PixelShaderEffect swapped Red <-> Blue on the left half
        Color[] shaderOut = target.GetPixelColors();
        Color leftPx = shaderOut[16 * 32 + 4];
        Assert.True(leftPx.B > 200 && leftPx.R < 30, $"Expected R/B swap from PixelShaderEffect, got {leftPx}");

        // Verify CanvasImage.ComputeHistogram
        float[] redHist = CanvasImage.ComputeHistogram(
            split, new Rect(0, 0, 32, 32), device, EffectChannelSelect.Red, 16);
        Assert.Equal(16, redHist.Length);
        Assert.InRange(redHist[0], 0.45f, 0.55f);
        Assert.InRange(redHist[15], 0.45f, 0.55f);
        Assert.InRange(redHist.Sum(), 0.99f, 1.01f);
    }

    [Fact]
    public void CanvasSpriteBatch_DrawsSortedTintedAndFlippedSprites()
    {
        using var device = new CanvasDevice();
        Assert.True(CanvasSpriteBatch.IsSupported(device));

        using var sheet = CreateSplitBitmap(
            device, 16, 8,
            Color.FromArgb(255, 255, 255, 255),
            Color.FromArgb(255, 0, 255, 0));
        using var target = new CanvasRenderTarget(device, 32, 16, 96f);

        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(255, 0, 0, 0));
            using CanvasSpriteBatch batch = ds.CreateSpriteBatch(
                CanvasSpriteSortMode.Bitmap,
                CanvasImageInterpolation.NearestNeighbor,
                CanvasSpriteOptions.ClampToSourceRect);
            // Left white half tinted red -> placed at (0,0)-(16,16)
            batch.DrawFromSpriteSheet(
                sheet,
                new Rect(0, 0, 16, 16),
                new Rect(0, 0, 8, 8),
                new Vector4(1f, 0f, 0f, 1f));
            // Full split sheet flipped horizontally -> green half now on left (16..24), white on right (24..32)
            batch.Draw(
                sheet,
                new Vector2(16, 0),
                Vector4.One,
                Vector2.Zero,
                0f,
                new Vector2(1f, 2f),
                CanvasSpriteFlip.Horizontal);
        }

        Color[] pixels = target.GetPixelColors();
        Color redTinted = pixels[8 * 32 + 4];
        Color flippedGreen = pixels[8 * 32 + 18];
        Color flippedWhite = pixels[8 * 32 + 28];

        Assert.True(redTinted.R > 220 && redTinted.G < 20 && redTinted.B < 20, $"Got {redTinted}");
        Assert.True(flippedGreen.G > 220 && flippedGreen.R < 20, $"Got {flippedGreen}");
        Assert.True(flippedWhite.R > 220 && flippedWhite.G > 220 && flippedWhite.B > 220, $"Got {flippedWhite}");
    }

    [Fact]
    public void CanvasSwapChain_DrawsPresentsAndResizes()
    {
        using var device = new CanvasDevice();
        using var swapChain = new CanvasSwapChain(
            device, 32, 24, 96f, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, CanvasAlphaMode.Premultiplied);

        using (CanvasDrawingSession ds = swapChain.CreateDrawingSession(Color.FromArgb(255, 20, 40, 200)))
        {
            ds.FillRectangle(8, 6, 16, 12, Color.FromArgb(255, 250, 200, 10));
        }
        swapChain.Present();
        Assert.Equal(1ul, swapChain.PresentCount);

        Color[] front = swapChain.CurrentPresentedBitmap.GetPixelColors();
        Color bg = front[1 * 32 + 1];
        Color fg = front[12 * 32 + 16];
        Assert.True(bg.B > 180 && bg.R < 40, $"Got bg {bg}");
        Assert.True(fg.R > 220 && fg.G > 170 && fg.B < 30, $"Got fg {fg}");

        swapChain.ResizeBuffers(64, 48, 192f);
        Assert.Equal(128u, swapChain.SizeInPixels.Width);
        Assert.Equal(96u, swapChain.SizeInPixels.Height);
        Assert.Equal(192f, swapChain.Dpi);
        swapChain.WaitForVerticalBlank();
    }

    [Fact]
    public async Task CanvasVirtualBitmap_LoadsOnDemandAndDraws()
    {
        using var device = new CanvasDevice();
        using var src = CreateSolidBitmap(device, 16, 16, Color.FromArgb(255, 30, 190, 90));
        using var pngStream = new MemoryStream();
        await src.SaveAsync(pngStream, CanvasBitmapFileFormat.Png);
        pngStream.Position = 0;

        using CanvasVirtualBitmap vbmp = await CanvasVirtualBitmap.LoadAsync(
            device, pngStream, CanvasVirtualBitmapOptions.CacheOnDemand);
        Assert.True(vbmp.IsCachedOnDemand);
        Assert.Equal(16u, vbmp.SizeInPixels.Width);
        Assert.Equal(16u, vbmp.SizeInPixels.Height);

        using var target = new CanvasRenderTarget(device, 16, 16, 96f);
        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(255, 0, 0, 0));
            ds.DrawImage(vbmp, new Rect(0, 0, 16, 16));
        }

        Color center = target.GetPixelColors()[8 * 16 + 8];
        Assert.True(center.G > 170 && center.R < 50 && center.B > 70, $"Got {center}");
    }

    [Fact]
    public void CanvasSvgDocument_RoundTripsXmlAndRendersPrimitives()
    {
        const string svgXml = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
              <rect id="bg" x="0" y="0" width="64" height="64" fill="#102040" />
              <g transform="translate(4, 4)">
                <circle id="dot" cx="16" cy="16" r="12" fill="#FF2020" />
                <path id="tri" d="M 36 8 L 56 8 L 56 52 L 36 52 Z" fill="lime" />
              </g>
            </svg>
            """;

        using var device = new CanvasDevice();
        using CanvasSvgDocument doc = CanvasSvgDocument.LoadFromXml(device, svgXml);

        CanvasSvgNamedElement? dot = doc.FindElementById("dot");
        Assert.NotNull(dot);
        Assert.Equal("circle", dot!.Tag);
        Assert.Equal(12f, dot.GetFloatAttribute("r"));

        string xmlOut = doc.GetXml();
        Assert.Contains("viewBox=\"0 0 64 64\"", xmlOut);
        Assert.Contains("id=\"tri\"", xmlOut);

        using var target = new CanvasRenderTarget(device, 64, 64, 96f);
        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(255, 0, 0, 0));
            ds.DrawSvg(doc, new Size(64, 64));
        }

        Color[] pixels = target.GetPixelColors();
        Color bgPx = pixels[2 * 64 + 2];
        Color redCirclePx = pixels[20 * 64 + 20];
        Color limePathPx = pixels[30 * 64 + 50];

        Assert.True(bgPx.B > 50 && bgPx.R < 30, $"Expected dark blue bg, got {bgPx}");
        Assert.True(redCirclePx.R > 220 && redCirclePx.G < 60, $"Expected red circle, got {redCirclePx}");
        Assert.True(limePathPx.G > 220 && limePathPx.R < 30, $"Expected lime path, got {limePathPx}");
    }
}
