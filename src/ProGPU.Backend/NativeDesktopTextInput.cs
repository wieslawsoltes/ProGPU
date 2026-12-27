using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Windowing;

namespace ProGPU.Backend;

/// <summary>
/// Caret rectangle and input hints for the focused text editor, in native window coordinates
/// (points on macOS, surface units on Wayland, pixels on X11 and Windows).
/// </summary>
public readonly record struct NativeTextInputState(
    double CaretX,
    double CaretY,
    double CaretWidth,
    double CaretHeight,
    bool IsPassword = false,
    bool IsMultiline = false)
{
    /// <summary>Returns a state with finite coordinates and positive caret dimensions.</summary>
    public NativeTextInputState Sanitize() => new(
        double.IsFinite(CaretX) ? CaretX : 0d,
        double.IsFinite(CaretY) ? CaretY : 0d,
        double.IsFinite(CaretWidth) ? Math.Max(1d, CaretWidth) : 1d,
        double.IsFinite(CaretHeight) ? Math.Max(1d, CaretHeight) : 1d,
        IsPassword,
        IsMultiline);
}

/// <summary>
/// Platform-native desktop IME session (macOS NSTextInputClient, Windows IMM32,
/// Linux Wayland zwp_text_input_v3, or Linux X11 IBus) with zero third-party dependencies.
/// </summary>
public interface INativeDesktopTextInputSession : IDisposable
{
    /// <summary>
    /// True on X11/IBus where the host forwards key-down events to <see cref="ProcessKeyEvent"/>
    /// before dispatching them to the window.
    /// </summary>
    bool ForwardsKeys { get; }

    /// <summary>Notifies the desktop input method that an editable text target has gained focus.</summary>
    void NotifyFocusEnter(in NativeTextInputState state);

    /// <summary>Notifies the desktop input method that focus left editable text (cancels active composition).</summary>
    void NotifyFocusLeave();

    /// <summary>Updates the caret rectangle and input hints for candidate window positioning.</summary>
    void UpdateState(in NativeTextInputState state);

    /// <summary>Pumps pending asynchronous input method events on transports that require polling (such as X11 IBus).</summary>
    void Pump();

    /// <summary>
    /// Forwards a Windows virtual-key code and Shift/Control state to the input method when
    /// <see cref="ForwardsKeys"/> is true. Returns true when the input method consumed the key.
    /// </summary>
    bool ProcessKeyEvent(int virtualKey, bool shift, bool control);

    /// <summary>
    /// Raised when the active preedit text or caret changes. Empty text with caret <c>-1</c> clears preedit.
    /// </summary>
    event Action<string, int>? CompositionChanged;

    /// <summary>Raised when the input method commits finalized text.</summary>
    event Action<string>? TextCommitted;
}

/// <summary>
/// Entry point for ProGPU's built-in desktop IME bridges (macOS, Windows, Wayland, X11/IBus).
/// </summary>
public static partial class NativeDesktopTextInput
{
    /// <summary>
    /// On Linux X11, when an IBus daemon address is present, sets <c>XMODIFIERS=@im=none</c> in the C environment
    /// before GLFW initializes so GLFW's legacy XIM bridge does not hijack IBus composition and candidate placement.
    /// Safe no-op on other platforms or when IBus is unavailable.
    /// </summary>
    public static void PrepareX11BeforeGlfw()
    {
        if (!OperatingSystem.IsLinux())
            return;

        string? display = Environment.GetEnvironmentVariable("DISPLAY");
        if (string.IsNullOrEmpty(display) || !X11IBusDesktopTextInputSession.HasIBusAddress(display))
            return;

        // GLFW reads XMODIFIERS via libc getenv(), which Environment.SetEnvironmentVariable does not update on Unix.
        try
        {
            _ = SetEnvLinux("XMODIFIERS", "@im=none", 1);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    /// <summary>
    /// Attempts to attach a built-in native desktop IME session to <paramref name="window"/>.
    /// Returns <see langword="null"/> when the window has no supported native handle or no desktop IME is available.
    /// </summary>
    public static INativeDesktopTextInputSession? TryAttach(IWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!window.IsInitialized || window.IsClosing)
            return null;

        Silk.NET.Core.Contexts.INativeWindow? native = window.Native;
        if (native is null)
            return null;

        if (OperatingSystem.IsMacOS())
        {
            return native.Cocoa is { } cocoa && cocoa != 0
                ? MacOsDesktopTextInputSession.TryAttach(cocoa)
                : null;
        }

        if (OperatingSystem.IsWindows())
        {
            return native.Win32 is { } win32 && win32.Hwnd != 0
                ? Win32DesktopTextInputSession.TryAttach(win32.Hwnd)
                : null;
        }

        if (OperatingSystem.IsLinux())
        {
            if (native.Wayland is { } wayland && wayland.Display != 0 && wayland.Surface != 0)
                return WaylandDesktopTextInputSession.TryAttach(wayland.Display, wayland.Surface);

            if (native.X11 is { } x11 && x11.Window != 0)
                return X11IBusDesktopTextInputSession.TryAttach(window);
        }

        return null;
    }

    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetEnvLinux(string name, string value, int overwrite);
}

/// <summary>
/// Deterministic composition, focus, password, and caret-anchor state machine shared by all desktop IME backends.
/// </summary>
internal sealed class NativeDesktopTextInputCompositionState
{
    private NativeTextInputState _state = new NativeTextInputState(0, 0, 1, 1).Sanitize();
    private NativeTextInputState? _compositionAnchor;
    private string _compositionText = string.Empty;
    private int _compositionCaret = -1;
    private bool _isFocused;
    private bool _isComposing;
    private bool _isDisposed;

