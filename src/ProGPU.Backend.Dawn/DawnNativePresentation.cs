using ProGPU.Backend;
using System.Runtime.InteropServices;
using SW = Silk.NET.WebGPU;
using W = WebGpuSharp;
using WebGpuSharp.FFI;

namespace ProGPU.Backend.Dawn;

public sealed unsafe partial class DawnGpuContext
{
    /// <summary>
    /// Creates a Dawn device selected against the supplied native presentation
    /// surface.
    /// </summary>
    /// <remarks>
    /// Startup performs one adapter request, one device request, and one
    /// surface-capability query. It allocates no full-frame pixel storage and
    /// keeps presentation on D3D12 (Win32) or Vulkan (Xlib/Wayland).
    /// </remarks>
    public static DawnGpuContext CreateNativePresentation(
        DawnNativeWindowSource source) =>
        CreateNativePresentation(
            source,
            forceFallbackAdapter: WgpuAdapterSelectionPolicy.ReadForceFallbackAdapterFromEnvironment(),
            softwareDriverPreference: WgpuAdapterSelectionPolicy.ReadSoftwareDriverPreferenceFromEnvironment());

    public static DawnGpuContext CreateNativePresentation(
        DawnNativeWindowSource source,
        bool forceFallbackAdapter,
        WgpuSoftwareDriverPreference softwareDriverPreference = WgpuSoftwareDriverPreference.Auto)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (forceFallbackAdapter && softwareDriverPreference == WgpuSoftwareDriverPreference.DisallowSoftware)
        {
            throw new NotSupportedException(
                "ForceFallbackAdapter cannot be combined with WgpuSoftwareDriverPreference.DisallowSoftware.");
        }

        W.InstanceFeatureName timedWaitAny =
            W.InstanceFeatureName.TimedWaitAny;
        var instanceDescriptor = new InstanceDescriptorFFI
        {
            RequiredFeatureCount = 1,
            RequiredFeatures = &timedWaitAny
        };
        InstanceHandle instance =
            WebGPU_FFI.CreateInstance(&instanceDescriptor);
        if (instance == InstanceHandle.Null)
        {
            throw new InvalidOperationException(
                "Could not create a Dawn instance.");
        }

