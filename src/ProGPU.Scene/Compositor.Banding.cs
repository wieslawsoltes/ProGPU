using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using ProGPU.Backend;
using ProGPU.Vector;

namespace ProGPU.Scene;

public unsafe partial class Compositor
{
    private const int ParallelBandRowAlign = 16;
    private const int ParallelBandMinHeight = 64;
    private const int ParallelBandMaxCount = 6;
    private const int ParallelBandSpinCount = 32;

    private ParallelBandCoordinator? _parallelBandCoordinator;
    private int _lastFrameParallelBandCount;
    private bool _lastFrameUsedParallelBanding;

    internal int LastFrameParallelBandCount => _lastFrameParallelBandCount;
    internal bool LastFrameUsedParallelBanding => _lastFrameUsedParallelBanding;

    private void DisposeParallelBanding()
    {
        _parallelBandCoordinator?.Dispose();
        _parallelBandCoordinator = null;
    }

    /// <summary>
    /// Attempts to compile a large pure-vector retained visual tree in parallel
    /// across adaptive horizontal bands using a persistent spin-then-park worker
    /// pool (FerroUI BandBalance + SPINS = 32 pattern). If any band encounters
    /// state requiring main-thread atlas/effect/custom-visual execution, cleanly
    /// falls back to canonical single-threaded compilation with zero partial
    /// mutation to the compositor's output buffers.
    /// </summary>
    private bool TryCompileVisualTreeInParallelBands(
        Visual root,
        uint logicalWidth,
        uint logicalHeight,
        float dpiScale)
    {
        _lastFrameParallelBandCount = 0;
        _lastFrameUsedParallelBanding = false;

        if (!Options.EnableParallelBanding ||
            ActiveCompilationContext != null ||
            _useGpuTransformsActive ||
            _offscreenRenderDepth != 0 ||
            DamageRect.HasValue ||
            _activeMultiDamageRectCount > 1 ||
            ShouldCollectHitTestDuringRender ||
            _maskStack.Count != 0 ||
            _activeBlendMode != GpuBlendMode.SrcOver ||
            _clipStack.Count != 0 ||
            _activeClipRect.HasValue ||
            MathF.Abs(_activeOpacity - 1f) > 0.0001f)
        {
            return false;
        }

        if (logicalHeight < (uint)(ParallelBandMinHeight * 2) ||
            root is not ContainerVisual rootContainer ||
            !root.IsVisible ||
            root.Opacity <= 0.0001f ||
            root.Effect != null ||
            root.OpacityMask != null ||
            root.OpacityMaskPicture != null ||
            root.GeometryClip != null ||
            root.HasTemplate ||
            UsesLayerCache(root))
        {
            return false;
        }

        int desiredBands = ResolveParallelBandCount(logicalHeight);
        if (desiredBands < 2)
        {
            return false;
        }

        // Only engage parallel banding when the tree is large enough to amortize
        // worker wakeup and band merge overhead.
        if (!MeetsParallelBandingWorkThreshold(rootContainer, Options.ParallelBandingMinVisuals))
        {
            return false;
        }

        // Ensure conservative bounds and 2-level 64x64 spatial hierarchy are built
        // up-front on the main thread before workers perform read-only traversal.
        if (!root.TryGetConservativeSubtreeLocalBounds(out _))
        {
            return false;
        }

        // Ensure no descendant has active auto-layer cache entries that must run on main.
        if (_autoLayerCacheEntries.Count > 0)
        {
            return false;
        }

        var coordinator = _parallelBandCoordinator ??= new ParallelBandCoordinator(desiredBands);
        coordinator.PrepareBands(logicalHeight, desiredBands);
        int activeBandCount = coordinator.ActiveBandCount;
        if (activeBandCount < 2)
        {
            return false;
        }

        float safeDpi = dpiScale > 0f && float.IsFinite(dpiScale) ? dpiScale : 1f;
        bool allSucceeded = coordinator.Execute(
            root,
            logicalWidth,
            safeDpi,
            Options.EnableAnalyticDropShadowFastPath,
            Options.EnableLazyClipElision);

        if (!allSucceeded)
        {
            return false;
        }

        // Merge each band's contiguous buffers into the compositor's single render pass.
        for (int b = 0; b < activeBandCount; b++)
        {
            BandWorkerScratch scratch = coordinator.GetBandScratch(b);
            if (scratch.DrawCalls.Count == 0 || scratch.Vertices.Count == 0)
            {
                continue;
            }

            int brushBase = _activeBrushes.Count;
            if (brushBase + scratch.Brushes.Count > MaxBrushes)
            {
                // Roll back cleanly to single-threaded path if brush table would overflow.
                RollbackParallelBandMerge();
                return false;
            }

            for (int i = 0; i < scratch.Brushes.Count; i++)
            {
                _activeBrushes.Add(scratch.Brushes[i]);
            }

            uint vertexBase = (uint)_vectorVerticesList.Count;
            int oldVertCount = _vectorVerticesList.Count;
            int addVertCount = scratch.Vertices.Count;
            CollectionsMarshal.SetCount(_vectorVerticesList, oldVertCount + addVertCount);
            Span<VectorVertex> dstVerts = CollectionsMarshal.AsSpan(_vectorVerticesList).Slice(oldVertCount, addVertCount);
            ReadOnlySpan<VectorVertex> srcVerts = CollectionsMarshal.AsSpan(scratch.Vertices);
            if (brushBase == 0)
            {
                srcVerts.CopyTo(dstVerts);
            }
            else
            {
                float brushOffset = brushBase;
                for (int i = 0; i < addVertCount; i++)
                {
                    VectorVertex v = srcVerts[i];
                    v.BrushIndex += brushOffset;
                    dstVerts[i] = v;
                }
            }

            uint indexBase = (uint)_vectorIndicesList.Count;
            int oldIdxCount = _vectorIndicesList.Count;
            int addIdxCount = scratch.Indices.Count;
            CollectionsMarshal.SetCount(_vectorIndicesList, oldIdxCount + addIdxCount);
            Span<uint> dstIdx = CollectionsMarshal.AsSpan(_vectorIndicesList).Slice(oldIdxCount, addIdxCount);
            ReadOnlySpan<uint> srcIdx = CollectionsMarshal.AsSpan(scratch.Indices);
            if (vertexBase == 0u)
            {
                srcIdx.CopyTo(dstIdx);
            }
            else
            {
                for (int i = 0; i < addIdxCount; i++)
                {
                    dstIdx[i] = srcIdx[i] + vertexBase;
                }
            }

            Rect bandClip = new(0f, scratch.BandY0, logicalWidth, scratch.BandY1 - scratch.BandY0);
            for (int i = 0; i < scratch.DrawCalls.Count; i++)
            {
                BandDrawCall bdc = scratch.DrawCalls[i];
                Rect effectiveClip = bdc.ClipRect.HasValue
                    ? IntersectRect(bdc.ClipRect.Value, bandClip)
                    : bandClip;
                if (effectiveClip.Width <= 0f || effectiveClip.Height <= 0f)
                {
                    continue;
                }

                _drawCalls.Add(new CompositorDrawCall
                {
                    Type = DrawCallType.Vector,
                    IndexStart = indexBase + bdc.IndexStart,
                    IndexCount = bdc.IndexCount,
                    ClipRect = effectiveClip,
                    BlendMode = GpuBlendMode.SrcOver
                });
            }
        }

        _pendingVectorStart = (uint)_vectorIndicesList.Count;
        _pendingTextStart = (uint)_textVerticesList.Count;
        _currentBatchType = BatchType.None;
        _lastFrameParallelBandCount = activeBandCount;
        _lastFrameUsedParallelBanding = true;
        return true;
    }

