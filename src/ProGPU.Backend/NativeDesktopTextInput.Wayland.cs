using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace ProGPU.Backend;

/// <summary>
/// Built-in Linux Wayland <c>zwp_text_input_v3</c> desktop IME client using <c>libwayland-client.so.0</c>.
/// </summary>
internal sealed unsafe partial class WaylandDesktopTextInputSession : INativeDesktopTextInputSession
{
    private const string WaylandClient = "libwayland-client.so.0";
    private const uint WlDisplayGetRegistryOpcode = 1;
    private const uint WlRegistryBindOpcode = 0;
    private const uint ManagerDestroyOpcode = 0;
    private const uint ManagerGetTextInputOpcode = 1;
    private const uint TextInputDestroyOpcode = 0;
    private const uint TextInputEnableOpcode = 1;
    private const uint TextInputDisableOpcode = 2;
    private const uint TextInputSetContentTypeOpcode = 5;
    private const uint TextInputSetCursorRectangleOpcode = 6;
    private const uint TextInputCommitOpcode = 7;
    private const uint ContentHintNone = 0;
    private const uint ContentHintSensitiveData = 0x10;
    private const uint ContentHintMultiline = 0x200;
    private const uint ContentPurposeNormal = 0;
    private const uint ContentPurposePassword = 11;

    private static readonly object s_protocolLock = new();
    private static WlInterface* s_registryInterface;
    private static WlInterface* s_seatInterface;
    private static WlInterface* s_surfaceInterface;
    private static WlInterface* s_managerInterface;
    private static WlInterface* s_textInputInterface;
    private static WlRegistryListener* s_registryListener;
    private static WlTextInputV3Listener* s_textInputListener;
    private static bool s_protocolReady;

    private readonly nint _display;
    private readonly nint _surface;
    private readonly NativeDesktopTextInputCompositionState _state = new();
    private GCHandle _selfHandle;
    private nint _registry;
    private nint _seat;
    private nint _manager;
    private nint _textInput;
    private bool _surfaceEntered;
    private bool _enabledOnCompositor;
    private bool _hasPendingPreedit;
    private string _pendingPreeditText = string.Empty;
    private int _pendingPreeditCaret = -1;
    private string? _pendingCommitText;
    private bool _disposed;

