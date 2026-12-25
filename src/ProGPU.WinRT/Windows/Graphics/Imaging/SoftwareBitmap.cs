namespace Windows.Graphics.Imaging;

public enum BitmapPixelFormat
{
    Unknown = 0,
    Rgba16 = 12,
    Rgba8 = 30,
    Gray16 = 57,
    Gray8 = 62,
    Bgra8 = 87,
    Nv12 = 103,
    P010 = 104,
    Yuy2 = 107
}

public enum BitmapAlphaMode
{
    Premultiplied = 0,
    Straight = 1,
    Ignore = 2
}

public sealed class SoftwareBitmap :
    IDisposable
{
    private int _isDisposed;
    private byte[]? _pixelData;
    private double _dpiX = 96d;
    private double _dpiY = 96d;

    public SoftwareBitmap(
        BitmapPixelFormat pixelFormat,
        int width,
        int height)
        : this(
            pixelFormat,
            width,
            height,
            BitmapAlphaMode.Premultiplied)
    {
    }

    public SoftwareBitmap(
        BitmapPixelFormat pixelFormat,
        int width,
        int height,
        BitmapAlphaMode alphaMode)
    {
        if (pixelFormat ==
            BitmapPixelFormat.Unknown)
        {
            throw new ArgumentException(
                "A concrete pixel format is required.",
                nameof(pixelFormat));
        }
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width));
        }
        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(height));
        }

        BitmapPixelFormat = pixelFormat;
        BitmapAlphaMode = alphaMode;
        PixelWidth = width;
        PixelHeight = height;
    }

    public BitmapAlphaMode BitmapAlphaMode
    {
        get;
    }

    public BitmapPixelFormat BitmapPixelFormat
    {
        get;
    }

    public int PixelHeight { get; }

    public int PixelWidth { get; }

    public double DpiX
    {
        get => _dpiX;
        set
        {
            VerifyAvailable();
            if (!double.IsFinite(value) || value <= 0d)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _dpiX = value;
        }
    }

    public double DpiY
    {
        get => _dpiY;
        set
        {
            VerifyAvailable();
            if (!double.IsFinite(value) || value <= 0d)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _dpiY = value;
        }
    }

    public bool IsReadOnly { get; private set; }

    public void CopyFromBuffer(byte[] buffer)
    {
        VerifyAvailable();
        ArgumentNullException.ThrowIfNull(buffer);
        if (IsReadOnly)
        {
            throw new InvalidOperationException("SoftwareBitmap is read-only.");
        }
        int expected = GetRequiredByteCount();
        if (buffer.Length < expected)
        {
            throw new ArgumentException(
                $"Buffer requires at least {expected} bytes.",
                nameof(buffer));
        }
        _pixelData = new byte[expected];
        Buffer.BlockCopy(buffer, 0, _pixelData, 0, expected);
    }

    public void CopyToBuffer(byte[] buffer)
    {
        VerifyAvailable();
        ArgumentNullException.ThrowIfNull(buffer);
        int expected = GetRequiredByteCount();
        if (buffer.Length < expected)
        {
            throw new ArgumentException(
                $"Buffer requires at least {expected} bytes.",
                nameof(buffer));
        }
        if (_pixelData is not null)
        {
            Buffer.BlockCopy(_pixelData, 0, buffer, 0, expected);
        }
        else
        {
            Array.Clear(buffer, 0, expected);
        }
    }

    public void Close() => Dispose();

    public void Dispose()
    {
        Interlocked.Exchange(
            ref _isDisposed,
            1);
        _pixelData = null;
    }

    public void MakeReadOnly()
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _isDisposed) != 0,
            this);
        IsReadOnly = true;
    }

    internal void VerifyAvailable() =>
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _isDisposed) != 0,
            this);

    private int GetRequiredByteCount()
    {
        int bpp = BitmapPixelFormat switch
        {
            BitmapPixelFormat.Gray8 => 1,
            BitmapPixelFormat.Gray16 => 2,
            BitmapPixelFormat.Rgba16 => 8,
            _ => 4
        };
        return checked(PixelWidth * PixelHeight * bpp);
    }
}