    private void RollbackParallelBandMerge()
    {
        ClearActiveBrushes();
        _vectorVerticesList.Clear();
        _vectorIndicesList.Clear();
        _drawCalls.Clear();
        _pendingVectorStart = 0u;
        _pendingTextStart = 0u;
        _currentBatchType = BatchType.None;
    }

    private static int ResolveParallelBandCount(uint logicalHeight)
    {
        int cores = Environment.ProcessorCount;
        // Leave headroom for OS/GPU submission threads: P-cores - 2 on 6+ core machines,
        // and cores - 1 on 3-5 core machines (e.g., 3-vCPU Apple Silicon CI VMs -> 2 bands).
        int target = Math.Clamp(cores >= 6 ? cores - 2 : cores >= 3 ? cores - 1 : 1, 1, ParallelBandMaxCount);
        int maxByHeight = (int)(logicalHeight / ParallelBandMinHeight);
        return Math.Min(target, maxByHeight);
    }

    private static bool MeetsParallelBandingWorkThreshold(ContainerVisual root, int threshold)
    {
        int rootChildCount = root.Children.Count;
        int count = rootChildCount;
        if (count >= threshold)
        {
            return true;
        }
        // Check one level deeper for typical root -> canvas/panel -> many tiles trees.
        for (int i = 0; i < rootChildCount; i++)
        {
            if (root.Children[i] is ContainerVisual child)
            {
                int grandCount = child.Children.Count;
                count += grandCount;
                if (count >= threshold)
                {
                    return true;
                }
                for (int j = 0; j < grandCount && j < 16; j++)
                {
                    if (child.Children[j] is ContainerVisual grandChild)
                    {
                        count += grandChild.Children.Count;
                        if (count >= threshold)
                        {
                            return true;
                        }
                    }
                }
            }
        }
        return false;
    }

