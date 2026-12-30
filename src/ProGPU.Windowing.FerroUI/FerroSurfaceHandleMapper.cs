using FerroUI.Host.Interop;
using ProGPU.Windowing.Abstractions;

namespace ProGPU.Windowing.FerroUI;

/// <summary>
/// Pure, allocation-free bidirectional mappers between FerroUI Host C ABI structs/enums
/// (<c>raw-window-handle</c> 0.6) and <see cref="ProGPU.Windowing.Abstractions"/> types.
/// </summary>
public static class FerroSurfaceHandleMapper
{
    public static bool TryToHostWindowBackend(ProGpuWindowBackendKind kind, out FerroHostWindowBackend hostBackend)
    {
        switch (kind)
        {
            case ProGpuWindowBackendKind.Auto:
            case ProGpuWindowBackendKind.FerroUI:
                hostBackend = FerroHostWindowBackend.Auto;
                return true;
            case ProGpuWindowBackendKind.Headless:
                hostBackend = FerroHostWindowBackend.Headless;
                return true;
            case ProGpuWindowBackendKind.Win32:
                hostBackend = FerroHostWindowBackend.Win32;
                return true;
            case ProGpuWindowBackendKind.MacOS:
                hostBackend = FerroHostWindowBackend.MacOS;
                return true;
            case ProGpuWindowBackendKind.Wayland:
                hostBackend = FerroHostWindowBackend.Wayland;
                return true;
            case ProGpuWindowBackendKind.X11:
                hostBackend = FerroHostWindowBackend.X11;
                return true;
            case ProGpuWindowBackendKind.Vnc:
                hostBackend = FerroHostWindowBackend.Vnc;
                return true;
            case ProGpuWindowBackendKind.Android:
                hostBackend = FerroHostWindowBackend.Android;
                return true;
            case ProGpuWindowBackendKind.IOS:
                hostBackend = FerroHostWindowBackend.IOS;
                return true;
            case ProGpuWindowBackendKind.Browser:
                hostBackend = FerroHostWindowBackend.Browser;
                return true;
            case ProGpuWindowBackendKind.LinuxFb:
                hostBackend = FerroHostWindowBackend.LinuxFb;
                return true;
            default:
                hostBackend = FerroHostWindowBackend.Auto;
                return false;
        }
    }

    public static ProGpuWindowBackendKind FromHostWindowBackend(FerroHostWindowBackend backend) => backend switch
    {
        FerroHostWindowBackend.Headless => ProGpuWindowBackendKind.Headless,
        FerroHostWindowBackend.Win32 => ProGpuWindowBackendKind.Win32,
        FerroHostWindowBackend.MacOS => ProGpuWindowBackendKind.MacOS,
        FerroHostWindowBackend.Wayland => ProGpuWindowBackendKind.Wayland,
        FerroHostWindowBackend.X11 => ProGpuWindowBackendKind.X11,
        FerroHostWindowBackend.Vnc => ProGpuWindowBackendKind.Vnc,
        FerroHostWindowBackend.IOS => ProGpuWindowBackendKind.IOS,
        FerroHostWindowBackend.Android => ProGpuWindowBackendKind.Android,
        FerroHostWindowBackend.Browser => ProGpuWindowBackendKind.Browser,
        FerroHostWindowBackend.LinuxFb => ProGpuWindowBackendKind.LinuxFb,
        _ => ProGpuWindowBackendKind.FerroUI,
    };

    public static ProGpuSurfaceKind MapSurfaceKind(FerroHostRawWindowKind windowKind, FerroHostRawDisplayKind displayKind)
    {
        return windowKind switch
        {
            FerroHostRawWindowKind.Win32 => ProGpuSurfaceKind.Win32,
            FerroHostRawWindowKind.AppKit => ProGpuSurfaceKind.AppKit,
            FerroHostRawWindowKind.UiKit => ProGpuSurfaceKind.UiKit,
            FerroHostRawWindowKind.Wayland => ProGpuSurfaceKind.Wayland,
            FerroHostRawWindowKind.Xlib => ProGpuSurfaceKind.Xlib,
            FerroHostRawWindowKind.Xcb => ProGpuSurfaceKind.Xcb,
            FerroHostRawWindowKind.AndroidNdk => ProGpuSurfaceKind.Android,
            FerroHostRawWindowKind.WebCanvas => ProGpuSurfaceKind.Web,
            FerroHostRawWindowKind.WebSelector => ProGpuSurfaceKind.Web,
            FerroHostRawWindowKind.DrmGbm => ProGpuSurfaceKind.DrmGbm,
            FerroHostRawWindowKind.MetalLayer => ProGpuSurfaceKind.MetalLayer,
            FerroHostRawWindowKind.None => displayKind == FerroHostRawDisplayKind.None
                ? ProGpuSurfaceKind.Headless
                : ProGpuSurfaceKind.None,
            _ => ProGpuSurfaceKind.None,
        };
    }