    private WaylandDesktopTextInputSession(nint display, nint surface)
    {
        _display = display;
        _surface = surface;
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

    internal static WaylandDesktopTextInputSession? TryAttach(nint display, nint surface)
    {
        if (!OperatingSystem.IsLinux() || display == 0 || surface == 0)
            return null;

        try
        {
            if (!EnsureProtocolMetadata())
                return null;

            var session = new WaylandDesktopTextInputSession(display, surface);
            session._selfHandle = GCHandle.Alloc(session);

            WlArgument* getRegArgs = stackalloc WlArgument[1];
            getRegArgs[0] = default;
            session._registry = ProxyMarshalArrayFlags(
                display, WlDisplayGetRegistryOpcode, s_registryInterface, 1, 0, getRegArgs);
            if (session._registry == 0)
            {
                session.Dispose();
                return null;
            }

            if (ProxyAddListener(session._registry, s_registryListener, GCHandle.ToIntPtr(session._selfHandle)) != 0 ||
                DisplayRoundtrip(display) < 0 ||
                session._seat == 0 ||
                session._manager == 0)
            {
                session.Dispose();
                return null;
            }

            WlArgument* getInputArgs = stackalloc WlArgument[2];
            getInputArgs[0] = default;
            getInputArgs[1].Object = session._seat;
            session._textInput = ProxyMarshalArrayFlags(
                session._manager, ManagerGetTextInputOpcode, s_textInputInterface, 1, 0, getInputArgs);
            if (session._textInput == 0 ||
                ProxyAddListener(session._textInput, s_textInputListener, GCHandle.ToIntPtr(session._selfHandle)) != 0)
            {
                session.Dispose();
                return null;
            }

            _ = DisplayRoundtrip(display);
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
        {
            SendDisableAndCommit();
            return;
        }

        SendEnableAndState();
    }

    public void NotifyFocusLeave()
    {
        if (_disposed)
            return;

        _state.LeaveFocus();
        SendDisableAndCommit();
    }

    public void UpdateState(in NativeTextInputState state)
    {
        if (_disposed)
            return;

        if (!_state.UpdateState(state))
        {
            SendDisableAndCommit();
            return;
        }

        if (_surfaceEntered)
            SendEnableAndState();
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
        _state.Dispose();
        try
        {
            if (_textInput != 0)
            {
                SendDisableAndCommit();
                ProxyMarshalArrayFlags(_textInput, TextInputDestroyOpcode, null, 1, 1, null);
                _textInput = 0;
            }
            if (_manager != 0)
            {
                ProxyMarshalArrayFlags(_manager, ManagerDestroyOpcode, null, 1, 1, null);
                _manager = 0;
            }
            if (_seat != 0)
            {
                ProxyDestroy(_seat);
                _seat = 0;
            }
            if (_registry != 0)
            {
                ProxyDestroy(_registry);
                _registry = 0;
            }
            if (_display != 0)
                _ = DisplayFlush(_display);
        }
        catch
        {
        }
        if (_selfHandle.IsAllocated)
            _selfHandle.Free();
    }

    private void SendEnableAndState()
    {
        if (_textInput == 0 || !_surfaceEntered || !_state.IsFocused || _state.IsPassword)
            return;

        if (!_enabledOnCompositor)
        {
            ProxyMarshalArrayFlags(_textInput, TextInputEnableOpcode, null, 1, 0, null);
            _enabledOnCompositor = true;
        }

        NativeTextInputState current = _state.CurrentState;
        uint hint = current.IsMultiline ? ContentHintMultiline : ContentHintNone;
        uint purpose = current.IsPassword ? ContentPurposePassword : ContentPurposeNormal;
        if (current.IsPassword)
            hint |= ContentHintSensitiveData;

        WlArgument* contentArgs = stackalloc WlArgument[2];
        contentArgs[0].UInt = hint;
        contentArgs[1].UInt = purpose;
        ProxyMarshalArrayFlags(_textInput, TextInputSetContentTypeOpcode, null, 1, 0, contentArgs);

        NativeTextInputState anchor = _state.EffectiveAnchor;
        WlArgument* rectArgs = stackalloc WlArgument[4];
        rectArgs[0].Int = (int)Math.Floor(anchor.CaretX);
        rectArgs[1].Int = (int)Math.Floor(anchor.CaretY);
        rectArgs[2].Int = Math.Max(1, (int)Math.Ceiling(anchor.CaretWidth));
        rectArgs[3].Int = Math.Max(1, (int)Math.Ceiling(anchor.CaretHeight));
        ProxyMarshalArrayFlags(_textInput, TextInputSetCursorRectangleOpcode, null, 1, 0, rectArgs);

        ProxyMarshalArrayFlags(_textInput, TextInputCommitOpcode, null, 1, 0, null);
        _ = DisplayFlush(_display);
    }

    private void SendDisableAndCommit()
    {
        if (_textInput == 0 || !_enabledOnCompositor)
            return;

        _enabledOnCompositor = false;
        ProxyMarshalArrayFlags(_textInput, TextInputDisableOpcode, null, 1, 0, null);
        ProxyMarshalArrayFlags(_textInput, TextInputCommitOpcode, null, 1, 0, null);
        _ = DisplayFlush(_display);
    }

    private static bool EnsureProtocolMetadata()
    {
        lock (s_protocolLock)
        {
            if (s_protocolReady)
                return true;

            if (!NativeLibrary.TryLoad(WaylandClient, out nint lib))
                return false;

            if (!NativeLibrary.TryGetExport(lib, "wl_registry_interface", out nint regSym) ||
                !NativeLibrary.TryGetExport(lib, "wl_seat_interface", out nint seatSym) ||
                !NativeLibrary.TryGetExport(lib, "wl_surface_interface", out nint surfSym))
            {
                return false;
            }

            s_registryInterface = (WlInterface*)regSym;
            s_seatInterface = (WlInterface*)seatSym;
            s_surfaceInterface = (WlInterface*)surfSym;

            // Construct static wl_interface tables for zwp_text_input_manager_v3 and zwp_text_input_v3.
            s_managerInterface = (WlInterface*)NativeMemory.AllocZeroed((nuint)sizeof(WlInterface));
            s_textInputInterface = (WlInterface*)NativeMemory.AllocZeroed((nuint)sizeof(WlInterface));

            nint getTextInputTypes = AllocTypes(s_textInputInterface, s_seatInterface);
            WlMessage* managerReqs = AllocMessages(
                ("destroy", "", 0),
                ("get_text_input", "no", getTextInputTypes));

            s_managerInterface->Name = AllocUtf8("zwp_text_input_manager_v3");
            s_managerInterface->Version = 1;
            s_managerInterface->MethodCount = 2;
            s_managerInterface->Methods = managerReqs;

            nint surfaceOnlyTypes = AllocTypes(s_surfaceInterface);
            nint null4Types = AllocTypes(null, null, null, null);
            WlMessage* textInputReqs = AllocMessages(
                ("destroy", "", 0),
                ("enable", "", 0),
                ("disable", "", 0),
                ("set_surrounding_text", "sii", null4Types),
                ("set_text_change_cause", "u", null4Types),
                ("set_content_type", "uu", null4Types),
                ("set_cursor_rectangle", "iiii", null4Types),
                ("commit", "", 0));
            WlMessage* textInputEvents = AllocMessages(
                ("enter", "o", surfaceOnlyTypes),
                ("leave", "o", surfaceOnlyTypes),
                ("preedit_string", "?sii", null4Types),
                ("commit_string", "?s", null4Types),
                ("delete_surrounding_text", "uu", null4Types),
                ("done", "u", null4Types));

            s_textInputInterface->Name = AllocUtf8("zwp_text_input_v3");
            s_textInputInterface->Version = 1;
            s_textInputInterface->MethodCount = 8;
            s_textInputInterface->Methods = textInputReqs;
            s_textInputInterface->EventCount = 6;
            s_textInputInterface->Events = textInputEvents;

            s_registryListener = (WlRegistryListener*)NativeMemory.AllocZeroed((nuint)sizeof(WlRegistryListener));
            s_registryListener->Global = &OnRegistryGlobal;
            s_registryListener->GlobalRemove = &OnRegistryGlobalRemove;

            s_textInputListener = (WlTextInputV3Listener*)NativeMemory.AllocZeroed((nuint)sizeof(WlTextInputV3Listener));
            s_textInputListener->Enter = &OnTextInputEnter;
            s_textInputListener->Leave = &OnTextInputLeave;
            s_textInputListener->PreeditString = &OnTextInputPreeditString;
            s_textInputListener->CommitString = &OnTextInputCommitString;
            s_textInputListener->DeleteSurroundingText = &OnTextInputDeleteSurroundingText;
            s_textInputListener->Done = &OnTextInputDone;

            s_protocolReady = true;
            return true;
        }
    }

    private static byte* AllocUtf8(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        byte* ptr = (byte*)NativeMemory.Alloc((nuint)(bytes.Length + 1));
        fixed (byte* src = bytes)
            Buffer.MemoryCopy(src, ptr, bytes.Length + 1, bytes.Length);
        ptr[bytes.Length] = 0;
        return ptr;
    }

    private static nint AllocTypes(params nint[] values)
    {
        WlInterface** table = (WlInterface**)NativeMemory.AllocZeroed((nuint)(values.Length * sizeof(nint)));
        for (int i = 0; i < values.Length; i++)
            table[i] = (WlInterface*)values[i];
        return (nint)table;
    }

    private static nint AllocTypes(WlInterface* a, WlInterface* b = null, WlInterface* c = null, WlInterface* d = null) =>
        AllocTypes((nint)a, (nint)b, (nint)c, (nint)d);

    private static WlMessage* AllocMessages(params (string Name, string Signature, nint Types)[] specs)
    {
        WlMessage* arr = (WlMessage*)NativeMemory.AllocZeroed((nuint)(specs.Length * sizeof(WlMessage)));
        for (int i = 0; i < specs.Length; i++)
        {
            arr[i].Name = AllocUtf8(specs[i].Name);
            arr[i].Signature = AllocUtf8(specs[i].Signature);
            arr[i].Types = (WlInterface**)specs[i].Types;
        }
        return arr;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnRegistryGlobal(nint data, nint registry, uint name, byte* ifaceName, uint version)
    {
        try
        {
            if (data == 0 || ifaceName == null ||
                GCHandle.FromIntPtr(data).Target is not WaylandDesktopTextInputSession session || session._disposed)
            {
                return;
            }

            string? iface = Marshal.PtrToStringUTF8((nint)ifaceName);
            if (iface == "wl_seat" && session._seat == 0)
            {
                session._seat = BindGlobal(registry, name, ifaceName, s_seatInterface, 1);
            }
            else if (iface == "zwp_text_input_manager_v3" && session._manager == 0)
            {
                session._manager = BindGlobal(registry, name, ifaceName, s_managerInterface, 1);
            }
        }
        catch
        {
        }
    }

    private static nint BindGlobal(nint registry, uint name, byte* ifaceName, WlInterface* iface, uint version)
    {
        WlArgument* args = stackalloc WlArgument[4];
        args[0].UInt = name;
        args[1].String = ifaceName;
        args[2].UInt = version;
        args[3] = default;
        return ProxyMarshalArrayFlags(registry, WlRegistryBindOpcode, iface, version, 0, args);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnRegistryGlobalRemove(nint data, nint registry, uint name)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTextInputEnter(nint data, nint textInput, nint surface)
    {
        try
        {
            if (data == 0 || GCHandle.FromIntPtr(data).Target is not WaylandDesktopTextInputSession session || session._disposed)
                return;

            session._surfaceEntered = surface == session._surface;
            if (session._surfaceEntered && session._state.IsFocused && !session._state.IsPassword)
                session.SendEnableAndState();
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTextInputLeave(nint data, nint textInput, nint surface)
    {
        try
        {
            if (data == 0 || GCHandle.FromIntPtr(data).Target is not WaylandDesktopTextInputSession session || session._disposed)
                return;

            if (surface == session._surface)
            {
                session._surfaceEntered = false;
                session._enabledOnCompositor = false;
                session._state.CancelComposition();
            }
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTextInputPreeditString(nint data, nint textInput, byte* textPtr, int cursorBegin, int cursorEnd)
    {
        try
        {
            if (data == 0 || GCHandle.FromIntPtr(data).Target is not WaylandDesktopTextInputSession session || session._disposed)
                return;

            session._hasPendingPreedit = true;
            if (textPtr == null)
            {
                session._pendingPreeditText = string.Empty;
                session._pendingPreeditCaret = -1;
                return;
            }

            ReadOnlySpan<byte> utf8 = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(textPtr);
            session._pendingPreeditText = Encoding.UTF8.GetString(utf8);
            int byteOffset = cursorEnd >= 0 ? cursorEnd : cursorBegin;
            session._pendingPreeditCaret = NativeDesktopTextInputCompositionState.Utf8ByteOffsetToUtf16Index(utf8, byteOffset);
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTextInputCommitString(nint data, nint textInput, byte* textPtr)
    {
        try
        {
            if (data == 0 || GCHandle.FromIntPtr(data).Target is not WaylandDesktopTextInputSession session || session._disposed)
                return;

            session._pendingCommitText = textPtr != null ? Marshal.PtrToStringUTF8((nint)textPtr) : null;
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTextInputDeleteSurroundingText(nint data, nint textInput, uint beforeLength, uint afterLength)
    {
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTextInputDone(nint data, nint textInput, uint serial)
    {
        try
        {
            if (data == 0 || GCHandle.FromIntPtr(data).Target is not WaylandDesktopTextInputSession session || session._disposed)
                return;

            string? commit = session._pendingCommitText;
            bool hasPreedit = session._hasPendingPreedit;
            string preeditText = session._pendingPreeditText;
            int preeditCaret = session._pendingPreeditCaret;

            session._pendingCommitText = null;
            session._hasPendingPreedit = false;
            session._pendingPreeditText = string.Empty;
            session._pendingPreeditCaret = -1;

            if (commit is not null)
                session._state.CommitText(commit);

            if (hasPreedit)
                session._state.UpdateComposition(preeditText, preeditCaret);
            else if (commit is null && session._state.IsComposing)
                session._state.CancelComposition();
        }
        catch
        {
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlMessage
    {
        public byte* Name;
        public byte* Signature;
        public WlInterface** Types;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlInterface
    {
        public byte* Name;
        public int Version;
        public int MethodCount;
        public WlMessage* Methods;
        public int EventCount;
        public WlMessage* Events;
    }

    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct WlArgument
    {
        [FieldOffset(0)] public int Int;
        [FieldOffset(0)] public uint UInt;
        [FieldOffset(0)] public byte* String;
        [FieldOffset(0)] public nint Object;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlRegistryListener
    {
        public delegate* unmanaged[Cdecl]<nint, nint, uint, byte*, uint, void> Global;
        public delegate* unmanaged[Cdecl]<nint, nint, uint, void> GlobalRemove;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WlTextInputV3Listener
    {
        public delegate* unmanaged[Cdecl]<nint, nint, nint, void> Enter;
        public delegate* unmanaged[Cdecl]<nint, nint, nint, void> Leave;
        public delegate* unmanaged[Cdecl]<nint, nint, byte*, int, int, void> PreeditString;
        public delegate* unmanaged[Cdecl]<nint, nint, byte*, void> CommitString;
        public delegate* unmanaged[Cdecl]<nint, nint, uint, uint, void> DeleteSurroundingText;
        public delegate* unmanaged[Cdecl]<nint, nint, uint, void> Done;
    }

    [LibraryImport(WaylandClient, EntryPoint = "wl_display_roundtrip")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DisplayRoundtrip(nint display);

    [LibraryImport(WaylandClient, EntryPoint = "wl_display_flush")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DisplayFlush(nint display);

    [LibraryImport(WaylandClient, EntryPoint = "wl_proxy_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void ProxyDestroy(nint proxy);

    [LibraryImport(WaylandClient, EntryPoint = "wl_proxy_add_listener")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ProxyAddListener(nint proxy, void* listener, nint data);

    [LibraryImport(WaylandClient, EntryPoint = "wl_proxy_marshal_array_flags")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint ProxyMarshalArrayFlags(
        nint proxy, uint opcode, WlInterface* iface, uint version, uint flags, WlArgument* args);
}
