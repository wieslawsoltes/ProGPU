using System.Numerics;
using ProGPU.Backend;
using ProGPU.Compute;

namespace ProGPU.Scene;

public partial class Compositor
{
    /// <summary>
    /// Gets the active <see cref="FrameGraphProfiler"/> attached to this compositor's
    /// <see cref="WgpuContext"/>, or <c>null</c> when profiling is disabled.
    /// </summary>
    public FrameGraphProfiler? FrameProfiler => _context.FrameProfiler;

    /// <summary>
    /// Attaches a <see cref="FrameGraphProfiler"/> directly over this compositor's
    /// batched WebGPU command stream (<see cref="WgpuContext.Api"/>).
    /// </summary>
    public FrameGraphProfiler AttachFrameProfiler(
        FrameMemoryBudgetPolicy budgetPolicy = default,
        uint maxProfiledPasses = 256)
    {
        var profiler = new FrameGraphProfiler(maxProfiledPasses, budgetPolicy);
        _context.AttachFrameProfiler(profiler);
        return profiler;
    }

    /// <summary>
    /// Detaches any active <see cref="FrameGraphProfiler"/>, restoring zero-overhead direct WebGPU calls.
    /// </summary>
    public void DetachFrameProfiler() => _context.DetachFrameProfiler();

    /// <summary>
    /// Extracts physical-pixel draw bounding boxes from the compositor's current batched
    /// draw calls (<see cref="_drawCalls"/>) for GPU or deterministic CPU overdraw heatmap analysis.
    /// </summary>
    public FrameOverdrawBoxRecord[] CollectDrawOverdrawBoxes(uint viewportWidth, uint viewportHeight)
    {
        if (viewportWidth == 0 || viewportHeight == 0 || _drawCalls.Count == 0)
        {
            return Array.Empty<FrameOverdrawBoxRecord>();
        }

        float scale = CurrentDpiScale > 0f && float.IsFinite(CurrentDpiScale) ? CurrentDpiScale : 1f;
        var boxes = new List<FrameOverdrawBoxRecord>(_drawCalls.Count);

        for (int i = 0; i < _drawCalls.Count; i++)
        {
            var dc = _drawCalls[i];
            float minX = 0f;
            float minY = 0f;
            float maxX = viewportWidth;
            float maxY = viewportHeight;

            if (TryComputeDrawCallLogicalBounds(dc, out float lx0, out float ly0, out float lx1, out float ly1))
            {
                minX = lx0 * scale;
                minY = ly0 * scale;
                maxX = lx1 * scale;
                maxY = ly1 * scale;
            }

            if (dc.ClipRect is Rect clip)
            {
                minX = Math.Max(minX, clip.X * scale);
                minY = Math.Max(minY, clip.Y * scale);
                maxX = Math.Min(maxX, (clip.X + clip.Width) * scale);
                maxY = Math.Min(maxY, (clip.Y + clip.Height) * scale);
            }

            uint px0 = (uint)Math.Clamp((int)MathF.Floor(minX), 0, (int)viewportWidth);
            uint py0 = (uint)Math.Clamp((int)MathF.Floor(minY), 0, (int)viewportHeight);
            uint px1 = (uint)Math.Clamp((int)MathF.Ceiling(maxX), 0, (int)viewportWidth);
            uint py1 = (uint)Math.Clamp((int)MathF.Ceiling(maxY), 0, (int)viewportHeight);

            if (px0 < px1 && py0 < py1)
            {
                boxes.Add(new FrameOverdrawBoxRecord(px0, py0, px1, py1, Weight: 1u, PassIndex: 0u, Flags: 1u));
            }
        }

        return boxes.ToArray();
    }

