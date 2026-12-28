using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Graphics.Effects;
using Windows.Storage.Streams;
using Color = Windows.UI.Color;

namespace Microsoft.Graphics.Canvas.Effects;

public enum EffectBorderMode
{
    Soft = 0,
    Hard = 1
}

public enum EffectOptimization
{
    Speed = 0,
    Balanced = 1,
    Quality = 2
}

public enum EffectChannelSelect
{
    Red = 0,
    Green = 1,
    Blue = 2,
    Alpha = 3
}

public enum EffectHueColorSpace
{
    Hsv = 0,
    Hsl = 1
}

public enum BlendEffectMode
{
    Multiply = 0,
    Screen = 1,
    Darken = 2,
    Lighten = 3,
    Dissolve = 4,
    ColorBurn = 5,
    LinearBurn = 6,
    DarkerColor = 7,
    LighterColor = 8,
    ColorDodge = 9,
    LinearDodge = 10,
    Overlay = 11,
    SoftLight = 12,
    HardLight = 13,
    VividLight = 14,
    LinearLight = 15,
    PinLight = 16,
    HardMix = 17,
    Difference = 18,
    Exclusion = 19,
    Hue = 20,
    Saturation = 21,
    Color = 22,
    Luminosity = 23,
    Subtract = 24,
    Division = 25
}

public enum MorphologyEffectMode
{
    Erode = 0,
    Dilate = 1
}

public enum EdgeDetectionEffectMode
{
    Sobel = 0,
    Prewitt = 1
}

public enum ColorManagementEffectQuality
{
    Proof = 0,
    Normal = 1,
    Best = 2
}

public enum ColorManagementProfileType
{
    Icc = 0,
    Simple = 1,
    Extended = 2
}

public enum ColorManagementAlphaMode
{
    Premultiplied = 0,
    Straight = 1
}

public enum TurbulenceEffectNoise
{
    FractalSum = 0,
    Turbulence = 1
}

public enum SamplerCoordinateMapping
{
    Unknown = 0,
    OneToOne = 1,
    Offset = 2
}

public struct Matrix5x4 : IEquatable<Matrix5x4>
{
    public float M11;
    public float M12;
    public float M13;
    public float M14;
    public float M21;
    public float M22;
    public float M23;
    public float M24;
    public float M31;
    public float M32;
    public float M33;
    public float M34;
    public float M41;
    public float M42;
    public float M43;
    public float M44;
    public float M51;
    public float M52;
    public float M53;
    public float M54;

    public static Matrix5x4 Identity => new()
    {
        M11 = 1f,
        M22 = 1f,
        M33 = 1f,
        M44 = 1f
    };

    public readonly Vector4 Transform(Vector4 input) => new(
        input.X * M11 + input.Y * M21 + input.Z * M31 + input.W * M41 + M51,
        input.X * M12 + input.Y * M22 + input.Z * M32 + input.W * M42 + M52,
        input.X * M13 + input.Y * M23 + input.Z * M33 + input.W * M43 + M53,
        input.X * M14 + input.Y * M24 + input.Z * M34 + input.W * M44 + M54);

    public readonly bool Equals(Matrix5x4 other) =>
        M11 == other.M11 && M12 == other.M12 && M13 == other.M13 && M14 == other.M14 &&
        M21 == other.M21 && M22 == other.M22 && M23 == other.M23 && M24 == other.M24 &&
        M31 == other.M31 && M32 == other.M32 && M33 == other.M33 && M34 == other.M34 &&
        M41 == other.M41 && M42 == other.M42 && M43 == other.M43 && M44 == other.M44 &&
        M51 == other.M51 && M52 == other.M52 && M53 == other.M53 && M54 == other.M54;

    public override readonly bool Equals(object? obj) => obj is Matrix5x4 other && Equals(other);

    public override readonly int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(M11); hash.Add(M22); hash.Add(M33); hash.Add(M44);
        hash.Add(M51); hash.Add(M52); hash.Add(M53); hash.Add(M54);
        return hash.ToHashCode();
    }

    public static bool operator ==(Matrix5x4 left, Matrix5x4 right) => left.Equals(right);
    public static bool operator !=(Matrix5x4 left, Matrix5x4 right) => !left.Equals(right);
}

