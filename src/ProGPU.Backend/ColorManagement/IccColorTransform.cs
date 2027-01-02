using System;
using System.Numerics;

namespace ProGPU.Backend;

/// <summary>
/// Baked 3D color lookup table (RGBA16F-compatible) generated from an <see cref="IccColorTransform"/>
/// for O(1) hardware trilinear evaluation inside ProGPU's color management resolve shader.
/// </summary>
public sealed class Icc3DLutData
{
    public int GridSize { get; }
    public bool UsesPqShaperDomain { get; }
    public float ShaperMaxLinearValue { get; }
    public float[] RgbaFloatPixels { get; }
    public ulong TransformHash { get; }

    internal Icc3DLutData(
        int gridSize,
        bool usesPqShaperDomain,
        float shaperMaxLinearValue,
        float[] rgbaFloatPixels,
        ulong transformHash)
    {
        GridSize = gridSize;
        UsesPqShaperDomain = usesPqShaperDomain;
        ShaperMaxLinearValue = shaperMaxLinearValue;
        RgbaFloatPixels = rgbaFloatPixels;
        TransformHash = transformHash;
    }

    /// <summary>
    /// Converts the RGBA32F LUT texels into tightly packed IEEE 754 binary16 (RGBA16F) bytes
    /// suitable for direct upload to a WebGPU <c>Rgba16float</c> 3D texture.
    /// </summary>
    public byte[] ToRgba16FloatBytes()
    {
        int count = RgbaFloatPixels.Length;
        var bytes = new byte[count * 2];
        for (int i = 0; i < count; i++)
        {
            ushort h = BitConverter.HalfToUInt16Bits((Half)RgbaFloatPixels[i]);
            bytes[i * 2] = (byte)(h & 0xFF);
            bytes[i * 2 + 1] = (byte)(h >> 8);
        }
        return bytes;
    }
}

/// <summary>
/// Executable color transformation between two <see cref="IccColorProfile"/> instances
/// (or <see cref="ProGpuColorSpace"/> descriptors) supporting analytical matrix-shaper paths,
/// multi-dimensional CLUT (<c>A2B</c>/<c>B2A</c>) pipelines, CIE Lab/XYZ D50 PCS conversion,
/// rendering intents (including Absolute Colorimetric white-point scaling), and GPU 3D LUT baking.
/// </summary>
public sealed class IccColorTransform
{
    private readonly IccColorProfile _source;
    private readonly IccColorProfile _destination;
    private readonly IccRenderingIntent _intent;
    private readonly bool _blackPointCompensation;

    private readonly bool _isIdentity;
    private readonly bool _isAnalyticalRgb;
    private readonly ColorTransferParameters _srcAnalyticalTransfer;
    private readonly ColorTransferParameters _dstAnalyticalTransfer;
    private readonly ColorMatrix3x3 _analyticalLinearMatrix;
    private readonly ColorMatrix3x3 _dstXyzD50ToRgb;
    private readonly bool _hasDstMatrix;
    private readonly Vector3 _absWhiteScale;

    public IccColorProfile Source => _source;
    public IccColorProfile Destination => _destination;
    public IccRenderingIntent Intent => _intent;
    public bool BlackPointCompensation => _blackPointCompensation;
    public bool IsIdentity => _isIdentity;
    public bool IsAnalyticalRgb => _isAnalyticalRgb;
    public ulong TransformHash { get; }

