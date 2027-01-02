using System.Numerics;
using ProGPU.Backend;
using Windows.Foundation;
using Windows.Graphics.Effects;
using Color = Windows.UI.Color;

namespace Microsoft.Graphics.Canvas.Effects;

public sealed class ColorManagementProfile : IDisposable
{
    private bool _isDisposed;

    private ColorManagementProfile(
        ColorManagementProfileType type,
        CanvasColorSpace colorSpace,
        byte[]? iccProfile)
    {
        Type = type;
        ColorSpace = colorSpace;
        IccProfile = iccProfile;
    }

    public ColorManagementProfileType Type { get; }
    public CanvasColorSpace ColorSpace { get; }
    internal byte[]? IccProfile { get; }
    public bool IsDisposed => _isDisposed;

    public static ColorManagementProfile CreateSimple(CanvasColorSpace colorSpace) =>
        new(ColorManagementProfileType.Simple, colorSpace, null);

    public static ColorManagementProfile CreateExtended(CanvasColorSpace colorSpace) =>
        new(ColorManagementProfileType.Extended, colorSpace, null);

    public static ColorManagementProfile CreateCustom(byte[] iccProfile)
    {
        ArgumentNullException.ThrowIfNull(iccProfile);
        if (iccProfile.Length == 0)
        {
            throw new ArgumentException("ICC profile cannot be empty.", nameof(iccProfile));
        }
        return new(ColorManagementProfileType.Icc, CanvasColorSpace.Custom, (byte[])iccProfile.Clone());
    }

    public void Dispose() => _isDisposed = true;
}

public sealed class ColorSourceEffect : CanvasEffectBase
{
    private Vector4 _colorHdr = new(0f, 0f, 0f, 1f);

    public Color Color
    {
        get { ThrowIfDisposed(); return EffectImageBuffer.ToColor(_colorHdr); }
        set { ThrowIfDisposed(); _colorHdr = EffectImageBuffer.FromColor(value); }
    }

    public Vector4 ColorHdr
    {
        get { ThrowIfDisposed(); return _colorHdr; }
        set
        {
            ThrowIfDisposed();
            ValidateFinite(value.X, nameof(value));
            ValidateFinite(value.Y, nameof(value));
            ValidateFinite(value.Z, nameof(value));
            ValidateFinite(value.W, nameof(value));
            _colorHdr = value;
        }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        new(0, 0, 256, 256);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        int w = requestedBounds is { Width: > 0 } rb ? Math.Max(1, (int)MathF.Ceiling((float)rb.Width)) : 256;
        int h = requestedBounds is { Height: > 0 } rb2 ? Math.Max(1, (int)MathF.Ceiling((float)rb2.Height)) : 256;
        float ox = requestedBounds is { IsEmpty: false } r ? (float)r.X : 0f;
        float oy = requestedBounds is { IsEmpty: false } r2 ? (float)r2.Y : 0f;
        var buf = new EffectImageBuffer(w, h, dpi, ox, oy);
        Vector4 premul = EffectImageBuffer.Premultiply(_colorHdr);
        int count = w * h;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            buf.Pixels[o] = premul.X;
            buf.Pixels[o + 1] = premul.Y;
            buf.Pixels[o + 2] = premul.Z;
            buf.Pixels[o + 3] = premul.W;
        }
        return buf;
    }
}

public sealed class ColorMatrixEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public Matrix5x4 ColorMatrix { get; set; } = Matrix5x4.Identity;
    public CanvasAlphaMode AlphaMode { get; set; } = CanvasAlphaMode.Premultiplied;
    public bool ClampOutput { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        Matrix5x4 m = ColorMatrix;
        bool straight = AlphaMode == CanvasAlphaMode.Straight;
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var p = new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]);
            if (straight) p = EffectImageBuffer.Unpremultiply(p);
            Vector4 r = m.Transform(p);
            if (ClampOutput)
            {
                r = Vector4.Clamp(r, Vector4.Zero, Vector4.One);
            }
            if (straight) r = EffectImageBuffer.Premultiply(r);
            dst.Pixels[o] = r.X;
            dst.Pixels[o + 1] = r.Y;
            dst.Pixels[o + 2] = r.Z;
            dst.Pixels[o + 3] = r.W;
        }
        return dst;
    }
}

public sealed class SaturationEffect : CanvasEffectBase
{
    private float _saturation = 0.5f;

    public IGraphicsEffectSource? Source { get; set; }

