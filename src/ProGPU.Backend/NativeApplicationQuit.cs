using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend;

/// <summary>
/// Lets a UI framework answer the desktop's request to quit the application (macOS: the Dock's Quit,
/// log out, restart and shut down). GLFW's own answer is always "cancelled", which stops a log out
/// even when every window agreed to close.
/// </summary>
public static unsafe class NativeApplicationQuit
{
    // Four-character codes: aevt/quit, the error-number parameter errn, and userCanceledErr.
    private const uint CoreEventClass = 0x61657674;
    private const uint QuitEvent = 0x71756974;
    private const uint ErrorNumber = 0x6572726E;
    private const int UserCanceled = -128;

    private static Func<Action<bool>, bool>? s_handler;
    private static bool s_installed;
    private static bool s_pending;

    /// <summary>
    /// Sets the handler, replacing an earlier one; null restores the default. It runs on the main thread
    /// inside event dispatch, so it must queue the closing of windows and return true, then report once
    /// through its argument whether the application accepted. Returning false leaves the request to the
    /// default. Call after the first window exists, on the main thread. False where unsupported.
    /// </summary>
    public static bool TrySetHandler(Func<Action<bool>, bool>? handler)
    {
        if (!CocoaRuntime.IsSupported || !CocoaRuntime.IsMainThread)
            return false;

        nint pool = CocoaRuntime.PushPool();
        try
        {
            nint manager = EventManager();
            if (manager == 0)
                return false;

            if (!s_installed)
            {
                nint type = CocoaRuntime.AllocateClass(CocoaRuntime.Class("NSObject\0"u8), "ProGPUQuitEventHandler\0"u8);
                if (type == 0)
                    return false;

                CocoaRuntime.AddMethod(type, "handleQuit:withReplyEvent:\0"u8,
                    (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint, void>)&OnQuit, "v@:@@\0"u8);
                CocoaRuntime.RegisterClass(type);
                // AppKit does not retain the target: this one lives as long as the process.
                nint target = CocoaRuntime.Send(type, "new\0"u8);
                CocoaRuntime.MessageEventHandler(manager,
                    CocoaRuntime.Selector("setEventHandler:andSelector:forEventClass:andEventID:\0"u8),
                    target, CocoaRuntime.Selector("handleQuit:withReplyEvent:\0"u8), CoreEventClass, QuitEvent);
                s_installed = true;
            }

            s_handler = handler;
            return true;
        }
        finally
        {
            CocoaRuntime.PopPool(pool);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnQuit(nint self, nint command, nint request, nint reply)
    {
        try
        {
            if (s_pending)
            {
                // The first request is still asking the user, typically about unsaved work.
                SetCanceled(reply);
                return;
            }

            if (s_handler is { } handler)
            {
                nint suspension = 0;
                bool completed = false;
                bool accepted = false;
                s_pending = true;
                bool handled = false;
                try
                {
                    handled = handler(result =>
                    {
                        if (completed)
                            return;
                        completed = true;
                        accepted = result;
                        s_pending = false;
                        if (suspension != 0)
                            Resume(suspension, result);
                    });
                }
                finally
                {
                    if (!handled)
                    {
                        completed = true;
                        s_pending = false;
                    }
                }

                if (handled)
                {
                    // The event loop keeps running while the application decides.
                    if (!completed)
                        suspension = CocoaRuntime.Send(EventManager(), "suspendCurrentAppleEvent\0"u8);
                    else if (!accepted)
                        SetCanceled(reply);
                    return;
                }
            }

            // What AppKit's own handler does.
            nint application = CocoaRuntime.Send(CocoaRuntime.Class("NSApplication\0"u8), "sharedApplication\0"u8);
            CocoaRuntime.MessageArgument(application, CocoaRuntime.Selector("terminate:\0"u8), 0);
            // Returning means something refused.
            SetCanceled(reply);
        }
        catch (Exception exception)
        {
            // An exception must not unwind into AppKit.
            System.Diagnostics.Trace.TraceError("The quit request failed: " + exception);
            SetCanceled(reply);
        }
    }

    private static void Resume(nint suspension, bool accepted)
    {
        nint pool = CocoaRuntime.PushPool();
        try
        {
            nint manager = EventManager();
            if (!accepted)
                SetCanceled(CocoaRuntime.MessageArgument(
                    manager, CocoaRuntime.Selector("replyAppleEventForSuspensionID:\0"u8), suspension));
            CocoaRuntime.MessageArgument(manager, CocoaRuntime.Selector("resumeWithSuspensionID:\0"u8), suspension);
        }
        finally
        {
            CocoaRuntime.PopPool(pool);
        }
    }

    private static void SetCanceled(nint reply)
    {
        if (reply == 0)
            return;
        nint error = CocoaRuntime.MessageInt32(CocoaRuntime.Class("NSAppleEventDescriptor\0"u8),
            CocoaRuntime.Selector("descriptorWithInt32:\0"u8), UserCanceled);
        CocoaRuntime.MessageObjectCode(reply, CocoaRuntime.Selector("setParamDescriptor:forKeyword:\0"u8), error, ErrorNumber);
    }

    private static nint EventManager()
    {
        nint type = CocoaRuntime.Class("NSAppleEventManager\0"u8);
        return type == 0 ? 0 : CocoaRuntime.Send(type, "sharedAppleEventManager\0"u8);
    }
}
