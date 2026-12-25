using System.Numerics;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Color = Windows.UI.Color;

namespace Microsoft.Graphics.Canvas;

/// <summary>
/// Cross-platform Win2D swap chain backed by GPU-resident front/back render targets,
/// enabling uniform presentation, resize, DPI scaling, rotation, and headless validation.
/// </summary>
public sealed class CanvasSwapChain :
    ICanvasResourceCreatorWithDpi,
    IDisposable
{
    private CanvasRenderTarget _backBuffer;
    private CanvasRenderTarget? _frontBuffer;
    private Matrix3x2 _transformMatrix = Matrix3x2.Identity;
    private CanvasSwapChainRotation _rotation = CanvasSwapChainRotation.None;
    private Size _sourceSize;
    private int _bufferCount;
    private ulong _presentCount;
    private bool _isDisposed;

    public CanvasSwapChain(
        ICanvasResourceCreatorWithDpi resourceCreator,
        Size size)
        : this(
            resourceCreator,
            (float)size.Width,
            (float)size.Height,
            resourceCreator?.Dpi ?? throw new ArgumentNullException(nameof(resourceCreator)),
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            CanvasAlphaMode.Premultiplied)
    {
    }

    public CanvasSwapChain(
        ICanvasResourceCreator resourceCreator,
        float width,
        float height,
        float dpi)
        : this(
            resourceCreator,
            width,
            height,
            dpi,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            CanvasAlphaMode.Premultiplied)
    {
    }

    public CanvasSwapChain(
        ICanvasResourceCreator resourceCreator,
        float width,
        float height,
        float dpi,
        DirectXPixelFormat format,
        int bufferCount,
        CanvasAlphaMode alphaMode)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        if (bufferCount < 1 || bufferCount > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(bufferCount));
        }

        Device = resourceCreator.Device ??
            throw new ArgumentException("Resource creator did not provide a CanvasDevice.", nameof(resourceCreator));
        _bufferCount = bufferCount;
        _backBuffer = new CanvasRenderTarget(Device, width, height, dpi, format, alphaMode);
        _sourceSize = _backBuffer.Size;
    }

    public CanvasDevice Device { get; }

    public float Dpi { get { ThrowIfDisposed(); return _backBuffer.Dpi; } }

    public Size Size { get { ThrowIfDisposed(); return _backBuffer.Size; } }

    public BitmapSize SizeInPixels { get { ThrowIfDisposed(); return _backBuffer.SizeInPixels; } }

    public DirectXPixelFormat Format { get { ThrowIfDisposed(); return _backBuffer.Format; } }

    public CanvasAlphaMode AlphaMode { get { ThrowIfDisposed(); return _backBuffer.AlphaMode; } }

    public int BufferCount { get { ThrowIfDisposed(); return _bufferCount; } }

    public ulong PresentCount => _presentCount;

    public bool IsDisposed => _isDisposed;

    public CanvasSwapChainRotation Rotation
    {
        get { ThrowIfDisposed(); return _rotation; }
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _rotation = value;
        }
    }

    public Size SourceSize
    {
        get { ThrowIfDisposed(); return _sourceSize; }
        set
        {
            ThrowIfDisposed();
            if (value.Width <= 0d || value.Height <= 0d ||
                !double.IsFinite(value.Width) || !double.IsFinite(value.Height))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _sourceSize = value;
        }
    }

    public Matrix3x2 TransformMatrix
    {
        get { ThrowIfDisposed(); return _transformMatrix; }
        set
        {
            ThrowIfDisposed();
            if (!CanvasContract.IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _transformMatrix = value;
        }
    }

    /// <summary>Current presented front buffer (or back buffer before first present).</summary>
    public CanvasBitmap CurrentPresentedBitmap
    {
        get { ThrowIfDisposed(); return _frontBuffer ?? _backBuffer; }
    }

    public float ConvertPixelsToDips(int pixels)
    {
        ThrowIfDisposed();
        return _backBuffer.ConvertPixelsToDips(pixels);
    }

    public int ConvertDipsToPixels(float dips, CanvasDpiRounding dpiRounding)
    {
        ThrowIfDisposed();
        return _backBuffer.ConvertDipsToPixels(dips, dpiRounding);
    }

    public CanvasDrawingSession CreateDrawingSession(Color clearColor)
    {
        ThrowIfDisposed();
        CanvasDrawingSession session = _backBuffer.CreateDrawingSession();
        session.Clear(clearColor);
        return session;
    }

    public CanvasDrawingSession CreateDrawingSession(Vector4 clearColorHdr)
    {
        ThrowIfDisposed();
        CanvasDrawingSession session = _backBuffer.CreateDrawingSession();
        session.Clear(clearColorHdr);
        return session;
    }

    public void Present() => Present(1);

    public void Present(int syncInterval)
    {
        ThrowIfDisposed();
        if (syncInterval < 0 || syncInterval > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(syncInterval));
        }

        Device.Context.WaitIdle();
        if (_bufferCount >= 2)
        {
            if (_frontBuffer is null ||
                _frontBuffer.SizeInPixels.Width != _backBuffer.SizeInPixels.Width ||
                _frontBuffer.SizeInPixels.Height != _backBuffer.SizeInPixels.Height ||
                _frontBuffer.Format != _backBuffer.Format ||
                _frontBuffer.AlphaMode != _backBuffer.AlphaMode)
            {
                _frontBuffer?.Dispose();
                _frontBuffer = new CanvasRenderTarget(
                    Device,
                    (float)_backBuffer.Size.Width,
                    (float)_backBuffer.Size.Height,
                    _backBuffer.Dpi,
                    _backBuffer.Format,
                    _backBuffer.AlphaMode);
            }
            _frontBuffer.CopyPixelsFromBitmap(_backBuffer);
        }
        _presentCount++;
    }

    public void ResizeBuffers(float newWidth, float newHeight) =>
        ResizeBuffers(newWidth, newHeight, Dpi, Format, _bufferCount);

    public void ResizeBuffers(Size newSize) =>
        ResizeBuffers((float)newSize.Width, (float)newSize.Height, Dpi, Format, _bufferCount);

    public void ResizeBuffers(float newWidth, float newHeight, float newDpi) =>
        ResizeBuffers(newWidth, newHeight, newDpi, Format, _bufferCount);

    public void ResizeBuffers(
        float newWidth,
        float newHeight,
        float newDpi,
        DirectXPixelFormat newFormat,
        int bufferCount)
    {
        ThrowIfDisposed();
        if (bufferCount < 1 || bufferCount > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(bufferCount));
        }

        CanvasAlphaMode alphaMode = _backBuffer.AlphaMode;
        var nextBack = new CanvasRenderTarget(Device, newWidth, newHeight, newDpi, newFormat, alphaMode);
        _backBuffer.Dispose();
        _backBuffer = nextBack;
        _frontBuffer?.Dispose();
        _frontBuffer = null;
        _bufferCount = bufferCount;
        _sourceSize = _backBuffer.Size;
    }

    public void WaitForVerticalBlank()
    {
        ThrowIfDisposed();
        Device.Context.WaitIdle();
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _frontBuffer?.Dispose();
        _frontBuffer = null;
        _backBuffer.Dispose();
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasSwapChain));
        }
    }
}