    /// <summary>
    /// Converts FerroUI <see cref="FerroHostRawHandles"/> and <see cref="FerroHostWindowMetrics"/>
    /// into a Silk.NET-free <see cref="ProGpuSurfaceHandle"/> suitable for WebGPU/Dawn surface creation.
    /// </summary>
    public static ProGpuSurfaceHandle ToSurfaceHandle(
        in FerroHostRawHandles rawHandles,
        in FerroHostWindowMetrics metrics)
    {
        ProGpuSurfaceKind kind = MapSurfaceKind(rawHandles.WindowKind, rawHandles.DisplayKind);
        uint width = metrics.PhysicalWidth > 0u
            ? metrics.PhysicalWidth
            : (uint)Math.Max(1, (int)MathF.Round(metrics.LogicalWidth * (metrics.ScaleFactor > 0f ? metrics.ScaleFactor : 1f)));
        uint height = metrics.PhysicalHeight > 0u
            ? metrics.PhysicalHeight
            : (uint)Math.Max(1, (int)MathF.Round(metrics.LogicalHeight * (metrics.ScaleFactor > 0f ? metrics.ScaleFactor : 1f)));
        float scale = float.IsFinite(metrics.ScaleFactor) && metrics.ScaleFactor > 0f ? metrics.ScaleFactor : 1f;

        if (kind == ProGpuSurfaceKind.Headless)
        {
            return ProGpuSurfaceHandle.CreateHeadless(width, height, scale);
        }

        return new ProGpuSurfaceHandle(
            kind,
            unchecked((nint)rawHandles.WindowPtr),
            unchecked((nint)rawHandles.ExtraPtr),
            unchecked((nint)rawHandles.DisplayPtr),
            width,
            height,
            scale);
    }

    /// <summary>
    /// Converts FerroUI <see cref="FerroHostRawHandles"/> with explicit pixel dimensions into a <see cref="ProGpuSurfaceHandle"/>.
    /// </summary>
    public static ProGpuSurfaceHandle ToSurfaceHandle(
        in FerroHostRawHandles rawHandles,
        uint width,
        uint height,
        float scaleFactor = 1f)
    {
        ProGpuSurfaceKind kind = MapSurfaceKind(rawHandles.WindowKind, rawHandles.DisplayKind);
        uint safeW = Math.Max(1u, width);
        uint safeH = Math.Max(1u, height);
        float scale = float.IsFinite(scaleFactor) && scaleFactor > 0f ? scaleFactor : 1f;

        if (kind == ProGpuSurfaceKind.Headless)
        {
            return ProGpuSurfaceHandle.CreateHeadless(safeW, safeH, scale);
        }

        return new ProGpuSurfaceHandle(
            kind,
            unchecked((nint)rawHandles.WindowPtr),
            unchecked((nint)rawHandles.ExtraPtr),
            unchecked((nint)rawHandles.DisplayPtr),
            safeW,
            safeH,
            scale);
    }

