using System.Numerics;
using Windows.Foundation;
using Windows.Graphics.Effects;
using Color = Windows.UI.Color;

namespace Microsoft.Graphics.Canvas.Effects;

public sealed class GaussianBlurEffect : CanvasEffectBase
{
    private float _blurAmount = 3f;

    public IGraphicsEffectSource? Source { get; set; }
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Soft;
    public EffectOptimization Optimization { get; set; } = EffectOptimization.Balanced;

    public float BlurAmount
    {
        get { ThrowIfDisposed(); return _blurAmount; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 250f, nameof(value)); _blurAmount = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator)
    {
        Rect b = GetSourceBoundsOrEmpty(Source, resourceCreator);
        if (b.IsEmpty || _blurAmount <= 0f || BorderMode == EffectBorderMode.Hard)
        {
            return b;
        }
        double pad = Math.Ceiling(_blurAmount * 3.0);
        return new Rect(b.X - pad, b.Y - pad, b.Width + pad * 2.0, b.Height + pad * 2.0);
    }

    protected override Rect ComputeRequiredSourceRectangle(Rect outputRectangle, Rect sourceBounds)
    {
        double pad = Math.Ceiling(_blurAmount * 3.0);
        var inflated = new Rect(
            outputRectangle.X - pad,
            outputRectangle.Y - pad,
            outputRectangle.Width + pad * 2.0,
            outputRectangle.Height + pad * 2.0);
        inflated.Intersect(sourceBounds);
        return inflated;
    }

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        return ApplySeparableGaussian(src, _blurAmount, BorderMode == EffectBorderMode.Hard);
    }

    internal static EffectImageBuffer ApplySeparableGaussian(EffectImageBuffer src, float sigma, bool hardBorder)
    {
        if (sigma <= 1e-4f)
        {
            return src.Clone();
        }

        int radius = Math.Clamp((int)MathF.Ceiling(sigma * 3f), 1, 64);
        float[] kernel = BuildGaussianKernel(sigma, radius);
        int w = src.Width;
        int h = src.Height;
        var temp = new EffectImageBuffer(w, h, src.Dpi, src.OriginX, src.OriginY);
        var dst = new EffectImageBuffer(w, h, src.Dpi, src.OriginX, src.OriginY);

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Vector4 sum = Vector4.Zero;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = x + k;
                    Vector4 s = hardBorder
                        ? src.GetPixel(Math.Clamp(sx, 0, w - 1), y)
                        : src.SampleZeroBorder(sx, y);
                    sum += s * kernel[k + radius];
                }
                temp.SetPixel(x, y, sum);
            }
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Vector4 sum = Vector4.Zero;
                for (int k = -radius; k <= radius; k++)
                {
                    int sy = y + k;
                    Vector4 s = hardBorder
                        ? temp.GetPixel(x, Math.Clamp(sy, 0, h - 1))
                        : temp.SampleZeroBorder(x, sy);
                    sum += s * kernel[k + radius];
                }
                dst.SetPixel(x, y, sum);
            }
        }

        return dst;
    }

    internal static float[] BuildGaussianKernel(float sigma, int radius)
    {
        float[] kernel = new float[radius * 2 + 1];
        float invTwoSigmaSq = 1f / (2f * sigma * sigma);
        float sum = 0f;
        for (int i = -radius; i <= radius; i++)
        {
            float weight = MathF.Exp(-(i * i) * invTwoSigmaSq);
            kernel[i + radius] = weight;
            sum += weight;
        }
        float invSum = 1f / sum;
        for (int i = 0; i < kernel.Length; i++)
        {
            kernel[i] *= invSum;
        }
        return kernel;
    }
}

public sealed class DirectionalBlurEffect : CanvasEffectBase
{
    private float _blurAmount = 3f;
    private float _angle;

    public IGraphicsEffectSource? Source { get; set; }
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Soft;
    public EffectOptimization Optimization { get; set; } = EffectOptimization.Balanced;

    public float BlurAmount
    {
        get { ThrowIfDisposed(); return _blurAmount; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 250f, nameof(value)); _blurAmount = value; }
    }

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
        if (_blurAmount <= 1e-4f) return src.Clone();
        int radius = Math.Clamp((int)MathF.Ceiling(_blurAmount * 3f), 1, 64);
        float[] kernel = GaussianBlurEffect.BuildGaussianKernel(_blurAmount, radius);
        float dx = MathF.Cos(_angle);
        float dy = MathF.Sin(_angle);
        CanvasEdgeBehavior? edge = BorderMode == EffectBorderMode.Hard ? CanvasEdgeBehavior.Clamp : null;

        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                Vector4 sum = Vector4.Zero;
                for (int k = -radius; k <= radius; k++)
                {
                    sum += src.SampleBilinear(x + dx * k, y + dy * k, edge, edge) * kernel[k + radius];
                }
                dst.SetPixel(x, y, sum);
            }
        }
        return dst;
    }
}

