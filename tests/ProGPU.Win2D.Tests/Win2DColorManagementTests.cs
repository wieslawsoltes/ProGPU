using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using ProGPU.Backend;
using Windows.Foundation;
using Windows.UI;
using Xunit;
using Color = Windows.UI.Color;

namespace ProGPU.Win2D.Tests;

public sealed class Win2DColorManagementTests
{
    [Fact]
    public void ColorManagementEffect_ExecutesCustomDisplayP3IccProfileTransform()
    {
        using var device = new CanvasDevice();
        // Pure green in Display-P3 (0, 200, 0) mapped to sRGB via ICC profile
        var colors = new Color[16 * 16];
        Array.Fill(colors, Color.FromArgb(255, 40, 200, 40));
        using var src = CanvasBitmap.CreateFromColors(device, colors, 16, 16, 96f, CanvasAlphaMode.Premultiplied);

        var p3Profile = ColorManagementProfile.CreateCustom(IccColorProfile.DisplayP3.ToBytes());
        var srgbProfile = ColorManagementProfile.CreateSimple(CanvasColorSpace.Srgb);

        using var cm = new ColorManagementEffect
        {
            Source = src,
            SourceColorProfile = p3Profile,
            DestinationColorProfile = srgbProfile,
            SourceAlphaMode = ColorManagementAlphaMode.Premultiplied,
            Quality = ColorManagementEffectQuality.Best
        };

        using var target = new CanvasRenderTarget(device, 16, 16, 96f);
        using (var ds = target.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(255, 0, 0, 0));
            ds.DrawImage(cm, new Rect(0, 0, 16, 16));
        }

        Color center = target.GetPixelColors()[8 * 16 + 8];
        // Display-P3 (40,200,40) converted to sRGB shifts green higher & reduces red due to wider P3 green primary
        Assert.Equal(255, center.A);
        Assert.True(center.G > 200, $"Expected P3->sRGB green expansion (>200), got {center}");
        Assert.True(center.R < 40, $"Expected P3->sRGB red reduction (<40), got {center}");
    }

    [Fact]
    public void ColorManagementEffect_RoundTripsSrgbToScRgbToSrgbAccurately()
    {
        using var device = new CanvasDevice();
        var original = Color.FromArgb(255, 180, 110, 65);
        var colors = new Color[8 * 8];
        Array.Fill(colors, original);
        using var src = CanvasBitmap.CreateFromColors(device, colors, 8, 8, 96f, CanvasAlphaMode.Premultiplied);

        using var toScRgb = new ColorManagementEffect
        {
            Source = src,
            SourceColorProfile = ColorManagementProfile.CreateSimple(CanvasColorSpace.Srgb),
            DestinationColorProfile = ColorManagementProfile.CreateSimple(CanvasColorSpace.ScRgb)
        };
        using var backToSrgb = new ColorManagementEffect
        {
            Source = toScRgb,
            SourceColorProfile = ColorManagementProfile.CreateSimple(CanvasColorSpace.ScRgb),
            DestinationColorProfile = ColorManagementProfile.CreateSimple(CanvasColorSpace.Srgb)
        };

        using var target = new CanvasRenderTarget(device, 8, 8, 96f);
        using (var ds = target.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(255, 0, 0, 0));
            ds.DrawImage(backToSrgb, new Rect(0, 0, 8, 8));
        }

        Color result = target.GetPixelColors()[4 * 8 + 4];
        Assert.InRange(Math.Abs(result.R - original.R), 0, 2);
        Assert.InRange(Math.Abs(result.G - original.G), 0, 2);
        Assert.InRange(Math.Abs(result.B - original.B), 0, 2);
        Assert.Equal(255, result.A);
    }

    [Fact]
    public void HighlightsAndShadowsEffect_RespectsSourceIsLinearGamma()
    {
        using var device = new CanvasDevice();
        var midGray = Color.FromArgb(255, 128, 128, 128);
        var colors = new Color[8 * 8];
        Array.Fill(colors, midGray);
        using var src = CanvasBitmap.CreateFromColors(device, colors, 8, 8, 96f, CanvasAlphaMode.Premultiplied);

        using var srgbMode = new HighlightsAndShadowsEffect
        {
            Source = src,
            Shadows = 0.6f,
            Highlights = 0f,
            SourceIsLinearGamma = false
        };
        using var linearMode = new HighlightsAndShadowsEffect
        {
            Source = src,
            Shadows = 0.6f,
            Highlights = 0f,
            SourceIsLinearGamma = true
        };

        using var targetSrgb = new CanvasRenderTarget(device, 8, 8, 96f);
        using (var ds = targetSrgb.CreateDrawingSession())
        {
            ds.DrawImage(srgbMode, new Rect(0, 0, 8, 8));
        }

        using var targetLinear = new CanvasRenderTarget(device, 8, 8, 96f);
        using (var ds = targetLinear.CreateDrawingSession())
        {
            ds.DrawImage(linearMode, new Rect(0, 0, 8, 8));
        }

        Color srgbOut = targetSrgb.GetPixelColors()[4 * 8 + 4];
        Color linearOut = targetLinear.GetPixelColors()[4 * 8 + 4];

        // sRGB 128 corresponds to ~0.216 linear (deeper shadow -> larger lift after re-encoding),
        // whereas linear 0.502 has smaller shadowWeight -> distinct physical lift!
        Assert.True(srgbOut.R > midGray.R, $"Expected shadow lift in sRGB mode, got {srgbOut}");
        Assert.True(linearOut.R > midGray.R, $"Expected shadow lift in linear mode, got {linearOut}");
        Assert.NotEqual(srgbOut.R, linearOut.R);
    }
}