    public static FerroHostRawHandles ToHostRawHandles(in ProGpuSurfaceHandle surface) => surface.Kind switch
    {
        ProGpuSurfaceKind.Win32 => new FerroHostRawHandles { WindowKind = FerroHostRawWindowKind.Win32, DisplayKind = FerroHostRawDisplayKind.Windows, WindowPtr = unchecked((ulong)surface.WindowHandle), ExtraPtr = unchecked((ulong)surface.ExtraHandle), DisplayPtr = unchecked((ulong)surface.DisplayHandle) },
        ProGpuSurfaceKind.AppKit => new FerroHostRawHandles { WindowKind = FerroHostRawWindowKind.AppKit, DisplayKind = FerroHostRawDisplayKind.AppKit, WindowPtr = unchecked((ulong)surface.WindowHandle), ExtraPtr = unchecked((ulong)surface.ExtraHandle) },
        ProGpuSurfaceKind.UiKit => new FerroHostRawHandles { WindowKind = FerroHostRawWindowKind.UiKit, DisplayKind = FerroHostRawDisplayKind.UiKit, WindowPtr = unchecked((ulong)surface.WindowHandle), ExtraPtr = unchecked((ulong)surface.ExtraHandle) },
        ProGpuSurfaceKind.MetalLayer => new FerroHostRawHandles { WindowKind = FerroHostRawWindowKind.MetalLayer, DisplayKind = FerroHostRawDisplayKind.UiKit, WindowPtr = unchecked((ulong)surface.WindowHandle), ExtraPtr = unchecked((ulong)surface.ExtraHandle) },
        ProGpuSurfaceKind.Wayland => new FerroHostRawHandles { WindowKind = FerroHostRawWindowKind.Wayland, DisplayKind = FerroHostRawDisplayKind.Wayland, WindowPtr = unchecked((ulong)surface.WindowHandle), DisplayPtr = unchecked((ulong)surface.DisplayHandle) },
        ProGpuSurfaceKind.Xlib => new FerroHostRawHandles { WindowKind = FerroHostRawWindowKind.Xlib, DisplayKind = FerroHostRawDisplayKind.Xlib, WindowPtr = unchecked((ulong)surface.WindowHandle), ExtraPtr = unchecked((ulong)surface.ExtraHandle), DisplayPtr = unchecked((ulong)surface.DisplayHandle) },
        ProGpuSurfaceKind.Xcb => new FerroHostRawHandles { WindowKind = FerroHostRawWindowKind.Xcb, DisplayKind = FerroHostRawDisplayKind.Xcb, WindowPtr = unchecked((ulong)surface.WindowHandle), ExtraPtr = unchecked((ulong)surface.ExtraHandle), DisplayPtr = unchecked((ulong)surface.DisplayHandle) },
        ProGpuSurfaceKind.Android => new FerroHostRawHandles { WindowKind = FerroHostRawWindowKind.AndroidNdk, DisplayKind = FerroHostRawDisplayKind.Android, WindowPtr = unchecked((ulong)surface.WindowHandle) },
        ProGpuSurfaceKind.Web => new FerroHostRawHandles { WindowKind = FerroHostRawWindowKind.WebCanvas, DisplayKind = FerroHostRawDisplayKind.Web, WindowPtr = unchecked((ulong)(surface.WindowHandle == nint.Zero ? 1 : surface.WindowHandle)) },
        ProGpuSurfaceKind.DrmGbm => new FerroHostRawHandles { WindowKind = FerroHostRawWindowKind.DrmGbm, DisplayKind = FerroHostRawDisplayKind.Drm, WindowPtr = unchecked((ulong)surface.WindowHandle), DisplayPtr = unchecked((ulong)surface.DisplayHandle) },
        _ => default,
    };

    public static ProGpuWindowMetrics ToWindowMetrics(in FerroHostWindowMetrics metrics) => new(
        metrics.LogicalWidth,
        metrics.LogicalHeight,
        metrics.PhysicalWidth,
        metrics.PhysicalHeight,
        metrics.ScaleFactor,
        metrics.DesktopScaling,
        metrics.PosX,
        metrics.PosY,
        FromHostWindowState(metrics.WindowState),
        metrics.Flags);

    public static ProGpuScreenInfo ToScreenInfo(in FerroHostScreenInfo screen) => new(
        screen.BoundsX,
        screen.BoundsY,
        screen.BoundsW,
        screen.BoundsH,
        screen.WorkX,
        screen.WorkY,
        screen.WorkW,
        screen.WorkH,
        screen.Scaling,
        screen.IsPrimary != 0u,
        screen.Orientation);

    public static FerroHostWindowFlags ToHostWindowFlags(in ProGpuWindowOptions options)
    {
        FerroHostWindowFlags flags = FerroHostWindowFlags.None;
        if (options.Resizable) flags |= FerroHostWindowFlags.Resizable;
        if (options.Minimizable) flags |= FerroHostWindowFlags.Minimizable;
        if (options.Maximizable) flags |= FerroHostWindowFlags.Maximizable;
        if (options.Visible) flags |= FerroHostWindowFlags.Visible;
        if (options.TopMost) flags |= FerroHostWindowFlags.Topmost;
        if (options.ShowInTaskbar) flags |= FerroHostWindowFlags.ShowInTaskbar;
        if (options.ExtendClientArea) flags |= FerroHostWindowFlags.ExtendClientArea;
        if (options.HasPosition) flags |= FerroHostWindowFlags.HasPosition;
        if (options.TransparentFramebuffer) flags |= FerroHostWindowFlags.Transparent;
        if (options.Popup) flags |= FerroHostWindowFlags.Popup;
        if (options.InputTransparent) flags |= FerroHostWindowFlags.InputTransparent;
        if (options.NonActivating) flags |= FerroHostWindowFlags.NonActivating;
        return flags;
    }

    public static FerroHostZOrderMode ToHostZOrderMode(ProGpuZOrderMode mode) => mode switch
    {
        ProGpuZOrderMode.FrontNoActivate => FerroHostZOrderMode.FrontNoActivate,
        ProGpuZOrderMode.Back => FerroHostZOrderMode.Back,
        _ => FerroHostZOrderMode.FrontActivate,
    };

    public static FerroHostWindowState ToHostWindowState(ProGpuWindowState state) => state switch
    {
        ProGpuWindowState.Minimized => FerroHostWindowState.Minimized,
        ProGpuWindowState.Maximized => FerroHostWindowState.Maximized,
        ProGpuWindowState.FullScreen => FerroHostWindowState.FullScreen,
        _ => FerroHostWindowState.Normal,
    };

