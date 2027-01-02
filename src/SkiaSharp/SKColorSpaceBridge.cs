using System;
using System.Numerics;
using ProGPU.Backend;
using Silk.NET.WebGPU;

namespace SkiaSharp;

/// <summary>
/// Internal bridge translating between SkiaSharp's <see cref="SKColorSpace"/> /
/// <see cref="SKColorType"/> contracts and ProGPU's linear color management engine
/// without altering SkiaSharp compatibility assertions.
/// </summary>
internal static class SKColorSpaceBridge
{
    public static ProGpuColorSpace ToProGpuColorSpace(SKColorSpace? colorSpace)
    {
        if (colorSpace is null || colorSpace.IsSrgb)
        {
            return ProGpuColorSpace.Srgb;
        }

        var xyz = colorSpace.Xyz;
        var matrix = new ColorMatrix3x3(
            xyz[0, 0], xyz[1, 0], xyz[2, 0],
            xyz[0, 1], xyz[1, 1], xyz[2, 1],
            xyz[0, 2], xyz[1, 2], xyz[2, 2]);

        ColorGamut gamut = ClassifyGamut(matrix);
        ColorTransferParameters transfer = ToTransferParameters(colorSpace.TransferFunction);

        if (gamut == ColorGamut.Srgb)
        {
            if (transfer.Kind == ColorTransferFunction.Srgb) return ProGpuColorSpace.Srgb;
            if (transfer.Kind == ColorTransferFunction.Linear) return ProGpuColorSpace.LinearSrgb;
            if (transfer.Kind == ColorTransferFunction.Bt709) return ProGpuColorSpace.Bt709;
        }
        else if (gamut == ColorGamut.DisplayP3)
        {
            if (transfer.Kind == ColorTransferFunction.Srgb) return ProGpuColorSpace.DisplayP3;
            if (transfer.Kind == ColorTransferFunction.Linear) return ProGpuColorSpace.LinearDisplayP3;
        }
        else if (gamut == ColorGamut.Rec2020)
        {
            if (transfer.Kind == ColorTransferFunction.Srgb) return ProGpuColorSpace.Rec2020;
            if (transfer.Kind == ColorTransferFunction.Linear) return ProGpuColorSpace.LinearRec2020;
            if (transfer.Kind == ColorTransferFunction.Pq) return ProGpuColorSpace.Hdr10PqRec2020;
            if (transfer.Kind == ColorTransferFunction.Hlg) return ProGpuColorSpace.HlgRec2020;
        }
        else if (gamut == ColorGamut.AdobeRgb)
        {
            if (transfer.Kind == ColorTransferFunction.Linear) return ProGpuColorSpace.LinearAdobeRgb;
            if (MathF.Abs(transfer.G - 2.19921875f) < 0.01f && transfer.D == 0f) return ProGpuColorSpace.AdobeRgb;
        }

        return ProGpuColorSpace.CreateRgb(
            transfer,
            matrix,
            $"SKColorSpace ({gamut}, {transfer.Kind})",
            isExtendedRange: transfer.IsLinear || transfer.Kind is ColorTransferFunction.Pq or ColorTransferFunction.Hlg);
    }

    public static SKColorSpace? FromProGpuColorSpace(ProGpuColorSpace? colorSpace)
    {
        if (colorSpace is null)
        {
            return null;
        }

        if (colorSpace.Equals(ProGpuColorSpace.Srgb))
        {
            return SKColorSpace.CreateSrgb();
        }
        if (colorSpace.Equals(ProGpuColorSpace.LinearSrgb))
        {
            return SKColorSpace.CreateSrgbLinear();
        }

        var m = colorSpace.RgbToXyzD50;
        var xyz = new SKColorSpaceXyz(
            m.Row0.X, m.Row0.Y, m.Row0.Z,
            m.Row1.X, m.Row1.Y, m.Row1.Z,
            m.Row2.X, m.Row2.Y, m.Row2.Z);

        SKColorSpaceTransferFn tf = colorSpace.Transfer.Kind switch
        {
            ColorTransferFunction.Linear => SKColorSpaceTransferFn.Linear,
            ColorTransferFunction.Srgb => SKColorSpaceTransferFn.Srgb,
            ColorTransferFunction.Bt709 => SKColorSpaceTransferFn.Rec2020,
            ColorTransferFunction.Gamma22 => SKColorSpaceTransferFn.TwoDotTwo,
            ColorTransferFunction.Gamma24 => new SKColorSpaceTransferFn(2.4f, 1f, 0f, 0f, 0f, 0f, 0f),
            ColorTransferFunction.Gamma26 => new SKColorSpaceTransferFn(2.6f, 1f, 0f, 0f, 0f, 0f, 0f),
            ColorTransferFunction.Pq => SKColorSpaceTransferFn.Pq,
            ColorTransferFunction.Hlg => SKColorSpaceTransferFn.Hlg,
            ColorTransferFunction.Parametric => new SKColorSpaceTransferFn(
                colorSpace.Transfer.G,
                colorSpace.Transfer.A,
                colorSpace.Transfer.B,
                colorSpace.Transfer.C,
                colorSpace.Transfer.D,
                colorSpace.Transfer.E,
                colorSpace.Transfer.F),
            _ => SKColorSpaceTransferFn.Srgb
        };

        return SKColorSpace.CreateRgb(tf, xyz);
    }

