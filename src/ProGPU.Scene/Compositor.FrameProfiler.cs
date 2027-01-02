using System.Numerics;
using ProGPU.Backend;
using ProGPU.Compute;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;

namespace ProGPU.Scene;

public partial class Compositor
{
    private FrameGraphProfiler? _ownedFrameProfiler;
    private ulong _frameProfilerSequence;
    private ulong _lastCapturedGlyphRasterPasses;
    private ulong _frameProfilerTextProofDigest;
    private ulong _frameProfilerGeometryProofDigest;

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
        var previousOwned = _ownedFrameProfiler;
        var profiler = new FrameGraphProfiler(maxProfiledPasses, budgetPolicy);
        try
        {
            _context.AttachFrameProfiler(profiler);
        }
        catch
        {
            profiler.Dispose();
            throw;
        }
        _ownedFrameProfiler = profiler;
        if (previousOwned != null && !ReferenceEquals(previousOwned, profiler))
        {
            previousOwned.Dispose();
        }
        return profiler;
    }

    /// <summary>
    /// Detaches any active <see cref="FrameGraphProfiler"/>, restoring zero-overhead direct WebGPU calls.
    /// </summary>
    public void DetachFrameProfiler()
    {
        _context.DetachFrameProfiler();
        if (_ownedFrameProfiler != null)
        {
            _ownedFrameProfiler.Dispose();
            _ownedFrameProfiler = null;
        }
    }

    /// <summary>
    /// Configures the Lean 4 formal proof digests stamped onto automatic frame captures.
    /// </summary>
    public void SetFrameProfilerProofDigests(ulong textProofDigest, ulong geometryProofDigest)
    {
        _frameProfilerTextProofDigest = textProofDigest;
        _frameProfilerGeometryProofDigest = geometryProofDigest;
    }

    private void DisposeOwnedFrameProfiler()
    {
        var owned = _ownedFrameProfiler;
        _ownedFrameProfiler = null;
        if (owned != null)
        {
            if (ReferenceEquals(_context.FrameProfiler, owned))
            {
                _context.DetachFrameProfiler();
            }
            owned.Dispose();
        }
    }

    private bool BeginAutomaticFrameCapture(uint renderWidth, uint renderHeight, float dpiScale)
    {
        var profiler = _context.FrameProfiler;
        if (profiler == null || profiler.IsCapturingFrame)
        {
            return false;
        }

        ulong frameIndex = _frameProfilerSequence++;
        profiler.BeginFrame(
            frameIndex,
            renderWidth,
            renderHeight,
            dpiScale,
            (uint)RenderFormat);
        return true;
    }

    private void EndAutomaticFrameCapture(
        uint renderWidth,
        uint renderHeight,
        GpuTexture? offscreenTarget = null,
        bool completedNormally = true)
    {
        var profiler = _context.FrameProfiler;
        if (profiler == null || !profiler.IsCapturingFrame)
        {
            return;
        }

        ulong framebufferHash = 0UL;
        if (completedNormally)
        {
            var boxes = CollectDrawOverdrawBoxes(renderWidth, renderHeight);
            if (boxes.Length > 0)
            {
                profiler.RecordDrawOverdrawBoxes(boxes);
            }
            profiler.TryReadbackHardwareTimestamps(_context, _context.TimestampPeriodNanoseconds);
            if (offscreenTarget != null &&
                !offscreenTarget.IsDisposed &&
                offscreenTarget.Usage.HasFlag(TextureUsage.CopySrc))
            {
                framebufferHash = ComputeTextureFramebufferHash(offscreenTarget);
            }
        }

        profiler.EndFrame(
            framebufferHash: framebufferHash,
            textProofDigest: _frameProfilerTextProofDigest,
            geometryProofDigest: _frameProfilerGeometryProofDigest,
            overdrawWidth: completedNormally ? renderWidth : 0u,
            overdrawHeight: completedNormally ? renderHeight : 0u);
    }

    /// <summary>
    /// Reads back tightly packed RGBA8/BGRA8 pixels from a <see cref="TextureUsage.CopySrc"/>-enabled
    /// <see cref="GpuTexture"/> and returns its deterministic 64-bit FNV-1a framebuffer hash.
    /// Returns <c>0</c> when the texture is disposed, empty, lacks <c>CopySrc</c>, or uses a non-4bpp format.
    /// </summary>
    public unsafe ulong ComputeTextureFramebufferHash(GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (_isDisposed || texture.IsDisposed || texture.Width == 0 || texture.Height == 0)
        {
            return 0UL;
        }
        if (!texture.Usage.HasFlag(TextureUsage.CopySrc))
        {
            return 0UL;
        }
        if (texture.Format != TextureFormat.Rgba8Unorm &&
            texture.Format != TextureFormat.Rgba8UnormSrgb &&
            texture.Format != TextureFormat.Bgra8Unorm &&
            texture.Format != TextureFormat.Bgra8UnormSrgb)
        {
            return 0UL;
        }

        uint width = texture.Width;
        uint height = texture.Height;
        ulong rowBytes = (ulong)width * 4UL;
        ulong paddedRowBytes = (rowBytes + 255UL) & ~255UL;
        ulong totalBytes = paddedRowBytes * height;
        if (totalBytes == 0UL || totalBytes > int.MaxValue)
        {
            return 0UL;
        }

        lock (_context.RenderLock)
        {
            if (_context.IsDisposed || _context.IsDeviceLost || !_context.IsInitialized)
            {
                return 0UL;
            }

            using var readback = new GpuBuffer(
                _context,
                (uint)totalBytes,
                BufferUsage.CopyDst | BufferUsage.MapRead,
                "FrameProfiler Framebuffer Hash Readback");

            CommandEncoder* encoder = null;
            CommandBuffer* cmdBuf = null;
            try
            {
                nint encLabel = SilkMarshal.StringToPtr("FrameProfiler Framebuffer Readback Encoder");
                try
                {
                    var encDesc = new CommandEncoderDescriptor { Label = (byte*)encLabel };
                    encoder = _context.Api.DeviceCreateCommandEncoder(_context.Device, &encDesc);
                }
                finally
                {
                    SilkMarshal.Free(encLabel);
                }
                if (encoder == null) return 0UL;

                var src = new ImageCopyTexture
                {
                    Texture = texture.TexturePtr,
                    MipLevel = 0,
                    Origin = new Origin3D(0, 0, 0),
                    Aspect = TextureAspect.All
                };
                var dst = new ImageCopyBuffer
                {
                    Buffer = readback.BufferPtr,
                    Layout = new TextureDataLayout
                    {
                        Offset = 0,
                        BytesPerRow = (uint)paddedRowBytes,
                        RowsPerImage = height
                    }
                };
                var extent = new Extent3D(width, height, 1);
                _context.Api.CommandEncoderCopyTextureToBuffer(encoder, &src, &dst, &extent);

                var cbDesc = new CommandBufferDescriptor();
                cmdBuf = _context.Api.CommandEncoderFinish(encoder, &cbDesc);
                if (cmdBuf == null) return 0UL;
                _context.Submit(1, &cmdBuf);

                var mapTask = _context.Api.BufferMapAsyncTask(readback.BufferPtr, MapMode.Read, 0, (nuint)totalBytes);
                if (!mapTask.IsCompleted)
                {
                    _context.PollDevice(wait: true);
                }
                if (!mapTask.IsCompletedSuccessfully || mapTask.Result != BufferMapAsyncStatus.Success)
                {
                    return 0UL;
                }

                try
                {
                    byte* ptr = (byte*)_context.Api.BufferGetConstMappedRange(readback.BufferPtr, 0, (nuint)totalBytes);
                    if (ptr == null) return 0UL;

                    ulong hash = FrameCaptureArchive.Fnv1aOffsetBasis;
                    for (uint y = 0; y < height; y++)
                    {
                        var row = new ReadOnlySpan<byte>(ptr + ((nuint)y * (nuint)paddedRowBytes), (int)rowBytes);
                        hash = FrameCaptureArchive.ComputeFnv1a64(row, hash);
                    }
                    return hash == 0UL ? 1UL : hash;
                }
                finally
                {
                    _context.Api.BufferUnmap(readback.BufferPtr);
                }
            }
            finally
            {
                if (cmdBuf != null) _context.Api.CommandBufferRelease(cmdBuf);
                if (encoder != null) _context.Api.CommandEncoderRelease(encoder);
            }
        }
    }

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
            if (dc.IndexCount == 0)
            {
                continue;
            }

            if (!TryComputeDrawCallLogicalBounds(dc, scale, out float lx0, out float ly0, out float lx1, out float ly1))
            {
                continue;
            }

            float minX = lx0 * scale;
            float minY = ly0 * scale;
            float maxX = lx1 * scale;
            float maxY = ly1 * scale;

            if (dc.ClipRect is Rect clip)
            {
                if (!float.IsFinite(clip.X) || !float.IsFinite(clip.Y) ||
                    !float.IsFinite(clip.Width) || !float.IsFinite(clip.Height))
                {
                    continue;
                }
                minX = Math.Max(minX, clip.X * scale);
                minY = Math.Max(minY, clip.Y * scale);
                maxX = Math.Min(maxX, (clip.X + clip.Width) * scale);
                maxY = Math.Min(maxY, (clip.Y + clip.Height) * scale);
            }

            if (!float.IsFinite(minX) || !float.IsFinite(minY) ||
                !float.IsFinite(maxX) || !float.IsFinite(maxY))
            {
                continue;
            }

            double clampedMinX = Math.Clamp(Math.Floor(minX), 0.0, viewportWidth);
            double clampedMinY = Math.Clamp(Math.Floor(minY), 0.0, viewportHeight);
            double clampedMaxX = Math.Clamp(Math.Ceiling(maxX), 0.0, viewportWidth);
            double clampedMaxY = Math.Clamp(Math.Ceiling(maxY), 0.0, viewportHeight);

            uint px0 = (uint)clampedMinX;
            uint py0 = (uint)clampedMinY;
            uint px1 = (uint)clampedMaxX;
            uint py1 = (uint)clampedMaxY;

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
        var boxes = BuildGpuOverdrawBoxes(destination.Width, destination.Height);
        var colors = palette.Length == 6 ? palette : FrameCaptureArchive.DefaultOverdrawPalette.AsSpan();
        lock (_context.RenderLock)
        {
            _compute.AccumulateFrameOverdraw(destination, boxes, colorize, colors);
        }
    }

    /// <summary>
    /// Executes the two-pass GPU overdraw pipeline: raw overdraw accumulation (mode 0) into
    /// <paramref name="rawCountScratch"/> followed by <c>OverdrawColorFilter.wgsl</c> into
    /// <paramref name="destination"/>.
    /// </summary>
    public void RenderOverdrawHeatmapViaColorFilter(
        GpuTexture rawCountScratch,
        GpuTexture destination,
        ReadOnlySpan<Vector4> palette = default)
    {
        ArgumentNullException.ThrowIfNull(rawCountScratch);
        ArgumentNullException.ThrowIfNull(destination);
        var boxes = BuildGpuOverdrawBoxes(rawCountScratch.Width, rawCountScratch.Height);
        var colors = palette.Length == 6 ? palette : FrameCaptureArchive.DefaultOverdrawPalette.AsSpan();
        lock (_context.RenderLock)
        {
            _compute.RenderOverdrawHeatmapViaColorFilter(rawCountScratch, destination, boxes, colors);
        }
    }

    private ComputeAccelerator.FrameOverdrawBox[] BuildGpuOverdrawBoxes(uint width, uint height)
    {
        var records = CollectDrawOverdrawBoxes(width, height);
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
        return boxes;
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

        ulong currentGlyphPasses = metrics.GlyphRasterComputePasses;
        ulong deltaGlyphPasses = currentGlyphPasses >= _lastCapturedGlyphRasterPasses
            ? currentGlyphPasses - _lastCapturedGlyphRasterPasses
            : currentGlyphPasses;
        _lastCapturedGlyphRasterPasses = currentGlyphPasses;

        if (deltaGlyphPasses > 0)
        {
            passes.Add(new FramePassRecord(
                PassIndex: nextPass++,
                Kind: FramePassKind.Compute,
                ParentPassIndex: FrameCaptureArchive.NoParentPass,
                DrawCalls: 0u,
                DispatchCalls: (uint)Math.Min(deltaGlyphPasses, uint.MaxValue),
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
            ? (ulong)Math.Floor(metrics.RenderPassTimeMs * 1_000_000.0 + 0.5)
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
        uint odW = overdrawGrid.Length > 0 ? width : 0u;
        uint odH = overdrawGrid.Length > 0 ? height : 0u;

        // SceneBufferBytes already includes uniform, brush, text-style, hinted-glyph, gradient-stop,
        // and vector/text/texture vertex/index buffers. Only add disjoint GPU buffers.
        ulong ownedBufferBytes = FrameCaptureArchive.SaturatingAdd(
            metrics.SceneBufferBytes,
            FrameCaptureArchive.SaturatingAdd(
                metrics.EffectParameterBufferBytes,
                metrics.GlyphOutlineGpuBytes));

        // TrackedIntermediateTextureBytes already includes MSAA, mask, effect, layer, advanced-blend,
        // presentation, and wavefront textures. Only add disjoint atlas textures.
        ulong ownedTextureBytes = FrameCaptureArchive.SaturatingAdd(
            metrics.GlyphAtlasTextureBytes,
            FrameCaptureArchive.SaturatingAdd(
                metrics.ColorGlyphAtlasTextureBytes,
                FrameCaptureArchive.SaturatingAdd(
                    metrics.PathAtlasTextureBytes,
                    metrics.TrackedIntermediateTextureBytes)));

        ulong stagingBytes = FrameCaptureArchive.SaturatingAdd(
            metrics.SceneUploadArenaBytes,
            FrameCaptureArchive.SaturatingAdd(
                metrics.GlyphUniformUploadBytes,
                metrics.PathRasterStagingBytes));

        uint bufferCount = 0u;
        if (metrics.SceneBufferBytes > 0) bufferCount += 1u;
        if (metrics.EffectParameterBufferBytes > 0) bufferCount += 1u;
        if (metrics.GlyphOutlineGpuBytes > 0) bufferCount += 1u;

        uint textureCount = 0u;
        if (metrics.GlyphAtlasTextureBytes > 0) textureCount += 1u;
        if (metrics.ColorGlyphAtlasTextureBytes > 0) textureCount += 1u;
        if (metrics.PathAtlasTextureBytes > 0) textureCount += 1u;
        if (metrics.TrackedIntermediateTextureBytes > 0) textureCount += 1u;

        var memoryBudget = FrameCaptureArchive.EvaluateMemoryBudget(
            budgetPolicy,
            ownedBufferBytes,
            ownedTextureBytes,
            stagingBytes,
            FrameCaptureArchive.SaturatingAdd(ownedBufferBytes, ownedTextureBytes),
            ownedBufferCount: bufferCount,
            ownedTextureCount: textureCount,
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
            OverdrawHash: FrameCaptureArchive.ComputeOverdrawHash(odW, odH, overdrawGrid),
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
            (uint)RenderFormat,
            flags,
            passes,
            memoryBudget,
            streamCopy,
            odW,
            odH,
            overdrawGrid,
            trailer);

        return FrameCaptureArchive.FinalizeCapture(capture);
    }

    /// <summary>
    /// Verifies deterministic replay parity between a baseline and replayed <see cref="FrameGraphCapture"/>.
    /// </summary>
    public static FrameReplayVerificationReport VerifyFrameCaptureReplay(
        FrameGraphCapture baseline,
        FrameGraphCapture replay,
        FrameMemoryBudgetPolicy policy = default,
        bool requireFormalAttestation = false) =>
        FrameCaptureArchive.VerifyDeterministicReplay(baseline, replay, policy, requireFormalAttestation);

    private bool TryComputeDrawCallLogicalBounds(
        in CompositorDrawCall dc,
        float dpiScale,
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
                    if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y)) continue;
                    minX = Math.Min(minX, pos.X);
                    minY = Math.Min(minY, pos.Y);
                    maxX = Math.Max(maxX, pos.X);
                    maxY = Math.Max(maxY, pos.Y);
                }
            }
            return float.IsFinite(minX) && float.IsFinite(minY) &&
                   float.IsFinite(maxX) && float.IsFinite(maxY) &&
                   minX < maxX && minY < maxY;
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
                    if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y)) continue;
                    minX = Math.Min(minX, pos.X);
                    minY = Math.Min(minY, pos.Y);
                    maxX = Math.Max(maxX, pos.X);
                    maxY = Math.Max(maxY, pos.Y);
                }
            }
            return float.IsFinite(minX) && float.IsFinite(minY) &&
                   float.IsFinite(maxX) && float.IsFinite(maxY) &&
                   minX < maxX && minY < maxY;
        }

        if (dc.Type == DrawCallType.Text && dc.IndexCount > 0)
        {
            float invDpi = dpiScale > 0f && float.IsFinite(dpiScale) ? 1f / dpiScale : 1f;
            uint end = Math.Min(dc.IndexStart + dc.IndexCount, (uint)_textVerticesList.Count);
            for (uint idx = dc.IndexStart; idx < end; idx++)
            {
                var g = _textVerticesList[(int)idx];
                float scaleRatio = g.ScaleBoldItalicUseMvp.X > 0f && float.IsFinite(g.ScaleBoldItalicUseMvp.X)
                    ? g.ScaleBoldItalicUseMvp.X
                    : 1f;
                float boldOffset = float.IsFinite(g.ScaleBoldItalicUseMvp.Y) ? g.ScaleBoldItalicUseMvp.Y : 0f;
                float italicSkew = float.IsFinite(g.ScaleBoldItalicUseMvp.Z) ? g.ScaleBoldItalicUseMvp.Z : 0f;

                float bearX = g.BearSize.X * invDpi;
                float bearY = g.BearSize.Y * invDpi;
                float sizeW = g.BearSize.Z * invDpi;
                float sizeH = g.BearSize.W * invDpi;

                float lx0 = bearX * scaleRatio + boldOffset;
                float ly0 = bearY * scaleRatio;
                float lx1 = lx0 + sizeW * scaleRatio;
                float ly1 = ly0 + sizeH * scaleRatio;

                float lsx0 = lx0 - ly0 * italicSkew;
                float lsx1 = lx1 - ly0 * italicSkew;
                float lsx2 = lx1 - ly1 * italicSkew;
                float lsx3 = lx0 - ly1 * italicSkew;

                var p0 = g.SnappedLogicalPos + lsx0 * g.BasisX + ly0 * g.BasisY;
                var p1 = g.SnappedLogicalPos + lsx1 * g.BasisX + ly0 * g.BasisY;
                var p2 = g.SnappedLogicalPos + lsx2 * g.BasisX + ly1 * g.BasisY;
                var p3 = g.SnappedLogicalPos + lsx3 * g.BasisX + ly1 * g.BasisY;

                float gx0 = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
                float gy0 = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
                float gx1 = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
                float gy1 = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
                if (!float.IsFinite(gx0) || !float.IsFinite(gy0) ||
                    !float.IsFinite(gx1) || !float.IsFinite(gy1))
                {
                    continue;
                }
                minX = Math.Min(minX, gx0);
                minY = Math.Min(minY, gy0);
                maxX = Math.Max(maxX, gx1);
                maxY = Math.Max(maxY, gy1);
            }
            return float.IsFinite(minX) && float.IsFinite(minY) &&
                   float.IsFinite(maxX) && float.IsFinite(maxY) &&
                   minX < maxX && minY < maxY;
        }

        return false;
    }
}