    /// <summary>
    /// Executes the canonical <c>FrameOverdrawAccumulate.wgsl</c> GPU compute pass to generate
    /// an overdraw heatmap texture directly from the compositor's batched draw calls.
    /// </summary>
    public void RenderOverdrawHeatmapGpu(
        GpuTexture destination,
        bool colorize = true,
        ReadOnlySpan<Vector4> palette = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var records = CollectDrawOverdrawBoxes(destination.Width, destination.Height);
        var boxes = new ComputeAccelerator.FrameOverdrawBox[records.Length];
        for (int i = 0; i < records.Length; i++)
        {
            boxes[i] = new ComputeAccelerator.FrameOverdrawBox
            {
                MinX = records[i].MinX,
                MinY = records[i].MinY,
                MaxX = records[i].MaxX,
                MaxY = records[i].MaxY,
                Weight = records[i].Weight,
                PassIndex = records[i].PassIndex,
                Flags = records[i].Flags,
                Reserved = 0u
            };
        }

        var colors = palette.Length == 6 ? palette : FrameCaptureArchive.DefaultOverdrawPalette.AsSpan();
        lock (_context.RenderLock)
        {
            _compute.AccumulateFrameOverdraw(destination, boxes, colorize, colors);
        }
    }

    /// <summary>
    /// Computes the deterministic CPU overdraw heatmap grid matching <c>FrameOverdrawAccumulate.wgsl</c>
    /// and summarizes overdraw depth statistics.
    /// </summary>
    public byte[] CaptureOverdrawHeatmap(
        uint width,
        uint height,
        out OverdrawHeatmapStats stats)
    {
        var boxes = CollectDrawOverdrawBoxes(width, height);
        byte[] grid = FrameCaptureArchive.RasterizeOverdrawGrid(width, height, boxes);
        stats = FrameCaptureArchive.SummarizeOverdrawGrid(width, height, grid);
        return grid;
    }

