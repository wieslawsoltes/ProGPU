using System.Reflection;
using SkiaSharp;
using Xunit;

namespace ProGPU.BinaryCompatibility.Tests;

public sealed class BinaryCompatibilityAssemblyTests
{
    [Fact]
    public void SkiaSharpCompatibilityAssemblyUsesExpectedIdentity()
    {
        var skiaPath = Path.Combine(
            AppContext.BaseDirectory,
            "SkiaSharp.dll");
        var identity = AssemblyName.GetAssemblyName(skiaPath);

        Assert.Equal("SkiaSharp", identity.Name);
        Assert.Equal(new Version(4, 151, 0, 0), identity.Version);
        Assert.Equal(
            "0738eb9f132ed756",
            Convert.ToHexString(identity.GetPublicKeyToken() ?? [])
                .ToLowerInvariant());
        Assert.Same(typeof(SKCanvas).Assembly, Assembly.Load(identity));
    }

    [Fact]
    public void BinaryCompatibilityPackageDoesNotShipAvaloniaSkiaAssembly()
    {
        string repoRoot = FindRepoRoot();
        string csproj = File.ReadAllText(Path.Combine(
            repoRoot,
            "src",
            "ProGPU.BinaryCompatibility",
            "ProGPU.BinaryCompatibility.csproj"));
        string targets = File.ReadAllText(Path.Combine(
            repoRoot,
            "src",
            "ProGPU.BinaryCompatibility",
            "build",
            "ProGPU.BinaryCompatibility.targets"));

        Assert.DoesNotContain("Avalonia.Skia", csproj, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Avalonia.Skia", targets, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(AppContext.BaseDirectory, "Avalonia.Skia.dll")));
    }

    private static string FindRepoRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