    public float Saturation
    {
        get { ThrowIfDisposed(); return _saturation; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 1f, nameof(value)); _saturation = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        float s = _saturation;
        const float lr = 0.2126f, lg = 0.7152f, lb = 0.0722f;
        float inv = 1f - s;
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            float r = src.Pixels[o], g = src.Pixels[o + 1], b = src.Pixels[o + 2], a = src.Pixels[o + 3];
            float lum = r * lr + g * lg + b * lb;
            dst.Pixels[o] = lum * inv + r * s;
            dst.Pixels[o + 1] = lum * inv + g * s;
            dst.Pixels[o + 2] = lum * inv + b * s;
            dst.Pixels[o + 3] = a;
        }
        return dst;
    }
}

public sealed class HueRotationEffect : CanvasEffectBase
{
    private float _angle;

    public IGraphicsEffectSource? Source { get; set; }

    public float Angle
    {
        get { ThrowIfDisposed(); return _angle; }
        set { ThrowIfDisposed(); ValidateFinite(value, nameof(value)); _angle = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        float cos = MathF.Cos(_angle);
        float sin = MathF.Sin(_angle);
        var m = new Matrix5x4
        {
            M11 = 0.213f + cos * 0.787f - sin * 0.213f,
            M21 = 0.715f - cos * 0.715f - sin * 0.715f,
            M31 = 0.072f - cos * 0.072f + sin * 0.928f,
            M12 = 0.213f - cos * 0.213f + sin * 0.143f,
            M22 = 0.715f + cos * 0.285f + sin * 0.140f,
            M32 = 0.072f - cos * 0.072f - sin * 0.283f,
            M13 = 0.213f - cos * 0.213f - sin * 0.787f,
            M23 = 0.715f - cos * 0.715f + sin * 0.715f,
            M33 = 0.072f + cos * 0.928f + sin * 0.072f,
            M44 = 1f
        };
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var p = new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]);
            Vector4 res = m.Transform(p);
            dst.Pixels[o] = res.X;
            dst.Pixels[o + 1] = res.Y;
            dst.Pixels[o + 2] = res.Z;
            dst.Pixels[o + 3] = res.W;
        }
        return dst;
    }
}

public sealed class BrightnessEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public Vector2 BlackPoint { get; set; } = Vector2.Zero;
    public Vector2 WhitePoint { get; set; } = Vector2.One;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            s.X = MapChannel(s.X, BlackPoint, WhitePoint);
            s.Y = MapChannel(s.Y, BlackPoint, WhitePoint);
            s.Z = MapChannel(s.Z, BlackPoint, WhitePoint);
            var p = EffectImageBuffer.Premultiply(s);
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }

    private static float MapChannel(float v, Vector2 bp, Vector2 wp)
    {
        v = Math.Clamp(v, 0f, 1f);
        if (v <= bp.X)
        {
            return bp.X > 1e-6f ? v * (bp.Y / bp.X) : bp.Y;
        }
        if (v >= wp.X)
        {
            float span = 1f - wp.X;
            return span > 1e-6f ? wp.Y + (v - wp.X) * ((1f - wp.Y) / span) : wp.Y;
        }
        float mid = wp.X - bp.X;
        return mid > 1e-6f ? bp.Y + (v - bp.X) * ((wp.Y - bp.Y) / mid) : wp.Y;
    }
}

public sealed class ContrastEffect : CanvasEffectBase
{
    private float _contrast;
    public IGraphicsEffectSource? Source { get; set; }
    public bool ClampSource { get; set; }

    public float Contrast
    {
        get { ThrowIfDisposed(); return _contrast; }
        set { ThrowIfDisposed(); ValidateRange(value, -1f, 1f, nameof(value)); _contrast = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        float c = _contrast;
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            s.X = Apply(s.X, c, ClampSource);
            s.Y = Apply(s.Y, c, ClampSource);
            s.Z = Apply(s.Z, c, ClampSource);
            var p = EffectImageBuffer.Premultiply(s);
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }

    private static float Apply(float v, float c, bool clamp)
    {
        if (clamp) v = Math.Clamp(v, 0f, 1f);
        float d = v - 0.5f;
        float res = v + c * d * (1f - MathF.Abs(d) * 2f) + c * d * 0.5f;
        return Math.Clamp(res, 0f, 1f);
    }
}

public sealed class ExposureEffect : CanvasEffectBase
{
    private float _exposure;
    public IGraphicsEffectSource? Source { get; set; }