    public static ProGpuWindowState FromHostWindowState(FerroHostWindowState state) => state switch
    {
        FerroHostWindowState.Minimized => ProGpuWindowState.Minimized,
        FerroHostWindowState.Maximized => ProGpuWindowState.Maximized,
        FerroHostWindowState.FullScreen => ProGpuWindowState.FullScreen,
        _ => ProGpuWindowState.Normal,
    };

    public static FerroHostWindowDecorations ToHostDecorations(ProGpuWindowDecorations decorations) => decorations switch
    {
        ProGpuWindowDecorations.None => FerroHostWindowDecorations.None,
        ProGpuWindowDecorations.BorderOnly => FerroHostWindowDecorations.BorderOnly,
        _ => FerroHostWindowDecorations.Full,
    };

    public static FerroHostStandardCursor ToHostCursor(ProGpuCursorShape cursor) => cursor switch
    {
        ProGpuCursorShape.Arrow => FerroHostStandardCursor.Arrow,
        ProGpuCursorShape.IBeam => FerroHostStandardCursor.IBeam,
        ProGpuCursorShape.Wait => FerroHostStandardCursor.Wait,
        ProGpuCursorShape.Cross => FerroHostStandardCursor.Cross,
        ProGpuCursorShape.UpArrow => FerroHostStandardCursor.UpArrow,
        ProGpuCursorShape.SizeWestEast => FerroHostStandardCursor.SizeWestEast,
        ProGpuCursorShape.SizeNorthSouth => FerroHostStandardCursor.SizeNorthSouth,
        ProGpuCursorShape.SizeAll => FerroHostStandardCursor.SizeAll,
        ProGpuCursorShape.No => FerroHostStandardCursor.No,
        ProGpuCursorShape.Hand => FerroHostStandardCursor.Hand,
        ProGpuCursorShape.AppStarting => FerroHostStandardCursor.AppStarting,
        ProGpuCursorShape.Help => FerroHostStandardCursor.Help,
        ProGpuCursorShape.TopSide => FerroHostStandardCursor.TopSide,
        ProGpuCursorShape.BottomSide => FerroHostStandardCursor.BottomSide,
        ProGpuCursorShape.LeftSide => FerroHostStandardCursor.LeftSide,
        ProGpuCursorShape.RightSide => FerroHostStandardCursor.RightSide,
        ProGpuCursorShape.TopLeftCorner => FerroHostStandardCursor.TopLeftCorner,
        ProGpuCursorShape.TopRightCorner => FerroHostStandardCursor.TopRightCorner,
        ProGpuCursorShape.BottomLeftCorner => FerroHostStandardCursor.BottomLeftCorner,
        ProGpuCursorShape.BottomRightCorner => FerroHostStandardCursor.BottomRightCorner,
        ProGpuCursorShape.DragMove => FerroHostStandardCursor.DragMove,
        ProGpuCursorShape.DragCopy => FerroHostStandardCursor.DragCopy,
        ProGpuCursorShape.DragLink => FerroHostStandardCursor.DragLink,
        ProGpuCursorShape.None => FerroHostStandardCursor.None,
        _ => FerroHostStandardCursor.Arrow,
    };

    public static bool HasCapabilityForBackend(FerroHostCapabilities capabilities, ProGpuWindowBackendKind backend) => backend switch
    {
        ProGpuWindowBackendKind.Auto or ProGpuWindowBackendKind.FerroUI => capabilities != FerroHostCapabilities.None,
        ProGpuWindowBackendKind.Headless => (capabilities & FerroHostCapabilities.WinHeadless) != 0,
        ProGpuWindowBackendKind.Win32 => (capabilities & FerroHostCapabilities.WinWin32) != 0,
        ProGpuWindowBackendKind.MacOS => (capabilities & FerroHostCapabilities.WinMacOS) != 0,
        ProGpuWindowBackendKind.Wayland => (capabilities & FerroHostCapabilities.WinWayland) != 0,
        ProGpuWindowBackendKind.X11 => (capabilities & FerroHostCapabilities.WinX11) != 0,
        ProGpuWindowBackendKind.Vnc => (capabilities & FerroHostCapabilities.WinVnc) != 0,
        ProGpuWindowBackendKind.LinuxFb => (capabilities & FerroHostCapabilities.WinLinuxFb) != 0,
        ProGpuWindowBackendKind.IOS => (capabilities & FerroHostCapabilities.WinIOS) != 0,
        ProGpuWindowBackendKind.Android => (capabilities & FerroHostCapabilities.WinAndroid) != 0,
        ProGpuWindowBackendKind.Browser => (capabilities & FerroHostCapabilities.WinBrowser) != 0,
        _ => false,
    };
}
