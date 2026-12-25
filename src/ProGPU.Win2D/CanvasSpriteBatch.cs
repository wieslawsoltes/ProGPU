using System.Numerics;
using Microsoft.Graphics.Canvas.Effects;
using Windows.Foundation;

namespace Microsoft.Graphics.Canvas;

public enum CanvasSpriteFlip
{
    None = 0,
    Horizontal = 1,
    Vertical = 2,
    Both = 3
}

[Flags]
public enum CanvasSpriteOptions
{
    None = 0,
    ClampToSourceRect = 1
}

public enum CanvasSpriteSortMode
{
    None = 0,
    Bitmap = 1
}

/// <summary>
/// Cross-platform Win2D sprite batch supporting texture-sorted submission,
/// sprite sheets, per-sprite tint, flip, origin, rotation, scale, and arbitrary 2D transforms.
/// </summary>
public sealed class CanvasSpriteBatch : IDisposable
{
    private readonly CanvasDrawingSession _session;
    private readonly CanvasSpriteSortMode _sortMode;
    private readonly CanvasImageInterpolation _interpolation;
    private readonly CanvasSpriteOptions _options;
    private readonly List<SpriteEntry> _entries = new();
    private bool _isDisposed;

    private readonly record struct SpriteEntry(
        int Order,
        CanvasBitmap Bitmap,
        Matrix3x2 Transform,
        Rect DestRect,
        Rect SourceRect,
        Vector4 Tint,
        CanvasSpriteFlip Flip);

