using ProGPU.Backend;
using Xunit;

namespace ProGPU.Tests;

public sealed class RayTracingSupportTests
{
    [Fact]
    public void ManagedRayTracingReportsExplicitUnsupportedCapabilities()
    {
        RayTracingCapabilities caps = RayTracingSupport.QueryCapabilities();
        Assert.Equal(RayTracingTier.Unsupported, caps.BestTier);
        Assert.False(caps.SupportsRayTracingPipelines);
        Assert.False(caps.SupportsRayTracingPipelinesIndirect);
        Assert.False(caps.SupportsRayTracingInvocationReorder);
        Assert.False(caps.SupportsRayQuery);
        Assert.False(caps.SupportsComputeBvh);
        Assert.Contains("wgpu 31", caps.UnsupportedReason, StringComparison.Ordinal);
        Assert.Contains("ProGPU Rust", caps.UnsupportedReason, StringComparison.Ordinal);

        RayTracingNotSupportedException ex = Assert.Throws<RayTracingNotSupportedException>(
            RayTracingSupport.EnsureHardwareRayTracingSupported);
        Assert.Equal(RayTracingSupport.UnsupportedReason, ex.Message);
    }

    [Fact]
    public void CanonicalRayTracingShadersLoadAndFollowShaderRules()
    {
        (string Name, string Source, string ExpectedEntry)[] shaders =
        [
            ("RayTracingComputeBvh.wgsl", Shaders.RayTracingComputeBvhShader, "fn cs_ray_trace_bvh("),
            ("RayTracingQuery.wgsl", Shaders.RayTracingQueryShader, "fn cs_ray_trace_query("),
            ("RayTracingQueryVertexReturn.wgsl", Shaders.RayTracingQueryVertexReturnShader, "fn cs_ray_trace_query("),
            ("RayTracingPipeline.wgsl", Shaders.RayTracingPipelineShader, "fn ray_gen("),
            ("RayTracingPipelineReorder.wgsl", Shaders.RayTracingPipelineReorderShader, "fn ray_gen("),
        ];

        foreach ((string name, string source, string expectedEntry) in shaders)
        {
            Assert.StartsWith("// Algorithm:", source, StringComparison.Ordinal);
            Assert.Contains("// Time complexity:", source, StringComparison.Ordinal);
            Assert.Contains("// Space complexity:", source, StringComparison.Ordinal);
            Assert.Contains(expectedEntry, source, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\b(?:var|let|const)\s*(?:<[^>]+>\s*)?\s+packed\b", source);
        }

        Assert.Contains("enable wgpu_ray_query;", Shaders.RayTracingQueryShader, StringComparison.Ordinal);
        Assert.Contains("enable wgpu_ray_query_vertex_return;", Shaders.RayTracingQueryVertexReturnShader, StringComparison.Ordinal);
        Assert.Contains("getCommittedHitVertexPositions(", Shaders.RayTracingQueryVertexReturnShader, StringComparison.Ordinal);
        Assert.Contains("enable wgpu_ray_tracing_pipeline;", Shaders.RayTracingPipelineShader, StringComparison.Ordinal);
        Assert.Contains("@closest_hit", Shaders.RayTracingPipelineShader, StringComparison.Ordinal);
        Assert.Contains("@miss", Shaders.RayTracingPipelineShader, StringComparison.Ordinal);
        Assert.Contains("@builtin(hit_barycentrics)", Shaders.RayTracingPipelineShader, StringComparison.Ordinal);
        Assert.Contains("enable wgpu_ray_tracing_invocation_reorder;", Shaders.RayTracingPipelineReorderShader, StringComparison.Ordinal);
        Assert.Contains("hitObjectTraceRay(", Shaders.RayTracingPipelineReorderShader, StringComparison.Ordinal);
        Assert.Contains("reorderThread(", Shaders.RayTracingPipelineReorderShader, StringComparison.Ordinal);
        Assert.Contains("hitObjectExecuteShader(", Shaders.RayTracingPipelineReorderShader, StringComparison.Ordinal);
    }
}
