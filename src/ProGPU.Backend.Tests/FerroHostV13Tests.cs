using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FerroUI.Host.Interop;
using ProGPU.Windowing.Abstractions;
using ProGPU.Windowing.FerroUI;
using Xunit;

namespace ProGPU.Backend.Tests;

public sealed class FerroHostV13Tests
{
    [Fact]
    public void AbiV13StructSizesAndConstantsMatchCHeader()
    {
        Assert.Equal(16, Unsafe.SizeOf<FerroHostEventRingHeader>());
        Assert.Equal(96, Unsafe.SizeOf<FerroHostEventRecord>());
        Assert.Equal(16, Unsafe.SizeOf<FerroHostSceneRingHeader>());
        Assert.Equal(32, Unsafe.SizeOf<FerroHostFrameStats>());
        Assert.Equal(24, Unsafe.SizeOf<FerroHostHitResult>());
        Assert.Equal(120, Unsafe.SizeOf<FerroHostUiQuad>());
        Assert.Equal(48, Unsafe.SizeOf<FerroHostInsets>());
        Assert.Equal(32, Unsafe.SizeOf<FerroHostTextInputOptions>());
        Assert.Equal(32, Unsafe.SizeOf<FerroHostThemeInfo>());
        Assert.Equal(IntPtr.Size == 8 ? 64 : 48, Unsafe.SizeOf<FerroHostFileDialogDesc>());
        Assert.Equal(1u, FerroHostConstants.AbiVersion);
        Assert.Equal(1UL << 23, (ulong)FerroHostCapabilities.MobileNative);
        Assert.Equal(1UL << 24, (ulong)FerroHostCapabilities.AsyncDialogs);
        Assert.Equal(1UL << 25, (ulong)FerroHostCapabilities.DragDrop);
        Assert.Equal(1UL << 26, (ulong)FerroHostCapabilities.RawSurfaceRebind);
    }

    [Fact]
    public void EventMapperMapsAllV13MobileBrowserAndDesktopEvents()
    {
        var insets = new FerroHostEventRecord
        {
            Kind = FerroHostEventKind.InsetsChanged,
            Window = 7,
            Flags = 1u,
            F32_0 = 12f,
            F32_1 = 44f,
            F32_2 = 12f,
            F32_3 = 34f,
        };
        var mappedInsets = FerroEventMapper.MapEvent(in insets);
        Assert.Equal(ProGpuEventKind.InsetsChanged, mappedInsets.Kind);
        Assert.Equal(12f, mappedInsets.InsetLeft);
        Assert.Equal(44f, mappedInsets.InsetTop);
        Assert.Equal(12f, mappedInsets.InsetRight);
        Assert.Equal(34f, mappedInsets.InsetBottom);

        var inputPane = new FerroHostEventRecord
        {
            Kind = FerroHostEventKind.InputPaneChanged,
            Window = 7,
            Flags = 1u,
            F32_0 = 0f,
            F32_1 = 520f,
            F32_2 = 412f,
            F32_3 = 300f,
        };
        var mappedPane = FerroEventMapper.MapEvent(in inputPane);
        Assert.Equal(ProGpuEventKind.InputPaneChanged, mappedPane.Kind);
        Assert.True(mappedPane.Occluded);
        Assert.Equal(300f, mappedPane.Height);

        var back = new FerroHostEventRecord
        {
            Kind = FerroHostEventKind.BackRequested,
            Window = 7,
            Flags = 2u,
            F32_0 = 0.5f,
            F32_1 = 16f,
            F32_2 = 300f,
            I32_0 = 1,
        };
        var mappedBack = FerroEventMapper.MapEvent(in back);
        Assert.Equal(ProGpuEventKind.BackRequested, mappedBack.Kind);
        Assert.Equal(2u, mappedBack.BackPhase);
        Assert.Equal(0.5f, mappedBack.BackProgress);

        var asyncRes = new FerroHostEventRecord
        {
            Kind = FerroHostEventKind.AsyncResult,
            U64_0 = 42,
            I32_0 = 0,
            I32_1 = 128,
        };
        var mappedAsync = FerroEventMapper.MapEvent(in asyncRes);
        Assert.Equal(ProGpuEventKind.AsyncResult, mappedAsync.Kind);
        Assert.Equal(42UL, mappedAsync.AsyncRequestId);
        Assert.Equal(128, mappedAsync.AsyncByteLength);

        var dnd = new FerroHostEventRecord
        {
            Kind = FerroHostEventKind.DragDrop,
            Window = 7,
            Flags = 2u,
            F32_0 = 120f,
            F32_1 = 80f,
            I32_0 = 3,
        };
        var mappedDnd = FerroEventMapper.MapEvent(in dnd);
        Assert.Equal(ProGpuEventKind.DragDrop, mappedDnd.Kind);
        Assert.Equal(120.0, mappedDnd.X);
        Assert.Equal(80.0, mappedDnd.Y);
    }

