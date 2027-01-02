using System;
using System.Numerics;

namespace ProGPU.Backend;

/// <summary>
/// Shader-based HDR-to-SDR and HDR-to-EDR tone mapping operators implemented
/// identically in ProGPU's canonical WGSL shaders and CPU reference evaluator.
/// </summary>
public enum ToneMappingOperator
{
    /// <summary>No tone mapping curve (linear pass-through / clip on integer targets).</summary>
    None = 0,
    /// <summary>Luminance-preserving Reinhard operator scaled to target display peak headroom.</summary>
    Reinhard = 1,
    /// <summary>Luminance-preserving Extended Reinhard operator with configurable white point.</summary>
    ExtendedReinhard = 2,
    /// <summary>Stephen Hill ACES RRT+ODT filmic tone mapper adapted to target display peak headroom.</summary>
    AcesFilmic = 3,
    /// <summary>Troy Sobotka / Blender 4.0 AgX tone mapper preserving highlight hue and smooth roll-off.</summary>
    AgX = 4,
    /// <summary>Khronos PBR Neutral tone mapper preserving exact color fidelity below highlight compression.</summary>
    KhronosPbrNeutral = 5,
    /// <summary>John Hable (Uncharted 2) filmic tone mapper normalized by white point.</summary>
    HableFilmic = 6,
    /// <summary>ITU-R BT.2390-10 perceptual PQ-domain Hermite spline EETF (broadcast/HDR10 standard).</summary>
    Bt2390Eetf = 7
}

/// <summary>
/// Out-of-gamut color handling strategy when mapping wide-gamut colors to a narrower target gamut.
/// </summary>
public enum GamutMappingMode
{
    /// <summary>Preserve extended/negative channel values (required for scRGB / Apple EDR FP16).</summary>
    None = 0,
    /// <summary>Hard-clamp negative channel values to zero.</summary>
    Clip = 1,
    /// <summary>Luminance-preserving soft desaturation toward the neutral gray axis for negative channels.</summary>
    SoftDesaturate = 2
}

