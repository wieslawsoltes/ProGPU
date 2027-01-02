using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using ProGPU.Backend;
using ProGPU.Text;
using ProGPU.Vector;
using Silk.NET.WebGPU;

namespace ProGPU.Scene;

public unsafe partial class Compositor
{
    private const int AutoLayerCacheMinVertexCount = 16;
    private const int AutoLayerCacheStaticMinVertexCount = 256;
    private const int AutoLayerCacheStaticMinTextGlyphs = 48;
    private const int AutoLayerCacheMinPhysicalExtent = 24;
    private const int AutoLayerCacheMaxPhysicalExtent = 2048;
    private const float AutoLayerCacheLocalPadding = 1f;
    private const int AutoLayerCacheMinTranslationChanges = 2;
    private const int AutoLayerCacheMaxPatience = 5;
    private const int AutoLayerCachePaidHitsThreshold = 2;

    private readonly ConditionalWeakTable<Visual, AutoLayerObservation>
        _autoLayerObservations = new();
    private readonly Dictionary<Visual, AutoLayerCacheEntry>
        _autoLayerCacheEntries = new();
    private readonly HashSet<Visual> _activeAutoLayerOwners = new();
    private long _autoLayerCacheBytes;
    private int _autoLayerCacheHits;
    private int _autoLayerCachePromotions;

    internal int AutoLayerCacheEntryCount => _autoLayerCacheEntries.Count;
    internal long AutoLayerCacheCurrentBytes => _autoLayerCacheBytes;
    internal int LastFrameAutoLayerCacheHits => _autoLayerCacheHits;
    internal int LastFrameAutoLayerCachePromotions => _autoLayerCachePromotions;

    private sealed class AutoLayerObservation
    {
        public long LastSubtreeContentVersion = -1L;
        public float LastDpiScale;
        public float BasisM11;
        public float BasisM12;
        public float BasisM21;
        public float BasisM22;
        public float LastTranslationX;
        public float LastTranslationY;
        public ulong LastObservedFrame;
        public int StableFrames;
        public int TranslationChanges;
        public int Patience;
        public int HitsSincePromotion;
        public bool WasPromoted;
        public long RejectedContentVersion = -1L;
    }

    private sealed class AutoLayerCacheEntry
    {
        public required GpuTexture Texture { get; init; }
        public required long SubtreeContentVersion { get; init; }
        public required float DpiScale { get; init; }
        public required float BasisM11 { get; init; }
        public required float BasisM12 { get; init; }
        public required float BasisM21 { get; init; }
        public required float BasisM22 { get; init; }
        public required bool SuppressesClearType { get; init; }
        public required Rect LocalCaptureRect { get; init; }
        public required long ByteSize { get; init; }
        public ulong LastUsedFrame { get; set; }
    }

    private readonly struct AutoLayerObserveScope
    {
        public readonly bool Active;
        public readonly AutoLayerObservation? Observation;
        public readonly Matrix4x4 GlobalTransform;
        public readonly int VectorVertexStart;
        public readonly int TextVertexStart;
        public readonly int TextureVertexStart;
        public readonly int DrawCallStart;
        public readonly int MaskRenderPassStart;
        public readonly bool HadDrawingVisual;
        public readonly bool HadGpuTransforms;

        public AutoLayerObserveScope(
            AutoLayerObservation observation,
            Matrix4x4 globalTransform,
            int vectorVertexStart,
            int textVertexStart,
            int textureVertexStart,
            int drawCallStart,
            int maskRenderPassStart,
            bool hadDrawingVisual,
            bool hadGpuTransforms)
        {
            Active = true;
            Observation = observation;
            GlobalTransform = globalTransform;
            VectorVertexStart = vectorVertexStart;
            TextVertexStart = textVertexStart;
            TextureVertexStart = textureVertexStart;
            DrawCallStart = drawCallStart;
            MaskRenderPassStart = maskRenderPassStart;
            HadDrawingVisual = hadDrawingVisual;
            HadGpuTransforms = hadGpuTransforms;
        }
    }

    private void BeginAutoLayerCacheFrame()
    {
        _activeAutoLayerOwners.Clear();
        _autoLayerCacheHits = 0;
        _autoLayerCachePromotions = 0;
    }

