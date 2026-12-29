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
        => (ProGpuModifiers)(rawModifiers & 0x3Fu);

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
        0 => ProGpuPointerDeviceKind.Mouse,
        1 => ProGpuPointerDeviceKind.Touch,
        2 => ProGpuPointerDeviceKind.Pen,
        _ => ProGpuPointerDeviceKind.Unknown,
    };

    public static ProGpuKey MapKey(int rawKey)
    {
        var candidate = (ProGpuKey)rawKey;
        if (Enum.IsDefined(candidate))
        {
            return candidate;
        }
        return ProGpuKey.Unknown;
    }
}