/// <summary>
/// Immutable configuration for shader-based and CPU-reference tone mapping,
/// exposure, gamut compression, and output dithering.
/// </summary>
public readonly record struct ToneMappingOptions(
    ToneMappingOperator Operator = ToneMappingOperator.None,
    float ExposureEv = 0f,
    float PaperWhiteNits = HdrDisplayMetadata.DefaultPaperWhiteNits,
    float SourcePeakLuminanceNits = HdrDisplayMetadata.DefaultHdrPeakNits,
    float DisplayPeakLuminanceNits = HdrDisplayMetadata.DefaultSdrPeakNits,
    float MinDisplayLuminanceNits = 0.005f,
    GamutMappingMode GamutMapping = GamutMappingMode.SoftDesaturate,
    float WhitePoint = 4.0f,
    float Contrast = 1.0f,
    float Saturation = 1.0f,
    bool EnableDithering = true)
{
    public static readonly ToneMappingOptions None = new(
        Operator: ToneMappingOperator.None,
        GamutMapping: GamutMappingMode.None,
        EnableDithering: false);

    public static readonly ToneMappingOptions SdrPbrNeutral = new(
        Operator: ToneMappingOperator.KhronosPbrNeutral,
        PaperWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits,
        SourcePeakLuminanceNits: HdrDisplayMetadata.DefaultHdrPeakNits,
        DisplayPeakLuminanceNits: HdrDisplayMetadata.DefaultSdrPeakNits,
        GamutMapping: GamutMappingMode.SoftDesaturate,
        EnableDithering: true);

    public static readonly ToneMappingOptions SdrAcesFilmic = new(
        Operator: ToneMappingOperator.AcesFilmic,
        PaperWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits,
        SourcePeakLuminanceNits: HdrDisplayMetadata.DefaultHdrPeakNits,
        DisplayPeakLuminanceNits: HdrDisplayMetadata.DefaultSdrPeakNits,
        GamutMapping: GamutMappingMode.SoftDesaturate,
        EnableDithering: true);

    public static readonly ToneMappingOptions SdrAgX = new(
        Operator: ToneMappingOperator.AgX,
        PaperWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits,
        SourcePeakLuminanceNits: HdrDisplayMetadata.DefaultHdrPeakNits,
        DisplayPeakLuminanceNits: HdrDisplayMetadata.DefaultSdrPeakNits,
        GamutMapping: GamutMappingMode.SoftDesaturate,
        EnableDithering: true);

    public static readonly ToneMappingOptions HdrToSdrBt2390 = new(
        Operator: ToneMappingOperator.Bt2390Eetf,
        PaperWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits,
        SourcePeakLuminanceNits: HdrDisplayMetadata.DefaultHdrPeakNits,
        DisplayPeakLuminanceNits: HdrDisplayMetadata.DefaultSdrPeakNits,
        GamutMapping: GamutMappingMode.SoftDesaturate,
        EnableDithering: true);

    public static readonly ToneMappingOptions HdrOledBt2390 = new(
        Operator: ToneMappingOperator.Bt2390Eetf,
        PaperWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits,
        SourcePeakLuminanceNits: 4000f,
        DisplayPeakLuminanceNits: HdrDisplayMetadata.DefaultHdrPeakNits,
        MinDisplayLuminanceNits: 0.0005f,
        GamutMapping: GamutMappingMode.SoftDesaturate,
        EnableDithering: true);

    public static readonly ToneMappingOptions HdrAppleXdrBt2390 = new(
        Operator: ToneMappingOperator.Bt2390Eetf,
        PaperWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits,
        SourcePeakLuminanceNits: 4000f,
        DisplayPeakLuminanceNits: HdrDisplayMetadata.AppleXdrPeakNits,
        MinDisplayLuminanceNits: 0.001f,
        GamutMapping: GamutMappingMode.None,
        EnableDithering: false);

    public float ExposureScale =>
        float.IsFinite(ExposureEv) ? MathF.Pow(2f, Math.Clamp(ExposureEv, -16f, 16f)) : 1f;

    public float DisplayHeadroom =>
        MathF.Max(1f, DisplayPeakLuminanceNits / MathF.Max(PaperWhiteNits, 1f));

    public bool IsActive =>
        Operator != ToneMappingOperator.None ||
        MathF.Abs(ExposureEv) > 1e-5f ||
        MathF.Abs(Contrast - 1f) > 1e-5f ||
        MathF.Abs(Saturation - 1f) > 1e-5f ||
        GamutMapping != GamutMappingMode.None;

    public ToneMappingOptions Sanitize()
    {
        float paperWhite = float.IsFinite(PaperWhiteNits) ? Math.Clamp(PaperWhiteNits, 40f, 1000f) : HdrDisplayMetadata.DefaultPaperWhiteNits;
        float srcPeak = float.IsFinite(SourcePeakLuminanceNits) ? Math.Clamp(SourcePeakLuminanceNits, paperWhite, 10000f) : MathF.Max(paperWhite, HdrDisplayMetadata.DefaultHdrPeakNits);
        float dstPeak = float.IsFinite(DisplayPeakLuminanceNits) ? Math.Clamp(DisplayPeakLuminanceNits, paperWhite, 10000f) : paperWhite;
        float minLum = float.IsFinite(MinDisplayLuminanceNits) ? Math.Clamp(MinDisplayLuminanceNits, 0f, 10f) : 0.005f;
        float exposure = float.IsFinite(ExposureEv) ? Math.Clamp(ExposureEv, -16f, 16f) : 0f;
        float whitePt = float.IsFinite(WhitePoint) ? Math.Clamp(WhitePoint, 1f, 100f) : 4f;
        float contrast = float.IsFinite(Contrast) ? Math.Clamp(Contrast, 0f, 4f) : 1f;
        float saturation = float.IsFinite(Saturation) ? Math.Clamp(Saturation, 0f, 4f) : 1f;

        return new ToneMappingOptions(
            Operator,
            exposure,
            paperWhite,
            srcPeak,
            dstPeak,
            minLum,
            GamutMapping,
            whitePt,
            contrast,
            saturation,
            EnableDithering);
    }
}

/// <summary>
/// CPU reference implementation matching ProGPU's canonical WGSL tone mapping and
/// gamut compression shaders (<c>ColorManagementResolve.wgsl</c> and <c>ImageEffect.wgsl</c>).
/// </summary>
public static class ToneMapping
{
    // Stephen Hill ACES RRT+ODT input matrix (sRGB -> AP1 with D65->D60 adaptation)
    private static readonly ColorMatrix3x3 AcesInputMatrix = new(
        0.59719f, 0.35458f, 0.04823f,
        0.07600f, 0.90834f, 0.01566f,
        0.02840f, 0.13383f, 0.83777f);

