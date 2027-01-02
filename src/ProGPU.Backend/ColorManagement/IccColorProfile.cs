using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace ProGPU.Backend;

/// <summary>
/// ICC rendering intents per ICC.1:2010 Section 6.2.
/// </summary>
public enum IccRenderingIntent : uint
{
    Perceptual = 0,
    RelativeColorimetric = 1,
    Saturation = 2,
    AbsoluteColorimetric = 3
}

/// <summary>
/// ICC.1-2022 Coding-Independent Code Points (<c>cICP</c> tag, ITU-T H.273).
/// </summary>
public readonly record struct IccCicpTag(
    byte ColorPrimaries,
    byte TransferCharacteristics,
    byte MatrixCoefficients,
    bool FullRange);

/// <summary>
/// One-dimensional ICC tone reproduction curve supporting identity, pure gamma,
/// all five ICC parametric curve types (Types 0–4), and arbitrary sampled LUTs.
/// </summary>
public sealed class IccToneCurve
{
    public static readonly IccToneCurve Identity = new(ColorTransferParameters.Linear, null);

    public ColorTransferParameters? Parametric { get; }
    public float[]? SampledTable { get; }
    public bool IsIdentity => Parametric is { IsLinear: true } && SampledTable is null;
    public bool IsSampled => SampledTable is not null;

    internal IccToneCurve(ColorTransferParameters? parametric, float[]? sampledTable)
    {
        Parametric = parametric;
        SampledTable = sampledTable;
    }

    public static IccToneCurve FromParametric(ColorTransferParameters parameters) =>
        parameters.IsLinear ? Identity : new IccToneCurve(parameters, null);

    public static IccToneCurve FromSampledTable(float[] normalizedSamples)
    {
        ArgumentNullException.ThrowIfNull(normalizedSamples);
        if (normalizedSamples.Length == 0)
        {
            return Identity;
        }
        if (normalizedSamples.Length == 1)
        {
            return FromParametric(new ColorTransferParameters(
                ColorTransferFunction.Parametric, normalizedSamples[0], 1f, 0f, 0f, 0f, 0f, 0f));
        }
        var copy = new float[normalizedSamples.Length];
        Array.Copy(normalizedSamples, copy, normalizedSamples.Length);
        return new IccToneCurve(null, copy);
    }

    /// <summary>
    /// Evaluates the forward TRC (encoded -> linear).
    /// </summary>
    public float EvaluateForward(float x)
    {
        if (Parametric is { } p)
        {
            return p.ToLinear(x);
        }

        if (SampledTable is { Length: >= 2 } table)
        {
            float clamped = Math.Clamp(x, 0f, 1f);
            float scaled = clamped * (table.Length - 1);
            int idx = (int)scaled;
            if (idx >= table.Length - 1)
            {
                return table[^1];
            }
            float frac = scaled - idx;
            return table[idx] + (table[idx + 1] - table[idx]) * frac;
        }

        return x;
    }

    /// <summary>
    /// Evaluates the inverse TRC (linear -> encoded).
    /// </summary>
    public float EvaluateInverse(float y)
    {
        if (Parametric is { } p)
        {
            return p.FromLinear(y);
        }

        if (SampledTable is { Length: >= 2 } table)
        {
            float clamped = Math.Clamp(y, 0f, 1f);
            if (clamped <= table[0]) return 0f;
            if (clamped >= table[^1]) return 1f;

            // Binary search assuming monotonic non-decreasing TRC (standard ICC requirement).
            int lo = 0;
            int hi = table.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (table[mid] <= clamped)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            float v0 = table[lo];
            float v1 = table[hi];
            float span = v1 - v0;
            float frac = span > 1e-7f ? (clamped - v0) / span : 0f;
            return (lo + Math.Clamp(frac, 0f, 1f)) / (table.Length - 1);
        }

        return y;
    }

