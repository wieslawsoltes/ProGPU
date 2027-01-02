using System.Globalization;
using System.Numerics;
using System.Text;

namespace ProGPU.Media.Editing;

/// <summary>
/// Selects how 3D LUT grid samples are reconstructed in GPU and CPU grading.
/// </summary>
public enum ColorLutInterpolationMode
{
    Trilinear = 0,
    Tetrahedral = 1
}

/// <summary>
/// Controls transfer-function shaping around 3D LUT evaluation.
/// </summary>
public enum ColorLutColorSpaceMode
{
    Direct = 0,
    SrgbToLinearLut = 1,
    LinearToSrgbLut = 2
}

/// <summary>
/// Immutable 3D color lookup table stored in standard Adobe/Iridas .cube order
/// (Red varies fastest, then Green, then Blue). Provides deterministic content
/// hashing for GPU 3D texture caching, .cube import/export, cinematic presets,
/// and exact CPU trilinear/tetrahedral reference evaluators.
/// </summary>
public sealed class ColorLut3D
{
    public const int MinimumDimension = 2;
    public const int MaximumDimension = 65;

    private readonly Vector3[] _entries;

    public ColorLut3D(
        int size,
        ReadOnlySpan<Vector3> entries,
        Vector3? domainMin = null,
        Vector3? domainMax = null,
        string? title = null)
    {
        if (size is < MinimumDimension or > MaximumDimension)
        {
            throw new ArgumentOutOfRangeException(
                nameof(size),
                $"3D LUT size must be between {MinimumDimension} and {MaximumDimension}.");
        }

        int expectedCount = checked(size * size * size);
        if (entries.Length != expectedCount)
        {
            throw new ArgumentException(
                $"A {size}x{size}x{size} 3D LUT requires exactly {expectedCount} RGB entries, found {entries.Length}.",
                nameof(entries));
        }

        Vector3 min = domainMin ?? Vector3.Zero;
        Vector3 max = domainMax ?? Vector3.One;
        if (!IsFinite(min) || !IsFinite(max) ||
            max.X <= min.X || max.Y <= min.Y || max.Z <= min.Z)
        {
            throw new ArgumentOutOfRangeException(
                nameof(domainMax),
                "LUT domain bounds must be finite with DomainMax strictly greater than DomainMin on every channel.");
        }

        _entries = new Vector3[expectedCount];
        for (int index = 0; index < expectedCount; index++)
        {
            Vector3 entry = entries[index];
            if (!IsFinite(entry))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(entries),
                    $"LUT entry at index {index} must be finite.");
            }
            _entries[index] = entry;
        }

        Size = size;
        DomainMin = min;
        DomainMax = max;
        Title = title ?? string.Empty;
        ContentHash = ComputeContentHash(size, min, max, _entries);
    }

    public int Size { get; }

    public Vector3 DomainMin { get; }

    public Vector3 DomainMax { get; }

    public string Title { get; }

    public ulong ContentHash { get; }

    public ReadOnlySpan<Vector3> Entries => _entries;

    public Vector3 GetEntry(int r, int g, int b)
    {
        int maxIndex = Size - 1;
        int cr = Math.Clamp(r, 0, maxIndex);
        int cg = Math.Clamp(g, 0, maxIndex);
        int cb = Math.Clamp(b, 0, maxIndex);
        return _entries[(cb * Size + cg) * Size + cr];
    }

    /// <summary>
    /// Converts the 3D LUT cube into RGBA16F half-float texels ordered for
    /// WebGPU <c>WritePixelsVolume</c> (X = Red, Y = Green, Z = Blue).
    /// </summary>
    public ushort[] ToRgba16FloatTexels()
    {
        var texels = new ushort[checked(_entries.Length * 4)];
        ushort oneHalf = BitConverter.HalfToUInt16Bits((Half)1f);
        for (int index = 0; index < _entries.Length; index++)
        {
            Vector3 rgb = _entries[index];
            int dst = index * 4;
            texels[dst] = BitConverter.HalfToUInt16Bits((Half)rgb.X);
            texels[dst + 1] = BitConverter.HalfToUInt16Bits((Half)rgb.Y);
            texels[dst + 2] = BitConverter.HalfToUInt16Bits((Half)rgb.Z);
            texels[dst + 3] = oneHalf;
        }
        return texels;
    }

    /// <summary>
    /// Evaluates the 3D LUT on the CPU using the requested interpolation mode.
    /// Serves as the exact mathematical reference oracle for the GPU compute shader.
    /// </summary>
    public Vector3 Evaluate(
        Vector3 rgb,
        ColorLutInterpolationMode mode = ColorLutInterpolationMode.Tetrahedral)
    {
        Vector3 span = Vector3.Max(DomainMax - DomainMin, new Vector3(1e-6f));
        Vector3 normalized = Vector3.Clamp((rgb - DomainMin) / span, Vector3.Zero, Vector3.One);
        Vector3 scaled = normalized * (Size - 1);
        return mode == ColorLutInterpolationMode.Tetrahedral
            ? EvaluateTetrahedralScaled(scaled)
            : EvaluateTrilinearScaled(scaled);
    }

    private Vector3 EvaluateTrilinearScaled(Vector3 scaled)
    {
        int maxIdx = Size - 1;
        int r0 = Math.Clamp((int)MathF.Floor(scaled.X), 0, maxIdx);
        int g0 = Math.Clamp((int)MathF.Floor(scaled.Y), 0, maxIdx);
        int b0 = Math.Clamp((int)MathF.Floor(scaled.Z), 0, maxIdx);
        int r1 = Math.Min(r0 + 1, maxIdx);
        int g1 = Math.Min(g0 + 1, maxIdx);
        int b1 = Math.Min(b0 + 1, maxIdx);
        float fr = scaled.X - r0;
        float fg = scaled.Y - g0;
        float fb = scaled.Z - b0;

        Vector3 c000 = GetEntry(r0, g0, b0);
        Vector3 c100 = GetEntry(r1, g0, b0);
        Vector3 c010 = GetEntry(r0, g1, b0);
        Vector3 c110 = GetEntry(r1, g1, b0);
        Vector3 c001 = GetEntry(r0, g0, b1);
        Vector3 c101 = GetEntry(r1, g0, b1);
        Vector3 c011 = GetEntry(r0, g1, b1);
        Vector3 c111 = GetEntry(r1, g1, b1);

        Vector3 c00 = Vector3.Lerp(c000, c100, fr);
        Vector3 c10 = Vector3.Lerp(c010, c110, fr);
        Vector3 c01 = Vector3.Lerp(c001, c101, fr);
        Vector3 c11 = Vector3.Lerp(c011, c111, fr);
        Vector3 c0 = Vector3.Lerp(c00, c10, fg);
        Vector3 c1 = Vector3.Lerp(c01, c11, fg);
        return Vector3.Lerp(c0, c1, fb);
    }

    private Vector3 EvaluateTetrahedralScaled(Vector3 scaled)
    {
        int maxIdx = Size - 1;
        int r0 = Math.Clamp((int)MathF.Floor(scaled.X), 0, maxIdx);
        int g0 = Math.Clamp((int)MathF.Floor(scaled.Y), 0, maxIdx);
        int b0 = Math.Clamp((int)MathF.Floor(scaled.Z), 0, maxIdx);
        int r1 = Math.Min(r0 + 1, maxIdx);
        int g1 = Math.Min(g0 + 1, maxIdx);
        int b1 = Math.Min(b0 + 1, maxIdx);
        float fr = scaled.X - r0;
        float fg = scaled.Y - g0;
        float fb = scaled.Z - b0;

        Vector3 c000 = GetEntry(r0, g0, b0);
        Vector3 c111 = GetEntry(r1, g1, b1);

        if (fr >= fg)
        {
            if (fg >= fb)
            {
                Vector3 c100 = GetEntry(r1, g0, b0);
                Vector3 c110 = GetEntry(r1, g1, b0);
                return c000 + (c100 - c000) * fr + (c110 - c100) * fg + (c111 - c110) * fb;
            }
            if (fr >= fb)
            {
                Vector3 c100 = GetEntry(r1, g0, b0);
                Vector3 c101 = GetEntry(r1, g0, b1);
                return c000 + (c100 - c000) * fr + (c111 - c101) * fg + (c101 - c100) * fb;
            }
            else
            {
                Vector3 c001 = GetEntry(r0, g0, b1);
                Vector3 c101 = GetEntry(r1, g0, b1);
                return c000 + (c101 - c001) * fr + (c111 - c101) * fg + (c001 - c000) * fb;
            }
        }
        else
        {
            if (fb >= fg)
            {
                Vector3 c001 = GetEntry(r0, g0, b1);
                Vector3 c011 = GetEntry(r0, g1, b1);
                return c000 + (c111 - c011) * fr + (c011 - c001) * fg + (c001 - c000) * fb;
            }
            if (fb >= fr)
            {
                Vector3 c010 = GetEntry(r0, g1, b0);
                Vector3 c011 = GetEntry(r0, g1, b1);
                return c000 + (c111 - c011) * fr + (c010 - c000) * fg + (c011 - c010) * fb;
            }
            else
            {
                Vector3 c010 = GetEntry(r0, g1, b0);
                Vector3 c110 = GetEntry(r1, g1, b0);
                return c000 + (c110 - c010) * fr + (c010 - c000) * fg + (c111 - c110) * fb;
            }
        }
    }

    public static ColorLut3D CreateIdentity(int size = 17, string title = "Identity") =>
        CreateFromTransform(size, static rgb => rgb, title);

    public static ColorLut3D CreateInverse(int size = 17, string title = "Invert") =>
        CreateFromTransform(size, static rgb => Vector3.One - rgb, title);

    public static ColorLut3D CreateWarmFilmic(int size = 17, string title = "Warm Filmic") =>
        CreateFromTransform(
            size,
            static rgb =>
            {
                // Soft filmic S-curve with warm highlights and deep cool shadows
                Vector3 sCurve = rgb * rgb * (new Vector3(3f) - 2f * rgb);
                Vector3 graded = Vector3.Lerp(rgb, sCurve, 0.35f);
                float luma = Vector3.Dot(graded, new Vector3(0.2126f, 0.7152f, 0.0722f));
                Vector3 shadowTint = new(-0.02f, 0.005f, 0.035f);
                Vector3 highlightTint = new(0.055f, 0.02f, -0.045f);
                graded += shadowTint * (1f - luma) + highlightTint * luma;
                return Vector3.Clamp(graded, Vector3.Zero, Vector3.One);
            },
            title);

    public static ColorLut3D CreateTealOrange(int size = 17, string title = "Teal & Orange") =>
        CreateFromTransform(
            size,
            static rgb =>
            {
                float luma = Vector3.Dot(rgb, new Vector3(0.2126f, 0.7152f, 0.0722f));
                Vector3 teal = new(0.02f, 0.32f, 0.42f);
                Vector3 orange = new(1.0f, 0.62f, 0.24f);
                Vector3 target = Vector3.Lerp(teal, orange, luma);
                return Vector3.Clamp(Vector3.Lerp(rgb, target, 0.38f), Vector3.Zero, Vector3.One);
            },
            title);

    public static ColorLut3D CreateMonochromeContrast(int size = 17, string title = "Monochrome Contrast") =>
        CreateFromTransform(
            size,
            static rgb =>
            {
                float luma = Vector3.Dot(rgb, new Vector3(0.2126f, 0.7152f, 0.0722f));
                float contrasted = Math.Clamp((luma - 0.5f) * 1.25f + 0.5f, 0f, 1f);
                return new Vector3(contrasted);
            },
            title);

    public static ColorLut3D CreateFromTransform(
        int size,
        Func<Vector3, Vector3> transform,
        string? title = null,
        Vector3? domainMin = null,
        Vector3? domainMax = null)
    {
        ArgumentNullException.ThrowIfNull(transform);
        if (size is < MinimumDimension or > MaximumDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }

        Vector3 min = domainMin ?? Vector3.Zero;
        Vector3 max = domainMax ?? Vector3.One;
        Vector3 span = max - min;
        var entries = new Vector3[checked(size * size * size)];
        float invMax = 1f / (size - 1);
        int cursor = 0;
        for (int b = 0; b < size; b++)
        {
            float bf = min.Z + b * invMax * span.Z;
            for (int g = 0; g < size; g++)
            {
                float gf = min.Y + g * invMax * span.Y;
                for (int r = 0; r < size; r++)
                {
                    float rf = min.X + r * invMax * span.X;
                    entries[cursor++] = transform(new Vector3(rf, gf, bf));
                }
            }
        }
        return new ColorLut3D(size, entries, min, max, title);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z);

    private static ulong ComputeContentHash(
        int size,
        Vector3 domainMin,
        Vector3 domainMax,
        Vector3[] entries)
    {
        // FNV-1a 64-bit deterministic hash over exact IEEE-754 bits
        ulong hash = 14695981039346656037UL;
        hash = Mix(hash, (uint)size);
        hash = Mix(hash, domainMin);
        hash = Mix(hash, domainMax);
        for (int index = 0; index < entries.Length; index++)
        {
            hash = Mix(hash, entries[index]);
        }
        return hash;
    }

    private static ulong Mix(ulong hash, Vector3 v)
    {
        hash = Mix(hash, BitConverter.SingleToUInt32Bits(v.X));
        hash = Mix(hash, BitConverter.SingleToUInt32Bits(v.Y));
        return Mix(hash, BitConverter.SingleToUInt32Bits(v.Z));
    }

    private static ulong Mix(ulong hash, uint value)
    {
        hash ^= value;
        return hash * 1099511628211UL;
    }
}