public interface ICanvasEffect : ICanvasImage, IGraphicsEffect
{
    CanvasBufferPrecision? BufferPrecision { get; set; }

    bool CacheOutput { get; set; }

    void InvalidateSourceRectangle(
        ICanvasResourceCreatorWithDpi resourceCreator,
        uint sourceIndex,
        Rect invalidRectangle);

    Rect[] GetInvalidRectangles(ICanvasResourceCreatorWithDpi resourceCreator);

    Rect GetRequiredSourceRectangle(
        ICanvasResourceCreatorWithDpi renderTarget,
        Rect outputRectangle,
        ICanvasEffect sourceEffect,
        uint sourceIndex,
        Rect sourceBounds);

    Rect[] GetRequiredSourceRectangles(
        ICanvasResourceCreatorWithDpi renderTarget,
        Rect outputRectangle,
        ICanvasEffect[] sourceEffects,
        uint[] sourceIndices,
        Rect[] sourceBounds);
}

/// <summary>
/// Premultiplied linear/sRGB floating-point RGBA image buffer exchanged between
/// chained cross-platform Win2D effects without redundant GPU round-trips.
/// </summary>
internal sealed class EffectImageBuffer
{
    public EffectImageBuffer(int width, int height, float dpi, float originX = 0f, float originY = 0f)
    {
        Width = Math.Clamp(width, 1, CanvasContract.MaximumBitmapSizeInPixels);
        Height = Math.Clamp(height, 1, CanvasContract.MaximumBitmapSizeInPixels);
        Dpi = dpi > 0f && float.IsFinite(dpi) ? dpi : CanvasContract.DefaultDpi;
        OriginX = originX;
        OriginY = originY;
        Pixels = new float[checked(Width * Height * 4)];
    }

    public int Width { get; }
    public int Height { get; }
    public float Dpi { get; }
    public float OriginX { get; }
    public float OriginY { get; }
    public float[] Pixels { get; }

