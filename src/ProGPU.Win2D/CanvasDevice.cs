using System.Collections.Generic;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Backend.Native;
using ProGPU.Scene;
using ProGPU.Scene.Native;
using Silk.NET.WebGPU;
using Windows.Foundation;
using Windows.Graphics.DirectX;

namespace Microsoft.Graphics.Canvas;

/// <summary>
/// Cross-platform Win2D device whose portable drawing path targets the ProGPU
/// native C++ WebGPU renderer when available and falls back cleanly to the
/// managed ProGPU WebGPU compositor across Dawn, Browser, and HDR target formats.
/// </summary>
public sealed class CanvasDevice : ICanvasResourceCreator, IDisposable
{
    private static readonly object SharedLock = new();
    private static CanvasDevice? s_sharedDevice;
    private static CanvasDevice? s_sharedSoftwareDevice;
    private static CanvasDeviceDebugLevel s_debugLevel = CanvasDeviceDebugLevel.None;
    private static long s_sceneId;

    private readonly bool _ownsContext;
    private readonly bool _forceSoftwareRenderer;
    private readonly object _renderLock = new();
    private readonly Dictionary<TextureFormat, NativeCompositor> _nativeCompositors = new();
    private readonly Dictionary<TextureFormat, Compositor> _managedCompositors = new();
    private int _pixelConversionMode;
    private int _lastPixelConversionPath;
    private ulong _maximumCacheSize = 128UL * 1024UL * 1024UL;
    private bool _nativeCompositorUnavailable;
    private bool _isLost;
    private bool _isDisposed;

    public CanvasDevice()
        : this(forceSoftwareRenderer: false)
    {
    }

    public CanvasDevice(bool forceSoftwareRenderer)
        : this(CreateContext(), ownsContext: true, forceSoftwareRenderer)
    {
    }

