using System;
using System.Numerics;

namespace ProGPU.Backend;

/// <summary>
/// Identifies standard RGB color gamuts (primaries + reference white point)
/// supported by ProGPU's linear color management pipeline.
/// </summary>
public enum ColorGamut
{
    /// <summary>IEC 61966-2-1 sRGB / ITU-R BT.709 primaries with D65 white.</summary>
    Srgb = 0,
    /// <summary>SMPTE EG 432-1 / Apple Display P3 primaries with D65 white.</summary>
    DisplayP3 = 1,
    /// <summary>ITU-R BT.2020 / BT.2100 ultra-wide-gamut primaries with D65 white.</summary>
    Rec2020 = 2,
    /// <summary>Adobe RGB (1998) primaries with D65 white.</summary>
    AdobeRgb = 3,
    /// <summary>ROMM / ProPhoto RGB primaries with D50 white.</summary>
    ProPhotoRgb = 4,
    /// <summary>CIE 1931 XYZ with D50 PCS white point.</summary>
    XyzD50 = 5,
    /// <summary>CIE 1931 XYZ with D65 white point.</summary>
    XyzD65 = 6,
    /// <summary>Custom gamut defined by explicit primaries or an ICC profile matrix.</summary>
    Custom = 7
}

/// <summary>
/// Identifies electro-optical / opto-electronic transfer functions (EOTF / OETF)
/// used for color space encoding and decoding.
/// </summary>
public enum ColorTransferFunction
{
    /// <summary>Linear light (identity transfer function, gamma 1.0).</summary>
    Linear = 0,
    /// <summary>IEC 61966-2-1 sRGB piecewise transfer function (signed/extended for scRGB).</summary>
    Srgb = 1,
    /// <summary>ITU-R BT.709 / BT.2020 piecewise transfer function.</summary>
    Bt709 = 2,
    /// <summary>Pure power gamma 2.2 transfer function.</summary>
    Gamma22 = 3,
    /// <summary>Pure power gamma 2.4 transfer function.</summary>
    Gamma24 = 4,
    /// <summary>Pure power gamma 2.6 (DCI-P3 theater) transfer function.</summary>
    Gamma26 = 5,
    /// <summary>SMPTE ST.2084 / ITU-R BT.2100 Perceptual Quantizer (PQ) for HDR10 (0..10,000 nits).</summary>
    Pq = 6,
    /// <summary>ARIB STD-B67 / ITU-R BT.2100 Hybrid Log-Gamma (HLG) HDR transfer function.</summary>
    Hlg = 7,
    /// <summary>General 7-parameter ICC/Skia parametric transfer curve.</summary>
    Parametric = 8,
    /// <summary>Sampled 1D LUT curve (from an ICC curv tag).</summary>
    SampledLut = 9
}