    private IccColorTransform(
        IccColorProfile source,
        IccColorProfile destination,
        IccRenderingIntent intent,
        bool blackPointCompensation)
    {
        _source = source;
        _destination = destination;
        _intent = intent;
        _blackPointCompensation = blackPointCompensation;

        _isIdentity = source.ContentEquals(destination) && intent != IccRenderingIntent.AbsoluteColorimetric;

        // Absolute colorimetric scales PCS D50 XYZ by (srcWhite / dstWhite)
        _absWhiteScale = Vector3.One;
        if (intent == IccRenderingIntent.AbsoluteColorimetric &&
            source.MediaWhitePointXyz is { } srcW &&
            destination.MediaWhitePointXyz is { } dstW &&
            dstW.X > 1e-5f && dstW.Y > 1e-5f && dstW.Z > 1e-5f)
        {
            _absWhiteScale = new Vector3(srcW.X / dstW.X, srcW.Y / dstW.Y, srcW.Z / dstW.Z);
        }

        if (destination.MatrixToXyzD50 is { } dstMat && dstMat.TryInvert(out var dstInv))
        {
            _dstXyzD50ToRgb = dstInv;
            _hasDstMatrix = true;
        }
        else if (destination.Cicp is { } dstCicp &&
                 ProGpuColorSpace.FromCicp(dstCicp.ColorPrimaries, dstCicp.TransferCharacteristics) is { } dstCs)
        {
            _dstXyzD50ToRgb = dstCs.XyzD50ToRgb;
            _hasDstMatrix = true;
        }

        if (!_isIdentity &&
            TryExtractAnalyticalRgb(source, out var srcTransfer, out var srcToXyz) &&
            TryExtractAnalyticalRgb(destination, out var dstTransfer, out var dstToXyz) &&
            dstToXyz.TryInvert(out var invDstToXyz))
        {
            _isAnalyticalRgb = true;
            _srcAnalyticalTransfer = srcTransfer;
            _dstAnalyticalTransfer = dstTransfer;

            ColorMatrix3x3 pcsMatrix = srcToXyz;
            if (intent == IccRenderingIntent.AbsoluteColorimetric)
            {
                var scaleMat = new ColorMatrix3x3(
                    _absWhiteScale.X, 0f, 0f,
                    0f, _absWhiteScale.Y, 0f,
                    0f, 0f, _absWhiteScale.Z);
                pcsMatrix = ColorMatrix3x3.Concat(scaleMat, srcToXyz);
            }

            var combined = ColorMatrix3x3.Concat(invDstToXyz, pcsMatrix);
            _analyticalLinearMatrix = combined.IsApproximatelyIdentity() ? ColorMatrix3x3.Identity : combined;
        }

        unchecked
        {
            ulong h = 14695981039346656037UL;
            h = (h ^ source.ContentHash) * 1099511628211UL;
            h = (h ^ destination.ContentHash) * 1099511628211UL;
            h = (h ^ (ulong)intent) * 1099511628211UL;
            h = (h ^ (blackPointCompensation ? 1UL : 0UL)) * 1099511628211UL;
            TransformHash = h;
        }
    }

    public static IccColorTransform Create(
        IccColorProfile source,
        IccColorProfile destination,
        IccRenderingIntent intent = IccRenderingIntent.RelativeColorimetric,
        bool blackPointCompensation = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        return new IccColorTransform(source, destination, intent, blackPointCompensation);
    }

    public static IccColorTransform Create(
        ProGpuColorSpace source,
        ProGpuColorSpace destination,
        IccRenderingIntent intent = IccRenderingIntent.RelativeColorimetric,
        bool blackPointCompensation = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        return Create(
            source.IccProfile ?? IccColorProfile.CreateFromColorSpace(source),
            destination.IccProfile ?? IccColorProfile.CreateFromColorSpace(destination),
            intent,
            blackPointCompensation);
    }

    /// <summary>
    /// Returns true if this transform can be executed analytically on GPU without a 3D LUT
    /// (source EOTF -> 3x3 linear matrix -> destination OETF).
    /// </summary>
    public bool TryGetAnalyticalGpuParameters(
        out ColorTransferParameters sourceTransfer,
        out ColorMatrix3x3 linearGamutMatrix,
        out ColorTransferParameters destinationTransfer)
    {
        if (_isIdentity)
        {
            sourceTransfer = ColorTransferParameters.Linear;
            linearGamutMatrix = ColorMatrix3x3.Identity;
            destinationTransfer = ColorTransferParameters.Linear;
            return true;
        }

        if (_isAnalyticalRgb)
        {
            sourceTransfer = _srcAnalyticalTransfer;
            linearGamutMatrix = _analyticalLinearMatrix;
            destinationTransfer = _dstAnalyticalTransfer;
            return true;
        }

        sourceTransfer = default;
        linearGamutMatrix = ColorMatrix3x3.Identity;
        destinationTransfer = default;
        return false;
    }

    /// <summary>
    /// Transforms a single straight RGB triplet from source profile space to destination profile space.
    /// </summary>
    public Vector3 TransformRgb(Vector3 rgb)
    {
        if (_isIdentity)
        {
            return rgb;
        }

        if (_isAnalyticalRgb)
        {
            var lin = _srcAnalyticalTransfer.ToLinearRgb(rgb);
            if (!_analyticalLinearMatrix.IsApproximatelyIdentity())
            {
                lin = _analyticalLinearMatrix.Transform(lin);
            }
            return _dstAnalyticalTransfer.FromLinearRgb(lin);
        }

        Vector3 pcsXyz = SourceToPcsXyz(rgb);
        if (_intent == IccRenderingIntent.AbsoluteColorimetric)
        {
            pcsXyz *= _absWhiteScale;
        }
        return PcsXyzToDestination(pcsXyz);
    }

