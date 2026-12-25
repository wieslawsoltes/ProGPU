using System.Numerics;
using Windows.Foundation;
using Windows.Graphics.Effects;
using Color = Windows.UI.Color;

namespace Microsoft.Graphics.Canvas.Effects;

public sealed class BlendEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Background { get; set; }
    public IGraphicsEffectSource? Foreground { get; set; }
    public BlendEffectMode Mode { get; set; } = BlendEffectMode.Multiply;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator)
    {
        Rect bg = GetSourceBoundsOrEmpty(Background, resourceCreator);
        Rect fg = GetSourceBoundsOrEmpty(Foreground, resourceCreator);
        if (bg.IsEmpty) return fg;
        if (fg.IsEmpty) return bg;
        bg.Union(fg);
        return bg;
    }

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer bg = ResolveRequiredSource(Background, device, dpi, requestedBounds, nameof(Background));
        EffectImageBuffer fg = ResolveRequiredSource(Foreground, device, dpi, requestedBounds, nameof(Foreground));
        int w = Math.Max(bg.Width, fg.Width);
        int h = Math.Max(bg.Height, fg.Height);
        var dst = new EffectImageBuffer(w, h, dpi);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Vector4 bp = bg.SampleZeroBorder(x, y);
                Vector4 fp = fg.SampleZeroBorder(x, y);
                dst.SetPixel(x, y, BlendPixel(bp, fp, Mode));
            }
        }
        return dst;
    }

    private static Vector4 BlendPixel(Vector4 bp, Vector4 fp, BlendEffectMode mode)
    {
        Vector4 b = EffectImageBuffer.Unpremultiply(bp);
        Vector4 f = EffectImageBuffer.Unpremultiply(fp);
        float outA = f.W + b.W * (1f - f.W);
        if (outA <= 1e-6f) return Vector4.Zero;

        Vector3 blended = mode switch
        {
            BlendEffectMode.Hue => SetLum(SetSat(new Vector3(f.X, f.Y, f.Z), Sat(new Vector3(b.X, b.Y, b.Z))), Lum(new Vector3(b.X, b.Y, b.Z))),
            BlendEffectMode.Saturation => SetLum(SetSat(new Vector3(b.X, b.Y, b.Z), Sat(new Vector3(f.X, f.Y, f.Z))), Lum(new Vector3(b.X, b.Y, b.Z))),
            BlendEffectMode.Color => SetLum(new Vector3(f.X, f.Y, f.Z), Lum(new Vector3(b.X, b.Y, b.Z))),
            BlendEffectMode.Luminosity => SetLum(new Vector3(b.X, b.Y, b.Z), Lum(new Vector3(f.X, f.Y, f.Z))),
            BlendEffectMode.DarkerColor => Lum(new Vector3(f.X, f.Y, f.Z)) < Lum(new Vector3(b.X, b.Y, b.Z))
                ? new Vector3(f.X, f.Y, f.Z) : new Vector3(b.X, b.Y, b.Z),
            BlendEffectMode.LighterColor => Lum(new Vector3(f.X, f.Y, f.Z)) > Lum(new Vector3(b.X, b.Y, b.Z))
                ? new Vector3(f.X, f.Y, f.Z) : new Vector3(b.X, b.Y, b.Z),
            _ => new Vector3(
                BlendChannel(b.X, f.X, mode),
                BlendChannel(b.Y, f.Y, mode),
                BlendChannel(b.Z, f.Z, mode))
        };

        float r = (1f - f.W) * bp.X + (1f - b.W) * fp.X + b.W * f.W * blended.X;
        float g = (1f - f.W) * bp.Y + (1f - b.W) * fp.Y + b.W * f.W * blended.Y;
        float bl = (1f - f.W) * bp.Z + (1f - b.W) * fp.Z + b.W * f.W * blended.Z;
        return new Vector4(Math.Clamp(r, 0f, 1f), Math.Clamp(g, 0f, 1f), Math.Clamp(bl, 0f, 1f), Math.Clamp(outA, 0f, 1f));
    }

    private static float BlendChannel(float b, float f, BlendEffectMode mode) => mode switch
    {
        BlendEffectMode.Multiply => b * f,
        BlendEffectMode.Screen => b + f - b * f,
        BlendEffectMode.Darken => MathF.Min(b, f),
        BlendEffectMode.Lighten => MathF.Max(b, f),
        BlendEffectMode.Dissolve => f,
        BlendEffectMode.ColorBurn => f <= 1e-6f ? 0f : 1f - MathF.Min(1f, (1f - b) / f),
        BlendEffectMode.LinearBurn => MathF.Max(0f, b + f - 1f),
        BlendEffectMode.ColorDodge => f >= 1f - 1e-6f ? 1f : MathF.Min(1f, b / (1f - f)),
        BlendEffectMode.LinearDodge => MathF.Min(1f, b + f),
        BlendEffectMode.Overlay => b < 0.5f ? 2f * b * f : 1f - 2f * (1f - b) * (1f - f),
        BlendEffectMode.SoftLight => f <= 0.5f
            ? b - (1f - 2f * f) * b * (1f - b)
            : b + (2f * f - 1f) * (MathF.Sqrt(MathF.Max(0f, b)) - b),
        BlendEffectMode.HardLight => f < 0.5f ? 2f * b * f : 1f - 2f * (1f - b) * (1f - f),
        BlendEffectMode.VividLight => f < 0.5f
            ? (f <= 1e-6f ? 0f : 1f - MathF.Min(1f, (1f - b) / (2f * f)))
            : (f >= 1f - 1e-6f ? 1f : MathF.Min(1f, b / (2f * (1f - f)))),
        BlendEffectMode.LinearLight => Math.Clamp(b + 2f * f - 1f, 0f, 1f),
        BlendEffectMode.PinLight => f < 0.5f ? MathF.Min(b, 2f * f) : MathF.Max(b, 2f * f - 1f),
        BlendEffectMode.HardMix => (b + f) >= 1f ? 1f : 0f,
        BlendEffectMode.Difference => MathF.Abs(b - f),
        BlendEffectMode.Exclusion => b + f - 2f * b * f,
        BlendEffectMode.Subtract => MathF.Max(0f, b - f),
        BlendEffectMode.Division => f <= 1e-6f ? 1f : MathF.Min(1f, b / f),
        _ => f
    };

    private static float Lum(Vector3 c) => c.X * 0.3f + c.Y * 0.59f + c.Z * 0.11f;
    private static float Sat(Vector3 c) => MathF.Max(c.X, MathF.Max(c.Y, c.Z)) - MathF.Min(c.X, MathF.Min(c.Y, c.Z));

    private static Vector3 SetLum(Vector3 c, float l)
    {
        float d = l - Lum(c);
        c = new Vector3(c.X + d, c.Y + d, c.Z + d);
        float min = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        float max = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        float lum = Lum(c);
        if (min < 0f && lum - min > 1e-6f)
        {
            c = new Vector3(lum) + (c - new Vector3(lum)) * (lum / (lum - min));
        }
        if (max > 1f && max - lum > 1e-6f)
        {
            c = new Vector3(lum) + (c - new Vector3(lum)) * ((1f - lum) / (max - lum));
        }
        return Vector3.Clamp(c, Vector3.Zero, Vector3.One);
    }

    private static Vector3 SetSat(Vector3 c, float s)
    {
        float min = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        float max = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        float span = max - min;
        if (span <= 1e-6f) return Vector3.Zero;
        float scale = s / span;
        return new Vector3((c.X - min) * scale, (c.Y - min) * scale, (c.Z - min) * scale);
    }
}