    public bool ValueEquals(IccToneCurve? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        if (Parametric != other.Parametric) return false;
        if (SampledTable is null && other.SampledTable is null) return true;
        if (SampledTable is null || other.SampledTable is null || SampledTable.Length != other.SampledTable.Length)
        {
            return false;
        }
        for (int i = 0; i < SampledTable.Length; i++)
        {
            if (MathF.Abs(SampledTable[i] - other.SampledTable[i]) > 1e-5f)
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// Parsed ICC multi-dimensional LUT pipeline (<c>mft1</c>, <c>mft2</c>, <c>mAB </c>, <c>mBA </c>).
/// </summary>
public sealed class IccLutPipeline
{
    internal enum LutKind
    {
        Mft,   // Matrix -> InputCurves -> CLUT -> OutputCurves
        Mab,   // A-Curves -> CLUT -> M-Curves -> Matrix3x4 -> B-Curves
        Mba    // B-Curves -> Matrix3x4 -> M-Curves -> CLUT -> A-Curves
    }

    internal LutKind Kind { get; }
    public int InputChannels { get; }
    public int OutputChannels { get; }
    internal ColorMatrix3x3? Matrix { get; }
    internal Vector3 MatrixOffset { get; }
    internal IccToneCurve[]? ACurves { get; }
    internal IccToneCurve[]? MCurves { get; }
    internal IccToneCurve[]? BCurves { get; }
    internal int[]? ClutGridPoints { get; }
    internal float[]? ClutValues { get; }

    internal IccLutPipeline(
        LutKind kind,
        int inputChannels,
        int outputChannels,
        ColorMatrix3x3? matrix,
        Vector3 matrixOffset,
        IccToneCurve[]? aCurves,
        IccToneCurve[]? mCurves,
        IccToneCurve[]? bCurves,
        int[]? clutGridPoints,
        float[]? clutValues)
    {
        Kind = kind;
        InputChannels = inputChannels;
        OutputChannels = outputChannels;
        Matrix = matrix;
        MatrixOffset = matrixOffset;
        ACurves = aCurves;
        MCurves = mCurves;
        BCurves = bCurves;
        ClutGridPoints = clutGridPoints;
        ClutValues = clutValues;
    }

    /// <summary>
    /// Evaluates this LUT pipeline for a 3-channel input vector in [0, 1].
    /// </summary>
    public Vector3 Evaluate3(Vector3 input)
    {
        Span<float> buf = stackalloc float[4];
        buf[0] = input.X;
        buf[1] = input.Y;
        buf[2] = input.Z;
        buf[3] = 0f;
        Evaluate(buf[..Math.Min(InputChannels, 4)], buf[..Math.Min(OutputChannels, 4)]);
        return new Vector3(buf[0], buf[1], buf[2]);
    }

    /// <summary>
    /// Evaluates this LUT pipeline for arbitrary 1–4 channel inputs into 1–4 channel outputs.
    /// </summary>
    public void Evaluate(ReadOnlySpan<float> input, Span<float> output)
    {
        Span<float> work = stackalloc float[4];
        int inCh = Math.Min(InputChannels, 4);
        int outCh = Math.Min(OutputChannels, 4);
        for (int i = 0; i < inCh; i++)
        {
            work[i] = i < input.Length ? input[i] : 0f;
        }

        switch (Kind)
        {
            case LutKind.Mft:
            {
                if (Matrix is { } mat && inCh == 3)
                {
                    var v = mat.Transform(new Vector3(work[0], work[1], work[2]));
                    work[0] = v.X;
                    work[1] = v.Y;
                    work[2] = v.Z;
                }
                ApplyCurves(ACurves, work, inCh);
                if (ClutValues is not null && ClutGridPoints is not null)
                {
                    EvaluateClut(work[..inCh], work[..outCh]);
                }
                ApplyCurves(BCurves, work, outCh);
                break;
            }
            case LutKind.Mab:
            {
                ApplyCurves(ACurves, work, inCh);
                if (ClutValues is not null && ClutGridPoints is not null)
                {
                    EvaluateClut(work[..inCh], work[..outCh]);
                }
                ApplyCurves(MCurves, work, outCh);
                if (Matrix is { } mat && outCh == 3)
                {
                    var v = mat.Transform(new Vector3(work[0], work[1], work[2])) + MatrixOffset;
                    work[0] = v.X;
                    work[1] = v.Y;
                    work[2] = v.Z;
                }
                ApplyCurves(BCurves, work, outCh);
                break;
            }
            case LutKind.Mba:
            {
                ApplyCurves(BCurves, work, inCh);
                if (Matrix is { } mat && inCh == 3)
                {
                    var v = mat.Transform(new Vector3(work[0], work[1], work[2])) + MatrixOffset;
                    work[0] = v.X;
                    work[1] = v.Y;
                    work[2] = v.Z;
                }
                ApplyCurves(MCurves, work, inCh);
                if (ClutValues is not null && ClutGridPoints is not null)
                {
                    EvaluateClut(work[..inCh], work[..outCh]);
                }
                ApplyCurves(ACurves, work, outCh);
                break;
            }
        }

        for (int i = 0; i < outCh && i < output.Length; i++)
        {
            output[i] = work[i];
        }
    }

    private static void ApplyCurves(IccToneCurve[]? curves, Span<float> values, int count)
    {
        if (curves is null) return;
        int n = Math.Min(curves.Length, count);
        for (int i = 0; i < n; i++)
        {
            values[i] = curves[i].EvaluateForward(values[i]);
        }
    }

    private void EvaluateClut(ReadOnlySpan<float> input, Span<float> output)
    {
        int inCh = input.Length;
        int outCh = output.Length;
        var grid = ClutGridPoints!;
        var table = ClutValues!;

        if (inCh == 3)
        {
            EvaluateClut3D(input[0], input[1], input[2], grid[0], grid[1], grid[2], outCh, table, output);
            return;
        }

        // General N-dimensional multilinear interpolation (1D–4D, e.g., Gray or CMYK).
        Span<int> lo = stackalloc int[4];
        Span<int> hi = stackalloc int[4];
        Span<float> frac = stackalloc float[4];
        Span<int> stride = stackalloc int[4];

        int currentStride = outCh;
        for (int d = inCh - 1; d >= 0; d--)
        {
            stride[d] = currentStride;
            currentStride *= grid[d];
            float p = Math.Clamp(input[d], 0f, 1f) * (grid[d] - 1);
            int idx = (int)p;
            lo[d] = Math.Clamp(idx, 0, grid[d] - 1);
            hi[d] = Math.Min(lo[d] + 1, grid[d] - 1);
            frac[d] = p - lo[d];
        }

        output.Clear();
        int corners = 1 << inCh;
        for (int mask = 0; mask < corners; mask++)
        {
            float w = 1f;
            int offset = 0;
            for (int d = 0; d < inCh; d++)
            {
                bool useHi = ((mask >> d) & 1) != 0;
                w *= useHi ? frac[d] : (1f - frac[d]);
                offset += (useHi ? hi[d] : lo[d]) * stride[d];
            }
            if (w <= 0f) continue;
            for (int c = 0; c < outCh; c++)
            {
                output[c] += table[offset + c] * w;
            }
        }
    }

    /// <summary>
    /// Fast 3D tetrahedral interpolation (preserves neutral gray axis with lower error than trilinear).
    /// </summary>
    private static void EvaluateClut3D(
        float rx, float gy, float bz,
        int g0, int g1, int g2,
        int outCh,
        float[] table,
        Span<float> output)
    {
        float x = Math.Clamp(rx, 0f, 1f) * (g0 - 1);
        float y = Math.Clamp(gy, 0f, 1f) * (g1 - 1);
        float z = Math.Clamp(bz, 0f, 1f) * (g2 - 1);

        int x0 = Math.Clamp((int)x, 0, g0 - 1);
        int y0 = Math.Clamp((int)y, 0, g1 - 1);
        int z0 = Math.Clamp((int)z, 0, g2 - 1);
        int x1 = Math.Min(x0 + 1, g0 - 1);
        int y1 = Math.Min(y0 + 1, g1 - 1);
        int z1 = Math.Min(z0 + 1, g2 - 1);

        float fx = x - x0;
        float fy = y - y0;
        float fz = z - z0;

        int s2 = outCh;
        int s1 = g2 * s2;
        int s0 = g1 * s1;

        int o000 = x0 * s0 + y0 * s1 + z0 * s2;
        int o100 = x1 * s0 + y0 * s1 + z0 * s2;
        int o010 = x0 * s0 + y1 * s1 + z0 * s2;
        int o110 = x1 * s0 + y1 * s1 + z0 * s2;
        int o001 = x0 * s0 + y0 * s1 + z1 * s2;
        int o101 = x1 * s0 + y0 * s1 + z1 * s2;
        int o011 = x0 * s0 + y1 * s1 + z1 * s2;
        int o111 = x1 * s0 + y1 * s1 + z1 * s2;

        // 6-simplex tetrahedral interpolation (Sakamoto / ICC recommendation)
        for (int c = 0; c < outCh; c++)
        {
            float c000 = table[o000 + c];
            float c111 = table[o111 + c];
            float val;
            if (fx >= fy)
            {
                if (fy >= fz)
                {
                    val = c000 + fx * (table[o100 + c] - c000) + fy * (table[o110 + c] - table[o100 + c]) + fz * (c111 - table[o110 + c]);
                }
                else if (fx >= fz)
                {
                    val = c000 + fx * (table[o100 + c] - c000) + fz * (table[o101 + c] - table[o100 + c]) + fy * (c111 - table[o101 + c]);
                }
                else
                {
                    val = c000 + fz * (table[o001 + c] - c000) + fx * (table[o101 + c] - table[o001 + c]) + fy * (c111 - table[o101 + c]);
                }
            }
            else
            {
                if (fz >= fy)
                {
                    val = c000 + fz * (table[o001 + c] - c000) + fy * (table[o011 + c] - table[o001 + c]) + fx * (c111 - table[o011 + c]);
                }
                else if (fz >= fx)
                {
                    val = c000 + fy * (table[o010 + c] - c000) + fz * (table[o011 + c] - table[o010 + c]) + fx * (c111 - table[o011 + c]);
                }
                else
                {
                    val = c000 + fy * (table[o010 + c] - c000) + fx * (table[o110 + c] - table[o010 + c]) + fz * (c111 - table[o110 + c]);
                }
            }
            output[c] = val;
        }
    }
}

/// <summary>
/// Full ICC v2 / v4 binary color profile parser and v4 serializer supporting
/// matrix-shaper RGB profiles, grayscale profiles, <c>para</c> Types 0–4,
/// arbitrary sampled <c>curv</c> LUTs, <c>cICP</c> HDR/wide-gamut tags,
/// <c>wtpt</c>/<c>chad</c>, and <c>A2B</c>/<c>B2A</c> (<c>mft1</c>, <c>mft2</c>,
/// <c>mAB </c>, <c>mBA </c>) 3D/4D CLUT pipelines.
/// </summary>
public sealed class IccColorProfile
{
    public const uint SignatureAcsp = 0x61637370; // 'acsp'
    public const uint SpaceRgb = 0x52474220;      // 'RGB '
    public const uint SpaceGray = 0x47524159;     // 'GRAY'
    public const uint SpaceCmyk = 0x434D594B;     // 'CMYK'
    public const uint SpaceXyz = 0x58595A20;      // 'XYZ '
    public const uint SpaceLab = 0x4C616220;      // 'Lab '

    private const uint TagDesc = 0x64657363;      // 'desc'
    private const uint TagMluc = 0x6D6C7563;      // 'mluc'
    private const uint TagCprt = 0x63707274;      // 'cprt'
    private const uint TagWtpt = 0x77747074;      // 'wtpt'
    private const uint TagChad = 0x63686164;      // 'chad'
    private const uint TagRxyz = 0x7258595A;      // 'rXYZ'
    private const uint TagGxyz = 0x6758595A;      // 'gXYZ'
    private const uint TagBxyz = 0x6258595A;      // 'bXYZ'
    private const uint TagRtrc = 0x72545243;      // 'rTRC'
    private const uint TagGtrc = 0x67545243;      // 'gTRC'
    private const uint TagBtrc = 0x62545243;      // 'bTRC'
    private const uint TagKtrc = 0x6B545243;      // 'kTRC'
    private const uint TagCicp = 0x63696370;      // 'cICP'
    private const uint TagA2B0 = 0x41324230;      // 'A2B0'
    private const uint TagA2B1 = 0x41324231;      // 'A2B1'
    private const uint TagA2B2 = 0x41324232;      // 'A2B2'
    private const uint TagB2A0 = 0x42324130;      // 'B2A0'
    private const uint TagB2A1 = 0x42324131;      // 'B2A1'
    private const uint TagB2A2 = 0x42324132;      // 'B2A2'

    private const uint TypeXyz = 0x58595A20;      // 'XYZ '
    private const uint TypeCurv = 0x63757276;     // 'curv'
    private const uint TypePara = 0x70617261;     // 'para'
    private const uint TypeSf32 = 0x73663332;     // 'sf32'
    private const uint TypeMft1 = 0x6D667431;     // 'mft1'
    private const uint TypeMft2 = 0x6D667432;     // 'mft2'
    private const uint TypeMab = 0x6D414220;      // 'mAB '
    private const uint TypeMba = 0x6D424120;      // 'mBA '

    private static readonly Lazy<IccColorProfile> s_srgb = new(() => CreateFromColorSpace(ProGpuColorSpace.Srgb));
    private static readonly Lazy<IccColorProfile> s_displayP3 = new(() => CreateFromColorSpace(ProGpuColorSpace.DisplayP3));
    private static readonly Lazy<IccColorProfile> s_rec2020 = new(() => CreateFromColorSpace(ProGpuColorSpace.Rec2020));
    private static readonly Lazy<IccColorProfile> s_adobeRgb = new(() => CreateFromColorSpace(ProGpuColorSpace.AdobeRgb));
    private static readonly Lazy<IccColorProfile> s_linearSrgb = new(() => CreateFromColorSpace(ProGpuColorSpace.LinearSrgb));
    private static readonly Lazy<IccColorProfile> s_linearDisplayP3 = new(() => CreateFromColorSpace(ProGpuColorSpace.LinearDisplayP3));
    private static readonly Lazy<IccColorProfile> s_linearRec2020 = new(() => CreateFromColorSpace(ProGpuColorSpace.LinearRec2020));
    private static readonly Lazy<IccColorProfile> s_hdr10Pq = new(() => CreateFromColorSpace(ProGpuColorSpace.Hdr10PqRec2020));
    private static readonly Lazy<IccColorProfile> s_hlgRec2020 = new(() => CreateFromColorSpace(ProGpuColorSpace.HlgRec2020));

    public static IccColorProfile Srgb => s_srgb.Value;
    public static IccColorProfile DisplayP3 => s_displayP3.Value;
    public static IccColorProfile Rec2020 => s_rec2020.Value;
    public static IccColorProfile AdobeRgb => s_adobeRgb.Value;
    public static IccColorProfile LinearSrgb => s_linearSrgb.Value;
    public static IccColorProfile LinearDisplayP3 => s_linearDisplayP3.Value;
    public static IccColorProfile LinearRec2020 => s_linearRec2020.Value;
    public static IccColorProfile Hdr10PqRec2020 => s_hdr10Pq.Value;
    public static IccColorProfile HlgRec2020 => s_hlgRec2020.Value;

    private readonly byte[] _rawBytes;

    public int VersionMajor { get; }
    public int VersionMinor { get; }
    public uint DeviceClass { get; }
    public uint DataColorSpace { get; }
    public uint Pcs { get; }
    public IccRenderingIntent HeaderRenderingIntent { get; }
    public string Description { get; }
    public Vector3? MediaWhitePointXyz { get; }
    public ColorMatrix3x3? ChromaticAdaptationMatrix { get; }
    public ColorMatrix3x3? MatrixToXyzD50 { get; }
    public IccToneCurve? RedTrc { get; }
    public IccToneCurve? GreenTrc { get; }
    public IccToneCurve? BlueTrc { get; }
    public IccToneCurve? GrayTrc { get; }
    public IccCicpTag? Cicp { get; }
    public IccLutPipeline? A2B0 { get; }
    public IccLutPipeline? A2B1 { get; }
    public IccLutPipeline? A2B2 { get; }
    public IccLutPipeline? B2A0 { get; }
    public IccLutPipeline? B2A1 { get; }
    public IccLutPipeline? B2A2 { get; }
    public ulong ContentHash { get; }

    public ReadOnlySpan<byte> RawBytes => _rawBytes;
    public int ByteLength => _rawBytes.Length;

    /// <summary>
    /// True when exact evaluation of this profile requires a 1D/3D LUT pipeline rather than
    /// a single uniform RGB parametric transfer function + 3x3 matrix.
    /// </summary>
    public bool RequiresLutEvaluation
    {
        get
        {
            if (DataColorSpace != SpaceRgb) return true;
            if (A2B0 is not null || A2B1 is not null || A2B2 is not null ||
                B2A0 is not null || B2A1 is not null || B2A2 is not null)
            {
                return true;
            }
            if (Cicp is not null && MatrixToXyzD50 is null)
            {
                return false;
            }
            if (RedTrc is null || GreenTrc is null || BlueTrc is null)
            {
                return true;
            }
            if (RedTrc.IsSampled || GreenTrc.IsSampled || BlueTrc.IsSampled)
            {
                return true;
            }
            return !RedTrc.ValueEquals(GreenTrc) || !RedTrc.ValueEquals(BlueTrc);
        }
    }

    private IccColorProfile(
        byte[] rawBytes,
        int versionMajor,
        int versionMinor,
        uint deviceClass,
        uint dataColorSpace,
        uint pcs,
        IccRenderingIntent intent,
        string description,
        Vector3? mediaWhitePointXyz,
        ColorMatrix3x3? chromaticAdaptationMatrix,
        ColorMatrix3x3? matrixToXyzD50,
        IccToneCurve? redTrc,
        IccToneCurve? greenTrc,
        IccToneCurve? blueTrc,
        IccToneCurve? grayTrc,
        IccCicpTag? cicp,
        IccLutPipeline? a2b0,
        IccLutPipeline? a2b1,
        IccLutPipeline? a2b2,
        IccLutPipeline? b2a0,
        IccLutPipeline? b2a1,
        IccLutPipeline? b2a2)
    {
        _rawBytes = rawBytes;
        VersionMajor = versionMajor;
        VersionMinor = versionMinor;
        DeviceClass = deviceClass;
        DataColorSpace = dataColorSpace;
        Pcs = pcs;
        HeaderRenderingIntent = intent;
        Description = description;
        MediaWhitePointXyz = mediaWhitePointXyz;
        ChromaticAdaptationMatrix = chromaticAdaptationMatrix;
        MatrixToXyzD50 = matrixToXyzD50;
        RedTrc = redTrc;
        GreenTrc = greenTrc;
        BlueTrc = blueTrc;
        GrayTrc = grayTrc;
        Cicp = cicp;
        A2B0 = a2b0;
        A2B1 = a2b1;
        A2B2 = a2b2;
        B2A0 = b2a0;
        B2A1 = b2a1;
        B2A2 = b2a2;
        ContentHash = ComputeFnv1a64(rawBytes);
    }

    public byte[] ToBytes()
    {
        var copy = new byte[_rawBytes.Length];
        Buffer.BlockCopy(_rawBytes, 0, copy, 0, _rawBytes.Length);
        return copy;
    }

    public bool ContentEquals(IccColorProfile? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || ContentHash != other.ContentHash || _rawBytes.Length != other._rawBytes.Length)
        {
            return false;
        }
        return _rawBytes.AsSpan().SequenceEqual(other._rawBytes);
    }

    /// <summary>
    /// Converts this ICC profile into a <see cref="ProGpuColorSpace"/> descriptor.
    /// For LUT-only or non-uniform TRC profiles, the returned <see cref="ProGpuColorSpace"/>
    /// retains this <see cref="IccColorProfile"/> reference so transforms use the full ICC pipeline.
    /// </summary>
    public ProGpuColorSpace? ToColorSpace()
    {
        if (Cicp is { } cicp)
        {
            var fromCicp = ProGpuColorSpace.FromCicp(cicp.ColorPrimaries, cicp.TransferCharacteristics);
            if (fromCicp is not null)
            {
                if (!RequiresLutEvaluation)
                {
                    return fromCicp;
                }
                return ProGpuColorSpace.CreateRgb(
                    fromCicp.Transfer,
                    fromCicp.RgbToXyzD50,
                    string.IsNullOrWhiteSpace(Description) ? fromCicp.Name : Description,
                    fromCicp.IsExtendedRange,
                    fromCicp.ReferenceWhiteNits,
                    this);
            }
        }

        if (DataColorSpace == SpaceRgb)
        {
            if (MatrixToXyzD50 is { } mat && mat.IsFinite && mat.TryInvert(out _))
            {
                if (!RequiresLutEvaluation && RedTrc?.Parametric is { } param)
                {
                    return ProGpuColorSpace.CreateRgb(
                        param,
                        mat,
                        string.IsNullOrWhiteSpace(Description) ? null : Description);
                }

                // Sampled TRC, differing TRCs, or A2B/B2A LUT present: keep profile attached
                var approxTransfer = RedTrc?.Parametric ?? ColorTransferParameters.Srgb;
                return ProGpuColorSpace.CreateRgb(
                    approxTransfer,
                    mat,
                    string.IsNullOrWhiteSpace(Description) ? "ICC RGB Profile" : Description,
                    iccProfile: this);
            }

            if (A2B0 is not null || B2A0 is not null)
            {
                return ProGpuColorSpace.CreateRgb(
                    ColorTransferParameters.Srgb,
                    ColorMatrix3x3.SrgbToXyzD50,
                    string.IsNullOrWhiteSpace(Description) ? "ICC LUT Profile" : Description,
                    iccProfile: this);
            }
        }

        return null;
    }

    public IccLutPipeline? GetA2B(IccRenderingIntent intent) => intent switch
    {
        IccRenderingIntent.Perceptual => A2B0 ?? A2B1 ?? A2B2,
        IccRenderingIntent.RelativeColorimetric or IccRenderingIntent.AbsoluteColorimetric => A2B1 ?? A2B0 ?? A2B2,
        IccRenderingIntent.Saturation => A2B2 ?? A2B0 ?? A2B1,
        _ => A2B0 ?? A2B1 ?? A2B2
    };

    public IccLutPipeline? GetB2A(IccRenderingIntent intent) => intent switch
    {
        IccRenderingIntent.Perceptual => B2A0 ?? B2A1 ?? B2A2,
        IccRenderingIntent.RelativeColorimetric or IccRenderingIntent.AbsoluteColorimetric => B2A1 ?? B2A0 ?? B2A2,
        IccRenderingIntent.Saturation => B2A2 ?? B2A0 ?? B2A1,
        _ => B2A0 ?? B2A1 ?? B2A2
    };

    /// <summary>
    /// Parses a binary ICC v2 or v4 profile with complete bounds validation.
    /// Returns <see langword="true"/> and outputs the parsed profile on success.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out IccColorProfile? profile)
    {
        profile = TryParse(data);
        return profile is not null;
    }

    /// <summary>
    /// Parses a binary ICC v2 or v4 profile with complete bounds validation.
    /// Returns <see langword="null"/> if the payload is malformed or truncated.
    /// </summary>
    public static IccColorProfile? TryParse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 132)
        {
            return null;
        }

        uint declaredSize = BinaryPrimitives.ReadUInt32BigEndian(data[0..4]);
        if (declaredSize < 132 || declaredSize > (uint)data.Length)
        {
            return null;
        }

        var profileSpan = data[..(int)declaredSize];
        uint signature = BinaryPrimitives.ReadUInt32BigEndian(profileSpan[36..40]);
        if (signature != SignatureAcsp)
        {
            return null;
        }

        int versionMajor = profileSpan[8];
        int versionMinor = profileSpan[9] >> 4;
        uint deviceClass = BinaryPrimitives.ReadUInt32BigEndian(profileSpan[12..16]);
        uint dataColorSpace = BinaryPrimitives.ReadUInt32BigEndian(profileSpan[16..20]);
        uint pcs = BinaryPrimitives.ReadUInt32BigEndian(profileSpan[20..24]);
        uint intentRaw = BinaryPrimitives.ReadUInt32BigEndian(profileSpan[64..68]);
        var intent = intentRaw <= 3 ? (IccRenderingIntent)intentRaw : IccRenderingIntent.RelativeColorimetric;

        uint tagCount = BinaryPrimitives.ReadUInt32BigEndian(profileSpan[128..132]);
        long tagTableEnd = 132L + (long)tagCount * 12L;
        if (tagCount > 1024 || tagTableEnd > profileSpan.Length)
        {
            return null;
        }

        string description = string.Empty;
        Vector3? wtpt = null;
        ColorMatrix3x3? chad = null;
        Vector3? rXyz = null, gXyz = null, bXyz = null;
        IccToneCurve? rTrc = null, gTrc = null, bTrc = null, kTrc = null;
        IccCicpTag? cicp = null;
        IccLutPipeline? a2b0 = null, a2b1 = null, a2b2 = null;
        IccLutPipeline? b2a0 = null, b2a1 = null, b2a2 = null;

        for (uint i = 0; i < tagCount; i++)
        {
            int entryPos = 132 + (int)i * 12;
            uint tagSig = BinaryPrimitives.ReadUInt32BigEndian(profileSpan.Slice(entryPos, 4));
            uint tagOffset = BinaryPrimitives.ReadUInt32BigEndian(profileSpan.Slice(entryPos + 4, 4));
            uint tagSize = BinaryPrimitives.ReadUInt32BigEndian(profileSpan.Slice(entryPos + 8, 4));

            if ((long)tagOffset + tagSize > profileSpan.Length || tagSize < 8)
            {
                return null;
            }

            var tagData = profileSpan.Slice((int)tagOffset, (int)tagSize);
            switch (tagSig)
            {
                case TagDesc:
                    description = ParseDescription(tagData);
                    break;
                case TagWtpt:
                    wtpt = ParseXyz(tagData);
                    break;
                case TagChad:
                    chad = ParseSf32Matrix(tagData);
                    break;
                case TagRxyz:
                    rXyz = ParseXyz(tagData);
                    break;
                case TagGxyz:
                    gXyz = ParseXyz(tagData);
                    break;
                case TagBxyz:
                    bXyz = ParseXyz(tagData);
                    break;
                case TagRtrc:
                    rTrc = ParseToneCurve(tagData);
                    break;
                case TagGtrc:
                    gTrc = ParseToneCurve(tagData);
                    break;
                case TagBtrc:
                    bTrc = ParseToneCurve(tagData);
                    break;
                case TagKtrc:
                    kTrc = ParseToneCurve(tagData);
                    break;
                case TagCicp:
                    cicp = ParseCicp(tagData);
                    break;
                case TagA2B0:
                    a2b0 = ParseLut(tagData);
                    break;
                case TagA2B1:
                    a2b1 = ParseLut(tagData);
                    break;
                case TagA2B2:
                    a2b2 = ParseLut(tagData);
                    break;
                case TagB2A0:
                    b2a0 = ParseLut(tagData);
                    break;
                case TagB2A1:
                    b2a1 = ParseLut(tagData);
                    break;
                case TagB2A2:
                    b2a2 = ParseLut(tagData);
                    break;
            }
        }

        ColorMatrix3x3? rgbToXyzD50 = null;
        if (rXyz is { } r && gXyz is { } g && bXyz is { } b)
        {
            var m = new ColorMatrix3x3(
                r.X, g.X, b.X,
                r.Y, g.Y, b.Y,
                r.Z, g.Z, b.Z);
            if (m.IsFinite)
            {
                rgbToXyzD50 = m;
            }
        }

        byte[] ownedBytes = profileSpan.ToArray();
        return new IccColorProfile(
            ownedBytes,
            versionMajor,
            versionMinor,
            deviceClass,
            dataColorSpace,
            pcs,
            intent,
            description,
            wtpt,
            chad,
            rgbToXyzD50,
            rTrc,
            gTrc,
            bTrc,
            kTrc,
            cicp,
            a2b0,
            a2b1,
            a2b2,
            b2a0,
            b2a1,
            b2a2);
    }