/// <summary>
/// Immutable row-major 3x3 color transformation matrix with double-precision
/// inversion, concatenation, and Bradford chromatic adaptation helpers.
/// </summary>
public readonly record struct ColorMatrix3x3(
    float M00, float M01, float M02,
    float M10, float M11, float M12,
    float M20, float M21, float M22)
{
    public static readonly ColorMatrix3x3 Identity = new(
        1f, 0f, 0f,
        0f, 1f, 0f,
        0f, 0f, 1f);

    /// <summary>Exact ICC D50 white point in CIE XYZ (0xF6D6/65536, 1.0, 0xD32D/65536).</summary>
    public static readonly Vector3 WhitePointD50Xyz = new(0.96420288f, 1.0f, 0.82490540f);

    /// <summary>CIE D65 white point (x=0.3127, y=0.3290) in CIE XYZ.</summary>
    public static readonly Vector3 WhitePointD65Xyz = new(0.95045593f, 1.0f, 1.08905775f);

    /// <summary>Bradford cone-response matrix M_BFD.</summary>
    public static readonly ColorMatrix3x3 BradfordConeResponse = new(
        0.8951000f, 0.2664000f, -0.1614000f,
        -0.7502000f, 1.7135000f, 0.0367000f,
        0.0389000f, -0.0685000f, 1.0296000f);

    /// <summary>Bradford chromatic adaptation matrix from D65 to ICC D50.</summary>
    public static readonly ColorMatrix3x3 BradfordD65ToD50 =
        CreateBradfordAdaptation(WhitePointD65Xyz, WhitePointD50Xyz);

    /// <summary>Bradford chromatic adaptation matrix from ICC D50 to D65.</summary>
    public static readonly ColorMatrix3x3 BradfordD50ToD65 =
        CreateBradfordAdaptation(WhitePointD50Xyz, WhitePointD65Xyz);

    /// <summary>Linear sRGB / BT.709 to CIE XYZ D50 (Bradford-adapted, matches ICC/Skia).</summary>
    public static readonly ColorMatrix3x3 SrgbToXyzD50 =
        CreateRgbToXyzD50(0.64, 0.33, 0.30, 0.60, 0.15, 0.06, 0.3127, 0.3290);

    /// <summary>Linear Display-P3 to CIE XYZ D50 (Bradford-adapted).</summary>
    public static readonly ColorMatrix3x3 DisplayP3ToXyzD50 =
        CreateRgbToXyzD50(0.68, 0.32, 0.265, 0.69, 0.15, 0.06, 0.3127, 0.3290);

    /// <summary>Linear ITU-R BT.2020 to CIE XYZ D50 (Bradford-adapted).</summary>
    public static readonly ColorMatrix3x3 Rec2020ToXyzD50 =
        CreateRgbToXyzD50(0.708, 0.292, 0.170, 0.797, 0.131, 0.046, 0.3127, 0.3290);

    /// <summary>Linear Adobe RGB (1998) to CIE XYZ D50 (Bradford-adapted).</summary>
    public static readonly ColorMatrix3x3 AdobeRgbToXyzD50 =
        CreateRgbToXyzD50(0.64, 0.33, 0.21, 0.71, 0.15, 0.06, 0.3127, 0.3290);

    /// <summary>Linear ROMM / ProPhoto RGB to CIE XYZ D50.</summary>
    public static readonly ColorMatrix3x3 ProPhotoRgbToXyzD50 =
        CreateRgbToXyzD50(0.7347, 0.2653, 0.1596, 0.8404, 0.0366, 0.0001, 0.34567, 0.35850);

    public static readonly ColorMatrix3x3 XyzD50ToSrgb = SrgbToXyzD50.Invert();
    public static readonly ColorMatrix3x3 XyzD50ToDisplayP3 = DisplayP3ToXyzD50.Invert();
    public static readonly ColorMatrix3x3 XyzD50ToRec2020 = Rec2020ToXyzD50.Invert();
    public static readonly ColorMatrix3x3 XyzD50ToAdobeRgb = AdobeRgbToXyzD50.Invert();
    public static readonly ColorMatrix3x3 XyzD50ToProPhotoRgb = ProPhotoRgbToXyzD50.Invert();

    /// <summary>Direct linear sRGB -> linear Display-P3 gamut conversion.</summary>
    public static readonly ColorMatrix3x3 SrgbToDisplayP3 = Concat(XyzD50ToDisplayP3, SrgbToXyzD50);

    /// <summary>Direct linear Display-P3 -> linear sRGB gamut conversion.</summary>
    public static readonly ColorMatrix3x3 DisplayP3ToSrgb = Concat(XyzD50ToSrgb, DisplayP3ToXyzD50);

    /// <summary>Direct linear sRGB/BT.709 -> linear Rec.2020 gamut conversion.</summary>
    public static readonly ColorMatrix3x3 SrgbToRec2020 = Concat(XyzD50ToRec2020, SrgbToXyzD50);

    /// <summary>Direct linear Rec.2020 -> linear sRGB/BT.709 gamut conversion.</summary>
    public static readonly ColorMatrix3x3 Rec2020ToSrgb = Concat(XyzD50ToSrgb, Rec2020ToXyzD50);

    /// <summary>Direct linear Display-P3 -> linear Rec.2020 gamut conversion.</summary>
    public static readonly ColorMatrix3x3 DisplayP3ToRec2020 = Concat(XyzD50ToRec2020, DisplayP3ToXyzD50);

    /// <summary>Direct linear Rec.2020 -> linear Display-P3 gamut conversion.</summary>
    public static readonly ColorMatrix3x3 Rec2020ToDisplayP3 = Concat(XyzD50ToDisplayP3, Rec2020ToXyzD50);

    public Vector4 Row0 => new(M00, M01, M02, 0f);
    public Vector4 Row1 => new(M10, M11, M12, 0f);
    public Vector4 Row2 => new(M20, M21, M22, 0f);

    public bool IsFinite =>
        float.IsFinite(M00) && float.IsFinite(M01) && float.IsFinite(M02) &&
        float.IsFinite(M10) && float.IsFinite(M11) && float.IsFinite(M12) &&
        float.IsFinite(M20) && float.IsFinite(M21) && float.IsFinite(M22);

    public bool IsApproximatelyIdentity(float tolerance = 1e-5f) =>
        MathF.Abs(M00 - 1f) <= tolerance && MathF.Abs(M01) <= tolerance && MathF.Abs(M02) <= tolerance &&
        MathF.Abs(M10) <= tolerance && MathF.Abs(M11 - 1f) <= tolerance && MathF.Abs(M12) <= tolerance &&
        MathF.Abs(M20) <= tolerance && MathF.Abs(M21) <= tolerance && MathF.Abs(M22 - 1f) <= tolerance;

    public bool IsCloseTo(in ColorMatrix3x3 other, float tolerance = 1e-4f) =>
        MathF.Abs(M00 - other.M00) <= tolerance && MathF.Abs(M01 - other.M01) <= tolerance && MathF.Abs(M02 - other.M02) <= tolerance &&
        MathF.Abs(M10 - other.M10) <= tolerance && MathF.Abs(M11 - other.M11) <= tolerance && MathF.Abs(M12 - other.M12) <= tolerance &&
        MathF.Abs(M20 - other.M20) <= tolerance && MathF.Abs(M21 - other.M21) <= tolerance && MathF.Abs(M22 - other.M22) <= tolerance;

    public Vector3 Transform(Vector3 v) => new(
        M00 * v.X + M01 * v.Y + M02 * v.Z,
        M10 * v.X + M11 * v.Y + M12 * v.Z,
        M20 * v.X + M21 * v.Y + M22 * v.Z);

    public static ColorMatrix3x3 Concat(in ColorMatrix3x3 a, in ColorMatrix3x3 b)
    {
        return new ColorMatrix3x3(
            (float)((double)a.M00 * b.M00 + (double)a.M01 * b.M10 + (double)a.M02 * b.M20),
            (float)((double)a.M00 * b.M01 + (double)a.M01 * b.M11 + (double)a.M02 * b.M21),
            (float)((double)a.M00 * b.M02 + (double)a.M01 * b.M12 + (double)a.M02 * b.M22),

            (float)((double)a.M10 * b.M00 + (double)a.M11 * b.M10 + (double)a.M12 * b.M20),
            (float)((double)a.M10 * b.M01 + (double)a.M11 * b.M11 + (double)a.M12 * b.M21),
            (float)((double)a.M10 * b.M02 + (double)a.M11 * b.M12 + (double)a.M12 * b.M22),

            (float)((double)a.M20 * b.M00 + (double)a.M21 * b.M10 + (double)a.M22 * b.M20),
            (float)((double)a.M20 * b.M01 + (double)a.M21 * b.M11 + (double)a.M22 * b.M21),
            (float)((double)a.M20 * b.M02 + (double)a.M21 * b.M12 + (double)a.M22 * b.M22));
    }

    public bool TryInvert(out ColorMatrix3x3 inverse)
    {
        double a00 = M00, a01 = M01, a02 = M02;
        double a10 = M10, a11 = M11, a12 = M12;
        double a20 = M20, a21 = M21, a22 = M22;

        double c00 = a11 * a22 - a12 * a21;
        double c01 = -(a10 * a22 - a12 * a20);
        double c02 = a10 * a21 - a11 * a20;

        double c10 = -(a01 * a22 - a02 * a21);
        double c11 = a00 * a22 - a02 * a20;
        double c12 = -(a00 * a21 - a01 * a20);

        double c20 = a01 * a12 - a02 * a11;
        double c21 = -(a00 * a12 - a02 * a10);
        double c22 = a00 * a11 - a01 * a10;

        double det = a00 * c00 + a01 * c01 + a02 * c02;
        if (!double.IsFinite(det) || Math.Abs(det) < 1e-18)
        {
            inverse = default;
            return false;
        }

        double invDet = 1.0 / det;
        inverse = new ColorMatrix3x3(
            (float)(c00 * invDet), (float)(c10 * invDet), (float)(c20 * invDet),
            (float)(c01 * invDet), (float)(c11 * invDet), (float)(c21 * invDet),
            (float)(c02 * invDet), (float)(c12 * invDet), (float)(c22 * invDet));
        return inverse.IsFinite;
    }

    public ColorMatrix3x3 Invert()
    {
        if (!TryInvert(out var inv))
        {
            throw new InvalidOperationException("Color matrix is singular and cannot be inverted.");
        }
        return inv;
    }

    /// <summary>
    /// Computes the Bradford chromatic adaptation matrix from <paramref name="srcWhiteXyz"/>
    /// to <paramref name="dstWhiteXyz"/>.
    /// </summary>
    public static ColorMatrix3x3 CreateBradfordAdaptation(Vector3 srcWhiteXyz, Vector3 dstWhiteXyz)
    {
        // Double-precision Bradford adaptation: M_BFD^-1 * diag(dstCone / srcCone) * M_BFD
        double[,] m =
        {
            { 0.8951000, 0.2664000, -0.1614000 },
            { -0.7502000, 1.7135000, 0.0367000 },
            { 0.0389000, -0.0685000, 1.0296000 }
        };

        double sx = m[0, 0] * srcWhiteXyz.X + m[0, 1] * srcWhiteXyz.Y + m[0, 2] * srcWhiteXyz.Z;
        double sy = m[1, 0] * srcWhiteXyz.X + m[1, 1] * srcWhiteXyz.Y + m[1, 2] * srcWhiteXyz.Z;
        double sz = m[2, 0] * srcWhiteXyz.X + m[2, 1] * srcWhiteXyz.Y + m[2, 2] * srcWhiteXyz.Z;

        double dx = m[0, 0] * dstWhiteXyz.X + m[0, 1] * dstWhiteXyz.Y + m[0, 2] * dstWhiteXyz.Z;
        double dy = m[1, 0] * dstWhiteXyz.X + m[1, 1] * dstWhiteXyz.Y + m[1, 2] * dstWhiteXyz.Z;
        double dz = m[2, 0] * dstWhiteXyz.X + m[2, 1] * dstWhiteXyz.Y + m[2, 2] * dstWhiteXyz.Z;

        var diag = new ColorMatrix3x3(
            (float)(dx / sx), 0f, 0f,
            0f, (float)(dy / sy), 0f,
            0f, 0f, (float)(dz / sz));

        var invBradford = BradfordConeResponse.Invert();
        return Concat(invBradford, Concat(diag, BradfordConeResponse));
    }

    /// <summary>
    /// Computes the Bradford-adapted linear RGB -> CIE XYZ (D50 PCS) matrix from
    /// CIE 1931 xy primary chromaticities and white point.
    /// </summary>
    public static ColorMatrix3x3 CreateRgbToXyzD50(
        double rx, double ry,
        double gx, double gy,
        double bx, double by,
        double wx, double wy)
    {
        if (ry <= 0 || gy <= 0 || by <= 0 || wy <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ry), "Chromaticity y coordinates must be positive.");
        }

        var primaries = new ColorMatrix3x3(
            (float)(rx / ry), (float)(gx / gy), (float)(bx / by),
            1f, 1f, 1f,
            (float)((1.0 - rx - ry) / ry), (float)((1.0 - gx - gy) / gy), (float)((1.0 - bx - by) / by));

        var whiteXyz = new Vector3(
            (float)(wx / wy),
            1f,
            (float)((1.0 - wx - wy) / wy));

        var invPrimaries = primaries.Invert();
        var scale = invPrimaries.Transform(whiteXyz);

        var rgbToXyzNative = new ColorMatrix3x3(
            primaries.M00 * scale.X, primaries.M01 * scale.Y, primaries.M02 * scale.Z,
            primaries.M10 * scale.X, primaries.M11 * scale.Y, primaries.M12 * scale.Z,
            primaries.M20 * scale.X, primaries.M21 * scale.Y, primaries.M22 * scale.Z);

        var adapt = CreateBradfordAdaptation(whiteXyz, WhitePointD50Xyz);
        return Concat(adapt, rgbToXyzNative);
    }
}

