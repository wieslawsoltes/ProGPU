using Microsoft.Win32.SafeHandles;
using System.Numerics;
using System.Text;

namespace ProGPU.Direct2D;

/// <summary>Status codes returned by the cross-platform portable Direct2D 1.1 runtime.</summary>
public enum ProGpuPortableDirect2DStatus : uint
{
    Success = 0,
    InvalidArgument = 1,
    OutOfMemory = 2,
    WrongState = 3,
    NotImplemented = 4,
    InsufficientBuffer = 5,
    Failed = 6
}

/// <summary>Exception thrown when a portable Direct2D 1.1 operation fails.</summary>
public sealed class ProGpuPortableDirect2DException : Exception
{
    internal ProGpuPortableDirect2DException(
        string operation,
        ProGpuPortableDirect2DStatus status,
        int nativeHResult)
        : base($"Portable Direct2D {operation} failed with {status} (0x{nativeHResult:X8}).")
    {
        Status = status;
        NativeHResult = nativeHResult;
        HResult = nativeHResult;
    }

    public ProGpuPortableDirect2DStatus Status { get; }
    public int NativeHResult { get; }
}

/// <summary>Result of ID2D1PathGeometry1::ComputePointAndSegmentAtLength.</summary>
public readonly record struct ProGpuPortableDirect2DPointDescription(
    Vector2 Point,
    Vector2 UnitTangent,
    uint EndSegment,
    uint EndFigure,
    float LengthToEndSegment);

/// <summary>Summary of a scene recorded through a portable Direct2D device context.</summary>
public readonly record struct ProGpuPortableDirect2DSceneSummary(
    ulong SceneId,
    ulong Generation,
    uint DrawCount,
    bool HasClear,
    ProGpuDirect2DColor ClearColor);

internal static class ProGpuPortableDirect2DHelpers
{
    internal static void ThrowIfFailed(
        string operation,
        ProGpuPortableDirect2DStatus status,
        int nativeHResult = 0)
    {
        if (status != ProGpuPortableDirect2DStatus.Success)
        {
            throw new ProGpuPortableDirect2DException(operation, status, nativeHResult);
        }
    }

    internal static ProGpuDirect2DPortableNative.NativeColor ToNativeColor(ProGpuDirect2DColor color) =>
        new() { R = color.Red, G = color.Green, B = color.Blue, A = color.Alpha };

    internal static ProGpuDirect2DPortableNative.NativePoint ToNativePoint(Vector2 point) =>
        new() { X = point.X, Y = point.Y };

    internal static ProGpuDirect2DPortableNative.NativeRect ToNativeRect(ProGpuDirect2DRect rect) =>
        new()
        {
            Left = rect.X,
            Top = rect.Y,
            Right = rect.X + rect.Width,
            Bottom = rect.Y + rect.Height
        };

    internal static ProGpuDirect2DPortableNative.NativeMatrix3x2 ToNativeMatrix(Matrix3x2 matrix) =>
        new()
        {
            M11 = matrix.M11,
            M12 = matrix.M12,
            M21 = matrix.M21,
            M22 = matrix.M22,
            M31 = matrix.M31,
            M32 = matrix.M32
        };

    internal static Matrix3x2 FromNativeMatrix(ProGpuDirect2DPortableNative.NativeMatrix3x2 matrix) =>
        new(matrix.M11, matrix.M12, matrix.M21, matrix.M22, matrix.M31, matrix.M32);
}

/// <summary>Cross-platform Direct2D 1.1 factory backed by ProGPU's portable runtime (Linux, macOS, Windows).</summary>
public sealed unsafe class ProGpuPortableDirect2DFactory : SafeHandleZeroOrMinusOneIsInvalid
{
    private ProGpuPortableDirect2DFactory(nint handle) : base(ownsHandle: true)
    {
        SetHandle(handle);
    }

    public static ProGpuPortableDirect2DFactory Create()
    {
        if (ProGpuDirect2DPortableNative.GetAbiVersion() != ProGpuDirect2DPortableNative.AbiVersion)
        {
            throw new NotSupportedException(
                "The loaded portable Direct2D native library has an incompatible ABI version.");
        }
        nint raw = 0;
        int hr = 0;
        ProGpuPortableDirect2DStatus status =
            ProGpuDirect2DPortableNative.FactoryCreate(&raw, &hr);
        ProGpuPortableDirect2DHelpers.ThrowIfFailed("factory creation", status, hr);
        if (raw == 0)
        {
            throw new InvalidOperationException("Portable Direct2D factory creation returned null.");
        }
        return new ProGpuPortableDirect2DFactory(raw);
    }

    public ProGpuPortableDirect2DDevice CreateDevice()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            nint raw = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DeviceCreate(handle, &raw, &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("device creation", status, hr);
            return new ProGpuPortableDirect2DDevice(raw, this);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DPathGeometry CreatePathGeometry()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            nint raw = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.FactoryCreatePathGeometry(handle, &raw, &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("path geometry creation", status, hr);
            return new ProGpuPortableDirect2DPathGeometry(raw);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DStrokeStyle CreateStrokeStyle(
        ProGpuDirect2DStrokeStyleProperties properties,
        ReadOnlySpan<float> customDashes = default)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            nint raw = 0;
            int hr = 0;
            fixed (float* dashPtr = customDashes)
            {
                ProGpuPortableDirect2DStatus status =
                    ProGpuDirect2DPortableNative.FactoryCreateStrokeStyle(
                        handle,
                        (uint)properties.StartCap,
                        (uint)properties.EndCap,
                        (uint)properties.DashCap,
                        (uint)properties.LineJoin,
                        properties.MiterLimit,
                        (uint)properties.DashStyle,
                        properties.DashOffset,
                        (uint)properties.TransformType,
                        customDashes.IsEmpty ? null : dashPtr,
                        (uint)customDashes.Length,
                        &raw,
                        &hr);
                ProGpuPortableDirect2DHelpers.ThrowIfFailed("stroke style creation", status, hr);
                return new ProGpuPortableDirect2DStrokeStyle(raw);
            }
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.FactoryDestroy(handle);
        return true;
    }
}

/// <summary>Cross-platform Direct2D 1.1 logical device.</summary>
public sealed unsafe class ProGpuPortableDirect2DDevice : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly ProGpuPortableDirect2DFactory _factory;