        SurfaceHandle compatibilitySurface = SurfaceHandle.Null;
        AdapterHandle adapter = AdapterHandle.Null;
        DeviceHandle device = DeviceHandle.Null;
        QueueHandle queue = QueueHandle.Null;
        DeviceLossCallbackState? deviceLossState = null;
        GCHandle deviceLossStateHandle = default;
        WgpuContext? context = null;
        DawnDeviceLifetime? lifetime = null;
        try
        {
            compatibilitySurface = source.CreateSurface(instance);
            if (compatibilitySurface == SurfaceHandle.Null)
            {
                throw new NotSupportedException(
                    "Dawn could not create the native window surface.");
            }

            adapter = RequestPresentationAdapter(
                instance,
                source.BackendType,
                compatibilitySurface,
                source.BackendName,
                forceFallbackAdapter);
            string adapterName = source.BackendName;
            string adapterDescription = string.Empty;
            SW.AdapterType adapterType = SW.AdapterType.Unknown;
            uint vendorId = 0;
            uint deviceId = 0;
            var information = new AdapterInfoFFI();
            try
            {
                if (adapter.GetInfo(&information) == W.Status.Success)
                {
                    adapterType = information.AdapterType switch
                    {
                        W.AdapterType.DiscreteGPU => SW.AdapterType.DiscreteGpu,
                        W.AdapterType.IntegratedGPU => SW.AdapterType.IntegratedGpu,
                        W.AdapterType.CPU => SW.AdapterType.Cpu,
                        _ => SW.AdapterType.Unknown
                    };
                    string queriedName = Message(information.Device);
                    if (!string.IsNullOrEmpty(queriedName))
                    {
                        adapterName = queriedName;
                    }
                    adapterDescription = Message(information.Description);
                    vendorId = information.VendorID;
                    deviceId = information.DeviceID;
                }
            }
            finally
            {
                WebGPU_FFI.AdapterInfoFreeMembers(information);
            }
            WgpuAdapterSelectionPolicy.ValidateSelectedAdapter(
                adapterType,
                adapterName,
                adapterDescription,
                forceFallbackAdapter,
                softwareDriverPreference);
            NativeSurfaceCapabilities capabilities =
                QuerySurfaceCapabilities(
                    compatibilitySurface,
                    adapter);
            W.TextureFormat format =
                SelectSurfaceFormat(capabilities.Formats);
            // Adapter compatibility is resolved. Retire this temporary surface
            // before transferring the device chain or publishing the context.
            SurfaceHandle selectedSurface = compatibilitySurface;
            compatibilitySurface = SurfaceHandle.Null;
            selectedSurface.Release();

            Span<W.FeatureName> requiredFeatures =
                stackalloc W.FeatureName[5];
            int featureCount = 0;
            if (format == W.TextureFormat.BGRA8Unorm &&
                adapter.HasFeature(W.FeatureName.BGRA8UnormStorage))
            {
                requiredFeatures[featureCount++] =
                    W.FeatureName.BGRA8UnormStorage;
            }
            if (source.Kind == DawnNativeWindowKind.Win32 &&
                adapter.HasFeature(
                    DawnSharedTextureMemoryFeatures
                        .SharedTextureMemoryDXGISharedHandle))
            {
                requiredFeatures[featureCount++] =
                    DawnSharedTextureMemoryFeatures
                        .SharedTextureMemoryDXGISharedHandle;
            }
            if (source.Kind == DawnNativeWindowKind.Win32 &&
                adapter.HasFeature(
                    DawnSharedTextureMemoryFeatures
                        .SharedFenceDXGISharedHandle))
            {
                requiredFeatures[featureCount++] =
                    DawnSharedTextureMemoryFeatures
                        .SharedFenceDXGISharedHandle;
            }
            if (source.Kind == DawnNativeWindowKind.Android &&
                adapter.HasFeature(
                    DawnSharedTextureMemoryFeatures
                        .SharedTextureMemoryAHardwareBuffer))
            {
                requiredFeatures[featureCount++] =
                    DawnSharedTextureMemoryFeatures
                        .SharedTextureMemoryAHardwareBuffer;
            }
            if (source.Kind == DawnNativeWindowKind.Android &&
                adapter.HasFeature(
                    DawnSharedTextureMemoryFeatures
                        .SharedFenceSyncFD))
            {
                requiredFeatures[featureCount++] =
                    DawnSharedTextureMemoryFeatures
                        .SharedFenceSyncFD;
            }
            if ((source.Kind is
                     DawnNativeWindowKind.Xlib or
                     DawnNativeWindowKind.Wayland) &&
                adapter.HasFeature(
                    DawnSharedTextureMemoryFeatures
                        .SharedTextureMemoryDmaBuf))
            {
                requiredFeatures[featureCount++] =
                    DawnSharedTextureMemoryFeatures
                        .SharedTextureMemoryDmaBuf;
            }
            if ((source.Kind is
                     DawnNativeWindowKind.Xlib or
                     DawnNativeWindowKind.Wayland) &&
                adapter.HasFeature(
                    DawnSharedTextureMemoryFeatures
                        .SharedFenceSyncFD))
            {
                requiredFeatures[featureCount++] =
                    DawnSharedTextureMemoryFeatures
                        .SharedFenceSyncFD;
            }
            if (source.Kind == DawnNativeWindowKind.MetalLayer)
            {
                if (!adapter.HasFeature(
                        DawnSharedTextureMemoryFeatures
                            .SharedTextureMemoryIOSurface) ||
                    !adapter.HasFeature(
                        DawnSharedTextureMemoryFeatures
                            .SharedFenceMTLSharedEvent))
                {
                    throw new NotSupportedException(
                        "The Dawn Metal adapter does not expose IOSurface shared memory and MTLSharedEvent synchronization.");
                }
                requiredFeatures[featureCount++] =
                    DawnSharedTextureMemoryFeatures
                        .SharedTextureMemoryIOSurface;
                requiredFeatures[featureCount++] =
                    DawnSharedTextureMemoryFeatures
                        .SharedFenceMTLSharedEvent;
            }
            bool supportsTextureFormatsTier1 =
                adapter.HasFeature(
                    W.FeatureName.TextureFormatsTier1);
            if (supportsTextureFormatsTier1)
            {
                requiredFeatures[featureCount++] =
                    W.FeatureName.TextureFormatsTier1;
            }

            device = RequestDevice(
                instance,
                adapter,
                requiredFeatures[..featureCount],
                out deviceLossState,
                out deviceLossStateHandle);
            queue = device.GetQueue();
            if (queue == QueueHandle.Null)
            {
                throw new InvalidOperationException(
                    "Dawn did not return a default queue.");
            }

            var limits = new W.Limits();
            if (device.GetLimits(&limits) != W.Status.Success)
            {
                throw new InvalidOperationException(
                    "Could not query Dawn device limits.");
            }

            lifetime = new DawnDeviceLifetime(new NativeLifetime(
                instance, adapter, device, queue, deviceLossStateHandle));
            InstanceHandle ownedInstance = instance;
            AdapterHandle ownedAdapter = adapter;
            DeviceHandle ownedDevice = device;
            QueueHandle ownedQueue = queue;
            instance = InstanceHandle.Null;
            adapter = AdapterHandle.Null;
            device = DeviceHandle.Null;
            queue = QueueHandle.Null;
            deviceLossStateHandle = default;
            context = new WgpuContext
            {
                ComputeLimits = DawnDeviceLimits.ToComputeLimits(limits)
            };
            var api = new DawnWebGpuApi();
            var result = new DawnGpuContext(context, ownedInstance, ownedAdapter, ownedDevice, ownedQueue);
            deviceLossState.Bind(context);
            if (context.IsDeviceLost)
                throw new InvalidOperationException("The requested Dawn device was lost during creation.");
            context.InitializeExternalNativeDevice(
                api,
                lifetime,
                (SW.Device*)ownedDevice.GetAddress(),
                (SW.Queue*)ownedQueue.GetAddress(),
                ToSilkFormat(format),
                maxSampledTexturesPerShaderStage:
                    limits.MaxSampledTexturesPerShaderStage,
                maxSamplersPerShaderStage:
                    limits.MaxSamplersPerShaderStage,
                maxBindGroups: limits.MaxBindGroups,
                maxBufferSize: limits.MaxBufferSize,
                supportsTextureFormatsTier1:
                    supportsTextureFormatsTier1,
                adapterBackendType:
                    ToSilkBackendType(source.BackendType),
                adapterName: adapterName,
                adapterType: adapterType,
                adapterDriverDescription: adapterDescription,
                adapterVendorId: vendorId,
                adapterDeviceId: deviceId);
            if (context.IsDeviceLost)
                throw new InvalidOperationException("The requested Dawn device was lost during initialization.");
            lifetime = null;
            context = null;
            return result;
        }
        catch
        {
            if (compatibilitySurface != SurfaceHandle.Null)
            {
                SurfaceHandle abandonedSurface = compatibilitySurface;
                compatibilitySurface = SurfaceHandle.Null;
                try { abandonedSurface.Release(); } catch { }
            }
            try { context?.Dispose(); } catch { }
            try { lifetime?.Dispose(); } catch { }
            try { if (queue != QueueHandle.Null) queue.Release(); } catch { }
            try
            {
                if (device != DeviceHandle.Null)
                {
                    try { device.Destroy(); }
                    finally { device.Release(); }
                }
            }
            catch { }
            try { if (adapter != AdapterHandle.Null) adapter.Release(); } catch { }
            try { if (instance != InstanceHandle.Null) instance.Release(); } catch { }
            if (deviceLossStateHandle.IsAllocated) deviceLossStateHandle.Free();
            throw;
        }
    }

    public DawnNativePresentationSurface CreatePresentationSurface(
        DawnNativeWindowSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Context.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(DawnGpuContext));
        }
        if (ToSilkBackendType(source.BackendType) !=
            Context.AdapterBackendType)
        {
            throw new InvalidOperationException(
                "The native surface backend does not match the Dawn adapter.");
        }

        SurfaceHandle surface = source.CreateSurface(Instance);
        if (surface == SurfaceHandle.Null)
        {
            throw new NotSupportedException(
                "Dawn could not create the native presentation surface.");
        }
        try
        {
            NativeSurfaceCapabilities capabilities =
                QuerySurfaceCapabilities(surface, Adapter);
            W.TextureFormat format =
                ToWebGpuSharpFormat(Context.SwapChainFormat);
            if (!capabilities.Formats.Contains(format))
            {
                throw new NotSupportedException(
                    $"The native surface does not support the Dawn device format {format}.");
            }
            W.CompositeAlphaMode alphaMode =
                SelectAlphaMode(
                    capabilities.AlphaModes,
                    source.BackendType);
            return new DawnNativePresentationSurface(
                this,
                surface,
                format,
                alphaMode,
                capabilities.PresentModes,
                capabilities.Formats);
        }
        catch
        {
            surface.Release();
            throw;
        }
    }

    /// <summary>
    /// Attaches a Dawn-owned swapchain surface to the ordinary ProGPU context,
    /// keeping presentation and external-memory import on the same device.
    /// </summary>
    public void AttachNativePresentation(
        DawnNativeWindowSource source,
        uint width,
        uint height)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Context.Surface != null)
        {
            throw new InvalidOperationException(
                "A native presentation surface is already attached.");
        }
        if (Context.Api is not DawnWebGpuApi api)
        {
            throw new InvalidOperationException(
                "The context does not use the exact-ABI Dawn API.");
        }

        DawnNativePresentationSurface presentation =
            CreatePresentationSurface(source);
        bool attachedToApi = false;
        try
        {
            SW.Surface* surface =
                api.AttachPresentationSurface(presentation);
            attachedToApi = true;
            Context.AttachExternalNativePresentationSurface(
                surface,
                presentation.Format,
                width,
                height);
        }
        catch
        {
            if (attachedToApi)
            {
                api.SurfaceRelease(presentation.SilkSurface);
            }
            else
            {
                presentation.Dispose();
            }
            throw;
        }
    }

    private static AdapterHandle RequestPresentationAdapter(
        InstanceHandle instance,
        W.BackendType backendType,
        SurfaceHandle compatibleSurface,
        string backendName,
        bool forceFallbackAdapter = false)
    {
        var options = new RequestAdapterOptionsFFI
        {
            BackendType = backendType,
            ForceFallbackAdapter = forceFallbackAdapter,
            PowerPreference = W.PowerPreference.HighPerformance,
            CompatibleSurface = compatibleSurface
        };
        return RequestOwnedAdapter(instance, options, $"request a {backendName} adapter");
    }

    internal static NativeSurfaceCapabilities QuerySurfaceCapabilities(
        SurfaceHandle surface,
        AdapterHandle adapter)
    {
        var capabilities = new SurfaceCapabilitiesFFI();
        try
        {
            W.Status status =
                surface.GetCapabilities(
                    adapter,
                    ref capabilities);
            if (status != W.Status.Success)
            {
                throw new NotSupportedException(
                    "Dawn could not query native surface capabilities.");
            }
            if (capabilities.PresentModeCount == 0 || capabilities.PresentModes == null)
            {
                throw new NotSupportedException(
                    "The Dawn surface advertises no presentation modes.");
            }

            var formats = new W.TextureFormat[
                checked((int)capabilities.FormatCount)];
            var alphaModes = new W.CompositeAlphaMode[
                checked((int)capabilities.AlphaModeCount)];
            var presentModes = new W.PresentMode[
                checked((int)capabilities.PresentModeCount)];
            for (int index = 0; index < formats.Length; index++)
            {
                formats[index] = capabilities.Formats[index];
            }
            for (int index = 0; index < alphaModes.Length; index++)
            {
                alphaModes[index] = capabilities.AlphaModes[index];
            }
            for (int index = 0; index < presentModes.Length; index++)
            {
                presentModes[index] = capabilities.PresentModes[index];
            }
            if ((capabilities.Usages &
                 W.TextureUsage.RenderAttachment) == 0)
            {
                throw new NotSupportedException(
                    "The Dawn surface cannot be used as a render attachment.");
            }
            return new NativeSurfaceCapabilities(
                formats,
                alphaModes,
                presentModes);
        }
        finally
        {
            WebGPU_FFI.SurfaceCapabilitiesFreeMembers(
                capabilities);
        }
    }

    internal static W.TextureFormat SelectSurfaceFormat(
        IReadOnlyList<W.TextureFormat> formats,
        SwapChainColorConfiguration? colorConfiguration = null)
    {
        if (colorConfiguration is not null &&
            colorConfiguration.Preset != SwapChainColorPreset.LegacySrgb)
        {
            var silkList = new SW.TextureFormat[formats.Count];
            int count = 0;
            for (int i = 0; i < formats.Count; i++)
            {
                if (TryToSilkFormat(formats[i], out var silkFmt))
                {
                    silkList[count++] = silkFmt;
                }
            }
            if (count > 0)
            {
                SW.TextureFormat selected = SwapChainColorNegotiator.ChooseSurfaceFormat(
                    silkList.AsSpan(0, count),
                    colorConfiguration);
                return ToWebGpuSharpFormat(selected);
            }
        }

        if (formats.Contains(W.TextureFormat.BGRA8Unorm))
        {
            return W.TextureFormat.BGRA8Unorm;
        }
        if (formats.Contains(W.TextureFormat.RGBA8Unorm))
        {
            return W.TextureFormat.RGBA8Unorm;
        }
        throw new NotSupportedException(
            "The Dawn surface exposes neither BGRA8Unorm nor RGBA8Unorm.");
    }

    internal static W.PredefinedColorSpace ResolveDawnColorSpace(
        ProGpuColorSpace outputColorSpace,
        bool isLinearFormat)
    {
        ArgumentNullException.ThrowIfNull(outputColorSpace);
        if (isLinearFormat)
        {
            return outputColorSpace.Gamut is ColorGamut.DisplayP3 or ColorGamut.Rec2020
                ? W.PredefinedColorSpace.DisplayP3Linear
                : W.PredefinedColorSpace.SRGBLinear;
        }

        return outputColorSpace.Gamut is ColorGamut.DisplayP3 or ColorGamut.Rec2020
            ? W.PredefinedColorSpace.DisplayP3
            : W.PredefinedColorSpace.SRGB;
    }

    internal static W.ToneMappingMode ResolveDawnToneMappingMode(
        bool isHdrActive,
        bool isLinearFormat) =>
        isHdrActive && isLinearFormat
            ? W.ToneMappingMode.Extended
            : W.ToneMappingMode.Standard;

    internal static W.CompositeAlphaMode SelectAlphaMode(
        IReadOnlyList<W.CompositeAlphaMode> modes,
        W.BackendType backendType)
    {
        if (backendType == W.BackendType.Vulkan)
        {
            if (modes.Contains(W.CompositeAlphaMode.Opaque))
            {
                return W.CompositeAlphaMode.Opaque;
            }
            // SwiftShader on Android (the emulator) advertises only Inherit: the
            // platform's own composition, opaque for a SurfaceView.
            if (modes.Count == 1 && modes[0] == W.CompositeAlphaMode.Inherit)
            {
                return W.CompositeAlphaMode.Inherit;
            }
            throw new NotSupportedException(
                "The Dawn Vulkan surface does not expose the required opaque " +
                $"alpha mode. Advertised modes: {string.Join(", ", modes)}.");
        }
        if (modes.Contains(W.CompositeAlphaMode.Premultiplied))
        {
            return W.CompositeAlphaMode.Premultiplied;
        }
        if (modes.Contains(W.CompositeAlphaMode.Opaque))
        {
            return W.CompositeAlphaMode.Opaque;
        }
        if (modes.Contains(W.CompositeAlphaMode.Inherit))
        {
            return W.CompositeAlphaMode.Inherit;
        }
        if (modes.Count > 0)
        {
            return modes[0];
        }
        throw new NotSupportedException(
            "The Dawn surface exposes no composite alpha mode.");
    }

    internal static bool TryToSilkFormat(
        W.TextureFormat format,
        out SW.TextureFormat silkFormat)
    {
        switch (format)
        {
            case W.TextureFormat.BGRA8Unorm:
                silkFormat = SW.TextureFormat.Bgra8Unorm;
                return true;
            case W.TextureFormat.BGRA8UnormSrgb:
                silkFormat = SW.TextureFormat.Bgra8UnormSrgb;
                return true;
            case W.TextureFormat.RGBA8Unorm:
                silkFormat = SW.TextureFormat.Rgba8Unorm;
                return true;
            case W.TextureFormat.RGBA8UnormSrgb:
                silkFormat = SW.TextureFormat.Rgba8UnormSrgb;
                return true;
            case W.TextureFormat.RGB10A2Unorm:
                silkFormat = SW.TextureFormat.Rgb10A2Unorm;
                return true;
            case W.TextureFormat.RGBA16Float:
                silkFormat = SW.TextureFormat.Rgba16float;
                return true;
            default:
                silkFormat = SW.TextureFormat.Undefined;
                return false;
        }
    }

    internal static SW.TextureFormat ToSilkFormat(
        W.TextureFormat format) =>
        TryToSilkFormat(format, out var silkFormat)
            ? silkFormat
            : throw new NotSupportedException(
                $"Unsupported Dawn presentation format {format}.");

    internal static W.TextureFormat ToWebGpuSharpFormat(
        SW.TextureFormat format) =>
        format switch
        {
            SW.TextureFormat.Bgra8Unorm =>
                W.TextureFormat.BGRA8Unorm,
            SW.TextureFormat.Bgra8UnormSrgb =>
                W.TextureFormat.BGRA8UnormSrgb,
            SW.TextureFormat.Rgba8Unorm =>
                W.TextureFormat.RGBA8Unorm,
            SW.TextureFormat.Rgba8UnormSrgb =>
                W.TextureFormat.RGBA8UnormSrgb,
            SW.TextureFormat.Rgb10A2Unorm =>
                W.TextureFormat.RGB10A2Unorm,
            SW.TextureFormat.Rgba16float =>
                W.TextureFormat.RGBA16Float,
            _ => throw new NotSupportedException(
                $"Unsupported ProGPU presentation format {format}.")
        };

    private static SW.BackendType ToSilkBackendType(
        W.BackendType backendType) =>
        backendType switch
        {
            W.BackendType.D3D12 => SW.BackendType.D3D12,
            W.BackendType.Vulkan => SW.BackendType.Vulkan,
            W.BackendType.Metal => SW.BackendType.Metal,
            _ => throw new NotSupportedException(
                $"Unsupported Dawn presentation backend {backendType}.")
        };

    internal readonly record struct NativeSurfaceCapabilities(
        W.TextureFormat[] Formats,
        W.CompositeAlphaMode[] AlphaModes,
        W.PresentMode[] PresentModes);
}

