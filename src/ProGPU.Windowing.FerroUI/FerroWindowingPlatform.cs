using System.Runtime.CompilerServices;
using FerroUI.Host.Interop;
using ProGPU.Windowing.Abstractions;

namespace ProGPU.Windowing.FerroUI;

internal static class FerroWindowingRegistration
{
    [ModuleInitializer]
    internal static void RegisterDefault()
    {
        ProGpuWindowingRegistry.Register(FerroWindowingPlatform.Instance);
    }
}

/// <summary>
/// Standalone Silk.NET-free FerroUI windowing provider implementing <see cref="IProGpuWindowingPlatform"/>
/// over <c>ferroui_host_capi</c> (Win32, macOS, Wayland, X11, VNC, Headless, Android, iOS, Browser).
/// </summary>
public sealed class FerroWindowingPlatform : IProGpuWindowingPlatform
{
    public const string ProviderName = "FerroUI";
    public const int DefaultPriority = 100;

    public static FerroWindowingPlatform Instance { get; } = new();

    public string Name => ProviderName;

    public ProGpuWindowBackendKind BackendKind => ProGpuWindowBackendKind.FerroUI;

    public int Priority => DefaultPriority;

    public bool IsAvailable => FerroHostLibraryLoader.IsAvailable;

    public FerroHostCapabilities Capabilities => FerroHostLibraryLoader.Capabilities;

    public bool SupportsBackend(ProGpuWindowBackendKind backend)
        => FerroSurfaceHandleMapper.TryToHostWindowBackend(backend, out _);

    public bool IsBackendAvailable(ProGpuWindowBackendKind backend)
        => SupportsBackend(backend)
           && IsAvailable
           && FerroSurfaceHandleMapper.HasCapabilityForBackend(Capabilities, backend);

    public IProGpuEventLoop CreateEventLoop(ProGpuWindowBackendKind backend = ProGpuWindowBackendKind.Auto)
    {
        if (!FerroSurfaceHandleMapper.TryToHostWindowBackend(backend, out FerroHostWindowBackend hostBackend))
        {
            throw new NotSupportedException(
                $"Windowing backend '{backend}' is not supported by {nameof(FerroWindowingPlatform)}.");
        }

        FerroEventLoop nativeLoop = FerroEventLoop.Create(hostBackend);
        ProGpuWindowBackendKind effectiveKind = backend == ProGpuWindowBackendKind.Auto
            ? ProGpuWindowBackendKind.FerroUI
            : backend;
        return new FerroEventLoopAdapter(nativeLoop, effectiveKind);
    }

    /// <summary>
    /// Registers <see cref="Instance"/> with <see cref="ProGpuWindowingRegistry"/> (idempotent).
    /// </summary>
    public static FerroWindowingPlatform Register(bool setAsDefault = false)
    {
        ProGpuWindowingRegistry.Register(Instance);
        if (setAsDefault)
        {
            ProGpuWindowingRegistry.SetDefault(ProGpuWindowBackendKind.FerroUI);
        }
        return Instance;
    }
}
