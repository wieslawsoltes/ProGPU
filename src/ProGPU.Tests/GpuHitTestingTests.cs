using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Vector;
using Xunit;

namespace ProGPU.Tests;

public sealed class GpuHitTestingTests
{
    private static RenderCommand ReuseQuad(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, bool withPaths) => new()
    {
        Type = RenderCommandType.FillQuad,
        HitTestId = 7,
        Position = p1,
        Position2 = p2,
        Position3 = p3,
        Position4 = p4,
        Brush = new SolidColorBrush(Vector4.One),
        GeometryCache = withPaths
            ? RenderCommandGeometryCache.ForFillPaths(
                RenderCommandGeometryCache.CreateTrianglePath(p1, p2, p3),
                RenderCommandGeometryCache.CreateTrianglePath(p1, p3, p4))
            : null
    };

    private static GpuHitTestIndex ReuseIndex(RenderCommand command, Matrix4x4 transform)
    {
        using var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(command, transform);
        return builder.BuildIndex();
    }

    [Theory]
    [InlineData(0f, 0f, 10f, 0f, 2f, 2f, 0f, 10f)]
    [InlineData(-3.5f, 1.25f, 40f, -7f, 12f, 30f, -20f, 9f)]
    // The second triangle ends where it starts (p4 == p1), so its figure gets no closing edge.
    [InlineData(0f, 0f, 10f, 0f, 2f, 2f, 0f, 0f)]
    public void TriangleFillsMatchTheCompiledTrianglePath(float x1, float y1, float x2, float y2, float x3, float y3, float x4, float y4)
    {
        var p1 = new Vector2(x1, y1);
        var p2 = new Vector2(x2, y2);
        var p3 = new Vector2(x3, y3);
        var p4 = new Vector2(x4, y4);
        var transform = Matrix4x4.CreateScale(1.5f) * Matrix4x4.CreateTranslation(3f, -2f, 0f);

        var direct = ReuseIndex(ReuseQuad(p1, p2, p3, p4, withPaths: false), transform);
        var compiled = ReuseIndex(ReuseQuad(p1, p2, p3, p4, withPaths: true), transform);

        Assert.Equal(2, direct.PrimitiveSpan.Length);
        Assert.True(MemoryMarshal.AsBytes(direct.PrimitiveSpan).SequenceEqual(MemoryMarshal.AsBytes(compiled.PrimitiveSpan)));
        Assert.True(MemoryMarshal.AsBytes(direct.PathSegmentSpan).SequenceEqual(MemoryMarshal.AsBytes(compiled.PathSegmentSpan)));
    }

    [Fact]
    public void TriangleFillsMatchTheCompiledTrianglePathOnACoarseGrid()
    {
        // A coarse grid gives many quads with coincident and collinear corners.
        var random = new Random(20261225);
        Vector2 Next() => new(random.Next(-2, 3) * 4f, random.Next(-2, 3) * 4f);
        var transform = Matrix4x4.CreateRotationZ(0.3f) * Matrix4x4.CreateTranslation(5f, 7f, 0f);
        for (int i = 0; i < 500; i++)
        {
            Vector2 p1 = Next(), p2 = Next(), p3 = Next(), p4 = Next();
            var direct = ReuseIndex(ReuseQuad(p1, p2, p3, p4, withPaths: false), transform);
            var compiled = ReuseIndex(ReuseQuad(p1, p2, p3, p4, withPaths: true), transform);

            Assert.True(
                MemoryMarshal.AsBytes(direct.PrimitiveSpan).SequenceEqual(MemoryMarshal.AsBytes(compiled.PrimitiveSpan)) &&
                MemoryMarshal.AsBytes(direct.PathSegmentSpan).SequenceEqual(MemoryMarshal.AsBytes(compiled.PathSegmentSpan)),
                $"quad {i}: {p1} {p2} {p3} {p4}");
        }
    }

    [Fact]
    public void DescribesOnlyAnIndexOfTheSameContent()
    {
        using var builder = new GpuRenderCommandHitTestCacheBuilder();
        var quad = ReuseQuad(new Vector2(0, 0), new Vector2(10, 0), new Vector2(10, 10), new Vector2(0, 10), withPaths: false);
        builder.AddCommand(quad, Matrix4x4.Identity);
        var index = builder.BuildIndex();

        Assert.False(builder.Describes(null));
        Assert.True(builder.Describes(index));

        builder.Clear();
        builder.AddCommand(quad, Matrix4x4.Identity);
        Assert.True(builder.Describes(index));

        builder.Clear();
        builder.AddCommand(quad, Matrix4x4.CreateTranslation(1f, 0f, 0f));
        Assert.False(builder.Describes(index));

        builder.Clear();
        Assert.False(builder.Describes(index));
    }

    private static RenderCommand ShareQuad(int id, Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4)
    {
        var quad = ReuseQuad(p1, p2, p3, p4, withPaths: false);
        quad.HitTestId = id;
        return quad;
    }

    // The two diagonals of one square: every triangle has the square as its bounds, with different edges.
    private static RenderCommand ShareSquare(int id, float origin, bool otherDiagonal) => otherDiagonal
        ? ShareQuad(id, new(origin + 20f, origin), new(origin + 20f, origin + 20f), new(origin, origin + 20f), new(origin, origin))
        : ShareQuad(id, new(origin, origin), new(origin + 20f, origin), new(origin + 20f, origin + 20f), new(origin, origin + 20f));

    private static GpuHitTestIndex ShareIndex(GpuHitTestIndex? previous, int maxDepth, int maxPrimitivesPerNode,
        params RenderCommand[] commands)
    {
        using var builder = new GpuRenderCommandHitTestCacheBuilder();
        foreach (var command in commands) builder.AddCommand(command, Matrix4x4.Identity);
        var index = builder.BuildIndex(previous, maxDepth, maxPrimitivesPerNode);
        AssertSameIndexContent(builder.BuildIndex(maxDepth, maxPrimitivesPerNode), index);
        return index;
    }

    private static void AssertSameIndexContent(GpuHitTestIndex expected, GpuHitTestIndex actual)
    {
        Assert.True(MemoryMarshal.AsBytes(expected.PrimitiveSpan).SequenceEqual(MemoryMarshal.AsBytes(actual.PrimitiveSpan)));
        Assert.True(MemoryMarshal.AsBytes(expected.PathSegmentSpan).SequenceEqual(MemoryMarshal.AsBytes(actual.PathSegmentSpan)));
        Assert.True(MemoryMarshal.AsBytes(expected.NodeSpan).SequenceEqual(MemoryMarshal.AsBytes(actual.NodeSpan)));
        Assert.True(expected.PrimitiveIndexSpan.SequenceEqual(actual.PrimitiveIndexSpan));
        Assert.Equal(expected.Primitives.Count, actual.Primitives.Count);
        Assert.Equal(expected.Nodes.Count, actual.Nodes.Count);
        Assert.Equal(expected.PrimitiveIndices.Count, actual.PrimitiveIndices.Count);
        Assert.Equal(expected.PathSegments.Count, actual.PathSegments.Count);
    }

    // Span equality is identity: the same memory and length.
    private static (bool Primitives, bool Tree, bool PathSegments) SharedArrays(GpuHitTestIndex a, GpuHitTestIndex b) =>
        (a.PrimitiveSpan == b.PrimitiveSpan,
         a.NodeSpan == b.NodeSpan && a.PrimitiveIndexSpan == b.PrimitiveIndexSpan,
         a.PathSegmentSpan == b.PathSegmentSpan);

    [Fact]
    public void BuildIndexTakesOnlyTheUnchangedArraysOfThePreviousIndex()
    {
        RenderCommand[] scene = [ShareSquare(1, 0f, false), ShareSquare(2, 30f, false), ShareSquare(3, 60f, false)];
        var previous = ShareIndex(null, 8, 32, scene);
        byte[] previousPrimitives = MemoryMarshal.AsBytes(previous.PrimitiveSpan).ToArray();
        byte[] previousSegments = MemoryMarshal.AsBytes(previous.PathSegmentSpan).ToArray();
        byte[] previousNodes = MemoryMarshal.AsBytes(previous.NodeSpan).ToArray();
        uint[] previousIndices = previous.PrimitiveIndexSpan.ToArray();

        // Another id: other primitives, the same edges.
        var primitivesChanged = ShareIndex(previous, 8, 32, scene[0], ShareSquare(9, 30f, false), scene[2]);
        Assert.Equal((false, false, true), SharedArrays(previous, primitivesChanged));

        // The other diagonal: the same primitives, other edges. The tree depends on the primitives alone.
        var segmentsChanged = ShareIndex(previous, 8, 32, scene[0], ShareSquare(2, 30f, true), scene[2]);
        Assert.Equal((true, true, false), SharedArrays(previous, segmentsChanged));

        var bothChanged = ShareIndex(previous, 8, 32, scene[0], ShareSquare(9, 30f, true), scene[2]);
        Assert.Equal((false, false, false), SharedArrays(previous, bothChanged));

        var unchanged = ShareIndex(previous, 8, 32, scene);
        Assert.NotSame(previous, unchanged);
        Assert.Equal((true, true, true), SharedArrays(previous, unchanged));

        // A tree built with other limits is another tree, even over the same primitives.
        var otherLimits = ShareIndex(previous, 1, 1, scene);
        Assert.Equal((true, false, true), SharedArrays(previous, otherLimits));
        Assert.False(MemoryMarshal.AsBytes(previous.NodeSpan).SequenceEqual(MemoryMarshal.AsBytes(otherLimits.NodeSpan)));
        Assert.Equal((true, true, true), SharedArrays(otherLimits, ShareIndex(otherLimits, 1, 1, scene)));

        // A prefix or an extension of the previous content is other content.
        Assert.Equal((false, false, false), SharedArrays(previous, ShareIndex(previous, 8, 32, scene[0], scene[1])));
        Assert.Equal((false, false, false),
            SharedArrays(previous, ShareIndex(previous, 8, 32, [.. scene, ShareSquare(4, 90f, false)])));

        // Nothing wrote the arrays the later indices took.
        Assert.True(MemoryMarshal.AsBytes(previous.PrimitiveSpan).SequenceEqual(previousPrimitives));
        Assert.True(MemoryMarshal.AsBytes(previous.PathSegmentSpan).SequenceEqual(previousSegments));
        Assert.True(MemoryMarshal.AsBytes(previous.NodeSpan).SequenceEqual(previousNodes));
        Assert.True(previous.PrimitiveIndexSpan.SequenceEqual(previousIndices));
    }

    [Fact]
    public void BuildIndexFromAPreviousIndexHandlesEmptyContent()
    {
        var empty = ShareIndex(null, 8, 32);
        var square = ShareIndex(empty, 8, 32, ShareSquare(1, 0f, false));
        Assert.Equal(2, square.PrimitiveSpan.Length);
        var emptyAgain = ShareIndex(square, 8, 32);
        Assert.Equal(0, emptyAgain.PrimitiveSpan.Length);
        Assert.Equal(0, emptyAgain.PathSegmentSpan.Length);
        Assert.Equal(1, emptyAgain.NodeSpan.Length);
        Assert.Equal(0, ShareIndex(empty, 8, 32).PrimitiveSpan.Length);
    }

    [Fact]
    public void BuildIndexFromAPreviousIndexEqualsAFreshBuildOverRandomEdits()
    {
        var random = new Random(20261226);
        var scene = new List<RenderCommand>();
        for (int i = 0; i < 40; i++) scene.Add(ShareSquare(i, i * 7f, false));
        GpuHitTestIndex? previous = null;
        int sharedPrimitives = 0, sharedTrees = 0, sharedSegments = 0;
        for (int step = 0; step < 400; step++)
        {
            int at = random.Next(scene.Count);
            switch (random.Next(6))
            {
                case 0: scene[at] = ShareSquare(random.Next(1000), at * 7f, false); break;
                case 1: scene[at] = ShareSquare(scene[at].HitTestId, at * 7f, random.Next(2) == 0); break;
                case 2: scene[at] = ShareSquare(random.Next(1000), random.Next(300), random.Next(2) == 0); break;
                case 3: scene.Insert(at, ShareSquare(random.Next(1000), random.Next(300), false)); break;
                case 4: if (scene.Count > 1) scene.RemoveAt(at); break;
                default: break; // The same content again.
            }

            int maxDepth = random.Next(8) == 0 ? 3 : 8;
            int maxPrimitivesPerNode = random.Next(8) == 0 ? 2 : 32;
            // ShareIndex compares every array with a build that had no previous index.
            var index = ShareIndex(previous, maxDepth, maxPrimitivesPerNode, scene.ToArray());
            if (previous != null)
            {
                var shared = SharedArrays(previous, index);
                if (shared.Primitives) sharedPrimitives++;
                if (shared.Tree) sharedTrees++;
                if (shared.PathSegments) sharedSegments++;
                Assert.True(!shared.Tree || shared.Primitives);
            }

            previous = index;
        }

        // The edits above reach every way of sharing; a run that shared nothing would prove nothing.
        Assert.InRange(sharedPrimitives, 20, 399);
        Assert.InRange(sharedTrees, 20, sharedPrimitives);
        Assert.InRange(sharedSegments, 20, 399);
    }

