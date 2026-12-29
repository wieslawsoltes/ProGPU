using System.Collections.Concurrent;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using ProGPU.Windowing.Abstractions;

namespace ProGPU.Backend;

/// <summary>
/// Pluggable <see cref="IProGpuWindowingPlatform"/> adapter wrapping Silk.NET / GLFW windowing
/// so callers can switch seamlessly between <c>FerroUI</c> and <c>SilkNet</c> via
/// <see cref="ProGpuWindowingRegistry"/> or <c>PROGPU_WINDOWING_BACKEND</c>.
/// </summary>
public sealed class ProGpuSilkNetWindowingPlatform : IProGpuWindowingPlatform
{
    public const string ProviderName = "SilkNet";
    public const int DefaultPriority = 50;

    public static ProGpuSilkNetWindowingPlatform Instance { get; } = new();

    public string Name => ProviderName;

    public ProGpuWindowBackendKind BackendKind => ProGpuWindowBackendKind.SilkNet;

    public int Priority => DefaultPriority;

    public bool IsAvailable => !OperatingSystem.IsBrowser() && !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS();

    public bool SupportsBackend(ProGpuWindowBackendKind backend) => backend is
        ProGpuWindowBackendKind.Auto or
        ProGpuWindowBackendKind.SilkNet or
        ProGpuWindowBackendKind.Win32 or
        ProGpuWindowBackendKind.MacOS or
        ProGpuWindowBackendKind.Wayland or
        ProGpuWindowBackendKind.X11;

    public IProGpuEventLoop CreateEventLoop(ProGpuWindowBackendKind backend = ProGpuWindowBackendKind.Auto)
    {
        if (!SupportsBackend(backend))
        {
            throw new NotSupportedException(
                $"Windowing backend '{backend}' is not supported by {nameof(ProGpuSilkNetWindowingPlatform)}.");
        }

        return new SilkNetEventLoopAdapter(backend == ProGpuWindowBackendKind.Auto
            ? ProGpuWindowBackendKind.SilkNet
            : backend);
    }

    /// <summary>
    /// Extracts a platform-neutral <see cref="ProGpuSurfaceHandle"/> from an initialized Silk.NET <see cref="IWindow"/>.
    /// </summary>
    public static ProGpuSurfaceHandle ExtractSurfaceHandle(IWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        uint fbW = (uint)Math.Max(1, window.FramebufferSize.X);
        uint fbH = (uint)Math.Max(1, window.FramebufferSize.Y);
        float scale = window.Size.X > 0 ? Math.Max(1f, (float)fbW / window.Size.X) : 1f;

        if (window.Native?.Win32 is { } win32 && win32.Hwnd != nint.Zero)
        {
            return new ProGpuSurfaceHandle(ProGpuSurfaceKind.Win32, win32.Hwnd, win32.HInstance, nint.Zero, fbW, fbH, scale);
        }

        if (window.Native?.Cocoa is { } cocoa && cocoa != nint.Zero)
        {
            return new ProGpuSurfaceHandle(ProGpuSurfaceKind.AppKit, cocoa, nint.Zero, nint.Zero, fbW, fbH, scale);
        }

        if (window.Native?.Wayland is { } wayland && wayland.Surface != nint.Zero)
        {
            return new ProGpuSurfaceHandle(ProGpuSurfaceKind.Wayland, wayland.Surface, nint.Zero, wayland.Display, fbW, fbH, scale);
        }

        if (window.Native?.X11 is { } x11 && x11.Window != 0)
        {
            return new ProGpuSurfaceHandle(ProGpuSurfaceKind.Xlib, unchecked((nint)x11.Window), nint.Zero, x11.Display, fbW, fbH, scale);
        }

        return ProGpuSurfaceHandle.CreateHeadless(fbW, fbH, scale);
    }

