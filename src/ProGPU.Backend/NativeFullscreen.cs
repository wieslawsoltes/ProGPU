using Silk.NET.GLFW;
using Silk.NET.Windowing;

namespace ProGPU.Backend;

/// <summary>Keeps a window out of GLFW's full screen when GLFW has no display to put it on.</summary>
public static unsafe class NativeFullscreen
{
    /// <summary>
    /// The state to ask Silk for. GLFW leaves sleeping displays out, so while the Mac is locked it has no
    /// primary monitor; Silk passes that null on and GLFW crashes the process. Full screen then becomes
    /// maximized. Call on the main thread.
    /// </summary>
    public static WindowState Resolve(WindowState requested) => Resolve(requested, HasPrimaryMonitor);

    internal static WindowState Resolve(WindowState requested, Func<bool> hasPrimaryMonitor) =>
        requested == WindowState.Fullscreen && !hasPrimaryMonitor() ? WindowState.Maximized : requested;

    private static bool HasPrimaryMonitor() =>
        !OperatingSystem.IsMacOS() || GlfwProvider.GLFW.Value.GetPrimaryMonitor() != null;
}