public sealed class CompositeEffect : CanvasEffectBase
{
    public IList<IGraphicsEffectSource> Sources { get; } = new List<IGraphicsEffectSource>();
    public CanvasComposite Mode { get; set; } = CanvasComposite.SourceOver;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator)
    {
        Rect total = Rect.Empty;
        for (int i = 0; i < Sources.Count; i++)
        {
            Rect b = GetSourceBoundsOrEmpty(Sources[i], resourceCreator);
            if (!b.IsEmpty)
            {
                if (total.IsEmpty) total = b;
                else total.Union(b);
            }
        }
        return total;
    }

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        if (Sources.Count == 0)
        {
            throw new InvalidOperationException("CompositeEffect requires at least one source.");
        }
        EffectImageBuffer acc = ResolveSource(Sources[0], device, dpi, requestedBounds);
        for (int s = 1; s < Sources.Count; s++)
        {
            EffectImageBuffer next = ResolveSource(Sources[s], device, dpi, requestedBounds);
            int w = Math.Max(acc.Width, next.Width);
            int h = Math.Max(acc.Height, next.Height);
            var combined = new EffectImageBuffer(w, h, dpi);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    Vector4 d = acc.SampleZeroBorder(x, y);
                    Vector4 src = next.SampleZeroBorder(x, y);
                    combined.SetPixel(x, y, PorterDuff(src, d, Mode));
                }
            }
            acc = combined;
        }
        return acc;
    }

    private static Vector4 PorterDuff(Vector4 s, Vector4 d, CanvasComposite mode) => mode switch
    {
        CanvasComposite.SourceOver => s + d * (1f - s.W),
        CanvasComposite.DestinationOver => d + s * (1f - d.W),
        CanvasComposite.SourceIn => s * d.W,
        CanvasComposite.DestinationIn => d * s.W,
        CanvasComposite.SourceOut => s * (1f - d.W),
        CanvasComposite.DestinationOut => d * (1f - s.W),
        CanvasComposite.SourceAtop => s * d.W + d * (1f - s.W),
        CanvasComposite.DestinationAtop => d * s.W + s * (1f - d.W),
        CanvasComposite.Xor => s * (1f - d.W) + d * (1f - s.W),
        CanvasComposite.Add => Vector4.Clamp(s + d, Vector4.Zero, Vector4.One),
        CanvasComposite.Copy or CanvasComposite.BoundedCopy => s,
        CanvasComposite.MaskInvert => d * (1f - s.W),
        _ => s + d * (1f - s.W)
    };
}

