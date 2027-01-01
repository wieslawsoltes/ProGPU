global using Avalonia.Headless.XUnit;
global using Xunit;

using Avalonia.Headless;
using ProGPU.A.HeadlessPixelTests;

[assembly: AvaloniaTestApplication(typeof(TestApplication))]
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerTest)]
