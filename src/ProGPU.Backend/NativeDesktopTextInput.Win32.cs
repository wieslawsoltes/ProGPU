using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend;

/// <summary>
/// Built-in Windows IMM32 desktop IME bridge using a composable ComCtl32 window subclass on the HWND.
/// </summary>
internal sealed unsafe partial class Win32DesktopTextInputSession : INativeDesktopTextInputSession
{
    private const nuint SubclassId = 0x5047494Du; // 'PGIM'
    private const uint WmNcDestroy = 0x0082;
    private const uint WmImeStartComposition = 0x010D;
    private const uint WmImeEndComposition = 0x010E;
    private const uint WmImeComposition = 0x010F;
    private const uint WmImeSetContext = 0x0281;
    private static readonly nint IscShowUiCompositionWindow = unchecked((nint)0x80000000L);
    private const uint GcsCompStr = 0x0008;
    private const uint GcsCursorPos = 0x0080;
    private const uint GcsResultStr = 0x0800;
    private const uint CfsPoint = 0x0002;
    private const uint CfsExclude = 0x0080;
    private const uint NiCompositionStr = 0x0015;
    private const uint CpsCancel = 0x0004;
    private const uint IaceDefault = 0x0010;

    private readonly nint _hwnd;
    private readonly NativeDesktopTextInputCompositionState _state = new();
    private GCHandle _selfHandle;
    private bool _subclassed;
    private bool _imeDisabledForPassword;
    private bool _disposed;

    private Win32DesktopTextInputSession(nint hwnd)
    {
        _hwnd = hwnd;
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

    internal static Win32DesktopTextInputSession? TryAttach(nint hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0)
            return null;

        var session = new Win32DesktopTextInputSession(hwnd);
        GCHandle handle = GCHandle.Alloc(session);
        try
        {
            if (SetWindowSubclass(hwnd, &SubclassProcedure, SubclassId, GCHandle.ToIntPtr(handle)) == 0)
            {
                handle.Free();
                return null;
            }
            session._selfHandle = handle;
            session._subclassed = true;
            return session;
        }
        catch
        {
            if (handle.IsAllocated)
                handle.Free();
            return null;
        }
    }

    public void NotifyFocusEnter(in NativeTextInputState state)
    {
        if (_disposed)
            return;

        if (!_state.EnterFocus(state))
        {
            SetPasswordImeDisabled(disabled: state.IsPassword);
            CancelNativeComposition();
            return;
        }

        SetPasswordImeDisabled(disabled: false);
        ApplyNativeCaretWindow();
    }

    public void NotifyFocusLeave()
    {
        if (_disposed)
            return;

        bool wasComposing = _state.IsComposing;
        _state.LeaveFocus();
        if (wasComposing)
            CancelNativeComposition();
        SetPasswordImeDisabled(disabled: false);
    }

    public void UpdateState(in NativeTextInputState state)
    {
        if (_disposed)
            return;

        bool wasComposing = _state.IsComposing;
        if (!_state.UpdateState(state))
        {
            SetPasswordImeDisabled(disabled: state.IsPassword);
            if (wasComposing)
                CancelNativeComposition();
            return;
        }

        SetPasswordImeDisabled(disabled: false);
        ApplyNativeCaretWindow();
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
        if (wasComposing)
            CancelNativeComposition();
        SetPasswordImeDisabled(disabled: false);
        DetachSubclass();
    }

    private void DetachSubclass()
    {
        if (_subclassed)
        {
            _subclassed = false;
            try
            {
                _ = RemoveWindowSubclass(_hwnd, &SubclassProcedure, SubclassId);
            }
            catch
            {
            }
        }
        if (_selfHandle.IsAllocated)
            _selfHandle.Free();
    }

    private void SetPasswordImeDisabled(bool disabled)
    {
        if (_imeDisabledForPassword == disabled)
            return;

        _imeDisabledForPassword = disabled;
        try
        {
            _ = ImmAssociateContextEx(_hwnd, 0, disabled ? 0u : IaceDefault);
        }
        catch
        {
        }
    }

    private void CancelNativeComposition()
    {
        nint himc = 0;
        try
        {
            himc = ImmGetContext(_hwnd);
            if (himc != 0)
                _ = ImmNotifyIME(himc, NiCompositionStr, CpsCancel, 0);
        }
        catch
        {
        }
        finally
        {
            if (himc != 0)
                _ = ImmReleaseContext(_hwnd, himc);
        }
    }

