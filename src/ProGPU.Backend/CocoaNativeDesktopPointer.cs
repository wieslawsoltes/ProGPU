using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend;

internal static unsafe partial class CocoaNativeDesktopPointer
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    internal static bool TryGetPosition(out NativeWindowPoint position)
    {
        position = default;
        if (pthread_main_np() == 0 ||
            RuntimeInformation.ProcessArchitecture is not (Architecture.Arm64 or Architecture.X64) ||
            typeof(CocoaNativeDesktopPointer).IsCollectible)
            return false;

        nint poolClass = Class("NSAutoreleasePool\0"u8);
        nint screenClass = Class("NSScreen\0"u8);
        nint eventClass = Class("NSEvent\0"u8);
        if (poolClass == 0 || screenClass == 0 || eventClass == 0)
            return false;

        nint pool = Send(Send(poolClass, "alloc\0"u8), "init\0"u8);
        if (pool == 0)
            return false;

        try
        {
            nint primary = Send(Send(screenClass, "screens\0"u8), "firstObject\0"u8);
            if (primary == 0)
                return false;

            nint frameSelector = Selector("frame\0"u8);
            CocoaMenuRect primaryFrame;
            if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
                MessageRectStret(out primaryFrame, primary, frameSelector);
            else
                primaryFrame = MessageRect(primary, frameSelector);

            CocoaMenuPoint nativePoint = MessagePoint(eventClass, Selector("mouseLocation\0"u8));
            return TryMapToDesktop(nativePoint, primaryFrame, out position);
        }
        finally
        {
            MessageVoid(pool, Selector("release\0"u8));
        }
    }

    /// <summary>A screen as AppKit describes it: the origin is the primary screen's bottom left, and Y goes up.</summary>
    internal readonly record struct CocoaScreen(
        uint Id,
        string? Name,
        CocoaMenuRect Frame,
        CocoaMenuRect VisibleFrame,
        double Scale);

    /// <summary>Every screen AppKit knows, whether or not its display is awake.</summary>
    internal static bool TryGetScreens(out IReadOnlyList<NativeDesktopScreenInfo> screens)
    {
        screens = [];
        if (RuntimeInformation.ProcessArchitecture is not (Architecture.Arm64 or Architecture.X64) ||
            typeof(CocoaNativeDesktopPointer).IsCollectible ||
            !NativeLibrary.TryLoad("/System/Library/Frameworks/AppKit.framework/AppKit", out _))
            return false;

        nint poolClass = Class("NSAutoreleasePool\0"u8);
        nint screenClass = Class("NSScreen\0"u8);
        if (poolClass == 0 || screenClass == 0)
            return false;

        nint pool = Send(Send(poolClass, "alloc\0"u8), "init\0"u8);
        if (pool == 0)
            return false;

        try
        {
            nint array = Send(screenClass, "screens\0"u8);
            nint numberKey = MessageObjectText(Class("NSString\0"u8), Selector("stringWithUTF8String:\0"u8), "NSScreenNumber\0"u8);
            nuint count = array == 0 ? 0 : (nuint)Send(array, "count\0"u8);
            var found = new List<CocoaScreen>();
            for (nuint index = 0; index < count; index++)
            {
                nint screen = MessageObjectIndex(array, Selector("objectAtIndex:\0"u8), index);
                nint number = MessageObjectObject(Send(screen, "deviceDescription\0"u8), Selector("objectForKey:\0"u8), numberKey);
                nint name = Send(screen, "localizedName\0"u8);
                found.Add(new CocoaScreen(
                    number == 0 ? 0 : (uint)Send(number, "unsignedIntValue\0"u8),
                    name == 0 ? null : Marshal.PtrToStringUTF8(Send(name, "UTF8String\0"u8)),
                    ReadRect(screen, "frame\0"u8),
                    ReadRect(screen, "visibleFrame\0"u8),
                    MessageDouble(screen, Selector("backingScaleFactor\0"u8))));
            }

            screens = MapScreens(found);
            return screens.Count != 0;
        }
        finally
        {
            MessageVoid(pool, Selector("release\0"u8));
        }
    }

    /// <summary>
    /// The same screens in desktop coordinates. The first one is the primary screen, whichever has the focus; a screen
    /// without a usable frame is left out.
    /// </summary>
    internal static IReadOnlyList<NativeDesktopScreenInfo> MapScreens(IReadOnlyList<CocoaScreen> screens)
    {
        var result = new List<NativeDesktopScreenInfo>(screens.Count);
        foreach (CocoaScreen screen in screens)
        {
            CocoaMenuRect primary = screens[0].Frame;
            if (!TryMapRect(screen.Frame, primary, out NativeWindowPoint position, out NativeWindowSize size))
                continue;
            if (!TryMapRect(screen.VisibleFrame, primary, out NativeWindowPoint workPosition, out NativeWindowSize workSize))
                (workPosition, workSize) = (position, size);
            result.Add(new NativeDesktopScreenInfo(screen.Id, screen.Name, position, size, workPosition, workSize,
                screen.Scale is > 0 and <= 8 ? screen.Scale : 1, IsPrimary: result.Count == 0));
        }
        return result;
    }

    private static bool TryMapRect(
        CocoaMenuRect rect,
        CocoaMenuRect primaryFrame,
        out NativeWindowPoint position,
        out NativeWindowSize size)
    {
        position = default;
        size = default;
        if (!(rect.Width > 0 && rect.Height > 0) ||
            !TryRoundCoordinate(rect.Width, out int width) || !TryRoundCoordinate(rect.Height, out int height) ||
            !TryMapToDesktop(new CocoaMenuPoint(rect.X, rect.Y + rect.Height), primaryFrame, out position))
            return false;
        size = new NativeWindowSize(width, height);
        return true;
    }

    private static CocoaMenuRect ReadRect(nint receiver, ReadOnlySpan<byte> selector)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return MessageRect(receiver, Selector(selector));
        MessageRectStret(out CocoaMenuRect rect, receiver, Selector(selector));
        return rect;
    }

    internal static bool TryMapToDesktop(
        CocoaMenuPoint nativePoint,
        CocoaMenuRect primaryFrame,
        out NativeWindowPoint position)
    {
        position = default;
        if (!double.IsFinite(nativePoint.X) || !double.IsFinite(nativePoint.Y) ||
            !double.IsFinite(primaryFrame.X) || !double.IsFinite(primaryFrame.Y) ||
            !double.IsFinite(primaryFrame.Width) || !double.IsFinite(primaryFrame.Height) ||
            primaryFrame.Width <= 0 || primaryFrame.Height <= 0)
            return false;

        double desktopX = nativePoint.X - primaryFrame.X;
        double desktopY = primaryFrame.Y + primaryFrame.Height - nativePoint.Y;
        if (!TryRoundCoordinate(desktopX, out int x) || !TryRoundCoordinate(desktopY, out int y))
            return false;

        position = new NativeWindowPoint(x, y);
        return true;
    }

    private static bool TryRoundCoordinate(double value, out int result)
    {
        result = 0;
        if (!double.IsFinite(value) || value < int.MinValue || value > int.MaxValue)
            return false;
        result = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return true;
    }

    private static nint Class(ReadOnlySpan<byte> name)
    {
        fixed (byte* value = name)
            return objc_getClass(value);
    }

    private static nint Selector(ReadOnlySpan<byte> name)
    {
        fixed (byte* value = name)
            return sel_registerName(value);
    }

    private static nint Send(nint receiver, ReadOnlySpan<byte> selector) =>
        MessageObject(receiver, Selector(selector));

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int pthread_main_np();

    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint objc_getClass(byte* name);

    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint sel_registerName(byte* name);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageObject(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial CocoaMenuPoint MessagePoint(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial CocoaMenuRect MessageRect(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageRectStret(out CocoaMenuRect result, nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoid(nint receiver, nint selector);

    private static nint MessageObjectText(nint receiver, nint selector, ReadOnlySpan<byte> text)
    {
        fixed (byte* value = text)
            return MessageObjectObject(receiver, selector, (nint)value);
    }

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageObjectObject(nint receiver, nint selector, nint argument);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageObjectIndex(nint receiver, nint selector, nuint index);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial double MessageDouble(nint receiver, nint selector);
}