public sealed class MorphologyEffect : CanvasEffectBase
{
    private int _width = 1;
    private int _height = 1;

    public IGraphicsEffectSource? Source { get; set; }
    public MorphologyEffectMode Mode { get; set; } = MorphologyEffectMode.Erode;

    public int Width
    {
        get { ThrowIfDisposed(); return _width; }
        set { ThrowIfDisposed(); if (value < 1 || value > 100) throw new ArgumentOutOfRangeException(nameof(value)); _width = value; }
    }

    public int Height
    {
        get { ThrowIfDisposed(); return _height; }
        set { ThrowIfDisposed(); if (value < 1 || value > 100) throw new ArgumentOutOfRangeException(nameof(value)); _height = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        int w = src.Width, h = src.Height;
        int rx = _width / 2;
        int ry = _height / 2;
        bool dilate = Mode == MorphologyEffectMode.Dilate;

        var temp = new EffectImageBuffer(w, h, src.Dpi, src.OriginX, src.OriginY);
        var dst = new EffectImageBuffer(w, h, src.Dpi, src.OriginX, src.OriginY);

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Vector4 acc = src.GetPixel(x, y);
                for (int k = -rx; k <= rx; k++)
                {
                    Vector4 s = src.GetPixel(Math.Clamp(x + k, 0, w - 1), y);
                    acc = dilate ? Vector4.Max(acc, s) : Vector4.Min(acc, s);
                }
                temp.SetPixel(x, y, acc);
            }
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Vector4 acc = temp.GetPixel(x, y);
                for (int k = -ry; k <= ry; k++)
                {
                    Vector4 s = temp.GetPixel(x, Math.Clamp(y + k, 0, h - 1));
                    acc = dilate ? Vector4.Max(acc, s) : Vector4.Min(acc, s);
                }
                dst.SetPixel(x, y, acc);
            }
        }

        return dst;
    }
}

public sealed class ConvolveMatrixEffect : CanvasEffectBase
{
    private int _kernelWidth = 3;
    private int _kernelHeight = 3;
    private float _divisor = 1f;

    public IGraphicsEffectSource? Source { get; set; }
    public float[] KernelMatrix { get; set; } = [0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f];
    public float KernelOffset { get; set; }
    public Vector2 KernelScale { get; set; } = Vector2.One;
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Soft;
    public bool PreserveAlpha { get; set; }
    public bool ClampOutput { get; set; }
    public CanvasImageInterpolation InterpolationMode { get; set; } = CanvasImageInterpolation.Linear;

    public int KernelWidth
    {
        get { ThrowIfDisposed(); return _kernelWidth; }
        set { ThrowIfDisposed(); if (value < 1 || value > 25) throw new ArgumentOutOfRangeException(nameof(value)); _kernelWidth = value; }
    }

    public int KernelHeight
    {
        get { ThrowIfDisposed(); return _kernelHeight; }
        set { ThrowIfDisposed(); if (value < 1 || value > 25) throw new ArgumentOutOfRangeException(nameof(value)); _kernelHeight = value; }
    }

    public float Divisor
    {
        get { ThrowIfDisposed(); return _divisor; }
        set { ThrowIfDisposed(); ValidateFinite(value, nameof(value)); if (value == 0f) throw new ArgumentOutOfRangeException(nameof(value)); _divisor = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        int kw = _kernelWidth, kh = _kernelHeight;
        if (KernelMatrix is null || KernelMatrix.Length < kw * kh)
        {
            throw new InvalidOperationException("KernelMatrix length must be at least KernelWidth * KernelHeight.");
        }
        int cx = kw / 2, cy = kh / 2;
        float invDiv = 1f / _divisor;
        bool hard = BorderMode == EffectBorderMode.Hard;

        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                Vector4 sum = Vector4.Zero;
                for (int ky = 0; ky < kh; ky++)
                {
                    int sy = y + (ky - cy);
                    for (int kx = 0; kx < kw; kx++)
                    {
                        int sx = x + (kx - cx);
                        float w = KernelMatrix[ky * kw + kx];
                        Vector4 s = hard
                            ? src.GetPixel(Math.Clamp(sx, 0, src.Width - 1), Math.Clamp(sy, 0, src.Height - 1))
                            : src.SampleZeroBorder(sx, sy);
                        sum += s * w;
                    }
                }
                sum = sum * invDiv + new Vector4(KernelOffset, KernelOffset, KernelOffset, PreserveAlpha ? 0f : KernelOffset);
                if (PreserveAlpha)
                {
                    sum.W = src.GetPixel(x, y).W;
                }
                if (ClampOutput)
                {
                    sum = Vector4.Clamp(sum, Vector4.Zero, Vector4.One);
                }
                dst.SetPixel(x, y, sum);
            }
        }
        return dst;
    }
}