public sealed class ArithmeticCompositeEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source1 { get; set; }
    public IGraphicsEffectSource? Source2 { get; set; }
    public float MultiplyAmount { get; set; } = 1f;
    public float Source1Amount { get; set; }
    public float Source2Amount { get; set; }
    public float Offset { get; set; }
    public bool ClampOutput { get; set; }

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
        var offsetVec = new Vector4(Offset);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Vector4 p1 = s1.SampleZeroBorder(x, y);
                Vector4 p2 = s2.SampleZeroBorder(x, y);
                Vector4 res = p1 * p2 * MultiplyAmount + p1 * Source1Amount + p2 * Source2Amount + offsetVec;
                if (ClampOutput) res = Vector4.Clamp(res, Vector4.Zero, Vector4.One);
                dst.SetPixel(x, y, res);
            }
        }
        return dst;
    }
}

public sealed class AlphaMaskEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public IGraphicsEffectSource? AlphaMask { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds, nameof(Source));
        EffectImageBuffer mask = ResolveRequiredSource(AlphaMask, device, dpi, requestedBounds, nameof(AlphaMask));
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                float ma = mask.SampleZeroBorder(x, y).W;
                dst.SetPixel(x, y, src.GetPixel(x, y) * ma);
            }
        }
        return dst;
    }
}

public sealed class BorderEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public CanvasEdgeBehavior ExtendX { get; set; } = CanvasEdgeBehavior.Clamp;
    public CanvasEdgeBehavior ExtendY { get; set; } = CanvasEdgeBehavior.Clamp;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        int w = requestedBounds is { Width: > 0 } rb ? Math.Max(1, (int)MathF.Ceiling((float)rb.Width)) : src.Width;
        int h = requestedBounds is { Height: > 0 } rb2 ? Math.Max(1, (int)MathF.Ceiling((float)rb2.Height)) : src.Height;
        var dst = new EffectImageBuffer(w, h, src.Dpi);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                dst.SetPixel(x, y, src.SampleClamped(x, y, ExtendX, ExtendY));
            }
        }
        return dst;
    }
}

public sealed class CropEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public Rect SourceRectangle { get; set; } = new(0, 0, 256, 256);
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Soft;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        SourceRectangle;

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, SourceRectangle);
        int sx0 = (int)MathF.Floor((float)SourceRectangle.X);
        int sy0 = (int)MathF.Floor((float)SourceRectangle.Y);
        int w = Math.Max(1, (int)MathF.Ceiling((float)SourceRectangle.Width));
        int h = Math.Max(1, (int)MathF.Ceiling((float)SourceRectangle.Height));
        var dst = new EffectImageBuffer(w, h, src.Dpi, (float)SourceRectangle.X, (float)SourceRectangle.Y);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                dst.SetPixel(x, y, src.SampleZeroBorder(sx0 + x, sy0 + y));
            }
        }
        return dst;
    }
}

