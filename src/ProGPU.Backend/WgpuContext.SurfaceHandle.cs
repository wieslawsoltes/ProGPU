using Silk.NET.WebGPU;
using ProGPU.Windowing.Abstractions;

namespace ProGPU.Backend;

public unsafe partial class WgpuContext
{
    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="surfaceHandle"/> carries a surface kind and handles
    /// supported by native WebGPU surface creation (or headless offscreen mode).
    /// </summary>
    public static bool IsSurfaceHandleSupported(in ProGpuSurfaceHandle surfaceHandle)
    {
        if (!surfaceHandle.IsValid)
        {
            return false;
        }

        return surfaceHandle.Kind is
            ProGpuSurfaceKind.Headless or
            ProGpuSurfaceKind.Win32 or
            ProGpuSurfaceKind.AppKit or
            ProGpuSurfaceKind.UiKit or
            ProGpuSurfaceKind.MetalLayer or
            ProGpuSurfaceKind.Wayland or
            ProGpuSurfaceKind.Xlib or
            ProGpuSurfaceKind.Xcb or
            ProGpuSurfaceKind.Android;
    }

    /// <summary>
    /// Initializes WebGPU directly from a Silk.NET-free <see cref="ProGpuSurfaceHandle"/>
    /// (for example obtained from <c>ProGPU.Windowing.FerroUI</c>).
    /// When <see cref="ProGpuSurfaceHandle.Kind"/> is <see cref="ProGpuSurfaceKind.Headless"/>,
    /// an offscreen device is initialized without attaching a presentation surface.
    /// </summary>
    public void Initialize(in ProGpuSurfaceHandle surfaceHandle)
    {
        if (!IsSurfaceHandleSupported(in surfaceHandle))
        {
            throw new NotSupportedException(
                $"Surface handle kind '{surfaceHandle.Kind}' (valid={surfaceHandle.IsValid}) is not supported for direct WebGPU initialization.");
        }

        uint width = Math.Max(1u, surfaceHandle.Width);
        uint height = Math.Max(1u, surfaceHandle.Height);

        InitializeNative(
            window: null,
            metalLayer: null,
            androidNativeWindow: null,
            framebufferWidth: width,
            framebufferHeight: height,
            surfaceHandle: surfaceHandle);
    }