    public Vector4 GetPixel(int x, int y)
    {
        int i = (y * Width + x) * 4;
        return new Vector4(Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]);
    }

    public void SetPixel(int x, int y, Vector4 rgba)
    {
        int i = (y * Width + x) * 4;
        Pixels[i] = rgba.X;
        Pixels[i + 1] = rgba.Y;
        Pixels[i + 2] = rgba.Z;
        Pixels[i + 3] = rgba.W;
    }

    public Vector4 SampleClamped(int x, int y, CanvasEdgeBehavior edgeX, CanvasEdgeBehavior edgeY)
    {
        int sx = ApplyEdge(x, Width, edgeX);
        int sy = ApplyEdge(y, Height, edgeY);
        return GetPixel(sx, sy);
    }

    public Vector4 SampleZeroBorder(int x, int y)
    {
        if (x < 0 || x >= Width || y < 0 || y >= Height)
        {
            return Vector4.Zero;
        }
        return GetPixel(x, y);
    }

    public Vector4 SampleBilinear(
        float x,
        float y,
        CanvasEdgeBehavior? edgeX = null,
        CanvasEdgeBehavior? edgeY = null)
    {
        int x0 = (int)MathF.Floor(x);
        int y0 = (int)MathF.Floor(y);
        float fx = x - x0;
        float fy = y - y0;

        Vector4 c00 = edgeX.HasValue && edgeY.HasValue
            ? SampleClamped(x0, y0, edgeX.Value, edgeY.Value)
            : SampleZeroBorder(x0, y0);
        Vector4 c10 = edgeX.HasValue && edgeY.HasValue
            ? SampleClamped(x0 + 1, y0, edgeX.Value, edgeY.Value)
            : SampleZeroBorder(x0 + 1, y0);
        Vector4 c01 = edgeX.HasValue && edgeY.HasValue
            ? SampleClamped(x0, y0 + 1, edgeX.Value, edgeY.Value)
            : SampleZeroBorder(x0, y0 + 1);
        Vector4 c11 = edgeX.HasValue && edgeY.HasValue
            ? SampleClamped(x0 + 1, y0 + 1, edgeX.Value, edgeY.Value)
            : SampleZeroBorder(x0 + 1, y0 + 1);

        Vector4 top = Vector4.Lerp(c00, c10, fx);
        Vector4 bottom = Vector4.Lerp(c01, c11, fx);
        return Vector4.Lerp(top, bottom, fy);
    }

    public EffectImageBuffer Clone()
    {
        var copy = new EffectImageBuffer(Width, Height, Dpi, OriginX, OriginY);
        System.Buffer.BlockCopy(Pixels, 0, copy.Pixels, 0, Pixels.Length * sizeof(float));
        return copy;
    }

    public static EffectImageBuffer FromBitmap(CanvasBitmap bitmap)
    {
        int w = checked((int)bitmap.SizeInPixels.Width);
        int h = checked((int)bitmap.SizeInPixels.Height);
        var buf = new EffectImageBuffer(w, h, bitmap.Dpi);
        byte[] raw = bitmap.GetPixelBytes();
        int count = checked(w * h);
        bool isStraight = bitmap.AlphaMode == CanvasAlphaMode.Straight;
        bool isIgnore = bitmap.AlphaMode == CanvasAlphaMode.Ignore;

        switch (bitmap.Format)
        {
            case DirectXPixelFormat.B8G8R8A8UIntNormalized:
            case DirectXPixelFormat.B8G8R8A8UIntNormalizedSrgb:
            case DirectXPixelFormat.B8G8R8X8UIntNormalized:
            case DirectXPixelFormat.B8G8R8X8UIntNormalizedSrgb:
                for (int i = 0; i < count; i++)
                {
                    int o = i * 4;
                    float b = raw[o] / 255f;
                    float g = raw[o + 1] / 255f;
                    float r = raw[o + 2] / 255f;
                    float a = isIgnore ? 1f : raw[o + 3] / 255f;
                    if (isStraight) { r *= a; g *= a; b *= a; }
                    buf.Pixels[o] = r;
                    buf.Pixels[o + 1] = g;
                    buf.Pixels[o + 2] = b;
                    buf.Pixels[o + 3] = a;
                }
                break;

            case DirectXPixelFormat.R8G8B8A8UIntNormalized:
            case DirectXPixelFormat.R8G8B8A8UIntNormalizedSrgb:
                for (int i = 0; i < count; i++)
                {
                    int o = i * 4;
                    float r = raw[o] / 255f;
                    float g = raw[o + 1] / 255f;
                    float b = raw[o + 2] / 255f;
                    float a = isIgnore ? 1f : raw[o + 3] / 255f;
                    if (isStraight) { r *= a; g *= a; b *= a; }
                    buf.Pixels[o] = r;
                    buf.Pixels[o + 1] = g;
                    buf.Pixels[o + 2] = b;
                    buf.Pixels[o + 3] = a;
                }
                break;

            case DirectXPixelFormat.R16G16B16A16Float:
                for (int i = 0; i < count; i++)
                {
                    int o = i * 8;
                    int d = i * 4;
                    float r = (float)BinaryPrimitives.ReadHalfLittleEndian(raw.AsSpan(o, 2));
                    float g = (float)BinaryPrimitives.ReadHalfLittleEndian(raw.AsSpan(o + 2, 2));
                    float b = (float)BinaryPrimitives.ReadHalfLittleEndian(raw.AsSpan(o + 4, 2));
                    float a = isIgnore ? 1f : (float)BinaryPrimitives.ReadHalfLittleEndian(raw.AsSpan(o + 6, 2));
                    if (isStraight) { r *= a; g *= a; b *= a; }
                    buf.Pixels[d] = r;
                    buf.Pixels[d + 1] = g;
                    buf.Pixels[d + 2] = b;
                    buf.Pixels[d + 3] = a;
                }
                break;

            case DirectXPixelFormat.R32G32B32A32Float:
                for (int i = 0; i < count; i++)
                {
                    int o = i * 16;
                    int d = i * 4;
                    float r = BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(o, 4));
                    float g = BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(o + 4, 4));
                    float b = BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(o + 8, 4));
                    float a = isIgnore ? 1f : BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(o + 12, 4));
                    if (isStraight) { r *= a; g *= a; b *= a; }
                    buf.Pixels[d] = r;
                    buf.Pixels[d + 1] = g;
                    buf.Pixels[d + 2] = b;
                    buf.Pixels[d + 3] = a;
                }
                break;

            case DirectXPixelFormat.A8UIntNormalized:
                for (int i = 0; i < count; i++)
                {
                    int d = i * 4;
                    float a = raw[i] / 255f;
                    buf.Pixels[d] = a;
                    buf.Pixels[d + 1] = a;
                    buf.Pixels[d + 2] = a;
                    buf.Pixels[d + 3] = a;
                }
                break;

            case DirectXPixelFormat.R8UIntNormalized:
                for (int i = 0; i < count; i++)
                {
                    int d = i * 4;
                    float v = raw[i] / 255f;
                    buf.Pixels[d] = v;
                    buf.Pixels[d + 1] = v;
                    buf.Pixels[d + 2] = v;
                    buf.Pixels[d + 3] = 1f;
                }
                break;

            default:
                throw new NotSupportedException($"Effect source format '{bitmap.Format}' is not supported.");
        }

        return buf;
    }

    public CanvasBitmap ToCanvasBitmap(CanvasDevice device, CanvasBufferPrecision? precision)
    {
        int count = checked(Width * Height);
        if (precision == CanvasBufferPrecision.Precision16Float)
        {
            byte[] bytes = new byte[checked(count * 8)];
            for (int i = 0; i < count; i++)
            {
                int s = i * 4;
                int d = i * 8;
                BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(d, 2), (Half)Pixels[s]);
                BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(d + 2, 2), (Half)Pixels[s + 1]);
                BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(d + 4, 2), (Half)Pixels[s + 2]);
                BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(d + 6, 2), (Half)Pixels[s + 3]);
            }
            return CanvasBitmap.CreateFromBytes(
                device, bytes, Width, Height, DirectXPixelFormat.R16G16B16A16Float, Dpi, CanvasAlphaMode.Premultiplied);
        }

        if (precision == CanvasBufferPrecision.Precision32Float)
        {
            byte[] bytes = new byte[checked(count * 16)];
            System.Buffer.BlockCopy(Pixels, 0, bytes, 0, bytes.Length);
            return CanvasBitmap.CreateFromBytes(
                device, bytes, Width, Height, DirectXPixelFormat.R32G32B32A32Float, Dpi, CanvasAlphaMode.Premultiplied);
        }

        byte[] bgra = new byte[checked(count * 4)];
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            bgra[o] = ToByte(Pixels[o + 2]);
            bgra[o + 1] = ToByte(Pixels[o + 1]);
            bgra[o + 2] = ToByte(Pixels[o]);
            bgra[o + 3] = ToByte(Pixels[o + 3]);
        }

        DirectXPixelFormat format = precision == CanvasBufferPrecision.Precision8UIntNormalizedSrgb
            ? DirectXPixelFormat.B8G8R8A8UIntNormalizedSrgb
            : DirectXPixelFormat.B8G8R8A8UIntNormalized;
        return CanvasBitmap.CreateFromBytes(
            device, bgra, Width, Height, format, Dpi, CanvasAlphaMode.Premultiplied);
    }

    public static Vector4 Unpremultiply(Vector4 premul)
    {
        if (premul.W <= 1e-6f)
        {
            return new Vector4(0f, 0f, 0f, 0f);
        }
        float invA = 1f / premul.W;
        return new Vector4(premul.X * invA, premul.Y * invA, premul.Z * invA, premul.W);
    }

    public static Vector4 Premultiply(Vector4 straight) =>
        new(straight.X * straight.W, straight.Y * straight.W, straight.Z * straight.W, straight.W);

    public static Vector4 FromColor(Color c) =>
        new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);

    public static Color ToColor(Vector4 c) =>
        Color.FromArgb(ToByte(c.W), ToByte(c.X), ToByte(c.Y), ToByte(c.Z));

    public static byte ToByte(float v) =>
        (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    private static int ApplyEdge(int coord, int size, CanvasEdgeBehavior edge)
    {
        if (size <= 1) return 0;
        switch (edge)
        {
            case CanvasEdgeBehavior.Clamp:
                return Math.Clamp(coord, 0, size - 1);
            case CanvasEdgeBehavior.Wrap:
                int m = coord % size;
                return m < 0 ? m + size : m;
            case CanvasEdgeBehavior.Mirror:
                int period = size * 2;
                int p = coord % period;
                if (p < 0) p += period;
                return p < size ? p : period - 1 - p;
            default:
                return Math.Clamp(coord, 0, size - 1);
        }
    }
}