public sealed class AtlasEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public Rect SourceRectangle { get; set; } = new(0, 0, 256, 256);
    public Rect PaddingRectangle { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        SourceRectangle;

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, SourceRectangle);
        int sx0 = (int)MathF.Floor((float)SourceRectangle.X);
        int sy0 = (int)MathF.Floor((float)SourceRectangle.Y);
        int w = Math.Max(1, (int)MathF.Ceiling((float)SourceRectangle.Width));
        int h = Math.Max(1, (int)MathF.Ceiling((float)SourceRectangle.Height));
        var dst = new EffectImageBuffer(w, h, src.Dpi);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                dst.SetPixel(x, y, src.SampleZeroBorder(sx0 + x, sy0 + y));
            }
        }
        return dst;
    }
}

public sealed class ScaleEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public Vector2 Scale { get; set; } = Vector2.One;
    public Vector2 CenterPoint { get; set; } = Vector2.Zero;
    public float Sharpness { get; set; }
    public CanvasImageInterpolation InterpolationMode { get; set; } = CanvasImageInterpolation.Linear;
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Soft;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator)
    {
        Rect b = GetSourceBoundsOrEmpty(Source, resourceCreator);
        if (b.IsEmpty) return Rect.Empty;
        return new Rect(
            CenterPoint.X + (b.X - CenterPoint.X) * Scale.X,
            CenterPoint.Y + (b.Y - CenterPoint.Y) * Scale.Y,
            Math.Abs(b.Width * Scale.X),
            Math.Abs(b.Height * Scale.Y));
    }

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        int w = Math.Max(1, (int)MathF.Ceiling(src.Width * MathF.Abs(Scale.X)));
        int h = Math.Max(1, (int)MathF.Ceiling(src.Height * MathF.Abs(Scale.Y)));
        var dst = new EffectImageBuffer(w, h, src.Dpi);
        float invX = MathF.Abs(Scale.X) > 1e-6f ? 1f / Scale.X : 0f;
        float invY = MathF.Abs(Scale.Y) > 1e-6f ? 1f / Scale.Y : 0f;
        CanvasEdgeBehavior? edge = BorderMode == EffectBorderMode.Hard ? CanvasEdgeBehavior.Clamp : null;

        for (int y = 0; y < h; y++)
        {
            float sy = (y + 0.5f) * invY - 0.5f;
            for (int x = 0; x < w; x++)
            {
                float sx = (x + 0.5f) * invX - 0.5f;
                Vector4 p = InterpolationMode == CanvasImageInterpolation.NearestNeighbor
                    ? src.SampleClamped((int)MathF.Round(sx), (int)MathF.Round(sy), CanvasEdgeBehavior.Clamp, CanvasEdgeBehavior.Clamp)
                    : src.SampleBilinear(sx, sy, edge, edge);
                dst.SetPixel(x, y, p);
            }
        }
        return dst;
    }
}

public sealed class Transform2DEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public Matrix3x2 TransformMatrix { get; set; } = Matrix3x2.Identity;
    public CanvasImageInterpolation InterpolationMode { get; set; } = CanvasImageInterpolation.Linear;
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Soft;
    public float Sharpness { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        CanvasContract.TransformBounds(GetSourceBoundsOrEmpty(Source, resourceCreator), TransformMatrix);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        if (!Matrix3x2.Invert(TransformMatrix, out Matrix3x2 inv))
        {
            return new EffectImageBuffer(src.Width, src.Height, src.Dpi);
        }
        int w = requestedBounds is { Width: > 0 } rb ? Math.Max(1, (int)MathF.Ceiling((float)rb.Width)) : src.Width;
        int h = requestedBounds is { Height: > 0 } rb2 ? Math.Max(1, (int)MathF.Ceiling((float)rb2.Height)) : src.Height;
        var dst = new EffectImageBuffer(w, h, src.Dpi);
        CanvasEdgeBehavior? edge = BorderMode == EffectBorderMode.Hard ? CanvasEdgeBehavior.Clamp : null;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Vector2 sp = Vector2.Transform(new Vector2(x, y), inv);
                dst.SetPixel(x, y, src.SampleBilinear(sp.X, sp.Y, edge, edge));
            }
        }
        return dst;
    }
}

