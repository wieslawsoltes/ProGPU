using System.Runtime.InteropServices;
using ProGPU.Backend;
using Xunit;

namespace ProGPU.Tests;

public sealed class DesktopWebGpuLibraryPathTests
{
    private const string Library = "libwgpu_native.so";
    private static readonly string s_app = Path.Combine(Path.GetTempPath(), "app");

    private static string Asset(string rid) => Path.Combine(s_app, "runtimes", rid, "native", Library);

    [Fact]
    public void DistributionRidFallsBackToThePortableLinuxFolder()
    {
        string[] paths = WgpuContext.EnumerateDesktopWebGpuLibraryPaths(
            Library, s_app, "ubuntu.24.04-arm64", isLinux: true, Architecture.Arm64,
            path => path == Asset("linux-arm64")).ToArray();

        Assert.Equal(new[] { Asset("ubuntu.24.04-arm64"), Asset("linux-arm64"), Path.Combine(s_app, Library) }, paths);
    }

    [Theory]
    [InlineData("linux-x64", true)]
    [InlineData("osx-arm64", false)]
    public void PortableRidIsOfferedOnce(string rid, bool isLinux)
    {
        string[] paths = WgpuContext.EnumerateDesktopWebGpuLibraryPaths(
            Library, s_app, rid, isLinux, Architecture.X64, _ => true).ToArray();

        Assert.Equal(new[] { Asset(rid), Path.Combine(s_app, Library) }, paths);
    }
}