    internal ProGpuPortableDirect2DDevice(nint handle, ProGpuPortableDirect2DFactory factory)
        : base(ownsHandle: true)
    {
        _factory = factory;
        SetHandle(handle);
    }

    public ProGpuPortableDirect2DFactory Factory => _factory;

    public ProGpuPortableDirect2DDeviceContext CreateSceneDeviceContext(
        ulong sceneId,
        ulong generation,
        ProGpuDirect2DRecorderTarget target,
        uint dxgiFormat = 87U,
        uint alphaMode = 1U)
    {
        ArgumentOutOfRangeException.ThrowIfZero(sceneId);
        ArgumentOutOfRangeException.ThrowIfZero(generation);
        target.Validate();
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            nint raw = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DcCreateForScene(
                    handle,
                    sceneId,
                    generation,
                    target.PixelWidth,
                    target.PixelHeight,
                    target.DpiX,
                    target.DpiY,
                    dxgiFormat,
                    alphaMode,
                    &raw,
                    &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("scene device context creation", status, hr);
            return new ProGpuPortableDirect2DDeviceContext(raw, this, ownedFactory: null);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.DeviceDestroy(handle);
        return true;
    }
}

/// <summary>Cross-platform Direct2D 1.1 device context recording directly to ProGPU semantic scenes.</summary>
public sealed unsafe class ProGpuPortableDirect2DDeviceContext : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly ProGpuPortableDirect2DDevice? _ownedDevice;
    private readonly ProGpuPortableDirect2DFactory? _ownedFactory;

    internal ProGpuPortableDirect2DDeviceContext(
        nint handle,
        ProGpuPortableDirect2DDevice device,
        ProGpuPortableDirect2DFactory? ownedFactory,
        bool ownsDevice = false) : base(ownsHandle: true)
    {
        Device = device;
        _ownedDevice = ownsDevice ? device : null;
        _ownedFactory = ownedFactory;
        SetHandle(handle);
    }

    public ProGpuPortableDirect2DDevice Device { get; }

    public static ProGpuPortableDirect2DDeviceContext CreateStandalone(
        ulong sceneId,
        ulong generation,
        ProGpuDirect2DRecorderTarget target,
        uint dxgiFormat = 87U,
        uint alphaMode = 1U)
    {
        ArgumentOutOfRangeException.ThrowIfZero(sceneId);
        ArgumentOutOfRangeException.ThrowIfZero(generation);
        target.Validate();
        ProGpuPortableDirect2DFactory? factory = null;
        ProGpuPortableDirect2DDevice? device = null;
        try
        {
            factory = ProGpuPortableDirect2DFactory.Create();
            device = factory.CreateDevice();
            bool added = false;
            try
            {
                device.DangerousAddRef(ref added);
                nint raw = 0;
                int hr = 0;
                ProGpuPortableDirect2DStatus status =
                    ProGpuDirect2DPortableNative.DcCreateForScene(
                        device.DangerousGetHandle(),
                        sceneId,
                        generation,
                        target.PixelWidth,
                        target.PixelHeight,
                        target.DpiX,
                        target.DpiY,
                        dxgiFormat,
                        alphaMode,
                        &raw,
                        &hr);
                ProGpuPortableDirect2DHelpers.ThrowIfFailed("standalone scene device context creation", status, hr);
                var result = new ProGpuPortableDirect2DDeviceContext(raw, device, factory, ownsDevice: true);
                device = null;
                factory = null;
                return result;
            }
            finally
            {
                if (added) device?.DangerousRelease();
            }
        }
        finally
        {
            device?.Dispose();
            factory?.Dispose();
        }
    }