    private bool CanParticipateInAutoLayerCache(Visual node)
    {
        if (!Options.EnableAutoLayerCache ||
            Options.AutoLayerCacheBudgetBytes <= 0 ||
            !IsCacheAsLayerEnabled)
        {
            return false;
        }

        if (_offscreenRenderDepth != 0 ||
            _elementsRenderingLayers.Count != 0 ||
            _elementsRenderingEffects.Count != 0 ||
            ActiveCompilationContext != null ||
            _maskStack.Count != 0 ||
            _activeBlendMode != GpuBlendMode.SrcOver ||
            _useGpuTransformsActive)
        {
            return false;
        }

        if (node.Parent == null ||
            node is not ContainerVisual container ||
            container.Children.Count == 0 ||
            node is DrawingVisual ||
            node.Effect != null ||
            UsesLayerCache(node))
        {
            return false;
        }

        return true;
    }

    private bool TryReplayAutoLayerCache(
        Visual node,
        Matrix4x4 parentTransform,
        Vector2? offsetOverride,
        bool includeLocalTransform,
        bool includeLocalVisualState,
        bool includeLocalOpacityOnly)
    {
        if (!CanParticipateInAutoLayerCache(node))
        {
            return false;
        }

        if (!_autoLayerCacheEntries.TryGetValue(node, out AutoLayerCacheEntry? entry))
        {
            return false;
        }

        Matrix4x4 localTransform = includeLocalTransform
            ? offsetOverride.HasValue
                ? node.GetLocalTransform(offsetOverride.Value)
                : node.GetLocalTransform()
            : Matrix4x4.CreateTranslation(
                offsetOverride.GetValueOrDefault().X,
                offsetOverride.GetValueOrDefault().Y,
                0f);
        Matrix4x4 globalTransform = localTransform * parentTransform;
        float dpiScale = _currentDpiScale > 0f ? _currentDpiScale : 1f;

        if (!IsAutoLayerCacheEntryValid(node, entry, globalTransform, dpiScale))
        {
            if (_autoLayerObservations.TryGetValue(node, out AutoLayerObservation? invalidObs) &&
                invalidObs.WasPromoted)
            {
                // FerroUI KeptSurfacePool patience backoff: if content mutated before
                // the offscreen rasterization paid off, double the wait threshold.
                invalidObs.Patience = invalidObs.HitsSincePromotion < AutoLayerCachePaidHitsThreshold
                    ? Math.Min(invalidObs.Patience + 1, AutoLayerCacheMaxPatience)
                    : Math.Max(invalidObs.Patience - 1, 0);
                invalidObs.WasPromoted = false;
                invalidObs.HitsSincePromotion = 0;
            }
            ReleaseAutoLayerCacheEntry(node, entry);
            return false;
        }

        // Only draw the cached texture if the visual's composite scope is not
        // completely clipped away. Apply node's own clip/opacity at composite time.
        var visualScope = includeLocalVisualState
            ? PushVisualCompositeScope(node, globalTransform, parentTransform)
            : includeLocalOpacityOnly
                ? PushVisualOpacityScope(node, globalTransform)
                : VisualCompositeScope.None;
        try
        {
            if (_activeClipRect is { } activeClip &&
                (activeClip.Width <= 0f || activeClip.Height <= 0f))
            {
                entry.LastUsedFrame = _frameNumber;
                _activeAutoLayerOwners.Add(node);
                node.IsDirty = false;
                return true;
            }

            if (_hasRenderCullRect &&
                !IsLocalRectIntersectingCullRect(entry.LocalCaptureRect, globalTransform))
            {
                entry.LastUsedFrame = _frameNumber;
                _activeAutoLayerOwners.Add(node);
                if (Options.EnableGpuHitTesting && !_suspendHitTestCacheWrites)
                {
                    AddVisualHitTestBounds(node, globalTransform);
                    AddDescendantVisualHitTestBounds(node, globalTransform);
                }
                node.IsDirty = false;
                return true;
            }

            Matrix4x4 compositeTransform = globalTransform;
            // Snap destination origin to physical pixel grid for pure axis-aligned
            // identity translations so cached text/strokes stay crisp without blur.
            if (IsPureTranslation2D(compositeTransform))
            {
                float snappedX = MathF.Round(compositeTransform.M41 * dpiScale) / dpiScale;
                float snappedY = MathF.Round(compositeTransform.M42 * dpiScale) / dpiScale;
                compositeTransform.M41 = snappedX;
                compositeTransform.M42 = snappedY;
            }

            DrawTextureOnMain(
                entry.Texture,
                entry.LocalCaptureRect,
                compositeTransform,
                node.HitTestId);

            if (Options.EnableGpuHitTesting && !_suspendHitTestCacheWrites)
            {
                AddVisualHitTestBounds(node, globalTransform);
                AddDescendantVisualHitTestBounds(node, globalTransform);
            }
        }
        finally
        {
            PopVisualCompositeScope(node, visualScope);
        }

        entry.LastUsedFrame = _frameNumber;
        _activeAutoLayerOwners.Add(node);
        _autoLayerCacheHits++;
        if (_autoLayerObservations.TryGetValue(node, out AutoLayerObservation? hitObs))
        {
            hitObs.HitsSincePromotion++;
            if (hitObs.HitsSincePromotion == AutoLayerCachePaidHitsThreshold && hitObs.Patience > 0)
            {
                hitObs.Patience--;
            }
        }
        node.IsDirty = false;
        return true;
    }

