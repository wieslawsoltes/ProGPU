using System.Buffers;
using System.IO;
using System.Numerics;
using ProGPU.Backend;
using Silk.NET.WebGPU;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;
using Color = Windows.UI.Color;

namespace Microsoft.Graphics.Canvas;

/// <summary>GPU-resident cross-platform Win2D bitmap resource.</summary>
public abstract class CanvasBitmap :
    ICanvasImage,
    ICanvasResourceCreatorWithDpi,
    IProGpuTextureLeaseSource,
    IDisposable
{
    private readonly object _lifetimeLock = new();
    private bool _isDisposed;
    private bool _textureDisposed;
    private int _leaseCount;

    internal CanvasBitmap(
        CanvasDevice device,
        GpuTexture texture,
        float width,
        float height,
        float dpi,
        DirectXPixelFormat format,
        CanvasAlphaMode alphaMode)
    {
        Device = device;
        Texture = texture;
        Size = new Size(width, height);
        Dpi = dpi;
        Format = format;
        AlphaMode = alphaMode;
    }

    public CanvasDevice Device { get; }

    public float Dpi { get; }

    public Size Size { get; }

    public Rect Bounds => new(0d, 0d, Size.Width, Size.Height);

    public BitmapSize SizeInPixels => new()
    {
        Width = Texture.Width,
        Height = Texture.Height
    };

    public DirectXPixelFormat Format { get; }

    public CanvasAlphaMode AlphaMode { get; }

    internal GpuTexture Texture { get; }

    public bool IsDisposed => _isDisposed;

    public float ConvertPixelsToDips(int pixels)
    {
        ThrowIfDisposed();
        return pixels * CanvasContract.DefaultDpi / Dpi;
    }

    public int ConvertDipsToPixels(
        float dips,
        CanvasDpiRounding dpiRounding)
    {
        ThrowIfDisposed();
        return CanvasContract.DipsToPixels(dips, Dpi, dpiRounding);
    }

    public byte[] GetPixelBytes()
    {
        ValidateCanRead();
        Device.Context.WaitIdle();
        return Texture.ReadPixels();
    }

    public byte[] GetPixelBytes(int left, int top, int width, int height)
    {
        ValidateCanRead();
        ValidatePixelSubrectangle(
            left,
            top,
            width,
            height,
            Texture.Width,
            Texture.Height);
        Device.Context.WaitIdle();
        byte[] all = Texture.ReadPixels();
        int bpp = CanvasContract.GetBytesPerPixel(Format);
        int fullRow = checked((int)Texture.Width * bpp);
        int subRow = checked(width * bpp);
        byte[] result = new byte[checked(subRow * height)];
        for (int row = 0; row < height; row++)
        {
            System.Buffer.BlockCopy(
                all,
                (top + row) * fullRow + left * bpp,
                result,
                row * subRow,
                subRow);
        }
        return result;
    }

    public Color[] GetPixelColors()
    {
        byte[] raw = GetPixelBytes();
        return CanvasBitmapCodec.ConvertPixelsToColors(
            raw,
            checked((int)Texture.Width),
            checked((int)Texture.Height),
            Format);
    }

    public Color[] GetPixelColors(int left, int top, int width, int height)
    {
        byte[] raw = GetPixelBytes(left, top, width, height);
        return CanvasBitmapCodec.ConvertPixelsToColors(
            raw,
            width,
            height,
            Format);
    }

    public static CanvasBitmap CreateFromBytes(
        ICanvasResourceCreator resourceCreator,
        byte[] bytes,
        int widthInPixels,
        int heightInPixels,
        DirectXPixelFormat format) =>
        CreateFromBytes(
            resourceCreator,
            bytes,
            widthInPixels,
            heightInPixels,
            format,
            CanvasContract.DefaultDpi,
            CanvasAlphaMode.Premultiplied);

    public static CanvasBitmap CreateFromBytes(
        ICanvasResourceCreator resourceCreator,
        byte[] bytes,
        int widthInPixels,
        int heightInPixels,
        DirectXPixelFormat format,
        float dpi) =>
        CreateFromBytes(
            resourceCreator,
            bytes,
            widthInPixels,
            heightInPixels,
            format,
            dpi,
            CanvasAlphaMode.Premultiplied);

    public static CanvasBitmap CreateFromBytes(
        ICanvasResourceCreator resourceCreator,
        byte[] bytes,
        int widthInPixels,
        int heightInPixels,
        DirectXPixelFormat format,
        float dpi,
        CanvasAlphaMode alphaMode)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        ArgumentNullException.ThrowIfNull(bytes);
        CanvasDevice device = GetResourceCreatorDevice(resourceCreator);
        CanvasContract.ValidateDpi(dpi);
        CanvasContract.ValidateFormat(format);
        CanvasContract.ValidateAlphaMode(alphaMode);
        ValidatePixelDimensions(widthInPixels, heightInPixels);
        int requiredByteCount = ValidatePixelByteCount(
            bytes.Length,
            widthInPixels,
            heightInPixels,
            format,
            nameof(bytes));

        TextureFormat wgpuFormat = CanvasContract.ToWebGpuTextureFormat(format);
        var texture = new GpuTexture(
            device.Context,
            (uint)widthInPixels,
            (uint)heightInPixels,
            wgpuFormat,
            TextureUsage.TextureBinding |
            TextureUsage.CopySrc |
            TextureUsage.CopyDst,
            "ProGPU Win2D CanvasBitmap",
            alphaMode: CanvasContract.ToGpuAlphaMode(alphaMode));
        try
        {
            texture.WritePixels<byte>(bytes.AsSpan(0, requiredByteCount));
            float widthDips = widthInPixels *
                CanvasContract.DefaultDpi / dpi;
            float heightDips = heightInPixels *
                CanvasContract.DefaultDpi / dpi;
            return new UploadedCanvasBitmap(
                device,
                texture,
                widthDips,
                heightDips,
                dpi,
                format,
                alphaMode);
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    public static CanvasBitmap CreateFromColors(
        ICanvasResourceCreator resourceCreator,
        Color[] colors,
        int widthInPixels,
        int heightInPixels) =>
        CreateFromColors(
            resourceCreator,
            colors,
            widthInPixels,
            heightInPixels,
            CanvasContract.DefaultDpi,
            CanvasAlphaMode.Premultiplied);

    public static CanvasBitmap CreateFromColors(
        ICanvasResourceCreator resourceCreator,
        Color[] colors,
        int widthInPixels,
        int heightInPixels,
        float dpi) =>
        CreateFromColors(
            resourceCreator,
            colors,
            widthInPixels,
            heightInPixels,
            dpi,
            CanvasAlphaMode.Premultiplied);

    public static CanvasBitmap CreateFromColors(
        ICanvasResourceCreator resourceCreator,
        Color[] colors,
        int widthInPixels,
        int heightInPixels,
        float dpi,
        CanvasAlphaMode alphaMode)
    {
        ArgumentNullException.ThrowIfNull(colors);
        CanvasDevice device = GetResourceCreatorDevice(resourceCreator);
        CanvasContract.ValidateDpi(dpi);
        CanvasContract.ValidateAlphaMode(alphaMode);
        ValidatePixelDimensions(widthInPixels, heightInPixels);
        int requiredColorCount = ValidatePixelColorCount(
            colors.Length,
            widthInPixels,
            heightInPixels,
            nameof(colors));
        int requiredByteCount = checked(requiredColorCount * 4);
        byte[] converted = ArrayPool<byte>.Shared.Rent(requiredByteCount);
        try
        {
            ProGpuCanvasCpuConversionPath path =
                CanvasColorBgraConverter.Convert(
                    colors.AsSpan(0, requiredColorCount),
                    converted.AsSpan(0, requiredByteCount),
                    device.PixelConversionMode);
            device.RecordPixelConversionPath(path);
            return CreateFromBytes(
                device,
                converted,
                widthInPixels,
                heightInPixels,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                dpi,
                alphaMode);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(converted);
        }
    }

    public static CanvasBitmap CreateFromSoftwareBitmap(
        ICanvasResourceCreator resourceCreator,
        SoftwareBitmap sourceBitmap)
    {
        ArgumentNullException.ThrowIfNull(sourceBitmap);
        int width = sourceBitmap.PixelWidth;
        int height = sourceBitmap.PixelHeight;
        byte[] pixels = new byte[checked(width * height * 4)];
        sourceBitmap.CopyToBuffer(pixels);
        DirectXPixelFormat format = sourceBitmap.BitmapPixelFormat == BitmapPixelFormat.Rgba8
            ? DirectXPixelFormat.R8G8B8A8UIntNormalized
            : DirectXPixelFormat.B8G8R8A8UIntNormalized;
        CanvasAlphaMode alphaMode = sourceBitmap.BitmapAlphaMode switch
        {
            BitmapAlphaMode.Straight => CanvasAlphaMode.Straight,
            BitmapAlphaMode.Ignore => CanvasAlphaMode.Ignore,
            _ => CanvasAlphaMode.Premultiplied
        };
        float dpi = sourceBitmap.DpiX > 0d
            ? (float)sourceBitmap.DpiX
            : CanvasContract.DefaultDpi;
        return CreateFromBytes(
            resourceCreator,
            pixels,
            width,
            height,
            format,
            dpi,
            alphaMode);
    }

    public static Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        string fileName) =>
        LoadAsync(resourceCreator, fileName, CanvasContract.DefaultDpi, CanvasAlphaMode.Premultiplied);

    public static Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        string fileName,
        float dpi) =>
        LoadAsync(resourceCreator, fileName, dpi, CanvasAlphaMode.Premultiplied);

    public static async Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        string fileName,
        float dpi,
        CanvasAlphaMode alphaMode)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        byte[] data = await File.ReadAllBytesAsync(fileName).ConfigureAwait(false);
        return LoadFromEncodedBytes(resourceCreator, data, dpi, alphaMode);
    }

    public static Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        Uri uri) =>
        LoadAsync(resourceCreator, uri, CanvasContract.DefaultDpi, CanvasAlphaMode.Premultiplied);

    public static Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        Uri uri,
        float dpi) =>
        LoadAsync(resourceCreator, uri, dpi, CanvasAlphaMode.Premultiplied);

    public static Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        Uri uri,
        float dpi,
        CanvasAlphaMode alphaMode)
    {
        ArgumentNullException.ThrowIfNull(uri);
        string path = uri.IsAbsoluteUri && uri.IsFile ? uri.LocalPath : uri.OriginalString;
        return LoadAsync(resourceCreator, path, dpi, alphaMode);
    }

    public static Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        Stream stream) =>
        LoadAsync(resourceCreator, stream, CanvasContract.DefaultDpi, CanvasAlphaMode.Premultiplied);

    public static Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        Stream stream,
        float dpi) =>
        LoadAsync(resourceCreator, stream, dpi, CanvasAlphaMode.Premultiplied);

    public static async Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        Stream stream,
        float dpi,
        CanvasAlphaMode alphaMode)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer).ConfigureAwait(false);
        return LoadFromEncodedBytes(resourceCreator, buffer.ToArray(), dpi, alphaMode);
    }

    public static Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        IRandomAccessStream stream) =>
        LoadAsync(resourceCreator, stream, CanvasContract.DefaultDpi, CanvasAlphaMode.Premultiplied);

    public static Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        IRandomAccessStream stream,
        float dpi) =>
        LoadAsync(resourceCreator, stream, dpi, CanvasAlphaMode.Premultiplied);

    public static Task<CanvasBitmap> LoadAsync(
        ICanvasResourceCreator resourceCreator,
        IRandomAccessStream stream,
        float dpi,
        CanvasAlphaMode alphaMode)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return LoadAsync(resourceCreator, stream.AsStream(), dpi, alphaMode);
    }

    public Task SaveAsync(string fileName) =>
        SaveAsync(fileName, CanvasBitmapFileFormat.Auto, 0.9f);

    public Task SaveAsync(string fileName, CanvasBitmapFileFormat fileFormat) =>
        SaveAsync(fileName, fileFormat, 0.9f);

    public async Task SaveAsync(
        string fileName,
        CanvasBitmapFileFormat fileFormat,
        float quality)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        CanvasBitmapFileFormat resolved = CanvasBitmapCodec.ResolveFileFormat(fileName, fileFormat);
        using var fs = new FileStream(fileName, FileMode.Create, FileAccess.Write, FileShare.None);
        await SaveAsync(fs, resolved, quality).ConfigureAwait(false);
    }

    public Task SaveAsync(Stream stream, CanvasBitmapFileFormat fileFormat) =>
        SaveAsync(stream, fileFormat, 0.9f);

    public Task SaveAsync(
        Stream stream,
        CanvasBitmapFileFormat fileFormat,
        float quality)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!float.IsFinite(quality) || quality < 0f || quality > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(quality));
        }
        byte[] pixels = GetPixelBytes();
        CanvasBitmapCodec.Encode(
            stream,
            pixels,
            checked((int)Texture.Width),
            checked((int)Texture.Height),
            Format,
            AlphaMode,
            fileFormat);
        return Task.CompletedTask;
    }

    public Task SaveAsync(
        IRandomAccessStream stream,
        CanvasBitmapFileFormat fileFormat) =>
        SaveAsync(stream, fileFormat, 0.9f);

    public Task SaveAsync(
        IRandomAccessStream stream,
        CanvasBitmapFileFormat fileFormat,
        float quality)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return SaveAsync(stream.AsStream(), fileFormat, quality);
    }

    public void SetPixelBytes(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        lock (_lifetimeLock)
        {
            ValidateCanMutate();
            int requiredByteCount = ValidatePixelByteCount(
                bytes.Length,
                checked((int)Texture.Width),
                checked((int)Texture.Height),
                Format,
                nameof(bytes));
            Texture.WritePixels<byte>(bytes.AsSpan(0, requiredByteCount));
        }
    }

    public void SetPixelBytes(
        byte[] bytes,
        int left,
        int top,
        int width,
        int height)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        lock (_lifetimeLock)
        {
            ValidateCanMutate();
            ValidatePixelSubrectangle(
                left,
                top,
                width,
                height,
                Texture.Width,
                Texture.Height);
            int requiredByteCount = ValidatePixelByteCount(
                bytes.Length,
                width,
                height,
                Format,
                nameof(bytes));
            Texture.WritePixelsSubRect<byte>(
                bytes.AsSpan(0, requiredByteCount),
                (uint)left,
                (uint)top,
                (uint)width,
                (uint)height);
        }
    }

    public void SetPixelColors(Color[] colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        lock (_lifetimeLock)
        {
            ValidateCanMutate();
            int requiredColorCount = ValidatePixelColorCount(
                colors.Length,
                checked((int)Texture.Width),
                checked((int)Texture.Height),
                nameof(colors));
            WritePixelColors(
                colors.AsSpan(0, requiredColorCount),
                x: 0,
                y: 0,
                Texture.Width,
                Texture.Height,
                fullTexture: true);
        }
    }

    public void SetPixelColors(
        Color[] colors,
        int left,
        int top,
        int width,
        int height)
    {
        ArgumentNullException.ThrowIfNull(colors);
        lock (_lifetimeLock)
        {
            ValidateCanMutate();
            ValidatePixelSubrectangle(
                left,
                top,
                width,
                height,
                Texture.Width,
                Texture.Height);
            int requiredColorCount = ValidatePixelColorCount(
                colors.Length,
                width,
                height,
                nameof(colors));
            WritePixelColors(
                colors.AsSpan(0, requiredColorCount),
                (uint)left,
                (uint)top,
                (uint)width,
                (uint)height,
                fullTexture: false);
        }
    }

    public void CopyPixelsFromBitmap(CanvasBitmap otherBitmap) =>
        CopyPixelsFromBitmapCore(
            otherBitmap,
            destinationX: 0,
            destinationY: 0,
            sourceX: 0,
            sourceY: 0,
            width: null,
            height: null);

    public void CopyPixelsFromBitmap(
        CanvasBitmap otherBitmap,
        int destinationX,
        int destinationY) =>
        CopyPixelsFromBitmapCore(
            otherBitmap,
            destinationX,
            destinationY,
            sourceX: 0,
            sourceY: 0,
            width: null,
            height: null);

    public void CopyPixelsFromBitmap(
        CanvasBitmap otherBitmap,
        int destinationX,
        int destinationY,
        int sourceRectangleLeft,
        int sourceRectangleTop,
        int sourceRectangleWidth,
        int sourceRectangleHeight) =>
        CopyPixelsFromBitmapCore(
            otherBitmap,
            destinationX,
            destinationY,
            sourceRectangleLeft,
            sourceRectangleTop,
            sourceRectangleWidth,
            sourceRectangleHeight);

    public Rect GetBounds(ICanvasResourceCreator resourceCreator) =>
        GetBounds(resourceCreator, Matrix3x2.Identity);

    public Rect GetBounds(
        ICanvasResourceCreator resourceCreator,
        Matrix3x2 transform)
    {
        ThrowIfDisposed();
        CanvasContract.ValidateImageResourceCreator(
            resourceCreator,
            Device);
        return CanvasContract.TransformBounds(Bounds, transform);
    }

    public bool TryGetGpuTexture(out GpuTexture texture)
    {
        lock (_lifetimeLock)
        {
            if (!_isDisposed && !Texture.IsDisposed)
            {
                texture = Texture;
                return true;
            }
        }

        texture = null!;
        return false;
    }

    public bool TryAcquireGpuTextureLease(out IProGpuTextureLease lease)
    {
        lock (_lifetimeLock)
        {
            if (_isDisposed || Texture.IsDisposed)
            {
                lease = null!;
                return false;
            }

            _leaseCount = checked(_leaseCount + 1);
            lease = new CanvasBitmapTextureLease(this, Texture);
            return true;
        }
    }

    protected void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(GetType().Name);
        }
    }

    protected virtual void DisposeCore()
    {
        Texture.Dispose();
    }

    protected virtual void ValidateCanDispose()
    {
    }

    protected virtual void ValidateCanRead()
    {
        ThrowIfDisposed();
    }

    protected virtual void ValidateCanMutate()
    {
        ThrowIfDisposed();
        if (_leaseCount != 0)
        {
            throw new InvalidOperationException(
                "Canvas bitmap pixels cannot be changed while deferred drawing owns a texture lease.");
        }
    }

    protected virtual void ValidateCanCopySource()
    {
        ThrowIfDisposed();
    }

    public void Dispose()
    {
        lock (_lifetimeLock)
        {
            if (_isDisposed)
            {
                return;
            }

            ValidateCanDispose();
            _isDisposed = true;
            if (_leaseCount == 0)
            {
                DisposeTexture();
            }
        }
        GC.SuppressFinalize(this);
    }

    private static CanvasBitmap LoadFromEncodedBytes(
        ICanvasResourceCreator resourceCreator,
        byte[] encodedData,
        float dpi,
        CanvasAlphaMode alphaMode)
    {
        CanvasContract.ValidateDpi(dpi);
        CanvasContract.ValidateAlphaMode(alphaMode);
        (byte[] bgra, int width, int height) = CanvasBitmapCodec.DecodeToBgra8(
            encodedData,
            alphaMode);
        return CreateFromBytes(
            resourceCreator,
            bgra,
            width,
            height,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            dpi,
            alphaMode);
    }

    private void ReleaseTextureLease()
    {
        lock (_lifetimeLock)
        {
            if (_leaseCount <= 0)
            {
                throw new InvalidOperationException(
                    "Canvas bitmap texture lease accounting underflowed.");
            }

            _leaseCount--;
            if (_leaseCount == 0 && _isDisposed)
            {
                DisposeTexture();
            }
        }
    }

    private void DisposeTexture()
    {
        if (_textureDisposed)
        {
            return;
        }

        DisposeCore();
        _textureDisposed = true;
    }

    private sealed class CanvasBitmapTextureLease : IProGpuTextureLease
    {
        private CanvasBitmap? _owner;

        public CanvasBitmapTextureLease(
            CanvasBitmap owner,
            GpuTexture texture)
        {
            _owner = owner;
            Texture = texture;
        }

        public GpuTexture Texture { get; }

        public void Dispose()
        {
            CanvasBitmap? owner = Interlocked.Exchange(ref _owner, null);
            owner?.ReleaseTextureLease();
        }
    }

    private sealed class UploadedCanvasBitmap : CanvasBitmap
    {
        public UploadedCanvasBitmap(
            CanvasDevice device,
            GpuTexture texture,
            float width,
            float height,
            float dpi,
            DirectXPixelFormat format,
            CanvasAlphaMode alphaMode)
            : base(
                device,
                texture,
                width,
                height,
                dpi,
                format,
                alphaMode)
        {
        }
    }

    private void CopyPixelsFromBitmapCore(
        CanvasBitmap otherBitmap,
        int destinationX,
        int destinationY,
        int sourceX,
        int sourceY,
        int? width,
        int? height)
    {
        ArgumentNullException.ThrowIfNull(otherBitmap);
        if (ReferenceEquals(this, otherBitmap))
        {
            throw new NotSupportedException(
                "Portable Canvas bitmap self-copy fails closed until overlapping WebGPU texture-copy semantics are qualified.");
        }
        if (!ReferenceEquals(Device, otherBitmap.Device))
        {
            throw new ArgumentException(
                "Portable Canvas bitmap copies must remain on one WebGPU device; cross-device CPU readback is not permitted.",
                nameof(otherBitmap));
        }

        using IProGpuTextureLease sourceLease =
            otherBitmap.AcquireCopySourceLease();
        GpuTexture sourceTexture = sourceLease.Texture;
        int copyWidth = width ?? checked((int)sourceTexture.Width);
        int copyHeight = height ?? checked((int)sourceTexture.Height);
        ValidatePixelCopyRectangle(
            sourceX,
            sourceY,
            destinationX,
            destinationY,
            copyWidth,
            copyHeight,
            sourceTexture.Width,
            sourceTexture.Height,
            Texture.Width,
            Texture.Height);

        lock (_lifetimeLock)
        {
            ValidateCanMutate();
            Texture.CopyBaseLevelRegionFrom(
                sourceTexture,
                (uint)sourceX,
                (uint)sourceY,
                (uint)destinationX,
                (uint)destinationY,
                (uint)copyWidth,
                (uint)copyHeight);
        }
    }

    private IProGpuTextureLease AcquireCopySourceLease()
    {
        lock (_lifetimeLock)
        {
            ValidateCanCopySource();
            if (Texture.IsDisposed)
            {
                throw new ObjectDisposedException(GetType().Name);
            }

            _leaseCount = checked(_leaseCount + 1);
            return new CanvasBitmapTextureLease(this, Texture);
        }
    }

    private void WritePixelColors(
        ReadOnlySpan<Color> colors,
        uint x,
        uint y,
        uint width,
        uint height,
        bool fullTexture)
    {
        int bpp = CanvasContract.GetBytesPerPixel(Format);
        int requiredByteCount = checked(colors.Length * bpp);
        byte[] converted = ArrayPool<byte>.Shared.Rent(requiredByteCount);
        try
        {
            if (Format is DirectXPixelFormat.B8G8R8A8UIntNormalized or
                DirectXPixelFormat.B8G8R8A8UIntNormalizedSrgb)
            {
                ProGpuCanvasCpuConversionPath path =
                    CanvasColorBgraConverter.Convert(
                        colors,
                        converted.AsSpan(0, requiredByteCount),
                        Device.PixelConversionMode);
                Device.RecordPixelConversionPath(path);
            }
            else
            {
                CanvasBitmapCodec.ConvertColorsToPixels(
                    colors,
                    converted.AsSpan(0, requiredByteCount),
                    Format);
            }

            if (fullTexture)
            {
                Texture.WritePixels<byte>(
                    converted.AsSpan(0, requiredByteCount));
            }
            else
            {
                Texture.WritePixelsSubRect<byte>(
                    converted.AsSpan(0, requiredByteCount),
                    x,
                    y,
                    width,
                    height);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(converted);
        }
    }

    private static CanvasDevice GetResourceCreatorDevice(
        ICanvasResourceCreator resourceCreator)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        CanvasDevice device = resourceCreator.Device ??
            throw new ArgumentException(
                "The resource creator did not provide a CanvasDevice.",
                nameof(resourceCreator));
        if (device.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(resourceCreator));
        }

        return device;
    }

    private static void ValidatePixelDimensions(
        int widthInPixels,
        int heightInPixels)
    {
        if (widthInPixels <= 0 ||
            widthInPixels > CanvasContract.MaximumBitmapSizeInPixels)
        {
            throw new ArgumentOutOfRangeException(nameof(widthInPixels));
        }
        if (heightInPixels <= 0 ||
            heightInPixels > CanvasContract.MaximumBitmapSizeInPixels)
        {
            throw new ArgumentOutOfRangeException(nameof(heightInPixels));
        }
    }

    private static int ValidatePixelByteCount(
        int byteCount,
        int width,
        int height,
        DirectXPixelFormat format,
        string parameterName)
    {
        int bpp = CanvasContract.GetBytesPerPixel(format);
        long required = checked((long)width * height * bpp);
        if (byteCount < required)
        {
            throw new ArgumentException(
                $"The {format} pixel buffer requires at least {required} bytes.",
                parameterName);
        }

        return checked((int)required);
    }

    private static int ValidatePixelColorCount(
        int colorCount,
        int width,
        int height,
        string parameterName)
    {
        long required = checked((long)width * height);
        if (colorCount < required)
        {
            throw new ArgumentException(
                $"The pixel buffer requires at least {required} colors.",
                parameterName);
        }

        return checked((int)required);
    }

    private static void ValidatePixelSubrectangle(
        int left,
        int top,
        int width,
        int height,
        uint textureWidth,
        uint textureHeight)
    {
        if (left < 0 || top < 0 || width <= 0 || height <= 0 ||
            (uint)left > textureWidth ||
            (uint)top > textureHeight ||
            (uint)width > textureWidth - (uint)left ||
            (uint)height > textureHeight - (uint)top)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "The pixel subrectangle must fit inside the bitmap.");
        }
    }

    private static void ValidatePixelCopyRectangle(
        int sourceX,
        int sourceY,
        int destinationX,
        int destinationY,
        int width,
        int height,
        uint sourceWidth,
        uint sourceHeight,
        uint destinationWidth,
        uint destinationHeight)
    {
        if (sourceX < 0 || sourceY < 0 ||
            destinationX < 0 || destinationY < 0 ||
            width <= 0 || height <= 0 ||
            (uint)sourceX > sourceWidth ||
            (uint)sourceY > sourceHeight ||
            (uint)width > sourceWidth - (uint)sourceX ||
            (uint)height > sourceHeight - (uint)sourceY ||
            (uint)destinationX > destinationWidth ||
            (uint)destinationY > destinationHeight ||
            (uint)width > destinationWidth - (uint)destinationX ||
            (uint)height > destinationHeight - (uint)destinationY)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "The source and destination copy rectangles must fit their bitmaps.");
        }
    }
}