    public void BeginDraw() =>
        WithHandle(static h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "BeginDraw", ProGpuDirect2DPortableNative.DcBeginDraw(h)));

    public ProGpuDirect2DTags EndDraw()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ulong tag1 = 0;
            ulong tag2 = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DcEndDraw(handle, &tag1, &tag2, &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("EndDraw", status, hr);
            return new ProGpuDirect2DTags(tag1, tag2);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void Clear(ProGpuDirect2DColor? color = null)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeColor nativeColor =
                color.HasValue ? ProGpuPortableDirect2DHelpers.ToNativeColor(color.Value) : default;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DcClear(handle, color.HasValue ? &nativeColor : null);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("Clear", status);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void SetTransform(Matrix3x2 transform)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeMatrix3x2 native =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(transform);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "SetTransform",
                ProGpuDirect2DPortableNative.DcSetTransform(handle, &native));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public Matrix3x2 GetTransform()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeMatrix3x2 native = default;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "GetTransform",
                ProGpuDirect2DPortableNative.DcGetTransform(handle, &native));
            return ProGpuPortableDirect2DHelpers.FromNativeMatrix(native);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void SetAntialiasMode(ProGpuDirect2DAntialiasMode mode) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "SetAntialiasMode",
                ProGpuDirect2DPortableNative.DcSetAntialiasMode(h, (uint)mode)));

    public void SetTextAntialiasMode(ProGpuDirect2DTextAntialiasMode mode) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "SetTextAntialiasMode",
                ProGpuDirect2DPortableNative.DcSetTextAntialiasMode(h, (uint)mode)));

    public void SetUnitMode(ProGpuDirect2DUnitMode mode) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "SetUnitMode",
                ProGpuDirect2DPortableNative.DcSetUnitMode(h, (uint)mode)));

    public ProGpuDirect2DUnitMode GetUnitMode()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            uint mode = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "GetUnitMode",
                ProGpuDirect2DPortableNative.DcGetUnitMode(handle, &mode));
            return (ProGpuDirect2DUnitMode)mode;
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void SetPrimitiveBlend(ProGpuDirect2DPrimitiveBlend blend) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "SetPrimitiveBlend",
                ProGpuDirect2DPortableNative.DcSetPrimitiveBlend(h, (uint)blend)));

    public ProGpuDirect2DPrimitiveBlend GetPrimitiveBlend()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            uint blend = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "GetPrimitiveBlend",
                ProGpuDirect2DPortableNative.DcGetPrimitiveBlend(handle, &blend));
            return (ProGpuDirect2DPrimitiveBlend)blend;
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void SetDpi(float dpiX, float dpiY) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "SetDpi",
                ProGpuDirect2DPortableNative.DcSetDpi(h, dpiX, dpiY)));

    public (float DpiX, float DpiY) GetDpi()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            float dpiX = 0;
            float dpiY = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "GetDpi",
                ProGpuDirect2DPortableNative.DcGetDpi(handle, &dpiX, &dpiY));
            return (dpiX, dpiY);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void SetTags(ulong tag1, ulong tag2) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "SetTags",
                ProGpuDirect2DPortableNative.DcSetTags(h, tag1, tag2)));

    public ProGpuDirect2DTags GetTags()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ulong tag1 = 0;
            ulong tag2 = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "GetTags",
                ProGpuDirect2DPortableNative.DcGetTags(handle, &tag1, &tag2));
            return new ProGpuDirect2DTags(tag1, tag2);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void PushAxisAlignedClip(
        ProGpuDirect2DRect clipRect,
        ProGpuDirect2DAntialiasMode antialiasMode = ProGpuDirect2DAntialiasMode.PerPrimitive)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeRect nativeRect =
                ProGpuPortableDirect2DHelpers.ToNativeRect(clipRect);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "PushAxisAlignedClip",
                ProGpuDirect2DPortableNative.DcPushAxisAlignedClip(handle, &nativeRect, (uint)antialiasMode));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void PopAxisAlignedClip() =>
        WithHandle(static h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "PopAxisAlignedClip",
                ProGpuDirect2DPortableNative.DcPopAxisAlignedClip(h)));

    public ProGpuPortableDirect2DLayer CreateLayer(float width = 0.0F, float height = 0.0F)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            nint raw = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DcCreateLayer(handle, width, height, &raw, &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("CreateLayer", status, hr);
            return new ProGpuPortableDirect2DLayer(raw);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void PushLayer(
        ProGpuDirect2DLayerParameters parameters,
        ProGpuPortableDirect2DPathGeometry? geometricMask = null,
        ProGpuPortableDirect2DBrush? opacityBrush = null,
        ProGpuPortableDirect2DLayer? layer = null)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeRect bounds =
                ProGpuPortableDirect2DHelpers.ToNativeRect(parameters.ContentBounds);
            ProGpuDirect2DPortableNative.NativeMatrix3x2 maskMatrix =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(parameters.MaskTransform ?? Matrix3x2.Identity);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "PushLayer",
                ProGpuDirect2DPortableNative.DcPushLayer(
                    handle,
                    &bounds,
                    geometricMask?.DangerousGetHandle() ?? 0,
                    (uint)parameters.MaskAntialiasMode,
                    &maskMatrix,
                    parameters.Opacity,
                    opacityBrush?.DangerousGetHandle() ?? 0,
                    (uint)parameters.Options,
                    layer?.DangerousGetHandle() ?? 0));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void PopLayer() =>
        WithHandle(static h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "PopLayer",
                ProGpuDirect2DPortableNative.DcPopLayer(h)));

    public ProGpuPortableDirect2DBrush CreateSolidColorBrush(
        ProGpuDirect2DColor color,
        float opacity = 1.0F,
        Matrix3x2? transform = null)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeColor nativeColor =
                ProGpuPortableDirect2DHelpers.ToNativeColor(color);
            ProGpuDirect2DPortableNative.NativeMatrix3x2 nativeTransform =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(transform ?? Matrix3x2.Identity);
            nint raw = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DcCreateSolidColorBrush(
                    handle,
                    &nativeColor,
                    opacity,
                    transform.HasValue ? &nativeTransform : null,
                    &raw,
                    &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("CreateSolidColorBrush", status, hr);
            return new ProGpuPortableDirect2DBrush(raw);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DBrush CreateLinearGradientBrush(
        Vector2 startPoint,
        Vector2 endPoint,
        ReadOnlySpan<ProGpuDirect2DGradientStop> stops,
        ProGpuDirect2DExtendMode extendMode = ProGpuDirect2DExtendMode.Clamp,
        bool linearGamma = false,
        float opacity = 1.0F,
        Matrix3x2? transform = null)
    {
        if (stops.IsEmpty)
        {
            throw new ArgumentException("At least one gradient stop is required.", nameof(stops));
        }
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeGradientStop[] nativeStops =
                new ProGpuDirect2DPortableNative.NativeGradientStop[stops.Length];
            for (int i = 0; i < stops.Length; i++)
            {
                nativeStops[i] = new ProGpuDirect2DPortableNative.NativeGradientStop
                {
                    Position = stops[i].Position,
                    Color = ProGpuPortableDirect2DHelpers.ToNativeColor(stops[i].Color)
                };
            }
            ProGpuDirect2DPortableNative.NativeMatrix3x2 nativeTransform =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(transform ?? Matrix3x2.Identity);
            nint raw = 0;
            int hr = 0;
            fixed (ProGpuDirect2DPortableNative.NativeGradientStop* stopPtr = nativeStops)
            {
                ProGpuPortableDirect2DStatus status =
                    ProGpuDirect2DPortableNative.DcCreateLinearGradientBrush(
                        handle,
                        ProGpuPortableDirect2DHelpers.ToNativePoint(startPoint),
                        ProGpuPortableDirect2DHelpers.ToNativePoint(endPoint),
                        stopPtr,
                        (uint)nativeStops.Length,
                        linearGamma ? 1U : 0U,
                        (uint)extendMode,
                        opacity,
                        transform.HasValue ? &nativeTransform : null,
                        &raw,
                        &hr);
                ProGpuPortableDirect2DHelpers.ThrowIfFailed("CreateLinearGradientBrush", status, hr);
                return new ProGpuPortableDirect2DBrush(raw);
            }
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DBrush CreateRadialGradientBrush(
        Vector2 center,
        Vector2 originOffset,
        float radiusX,
        float radiusY,
        ReadOnlySpan<ProGpuDirect2DGradientStop> stops,
        ProGpuDirect2DExtendMode extendMode = ProGpuDirect2DExtendMode.Clamp,
        bool linearGamma = false,
        float opacity = 1.0F,
        Matrix3x2? transform = null)
    {
        if (stops.IsEmpty)
        {
            throw new ArgumentException("At least one gradient stop is required.", nameof(stops));
        }
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeGradientStop[] nativeStops =
                new ProGpuDirect2DPortableNative.NativeGradientStop[stops.Length];
            for (int i = 0; i < stops.Length; i++)
            {
                nativeStops[i] = new ProGpuDirect2DPortableNative.NativeGradientStop
                {
                    Position = stops[i].Position,
                    Color = ProGpuPortableDirect2DHelpers.ToNativeColor(stops[i].Color)
                };
            }
            ProGpuDirect2DPortableNative.NativeMatrix3x2 nativeTransform =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(transform ?? Matrix3x2.Identity);
            nint raw = 0;
            int hr = 0;
            fixed (ProGpuDirect2DPortableNative.NativeGradientStop* stopPtr = nativeStops)
            {
                ProGpuPortableDirect2DStatus status =
                    ProGpuDirect2DPortableNative.DcCreateRadialGradientBrush(
                        handle,
                        ProGpuPortableDirect2DHelpers.ToNativePoint(center),
                        ProGpuPortableDirect2DHelpers.ToNativePoint(originOffset),
                        radiusX,
                        radiusY,
                        stopPtr,
                        (uint)nativeStops.Length,
                        linearGamma ? 1U : 0U,
                        (uint)extendMode,
                        opacity,
                        transform.HasValue ? &nativeTransform : null,
                        &raw,
                        &hr);
                ProGpuPortableDirect2DHelpers.ThrowIfFailed("CreateRadialGradientBrush", status, hr);
                return new ProGpuPortableDirect2DBrush(raw);
            }
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DBitmap CreateBitmap(
        uint pixelWidth,
        uint pixelHeight,
        ReadOnlySpan<byte> pixels,
        uint pitch,
        uint dxgiFormat = 87U,
        uint alphaMode = 1U,
        float dpiX = 96.0F,
        float dpiY = 96.0F,
        ProGpuDirect2DBitmapOptions options = ProGpuDirect2DBitmapOptions.None)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            nint raw = 0;
            int hr = 0;
            fixed (byte* pixelPtr = pixels)
            {
                ProGpuPortableDirect2DStatus status =
                    ProGpuDirect2DPortableNative.DcCreateBitmap(
                        handle,
                        pixelWidth,
                        pixelHeight,
                        pixels.IsEmpty ? null : pixelPtr,
                        pitch,
                        dxgiFormat,
                        alphaMode,
                        dpiX,
                        dpiY,
                        (uint)options,
                        &raw,
                        &hr);
                ProGpuPortableDirect2DHelpers.ThrowIfFailed("CreateBitmap", status, hr);
                return new ProGpuPortableDirect2DBitmap(raw);
            }
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DBitmap CreateBitmapFromEncodedImage(ReadOnlySpan<byte> encodedBytes)
    {
        if (encodedBytes.IsEmpty)
        {
            throw new ArgumentException("Encoded image bytes must not be empty.", nameof(encodedBytes));
        }
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            nint raw = 0;
            int hr = 0;
            fixed (byte* ptr = encodedBytes)
            {
                ProGpuPortableDirect2DStatus status =
                    ProGpuDirect2DPortableNative.DcCreateBitmapFromEncodedImage(
                        handle,
                        ptr,
                        (nuint)encodedBytes.Length,
                        &raw,
                        &hr);
                ProGpuPortableDirect2DHelpers.ThrowIfFailed("CreateBitmapFromEncodedImage", status, hr);
                return new ProGpuPortableDirect2DBitmap(raw);
            }
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DBrush CreateBitmapBrush(
        ProGpuPortableDirect2DBitmap bitmap,
        ProGpuDirect2DBitmapBrushProperties properties = default,
        float opacity = 1.0F,
        Matrix3x2? transform = null)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeMatrix3x2 nativeTransform =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(transform ?? Matrix3x2.Identity);
            nint raw = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DcCreateBitmapBrush(
                    handle,
                    bitmap.DangerousGetHandle(),
                    (uint)properties.ExtendModeX,
                    (uint)properties.ExtendModeY,
                    (uint)properties.InterpolationMode,
                    opacity,
                    transform.HasValue ? &nativeTransform : null,
                    &raw,
                    &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("CreateBitmapBrush", status, hr);
            return new ProGpuPortableDirect2DBrush(raw);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DBrush CreateImageBrush(
        ProGpuPortableDirect2DCommandList commandList,
        ProGpuDirect2DImageBrushProperties properties,
        float opacity = 1.0F,
        Matrix3x2? transform = null)
    {
        ArgumentNullException.ThrowIfNull(commandList);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeRect src =
                ProGpuPortableDirect2DHelpers.ToNativeRect(properties.SourceRectangle);
            ProGpuDirect2DPortableNative.NativeMatrix3x2 nativeTransform =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(transform ?? Matrix3x2.Identity);
            nint raw = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DcCreateImageBrushFromCommandList(
                    handle,
                    commandList.DangerousGetHandle(),
                    &src,
                    (uint)properties.ExtendModeX,
                    (uint)properties.ExtendModeY,
                    (uint)properties.InterpolationMode,
                    opacity,
                    transform.HasValue ? &nativeTransform : null,
                    &raw,
                    &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("CreateImageBrush(CommandList)", status, hr);
            return new ProGpuPortableDirect2DBrush(raw);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DBrush CreateImageBrush(
        ProGpuPortableDirect2DEffect effect,
        ProGpuDirect2DImageBrushProperties properties,
        float opacity = 1.0F,
        Matrix3x2? transform = null)
    {
        ArgumentNullException.ThrowIfNull(effect);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeRect src =
                ProGpuPortableDirect2DHelpers.ToNativeRect(properties.SourceRectangle);
            ProGpuDirect2DPortableNative.NativeMatrix3x2 nativeTransform =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(transform ?? Matrix3x2.Identity);
            nint raw = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DcCreateImageBrushFromEffect(
                    handle,
                    effect.DangerousGetHandle(),
                    &src,
                    (uint)properties.ExtendModeX,
                    (uint)properties.ExtendModeY,
                    (uint)properties.InterpolationMode,
                    opacity,
                    transform.HasValue ? &nativeTransform : null,
                    &raw,
                    &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("CreateImageBrush(Effect)", status, hr);
            return new ProGpuPortableDirect2DBrush(raw);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DCommandList CreateCommandList()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            nint raw = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DcCreateCommandList(handle, &raw, &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("CreateCommandList", status, hr);
            return new ProGpuPortableDirect2DCommandList(raw);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void SetTarget(ProGpuPortableDirect2DCommandList? commandList) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "SetTarget",
                ProGpuDirect2DPortableNative.DcSetTargetCommandList(
                    h,
                    commandList?.DangerousGetHandle() ?? 0)));

    public ProGpuPortableDirect2DEffect CreateEffect(Guid effectClsid)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeGuid guid =
                ProGpuDirect2DPortableNative.NativeGuid.FromGuid(effectClsid);
            nint raw = 0;
            int hr = 0;
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.DcCreateEffect(handle, &guid, &raw, &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed($"CreateEffect({effectClsid:D})", status, hr);
            return new ProGpuPortableDirect2DEffect(raw);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void DrawLine(
        Vector2 point0,
        Vector2 point1,
        ProGpuPortableDirect2DBrush brush,
        float strokeWidth = 1.0F,
        ProGpuPortableDirect2DStrokeStyle? strokeStyle = null)
    {
        ArgumentNullException.ThrowIfNull(brush);
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "DrawLine",
                ProGpuDirect2DPortableNative.DcDrawLine(
                    h,
                    ProGpuPortableDirect2DHelpers.ToNativePoint(point0),
                    ProGpuPortableDirect2DHelpers.ToNativePoint(point1),
                    brush.DangerousGetHandle(),
                    strokeWidth,
                    strokeStyle?.DangerousGetHandle() ?? 0)));
    }

    public void DrawRectangle(
        ProGpuDirect2DRect rect,
        ProGpuPortableDirect2DBrush brush,
        float strokeWidth = 1.0F,
        ProGpuPortableDirect2DStrokeStyle? strokeStyle = null)
    {
        ArgumentNullException.ThrowIfNull(brush);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeRect nativeRect =
                ProGpuPortableDirect2DHelpers.ToNativeRect(rect);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "DrawRectangle",
                ProGpuDirect2DPortableNative.DcDrawRectangle(
                    handle,
                    &nativeRect,
                    brush.DangerousGetHandle(),
                    strokeWidth,
                    strokeStyle?.DangerousGetHandle() ?? 0));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void FillRectangle(ProGpuDirect2DRect rect, ProGpuPortableDirect2DBrush brush)
    {
        ArgumentNullException.ThrowIfNull(brush);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeRect nativeRect =
                ProGpuPortableDirect2DHelpers.ToNativeRect(rect);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "FillRectangle",
                ProGpuDirect2DPortableNative.DcFillRectangle(
                    handle,
                    &nativeRect,
                    brush.DangerousGetHandle()));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void DrawRoundedRectangle(
        ProGpuDirect2DRect rect,
        float radiusX,
        float radiusY,
        ProGpuPortableDirect2DBrush brush,
        float strokeWidth = 1.0F,
        ProGpuPortableDirect2DStrokeStyle? strokeStyle = null)
    {
        ArgumentNullException.ThrowIfNull(brush);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeRect nativeRect =
                ProGpuPortableDirect2DHelpers.ToNativeRect(rect);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "DrawRoundedRectangle",
                ProGpuDirect2DPortableNative.DcDrawRoundedRectangle(
                    handle,
                    &nativeRect,
                    radiusX,
                    radiusY,
                    brush.DangerousGetHandle(),
                    strokeWidth,
                    strokeStyle?.DangerousGetHandle() ?? 0));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void FillRoundedRectangle(
        ProGpuDirect2DRect rect,
        float radiusX,
        float radiusY,
        ProGpuPortableDirect2DBrush brush)
    {
        ArgumentNullException.ThrowIfNull(brush);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeRect nativeRect =
                ProGpuPortableDirect2DHelpers.ToNativeRect(rect);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "FillRoundedRectangle",
                ProGpuDirect2DPortableNative.DcFillRoundedRectangle(
                    handle,
                    &nativeRect,
                    radiusX,
                    radiusY,
                    brush.DangerousGetHandle()));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void DrawEllipse(
        Vector2 center,
        float radiusX,
        float radiusY,
        ProGpuPortableDirect2DBrush brush,
        float strokeWidth = 1.0F,
        ProGpuPortableDirect2DStrokeStyle? strokeStyle = null)
    {
        ArgumentNullException.ThrowIfNull(brush);
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "DrawEllipse",
                ProGpuDirect2DPortableNative.DcDrawEllipse(
                    h,
                    ProGpuPortableDirect2DHelpers.ToNativePoint(center),
                    radiusX,
                    radiusY,
                    brush.DangerousGetHandle(),
                    strokeWidth,
                    strokeStyle?.DangerousGetHandle() ?? 0)));
    }

    public void FillEllipse(
        Vector2 center,
        float radiusX,
        float radiusY,
        ProGpuPortableDirect2DBrush brush)
    {
        ArgumentNullException.ThrowIfNull(brush);
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "FillEllipse",
                ProGpuDirect2DPortableNative.DcFillEllipse(
                    h,
                    ProGpuPortableDirect2DHelpers.ToNativePoint(center),
                    radiusX,
                    radiusY,
                    brush.DangerousGetHandle())));
    }

    public void DrawPathGeometry(
        ProGpuPortableDirect2DPathGeometry path,
        ProGpuPortableDirect2DBrush brush,
        float strokeWidth = 1.0F,
        ProGpuPortableDirect2DStrokeStyle? strokeStyle = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(brush);
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "DrawPathGeometry",
                ProGpuDirect2DPortableNative.DcDrawPathGeometry(
                    h,
                    path.DangerousGetHandle(),
                    brush.DangerousGetHandle(),
                    strokeWidth,
                    strokeStyle?.DangerousGetHandle() ?? 0)));
    }

    public void FillPathGeometry(
        ProGpuPortableDirect2DPathGeometry path,
        ProGpuPortableDirect2DBrush brush,
        ProGpuPortableDirect2DBrush? opacityBrush = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(brush);
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "FillPathGeometry",
                ProGpuDirect2DPortableNative.DcFillPathGeometry(
                    h,
                    path.DangerousGetHandle(),
                    brush.DangerousGetHandle(),
                    opacityBrush?.DangerousGetHandle() ?? 0)));
    }

    public void DrawBitmap(
        ProGpuPortableDirect2DBitmap bitmap,
        ProGpuDirect2DRect? destinationRect = null,
        float opacity = 1.0F,
        ProGpuDirect2DInterpolationMode interpolationMode = ProGpuDirect2DInterpolationMode.Linear,
        ProGpuDirect2DRect? sourceRect = null)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeRect dst =
                destinationRect.HasValue ? ProGpuPortableDirect2DHelpers.ToNativeRect(destinationRect.Value) : default;
            ProGpuDirect2DPortableNative.NativeRect src =
                sourceRect.HasValue ? ProGpuPortableDirect2DHelpers.ToNativeRect(sourceRect.Value) : default;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "DrawBitmap",
                ProGpuDirect2DPortableNative.DcDrawBitmap(
                    handle,
                    bitmap.DangerousGetHandle(),
                    destinationRect.HasValue ? &dst : null,
                    opacity,
                    (uint)interpolationMode,
                    sourceRect.HasValue ? &src : null));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void DrawCommandList(
        ProGpuPortableDirect2DCommandList commandList,
        Vector2? targetOffset = null,
        ProGpuDirect2DRect? imageRect = null,
        ProGpuDirect2DInterpolationMode interpolationMode = ProGpuDirect2DInterpolationMode.Linear,
        ProGpuDirect2DCompositeMode compositeMode = ProGpuDirect2DCompositeMode.SourceOver)
    {
        ArgumentNullException.ThrowIfNull(commandList);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativePoint offset =
                targetOffset.HasValue ? ProGpuPortableDirect2DHelpers.ToNativePoint(targetOffset.Value) : default;
            ProGpuDirect2DPortableNative.NativeRect rect =
                imageRect.HasValue ? ProGpuPortableDirect2DHelpers.ToNativeRect(imageRect.Value) : default;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "DrawCommandList",
                ProGpuDirect2DPortableNative.DcDrawCommandList(
                    handle,
                    commandList.DangerousGetHandle(),
                    targetOffset.HasValue ? &offset : null,
                    imageRect.HasValue ? &rect : null,
                    (uint)interpolationMode,
                    (uint)compositeMode));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void DrawEffect(
        ProGpuPortableDirect2DEffect effect,
        Vector2? targetOffset = null,
        ProGpuDirect2DRect? imageRect = null,
        ProGpuDirect2DInterpolationMode interpolationMode = ProGpuDirect2DInterpolationMode.Linear,
        ProGpuDirect2DCompositeMode compositeMode = ProGpuDirect2DCompositeMode.SourceOver)
    {
        ArgumentNullException.ThrowIfNull(effect);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativePoint offset =
                targetOffset.HasValue ? ProGpuPortableDirect2DHelpers.ToNativePoint(targetOffset.Value) : default;
            ProGpuDirect2DPortableNative.NativeRect rect =
                imageRect.HasValue ? ProGpuPortableDirect2DHelpers.ToNativeRect(imageRect.Value) : default;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "DrawEffect",
                ProGpuDirect2DPortableNative.DcDrawEffect(
                    handle,
                    effect.DangerousGetHandle(),
                    targetOffset.HasValue ? &offset : null,
                    imageRect.HasValue ? &rect : null,
                    (uint)interpolationMode,
                    (uint)compositeMode));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void DrawText(
        string text,
        ProGpuPortableDirect2DFontFace fontFace,
        float fontSize,
        ProGpuDirect2DRect layoutRect,
        ProGpuPortableDirect2DBrush brush,
        ProGpuDirect2DReadingDirection readingDirection = ProGpuDirect2DReadingDirection.LeftToRight,
        ProGpuDirect2DFlowDirection flowDirection = ProGpuDirect2DFlowDirection.TopToBottom,
        ProGpuDirect2DTextAlignment textAlignment = ProGpuDirect2DTextAlignment.Leading,
        ProGpuDirect2DParagraphAlignment paragraphAlignment = ProGpuDirect2DParagraphAlignment.Near,
        bool underline = false,
        bool strikethrough = false,
        ProGpuDirect2DDrawTextOptions options = ProGpuDirect2DDrawTextOptions.None)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(fontFace);
        ArgumentNullException.ThrowIfNull(brush);
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeRect nativeRect =
                ProGpuPortableDirect2DHelpers.ToNativeRect(layoutRect);
            fixed (byte* textPtr = utf8)
            {
                ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                    "DrawText",
                    ProGpuDirect2DPortableNative.DcDrawTextUtf8(
                        handle,
                        textPtr,
                        (nuint)utf8.Length,
                        fontFace.DangerousGetHandle(),
                        fontSize,
                        &nativeRect,
                        brush.DangerousGetHandle(),
                        (uint)readingDirection,
                        (uint)flowDirection,
                        (uint)textAlignment,
                        (uint)paragraphAlignment,
                        underline ? 1 : 0,
                        strikethrough ? 1 : 0,
                        (uint)options));
            }
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ulong GetRequiredSceneSize()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ulong required = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "GetRequiredSceneSize",
                ProGpuDirect2DPortableNative.DcGetRequiredSceneSize(handle, &required));
            return required;
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public byte[] BuildScene()
    {
        ulong required = GetRequiredSceneSize();
        if (required == 0 || required > int.MaxValue)
        {
            throw new InvalidOperationException("No finalized portable Direct2D scene is available.");
        }
        byte[] buffer = new byte[(int)required];
        ulong written = BuildScene(buffer);
        if (written != required)
        {
            Array.Resize(ref buffer, (int)written);
        }
        return buffer;
    }

    public ulong BuildScene(Span<byte> destination)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ulong written = 0;
            int hr = 0;
            fixed (byte* ptr = destination)
            {
                ProGpuPortableDirect2DStatus status =
                    ProGpuDirect2DPortableNative.DcBuildScene(
                        handle,
                        destination.IsEmpty ? null : ptr,
                        (ulong)destination.Length,
                        &written,
                        &hr);
                ProGpuPortableDirect2DHelpers.ThrowIfFailed("BuildScene", status, hr);
                return written;
            }
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DSceneSummary GetSummary()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeSceneSummary summary = default;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "GetSummary",
                ProGpuDirect2DPortableNative.DcGetSummary(handle, &summary));
            return new ProGpuPortableDirect2DSceneSummary(
                summary.SceneId,
                summary.Generation,
                summary.DrawCount,
                summary.HasClear != 0,
                new ProGpuDirect2DColor(
                    summary.ClearColor.R,
                    summary.ClearColor.G,
                    summary.ClearColor.B,
                    summary.ClearColor.A));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    private void WithHandle(Action<nint> action)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            action(handle);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.DcDestroy(handle);
        _ownedDevice?.Dispose();
        _ownedFactory?.Dispose();
        return true;
    }
}

