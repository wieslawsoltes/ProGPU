namespace ProGPU.Windowing.Abstractions;

/// <summary>
/// Platform-neutral native surface handle kinds matching <c>raw-window-handle</c> 0.6
/// and WebGPU surface descriptors without referencing Silk.NET.
/// </summary>
public enum ProGpuSurfaceKind : uint
{
    None = 0,
    Win32 = 1,
    AppKit = 2,
    UiKit = 3,
    Wayland = 4,
    Xlib = 5,
    Xcb = 6,
    Android = 7,
    Web = 8,
    DrmGbm = 9,
    Headless = 10,
    MetalLayer = 11,
}

/// <summary>
/// Platform-neutral native presentation surface descriptor bridging windowing backends
/// (such as FerroUI, Silk.NET, Android, iOS, or Browser) directly to WebGPU/Dawn or native compositors.
/// </summary>
public readonly record struct ProGpuSurfaceHandle(
    ProGpuSurfaceKind Kind,
    nint WindowHandle,
    nint ExtraHandle,
    nint DisplayHandle,
    uint Width,
    uint Height,
    float ScaleFactor)
{
    public static ProGpuSurfaceHandle Empty => new(
        ProGpuSurfaceKind.None,
        nint.Zero,
        nint.Zero,
        nint.Zero,
        0u,
        0u,
        1f);

    /// <summary>
    /// Creates an offscreen/headless surface handle with non-zero clamped pixel dimensions.
    /// </summary>
    public static ProGpuSurfaceHandle CreateHeadless(uint width, uint height, float scaleFactor = 1f) => new(
        ProGpuSurfaceKind.Headless,
        nint.Zero,
        nint.Zero,
        nint.Zero,
        Math.Max(1u, width),
        Math.Max(1u, height),
        float.IsFinite(scaleFactor) && scaleFactor > 0f ? scaleFactor : 1f);

    /// <summary>
    /// Gets whether this handle represents a valid native or headless surface descriptor.
    /// </summary>
    public bool IsValid => Kind switch
    {
        ProGpuSurfaceKind.None => false,
        ProGpuSurfaceKind.Headless => Width > 0u && Height > 0u,
        ProGpuSurfaceKind.Win32 => WindowHandle != nint.Zero,
        ProGpuSurfaceKind.AppKit => WindowHandle != nint.Zero || ExtraHandle != nint.Zero,
        ProGpuSurfaceKind.UiKit => WindowHandle != nint.Zero || ExtraHandle != nint.Zero,
        ProGpuSurfaceKind.Wayland => WindowHandle != nint.Zero && DisplayHandle != nint.Zero,
        ProGpuSurfaceKind.Xlib => WindowHandle != nint.Zero && DisplayHandle != nint.Zero,
        ProGpuSurfaceKind.Xcb => WindowHandle != nint.Zero && DisplayHandle != nint.Zero,
        ProGpuSurfaceKind.Android => WindowHandle != nint.Zero,
        ProGpuSurfaceKind.Web => WindowHandle != nint.Zero,
        ProGpuSurfaceKind.DrmGbm => WindowHandle != nint.Zero,
        ProGpuSurfaceKind.MetalLayer => WindowHandle != nint.Zero,
        _ => false,
    };

    /// <summary>
    /// Gets whether this surface carries an OS presentation handle (non-headless).
    /// </summary>
    public bool IsPresentable => Kind != ProGpuSurfaceKind.None && Kind != ProGpuSurfaceKind.Headless && IsValid;

    /// <summary>
    /// Returns a normalized positive scale factor (defaulting to 1.0 when non-finite or non-positive).
    /// </summary>
    public float EffectiveScaleFactor => float.IsFinite(ScaleFactor) && ScaleFactor > 0f ? ScaleFactor : 1f;

    /// <summary>
    /// Returns a copy with updated pixel dimensions clamped to at least 1x1.
    /// </summary>
    public ProGpuSurfaceHandle WithSize(uint width, uint height) => this with
    {
        Width = Math.Max(1u, width),
        Height = Math.Max(1u, height),
    };

    /// <summary>
    /// Returns a copy with an updated positive scale factor.
    /// </summary>
    public ProGpuSurfaceHandle WithScaleFactor(float scaleFactor) => this with
    {
        ScaleFactor = float.IsFinite(scaleFactor) && scaleFactor > 0f ? scaleFactor : 1f,
    };
}
