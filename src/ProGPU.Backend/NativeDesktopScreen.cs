namespace ProGPU.Backend;

/// <summary>
/// One display, in the desktop coordinates windows use: the origin is the primary display's top left, and Y goes down.
/// </summary>
/// <param name="Id">The platform's display identifier (<c>CGDirectDisplayID</c> on macOS).</param>
/// <param name="Name">The name the platform shows for the display, when it has one.</param>
/// <param name="Position">The display's top left corner.</param>
/// <param name="Size">The display's size.</param>
/// <param name="WorkAreaPosition">The top left corner of the part that system bars leave free.</param>
/// <param name="WorkAreaSize">The size of the part that system bars leave free.</param>
/// <param name="Scale">Device pixels per desktop coordinate unit.</param>
/// <param name="IsPrimary">Whether this is the display that holds the desktop origin.</param>
public readonly record struct NativeDesktopScreenInfo(
    uint Id,
    string? Name,
    NativeWindowPoint Position,
    NativeWindowSize Size,
    NativeWindowPoint WorkAreaPosition,
    NativeWindowSize WorkAreaSize,
    double Scale,
    bool IsPrimary);

/// <summary>Lists the displays where the platform's own answer is more complete than the windowing library's.</summary>
public static class NativeDesktopScreen
{
    /// <summary>
    /// The displays, the primary one first, where the platform has an answer of its own that the windowing library
    /// does not give. macOS answers with <c>NSScreen.screens</c>: GLFW leaves out the displays that are asleep, which
    /// behind a locked screen is all of them. Everything else returns false, and its windowing library stays the source.
    /// </summary>
    public static bool TryGetScreens(
        NativeWindowKind platformKind,
        out IReadOnlyList<NativeDesktopScreenInfo> screens)
    {
        screens = [];
        try
        {
            return OperatingSystem.IsMacOS() && platformKind == NativeWindowKind.Cocoa &&
                CocoaNativeDesktopPointer.TryGetScreens(out screens);
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch (BadImageFormatException) { return false; }
    }
}