/// <summary>Portable Direct2D brush handle.</summary>
public sealed unsafe class ProGpuPortableDirect2DBrush : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ProGpuPortableDirect2DBrush(nint handle) : base(ownsHandle: true) => SetHandle(handle);

    public void SetOpacity(float opacity)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Brush.SetOpacity",
                ProGpuDirect2DPortableNative.BrushSetOpacity(handle, opacity));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public void SetTransform(Matrix3x2 transform)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeMatrix3x2 native =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(transform);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Brush.SetTransform",
                ProGpuDirect2DPortableNative.BrushSetTransform(handle, &native));
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.BrushDestroy(handle);
        return true;
    }
}

/// <summary>Portable Direct2D 1.1 bitmap handle.</summary>
public sealed unsafe class ProGpuPortableDirect2DBitmap : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ProGpuPortableDirect2DBitmap(nint handle) : base(ownsHandle: true) => SetHandle(handle);

    public (uint Width, uint Height) GetPixelSize()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            uint width = 0;
            uint height = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Bitmap.GetPixelSize",
                ProGpuDirect2DPortableNative.BitmapGetPixelSize(handle, &width, &height));
            return (width, height);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.BitmapDestroy(handle);
        return true;
    }
}

/// <summary>Portable Direct2D 1.1 command list handle.</summary>
public sealed unsafe class ProGpuPortableDirect2DCommandList : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ProGpuPortableDirect2DCommandList(nint handle) : base(ownsHandle: true) => SetHandle(handle);

    public void CloseRecording()
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "CommandList.CloseRecording",
                ProGpuDirect2DPortableNative.CommandListClose(handle, &hr),
                hr);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.CommandListDestroy(handle);
        return true;
    }
}