public sealed class Transform3DEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public Matrix4x4 TransformMatrix { get; set; } = Matrix4x4.Identity;
    public CanvasImageInterpolation InterpolationMode { get; set; } = CanvasImageInterpolation.Linear;
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Soft;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        if (!Matrix4x4.Invert(TransformMatrix, out Matrix4x4 inv))
        {
            return new EffectImageBuffer(src.Width, src.Height, src.Dpi);
        }
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi);
        CanvasEdgeBehavior? edge = BorderMode == EffectBorderMode.Hard ? CanvasEdgeBehavior.Clamp : null;
        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                Vector4 p = Vector4.Transform(new Vector4(x, y, 0f, 1f), inv);
                float invW = MathF.Abs(p.W) > 1e-6f ? 1f / p.W : 1f;
                dst.SetPixel(x, y, src.SampleBilinear(p.X * invW, p.Y * invW, edge, edge));
            }
        }
        return dst;
    }
}

public sealed class TileEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public Rect SourceRectangle { get; set; } = new(0, 0, 256, 256);

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        int tileX = (int)MathF.Floor((float)SourceRectangle.X);
        int tileY = (int)MathF.Floor((float)SourceRectangle.Y);
        int tileW = Math.Max(1, (int)MathF.Ceiling((float)SourceRectangle.Width));
        int tileH = Math.Max(1, (int)MathF.Ceiling((float)SourceRectangle.Height));
        int w = requestedBounds is { Width: > 0 } rb ? Math.Max(1, (int)MathF.Ceiling((float)rb.Width)) : src.Width;
        int h = requestedBounds is { Height: > 0 } rb2 ? Math.Max(1, (int)MathF.Ceiling((float)rb2.Height)) : src.Height;

        var dst = new EffectImageBuffer(w, h, src.Dpi);
        for (int y = 0; y < h; y++)
        {
            int ty = tileY + ((y % tileH) + tileH) % tileH;
            for (int x = 0; x < w; x++)
            {
                int tx = tileX + ((x % tileW) + tileW) % tileW;
                dst.SetPixel(x, y, src.SampleZeroBorder(tx, ty));
            }
        }
        return dst;
    }
}

public sealed class DpiCompensationEffect : CanvasEffectBase
{
    public IGraphicsEffectSource? Source { get; set; }
    public Vector2 SourceDpi { get; set; } = new(96f, 96f);
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Hard;
    public CanvasImageInterpolation InterpolationMode { get; set; } = CanvasImageInterpolation.Linear;

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        float sx = SourceDpi.X > 0f ? dpi / SourceDpi.X : 1f;
        float sy = SourceDpi.Y > 0f ? dpi / SourceDpi.Y : 1f;
        if (MathF.Abs(sx - 1f) < 1e-4f && MathF.Abs(sy - 1f) < 1e-4f)
        {
            return src.Clone();
        }
        using var scale = new ScaleEffect
        {
            Source = Source,
            Scale = new Vector2(sx, sy),
            InterpolationMode = InterpolationMode,
            BorderMode = BorderMode
        };
        return scale.Evaluate(device, dpi, requestedBounds);
    }
}

public abstract class LightingEffectBase : CanvasEffectBase
{
    private Vector4 _lightColorHdr = Vector4.One;

    public IGraphicsEffectSource? Source { get; set; }
    public float HeightMapScale { get; set; } = 1f;
    public Vector2 HeightMapKernelSize { get; set; } = Vector2.One;
    public CanvasImageInterpolation HeightMapInterpolationMode { get; set; } = CanvasImageInterpolation.Linear;

    public Color LightColor
    {
        get { ThrowIfDisposed(); return EffectImageBuffer.ToColor(_lightColorHdr); }
        set { ThrowIfDisposed(); _lightColorHdr = EffectImageBuffer.FromColor(value); }
    }

