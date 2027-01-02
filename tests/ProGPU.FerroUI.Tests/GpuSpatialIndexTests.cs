using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using ProGPU.Compute;
using ProGPU.Scene;
using ProGPU.Vector;
using Xunit;

namespace ProGPU.FerroUI.Tests;

public sealed class GpuSpatialIndexTests
{
    [Fact]
    public void EmbeddedWgslShaderLoadsWithAllComputeEntryPointsAndExactAbiStructSizes()
    {
        string wgsl = GpuSpatialIndexShaderSource.Source;
        Assert.False(string.IsNullOrWhiteSpace(wgsl));
        Assert.Contains("fn cs_compute_morton(", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn cs_refit_bvh_leaves(", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn cs_build_tiled_grid_count(", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn cs_build_tiled_grid_scatter(", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn cs_query_point_batch(", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn cs_query_point_grid_batch(", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn cs_query_marquee(", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn cs_query_radius_snap(", wgsl, StringComparison.Ordinal);

        Assert.Equal(32, Unsafe.SizeOf<SpatialEntity>());
        Assert.Equal(16, Unsafe.SizeOf<SpatialEntitySpan>());
        Assert.Equal(48, Unsafe.SizeOf<SpatialSegment>());
        Assert.Equal(32, Unsafe.SizeOf<SpatialBvhNode>());
        Assert.Equal(64, Unsafe.SizeOf<SpatialGroupInstance>());
        Assert.Equal(32, Unsafe.SizeOf<SpatialHitResult>());
    }

    [Fact]
    public void FiftyThousandEntitiesSubMillisecondPickingAndUnlimitedCellDensity()
    {
        using var index = new GpuSpatialIndex();
        const int gridCols = 250;
        const int gridRows = 200; // 50,000 distributed entities
        const int stackedCount = 200; // > 64 entities in a single cell!

        var entities = new SpatialEntity[gridCols * gridRows + stackedCount];
        for (int i = 0; i < stackedCount; i++)
        {
            entities[i] = new SpatialEntity(
                new Vector2(5f, 5f),
                new Vector2(15f, 15f),
                entityId: (uint)(100_000 + i),
                ownerId: 9,
                zOrder: (uint)i,
                kind: SpatialEntityKind.Rect);
        }

        int cursor = stackedCount;
        for (int row = 0; row < gridRows; row++)
        {
            for (int col = 0; col < gridCols; col++)
            {
                float x = 100f + col * 12f;
                float y = 100f + row * 12f;
                uint id = (uint)(row * gridCols + col + 1);
                entities[cursor++] = new SpatialEntity(
                    new Vector2(x, y),
                    new Vector2(x + 8f, y + 8f),
                    entityId: id,
                    ownerId: 1,
                    zOrder: 10,
                    kind: SpatialEntityKind.Rect);
            }
        }

        index.UploadEntities(entities);
        index.BuildOrRefit(refitOnly: false, enableTiledGrid: true);

        var stats = index.GetStats();
        Assert.Equal(entities.Length, stats.EntityCount);
        Assert.Equal(2 * entities.Length - 1, stats.BvhNodeCount);
        Assert.True(stats.GridWidth > 0 && stats.GridHeight > 0);
        Assert.Equal(1, stats.BlasGeneration);

        // Verify all 200 overlapping entities in one cell are preserved (no 64-item cap) and Z-sorted.
        var allHits = new List<SpatialHitResult>();
        int hitCount = index.QueryPointAll(new Vector2(10f, 10f), allHits);
        Assert.Equal(stackedCount, hitCount);
        Assert.Equal(100_000u + stackedCount - 1u, allHits[0].EntityId);
        Assert.Equal(100_000u, allHits[^1].EntityId);

        // Verify sub-millisecond single-point picking over 50k+ entities.
        var sw = Stopwatch.StartNew();
        const int probes = 200;
        var hoverPts = new Vector2[probes];
        var hoverOut = new SpatialHitResult[probes];
        for (int i = 0; i < probes; i++)
        {
            int col = (i * 31) % gridCols;
            int row = (i * 17) % gridRows;
            hoverPts[i] = new Vector2(100f + col * 12f + 4f, 100f + row * 12f + 4f);
        }
        index.QueryHoverBatch(hoverPts, hoverOut);
        sw.Stop();

        double avgMs = sw.Elapsed.TotalMilliseconds / probes;
        Assert.True(avgMs < 1.0, $"Expected sub-millisecond point pick on 50k+ entities, got {avgMs:F4} ms");
        for (int i = 0; i < probes; i++)
        {
            int col = (i * 31) % gridCols;
            int row = (i * 17) % gridRows;
            uint expectedId = (uint)(row * gridCols + col + 1);
            Assert.True(hoverOut[i].IsHit);
            Assert.Equal(expectedId, hoverOut[i].EntityId);
        }

        // Incremental refit preserves entity count and advances BlasGeneration.
        index.BuildOrRefit(refitOnly: true, enableTiledGrid: true);
        Assert.Equal(2, index.GetStats().BlasGeneration);
    }

    [Fact]
    public void MarqueeWindowVsCrossingSupportsUnlimitedCapacityAndEllipses()
    {
        using var index = new GpuSpatialIndex();
        var entities = new List<SpatialEntity>(502);
        for (uint i = 0; i < 500; i++)
        {
            float x = (i % 25) * 10f;
            float y = (i / 25) * 10f;
            entities.Add(new SpatialEntity(
                new Vector2(x, y),
                new Vector2(x + 6f, y + 6f),
                entityId: i + 1,
                ownerId: 1,
                zOrder: i,
                kind: SpatialEntityKind.Rect));
        }
        // Straddles right boundary x=250.
        entities.Add(new SpatialEntity(
            new Vector2(240f, 0f),
            new Vector2(280f, 10f),
            entityId: 9999,
            ownerId: 1,
            zOrder: 999,
            kind: SpatialEntityKind.Rect));

        index.UploadEntities(entities.ToArray());
        index.BuildOrRefit();

        var windowResults = new List<SpatialHitResult>();
        int windowTotal = index.QueryMarquee(
            new Vector2(-1f, -1f),
            new Vector2(250f, 210f),
            SpatialMarqueeMode.Window,
            windowResults);
        Assert.Equal(500, windowTotal);
        Assert.Equal(500, windowResults.Count);
        Assert.DoesNotContain(windowResults, r => r.EntityId == 9999);

        var crossingResults = new List<SpatialHitResult>();
        int crossingTotal = index.QueryMarquee(
            new Vector2(-1f, -1f),
            new Vector2(250f, 210f),
            SpatialMarqueeMode.Crossing,
            crossingResults);
        Assert.Equal(501, crossingTotal);
        Assert.Equal(501, crossingResults.Count);
        Assert.Contains(crossingResults, r => r.EntityId == 9999);

        // Partial maxResults reports true total while capping returned list.
        var capped = new List<SpatialHitResult>();
        int cappedTotal = index.QueryMarquee(
            new Vector2(-1f, -1f),
            new Vector2(250f, 210f),
            SpatialMarqueeMode.Crossing,
            capped,
            maxResults: 50);
        Assert.Equal(501, cappedTotal);
        Assert.Equal(50, capped.Count);
    }

    [Fact]
    public void CubicBezierWirePickingMarqueeAndRadiusSnapAreAnalyticallyExact()
    {
        using var index = new GpuSpatialIndex();
        var wire = new SpatialEntity(
            new Vector2(0f, 0f),
            new Vector2(100f, 100f),
            entityId: 42,
            ownerId: 7,
            zOrder: 15,
            kind: SpatialEntityKind.CubicBezier,
            flags: SpatialEntityFlags.HasSegments,
            categoryMask: 1u << 8);
        var span = new SpatialEntitySpan(firstSegment: 0, segmentCount: 1, strokeHalfWidth: 2f);
        var seg = SpatialSegment.CreateCubicBezier(
            new Vector2(0f, 0f),
            new Vector2(40f, 100f),
            new Vector2(60f, 100f),
            new Vector2(100f, 0f),
            entityIndex: 0,
            halfWidth: 2f);

        index.UploadEntities([wire], [span], [seg]);
        index.BuildOrRefit();

        // Apex at t=0.5 is (50, 75).
        Assert.True(index.QueryPoint(new Vector2(50f, 75f), out var hit, pickTolerance: 1f));
        Assert.Equal(42u, hit.EntityId);
        Assert.True(hit.Distance < 0.05f);

        // Hollow interior under curve misses.
        Assert.False(index.QueryPoint(new Vector2(50f, 20f), out _, pickTolerance: 1f));

        // Category mask filters properly.
        Assert.True(index.QueryPoint(new Vector2(50f, 75f), out _, pickTolerance: 1f, filterMask: 1u << 8));
        Assert.False(index.QueryPoint(new Vector2(50f, 75f), out _, pickTolerance: 1f, filterMask: 1u << 9));

        // Marquee Crossing at apex vs empty hollow, and exact Window around true cubic extrema (y <= 76).
        var marqueeHits = new List<SpatialHitResult>();
        Assert.Equal(1, index.QueryMarquee(new Vector2(45f, 70f), new Vector2(55f, 80f), SpatialMarqueeMode.Crossing, marqueeHits));
        Assert.Equal(0, index.QueryMarquee(new Vector2(40f, 10f), new Vector2(60f, 30f), SpatialMarqueeMode.Crossing, marqueeHits));
        Assert.Equal(1, index.QueryMarquee(new Vector2(-1f, -1f), new Vector2(101f, 76f), SpatialMarqueeMode.Window, marqueeHits));

        // Radius snap from (50, 85) with radius 15 snaps to apex (50, 75).
        Assert.True(index.QueryRadiusSnap(new Vector2(50f, 85f), 15f, out var snap));
        Assert.Equal(42u, snap.EntityId);
        Assert.InRange(snap.Distance, 9.9f, 10.1f);
        Assert.InRange(snap.HitX, 49.9f, 50.1f);
        Assert.InRange(snap.HitY, 74.9f, 75.1f);
    }

    [Fact]
    public void CameraInverseInvarianceAndTlasGroupRefitDoNotRebuildBlas()
    {
        using var index = new GpuSpatialIndex();
        var entities = new[]
        {
            new SpatialEntity(new Vector2(0f, 0f), new Vector2(10f, 10f), entityId: 1, ownerId: 1, zOrder: 1, kind: SpatialEntityKind.Rect),
            new SpatialEntity(new Vector2(0f, 0f), new Vector2(20f, 20f), entityId: 100, ownerId: 9, zOrder: 5, kind: SpatialEntityKind.Rect, flags: SpatialEntityFlags.GroupLocal)
        };
        var spans = new[]
        {
            SpatialEntitySpan.Empty,
            new SpatialEntitySpan(0, 0, 0f, groupIndex: 0)
        };
        index.UploadEntities(entities, spans);
        index.RefitGroupTlas(
            groupId: 7,
            ownerId: 9,
            zOrder: 5,
            flags: SpatialGroupFlags.Active,
            firstEntity: 1,
            entityCount: 1,
            worldTransform: Matrix3x2.CreateTranslation(100f, 50f));
        index.BuildOrRefit();

        long blasGenBefore = index.GetStats().BlasGeneration;
        long tlasGenBefore = index.GetStats().TlasGeneration;

        // Zoom 4x and pan (+30, -20) without rebuilding index.
        var camera = Matrix3x2.CreateScale(4f) * Matrix3x2.CreateTranslation(30f, -20f);
        Assert.True(Matrix3x2.Invert(camera, out var invCamera));
        var screenPt = Vector2.Transform(new Vector2(110f, 60f), camera);
        Assert.True(index.QueryPoint(screenPt, out var camHit, inverseCamera: invCamera));
        Assert.Equal(100u, camHit.EntityId);
        Assert.Equal(blasGenBefore, index.GetStats().BlasGeneration);

        // Move and scale TLAS group WITHOUT rebuilding BLAS!
        index.RefitGroupTlas(
            groupId: 7,
            ownerId: 9,
            zOrder: 5,
            flags: SpatialGroupFlags.Active,
            firstEntity: 1,
            entityCount: 1,
            worldTransform: Matrix3x2.CreateScale(2f) * Matrix3x2.CreateTranslation(500f, 300f));

        var afterStats = index.GetStats();
        Assert.Equal(blasGenBefore, afterStats.BlasGeneration);
        Assert.Equal(tlasGenBefore + 1, afterStats.TlasGeneration);

        Assert.False(index.QueryPoint(new Vector2(110f, 60f), out _));
        Assert.True(index.QueryPoint(new Vector2(535f, 335f), out var movedHit));
        Assert.Equal(100u, movedHit.EntityId);
    }

    [Fact]
    public void GpuRenderCommandHitTestCacheBuilderIndexesGpuTransformedCommandsInWorldSpace()
    {
        var white = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f));
        using var builder = new GpuRenderCommandHitTestCacheBuilder();

        // 1. World-space GPU-transformed command (default CameraView -> identity world space).
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(10f, 20f, 30f, 40f),
            Brush = white,
            HitTestId = 501,
            UseGpuTransforms = true
        }, Matrix4x4.Identity);

        // 2. GPU-transformed command with explicit CameraView (2x scale + (100, 50) translate).
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(0f, 0f, 10f, 10f),
            Brush = white,
            HitTestId = 502,
            UseGpuTransforms = true,
            CameraView = Matrix4x4.CreateScale(2f, 2f, 1f) * Matrix4x4.CreateTranslation(100f, 50f, 0f)
        }, Matrix4x4.Identity);

