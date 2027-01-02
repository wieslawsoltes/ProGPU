using System;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class CompositorLinearBlendingTests
{
    [Fact]
    public void AlphaBlendingInLinearLightProducesPhysicallyCorrectMidpoint()
    {
        // Pure sRGB green (0,1,0) background with 50% sRGB red (1,0,0,0.5) drawn on top:
        // - LegacySrgb blends in gamma space: (0.5, 0.5, 0) -> byte ~128, 128, 0
        // - LinearSrgb blends in linear light: (0.5, 0.5, 0) linear -> sRGB encode -> (~0.735, ~0.735, 0) -> byte ~188, 188, 0!
        var visual = new DelegateVisual(64, 64, ctx =>
        {
            ctx.DrawRectangle(new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)), null, new Rect(0, 0, 64, 64));
            ctx.DrawRectangle(new SolidColorBrush(new Vector4(1f, 0f, 0f, 0.5f)), null, new Rect(0, 0, 64, 64));
        });

        byte[] legacy = RenderToRgba8(visual, CompositorColorManagementOptions.LegacySrgb);
        byte[] linear = RenderToRgba8(visual, CompositorColorManagementOptions.LinearSrgb with
        {
            ToneMapping = ToneMappingOptions.None with { EnableDithering = false }
        });

        var legacyPx = ReadRgba8(legacy, 64, 32, 32);
        var linearPx = ReadRgba8(linear, 64, 32, 32);

        // Legacy sRGB: ~128
        Assert.InRange(legacyPx.R, 124, 132);
        Assert.InRange(legacyPx.G, 124, 132);
        Assert.InRange(legacyPx.B, 0, 4);

        // Physically linear light: sRGB(0.5^(1/2.2)) ≈ 0.7353 * 255 ≈ 187.5
        Assert.InRange(linearPx.R, 182, 193);
        Assert.InRange(linearPx.G, 182, 193);
        Assert.InRange(linearPx.B, 0, 4);
    }

    [Fact]
    public void LinearGradientInterpolatesInLinearLightWithoutDarkSrgbDip()
    {
        var visual = new DelegateVisual(64, 32, ctx =>
        {
            var brush = new LinearGradientBrush(
                new Vector2(0f, 0f),
                new Vector2(64f, 0f),
                [
                    new GradientStop(new Vector4(1f, 0f, 0f, 1f), 0f),
                    new GradientStop(new Vector4(0f, 1f, 0f, 1f), 1f)
                ]);
            ctx.DrawRectangle(brush, null, new Rect(0, 0, 64, 32));
        });

        byte[] legacy = RenderToRgba8(visual, CompositorColorManagementOptions.LegacySrgb);
        byte[] linear = RenderToRgba8(visual, CompositorColorManagementOptions.LinearSrgb with
        {
            ToneMapping = ToneMappingOptions.None with { EnableDithering = false }
        });

        var legacyMid = ReadRgba8(legacy, 64, 32, 16);
        var linearMid = ReadRgba8(linear, 64, 32, 16);

        // Legacy sRGB midpoint has dark muddy dip (~128, ~128); LinearSrgb stays luminous (~187, ~187)
        Assert.InRange(legacyMid.R, 120, 136);
        Assert.InRange(legacyMid.G, 120, 136);
        Assert.InRange(linearMid.R, 178, 196);
        Assert.InRange(linearMid.G, 178, 196);
    }

    [Fact]
    public void HdrFp16OutputPreservesSpecularHighlightsAndSdrToneMappingCompressesSmoothly()
    {
        var hdrBrush = new SolidColorBrush(new Vector4(3.0f, 1.5f, 0.5f, 1.0f))
        {
            ColorSpace = ProGpuColorSpace.LinearDisplayP3
        };
        var visual = new DelegateVisual(32, 32, ctx =>
        {
            ctx.DrawRectangle(hdrBrush, null, new Rect(0, 0, 32, 32));
        });

        // 1. Apple XDR FP16 linear Display-P3 output preserves HDR values > 1.0
        Vector4[] hdrPixels = RenderToFp16(visual, CompositorColorManagementOptions.HdrAppleXdr);
        Vector4 centerHdr = hdrPixels[16 * 32 + 16];
        Assert.InRange(centerHdr.X, 2.85f, 3.15f);
        Assert.InRange(centerHdr.Y, 1.40f, 1.60f);
        Assert.InRange(centerHdr.Z, 0.45f, 0.55f);

        // 2. Tone-mapped SDR sRGB output maps (3.0, 1.5, 0.5) smoothly into [0, 1] without hue collapse to pure white
        var sdrToneMapped = CompositorColorManagementOptions.LinearDisplayP3 with
        {
            OutputColorSpace = ProGpuColorSpace.Srgb,
            ToneMapping = ToneMappingOptions.SdrAgX with { EnableDithering = false }
        };
        byte[] sdrBytes = RenderToRgba8(visual, sdrToneMapped);
        var sdrPx = ReadRgba8(sdrBytes, 32, 16, 16);
        Assert.True(sdrPx.R > sdrPx.G && sdrPx.G > sdrPx.B,
            $"Expected warm highlight ordering R>G>B, got ({sdrPx.R},{sdrPx.G},{sdrPx.B})");
        Assert.InRange(sdrPx.R, 210, 255);
        Assert.True(sdrPx.B < 230, $"Expected non-clipped blue channel, got {sdrPx.B}");
    }

    [Fact]
    public void LinearGaussianBlurPreservesHdrEnergyAndAvoidsDarkSeam()
    {
        // Half-red HDR (2.5, 0, 0) next to half-green HDR (0, 2.5, 0) blurred in FP16 linear light
        var visual = new DelegateVisual(64, 32, ctx =>
        {
            var red = new SolidColorBrush(new Vector4(2.5f, 0f, 0f, 1f)) { ColorSpace = ProGpuColorSpace.LinearSrgb };
            var green = new SolidColorBrush(new Vector4(0f, 2.5f, 0f, 1f)) { ColorSpace = ProGpuColorSpace.LinearSrgb };
            ctx.DrawRectangle(red, null, new Rect(0, 0, 32, 32));
            ctx.DrawRectangle(green, null, new Rect(32, 0, 32, 32));
        })
        {
            Effect = new BlurEffect(6f)
        };

        var linearHdrOptions = CompositorColorManagementOptions.LinearSrgb with
        {
            OutputColorSpace = ProGpuColorSpace.LinearSrgb,
            ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.None, EnableDithering = false },
            DisplayMetadata = HdrDisplayMetadata.AppleXdr
        };

        Vector4[] pixels = RenderToFp16(visual, linearHdrOptions);
        // Interior red still > 1.5 HDR (proves BlurEffect ran on FP16 without clamping to 1.0!)
        Vector4 leftInterior = pixels[16 * 64 + 8];
        Assert.True(leftInterior.X > 2.0f, $"Expected HDR > 2.0 preserved through BlurEffect, got {leftInterior.X:F3}");

        // Seam at x=32 blends linearly: R + G energy conserved (~2.5)
        Vector4 seam = pixels[16 * 64 + 32];
        Assert.True(seam.X > 0.7f && seam.Y > 0.7f,
            $"Expected linear seam blend, got ({seam.X:F3},{seam.Y:F3},{seam.Z:F3})");
        Assert.True(seam.X + seam.Y > 2.0f,
            $"Expected HDR energy conserved across blur seam, got sum={seam.X + seam.Y:F3}");
    }

    [Fact]
    public void DropShadowAndAdvancedBlendWorkInFp16LinearWorkingSpace()
    {
        var root = new ContainerVisual { Size = new Vector2(64, 64) };

        // Base HDR warm backdrop + DropShadow visual + Lighten HDR blend visual
        var bg = new DelegateVisual(64, 64, ctx =>
        {
            ctx.DrawRectangle(
                new SolidColorBrush(new Vector4(1.2f, 0.4f, 0.2f, 1f)) { ColorSpace = ProGpuColorSpace.LinearSrgb },
                null,
                new Rect(0, 0, 64, 64));
        });
        var shadowed = new DelegateVisual(64, 64, ctx =>
        {
            ctx.DrawRectangle(
                new SolidColorBrush(new Vector4(0.8f, 0.8f, 0.8f, 1f)) { ColorSpace = ProGpuColorSpace.LinearSrgb },
                null,
                new Rect(8, 8, 20, 20));
        })
        {
            Effect = new DropShadowEffect { BlurRadius = 4f, Offset = new Vector2(2f, 2f), Color = new Vector4(0f, 0f, 0f, 0.8f) }
        };
        var additive = new DelegateVisual(64, 64, ctx =>
        {
            ctx.DrawRectangle(
                new SolidColorBrush(new Vector4(1.5f, 0.5f, 0.2f, 1f)) { ColorSpace = ProGpuColorSpace.LinearSrgb },
                null,
                new Rect(36, 12, 20, 40));
        })
        {
            Effect = new BlendModeEffect(GpuBlendMode.Lighten)
        };

        root.AddChild(bg);
        root.AddChild(shadowed);
        root.AddChild(additive);

        var linearHdrOptions = CompositorColorManagementOptions.LinearSrgb with
        {
            OutputColorSpace = ProGpuColorSpace.LinearSrgb,
            ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.None, EnableDithering = false },
            DisplayMetadata = HdrDisplayMetadata.AppleXdr
        };

        Vector4[] pixels = RenderToFp16(root, linearHdrOptions);

        // Lighten(bg=(1.2,0.4,0.2), src=(1.5,0.5,0.2)) = (1.5, 0.5, 0.2) — unclamped HDR > 1.0!
        Vector4 blendPx = pixels[32 * 64 + 46];
        Assert.True(blendPx.X > 1.35f, $"Expected unclamped FP16 Lighten HDR R > 1.35, got {blendPx.X:F3}");

        // Shadowed card center renders cleanly
        Vector4 cardPx = pixels[18 * 64 + 18];
        Assert.InRange(cardPx.X, 0.7f, 0.9f);
    }

    [Fact]
    public void DisplayP3TaggedTextureAutoLinearizesIntoWorkingSpace()
    {
        var context = HeadlessWindow.Shared.Context;
        // Upload pure Display-P3 red (255, 0, 0, 255) tagged with ProGpuColorSpace.DisplayP3
        using var p3Tex = new GpuTexture(
            context, 16, 16, TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "DisplayP3RedTex",
            alphaMode: GpuTextureAlphaMode.Premultiplied,
            colorSpace: ProGpuColorSpace.DisplayP3);
        byte[] redBytes = new byte[16 * 16 * 4];
        for (int i = 0; i < 16 * 16; i++)
        {
            redBytes[i * 4 + 0] = 255;
            redBytes[i * 4 + 1] = 0;
            redBytes[i * 4 + 2] = 0;
            redBytes[i * 4 + 3] = 255;
        }
        p3Tex.WritePixels<byte>(redBytes);

        var visual = new DelegateVisual(32, 32, ctx =>
        {
            ctx.DrawTexture(p3Tex, new Rect(0, 0, 32, 32));
        });

        // Render into extended Linear sRGB FP16: pure Display-P3 red must map to R > 1.15, G < 0!
        var linearSrgbOptions = CompositorColorManagementOptions.LinearSrgb with
        {
            OutputColorSpace = ProGpuColorSpace.LinearSrgb,
            ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.None, EnableDithering = false },
            DisplayMetadata = HdrDisplayMetadata.AppleXdr,
            EnableLinearTextureConversion = true
        };

        Vector4[] pixels = RenderToFp16(visual, linearSrgbOptions);
        Vector4 center = pixels[16 * 32 + 16];
        Assert.True(center.X > 1.15f, $"Expected Display-P3 red linearized into Linear sRGB R > 1.15, got {center.X:F3}");
        Assert.True(center.Y < -0.02f, $"Expected negative G in extended Linear sRGB for P3 red, got {center.Y:F3}");
    }

    [Fact]
    public unsafe void ConfigureColorManagementInvalidatesCompiledSceneCache()
    {
        var context = HeadlessWindow.Shared.Context;
        var visual = new DelegateVisual(32, 32, ctx =>
        {
            ctx.DrawRectangle(new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)), null, new Rect(0, 0, 32, 32));
            ctx.DrawRectangle(new SolidColorBrush(new Vector4(1f, 0f, 0f, 0.5f)), null, new Rect(0, 0, 32, 32));
        });

        using var compositor = new Compositor(
            context,
            TextureFormat.Rgba8Unorm,
            CompositorOptions.Default with
            {
                EnableGpuHitTesting = false,
                PrimarySampleCount = 1,
                ColorManagement = CompositorColorManagementOptions.LegacySrgb
            });
        using var target = new GpuTexture(
            context, 32, 32, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "ReconfigureTarget");

        compositor.RenderScene(visual, 32, 32, target.ViewPtr);
        var before = ReadRgba8(target.ReadPixels(), 32, 16, 16);
        Assert.InRange(before.R, 124, 132);

        // Second render hits compiled-scene cache
        compositor.RenderScene(visual, 32, 32, target.ViewPtr);
        Assert.True(compositor.Metrics.SceneCacheHit);

        // Reconfigure to LinearSrgb at runtime -> cache must invalidate & pixels must shift to linear ~188
        ulong v0 = compositor.ColorManagementVersion;
        compositor.ConfigureColorManagement(CompositorColorManagementOptions.LinearSrgb with
        {
            ToneMapping = ToneMappingOptions.None with { EnableDithering = false }
        });
        Assert.True(compositor.ColorManagementVersion > v0);
        Assert.Equal(TextureFormat.Rgba16float, compositor.RenderFormat);

        compositor.RenderScene(visual, 32, 32, target.ViewPtr);
        Assert.False(compositor.Metrics.SceneCacheHit);
        var after = ReadRgba8(target.ReadPixels(), 32, 16, 16);
        Assert.InRange(after.R, 182, 193);
    }

    private static byte[] RenderToRgba8(Visual visual, CompositorColorManagementOptions cmOptions)
    {
        var context = HeadlessWindow.Shared.Context;
        uint w = (uint)MathF.Max(1f, visual.Size.X);
        uint h = (uint)MathF.Max(1f, visual.Size.Y);
        using var compositor = new Compositor(
            context,
            TextureFormat.Rgba8Unorm,
            CompositorOptions.Default with
            {
                EnableGpuHitTesting = false,
                PrimarySampleCount = 1,
                ColorManagement = cmOptions
            });
        using var target = new GpuTexture(
            context, w, h, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "LinearTestRgba8Target");
        compositor.RenderOffscreen(visual, w, h, target, 0f, 1f);
        return target.ReadPixels();
    }

    private static Vector4[] RenderToFp16(Visual visual, CompositorColorManagementOptions cmOptions)
    {
        var context = HeadlessWindow.Shared.Context;
        uint w = (uint)MathF.Max(1f, visual.Size.X);
        uint h = (uint)MathF.Max(1f, visual.Size.Y);
        using var compositor = new Compositor(
            context,
            TextureFormat.Rgba16float,
            CompositorOptions.Default with
            {
                EnableGpuHitTesting = false,
                PrimarySampleCount = 1,
                ColorManagement = cmOptions
            });
        using var target = new GpuTexture(
            context, w, h, TextureFormat.Rgba16float,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "LinearTestFp16Target");
        compositor.RenderOffscreen(visual, w, h, target, 0f, 1f);
        byte[] raw = target.ReadPixels();
        var result = new Vector4[w * h];
        for (int i = 0; i < result.Length; i++)
        {
            int o = i * 8;
            result[i] = new Vector4(
                (float)BitConverter.UInt16BitsToHalf((ushort)(raw[o] | (raw[o + 1] << 8))),
                (float)BitConverter.UInt16BitsToHalf((ushort)(raw[o + 2] | (raw[o + 3] << 8))),
                (float)BitConverter.UInt16BitsToHalf((ushort)(raw[o + 4] | (raw[o + 5] << 8))),
                (float)BitConverter.UInt16BitsToHalf((ushort)(raw[o + 6] | (raw[o + 7] << 8))));
        }
        return result;
    }

    private static (byte R, byte G, byte B, byte A) ReadRgba8(byte[] pixels, int width, int x, int y)
    {
        int o = (y * width + x) * 4;
        return (pixels[o], pixels[o + 1], pixels[o + 2], pixels[o + 3]);
    }

    private sealed class DelegateVisual : Visual
    {
        private readonly Action<DrawingContext> _render;

        public DelegateVisual(float width, float height, Action<DrawingContext> render)
        {
            Size = new Vector2(width, height);
            _render = render;
        }

        public override void OnRender(DrawingContext context) => _render(context);
    }
}