/// <summary>
/// Owns one configured Dawn window-system surface.
/// </summary>
/// <remarks>
/// Resize reconfiguration is O(1). Acquisition returns the compositor's
/// swapchain texture directly, so frame work performs no CPU readback and no
/// full-frame GPU copy.
/// </remarks>
public sealed unsafe class DawnNativePresentationSurface : IDisposable
{
    private readonly DawnGpuContext _owner;
    private IDisposable? _ownerLifetime;
    private SurfaceHandle _surface;
    private readonly W.TextureFormat[] _advertisedFormats;
    private W.TextureFormat _format;
    private readonly W.CompositeAlphaMode _alphaMode;
    private readonly W.PresentMode _vsyncPresentMode;
    private readonly W.PresentMode _uncappedPresentMode;
    private W.PresentMode _presentMode;
    private SwapChainColorConfiguration _colorConfiguration = SwapChainColorConfiguration.LegacySrgb;
    private SwapChainColorState _colorState;
    private uint _width;
    private uint _height;
    private bool _configured;
    private bool _reconfigureAfterPresent;

    internal DawnNativePresentationSurface(
        DawnGpuContext owner,
        SurfaceHandle surface,
        W.TextureFormat format,
        W.CompositeAlphaMode alphaMode,
        ReadOnlySpan<W.PresentMode> presentModes,
        W.TextureFormat[]? advertisedFormats = null)
    {
        _vsyncPresentMode = DawnSurfacePresentModePolicy.Select(true, presentModes);
        _uncappedPresentMode = DawnSurfacePresentModePolicy.Select(false, presentModes);
        _presentMode = _vsyncPresentMode;
        _owner = owner;
        _ownerLifetime = owner.AcquireLifetimeLease();
        _surface = surface;
        _format = format;
        _advertisedFormats = advertisedFormats is { Length: > 0 } ? advertisedFormats : [format];
        _alphaMode = alphaMode;
        _colorState = SwapChainColorState.CreateLegacy(DawnGpuContext.ToSilkFormat(format));
    }