    /// <summary>
    /// Captures a complete serializable <see cref="FrameGraphCapture"/> from the compositor's
    /// current metrics, batched passes, overdraw heatmap, memory budgets, and optional Lean 4 proof digests.
    /// </summary>
    public FrameGraphCapture CaptureFrameGraphDiagnostics(
        ulong frameIndex,
        uint width,
        uint height,
        FrameMemoryBudgetPolicy budgetPolicy = default,
        ReadOnlySpan<byte> commandStream = default,
        ulong framebufferHash = 0,
        ulong textProofDigest = 0,
        ulong geometryProofDigest = 0)
    {
        var metrics = Metrics;
        var passes = new List<FramePassRecord>();
        uint nextPass = 0;

        if (metrics.MaskRenderPassCount > 0)
        {
            passes.Add(new FramePassRecord(
                PassIndex: nextPass++,
                Kind: FramePassKind.Mask,
                ParentPassIndex: FrameCaptureArchive.NoParentPass,
                DrawCalls: (uint)Math.Max(0, metrics.MaskRenderDrawCallCount),
                DispatchCalls: 0u,
                PrimitiveCount: (uint)Math.Max(0, metrics.MaskRenderDrawCallCount),
                BeginTimestampSlot: FrameCaptureArchive.NoTimestampSlot,
                EndTimestampSlot: FrameCaptureArchive.NoTimestampSlot,
                GpuBeginTicks: 0UL,
                GpuEndTicks: 0UL,
                GpuDurationNs: 0UL,
                CpuEncodeNs: 0UL,
                Label: "ProGPU::MaskRenderPasses"));
        }

        if (metrics.GlyphRasterComputePasses > 0)
        {
            passes.Add(new FramePassRecord(
                PassIndex: nextPass++,
                Kind: FramePassKind.Compute,
                ParentPassIndex: FrameCaptureArchive.NoParentPass,
                DrawCalls: 0u,
                DispatchCalls: (uint)Math.Min(metrics.GlyphRasterComputePasses, uint.MaxValue),
                PrimitiveCount: (uint)Math.Max(0, metrics.GlyphLastBatchNewGlyphCount),
                BeginTimestampSlot: FrameCaptureArchive.NoTimestampSlot,
                EndTimestampSlot: FrameCaptureArchive.NoTimestampSlot,
                GpuBeginTicks: 0UL,
                GpuEndTicks: 0UL,
                GpuDurationNs: 0UL,
                CpuEncodeNs: 0UL,
                Label: "ProGPU::GlyphRasterCompute"));
        }

        ulong mainPassEncodeNs = metrics.RenderPassTimeMs > 0.0 && double.IsFinite(metrics.RenderPassTimeMs)
            ? (ulong)Math.Round(metrics.RenderPassTimeMs * 1_000_000.0)
            : 0UL;
        passes.Add(new FramePassRecord(
            PassIndex: nextPass++,
            Kind: FramePassKind.Render,
            ParentPassIndex: FrameCaptureArchive.NoParentPass,
            DrawCalls: (uint)Math.Max(0, metrics.DrawCallsCount),
            DispatchCalls: 0u,
            PrimitiveCount: (uint)Math.Max(0, metrics.VectorIndicesCount / 3 + metrics.TextVerticesCount),
            BeginTimestampSlot: FrameCaptureArchive.NoTimestampSlot,
            EndTimestampSlot: FrameCaptureArchive.NoTimestampSlot,
            GpuBeginTicks: 0UL,
            GpuEndTicks: 0UL,
            GpuDurationNs: 0UL,
            CpuEncodeNs: mainPassEncodeNs,
            Label: "ProGPU::MainRenderPass"));

        byte[] overdrawGrid = CaptureOverdrawHeatmap(width, height, out var overdrawStats);

        ulong ownedBufferBytes = FrameCaptureArchive.SaturatingAdd(
            metrics.SceneBufferBytes,
            FrameCaptureArchive.SaturatingAdd(
                metrics.BrushStorageBufferBytes,
                FrameCaptureArchive.SaturatingAdd(
                    metrics.TextStyleStorageBufferBytes,
                    FrameCaptureArchive.SaturatingAdd(
                        metrics.GradientStopStorageBufferBytes,
                        FrameCaptureArchive.SaturatingAdd(
                            metrics.EffectParameterBufferBytes,
                            metrics.GlyphOutlineGpuBytes)))));
        ulong ownedTextureBytes = FrameCaptureArchive.SaturatingAdd(
            metrics.GlyphAtlasTextureBytes,
            FrameCaptureArchive.SaturatingAdd(
                metrics.ColorGlyphAtlasTextureBytes,
                FrameCaptureArchive.SaturatingAdd(
                    metrics.PathAtlasTextureBytes,
                    FrameCaptureArchive.SaturatingAdd(
                        metrics.TrackedIntermediateTextureBytes,
                        metrics.MsaaTextureBytes))));
        ulong stagingBytes = FrameCaptureArchive.SaturatingAdd(
            metrics.SceneUploadArenaBytes,
            FrameCaptureArchive.SaturatingAdd(
                metrics.GlyphUniformUploadBytes,
                metrics.PathRasterStagingBytes));

        var memoryBudget = FrameCaptureArchive.EvaluateMemoryBudget(
            budgetPolicy,
            ownedBufferBytes,
            ownedTextureBytes,
            stagingBytes,
            FrameCaptureArchive.SaturatingAdd(ownedBufferBytes, ownedTextureBytes),
            ownedBufferCount: 6u,
            ownedTextureCount: 5u,
            totalGpuDurationNs: 0UL,
            overdrawStats: overdrawStats,
            timestampPeriodNs: _context.TimestampPeriodNanoseconds);

        byte[] streamCopy = commandStream.IsEmpty ? Array.Empty<byte>() : commandStream.ToArray();
        var flags = FrameCaptureFlags.None;
        if (overdrawGrid.Length > 0) flags |= FrameCaptureFlags.HasOverdrawHeatmap;
        if (streamCopy.Length > 0) flags |= FrameCaptureFlags.HasCommandStream;
        if (framebufferHash != 0) flags |= FrameCaptureFlags.HasFramebufferHash;
        if (textProofDigest != 0 && geometryProofDigest != 0) flags |= FrameCaptureFlags.HasFormalAttestation;

        var gateFlags = FrameReplayGateFlags.None;
        if (memoryBudget.IsWithinBudget) gateFlags |= FrameReplayGateFlags.MemoryBudgetPassed;
        if (textProofDigest != 0) gateFlags |= FrameReplayGateFlags.TextProofAttested;
        if (geometryProofDigest != 0) gateFlags |= FrameReplayGateFlags.GeometryProofAttested;

        var trailer = new FrameDeterminismTrailer(
            CommandStreamHash: FrameCaptureArchive.ComputeFnv1a64(streamCopy),
            PassGraphHash: FrameCaptureArchive.ComputePassGraphHash(passes),
            OverdrawHash: FrameCaptureArchive.ComputeOverdrawHash(width, height, overdrawGrid),
            FramebufferHash: framebufferHash,
            TextProofDigest: textProofDigest,
            GeometryProofDigest: geometryProofDigest,
            GateFlags: gateFlags,
            ArchiveChecksum: 0UL);

        var capture = new FrameGraphCapture(
            frameIndex,
            width,
            height,
            CurrentDpiScale > 0f && float.IsFinite(CurrentDpiScale) ? CurrentDpiScale : 1f,
            (uint)_context.SwapChainFormat,
            flags,
            passes,
            memoryBudget,
            streamCopy,
            width,
            height,
            overdrawGrid,
            trailer);

        return FrameCaptureArchive.Decode(FrameCaptureArchive.Encode(capture));
    }