    public Vector4 LightColorHdr
    {
        get { ThrowIfDisposed(); return _lightColorHdr; }
        set { ThrowIfDisposed(); _lightColorHdr = value; }
    }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator) =>
        GetSourceBoundsOrEmpty(Source, resourceCreator);

    internal EffectImageBuffer RenderLighting(
        EffectImageBuffer src,
        bool isSpecular,
        float strength,
        float specularExponent,
        Func<float, float, float, (Vector3 Dir, float Attenuation)> lightSampler)
    {
        var dst = new EffectImageBuffer(src.Width, src.Height, src.Dpi, src.OriginX, src.OriginY);
        var lightRgb = new Vector3(_lightColorHdr.X, _lightColorHdr.Y, _lightColorHdr.Z);
        var eye = Vector3.UnitZ;

        for (int y = 0; y < src.Height; y++)
        {
            for (int x = 0; x < src.Width; x++)
            {
                float hL = src.GetPixel(Math.Clamp(x - 1, 0, src.Width - 1), y).W;
                float hR = src.GetPixel(Math.Clamp(x + 1, 0, src.Width - 1), y).W;
                float hU = src.GetPixel(x, Math.Clamp(y - 1, 0, src.Height - 1)).W;
                float hD = src.GetPixel(x, Math.Clamp(y + 1, 0, src.Height - 1)).W;
                float hC = src.GetPixel(x, y).W;

                Vector3 normal = Vector3.Normalize(new Vector3(
                    -(hR - hL) * HeightMapScale * 0.5f,
                    -(hD - hU) * HeightMapScale * 0.5f,
                    1f));

                var (dir, atten) = lightSampler(x, y, hC * HeightMapScale);
                float intensity;
                if (isSpecular)
                {
                    Vector3 half = Vector3.Normalize(dir + eye);
                    intensity = strength * MathF.Pow(MathF.Max(0f, Vector3.Dot(normal, half)), MathF.Max(1f, specularExponent)) * atten;
                }
                else
                {
                    intensity = strength * MathF.Max(0f, Vector3.Dot(normal, dir)) * atten;
                }

                Vector3 lit = Vector3.Clamp(lightRgb * intensity, Vector3.Zero, Vector3.One);
                float alpha = isSpecular ? MathF.Max(lit.X, MathF.Max(lit.Y, lit.Z)) : 1f;
                dst.SetPixel(x, y, new Vector4(lit.X, lit.Y, lit.Z, alpha));
            }
        }
        return dst;
    }
}

public sealed class DistantDiffuseEffect : LightingEffectBase
{
    public float Azimuth { get; set; }
    public float Elevation { get; set; }
    public float DiffuseAmount { get; set; } = 1f;

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        Vector3 dir = Vector3.Normalize(new Vector3(
            MathF.Cos(Azimuth) * MathF.Cos(Elevation),
            MathF.Sin(Azimuth) * MathF.Cos(Elevation),
            MathF.Sin(Elevation)));
        return RenderLighting(src, isSpecular: false, DiffuseAmount, 1f, (_, _, _) => (dir, 1f));
    }
}

public sealed class PointDiffuseEffect : LightingEffectBase
{
    public Vector3 LightPosition { get; set; } = new(0f, 0f, 100f);
    public float DiffuseAmount { get; set; } = 1f;

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        Vector3 pos = LightPosition;
        return RenderLighting(src, isSpecular: false, DiffuseAmount, 1f, (x, y, z) =>
            (Vector3.Normalize(pos - new Vector3(x, y, z)), 1f));
    }
}

public sealed class SpotDiffuseEffect : LightingEffectBase
{
    public Vector3 LightPosition { get; set; } = new(0f, 0f, 100f);
    public Vector3 LightTarget { get; set; } = Vector3.Zero;
    public float Focus { get; set; } = 1f;
    public float LimitingConeAngle { get; set; } = MathF.PI / 2f;
    public float DiffuseAmount { get; set; } = 1f;

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        Vector3 pos = LightPosition;
        Vector3 spotDir = Vector3.Normalize(LightTarget - pos);
        float cosCone = MathF.Cos(LimitingConeAngle);
        float focus = MathF.Max(1f, Focus);
        return RenderLighting(src, isSpecular: false, DiffuseAmount, 1f, (x, y, z) =>
        {
            Vector3 toLight = Vector3.Normalize(pos - new Vector3(x, y, z));
            float cosAngle = Vector3.Dot(-toLight, spotDir);
            float atten = cosAngle >= cosCone ? MathF.Pow(MathF.Max(0f, cosAngle), focus) : 0f;
            return (toLight, atten);
        });
    }
}