    [Fact]
    public void SurfaceHandleMapperRoundTripsMetalLayerAndWebHandles()
    {
        Assert.Equal(
            ProGpuSurfaceKind.MetalLayer,
            FerroSurfaceHandleMapper.MapSurfaceKind(FerroHostRawWindowKind.MetalLayer, FerroHostRawDisplayKind.AppKit));
        Assert.Equal(
            ProGpuSurfaceKind.Web,
            FerroSurfaceHandleMapper.MapSurfaceKind(FerroHostRawWindowKind.WebCanvas, FerroHostRawDisplayKind.Web));
        Assert.Equal(
            ProGpuSurfaceKind.Web,
            FerroSurfaceHandleMapper.MapSurfaceKind(FerroHostRawWindowKind.WebSelector, FerroHostRawDisplayKind.Web));

        var rawHandles = new FerroHostRawHandles
        {
            WindowKind = FerroHostRawWindowKind.MetalLayer,
            DisplayKind = FerroHostRawDisplayKind.AppKit,
            WindowPtr = 0x1234UL,
        };
        var metrics = new FerroHostWindowMetrics
        {
            PhysicalWidth = 800,
            PhysicalHeight = 600,
            ScaleFactor = 2.0f,
        };
        var surface = FerroSurfaceHandleMapper.ToSurfaceHandle(in rawHandles, in metrics);
        Assert.Equal(ProGpuSurfaceKind.MetalLayer, surface.Kind);
        Assert.Equal((nint)0x1234, surface.WindowHandle);
        Assert.Equal(800u, surface.Width);
        Assert.Equal(600u, surface.Height);
    }

    [Fact]
    public void NativeV13SessionRoundTripWhenLibraryAvailable()
    {
        if (!FerroHostLibraryLoader.IsAvailable)
            return;

        var platform = new FerroWindowingPlatform();
        using var loop = platform.CreateEventLoop(ProGpuWindowBackendKind.Headless);
        var themeProvider = loop.TryGetService<IProGpuSystemThemeProvider>();
        Assert.NotNull(themeProvider);
        _ = themeProvider!.GetTheme();

        var adapter = Assert.IsType<FerroEventLoopAdapter>(loop);
        var injected = new FerroHostEventRecord
        {
            Kind = FerroHostEventKind.BackRequested,
            Window = 0,
            Flags = 1u,
        };
        adapter.NativeEventLoop.InjectEvents(MemoryMarshal.CreateReadOnlySpan(ref injected, 1));
        var polled = new ProGpuInputEvent[16];
        int count = loop.PumpEvents(0, polled);
        bool foundBack = false;
        for (int i = 0; i < count; i++)
        {
            if (polled[i].Kind == ProGpuEventKind.BackRequested)
            {
                foundBack = true;
                break;
            }
        }
        Assert.True(foundBack);
    }
}
