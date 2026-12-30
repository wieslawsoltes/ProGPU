using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using ProGPU.Backend;
using ProGPU.Rendering.Abstractions;
using ProGPU.Windowing.Abstractions;
using SilkKey = Silk.NET.Input.Key;
using SilkMouseButton = Silk.NET.Input.MouseButton;

namespace ProGPU.WinUI.Platform;

/// <summary>
/// Pluggable <see cref="IWindowHost"/> implementation driving WinUI <see cref="Window"/> instances
/// through any <see cref="IProGpuWindowingPlatform"/> (such as <c>FerroWindowingPlatform</c>)
/// without requiring <c>Silk.NET.Windowing.IWindow</c>.
/// </summary>
public sealed class PluggableWindowHost : IWindowHost, IWindowActivationHost, IDisposable
{
    private readonly IProGpuWindowingPlatform _windowingPlatform;
    private readonly ProGpuWindowBackendKind _windowBackendKind;
    private readonly IProGpuRenderBackend? _renderBackend;
    private readonly ProGpuRenderBackendKind _renderBackendKind;
    private readonly Func<ProGpuSurfaceHandle, WgpuContext>? _wgpuSurfaceContextFactory;
    private readonly List<HostedWindowEntry> _windows = [];
    private IProGpuEventLoop? _eventLoop;
    private IProGpuCompositorBackend? _compositor;
    private Func<string>? _previousClipboardGet;
    private Action<string>? _previousClipboardSet;
    private bool _clipboardHooked;
    private bool _disposed;

    public PluggableWindowHost(
        IProGpuWindowingPlatform windowingPlatform,
        ProGpuWindowBackendKind windowBackendKind = ProGpuWindowBackendKind.Auto,
        IProGpuRenderBackend? renderBackend = null,
        ProGpuRenderBackendKind renderBackendKind = ProGpuRenderBackendKind.Auto,
        Func<ProGpuSurfaceHandle, WgpuContext>? wgpuSurfaceContextFactory = null)
    {
        ArgumentNullException.ThrowIfNull(windowingPlatform);
        _windowingPlatform = windowingPlatform;
        _windowBackendKind = windowBackendKind;
        _renderBackend = renderBackend;
        _renderBackendKind = renderBackendKind;
        _wgpuSurfaceContextFactory = wgpuSurfaceContextFactory;
    }

    public IProGpuWindowingPlatform WindowingPlatform => _windowingPlatform;
    public ProGpuWindowBackendKind WindowBackendKind => _windowBackendKind;
    public IProGpuRenderBackend? RenderBackend => _renderBackend;
    public ProGpuRenderBackendKind RenderBackendKind => _renderBackendKind;
    public int ActiveWindowCount => _windows.Count;
    public bool IsDisposed => _disposed;

    public void Activate(Window window) => Activate(window, activateWindow: true);

