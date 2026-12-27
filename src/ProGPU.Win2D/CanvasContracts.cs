using System.Numerics;
using ProGPU.Backend;
using Silk.NET.WebGPU;
using Windows.Graphics.DirectX;
using Windows.Graphics.Effects;

namespace Microsoft.Graphics.Canvas;

public enum CanvasAlphaMode
{
    Premultiplied = 0,
    Straight = 1,
    Ignore = 2
}

public enum CanvasAntialiasing
{
    Antialiased = 0,
    Aliased = 1
}

public enum CanvasTextAntialiasing
{
    Auto = 0,
    ClearType = 1,
    Grayscale = 2,
    Aliased = 3
}

public enum CanvasBlend
{
    SourceOver = 0,
    Copy = 1,
    Min = 2,
    Add = 3
}

public enum CanvasUnits
{
    Dips = 0,
    Pixels = 1
}

public enum CanvasComposite
{
    SourceOver = 0,
    DestinationOver = 1,
    SourceIn = 2,
    DestinationIn = 3,
    SourceOut = 4,
    DestinationOut = 5,
    SourceAtop = 6,
    DestinationAtop = 7,
    Xor = 8,
    Add = 9,
    Copy = 10,
    BoundedCopy = 11,
    MaskInvert = 12
}

public enum CanvasBitmapFileFormat
{
    Auto = 0,
    Bmp = 1,
    Png = 2,
    Jpeg = 3,
    Tiff = 4,
    Gif = 5,
    JpegXR = 6
}

public enum CanvasDeviceDebugLevel
{
    None = 0,
    Error = 1,
    Warning = 2,
    Information = 3
}

public enum CanvasSwapChainRotation
{
    None = 0,
    Rotate90 = 1,
    Rotate180 = 2,
    Rotate270 = 3
}

[Flags]
public enum CanvasLayerOptions
{
    None = 0,
    InitializeFromBackground = 1,
    ClipToBounds = 2
}

public enum CanvasBufferPrecision
{
    Precision8UIntNormalized = 0,
    Precision8UIntNormalizedSrgb = 1,
    Precision16UIntNormalized = 2,
    Precision16Float = 3,
    Precision32Float = 4
}

public enum CanvasColorSpace
{
    Custom = 0,
    Srgb = 1,
    ScRgb = 2
}

public enum CanvasEdgeBehavior
{
    Clamp = 0,
    Wrap = 1,
    Mirror = 2
}

public enum CanvasDpiRounding
{
    Floor = 0,
    Round = 1,
    Ceiling = 2
}

public interface ICanvasResourceCreator
{
    CanvasDevice Device { get; }
}

public interface ICanvasResourceCreatorWithDpi : ICanvasResourceCreator
{
    float Dpi { get; }

    float ConvertPixelsToDips(int pixels);

    int ConvertDipsToPixels(float dips, CanvasDpiRounding dpiRounding);
}

public interface ICanvasImage : IDisposable, IGraphicsEffectSource
{
    Windows.Foundation.Rect GetBounds(
        ICanvasResourceCreator resourceCreator);

    Windows.Foundation.Rect GetBounds(
        ICanvasResourceCreator resourceCreator,
        Matrix3x2 transform);
}

internal interface ICanvasImageRasterizer
{
    CanvasBitmap RasterizeToBitmap(
        CanvasDevice device,
        float dpi,
        Windows.Foundation.Rect? sourceBounds);
}

public enum CanvasImageInterpolation
{
    NearestNeighbor = 0,
    Linear = 1,
    Cubic = 2,
    MultiSampleLinear = 3,
    Anisotropic = 4,
    HighQualityCubic = 5
}

public enum ProGpuCanvasExecutionPath
{
    NativeCppWebGpu = 0,
    ManagedWebGpu = 1
}

public enum ProGpuCanvasCpuConversionMode
{
    Automatic = 0,
    IntrinsicSimd = 1,
    ScalarReference = 2
}

public enum ProGpuCanvasCpuConversionPath
{
    None = 0,
    Vector256 = 1,
    Vector128 = 2,
    ScalarReference = 3
}

public readonly record struct ProGpuCanvasRenderMetrics(
    ProGpuCanvasExecutionPath ExecutionPath,
    int SourceCommandCount,
    int NativeCommandCount,
    int NativeDrawCount,
    ulong SubmissionCount,
    uint DrawCallCount,
    ulong PayloadHash);

