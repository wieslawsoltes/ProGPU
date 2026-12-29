using System.Reflection;
using FerroUI.Host.Interop;
using ProGPU.Backend;
using ProGPU.Rendering.Abstractions;
using ProGPU.Rendering.FerroUI;
using ProGPU.Windowing.Abstractions;
using ProGPU.Windowing.FerroUI;
using Xunit;

namespace ProGPU.FerroUI.Tests;

[CollectionDefinition("ProGpuRegistrySerial", DisableParallelization = true)]
public sealed class ProGpuRegistrySerialCollection;

[Collection("ProGpuRegistrySerial")]
public sealed class SilkNetIsolationAndRegistryTests : IDisposable
{
    private readonly string? _prevWindowingEnv;
    private readonly string? _prevRenderEnv;

    public SilkNetIsolationAndRegistryTests()
    {
        _prevWindowingEnv = Environment.GetEnvironmentVariable(ProGpuWindowingRegistry.EnvVarBackend);
        _prevRenderEnv = Environment.GetEnvironmentVariable(ProGpuRenderingRegistry.EnvVarBackend);
        Environment.SetEnvironmentVariable(ProGpuWindowingRegistry.EnvVarBackend, null);
        Environment.SetEnvironmentVariable(ProGpuRenderingRegistry.EnvVarBackend, null);
        ProGpuWindowingRegistry.Reset();
        ProGpuRenderingRegistry.Reset();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ProGpuWindowingRegistry.EnvVarBackend, _prevWindowingEnv);
        Environment.SetEnvironmentVariable(ProGpuRenderingRegistry.EnvVarBackend, _prevRenderEnv);
        ProGpuWindowingRegistry.Reset();
        ProGpuRenderingRegistry.Reset();
    }

    [Theory]
    [InlineData(typeof(ProGpuSurfaceHandle))]
    [InlineData(typeof(ProGpuRenderBackendKind))]
    [InlineData(typeof(FerroHostConstants))]
    [InlineData(typeof(FerroWindowingPlatform))]
    [InlineData(typeof(FerroRenderBackend))]
    public void StandaloneFerroUIAndAbstractionAssemblies_HaveZeroSilkNetDependencies(Type anchorType)
    {
        Assembly asm = anchorType.Assembly;
        AssemblyName[] referenced = asm.GetReferencedAssemblies();
        Assert.DoesNotContain(referenced, r => r.Name is not null && r.Name.StartsWith("Silk.NET", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WindowingRegistry_SwitchesBetweenFerroUIAndSilkNetByPriorityAndExplicitBackend()
    {
        var mockFerro = new FakeWindowingPlatform("FerroUI-Mock", ProGpuWindowBackendKind.FerroUI, priority: 100, available: true,
            ProGpuWindowBackendKind.Auto, ProGpuWindowBackendKind.FerroUI, ProGpuWindowBackendKind.Headless, ProGpuWindowBackendKind.Wayland, ProGpuWindowBackendKind.X11);
        var mockSilk = new FakeWindowingPlatform("SilkNet-Mock", ProGpuWindowBackendKind.SilkNet, priority: 50, available: true,
            ProGpuWindowBackendKind.Auto, ProGpuWindowBackendKind.SilkNet, ProGpuWindowBackendKind.X11);

        ProGpuWindowingRegistry.Register(mockSilk);
        ProGpuWindowingRegistry.Register(mockFerro);

        // Auto picks highest priority (FerroUI)
        Assert.Same(mockFerro, ProGpuWindowingRegistry.Resolve(ProGpuWindowBackendKind.Auto));

        // Explicit backend switches to SilkNet
        Assert.Same(mockSilk, ProGpuWindowingRegistry.Resolve(ProGpuWindowBackendKind.SilkNet));

        // Default override switches Auto to SilkNet
        ProGpuWindowingRegistry.SetDefault(ProGpuWindowBackendKind.SilkNet);
        Assert.Same(mockSilk, ProGpuWindowingRegistry.Resolve());

        // Environment variable respected when default is cleared
        ProGpuWindowingRegistry.SetDefault(null);
        Environment.SetEnvironmentVariable(ProGpuWindowingRegistry.EnvVarBackend, "silknet");
        Assert.Same(mockSilk, ProGpuWindowingRegistry.Resolve());

        Environment.SetEnvironmentVariable(ProGpuWindowingRegistry.EnvVarBackend, "ferroui");
        Assert.Same(mockFerro, ProGpuWindowingRegistry.Resolve());

        // Unregister falls back cleanly
        Assert.True(ProGpuWindowingRegistry.Unregister("FerroUI-Mock"));
        Environment.SetEnvironmentVariable(ProGpuWindowingRegistry.EnvVarBackend, null);
        Assert.Same(mockSilk, ProGpuWindowingRegistry.Resolve());
    }

    [Fact]
    public void WindowingRegistry_RealProvidersRegisterAndFallbackWhenNativeUnavailable()
    {
        FerroWindowingPlatform.Register();
        ProGpuSilkNetWindowingPlatform.Register();

        IReadOnlyList<IProGpuWindowingPlatform> platforms = ProGpuWindowingRegistry.GetRegisteredPlatforms();
        Assert.Equal(2, platforms.Count);
        Assert.Equal(FerroWindowingPlatform.ProviderName, platforms[0].Name);
        Assert.Equal(ProGpuSilkNetWindowingPlatform.ProviderName, platforms[1].Name);

        // Even without native lib, requiring availability falls back to SilkNet on desktop
        IProGpuWindowingPlatform resolved = ProGpuWindowingRegistry.Resolve(ProGpuWindowBackendKind.Auto, requireAvailable: true);
        if (FerroHostLibraryLoader.IsAvailable)
        {
            Assert.Same(FerroWindowingPlatform.Instance, resolved);
        }
        else
        {
            Assert.Same(ProGpuSilkNetWindowingPlatform.Instance, resolved);
        }

        // Explicit resolve with requireAvailable=false always finds FerroUI
        Assert.Same(
            FerroWindowingPlatform.Instance,
            ProGpuWindowingRegistry.Resolve(ProGpuWindowBackendKind.FerroUI, requireAvailable: false));
    }

    [Theory]
    [InlineData("auto", ProGpuWindowBackendKind.Auto)]
    [InlineData("ferroui", ProGpuWindowBackendKind.FerroUI)]
    [InlineData("ferro", ProGpuWindowBackendKind.FerroUI)]
    [InlineData("silknet", ProGpuWindowBackendKind.SilkNet)]
    [InlineData("glfw", ProGpuWindowBackendKind.SilkNet)]
    [InlineData("headless", ProGpuWindowBackendKind.Headless)]
    [InlineData("win32", ProGpuWindowBackendKind.Win32)]
    [InlineData("macos", ProGpuWindowBackendKind.MacOS)]
    [InlineData("wayland", ProGpuWindowBackendKind.Wayland)]
    [InlineData("x11", ProGpuWindowBackendKind.X11)]
    [InlineData("vnc", ProGpuWindowBackendKind.Vnc)]
    [InlineData("android", ProGpuWindowBackendKind.Android)]
    [InlineData("ios", ProGpuWindowBackendKind.IOS)]
    [InlineData("browser", ProGpuWindowBackendKind.Browser)]
    [InlineData("linuxfb", ProGpuWindowBackendKind.LinuxFb)]
    [InlineData("linux-framebuffer", ProGpuWindowBackendKind.LinuxFb)]
    public void WindowingRegistry_ParsesAllBackendNames(string raw, ProGpuWindowBackendKind expected)
    {
        Assert.True(ProGpuWindowingRegistry.TryParseBackendKind(raw, out ProGpuWindowBackendKind parsed));
        Assert.Equal(expected, parsed);
    }

    [Fact]
    public void RenderingRegistry_SwitchesBetweenBackendsAndRespectsEnvironmentVariable()
    {
        var mockFerro = new FakeRenderBackend("FerroUI-Mock", ProGpuRenderBackendKind.Auto, priority: 100, available: true,
            ProGpuRenderBackendKind.Auto, ProGpuRenderBackendKind.FerroUISkia, ProGpuRenderBackendKind.FerroUIVelloCpu, ProGpuRenderBackendKind.Headless);
        var mockWebGpu = new FakeRenderBackend("ProGpuWebGpu-Mock", ProGpuRenderBackendKind.ProGpuWebGpu, priority: 80, available: true,
            ProGpuRenderBackendKind.Auto, ProGpuRenderBackendKind.ProGpuWebGpu);

        ProGpuRenderingRegistry.Register(mockWebGpu);
        ProGpuRenderingRegistry.Register(mockFerro);

        Assert.Same(mockFerro, ProGpuRenderingRegistry.Resolve());
        Assert.Same(mockWebGpu, ProGpuRenderingRegistry.Resolve(ProGpuRenderBackendKind.ProGpuWebGpu));
        Assert.Same(mockFerro, ProGpuRenderingRegistry.Resolve(ProGpuRenderBackendKind.FerroUISkia));

        Environment.SetEnvironmentVariable(ProGpuRenderingRegistry.EnvVarBackend, "progpu-webgpu");
        Assert.Same(mockWebGpu, ProGpuRenderingRegistry.Resolve());

        Environment.SetEnvironmentVariable(ProGpuRenderingRegistry.EnvVarBackend, "vello-cpu");
        Assert.Same(mockFerro, ProGpuRenderingRegistry.Resolve());

        // Real FerroRenderBackend registration supports all FerroUI backends
        FerroRenderBackend.Register();
        Assert.True(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.FerroUISkia));
        Assert.True(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.FerroUISkiaGraphite));
        Assert.True(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.FerroUIVelloCpu));
        Assert.True(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.FerroUIVelloHybrid));
        Assert.True(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.FerroUIVelloGpu));
        Assert.True(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.FerroUIDirect2D));
        Assert.True(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.FerroUIQuartz));
        Assert.True(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.FerroUIProGpu));
        Assert.True(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.FerroUIProGpuRust));
        Assert.True(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.Headless));
        Assert.False(FerroRenderBackend.Instance.SupportsBackend(ProGpuRenderBackendKind.ProGpuWebGpu));
    }

    [Theory]
    [InlineData("auto", ProGpuRenderBackendKind.Auto)]
    [InlineData("ferroui-skia", ProGpuRenderBackendKind.FerroUISkia)]
    [InlineData("skia", ProGpuRenderBackendKind.FerroUISkia)]
    [InlineData("skia-graphite", ProGpuRenderBackendKind.FerroUISkiaGraphite)]
    [InlineData("graphite", ProGpuRenderBackendKind.FerroUISkiaGraphite)]
    [InlineData("vello-cpu", ProGpuRenderBackendKind.FerroUIVelloCpu)]
    [InlineData("vello-hybrid", ProGpuRenderBackendKind.FerroUIVelloHybrid)]
    [InlineData("vello-gpu", ProGpuRenderBackendKind.FerroUIVelloGpu)]
    [InlineData("direct2d", ProGpuRenderBackendKind.FerroUIDirect2D)]
    [InlineData("quartz", ProGpuRenderBackendKind.FerroUIQuartz)]
    [InlineData("ferroui-progpu", ProGpuRenderBackendKind.FerroUIProGpu)]
    [InlineData("ferroui-progpu-rust", ProGpuRenderBackendKind.FerroUIProGpuRust)]
    [InlineData("progpu-webgpu", ProGpuRenderBackendKind.ProGpuWebGpu)]
    [InlineData("headless", ProGpuRenderBackendKind.Headless)]
    public void RenderingRegistry_ParsesAllRenderBackendNames(string raw, ProGpuRenderBackendKind expected)
    {
        Assert.True(ProGpuRenderingRegistry.TryParseBackendKind(raw, out ProGpuRenderBackendKind parsed));
        Assert.Equal(expected, parsed);
    }

    private sealed class FakeWindowingPlatform : IProGpuWindowingPlatform
    {
        private readonly HashSet<ProGpuWindowBackendKind> _supported;

        public FakeWindowingPlatform(string name, ProGpuWindowBackendKind kind, int priority, bool available, params ProGpuWindowBackendKind[] supported)
        {
            Name = name;
            BackendKind = kind;
            Priority = priority;
            IsAvailable = available;
            _supported = new HashSet<ProGpuWindowBackendKind>(supported);
        }

        public string Name { get; }
        public ProGpuWindowBackendKind BackendKind { get; }
        public int Priority { get; }
        public bool IsAvailable { get; }
        public bool SupportsBackend(ProGpuWindowBackendKind backend) => _supported.Contains(backend);
        public IProGpuEventLoop CreateEventLoop(ProGpuWindowBackendKind backend = ProGpuWindowBackendKind.Auto)
            => throw new NotImplementedException();
    }

    private sealed class FakeRenderBackend : IProGpuRenderBackend
    {
        private readonly HashSet<ProGpuRenderBackendKind> _supported;

        public FakeRenderBackend(string name, ProGpuRenderBackendKind kind, int priority, bool available, params ProGpuRenderBackendKind[] supported)
        {
            Name = name;
            BackendKind = kind;
            Priority = priority;
            IsAvailable = available;
            _supported = new HashSet<ProGpuRenderBackendKind>(supported);
        }

        public string Name { get; }
        public ProGpuRenderBackendKind BackendKind { get; }
        public int Priority { get; }
        public bool IsAvailable { get; }
        public bool SupportsBackend(ProGpuRenderBackendKind backend) => _supported.Contains(backend);
        public IProGpuCompositorBackend CreateCompositor(
            ProGpuRenderBackendKind backend = ProGpuRenderBackendKind.Auto,
            ProGpuRendererOptions? rendererOptions = null,
            ProGpuCompositorOptions? compositorOptions = null)
            => throw new NotImplementedException();
    }
}
