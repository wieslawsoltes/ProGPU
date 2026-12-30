using System.Runtime.CompilerServices;
using FerroUI.Host.Interop;
using ProGPU.Windowing.Abstractions;

namespace ProGPU.Windowing.FerroUI;

/// <summary>
/// High-performance mapper converting native 96-byte <c>'FHE1'</c> <see cref="FerroHostEventRecord"/> entries
/// into platform-neutral <see cref="ProGpuInputEvent"/> structs.
/// </summary>
public static class FerroEventMapper
{
    public static ProGpuInputEvent MapEvent(in FerroHostEventRecord record)
    {
        switch (record.Kind)
        {
            case FerroHostEventKind.Resized:
                FerroEventReader.UnpackResized(
                    in record,
                    out float logicalW,
                    out float logicalH,
                    out int physW,
                    out int physH,
                    out uint resizeReason);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.Resized,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    Width = logicalW,
                    Height = logicalH,
                    PhysicalWidth = physW,
                    PhysicalHeight = physH,
                    Reason = resizeReason,
                };

            case FerroHostEventKind.Moved:
                FerroEventReader.UnpackMoved(in record, out int posX, out int posY);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.Moved,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = posX,
                    Y = posY,
                };

            case FerroHostEventKind.ScaleFactorChanged:
                FerroEventReader.UnpackScaleFactorChanged(
                    in record,
                    out double scale,
                    out float newW,
                    out float newH);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.ScaleFactorChanged,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    ScaleFactor = scale,
                    Width = newW,
                    Height = newH,
                };

            case FerroHostEventKind.Focused:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.Focused,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    Focused = FerroEventReader.UnpackFocused(in record),
                };

            case FerroHostEventKind.CloseRequested:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.CloseRequested,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    Reason = record.Flags,
                };

            case FerroHostEventKind.RedrawRequested:
                FerroEventReader.UnpackRedrawRect(
                    in record,
                    out float rx,
                    out float ry,
                    out float rw,
                    out float rh);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.RedrawRequested,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = rx,
                    Y = ry,
                    Width = rw,
                    Height = rh,
                };

            case FerroHostEventKind.WindowStateChanged:
                FerroEventReader.UnpackWindowStateChanged(in record, out FerroHostWindowState state, out bool occluded);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.WindowStateChanged,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    WindowState = FerroSurfaceHandleMapper.FromHostWindowState(state),
                    Occluded = occluded,
                };

            case FerroHostEventKind.Key:
                FerroEventReader.UnpackKey(
                    in record,
                    out bool keyPressed,
                    out uint keyModifiers,
                    out int rawKey,
                    out int physicalKey,
                    out ulong deviceId);
                return new ProGpuInputEvent
                {
                    Kind = keyPressed ? ProGpuEventKind.KeyDown : ProGpuEventKind.KeyUp,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    Key = MapKey(rawKey),
                    RawKeyCode = rawKey,
                    PhysicalKeyCode = physicalKey,
                    Modifiers = MapModifiers(keyModifiers),
                    DeviceId = deviceId,
                };

            case FerroHostEventKind.TextInput:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.TextInput,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    Text = FerroEventReader.DecodeInlineString(in record),
                };

            case FerroHostEventKind.PointerMoved:
                FerroEventReader.UnpackPointerMoved(
                    in record,
                    out float pmx,
                    out float pmy,
                    out uint pmMods,
                    out ulong pmId,
                    out int devKind);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.PointerMoved,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = pmx,
                    Y = pmy,
                    Modifiers = MapModifiers(pmMods),
                    PointerId = pmId,
                    PointerDeviceKind = MapPointerDeviceKind(devKind),
                };

            case FerroHostEventKind.PointerButton:
                FerroEventReader.UnpackPointerButton(
                    in record,
                    out float pbx,
                    out float pby,
                    out bool btnPressed,
                    out uint pbMods,
                    out int btnCode,
                    out ulong pbId);
                return new ProGpuInputEvent
                {
                    Kind = btnPressed ? ProGpuEventKind.PointerPressed : ProGpuEventKind.PointerReleased,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = pbx,
                    Y = pby,
                    Modifiers = MapModifiers(pbMods),
                    MouseButton = MapMouseButton(btnCode),
                    PointerId = pbId,
                };

            case FerroHostEventKind.PointerWheel:
                FerroEventReader.UnpackPointerWheel(
                    in record,
                    out float pwx,
                    out float pwy,
                    out float dx,
                    out float dy,
                    out uint pwMods,
                    out ulong pwId);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.PointerWheel,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = pwx,
                    Y = pwy,
                    DeltaX = dx,
                    DeltaY = dy,
                    Modifiers = MapModifiers(pwMods),
                    PointerId = pwId,
                };

            case FerroHostEventKind.PointerEntered:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.PointerEntered,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = record.F32_0,
                    Y = record.F32_1,
                    Modifiers = MapModifiers(record.Flags),
                    PointerId = record.U64_0,
                };

            case FerroHostEventKind.PointerLeft:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.PointerLeft,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = record.F32_0,
                    Y = record.F32_1,
                    Modifiers = MapModifiers(record.Flags),
                    PointerId = record.U64_0,
                };

            case FerroHostEventKind.Ime:
                FerroEventReader.UnpackIme(in record, out FerroHostImeKind imeKind, out int cStart, out int cEnd);
                return new ProGpuInputEvent
                {
                    Kind = imeKind switch
                    {
                        FerroHostImeKind.Enabled => ProGpuEventKind.ImeEnabled,
                        FerroHostImeKind.Preedit => ProGpuEventKind.ImePreedit,
                        FerroHostImeKind.Commit => ProGpuEventKind.ImeCommit,
                        _ => ProGpuEventKind.ImeDisabled,
                    },
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    ImeCursorStart = cStart,
                    ImeCursorEnd = cEnd,
                    Text = record.TextLen > 0u ? FerroEventReader.DecodeInlineString(in record) : null,
                };

            case FerroHostEventKind.UserEvent:
                FerroEventReader.UnpackUserEvent(in record, out ulong tag, out ulong payload);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.UserEvent,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    UserTag = tag,
                    UserPayload = payload,
                };

            case FerroHostEventKind.Destroyed:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.Destroyed,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                };

            case FerroHostEventKind.Resumed:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.Resumed,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                };

            case FerroHostEventKind.Exiting:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.Exiting,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                };

            case FerroHostEventKind.PointerCancel:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.PointerCancel,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = record.F32_0,
                    Y = record.F32_1,
                    Modifiers = MapModifiers(record.Flags),
                    PointerId = record.U64_0,
                };

            case FerroHostEventKind.Touch:
                FerroEventReader.UnpackTouch(
                    in record,
                    out float tx,
                    out float ty,
                    out float pressure,
                    out uint touchPhase,
                    out uint touchMods,
                    out ulong touchId);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.Touch,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = tx,
                    Y = ty,
                    Pressure = pressure,
                    TouchPhase = touchPhase,
                    Modifiers = MapModifiers(touchMods),
                    PointerId = touchId,
                    PointerDeviceKind = ProGpuPointerDeviceKind.Touch,
                };

            case FerroHostEventKind.PinchGesture:
                FerroEventReader.UnpackPinchGesture(
                    in record,
                    out float gx,
                    out float gy,
                    out float gdx,
                    out float gdy,
                    out int gkind,
                    out uint gmods);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.PinchGesture,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = gx,
                    Y = gy,
                    DeltaX = gdx,
                    DeltaY = gdy,
                    Reason = unchecked((uint)gkind),
                    Modifiers = MapModifiers(gmods),
                };

            case FerroHostEventKind.Suspended:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.Suspended,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                };

            case FerroHostEventKind.MemoryWarning:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.MemoryWarning,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                };

            case FerroHostEventKind.ThemeChanged:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.ThemeChanged,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    ThemeIsDark = FerroEventReader.UnpackThemeIsDark(in record),
                };

            case FerroHostEventKind.InsetsChanged:
                FerroEventReader.UnpackInsetsChanged(in record, out float il, out float it, out float ir, out float ib, out bool edge);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.InsetsChanged,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    InsetLeft = il,
                    InsetTop = it,
                    InsetRight = ir,
                    InsetBottom = ib,
                    Reason = edge ? 1u : 0u,
                };

            case FerroHostEventKind.InputPaneChanged:
                FerroEventReader.UnpackInputPaneChanged(in record, out bool paneOpen, out float px, out float py, out float pw, out float ph);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.InputPaneChanged,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    X = px,
                    Y = py,
                    Width = pw,
                    Height = ph,
                    Occluded = paneOpen,
                };

            case FerroHostEventKind.BackRequested:
                FerroEventReader.UnpackBackRequested(in record, out uint bPhase, out float bProg, out float bx, out float by, out int bEdge);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.BackRequested,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    BackPhase = bPhase,
                    BackProgress = bProg,
                    X = bx,
                    Y = by,
                    Reason = unchecked((uint)bEdge),
                };

            case FerroHostEventKind.AsyncResult:
                FerroEventReader.UnpackAsyncResult(in record, out ulong reqId, out int statusCode, out int byteLen);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.AsyncResult,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    AsyncRequestId = reqId,
                    AsyncStatus = statusCode,
                    AsyncByteLength = byteLen,
                };

            case FerroHostEventKind.DragDrop:
                FerroEventReader.UnpackDragDrop(in record, out uint ddKind, out uint ddEffects, out float ddx, out float ddy, out uint ddMods);
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.DragDrop,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                    DragDropKind = ddKind,
                    DragDropEffects = ddEffects,
                    X = ddx,
                    Y = ddy,
                    Modifiers = MapModifiers(ddMods),
                    Text = record.TextLen > 0u ? FerroEventReader.DecodeInlineString(in record) : null,
                };

            default:
                return new ProGpuInputEvent
                {
                    Kind = ProGpuEventKind.None,
                    WindowId = record.Window,
                    TimestampMs = record.TimestampMs,
                };
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ProGpuModifiers MapModifiers(uint rawModifiers)
    {
        // FerroUI C-ABI modifier bits: 1=Alt, 2=Control, 4=Shift, 8=Super/Meta, 16=CapsLock, 32=NumLock.
        // ProGpuModifiers bits:        1=Shift, 2=Control, 4=Alt, 8=Super,      16=CapsLock, 32=NumLock.
        ProGpuModifiers result = ProGpuModifiers.None;
        if ((rawModifiers & 1u) != 0u) result |= ProGpuModifiers.Alt;
        if ((rawModifiers & 2u) != 0u) result |= ProGpuModifiers.Control;
        if ((rawModifiers & 4u) != 0u) result |= ProGpuModifiers.Shift;
        if ((rawModifiers & 8u) != 0u) result |= ProGpuModifiers.Super;
        if ((rawModifiers & 16u) != 0u) result |= ProGpuModifiers.CapsLock;
        if ((rawModifiers & 32u) != 0u) result |= ProGpuModifiers.NumLock;
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ProGpuMouseButton MapMouseButton(int rawButton) => rawButton switch
    {
        0 => ProGpuMouseButton.Left,
        1 => ProGpuMouseButton.Right,
        2 => ProGpuMouseButton.Middle,
        3 => ProGpuMouseButton.XButton1,
        4 => ProGpuMouseButton.XButton2,
        _ => ProGpuMouseButton.Other,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ProGpuPointerDeviceKind MapPointerDeviceKind(int rawDeviceKind) => rawDeviceKind switch
    {
        // FerroUI C-ABI InputDeviceKind: 0=Mouse, 1=Keyboard, 2=Touch, 3=Pen, 4=DragDrop.
        0 => ProGpuPointerDeviceKind.Mouse,
        2 => ProGpuPointerDeviceKind.Touch,
        3 => ProGpuPointerDeviceKind.Pen,
        _ => ProGpuPointerDeviceKind.Unknown,
    };

    public static ProGpuKey MapKey(int rawKey)
    {
        // Exact mapping from FerroUI Key enum ordinals (0..172) to ProGpuKey (GLFW-compatible codes).
        if (rawKey >= 34 && rawKey <= 43) return (ProGpuKey)((int)ProGpuKey.D0 + (rawKey - 34));
        if (rawKey >= 44 && rawKey <= 69) return (ProGpuKey)((int)ProGpuKey.A + (rawKey - 44));
        if (rawKey >= 90 && rawKey <= 101) return (ProGpuKey)((int)ProGpuKey.F1 + (rawKey - 90));

        return rawKey switch
        {
            2 => ProGpuKey.Backspace,
            3 => ProGpuKey.Tab,
            6 => ProGpuKey.Enter,
            7 => ProGpuKey.Pause,
            8 => ProGpuKey.CapsLock,
            13 => ProGpuKey.Escape,
            18 => ProGpuKey.Space,
            19 => ProGpuKey.PageUp,
            20 => ProGpuKey.PageDown,
            21 => ProGpuKey.End,
            22 => ProGpuKey.Home,
            23 => ProGpuKey.Left,
            24 => ProGpuKey.Up,
            25 => ProGpuKey.Right,
            26 => ProGpuKey.Down,
            28 or 30 => ProGpuKey.PrintScreen,
            31 => ProGpuKey.Insert,
            32 => ProGpuKey.Delete,
            70 => ProGpuKey.SuperLeft,
            71 => ProGpuKey.SuperRight,
            72 => ProGpuKey.Menu,
            74 => ProGpuKey.D0,
            75 => ProGpuKey.D1,
            76 => ProGpuKey.D2,
            77 => ProGpuKey.D3,
            78 => ProGpuKey.D4,
            79 => ProGpuKey.D5,
            80 => ProGpuKey.D6,
            81 => ProGpuKey.D7,
            82 => ProGpuKey.D8,
            83 => ProGpuKey.D9,
            114 => ProGpuKey.NumLock,
            115 => ProGpuKey.ScrollLock,
            116 => ProGpuKey.ShiftLeft,
            117 => ProGpuKey.ShiftRight,
            118 => ProGpuKey.ControlLeft,
            119 => ProGpuKey.ControlRight,
            120 => ProGpuKey.AltLeft,
            121 => ProGpuKey.AltRight,
            140 => ProGpuKey.Semicolon,
            141 => ProGpuKey.Equal,
            142 => ProGpuKey.Comma,
            143 => ProGpuKey.Minus,
            144 => ProGpuKey.Period,
            145 => ProGpuKey.Slash,
            146 => ProGpuKey.GraveAccent,
            149 => ProGpuKey.LeftBracket,
            150 => ProGpuKey.Backslash,
            151 => ProGpuKey.RightBracket,
            152 => ProGpuKey.Apostrophe,
            154 => ProGpuKey.Backslash,
            _ => ProGpuKey.Unknown,
        };
    }
}