/// <summary>
/// Shared cross-platform base class for all Win2D effects, implementing
/// <see cref="ICanvasEffect"/> and on-demand GPU rasterization via <see cref="ICanvasImageRasterizer"/>.
/// </summary>
public abstract class CanvasEffectBase : ICanvasEffect, ICanvasImageRasterizer
{
    private readonly List<Rect> _invalidRectangles = new();
    private string _name = string.Empty;
    private CanvasBufferPrecision? _bufferPrecision;
    private bool _cacheOutput;
    private bool _isDisposed;

    public string Name
    {
        get { ThrowIfDisposed(); return _name; }
        set { ThrowIfDisposed(); _name = value ?? string.Empty; }
    }

    public CanvasBufferPrecision? BufferPrecision
    {
        get { ThrowIfDisposed(); return _bufferPrecision; }
        set
        {
            ThrowIfDisposed();
            if (value is { } p && !Enum.IsDefined(p))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _bufferPrecision = value;
        }
    }

    public bool CacheOutput
    {
        get { ThrowIfDisposed(); return _cacheOutput; }
        set { ThrowIfDisposed(); _cacheOutput = value; }
    }

    public bool IsDisposed => _isDisposed;

    public Rect GetBounds(ICanvasResourceCreator resourceCreator) =>
        GetBounds(resourceCreator, Matrix3x2.Identity);

