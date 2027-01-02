using System.Buffers;
using System.Text;
using FerroUI.Host.Interop;
using ProGPU.Windowing.Abstractions;

namespace ProGPU.Windowing.FerroUI;

/// <summary>
/// Silk.NET-free <see cref="IProGpuEventLoop"/> implementation backed by <see cref="FerroEventLoop"/>
/// and a pooled zero-allocation <c>'FHE1'</c> event ring buffer.
/// </summary>
public sealed unsafe class FerroEventLoopAdapter : IProGpuEventLoop, IProGpuSystemThemeProvider, IProGpuLauncher, IProGpuStorageDialogProvider
{
    private const int DefaultRingCapacity = 16 * 1024;
    private const int MaxRingCapacity = 4 * 1024 * 1024;

    private readonly FerroEventLoop _eventLoop;
    private readonly FerroClipboardAdapter _clipboard;
    private readonly ProGpuWindowBackendKind _backendKind;
    private byte[] _ringBuffer;
    private int _pendingRingBytes;
    private int _pendingEventOffset;
    private int _pendingEventsRemaining;
    private bool _disposed;

    internal FerroEventLoopAdapter(FerroEventLoop eventLoop, ProGpuWindowBackendKind backendKind, int initialRingCapacity = DefaultRingCapacity)
    {
        ArgumentNullException.ThrowIfNull(eventLoop);
        _eventLoop = eventLoop;
        _clipboard = new FerroClipboardAdapter(eventLoop);
        _backendKind = backendKind;
        _ringBuffer = ArrayPool<byte>.Shared.Rent(Math.Max(initialRingCapacity, 1024));
    }

    /// <summary>Underlying native <see cref="FerroEventLoop"/> handle.</summary>
    public FerroEventLoop NativeEventLoop => _eventLoop;

    public ProGpuWindowBackendKind BackendKind => _backendKind;

    public IProGpuClipboard Clipboard => _clipboard;

    public bool IsDisposed => _disposed || _eventLoop.IsDisposed;

