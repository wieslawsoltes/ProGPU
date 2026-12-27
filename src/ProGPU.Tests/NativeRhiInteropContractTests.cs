using System.Runtime.InteropServices;
using ProGPU.Backend.Native;
using Xunit;

namespace ProGPU.Tests;

public sealed class NativeRhiInteropContractTests
{
    [Fact]
    public void GamingCapabilities_AreDistinctPowersOfTwo()
    {
        ulong[] caps =
        [
            NativeGamingCapabilities.D3d12Native,
            NativeGamingCapabilities.ExternalCommandList,
            NativeGamingCapabilities.XboxGdkxShim,
            NativeGamingCapabilities.MemoryBudgetGovernance,
            NativeGamingCapabilities.ZeroAllocFrameMode,
            NativeGamingCapabilities.CustomRhiSpi,
        ];

        ulong combined = 0;
        foreach (ulong cap in caps)
        {
            Assert.NotEqual(0UL, cap);
            Assert.Equal(0UL, cap & (cap - 1UL));
            Assert.Equal(0UL, combined & cap);
            combined |= cap;
        }
    }

    [Fact]
    public void ProfilerBackend_MatchesNativeAbiValues()
    {
        Assert.Equal(0U, (uint)NativeProfilerBackend.None);
        Assert.Equal(1U, (uint)NativeProfilerBackend.Pix);
        Assert.Equal(2U, (uint)NativeProfilerBackend.RenderDoc);
        Assert.Equal(3U, (uint)NativeProfilerBackend.Tracy);
        Assert.Equal(4U, (uint)NativeProfilerBackend.Custom);
    }

    [Fact]
    public void MemoryBudgetAndFrameAllocStructs_HaveExpectedAbiSizes()
    {
        Assert.Equal(32, Marshal.SizeOf<NativeMethods.MemoryBudgetOptions>());
        Assert.Equal(56, Marshal.SizeOf<NativeMethods.FrameAllocStats>());
    }

    [Fact]
    public void AsdSodbAndCookedShaderStructs_HaveExpectedAbiSizes()
    {
        Assert.Equal(64, Marshal.SizeOf<NativeSodbEntry>());
        Assert.Equal(40, Marshal.SizeOf<NativeSodbSummary>());
        Assert.Equal(40, Marshal.SizeOf<NativeAsdStats>());
        Assert.Equal(1U, (uint)NativeCookedShaderFormat.DxilSm66);
        Assert.Equal(4U, (uint)NativeCookedShaderFormat.HlslSm66);
        Assert.Equal(0x0FU, (uint)(
            NativeAcoOptimizationFlags.Fp16Math |
            NativeAcoOptimizationFlags.ScalarizedUniforms |
            NativeAcoOptimizationFlags.StaticRootSignature |
            NativeAcoOptimizationFlags.BranchlessSdf));
    }

    [Fact]
    public void HdrFsrAndColorVisionContracts_HaveExpectedAbiSizesAndValues()
    {
        Assert.Equal(5U, (uint)NativeRendererTextureFormat.Rgba16Float);
        Assert.Equal(6U, (uint)NativeRendererTextureFormat.Rgb10A2Unorm);
        Assert.Equal(1UL << 61, NativeGamingCapabilities.HdrCompositing);
        Assert.Equal(1UL << 62, NativeGamingCapabilities.FsrUpscalingOverlay);
        Assert.Equal(32, Marshal.SizeOf<NativeMethods.HdrOptions>());
        Assert.Equal(40, Marshal.SizeOf<NativeMethods.UpscaleOptions>());
        Assert.Equal(20, Marshal.SizeOf<NativeMethods.ColorVisionOptions>());
    }

    [Fact]
    public void Nv12P010VideoContracts_HaveExpectedAbiSizeAndValues()
    {
        Assert.Equal(1UL << 63, NativeGamingCapabilities.Nv12P010VideoImport);
        Assert.Equal(1U, (uint)NativeVideoPixelFormat.Nv12);
        Assert.Equal(2U, (uint)NativeVideoPixelFormat.P010);
        Assert.Equal(2U, (uint)NativeVideoColorMatrix.Bt2020);
        Assert.Equal(1U, (uint)NativeVideoTransfer.St2084Pq);
        Assert.Equal(80, Marshal.SizeOf<NativeMethods.VideoSurfaceDesc>());
    }
}