    public float Exposure
    {
        get { ThrowIfDisposed(); return _exposure; }
        set { ThrowIfDisposed(); ValidateRange(value, -2f, 2f, nameof(value)); _exposure = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        float gain = MathF.Pow(2f, _exposure);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            dst.Pixels[o] = src.Pixels[o] * gain;
            dst.Pixels[o + 1] = src.Pixels[o + 1] * gain;
            dst.Pixels[o + 2] = src.Pixels[o + 2] * gain;
            dst.Pixels[o + 3] = src.Pixels[o + 3];
        }
        return dst;
    }
}

public sealed class TemperatureAndTintEffect : CanvasEffectBase
{
    private float _temperature;
    private float _tint;

    public IGraphicsEffectSource? Source { get; set; }

    public float Temperature
    {
        get { ThrowIfDisposed(); return _temperature; }
        set { ThrowIfDisposed(); ValidateRange(value, -1f, 1f, nameof(value)); _temperature = value; }
    }

    public float Tint
    {
        get { ThrowIfDisposed(); return _tint; }
        set { ThrowIfDisposed(); ValidateRange(value, -1f, 1f, nameof(value)); _tint = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        float rScale = 1f + _temperature * 0.25f + _tint * 0.12f;
        float gScale = 1f - _tint * 0.22f;
        float bScale = 1f - _temperature * 0.25f + _tint * 0.12f;
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            dst.Pixels[o] = Math.Clamp(src.Pixels[o] * rScale, 0f, 1f);
            dst.Pixels[o + 1] = Math.Clamp(src.Pixels[o + 1] * gScale, 0f, 1f);
            dst.Pixels[o + 2] = Math.Clamp(src.Pixels[o + 2] * bScale, 0f, 1f);
            dst.Pixels[o + 3] = src.Pixels[o + 3];
        }
        return dst;
    }
}

public sealed class SepiaEffect : CanvasEffectBase
{
    private float _intensity = 0.5f;
    public IGraphicsEffectSource? Source { get; set; }
    public CanvasAlphaMode AlphaMode { get; set; } = CanvasAlphaMode.Premultiplied;

    public float Intensity
    {
        get { ThrowIfDisposed(); return _intensity; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 1f, nameof(value)); _intensity = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        float t = _intensity;
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            float r = src.Pixels[o], g = src.Pixels[o + 1], b = src.Pixels[o + 2], a = src.Pixels[o + 3];
            float sr = MathF.Min(a, r * 0.393f + g * 0.769f + b * 0.189f);
            float sg = MathF.Min(a, r * 0.349f + g * 0.686f + b * 0.168f);
            float sb = MathF.Min(a, r * 0.272f + g * 0.534f + b * 0.131f);
            dst.Pixels[o] = r + (sr - r) * t;
            dst.Pixels[o + 1] = g + (sg - g) * t;
            dst.Pixels[o + 2] = b + (sb - b) * t;
            dst.Pixels[o + 3] = a;
        }
        return dst;
    }
}

public sealed class GrayscaleEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            float y = src.Pixels[o] * 0.2126f + src.Pixels[o + 1] * 0.7152f + src.Pixels[o + 2] * 0.0722f;
            dst.Pixels[o] = y; dst.Pixels[o + 1] = y; dst.Pixels[o + 2] = y; dst.Pixels[o + 3] = src.Pixels[o + 3];
        }
        return dst;
    }
}

public sealed class InvertEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            float a = src.Pixels[o + 3];
            dst.Pixels[o] = MathF.Max(0f, a - src.Pixels[o]);
            dst.Pixels[o + 1] = MathF.Max(0f, a - src.Pixels[o + 1]);
            dst.Pixels[o + 2] = MathF.Max(0f, a - src.Pixels[o + 2]);
            dst.Pixels[o + 3] = a;
        }
        return dst;
    }
}

public sealed class VignetteEffect : CanvasEffectBase
{
    private float _amount = 0.5f;
    private float _curve = 0.5f;
    private Vector4 _colorHdr = new(0f, 0f, 0f, 1f);

    public IGraphicsEffectSource? Source { get; set; }