public sealed class EdgeDetectionEffect : CanvasEffectBase
{
    private float _amount = 0.5f;
    private float _blurAmount;

    public IGraphicsEffectSource? Source { get; set; }
    public EdgeDetectionEffectMode Mode { get; set; } = EdgeDetectionEffectMode.Sobel;
    public bool OverlayEdges { get; set; }
    public CanvasAlphaMode AlphaMode { get; set; } = CanvasAlphaMode.Premultiplied;

    public float Amount
    {
        get { ThrowIfDisposed(); return _amount; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 1f, nameof(value)); _amount = value; }
    }

    public float BlurAmount
    {
        get { ThrowIfDisposed(); return _blurAmount; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 10f, nameof(value)); _blurAmount = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        if (_blurAmount > 1e-4f)
        {
            src = GaussianBlurEffect.ApplySeparableGaussian(src, _blurAmount, hardBorder: true);
        }
        float mid = Mode == EdgeDetectionEffectMode.Sobel ? 2f : 1f;
        float gain = 0.5f + _amount * 4f;
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);

        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                float Lum(int dx, int dy)
                {
                    Vector4 p = src.GetPixel(Math.Clamp(x + dx, 0, src.Width - 1), Math.Clamp(y + dy, 0, src.Height - 1));
                    return p.X * 0.2126f + p.Y * 0.7152f + p.Z * 0.0722f;
                }
                float gx = -Lum(-1, -1) + Lum(1, -1) - mid * Lum(-1, 0) + mid * Lum(1, 0) - Lum(-1, 1) + Lum(1, 1);
                float gy = -Lum(-1, -1) - mid * Lum(0, -1) - Lum(1, -1) + Lum(-1, 1) + mid * Lum(0, 1) + Lum(1, 1);
                float mag = Math.Clamp(MathF.Sqrt(gx * gx + gy * gy) * gain, 0f, 1f);
                Vector4 orig = src.GetPixel(x, y);
                if (OverlayEdges)
                {
                    dst.SetPixel(x, y, Vector4.Clamp(orig + new Vector4(mag, mag, mag, 0f), Vector4.Zero, Vector4.One));
                }
                else
                {
                    dst.SetPixel(x, y, new Vector4(mag, mag, mag, orig.W));
                }
            }
        }
        return dst;
    }
}

public sealed class EmbossEffect : CanvasEffectBase
{
    private float _amount = 1f;
    private float _angle;

    public IGraphicsEffectSource? Source { get; set; }

    public float Amount
    {
        get { ThrowIfDisposed(); return _amount; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 10f, nameof(value)); _amount = value; }
    }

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
        float dx = MathF.Cos(_angle);
        float dy = MathF.Sin(_angle);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                Vector4 p0 = src.SampleBilinear(x - dx, y - dy, CanvasEdgeBehavior.Clamp, CanvasEdgeBehavior.Clamp);
                Vector4 p1 = src.SampleBilinear(x + dx, y + dy, CanvasEdgeBehavior.Clamp, CanvasEdgeBehavior.Clamp);
                Vector4 orig = src.GetPixel(x, y);
                Vector4 diff = (p1 - p0) * _amount;
                float r = Math.Clamp(0.5f + diff.X, 0f, 1f) * orig.W;
                float g = Math.Clamp(0.5f + diff.Y, 0f, 1f) * orig.W;
                float b = Math.Clamp(0.5f + diff.Z, 0f, 1f) * orig.W;
                dst.SetPixel(x, y, new Vector4(r, g, b, orig.W));
            }
        }
        return dst;
    }
}

public sealed class SharpenEffect : CanvasEffectBase
{
    private float _amount;
    private float _threshold;

    public IGraphicsEffectSource? Source { get; set; }

