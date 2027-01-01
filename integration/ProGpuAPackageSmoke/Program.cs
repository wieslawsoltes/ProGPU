using System;
using Avalonia;
using ProGPU.A.Rendering;
using ProGPU.A.SilkNet;

namespace ProGpuAPackageSmoke;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) =>
        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);

    internal static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<SmokeApplication>()
            .UseSilkNet()
            .UseProGpu()
            .UseProGpuTextShaping()
            .WithInterFont();
}