    public float Amount
    {
        get { ThrowIfDisposed(); return _amount; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 1f, nameof(value)); _amount = value; }
    }

    public float Curve
    {
        get { ThrowIfDisposed(); return _curve; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 1f, nameof(value)); _curve = value; }
    }

    public Color Color
    {
        get { ThrowIfDisposed(); return EffectImageBuffer.ToColor(_colorHdr); }
        set { ThrowIfDisposed(); _colorHdr = EffectImageBuffer.FromColor(value); }
    }

    public Vector4 ColorHdr
    {
        get { ThrowIfDisposed(); return _colorHdr; }
        set { ThrowIfDisposed(); _colorHdr = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        Vector4 vig = EffectImageBuffer.Premultiply(_colorHdr);
        float halfW = MathF.Max(1f, src.Width * 0.5f);
        float halfH = MathF.Max(1f, src.Height * 0.5f);
        float power = 1f + _curve * 3f;
        for (int y = 0; y < src.Height; y++)
        {
            float ny = (y + 0.5f - halfH) / halfH;
            for (int x = 0; x < src.Width; x++)
            {
                float nx = (x + 0.5f - halfW) / halfW;
                float dist = MathF.Min(1f, MathF.Sqrt(nx * nx + ny * ny));
                float factor = MathF.Pow(dist, power) * _amount;
                Vector4 p = src.GetPixel(x, y);
                dst.SetPixel(x, y, Vector4.Lerp(p, vig, factor));
            }
        }
        return dst;
    }
}

public sealed class HighlightsAndShadowsEffect : CanvasEffectBase
{
    private float _highlights;
    private float _shadows;
    private float _clarity;
    private float _maskBlurAmount = 1.25f;

    public IGraphicsEffectSource? Source { get; set; }
    public bool SourceIsLinearGamma { get; set; }

    public float Highlights
    {
        get { ThrowIfDisposed(); return _highlights; }
        set { ThrowIfDisposed(); ValidateRange(value, -1f, 1f, nameof(value)); _highlights = value; }
    }

    public float Shadows
    {
        get { ThrowIfDisposed(); return _shadows; }
        set { ThrowIfDisposed(); ValidateRange(value, -1f, 1f, nameof(value)); _shadows = value; }
    }

    public float Clarity
    {
        get { ThrowIfDisposed(); return _clarity; }
        set { ThrowIfDisposed(); ValidateRange(value, -1f, 1f, nameof(value)); _clarity = value; }
    }

    public float MaskBlurAmount
    {
        get { ThrowIfDisposed(); return _maskBlurAmount; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 10f, nameof(value)); _maskBlurAmount = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        bool isLinear = SourceIsLinearGamma;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            Vector3 rgb = isLinear
                ? new Vector3(s.X, s.Y, s.Z)
                : ProGPU.Backend.ColorTransferParameters.Srgb.ToLinearRgb(new Vector3(s.X, s.Y, s.Z));
            float lum = Math.Clamp(rgb.X * 0.2126f + rgb.Y * 0.7152f + rgb.Z * 0.0722f, 0f, 1f);
            float shadowWeight = (1f - lum) * (1f - lum);
            float highlightWeight = lum * lum;
            float delta = _shadows * shadowWeight * 0.5f + _highlights * highlightWeight * 0.5f + _clarity * (lum - 0.5f) * 0.25f;
            if (isLinear)
            {
                rgb = new Vector3(MathF.Max(0f, rgb.X + delta), MathF.Max(0f, rgb.Y + delta), MathF.Max(0f, rgb.Z + delta));
                s.X = rgb.X; s.Y = rgb.Y; s.Z = rgb.Z;
            }
            else
            {
                rgb = new Vector3(Math.Clamp(rgb.X + delta, 0f, 1f), Math.Clamp(rgb.Y + delta, 0f, 1f), Math.Clamp(rgb.Z + delta, 0f, 1f));
                Vector3 encoded = ProGPU.Backend.ColorTransferParameters.Srgb.FromLinearRgb(rgb);
                s.X = Math.Clamp(encoded.X, 0f, 1f);
                s.Y = Math.Clamp(encoded.Y, 0f, 1f);
                s.Z = Math.Clamp(encoded.Z, 0f, 1f);
            }
            var p = EffectImageBuffer.Premultiply(s);
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }
}

public sealed class PosterizeEffect : CanvasEffectBase
{
    private int _redValueCount = 4;
    private int _greenValueCount = 4;
    private int _blueValueCount = 4;

    public IGraphicsEffectSource? Source { get; set; }

