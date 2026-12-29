namespace ProGPU.Windowing.Abstractions;

/// <summary>
/// Thread-safe pluggable registry for selecting and switching ProGPU windowing backends
/// (e.g. FerroUI vs. Silk.NET vs. custom headless hosts) at runtime or via <c>PROGPU_WINDOWING_BACKEND</c>.
/// </summary>
public static class ProGpuWindowingRegistry
{
    public const string EnvVarBackend = "PROGPU_WINDOWING_BACKEND";

    private static readonly object s_gate = new();
    private static readonly List<IProGpuWindowingPlatform> s_platforms = [];
    private static ProGpuWindowBackendKind? s_defaultBackend;

    /// <summary>
    /// Registers (or replaces by <see cref="IProGpuWindowingPlatform.Name"/>) a windowing provider.
    /// </summary>
    public static void Register(IProGpuWindowingPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        lock (s_gate)
        {
            for (int i = 0; i < s_platforms.Count; i++)
            {
                if (string.Equals(s_platforms[i].Name, platform.Name, StringComparison.OrdinalIgnoreCase))
                {
                    s_platforms[i] = platform;
                    return;
                }
            }
            s_platforms.Add(platform);
        }
    }

    /// <summary>
    /// Unregisters a windowing provider by name.
    /// </summary>
    public static bool Unregister(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        lock (s_gate)
        {
            for (int i = 0; i < s_platforms.Count; i++)
            {
                if (string.Equals(s_platforms[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    s_platforms.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Returns a snapshot of all registered windowing providers ordered by descending priority.
    /// </summary>
    public static IReadOnlyList<IProGpuWindowingPlatform> GetRegisteredPlatforms()
    {
        lock (s_gate)
        {
            return s_platforms
                .OrderByDescending(static p => p.Priority)
                .ThenBy(static p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    /// <summary>
    /// Sets or clears the process-wide preferred windowing backend kind.
    /// </summary>
    public static void SetDefault(ProGpuWindowBackendKind? backend)
    {
        lock (s_gate)
        {
            s_defaultBackend = backend;
        }
    }

    /// <summary>
    /// Gets the explicitly configured default backend kind, or <see langword="null"/> if unset.
    /// </summary>
    public static ProGpuWindowBackendKind? GetDefault()
    {
        lock (s_gate)
        {
            return s_defaultBackend;
        }
    }

    /// <summary>
    /// Reads the effective backend preference from <paramref name="requested"/>, <see cref="GetDefault"/>,
    /// and the <see cref="EnvVarBackend"/> environment variable.
    /// </summary>
    public static ProGpuWindowBackendKind ResolveRequestedBackend(ProGpuWindowBackendKind? requested = null)
    {
        if (requested.HasValue && requested.Value != ProGpuWindowBackendKind.Auto)
        {
            return requested.Value;
        }

        ProGpuWindowBackendKind? explicitDefault = GetDefault();
        if (explicitDefault.HasValue && explicitDefault.Value != ProGpuWindowBackendKind.Auto)
        {
            return explicitDefault.Value;
        }

        string? envValue = Environment.GetEnvironmentVariable(EnvVarBackend);
        if (!string.IsNullOrWhiteSpace(envValue) && TryParseBackendKind(envValue, out var parsed))
        {
            return parsed;
        }

        return ProGpuWindowBackendKind.Auto;
    }

    /// <summary>
    /// Parses a windowing backend name (e.g. <c>ferroui</c>, <c>silknet</c>, <c>headless</c>, <c>wayland</c>).
    /// </summary>
    public static bool TryParseBackendKind(string? value, out ProGpuWindowBackendKind backend)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            backend = ProGpuWindowBackendKind.Auto;
            return false;
        }

        string normalized = value.Trim().Replace("-", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal);
        switch (normalized.ToLowerInvariant())
        {
            case "auto":
                backend = ProGpuWindowBackendKind.Auto;
                return true;
            case "ferroui":
            case "ferro":
                backend = ProGpuWindowBackendKind.FerroUI;
                return true;
            case "silknet":
            case "silk":
            case "glfw":
                backend = ProGpuWindowBackendKind.SilkNet;
                return true;
            case "headless":
                backend = ProGpuWindowBackendKind.Headless;
                return true;
            case "win32":
            case "windows":
                backend = ProGpuWindowBackendKind.Win32;
                return true;
            case "macos":
            case "cocoa":
            case "appkit":
            case "osx":
                backend = ProGpuWindowBackendKind.MacOS;
                return true;
            case "wayland":
                backend = ProGpuWindowBackendKind.Wayland;
                return true;
            case "x11":
            case "xlib":
            case "xcb":
                backend = ProGpuWindowBackendKind.X11;
                return true;
            case "vnc":
                backend = ProGpuWindowBackendKind.Vnc;
                return true;
            case "android":
                backend = ProGpuWindowBackendKind.Android;
                return true;
            case "ios":
            case "uikit":
                backend = ProGpuWindowBackendKind.IOS;
                return true;
            case "browser":
            case "web":
            case "wasm":
                backend = ProGpuWindowBackendKind.Browser;
                return true;
            case "linuxfb":
            case "linuxframebuffer":
            case "fbdev":
                backend = ProGpuWindowBackendKind.LinuxFb;
                return true;
            default:
                backend = ProGpuWindowBackendKind.Auto;
                return false;
        }
    }

    /// <summary>
    /// Attempts to resolve the highest-priority available windowing platform supporting <paramref name="requested"/>.
    /// </summary>
    public static bool TryResolve(
        out IProGpuWindowingPlatform? platform,
        ProGpuWindowBackendKind? requested = null,
        bool requireAvailable = true)
    {
        ProGpuWindowBackendKind target = ResolveRequestedBackend(requested);
        IProGpuWindowingPlatform[] candidates;
        lock (s_gate)
        {
            candidates = s_platforms
                .OrderByDescending(static p => p.Priority)
                .ThenBy(static p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        // First pass: exact BackendKind match when a specific backend was requested.
        if (target != ProGpuWindowBackendKind.Auto)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                IProGpuWindowingPlatform candidate = candidates[i];
                if (candidate.BackendKind == target && (!requireAvailable || candidate.IsBackendAvailable(target)))
                {
                    platform = candidate;
                    return true;
                }
            }
        }

        // Second pass: any platform declaring support for the requested backend.
        for (int i = 0; i < candidates.Length; i++)
        {
            IProGpuWindowingPlatform candidate = candidates[i];
            if (requireAvailable ? candidate.IsBackendAvailable(target) : candidate.SupportsBackend(target))
            {
                platform = candidate;
                return true;
            }
        }

        platform = null;
        return false;
    }

    /// <summary>
    /// Resolves a registered windowing platform or throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public static IProGpuWindowingPlatform Resolve(
        ProGpuWindowBackendKind? requested = null,
        bool requireAvailable = true)
    {
        if (TryResolve(out IProGpuWindowingPlatform? platform, requested, requireAvailable) && platform is not null)
        {
            return platform;
        }

        ProGpuWindowBackendKind target = ResolveRequestedBackend(requested);
        throw new InvalidOperationException(
            $"No {(requireAvailable ? "available " : string.Empty)}ProGPU windowing platform is registered for backend '{target}'. " +
            $"Register a provider such as FerroWindowingPlatform or SilkNetWindowingPlatform first.");
    }

    /// <summary>
    /// Resolves a windowing platform and creates an event loop for the requested backend.
    /// </summary>
    public static IProGpuEventLoop CreateEventLoop(ProGpuWindowBackendKind? requested = null)
    {
        ProGpuWindowBackendKind target = ResolveRequestedBackend(requested);
        IProGpuWindowingPlatform platform = Resolve(target, requireAvailable: true);
        return platform.CreateEventLoop(target);
    }

    /// <summary>
    /// Clears all registered platforms and resets the default backend (intended for test isolation).
    /// </summary>
    public static void Reset()
    {
        lock (s_gate)
        {
            s_platforms.Clear();
            s_defaultBackend = null;
        }
    }
}
