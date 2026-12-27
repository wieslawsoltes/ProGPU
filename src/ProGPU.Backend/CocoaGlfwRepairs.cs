using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend;

/// <summary>
/// Corrects what GLFW's Cocoa windows report, by adding methods to GLFW's own classes. A class that
/// already implements a method (a later GLFW) is left alone.
/// </summary>
internal static unsafe class CocoaGlfwRepairs
{
    private const nint StyleTitled = 1 << 0;
    private const nint StyleResizable = 1 << 3;
    private const nint StyleFullScreen = 1 << 14;
    private const nint StyleFullSizeContentView = 1 << 15;
    private const nint ModifierControl = 1 << 18;
    private const nint ModifierCommand = 1 << 20;
    private const ushort KeyPeriod = 47;
    private const ushort KeyTab = 48;
    private const ushort KeyEscape = 53;

    private static readonly Lock s_lock = new();
    private static bool s_installed;
    private static delegate* unmanaged[Cdecl]<nint, nint, byte> s_windowIsZoomed;
    private static delegate* unmanaged[Cdecl]<nint, nint, nint, void> s_windowZoom;
    private static delegate* unmanaged[Cdecl]<nint, nint, nint, void> s_windowSetStyleMask;
    // The maximized window whose style is changing; main thread only.
    private static nint s_restyledWindow;
    private static delegate* unmanaged[Cdecl]<nint, nint, nint, byte> s_viewPerformKeyEquivalent;