    private void ApplyNativeCaretWindow()
    {
        if (!_state.IsFocused || _state.IsPassword)
            return;

        NativeTextInputState anchor = _state.EffectiveAnchor;
        int x = (int)Math.Floor(anchor.CaretX);
        int y = (int)Math.Floor(anchor.CaretY);
        int w = Math.Max(1, (int)Math.Ceiling(anchor.CaretWidth));
        int h = Math.Max(1, (int)Math.Ceiling(anchor.CaretHeight));

        nint himc = 0;
        try
        {
            himc = ImmGetContext(_hwnd);
            if (himc == 0)
                return;

            var compForm = new CompositionForm
            {
                Style = CfsPoint,
                CurrentPos = new Win32Point(x, y),
                Area = new Win32Rect(x, y, x + w, y + h),
            };
            _ = ImmSetCompositionWindow(himc, ref compForm);

            var candForm = new CandidateForm
            {
                Index = 0,
                Style = CfsExclude,
                CurrentPos = new Win32Point(x, y + h),
                Area = new Win32Rect(x, y, x + w, y + h),
            };
            _ = ImmSetCandidateWindow(himc, ref candForm);
        }
        catch
        {
        }
        finally
        {
            if (himc != 0)
                _ = ImmReleaseContext(_hwnd, himc);
        }
    }

    private static string ReadCompositionString(nint himc, uint kind)
    {
        int bytes = ImmGetCompositionStringW(himc, kind, null, 0);
        if (bytes <= 0)
            return string.Empty;

        int charCount = bytes / sizeof(char);
        char[] buffer = new char[charCount];
        fixed (char* ptr = buffer)
        {
            int written = ImmGetCompositionStringW(himc, kind, ptr, bytes);
            if (written <= 0)
                return string.Empty;

            return new string(buffer, 0, Math.Min(charCount, written / sizeof(char)));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint SubclassProcedure(nint hwnd, uint message, nuint wParam, nint lParam, nuint subclassId, nint refData)
    {
        try
        {
            if (refData != 0 && GCHandle.FromIntPtr(refData).Target is Win32DesktopTextInputSession session &&
                !session._disposed)
            {
                switch (message)
                {
                    case WmNcDestroy:
                        session.DetachSubclass();
                        break;

                    case WmImeSetContext:
                        if (session._state.IsFocused && !session._state.IsPassword)
                            lParam &= ~IscShowUiCompositionWindow;
                        break;

                    case WmImeStartComposition:
                        if (session._state.IsFocused && !session._state.IsPassword)
                        {
                            session._state.BeginComposition();
                            session.ApplyNativeCaretWindow();
                            return 0;
                        }
                        break;

                    case WmImeComposition:
                        if (session._state.IsFocused && !session._state.IsPassword)
                        {
                            nint himc = ImmGetContext(hwnd);
                            if (himc != 0)
                            {
                                try
                                {
                                    uint flags = unchecked((uint)lParam);
                                    if (flags == 0)
                                    {
                                        session._state.CancelComposition();
                                    }
                                    else
                                    {
                                        if ((flags & GcsResultStr) != 0)
                                            session._state.CommitText(ReadCompositionString(himc, GcsResultStr));
                                        if ((flags & GcsCompStr) != 0)
                                        {
                                            string comp = ReadCompositionString(himc, GcsCompStr);
                                            int cursorRaw = ImmGetCompositionStringW(himc, GcsCursorPos, null, 0);
                                            int caret = cursorRaw >= 0 ? (cursorRaw & 0xFFFF) : comp.Length;
                                            session._state.UpdateComposition(comp, caret);
                                        }
                                    }
                                }
                                finally
                                {
                                    _ = ImmReleaseContext(hwnd, himc);
                                }
                            }
                            return 0;
                        }
                        break;

                    case WmImeEndComposition:
                        if (session._state.IsComposing)
                        {
                            session._state.CancelComposition();
                            return 0;
                        }
                        break;
                }
            }
        }
        catch
        {
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Win32Point(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Win32Rect(int left, int top, int right, int bottom)
    {
        public readonly int Left = left;
        public readonly int Top = top;
        public readonly int Right = right;
        public readonly int Bottom = bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionForm
    {
        public uint Style;
        public Win32Point CurrentPos;
        public Win32Rect Area;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CandidateForm
    {
        public uint Index;
        public uint Style;
        public Win32Point CurrentPos;
        public Win32Rect Area;
    }

    [LibraryImport("comctl32.dll")]
    private static partial int SetWindowSubclass(
        nint hwnd,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nint, nint> proc,
        nuint subclassId,
        nint refData);

    [LibraryImport("comctl32.dll")]
    private static partial int RemoveWindowSubclass(
        nint hwnd,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nint, nint> proc,
        nuint subclassId);

    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [LibraryImport("imm32.dll")]
    private static partial nint ImmGetContext(nint hwnd);

    [LibraryImport("imm32.dll")]
    private static partial int ImmReleaseContext(nint hwnd, nint himc);

    [LibraryImport("imm32.dll")]
    private static partial int ImmGetCompositionStringW(nint himc, uint index, char* buffer, int bufferBytes);

    [LibraryImport("imm32.dll")]
    private static partial int ImmSetCompositionWindow(nint himc, ref CompositionForm form);

    [LibraryImport("imm32.dll")]
    private static partial int ImmSetCandidateWindow(nint himc, ref CandidateForm form);

    [LibraryImport("imm32.dll")]
    private static partial int ImmNotifyIME(nint himc, uint action, uint index, uint value);

    [LibraryImport("imm32.dll")]
    private static partial int ImmAssociateContextEx(nint hwnd, nint himc, uint flags);
}
