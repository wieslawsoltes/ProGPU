using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend;

/// <summary>
/// Built-in macOS AppKit NSTextInputClient bridge hooked onto the window's content NSView.
/// Unregistered NSViews pass directly through to their original Objective-C implementations.
/// </summary>
internal sealed unsafe partial class MacOsDesktopTextInputSession : INativeDesktopTextInputSession
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static readonly nuint NsNotFound = nuint.MaxValue;

    private static readonly object s_gate = new();
    private static readonly Dictionary<nint, MacOsDesktopTextInputSession> s_sessions = new();
    private static readonly Dictionary<nint, HookedClassImps> s_hookedClasses = new();

    private readonly nint _nsWindow;
    private readonly nint _contentView;
    private readonly NativeDesktopTextInputCompositionState _state = new();
    private CocoaRange _markedSelection;
    private bool _disposed;

    private sealed class HookedClassImps
    {
        public nint SetMarkedText;
        public nint UnmarkText;
        public nint InsertText;
        public nint FirstRect;
        public nint HasMarkedText;
        public nint MarkedRange;
        public nint KeyDown;
    }

    private MacOsDesktopTextInputSession(nint nsWindow, nint contentView)
    {
        _nsWindow = nsWindow;
        _contentView = contentView;
    }

    public bool ForwardsKeys => false;

    public event Action<string, int>? CompositionChanged
    {
        add => _state.CompositionChanged += value;
        remove => _state.CompositionChanged -= value;
    }

    public event Action<string>? TextCommitted
    {
        add => _state.TextCommitted += value;
        remove => _state.TextCommitted -= value;
    }

    internal static MacOsDesktopTextInputSession? TryAttach(nint nsWindow)
    {
        if (!OperatingSystem.IsMacOS() || nsWindow == 0 || typeof(MacOsDesktopTextInputSession).IsCollectible)
            return null;

        try
        {
            if (pthread_main_np() == 0)
                return null;

            nint contentView = MsgSendObject(nsWindow, Sel("contentView\0"u8));
            if (contentView == 0)
                return null;

            nint viewClass = ObjectGetClass(contentView);
            if (viewClass == 0 || !EnsureClassHooked(viewClass))
                return null;

            var session = new MacOsDesktopTextInputSession(nsWindow, contentView);
            lock (s_gate)
            {
                s_sessions[contentView] = session;
            }
            return session;
        }
        catch
        {
            return null;
        }
    }

    public void NotifyFocusEnter(in NativeTextInputState state)
    {
        if (_disposed)
            return;

        if (!_state.EnterFocus(state))
            DiscardMarkedTextOnAppKit();
    }

    public void NotifyFocusLeave()
    {
        if (_disposed)
            return;

        bool wasComposing = _state.IsComposing;
        _state.LeaveFocus();
        _markedSelection = default;
        if (wasComposing)
            DiscardMarkedTextOnAppKit();
    }

    public void UpdateState(in NativeTextInputState state)
    {
        if (_disposed)
            return;

        bool wasComposing = _state.IsComposing;
        if (!_state.UpdateState(state) && wasComposing)
        {
            _markedSelection = default;
            DiscardMarkedTextOnAppKit();
        }
    }

    public void Pump()
    {
    }

    public bool ProcessKeyEvent(int virtualKey, bool shift, bool control) => false;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        bool wasComposing = _state.IsComposing;
        _state.Dispose();
        lock (s_gate)
        {
            if (s_sessions.TryGetValue(_contentView, out MacOsDesktopTextInputSession? existing) &&
                ReferenceEquals(existing, this))
            {
                s_sessions.Remove(_contentView);
            }
        }
        if (wasComposing && pthread_main_np() != 0)
            DiscardMarkedTextOnAppKit();
    }

    private void DiscardMarkedTextOnAppKit()
    {
        try
        {
            if (pthread_main_np() == 0)
                return;

            nint cls = GetClass("NSTextInputContext\0"u8);
            if (cls == 0)
                return;

            nint current = MsgSendObject(cls, Sel("currentInputContext\0"u8));
            if (current != 0)
                MsgSendVoid(current, Sel("discardMarkedText\0"u8));
        }
        catch
        {
        }
    }

    private static bool EnsureClassHooked(nint viewClass)
    {
        lock (s_gate)
        {
            if (s_hookedClasses.ContainsKey(viewClass))
                return true;

            nint setMarked = ReplaceMethod(viewClass, "setMarkedText:selectedRange:replacementRange:\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, CocoaRange, CocoaRange, void>)&HookSetMarkedText);
            nint unmark = ReplaceMethod(viewClass, "unmarkText\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, void>)&HookUnmarkText);
            nint insert = ReplaceMethod(viewClass, "insertText:replacementRange:\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, CocoaRange, void>)&HookInsertText);
            nint firstRect = ReplaceMethod(viewClass, "firstRectForCharacterRange:actualRange:\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, CocoaRange, nint, CocoaRect>)&HookFirstRect);
            nint hasMarked = ReplaceMethod(viewClass, "hasMarkedText\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte>)&HookHasMarkedText);
            nint markedRange = ReplaceMethod(viewClass, "markedRange\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, CocoaRange>)&HookMarkedRange);
            nint keyDown = ReplaceMethod(viewClass, "keyDown:\0"u8,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&HookKeyDown);

            if (setMarked == 0 || unmark == 0 || insert == 0 || firstRect == 0 ||
                hasMarked == 0 || markedRange == 0 || keyDown == 0)
            {
                // Roll back any partially replaced IMPs on unexpected non-NSTextInputClient NSViews.
                RestoreMethod(viewClass, "setMarkedText:selectedRange:replacementRange:\0"u8, setMarked);
                RestoreMethod(viewClass, "unmarkText\0"u8, unmark);
                RestoreMethod(viewClass, "insertText:replacementRange:\0"u8, insert);
                RestoreMethod(viewClass, "firstRectForCharacterRange:actualRange:\0"u8, firstRect);
                RestoreMethod(viewClass, "hasMarkedText\0"u8, hasMarked);
                RestoreMethod(viewClass, "markedRange\0"u8, markedRange);
                RestoreMethod(viewClass, "keyDown:\0"u8, keyDown);
                return false;
            }

            s_hookedClasses[viewClass] = new HookedClassImps
            {
                SetMarkedText = setMarked,
                UnmarkText = unmark,
                InsertText = insert,
                FirstRect = firstRect,
                HasMarkedText = hasMarked,
                MarkedRange = markedRange,
                KeyDown = keyDown,
            };
            return true;
        }
    }

    private static nint ReplaceMethod(nint cls, ReadOnlySpan<byte> selectorName, nint replacement)
    {
        nint method = ClassGetInstanceMethod(cls, Sel(selectorName));
        if (method == 0)
            return 0;

        return MethodSetImplementation(method, replacement);
    }

    private static void RestoreMethod(nint cls, ReadOnlySpan<byte> selectorName, nint original)
    {
        if (original == 0)
            return;

        nint method = ClassGetInstanceMethod(cls, Sel(selectorName));
        if (method != 0)
            _ = MethodSetImplementation(method, original);
    }

    private static bool TryGetHook(nint self, out MacOsDesktopTextInputSession? session, out HookedClassImps? imps)
    {
        nint cls = ObjectGetClass(self);
        lock (s_gate)
        {
            s_sessions.TryGetValue(self, out session);
            s_hookedClasses.TryGetValue(cls, out imps);
        }
        return imps is not null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void HookSetMarkedText(nint self, nint sel, nint textObj, CocoaRange selectedRange, CocoaRange replacementRange)
    {
        try
        {
            if (!TryGetHook(self, out MacOsDesktopTextInputSession? session, out HookedClassImps? imps))
                return;

            if (session is { _disposed: false } && session._state.IsFocused && !session._state.IsPassword)
            {
                string text = ExtractNsString(textObj);
                session._markedSelection = selectedRange;
                int caret = text.Length == 0
                    ? -1
                    : (int)Math.Min((ulong)text.Length, selectedRange.Location + selectedRange.Length);
                session._state.UpdateComposition(text, caret);
            }

            ((delegate* unmanaged[Cdecl]<nint, nint, nint, CocoaRange, CocoaRange, void>)imps!.SetMarkedText)(
                self, sel, textObj, selectedRange, replacementRange);
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void HookUnmarkText(nint self, nint sel)
    {
        try
        {
            if (!TryGetHook(self, out MacOsDesktopTextInputSession? session, out HookedClassImps? imps))
                return;

            if (session is { _disposed: false })
            {
                session._markedSelection = default;
                session._state.CancelComposition();
            }

            ((delegate* unmanaged[Cdecl]<nint, nint, void>)imps!.UnmarkText)(self, sel);
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void HookInsertText(nint self, nint sel, nint textObj, CocoaRange replacementRange)
    {
        try
        {
            if (!TryGetHook(self, out MacOsDesktopTextInputSession? session, out HookedClassImps? imps))
                return;

            if (session is { _disposed: false } && session._state.IsComposing)
            {
                string text = ExtractNsString(textObj);
                session._markedSelection = default;
                session._state.CommitText(text);
                // Clear GLFW's internal marked text without letting it re-emit characters.
                ((delegate* unmanaged[Cdecl]<nint, nint, void>)imps!.UnmarkText)(self, Sel("unmarkText\0"u8));
                return;
            }

            ((delegate* unmanaged[Cdecl]<nint, nint, nint, CocoaRange, void>)imps!.InsertText)(
                self, sel, textObj, replacementRange);
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static CocoaRect HookFirstRect(nint self, nint sel, CocoaRange range, nint actualRange)
    {
        try
        {
            if (!TryGetHook(self, out MacOsDesktopTextInputSession? session, out HookedClassImps? imps))
                return default;

            if (session is { _disposed: false } && session._state.IsFocused)
            {
                NativeTextInputState caret = session._state.EffectiveAnchor;
                CocoaRect bounds = SendRect(self, Sel("bounds\0"u8));
                bool isFlipped = MsgSendByte(self, Sel("isFlipped\0"u8)) != 0;
                double viewY = isFlipped ? caret.CaretY : bounds.Height - caret.CaretY - caret.CaretHeight;
                var viewRect = new CocoaRect(caret.CaretX, viewY, caret.CaretWidth, caret.CaretHeight);
                CocoaRect windowRect = SendConvertRectToView(self, Sel("convertRect:toView:\0"u8), viewRect, 0);
                return SendConvertRectToScreen(session._nsWindow, Sel("convertRectToScreen:\0"u8), windowRect);
            }

            return ((delegate* unmanaged[Cdecl]<nint, nint, CocoaRange, nint, CocoaRect>)imps!.FirstRect)(
                self, sel, range, actualRange);
        }
        catch
        {
            return default;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte HookHasMarkedText(nint self, nint sel)
    {
        try
        {
            if (!TryGetHook(self, out MacOsDesktopTextInputSession? session, out HookedClassImps? imps))
                return 0;

            if (session is { _disposed: false } && session._state.IsFocused)
                return (byte)(session._state.IsComposing ? 1 : 0);

            return ((delegate* unmanaged[Cdecl]<nint, nint, byte>)imps!.HasMarkedText)(self, sel);
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static CocoaRange HookMarkedRange(nint self, nint sel)
    {
        try
        {
            if (!TryGetHook(self, out MacOsDesktopTextInputSession? session, out HookedClassImps? imps))
                return new CocoaRange(NsNotFound, 0);

            if (session is { _disposed: false } && session._state.IsFocused)
            {
                int len = session._state.CompositionText.Length;
                return len > 0 ? new CocoaRange(0, (nuint)len) : new CocoaRange(NsNotFound, 0);
            }

            return ((delegate* unmanaged[Cdecl]<nint, nint, CocoaRange>)imps!.MarkedRange)(self, sel);
        }
        catch
        {
            return new CocoaRange(NsNotFound, 0);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void HookKeyDown(nint self, nint sel, nint nsEvent)
    {
        try
        {
            if (!TryGetHook(self, out MacOsDesktopTextInputSession? session, out HookedClassImps? imps))
                return;

            // While an IME composition is open, route keys directly to AppKit's interpretKeyEvents:
            // so candidate selection, Backspace, Enter, and Escape stay inside the input method.
            if (session is { _disposed: false } && session._state.IsComposing && nsEvent != 0)
            {
                nint arrayClass = GetClass("NSArray\0"u8);
                nint events = arrayClass != 0 ? MsgSendObjectObject(arrayClass, Sel("arrayWithObject:\0"u8), nsEvent) : 0;
                if (events != 0)
                {
                    MsgSendVoidObject(self, Sel("interpretKeyEvents:\0"u8), events);
                    return;
                }
            }

            ((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)imps!.KeyDown)(self, sel, nsEvent);
        }
        catch
        {
        }
    }

    private static string ExtractNsString(nint obj)
    {
        if (obj == 0)
            return string.Empty;

        nint stringSel = Sel("string\0"u8);
        if (MsgSendByteObject(obj, Sel("respondsToSelector:\0"u8), stringSel) != 0)
            obj = MsgSendObject(obj, stringSel);

        if (obj == 0)
            return string.Empty;

        nint utf8Ptr = MsgSendObject(obj, Sel("UTF8String\0"u8));
        return utf8Ptr != 0 ? Marshal.PtrToStringUTF8(utf8Ptr) ?? string.Empty : string.Empty;
    }

    private static CocoaRect SendRect(nint receiver, nint selector)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            return MsgSendRect(receiver, selector);

        MsgSendStretRect(out CocoaRect result, receiver, selector);
        return result;
    }

    private static CocoaRect SendConvertRectToView(nint receiver, nint selector, CocoaRect rect, nint view)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            return MsgSendRectRectObject(receiver, selector, rect, view);

        MsgSendStretRectRectObject(out CocoaRect result, receiver, selector, rect, view);
        return result;
    }

    private static CocoaRect SendConvertRectToScreen(nint receiver, nint selector, CocoaRect rect)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            return MsgSendRectRect(receiver, selector, rect);

        MsgSendStretRectRect(out CocoaRect result, receiver, selector, rect);
        return result;
    }

    private static nint GetClass(ReadOnlySpan<byte> name)
    {
        fixed (byte* p = name)
            return ObjcGetClass(p);
    }

    private static nint Sel(ReadOnlySpan<byte> name)
    {
        fixed (byte* p = name)
            return SelRegisterName(p);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CocoaRange(nuint location, nuint length)
    {
        public readonly nuint Location = location;
        public readonly nuint Length = length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CocoaRect(double x, double y, double width, double height)
    {
        public readonly double X = x;
        public readonly double Y = y;
        public readonly double Width = width;
        public readonly double Height = height;
    }

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int pthread_main_np();

    [LibraryImport(ObjC, EntryPoint = "objc_getClass")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint ObjcGetClass(byte* name);

    [LibraryImport(ObjC, EntryPoint = "sel_registerName")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SelRegisterName(byte* name);

    [LibraryImport(ObjC, EntryPoint = "object_getClass")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint ObjectGetClass(nint instance);

    [LibraryImport(ObjC, EntryPoint = "class_getInstanceMethod")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint ClassGetInstanceMethod(nint cls, nint selector);

    [LibraryImport(ObjC, EntryPoint = "method_setImplementation")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MethodSetImplementation(nint method, nint imp);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MsgSendObject(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MsgSendObjectObject(nint receiver, nint selector, nint arg);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MsgSendVoid(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MsgSendVoidObject(nint receiver, nint selector, nint arg);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte MsgSendByte(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte MsgSendByteObject(nint receiver, nint selector, nint arg);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial CocoaRect MsgSendRect(nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MsgSendStretRect(out CocoaRect result, nint receiver, nint selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial CocoaRect MsgSendRectRect(nint receiver, nint selector, CocoaRect rect);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MsgSendStretRectRect(out CocoaRect result, nint receiver, nint selector, CocoaRect rect);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial CocoaRect MsgSendRectRectObject(nint receiver, nint selector, CocoaRect rect, nint view);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend_stret")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MsgSendStretRectRectObject(
        out CocoaRect result, nint receiver, nint selector, CocoaRect rect, nint view);
}