    /// <summary>
    /// Asynchronously initializes WebGPU directly from a Silk.NET-free <see cref="ProGpuSurfaceHandle"/>.
    /// </summary>
    public Task InitializeAsync(ProGpuSurfaceHandle surfaceHandle, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Initialize(in surfaceHandle);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Replaces or attaches a presentation surface from a Silk.NET-free <see cref="ProGpuSurfaceHandle"/>
    /// without rebuilding the WebGPU instance, adapter, device, queue, or retained pipelines.
    /// </summary>
    public void AttachSurface(in ProGpuSurfaceHandle surfaceHandle)
    {
        if (!surfaceHandle.IsPresentable || !IsSurfaceHandleSupported(in surfaceHandle))
        {
            throw new ArgumentException(
                $"A valid presentable surface handle is required (kind={surfaceHandle.Kind}, valid={surfaceHandle.IsValid}).",
                nameof(surfaceHandle));
        }

        lock (RenderLock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (Instance == null || Adapter == null || Device == null)
            {
                throw new InvalidOperationException(
                    "The WebGPU device must be initialized before attaching a surface.");
            }

            ReleasePresentationSurfaceCore(waitForDevice: true);
            Surface = CreateSurfaceFromHandle(in surfaceHandle);
            if (Surface == null)
            {
                throw new InvalidOperationException(
                    $"Failed to create a replacement WebGPU Surface from ProGpuSurfaceHandle ({surfaceHandle.Kind}).");
            }

            if (!TryConfigureSwapChain(Math.Max(1u, surfaceHandle.Width), Math.Max(1u, surfaceHandle.Height)))
            {
                throw new InvalidOperationException(
                    $"The attached {surfaceHandle.Kind} WebGPU surface did not expose usable swapchain capabilities.");
            }
        }
    }

    /// <summary>
    /// Creates an additional presentation surface from a Silk.NET-free <see cref="ProGpuSurfaceHandle"/>
    /// while sharing an initialized owner's instance, adapter, device, and queue.
    /// </summary>
    public void InitializeSharedDevice(in ProGpuSurfaceHandle surfaceHandle, WgpuContext deviceOwner)
    {
        ArgumentNullException.ThrowIfNull(deviceOwner);
        if (!surfaceHandle.IsPresentable || !IsSurfaceHandleSupported(in surfaceHandle))
        {
            throw new ArgumentException(
                $"A valid presentable surface handle is required (kind={surfaceHandle.Kind}, valid={surfaceHandle.IsValid}).",
                nameof(surfaceHandle));
        }

        ArgumentNullException.ThrowIfNull(Dx12CompilerOptions);
        Dx12CompilerOptions.Validate();
        ArgumentNullException.ThrowIfNull(NativeBackendOptions);
        NativeBackendOptions.ValidateAdapter(deviceOwner.AdapterBackendType);
        if (_window != null || Instance != null || Surface != null || Device != null)
        {
            throw new InvalidOperationException("The WebGPU context is already initialized.");
        }
        if (deviceOwner.IsDeviceLost)
        {
            throw new WgpuDeviceLostException(
                "Cannot create a shared surface on a lost WebGPU device; resolve its replacement owner first.");
        }
        if (deviceOwner._isDisposed ||
            deviceOwner.Instance == null ||
            deviceOwner.Adapter == null ||
            deviceOwner.Device == null ||
            deviceOwner.Queue == null)
        {
            throw new InvalidOperationException("The shared WebGPU device owner is not initialized.");
        }

        SharedDeviceLifetime sharedDeviceLifetime = deviceOwner._sharedDeviceLifetime?.Acquire()
            ?? throw new InvalidOperationException("The shared WebGPU device lifetime is unavailable.");

        Wgpu = deviceOwner.Wgpu;
        Api = deviceOwner.Api;
        SelectedDx12ShaderCompiler = deviceOwner.SelectedDx12ShaderCompiler;
        _dx12CompilerPaths = deviceOwner._dx12CompilerPaths;
        Instance = deviceOwner.Instance;
        Adapter = deviceOwner.Adapter;
        Device = deviceOwner.Device;
        Queue = deviceOwner.Queue;
        MaxSampledTexturesPerShaderStage = deviceOwner.MaxSampledTexturesPerShaderStage;
        MaxSamplersPerShaderStage = deviceOwner.MaxSamplersPerShaderStage;
        MaxBindGroups = deviceOwner.MaxBindGroups;
        MaxBufferSize = deviceOwner.MaxBufferSize;
        _computeLimits = deviceOwner.ComputeLimits;
        _hitTestExecutionPreference = deviceOwner.HitTestExecutionPreference;
        SupportsReadOnlyAndReadWriteStorageTextures = deviceOwner.SupportsReadOnlyAndReadWriteStorageTextures;
        SupportsTextureFormatsTier1 = deviceOwner.SupportsTextureFormatsTier1;
        SetAdapterSelectionDiagnostics(deviceOwner.AdapterSelectionDiagnostics);
        _deviceResourceDomain = deviceOwner._deviceResourceDomain;
        _deviceLossState = deviceOwner._deviceLossState;
        _sharedDeviceLifetime = sharedDeviceLifetime;
        RenderLock = deviceOwner.RenderLock;

        try
        {
            Surface = CreateSurfaceFromHandle(in surfaceHandle);
            if (Surface == null)
            {
                throw new InvalidOperationException(
                    $"Failed to create a shared-device WebGPU surface from ProGpuSurfaceHandle ({surfaceHandle.Kind}).");
            }

            ConfigureSwapChain(Math.Max(1u, surfaceHandle.Width), Math.Max(1u, surfaceHandle.Height));
        }
        catch
        {
            ReleasePresentationSurfaceCore(waitForDevice: false);
            _sharedDeviceLifetime?.Release();
            _sharedDeviceLifetime = null;
            ClearSharedDeviceReferences();
            throw;
        }
    }

    private Surface* CreateSurfaceFromHandle(in ProGpuSurfaceHandle surfaceHandle)
    {
        switch (surfaceHandle.Kind)
        {
            case ProGpuSurfaceKind.Win32:
            {
                var descriptor = new SurfaceDescriptorFromWindowsHWND
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceDescriptorFromWindowsHwnd },
                    Hinstance = (void*)surfaceHandle.ExtraHandle,
                    Hwnd = (void*)surfaceHandle.WindowHandle,
                };
                var surfaceDescriptor = new SurfaceDescriptor { NextInChain = &descriptor.Chain };
                return Wgpu.InstanceCreateSurface(Instance, &surfaceDescriptor);
            }

            case ProGpuSurfaceKind.AppKit:
            case ProGpuSurfaceKind.UiKit:
            case ProGpuSurfaceKind.MetalLayer:
            {
                nint metalLayer = surfaceHandle.ExtraHandle != nint.Zero
                    ? surfaceHandle.ExtraHandle
                    : surfaceHandle.WindowHandle;
                RegisterNativeMetalLayerHandle(metalLayer);
                var descriptor = new SurfaceDescriptorFromMetalLayer
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceDescriptorFromMetalLayer },
                    Layer = (void*)metalLayer,
                };
                var surfaceDescriptor = new SurfaceDescriptor { NextInChain = &descriptor.Chain };
                return Wgpu.InstanceCreateSurface(Instance, &surfaceDescriptor);
            }

            case ProGpuSurfaceKind.Wayland:
            {
                var descriptor = new SurfaceDescriptorFromWaylandSurface
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceDescriptorFromWaylandSurface },
                    Display = (void*)surfaceHandle.DisplayHandle,
                    Surface = (void*)surfaceHandle.WindowHandle,
                };
                var surfaceDescriptor = new SurfaceDescriptor { NextInChain = &descriptor.Chain };
                return Wgpu.InstanceCreateSurface(Instance, &surfaceDescriptor);
            }

            case ProGpuSurfaceKind.Xlib:
            {
                var descriptor = new SurfaceDescriptorFromXlibWindow
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceDescriptorFromXlibWindow },
                    Display = (void*)surfaceHandle.DisplayHandle,
                    Window = unchecked((uint)(ulong)surfaceHandle.WindowHandle),
                };
                var surfaceDescriptor = new SurfaceDescriptor { NextInChain = &descriptor.Chain };
                return Wgpu.InstanceCreateSurface(Instance, &surfaceDescriptor);
            }

            case ProGpuSurfaceKind.Xcb:
            {
                var descriptor = new SurfaceDescriptorFromXcbWindow
                {
                    Chain = new ChainedStruct { SType = SType.SurfaceDescriptorFromXcbWindow },
                    Connection = (void*)surfaceHandle.DisplayHandle,
                    Window = unchecked((uint)(ulong)surfaceHandle.WindowHandle),
                };
                var surfaceDescriptor = new SurfaceDescriptor { NextInChain = &descriptor.Chain };
                return Wgpu.InstanceCreateSurface(Instance, &surfaceDescriptor);
            }

            case ProGpuSurfaceKind.Android:
                return CreateAndroidSurface((void*)surfaceHandle.WindowHandle);

            case ProGpuSurfaceKind.Headless:
                return null;

            default:
                throw new NotSupportedException(
                    $"WebGPU surface creation is not supported for ProGpuSurfaceKind '{surfaceHandle.Kind}'.");
        }
    }
}