/// <summary>Portable Direct2D 1.1 effect handle.</summary>
public sealed unsafe class ProGpuPortableDirect2DEffect : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ProGpuPortableDirect2DEffect(nint handle) : base(ownsHandle: true) => SetHandle(handle);

    public void SetInput(uint index, ProGpuPortableDirect2DBitmap? bitmap) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Effect.SetInput(Bitmap)",
                ProGpuDirect2DPortableNative.EffectSetInputBitmap(
                    h, index, bitmap?.DangerousGetHandle() ?? 0)));

    public void SetInput(uint index, ProGpuPortableDirect2DCommandList? commandList) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Effect.SetInput(CommandList)",
                ProGpuDirect2DPortableNative.EffectSetInputCommandList(
                    h, index, commandList?.DangerousGetHandle() ?? 0)));

    public void SetInput(uint index, ProGpuPortableDirect2DEffect? inputEffect) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Effect.SetInput(Effect)",
                ProGpuDirect2DPortableNative.EffectSetInputEffect(
                    h, index, inputEffect?.DangerousGetHandle() ?? 0)));

    public void SetFloat(uint propertyIndex, float value) =>
        WithHandle(h =>
        {
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Effect.SetFloat",
                ProGpuDirect2DPortableNative.EffectSetFloat(h, propertyIndex, value, &hr),
                hr);
        });

    public void SetUInt32(uint propertyIndex, uint value) =>
        WithHandle(h =>
        {
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Effect.SetUInt32",
                ProGpuDirect2DPortableNative.EffectSetUInt32(h, propertyIndex, value, &hr),
                hr);
        });

    public void SetInt32(uint propertyIndex, int value) =>
        WithHandle(h =>
        {
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Effect.SetInt32",
                ProGpuDirect2DPortableNative.EffectSetInt32(h, propertyIndex, value, &hr),
                hr);
        });

    public void SetBool(uint propertyIndex, bool value) =>
        WithHandle(h =>
        {
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Effect.SetBool",
                ProGpuDirect2DPortableNative.EffectSetBool(h, propertyIndex, value ? 1 : 0, &hr),
                hr);
        });

    public void SetVector4(uint propertyIndex, Vector4 value) =>
        WithHandle(h =>
        {
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Effect.SetVector4",
                ProGpuDirect2DPortableNative.EffectSetVector4(
                    h, propertyIndex, value.X, value.Y, value.Z, value.W, &hr),
                hr);
        });

    public void SetMatrix3x2(uint propertyIndex, Matrix3x2 matrix) =>
        WithHandle(h =>
        {
            ProGpuDirect2DPortableNative.NativeMatrix3x2 native =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(matrix);
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Effect.SetMatrix3x2",
                ProGpuDirect2DPortableNative.EffectSetMatrix3x2(h, propertyIndex, &native, &hr),
                hr);
        });

    private void WithHandle(Action<nint> action)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            action(handle);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.EffectDestroy(handle);
        return true;
    }
}

