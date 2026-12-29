using System.Collections.Concurrent;
using FerroUI.Host.Interop;
using Microsoft.UI.Xaml;
using ProGPU.Backend;
using ProGPU.Rendering.Abstractions;
using ProGPU.Rendering.FerroUI;
using ProGPU.Windowing.Abstractions;
using ProGPU.Windowing.FerroUI;
using ProGPU.WinUI.Platform;
using Xunit;

namespace ProGPU.FerroUI.Tests;

[Collection("ProGpuRegistrySerial")]
public sealed class SurfaceHandleAndWinUiSeamTests : IDisposable
{
    public SurfaceHandleAndWinUiSeamTests()
    {
        ProGpuWindowingRegistry.Reset();
        ProGpuRenderingRegistry.Reset();
    }

    public void Dispose()
    {
        ProGpuWindowingRegistry.Reset();
        ProGpuRenderingRegistry.Reset();
    }

    [Theory]
    [InlineData(FerroHostRawWindowKind.Win32, FerroHostRawDisplayKind.Windows, 0x1001UL, 0x2002UL, 0UL, ProGpuSurfaceKind.Win32, true, true)]
    [InlineData(FerroHostRawWindowKind.AppKit, FerroHostRawDisplayKind.AppKit, 0x3003UL, 0x4004UL, 0UL, ProGpuSurfaceKind.AppKit, true, true)]
    [InlineData(FerroHostRawWindowKind.UiKit, FerroHostRawDisplayKind.UiKit, 0x5005UL, 0UL, 0UL, ProGpuSurfaceKind.UiKit, true, true)]
    [InlineData(FerroHostRawWindowKind.Wayland, FerroHostRawDisplayKind.Wayland, 0x6006UL, 0UL, 0x7007UL, ProGpuSurfaceKind.Wayland, true, true)]
    [InlineData(FerroHostRawWindowKind.Xlib, FerroHostRawDisplayKind.Xlib, 0x8008UL, 0UL, 0x9009UL, ProGpuSurfaceKind.Xlib, true, true)]
    [InlineData(FerroHostRawWindowKind.Xcb, FerroHostRawDisplayKind.Xcb, 0xA00AUL, 0UL, 0xB00BUL, ProGpuSurfaceKind.Xcb, true, true)]
    [InlineData(FerroHostRawWindowKind.AndroidNdk, FerroHostRawDisplayKind.Android, 0xC00CUL, 0UL, 0UL, ProGpuSurfaceKind.Android, true, true)]
    [InlineData(FerroHostRawWindowKind.WebCanvas, FerroHostRawDisplayKind.Web, 0xD00DUL, 0UL, 0UL, ProGpuSurfaceKind.Web, true, false)]
    [InlineData(FerroHostRawWindowKind.DrmGbm, FerroHostRawDisplayKind.Drm, 0xE00EUL, 0UL, 0xF00FUL, ProGpuSurfaceKind.DrmGbm, true, false)]
    [InlineData(FerroHostRawWindowKind.None, FerroHostRawDisplayKind.None, 0UL, 0UL, 0UL, ProGpuSurfaceKind.Headless, false, true)]
    public void FerroSurfaceHandleMapper_MapsAllPlatformHandlesAccurately(
        FerroHostRawWindowKind rawWinKind,
        FerroHostRawDisplayKind rawDispKind,
        ulong winPtr,
        ulong extraPtr,
        ulong dispPtr,
        ProGpuSurfaceKind expectedKind,
        bool expectedPresentable,
        bool expectedWgpuSupported)
    {
        var raw = new FerroHostRawHandles
        {
            WindowKind = rawWinKind,
            DisplayKind = rawDispKind,
            WindowPtr = winPtr,
            ExtraPtr = extraPtr,
            DisplayPtr = dispPtr,
        };
        var metrics = new FerroHostWindowMetrics
        {
            LogicalWidth = 640f,
            LogicalHeight = 480f,
            PhysicalWidth = 1280u,
            PhysicalHeight = 960u,
            ScaleFactor = 2.0f,
            DesktopScaling = 2.0f,
            WindowState = FerroHostWindowState.Normal,
        };

        ProGpuSurfaceHandle handle = FerroSurfaceHandleMapper.ToSurfaceHandle(in raw, in metrics);

        Assert.Equal(expectedKind, handle.Kind);
        Assert.Equal(expectedPresentable, handle.IsPresentable);
        Assert.True(handle.IsValid);
        Assert.Equal(1280u, handle.Width);
        Assert.Equal(960u, handle.Height);
        Assert.Equal(2.0f, handle.ScaleFactor);
        Assert.Equal(expectedWgpuSupported, WgpuContext.IsSurfaceHandleSupported(in handle));

        if (expectedPresentable)
        {
            Assert.Equal(unchecked((nint)winPtr), handle.WindowHandle);
            Assert.Equal(unchecked((nint)extraPtr), handle.ExtraHandle);
            Assert.Equal(unchecked((nint)dispPtr), handle.DisplayHandle);
        }
    }