    /// <summary>Idempotent; does nothing until GLFW has registered its classes.</summary>
    internal static void Install()
    {
        if (!CocoaRuntime.IsSupported)
            return;

        lock (s_lock)
        {
            if (s_installed)
                return;

            nint window = CocoaRuntime.Class("GLFWWindow\0"u8);
            nint view = CocoaRuntime.Class("GLFWContentView\0"u8);
            if (window == 0 || view == 0)
                return;

            s_windowIsZoomed = (delegate* unmanaged[Cdecl]<nint, nint, byte>)CocoaRuntime.MethodImplementation(
                CocoaRuntime.Class("NSWindow\0"u8), CocoaRuntime.Selector("isZoomed\0"u8));
            s_windowZoom = (delegate* unmanaged[Cdecl]<nint, nint, nint, void>)CocoaRuntime.MethodImplementation(
                CocoaRuntime.Class("NSWindow\0"u8), CocoaRuntime.Selector("zoom:\0"u8));
            s_windowSetStyleMask = (delegate* unmanaged[Cdecl]<nint, nint, nint, void>)CocoaRuntime.MethodImplementation(
                CocoaRuntime.Class("NSWindow\0"u8), CocoaRuntime.Selector("setStyleMask:\0"u8));
            s_viewPerformKeyEquivalent = (delegate* unmanaged[Cdecl]<nint, nint, nint, byte>)CocoaRuntime.MethodImplementation(
                CocoaRuntime.Class("NSView\0"u8), CocoaRuntime.Selector("performKeyEquivalent:\0"u8));
            if (s_windowIsZoomed == null || s_windowZoom == null ||
                s_windowSetStyleMask == null || s_viewPerformKeyEquivalent == null)
                return;

            CocoaRuntime.AddMethod(window, "isZoomed\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte>)&IsZoomed, "c@:\0"u8);
            CocoaRuntime.AddMethod(window, "zoom:\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&Zoom, "v@:@\0"u8);
            CocoaRuntime.AddMethod(window, "setStyleMask:\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&SetStyleMask, "v@:Q\0"u8);
            CocoaRuntime.AddMethod(view, "performKeyEquivalent:\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, byte>)&PerformKeyEquivalent, "c@:@\0"u8);
            s_installed = true;
        }
    }

    /// <summary>
    /// AppKit calls every window that cannot be resized zoomed, and GLFW turns that into "maximized" on
    /// the window's next resize. Such a window is maximized only when it covers its screen's work area.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte IsZoomed(nint self, nint command)
    {
        try
        {
            if (self == s_restyledWindow)
                return 1;

            if ((CocoaRuntime.Send(self, "styleMask\0"u8) & StyleResizable) != 0)
                return s_windowIsZoomed(self, command);

            nint screen = CocoaRuntime.Send(self, "screen\0"u8);
            return screen != 0 && Covers(
                CocoaRuntime.SendRect(self, "frame\0"u8),
                CocoaRuntime.SendRect(screen, "visibleFrame\0"u8)) ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// AppKit does not zoom a window that cannot be resized, so GLFW could neither maximize nor restore
    /// one. The window is resizable for the length of the call, and AppKit itself remembers the frame to
    /// restore, also when the window's style changes in between.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Zoom(nint self, nint command, nint sender)
    {
        try
        {
            nint style = CocoaRuntime.Send(self, "styleMask\0"u8);
            if (!NeedsResizableStyle(style, sender))
            {
                s_windowZoom(self, command, sender);
                return;
            }

            nint setStyle = CocoaRuntime.Selector("setStyleMask:\0"u8);
            CocoaRuntime.MessageArgument(self, setStyle, style | StyleResizable);
            s_windowZoom(self, command, sender);
            // Read again: a handler of the resize may have changed the other bits. One that makes the window
            // resizable during the call cannot be told apart and has to do so afterwards (WPF's StateChanged
            // comes after it).
            style = CocoaRuntime.Send(self, "styleMask\0"u8);
            CocoaRuntime.MessageArgument(self, setStyle, style & ~StyleResizable);
        }
        catch
        {
        }
    }

    /// <summary>
    /// A new style keeps the content's size, so a maximized window that loses its title bar no longer
    /// covers the work area, and GLFW reports it restored. A maximized window keeps its frame instead.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SetStyleMask(nint self, nint command, nint style)
    {
        try
        {
            nint oldStyle = CocoaRuntime.Send(self, "styleMask\0"u8);
            if (s_restyledWindow != 0 || ((oldStyle | style) & StyleFullScreen) != 0 ||
                (byte)CocoaRuntime.Send(self, "isZoomed\0"u8) == 0)
            {
                s_windowSetStyleMask(self, command, style);
                return;
            }

            CocoaMenuRect frame = CocoaRuntime.SendRect(self, "frame\0"u8);
            s_restyledWindow = self;
            try
            {
                s_windowSetStyleMask(self, command, style);
                if (ChangesContentSize(oldStyle, style))
                {
                    // At the screen's edge AppKit may keep the frame by itself and then leaves the content at
                    // its old size, under the new title bar. Only a frame that differs lays it out again.
                    nint setFrame = CocoaRuntime.Selector("setFrame:display:\0"u8);
                    double nudgedHeight = frame.Height > 1 ? frame.Height - 1 : frame.Height + 1;
                    CocoaRuntime.MessageRectBool(self, setFrame, frame with { Height = nudgedHeight }, 0);
                    CocoaRuntime.MessageRectBool(self, setFrame, frame, 1);
                }
            }
            finally
            {
                s_restyledWindow = 0;
            }
        }
        catch
        {
        }
    }

    /// <summary>The content is smaller than the frame only below a title bar it does not reach under.</summary>
    internal static bool ChangesContentSize(nint oldStyle, nint newStyle) =>
        HasTitleBarInset(oldStyle) != HasTitleBarInset(newStyle);

    private static bool HasTitleBarInset(nint style) =>
        (style & (StyleTitled | StyleFullSizeContentView)) == StyleTitled;

    /// <summary>GLFW sends zoom: without a sender; a request from the user keeps AppKit's refusal.</summary>
    internal static bool NeedsResizableStyle(nint style, nint sender) =>
        sender == 0 && (style & StyleResizable) == 0;

    internal static bool Covers(CocoaMenuRect frame, CocoaMenuRect workArea)
    {
        // Frames are whole points; the work area of a scaled display need not be.
        const double Tolerance = 1;
        return frame.X <= workArea.X + Tolerance &&
            frame.Y <= workArea.Y + Tolerance &&
            frame.X + frame.Width >= workArea.X + workArea.Width - Tolerance &&
            frame.Y + frame.Height >= workArea.Y + workArea.Height - Tolerance;
    }

    /// <summary>
    /// AppKit consumes these combinations after offering them as key equivalents, so keyDown: never sees
    /// them (GLFW 3.5 claims the same ones). Native views hosted in the window and menu items that use one
    /// still come first.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte PerformKeyEquivalent(nint self, nint command, nint nativeEvent)
    {
        try
        {
            // NSView's own implementation offers the event to the subviews.
            if (s_viewPerformKeyEquivalent(self, command, nativeEvent) != 0)
                return 1;

            if (!IsLostKey(
                    (ushort)CocoaRuntime.Send(nativeEvent, "keyCode\0"u8),
                    CocoaRuntime.Send(nativeEvent, "modifierFlags\0"u8)) ||
                CocoaRuntime.Send(CocoaRuntime.Send(self, "window\0"u8), "firstResponder\0"u8) != self)
                return 0;

            nint application = CocoaRuntime.Send(CocoaRuntime.Class("NSApplication\0"u8), "sharedApplication\0"u8);
            nint menu = CocoaRuntime.Send(application, "mainMenu\0"u8);
            if (menu == 0 || CocoaRuntime.MessageBoolArgument(menu, command, nativeEvent) == 0)
                CocoaRuntime.MessageArgument(self, CocoaRuntime.Selector("keyDown:\0"u8), nativeEvent);
            return 1;
        }
        catch
        {
            return 0;
        }
    }

    internal static bool IsLostKey(ushort keyCode, nint modifiers) => keyCode switch
    {
        KeyTab or KeyEscape => (modifiers & ModifierControl) != 0,
        KeyPeriod => (modifiers & ModifierCommand) != 0,
        _ => false,
    };
}