    private AutoLayerObserveScope TryBeginAutoLayerObservation(
        Visual node,
        in Matrix4x4 globalTransform)
    {
        if (!CanParticipateInAutoLayerCache(node) ||
            !IsPureTranslation2D(globalTransform))
        {
            return default;
        }

        // Do not observe while a partial damage rect is active; clipped subtrees
        // would emit incomplete vertex bounds.
        if (DamageRect.HasValue || _activeMultiDamageRectCount > 1)
        {
            return default;
        }

        AutoLayerObservation obs = _autoLayerObservations.GetOrCreateValue(node);
        long contentVersion = node.SubtreeContentVersion;
        float dpiScale = _currentDpiScale > 0f ? _currentDpiScale : 1f;

        if (obs.RejectedContentVersion == contentVersion)
        {
            return default;
        }

        bool sameBasis =
            obs.LastSubtreeContentVersion == contentVersion &&
            obs.LastDpiScale == dpiScale &&
            obs.BasisM11 == globalTransform.M11 &&
            obs.BasisM12 == globalTransform.M12 &&
            obs.BasisM21 == globalTransform.M21 &&
            obs.BasisM22 == globalTransform.M22;

        if (!sameBasis)
        {
            obs.LastSubtreeContentVersion = contentVersion;
            obs.LastDpiScale = dpiScale;
            obs.BasisM11 = globalTransform.M11;
            obs.BasisM12 = globalTransform.M12;
            obs.BasisM21 = globalTransform.M21;
            obs.BasisM22 = globalTransform.M22;
            obs.LastTranslationX = globalTransform.M41;
            obs.LastTranslationY = globalTransform.M42;
            obs.LastObservedFrame = _frameNumber;
            obs.StableFrames = 1;
            obs.TranslationChanges = 0;
            return default;
        }

        if (obs.LastObservedFrame == _frameNumber)
        {
            // Visited multiple times in the same frame; skip observation.
            return default;
        }

        bool moved =
            MathF.Abs(globalTransform.M41 - obs.LastTranslationX) > 0.001f ||
            MathF.Abs(globalTransform.M42 - obs.LastTranslationY) > 0.001f;
        obs.LastTranslationX = globalTransform.M41;
        obs.LastTranslationY = globalTransform.M42;
        obs.LastObservedFrame = _frameNumber;
        obs.StableFrames++;
        if (moved)
        {
            obs.TranslationChanges++;
        }

        int effectiveMinStableFrames = Options.AutoLayerCacheMinStableFrames << obs.Patience;
        if (obs.StableFrames < effectiveMinStableFrames)
        {
            return default;
        }

        // Observe either a translating subtree (FerroUI moving layer) or a settled
        // static subtree (evaluated for high vertex/glyph complexity on completion).
        return new AutoLayerObserveScope(
            obs,
            globalTransform,
            _vectorVerticesList.Count,
            _textVerticesList.Count,
            _textureVerticesList.Count,
            _drawCalls.Count,
            _maskRenderPasses.Count,
            _compiledSceneContainsDrawingVisual,
            _hasGpuTransformsInFrame);
    }