    /// <summary>
    /// Transforms an RGBA32F pixel buffer in place or out of place.
    /// </summary>
    public void TransformRgbaFloat(
        ReadOnlySpan<float> source,
        Span<float> destination,
        bool premultiplied = false)
    {
        if (source.Length % 4 != 0)
        {
            throw new ArgumentException("Source float buffer length must be a multiple of 4 (RGBA).", nameof(source));
        }
        if (destination.Length < source.Length)
        {
            throw new ArgumentException("Destination buffer is smaller than source.", nameof(destination));
        }

        if (_isIdentity)
        {
            source.CopyTo(destination);
            return;
        }

        for (int i = 0; i < source.Length; i += 4)
        {
            float a = source[i + 3];
            Vector3 rgb;
            if (premultiplied)
            {
                if (a <= 1e-6f)
                {
                    destination[i] = 0f;
                    destination[i + 1] = 0f;
                    destination[i + 2] = 0f;
                    destination[i + 3] = MathF.Max(a, 0f);
                    continue;
                }
                rgb = new Vector3(source[i] / a, source[i + 1] / a, source[i + 2] / a);
            }
            else
            {
                rgb = new Vector3(source[i], source[i + 1], source[i + 2]);
            }

            Vector3 mapped = TransformRgb(rgb);
            if (premultiplied)
            {
                mapped *= a;
            }
            destination[i] = mapped.X;
            destination[i + 1] = mapped.Y;
            destination[i + 2] = mapped.Z;
            destination[i + 3] = a;
        }
    }

    /// <summary>
    /// Transforms an RGBA8 byte buffer in place or out of place.
    /// </summary>
    public void TransformRgba8(
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        bool premultiplied = false)
    {
        if (source.Length % 4 != 0)
        {
            throw new ArgumentException("Source byte buffer length must be a multiple of 4 (RGBA8).", nameof(source));
        }
        if (destination.Length < source.Length)
        {
            throw new ArgumentException("Destination buffer is smaller than source.", nameof(destination));
        }

        if (_isIdentity)
        {
            source.CopyTo(destination);
            return;
        }

        const float inv255 = 1f / 255f;
        for (int i = 0; i < source.Length; i += 4)
        {
            byte aByte = source[i + 3];
            if (premultiplied && aByte == 0)
            {
                destination[i] = 0;
                destination[i + 1] = 0;
                destination[i + 2] = 0;
                destination[i + 3] = 0;
                continue;
            }

            float a = aByte * inv255;
            Vector3 rgb = premultiplied
                ? new Vector3(source[i] * inv255 / a, source[i + 1] * inv255 / a, source[i + 2] * inv255 / a)
                : new Vector3(source[i] * inv255, source[i + 1] * inv255, source[i + 2] * inv255);

            Vector3 mapped = TransformRgb(rgb);
            if (premultiplied)
            {
                mapped *= a;
            }

            destination[i] = FloatToByte(mapped.X);
            destination[i + 1] = FloatToByte(mapped.Y);
            destination[i + 2] = FloatToByte(mapped.Z);
            destination[i + 3] = aByte;
        }
    }