    public IProGpuWindow CreateWindow(in ProGpuWindowOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ProGpuWindowOptions norm = options.Normalized();

        FerroHostWindowDesc desc = FerroHostWindowDesc.CreateDefault(norm.Width, norm.Height);
        desc.Flags = FerroSurfaceHandleMapper.ToHostWindowFlags(in norm);
        desc.Decorations = FerroSurfaceHandleMapper.ToHostDecorations(norm.Decorations);
        desc.MinWidth = norm.MinWidth;
        desc.MinHeight = norm.MinHeight;
        desc.MaxWidth = norm.MaxWidth;
        desc.MaxHeight = norm.MaxHeight;
        desc.X = norm.X;
        desc.Y = norm.Y;
        desc.InitialState = FerroSurfaceHandleMapper.ToHostWindowState(norm.InitialState);

        ReadOnlySpan<char> titleSpan = norm.Title.AsSpan();
        int titleBytes = titleSpan.IsEmpty ? 0 : Encoding.UTF8.GetByteCount(titleSpan);
        byte[]? rentedTitle = null;
        Span<byte> titleBuf = titleBytes <= 256
            ? stackalloc byte[256]
            : (rentedTitle = ArrayPool<byte>.Shared.Rent(titleBytes));
        try
        {
            if (titleBytes > 0)
            {
                Encoding.UTF8.GetBytes(titleSpan, titleBuf);
            }

            fixed (byte* titlePtr = titleBuf)
            {
                desc.TitleUtf8 = titleBytes > 0 ? titlePtr : null;
                desc.TitleLen = (uint)titleBytes;
                FerroWindow nativeWindow = _eventLoop.CreateWindow(in desc);
                return new FerroWindowAdapter(nativeWindow, _backendKind);
            }
        }
        finally
        {
            if (rentedTitle is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedTitle);
            }
        }
    }

    public int PumpEvents(uint timeoutMs, Span<ProGpuInputEvent> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (destination.IsEmpty)
        {
            return 0;
        }

        int written = 0;
        if (_pendingEventsRemaining > 0)
        {
            written += DrainPending(destination);
            if (written >= destination.Length)
            {
                return written;
            }
            timeoutMs = 0u;
        }

        FerroEventReader reader = PumpIntoRing(timeoutMs, out int bytesWritten);
        while (written < destination.Length && reader.TryReadNext(out FerroHostEventRecord record))
        {
            destination[written++] = FerroEventMapper.MapEvent(in record);
        }

        if (reader.RemainingCount > 0)
        {
            _pendingRingBytes = reader.TotalBytes;
            _pendingEventOffset = 16 + ((reader.EventCount - reader.RemainingCount) * 96);
            _pendingEventsRemaining = reader.RemainingCount;
        }

        return written;
    }

    public int PumpEvents(uint timeoutMs, Action<ProGpuInputEvent> onEvent)
    {
        ArgumentNullException.ThrowIfNull(onEvent);
        ObjectDisposedException.ThrowIf(_disposed, this);

        int count = 0;
        if (_pendingEventsRemaining > 0)
        {
            count += DrainPending(onEvent);
            timeoutMs = 0u;
        }

        FerroEventReader reader = PumpIntoRing(timeoutMs);
        while (reader.TryReadNext(out FerroHostEventRecord record))
        {
            onEvent(FerroEventMapper.MapEvent(in record));
            count++;
        }
        return count;
    }

    private int DrainPending(Span<ProGpuInputEvent> destination)
    {
        int written = 0;
        ReadOnlySpan<byte> slice = _ringBuffer.AsSpan(0, _pendingRingBytes);
        while (written < destination.Length && _pendingEventsRemaining > 0)
        {
            FerroHostEventRecord record = System.Runtime.InteropServices.MemoryMarshal.Read<FerroHostEventRecord>(
                slice.Slice(_pendingEventOffset, 96));
            _pendingEventOffset += 96;
            _pendingEventsRemaining--;
            destination[written++] = FerroEventMapper.MapEvent(in record);
        }
        if (_pendingEventsRemaining <= 0)
        {
            _pendingRingBytes = 0;
            _pendingEventOffset = 0;
            _pendingEventsRemaining = 0;
        }
        return written;
    }

    private int DrainPending(Action<ProGpuInputEvent> onEvent)
    {
        int count = 0;
        ReadOnlySpan<byte> slice = _ringBuffer.AsSpan(0, _pendingRingBytes);
        while (_pendingEventsRemaining > 0)
        {
            FerroHostEventRecord record = System.Runtime.InteropServices.MemoryMarshal.Read<FerroHostEventRecord>(
                slice.Slice(_pendingEventOffset, 96));
            _pendingEventOffset += 96;
            _pendingEventsRemaining--;
            onEvent(FerroEventMapper.MapEvent(in record));
            count++;
        }
        _pendingRingBytes = 0;
        _pendingEventOffset = 0;
        return count;
    }

    /// <summary>
    /// Low-level zero-allocation pump returning the raw <see cref="FerroEventReader"/> directly
    /// over the pooled <c>'FHE1'</c> buffer.
    /// </summary>
    public FerroEventReader PumpRawEvents(uint timeoutMs, out int bytesWritten)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pendingRingBytes = 0;
        _pendingEventOffset = 0;
        _pendingEventsRemaining = 0;
        return PumpIntoRing(timeoutMs, out bytesWritten);
    }

    public void Wake()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _eventLoop.Wake();
    }

    public void PostUserEvent(ulong tag, ulong payload)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _eventLoop.PostUserEvent(tag, payload);
    }

    public void InjectEvents(ReadOnlySpan<FerroHostEventRecord> events)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _eventLoop.InjectEvents(events);
    }

    public ProGpuSystemThemeInfo GetTheme()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        FerroHostThemeInfo info = _eventLoop.GetTheme();
        return new ProGpuSystemThemeInfo(
            IsDark: (info.Flags & FerroHostThemeFlags.Dark) != 0,
            IsHighContrast: (info.Flags & FerroHostThemeFlags.HighContrast) != 0,
            ReducedMotion: (info.Flags & FerroHostThemeFlags.ReducedMotion) != 0,
            TransparencyEnabled: (info.Flags & FerroHostThemeFlags.TransparencyEnabled) != 0,
            BoldText: (info.Flags & FerroHostThemeFlags.BoldText) != 0,
            AutoHideScrollBars: (info.Flags & FerroHostThemeFlags.AutoHideScrollBars) != 0,
            EnergySaver: (info.Flags & FerroHostThemeFlags.EnergySaver) != 0,
            AccentRgba8: info.AccentRgba8,
            Accent2Rgba8: info.Accent2Rgba8,
            Accent3Rgba8: info.Accent3Rgba8,
            TextScaleFactor: info.TextScaleFactor,
            ContrastLevel: info.ContrastLevel);
    }

    public bool TryLaunchUri(string uri)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(uri))
        {
            return false;
        }
        return _eventLoop.TryLaunchUri(uri.AsSpan());
    }

    public ulong TryOpenFileDialogAsync(IProGpuWindow? owner, in ProGpuFileDialogRequest request)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        FerroWindow? nativeOwner = owner is FerroWindowAdapter fw ? fw.NativeWindow : null;
        FerroHostFileDialogDesc desc = FerroHostFileDialogDesc.CreateDefault((FerroHostFileDialogKind)request.Kind);
        desc.Flags = request.AllowMultiple ? 1u : 0u;
        byte[]? titleBytes = string.IsNullOrEmpty(request.Title) ? null : Encoding.UTF8.GetBytes(request.Title);
        byte[]? suggestedBytes = string.IsNullOrEmpty(request.SuggestedFileName) ? null : Encoding.UTF8.GetBytes(request.SuggestedFileName);
        byte[]? filtersBytes = string.IsNullOrEmpty(request.Filters) ? null : Encoding.UTF8.GetBytes(request.Filters);
        byte[]? initialDirBytes = string.IsNullOrEmpty(request.InitialDirectory) ? null : Encoding.UTF8.GetBytes(request.InitialDirectory);
        fixed (byte* tPtr = titleBytes)
        fixed (byte* sPtr = suggestedBytes)
        fixed (byte* fPtr = filtersBytes)
        fixed (byte* dPtr = initialDirBytes)
        {
            desc.TitleUtf8 = tPtr;
            desc.TitleLen = (uint)(titleBytes?.Length ?? 0);
            desc.SuggestedNameUtf8 = sPtr;
            desc.SuggestedNameLen = (uint)(suggestedBytes?.Length ?? 0);
            desc.FiltersUtf8 = fPtr;
            desc.FiltersLen = (uint)(filtersBytes?.Length ?? 0);
            desc.InitialDirUtf8 = dPtr;
            desc.InitialDirLen = (uint)(initialDirBytes?.Length ?? 0);
            return _eventLoop.TryOpenFileDialogAsync(nativeOwner, in desc);
        }
    }

    public string ReadAsyncResultUtf8(ulong requestId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _eventLoop.ReadAsyncResultUtf8(requestId);
    }

    public IReadOnlyList<ProGpuScreenInfo> EnumerateScreens()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        FerroHostScreenInfo[] native = _eventLoop.EnumerateScreens();
        if (native.Length == 0)
        {
            return Array.Empty<ProGpuScreenInfo>();
        }

        var result = new ProGpuScreenInfo[native.Length];
        for (int i = 0; i < native.Length; i++)
        {
            result[i] = FerroSurfaceHandleMapper.ToScreenInfo(in native[i]);
        }
        return result;
    }

    private FerroEventReader PumpIntoRing(uint timeoutMs) => PumpIntoRing(timeoutMs, out _);

    private FerroEventReader PumpIntoRing(uint timeoutMs, out int bytesWritten)
    {
        uint wait = timeoutMs;
        while (true)
        {
            FerroHostStatus status = _eventLoop.TryPumpEvents(_ringBuffer.AsSpan(), wait, out FerroEventReader reader, out bytesWritten);
            if (status == FerroHostStatus.Ok)
            {
                return reader;
            }
            if (status == FerroHostStatus.BufferTooSmall && _ringBuffer.Length < MaxRingCapacity)
            {
                int nextCapacity = Math.Min(MaxRingCapacity, checked(_ringBuffer.Length * 2));
                byte[] old = _ringBuffer;
                _ringBuffer = ArrayPool<byte>.Shared.Rent(nextCapacity);
                ArrayPool<byte>.Shared.Return(old);
                wait = 0u;
                continue;
            }
            FerroHostLibraryLoader.ThrowIfFailed(status, _eventLoop.Api, "event_loop_pump");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        byte[] buf = _ringBuffer;
        _ringBuffer = Array.Empty<byte>();
        if (buf.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
        _eventLoop.Dispose();
    }
}