    public Rect GetBounds(ICanvasResourceCreator resourceCreator, Matrix3x2 transform)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(resourceCreator);
        if (!CanvasContract.IsFinite(transform))
        {
            throw new ArgumentOutOfRangeException(nameof(transform));
        }
        Rect bounds = ComputeBounds(resourceCreator);
        return CanvasContract.TransformBounds(bounds, transform);
    }

    public void InvalidateSourceRectangle(
        ICanvasResourceCreatorWithDpi resourceCreator,
        uint sourceIndex,
        Rect invalidRectangle)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(resourceCreator);
        _ = sourceIndex;
        if (!invalidRectangle.IsEmpty)
        {
            _invalidRectangles.Add(invalidRectangle);
        }
    }

    public Rect[] GetInvalidRectangles(ICanvasResourceCreatorWithDpi resourceCreator)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(resourceCreator);
        Rect[] result = _invalidRectangles.ToArray();
        _invalidRectangles.Clear();
        return result;
    }

    public Rect GetRequiredSourceRectangle(
        ICanvasResourceCreatorWithDpi renderTarget,
        Rect outputRectangle,
        ICanvasEffect sourceEffect,
        uint sourceIndex,
        Rect sourceBounds)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(renderTarget);
        ArgumentNullException.ThrowIfNull(sourceEffect);
        _ = sourceIndex;
        return ComputeRequiredSourceRectangle(outputRectangle, sourceBounds);
    }

    public Rect[] GetRequiredSourceRectangles(
        ICanvasResourceCreatorWithDpi renderTarget,
        Rect outputRectangle,
        ICanvasEffect[] sourceEffects,
        uint[] sourceIndices,
        Rect[] sourceBounds)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(renderTarget);
        ArgumentNullException.ThrowIfNull(sourceEffects);
        ArgumentNullException.ThrowIfNull(sourceIndices);
        ArgumentNullException.ThrowIfNull(sourceBounds);
        if (sourceEffects.Length != sourceIndices.Length || sourceEffects.Length != sourceBounds.Length)
        {
            throw new ArgumentException("Source arrays must have matching lengths.");
        }
        var results = new Rect[sourceEffects.Length];
        for (int i = 0; i < sourceEffects.Length; i++)
        {
            results[i] = ComputeRequiredSourceRectangle(outputRectangle, sourceBounds[i]);
        }
        return results;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _invalidRectangles.Clear();
        DisposeCore();
    }

    CanvasBitmap ICanvasImageRasterizer.RasterizeToBitmap(
        CanvasDevice device,
        float dpi,
        Rect? sourceBounds)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(device);
        EffectImageBuffer buffer = Evaluate(device, dpi, sourceBounds);
        return buffer.ToCanvasBitmap(device, _bufferPrecision);
    }

    internal EffectImageBuffer EvaluateInternal(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        ThrowIfDisposed();
        return Evaluate(device, dpi, requestedBounds);
    }

    protected virtual void DisposeCore() { }

    protected virtual Rect ComputeRequiredSourceRectangle(Rect outputRectangle, Rect sourceBounds)
    {
        if (outputRectangle.IsEmpty || sourceBounds.IsEmpty)
        {
            return Rect.Empty;
        }
        Rect copy = outputRectangle;
        copy.Intersect(sourceBounds);
        return copy;
    }

    protected abstract Rect ComputeBounds(ICanvasResourceCreator resourceCreator);

    internal abstract EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds);

    protected static Rect GetSourceBoundsOrEmpty(IGraphicsEffectSource? source, ICanvasResourceCreator resourceCreator)
    {
        if (source is ICanvasImage image)
        {
            return image.GetBounds(resourceCreator);
        }
        return Rect.Empty;
    }

    internal static EffectImageBuffer ResolveRequiredSource(
        IGraphicsEffectSource? source,
        CanvasDevice device,
        float dpi,
        Rect? requestedBounds,
        string sourceName = "Source")
    {
        if (source is null)
        {
            throw new InvalidOperationException($"Effect '{sourceName}' must be set before rendering.");
        }
        return ResolveSource(source, device, dpi, requestedBounds);
    }

    internal static EffectImageBuffer ResolveSource(
        IGraphicsEffectSource source,
        CanvasDevice device,
        float dpi,
        Rect? requestedBounds)
    {
        if (source is CanvasEffectBase childEffect)
        {
            return childEffect.Evaluate(device, dpi, requestedBounds);
        }
        if (source is CanvasBitmap bitmap)
        {
            return EffectImageBuffer.FromBitmap(bitmap);
        }
        if (source is ICanvasImageRasterizer rasterizer)
        {
            using CanvasBitmap temp = rasterizer.RasterizeToBitmap(device, dpi, requestedBounds);
            return EffectImageBuffer.FromBitmap(temp);
        }
        throw new NotSupportedException($"Unsupported effect source type '{source.GetType().Name}'.");
    }

    protected void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(GetType().Name);
        }
    }

    protected static void ValidateFinite(float value, string paramName)
    {
        if (!float.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(paramName);
        }
    }

    protected static void ValidateRange(float value, float min, float max, string paramName)
    {
        if (!float.IsFinite(value) || value < min || value > max)
        {
            throw new ArgumentOutOfRangeException(paramName);
        }
    }
}

