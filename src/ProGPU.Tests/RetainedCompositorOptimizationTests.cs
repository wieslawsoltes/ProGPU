using System;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Backend.Native;
using ProGPU.Scene;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class RetainedCompositorOptimizationTests
{
    private sealed class CountingRectVisual : Visual
    {
        public int RenderCount { get; private set; }
        public Vector4 Color { get; set; } = new(1f, 0.2f, 0.1f, 1f);
        public int RectRepeats { get; init; } = 1;
        public Rect? OverrideLocalBounds { get; init; }

        public override Rect? LocalRenderBounds =>
            OverrideLocalBounds ?? (Size.X > 0f && Size.Y > 0f ? new Rect(Vector2.Zero, Size) : null);

        public override void OnRender(DrawingContext context)
        {
            RenderCount++;
            var brush = new SolidColorBrush(Color);
            for (int i = 0; i < RectRepeats; i++)
            {
                float inset = MathF.Min(i * 0.5f, MathF.Min(Size.X, Size.Y) * 0.25f);
                context.DrawRectangle(
                    brush,
                    null,
                    new Rect(inset, inset, MathF.Max(1f, Size.X - inset * 2f), MathF.Max(1f, Size.Y - inset * 2f)));
            }
        }
    }

    [Fact]
    public void PlacementOnlyMutationsPreserveOwnSubtreeContentVersionAndBumpParent()
    {
        var root = new ContainerVisual { Size = new Vector2(200, 200) };
        var card = new ContainerVisual { Size = new Vector2(80, 60) };
        var child = new CountingRectVisual { Size = new Vector2(40, 20) };
        card.AddChild(child);
        root.AddChild(card);

        long rootSub0 = root.SubtreeContentVersion;
        long cardSub0 = card.SubtreeContentVersion;
        long cardChange0 = card.ChangeVersion;

        card.Offset = new Vector2(12, 24);
        card.Transform = Matrix4x4.CreateTranslation(5, 7, 0);
        card.Opacity = 0.8f;

        Assert.True(card.ChangeVersion > cardChange0);
        Assert.Equal(cardSub0, card.SubtreeContentVersion);
        Assert.True(root.SubtreeContentVersion > rootSub0);

        // Mutating a descendant DOES bump card's SubtreeContentVersion.
        child.Offset = new Vector2(3, 4);
        Assert.True(card.SubtreeContentVersion > cardSub0);

        long cardSub1 = card.SubtreeContentVersion;
        card.Size = new Vector2(90, 60);
        Assert.True(card.SubtreeContentVersion > cardSub1);
    }

    [Fact]
    public unsafe void CachedLayerDoesNotReRasterizeOnOffsetOrOpacityOnlyChange()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            EnableAutoLayerCache = false
        };
        using var context = new WgpuContext();
        context.Initialize(null);
        using var compositor = new Compositor(context, TextureFormat.Rgba8Unorm, options)
        {
            ClearColor = new Vector4(0f, 0f, 0f, 1f)
        };
        using var target = new GpuTexture(
            context, 128, 128, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "CachedLayerTarget");
        var root = new ContainerVisual { Size = new Vector2(128, 128) };
        var layer = new ContainerVisual
        {
            Size = new Vector2(40, 40),
            Offset = new Vector2(10, 10),
            CacheAsLayer = true
        };
        var child = new CountingRectVisual
        {
            Size = new Vector2(40, 40),
            Color = new Vector4(0f, 1f, 0f, 1f)
        };
        layer.AddChild(child);
        root.AddChild(layer);

        compositor.RenderScene(root, 128, 128, 128, 128, 1f, target.ViewPtr);
        Assert.Equal(1, child.RenderCount);

        // Moving the cached layer must NOT re-rasterize child content.
        layer.Offset = new Vector2(50, 40);
        compositor.RenderScene(root, 128, 128, 128, 128, 1f, target.ViewPtr);
        Assert.Equal(1, child.RenderCount);

        byte[] pixels = target.ReadPixels();
        AssertPixelApprox(pixels, 128, 70, 60, 0, 255, 0, 255);
        AssertPixelNotGreen(pixels, 128, 20, 20);

        // Invalidating child content MUST re-rasterize the layer.
        child.Color = new Vector4(0f, 0f, 1f, 1f);
        child.Invalidate();
        compositor.RenderScene(root, 128, 128, 128, 128, 1f, target.ViewPtr);
        Assert.Equal(2, child.RenderCount);
        pixels = target.ReadPixels();
        AssertPixelApprox(pixels, 128, 70, 60, 0, 0, 255, 255);
    }

    [Fact]
    public unsafe void AutoLayerCachePromotesTranslatingSubtreeWithExactPixelsAndInvalidatesOnContentChange()
    {
        var cachedOpts = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            EnableAutoLayerCache = true,
            AutoLayerCacheMinStableFrames = 4,
            AutoLayerCacheBudgetBytes = 8L * 1024 * 1024
        };
        var refOpts = cachedOpts with { EnableAutoLayerCache = false };

        using var context = new WgpuContext();
        context.Initialize(null);
        using var cachedComp = new Compositor(context, TextureFormat.Rgba8Unorm, cachedOpts)
        {
            ClearColor = new Vector4(0.05f, 0.05f, 0.05f, 1f)
        };
        using var refComp = new Compositor(context, TextureFormat.Rgba8Unorm, refOpts)
        {
            ClearColor = new Vector4(0.05f, 0.05f, 0.05f, 1f)
        };
        using var cachedTarget = new GpuTexture(
            context, 160, 160, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "AutoLayerCachedTarget");
        using var refTarget = new GpuTexture(
            context, 160, 160, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "AutoLayerRefTarget");

        static (ContainerVisual Root, ContainerVisual Card, CountingRectVisual Leaf) BuildTree()
        {
            var root = new ContainerVisual { Size = new Vector2(160, 160) };
            var card = new ContainerVisual { Size = new Vector2(48, 48), Offset = new Vector2(10, 10) };
            var leaf = new CountingRectVisual
            {
                Size = new Vector2(48, 48),
                RectRepeats = 6,
                Color = new Vector4(0.9f, 0.3f, 0.2f, 1f)
            };
            card.AddChild(leaf);
            root.AddChild(card);
            return (root, card, leaf);
        }

        var (cRoot, cCard, cLeaf) = BuildTree();
        var (rRoot, rCard, rLeaf) = BuildTree();

        // First 3 frames must NOT promote (protects static 1-3 frame pixel tests).
        for (int f = 0; f < 3; f++)
        {
            cCard.Offset = new Vector2(10 + f * 4, 10 + f * 2);
            rCard.Offset = cCard.Offset;
            cachedComp.RenderScene(cRoot, 160, 160, 160, 160, 1f, cachedTarget.ViewPtr);
            refComp.RenderScene(rRoot, 160, 160, 160, 160, 1f, refTarget.ViewPtr);
            Assert.Equal(0, cachedComp.AutoLayerCacheEntryCount);
        }

        // Frame 4 (4th stable frame with >= 2 translation changes) promotes.
        cCard.Offset = new Vector2(22, 16);
        rCard.Offset = cCard.Offset;
        cachedComp.RenderScene(cRoot, 160, 160, 160, 160, 1f, cachedTarget.ViewPtr);
        refComp.RenderScene(rRoot, 160, 160, 160, 160, 1f, refTarget.ViewPtr);
        Assert.Equal(1, cachedComp.AutoLayerCacheEntryCount);
        Assert.True(cachedComp.AutoLayerCacheCurrentBytes > 0);

        // Frame 5 hits the auto-layer cache cleanly and matches uncached pixels!
        cCard.Offset = new Vector2(40, 32);
        rCard.Offset = cCard.Offset;
        cachedComp.RenderScene(cRoot, 160, 160, 160, 160, 1f, cachedTarget.ViewPtr);
        refComp.RenderScene(rRoot, 160, 160, 160, 160, 1f, refTarget.ViewPtr);
        Assert.Equal(1, cachedComp.LastFrameAutoLayerCacheHits);
        AssertPixelsMatch(refTarget.ReadPixels(), cachedTarget.ReadPixels(), tolerance: 2);

        // Content change immediately invalidates cached texture.
        cLeaf.Color = new Vector4(0.1f, 0.8f, 0.9f, 1f);
        rLeaf.Color = cLeaf.Color;
        cLeaf.Invalidate();
        rLeaf.Invalidate();
        cachedComp.RenderScene(cRoot, 160, 160, 160, 160, 1f, cachedTarget.ViewPtr);
        refComp.RenderScene(rRoot, 160, 160, 160, 160, 1f, refTarget.ViewPtr);
        Assert.Equal(0, cachedComp.LastFrameAutoLayerCacheHits);
        AssertPixelsMatch(refTarget.ReadPixels(), cachedTarget.ReadPixels(), tolerance: 2);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(4u)]
    public unsafe void RenderSceneRetainedPreservesOutsideDamageAndClearsDamagedRegion(uint sampleCount)
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = sampleCount,
            EnableAutoLayerCache = false
        };
        using var context = new WgpuContext();
        context.Initialize(null);
        using var compositor = new Compositor(context, TextureFormat.Rgba8Unorm, options);
        compositor.ClearColor = new Vector4(0.1f, 0.1f, 0.2f, 1f);
        using var targetA = new GpuTexture(
            context, 128, 128, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "Swapchain A");
        using var targetB = new GpuTexture(
            context, 128, 128, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "Swapchain B");

        var root = new ContainerVisual { Size = new Vector2(128, 128) };
        var left = new CountingRectVisual
        {
            Offset = new Vector2(8, 8),
            Size = new Vector2(40, 40),
            ClipBounds = new Rect(0, 0, 40, 40),
            Color = new Vector4(1f, 0f, 0f, 1f)
        };
        var right = new CountingRectVisual
        {
            Offset = new Vector2(72, 72),
            Size = new Vector2(40, 40),
            ClipBounds = new Rect(0, 0, 40, 40),
            Color = new Vector4(0f, 1f, 0f, 1f)
        };
        root.AddChild(left);
        root.AddChild(right);

        // Frame 1: Full draw into target A.
        compositor.RenderSceneRetained(root, 128, 128, 128, 128, 1f, targetA.ViewPtr, damageRect: null, forceFullRedraw: true);
        byte[] frame1 = targetA.ReadPixels();
        AssertPixelApprox(frame1, 128, 24, 24, 255, 0, 0, 255);
        AssertPixelApprox(frame1, 128, 92, 92, 0, 255, 0, 255);

        // Frame 2: Change ONLY right tile to blue and render into a DIFFERENT swapchain texture (target B)
        // with DamageRect covering only the right tile! Left tile must be preserved & culled!
        int leftRendersBefore = left.RenderCount;
        right.Color = new Vector4(0f, 0f, 1f, 1f);
        right.Invalidate();
        compositor.RenderSceneRetained(
            root, 128, 128, 128, 128, 1f, targetB.ViewPtr,
            damageRect: new Rect(72, 72, 40, 40), forceFullRedraw: false);

        Assert.Equal(leftRendersBefore, left.RenderCount);
        byte[] frame2 = targetB.ReadPixels();
        // Unchanged left tile preserved on targetB even though targetB was never drawn before!
        AssertPixelApprox(frame2, 128, 24, 24, 255, 0, 0, 255);
        // Damaged right tile updated cleanly to blue!
        AssertPixelApprox(frame2, 128, 92, 92, 0, 0, 255, 255);

        // Frame 3: Hide right tile completely and damage only right rect -> must clear back to ClearColor!
        right.IsVisible = false;
        compositor.RenderSceneRetained(
            root, 128, 128, 128, 128, 1f, targetA.ViewPtr,
            damageRect: new Rect(72, 72, 40, 40), forceFullRedraw: false);
        byte[] frame3 = targetA.ReadPixels();
        AssertPixelApprox(frame3, 128, 24, 24, 255, 0, 0, 255);
        AssertPixelApprox(frame3, 128, 92, 92, 26, 26, 51, 255, tolerance: 3);

        // Frame 4: Multi-rect disjoint damage updates two corners with a single final resolve/blit.
        left.Color = new Vector4(1f, 1f, 0f, 1f);
        left.Invalidate();
        right.IsVisible = true;
        right.Color = new Vector4(0f, 1f, 1f, 1f);
        right.Invalidate();
        ReadOnlySpan<Rect> disjoint = [new Rect(8, 8, 40, 40), new Rect(72, 72, 40, 40)];
        compositor.RenderSceneRetained(
            root, 128, 128, 128, 128, RenderTargetViewport.Full(128, 128), 1f, targetB.ViewPtr,
            disjoint, forceFullRedraw: false);
        byte[] frame4 = targetB.ReadPixels();
        AssertPixelApprox(frame4, 128, 24, 24, 255, 255, 0, 255);
        AssertPixelApprox(frame4, 128, 92, 92, 0, 255, 255, 255);
    }

    [Fact]
    public unsafe void DeferredGpuHitTestIndexBuildsLazilyOnQueryAndMatchesEagerResults()
    {
        static ContainerVisual BuildScene(out CountingRectVisual left, out CountingRectVisual right)
        {
            var root = new ContainerVisual { Size = new Vector2(128, 128) };
            left = new CountingRectVisual
            {
                Offset = new Vector2(10, 10),
                Size = new Vector2(36, 36),
                Color = new Vector4(1f, 0f, 0f, 1f),
                HitTestId = 101
            };
            right = new CountingRectVisual
            {
                Offset = new Vector2(74, 74),
                Size = new Vector2(36, 36),
                Color = new Vector4(0f, 1f, 0f, 1f),
                HitTestId = 202
            };
            root.AddChild(left);
            root.AddChild(right);
            return root;
        }

        var eagerOptions = CompositorOptions.Default with
        {
            EnableGpuHitTesting = true,
            DeferGpuHitTestIndexToQuery = false,
            PrimarySampleCount = 1,
            EnableAutoLayerCache = false
        };
        var deferredOptions = eagerOptions with
        {
            DeferGpuHitTestIndexToQuery = true
        };

        using var context = new WgpuContext();
        context.Initialize(null);
        using var eagerComp = new Compositor(context, TextureFormat.Rgba8Unorm, eagerOptions)
        {
            ClearColor = new Vector4(0f, 0f, 0f, 1f)
        };
        using var deferredComp = new Compositor(context, TextureFormat.Rgba8Unorm, deferredOptions)
        {
            ClearColor = new Vector4(0f, 0f, 0f, 1f)
        };
        using var eagerTarget = new GpuTexture(
            context, 128, 128, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "EagerHitTarget");
        using var deferredTarget = new GpuTexture(
            context, 128, 128, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "DeferredHitTarget");

        var eagerRoot = BuildScene(out _, out _);
        var deferredRoot = BuildScene(out var deferredLeft, out var deferredRight);

        eagerComp.RenderScene(eagerRoot, 128, 128, 128, 128, 1f, eagerTarget.ViewPtr);
        deferredComp.RenderScene(deferredRoot, 128, 128, 128, 128, 1f, deferredTarget.ViewPtr);
        AssertPixelsMatch(eagerTarget.ReadPixels(), deferredTarget.ReadPixels(), tolerance: 0);

        Assert.True(eagerComp.TryHitTestPoint(new Vector2(24, 24), out var eagerLeftHit));
        Assert.True(deferredComp.TryHitTestPoint(new Vector2(24, 24), out var deferredLeftHit));
        Assert.Equal(eagerLeftHit.Hit, deferredLeftHit.Hit);
        Assert.Equal(eagerLeftHit.Id, deferredLeftHit.Id);
        Span<GpuHitTestResult> leftHits = stackalloc GpuHitTestResult[8];
        Assert.True(deferredComp.TryHitTestPointAll(new Vector2(24, 24), leftHits, out int leftHitCount, out _));
        Assert.True(ContainsHitId(leftHits.Slice(0, leftHitCount), 101));

        Assert.True(eagerComp.TryHitTestPoint(new Vector2(90, 90), out var eagerRightHit));
        Assert.True(deferredComp.TryHitTestPoint(new Vector2(90, 90), out var deferredRightHit));
        Assert.Equal(eagerRightHit.Hit, deferredRightHit.Hit);
        Assert.Equal(eagerRightHit.Id, deferredRightHit.Id);
        Span<GpuHitTestResult> rightHits = stackalloc GpuHitTestResult[8];
        Assert.True(deferredComp.TryHitTestPointAll(new Vector2(90, 90), rightHits, out int rightHitCount, out _));
        Assert.True(ContainsHitId(rightHits.Slice(0, rightHitCount), 202));

        // Move right tile and re-render; deferred index must reflect the new position on query.
        deferredRight.Offset = new Vector2(74, 14);
        deferredComp.RenderScene(deferredRoot, 128, 128, 128, 128, 1f, deferredTarget.ViewPtr);
        Span<GpuHitTestResult> movedHits = stackalloc GpuHitTestResult[8];
        Assert.True(deferredComp.TryHitTestPointAll(new Vector2(90, 28), movedHits, out int movedHitCount, out var movedSummary));
        Assert.NotEqual(0u, movedSummary.Hit);
        Assert.True(ContainsHitId(movedHits.Slice(0, movedHitCount), 202));
        Assert.NotNull(deferredComp.LastHitTestIndex);
        Assert.True(deferredLeft.RenderCount >= 1);
    }

    [Fact]
    public unsafe void SubtreeLocalBoundsCullsOffDamageContainersDuringPartialRetainedRender()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = true,
            DeferGpuHitTestIndexToQuery = true,
            PrimarySampleCount = 1,
            EnableAutoLayerCache = false
        };
        using var context = new WgpuContext();
        context.Initialize(null);
        using var compositor = new Compositor(context, TextureFormat.Rgba8Unorm, options)
        {
            ClearColor = new Vector4(0.1f, 0.1f, 0.1f, 1f)
        };
        using var target = new GpuTexture(
            context, 128, 128, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc | TextureUsage.TextureBinding,
            "SubtreeCullTarget");

        var root = new ContainerVisual { Size = new Vector2(128, 128) };
        var leftContainer = new ContainerVisual { Offset = new Vector2(8, 8) };
        var leftTile = new CountingRectVisual
        {
            Size = new Vector2(32, 32),
            Color = new Vector4(1f, 0f, 0f, 1f)
        };
        leftContainer.AddChild(leftTile);

        var rightContainer = new ContainerVisual { Offset = new Vector2(80, 80) };
        var rightTile = new CountingRectVisual
        {
            Size = new Vector2(32, 32),
            Color = new Vector4(0f, 1f, 0f, 1f)
        };
        rightContainer.AddChild(rightTile);

        root.AddChild(leftContainer);
        root.AddChild(rightContainer);

        // Cold full render renders both containers.
        compositor.RenderSceneRetained(root, 128, 128, 128, 128, 1f, target.ViewPtr, damageRect: null);
        Assert.Equal(1, leftTile.RenderCount);
        Assert.Equal(1, rightTile.RenderCount);

        // Partial damage covering only rightContainer must skip leftContainer in O(1) without re-rendering leftTile.
        rightTile.Color = new Vector4(0f, 0f, 1f, 1f);
        rightTile.Invalidate();
        compositor.RenderSceneRetained(
            root, 128, 128, 128, 128, 1f, target.ViewPtr,
            damageRect: new Rect(78, 78, 36, 36), forceFullRedraw: false);

        Assert.Equal(1, leftTile.RenderCount);
        Assert.Equal(2, rightTile.RenderCount);
        byte[] pixels = target.ReadPixels();
        AssertPixelApprox(pixels, 128, 20, 20, 255, 0, 0, 255);
        AssertPixelApprox(pixels, 128, 96, 96, 0, 0, 255, 255);
    }

    private sealed class OwnedRectVisual : Visual, IOwnedRenderCommandCache
    {
        private readonly DrawingContext _context = new();
        private readonly Rect _rect;
        private readonly float _radius;
        private readonly SolidColorBrush _brush;
        public int RenderAccessCount { get; private set; }

        public OwnedRectVisual(Rect rect, Vector4 color, float radius = 0f)
        {
            _rect = rect;
            _radius = radius;
            _brush = new SolidColorBrush(color);
            Size = new Vector2(rect.X + rect.Width, rect.Y + rect.Height);
            if (radius > 0f)
            {
                _context.DrawRoundedRectangle(_brush, null, rect, radius, radius);
            }
            else
            {
                _context.DrawRectangle(_brush, null, rect);
            }
        }

        public override Rect? LocalRenderBounds => _rect;
        public bool HasRenderCommands => true;
        public int RenderCommandCount => _context.Commands.Count;
        public RenderCommand GetRenderCommand(int index)
        {
            RenderAccessCount++;
            return _context.Commands[index];
        }
        public DrawingContext GetOrUpdateRenderCommandCache() => _context;
    }

    [Fact]
    public unsafe void AnalyticDropShadowMatchesComputeDropShadowWithoutOffscreenTextures()
    {
        var analyticOpts = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            EnableAutoLayerCache = false,
            EnableAnalyticDropShadowFastPath = true
        };
        var computeOpts = analyticOpts with { EnableAnalyticDropShadowFastPath = false };

        using var context = new WgpuContext();
        context.Initialize(null);
        using var analyticComp = new Compositor(context, TextureFormat.Rgba8Unorm, analyticOpts)
        {
            ClearColor = new Vector4(0.95f, 0.96f, 0.98f, 1f)
        };
        using var computeComp = new Compositor(context, TextureFormat.Rgba8Unorm, computeOpts)
        {
            ClearColor = new Vector4(0.95f, 0.96f, 0.98f, 1f)
        };
        using var analyticTarget = new GpuTexture(
            context, 160, 160, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "AnalyticShadowTarget");
        using var computeTarget = new GpuTexture(
            context, 160, 160, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "ComputeShadowTarget");

        static ContainerVisual BuildCardScene()
        {
            var root = new ContainerVisual { Size = new Vector2(160, 160) };
            var card = new OwnedRectVisual(new Rect(0, 0, 80, 60), new Vector4(1f, 1f, 1f, 1f), radius: 10f)
            {
                Offset = new Vector2(40, 44),
                Effect = new DropShadowEffect(3f, new Vector2(0f, 3f), new Vector4(0f, 0f, 0f, 0.35f))
            };
            root.AddChild(card);
            return root;
        }

        analyticComp.RenderScene(BuildCardScene(), 160, 160, 160, 160, 1f, analyticTarget.ViewPtr);
        computeComp.RenderScene(BuildCardScene(), 160, 160, 160, 160, 1f, computeTarget.ViewPtr);

        Assert.Equal(1, analyticComp.LastFrameAnalyticDropShadowHits);
        Assert.Equal(0, computeComp.LastFrameAnalyticDropShadowHits);
        // Closed-form Evan Wallace Gaussian integral matches separable discrete Gaussian blur
        // closely across the entire shadow halo and card interior.
        AssertPixelsMatch(computeTarget.ReadPixels(), analyticTarget.ReadPixels(), tolerance: 12);
    }

    [Fact]
    public unsafe void TwoLevelSpatialHierarchyCullsOffDamageBlocksAndRanges()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            EnableAutoLayerCache = false,
            EnableParallelBanding = false
        };
        using var context = new WgpuContext();
        context.Initialize(null);
        using var compositor = new Compositor(context, TextureFormat.Rgba8Unorm, options)
        {
            ClearColor = new Vector4(0.05f, 0.05f, 0.05f, 1f)
        };
        using var target = new GpuTexture(
            context, 256, 256, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "SpatialHierarchyTarget");

        var root = new ContainerVisual { Size = new Vector2(256, 256) };
        var tiles = new CountingRectVisual[256];
        for (int i = 0; i < 256; i++)
        {
            int col = i & 15;
            int row = i >> 4;
            var tile = new CountingRectVisual
            {
                Offset = new Vector2(col * 16f, row * 16f),
                Size = new Vector2(14f, 14f),
                Color = new Vector4(col / 15f, row / 15f, 0.5f, 1f)
            };
            tiles[i] = tile;
            root.AddChild(tile);
        }

        compositor.RenderSceneRetained(root, 256, 256, 256, 256, 1f, target.ViewPtr, damageRect: null, forceFullRedraw: true);
        Assert.Equal(1, tiles[0].RenderCount);
        Assert.Equal(1, tiles[255].RenderCount);

        // Update only tile 255 in the bottom-right corner; top ranges/blocks must be skipped completely.
        tiles[255].Color = new Vector4(1f, 1f, 0f, 1f);
        tiles[255].Invalidate();
        compositor.RenderSceneRetained(
            root, 256, 256, 256, 256, 1f, target.ViewPtr,
            damageRect: new Rect(240, 240, 16, 16), forceFullRedraw: false);

        Assert.Equal(1, tiles[0].RenderCount);
        Assert.Equal(1, tiles[64].RenderCount);
        Assert.Equal(2, tiles[255].RenderCount);
        AssertPixelApprox(target.ReadPixels(), 256, 246, 246, 255, 255, 0, 255);
    }

    [Fact]
    public unsafe void LazyClipElisionPreservesRealClipsAndElidesRedundantClips()
    {
        var elideOpts = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            EnableAutoLayerCache = false,
            EnableLazyClipElision = true
        };
        var refOpts = elideOpts with { EnableLazyClipElision = false };

        using var context = new WgpuContext();
        context.Initialize(null);
        using var elideComp = new Compositor(context, TextureFormat.Rgba8Unorm, elideOpts)
        {
            ClearColor = new Vector4(0f, 0f, 0f, 1f)
        };
        using var refComp = new Compositor(context, TextureFormat.Rgba8Unorm, refOpts)
        {
            ClearColor = new Vector4(0f, 0f, 0f, 1f)
        };
        using var elideTarget = new GpuTexture(
            context, 128, 128, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "ClipElideTarget");
        using var refTarget = new GpuTexture(
            context, 128, 128, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "ClipRefTarget");

        static ContainerVisual BuildClipScene()
        {
            var root = new ContainerVisual { Size = new Vector2(128, 128) };
            // Redundant clip: child fits strictly inside clip.
            var safe = new ContainerVisual { Offset = new Vector2(8, 8), Size = new Vector2(40, 40), ClipBounds = new Rect(0, 0, 40, 40) };
            safe.AddChild(new OwnedRectVisual(new Rect(4, 4, 24, 24), new Vector4(0f, 1f, 0f, 1f)));
            root.AddChild(safe);

            // Real clip: child extends past right edge of ClipBounds -> MUST remain clipped!
            var realClip = new ContainerVisual { Offset = new Vector2(64, 8), Size = new Vector2(20, 40), ClipBounds = new Rect(0, 0, 20, 40) };
            realClip.AddChild(new OwnedRectVisual(new Rect(0, 0, 50, 40), new Vector4(1f, 0f, 0f, 1f)));
            root.AddChild(realClip);
            return root;
        }

        elideComp.RenderScene(BuildClipScene(), 128, 128, 128, 128, 1f, elideTarget.ViewPtr);
        refComp.RenderScene(BuildClipScene(), 128, 128, 128, 128, 1f, refTarget.ViewPtr);

        byte[] elidePixels = elideTarget.ReadPixels();
        AssertPixelsMatch(refTarget.ReadPixels(), elidePixels, tolerance: 0);
        // Pixel at (96, 20) is outside realClip [64..84] -> must remain black (clipped!).
        AssertPixelApprox(elidePixels, 128, 96, 20, 0, 0, 0, 255);
    }

    [Fact]
    public unsafe void ParallelHorizontalBandingMatchesSingleThreadedRenderBitForBit()
    {
        var parOpts = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            EnableAutoLayerCache = false,
            EnableParallelBanding = true,
            ParallelBandingMinVisuals = 64
        };
        var seqOpts = parOpts with { EnableParallelBanding = false };

        using var context = new WgpuContext();
        context.Initialize(null);
        using var parComp = new Compositor(context, TextureFormat.Rgba8Unorm, parOpts)
        {
            ClearColor = new Vector4(0.1f, 0.1f, 0.12f, 1f)
        };
        using var seqComp = new Compositor(context, TextureFormat.Rgba8Unorm, seqOpts)
        {
            ClearColor = new Vector4(0.1f, 0.1f, 0.12f, 1f)
        };
        using var parTarget = new GpuTexture(
            context, 256, 256, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "ParBandTarget");
        using var seqTarget = new GpuTexture(
            context, 256, 256, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "SeqBandTarget");

        static ContainerVisual BuildGridScene()
        {
            var root = new ContainerVisual { Size = new Vector2(256, 256) };
            for (int i = 0; i < 256; i++)
            {
                int col = i & 15;
                int row = i >> 4;
                var tile = new OwnedRectVisual(
                    new Rect(0, 0, 12, 12),
                    new Vector4((col + 1) / 16f, (row + 1) / 16f, 0.4f, 1f),
                    radius: (i & 1) == 0 ? 3f : 0f)
                {
                    Offset = new Vector2(col * 16f + 2f, row * 16f + 2f)
                };
                root.AddChild(tile);
            }
            return root;
        }

        parComp.RenderScene(BuildGridScene(), 256, 256, 256, 256, 1f, parTarget.ViewPtr);
        seqComp.RenderScene(BuildGridScene(), 256, 256, 256, 256, 1f, seqTarget.ViewPtr);

        Assert.True(parComp.LastFrameUsedParallelBanding);
        Assert.True(parComp.LastFrameParallelBandCount >= 2);
        AssertPixelsMatch(seqTarget.ReadPixels(), parTarget.ReadPixels(), tolerance: 0);
    }

    [Fact]
    public unsafe void RetainedScrollBlitShiftsSurvivingPixelsAndReportsExposedStrip()
    {
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrimarySampleCount = 1,
            EnableAutoLayerCache = false,
            EnableParallelBanding = false
        };
        using var context = new WgpuContext();
        context.Initialize(null);
        using var compositor = new Compositor(context, TextureFormat.Rgba8Unorm, options)
        {
            ClearColor = new Vector4(0f, 0f, 0f, 1f)
        };
        using var target = new GpuTexture(
            context, 256, 256, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "ScrollBlitTarget");

        var root = new ContainerVisual { Size = new Vector2(256, 256) };
        var marker = new OwnedRectVisual(new Rect(0, 0, 40, 40), new Vector4(0f, 1f, 0f, 1f))
        {
            Offset = new Vector2(40, 40)
        };
        root.AddChild(marker);

        compositor.RenderSceneRetained(root, 256, 256, 256, 256, 1f, target.ViewPtr, damageRect: null, forceFullRedraw: true);

        // Scroll region [0..256, 0..256] down by +32px -> marker at y=40..80 shifts to y=72..112!
        Assert.True(compositor.TryBlitRetainedScrollRegion(
            new Rect(0, 0, 256, 256),
            deltaPixelX: 0,
            deltaPixelY: 32,
            out Rect exposed1,
            out Rect exposed2));
        Assert.Equal(0f, exposed1.Y);
        Assert.Equal(32f, exposed1.Height);
        Assert.Equal(0f, exposed2.Width);

        // Move marker to match scroll and only repaint the exposed top strip [0..32].
        marker.Offset = new Vector2(40, 72);
        compositor.RenderSceneRetained(root, 256, 256, 256, 256, 1f, target.ViewPtr, damageRect: exposed1, forceFullRedraw: false);
        byte[] pixels = target.ReadPixels();
        AssertPixelApprox(pixels, 256, 56, 90, 0, 255, 0, 255);
    }

    [Fact]
    public unsafe void NativeSharedCommandRingAndParallelBandRecorderProduceValidStreams()
    {
        var ring = new NativeSharedCommandRing(64 * 1024);
        Assert.True(ring.CapacityBytes >= 64 * 1024);
        Assert.True(ring.PinnedPointer != null);

        var builder = ring.CreateBuilder(sceneId: 7UL, generation: 1UL, commandCapacity: 8, resourceCapacity: 8);
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));
        int written = stream.Length;
        Assert.True(written > 0);
        Assert.Equal(written, ring.Slice(written).Length);

        var recorder = new NativeBandSceneRecorder(baseSceneId: 100UL);
        var bands = recorder.RecordInBandsParallel(
            height: 512U,
            bandCount: 4,
            generation: 1UL,
            commandCapacityPerBand: 8,
            resourceCapacityPerBand: 8,
            arenaCapacityPerBand: 256,
            (int idx, uint y0, uint y1, ref NativeSceneStreamBuilder b) =>
                b.TryBuild(out ReadOnlySpan<byte> s) ? s.Length : 0);
        Assert.Equal(4, bands.Length);
        Assert.Equal(0U, bands[0].Y0);
        Assert.Equal(512U, bands[^1].Y1);
    }

    private static bool ContainsHitId(ReadOnlySpan<GpuHitTestResult> hits, int expectedId)
    {
        for (int i = 0; i < hits.Length; i++)
        {
            if (hits[i].Id == expectedId)
            {
                return true;
            }
        }
        return false;
    }

    private static void AssertPixelApprox(
        byte[] pixels, int width, int x, int y,
        byte r, byte g, byte b, byte a, int tolerance = 3)
    {
        int idx = (y * width + x) * 4;
        Assert.InRange(Math.Abs(pixels[idx + 0] - r), 0, tolerance);
        Assert.InRange(Math.Abs(pixels[idx + 1] - g), 0, tolerance);
        Assert.InRange(Math.Abs(pixels[idx + 2] - b), 0, tolerance);
        Assert.InRange(Math.Abs(pixels[idx + 3] - a), 0, tolerance);
    }

    private static void AssertPixelNotGreen(byte[] pixels, int width, int x, int y)
    {
        int idx = (y * width + x) * 4;
        Assert.True(pixels[idx + 1] < 100, $"Expected non-green pixel at ({x},{y}), got G={pixels[idx + 1]}");
    }

    private static void AssertPixelsMatch(byte[] expected, byte[] actual, int tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            int diff = Math.Abs(expected[i] - actual[i]);
            Assert.True(diff <= tolerance, $"Pixel byte mismatch at index {i}: expected {expected[i]}, actual {actual[i]} (diff={diff} > {tolerance})");
        }
    }
}
