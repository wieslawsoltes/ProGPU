using ProGPU.Vector;

namespace Microsoft.Graphics.Canvas.Geometry;

/// <summary>
/// Pre-tessellated cached fill or stroke geometry for repeated Win2D rendering.
/// </summary>
public sealed class CanvasCachedGeometry : IDisposable
{
    private readonly PathGeometry _path;
    private readonly CanvasStrokeStyle? _strokeStyle;
    private readonly float _strokeWidth;
    private readonly bool _isStroke;
    private bool _isDisposed;

    private CanvasCachedGeometry(
        CanvasDevice device,
        PathGeometry path,
        bool isStroke,
        float strokeWidth,
        CanvasStrokeStyle? strokeStyle)
    {
        Device = device;
        _path = path;
        _isStroke = isStroke;
        _strokeWidth = strokeWidth;
        _strokeStyle = strokeStyle;
    }

    public CanvasDevice Device { get; }

    internal PathGeometry Path
    {
        get { ThrowIfDisposed(); return _path; }
    }

    internal bool IsStroke
    {
        get { ThrowIfDisposed(); return _isStroke; }
    }

    internal float StrokeWidth
    {
        get { ThrowIfDisposed(); return _strokeWidth; }
    }

    internal CanvasStrokeStyle? StrokeStyle
    {
        get { ThrowIfDisposed(); return _strokeStyle; }
    }

    public static CanvasCachedGeometry CreateFill(CanvasGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return new CanvasCachedGeometry(
            geometry.Device,
            CanvasGeometry.ClonePath(geometry.Path),
            isStroke: false,
            strokeWidth: 0f,
            strokeStyle: null);
    }

    public static CanvasCachedGeometry CreateStroke(
        CanvasGeometry geometry,
        float strokeWidth) =>
        CreateStroke(geometry, strokeWidth, null, CanvasGeometry.DefaultFlatteningTolerance);

    public static CanvasCachedGeometry CreateStroke(
        CanvasGeometry geometry,
        float strokeWidth,
        CanvasStrokeStyle? strokeStyle) =>
        CreateStroke(geometry, strokeWidth, strokeStyle, CanvasGeometry.DefaultFlatteningTolerance);

    public static CanvasCachedGeometry CreateStroke(
        CanvasGeometry geometry,
        float strokeWidth,
        CanvasStrokeStyle? strokeStyle,
        float flatteningTolerance)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        if (!float.IsFinite(strokeWidth) || strokeWidth < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(strokeWidth));
        }
        if (!float.IsFinite(flatteningTolerance) || flatteningTolerance <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(flatteningTolerance));
        }
        return new CanvasCachedGeometry(
            geometry.Device,
            CanvasGeometry.ClonePath(geometry.Path),
            isStroke: true,
            strokeWidth: strokeWidth,
            strokeStyle: strokeStyle);
    }

    internal void ValidateDevice(CanvasDevice requiredDevice)
    {
        ThrowIfDisposed();
        if (!ReferenceEquals(Device, requiredDevice))
        {
            throw new ArgumentException(
                "CanvasCachedGeometry must belong to the drawing-session device.");
        }
    }

    public void Dispose()
    {
        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasCachedGeometry));
        }
    }
}