/// <summary>
/// Static Win2D image analysis and serialization helpers.
/// </summary>
public static class CanvasImage
{
    public static float[] ComputeHistogram(
        ICanvasImage effect,
        Rect sourceRectangle,
        ICanvasResourceCreator resourceCreator,
        EffectChannelSelect channelSelect,
        int numberOfBins)
    {
        ArgumentNullException.ThrowIfNull(effect);
        ArgumentNullException.ThrowIfNull(resourceCreator);
        if (!Enum.IsDefined(channelSelect))
        {
            throw new ArgumentOutOfRangeException(nameof(channelSelect));
        }
        if (numberOfBins < 2 || numberOfBins > 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(numberOfBins));
        }

        CanvasDevice device = resourceCreator.Device ??
            throw new ArgumentException("Resource creator has no device.", nameof(resourceCreator));
        float dpi = resourceCreator is ICanvasResourceCreatorWithDpi withDpi
            ? withDpi.Dpi
            : CanvasContract.DefaultDpi;

        EffectImageBuffer buffer = CanvasEffectBase.ResolveSource(effect, device, dpi, sourceRectangle);
        float[] bins = new float[numberOfBins];
        int channel = (int)channelSelect;

        int x0 = Math.Clamp((int)MathF.Floor((float)sourceRectangle.X - buffer.OriginX), 0, buffer.Width);
        int y0 = Math.Clamp((int)MathF.Floor((float)sourceRectangle.Y - buffer.OriginY), 0, buffer.Height);
        int x1 = Math.Clamp((int)MathF.Ceiling((float)(sourceRectangle.X + sourceRectangle.Width) - buffer.OriginX), 0, buffer.Width);
        int y1 = Math.Clamp((int)MathF.Ceiling((float)(sourceRectangle.Y + sourceRectangle.Height) - buffer.OriginY), 0, buffer.Height);

