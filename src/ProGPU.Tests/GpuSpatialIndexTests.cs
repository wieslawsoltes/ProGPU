using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using netDxf;
using netDxf.Entities;
using netDxf.Tables;
using ProGPU.Compute;
using ProGPU.Dxf;
using ProGPU.Scene;
using ProGPU.Vector;
using Xunit;
using Vector2 = System.Numerics.Vector2;
using Vector4 = System.Numerics.Vector4;

namespace ProGPU.Tests;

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
        const int gridRows = 200;
        const int stackedCount = 200;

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

        var allHits = new List<SpatialHitResult>();
        Assert.Equal(stackedCount, index.QueryPointAll(new Vector2(10f, 10f), allHits));
        Assert.Equal(100_000u + stackedCount - 1u, allHits[0].EntityId);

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
        Assert.True(sw.Elapsed.TotalMilliseconds / probes < 1.0);
    }

    [Fact]
    public void MarqueeWindowVsCrossingSupportsUnlimitedCapacity()
    {
        using var index = new GpuSpatialIndex();
        var entities = new List<SpatialEntity>(501);
        for (uint i = 0; i < 500; i++)
        {
            float x = (i % 25) * 10f;
            float y = (i / 25) * 10f;
            entities.Add(new SpatialEntity(new Vector2(x, y), new Vector2(x + 6f, y + 6f), i + 1, 1, i, SpatialEntityKind.Rect));
        }
        entities.Add(new SpatialEntity(new Vector2(240f, 0f), new Vector2(280f, 10f), 9999, 1, 999, SpatialEntityKind.Rect));
        index.UploadEntities(entities.ToArray());
        index.BuildOrRefit();

        var results = new List<SpatialHitResult>();
        Assert.Equal(500, index.QueryMarquee(new Vector2(-1f, -1f), new Vector2(250f, 210f), SpatialMarqueeMode.Window, results));
        Assert.DoesNotContain(results, r => r.EntityId == 9999);
        Assert.Equal(501, index.QueryMarquee(new Vector2(-1f, -1f), new Vector2(250f, 210f), SpatialMarqueeMode.Crossing, results));
        Assert.Contains(results, r => r.EntityId == 9999);
    }

    [Fact]
    public void CameraInverseInvarianceAndTlasGroupRefitDoNotRebuildBlas()
    {
        using var index = new GpuSpatialIndex();
        index.UploadEntities(
            [
                new SpatialEntity(new Vector2(0f, 0f), new Vector2(10f, 10f), 1, 1, 1, SpatialEntityKind.Rect),
                new SpatialEntity(new Vector2(0f, 0f), new Vector2(20f, 20f), 100, 9, 5, SpatialEntityKind.Rect, SpatialEntityFlags.GroupLocal)
            ],
            [SpatialEntitySpan.Empty, new SpatialEntitySpan(0, 0, 0f, groupIndex: 0)]);
        index.RefitGroupTlas(7, 9, 5, SpatialGroupFlags.Active, 1, 1, Matrix3x2.CreateTranslation(100f, 50f));
        index.BuildOrRefit();

        long blasGen = index.GetStats().BlasGeneration;
        var camera = Matrix3x2.CreateScale(4f) * Matrix3x2.CreateTranslation(30f, -20f);
        Assert.True(Matrix3x2.Invert(camera, out var invCamera));
        Assert.True(index.QueryPoint(Vector2.Transform(new Vector2(110f, 60f), camera), out var hit, inverseCamera: invCamera));
        Assert.Equal(100u, hit.EntityId);

        index.RefitGroupTlas(7, 9, 5, SpatialGroupFlags.Active, 1, 1, Matrix3x2.CreateScale(2f) * Matrix3x2.CreateTranslation(500f, 300f));
        Assert.Equal(blasGen, index.GetStats().BlasGeneration);
        Assert.True(index.QueryPoint(new Vector2(535f, 335f), out var movedHit));
        Assert.Equal(100u, movedHit.EntityId);
    }

    [Fact]
    public void GpuRenderCommandHitTestCacheBuilderIndexesGpuTransformedCommandsInWorldSpace()
    {
        var white = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f));
        using var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(10f, 20f, 30f, 40f),
            Brush = white,
            HitTestId = 501,
            UseGpuTransforms = true
        }, Matrix4x4.Identity);
        builder.AddCommand(new RenderCommand
        {
            Type = RenderCommandType.DrawRect,
            Rect = new Rect(0f, 0f, 10f, 10f),
            Brush = white,
            HitTestId = 502,
            UseGpuTransforms = true,
            CameraView = Matrix4x4.CreateScale(2f, 2f, 1f) * Matrix4x4.CreateTranslation(100f, 50f, 0f)
        }, Matrix4x4.Identity);

        var index = builder.BuildIndex();
        Assert.Equal(2, index.Primitives.Count);
        Assert.Equal(501, index.Primitives[0].Id);
        Assert.Equal(502, index.Primitives[1].Id);
        Assert.Equal(new Vector2(100f, 50f), index.Primitives[1].BoundsMin);
        Assert.Equal(new Vector2(120f, 70f), index.Primitives[1].BoundsMax);
    }

    [Fact]
    public void DxfDocumentRendererBuildsDeterministicSpatialIndexForLinesPolylinesCirclesArcsAndSplines()
    {
        var doc = new DxfDocument();
        var layerGeo = new Layer("Geometry");
        var layerHidden = new Layer("HiddenLayer");
        doc.Layers.Add(layerGeo);
        doc.Layers.Add(layerHidden);

        // 1. Line from (0,0) to (100,0)
        doc.AddEntity(new Line(new netDxf.Vector2(0, 0), new netDxf.Vector2(100, 0)) { Layer = layerGeo });
        // 2. Circle centered at (200, 100), radius 50
        doc.AddEntity(new Circle(new netDxf.Vector2(200, 100), 50) { Layer = layerGeo });
        // 3. Arc centered at (400, 0), radius 40, 0..90 deg
        doc.AddEntity(new Arc(new netDxf.Vector2(400, 0), 40, 0, 90) { Layer = layerGeo });
        // 4. Closed LwPolyline square [500..540, 0..40]
        doc.AddEntity(new LwPolyline(new[]
        {
            new LwPolylineVertex(500, 0),
            new LwPolylineVertex(540, 0),
            new LwPolylineVertex(540, 40),
            new LwPolylineVertex(500, 40)
        }, isClosed: true) { Layer = layerGeo });
        // 5. Cubic spline (0,200) -> (40,300) -> (60,300) -> (100,200)
        doc.AddEntity(new Spline(new List<SplineVertex>
        {
            new(new netDxf.Vector2(0, 200)),
            new(new netDxf.Vector2(40, 300)),
            new(new netDxf.Vector2(60, 300)),
            new(new netDxf.Vector2(100, 200))
        }) { Layer = layerGeo });
        // 6. Entity on excluded layer
        doc.AddEntity(new Line(new netDxf.Vector2(-50, -50), new netDxf.Vector2(-10, -50)) { Layer = layerHidden });

        var activeLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Geometry" };
        using var staticBuffer = DxfDocumentRenderer.BuildStaticSpatialBuffer(doc, activeLayers: activeLayers, defaultStrokeHalfWidth: 1.5f);
        Assert.NotNull(staticBuffer.SpatialIndex);
        Assert.Equal(5, staticBuffer.SpatialIndex!.GetStats().EntityCount);

        // Deterministic IDs across repeated builds
        using var secondIndex = DxfDocumentRenderer.BuildSpatialIndex(doc, activeLayers: activeLayers, defaultStrokeHalfWidth: 1.5f);

        // Pick line midpoint
        Assert.True(staticBuffer.HitTestPoint(new Vector2(50f, 0f), out var lineHit, pickTolerance: 1f));
        Assert.True(secondIndex.QueryPoint(new Vector2(50f, 0f), out var lineHit2, pickTolerance: 1f));
        Assert.Equal(lineHit.EntityId, lineHit2.EntityId);

        // Pick circle circumference vs hollow center
        Assert.True(staticBuffer.HitTestPoint(new Vector2(250f, 100f), out var circleHit, pickTolerance: 1f));
        Assert.NotEqual(lineHit.EntityId, circleHit.EntityId);
        Assert.False(staticBuffer.HitTestPoint(new Vector2(200f, 100f), out _, pickTolerance: 1f));

        // Pick arc at 45 deg
        float arcX = 400f + 40f * MathF.Cos(MathF.PI * 0.25f);
        float arcY = 40f * MathF.Sin(MathF.PI * 0.25f);
        Assert.True(staticBuffer.HitTestPoint(new Vector2(arcX, arcY), out var arcHit, pickTolerance: 1.5f));
        Assert.NotEqual(circleHit.EntityId, arcHit.EntityId);

        // Pick polyline edge
        Assert.True(staticBuffer.HitTestPoint(new Vector2(520f, 40f), out var polyHit, pickTolerance: 1f));
        Assert.NotEqual(arcHit.EntityId, polyHit.EntityId);

        // Pick spline apex (50, 275)
        Assert.True(staticBuffer.HitTestPoint(new Vector2(50f, 275f), out var splineHit, pickTolerance: 1.5f));
        Assert.NotEqual(polyHit.EntityId, splineHit.EntityId);

        // Excluded layer entity must not be picked
        Assert.False(staticBuffer.HitTestPoint(new Vector2(-30f, -50f), out _, pickTolerance: 5f));

        // Marquee Window selects only fully contained entities; Crossing picks partially intersected circle too.
        var marquee = new List<SpatialHitResult>();
        int winCount = staticBuffer.QueryMarquee(new Rect(-5f, -5f, 110f, 10f), SpatialMarqueeMode.Window, marquee);
        Assert.Equal(1, winCount);
        Assert.Equal(lineHit.EntityId, marquee[0].EntityId);

        int crossCount = staticBuffer.QueryMarquee(new Rect(-5f, -5f, 170f, 120f), SpatialMarqueeMode.Crossing, marquee);
        Assert.Equal(2, crossCount);

        // Radius snap to circle circumference
        Assert.True(staticBuffer.QuerySnap(new Vector2(260f, 100f), radius: 15f, out var snap));
        Assert.Equal(circleHit.EntityId, snap.EntityId);
        Assert.InRange(snap.Distance, 9.5f, 10.5f);
    }
}