    public SW.TextureFormat Format =>
        DawnGpuContext.ToSilkFormat(_format);

    public SwapChainColorState ColorState => _colorState;

    public bool UsesPremultipliedAlpha =>
        _alphaMode == W.CompositeAlphaMode.Premultiplied;

    public bool IsDeviceLost => _owner.Context.IsDeviceLost;

    public SW.PresentMode? ConfiguredPresentMode =>
        _configured && !IsDeviceLost && _surface != SurfaceHandle.Null
            ? DawnSurfacePresentModePolicy.ToSilk(_presentMode)
            : null;

    internal SW.Surface* SilkSurface =>
        (SW.Surface*)_surface.GetAddress();

    public DawnNativePresentationFrame Acquire(
        uint width,
        uint height)
    {
        ObjectDisposedException.ThrowIf(
            _surface == SurfaceHandle.Null,
            this);
        if (width == 0 || height == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "Presentation dimensions must be nonzero.");
        }

        lock (_owner.Context.RenderLock)
        {
            if (_owner.Context.IsDeviceLost)
            {
                throw new InvalidOperationException(
                    "The Dawn presentation device is lost.");
            }
            ConfigureIfNeeded(width, height, _presentMode);
            SurfaceTextureFFI acquired = default;
            _surface.GetCurrentTexture(ref acquired);
            if (acquired.Status is
                W.SurfaceGetCurrentTextureStatus.Outdated or
                W.SurfaceGetCurrentTextureStatus.Lost)
            {
                if (acquired.Texture != TextureHandle.Null)
                {
                    acquired.Texture.Release();
                }
                Configure(width, height, _presentMode);
                acquired = default;
                _surface.GetCurrentTexture(ref acquired);
            }

            if (acquired.Status is not
                (W.SurfaceGetCurrentTextureStatus.SuccessOptimal or
                 W.SurfaceGetCurrentTextureStatus.SuccessSuboptimal) ||
                acquired.Texture == TextureHandle.Null)
            {
                if (acquired.Texture != TextureHandle.Null)
                {
                    acquired.Texture.Release();
                }
                if (acquired.Status is
                    W.SurfaceGetCurrentTextureStatus.Timeout or
                    W.SurfaceGetCurrentTextureStatus.Outdated or
                    W.SurfaceGetCurrentTextureStatus.Lost)
                {
                    throw new TimeoutException(
                        $"Dawn presentation is temporarily unavailable: {acquired.Status}.");
                }
                throw new InvalidOperationException(
                    $"Dawn could not acquire the presentation texture: {acquired.Status}.");
            }

            _reconfigureAfterPresent =
                acquired.Status ==
                W.SurfaceGetCurrentTextureStatus.SuccessSuboptimal;
            try
            {
                var texture = GpuTexture.WrapOwnedExternal(
                    _owner.Context,
                    (SW.Texture*)acquired.Texture.GetAddress(),
                    width,
                    height,
                    Format,
                    SW.TextureUsage.RenderAttachment,
                    "Dawn native presentation texture",
                    UsesPremultipliedAlpha
                        ? GpuTextureAlphaMode.Premultiplied
                        : GpuTextureAlphaMode.Straight);
                acquired.Texture = TextureHandle.Null;
                return new DawnNativePresentationFrame(
                    this,
                    texture);
            }
            finally
            {
                if (acquired.Texture != TextureHandle.Null)
                {
                    acquired.Texture.Release();
                }
            }
        }
    }

    internal void Present()
    {
        lock (_owner.Context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(
                _surface == SurfaceHandle.Null,
                this);
            _surface.Present();
            if (_reconfigureAfterPresent)
            {
                _configured = false;
                _reconfigureAfterPresent = false;
            }
        }
    }

    internal void ConfigureExternal(uint width, uint height)
    {
        ConfigureExternal(width, height, vsync: true);
    }

    internal SW.PresentMode ConfigureExternal(uint width, uint height, bool vsync)
    {
        if (width == 0 || height == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "Presentation dimensions must be nonzero.");
        }
        lock (_owner.Context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(
                _surface == SurfaceHandle.Null,
                this);
            ConfigureIfNeeded(width, height, vsync ? _vsyncPresentMode : _uncappedPresentMode);
            return DawnSurfacePresentModePolicy.ToSilk(_presentMode);
        }
    }

    internal SwapChainColorState ConfigureExternalColor(
        uint width,
        uint height,
        bool vsync,
        SwapChainColorConfiguration colorConfiguration,
        out SW.PresentMode presentMode)
    {
        ArgumentNullException.ThrowIfNull(colorConfiguration);
        if (width == 0 || height == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "Presentation dimensions must be nonzero.");
        }

        lock (_owner.Context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(
                _surface == SurfaceHandle.Null,
                this);

            W.TextureFormat selectedFormat = DawnGpuContext.SelectSurfaceFormat(
                _advertisedFormats,
                colorConfiguration);
            W.PresentMode selectedMode = vsync ? _vsyncPresentMode : _uncappedPresentMode;
            bool colorChanged = !Equals(_colorConfiguration, colorConfiguration) || _format != selectedFormat;

            _colorConfiguration = colorConfiguration;
            _format = selectedFormat;
            _colorState = SwapChainColorNegotiator.ResolveState(
                DawnGpuContext.ToSilkFormat(selectedFormat),
                colorConfiguration,
                probedDisplayMetadata: null);

            if (colorChanged)
            {
                Configure(width, height, selectedMode);
            }
            else
            {
                ConfigureIfNeeded(width, height, selectedMode);
            }

            presentMode = DawnSurfacePresentModePolicy.ToSilk(_presentMode);
            return _colorState;
        }
    }

    internal void GetCurrentTexture(SW.SurfaceTexture* target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_owner.Context.RenderLock)
        {
            ObjectDisposedException.ThrowIf(
                _surface == SurfaceHandle.Null,
                this);
            SurfaceTextureFFI acquired = default;
            _surface.GetCurrentTexture(ref acquired);
            bool acquiredTexture =
                acquired.Texture != TextureHandle.Null;
            *target = new SW.SurfaceTexture
            {
                Texture = (SW.Texture*)acquired.Texture.GetAddress(),
                Suboptimal =
                    acquired.Status ==
                    W.SurfaceGetCurrentTextureStatus.SuccessSuboptimal,
                Status = acquiredTexture
                    ? ToSilkStatus(acquired.Status)
                    : SW.SurfaceGetCurrentTextureStatus.Lost
            };
            if (target->Status !=
                SW.SurfaceGetCurrentTextureStatus.Success &&
                acquired.Texture != TextureHandle.Null)
            {
                acquired.Texture.Release();
                target->Texture = null;
            }
            _reconfigureAfterPresent =
                acquired.Status ==
                W.SurfaceGetCurrentTextureStatus.SuccessSuboptimal;
        }
    }

    internal void UnconfigureExternal()
    {
        lock (_owner.Context.RenderLock)
        {
            if (_surface == SurfaceHandle.Null || !_configured)
            {
                return;
            }
            _surface.Unconfigure();
            _configured = false;
            _reconfigureAfterPresent = false;
        }
    }

    private static SW.SurfaceGetCurrentTextureStatus ToSilkStatus(
        W.SurfaceGetCurrentTextureStatus status) =>
        status switch
        {
            W.SurfaceGetCurrentTextureStatus.SuccessOptimal or
            W.SurfaceGetCurrentTextureStatus.SuccessSuboptimal =>
                SW.SurfaceGetCurrentTextureStatus.Success,
            W.SurfaceGetCurrentTextureStatus.Timeout =>
                SW.SurfaceGetCurrentTextureStatus.Timeout,
            W.SurfaceGetCurrentTextureStatus.Outdated =>
                SW.SurfaceGetCurrentTextureStatus.Outdated,
            W.SurfaceGetCurrentTextureStatus.Lost =>
                SW.SurfaceGetCurrentTextureStatus.Lost,
            _ => SW.SurfaceGetCurrentTextureStatus.Lost
        };

    private void ConfigureIfNeeded(uint width, uint height, W.PresentMode presentMode)
    {
        if (!_configured ||
            _width != width ||
            _height != height ||
            _presentMode != presentMode)
        {
            Configure(width, height, presentMode);
        }
    }

    private void Configure(uint width, uint height, W.PresentMode presentMode)
    {
        if (_owner.Context.IsDeviceLost)
        {
            throw new InvalidOperationException(
                "The Dawn presentation device is lost.");
        }

        W.SurfaceColorManagement colorManagement = default;
        W.ChainedStruct* nextInChain = null;
        if (_colorConfiguration.Preset != SwapChainColorPreset.LegacySrgb)
        {
            colorManagement = new W.SurfaceColorManagement
            {
                Chain = new W.ChainedStruct
                {
                    Next = null,
                    SType = W.SType.SurfaceColorManagement
                },
                ColorSpace = DawnGpuContext.ResolveDawnColorSpace(
                    _colorState.OutputColorSpace,
                    _colorState.IsLinearHardwareFormat),
                ToneMappingMode = DawnGpuContext.ResolveDawnToneMappingMode(
                    _colorState.IsHdrActive,
                    _colorState.IsLinearHardwareFormat)
            };
            nextInChain = &colorManagement.Chain;
        }

        W.TextureFormat aliasViewFormat = default;
        bool useAliasViewFormat = _colorConfiguration.AllowSrgbViewAliasing &&
                                  SwapChainColorNegotiator.TryGetSrgbAliasFormat(Format, out var silkAlias) &&
                                  TryMapAlias(silkAlias, out aliasViewFormat);

        var configuration = new SurfaceConfigurationFFI
        {
            NextInChain = nextInChain,
            Device = _owner.Device,
            Format = _format,
            Usage = W.TextureUsage.RenderAttachment,
            ViewFormatCount = useAliasViewFormat ? 1u : 0u,
            ViewFormats = useAliasViewFormat ? &aliasViewFormat : null,
            Width = width,
            Height = height,
            PresentMode = presentMode,
            AlphaMode = _alphaMode
        };
        _configured = false;
        _surface.Configure(configuration);
        if (_owner.Context.IsDeviceLost)
        {
            throw new InvalidOperationException(
                "Dawn lost the device while configuring the presentation surface.");
        }
        _width = width;
        _height = height;
        _presentMode = presentMode;
        _configured = true;
    }

    private static bool TryMapAlias(SW.TextureFormat silkFormat, out W.TextureFormat dawnFormat)
    {
        try
        {
            dawnFormat = DawnGpuContext.ToWebGpuSharpFormat(silkFormat);
            return true;
        }
        catch (NotSupportedException)
        {
            dawnFormat = default;
            return false;
        }
    }

    public void Dispose()
    {
        if (_surface == SurfaceHandle.Null)
        {
            return;
        }
        lock (_owner.Context.RenderLock)
        {
            try
            {
                if (_configured && !_owner.Context.IsDeviceLost)
                {
                    _surface.Unconfigure();
                }
                _surface.Release();
                _surface = SurfaceHandle.Null;
                _configured = false;
            }
            finally
            {
                Interlocked.Exchange(
                    ref _ownerLifetime,
                    null)?.Dispose();
            }
        }
    }
}

public sealed class DawnNativePresentationFrame : IDisposable
{
    private DawnNativePresentationSurface? _surface;

    internal DawnNativePresentationFrame(
        DawnNativePresentationSurface surface,
        GpuTexture texture)
    {
        _surface = surface;
        Texture = texture;
    }

    public GpuTexture Texture { get; }

    public void Complete(bool renderSucceeded)
    {
        DawnNativePresentationSurface? surface =
            Interlocked.Exchange(ref _surface, null);
        if (surface is not null && renderSucceeded)
        {
            surface.Present();
        }
    }

    public void Dispose()
    {
        _surface = null;
        Texture.Dispose();
    }
}