    public event Action<string, int>? CompositionChanged;
    public event Action<string>? TextCommitted;

    public bool IsFocused => _isFocused && !_isDisposed;
    public bool IsComposing => _isComposing && !_isDisposed;
    public bool IsPassword => _state.IsPassword;
    public bool IsDisposed => _isDisposed;
    public string CompositionText => _compositionText;
    public int CompositionCaret => _compositionCaret;
    public NativeTextInputState CurrentState => _state;
    public NativeTextInputState EffectiveAnchor => (_isComposing ? _compositionAnchor : null) ?? _state;

    public bool EnterFocus(in NativeTextInputState state)
    {
        if (_isDisposed)
            return false;

        NativeTextInputState sanitized = state.Sanitize();
        _state = sanitized;
        if (sanitized.IsPassword)
        {
            LeaveFocus();
            return false;
        }

        _isFocused = true;
        return true;
    }

    public bool UpdateState(in NativeTextInputState state)
    {
        if (_isDisposed)
            return false;

        NativeTextInputState sanitized = state.Sanitize();
        _state = sanitized;
        if (sanitized.IsPassword)
        {
            LeaveFocus();
            return false;
        }

        return _isFocused;
    }

    public void LeaveFocus()
    {
        CancelComposition();
        _isFocused = false;
    }

    public void BeginComposition()
    {
        if (_isDisposed || !_isFocused || _state.IsPassword || _isComposing)
            return;

        _isComposing = true;
        _compositionAnchor = _state;
    }

    public void UpdateComposition(string? text, int caret)
    {
        if (_isDisposed || !_isFocused || _state.IsPassword)
            return;

        string normalized = text ?? string.Empty;
        if (normalized.Length == 0)
        {
            CancelComposition();
            return;
        }

        if (!_isComposing)
        {
            _isComposing = true;
            _compositionAnchor = _state;
        }

        int clampedCaret = ClampCaret(normalized, caret);
        if (_compositionText == normalized && _compositionCaret == clampedCaret)
            return;

        _compositionText = normalized;
        _compositionCaret = clampedCaret;
        CompositionChanged?.Invoke(normalized, clampedCaret);
    }

    public void CommitText(string? text)
    {
        if (_isDisposed)
            return;

        string committed = text ?? string.Empty;
        // Always clear active preedit before delivering finalized text so editors replace preedit cleanly.
        CancelComposition();
        if (_isFocused && !_state.IsPassword && committed.Length > 0)
            TextCommitted?.Invoke(committed);
    }

    public void CancelComposition()
    {
        bool hadComposition = _isComposing || _compositionText.Length > 0 || _compositionCaret >= 0;
        _isComposing = false;
        _compositionAnchor = null;
        _compositionText = string.Empty;
        _compositionCaret = -1;
        if (hadComposition)
            CompositionChanged?.Invoke(string.Empty, -1);
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        LeaveFocus();
        _isDisposed = true;
    }

    /// <summary>Clamps a composition caret index to <c>-1</c> (empty/hidden) or <c>[0, text.Length]</c>.</summary>
    internal static int ClampCaret(string text, int caret) =>
        text.Length == 0 ? -1 : Math.Clamp(caret, -1, text.Length);

    /// <summary>Converts a UTF-8 byte offset (for example Wayland text-input-v3 cursor) into a UTF-16 char index.</summary>
    internal static int Utf8ByteOffsetToUtf16Index(ReadOnlySpan<byte> utf8, int byteOffset)
    {
        if (byteOffset < 0 || utf8.IsEmpty)
            return byteOffset < 0 ? -1 : 0;

        int clamped = Math.Min(byteOffset, utf8.Length);
        return Encoding.UTF8.GetCharCount(utf8[..clamped]);
    }
}