    [Fact]
    public void WgpuContext_RejectsEmptyOrIncompleteSurfaceHandles()
    {
        Assert.False(WgpuContext.IsSurfaceHandleSupported(ProGpuSurfaceHandle.Empty));
        var missingDisplay = new ProGpuSurfaceHandle(ProGpuSurfaceKind.Wayland, 0x1234, 0, 0, 800, 600, 1f);
        Assert.False(missingDisplay.IsValid);
        Assert.False(WgpuContext.IsSurfaceHandleSupported(in missingDisplay));

        using var ctx = new WgpuContext();
        Assert.Throws<NotSupportedException>(() => ctx.Initialize(in missingDisplay));
    }

    [Fact]
    public void FerroRenderMapper_RoundTripsAllRenderBackendsAndStats()
    {
        ProGpuRenderBackendKind[] ferroBackends =
        [
            ProGpuRenderBackendKind.Auto,
            ProGpuRenderBackendKind.FerroUISkia,
            ProGpuRenderBackendKind.FerroUISkiaGraphite,
            ProGpuRenderBackendKind.FerroUIVelloCpu,
            ProGpuRenderBackendKind.FerroUIVelloHybrid,
            ProGpuRenderBackendKind.FerroUIVelloGpu,
            ProGpuRenderBackendKind.FerroUIDirect2D,
            ProGpuRenderBackendKind.FerroUIQuartz,
            ProGpuRenderBackendKind.FerroUIProGpu,
            ProGpuRenderBackendKind.FerroUIProGpuRust,
            ProGpuRenderBackendKind.Headless,
        ];

        foreach (ProGpuRenderBackendKind kind in ferroBackends)
        {
            Assert.True(FerroRenderMapper.TryToHostRenderBackend(kind, out FerroHostRenderBackend host));
            Assert.Equal(kind, FerroRenderMapper.FromHostRenderBackend(host));
        }

        var nativeStats = new FerroHostFrameStats
        {
            DirtyRectCount = 3u,
            VisualsRendered = 12u,
            VisualsCulled = 4u,
            DrawOpsExecuted = 42u,
            FrameTimeUs = 850UL,
            ActiveAnimations = 2u,
            FullRedraw = 1u,
        };
        ProGpuFrameStats stats = FerroRenderMapper.ToFrameStats(in nativeStats);
        Assert.Equal(3u, stats.DirtyRectCount);
        Assert.Equal(12u, stats.VisualsRendered);
        Assert.Equal(4u, stats.VisualsCulled);
        Assert.Equal(42u, stats.DrawOpsExecuted);
        Assert.Equal(850UL, stats.FrameTimeUs);
        Assert.Equal(2u, stats.ActiveAnimations);
        Assert.True(stats.FullRedraw);

        Assert.False(FerroRenderMapper.HasCapabilityForBackend(FerroHostCapabilities.RenSkia, ProGpuRenderBackendKind.FerroUISkiaGraphite));
        Assert.True(FerroRenderMapper.HasCapabilityForBackend(FerroHostCapabilities.RenSkiaGraphite, ProGpuRenderBackendKind.FerroUISkiaGraphite));
        Assert.False(FerroSurfaceHandleMapper.HasCapabilityForBackend(FerroHostCapabilities.WinHeadless, ProGpuWindowBackendKind.Android));
        Assert.True(FerroSurfaceHandleMapper.HasCapabilityForBackend(FerroHostCapabilities.WinAndroid, ProGpuWindowBackendKind.Android));
        Assert.False(FerroSurfaceHandleMapper.HasCapabilityForBackend(FerroHostCapabilities.WinHeadless, ProGpuWindowBackendKind.IOS));
        Assert.True(FerroSurfaceHandleMapper.HasCapabilityForBackend(FerroHostCapabilities.WinIOS, ProGpuWindowBackendKind.IOS));
        Assert.False(FerroSurfaceHandleMapper.HasCapabilityForBackend(FerroHostCapabilities.WinHeadless, ProGpuWindowBackendKind.Browser));
        Assert.True(FerroSurfaceHandleMapper.HasCapabilityForBackend(FerroHostCapabilities.WinBrowser, ProGpuWindowBackendKind.Browser));
        Assert.False(FerroSurfaceHandleMapper.HasCapabilityForBackend(FerroHostCapabilities.WinHeadless, ProGpuWindowBackendKind.LinuxFb));
        Assert.True(FerroSurfaceHandleMapper.HasCapabilityForBackend(FerroHostCapabilities.WinLinuxFb, ProGpuWindowBackendKind.LinuxFb));
    }

