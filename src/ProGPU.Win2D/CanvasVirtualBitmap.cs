using System.IO;
using System.Numerics;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Microsoft.Graphics.Canvas;

public enum CanvasVirtualBitmapOptions
{
    None = 0,
    CacheOnDemand = 1,
    ReleaseSource = 2
}

/// <summary>
/// Cross-platform Win2D virtual bitmap supporting large or deferred-upload images
/// with optional on-demand GPU caching.
/// </summary>
public sealed class CanvasVirtualBitmap :
    ICanvasImage,
    ICanvasImageRasterizer,
    IDisposable
{
    private readonly byte[]? _bgraPixels;
    private readonly int _widthInPixels;
    private readonly int _heightInPixels;
    private readonly float _dpi;
    private CanvasBitmap? _cachedBitmap;
    private bool _isDisposed;

    private CanvasVirtualBitmap(
        CanvasDevice device,
        byte[]? bgraPixels,
        CanvasBitmap? immediateBitmap,
        int widthInPixels,
        int heightInPixels,
        float dpi,
        CanvasAlphaMode alphaMode,
        CanvasVirtualBitmapOptions options)
    {
        Device = device;
        _bgraPixels = bgraPixels;
        _cachedBitmap = immediateBitmap;
        _widthInPixels = widthInPixels;
        _heightInPixels = heightInPixels;
        _dpi = dpi;
        AlphaMode = alphaMode;
        IsCachedOnDemand = options == CanvasVirtualBitmapOptions.CacheOnDemand;
        Size = new Size(
            widthInPixels * CanvasContract.DefaultDpi / dpi,
            heightInPixels * CanvasContract.DefaultDpi / dpi);
    }

    public CanvasDevice Device { get; }

    public Size Size { get; }

    public Rect Bounds => new(0d, 0d, Size.Width, Size.Height);

    public BitmapSize SizeInPixels => new()
    {
        Width = (uint)_widthInPixels,
        Height = (uint)_heightInPixels
    };

    public float Dpi => _dpi;

    public CanvasAlphaMode AlphaMode { get; }

    public bool IsCachedOnDemand { get; }

    public bool IsDisposed => _isDisposed;

    public Rect GetBounds(ICanvasResourceCreator resourceCreator) =>
        GetBounds(resourceCreator, Matrix3x2.Identity);

    public Rect GetBounds(ICanvasResourceCreator resourceCreator, Matrix3x2 transform)
    {
        ThrowIfDisposed();
        CanvasContract.ValidateImageResourceCreator(resourceCreator, Device);
        return CanvasContract.TransformBounds(Bounds, transform);
    }

    public static Task<CanvasVirtualBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        string fileName) =>
        LoadAsync(resourceCreator, fileName, CanvasVirtualBitmapOptions.None, CanvasAlphaMode.Premultiplied);

    public static Task<CanvasVirtualBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        string fileName,
        CanvasVirtualBitmapOptions options) =>
        LoadAsync(resourceCreator, fileName, options, CanvasAlphaMode.Premultiplied);

    public static Task<CanvasVirtualBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        string fileName,
        CanvasVirtualBitmapOptions options,
        CanvasAlphaMode alphaMode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        byte[] data = File.ReadAllBytes(fileName);
        return Task.FromResult(CreateFromEncodedBytes(resourceCreator, data, options, alphaMode));
    }

    public static Task<CanvasVirtualBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        Uri uri,
        CanvasVirtualBitmapOptions options = CanvasVirtualBitmapOptions.None,
        CanvasAlphaMode alphaMode = CanvasAlphaMode.Premultiplied)
    {
        ArgumentNullException.ThrowIfNull(uri);
        string path = uri.IsFile ? uri.LocalPath : uri.OriginalString;
        return LoadAsync(resourceCreator, path, options, alphaMode);
    }

    public static Task<CanvasVirtualBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        Stream stream,
        CanvasVirtualBitmapOptions options = CanvasVirtualBitmapOptions.None,
        CanvasAlphaMode alphaMode = CanvasAlphaMode.Premultiplied)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Task.FromResult(CreateFromEncodedBytes(resourceCreator, ms.ToArray(), options, alphaMode));
    }

    public static Task<CanvasVirtualBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        IRandomAccessStream stream,
        CanvasVirtualBitmapOptions options = CanvasVirtualBitmapOptions.None,
        CanvasAlphaMode alphaMode = CanvasAlphaMode.Premultiplied)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return LoadAsync(resourceCreator, stream.AsStream(), options, alphaMode);
    }

    CanvasBitmap ICanvasImageRasterizer.RasterizeToBitmap(
        CanvasDevice device,
        float dpi,
        Rect? sourceBounds)
    {
        ThrowIfDisposed();
        if (!ReferenceEquals(device, Device))
        {
            throw new ArgumentException("CanvasVirtualBitmap belongs to a different CanvasDevice.", nameof(device));
        }

        if (_cachedBitmap is not null && !_cachedBitmap.IsDisposed)
        {
            byte[] copy = _cachedBitmap.GetPixelBytes();
            return CanvasBitmap.CreateFromBytes(
                device,
                copy,
                _widthInPixels,
                _heightInPixels,
                _cachedBitmap.Format,
                _dpi,
                AlphaMode);
        }

        return CanvasBitmap.CreateFromBytes(
            device,
            _bgraPixels!,
            _widthInPixels,
            _heightInPixels,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            _dpi,
            AlphaMode);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _cachedBitmap?.Dispose();
        _cachedBitmap = null;
    }

    private static CanvasVirtualBitmap CreateFromEncodedBytes(
        ICanvasResourceCreator resourceCreator,
        byte[] encoded,
        CanvasVirtualBitmapOptions options,
        CanvasAlphaMode alphaMode)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        if (!Enum.IsDefined(options))
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
        CanvasContract.ValidateAlphaMode(alphaMode);
        CanvasDevice device = resourceCreator.Device ??
            throw new ArgumentException("Resource creator has no CanvasDevice.", nameof(resourceCreator));
        float dpi = resourceCreator is ICanvasResourceCreatorWithDpi withDpi
            ? withDpi.Dpi
            : CanvasContract.DefaultDpi;

        var (bgra, w, h) = CanvasBitmapCodec.DecodeToBgra8(encoded, alphaMode);
        if (options == CanvasVirtualBitmapOptions.CacheOnDemand)
        {
            return new CanvasVirtualBitmap(device, bgra, null, w, h, dpi, alphaMode, options);
        }

        CanvasBitmap bmp = CanvasBitmap.CreateFromBytes(
            device, bgra, w, h, DirectXPixelFormat.B8G8R8A8UIntNormalized, dpi, alphaMode);
        return new CanvasVirtualBitmap(
            device,
            options == CanvasVirtualBitmapOptions.ReleaseSource ? null : bgra,
            bmp,
            w,
            h,
            dpi,
            alphaMode,
            options);
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasVirtualBitmap));
        }
    }
}