    public float Amount
    {
        get { ThrowIfDisposed(); return _amount; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 10f, nameof(value)); _amount = value; }
    }

    public float Threshold
    {
        get { ThrowIfDisposed(); return _threshold; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 1f, nameof(value)); _threshold = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        if (_amount <= 1e-4f) return src.Clone();
        EffectImageBuffer blurred = GaussianBlurEffect.ApplySeparableGaussian(src, 1.0f, hardBorder: true);
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        int count = src.Width * src.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            for (int c = 0; c < 3; c++)
            {
                float diff = src.Pixels[o + c] - blurred.Pixels[o + c];
                dst.Pixels[o + c] = MathF.Abs(diff) >= _threshold
                    ? Math.Clamp(src.Pixels[o + c] + diff * _amount, 0f, 1f)
                    : src.Pixels[o + c];
            }
            dst.Pixels[o + 3] = src.Pixels[o + 3];
        }
        return dst;
    }
}

public sealed class StraightenEffect : CanvasEffectBase
{
    private float _angle;

    public IGraphicsEffectSource? Source { get; set; }
    public bool MaintainSize { get; set; }
    public CanvasImageInterpolation InterpolationMode { get; set; } = CanvasImageInterpolation.Linear;

    public float Angle
    {
        get { ThrowIfDisposed(); return _angle; }
        set { ThrowIfDisposed(); ValidateRange(value, -MathF.PI / 4f, MathF.PI / 4f, nameof(value)); _angle = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        if (MathF.Abs(_angle) <= 1e-6f) return src.Clone();
        float cx = (src.Width - 1) * 0.5f;
        float cy = (src.Height - 1) * 0.5f;
        float cos = MathF.Cos(-_angle);
        float sin = MathF.Sin(-_angle);
        float zoom = MaintainSize ? (MathF.Abs(cos) + MathF.Abs(sin)) : 1f;
        float invZoom = 1f / zoom;

        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        for (int y = 0; y < src.Height; y++)
        {
            float dy = (y - cy) * invZoom;
            for (int x = 0; x < src.Width; x++)
            {
                float dx = (x - cx) * invZoom;
                float sx = cx + dx * cos - dy * sin;
                float sy = cy + dx * sin + dy * cos;
                dst.SetPixel(x, y, src.SampleBilinear(sx, sy));
            }
        }
        return dst;
    }
}

public sealed class ShadowEffect : CanvasEffectBase
{
    private float _blurAmount = 3f;
    private Vector4 _shadowColorHdr = new(0f, 0f, 0f, 1f);

    public IGraphicsEffectSource? Source { get; set; }
    public EffectOptimization Optimization { get; set; } = EffectOptimization.Balanced;

    public float BlurAmount
    {
        get { ThrowIfDisposed(); return _blurAmount; }
        set { ThrowIfDisposed(); ValidateRange(value, 0f, 250f, nameof(value)); _blurAmount = value; }
    }

    public Color ShadowColor
    {
        get { ThrowIfDisposed(); return EffectImageBuffer.ToColor(_shadowColorHdr); }
        set { ThrowIfDisposed(); _shadowColorHdr = EffectImageBuffer.FromColor(value); }
    }

    public Vector4 ShadowColorHdr
    {
        get { ThrowIfDisposed(); return _shadowColorHdr; }
        set { ThrowIfDisposed(); _shadowColorHdr = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator)
    {
        Rect b = GetSourceBoundsOrEmpty(Source, resourceCreator);
        if (b.IsEmpty || _blurAmount <= 0f) return b;
        double pad = Math.Ceiling(_blurAmount * 3.0);
        return new Rect(b.X - pad, b.Y - pad, b.Width + pad * 2.0, b.Height + pad * 2.0);
    }

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        EffectImageBuffer blurred = GaussianBlurEffect.ApplySeparableGaussian(src, _blurAmount, hardBorder: false);
        var dst = new EffectImageBuffer(blurred.Width, blurred.Height, blurred.Dpi, blurred.OriginX, blurred.OriginY);
        int count = blurred.Width * blurred.Height;
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            float a = blurred.Pixels[o + 3] * _shadowColorHdr.W;
            dst.Pixels[o] = _shadowColorHdr.X * a;
            dst.Pixels[o + 1] = _shadowColorHdr.Y * a;
            dst.Pixels[o + 2] = _shadowColorHdr.Z * a;
            dst.Pixels[o + 3] = a;
        }
        return dst;
    }
}

public sealed class DisplacementMapEffect : CanvasEffectBase
{
    private float _amount;

    public IGraphicsEffectSource? Source { get; set; }
    public IGraphicsEffectSource? Displacement { get; set; }
    public EffectChannelSelect XChannelSelect { get; set; } = EffectChannelSelect.Red;
    public EffectChannelSelect YChannelSelect { get; set; } = EffectChannelSelect.Green;

