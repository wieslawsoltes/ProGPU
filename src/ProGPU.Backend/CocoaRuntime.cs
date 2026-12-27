using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend;

/// <summary>The Objective-C runtime calls used to amend classes and answer Apple events.</summary>
internal static unsafe partial class CocoaRuntime
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    /// <summary>Native code keeps our function pointers, so this assembly must never be unloaded.</summary>
    internal static bool IsSupported =>
        OperatingSystem.IsMacOS() &&
        RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.X64 &&
        !typeof(CocoaRuntime).IsCollectible;

    internal static bool IsMainThread => pthread_main_np() != 0;

    internal static nint Class(ReadOnlySpan<byte> name)
    {
        fixed (byte* value = name)
            return objc_getClass(value);
    }

    internal static nint Selector(ReadOnlySpan<byte> name)
    {
        fixed (byte* value = name)
            return sel_registerName(value);
    }

    /// <summary>Adds an instance method. False when the class itself already implements the selector.</summary>
    internal static bool AddMethod(nint type, ReadOnlySpan<byte> selector, nint implementation, ReadOnlySpan<byte> encoding)
    {
        fixed (byte* value = encoding)
            return class_addMethod(type, Selector(selector), implementation, value) != 0;
    }

    internal static nint AllocateClass(nint parent, ReadOnlySpan<byte> name)
    {
        fixed (byte* value = name)
            return objc_allocateClassPair(parent, value, 0);
    }

    internal static nint Send(nint receiver, ReadOnlySpan<byte> selector) =>
        MessageObject(receiver, Selector(selector));

    internal static CocoaMenuRect SendRect(nint receiver, ReadOnlySpan<byte> selector)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return MessageRect(receiver, Selector(selector));

        MessageRectStret(out CocoaMenuRect result, receiver, Selector(selector));
        return result;
    }

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int pthread_main_np();

    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint objc_getClass(byte* name);

    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint sel_registerName(byte* name);

    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte class_addMethod(nint type, nint selector, nint implementation, byte* encoding);

    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint objc_allocateClassPair(nint parent, byte* name, nuint extraBytes);

    [LibraryImport(ObjC, EntryPoint = "objc_registerClassPair")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void RegisterClass(nint type);

    [LibraryImport(ObjC, EntryPoint = "class_getMethodImplementation")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint MethodImplementation(nint type, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_autoreleasePoolPush")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint PushPool();

    [LibraryImport(ObjC, EntryPoint = "objc_autoreleasePoolPop")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void PopPool(nint pool);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageObject(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint MessageArgument(nint receiver, nint selector, nint argument);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte MessageBoolArgument(nint receiver, nint selector, nint argument);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void MessageRectBool(nint receiver, nint selector, CocoaMenuRect rect, byte value);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint MessageInt32(nint receiver, nint selector, int argument);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void MessageObjectCode(nint receiver, nint selector, nint argument, uint code);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void MessageEventHandler(
        nint receiver, nint selector, nint target, nint action, uint eventClass, uint eventId);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial CocoaMenuRect MessageRect(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageRectStret(out CocoaMenuRect result, nint receiver, nint selector);
}