internal static class CanvasContract
{
    public const float DefaultDpi = 96f;
    public const int MaximumBitmapSizeInPixels = 16_384;

    public static void ValidateImageResourceCreator(
        ICanvasResourceCreator resourceCreator,
        CanvasDevice requiredDevice)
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
        if (!ReferenceEquals(device, requiredDevice))
        {
            throw new ArgumentException(
                "Canvas image bounds must be queried with their creation device.",
                nameof(resourceCreator));
        }
    }

    public static Windows.Foundation.Rect TransformBounds(
        Windows.Foundation.Rect bounds,
        Matrix3x2 transform)
    {
        if (!IsFinite(transform))
        {
            throw new ArgumentOutOfRangeException(nameof(transform));
        }
        if (bounds.IsEmpty)
        {
            return Windows.Foundation.Rect.Empty;
        }

        Vector2 topLeft = Vector2.Transform(
            new Vector2((float)bounds.X, (float)bounds.Y),
            transform);
        Vector2 topRight = Vector2.Transform(
            new Vector2(
                (float)(bounds.X + bounds.Width),
                (float)bounds.Y),
            transform);
        Vector2 bottomLeft = Vector2.Transform(
            new Vector2(
                (float)bounds.X,
                (float)(bounds.Y + bounds.Height)),
            transform);
        Vector2 bottomRight = Vector2.Transform(
            new Vector2(
                (float)(bounds.X + bounds.Width),
                (float)(bounds.Y + bounds.Height)),
            transform);
        Vector2 minimum = Vector2.Min(
            Vector2.Min(topLeft, topRight),
            Vector2.Min(bottomLeft, bottomRight));
        Vector2 maximum = Vector2.Max(
            Vector2.Max(topLeft, topRight),
            Vector2.Max(bottomLeft, bottomRight));
        return new Windows.Foundation.Rect(
            minimum.X,
            minimum.Y,
            maximum.X - minimum.X,
            maximum.Y - minimum.Y);
    }

    public static bool IsFinite(in Matrix3x2 value) =>
        float.IsFinite(value.M11) &&
        float.IsFinite(value.M12) &&
        float.IsFinite(value.M21) &&
        float.IsFinite(value.M22) &&
        float.IsFinite(value.M31) &&
        float.IsFinite(value.M32);

    public static void ValidateDpi(float dpi)
    {
        if (!float.IsFinite(dpi) || dpi <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(dpi));
        }
    }

    public static int DipsToPixels(
        float dips,
        float dpi,
        CanvasDpiRounding rounding)
    {
        ValidateDpi(dpi);
        if (!float.IsFinite(dips))
        {
            throw new ArgumentOutOfRangeException(nameof(dips));
        }

        float scaled = dips * dpi / DefaultDpi;
        float rounded = rounding switch
        {
            CanvasDpiRounding.Floor => MathF.Floor(scaled),
            CanvasDpiRounding.Round => MathF.Round(scaled,
                MidpointRounding.AwayFromZero),
            CanvasDpiRounding.Ceiling => MathF.Ceiling(scaled),
            _ => throw new ArgumentOutOfRangeException(nameof(rounding))
        };
        // ProGPU-Lean: win2d_dips_rejects_two_pow_31 (int.MaxValue widens to 2^31 in float32).
        if (rounded < int.MinValue || rounded >= 2147483648.0f)
        {
            throw new OverflowException(
                "The DIP value cannot be represented as a pixel count.");
        }

        return (int)rounded;
    }

    public static uint SizeDipsToPixels(float dips, float dpi)
    {
        if (!float.IsFinite(dips) || dips <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(dips));
        }

        int pixels = DipsToPixels(dips, dpi, CanvasDpiRounding.Round);
        pixels = pixels == 0 ? 1 : pixels;
        if (pixels < 0 || pixels > MaximumBitmapSizeInPixels)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dips),
                $"Canvas dimensions cannot exceed {MaximumBitmapSizeInPixels} pixels.");
        }

        return (uint)pixels;
    }

    public static bool IsFormatSupported(DirectXPixelFormat format) =>
        format is
            DirectXPixelFormat.B8G8R8A8UIntNormalized or
            DirectXPixelFormat.R8G8B8A8UIntNormalized or
            DirectXPixelFormat.B8G8R8A8UIntNormalizedSrgb or
            DirectXPixelFormat.R8G8B8A8UIntNormalizedSrgb or
            DirectXPixelFormat.B8G8R8X8UIntNormalized or
            DirectXPixelFormat.B8G8R8X8UIntNormalizedSrgb or
            DirectXPixelFormat.R16G16B16A16Float or
            DirectXPixelFormat.R32G32B32A32Float or
            DirectXPixelFormat.A8UIntNormalized or
            DirectXPixelFormat.R8UIntNormalized;

    public static DirectXPixelFormat ValidateFormat(
        DirectXPixelFormat format)
    {
        if (!IsFormatSupported(format))
        {
            throw new NotSupportedException(
                $"DirectXPixelFormat '{format}' is not supported by the portable Canvas surface pipeline.");
        }

        return format;
    }

    public static TextureFormat ToWebGpuTextureFormat(
        DirectXPixelFormat format) => format switch
        {
            DirectXPixelFormat.B8G8R8A8UIntNormalized or
            DirectXPixelFormat.B8G8R8X8UIntNormalized => TextureFormat.Bgra8Unorm,
            DirectXPixelFormat.R8G8B8A8UIntNormalized => TextureFormat.Rgba8Unorm,
            DirectXPixelFormat.B8G8R8A8UIntNormalizedSrgb or
            DirectXPixelFormat.B8G8R8X8UIntNormalizedSrgb => TextureFormat.Bgra8UnormSrgb,
            DirectXPixelFormat.R8G8B8A8UIntNormalizedSrgb => TextureFormat.Rgba8UnormSrgb,
            DirectXPixelFormat.R16G16B16A16Float => TextureFormat.Rgba16float,
            DirectXPixelFormat.R32G32B32A32Float => TextureFormat.Rgba32float,
            DirectXPixelFormat.A8UIntNormalized or
            DirectXPixelFormat.R8UIntNormalized => TextureFormat.R8Unorm,
            _ => throw new NotSupportedException(
                $"DirectXPixelFormat '{format}' has no WebGPU texture mapping.")
        };

    public static int GetBytesPerPixel(DirectXPixelFormat format) => format switch
    {
        DirectXPixelFormat.A8UIntNormalized or
        DirectXPixelFormat.R8UIntNormalized => 1,
        DirectXPixelFormat.B8G8R8A8UIntNormalized or
        DirectXPixelFormat.R8G8B8A8UIntNormalized or
        DirectXPixelFormat.B8G8R8A8UIntNormalizedSrgb or
        DirectXPixelFormat.R8G8B8A8UIntNormalizedSrgb or
        DirectXPixelFormat.B8G8R8X8UIntNormalized or
        DirectXPixelFormat.B8G8R8X8UIntNormalizedSrgb => 4,
        DirectXPixelFormat.R16G16B16A16Float => 8,
        DirectXPixelFormat.R32G32B32A32Float => 16,
        _ => throw new NotSupportedException(
            $"DirectXPixelFormat '{format}' byte stride is unsupported.")
    };

    public static bool IsNativeCompositorSupportedFormat(TextureFormat format) =>
        format is
            TextureFormat.Bgra8Unorm or
            TextureFormat.Rgba8Unorm or
            TextureFormat.Bgra8UnormSrgb or
            TextureFormat.Rgba8UnormSrgb;

    public static CanvasAlphaMode ValidateAlphaMode(CanvasAlphaMode alphaMode)
    {
        if (!Enum.IsDefined(alphaMode))
        {
            throw new ArgumentOutOfRangeException(nameof(alphaMode));
        }

        return alphaMode;
    }

    public static GpuTextureAlphaMode ToGpuAlphaMode(CanvasAlphaMode alphaMode) =>
        alphaMode switch
        {
            CanvasAlphaMode.Premultiplied => GpuTextureAlphaMode.Premultiplied,
            CanvasAlphaMode.Straight => GpuTextureAlphaMode.Straight,
            CanvasAlphaMode.Ignore => GpuTextureAlphaMode.Premultiplied,
            _ => throw new ArgumentOutOfRangeException(nameof(alphaMode))
        };
}