    private readonly struct BandDrawCall
    {
        public readonly uint IndexStart;
        public readonly uint IndexCount;
        public readonly Rect? ClipRect;

        public BandDrawCall(uint indexStart, uint indexCount, Rect? clipRect)
        {
            IndexStart = indexStart;
            IndexCount = indexCount;
            ClipRect = clipRect;
        }
    }

    private sealed class BandWorkerScratch
    {
        public readonly List<VectorVertex> Vertices = new(2048);
        public readonly List<uint> Indices = new(3072);
        public readonly List<GpuBrush> Brushes = new(64);
        public readonly List<BandDrawCall> DrawCalls = new(64);
        public readonly Stack<Rect> ClipStack = new(16);
        public readonly Stack<float> OpacityStack = new(16);
        public readonly Dictionary<uint, float> SolidBrushMap = new(64);

        public uint BandY0;
        public uint BandY1;
        public Rect BandCullRect;
        public Rect? ActiveClipRect;
        public float ActiveOpacity = 1f;
        public uint PendingIndexStart;
        public bool FallbackRequired;
        public long ElapsedTicks;

        public void Reset(uint y0, uint y1, uint logicalWidth)
        {
            Vertices.Clear();
            Indices.Clear();
            Brushes.Clear();
            DrawCalls.Clear();
            ClipStack.Clear();
            OpacityStack.Clear();
            SolidBrushMap.Clear();
            BandY0 = y0;
            BandY1 = y1;
            BandCullRect = new Rect(0f, y0, logicalWidth, y1 - y0);
            ActiveClipRect = null;
            ActiveOpacity = 1f;
            PendingIndexStart = 0u;
            FallbackRequired = false;
            ElapsedTicks = 0;
        }

        public void CommitPendingDrawCall()
        {
            uint count = (uint)Indices.Count - PendingIndexStart;
            if (count == 0u)
            {
                return;
            }

            if (DrawCalls.Count > 0)
            {
                BandDrawCall prev = DrawCalls[^1];
                if (prev.IndexStart + prev.IndexCount == PendingIndexStart &&
                    prev.ClipRect == ActiveClipRect)
                {
                    DrawCalls[^1] = new BandDrawCall(prev.IndexStart, prev.IndexCount + count, prev.ClipRect);
                    PendingIndexStart = (uint)Indices.Count;
                    return;
                }
            }

            DrawCalls.Add(new BandDrawCall(PendingIndexStart, count, ActiveClipRect));
            PendingIndexStart = (uint)Indices.Count;
        }

        public float RegisterSolidBrush(float brushOpacity)
        {
            float effOpacity = Math.Clamp(brushOpacity * ActiveOpacity, 0f, 1f);
            uint key = BitConverter.SingleToUInt32Bits(effOpacity);
            if (SolidBrushMap.TryGetValue(key, out float existing))
            {
                return existing;
            }

            float idx = Brushes.Count;
            GpuBrush gb = default;
            gb.Type = 0;
            gb.Opacity = effOpacity;
            gb.Color0 = Vector4.One;
            gb.CoordinateTransform0 = new Vector4(1f, 0f, 0f, 0f);
            gb.CoordinateTransform1 = new Vector4(0f, 1f, 0f, 0f);
            Brushes.Add(gb);
            SolidBrushMap[key] = idx;
            return idx;
        }
    }

    private sealed class ParallelBandCoordinator : IDisposable
    {
        private readonly int _maxBands;
        private readonly BandWorkerScratch[] _scratches;
        private readonly Thread[] _workers;
        private readonly ManualResetEventSlim[] _wakeEvents;
        private readonly uint[] _splits;
        private readonly double[] _emaCosts;
        private uint _lastHeight;
        private int _activeBandCount;
        private int _generation;
        private int _remainingWorkers;
        private volatile bool _disposed;
        private int _abortFlag;

        // Per-dispatch shared immutable parameters
        private Visual? _dispatchRoot;
        private uint _dispatchWidth;
        private float _dispatchDpiScale;
        private bool _dispatchAnalyticShadows;
        private bool _dispatchLazyClipElision;

        public int ActiveBandCount => _activeBandCount;