    private void CompleteAutoLayerObservation(
        Visual node,
        in AutoLayerObserveScope scope)
    {
        if (!scope.Active || scope.Observation is null)
        {
            return;
        }

        AutoLayerObservation obs = scope.Observation;
        long contentVersion = node.SubtreeContentVersion;
        if (obs.LastSubtreeContentVersion != contentVersion)
        {
            return;
        }

        // Reject if subtree mutated drawing visuals, masks, GPU transforms,
        // extensions, non-SrcOver blends, or ClearType text.
        if (_maskRenderPasses.Count != scope.MaskRenderPassStart ||
            _compiledSceneContainsDrawingVisual != scope.HadDrawingVisual ||
            _hasGpuTransformsInFrame != scope.HadGpuTransforms)
        {
            obs.RejectedContentVersion = contentVersion;
            return;
        }

        for (int i = scope.DrawCallStart; i < _drawCalls.Count; i++)
        {
            CompositorDrawCall dc = _drawCalls[i];
            if (dc.Type == DrawCallType.Extension ||
                dc.Type == DrawCallType.SparseStripBatch ||
                dc.Type == DrawCallType.SlugGlyph ||
                dc.BlendMode != GpuBlendMode.SrcOver ||
                dc.MaskTexture != null ||
                dc.MaskBindGroupOverride != 0)
            {
                obs.RejectedContentVersion = contentVersion;
                return;
            }
        }

        int vecDelta = _vectorVerticesList.Count - scope.VectorVertexStart;
        int txtDelta = _textVerticesList.Count - scope.TextVertexStart;
        int texDelta = _textureVerticesList.Count - scope.TextureVertexStart;
        int totalVerts = vecDelta + txtDelta + texDelta;
        bool isTranslating = obs.TranslationChanges >= AutoLayerCacheMinTranslationChanges;
        bool isComplexStatic = totalVerts >= AutoLayerCacheStaticMinVertexCount ||
            txtDelta >= AutoLayerCacheStaticMinTextGlyphs;
        if (isTranslating)
        {
            if (totalVerts < AutoLayerCacheMinVertexCount && txtDelta == 0)
            {
                // Too cheap to benefit from an offscreen texture.
                obs.RejectedContentVersion = contentVersion;
                return;
            }
        }
        else if (!isComplexStatic)
        {
            // Static subtree is not complex enough to justify an offscreen surface.
            obs.RejectedContentVersion = contentVersion;
            return;
        }

        if (txtDelta > 0 && !_suppressCachedClearType)
        {
            // Check whether any text style uses ClearType (subpixel AA cannot
            // be rasterized cleanly onto a transparent offscreen layer).
            for (int i = 0; i < _activeTextStyles.Count; i++)
            {
                if (_activeTextStyles[i].TextRenderingMode == (uint)TextRenderingMode.ClearType)
                {
                    obs.RejectedContentVersion = contentVersion;
                    return;
                }
            }
        }

        // Compute conservative screen-space vertex bounds of the entire subtree.
        float minX = float.PositiveInfinity;
        float minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float maxY = float.NegativeInfinity;

        for (int i = scope.VectorVertexStart; i < _vectorVerticesList.Count; i++)
        {
            Vector2 p = _vectorVerticesList[i].Position;
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y))
            {
                obs.RejectedContentVersion = contentVersion;
                return;
            }
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }

        for (int i = scope.TextureVertexStart; i < _textureVerticesList.Count; i++)
        {
            Vector2 p = _textureVerticesList[i].Position;
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y))
            {
                obs.RejectedContentVersion = contentVersion;
                return;
            }
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }

        for (int i = scope.TextVertexStart; i < _textVerticesList.Count; i++)
        {
            GlyphInstance g = _textVerticesList[i];
            float scaleRatio = g.ScaleBoldItalicUseMvp.X;
            float gx0 = g.SnappedLogicalPos.X + g.BearSize.X * scaleRatio;
            float gy0 = g.SnappedLogicalPos.Y - g.BearSize.Y * scaleRatio;
            float gx1 = gx0 + g.BearSize.Z * scaleRatio;
            float gy1 = gy0 + g.BearSize.W * scaleRatio;
            if (!float.IsFinite(gx0) || !float.IsFinite(gy0) ||
                !float.IsFinite(gx1) || !float.IsFinite(gy1))
            {
                obs.RejectedContentVersion = contentVersion;
                return;
            }
            float loX = MathF.Min(gx0, gx1);
            float hiX = MathF.Max(gx0, gx1);
            float loY = MathF.Min(gy0, gy1);
            float hiY = MathF.Max(gy0, gy1);
            if (loX < minX) minX = loX;
            if (loY < minY) minY = loY;
            if (hiX > maxX) maxX = hiX;
            if (hiY > maxY) maxY = hiY;
        }

        if (!float.IsFinite(minX) || !float.IsFinite(minY) ||
            !float.IsFinite(maxX) || !float.IsFinite(maxY) ||
            maxX <= minX || maxY <= minY)
        {
            return;
        }

        // Reject if the subtree was partially clipped by an ancestor clip or
        // viewport boundary during observation; wait for an unclipped frame.
        if (_activeClipRect is { } activeClip)
        {
            if (minX < activeClip.X - 0.5f ||
                minY < activeClip.Y - 0.5f ||
                maxX > activeClip.X + activeClip.Width + 0.5f ||
                maxY > activeClip.Y + activeClip.Height + 0.5f)
            {
                return;
            }
        }

        // Convert screen-space bounds back to node-local coordinates (pure 2D translation).
        float tx = scope.GlobalTransform.M41;
        float ty = scope.GlobalTransform.M42;
        float localMinX = MathF.Floor(minX - tx - AutoLayerCacheLocalPadding);
        float localMinY = MathF.Floor(minY - ty - AutoLayerCacheLocalPadding);
        float localMaxX = MathF.Ceiling(maxX - tx + AutoLayerCacheLocalPadding);
        float localMaxY = MathF.Ceiling(maxY - ty + AutoLayerCacheLocalPadding);

        if (node.ClipBounds is { } nodeClip &&
            nodeClip.Width > 0f && nodeClip.Height > 0f)
        {
            localMinX = MathF.Max(localMinX, MathF.Floor(nodeClip.X));
            localMinY = MathF.Max(localMinY, MathF.Floor(nodeClip.Y));
            localMaxX = MathF.Min(localMaxX, MathF.Ceiling(nodeClip.X + nodeClip.Width));
            localMaxY = MathF.Min(localMaxY, MathF.Ceiling(nodeClip.Y + nodeClip.Height));
        }

        float localWidth = localMaxX - localMinX;
        float localHeight = localMaxY - localMinY;
        if (localWidth <= 0f || localHeight <= 0f)
        {
            return;
        }

        float dpiScale = _currentDpiScale > 0f ? _currentDpiScale : 1f;
        uint physWidth = (uint)MathF.Ceiling(localWidth * dpiScale);
        uint physHeight = (uint)MathF.Ceiling(localHeight * dpiScale);
        if (physWidth < AutoLayerCacheMinPhysicalExtent ||
            physHeight < AutoLayerCacheMinPhysicalExtent ||
            physWidth > AutoLayerCacheMaxPhysicalExtent ||
            physHeight > AutoLayerCacheMaxPhysicalExtent)
        {
            obs.RejectedContentVersion = contentVersion;
            return;
        }

        long byteSize = (long)physWidth * physHeight *
            GetTextureFormatBytesPerPixel(RenderFormat);
        long maxSingleEntryBytes = Math.Max(8L * 1024 * 1024, Options.AutoLayerCacheBudgetBytes / 4);
        if (byteSize <= 0 ||
            byteSize > Options.AutoLayerCacheBudgetBytes ||
            byteSize > maxSingleEntryBytes)
        {
            obs.RejectedContentVersion = contentVersion;
            return;
        }

        if (!EnsureAutoLayerCacheBudget(byteSize))
        {
            return;
        }

        Rect captureRect = new(localMinX, localMinY, localWidth, localHeight);
        GpuTexture? texture = null;
        try
        {
            texture = new GpuTexture(
                _context,
                physWidth,
                physHeight,
                RenderFormat,
                TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                "Auto Layer Cache Texture",
                alphaMode: GpuTextureAlphaMode.Premultiplied);

            _elementsRenderingLayers.Add(node);
            bool savedSuppressClearType = _suppressCachedClearType;
            _suppressCachedClearType = true;
            try
            {
                RenderOffscreen(
                    node,
                    (uint)MathF.Max(1f, MathF.Ceiling(localWidth)),
                    (uint)MathF.Max(1f, MathF.Ceiling(localHeight)),
                    texture,
                    rootTranslation: new Vector2(-localMinX, -localMinY),
                    dpiScale: dpiScale,
                    clearColor: null,
                    loadExistingContents: false,
                    includeRootTransform: false,
                    includeRootVisualState: false,
                    logicalExtent: new Vector2(localWidth, localHeight));
            }
            finally
            {
                _suppressCachedClearType = savedSuppressClearType;
                _elementsRenderingLayers.Remove(node);
            }

            var entry = new AutoLayerCacheEntry
            {
                Texture = texture,
                SubtreeContentVersion = contentVersion,
                DpiScale = dpiScale,
                BasisM11 = scope.GlobalTransform.M11,
                BasisM12 = scope.GlobalTransform.M12,
                BasisM21 = scope.GlobalTransform.M21,
                BasisM22 = scope.GlobalTransform.M22,
                SuppressesClearType = _suppressCachedClearType,
                LocalCaptureRect = captureRect,
                ByteSize = byteSize,
                LastUsedFrame = _frameNumber
            };

            if (_autoLayerCacheEntries.TryGetValue(node, out AutoLayerCacheEntry? previous))
            {
                ReleaseAutoLayerCacheEntry(node, previous);
            }

            _autoLayerCacheEntries[node] = entry;
            _autoLayerCacheBytes += byteSize;
            _activeAutoLayerOwners.Add(node);
            _autoLayerCachePromotions++;
            obs.WasPromoted = true;
            obs.HitsSincePromotion = 0;
            texture = null;
        }
        finally
        {
            texture?.Dispose();
        }
    }

    private bool EnsureAutoLayerCacheBudget(long neededBytes)
    {
        if (_autoLayerCacheBytes + neededBytes <= Options.AutoLayerCacheBudgetBytes)
        {
            return true;
        }

        while (_autoLayerCacheEntries.Count > 0 &&
               _autoLayerCacheBytes + neededBytes > Options.AutoLayerCacheBudgetBytes)
        {
            Visual? oldestOwner = null;
            AutoLayerCacheEntry? oldestEntry = null;
            ulong oldestFrame = ulong.MaxValue;
            foreach (var kvp in _autoLayerCacheEntries)
            {
                if (_activeAutoLayerOwners.Contains(kvp.Key))
                {
                    continue;
                }
                // FerroUI KeptSurfacePool LRU guard: never evict surfaces used in the
                // current or immediately preceding frame to avoid thrashing.
                if (_frameNumber > 0 && kvp.Value.LastUsedFrame >= _frameNumber - 1)
                {
                    continue;
                }
                if (kvp.Value.LastUsedFrame < oldestFrame)
                {
                    oldestFrame = kvp.Value.LastUsedFrame;
                    oldestOwner = kvp.Key;
                    oldestEntry = kvp.Value;
                }
            }

            if (oldestOwner == null || oldestEntry == null)
            {
                return false;
            }

            ReleaseAutoLayerCacheEntry(oldestOwner, oldestEntry);
        }

        return _autoLayerCacheBytes + neededBytes <= Options.AutoLayerCacheBudgetBytes;
    }

    private bool IsAutoLayerCacheEntryValid(
        Visual node,
        AutoLayerCacheEntry entry,
        in Matrix4x4 globalTransform,
        float dpiScale)
    {
        if (entry.Texture.IsDisposed ||
            !ReferenceEquals(entry.Texture.Context, _context))
        {
            return false;
        }

        return entry.SubtreeContentVersion == node.SubtreeContentVersion &&
            entry.DpiScale == dpiScale &&
            entry.BasisM11 == globalTransform.M11 &&
            entry.BasisM12 == globalTransform.M12 &&
            entry.BasisM21 == globalTransform.M21 &&
            entry.BasisM22 == globalTransform.M22;
    }

    private void ReleaseAutoLayerCacheEntry(Visual owner, AutoLayerCacheEntry entry)
    {
        if (_autoLayerCacheEntries.TryGetValue(owner, out AutoLayerCacheEntry? current) &&
            ReferenceEquals(current, entry))
        {
            _autoLayerCacheEntries.Remove(owner);
            _autoLayerCacheBytes = Math.Max(0L, _autoLayerCacheBytes - entry.ByteSize);
        }

        entry.Texture.Dispose();
    }

    private void SweepAutoLayerCache(
        Visual mainRoot,
        IReadOnlyList<Visual>? externalLayers,
        Visual? activeToolTip)
    {
        if (_autoLayerCacheEntries.Count == 0)
        {
            return;
        }

        Visual[]? stale = null;
        int staleCount = 0;
        ulong idleLimit = (ulong)Math.Max(1, Options.AutoLayerCacheIdleEvictFrames);
        try
        {
            foreach (var kvp in _autoLayerCacheEntries)
            {
                Visual owner = kvp.Key;
                AutoLayerCacheEntry entry = kvp.Value;
                bool expired = _frameNumber > entry.LastUsedFrame &&
                    (_frameNumber - entry.LastUsedFrame) >= idleLimit;
                if (entry.Texture.IsDisposed ||
                    entry.SubtreeContentVersion != owner.SubtreeContentVersion ||
                    !owner.IsVisible ||
                    UsesLayerCache(owner) ||
                    owner.Effect != null ||
                    expired ||
                    !IsAttachedToAnyActiveRoot(owner, mainRoot, externalLayers, activeToolTip))
                {
                    AddRemovalItem(ref stale, ref staleCount, _autoLayerCacheEntries.Count, owner);
                }
            }

            for (int i = 0; i < staleCount; i++)
            {
                Visual owner = stale![i];
                if (_autoLayerCacheEntries.TryGetValue(owner, out AutoLayerCacheEntry? entry))
                {
                    ReleaseAutoLayerCacheEntry(owner, entry);
                }
            }
        }
        finally
        {
            ReturnRemovalBuffer(stale, staleCount);
        }
    }

    private void DisposeAutoLayerCache()
    {
        foreach (AutoLayerCacheEntry entry in _autoLayerCacheEntries.Values)
        {
            entry.Texture.Dispose();
        }
        _autoLayerCacheEntries.Clear();
        _activeAutoLayerOwners.Clear();
        _autoLayerObservations.Clear();
        _autoLayerCacheBytes = 0L;
    }

    private ulong GetAutoLayerCacheBytes()
    {
        return _autoLayerCacheBytes > 0 ? (ulong)_autoLayerCacheBytes : 0UL;
    }

    private static bool IsPureTranslation2D(in Matrix4x4 transform)
    {
        const float epsilon = 0.0001f;
        return MathF.Abs(transform.M11 - 1f) <= epsilon &&
            MathF.Abs(transform.M22 - 1f) <= epsilon &&
            MathF.Abs(transform.M12) <= epsilon &&
            MathF.Abs(transform.M21) <= epsilon &&
            MathF.Abs(transform.M13) <= epsilon &&
            MathF.Abs(transform.M14) <= epsilon &&
            MathF.Abs(transform.M23) <= epsilon &&
            MathF.Abs(transform.M24) <= epsilon &&
            MathF.Abs(transform.M31) <= epsilon &&
            MathF.Abs(transform.M32) <= epsilon &&
            MathF.Abs(transform.M34) <= epsilon &&
            MathF.Abs(transform.M44 - 1f) <= epsilon &&
            float.IsFinite(transform.M41) &&
            float.IsFinite(transform.M42);
    }
}