    /// <summary>
    /// Registers <see cref="Instance"/> with <see cref="ProGpuWindowingRegistry"/> (idempotent).
    /// </summary>
    public static ProGpuSilkNetWindowingPlatform Register(bool setAsDefault = false)
    {
        ProGpuWindowingRegistry.Register(Instance);
        if (setAsDefault)
        {
            ProGpuWindowingRegistry.SetDefault(ProGpuWindowBackendKind.SilkNet);
        }
        return Instance;
    }
}

internal sealed class SilkNetClipboardAdapter : IProGpuClipboard
{
    private string _text = string.Empty;

    public string GetText() => _text;

    public void SetText(string text) => _text = text ?? string.Empty;

    public bool TryGetText(out string text)
    {
        text = _text;
        return true;
    }
}

internal sealed class SilkNetEventLoopAdapter : IProGpuEventLoop
{
    private readonly ProGpuWindowBackendKind _backendKind;
    private readonly SilkNetClipboardAdapter _clipboard = new();
    private readonly List<SilkNetWindowAdapter> _windows = [];
    private readonly ConcurrentQueue<ProGpuInputEvent> _events = new();
    private long _nextWindowId;
    private bool _disposed;

    public SilkNetEventLoopAdapter(ProGpuWindowBackendKind backendKind)
    {
        _backendKind = backendKind;
    }

    public ProGpuWindowBackendKind BackendKind => _backendKind;
    public IProGpuClipboard Clipboard => _clipboard;
    public bool IsDisposed => _disposed;

    public IProGpuWindow CreateWindow(in ProGpuWindowOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ProGpuWindowOptions norm = options.Normalized();

        WindowOptions silkOptions = WindowOptions.Default;
        silkOptions.Title = norm.Title;
        silkOptions.Size = new Vector2D<int>(Math.Max(1, (int)MathF.Round(norm.Width)), Math.Max(1, (int)MathF.Round(norm.Height)));
        silkOptions.API = GraphicsAPI.None;
        silkOptions.VSync = false;
        silkOptions.IsVisible = norm.Visible;
        silkOptions.TopMost = norm.TopMost;
        silkOptions.TransparentFramebuffer = norm.TransparentFramebuffer;
        if (norm.HasPosition)
        {
            silkOptions.Position = new Vector2D<int>(norm.X, norm.Y);
        }

        silkOptions.WindowBorder = norm.Decorations switch
        {
            ProGpuWindowDecorations.None => WindowBorder.Hidden,
            ProGpuWindowDecorations.BorderOnly => WindowBorder.Fixed,
            _ => norm.Resizable ? WindowBorder.Resizable : WindowBorder.Fixed,
        };

        GlfwLibraryResolver.EnsureRegistered();
        IWindow silkWindow = Silk.NET.Windowing.Window.Create(silkOptions);
        ulong id = (ulong)Interlocked.Increment(ref _nextWindowId);
        var adapter = new SilkNetWindowAdapter(this, silkWindow, id, _backendKind);
        _windows.Add(adapter);
        return adapter;
    }

    internal void EnqueueEvent(in ProGpuInputEvent ev) => _events.Enqueue(ev);

    internal void RemoveWindow(SilkNetWindowAdapter window) => _windows.Remove(window);

    public int PumpEvents(uint timeoutMs, Span<ProGpuInputEvent> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PumpSilkWindows();

        int written = 0;
        while (written < destination.Length && _events.TryDequeue(out ProGpuInputEvent ev))
        {
            destination[written++] = ev;
        }
        return written;
    }

    public int PumpEvents(uint timeoutMs, Action<ProGpuInputEvent> onEvent)
    {
        ArgumentNullException.ThrowIfNull(onEvent);
        ObjectDisposedException.ThrowIf(_disposed, this);
        PumpSilkWindows();

        int count = 0;
        while (_events.TryDequeue(out ProGpuInputEvent ev))
        {
            onEvent(ev);
            count++;
        }
        return count;
    }

