namespace ProGPU.Windowing.Abstractions;

/// <summary>Safe-area, system-bar, and virtual-keyboard (IME) occlusion snapshot.</summary>
public readonly record struct ProGpuWindowInsets(
    float SafeLeft,
    float SafeTop,
    float SafeRight,
    float SafeBottom,
    float ImeX,
    float ImeY,
    float ImeWidth,
    float ImeHeight,
    bool EdgeToEdge,
    bool SystemBarVisible,
    bool InputPaneOpen,
    uint SystemBarRgba8);

/// <summary>Soft keyboard / IME input hints forwarded to mobile and browser input methods.</summary>
public readonly record struct ProGpuTextInputOptions(
    uint ContentType = 0u,
    uint ReturnKeyType = 0u,
    bool Multiline = false,
    bool Lowercase = false,
    bool Uppercase = false,
    bool AutoCapitalization = false,
    bool IsSensitive = false,
    bool? ShowSuggestions = null,
    float CaretX = 0f,
    float CaretY = 0f,
    float CaretWidth = 0f,
    float CaretHeight = 0f);

/// <summary>Synchronous system theme, accent colors, and accessibility preferences snapshot.</summary>
public readonly record struct ProGpuSystemThemeInfo(
    bool IsDark,
    bool IsHighContrast,
    bool ReducedMotion,
    bool TransparencyEnabled,
    bool BoldText,
    bool AutoHideScrollBars,
    bool EnergySaver,
    uint AccentRgba8,
    uint Accent2Rgba8,
    uint Accent3Rgba8,
    float TextScaleFactor,
    uint ContrastLevel);

public enum ProGpuFileDialogKind : uint
{
    OpenFile = 0,
    OpenFiles = 1,
    SaveFile = 2,
    PickFolder = 3,
}

/// <summary>Non-blocking native file/folder picker descriptor.</summary>
public readonly record struct ProGpuFileDialogRequest(
    ProGpuFileDialogKind Kind,
    string? Title = null,
    string? SuggestedFileName = null,
    string? Filters = null,
    string? InitialDirectory = null,
    bool AllowMultiple = false);

/// <summary>Optional system theme and accessibility provider exposed via <see cref="IProGpuEventLoop.TryGetService{TService}"/>.</summary>
public interface IProGpuSystemThemeProvider
{
    ProGpuSystemThemeInfo GetTheme();
}

/// <summary>Optional external URI launcher exposed via <see cref="IProGpuEventLoop.TryGetService{TService}"/>.</summary>
public interface IProGpuLauncher
{
    bool TryLaunchUri(string uri);
}

/// <summary>Optional safe-area &amp; IME occlusion insets provider exposed via <see cref="IProGpuWindow.TryGetService{TService}"/>.</summary>
public interface IProGpuWindowInsetsProvider
{
    ProGpuWindowInsets GetInsets();
}

/// <summary>Optional soft-keyboard / IME service exposed via <see cref="IProGpuWindow.TryGetService{TService}"/>.</summary>
public interface IProGpuSoftKeyboardService
{
    void SetImeActive(bool active);
    void SetTextInputOptions(in ProGpuTextInputOptions options);
}

/// <summary>Optional Android/mobile back navigation &amp; predictive-back control exposed via <see cref="IProGpuWindow.TryGetService{TService}"/>.</summary>
public interface IProGpuBackNavigationProvider
{
    void SetBackHandled(bool canGoBack);
}

/// <summary>Optional tactile / haptic feedback provider exposed via <see cref="IProGpuWindow.TryGetService{TService}"/>.</summary>
public interface IProGpuHapticFeedbackProvider
{
    void TriggerFeedback(uint actionCode = 0u, uint feedbackType = 3u);
}

/// <summary>Optional non-blocking OS file/folder picker exposed via <see cref="IProGpuEventLoop.TryGetService{TService}"/>.</summary>
public interface IProGpuStorageDialogProvider
{
    ulong TryOpenFileDialogAsync(IProGpuWindow? owner, in ProGpuFileDialogRequest request);
    string ReadAsyncResultUtf8(ulong requestId);
}

/// <summary>Optional host-driven non-blocking frame scheduler for Android Choreographer, iOS CADisplayLink, and Browser requestAnimationFrame.</summary>
public interface IProGpuFrameScheduler
{
    bool IsExternalPumped { get; }
    void RequestNextFrame(Action<double> onFrame);
}