    private CanvasDevice(
        WgpuContext context,
        bool ownsContext,
        bool forceSoftwareRenderer)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.IsInitialized || context.IsDisposed)
        {
            throw new ArgumentException(
                "CanvasDevice requires a live initialized WebGPU context.",
                nameof(context));
        }

        Context = context;
        _ownsContext = ownsContext;
        _forceSoftwareRenderer = forceSoftwareRenderer;
    }

    public event TypedEventHandler<CanvasDevice, object>? DeviceLost;

    public static CanvasDeviceDebugLevel DebugLevel
    {
        get => s_debugLevel;
        set
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            s_debugLevel = value;
        }
    }

    public CanvasDevice Device => this;

    public WgpuContext Context { get; }

    public bool ForceSoftwareRenderer => _forceSoftwareRenderer;

    public bool LowPower => _forceSoftwareRenderer;

    public ulong MaximumCacheSize
    {
        get
        {
            ThrowIfDisposed();
            return _maximumCacheSize;
        }
        set
        {
            ThrowIfDisposed();
            _maximumCacheSize = value;
        }
    }

    public int MaximumBitmapSizeInPixels =>
        CanvasContract.MaximumBitmapSizeInPixels;

    public ProGpuCanvasExecutionPath ExecutionPath =>
        Context.BackendKind == WgpuBackendKind.SilkNative
            ? ProGpuCanvasExecutionPath.NativeCppWebGpu
            : ProGpuCanvasExecutionPath.ManagedWebGpu;

    public ProGpuCanvasCpuConversionMode PixelConversionMode
    {
        get => (ProGpuCanvasCpuConversionMode)Volatile.Read(
            ref _pixelConversionMode);
        set
        {
            if (value is < ProGpuCanvasCpuConversionMode.Automatic or
                > ProGpuCanvasCpuConversionMode.ScalarReference)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            Volatile.Write(ref _pixelConversionMode, (int)value);
        }
    }

    public ProGpuCanvasCpuConversionPath LastPixelConversionPath =>
        (ProGpuCanvasCpuConversionPath)Volatile.Read(
            ref _lastPixelConversionPath);

    public bool IsDisposed => _isDisposed;

    public static CanvasDevice GetSharedDevice() =>
        GetSharedDevice(forceSoftwareRenderer: false);

    public static CanvasDevice GetSharedDevice(bool forceSoftwareRenderer)
    {
        lock (SharedLock)
        {
            if (forceSoftwareRenderer)
            {
                if (s_sharedSoftwareDevice is not { IsDisposed: false, _isLost: false })
                {
                    s_sharedSoftwareDevice = new CanvasDevice(forceSoftwareRenderer: true);
                }
                return s_sharedSoftwareDevice;
            }

            if (s_sharedDevice is not { IsDisposed: false, _isLost: false })
            {
                s_sharedDevice = new CanvasDevice(forceSoftwareRenderer: false);
            }

            return s_sharedDevice;
        }
    }

    public static CanvasDevice FromContext(WgpuContext context) =>
        new(context, ownsContext: false, forceSoftwareRenderer: false);

    public bool IsPixelFormatSupported(DirectXPixelFormat pixelFormat)
    {
        ThrowIfDisposed();
        return CanvasContract.IsFormatSupported(pixelFormat);
    }

    public bool IsBufferPrecisionSupported(CanvasBufferPrecision bufferPrecision)
    {
        ThrowIfDisposed();
        return Enum.IsDefined(bufferPrecision);
    }

    public bool IsDeviceLost(int hresult)
    {
        if (_isLost)
        {
            return true;
        }

        const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
        const int DxgiErrorDeviceHung = unchecked((int)0x887A0006);
        const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);
        const int DxgiErrorDriverInternalError = unchecked((int)0x887A0020);
        const int D2dErrRecreateTarget = unchecked((int)0x8899000C);
        return hresult is
            DxgiErrorDeviceRemoved or
            DxgiErrorDeviceHung or
            DxgiErrorDeviceReset or
            DxgiErrorDriverInternalError or
            D2dErrRecreateTarget;
    }

    public void RaiseDeviceLost()
    {
        ThrowIfDisposed();
        lock (_renderLock)
        {
            if (_isLost)
            {
                return;
            }
            _isLost = true;
            DisposeCompositorsLocked();
        }
        DeviceLost?.Invoke(this, new object());
    }

    public void Trim()
    {
        ThrowIfDisposed();
        lock (_renderLock)
        {
            DisposeCompositorsLocked();
        }
    }

    internal ulong AllocateSceneId()
    {
        ThrowIfDisposed();
        ulong value = checked((ulong)Interlocked.Increment(ref s_sceneId));
        return value == 0U
            ? checked((ulong)Interlocked.Increment(ref s_sceneId))
            : value;
    }

    internal void RecordPixelConversionPath(
        ProGpuCanvasCpuConversionPath path) =>
        Volatile.Write(ref _lastPixelConversionPath, (int)path);

    internal ProGpuCanvasRenderMetrics Render(
        GpuPicture picture,
        GpuTexture target,
        float dpi,
        ulong sceneId,
        ulong generation,
        Vector4 clearColor,
        bool preserveTarget)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(picture);
        ArgumentNullException.ThrowIfNull(target);
        if (!ReferenceEquals(target.Context, Context))
        {
            throw new ArgumentException(
                "Canvas resources must remain in one WebGPU device domain.",
                nameof(target));
        }

        float dpiScale = dpi / CanvasContract.DefaultDpi;
        TextureFormat targetFormat = target.Format;

        bool tryNative = !_nativeCompositorUnavailable &&
            Context.BackendKind == WgpuBackendKind.SilkNative &&
            CanvasContract.IsNativeCompositorSupportedFormat(targetFormat);
        if (tryNative &&
            GpuPictureNativeSceneCompiler.TryCompile(
                picture,
                sceneId,
                generation,
                new NativePictureCompileOptions(dpiScale),
                out NativeCompiledPicture? compiled,
                out _) &&
            compiled is not null)
        {
            lock (_renderLock)
            {
                NativeCompositor? compositor = null;
                if (!_nativeCompositorUnavailable &&
                    !_nativeCompositors.TryGetValue(targetFormat, out compositor))
                {
                    try
                    {
                        compositor = new NativeCompositor(Context, targetFormat);
                        _nativeCompositors.Add(targetFormat, compositor);
                    }
                    catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
                    {
                        _nativeCompositorUnavailable = true;
                        compositor = null;
                    }
                }

                if (compositor is not null)
                {
                    NativeSceneUpdateMetrics update = compositor.UpdateScene(compiled);
                    if (update.ValidationError != NativeSceneValidationError.None)
                    {
                        throw new InvalidOperationException(
                            $"The native Canvas scene was rejected: {update}.");
                    }

                    NativeSceneFrameMetrics frame = preserveTarget
                        ? compositor.RenderScenePreservingTarget(
                            target,
                            dpiScale,
                            sceneId,
                            generation,
                            clearColor)
                        : compositor.RenderScene(
                            target,
                            dpiScale,
                            sceneId,
                            generation,
                            clearColor);
                    return new ProGpuCanvasRenderMetrics(
                        ProGpuCanvasExecutionPath.NativeCppWebGpu,
                        compiled.SourceCommandCount,
                        compiled.NativeCommandCount,
                        compiled.NativeDrawCount,
                        frame.SubmissionCount,
                        frame.DrawCallCount,
                        frame.PayloadHash);
                }
            }
        }

        // Portable managed WebGPU compositor fallback for Dawn, Browser, HDR formats,
        // or commands outside the native semantic ABI subset (e.g. vertex meshes / custom blends).
        lock (_renderLock)
        {
            if (!_managedCompositors.TryGetValue(targetFormat, out Compositor? managed))
            {
                managed = new Compositor(Context, targetFormat);
                _managedCompositors.Add(targetFormat, managed);
            }

            if (!preserveTarget)
            {
                GpuTextureClearer.Clear(
                    target,
                    new Silk.NET.WebGPU.Color(
                        clearColor.X,
                        clearColor.Y,
                        clearColor.Z,
                        clearColor.W));
            }

            var visual = new DrawingVisual();
            visual.Context.DrawPicture(picture);
            managed.PreserveTarget = true;
            uint logicalWidth = Math.Max(1U, (uint)MathF.Round(target.Width / dpiScale));
            uint logicalHeight = Math.Max(1U, (uint)MathF.Round(target.Height / dpiScale));
            unsafe
            {
                managed.RenderScene(
                    visual,
                    logicalWidth,
                    logicalHeight,
                    target.Width,
                    target.Height,
                    dpiScale,
                    target.ViewPtr);
            }

            int cmdCount = picture.Commands.Length;
            return new ProGpuCanvasRenderMetrics(
                ProGpuCanvasExecutionPath.ManagedWebGpu,
                cmdCount,
                cmdCount,
                cmdCount,
                1UL,
                (uint)cmdCount,
                0UL);
        }
    }

    private static WgpuContext CreateContext()
    {
        var context = new WgpuContext();
        try
        {
            context.Initialize(window: null);
            return context;
        }
        catch
        {
            context.Dispose();
            throw;
        }
    }

    private void DisposeCompositorsLocked()
    {
        foreach (NativeCompositor compositor in _nativeCompositors.Values)
        {
            compositor.Dispose();
        }
        _nativeCompositors.Clear();

        foreach (Compositor managed in _managedCompositors.Values)
        {
            managed.Dispose();
        }
        _managedCompositors.Clear();
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasDevice));
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        lock (_renderLock)
        {
            if (_isDisposed)
            {
                return;
            }

            DisposeCompositorsLocked();
            if (_ownsContext)
            {
                Context.Dispose();
            }
            _isDisposed = true;
        }
        GC.SuppressFinalize(this);
    }
}
