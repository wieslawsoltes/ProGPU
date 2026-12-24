using ProGPU.Scene;
using Xunit;

namespace ProGPU.Tests;

public sealed class CompositorHostFrameTests
{
    [Fact]
    public void FromLogicalSizeRoundsPhysicalTargetUp()
    {
        var frame = CompositorHostFrame.FromLogicalSize(50.25f, 30.25f, 2f);

        Assert.True(frame.IsValid);
        Assert.Equal(51u, frame.LogicalPixelWidth);
        Assert.Equal(31u, frame.LogicalPixelHeight);
        Assert.Equal(101u, frame.RenderTargetWidth);
        Assert.Equal(61u, frame.RenderTargetHeight);
        Assert.Equal(RenderTargetViewport.Full(101, 61), frame.RenderTargetViewport);
        Assert.Equal(2f, frame.DpiScale);
    }

    [Fact]
    public void FromLogicalSizeNormalizesInvalidValues()
    {
        var frame = CompositorHostFrame.FromLogicalSize(
            float.NaN,
            -10f,
            0f,
            float.PositiveInfinity);

        Assert.True(frame.IsValid);
        Assert.Equal(1f, frame.LogicalWidth);
        Assert.Equal(1f, frame.LogicalHeight);
        Assert.Equal(1u, frame.RenderTargetWidth);
        Assert.Equal(1u, frame.RenderTargetHeight);
        Assert.Equal(1f, frame.DpiScaleX);
        Assert.Equal(1f, frame.DpiScaleY);
    }

    [Fact]
    public void FromRenderTargetPreservesTargetAndComputesLogicalSize()
    {
        var frame = CompositorHostFrame.FromRenderTarget(150, 90, 1.5f);

        Assert.True(frame.IsValid);
        Assert.Equal(100f, frame.LogicalWidth);
        Assert.Equal(60f, frame.LogicalHeight);
        Assert.Equal(150u, frame.RenderTargetWidth);
        Assert.Equal(90u, frame.RenderTargetHeight);
        Assert.Equal(1.5f, frame.DpiScale);
    }

    [Fact]
    public void ViewportClampPreservesOffsetAndClampsExtent()
    {
        var viewport = new RenderTargetViewport(10f, 20f, 400f, 10f).Clamp(200, 160);

        Assert.Equal(10f, viewport.X);
        Assert.Equal(20f, viewport.Y);
        Assert.Equal(190f, viewport.Width);
        Assert.Equal(10f, viewport.Height);
    }

    [Fact]
    public void FromLogicalSizeClampsCustomViewportToRenderTarget()
    {
        var frame = CompositorHostFrame.FromLogicalSize(
            100f,
            80f,
            2f,
            2f,
            new RenderTargetViewport(10f, 20f, 400f, 10f));

        Assert.Equal(200u, frame.RenderTargetWidth);
        Assert.Equal(160u, frame.RenderTargetHeight);
        Assert.Equal(new RenderTargetViewport(10f, 20f, 190f, 10f), frame.RenderTargetViewport);
    }

    [Fact]
    public void SceneBandPartitionerCoversHeightWithMonotoneAlignedBands()
    {
        var splits = SceneBandPartitioner.ComputeBandSplits(900, 4);
        Assert.Equal(5, splits.Length);
        Assert.Equal(0u, splits[0]);
        Assert.Equal(900u, splits[^1]);
        for (var i = 0; i + 1 < splits.Length; i++)
        {
            Assert.True(splits[i] < splits[i + 1]);
            if (i + 2 < splits.Length)
            {
                Assert.Equal(0u, splits[i + 1] % 16u);
            }
        }

        Assert.Equal([0u, 0u], SceneBandPartitioner.ComputeBandSplits(0, 4));
        Assert.Empty(SceneBandPartitioner.GetActiveBands([0u, 0u]));
        var clamped = SceneBandPartitioner.ComputeBandSplits(10, 4);
        Assert.Equal([0u, 10u], clamped);
        var activeClamped = SceneBandPartitioner.GetActiveBands(clamped);
        Assert.Single(activeClamped);
        Assert.Equal(new SceneBandRange(0, 0, 10), activeClamped[0]);
    }

    [Fact]
    public void SceneBandPartitionerFiltersActiveBandsByDirtyRows()
    {
        var splits = SceneBandPartitioner.ComputeBandSplits(800, 4);
        Assert.Equal([0u, 192u, 400u, 592u, 800u], splits);

        var all = SceneBandPartitioner.GetActiveBands(splits);
        Assert.Equal(4, all.Count);

        var middle = SceneBandPartitioner.GetActiveBands(splits, 210, 390);
        Assert.Single(middle);
        Assert.Equal(new SceneBandRange(1, 192, 400), middle[0]);

        var boundary = SceneBandPartitioner.GetActiveBands(splits, 399, 401);
        Assert.Equal(2, boundary.Count);
        Assert.Equal(new SceneBandRange(1, 192, 400), boundary[0]);
        Assert.Equal(new SceneBandRange(2, 400, 592), boundary[1]);
    }
}