        if (sourceRectangle.Width <= 0d || sourceRectangle.Height <= 0d || x1 <= x0 || y1 <= y0)
        {
            x0 = 0; y0 = 0; x1 = buffer.Width; y1 = buffer.Height;
        }

        long total = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int i = (y * buffer.Width + x) * 4;
                float val = Math.Clamp(buffer.Pixels[i + channel], 0f, 1f);
                int bin = Math.Min(numberOfBins - 1, (int)(val * numberOfBins));
                bins[bin] += 1f;
                total++;
            }
        }

        if (total > 0)
        {
            float inv = 1f / total;
            for (int i = 0; i < numberOfBins; i++)
            {
                bins[i] *= inv;
            }
        }

        return bins;
    }

    public static Task SaveAsync(
        ICanvasImage image,
        Rect sourceRectangle,
        float dpi,
        ICanvasResourceCreator resourceCreator,
        Stream stream,
        CanvasBitmapFileFormat fileFormat,
        float quality = 0.9f)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(resourceCreator);
        ArgumentNullException.ThrowIfNull(stream);
        CanvasContract.ValidateDpi(dpi);
        if (!float.IsFinite(quality) || quality < 0f || quality > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(quality));
        }

        CanvasDevice device = resourceCreator.Device ??
            throw new ArgumentException("Resource creator has no device.", nameof(resourceCreator));
        float w = MathF.Max(1f, (float)sourceRectangle.Width);
        float h = MathF.Max(1f, (float)sourceRectangle.Height);
        using var target = new CanvasRenderTarget(device, w, h, dpi);
        using (CanvasDrawingSession ds = target.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(0, 0, 0, 0));
            ds.DrawImage(image, new Rect(0, 0, w, h), sourceRectangle);
        }
        return target.SaveAsync(stream, fileFormat, quality);
    }

    public static Task SaveAsync(
        ICanvasImage image,
        Rect sourceRectangle,
        float dpi,
        ICanvasResourceCreator resourceCreator,
        IRandomAccessStream stream,
        CanvasBitmapFileFormat fileFormat,
        float quality = 0.9f)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return SaveAsync(image, sourceRectangle, dpi, resourceCreator, stream.AsStream(), fileFormat, quality);
    }

    public static Task SaveAsync(
        ICanvasImage image,
        Rect sourceRectangle,
        float dpi,
        ICanvasResourceCreator resourceCreator,
        string fileName,
        CanvasBitmapFileFormat fileFormat = CanvasBitmapFileFormat.Auto,
        float quality = 0.9f)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        CanvasBitmapFileFormat resolved = CanvasBitmapCodec.ResolveFileFormat(fileName, fileFormat);
        using var fs = new FileStream(fileName, FileMode.Create, FileAccess.Write, FileShare.None);
        return SaveAsync(image, sourceRectangle, dpi, resourceCreator, fs, resolved, quality);
    }
}