    public static IccColorProfile Parse(ReadOnlySpan<byte> data)
    {
        return TryParse(data) ?? throw new ArgumentException("The supplied data is not a valid ICC v2/v4 color profile.", nameof(data));
    }

    /// <summary>
    /// Synthesizes a spec-compliant ICC v4.3 binary profile from a <see cref="ProGpuColorSpace"/>.
    /// Includes <c>desc</c> (mluc), <c>cprt</c>, <c>wtpt</c>, <c>chad</c>, <c>rXYZ</c>/<c>gXYZ</c>/<c>bXYZ</c>,
    /// <c>rTRC</c>/<c>gTRC</c>/<c>bTRC</c>, and <c>cICP</c> when standard CICP codes apply.
    /// </summary>
    public static IccColorProfile CreateFromColorSpace(ProGpuColorSpace colorSpace)
    {
        ArgumentNullException.ThrowIfNull(colorSpace);
        if (colorSpace.IccProfile is { } existing)
        {
            return existing;
        }

        var tags = new List<(uint Sig, byte[] Payload)>();
        tags.Add((TagDesc, BuildMlucTag(colorSpace.Name)));
        tags.Add((TagCprt, BuildMlucTag("ProGPU Color Management")));
        tags.Add((TagWtpt, BuildXyzTag(ColorMatrix3x3.WhitePointD50Xyz)));
        tags.Add((TagChad, BuildSf32MatrixTag(ColorMatrix3x3.BradfordD65ToD50)));

        var m = colorSpace.RgbToXyzD50;
        tags.Add((TagRxyz, BuildXyzTag(new Vector3(m.M00, m.M10, m.M20))));
        tags.Add((TagGxyz, BuildXyzTag(new Vector3(m.M01, m.M11, m.M21))));
        tags.Add((TagBxyz, BuildXyzTag(new Vector3(m.M02, m.M12, m.M22))));

        byte[] trcBytes = BuildTrcTag(colorSpace.Transfer);
        tags.Add((TagRtrc, trcBytes));
        tags.Add((TagGtrc, trcBytes));
        tags.Add((TagBtrc, trcBytes));

        if (TryGetCicpCodes(colorSpace, out byte cicpPrimaries, out byte cicpTransfer))
        {
            tags.Add((TagCicp, BuildCicpTag(cicpPrimaries, cicpTransfer, matrixCoefficients: 0, fullRange: true)));
        }

        // Deduplicate identical tag payloads (e.g., shared rTRC/gTRC/bTRC) per ICC.1:2010
        int headerAndTableSize = 132 + tags.Count * 12;
        var uniquePayloads = new List<byte[]>();
        var payloadOffsets = new List<int>();
        var tagEntries = new (uint Sig, int Offset, int Size)[tags.Count];
        int currentOffset = Align4(headerAndTableSize);

        for (int i = 0; i < tags.Count; i++)
        {
            int reusedIndex = -1;
            for (int j = 0; j < uniquePayloads.Count; j++)
            {
                if (ReferenceEquals(uniquePayloads[j], tags[i].Payload))
                {
                    reusedIndex = j;
                    break;
                }
            }

            if (reusedIndex >= 0)
            {
                tagEntries[i] = (tags[i].Sig, payloadOffsets[reusedIndex], uniquePayloads[reusedIndex].Length);
            }
            else
            {
                uniquePayloads.Add(tags[i].Payload);
                payloadOffsets.Add(currentOffset);
                tagEntries[i] = (tags[i].Sig, currentOffset, tags[i].Payload.Length);
                currentOffset = Align4(currentOffset + tags[i].Payload.Length);
            }
        }

        var buffer = new byte[currentOffset];
        var span = buffer.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span[0..4], (uint)currentOffset);
        // Version 4.3.0.0
        span[8] = 4;
        span[9] = 0x30;
        // Device class: 'mntr'
        BinaryPrimitives.WriteUInt32BigEndian(span[12..16], 0x6D6E7472);
        BinaryPrimitives.WriteUInt32BigEndian(span[16..20], SpaceRgb);
        BinaryPrimitives.WriteUInt32BigEndian(span[20..24], SpaceXyz);
        BinaryPrimitives.WriteUInt32BigEndian(span[36..40], SignatureAcsp);
        BinaryPrimitives.WriteUInt32BigEndian(span[64..68], (uint)IccRenderingIntent.RelativeColorimetric);
        // PCS D50 illuminant at bytes 68..80
        WriteS15Fixed16(span[68..72], ColorMatrix3x3.WhitePointD50Xyz.X);
        WriteS15Fixed16(span[72..76], ColorMatrix3x3.WhitePointD50Xyz.Y);
        WriteS15Fixed16(span[76..80], ColorMatrix3x3.WhitePointD50Xyz.Z);