/// <summary>
/// Clean-room parser and serializer for the industry-standard Adobe/Iridas
/// <c>.cube</c> 3D and 1D LUT text format (supporting <c>TITLE</c>,
/// <c>LUT_3D_SIZE</c>, <c>LUT_1D_SIZE</c>, <c>DOMAIN_MIN</c>, and <c>DOMAIN_MAX</c>).
/// A 1D <c>.cube</c> file is promoted cleanly into an exact diagonal 3D LUT cube.
/// </summary>
public static class CubeLutParser
{
    public static ColorLut3D Parse(string cubeText)
    {
        ArgumentNullException.ThrowIfNull(cubeText);
        using var reader = new StringReader(cubeText);
        return Parse(reader);
    }

    public static ColorLut3D Parse(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        string title = string.Empty;
        int? lut3DSize = null;
        int? lut1DSize = null;
        Vector3 domainMin = Vector3.Zero;
        Vector3 domainMax = Vector3.One;
        var entries = new List<Vector3>();

        string? rawLine;
        int lineNumber = 0;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            lineNumber++;
            ReadOnlySpan<char> line = rawLine.AsSpan().Trim();
            if (line.IsEmpty || line[0] == '#')
            {
                continue;
            }

            if (line.StartsWith("TITLE", StringComparison.OrdinalIgnoreCase))
            {
                ReadOnlySpan<char> rest = line[5..].Trim();
                if (rest.Length >= 2 && rest[0] == '"' && rest[^1] == '"')
                {
                    rest = rest[1..^1];
                }
                title = rest.ToString();
                continue;
            }

            if (line.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                if (lut1DSize.HasValue)
                {
                    throw new InvalidDataException(
                        $"Line {lineNumber}: .cube file cannot declare both LUT_1D_SIZE and LUT_3D_SIZE.");
                }
                lut3DSize = ParseIntHeader(line[11..], "LUT_3D_SIZE", lineNumber);
                continue;
            }

            if (line.StartsWith("LUT_1D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                if (lut3DSize.HasValue)
                {
                    throw new InvalidDataException(
                        $"Line {lineNumber}: .cube file cannot declare both LUT_3D_SIZE and LUT_1D_SIZE.");
                }
                lut1DSize = ParseIntHeader(line[11..], "LUT_1D_SIZE", lineNumber);
                continue;
            }

            if (line.StartsWith("DOMAIN_MIN", StringComparison.OrdinalIgnoreCase))
            {
                domainMin = ParseVector3(line[10..], lineNumber);
                continue;
            }

            if (line.StartsWith("DOMAIN_MAX", StringComparison.OrdinalIgnoreCase))
            {
                domainMax = ParseVector3(line[10..], lineNumber);
                continue;
            }

            if (line.StartsWith("LUT_3D_INPUT_RANGE", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("LUT_1D_INPUT_RANGE", StringComparison.OrdinalIgnoreCase))
            {
                string[] tokens = line.ToString().Split(
                    (char[]?)null,
                    StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length != 3 ||
                    !float.TryParse(tokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float minV) ||
                    !float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float maxV) ||
                    !float.IsFinite(minV) || !float.IsFinite(maxV))
                {
                    throw new InvalidDataException($"Line {lineNumber}: invalid LUT input range.");
                }
                domainMin = new Vector3(minV);
                domainMax = new Vector3(maxV);
                continue;
            }

            entries.Add(ParseVector3(line, lineNumber));
        }

        if (lut3DSize is { } size3D)
        {
            if (size3D is < ColorLut3D.MinimumDimension or > ColorLut3D.MaximumDimension)
            {
                throw new InvalidDataException(
                    $"LUT_3D_SIZE {size3D} is outside supported range [{ColorLut3D.MinimumDimension}, {ColorLut3D.MaximumDimension}].");
            }
            int expected = checked(size3D * size3D * size3D);
            if (entries.Count != expected)
            {
                throw new InvalidDataException(
                    $"Expected {expected} RGB entries for LUT_3D_SIZE {size3D}, found {entries.Count}.");
            }
            return new ColorLut3D(size3D, entries.ToArray(), domainMin, domainMax, title);
        }

        if (lut1DSize is { } size1D)
        {
            if (size1D < 2 || entries.Count != size1D)
            {
                throw new InvalidDataException(
                    $"Expected {size1D} RGB entries for LUT_1D_SIZE {size1D}, found {entries.Count}.");
            }
            int promotedSize = Math.Clamp(size1D, ColorLut3D.MinimumDimension, 33);
            return Promote1DLut(entries, promotedSize, domainMin, domainMax, title);
        }

        throw new InvalidDataException("The .cube LUT is missing LUT_3D_SIZE or LUT_1D_SIZE.");
    }