        // 3. Singular CameraView must still be rejected cleanly (no ghost hit).
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(0f, 0f, 10f, 10f),
            Brush = white,
            HitTestId = 503,
            UseGpuTransforms = true,
            CameraView = Matrix4x4.CreateScale(0f, 1f, 1f)
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex();
        Assert.Equal(2, index.Primitives.Count);
        Assert.Equal(501, index.Primitives[0].Id);
        Assert.Equal(502, index.Primitives[1].Id);
        Assert.Equal(new Vector2(100f, 50f), index.Primitives[1].BoundsMin);
        Assert.Equal(new Vector2(120f, 70f), index.Primitives[1].BoundsMax);
    }

    [Fact]
    public void DxfStaticBufferExposesDirectSpatialHitTestHoverMarqueeAndSnapQueries()
    {
        var spatial = new GpuSpatialIndex();
        var entities = new[]
        {
            new SpatialEntity(new Vector2(0f, 0f), new Vector2(100f, 0f), entityId: 11, ownerId: 1, zOrder: 1, kind: SpatialEntityKind.Line, flags: SpatialEntityFlags.HasSegments),
            new SpatialEntity(new Vector2(150f, 50f), new Vector2(250f, 150f), entityId: 22, ownerId: 2, zOrder: 2, kind: SpatialEntityKind.Arc, flags: SpatialEntityFlags.HasSegments)
        };
        var spans = new[]
        {
            new SpatialEntitySpan(0, 1, strokeHalfWidth: 1.5f),
            new SpatialEntitySpan(1, 1, strokeHalfWidth: 1.5f)
        };
        var segments = new[]
        {
            SpatialSegment.CreateLine(new Vector2(0f, 0f), new Vector2(100f, 0f), entityIndex: 0, halfWidth: 1.5f),
            SpatialSegment.CreateArc(new Vector2(200f, 100f), new Vector2(50f, 50f), 0f, MathF.Tau, 0f, entityIndex: 1, halfWidth: 1.5f)
        };
        spatial.UploadEntities(entities, spans, segments);
        spatial.BuildOrRefit();

        using var staticBuffer = DxfStaticBuffer.CreateWithSpatialIndex(spatial);
        Assert.Same(spatial, staticBuffer.SpatialIndex);

        // Point pick on line and circle circumference.
        Assert.True(staticBuffer.HitTestPoint(new Vector2(50f, 0.5f), out var lineHit, pickTolerance: 1f));
        Assert.Equal(11u, lineHit.EntityId);
        Assert.True(staticBuffer.QueryHover(new Vector2(250f, 100f), out var circleHit, pickTolerance: 1f));
        Assert.Equal(22u, circleHit.EntityId);

        // Viewport zoom/pan inverse transform via UpdateViewport.
        staticBuffer.UpdateViewport(Matrix4x4.Identity, zoom: 2f, pan: new Vector2(20f, 10f), center: Vector2.Zero, screenCenter: Vector2.Zero);
        Assert.True(staticBuffer.HitTestPoint(new Vector2(50f * 2f + 20f, 0f * 2f + 10f), out var zoomedHit, pickTolerance: 2f, useViewportInverse: true));
        Assert.Equal(11u, zoomedHit.EntityId);

        // Marquee Window vs Crossing.
        var results = new List<SpatialHitResult>();
        Assert.Equal(1, staticBuffer.QueryMarquee(new Rect(-5f, -5f, 110f, 10f), SpatialMarqueeMode.Window, results));
        Assert.Equal(11u, results[0].EntityId);
        Assert.Equal(2, staticBuffer.QueryMarquee(new Rect(-5f, -5f, 200f, 120f), SpatialMarqueeMode.Crossing, results));

        // Snap to circle circumference from (260, 100) within radius 15 -> snaps to (250, 100), distance ~10.
        Assert.True(staticBuffer.QuerySnap(new Vector2(260f, 100f), radius: 15f, out var snapHit));
        Assert.Equal(22u, snapHit.EntityId);
        Assert.InRange(snapHit.Distance, 9.5f, 10.5f);
    }
}
