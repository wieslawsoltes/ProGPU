namespace ProGPU.Backend;

/// <summary>
/// Synchronized ray tracing execution tiers shared across ProGPU Rust, C++, and .NET/C#.
/// </summary>
public enum RayTracingTier : uint
{
    /// <summary>Ray tracing is not supported on the current runtime provider.</summary>
    Unsupported = 0,
    /// <summary>Deterministic CPU SAH-BVH reference path tracer.</summary>
    CpuReference = 1,
    /// <summary>Portable WGSL compute shader SAH-BVH path tracer.</summary>
    ComputeBvh = 2,
    /// <summary>Hardware inline ray queries (<c>EXPERIMENTAL_RAY_QUERY</c>).</summary>
    HardwareRayQuery = 3,
    /// <summary>Hardware ray tracing pipelines (<c>EXPERIMENTAL_RAY_TRACING_PIPELINES</c>, wgpu 31 PR #10144).</summary>
    HardwarePipeline = 4,
}

/// <summary>
/// Capability report describing ray tracing support on the active ProGPU provider.
/// </summary>
public sealed record RayTracingCapabilities(
    RayTracingTier BestTier,
    bool SupportsRayTracingPipelines,
    bool SupportsRayTracingPipelinesIndirect,
    bool SupportsRayTracingInvocationReorder,
    bool SupportsRayQuery,
    bool SupportsComputeBvh,
    uint MaxBlasPrimitiveCount,
    uint MaxBlasGeometryCount,
    uint MaxTlasInstanceCount,
    string UnsupportedReason);

/// <summary>
/// Thrown when hardware ray tracing pipelines or acceleration structures are requested on a
/// provider that does not expose WebGPU ray tracing extensions (such as the .NET Silk.NET
/// WebGPU / wgpu-native / Dawn C ABI stack).
/// </summary>
public sealed class RayTracingNotSupportedException : NotSupportedException
{
    public RayTracingNotSupportedException()
        : base(RayTracingSupport.UnsupportedReason)
    {
    }

    public RayTracingNotSupportedException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// .NET/C# parity entry point for ProGPU ray tracing capability reporting.
/// Hardware ray tracing pipelines (wgpu 31 PR #10144) and ray queries are currently available
/// through the native Rust <c>progpu::ray_tracing</c> engine on <c>wgpu 31+</c>; the .NET
/// Silk.NET WebGPU / wgpu-native / Dawn C ABI providers do not yet expose WebGPU ray tracing
/// extensions, so callers receive an explicit capability report or
/// <see cref="RayTracingNotSupportedException"/>.
/// </summary>
public static class RayTracingSupport
{
    public const string UnsupportedReason =
        "Hardware ray tracing pipelines (wgpu 31 PR #10144) and ray queries require wgpu 31+ " +
        "(currently implemented in the ProGPU Rust backend `progpu::ray_tracing`). The .NET/C# " +
        "WebGPU C ABI providers (Silk.NET wgpu-native / Dawn) do not yet expose WebGPU ray " +
        "tracing pipeline or acceleration structure extensions.";

    /// <summary>
    /// Returns the honest capability report for the .NET/C# WebGPU C ABI backend.
    /// </summary>
    public static RayTracingCapabilities QueryCapabilities() => new(
        BestTier: RayTracingTier.Unsupported,
        SupportsRayTracingPipelines: false,
        SupportsRayTracingPipelinesIndirect: false,
        SupportsRayTracingInvocationReorder: false,
        SupportsRayQuery: false,
        SupportsComputeBvh: false,
        MaxBlasPrimitiveCount: 0,
        MaxBlasGeometryCount: 0,
        MaxTlasInstanceCount: 0,
        UnsupportedReason: UnsupportedReason);

    /// <summary>
    /// Throws <see cref="RayTracingNotSupportedException"/> with a clear diagnostic message
    /// when hardware ray tracing is unavailable on the .NET/C# provider.
    /// </summary>
    public static void EnsureHardwareRayTracingSupported() =>
        throw new RayTracingNotSupportedException(UnsupportedReason);
}