/// <summary>Portable Direct2D 1.1 path geometry handle.</summary>
public sealed unsafe class ProGpuPortableDirect2DPathGeometry : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ProGpuPortableDirect2DPathGeometry(nint handle) : base(ownsHandle: true) => SetHandle(handle);

    public void Open(ProGpuDirect2DFillMode fillMode = ProGpuDirect2DFillMode.Alternate) =>
        WithHandle(h =>
        {
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Path.Open",
                ProGpuDirect2DPortableNative.PathOpen(h, (uint)fillMode, &hr),
                hr);
        });

    public void BeginFigure(Vector2 startPoint, bool filled = true) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Path.BeginFigure",
                ProGpuDirect2DPortableNative.PathBeginFigure(
                    h,
                    ProGpuPortableDirect2DHelpers.ToNativePoint(startPoint),
                    filled ? 1 : 0)));

    public void AddLine(Vector2 point) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Path.AddLine",
                ProGpuDirect2DPortableNative.PathAddLine(
                    h,
                    ProGpuPortableDirect2DHelpers.ToNativePoint(point))));

    public void AddQuadraticBezier(Vector2 control, Vector2 endPoint) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Path.AddQuadraticBezier",
                ProGpuDirect2DPortableNative.PathAddQuadraticBezier(
                    h,
                    ProGpuPortableDirect2DHelpers.ToNativePoint(control),
                    ProGpuPortableDirect2DHelpers.ToNativePoint(endPoint))));

    public void AddCubicBezier(Vector2 control1, Vector2 control2, Vector2 endPoint) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Path.AddCubicBezier",
                ProGpuDirect2DPortableNative.PathAddCubicBezier(
                    h,
                    ProGpuPortableDirect2DHelpers.ToNativePoint(control1),
                    ProGpuPortableDirect2DHelpers.ToNativePoint(control2),
                    ProGpuPortableDirect2DHelpers.ToNativePoint(endPoint))));

    public void EndFigure(bool closed = true) =>
        WithHandle(h =>
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Path.EndFigure",
                ProGpuDirect2DPortableNative.PathEndFigure(h, closed ? 1 : 0)));

    public void CloseSink() =>
        WithHandle(h =>
        {
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Path.CloseSink",
                ProGpuDirect2DPortableNative.PathClose(h, &hr),
                hr);
        });

    public float ComputeLength(Matrix3x2? worldTransform = null)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeMatrix3x2 native =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(worldTransform ?? Matrix3x2.Identity);
            float length = 0;
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Path.ComputeLength",
                ProGpuDirect2DPortableNative.PathComputeLength(
                    handle,
                    worldTransform.HasValue ? &native : null,
                    &length,
                    &hr),
                hr);
            return length;
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    public ProGpuPortableDirect2DPointDescription ComputePointAndSegmentAtLength(
        float length,
        uint startSegment = 0U,
        Matrix3x2? worldTransform = null)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            ProGpuDirect2DPortableNative.NativeMatrix3x2 native =
                ProGpuPortableDirect2DHelpers.ToNativeMatrix(worldTransform ?? Matrix3x2.Identity);
            ProGpuDirect2DPortableNative.NativePointDescription desc = default;
            int hr = 0;
            ProGpuPortableDirect2DHelpers.ThrowIfFailed(
                "Path.ComputePointAndSegmentAtLength",
                ProGpuDirect2DPortableNative.PathComputePointAndSegmentAtLength(
                    handle,
                    length,
                    startSegment,
                    worldTransform.HasValue ? &native : null,
                    &desc,
                    &hr),
                hr);
            return new ProGpuPortableDirect2DPointDescription(
                new Vector2(desc.Point.X, desc.Point.Y),
                new Vector2(desc.UnitTangent.X, desc.UnitTangent.Y),
                desc.EndSegment,
                desc.EndFigure,
                desc.LengthToEndSegment);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    private void WithHandle(Action<nint> action)
    {
        bool added = false;
        try
        {
            DangerousAddRef(ref added);
            action(handle);
        }
        finally
        {
            if (added) DangerousRelease();
        }
    }

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.PathDestroy(handle);
        return true;
    }
}