/// <summary>
/// Parameters defining an analytical electro-optical transfer function (EOTF)
/// and its inverse opto-electronic transfer function (OETF).
/// </summary>
/// <remarks>
/// For piecewise parametric functions (ICC para / IEC 61966-2-1 / BT.709):
///   y = c * x + f            for |x| &lt; d
///   y = (a * |x| + b)^g + e  for |x| &gt;= d
/// Signed inputs are evaluated symmetrically (`sign(x) * f(|x|)`) so extended
/// linear / scRGB wide-gamut values survive round-trips without clipping.
/// </remarks>
public readonly record struct ColorTransferParameters(
    ColorTransferFunction Kind,
    float G,
    float A,
    float B,
    float C,
    float D,
    float E,
    float F,
    float PaperWhiteNits = HdrDisplayMetadata.DefaultPaperWhiteNits,
    float PeakLuminanceNits = HdrDisplayMetadata.DefaultHdrPeakNits,
    float HlgSystemGamma = 1.2f)
{
    private const float PqM1 = 0.1593017578125f;       // 2610 / 16384
    private const float PqM2 = 78.84375f;              // 2523 / 4096 * 128
    private const float PqC1 = 0.8359375f;             // 3424 / 4096
    private const float PqC2 = 18.8515625f;            // 2413 / 4096 * 32
    private const float PqC3 = 18.6875f;               // 2392 / 4096 * 32
    private const float PqPeakNits = 10000f;

    private const float HlgA = 0.17883277f;
    private const float HlgB = 0.28466892f;
    private const float HlgC = 0.55991073f;

    public static readonly ColorTransferParameters Linear = new(
        ColorTransferFunction.Linear, 1f, 1f, 0f, 0f, 0f, 0f, 0f);

    public static readonly ColorTransferParameters Srgb = new(
        ColorTransferFunction.Srgb,
        2.4f,
        1f / 1.055f,
        0.055f / 1.055f,
        1f / 12.92f,
        0.04045f,
        0f,
        0f);

    public static readonly ColorTransferParameters Bt709 = new(
        ColorTransferFunction.Bt709,
        1f / 0.45f,
        1f / 1.09929682680944f,
        0.09929682680944f / 1.09929682680944f,
        1f / 4.5f,
        0.0812428582986315f,
        0f,
        0f);

    public static readonly ColorTransferParameters Gamma22 = new(
        ColorTransferFunction.Gamma22, 2.2f, 1f, 0f, 0f, 0f, 0f, 0f);

    public static readonly ColorTransferParameters Gamma24 = new(
        ColorTransferFunction.Gamma24, 2.4f, 1f, 0f, 0f, 0f, 0f, 0f);

    public static readonly ColorTransferParameters Gamma26 = new(
        ColorTransferFunction.Gamma26, 2.6f, 1f, 0f, 0f, 0f, 0f, 0f);

    public static readonly ColorTransferParameters AdobeRgb = new(
        ColorTransferFunction.Parametric, 563f / 256f, 1f, 0f, 0f, 0f, 0f, 0f);

    public static readonly ColorTransferParameters ProPhotoRgb = new(
        ColorTransferFunction.Parametric, 1.8f, 1f, 0f, 1f / 16f, 16f / 512f, 0f, 0f);

    public static readonly ColorTransferParameters Pq = new(
        ColorTransferFunction.Pq, 0f, 0f, 0f, 0f, 0f, 0f, 0f,
        PaperWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits,
        PeakLuminanceNits: PqPeakNits);

    public static readonly ColorTransferParameters Hlg = new(
        ColorTransferFunction.Hlg, 0f, 0f, 0f, 0f, 0f, 0f, 0f,
        PaperWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits,
        PeakLuminanceNits: 1000f,
        HlgSystemGamma: 1.2f);

    public static ColorTransferParameters CreateParametric(
        float g,
        float a,
        float b,
        float c,
        float d,
        float e = 0f,
        float f = 0f) => new(
            ColorTransferFunction.Parametric,
            g,
            a,
            b,
            c,
            d,
            e,
            f);

    public static ColorTransferParameters CreatePq(
        float paperWhiteNits = HdrDisplayMetadata.DefaultPaperWhiteNits) => new(
            ColorTransferFunction.Pq,
            0f,
            0f,
            0f,
            0f,
            0f,
            0f,
            0f,
            PaperWhiteNits: MathF.Max(paperWhiteNits, 1f),
            PeakLuminanceNits: PqPeakNits);

    public static ColorTransferParameters CreateHlg(
        float peakLuminanceNits = 1000f,
        float paperWhiteNits = HdrDisplayMetadata.DefaultPaperWhiteNits,
        float systemGamma = 1.2f) => new(
            ColorTransferFunction.Hlg,
            0f,
            0f,
            0f,
            0f,
            0f,
            0f,
            0f,
            PaperWhiteNits: MathF.Max(paperWhiteNits, 1f),
            PeakLuminanceNits: MathF.Max(peakLuminanceNits, 100f),
            HlgSystemGamma: Math.Clamp(systemGamma, 0.5f, 2.5f));

    public bool IsLinear => Kind == ColorTransferFunction.Linear;

    /// <summary>
    /// Evaluates the scalar EOTF (encoded -> scene-referred linear, normalized so 1.0 = paper white).
    /// </summary>
    public float ToLinear(float value)
    {
        if (!float.IsFinite(value))
        {
            return 0f;
        }

        return Kind switch
        {
            ColorTransferFunction.Linear => value,
            ColorTransferFunction.Srgb => SrgbToLinear(value),
            ColorTransferFunction.Bt709 => Bt709ToLinear(value),
            ColorTransferFunction.Gamma22 => SignedPow(value, 2.2f),
            ColorTransferFunction.Gamma24 => SignedPow(value, 2.4f),
            ColorTransferFunction.Gamma26 => SignedPow(value, 2.6f),
            ColorTransferFunction.Pq => PqToLinearNits(value) / MathF.Max(PaperWhiteNits, 1f),
            ColorTransferFunction.Hlg => HlgInverseOetf(value) * (PeakLuminanceNits / MathF.Max(PaperWhiteNits, 1f)),
            ColorTransferFunction.Parametric => EvalParametricToLinear(value),
            _ => value
        };
    }

    /// <summary>
    /// Evaluates the vector EOTF (encoded RGB -> scene-referred linear RGB).
    /// Handles coupled luminance OOTF for ITU-R BT.2100 HLG accurately.
    /// </summary>
    public Vector3 ToLinearRgb(Vector3 encoded)
    {
        if (Kind == ColorTransferFunction.Hlg)
        {
            var e = new Vector3(
                HlgInverseOetf(encoded.X),
                HlgInverseOetf(encoded.Y),
                HlgInverseOetf(encoded.Z));
            // ITU-R BT.2100 HLG OOTF: L = Lw * Y_s^(gamma - 1) * E
            float ys = MathF.Max(0.2627002f * e.X + 0.6779981f * e.Y + 0.0593017f * e.Z, 0f);
            float gamma = ComputeHlgSystemGamma(PeakLuminanceNits, HlgSystemGamma);
            float ootfGain = ys > 0f ? MathF.Pow(ys, gamma - 1f) : 0f;
            float scale = (PeakLuminanceNits / MathF.Max(PaperWhiteNits, 1f)) * ootfGain;
            return e * scale;
        }

        return new Vector3(
            ToLinear(encoded.X),
            ToLinear(encoded.Y),
            ToLinear(encoded.Z));
    }

    /// <summary>
    /// Evaluates the scalar OETF (scene-referred linear -> encoded).
    /// </summary>
    public float FromLinear(float linear)
    {
        if (!float.IsFinite(linear))
        {
            return 0f;
        }

        return Kind switch
        {
            ColorTransferFunction.Linear => linear,
            ColorTransferFunction.Srgb => LinearToSrgb(linear),
            ColorTransferFunction.Bt709 => LinearToBt709(linear),
            ColorTransferFunction.Gamma22 => SignedPow(linear, 1f / 2.2f),
            ColorTransferFunction.Gamma24 => SignedPow(linear, 1f / 2.4f),
            ColorTransferFunction.Gamma26 => SignedPow(linear, 1f / 2.6f),
            ColorTransferFunction.Pq => LinearNitsToPq(linear * MathF.Max(PaperWhiteNits, 1f)),
            ColorTransferFunction.Hlg => HlgOetf(linear * (MathF.Max(PaperWhiteNits, 1f) / MathF.Max(PeakLuminanceNits, 1f))),
            ColorTransferFunction.Parametric => EvalParametricFromLinear(linear),
            _ => linear
        };
    }

    /// <summary>
    /// Evaluates the vector OETF (scene-referred linear RGB -> encoded RGB).
    /// Handles coupled inverse OOTF for ITU-R BT.2100 HLG accurately.
    /// </summary>
    public Vector3 FromLinearRgb(Vector3 linear)
    {
        if (Kind == ColorTransferFunction.Hlg)
        {
            float peak = MathF.Max(PeakLuminanceNits, 1f);
            float white = MathF.Max(PaperWhiteNits, 1f);
            var norm = Vector3.Max(linear * (white / peak), Vector3.Zero);
            float yd = 0.2627002f * norm.X + 0.6779981f * norm.Y + 0.0593017f * norm.Z;
            float gamma = ComputeHlgSystemGamma(peak, HlgSystemGamma);
            float invOotfGain = yd > 1e-12f ? MathF.Pow(yd, (1f - gamma) / gamma) : 0f;
            var e = norm * invOotfGain;
            return new Vector3(HlgOetf(e.X), HlgOetf(e.Y), HlgOetf(e.Z));
        }

        return new Vector3(
            FromLinear(linear.X),
            FromLinear(linear.Y),
            FromLinear(linear.Z));
    }

    public static float SrgbToLinear(float c)
    {
        float abs = MathF.Abs(c);
        float res = abs <= 0.04045f
            ? abs / 12.92f
            : MathF.Pow((abs + 0.055f) / 1.055f, 2.4f);
        return MathF.CopySign(res, c);
    }

    public static float LinearToSrgb(float c)
    {
        float abs = MathF.Abs(c);
        float res = abs <= 0.0031308f
            ? abs * 12.92f
            : 1.055f * MathF.Pow(abs, 1f / 2.4f) - 0.055f;
        return MathF.CopySign(res, c);
    }

    public static float Bt709ToLinear(float c)
    {
        float abs = MathF.Abs(c);
        float res = abs < 0.0812428582986315f
            ? abs / 4.5f
            : MathF.Pow((abs + 0.09929682680944f) / 1.09929682680944f, 1f / 0.45f);
        return MathF.CopySign(res, c);
    }

    public static float LinearToBt709(float c)
    {
        float abs = MathF.Abs(c);
        float res = abs < 0.018053968510807f
            ? abs * 4.5f
            : 1.09929682680944f * MathF.Pow(abs, 0.45f) - 0.09929682680944f;
        return MathF.CopySign(res, c);
    }

    public static float PqToLinearNits(float pq)
    {
        float v = Math.Clamp(pq, 0f, 1f);
        if (v <= 0f)
        {
            return 0f;
        }
        float vp = MathF.Pow(v, 1f / PqM2);
        float num = MathF.Max(vp - PqC1, 0f);
        float den = MathF.Max(PqC2 - PqC3 * vp, 1e-6f);
        return MathF.Pow(num / den, 1f / PqM1) * PqPeakNits;
    }

    public static float LinearNitsToPq(float nits)
    {
        float y = Math.Clamp(nits / PqPeakNits, 0f, 1f);
        if (y <= 0f)
        {
            return 0f;
        }
        float ym1 = MathF.Pow(y, PqM1);
        float num = PqC1 + PqC2 * ym1;
        float den = 1f + PqC3 * ym1;
        return MathF.Pow(num / den, PqM2);
    }

    public static float HlgInverseOetf(float ePrime)
    {
        float v = MathF.Max(ePrime, 0f);
        if (v <= 0.5f)
        {
            return (v * v) / 3f;
        }
        return (MathF.Exp((v - HlgC) / HlgA) + HlgB) / 12f;
    }

    public static float HlgOetf(float e)
    {
        float v = MathF.Max(e, 0f);
        if (v <= 1f / 12f)
        {
            return MathF.Sqrt(3f * v);
        }
        return HlgA * MathF.Log(12f * v - HlgB) + HlgC;
    }

    public static float ComputeHlgSystemGamma(float peakLuminanceNits, float baseGamma = 1.2f)
    {
        float peak = MathF.Max(peakLuminanceNits, 100f);
        if (MathF.Abs(peak - 1000f) < 1e-3f)
        {
            return baseGamma;
        }
        return MathF.Max(1.0f, baseGamma + 0.42f * MathF.Log10(peak / 1000f));
    }

    private float EvalParametricToLinear(float x)
    {
        float abs = MathF.Abs(x);
        float res;
        if (abs < D)
        {
            res = C * abs + F;
        }
        else
        {
            float baseVal = MathF.Max(A * abs + B, 0f);
            res = MathF.Pow(baseVal, G) + E;
        }
        return MathF.CopySign(res, x);
    }

    private float EvalParametricFromLinear(float y)
    {
        float abs = MathF.Abs(y);
        float linearThreshold = C * D + F;
        float res;
        if (D > 0f && C > 0f && abs < linearThreshold)
        {
            res = (abs - F) / C;
        }
        else if (MathF.Abs(A) > 1e-8f && MathF.Abs(G) > 1e-8f)
        {
            float shifted = MathF.Max(abs - E, 0f);
            res = (MathF.Pow(shifted, 1f / G) - B) / A;
        }
        else
        {
            res = abs;
        }
        return MathF.CopySign(MathF.Max(res, 0f), y);
    }

    private static float SignedPow(float x, float exponent)
    {
        float abs = MathF.Abs(x);
        return abs == 0f ? 0f : MathF.CopySign(MathF.Pow(abs, exponent), x);
    }
}