        public ParallelBandCoordinator(int maxBands)
        {
            _maxBands = Math.Clamp(maxBands, 2, ParallelBandMaxCount);
            _scratches = new BandWorkerScratch[_maxBands];
            for (int i = 0; i < _maxBands; i++)
            {
                _scratches[i] = new BandWorkerScratch();
            }
            _splits = new uint[_maxBands + 1];
            _emaCosts = new double[_maxBands];

            // Band 0 runs on the calling main thread; bands 1.._maxBands-1 run on dedicated worker threads.
            int workerCount = _maxBands - 1;
            _workers = new Thread[workerCount];
            _wakeEvents = new ManualResetEventSlim[workerCount];
            for (int i = 0; i < workerCount; i++)
            {
                int bandIndex = i + 1;
                _wakeEvents[i] = new ManualResetEventSlim(false);
                var thread = new Thread(() => WorkerLoop(bandIndex))
                {
                    IsBackground = true,
                    Name = $"ProGPU.BandWorker.{bandIndex}"
                };
                thread.Start();
                _workers[i] = thread;
            }
        }

        public BandWorkerScratch GetBandScratch(int bandIndex) => _scratches[bandIndex];

        public void PrepareBands(uint logicalHeight, int desiredBands)
        {
            int count = Math.Clamp(desiredBands, 1, _maxBands);
            int maxByHeight = (int)(logicalHeight / ParallelBandMinHeight);
            count = Math.Min(count, maxByHeight);
            if (count < 2)
            {
                _activeBandCount = 1;
                _splits[0] = 0u;
                _splits[1] = logicalHeight;
                return;
            }

            if (_lastHeight != logicalHeight || _activeBandCount != count)
            {
                _lastHeight = logicalHeight;
                _activeBandCount = count;
                _splits[0] = 0u;
                for (int i = 1; i < count; i++)
                {
                    uint raw = (uint)(((ulong)logicalHeight * (ulong)i) / (ulong)count);
                    uint aligned = (raw / ParallelBandRowAlign) * ParallelBandRowAlign;
                    uint minY = _splits[i - 1] + ParallelBandMinHeight;
                    uint maxY = logicalHeight - (uint)((count - i) * ParallelBandMinHeight);
                    _splits[i] = Math.Clamp(aligned, minY, maxY);
                }
                _splits[count] = logicalHeight;
                Array.Clear(_emaCosts);
            }
        }

        public bool Execute(
            Visual root,
            uint logicalWidth,
            float dpiScale,
            bool enableAnalyticShadows,
            bool enableLazyClipElision)
        {
            _dispatchRoot = root;
            _dispatchWidth = logicalWidth;
            _dispatchDpiScale = dpiScale;
            _dispatchAnalyticShadows = enableAnalyticShadows;
            _dispatchLazyClipElision = enableLazyClipElision;
            Volatile.Write(ref _abortFlag, 0);

            int activeWorkers = _activeBandCount - 1;
            Volatile.Write(ref _remainingWorkers, activeWorkers);
            Interlocked.Increment(ref _generation);

            for (int w = 0; w < activeWorkers; w++)
            {
                _wakeEvents[w].Set();
            }

            // Main thread executes band 0 concurrently with workers 1..activeWorkers.
            RunBand(0);

            // Spin-then-yield waiting for workers to complete (FerroUI SPINS = 32).
            int spins = 0;
            while (Volatile.Read(ref _remainingWorkers) > 0)
            {
                if (spins < ParallelBandSpinCount)
                {
                    Thread.SpinWait(20);
                    spins++;
                }
                else
                {
                    Thread.Yield();
                }
            }

            _dispatchRoot = null;

            bool allOk = Volatile.Read(ref _abortFlag) == 0;
            if (allOk)
            {
                for (int b = 0; b < _activeBandCount; b++)
                {
                    if (_scratches[b].FallbackRequired)
                    {
                        allOk = false;
                        break;
                    }
                }
            }

            if (allOk)
            {
                UpdateAdaptiveBandSplits();
            }

            return allOk;
        }

        private void WorkerLoop(int bandIndex)
        {
            int workerIdx = bandIndex - 1;
            int seenGen = 0;
            while (!_disposed)
            {
                int currentGen = Volatile.Read(ref _generation);
                if (currentGen == seenGen)
                {
                    bool woken = false;
                    for (int s = 0; s < ParallelBandSpinCount; s++)
                    {
                        Thread.SpinWait(20);
                        currentGen = Volatile.Read(ref _generation);
                        if (currentGen != seenGen || _disposed)
                        {
                            woken = true;
                            break;
                        }
                    }

                    if (!woken && !_disposed)
                    {
                        _wakeEvents[workerIdx].Wait();
                        _wakeEvents[workerIdx].Reset();
                        continue;
                    }
                }

                if (_disposed)
                {
                    return;
                }

                seenGen = currentGen;
                if (bandIndex < _activeBandCount)
                {
                    try
                    {
                        RunBand(bandIndex);
                    }
                    catch
                    {
                        _scratches[bandIndex].FallbackRequired = true;
                        Volatile.Write(ref _abortFlag, 1);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _remainingWorkers);
                    }
                }
            }
        }