        BinaryPrimitives.WriteUInt32BigEndian(span[128..132], (uint)tagEntries.Length);
        for (int i = 0; i < tagEntries.Length; i++)
        {
            int pos = 132 + i * 12;
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(pos, 4), tagEntries[i].Sig);
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(pos + 4, 4), (uint)tagEntries[i].Offset);
            BinaryPrimitives.WriteUInt32BigEndian(span.Slice(pos + 8, 4), (uint)tagEntries[i].Size);
        }

        for (int i = 0; i < uniquePayloads.Count; i++)
        {
            uniquePayloads[i].CopyTo(span.Slice(payloadOffsets[i], uniquePayloads[i].Length));
        }

        return Parse(buffer);
    }

    public static bool TryGetCicpCodes(ProGpuColorSpace colorSpace, out byte primaries, out byte transfer)
    {
        primaries = colorSpace.Gamut switch
        {
            ColorGamut.Srgb => 1,
            ColorGamut.Rec2020 => 9,
            ColorGamut.DisplayP3 => 12,
            _ => 0
        };

        transfer = colorSpace.Transfer.Kind switch
        {
            ColorTransferFunction.Bt709 => 1,
            ColorTransferFunction.Gamma22 => 4,
            ColorTransferFunction.Linear => 8,
            ColorTransferFunction.Srgb => 13,
            ColorTransferFunction.Pq => 16,
            ColorTransferFunction.Gamma26 => 17,
            ColorTransferFunction.Hlg => 18,
            _ => 0
        };

        return primaries != 0 && transfer != 0;
    }

    private static string ParseDescription(ReadOnlySpan<byte> tag)
    {
        if (tag.Length < 12) return string.Empty;
        uint type = BinaryPrimitives.ReadUInt32BigEndian(tag[0..4]);
        if (type == TagDesc)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(tag[8..12]);
            if (len > 0 && 12L + len <= tag.Length)
            {
                int strLen = (int)len;
                while (strLen > 0 && tag[12 + strLen - 1] == 0) strLen--;
                return Encoding.ASCII.GetString(tag.Slice(12, strLen));
            }
        }
        else if (type == TagMluc && tag.Length >= 28)
        {
            uint recordCount = BinaryPrimitives.ReadUInt32BigEndian(tag[8..12]);
            uint recordSize = BinaryPrimitives.ReadUInt32BigEndian(tag[12..16]);
            if (recordCount > 0 && recordSize >= 12 && 16 + recordSize <= tag.Length)
            {
                uint strLen = BinaryPrimitives.ReadUInt32BigEndian(tag[20..24]);
                uint strOffset = BinaryPrimitives.ReadUInt32BigEndian(tag[24..28]);
                if ((long)strOffset + strLen <= tag.Length && strLen % 2 == 0)
                {
                    return Encoding.BigEndianUnicode.GetString(tag.Slice((int)strOffset, (int)strLen)).TrimEnd('\0');
                }
            }
        }
        return string.Empty;
    }

    private static Vector3? ParseXyz(ReadOnlySpan<byte> tag)
    {
        if (tag.Length < 20 || BinaryPrimitives.ReadUInt32BigEndian(tag[0..4]) != TypeXyz)
        {
            return null;
        }
        return new Vector3(
            ReadS15Fixed16(tag[8..12]),
            ReadS15Fixed16(tag[12..16]),
            ReadS15Fixed16(tag[16..20]));
    }

    private static ColorMatrix3x3? ParseSf32Matrix(ReadOnlySpan<byte> tag)
    {
        if (tag.Length < 44 || BinaryPrimitives.ReadUInt32BigEndian(tag[0..4]) != TypeSf32)
        {
            return null;
        }
        return new ColorMatrix3x3(
            ReadS15Fixed16(tag[8..12]), ReadS15Fixed16(tag[12..16]), ReadS15Fixed16(tag[16..20]),
            ReadS15Fixed16(tag[20..24]), ReadS15Fixed16(tag[24..28]), ReadS15Fixed16(tag[28..32]),
            ReadS15Fixed16(tag[32..36]), ReadS15Fixed16(tag[36..40]), ReadS15Fixed16(tag[40..44]));
    }

    private static IccCicpTag? ParseCicp(ReadOnlySpan<byte> tag)
    {
        if (tag.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(tag[0..4]) != TagCicp)
        {
            return null;
        }
        return new IccCicpTag(tag[8], tag[9], tag[10], tag[11] != 0);
    }

    private static IccToneCurve? ParseToneCurve(ReadOnlySpan<byte> tag)
    {
        if (tag.Length < 12) return null;
        uint type = BinaryPrimitives.ReadUInt32BigEndian(tag[0..4]);

        if (type == TypeCurv)
        {
            uint count = BinaryPrimitives.ReadUInt32BigEndian(tag[8..12]);
            if (count == 0)
            {
                return IccToneCurve.Identity;
            }
            if (count == 1)
            {
                if (tag.Length < 14) return null;
                float gamma = BinaryPrimitives.ReadUInt16BigEndian(tag[12..14]) / 256f;
                return IccToneCurve.FromParametric(ClassifyParametric(gamma, 1f, 0f, 0f, 0f, 0f, 0f));
            }
            if (count > 65536 || 12L + (long)count * 2L > tag.Length)
            {
                return null;
            }
            var samples = new float[count];
            for (int i = 0; i < (int)count; i++)
            {
                samples[i] = BinaryPrimitives.ReadUInt16BigEndian(tag.Slice(12 + i * 2, 2)) / 65535f;
            }
            return IccToneCurve.FromSampledTable(samples);
        }

        if (type == TypePara)
        {
            ushort funcType = BinaryPrimitives.ReadUInt16BigEndian(tag[8..10]);
            int paramCount = funcType switch
            {
                0 => 1,
                1 => 3,
                2 => 4,
                3 => 5,
                4 => 7,
                _ => -1
            };
            if (paramCount < 0 || 12 + paramCount * 4 > tag.Length)
            {
                return null;
            }

            Span<float> p = stackalloc float[7];
            for (int i = 0; i < paramCount; i++)
            {
                p[i] = ReadS15Fixed16(tag.Slice(12 + i * 4, 4));
            }

            // ICC.1:2010 Table 65 exact equations for Types 0..4
            ColorTransferParameters transfer = funcType switch
            {
                0 => ClassifyParametric(p[0], 1f, 0f, 0f, 0f, 0f, 0f),
                1 => ClassifyParametric(p[0], p[1], p[2], 0f, p[1] != 0f ? -p[2] / p[1] : 0f, 0f, 0f),
                // Type 2: y = (a*x + b)^g + c for x >= -b/a, else y = c (both E and F equal c = p[3]!)
                2 => ClassifyParametric(p[0], p[1], p[2], 0f, p[1] != 0f ? -p[2] / p[1] : 0f, p[3], p[3]),
                3 => ClassifyParametric(p[0], p[1], p[2], p[3], p[4], 0f, 0f),
                4 => ClassifyParametric(p[0], p[1], p[2], p[3], p[4], p[5], p[6]),
                _ => ColorTransferParameters.Linear
            };
            return IccToneCurve.FromParametric(transfer);
        }

        return null;
    }

    private static ColorTransferParameters ClassifyParametric(float g, float a, float b, float c, float d, float e, float f)
    {
        if (MathF.Abs(g - 1f) < 1e-4f && MathF.Abs(a - 1f) < 1e-4f &&
            MathF.Abs(b) < 1e-4f && MathF.Abs(c) < 1e-4f && MathF.Abs(d) < 1e-4f &&
            MathF.Abs(e) < 1e-4f && MathF.Abs(f) < 1e-4f)
        {
            return ColorTransferParameters.Linear;
        }

        if (MathF.Abs(g - 2.4f) < 1e-3f &&
            MathF.Abs(a - (1f / 1.055f)) < 1e-3f &&
            MathF.Abs(b - (0.055f / 1.055f)) < 1e-3f &&
            MathF.Abs(c - (1f / 12.92f)) < 1e-3f &&
            MathF.Abs(d - 0.04045f) < 1e-3f &&
            MathF.Abs(e) < 1e-4f && MathF.Abs(f) < 1e-4f)
        {
            return ColorTransferParameters.Srgb;
        }

        return new ColorTransferParameters(ColorTransferFunction.Parametric, g, a, b, c, d, e, f);
    }

    private static IccLutPipeline? ParseLut(ReadOnlySpan<byte> tag)
    {
        if (tag.Length < 12) return null;
        uint type = BinaryPrimitives.ReadUInt32BigEndian(tag[0..4]);
        return type switch
        {
            TypeMft1 => ParseMft(tag, is16Bit: false),
            TypeMft2 => ParseMft(tag, is16Bit: true),
            TypeMab => ParseMabOrMba(tag, isMab: true),
            TypeMba => ParseMabOrMba(tag, isMab: false),
            _ => null
        };
    }

    private static IccLutPipeline? ParseMft(ReadOnlySpan<byte> tag, bool is16Bit)
    {
        int headerLen = is16Bit ? 52 : 48;
        if (tag.Length < headerLen) return null;

        int inCh = tag[8];
        int outCh = tag[9];
        int gridPoints = tag[10];
        if (inCh < 1 || inCh > 4 || outCh < 1 || outCh > 4 || gridPoints < 2 || gridPoints > 65)
        {
            return null;
        }

        var matrix = new ColorMatrix3x3(
            ReadS15Fixed16(tag[12..16]), ReadS15Fixed16(tag[16..20]), ReadS15Fixed16(tag[20..24]),
            ReadS15Fixed16(tag[24..28]), ReadS15Fixed16(tag[28..32]), ReadS15Fixed16(tag[32..36]),
            ReadS15Fixed16(tag[36..40]), ReadS15Fixed16(tag[40..44]), ReadS15Fixed16(tag[44..48]));

        int inEntries = is16Bit ? BinaryPrimitives.ReadUInt16BigEndian(tag[48..50]) : 256;
        int outEntries = is16Bit ? BinaryPrimitives.ReadUInt16BigEndian(tag[50..52]) : 256;
        if (inEntries < 2 || outEntries < 2 || inEntries > 4096 || outEntries > 4096)
        {
            return null;
        }

        long clutNodes = 1;
        for (int i = 0; i < inCh; i++) clutNodes *= gridPoints;
        if (clutNodes > 1_000_000) return null;

        int elemBytes = is16Bit ? 2 : 1;
        long totalRequired = headerLen
            + (long)inCh * inEntries * elemBytes
            + clutNodes * outCh * elemBytes
            + (long)outCh * outEntries * elemBytes;
        if (totalRequired > tag.Length) return null;

        int cursor = headerLen;
        float norm = is16Bit ? 65535f : 255f;

        var inCurves = new IccToneCurve[inCh];
        for (int c = 0; c < inCh; c++)
        {
            var samples = new float[inEntries];
            for (int i = 0; i < inEntries; i++)
            {
                samples[i] = (is16Bit ? BinaryPrimitives.ReadUInt16BigEndian(tag.Slice(cursor, 2)) : tag[cursor]) / norm;
                cursor += elemBytes;
            }
            inCurves[c] = IccToneCurve.FromSampledTable(samples);
        }

        var clutValues = new float[clutNodes * outCh];
        for (int i = 0; i < clutValues.Length; i++)
        {
            clutValues[i] = (is16Bit ? BinaryPrimitives.ReadUInt16BigEndian(tag.Slice(cursor, 2)) : tag[cursor]) / norm;
            cursor += elemBytes;
        }

        var outCurves = new IccToneCurve[outCh];
        for (int c = 0; c < outCh; c++)
        {
            var samples = new float[outEntries];
            for (int i = 0; i < outEntries; i++)
            {
                samples[i] = (is16Bit ? BinaryPrimitives.ReadUInt16BigEndian(tag.Slice(cursor, 2)) : tag[cursor]) / norm;
                cursor += elemBytes;
            }
            outCurves[c] = IccToneCurve.FromSampledTable(samples);
        }

        var gridArr = new int[inCh];
        Array.Fill(gridArr, gridPoints);

        return new IccLutPipeline(
            IccLutPipeline.LutKind.Mft,
            inCh,
            outCh,
            matrix.IsApproximatelyIdentity() ? null : matrix,
            Vector3.Zero,
            inCurves,
            null,
            outCurves,
            gridArr,
            clutValues);
    }

    private static IccLutPipeline? ParseMabOrMba(ReadOnlySpan<byte> tag, bool isMab)
    {
        if (tag.Length < 32) return null;
        int inCh = tag[8];
        int outCh = tag[9];
        if (inCh < 1 || inCh > 4 || outCh < 1 || outCh > 4) return null;

        uint bCurveOffset = BinaryPrimitives.ReadUInt32BigEndian(tag[12..16]);
        uint matrixOffset = BinaryPrimitives.ReadUInt32BigEndian(tag[16..20]);
        uint mCurveOffset = BinaryPrimitives.ReadUInt32BigEndian(tag[20..24]);
        uint clutOffset = BinaryPrimitives.ReadUInt32BigEndian(tag[24..28]);
        uint aCurveOffset = BinaryPrimitives.ReadUInt32BigEndian(tag[28..32]);

        int bCh = isMab ? outCh : inCh;
        int aCh = isMab ? inCh : outCh;

        IccToneCurve[]? bCurves = bCurveOffset > 0 ? ParseCurveSequence(tag, bCurveOffset, bCh) : null;
        IccToneCurve[]? mCurves = mCurveOffset > 0 ? ParseCurveSequence(tag, mCurveOffset, bCh) : null;
        IccToneCurve[]? aCurves = aCurveOffset > 0 ? ParseCurveSequence(tag, aCurveOffset, aCh) : null;

        ColorMatrix3x3? matrix = null;
        Vector3 offset = Vector3.Zero;
        if (matrixOffset > 0)
        {
            if ((long)matrixOffset + 48 > tag.Length) return null;
            int mo = (int)matrixOffset;
            matrix = new ColorMatrix3x3(
                ReadS15Fixed16(tag.Slice(mo, 4)), ReadS15Fixed16(tag.Slice(mo + 4, 4)), ReadS15Fixed16(tag.Slice(mo + 8, 4)),
                ReadS15Fixed16(tag.Slice(mo + 12, 4)), ReadS15Fixed16(tag.Slice(mo + 16, 4)), ReadS15Fixed16(tag.Slice(mo + 20, 4)),
                ReadS15Fixed16(tag.Slice(mo + 24, 4)), ReadS15Fixed16(tag.Slice(mo + 28, 4)), ReadS15Fixed16(tag.Slice(mo + 32, 4)));
            offset = new Vector3(
                ReadS15Fixed16(tag.Slice(mo + 36, 4)),
                ReadS15Fixed16(tag.Slice(mo + 40, 4)),
                ReadS15Fixed16(tag.Slice(mo + 44, 4)));
        }

        int[]? gridPoints = null;
        float[]? clutValues = null;
        if (clutOffset > 0)
        {
            if ((long)clutOffset + 20 > tag.Length) return null;
            int co = (int)clutOffset;
            gridPoints = new int[inCh];
            long nodes = 1;
            for (int d = 0; d < inCh; d++)
            {
                int gp = tag[co + d];
                if (gp < 2 || gp > 65) return null;
                gridPoints[d] = gp;
                nodes *= gp;
            }
            byte precision = tag[co + 16];
            if (precision is not (1 or 2) || nodes > 1_000_000) return null;
            long dataStart = (long)co + 20;
            long dataBytes = nodes * outCh * precision;
            if (dataStart + dataBytes > tag.Length) return null;

            clutValues = new float[nodes * outCh];
            int cursor = (int)dataStart;
            float norm = precision == 2 ? 65535f : 255f;
            for (int i = 0; i < clutValues.Length; i++)
            {
                clutValues[i] = (precision == 2 ? BinaryPrimitives.ReadUInt16BigEndian(tag.Slice(cursor, 2)) : tag[cursor]) / norm;
                cursor += precision;
            }
        }

        return new IccLutPipeline(
            isMab ? IccLutPipeline.LutKind.Mab : IccLutPipeline.LutKind.Mba,
            inCh,
            outCh,
            matrix,
            offset,
            aCurves,
            mCurves,
            bCurves,
            gridPoints,
            clutValues);
    }

    private static IccToneCurve[]? ParseCurveSequence(ReadOnlySpan<byte> tag, uint startOffset, int count)
    {
        var curves = new IccToneCurve[count];
        int cursor = (int)startOffset;
        for (int i = 0; i < count; i++)
        {
            if (cursor + 12 > tag.Length) return null;
            uint type = BinaryPrimitives.ReadUInt32BigEndian(tag.Slice(cursor, 4));
            int size;
            if (type == TypeCurv)
            {
                uint entries = BinaryPrimitives.ReadUInt32BigEndian(tag.Slice(cursor + 8, 4));
                size = checked(12 + (int)entries * 2);
            }
            else if (type == TypePara)
            {
                ushort funcType = BinaryPrimitives.ReadUInt16BigEndian(tag.Slice(cursor + 8, 2));
                int paramCount = funcType switch { 0 => 1, 1 => 3, 2 => 4, 3 => 5, 4 => 7, _ => -1 };
                if (paramCount < 0) return null;
                size = 12 + paramCount * 4;
            }
            else
            {
                return null;
            }

            if (cursor + size > tag.Length) return null;
            var curve = ParseToneCurve(tag.Slice(cursor, size));
            if (curve is null) return null;
            curves[i] = curve;
            cursor = Align4(cursor + size);
        }
        return curves;
    }

    private static byte[] BuildMlucTag(string text)
    {
        byte[] utf16 = Encoding.BigEndianUnicode.GetBytes(text);
        var bytes = new byte[28 + utf16.Length];
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span[0..4], TagMluc);
        BinaryPrimitives.WriteUInt32BigEndian(span[8..12], 1);  // 1 record
        BinaryPrimitives.WriteUInt32BigEndian(span[12..16], 12); // record size
        span[16] = (byte)'e'; span[17] = (byte)'n';
        span[18] = (byte)'U'; span[19] = (byte)'S';
        BinaryPrimitives.WriteUInt32BigEndian(span[20..24], (uint)utf16.Length);
        BinaryPrimitives.WriteUInt32BigEndian(span[24..28], 28);
        utf16.CopyTo(span[28..]);
        return bytes;
    }

    private static byte[] BuildXyzTag(Vector3 xyz)
    {
        var bytes = new byte[20];
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span[0..4], TypeXyz);
        WriteS15Fixed16(span[8..12], xyz.X);
        WriteS15Fixed16(span[12..16], xyz.Y);
        WriteS15Fixed16(span[16..20], xyz.Z);
        return bytes;
    }

    private static byte[] BuildSf32MatrixTag(in ColorMatrix3x3 m)
    {
        var bytes = new byte[44];
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span[0..4], TypeSf32);
        WriteS15Fixed16(span[8..12], m.M00);
        WriteS15Fixed16(span[12..16], m.M01);
        WriteS15Fixed16(span[16..20], m.M02);
        WriteS15Fixed16(span[20..24], m.M10);
        WriteS15Fixed16(span[24..28], m.M11);
        WriteS15Fixed16(span[28..32], m.M12);
        WriteS15Fixed16(span[32..36], m.M20);
        WriteS15Fixed16(span[36..40], m.M21);
        WriteS15Fixed16(span[40..44], m.M22);
        return bytes;
    }

    private static byte[] BuildCicpTag(byte primaries, byte transfer, byte matrixCoefficients, bool fullRange)
    {
        var bytes = new byte[12];
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(span[0..4], TagCicp);
        span[8] = primaries;
        span[9] = transfer;
        span[10] = matrixCoefficients;
        span[11] = (byte)(fullRange ? 1 : 0);
        return bytes;
    }

    private static byte[] BuildTrcTag(ColorTransferParameters transfer)
    {
        if (transfer.IsLinear)
        {
            var bytes = new byte[12];
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0, 4), TypeCurv);
            return bytes; // count == 0 => identity
        }

        if (transfer.Kind is ColorTransferFunction.Pq or ColorTransferFunction.Hlg)
        {
            // Sampled 1024-entry fallback curv tag (in addition to exact cICP tag)
            const int count = 1024;
            var bytes = new byte[12 + count * 2];
            var span = bytes.AsSpan();
            BinaryPrimitives.WriteUInt32BigEndian(span[0..4], TypeCurv);
            BinaryPrimitives.WriteUInt32BigEndian(span[8..12], count);
            for (int i = 0; i < count; i++)
            {
                float x = i / (float)(count - 1);
                float y = transfer.Kind == ColorTransferFunction.Pq
                    ? Math.Clamp(ColorTransferParameters.PqToLinearNits(x) / 10000f, 0f, 1f)
                    : Math.Clamp(ColorTransferParameters.HlgInverseOetf(x), 0f, 1f);
                ushort v = (ushort)Math.Clamp((int)MathF.Round(y * 65535f), 0, 65535);
                BinaryPrimitives.WriteUInt16BigEndian(span.Slice(12 + i * 2, 2), v);
            }
            return bytes;
        }

        // Pure gamma (Type 0)
        if (MathF.Abs(transfer.A - 1f) < 1e-5f &&
            MathF.Abs(transfer.B) < 1e-5f &&
            MathF.Abs(transfer.C) < 1e-5f &&
            MathF.Abs(transfer.D) < 1e-5f &&
            MathF.Abs(transfer.E) < 1e-5f &&
            MathF.Abs(transfer.F) < 1e-5f)
        {
            var bytes = new byte[16];
            var span = bytes.AsSpan();
            BinaryPrimitives.WriteUInt32BigEndian(span[0..4], TypePara);
            BinaryPrimitives.WriteUInt16BigEndian(span[8..10], 0);
            WriteS15Fixed16(span[12..16], transfer.G);
            return bytes;
        }

        // Type 3 (5 params: g, a, b, c, d) or Type 4 (7 params)
        bool hasEf = MathF.Abs(transfer.E) > 1e-6f || MathF.Abs(transfer.F) > 1e-6f;
        int paramCount = hasEf ? 7 : 5;
        var para = new byte[12 + paramCount * 4];
        var pSpan = para.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(pSpan[0..4], TypePara);
        BinaryPrimitives.WriteUInt16BigEndian(pSpan[8..10], (ushort)(hasEf ? 4 : 3));
        WriteS15Fixed16(pSpan[12..16], transfer.G);
        WriteS15Fixed16(pSpan[16..20], transfer.A);
        WriteS15Fixed16(pSpan[20..24], transfer.B);
        WriteS15Fixed16(pSpan[24..28], transfer.C);
        WriteS15Fixed16(pSpan[28..32], transfer.D);
        if (hasEf)
        {
            WriteS15Fixed16(pSpan[32..36], transfer.E);
            WriteS15Fixed16(pSpan[36..40], transfer.F);
        }
        return para;
    }

    private static float ReadS15Fixed16(ReadOnlySpan<byte> bytes) =>
        BinaryPrimitives.ReadInt32BigEndian(bytes) / 65536f;

    private static void WriteS15Fixed16(Span<byte> bytes, float value)
    {
        int fixedVal = (int)Math.Round(Math.Clamp((double)value, -32768.0, 32767.99998) * 65536.0);
        BinaryPrimitives.WriteInt32BigEndian(bytes, fixedVal);
    }

    private static int Align4(int value) => (value + 3) & ~3;

    private static ulong ComputeFnv1a64(byte[] data)
    {
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < data.Length; i++)
        {
            hash ^= data[i];
            hash *= 1099511628211UL;
        }
        return hash;
    }
}