    public int RedValueCount
    {
        get { ThrowIfDisposed(); return _redValueCount; }
        set { ThrowIfDisposed(); ValidateSteps(value, nameof(value)); _redValueCount = value; }
    }

    public int GreenValueCount
    {
        get { ThrowIfDisposed(); return _greenValueCount; }
        set { ThrowIfDisposed(); ValidateSteps(value, nameof(value)); _greenValueCount = value; }
    }

    public int BlueValueCount
    {
        get { ThrowIfDisposed(); return _blueValueCount; }
        set { ThrowIfDisposed(); ValidateSteps(value, nameof(value)); _blueValueCount = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            s.X = Quantize(s.X, _redValueCount);
            s.Y = Quantize(s.Y, _greenValueCount);
            s.Z = Quantize(s.Z, _blueValueCount);
            var p = EffectImageBuffer.Premultiply(s);
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }

    private static void ValidateSteps(int value, string name)
    {
        if (value < 2 || value > 16) throw new ArgumentOutOfRangeException(name);
    }

    private static float Quantize(float v, int levels)
    {
        float steps = levels - 1;
        return MathF.Round(Math.Clamp(v, 0f, 1f) * steps) / steps;
    }
}

public sealed class DiscreteTransferEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public float[] RedTable { get; set; } = [0f, 1f];
    public float[] GreenTable { get; set; } = [0f, 1f];
    public float[] BlueTable { get; set; } = [0f, 1f];
    public float[] AlphaTable { get; set; } = [0f, 1f];
    public bool RedDisable { get; set; }
    public bool GreenDisable { get; set; }
    public bool BlueDisable { get; set; }
    public bool AlphaDisable { get; set; }
    public bool ClampOutput { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            if (!RedDisable) s.X = LookupDiscrete(s.X, RedTable);
            if (!GreenDisable) s.Y = LookupDiscrete(s.Y, GreenTable);
            if (!BlueDisable) s.Z = LookupDiscrete(s.Z, BlueTable);
            if (!AlphaDisable) s.W = LookupDiscrete(s.W, AlphaTable);
            if (ClampOutput) s = Vector4.Clamp(s, Vector4.Zero, Vector4.One);
            var p = EffectImageBuffer.Premultiply(s);
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }

    private static float LookupDiscrete(float v, float[] table)
    {
        if (table is null || table.Length == 0) return v;
        if (v >= 1f) return table[^1];
        if (v <= 0f) return table[0];
        int idx = Math.Min(table.Length - 1, (int)(v * table.Length));
        return table[idx];
    }
}

public sealed class TableTransferEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public float[] RedTable { get; set; } = [0f, 1f];
    public float[] GreenTable { get; set; } = [0f, 1f];
    public float[] BlueTable { get; set; } = [0f, 1f];
    public float[] AlphaTable { get; set; } = [0f, 1f];
    public bool RedDisable { get; set; }
    public bool GreenDisable { get; set; }
    public bool BlueDisable { get; set; }
    public bool AlphaDisable { get; set; }
    public bool ClampOutput { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            if (!RedDisable) s.X = LookupLinear(s.X, RedTable);
            if (!GreenDisable) s.Y = LookupLinear(s.Y, GreenTable);
            if (!BlueDisable) s.Z = LookupLinear(s.Z, BlueTable);
            if (!AlphaDisable) s.W = LookupLinear(s.W, AlphaTable);
            if (ClampOutput) s = Vector4.Clamp(s, Vector4.Zero, Vector4.One);
            var p = EffectImageBuffer.Premultiply(s);
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }

    private static float LookupLinear(float v, float[] table)
    {
        if (table is null || table.Length == 0) return v;
        if (table.Length == 1) return table[0];
        float c = Math.Clamp(v, 0f, 1f) * (table.Length - 1);
        int k = Math.Min(table.Length - 2, (int)MathF.Floor(c));
        float t = c - k;
        return table[k] + (table[k + 1] - table[k]) * t;
    }
}

