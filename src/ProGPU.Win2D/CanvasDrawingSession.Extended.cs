using System.Numerics;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Text;
using ProGPU.Vector;
using Color = Windows.UI.Color;
using Rect = ProGPU.Scene.Rect;
using NativeBrush = ProGPU.Vector.Brush;

namespace Microsoft.Graphics.Canvas;

public sealed partial class CanvasDrawingSession
{
    public void DrawLine(
        Vector2 point0,
        Vector2 point1,
        Color color,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawLine(point0.X, point0.Y, point1.X, point1.Y, color, strokeWidth, strokeStyle);

    public void DrawLine(
        Vector2 point0,
        Vector2 point1,
        ICanvasBrush brush,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawLine(point0.X, point0.Y, point1.X, point1.Y, brush, strokeWidth, strokeStyle);

    public void DrawLine(
        float x0,
        float y0,
        float x1,
        float y1,
        Color color,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle)
    {
        ValidateFinite(x0, y0, x1, y1);
        ArgumentNullException.ThrowIfNull(strokeStyle);
        if (ValidateStrokeWidthIsZero(strokeWidth)) return;
        _context.DrawLine(
            strokeStyle.GetOrCreatePen(GetBrush(color), strokeWidth),
            new Vector2(x0, y0),
            new Vector2(x1, y1),
            GetEffectiveTransform());
        _hasCommands = true;
    }

    public void DrawLine(
        float x0,
        float y0,
        float x1,
        float y1,
        ICanvasBrush brush,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle)
    {
        ValidateFinite(x0, y0, x1, y1);
        NativeBrush nativeBrush = GetBrush(brush);
        ArgumentNullException.ThrowIfNull(strokeStyle);
        if (ValidateStrokeWidthIsZero(strokeWidth)) return;
        _context.DrawLine(
            strokeStyle.GetOrCreatePen(nativeBrush, strokeWidth),
            new Vector2(x0, y0),
            new Vector2(x1, y1),
            GetEffectiveTransform());
        _hasCommands = true;
    }

    public void DrawRectangle(
        Windows.Foundation.Rect rectangle,
        Color color,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawRectangle(
            (float)rectangle.X, (float)rectangle.Y,
            (float)rectangle.Width, (float)rectangle.Height,
            color, strokeWidth, strokeStyle);

    public void DrawRectangle(
        Windows.Foundation.Rect rectangle,
        ICanvasBrush brush,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawRectangle(
            (float)rectangle.X, (float)rectangle.Y,
            (float)rectangle.Width, (float)rectangle.Height,
            brush, strokeWidth, strokeStyle);

    public void DrawRectangle(
        float x,
        float y,
        float width,
        float height,
        Color color,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle)
    {
        Rect rect = ValidateRect(x, y, width, height);
        ArgumentNullException.ThrowIfNull(strokeStyle);
        if (ValidateStrokeWidthIsZero(strokeWidth)) return;
        _context.DrawRectangle(
            null,
            strokeStyle.GetOrCreatePen(GetBrush(color), strokeWidth),
            rect,
            GetEffectiveTransform());
        _hasCommands = true;
    }

    public void DrawRectangle(
        float x,
        float y,
        float width,
        float height,
        ICanvasBrush brush,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle)
    {
        Rect rect = ValidateRect(x, y, width, height);
        NativeBrush nativeBrush = GetBrush(brush);
        ArgumentNullException.ThrowIfNull(strokeStyle);
        if (ValidateStrokeWidthIsZero(strokeWidth)) return;
        _context.DrawRectangle(
            null,
            strokeStyle.GetOrCreatePen(nativeBrush, strokeWidth),
            rect,
            GetEffectiveTransform());
        _hasCommands = true;
    }

    public void DrawRoundedRectangle(
        Windows.Foundation.Rect rectangle,
        float radiusX,
        float radiusY,
        Color color,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawRoundedRectangle(
            (float)rectangle.X, (float)rectangle.Y,
            (float)rectangle.Width, (float)rectangle.Height,
            radiusX, radiusY, color, strokeWidth, strokeStyle);

    public void DrawRoundedRectangle(
        Windows.Foundation.Rect rectangle,
        float radiusX,
        float radiusY,
        ICanvasBrush brush,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawRoundedRectangle(
            (float)rectangle.X, (float)rectangle.Y,
            (float)rectangle.Width, (float)rectangle.Height,
            radiusX, radiusY, brush, strokeWidth, strokeStyle);

    public void DrawRoundedRectangle(
        float x,
        float y,
        float width,
        float height,
        float radiusX,
        float radiusY,
        Color color,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle)
    {
        Rect rect = ValidateRect(x, y, width, height);
        ValidateRadii(radiusX, radiusY);
        ArgumentNullException.ThrowIfNull(strokeStyle);
        if (ValidateStrokeWidthIsZero(strokeWidth)) return;
        _context.DrawRoundedRectangle(
            null,
            strokeStyle.GetOrCreatePen(GetBrush(color), strokeWidth),
            rect,
            radiusX,
            radiusY,
            GetEffectiveTransform());
        _hasCommands = true;
    }

    public void DrawRoundedRectangle(
        float x,
        float y,
        float width,
        float height,
        float radiusX,
        float radiusY,
        ICanvasBrush brush,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle)
    {
        Rect rect = ValidateRect(x, y, width, height);
        ValidateRadii(radiusX, radiusY);
        NativeBrush nativeBrush = GetBrush(brush);
        ArgumentNullException.ThrowIfNull(strokeStyle);
        if (ValidateStrokeWidthIsZero(strokeWidth)) return;
        _context.DrawRoundedRectangle(
            null,
            strokeStyle.GetOrCreatePen(nativeBrush, strokeWidth),
            rect,
            radiusX,
            radiusY,
            GetEffectiveTransform());
        _hasCommands = true;
    }

    public void DrawEllipse(
        Vector2 centerPoint,
        float radiusX,
        float radiusY,
        Color color,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawEllipse(centerPoint.X, centerPoint.Y, radiusX, radiusY, color, strokeWidth, strokeStyle);

    public void DrawEllipse(
        Vector2 centerPoint,
        float radiusX,
        float radiusY,
        ICanvasBrush brush,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawEllipse(centerPoint.X, centerPoint.Y, radiusX, radiusY, brush, strokeWidth, strokeStyle);

    public void DrawEllipse(
        float x,
        float y,
        float radiusX,
        float radiusY,
        Color color,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle)
    {
        ValidateFinite(x, y);
        ValidateRadii(radiusX, radiusY);
        ArgumentNullException.ThrowIfNull(strokeStyle);
        if (ValidateStrokeWidthIsZero(strokeWidth)) return;
        _context.DrawEllipse(
            null,
            strokeStyle.GetOrCreatePen(GetBrush(color), strokeWidth),
            new Vector2(x, y),
            radiusX,
            radiusY,
            GetEffectiveTransform());
        _hasCommands = true;
    }

    public void DrawEllipse(
        float x,
        float y,
        float radiusX,
        float radiusY,
        ICanvasBrush brush,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle)
    {
        ValidateFinite(x, y);
        ValidateRadii(radiusX, radiusY);
        NativeBrush nativeBrush = GetBrush(brush);
        ArgumentNullException.ThrowIfNull(strokeStyle);
        if (ValidateStrokeWidthIsZero(strokeWidth)) return;
        _context.DrawEllipse(
            null,
            strokeStyle.GetOrCreatePen(nativeBrush, strokeWidth),
            new Vector2(x, y),
            radiusX,
            radiusY,
            GetEffectiveTransform());
        _hasCommands = true;
    }

    public void DrawCircle(
        Vector2 centerPoint,
        float radius,
        Color color,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawEllipse(centerPoint.X, centerPoint.Y, radius, radius, color, strokeWidth, strokeStyle);

    public void DrawCircle(
        Vector2 centerPoint,
        float radius,
        ICanvasBrush brush,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawEllipse(centerPoint.X, centerPoint.Y, radius, radius, brush, strokeWidth, strokeStyle);

    public void DrawCircle(
        float x,
        float y,
        float radius,
        Color color,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawEllipse(x, y, radius, radius, color, strokeWidth, strokeStyle);

    public void DrawCircle(
        float x,
        float y,
        float radius,
        ICanvasBrush brush,
        float strokeWidth,
        CanvasStrokeStyle strokeStyle) =>
        DrawEllipse(x, y, radius, radius, brush, strokeWidth, strokeStyle);

    public void DrawImage(
        ICanvasImage image,
        Windows.Foundation.Rect destinationRectangle)
    {
        if (image is CanvasBitmap bitmap)
        {
            DrawImage(bitmap, destinationRectangle);
            return;
        }
        ArgumentNullException.ThrowIfNull(image);
        if (image is CanvasCommandList)
        {
            Windows.Foundation.Rect bounds = image.GetBounds(this);
            if (bounds.IsEmpty || bounds.Width <= 0d || bounds.Height <= 0d)
            {
                return;
            }
            DrawImage(image, destinationRectangle, bounds, 1f, CanvasImageInterpolation.Linear);
            return;
        }

        CanvasBitmap rasterized = GetBitmap(image);
        DrawBitmap(
            rasterized,
            ValidateRect(
                (float)destinationRectangle.X,
                (float)destinationRectangle.Y,
                (float)destinationRectangle.Width,
                (float)destinationRectangle.Height),
            new Rect(0f, 0f, rasterized.Texture.Width, rasterized.Texture.Height),
            1f,
            CanvasImageInterpolation.Linear);
    }

    public void DrawImage(
        ICanvasImage image,
        Windows.Foundation.Rect destinationRectangle,
        Windows.Foundation.Rect sourceRectangle,
        float opacity,
        CanvasImageInterpolation interpolation,
        CanvasComposite composite)
    {
        if (!Enum.IsDefined(composite))
        {
            throw new ArgumentOutOfRangeException(nameof(composite));
        }
        if (composite == CanvasComposite.SourceOver)
        {
            DrawImage(image, destinationRectangle, sourceRectangle, opacity, interpolation);
            return;
        }

        _context.PushBlendMode(MapComposite(composite));
        try
        {
            DrawImage(image, destinationRectangle, sourceRectangle, opacity, interpolation);
        }
        finally
        {
            _context.PopBlendMode();
        }
    }

    public CanvasSpriteBatch CreateSpriteBatch() =>
        CreateSpriteBatch(CanvasSpriteSortMode.None, CanvasImageInterpolation.Linear, CanvasSpriteOptions.None);

    public CanvasSpriteBatch CreateSpriteBatch(CanvasSpriteSortMode sortMode) =>
        CreateSpriteBatch(sortMode, CanvasImageInterpolation.Linear, CanvasSpriteOptions.None);

    public CanvasSpriteBatch CreateSpriteBatch(
        CanvasSpriteSortMode sortMode,
        CanvasImageInterpolation interpolation) =>
        CreateSpriteBatch(sortMode, interpolation, CanvasSpriteOptions.None);

    public CanvasSpriteBatch CreateSpriteBatch(
        CanvasSpriteSortMode sortMode,
        CanvasImageInterpolation interpolation,
        CanvasSpriteOptions options)
    {
        ThrowIfDisposed();
        return new CanvasSpriteBatch(this, sortMode, interpolation, options);
    }

    public void DrawSvg(
        Microsoft.Graphics.Canvas.Svg.CanvasSvgDocument svgDocument,
        Windows.Foundation.Size viewportSize)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(svgDocument);
        if (!ReferenceEquals(svgDocument.Device, Device))
        {
            throw new ArgumentException(
                "CanvasSvgDocument must belong to the drawing-session device.",
                nameof(svgDocument));
        }
        if (viewportSize.Width <= 0d || viewportSize.Height <= 0d ||
            !double.IsFinite(viewportSize.Width) || !double.IsFinite(viewportSize.Height))
        {
            throw new ArgumentOutOfRangeException(nameof(viewportSize));
        }
        svgDocument.Render(this, viewportSize);
    }

    private void DrawRasterizedOrBitmap(
        ICanvasImage image,
        Rect destination,
        Windows.Foundation.Rect sourceRectangle,
        float opacity,
        CanvasImageInterpolation interpolation)
    {
        if (image is Microsoft.Graphics.Canvas.Effects.CanvasEffectBase effect)
        {
            ThrowIfDisposed();
            Microsoft.Graphics.Canvas.Effects.EffectImageBuffer buf =
                effect.EvaluateInternal(Device, Dpi, sourceRectangle);
            CanvasBitmap bmp = buf.ToCanvasBitmap(Device, effect.BufferPrecision);
            (_ephemeralResources ??= new List<IDisposable>()).Add(bmp);
            double localX = Math.Clamp(sourceRectangle.X - buf.OriginX, 0d, bmp.Size.Width);
            double localY = Math.Clamp(sourceRectangle.Y - buf.OriginY, 0d, bmp.Size.Height);
            double localW = Math.Clamp(sourceRectangle.Width, 0d, bmp.Size.Width - localX);
            double localH = Math.Clamp(sourceRectangle.Height, 0d, bmp.Size.Height - localY);
            if (localW <= 0d || localH <= 0d)
            {
                localX = 0d;
                localY = 0d;
                localW = bmp.Size.Width;
                localH = bmp.Size.Height;
            }
            Rect srcPixels = ValidateSourceRect(bmp, new Windows.Foundation.Rect(localX, localY, localW, localH));
            DrawBitmap(bmp, destination, srcPixels, opacity, interpolation);
            return;
        }

        CanvasBitmap bitmap = GetBitmap(image);
        DrawBitmap(
            bitmap,
            destination,
            ValidateSourceRect(bitmap, sourceRectangle),
            opacity,
            interpolation);
    }

    public void DrawText(
        string text,
        Vector2 point,
        Color color,
        CanvasTextFormat format) =>
        DrawText(text, point.X, point.Y, color, format);

    public void DrawText(
        string text,
        Vector2 point,
        ICanvasBrush brush,
        CanvasTextFormat format) =>
        DrawText(text, point.X, point.Y, brush, format);

    public void DrawText(
        string text,
        float x,
        float y,
        Color color,
        CanvasTextFormat format)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(format);
        ValidateFinite(x, y);
        using var layout = new CanvasTextLayout(this, text, format, 0f, 0f);
        DrawTextLayout(layout, x, y, color);
    }

    public void DrawText(
        string text,
        float x,
        float y,
        ICanvasBrush brush,
        CanvasTextFormat format)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(format);
        ValidateFinite(x, y);
        using var layout = new CanvasTextLayout(this, text, format, 0f, 0f);
        DrawTextLayout(layout, x, y, brush);
    }

    public void DrawText(
        string text,
        Windows.Foundation.Rect rectangle,
        Color color,
        CanvasTextFormat format) =>
        DrawText(
            text,
            (float)rectangle.X,
            (float)rectangle.Y,
            (float)rectangle.Width,
            (float)rectangle.Height,
            color,
            format);

    public void DrawText(
        string text,
        Windows.Foundation.Rect rectangle,
        ICanvasBrush brush,
        CanvasTextFormat format) =>
        DrawText(
            text,
            (float)rectangle.X,
            (float)rectangle.Y,
            (float)rectangle.Width,
            (float)rectangle.Height,
            brush,
            format);

    public void DrawText(
        string text,
        float x,
        float y,
        float width,
        float height,
        Color color,
        CanvasTextFormat format)
    {
        Rect rect = ValidateRect(x, y, width, height);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(format);
        using var layout = new CanvasTextLayout(this, text, format, rect.Width, rect.Height);
        DrawTextLayoutCore(layout, rect.X, rect.Y, GetBrush(color), rect);
    }

    public void DrawText(
        string text,
        float x,
        float y,
        float width,
        float height,
        ICanvasBrush brush,
        CanvasTextFormat format)
    {
        Rect rect = ValidateRect(x, y, width, height);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(format);
        NativeBrush nativeBrush = GetBrush(brush);
        using var layout = new CanvasTextLayout(this, text, format, rect.Width, rect.Height);
        DrawTextLayoutCore(layout, rect.X, rect.Y, nativeBrush, rect);
    }

    public void DrawTextLayout(
        CanvasTextLayout textLayout,
        Vector2 point,
        Color color) =>
        DrawTextLayout(textLayout, point.X, point.Y, color);

    public void DrawTextLayout(
        CanvasTextLayout textLayout,
        Vector2 point,
        ICanvasBrush brush) =>
        DrawTextLayout(textLayout, point.X, point.Y, brush);

    public void DrawTextLayout(
        CanvasTextLayout textLayout,
        float x,
        float y,
        Color color)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(textLayout);
        ValidateFinite(x, y);
        DrawTextLayoutCore(textLayout, x, y, GetBrush(color), clipRect: null);
    }

    public void DrawTextLayout(
        CanvasTextLayout textLayout,
        float x,
        float y,
        ICanvasBrush brush)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(textLayout);
        ValidateFinite(x, y);
        DrawTextLayoutCore(textLayout, x, y, GetBrush(brush), clipRect: null);
    }

    public void DrawGlyphRun(
        Vector2 point,
        CanvasFontFace fontFace,
        float fontSize,
        CanvasGlyph[] glyphs,
        bool isSideways,
        uint bidiLevel,
        Color color) =>
        DrawGlyphRun(
            point,
            fontFace,
            fontSize,
            glyphs,
            isSideways,
            bidiLevel,
            GetBrush(color),
            CanvasTextMeasuringMode.Natural);

    public void DrawGlyphRun(
        Vector2 point,
        CanvasFontFace fontFace,
        float fontSize,
        CanvasGlyph[] glyphs,
        bool isSideways,
        uint bidiLevel,
        ICanvasBrush brush) =>
        DrawGlyphRun(
            point,
            fontFace,
            fontSize,
            glyphs,
            isSideways,
            bidiLevel,
            GetBrush(brush),
            CanvasTextMeasuringMode.Natural);

    public void DrawGlyphRun(
        Vector2 point,
        CanvasFontFace fontFace,
        float fontSize,
        CanvasGlyph[] glyphs,
        bool isSideways,
        uint bidiLevel,
        ICanvasBrush brush,
        CanvasTextMeasuringMode measuringMode) =>
        DrawGlyphRun(
            point,
            fontFace,
            fontSize,
            glyphs,
            isSideways,
            bidiLevel,
            GetBrush(brush),
            measuringMode);

    public void DrawCachedGeometry(
        CanvasCachedGeometry cachedGeometry,
        Color color) =>
        DrawCachedGeometry(cachedGeometry, 0f, 0f, color);

    public void DrawCachedGeometry(
        CanvasCachedGeometry cachedGeometry,
        ICanvasBrush brush) =>
        DrawCachedGeometry(cachedGeometry, 0f, 0f, brush);

    public void DrawCachedGeometry(
        CanvasCachedGeometry cachedGeometry,
        Vector2 offset,
        Color color) =>
        DrawCachedGeometry(cachedGeometry, offset.X, offset.Y, color);

    public void DrawCachedGeometry(
        CanvasCachedGeometry cachedGeometry,
        Vector2 offset,
        ICanvasBrush brush) =>
        DrawCachedGeometry(cachedGeometry, offset.X, offset.Y, brush);

    public void DrawCachedGeometry(
        CanvasCachedGeometry cachedGeometry,
        float x,
        float y,
        Color color) =>
        DrawCachedGeometryCore(cachedGeometry, x, y, GetBrush(color));

    public void DrawCachedGeometry(
        CanvasCachedGeometry cachedGeometry,
        float x,
        float y,
        ICanvasBrush brush) =>
        DrawCachedGeometryCore(cachedGeometry, x, y, GetBrush(brush));

    public void DrawGradientMesh(CanvasGradientMesh gradientMesh) =>
        DrawGradientMesh(gradientMesh, 0f, 0f);

    public void DrawGradientMesh(CanvasGradientMesh gradientMesh, Vector2 offset) =>
        DrawGradientMesh(gradientMesh, offset.X, offset.Y);

    public void DrawGradientMesh(CanvasGradientMesh gradientMesh, float x, float y)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(gradientMesh);
        gradientMesh.ValidateDevice(Device);
        ValidateFinite(x, y);

        VertexMesh2D? mesh = gradientMesh.TessellateForGpu();
        if (mesh is null)
        {
            return;
        }
        Matrix4x4 transform = Matrix4x4.CreateTranslation(x, y, 0f) * GetEffectiveTransform();
        _context.DrawVertexMesh(
            GetBrush(Color.FromArgb(255, 255, 255, 255)),
            mesh,
            VertexColorBlendMode.Modulate,
            transform);
        _hasCommands = true;
    }

    public void FillOpacityMask(
        ICanvasImage opacityMask,
        ICanvasBrush brush)
    {
        ArgumentNullException.ThrowIfNull(opacityMask);
        Windows.Foundation.Rect bounds = opacityMask.GetBounds(this);
        if (bounds.IsEmpty)
        {
            return;
        }
        FillOpacityMask(opacityMask, brush, bounds, bounds);
    }

    public void FillOpacityMask(
        ICanvasImage opacityMask,
        ICanvasBrush brush,
        Windows.Foundation.Rect destinationRectangle)
    {
        ArgumentNullException.ThrowIfNull(opacityMask);
        Windows.Foundation.Rect source = opacityMask.GetBounds(this);
        if (source.IsEmpty)
        {
            return;
        }
        FillOpacityMask(opacityMask, brush, destinationRectangle, source);
    }

    public void FillOpacityMask(
        ICanvasImage opacityMask,
        ICanvasBrush brush,
        Windows.Foundation.Rect destinationRectangle,
        Windows.Foundation.Rect sourceRectangle)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(opacityMask);
        NativeBrush nativeBrush = GetBrush(brush);
        Rect dest = ValidateRect(
            (float)destinationRectangle.X,
            (float)destinationRectangle.Y,
            (float)destinationRectangle.Width,
            (float)destinationRectangle.Height);
        using var maskBrush = new CanvasImageBrush(Device, opacityMask)
        {
            SourceRectangle = sourceRectangle
        };
        NativeBrush nativeMask = ((ICanvasBrushInternal)maskBrush).GetNativeBrush(Device, _context);
        _context.PushOpacityMask(nativeMask, dest);
        try
        {
            _context.DrawRectangle(nativeBrush, null, dest, GetEffectiveTransform());
        }
        finally
        {
            _context.PopOpacityMask();
        }
        _hasCommands = true;
    }

    public CanvasActiveLayer CreateLayer(ICanvasBrush opacityBrush) =>
        BeginLayer(1f, null, null, Matrix3x2.Identity, opacityBrush, CanvasLayerOptions.None);

    public CanvasActiveLayer CreateLayer(
        ICanvasBrush opacityBrush,
        Windows.Foundation.Rect clipRectangle) =>
        BeginLayer(
            1f,
            ValidateRect(
                (float)clipRectangle.X,
                (float)clipRectangle.Y,
                (float)clipRectangle.Width,
                (float)clipRectangle.Height),
            null,
            Matrix3x2.Identity,
            opacityBrush,
            CanvasLayerOptions.None);

    public CanvasActiveLayer CreateLayer(
        ICanvasBrush opacityBrush,
        CanvasGeometry clipGeometry) =>
        BeginLayer(1f, null, clipGeometry, Matrix3x2.Identity, opacityBrush, CanvasLayerOptions.None);

    public CanvasActiveLayer CreateLayer(
        float opacity,
        Windows.Foundation.Rect clipRectangle,
        CanvasGeometry? clipGeometry,
        Matrix3x2 geometryTransform,
        CanvasLayerOptions options) =>
        BeginLayer(
            opacity,
            ValidateRect(
                (float)clipRectangle.X,
                (float)clipRectangle.Y,
                (float)clipRectangle.Width,
                (float)clipRectangle.Height),
            clipGeometry,
            geometryTransform,
            null,
            options);

    public CanvasActiveLayer CreateLayer(
        ICanvasBrush opacityBrush,
        Windows.Foundation.Rect clipRectangle,
        CanvasGeometry? clipGeometry,
        Matrix3x2 geometryTransform,
        CanvasLayerOptions options) =>
        BeginLayer(
            1f,
            ValidateRect(
                (float)clipRectangle.X,
                (float)clipRectangle.Y,
                (float)clipRectangle.Width,
                (float)clipRectangle.Height),
            clipGeometry,
            geometryTransform,
            opacityBrush,
            options);

    private void DrawTextLayoutCore(
        CanvasTextLayout layout,
        float x,
        float y,
        NativeBrush defaultBrush,
        Rect? clipRect)
    {
        bool clip = clipRect.HasValue &&
            (layout.FormatInternal.Options & CanvasDrawTextOptions.Clip) != 0;
        Matrix4x4 baseTransform = GetEffectiveTransform();
        if (clip && clipRect is Rect cr)
        {
            _context.PushClip(cr, baseTransform);
        }

        try
        {
            IReadOnlyList<CanvasTextLayout.LaidOutLine> lines = layout.GetLinesInternal();
            for (int li = 0; li < lines.Count; li++)
            {
                CanvasTextLayout.LaidOutLine line = lines[li];
                for (int ri = 0; ri < line.Runs.Count; ri++)
                {
                    CanvasTextLayout.LaidOutRun run = line.Runs[ri];
                    if (run.InlineObject is not null || string.IsNullOrEmpty(run.Text))
                    {
                        continue;
                    }

                    NativeBrush runBrush = ResolveRunBrush(run.Brush, defaultBrush);
                    _context.DrawText(
                        run.Text,
                        run.Font,
                        run.FontSize,
                        runBrush,
                        new Vector2(x + run.X, y + run.Y),
                        baseTransform);

                    if (run.Underline && run.Width > 0f)
                    {
                        float thickness = MathF.Max(1f, run.FontSize * 0.06f);
                        float uy = y + run.BaselineY + thickness * 1.2f;
                        _context.DrawRectangle(
                            runBrush,
                            null,
                            new Rect(x + run.X, uy, run.Width, thickness),
                            baseTransform);
                    }
                    if (run.Strikethrough && run.Width > 0f)
                    {
                        float thickness = MathF.Max(1f, run.FontSize * 0.06f);
                        float sy = y + run.BaselineY - run.FontSize * 0.3f;
                        _context.DrawRectangle(
                            runBrush,
                            null,
                            new Rect(x + run.X, sy, run.Width, thickness),
                            baseTransform);
                    }
                    _hasCommands = true;
                }
            }
        }
        finally
        {
            if (clip)
            {
                _context.PopClip();
            }
        }
    }

    private void DrawGlyphRun(
        Vector2 point,
        CanvasFontFace fontFace,
        float fontSize,
        CanvasGlyph[] glyphs,
        bool isSideways,
        uint bidiLevel,
        NativeBrush brush,
        CanvasTextMeasuringMode measuringMode)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(fontFace);
        ArgumentNullException.ThrowIfNull(glyphs);
        ValidateFinite(point.X, point.Y);
        if (!float.IsFinite(fontSize) || fontSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        }
        _ = isSideways;
        _ = bidiLevel;
        _ = measuringMode;
        if (glyphs.Length == 0)
        {
            return;
        }

        PathGeometry path = CanvasGeometryMath.CreateGlyphRunPath(
            fontFace,
            fontSize,
            point,
            glyphs);
        if (path.Figures.Count > 0)
        {
            _context.DrawPath(brush, null, path, GetEffectiveTransform());
            _hasCommands = true;
        }
    }

    private void DrawCachedGeometryCore(
        CanvasCachedGeometry cachedGeometry,
        float x,
        float y,
        NativeBrush brush)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(cachedGeometry);
        cachedGeometry.ValidateDevice(Device);
        ValidateFinite(x, y);
        Matrix4x4 transform = Matrix4x4.CreateTranslation(x, y, 0f) * GetEffectiveTransform();
        if (cachedGeometry.IsStroke)
        {
            if (cachedGeometry.StrokeWidth == 0f) return;
            Pen pen = cachedGeometry.StrokeStyle is not null
                ? cachedGeometry.StrokeStyle.GetOrCreatePen(brush, cachedGeometry.StrokeWidth)
                : GetPen(brush, cachedGeometry.StrokeWidth);
            _context.DrawPath(null, pen, cachedGeometry.Path, transform);
        }
        else
        {
            _context.DrawPath(brush, null, cachedGeometry.Path, transform);
        }
        _hasCommands = true;
    }

    private NativeBrush ResolveRunBrush(object? overrideBrush, NativeBrush fallback)
    {
        if (overrideBrush is ICanvasBrush cb)
        {
            return GetBrush(cb);
        }
        if (overrideBrush is Color c)
        {
            return GetBrush(c);
        }
        return fallback;
    }

    private bool ValidateStrokeWidthIsZero(float strokeWidth)
    {
        ThrowIfDisposed();
        if (!float.IsFinite(strokeWidth) || strokeWidth < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(strokeWidth));
        }
        return strokeWidth == 0f;
    }

    private Matrix4x4 GetEffectiveTransform()
    {
        if (_units == CanvasUnits.Pixels && Dpi != CanvasContract.DefaultDpi)
        {
            float scale = CanvasContract.DefaultDpi / Dpi;
            return ToMatrix4x4(_transform * Matrix3x2.CreateScale(scale));
        }
        return ToMatrix4x4(_transform);
    }

    private static GpuBlendMode MapBlend(CanvasBlend blend) => blend switch
    {
        CanvasBlend.SourceOver => GpuBlendMode.SrcOver,
        CanvasBlend.Copy => GpuBlendMode.Src,
        CanvasBlend.Min => GpuBlendMode.Darken,
        CanvasBlend.Add => GpuBlendMode.Plus,
        _ => GpuBlendMode.SrcOver
    };

    private static GpuBlendMode MapComposite(CanvasComposite composite) => composite switch
    {
        CanvasComposite.SourceOver => GpuBlendMode.SrcOver,
        CanvasComposite.DestinationOver => GpuBlendMode.DstOver,
        CanvasComposite.SourceIn => GpuBlendMode.SrcIn,
        CanvasComposite.DestinationIn => GpuBlendMode.DstIn,
        CanvasComposite.SourceOut => GpuBlendMode.SrcOut,
        CanvasComposite.DestinationOut => GpuBlendMode.DstOut,
        CanvasComposite.SourceAtop => GpuBlendMode.SrcAtop,
        CanvasComposite.DestinationAtop => GpuBlendMode.DstAtop,
        CanvasComposite.Xor => GpuBlendMode.Xor,
        CanvasComposite.Add => GpuBlendMode.Plus,
        CanvasComposite.Copy or CanvasComposite.BoundedCopy => GpuBlendMode.Src,
        CanvasComposite.MaskInvert => GpuBlendMode.DstOut,
        _ => GpuBlendMode.SrcOver
    };
}
