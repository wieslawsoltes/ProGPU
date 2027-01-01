using System;
using Avalonia;

namespace ProGPU.A.SilkNet;

public static class SilkNetAppBuilderExtensions
{
    public static AppBuilder UseSilkNet(this AppBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .UseStandardRuntimePlatformSubsystem()
            .UseWindowingSubsystem(
                SilkNetPlatform.Initialize,
                "Silk.NET/GLFW");
    }
}
