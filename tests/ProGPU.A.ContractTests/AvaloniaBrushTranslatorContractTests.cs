using Avalonia.Media;
using ProGPU.A.Rendering;
using Xunit;

namespace ProGPU.A.Rendering.ContractTests;

public sealed class AvaloniaBrushTranslatorContractTests
{
    [Fact]
    public void OnlyContentBrushesRequirePrimitiveGeometryClips()
    {
        Assert.False(
            DrawingContextImpl.RequiresBrushContentClip(
                new SolidColorBrush(Colors.Red)));
        Assert.False(
            DrawingContextImpl.RequiresBrushContentClip(
                new LinearGradientBrush()));
        Assert.True(
            DrawingContextImpl.RequiresBrushContentClip(
                new ImageBrush()));
        Assert.True(
            DrawingContextImpl.RequiresBrushContentClip(
                new VisualBrush()));
    }
}
