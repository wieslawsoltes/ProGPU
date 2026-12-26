using Silk.NET.WebGPU;

namespace ProGPU.Backend;

/// <summary>
/// Describes the WebGPU adapter selected for a context and the constraints
/// that produced that selection.
/// </summary>
public sealed record WgpuAdapterSelectionDiagnostics(
    string Name,
    BackendType BackendType,
    AdapterType AdapterType,
    string DriverDescription,
    uint VendorId,
    uint DeviceId,
    bool RequiredCompatibleSurface,
    WgpuAdapterSelectionReason SelectionReason)
{
    public static WgpuAdapterSelectionDiagnostics Unknown { get; } = new(
        string.Empty,
        BackendType.Undefined,
        AdapterType.Unknown,
        string.Empty,
        0,
        0,
        false,
        WgpuAdapterSelectionReason.Unknown);

    /// <summary>Gets whether the selected adapter is a CPU software rasterizer.</summary>
    public bool IsSoftwareAdapter => AdapterType == AdapterType.Cpu;

    /// <summary>Gets the identified software Vulkan/WebGPU driver family when <see cref="IsSoftwareAdapter"/> is true.</summary>
    public WgpuSoftwareDriverKind SoftwareDriverKind =>
        WgpuAdapterSelectionPolicy.IdentifySoftwareDriver(AdapterType, Name, DriverDescription);

    /// <summary>
    /// Gets the explicit software telemetry suffix appended to observed presentation paths
    /// (empty for non-CPU adapters).
    /// </summary>
    public string SoftwareTelemetryTag =>
        WgpuAdapterSelectionPolicy.FormatSoftwareTelemetryTag(AdapterType, Name, DriverDescription);

    /// <summary>
    /// Gets whether this adapter is admissible for hardware-only qualification gates.
    /// CPU software adapters are always rejected.
    /// </summary>
    public bool IsHardwareQualified =>
        WgpuAdapterSelectionPolicy.IsHardwareQualificationAdmissible(SoftwareTelemetryTag, AdapterType);
}

public enum WgpuAdapterSelectionReason
{
    Unknown,
    HighPerformance,
    HighPerformanceSurfaceCompatible,
    ExternalBrowserHost,
    ExternalNativeHost,
    RequiredFallback,
    RequiredFallbackSurfaceCompatible
}

/// <summary>
/// Controls how CPU software Vulkan/WebGPU drivers (such as Google VROOOM and Mesa Lavapipe)
/// participate in adapter selection.
/// </summary>
public enum WgpuSoftwareDriverPreference
{
    Auto = 0,
    PreferVrooom = 1,
    PreferLavapipe = 2,
    DisallowSoftware = 3
}

/// <summary>
/// Identifies the concrete software Vulkan/WebGPU driver selected for a CPU adapter.
/// </summary>
public enum WgpuSoftwareDriverKind
{
    None = 0,
    GoogleVrooom = 1,
    MesaLavapipe = 2,
    MicrosoftWarp = 3,
    SwiftShader = 4,
    OtherSoftware = 5
}

/// <summary>
/// Canonical three-way adapter ranking, explicit software-driver selection, and
/// hardware-qualification telemetry policy mirrored across C#, C++20, and Rust.
/// </summary>
public static class WgpuAdapterSelectionPolicy
{
    /// <summary>Pending Khronos Vulkan VkDriverId for Google VROOOM.</summary>
    public const uint GoogleVrooomDriverId = 39u;

    /// <summary>Google PCI/Khronos vendor ID reported by VROOOM.</summary>
    public const uint GoogleVrooomVendorId = 0x1AE0u;

    /// <summary>Conformance version currently reported by VROOOM 0.1.0 per Vulkan Section 4.1.</summary>
    public const string GoogleVrooomConformanceVersion = "0.0.0.0";

    /// <summary>Telemetry prefix used to mark software-rendered presentation paths.</summary>
    public const string SoftwareTelemetryPrefix = "[Software:";

    public const string SoftwareAdapterEnvironmentVariable = "PROGPU_SOFTWARE_ADAPTER";
    public const string SoftwareDriverEnvironmentVariable = "PROGPU_SOFTWARE_DRIVER";

    /// <summary>
    /// Ranks WebGPU adapter types so hardware GPUs strictly outrank CPU software adapters
    /// during default discovery (VK_ADD_DRIVER_FILES safety).
    /// </summary>
    public static int RankAdapterType(AdapterType adapterType) => adapterType switch
    {
        AdapterType.DiscreteGpu => 4,
        AdapterType.IntegratedGpu => 3,
        AdapterType.Unknown => 1,
        AdapterType.Cpu => 0,
        _ => 1
    };