        private void RunBand(int bandIndex)
        {
            long start = Stopwatch.GetTimestamp();
            BandWorkerScratch scratch = _scratches[bandIndex];
            scratch.Reset(_splits[bandIndex], _splits[bandIndex + 1], _dispatchWidth);
            Visual? root = _dispatchRoot;
            if (root != null && Volatile.Read(ref _abortFlag) == 0)
            {
                CompileNodeInBand(
                    scratch,
                    root,
                    Matrix4x4.Identity,
                    _dispatchDpiScale,
                    _dispatchAnalyticShadows,
                    _dispatchLazyClipElision);
                if (!scratch.FallbackRequired)
                {
                    scratch.CommitPendingDrawCall();
                }
            }
            scratch.ElapsedTicks = Stopwatch.GetTimestamp() - start;
        }

        /// <summary>
        /// FerroUI-style adaptive horizontal BandBalance: shifts interior split
        /// edges toward heavier bands (aligned to 16 logical rows, min 64 rows)
        /// using an exponential moving average of per-band compile ticks.
        /// </summary>
        private void UpdateAdaptiveBandSplits()
        {
            int count = _activeBandCount;
            if (count < 2)
            {
                return;
            }

            double totalCost = 0.0;
            for (int b = 0; b < count; b++)
            {
                double cost = Math.Max(1.0, _scratches[b].ElapsedTicks);
                _emaCosts[b] = _emaCosts[b] <= 0.0 ? cost : (_emaCosts[b] * 0.75 + cost * 0.25);
                totalCost += _emaCosts[b];
            }

            double targetPerBand = totalCost / count;
            for (int i = 1; i < count; i++)
            {
                double leftCost = _emaCosts[i - 1];
                double rightCost = _emaCosts[i];
                double diff = rightCost - leftCost;
                if (Math.Abs(diff) < targetPerBand * 0.12)
                {
                    continue;
                }

                int step = diff > 0 ? ParallelBandRowAlign : -ParallelBandRowAlign;
                long candidate = (long)_splits[i] + step;
                uint minY = _splits[i - 1] + ParallelBandMinHeight;
                uint maxY = _splits[i + 1] - ParallelBandMinHeight;
                if (candidate >= minY && candidate <= maxY)
                {
                    _splits[i] = (uint)candidate;
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            Interlocked.Increment(ref _generation);
            for (int i = 0; i < _wakeEvents.Length; i++)
            {
                _wakeEvents[i].Set();
            }
            for (int i = 0; i < _workers.Length; i++)
            {
                _workers[i].Join(TimeSpan.FromMilliseconds(250));
                _wakeEvents[i].Dispose();
            }
        }

        private void CompileNodeInBand(
            BandWorkerScratch scratch,
            Visual node,
            in Matrix4x4 parentTransform,
            float dpiScale,
            bool enableAnalyticShadows,
            bool enableLazyClipElision)
        {
            if (Volatile.Read(ref _abortFlag) != 0 || scratch.FallbackRequired)
            {
                return;
            }

            if (!node.IsVisible || node.Opacity <= 0.0001f || scratch.ActiveOpacity <= 0.0001f)
            {
                return;
            }

            if (node.Effect != null ||
                node.OpacityMask != null ||
                node.OpacityMaskPicture != null ||
                node.GeometryClip != null ||
                node.LocalCompositeClip.HasValue ||
                node.OuterCompositeClips.Length != 0 ||
                node.OuterClipBounds.HasValue ||
                node.HasTemplate ||
                node.CacheAsLayer)
            {
                scratch.FallbackRequired = true;
                Volatile.Write(ref _abortFlag, 1);
                return;
            }

            Matrix4x4 globalTransform = node.GetLocalTransform() * parentTransform;
            if (!IsFiniteAffine2D(globalTransform))
            {
                scratch.FallbackRequired = true;
                Volatile.Write(ref _abortFlag, 1);
                return;
            }

            // O(1) conservative subtree bounds culling against this band's strip & clip.
            bool hasSubtreeBounds = node.TryGetConservativeSubtreeLocalBounds(out Rect subtreeBounds);
            if (hasSubtreeBounds)
            {
                if (subtreeBounds.Width <= 0f || subtreeBounds.Height <= 0f)
                {
                    return;
                }

                Rect screenBounds = TransformBounds2D(subtreeBounds, globalTransform);
                if (!RectsIntersect(screenBounds, scratch.BandCullRect))
                {
                    return;
                }
                if (scratch.ActiveClipRect is { } activeClip && !RectsIntersect(screenBounds, activeClip))
                {
                    return;
                }
            }

            // Push clip (with lazy clip elision when provably redundant) and opacity.
            bool pushedClip = false;
            if (node.ClipBounds is { } localClip)
            {
                if (!IsAxisAlignedClipTransform(globalTransform))
                {
                    scratch.FallbackRequired = true;
                    Volatile.Write(ref _abortFlag, 1);
                    return;
                }

                bool elided = false;
                if (enableLazyClipElision && hasSubtreeBounds && node.SubtreeFitsStrictlyInsideOwnClip)
                {
                    elided = true;
                }

                if (!elided)
                {
                    Rect screenClip = TransformBounds2D(localClip, globalTransform);
                    if (enableLazyClipElision &&
                        scratch.ActiveClipRect is { } existingClip &&
                        screenClip.X <= existingClip.X &&
                        screenClip.Y <= existingClip.Y &&
                        screenClip.X + screenClip.Width >= existingClip.X + existingClip.Width &&
                        screenClip.Y + screenClip.Height >= existingClip.Y + existingClip.Height)
                    {
                        elided = true;
                    }
                    else
                    {
                        scratch.CommitPendingDrawCall();
                        Rect nextClip = scratch.ActiveClipRect.HasValue
                            ? IntersectRect(scratch.ActiveClipRect.Value, screenClip)
                            : screenClip;
                        if (nextClip.Width <= 0f || nextClip.Height <= 0f ||
                            !RectsIntersect(nextClip, scratch.BandCullRect))
                        {
                            return;
                        }
                        scratch.ClipStack.Push(nextClip);
                        scratch.ActiveClipRect = nextClip;
                        pushedClip = true;
                    }
                }
            }

            bool pushedOpacity = false;
            if (node.Opacity < 0.9999f)
            {
                scratch.OpacityStack.Push(scratch.ActiveOpacity);
                scratch.ActiveOpacity *= node.Opacity;
                pushedOpacity = true;
            }

            try
            {
                // Compile local retained commands (read-only).
                if (node is IOwnedRenderCommandCache owned)
                {
                    if (owned.HasRenderCommands)
                    {
                        int cmdCount = owned.RenderCommandCount;
                        for (int i = 0; i < cmdCount; i++)
                        {
                            RenderCommand cmd = owned.GetRenderCommand(i);
                            if (!TryCompileCommandInBand(scratch, cmd, globalTransform))
                            {
                                scratch.FallbackRequired = true;
                                Volatile.Write(ref _abortFlag, 1);
                                return;
                            }
                        }
                    }
                }
                else if (node.GetType() != typeof(ContainerVisual))
                {
                    // Custom Visual.OnRender may not be thread-safe -> canonical fallback.
                    scratch.FallbackRequired = true;
                    Volatile.Write(ref _abortFlag, 1);
                    return;
                }

                // Compile children using 2-level 64x64 spatial hierarchy when available.
                if (node is ContainerVisual container)
                {
                    var children = container.Children;
                    int count = children.Count;
                    if (count >= ContainerVisual.SpatialHierarchyMinChildren &&
                        container.TryGetChildSpatialHierarchy(
                            out Rect[] rangeBounds,
                            out int rangeCount,
                            out Rect[] blockBounds,
                            out int blockCount) &&
                        TryComputeLocalCullRect(
                            scratch.ActiveClipRect.HasValue
                                ? IntersectRect(scratch.BandCullRect, scratch.ActiveClipRect.Value)
                                : scratch.BandCullRect,
                            globalTransform,
                            out Rect localCull))
                    {
                        for (int b = 0; b < blockCount; b++)
                        {
                            if (!RectsIntersect(blockBounds[b], localCull))
                            {
                                continue;
                            }
                            int rStart = b << ContainerVisual.SpatialBlockShift;
                            int rEnd = Math.Min(rangeCount, rStart + ContainerVisual.SpatialBlockSize);
                            for (int r = rStart; r < rEnd; r++)
                            {
                                if (!RectsIntersect(rangeBounds[r], localCull))
                                {
                                    continue;
                                }
                                int cStart = r << ContainerVisual.SpatialRangeShift;
                                int cEnd = Math.Min(count, cStart + ContainerVisual.SpatialRangeSize);
                                for (int i = cStart; i < cEnd; i++)
                                {
                                    CompileNodeInBand(
                                        scratch,
                                        children[i],
                                        globalTransform,
                                        dpiScale,
                                        enableAnalyticShadows,
                                        enableLazyClipElision);
                                    if (Volatile.Read(ref _abortFlag) != 0) return;
                                }
                            }
                        }
                    }
                    else
                    {
                        for (int i = 0; i < count; i++)
                        {
                            CompileNodeInBand(
                                scratch,
                                children[i],
                                globalTransform,
                                dpiScale,
                                enableAnalyticShadows,
                                enableLazyClipElision);
                            if (Volatile.Read(ref _abortFlag) != 0) return;
                        }
                    }
                }
            }
            finally
            {
                if (pushedOpacity)
                {
                    scratch.ActiveOpacity = scratch.OpacityStack.Pop();
                }
                if (pushedClip)
                {
                    scratch.CommitPendingDrawCall();
                    scratch.ClipStack.Pop();
                    scratch.ActiveClipRect = scratch.ClipStack.Count > 0 ? scratch.ClipStack.Peek() : null;
                }
            }
        }

        private static bool TryCompileCommandInBand(
            BandWorkerScratch scratch,
            in RenderCommand cmd,
            in Matrix4x4 globalTransform)
        {
            if (cmd.UseGpuTransforms ||
                cmd.RasterOperation.IsEnabled ||
                cmd.UseVectorGlyphRendering ||
                cmd.Pen != null)
            {
                return false;
            }

            Matrix4x4 transform = cmd.Transform == default
                ? globalTransform
                : cmd.Transform * globalTransform;

            if (cmd.Type == RenderCommandType.DrawRect)
            {
                if (cmd.Brush is not SolidColorBrush solid)
                {
                    return false;
                }
                return EmitBandAnalyticBox(scratch, cmd.Rect, 0f, solid, cmd.IsEdgeAliased, transform);
            }

            if (cmd.Type == RenderCommandType.DrawRoundedRect)
            {
                if (cmd.Brush is not SolidColorBrush solid ||
                    MathF.Abs(cmd.RadiusX - cmd.RadiusY) > 0.0001f)
                {
                    return false;
                }
                float r = MathF.Min(MathF.Abs(cmd.RadiusX), MathF.Min(cmd.Rect.Width, cmd.Rect.Height) * 0.5f);
                return EmitBandAnalyticBox(scratch, cmd.Rect, r, solid, cmd.IsEdgeAliased, transform);
            }

            if (cmd.Type == RenderCommandType.DrawPath &&
                cmd.Brush is SolidColorBrush pathSolid &&
                cmd.Path != null &&
                IsAxisAlignedClipTransform(transform) &&
                TryReadDirectRoundedRectanglePath(
                    cmd.Path,
                    out DirectRoundedRectangleContour outer,
                    out _,
                    out bool hasInner) &&
                !hasInner &&
                HasUniformCorners(outer))
            {
                Rect box = new(outer.Left, outer.Top, outer.Width, outer.Height);
                float r = HasAnyRoundedCorners(outer)
                    ? MathF.Min(MathF.Abs(outer.CornerRadii.X), MathF.Min(box.Width, box.Height) * 0.5f)
                    : 0f;
                return EmitBandAnalyticBox(scratch, box, r, pathSolid, cmd.IsEdgeAliased, transform);
            }

            return false;
        }

        private static bool EmitBandAnalyticBox(
            BandWorkerScratch scratch,
            Rect r,
            float radius,
            SolidColorBrush brush,
            bool aliased,
            in Matrix4x4 transform)
        {
            if (r.Width <= 0f || r.Height <= 0f)
            {
                return true;
            }

            float pad = (radius <= 0f && aliased) ? 0f : GetAnalyticPrimitiveLocalAntialiasPadding(transform);
            Vector2 f0 = Vector2.Transform(new Vector2(r.X - pad, r.Y - pad), transform);
            Vector2 f1 = Vector2.Transform(new Vector2(r.X + r.Width + pad, r.Y - pad), transform);
            Vector2 f2 = Vector2.Transform(new Vector2(r.X + r.Width + pad, r.Y + r.Height + pad), transform);
            Vector2 f3 = Vector2.Transform(new Vector2(r.X - pad, r.Y + r.Height + pad), transform);

            float minY = MathF.Min(MathF.Min(f0.Y, f1.Y), MathF.Min(f2.Y, f3.Y));
            float maxY = MathF.Max(MathF.Max(f0.Y, f1.Y), MathF.Max(f2.Y, f3.Y));
            if (maxY <= scratch.BandCullRect.Y || minY >= scratch.BandCullRect.Y + scratch.BandCullRect.Height)
            {
                return true;
            }

            float shapeType = (radius > 0f ? 2f : 0f) + (aliased ? 1000f : 0f);
            float bIdx = scratch.RegisterSolidBrush(brush.Opacity);
            Vector4 color = brush.Color;
            float wHalf = r.Width * 0.5f;
            float hHalf = r.Height * 0.5f;
            Vector2 shapeSize = new(r.Width, r.Height);

            uint idxStart = (uint)scratch.Vertices.Count;
            int vOld = scratch.Vertices.Count;
            CollectionsMarshal.SetCount(scratch.Vertices, vOld + 4);
            Span<VectorVertex> vs = CollectionsMarshal.AsSpan(scratch.Vertices).Slice(vOld, 4);
            vs[0] = new VectorVertex(f0, color, new Vector2(-wHalf - pad, -hHalf - pad), bIdx, shapeSize, radius, 0f, shapeType);
            vs[1] = new VectorVertex(f1, color, new Vector2(wHalf + pad, -hHalf - pad), bIdx, shapeSize, radius, 0f, shapeType);
            vs[2] = new VectorVertex(f2, color, new Vector2(wHalf + pad, hHalf + pad), bIdx, shapeSize, radius, 0f, shapeType);
            vs[3] = new VectorVertex(f3, color, new Vector2(-wHalf - pad, hHalf + pad), bIdx, shapeSize, radius, 0f, shapeType);

            int iOld = scratch.Indices.Count;
            CollectionsMarshal.SetCount(scratch.Indices, iOld + 6);
            Span<uint> idxs = CollectionsMarshal.AsSpan(scratch.Indices).Slice(iOld, 6);
            idxs[0] = idxStart;
            idxs[1] = idxStart + 1;
            idxs[2] = idxStart + 2;
            idxs[3] = idxStart;
            idxs[4] = idxStart + 2;
            idxs[5] = idxStart + 3;
            return true;
        }

        private static Rect TransformBounds2D(in Rect local, in Matrix4x4 m)
        {
            if (m.M11 == 1f && m.M22 == 1f && m.M12 == 0f && m.M21 == 0f)
            {
                return new Rect(local.X + m.M41, local.Y + m.M42, local.Width, local.Height);
            }
            Vector2 p0 = Vector2.Transform(new Vector2(local.X, local.Y), m);
            Vector2 p1 = Vector2.Transform(new Vector2(local.X + local.Width, local.Y), m);
            Vector2 p2 = Vector2.Transform(new Vector2(local.X, local.Y + local.Height), m);
            Vector2 p3 = Vector2.Transform(new Vector2(local.X + local.Width, local.Y + local.Height), m);
            float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
            float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
            float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
            float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
            return new Rect(minX, minY, maxX - minX, maxY - minY);
        }
    }

    private static bool TryComputeLocalCullRect(
        in Rect screenCull,
        in Matrix4x4 globalTransform,
        out Rect localCull)
    {
        if (globalTransform.M11 == 1f && globalTransform.M22 == 1f &&
            globalTransform.M12 == 0f && globalTransform.M21 == 0f)
        {
            localCull = new Rect(
                screenCull.X - globalTransform.M41,
                screenCull.Y - globalTransform.M42,
                screenCull.Width,
                screenCull.Height);
            return true;
        }

        float det = globalTransform.M11 * globalTransform.M22 - globalTransform.M12 * globalTransform.M21;
        if (!float.IsFinite(det) || MathF.Abs(det) <= 1e-6f)
        {
            localCull = default;
            return false;
        }

        float invDet = 1f / det;
        float i11 = globalTransform.M22 * invDet;
        float i12 = -globalTransform.M12 * invDet;
        float i21 = -globalTransform.M21 * invDet;
        float i22 = globalTransform.M11 * invDet;
        float tx = globalTransform.M41;
        float ty = globalTransform.M42;

        static Vector2 InvTransform(float sx, float sy, float tx, float ty, float i11, float i12, float i21, float i22)
        {
            float dx = sx - tx;
            float dy = sy - ty;
            return new Vector2(dx * i11 + dy * i21, dx * i12 + dy * i22);
        }

        Vector2 p0 = InvTransform(screenCull.X, screenCull.Y, tx, ty, i11, i12, i21, i22);
        Vector2 p1 = InvTransform(screenCull.X + screenCull.Width, screenCull.Y, tx, ty, i11, i12, i21, i22);
        Vector2 p2 = InvTransform(screenCull.X, screenCull.Y + screenCull.Height, tx, ty, i11, i12, i21, i22);
        Vector2 p3 = InvTransform(screenCull.X + screenCull.Width, screenCull.Y + screenCull.Height, tx, ty, i11, i12, i21, i22);

        float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
        float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
        float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
        float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
        if (!float.IsFinite(minX) || !float.IsFinite(minY) || !float.IsFinite(maxX) || !float.IsFinite(maxY))
        {
            localCull = default;
            return false;
        }
        localCull = new Rect(minX, minY, maxX - minX, maxY - minY);
        return true;
    }
}
