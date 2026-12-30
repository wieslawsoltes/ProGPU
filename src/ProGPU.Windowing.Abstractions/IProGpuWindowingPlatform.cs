namespace ProGPU.Windowing.Abstractions;

/// <summary>
/// Platform-neutral clipboard abstraction owned by an <see cref="IProGpuEventLoop"/>.
/// </summary>
public interface IProGpuClipboard
{
    string GetText();
    void SetText(string text);
    bool TryGetText(out string text);
}

/// <summary>
/// Platform-neutral native or headless window abstraction exposing surface handles for GPU presentation.
/// </summary>
public interface IProGpuWindow : IDisposable
{
    ulong WindowId { get; }
    ProGpuWindowBackendKind BackendKind { get; }
    bool IsDisposed { get; }

    void Show();
    void Hide();
    void RequestRedraw();

    void SetTitle(string title);
    void SetSize(float width, float height);
    void SetPosition(int x, int y);
    void SetState(ProGpuWindowState state);
    void SetDecorations(ProGpuWindowDecorations decorations);
    void SetTopMost(bool topMost);
    void SetEnabled(bool enabled);
    void SetParent(IProGpuWindow? parent);
    void SetCursor(ProGpuCursorShape cursor);
    void SetCustomCursorRgba(uint width, uint height, int hotspotX, int hotspotY, ReadOnlySpan<byte> rgba);
    void SetIconRgba(uint width, uint height, ReadOnlySpan<byte> rgba);
    void SetImeRect(float x, float y, float width, float height);

    void Activate() { }
    void SetImeActive(bool active) { }
    void SetSizeConstraints(float minWidth, float minHeight, float maxWidth, float maxHeight) { }
    void SetOpacity(float opacity) { }
    void SetZOrder(ProGpuZOrderMode mode) { }
    void PointToScreen(float clientX, float clientY, out int screenX, out int screenY)
    {
        ProGpuWindowMetrics metrics = GetMetrics();
        float s = metrics.EffectiveScaleFactor;
        screenX = metrics.PositionX + (int)MathF.Round(clientX * s);
        screenY = metrics.PositionY + (int)MathF.Round(clientY * s);
    }
    void BeginMoveDrag() { }

    ProGpuWindowMetrics GetMetrics();
    ProGpuSurfaceHandle GetSurfaceHandle();
    TService? TryGetService<TService>() where TService : class => this as TService;
}

/// <summary>
/// Platform-neutral OS/headless event loop, window factory, display enumerator, and clipboard owner.
/// </summary>
public interface IProGpuEventLoop : IDisposable
{
    ProGpuWindowBackendKind BackendKind { get; }
    IProGpuClipboard Clipboard { get; }
    bool IsDisposed { get; }

    IProGpuWindow CreateWindow(in ProGpuWindowOptions options);

    /// <summary>
    /// Pumps pending events into <paramref name="destination"/> and returns the number of events written.
    /// </summary>
    int PumpEvents(uint timeoutMs, Span<ProGpuInputEvent> destination);

    /// <summary>
    /// Pumps pending events and invokes <paramref name="onEvent"/> for each decoded event, returning total events processed.
    /// </summary>
    int PumpEvents(uint timeoutMs, Action<ProGpuInputEvent> onEvent);

    void Wake();
    void PostUserEvent(ulong tag, ulong payload);
    IReadOnlyList<ProGpuScreenInfo> EnumerateScreens();
    TService? TryGetService<TService>() where TService : class => this as TService;
}

/// <summary>
/// Pluggable windowing provider registered with <see cref="ProGpuWindowingRegistry"/>.
/// </summary>
public interface IProGpuWindowingPlatform
{
    string Name { get; }
    ProGpuWindowBackendKind BackendKind { get; }
    int Priority { get; }
    bool IsAvailable { get; }

    bool SupportsBackend(ProGpuWindowBackendKind backend);
    bool IsBackendAvailable(ProGpuWindowBackendKind backend) => SupportsBackend(backend) && IsAvailable;
    IProGpuEventLoop CreateEventLoop(ProGpuWindowBackendKind backend = ProGpuWindowBackendKind.Auto);
}