/// <summary>Portable Direct2D 1.1 stroke style handle.</summary>
public sealed class ProGpuPortableDirect2DStrokeStyle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ProGpuPortableDirect2DStrokeStyle(nint handle) : base(ownsHandle: true) => SetHandle(handle);

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.StrokeStyleDestroy(handle);
        return true;
    }
}

/// <summary>Portable Direct2D layer handle.</summary>
public sealed class ProGpuPortableDirect2DLayer : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ProGpuPortableDirect2DLayer(nint handle) : base(ownsHandle: true) => SetHandle(handle);

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.LayerDestroy(handle);
        return true;
    }
}

/// <summary>Portable DirectWrite-compatible SFNT font face handle.</summary>
public sealed unsafe class ProGpuPortableDirect2DFontFace : SafeHandleZeroOrMinusOneIsInvalid
{
    private ProGpuPortableDirect2DFontFace(nint handle) : base(ownsHandle: true) => SetHandle(handle);

    public static ProGpuPortableDirect2DFontFace CreateFromBytes(
        ReadOnlySpan<byte> fontBytes,
        uint faceIndex = 0U)
    {
        if (fontBytes.IsEmpty)
        {
            throw new ArgumentException("Font bytes must not be empty.", nameof(fontBytes));
        }
        nint raw = 0;
        int hr = 0;
        fixed (byte* ptr = fontBytes)
        {
            ProGpuPortableDirect2DStatus status =
                ProGpuDirect2DPortableNative.FontFaceCreateFromBytes(
                    ptr,
                    (nuint)fontBytes.Length,
                    faceIndex,
                    &raw,
                    &hr);
            ProGpuPortableDirect2DHelpers.ThrowIfFailed("FontFace.CreateFromBytes", status, hr);
            return new ProGpuPortableDirect2DFontFace(raw);
        }
    }

    protected override bool ReleaseHandle()
    {
        ProGpuDirect2DPortableNative.FontFaceDestroy(handle);
        return true;
    }
}