    private static readonly ColorMatrix3x3 AcesOutputMatrix = new(
        1.60475f, -0.53108f, -0.07367f,
        -0.10208f, 1.10813f, -0.00605f,
        -0.00327f, -0.07276f, 1.07602f);

    // Troy Sobotka / Blender 4.0 AgX inset & outset matrices (linear sRGB)
    private static readonly ColorMatrix3x3 AgxInsetMatrix = new(
        0.842479062253094f, 0.0784335999999992f, 0.0792237451477643f,
        0.0423282422610123f, 0.878468636469772f, 0.0791661274605434f,
        0.0423756549057051f, 0.0784336f, 0.879142973793104f);

    private static readonly ColorMatrix3x3 AgxOutsetMatrix = new(
        1.19687900512017f, -0.0980208811401368f, -0.0990297440797205f,
        -0.0528968517574562f, 1.15190312990417f, -0.0989611768448433f,
        -0.0529716355144438f, -0.0980434501171241f, 1.15107367264116f);

    /// <summary>
    /// Evaluates exposure, linear contrast/saturation, gamut mapping, and tone mapping
    /// on a linear-light RGB color (normalized so 1.0 = paper white).
    /// </summary>
    public static Vector3 Evaluate(
        Vector3 linearRgb,
        in ToneMappingOptions options,
        Vector3? luminanceWeights = null)
    {
        var sanitized = options.Sanitize();
        var lumaWeights = luminanceWeights ?? ProGpuColorSpace.LinearSrgb.LuminanceWeights;

        // 1. Exposure in linear light
        var c = linearRgb * sanitized.ExposureScale;

        // 2. Linear contrast around 18% mid-gray (0.18) and linear saturation
        if (MathF.Abs(sanitized.Contrast - 1f) > 1e-5f)
        {
            const float midGray = 0.18f;
            c = new Vector3(
                ApplyLinearContrast(c.X, midGray, sanitized.Contrast),
                ApplyLinearContrast(c.Y, midGray, sanitized.Contrast),
                ApplyLinearContrast(c.Z, midGray, sanitized.Contrast));
        }

        if (MathF.Abs(sanitized.Saturation - 1f) > 1e-5f)
        {
            float luma = MathF.Max(Vector3.Dot(c, lumaWeights), 0f);
            c = new Vector3(luma) + (c - new Vector3(luma)) * sanitized.Saturation;
        }

        // 3. Gamut compression before tone mapping
        c = ApplyGamutMapping(c, sanitized.GamutMapping, lumaWeights);

        // 4. Tone mapping operator
        if (sanitized.Operator == ToneMappingOperator.None)
        {
            return c;
        }

        float headroom = sanitized.DisplayHeadroom;
        return sanitized.Operator switch
        {
            ToneMappingOperator.Reinhard => EvaluateReinhard(c, headroom, lumaWeights),
            ToneMappingOperator.ExtendedReinhard => EvaluateExtendedReinhard(c, headroom, sanitized.WhitePoint, lumaWeights),
            ToneMappingOperator.AcesFilmic => EvaluateAcesFilmic(c, headroom),
            ToneMappingOperator.AgX => EvaluateAgX(c, headroom),
            ToneMappingOperator.KhronosPbrNeutral => EvaluateKhronosPbrNeutral(c, headroom),
            ToneMappingOperator.HableFilmic => EvaluateHableFilmic(c, headroom, sanitized.WhitePoint),
            ToneMappingOperator.Bt2390Eetf => EvaluateBt2390Eetf(c, sanitized, lumaWeights),
            _ => c
        };
    }

    public static Vector3 ApplyGamutMapping(Vector3 rgb, GamutMappingMode mode, Vector3 lumaWeights)
    {
        if (mode == GamutMappingMode.None)
        {
            return rgb;
        }

        if (mode == GamutMappingMode.Clip)
        {
            return Vector3.Max(rgb, Vector3.Zero);
        }

        // SoftDesaturate: pull out-of-gamut negative channels toward luminance on the neutral axis
        float minChannel = MathF.Min(rgb.X, MathF.Min(rgb.Y, rgb.Z));
        if (minChannel >= 0f)
        {
            return rgb;
        }

        float luma = MathF.Max(Vector3.Dot(rgb, lumaWeights), 0f);
        if (luma <= 1e-6f)
        {
            return Vector3.Max(rgb, Vector3.Zero);
        }

        // Compute smallest mixing weight t in [0, 1] such that lerp(rgb, luma, t) >= 0
        float denom = luma - minChannel;
        float t = denom > 1e-6f ? Math.Clamp(-minChannel / denom, 0f, 1f) : 1f;
        return Vector3.Max(Vector3.Lerp(rgb, new Vector3(luma), t), Vector3.Zero);
    }