    public void Wake()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void PostUserEvent(ulong tag, ulong payload)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _events.Enqueue(new ProGpuInputEvent
        {
            Kind = ProGpuEventKind.UserEvent,
            TimestampMs = (ulong)Environment.TickCount64,
            UserTag = tag,
            UserPayload = payload,
        });
    }

    public IReadOnlyList<ProGpuScreenInfo> EnumerateScreens()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var result = new List<ProGpuScreenInfo>();
        GlfwLibraryResolver.EnsureRegistered();
        foreach (IMonitor monitor in Silk.NET.Windowing.Monitor.GetMonitors(null))
        {
            Rectangle<int> bounds = monitor.Bounds;
            result.Add(new ProGpuScreenInfo(
                bounds.Origin.X,
                bounds.Origin.Y,
                bounds.Size.X,
                bounds.Size.Y,
                bounds.Origin.X,
                bounds.Origin.Y,
                bounds.Size.X,
                bounds.Size.Y,
                1f,
                monitor.Index == 0,
                0u));
        }
        return result;
    }

    private void PumpSilkWindows()
    {
        for (int i = _windows.Count - 1; i >= 0; i--)
        {
            SilkNetWindowAdapter window = _windows[i];
            if (!window.IsDisposed && window.SilkWindow.IsInitialized)
            {
                window.SilkWindow.DoEvents();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (SilkNetWindowAdapter window in _windows.ToArray())
        {
            window.Dispose();
        }
        _windows.Clear();
    }
}

internal sealed class SilkNetWindowAdapter : IProGpuWindow
{
    private readonly SilkNetEventLoopAdapter _owner;
    private readonly IWindow _window;
    private readonly ulong _windowId;
    private readonly ProGpuWindowBackendKind _backendKind;
    private bool _disposed;

    public SilkNetWindowAdapter(
        SilkNetEventLoopAdapter owner,
        IWindow window,
        ulong windowId,
        ProGpuWindowBackendKind backendKind)
    {
        _owner = owner;
        _window = window;
        _windowId = windowId;
        _backendKind = backendKind;

        _window.Resize += OnResize;
        _window.Move += OnMove;
        _window.FocusChanged += OnFocusChanged;
        _window.Closing += OnClosing;
    }

    public IWindow SilkWindow => _window;
    public ulong WindowId => _windowId;
    public ProGpuWindowBackendKind BackendKind => _backendKind;
    public bool IsDisposed => _disposed;

    private void OnResize(Vector2D<int> size)
    {
        Vector2D<int> fb = _window.FramebufferSize;
        _owner.EnqueueEvent(new ProGpuInputEvent
        {
            Kind = ProGpuEventKind.Resized,
            WindowId = _windowId,
            TimestampMs = (ulong)Environment.TickCount64,
            Width = size.X,
            Height = size.Y,
            PhysicalWidth = fb.X,
            PhysicalHeight = fb.Y,
        });
    }

    private void OnMove(Vector2D<int> pos)
    {
        _owner.EnqueueEvent(new ProGpuInputEvent
        {
            Kind = ProGpuEventKind.Moved,
            WindowId = _windowId,
            TimestampMs = (ulong)Environment.TickCount64,
            X = pos.X,
            Y = pos.Y,
        });
    }

    private void OnFocusChanged(bool focused)
    {
        _owner.EnqueueEvent(new ProGpuInputEvent
        {
            Kind = ProGpuEventKind.Focused,
            WindowId = _windowId,
            TimestampMs = (ulong)Environment.TickCount64,
            Focused = focused,
        });
    }

    private void OnClosing()
    {
        _owner.EnqueueEvent(new ProGpuInputEvent
        {
            Kind = ProGpuEventKind.CloseRequested,
            WindowId = _windowId,
            TimestampMs = (ulong)Environment.TickCount64,
        });
    }

    public void Show()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_window.IsInitialized)
        {
            _window.Initialize();
        }
        _window.IsVisible = true;
    }

    public void Hide()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _window.IsVisible = false;
    }

    public void RequestRedraw()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _owner.EnqueueEvent(new ProGpuInputEvent
        {
            Kind = ProGpuEventKind.RedrawRequested,
            WindowId = _windowId,
            TimestampMs = (ulong)Environment.TickCount64,
            Width = _window.Size.X,
            Height = _window.Size.Y,
        });
    }

    public void SetTitle(string title) => _window.Title = title ?? string.Empty;

    public void SetSize(float width, float height)
        => _window.Size = new Vector2D<int>(Math.Max(1, (int)MathF.Round(width)), Math.Max(1, (int)MathF.Round(height)));

    public void SetPosition(int x, int y) => _window.Position = new Vector2D<int>(x, y);

    public void SetState(ProGpuWindowState state)
    {
        _window.WindowState = state switch
        {
            ProGpuWindowState.Minimized => Silk.NET.Windowing.WindowState.Minimized,
            ProGpuWindowState.Maximized => Silk.NET.Windowing.WindowState.Maximized,
            ProGpuWindowState.FullScreen => Silk.NET.Windowing.WindowState.Fullscreen,
            _ => Silk.NET.Windowing.WindowState.Normal,
        };
    }

    public void SetDecorations(ProGpuWindowDecorations decorations)
    {
        _window.WindowBorder = decorations switch
        {
            ProGpuWindowDecorations.None => WindowBorder.Hidden,
            ProGpuWindowDecorations.BorderOnly => WindowBorder.Fixed,
            _ => WindowBorder.Resizable,
        };
    }

    public void SetTopMost(bool topMost) => _window.TopMost = topMost;

    public void SetEnabled(bool enabled)
    {
        // Silk.NET IWindow does not expose a cross-platform window-enabled toggle directly.
    }

    public void SetParent(IProGpuWindow? parent)
    {
        // Silk.NET IWindow does not expose a cross-platform native parent setter directly.
    }

    public void SetCursor(ProGpuCursorShape cursor)
    {
        // Cursor shape is managed via Silk.NET.Input IMouse when an input context is attached.
    }

    public void SetCustomCursorRgba(uint width, uint height, int hotspotX, int hotspotY, ReadOnlySpan<byte> rgba)
    {
    }

    public void SetIconRgba(uint width, uint height, ReadOnlySpan<byte> rgba)
    {
    }

    public void SetImeRect(float x, float y, float width, float height)
    {
    }

    public ProGpuWindowMetrics GetMetrics()
    {
        Vector2D<int> size = _window.Size;
        Vector2D<int> fb = _window.FramebufferSize;
        Vector2D<int> pos = _window.Position;
        float scale = size.X > 0 ? Math.Max(1f, (float)fb.X / size.X) : 1f;
        ProGpuWindowState state = _window.WindowState switch
        {
            Silk.NET.Windowing.WindowState.Minimized => ProGpuWindowState.Minimized,
            Silk.NET.Windowing.WindowState.Maximized => ProGpuWindowState.Maximized,
            Silk.NET.Windowing.WindowState.Fullscreen => ProGpuWindowState.FullScreen,
            _ => ProGpuWindowState.Normal,
        };
        return new ProGpuWindowMetrics(
            size.X,
            size.Y,
            (uint)Math.Max(1, fb.X),
            (uint)Math.Max(1, fb.Y),
            scale,
            scale,
            pos.X,
            pos.Y,
            state,
            0u);
    }

    public ProGpuSurfaceHandle GetSurfaceHandle() => ProGpuSilkNetWindowingPlatform.ExtractSurfaceHandle(_window);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _window.Resize -= OnResize;
        _window.Move -= OnMove;
        _window.FocusChanged -= OnFocusChanged;
        _window.Closing -= OnClosing;
        _owner.RemoveWindow(this);
        _window.Dispose();
    }
}