    [Fact]
    public void AppBuilder_PluggableWindowHost_ActivatesPumpsAndClosesWithoutSilkNet()
    {
        var mockPlatform = new MockHeadlessWindowingPlatform();
        ProGpuWindowingRegistry.Register(mockPlatform);

        AppRunner<TestWinUiApp> runner = AppBuilder<TestWinUiApp>.Configure()
            .WithTitle("FerroUI Hosted")
            .WithSize(640, 360)
            .UseFerroUI(ProGpuWindowBackendKind.Headless, ProGpuRenderBackendKind.FerroUIVelloCpu)
            .Build();

        Assert.Equal(ProGpuWindowBackendKind.Headless, runner.ConfiguredWindowingBackend);
        Assert.Equal(ProGpuRenderBackendKind.FerroUIVelloCpu, runner.ConfiguredRenderingBackend);

        using PluggableWindowHost? host = runner.TryCreatePluggableWindowHost();
        Assert.NotNull(host);
        Assert.Same(mockPlatform, host!.WindowingPlatform);

        IWindowHost? prev = WindowHostServices.Current;
        WindowHostServices.Current = host;
        try
        {
            var win = new Window { Title = "Test Window", Width = 640, Height = 360 };
            bool closedFired = false;
            win.Closed += (_, _) => closedFired = true;

            win.Activate();
            Assert.Equal(1, host.ActiveWindowCount);
            Assert.True(win.Visible);
            Assert.NotNull(mockPlatform.LastWindow);
            Assert.True(mockPlatform.LastWindow!.Shown);

            // Pump a focus lost + close requested event through the pluggable event loop
            mockPlatform.LastLoop!.Enqueue(new ProGpuInputEvent
            {
                Kind = ProGpuEventKind.Focused,
                WindowId = mockPlatform.LastWindow.WindowId,
                Focused = false,
            });
            mockPlatform.LastLoop.Enqueue(new ProGpuInputEvent
            {
                Kind = ProGpuEventKind.CloseRequested,
                WindowId = mockPlatform.LastWindow.WindowId,
            });

            int processed = host.PumpOnce(0u);
            Assert.Equal(2, processed);
            Assert.Equal(0, host.ActiveWindowCount);
            Assert.True(closedFired);
        }
        finally
        {
            WindowHostServices.Current = prev;
        }
    }

    [Fact]
    public void AppBuilder_DefaultWithoutPluggableOverride_PreservesSilkNetDesktopLoop()
    {
        AppRunner<TestWinUiApp> runner = AppBuilder<TestWinUiApp>.Configure().Build();
        Assert.Null(runner.TryCreatePluggableWindowHost());

        AppRunner<TestWinUiApp> silkRunner = AppBuilder<TestWinUiApp>.Configure()
            .WithWindowingPlatform(ProGpuSilkNetWindowingPlatform.Instance)
            .Build();
        Assert.Null(silkRunner.TryCreatePluggableWindowHost());
    }

    [Fact]
    public async Task PluggableWindowHost_CanceledClose_PreservesActiveWindowAndRestoresClipboard()
    {
        var mockPlatform = new MockHeadlessWindowingPlatform();
        ProGpuWindowingRegistry.Register(mockPlatform);

        Func<string>? origGet = ClipboardHelper.PlatformGetText;
        Action<string>? origSet = ClipboardHelper.PlatformSetText;
        try
        {
            using var host = new PluggableWindowHost(mockPlatform, ProGpuWindowBackendKind.Headless);
            IWindowHost? prev = WindowHostServices.Current;
            WindowHostServices.Current = host;
            try
            {
                var dqController = Microsoft.UI.Dispatching.DispatcherQueueController.CreateOnCurrentThread();
                try
                {
                    var appWin = Microsoft.UI.Windowing.AppWindow.Create();
                    appWin.Closing += (_, e) => e.Cancel = true;
                    appWin.Show();

                    mockPlatform.LastLoop!.Enqueue(new ProGpuInputEvent
                    {
                        Kind = ProGpuEventKind.CloseRequested,
                        WindowId = mockPlatform.LastWindow!.WindowId,
                    });
                    _ = host.PumpOnce(0u);
                    Assert.Equal(1, host.ActiveWindowCount);
                    Assert.False(mockPlatform.LastWindow.IsDisposed);
                }
                finally
                {
                    await dqController.ShutdownQueueAsync();
                }
            }
            finally
            {
                WindowHostServices.Current = prev;
            }
        }
        finally
        {
            Assert.Same(origGet, ClipboardHelper.PlatformGetText);
            Assert.Same(origSet, ClipboardHelper.PlatformSetText);
        }
    }

