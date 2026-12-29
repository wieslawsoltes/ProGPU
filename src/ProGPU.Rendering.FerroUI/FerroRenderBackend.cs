using System.Runtime.CompilerServices;
using FerroUI.Host.Interop;
using ProGPU.Rendering.Abstractions;

namespace ProGPU.Rendering.FerroUI;

internal static class FerroRenderingRegistration
{
    [ModuleInitializer]
    internal static void RegisterDefault()
    {
        ProGpuRenderingRegistry.Register(FerroRenderBackend.Instance);
    }
}

/// <summary>
/// Standalone Silk.NET-free FerroUI multi-backend renderer and retained compositor provider
/// implementing <see cref="IProGpuRenderBackend"/> (Skia, Vello CPU/Hybrid/GPU, Direct2D, Quartz,
/// ProGPU, ProGPU.Rust, and SoftwareHeadless).
/// </summary>
public sealed class FerroRenderBackend : IProGpuRenderBackend
{
    public const string ProviderName = "FerroUI";
    public const int DefaultPriority = 100;

    public static FerroRenderBackend Instance { get; } = new();

    public string Name => ProviderName;

    public ProGpuRenderBackendKind BackendKind => ProGpuRenderBackendKind.Auto;

    public int Priority => DefaultPriority;

    public bool IsAvailable => FerroHostLibraryLoader.IsAvailable;

    public FerroHostCapabilities Capabilities => FerroHostLibraryLoader.Capabilities;

    public bool SupportsBackend(ProGpuRenderBackendKind backend)
        => FerroRenderMapper.TryToHostRenderBackend(backend, out _);

    public bool IsBackendAvailable(ProGpuRenderBackendKind backend)
        => SupportsBackend(backend)
           && IsAvailable
           && FerroRenderMapper.HasCapabilityForBackend(Capabilities, backend);

    public IProGpuCompositorBackend CreateCompositor(
        ProGpuRenderBackendKind backend = ProGpuRenderBackendKind.Auto,
        ProGpuRendererOptions? rendererOptions = null,
        ProGpuCompositorOptions? compositorOptions = null)
    {
        if (!FerroRenderMapper.TryToHostRenderBackend(backend, out FerroHostRenderBackend hostBackend))
        {
            throw new NotSupportedException(
                $"Render backend '{backend}' is not supported by {nameof(FerroRenderBackend)}.");
        }

        FerroHostRendererConfig? rCfg = null;
        if (rendererOptions.HasValue)
        {
            FerroHostRendererConfig cfg = FerroHostRendererConfig.CreateDefault(rendererOptions.Value.MaxGpuCacheBytes);
            cfg.Flags = rendererOptions.Value.Flags;
            rCfg = cfg;
        }

        FerroHostCompositorConfig? cCfg = null;
        if (compositorOptions.HasValue)
        {
            cCfg = FerroHostCompositorConfig.CreateDefault(
                FerroRenderMapper.ToHostCompositorFlags(compositorOptions.Value.Flags),
                compositorOptions.Value.MaxDirtyRects);
        }

        FerroRenderer renderer = FerroRenderer.Create(hostBackend, rCfg);
        try
        {
            FerroCompositor compositor = renderer.CreateCompositor(cCfg);
            return new FerroCompositorBackend(renderer, compositor);
        }
        catch
        {
            renderer.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Registers <see cref="Instance"/> with <see cref="ProGpuRenderingRegistry"/> (idempotent).
    /// </summary>
    public static FerroRenderBackend Register(ProGpuRenderBackendKind? setAsDefault = null)
    {
        ProGpuRenderingRegistry.Register(Instance);
        if (setAsDefault.HasValue)
        {
            ProGpuRenderingRegistry.SetDefault(setAsDefault.Value);
        }
        return Instance;
    }
}