/// <summary>
/// Display and mastering luminance metadata for HDR, EDR (Apple XDR), and OLED output.
/// </summary>
public readonly record struct HdrDisplayMetadata(
    float PaperWhiteNits = HdrDisplayMetadata.DefaultPaperWhiteNits,
    float MaxLuminanceNits = HdrDisplayMetadata.DefaultSdrPeakNits,
    float MinLuminanceNits = 0.005f,
    float MaxContentLightLevelNits = 0f,
    float MaxFrameAverageLightLevelNits = 0f,
    float OutputReferenceWhiteNits = HdrDisplayMetadata.DefaultPaperWhiteNits)
{
    /// <summary>ITU-R BT.2408 reference HDR graphics diffuse white (203 cd/m²).</summary>
    public const float DefaultPaperWhiteNits = 203f;

    /// <summary>Windows DXGI scRGB reference SDR white (80 cd/m² at linear 1.0).</summary>
    public const float WindowsScRgbReferenceWhiteNits = 80f;

    /// <summary>Standard SDR display luminance.</summary>
    public const float DefaultSdrPeakNits = 203f;

    /// <summary>Typical HDR10 / OLED mastering peak luminance.</summary>
    public const float DefaultHdrPeakNits = 1000f;

    /// <summary>Apple Liquid Retina XDR / Pro Display XDR peak luminance.</summary>
    public const float AppleXdrPeakNits = 1600f;

    /// <summary>Standard SDR display metadata (1.0x headroom).</summary>
    public static readonly HdrDisplayMetadata Sdr = new(
        PaperWhiteNits: DefaultPaperWhiteNits,
        MaxLuminanceNits: DefaultPaperWhiteNits,
        MinLuminanceNits: 0.05f,
        OutputReferenceWhiteNits: DefaultPaperWhiteNits);

    /// <summary>Modern OLED HDR10 display metadata (1000 nits peak, true black 0.0005 nits).</summary>
    public static readonly HdrDisplayMetadata OledHdr1000 = new(
        PaperWhiteNits: DefaultPaperWhiteNits,
        MaxLuminanceNits: DefaultHdrPeakNits,
        MinLuminanceNits: 0.0005f,
        MaxContentLightLevelNits: DefaultHdrPeakNits,
        MaxFrameAverageLightLevelNits: 400f,
        OutputReferenceWhiteNits: DefaultPaperWhiteNits);

    /// <summary>Apple XDR display metadata (1600 nits peak, EDR 1.0 = reference white).</summary>
    public static readonly HdrDisplayMetadata AppleXdr = new(
        PaperWhiteNits: DefaultPaperWhiteNits,
        MaxLuminanceNits: AppleXdrPeakNits,
        MinLuminanceNits: 0.001f,
        MaxContentLightLevelNits: AppleXdrPeakNits,
        MaxFrameAverageLightLevelNits: 1000f,
        OutputReferenceWhiteNits: DefaultPaperWhiteNits);

    /// <summary>Windows DXGI scRGB FP16 metadata (1.0 = 80 nits, paper white scaled by PaperWhiteNits / 80).</summary>
    public static readonly HdrDisplayMetadata WindowsScRgb = new(
        PaperWhiteNits: DefaultPaperWhiteNits,
        MaxLuminanceNits: DefaultHdrPeakNits,
        MinLuminanceNits: 0.005f,
        MaxContentLightLevelNits: DefaultHdrPeakNits,
        MaxFrameAverageLightLevelNits: 400f,
        OutputReferenceWhiteNits: WindowsScRgbReferenceWhiteNits);

    /// <summary>
    /// Ratio of display peak luminance to SDR paper white (1.0 for SDR, ~5x–8x for OLED/XDR).
    /// </summary>
    public float EdrHeadroom =>
        MathF.Max(1f, MaxLuminanceNits / MathF.Max(PaperWhiteNits, 1f));

    /// <summary>
    /// Linear output scale applied when encoding normalized working-space linear values
    /// (where 1.0 = PaperWhiteNits) to a linear FP16 swapchain (where 1.0 = OutputReferenceWhiteNits).
    /// For Apple EDR / WebGPU extended this is 1.0; for Windows scRGB it is PaperWhiteNits / 80.0.
    /// </summary>
    public float LinearOutputScale =>
        OutputReferenceWhiteNits > 0f
            ? MathF.Max(PaperWhiteNits, 1f) / OutputReferenceWhiteNits
            : 1f;

    public bool IsHdr => EdrHeadroom > 1.01f;

    public HdrDisplayMetadata Sanitize()
    {
        float paperWhite = float.IsFinite(PaperWhiteNits) ? Math.Clamp(PaperWhiteNits, 40f, 1000f) : DefaultPaperWhiteNits;
        float maxLum = float.IsFinite(MaxLuminanceNits) ? Math.Clamp(MaxLuminanceNits, paperWhite, 10000f) : MathF.Max(paperWhite, DefaultSdrPeakNits);
        float minLum = float.IsFinite(MinLuminanceNits) ? Math.Clamp(MinLuminanceNits, 0f, 10f) : 0.005f;
        float maxCll = float.IsFinite(MaxContentLightLevelNits) && MaxContentLightLevelNits > 0f
            ? Math.Clamp(MaxContentLightLevelNits, paperWhite, 10000f)
            : 0f;
        float maxFall = float.IsFinite(MaxFrameAverageLightLevelNits) && MaxFrameAverageLightLevelNits > 0f
            ? Math.Clamp(MaxFrameAverageLightLevelNits, 0f, 10000f)
            : 0f;
        float refWhite = float.IsFinite(OutputReferenceWhiteNits) && OutputReferenceWhiteNits > 0f
            ? Math.Clamp(OutputReferenceWhiteNits, 10f, 1000f)
            : paperWhite;

        return new HdrDisplayMetadata(paperWhite, maxLum, minLum, maxCll, maxFall, refWhite);
    }
}