    /// <summary>
    /// Ranks canonical adapter-type ordinals including VirtualGpu
    /// (DiscreteGpu=4 > IntegratedGpu=3 > VirtualGpu=2 > Unknown=1 > Cpu=0).
    /// </summary>
    public static int RankAdapterTypeOrdinal(int adapterTypeOrdinal) => adapterTypeOrdinal switch
    {
        0 => 4, // DiscreteGpu
        1 => 3, // IntegratedGpu
        2 => 2, // VirtualGpu
        3 => 0, // Cpu
        _ => 1  // Unknown
    };

    public static WgpuSoftwareDriverPreference ParseSoftwareDriverPreference(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            null or "" or "auto" or "automatic" => WgpuSoftwareDriverPreference.Auto,
            "vrooom" or "google-vrooom" or "google_vrooom" => WgpuSoftwareDriverPreference.PreferVrooom,
            "lavapipe" or "llvmpipe" or "mesa" or "mesa-lavapipe" => WgpuSoftwareDriverPreference.PreferLavapipe,
            "disallow" or "disallow-software" or "hardware-only" or "none" => WgpuSoftwareDriverPreference.DisallowSoftware,
            _ => throw new ArgumentException(
                $"Unsupported software driver preference '{value}'. Choose auto, vrooom, lavapipe, or disallow.",
                nameof(value))
        };

