namespace ProGPU.Windowing.Abstractions;

/// <summary>
/// Platform-neutral keyboard virtual key codes decoupled from Silk.NET or OS toolkits.
/// </summary>
public enum ProGpuKey : int
{
    Unknown = 0,
    Space = 32,
    Apostrophe = 39,
    Comma = 44,
    Minus = 45,
    Period = 46,
    Slash = 47,
    D0 = 48,
    D1 = 49,
    D2 = 50,
    D3 = 51,
    D4 = 52,
    D5 = 53,
    D6 = 54,
    D7 = 55,
    D8 = 56,
    D9 = 57,
    Semicolon = 59,
    Equal = 61,
    A = 65,
    B = 66,
    C = 67,
    D = 68,
    E = 69,
    F = 70,
    G = 71,
    H = 72,
    I = 73,
    J = 74,
    K = 75,
    L = 76,
    M = 77,
    N = 78,
    O = 79,
    P = 80,
    Q = 81,
    R = 82,
    S = 83,
    T = 84,
    U = 85,
    V = 86,
    W = 87,
    X = 88,
    Y = 89,
    Z = 90,
    LeftBracket = 91,
    Backslash = 92,
    RightBracket = 93,
    GraveAccent = 96,
    Escape = 256,
    Enter = 257,
    Tab = 258,
    Backspace = 259,
    Insert = 260,
    Delete = 261,
    Right = 262,
    Left = 263,
    Down = 264,
    Up = 265,
    PageUp = 266,
    PageDown = 267,
    Home = 268,
    End = 269,
    CapsLock = 280,
    ScrollLock = 281,
    NumLock = 282,
    PrintScreen = 283,
    Pause = 284,
    F1 = 290,
    F2 = 291,
    F3 = 292,
    F4 = 293,
    F5 = 294,
    F6 = 295,
    F7 = 296,
    F8 = 297,
    F9 = 298,
    F10 = 299,
    F11 = 300,
    F12 = 301,
    ShiftLeft = 340,
    ControlLeft = 341,
    AltLeft = 342,
    SuperLeft = 343,
    ShiftRight = 344,
    ControlRight = 345,
    AltRight = 346,
    SuperRight = 347,
    Menu = 348,
}

[Flags]
public enum ProGpuModifiers : uint
{
    None = 0,
    Shift = 1u << 0,
    Control = 1u << 1,
    Alt = 1u << 2,
    Super = 1u << 3,
    CapsLock = 1u << 4,
    NumLock = 1u << 5,
}

public enum ProGpuMouseButton : int
{
    Left = 0,
    Right = 1,
    Middle = 2,
    XButton1 = 3,
    XButton2 = 4,
    Other = 5,
}

public enum ProGpuPointerDeviceKind : int
{
    Mouse = 0,
    Touch = 1,
    Pen = 2,
    Unknown = 3,
}

public enum ProGpuEventKind : uint
{
    None = 0,
    Resized = 1,
    Moved = 2,
    ScaleFactorChanged = 3,
    Focused = 4,
    CloseRequested = 5,
    RedrawRequested = 6,
    WindowStateChanged = 7,
    KeyDown = 8,
    KeyUp = 9,
    TextInput = 10,
    PointerMoved = 11,
    PointerPressed = 12,
    PointerReleased = 13,
    PointerWheel = 14,
    PointerEntered = 15,
    PointerLeft = 16,
    ImeEnabled = 17,
    ImePreedit = 18,
    ImeCommit = 19,
    ImeDisabled = 20,
    UserEvent = 21,
    Destroyed = 22,
    Resumed = 23,
    Exiting = 24,
    PointerCancel = 25,
    Touch = 26,
    PinchGesture = 27,
    Suspended = 28,
    MemoryWarning = 29,
    ThemeChanged = 30,
    InsetsChanged = 31,
    InputPaneChanged = 32,
    BackRequested = 33,
    AsyncResult = 34,
    DragDrop = 35,
}

/// <summary>
/// Unified platform-neutral window, pointer, keyboard, IME, and user event payload.
/// </summary>
public readonly record struct ProGpuInputEvent
{
    public ProGpuEventKind Kind { get; init; }
    public ulong WindowId { get; init; }
    public ulong TimestampMs { get; init; }

    public float X { get; init; }
    public float Y { get; init; }
    public float DeltaX { get; init; }
    public float DeltaY { get; init; }
    public float Width { get; init; }
    public float Height { get; init; }
    public int PhysicalWidth { get; init; }
    public int PhysicalHeight { get; init; }
    public double ScaleFactor { get; init; }

    public ProGpuKey Key { get; init; }
    public int RawKeyCode { get; init; }
    public int PhysicalKeyCode { get; init; }
    public ProGpuModifiers Modifiers { get; init; }
    public ProGpuMouseButton MouseButton { get; init; }
    public ulong PointerId { get; init; }
    public ProGpuPointerDeviceKind PointerDeviceKind { get; init; }
    public ulong DeviceId { get; init; }

    public bool Focused { get; init; }
    public ProGpuWindowState WindowState { get; init; }
    public bool Occluded { get; init; }
    public uint Reason { get; init; }

    public int ImeCursorStart { get; init; }
    public int ImeCursorEnd { get; init; }

    public ulong UserTag { get; init; }
    public ulong UserPayload { get; init; }
    public float Pressure { get; init; }
    public uint TouchPhase { get; init; }
    public bool ThemeIsDark { get; init; }

    public float InsetLeft { get; init; }
    public float InsetTop { get; init; }
    public float InsetRight { get; init; }
    public float InsetBottom { get; init; }
    public ulong AsyncRequestId { get; init; }
    public int AsyncStatus { get; init; }
    public int AsyncByteLength { get; init; }
    public uint BackPhase { get; init; }
    public float BackProgress { get; init; }
    public uint DragDropKind { get; init; }
    public uint DragDropEffects { get; init; }

    public string? Text { get; init; }
}
