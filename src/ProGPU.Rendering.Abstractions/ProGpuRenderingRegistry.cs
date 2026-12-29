namespace ProGPU.Rendering.Abstractions;

/// <summary>
/// Thread-safe pluggable registry for selecting and switching ProGPU rendering &amp; compositor backends
/// at runtime or via the <c>PROGPU_RENDER_BACKEND</c> environment variable.
/// </summary>
public static class ProGpuRenderingRegistry
{
    public const string EnvVarBackend = "PROGPU_RENDER_BACKEND";

    private static readonly object s_gate = new();
    private static readonly List<IProGpuRenderBackend> s_backends = [];
    private static ProGpuRenderBackendKind? s_defaultBackend;

    /// <summary>
    /// Registers (or replaces by <see cref="IProGpuRenderBackend.Name"/>) a rendering provider.
    /// </summary>
    public static void Register(IProGpuRenderBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        lock (s_gate)
        {
            for (int i = 0; i < s_backends.Count; i++)
            {
                if (string.Equals(s_backends[i].Name, backend.Name, StringComparison.OrdinalIgnoreCase))
                {
                    s_backends[i] = backend;
                    return;
                }
            }
            s_backends.Add(backend);
        }
    }

    /// <summary>
    /// Unregisters a rendering provider by name.
    /// </summary>
    public static bool Unregister(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        lock (s_gate)
        {
            for (int i = 0; i < s_backends.Count; i++)
            {
                if (string.Equals(s_backends[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    s_backends.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Returns a snapshot of all registered rendering providers ordered by descending priority.
    /// </summary>
    public static IReadOnlyList<IProGpuRenderBackend> GetRegisteredBackends()
    {
        lock (s_gate)
        {
            return s_backends
                .OrderByDescending(static b => b.Priority)
                .ThenBy(static b => b.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    /// <summary>
    /// Sets or clears the process-wide default render backend kind.
    /// </summary>
    public static void SetDefault(ProGpuRenderBackendKind? backend)
    {
        lock (s_gate)
        {
            s_defaultBackend = backend;
        }
    }

    /// <summary>
    /// Gets the explicitly configured default render backend kind, or <see langword="null"/> if unset.
    /// </summary>
    public static ProGpuRenderBackendKind? GetDefault()
    {
        lock (s_gate)
        {
            return s_defaultBackend;
        }
    }

    /// <summary>
    /// Resolves the effective requested render backend from <paramref name="requested"/>,
    /// <see cref="GetDefault"/>, and <see cref="EnvVarBackend"/>.
    /// </summary>
    public static ProGpuRenderBackendKind ResolveRequestedBackend(ProGpuRenderBackendKind? requested = null)
    {
        if (requested.HasValue && requested.Value != ProGpuRenderBackendKind.Auto)
        {
            return requested.Value;
        }

        ProGpuRenderBackendKind? explicitDefault = GetDefault();
        if (explicitDefault.HasValue && explicitDefault.Value != ProGpuRenderBackendKind.Auto)
        {
            return explicitDefault.Value;
        }

        string? envValue = Environment.GetEnvironmentVariable(EnvVarBackend);
        if (!string.IsNullOrWhiteSpace(envValue) && TryParseBackendKind(envValue, out var parsed))
        {
            return parsed;
        }

        return ProGpuRenderBackendKind.Auto;
    }

    /// <summary>
    /// Parses a rendering backend name (e.g. <c>ferroui-skia</c>, <c>vello-cpu</c>, <c>progpu-webgpu</c>, <c>headless</c>).
    /// </summary>
    public static bool TryParseBackendKind(string? value, out ProGpuRenderBackendKind backend)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            backend = ProGpuRenderBackendKind.Auto;
            return false;
        }

        string normalized = value.Trim()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(".", string.Empty, StringComparison.Ordinal);

        switch (normalized.ToLowerInvariant())
        {
            case "auto":
                backend = ProGpuRenderBackendKind.Auto;
                return true;
            case "ferrouiskia":
            case "skia":
                backend = ProGpuRenderBackendKind.FerroUISkia;
                return true;
            case "ferrouiskiagraphite":
            case "skiagraphite":
            case "graphite":
                backend = ProGpuRenderBackendKind.FerroUISkiaGraphite;
                return true;
            case "ferrouivellocpu":
            case "vellocpu":
                backend = ProGpuRenderBackendKind.FerroUIVelloCpu;
                return true;
            case "ferrouivellohybrid":
            case "vellohybrid":
                backend = ProGpuRenderBackendKind.FerroUIVelloHybrid;
                return true;
            case "ferrouivellogpu":
            case "vellogpu":
            case "vello":
                backend = ProGpuRenderBackendKind.FerroUIVelloGpu;
                return true;
            case "ferrouidirect2d":
            case "direct2d":
            case "d2d":
                backend = ProGpuRenderBackendKind.FerroUIDirect2D;
                return true;
            case "ferrouiquartz":
            case "quartz":
                backend = ProGpuRenderBackendKind.FerroUIQuartz;
                return true;
            case "ferrouiprogpu":
                backend = ProGpuRenderBackendKind.FerroUIProGpu;
                return true;
            case "ferrouiprogpurust":
            case "progpurust":
                backend = ProGpuRenderBackendKind.FerroUIProGpuRust;
                return true;
            case "progpuwebgpu":
            case "webgpu":
            case "progpu":
            case "wgpu":
                backend = ProGpuRenderBackendKind.ProGpuWebGpu;
                return true;
            case "headless":
            case "softwareheadless":
            case "software":
                backend = ProGpuRenderBackendKind.Headless;
                return true;
            default:
                backend = ProGpuRenderBackendKind.Auto;
                return false;
        }
    }

    /// <summary>
    /// Attempts to resolve the highest-priority available render backend supporting <paramref name="requested"/>.
    /// </summary>
    public static bool TryResolve(
        out IProGpuRenderBackend? backend,
        ProGpuRenderBackendKind? requested = null,
        bool requireAvailable = true)
    {
        ProGpuRenderBackendKind target = ResolveRequestedBackend(requested);
        IProGpuRenderBackend[] candidates;
        lock (s_gate)
        {
            candidates = s_backends
                .OrderByDescending(static b => b.Priority)
                .ThenBy(static b => b.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        if (target != ProGpuRenderBackendKind.Auto)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                IProGpuRenderBackend candidate = candidates[i];
                if (candidate.BackendKind == target && (!requireAvailable || candidate.IsBackendAvailable(target)))
                {
                    backend = candidate;
                    return true;
                }
            }
        }

        for (int i = 0; i < candidates.Length; i++)
        {
            IProGpuRenderBackend candidate = candidates[i];
            if (requireAvailable ? candidate.IsBackendAvailable(target) : candidate.SupportsBackend(target))
            {
                backend = candidate;
                return true;
            }
        }

        backend = null;
        return false;
    }

    /// <summary>
    /// Resolves a registered rendering backend or throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public static IProGpuRenderBackend Resolve(
        ProGpuRenderBackendKind? requested = null,
        bool requireAvailable = true)
    {
        if (TryResolve(out IProGpuRenderBackend? backend, requested, requireAvailable) && backend is not null)
        {
            return backend;
        }

        ProGpuRenderBackendKind target = ResolveRequestedBackend(requested);
        throw new InvalidOperationException(
            $"No {(requireAvailable ? "available " : string.Empty)}ProGPU render backend is registered for '{target}'. " +
            $"Register a provider such as FerroRenderBackend first.");
    }

    /// <summary>
    /// Resolves a rendering backend and creates a compositor instance.
    /// </summary>
    public static IProGpuCompositorBackend CreateCompositor(
        ProGpuRenderBackendKind? requested = null,
        ProGpuRendererOptions? rendererOptions = null,
        ProGpuCompositorOptions? compositorOptions = null)
    {
        ProGpuRenderBackendKind target = ResolveRequestedBackend(requested);
        IProGpuRenderBackend provider = Resolve(target, requireAvailable: true);
        return provider.CreateCompositor(target, rendererOptions, compositorOptions);
    }

    /// <summary>
    /// Clears all registered backends and resets the default backend (intended for test isolation).
    /// </summary>
    public static void Reset()
    {
        lock (s_gate)
        {
            s_backends.Clear();
            s_defaultBackend = null;
        }
    }
}