    public static string Serialize(ColorLut3D lut)
    {
        ArgumentNullException.ThrowIfNull(lut);

        var sb = new StringBuilder(lut.Entries.Length * 28 + 128);
        if (!string.IsNullOrWhiteSpace(lut.Title))
        {
            sb.Append("TITLE \"").Append(lut.Title.Replace("\"", "'", StringComparison.Ordinal)).AppendLine("\"");
        }
        sb.Append("LUT_3D_SIZE ").Append(lut.Size.ToString(CultureInfo.InvariantCulture)).AppendLine();
        if (lut.DomainMin != Vector3.Zero)
        {
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "DOMAIN_MIN {0:G9} {1:G9} {2:G9}\n",
                lut.DomainMin.X,
                lut.DomainMin.Y,
                lut.DomainMin.Z);
        }
        if (lut.DomainMax != Vector3.One)
        {
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "DOMAIN_MAX {0:G9} {1:G9} {2:G9}\n",
                lut.DomainMax.X,
                lut.DomainMax.Y,
                lut.DomainMax.Z);
        }

        ReadOnlySpan<Vector3> entries = lut.Entries;
        for (int index = 0; index < entries.Length; index++)
        {
            Vector3 rgb = entries[index];
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "{0:G9} {1:G9} {2:G9}\n",
                rgb.X,
                rgb.Y,
                rgb.Z);
        }
        return sb.ToString();
    }

    private static ColorLut3D Promote1DLut(
        List<Vector3> table1D,
        int cubeSize,
        Vector3 domainMin,
        Vector3 domainMax,
        string title)
    {
        Vector3 Sample1D(float normalized, int channel)
        {
            float scaled = Math.Clamp(normalized, 0f, 1f) * (table1D.Count - 1);
            int i0 = Math.Clamp((int)MathF.Floor(scaled), 0, table1D.Count - 1);
            int i1 = Math.Min(i0 + 1, table1D.Count - 1);
            float f = scaled - i0;
            return Vector3.Lerp(table1D[i0], table1D[i1], f);
        }

        var entries = new Vector3[cubeSize * cubeSize * cubeSize];
        float inv = 1f / (cubeSize - 1);
        int cursor = 0;
        for (int b = 0; b < cubeSize; b++)
        {
            float bv = Sample1D(b * inv, 2).Z;
            for (int g = 0; g < cubeSize; g++)
            {
                float gv = Sample1D(g * inv, 1).Y;
                for (int r = 0; r < cubeSize; r++)
                {
                    float rv = Sample1D(r * inv, 0).X;
                    entries[cursor++] = new Vector3(rv, gv, bv);
                }
            }
        }
        return new ColorLut3D(cubeSize, entries, domainMin, domainMax, title);
    }

    private static int ParseIntHeader(ReadOnlySpan<char> valueSpan, string header, int lineNumber)
    {
        string text = valueSpan.Trim().ToString();
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result))
        {
            throw new InvalidDataException($"Line {lineNumber}: invalid integer for {header}.");
        }
        return result;
    }

    private static Vector3 ParseVector3(ReadOnlySpan<char> valueSpan, int lineNumber)
    {
        string[] tokens = valueSpan.Trim().ToString().Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length != 3 ||
            !float.TryParse(tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(tokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
            !float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) ||
            !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
        {
            throw new InvalidDataException($"Line {lineNumber}: expected three finite floating-point numbers.");
        }
        return new Vector3(x, y, z);
    }
}