    /// <summary>
    /// Bakes this ICC color transform into a GPU-ready 3D lookup table (<paramref name="gridSize"/>³).
    /// When <paramref name="usePqShaperDomain"/> is true, LUT input axes are PQ-shaped up to
    /// <paramref name="shaperMaxLinearValue"/> so HDR linear values (&gt; 1.0) map with perceptual precision.
    /// </summary>
    public Icc3DLutData Bake3DLut(
        int gridSize = 33,
        bool usePqShaperDomain = false,
        float shaperMaxLinearValue = 16f)
    {
        if (gridSize < 2 || gridSize > 65)
        {
            throw new ArgumentOutOfRangeException(nameof(gridSize), "3D LUT grid size must be between 2 and 65.");
        }

        float maxLinear = MathF.Max(shaperMaxLinearValue, 1f);
        float maxNits = Math.Clamp(maxLinear * HdrDisplayMetadata.DefaultPaperWhiteNits, 100f, 10000f);
        float maxPq = ColorTransferParameters.LinearNitsToPq(maxNits);

        var pixels = new float[gridSize * gridSize * gridSize * 4];
        float invMax = 1f / (gridSize - 1);
        int idx = 0;

        // WebGPU 3D texture memory layout: Z (blue) slowest, Y (green) middle, X (red) fastest
        for (int b = 0; b < gridSize; b++)
        {
            float bf = b * invMax;
            float bIn = usePqShaperDomain
                ? ColorTransferParameters.PqToLinearNits(bf * maxPq) / HdrDisplayMetadata.DefaultPaperWhiteNits
                : bf;

            for (int g = 0; g < gridSize; g++)
            {
                float gf = g * invMax;
                float gIn = usePqShaperDomain
                    ? ColorTransferParameters.PqToLinearNits(gf * maxPq) / HdrDisplayMetadata.DefaultPaperWhiteNits
                    : gf;

                for (int r = 0; r < gridSize; r++)
                {
                    float rf = r * invMax;
                    float rIn = usePqShaperDomain
                        ? ColorTransferParameters.PqToLinearNits(rf * maxPq) / HdrDisplayMetadata.DefaultPaperWhiteNits
                        : rf;

                    Vector3 mapped = TransformRgb(new Vector3(rIn, gIn, bIn));
                    pixels[idx++] = mapped.X;
                    pixels[idx++] = mapped.Y;
                    pixels[idx++] = mapped.Z;
                    pixels[idx++] = 1f;
                }
            }
        }

        return new Icc3DLutData(gridSize, usePqShaperDomain, maxLinear, pixels, TransformHash);
    }

    private Vector3 SourceToPcsXyz(Vector3 rgb)
    {
        if (_source.GetA2B(_intent) is { } a2b)
        {
            Vector3 pcs = a2b.Evaluate3(rgb);
            return _source.Pcs == IccColorProfile.SpaceLab
                ? IccLabToXyzD50(pcs)
                : DecodeIccLutXyz(pcs);
        }

        if (_source.DataColorSpace == IccColorProfile.SpaceGray && _source.GrayTrc is { } kTrc)
        {
            float l = kTrc.EvaluateForward(0.212639f * rgb.X + 0.715169f * rgb.Y + 0.072192f * rgb.Z);
            return ColorMatrix3x3.WhitePointD50Xyz * l;
        }

        if (_source.Cicp is { } cicp &&
            ProGpuColorSpace.FromCicp(cicp.ColorPrimaries, cicp.TransferCharacteristics) is { } cs)
        {
            return cs.RgbToXyzD50.Transform(cs.Transfer.ToLinearRgb(rgb));
        }

        if (_source.MatrixToXyzD50 is { } mat)
        {
            var lin = new Vector3(
                (_source.RedTrc ?? IccToneCurve.Identity).EvaluateForward(rgb.X),
                (_source.GreenTrc ?? IccToneCurve.Identity).EvaluateForward(rgb.Y),
                (_source.BlueTrc ?? IccToneCurve.Identity).EvaluateForward(rgb.Z));
            return mat.Transform(lin);
        }

        return ColorMatrix3x3.SrgbToXyzD50.Transform(ColorTransferParameters.Srgb.ToLinearRgb(rgb));
    }

    private Vector3 PcsXyzToDestination(Vector3 pcsXyz)
    {
        if (_destination.GetB2A(_intent) is { } b2a)
        {
            Vector3 pcsInput = _destination.Pcs == IccColorProfile.SpaceLab
                ? XyzD50ToIccLab(pcsXyz)
                : EncodeIccLutXyz(pcsXyz);
            return b2a.Evaluate3(pcsInput);
        }

        if (_destination.DataColorSpace == IccColorProfile.SpaceGray && _destination.GrayTrc is { } kTrc)
        {
            float g = kTrc.EvaluateInverse(pcsXyz.Y);
            return new Vector3(g, g, g);
        }

        if (_destination.Cicp is { } cicp &&
            ProGpuColorSpace.FromCicp(cicp.ColorPrimaries, cicp.TransferCharacteristics) is { } cs)
        {
            return cs.Transfer.FromLinearRgb(cs.XyzD50ToRgb.Transform(pcsXyz));
        }

        if (_hasDstMatrix)
        {
            var lin = _dstXyzD50ToRgb.Transform(pcsXyz);
            return new Vector3(
                (_destination.RedTrc ?? IccToneCurve.Identity).EvaluateInverse(lin.X),
                (_destination.GreenTrc ?? IccToneCurve.Identity).EvaluateInverse(lin.Y),
                (_destination.BlueTrc ?? IccToneCurve.Identity).EvaluateInverse(lin.Z));
        }

        return ColorTransferParameters.Srgb.FromLinearRgb(ColorMatrix3x3.XyzD50ToSrgb.Transform(pcsXyz));
    }