    public static WgpuSoftwareDriverPreference ReadSoftwareDriverPreferenceFromEnvironment()
    {
        string? explicitDriver = Environment.GetEnvironmentVariable(SoftwareDriverEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(explicitDriver))
        {
            return ParseSoftwareDriverPreference(explicitDriver);
        }

        string? softwareFlag = Environment.GetEnvironmentVariable(SoftwareAdapterEnvironmentVariable)?.Trim();
        if (string.IsNullOrEmpty(softwareFlag) ||
            string.Equals(softwareFlag, "0", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(softwareFlag, "false", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(softwareFlag, "off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(softwareFlag, "1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(softwareFlag, "true", StringComparison.OrdinalIgnoreCase))
        {
            return WgpuSoftwareDriverPreference.Auto;
        }

        return ParseSoftwareDriverPreference(softwareFlag);
    }

    public static bool ReadForceFallbackAdapterFromEnvironment()
    {
        string? value = Environment.GetEnvironmentVariable(SoftwareAdapterEnvironmentVariable)?.Trim();
        if (string.IsNullOrEmpty(value) ||
            string.Equals(value, "0", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "auto", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "automatic", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "disallow", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "disallow-software", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "hardware-only", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "none", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static bool TryParseCommandLineArguments(
        IReadOnlyList<string> args,
        out bool forceFallbackAdapter,
        out WgpuSoftwareDriverPreference softwarePreference)
    {
        ArgumentNullException.ThrowIfNull(args);
        forceFallbackAdapter = false;
        softwarePreference = WgpuSoftwareDriverPreference.Auto;
        bool matched = false;

        for (int index = 0; index < args.Count; index++)
        {
            string arg = args[index];
            if (string.Equals(arg, "--software-adapter", StringComparison.OrdinalIgnoreCase))
            {
                forceFallbackAdapter = true;
                matched = true;
            }
            else if (arg.StartsWith("--software-adapter=", StringComparison.OrdinalIgnoreCase))
            {
                string value = arg["--software-adapter=".Length..];
                softwarePreference = ParseSoftwareDriverPreference(value);
                forceFallbackAdapter = softwarePreference != WgpuSoftwareDriverPreference.DisallowSoftware;
                matched = true;
            }
            else if (arg.StartsWith("--software-driver=", StringComparison.OrdinalIgnoreCase))
            {
                string value = arg["--software-driver=".Length..];
                softwarePreference = ParseSoftwareDriverPreference(value);
                matched = true;
            }
            else if (string.Equals(arg, "--software-driver", StringComparison.OrdinalIgnoreCase) &&
                     index + 1 < args.Count)
            {
                softwarePreference = ParseSoftwareDriverPreference(args[++index]);
                matched = true;
            }
        }

        return matched;
    }

    public static WgpuSoftwareDriverKind IdentifySoftwareDriver(
        AdapterType adapterType,
        string? adapterName,
        string? driverDescription,
        uint driverId = 0)
    {
        if (adapterType != AdapterType.Cpu)
        {
            return WgpuSoftwareDriverKind.None;
        }

        if (driverId == GoogleVrooomDriverId ||
            ContainsOrdinalIgnoreCase(adapterName, "vrooom") ||
            ContainsOrdinalIgnoreCase(driverDescription, "vrooom"))
        {
            return WgpuSoftwareDriverKind.GoogleVrooom;
        }

        if (ContainsOrdinalIgnoreCase(adapterName, "lavapipe") ||
            ContainsOrdinalIgnoreCase(adapterName, "llvmpipe") ||
            ContainsOrdinalIgnoreCase(driverDescription, "lavapipe") ||
            ContainsOrdinalIgnoreCase(driverDescription, "llvmpipe"))
        {
            return WgpuSoftwareDriverKind.MesaLavapipe;
        }

        if (ContainsOrdinalIgnoreCase(adapterName, "warp") ||
            ContainsOrdinalIgnoreCase(adapterName, "microsoft basic render") ||
            ContainsOrdinalIgnoreCase(driverDescription, "warp") ||
            ContainsOrdinalIgnoreCase(driverDescription, "microsoft basic render"))
        {
            return WgpuSoftwareDriverKind.MicrosoftWarp;
        }

        if (ContainsOrdinalIgnoreCase(adapterName, "swiftshader") ||
            ContainsOrdinalIgnoreCase(driverDescription, "swiftshader"))
        {
            return WgpuSoftwareDriverKind.SwiftShader;
        }

        return WgpuSoftwareDriverKind.OtherSoftware;
    }

    /// <summary>
    /// Scores an adapter candidate under the active policy. Returns -1 when the candidate is rejected.
    /// Under non-forced discovery, every hardware adapter strictly outranks every CPU adapter
    /// (hardware >= 100, CPU <= 40). Under forced fallback discovery, non-CPU adapters are rejected.
    /// </summary>
    public static int ScoreCandidate(
        AdapterType adapterType,
        string? adapterName,
        string? driverDescription,
        bool forceFallbackAdapter,
        WgpuSoftwareDriverPreference softwarePreference = WgpuSoftwareDriverPreference.Auto,
        uint driverId = 0)
    {
        if (forceFallbackAdapter)
        {
            if (softwarePreference == WgpuSoftwareDriverPreference.DisallowSoftware ||
                adapterType != AdapterType.Cpu)
            {
                return -1;
            }

            WgpuSoftwareDriverKind driver = IdentifySoftwareDriver(
                adapterType, adapterName, driverDescription, driverId);
            return softwarePreference switch
            {
                WgpuSoftwareDriverPreference.PreferVrooom =>
                    driver == WgpuSoftwareDriverKind.GoogleVrooom ? 100 : -1,
                WgpuSoftwareDriverPreference.PreferLavapipe =>
                    driver == WgpuSoftwareDriverKind.MesaLavapipe ? 100 : -1,
                _ => driver switch
                {
                    WgpuSoftwareDriverKind.GoogleVrooom => 60,
                    WgpuSoftwareDriverKind.MesaLavapipe => 50,
                    WgpuSoftwareDriverKind.MicrosoftWarp => 40,
                    WgpuSoftwareDriverKind.SwiftShader => 30,
                    _ => 20
                }
            };
        }

        if (adapterType == AdapterType.Cpu)
        {
            if (softwarePreference == WgpuSoftwareDriverPreference.DisallowSoftware)
            {
                return -1;
            }

            WgpuSoftwareDriverKind driver = IdentifySoftwareDriver(
                adapterType, adapterName, driverDescription, driverId);
            return softwarePreference switch
            {
                WgpuSoftwareDriverPreference.PreferVrooom =>
                    driver == WgpuSoftwareDriverKind.GoogleVrooom ? 40 : 10,
                WgpuSoftwareDriverPreference.PreferLavapipe =>
                    driver == WgpuSoftwareDriverKind.MesaLavapipe ? 40 : 10,
                _ => driver switch
                {
                    WgpuSoftwareDriverKind.GoogleVrooom => 30,
                    WgpuSoftwareDriverKind.MesaLavapipe => 25,
                    WgpuSoftwareDriverKind.MicrosoftWarp => 20,
                    WgpuSoftwareDriverKind.SwiftShader => 15,
                    _ => 10
                }
            };
        }

        return RankAdapterType(adapterType) * 100;
    }

    public static int SelectBestCandidateIndex<T>(
        IReadOnlyList<T> candidates,
        Func<T, (AdapterType AdapterType, string? Name, string? DriverDescription, uint DriverId)> describe,
        bool forceFallbackAdapter,
        WgpuSoftwareDriverPreference softwarePreference = WgpuSoftwareDriverPreference.Auto)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(describe);

        int bestIndex = -1;
        int bestScore = -1;
        for (int index = 0; index < candidates.Count; index++)
        {
            var info = describe(candidates[index]);
            int score = ScoreCandidate(
                info.AdapterType,
                info.Name,
                info.DriverDescription,
                forceFallbackAdapter,
                softwarePreference,
                info.DriverId);
            if (score > bestScore)
            {
                bestScore = score;
                bestIndex = index;
            }
        }

        return bestIndex;
    }

    public static void ValidateSelectedAdapter(
        AdapterType adapterType,
        string? adapterName,
        string? driverDescription,
        bool forceFallbackAdapter,
        WgpuSoftwareDriverPreference softwarePreference,
        uint driverId = 0)
    {
        if (forceFallbackAdapter && softwarePreference == WgpuSoftwareDriverPreference.DisallowSoftware)
        {
            throw new NotSupportedException(
                "ForceFallbackAdapter cannot be combined with WgpuSoftwareDriverPreference.DisallowSoftware.");
        }

        if (forceFallbackAdapter && adapterType != AdapterType.Cpu)
        {
            throw new NotSupportedException(
                $"A CPU software adapter was required, but the backend selected {adapterType} ('{adapterName}').");
        }

        if (softwarePreference == WgpuSoftwareDriverPreference.DisallowSoftware &&
            adapterType == AdapterType.Cpu)
        {
            throw new NotSupportedException(
                $"Software adapters are disallowed, but the backend selected CPU adapter '{adapterName}'.");
        }

        if (forceFallbackAdapter)
        {
            WgpuSoftwareDriverKind driver = IdentifySoftwareDriver(
                adapterType, adapterName, driverDescription, driverId);
            if (softwarePreference == WgpuSoftwareDriverPreference.PreferVrooom &&
                driver != WgpuSoftwareDriverKind.GoogleVrooom)
            {
                throw new NotSupportedException(
                    $"Google VROOOM CPU adapter was explicitly requested, but the backend selected '{adapterName}' ({driver}).");
            }

            if (softwarePreference == WgpuSoftwareDriverPreference.PreferLavapipe &&
                driver != WgpuSoftwareDriverKind.MesaLavapipe)
            {
                throw new NotSupportedException(
                    $"Mesa Lavapipe CPU adapter was explicitly requested, but the backend selected '{adapterName}' ({driver}).");
            }
        }
    }

    public static string FormatSoftwareTelemetryTag(
        AdapterType adapterType,
        string? adapterName,
        string? driverDescription,
        uint driverId = 0)
    {
        if (adapterType != AdapterType.Cpu)
        {
            return string.Empty;
        }

        return IdentifySoftwareDriver(adapterType, adapterName, driverDescription, driverId) switch
        {
            WgpuSoftwareDriverKind.GoogleVrooom =>
                $"[Software: Google VROOOM CPU {GoogleVrooomConformanceVersion}]",
            WgpuSoftwareDriverKind.MesaLavapipe => "[Software: Mesa Lavapipe CPU]",
            WgpuSoftwareDriverKind.MicrosoftWarp => "[Software: Microsoft WARP CPU]",
            WgpuSoftwareDriverKind.SwiftShader => "[Software: SwiftShader CPU]",
            _ => "[Software: CPU]"
        };
    }

    public static string FormatObservedPresentationPath(
        string basePath,
        WgpuAdapterSelectionDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(basePath);
        ArgumentNullException.ThrowIfNull(diagnostics);

        string tag = diagnostics.SoftwareTelemetryTag;
        if (string.IsNullOrEmpty(tag) ||
            basePath.Contains(SoftwareTelemetryPrefix, StringComparison.Ordinal))
        {
            return basePath;
        }

        return string.IsNullOrEmpty(basePath) ? tag : $"{basePath} {tag}";
    }

    public static bool IsHardwareQualificationAdmissible(
        string? observedPresentationPath,
        AdapterType adapterType)
    {
        if (adapterType == AdapterType.Cpu)
        {
            return false;
        }

        return string.IsNullOrEmpty(observedPresentationPath) ||
               !observedPresentationPath.Contains(SoftwareTelemetryPrefix, StringComparison.Ordinal);
    }

    private static bool ContainsOrdinalIgnoreCase(string? source, string value) =>
        !string.IsNullOrEmpty(source) &&
        source.Contains(value, StringComparison.OrdinalIgnoreCase);
}

