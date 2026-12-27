using ProGPU.Backend;
using Xunit;

namespace ProGPU.Tests;

public sealed class NativeDesktopPointerTests
{
    [Fact]
    public void UnsupportedExplicitPlatformDoesNotProbeAnotherWindowSystem()
    {
        Assert.False(NativeDesktopPointer.TryGetPosition(NativeWindowKind.Wayland, out _));
        Assert.False(NativeDesktopPointer.TryGetPosition(NativeWindowKind.Unknown, out _));
    }

    [Theory]
    [InlineData(0, 1080, 0, 0)]
    [InlineData(-1280, 1080, -320, 240)]
    [InlineData(0, 1080, 1919.6, 1079.6)]
    public void CocoaCoordinatesMapToTopLeftDesktop(
        double primaryX,
        double primaryHeight,
        double nativeX,
        double nativeY)
    {
        Assert.True(CocoaNativeDesktopPointer.TryMapToDesktop(
            new CocoaMenuPoint(nativeX, nativeY),
            new CocoaMenuRect(primaryX, 0, 1920, primaryHeight),
            out NativeWindowPoint point));

        Assert.Equal((int)Math.Round(nativeX - primaryX, MidpointRounding.AwayFromZero), point.X);
        Assert.Equal((int)Math.Round(primaryHeight - nativeY, MidpointRounding.AwayFromZero), point.Y);
    }

    [Theory]
    [InlineData(double.NaN, 10, 0, 0, 1920, 1080)]
    [InlineData(10, 10, 0, 0, 0, 1080)]
    [InlineData(10, 10, 0, 0, 1920, -1)]
    [InlineData(2147483648d, 10, 0, 0, 1920, 1080)]
    public void CocoaCoordinatesRejectInvalidDesktopState(
        double nativeX,
        double nativeY,
        double primaryX,
        double primaryY,
        double primaryWidth,
        double primaryHeight)
    {
        Assert.False(CocoaNativeDesktopPointer.TryMapToDesktop(
            new CocoaMenuPoint(nativeX, nativeY),
            new CocoaMenuRect(primaryX, primaryY, primaryWidth, primaryHeight),
            out _));
    }

    [Fact]
    public void AppKitScreensMapToTheDesktopWithItsOriginAtTheTop()
    {
        // A primary screen with a menu bar of 33 and a Dock of 74, one above it, and one on the left without a work area.
        IReadOnlyList<NativeDesktopScreenInfo> screens = CocoaNativeDesktopPointer.MapScreens([
            new(1, "Built-in", new(0, 0, 1728, 1117), new(0, 74, 1728, 1010), 2),
            new(3, null, new(0, 1117, 2560, 1440), new(0, 1117, 2560, 1440), 1),
            new(4, null, new(-1112, 283, 1112, 834), default, 0),
        ]);

        Assert.Equal([
            new(1, "Built-in", new(0, 0), new(1728, 1117), new(0, 33), new(1728, 1010), 2, true),
            new(3, null, new(0, -1440), new(2560, 1440), new(0, -1440), new(2560, 1440), 1, false),
            new(4, null, new(-1112, 0), new(1112, 834), new(-1112, 0), new(1112, 834), 1, false),
        ], screens);
    }

    [Fact]
    public void AppKitScreensWithoutAFrameAreLeftOut()
    {
        Assert.Empty(CocoaNativeDesktopPointer.MapScreens([]));
        NativeDesktopScreenInfo screen = Assert.Single(CocoaNativeDesktopPointer.MapScreens([
            new(1, null, new(0, 0, 800, 600), default, 1),
            new(2, null, new(800, 0, 0, 0), default, 1),
            new(3, null, new(800, 0, double.NaN, 600), default, 1),
        ]));
        Assert.Equal(1u, screen.Id);
    }

    [Fact]
    public void OnlyMacOSListsItsScreensItself()
    {
        Assert.False(NativeDesktopScreen.TryGetScreens(NativeWindowKind.Win32, out _));
        Assert.False(NativeDesktopScreen.TryGetScreens(NativeWindowKind.X11, out _));
        Assert.False(NativeDesktopScreen.TryGetScreens(NativeWindowKind.Wayland, out _));
        bool found = NativeDesktopScreen.TryGetScreens(NativeWindowKind.Cocoa, out IReadOnlyList<NativeDesktopScreenInfo> screens);
        if (!OperatingSystem.IsMacOS())
            Assert.False(found);
        Assert.Equal(found, screens.Count != 0);
        if (found)
        {
            Assert.Equal(new NativeWindowPoint(0, 0), Assert.Single(screens, screen => screen.IsPrimary).Position);
            Assert.All(screens, screen => Assert.True(screen.Id != 0 && screen.WorkAreaSize.Height > 0 &&
                screen.WorkAreaSize.Height <= screen.Size.Height));
        }
    }
}