    private bool TryComputeDrawCallLogicalBounds(
        in CompositorDrawCall dc,
        out float minX,
        out float minY,
        out float maxX,
        out float maxY)
    {
        minX = float.PositiveInfinity;
        minY = float.PositiveInfinity;
        maxX = float.NegativeInfinity;
        maxY = float.NegativeInfinity;

        if (dc.Type == DrawCallType.Vector && dc.IndexCount > 0)
        {
            uint end = Math.Min(dc.IndexStart + dc.IndexCount, (uint)_vectorIndicesList.Count);
            for (uint idx = dc.IndexStart; idx < end; idx++)
            {
                int vIdx = (int)_vectorIndicesList[(int)idx];
                if ((uint)vIdx < (uint)_vectorVerticesList.Count)
                {
                    var pos = _vectorVerticesList[vIdx].Position;
                    minX = Math.Min(minX, pos.X);
                    minY = Math.Min(minY, pos.Y);
                    maxX = Math.Max(maxX, pos.X);
                    maxY = Math.Max(maxY, pos.Y);
                }
            }
            return minX < maxX && minY < maxY;
        }

        if (dc.Type == DrawCallType.Texture && dc.IndexCount > 0)
        {
            uint end = Math.Min(dc.IndexStart + dc.IndexCount, (uint)_textureIndicesList.Count);
            for (uint idx = dc.IndexStart; idx < end; idx++)
            {
                int vIdx = (int)_textureIndicesList[(int)idx];
                if ((uint)vIdx < (uint)_textureVerticesList.Count)
                {
                    var pos = _textureVerticesList[vIdx].Position;
                    minX = Math.Min(minX, pos.X);
                    minY = Math.Min(minY, pos.Y);
                    maxX = Math.Max(maxX, pos.X);
                    maxY = Math.Max(maxY, pos.Y);
                }
            }
            return minX < maxX && minY < maxY;
        }

        if (dc.Type == DrawCallType.Text && dc.IndexCount > 0)
        {
            uint end = Math.Min(dc.IndexStart + dc.IndexCount, (uint)_textVerticesList.Count);
            for (uint idx = dc.IndexStart; idx < end; idx++)
            {
                var g = _textVerticesList[(int)idx];
                var scaleRatio = g.ScaleBoldItalicUseMvp.X > 0f && float.IsFinite(g.ScaleBoldItalicUseMvp.X)
                    ? g.ScaleBoldItalicUseMvp.X
                    : 1f;
                var bx = g.BasisX * scaleRatio;
                var by = g.BasisY * scaleRatio;
                var p0 = g.SnappedLogicalPos + bx * g.BearSize.X + by * g.BearSize.Y;
                var p1 = p0 + bx * g.BearSize.Z;
                var p2 = p0 + by * g.BearSize.W;
                var p3 = p1 + by * g.BearSize.W;
                minX = Math.Min(minX, Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X)));
                minY = Math.Min(minY, Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y)));
                maxX = Math.Max(maxX, Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X)));
                maxY = Math.Max(maxY, Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y)));
            }
            return minX < maxX && minY < maxY;
        }

        return false;
    }
}
