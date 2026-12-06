using System.Runtime.InteropServices;

namespace ProGPU.Backend;

/// <summary>
/// Immutable paint-time coverage transfer. Default preserves the renderer's
/// existing coverage policy; shaping, glyph origins and font execution are
/// independent of this value.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct GlyphCoverageTransfer : IEquatable<GlyphCoverageTransfer>
{
    private readonly uint _encoding;

    private GlyphCoverageTransfer(uint encoding) => _encoding = encoding;

    /// <summary>Maximum valid coverage transfer encoding (0 legacy, 1..13 GDI+, 14..78 direct exponent).</summary>
    public const uint MaxEncoding = 78u;

    /// <summary>Zero is the legacy policy; 1..13 retain GDI+ contrast 0..12; 14..78 retain direct background exponent 0.5 + (encoding - 14) / 32.</summary>
    public uint Encoding => _encoding;

    /// <summary>True when this value encodes a direct background exponent (14..78).</summary>
    public bool IsDirectBackgroundExponent => _encoding is >= 14u and <= MaxEncoding;

    /// <summary>
    /// Selects the original GDI+ grayscale contrast transfer. This does not
    /// select a spatial sampler, ClearType, GDI font quality or glyph hinting.
    /// </summary>
    public static GlyphCoverageTransfer GdiPlusGrayscale(int contrast)
    {
        if ((uint)contrast > 12u)
            throw new ArgumentOutOfRangeException(nameof(contrast));
        return new GlyphCoverageTransfer((uint)contrast + 1u);
    }

    /// <summary>
    /// Selects a direct background exponent step in <c>[0..64]</c>, encoding
    /// <c>e = 0.5 + step / 32.0</c> (<c>[0.5..2.5]</c>, raw encoding <c>14..78</c>),
    /// matching C++ <c>progpu_native_scene_text_style.coverage_transfer</c> and
    /// <c>GlyphCoverageTransfer.wgsl</c>.
    /// </summary>
    public static GlyphCoverageTransfer DirectBackgroundExponentStep(int step)
    {
        if ((uint)step > 64u)
            throw new ArgumentOutOfRangeException(nameof(step));
        return new GlyphCoverageTransfer((uint)step + 14u);
    }

    /// <summary>
    /// Quantizes a background exponent in <c>[0.5, 2.5]</c> to the nearest 1/32 step
    /// (<c>14..78</c>) for <c>alpha = 1 - (1 - coverage)^e</c>.
    /// </summary>
    public static GlyphCoverageTransfer DirectBackgroundExponent(float exponent)
    {
        if (!float.IsFinite(exponent) || exponent < 0.5f || exponent > 2.5f)
            throw new ArgumentOutOfRangeException(nameof(exponent));
        int step = (int)MathF.Round((exponent - 0.5f) * 32f);
        return DirectBackgroundExponentStep(Math.Clamp(step, 0, 64));
    }

    public bool Equals(GlyphCoverageTransfer other) => _encoding == other._encoding;
    public override bool Equals(object? obj) => obj is GlyphCoverageTransfer other && Equals(other);
    public override int GetHashCode() => (int)_encoding;
    public static bool operator ==(GlyphCoverageTransfer left, GlyphCoverageTransfer right) => left.Equals(right);
    public static bool operator !=(GlyphCoverageTransfer left, GlyphCoverageTransfer right) => !left.Equals(right);
}
