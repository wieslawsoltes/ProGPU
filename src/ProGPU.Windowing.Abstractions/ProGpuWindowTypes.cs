namespace ProGPU.Windowing.Abstractions;

/// <summary>
/// Selectable windowing provider / backend kind for ProGPU hosts.
/// </summary>
public enum ProGpuWindowBackendKind : uint
{
    Auto = 0,
    FerroUI = 1,
    SilkNet = 2,
    Headless = 3,
    Win32 = 4,
    MacOS = 5,
    Wayland = 6,
    X11 = 7,
    Vnc = 8,
    Android = 9,
    IOS = 10,
    Browser = 11,
    LinuxFb = 12,
}

public enum ProGpuWindowState : uint
{
    Normal = 0,
    Minimized = 1,
    Maximized = 2,
    FullScreen = 3,
}

public enum ProGpuWindowDecorations : uint
{
    None = 0,
    BorderOnly = 1,
    Full = 2,
}

public enum ProGpuZOrderMode : uint
{
    FrontActivate = 0,
    FrontNoActivate = 1,
    Back = 2,
}

public enum ProGpuCursorShape : uint
{
    Arrow = 0,
    IBeam = 1,
    Wait = 2,
    Cross = 3,
    UpArrow = 4,
    SizeWestEast = 5,
    SizeNorthSouth = 6,
    SizeAll = 7,
    No = 8,
    Hand = 9,
    AppStarting = 10,
    Help = 11,
    TopSide = 12,
    BottomSide = 13,
    LeftSide = 14,
    RightSide = 15,
    TopLeftCorner = 16,
    TopRightCorner = 17,
    BottomLeftCorner = 18,
    BottomRightCorner = 19,
    DragMove = 20,
    DragCopy = 21,
    DragLink = 22,
    None = 23,
}

/// <summary>
/// Platform-neutral window creation options.
/// </summary>
public readonly record struct ProGpuWindowOptions
{
    public string Title { get; init; }
    public float Width { get; init; }
    public float Height { get; init; }
    public float MinWidth { get; init; }
    public float MinHeight { get; init; }
    public float MaxWidth { get; init; }
    public float MaxHeight { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public bool HasPosition { get; init; }
    public bool Resizable { get; init; }
    public bool Minimizable { get; init; }
    public bool Maximizable { get; init; }
    public bool Visible { get; init; }
    public bool TopMost { get; init; }
    public bool ShowInTaskbar { get; init; }
    public bool ExtendClientArea { get; init; }
    public bool TransparentFramebuffer { get; init; }
    public bool Popup { get; init; }
    public bool InputTransparent { get; init; }
    public bool NonActivating { get; init; }
    public ProGpuWindowDecorations Decorations { get; init; }
    public ProGpuWindowState InitialState { get; init; }

    public static ProGpuWindowOptions Default => new()
    {
        Title = "ProGPU Window",
        Width = 1280f,
        Height = 800f,
        MinWidth = 0f,
        MinHeight = 0f,
        MaxWidth = 0f,
        MaxHeight = 0f,
        X = 0,
        Y = 0,
        HasPosition = false,
        Resizable = true,
        Minimizable = true,
        Maximizable = true,
        Visible = true,
        TopMost = false,
        ShowInTaskbar = true,
        ExtendClientArea = false,
        TransparentFramebuffer = false,
        Popup = false,
        InputTransparent = false,
        NonActivating = false,
        Decorations = ProGpuWindowDecorations.Full,
        InitialState = ProGpuWindowState.Normal,
    };

    public ProGpuWindowOptions Normalized() => this with
    {
        Title = Title ?? string.Empty,
        Width = float.IsFinite(Width) && Width > 0f ? Width : 1f,
        Height = float.IsFinite(Height) && Height > 0f ? Height : 1f,
        MinWidth = float.IsFinite(MinWidth) && MinWidth >= 0f ? MinWidth : 0f,
        MinHeight = float.IsFinite(MinHeight) && MinHeight >= 0f ? MinHeight : 0f,
        MaxWidth = float.IsFinite(MaxWidth) && MaxWidth >= 0f ? MaxWidth : 0f,
        MaxHeight = float.IsFinite(MaxHeight) && MaxHeight >= 0f ? MaxHeight : 0f,
    };
}

/// <summary>
/// Snapshot of a window's logical/physical geometry, DPI scaling, position, and state.
/// </summary>
public readonly record struct ProGpuWindowMetrics(
    float LogicalWidth,
    float LogicalHeight,
    uint PhysicalWidth,
    uint PhysicalHeight,
    float ScaleFactor,
    float DesktopScaling,
    int PositionX,
    int PositionY,
    ProGpuWindowState State,
    uint Flags)
{
    public float EffectiveScaleFactor => float.IsFinite(ScaleFactor) && ScaleFactor > 0f ? ScaleFactor : 1f;
}

/// <summary>
/// Platform-neutral display monitor geometry and scaling descriptor.
/// </summary>
public readonly record struct ProGpuScreenInfo(
    int BoundsX,
    int BoundsY,
    int BoundsWidth,
    int BoundsHeight,
    int WorkAreaX,
    int WorkAreaY,
    int WorkAreaWidth,
    int WorkAreaHeight,
    float Scaling,
    bool IsPrimary,
    uint Orientation);
