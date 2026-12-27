using ProGPU.Backend;
using Silk.NET.Windowing;
using Xunit;

namespace ProGPU.Tests;

public sealed class CocoaGlfwRepairsTests
{
    [Theory]
    // The work area below a menu bar and above a Dock, on a display left of the primary.
    [InlineData(-1920, 70, 1920, 977, true)]
    [InlineData(-1920.5, 69.5, 1921, 978, true)]
    [InlineData(-1920, 0, 1920, 1080, true)]
    [InlineData(-1900, 70, 1900, 977, false)]
    [InlineData(-1920, 70, 1920, 900, false)]
    [InlineData(0, 70, 1920, 977, false)]
    public void FixedSizeWindowIsMaximizedOnlyOverTheWholeWorkArea(
        double x, double y, double width, double height, bool expected)
    {
        Assert.Equal(expected, CocoaGlfwRepairs.Covers(
            new CocoaMenuRect(x, y, width, height), new CocoaMenuRect(-1920, 70, 1920, 977)));
    }

    [Theory]
    [InlineData(7, 0, true)] // titled, closable, miniaturizable
    [InlineData(0, 0, true)] // borderless
    [InlineData(15, 0, false)] // resizable: AppKit zooms it
    [InlineData(7, 1, false)] // asked for by a control, not by GLFW
    public void OnlyGlfwsZoomOfAFixedSizeWindowIsHelped(int style, int sender, bool expected)
    {
        Assert.Equal(expected, CocoaGlfwRepairs.NeedsResizableStyle(style, sender));
    }

    [Theory]
    [InlineData(0xf, 0x8009, true)] // title bar hidden behind the content
    [InlineData(0x8009, 0xf, true)]
    [InlineData(0xf, 0, true)] // borderless
    [InlineData(0x8009, 0, false)] // no inset before or after
    [InlineData(0xf, 0x3, false)] // resize and minimize only
    public void OnlyAChangedTitleBarInsetChangesTheContentSize(int oldStyle, int newStyle, bool expected)
    {
        Assert.Equal(expected, CocoaGlfwRepairs.ChangesContentSize(oldStyle, newStyle));
    }

    [Theory]
    [InlineData(48, 1 << 18, true)] // Ctrl+Tab
    [InlineData(48, (1 << 18) | (1 << 17), true)] // Ctrl+Shift+Tab
    [InlineData(53, 1 << 18, true)] // Ctrl+Esc
    [InlineData(47, 1 << 20, true)] // Cmd+.
    [InlineData(48, 0, false)]
    [InlineData(48, 1 << 20, false)] // Cmd+Tab belongs to the desktop
    [InlineData(53, 0, false)]
    [InlineData(47, 1 << 18, false)] // Ctrl+. is not swallowed
    [InlineData(0, 1 << 20, false)] // Cmd+A
    public void OnlyTheCombinationsAppKitSwallowsAreClaimed(int keyCode, int modifiers, bool expected)
    {
        Assert.Equal(expected, CocoaGlfwRepairs.IsLostKey((ushort)keyCode, modifiers));
    }

    [Theory]
    [InlineData(WindowState.Fullscreen, false, WindowState.Maximized)]
    [InlineData(WindowState.Fullscreen, true, WindowState.Fullscreen)]
    [InlineData(WindowState.Normal, false, WindowState.Normal)]
    [InlineData(WindowState.Minimized, false, WindowState.Minimized)]
    public void FullscreenNeedsAPrimaryMonitor(WindowState requested, bool hasMonitor, WindowState expected)
    {
        Assert.Equal(expected, NativeFullscreen.Resolve(requested, () => hasMonitor));
    }

    [Fact]
    public void QuitHandlerIsRefusedAwayFromTheMainThread()
    {
        // The test runner's thread is never AppKit's main thread.
        Assert.False(NativeApplicationQuit.TrySetHandler(_ => true));
    }
}