public sealed class DistantSpecularEffect : LightingEffectBase
{
    public float Azimuth { get; set; }
    public float Elevation { get; set; }
    public float SpecularAmount { get; set; } = 1f;
    public float SpecularExponent { get; set; } = 1f;

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        Vector3 dir = Vector3.Normalize(new Vector3(
            MathF.Cos(Azimuth) * MathF.Cos(Elevation),
            MathF.Sin(Azimuth) * MathF.Cos(Elevation),
            MathF.Sin(Elevation)));
        return RenderLighting(src, isSpecular: true, SpecularAmount, SpecularExponent, (_, _, _) => (dir, 1f));
    }
}

public sealed class PointSpecularEffect : LightingEffectBase
{
    public Vector3 LightPosition { get; set; } = new(0f, 0f, 100f);
    public float SpecularAmount { get; set; } = 1f;
    public float SpecularExponent { get; set; } = 1f;

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        Vector3 pos = LightPosition;
        return RenderLighting(src, isSpecular: true, SpecularAmount, SpecularExponent, (x, y, z) =>
            (Vector3.Normalize(pos - new Vector3(x, y, z)), 1f));
    }
}

public sealed class SpotSpecularEffect : LightingEffectBase
{
    public Vector3 LightPosition { get; set; } = new(0f, 0f, 100f);
    public Vector3 LightTarget { get; set; } = Vector3.Zero;
    public float Focus { get; set; } = 1f;
    public float LimitingConeAngle { get; set; } = MathF.PI / 2f;
    public float SpecularAmount { get; set; } = 1f;
    public float SpecularExponent { get; set; } = 1f;

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer src = ResolveRequiredSource(Source, device, dpi, requestedBounds);
        Vector3 pos = LightPosition;
        Vector3 spotDir = Vector3.Normalize(LightTarget - pos);
        float cosCone = MathF.Cos(LimitingConeAngle);
        float focus = MathF.Max(1f, Focus);
        return RenderLighting(src, isSpecular: true, SpecularAmount, SpecularExponent, (x, y, z) =>
        {
            Vector3 toLight = Vector3.Normalize(pos - new Vector3(x, y, z));
            float cosAngle = Vector3.Dot(-toLight, spotDir);
            float atten = cosAngle >= cosCone ? MathF.Pow(MathF.Max(0f, cosAngle), focus) : 0f;
            return (toLight, atten);
        });
    }
}

/// <summary>
/// Cross-platform Win2D custom pixel shader effect supporting DXBC/WGSL shader payloads,
/// typed shader properties, 8 input sources, and portable per-pixel evaluation callbacks.
/// </summary>
public sealed class PixelShaderEffect : CanvasEffectBase
{
    private readonly byte[] _shaderCode;

    public PixelShaderEffect(byte[] shaderCode)
    {
        ArgumentNullException.ThrowIfNull(shaderCode);
        if (shaderCode.Length == 0)
        {
            throw new ArgumentException("Shader bytecode cannot be empty.", nameof(shaderCode));
        }
        _shaderCode = (byte[])shaderCode.Clone();
    }

    public ReadOnlyMemory<byte> ShaderCode => _shaderCode;
    public IDictionary<string, object> Properties { get; } = new Dictionary<string, object>(StringComparer.Ordinal);
    public int MaxSamplerOffset { get; set; }

    public IGraphicsEffectSource? Source1 { get; set; }
    public IGraphicsEffectSource? Source2 { get; set; }
    public IGraphicsEffectSource? Source3 { get; set; }
    public IGraphicsEffectSource? Source4 { get; set; }
    public IGraphicsEffectSource? Source5 { get; set; }
    public IGraphicsEffectSource? Source6 { get; set; }
    public IGraphicsEffectSource? Source7 { get; set; }
    public IGraphicsEffectSource? Source8 { get; set; }

