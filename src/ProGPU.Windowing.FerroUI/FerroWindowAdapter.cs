using FerroUI.Host.Interop;
using ProGPU.Windowing.Abstractions;

namespace ProGPU.Windowing.FerroUI;

/// <summary>
/// Silk.NET-free <see cref="IProGpuWindow"/> implementation backed directly by <see cref="FerroWindow"/>.
/// </summary>
public sealed class FerroWindowAdapter : IProGpuWindow
{
    private readonly FerroWindow _window;
    private readonly ProGpuWindowBackendKind _backendKind;
    private readonly ulong _windowId;

    internal FerroWindowAdapter(FerroWindow window, ProGpuWindowBackendKind backendKind)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
        _backendKind = backendKind;
        _windowId = window.Handle;
    }

    /// <summary>Underlying native <see cref="FerroWindow"/> handle for direct compositor target attachment.</summary>
    public FerroWindow NativeWindow => _window;

    public ulong WindowId => _windowId;

    public ProGpuWindowBackendKind BackendKind => _backendKind;

    public bool IsDisposed => _window.IsDisposed;

    public void Show() => _window.Show();

    public void Hide() => _window.Hide();

    public void RequestRedraw() => _window.RequestRedraw();

    public void SetTitle(string title) => _window.SetTitle((title ?? string.Empty).AsSpan());

    public void SetSize(float width, float height) => _window.SetSize(width, height);

    public void SetPosition(int x, int y) => _window.SetPosition(x, y);

    public void SetState(ProGpuWindowState state)
        => _window.SetState(FerroSurfaceHandleMapper.ToHostWindowState(state));

    public void SetDecorations(ProGpuWindowDecorations decorations)
        => _window.SetDecorations(FerroSurfaceHandleMapper.ToHostDecorations(decorations));

    public void SetTopMost(bool topMost) => _window.SetTopmost(topMost);

    public void SetEnabled(bool enabled) => _window.SetEnabled(enabled);

    public void SetParent(IProGpuWindow? parent)
    {
        if (parent is null)
        {
            _window.SetParent(null);
            return;
        }

        if (parent is not FerroWindowAdapter ferroParent)
        {
            throw new ArgumentException(
                $"Parent window must be a {nameof(FerroWindowAdapter)} created by FerroWindowingPlatform.",
                nameof(parent));
        }

        _window.SetParent(ferroParent._window);
    }

    public void SetCursor(ProGpuCursorShape cursor)
        => _window.SetCursor(FerroSurfaceHandleMapper.ToHostCursor(cursor));

    public void SetCustomCursorRgba(uint width, uint height, int hotspotX, int hotspotY, ReadOnlySpan<byte> rgba)
        => _window.SetCustomCursorRgba(width, height, hotspotX, hotspotY, rgba);

    public void SetIconRgba(uint width, uint height, ReadOnlySpan<byte> rgba)
        => _window.SetIconRgba(width, height, rgba);

    public void SetImeRect(float x, float y, float width, float height)
        => _window.SetImeRect(x, y, width, height);

    public void Activate() => _window.Activate();

    public void SetImeActive(bool active) => _window.SetImeActive(active);

    public void SetSizeConstraints(float minWidth, float minHeight, float maxWidth, float maxHeight)
        => _window.SetSizeConstraints(minWidth, minHeight, maxWidth, maxHeight);

    public void SetOpacity(float opacity) => _window.SetOpacity(opacity);

    public void SetChromeFlags(FerroHostWindowFlags mask, FerroHostWindowFlags values)
        => _window.SetChromeFlags(mask, values);

    public void SetZOrder(ProGpuZOrderMode mode)
        => _window.SetZOrder(FerroSurfaceHandleMapper.ToHostZOrderMode(mode));

    public void PointToScreen(float clientX, float clientY, out int screenX, out int screenY)
        => _window.PointToScreen(clientX, clientY, out screenX, out screenY);

    public void BeginMoveDrag() => _window.BeginMoveDrag();

    public ProGpuWindowMetrics GetMetrics()
    {
        FerroHostWindowMetrics native = _window.GetMetrics();
        return FerroSurfaceHandleMapper.ToWindowMetrics(in native);
    }

    public ProGpuSurfaceHandle GetSurfaceHandle()
    {
        FerroHostRawHandles rawHandles = _window.GetRawHandles();
        FerroHostWindowMetrics metrics = _window.GetMetrics();
        return FerroSurfaceHandleMapper.ToSurfaceHandle(in rawHandles, in metrics);
    }

    public void Dispose() => _window.Dispose();
}