    public void Activate(Window window, bool activateWindow)
    {
        ArgumentNullException.ThrowIfNull(window);
        ObjectDisposedException.ThrowIf(_disposed, this);

        for (int i = 0; i < _windows.Count; i++)
        {
            if (ReferenceEquals(_windows[i].WinUiWindow, window))
            {
                _windows[i].PlatformWindow.Show();
                _windows[i].IsVisible = true;
                return;
            }
        }

        IProGpuEventLoop loop = EnsureEventLoop();
        var options = ProGpuWindowOptions.Default with
        {
            Title = window.Title,
            Width = Math.Max(1f, window.Width),
            Height = Math.Max(1f, window.Height),
            Resizable = window.CanResize,
            Minimizable = window.CanMinimize,
            Maximizable = window.CanMaximize,
            TopMost = window.TopMost,
            ShowInTaskbar = window.ShowInTaskbar,
            ExtendClientArea = window.ExtendsContentIntoTitleBar,
            Visible = true,
            Decorations = window.Decorations switch
            {
                NativeWindowDecorations.None => ProGpuWindowDecorations.None,
                NativeWindowDecorations.BorderOnly => ProGpuWindowDecorations.BorderOnly,
                _ => ProGpuWindowDecorations.Full,
            },
        };

        IProGpuWindow platformWindow = loop.CreateWindow(in options);
        WgpuContext? wgpuContext = null;
        IProGpuRenderTarget? compositorTarget = null;
        try
        {
            platformWindow.Show();
            if (activateWindow)
            {
                platformWindow.Activate();
            }
            ProGpuSurfaceHandle surfaceHandle = platformWindow.GetSurfaceHandle();
            bool preferPluggableCompositor =
                _wgpuSurfaceContextFactory is null &&
                _renderBackend is not null &&
                _renderBackendKind != ProGpuRenderBackendKind.Auto &&
                _renderBackendKind != ProGpuRenderBackendKind.ProGpuWebGpu &&
                _renderBackend.IsBackendAvailable(_renderBackendKind);

            if (_wgpuSurfaceContextFactory is not null)
            {
                wgpuContext = _wgpuSurfaceContextFactory(surfaceHandle);
                window.InitializeExternalRenderer(wgpuContext, surfaceHandle.EffectiveScaleFactor);
            }
            else if (preferPluggableCompositor)
            {
                _compositor ??= _renderBackend!.CreateCompositor(_renderBackendKind);
                compositorTarget = _compositor.CreateWindowTarget(platformWindow);
            }
            else if (surfaceHandle.IsPresentable && WgpuContext.IsSurfaceHandleSupported(in surfaceHandle))
            {
                wgpuContext = new WgpuContext();
                wgpuContext.Initialize(in surfaceHandle);
                window.InitializeExternalRenderer(wgpuContext, surfaceHandle.EffectiveScaleFactor);
            }
            else if (_renderBackend is not null && _renderBackend.IsBackendAvailable(_renderBackendKind))
            {
                _compositor ??= _renderBackend.CreateCompositor(_renderBackendKind);
                compositorTarget = _compositor.CreateWindowTarget(platformWindow);
            }

            _windows.Add(new HostedWindowEntry(window, platformWindow, wgpuContext, compositorTarget)
            {
                IsVisible = true,
            });
        }
        catch
        {
            compositorTarget?.Dispose();
            wgpuContext?.Dispose();
            platformWindow.Dispose();
            throw;
        }
    }

    public void Close(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        int idx = _windows.FindIndex(entry => ReferenceEquals(entry.WinUiWindow, window));
        if (idx < 0)
        {
            return;
        }

        HostedWindowEntry entry = _windows[idx];
        entry.WinUiWindow.ShutdownExternalRenderer();
        if (!entry.WinUiWindow.IsClosed)
        {
            // Closing handler canceled the close request; keep native window alive.
            return;
        }

        _windows.RemoveAt(idx);
        entry.CompositorTarget?.Dispose();
        entry.WgpuContext?.Dispose();
        entry.PlatformWindow.Dispose();
    }

    public void Hide(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        HostedWindowEntry? entry = _windows.Find(item => ReferenceEquals(item.WinUiWindow, window));
        if (entry is null)
        {
            return;
        }

        entry.IsVisible = false;
        entry.PlatformWindow.Hide();
        window.NotifyHostVisibilityChanged(false);
        window.NotifyHostActivationChanged(WindowActivationState.Deactivated);
    }

    /// <summary>
    /// Pumps one batch of events from the underlying <see cref="IProGpuEventLoop"/> and renders
    /// any visible windows with initialized external renderers.
    /// </summary>
    public int PumpOnce(uint timeoutMs = 0u, double deltaSeconds = 1.0 / 60.0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_eventLoop is null)
        {
            return 0;
        }

        int processed = _eventLoop.PumpEvents(timeoutMs, DispatchEvent);
        for (int i = _windows.Count - 1; i >= 0; i--)
        {
            HostedWindowEntry entry = _windows[i];
            if (!entry.IsVisible)
            {
                continue;
            }

            if (entry.WgpuContext is not null)
            {
                ProGpuWindowMetrics metrics = entry.PlatformWindow.GetMetrics();
                uint fbW = Math.Max(1u, metrics.PhysicalWidth);
                uint fbH = Math.Max(1u, metrics.PhysicalHeight);
                entry.WinUiWindow.RenderExternalFrame(deltaSeconds, fbW, fbH, metrics.EffectiveScaleFactor);
            }
            else if (_compositor is not null && entry.CompositorTarget is not null)
            {
                _compositor.RenderFrame(entry.CompositorTarget, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
            }
        }

        return processed;
    }