    public static SKColorF ConvertColorToSrgb(SKColorF color, SKColorSpace? sourceSpace)
    {
        if (sourceSpace is null || sourceSpace.IsSrgb)
        {
            return color;
        }

        var proSrc = ToProGpuColorSpace(sourceSpace);
        var converted = proSrc.ConvertRgbTo(new Vector3(color.R, color.G, color.B), ProGpuColorSpace.Srgb);
        return new SKColorF(converted.X, converted.Y, converted.Z, color.A);
    }

    public static TextureFormat ResolveSurfaceTextureFormat(SKColorType colorType) => colorType switch
    {
        SKColorType.RgbaF16 or SKColorType.RgbaF16Clamped or SKColorType.RgbaF32 => TextureFormat.Rgba16float,
        SKColorType.Rgba1010102 or SKColorType.Bgra1010102 => TextureFormat.Rgb10A2Unorm,
        _ => TextureFormat.Rgba8Unorm
    };

    public static int GetBytesPerPixelForTextureFormat(TextureFormat format) => format switch
    {
        TextureFormat.Rgba16float => 8,
        TextureFormat.Rgba32float => 16,
        _ => 4
    };

    public static SKColorType ResolveColorTypeForTextureFormat(TextureFormat format) => format switch
    {
        TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb => SKColorType.Bgra8888,
        TextureFormat.Rgba16float => SKColorType.RgbaF16,
        TextureFormat.Rgba32float => SKColorType.RgbaF32,
        TextureFormat.Rgb10A2Unorm => SKColorType.Rgba1010102,
        _ => SKColorType.Rgba8888
    };

    private static ColorGamut ClassifyGamut(ColorMatrix3x3 matrix)
    {
        if (matrix.IsCloseTo(ColorMatrix3x3.SrgbToXyzD50, 0.01f)) return ColorGamut.Srgb;
        if (matrix.IsCloseTo(ColorMatrix3x3.DisplayP3ToXyzD50, 0.01f)) return ColorGamut.DisplayP3;
        if (matrix.IsCloseTo(ColorMatrix3x3.Rec2020ToXyzD50, 0.01f)) return ColorGamut.Rec2020;
        if (matrix.IsCloseTo(ColorMatrix3x3.AdobeRgbToXyzD50, 0.01f)) return ColorGamut.AdobeRgb;
        return ColorGamut.Custom;
    }

    private static ColorTransferParameters ToTransferParameters(SKColorSpaceTransferFn tf)
    {
        if (tf == SKColorSpaceTransferFn.Linear) return ColorTransferParameters.Linear;
        if (tf == SKColorSpaceTransferFn.Srgb) return ColorTransferParameters.Srgb;
        if (tf == SKColorSpaceTransferFn.TwoDotTwo) return ColorTransferParameters.Gamma22;
        if (tf == SKColorSpaceTransferFn.Rec2020) return ColorTransferParameters.Bt709;
        if (tf == SKColorSpaceTransferFn.Pq) return ColorTransferParameters.Pq;
        if (tf == SKColorSpaceTransferFn.Hlg) return ColorTransferParameters.Hlg;

        if (tf.G < 0f)
        {
            // Non-numerical sentinel transfer functions (PQ / HLG variants)
            if (MathF.Abs(tf.G - SKColorSpaceTransferFn.Pq.G) < 0.01f) return ColorTransferParameters.Pq;
            if (MathF.Abs(tf.G - SKColorSpaceTransferFn.Hlg.G) < 0.01f) return ColorTransferParameters.Hlg;
            return ColorTransferParameters.Srgb;
        }

        return ColorTransferParameters.CreateParametric(tf.G, tf.A, tf.B, tf.C, tf.D, tf.E, tf.F);
    }
}
