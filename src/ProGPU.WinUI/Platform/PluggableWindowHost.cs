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
        try
        {
            platformWindow.Show();
            ProGpuSurfaceHandle surfaceHandle = platformWindow.GetSurfaceHandle();
            if (_wgpuSurfaceContextFactory is not null)
            {
                wgpuContext = _wgpuSurfaceContextFactory(surfaceHandle);
                window.InitializeExternalRenderer(wgpuContext, surfaceHandle.EffectiveScaleFactor);
            }
            else if (surfaceHandle.IsPresentable && WgpuContext.IsSurfaceHandleSupported(in surfaceHandle))
            {
                wgpuContext = new WgpuContext();
                wgpuContext.Initialize(in surfaceHandle);
                window.InitializeExternalRenderer(wgpuContext, surfaceHandle.EffectiveScaleFactor);
            }

            _windows.Add(new HostedWindowEntry(window, platformWindow, wgpuContext)
            {
                IsVisible = true,
            });
        }
        catch
        {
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
        _windows.RemoveAt(idx);
        entry.WinUiWindow.ShutdownExternalRenderer();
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
            if (!entry.IsVisible || entry.WgpuContext is null)
            {
                continue;
            }

            ProGpuWindowMetrics metrics = entry.PlatformWindow.GetMetrics();
            uint fbW = Math.Max(1u, metrics.PhysicalWidth);
            uint fbH = Math.Max(1u, metrics.PhysicalHeight);
            entry.WinUiWindow.RenderExternalFrame(deltaSeconds, fbW, fbH, metrics.EffectiveScaleFactor);
        }

        return processed;
    }

    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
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

            case ProGpuEventKind.Focused:
                win.NotifyHostActivationChanged(
                    ev.Focused ? WindowActivationState.CodeActivated : WindowActivationState.Deactivated);
                if (!ev.Focused && inputState is not null)
                {
                    InputSystem.InjectFocusLost();
                }
                break;

            case ProGpuEventKind.PointerMoved:
                if (inputState is not null)
                {
                    InputSystem.InjectMouseMove(new Vector2(ev.X, ev.Y));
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

        if (Enum.IsDefined(typeof(SilkKey), (int)key))
        {
            silkKey = (SilkKey)(int)key;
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
            entry.WgpuContext?.Dispose();
            entry.PlatformWindow.Dispose();
        }
        _windows.Clear();
        _eventLoop?.Dispose();
        _eventLoop = null;
    }

    private sealed class HostedWindowEntry
    {
        public Window WinUiWindow { get; }
        public IProGpuWindow PlatformWindow { get; }
        public WgpuContext? WgpuContext { get; }
        public bool IsVisible { get; set; }

        public HostedWindowEntry(Window winUiWindow, IProGpuWindow platformWindow, WgpuContext? wgpuContext)
        {
            WinUiWindow = winUiWindow;
            PlatformWindow = platformWindow;
            WgpuContext = wgpuContext;
        }
    }
}