/// <summary>
/// Immutable color-space descriptor unifying gamut primaries (CIE XYZ D50 matrix),
/// electro-optical transfer function, luminance reference, and optional ICC profile
/// across ProGPU.Backend, ProGPU.Scene, ProGPU.Media, ProGPU.Media.Editing, Win2D, and SkiaSharp.
/// </summary>
public sealed class ProGpuColorSpace : IEquatable<ProGpuColorSpace>
{
    public static readonly ProGpuColorSpace Srgb = new(
        "sRGB",
        ColorGamut.Srgb,
        ColorTransferParameters.Srgb,
        ColorMatrix3x3.SrgbToXyzD50,
        ColorMatrix3x3.XyzD50ToSrgb,
        isExtendedRange: false,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    public static readonly ProGpuColorSpace Bt709 = new(
        "BT.709",
        ColorGamut.Srgb,
        ColorTransferParameters.Bt709,
        ColorMatrix3x3.SrgbToXyzD50,
        ColorMatrix3x3.XyzD50ToSrgb,
        isExtendedRange: false,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    public static readonly ProGpuColorSpace LinearSrgb = new(
        "Linear sRGB",
        ColorGamut.Srgb,
        ColorTransferParameters.Linear,
        ColorMatrix3x3.SrgbToXyzD50,
        ColorMatrix3x3.XyzD50ToSrgb,
        isExtendedRange: true,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    /// <summary>
    /// Windows DXGI scRGB extended linear sRGB (1.0 = 80 nits, negative values encode wide gamut).
    /// </summary>
    public static readonly ProGpuColorSpace ScRgbLinear = new(
        "scRGB Linear",
        ColorGamut.Srgb,
        ColorTransferParameters.Linear,
        ColorMatrix3x3.SrgbToXyzD50,
        ColorMatrix3x3.XyzD50ToSrgb,
        isExtendedRange: true,
        referenceWhiteNits: HdrDisplayMetadata.WindowsScRgbReferenceWhiteNits);

    public static readonly ProGpuColorSpace DisplayP3 = new(
        "Display P3",
        ColorGamut.DisplayP3,
        ColorTransferParameters.Srgb,
        ColorMatrix3x3.DisplayP3ToXyzD50,
        ColorMatrix3x3.XyzD50ToDisplayP3,
        isExtendedRange: false,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    /// <summary>
    /// Extended linear Display P3 (Apple XDR / CoreAnimation EDR linear working &amp; output space).
    /// </summary>
    public static readonly ProGpuColorSpace LinearDisplayP3 = new(
        "Linear Display P3",
        ColorGamut.DisplayP3,
        ColorTransferParameters.Linear,
        ColorMatrix3x3.DisplayP3ToXyzD50,
        ColorMatrix3x3.XyzD50ToDisplayP3,
        isExtendedRange: true,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    public static readonly ProGpuColorSpace Rec2020 = new(
        "Rec.2020",
        ColorGamut.Rec2020,
        ColorTransferParameters.Bt709,
        ColorMatrix3x3.Rec2020ToXyzD50,
        ColorMatrix3x3.XyzD50ToRec2020,
        isExtendedRange: false,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    public static readonly ProGpuColorSpace LinearRec2020 = new(
        "Linear Rec.2020",
        ColorGamut.Rec2020,
        ColorTransferParameters.Linear,
        ColorMatrix3x3.Rec2020ToXyzD50,
        ColorMatrix3x3.XyzD50ToRec2020,
        isExtendedRange: true,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    /// <summary>HDR10 ST.2084 PQ with Rec.2020 primaries.</summary>
    public static readonly ProGpuColorSpace Hdr10PqRec2020 = new(
        "HDR10 PQ Rec.2020",
        ColorGamut.Rec2020,
        ColorTransferParameters.Pq,
        ColorMatrix3x3.Rec2020ToXyzD50,
        ColorMatrix3x3.XyzD50ToRec2020,
        isExtendedRange: true,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    /// <summary>ITU-R BT.2100 HLG with Rec.2020 primaries.</summary>
    public static readonly ProGpuColorSpace HlgRec2020 = new(
        "HLG Rec.2020",
        ColorGamut.Rec2020,
        ColorTransferParameters.Hlg,
        ColorMatrix3x3.Rec2020ToXyzD50,
        ColorMatrix3x3.XyzD50ToRec2020,
        isExtendedRange: true,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    public static readonly ProGpuColorSpace AdobeRgb = new(
        "Adobe RGB (1998)",
        ColorGamut.AdobeRgb,
        ColorTransferParameters.AdobeRgb,
        ColorMatrix3x3.AdobeRgbToXyzD50,
        ColorMatrix3x3.XyzD50ToAdobeRgb,
        isExtendedRange: false,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    public static readonly ProGpuColorSpace LinearAdobeRgb = new(
        "Linear Adobe RGB (1998)",
        ColorGamut.AdobeRgb,
        ColorTransferParameters.Linear,
        ColorMatrix3x3.AdobeRgbToXyzD50,
        ColorMatrix3x3.XyzD50ToAdobeRgb,
        isExtendedRange: true,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    public static readonly ProGpuColorSpace ProPhotoRgb = new(
        "ProPhoto RGB",
        ColorGamut.ProPhotoRgb,
        ColorTransferParameters.ProPhotoRgb,
        ColorMatrix3x3.ProPhotoRgbToXyzD50,
        ColorMatrix3x3.XyzD50ToProPhotoRgb,
        isExtendedRange: false,
        referenceWhiteNits: HdrDisplayMetadata.DefaultPaperWhiteNits);

    public string Name { get; }
    public ColorGamut Gamut { get; }
    public ColorTransferParameters Transfer { get; }
    public ColorMatrix3x3 RgbToXyzD50 { get; }
    public ColorMatrix3x3 XyzD50ToRgb { get; }
    public bool IsExtendedRange { get; }
    public float ReferenceWhiteNits { get; }
    public IccColorProfile? IccProfile { get; }

    public bool IsLinear => Transfer.IsLinear;
    public bool IsHdr => Transfer.Kind is ColorTransferFunction.Pq or ColorTransferFunction.Hlg || IsExtendedRange;
    public bool IsWideGamut => Gamut is ColorGamut.DisplayP3 or ColorGamut.Rec2020 or ColorGamut.AdobeRgb or ColorGamut.ProPhotoRgb or ColorGamut.Custom;

    /// <summary>
    /// Linear luminance weights (Y row of D65-adapted RGB->XYZ) for this color space's primaries.
    /// </summary>
    public Vector3 LuminanceWeights { get; }

    private ProGpuColorSpace(
        string name,
        ColorGamut gamut,
        ColorTransferParameters transfer,
        ColorMatrix3x3 rgbToXyzD50,
        ColorMatrix3x3 xyzD50ToRgb,
        bool isExtendedRange,
        float referenceWhiteNits,
        IccColorProfile? iccProfile = null)
    {
        Name = name;
        Gamut = gamut;
        Transfer = transfer;
        RgbToXyzD50 = rgbToXyzD50;
        XyzD50ToRgb = xyzD50ToRgb;
        IsExtendedRange = isExtendedRange;
        ReferenceWhiteNits = referenceWhiteNits;
        IccProfile = iccProfile;
        LuminanceWeights = ComputeLuminanceWeights(gamut, rgbToXyzD50);
    }

    /// <summary>
    /// Creates a custom RGB color space from an explicit RGB-to-XYZ D50 matrix and transfer parameters.
    /// </summary>
    public static ProGpuColorSpace CreateRgb(
        ColorTransferParameters transfer,
        ColorMatrix3x3 rgbToXyzD50,
        string? name = null,
        bool isExtendedRange = false,
        float referenceWhiteNits = HdrDisplayMetadata.DefaultPaperWhiteNits,
        IccColorProfile? iccProfile = null)
    {
        if (!rgbToXyzD50.IsFinite || !rgbToXyzD50.TryInvert(out var xyzToRgb))
        {
            throw new ArgumentException("RGB-to-XYZ D50 matrix must be finite and invertible.", nameof(rgbToXyzD50));
        }

        ColorGamut gamut = ClassifyGamut(rgbToXyzD50);
        if (iccProfile is null &&
            MathF.Abs(referenceWhiteNits - HdrDisplayMetadata.DefaultPaperWhiteNits) < 0.01f)
        {
            if (gamut == ColorGamut.Srgb && transfer == ColorTransferParameters.Srgb && !isExtendedRange)
            {
                return Srgb;
            }
            if (gamut == ColorGamut.Srgb && transfer.IsLinear)
            {
                return LinearSrgb;
            }
            if (gamut == ColorGamut.DisplayP3 && transfer == ColorTransferParameters.Srgb && !isExtendedRange)
            {
                return DisplayP3;
            }
            if (gamut == ColorGamut.DisplayP3 && transfer.IsLinear)
            {
                return LinearDisplayP3;
            }
            if (gamut == ColorGamut.Rec2020 && transfer.IsLinear)
            {
                return LinearRec2020;
            }
            if (gamut == ColorGamut.Rec2020 && transfer.Kind == ColorTransferFunction.Pq)
            {
                return Hdr10PqRec2020;
            }
            if (gamut == ColorGamut.Rec2020 && transfer.Kind == ColorTransferFunction.Hlg)
            {
                return HlgRec2020;
            }
        }

        return new ProGpuColorSpace(
            string.IsNullOrWhiteSpace(name) ? $"{gamut} ({transfer.Kind})" : name,
            gamut,
            transfer,
            rgbToXyzD50,
            xyzToRgb,
            isExtendedRange || transfer.IsLinear || transfer.Kind is ColorTransferFunction.Pq or ColorTransferFunction.Hlg,
            referenceWhiteNits,
            iccProfile);
    }

    /// <summary>
    /// Creates a color space from ITU-T H.273 / CICP primaries and transfer characteristic codes.
    /// </summary>
    public static ProGpuColorSpace? FromCicp(byte colorPrimaries, byte transferCharacteristics)
    {
        ColorMatrix3x3? matrix = colorPrimaries switch
        {
            1 => ColorMatrix3x3.SrgbToXyzD50,      // BT.709 / sRGB
            9 => ColorMatrix3x3.Rec2020ToXyzD50,   // BT.2020 / BT.2100
            12 => ColorMatrix3x3.DisplayP3ToXyzD50, // Display P3 (SMPTE EG 432-1)
            11 => ColorMatrix3x3.CreateRgbToXyzD50(0.68, 0.32, 0.265, 0.69, 0.15, 0.06, 0.314, 0.351), // DCI-P3 (SMPTE RP 431-2)
            5 => ColorMatrix3x3.CreateRgbToXyzD50(0.64, 0.33, 0.29, 0.60, 0.15, 0.06, 0.3127, 0.3290), // BT.470BG / EBU
            6 or 7 => ColorMatrix3x3.CreateRgbToXyzD50(0.63, 0.34, 0.31, 0.595, 0.155, 0.07, 0.3127, 0.3290), // SMPTE 170M / BT.601
            _ => null
        };

        if (matrix is null)
        {
            return null;
        }

        ColorTransferParameters? transfer = transferCharacteristics switch
        {
            1 or 6 or 14 or 15 => ColorTransferParameters.Bt709,
            4 => ColorTransferParameters.Gamma22,
            8 => ColorTransferParameters.Linear,
            13 => ColorTransferParameters.Srgb,
            16 => ColorTransferParameters.Pq,
            17 => ColorTransferParameters.Gamma26,
            18 => ColorTransferParameters.Hlg,
            _ => null
        };

        if (transfer is null)
        {
            return null;
        }

        return CreateRgb(transfer.Value, matrix.Value);
    }

    /// <summary>
    /// Creates a <see cref="ProGpuColorSpace"/> from an <see cref="IccColorProfile"/>.
    /// </summary>
    public static ProGpuColorSpace? FromIccProfile(IccColorProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.ToColorSpace();
    }

    /// <summary>
    /// Returns the linear-light variant of this color space (preserving primaries and gamut).
    /// </summary>
    public ProGpuColorSpace ToLinearSpace()
    {
        if (IsLinear && IccProfile is null &&
            MathF.Abs(ReferenceWhiteNits - HdrDisplayMetadata.DefaultPaperWhiteNits) < 0.01f)
        {
            return this;
        }

        return Gamut switch
        {
            ColorGamut.Srgb => LinearSrgb,
            ColorGamut.DisplayP3 => LinearDisplayP3,
            ColorGamut.Rec2020 => LinearRec2020,
            ColorGamut.AdobeRgb => LinearAdobeRgb,
            _ => CreateRgb(ColorTransferParameters.Linear, RgbToXyzD50, $"Linear {Name}", isExtendedRange: true)
        };
    }

    /// <summary>
    /// Returns a color space with the same gamut primaries as this instance and the specified transfer function.
    /// </summary>
    public ProGpuColorSpace WithTransfer(ColorTransferParameters transfer)
    {
        if (Transfer.Equals(transfer) && IccProfile is null)
        {
            return this;
        }

        if (transfer.Kind == ColorTransferFunction.Linear)
        {
            return ToLinearSpace();
        }

        if (transfer.Kind == ColorTransferFunction.Srgb)
        {
            return Gamut switch
            {
                ColorGamut.Srgb => Srgb,
                ColorGamut.DisplayP3 => DisplayP3,
                ColorGamut.Rec2020 => Rec2020,
                _ => CreateRgb(transfer, RgbToXyzD50, $"{Name} (sRGB TRC)", isExtendedRange: false)
            };
        }

        if (transfer.Kind == ColorTransferFunction.Pq && Gamut == ColorGamut.Rec2020)
        {
            return Hdr10PqRec2020;
        }

        if (transfer.Kind == ColorTransferFunction.Hlg && Gamut == ColorGamut.Rec2020)
        {
            return HlgRec2020;
        }

        return CreateRgb(transfer, RgbToXyzD50, $"{Name} ({transfer.Kind})", isExtendedRange: transfer.IsLinear);
    }

    /// <summary>
    /// Computes the exact linear-light 3x3 gamut conversion matrix from this color space's
    /// primaries to <paramref name="destination"/>'s primaries through CIE XYZ D50.
    /// </summary>
    public ColorMatrix3x3 GetLinearGamutMatrixTo(ProGpuColorSpace destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (ReferenceEquals(this, destination) ||
            (Gamut != ColorGamut.Custom && Gamut == destination.Gamut) ||
            RgbToXyzD50.IsCloseTo(destination.RgbToXyzD50, 1e-5f))
        {
            return ColorMatrix3x3.Identity;
        }

        var m = ColorMatrix3x3.Concat(destination.XyzD50ToRgb, RgbToXyzD50);
        return m.IsApproximatelyIdentity(1e-5f) ? ColorMatrix3x3.Identity : m;
    }

    /// <summary>
    /// Converts a straight RGB triplet from this color space to <paramref name="destination"/>.
    /// </summary>
    public Vector3 ConvertRgbTo(Vector3 rgb, ProGpuColorSpace destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (Equals(destination))
        {
            return rgb;
        }

        if (IccProfile is { RequiresLutEvaluation: true } || destination.IccProfile is { RequiresLutEvaluation: true })
        {
            var srcProfile = IccProfile ?? IccColorProfile.CreateFromColorSpace(this);
            var dstProfile = destination.IccProfile ?? IccColorProfile.CreateFromColorSpace(destination);
            var transform = IccColorTransform.Create(srcProfile, dstProfile);
            return transform.TransformRgb(rgb);
        }

        Vector3 linear = Transfer.ToLinearRgb(rgb);
        if (MathF.Abs(ReferenceWhiteNits - destination.ReferenceWhiteNits) > 0.01f)
        {
            linear *= ReferenceWhiteNits / MathF.Max(destination.ReferenceWhiteNits, 1f);
        }

        var gamutMatrix = GetLinearGamutMatrixTo(destination);
        if (!gamutMatrix.IsApproximatelyIdentity())
        {
            linear = gamutMatrix.Transform(linear);
        }

        return destination.Transfer.FromLinearRgb(linear);
    }

    /// <summary>
    /// Converts an RGBA color (straight or premultiplied) from this color space to <paramref name="destination"/>.
    /// </summary>
    public Vector4 ConvertRgbaTo(Vector4 rgba, ProGpuColorSpace destination, bool premultiplied = false)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (Equals(destination))
        {
            return rgba;
        }

        float alpha = rgba.W;
        if (premultiplied)
        {
            if (alpha <= 1e-6f)
            {
                return new Vector4(0f, 0f, 0f, MathF.Max(alpha, 0f));
            }
            var straight = new Vector3(rgba.X / alpha, rgba.Y / alpha, rgba.Z / alpha);
            var converted = ConvertRgbTo(straight, destination);
            return new Vector4(converted * alpha, alpha);
        }

        var rgb = ConvertRgbTo(new Vector3(rgba.X, rgba.Y, rgba.Z), destination);
        return new Vector4(rgb, alpha);
    }

    public static ColorGamut ClassifyGamut(in ColorMatrix3x3 rgbToXyzD50)
    {
        const float tol = 0.005f;
        if (rgbToXyzD50.IsCloseTo(ColorMatrix3x3.SrgbToXyzD50, tol)) return ColorGamut.Srgb;
        if (rgbToXyzD50.IsCloseTo(ColorMatrix3x3.DisplayP3ToXyzD50, tol)) return ColorGamut.DisplayP3;
        if (rgbToXyzD50.IsCloseTo(ColorMatrix3x3.Rec2020ToXyzD50, tol)) return ColorGamut.Rec2020;
        if (rgbToXyzD50.IsCloseTo(ColorMatrix3x3.AdobeRgbToXyzD50, tol)) return ColorGamut.AdobeRgb;
        if (rgbToXyzD50.IsCloseTo(ColorMatrix3x3.ProPhotoRgbToXyzD50, tol)) return ColorGamut.ProPhotoRgb;
        if (rgbToXyzD50.IsApproximatelyIdentity(tol)) return ColorGamut.XyzD50;
        return ColorGamut.Custom;
    }

    private static Vector3 ComputeLuminanceWeights(ColorGamut gamut, in ColorMatrix3x3 rgbToXyzD50)
    {
        return gamut switch
        {
            ColorGamut.Srgb => new Vector3(0.2126390f, 0.7151687f, 0.0721923f),
            ColorGamut.DisplayP3 => new Vector3(0.2289746f, 0.6917385f, 0.0792869f),
            ColorGamut.Rec2020 => new Vector3(0.2627002f, 0.6779981f, 0.0593017f),
            ColorGamut.AdobeRgb => new Vector3(0.2973450f, 0.6273636f, 0.0752915f),
            _ => ComputeD65LuminanceFromD50(rgbToXyzD50)
        };
    }

    private static Vector3 ComputeD65LuminanceFromD50(in ColorMatrix3x3 rgbToXyzD50)
    {
        var d65 = ColorMatrix3x3.Concat(ColorMatrix3x3.BradfordD50ToD65, rgbToXyzD50);
        float sum = d65.M10 + d65.M11 + d65.M12;
        if (sum > 1e-5f)
        {
            return new Vector3(d65.M10 / sum, d65.M11 / sum, d65.M12 / sum);
        }
        return new Vector3(0.2126390f, 0.7151687f, 0.0721923f);
    }

    public bool Equals(ProGpuColorSpace? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        if (!ReferenceEquals(IccProfile, other.IccProfile))
        {
            if (IccProfile is null || other.IccProfile is null || !IccProfile.ContentEquals(other.IccProfile))
            {
                return false;
            }
        }
        return Gamut == other.Gamut &&
               Transfer == other.Transfer &&
               IsExtendedRange == other.IsExtendedRange &&
               MathF.Abs(ReferenceWhiteNits - other.ReferenceWhiteNits) < 1e-3f &&
               RgbToXyzD50.IsCloseTo(other.RgbToXyzD50, 1e-5f);
    }

    public override bool Equals(object? obj) => obj is ProGpuColorSpace other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Gamut);
        hash.Add(Transfer.Kind);
        hash.Add(MathF.Round(Transfer.G, 4));
        hash.Add(MathF.Round(ReferenceWhiteNits, 2));
        hash.Add(IsExtendedRange);
        hash.Add(MathF.Round(RgbToXyzD50.M00, 4));
        hash.Add(MathF.Round(RgbToXyzD50.M11, 4));
        hash.Add(MathF.Round(RgbToXyzD50.M22, 4));
        if (IccProfile is not null)
        {
            hash.Add(IccProfile.ContentHash);
        }
        return hash.ToHashCode();
    }

    public override string ToString() => Name;
}