    private static float ApplyLinearContrast(float c, float pivot, float contrast)
    {
        float abs = MathF.Abs(c);
        if (abs <= 1e-7f)
        {
            return 0f;
        }
        float val = pivot * MathF.Pow(abs / pivot, contrast);
        return MathF.CopySign(val, c);
    }

    private static Vector3 EvaluateReinhard(Vector3 c, float headroom, Vector3 lumaWeights)
    {
        var pos = Vector3.Max(c, Vector3.Zero);
        float luma = Vector3.Dot(pos, lumaWeights);
        if (luma <= 1e-6f)
        {
            return Vector3.Zero;
        }
        float mappedLuma = luma / (1f + luma / headroom);
        return pos * (mappedLuma / luma);
    }

    private static Vector3 EvaluateExtendedReinhard(Vector3 c, float headroom, float whitePoint, Vector3 lumaWeights)
    {
        var pos = Vector3.Max(c, Vector3.Zero);
        float luma = Vector3.Dot(pos, lumaWeights);
        if (luma <= 1e-6f)
        {
            return Vector3.Zero;
        }
        float lNorm = luma / headroom;
        float w = MathF.Max(whitePoint, 1.001f);
        float num = lNorm * (1f + lNorm / (w * w));
        float mappedLuma = headroom * (num / (1f + lNorm));
        return pos * (mappedLuma / luma);
    }

    private static Vector3 EvaluateAcesFilmic(Vector3 c, float headroom)
    {
        var pos = Vector3.Max(c, Vector3.Zero) / headroom;
        var v = AcesInputMatrix.Transform(pos);
        var a = v * (v + new Vector3(0.0245786f)) - new Vector3(0.000090537f);
        var b = v * (0.983729f * v + new Vector3(0.4329510f)) + new Vector3(0.238081f);
        var rrt = new Vector3(a.X / b.X, a.Y / b.Y, a.Z / b.Z);
        var mapped = Vector3.Clamp(AcesOutputMatrix.Transform(rrt), Vector3.Zero, Vector3.One);
        return mapped * headroom;
    }

    private static Vector3 EvaluateAgX(Vector3 c, float headroom)
    {
        const float minEv = -12.47393f;
        const float maxEv = 4.026069f;
        var pos = Vector3.Max(c, Vector3.Zero) / headroom;
        var val = Vector3.Max(AgxInsetMatrix.Transform(pos), new Vector3(1e-10f));
        val = new Vector3(
            Math.Clamp((MathF.Log2(val.X) - minEv) / (maxEv - minEv), 0f, 1f),
            Math.Clamp((MathF.Log2(val.Y) - minEv) / (maxEv - minEv), 0f, 1f),
            Math.Clamp((MathF.Log2(val.Z) - minEv) / (maxEv - minEv), 0f, 1f));
        val = new Vector3(
            AgxContrastApprox(val.X),
            AgxContrastApprox(val.Y),
            AgxContrastApprox(val.Z));
        val = Vector3.Clamp(AgxOutsetMatrix.Transform(val), Vector3.Zero, Vector3.One);
        // AgX output is approximate sRGB-encoded [0,1]; linearize via 2.2 power to return linear light
        return new Vector3(
            MathF.Pow(val.X, 2.2f),
            MathF.Pow(val.Y, 2.2f),
            MathF.Pow(val.Z, 2.2f)) * headroom;
    }

    private static float AgxContrastApprox(float x)
    {
        float x2 = x * x;
        float x4 = x2 * x2;
        return 15.5f * x4 * x2
             - 40.14f * x4 * x
             + 31.96f * x4
             - 6.868f * x2 * x
             + 0.4298f * x2
             + 0.1191f * x
             - 0.00232f;
    }