    /// <summary>
    /// Steps one non-blocking externally driven frame (suitable for Android Choreographer,
    /// iOS CADisplayLink, and Browser requestAnimationFrame loops without calling Thread.Sleep).
    /// </summary>
    public int StepFrame(double deltaSeconds)
        => PumpOnce(timeoutMs: 0u, deltaSeconds: Math.Clamp(deltaSeconds, 0.0, 0.25));

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsAndroid() || OperatingSystem.IsIOS())
        {
            StepFrame(1.0 / 60.0);
            return Task.CompletedTask;
        }

        long lastTick = Stopwatch.GetTimestamp();

        while (_windows.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            long now = Stopwatch.GetTimestamp();
            double delta = Math.Clamp(Stopwatch.GetElapsedTime(lastTick, now).TotalSeconds, 0.0, 0.25);
            lastTick = now;
            int events = PumpOnce(timeoutMs: 1u, deltaSeconds: delta);
            if (events == 0 && _windows.Count > 0)
            {
                Thread.Sleep(1);
            }
        }

        return Task.CompletedTask;
    }

    private IProGpuEventLoop EnsureEventLoop()
    {
        if (_eventLoop is null)
        {
            _eventLoop = _windowingPlatform.CreateEventLoop(_windowBackendKind);
            _previousClipboardGet = ClipboardHelper.PlatformGetText;
            _previousClipboardSet = ClipboardHelper.PlatformSetText;
            _clipboardHooked = true;
            ClipboardHelper.PlatformGetText = () => _eventLoop.Clipboard.GetText();
            ClipboardHelper.PlatformSetText = text => _eventLoop.Clipboard.SetText(text);
        }
        return _eventLoop;
    }

    private void DispatchEvent(ProGpuInputEvent ev)
    {
        HostedWindowEntry? entry = _windows.Find(item => item.PlatformWindow.WindowId == ev.WindowId);
        if (entry is null)
        {
            return;
        }

        Window win = entry.WinUiWindow;
        WindowInputState? inputState = win.InputState;
        if (inputState is not null)
        {
            InputSystem.Current = inputState;
            inputState.IsShiftPressed = (ev.Modifiers & ProGpuModifiers.Shift) != 0;
            inputState.IsControlPressed = (ev.Modifiers & ProGpuModifiers.Control) != 0;
            inputState.IsAltPressed = (ev.Modifiers & ProGpuModifiers.Alt) != 0;
        }

        switch (ev.Kind)
        {
            case ProGpuEventKind.CloseRequested:
                Close(win);
                break;

            case ProGpuEventKind.Resized:
                win.NotifyHostResized(ev.Width, ev.Height);
                if (entry.CompositorTarget is not null && ev.PhysicalWidth > 0 && ev.PhysicalHeight > 0)
                {
                    ProGpuWindowMetrics m = entry.PlatformWindow.GetMetrics();
                    entry.CompositorTarget.Resize((uint)ev.PhysicalWidth, (uint)ev.PhysicalHeight, m.EffectiveScaleFactor);
                }
                break;

            case ProGpuEventKind.ScaleFactorChanged:
                if (ev.Width > 0f && ev.Height > 0f)
                {
                    win.NotifyHostResized(ev.Width, ev.Height);
                }
                if (entry.CompositorTarget is not null)
                {
                    ProGpuWindowMetrics m = entry.PlatformWindow.GetMetrics();
                    entry.CompositorTarget.Resize(Math.Max(1u, m.PhysicalWidth), Math.Max(1u, m.PhysicalHeight), (float)Math.Max(0.25, ev.ScaleFactor));
                }
                break;

            case ProGpuEventKind.Moved:
                win.NotifyHostPositionChanged(new Windows.Graphics.PointInt32((int)ev.X, (int)ev.Y));
                break;

            case ProGpuEventKind.WindowStateChanged:
                win.NotifyHostVisibilityChanged(!ev.Occluded && ev.WindowState != ProGpuWindowState.Minimized);
                break;

            case ProGpuEventKind.Focused:
                win.NotifyHostActivationChanged(
                    ev.Focused ? WindowActivationState.CodeActivated : WindowActivationState.Deactivated);
                if (!ev.Focused && inputState is not null)
                {
                    InputSystem.InjectFocusLost();
                }
                break;

            case ProGpuEventKind.PointerEntered:
            case ProGpuEventKind.PointerMoved:
                if (inputState is not null)
                {
                    InputSystem.InjectMouseMove(new Vector2(ev.X, ev.Y));
                }
                break;

            case ProGpuEventKind.PointerLeft:
                if (inputState is not null)
                {
                    InputSystem.InjectMouseMove(new Vector2(-1f, -1f));
                }
                break;

            case ProGpuEventKind.PointerPressed:
                if (inputState is not null)
                {
                    InputSystem.InjectMouseMove(new Vector2(ev.X, ev.Y));
                    InputSystem.InjectMouseDown(MapMouseButton(ev.MouseButton));
                }
                break;

            case ProGpuEventKind.PointerReleased:
                if (inputState is not null)
                {
                    InputSystem.InjectMouseMove(new Vector2(ev.X, ev.Y));
                    InputSystem.InjectMouseUp(MapMouseButton(ev.MouseButton));
                }
                break;

            case ProGpuEventKind.PointerWheel:
                if (inputState is not null)
                {
                    InputSystem.InjectMouseScroll(new Vector2(ev.DeltaX, ev.DeltaY));
                }
                break;

            case ProGpuEventKind.KeyDown:
                if (inputState is not null && TryMapKey(ev.Key, out SilkKey downKey))
                {
                    InputSystem.InjectKeyDown(downKey);
                }
                break;

            case ProGpuEventKind.KeyUp:
                if (inputState is not null && TryMapKey(ev.Key, out SilkKey upKey))
                {
                    InputSystem.InjectKeyUp(upKey);
                }
                break;

            case ProGpuEventKind.TextInput:
            case ProGpuEventKind.ImeCommit:
                if (inputState is not null && !string.IsNullOrEmpty(ev.Text))
                {
                    foreach (char c in ev.Text)
                    {
                        InputSystem.InjectKeyChar(c);
                    }
                }
                break;
        }
    }

    private static SilkMouseButton MapMouseButton(ProGpuMouseButton button) => button switch
    {
        ProGpuMouseButton.Right => SilkMouseButton.Right,
        ProGpuMouseButton.Middle => SilkMouseButton.Middle,
        ProGpuMouseButton.XButton1 => SilkMouseButton.Button4,
        ProGpuMouseButton.XButton2 => SilkMouseButton.Button5,
        _ => SilkMouseButton.Left,
    };

    private static bool TryMapKey(ProGpuKey key, out SilkKey silkKey)
    {
        if (key == ProGpuKey.Unknown)
        {
            silkKey = SilkKey.Unknown;
            return false;
        }

        var candidate = (SilkKey)(int)key;
        if (Enum.IsDefined(candidate))
        {
            silkKey = candidate;
            return true;
        }

        silkKey = SilkKey.Unknown;
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (HostedWindowEntry entry in _windows.ToArray())
        {
            entry.WinUiWindow.ShutdownExternalRenderer();
            entry.CompositorTarget?.Dispose();
            entry.WgpuContext?.Dispose();
            entry.PlatformWindow.Dispose();
        }
        _windows.Clear();
        _compositor?.Dispose();
        _compositor = null;
        if (_clipboardHooked)
        {
            _clipboardHooked = false;
            ClipboardHelper.PlatformGetText = _previousClipboardGet;
            ClipboardHelper.PlatformSetText = _previousClipboardSet;
            _previousClipboardGet = null;
            _previousClipboardSet = null;
        }
        _eventLoop?.Dispose();
        _eventLoop = null;
    }

    private sealed class HostedWindowEntry
    {
        public Window WinUiWindow { get; }
        public IProGpuWindow PlatformWindow { get; }
        public WgpuContext? WgpuContext { get; }
        public IProGpuRenderTarget? CompositorTarget { get; }
        public bool IsVisible { get; set; }

        public HostedWindowEntry(
            Window winUiWindow,
            IProGpuWindow platformWindow,
            WgpuContext? wgpuContext,
            IProGpuRenderTarget? compositorTarget = null)
        {
            WinUiWindow = winUiWindow;
            PlatformWindow = platformWindow;
            WgpuContext = wgpuContext;
            CompositorTarget = compositorTarget;
        }
    }
}