    public EffectBorderMode Source1BorderMode { get; set; } = EffectBorderMode.Soft;
    public EffectBorderMode Source2BorderMode { get; set; } = EffectBorderMode.Soft;
    public EffectBorderMode Source3BorderMode { get; set; } = EffectBorderMode.Soft;
    public EffectBorderMode Source4BorderMode { get; set; } = EffectBorderMode.Soft;
    public EffectBorderMode Source5BorderMode { get; set; } = EffectBorderMode.Soft;
    public EffectBorderMode Source6BorderMode { get; set; } = EffectBorderMode.Soft;
    public EffectBorderMode Source7BorderMode { get; set; } = EffectBorderMode.Soft;
    public EffectBorderMode Source8BorderMode { get; set; } = EffectBorderMode.Soft;

    public CanvasImageInterpolation Source1Interpolation { get; set; } = CanvasImageInterpolation.Linear;
    public CanvasImageInterpolation Source2Interpolation { get; set; } = CanvasImageInterpolation.Linear;
    public CanvasImageInterpolation Source3Interpolation { get; set; } = CanvasImageInterpolation.Linear;
    public CanvasImageInterpolation Source4Interpolation { get; set; } = CanvasImageInterpolation.Linear;
    public CanvasImageInterpolation Source5Interpolation { get; set; } = CanvasImageInterpolation.Linear;
    public CanvasImageInterpolation Source6Interpolation { get; set; } = CanvasImageInterpolation.Linear;
    public CanvasImageInterpolation Source7Interpolation { get; set; } = CanvasImageInterpolation.Linear;
    public CanvasImageInterpolation Source8Interpolation { get; set; } = CanvasImageInterpolation.Linear;

    public SamplerCoordinateMapping Source1Mapping { get; set; } = SamplerCoordinateMapping.OneToOne;
    public SamplerCoordinateMapping Source2Mapping { get; set; } = SamplerCoordinateMapping.OneToOne;
    public SamplerCoordinateMapping Source3Mapping { get; set; } = SamplerCoordinateMapping.OneToOne;
    public SamplerCoordinateMapping Source4Mapping { get; set; } = SamplerCoordinateMapping.OneToOne;
    public SamplerCoordinateMapping Source5Mapping { get; set; } = SamplerCoordinateMapping.OneToOne;
    public SamplerCoordinateMapping Source6Mapping { get; set; } = SamplerCoordinateMapping.OneToOne;
    public SamplerCoordinateMapping Source7Mapping { get; set; } = SamplerCoordinateMapping.OneToOne;
    public SamplerCoordinateMapping Source8Mapping { get; set; } = SamplerCoordinateMapping.OneToOne;

    /// <summary>
    /// Portable cross-platform pixel shader kernel evaluated with normalized coordinates (u, v),
    /// primary sampled pixel, and <see cref="Properties"/> when executing outside native D2D.
    /// </summary>
    public Func<Vector2, Vector4, IDictionary<string, object>, Vector4>? PortablePixelKernel { get; set; }

    protected override Rect ComputeBounds(ICanvasResourceCreator resourceCreator)
    {
        Rect b = GetSourceBoundsOrEmpty(Source1, resourceCreator);
        return b.IsEmpty ? new Rect(0, 0, 256, 256) : b;
    }

    internal override EffectImageBuffer Evaluate(CanvasDevice device, float dpi, Rect? requestedBounds)
    {
        EffectImageBuffer? src1 = Source1 is not null ? ResolveSource(Source1, device, dpi, requestedBounds) : null;
        int w = src1?.Width ?? (requestedBounds is { Width: > 0 } rb ? Math.Max(1, (int)MathF.Ceiling((float)rb.Width)) : 256);
        int h = src1?.Height ?? (requestedBounds is { Height: > 0 } rb2 ? Math.Max(1, (int)MathF.Ceiling((float)rb2.Height)) : 256);
        var dst = new EffectImageBuffer(w, h, dpi);

        if (PortablePixelKernel is not null)
        {
            float invW = 1f / MathF.Max(1f, w);
            float invH = 1f / MathF.Max(1f, h);
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) * invH;
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) * invW;
                    Vector4 sample = src1 is not null ? src1.GetPixel(x, y) : Vector4.Zero;
                    dst.SetPixel(x, y, PortablePixelKernel(new Vector2(u, v), sample, Properties));
                }
            }
            return dst;
        }

        if (src1 is not null)
        {
            return src1.Clone();
        }
        return dst;
    }
}