public sealed class LinearTransferEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public float RedSlope { get; set; } = 1f;
    public float RedOffset { get; set; }
    public float GreenSlope { get; set; } = 1f;
    public float GreenOffset { get; set; }
    public float BlueSlope { get; set; } = 1f;
    public float BlueOffset { get; set; }
    public float AlphaSlope { get; set; } = 1f;
    public float AlphaOffset { get; set; }
    public bool RedDisable { get; set; }
    public bool GreenDisable { get; set; }
    public bool BlueDisable { get; set; }
    public bool AlphaDisable { get; set; }
    public bool ClampOutput { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            if (!RedDisable) s.X = RedSlope * s.X + RedOffset;
            if (!GreenDisable) s.Y = GreenSlope * s.Y + GreenOffset;
            if (!BlueDisable) s.Z = BlueSlope * s.Z + BlueOffset;
            if (!AlphaDisable) s.W = AlphaSlope * s.W + AlphaOffset;
            if (ClampOutput) s = Vector4.Clamp(s, Vector4.Zero, Vector4.One);
            var p = EffectImageBuffer.Premultiply(s);
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }
}

public sealed class GammaTransferEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public float RedAmplitude { get; set; } = 1f;
    public float RedExponent { get; set; } = 1f;
    public float RedOffset { get; set; }
    public float GreenAmplitude { get; set; } = 1f;
    public float GreenExponent { get; set; } = 1f;
    public float GreenOffset { get; set; }
    public float BlueAmplitude { get; set; } = 1f;
    public float BlueExponent { get; set; } = 1f;
    public float BlueOffset { get; set; }
    public float AlphaAmplitude { get; set; } = 1f;
    public float AlphaExponent { get; set; } = 1f;
    public float AlphaOffset { get; set; }
    public bool RedDisable { get; set; }
    public bool GreenDisable { get; set; }
    public bool BlueDisable { get; set; }
    public bool AlphaDisable { get; set; }
    public bool ClampOutput { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            if (!RedDisable) s.X = RedAmplitude * MathF.Pow(MathF.Max(0f, s.X), RedExponent) + RedOffset;
            if (!GreenDisable) s.Y = GreenAmplitude * MathF.Pow(MathF.Max(0f, s.Y), GreenExponent) + GreenOffset;
            if (!BlueDisable) s.Z = BlueAmplitude * MathF.Pow(MathF.Max(0f, s.Z), BlueExponent) + BlueOffset;
            if (!AlphaDisable) s.W = AlphaAmplitude * MathF.Pow(MathF.Max(0f, s.W), AlphaExponent) + AlphaOffset;
            if (ClampOutput) s = Vector4.Clamp(s, Vector4.Zero, Vector4.One);
            var p = EffectImageBuffer.Premultiply(s);
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }
}

public sealed class OpacityEffect : CanvasEffectBase
{
    private float _opacity = 1f;
    public IGraphicsEffectSource? Source { get; set; }

    public float Opacity
    {
        get { ThrowIfDisposed(); return _opacity; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 1f, nameof(value)); _opacity = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        float a = _opacity;
        for (int i = 0; i < src.Pixels.Length; i++)
        {
            dst.Pixels[i] = src.Pixels[i] * a;
        }
        return dst;
    }
}

public sealed class OpacityMetadataEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public Rect OpaqueRectangle { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds) =>
        ResolveRequiredSource(Source, device, dpi, requestedBounds).Clone();
}

public sealed class PremultiplyEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            float a = src.Pixels[o + 3];
            dst.Pixels[o] = src.Pixels[o] * a;
            dst.Pixels[o + 1] = src.Pixels[o + 1] * a;
            dst.Pixels[o + 2] = src.Pixels[o + 2] * a;
            dst.Pixels[o + 3] = a;
        }
        return dst;
    }
}

public sealed class UnpremultiplyEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var u = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            dst.Pixels[o] = u.X; dst.Pixels[o + 1] = u.Y; dst.Pixels[o + 2] = u.Z; dst.Pixels[o + 3] = u.W;
        }
        return dst;
    }
}

public sealed class TintEffect : CanvasEffectBase
{
    private Vector4 _colorHdr = Vector4.One;

    public IGraphicsEffectSource? Source { get; set; }

    public Color Color
    {
        get { ThrowIfDisposed(); return EffectImageBuffer.ToColor(_colorHdr); }
        set { ThrowIfDisposed(); _colorHdr = EffectImageBuffer.FromColor(value); }
    }

    public Vector4 ColorHdr
    {
        get { ThrowIfDisposed(); return _colorHdr; }
        set { ThrowIfDisposed(); _colorHdr = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        Vector4 tint = EffectImageBuffer.Premultiply(_colorHdr);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            dst.Pixels[o] = src.Pixels[o] * tint.X;
            dst.Pixels[o + 1] = src.Pixels[o + 1] * tint.Y;
            dst.Pixels[o + 2] = src.Pixels[o + 2] * tint.Z;
            dst.Pixels[o + 3] = src.Pixels[o + 3] * tint.W;
        }
        return dst;
    }
}