    private sealed class TestWinUiApp : Application;

    private sealed class MockHeadlessWindowingPlatform : IProGpuWindowingPlatform
    {
        public MockEventLoop? LastLoop { get; private set; }
        public MockWindow? LastWindow => LastLoop?.LastWindow;

        public string Name => "MockHeadless";
        public ProGpuWindowBackendKind BackendKind => ProGpuWindowBackendKind.Headless;
        public int Priority => 200;
        public bool IsAvailable => true;
        public bool SupportsBackend(ProGpuWindowBackendKind backend)
            => backend is ProGpuWindowBackendKind.Auto or ProGpuWindowBackendKind.Headless or ProGpuWindowBackendKind.FerroUI;

        public IProGpuEventLoop CreateEventLoop(ProGpuWindowBackendKind backend = ProGpuWindowBackendKind.Auto)
        {
            LastLoop = new MockEventLoop(backend);
            return LastLoop;
        }
    }

    private sealed class MockEventLoop : IProGpuEventLoop
    {
        private readonly ConcurrentQueue<ProGpuInputEvent> _queue = new();
        private readonly MockClipboard _clipboard = new();
        public MockWindow? LastWindow { get; private set; }
        public ProGpuWindowBackendKind BackendKind { get; }
        public IProGpuClipboard Clipboard => _clipboard;
        public bool IsDisposed { get; private set; }

        public MockEventLoop(ProGpuWindowBackendKind kind) => BackendKind = kind;

        public void Enqueue(ProGpuInputEvent ev) => _queue.Enqueue(ev);

        public IProGpuWindow CreateWindow(in ProGpuWindowOptions options)
        {
            LastWindow = new MockWindow(1UL, BackendKind, options.Width, options.Height);
            return LastWindow;
        }

        public int PumpEvents(uint timeoutMs, Span<ProGpuInputEvent> destination)
        {
            int count = 0;
            while (count < destination.Length && _queue.TryDequeue(out var ev))
            {
                destination[count++] = ev;
            }
            return count;
        }

        public int PumpEvents(uint timeoutMs, Action<ProGpuInputEvent> onEvent)
        {
            int count = 0;
            while (_queue.TryDequeue(out var ev))
            {
                onEvent(ev);
                count++;
            }
            return count;
        }

        public void Wake() { }
        public void PostUserEvent(ulong tag, ulong payload)
            => _queue.Enqueue(new ProGpuInputEvent { Kind = ProGpuEventKind.UserEvent, UserTag = tag, UserPayload = payload });
        public IReadOnlyList<ProGpuScreenInfo> EnumerateScreens() => Array.Empty<ProGpuScreenInfo>();
        public void Dispose() => IsDisposed = true;
    }

    private sealed class MockClipboard : IProGpuClipboard
    {
        private string _text = string.Empty;
        public string GetText() => _text;
        public void SetText(string text) => _text = text;
        public bool TryGetText(out string text) { text = _text; return true; }
    }

    private sealed class MockWindow : IProGpuWindow
    {
        private float _w;
        private float _h;
        public bool Shown { get; private set; }
        public ulong WindowId { get; }
        public ProGpuWindowBackendKind BackendKind { get; }
        public bool IsDisposed { get; private set; }

        public MockWindow(ulong id, ProGpuWindowBackendKind kind, float w, float h)
        {
            WindowId = id;
            BackendKind = kind;
            _w = w;
            _h = h;
        }

        public void Show() => Shown = true;
        public void Hide() => Shown = false;
        public void RequestRedraw() { }
        public void SetTitle(string title) { }
        public void SetSize(float width, float height) { _w = width; _h = height; }
        public void SetPosition(int x, int y) { }
        public void SetState(ProGpuWindowState state) { }
        public void SetDecorations(ProGpuWindowDecorations decorations) { }
        public void SetTopMost(bool topMost) { }
        public void SetEnabled(bool enabled) { }
        public void SetParent(IProGpuWindow? parent) { }
        public void SetCursor(ProGpuCursorShape cursor) { }
        public void SetCustomCursorRgba(uint width, uint height, int hotspotX, int hotspotY, ReadOnlySpan<byte> rgba) { }
        public void SetIconRgba(uint width, uint height, ReadOnlySpan<byte> rgba) { }
        public void SetImeRect(float x, float y, float width, float height) { }
        public ProGpuWindowMetrics GetMetrics() => new(_w, _h, (uint)_w, (uint)_h, 1f, 1f, 0, 0, ProGpuWindowState.Normal, 0u);
        public ProGpuSurfaceHandle GetSurfaceHandle() => ProGpuSurfaceHandle.CreateHeadless((uint)_w, (uint)_h, 1f);
        public void Dispose() => IsDisposed = true;
    }
}