    private static Vector3 EvaluateKhronosPbrNeutral(Vector3 c, float headroom)
    {
        var color = Vector3.Max(c, Vector3.Zero) / headroom;
        const float startCompression = 0.8f - 0.04f;
        const float desaturation = 0.15f;

        float x = MathF.Min(color.X, MathF.Min(color.Y, color.Z));
        float offset = x < 0.08f ? x - 6.25f * x * x : 0.04f;
        color -= new Vector3(offset);

        float peak = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
        if (peak < startCompression)
        {
            return Vector3.Max(color, Vector3.Zero) * headroom;
        }

        float d = 1f - startCompression;
        float newPeak = 1f - d * d / (peak + d - startCompression);
        color *= newPeak / peak;

        float g = 1f - 1f / (desaturation * (peak - newPeak) + 1f);
        var mapped = Vector3.Lerp(color, new Vector3(newPeak), g);
        return Vector3.Max(mapped, Vector3.Zero) * headroom;
    }

    private static Vector3 EvaluateHableFilmic(Vector3 c, float headroom, float whitePoint)
    {
        var pos = Vector3.Max(c, Vector3.Zero) / headroom;
        float w = MathF.Max(whitePoint, 1.001f);
        float invWhite = 1f / HableCurve(w);
        return new Vector3(
            HableCurve(pos.X) * invWhite,
            HableCurve(pos.Y) * invWhite,
            HableCurve(pos.Z) * invWhite) * headroom;
    }

    private static float HableCurve(float x)
    {
        const float A = 0.15f;
        const float B = 0.50f;
        const float C = 0.10f;
        const float D = 0.20f;
        const float E = 0.02f;
        const float F = 0.30f;
        return ((x * (A * x + C * B) + D * E) / (x * (A * x + B) + D * F)) - E / F;
    }

    private static Vector3 EvaluateBt2390Eetf(Vector3 c, in ToneMappingOptions options, Vector3 lumaWeights)
    {
        var pos = Vector3.Max(c, Vector3.Zero);
        float luma = Vector3.Dot(pos, lumaWeights);
        if (luma <= 1e-6f)
        {
            return Vector3.Zero;
        }

        float paperWhite = MathF.Max(options.PaperWhiteNits, 1f);
        float srcPeakNits = MathF.Max(options.SourcePeakLuminanceNits, options.DisplayPeakLuminanceNits);
        float dstPeakNits = MathF.Max(options.DisplayPeakLuminanceNits, paperWhite);
        float minNits = Math.Clamp(options.MinDisplayLuminanceNits, 0f, dstPeakNits * 0.1f);

        float lumaNits = luma * paperWhite;
        if (srcPeakNits <= dstPeakNits + 1e-3f)
        {
            float clampedNits = MathF.Min(lumaNits, dstPeakNits);
            return pos * (clampedNits / MathF.Max(lumaNits, 1e-6f));
        }

        float lb = ColorTransferParameters.LinearNitsToPq(minNits);
        float lw = ColorTransferParameters.LinearNitsToPq(srcPeakNits);
        float minLum = ColorTransferParameters.LinearNitsToPq(minNits);
        float maxLum = ColorTransferParameters.LinearNitsToPq(dstPeakNits);

        float range = MathF.Max(lw - lb, 1e-6f);
        float minLumNorm = Math.Clamp((minLum - lb) / range, 0f, 1f);
        float maxLumNorm = Math.Clamp((maxLum - lb) / range, 0.01f, 1f);
        float ks = 1.5f * maxLumNorm - 0.5f;

        float e1 = Math.Clamp((ColorTransferParameters.LinearNitsToPq(lumaNits) - lb) / range, 0f, 1f);
        float e2;
        if (e1 < ks)
        {
            e2 = e1;
        }
        else
        {
            float denom = MathF.Max(1f - ks, 1e-6f);
            float t = Math.Clamp((e1 - ks) / denom, 0f, 1f);
            float t2 = t * t;
            float t3 = t2 * t;
            e2 = (2f * t3 - 3f * t2 + 1f) * ks
               + (t3 - 2f * t2 + t) * (1f - ks)
               + (-2f * t3 + 3f * t2) * maxLumNorm;
        }

        float e3 = e2 + minLumNorm * MathF.Pow(1f - e2, 4f);
        float e4 = e3 * range + lb;
        float mappedNits = ColorTransferParameters.PqToLinearNits(e4);
        float scale = mappedNits / MathF.Max(lumaNits, 1e-6f);
        return pos * scale;
    }
}