public sealed class ChromaKeyEffect : CanvasEffectBase
{
    private float _tolerance = 0.1f;
    private Vector4 _colorHdr = new(0f, 0f, 0f, 1f);

    public IGraphicsEffectSource? Source { get; set; }
    public bool InvertAlpha { get; set; }
    public bool Feather { get; set; }

    public Color Color
    {
        get { ThrowIfDisposed(); return EffectImageBuffer.ToColor(_colorHdr); }
        set { ThrowIfDisposed(); _colorHdr = EffectImageBuffer.FromColor(value); }
    }

    public Vector4 ColorHdr
    {
        get { ThrowIfDisposed(); return _colorHdr; }
        set { ThrowIfDisposed(); _colorHdr = value; }
    }

    public float Tolerance
    {
        get { ThrowIfDisposed(); return _tolerance; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 1f, nameof(value)); _tolerance = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        var keyRgb = new Vector3(_colorHdr.X, _colorHdr.Y, _colorHdr.Z);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            float dist = Vector3.Distance(new Vector3(s.X, s.Y, s.Z), keyRgb) / 1.7320508f;
            float mask;
            if (Feather)
            {
                float lo = _tolerance * 0.5f;
                float hi = MathF.Max(lo + 1e-4f, _tolerance);
                mask = Math.Clamp((dist - lo) / (hi - lo), 0f, 1f);
            }
            else
            {
                mask = dist <= _tolerance ? 0f : 1f;
            }
            if (InvertAlpha) mask = 1f - mask;
            s.W *= mask;
            var p = EffectImageBuffer.Premultiply(s);
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }
}

public sealed class LuminanceToAlphaEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            float lum = Math.Clamp(s.X * 0.2125f + s.Y * 0.7154f + s.Z * 0.0721f, 0f, 1f);
            dst.Pixels[o] = 0f; dst.Pixels[o + 1] = 0f; dst.Pixels[o + 2] = 0f; dst.Pixels[o + 3] = lum;
        }
        return dst;
    }
}

public sealed class CrossFadeEffect : CanvasEffectBase
{
    private float _crossFade = 0.5f;

    public IGraphicsEffectSource? Source1 { get; set; }
    public IGraphicsEffectSource? Source2 { get; set; }

    public float CrossFade
    {
        get { ThrowIfDisposed(); return _crossFade; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 1f, nameof(value)); _crossFade = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator)
    {
        Rect b1 = GetSourceBoundsOrEmpty(Source1, resourceCreator);
        Rect b2 = GetSourceBoundsOrEmpty(Source2, resourceCreator);
        if (b1.IsEmpty) return b2;
        if (b2.IsEmpty) return b1;
        b1.Union(b2);
        return b1;
    }

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer s1 = ResolveRequiredSource(Source1, device, dpi, requestedBounds, nameof(Source1));
        EffectImageBuffer s2 = ResolveRequiredSource(Source2, device, dpi, requestedBounds, nameof(Source2));
        int w = Math.Max(s1.Width, s2.Width);
        int h = Math.Max(s1.Height, s2.Height);
        var dst = new EffectImageBuffer(w, h, dpi);
        float w1 = _crossFade;
        float w2 = 1f - _crossFade;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Vector4 p1 = s1.SampleZeroBorder(x, y);
                Vector4 p2 = s2.SampleZeroBorder(x, y);
                dst.SetPixel(x, y, p1 * w1 + p2 * w2);
            }
        }
        return dst;
    }
}