    internal CanvasSpriteBatch(
        CanvasDrawingSession session,
        CanvasSpriteSortMode sortMode,
        CanvasImageInterpolation interpolation,
        CanvasSpriteOptions options)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!Enum.IsDefined(sortMode))
        {
            throw new ArgumentOutOfRangeException(nameof(sortMode));
        }
        if (!Enum.IsDefined(interpolation))
        {
            throw new ArgumentOutOfRangeException(nameof(interpolation));
        }
        _session = session;
        _sortMode = sortMode;
        _interpolation = interpolation;
        _options = options;
    }

    public bool IsDisposed => _isDisposed;

    public static bool IsSupported(CanvasDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (device.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(device));
        }
        return true;
    }

    public void Draw(CanvasBitmap bitmap, Vector2 offset) =>
        Draw(bitmap, offset, Vector4.One, Vector2.Zero, 0f, Vector2.One, CanvasSpriteFlip.None);

    public void Draw(CanvasBitmap bitmap, Vector2 offset, Vector4 tint) =>
        Draw(bitmap, offset, tint, Vector2.Zero, 0f, Vector2.One, CanvasSpriteFlip.None);

    public void Draw(
        CanvasBitmap bitmap,
        Vector2 offset,
        Vector4 tint,
        Vector2 origin,
        float rotation,
        Vector2 scale,
        CanvasSpriteFlip flip)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        DrawFromSpriteSheet(bitmap, offset, bitmap.Bounds, tint, origin, rotation, scale, flip);
    }

    public void Draw(CanvasBitmap bitmap, Rect destinationRectangle) =>
        Draw(bitmap, destinationRectangle, Vector4.One);

    public void Draw(CanvasBitmap bitmap, Rect destinationRectangle, Vector4 tint)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        DrawFromSpriteSheet(bitmap, destinationRectangle, bitmap.Bounds, tint, CanvasSpriteFlip.None);
    }

    public void Draw(CanvasBitmap bitmap, Matrix3x2 transform) =>
        Draw(bitmap, transform, Vector4.One, CanvasSpriteFlip.None);

    public void Draw(
        CanvasBitmap bitmap,
        Matrix3x2 transform,
        Vector4 tint,
        CanvasSpriteFlip flip)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        DrawFromSpriteSheet(bitmap, transform, bitmap.Bounds, tint, flip);
    }

    public void DrawFromSpriteSheet(
        CanvasBitmap bitmap,
        Vector2 offset,
        Rect sourceRectangle) =>
        DrawFromSpriteSheet(
            bitmap, offset, sourceRectangle, Vector4.One, Vector2.Zero, 0f, Vector2.One, CanvasSpriteFlip.None);

    public void DrawFromSpriteSheet(
        CanvasBitmap bitmap,
        Vector2 offset,
        Rect sourceRectangle,
        Vector4 tint) =>
        DrawFromSpriteSheet(
            bitmap, offset, sourceRectangle, tint, Vector2.Zero, 0f, Vector2.One, CanvasSpriteFlip.None);

    public void DrawFromSpriteSheet(
        CanvasBitmap bitmap,
        Vector2 offset,
        Rect sourceRectangle,
        Vector4 tint,
        Vector2 origin,
        float rotation,
        Vector2 scale,
        CanvasSpriteFlip flip)
    {
        ThrowIfDisposed();
        ValidateSpriteArgs(bitmap, tint, flip);
        if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y) ||
            !float.IsFinite(origin.X) || !float.IsFinite(origin.Y) ||
            !float.IsFinite(rotation) || !float.IsFinite(scale.X) || !float.IsFinite(scale.Y))
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        Matrix3x2 transform =
            Matrix3x2.CreateTranslation(-origin) *
            Matrix3x2.CreateScale(scale) *
            Matrix3x2.CreateRotation(rotation) *
            Matrix3x2.CreateTranslation(offset);

        Rect dest = new(0d, 0d, sourceRectangle.Width, sourceRectangle.Height);
        Enqueue(bitmap, transform, dest, sourceRectangle, tint, flip);
    }

    public void DrawFromSpriteSheet(
        CanvasBitmap bitmap,
        Rect destinationRectangle,
        Rect sourceRectangle) =>
        DrawFromSpriteSheet(bitmap, destinationRectangle, sourceRectangle, Vector4.One, CanvasSpriteFlip.None);

    public void DrawFromSpriteSheet(
        CanvasBitmap bitmap,
        Rect destinationRectangle,
        Rect sourceRectangle,
        Vector4 tint) =>
        DrawFromSpriteSheet(bitmap, destinationRectangle, sourceRectangle, tint, CanvasSpriteFlip.None);

    public void DrawFromSpriteSheet(
        CanvasBitmap bitmap,
        Rect destinationRectangle,
        Rect sourceRectangle,
        Vector4 tint,
        CanvasSpriteFlip flip)
    {
        ThrowIfDisposed();
        ValidateSpriteArgs(bitmap, tint, flip);
        Enqueue(bitmap, Matrix3x2.Identity, destinationRectangle, sourceRectangle, tint, flip);
    }

    public void DrawFromSpriteSheet(
        CanvasBitmap bitmap,
        Matrix3x2 transform,
        Rect sourceRectangle,
        Vector4 tint,
        CanvasSpriteFlip flip)
    {
        ThrowIfDisposed();
        ValidateSpriteArgs(bitmap, tint, flip);
        if (!CanvasContract.IsFinite(transform))
        {
            throw new ArgumentOutOfRangeException(nameof(transform));
        }
        Rect dest = new(0d, 0d, sourceRectangle.Width, sourceRectangle.Height);
        Enqueue(bitmap, transform, dest, sourceRectangle, tint, flip);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        Flush();
    }

    private void Enqueue(
        CanvasBitmap bitmap,
        Matrix3x2 transform,
        Rect destRect,
        Rect sourceRect,
        Vector4 tint,
        CanvasSpriteFlip flip)
    {
        if ((_options & CanvasSpriteOptions.ClampToSourceRect) != 0)
        {
            Rect clamped = sourceRect;
            clamped.Intersect(bitmap.Bounds);
            sourceRect = clamped;
        }
        if (sourceRect.IsEmpty || sourceRect.Width <= 0d || sourceRect.Height <= 0d ||
            destRect.IsEmpty || destRect.Width <= 0d || destRect.Height <= 0d)
        {
            return;
        }

        _entries.Add(new SpriteEntry(
            _entries.Count,
            bitmap,
            transform,
            destRect,
            sourceRect,
            tint,
            flip));
    }

    private void Flush()
    {
        if (_entries.Count == 0)
        {
            return;
        }

        if (_sortMode == CanvasSpriteSortMode.Bitmap && _entries.Count > 1)
        {
            var bitmapOrder = new Dictionary<CanvasBitmap, int>();
            int nextGroup = 0;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (!bitmapOrder.ContainsKey(_entries[i].Bitmap))
                {
                    bitmapOrder[_entries[i].Bitmap] = nextGroup++;
                }
            }
            _entries.Sort((a, b) =>
            {
                int cmp = bitmapOrder[a.Bitmap].CompareTo(bitmapOrder[b.Bitmap]);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            });
        }

        Matrix3x2 savedTransform = _session.Transform;
        try
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                SpriteEntry entry = _entries[i];
                Matrix3x2 flipMatrix = BuildFlipMatrix(entry.DestRect, entry.Flip);
                _session.Transform = flipMatrix * entry.Transform * savedTransform;

                bool needsRgbTint =
                    MathF.Abs(entry.Tint.X - 1f) > 1e-4f ||
                    MathF.Abs(entry.Tint.Y - 1f) > 1e-4f ||
                    MathF.Abs(entry.Tint.Z - 1f) > 1e-4f;

                if (needsRgbTint)
                {
                    using var tintEffect = new TintEffect
                    {
                        Source = entry.Bitmap,
                        ColorHdr = entry.Tint
                    };
                    _session.DrawImage(
                        tintEffect,
                        entry.DestRect,
                        entry.SourceRect,
                        1f,
                        _interpolation);
                }
                else
                {
                    float alpha = Math.Clamp(entry.Tint.W, 0f, 1f);
                    _session.DrawImage(
                        entry.Bitmap,
                        entry.DestRect,
                        entry.SourceRect,
                        alpha,
                        _interpolation);
                }
            }
        }
        finally
        {
            _session.Transform = savedTransform;
            _entries.Clear();
        }
    }

    private static Matrix3x2 BuildFlipMatrix(Rect dest, CanvasSpriteFlip flip)
    {
        if (flip == CanvasSpriteFlip.None)
        {
            return Matrix3x2.Identity;
        }
        float cx = (float)(dest.X + dest.Width * 0.5d);
        float cy = (float)(dest.Y + dest.Height * 0.5d);
        float sx = (flip == CanvasSpriteFlip.Horizontal || flip == CanvasSpriteFlip.Both) ? -1f : 1f;
        float sy = (flip == CanvasSpriteFlip.Vertical || flip == CanvasSpriteFlip.Both) ? -1f : 1f;
        return Matrix3x2.CreateScale(sx, sy, new Vector2(cx, cy));
    }

    private static void ValidateSpriteArgs(CanvasBitmap bitmap, Vector4 tint, CanvasSpriteFlip flip)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (!Enum.IsDefined(flip))
        {
            throw new ArgumentOutOfRangeException(nameof(flip));
        }
        if (!float.IsFinite(tint.X) || !float.IsFinite(tint.Y) ||
            !float.IsFinite(tint.Z) || !float.IsFinite(tint.W))
        {
            throw new ArgumentOutOfRangeException(nameof(tint));
        }
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasSpriteBatch));
        }
    }
}