    public float Amount
    {
        get { ThrowIfDisposed(); return _amount; }
        set { ThrowIfDisposed(); ValidateFinite(value, nameof(value)); _amount = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds, nameof(Source));
        EffectImageBuffer disp = ResolveRequiredSource(Displacement, device, dpi, requestedBounds, nameof(Displacement));
        int xc = (int)XChannelSelect;
        int yc = (int)YChannelSelect;
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                Vector4 d = disp.SampleClamped(x, y, CanvasEdgeBehavior.Clamp, CanvasEdgeBehavior.Clamp);
                float dx = (GetChannel(d, xc) - 0.5f) * _amount;
                float dy = (GetChannel(d, yc) - 0.5f) * _amount;
                dst.SetPixel(x, y, src.SampleBilinear(x + dx, y + dy));
            }
        }
        return dst;
    }

    private static float GetChannel(Vector4 v, int c) => c switch
    {
        0 => v.X,
        1 => v.Y,
        2 => v.Z,
        _ => v.W
    };
}

public sealed class TurbulenceEffect : CanvasEffectBase
{
    private int _octaves = 1;

    public Vector2 Offset { get; set; } = Vector2.Zero;
    public Vector2 Size { get; set; } = new(256f, 256f);
    public Vector2 Frequency { get; set; } = new(0.01f, 0.01f);
    public int Seed { get; set; }
    public TurbulenceEffectNoise Noise { get; set; } = TurbulenceEffectNoise.FractalSum;
    public bool Stitchable { get; set; }

    public int Octaves
    {
        get { ThrowIfDisposed(); return _octaves; }
        set { ThrowIfDisposed(); if (value < 1 || value > 15) throw new ArgumentOutOfRangeException(nameof(value)); _octaves = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        new(Offset.X, Offset.Y, MathF.Max(1f, Size.X), MathF.Max(1f, Size.Y));

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        int w = Math.Max(1, (int)MathF.Ceiling(requestedBounds is { Width: > 0 } rb ? (float)rb.Width : Size.X));
        int h = Math.Max(1, (int)MathF.Ceiling(requestedBounds is { Height: > 0 } rb2 ? (float)rb2.Height : Size.Y));
        var dst = new EffectImageBuffer(w, h, dpi, Offset.X, Offset.Y);
        bool turb = Noise == TurbulenceEffectNoise.Turbulence;
        float fxBase = MathF.Max(1e-5f, Frequency.X);
        float fyBase = MathF.Max(1e-5f, Frequency.Y);

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float r = EvalChannel(x + Offset.X, y + Offset.Y, fxBase, fyBase, Seed, 0, turb);
                float g = EvalChannel(x + Offset.X, y + Offset.Y, fxBase, fyBase, Seed, 1, turb);
                float b = EvalChannel(x + Offset.X, y + Offset.Y, fxBase, fyBase, Seed, 2, turb);
                float a = EvalChannel(x + Offset.X, y + Offset.Y, fxBase, fyBase, Seed, 3, turb);
                dst.SetPixel(x, y, new Vector4(r * a, g * a, b * a, a));
            }
        }
        return dst;
    }

    private float EvalChannel(float x, float y, float fx, float fy, int seed, int channel, bool turbulence)
    {
        float sum = 0f;
        float amp = 1f;
        float norm = 0f;
        for (int oct = 0; oct < _octaves; oct++)
        {
            float n = ValueNoise(x * fx, y * fy, seed + channel * 1013 + oct * 97);
            sum += (turbulence ? MathF.Abs(n) : (n * 0.5f + 0.5f)) * amp;
            norm += amp;
            fx *= 2f;
            fy *= 2f;
            amp *= 0.5f;
        }
        return Math.Clamp(sum / MathF.Max(1e-6f, norm), 0f, 1f);
    }

    private static float ValueNoise(float x, float y, int seed)
    {
        int x0 = (int)MathF.Floor(x);
        int y0 = (int)MathF.Floor(y);
        float tx = x - x0;
        float ty = y - y0;
        float sx = tx * tx * (3f - 2f * tx);
        float sy = ty * ty * (3f - 2f * ty);
        float v00 = Hash(x0, y0, seed);
        float v10 = Hash(x0 + 1, y0, seed);
        float v01 = Hash(x0, y0 + 1, seed);
        float v11 = Hash(x0 + 1, y0 + 1, seed);
        float top = v00 + (v10 - v00) * sx;
        float bot = v01 + (v11 - v01) * sx;
        return top + (bot - top) * sy;
    }

    private static float Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h / (float)uint.MaxValue) * 2f - 1f;
        }
    }
}