public sealed class ColorManagementEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public ColorManagementProfile? SourceColorProfile { get; set; }
    public ColorManagementProfile? DestinationColorProfile { get; set; }
    public ColorManagementAlphaMode SourceAlphaMode { get; set; } = ColorManagementAlphaMode.Premultiplied;
    public ColorManagementEffectQuality Quality { get; set; } = ColorManagementEffectQuality.Normal;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var srcSpace = ResolveProGpuColorSpace(SourceColorProfile);
        var dstSpace = ResolveProGpuColorSpace(DestinationColorProfile);
        bool hasIcc = SourceColorProfile?.Type == ColorManagementProfileType.Icc ||
                      DestinationColorProfile?.Type == ColorManagementProfileType.Icc;

        if (!hasIcc && srcSpace.Equals(dstSpace))
        {
            return src.Clone();
        }

        IccColorTransform? iccTransform = hasIcc
            ? IccColorTransform.Create(srcSpace, dstSpace)
            : null;
        bool premul = SourceAlphaMode == ColorManagementAlphaMode.Premultiplied;
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var pixel = new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]);
            var s = premul ? EffectImageBuffer.Unpremultiply(pixel) : pixel;
            Vector3 rgb = new(s.X, s.Y, s.Z);
            Vector3 converted = iccTransform is not null
                ? iccTransform.TransformRgb(rgb)
                : srcSpace.ConvertRgbTo(rgb, dstSpace);
            var outStraight = new Vector4(converted.X, converted.Y, converted.Z, s.W);
            var p = premul ? EffectImageBuffer.Premultiply(outStraight) : outStraight;
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }

    private static ProGPU.Backend.ProGpuColorSpace ResolveProGpuColorSpace(ColorManagementProfile? profile)
    {
        if (profile is null)
        {
            return ProGPU.Backend.ProGpuColorSpace.Srgb;
        }

        if (profile.Type == ColorManagementProfileType.Icc &&
            profile.IccProfile is { Length: > 0 } iccBytes &&
            ProGPU.Backend.IccColorProfile.TryParse(iccBytes, out var parsed) &&
            parsed is not null &&
            ProGPU.Backend.ProGpuColorSpace.FromIccProfile(parsed) is { } iccSpace)
        {
            return iccSpace;
        }

        return profile.ColorSpace switch
        {
            CanvasColorSpace.ScRgb => ProGPU.Backend.ProGpuColorSpace.LinearSrgb,
            _ => ProGPU.Backend.ProGpuColorSpace.Srgb
        };
    }
}

public sealed class RgbToHueEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public EffectHueColorSpace OutputColorSpace { get; set; } = EffectHueColorSpace.Hsv;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            float max = MathF.Max(s.X, MathF.Max(s.Y, s.Z));
            float min = MathF.Min(s.X, MathF.Min(s.Y, s.Z));
            float delta = max - min;
            float h = 0f;
            if (delta > 1e-6f)
            {
                if (max == s.X) h = ((s.Y - s.Z) / delta) % 6f;
                else if (max == s.Y) h = (s.Z - s.X) / delta + 2f;
                else h = (s.X - s.Y) / delta + 4f;
                h /= 6f;
                if (h < 0f) h += 1f;
            }
            float sat, val;
            if (OutputColorSpace == EffectHueColorSpace.Hsl)
            {
                val = 0.5f * (max + min);
                float denom = 1f - MathF.Abs(2f * val - 1f);
                sat = denom > 1e-6f ? delta / denom : 0f;
            }
            else
            {
                val = max;
                sat = max > 1e-6f ? delta / max : 0f;
            }
            var p = EffectImageBuffer.Premultiply(new Vector4(h, sat, val, s.W));
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }
}

public sealed class HueToRgbEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public EffectHueColorSpace SourceColorSpace { get; set; } = EffectHueColorSpace.Hsv;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            var s = EffectImageBuffer.Unpremultiply(new Vector4(src.Pixels[o], src.Pixels[o + 1], src.Pixels[o + 2], src.Pixels[o + 3]));
            float h = ((s.X % 1f) + 1f) % 1f * 6f;
            float sat = Math.Clamp(s.Y, 0f, 1f);
            float val = Math.Clamp(s.Z, 0f, 1f);
            float c, m;
            if (SourceColorSpace == EffectHueColorSpace.Hsl)
            {
                c = (1f - MathF.Abs(2f * val - 1f)) * sat;
                m = val - c * 0.5f;
            }
            else
            {
                c = val * sat;
                m = val - c;
            }
            float x = c * (1f - MathF.Abs(h % 2f - 1f));
            (float r, float g, float b) = h switch
            {
                < 1f => (c, x, 0f),
                < 2f => (x, c, 0f),
                < 3f => (0f, c, x),
                < 4f => (0f, x, c),
                < 5f => (x, 0f, c),
                _ => (c, 0f, x)
            };
            var p = EffectImageBuffer.Premultiply(new Vector4(r + m, g + m, b + m, s.W));
            dst.Pixels[o] = p.X; dst.Pixels[o + 1] = p.Y; dst.Pixels[o + 2] = p.Z; dst.Pixels[o + 3] = p.W;
        }
        return dst;
    }
}