    [Theory]
    [InlineData(GpuHitTestPrimitiveFlags.None, true, true)]
    [InlineData(GpuHitTestPrimitiveFlags.PointOnly, true, false)]
    [InlineData(GpuHitTestPrimitiveFlags.RegionOnly, false, true)]
    public void QueryParticipationUsesSameCoverageWithoutChangingGeometry(
        GpuHitTestPrimitiveFlags participation, bool pointHit, bool regionHit)
    {
        // Matched by the native package consumer and Dawn provider fixtures.
        var rectangle = GpuHitTestPrimitive.RectangleFill(42, Vector2.Zero, new Vector2(20, 10), Vector2.Zero);
        var selected = rectangle.WithFlags(rectangle.Flags | participation);
        Assert.Equal(rectangle.BoundsMin, selected.BoundsMin);
        Assert.Equal(rectangle.Data0, selected.Data0);
        Assert.Equal(selected.Flags, selected.WithWorldBounds(Vector2.Zero, new Vector2(20, 10)).Flags);
        Assert.Equal(selected.Flags, selected.WithClip(0, 4, FillRule.Nonzero).Flags);
        var index = GpuHitTestIndex.Build([selected]);
        using var context = new WgpuContext();
        context.Initialize(null);
        Assert.Equal(pointHit, GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(5), out var single));
        if (pointHit) Assert.Equal(42, single.Id);
        var results = new GpuHitTestResult[1];
        Assert.Equal(pointHit, GpuHitTestEngine.TryHitTestPointAll(context, index, new Vector2(5), results, out int count, out var summary));
        Assert.Equal(pointHit ? 1 : 0, count);
        Assert.Equal(pointHit ? 1U : 0U, summary.Hit);
        Assert.Equal(regionHit, GpuHitTestEngine.TryQueryBoundsAll(context, index, new Vector2(4), new Vector2(6), results, out count, out summary));
        Assert.Equal(regionHit ? 1 : 0, count);
        Assert.Equal(regionHit ? 1U : 0U, summary.Hit);
        Assert.Equal(regionHit, GpuHitTestEngine.TryQueryEllipseAll(context, index, new Vector2(4), new Vector2(6), results, out count, out summary));
        Assert.Equal(regionHit ? 1 : 0, count);
        Assert.Equal(regionHit ? 1U : 0U, summary.Hit);
    }

    [Fact]
    public void QueryParticipationRejectsConflictingAndUnknownFlags()
    {
        var rectangle = GpuHitTestPrimitive.RectangleFill(42, Vector2.Zero, Vector2.One, Vector2.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => rectangle.WithFlags(
            rectangle.Flags | GpuHitTestPrimitiveFlags.PointOnly | GpuHitTestPrimitiveFlags.RegionOnly));
        Assert.Throws<ArgumentOutOfRangeException>(() => rectangle.WithFlags((GpuHitTestPrimitiveFlags)16));
        Assert.Equal(GpuHitTestPrimitiveFlags.None, rectangle.WithFlags(GpuHitTestPrimitiveFlags.None).Flags);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4321)]
    public void SourceOpacityScopesPreserveInputAndRenderedOpacityInSnapshots(int commandId)
    {
        var drawing = new DrawingContext();
        drawing.PushOpacity(0, affectsHitTesting: false);
        var opacity = drawing.Commands[0]; opacity.HitTestId = commandId;
        drawing.Commands[0] = opacity; // exercise compact and general snapshots
        drawing.PushClip(new Rect(15, 26, 10, 10));
        drawing.PushOpacity(0.5f, affectsHitTesting: false);
        var rectangle = new RenderCommand {
            Type = RenderCommandType.DrawRect, Rect = new Rect(10, 20, 30, 40),
            Brush = new SolidColorBrush(Vector4.One),
            Transform = Matrix4x4.CreateTranslation(5, 6, 0) };
        drawing.Commands.Add(rectangle);
        drawing.PopOpacity(); drawing.PopClip(); drawing.PopOpacity();
        rectangle.Transform = Matrix4x4.Identity;
        drawing.Commands.Add(rectangle);
        using var picture = drawing.CreatePictureSnapshot();
        Assert.True(picture.GetCommand(0).IsSourceOpacityScope);
        Assert.Equal(0f, picture.GetCommand(0).FontSize);
        using var hits = new GpuRenderCommandHitTestCacheBuilder();
        for (int i = 0; i < picture.CommandCount; i++)
        {
            var command = picture.GetCommand(i);
            hits.AddCommand(command, command.Transform, id: i == picture.CommandCount - 1 ? 4322 : 4321);
        }
        var index = hits.BuildIndex();
        Assert.Equal(2, index.Primitives.Count);
        Assert.Equal(4321, index.Primitives[0].Id);
        Assert.Equal(new Vector2(15, 26), index.Primitives[0].BoundsMin);
        Assert.Equal(new Vector2(25, 36), index.Primitives[0].BoundsMax);
        Assert.Equal(4322, index.Primitives[1].Id);
        Assert.Equal(new Vector2(10, 20), index.Primitives[1].BoundsMin);
        hits.Clear();
        hits.AddCommand(new RenderCommand { Type = RenderCommandType.PushOpacity, FontSize = 0 }, Matrix4x4.Identity);
        hits.AddCommand(rectangle, rectangle.Transform);
        hits.AddCommand(new RenderCommand { Type = RenderCommandType.PopOpacity }, Matrix4x4.Identity);
        Assert.Empty(hits.BuildIndex().Primitives); // generic ProGPU policy unchanged
    }

    [Fact]
    public void NativeMilCaptureFixtureUsesCanonicalPrimitiveEncoding()
    {
        // Same source values as progpu_native_mil_tests.cpp owner-capture case.
        Matrix4x4 transform = Matrix4x4.CreateScale(2, 3, 1) * Matrix4x4.CreateTranslation(10, 20, 0);
        GpuHitTestPrimitive rectangle = GpuHitTestPrimitive.RectangleFill(-17,
            Vector2.Zero, new Vector2(10), Vector2.Zero, transform).WithClip(0, 4, FillRule.Nonzero);
        Assert.Equal(-17, rectangle.Id);
        Assert.Equal(new Vector2(10, 20), rectangle.BoundsMin);
        Assert.Equal(new Vector2(30, 50), rectangle.BoundsMax);
        Assert.Equal(new Vector4(0.5f, 0, -5, 0), rectangle.InverseTransform0);
        Assert.Equal(4U, rectangle.ClipSegmentCount);
        Assert.Equal(1U, rectangle.ClipFlags);
        GpuHitTestPrimitive ellipse = GpuHitTestPrimitive.EllipseFill(42,
            Vector2.Zero, new Vector2(10), transform, 1);
        Assert.Equal(new Vector4(5, 5, 0.2f, 0.2f), ellipse.Data2);
        Assert.Equal(1, ellipse.ZIndex);
    }

    [Fact]
    public void StructLayoutsMatchShaderStorageLayout()
    {
        Assert.Equal(128, Marshal.SizeOf<GpuHitTestPrimitive>());
        Assert.Equal(32, Marshal.SizeOf<GpuHitTestNode>());
        Assert.Equal(40, Marshal.SizeOf<GpuHitTestQuery>());
        Assert.Equal(32, Marshal.SizeOf<GpuHitTestResult>());
        Assert.Equal(48, Marshal.SizeOf<GpuPathSegment>());
    }

    [Fact]
    public void AllHitQueryClearsResultBufferWithoutPerQueryHeapArray()
    {
        string source = File.ReadAllText(FindRepoFile("src", "ProGPU.Vector", "GpuHitTesting.cs")).Replace("\r\n", "\n");

        Assert.DoesNotContain("new GpuHitTestResult[requestedCount + 1]", source, StringComparison.Ordinal);
        Assert.Contains("stackalloc GpuHitTestResult[resultBufferElementCount]", source, StringComparison.Ordinal);
        Assert.Contains("ArrayPool<GpuHitTestResult>.Shared.Rent(resultBufferElementCount)", source, StringComparison.Ordinal);
        Assert.Contains("deviceIndex.ResultListBuffer.Write(initialResults)", source, StringComparison.Ordinal);
        Assert.Contains("Span<byte> bytes = stackalloc byte[ResultBufferSizeBytes];", source, StringComparison.Ordinal);
        Assert.Contains("deviceIndex.ResultBuffer.ReadBytes(bytes);", source, StringComparison.Ordinal);
        Assert.Contains("Span<byte> readbackBytes = readSizeBytes <= HitTestStackReadbackByteLimit", source, StringComparison.Ordinal);
        Assert.Contains("stackalloc byte[readSizeBytes]", source, StringComparison.Ordinal);
        Assert.Contains("ArrayPool<byte>.Shared.Rent(readSizeBytes)", source, StringComparison.Ordinal);
        Assert.Contains("deviceIndex.ResultListBuffer.ReadBytes(readbackBytes);", source, StringComparison.Ordinal);
        Assert.Contains("ArrayPool<byte>.Shared.Return(rentedReadbackBytes);", source, StringComparison.Ordinal);
        Assert.DoesNotContain("byte[] bytes = deviceIndex.ResultBuffer.ReadBytes", source, StringComparison.Ordinal);
        Assert.DoesNotContain("byte[] bytes = deviceIndex.ResultListBuffer.ReadBytes", source, StringComparison.Ordinal);
    }

    [Fact]
    public void HitTestIndexBuilderUsesPooledPrimitiveBuckets()
    {
        string source = File.ReadAllText(FindRepoFile("src", "ProGPU.Vector", "GpuHitTesting.cs")).Replace("\r\n", "\n");

        Assert.Contains("PrimitiveIndexBucket retained = default;", source, StringComparison.Ordinal);
        Assert.Contains("PrimitiveIndexBucket child0 = default;", source, StringComparison.Ordinal);
        Assert.Contains("AddChildPrimitive(ref child0, ref child1, ref child2, ref child3, childIndex, primitiveIndex)", source, StringComparison.Ordinal);
        Assert.Contains("CountNonEmpty(in child0, in child1, in child2, in child3)", source, StringComparison.Ordinal);
        Assert.Contains("int child0NodeIndex = AddChildNodeSlot(in child0);", source, StringComparison.Ordinal);
        Assert.Contains("FillChildNode(child0NodeIndex, 0, in child0, min, max, center, depth);", source, StringComparison.Ordinal);
        Assert.Contains("private struct PrimitiveIndexBucket : IPrimitiveIndexSource, IDisposable", source, StringComparison.Ordinal);
        Assert.Contains("ArrayPool<int>.Shared.Rent(InitialCapacity)", source, StringComparison.Ordinal);
        Assert.Contains("ArrayPool<int>.Shared.Rent(items.Length * 2)", source, StringComparison.Ordinal);
        Assert.Contains("ArrayPool<int>.Shared.Return(items)", source, StringComparison.Ordinal);
        Assert.Contains("retained.Dispose();", source, StringComparison.Ordinal);
        Assert.Contains("child0.Dispose();", source, StringComparison.Ordinal);
        Assert.Contains("var builder = new Builder(primitives, maxDepth, maxPrimitivesPerNode);", source, StringComparison.Ordinal);
        Assert.Contains("builder.AddRootNode(min, max);", source, StringComparison.Ordinal);
        Assert.Contains("private const int MaxPreallocatedNodeCapacity = 65_536;", source, StringComparison.Ordinal);
        Assert.Contains("Nodes = new List<GpuHitTestNode>(EstimateNodeCapacity(primitives.Length, maxPrimitivesPerNode));", source, StringComparison.Ordinal);
        Assert.Contains("PrimitiveIndices = new List<uint>(primitives.Length);", source, StringComparison.Ordinal);
        Assert.Contains("int childIndex = FindContainingChild(primitive.BoundsMin, primitive.BoundsMax, center);", source, StringComparison.Ordinal);
        Assert.Contains("bool fitsLeft = primitiveMax.X <= center.X;", source, StringComparison.Ordinal);
        Assert.Contains("bool fitsBottom = primitiveMin.Y >= center.Y;", source, StringComparison.Ordinal);
        Assert.Contains("new RootPrimitiveIndices(_primitives.Length)", source, StringComparison.Ordinal);
        Assert.Contains("private ref struct Builder", source, StringComparison.Ordinal);
        Assert.Contains("private readonly ReadOnlySpan<GpuHitTestPrimitive> _primitives;", source, StringComparison.Ordinal);
        Assert.Contains("CopySpan(primitives)", source, StringComparison.Ordinal);
        Assert.Contains("ShareOrCopy(previous?.PrimitiveArray, primitives)", source, StringComparison.Ordinal);
        Assert.Contains("ShareOrCopy(previous?.PathSegmentArray, pathSegments)", source, StringComparison.Ordinal);
        Assert.Contains(": CopySpan(values);", source, StringComparison.Ordinal);
        Assert.Contains("CopyList(builder.Nodes)", source, StringComparison.Ordinal);
        Assert.Contains("CopyList(builder.PrimitiveIndices)", source, StringComparison.Ordinal);
        Assert.Contains("private static T[] CopyList<T>(List<T> values)", source, StringComparison.Ordinal);
        Assert.Contains("array[i] = values[i];", source, StringComparison.Ordinal);
        Assert.Contains("private readonly struct RootPrimitiveIndices", source, StringComparison.Ordinal);
        Assert.DoesNotContain("var primitiveArray = primitives.ToArray();", source, StringComparison.Ordinal);
        Assert.DoesNotContain("var pathSegmentArray = pathSegments.ToArray();", source, StringComparison.Ordinal);
        Assert.DoesNotContain("builder.Nodes.ToArray()", source, StringComparison.Ordinal);
        Assert.DoesNotContain("builder.PrimitiveIndices.ToArray()", source, StringComparison.Ordinal);
        Assert.DoesNotContain("new Builder(primitiveArray", source, StringComparison.Ordinal);
        Assert.DoesNotContain("var all = new List<int>(primitiveArray.Length);", source, StringComparison.Ordinal);
        Assert.DoesNotContain("builder.AddNode(min, max, all, depth: 0);", source, StringComparison.Ordinal);
        Assert.DoesNotContain("var retained = new List<int>();", source, StringComparison.Ordinal);
        Assert.DoesNotContain("List<int>? retained", source, StringComparison.Ordinal);
        Assert.DoesNotContain("List<int>? child0", source, StringComparison.Ordinal);
        Assert.DoesNotContain("retained ??= [];", source, StringComparison.Ordinal);
        Assert.DoesNotContain("private readonly struct ListPrimitiveIndices", source, StringComparison.Ordinal);
        Assert.DoesNotContain("new ListPrimitiveIndices(childPrimitives)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("var childPrimitiveLists = new List<int>[4];", source, StringComparison.Ordinal);
        Assert.DoesNotContain("childPrimitiveLists[i] = [];", source, StringComparison.Ordinal);
        Assert.DoesNotContain("new (Vector2 Min, Vector2 Max, List<int> Primitives, int NodeIndex)[childCount]", source, StringComparison.Ordinal);
        Assert.DoesNotContain("childSlots[slot++]", source, StringComparison.Ordinal);
        Assert.DoesNotContain("FindContainingChild(primitive.BoundsMin, primitive.BoundsMax, min, max, center)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("for (int i = 0; i < 4; i++)\n            {\n                var child = GetChildBounds(i, nodeMin, nodeMax, center);", source, StringComparison.Ordinal);
    }

    [Fact]
    public void LineStrokeCachesDirectionAndLengthForGpuHitTesting()
    {
        var primitive = GpuHitTestPrimitive.LineStroke(
            10,
            new Vector2(1f, 2f),
            new Vector2(4f, 6f),
            2f,
            LineGeometryCap.Flat,
            LineGeometryCap.Round);

        Assert.Equal(0.6f, primitive.Data2.X, 6);
        Assert.Equal(0.8f, primitive.Data2.Y, 6);
        Assert.Equal(5f, primitive.Data2.Z, 6);
        Assert.Equal(0f, primitive.Data2.W);
    }

    [Fact]
    public void NativeLineCaptureUsesCanonicalCapsAndPlacement()
    {
        var transform = Matrix4x4.CreateScale(2, 3, 1) * Matrix4x4.CreateTranslation(5, 7, 0);
        for (int start = 0; start < 4; start++)
        for (int end = 0; end < 4; end++)
        {
            var line = GpuHitTestPrimitive.LineStroke(-73, new Vector2(10, 20), new Vector2(30, 40), 4,
                (LineGeometryCap)start, (LineGeometryCap)end, 0, transform);
            float padding = 2 * (start == 1 || end == 1 ? MathF.Sqrt(2) : 1);
            Assert.Equal((10 - padding) * 2 + 5, line.BoundsMin.X);
            Assert.Equal((40 + padding) * 3 + 7, line.BoundsMax.Y);
            Assert.Equal(new Vector4(4, 0, start, end), line.Data1);
            Assert.Equal(MathF.Sqrt(0.5f), line.Data2.X, 6);
            Assert.Equal(MathF.Sqrt(800), line.Data2.Z, 5);
        }
    }

    [Fact]
    public void NativeFullEllipseArcUsesCanonicalStrokeAndAffinePlacement()
    {
        // Paired with native builder scene 9837 (arc and analytic encoders).
        var transform = Matrix4x4.CreateTranslation(4, 6, 0) *
            new Matrix4x4(2, 0.25f, 0, 0, 0.5f, 3, 0, 0, 0, 0, 1, 0, 5, 7, 0, 1);
        var hit = GpuHitTestPrimitive.EllipseStroke(701, new Vector2(-22, 4), new Vector2(42, 36), 3, 0, transform);
        Assert.Equal(new Vector4(-22, 4, 42, 36), hit.Data0);
        Assert.Equal(new Vector4(3, 0, 0, 0), hit.Data1);
        Assert.Equal(new Vector4(10, 20, 1f / 32, 1f / 16), hit.Data2);
        Vector2[] corners = [new(-23.5f, 2.5f), new(43.5f, 2.5f), new(43.5f, 37.5f), new(-23.5f, 37.5f)];
        Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var corner in corners)
        {
            var placed = Vector2.Transform(corner, transform);
            min = Vector2.Min(min, placed); max = Vector2.Max(max, placed);
        }
        Assert.Equal(min, hit.BoundsMin); Assert.Equal(max, hit.BoundsMax);
    }

    [Fact]
    public void DiagonalSquareCapCornersRemainInsideBroadPhaseBounds()
    {
        var line = GpuHitTestPrimitive.LineStroke(1, Vector2.Zero, new Vector2(10), 4,
            LineGeometryCap.Square, LineGeometryCap.Flat);
        float cornerX = -2 * MathF.Sqrt(2);
        Assert.True(line.BoundsMin.X <= cornerX);
        Assert.Equal(GpuHitTestPrimitiveKind.LineStroke, line.Kind);
        Assert.Equal((float)LineGeometryCap.Square, line.Data1.Z);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeCurveCaptureUsesCanonicalPathStrokePayload(bool cubic)
    {
        // Paired with native scene 9840: retain curve segments, not hull fills.
        var maximum = new Vector2(cubic ? 20 : 16, 12);
        var hit = GpuHitTestPrimitive.PathStroke(702, Vector2.Zero, maximum, 0, 1, 2, 0,
            LineGeometryCap.Flat, LineGeometryCap.Flat, Matrix4x4.CreateTranslation(7, 0, 0));
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, hit.Kind);
        Assert.Equal(new Vector4(0, 0, maximum.X, maximum.Y), hit.Data0);
        Assert.Equal(new Vector4(0, 1, 2, 0), hit.Data1);
        Assert.Equal(Vector4.Zero, hit.Data2);
        Assert.Equal(new Vector2(6, -1), hit.BoundsMin);
        Assert.Equal(new Vector2(cubic ? 28 : 24, 13), hit.BoundsMax);
    }

    [Theory]
    [InlineData(PenLineJoin.Miter, 2)]
    [InlineData(PenLineJoin.Bevel, 1)]
    [InlineData(PenLineJoin.Round, 6)]
    public void NativeClosedStrokeCaptureUsesSharedShowcaseJoins(PenLineJoin join, int trianglesPerCorner)
    {
        // Same closed Showcase contour, width and placement as native scene 9814.
        Vector2[] points = [new(0, 40), new(24, 0), new(48, 40)];
        Span<StrokeJoinTriangle> triangles = stackalloc StrokeJoinTriangle[StrokeJoinGeometry.MaxTrianglesPerJoin];
        var transform = Matrix4x4.CreateScale(2, 3, 1) * Matrix4x4.CreateTranslation(5, 7, 0);
        for (int edge = 0; edge < points.Length; edge++)
        {
            Vector2 first = points[edge], corner = points[(edge + 1) % points.Length];
            Vector2 next = points[(edge + 2) % points.Length];
            var line = GpuHitTestPrimitive.LineStroke(-74, first, corner, 2,
                LineGeometryCap.Flat, LineGeometryCap.Flat, 0, transform);
            Assert.Equal(new Vector4(first.X, first.Y, corner.X, corner.Y), line.Data0);
            Assert.Equal(new Vector4(2, 0, 0, 0), line.Data1);
            int count = StrokeJoinGeometry.WriteWpfLineJoin(triangles, join, 2, 10, first, corner, next);
            Assert.Equal(trianglesPerCorner, count);
            if (join == PenLineJoin.Miter && edge == 0)
            {
                // Apex miter extends above the spine by 1 / sin(atan(24/40)).
                float top = MathF.Min(triangles[1].P0.Y, MathF.Min(triangles[1].P1.Y, triangles[1].P2.Y));
                Assert.Equal(-MathF.Sqrt(24 * 24 + 40 * 40) / 24, top, 5);
            }
        }
    }

    [Fact]
    public void EllipseCachesCenterAndInverseRadiiForGpuHitTesting()
    {
        var primitive = GpuHitTestPrimitive.EllipseFill(
            11,
            new Vector2(2f, 4f),
            new Vector2(10f, 20f));

        Assert.Equal(6f, primitive.Data2.X);
        Assert.Equal(12f, primitive.Data2.Y);
        Assert.Equal(0.25f, primitive.Data2.Z, 6);
        Assert.Equal(0.125f, primitive.Data2.W, 6);
    }

    [Fact]
    public void BuildCreatesQuadtreeBroadPhaseNodes()
    {
        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(10, new Vector2(0f, 0f), new Vector2(10f, 10f), Vector2.Zero),
            GpuHitTestPrimitive.RectangleFill(20, new Vector2(90f, 90f), new Vector2(100f, 100f), Vector2.Zero),
            GpuHitTestPrimitive.RectangleFill(30, new Vector2(0f, 90f), new Vector2(10f, 100f), Vector2.Zero),
            GpuHitTestPrimitive.RectangleFill(40, new Vector2(90f, 0f), new Vector2(100f, 10f), Vector2.Zero)
        ];

        var index = GpuHitTestIndex.Build(primitives, maxDepth: 4, maxPrimitivesPerNode: 1);

        Assert.True(index.Nodes.Count > 1);
        Assert.Equal((uint)4, index.Nodes[0].ChildCount);
        Assert.Equal(4, index.PrimitiveIndices.Count);
    }

    [Fact]
    public void TryHitTestPointAppliesPrimitiveInverseTransformOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var transform = Matrix4x4.CreateScale(2f, 2f, 1f) * Matrix4x4.CreateTranslation(10f, 20f, 0f);
        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(42, new Vector2(0f, 0f), new Vector2(10f, 10f), Vector2.Zero, transform)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);

        bool hit = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(20f, 30f), out GpuHitTestResult result);

        Assert.True(hit);
        Assert.Equal(42, result.Id);

        bool outside = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(32f, 30f), out GpuHitTestResult outsideResult);
        Assert.False(outside);
        Assert.False(outsideResult.HasHit);
    }

    [Fact]
    public void RenderCommandCacheClipsBroadPhaseBounds()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PushClip,
            Rect = new Rect(2f, 2f, 3f, 3f)
        }, Matrix4x4.Identity);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(0f, 0f, 10f, 10f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 7);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(new Vector2(2f, 2f), primitive.BoundsMin);
        Assert.Equal(new Vector2(5f, 5f), primitive.BoundsMax);
    }

    [Fact]
    public void RenderCommandCacheAppliesVisualClipScopes()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.PushClip(new Rect(10f, 10f, 20f, 20f), Matrix4x4.CreateTranslation(5f, 0f, 0f));
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(0f, 0f, 100f, 100f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 7);
        builder.PopClip();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(50f, 50f, 10f, 10f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 8);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Collection(
            index.Primitives,
            clipped =>
            {
                Assert.Equal(7, clipped.Id);
                Assert.Equal(new Vector2(15f, 10f), clipped.BoundsMin);
                Assert.Equal(new Vector2(35f, 30f), clipped.BoundsMax);
            },
            unclipped =>
            {
                Assert.Equal(8, unclipped.Id);
                Assert.Equal(new Vector2(50f, 50f), unclipped.BoundsMin);
                Assert.Equal(new Vector2(60f, 60f), unclipped.BoundsMax);
            });
    }

    [Fact]
    public void RenderCommandCacheUsesGlyphRunCommandBoundsWhenAvailable()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawGlyphRun,
            Rect = new Rect(-2f, -7f, 12f, 9f),
            FontSize = 12f,
            GlyphPositions =
            [
                new Vector2(1f, 2f),
                new Vector2(10_000f, 10_000f)
            ]
        }, Matrix4x4.CreateScale(2, 3, 1) * Matrix4x4.CreateTranslation(10, 20, 0), id: 77);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(77, primitive.Id);
        Assert.Equal(GpuHitTestPrimitiveKind.RectangleFill, primitive.Kind);
        Assert.Equal(new Vector2(6f, -1f), primitive.BoundsMin);
        Assert.Equal(new Vector2(30f, 26f), primitive.BoundsMax);
    }

    [Fact]
    public void RenderCommandCacheUsesOnlyRecordedGlyphRunRange()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawGlyphRun,
            FontSize = 12f,
            GlyphPositions =
            [
                new Vector2(-10_000f, -10_000f),
                new Vector2(10f, 20f),
                new Vector2(30f, 40f),
                new Vector2(10_000f, 10_000f)
            ],
            GlyphRangeStart = 1,
            GlyphRangeCount = 2
        }, Matrix4x4.Identity, id: 78);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(78, primitive.Id);
        Assert.Equal(new Vector2(10f, 20f), primitive.BoundsMin);
        Assert.Equal(new Vector2(42f, 52f), primitive.BoundsMax);
    }

    [Fact]
    public void RenderCommandCacheAttachesGeometryClipMetadataToPrimitives()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PushGeometryClip,
            Path = CreateTrianglePath()
        }, Matrix4x4.CreateTranslation(5f, 0f, 0f));
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(0f, 0f, 10f, 10f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 51);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PopGeometryClip
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(51, primitive.Id);
        Assert.Equal(GpuHitTestPrimitiveKind.RectangleFill, primitive.Kind);
        Assert.Equal(new Vector2(5f, 0f), primitive.BoundsMin);
        Assert.Equal(new Vector2(10f, 10f), primitive.BoundsMax);
        Assert.NotEqual(0u, primitive.ClipSegmentCount);
        Assert.True(primitive.ClipStartSegment < index.PathSegments.Count);
    }

    [Fact]
    public void RenderCommandCacheUsesCommandHitTestId()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            HitTestId = 1234,
            Rect = new Rect(0f, 0f, 10f, 10f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(1234, primitive.Id);
    }

    [Fact]
    public void RenderCommandCacheKeepsGeneratedIdsDistinctFromExplicitHitTestIds()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            HitTestId = 1,
            Rect = new Rect(0f, 0f, 10f, 10f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(20f, 0f, 10f, 10f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(40f, 0f, 10f, 10f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Collection(
            index.Primitives,
            explicitPrimitive => Assert.Equal(1, explicitPrimitive.Id),
            firstGenerated => Assert.Equal(2, firstGenerated.Id),
            secondGenerated => Assert.Equal(3, secondGenerated.Id));
    }

    [Fact]
    public void RenderCommandCacheCachesLineStrokeHelperDataForGpuHitTesting()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawLine,
            Pen = new Pen(
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                thickness: 2f,
                startLineCap: PenLineCap.Flat,
                endLineCap: PenLineCap.Round),
            Position = new Vector2(1f, 2f),
            Position2 = new Vector2(4f, 6f)
        }, Matrix4x4.Identity, id: 24);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(24, primitive.Id);
        Assert.Equal(GpuHitTestPrimitiveKind.LineStroke, primitive.Kind);
        Assert.Equal(0.6f, primitive.Data2.X, 6);
        Assert.Equal(0.8f, primitive.Data2.Y, 6);
        Assert.Equal(5f, primitive.Data2.Z, 6);
        Assert.Equal(0f, primitive.Data2.W);
    }

    [Fact]
    public void RenderCommandCacheKeepsPositiveFixedLineWidthInDeviceSpace()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawLine,
            Pen = new Pen(
                new SolidColorBrush(Vector4.One),
                thickness: 12f,
                strokeTransformMode: PenStrokeTransformMode.Fixed),
            Position = new Vector2(10f, 10f),
            Position2 = new Vector2(20f, 10f),
            IsPenThicknessLocal = true
        }, Matrix4x4.CreateScale(4f, 4f, 1f), id: 240);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.LineStroke, primitive.Kind);
        Assert.Equal(new Vector4(40f, 40f, 80f, 40f), primitive.Data0);
        Assert.Equal(12f, primitive.Data1.X);
        Assert.Equal(new Vector2(34f, 34f), primitive.BoundsMin);
        Assert.Equal(new Vector2(86f, 46f), primitive.BoundsMax);
    }

    [Fact]
    public void RenderCommandCacheCachesEllipseHelperDataForGpuHitTesting()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawEllipse,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            Pen = new Pen(new SolidColorBrush(new Vector4(0f, 0f, 0f, 1f)), thickness: 2f),
            Position2 = new Vector2(6f, 12f),
            RadiusX = 4f,
            RadiusY = 8f
        }, Matrix4x4.Identity, id: 25);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Collection(
            index.Primitives,
            fill =>
            {
                Assert.Equal(25, fill.Id);
                Assert.Equal(GpuHitTestPrimitiveKind.EllipseFill, fill.Kind);
                Assert.Equal(6f, fill.Data2.X);
                Assert.Equal(12f, fill.Data2.Y);
                Assert.Equal(0.25f, fill.Data2.Z, 6);
                Assert.Equal(0.125f, fill.Data2.W, 6);
            },
            stroke =>
            {
                Assert.Equal(25, stroke.Id);
                Assert.Equal(GpuHitTestPrimitiveKind.EllipseStroke, stroke.Kind);
                Assert.Equal(6f, stroke.Data2.X);
                Assert.Equal(12f, stroke.Data2.Y);
                Assert.Equal(0.25f, stroke.Data2.Z, 6);
                Assert.Equal(0.125f, stroke.Data2.W, 6);
            });
    }

    [Fact]
    public void RenderCommandCacheCachesCircleAsEllipseHelperDataForGpuHitTesting()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawCircle,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            Pen = new Pen(new SolidColorBrush(new Vector4(0f, 0f, 0f, 1f)), thickness: 2f),
            Position2 = new Vector2(6f, 12f),
            RadiusX = 4f
        }, Matrix4x4.Identity, id: 26);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Collection(
            index.Primitives,
            fill =>
            {
                Assert.Equal(26, fill.Id);
                Assert.Equal(GpuHitTestPrimitiveKind.EllipseFill, fill.Kind);
                Assert.Equal(new Vector2(2f, 8f), fill.BoundsMin);
                Assert.Equal(new Vector2(10f, 16f), fill.BoundsMax);
                Assert.Equal(6f, fill.Data2.X);
                Assert.Equal(12f, fill.Data2.Y);
                Assert.Equal(0.25f, fill.Data2.Z, 6);
                Assert.Equal(0.25f, fill.Data2.W, 6);
            },
            stroke =>
            {
                Assert.Equal(26, stroke.Id);
                Assert.Equal(GpuHitTestPrimitiveKind.EllipseStroke, stroke.Kind);
                Assert.Equal(new Vector2(1f, 7f), stroke.BoundsMin);
                Assert.Equal(new Vector2(11f, 17f), stroke.BoundsMax);
                Assert.Equal(6f, stroke.Data2.X);
                Assert.Equal(12f, stroke.Data2.Y);
                Assert.Equal(0.25f, stroke.Data2.Z, 6);
                Assert.Equal(0.25f, stroke.Data2.W, 6);
            });
    }

    [Fact]
    public void RenderCommandCacheUsesExplicitTextureHitTestId()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawTexture,
            Rect = new Rect(10f, 20f, 30f, 40f)
        }, Matrix4x4.CreateTranslation(5f, 6f, 0f), id: 4321);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(4321, primitive.Id);
        Assert.Equal(GpuHitTestPrimitiveKind.RectangleFill, primitive.Kind);
        Assert.Equal(new Vector2(15f, 26f), primitive.BoundsMin);
        Assert.Equal(new Vector2(45f, 66f), primitive.BoundsMax);
    }

    [Fact]
    public void RenderCommandImagePatchHitsRetainGapsAndLocalTransforms()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawTexture,
            Rect = new Rect(0, 0, 400, 400), // batch culling envelope is not coverage
            TexturePatches = [
                new(new Rect(0, 0, 2, 2), new Rect(0, 0, 4, 6)),
                new(new Rect(0, 0, 2, 2), new Rect(10, 0, 4, 6)),
                new(new Rect(0, 0, 2, 2), new Rect(0, 0, 4, 6), new Matrix3x2(0, 1, -1, 0, 20, 1))]
        }, Matrix4x4.Identity, id: -9);
        var index = builder.BuildIndex();
        Assert.Equal(3, index.Primitives.Count);
        var rotated = index.Primitives[2];
        Assert.Equal(GpuHitTestPrimitiveKind.RectangleFill, rotated.Kind);
        Assert.Equal(new Vector2(14, 1), rotated.BoundsMin);
        Assert.Equal(new Vector2(20, 5), rotated.BoundsMax);
        Assert.Equal(new Vector4(0, 1, -1, 0), rotated.InverseTransform0);
        Assert.All(index.Primitives, item => Assert.Equal(-9, item.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4321)]
    public void ImageHitScopeRetainsDestinationAcrossPackedSnapshots(int commandId)
    {
        var context = new DrawingContext();
        context.Commands.Add(new RenderCommand {
            Type = RenderCommandType.PushClip, IsImageHitTestScope = true,
            Rect = new Rect(10, 20, 30, 40), HitTestId = commandId,
            Transform = Matrix4x4.CreateTranslation(5, 6, 0) });
        context.PushOpacity(0);
        context.PushClip(new Rect(100, 200, 1, 1));
        context.Commands.Add(new RenderCommand {
            Type = RenderCommandType.DrawEllipse,
            Rect = new Rect(0, 0, 1, 1), Brush = new SolidColorBrush(Vector4.One) });
        context.PopClip();
        context.PopOpacity();
        context.PopClip();
        using var picture = context.CreatePictureSnapshot();
        Assert.True(picture.GetCommand(0).IsImageHitTestScope);
        using var builder = new GpuRenderCommandHitTestCacheBuilder();
        for (int i = 0; i < picture.CommandCount; i++)
        {
            var command = picture.GetCommand(i);
            builder.AddCommand(command, command.Transform, id: 4321);
        }
        var hit = Assert.Single(builder.BuildIndex().Primitives);
        Assert.Equal(4321, hit.Id);
        Assert.Equal(GpuHitTestPrimitiveKind.RectangleFill, hit.Kind);
        Assert.Equal(new Vector2(15, 26), hit.BoundsMin);
        Assert.Equal(new Vector2(45, 66), hit.BoundsMax);
        // Empty scopes also retain source image coverage, and internal opacity
        // must not leak to the next source operation.
        builder.AddCommand(picture.GetCommand(0), Matrix4x4.Identity, id: 4322);
        builder.PushClip(new Rect(200, 300, 1, 1), Matrix4x4.Identity);
        builder.PopClip(); // compositor-owned visual clip inside image content
        Assert.Throws<InvalidOperationException>(() => builder.BuildIndex());
        builder.AddCommand(new RenderCommand { Type = RenderCommandType.PopClip }, Matrix4x4.Identity);
        Assert.Equal(2, builder.BuildIndex().Primitives.Count);
        builder.Clear();
        Assert.Empty(builder.BuildIndex().Primitives);
    }

    [Theory]
    [InlineData(false, GpuHitTestPrimitiveKind.RectangleFill)]
    [InlineData(true, GpuHitTestPrimitiveKind.EllipseFill)]
    public void RenderCommandCacheBuildsPrecisePointBatchPrimitives(
        bool round,
        GpuHitTestPrimitiveKind expectedKind)
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPointBatch,
            Brush = new SolidColorBrush(Vector4.One),
            PolylinePoints = [new Vector2(5f, 7f), new Vector2(11f, 13f)],
            RadiusX = 2f,
            IntParam = round ? 1 : 0,
        }, Matrix4x4.CreateTranslation(3f, 4f, 0f), id: 4322);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Collection(
            index.Primitives,
            first =>
            {
                Assert.Equal(4322, first.Id);
                Assert.Equal(expectedKind, first.Kind);
                Assert.Equal(new Vector2(6f, 9f), first.BoundsMin);
                Assert.Equal(new Vector2(10f, 13f), first.BoundsMax);
            },
            second =>
            {
                Assert.Equal(4322, second.Id);
                Assert.Equal(expectedKind, second.Kind);
                Assert.Equal(new Vector2(12f, 15f), second.BoundsMin);
                Assert.Equal(new Vector2(16f, 19f), second.BoundsMax);
            });
    }

    [Fact]
    public void RenderCommandCacheKeepsHairlineBoundsInDeviceSpace()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPointBatch,
            Brush = new SolidColorBrush(Vector4.One),
            PolylinePoints = [new Vector2(4f, 5f)],
            RadiusX = 0f,
            IsEdgeAliased = true,
        }, Matrix4x4.CreateScale(4f, 4f, 1f), id: 4323);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.RectangleFill, primitive.Kind);
        Assert.Equal(new Vector2(16f, 20f), primitive.BoundsMin);
        Assert.Equal(new Vector2(17f, 21f), primitive.BoundsMax);
    }

    [Fact]
    public void RenderCommandCacheConsumesSpanBackedPointBatch()
    {
        var context = new DrawingContext();
        Span<Vector2> source = stackalloc Vector2[1] { new(4f, 5f) };
        context.DrawPointBatch(
            new SolidColorBrush(Vector4.One),
            source,
            radius: 2f,
            round: true);
        RenderCommand command = Assert.Single(context.Commands);
        Assert.Null(command.PolylinePoints);
        using var builder = new GpuRenderCommandHitTestCacheBuilder();

        builder.AddCommand(
            command,
            Matrix4x4.CreateTranslation(3f, 4f, 0f),
            context,
            id: 4324);
        GpuHitTestIndex index = builder.BuildIndex(
            maxDepth: 2,
            maxPrimitivesPerNode: 1);

        GpuHitTestPrimitive primitive = Assert.Single(index.Primitives);
        Assert.Equal(4324, primitive.Id);
        Assert.Equal(GpuHitTestPrimitiveKind.EllipseFill, primitive.Kind);
        Assert.Equal(new Vector2(5f, 7f), primitive.BoundsMin);
        Assert.Equal(new Vector2(9f, 11f), primitive.BoundsMax);
    }

    [Fact]
    public void HairlineArcHitGeometryAdaptsToFramebufferRadius()
    {
        var path = new PathGeometry();
        var figure = new PathFigure(new Vector2(1000f, 0f));
        figure.Segments.Add(new ArcSegment(
            new Vector2(-1000f, 0f),
            new Vector2(1000f, 1000f),
            rotationAngle: 0f,
            isLargeArc: false,
            SweepDirection.Clockwise));
        path.Figures.Add(figure);
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = path,
            Pen = new Pen(
                new SolidColorBrush(Vector4.One),
                Pen.HairlineThickness),
            GeometryCache = RenderCommandGeometryCache.ForPath(path),
            IsPenThicknessLocal = true
        }, Matrix4x4.Identity, id: 4324);

        var index = builder.BuildIndex(
            maxDepth: 2,
            maxPrimitivesPerNode: 1);

        Assert.Single(index.Primitives);
        Assert.True(index.PathSegments.Count > 32);
    }

    [Fact]
    public void RenderCommandCacheBuildsPathPrimitiveSegments()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            HitTestId = 77,
            Path = CreateTrianglePath(),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathFill, primitive.Kind);
        Assert.Equal(77, primitive.Id);
        Assert.Equal(3, index.PathSegments.Count);
    }

    [Fact]
    public void RenderCommandCachePreservesRationalQuadraticPathWeight()
    {
        var path = new PathGeometry();
        var figure = new PathFigure(Vector2.Zero, isClosed: true);
        figure.Segments.Add(new RationalQuadraticBezierSegment(
            new Vector2(6f, 12f),
            new Vector2(12f, 0f),
            0.5f));
        path.Figures.Add(figure);
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            HitTestId = 771,
            Path = path,
            Brush = new SolidColorBrush(Vector4.One)
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(2, index.PathSegments.Count);
        Assert.Equal(4u, index.PathSegments[0].SegmentType);
        Assert.Equal(
            0.5f,
            BitConverter.UInt32BitsToSingle(index.PathSegments[0].Pad0));
    }

    [Fact]
    public void RenderCommandCachePreservesRationalCubicPathWeights()
    {
        var path = new PathGeometry();
        var figure = new PathFigure(Vector2.Zero, isClosed: true);
        figure.Segments.Add(new RationalCubicBezierSegment(
            new Vector2(0f, 12f),
            new Vector2(12f, 12f),
            new Vector2(12f, 0f),
            0.5f,
            1.5f));
        path.Figures.Add(figure);
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            HitTestId = 772,
            Path = path,
            Brush = new SolidColorBrush(Vector4.One)
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(2, index.PathSegments.Count);
        Assert.Equal(5u, index.PathSegments[0].SegmentType);
        Assert.Equal(
            0.5f,
            BitConverter.UInt32BitsToSingle(index.PathSegments[0].Pad0));
        Assert.Equal(
            1.5f,
            BitConverter.UInt32BitsToSingle(index.PathSegments[0].Pad1));
    }

    [Fact]
    public void RenderCommandCacheUsesSharedPathCompilationForGpuHitTesting()
    {
        var compiler = new CountingPathHitTestCompilationCache();
        var builder = new GpuRenderCommandHitTestCacheBuilder(compiler);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            HitTestId = 78,
            Path = CreateTrianglePath(),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(1, compiler.CallCount);
        Assert.Equal(1, compiler.CompileCount);
        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathFill, primitive.Kind);
        Assert.Equal(78, primitive.Id);
        Assert.Equal(3f, primitive.Data1.Y);
        Assert.Equal(3, index.PathSegments.Count);
    }

    [Fact]
    public void RenderCommandCacheUsesPrecompiledPathMetadataWithoutRecompiling()
    {
        var compiler = new CountingPathHitTestCompilationCache();
        var path = CreateTrianglePath();
        compiler.Prewarm(path);
        var builder = new GpuRenderCommandHitTestCacheBuilder(compiler);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            HitTestId = 79,
            Path = path,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(1, compiler.CallCount);
        Assert.Equal(0, compiler.CompileCount);
        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathFill, primitive.Kind);
        Assert.Equal(79, primitive.Id);
        Assert.Equal(3, index.PathSegments.Count);
    }

    [Fact]
    public void RenderCommandCacheBuildsDashedLineAsGpuPathStroke()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawLine,
            HitTestId = 80,
            Position = new Vector2(0f, 0f),
            Position2 = new Vector2(10f, 0f),
            Pen = new Pen(
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                thickness: 2f,
                dashArray: [2.0, 2.0])
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(2, index.Primitives.Count);
        Assert.All(index.Primitives, primitive =>
        {
            Assert.Equal(GpuHitTestPrimitiveKind.LineStroke, primitive.Kind);
            Assert.Equal(80, primitive.Id);
        });
        Assert.Empty(index.PathSegments);
    }

    [Fact]
    public void RenderCommandCacheReusesRecordedDashedLineGeometryCache()
    {
        var context = new DrawingContext();
        var pen = new Pen(
            new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            thickness: 2f,
            dashArray: [2.0, 2.0]);
        context.DrawLine(pen, new Vector2(0f, 0f), new Vector2(10f, 0f));
        var command = Assert.Single(context.Commands);
        Assert.True(command.GeometryCache!.TryGetDashedStrokePath(pen, out var dashedPath, out _));

        var compiler = new CountingPathHitTestCompilationCache();
        compiler.Prewarm(dashedPath);
        var builder = new GpuRenderCommandHitTestCacheBuilder(compiler);

        builder.AddCommand(command, Matrix4x4.Identity, id: 88);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(2, index.Primitives.Count);
        Assert.All(index.Primitives, primitive =>
        {
            Assert.Equal(GpuHitTestPrimitiveKind.LineStroke, primitive.Kind);
            Assert.Equal(88, primitive.Id);
        });
        Assert.Empty(index.PathSegments);
        Assert.Equal(0, compiler.CallCount);
        Assert.Equal(0, compiler.CompileCount);
    }

    [Fact]
    public void RenderCommandCacheBuildsPolylineAsGpuPathStroke()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPolyline,
            HitTestId = 81,
            PolylinePoints =
            [
                new Vector2(0f, 0f),
                new Vector2(10f, 0f),
                new Vector2(10f, 10f)
            ],
            Pen = new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f)
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
        Assert.Equal(81, primitive.Id);
        Assert.Equal(2, index.PathSegments.Count);
    }

    [Fact]
    public void RenderCommandCacheBuildsProviderPolylineAsGpuPathStroke()
    {
        var context = new DrawingContext();
        context.DrawPolyline(
            new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f),
            [
                new Vector2(0f, 0f),
                new Vector2(10f, 0f),
                new Vector2(10f, 10f)
            ]);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(context.Commands[0], Matrix4x4.Identity, context, id: 82);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
        Assert.Equal(82, primitive.Id);
        Assert.Equal(2, index.PathSegments.Count);
    }

    [Fact]
    public void RenderCommandCacheBuildsSplineExtensionAsGpuPathStroke()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawExtension,
            ExtensionId = CompositorBuiltInExtensions.Spline,
            HitTestId = 83,
            PolylinePoints =
            [
                new Vector2(0f, 0f),
                new Vector2(10f, 0f)
            ],
            SplineKnots = [0d, 0d, 1d, 1d],
            SplineDegree = 1,
            Pen = new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f)
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
        Assert.Equal(83, primitive.Id);
        Assert.True(index.PathSegments.Count > 2);
    }

    [Fact]
    public void DrawingContextKeepsSplineRecordingCacheFreeForGpuHitTesting()
    {
        var context = new DrawingContext();
        context.DrawSpline(
            new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f),
            [
                new Vector2(0f, 0f),
                new Vector2(10f, 0f)
            ],
            [0d, 0d, 1d, 1d],
            degree: 1);
        var command = Assert.Single(context.Commands);
        Assert.Null(command.GeometryCache);

        var compiler = new CountingPathHitTestCompilationCache();
        var builder = new GpuRenderCommandHitTestCacheBuilder(compiler);

        builder.AddCommand(command, Matrix4x4.Identity, context, id: 84);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
        Assert.Equal(84, primitive.Id);
        Assert.Equal(1, compiler.CallCount);
        Assert.Equal(1, compiler.CompileCount);
    }

    [Fact]
    public void RenderCommandCacheBuildsProviderSplineFallbackAsGpuPathStroke()
    {
        var context = new DrawingContext();
        context.DrawSpline(
            new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f),
            [
                new Vector2(0f, 0f),
                new Vector2(10f, 0f)
            ],
            [0d, 0d, 1d, 1d],
            degree: 1);
        var command = Assert.Single(context.Commands);
        command.GeometryCache = null;

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(command, Matrix4x4.Identity, context, id: 85);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
        Assert.Equal(85, primitive.Id);
        Assert.True(index.PathSegments.Count > 2);
    }

    [Fact]
    public void RenderCommandCacheBuildsGpuLineSeriesAsGpuPathStroke()
    {
        var context = new DrawingContext();
        context.DrawGpuLineSeries(
            [0f, 0f, 10f, 0f, 10f, 10f],
            pointsCount: 3,
            thickness: 2f,
            new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)));

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(context.Commands[0], Matrix4x4.Identity, context, id: 101);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
        Assert.Equal(101, primitive.Id);
        Assert.Equal(2, index.PathSegments.Count);
    }

    [Fact]
    public void RenderCommandCacheChunksLargeGpuLineSeriesForQuadtreeHitTesting()
    {
        var points = new float[130 * 2];
        for (int i = 0; i < 130; i++)
        {
            points[i * 2] = i;
            points[i * 2 + 1] = 0f;
        }

        var context = new DrawingContext();
        context.DrawGpuLineSeries(
            points,
            pointsCount: 130,
            thickness: 2f,
            new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)));

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(context.Commands[0], Matrix4x4.Identity, context, id: 102);

        var index = builder.BuildIndex(maxDepth: 4, maxPrimitivesPerNode: 1);

        Assert.Equal(2, index.Primitives.Count);
        Assert.All(index.Primitives, primitive =>
        {
            Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
            Assert.Equal(102, primitive.Id);
        });
        Assert.Equal(129, index.PathSegments.Count);
    }

    [Fact]
    public void RenderCommandCacheBuildsStaticGpuLineSeriesFromCachedBuffer()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        float[] points = [0f, 0f, 10f, 0f, 10f, 10f];
        using var buffer = new GpuSeriesBuffer
        {
            CachedInterleaved = points
        };
        buffer.Upload(points, pointsCount: 3);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawExtension,
            ExtensionId = CompositorBuiltInExtensions.GpuLineSeries,
            StaticBuffer = buffer,
            RadiusX = 2f,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            Scale = Vector2.One,
            Translate = Vector2.Zero,
            Transform = Matrix4x4.Identity
        }, Matrix4x4.Identity, id: 103);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
        Assert.Equal(103, primitive.Id);
        Assert.Equal(2, index.PathSegments.Count);
    }

    [Fact]
    public void RenderCommandCacheBuildsGpuScatterSeriesAsGpuEllipseFills()
    {
        var context = new DrawingContext();
        context.DrawGpuScatterSeries(
            [5f, 5f, 20f, 20f],
            pointsCount: 2,
            radius: 2f,
            new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)));

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(context.Commands[0], Matrix4x4.Identity, context, id: 104);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(2, index.Primitives.Count);
        Assert.All(index.Primitives, primitive =>
        {
            Assert.Equal(GpuHitTestPrimitiveKind.EllipseFill, primitive.Kind);
            Assert.Equal(104, primitive.Id);
        });
    }

    [Fact]
    public void RenderCommandCacheBuildsQuadraticBezierAsGpuPathStroke()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawBezier,
            HitTestId = 85,
            Position = new Vector2(0f, 0f),
            Position2 = new Vector2(10f, 0f),
            Position3 = new Vector2(10f, 10f),
            Pen = new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f)
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
        Assert.Equal(85, primitive.Id);
        var segment = Assert.Single(index.PathSegments);
        Assert.Equal(1u, segment.SegmentType);
    }

    [Fact]
    public void RenderCommandCacheBuildsCubicBezierAsGpuPathStroke()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawCubicBezier,
            HitTestId = 86,
            Position = new Vector2(0f, 0f),
            Position2 = new Vector2(10f, 0f),
            Position3 = new Vector2(10f, 10f),
            Position4 = new Vector2(0f, 10f),
            Pen = new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f)
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
        Assert.Equal(86, primitive.Id);
        var segment = Assert.Single(index.PathSegments);
        Assert.Equal(2u, segment.SegmentType);
    }

    [Fact]
    public void RenderCommandCacheBuildsDashedBezierAsGpuPathStroke()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawBezier,
            HitTestId = 87,
            Position = new Vector2(0f, 0f),
            Position2 = new Vector2(10f, 0f),
            Position3 = new Vector2(10f, 10f),
            Pen = new Pen(
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                thickness: 2f,
                dashArray: [2.0, 2.0])
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(3, index.Primitives.Count);
        Assert.All(index.Primitives, primitive =>
        {
            Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
            Assert.Equal(87, primitive.Id);
        });
        Assert.NotEmpty(index.PathSegments);
    }

    [Fact]
    public void DrawingContextDefersQuadraticBezierGeometryUntilGpuHitTesting()
    {
        var context = new DrawingContext();
        context.DrawQuadraticBezier(
            new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f),
            new Vector2(0f, 0f),
            new Vector2(10f, 0f),
            new Vector2(10f, 10f));
        var command = Assert.Single(context.Commands);
        Assert.Null(command.GeometryCache);

        var compiler = new CountingPathHitTestCompilationCache();
        var builder = new GpuRenderCommandHitTestCacheBuilder(compiler);

        builder.AddCommand(command, Matrix4x4.Identity, id: 89);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathStroke, primitive.Kind);
        Assert.Equal(89, primitive.Id);
        Assert.Equal(1, compiler.CallCount);
        Assert.Equal(1, compiler.CompileCount);
    }

    [Fact]
    public void RenderCommandCacheBuildsTriangleAsGpuPathFill()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.FillTriangle,
            HitTestId = 83,
            Position = new Vector2(0f, 0f),
            Position2 = new Vector2(10f, 0f),
            Position3 = new Vector2(0f, 10f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathFill, primitive.Kind);
        Assert.Equal(83, primitive.Id);
        Assert.Equal(3, index.PathSegments.Count);
    }

    [Fact]
    public void RenderCommandCacheBuildsQuadAsRenderedTrianglePathFills()
    {
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.FillQuad,
            HitTestId = 84,
            Position = new Vector2(0f, 0f),
            Position2 = new Vector2(10f, 0f),
            Position3 = new Vector2(2f, 2f),
            Position4 = new Vector2(0f, 10f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(2, index.Primitives.Count);
        Assert.All(index.Primitives, primitive =>
        {
            Assert.Equal(GpuHitTestPrimitiveKind.PathFill, primitive.Kind);
            Assert.Equal(84, primitive.Id);
        });
        Assert.Equal(6, index.PathSegments.Count);
    }

    [Fact]
    public void FillPrimitivesDeferPathAllocationUntilGpuHitTestingIsRequested()
    {
        var brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f));
        var context = new DrawingContext();
        context.FillTriangle(
            brush,
            new Vector2(0f, 0f),
            new Vector2(10f, 0f),
            new Vector2(0f, 10f));
        context.FillQuad(
            brush,
            new Vector2(20f, 0f),
            new Vector2(30f, 0f),
            new Vector2(30f, 10f),
            new Vector2(20f, 10f));

        Assert.All(context.Commands, command => Assert.Null(command.GeometryCache));

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(context.Commands[0], Matrix4x4.Identity, id: 85);
        builder.AddCommand(context.Commands[1], Matrix4x4.Identity, id: 86);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(3, index.Primitives.Count);
        Assert.Equal(9, index.PathSegments.Count);
        Assert.Contains(index.Primitives, primitive => primitive.Id == 85);
        Assert.Equal(2, index.Primitives.Count(primitive => primitive.Id == 86));
    }

    [Fact]
    public void DrawingContextAppendTranslationPreservesLazyPrimitiveGeometry()
    {
        var source = new DrawingContext();
        source.DrawQuadraticBezier(
            new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f),
            new Vector2(0f, 0f),
            new Vector2(10f, 0f),
            new Vector2(10f, 10f));
        Assert.Null(source.Commands[0].GeometryCache);

        var target = new DrawingContext();
        target.Append(source, new Vector2(5f, 6f));

        var translated = Assert.Single(target.Commands);
        Assert.Null(translated.GeometryCache);
        Assert.Equal(new Vector2(5f, 6f), translated.Position);
        Assert.Equal(new Vector2(15f, 6f), translated.Position2);
        Assert.Equal(new Vector2(15f, 16f), translated.Position3);
    }

    [Fact]
    public void RenderCommandCacheSkipsUncompiledPathsInsteadOfAddingBoundsHit()
    {
        var combined = new PathGeometry
        {
            IsCombined = true,
            PathB = PrimitivePathGeometry.CreateRectangle(0f, 0f, 20f, 20f),
            Op = 2
        };

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            HitTestId = 77,
            Path = combined,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Empty(index.Primitives);
        Assert.Empty(index.PathSegments);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuHitTesting()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(0f, 0f, 10f, 10f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.CreateTranslation(20f, 10f, 0f), id: 99);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool hit = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(25f, 15f), out GpuHitTestResult result);

        Assert.True(hit);
        Assert.Equal(99, result.Id);

        bool outside = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(15f, 15f), out _);
        Assert.False(outside);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuPathFillHitTesting()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = CreateTrianglePath(),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.CreateTranslation(10f, 20f, 0f), id: 88);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(
            (float)(uint)FillRule.Nonzero,
            Assert.Single(index.Primitives).Data1.Z);

        bool hit = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(15f, 24f), out GpuHitTestResult result);

        Assert.True(hit);
        Assert.Equal(88, result.Id);

        bool outside = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(19f, 29f), out GpuHitTestResult outsideResult);
        Assert.False(outside);
        Assert.False(outsideResult.HasHit);
        Assert.True(outsideResult.CandidateCount > 0);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuCombinedPathFillHitTesting()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var combined = new PathGeometry
        {
            IsCombined = true,
            PathA = PrimitivePathGeometry.CreateRectangle(0f, 0f, 20f, 20f),
            PathB = PrimitivePathGeometry.CreateRectangle(5f, 5f, 10f, 10f),
            Op = 0
        };
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = combined,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 92);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal(GpuHitTestPrimitiveKind.PathFill, primitive.Kind);
        Assert.True(index.PathSegments.Count > 0);
        Assert.Equal((float)(uint)FillRule.EvenOdd, primitive.Data1.Z);

        bool outerHit = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(2f, 2f), out GpuHitTestResult outerResult);
        bool holeHit = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(10f, 10f), out GpuHitTestResult holeResult);

        Assert.True(outerHit);
        Assert.Equal(92, outerResult.Id);
        Assert.False(holeHit);
        Assert.False(holeResult.HasHit);
        Assert.True(holeResult.CandidateCount > 0);
    }

    [Fact]
    public void RenderCommandCacheUsesCompiledFillRuleForCombinedGeometryClip()
    {
        var combined = new PathGeometry
        {
            IsCombined = true,
            PathA = PrimitivePathGeometry.CreateRectangle(0f, 0f, 20f, 20f),
            PathB = PrimitivePathGeometry.CreateRectangle(5f, 5f, 10f, 10f),
            Op = 0
        };
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PushGeometryClip,
            Path = combined
        }, Matrix4x4.Identity);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(0f, 0f, 20f, 20f),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 93);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PopGeometryClip
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        var primitive = Assert.Single(index.Primitives);
        Assert.Equal((uint)FillRule.EvenOdd, primitive.ClipFillRule);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuPathStrokeHitTesting()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var path = new PathGeometry();
        var figure = new PathFigure(new Vector2(0f, 0f));
        figure.Segments.Add(new LineSegment(new Vector2(20f, 0f)));
        path.Figures.Add(figure);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = path,
            Pen = new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 4f)
        }, Matrix4x4.Identity, id: 89);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool hit = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(10f, 1.5f), out GpuHitTestResult result);

        Assert.True(hit);
        Assert.Equal(89, result.Id);

        bool outside = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(10f, 4f), out GpuHitTestResult outsideResult);
        Assert.False(outside);
        Assert.False(outsideResult.HasHit);
    }

    [Fact]
    public void RenderCommandCacheUsesDashedPathSegmentsForStrokeHitTesting()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var path = new PathGeometry();
        var figure = new PathFigure(new Vector2(0f, 0f));
        figure.Segments.Add(new LineSegment(new Vector2(20f, 0f)));
        path.Figures.Add(figure);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            HitTestId = 91,
            Path = path,
            Pen = new Pen(
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                thickness: 2f,
                dashArray: [2.0, 2.0])
        }, Matrix4x4.Identity);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        Assert.Equal(3, index.Primitives.Count);
        Assert.All(index.Primitives, primitive =>
            Assert.Equal(GpuHitTestPrimitiveKind.LineStroke, primitive.Kind));
        Assert.Empty(index.PathSegments);

        bool dashHit = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(2f, 0f), out GpuHitTestResult dashResult);
        bool gapHit = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(6f, 0f), out GpuHitTestResult gapResult);

        Assert.True(dashHit);
        Assert.Equal(91, dashResult.Id);
        Assert.False(gapHit);
        Assert.False(gapResult.HasHit);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuProviderPolylineStrokeHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var context = new DrawingContext();
        context.DrawPolyline(
            new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f),
            [
                new Vector2(0f, 0f),
                new Vector2(10f, 0f),
                new Vector2(10f, 10f)
            ]);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(context.Commands[0], Matrix4x4.Identity, context, id: 93);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool strokeHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(5f, 0.5f), out GpuHitTestResult result);
        bool boundsOnlyMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(5f, 5f), out GpuHitTestResult missResult);

        Assert.True(strokeHit);
        Assert.Equal(93, result.Id);
        Assert.False(boundsOnlyMiss);
        Assert.False(missResult.HasHit);
        Assert.True(missResult.CandidateCount > 0);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuSplineStrokeHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var context = new DrawingContext();
        context.DrawSpline(
            new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f),
            [
                new Vector2(0f, 0f),
                new Vector2(10f, 0f)
            ],
            [0d, 0d, 1d, 1d],
            degree: 1);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(context.Commands[0], Matrix4x4.Identity, context, id: 99);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool strokeHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(5f, 0.5f), out GpuHitTestResult result);
        bool boundsOnlyMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(5f, 5f), out GpuHitTestResult missResult);

        Assert.True(strokeHit);
        Assert.Equal(99, result.Id);
        Assert.False(boundsOnlyMiss);
        Assert.False(missResult.HasHit);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuLineSeriesStrokeHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var context = new DrawingContext();
        context.DrawGpuLineSeries(
            [0f, 0f, 10f, 0f, 10f, 10f],
            pointsCount: 3,
            thickness: 2f,
            new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)));

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(context.Commands[0], Matrix4x4.Identity, context, id: 105);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool strokeHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(5f, 0.5f), out GpuHitTestResult result);
        bool boundsOnlyMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(5f, 5f), out GpuHitTestResult missResult);

        Assert.True(strokeHit);
        Assert.Equal(105, result.Id);
        Assert.False(boundsOnlyMiss);
        Assert.False(missResult.HasHit);
        Assert.True(missResult.CandidateCount > 0);
    }

    [Fact]
    public void RenderCommandCacheKeepsGpuLineSeriesNullGapsForHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var context = new DrawingContext();
        context.DrawGpuLineSeries(
            [0f, 0f, 10f, 0f, float.NaN, float.NaN, 20f, 0f, 30f, 0f],
            pointsCount: 5,
            thickness: 2f,
            new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)));

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(context.Commands[0], Matrix4x4.Identity, context, id: 106);
        var index = builder.BuildIndex(maxDepth: 3, maxPrimitivesPerNode: 1);

        Assert.Equal(2, index.Primitives.Count);
        Assert.Equal(2, index.PathSegments.Count);

        bool firstSegmentHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(5f, 0.5f), out GpuHitTestResult firstResult);
        bool secondSegmentHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(25f, 0.5f), out GpuHitTestResult secondResult);
        bool gapHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(15f, 0.5f), out GpuHitTestResult gapResult);

        Assert.True(firstSegmentHit);
        Assert.Equal(106, firstResult.Id);
        Assert.True(secondSegmentHit);
        Assert.Equal(106, secondResult.Id);
        Assert.False(gapHit);
        Assert.False(gapResult.HasHit);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuScatterSeriesHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var context = new DrawingContext();
        context.DrawGpuScatterSeries(
            [5f, 5f, 20f, 20f],
            pointsCount: 2,
            radius: 2f,
            new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)));

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(context.Commands[0], Matrix4x4.Identity, context, id: 107);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool markerHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(6f, 5f), out GpuHitTestResult result);
        bool boundsOnlyMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(7f, 7f), out GpuHitTestResult missResult);

        Assert.True(markerHit);
        Assert.Equal(107, result.Id);
        Assert.False(boundsOnlyMiss);
        Assert.False(missResult.HasHit);
        Assert.True(missResult.CandidateCount > 0);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuTriangleFillHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.FillTriangle,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            Position = new Vector2(0f, 0f),
            Position2 = new Vector2(10f, 0f),
            Position3 = new Vector2(0f, 10f)
        }, Matrix4x4.Identity, id: 94);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool fillHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(2f, 2f), out GpuHitTestResult result);
        bool boundsOnlyMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(8f, 8f), out GpuHitTestResult missResult);

        Assert.True(fillHit);
        Assert.Equal(94, result.Id);
        Assert.False(boundsOnlyMiss);
        Assert.False(missResult.HasHit);
        Assert.True(missResult.CandidateCount > 0);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuQuadFillHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.FillQuad,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            Position = new Vector2(0f, 0f),
            Position2 = new Vector2(10f, 0f),
            Position3 = new Vector2(2f, 2f),
            Position4 = new Vector2(0f, 10f)
        }, Matrix4x4.Identity, id: 95);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool fillHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(1f, 1f), out GpuHitTestResult result);
        bool boundsOnlyMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(9f, 1.5f), out GpuHitTestResult missResult);

        Assert.True(fillHit);
        Assert.Equal(95, result.Id);
        Assert.False(boundsOnlyMiss);
        Assert.False(missResult.HasHit);
        Assert.True(missResult.CandidateCount > 0);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuQuadraticBezierStrokeHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawBezier,
            Pen = new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f),
            Position = new Vector2(0f, 0f),
            Position2 = new Vector2(10f, 0f),
            Position3 = new Vector2(10f, 10f)
        }, Matrix4x4.Identity, id: 96);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool strokeHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(7.5f, 2.5f), out GpuHitTestResult result);
        bool boundsOnlyMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(2f, 8f), out GpuHitTestResult missResult);

        Assert.True(strokeHit);
        Assert.Equal(96, result.Id);
        Assert.False(boundsOnlyMiss);
        Assert.False(missResult.HasHit);
        Assert.True(missResult.CandidateCount > 0);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuCubicBezierStrokeHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawCubicBezier,
            Pen = new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f),
            Position = new Vector2(0f, 0f),
            Position2 = new Vector2(10f, 0f),
            Position3 = new Vector2(10f, 10f),
            Position4 = new Vector2(0f, 10f)
        }, Matrix4x4.Identity, id: 97);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool strokeHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(7.5f, 5f), out GpuHitTestResult result);
        bool boundsOnlyMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(0.5f, 5f), out GpuHitTestResult missResult);

        Assert.True(strokeHit);
        Assert.Equal(97, result.Id);
        Assert.False(boundsOnlyMiss);
        Assert.False(missResult.HasHit);
        Assert.True(missResult.CandidateCount > 0);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuCircleHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawCircle,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            Position2 = new Vector2(10f, 10f),
            RadiusX = 5f
        }, Matrix4x4.Identity, id: 98);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool hit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(10f, 10f), out GpuHitTestResult result);
        bool cornerMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(5f, 5f), out GpuHitTestResult missResult);

        Assert.True(hit);
        Assert.Equal(98, result.Id);
        Assert.False(cornerMiss);
        Assert.False(missResult.HasHit);
        Assert.True(missResult.CandidateCount > 0);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuGeometryClipPointHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PushGeometryClip,
            Path = CreateTrianglePath()
        }, Matrix4x4.Identity);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            Rect = new Rect(0f, 0f, 10f, 10f)
        }, Matrix4x4.Identity, id: 108);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PopGeometryClip
        }, Matrix4x4.Identity);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool clippedHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(2f, 2f), out GpuHitTestResult hitResult);
        bool clippedMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(8f, 8f), out GpuHitTestResult missResult);

        Assert.True(clippedHit);
        Assert.Equal(108, hitResult.Id);
        Assert.False(clippedMiss);
        Assert.False(missResult.HasHit);
        Assert.Equal(1u, missResult.CandidateCount);
        Assert.Equal(1u, missResult.PreciseTests);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuNestedGeometryClipPointHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PushGeometryClip,
            Path = CreateTrianglePath()
        }, Matrix4x4.Identity);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PushGeometryClip,
            Path = CreateTranslatedTrianglePath(2f, 2f)
        }, Matrix4x4.Identity);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            Rect = new Rect(0f, 0f, 12f, 12f)
        }, Matrix4x4.Identity, id: 110);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PopGeometryClip
        }, Matrix4x4.Identity);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PopGeometryClip
        }, Matrix4x4.Identity);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);

        bool clippedHit = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(4f, 4f), out GpuHitTestResult hitResult);
        bool clippedMiss = GpuHitTestEngine.TryHitTestPoint(gpu, index, new Vector2(8f, 4f), out GpuHitTestResult missResult);

        Assert.True(clippedHit);
        Assert.Equal(110, hitResult.Id);
        Assert.False(clippedMiss);
        Assert.False(missResult.HasHit);
        Assert.Equal(1u, missResult.CandidateCount);
        Assert.Equal(1u, missResult.PreciseTests);
    }

    [Fact]
    public void RenderCommandCacheFeedsGpuGeometryClipBoundsHitTesting()
    {
        using var gpu = new WgpuContext();
        gpu.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PushGeometryClip,
            Path = CreateTrianglePath()
        }, Matrix4x4.Identity);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            Rect = new Rect(0f, 0f, 10f, 10f)
        }, Matrix4x4.Identity, id: 109);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.PopGeometryClip
        }, Matrix4x4.Identity);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[2];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            gpu,
            index,
            new Vector2(1f, 1f),
            new Vector2(2f, 2f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(109, results[0].Id);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        bool miss = GpuHitTestEngine.TryQueryBoundsAll(
            gpu,
            index,
            new Vector2(8f, 8f),
            new Vector2(9f, 9f),
            results,
            out hitCount,
            out summary);

        Assert.False(miss);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void QueryFamiliesCompileOnlyWhenRequestedAndReuseAfterSwitching(int firstKind)
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        using var cache = new RenderPipelineCache(context);
        var primitive = GpuHitTestPrimitive.RectangleFill(
            42, Vector2.Zero, new Vector2(20), Vector2.Zero);
        using var index = new GpuHitTestDeviceIndex(context, GpuHitTestIndex.Build([primitive]));
        int initialPipelines = context.CachedDeviceComputePipelineCount;
        var results = new GpuHitTestResult[1];

        for (int i = 0; i < 3; i++)
        {
            int kind = (firstKind + i) % 3;
            int count;
            GpuHitTestResult summary;
            bool hit = kind switch
            {
                0 => GpuHitTestEngine.TryHitTestPointAll(context, cache, index,
                    new Vector2(5), results, out count, out summary),
                1 => GpuHitTestEngine.TryQueryBoundsAll(context, cache, index,
                    new Vector2(4), new Vector2(6), results, out count, out summary),
                _ => GpuHitTestEngine.TryQueryEllipseAll(context, cache, index,
                    new Vector2(4), new Vector2(6), results, out count, out summary)
            };
            Assert.True(hit);
            Assert.Equal(1, count);
            Assert.Equal(1U, summary.Hit);
            Assert.Equal(42, results[0].Id);
            Assert.Equal((uint)(kind == 0 ? GpuHitTestIntersectionDetail.NotCalculated :
                GpuHitTestIntersectionDetail.FullyContains), results[0].IntersectionDetail);
            Assert.Equal(initialPipelines + i + 1, context.CachedDeviceComputePipelineCount);
        }

        Assert.True(GpuHitTestEngine.TryHitTestPointAll(context, cache, index,
            new Vector2(5), results, out int repeatCount, out _));
        Assert.Equal(1, repeatCount);
        Assert.Equal(42, results[0].Id);
        Assert.Equal(initialPipelines + 3, context.CachedDeviceComputePipelineCount);
        Assert.True(GpuHitTestEngine.TryHitTestPoint(context, cache, index,
            new Vector2(5), out var point));
        Assert.Equal(42, point.Id);
        Assert.Equal(initialPipelines + 3, context.CachedDeviceComputePipelineCount);
    }

    [Fact]
    public void TryHitTestPointReusesUploadedDeviceIndex()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        using var pipelineCache = new RenderPipelineCache(context);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(11, new Vector2(0f, 0f), new Vector2(20f, 20f), Vector2.Zero)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        using var deviceIndex = new GpuHitTestDeviceIndex(context, index);

        bool first = GpuHitTestEngine.TryHitTestPoint(context, pipelineCache, deviceIndex, new Vector2(10f, 10f), out GpuHitTestResult firstResult);
        bool second = GpuHitTestEngine.TryHitTestPoint(context, pipelineCache, deviceIndex, new Vector2(30f, 30f), out GpuHitTestResult secondResult);

        Assert.True(first);
        Assert.Equal(11, firstResult.Id);
        Assert.False(second);
        Assert.False(secondResult.HasHit);
    }

    [Fact]
    public void TryHitTestPointUsesGpuQuadtreeAndPreciseTesting()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(10, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 0f),
            GpuHitTestPrimitive.EllipseFill(20, new Vector2(25f, 25f), new Vector2(75f, 75f), zIndex: 1f),
            GpuHitTestPrimitive.LineStroke(30, new Vector2(10f, 50f), new Vector2(90f, 50f), 8f, LineGeometryCap.Round, LineGeometryCap.Round, zIndex: 2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 4, maxPrimitivesPerNode: 1);

        bool hit = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(50f, 50f), out GpuHitTestResult result);

        Assert.True(hit);
        Assert.True(result.HasHit);
        Assert.Equal(30, result.Id);
        Assert.Equal(2f, result.ZIndex);
        Assert.True(result.NodesVisited > 0);
        Assert.True(result.CandidateCount > 0);
        Assert.True(result.PreciseTests > 0);
    }

    [Fact]
    public void TryHitTestPointAllReturnsHitsInDescendingZOrder()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        using var pipelineCache = new RenderPipelineCache(context);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(10, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 0f),
            GpuHitTestPrimitive.RectangleFill(20, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 1f),
            GpuHitTestPrimitive.RectangleFill(30, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 4, maxPrimitivesPerNode: 1);
        using var deviceIndex = new GpuHitTestDeviceIndex(context, index);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryHitTestPointAll(
            context,
            pipelineCache,
            deviceIndex,
            new Vector2(50f, 50f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(3, hitCount);
        Assert.Equal(3u, summary.Hit);
        Assert.Equal([30, 20, 10], results.Take(hitCount).Select(result => result.Id).ToArray());
    }

    [Fact]
    public void TryHitTestPointAllReportsTotalHitCountWhenCallerCapacityTruncates()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(10, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 0f),
            GpuHitTestPrimitive.RectangleFill(20, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 1f),
            GpuHitTestPrimitive.RectangleFill(30, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 4, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[2];

        bool hit = GpuHitTestEngine.TryHitTestPointAll(
            context,
            index,
            new Vector2(50f, 50f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(2, hitCount);
        Assert.Equal(3u, summary.Hit);
        Assert.Equal([30, 20], results.Take(hitCount).Select(result => result.Id).ToArray());
    }

    [Fact]
    public void TryHitTestPointAllStoresDistinctIdsAndKeepsHighestZDuplicate()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(20, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 0f),
            GpuHitTestPrimitive.RectangleFill(10, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 1f),
            GpuHitTestPrimitive.RectangleFill(20, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 4, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[2];

        bool hit = GpuHitTestEngine.TryHitTestPointAll(
            context,
            index,
            new Vector2(50f, 50f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(2, hitCount);
        Assert.Equal(3u, summary.Hit);
        Assert.Equal([20, 10], results.Take(hitCount).Select(result => result.Id).ToArray());
        Assert.Equal(2f, results[0].ZIndex);
    }

    [Fact]
    public void TryQueryBoundsAllReturnsIntersectingBroadPhaseHitsInDescendingZOrder()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        using var pipelineCache = new RenderPipelineCache(context);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(10, new Vector2(0f, 0f), new Vector2(10f, 10f), Vector2.Zero, zIndex: 0f),
            GpuHitTestPrimitive.RectangleFill(20, new Vector2(20f, 20f), new Vector2(30f, 30f), Vector2.Zero, zIndex: 2f),
            GpuHitTestPrimitive.RectangleFill(30, new Vector2(40f, 40f), new Vector2(50f, 50f), Vector2.Zero, zIndex: 1f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 4, maxPrimitivesPerNode: 1);
        using var deviceIndex = new GpuHitTestDeviceIndex(context, index);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            pipelineCache,
            deviceIndex,
            new Vector2(5f, 5f),
            new Vector2(25f, 25f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(2, hitCount);
        Assert.Equal(2u, summary.Hit);
        Assert.Equal([20, 10], results.Take(hitCount).Select(result => result.Id).ToArray());
        Assert.Equal(
            [(uint)GpuHitTestIntersectionDetail.Intersects, (uint)GpuHitTestIntersectionDetail.Intersects],
            results.Take(hitCount).Select(result => result.IntersectionDetail).ToArray());
        Assert.Equal(2u, summary.CandidateCount);
        Assert.Equal(2u, summary.PreciseTests);
        Assert.True(summary.NodesVisited > 0);
    }

    [Fact]
    public void TryQueryBoundsAllStoresDistinctIdsAndKeepsHighestZDuplicate()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(20, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 0f),
            GpuHitTestPrimitive.RectangleFill(10, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 1f),
            GpuHitTestPrimitive.RectangleFill(20, new Vector2(0f, 0f), new Vector2(100f, 100f), Vector2.Zero, zIndex: 2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 4, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[2];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(25f, 25f),
            new Vector2(75f, 75f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(2, hitCount);
        Assert.Equal(3u, summary.Hit);
        Assert.Equal([20, 10], results.Take(hitCount).Select(result => result.Id).ToArray());
        Assert.Equal(2f, results[0].ZIndex);
    }

    [Fact]
    public void TryQueryBoundsAllClassifiesRectBoundsIntersectionDetailOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(10, new Vector2(0f, 0f), new Vector2(10f, 10f), Vector2.Zero, zIndex: 0f),
            GpuHitTestPrimitive.RectangleFill(20, new Vector2(20f, 20f), new Vector2(30f, 30f), Vector2.Zero, zIndex: 1f),
            GpuHitTestPrimitive.RectangleFill(30, new Vector2(40f, 40f), new Vector2(50f, 50f), Vector2.Zero, zIndex: 2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 4, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(-5f, -5f),
            new Vector2(45f, 45f),
            results,
            out int hitCount,
            out _);

        Assert.True(hit);
        Assert.Equal(3, hitCount);
        Assert.Equal([30, 20, 10], results.Take(hitCount).Select(result => result.Id).ToArray());
        Assert.Equal(
            [(uint)GpuHitTestIntersectionDetail.Intersects, (uint)GpuHitTestIntersectionDetail.FullyInside, (uint)GpuHitTestIntersectionDetail.FullyInside],
            results.Take(hitCount).Select(result => result.IntersectionDetail).ToArray());

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(2f, 2f),
            new Vector2(4f, 4f),
            results,
            out hitCount,
            out _);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(10, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.FullyContains, results[0].IntersectionDetail);
    }

    [Fact]
    public void TryQueryBoundsAllRejectsRoundedRectangleCornerFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(39, new Vector2(0f, 0f), new Vector2(10f, 10f), new Vector2(4f, 4f))
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(0f, 0f),
            new Vector2(1f, 1f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(0f, 4f),
            new Vector2(1f, 5f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(39, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.FullyContains, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryBoundsAllRejectsRectangleStrokeHoleOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleStroke(
                40,
                new Vector2(0f, 0f),
                new Vector2(10f, 10f),
                Vector2.Zero,
                2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(4f, 4f),
            new Vector2(6f, 6f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(0f, -0.5f),
            new Vector2(1f, 0.5f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(40, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllRejectsQueryBoundsCornerFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(41, new Vector2(9f, 9f), new Vector2(10f, 10f), Vector2.Zero)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(0f, 0f),
            new Vector2(10f, 10f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(0u, summary.CandidateCount);
    }

    [Fact]
    public void TryQueryEllipseAllClassifiesRectangleFillIntersectionDetailOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(42, new Vector2(4f, 4f), new Vector2(6f, 6f), Vector2.Zero, zIndex: 1f),
            GpuHitTestPrimitive.RectangleFill(43, new Vector2(0f, 0f), new Vector2(10f, 10f), Vector2.Zero, zIndex: 0f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(0f, 0f),
            new Vector2(10f, 10f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(2, hitCount);
        Assert.Equal([42, 43], results.Take(hitCount).Select(result => result.Id).ToArray());
        Assert.Equal(
            [(uint)GpuHitTestIntersectionDetail.FullyInside, (uint)GpuHitTestIntersectionDetail.FullyContains],
            results.Take(hitCount).Select(result => result.IntersectionDetail).ToArray());
        Assert.Equal(2u, summary.CandidateCount);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(3f, 3f),
            new Vector2(7f, 7f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(2, hitCount);
        Assert.Equal([42, 43], results.Take(hitCount).Select(result => result.Id).ToArray());
        Assert.Equal(
            [(uint)GpuHitTestIntersectionDetail.FullyInside, (uint)GpuHitTestIntersectionDetail.FullyContains],
            results.Take(hitCount).Select(result => result.IntersectionDetail).ToArray());
        Assert.Equal(2u, summary.CandidateCount);
    }

    [Fact]
    public void TryQueryEllipseAllRejectsEllipseFillQueryBoundsFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.EllipseFill(44, new Vector2(8.5f, 8.5f), new Vector2(9.5f, 9.5f))
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(0f, 0f),
            new Vector2(10f, 10f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllClassifiesSameCenterEllipseFillDetailOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.EllipseFill(45, new Vector2(2f, 2f), new Vector2(8f, 8f), zIndex: 1f),
            GpuHitTestPrimitive.EllipseFill(46, new Vector2(-1f, -1f), new Vector2(11f, 11f), zIndex: 0f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(0f, 0f),
            new Vector2(10f, 10f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(2, hitCount);
        Assert.Equal([45, 46], results.Take(hitCount).Select(result => result.Id).ToArray());
        Assert.Equal(
            [(uint)GpuHitTestIntersectionDetail.FullyInside, (uint)GpuHitTestIntersectionDetail.FullyContains],
            results.Take(hitCount).Select(result => result.IntersectionDetail).ToArray());
        Assert.Equal(2u, summary.CandidateCount);
        Assert.Equal(2u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllRejectsEllipseStrokeHoleOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.EllipseStroke(47, new Vector2(0f, 0f), new Vector2(10f, 10f), strokeThickness: 2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(4.25f, 4.25f),
            new Vector2(5.75f, 5.75f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllRejectsRoundedRectangleCornerFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(54, new Vector2(0f, 0f), new Vector2(10f, 10f), new Vector2(4f, 4f))
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(0f, 0f),
            new Vector2(1f, 1f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllKeepsRoundedRectangleFillOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleFill(55, new Vector2(0f, 0f), new Vector2(10f, 10f), new Vector2(4f, 4f))
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(4f, 4f),
            new Vector2(6f, 6f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(55, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.FullyContains, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllRejectsRectangleStrokeHoleOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleStroke(
                56,
                new Vector2(0f, 0f),
                new Vector2(10f, 10f),
                Vector2.Zero,
                2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(4f, 4f),
            new Vector2(6f, 6f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllKeepsRectangleStrokeOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.RectangleStroke(
                57,
                new Vector2(0f, 0f),
                new Vector2(10f, 10f),
                Vector2.Zero,
                2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(-0.5f, 4f),
            new Vector2(1.5f, 6f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(57, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllRejectsLineStrokeBoundsFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.LineStroke(
                48,
                new Vector2(9.2f, 9.2f),
                new Vector2(9.8f, 9.8f),
                strokeThickness: 1.5f,
                LineGeometryCap.Flat,
                LineGeometryCap.Flat)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(0f, 0f),
            new Vector2(10f, 10f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllKeepsIntersectingLineStrokeOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.LineStroke(
                49,
                new Vector2(5f, -1f),
                new Vector2(5f, 11f),
                strokeThickness: 1f,
                LineGeometryCap.Flat,
                LineGeometryCap.Flat)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(0f, 0f),
            new Vector2(10f, 10f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(49, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllRejectsPathFillDifferenceHoleOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var combined = new PathGeometry
        {
            IsCombined = true,
            PathA = PrimitivePathGeometry.CreateRectangle(0f, 0f, 20f, 20f),
            PathB = PrimitivePathGeometry.CreateRectangle(5f, 5f, 10f, 10f),
            Op = 0
        };
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = combined,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 50);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(8f, 8f),
            new Vector2(12f, 12f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllKeepsIntersectingPathFillOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = CreateTrianglePath(),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 51);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(1f, 1f),
            new Vector2(2f, 2f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(51, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllRejectsPathStrokeBoundsFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = CreateDiagonalLinePath(),
            Pen = new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 1f)
        }, Matrix4x4.Identity, id: 52);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(0f, 9f),
            new Vector2(2f, 11f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryEllipseAllKeepsIntersectingPathStrokeOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = CreateDiagonalLinePath(),
            Pen = new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 1f)
        }, Matrix4x4.Identity, id: 53);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryEllipseAll(
            context,
            index,
            new Vector2(4.5f, 4.5f),
            new Vector2(5.5f, 5.5f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(53, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryBoundsAllRejectsEllipseCornerFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.EllipseFill(20, new Vector2(0f, 0f), new Vector2(10f, 10f))
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(9f, 9f),
            new Vector2(12f, 12f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryBoundsAllClassifiesEllipseRectRegionIntersectionDetailOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.EllipseFill(20, new Vector2(0f, 0f), new Vector2(10f, 10f))
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(7f, 4f),
            new Vector2(12f, 6f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(20, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(4f, 4f),
            new Vector2(6f, 6f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.FullyContains, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(-1f, -1f),
            new Vector2(11f, 11f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.FullyInside, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryBoundsAllRejectsEllipseStrokeHoleOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.EllipseStroke(30, new Vector2(0f, 0f), new Vector2(10f, 10f), strokeThickness: 2f)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(4.5f, 4.5f),
            new Vector2(5.5f, 5.5f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(9.5f, 4.5f),
            new Vector2(10.5f, 5.5f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(30, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryBoundsAllRejectsLineStrokeBoundsFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.LineStroke(
                37,
                new Vector2(0f, 0f),
                new Vector2(10f, 10f),
                1f,
                LineGeometryCap.Flat,
                LineGeometryCap.Flat)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(0f, 9f),
            new Vector2(1f, 10f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(4.9f, 5.2f),
            new Vector2(5.1f, 5.4f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(37, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryBoundsAllRejectsLineStrokeFlatCapFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.LineStroke(
                38,
                new Vector2(0f, 0f),
                new Vector2(10f, 0f),
                2f,
                LineGeometryCap.Flat,
                LineGeometryCap.Flat)
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(-0.9f, -0.2f),
            new Vector2(-0.8f, 0.2f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(0.1f, -0.2f),
            new Vector2(0.2f, 0.2f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(38, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryBoundsAllRejectsPathFillBoundsFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = CreateTrianglePath(),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 40);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(8f, 8f),
            new Vector2(9f, 9f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryBoundsAllClassifiesPathFillRectRegionIntersectionDetailOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = CreateTrianglePath(),
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 41);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(1f, 1f),
            new Vector2(2f, 2f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(41, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.FullyContains, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(9f, 0.25f),
            new Vector2(11f, 0.75f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(41, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Theory]
    [InlineData(false, false, FillRule.Nonzero)]
    [InlineData(true, false, FillRule.Nonzero)]
    [InlineData(false, true, FillRule.Nonzero)]
    [InlineData(true, true, FillRule.Nonzero)]
    [InlineData(false, false, FillRule.EvenOdd)]
    [InlineData(true, false, FillRule.EvenOdd)]
    [InlineData(false, true, FillRule.EvenOdd)]
    [InlineData(true, true, FillRule.EvenOdd)]
    public void PathRegionSampleLanesPreserveFillAndBoundaryAcrossReflections(
        bool reflectX, bool reflectY, FillRule fillRule)
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        var path = CreateTrianglePath();
        path.FillRule = fillRule;
        Matrix4x4 transform = Matrix4x4.CreateScale(reflectX ? -1 : 1, reflectY ? -1 : 1, 1);
        using var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath, Path = path,
            Brush = new SolidColorBrush(Vector4.One)
        }, transform, id: 73);
        var index = builder.BuildIndex();
        var results = new GpuHitTestResult[1];
        // Reflections permute every corner lane and reverse winding. The last
        // case mixes a boundary lane with interior lanes; boundary state is sticky.
        foreach (var (min, max, detail) in new[]
        {
            (new Vector2(1), new Vector2(2), GpuHitTestIntersectionDetail.FullyContains),
            (new Vector2(8), new Vector2(9), GpuHitTestIntersectionDetail.Empty),
            (new Vector2(4), new Vector2(6), GpuHitTestIntersectionDetail.Intersects),
            (Vector2.Zero, new Vector2(2), GpuHitTestIntersectionDetail.Intersects)
        })
        {
            var a = Vector2.Transform(min, transform);
            var b = Vector2.Transform(max, transform);
            bool hit = GpuHitTestEngine.TryQueryBoundsAll(context, index,
                Vector2.Min(a, b), Vector2.Max(a, b), results, out int count, out _);
            Assert.Equal(detail != GpuHitTestIntersectionDetail.Empty, hit);
            Assert.Equal(hit ? 1 : 0, count);
            if (hit)
            {
                Assert.Equal(73, results[0].Id);
                Assert.Equal((uint)detail, results[0].IntersectionDetail);
            }
            foreach (var corner in new[] { min, new Vector2(max.X, min.Y), max, new Vector2(min.X, max.Y) })
                Assert.Equal(corner.X + corner.Y <= 10,
                    GpuHitTestEngine.TryHitTestPoint(context, index, Vector2.Transform(corner, transform), out _));
        }
    }

    [Fact]
    public void TryQueryBoundsAllRejectsPathStrokeBoundsFalsePositiveOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var path = CreateDiagonalLinePath();
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = path,
            Pen = new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 1f)
        }, Matrix4x4.Identity, id: 42);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(0f, 9f),
            new Vector2(1f, 10f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(4.9f, 5.2f),
            new Vector2(5.1f, 5.4f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(42, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.Intersects, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryQueryBoundsAllRejectsCombinedPathDifferenceHoleOnGpu()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        var combined = new PathGeometry
        {
            IsCombined = true,
            PathA = PrimitivePathGeometry.CreateRectangle(0f, 0f, 20f, 20f),
            PathB = PrimitivePathGeometry.CreateRectangle(5f, 5f, 10f, 10f),
            Op = 0
        };
        var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawPath,
            Path = combined,
            Brush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f))
        }, Matrix4x4.Identity, id: 93);
        var index = builder.BuildIndex(maxDepth: 2, maxPrimitivesPerNode: 1);
        var results = new GpuHitTestResult[4];

        bool hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(8f, 8f),
            new Vector2(9f, 9f),
            results,
            out int hitCount,
            out GpuHitTestResult summary);

        Assert.False(hit);
        Assert.Equal(0, hitCount);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);

        Array.Clear(results);
        hit = GpuHitTestEngine.TryQueryBoundsAll(
            context,
            index,
            new Vector2(1f, 1f),
            new Vector2(2f, 2f),
            results,
            out hitCount,
            out summary);

        Assert.True(hit);
        Assert.Equal(1, hitCount);
        Assert.Equal(93, results[0].Id);
        Assert.Equal((uint)GpuHitTestIntersectionDetail.FullyContains, results[0].IntersectionDetail);
        Assert.Equal(1u, summary.CandidateCount);
        Assert.Equal(1u, summary.PreciseTests);
    }

    [Fact]
    public void TryHitTestPointRejectsEllipseCornerAfterBroadPhaseCandidate()
    {
        using var context = new WgpuContext();
        context.Initialize(null);

        GpuHitTestPrimitive[] primitives =
        [
            GpuHitTestPrimitive.EllipseFill(20, new Vector2(0f, 0f), new Vector2(10f, 10f))
        ];
        var index = GpuHitTestIndex.Build(primitives, maxDepth: 2, maxPrimitivesPerNode: 1);

        bool hit = GpuHitTestEngine.TryHitTestPoint(context, index, new Vector2(9f, 9f), out GpuHitTestResult result);

        Assert.False(hit);
        Assert.False(result.HasHit);
        Assert.Equal(1u, result.CandidateCount);
        Assert.Equal(1u, result.PreciseTests);
    }

    private static PathGeometry CreateTrianglePath()
    {
        var path = new PathGeometry();
        var figure = new PathFigure(new Vector2(0f, 0f), isClosed: true);
        figure.Segments.Add(new LineSegment(new Vector2(10f, 0f)));
        figure.Segments.Add(new LineSegment(new Vector2(0f, 10f)));
        path.Figures.Add(figure);
        return path;
    }

    private static PathGeometry CreateTranslatedTrianglePath(float x, float y)
    {
        return CreateTrianglePath().CreateTransformed(Matrix4x4.CreateTranslation(x, y, 0f));
    }

    private static PathGeometry CreateDiagonalLinePath()
    {
        var path = new PathGeometry();
        var figure = new PathFigure(new Vector2(0f, 0f));
        figure.Segments.Add(new LineSegment(new Vector2(10f, 10f)));
        path.Figures.Add(figure);
        return path;
    }

    private static string FindRepoFile(params string[] pathParts)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            string candidate = Path.Combine(new[] { directory.FullName }.Concat(pathParts).ToArray());
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"Could not locate {Path.Combine(pathParts)}.");
    }

    private sealed class CountingPathHitTestCompilationCache : IPathHitTestCompilationCache
    {
        private readonly Dictionary<PathGeometry, CachedPathData> _cache = new();

        public int CallCount { get; private set; }
        public int CompileCount { get; private set; }

        public void Prewarm(PathGeometry path)
        {
            _cache[path] = Compile(path);
        }

        public bool TryGetCompiledHitTestPath(
            PathGeometry path,
            out GpuPathRecord[] records,
            out GpuPathSegment[] segments,
            out float localMinX,
            out float localMinY,
            out float localMaxX,
            out float localMaxY)
        {
            CallCount++;
            if (!_cache.TryGetValue(path, out var cached))
            {
                CompileCount++;
                cached = Compile(path);
                _cache[path] = cached;
            }

            records = cached.Records;
            segments = cached.Segments;
            localMinX = cached.LocalMinX;
            localMinY = cached.LocalMinY;
            localMaxX = cached.LocalMaxX;
            localMaxY = cached.LocalMaxY;
            return segments.Length != 0;
        }

        private static CachedPathData Compile(PathGeometry path)
        {
            var (records, segments) = PathAtlas.CompilePath(
                path,
                out float localMinX,
                out float localMinY,
                out float localMaxX,
                out float localMaxY);
            return new CachedPathData(records, segments, localMinX, localMinY, localMaxX, localMaxY);
        }

        private readonly record struct CachedPathData(
            GpuPathRecord[] Records,
            GpuPathSegment[] Segments,
            float LocalMinX,
            float LocalMinY,
            float LocalMaxX,
            float LocalMaxY);
    }
}