    private static bool TryExtractAnalyticalRgb(
        IccColorProfile profile,
        out ColorTransferParameters transfer,
        out ColorMatrix3x3 toXyzD50)
    {
        if (profile.RequiresLutEvaluation)
        {
            transfer = default;
            toXyzD50 = default;
            return false;
        }

        if (profile.Cicp is { } cicp &&
            ProGpuColorSpace.FromCicp(cicp.ColorPrimaries, cicp.TransferCharacteristics) is { } cs)
        {
            transfer = cs.Transfer;
            toXyzD50 = cs.RgbToXyzD50;
            return true;
        }

        if (profile.MatrixToXyzD50 is { } mat &&
            profile.RedTrc?.Parametric is { } rParam)
        {
            transfer = rParam;
            toXyzD50 = mat;
            return true;
        }

        transfer = default;
        toXyzD50 = default;
        return false;
    }

    /// <summary>
    /// ICC u1Fixed15 PCS XYZ encoding in LUT tables (1.0 maps to 32768/65535 = 0.5000076).
    /// </summary>
    private static Vector3 DecodeIccLutXyz(Vector3 encoded) =>
        encoded * (65535f / 32768f);

    private static Vector3 EncodeIccLutXyz(Vector3 xyz) =>
        Vector3.Clamp(xyz * (32768f / 65535f), Vector3.Zero, Vector3.One);

    /// <summary>
    /// Converts ICC v4 normalized PCS Lab ([0,1]³) to CIE XYZ D50.
    /// </summary>
    public static Vector3 IccLabToXyzD50(Vector3 iccLab)
    {
        float lStar = iccLab.X * 100f;
        float aStar = iccLab.Y * 255f - 128f;
        float bStar = iccLab.Z * 255f - 128f;

        float fy = (lStar + 16f) / 116f;
        float fx = aStar / 500f + fy;
        float fz = fy - bStar / 200f;

        const float delta = 6f / 29f;
        const float deltaSq3 = 3f * delta * delta;
        const float offset = 4f / 29f;

        float xr = fx > delta ? fx * fx * fx : (fx - offset) * deltaSq3;
        float yr = fy > delta ? fy * fy * fy : (fy - offset) * deltaSq3;
        float zr = fz > delta ? fz * fz * fz : (fz - offset) * deltaSq3;

        return new Vector3(
            xr * ColorMatrix3x3.WhitePointD50Xyz.X,
            yr * ColorMatrix3x3.WhitePointD50Xyz.Y,
            zr * ColorMatrix3x3.WhitePointD50Xyz.Z);
    }

    /// <summary>
    /// Converts CIE XYZ D50 to ICC v4 normalized PCS Lab ([0,1]³).
    /// </summary>
    public static Vector3 XyzD50ToIccLab(Vector3 xyz)
    {
        float xr = MathF.Max(xyz.X / ColorMatrix3x3.WhitePointD50Xyz.X, 0f);
        float yr = MathF.Max(xyz.Y / ColorMatrix3x3.WhitePointD50Xyz.Y, 0f);
        float zr = MathF.Max(xyz.Z / ColorMatrix3x3.WhitePointD50Xyz.Z, 0f);

        const float epsilon = 216f / 24389f;
        const float kappa = 24389f / 27f;

        static float F(float t) => t > epsilon ? MathF.Cbrt(t) : (kappa * t + 16f) / 116f;

        float fx = F(xr);
        float fy = F(yr);
        float fz = F(zr);

        float lStar = 116f * fy - 16f;
        float aStar = 500f * (fx - fy);
        float bStar = 200f * (fy - fz);

        return new Vector3(
            Math.Clamp(lStar / 100f, 0f, 1f),
            Math.Clamp((aStar + 128f) / 255f, 0f, 1f),
            Math.Clamp((bStar + 128f) / 255f, 0f, 1f));
    }

    private static byte FloatToByte(float value)
    {
        if (!float.IsFinite(value) || value <= 0f) return 0;
        if (value >= 1f) return 255;
        return (byte)(value * 255f + 0.5f);
    }
}
